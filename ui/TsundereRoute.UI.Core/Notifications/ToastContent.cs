using System.Text;
using System.Xml;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Notifications;

public enum ToastActivationKind
{
    OpenMain,
    OpenAbout,
    UpdateNow,
    /// <summary>A button that asks the backend to do something (switch, roam, ignore).</summary>
    BackendAction
}

/// <summary>What a toast click means; the tray carries it out.</summary>
public sealed record ToastActivation(ToastActivationKind Kind, string? Command = null, string? Ssid = null);

/// <summary>The "arguments" string of a toast or toast button, and how a click is routed.</summary>
public static class ToastActions
{
    public const string ActionKey = "action";
    public const string SsidKey = "ssid";
    public const string OpenAction = "open";
    public const string OpenAboutAction = "open-about";
    public const string UpdateAction = "update-now";

    public static string Arguments(string action, string? ssid = null)
    {
        string text = $"{ActionKey}={Uri.EscapeDataString(action)}";
        return string.IsNullOrEmpty(ssid) ? text : $"{text}&{SsidKey}={Uri.EscapeDataString(ssid)}";
    }

    public static Dictionary<string, string> Parse(string? arguments)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (string part in (arguments ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            string key = equals < 0 ? part : part[..equals];
            string value = equals < 0 ? string.Empty : part[(equals + 1)..];
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
        }

        return result;
    }

    public static ToastActivation Route(string? arguments)
    {
        Dictionary<string, string> values = Parse(arguments);
        values.TryGetValue(ActionKey, out string? action);
        values.TryGetValue(SsidKey, out string? ssid);

        switch (action)
        {
            case UpdateAction:
                return new ToastActivation(ToastActivationKind.UpdateNow);
            case OpenAboutAction:
                return new ToastActivation(ToastActivationKind.OpenAbout);
        }

        string? command = NotificationActions.ToApiCommand(action);
        return command is null
            ? new ToastActivation(ToastActivationKind.OpenMain)
            : new ToastActivation(ToastActivationKind.BackendAction, command, string.IsNullOrEmpty(ssid) ? null : ssid);
    }
}

/// <summary>Builds the toast XML (foreground activation, so the running tray gets the click).</summary>
public static class ToastXmlBuilder
{
    public static string ForNotification(BackendNotification notification)
    {
        List<string> texts = [notification.Title, notification.Body];
        if (!string.IsNullOrWhiteSpace(notification.Quote))
        {
            texts.Add(notification.Quote);
        }

        List<(string Label, string Arguments)> buttons = [];
        if (!string.IsNullOrEmpty(notification.Action))
        {
            buttons.Add((
                notification.ActionLabel ?? notification.Action,
                ToastActions.Arguments(notification.Action, notification.Ssid)));
            if (!string.IsNullOrEmpty(notification.DismissLabel))
            {
                buttons.Add((notification.DismissLabel, ToastActions.Arguments(NotificationActions.Dismiss)));
            }
        }

        return Build(ToastActions.Arguments(ToastActions.OpenAction), texts, buttons);
    }

    /// <summary>The "newer release" toast: a click opens About, "Update now" installs.</summary>
    public static string ForUpdate(string title, string body, string updateNowLabel) =>
        Build(
            ToastActions.Arguments(ToastActions.OpenAboutAction),
            [title, body],
            [(updateNowLabel, ToastActions.Arguments(ToastActions.UpdateAction))]);

    private static string Build(string launch, IReadOnlyList<string> texts, IReadOnlyList<(string Label, string Arguments)> buttons)
    {
        StringBuilder xml = new();
        using (XmlWriter writer = XmlWriter.Create(xml, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            writer.WriteStartElement("toast");
            writer.WriteAttributeString("launch", launch);
            writer.WriteAttributeString("activationType", "foreground");

            writer.WriteStartElement("visual");
            writer.WriteStartElement("binding");
            writer.WriteAttributeString("template", "ToastGeneric");
            foreach (string text in texts)
            {
                writer.WriteElementString("text", text);
            }

            writer.WriteEndElement();
            writer.WriteEndElement();

            if (buttons.Count > 0)
            {
                writer.WriteStartElement("actions");
                foreach ((string label, string arguments) in buttons)
                {
                    writer.WriteStartElement("action");
                    writer.WriteAttributeString("content", label);
                    writer.WriteAttributeString("arguments", arguments);
                    writer.WriteAttributeString("activationType", "foreground");
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        return xml.ToString();
    }
}
