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
        var policyPath = Path.Combine(root, "PLAY_INTEGRITY_POLITICA.md");
        var gitignorePath = Path.Combine(root, ".gitignore");

        Assert.True(File.Exists(policyPath), "Falta PLAY_INTEGRITY_POLITICA.md");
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

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NebulaReader", "NebulaReader.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
