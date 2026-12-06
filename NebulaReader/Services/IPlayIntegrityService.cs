using System.Security.Cryptography;
using System.Text;

namespace NebulaReader.Services;

public enum PlayIntegrityStatus
{
    NotApplicable,
    DevelopmentBypass,
    TokenAcquired,
    Verified,
    TransientFailure,
    Unavailable,
    ConfigurationError
}

public enum PlayIntegritySdkErrorKind
{
    None,
    ApiNotAvailable,
    PlayStoreNotFound,
    NetworkError,
    AppNotInstalled,
    PlayServicesNotFound,
    AppUidMismatch,
    TooManyRequests,
    CannotBindToService,
    GoogleServerUnavailable,
    PlayStoreVersionOutdated,
    PlayServicesVersionOutdated,
    CloudProjectNumberInvalid,
    RequestHashTooLong,
    ClientTransientError,
    TokenProviderInvalid,
    InternalError,
    Unknown
}

public enum PlayIntegrityRemediationOutcome
{
    NotSupported,
    NoActiveToken,
    Successful,
    Cancelled,
    Failed,
    Unavailable
}

/// <summary>Solicitud para obtener o evaluar un token estándar de Play Integrity.</summary>
public sealed record PlayIntegrityRequest(
    PlayIntegrityProtectedScope Scope,
    string OperationKey,
    string? RequestHash = null,
    bool ForceRefresh = false);

/// <summary>Resultado de una solicitud al proveedor de Play Integrity (SDK y/o veredicto).</summary>
public sealed record PlayIntegrityEvaluation(
    PlayIntegrityStatus Status,
    PlayIntegrityProtectedScope Scope,
    string ActivePackageName,
    string? RequestHash,
    string? Token,
    PlayIntegritySdkErrorKind SdkError,
    int? RawSdkErrorCode,
    bool IsRetryable,
    bool IsRemediable,
    string SummaryMessage,
    PlayIntegrityDecision? Decision,
    DateTimeOffset EvaluatedAtUtc)
{
    public bool IsOperational =>
        Status is PlayIntegrityStatus.NotApplicable
            or PlayIntegrityStatus.DevelopmentBypass
            or PlayIntegrityStatus.TokenAcquired
            or PlayIntegrityStatus.Verified;

    public bool RequiresProviderRewarm =>
        SdkError == PlayIntegritySdkErrorKind.TokenProviderInvalid;
}

/// <summary>Generación determinista y segura de `requestHash` SHA-256 para solicitudes de Play Integrity.</summary>
public static class PlayIntegrityRequestHash
{
    public const int MaxAllowedLength = 128;

    public static string ComputeSha256Hex(
        PlayIntegrityProtectedScope scope,
        string operationKey,
        string? nonce = null)
    {
        var normalizedOp = string.IsNullOrWhiteSpace(operationKey) ? "default" : operationKey.Trim();
        var effectiveNonce = string.IsNullOrWhiteSpace(nonce)
            ? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))
            : nonce.Trim();

        var canonical = $"nebula:v1:{scope}:{normalizedOp}:{effectiveNonce}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(hash);
    }

    public static string NormalizeOrCompute(PlayIntegrityRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.RequestHash))
        {
            var trimmed = request.RequestHash.Trim();
            if (trimmed.Length is >= 16 and <= MaxAllowedLength && IsSafeHashAlphabet(trimmed))
                return trimmed;
        }

        return ComputeSha256Hex(request.Scope, request.OperationKey);
    }

    private static bool IsSafeHashAlphabet(string value)
    {
        foreach (var c in value)
        {
            var valid = (c >= 'a' && c <= 'z') ||
                        (c >= 'A' && c <= 'Z') ||
                        (c >= '0' && c <= '9') ||
                        c is '-' or '_';
            if (!valid) return false;
        }
        return true;
    }
}

/// <summary>Servicio multiplataforma para precalentamiento y solicitudes de Google Play Integrity.</summary>
public interface IPlayIntegrityService
{
    PlayIntegrityConfig Configuration { get; }

    bool IsSupportedOnCurrentPlatform { get; }

    bool IsWarmupCompleted { get; }

    /// <summary>Precalienta el proveedor de tokens estándar de Play Integrity sin bloquear el arranque.</summary>
    Task WarmUpAsync(CancellationToken cancellationToken = default);

    /// <summary>Solicita un token de integridad vinculado al <c>requestHash</c> de la operación.</summary>
    Task<PlayIntegrityEvaluation> RequestIntegrityAsync(
        PlayIntegrityRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Invoca un diálogo nativo de remediación de Play Integrity si hay un token activo.</summary>
    Task<PlayIntegrityRemediationOutcome> TryShowRemediationDialogAsync(
        PlayIntegrityRemediationDialog dialog,
        CancellationToken cancellationToken = default);
}
