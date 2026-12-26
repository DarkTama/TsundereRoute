namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>How the live chart draws the targets.</summary>
public enum PingChartViewMode
{
    AllLines,
    Summary
}

/// <summary>What the exported PNG shows.</summary>
public enum PingReportContent
{
    Full,
    SameAsScreen
}

public static class PingChartViewSettings
{
    public const string AllLinesValue = "all";
    public const string SummaryValue = "summary";
    public const string FullValue = "full";
    public const string ScreenValue = "screen";

    public static PingChartViewMode ParseView(string? value) =>
        string.Equals(value, SummaryValue, StringComparison.OrdinalIgnoreCase)
            ? PingChartViewMode.Summary
            : PingChartViewMode.AllLines;

    public static string ToValue(PingChartViewMode mode) =>
        mode == PingChartViewMode.Summary ? SummaryValue : AllLinesValue;

    public static PingReportContent ParseContent(string? value) =>
        string.Equals(value, ScreenValue, StringComparison.OrdinalIgnoreCase)
            ? PingReportContent.SameAsScreen
            : PingReportContent.Full;

    public static string ToValue(PingReportContent content) =>
        content == PingReportContent.SameAsScreen ? ScreenValue : FullValue;
}
