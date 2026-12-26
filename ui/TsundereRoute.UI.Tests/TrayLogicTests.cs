using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class TrayCommandTests
{
    [Theory]
    [InlineData("--tray", TrayCommandKind.None)]
    [InlineData("--show", TrayCommandKind.Open)]
    [InlineData("--widget", TrayCommandKind.ToggleWidget)]
    [InlineData("--quit", TrayCommandKind.Quit)]
    [InlineData("--refresh", TrayCommandKind.Refresh)]
    [InlineData("--install-update", TrayCommandKind.UpdateNow)]
    public void Parse_MapsEachCommandWord(string arg, TrayCommandKind expected) =>
        Assert.Equal(expected, TrayCommand.Parse([arg]).Kind);

    [Fact]
    public void Parse_NoArguments_DoesNothing() =>
        Assert.Equal(TrayCommandKind.None, TrayCommand.Parse([]).Kind);

    [Theory]
    [InlineData("--page", "about", "about")]
    [InlineData("--page", "ping-tracer", "pingtracer")]
    [InlineData("--page", "bogus", null)]
    public void Parse_PageNormalisesLikeTheUi(string flag, string page, string? expected)
    {
        TrayCommand command = TrayCommand.Parse([flag, page]);

        Assert.Equal(TrayCommandKind.Open, command.Kind);
        Assert.Equal(expected, command.Argument);
    }

    [Fact]
    public void Parse_FromUiIsAFlagNotACommand()
    {
        TrayCommand command = TrayCommand.Parse(["--tray", "--from-ui"], out bool startedByUi);

        Assert.True(startedByUi);
        Assert.Equal(TrayCommandKind.None, command.Kind);
    }

    [Fact]
    public void Parse_LastCommandWins() =>
        Assert.Equal(TrayCommandKind.Quit, TrayCommand.Parse(["--show", "--quit"]).Kind);

    [Fact]
    public void ToUiArguments_RoutesToTheUiCommandLine()
    {
        Assert.Equal("--show", TrayCommand.OpenMain.ToUiArguments());
        Assert.Equal("--page about", TrayCommand.OpenPage("about").ToUiArguments());
        Assert.Equal("--widget", TrayCommand.Widget.ToUiArguments());
        Assert.Equal("--quit", TrayCommand.QuitAll.ToUiArguments());
        Assert.Equal("--install-update", TrayCommand.InstallUpdate.ToUiArguments());
        Assert.Null(TrayCommand.RefreshSettings.ToUiArguments());
        Assert.Null(TrayCommand.Mode(LinkMode.Auto).ToUiArguments());
        Assert.Null(TrayCommand.None.ToUiArguments());
    }

    [Fact]
    public void UiParser_UnderstandsTheArgumentsTheTraySends()
    {
        Assert.Equal(LaunchAction.Quit, CommandLineOptions.Parse(["--quit"]).Action);
        Assert.Equal(LaunchAction.ToggleWidget, CommandLineOptions.Parse(["--widget"]).Action);
        Assert.Equal(LaunchAction.RestoreWidget, CommandLineOptions.Parse(["--restore-widget"]).Action);

        CommandLineOptions update = CommandLineOptions.Parse(["--install-update"]);
        Assert.Equal(LaunchAction.ShowMainWindow, update.Action);
        Assert.Equal("about", update.Page);
        Assert.True(update.InstallUpdate);

        CommandLineOptions page = CommandLineOptions.ParseArgumentString("--page about");
        Assert.Equal("about", page.Page);
        Assert.False(page.InstallUpdate);
    }

    [Fact]
    public void Layout_FindsTheSiblingExecutable()
    {
        string root = Path.Combine(Path.GetTempPath(), "app");

        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "tray", TrayProcessInfo.TrayExeName)),
            TrayProcessInfo.TrayExeFromUiDirectory(Path.Combine(root, "ui")));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "ui", TrayProcessInfo.UiExeName)),
            TrayProcessInfo.UiExeFromTrayDirectory(Path.Combine(root, "tray")));
    }
}

public sealed class UiExitPolicyTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, true, false)]
    public void ShouldExit_OnlyWhenNoWindowIsOpen(bool main, bool widget, bool shuttingDown, bool expected) =>
        Assert.Equal(expected, UiExitPolicy.ShouldExit(main, widget, shuttingDown));

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public void TrayStart_RestoresWidgetOnlyWhenTheUiDidNotStartIt(bool startedByUi, bool wasOpen, bool expected) =>
        Assert.Equal(expected, TrayStartupPlan.ShouldRestoreWidget(startedByUi, wasOpen));
}

public sealed class TrayMenuTests
{
    private static Localizer Loc(string language = "en")
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        localizer.SetLanguage(language);
        return localizer;
    }

    private static SummarySnapshot Summary(bool wifiOnly = false, string mode = LinkMode.Auto) => new()
    {
        Mode = mode,
        WifiOnly = wifiOnly,
        PrimaryName = "Ethernet",
        SecondaryName = "Wi-Fi",
        PrimaryState = ProbeStateKind.Healthy,
        ActiveLink = ActiveLinkKind.Primary
    };

    private static IReadOnlyList<TrayMenuItem> Build(SummarySnapshot? summary, bool connected = true, string? update = null)
    {
        Localizer loc = Loc();
        TrayPresentation presentation = TrayPresentation.Build(summary, connected, isAdmin: true, loc);
        return TrayMenuBuilder.Build(loc, summary, connected, presentation, update);
    }

    [Fact]
    public void Menu_HasStatusOpenWidgetModeAndQuitInOrder()
    {
        IReadOnlyList<TrayMenuItem> items = Build(Summary());

        Assert.False(items[0].Enabled);
        Assert.Contains("Ethernet", items[0].Text);
        Assert.True(items[1].IsSeparator);
        Assert.Equal(TrayCommand.OpenMain, items[2].Command);
        Assert.Equal(TrayCommand.Widget, items[3].Command);
        Assert.Equal("Mode", items[5].Text);
        Assert.Equal(TrayCommand.QuitAll, items[^1].Command);
    }

    [Fact]
    public void Menu_ModeSubmenuMarksTheCurrentMode()
    {
        TrayMenuItem mode = Build(Summary(mode: LinkMode.ForceSecondary)).Single(item => item.Children is not null);

        Assert.Equal(3, mode.Children!.Count);
        Assert.Equal(
            [false, false, true],
            mode.Children.Select(child => child.Checked).ToArray());
        Assert.Equal(TrayCommand.Mode(LinkMode.ForcePrimary), mode.Children[1].Command);
        Assert.All(mode.Children, child => Assert.True(child.Enabled));
    }

    [Fact]
    public void Menu_ModeIsHiddenInWifiOnly()
    {
        IReadOnlyList<TrayMenuItem> items = Build(Summary(wifiOnly: true));

        Assert.DoesNotContain(items, item => item.Children is not null);
        Assert.Equal(TrayCommand.QuitAll, items[^1].Command);
    }

    [Fact]
    public void Menu_ModesAreDisabledWithoutABackend()
    {
        TrayMenuItem mode = Build(null, connected: false).Single(item => item.Children is not null);

        Assert.All(mode.Children!, child => Assert.False(child.Enabled));
        Assert.All(mode.Children!, child => Assert.False(child.Checked));
    }

    [Fact]
    public void Menu_OffersTheUpdateOnlyWhenOneIsAvailable()
    {
        Assert.DoesNotContain(Build(Summary()), item => item.Command == TrayCommand.InstallUpdate);

        TrayMenuItem update = Build(Summary(), update: "9.9.9").Single(item => item.Command == TrayCommand.InstallUpdate);
        Assert.Equal("Update to 9.9.9", update.Text);
    }

    [Fact]
    public void Menu_FollowsTheLanguage()
    {
        Localizer loc = Loc("id");
        SummarySnapshot summary = Summary();
        TrayPresentation presentation = TrayPresentation.Build(summary, true, true, loc);

        IReadOnlyList<TrayMenuItem> items = TrayMenuBuilder.Build(loc, summary, true, presentation, "9.9.9");

        Assert.Equal("Buka TsundereRoute", items[2].Text);
        Assert.Equal("Perbarui ke 9.9.9", items.Single(item => item.Command == TrayCommand.InstallUpdate).Text);
        Assert.Equal("Keluar", items[^1].Text);
    }

    [Fact]
    public void TrayAppKeys_ExistInBothLanguages()
    {
        Assert.True(StringCatalog.English.ContainsKey("TrayApp.UpdateTo"));
        Assert.True(StringCatalog.Indonesian.ContainsKey("TrayApp.UpdateTo"));
    }
}

public sealed class StartupMigrationTests
{
    private const string TrayExe = @"C:\Program Files\TsundereRoute\tray\TsundereRoute.Tray.exe";
    private const string UiExe = @"C:\Program Files\TsundereRoute\ui\TsundereRoute.UI.exe";

    [Fact]
    public void OldUiEntry_IsRewrittenToTheTray_AndStartupApprovedIsUntouched()
    {
        FakeRunKey store = new() { Run = $"\"{UiExe}\" --tray", Approved = [0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0] };

        StartupMigrationResult result = StartupMigration.MigrateToTray(store, TrayExe);

        Assert.Equal(StartupMigrationResult.Rewritten, result);
        Assert.Equal($"\"{TrayExe}\" --tray", store.Run);
        Assert.Equal(1, store.RunWrites);
        Assert.Equal(0, store.ApprovedWrites);
        Assert.NotNull(store.Approved);
    }

    [Fact]
    public void DisabledInTaskManager_StaysDisabledAfterMigration()
    {
        FakeRunKey store = new() { Run = $"\"{UiExe}\" --tray", Approved = [0x03, 0, 0, 0] };

        StartupMigration.MigrateToTray(store, TrayExe);

        StartupRegistration registration = new(store, TrayExe);
        Assert.False(registration.IsEnabled);
    }

    [Fact]
    public void CurrentEntry_IsLeftAlone()
    {
        FakeRunKey store = new() { Run = $"\"{TrayExe}\" --tray" };

        Assert.Equal(StartupMigrationResult.AlreadyCurrent, StartupMigration.MigrateToTray(store, TrayExe));
        Assert.Equal(0, store.RunWrites);
    }

    [Fact]
    public void TrayEntryAtAnotherPath_IsUpdated()
    {
        FakeRunKey store = new() { Run = "\"D:\\Old\\tray\\TsundereRoute.Tray.exe\" --tray" };

        Assert.Equal(StartupMigrationResult.Rewritten, StartupMigration.MigrateToTray(store, TrayExe));
        Assert.Equal($"\"{TrayExe}\" --tray", store.Run);
    }

    [Fact]
    public void NoEntry_StaysUnregistered()
    {
        FakeRunKey store = new();

        Assert.Equal(StartupMigrationResult.NotRegistered, StartupMigration.MigrateToTray(store, TrayExe));
        Assert.Null(store.Run);
        Assert.Equal(0, store.RunWrites);
    }

    [Fact]
    public void SomeoneElsesEntry_IsNotTouched()
    {
        FakeRunKey store = new() { Run = @"C:\Tools\other.exe --tray" };

        Assert.Equal(StartupMigrationResult.Unrelated, StartupMigration.MigrateToTray(store, TrayExe));
        Assert.Equal(@"C:\Tools\other.exe --tray", store.Run);
    }

    [Theory]
    [InlineData("\"C:\\a b\\x.exe\" --tray", "C:\\a b\\x.exe")]
    [InlineData("C:\\a\\x.exe --tray", "C:\\a\\x.exe")]
    [InlineData("C:\\a\\x.exe", "C:\\a\\x.exe")]
    public void ExecutableOf_HandlesQuotedAndBarePaths(string command, string expected) =>
        Assert.Equal(expected, StartupMigration.ExecutableOf(command));

    [Fact]
    public void Registration_ForTrayWritesTheTrayCommandUnderTheSameValueName()
    {
        FakeRunKey store = new();
        StartupRegistration registration = new(store, TrayExe);

        registration.Register();

        Assert.Equal("TsundereRoute", StartupRegistration.ValueName);
        Assert.Equal($"\"{TrayExe}\" --tray", store.Run);
        Assert.Equal(0, store.ApprovedWrites);
    }

    private sealed class FakeRunKey : IRunKeyStore
    {
        public string? Run { get; set; }
        public byte[]? Approved { get; set; }
        public int RunWrites { get; private set; }
        public int ApprovedWrites { get; private set; }

        public string? GetRunValue(string name) => Run;

        public void SetRunValue(string name, string command)
        {
            Run = command;
            RunWrites++;
        }

        public void DeleteRunValue(string name)
        {
            Run = null;
            RunWrites++;
        }

        public byte[]? GetApprovedValue(string name) => Approved;

        public void DeleteApprovedValue(string name)
        {
            Approved = null;
            ApprovedWrites++;
        }
    }
}

public sealed class TrayNotificationCoordinatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static BackendNotification Failover() => new() { Kind = NotificationKinds.Failover, Title = "Failover", Body = "Using Wi-Fi" };

    private static (TrayNotificationCoordinator Coordinator, List<BackendNotification> Shown, State State) Create(
        UserNotificationState initial = UserNotificationState.AcceptsNotifications,
        bool sessionInUse = true)
    {
        State state = new() { Notification = initial, SessionInUse = sessionInUse };
        Localizer loc = new(osCultureProvider: () => new CultureInfo("en-US"));
        loc.SetLanguage("en");
        List<BackendNotification> shown = [];
        TrayNotificationCoordinator coordinator = new(
            new NotificationGate(state, loc, () => Now),
            () => state.SessionInUse,
            () => null,
            () => false,
            shown.Add);
        return (coordinator, shown, state);
    }

    [Fact]
    public void FreeUser_SeesTheToastRightAway()
    {
        var (coordinator, shown, _) = Create();

        coordinator.OnNotification(Failover());

        Assert.Single(shown);
        Assert.False(coordinator.NeedsPolling);
    }

    [Fact]
    public void FullScreen_HoldsThenReleasesAfterTheGameEnds()
    {
        var (coordinator, shown, state) = Create(UserNotificationState.RunningD3dFullScreen);

        coordinator.OnNotification(Failover());
        Assert.Empty(shown);
        Assert.True(coordinator.NeedsPolling);

        coordinator.Poll();
        Assert.Empty(shown);

        state.Notification = UserNotificationState.AcceptsNotifications;
        coordinator.Poll();

        Assert.Single(shown);
        Assert.False(coordinator.NeedsPolling);
    }

    [Fact]
    public void TurningTheHoldOff_ReleasesOnTheNextPoll()
    {
        var (coordinator, shown, _) = Create(UserNotificationState.Busy);
        coordinator.OnNotification(Failover());

        coordinator.HoldDuringFullscreen = false;
        coordinator.Poll();

        Assert.Single(shown);
    }

    [Fact]
    public void AnotherUsersSession_GetsNothing()
    {
        var (coordinator, shown, _) = Create(sessionInUse: false);

        coordinator.OnNotification(Failover());

        Assert.Empty(shown);
        Assert.False(coordinator.NeedsPolling);
    }

    [Fact]
    public void Balloon_TextIsCappedToWhatTheShellAccepts()
    {
        BackendNotification notification = new()
        {
            Title = new string('t', 100),
            Body = new string('b', 300),
            Quote = "q"
        };

        (string title, string body) = BalloonText.For(notification);

        Assert.Equal(BalloonText.MaxTitleLength, title.Length);
        Assert.Equal(BalloonText.MaxBodyLength, body.Length);
        Assert.Equal(("a", "b\nq"), BalloonText.For(new BackendNotification { Title = "a", Body = "b", Quote = "q" }));
    }

    private sealed class State : IUserNotificationStateProvider
    {
        public UserNotificationState Notification { get; set; }
        public bool SessionInUse { get; set; }

        public UserNotificationState GetState() => Notification;
    }
}
