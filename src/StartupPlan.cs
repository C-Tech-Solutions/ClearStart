namespace ClearStart;

/// <summary>
/// How Windows' startup settings and ClearStart's record of them add up, and what a running ClearStart does about it.
/// Values only: nothing is read or written here, so that tests/StartupChecks can go through every case.
/// </summary>
internal static class StartupPlan
{
    internal enum Step
    {
        /// <summary>All is as it should be.</summary>
        None,
        /// <summary>Early startup is on and not on record: write it down.</summary>
        Remember,
        /// <summary>Early startup is not this copy's any more: take the record away.</summary>
        Forget,
        /// <summary>Have Windows start this copy afresh: early, or the ordinary way where that cannot be.</summary>
        SetUp,
    }

    /// <summary>What Windows is set to start at sign-in besides the shell: the sign-in task or the Run key entry.</summary>
    internal enum Ordinary
    {
        /// <summary>No ClearStart.</summary>
        Off,
        /// <summary>This copy, switched off by the user in Task Scheduler or in Windows' list of startup apps.</summary>
        SwitchedOff,
        ThisCopy,
        AnotherCopy,
    }

    /// <summary>
    /// Whenever Windows starts this copy at sign-in, it starts it early. An ordinary startup entry of this copy (from an
    /// earlier version, or from a time early startup could not be used) is replaced, and an entry that has gone while the
    /// record says it was on is put back: turning Start with Windows off takes the record away first, so it was not the
    /// user. Never over another shell, never in place of another copy of ClearStart, and never where the user switched
    /// this copy off in Windows' own lists.
    /// </summary>
    /// <param name="shell">
    /// The user's shell command in the registry, or null when there is none. This copy's own only while early startup can
    /// be used: otherwise the caller has taken it away already, without waiting for anything else.
    /// </param>
    /// <param name="recorded">True if the record says early startup is on for this copy.</param>
    /// <param name="command">This copy's shell command.</param>
    /// <param name="ordinary">The ordinary startup entry.</param>
    /// <param name="available">True if early startup can be used on this PC (<see cref="EarlyStartup.WhyNot"/>).</param>
    internal static Step Next(string? shell, bool recorded, string command, Ordinary ordinary, bool available)
    {
        bool on = string.Equals(shell, command, StringComparison.OrdinalIgnoreCase);
        // Another program is the shell, or another copy of ClearStart is started early.
        if (shell != null && !on) return recorded ? Step.Forget : Step.None;
        // It was early startup that started this copy, and nothing does now.
        if (!available) return !recorded ? Step.None : ordinary == Ordinary.Off ? Step.SetUp : Step.Forget;
        if (ordinary is Ordinary.AnotherCopy or Ordinary.SwitchedOff)
            return on == recorded ? Step.None : on ? Step.Remember : Step.Forget;
        // Beside early startup, an ordinary entry of this copy would start it twice.
        if (ordinary == Ordinary.ThisCopy) return Step.SetUp;
        if (on) return recorded ? Step.None : Step.Remember;
        return recorded ? Step.SetUp : Step.None;
    }
}
