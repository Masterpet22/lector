import { sha256Hex } from "./crypto.mjs";

const MAX_MEMORY_ENTRIES = 5_000;

function pruneExpired(map, currentMs) {
  if (map.size <= MAX_MEMORY_ENTRIES) {
    return;
  }
  for (const [key, expiresAtMs] of map.entries()) {
    if (expiresAtMs <= currentMs) {
      map.delete(key);
    }
  }
}

/**
 * Protección anti-replay por hash SHA-256 del token de Play Integrity.
 * Usa memoria del aislado y, si existe, Cloudflare Workers KV para consistencia entre nodos.
 */
export function createReplayGuard({ nowMs = () => Date.now() } = {}) {
  const seenTokens = new Map();

  async function consumeToken(token, ttlMs, kv = null) {
    const currentMs = nowMs();
    pruneExpired(seenTokens, currentMs);

    const tokenDigest = await sha256Hex(token);
    const cacheKey = `replay:${tokenDigest}`;

    const memoryExpiry = seenTokens.get(cacheKey);
    if (memoryExpiry && memoryExpiry > currentMs) {
      return { accepted: false, tokenDigest };
    }

    if (kv && typeof kv.get === "function") {
      const existing = await kv.get(cacheKey);
      if (existing !== null) {
        seenTokens.set(cacheKey, currentMs + ttlMs);
        return { accepted: false, tokenDigest };
      }
    }

    const expiresAtMs = currentMs + Math.max(60_000, ttlMs);
    seenTokens.set(cacheKey, expiresAtMs);

    if (kv && typeof kv.put === "function") {
      const ttlSeconds = Math.max(60, Math.ceil((expiresAtMs - currentMs) / 1000));
      await kv.put(cacheKey, "1", { expirationTtl: ttlSeconds });
    }

    return { accepted: true, tokenDigest };
  }

  return {
    consumeToken,
    clear() {
      seenTokens.clear();
    }
  };
}

/**
 * Rate limiter por ventana fija con claves independientes por IP y por dispositivo/instalación.
 */
export function createRateLimiter({ nowMs = () => Date.now() } = {}) {
  const buckets = new Map();

  async function checkBucket(scope, rawKey, limit, windowMs, kv = null) {
    const currentMs = nowMs();
    if (buckets.size > MAX_MEMORY_ENTRIES) {
      for (const [k, entry] of buckets.entries()) {
        if (entry.resetAtMs <= currentMs) {
          buckets.delete(k);
        }
      }
    }

    const normalizedLimit = Math.max(1, Number(limit) || 30);
    const normalizedWindowMs = Math.max(1_000, Number(windowMs) || 60_000);
    const windowBucket = Math.floor(currentMs / normalizedWindowMs);
    const resetAtMs = (windowBucket + 1) * normalizedWindowMs;
    const retryAfterSeconds = Math.max(1, Math.ceil((resetAtMs - currentMs) / 1000));

    const keyHash = await sha256Hex(`${scope}:${rawKey}`);
    const bucketKey = `rl:${scope}:${windowBucket}:${keyHash.slice(0, 24)}`;

    let count = 0;
    const memEntry = buckets.get(bucketKey);
    if (memEntry && memEntry.resetAtMs > currentMs) {
      count = memEntry.count;
    } else if (kv && typeof kv.get === "function") {
      const kvValue = await kv.get(bucketKey);
      if (kvValue !== null) {
        count = Number(kvValue) || 0;
      }
    }

    count += 1;
    buckets.set(bucketKey, { count, resetAtMs });

    if (kv && typeof kv.put === "function") {
      const ttlSeconds = Math.max(60, Math.ceil((resetAtMs - currentMs) / 1000));
      await kv.put(bucketKey, String(count), { expirationTtl: ttlSeconds });
    }

    const allowed = count <= normalizedLimit;
    return {
      allowed,
      scope,
      limit: normalizedLimit,
      remaining: Math.max(0, normalizedLimit - count),
      retryAfterSeconds
    };
  }

  async function checkLimits({
    clientIp,
    deviceKey,
    ipLimit = 30,
    deviceLimit = 15,
    windowMs = 60_000,
    kv = null
  }) {
    const ipResult = await checkBucket("ip", clientIp || "unknown", ipLimit, windowMs, kv);
    if (!ipResult.allowed) {
      return ipResult;
    }

    if (deviceKey) {
      const deviceResult = await checkBucket("device", deviceKey, deviceLimit, windowMs, kv);
      if (!deviceResult.allowed) {
        return deviceResult;
      }
      return {
        allowed: true,
        scope: "ok",
        limit: Math.min(ipResult.limit, deviceResult.limit),
        remaining: Math.min(ipResult.remaining, deviceResult.remaining),
        retryAfterSeconds: 0
      };
    }

    return ipResult;
  }

  return {
    checkLimits,
    clear() {
      buckets.clear();
    }
  };
}
