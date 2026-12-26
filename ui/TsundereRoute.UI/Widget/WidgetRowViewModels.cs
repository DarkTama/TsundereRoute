using System.ComponentModel;
using Microsoft.UI.Xaml.Media;

namespace TsundereRoute.UI.Widget;

public sealed class WidgetPinnedRowViewModel : INotifyPropertyChanged
{
    private string _displayName;
    private string _tooltipText;
    private string _latencyText;
    private Brush _dotBrush;
    private Brush _latencyBrush;

    public WidgetPinnedRowViewModel(
        string targetId,
        string displayName,
        string latencyText,
        Brush dotBrush,
        Brush latencyBrush,
        string tooltipText)
    {
        TargetId = targetId;
        _displayName = displayName;
        _tooltipText = tooltipText;
        _latencyText = latencyText;
        _dotBrush = dotBrush;
        _latencyBrush = latencyBrush;
    }

    public string TargetId { get; }

    public string DisplayName => _displayName;

    public string TooltipText => _tooltipText;

    public string LatencyText => _latencyText;

    public Brush DotBrush => _dotBrush;

    public Brush LatencyBrush => _latencyBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(string displayName, string latencyText, Brush dotBrush, Brush latencyBrush, string tooltipText)
    {
        if (!string.Equals(_tooltipText, tooltipText, StringComparison.Ordinal))
        {
            _tooltipText = tooltipText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TooltipText)));
        }

        if (!string.Equals(_displayName, displayName, StringComparison.Ordinal))
        {
            _displayName = displayName;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }

        if (!string.Equals(_latencyText, latencyText, StringComparison.Ordinal))
        {
            _latencyText = latencyText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LatencyText)));
        }

        if (!ReferenceEquals(_dotBrush, dotBrush))
        {
            _dotBrush = dotBrush;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DotBrush)));
        }

        if (!ReferenceEquals(_latencyBrush, latencyBrush))
        {
            _latencyBrush = latencyBrush;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LatencyBrush)));
        }
    }
}

public sealed class WidgetAlertRowViewModel : INotifyPropertyChanged
{
    private string _displayName;
    private string _suffixText;
    private string _accessibleName;
    private string _tooltipText;
    private Brush _alertBrush;

    public WidgetAlertRowViewModel(
        string targetId,
        string displayName,
        string suffixText,
        string accessibleName,
        string tooltipText,
        Brush alertBrush)
    {
        TargetId = targetId;
        _displayName = displayName;
        _suffixText = suffixText;
        _accessibleName = accessibleName;
        _tooltipText = tooltipText;
        _alertBrush = alertBrush;
    }

    public string TargetId { get; }

    public string DisplayName => _displayName;

    public string SuffixText => _suffixText;

    public string AccessibleName => _accessibleName;

    /// <summary>Full "host [ip]" label, shown as the row's tooltip.</summary>
    public string TooltipText => _tooltipText;

    public Brush AlertBrush => _alertBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(string displayName, string suffixText, string accessibleName, string tooltipText, Brush alertBrush)
    {
        if (!string.Equals(_tooltipText, tooltipText, StringComparison.Ordinal))
        {
            _tooltipText = tooltipText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TooltipText)));
        }

        if (!string.Equals(_displayName, displayName, StringComparison.Ordinal))
        {
            _displayName = displayName;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }

        if (!string.Equals(_suffixText, suffixText, StringComparison.Ordinal))
        {
            _suffixText = suffixText;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SuffixText)));
        }

        if (!string.Equals(_accessibleName, accessibleName, StringComparison.Ordinal))
        {
            _accessibleName = accessibleName;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccessibleName)));
        }

        if (!ReferenceEquals(_alertBrush, alertBrush))
        {
            _alertBrush = alertBrush;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AlertBrush)));
        }
    }
}
