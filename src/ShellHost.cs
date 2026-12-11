using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Enums;
using ManagedShell.Common.Logging;
using ManagedShell.Common.Logging.Observers;
using ManagedShell.WindowsTasks;
using ManagedShell.WindowsTray;
using Microsoft.Win32;

namespace ClearStart;

internal enum HostMode
{
    /// <summary>The real thing: hides the Windows taskbar, hosts the tray, takes the Win key.</summary>
    Live,
    /// <summary>Shows our bars alongside the Windows taskbar; hides and takes over nothing.</summary>
    Preview,
    /// <summary>No windows on the desktop at all; used to render the UI to image files.</summary>
    SelfTest,
}

/// <summary>What a change to the settings touches, so only that much is redone.</summary>
[Flags]
internal enum SettingsChange
{
    None = 0,
    /// <summary>The taskbars' transparency, backdrop and colours.</summary>
    Look = 1,
    IconSizes = 2,
    /// <summary>Whether the bars can be resized by dragging.</summary>
    Lock = 4,
    Weather = 8,
    /// <summary>Anything about the start menu; it is built again the next time it opens.</summary>
    StartMenu = 16,
    /// <summary>Something the bars only pick up by being reopened.</summary>
    Bars = 32,
    /// <summary>Whether ClearStart checks for new versions, and installs them, by itself.</summary>
    Updates = 64,
}

/// <summary>
/// Owns everything that runs for the lifetime of the app: the shell services, one taskbar per
/// monitor, the start menu and the Win key hook. Its job is to keep those alive through display
/// changes and settings edits, and to put Windows back the way it was on the way out.
/// </summary>
internal sealed class ShellHost : IDisposable
{
    private readonly List<TaskbarWindow> _bars = new();
    // Which edge the Windows taskbar is on, per monitor: that is where a bar set to "auto" goes.
    private readonly Dictionary<string, BarEdge> _windowsEdges = new(StringComparer.OrdinalIgnoreCase);
    // The monitors that are meant to have a bar, and the one among them whose bar is the main one.
    private readonly HashSet<IntPtr> _barMonitors = new();
    private string? _mainDevice;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _screenTimer;
    // A second look at the displays a little after monitors woke from sleep (see CheckScreens).
    private readonly DispatcherTimer _wakeTimer;
    // A look at Explorer's taskbar after it announced itself (see OnTaskbarCreated).
    private readonly DispatcherTimer _explorerTimer;
    // Keeps the bars' room on the desktop for a while after each change to the displays (see RoomWatch).
    private readonly RoomWatch _roomWatch;
    // Moves the windows of an app opened from a monitor's taskbar or start menu to that monitor (see OpenOn).
    private readonly LaunchWatch _launchWatch;
    // Explorer's main taskbar window the bars are docked through. Explorer forgets the bars when it starts again.
    private IntPtr _explorerTaskbar;
    // The Explorer that shows the Windows taskbar, watched so that ClearStart's tray steps back the moment it closes.
    private Process? _explorerProcess;
    private uint _explorerProcessId;
    // While ClearStart's tray waits behind Explorer's, a look each second whether Explorer has settled (see HoldTray).
    private readonly DispatcherTimer _trayTimer;
    private bool _trayHeld;
    private readonly DispatcherTimer _saveTimer;
    private StartMenuWindow? _startMenu;
    private ThumbnailWindow? _previews;
    // Tells Windows where the windows' buttons are on the bars, so that they minimize towards them.
    private MinimizeTarget? _minimizeTarget;
    private SettingsWindow? _settingsWindow;
    // Writes it in the log when this thread kept the bars from answering (see UiWatch).
    private UiWatch? _uiWatch;
    // Spares this thread WPF's reports about parts that are merely new (see PeerPrimer).
    private readonly PeerPrimer _peerPrimer;
    // A change from the settings window that needs the bars reopened, once the changes stop coming.
    private bool _rebuildPending;
    private WinKeyHook? _winKey;
    private WinKeyHelper? _winKeyHelper;
    // The helper did not start, or it stopped: the Windows key is this ClearStart's own hook's until it ends.
    private bool _winKeyHelperGone;
    private FileLog? _shellLog;
    private string _screenSignature = "";
    private int _rebuildRetries;
    private bool _started;
    private bool _trayStarted;
    private bool _watchingFirstFrame;
    // Counts the times the bars were all opened anew; a newer build stops the docking of an older one's bars.
    private int _barsBuild;
    // True from opening the bars until they are docked; meanwhile, what waits for them is kept in _afterDocking.
    private bool _docking;
    private readonly List<Action> _afterDocking = new();
    private bool _disposed;

    public ShellHost(HostMode mode, string? logDirectory = null)
    {
        Mode = mode;
        // A self-test changes the pins in memory only.
        Pins.Saves = mode != HostMode.SelfTest;
        _dispatcher = Dispatcher.CurrentDispatcher;
        Updates = new UpdateService(mode);

        AttachShellLog(logDirectory ?? Log.DefaultDirectory);
        // Before the first window: it has to see each part before WPF's walk does.
        _peerPrimer = new PeerPrimer();

        var config = ShellManager.DefaultShellConfig;
        config.EnableTasksService = true;
        config.AutoStartTasksService = true;
        config.MultiMonAwareTasksService = true;
        config.TaskIconSize = IconSize.Large;
        bool hostTray = mode == HostMode.Live;
        config.EnableTrayService = hostTray;
        // Not yet: StartTray does it, once the bars are up.
        config.AutoStartTrayService = false;
        // The tray icons kept on the bar; the rest wait behind the arrow beside them.
        config.PinnedNotifyIcons = Settings.Current.Taskbar.PinnedTrayIcons.ToArray();
        long step = StartTiming.BeginStep();
        Shell = new ShellManager(config);
        StartTiming.EndStep("shell services", step);

        // One shared, ungrouped list of windows for every bar.
        TaskView = Shell.Tasks.GroupedWindows ?? Shell.Tasks.CreateGroupedWindowsCollection();
        TaskView.GroupDescriptions?.Clear();
        TaskView.Filter = item => item is ApplicationWindow window && window.ShowInTaskbar;
        if (TaskView is ICollectionViewLiveShaping live && live.CanChangeLiveFiltering)
        {
            if (!live.LiveFilteringProperties.Contains(nameof(ApplicationWindow.ShowInTaskbar)))
            {
                live.LiveFilteringProperties.Add(nameof(ApplicationWindow.ShowInTaskbar));
            }
            live.IsLiveFiltering = true;
        }

        step = StartTiming.BeginStep();
        Pins.Reload();
        StartTiming.EndStep("taskbar pins", step);

        // Ask for the open windows' icons before the app list asks for its few hundred: they all load
        // through one queue, and at the back of it the taskbar can sit without icons for many seconds.
        try
        {
            foreach (var item in TaskView)
            {
                if (item is ApplicationWindow window) _ = window.Icon;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not start loading the window icons", ex);
        }

        // The self-test reports on the app list straight away. Otherwise it loads once the bars are on screen
        // (see StartDeferredServices): with its few hundred icons it is the slowest part of starting, and only the
        // start menu needs it.
        if (mode == HostMode.SelfTest) Apps.Load(watch: false);

        _screenTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _screenTimer.Tick += (_, _) =>
        {
            _screenTimer.Stop();
            CheckScreens();
        };
        _wakeTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _wakeTimer.Tick += (_, _) =>
        {
            _wakeTimer.Stop();
            // Through the usual wait, so a monitor that is still waking is not taken for a new layout.
            QueueScreenCheck();
        };
        _roomWatch = new RoomWatch(() => _bars, _dispatcher);
        _launchWatch = new LaunchWatch(
            () => TaskView.OfType<ApplicationWindow>().Select(window =>
                (window.Handle, (Func<IReadOnlyList<string>>)(() => TaskbarApps.KeysOf(window)))),
            TaskView, LaunchWatch.MoveTo, () => DateTime.UtcNow, _dispatcher);
        _explorerTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _explorerTimer.Tick += (_, _) =>
        {
            _explorerTimer.Stop();
            CheckExplorer();
        };
        _trayTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _trayTimer.Tick += (_, _) => CheckTrayHold();

        // A slider in the settings window changes a setting many times a second; the file is written once
        // the changes stop coming.
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _saveTimer.Tick += (_, _) => FlushEdits();
    }

    public HostMode Mode { get; }

    public ShellManager Shell { get; }

    public ICollectionView TaskView { get; }

    public PinStore Pins { get; } = new();

    public AppCatalog Apps { get; } = new();

    public WeatherService Weather { get; } = new();

    public NetworkWatcher Network { get; } = new();

    /// <summary>Looks for new versions of ClearStart. It waits a few minutes after the start before it asks.</summary>
    public UpdateService Updates { get; }

    /// <summary>The name the start menu shows above its list of places. The screenshot mode puts a made-up one here.</summary>
    public string UserName { get; set; } = Environment.UserName;

    public int BarCount => _bars.Count;

    public bool HasRenderedBars { get; private set; }

    /// <summary>
    /// Opens an app from a monitor's taskbar or start menu so that it shows on that monitor: Windows is asked to open
    /// it there, and for half a minute its new windows that open on another monitor are moved there, as is a window of it
    /// that was open already if the app brings that to the front instead (see <see cref="LaunchWatch"/>). With that
    /// switched off (<see cref="TaskbarSettings.OpenOnClickedMonitor"/>) it opens wherever Windows and the app put it.
    /// The self-test watches for nothing.
    /// </summary>
    /// <param name="appKeys">What tells the app's windows apart, as the taskbar groups them.</param>
    /// <param name="open">Opens the app on the monitor it is given, or where Windows chooses when that is zero; false
    /// when it did not open.</param>
    /// <param name="closesMenu">The start menu closes after this, and Windows gives the focus back to the window that was
    /// in front: that one coming to the front is not the app bringing it up.</param>
    public bool OpenOn(IntPtr monitor, string name, IEnumerable<string> appKeys, Func<IntPtr, bool> open,
        bool closesMenu = false)
    {
        if (!Settings.Current.Taskbar.OpenOnClickedMonitor) monitor = IntPtr.Zero;
        LaunchWatch.Opening? opening = null;
        if (Mode != HostMode.SelfTest && !_disposed)
        {
            IntPtr focusBack = closesMenu && monitor != IntPtr.Zero
                ? LaunchWatch.Highest(TaskView.OfType<ApplicationWindow>().Select(window => window.Handle))
                : IntPtr.Zero;
            opening = _launchWatch.Watch(name, appKeys, monitor, focusBack);
        }
        bool opened = open(monitor);
        if (!opened) _launchWatch.Drop(opening);
        return opened;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        if (Mode == HostMode.Live)
        {
            // Normally running already: the program starts it before anything else loads. It keeps the Windows
            // taskbar hidden from now until ClearStart closes, on a thread of its own.
            TaskbarGuard.Start();
            TaskbarEdge.BeforeRestart = BeforeExplorerRestart;
            TaskbarEdge.AfterMove = AfterTaskbarMove;
            // What is put back later is early startup as it is now. It waits for the startup lock, so off this thread.
            ThreadPool.QueueUserWorkItem(_ => EarlyStartup.NoteAtStart());
            // Which edge each Windows taskbar is docked to. A hidden taskbar still has its place on the screen.
            long step = StartTiming.BeginStep();
            FindWindowsTaskbars();
            StartTiming.EndStep("Windows taskbar positions", step);
        }

        _explorerTaskbar = ExplorerTaskbar.FindPrimary();
        WatchExplorer(_explorerTaskbar);
        RebuildBars();
        StartMinimizeTarget();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Settings.Changed += OnSettingsChanged;
        UpdateWinKeyHook();

        Log.Info($"Started in {Mode} mode with {_bars.Count} taskbar(s)");

        // The bars are on screen and docked by then. An Explorer restart held back while ClearStart starts may go
        // ahead, and the rest of the start-up is held until the bars' pinned icons have come in.
        WhenDocked(() =>
        {
            if (Mode == HostMode.Live) TaskbarEdge.StartedUp();
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => AfterPinsAppear(StartDeferredServices)));
        });
    }

    /// <summary>Runs the action once the bars being opened are docked, or now when none are waiting.</summary>
    private void WhenDocked(Action action)
    {
        if (_docking) _afterDocking.Add(action);
        else action();
    }

    // The longest the rest of the start-up waits for the pinned icons: the two seconds the icons themselves wait for a
    // slow one, and the animation.
    private static readonly TimeSpan PinsAppearLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Runs <paramref name="then"/> once the first bars' pinned icons have come in. Their animation is drawn by this
    /// thread, and work started beside it makes it stutter. So what the bars do not need in order to appear waits for
    /// it: well under a second as a rule, and never longer than <see cref="PinsAppearLimit"/>. With the animation
    /// turned off there is nothing to wait for.
    /// </summary>
    private void AfterPinsAppear(Action then)
    {
        if (!_bars.Any(bar => bar.PinsAppearing))
        {
            then();
            return;
        }

        var waited = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (!_disposed && waited.Elapsed < PinsAppearLimit && _bars.Any(bar => bar.PinsAppearing)) return;
            timer.Stop();
            then();
        };
        timer.Start();
    }

    // A click answered this much later is one somebody notices.
    private static readonly TimeSpan WorthALine = TimeSpan.FromMilliseconds(300);

    /// <summary>Everything the bars do not need in order to appear, started once they are on screen.</summary>
    private void StartDeferredServices()
    {
        if (_disposed) return;
        // From here on: starting has waits of its own, which the lines above this one in the log time already.
        if (Mode != HostMode.SelfTest) _uiWatch = new UiWatch(_dispatcher, WorthALine);
        // Connection discovery can be slow at sign-in. The views follow Network.Changed when it finishes.
        Network.Start();
        if (Mode == HostMode.Live)
        {
            // Not in front of an Explorer that is still starting (see HoldTray): at sign-in ClearStart is quicker.
            if (TaskbarEdge.Moving) HoldTray("The Windows taskbar is about to move to the bottom");
            // No Explorer taskbar to wait for (Explorer is not running, or did not come up in time): start it now.
            else if (_explorerTaskbar == IntPtr.Zero || ExplorerTaskbar.HasSettled(_explorerTaskbar)) StartTray();
            else HoldTray("Explorer started moments ago");
        }
        Weather.Start();
        Updates.Start();

        // Once the bars have nothing else to do. Opening the start menu before then loads it on the spot.
        _dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (_disposed) return;
            Apps.Load();
            Log.Info($"App list read ({Apps.Apps.Count} apps so far), {StartTiming.Describe()}");
            PrepareStartMenuWhenIdle();
            FollowWindowsStartPins();
        }));
        if (Mode == HostMode.Live)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                // Off this thread: it asks Task Scheduler, which can take a moment.
                if (!_disposed) ThreadPool.QueueUserWorkItem(_ => AutoStart.MoveToTask());
            }));
        }
    }

    /// <summary>
    /// Starts hosting the tray. That tells every app a new taskbar is here, and each one answers by handing
    /// over its icon, giving up after about four seconds. So it waits until the bars are up and this thread
    /// is free to answer: started while they are still being built, it loses most of the icons for good.
    /// </summary>
    private void StartTray()
    {
        if (_disposed || _trayStarted || Shell.NotificationArea is not { } area) return;
        _trayStarted = true;
        try
        {
            area.Initialize();
            if (area.IsFailed)
            {
                Log.Warn("The tray could not be started; the bars will have no tray icons");
                return;
            }

            // The tray's two lists, without the icons that do not belong in it.
            area.PinnedIcons.Filter = item => item is NotifyIcon { IsPinned: true } icon && BelongsInTray(icon);
            area.UnpinnedIcons.Filter = item => item is NotifyIcon { IsPinned: false } icon && BelongsInTray(icon);

            // The tray's own window exists only now: say again where the main bar is.
            foreach (var bar in _bars) bar.ReportTrayPosition();
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the tray", ex);
            return;
        }

        // How many apps answered, for the log: the number to look at when icons are missing.
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(10),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_disposed) return;
            int shown = area.TrayIcons.Count(BelongsInTray);
            int onBar = area.TrayIcons.Count(icon => icon.IsPinned && BelongsInTray(icon));
            int leftOut = area.TrayIcons.Count(icon => !icon.IsHidden && !BelongsInTray(icon));
            Log.Info($"Tray icons: {shown}, {onBar} of them on the taskbar"
                + (leftOut > 0 ? $"; {leftOut} of Windows' own left out" : ""));
            // Not one app answered: they handed their icons to Explorer's tray, which was first in line then. Not while
            // ClearStart's tray waits behind Explorer's: it asks them once it is back in front.
            if (!area.TrayIcons.Any() && !_trayHeld)
            {
                Log.Info(ExplorerTaskbar.AskForTrayIcons()
                    ? "No app handed its tray icon to ClearStart; asked them all again"
                    : "No app handed its tray icon to ClearStart, and Explorer's tray stays in front of it");
            }
        };
        timer.Start();
    }

    /// <summary>
    /// Puts ClearStart's tray behind Explorer's until Explorer has settled, or keeps it from starting until then:
    /// Explorer does not work fully if it starts while ClearStart's tray is in front (see <see cref="TrayStandby"/>).
    /// Explorer's taskbar stays hidden; only the two trays' order changes. Meanwhile the apps hand their icons to
    /// Explorer's tray, and they are asked for them again once ClearStart's is back in front.
    /// </summary>
    private void HoldTray(string reason)
    {
        if (_disposed || Mode != HostMode.Live) return;
        TaskbarGuard.KeepInFront = true;
        if (!_trayHeld)
        {
            _trayHeld = true;
            if (_trayStarted && Shell.NotificationArea is { } area) TrayStandby.StepBack(area);
            Log.Info($"{reason}; ClearStart's tray waits behind Explorer's until Explorer has settled");
        }
        _trayTimer.Start();
    }

    /// <summary>Once Explorer has settled, starts ClearStart's tray, or puts it in front again and asks for the icons.</summary>
    private void CheckTrayHold()
    {
        if (_disposed)
        {
            _trayTimer.Stop();
            return;
        }
        IntPtr taskbar = ExplorerTaskbar.FindPrimary();
        // Watched from the moment it is up, so an Explorer that closes again before it settles is noticed too.
        WatchExplorer(taskbar);
        // Not while Explorer is about to start again, its taskbar moved to the bottom.
        if (TaskbarEdge.Moving || !ExplorerTaskbar.HasSettled(taskbar)) return;

        _trayTimer.Stop();
        _trayHeld = false;
        TaskbarGuard.KeepInFront = false;
        // Windows starting Explorer again can turn early startup off behind ClearStart's back (see EarlyStartup). Off
        // this thread: turning it back on asks Task Scheduler, which can take a moment.
        ThreadPool.QueueUserWorkItem(_ => EarlyStartup.PutBackIfDropped());
        if (!_trayStarted)
        {
            StartTray();
            return;
        }
        if (Shell.NotificationArea is not { } area || !TrayStandby.StepForward(area)) return;
        Log.Info(ExplorerTaskbar.AskForTrayIcons()
            ? "Explorer has settled; ClearStart's tray is in front again and asked the apps for their icons"
            : "Explorer has settled, but its tray stays in front of ClearStart's");
    }

    /// <summary>Watches the Explorer that owns <paramref name="taskbar"/>, so the tray can step back the moment it closes.</summary>
    private void WatchExplorer(IntPtr taskbar)
    {
        if (Mode != HostMode.Live || taskbar == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(taskbar, out uint pid);
        if (pid == 0 || pid == _explorerProcessId) return;
        StopWatchingExplorer();
        _explorerProcessId = pid;
        try
        {
            var shell = Process.GetProcessById((int)pid);
            _explorerProcess = shell;
            shell.Exited += OnExplorerExited;
            // Raises Exited at once if it has closed already.
            shell.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot watch Explorer for closing: " + ex.Message);
        }
    }

    private void StopWatchingExplorer()
    {
        if (_explorerProcess is { } shell)
        {
            shell.Exited -= OnExplorerExited;
            shell.Dispose();
        }
        _explorerProcess = null;
        _explorerProcessId = 0;
    }

    /// <summary>
    /// Explorer closed: it crashed, was ended, or is being restarted, and starts again in a moment. Runs on a pool
    /// thread.
    /// </summary>
    private void OnExplorerExited(object? sender, EventArgs e)
    {
        if (_disposed) return;
        // Straight away, from this thread: the guard must not put the new Explorer's taskbar behind ClearStart's tray,
        // even while the window thread is busy.
        TaskbarGuard.KeepInFront = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => HoldTray("Explorer closed")));
    }

    /// <summary>
    /// ClearStart is about to close Explorer and start it again, to move its taskbar to the bottom (see
    /// <see cref="TaskbarEdge"/>): ClearStart's tray steps back first. Runs on the restarting thread, and waits for the
    /// window thread a few seconds at most. False if the tray has not stepped back, or ClearStart is closing (which
    /// puts the taskbar back itself): Explorer is not to be restarted then.
    /// </summary>
    private bool BeforeExplorerRestart()
    {
        if (_disposed) return false;
        TaskbarGuard.KeepInFront = true;
        bool held = false;
        try
        {
            _dispatcher.Invoke(() =>
            {
                HoldTray("Explorer is starting again with its taskbar on the bottom");
                held = _trayHeld && !_disposed;
            }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            Log.Warn("Could not move ClearStart's tray out of Explorer's way: " + ex.Message);
        }
        return held;
    }

    /// <summary>
    /// Explorer has moved its taskbar to the bottom while it runs, where it is auto-hidden (see
    /// <see cref="TaskbarEdge"/>): the strip it kept on its old edge is free, and the bars are docked again to take it.
    /// Runs on a background thread.
    /// </summary>
    private void AfterTaskbarMove()
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (_disposed) return;
            Log.Info($"The Windows taskbar moved to the bottom; docking {_bars.Count} taskbar(s) again");
            foreach (var bar in _bars)
            {
                bar.DockAgain();
            }
            _roomWatch.Watch();
        }));
    }

    // Windows' own volume and network icons.
    private static readonly Guid[] WindowsOwnIcons =
    {
        new(NotificationArea.VOLUME_GUID),
        new(NotificationArea.NETWORK_GUID),
    };

    /// <summary>
    /// False for an icon its app has hidden, and for Windows' own volume and network icons while the
    /// network and volume button is on the bars: that button does their job already.
    /// </summary>
    private static bool BelongsInTray(NotifyIcon icon) =>
        !icon.IsHidden
        && !(Settings.Current.Taskbar.ShowQuickSettingsButton && Array.IndexOf(WindowsOwnIcons, icon.GUID) >= 0);

    /// <summary>Looks again at which icons belong in the tray, after a setting it goes by may have changed.</summary>
    private void RefreshTrayLists()
    {
        if (Shell.NotificationArea is not { } area) return;
        area.PinnedIcons?.Refresh();
        area.UnpinnedIcons?.Refresh();
    }

    // ------------------------------------------------------------------ start menu

    /// <summary>All bars accompany the start menu, including bars behind fullscreen windows.</summary>
    internal void SetStartMenuVisible(bool visible)
    {
        foreach (var bar in _bars) bar.SetStartMenuVisible(visible);
    }

    /// <summary>
    /// Gets the start menu ready before it is first asked for (see <see cref="StartMenuWindow.Prepare"/>), once this
    /// thread has nothing else to do. In two steps, so a click on a bar in between is not kept waiting for both.
    /// A menu opened before then is made on the spot, as it always was.
    /// </summary>
    private void PrepareStartMenuWhenIdle()
    {
        if (Mode != HostMode.Live) return;
        _dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            // A menu made before the app list could be read would keep its empty stand-in. The first opening reads
            // the list again and makes the menu from that.
            if (_disposed || _startMenu != null || !Apps.Loaded) return;
            // Reads the pins from the settings and asks the shell for each one.
            _ = Pins.Start;
            _dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => PrepareStartMenu()));
        }));
    }

    // How long the settings and the bars have to be left alone before the menu is made again.
    private static readonly TimeSpan MenuAfterSettings = TimeSpan.FromSeconds(2);
    private DispatcherTimer? _menuAfterSettings;

    /// <summary>
    /// Closes the start menu because what it was made from has changed (the settings, the bars), so that the next
    /// one is made new. It is made again ahead of its next opening, but not on every step of a slider being dragged
    /// in the settings window: once things have been left alone for a moment.
    /// </summary>
    private void RenewStartMenu()
    {
        CloseStartMenu();
        if (Mode != HostMode.Live) return;
        if (_menuAfterSettings == null)
        {
            _menuAfterSettings = new DispatcherTimer(DispatcherPriority.ContextIdle, _dispatcher) { Interval = MenuAfterSettings };
            _menuAfterSettings.Tick += (_, _) =>
            {
                _menuAfterSettings.Stop();
                PrepareStartMenuWhenIdle();
            };
        }
        _menuAfterSettings.Stop();
        _menuAfterSettings.Start();
    }

    /// <summary>Makes the start menu's window and its contents without showing it. False if that failed.</summary>
    internal bool PrepareStartMenu()
    {
        if (_disposed || _startMenu != null) return false;
        long started = StartTiming.BeginStep();
        try
        {
            _startMenu = new StartMenuWindow(this);
            _startMenu.Prepare();
            Log.Info($"Start menu ready before its first use ({_startMenu.PinTilesMade} pinned tiles), " +
                $"{System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            return true;
        }
        catch (Exception ex)
        {
            // The first opening makes a fresh one.
            Log.Warn("Could not get the start menu ready ahead of its first use: " + ex.Message);
            CloseStartMenu();
            return false;
        }
    }

    /// <summary>How many pinned tiles the start menu has made; -1 while there is no menu (for the self-test).</summary>
    internal int StartMenuTilesMade => _startMenu?.PinTilesMade ?? -1;

    /// <summary>True while the start menu is on screen.</summary>
    internal bool StartMenuShown => _startMenu?.IsVisible == true;

    /// <param name="monitor">Monitor to open on; zero = the one the mouse is on.</param>
    public void ToggleStartMenu(IntPtr monitor)
    {
        try
        {
            if (_disposed) return;
            HidePreview();
            if (monitor == IntPtr.Zero) monitor = Native.MonitorFromCursor();
            if (_startMenu is { IsClosed: true }) _startMenu = null;
            // Normally both are there by now (see PrepareStartMenuWhenIdle); opened in the first moments, the app list
            // is loaded and the menu made here.
            Apps.Load();
            _startMenu ??= new StartMenuWindow(this);
            _startMenu.Toggle(monitor);
        }
        catch (Exception ex)
        {
            Log.Error("Could not toggle the start menu", ex);
            // Start over with a fresh window next time.
            try { _startMenu?.Close(); } catch { /* already broken */ }
            _startMenu = null;
        }
    }

    // ------------------------------------------------------------------ window previews

    /// <summary>The mouse came to rest on a running app's button: open its window previews after a moment.</summary>
    public void HoverPreview(AppButton app, PreviewAnchor anchor) => WithPreviews(p => p.Hover(app, anchor), create: true);

    /// <summary>The mouse left the button, or pressed it, before the previews opened.</summary>
    public void CancelPreviewHover() => WithPreviews(p => p.CancelHover(), create: false);

    /// <summary>Open an app's window previews now.</summary>
    public void ShowPreview(AppButton app, PreviewAnchor anchor) => WithPreviews(p => p.ShowNow(app, anchor), create: true);

    public void HidePreview() => WithPreviews(p => p.HidePreview(), create: false);

    /// <summary>The app whose window previews are showing right now, if any.</summary>
    public AppButton? PreviewedApp => _previews is { IsClosed: false } previews ? previews.ShownApp : null;

    private void WithPreviews(Action<ThumbnailWindow> action, bool create)
    {
        try
        {
            if (_disposed) return;
            if (_previews is { IsClosed: true }) _previews = null;
            if (_previews == null)
            {
                // The self-test draws its pictures off-screen and must never put a popup on the desktop.
                if (!create || Mode == HostMode.SelfTest) return;
                _previews = new ThumbnailWindow();
            }
            action(_previews);
        }
        catch (Exception ex)
        {
            Log.Error("Window previews failed", ex);
            // Start over with a fresh popup next time.
            try { _previews?.Close(); } catch { /* already broken */ }
            _previews = null;
        }
    }

    private void ClosePreviews()
    {
        try
        {
            _previews?.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close the window previews", ex);
        }
        _previews = null;
    }

    /// <summary>
    /// The Windows key is watched by ClearStart's own hook, or, where there is one, by the helper that Windows also
    /// calls over apps running as administrator (<see cref="WinKeyHelper"/>). The own hook comes first and stays
    /// until the helper says that it is watching; it comes back if the helper stops.
    /// </summary>
    private void UpdateWinKeyHook()
    {
        bool want = Mode == HostMode.Live && Settings.Current.StartMenu.TakeOverWinKey;
        if (!want)
        {
            if (_winKey == null && _winKeyHelper == null) return;
            StopWinKey();
            Log.Info("Win key hook removed");
            return;
        }

        if (_winKey == null && _winKeyHelper is not { Watching: true })
        {
            _winKey = new WinKeyHook(() => _dispatcher.InvokeAsync(() => ToggleStartMenu(IntPtr.Zero)));
            if (_winKey.Start())
            {
                Log.Info("Win key hook installed");
            }
        }
        if (_winKeyHelper != null || _winKeyHelperGone || WinKeyHelper.Find() is not { } path) return;

        WinKeyHelper? helper = null;
        helper = new WinKeyHelper(
            onTap: () => ToggleStartMenu(IntPtr.Zero),
            onWatching: () =>
            {
                if (_winKeyHelper != helper) return;
                _winKey?.Dispose();
                _winKey = null;
                Log.Info("The Windows key is now watched by " + WinKeyHelper.FileName + ", over apps running as administrator too");
            },
            onGone: () =>
            {
                if (_winKeyHelper != helper) return;
                _winKeyHelper = null;
                _winKeyHelperGone = true;
                // Not from inside one of its own messages.
                _dispatcher.BeginInvoke(() => helper?.Dispose());
                if (!_disposed) UpdateWinKeyHook();
            });
        _winKeyHelper = helper;
        try
        {
            helper.Start(path);
            Log.Info("Starting " + path + " to watch the Windows key");
        }
        catch (Exception ex)
        {
            Log.Warn("The Windows-key helper is not used: " + ex.Message);
            _winKeyHelper = null;
            _winKeyHelperGone = true;
            helper.Dispose();
        }
    }

    private void StopWinKey()
    {
        // The helper first: Dispose waits a moment for its hook to be gone.
        _winKeyHelper?.Dispose();
        _winKeyHelper = null;
        _winKey?.Dispose();
        _winKey = null;
    }

    // ------------------------------------------------------------------ taskbars and screens

    /// <summary>
    /// Called whenever something about the displays may have changed. Changes arrive in bursts
    /// (a monitor waking up can fire a dozen notifications), so wait for them to settle first.
    /// </summary>
    public void QueueScreenCheck()
    {
        if (_disposed) return;
        _screenTimer.Stop();
        _screenTimer.Start();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(QueueScreenCheck);

    /// <summary>
    /// Windows changed the area a monitor leaves to the desktop (a bar saw the announcement). Looked at once the bar
    /// has answered it: Explorer can be the one announcing, and docking a bar asks Explorer.
    /// </summary>
    public void OnWorkAreaChanged()
    {
        if (_disposed || !_started) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_disposed) _roomWatch.WorkAreaChanged();
        }));
    }

    /// <summary>
    /// A "taskbar created" announcement reached a bar. Explorer sends it when it has started again, and then knows
    /// nothing of the bars the old Explorer made room for: windows go under them until they are docked again.
    /// ClearStart and its tray send the same announcement, so this only looks, once they stop coming, whether
    /// Explorer's taskbar is a new one.
    /// </summary>
    public void OnTaskbarCreated()
    {
        if (_disposed || !_started) return;
        _explorerTimer.Stop();
        _explorerTimer.Start();
    }

    private void CheckExplorer()
    {
        if (_disposed) return;
        try
        {
            IntPtr taskbar = ExplorerTaskbar.FindPrimary();
            if (taskbar == IntPtr.Zero || taskbar == _explorerTaskbar) return;
            _explorerTaskbar = taskbar;
            WatchExplorer(taskbar);
            Log.Info($"Explorer has a new taskbar (it started again); docking {_bars.Count} taskbar(s) again");
            foreach (var bar in _bars)
            {
                bar.DockAgain();
            }
            _roomWatch.Watch();
            // The new Explorer answers where the windows' buttons are, for its own hidden taskbar: ClearStart's
            // answer goes behind it again.
            _minimizeTarget?.AnswerLast();
            // The apps handed their icons to Explorer's tray as it started. They are asked for them again once it has
            // settled; closing was normally noticed already, and the tray is behind Explorer's.
            if (!ExplorerTaskbar.HasSettled(taskbar))
            {
                HoldTray("Explorer started again");
            }
            else if (_trayStarted && !_trayHeld && !ExplorerTaskbar.AskForTrayIcons())
            {
                Log.Warn("Explorer's tray is in front of ClearStart's, so the apps hand their icons to Explorer");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not dock the taskbars again after Explorer started", ex);
        }
    }

    /// <summary>
    /// The displays, where they are, and which monitor is on each: a change in any of them means the bars are
    /// planned again. Which monitor is on which display is read again here, as Windows can number them another
    /// way whenever they come and go.
    /// </summary>
    private static string ScreenSignature()
    {
        try
        {
            MonitorIds.Refresh();
            return string.Join("|", AppBarScreen.FromAllScreens()
                .Select(s => $"{s.DeviceName}:{s.Bounds.X},{s.Bounds.Y},{s.Bounds.Width},{s.Bounds.Height}:{s.Primary}:" +
                    MonitorIds.For(s.DeviceName)));
        }
        catch (Exception ex)
        {
            Log.Warn("Could not enumerate screens: " + ex.Message);
            return "";
        }
    }

    private void CheckScreens()
    {
        if (_disposed || !_started) return;
        using var step = UiStep.Begin("checking the screens");
        try
        {
            string signature = ScreenSignature();
            if (signature != _screenSignature || _bars.Count != ExpectedBarCount())
            {
                Log.Info("Display layout changed; rebuilding taskbars");
                RebuildBars();
            }
            else
            {
                // The same displays in the same places. Monitors that wake from sleep come back like this, under new
                // handles and sometimes with all of their area given to the desktop again. Both are put right with
                // the bars left open: reopening them would make them flash, and the Windows taskbar with them.
                if (RefreshMonitorHandles())
                {
                    // A waking monitor can still be reset after its notifications have settled: look once more.
                    _wakeTimer.Stop();
                    _wakeTimer.Start();
                }
                // Every bar is docked again at once, at its size for the monitor's scaling now, which can have changed
                // with nothing else; then watched while the monitors settle.
                foreach (var bar in _bars)
                {
                    bar.Redock();
                }
                _roomWatch.Watch();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Screen check failed", ex);
            RetryRebuildLater();
        }
    }

    /// <summary>
    /// Gives each bar the handle its monitor has now. Windows hands out new ones to monitors that wake from sleep,
    /// and the bars find their monitor by its handle to place the start menu and the hidden icons, and to tell
    /// which windows are theirs.
    /// </summary>
    /// <returns>True if any bar's monitor had a new handle.</returns>
    private bool RefreshMonitorHandles()
    {
        var screens = AppBarScreen.FromAllScreens();
        bool changed = false;
        foreach (var bar in _bars)
        {
            var screen = screens.FirstOrDefault(s => SameDevice(s.DeviceName, bar.Device));
            if (screen == null || screen.HMonitor == IntPtr.Zero || screen.HMonitor == bar.Monitor) continue;
            bar.UseScreen(screen);
            changed = true;
        }
        if (!changed) return false;

        Log.Info("The monitors came back under new handles; the taskbars take them");
        // The main bar lists the windows of the monitors that have no bar, which it tells by their handles. With the
        // layout the same, the monitors meant to have a bar are the ones that have one.
        _barMonitors.Clear();
        foreach (var bar in _bars)
        {
            _barMonitors.Add(bar.Monitor);
        }
        foreach (var bar in _bars)
        {
            bar.RefreshApps();
        }
        return true;
    }

    private static int ExpectedBarCount()
    {
        try
        {
            return ScreensWithBars(AppBarScreen.FromAllScreens(), Settings.Current.Taskbar).Count;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// The monitors that get a bar, in the order Windows lists them. If the settings ask for none at all,
    /// the main display keeps its bar: with no bar anywhere there would be no way back to the settings.
    /// </summary>
    internal static List<AppBarScreen> ScreensWithBars(IEnumerable<AppBarScreen> screens, TaskbarSettings taskbar)
    {
        var all = screens.ToList();
        var wanted = all.Where(s => taskbar.WantsBarOn(s.DeviceName, s.Primary)).ToList();
        if (wanted.Count == 0)
        {
            var keep = all.FirstOrDefault(s => s.Primary) ?? all.FirstOrDefault();
            if (keep != null) wanted.Add(keep);
        }
        return wanted;
    }

    /// <summary>Works out which monitors get a bar and which of those bars is the main one.</summary>
    private List<AppBarScreen> PlanBars()
    {
        var screens = AppBarScreen.FromAllScreens();
        var taskbar = Settings.Current.Taskbar;
        // Once: settings kept under a display's number, as older versions kept them, go to the monitor on that
        // display now, and are kept by monitor from then on. The monitors are read again first: this cannot be
        // undone, so it goes by the displays as they are now.
        if (!taskbar.MonitorsKeptByMonitor) MonitorIds.Refresh();
        if (taskbar.KeepMonitorsByMonitor(screens.Select(s => s.DeviceName)))
        {
            Log.Info("Per-monitor taskbar settings are now kept with each monitor, not with its display number");
            // Saved so it is done once, but not over a file that could not be read: those are only the defaults.
            if (!Settings.ReadFailed) SaveSettings();
        }
        var wanted = ScreensWithBars(screens, taskbar);
        _mainDevice = (wanted.FirstOrDefault(s => s.Primary) ?? wanted.FirstOrDefault())?.DeviceName;
        _barMonitors.Clear();
        foreach (var screen in wanted) _barMonitors.Add(screen.HMonitor);
        return wanted;
    }

    /// <summary>
    /// The main bar is the main display's, or the first one there is when that display has none. It is the
    /// one that carries the tray, clock and weather when those are not on every bar, and it lists the
    /// windows of the displays that have no bar of their own.
    /// </summary>
    public bool IsMainBar(AppBarScreen screen) =>
        _mainDevice == null ? screen.Primary : SameDevice(screen.DeviceName, _mainDevice);

    /// <summary>False for a monitor that has been left without a bar. (True for all before any bars are planned.)</summary>
    public bool HasBarOn(IntPtr monitor) => _barMonitors.Count == 0 || _barMonitors.Contains(monitor);

    /// <summary>The connected displays whose bar the user has hidden.</summary>
    public IReadOnlyList<string> HiddenBars()
    {
        try
        {
            var taskbar = Settings.Current.Taskbar;
            return AppBarScreen.FromAllScreens()
                .Where(s => taskbar.HiddenOn(s.DeviceName) && !HasBarOn(s.HMonitor))
                .Select(s => s.DeviceName)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list the hidden taskbars: " + ex.Message);
            return Array.Empty<string>();
        }
    }

    /// <summary>True when some other display would still have a bar with this one's hidden.</summary>
    public bool CanHideBar(string device)
    {
        try
        {
            var taskbar = Settings.Current.Taskbar;
            return AppBarScreen.FromAllScreens()
                .Any(s => !SameDevice(s.DeviceName, device) && taskbar.WantsBarOn(s.DeviceName, s.Primary));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Takes the bar off one display, or puts it back, and remembers the choice.</summary>
    public void SetBarHidden(string device, bool hidden)
    {
        var taskbar = Settings.Current.Taskbar;
        if (taskbar.HiddenOn(device) == hidden) return;
        if (hidden && !CanHideBar(device))
        {
            Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(device)} stays: it is the only one");
            return;
        }

        taskbar.EnsureMonitor(device).Hidden = hidden ? true : null;
        SaveSettings();
        Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(device)}: {(hidden ? "hidden" : "shown again")}");
        _dispatcher.BeginInvoke(new Action(SyncBars));
    }

    /// <summary>
    /// Closes the bars of displays that should no longer have one and opens the missing ones, leaving the
    /// rest alone. If a different bar becomes the main one, they are all reopened: what a bar carries
    /// (tray, clock, weather) is decided when it is made.
    /// </summary>
    private void SyncBars()
    {
        if (_disposed || !_started) return;
        RenewStartMenu();
        try
        {
            string? mainBefore = _mainDevice;
            var wanted = PlanBars();
            if (SameDevice(mainBefore, _mainDevice))
            {
                foreach (var bar in _bars.Where(b => !wanted.Any(s => SameDevice(s.DeviceName, b.Device))).ToList())
                {
                    _bars.Remove(bar);
                    CloseBar(bar);
                }

                if (Mode != HostMode.Live) FindWindowsTaskbars();
                for (int i = 0; i < wanted.Count; i++)
                {
                    var screen = wanted[i];
                    if (_bars.Any(b => SameDevice(b.Device, screen.DeviceName))) continue;
                    _bars.Insert(Math.Min(i, _bars.Count), OpenBar(screen));
                }

                // The main bar lists the windows of displays without a bar, and that set has just changed.
                foreach (var bar in _bars) bar.RefreshApps();
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not show or hide a taskbar", ex);
        }
        RebuildBars();
    }

    /// <summary>
    /// Notes which edge of each monitor the Windows taskbar is on. While it is visible (preview) the
    /// answer is refreshed every time; once we have hidden it, only monitors not seen before are added.
    /// </summary>
    private void FindWindowsTaskbars()
    {
        try
        {
            foreach (var screen in AppBarScreen.FromAllScreens())
            {
                if (Mode == HostMode.Live && _started && _windowsEdges.ContainsKey(screen.DeviceName)) continue;

                var bounds = screen.Bounds;
                var edge = ExplorerTaskbar.EdgeOn(new Native.RECT
                {
                    Left = bounds.Left,
                    Top = bounds.Top,
                    Right = bounds.Right,
                    Bottom = bounds.Bottom,
                });
                if (edge != null) _windowsEdges[screen.DeviceName] = edge.Value;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not look up the Windows taskbar positions: " + ex.Message);
        }
    }

    /// <summary>The edge a monitor's bar goes on: the user's choice, or else where the Windows taskbar is.</summary>
    private AppBarEdge ResolveEdge(string device)
    {
        var edge = Settings.Current.Taskbar.EdgeFor(device);
        if (edge == BarEdge.Auto)
        {
            edge = _windowsEdges.TryGetValue(device, out var found) ? found : BarEdge.Bottom;
        }
        return edge switch
        {
            BarEdge.Top => AppBarEdge.Top,
            BarEdge.Left => AppBarEdge.Left,
            BarEdge.Right => AppBarEdge.Right,
            _ => AppBarEdge.Bottom,
        };
    }

    /// <summary>Where a monitor's bar would be docked right now (for the self-test report).</summary>
    public AppBarEdge PlannedEdge(string device)
    {
        if (_windowsEdges.Count == 0) FindWindowsTaskbars();
        return ResolveEdge(device);
    }

    private static bool IsSideBar(AppBarEdge edge) => edge is AppBarEdge.Left or AppBarEdge.Right;

    /// <param name="dockLater">The bar is only placed on its edge, and docked by <see cref="TaskbarWindow.Dock"/>.</param>
    private TaskbarWindow OpenBar(AppBarScreen screen, bool dockLater = false)
    {
        var edge = ResolveEdge(screen.DeviceName);
        double size = Settings.Current.Taskbar.SizeFor(screen.DeviceName, IsSideBar(edge));
        long step = StartTiming.BeginStep();
        var bar = new TaskbarWindow(this, screen, edge, size, dockLater);
        StartTiming.EndStep($"{TaskbarSettings.MonitorKey(screen.DeviceName)} build content", step);
        step = StartTiming.BeginStep();
        bar.Show();
        StartTiming.EndStep($"{TaskbarSettings.MonitorKey(screen.DeviceName)} {(dockLater ? "show" : "show and dock")}", step);
        bar.SetStartMenuVisible(_startMenu?.IsVisible == true);
        Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(screen.DeviceName)}: {edge} edge, {size} thick");
        return bar;
    }

    private void RebuildBars()
    {
        CloseBars();
        int build = ++_barsBuild;
        // An older build's docking stops now and leaves what waits for the bars to this one. When this one opens no bar,
        // or fails before its bars' docking is queued, that goes ahead at once instead of waiting for bars that never come.
        bool docking = false;
        try
        {
            long step = StartTiming.BeginStep();
            FindWindowsTaskbars();
            RefreshTrayLists();

            _screenSignature = ScreenSignature();
            var plan = PlanBars();
            StartTiming.EndStep("monitor and docking plan", step);
            int failures = 0;

            foreach (var screen in plan)
            {
                try
                {
                    _bars.Add(OpenBar(screen, dockLater: true));
                }
                catch (Exception ex)
                {
                    failures++;
                    Log.Error($"Could not open a taskbar on {screen.DeviceName}", ex);
                }
            }

            if (_bars.Count > 0)
            {
                // Docking waits on Explorer, which is slow while it is busy starting or moving windows out of the way,
                // and the bars are not drawn while it waits. So they are drawn first, and docked after, one at a time:
                // each in a step of its own, queued behind the drawing.
                _docking = true;
                var toDock = _bars.ToList();
                _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => DockNext(build, toDock, 0)));
                docking = true;
                if (!HasRenderedBars) WatchFirstFrame();
            }

            if (failures > 0 || _bars.Count == 0)
            {
                RetryRebuildLater();
            }
            else
            {
                _rebuildRetries = 0;
            }
        }
        finally
        {
            if (!docking) FinishDocking();
        }
    }

    private void DockNext(int build, List<TaskbarWindow> toDock, int next)
    {
        // The bars were closed and opened anew since: the new ones are docked instead.
        if (_disposed || build != _barsBuild) return;
        if (next == 0 && !HasRenderedBars) Log.Info($"Taskbars on screen, {StartTiming.Describe()}");
        var bar = toDock[next];
        try
        {
            bar.Dock();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not dock the taskbar on {TaskbarSettings.MonitorKey(bar.Device)}", ex);
        }

        if (next + 1 < toDock.Count)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => DockNext(build, toDock, next + 1)));
        }
        else
        {
            FinishDocking();
        }
    }

    private void FinishDocking()
    {
        _docking = false;
        if (_bars.Count > 0)
        {
            // On monitors that have just come back, Windows can still give a docked bar's area to the desktop afterwards.
            _roomWatch.Watch();
            if (!HasRenderedBars)
            {
                HasRenderedBars = true;
                Log.Info($"Taskbars docked, {StartTiming.Describe()}");
            }
            // A display can wake after the initial build failed. Every successful build signals; EarlySession acts once.
            if (Mode == HostMode.Live) EarlySession.BarsReady();
        }

        var waiting = _afterDocking.ToList();
        _afterDocking.Clear();
        foreach (var action in waiting)
        {
            action();
        }
    }

    /// <summary>
    /// Logs when WPF starts drawing the first bars, which splits the wait between the bars being built and their
    /// being on screen: the work before the first frame, and the frame itself.
    /// </summary>
    private void WatchFirstFrame()
    {
        if (_watchingFirstFrame) return;
        _watchingFirstFrame = true;
        EventHandler? onFrame = null;
        onFrame = (_, _) =>
        {
            System.Windows.Media.CompositionTarget.Rendering -= onFrame;
            Log.Info($"First frame of the bars is being drawn, {StartTiming.Describe()}");
        };
        System.Windows.Media.CompositionTarget.Rendering += onFrame;
    }

    /// <summary>A display that is still waking up can make a rebuild fail; try again shortly, a limited number of times.</summary>
    private void RetryRebuildLater()
    {
        if (_disposed || _rebuildRetries >= 10) return;
        _rebuildRetries++;
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_disposed) return;
            Log.Info($"Retrying taskbar rebuild (attempt {_rebuildRetries})");
            _screenSignature = "";
            CheckScreens();
        };
        timer.Start();
    }

    private void CloseBars()
    {
        foreach (var bar in _bars)
        {
            CloseBar(bar);
        }
        _bars.Clear();
    }

    private static void CloseBar(TaskbarWindow bar)
    {
        try
        {
            bar.AllowClose = true;
            bar.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close a taskbar", ex);
        }
    }

    /// <summary>
    /// Docks one monitor's bar again after its edge, thickness or Start button changed, leaving the others alone.
    /// The bar stays open: closing and reopening it is what made the Windows taskbar flash up during a move.
    /// </summary>
    private void ReplaceBar(string device)
    {
        if (_disposed) return;
        RenewStartMenu();
        try
        {
            int index = _bars.FindIndex(b => SameDevice(b.Device, device));
            var screen = AppBarScreen.FromAllScreens().FirstOrDefault(s => SameDevice(s.DeviceName, device));
            // A display without a bar (hidden, or not the main one when only that has a bar): the choice is
            // saved and waits there for the bar to come back.
            if (index < 0 && (screen == null || !HasBarOn(screen.HMonitor))) return;
            if (index >= 0 && screen != null)
            {
                if (Mode != HostMode.Live) FindWindowsTaskbars();
                var bar = _bars[index];
                var edge = ResolveEdge(screen.DeviceName);
                double size = Settings.Current.Taskbar.SizeFor(screen.DeviceName, IsSideBar(edge));
                try
                {
                    bar.MoveTo(edge, size);
                    Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(screen.DeviceName)}: {edge} edge, {size} thick");
                }
                catch (Exception ex)
                {
                    Log.Error("Could not move the taskbar in place; opening it again", ex);
                    _bars.RemoveAt(index);
                    CloseBar(bar);
                    _bars.Insert(index, OpenBar(screen));
                }
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not reopen the taskbar on {device}", ex);
        }
        RebuildBars();
    }

    private static bool SameDevice(string? a, string? b) =>
        string.Equals(TaskbarSettings.MonitorKey(a), TaskbarSettings.MonitorKey(b), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ what the bars ask for

    /// <summary>The name Windows gives a monitor ("\\.\DISPLAY1"), or null if no bar is on it.</summary>
    public string? DeviceOf(IntPtr monitor) => BarOn(monitor)?.Device;

    /// <summary>Which edge the bar on a monitor is docked to; the start menu opens next to it.</summary>
    public AppBarEdge BarEdgeOn(IntPtr monitor) => BarOn(monitor)?.Edge ?? AppBarEdge.Bottom;

    /// <summary>The bar on a monitor, or the main bar when that monitor has none of its own.</summary>
    private TaskbarWindow? BarOn(IntPtr monitor) =>
        _bars.FirstOrDefault(b => b.Monitor == monitor)
        ?? _bars.FirstOrDefault(b => SameDevice(b.Device, _mainDevice))
        ?? _bars.FirstOrDefault();

    /// <summary>
    /// From now on windows minimize towards their buttons on ClearStart's bars instead of towards the hidden Windows
    /// taskbar. Only while ClearStart stands in for that taskbar: beside it, the windows' buttons there are the ones
    /// in view.
    /// </summary>
    private void StartMinimizeTarget()
    {
        if (Mode != HostMode.Live || _minimizeTarget != null) return;
        try
        {
            _minimizeTarget = new MinimizeTarget(ButtonPlace);
            _minimizeTarget.AnswerLast();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start telling Windows where the windows' buttons are: " + ex.Message);
        }
    }

    /// <summary>
    /// Where a window's button is on the screen, or nothing for a window no bar lists. With every bar listing every
    /// window, several bars have a button for it: the bar on the window's own display comes first, then the main bar.
    /// </summary>
    internal Native.RECT? ButtonPlace(IntPtr window)
    {
        // For a minimized window this is the display it was on before.
        IntPtr monitor = Native.MonitorFromWindow(window, 2 /* MONITOR_DEFAULTTONEAREST */);
        var bars = _bars
            .OrderByDescending(b => b.Monitor == monitor)
            .ThenByDescending(b => SameDevice(b.Device, _mainDevice));
        foreach (var bar in bars)
        {
            if (bar.ButtonPlace(window) is { } place) return place;
        }
        return null;
    }

    /// <summary>Moves one monitor's bar to another edge and remembers the choice.</summary>
    public void MoveBar(string device, BarEdge edge)
    {
        var taskbar = Settings.Current.Taskbar;
        bool wasSideBar = IsSideBar(ResolveEdge(device));

        var monitor = taskbar.EnsureMonitor(device);
        monitor.Edge = edge == taskbar.Edge ? null : edge;
        // A thickness chosen for a bar that lies flat means nothing once it stands on its side.
        if (IsSideBar(ResolveEdge(device)) != wasSideBar) monitor.Size = null;

        SaveSettings();
        Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(device)} moved to: {edge}");
        _dispatcher.BeginInvoke(() => ReplaceBar(device));
    }

    /// <summary>Puts the Start button of one monitor's bar somewhere else.</summary>
    public void SetStartButton(string device, StartButtonPlacement placement)
    {
        var taskbar = Settings.Current.Taskbar;
        taskbar.EnsureMonitor(device).StartButton = placement == taskbar.StartButton ? null : placement;
        SaveSettings();
        _dispatcher.BeginInvoke(() => ReplaceBar(device));
    }

    /// <summary>Puts the Start button in the same place on every bar.</summary>
    public void SetStartButtonEverywhere(StartButtonPlacement placement)
    {
        var taskbar = Settings.Current.Taskbar;
        taskbar.StartButton = placement;
        foreach (var monitor in taskbar.Monitors.Values)
        {
            monitor.StartButton = null;
        }
        SaveSettings();
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            RenewStartMenu();
            RebuildBars();
        });
    }

    // ------------------------------------------------------------------ pinned apps, bar by bar
    //
    // "main" in these says whether the monitor's bar is the main one: the bar that keeps the pinned apps
    // when they are not on every bar.

    /// <summary>The pinned apps on every bar, or only on the main one.</summary>
    public void SetPinsOnAllBars(bool everyBar)
    {
        var taskbar = Settings.Current.Taskbar;
        taskbar.PinsOnAllMonitors = everyBar;
        // A bar that was told to show all or none goes by the new choice; one with pins chosen for it keeps them.
        foreach (var monitor in taskbar.Monitors.Values)
        {
            if (monitor.Pins != PinsShown.Chosen) monitor.Pins = null;
        }
        PinsShownChanged();
        Log.Info("Pinned apps: " + (everyBar ? "on every taskbar" : "on the main taskbar only"));
    }

    /// <summary>Chooses which of the pinned apps one monitor's bar shows.</summary>
    public void SetPinsShown(string device, bool main, PinsShown shown)
    {
        var taskbar = Settings.Current.Taskbar;
        var monitor = taskbar.EnsureMonitor(device);
        // The chosen ones start out as what the bar shows now, so nothing moves until one is switched on or off.
        if (shown == PinsShown.Chosen) monitor.ChosenPins ??= PinsShownOn(device, main);
        monitor.Pins = shown == taskbar.GeneralPins(main) ? null : shown;
        PinsShownChanged();
        Log.Info($"Pinned apps on {TaskbarSettings.MonitorKey(device)}: {shown}");
    }

    /// <summary>
    /// Puts one pinned app on a monitor's bar or takes it off. From then on that bar shows only the pinned
    /// apps chosen for it: the ones it showed before, with this one added or left out.
    /// </summary>
    public void ShowPinOn(string device, bool main, string pin, bool show)
    {
        var taskbar = Settings.Current.Taskbar;
        if (taskbar.ShowsPin(device, main, pin) == show) return;

        var chosen = PinsShownOn(device, main);
        chosen.RemoveAll(path => string.Equals(path, pin, StringComparison.OrdinalIgnoreCase));
        if (show) chosen.Add(pin);

        var monitor = taskbar.EnsureMonitor(device);
        monitor.ChosenPins = chosen;
        monitor.Pins = PinsShown.Chosen;
        PinsShownChanged();
    }

    /// <summary>Pins an app from one monitor's bar, and sees to it that this bar is one that shows the pin.</summary>
    public void PinToTaskbar(string device, bool main, string path)
    {
        Pins.PinToTaskbar(path);
        if (Pins.IsPinnedToTaskbar(path)) ShowPinOn(device, main, path, true);
    }

    /// <summary>The pinned apps a monitor's bar shows now, named the way the settings file names them.</summary>
    private List<string> PinsShownOn(string device, bool main)
    {
        var taskbar = Settings.Current.Taskbar;
        return Pins.Taskbar.Select(pin => pin.Path).Where(path => taskbar.ShowsPin(device, main, path)).ToList();
    }

    private void PinsShownChanged()
    {
        SaveSettings();
        foreach (var bar in _bars) bar.RefreshApps();
    }

    // ------------------------------------------------------------------ pinned tiles, monitor by monitor
    //
    // While startMenu.pinsPerMonitor is on, the start menu shows on each monitor the tiles chosen for it. A monitor
    // shows them all until one is switched off there. The menu works out which show each time it opens.

    /// <summary>The name Windows gives a monitor ("\\.\DISPLAY1"), whether a bar is on it or not.</summary>
    public string? MonitorName(IntPtr monitor) =>
        _bars.FirstOrDefault(bar => bar.Monitor == monitor)?.Device
        ?? AppBarScreen.FromAllScreens().FirstOrDefault(screen => screen.HMonitor == monitor)?.DeviceName;

    /// <summary>The pins whose tiles the start menu shows on a monitor; null when it shows all of them.</summary>
    public HashSet<string>? StartPinsShownOn(string? device)
    {
        if (!Settings.Current.StartMenu.PinsPerMonitor || string.IsNullOrEmpty(device)) return null;
        return Settings.Current.Taskbar.ForMonitor(device)?.StartPins is { } chosen
            ? new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase)
            : null;
    }

    /// <summary>
    /// Shows a pinned tile in the start menu on one monitor, or takes it off there; a folder goes with all its apps.
    /// From then on that monitor shows only the tiles chosen for it: the ones it showed, with this one added or left out.
    /// </summary>
    public void ShowStartTileOn(string? device, IStartTile tile, bool show)
    {
        if (string.IsNullOrEmpty(device)) return;
        var shown = StartPinsShownOn(device);
        var paths = new HashSet<string>(PinStore.PathsOf(tile), StringComparer.OrdinalIgnoreCase);
        // In the order they are pinned, as the settings file lists them.
        var chosen = Pins.StartPins.Select(pin => pin.Path)
            .Where(path => paths.Contains(path) ? show : shown == null || shown.Contains(path)).ToList();
        Settings.Current.Taskbar.EnsureMonitor(device).StartPins = chosen;
        SaveSettings();
        Log.Info($"Start menu on {TaskbarSettings.MonitorKey(device)}: {chosen.Count} pinned apps chosen");
    }

    /// <summary>The start menu shows every pinned tile on this monitor again, those pinned later too.</summary>
    public void ShowAllStartTilesOn(string? device)
    {
        if (string.IsNullOrEmpty(device) || Settings.Current.Taskbar.ForMonitor(device) is not { StartPins: not null } monitor) return;
        monitor.StartPins = null;
        SaveSettings();
        Log.Info($"Start menu on {TaskbarSettings.MonitorKey(device)}: every pinned app");
    }

    /// <summary>
    /// Switches choosing the start menu's tiles for each monitor on or off from the menu, as the settings page does; the
    /// settings window reads it again when it next comes forward. Each monitor gets back what was chosen for it before.
    /// <paramref name="startFromAllOn"/>, a monitor a tile was just chosen on while every monitor showed them all, starts
    /// from every tile instead, as it showed them.
    /// </summary>
    public void SetStartPinsPerMonitor(bool on, string? startFromAllOn = null)
    {
        var start = Settings.Current.StartMenu;
        if (start.PinsPerMonitor == on) return;
        start.PinsPerMonitor = on;
        if (on && !string.IsNullOrEmpty(startFromAllOn) && Settings.Current.Taskbar.ForMonitor(startFromAllOn) is { } monitor)
        {
            monitor.StartPins = null;
        }
        SaveSettings();
        Log.Info($"Start menu: pinned apps chosen for each monitor {(on ? "on" : "off")}, from the menu");
    }

    /// <summary>An app pinned in the start menu on a monitor shows there, whichever tiles were chosen for it before.</summary>
    public void ShowNewStartPinOn(string? device, PinnedItem? pin)
    {
        if (pin == null || StartPinsShownOn(device) is not { } shown || shown.Contains(pin.Path)) return;
        ShowStartTileOn(device, pin, true);
    }

    // ------------------------------------------------------------------ pins from Windows' own Start menu
    //
    // File Explorer's "Pin to Start" pins to Windows' Start menu, not to ClearStart's. While startMenu.followWindowsPins
    // is on, what is pinned there from now on is pinned here too: Windows' list is read when it changes, and once after
    // startup for what was pinned while ClearStart was not running (see WindowsStartPins).

    private WindowsStartPinWatch? _windowsPins;

    /// <summary>
    /// Starts following Windows' Start pins or stops, as the settings say. It starts once the bars and the app list
    /// are there, and not in a self-test, which must not change the pins by itself.
    /// </summary>
    private void FollowWindowsStartPins()
    {
        if (_disposed || Mode == HostMode.SelfTest || !Apps.Loaded) return;
        // Not over a settings file that could not be read: what is in use then is only the defaults, and following
        // pins and saves on its own. It starts once the file can be read again, which comes by here.
        if (Settings.ReadFailed) return;
        var start = Settings.Current.StartMenu;
        if (start.FollowWindowsPins)
        {
            if (_windowsPins != null) return;
            _windowsPins = new WindowsStartPinWatch(WindowsStartPins.Read, WindowsStartPinsRead, _dispatcher);
            _windowsPins.ReadNow();
            return;
        }

        _windowsPins?.Dispose();
        _windowsPins = null;
        // Switched on again, it starts from what is pinned in Windows then, not from a list that has gone stale.
        if (start.WindowsPinsSeen == null) return;
        start.WindowsPinsSeen = null;
        SaveSettings();
    }

    /// <summary>Windows' Start pins as just read: the ones new there since the last time are pinned here.</summary>
    internal void WindowsStartPinsRead(IReadOnlyList<string> pins)
    {
        var start = Settings.Current.StartMenu;
        if (_disposed || !start.FollowWindowsPins) return;
        bool first = start.WindowsPinsSeen == null;
        var (fresh, seen) = WindowsStartPins.Follow(start.WindowsPinsSeen, pins);
        if (seen != null) start.WindowsPinsSeen = seen;
        var added = fresh.Count > 0 ? Pins.BringOverToStart(fresh) : Array.Empty<PinnedItem>();
        // Pinning them saved the settings, with the list seen.
        if (added.Count == 0 && seen != null) SaveSettings();
        if (first)
        {
            Log.Info($"Windows' Start menu has {pins.Count} pinned apps: the ones pinned there from now on are pinned here too");
        }
        else if (fresh.Count > 0)
        {
            Log.Info($"Pinned in Windows' Start menu: {fresh.Count} new there, {added.Count} pinned here" +
                (added.Count > 0 ? ": " + string.Join(", ", added.Select(pin => pin.Name)) : ""));
        }
    }

    /// <summary>
    /// Pins every app in Windows' Start menu that is not pinned here yet, after the others, and then says how many it
    /// pinned: null when Windows' pins could not be read. Reading them takes a second, off this thread.
    /// </summary>
    public async void BringOverWindowsStartPins(Action<int?> done)
    {
        List<string>? pins = null;
        try
        {
            pins = await Task.Run(WindowsStartPins.Read);
        }
        catch (Exception ex)
        {
            Log.Warn("Windows' Start pins could not be read: " + ex.Message);
        }
        if (_disposed) return;
        int? added = null;
        try
        {
            if (pins != null)
            {
                var start = Settings.Current.StartMenu;
                // They have all been seen now, the ones that were pinned here already too. Said before they are
                // pinned, because pinning saves the settings.
                if (start.FollowWindowsPins && pins.Count > 0) start.WindowsPinsSeen = pins;
                added = Pins.BringOverToStart(pins).Count;
                if (added == 0 && start.FollowWindowsPins) SaveSettings();
                Log.Info($"Windows' Start pins brought over: {added} of {pins.Count} pinned here");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not bring over Windows' Start pins", ex);
        }
        Ui.Safe(() => done(added), "Showing how many of Windows' Start pins came over");
    }

    /// <summary>
    /// The same as Win+D: puts every window away to show the desktop, and brings them back the next time.
    /// </summary>
    public void ShowDesktop()
    {
        HidePreview();
        var type = Type.GetTypeFromProgID("Shell.Application")
            ?? throw new InvalidOperationException("Windows shell automation is not available");
        object shell = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Windows shell automation did not start");
        try
        {
            type.InvokeMember("ToggleDesktop", BindingFlags.InvokeMethod, null, shell, null);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    /// <summary>Opens the settings window, or brings it forward; on the given page if one is named.</summary>
    public void ShowSettings(SettingsPage? page = null)
    {
        // The self-test draws the pages off-screen and must never open a window on the desktop.
        if (_disposed || Mode == HostMode.SelfTest) return;
        try
        {
            HidePreview();
            if (_settingsWindow == null)
            {
                long asked = System.Diagnostics.Stopwatch.GetTimestamp();
                var window = new SettingsWindow(this);
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_settingsWindow, window)) _settingsWindow = null;
                    FlushEdits();
                };
                // Once, when it has first been drawn: how long somebody waited for it.
                window.ContentRendered += (_, _) => Log.Info(
                    $"Settings window open {System.Diagnostics.Stopwatch.GetElapsedTime(asked).TotalMilliseconds:0} ms after it was asked for");
                _settingsWindow = window;
            }
            _settingsWindow.Open(page);
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the settings window", ex);
            try { _settingsWindow?.Close(); } catch { /* already broken */ }
            _settingsWindow = null;
        }
    }

    /// <summary>
    /// A setting was changed in memory, by the settings window or a menu. What can change in place does so
    /// now; the file is written, and the bars reopened if they have to be, once the changes stop coming.
    /// </summary>
    public void Edited(SettingsChange what)
    {
        if (_disposed) return;

        if (what.HasFlag(SettingsChange.Look))
        {
            foreach (var bar in _bars) bar.RefreshLook();
        }
        if (what.HasFlag(SettingsChange.IconSizes))
        {
            foreach (var bar in _bars) bar.RefreshIconSize();
        }
        if (what.HasFlag(SettingsChange.Lock))
        {
            foreach (var bar in _bars) bar.RefreshLock();
        }
        if (what.HasFlag(SettingsChange.Weather))
        {
            Weather.SettingsChanged();
            foreach (var bar in _bars) bar.RefreshWeather();
        }
        if (what.HasFlag(SettingsChange.StartMenu))
        {
            RenewStartMenu();
            UpdateWinKeyHook();
            FollowWindowsStartPins();
        }
        if (what.HasFlag(SettingsChange.Bars)) _rebuildPending = true;
        if (what.HasFlag(SettingsChange.Updates)) Updates.SettingsChanged();

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Writes out what <see cref="Edited"/> has been holding back.</summary>
    private void FlushEdits()
    {
        if (!_saveTimer.IsEnabled && !_rebuildPending) return;
        _saveTimer.Stop();
        SaveSettings();

        if (!_rebuildPending || _disposed) return;
        _rebuildPending = false;
        RenewStartMenu();
        RebuildBars();
    }

    /// <summary>Remembers the thickness the user dragged a bar to. The bar already has it.</summary>
    public void SaveBarSize(string device, int size)
    {
        Settings.Current.Taskbar.EnsureMonitor(device).Size = size;
        SaveSettings();
        Log.Info($"Taskbar on {TaskbarSettings.MonitorKey(device)} resized to {size}");
    }

    /// <summary>Locks or unlocks resizing by dragging, on every bar.</summary>
    public void SetLocked(bool locked)
    {
        Settings.Current.Taskbar.Locked = locked;
        SaveSettings();
        foreach (var bar in _bars)
        {
            bar.RefreshLock();
        }
    }

    /// <summary>Shows or hides the search button next to Start, on every bar, in place.</summary>
    public void SetSearchButton(bool show)
    {
        Settings.Current.Taskbar.ShowSearchButton = show;
        SaveSettings();
        foreach (var bar in _bars)
        {
            bar.RefreshSearchButton();
        }
        Log.Info("Search button: " + (show ? "shown" : "hidden"));
    }

    /// <summary>Whether an app opened from a bar or the start menu opens on that monitor. Asked at each click.</summary>
    public void SetOpenOnClickedMonitor(bool on)
    {
        Settings.Current.Taskbar.OpenOnClickedMonitor = on;
        SaveSettings();
        // Off from now: apps opened in the last half minute are not watched for any more either.
        if (!on) _launchWatch.Stop();
        Log.Info("Apps open on the monitor they are clicked on: " + (on ? "yes" : "no"));
    }

    /// <summary>What the search button opens: ClearStart's menu, or Windows Search. Asked at each click.</summary>
    public void SetSearchOpens(SearchOpens opens)
    {
        Settings.Current.Taskbar.SearchButtonOpens = opens;
        SaveSettings();
        Log.Info("Search button opens: " + (opens == SearchOpens.Windows ? "Windows Search" : "the ClearStart menu"));
    }

    /// <summary>The search button on this monitor's bar was clicked.</summary>
    public void OpenSearch(IntPtr monitor)
    {
        if (Settings.Current.Taskbar.SearchButtonOpens != SearchOpens.Windows)
        {
            // The menu opens with the cursor in its search box, so the next thing typed is the search.
            ToggleStartMenu(monitor);
            return;
        }

        // The self-test draws off-screen and must never put anything of Windows' on the desktop.
        if (_disposed || Mode == HostMode.SelfTest) return;
        HidePreview();
        // Windows has no call that opens its search; Win+S is its key, and pressing it again closes the
        // search. Our own Win key hook leaves keys sent this way alone, so it does not open the menu too.
        Ui.Safe(() => Native.TapShortcut(Native.VK_LWIN, Native.VK_S), "Windows Search");
    }

    /// <summary>The Cast button was clicked: opens Windows' Cast panel, the way Win+K does.</summary>
    public void OpenCast()
    {
        // As with the search: nothing of Windows' on the desktop during a self-test, and Win+K is the only way in.
        if (_disposed || Mode == HostMode.SelfTest) return;
        HidePreview();
        Ui.Safe(() => Native.TapShortcut(Native.VK_LWIN, Native.VK_K), "Cast");
    }

    /// <summary>
    /// Keeps a tray icon on the bar, just before another one there (null: after the last), or moves it there
    /// when it is on the bar already. Every bar shows the same icons, so this changes them all.
    /// </summary>
    public void PinTrayIcon(NotifyIcon icon, NotifyIcon? before)
    {
        if (Shell.NotificationArea is not { } area) return;
        Ui.Safe(() =>
        {
            // Places count in the saved list, which also holds icons whose apps are not running now.
            int count = area.PinnedNotifyIcons.Length;
            int position = before is { IsPinned: true } ? before.PinOrder : count;
            icon.Pin(Math.Clamp(position, 0, count));
            SaveTrayPins(area);
        }, "Keep a tray icon on the taskbar");
    }

    /// <summary>Takes a tray icon off the bar, into the panel behind the arrow.</summary>
    public void UnpinTrayIcon(NotifyIcon icon)
    {
        if (Shell.NotificationArea is not { } area) return;
        Ui.Safe(() =>
        {
            icon.Unpin();
            SaveTrayPins(area);
        }, "Hide a tray icon");
    }

    private void SaveTrayPins(NotificationArea area)
    {
        Settings.Current.Taskbar.PinnedTrayIcons = area.PinnedNotifyIcons.ToList();
        SaveSettings();
        Log.Info($"Tray icons on the taskbar: {area.PinnedNotifyIcons.Length}");
    }

    /// <summary>Writes the settings file. Our own saves do not come back as a "settings changed" event.</summary>
    private void SaveSettings()
    {
        // Nothing is written during a self-test: it must leave the user's settings alone.
        if (Mode == HostMode.SelfTest) return;
        Settings.Current.Taskbar.Tidy();
        Settings.Save();
    }

    // ------------------------------------------------------------------ settings

    private void OnSettingsChanged()
    {
        if (_disposed) return;
        try
        {
            // The file on disk has taken over: anything still waiting to be written was for the old settings.
            _saveTimer.Stop();
            _rebuildPending = false;

            Pins.Reload();
            Shell.NotificationArea?.SetPinnedIcons(Settings.Current.Taskbar.PinnedTrayIcons.ToArray());
            RenewStartMenu();
            RebuildBars();
            UpdateWinKeyHook();
            FollowWindowsStartPins();
            Weather.SettingsChanged();
            Updates.SettingsChanged();
            _settingsWindow?.Reload();
        }
        catch (Exception ex)
        {
            Log.Error("Could not apply the changed settings", ex);
        }
    }

    private void CloseStartMenu()
    {
        try
        {
            _startMenu?.Close();
        }
        catch (Exception ex)
        {
            Log.Error("Could not close the start menu", ex);
        }
        _startMenu = null;
    }

    // ------------------------------------------------------------------ lifetime

    public void RequestExit() => Application.Current?.Shutdown();

    private void AttachShellLog(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            ShellLogger.Severity = LogSeverity.Info;
            _shellLog = new FileLog(Path.Combine(directory, "shell-library.log"));
            _shellLog.Open();
            ShellLogger.Attach(_shellLog, true);
        }
        catch (Exception ex)
        {
            Log.Warn("Shell library log not available: " + ex.Message);
        }
    }

    public void Dispose() => Close(sessionEnding: false);

    /// <summary>
    /// Closes everything and gives the Windows taskbar back.
    /// </summary>
    /// <param name="sessionEnding">
    /// The user is signing out or shutting down. When ClearStart starts again at the next sign-in, the Windows
    /// taskbar is left on auto-hide (see <see cref="ExplorerTaskbar.ShowForSignOut"/>), so that Explorer starts it
    /// with reduced visibility until ClearStart is back; this cannot guarantee no taskbar frame is drawn.
    /// </param>
    public void Close(bool sessionEnding)
    {
        if (_disposed) return;
        _disposed = true;
        bool startsAgain = Mode == HostMode.Live && sessionEnding && (EarlyStartup.IsEnabled || AutoStart.StartsAtSignIn());
        bool keepAutoHide = startsAgain && !EarlySession.Active && !EarlyStartup.IsEnabled;
        Log.Info(startsAgain ? "Shutting down; ClearStart starts again at the next sign-in" : "Shutting down");

        if (Mode == HostMode.Live && sessionEnding && !startsAgain)
        {
            // First: Windows may end ClearStart before it gets through the rest. At sign-out this only writes the edges
            // down for the next sign-in, and has them checked then; it does not start Explorer again.
            Step("write the Windows taskbar's edges back", () => TaskbarEdge.PutBack(sessionEnding: true));
        }
        Step("remove the Win key hook", StopWinKey);
        Step("stop watching displays", () =>
        {
            _screenTimer.Stop();
            _wakeTimer.Stop();
            _roomWatch.Stop();
            _launchWatch.Stop();
            _explorerTimer.Stop();
            _trayTimer.Stop();
            _menuAfterSettings?.Stop();
            _uiWatch?.Dispose();
            _peerPrimer.Dispose();
            StopWatchingExplorer();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            Settings.Changed -= OnSettingsChanged;
        });
        Step("save the settings", () =>
        {
            if (!_saveTimer.IsEnabled) return;
            _saveTimer.Stop();
            SaveSettings();
        });
        Step("close the settings window", () => { _settingsWindow?.Close(); _settingsWindow = null; });
        Step("stop the weather and network watchers", () => { Weather.Dispose(); Network.Dispose(); });
        Step("stop the update checks", Updates.Dispose);
        Step("stop following Windows' Start pins", () => { _windowsPins?.Dispose(); _windowsPins = null; });
        Step("close the start menu", CloseStartMenu);
        Step("close the window previews", ClosePreviews);
        Step("signal shutdown", () => Shell.AppBarManager.SignalGracefulShutdown());
        Step("stop telling Windows where the windows' buttons are", () => { _minimizeTarget?.Dispose(); _minimizeTarget = null; });
        Step("close the taskbars", CloseBars);
        if (Mode == HostMode.Live)
        {
            Step("show the Windows taskbar", () => GiveBackWindowsTaskbar(keepAutoHide, sessionEnding, keepEdge: true));
        }
        Step("release the app list", Apps.Dispose);
        Step("stop the shell services", Shell.Dispose);
        if (Mode == HostMode.Live)
        {
            // Again, now that our tray is gone: that is when the apps can hand their tray icons back to Windows. The
            // taskbar's own edges go back only now too, since that starts Explorer again: an Explorer that closes or
            // starts while ClearStart's tray is still there deals with that tray as well as its own.
            Step("put the Windows taskbar back", () => GiveBackWindowsTaskbar(keepAutoHide, sessionEnding, keepEdge: startsAgain));
            if (!sessionEnding && EarlyStartup.IsEnabled)
            {
                // The taskbar is back on its own edge. The early-startup loader puts it on the bottom before it starts
                // Explorer at the next sign-in only while that edge is on record, so it is written down again.
                Step("write the Windows taskbar's edges down for the next sign-in", TaskbarEdge.RecordForEarlyStartup);
            }
        }
        Step("close the shell library log", () => _shellLog?.Dispose());
    }

    /// <param name="keepEdge">
    /// Leaves the Windows taskbar on the bottom edge if ClearStart moved it there (see <see cref="TaskbarEdge"/>): for
    /// now, or because ClearStart starts again at the next sign-in.
    /// </param>
    private static void GiveBackWindowsTaskbar(bool keepAutoHide, bool sessionEnding, bool keepEdge)
    {
        if (keepAutoHide)
        {
            ExplorerTaskbar.ShowForSignOut();
        }
        else
        {
            ExplorerTaskbar.Restore(sessionEnding, keepEdge);
        }
    }

    /// <summary>One step of shutting down. A failed step is logged and the rest go ahead; a slow one is logged too.</summary>
    private static void Step(string what, Action action)
    {
        long started = Environment.TickCount64;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown step failed: " + what, ex);
        }
        long took = Environment.TickCount64 - started;
        if (took >= 300) Log.Info($"Shutdown step took {took} ms: {what}");
    }
}
