using System.ComponentModel;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Core.Updates;

public enum UpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Failed,
    DevelopmentBuild
}

/// <summary>
/// Update checking and installing as the app sees it: the 24 h throttle, what is
/// available, and download progress.
/// </summary>
public sealed class UpdateController
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);

    private readonly IUpdateService _service;
    private readonly WindowStateStore _store;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<string, bool> _launchInstaller;
    private readonly Func<DateTimeOffset> _now;
    private readonly AppVersion? _current;
    private int _busy;

    /// <param name="launchInstaller">Starts the installer; false when the user declined the UAC prompt.</param>
    public UpdateController(
        IUpdateService service,
        WindowStateStore store,
        string currentVersion,
        Func<string, bool> launchInstaller,
        IUiDispatcher? dispatcher = null,
        Func<DateTimeOffset>? now = null)
    {
        _service = service;
        _store = store;
        CurrentVersion = currentVersion;
        _current = AppVersion.TryParse(currentVersion);
        _launchInstaller = launchInstaller;
        _dispatcher = dispatcher ?? ImmediateUiDispatcher.Instance;
        _now = now ?? (() => DateTimeOffset.UtcNow);

        // A release found earlier stays offered across restarts without asking GitHub again.
        ReleaseInfo? saved = _store.LoadUpdateState().Available;
        if (saved is not null && IsNewer(saved))
        {
            Available = saved;
            Phase = UpdatePhase.Available;
        }
        else if (_current is null)
        {
            Phase = UpdatePhase.DevelopmentBuild;
        }
    }

    public string CurrentVersion { get; }
    public UpdatePhase Phase { get; private set; }
    public ReleaseInfo? Available { get; private set; }
    public UpdateFailure? Failure { get; private set; }
    public double Progress { get; private set; }

    public bool AutoCheck
    {
        get => _store.LoadUpdateState().AutoCheck;
        set => _store.UpdateUpdateState(state => state with { AutoCheck = value });
    }

    public event EventHandler? Changed;

    /// <summary>An automatic check found a newer release.</summary>
    public event EventHandler<ReleaseInfo>? UpdateFound;

    /// <summary>The installer is running; the app must exit so its files can be replaced.</summary>
    public event EventHandler? InstallerStarted;

    /// <summary>
    /// Re-reads a release another process (the tray's daily check) saved, so a running UI
    /// can install it without asking GitHub again.
    /// </summary>
    public void RefreshFromSavedState()
    {
        if (Phase is UpdatePhase.Downloading or UpdatePhase.Installing || Available is not null)
        {
            return;
        }

        ReleaseInfo? saved = _store.LoadUpdateState().Available;
        if (saved is not null && IsNewer(saved))
        {
            Available = saved;
            Set(UpdatePhase.Available);
        }
    }

    public static bool IsCheckDue(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        // A time in the future means the clock moved; check again.
        lastCheck is null || lastCheck > now || now - lastCheck >= CheckInterval;

    /// <summary>Checks a few minutes after start, then whenever 24 h have passed.</summary>
    public async Task RunScheduleAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct).ConfigureAwait(false);
            while (true)
            {
                await CheckIfDueAsync(ct).ConfigureAwait(false);
                await Task.Delay(PollInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public Task CheckIfDueAsync(CancellationToken ct = default)
    {
        UpdateState state = _store.LoadUpdateState();
        return _current is not null && state.AutoCheck && IsCheckDue(state.LastCheckUtc, _now())
            ? CheckAsync(manual: false, ct)
            : Task.CompletedTask;
    }

    /// <summary>Asks GitHub. Failures of automatic checks are not shown.</summary>
    public async Task CheckAsync(bool manual = true, CancellationToken ct = default)
    {
        if (_current is null)
        {
            Set(UpdatePhase.DevelopmentBuild);
            return;
        }

        if (Interlocked.Exchange(ref _busy, 1) != 0)
        {
            return;
        }

        UpdatePhase before = Phase;
        try
        {
            if (manual)
            {
                Set(UpdatePhase.Checking);
            }

            _store.UpdateUpdateState(state => state with { LastCheckUtc = _now() });
            ReleaseInfo? latest = await _service.GetLatestReleaseAsync(ct).ConfigureAwait(false);
            ReleaseInfo? newer = latest is not null && IsNewer(latest) ? latest : null;

            _store.UpdateUpdateState(state => state with { Available = newer });
            Available = newer;
            Set(newer is null ? UpdatePhase.UpToDate : UpdatePhase.Available);

            if (newer is not null && !manual)
            {
                _dispatcher.TryEnqueue(() => UpdateFound?.Invoke(this, newer));
            }
        }
        catch (UpdateException ex)
        {
            if (manual)
            {
                Fail(ex.Failure);
            }
        }
        catch (OperationCanceledException)
        {
            Set(before);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    public async Task DownloadAndInstallAsync(CancellationToken ct = default)
    {
        ReleaseInfo? release = Available;
        if (release is null || Interlocked.Exchange(ref _busy, 1) != 0)
        {
            return;
        }

        try
        {
            Progress = 0;
            Set(UpdatePhase.Downloading);

            Progress<double> progress = new(value =>
            {
                Progress = value;
                Raise();
            });
            using VerifiedInstaller installer = await _service.DownloadAsync(release, progress, ct).ConfigureAwait(false);

            Set(UpdatePhase.Installing);
            // The launch blocks while the UAC prompt is open.
            bool started = await Task.Run(() => _launchInstaller(installer.Path), ct).ConfigureAwait(false);
            if (!started)
            {
                Fail(UpdateFailure.LaunchFailed);
                return;
            }

            _dispatcher.TryEnqueue(() => InstallerStarted?.Invoke(this, EventArgs.Empty));
        }
        catch (UpdateException ex)
        {
            Fail(ex.Failure);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            Fail(UpdateFailure.LaunchFailed);
        }
        catch (OperationCanceledException)
        {
            Set(UpdatePhase.Available);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private bool IsNewer(ReleaseInfo release) =>
        _current is not null &&
        AppVersion.TryParse(release.Version) is { } latest &&
        _current.IsOlderThan(latest);

    private void Fail(UpdateFailure failure)
    {
        Failure = failure;
        Set(UpdatePhase.Failed);
    }

    private void Set(UpdatePhase phase)
    {
        Phase = phase;
        Raise();
    }

    private void Raise() => _dispatcher.TryEnqueue(() => Changed?.Invoke(this, EventArgs.Empty));
}
