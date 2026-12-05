import { importVerdictPrivateKey, signVerdictEnvelope } from "./crypto.mjs";
import {
  createGooglePlayIntegrityClient,
  extractGoogleCredentials,
  GoogleIntegrityError
} from "./googleClient.mjs";
import { createRateLimiter, createReplayGuard } from "./guards.mjs";
import {
  evaluatePlayIntegrityPayload,
  RequestValidationError
} from "./policy.mjs";

const MAX_BODY_BYTES = 16_384;
const DEFAULT_PACKAGE_NAME = "app.nebulareader.mobile";
const REQUEST_HASH_PATTERN = /^[A-Za-z0-9_-]{16,128}$/;

function jsonResponse(body, status = 200, extraHeaders = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
      "X-Content-Type-Options": "nosniff",
      ...extraHeaders
    }
  });
}

function errorResponse(code, message, status = 400, extraHeaders = {}) {
  return jsonResponse({ ok: false, error: { code, message } }, status, extraHeaders);
}

function getClientIp(request) {
  const cfIp = request.headers.get("CF-Connecting-IP");
  if (cfIp) {
    return cfIp.trim();
  }
  const forwarded = request.headers.get("X-Forwarded-For");
  if (forwarded) {
    return forwarded.split(",")[0].trim();
  }
  return "unknown";
}

function parsePositiveInt(value, fallback) {
  const parsed = Number(value);
  return Number.isFinite(parsed) && parsed > 0 ? Math.floor(parsed) : fallback;
}

async function parseJsonRequestBody(request) {
  const contentType = request.headers.get("Content-Type") || "";
  if (!contentType.toLowerCase().includes("application/json")) {
    throw new RequestValidationError(
      "UNSUPPORTED_MEDIA_TYPE",
      "Content-Type must be application/json",
      415
    );
  }

  const rawText = await request.text();
  if (rawText.length === 0) {
    throw new RequestValidationError("EMPTY_BODY", "Request body cannot be empty", 400);
  }
  if (rawText.length > MAX_BODY_BYTES) {
    throw new RequestValidationError("PAYLOAD_TOO_LARGE", "Request payload exceeds limit", 413);
  }

  let body;
  try {
    body = JSON.parse(rawText);
  } catch {
    throw new RequestValidationError("INVALID_JSON", "Request body is not valid JSON", 400);
  }

  if (!body || typeof body !== "object" || Array.isArray(body)) {
    throw new RequestValidationError("INVALID_BODY", "Request body must be a JSON object", 400);
  }

  const token = typeof body.token === "string" ? body.token.trim() : "";
  if (token.length < 20 || token.length > 8192) {
    throw new RequestValidationError(
      "INVALID_TOKEN_FORMAT",
      "Field 'token' must be a non-empty Play Integrity token string",
      400
    );
  }

  const requestHash = typeof body.requestHash === "string" ? body.requestHash.trim() : "";
  if (!REQUEST_HASH_PATTERN.test(requestHash)) {
    throw new RequestValidationError(
      "INVALID_REQUEST_HASH",
      "Field 'requestHash' must be a valid SHA-256 hex or Base64Url string",
      400
    );
  }

  const appVersion =
    typeof body.appVersion === "string" && body.appVersion.trim().length > 0
      ? body.appVersion.trim().slice(0, 64)
      : null;

  const channel =
    typeof body.channel === "string" && body.channel.trim().length > 0
      ? body.channel.trim().slice(0, 32)
      : "production";

  const deviceKey =
    typeof body.deviceId === "string" && body.deviceId.trim().length > 0
      ? body.deviceId.trim().slice(0, 128)
      : (request.headers.get("X-Nebula-Device-Id") || "").trim().slice(0, 128) || null;

  return { token, requestHash, appVersion, channel, deviceKey };
}

export function createWorkerHandler({
  googleClient = null,
  replayGuard = null,
  rateLimiter = null,
  nowMs = () => Date.now(),
  fetchImpl = undefined
} = {}) {
  const client = googleClient ?? createGooglePlayIntegrityClient({ fetchImpl, nowMs });
  const replay = replayGuard ?? createReplayGuard({ nowMs });
  const limiter = rateLimiter ?? createRateLimiter({ nowMs });

  let cachedSigningKeySource = null;
  let cachedSigningKey = null;

  async function getSigningKey(env) {
    const rawKey = env?.VERDICT_SIGNING_PRIVATE_KEY_JWK;
    if (!rawKey) {
      throw new RequestValidationError(
        "BACKEND_MISCONFIGURED",
        "Verdict signing key is not configured",
        503
      );
    }
    const serializedKey = typeof rawKey === "string" ? rawKey : JSON.stringify(rawKey);
    if (cachedSigningKey && cachedSigningKeySource === serializedKey) {
      return cachedSigningKey;
    }
    cachedSigningKey = await importVerdictPrivateKey(serializedKey);
    cachedSigningKeySource = serializedKey;
    return cachedSigningKey;
  }

  async function fetch(request, env = {}) {
    const url = new URL(request.url);
    const expectedPackageName = (env.EXPECTED_PACKAGE_NAME || DEFAULT_PACKAGE_NAME).trim();

    if (url.pathname === "/health") {
      if (request.method !== "GET") {
        return errorResponse("METHOD_NOT_ALLOWED", "Use GET for /health", 405, { Allow: "GET" });
      }
      const hasGoogleCreds = Boolean(extractGoogleCredentials(env));
      const hasSigningKey = Boolean(env?.VERDICT_SIGNING_PRIVATE_KEY_JWK);
      return jsonResponse({
        ok: true,
        service: "nebula-play-integrity",
        packageName: expectedPackageName,
        configured: {
          googleCredentials: hasGoogleCreds,
          verdictSigningKey: hasSigningKey,
          kvBacking: Boolean(env?.INTEGRITY_STATE_KV)
        }
      });
    }

    if (url.pathname !== "/v1/integrity/verify") {
      return errorResponse("NOT_FOUND", "Endpoint not found", 404);
    }

    if (request.method !== "POST") {
      return errorResponse("METHOD_NOT_ALLOWED", "Use POST for /v1/integrity/verify", 405, {
        Allow: "POST"
      });
    }

    try {
      const parsed = await parseJsonRequestBody(request);
      const kv = env?.INTEGRITY_STATE_KV ?? null;

      // 1. Rate limiting por IP y dispositivo antes de consumir cuota de Google.
      const limitCheck = await limiter.checkLimits({
        clientIp: getClientIp(request),
        deviceKey: parsed.deviceKey,
        ipLimit: parsePositiveInt(env.RATE_LIMIT_IP_MAX, 30),
        deviceLimit: parsePositiveInt(env.RATE_LIMIT_DEVICE_MAX, 15),
        windowMs: parsePositiveInt(env.RATE_LIMIT_WINDOW_MS, 60_000),
        kv
      });

      if (!limitCheck.allowed) {
        return errorResponse(
          "RATE_LIMITED",
          "Too many verification requests. Please retry later.",
          429,
          {
            "Retry-After": String(limitCheck.retryAfterSeconds),
            "X-RateLimit-Remaining": "0"
          }
        );
      }

      const maxTokenAgeMs = parsePositiveInt(env.MAX_TOKEN_AGE_MS, 120_000);
      const maxFutureSkewMs = parsePositiveInt(env.MAX_FUTURE_SKEW_MS, 30_000);
      const offlineGraceDays = parsePositiveInt(env.OFFLINE_GRACE_DAYS, 7);

      // 2. Anti-replay por huella SHA-256 del token antes de llamar a Google.
      const replayTtlMs = maxTokenAgeMs + maxFutureSkewMs;
      const replayResult = await replay.consumeToken(parsed.token, replayTtlMs, kv);
      if (!replayResult.accepted) {
        return errorResponse(
          "TOKEN_REPLAYED",
          "Play Integrity token has already been used",
          409,
          { "X-RateLimit-Remaining": String(limitCheck.remaining) }
        );
      }

      // 3. Validar disponibilidad de clave de firma del servidor.
      const signingKey = await getSigningKey(env);

      // 4. Descifrar token exclusivamente en servidor contra Google Play Integrity API.
      const tokenPayload = await client.decodeIntegrityToken({
        token: parsed.token,
        packageName: expectedPackageName,
        env
      });

      // 5. Validar requestDetails y evaluar explícitamente las 7 señales.
      const verdict = evaluatePlayIntegrityPayload(tokenPayload, {
        expectedPackageName,
        expectedRequestHash: parsed.requestHash,
        allowedCertDigests: env.ALLOWED_CERT_DIGESTS ?? "",
        nowMs: nowMs(),
        maxTokenAgeMs,
        maxFutureSkewMs,
        offlineGraceDays,
        appVersion: parsed.appVersion,
        channel: parsed.channel
      });

      // 6. Firmar veredicto con ECDSA P-256 para verificación offline en el cliente.
      const signedEnvelope = await signVerdictEnvelope(verdict, {
        privateKey: signingKey,
        keyId: (env.VERDICT_KEY_ID || "nebula-v1").trim()
      });

      return jsonResponse(
        {
          ok: true,
          verdict,
          signedEnvelope
        },
        200,
        { "X-RateLimit-Remaining": String(limitCheck.remaining) }
      );
    } catch (error) {
      if (error instanceof RequestValidationError) {
        return errorResponse(error.code, error.message, error.httpStatus);
      }
      if (error instanceof GoogleIntegrityError) {
        return errorResponse(error.code, error.message, error.httpStatus);
      }
      return errorResponse(
        "INTERNAL_ERROR",
        "Unable to complete integrity verification",
        500
      );
    }
  }

  return { fetch };
}

const defaultHandler = createWorkerHandler();

export default {
  fetch(request, env, ctx) {
    return defaultHandler.fetch(request, env, ctx);
  }
};
