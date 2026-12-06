namespace NebulaReader.Services;

public sealed record PlayIntegrityErrorClassification(
    PlayIntegritySdkErrorKind Kind,
    PlayIntegrityStatus Status,
    bool IsRetryable,
    bool RequiresProviderRewarm,
    string UserSummary);

/// <summary>
/// Clasificación pura y política de reintento exponencial acotado para los códigos de error
/// de la API estándar de Google Play Integrity (`StandardIntegrityErrorCode`).
/// </summary>
public static class PlayIntegrityRetryPolicy
{
    public const int MaxAttempts = 3;

    // Códigos oficiales de com.google.android.play.core.integrity.model.StandardIntegrityErrorCode
    public const int CodeApiNotAvailable = -1;
    public const int CodePlayStoreNotFound = -2;
    public const int CodeNetworkError = -3;
    public const int CodeAppNotInstalled = -5;
    public const int CodePlayServicesNotFound = -6;
    public const int CodeAppUidMismatch = -7;
    public const int CodeTooManyRequests = -8;
    public const int CodeCannotBindToService = -9;
    public const int CodeGoogleServerUnavailable = -12;
    public const int CodePlayStoreVersionOutdated = -14;
    public const int CodePlayServicesVersionOutdated = -15;
    public const int CodeCloudProjectNumberIsInvalid = -16;
    public const int CodeRequestHashTooLong = -17;
    public const int CodeClientTransientError = -18;
    public const int CodeIntegrityTokenProviderInvalid = -19;
    public const int CodeInternalError = -100;

    public static PlayIntegrityErrorClassification ClassifyStandardErrorCode(int errorCode) => errorCode switch
    {
        CodeNetworkError => new(
            PlayIntegritySdkErrorKind.NetworkError,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "No hay conexión de red disponible para verificar la integridad con Google Play."),

        CodeTooManyRequests => new(
            PlayIntegritySdkErrorKind.TooManyRequests,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "Se realizaron demasiadas solicitudes de verificación en poco tiempo. Reintenta en unos segundos."),

        CodeCannotBindToService => new(
            PlayIntegritySdkErrorKind.CannotBindToService,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "No se pudo conectar temporalmente con Google Play Store en el dispositivo."),

        CodeGoogleServerUnavailable => new(
            PlayIntegritySdkErrorKind.GoogleServerUnavailable,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "Los servidores de Google Play no están disponibles temporalmente."),

        CodeClientTransientError => new(
            PlayIntegritySdkErrorKind.ClientTransientError,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "Error transitorio del servicio de integridad en el dispositivo."),

        CodeInternalError => new(
            PlayIntegritySdkErrorKind.InternalError,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: false,
            "Error interno transitorio de Google Play Integrity."),

        CodeIntegrityTokenProviderInvalid => new(
            PlayIntegritySdkErrorKind.TokenProviderInvalid,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: true,
            RequiresProviderRewarm: true,
            "El proveedor de tokens expiró y necesita prepararse de nuevo."),

        CodePlayStoreNotFound => new(
            PlayIntegritySdkErrorKind.PlayStoreNotFound,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "Google Play Store no está instalado o está deshabilitado en este dispositivo."),

        CodePlayStoreVersionOutdated => new(
            PlayIntegritySdkErrorKind.PlayStoreVersionOutdated,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "Actualiza Google Play Store para completar la verificación de integridad."),

        CodePlayServicesNotFound => new(
            PlayIntegritySdkErrorKind.PlayServicesNotFound,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "Google Play Services no está disponible o está deshabilitado en este dispositivo."),

        CodePlayServicesVersionOutdated => new(
            PlayIntegritySdkErrorKind.PlayServicesVersionOutdated,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "Actualiza Google Play Services para completar la verificación de integridad."),

        CodeApiNotAvailable => new(
            PlayIntegritySdkErrorKind.ApiNotAvailable,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "La API de Play Integrity no está disponible en este dispositivo."),

        CodeAppNotInstalled => new(
            PlayIntegritySdkErrorKind.AppNotInstalled,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "Google Play no detectó la instalación de la aplicación."),

        CodeAppUidMismatch => new(
            PlayIntegritySdkErrorKind.AppUidMismatch,
            PlayIntegrityStatus.Unavailable,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "No coincide la identidad del paquete con la solicitud de integridad."),

        CodeCloudProjectNumberIsInvalid => new(
            PlayIntegritySdkErrorKind.CloudProjectNumberInvalid,
            PlayIntegrityStatus.ConfigurationError,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "El número de proyecto de Google Cloud configurado para Play Integrity no es válido."),

        CodeRequestHashTooLong => new(
            PlayIntegritySdkErrorKind.RequestHashTooLong,
            PlayIntegrityStatus.ConfigurationError,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            "El identificador de solicitud (requestHash) excede la longitud permitida."),

        _ => new(
            PlayIntegritySdkErrorKind.Unknown,
            PlayIntegrityStatus.TransientFailure,
            IsRetryable: false,
            RequiresProviderRewarm: false,
            $"No se pudo completar la verificación de integridad (código {errorCode}).")
    };

    /// <summary>Retardo exponencial acotado (400 ms, 1200 ms, 2800 ms) para reintentos de errores transitorios.</summary>
    public static TimeSpan GetBackoffDelay(int attemptZeroBased) => attemptZeroBased switch
    {
        <= 0 => TimeSpan.FromMilliseconds(400),
        1 => TimeSpan.FromMilliseconds(1200),
        _ => TimeSpan.FromMilliseconds(2800)
    };
}
