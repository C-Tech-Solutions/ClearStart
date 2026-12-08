using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace ClearStart;

/// <summary>
/// Notices when the thread that draws the bars and the menus was kept from answering, and writes it in the log with
/// what was last clicked: a freeze somebody saw can then be found by its time, and its cause looked for.
///
/// A thread of its own asks the UI thread for an answer a few times a second and times the wait. The asking costs
/// next to nothing, and nothing is written while the answers come quickly.
/// </summary>
internal sealed class UiWatch : IDisposable
{
    /// <summary>How often the UI thread is asked.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(250);

    // What was clicked this long before the wait began can still be what caused it.
    private static readonly TimeSpan JustBefore = TimeSpan.FromSeconds(2);

    // A log that fills with these has stopped being useful: enough to see a pattern, then no more for this run.
    private const int MostReports = 200;

    private readonly Dispatcher _dispatcher;
    private readonly TimeSpan _worth;
    private readonly Action<string> _report;
    private readonly ManualResetEventSlim _stop = new();
    private volatile Input? _last;
    private int _reports;

    private sealed record Input(TimeSpan At, string What);

    /// <summary>Starts watching the thread it is made on.</summary>
    /// <param name="worth">The shortest wait worth a line in the log.</param>
    /// <param name="report">Where a line goes; the log, unless a test wants to read it.</param>
    public UiWatch(Dispatcher dispatcher, TimeSpan worth, Action<string>? report = null)
    {
        _dispatcher = dispatcher;
        _worth = worth;
        _report = report ?? Log.Info;
        InputManager.Current.PreProcessInput += OnInput;
        new Thread(Watch) { IsBackground = true, Name = "ClearStart UI watch" }.Start();
    }

    /// <summary>How many waits have been written down so far.</summary>
    internal int Reports => Math.Min(Volatile.Read(ref _reports), MostReports);

    private void Watch()
    {
        while (!_stop.Wait(Every))
        {
            var asked = Now();
            try
            {
                if (_dispatcher.HasShutdownStarted) return;
                _dispatcher.Invoke(static () => { }, DispatcherPriority.Send);
            }
            catch
            {
                // The UI thread is closing down: there is nothing left to watch.
                return;
            }

            var answered = Now();
            var waited = answered - asked;
            if (waited < _worth || _stop.IsSet) continue;
            int count = Interlocked.Increment(ref _reports);
            if (count > MostReports) continue;

            string line = $"The bars did not answer for {waited.TotalMilliseconds:0} ms";
            if (_last is { } input && answered - input.At is var ago && ago <= waited + JustBefore)
            {
                line += $"; {input.What}, {ago.TotalSeconds:0.0} s before they answered again";
            }
            if (count == MostReports) line += " (no more of these are written down in this run)";
            _report(line);
        }
    }

    /// <summary>Remembers the last click, key press or turn of the wheel, and what it was on.</summary>
    private void OnInput(object sender, PreProcessInputEventArgs e)
    {
        var input = e.StagingItem.Input;
        string? what = null;
        if (input.RoutedEvent == Mouse.PreviewMouseDownEvent && input is MouseButtonEventArgs down)
        {
            what = $"{down.ChangedButton} button down";
        }
        else if (input.RoutedEvent == Mouse.PreviewMouseUpEvent && input is MouseButtonEventArgs up)
        {
            what = $"{up.ChangedButton} button up";
        }
        else if (input.RoutedEvent == Mouse.PreviewMouseWheelEvent)
        {
            what = "wheel turned";
        }
        else if (input.RoutedEvent == Keyboard.PreviewKeyDownEvent)
        {
            // Not which key: the log is no place for what somebody typed.
            what = "key pressed";
        }
        if (what == null) return;

        // This early the event has not been given its source yet: it goes to what the mouse or the keyboard is on.
        Saw(what, input.Source ?? input.Device?.Target);
    }

    /// <summary>Something was done to one of ClearStart's windows just now.</summary>
    internal void Saw(string what, object? target) => _last = new Input(Now(), what + Where(target));

    /// <summary>The kind of thing something is, and which of ClearStart's own parts or windows it is in. No names.</summary>
    private static string Where(object? target)
    {
        if (target is not DependencyObject at) return "";
        string kind = at.GetType().Name;
        for (var up = Parent(at); up != null; up = Parent(up))
        {
            if (up is Window || up.GetType().Namespace == typeof(UiWatch).Namespace) return $" on {kind} in {up.GetType().Name}";
        }
        return " on " + kind;
    }

    private static DependencyObject? Parent(DependencyObject at) =>
        (at is Visual or Visual3D ? VisualTreeHelper.GetParent(at) : null) ?? LogicalTreeHelper.GetParent(at);

    /// <summary>A clock that stands still while the PC sleeps: a night asleep is not a wait.</summary>
    private static TimeSpan Now()
    {
        QueryUnbiasedInterruptTime(out ulong time);
        // In units of 100 nanoseconds, which is what a TimeSpan counts in.
        return TimeSpan.FromTicks((long)time);
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong time);

    public void Dispose()
    {
        // Not waited for: the thread may itself be waiting for this one to answer.
        _stop.Set();
        InputManager.Current.PreProcessInput -= OnInput;
    }
}
