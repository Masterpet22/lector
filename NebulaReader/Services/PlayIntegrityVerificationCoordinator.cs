namespace NebulaReader.Services;

public interface IPlayIntegrityCacheStore
{
    Task<PlayIntegritySignedEnvelope?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(PlayIntegritySignedEnvelope envelope, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IPlayIntegrityConnectivity
{
    bool IsConnected { get; }
    event EventHandler? ConnectivityRestored;
}

public sealed record PlayIntegrityBackendRequest(
    string Token,
    string RequestHash,
    string AppVersion,
    string Channel,
    string DeviceId);

public sealed record PlayIntegrityBackendResult(
    bool IsSuccess,
    PlayIntegritySignedEnvelope? SignedEnvelope,
    string? ErrorCode,
    string? ErrorMessage,
    bool IsRetryable);

public interface IPlayIntegrityBackendClient
{
    Task<PlayIntegrityBackendResult> VerifyTokenAsync(
        PlayIntegrityBackendRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record PlayIntegrityCoordinatorResult(
    PlayIntegrityDecision Decision,
    PlayIntegrityStatus Status,
    bool IsScopeAllowed,
    bool FromOfflineCache,
    bool CacheWasTampered,
    string StatusCode);

public interface IPlayIntegrityCoordinator
{
    /// <summary>Evalúa si una operación del ámbito indicado está permitida aplicando caché offline firmada y revalidación.</summary>
    Task<PlayIntegrityCoordinatorResult> EvaluateScopeAsync(
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    /// <summary>Devuelve el último veredicto válido en caché sin realizar peticiones de red.</summary>
    Task<PlayIntegrityOfflineEvaluation> GetCachedEvaluationAsync(CancellationToken cancellationToken = default);

    /// <summary>Ejecuta una revalidación en segundo plano si hay red y el caché falta, venció o superó las 24 h.</summary>
    Task TryTriggerBackgroundRefreshIfOnlineAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordina el SDK de Play Integrity, el backend HTTPS firmado (`ES256`), el almacenamiento seguro
/// y la ventana de gracia sin conexión para preservar siempre la lectura local.
/// </summary>
public sealed class PlayIntegrityCoordinator : IPlayIntegrityCoordinator, IDisposable
{
    private readonly IPlayIntegrityService _integrityService;
    private readonly IPlayIntegrityBackendClient _backendClient;
    private readonly IPlayIntegrityCacheStore _cacheStore;
    private readonly IPlayIntegrityConnectivity _connectivity;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string> _appVersionProvider;
    private readonly Func<string> _deviceIdProvider;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private bool _disposed;

    public PlayIntegrityCoordinator(
        IPlayIntegrityService integrityService,
        IPlayIntegrityBackendClient backendClient,
        IPlayIntegrityCacheStore cacheStore,
        IPlayIntegrityConnectivity connectivity,
        Func<DateTimeOffset>? utcNow = null,
        Func<string>? appVersionProvider = null,
        Func<string>? deviceIdProvider = null,
        Action<string>? log = null)
    {
        _integrityService = integrityService;
        _backendClient = backendClient;
        _cacheStore = cacheStore;
        _connectivity = connectivity;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _appVersionProvider = appVersionProvider ?? (() => "2.2.0");
        _deviceIdProvider = deviceIdProvider ?? (() => "nebula-install");
        _log = log;

        _connectivity.ConnectivityRestored += OnConnectivityRestored;
    }

    public async Task<PlayIntegrityOfflineEvaluation> GetCachedEvaluationAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _utcNow();
        var cached = await _cacheStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var offlineEval = PlayIntegrityPolicyEngine.EvaluateOfflineCache(
            cached,
            _integrityService.Configuration,
            now,
            _connectivity.IsConnected);

        if (offlineEval.CacheTampered)
        {
            _log?.Invoke($"PlayIntegrity: caché firmado descartado por manipulación ({offlineEval.StatusCode}).");
            await _cacheStore.ClearAsync(cancellationToken).ConfigureAwait(false);
        }

        return offlineEval;
    }

    public async Task<PlayIntegrityCoordinatorResult> EvaluateScopeAsync(
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var now = _utcNow();
        var config = _integrityService.Configuration;

        // En Windows no aplica Play Integrity; devolver acceso inmediato sin tocar red ni caché.
        if (!_integrityService.IsSupportedOnCurrentPlatform)
        {
            var winEval = await _integrityService.RequestIntegrityAsync(
                new PlayIntegrityRequest(scope, operationKey),
                cancellationToken).ConfigureAwait(false);
            var winDecision = winEval.Decision ?? CreateAllowDecision(now, config);
            return new PlayIntegrityCoordinatorResult(
                Decision: winDecision,
                Status: PlayIntegrityStatus.NotApplicable,
                IsScopeAllowed: true,
                FromOfflineCache: false,
                CacheWasTampered: false,
                StatusCode: "NOT_APPLICABLE");
        }

        // 1. Revisar caché firmado en SecureStorage (rechaza cualquier manipulación).
        var cachedEval = await GetCachedEvaluationAsync(cancellationToken).ConfigureAwait(false);

        if (!forceRefresh && cachedEval.CacheWasValid && cachedEval.IsWithinOfflineGrace)
        {
            var allowedFromCache = PlayIntegrityPolicyEngine.IsScopeAllowed(cachedEval.Decision, scope);
            if (scope == PlayIntegrityProtectedScope.LocalReading || allowedFromCache)
            {
                if (cachedEval.NeedsBackgroundRefresh && _connectivity.IsConnected)
                    _ = TryTriggerBackgroundRefreshIfOnlineAsync(CancellationToken.None);

                return new PlayIntegrityCoordinatorResult(
                    Decision: cachedEval.Decision,
                    Status: PlayIntegrityStatus.Verified,
                    IsScopeAllowed: allowedFromCache,
                    FromOfflineCache: true,
                    CacheWasTampered: false,
                    StatusCode: cachedEval.StatusCode);
            }
        }

        // 2. Sin conexión: mantener lectura local operativa y restringir solo operaciones en línea.
        if (!_connectivity.IsConnected)
        {
            return new PlayIntegrityCoordinatorResult(
                Decision: cachedEval.Decision,
                Status: cachedEval.CacheWasValid ? PlayIntegrityStatus.Verified : PlayIntegrityStatus.TransientFailure,
                IsScopeAllowed: PlayIntegrityPolicyEngine.IsScopeAllowed(cachedEval.Decision, scope),
                FromOfflineCache: true,
                CacheWasTampered: cachedEval.CacheTampered,
                StatusCode: cachedEval.StatusCode);
        }

        // 3. Con conexión: solicitar token al SDK y verificarlo en el backend HTTPS firmado.
        return await PerformLiveVerificationAsync(
            scope,
            operationKey,
            forceRefresh,
            fallbackOfflineEval: cachedEval,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task TryTriggerBackgroundRefreshIfOnlineAsync(CancellationToken cancellationToken = default)
    {
        if (!_integrityService.IsSupportedOnCurrentPlatform || !_connectivity.IsConnected)
            return;

        if (!_refreshGate.Wait(0))
            return;

        try
        {
            var cachedEval = await GetCachedEvaluationAsync(cancellationToken).ConfigureAwait(false);
            if (cachedEval.CacheWasValid && cachedEval.IsWithinOfflineGrace && !cachedEval.NeedsBackgroundRefresh)
                return;

            await PerformLiveVerificationCoreAsync(
                PlayIntegrityProtectedScope.LocalReading,
                "background-refresh",
                forceRefresh: false,
                fallbackOfflineEval: cachedEval,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelación normal.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"PlayIntegrity: error no fatal en revalidación silenciosa ({ex.GetType().Name}).");
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<PlayIntegrityCoordinatorResult> PerformLiveVerificationAsync(
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh,
        PlayIntegrityOfflineEvaluation fallbackOfflineEval,
        CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PerformLiveVerificationCoreAsync(
                scope,
                operationKey,
                forceRefresh,
                fallbackOfflineEval,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<PlayIntegrityCoordinatorResult> PerformLiveVerificationCoreAsync(
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh,
        PlayIntegrityOfflineEvaluation fallbackOfflineEval,
        CancellationToken cancellationToken)
    {
        var config = _integrityService.Configuration;
        var sdkEval = await _integrityService.RequestIntegrityAsync(
            new PlayIntegrityRequest(scope, operationKey, ForceRefresh: forceRefresh),
            cancellationToken).ConfigureAwait(false);

        // Canal de pruebas local (app.nebulareader.pruebas) o plataforma no aplicable.
        if (sdkEval.Status is PlayIntegrityStatus.DevelopmentBypass or PlayIntegrityStatus.NotApplicable)
        {
            var bypassDecision = sdkEval.Decision ?? CreateAllowDecision(_utcNow(), config);
            return new PlayIntegrityCoordinatorResult(
                Decision: bypassDecision,
                Status: sdkEval.Status,
                IsScopeAllowed: true,
                FromOfflineCache: false,
                CacheWasTampered: false,
                StatusCode: sdkEval.Status == PlayIntegrityStatus.DevelopmentBypass
                    ? "DEVELOPMENT_BYPASS"
                    : "NOT_APPLICABLE");
        }

        if (sdkEval.Status != PlayIntegrityStatus.TokenAcquired ||
            string.IsNullOrWhiteSpace(sdkEval.Token) ||
            string.IsNullOrWhiteSpace(sdkEval.RequestHash))
        {
            _log?.Invoke($"PlayIntegrity: SDK no entregó token ({sdkEval.Status}, {sdkEval.SdkError}).");
            return BuildFallbackResult(scope, sdkEval.Status, sdkEval.SdkError.ToString(), fallbackOfflineEval);
        }

        var backendResult = await _backendClient.VerifyTokenAsync(
            new PlayIntegrityBackendRequest(
                Token: sdkEval.Token,
                RequestHash: sdkEval.RequestHash,
                AppVersion: _appVersionProvider(),
                Channel: "production",
                DeviceId: _deviceIdProvider()),
            cancellationToken).ConfigureAwait(false);

        if (!backendResult.IsSuccess || backendResult.SignedEnvelope == null)
        {
            _log?.Invoke($"PlayIntegrity: fallo del backend de verificación ({backendResult.ErrorCode ?? "UNKNOWN"}).");
            return BuildFallbackResult(
                scope,
                PlayIntegrityStatus.TransientFailure,
                backendResult.ErrorCode ?? "BACKEND_ERROR",
                fallbackOfflineEval);
        }

        var verification = PlayIntegrityPolicyEngine.VerifySignedEnvelope(
            backendResult.SignedEnvelope,
            config,
            _utcNow(),
            expectedRequestHash: sdkEval.RequestHash);

        if (!verification.IsValid || verification.Decision == null)
        {
            _log?.Invoke($"PlayIntegrity: respuesta del backend rechazada por firma/contrato ({verification.FailureCode}).");
            return BuildFallbackResult(
                scope,
                PlayIntegrityStatus.TransientFailure,
                verification.FailureCode ?? "ENVELOPE_INVALID",
                fallbackOfflineEval);
        }

        await _cacheStore.SaveAsync(backendResult.SignedEnvelope, cancellationToken).ConfigureAwait(false);
        _log?.Invoke($"PlayIntegrity: veredicto firmado almacenado (acción={verification.Decision.Action}, hallazgos={verification.Decision.Findings.Count}).");

        return new PlayIntegrityCoordinatorResult(
            Decision: verification.Decision,
            Status: PlayIntegrityStatus.Verified,
            IsScopeAllowed: PlayIntegrityPolicyEngine.IsScopeAllowed(verification.Decision, scope),
            FromOfflineCache: false,
            CacheWasTampered: fallbackOfflineEval.CacheTampered,
            StatusCode: "VERIFIED");
    }

    private static PlayIntegrityCoordinatorResult BuildFallbackResult(
        PlayIntegrityProtectedScope scope,
        PlayIntegrityStatus status,
        string statusCode,
        PlayIntegrityOfflineEvaluation fallbackOfflineEval)
    {
        return new PlayIntegrityCoordinatorResult(
            Decision: fallbackOfflineEval.Decision,
            Status: status,
            IsScopeAllowed: PlayIntegrityPolicyEngine.IsScopeAllowed(fallbackOfflineEval.Decision, scope),
            FromOfflineCache: true,
            CacheWasTampered: fallbackOfflineEval.CacheTampered,
            StatusCode: statusCode);
    }

    private static PlayIntegrityDecision CreateAllowDecision(DateTimeOffset now, PlayIntegrityConfig config) =>
        new(
            Action: PlayIntegrityAction.Allow,
            RemediationDialog: PlayIntegrityRemediationDialog.None,
            AllowLocalReading: true,
            AllowOnlineFeatures: true,
            Findings: Array.Empty<PlayIntegritySignalFinding>(),
            EvaluatedAtUtc: now,
            OfflineGraceUntilUtc: now + config.OfflineGraceWindow,
            FromOfflineCache: false);

    private void OnConnectivityRestored(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _ = Task.Run(() => TryTriggerBackgroundRefreshIfOnlineAsync(CancellationToken.None));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectivity.ConnectivityRestored -= OnConnectivityRestored;
        _refreshGate.Dispose();
    }
}
