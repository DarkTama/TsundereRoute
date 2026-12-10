using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Core.Dashboard;

public sealed record ModeChangeResult(bool Succeeded, SummarySnapshot? Snapshot, string? ErrorMessage);

public sealed class ModeController
{
    private readonly IApiClient _apiClient;

    public ModeController(IApiClient apiClient)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
    }

    public string CurrentMode { get; private set; } = LinkMode.Auto;
    public bool IsPending { get; private set; }

    public void SyncFromSummary(string? mode)
    {
        if (!IsPending && !string.IsNullOrWhiteSpace(mode))
        {
            CurrentMode = mode;
        }
    }

    public async Task<ModeChangeResult> SetModeAsync(string targetMode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetMode))
        {
            throw new ArgumentException("Mode cannot be empty.", nameof(targetMode));
        }

        string previousMode = CurrentMode;
        IsPending = true;
        CurrentMode = targetMode;

        try
        {
            SummarySnapshot snapshot = await _apiClient.SetModeAsync(targetMode, ct).ConfigureAwait(false);
            CurrentMode = string.IsNullOrWhiteSpace(snapshot.Mode) ? targetMode : snapshot.Mode;
            return new ModeChangeResult(true, snapshot, null);
        }
        catch (Exception ex)
        {
            CurrentMode = previousMode;
            return new ModeChangeResult(false, null, ex.Message);
        }
        finally
        {
            IsPending = false;
        }
    }
}
