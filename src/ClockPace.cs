namespace ClearStart;

/// <summary>When a bar's clock next has something new to show.</summary>
internal static class ClockPace
{
    // Windows' timers go by a count that can run some 16 ms behind the clock, so a tick asked for at the turn of
    // the minute itself can come just before it and find the old time. Asked for this much later, it finds the new
    // one; and one that still came early is asked for again, a few milliseconds on.
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// How long until the time shown changes: until the next second where seconds are shown, and until the next
    /// minute where they are not.
    /// </summary>
    public static TimeSpan Until(DateTime now, bool seconds)
    {
        long turn = seconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        return TimeSpan.FromTicks(turn - now.Ticks % turn) + After;
    }
}
