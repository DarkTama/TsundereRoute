using TsundereRoute.UI.Core.Models;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class CommandLineOptionsTests
{
    [Fact]
    public void Parse_DefaultAndShow()
    {
        Assert.Equal(new CommandLineOptions(LaunchAction.ShowMainWindow, null), CommandLineOptions.Parse([]));
        Assert.Equal(new CommandLineOptions(LaunchAction.ShowMainWindow, null), CommandLineOptions.Parse(["--show"]));
    }

    [Fact]
    public void Parse_WidgetFlag()
    {
        Assert.Equal(new CommandLineOptions(LaunchAction.ToggleWidget, null), CommandLineOptions.Parse(["--widget"]));
    }

    [Theory]
    [InlineData("--page", "dashboard", "dashboard")]
    [InlineData("--page", "pingtracer", "pingtracer")]
    [InlineData("--page", "settings", "settings")]
    [InlineData("--page", "about", "about")]
    public void Parse_PageOption(string flag, string value, string expected)
    {
        CommandLineOptions parsed = CommandLineOptions.Parse([flag, value]);
        Assert.Equal(LaunchAction.ShowMainWindow, parsed.Action);
        Assert.Equal(expected, parsed.Page);
    }

    [Fact]
    public void ParseArgumentString_StripsExecutablePathPrefix()
    {
        CommandLineOptions parsed = CommandLineOptions.ParseArgumentString(
            "\"C:\\Program Files\\TsundereRoute\\TsundereRoute.UI.exe\" --page=settings");

        Assert.Equal(LaunchAction.ShowMainWindow, parsed.Action);
        Assert.Equal("settings", parsed.Page);
    }
}
