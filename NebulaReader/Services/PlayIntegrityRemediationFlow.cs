using NebulaReader.Views;

namespace NebulaReader.Services;

public interface IPlayIntegrityRemediationFlow
{
    /// <summary>
    /// Evalúa un ámbito protegido y, si requiere remediación o aviso, ejecuta el diálogo nativo de
    /// Play Integrity (`GET_LICENSED`, `CLOSE_UNKNOWN_ACCESS_RISK`, `CLOSE_ALL_ACCESS_RISK`) o un
    /// <see cref="NebulaDialog"/> comprensible devolviendo siempre al usuario sin estados colgados.
    /// </summary>
    Task<PlayIntegrityCoordinatorResult> EnsureScopeWithRemediationAsync(
        Page? ownerPage,
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Orquestador de remediación guiada de la Fase 5: integra los diálogos nativos del SDK de Play Integrity
/// con los avisos accesibles de <see cref="NebulaDialog"/>.
/// </summary>
public sealed class PlayIntegrityRemediationFlow : IPlayIntegrityRemediationFlow
{
    private readonly IPlayIntegrityCoordinator _coordinator;
    private readonly IPlayIntegrityService _integrityService;

    public PlayIntegrityRemediationFlow(
        IPlayIntegrityCoordinator coordinator,
        IPlayIntegrityService integrityService)
    {
        _coordinator = coordinator;
        _integrityService = integrityService;
    }

    public async Task<PlayIntegrityCoordinatorResult> EnsureScopeWithRemediationAsync(
        Page? ownerPage,
        PlayIntegrityProtectedScope scope,
        string operationKey,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var result = await _coordinator.EvaluateScopeAsync(scope, operationKey, forceRefresh, cancellationToken)
            .ConfigureAwait(false);

        if (result.IsScopeAllowed && result.Decision.Action == PlayIntegrityAction.Allow)
            return result;

        // Para avisos no bloqueantes (Warn) en operaciones permitidas, no interrumpimos el flujo del usuario.
        if (result.IsScopeAllowed && !forceRefresh)
            return result;

        PlayIntegrityRemediationOutcome? nativeOutcome = null;

        // 1. Intentar diálogo nativo oficial de Play Integrity cuando la política indica remediación nativa.
        if (result.Decision.RemediationDialog != PlayIntegrityRemediationDialog.None)
        {
            nativeOutcome = await _integrityService.TryShowRemediationDialogAsync(
                result.Decision.RemediationDialog,
                cancellationToken).ConfigureAwait(false);

            if (nativeOutcome == PlayIntegrityRemediationOutcome.Successful)
            {
                // Revalidar inmediatamente tras completar el diálogo nativo oficial.
                result = await _coordinator.EvaluateScopeAsync(
                    scope,
                    $"{operationKey}-post-remediation",
                    forceRefresh: true,
                    cancellationToken).ConfigureAwait(false);

                if (result.IsScopeAllowed)
                    return result;
            }
        }

        // 2. Mostrar aviso comprensible con NebulaDialog (tema oscuro, contraste, foco y cierre limpio).
        var notice = PlayIntegrityUiPresentation.BuildNotice(result, scope, nativeOutcome);
        var chosenAction = await ShowNoticeDialogAsync(ownerPage, notice).ConfigureAwait(false);

        switch (chosenAction)
        {
            case PlayIntegrityUiActionKind.Retry:
            {
                var retried = await _coordinator.EvaluateScopeAsync(
                    scope,
                    $"{operationKey}-retry",
                    forceRefresh: true,
                    cancellationToken).ConfigureAwait(false);

                if (retried.Decision.RemediationDialog != PlayIntegrityRemediationDialog.None && !retried.IsScopeAllowed)
                {
                    var retryOutcome = await _integrityService.TryShowRemediationDialogAsync(
                        retried.Decision.RemediationDialog,
                        cancellationToken).ConfigureAwait(false);
                    if (retryOutcome == PlayIntegrityRemediationOutcome.Successful)
                    {
                        retried = await _coordinator.EvaluateScopeAsync(
                            scope,
                            $"{operationKey}-retry-post-remediation",
                            forceRefresh: true,
                            cancellationToken).ConfigureAwait(false);
                    }
                }

                return retried;
            }

            case PlayIntegrityUiActionKind.OpenGooglePlay:
                await TryOpenGooglePlayAsync().ConfigureAwait(false);
                return result;

            default:
                // ContinueLocalReading, Close o botón Atrás: volver limpiamente sin estados colgados.
                return result;
        }
    }

    private static Task<PlayIntegrityUiActionKind> ShowNoticeDialogAsync(
        Page? ownerPage,
        PlayIntegrityUiNotice notice)
    {
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var options = notice.Actions
                .Select(a => new NebulaDialogOption(
                    Label: a.Label,
                    Value: a.Kind.ToString(),
                    Subtitle: a.Subtitle,
                    Icon: a.Icon))
                .ToArray();

            var chosen = await NebulaDialog.ShowActionSheetAsync(
                ownerPage,
                notice.Title,
                cancelText: "Cerrar",
                options: options,
                eyebrow: notice.Eyebrow,
                subtitle: notice.Message,
                icon: "nebula_lock.png");

            return Enum.TryParse<PlayIntegrityUiActionKind>(chosen, out var kind)
                ? kind
                : PlayIntegrityUiActionKind.Close;
        });
    }

    private static async Task TryOpenGooglePlayAsync()
    {
        try
        {
            if (Uri.TryCreate(PlayIntegrityUiPresentation.GooglePlayStoreUrl, UriKind.Absolute, out var uri))
                await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(uri));
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("PlayIntegrity: no se pudo abrir Google Play Store", ex);
        }
    }
}
