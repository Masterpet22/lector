namespace NebulaReader.Services;

public enum PlayIntegrityUiActionKind
{
    Retry,
    OpenGooglePlay,
    ContinueLocalReading,
    Close
}

public sealed record PlayIntegrityUiAction(
    PlayIntegrityUiActionKind Kind,
    string Label,
    string? Subtitle = null,
    string? Icon = null);

public sealed record PlayIntegrityUiNotice(
    string Eyebrow,
    string Title,
    string Message,
    IReadOnlyList<PlayIntegrityUiAction> Actions,
    PlayIntegrityRemediationDialog NativeDialog,
    bool AllowsLocalReading);

public sealed record PlayIntegritySettingsSummary(
    string BadgeText,
    string StatusHeadline,
    string StatusDetail,
    string LastVerifiedLabel,
    bool HasIssue,
    PlayIntegrityRemediationDialog SuggestedNativeDialog);

/// <summary>
/// Generador puro (sin dependencias de UI ni exposición de tokens/detalles internos) de mensajes
/// comprensibles, acciones de remediación y resumen de configuración para Google Play Integrity.
/// </summary>
public static class PlayIntegrityUiPresentation
{
    public const string GooglePlayStoreUrl = "https://play.google.com/store/apps/details?id=app.nebulareader.mobile";

    public static PlayIntegrityUiNotice BuildNotice(
        PlayIntegrityCoordinatorResult result,
        PlayIntegrityProtectedScope requestedScope,
        PlayIntegrityRemediationOutcome? lastNativeOutcome = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        var decision = result.Decision;
        var primary = SelectPrimaryFinding(decision.Findings);
        var code = primary?.Code ?? result.StatusCode;

        var (title, message, includePlayStore) = code switch
        {
            "LICENSING_UNLICENSED" => (
                "Licencia de Google Play requerida",
                BuildNativeSuffix(
                    "No se pudo confirmar una licencia oficial de Google Play para Nebula Reader. Obtén o restablece la aplicación desde Google Play para habilitar las funciones en línea.",
                    lastNativeOutcome),
                true),

            "APP_UNRECOGNIZED_VERSION" or "APP_CERTIFICATE_MISMATCH" or "APP_PACKAGE_MISMATCH" => (
                "Instalación no verificada",
                "Esta instalación de Nebula Reader no coincide con la versión oficial firmada por Google Play. Reinstala la aplicación desde Google Play para usar funciones en línea. Tus libros locales siguen disponibles.",
                true),

            "PLAY_PROTECT_HIGH_RISK" => (
                "Amenaza detectada por Play Protect",
                "Google Play Protect detectó malware confirmado en el dispositivo. Abre Google Play Protect para eliminar la amenaza y restablecer las funciones en línea. Tu lectura local no se verá afectada.",
                true),

            "PLAY_PROTECT_MEDIUM_RISK" => (
                "Revisión recomendada en Play Protect",
                "Google Play Protect detectó una aplicación potencialmente dañina. Revísala en Google Play Protect antes de continuar con funciones en línea.",
                true),

            "PLAY_PROTECT_POSSIBLE_RISK" => (
                "Google Play Protect desactivado",
                "Google Play Protect está desactivado o pendiente de análisis. Actívalo para mantener protegido el dispositivo.",
                true),

            "APP_ACCESS_RISK_UNKNOWN_ACTIVE" => (
                "Apps con permisos riesgosos activas",
                BuildNativeSuffix(
                    "Se detectaron aplicaciones desconocidas con permisos de captura, superposición o control de pantalla. Ciérralas temporalmente para proteger tus operaciones en línea.",
                    lastNativeOutcome),
                false),

            "APP_ACCESS_RISK_KNOWN_ACTIVE" => (
                "Superposición o accesibilidad activa",
                "Hay aplicaciones conocidas activas con permisos de superposición o captura de pantalla. Tus herramientas legítimas siguen permitidas.",
                false),

            "DEVICE_INTEGRITY_FAILED" => (
                "Dispositivo no certificado",
                "Este dispositivo no cumple la integridad de dispositivo requerida por Google Play para funciones en línea protegidas o nuevas descargas en Play Store. Tus libros locales y la lectura sin conexión siguen disponibles sin restricciones.",
                false),

            "DEVICE_INTEGRITY_BASIC_ONLY" => (
                "Integridad básica del dispositivo",
                "El dispositivo cumple integridad básica pero no la certificación completa de dispositivo de Google Play. Tus libros locales y la lectura sin conexión siguen funcionando con normalidad.",
                false),

            "DEVICE_ACTIVITY_ANOMALOUS" or "DEVICE_ACTIVITY_ELEVATED" => (
                "Límite temporal de actividad",
                "Se detectó una frecuencia elevada de solicitudes en este dispositivo. Espera unos minutos antes de volver a usar funciones en línea; tu lectura local sigue disponible.",
                false),

            PlayIntegrityPolicyEngine.CodeOfflineUnverified or
            PlayIntegrityPolicyEngine.CodeOfflineGraceExpired or
            PlayIntegrityPolicyEngine.CodeCacheTampered or
            "NETWORK_ERROR" or "NetworkError" => (
                "Verificación pendiente sin conexión",
                "No se pudo confirmar el estado de integridad porque no hay conexión o la verificación sin conexión venció. Puedes seguir leyendo tus libros locales y reintentar al recuperar internet.",
                false),

            _ => (
                "Aviso de seguridad e integridad",
                primary?.UserMessage is { Length: > 0 } msg
                    ? msg
                    : "No se pudo completar la verificación de integridad en este momento. Tus documentos locales siguen disponibles.",
                false)
        };

        var actions = new List<PlayIntegrityUiAction>
        {
            new(
                PlayIntegrityUiActionKind.Retry,
                "Reintentar",
                "Volver a verificar la integridad con Google Play",
                "nebula_retry.png")
        };

        if (includePlayStore)
        {
            actions.Add(new PlayIntegrityUiAction(
                PlayIntegrityUiActionKind.OpenGooglePlay,
                "Abrir Google Play",
                "Revisar Nebula Reader o Google Play Protect",
                "nebula_share.png"));
        }

        if (decision.AllowLocalReading)
        {
            var localLabel = requestedScope == PlayIntegrityProtectedScope.LocalReading
                ? "Continuar lectura local"
                : "Continuar lectura local";
            actions.Add(new PlayIntegrityUiAction(
                PlayIntegrityUiActionKind.ContinueLocalReading,
                localLabel,
                "Seguir leyendo tus libros guardados sin perder progreso",
                "nebula_read.png"));
        }

        return new PlayIntegrityUiNotice(
            Eyebrow: "SEGURIDAD E INTEGRIDAD",
            Title: title,
            Message: message,
            Actions: actions,
            NativeDialog: decision.RemediationDialog,
            AllowsLocalReading: decision.AllowLocalReading);
    }

    public static PlayIntegritySettingsSummary BuildSettingsSummary(
        PlayIntegrityOfflineEvaluation? cachedEval,
        PlayIntegrityCoordinatorResult? latestResult,
        bool isTestChannel,
        DateTimeOffset nowUtc)
    {
        if (isTestChannel || latestResult?.Status == PlayIntegrityStatus.DevelopmentBypass)
        {
            return new PlayIntegritySettingsSummary(
                BadgeText: "Pruebas",
                StatusHeadline: "Canal de pruebas local activo",
                StatusDetail: "Las verificaciones de Google Play se omiten en esta instalación de pruebas para no interferir con la versión oficial.",
                LastVerifiedLabel: "Modo desarrollo local",
                HasIssue: false,
                SuggestedNativeDialog: PlayIntegrityRemediationDialog.None);
        }

        var decision = latestResult?.Decision ?? cachedEval?.Decision;
        var hasValidVerification =
            (latestResult?.Status == PlayIntegrityStatus.Verified && !latestResult.FromOfflineCache) ||
            (cachedEval is { CacheWasValid: true, CacheTampered: false });

        if (decision == null || !hasValidVerification)
        {
            var detail = cachedEval?.CacheTampered == true
                ? "Se descartó un estado guardado no válido. Pulsa Revalidar cuando tengas conexión a internet."
                : "Aún no hay una verificación registrada en este dispositivo. Tus libros locales siguen disponibles sin conexión.";

            return new PlayIntegritySettingsSummary(
                BadgeText: "Pendiente",
                StatusHeadline: "Verificación pendiente",
                StatusDetail: detail,
                LastVerifiedLabel: "Última verificación: sin registro",
                HasIssue: false,
                SuggestedNativeDialog: PlayIntegrityRemediationDialog.None);
        }

        var localEvaluated = decision.EvaluatedAtUtc.ToLocalTime();
        var lastLabel = $"Última verificación: {localEvaluated:dd/MM/yyyy HH:mm}";

        if (cachedEval is { CacheWasValid: true, IsWithinOfflineGrace: false } &&
            (latestResult == null || latestResult.FromOfflineCache))
        {
            return new PlayIntegritySettingsSummary(
                BadgeText: "Vencida",
                StatusHeadline: "Verificación sin conexión vencida",
                StatusDetail: "Tu lectura local sigue disponible. Conéctate a internet y pulsa Revalidar para renovar la protección.",
                LastVerifiedLabel: lastLabel,
                HasIssue: true,
                SuggestedNativeDialog: PlayIntegrityRemediationDialog.None);
        }

        var primary = SelectPrimaryFinding(decision.Findings);

        return decision.Action switch
        {
            PlayIntegrityAction.Allow => new PlayIntegritySettingsSummary(
                BadgeText: "Verificado",
                StatusHeadline: "Protección de Google Play activa",
                StatusDetail: decision.OfflineGraceUntilUtc > nowUtc
                    ? $"Verificación vigente. Lectura sin conexión respaldada hasta el {decision.OfflineGraceUntilUtc.ToLocalTime():dd/MM/yyyy}."
                    : "Verificación correcta con Google Play Integrity.",
                LastVerifiedLabel: lastLabel,
                HasIssue: false,
                SuggestedNativeDialog: PlayIntegrityRemediationDialog.None),

            PlayIntegrityAction.Warn => new PlayIntegritySettingsSummary(
                BadgeText: "Aviso",
                StatusHeadline: "Verificado con avisos",
                StatusDetail: primary?.UserMessage ?? "Se detectó un aviso informativo; la lectura local sigue disponible.",
                LastVerifiedLabel: lastLabel,
                HasIssue: true,
                SuggestedNativeDialog: decision.RemediationDialog),

            PlayIntegrityAction.Remediate => new PlayIntegritySettingsSummary(
                BadgeText: "Acción requerida",
                StatusHeadline: "Requiere remediación en Google Play",
                StatusDetail: primary?.UserMessage ?? "Completa la acción guiada para restablecer funciones en línea.",
                LastVerifiedLabel: lastLabel,
                HasIssue: true,
                SuggestedNativeDialog: decision.RemediationDialog),

            _ => new PlayIntegritySettingsSummary(
                BadgeText: "Restringido",
                StatusHeadline: "Funciones en línea restringidas",
                StatusDetail: primary?.UserMessage ?? "Se detectó un riesgo de seguridad. Tu lectura local sigue disponible.",
                LastVerifiedLabel: lastLabel,
                HasIssue: true,
                SuggestedNativeDialog: decision.RemediationDialog)
        };
    }

    private static PlayIntegritySignalFinding? SelectPrimaryFinding(IReadOnlyList<PlayIntegritySignalFinding> findings)
    {
        if (findings.Count == 0) return null;
        PlayIntegritySignalFinding? best = null;
        var bestScore = -1;
        foreach (var finding in findings)
        {
            var score = finding.Action switch
            {
                PlayIntegrityAction.Restrict => 30,
                PlayIntegrityAction.Remediate => 20,
                PlayIntegrityAction.Warn => 10,
                _ => 0
            } + (finding.Remediation != PlayIntegrityRemediationDialog.None ? 5 : 0);

            if (score > bestScore)
            {
                bestScore = score;
                best = finding;
            }
        }
        return best;
    }

    private static string BuildNativeSuffix(string baseMessage, PlayIntegrityRemediationOutcome? outcome) =>
        outcome switch
        {
            PlayIntegrityRemediationOutcome.Cancelled =>
                $"{baseMessage}\n\nCancelaste el asistente de Google Play. Puedes reintentarlo cuando quieras sin perder tu lectura local.",
            PlayIntegrityRemediationOutcome.Failed or PlayIntegrityRemediationOutcome.Unavailable =>
                $"{baseMessage}\n\nEl diálogo nativo de Google Play no estuvo disponible en este momento.",
            _ => baseMessage
        };
}
