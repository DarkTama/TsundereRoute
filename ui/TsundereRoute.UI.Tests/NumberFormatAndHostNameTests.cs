using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Traceroute;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class NumberFormatAndHostNameTests
{
    [Fact]
    public void AppCulture_FromLocalizer_FollowsCurrentLanguage()
    {
        Localizer loc = new(osCultureProvider: () => new System.Globalization.CultureInfo("en-US"));
        Assert.Equal("0.6", 0.6.ToString("0.0", AppCulture.For(loc)));
        loc.SetLanguage("id");
        Assert.Equal("0,6", 0.6.ToString("0.0", AppCulture.For(loc)));
    }

    [Fact]
    public void LocalizerFormat_UsesAppLanguageNotWindowsLocale()
    {
        Localizer loc = new(osCultureProvider: () => new System.Globalization.CultureInfo("id-ID"));
        loc.SetLanguage("en");
        Assert.Equal("1.5", string.Format(AppCulture.For(loc), "{0}", 1.5));
        Assert.Equal("interval 1.5 s", loc.Format("Report.Full.Interval", 1.5));
        loc.SetLanguage("id");
        Assert.Equal("interval 1,5 dtk", loc.Format("Report.Full.Interval", 1.5));
    }

    [Fact]
    public void TracerouteFormatMs_FollowsCulture()
    {
        Assert.Equal("0.6 ms", TracerouteReportFormatter.FormatMs(0.6, AppCulture.For("en")));
        Assert.Equal("0,6 ms", TracerouteReportFormatter.FormatMs(0.6, AppCulture.For("id")));
    }

    [Fact]
    public void HostOnly_StripsIpAndKeepsBareIp()
    {
        PingMonTargetStatus host = new() { Id = "a", Name = "sng.example.com", Ip = "34.2.1.1", Display = "sng.example.com [34.2.1.1]" };
        Assert.Equal("sng.example.com", TargetHostNames.HostOnly(host));
        Assert.Equal("34.2.1.1", TargetHostNames.SecondaryIp(host));

        PingMonTargetStatus noName = new() { Id = "a", Name = "", Ip = "34.2.1.1", Display = "example.com [34.2.1.1]" };
        Assert.Equal("example.com", TargetHostNames.HostOnly(noName));

        PingMonTargetStatus bare = new() { Id = "1.1.1.1", Name = "1.1.1.1", Ip = "1.1.1.1", Display = "1.1.1.1" };
        Assert.Equal("1.1.1.1", TargetHostNames.HostOnly(bare));
        Assert.Null(TargetHostNames.SecondaryIp(bare));

        PingMonTargetStatus gateway = new() { Id = "gateway", Name = "gateway", Ip = "192.168.1.1", Display = "gateway [192.168.1.1]" };
        Assert.Equal("gateway", TargetHostNames.HostOnly(gateway));
        Assert.Equal("192.168.1.1", TargetHostNames.SecondaryIp(gateway));

        PingMonTargetStatus noIp = new() { Id = "x", Name = "x.com", Ip = "", Display = "x.com" };
        Assert.Null(TargetHostNames.SecondaryIp(noIp));
    }

    [Fact]
    public void StatsRowSnapshot_CarriesIpText()
    {
        PingStatsRowModel row = new(new PingStatsRowSnapshot("a", 0, "h", "", "", "", "", "", "", "", "9.9.9.9"));
        Assert.Equal("9.9.9.9", row.IpText);
        row.Apply(new PingStatsRowSnapshot("a", 0, "h", "", "", "", "", "", "", ""));
        Assert.Equal(string.Empty, row.IpText);
    }
}
