using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NebulaReader.Services;

/// <summary>Sobre firmado con ECDSA P-256 (`ES256`) emitido por el backend de Play Integrity.</summary>
public sealed record PlayIntegritySignedEnvelope(
    string Alg,
    string KeyId,
    string Payload,
    string Signature)
{
    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("alg", Alg);
            writer.WriteString("keyId", KeyId);
            writer.WriteString("payload", Payload);
            writer.WriteString("signature", Signature);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static PlayIntegritySignedEnvelope? TryFromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            return TryFromJsonElement(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static PlayIntegritySignedEnvelope? TryFromJsonElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        if (!element.TryGetProperty("alg", out var algEl) || algEl.ValueKind != JsonValueKind.String ||
            !element.TryGetProperty("payload", out var payloadEl) || payloadEl.ValueKind != JsonValueKind.String ||
            !element.TryGetProperty("signature", out var sigEl) || sigEl.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var keyId = element.TryGetProperty("keyId", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
            ? keyEl.GetString() ?? string.Empty
            : string.Empty;

        var alg = algEl.GetString();
        var payload = payloadEl.GetString();
        var signature = sigEl.GetString();

        if (string.IsNullOrWhiteSpace(alg) ||
            string.IsNullOrWhiteSpace(payload) ||
            string.IsNullOrWhiteSpace(signature))
        {
            return null;
        }

        return new PlayIntegritySignedEnvelope(alg, keyId, payload, signature);
    }
}

public sealed record PlayIntegrityEnvelopeVerificationResult(
    bool IsValid,
    string? FailureCode,
    PlayIntegrityDecision? Decision,
    string? RequestHash,
    string? PackageName,
    DateTimeOffset EvaluatedAtUtc,
    DateTimeOffset ValidUntilUtc);

public sealed record PlayIntegrityOfflineEvaluation(
    PlayIntegrityDecision Decision,
    bool CacheWasValid,
    bool CacheTampered,
    bool NeedsBackgroundRefresh,
    bool IsWithinOfflineGrace,
    string StatusCode);

/// <summary>
/// Motor puro y determinista de políticas para los 7 servicios de Google Play Integrity,
/// verificación criptográfica ECDSA P-256 (`ES256`) y ventana de gracia sin conexión.
/// </summary>
public static class PlayIntegrityPolicyEngine
{
    public const string CodeOfflineUnverified = "OFFLINE_UNVERIFIED";
    public const string CodeOfflineGraceExpired = "OFFLINE_GRACE_EXPIRED";
    public const string CodeCacheTampered = "CACHE_TAMPERED";
    public const string CodeOfflineGraceActive = "OFFLINE_GRACE_ACTIVE";

    public static PlayIntegrityDecision EvaluateSnapshot(
        PlayIntegrityVerdictSnapshot snapshot,
        PlayIntegrityConfig config,
        DateTimeOffset nowUtc,
        PlayIntegrityProtectedScope requestedScope = PlayIntegrityProtectedScope.LocalReading)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(config);

        var findings = new List<PlayIntegritySignalFinding>();

        // 1. Licencias de Play (accountDetails.appLicensingVerdict)
        switch (snapshot.Licensing)
        {
            case PlayLicensingVerdict.Licensed:
                break;
            case PlayLicensingVerdict.Unlicensed:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.PlayLicensing,
                    PlayIntegrityAction.Remediate,
                    "LICENSING_UNLICENSED",
                    "No se pudo verificar una licencia oficial de Google Play para Nebula Reader.",
                    PlayIntegrityRemediationDialog.GetLicensed));
                break;
            default:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.PlayLicensing,
                    PlayIntegrityAction.Warn,
                    "LICENSING_UNEVALUATED",
                    "La licencia de Google Play aún no pudo evaluarse; reintenta cuando tengas conexión y sesión activa."));
                break;
        }

        // 2. Integridad de apps (paquete, firma oficial y veredicto)
        if (!string.IsNullOrWhiteSpace(snapshot.PackageName) &&
            !string.Equals(snapshot.PackageName, config.ExpectedPackageName, StringComparison.Ordinal))
        {
            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppIntegrity,
                PlayIntegrityAction.Restrict,
                "APP_PACKAGE_MISMATCH",
                "Esta instalación no coincide con el paquete oficial de Nebula Reader."));
        }
        else if (!snapshot.MatchesOfficialCertificate &&
                 snapshot.AppRecognition != PlayAppRecognitionVerdict.Unevaluated)
        {
            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppIntegrity,
                PlayIntegrityAction.Restrict,
                "APP_CERTIFICATE_MISMATCH",
                "La firma de esta instalación no coincide con la firma oficial de Google Play. Reinstala Nebula Reader desde Google Play."));
        }
        else if (snapshot.AppRecognition == PlayAppRecognitionVerdict.UnrecognizedVersion)
        {
            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppIntegrity,
                PlayIntegrityAction.Restrict,
                "APP_UNRECOGNIZED_VERSION",
                "Esta versión de Nebula Reader no está reconocida por Google Play. Reinstálala desde Google Play."));
        }
        else if (snapshot.AppRecognition != PlayAppRecognitionVerdict.PlayRecognized)
        {
            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppIntegrity,
                PlayIntegrityAction.Warn,
                "APP_INTEGRITY_UNEVALUATED",
                "No se pudo verificar la integridad de la aplicación en este momento."));
        }

        // 3 y 4. Integridad de dispositivos e integridad virtual (Play Games para PC)
        var hasStrong = snapshot.DeviceRecognition.HasFlag(PlayDeviceRecognitionFlags.MeetsStrongIntegrity);
        var hasDevice = snapshot.DeviceRecognition.HasFlag(PlayDeviceRecognitionFlags.MeetsDeviceIntegrity);
        var hasBasic = snapshot.DeviceRecognition.HasFlag(PlayDeviceRecognitionFlags.MeetsBasicIntegrity);
        var hasVirtual = snapshot.DeviceRecognition.HasFlag(PlayDeviceRecognitionFlags.MeetsVirtualIntegrity);

        if (!hasStrong && !hasDevice && !hasVirtual)
        {
            if (hasBasic)
            {
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.DeviceIntegrity,
                    PlayIntegrityAction.Warn,
                    "DEVICE_INTEGRITY_BASIC_ONLY",
                    "El dispositivo cumple integridad básica pero no certificación completa de dispositivo."));
            }
            else
            {
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.DeviceIntegrity,
                    PlayIntegrityAction.Restrict,
                    "DEVICE_INTEGRITY_FAILED",
                    "El dispositivo no cumple los requisitos mínimos de integridad para operaciones en línea protegidas."));
            }
        }

        // 5. Actividad reciente del dispositivo (dispositivos hiperactivos)
        switch (snapshot.RecentDeviceActivity)
        {
            case PlayDeviceActivityLevel.Level3:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.RecentDeviceActivity,
                    PlayIntegrityAction.Warn,
                    "DEVICE_ACTIVITY_ELEVATED",
                    "Se detectó actividad elevada de solicitudes en este dispositivo; algunas funciones en línea pueden limitarse temporalmente."));
                break;
            case PlayDeviceActivityLevel.Level4:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.RecentDeviceActivity,
                    PlayIntegrityAction.Restrict,
                    "DEVICE_ACTIVITY_ANOMALOUS",
                    "Actividad inusualmente alta detectada en este dispositivo. Las funciones en línea están pausadas temporalmente."));
                break;
        }

        // 6. Estado de Play Protect (malware conocido)
        switch (snapshot.PlayProtect)
        {
            case PlayProtectVerdict.PossibleRisk:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.PlayProtectState,
                    PlayIntegrityAction.Warn,
                    "PLAY_PROTECT_POSSIBLE_RISK",
                    "Google Play Protect está desactivado o no ha analizado el dispositivo recientemente. Recomendamos activarlo."));
                break;
            case PlayProtectVerdict.MediumRisk:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.PlayProtectState,
                    PlayIntegrityAction.Restrict,
                    "PLAY_PROTECT_MEDIUM_RISK",
                    "Google Play Protect detectó una aplicación potencialmente dañina. Revísala en Play Protect antes de usar funciones en línea."));
                break;
            case PlayProtectVerdict.HighRisk:
                findings.Add(new PlayIntegritySignalFinding(
                    PlayIntegritySignalKind.PlayProtectState,
                    PlayIntegrityAction.Restrict,
                    "PLAY_PROTECT_HIGH_RISK",
                    "Google Play Protect detectó malware confirmado en el dispositivo. Elimina la amenaza para restablecer funciones en línea."));
                break;
        }

        // 7. Riesgo de acceso a apps (captura, superposición o control)
        var hasUnknownActive =
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.UnknownCapturing) ||
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.UnknownControlling) ||
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.UnknownOverlays);
        var hasKnownActive =
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.KnownCapturing) ||
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.KnownControlling) ||
            snapshot.AppAccessRisk.HasFlag(PlayAppAccessRiskFlags.KnownOverlays);

        if (hasUnknownActive)
        {
            var remediation = requestedScope == PlayIntegrityProtectedScope.SensitiveSettings && hasKnownActive
                ? PlayIntegrityRemediationDialog.CloseAllAccessRisk
                : PlayIntegrityRemediationDialog.CloseUnknownAccessRisk;

            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppAccessRisk,
                PlayIntegrityAction.Remediate,
                "APP_ACCESS_RISK_UNKNOWN_ACTIVE",
                "Se detectaron aplicaciones desconocidas con permisos de captura, superposición o control de pantalla.",
                remediation));
        }
        else if (hasKnownActive)
        {
            findings.Add(new PlayIntegritySignalFinding(
                PlayIntegritySignalKind.AppAccessRisk,
                PlayIntegrityAction.Warn,
                "APP_ACCESS_RISK_KNOWN_ACTIVE",
                "Hay aplicaciones conocidas activas con permisos de accesibilidad, superposición o captura."));
        }

        var overallAction = PlayIntegrityAction.Allow;
        var overallRemediation = PlayIntegrityRemediationDialog.None;

        foreach (var finding in findings)
        {
            if (GetActionRank(finding.Action) > GetActionRank(overallAction))
                overallAction = finding.Action;
            if (GetRemediationRank(finding.Remediation) > GetRemediationRank(overallRemediation))
                overallRemediation = finding.Remediation;
        }

        // Lectura local siempre preservada (nunca borra ni bloquea documentos locales del usuario).
        const bool allowLocalReading = true;
        var allowOnlineFeatures = overallAction is PlayIntegrityAction.Allow or PlayIntegrityAction.Warn;
        var graceUntilUtc = allowOnlineFeatures ? nowUtc + config.OfflineGraceWindow : nowUtc;

        return new PlayIntegrityDecision(
            Action: overallAction,
            RemediationDialog: overallRemediation,
            AllowLocalReading: allowLocalReading,
            AllowOnlineFeatures: allowOnlineFeatures,
            Findings: findings,
            EvaluatedAtUtc: nowUtc,
            OfflineGraceUntilUtc: graceUntilUtc,
            FromOfflineCache: false);
    }

    /// <summary>
    /// Verifica criptográficamente el sobre `ES256` (ECDSA P-256 SHA-256 IEEE P1363) devuelto por el backend
    /// o recuperado desde `SecureStorage`, rechazando cualquier manipulación del payload o de la firma.
    /// </summary>
    public static PlayIntegrityEnvelopeVerificationResult VerifySignedEnvelope(
        PlayIntegritySignedEnvelope? envelope,
        PlayIntegrityConfig config,
        DateTimeOffset nowUtc,
        string? expectedRequestHash = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (envelope == null)
            return InvalidEnvelope("ENVELOPE_MISSING");

        if (!string.Equals(envelope.Alg, "ES256", StringComparison.Ordinal))
            return InvalidEnvelope("UNSUPPORTED_ALGORITHM");

        if (!config.HasVerdictVerificationKey)
            return InvalidEnvelope("VERIFICATION_KEY_MISSING");

        if (!TryDecodeBase64Url(envelope.Signature, out var signatureBytes) || signatureBytes.Length != 64)
            return InvalidEnvelope("SIGNATURE_MALFORMED");

        if (!TryDecodeBase64Url(envelope.Payload, out var payloadBytes) || payloadBytes.Length == 0)
            return InvalidEnvelope("PAYLOAD_MALFORMED");

        byte[] spkiBytes;
        try
        {
            spkiBytes = Convert.FromBase64String(config.VerdictSigningPublicKeySpkiBase64!);
        }
        catch (FormatException)
        {
            return InvalidEnvelope("VERIFICATION_KEY_INVALID");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
            var payloadAsciiBytes = Encoding.UTF8.GetBytes(envelope.Payload);
            var signatureValid = ecdsa.VerifyData(
                payloadAsciiBytes,
                signatureBytes,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

            if (!signatureValid)
                return InvalidEnvelope("SIGNATURE_INVALID");
        }
        catch (CryptographicException)
        {
            return InvalidEnvelope("SIGNATURE_INVALID");
        }

        try
        {
            using var doc = JsonDocument.Parse(payloadBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return InvalidEnvelope("PAYLOAD_INVALID_JSON");

            var packageName = GetOptionalString(root, "packageName");
            if (!string.Equals(packageName, config.ExpectedPackageName, StringComparison.Ordinal))
                return InvalidEnvelope("PACKAGE_MISMATCH");

            var requestHash = GetOptionalString(root, "requestHash");
            if (!string.IsNullOrWhiteSpace(expectedRequestHash))
            {
                if (string.IsNullOrWhiteSpace(requestHash) ||
                    !CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(requestHash),
                        Encoding.UTF8.GetBytes(expectedRequestHash.Trim())))
                {
                    return InvalidEnvelope("REQUEST_HASH_MISMATCH");
                }
            }

            if (!TryGetDateTimeOffset(root, "evaluatedAtUtc", out var evaluatedAtUtc) ||
                !TryGetDateTimeOffset(root, "validUntilUtc", out var validUntilUtc))
            {
                return InvalidEnvelope("TIMESTAMPS_INVALID");
            }

            // Protege contra relojes alterados o sobres con fecha futura irreal.
            if (evaluatedAtUtc > nowUtc.AddMinutes(5))
                return InvalidEnvelope("EVALUATED_AT_FUTURE");

            var action = ParseAction(GetOptionalString(root, "action"));
            var remediation = ParseRemediation(GetOptionalString(root, "remediationDialog"));
            var allowLocalReading = !root.TryGetProperty("allowLocalReading", out var localEl) ||
                                    localEl.ValueKind != JsonValueKind.False;
            var allowOnlineFeatures = root.TryGetProperty("allowOnlineFeatures", out var onlineEl) &&
                                      onlineEl.ValueKind == JsonValueKind.True;

            // Regla invariante de seguridad: un veredicto Restrict o Remediate nunca habilita acciones en línea.
            if (action is PlayIntegrityAction.Restrict or PlayIntegrityAction.Remediate)
                allowOnlineFeatures = false;

            var findings = new List<PlayIntegritySignalFinding>();
            if (root.TryGetProperty("findings", out var findingsEl) && findingsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in findingsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    findings.Add(new PlayIntegritySignalFinding(
                        Signal: ParseSignalKind(GetOptionalString(item, "signal")),
                        Action: ParseAction(GetOptionalString(item, "action")),
                        Code: GetOptionalString(item, "code") ?? "INTEGRITY_NOTICE",
                        UserMessage: GetOptionalString(item, "userMessage") ?? string.Empty,
                        Remediation: ParseRemediation(GetOptionalString(item, "remediation"))));
                }
            }

            var decision = new PlayIntegrityDecision(
                Action: action,
                RemediationDialog: remediation,
                AllowLocalReading: allowLocalReading,
                AllowOnlineFeatures: allowOnlineFeatures,
                Findings: findings,
                EvaluatedAtUtc: evaluatedAtUtc,
                OfflineGraceUntilUtc: validUntilUtc,
                FromOfflineCache: false);

            return new PlayIntegrityEnvelopeVerificationResult(
                IsValid: true,
                FailureCode: null,
                Decision: decision,
                RequestHash: requestHash,
                PackageName: packageName,
                EvaluatedAtUtc: evaluatedAtUtc,
                ValidUntilUtc: validUntilUtc);
        }
        catch (JsonException)
        {
            return InvalidEnvelope("PAYLOAD_INVALID_JSON");
        }
    }

    /// <summary>
    /// Evalúa el caché firmado en <c>SecureStorage</c> aplicando la ventana de gracia sin conexión (7 días),
    /// revalidación silenciosa (24 horas) y rechazo inmediato de cualquier caché manipulado.
    /// </summary>
    public static PlayIntegrityOfflineEvaluation EvaluateOfflineCache(
        PlayIntegritySignedEnvelope? cachedEnvelope,
        PlayIntegrityConfig config,
        DateTimeOffset nowUtc,
        bool isOnline)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (cachedEnvelope == null)
        {
            var unverifiedDecision = new PlayIntegrityDecision(
                Action: PlayIntegrityAction.Warn,
                RemediationDialog: PlayIntegrityRemediationDialog.None,
                AllowLocalReading: true,
                AllowOnlineFeatures: false,
                Findings:
                [
                    new PlayIntegritySignalFinding(
                        PlayIntegritySignalKind.AppIntegrity,
                        PlayIntegrityAction.Warn,
                        CodeOfflineUnverified,
                        "Aún no existe una verificación de integridad guardada. Puedes seguir leyendo tus libros locales; conéctate a internet para habilitar funciones en línea.")
                ],
                EvaluatedAtUtc: nowUtc,
                OfflineGraceUntilUtc: nowUtc,
                FromOfflineCache: true);

            return new PlayIntegrityOfflineEvaluation(
                Decision: unverifiedDecision,
                CacheWasValid: false,
                CacheTampered: false,
                NeedsBackgroundRefresh: isOnline,
                IsWithinOfflineGrace: false,
                StatusCode: CodeOfflineUnverified);
        }

        var verification = VerifySignedEnvelope(cachedEnvelope, config, nowUtc);
        if (!verification.IsValid || verification.Decision == null)
        {
            var tamperedDecision = new PlayIntegrityDecision(
                Action: PlayIntegrityAction.Warn,
                RemediationDialog: PlayIntegrityRemediationDialog.None,
                AllowLocalReading: true,
                AllowOnlineFeatures: false,
                Findings:
                [
                    new PlayIntegritySignalFinding(
                        PlayIntegritySignalKind.AppIntegrity,
                        PlayIntegrityAction.Warn,
                        CodeCacheTampered,
                        "Se descartó el estado de verificación guardado porque su firma no es válida. Conéctate a internet para revalidar.")
                ],
                EvaluatedAtUtc: nowUtc,
                OfflineGraceUntilUtc: nowUtc,
                FromOfflineCache: true);

            return new PlayIntegrityOfflineEvaluation(
                Decision: tamperedDecision,
                CacheWasValid: false,
                CacheTampered: true,
                NeedsBackgroundRefresh: true,
                IsWithinOfflineGrace: false,
                StatusCode: verification.FailureCode ?? CodeCacheTampered);
        }

        var verified = verification.Decision with { FromOfflineCache = true };

        if (nowUtc <= verification.ValidUntilUtc)
        {
            var age = nowUtc - verification.EvaluatedAtUtc;
            var needsRefresh = isOnline && (age >= config.SilentRefreshInterval || !verified.AllowOnlineFeatures);
            return new PlayIntegrityOfflineEvaluation(
                Decision: verified,
                CacheWasValid: true,
                CacheTampered: false,
                NeedsBackgroundRefresh: needsRefresh,
                IsWithinOfflineGrace: true,
                StatusCode: CodeOfflineGraceActive);
        }

        // La ventana de gracia offline (7 días) venció: mantener lectura local con aviso discreto,
        // pero exigir nueva verificación para funciones en línea.
        var expiredFindings = new List<PlayIntegritySignalFinding>(verified.Findings)
        {
            new(
                PlayIntegritySignalKind.AppIntegrity,
                PlayIntegrityAction.Warn,
                CodeOfflineGraceExpired,
                "La verificación sin conexión venció. Puedes seguir leyendo tus documentos locales y revalidar al recuperar conexión.")
        };

        var expiredDecision = verified with
        {
            Action = GetActionRank(verified.Action) > GetActionRank(PlayIntegrityAction.Warn)
                ? verified.Action
                : PlayIntegrityAction.Warn,
            AllowLocalReading = true,
            AllowOnlineFeatures = false,
            Findings = expiredFindings,
            FromOfflineCache = true
        };

        return new PlayIntegrityOfflineEvaluation(
            Decision: expiredDecision,
            CacheWasValid: true,
            CacheTampered: false,
            NeedsBackgroundRefresh: true,
            IsWithinOfflineGrace: false,
            StatusCode: CodeOfflineGraceExpired);
    }

    public static bool IsScopeAllowed(PlayIntegrityDecision decision, PlayIntegrityProtectedScope scope)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return scope switch
        {
            PlayIntegrityProtectedScope.LocalReading => decision.AllowLocalReading,
            PlayIntegrityProtectedScope.OnlineMetadata => decision.AllowOnlineFeatures,
            PlayIntegrityProtectedScope.BackupTransfer => decision.AllowOnlineFeatures,
            PlayIntegrityProtectedScope.SensitiveSettings => decision.AllowOnlineFeatures,
            _ => decision.AllowOnlineFeatures
        };
    }

    public static bool RequiresHyperactivityCooldown(PlayIntegrityDecision decision) =>
        decision.Findings.Any(f => f.Signal == PlayIntegritySignalKind.RecentDeviceActivity);

    public static bool RequiresSensitiveViewProtection(PlayIntegrityDecision decision) =>
        decision.Findings.Any(f => f.Signal == PlayIntegritySignalKind.AppAccessRisk);

    public static string EncodeBase64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    public static bool TryDecodeBase64Url(string? base64Url, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(base64Url))
            return false;

        var normalized = base64Url.Trim().Replace('-', '+').Replace('_', '/');
        var padLength = (4 - (normalized.Length % 4)) % 4;
        if (padLength == 3)
            return false;
        if (padLength > 0)
            normalized += new string('=', padLength);

        try
        {
            bytes = Convert.FromBase64String(normalized);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static PlayIntegrityEnvelopeVerificationResult InvalidEnvelope(string code) =>
        new(
            IsValid: false,
            FailureCode: code,
            Decision: null,
            RequestHash: null,
            PackageName: null,
            EvaluatedAtUtc: DateTimeOffset.MinValue,
            ValidUntilUtc: DateTimeOffset.MinValue);

    private static int GetActionRank(PlayIntegrityAction action) => action switch
    {
        PlayIntegrityAction.Allow => 0,
        PlayIntegrityAction.Warn => 1,
        PlayIntegrityAction.Remediate => 2,
        PlayIntegrityAction.Restrict => 3,
        _ => 0
    };

    private static int GetRemediationRank(PlayIntegrityRemediationDialog dialog) => dialog switch
    {
        PlayIntegrityRemediationDialog.None => 0,
        PlayIntegrityRemediationDialog.CloseAllAccessRisk => 1,
        PlayIntegrityRemediationDialog.CloseUnknownAccessRisk => 2,
        PlayIntegrityRemediationDialog.GetLicensed => 3,
        _ => 0
    };

    private static string? GetOptionalString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetDateTimeOffset(JsonElement obj, string propertyName, out DateTimeOffset value)
    {
        value = default;
        var raw = GetOptionalString(obj, propertyName);
        return !string.IsNullOrWhiteSpace(raw) &&
               DateTimeOffset.TryParse(
                   raw,
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                   out value);
    }

    private static PlayIntegrityAction ParseAction(string? value) => value switch
    {
        "Allow" => PlayIntegrityAction.Allow,
        "Warn" => PlayIntegrityAction.Warn,
        "Remediate" => PlayIntegrityAction.Remediate,
        "Restrict" => PlayIntegrityAction.Restrict,
        _ => PlayIntegrityAction.Warn
    };

    private static PlayIntegrityRemediationDialog ParseRemediation(string? value) => value switch
    {
        "GetLicensed" => PlayIntegrityRemediationDialog.GetLicensed,
        "CloseUnknownAccessRisk" => PlayIntegrityRemediationDialog.CloseUnknownAccessRisk,
        "CloseAllAccessRisk" => PlayIntegrityRemediationDialog.CloseAllAccessRisk,
        _ => PlayIntegrityRemediationDialog.None
    };

    private static PlayIntegritySignalKind ParseSignalKind(string? value) => value switch
    {
        "PlayLicensing" => PlayIntegritySignalKind.PlayLicensing,
        "AppIntegrity" => PlayIntegritySignalKind.AppIntegrity,
        "DeviceIntegrity" => PlayIntegritySignalKind.DeviceIntegrity,
        "VirtualIntegrity" => PlayIntegritySignalKind.VirtualIntegrity,
        "RecentDeviceActivity" => PlayIntegritySignalKind.RecentDeviceActivity,
        "PlayProtectState" => PlayIntegritySignalKind.PlayProtectState,
        "AppAccessRisk" => PlayIntegritySignalKind.AppAccessRisk,
        _ => PlayIntegritySignalKind.AppIntegrity
    };
}
