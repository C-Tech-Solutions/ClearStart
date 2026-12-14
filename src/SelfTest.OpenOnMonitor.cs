namespace ClearStart;

// Apps opening on the monitor they were opened from, worked out on made-up windows and monitors: nothing is opened
// and no window is moved.
internal static partial class SelfTest
{
    private static List<string> CheckOpenOnMonitor(List<string> errors, ShellHost host)
    {
        var steps = new List<string>();

        // The switch: on unless the settings file says otherwise, and with it off the app is opened with no monitor named.
        if (!Settings.Parse("{}").Taskbar.OpenOnClickedMonitor ||
            Settings.Parse("""{"taskbar":{"openOnClickedMonitor":false}}""").Taskbar.OpenOnClickedMonitor)
        {
            errors.Add("Open on monitor: the switch is not on by default, or not off when the settings file says so");
        }
        var taskbar = Settings.Current.Taskbar;
        bool wasOn = taskbar.OpenOnClickedMonitor;
        try
        {
            IntPtr asked = new(-1), clicked = new(201);
            foreach (bool on in new[] { true, false })
            {
                taskbar.OpenOnClickedMonitor = on;
                host.OpenOn(clicked, "A", new[] { "file:C:\\Apps\\a.exe" }, monitor => { asked = monitor; return true; });
                if (asked != (on ? clicked : IntPtr.Zero))
                {
                    errors.Add($"Open on monitor: with the switch {(on ? "on" : "off")} the app was opened on {asked}");
                }
            }
        }
        finally
        {
            taskbar.OpenOnClickedMonitor = wasOn;
        }
        steps.Add("on unless switched off; off, the app is opened where Windows puts it");
        static Native.RECT Rect(int left, int top, int right, int bottom) =>
            new() { Left = left, Top = top, Right = right, Bottom = bottom };
        static string Text(Native.RECT r) => $"{r.Left},{r.Top},{r.Right},{r.Bottom}";

        // Where a window goes: the same size, its middle at the same share of the other work area, all of it inside.
        var from = Rect(0, 0, 1920, 1040);
        var smaller = Rect(1920, 0, 3200, 984);
        var middle = LaunchWatch.Fit(Rect(560, 220, 1360, 820), from, smaller);
        if (Text(middle) != Text(Rect(2160, 192, 2960, 792)))
        {
            errors.Add($"Open on monitor: a window in the middle went to {Text(middle)}, not the middle of the other work area");
        }
        var corner = LaunchWatch.Fit(Rect(-20, 900, 780, 1500), from, smaller);
        if (Text(corner) != Text(Rect(1920, 384, 2720, 984)))
        {
            errors.Add($"Open on monitor: a window over the edge went to {Text(corner)}, not all inside the other work area");
        }
        var big = LaunchWatch.Fit(Rect(0, 0, 1900, 1040), from, smaller);
        if (Text(big) != Text(smaller))
        {
            errors.Add($"Open on monitor: a window bigger than the other work area went to {Text(big)}, not made to fit it");
        }
        var left = Rect(-1280, 0, 0, 984);
        var toLeft = LaunchWatch.Fit(Rect(1520, 100, 1920, 400), from, left);
        if (toLeft.Width != 400 || toLeft.Height != 300 || toLeft.Right != 0 || toLeft.Left < left.Left)
        {
            errors.Add($"Open on monitor: a window at the right edge went to {Text(toLeft)} on a monitor to the left");
        }
        steps.Add("a window keeps its size and its place as a share of the screen, made smaller only to fit");

        // The watch, on made-up windows. Each is a handle and what tells its app apart.
        var windows = new List<(IntPtr Handle, IReadOnlyList<string> Keys)>
        {
            (new IntPtr(1), new[] { "file:C:\\Apps\\a.exe" }),
            (new IntPtr(2), new[] { "id:App.B" }),
        };
        var moves = new List<string>();
        DateTime now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        IntPtr one = new(101), two = new(102);
        var watch = new LaunchWatch(
            () => windows.Select(w => (w.Handle, (Func<IReadOnlyList<string>>)(() => w.Keys))),
            null, (handle, opening) => moves.Add($"{handle}>{(opening.Monitor == one ? "one" : "two")}"), () => now, null);
        void Add(int handle, params string[] keys) => windows.Add((new IntPtr(handle), keys));
        string Moved()
        {
            watch.Check();
            string list = string.Join(" ", moves);
            moves.Clear();
            return list;
        }

        // Nothing to watch for: no monitor, or only what names a single window.
        if (watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, IntPtr.Zero) != null ||
            watch.Watch("A", new[] { "window:1" }, one) != null || watch.Watching)
        {
            errors.Add("Open on monitor: a launch with no monitor, or nothing to tell its windows apart, was watched for");
        }
        steps.Add("no monitor or nothing to tell the app's windows apart: nothing watched");

        // Only the app's new windows are moved, each once; one there before the launch, and other apps', are not.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        Add(3, "file:c:\\apps\\A.EXE");
        Add(4, "file:C:\\Apps\\c.exe");
        string moved = Moved();
        if (moved != "3>one") errors.Add($"Open on monitor: after a launch of A the moves were '{moved}', not '3>one'");
        moved = Moved();
        if (moved != "") errors.Add($"Open on monitor: a window was moved twice ('{moved}')");
        steps.Add("only the app's new windows are moved, each once");

        // A later launch of the same app from the other monitor: its windows go there.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, two);
        Add(5, "file:C:\\Apps\\a.exe");
        moved = Moved();
        if (moved != "5>two") errors.Add($"Open on monitor: after A was opened again from the other monitor the moves were '{moved}', not '5>two'");
        steps.Add("a later launch of the same app wins");

        // Two apps at once, and a window that could be either's goes with the later launch.
        watch.Watch("B", new[] { "id:App.B" }, one);
        Add(6, "id:App.B");
        Add(7, "file:C:\\Apps\\a.exe");
        Add(8, "file:C:\\Apps\\a.exe", "id:App.B");
        moved = Moved();
        if (moved != "6>one 7>two 8>one") errors.Add($"Open on monitor: with A and B opened the moves were '{moved}', not '6>one 7>two 8>one'");
        steps.Add("two apps opened at once each go to their own monitor");

        // A window known only by the program it says starts it goes with that program's launch, but never ahead of a
        // launch of its own program: a helper opened on one monitor keeps its window there after its parent opens on
        // the other.
        watch.Watch("Helper", new[] { "file:C:\\Apps\\helper.exe" }, one);
        watch.Watch("Parent", new[] { "file:C:\\Apps\\parent.exe" }, two);
        windows.Add((new IntPtr(15), new WindowKeys(new[] { "id:Helper.Window", "file:C:\\Apps\\helper.exe", "file:C:\\Apps\\parent.exe" }) { Telling = 2 }));
        windows.Add((new IntPtr(16), new WindowKeys(new[] { "id:Parent.Window", "file:C:\\Apps\\web.exe", "file:C:\\Apps\\parent.exe" }) { Telling = 2 }));
        moved = Moved();
        if (moved != "15>one 16>two") errors.Add($"Open on monitor: with a helper and its parent opened the moves were '{moved}', not '15>one 16>two'");
        steps.Add("the program a window says starts it counts only after the window's own program");

        // A window whose program cannot be asked about is passed over.
        windows.Add((new IntPtr(9), null!));
        moved = Moved();
        if (moved != "") errors.Add($"Open on monitor: a window that could not be asked about gave the moves '{moved}'");

        // Half a minute on, the launches are over, and windows that come then stay where they open.
        now += LaunchWatch.HowLong;
        Add(10, "file:C:\\Apps\\a.exe");
        moved = Moved();
        if (moved != "" || watch.Watching) errors.Add($"Open on monitor: after half a minute the moves were '{moved}', watching={watch.Watching}");
        steps.Add("after half a minute nothing more is moved");

        // A launch after that watches afresh: window 10, there before it, stays.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        Add(11, "file:C:\\Apps\\a.exe");
        moved = Moved();
        if (moved != "11>one") errors.Add($"Open on monitor: a launch after the watch ended gave the moves '{moved}', not '11>one'");
        watch.Stop();

        // A launch that did not happen after all is dropped.
        var dropped = watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        watch.Drop(dropped);
        Add(12, "file:C:\\Apps\\a.exe");
        moved = Moved();
        if (moved != "" || watch.Watching) errors.Add($"Open on monitor: a dropped launch gave the moves '{moved}', watching={watch.Watching}");

        // A later launch of the same app that failed leaves the earlier one as it was.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        watch.Drop(watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, two));
        Add(13, "file:C:\\Apps\\a.exe");
        moved = Moved();
        if (moved != "13>one") errors.Add($"Open on monitor: after a later launch of A failed the moves were '{moved}', not '13>one'");
        watch.Stop();
        steps.Add("a launch that failed is dropped, and an earlier one of the same app still holds");

        // A one-window app answers with its window that was open already, brought to the front: that one is moved, once.
        // Another app's window brought up is not.
        string Raised(params int[] handles)
        {
            foreach (int handle in handles) watch.BroughtUp(new IntPtr(handle));
            string list = string.Join(" ", moves);
            moves.Clear();
            return list;
        }
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, two);
        moved = Raised(2, 1, 1);
        if (moved != "1>two") errors.Add($"Open on monitor: with A's open window brought up after a launch the moves were '{moved}', not '1>two'");
        watch.Stop();
        steps.Add("a one-window app's open window, brought to the front by the app, is moved once");

        // An app that answered with a new window: its open window brought up after that stays. And a new window brought
        // up before it is looked at is moved by the look, once.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        Add(14, "file:C:\\Apps\\a.exe");
        moved = Raised(14) + "|" + Moved() + "|" + Raised(1);
        if (moved != "|14>one|") errors.Add($"Open on monitor: with a new window of A and then its open one brought up the moves were '{moved}', not '|14>one|'");
        watch.Stop();
        steps.Add("an app that opened a new window: its open windows stay where they are");

        // Brought up too long after the click: more likely by hand, and it stays.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, one);
        now += LaunchWatch.BroughtUpWithin;
        moved = Raised(1);
        if (moved != "") errors.Add($"Open on monitor: A's open window brought up {LaunchWatch.BroughtUpWithin.TotalSeconds:0} s after the launch gave the moves '{moved}'");
        watch.Stop();
        steps.Add($"an open window brought up {LaunchWatch.BroughtUpWithin.TotalSeconds:0} s or more after the click stays");

        // The window the closing start menu gives the focus back to came up by itself, and stays; another of the app's
        // windows that the app brings up is still moved.
        watch.Watch("A", new[] { "file:C:\\Apps\\a.exe" }, two, new IntPtr(1));
        moved = Raised(1, 3);
        if (moved != "3>two") errors.Add($"Open on monitor: with the focus given back to A's window 1 the moves were '{moved}', not '3>two'");
        watch.Stop();
        steps.Add("the window given the focus back when the start menu closes stays");

        // A Store desktop app's window often names no app id itself; it is told apart by its Store app's, like its pin.
        // ClearStart is no Store app; Windows' own Store parts that run are (another user's cannot be asked).
        if (Native.PackageAppIdOf((uint)Environment.ProcessId) is { } own)
        {
            errors.Add($"Open on monitor: ClearStart was given the Store app id '{own}'");
        }
        var storeIds = new List<string>();
        foreach (string name in new[] { "StartMenuExperienceHost", "SearchHost", "TextInputHost", "ShellExperienceHost" })
        {
            foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
            {
                using (process)
                {
                    string? id = Native.PackageAppIdOf((uint)process.Id);
                    if (id == null) continue;
                    if (!id.Contains('!')) errors.Add($"Open on monitor: {name} gave the Store app id '{id}'");
                    else storeIds.Add(name);
                }
            }
        }
        steps.Add(storeIds.Count > 0
            ? $"a Store app's program gives its app id ({string.Join(", ", storeIds.Distinct())}), ClearStart none"
            : "ClearStart gives no Store app id; no Store app's program could be asked");

        return steps;
    }
}
