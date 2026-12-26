namespace TsundereRoute.UI.Core.Rendering;

/// <summary>
/// Whether the main window is on screen (shown and not minimized). Pages keep
/// buffering data but skip re-rendering while this is false.
/// </summary>
public sealed class UiActivity
{
    private bool _visible = true;
    private bool _minimized;

    public bool IsActive => _visible && !_minimized;

    /// <summary>Raised with the new IsActive value, only when it actually changed.</summary>
    public event EventHandler<bool>? Changed;

    public void SetState(bool visible, bool minimized)
    {
        bool before = IsActive;
        _visible = visible;
        _minimized = minimized;
        bool after = IsActive;
        if (before != after)
        {
            Changed?.Invoke(this, after);
        }
    }
}

/// <summary>
/// Runs a render action now when the UI is active, otherwise remembers that one is
/// owed and runs it once on <see cref="Resume"/>.
/// </summary>
public sealed class DeferredRender
{
    private readonly Func<bool> _isActive;
    private readonly Action _render;
    private bool _pending;

    public DeferredRender(Func<bool> isActive, Action render)
    {
        _isActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
        _render = render ?? throw new ArgumentNullException(nameof(render));
    }

    public bool IsPending => _pending;

    public void Request()
    {
        if (_isActive())
        {
            _pending = false;
            _render();
        }
        else
        {
            _pending = true;
        }
    }

    /// <summary>Call when the UI became active again; renders once if something was skipped.</summary>
    public void Resume()
    {
        if (_pending && _isActive())
        {
            _pending = false;
            _render();
        }
    }
}
