using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ClearStart;

/// <summary>
/// Has an app opened from a monitor's taskbar or start menu show on that monitor. ClearStart asks Windows to open it
/// there (see <see cref="Launcher.Launch"/>), but only apps that let Windows place their window follow that; most
/// put it back where it was last. So for half a minute after a launch, each window of that app that comes into the
/// task list is moved to the monitor the click was on, if it opened on another.
///
/// A window is the app's when the taskbar would put it under the app's pin: by its program file or its app id. Only
/// windows that were not in the task list when the watch began are moved, each once. A window that is already on
/// that monitor, minimized, or full screen is left where it is.
///
/// An app that keeps to one window answers a launch by bringing that window to the front instead, wherever it is. So
/// when, within a few seconds of the launch, the app brings one of its windows that was open already to the front,
/// and it has not answered with a new window, that window is moved too, once. Not the one Windows gives the focus
/// back to when the start menu closes, though: that one comes to the front without the app having done anything.
/// </summary>
internal sealed class LaunchWatch
{
    /// <summary>How long after a launch the app's new windows are moved.</summary>
    public static readonly TimeSpan HowLong = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long after a launch a window of the app that was open already, brought to the front by the app, is moved.
    /// Short: later than that, it is more likely brought up by hand.
    /// </summary>
    public static readonly TimeSpan BroughtUpWithin = TimeSpan.FromSeconds(10);

    // Windows says when another program's window comes to the front.
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    /// <summary>
    /// One launch watched for: the app's name for the log, what tells its windows apart, where they go, and the window
    /// that comes to the front without the app's doing when the start menu closes, if any.
    /// </summary>
    internal sealed record Opening(string Name, IReadOnlyList<string> Keys, IntPtr Monitor, DateTime Until, IntPtr FocusBack);

    private readonly Func<IEnumerable<(IntPtr Handle, Func<IReadOnlyList<string>> Keys)>> _windows;
    private readonly INotifyCollectionChanged? _changes;
    private readonly Action<IntPtr, Opening> _move;
    private readonly Func<DateTime> _now;
    private readonly Dispatcher? _dispatcher;
    private readonly DispatcherTimer? _timer;
    private readonly List<Opening> _openings = new();
    // The windows looked at already, or there before the watch began.
    private readonly HashSet<IntPtr> _seen = new();
    // The launches the app answered with a window: one that came in, or one it brought to the front.
    private readonly HashSet<Opening> _answered = new(ReferenceEqualityComparer.Instance);
    private readonly Native.WinEventProc? _onForeground;
    private IntPtr _foregroundHook;
    private bool _checkQueued;

    /// <param name="windows">The windows in the task list, each with what tells its app apart.</param>
    /// <param name="changes">Says when windows come into the task list or leave it.</param>
    /// <param name="move">Moves a window to the monitor of the launch it belongs to.</param>
    /// <param name="dispatcher">Where the looks run. Without one, nothing looks by itself, and the self-test calls
    /// <see cref="Check"/>.</param>
    public LaunchWatch(Func<IEnumerable<(IntPtr Handle, Func<IReadOnlyList<string>> Keys)>> windows,
        INotifyCollectionChanged? changes, Action<IntPtr, Opening> move, Func<DateTime> now, Dispatcher? dispatcher)
    {
        _windows = windows;
        _changes = changes;
        _move = move;
        _now = now;
        _dispatcher = dispatcher;
        if (dispatcher == null) return;
        // Every launch ends by then; the watch stops with them.
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = HowLong + TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => Stop();
        _onForeground = (_, _, hwnd, idObject, _, _, _) =>
        {
            // OBJID_WINDOW: the window itself came to the front.
            if (idObject != 0) return;
            try
            {
                BroughtUp(hwnd);
            }
            catch (Exception ex)
            {
                Log.Error("Could not look at a window brought to the front after a launch", ex);
            }
        };
    }

    /// <summary>Whether a launch is being watched for.</summary>
    public bool Watching { get; private set; }

    /// <summary>The launches watched for, the latest last.</summary>
    public IReadOnlyList<Opening> Openings => _openings;

    /// <summary>
    /// An app is about to be opened from a monitor: its windows that come in the next half minute go to that monitor.
    /// Called before the launch, so a window that comes at once is not missed. A later launch of the same app wins:
    /// its windows go where the later click was. An earlier one is kept, for when the later one is dropped.
    /// </summary>
    /// <param name="focusBack">The window Windows gives the focus back to when the start menu closes after the launch,
    /// if it does: it is not taken for the app bringing it up.</param>
    /// <returns>The launch watched for, for <see cref="Drop"/>; null when there is nothing to watch for: no monitor, or
    /// nothing that tells the app's windows apart.</returns>
    public Opening? Watch(string name, IEnumerable<string> appKeys, IntPtr monitor, IntPtr focusBack = default)
    {
        if (monitor == IntPtr.Zero) return null;
        var keys = appKeys
            .Where(key => !string.IsNullOrEmpty(key) && !key.StartsWith("window:", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (keys.Count == 0) return null;

        if (!Watching) Begin();
        var watched = new Opening(name, keys, monitor, _now() + HowLong, focusBack);
        _openings.Add(watched);
        if (_timer != null)
        {
            _timer.Stop();
            _timer.Start();
        }
        return watched;
    }

    /// <summary>The launch did not happen after all (it failed, or was cancelled): its app's windows are left alone.</summary>
    public void Drop(Opening? opening)
    {
        if (opening == null || !_openings.Remove(opening)) return;
        if (_openings.Count == 0) Stop();
    }

    /// <summary>
    /// Looks at the windows that came into the task list since the last look, and moves each that belongs to a launch
    /// watched for. Taken after each change to the task list, and by the self-test.
    /// </summary>
    public void Check()
    {
        _checkQueued = false;
        if (!Watching) return;
        DateTime now = _now();
        _openings.RemoveAll(opening => opening.Until <= now);
        if (_openings.Count == 0)
        {
            Stop();
            return;
        }

        foreach (var (handle, keysOf) in _windows().ToList())
        {
            if (!_seen.Add(handle)) continue;
            Opening? opening;
            try
            {
                opening = Match(keysOf());
            }
            catch
            {
                // A window whose program cannot be asked about is not one ClearStart can tell apart either.
                continue;
            }
            if (opening == null) continue;
            _answered.Add(opening);
            try
            {
                _move(handle, opening);
            }
            catch (Exception ex)
            {
                Log.Error($"Could not move the window of '{opening.Name}' to the monitor it was opened from", ex);
            }
        }
    }

    /// <summary>
    /// A window came to the front. If it is one of an app's windows that was open already, and the app was launched in
    /// the last few seconds and has not answered with a window yet, this is its answer: it is moved. Taken when Windows
    /// says a window came to the front, and by the self-test.
    /// </summary>
    public void BroughtUp(IntPtr handle)
    {
        if (!Watching || handle == IntPtr.Zero) return;
        // One new to the task list is the launch's own, and Check moves it.
        if (!_seen.Contains(handle)) return;
        DateTime now = _now();
        foreach (var (window, keysOf) in _windows())
        {
            if (window != handle) continue;
            Opening? opening;
            try
            {
                opening = Match(keysOf());
            }
            catch
            {
                return;
            }
            if (opening == null || handle == opening.FocusBack || _answered.Contains(opening) ||
                now >= opening.Until - HowLong + BroughtUpWithin)
            {
                return;
            }
            _answered.Add(opening);
            try
            {
                _move(handle, opening);
            }
            catch (Exception ex)
            {
                Log.Error($"Could not move the window of '{opening.Name}' to the monitor it was opened from", ex);
            }
            return;
        }
    }

    /// <summary>Stops watching: every launch has had its half minute, or ClearStart closes.</summary>
    public void Stop()
    {
        _timer?.Stop();
        _openings.Clear();
        _seen.Clear();
        _answered.Clear();
        if (Watching && _changes != null) _changes.CollectionChanged -= Changed;
        if (_foregroundHook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        Watching = false;
    }

    /// <summary>
    /// The highest of the given windows, front to back: the one Windows gives the focus back to when the start menu
    /// closes, if it goes to one of them. Zero when none is found.
    /// </summary>
    public static IntPtr Highest(IEnumerable<IntPtr> windows)
    {
        var among = windows.ToHashSet();
        IntPtr highest = IntPtr.Zero;
        if (among.Count == 0) return highest;
        // Windows lists the windows from the front back.
        Native.EnumWindows((hwnd, _) =>
        {
            if (!among.Contains(hwnd)) return true;
            highest = hwnd;
            return false;
        }, IntPtr.Zero);
        return highest;
    }

    // The windows there now were not opened by this launch.
    private void Begin()
    {
        _seen.Clear();
        foreach (var (handle, _) in _windows()) _seen.Add(handle);
        if (_changes != null) _changes.CollectionChanged += Changed;
        // Out of context: Windows calls back on this thread, between its messages.
        if (_onForeground != null && _foregroundHook == IntPtr.Zero)
        {
            _foregroundHook = Native.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                _onForeground, 0, 0, WINEVENT_SKIPOWNPROCESS);
        }
        Watching = true;
    }

    // Several windows usually come together; they are looked at in one go, once the change is through.
    private void Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!Watching || _checkQueued || _dispatcher == null) return;
        _checkQueued = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Check));
    }

    // The latest launch the window belongs to by what it says of itself; only if none, the latest by the program it
    // says starts it, so a helper's window goes with the helper's own launch rather than a later one of its parent.
    private Opening? Match(IReadOnlyList<string> keys)
    {
        int telling = WindowKeys.TellingOf(keys);
        return Match(keys.Take(telling).ToList()) ?? Match(keys.Skip(telling).ToList());

        Opening? Match(List<string> some)
        {
            if (some.Count == 0) return null;
            for (int i = _openings.Count - 1; i >= 0; i--)
            {
                foreach (string key in some)
                {
                    if (_openings[i].Keys.Contains(key, StringComparer.OrdinalIgnoreCase)) return _openings[i];
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Where a window goes on another monitor: the same size, made smaller only if it does not fit, with its middle
    /// at the same place on the other work area, as a share of it, and all of it inside.
    /// </summary>
    internal static Native.RECT Fit(Native.RECT rect, Native.RECT from, Native.RECT to)
    {
        int width = Math.Min(rect.Width, to.Width);
        int height = Math.Min(rect.Height, to.Height);
        double across = from.Width > 0 ? (rect.Left + rect.Width / 2.0 - from.Left) / from.Width : 0.5;
        double down = from.Height > 0 ? (rect.Top + rect.Height / 2.0 - from.Top) / from.Height : 0.5;
        int left = (int)Math.Round(to.Left + Math.Clamp(across, 0, 1) * to.Width - width / 2.0);
        int top = (int)Math.Round(to.Top + Math.Clamp(down, 0, 1) * to.Height - height / 2.0);
        left = Math.Clamp(left, to.Left, to.Right - width);
        top = Math.Clamp(top, to.Top, to.Bottom - height);
        return new Native.RECT { Left = left, Top = top, Right = left + width, Bottom = top + height };
    }

    /// <summary>
    /// Moves a window to the monitor of its launch. Every request to it is posted, not sent, so a program still busy
    /// starting cannot hold ClearStart up. Windows of a program run as administrator cannot be moved, and stay put.
    /// </summary>
    public static void MoveTo(IntPtr hwnd, Opening opening)
    {
        IntPtr from = Native.MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (from == IntPtr.Zero || from == opening.Monitor || Native.IsIconic(hwnd)) return;
        if (!Native.TryGetMonitor(from, out var fromBounds, out var fromWork) ||
            !Native.TryGetMonitor(opening.Monitor, out _, out var toWork) ||
            !Native.GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        bool maximized = Native.IsZoomed(hwnd);
        // A full-screen window, a game most likely, stays where it is: moving one can upset it.
        if (!maximized && rect.Left <= fromBounds.Left && rect.Top <= fromBounds.Top &&
            rect.Right >= fromBounds.Right && rect.Bottom >= fromBounds.Bottom)
        {
            return;
        }

        const uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS;
        bool moved;
        if (!maximized)
        {
            var to = Fit(rect, fromWork, toWork);
            moved = Native.SetWindowPos(hwnd, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, flags);
        }
        else
        {
            // Maximized: it is put back to its normal size, that is moved over, and it is maximized again there.
            var normal = rect;
            var placement = new Native.WINDOWPLACEMENT { length = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            if (Native.GetWindowPlacement(hwnd, ref placement) && placement.rcNormalPosition.Width > 0)
            {
                // Kept in workspace coordinates: off from the screen's by how far the work area is in from the monitor's edge.
                normal = placement.rcNormalPosition;
                int dx = fromWork.Left - fromBounds.Left, dy = fromWork.Top - fromBounds.Top;
                normal = new Native.RECT { Left = normal.Left + dx, Top = normal.Top + dy, Right = normal.Right + dx, Bottom = normal.Bottom + dy };
            }
            var to = Fit(normal, fromWork, toWork);
            Native.ShowWindowAsync(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            moved = Native.SetWindowPos(hwnd, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, flags);
            Native.ShowWindowAsync(hwnd, 3 /* SW_SHOWMAXIMIZED */);
        }

        // Only asked: the app can still put the window back where it wants it.
        if (moved) Log.Info($"Asked a window of '{opening.Name}' to move to the monitor it was opened from");
        else Log.Info($"Could not ask a window of '{opening.Name}' to move to the monitor it was opened from (error {Marshal.GetLastWin32Error()})");
    }
}
