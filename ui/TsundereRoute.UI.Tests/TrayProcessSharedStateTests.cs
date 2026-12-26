using System.Net;
using System.Reflection;
using System.Text.Json;
using TsundereRoute.UI.Core.Json;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;
using Xunit;

namespace TsundereRoute.UI.Tests;

/// <summary>What the UI and the AOT tray share: source-generated JSON and ui-state.json.</summary>
public sealed class TrayProcessSharedStateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"tr-shared-state-{Guid.NewGuid():N}");

    public TrayProcessSharedStateTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string StatePath => Path.Combine(_dir, "ui-state.json");

    [Fact]
    public void EveryTypeTheApiClientSendsOrReceivesHasGeneratedMetadata()
    {
        List<Type> needed = [];
        foreach (MethodInfo method in typeof(IApiClient).GetMethods())
        {
            Type result = method.ReturnType.GetGenericArguments()[0];
            needed.Add(Unwrap(result));
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                if (parameter.ParameterType.Namespace == typeof(AppConfig).Namespace)
                {
                    needed.Add(parameter.ParameterType);
                }
            }
        }

        // Bodies the client builds itself.
        needed.AddRange([
            typeof(ModeRequest), typeof(ActionRequest), typeof(WifiConnectRequest),
            typeof(PingMonPresetSaveRequest), typeof(PingMonPresetDeleteRequest), typeof(TraceStartRequest),
            typeof(ApiErrorResponse), typeof(BackendNotification), typeof(RuntimeInfo)]);

        foreach (Type type in needed.Where(t => t != typeof(string)).Distinct())
        {
            Assert.NotNull(CoreJsonContext.InfoFor(type));
        }

        static Type Unwrap(Type type) =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                ? typeof(List<>).MakeGenericType(type.GetGenericArguments())
                : type;
    }

    [Fact]
    public void GeneratedMetadata_ReadsTheBackendsSnakeCaseSummary()
    {
        const string json = """{"mode":"force_primary","active_link":"secondary","wifi_only":true,"primary_name":"Ethernet","latency_ms":12.5}""";

        SummarySnapshot? summary = JsonSerializer.Deserialize(json, CoreJsonContext.Default.SummarySnapshot);

        Assert.NotNull(summary);
        Assert.Equal(LinkMode.ForcePrimary, summary.Mode);
        Assert.Equal(ActiveLinkKind.Secondary, summary.ActiveLink);
        Assert.True(summary.WifiOnly);
        Assert.Equal(12.5, summary.LatencyMs);
    }

    [Fact]
    public void GeneratedMetadata_ReadsNotificationsAndRequestBodiesRoundTrip()
    {
        BackendNotification? notification = JsonSerializer.Deserialize(
            """{"kind":"failover_ask","title":"T","body":"B","action":"switch-to-secondary","action_label":"Yes","ssid":"x"}""",
            CoreJsonContext.Default.BackendNotification);
        Assert.Equal("switch-to-secondary", notification?.Action);
        Assert.Equal("Yes", notification?.ActionLabel);

        string body = JsonSerializer.Serialize(new ActionRequest { Cmd = "ignore" }, CoreJsonContext.InfoFor(typeof(ActionRequest)));
        Assert.Contains("\"ignore\"", body);
    }

    [Fact]
    public void LastPage_SurvivesOtherSavesAndANewStoreInstance()
    {
        WindowStateStore store = new(StatePath);
        store.SaveLastPage("pingtracer");

        store.Save(new WindowBoundsState { Width = 900, Height = 600 });
        store.SaveWidgetState(new WidgetWindowState { IsOpen = true });
        store.UpdateNotificationPreferences(prefs => prefs with { HoldDuringFullscreen = false });

        WindowStateStore reopened = new(StatePath);
        Assert.Equal("pingtracer", reopened.LoadLastPage());
        Assert.Equal(900, reopened.Load()?.Width);
        Assert.True(reopened.LoadWidgetState()?.IsOpen);
        Assert.False(reopened.LoadNotificationPreferences().HoldDuringFullscreen);
    }

    [Fact]
    public void Preferences_WrittenByOneStoreAreSeenByAnother()
    {
        WindowStateStore ui = new(StatePath);
        WindowStateStore tray = new(StatePath);

        ui.UpdateNotificationPreferences(prefs => prefs with { HoldDuringFullscreen = false });

        Assert.False(tray.LoadNotificationPreferences().HoldDuringFullscreen);
    }

    [Fact]
    public void ConcurrentWritersDoNotLoseEachOthersUpdates()
    {
        WindowStateStore a = new(StatePath);
        WindowStateStore b = new(StatePath);

        Parallel.For(0, 20, i =>
        {
            if (i % 2 == 0)
            {
                a.SaveLastPage($"page{i}");
            }
            else
            {
                b.UpdateNotificationPreferences(prefs => prefs with { HoldDuringFullscreen = i % 4 == 1 });
            }
        });

        WindowStateStore check = new(StatePath);
        Assert.NotNull(check.LoadLastPage());
        Assert.NotNull(check.Load()?.Notifications);
    }

    [Fact]
    public async Task UpdateController_PicksUpAReleaseTheTraySaved()
    {
        WindowStateStore store = new(StatePath);
        UpdateController ui = new(new NoNetwork(), store, "1.0.0", _ => false);
        Assert.Null(ui.Available);

        // The tray's daily check found 2.0.0 and saved it.
        store.UpdateUpdateState(state => state with
        {
            Available = new ReleaseInfo { Version = "2.0.0", SetupUrl = "https://github.com/x", ChecksumUrl = "https://github.com/y" }
        });
        ui.RefreshFromSavedState();

        Assert.Equal("2.0.0", ui.Available?.Version);
        Assert.Equal(UpdatePhase.Available, ui.Phase);
        await Task.CompletedTask;
    }

    [Fact]
    public void UpdateController_IgnoresASavedReleaseThatIsNotNewer()
    {
        WindowStateStore store = new(StatePath);
        UpdateController ui = new(new NoNetwork(), store, "2.0.0", _ => false);
        store.UpdateUpdateState(state => state with { Available = new ReleaseInfo { Version = "1.0.0" } });

        ui.RefreshFromSavedState();

        Assert.Null(ui.Available);
    }

    private sealed class NoNetwork : IUpdateService
    {
        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default) => throw new HttpRequestException("offline", null, HttpStatusCode.ServiceUnavailable);

        public Task<VerifiedInstaller> DownloadAsync(ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
