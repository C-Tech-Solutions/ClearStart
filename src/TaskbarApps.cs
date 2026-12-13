using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using ManagedShell.WindowsTasks;

namespace ClearStart;

internal enum AppState
{
    /// <summary>A pinned launcher with nothing open.</summary>
    Idle,
    Inactive,
    Active,
    Flashing,
}

/// <summary>
/// One button on a taskbar: a pinned launcher, an app with open windows, or both at once.
/// All of an app's windows sit behind its one button.
/// </summary>
internal sealed class AppButton : INotifyPropertyChanged
{
    private IReadOnlyList<ApplicationWindow> _windows = Array.Empty<ApplicationWindow>();
    private string _appName = "";
    private string _title;
    private string _label = "";
    private AppState _state;

    public AppButton(string key, PinnedItem? pin)
    {
        Key = key;
        Pin = pin;
        _title = pin?.Name ?? "";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }

    public PinnedItem? Pin { get; }

    public bool IsPinned => Pin != null;

    public IReadOnlyList<ApplicationWindow> Windows => _windows;

    /// <summary>The window whose icon stands for the app when it is not pinned.</summary>
    public ApplicationWindow? First => _windows.Count > 0 ? _windows[0] : null;

    public int Count => _windows.Count;

    public bool IsRunning => _windows.Count > 0;

    public bool IsMultiple => _windows.Count > 1;

    public AppState State => _state;

    /// <summary>Tooltip text.</summary>
    public string Title => _title;

    /// <summary>Text shown next to the icon when labels are switched on.</summary>
    public string Label => _label;

    public string AppName => _appName.Length > 0 ? _appName : _title;

    /// <summary>Brings the button up to date with the windows that now belong to it.</summary>
    public void Update(List<ApplicationWindow> windows)
    {
        if (!windows.SequenceEqual(_windows))
        {
            var oldFirst = First;
            int oldCount = Count;
            _windows = windows;

            if (!ReferenceEquals(oldFirst, First))
            {
                _appName = FindAppName();
                Raise(nameof(First));
            }
            if (oldCount != Count)
            {
                Raise(nameof(Count));
                Raise(nameof(IsRunning));
                Raise(nameof(IsMultiple));
            }
        }

        var state = AppState.Idle;
        foreach (var window in _windows)
        {
            if (window.State == ApplicationWindow.WindowState.Active)
            {
                state = AppState.Active;
                break;
            }
            if (window.State == ApplicationWindow.WindowState.Flashing)
            {
                state = AppState.Flashing;
            }
            else if (state == AppState.Idle)
            {
                state = AppState.Inactive;
            }
        }
        if (state != _state)
        {
            _state = state;
            Raise(nameof(State));
        }

        string title;
        string label;
        switch (_windows.Count)
        {
            case 0:
                title = Pin?.Name ?? "";
                label = "";
                break;
            case 1:
                title = Text(_windows[0].Title, AppName);
                label = title;
                break;
            default:
                label = AppName;
                title = $"{label} ({_windows.Count} windows)";
                break;
        }
        if (title != _title)
        {
            _title = title;
            Raise(nameof(Title));
        }
        if (label != _label)
        {
            _label = label;
            Raise(nameof(Label));
        }
    }

    private string FindAppName()
    {
        if (Pin != null) return Pin.Name;
        var first = First;
        if (first == null) return "";
        try
        {
            // Store apps all run inside the same host program, so its description says nothing about them.
            string? description = first.IsUWP ? null : first.WinFileDescription;
            return Text(description, first.Title ?? "");
        }
        catch
        {
            return first.Title ?? "";
        }
    }

    private static string Text(string? preferred, string fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;

    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>
/// The buttons of one taskbar, kept in step with the pinned apps and the open windows:
/// pinned apps first, in their pinned order, then every other running app in the order it was opened.
/// </summary>
internal sealed class TaskbarApps : IDisposable
{
    private readonly ShellHost _host;
    private IntPtr _monitor;
    private readonly bool _combine;
    private readonly bool _takeStrays;
    private readonly Func<PinnedItem, bool>? _showsPin;
    private readonly Dispatcher _dispatcher;
    private readonly HashSet<ApplicationWindow> _watched = new();
    private Dictionary<string, AppButton> _buttons = new(StringComparer.OrdinalIgnoreCase);
    private int _queued;
    private bool _disposed;
    private DispatcherTimer? _relaunchTimer;

    /// <param name="monitor">Only windows on this monitor are listed; zero lists the windows of every monitor.</param>
    /// <param name="combine">One button per app (true) or one per window (false).</param>
    /// <param name="takeStrays">Also list the windows on monitors that have no bar (the main bar does).</param>
    /// <param name="showsPin">
    /// Says whether this bar shows a pinned app; left out, it shows them all. Asked again every time the
    /// buttons are worked out, so it can follow the settings. A pin that is not shown still has a button
    /// while its app has a window here, the same as any app that is not pinned.
    /// </param>
    public TaskbarApps(ShellHost host, IntPtr monitor, bool combine, bool takeStrays = false,
        Func<PinnedItem, bool>? showsPin = null)
    {
        _host = host;
        _monitor = monitor;
        _combine = combine;
        _takeStrays = takeStrays;
        _showsPin = showsPin;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _host.TaskView.CollectionChanged += Source_Changed;
        _host.Pins.Taskbar.CollectionChanged += Source_Changed;
        Reconcile();
    }

    public ObservableCollection<AppButton> Items { get; } = new();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.TaskView.CollectionChanged -= Source_Changed;
        _host.Pins.Taskbar.CollectionChanged -= Source_Changed;
        _relaunchTimer?.Stop();
        foreach (var window in _watched)
        {
            window.PropertyChanged -= Window_Changed;
        }
        _watched.Clear();
    }

    /// <summary>Looks again at what belongs here: a display gained or lost its bar, or the pins shown here changed.</summary>
    public void Refresh() => Queue();

    /// <summary>
    /// Brings the buttons up to date at once, rather than when the change gets its turn: a pin dropped in a new place
    /// is laid out there before the bar is drawn again, so it can settle into it.
    /// </summary>
    public void UpdateNow() => Reconcile();

    /// <summary>
    /// The monitor came back under a new handle, as monitors do when they wake from sleep: lists the windows that are
    /// on it under that one. A list of every monitor's windows stays as it is.
    /// </summary>
    public void UseMonitor(IntPtr monitor)
    {
        if (_monitor == IntPtr.Zero || monitor == IntPtr.Zero || monitor == _monitor) return;
        _monitor = monitor;
        Queue();
    }

    private void Source_Changed(object? sender, NotifyCollectionChangedEventArgs e) => Queue();

    private void Window_Changed(object? sender, PropertyChangedEventArgs e)
    {
        // Can arrive on a background thread (icons load there); only these affect the buttons.
        switch (e.PropertyName)
        {
            case nameof(ApplicationWindow.State):
            case nameof(ApplicationWindow.Title):
            case nameof(ApplicationWindow.HMonitor):
            case null:
            case "":
                Queue();
                break;
        }
    }

    /// <summary>Several changes usually arrive together (a focus switch changes two windows); handle them in one go.</summary>
    private void Queue()
    {
        if (_disposed || Interlocked.Exchange(ref _queued, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Reconcile));
    }

    private void Reconcile()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (_disposed) return;
        try
        {
            var windows = _host.TaskView.Cast<ApplicationWindow>().ToList();
            Watch(windows);

            var order = new List<AppButton>();
            var members = new Dictionary<AppButton, List<ApplicationWindow>>();
            var claims = new AppClaims<AppButton>();
            var unpinned = new List<(ApplicationWindow Window, List<string> Keys)>();
            var next = new Dictionary<string, AppButton>(StringComparer.OrdinalIgnoreCase);

            AppButton Use(string key, PinnedItem? pin)
            {
                if (!next.TryGetValue(key, out var button))
                {
                    if (!_buttons.TryGetValue(key, out button) || !ReferenceEquals(button.Pin, pin))
                    {
                        button = new AppButton(key, pin);
                    }
                    next[key] = button;
                    order.Add(button);
                    members[button] = new List<ApplicationWindow>();
                }
                return button;
            }

            foreach (var pin in _host.Pins.Taskbar)
            {
                if (_showsPin != null && !_showsPin(pin)) continue;
                var button = Use("pin:" + pin.Path, pin);
                if (_combine) claims.Claim(pin.AppKeys, button);
            }

            foreach (var window in windows)
            {
                if (_monitor != IntPtr.Zero)
                {
                    IntPtr on = window.HMonitor;
                    bool stray = _takeStrays && !_host.HasBarOn(on);
                    if (on != IntPtr.Zero && on != _monitor && !stray) continue;
                }

                AppButton? button = null;
                if (_combine)
                {
                    var keys = KeysOf(window);
                    button = claims.OwnerOf(keys);
                    if (button == null)
                    {
                        // No pin takes it: it is grouped with the others no pin takes, below.
                        unpinned.Add((window, keys));
                        continue;
                    }
                }
                else
                {
                    button = Use("window:" + window.Handle, null);
                }
                members[button].Add(window);
            }

            if (_combine && windows.Any(AwaitsRelaunch)) LookAgainForRelaunch();

            // All at once, so a window's button does not depend on which windows came before it (see AppGroups). The
            // buttons still come in the order of their first windows.
            var groups = AppGroups.Assign(unpinned.Select(item => (IReadOnlyList<string>)item.Keys).ToList());
            for (int i = 0; i < unpinned.Count; i++)
            {
                members[Use("app:" + groups[i], null)].Add(unpinned[i].Window);
            }

            // A button this pass did not keep (its key changed, say when the last window naming its app closed and a
            // window of its program went to a button of the program's own) lets its windows go, so a preview still
            // showing it closes instead of offering windows it no longer has.
            foreach (var retired in _buttons.Values.Except(next.Values))
            {
                retired.Update(new List<ApplicationWindow>());
            }

            _buttons = next;
            foreach (var button in order)
            {
                button.Update(members[button]);
            }

            for (int i = 0; i < order.Count; i++)
            {
                int at = Items.IndexOf(order[i]);
                if (at < 0)
                {
                    Items.Insert(i, order[i]);
                }
                else if (at != i)
                {
                    Items.Move(at, i);
                }
            }
            while (Items.Count > order.Count)
            {
                Items.RemoveAt(Items.Count - 1);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not update the taskbar buttons", ex);
        }
    }

    // A window that has said no relaunch command yet may set one in its first seconds, with nothing else about it
    // changing: the bar looks again once it can be asked again, rather than waiting for some other change.
    private void LookAgainForRelaunch()
    {
        if (_disposed) return;
        if (_relaunchTimer == null)
        {
            _relaunchTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(RelaunchRetryMilliseconds + 100),
            };
            _relaunchTimer.Tick += (_, _) =>
            {
                _relaunchTimer.Stop();
                Queue();
            };
        }
        if (!_relaunchTimer.IsEnabled) _relaunchTimer.Start();
    }

    private void Watch(List<ApplicationWindow> windows)
    {
        var current = new HashSet<ApplicationWindow>(windows);
        foreach (var gone in _watched.Where(w => !current.Contains(w)).ToList())
        {
            gone.PropertyChanged -= Window_Changed;
            _watched.Remove(gone);
        }
        foreach (var window in windows)
        {
            if (_watched.Add(window)) window.PropertyChanged += Window_Changed;
        }
    }

    // The app id of the Store app a window's program is, for a window that names none itself. Asked once a window.
    private static readonly ConditionalWeakTable<ApplicationWindow, string> PackageIds = new();

    // Windows' own app ID for a window and the command the window says it is started again with, with the ID the
    // window named itself when it was asked: a window that names one later (some programs do once the window is up,
    // setting its relaunch command with it) is asked again, since that changes both answers.
    private sealed class Resolved
    {
        public bool Asked;
        public string? OwnId;
        public string? Id;
        public string? Relaunch;
        public long RelaunchReadAt;
        public long FirstAskedAt;
    }

    // How long a window that said no relaunch command waits before it is asked again: a program may set one after the
    // window is up, and without its own app ID changing. It is asked only in the window's first seconds, since most
    // windows never set one, and asking every window for good would keep the bar busy.
    private const long RelaunchRetryMilliseconds = 2000;
    private const long RelaunchWaitMilliseconds = 30000;

    private static readonly ConditionalWeakTable<ApplicationWindow, Resolved> ResolvedIds = new();

    /// <summary>
    /// A window's keys, the one that tells most first (see <see cref="AppKey.ForWindow"/>); the first one names its
    /// group when no pin claims it. Windows' own app ID for the window comes first, so a window goes on the pin it
    /// would go on in Windows' taskbar, as an app such as Discord that gives its program an app ID rather than its
    /// windows does. A window that names no app ID itself has that of the Store app its program is, if it is one, as on
    /// Windows' taskbar: so a Store desktop app goes under its pin from the app list. Last comes the program the window
    /// says starts it again: Steam's windows, drawn by a helper program under an app ID no pin has, say steam.exe.
    /// </summary>
    internal static List<string> KeysOf(ApplicationWindow window)
    {
        // Each detail is read on its own: some windows belong to processes that cannot be asked one thing or another,
        // and what could be read still puts the window on its pin. Only a window nothing could be read for gets a
        // button of its own.
        string? file = Read(() => window.IsUWP ? null : window.WinFileName);
        string? ownId = Read(() =>
        {
            string? id = window.AppUserModelID;
            if (!string.IsNullOrEmpty(id)) return id;
            return PackageIds.GetValue(window, of =>
            {
                uint processId = of.ProcId ?? 0;
                if (processId == 0) Native.GetWindowThreadProcessId(of.Handle, out processId);
                return Native.PackageAppIdOf(processId) ?? "";
            });
        });
        var resolved = ResolvedOf(window, ownId);

        var keys = new WindowKeys(AppKey.ForWindow(resolved.Id, file, ownId, resolved.Relaunch))
        {
            Telling = AppKey.ForWindow(resolved.Id, file, ownId).Count,
        };
        if (keys.Count == 0)
        {
            keys.Add("window:" + window.Handle);
            keys.Telling = 1;
        }
        return keys;
    }

    private static string? Read(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return null;
        }
    }

    private static (string? Id, string? Relaunch) ResolvedOf(ApplicationWindow window, string? ownId)
    {
        var resolved = ResolvedIds.GetValue(window, _ => new Resolved());
        lock (resolved)
        {
            long now = Environment.TickCount64;
            bool fresh = !resolved.Asked || !string.Equals(resolved.OwnId, ownId, StringComparison.Ordinal);
            if (fresh)
            {
                resolved.Id = Read(() => AppResolver.ForWindow(window.Handle));
                resolved.OwnId = ownId;
                if (!resolved.Asked) resolved.FirstAskedAt = now;
                resolved.Asked = true;
            }
            if (fresh || resolved.Relaunch == null && now - resolved.RelaunchReadAt >= RelaunchRetryMilliseconds &&
                now - resolved.FirstAskedAt < RelaunchWaitMilliseconds)
            {
                resolved.Relaunch = Read(() => AppKey.ForRelaunch(WindowProperties.RelaunchCommandOf(window.Handle)));
                resolved.RelaunchReadAt = now;
            }
            return (resolved.Id, resolved.Relaunch);
        }
    }

    // Whether a window has said no relaunch command yet and is still in the seconds it may set one in.
    private static bool AwaitsRelaunch(ApplicationWindow window)
    {
        if (!ResolvedIds.TryGetValue(window, out var resolved)) return false;
        lock (resolved)
        {
            return resolved.Asked && resolved.Relaunch == null &&
                Environment.TickCount64 - resolved.FirstAskedAt < RelaunchWaitMilliseconds;
        }
    }
}
