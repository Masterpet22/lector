using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PlayIntegrityPolicyEngineTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static PlayIntegrityVerdictSnapshot CreateCleanSnapshot() => new(
        PackageName: PlayIntegrityConfig.OfficialAndroidPackageName,
        VersionCode: 9,
        RequestHash: "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        TimestampUtc: BaseNow.AddSeconds(-5),
        Licensing: PlayLicensingVerdict.Licensed,
        AppRecognition: PlayAppRecognitionVerdict.PlayRecognized,
        MatchesOfficialCertificate: true,
        DeviceRecognition: PlayDeviceRecognitionFlags.MeetsBasicIntegrity | PlayDeviceRecognitionFlags.MeetsDeviceIntegrity,
        RecentDeviceActivity: PlayDeviceActivityLevel.Level1,
        PlayProtect: PlayProtectVerdict.NoIssues,
        AppAccessRisk: PlayAppAccessRiskFlags.None);

    private static (ECDsa Key, PlayIntegrityConfig Config) CreateTestKeyAndConfig()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiBase64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var cfg = PlayIntegrityConfig.Default with { VerdictSigningPublicKeySpkiBase64 = spkiBase64 };
        return (key, cfg);
    }

    private static PlayIntegritySignedEnvelope SignDecisionAsWorker(
        ECDsa signingKey,
        PlayIntegrityDecision decision,
        string packageName = PlayIntegrityConfig.OfficialAndroidPackageName,
        string requestHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        string alg = "ES256")
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("packageName", packageName);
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

        var payloadBase64Url = PlayIntegrityPolicyEngine.EncodeBase64Url(buffer.WrittenSpan);
        var sigBytes = signingKey.SignData(
            Encoding.UTF8.GetBytes(payloadBase64Url),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var signatureBase64Url = PlayIntegrityPolicyEngine.EncodeBase64Url(sigBytes);
        return new PlayIntegritySignedEnvelope(alg, "nebula-v1", payloadBase64Url, signatureBase64Url);
    }

    [Fact]
    public void EvaluateSnapshot_CleanSevenSignals_AllowsAllScopesWith7DayGrace()
    {
        var decision = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot(),
            PlayIntegrityConfig.Default,
            BaseNow);

        Assert.Equal(PlayIntegrityAction.Allow, decision.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.None, decision.RemediationDialog);
        Assert.True(decision.AllowLocalReading);
        Assert.True(decision.AllowOnlineFeatures);
        Assert.Empty(decision.Findings);
        Assert.Equal(BaseNow.AddDays(7), decision.OfflineGraceUntilUtc);
        Assert.True(PlayIntegrityPolicyEngine.IsScopeAllowed(decision, PlayIntegrityProtectedScope.LocalReading));
        Assert.True(PlayIntegrityPolicyEngine.IsScopeAllowed(decision, PlayIntegrityProtectedScope.OnlineMetadata));
        Assert.True(PlayIntegrityPolicyEngine.IsScopeAllowed(decision, PlayIntegrityProtectedScope.BackupTransfer));
        Assert.True(PlayIntegrityPolicyEngine.IsScopeAllowed(decision, PlayIntegrityProtectedScope.SensitiveSettings));
    }

    [Fact]
    public void EvaluateSnapshot_Signal1Licensing_UnlicensedRemediatesAndUnevaluatedWarns()
    {
        var unlicensed = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { Licensing = PlayLicensingVerdict.Unlicensed },
            PlayIntegrityConfig.Default,
            BaseNow);

        Assert.Equal(PlayIntegrityAction.Remediate, unlicensed.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.GetLicensed, unlicensed.RemediationDialog);
        Assert.True(unlicensed.AllowLocalReading);
        Assert.False(unlicensed.AllowOnlineFeatures);
        Assert.Equal(BaseNow, unlicensed.OfflineGraceUntilUtc);

        var unevaluated = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { Licensing = PlayLicensingVerdict.Unevaluated },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Warn, unevaluated.Action);
        Assert.True(unevaluated.AllowOnlineFeatures);
    }

    [Fact]
    public void EvaluateSnapshot_Signal2AppIntegrity_RestrictsTamperedAppOrWrongPackage()
    {
        var wrongCert = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { MatchesOfficialCertificate = false },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, wrongCert.Action);
        Assert.True(wrongCert.AllowLocalReading);
        Assert.False(wrongCert.AllowOnlineFeatures);
        Assert.Contains(wrongCert.Findings, f => f.Code == "APP_CERTIFICATE_MISMATCH");

        var unrecognized = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { AppRecognition = PlayAppRecognitionVerdict.UnrecognizedVersion },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, unrecognized.Action);
        Assert.Contains(unrecognized.Findings, f => f.Code == "APP_UNRECOGNIZED_VERSION");

        var wrongPackage = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { PackageName = "com.clone.nebula" },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, wrongPackage.Action);
        Assert.Contains(wrongPackage.Findings, f => f.Code == "APP_PACKAGE_MISMATCH");
    }

    [Fact]
    public void EvaluateSnapshot_Signals3And4_PlayGamesForPcAllowed_BasicWarns_EmptyRestricts()
    {
        // Google Play Games para PC (MEETS_VIRTUAL_INTEGRITY) sin falsos positivos
        var playGamesPc = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { DeviceRecognition = PlayDeviceRecognitionFlags.MeetsVirtualIntegrity },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Allow, playGamesPc.Action);
        Assert.Empty(playGamesPc.Findings);
        Assert.True(playGamesPc.AllowOnlineFeatures);

        var basicOnly = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { DeviceRecognition = PlayDeviceRecognitionFlags.MeetsBasicIntegrity },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Warn, basicOnly.Action);
        Assert.True(basicOnly.AllowOnlineFeatures);

        var noIntegrity = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { DeviceRecognition = PlayDeviceRecognitionFlags.None },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, noIntegrity.Action);
        Assert.True(noIntegrity.AllowLocalReading);
        Assert.False(noIntegrity.AllowOnlineFeatures);
    }

    [Fact]
    public void EvaluateSnapshot_Signals5To7_ActivityPlayProtectAndAppAccessRisk()
    {
        var level3 = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { RecentDeviceActivity = PlayDeviceActivityLevel.Level3 },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Warn, level3.Action);
        Assert.True(PlayIntegrityPolicyEngine.RequiresHyperactivityCooldown(level3));

        var level4 = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { RecentDeviceActivity = PlayDeviceActivityLevel.Level4 },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, level4.Action);
        Assert.False(level4.AllowOnlineFeatures);

        var ppPossible = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { PlayProtect = PlayProtectVerdict.PossibleRisk },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Warn, ppPossible.Action);

        var ppMedium = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { PlayProtect = PlayProtectVerdict.MediumRisk },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, ppMedium.Action);

        var ppHigh = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { PlayProtect = PlayProtectVerdict.HighRisk },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Restrict, ppHigh.Action);

        var knownOverlay = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { AppAccessRisk = PlayAppAccessRiskFlags.KnownOverlays },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Warn, knownOverlay.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.None, knownOverlay.RemediationDialog);
        Assert.True(PlayIntegrityPolicyEngine.RequiresSensitiveViewProtection(knownOverlay));

        var unknownCapture = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with { AppAccessRisk = PlayAppAccessRiskFlags.UnknownCapturing },
            PlayIntegrityConfig.Default,
            BaseNow);
        Assert.Equal(PlayIntegrityAction.Remediate, unknownCapture.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.CloseUnknownAccessRisk, unknownCapture.RemediationDialog);

        var sensitiveBoth = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with
            {
                AppAccessRisk = PlayAppAccessRiskFlags.UnknownOverlays | PlayAppAccessRiskFlags.KnownControlling
            },
            PlayIntegrityConfig.Default,
            BaseNow,
            PlayIntegrityProtectedScope.SensitiveSettings);
        Assert.Equal(PlayIntegrityAction.Remediate, sensitiveBoth.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.CloseAllAccessRisk, sensitiveBoth.RemediationDialog);
    }

    [Fact]
    public void EvaluateSnapshot_MultipleRisks_CombinesHighestSeverityAndHighestPriorityRemediation()
    {
        var combined = PlayIntegrityPolicyEngine.EvaluateSnapshot(
            CreateCleanSnapshot() with
            {
                Licensing = PlayLicensingVerdict.Unlicensed,
                PlayProtect = PlayProtectVerdict.HighRisk,
                AppAccessRisk = PlayAppAccessRiskFlags.UnknownControlling
            },
            PlayIntegrityConfig.Default,
            BaseNow);

        Assert.Equal(PlayIntegrityAction.Restrict, combined.Action);
        Assert.Equal(PlayIntegrityRemediationDialog.GetLicensed, combined.RemediationDialog);
        Assert.Equal(3, combined.Findings.Count);
        Assert.True(combined.AllowLocalReading);
        Assert.False(combined.AllowOnlineFeatures);
    }

    [Fact]
    public void VerifySignedEnvelope_ValidatesEs256Signature_AndRejectsTamperedOrMismatchedEnvelopes()
    {
        using var keyPair = CreateTestKeyAndConfig().Key;
        var cfg = PlayIntegrityConfig.Default with
        {
            VerdictSigningPublicKeySpkiBase64 = Convert.ToBase64String(keyPair.ExportSubjectPublicKeyInfo())
        };
        var expectedHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        var cleanDecision = PlayIntegrityPolicyEngine.EvaluateSnapshot(CreateCleanSnapshot(), cfg, BaseNow);
        var envelope = SignDecisionAsWorker(keyPair, cleanDecision, requestHash: expectedHash);

        // Round-trip JSON de SecureStorage
        var rehydrated = PlayIntegritySignedEnvelope.TryFromJson(envelope.ToJson());
        Assert.NotNull(rehydrated);

        var valid = PlayIntegrityPolicyEngine.VerifySignedEnvelope(rehydrated, cfg, BaseNow, expectedHash);
        Assert.True(valid.IsValid);
        Assert.NotNull(valid.Decision);
        Assert.Equal(PlayIntegrityAction.Allow, valid.Decision!.Action);
        Assert.Equal(BaseNow.AddDays(7), valid.ValidUntilUtc);

        // Manipulación de un solo carácter en payload
        var tamperedPayload = rehydrated! with
        {
            Payload = rehydrated.Payload[..^2] + (rehydrated.Payload.EndsWith("AA") ? "BB" : "AA")
        };
        var tamperedResult = PlayIntegrityPolicyEngine.VerifySignedEnvelope(tamperedPayload, cfg, BaseNow);
        Assert.False(tamperedResult.IsValid);
        Assert.Equal("SIGNATURE_INVALID", tamperedResult.FailureCode);

        // Algoritmo inválido
        var badAlg = SignDecisionAsWorker(keyPair, cleanDecision, alg: "HS256");
        Assert.Equal("UNSUPPORTED_ALGORITHM",
            PlayIntegrityPolicyEngine.VerifySignedEnvelope(badAlg, cfg, BaseNow).FailureCode);

        // RequestHash distinto
        Assert.Equal("REQUEST_HASH_MISMATCH",
            PlayIntegrityPolicyEngine.VerifySignedEnvelope(rehydrated, cfg, BaseNow, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa").FailureCode);

        // Paquete distinto firmado por otra clave/origen
        var wrongPkg = SignDecisionAsWorker(keyPair, cleanDecision, packageName: "com.fake.app");
        Assert.Equal("PACKAGE_MISMATCH",
            PlayIntegrityPolicyEngine.VerifySignedEnvelope(wrongPkg, cfg, BaseNow).FailureCode);
    }

    [Fact]
    public void EvaluateOfflineCache_Enforces7DayGrace_24HourSilentRefresh_AndTamperRejection()
    {
        var (key, cfg) = CreateTestKeyAndConfig();
        using var _ = key;
        var cleanDecision = PlayIntegrityPolicyEngine.EvaluateSnapshot(CreateCleanSnapshot(), cfg, BaseNow);
        var envelope = SignDecisionAsWorker(key, cleanDecision);

        // Día 3 sin conexión: lectura local y gracia vigentes, sin necesidad de refrescar offline
        var day3Offline = PlayIntegrityPolicyEngine.EvaluateOfflineCache(
            envelope, cfg, BaseNow.AddDays(3), isOnline: false);
        Assert.True(day3Offline.CacheWasValid);
        Assert.False(day3Offline.CacheTampered);
        Assert.True(day3Offline.IsWithinOfflineGrace);
        Assert.False(day3Offline.NeedsBackgroundRefresh);
        Assert.True(day3Offline.Decision.AllowLocalReading);
        Assert.True(day3Offline.Decision.AllowOnlineFeatures);
        Assert.True(day3Offline.Decision.FromOfflineCache);

        // 25 horas con conexión: sigue en gracia pero pide revalidación silenciosa
        var hour25Online = PlayIntegrityPolicyEngine.EvaluateOfflineCache(
            envelope, cfg, BaseNow.AddHours(25), isOnline: true);
        Assert.True(hour25Online.IsWithinOfflineGrace);
        Assert.True(hour25Online.NeedsBackgroundRefresh);

        // Día 8 sin conexión (venció gracia de 7 días): lectura local sigue activa, online bloqueado
        var day8Offline = PlayIntegrityPolicyEngine.EvaluateOfflineCache(
            envelope, cfg, BaseNow.AddDays(8), isOnline: false);
        Assert.True(day8Offline.CacheWasValid);
        Assert.False(day8Offline.IsWithinOfflineGrace);
        Assert.True(day8Offline.NeedsBackgroundRefresh);
        Assert.True(day8Offline.Decision.AllowLocalReading);
        Assert.False(day8Offline.Decision.AllowOnlineFeatures);
        Assert.Contains(day8Offline.Decision.Findings, f => f.Code == PlayIntegrityPolicyEngine.CodeOfflineGraceExpired);

        // Caché manipulado: rechazado inmediatamente
        var tampered = envelope with { Signature = "AAAA" + envelope.Signature[4..] };
        var tamperedEval = PlayIntegrityPolicyEngine.EvaluateOfflineCache(
            tampered, cfg, BaseNow.AddHours(1), isOnline: false);
        Assert.False(tamperedEval.CacheWasValid);
        Assert.True(tamperedEval.CacheTampered);
        Assert.True(tamperedEval.Decision.AllowLocalReading);
        Assert.False(tamperedEval.Decision.AllowOnlineFeatures);
    }

    [Fact]
    public async Task Coordinator_VerifiesLive_PersistsCache_WorksOffline_AndEvictsTamperedCache()
    {
        var (key, cfg) = CreateTestKeyAndConfig();
        using var _ = key;

        var currentNow = BaseNow;
        var cache = new InMemoryCacheStore();
        var connectivity = new FakeConnectivity { IsConnected = true };
        var sdk = new FakeIntegrityService(cfg);
        var backend = new FakeBackendClient(req =>
        {
            var decision = PlayIntegrityPolicyEngine.EvaluateSnapshot(CreateCleanSnapshot(), cfg, currentNow);
            return new PlayIntegrityBackendResult(
                true,
                SignDecisionAsWorker(key, decision, requestHash: req.RequestHash),
                null,
                null,
                false);
        });

        using var coordinator = new PlayIntegrityCoordinator(
            sdk,
            backend,
            cache,
            connectivity,
            utcNow: () => currentNow);

        // 1. Primera evaluación con red: consulta SDK + backend y guarda sobre firmado
        var live = await coordinator.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "fetch-tags");
        Assert.True(live.IsScopeAllowed);
        Assert.False(live.FromOfflineCache);
        Assert.Equal(1, sdk.RequestCount);
        Assert.Equal(1, backend.CallCount);
        Assert.NotNull(cache.Stored);

        // 2. Dos días después SIN internet: usa caché firmado sin tocar SDK ni backend
        connectivity.IsConnected = false;
        currentNow = BaseNow.AddDays(2);
        var offlineRead = await coordinator.EvaluateScopeAsync(PlayIntegrityProtectedScope.LocalReading, "open-pdf");
        Assert.True(offlineRead.IsScopeAllowed);
        Assert.True(offlineRead.FromOfflineCache);
        Assert.Equal(1, sdk.RequestCount);
        Assert.Equal(1, backend.CallCount);

        // 3. Si alguien manipula el caché en almacenamiento, se descarta automáticamente
        cache.Stored = cache.Stored! with { Payload = cache.Stored.Payload[..^3] + "XYZ" };
        var tamperedOffline = await coordinator.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "fetch-tags");
        Assert.True(tamperedOffline.CacheWasTampered);
        Assert.False(tamperedOffline.IsScopeAllowed);
        Assert.True(tamperedOffline.Decision.AllowLocalReading);
        Assert.Null(cache.Stored);
        Assert.Equal(1, cache.ClearCount);

        // 4. Al recuperar conectividad, la revalidación silenciosa repuebla el caché firmado
        connectivity.IsConnected = true;
        await coordinator.TryTriggerBackgroundRefreshIfOnlineAsync();
        Assert.Equal(2, sdk.RequestCount);
        Assert.Equal(2, backend.CallCount);
        Assert.NotNull(cache.Stored);
    }

    [Fact]
    public async Task Coordinator_DevelopmentBypassAndWindows_NeverBlockOrCallBackend()
    {
        var (_, cfg) = CreateTestKeyAndConfig();
        var cache = new InMemoryCacheStore();
        var connectivity = new FakeConnectivity { IsConnected = false };
        var bypassSdk = new FakeIntegrityService(cfg, statusOverride: PlayIntegrityStatus.DevelopmentBypass);
        var backend = new FakeBackendClient(_ => throw new InvalidOperationException("No debe invocar backend"));

        using var devCoord = new PlayIntegrityCoordinator(bypassSdk, backend, cache, connectivity, utcNow: () => BaseNow);
        connectivity.IsConnected = true;
        var devResult = await devCoord.EvaluateScopeAsync(PlayIntegrityProtectedScope.OnlineMetadata, "dev-test");
        Assert.True(devResult.IsScopeAllowed);
        Assert.Equal(PlayIntegrityStatus.DevelopmentBypass, devResult.Status);
        Assert.Equal(0, backend.CallCount);

        var winSdk = new FakeIntegrityService(cfg, supportedOnPlatform: false, statusOverride: PlayIntegrityStatus.NotApplicable);
        using var winCoord = new PlayIntegrityCoordinator(winSdk, backend, cache, connectivity, utcNow: () => BaseNow);
        var winResult = await winCoord.EvaluateScopeAsync(PlayIntegrityProtectedScope.LocalReading, "win-open");
        Assert.True(winResult.IsScopeAllowed);
        Assert.Equal(PlayIntegrityStatus.NotApplicable, winResult.Status);
        Assert.Equal(0, backend.CallCount);
    }

    private sealed class InMemoryCacheStore : IPlayIntegrityCacheStore
    {
        public PlayIntegritySignedEnvelope? Stored { get; set; }
        public int ClearCount { get; private set; }

        public Task<PlayIntegritySignedEnvelope?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Stored);

        public Task SaveAsync(PlayIntegritySignedEnvelope envelope, CancellationToken cancellationToken = default)
        {
            Stored = envelope;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            ClearCount++;
            Stored = null;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeConnectivity : IPlayIntegrityConnectivity
    {
        public bool IsConnected { get; set; }
        public event EventHandler? ConnectivityRestored;
        public void RaiseRestored() => ConnectivityRestored?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeIntegrityService : IPlayIntegrityService
    {
        private readonly PlayIntegrityStatus _statusOverride;

        public FakeIntegrityService(
            PlayIntegrityConfig config,
            bool supportedOnPlatform = true,
            PlayIntegrityStatus statusOverride = PlayIntegrityStatus.TokenAcquired)
        {
            Configuration = config;
            IsSupportedOnCurrentPlatform = supportedOnPlatform;
            _statusOverride = statusOverride;
        }

        public PlayIntegrityConfig Configuration { get; }
        public bool IsSupportedOnCurrentPlatform { get; }
        public bool IsWarmupCompleted => true;
        public int RequestCount { get; private set; }

        public Task WarmUpAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<PlayIntegrityEvaluation> RequestIntegrityAsync(
            PlayIntegrityRequest request,
            CancellationToken cancellationToken = default)
        {
            RequestCount++;
            var hash = PlayIntegrityRequestHash.NormalizeOrCompute(request);
            return Task.FromResult(new PlayIntegrityEvaluation(
                Status: _statusOverride,
                Scope: request.Scope,
                ActivePackageName: _statusOverride == PlayIntegrityStatus.DevelopmentBypass
                    ? PlayIntegrityConfig.LocalTestAndroidPackageName
                    : PlayIntegrityConfig.OfficialAndroidPackageName,
                RequestHash: hash,
                Token: _statusOverride == PlayIntegrityStatus.TokenAcquired ? $"mock-token-{RequestCount:D8}-abcdef1234567890" : null,
                SdkError: PlayIntegritySdkErrorKind.None,
                RawSdkErrorCode: null,
                IsRetryable: false,
                IsRemediable: false,
                SummaryMessage: "OK",
                Decision: null,
                EvaluatedAtUtc: BaseNow));
        }

        public Task<PlayIntegrityRemediationOutcome> TryShowRemediationDialogAsync(
            PlayIntegrityRemediationDialog dialog,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PlayIntegrityRemediationOutcome.NotSupported);
    }

    private sealed class FakeBackendClient : IPlayIntegrityBackendClient
    {
        private readonly Func<PlayIntegrityBackendRequest, PlayIntegrityBackendResult> _handler;

        public FakeBackendClient(Func<PlayIntegrityBackendRequest, PlayIntegrityBackendResult> handler)
        {
            _handler = handler;
        }

        public int CallCount { get; private set; }

        public Task<PlayIntegrityBackendResult> VerifyTokenAsync(
            PlayIntegrityBackendRequest request,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_handler(request));
        }
    }
}
