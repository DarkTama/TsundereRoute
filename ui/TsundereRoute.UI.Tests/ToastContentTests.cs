using System.Xml.Linq;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class ToastContentTests
{
    private static XElement[] Buttons(string xml) =>
        XElement.Parse(xml).Element("actions")?.Elements("action").ToArray() ?? [];

    [Fact]
    public void ActionableNotification_HasAcceptAndDismissButtons()
    {
        string xml = ToastXmlBuilder.ForNotification(new BackendNotification
        {
            Title = "Failover", Body = "Use Wi-Fi?", Quote = "Hmph.",
            Action = "roam-wifi", ActionLabel = "Roam", DismissLabel = "Not now", Ssid = "My Net&Co"
        });

        XElement root = XElement.Parse(xml);
        Assert.Equal("foreground", (string?)root.Attribute("activationType"));
        Assert.Equal(["Failover", "Use Wi-Fi?", "Hmph."], root.Descendants("text").Select(t => t.Value).ToArray());

        XElement[] buttons = Buttons(xml);
        Assert.Equal(["Roam", "Not now"], buttons.Select(b => b.Attribute("content")!.Value).ToArray());
        Assert.All(buttons, b => Assert.Equal("foreground", (string?)b.Attribute("activationType")));

        ToastActivation accept = ToastActions.Route((string?)buttons[0].Attribute("arguments"));
        Assert.Equal(new ToastActivation(ToastActivationKind.BackendAction, "roam_wifi", "My Net&Co"), accept);
        ToastActivation dismiss = ToastActions.Route((string?)buttons[1].Attribute("arguments"));
        Assert.Equal(new ToastActivation(ToastActivationKind.BackendAction, "ignore"), dismiss);
    }

    [Fact]
    public void InformationalNotification_HasNoButtonsAndOpensOnClick()
    {
        string xml = ToastXmlBuilder.ForNotification(new BackendNotification { Title = "Back", Body = "Primary is up" });

        Assert.Empty(Buttons(xml));
        Assert.Equal(2, XElement.Parse(xml).Descendants("text").Count());
        Assert.Equal(ToastActivationKind.OpenMain, ToastActions.Route((string?)XElement.Parse(xml).Attribute("launch")).Kind);
    }

    [Fact]
    public void Text_IsEscapedSoItCannotBreakTheXml()
    {
        string xml = ToastXmlBuilder.ForNotification(new BackendNotification { Title = "<b>&\"", Body = "x" });

        Assert.Equal("<b>&\"", XElement.Parse(xml).Descendants("text").First().Value);
    }

    [Fact]
    public void UpdateToast_BodyOpensAboutAndButtonInstalls()
    {
        string xml = ToastXmlBuilder.ForUpdate("2.0 is out", "Update!", "Update now");

        Assert.Equal(ToastActivationKind.OpenAbout, ToastActions.Route((string?)XElement.Parse(xml).Attribute("launch")).Kind);
        XElement button = Assert.Single(Buttons(xml));
        Assert.Equal("Update now", (string?)button.Attribute("content"));
        Assert.Equal(ToastActivationKind.UpdateNow, ToastActions.Route((string?)button.Attribute("arguments")).Kind);
    }

    [Theory]
    [InlineData("action=switch-to-secondary", "switch_secondary")]
    [InlineData("action=switch-to-primary", "switch_primary")]
    [InlineData("action=dismiss", "ignore")]
    public void Route_MapsBackendButtons(string arguments, string command) =>
        Assert.Equal(new ToastActivation(ToastActivationKind.BackendAction, command), ToastActions.Route(arguments));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("action=unknown")]
    public void Route_UnknownClicksOpenTheApp(string? arguments) =>
        Assert.Equal(ToastActivationKind.OpenMain, ToastActions.Route(arguments).Kind);
}
