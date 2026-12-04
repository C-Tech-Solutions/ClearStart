using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace ClearStart;

internal static partial class SelfTest
{
    /// <summary>
    /// The apps pinned to Windows' own Start menu, which File Explorer's "Pin to Start" adds to: Windows' answer read
    /// from made-up text; this PC's list asked for, which only a signed-in desktop gets; made-up lists followed, so
    /// that only what is new in Windows is pinned here; lists brought over to start menu pins of ClearStart's own,
    /// each app only once and on every monitor; and the watch, on a folder of the self-test's own standing in for
    /// Windows'. The pins are changed in memory and put back: nothing is saved, and nothing is pinned in Windows. The
    /// report says how many pins this PC has, not which apps they are.
    /// </summary>
    private static async Task<object> CheckWindowsStartPinsAsync(ShellHost host, string directory, List<string> errors)
    {
        var found = new Dictionary<string, object?>();

        // Windows' answer: a shortcut named from a folder Windows knows by name, a Store app, a desktop app by its ID,
        // a pinned web page, the first shortcut again, and two entries that say nothing.
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string tool = @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Tool.lnk";
        string answer = "{\"pinnedList\":[" +
            "{\"desktopAppLink\":" + System.Text.Json.JsonSerializer.Serialize(tool) + "}," +
            "{\"packagedAppId\":\"" + SettingsAppId + "\"}," +
            "{\"desktopAppId\":\"Some.Desktop.App\"}," +
            "{\"secondaryTile\":{\"tileId\":\"a-web-page\",\"displayName\":\"A web page\"}}," +
            "{\"desktopAppLink\":" + System.Text.Json.JsonSerializer.Serialize(tool.ToUpperInvariant()) + "}," +
            "{\"desktopAppLink\":\"  \"},7]}";
        var wantedPins = new[]
        {
            Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs\Tool.lnk"),
            AppCatalog.AppsFolderPrefix + SettingsAppId,
            AppCatalog.AppsFolderPrefix + "Some.Desktop.App",
        };
        var read = WindowsStartPins.PathsOf(answer);
        if (read == null || !read.SequenceEqual(wantedPins, StringComparer.OrdinalIgnoreCase))
            errors.Add($"Windows Start pins: Windows' answer read as {(read == null ? "no list" : string.Join(" | ", read))}, not {string.Join(" | ", wantedPins)}");
        if (WindowsStartPins.PathsOf("{\"pinnedList\":[]}") is not { Count: 0 })
            errors.Add("Windows Start pins: an empty list is not read as one");
        foreach (string notAList in new[] { "", "Element not found.", "[]", "{}", "{\"pinnedList\":7}", "{\"pinnedList\":[" })
        {
            if (WindowsStartPins.PathsOf(notAList) != null)
                errors.Add($"Windows Start pins: '{notAList}' was read as a list of pins");
        }

        // This PC's own list. Windows only answers in a signed-in desktop session, so no answer is not a failure.
        long reading = Stopwatch.GetTimestamp();
        var listed = await Task.Run(WindowsStartPins.Read);
        found["readMs"] = Math.Round(Stopwatch.GetElapsedTime(reading).TotalMilliseconds);
        found["listed"] = listed?.Count;
        if (listed != null)
        {
            found["storeApps"] = listed.Count(path => path.StartsWith(AppCatalog.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase));
            found["shortcuts"] = listed.Count(path => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase));
            found["shortcutsThere"] = listed.Count(path => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path));
        }
        found["windowsFolder"] = Directory.Exists(WindowsStartPins.StateFolder);

        found["watch"] = await CheckWindowsStartPinWatchAsync(directory, errors);

        // Pins of ClearStart's own, put back after.
        var apps = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
        string? shortcut = AShortcut();
        if (apps.Count < 5 || shortcut == null)
        {
            found["broughtOver"] = $"skipped: {apps.Count} app(s) in the list, {(shortcut == null ? "no" : "a")} shortcut to copy";
            return found;
        }
        string Copy(string into, string name)
        {
            string to = Path.Combine(directory, "windows-start-pins", into, name);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(shortcut, to, overwrite: true);
            return to;
        }
        string here = Copy("here", "Tool.lnk"), there = Copy("windows", "Tool.lnk"), webApp = Copy("windows", "Tool web app.lnk");

        var start = Settings.Current.StartMenu;
        var taskbar = Settings.Current.Taskbar;
        var pins = host.Pins;
        var before = (start.Pinned?.ToList(), start.PinFolders, start.TileSizes, start.TilePlaces, start.PinsPerMonitor,
            start.FollowWindowsPins, start.WindowsPinsSeen, taskbar.Monitors);
        string Numbers(IEnumerable<string> paths, IList<string> wanted) => string.Join(" ",
            paths.Select(path => wanted.ToList().FindIndex(w => string.Equals(w, path, StringComparison.OrdinalIgnoreCase))));
        void Pinned(params string[] paths)
        {
            start.Pinned = paths.ToList();
            start.PinFolders = null;
            start.TileSizes = null;
            start.TilePlaces = null;
            pins.ReloadStart();
        }
        try
        {
            taskbar.Monitors = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
            start.PinsPerMonitor = false;

            // Brought over: two apps pinned already, one of them in a folder, and a shortcut. Windows has the app in
            // the folder, the same shortcut in another folder, and the same program under a name of its own, as a web
            // app is; two apps more, and one that is not there.
            start.Pinned = new List<string> { apps[0], apps[1], apps[2], here };
            start.PinFolders = new List<PinFolderEntry> { new() { Name = "Tools", Items = new List<string> { apps[1], apps[2] } } };
            start.TileSizes = null;
            start.TilePlaces = null;
            pins.ReloadStart();
            var windows = new[] { apps[1], there, apps[3], Path.Combine(directory, "not there.lnk"), webApp, apps[4] };
            int added = pins.BringOverToStart(windows).Count;
            int again = pins.BringOverToStart(windows).Count;
            found["broughtOver"] = added;
            found["broughtOverAgain"] = again;
            var wanted = new List<string> { apps[0], apps[1], apps[2], here, apps[3], webApp, apps[4] };
            var now = pins.StartPins.Select(pin => pin.Path).ToList();
            if (added != 3 || again != 0 || !now.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"Windows Start pins: bringing them over pinned {added}, then {again}, and the menu has " +
                    $"{Numbers(now, wanted)}, not 3, then 0, and 0 1 2 3 4 5 6");
            }
            if (start.Pinned is not { } kept || !kept.SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
                errors.Add("Windows Start pins: the settings do not list the pins brought over as the menu has them");
            if (pins.Start.OfType<PinFolder>().SingleOrDefault() is not { Items.Count: 2 })
                errors.Add("Windows Start pins: the folder did not keep its two apps when pins were brought over");
            var spots = pins.Start.Select(tile => tile.Spot).ToList();
            if (spots.Any(spot => spot == null) || spots.Distinct().Count() != spots.Count)
                errors.Add("Windows Start pins: the tiles brought over did not each get a place of their own");

            // With the pinned apps chosen for each monitor: a monitor with a choice of its own shows what comes over
            // too, and one that shows them all goes on doing that. With the choosing off, the choice is left as it is.
            const string chosenOn = @"\\.\DISPLAY91", allOn = @"\\.\DISPLAY92";
            Pinned(apps[0], apps[1]);
            taskbar.EnsureMonitor(chosenOn).StartPins = new List<string> { apps[0] };
            taskbar.EnsureMonitor(allOn);
            start.PinsPerMonitor = true;
            pins.BringOverToStart(new[] { apps[2], apps[0] });
            string chosen = Numbers(taskbar.ForMonitor(chosenOn)?.StartPins ?? new List<string>(), apps);
            if (chosen != "0 2" || taskbar.ForMonitor(allOn)?.StartPins != null)
            {
                errors.Add($"Windows Start pins: a monitor that showed app 0 shows {chosen} after app 2 came over, not 0 2; " +
                    $"the one that shows them all has {(taskbar.ForMonitor(allOn)?.StartPins == null ? "no" : "a")} choice");
            }
            start.PinsPerMonitor = false;
            pins.BringOverToStart(new[] { apps[3] });
            chosen = Numbers(taskbar.ForMonitor(chosenOn)?.StartPins ?? new List<string>(), apps);
            if (chosen != "0 2") errors.Add($"Windows Start pins: with the choosing off, a monitor's choice became {chosen}, not 0 2");
            found["onEveryMonitor"] = chosen;

            // Followed: an empty first answer is not kept; the first list seen pins nothing; an app pinned in Windows
            // after that is pinned here; unpinned here it stays away; unpinned in Windows and pinned there again it
            // comes back; an empty answer is not believed; and nothing comes over once following is off.
            var steps = new List<string>();
            void Follow(string what, string wantedPinned, int wantedSeen, params string[] windowsPins)
            {
                host.WindowsStartPinsRead(windowsPins);
                string have = Numbers(pins.StartPins.Select(pin => pin.Path), apps);
                int seen = start.WindowsPinsSeen?.Count ?? -1;
                steps.Add($"{what}: {have}; seen {seen}");
                if (have != wantedPinned || seen != wantedSeen)
                    errors.Add($"Windows Start pins ({what}): pinned {have} with {seen} seen, not {wantedPinned} with {wantedSeen}");
            }
            taskbar.Monitors = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
            Pinned(apps[0]);
            start.FollowWindowsPins = true;
            start.WindowsPinsSeen = null;
            Follow("an empty first answer", "0", -1);
            Follow("the first list", "0", 2, apps[1], apps[2]);
            Follow("an app pinned in Windows", "0 3", 3, apps[1], apps[2], apps[3]);
            pins.UnpinFromStart(apps[3]);
            Follow("unpinned here", "0", 3, apps[1], apps[2], apps[3]);
            Follow("unpinned in Windows", "0", 2, apps[1], apps[2]);
            Follow("pinned in Windows again", "0 3", 3, apps[2], apps[3], apps[1]);
            Follow("an empty answer", "0 3", 3);
            Follow("the same list after it", "0 3", 3, apps[1], apps[2], apps[3]);
            Follow("one pinned here already", "0 3", 4, apps[1], apps[2], apps[3], apps[0]);
            start.FollowWindowsPins = false;
            Follow("with following off", "0 3", 4, apps[1], apps[2], apps[3], apps[0], apps[4]);
            found["followed"] = steps;
        }
        finally
        {
            (start.Pinned, start.PinFolders, start.TileSizes, start.TilePlaces, start.PinsPerMonitor,
                start.FollowWindowsPins, start.WindowsPinsSeen, taskbar.Monitors) = before;
            pins.ReloadStart();
        }
        return found;
    }

    /// <summary>
    /// The watch, on a folder of the self-test's own with its times cut short: Windows' file written a few times in a
    /// row brings one read, another file none; a read that fails is tried again, three times and no more; a change
    /// while the pins are being read brings a read after it; and a read can be asked for.
    /// </summary>
    private static async Task<object> CheckWindowsStartPinWatchAsync(string directory, List<string> errors)
    {
        string folder = Path.Combine(directory, "windows-start-pin-watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "start2.bin");
        File.WriteAllText(file, "pins");

        int reads = 0, failing = 0, takes = 0;
        var handed = new List<int>();
        List<string>? Read()
        {
            int read = Interlocked.Increment(ref reads);
            if (takes > 0) Thread.Sleep(takes);
            if (Volatile.Read(ref failing) > 0)
            {
                Interlocked.Decrement(ref failing);
                return null;
            }
            return Enumerable.Range(0, read).Select(i => "pin " + i).ToList();
        }
        async Task<bool> Until(Func<bool> done, int ms)
        {
            for (int waited = 0; waited < ms && !done(); waited += 50) await Task.Delay(50);
            return done();
        }
        var steps = new Dictionary<string, object?>();
        using (var watch = new WindowsStartPinWatch(Read, pins => handed.Add(pins.Count), Dispatcher.CurrentDispatcher,
            folder, settle: TimeSpan.FromMilliseconds(300), retryAfter: TimeSpan.FromMilliseconds(300)))
        {
            if (!watch.Watches) errors.Add("Windows Start pins: a folder that is there is not watched");
            await Task.Delay(600);
            if (reads != 0) errors.Add($"Windows Start pins: {reads} read(s) before anything changed");

            // Written three times in a row, as one change: one read, once it is left alone.
            for (int i = 0; i < 3; i++)
            {
                File.WriteAllText(file, "pins " + i);
                await Task.Delay(60);
            }
            await Until(() => handed.Count >= 1, 5000);
            await Task.Delay(900);
            steps["afterAChange"] = reads;
            if (reads != 1 || handed.Count != 1)
                errors.Add($"Windows Start pins: the file written three times in a row brought {reads} read(s) and {handed.Count} list(s), not one of each");

            // Another file in the folder is not Windows' list.
            File.WriteAllText(Path.Combine(folder, "settings.dat"), "something else");
            await Task.Delay(900);
            if (reads != 1) errors.Add("Windows Start pins: another file in the folder brought a read");

            // A read that fails is tried again: two failures, then the list.
            int readsBefore = reads, handedBefore = handed.Count;
            failing = 2;
            File.WriteAllText(file, "pins again");
            await Until(() => handed.Count > handedBefore, 6000);
            await Task.Delay(900);
            steps["afterTwoFailures"] = reads - readsBefore;
            if (reads - readsBefore != 3 || handed.Count - handedBefore != 1)
                errors.Add($"Windows Start pins: two failed reads brought {reads - readsBefore} read(s) and {handed.Count - handedBefore} list(s), not three and one");

            // One that goes on failing is given up on after three more tries.
            readsBefore = reads;
            handedBefore = handed.Count;
            failing = 100;
            watch.ReadNow();
            await Until(() => reads - readsBefore >= 1 + WindowsStartPinWatch.Retries, 6000);
            await Task.Delay(1200);
            steps["whileFailing"] = reads - readsBefore;
            if (reads - readsBefore != 1 + WindowsStartPinWatch.Retries || handed.Count != handedBefore)
                errors.Add($"Windows Start pins: a read that goes on failing was tried {reads - readsBefore} time(s), not {1 + WindowsStartPinWatch.Retries}");
            failing = 0;

            // A change while the pins are being read: what was read may be from before it, so they are read again.
            readsBefore = reads;
            handedBefore = handed.Count;
            takes = 700;
            watch.ReadNow();
            await Until(() => reads > readsBefore, 3000);
            File.WriteAllText(file, "pins while reading");
            await Until(() => reads - readsBefore >= 2 && handed.Count - handedBefore >= 2, 6000);
            await Task.Delay(1500);
            takes = 0;
            steps["changedWhileReading"] = reads - readsBefore;
            if (reads - readsBefore != 2 || handed.Count - handedBefore != 2)
                errors.Add($"Windows Start pins: a change while reading brought {reads - readsBefore} read(s) and {handed.Count - handedBefore} list(s), not two of each");
        }

        // Stopped: a change brings nothing more.
        int after = reads;
        File.WriteAllText(file, "pins after");
        await Task.Delay(900);
        if (reads != after) errors.Add("Windows Start pins: a change brought a read after the watch was stopped");
        Directory.Delete(folder, recursive: true);

        // No folder: nothing is watched, and a read can still be asked for.
        int asked = 0;
        using (var watch = new WindowsStartPinWatch(() => { Interlocked.Increment(ref asked); return new List<string>(); },
            _ => { }, Dispatcher.CurrentDispatcher, folder))
        {
            if (watch.Watches) errors.Add("Windows Start pins: a folder that is not there counts as watched");
            watch.ReadNow();
            await Until(() => asked > 0, 3000);
            if (asked != 1) errors.Add($"Windows Start pins: asked for, the pins were read {asked} time(s), not once");
        }
        return steps;
    }
}
