namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>
/// Asks the Ping Tracer page to focus one target (for example after a click on a
/// widget row). The request is kept until the page takes it, so it also works when
/// the main window has to be created first.
/// </summary>
public sealed class PingTracerFocusRequests
{
    private string? _pending;

    /// <summary>Raised with the target id when a focus is requested.</summary>
    public event EventHandler<string>? Requested;

    public void Request(string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            return;
        }

        _pending = targetId;
        Requested?.Invoke(this, targetId);
    }

    /// <summary>Returns the pending target id, if any, and clears it.</summary>
    public string? TakePending()
    {
        string? pending = _pending;
        _pending = null;
        return pending;
    }
}
