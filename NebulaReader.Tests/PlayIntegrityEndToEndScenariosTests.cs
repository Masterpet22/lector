using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

/// <summary>
/// Pruebas de extremo a extremo de los 7 escenarios de Google Play Console (Fase 6)
/// validando el contrato Worker ES256 -> PlayIntegrityPolicyEngine -> PlayIntegrityCoordinator -> UI.
/// </summary>
public sealed class PlayIntegrityEndToEndScenariosTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);

    private static PlayIntegrityVerdictSnapshot CleanSnapshot() => new(
        PackageName: PlayIntegrityConfig.OfficialAndroidPackageName,
        VersionCode: 10,
        RequestHash: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        TimestampUtc: Now.AddSeconds(-4),
        Licensing: PlayLicensingVerdict.Licensed,
        AppRecognition: PlayAppRecognitionVerdict.PlayRecognized,
        MatchesOfficialCertificate: true,
        DeviceRecognition: PlayDeviceRecognitionFlags.MeetsBasicIntegrity | PlayDeviceRecognitionFlags.MeetsDeviceIntegrity,
        RecentDeviceActivity: PlayDeviceActivityLevel.Level1,
        PlayProtect: PlayProtectVerdict.NoIssues,
        AppAccessRisk: PlayAppAccessRiskFlags.None);

    private static async Task<(PlayIntegrityCoordinatorResult Result, PlayIntegrityUiNotice Notice, PlayIntegritySettingsSummary Summary)>
        RunScenarioAsync(
            PlayIntegrityVerdictSnapshot snapshot,
            PlayIntegrityProtectedScope scope = PlayIntegrityProtectedScope.OnlineMetadata)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cfg = PlayIntegrityConfig.Default with
        {
            VerdictSigningPublicKeySpkiBase64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
        };

        var cache = new MemoryCache();
        var net = new StaticConnectivity { IsConnected = true };
        var sdk = new StubIntegrityService(cfg);
        var backend = new StubBackend(req =>
        {
            var decision = PlayIntegrityPolicyEngine.EvaluateSnapshot(snapshot, cfg, Now, scope);
            return new PlayIntegrityBackendResult(true, Sign(key, decision, req.RequestHash), null, null, false);
        });

        using var coord = new PlayIntegrityCoordinator(sdk, backend, cache, net, utcNow: () => Now);
        var result = await coord.EvaluateScopeAsync(scope, $"scenario-{scope}");
        var cached = await coord.GetCachedEvaluationAsync();
        var notice = PlayIntegrityUiPresentation.BuildNotice(result, scope);
        var summary = PlayIntegrityUiPresentation.BuildSettingsSummary(cached, result, isTestChannel: false, Now);
        return (result, notice, summary);
    }

    [Fact]
    public async Task Scenario1_PlayLicensing_LicensedVsUnlicensed()
    {
        var (ok, _, okSummary) = await RunScenarioAsync(CleanSnapshot());
        Assert.True(ok.IsScopeAllowed);
        Assert.Equal(PlayIntegrityAction.Allow, ok.Decision.Action);
        Assert.Equal("Verificado", okSummary.BadgeText);

        var (unlicensed, notice, summary) = await RunScenarioAsync(
            CleanSnapshot() with { Licensing = PlayLicensingVerdict.Unlicensed });
        Assert.False(unlicensed.IsScopeAllowed);
        Assert.True(unlicensed.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Remediate, unlicensed.Decision.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.GetLicensed, unlicensed.Decision.RemediationDialog);
        Assert.Contains(notice.Actions, a => a.Kind == PlayIntegrityUiActionKind.OpenGooglePlay);
        Assert.Contains(notice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);
        Assert.Equal("Acción requerida", summary.BadgeText);
    }

    [Fact]
    public async Task Scenario2_AppIntegrity_RecognizedVsUnrecognized()
    {
        var (bad, notice, summary) = await RunScenarioAsync(
            CleanSnapshot() with { AppRecognition = PlayAppRecognitionVerdict.UnrecognizedVersion });
        Assert.False(bad.IsScopeAllowed);
        Assert.True(bad.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Restrict, bad.Decision.Action);
        Assert.Equal("Instalación no verificada", notice.Title);
        Assert.Contains(notice.Actions, a => a.Kind == PlayIntegrityUiActionKind.OpenGooglePlay);
        Assert.Equal("Restringido", summary.BadgeText);
    }

    [Fact]
    public async Task Scenario3_DeviceIntegrity_CertifiedVsRisky()
    {
        var (risky, notice, summary) = await RunScenarioAsync(
            CleanSnapshot() with { DeviceRecognition = PlayDeviceRecognitionFlags.None });
        Assert.False(risky.IsScopeAllowed);
        Assert.True(risky.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Restrict, risky.Decision.Action);
        Assert.Equal("Dispositivo no certificado", notice.Title);
        Assert.Equal("Restringido", summary.BadgeText);
    }

    [Fact]
    public async Task Scenario4_VirtualIntegrity_PlayGamesForPcAllowedWithoutFalsePositive()
    {
        var (pc, _, summary) = await RunScenarioAsync(
            CleanSnapshot() with { DeviceRecognition = PlayDeviceRecognitionFlags.MeetsVirtualIntegrity });
        Assert.True(pc.IsScopeAllowed);
        Assert.Equal(PlayIntegrityAction.Allow, pc.Decision.Action);
        Assert.Empty(pc.Decision.Findings);
        Assert.Equal("Verificado", summary.BadgeText);
    }

    [Fact]
    public async Task Scenario5_RecentDeviceActivity_NormalVsHyperactive()
    {
        var (level3, _, warnSummary) = await RunScenarioAsync(
            CleanSnapshot() with { RecentDeviceActivity = PlayDeviceActivityLevel.Level3 });
        Assert.True(level3.IsScopeAllowed);
        Assert.Equal(PlayIntegrityAction.Warn, level3.Decision.Action);
        Assert.True(PlayIntegrityPolicyEngine.RequiresHyperactivityCooldown(level3.Decision));
        Assert.Equal("Aviso", warnSummary.BadgeText);

        var (level4, notice, restSummary) = await RunScenarioAsync(
            CleanSnapshot() with { RecentDeviceActivity = PlayDeviceActivityLevel.Level4 });
        Assert.False(level4.IsScopeAllowed);
        Assert.True(level4.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Restrict, level4.Decision.Action);
        Assert.Equal("Límite temporal de actividad", notice.Title);
        Assert.Equal("Restringido", restSummary.BadgeText);
    }

    [Fact]
    public async Task Scenario6_PlayProtect_NoIssuesVsMalwareRisk()
    {
        var (highRisk, notice, summary) = await RunScenarioAsync(
            CleanSnapshot() with { PlayProtect = PlayProtectVerdict.HighRisk });
        Assert.False(highRisk.IsScopeAllowed);
        Assert.True(highRisk.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Restrict, highRisk.Decision.Action);
        Assert.Equal("Amenaza detectada por Play Protect", notice.Title);
        Assert.Contains(notice.Actions, a => a.Kind == PlayIntegrityUiActionKind.OpenGooglePlay);
        Assert.Equal("Restringido", summary.BadgeText);
    }

    [Fact]
    public async Task Scenario7_AppAccessRisk_CleanVsUnknownCapturingAndSensitiveAllAccessRisk()
    {
        var (unknownRisk, notice, summary) = await RunScenarioAsync(
            CleanSnapshot() with { AppAccessRisk = PlayAppAccessRiskFlags.UnknownCapturing });
        Assert.False(unknownRisk.IsScopeAllowed);
        Assert.True(unknownRisk.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Remediate, unknownRisk.Decision.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.CloseUnknownAccessRisk, unknownRisk.Decision.RemediationDialog);
        Assert.Equal("Apps con permisos riesgosos activas", notice.Title);
        Assert.Equal("Acción requerida", summary.BadgeText);

        var (allRisk, _, _) = await RunScenarioAsync(
            CleanSnapshot() with
            {
                AppAccessRisk = PlayAppAccessRiskFlags.UnknownOverlays | PlayAppAccessRiskFlags.KnownCapturing
            },
            PlayIntegrityProtectedScope.SensitiveSettings);
        Assert.Equal(PlayIntegrityRemediationDialog.CloseAllAccessRisk, allRisk.Decision.RemediationDialog);
    }

    [Fact]
    public async Task AllUnevaluatedSignals_PreserveLocalReadingAndWarnSafely()
    {
        var allUnevaluated = new PlayIntegrityVerdictSnapshot(
            PackageName: PlayIntegrityConfig.OfficialAndroidPackageName,
            VersionCode: 10,
            RequestHash: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            TimestampUtc: Now,
            Licensing: PlayLicensingVerdict.Unevaluated,
            AppRecognition: PlayAppRecognitionVerdict.Unevaluated,
            MatchesOfficialCertificate: false,
            DeviceRecognition: PlayDeviceRecognitionFlags.MeetsBasicIntegrity,
            RecentDeviceActivity: PlayDeviceActivityLevel.Unevaluated,
            PlayProtect: PlayProtectVerdict.Unevaluated,
            AppAccessRisk: PlayAppAccessRiskFlags.None);

        var (res, _, summary) = await RunScenarioAsync(allUnevaluated, PlayIntegrityProtectedScope.LocalReading);
        Assert.True(res.IsScopeAllowed);
        Assert.True(res.Decision.AllowLocalReading);
        Assert.Equal(PlayIntegrityAction.Warn, res.Decision.Action);
        Assert.Equal("Aviso", summary.BadgeText);
    }

    [Fact]
    public async Task BackendTransientFailure_PreservesLocalReadingGracefully()
    {
        var cfg = PlayIntegrityConfig.Default;
        var cache = new MemoryCache();
        var net = new StaticConnectivity { IsConnected = true };
        var sdk = new StubIntegrityService(cfg);
        var failingBackend = new StubBackend(_ => new PlayIntegrityBackendResult(
            IsSuccess: false,
            SignedEnvelope: null,
            ErrorCode: "NETWORK_ERROR",
            ErrorMessage: "Sin conexión al backend",
            IsRetryable: true));

        using var coord = new PlayIntegrityCoordinator(sdk, failingBackend, cache, net, utcNow: () => Now);
        var localRead = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.LocalReading, "open-book");
        Assert.True(localRead.IsScopeAllowed);
        Assert.True(localRead.Decision.AllowLocalReading);

        var onlineLookup = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "fetch-tags");
        Assert.False(onlineLookup.IsScopeAllowed);
        Assert.True(onlineLookup.Decision.AllowLocalReading);
    }

    [Fact]
    public async Task ExistingUser_DegradingBelowStoreDeviceIntegrityFilter_AlwaysKeepsOfflineLocalReading()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var cfg = PlayIntegrityConfig.Default with
        {
            VerdictSigningPublicKeySpkiBase64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
        };

        var currentDeviceFlags = PlayDeviceRecognitionFlags.MeetsBasicIntegrity | PlayDeviceRecognitionFlags.MeetsDeviceIntegrity;
        var cache = new MemoryCache();
        var net = new StaticConnectivity { IsConnected = true };
        var sdk = new StubIntegrityService(cfg);
        var backend = new StubBackend(req =>
        {
            var snap = CleanSnapshot() with { DeviceRecognition = currentDeviceFlags };
            var decision = PlayIntegrityPolicyEngine.EvaluateSnapshot(snap, cfg, Now);
            return new PlayIntegrityBackendResult(true, Sign(key, decision, req.RequestHash), null, null, false);
        });

        using var coord = new PlayIntegrityCoordinator(sdk, backend, cache, net, utcNow: () => Now);

        // 1. Usuario existente inicialmente certificado (MEETS_DEVICE_INTEGRITY -> Allow)
        var initial = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "initial-check");
        Assert.True(initial.IsScopeAllowed);
        Assert.Equal(PlayIntegrityAction.Allow, initial.Decision.Action);

        // 2. El dispositivo cae a solo MEETS_BASIC_INTEGRITY: aviso no bloqueante y lectura local intacta
        currentDeviceFlags = PlayDeviceRecognitionFlags.MeetsBasicIntegrity;
        var degradedBasic = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "recheck-basic", forceRefresh: true);
        Assert.Equal(PlayIntegrityAction.Warn, degradedBasic.Decision.Action);
        Assert.True(degradedBasic.Decision.AllowLocalReading);
        Assert.True(degradedBasic.IsScopeAllowed);
        var basicNotice = PlayIntegrityUiPresentation.BuildNotice(degradedBasic, PlayIntegrityProtectedScope.LocalReading);
        Assert.Contains("lectura sin conexión", basicNotice.Message);

        // 3. El dispositivo pierde toda integridad: funciones en línea restringidas, pero lectura local offline SIEMPRE permitida
        currentDeviceFlags = PlayDeviceRecognitionFlags.None;
        var degradedNone = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "recheck-none", forceRefresh: true);
        Assert.Equal(PlayIntegrityAction.Restrict, degradedNone.Decision.Action);
        Assert.False(degradedNone.IsScopeAllowed);
        Assert.True(degradedNone.Decision.AllowLocalReading);

        net.IsConnected = false;
        var offlineLocalAfterLoss = await coord.EvaluateScopeAsync(PlayIntegrityProtectedScope.LocalReading, "open-local-epub");
        Assert.True(offlineLocalAfterLoss.IsScopeAllowed);
        Assert.True(offlineLocalAfterLoss.Decision.AllowLocalReading);

        var failedNotice = PlayIntegrityUiPresentation.BuildNotice(degradedNone, PlayIntegrityProtectedScope.OnlineMetadata);
        Assert.Contains("lectura sin conexión", failedNotice.Message);
        Assert.Contains(failedNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);
    }

    private static PlayIntegritySignedEnvelope Sign(ECDsa key, PlayIntegrityDecision decision, string requestHash)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("packageName", PlayIntegrityConfig.OfficialAndroidPackageName);
            writer.WriteString("requestHash", requestHash);
            writer.WriteString("action", decision.Action.ToString());
            writer.WriteString("remediationDialog", decision.RemediationDialog.ToString());
            writer.WriteBoolean("allowLocalReading", decision.AllowLocalReading);
            writer.WriteBoolean("allowOnlineFeatures", decision.AllowOnlineFeatures);
            writer.WritePropertyName("findings");
            writer.WriteStartArray();
            foreach (var f in decision.Findings)
            {
                writer.WriteStartObject();
                writer.WriteString("signal", f.Signal.ToString());
                writer.WriteString("action", f.Action.ToString());
                writer.WriteString("code", f.Code);
                writer.WriteString("userMessage", f.UserMessage);
                writer.WriteString("remediation", f.Remediation.ToString());
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("evaluatedAtUtc", decision.EvaluatedAtUtc.ToString("O"));
            writer.WriteString("validUntilUtc", decision.OfflineGraceUntilUtc.ToString("O"));
            writer.WriteEndObject();
        }

        var payload = PlayIntegrityPolicyEngine.EncodeBase64Url(buffer.WrittenSpan);
        var sig = key.SignData(
            Encoding.UTF8.GetBytes(payload),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new PlayIntegritySignedEnvelope("ES256", "nebula-v1", payload, PlayIntegrityPolicyEngine.EncodeBase64Url(sig));
    }

    private sealed class MemoryCache : IPlayIntegrityCacheStore
    {
        private PlayIntegritySignedEnvelope? _stored;
        public Task<PlayIntegritySignedEnvelope?> LoadAsync(CancellationToken ct = default) => Task.FromResult(_stored);
        public Task SaveAsync(PlayIntegritySignedEnvelope envelope, CancellationToken ct = default) { _stored = envelope; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken ct = default) { _stored = null; return Task.CompletedTask; }
    }

    private sealed class StaticConnectivity : IPlayIntegrityConnectivity
    {
        public bool IsConnected { get; set; }
        public event EventHandler? ConnectivityRestored { add { } remove { } }
    }

    private sealed class StubIntegrityService(PlayIntegrityConfig config) : IPlayIntegrityService
    {
        public PlayIntegrityConfig Configuration { get; } = config;
        public bool IsSupportedOnCurrentPlatform => true;
        public bool IsWarmupCompleted => true;
        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<PlayIntegrityEvaluation> RequestIntegrityAsync(PlayIntegrityRequest request, CancellationToken ct = default) =>
            Task.FromResult(new PlayIntegrityEvaluation(
                PlayIntegrityStatus.TokenAcquired,
                request.Scope,
                PlayIntegrityConfig.OfficialAndroidPackageName,
                PlayIntegrityRequestHash.NormalizeOrCompute(request),
                "mock-play-integrity-token-1234567890",
                PlayIntegritySdkErrorKind.None,
                null,
                false,
                false,
                "OK",
                null,
                Now));
        public Task<PlayIntegrityRemediationOutcome> TryShowRemediationDialogAsync(PlayIntegrityRemediationDialog dialog, CancellationToken ct = default) =>
            Task.FromResult(PlayIntegrityRemediationOutcome.NotSupported);
    }

    private sealed class StubBackend(Func<PlayIntegrityBackendRequest, PlayIntegrityBackendResult> handler) : IPlayIntegrityBackendClient
    {
        public Task<PlayIntegrityBackendResult> VerifyTokenAsync(PlayIntegrityBackendRequest request, CancellationToken ct = default) =>
            Task.FromResult(handler(request));
    }
}
