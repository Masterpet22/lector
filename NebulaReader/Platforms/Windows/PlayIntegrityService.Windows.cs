namespace NebulaReader.Services;

/// <summary>
/// Implementación no operativa/informativa de <see cref="IPlayIntegrityService"/> para Windows.
/// Google Play Integrity aplica exclusivamente a Android; Windows siempre permite el uso normal.
/// </summary>
public sealed class PlayIntegrityService : IPlayIntegrityService
{
    public PlayIntegrityService(PlayIntegrityConfig? configuration = null)
    {
        Configuration = configuration ?? PlayIntegrityConfig.Default;
    }

    public PlayIntegrityConfig Configuration { get; }

    public bool IsSupportedOnCurrentPlatform => false;

    public bool IsWarmupCompleted => true;

    public Task WarmUpAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<PlayIntegrityEvaluation> RequestIntegrityAsync(
        PlayIntegrityRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = DateTimeOffset.UtcNow;
        var requestHash = PlayIntegrityRequestHash.NormalizeOrCompute(request);
        var decision = new PlayIntegrityDecision(
            Action: PlayIntegrityAction.Allow,
            RemediationDialog: PlayIntegrityRemediationDialog.None,
            AllowLocalReading: true,
            AllowOnlineFeatures: true,
            Findings: Array.Empty<PlayIntegritySignalFinding>(),
            EvaluatedAtUtc: now,
            OfflineGraceUntilUtc: now + Configuration.OfflineGraceWindow);

        var evaluation = new PlayIntegrityEvaluation(
            Status: PlayIntegrityStatus.NotApplicable,
            Scope: request.Scope,
            ActivePackageName: "windows.desktop",
            RequestHash: requestHash,
            Token: null,
            SdkError: PlayIntegritySdkErrorKind.None,
            RawSdkErrorCode: null,
            IsRetryable: false,
            IsRemediable: false,
            SummaryMessage: "Google Play Integrity no aplica en Windows.",
            Decision: decision,
            EvaluatedAtUtc: now);

        return Task.FromResult(evaluation);
    }

    public Task<PlayIntegrityRemediationOutcome> TryShowRemediationDialogAsync(
        PlayIntegrityRemediationDialog dialog,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(PlayIntegrityRemediationOutcome.NotSupported);
}
