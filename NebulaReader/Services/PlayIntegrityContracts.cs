namespace NebulaReader.Services;

public enum PlayIntegrityAction
{
    Allow,
    Warn,
    Remediate,
    Restrict
}

public enum PlayIntegrityRemediationDialog
{
    None,
    GetLicensed,
    CloseUnknownAccessRisk,
    CloseAllAccessRisk
}

public enum PlayIntegrityProtectedScope
{
    LocalReading,
    OnlineMetadata,
    BackupTransfer,
    SensitiveSettings
}

public enum PlayLicensingVerdict
{
    Unevaluated,
    Licensed,
    Unlicensed
}

public enum PlayAppRecognitionVerdict
{
    Unevaluated,
    PlayRecognized,
    UnrecognizedVersion
}

[Flags]
public enum PlayDeviceRecognitionFlags
{
    None = 0,
    MeetsBasicIntegrity = 1 << 0,
    MeetsDeviceIntegrity = 1 << 1,
    MeetsStrongIntegrity = 1 << 2,
    MeetsVirtualIntegrity = 1 << 3
}

public enum PlayDeviceActivityLevel
{
    Unevaluated,
    Level1,
    Level2,
    Level3,
    Level4
}

public enum PlayProtectVerdict
{
    Unevaluated,
    NoIssues,
    NoData,
    PossibleRisk,
    MediumRisk,
    HighRisk
}

[Flags]
public enum PlayAppAccessRiskFlags
{
    None = 0,
    KnownInstalled = 1 << 0,
    KnownCapturing = 1 << 1,
    KnownControlling = 1 << 2,
    KnownOverlays = 1 << 3,
    UnknownInstalled = 1 << 4,
    UnknownCapturing = 1 << 5,
    UnknownControlling = 1 << 6,
    UnknownOverlays = 1 << 7
}

public enum PlayIntegritySignalKind
{
    PlayLicensing,
    AppIntegrity,
    DeviceIntegrity,
    VirtualIntegrity,
    RecentDeviceActivity,
    PlayProtectState,
    AppAccessRisk
}

/// <summary>Snapshot normalizado de las 7 señales devueltas por Google Play Integrity.</summary>
public sealed record PlayIntegrityVerdictSnapshot(
    string PackageName,
    long VersionCode,
    string? RequestHash,
    DateTimeOffset TimestampUtc,
    PlayLicensingVerdict Licensing,
    PlayAppRecognitionVerdict AppRecognition,
    bool MatchesOfficialCertificate,
    PlayDeviceRecognitionFlags DeviceRecognition,
    PlayDeviceActivityLevel RecentDeviceActivity,
    PlayProtectVerdict PlayProtect,
    PlayAppAccessRiskFlags AppAccessRisk);

public sealed record PlayIntegritySignalFinding(
    PlayIntegritySignalKind Signal,
    PlayIntegrityAction Action,
    string Code,
    string UserMessage,
    PlayIntegrityRemediationDialog Remediation = PlayIntegrityRemediationDialog.None);

public sealed record PlayIntegrityDecision(
    PlayIntegrityAction Action,
    PlayIntegrityRemediationDialog RemediationDialog,
    bool AllowLocalReading,
    bool AllowOnlineFeatures,
    IReadOnlyList<PlayIntegritySignalFinding> Findings,
    DateTimeOffset EvaluatedAtUtc,
    DateTimeOffset OfflineGraceUntilUtc,
    bool FromOfflineCache = false);

/// <summary>Parámetros de configuración de Play Integrity (sin credenciales ni secretos).</summary>
public sealed record PlayIntegrityConfig(
    long CloudProjectNumber,
    string ExpectedPackageName,
    string? VerificationEndpointUrl,
    string? VerdictSigningPublicKeySpkiBase64,
    TimeSpan MaxTokenAge,
    TimeSpan SilentRefreshInterval,
    TimeSpan OfflineGraceWindow)
{
    public const string OfficialAndroidPackageName = "app.nebulareader.mobile";
    public const string LocalTestAndroidPackageName = "app.nebulareader.pruebas";
    public const long OfficialCloudProjectNumber = 551098882515L;
    public const string OfficialVerificationEndpointUrl = "https://nebula-play-integrity.zerickdevs.workers.dev/v1/integrity/verify";
    public const string OfficialVerdictSigningPublicKeySpkiBase64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE618xgOHhaNwiMywt5uM7ve/RYPERiJClQDlmc3Fc0xW9D+XpMTSyxI37ihzOvrxWW/mX1daApM/RscOBOLQfyw==";

    public static PlayIntegrityConfig Default { get; } = new(
        CloudProjectNumber: OfficialCloudProjectNumber,
        ExpectedPackageName: OfficialAndroidPackageName,
        VerificationEndpointUrl: OfficialVerificationEndpointUrl,
        VerdictSigningPublicKeySpkiBase64: OfficialVerdictSigningPublicKeySpkiBase64,
        MaxTokenAge: TimeSpan.FromMinutes(2),
        SilentRefreshInterval: TimeSpan.FromHours(24),
        OfflineGraceWindow: TimeSpan.FromDays(7));

    public bool IsCloudProjectConfigured => CloudProjectNumber > 0;

    public bool IsBackendConfigured =>
        !string.IsNullOrWhiteSpace(VerificationEndpointUrl) &&
        Uri.TryCreate(VerificationEndpointUrl, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public bool HasVerdictVerificationKey =>
        !string.IsNullOrWhiteSpace(VerdictSigningPublicKeySpkiBase64);

    public bool IsReadyForLiveVerification =>
        IsCloudProjectConfigured && IsBackendConfigured && HasVerdictVerificationKey;

    public bool ShouldBypassForPackage(string? activePackageName) =>
        !string.Equals(activePackageName, ExpectedPackageName, StringComparison.Ordinal);
}
