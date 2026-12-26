using TsundereRoute.UI.Core.PingTracer;
using System.Text.Json.Serialization;
using TsundereRoute.UI.Core.Notifications;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Core.Models;

public sealed record WindowBoundsState
{
    [JsonPropertyName("x")]
    public int X { get; init; }

    [JsonPropertyName("y")]
    public int Y { get; init; }

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("is_maximized")]
    public bool IsMaximized { get; init; }

    [JsonPropertyName("widget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetWindowState? Widget { get; init; }

    [JsonPropertyName("update")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpdateState? Update { get; init; }

    [JsonPropertyName("traceroute")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TracerouteState? Traceroute { get; init; }

    [JsonPropertyName("ping_tracer")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PingTracerUiState? PingTracer { get; init; }

    [JsonPropertyName("notifications")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NotificationPreferences? Notifications { get; init; }

    /// <summary>The page the main window showed when it was last closed (a page key).</summary>
    [JsonPropertyName("last_page")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastPage { get; init; }
}

public sealed record PingTracerUiState
{
    [JsonPropertyName("show_wifi_signal")]
    public bool ShowWifiSignal { get; init; } = true;

    /// <summary>"all" (default) or "summary".</summary>
    [JsonPropertyName("chart_view")]
    public string ChartView { get; init; } = PingChartViewSettings.AllLinesValue;

    /// <summary>"full" (default) or "screen".</summary>
    [JsonPropertyName("report_content")]
    public string ReportContent { get; init; } = PingChartViewSettings.FullValue;
}
