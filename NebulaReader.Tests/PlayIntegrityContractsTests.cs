using System.Security.Cryptography;
using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PlayIntegrityContractsTests
{
    [Fact]
    public void SignalEnum_CoversAllSevenPlayIntegrityServices()
    {
        var signals = Enum.GetValues<PlayIntegritySignalKind>();
        Assert.Equal(7, signals.Length);
        Assert.Contains(PlayIntegritySignalKind.PlayLicensing, signals);
        Assert.Contains(PlayIntegritySignalKind.AppIntegrity, signals);
        Assert.Contains(PlayIntegritySignalKind.DeviceIntegrity, signals);
        Assert.Contains(PlayIntegritySignalKind.VirtualIntegrity, signals);
        Assert.Contains(PlayIntegritySignalKind.RecentDeviceActivity, signals);
        Assert.Contains(PlayIntegritySignalKind.PlayProtectState, signals);
        Assert.Contains(PlayIntegritySignalKind.AppAccessRisk, signals);
    }

    [Fact]
    public void DefaultConfig_TargetsOfficialPackage_AndEnforcesHttpsAndOfflineGrace()
    {
        var cfg = PlayIntegrityConfig.Default;
        Assert.Equal("app.nebulareader.mobile", cfg.ExpectedPackageName);
        Assert.Equal(551098882515L, cfg.CloudProjectNumber);
        Assert.Equal(PlayIntegrityConfig.OfficialVerificationEndpointUrl, cfg.VerificationEndpointUrl);
        Assert.True(cfg.IsCloudProjectConfigured);
        Assert.True(cfg.IsBackendConfigured);
        Assert.True(cfg.HasVerdictVerificationKey);
        Assert.True(cfg.IsReadyForLiveVerification);
        Assert.Equal(TimeSpan.FromMinutes(2), cfg.MaxTokenAge);
        Assert.Equal(TimeSpan.FromHours(24), cfg.SilentRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(7), cfg.OfflineGraceWindow);

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(cfg.VerdictSigningPublicKeySpkiBase64!), out _);
        Assert.Equal(256, ecdsa.KeySize);

        var unlinked = cfg with { CloudProjectNumber = 0 };
        Assert.False(unlinked.IsCloudProjectConfigured);
        Assert.False(unlinked.IsReadyForLiveVerification);

        Assert.False(cfg.ShouldBypassForPackage("app.nebulareader.mobile"));
        Assert.True(cfg.ShouldBypassForPackage("app.nebulareader.pruebas"));
        Assert.True(cfg.ShouldBypassForPackage(null));

        var httpOnly = cfg with { VerificationEndpointUrl = "http://insecure.example/verify" };
        Assert.True(httpOnly.IsCloudProjectConfigured);
        Assert.False(httpOnly.IsBackendConfigured);
        Assert.False(httpOnly.IsReadyForLiveVerification);

        var noKey = cfg with { VerdictSigningPublicKeySpkiBase64 = null };
        Assert.False(noKey.HasVerdictVerificationKey);
        Assert.False(noKey.IsReadyForLiveVerification);
    }

    [Fact]
    public void Phase1Deliverables_PolicyDocAndGitignoreSecrets_Exist()
    {
        var root = FindRepositoryRoot();
        var policyPath = Path.Combine(root, "docs", "PLAY_INTEGRITY_POLITICA.md");
        var gitignorePath = Path.Combine(root, ".gitignore");

        Assert.True(File.Exists(policyPath), "Falta docs/PLAY_INTEGRITY_POLITICA.md");
        var policy = File.ReadAllText(policyPath);
        Assert.Contains("appLicensingVerdict", policy);
        Assert.Contains("appRecognitionVerdict", policy);
        Assert.Contains("MEETS_DEVICE_INTEGRITY", policy);
        Assert.Contains("MEETS_VIRTUAL_INTEGRITY", policy);
        Assert.Contains("recentDeviceActivity", policy);
        Assert.Contains("playProtectVerdict", policy);
        Assert.Contains("appAccessRiskVerdict", policy);
        Assert.Contains("UNEVALUATED", policy);

        var gitignore = File.ReadAllText(gitignorePath);
        Assert.Contains("*service-account*.json", gitignore);
        Assert.Contains("*.keystore", gitignore);
    }

    [Fact]
    public void RequestHash_Generates64CharLowerHex_AndRespectsSafeProvidedHash()
    {
        var computed = PlayIntegrityRequestHash.ComputeSha256Hex(
            PlayIntegrityProtectedScope.OnlineMetadata,
            "book-123",
            "fixed-nonce-01");
        Assert.Equal(64, computed.Length);
        Assert.Matches("^[0-9a-f]{64}$", computed);

        var deterministicAgain = PlayIntegrityRequestHash.ComputeSha256Hex(
            PlayIntegrityProtectedScope.OnlineMetadata,
            "book-123",
            "fixed-nonce-01");
        Assert.Equal(computed, deterministicAgain);

        var reqWithValidHash = new PlayIntegrityRequest(
            PlayIntegrityProtectedScope.OnlineMetadata,
            "book-123",
            RequestHash: computed);
        Assert.Equal(computed, PlayIntegrityRequestHash.NormalizeOrCompute(reqWithValidHash));

        var reqWithUnsafeHash = new PlayIntegrityRequest(
            PlayIntegrityProtectedScope.OnlineMetadata,
            "book-123",
            RequestHash: "bad hash with spaces!");
        var fallback = PlayIntegrityRequestHash.NormalizeOrCompute(reqWithUnsafeHash);
        Assert.Equal(64, fallback.Length);
        Assert.Matches("^[0-9a-f]{64}$", fallback);
    }

    [Fact]
    public void RetryPolicy_ClassifiesStandardIntegrityErrors_AndBoundsBackoff()
    {
        var network = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodeNetworkError);
        Assert.Equal(PlayIntegritySdkErrorKind.NetworkError, network.Kind);
        Assert.Equal(PlayIntegrityStatus.TransientFailure, network.Status);
        Assert.True(network.IsRetryable);
        Assert.False(network.RequiresProviderRewarm);

        var rateLimit = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodeTooManyRequests);
        Assert.Equal(PlayIntegritySdkErrorKind.TooManyRequests, rateLimit.Kind);
        Assert.True(rateLimit.IsRetryable);

        var expiredProvider = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodeIntegrityTokenProviderInvalid);
        Assert.Equal(PlayIntegritySdkErrorKind.TokenProviderInvalid, expiredProvider.Kind);
        Assert.True(expiredProvider.IsRetryable);
        Assert.True(expiredProvider.RequiresProviderRewarm);

        var outdatedStore = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodePlayStoreVersionOutdated);
        Assert.Equal(PlayIntegritySdkErrorKind.PlayStoreVersionOutdated, outdatedStore.Kind);
        Assert.Equal(PlayIntegrityStatus.Unavailable, outdatedStore.Status);
        Assert.False(outdatedStore.IsRetryable);

        var missingServices = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodePlayServicesNotFound);
        Assert.Equal(PlayIntegritySdkErrorKind.PlayServicesNotFound, missingServices.Kind);
        Assert.Equal(PlayIntegrityStatus.Unavailable, missingServices.Status);
        Assert.False(missingServices.IsRetryable);

        var invalidCloud = PlayIntegrityRetryPolicy.ClassifyStandardErrorCode(PlayIntegrityRetryPolicy.CodeCloudProjectNumberIsInvalid);
        Assert.Equal(PlayIntegritySdkErrorKind.CloudProjectNumberInvalid, invalidCloud.Kind);
        Assert.Equal(PlayIntegrityStatus.ConfigurationError, invalidCloud.Status);
        Assert.False(invalidCloud.IsRetryable);

        Assert.True(PlayIntegrityRetryPolicy.GetBackoffDelay(0) < PlayIntegrityRetryPolicy.GetBackoffDelay(1));
        Assert.True(PlayIntegrityRetryPolicy.GetBackoffDelay(1) < PlayIntegrityRetryPolicy.GetBackoffDelay(2));
        Assert.Equal(PlayIntegrityRetryPolicy.GetBackoffDelay(2), PlayIntegrityRetryPolicy.GetBackoffDelay(10));
    }

    [Fact]
    public void ProguardConfig_PreservesPlayIntegrityBindingsAndJniListeners()
    {
        var root = FindRepositoryRoot();
        var proguardPath = Path.Combine(root, "NebulaReader", "Platforms", "Android", "proguard.cfg");
        Assert.True(File.Exists(proguardPath));
        var content = File.ReadAllText(proguardPath);
        Assert.Contains("com.google.android.play.core.integrity.**", content);
        Assert.Contains("com.google.android.gms.tasks.**", content);
        Assert.Contains("PlayIntegrityService_PlayIntegrityGmsTaskListener", content);
        Assert.Contains("androidx.security.crypto.**", content);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NebulaReader", "NebulaReader.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
