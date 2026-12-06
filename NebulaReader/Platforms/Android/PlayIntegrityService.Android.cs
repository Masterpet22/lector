using Android.Runtime;
using Xamarin.Google.Android.Play.Core.Integrity;
using Xamarin.Google.Android.Play.Core.Integrity.Model;
using GmsTask = Android.Gms.Tasks.Task;
using IGmsOnCanceledListener = Android.Gms.Tasks.IOnCanceledListener;
using IGmsOnFailureListener = Android.Gms.Tasks.IOnFailureListener;
using IGmsOnSuccessListener = Android.Gms.Tasks.IOnSuccessListener;

namespace NebulaReader.Services;

/// <summary>
/// Implementación Android de <see cref="IPlayIntegrityService"/> sobre la API estándar de Google Play Integrity.
/// Precalienta el proveedor de tokens sin bloquear el arranque y respeta el canal de pruebas local
/// (<c>app.nebulareader.pruebas</c>).
/// </summary>
public sealed class PlayIntegrityService : IPlayIntegrityService
{
    private readonly SemaphoreSlim _providerGate = new(1, 1);
    private readonly object _tokenSync = new();
    private readonly IStandardIntegrityManager _standardIntegrityManager;
    private readonly string _activePackageName;
    private IStandardIntegrityManagerStandardIntegrityTokenProvider? _tokenProvider;
    private StandardIntegrityManagerStandardIntegrityToken? _lastToken;
    private bool _loggedBypass;

    public PlayIntegrityService(PlayIntegrityConfig? configuration = null)
    {
        Configuration = configuration ?? PlayIntegrityConfig.Default;
        var context = Android.App.Application.Context;
        _activePackageName = context.PackageName ?? AppInfo.Current.PackageName ?? string.Empty;
        _standardIntegrityManager = IntegrityManagerFactory.CreateStandard(context);
    }

    public PlayIntegrityConfig Configuration { get; }

    public bool IsSupportedOnCurrentPlatform => true;

    public bool IsWarmupCompleted =>
        Configuration.ShouldBypassForPackage(_activePackageName) || _tokenProvider != null;

    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        if (Configuration.ShouldBypassForPackage(_activePackageName))
        {
            LogBypassOnce();
            return;
        }

        if (!Configuration.IsCloudProjectConfigured)
        {
            DiagnosticLog.Write("PlayIntegrity: CloudProjectNumber no configurado; precalentamiento omitido.");
            return;
        }

        if (_tokenProvider != null)
            return;

        try
        {
            await EnsureProviderPreparedAsync(forceRewarm: false, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelación normal al cerrar o reiniciar la app.
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: error no fatal en precalentamiento", ex);
        }
    }

    public async Task<PlayIntegrityEvaluation> RequestIntegrityAsync(
        PlayIntegrityRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = DateTimeOffset.UtcNow;
        var requestHash = PlayIntegrityRequestHash.NormalizeOrCompute(request);

        if (Configuration.ShouldBypassForPackage(_activePackageName))
        {
            LogBypassOnce();
            var bypassDecision = new PlayIntegrityDecision(
                Action: PlayIntegrityAction.Allow,
                RemediationDialog: PlayIntegrityRemediationDialog.None,
                AllowLocalReading: true,
                AllowOnlineFeatures: true,
                Findings: Array.Empty<PlayIntegritySignalFinding>(),
                EvaluatedAtUtc: now,
                OfflineGraceUntilUtc: now + Configuration.OfflineGraceWindow);

            return new PlayIntegrityEvaluation(
                Status: PlayIntegrityStatus.DevelopmentBypass,
                Scope: request.Scope,
                ActivePackageName: _activePackageName,
                RequestHash: requestHash,
                Token: null,
                SdkError: PlayIntegritySdkErrorKind.None,
                RawSdkErrorCode: null,
                IsRetryable: false,
                IsRemediable: false,
                SummaryMessage: $"Canal de pruebas local ({_activePackageName}): verificación de Google Play omitida de forma segura.",
                Decision: bypassDecision,
                EvaluatedAtUtc: now);
        }

        if (!Configuration.IsCloudProjectConfigured)
        {
            return new PlayIntegrityEvaluation(
                Status: PlayIntegrityStatus.ConfigurationError,
                Scope: request.Scope,
                ActivePackageName: _activePackageName,
                RequestHash: requestHash,
                Token: null,
                SdkError: PlayIntegritySdkErrorKind.CloudProjectNumberInvalid,
                RawSdkErrorCode: PlayIntegrityRetryPolicy.CodeCloudProjectNumberIsInvalid,
                IsRetryable: false,
                IsRemediable: false,
                SummaryMessage: "Falta configurar el proyecto de Google Cloud para Play Integrity.",
                Decision: null,
                EvaluatedAtUtc: now);
        }

        var rewarmedAfterInvalidProvider = false;
        PlayIntegrityEvaluation? lastFailure = null;

        for (var attempt = 0; attempt < PlayIntegrityRetryPolicy.MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var provider = await EnsureProviderPreparedAsync(
                    forceRewarm: request.ForceRefresh && attempt == 0,
                    cancellationToken).ConfigureAwait(false);

                using var tokenRequest = StandardIntegrityManagerStandardIntegrityTokenRequest
                    .InvokeBuilder()!
                    .SetRequestHash(requestHash)!
                    .Build()!;

                var rawResult = await AwaitGmsTaskAsync(provider.Request(tokenRequest), cancellationToken)
                    .ConfigureAwait(false);

                var tokenResult = rawResult?.JavaCast<StandardIntegrityManagerStandardIntegrityToken>()
                    ?? throw new InvalidOperationException("Play Integrity no devolvió un objeto de token válido.");

                var tokenValue = tokenResult.Token();
                if (string.IsNullOrWhiteSpace(tokenValue))
                    throw new InvalidOperationException("Play Integrity devolvió un token vacío.");

                lock (_tokenSync)
                {
                    _lastToken = tokenResult;
                }

                DiagnosticLog.Write($"PlayIntegrity: token estándar obtenido para ámbito {request.Scope} (intento {attempt + 1}).");

                return new PlayIntegrityEvaluation(
                    Status: PlayIntegrityStatus.TokenAcquired,
                    Scope: request.Scope,
                    ActivePackageName: _activePackageName,
                    RequestHash: requestHash,
                    Token: tokenValue,
                    SdkError: PlayIntegritySdkErrorKind.None,
                    RawSdkErrorCode: null,
                    IsRetryable: false,
                    IsRemediable: false,
                    SummaryMessage: "Token de Play Integrity generado correctamente.",
                    Decision: null,
                    EvaluatedAtUtc: DateTimeOffset.UtcNow);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (StandardIntegrityException ex)
            {
                var errorCode = ex.ErrorCode;
                var classification = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(errorCode);
                DiagnosticLog.Write(
                    $"PlayIntegrity: fallo SDK (código {errorCode}, tipo {classification.Kind}, intento {attempt + 1}/{PlayIntegrityRetryPolicy.MaxAttempts}, remediable={ex.IsRemediable}).");

                lastFailure = new PlayIntegrityEvaluation(
                    Status: classification.Status,
                    Scope: request.Scope,
                    ActivePackageName: _activePackageName,
                    RequestHash: requestHash,
                    Token: null,
                    SdkError: classification.Kind,
                    RawSdkErrorCode: errorCode,
                    IsRetryable: classification.IsRetryable,
                    IsRemediable: ex.IsRemediable,
                    SummaryMessage: classification.UserSummary,
                    Decision: null,
                    EvaluatedAtUtc: DateTimeOffset.UtcNow);

                if (classification.RequiresProviderRewarm && !rewarmedAfterInvalidProvider)
                {
                    rewarmedAfterInvalidProvider = true;
                    InvalidateProvider();
                    continue;
                }

                if (!classification.IsRetryable || attempt + 1 >= PlayIntegrityRetryPolicy.MaxAttempts)
                    return lastFailure;

                await System.Threading.Tasks.Task.Delay(
                    PlayIntegrityRetryPolicy.GetBackoffDelay(attempt),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagnosticLog.Write($"PlayIntegrity: error inesperado al solicitar token (intento {attempt + 1})", ex);
                lastFailure = new PlayIntegrityEvaluation(
                    Status: PlayIntegrityStatus.TransientFailure,
                    Scope: request.Scope,
                    ActivePackageName: _activePackageName,
                    RequestHash: requestHash,
                    Token: null,
                    SdkError: PlayIntegritySdkErrorKind.Unknown,
                    RawSdkErrorCode: null,
                    IsRetryable: true,
                    IsRemediable: false,
                    SummaryMessage: "No se pudo solicitar el token de Play Integrity en este momento.",
                    Decision: null,
                    EvaluatedAtUtc: DateTimeOffset.UtcNow);

                if (attempt + 1 >= PlayIntegrityRetryPolicy.MaxAttempts)
                    return lastFailure;

                await System.Threading.Tasks.Task.Delay(
                    PlayIntegrityRetryPolicy.GetBackoffDelay(attempt),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return lastFailure ?? new PlayIntegrityEvaluation(
            Status: PlayIntegrityStatus.TransientFailure,
            Scope: request.Scope,
            ActivePackageName: _activePackageName,
            RequestHash: requestHash,
            Token: null,
            SdkError: PlayIntegritySdkErrorKind.Unknown,
            RawSdkErrorCode: null,
            IsRetryable: true,
            IsRemediable: false,
            SummaryMessage: "No se pudo completar la solicitud de Play Integrity.",
            Decision: null,
            EvaluatedAtUtc: DateTimeOffset.UtcNow);
    }

    public async Task<PlayIntegrityRemediationOutcome> TryShowRemediationDialogAsync(
        PlayIntegrityRemediationDialog dialog,
        CancellationToken cancellationToken = default)
    {
        if (Configuration.ShouldBypassForPackage(_activePackageName) ||
            dialog == PlayIntegrityRemediationDialog.None)
        {
            return PlayIntegrityRemediationOutcome.NotSupported;
        }

        StandardIntegrityManagerStandardIntegrityToken? token;
        lock (_tokenSync)
        {
            token = _lastToken;
        }

        if (token == null)
            return PlayIntegrityRemediationOutcome.NoActiveToken;

        var typeCode = dialog switch
        {
            PlayIntegrityRemediationDialog.GetLicensed => IntegrityDialogTypeCode.GetLicensed,
            PlayIntegrityRemediationDialog.CloseUnknownAccessRisk => IntegrityDialogTypeCode.CloseUnknownAccessRisk,
            PlayIntegrityRemediationDialog.CloseAllAccessRisk => IntegrityDialogTypeCode.CloseAllAccessRisk,
            _ => -1
        };
        if (typeCode < 0)
            return PlayIntegrityRemediationOutcome.NotSupported;

        var activity = Platform.CurrentActivity;
        if (activity == null || activity.IsFinishing || activity.IsDestroyed)
            return PlayIntegrityRemediationOutcome.Unavailable;

        try
        {
            using var tokenResponse = new StandardIntegrityManagerStandardIntegrityDialogRequest
                .StandardIntegrityResponse
                .TokenResponse(token);
            using var dialogRequest = StandardIntegrityManagerStandardIntegrityDialogRequest
                .InvokeBuilder()!
                .SetActivity(activity)!
                .SetStandardIntegrityResponse(tokenResponse)!
                .SetTypeCode(typeCode)!
                .Build()!;

            var dialogTask = await MainThread.InvokeOnMainThreadAsync(
                () => _standardIntegrityManager.ShowDialog(dialogRequest))
                .ConfigureAwait(false);
            var rawOutcome = await AwaitGmsTaskAsync(dialogTask, cancellationToken).ConfigureAwait(false);
            var responseCode = rawOutcome is Java.Lang.Integer intObj ? intObj.IntValue() : IntegrityDialogResponseCode.DialogFailed;

            DiagnosticLog.Write($"PlayIntegrity: diálogo de remediación {dialog} finalizado con código {responseCode}.");

            return responseCode switch
            {
                IntegrityDialogResponseCode.DialogSuccessful => PlayIntegrityRemediationOutcome.Successful,
                IntegrityDialogResponseCode.DialogCancelled => PlayIntegrityRemediationOutcome.Cancelled,
                IntegrityDialogResponseCode.DialogUnavailable => PlayIntegrityRemediationOutcome.Unavailable,
                _ => PlayIntegrityRemediationOutcome.Failed
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write($"PlayIntegrity: fallo al mostrar diálogo de remediación {dialog}", ex);
            return PlayIntegrityRemediationOutcome.Failed;
        }
    }

    private async Task<IStandardIntegrityManagerStandardIntegrityTokenProvider> EnsureProviderPreparedAsync(
        bool forceRewarm,
        CancellationToken cancellationToken)
    {
        if (!forceRewarm && _tokenProvider != null)
            return _tokenProvider;

        await _providerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRewarm && _tokenProvider != null)
                return _tokenProvider;

            if (forceRewarm)
                _tokenProvider = null;

            for (var attempt = 0; attempt < PlayIntegrityRetryPolicy.MaxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var prepareRequest = StandardIntegrityManagerPrepareIntegrityTokenRequest
                        .InvokeBuilder()!
                        .SetCloudProjectNumber(Configuration.CloudProjectNumber)!
                        .Build()!;

                    var rawProvider = await AwaitGmsTaskAsync(
                        _standardIntegrityManager.PrepareIntegrityToken(prepareRequest),
                        cancellationToken).ConfigureAwait(false);

                    var provider = rawProvider?.JavaCast<IStandardIntegrityManagerStandardIntegrityTokenProvider>()
                        ?? throw new InvalidOperationException("Play Integrity no devolvió un proveedor de tokens.");

                    _tokenProvider = provider;
                    DiagnosticLog.Write($"PlayIntegrity: proveedor estándar precalentado (proyecto {Configuration.CloudProjectNumber}, intento {attempt + 1}).");
                    return provider;
                }
                catch (StandardIntegrityException ex)
                {
                    var classification = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(ex.ErrorCode);
                    DiagnosticLog.Write(
                        $"PlayIntegrity: fallo al precalentar proveedor (código {ex.ErrorCode}, tipo {classification.Kind}, intento {attempt + 1}/{PlayIntegrityRetryPolicy.MaxAttempts}).");
                    if (!classification.IsRetryable || attempt + 1 >= PlayIntegrityRetryPolicy.MaxAttempts)
                        throw;

                    await System.Threading.Tasks.Task.Delay(
                        PlayIntegrityRetryPolicy.GetBackoffDelay(attempt),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            throw new InvalidOperationException("No se pudo preparar el proveedor de Play Integrity.");
        }
        finally
        {
            _providerGate.Release();
        }
    }

    private void InvalidateProvider()
    {
        _tokenProvider = null;
    }

    private void LogBypassOnce()
    {
        if (_loggedBypass) return;
        _loggedBypass = true;
        DiagnosticLog.Write($"PlayIntegrity: modo de pruebas activo para paquete '{_activePackageName}' (sin bloqueos locales).");
    }

    private static Task<Java.Lang.Object?> AwaitGmsTaskAsync(GmsTask? gmsTask, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gmsTask);
        var tcs = new TaskCompletionSource<Java.Lang.Object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        if (cancellationToken.CanBeCanceled)
        {
            registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        }

        var listener = new PlayIntegrityGmsTaskListener(tcs, registration);
        gmsTask.AddOnSuccessListener(listener);
        gmsTask.AddOnFailureListener(listener);
        gmsTask.AddOnCanceledListener(listener);
        return tcs.Task;
    }

    /// <summary>
    /// Listener JNI para tareas de Google Play Services (conservado explícitamente en <c>proguard.cfg</c>).
    /// </summary>
    internal sealed class PlayIntegrityGmsTaskListener :
        Java.Lang.Object,
        IGmsOnSuccessListener,
        IGmsOnFailureListener,
        IGmsOnCanceledListener
    {
        private readonly TaskCompletionSource<Java.Lang.Object?> _tcs;
        private readonly CancellationTokenRegistration _registration;

        public PlayIntegrityGmsTaskListener(
            TaskCompletionSource<Java.Lang.Object?> tcs,
            CancellationTokenRegistration registration)
        {
            _tcs = tcs;
            _registration = registration;
        }

        public void OnSuccess(Java.Lang.Object? result)
        {
            _registration.Dispose();
            _tcs.TrySetResult(result);
        }

        public void OnFailure(Java.Lang.Exception e)
        {
            _registration.Dispose();
            _tcs.TrySetException(e);
        }

        public void OnCanceled()
        {
            _registration.Dispose();
            _tcs.TrySetCanceled();
        }
    }
}
