using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using Xunit;

namespace TsundereRoute.UI.Tests;

public class ReportPolishTests
{
    private const long Base = 1_000_000_000_000L;

    private static PingSamplePoint[] Series(int count, double ms, params (int From, int To)[] lost)
    {
        PingSamplePoint[] result = new PingSamplePoint[count];
        for (int i = 0; i < count; i++)
        {
            bool isLost = lost.Any(l => i >= l.From && i <= l.To);
            result[i] = new PingSamplePoint(Base + i * 1000L, isLost ? -1 : ms, isLost ? PingSampleStatus.Timeout : PingSampleStatus.Ok);
        }

        return result;
    }

    private static Localizer Loc(string lang)
    {
        Localizer loc = new(osCultureProvider: () => new CultureInfo("en-US"));
        loc.SetLanguage(lang);
        return loc;
    }

    private static ReportVerdictResult Verdict(PingTargetSamples[] targets, string lang = "en") =>
        ReportVerdict.Build(targets, 1000, Base + 300_000, Loc(lang), CultureInfo.InvariantCulture);

    private static PingTargetSamples Gateway() => new("gateway", Series(300, 1), true);

    [Fact]
    public void Verdict_TwoBriefDropsOnSeveralHostsIsMostlyStable()
    {
        ReportVerdictResult v = Verdict(
        [
            Gateway(),
            new("a", Series(300, 15, (60, 60), (200, 200))),
            new("b", Series(300, 15, (60, 60), (200, 200))),
            new("c", Series(300, 15, (200, 200)))
        ]);

        Assert.Equal(ReportVerdictKind.MostlyStable, v.Kind);
        Assert.False(v.IsProblem);
        Assert.Equal("Mostly stable: 2 brief drops (1 s each) on several hosts at once.", v.Conclusion);
        Assert.DoesNotContain("ISP", v.Conclusion);
    }

    [Fact]
    public void Verdict_BriefDropWordingInIndonesianAndSingleDrop()
    {
        PingTargetSamples[] one = [Gateway(), new("a", Series(300, 15, (60, 60))), new("b", Series(300, 15, (60, 60)))];
        Assert.Equal("Mostly stable: 1 brief drop (1 s) on several hosts at once.", Verdict(one).Conclusion);
        Assert.StartsWith("Cukup stabil: 1 putus singkat", Verdict(one, "id").Conclusion);
    }

    [Fact]
    public void Verdict_UpstreamWhenAMultiHostEventLastsThreeSecondsOrMore()
    {
        ReportVerdictResult v = Verdict([Gateway(), new("a", Series(300, 15, (60, 62))), new("b", Series(300, 15, (60, 62)))]);
        Assert.Equal(ReportVerdictKind.UpstreamIsp, v.Kind);
    }

    [Fact]
    public void Verdict_UpstreamWhenThreeBriefMajorEventsRepeat()
    {
        ReportVerdictResult v = Verdict(
        [
            Gateway(),
            new("a", Series(300, 15, (40, 40), (120, 120), (220, 220))),
            new("b", Series(300, 15, (40, 40), (120, 120), (220, 220)))
        ]);
        Assert.Equal(ReportVerdictKind.UpstreamIsp, v.Kind);
    }

    [Fact]
    public void Verdict_BriefDropsWithoutGatewayAreAlsoCalm()
    {
        ReportVerdictResult v = Verdict([new("a", Series(300, 15, (60, 60))), new("b", Series(300, 15, (60, 60)))]);
        Assert.Equal(ReportVerdictKind.MostlyStable, v.Kind);
    }

    [Fact]
    public void Verdict_ABriefBlipOnlyOnTheGatewayStillCountsAsGatewayWhenLossIsHigh()
    {
        // 1 s of 300 is 0.33% loss: below the 1% gateway threshold, so a lone blip is not "local network".
        ReportVerdictResult v = Verdict([new("gateway", Series(300, 1, (60, 60)), true), new("a", Series(300, 15)), new("b", Series(300, 15))]);
        Assert.NotEqual(ReportVerdictKind.LocalNetwork, v.Kind);
    }

    [Fact]
    public void Verdict_NewKeysExistInBothLanguages()
    {
        foreach (string key in StringCatalog.English.Keys.Where(k => k.StartsWith("Report.Verdict.Conclusion.Stable", StringComparison.Ordinal)))
        {
            Assert.True(StringCatalog.Indonesian.ContainsKey(key), key);
        }

        Assert.Contains("2+ hosts at once, or 3 s or longer, or the gateway", StringCatalog.English["Report.Verdict.Events.Major"]);
        Assert.Contains("2+ host sekaligus, atau 3 detik atau lebih, atau gateway", StringCatalog.Indonesian["Report.Verdict.Events.Major"]);
    }

    [Fact]
    public void AppCulture_FollowsTheAppLanguage()
    {
        Assert.Equal("1.4", 1.4.ToString("0.0", AppCulture.For("en")));
        Assert.Equal("1,4", 1.4.ToString("0.0", AppCulture.For("id")));
        Assert.Equal("1.4", 1.4.ToString("0.0", AppCulture.For((string?)null)));
    }

    [Fact]
    public void FullReport_UsesTheGivenCultureForEveryNumber()
    {
        PingTargetSamples[] targets = [new("google.com", Series(300, 1.4, (10, 10))), new("1.1.1.1", Series(300, 1.4))];
        LatencyReportInput input = new(targets, Base, Base + 300_000, 1000, 100, "Ethernet", "1.0.0", DateTimeOffset.UnixEpoch);

        FullReport en = FullReportBuilder.Build(input, Loc("en"), AppCulture.For("en"), TimeZoneInfo.Utc);
        FullReport id = FullReportBuilder.Build(input, Loc("id"), AppCulture.For("id"), TimeZoneInfo.Utc);

        Assert.Equal("1.4 ms", en.Hosts[0].AverageText);
        Assert.Equal("loss 0.3%", en.Hosts[0].LossText);
        Assert.Equal("1,4 ms", id.Hosts[0].AverageText);
        Assert.Equal("loss 0,3%", id.Hosts[0].LossText);
        Assert.Equal("google.com", en.Hosts[0].Name);
        Assert.Equal("1.1.1.1", en.Hosts[1].Name);
    }

    [Theory]
    [InlineData(0.0, ReportLossSeverity.None)]
    [InlineData(0.01, ReportLossSeverity.Warning)]
    [InlineData(1.99, ReportLossSeverity.Warning)]
    [InlineData(2.0, ReportLossSeverity.Critical)]
    [InlineData(100.0, ReportLossSeverity.Critical)]
    public void LossSeverity_FollowsTheThresholds(double pct, ReportLossSeverity expected) =>
        Assert.Equal(expected, ReportLoss.Classify(pct));

    [Fact]
    public void ActualStart_IsTheFirstSampleWhenTheWindowIsLonger()
    {
        PingSamplePoint[] a = Series(60, 10);
        PingSamplePoint[] b = a.Skip(5).ToArray();
        long windowStart = Base - 240_000;

        Assert.Equal(Base, PingTimeAxis.ActualStart([a, b], windowStart, Base + 60_000));
        Assert.Equal(windowStart, PingTimeAxis.ActualStart([], windowStart, Base + 60_000));
        Assert.Equal(Base + 10_000, PingTimeAxis.ActualStart([a], Base + 10_000, Base + 60_000));
    }

    [Fact]
    public void WidgetMenuLabelsAreRenamed()
    {
        Assert.Equal("Show in widget", StringCatalog.English["Widget.Menu.Targets"]);
        Assert.Equal("Don't alert for", StringCatalog.English["Widget.Menu.IgnoreInWidget"]);
        Assert.Equal("Tampilkan di widget", StringCatalog.Indonesian["Widget.Menu.Targets"]);
        Assert.Equal("Jangan kasih peringatan untuk", StringCatalog.Indonesian["Widget.Menu.IgnoreInWidget"]);
    }
}
