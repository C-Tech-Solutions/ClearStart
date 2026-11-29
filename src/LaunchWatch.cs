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
/// </summary>
internal sealed class LaunchWatch
{
    /// <summary>How long after a launch the app's new windows are moved.</summary>
    public static readonly TimeSpan HowLong = TimeSpan.FromSeconds(30);

    /// <summary>One launch watched for: the app's name for the log, what tells its windows apart, and where they go.</summary>
    internal sealed record Opening(string Name, IReadOnlyList<string> Keys, IntPtr Monitor, DateTime Until);

    private readonly Func<IEnumerable<(IntPtr Handle, Func<IReadOnlyList<string>> Keys)>> _windows;
    private readonly INotifyCollectionChanged? _changes;
    private readonly Action<IntPtr, Opening> _move;
    private readonly Func<DateTime> _now;
    private readonly Dispatcher? _dispatcher;
    private readonly DispatcherTimer? _timer;
    private readonly List<Opening> _openings = new();
    // The windows looked at already, or there before the watch began.
    private readonly HashSet<IntPtr> _seen = new();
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
    /// <returns>The launch watched for, for <see cref="Drop"/>; null when there is nothing to watch for: no monitor, or
    /// nothing that tells the app's windows apart.</returns>
    public Opening? Watch(string name, IEnumerable<string> appKeys, IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return null;
        var keys = appKeys
            .Where(key => !string.IsNullOrEmpty(key) && !key.StartsWith("window:", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (keys.Count == 0) return null;

        if (!Watching) Begin();
        var watched = new Opening(name, keys, monitor, _now() + HowLong);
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

    /// <summary>Stops watching: every launch has had its half minute, or ClearStart closes.</summary>
    public void Stop()
    {
        _timer?.Stop();
        _openings.Clear();
        _seen.Clear();
        if (Watching && _changes != null) _changes.CollectionChanged -= Changed;
        Watching = false;
    }

    // The windows there now were not opened by this launch.
    private void Begin()
    {
        _seen.Clear();
        foreach (var (handle, _) in _windows()) _seen.Add(handle);
        if (_changes != null) _changes.CollectionChanged += Changed;
        Watching = true;
    }

    // Several windows usually come together; they are looked at in one go, once the change is through.
    private void Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!Watching || _checkQueued || _dispatcher == null) return;
        _checkQueued = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Check));
    }

    // The latest launch the window belongs to.
    private Opening? Match(IReadOnlyList<string> keys)
    {
        for (int i = _openings.Count - 1; i >= 0; i--)
        {
            foreach (string key in keys)
            {
                if (_openings[i].Keys.Contains(key, StringComparer.OrdinalIgnoreCase)) return _openings[i];
            }
        }
        return null;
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
        if (moved) Log.Info($"Asked a new window of '{opening.Name}' to move to the monitor it was opened from");
        else Log.Info($"Could not ask a new window of '{opening.Name}' to move to the monitor it was opened from (error {Marshal.GetLastWin32Error()})");
    }
}
