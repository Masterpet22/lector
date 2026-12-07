import { constantTimeEqual } from "./crypto.mjs";

export const ACTION_RANK = Object.freeze({
  Allow: 0,
  Warn: 1,
  Remediate: 2,
  Restrict: 3
});

export const REMEDIATION_RANK = Object.freeze({
  None: 0,
  CloseAllAccessRisk: 1,
  CloseUnknownAccessRisk: 2,
  GetLicensed: 3
});

export class RequestValidationError extends Error {
  constructor(code, message, httpStatus = 400) {
    super(message);
    this.name = "RequestValidationError";
    this.code = code;
    this.httpStatus = httpStatus;
  }
}

export function normalizeCertDigest(digest) {
  return String(digest ?? "")
    .trim()
    .replace(/\+/g, "-")
    .replace(/\//g, "_")
    .replace(/=+$/g, "");
}

export function parseAllowedCertDigests(rawList) {
  if (Array.isArray(rawList)) {
    return rawList.map(normalizeCertDigest).filter(Boolean);
  }
  return String(rawList ?? "")
    .split(",")
    .map(normalizeCertDigest)
    .filter(Boolean);
}

/**
 * Validación estricta de `requestDetails` según Fase 2 y docs/PLAY_INTEGRITY_POLITICA.md:
 * - Coincidencia exacta de `requestPackageName`
 * - Coincidencia exacta (tiempo constante) de `requestHash`
 * - Frescura estricta de `timestampMillis` (<= maxTokenAgeMs y sesgo futuro <= maxFutureSkewMs)
 */
export function validateRequestDetails(tokenPayload, {
  expectedPackageName,
  expectedRequestHash,
  nowMs = Date.now(),
  maxTokenAgeMs = 120_000,
  maxFutureSkewMs = 30_000
}) {
  const details = tokenPayload?.requestDetails;
  if (!details || typeof details !== "object") {
    throw new RequestValidationError(
      "MISSING_REQUEST_DETAILS",
      "Token payload is missing requestDetails"
    );
  }

  if (details.requestPackageName !== expectedPackageName) {
    throw new RequestValidationError(
      "REQUEST_PACKAGE_MISMATCH",
      "Token requestPackageName does not match expected application package"
    );
  }

  const tokenHash = typeof details.requestHash === "string" ? details.requestHash.trim() : "";
  if (!tokenHash || !constantTimeEqual(tokenHash, expectedRequestHash)) {
    throw new RequestValidationError(
      "REQUEST_HASH_MISMATCH",
      "Token requestHash does not match submitted requestHash"
    );
  }

  const timestampMillis = Number(details.timestampMillis);
  if (!Number.isFinite(timestampMillis) || timestampMillis <= 0) {
    throw new RequestValidationError(
      "TOKEN_TIMESTAMP_INVALID",
      "Token timestampMillis is invalid"
    );
  }

  const ageMs = nowMs - timestampMillis;
  if (ageMs > maxTokenAgeMs) {
    throw new RequestValidationError(
      "TOKEN_EXPIRED",
      "Play Integrity token has expired"
    );
  }

  if (timestampMillis - nowMs > maxFutureSkewMs) {
    throw new RequestValidationError(
      "TOKEN_TIMESTAMP_FUTURE",
      "Play Integrity token timestamp is too far in the future"
    );
  }

  return {
    requestPackageName: details.requestPackageName,
    requestHash: tokenHash,
    timestampMillis
  };
}

function highestAction(current, candidate) {
  return (ACTION_RANK[candidate] ?? 0) > (ACTION_RANK[current] ?? 0) ? candidate : current;
}

function highestRemediation(current, candidate) {
  return (REMEDIATION_RANK[candidate] ?? 0) > (REMEDIATION_RANK[current] ?? 0) ? candidate : current;
}

function normalizeLicensingSignal(raw) {
  switch (raw) {
    case "LICENSED":
      return "Licensed";
    case "UNLICENSED":
      return "Unlicensed";
    default:
      return "Unevaluated";
  }
}

function normalizeAppRecognitionSignal(raw) {
  switch (raw) {
    case "PLAY_RECOGNIZED":
      return "PlayRecognized";
    case "UNRECOGNIZED_VERSION":
      return "UnrecognizedVersion";
    default:
      return "Unevaluated";
  }
}

function normalizeActivitySignal(raw) {
  switch (raw) {
    case "LEVEL_1":
      return "Level1";
    case "LEVEL_2":
      return "Level2";
    case "LEVEL_3":
      return "Level3";
    case "LEVEL_4":
      return "Level4";
    default:
      return "Unevaluated";
  }
}

function normalizePlayProtectSignal(raw) {
  switch (raw) {
    case "NO_ISSUES":
      return "NoIssues";
    case "NO_DATA":
      return "NoData";
    case "POSSIBLE_RISK":
      return "PossibleRisk";
    case "MEDIUM_RISK":
      return "MediumRisk";
    case "HIGH_RISK":
      return "HighRisk";
    default:
      return "Unevaluated";
  }
}

/**
 * Evalúa de forma explícita y determinista las 7 señales de Google Play Integrity
 * de acuerdo con docs/PLAY_INTEGRITY_POLITICA.md y PlayIntegrityContracts.cs.
 */
export function evaluatePlayIntegrityPayload(tokenPayload, {
  expectedPackageName,
  expectedRequestHash,
  allowedCertDigests = [],
  nowMs = Date.now(),
  maxTokenAgeMs = 120_000,
  maxFutureSkewMs = 30_000,
  offlineGraceDays = 7,
  appVersion = null,
  channel = "production"
}) {
  const validatedRequest = validateRequestDetails(tokenPayload, {
    expectedPackageName,
    expectedRequestHash,
    nowMs,
    maxTokenAgeMs,
    maxFutureSkewMs
  });

  const findings = [];
  const normalizedAllowedDigests = new Set(parseAllowedCertDigests(allowedCertDigests));

  // 1. Verificaciones de licencias de Play (accountDetails.appLicensingVerdict)
  const rawLicensing = tokenPayload?.accountDetails?.appLicensingVerdict ?? "UNEVALUATED";
  const licensingSignal = normalizeLicensingSignal(rawLicensing);
  if (rawLicensing === "UNLICENSED") {
    findings.push({
      signal: "PlayLicensing",
      action: "Remediate",
      code: "LICENSING_UNLICENSED",
      userMessage: "No se pudo verificar una licencia oficial de Google Play para Nebula Reader.",
      remediation: "GetLicensed"
    });
  } else if (rawLicensing !== "LICENSED") {
    findings.push({
      signal: "PlayLicensing",
      action: "Warn",
      code: "LICENSING_UNEVALUATED",
      userMessage: "La licencia de Google Play aún no pudo evaluarse; reintenta cuando tengas conexión y sesión activa.",
      remediation: "None"
    });
  }

  // 2. Verificaciones de integridad de apps (appIntegrity)
  const appIntegrity = tokenPayload?.appIntegrity ?? {};
  const rawAppVerdict = appIntegrity.appRecognitionVerdict ?? "UNEVALUATED";
  const appRecognitionSignal = normalizeAppRecognitionSignal(rawAppVerdict);
  const appPackageName = typeof appIntegrity.packageName === "string" ? appIntegrity.packageName : "";
  const tokenCertDigests = Array.isArray(appIntegrity.certificateSha256Digest)
    ? appIntegrity.certificateSha256Digest.map(normalizeCertDigest).filter(Boolean)
    : [];
  const matchesOfficialCertificate =
    normalizedAllowedDigests.size === 0
      ? tokenCertDigests.length > 0
      : tokenCertDigests.some((digest) => normalizedAllowedDigests.has(digest));

  if (appPackageName && appPackageName !== expectedPackageName) {
    findings.push({
      signal: "AppIntegrity",
      action: "Restrict",
      code: "APP_PACKAGE_MISMATCH",
      userMessage: "Esta instalación no coincide con el paquete oficial de Nebula Reader.",
      remediation: "None"
    });
  } else if (
    (tokenCertDigests.length > 0 && !matchesOfficialCertificate) ||
    (rawAppVerdict === "PLAY_RECOGNIZED" && !matchesOfficialCertificate)
  ) {
    findings.push({
      signal: "AppIntegrity",
      action: "Restrict",
      code: "APP_CERTIFICATE_MISMATCH",
      userMessage: "La firma de esta instalación no coincide con la firma oficial de Google Play. Reinstala Nebula Reader desde Google Play.",
      remediation: "None"
    });
  } else if (rawAppVerdict === "UNRECOGNIZED_VERSION") {
    findings.push({
      signal: "AppIntegrity",
      action: "Restrict",
      code: "APP_UNRECOGNIZED_VERSION",
      userMessage: "Esta versión de Nebula Reader no está reconocida por Google Play. Reinstálala desde Google Play.",
      remediation: "None"
    });
  } else if (rawAppVerdict !== "PLAY_RECOGNIZED") {
    findings.push({
      signal: "AppIntegrity",
      action: "Warn",
      code: "APP_INTEGRITY_UNEVALUATED",
      userMessage: "No se pudo verificar la integridad de la aplicación en este momento.",
      remediation: "None"
    });
  }

  // 3 y 4. Integridad de dispositivos e integridad virtual (Play Games para PC)
  const deviceIntegrity = tokenPayload?.deviceIntegrity ?? {};
  const rawDeviceVerdicts = Array.isArray(deviceIntegrity.deviceRecognitionVerdict)
    ? deviceIntegrity.deviceRecognitionVerdict
    : [];
  const hasStrong = rawDeviceVerdicts.includes("MEETS_STRONG_INTEGRITY");
  const hasDevice = rawDeviceVerdicts.includes("MEETS_DEVICE_INTEGRITY");
  const hasBasic = rawDeviceVerdicts.includes("MEETS_BASIC_INTEGRITY");
  const hasVirtual = rawDeviceVerdicts.includes("MEETS_VIRTUAL_INTEGRITY");

  let deviceIntegritySignal = "None";
  if (hasStrong) {
    deviceIntegritySignal = "MeetsStrongIntegrity";
  } else if (hasDevice) {
    deviceIntegritySignal = "MeetsDeviceIntegrity";
  } else if (hasVirtual) {
    deviceIntegritySignal = "MeetsVirtualIntegrity";
  } else if (hasBasic) {
    deviceIntegritySignal = "MeetsBasicIntegrity";
  }

  const virtualIntegritySignal = hasVirtual ? "MeetsVirtualIntegrity" : "NotVirtual";

  if (!hasStrong && !hasDevice && !hasVirtual) {
    if (hasBasic) {
      findings.push({
        signal: "DeviceIntegrity",
        action: "Warn",
        code: "DEVICE_INTEGRITY_BASIC_ONLY",
        userMessage: "El dispositivo cumple integridad básica pero no certificación completa de dispositivo.",
        remediation: "None"
      });
    } else {
      findings.push({
        signal: "DeviceIntegrity",
        action: "Restrict",
        code: "DEVICE_INTEGRITY_FAILED",
        userMessage: "El dispositivo no cumple los requisitos mínimos de integridad para operaciones en línea protegidas.",
        remediation: "None"
      });
    }
  }

  // 5. Actividad reciente del dispositivo (recentDeviceActivity.deviceActivityLevel)
  const rawActivity = deviceIntegrity?.recentDeviceActivity?.deviceActivityLevel ?? "UNEVALUATED";
  const activitySignal = normalizeActivitySignal(rawActivity);
  if (rawActivity === "LEVEL_3") {
    findings.push({
      signal: "RecentDeviceActivity",
      action: "Warn",
      code: "DEVICE_ACTIVITY_ELEVATED",
      userMessage: "Se detectó actividad elevada de solicitudes en este dispositivo; algunas funciones en línea pueden limitarse temporalmente.",
      remediation: "None"
    });
  } else if (rawActivity === "LEVEL_4") {
    findings.push({
      signal: "RecentDeviceActivity",
      action: "Restrict",
      code: "DEVICE_ACTIVITY_ANOMALOUS",
      userMessage: "Actividad inusualmente alta detectada en este dispositivo. Las funciones en línea están pausadas temporalmente.",
      remediation: "None"
    });
  }

  // 6. Estado de Play Protect (environmentDetails.playProtectVerdict)
  const environmentDetails = tokenPayload?.environmentDetails ?? {};
  const rawPlayProtect = environmentDetails.playProtectVerdict ?? "UNEVALUATED";
  const playProtectSignal = normalizePlayProtectSignal(rawPlayProtect);
  if (rawPlayProtect === "POSSIBLE_RISK") {
    findings.push({
      signal: "PlayProtectState",
      action: "Warn",
      code: "PLAY_PROTECT_POSSIBLE_RISK",
      userMessage: "Google Play Protect está desactivado o no ha analizado el dispositivo recientemente. Recomendamos activarlo.",
      remediation: "None"
    });
  } else if (rawPlayProtect === "MEDIUM_RISK") {
    findings.push({
      signal: "PlayProtectState",
      action: "Restrict",
      code: "PLAY_PROTECT_MEDIUM_RISK",
      userMessage: "Google Play Protect detectó una aplicación potencialmente dañina. Revísala en Play Protect antes de usar funciones en línea.",
      remediation: "None"
    });
  } else if (rawPlayProtect === "HIGH_RISK") {
    findings.push({
      signal: "PlayProtectState",
      action: "Restrict",
      code: "PLAY_PROTECT_HIGH_RISK",
      userMessage: "Google Play Protect detectó malware confirmado en el dispositivo. Elimina la amenaza para restablecer funciones en línea.",
      remediation: "None"
    });
  }

  // 7. Riesgo de acceso a apps (environmentDetails.appAccessRiskVerdict.appsDetected)
  const rawAppsDetected = Array.isArray(environmentDetails?.appAccessRiskVerdict?.appsDetected)
    ? environmentDetails.appAccessRiskVerdict.appsDetected
    : [];
  const hasUnknownActive =
    rawAppsDetected.includes("UNKNOWN_CAPTURING") ||
    rawAppsDetected.includes("UNKNOWN_CONTROLLING") ||
    rawAppsDetected.includes("UNKNOWN_OVERLAYS");
  const hasKnownActive =
    rawAppsDetected.includes("KNOWN_CAPTURING") ||
    rawAppsDetected.includes("KNOWN_CONTROLLING") ||
    rawAppsDetected.includes("KNOWN_OVERLAYS");

  let appAccessRiskSignal = "None";
  if (hasUnknownActive) {
    appAccessRiskSignal = "UnknownActiveRisk";
    findings.push({
      signal: "AppAccessRisk",
      action: "Remediate",
      code: "APP_ACCESS_RISK_UNKNOWN_ACTIVE",
      userMessage: "Se detectaron aplicaciones desconocidas con permisos de captura, superposición o control de pantalla.",
      remediation: "CloseUnknownAccessRisk"
    });
  } else if (hasKnownActive) {
    appAccessRiskSignal = "KnownActiveRisk";
    findings.push({
      signal: "AppAccessRisk",
      action: "Warn",
      code: "APP_ACCESS_RISK_KNOWN_ACTIVE",
      userMessage: "Hay aplicaciones conocidas activas con permisos de accesibilidad, superposición o captura.",
      remediation: "None"
    });
  } else if (
    rawAppsDetected.includes("UNKNOWN_INSTALLED") ||
    rawAppsDetected.includes("KNOWN_INSTALLED")
  ) {
    appAccessRiskSignal = "InstalledOnly";
  }

  // Combinación de política: mayor severidad y diálogo de remediación prioritario.
  let overallAction = "Allow";
  let overallRemediation = "None";
  for (const finding of findings) {
    overallAction = highestAction(overallAction, finding.action);
    overallRemediation = highestRemediation(overallRemediation, finding.remediation);
  }

  // Lectura local siempre preservada (nunca borra ni bloquea documentos locales).
  const allowLocalReading = true;
  const allowOnlineFeatures = overallAction === "Allow" || overallAction === "Warn";

  const evaluatedAtUtc = new Date(nowMs).toISOString();
  const graceMs = allowOnlineFeatures ? Math.max(0, Number(offlineGraceDays) || 7) * 86_400_000 : 0;
  const validUntilUtc = new Date(nowMs + graceMs).toISOString();

  return {
    version: 1,
    packageName: validatedRequest.requestPackageName,
    requestHash: validatedRequest.requestHash,
    appVersion: appVersion ? String(appVersion).slice(0, 64) : null,
    channel: String(channel || "production").slice(0, 32),
    action: overallAction,
    remediationDialog: overallRemediation,
    allowLocalReading,
    allowOnlineFeatures,
    signals: {
      playLicensing: licensingSignal,
      appIntegrity: appRecognitionSignal,
      matchesOfficialCertificate,
      deviceIntegrity: deviceIntegritySignal,
      virtualIntegrity: virtualIntegritySignal,
      recentDeviceActivity: activitySignal,
      playProtectState: playProtectSignal,
      appAccessRisk: appAccessRiskSignal
    },
    findings,
    evaluatedAtUtc,
    validUntilUtc
  };
}
