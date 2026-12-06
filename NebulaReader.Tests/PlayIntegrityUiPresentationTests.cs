using NebulaReader.Services;
using Xunit;

namespace NebulaReader.Tests;

public sealed class PlayIntegrityUiPresentationTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 6, 14, 0, 0, TimeSpan.Zero);

    private static PlayIntegrityCoordinatorResult MakeResult(
        PlayIntegrityAction action,
        string code,
        string message,
        PlayIntegritySignalKind signal,
        PlayIntegrityRemediationDialog remediation = PlayIntegrityRemediationDialog.None,
        bool allowOnline = false)
    {
        var finding = new PlayIntegritySignalFinding(signal, action, code, message, remediation);
        var decision = new PlayIntegrityDecision(
            Action: action,
            RemediationDialog: remediation,
            AllowLocalReading: true,
            AllowOnlineFeatures: allowOnline,
            Findings: [finding],
            EvaluatedAtUtc: BaseNow,
            OfflineGraceUntilUtc: allowOnline ? BaseNow.AddDays(7) : BaseNow);

        return new PlayIntegrityCoordinatorResult(
            Decision: decision,
            Status: PlayIntegrityStatus.Verified,
            IsScopeAllowed: allowOnline,
            FromOfflineCache: false,
            CacheWasTampered: false,
            StatusCode: code);
    }

    [Fact]
    public void BuildNotice_ProvidesClearActionsForNativeCancelledAndNonNativeSignals()
    {
        var unlicensed = MakeResult(
            PlayIntegrityAction.Remediate,
            "LICENSING_UNLICENSED",
            "Sin licencia",
            PlayIntegritySignalKind.PlayLicensing,
            PlayIntegrityRemediationDialog.GetLicensed);
        var licNotice = PlayIntegrityUiPresentation.BuildNotice(
            unlicensed,
            PlayIntegrityProtectedScope.OnlineMetadata,
            PlayIntegrityRemediationOutcome.Cancelled);

        Assert.Equal("Licencia de Google Play requerida", licNotice.Title);
        Assert.Contains("Cancelaste el asistente de Google Play", licNotice.Message);
        Assert.Contains(licNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.Retry);
        Assert.Contains(licNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.OpenGooglePlay);
        Assert.Contains(licNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);

        var malware = MakeResult(
            PlayIntegrityAction.Restrict,
            "PLAY_PROTECT_HIGH_RISK",
            "Malware",
            PlayIntegritySignalKind.PlayProtectState);
        var malwareNotice = PlayIntegrityUiPresentation.BuildNotice(
            malware,
            PlayIntegrityProtectedScope.OnlineMetadata);
        Assert.Contains("Play Protect", malwareNotice.Title);
        Assert.Contains(malwareNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.OpenGooglePlay);
        Assert.Contains(malwareNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);

        var accessRisk = MakeResult(
            PlayIntegrityAction.Remediate,
            "APP_ACCESS_RISK_UNKNOWN_ACTIVE",
            "App captura",
            PlayIntegritySignalKind.AppAccessRisk,
            PlayIntegrityRemediationDialog.CloseUnknownAccessRisk);
        var accessNotice = PlayIntegrityUiPresentation.BuildNotice(
            accessRisk,
            PlayIntegrityProtectedScope.SensitiveSettings,
            PlayIntegrityRemediationOutcome.Failed);
        Assert.Contains("no estuvo disponible", accessNotice.Message);
        Assert.Contains(accessNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.Retry);
        Assert.Contains(accessNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);

        var offline = MakeResult(
            PlayIntegrityAction.Warn,
            PlayIntegrityPolicyEngine.CodeOfflineGraceExpired,
            "Offline vencido",
            PlayIntegritySignalKind.AppIntegrity);
        var offlineNotice = PlayIntegrityUiPresentation.BuildNotice(
            offline,
            PlayIntegrityProtectedScope.OnlineMetadata);
        Assert.Equal("Verificación pendiente sin conexión", offlineNotice.Title);
        Assert.Contains(offlineNotice.Actions, a => a.Kind == PlayIntegrityUiActionKind.ContinueLocalReading);
    }

    [Fact]
    public void BuildSettingsSummary_CoversAllStatesWithoutExposingTokensOrInternalUrls()
    {
        var testSummary = PlayIntegrityUiPresentation.BuildSettingsSummary(null, null, isTestChannel: true, BaseNow);
        Assert.Equal("Pruebas", testSummary.BadgeText);
        Assert.False(testSummary.HasIssue);

        var pending = PlayIntegrityUiPresentation.BuildSettingsSummary(null, null, isTestChannel: false, BaseNow);
        Assert.Equal("Pendiente", pending.BadgeText);

        var allowDecision = new PlayIntegrityDecision(
            PlayIntegrityAction.Allow,
            PlayIntegrityRemediationDialog.None,
            AllowLocalReading: true,
            AllowOnlineFeatures: true,
            Findings: Array.Empty<PlayIntegritySignalFinding>(),
            EvaluatedAtUtc: BaseNow,
            OfflineGraceUntilUtc: BaseNow.AddDays(7),
            FromOfflineCache: true);
        var validCache = new PlayIntegrityOfflineEvaluation(
            allowDecision,
            CacheWasValid: true,
            CacheTampered: false,
            NeedsBackgroundRefresh: false,
            IsWithinOfflineGrace: true,
            StatusCode: PlayIntegrityPolicyEngine.CodeOfflineGraceActive);

        var verified = PlayIntegrityUiPresentation.BuildSettingsSummary(validCache, null, isTestChannel: false, BaseNow);
        Assert.Equal("Verificado", verified.BadgeText);
        Assert.False(verified.HasIssue);
        Assert.DoesNotContain("workers.dev", verified.StatusDetail);
        Assert.DoesNotContain("eyJ", verified.StatusDetail);

        var expiredCache = validCache with { IsWithinOfflineGrace = false };
        var expired = PlayIntegrityUiPresentation.BuildSettingsSummary(expiredCache, null, isTestChannel: false, BaseNow.AddDays(8));
        Assert.Equal("Vencida", expired.BadgeText);
        Assert.True(expired.HasIssue);

        var restrictedResult = MakeResult(
            PlayIntegrityAction.Restrict,
            "APP_UNRECOGNIZED_VERSION",
            "Instala desde Google Play.",
            PlayIntegritySignalKind.AppIntegrity);
        var restricted = PlayIntegrityUiPresentation.BuildSettingsSummary(null, restrictedResult, isTestChannel: false, BaseNow);
        Assert.Equal("Restringido", restricted.BadgeText);
        Assert.True(restricted.HasIssue);
    }
}
