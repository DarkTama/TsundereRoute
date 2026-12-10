namespace TsundereRoute.UI.Services;

/// <summary>
/// Stub coordinator for the floating widget window (implemented in a later task).
/// Tracks whether the widget is open so WindowManager keeps the app alive when MainWindow closes.
/// </summary>
public sealed class WidgetHost
{
    private bool _isOpen;

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (_isOpen == value)
            {
                return;
            }

            _isOpen = value;
            OpenStateChanged?.Invoke(this, _isOpen);
        }
    }

    public event EventHandler<bool>? OpenStateChanged;

    public void Toggle()
    {
        if (IsOpen)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void Show()
    {
        IsOpen = true;
    }

    public void Hide()
    {
        IsOpen = false;
    }
}
