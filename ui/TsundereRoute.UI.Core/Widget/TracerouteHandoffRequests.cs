namespace TsundereRoute.UI.Core.Widget;

/// <summary>
/// Hands a host from the widget to the Traceroute page. The host waits until the page takes it,
/// so it also works when the main window has to be created first.
/// </summary>
public sealed class TracerouteHandoffRequests
{
    private string? _pending;

    /// <summary>Raised with the host when the page is already open.</summary>
    public event EventHandler<string>? Requested;

    public void Request(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        _pending = host.Trim();
        Requested?.Invoke(this, _pending);
    }

    /// <summary>Returns the pending host, if any, and clears it.</summary>
    public string? TakePending()
    {
        string? pending = _pending;
        _pending = null;
        return pending;
    }
}
