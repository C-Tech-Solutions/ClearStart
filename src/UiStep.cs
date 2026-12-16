namespace ClearStart;

/// <summary>
/// What the UI thread says it is doing, for <see cref="UiWatch"/> to write down when the bars did not answer. Only
/// the steps that can wait on another program say so: docking a bar, and the window messages the docking code in
/// the shell library answers. Saying so costs a field written twice, so it is done whether anybody reads it or not.
/// </summary>
internal static class UiStep
{
    // A step this long is worth a line in the log, as a wait this long is to UiWatch.
    private static readonly TimeSpan Worth = TimeSpan.FromMilliseconds(300);

    // Enough lines about slow window messages to see a pattern, then no more for this run.
    private const int MostLines = 100;

    private static volatile string? _now;
    private static volatile int _message;
    private static int _lines;

    /// <summary>The step the UI thread is in, if it is in one that says so. Read from any thread.</summary>
    public static string? Now => _now ?? (_message is var message and not 0 ? $"a taskbar's window message 0x{message:X4}" : null);

    /// <summary>Says what the UI thread is about to do, until the returned value is disposed of.</summary>
    public static Step Begin(string what)
    {
        var step = new Step(_now);
        _now = what;
        return step;
    }

    /// <summary>Says which window message a bar is about to answer. Give what it returns to <see cref="LeaveMessage"/>.</summary>
    public static int EnterMessage(int message)
    {
        int before = _message;
        _message = message;
        return before;
    }

    /// <summary>The message is answered. One message can come while another is being answered, so the other is put back.</summary>
    public static void LeaveMessage(int before) => _message = before;

    /// <summary>Whether answering one window message took long enough to be written down, and this run still writes them down.</summary>
    public static bool WorthALine(TimeSpan took) => took >= Worth && Interlocked.Increment(ref _lines) <= MostLines;

    internal readonly struct Step(string? before) : IDisposable
    {
        public void Dispose() => _now = before;
    }
}
