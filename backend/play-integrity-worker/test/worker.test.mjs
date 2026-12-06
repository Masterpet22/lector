import test from "node:test";
import assert from "node:assert/strict";

import {
  base64UrlDecode,
  createGoogleServiceAccountJwt,
  generateVerdictKeyPair,
  importVerdictPublicKey,
  utf8ToBytes,
  verifyVerdictEnvelope
} from "../src/crypto.mjs";
import { createWorkerHandler } from "../src/index.mjs";

const OFFICIAL_PACKAGE = "app.nebulareader.mobile";
const CERT_CLASSIC = "o1QyzDF0tMMoYiHq0y6i0Dx6WstwBvRZ6aeUG2oD3Rg";
const CERT_PQC = "GpgQ9ItPIfakXCoHfTzdY_iwIa-NcCRPb68tTU4u2lw";
const CERT_PREVIOUS = "FTqXHL_advc-pF24QhkbPEEo3AmfGxmzCYAx6cM-64s";
const ALLOWED_CERTS = `${CERT_CLASSIC},${CERT_PQC},${CERT_PREVIOUS}`;

const BASE_NOW_MS = Date.parse("2026-12-05T20:00:00.000Z");
const VALID_REQUEST_HASH = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

async function generateTestRsaKeyPairPem() {
  const keyPair = await crypto.subtle.generateKey(
    {
      name: "RSASSA-PKCS1-v1_5",
      modulusLength: 2048,
      publicExponent: new Uint8Array([1, 0, 1]),
      hash: "SHA-256"
    },
    true,
    ["sign", "verify"]
  );

  const pkcs8 = new Uint8Array(await crypto.subtle.exportKey("pkcs8", keyPair.privateKey));
  let binary = "";
  for (let i = 0; i < pkcs8.length; i += 1) {
    binary += String.fromCharCode(pkcs8[i]);
  }
  const b64 = btoa(binary);
  const lines = b64.match(/.{1,64}/g) ?? [];
  const privateKeyPem = `-----BEGIN PRIVATE KEY-----\n${lines.join("\n")}\n-----END PRIVATE KEY-----`;
  return { privateKeyPem, publicKey: keyPair.publicKey };
}

function createCleanTokenPayload(overrides = {}) {
  const base = {
    requestDetails: {
      requestPackageName: OFFICIAL_PACKAGE,
      requestHash: VALID_REQUEST_HASH,
      timestampMillis: String(BASE_NOW_MS - 5_000)
    },
    appIntegrity: {
      appRecognitionVerdict: "PLAY_RECOGNIZED",
      packageName: OFFICIAL_PACKAGE,
      certificateSha256Digest: [CERT_CLASSIC],
      versionCode: "9"
    },
    deviceIntegrity: {
      deviceRecognitionVerdict: ["MEETS_BASIC_INTEGRITY", "MEETS_DEVICE_INTEGRITY"],
      recentDeviceActivity: {
        deviceActivityLevel: "LEVEL_1"
      }
    },
    accountDetails: {
      appLicensingVerdict: "LICENSED"
    },
    environmentDetails: {
      playProtectVerdict: "NO_ISSUES",
      appAccessRiskVerdict: {
        appsDetected: []
      }
    }
  };

  return {
    ...base,
    ...overrides,
    requestDetails: { ...base.requestDetails, ...(overrides.requestDetails ?? {}) },
    appIntegrity: { ...base.appIntegrity, ...(overrides.appIntegrity ?? {}) },
    deviceIntegrity: {
      ...base.deviceIntegrity,
      ...(overrides.deviceIntegrity ?? {}),
      recentDeviceActivity: {
        ...base.deviceIntegrity.recentDeviceActivity,
        ...(overrides.deviceIntegrity?.recentDeviceActivity ?? {})
      }
    },
    accountDetails: { ...base.accountDetails, ...(overrides.accountDetails ?? {}) },
    environmentDetails: {
      ...base.environmentDetails,
      ...(overrides.environmentDetails ?? {}),
      appAccessRiskVerdict: {
        ...base.environmentDetails.appAccessRiskVerdict,
        ...(overrides.environmentDetails?.appAccessRiskVerdict ?? {})
      }
    }
  };
}

async function createTestHarness({
  tokenPayloadFactory = () => createCleanTokenPayload(),
  nowMs = () => BASE_NOW_MS,
  envOverrides = {},
  googleStatus = 200
} = {}) {
  const verdictKeys = await generateVerdictKeyPair();
  const rsaKeys = await generateTestRsaKeyPairPem();

  let oauthCalls = 0;
  let decodeCalls = 0;
  let lastAssertion = null;

  const mockFetch = async (url, init) => {
    const urlStr = String(url);
    if (urlStr === "https://oauth2.googleapis.com/token") {
      oauthCalls += 1;
      const params = new URLSearchParams(String(init?.body ?? ""));
      lastAssertion = params.get("assertion");
      return new Response(
        JSON.stringify({ access_token: "ya29.mock-access-token", expires_in: 3600 }),
        { status: 200, headers: { "Content-Type": "application/json" } }
      );
    }

    if (urlStr.includes(":decodeIntegrityToken")) {
      decodeCalls += 1;
      if (googleStatus !== 200) {
        return new Response(
          JSON.stringify({
            error: { code: googleStatus, message: "INTERNAL_SENSITIVE_GOOGLE_DETAIL" }
          }),
          { status: googleStatus, headers: { "Content-Type": "application/json" } }
        );
      }

      const payload = tokenPayloadFactory();
      return new Response(JSON.stringify({ tokenPayloadExternal: payload }), {
        status: 200,
        headers: { "Content-Type": "application/json" }
      });
    }

    throw new Error(`Unexpected upstream URL: ${urlStr}`);
  };

  const env = {
    EXPECTED_PACKAGE_NAME: OFFICIAL_PACKAGE,
    ALLOWED_CERT_DIGESTS: ALLOWED_CERTS,
    MAX_TOKEN_AGE_MS: "120000",
    MAX_FUTURE_SKEW_MS: "30000",
    OFFLINE_GRACE_DAYS: "7",
    RATE_LIMIT_IP_MAX: "30",
    RATE_LIMIT_DEVICE_MAX: "15",
    RATE_LIMIT_WINDOW_MS: "60000",
    VERDICT_KEY_ID: "nebula-v1",
    GOOGLE_SERVICE_ACCOUNT_EMAIL: "nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com",
    GOOGLE_SERVICE_ACCOUNT_PRIVATE_KEY: rsaKeys.privateKeyPem,
    VERDICT_SIGNING_PRIVATE_KEY_JWK: JSON.stringify(verdictKeys.privateJwk),
    ...envOverrides
  };

  const handler = createWorkerHandler({ fetchImpl: mockFetch, nowMs });

  return {
    handler,
    env,
    verdictKeys,
    rsaKeys,
    getStats: () => ({ oauthCalls, decodeCalls, lastAssertion })
  };
}

function makeVerifyRequest({
  token = "eyJhbGciOiJBMjU2S1ciLCJlbmMiOiJBMjU2R0NNIn0.mock-play-integrity-token-001",
  requestHash = VALID_REQUEST_HASH,
  appVersion = "2.1.4+9",
  channel = "production",
  deviceId = "install-abc-123",
  ip = "203.0.113.10"
} = {}) {
  return new Request("https://integrity.nebulareader.test/v1/integrity/verify", {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "CF-Connecting-IP": ip
    },
    body: JSON.stringify({ token, requestHash, appVersion, channel, deviceId })
  });
}

test("GET /health reports readiness without exposing any secrets", async () => {
  const { handler, env } = await createTestHarness();
  const res = await handler.fetch(new Request("https://integrity.nebulareader.test/health"), env);
  assert.equal(res.status, 200);
  const text = await res.text();
  const body = JSON.parse(text);

  assert.equal(body.ok, true);
  assert.equal(body.packageName, OFFICIAL_PACKAGE);
  assert.deepEqual(body.configured, {
    googleCredentials: true,
    verdictSigningKey: true,
    kvBacking: false
  });
  assert.ok(!text.includes("PRIVATE KEY"));
  assert.ok(!text.includes(env.VERDICT_SIGNING_PRIVATE_KEY_JWK));
});

test("Clean 7-signal token passes, caches OAuth token, verifies RS256 JWT and ES256 SPKI signature, detects tampering", async () => {
  const { handler, env, verdictKeys, rsaKeys, getStats } = await createTestHarness();

  const res = await handler.fetch(makeVerifyRequest({ token: "token-clean-pass-000000000001" }), env);
  assert.equal(res.status, 200);
  const rawText = await res.text();
  const body = JSON.parse(rawText);

  assert.equal(body.ok, true);
  assert.equal(body.verdict.action, "Allow");
  assert.equal(body.verdict.remediationDialog, "None");
  assert.equal(body.verdict.allowLocalReading, true);
  assert.equal(body.verdict.allowOnlineFeatures, true);
  assert.equal(body.verdict.findings.length, 0);
  assert.equal(body.verdict.requestHash, VALID_REQUEST_HASH);
  assert.equal(body.verdict.evaluatedAtUtc, "2026-12-05T20:00:00.000Z");
  assert.equal(body.verdict.validUntilUtc, "2026-12-12T20:00:00.000Z");
  assert.deepEqual(body.verdict.signals, {
    playLicensing: "Licensed",
    appIntegrity: "PlayRecognized",
    matchesOfficialCertificate: true,
    deviceIntegrity: "MeetsDeviceIntegrity",
    virtualIntegrity: "NotVirtual",
    recentDeviceActivity: "Level1",
    playProtectState: "NoIssues",
    appAccessRisk: "None"
  });

  // Never leaks raw Google payload or credentials
  assert.ok(!rawText.includes("tokenPayloadExternal"));
  assert.ok(!rawText.includes("certificateSha256Digest"));
  assert.ok(!rawText.includes(CERT_CLASSIC));
  assert.ok(!rawText.includes("PRIVATE KEY"));

  // Verify Google Service Account RS256 JWT assertion with real RSA public key
  const { oauthCalls, decodeCalls, lastAssertion } = getStats();
  assert.equal(oauthCalls, 1);
  assert.equal(decodeCalls, 1);
  const [jwtHeader, jwtPayload, jwtSig] = lastAssertion.split(".");
  const jwtValid = await crypto.subtle.verify(
    "RSASSA-PKCS1-v1_5",
    rsaKeys.publicKey,
    base64UrlDecode(jwtSig),
    utf8ToBytes(`${jwtHeader}.${jwtPayload}`)
  );
  assert.equal(jwtValid, true);

  // Verify ECDSA P-256 verdict signature using SPKI Base64 (exact format .NET ECDsa will use)
  const spkiPublicKey = await importVerdictPublicKey(verdictKeys.publicSpkiBase64);
  const verified = await verifyVerdictEnvelope(body.signedEnvelope, spkiPublicKey);
  assert.equal(verified.valid, true);
  assert.deepEqual(verified.verdict, body.verdict);

  // Verify tamper detection
  const tamperedEnvelope = {
    ...body.signedEnvelope,
    payload: body.signedEnvelope.payload.slice(0, -2) + "AA"
  };
  const tamperedResult = await verifyVerdictEnvelope(tamperedEnvelope, spkiPublicKey);
  assert.equal(tamperedResult.valid, false);

  // Second distinct token reuses cached OAuth2 access token
  const res2 = await handler.fetch(makeVerifyRequest({ token: "token-clean-pass-000000000002" }), env);
  assert.equal(res2.status, 200);
  assert.equal(getStats().oauthCalls, 1);
  assert.equal(getStats().decodeCalls, 2);
});

test("Signal 1 (PlayLicensing): UNLICENSED triggers Remediate + GetLicensed and UNEVALUATED triggers Warn", async () => {
  const unlicensedHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({ accountDetails: { appLicensingVerdict: "UNLICENSED" } })
  });
  const res1 = await unlicensedHarness.handler.fetch(
    makeVerifyRequest({ token: "token-unlicensed-000000000001" }),
    unlicensedHarness.env
  );
  const body1 = await res1.json();
  assert.equal(res1.status, 200);
  assert.equal(body1.verdict.action, "Remediate");
  assert.equal(body1.verdict.remediationDialog, "GetLicensed");
  assert.equal(body1.verdict.allowLocalReading, true);
  assert.equal(body1.verdict.allowOnlineFeatures, false);
  assert.equal(body1.verdict.validUntilUtc, body1.verdict.evaluatedAtUtc);
  assert.equal(body1.verdict.findings[0].code, "LICENSING_UNLICENSED");

  const unevalHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({ accountDetails: { appLicensingVerdict: "UNEVALUATED" } })
  });
  const res2 = await unevalHarness.handler.fetch(
    makeVerifyRequest({ token: "token-licensing-uneval-000001" }),
    unevalHarness.env
  );
  const body2 = await res2.json();
  assert.equal(body2.verdict.action, "Warn");
  assert.equal(body2.verdict.allowOnlineFeatures, true);
  assert.equal(body2.verdict.findings[0].code, "LICENSING_UNEVALUATED");
});

test("Signal 2 (AppIntegrity): accepts all 3 official Play App Signing certs and restricts tampered certs or unrecognized versions", async () => {
  for (const cert of [CERT_CLASSIC, CERT_PQC, CERT_PREVIOUS]) {
    const h = await createTestHarness({
      tokenPayloadFactory: () =>
        createCleanTokenPayload({ appIntegrity: { certificateSha256Digest: [cert] } })
    });
    const res = await h.handler.fetch(
      makeVerifyRequest({ token: `token-cert-${cert.slice(0, 12)}-000001` }),
      h.env
    );
    const body = await res.json();
    assert.equal(body.verdict.action, "Allow");
    assert.equal(body.verdict.signals.matchesOfficialCertificate, true);
  }

  const wrongCertHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        appIntegrity: { certificateSha256Digest: ["FAKE_SIGNING_CERT_DIGEST_1234567890"] }
      })
  });
  const resWrongCert = await wrongCertHarness.handler.fetch(
    makeVerifyRequest({ token: "token-wrong-cert-000000000001" }),
    wrongCertHarness.env
  );
  const bodyWrongCert = await resWrongCert.json();
  assert.equal(bodyWrongCert.verdict.action, "Restrict");
  assert.equal(bodyWrongCert.verdict.allowOnlineFeatures, false);
  assert.equal(bodyWrongCert.verdict.findings[0].code, "APP_CERTIFICATE_MISMATCH");

  const unrecHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        appIntegrity: {
          appRecognitionVerdict: "UNRECOGNIZED_VERSION",
          certificateSha256Digest: [CERT_CLASSIC]
        }
      })
  });
  const resUnrec = await unrecHarness.handler.fetch(
    makeVerifyRequest({ token: "token-unrecognized-0000000001" }),
    unrecHarness.env
  );
  const bodyUnrec = await resUnrec.json();
  assert.equal(bodyUnrec.verdict.action, "Restrict");
  assert.equal(bodyUnrec.verdict.findings[0].code, "APP_UNRECOGNIZED_VERSION");
});

test("Signals 3 & 4 (DeviceIntegrity & VirtualIntegrity): Play Games for PC allowed cleanly; Basic-only warns; empty restricts", async () => {
  // Play Games for PC (MEETS_VIRTUAL_INTEGRITY only)
  const virtualHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        deviceIntegrity: { deviceRecognitionVerdict: ["MEETS_VIRTUAL_INTEGRITY"] }
      })
  });
  const resVirtual = await virtualHarness.handler.fetch(
    makeVerifyRequest({ token: "token-play-games-pc-000000001" }),
    virtualHarness.env
  );
  const bodyVirtual = await resVirtual.json();
  assert.equal(bodyVirtual.verdict.action, "Allow");
  assert.equal(bodyVirtual.verdict.findings.length, 0);
  assert.equal(bodyVirtual.verdict.signals.deviceIntegrity, "MeetsVirtualIntegrity");
  assert.equal(bodyVirtual.verdict.signals.virtualIntegrity, "MeetsVirtualIntegrity");

  // Basic only -> Warn
  const basicHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        deviceIntegrity: { deviceRecognitionVerdict: ["MEETS_BASIC_INTEGRITY"] }
      })
  });
  const resBasic = await basicHarness.handler.fetch(
    makeVerifyRequest({ token: "token-basic-only-000000000001" }),
    basicHarness.env
  );
  const bodyBasic = await resBasic.json();
  assert.equal(bodyBasic.verdict.action, "Warn");
  assert.equal(bodyBasic.verdict.findings[0].code, "DEVICE_INTEGRITY_BASIC_ONLY");

  // Empty -> Restrict
  const failedHarness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        deviceIntegrity: { deviceRecognitionVerdict: [] }
      })
  });
  const resFailed = await failedHarness.handler.fetch(
    makeVerifyRequest({ token: "token-device-failed-000000001" }),
    failedHarness.env
  );
  const bodyFailed = await resFailed.json();
  assert.equal(bodyFailed.verdict.action, "Restrict");
  assert.equal(bodyFailed.verdict.findings[0].code, "DEVICE_INTEGRITY_FAILED");
});

test("Signals 5, 6 & 7 (RecentDeviceActivity, PlayProtectState, AppAccessRisk) evaluate accurately", async () => {
  // Signal 5: LEVEL_3 -> Warn, LEVEL_4 -> Restrict
  const level3Harness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        deviceIntegrity: { recentDeviceActivity: { deviceActivityLevel: "LEVEL_3" } }
      })
  });
  const bodyL3 = await (
    await level3Harness.handler.fetch(
      makeVerifyRequest({ token: "token-activity-level3-0000001" }),
      level3Harness.env
    )
  ).json();
  assert.equal(bodyL3.verdict.action, "Warn");
  assert.equal(bodyL3.verdict.findings[0].code, "DEVICE_ACTIVITY_ELEVATED");

  const level4Harness = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        deviceIntegrity: { recentDeviceActivity: { deviceActivityLevel: "LEVEL_4" } }
      })
  });
  const bodyL4 = await (
    await level4Harness.handler.fetch(
      makeVerifyRequest({ token: "token-activity-level4-0000001" }),
      level4Harness.env
    )
  ).json();
  assert.equal(bodyL4.verdict.action, "Restrict");
  assert.equal(bodyL4.verdict.findings[0].code, "DEVICE_ACTIVITY_ANOMALOUS");

  // Signal 6: POSSIBLE_RISK -> Warn, MEDIUM_RISK/HIGH_RISK -> Restrict
  const ppPossible = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({ environmentDetails: { playProtectVerdict: "POSSIBLE_RISK" } })
  });
  const bodyPpPossible = await (
    await ppPossible.handler.fetch(
      makeVerifyRequest({ token: "token-pp-possible-00000000001" }),
      ppPossible.env
    )
  ).json();
  assert.equal(bodyPpPossible.verdict.action, "Warn");
  assert.equal(bodyPpPossible.verdict.findings[0].code, "PLAY_PROTECT_POSSIBLE_RISK");

  const ppHigh = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({ environmentDetails: { playProtectVerdict: "HIGH_RISK" } })
  });
  const bodyPpHigh = await (
    await ppHigh.handler.fetch(
      makeVerifyRequest({ token: "token-pp-high-000000000000001" }),
      ppHigh.env
    )
  ).json();
  assert.equal(bodyPpHigh.verdict.action, "Restrict");
  assert.equal(bodyPpHigh.verdict.findings[0].code, "PLAY_PROTECT_HIGH_RISK");

  // Signal 7: KNOWN_OVERLAYS -> Warn; UNKNOWN_CAPTURING -> Remediate + CloseUnknownAccessRisk
  const knownOverlay = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        environmentDetails: { appAccessRiskVerdict: { appsDetected: ["KNOWN_OVERLAYS"] } }
      })
  });
  const bodyKnown = await (
    await knownOverlay.handler.fetch(
      makeVerifyRequest({ token: "token-known-overlay-000000001" }),
      knownOverlay.env
    )
  ).json();
  assert.equal(bodyKnown.verdict.action, "Warn");
  assert.equal(bodyKnown.verdict.remediationDialog, "None");
  assert.equal(bodyKnown.verdict.findings[0].code, "APP_ACCESS_RISK_KNOWN_ACTIVE");

  const unknownCap = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        environmentDetails: { appAccessRiskVerdict: { appsDetected: ["UNKNOWN_CAPTURING"] } }
      })
  });
  const bodyUnknown = await (
    await unknownCap.handler.fetch(
      makeVerifyRequest({ token: "token-unknown-capture-0000001" }),
      unknownCap.env
    )
  ).json();
  assert.equal(bodyUnknown.verdict.action, "Remediate");
  assert.equal(bodyUnknown.verdict.remediationDialog, "CloseUnknownAccessRisk");
  assert.equal(bodyUnknown.verdict.allowOnlineFeatures, false);
});

test("Multi-signal aggregation chooses highest severity action and highest priority remediation dialog", async () => {
  const h = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        accountDetails: { appLicensingVerdict: "UNLICENSED" },
        environmentDetails: {
          playProtectVerdict: "HIGH_RISK",
          appAccessRiskVerdict: { appsDetected: ["UNKNOWN_CONTROLLING"] }
        }
      })
  });

  const res = await h.handler.fetch(makeVerifyRequest({ token: "token-multi-signal-0000000001" }), h.env);
  const body = await res.json();
  assert.equal(res.status, 200);
  assert.equal(body.verdict.action, "Restrict");
  assert.equal(body.verdict.remediationDialog, "GetLicensed");
  assert.equal(body.verdict.allowLocalReading, true);
  assert.equal(body.verdict.allowOnlineFeatures, false);
  assert.equal(body.verdict.findings.length, 3);
});

test("requestDetails strict checks reject mismatched package, mismatched hash, expired token, and future timestamp", async () => {
  const badPkg = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        requestDetails: { requestPackageName: "com.cloned.nebulareader" }
      })
  });
  const resPkg = await badPkg.handler.fetch(
    makeVerifyRequest({ token: "token-bad-pkg-000000000000001" }),
    badPkg.env
  );
  assert.equal(resPkg.status, 400);
  assert.equal((await resPkg.json()).error.code, "REQUEST_PACKAGE_MISMATCH");

  const badHash = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        requestDetails: {
          requestHash: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
        }
      })
  });
  const resHash = await badHash.handler.fetch(
    makeVerifyRequest({ token: "token-bad-hash-00000000000001" }),
    badHash.env
  );
  assert.equal(resHash.status, 400);
  assert.equal((await resHash.json()).error.code, "REQUEST_HASH_MISMATCH");

  const expired = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        requestDetails: { timestampMillis: String(BASE_NOW_MS - 125_000) }
      })
  });
  const resExpired = await expired.handler.fetch(
    makeVerifyRequest({ token: "token-expired-000000000000001" }),
    expired.env
  );
  assert.equal(resExpired.status, 400);
  assert.equal((await resExpired.json()).error.code, "TOKEN_EXPIRED");

  const future = await createTestHarness({
    tokenPayloadFactory: () =>
      createCleanTokenPayload({
        requestDetails: { timestampMillis: String(BASE_NOW_MS + 60_000) }
      })
  });
  const resFuture = await future.handler.fetch(
    makeVerifyRequest({ token: "token-future-0000000000000001" }),
    future.env
  );
  assert.equal(resFuture.status, 400);
  assert.equal((await resFuture.json()).error.code, "TOKEN_TIMESTAMP_FUTURE");
});

test("Anti-replay rejects reused tokens with 409 before calling Google API (including across KV-backed isolates)", async () => {
  const { handler, env, getStats } = await createTestHarness();
  const token = "token-replayed-exactly-once-0001";

  const first = await handler.fetch(makeVerifyRequest({ token }), env);
  assert.equal(first.status, 200);
  assert.equal(getStats().decodeCalls, 1);

  const second = await handler.fetch(makeVerifyRequest({ token }), env);
  assert.equal(second.status, 409);
  assert.equal((await second.json()).error.code, "TOKEN_REPLAYED");
  assert.equal(getStats().decodeCalls, 1);

  // Simulated Cloudflare KV shared between two separate worker isolates
  const kvStore = new Map();
  const mockKv = {
    async get(k) {
      return kvStore.has(k) ? kvStore.get(k) : null;
    },
    async put(k, v) {
      kvStore.set(k, v);
    }
  };
  const iso1 = await createTestHarness({ envOverrides: { INTEGRITY_STATE_KV: mockKv } });
  const iso2 = await createTestHarness({ envOverrides: { INTEGRITY_STATE_KV: mockKv } });
  const kvToken = "token-shared-kv-replay-000000001";

  const r1 = await iso1.handler.fetch(makeVerifyRequest({ token: kvToken }), iso1.env);
  assert.equal(r1.status, 200);
  const r2 = await iso2.handler.fetch(makeVerifyRequest({ token: kvToken }), iso2.env);
  assert.equal(r2.status, 409);
  assert.equal(iso2.getStats().decodeCalls, 0);
});

test("Rate limiter enforces per-IP and per-device limits with 429 and Retry-After without burning Google quota", async () => {
  const { handler, env, getStats } = await createTestHarness({
    envOverrides: {
      RATE_LIMIT_IP_MAX: "3",
      RATE_LIMIT_DEVICE_MAX: "2"
    }
  });

  // Device limit is 2: 3rd request from same device (even from a new IP) must be 429
  const r1 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-00000000000000000001", deviceId: "dev-A", ip: "198.51.100.1" }),
    env
  );
  const r2 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-00000000000000000002", deviceId: "dev-A", ip: "198.51.100.2" }),
    env
  );
  const r3 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-00000000000000000003", deviceId: "dev-A", ip: "198.51.100.3" }),
    env
  );
  assert.equal(r1.status, 200);
  assert.equal(r2.status, 200);
  assert.equal(r3.status, 429);
  assert.ok(Number(r3.headers.get("Retry-After")) >= 1);
  assert.equal(getStats().decodeCalls, 2);

  // IP limit is 3: 4th request from same IP with different devices must be 429
  const ip1 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-ip-00000000000000001", deviceId: "dev-1", ip: "198.51.100.99" }),
    env
  );
  const ip2 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-ip-00000000000000002", deviceId: "dev-2", ip: "198.51.100.99" }),
    env
  );
  const ip3 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-ip-00000000000000003", deviceId: "dev-3", ip: "198.51.100.99" }),
    env
  );
  const ip4 = await handler.fetch(
    makeVerifyRequest({ token: "token-rl-ip-00000000000000004", deviceId: "dev-4", ip: "198.51.100.99" }),
    env
  );
  assert.equal(ip1.status, 200);
  assert.equal(ip2.status, 200);
  assert.equal(ip3.status, 200);
  assert.equal(ip4.status, 429);
  assert.equal(getStats().decodeCalls, 5);
});

test("Upstream Google errors and GOOGLE_SERVICE_ACCOUNT_JSON secret work safely without leaking internal details", async () => {
  const rsaKeys = await generateTestRsaKeyPairPem();
  const saJson = JSON.stringify({
    client_email: "nebula-play-integrity-verifier@nebula-reader-integrity.iam.gserviceaccount.com",
    private_key: rsaKeys.privateKeyPem
  });

  const okJsonSecret = await createTestHarness({
    envOverrides: {
      GOOGLE_SERVICE_ACCOUNT_EMAIL: "",
      GOOGLE_SERVICE_ACCOUNT_PRIVATE_KEY: "",
      GOOGLE_SERVICE_ACCOUNT_JSON: saJson
    }
  });
  const resOk = await okJsonSecret.handler.fetch(
    makeVerifyRequest({ token: "token-json-secret-00000000001" }),
    okJsonSecret.env
  );
  assert.equal(resOk.status, 200);

  const google500 = await createTestHarness({ googleStatus: 500 });
  const resErr = await google500.handler.fetch(
    makeVerifyRequest({ token: "token-google-500-000000000001" }),
    google500.env
  );
  assert.equal(resErr.status, 502);
  const errText = await resErr.text();
  assert.ok(!errText.includes("INTERNAL_SENSITIVE_GOOGLE_DETAIL"));
  assert.equal(JSON.parse(errText).error.code, "GOOGLE_UPSTREAM_ERROR");
});

test("createGoogleServiceAccountJwt rejects missing credentials", async () => {
  await assert.rejects(
    () => createGoogleServiceAccountJwt({ clientEmail: "", privateKeyPem: "" }),
    /Missing Google service account credentials/
  );
});

test("Store listing MEETS_DEVICE_INTEGRITY alignment: certified and virtual pass, basic warns, empty restricts while keeping local reading", async () => {
  const cases = [
    { verdicts: ["MEETS_BASIC_INTEGRITY", "MEETS_DEVICE_INTEGRITY"], action: "Allow", online: true },
    { verdicts: ["MEETS_STRONG_INTEGRITY"], action: "Allow", online: true },
    { verdicts: ["MEETS_VIRTUAL_INTEGRITY"], action: "Allow", online: true },
    { verdicts: ["MEETS_BASIC_INTEGRITY"], action: "Warn", online: true },
    { verdicts: [], action: "Restrict", online: false }
  ];

  for (let i = 0; i < cases.length; i += 1) {
    const c = cases[i];
    const h = await createTestHarness({
      tokenPayloadFactory: () =>
        createCleanTokenPayload({
          deviceIntegrity: { deviceRecognitionVerdict: c.verdicts }
        })
    });
    const res = await h.handler.fetch(
      makeVerifyRequest({ token: `token-store-align-0000000000${i}` }),
      h.env
    );
    assert.equal(res.status, 200);
    const body = await res.json();
    assert.equal(body.verdict.action, c.action);
    assert.equal(body.verdict.allowOnlineFeatures, c.online);
    assert.equal(body.verdict.allowLocalReading, true);
  }
});
