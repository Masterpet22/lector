import { createGoogleServiceAccountJwt } from "./crypto.mjs";

const OAUTH_TOKEN_URI = "https://oauth2.googleapis.com/token";
const PLAY_INTEGRITY_SCOPE = "https://www.googleapis.com/auth/playintegrity";
const DEFAULT_TIMEOUT_MS = 10_000;

export class GoogleIntegrityError extends Error {
  constructor(code, httpStatus, message) {
    super(message);
    this.name = "GoogleIntegrityError";
    this.code = code;
    this.httpStatus = httpStatus;
  }
}

export function extractGoogleCredentials(env) {
  if (env?.GOOGLE_SERVICE_ACCOUNT_JSON) {
    let parsed;
    try {
      parsed =
        typeof env.GOOGLE_SERVICE_ACCOUNT_JSON === "string"
          ? JSON.parse(env.GOOGLE_SERVICE_ACCOUNT_JSON)
          : env.GOOGLE_SERVICE_ACCOUNT_JSON;
    } catch {
      throw new GoogleIntegrityError(
        "BACKEND_MISCONFIGURED",
        503,
        "Google service account JSON secret is malformed"
      );
    }

    if (parsed?.client_email && parsed?.private_key) {
      return {
        clientEmail: String(parsed.client_email).trim(),
        privateKeyPem: String(parsed.private_key),
        tokenUri: String(parsed.token_uri || OAUTH_TOKEN_URI)
      };
    }
  }

  const clientEmail = env?.GOOGLE_SERVICE_ACCOUNT_EMAIL?.trim();
  const privateKeyPem = env?.GOOGLE_SERVICE_ACCOUNT_PRIVATE_KEY;

  if (!clientEmail || !privateKeyPem) {
    return null;
  }

  return {
    clientEmail,
    privateKeyPem: String(privateKeyPem),
    tokenUri: OAUTH_TOKEN_URI
  };
}

export function createGooglePlayIntegrityClient({
  fetchImpl = globalThis.fetch.bind(globalThis),
  nowMs = () => Date.now(),
  timeoutMs = DEFAULT_TIMEOUT_MS
} = {}) {
  let cachedToken = null;

  async function getAccessToken(env) {
    const creds = extractGoogleCredentials(env);
    if (!creds) {
      throw new GoogleIntegrityError(
        "BACKEND_MISCONFIGURED",
        503,
        "Google Play Integrity service account credentials are not configured"
      );
    }

    const currentMs = nowMs();
    if (
      cachedToken &&
      cachedToken.clientEmail === creds.clientEmail &&
      cachedToken.expiresAtMs - 60_000 > currentMs
    ) {
      return cachedToken.accessToken;
    }

    const assertion = await createGoogleServiceAccountJwt({
      clientEmail: creds.clientEmail,
      privateKeyPem: creds.privateKeyPem,
      scope: PLAY_INTEGRITY_SCOPE,
      tokenUri: creds.tokenUri,
      nowSeconds: Math.floor(currentMs / 1000)
    });

    const body = new URLSearchParams({
      grant_type: "urn:ietf:params:oauth:grant-type:jwt-bearer",
      assertion
    });

    let response;
    try {
      response = await fetchImpl(creds.tokenUri, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: body.toString(),
        signal: AbortSignal.timeout(timeoutMs)
      });
    } catch {
      throw new GoogleIntegrityError(
        "GOOGLE_UPSTREAM_UNREACHABLE",
        502,
        "Unable to contact Google OAuth endpoint"
      );
    }

    if (!response.ok) {
      throw new GoogleIntegrityError(
        "GOOGLE_AUTH_FAILED",
        502,
        "Google service account authentication failed"
      );
    }

    const data = await response.json();
    if (!data?.access_token) {
      throw new GoogleIntegrityError(
        "GOOGLE_AUTH_FAILED",
        502,
        "Google OAuth response missing access token"
      );
    }

    const expiresInSeconds = Number(data.expires_in) || 3600;
    cachedToken = {
      clientEmail: creds.clientEmail,
      accessToken: data.access_token,
      expiresAtMs: currentMs + expiresInSeconds * 1000
    };

    return cachedToken.accessToken;
  }

  async function decodeIntegrityToken({ token, packageName, env }) {
    const accessToken = await getAccessToken(env);
    const url = `https://playintegrity.googleapis.com/v1/${encodeURIComponent(packageName)}:decodeIntegrityToken`;

    let response;
    try {
      response = await fetchImpl(url, {
        method: "POST",
        headers: {
          Authorization: `Bearer ${accessToken}`,
          "Content-Type": "application/json"
        },
        body: JSON.stringify({ integrity_token: token }),
        signal: AbortSignal.timeout(timeoutMs)
      });
    } catch {
      throw new GoogleIntegrityError(
        "GOOGLE_UPSTREAM_UNREACHABLE",
        502,
        "Unable to contact Google Play Integrity API"
      );
    }

    if (response.status === 400) {
      throw new GoogleIntegrityError(
        "INVALID_INTEGRITY_TOKEN",
        400,
        "Play Integrity token was rejected by Google"
      );
    }

    if (response.status === 429) {
      throw new GoogleIntegrityError(
        "GOOGLE_RATE_LIMITED",
        503,
        "Play Integrity upstream quota temporarily exceeded"
      );
    }

    if (!response.ok) {
      throw new GoogleIntegrityError(
        "GOOGLE_UPSTREAM_ERROR",
        502,
        "Play Integrity API returned an unexpected status"
      );
    }

    const decoded = await response.json();
    if (!decoded || typeof decoded.tokenPayloadExternal !== "object" || decoded.tokenPayloadExternal === null) {
      throw new GoogleIntegrityError(
        "INVALID_GOOGLE_PAYLOAD",
        502,
        "Play Integrity API response missing tokenPayloadExternal"
      );
    }

    return decoded.tokenPayloadExternal;
  }

  return {
    getAccessToken,
    decodeIntegrityToken,
    clearCache() {
      cachedToken = null;
    }
  };
}
