// Criptografía pura sobre Web Crypto API (compatible con Cloudflare Workers y Node 20+).
// Cero dependencias externas.

const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder();

export function utf8ToBytes(value) {
  return textEncoder.encode(value);
}

export function bytesToUtf8(bytes) {
  return textDecoder.decode(bytes);
}

export function base64UrlEncode(input) {
  const bytes = input instanceof Uint8Array ? input : new Uint8Array(input);
  let binary = "";
  for (let i = 0; i < bytes.length; i += 1) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

export function base64UrlDecode(base64Url) {
  if (typeof base64Url !== "string" || base64Url.length === 0) {
    throw new Error("Invalid Base64Url string");
  }
  const normalized = base64Url.replace(/-/g, "+").replace(/_/g, "/");
  const padLength = (4 - (normalized.length % 4)) % 4;
  const padded = normalized + "=".repeat(padLength);
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

export function constantTimeEqual(a, b) {
  if (typeof a !== "string" || typeof b !== "string") {
    return false;
  }
  const bytesA = utf8ToBytes(a);
  const bytesB = utf8ToBytes(b);
  if (bytesA.length !== bytesB.length) {
    return false;
  }
  let diff = 0;
  for (let i = 0; i < bytesA.length; i += 1) {
    diff |= bytesA[i] ^ bytesB[i];
  }
  return diff === 0;
}

export async function sha256Hex(input) {
  const bytes = typeof input === "string" ? utf8ToBytes(input) : new Uint8Array(input);
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
  let hex = "";
  for (let i = 0; i < digest.length; i += 1) {
    hex += digest[i].toString(16).padStart(2, "0");
  }
  return hex;
}

export function pemToBytes(pem) {
  if (typeof pem !== "string" || pem.trim().length === 0) {
    throw new Error("PEM key is empty");
  }
  const cleaned = pem
    .replace(/\\n/g, "\n")
    .replace(/-----BEGIN [^-]+-----/g, "")
    .replace(/-----END [^-]+-----/g, "")
    .replace(/\s+/g, "");
  const binary = atob(cleaned);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i += 1) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

export async function importRsaPkcs8PrivateKey(pem) {
  const keyBytes = pemToBytes(pem);
  return crypto.subtle.importKey(
    "pkcs8",
    keyBytes.buffer,
    { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" },
    false,
    ["sign"]
  );
}

export async function createGoogleServiceAccountJwt({
  clientEmail,
  privateKeyPem,
  scope = "https://www.googleapis.com/auth/playintegrity",
  tokenUri = "https://oauth2.googleapis.com/token",
  nowSeconds = Math.floor(Date.now() / 1000)
}) {
  if (!clientEmail || !privateKeyPem) {
    throw new Error("Missing Google service account credentials");
  }

  const header = { alg: "RS256", typ: "JWT" };
  const payload = {
    iss: clientEmail,
    scope,
    aud: tokenUri,
    iat: nowSeconds,
    exp: nowSeconds + 3600
  };

  const encodedHeader = base64UrlEncode(utf8ToBytes(JSON.stringify(header)));
  const encodedPayload = base64UrlEncode(utf8ToBytes(JSON.stringify(payload)));
  const signingInput = `${encodedHeader}.${encodedPayload}`;

  const privateKey = await importRsaPkcs8PrivateKey(privateKeyPem);
  const signature = await crypto.subtle.sign(
    "RSASSA-PKCS1-v1_5",
    privateKey,
    utf8ToBytes(signingInput)
  );

  return `${signingInput}.${base64UrlEncode(new Uint8Array(signature))}`;
}

export async function importVerdictPrivateKey(jwkOrJson) {
  const jwk = typeof jwkOrJson === "string" ? JSON.parse(jwkOrJson) : jwkOrJson;
  if (!jwk || jwk.kty !== "EC" || jwk.crv !== "P-256" || !jwk.d) {
    throw new Error("Invalid ECDSA P-256 private JWK");
  }
  return crypto.subtle.importKey(
    "jwk",
    jwk,
    { name: "ECDSA", namedCurve: "P-256" },
    false,
    ["sign"]
  );
}

export async function importVerdictPublicKey(keyInput) {
  if (typeof keyInput === "object" && keyInput !== null && keyInput.kty === "EC") {
    return crypto.subtle.importKey(
      "jwk",
      keyInput,
      { name: "ECDSA", namedCurve: "P-256" },
      false,
      ["verify"]
    );
  }

  if (typeof keyInput === "string") {
    const trimmed = keyInput.trim();
    if (trimmed.startsWith("{")) {
      const parsed = JSON.parse(trimmed);
      return importVerdictPublicKey(parsed);
    }
    const spkiBytes = trimmed.includes("BEGIN PUBLIC KEY")
      ? pemToBytes(trimmed)
      : base64UrlDecode(trimmed.replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, ""));
    return crypto.subtle.importKey(
      "spki",
      spkiBytes.buffer,
      { name: "ECDSA", namedCurve: "P-256" },
      false,
      ["verify"]
    );
  }

  throw new Error("Unsupported public key format");
}

/**
 * Firma el veredicto con ECDSA P-256 (SHA-256, formato IEEE P1363 de 64 bytes).
 * Compatible de forma nativa con .NET `ECDsa.VerifyData(..., DSASignatureFormat.IeeeP1363FixedFieldConcatenation)`.
 */
export async function signVerdictEnvelope(verdictObject, { privateKey, keyId = "nebula-v1" }) {
  const payloadJson = JSON.stringify(verdictObject);
  const payloadBase64Url = base64UrlEncode(utf8ToBytes(payloadJson));
  const signatureBuffer = await crypto.subtle.sign(
    { name: "ECDSA", hash: "SHA-256" },
    privateKey,
    utf8ToBytes(payloadBase64Url)
  );

  return {
    alg: "ES256",
    keyId,
    payload: payloadBase64Url,
    signature: base64UrlEncode(new Uint8Array(signatureBuffer))
  };
}

export async function verifyVerdictEnvelope(envelope, publicKey) {
  if (
    !envelope ||
    envelope.alg !== "ES256" ||
    typeof envelope.payload !== "string" ||
    typeof envelope.signature !== "string"
  ) {
    return { valid: false, verdict: null };
  }

  const signatureBytes = base64UrlDecode(envelope.signature);
  const valid = await crypto.subtle.verify(
    { name: "ECDSA", hash: "SHA-256" },
    publicKey,
    signatureBytes,
    utf8ToBytes(envelope.payload)
  );

  if (!valid) {
    return { valid: false, verdict: null };
  }

  const verdict = JSON.parse(bytesToUtf8(base64UrlDecode(envelope.payload)));
  return { valid: true, verdict };
}

export async function generateVerdictKeyPair() {
  const keyPair = await crypto.subtle.generateKey(
    { name: "ECDSA", namedCurve: "P-256" },
    true,
    ["sign", "verify"]
  );

  const privateJwk = await crypto.subtle.exportKey("jwk", keyPair.privateKey);
  const publicJwk = await crypto.subtle.exportKey("jwk", keyPair.publicKey);
  const spkiBuffer = await crypto.subtle.exportKey("spki", keyPair.publicKey);
  const spkiBytes = new Uint8Array(spkiBuffer);

  let binary = "";
  for (let i = 0; i < spkiBytes.length; i += 1) {
    binary += String.fromCharCode(spkiBytes[i]);
  }
  const spkiStandardBase64 = btoa(binary);
  const pemLines = spkiStandardBase64.match(/.{1,64}/g) ?? [];
  const publicSpkiPem = `-----BEGIN PUBLIC KEY-----\n${pemLines.join("\n")}\n-----END PUBLIC KEY-----`;

  return {
    privateJwk,
    publicJwk,
    publicSpkiBase64: spkiStandardBase64,
    publicSpkiPem
  };
}
