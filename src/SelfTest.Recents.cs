using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ManagedShell.ShellFolders;

namespace ClearStart;

// The recent apps and files above All apps. The menu is tried with recent files of the self-test's own, in a folder of
// its own, and with two apps of the list as the recent ones, in memory only: none of the PC's recent files is shown,
// nothing is opened, and no app's name is kept in the report. Windows' real list of recent items is read once; only
// how many it has is kept.
internal static partial class SelfTest
{
    private static async Task<object> CheckRecentAsync(ShellHost host, string directory, List<string> errors)
    {
        var steps = new List<string>();
        void Expect(bool ok, string what)
        {
            steps.Add((ok ? "" : "NOT SO: ") + what);
            if (!ok) errors.Add("Recent: not so: " + what);
        }

        // Kept newest first, each once, no more than are kept.
        var kept = Settings.Parse("{}").StartMenu;
        bool first = Recents.Remember(kept, "A");
        bool again = Recents.Remember(kept, "a");
        Recents.Remember(kept, "B");
        Recents.Remember(kept, "a");
        Expect(first && !again && string.Join("|", kept.RecentApps ?? new()) == "a|B",
            $"an app opened goes first, once: {string.Join("|", kept.RecentApps ?? new())}");
        for (int number = 0; number < Recents.Kept + 3; number++) Recents.Remember(kept, $"app {number}");
        Expect(kept.RecentApps?.Count == Recents.Kept && kept.RecentApps?[0] == $"app {Recents.Kept + 2}",
            $"no more than {Recents.Kept} are kept, the oldest go");

        // The settings file's own words for them.
        var defaults = Settings.Parse("{}").StartMenu;
        var off = Settings.Parse("""{"startMenu":{"showRecentApps":false,"showRecentFiles":false,"recentApps":["x"]}}""").StartMenu;
        Expect(defaults.ShowRecentApps && defaults.ShowRecentFiles && defaults.RecentApps == null
            && !off.ShowRecentApps && !off.ShowRecentFiles && off.RecentApps?.SingleOrDefault() == "x",
            "both are shown unless the settings file has startMenu.showRecentApps or showRecentFiles as false");
        Expect(!Settings.Write(Settings.Parse("{}")).Contains("\"recentApps\"", StringComparison.Ordinal),
            "with no app kept yet, the settings file has no list of them");
        var counts = Settings.Parse("""{"startMenu":{"recentAppsCount":7,"recentFilesCount":2}}""").StartMenu;
        var outside = Settings.Parse("""{"startMenu":{"recentAppsCount":0,"recentFilesCount":99}}""").StartMenu;
        Expect(defaults.RecentAppsCount == Recents.ShownAtFirst && defaults.RecentFilesCount == Recents.ShownAtFirst
            && counts.RecentAppsCount == 7 && counts.RecentFilesCount == 2
            && outside.RecentAppsCount == 1 && outside.RecentFilesCount == Recents.MostShown,
            $"the menu shows {Recents.ShownAtFirst} of each unless startMenu.recentAppsCount or recentFilesCount ask for 1 to {Recents.MostShown}");

        // Which of the apps kept are shown: those in the list of apps, as many as the menu shows.
        var listed = host.Apps.Apps
            .Select(app => (App: (ShellItem)app, Key: AppCatalog.PinPath(app)))
            .Where(entry => !string.IsNullOrEmpty(entry.Key))
            .DistinctBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            // The rows are told apart by name below: two apps of the same name would look like one.
            .DistinctBy(entry => entry.App.DisplayName ?? "", StringComparer.OrdinalIgnoreCase)
            .Take(Recents.ShownAtFirst + 2)
            .ToList();
        if (listed.Count < Recents.ShownAtFirst + 1)
        {
            steps.Add($"the recent apps: not tried, the list has {listed.Count} apps");
            return new { steps };
        }
        var (appA, keyA) = (listed[0].App, listed[0].Key!);
        var (appB, keyB) = (listed[1].App, listed[1].Key!);
        var shown = Recents.Apps(new[] { keyB, "not an app of the list", keyA.ToUpperInvariant(), keyB }, host.Apps.Apps,
            Recents.ShownAtFirst);
        Expect(shown.Count == 2 && ReferenceEquals(shown[0], appB) && ReferenceEquals(shown[1], appA),
            "the apps kept are found in the list by their keys, each once and in their order; one not in it is left out");
        var allKept = listed.Select(entry => entry.Key!).ToList();
        int appsAtFirst = Recents.Apps(allKept, host.Apps.Apps, Recents.ShownAtFirst).Count;
        int appsAskedFor = Recents.Apps(allKept, host.Apps.Apps, 2).Count;
        int appsMost = Recents.Apps(allKept, host.Apps.Apps, Recents.MostShown).Count;
        Expect(appsAtFirst == Recents.ShownAtFirst && appsAskedFor == 2 && appsMost == allKept.Count,
            $"no more apps are shown than asked for: {appsAtFirst} of {Recents.ShownAtFirst}, {appsAskedFor} of 2, " +
            $"{appsMost} of the {allKept.Count} kept with {Recents.MostShown} asked for");

        // Recent files of the self-test's own.
        string folder = Path.Combine(directory, "recent files");
        string report = Path.Combine(folder, "Zzqr report.txt");
        string sheet = Path.Combine(folder, "Zzqr sheet.csv");
        string inner = Path.Combine(folder, "Zzqr folder");
        string gone = Path.Combine(folder, "Zzqr gone.txt");
        Directory.CreateDirectory(inner);
        File.WriteAllText(report, "Made by ClearStart's self-test.");
        File.WriteAllText(sheet, "Made by ClearStart's self-test.");
        var made = new List<FoundFile>
        {
            new(gone, false), new(report, false), new(inner, false), new(report.ToUpperInvariant(), false), new(sheet, false),
        };
        var many = Enumerable.Range(1, Recents.ShownAtFirst + 2).Select(number =>
        {
            string path = Path.Combine(folder, $"Zzqr more {number}.txt");
            File.WriteAllText(path, "Made by ClearStart's self-test.");
            return new FoundFile(path, false);
        }).ToList();
        string Names(IEnumerable<FileResult> rows) => string.Join(", ", rows.Select(row => row.FileName));
        var rows = await Task.Run(() => Recents.Rows(made, Recents.ShownAtFirst));
        string read = Names(rows);
        foreach (var row in rows) row.Dispose();
        async Task<int> HowMany(int count)
        {
            var some = await Task.Run(() => Recents.Rows(many, count));
            foreach (var row in some) row.Dispose();
            return some.Count;
        }
        int filesAtFirst = await HowMany(Recents.ShownAtFirst), filesAskedFor = await HowMany(2), filesMost = await HowMany(Recents.MostShown);
        Expect(read == "Zzqr report.txt, Zzqr sheet.csv",
            $"each recent file once, in Windows' order; a folder and a file gone since are left out: {read}");
        Expect(filesAtFirst == Recents.ShownAtFirst && filesAskedFor == 2 && filesMost == many.Count,
            $"no more files are shown than asked for: {filesAtFirst} of {Recents.ShownAtFirst}, {filesAskedFor} of 2, " +
            $"{filesMost} of {many.Count} with {Recents.MostShown} asked for");

        // The menu, with those as the recent files and the first two apps of the list as the recent apps.
        var settings = Settings.Current.StartMenu;
        var before = (settings.ShowRecentApps, settings.ShowRecentFiles, settings.RecentApps);
        var countsBefore = (settings.RecentAppsCount, settings.RecentFilesCount);
        settings.ShowRecentApps = true;
        settings.ShowRecentFiles = true;
        settings.RecentAppsCount = Recents.ShownAtFirst;
        settings.RecentFilesCount = Recents.ShownAtFirst;
        settings.RecentApps = new List<string> { keyA, keyB };
        var menu = new StartMenuView(host, () => { }) { Width = settings.Width, Height = settings.Height };
        menu.RecentFileSource = () => made;
        var stage = new Stage(menu, settings.Width + 40, settings.Height + 40);
        bool detached = false;
        string nameA = appA.DisplayName ?? "?", nameB = appB.DisplayName ?? "?";
        async Task<bool> OpenAsync()
        {
            menu.Reset();
            await Task.Delay(50);
            return await WaitUntilAsync(() => !menu.ReadingRecentFiles, 3000);
        }
        // Rows named for the report: an app of the list by its place among the recent ones, never by its name.
        string Shape(IEnumerable<string> names) => string.Join(" | ", names.Select(name =>
            name == nameA ? "app A" : name == nameB ? "app B" : name.StartsWith('#') || name.StartsWith("Zzqr") ? name : "another"));
        try
        {
            bool settled = await OpenAsync();
            var files = menu.RecentFiles;
            string fileNames = string.Join(" | ", files.Select(file => file.Name));
            Expect(settled && Names(files) == "Zzqr report.txt, Zzqr sheet.csv",
                $"the menu opens with the recent files read away from its thread: {Names(files)}");
            string recent = Shape(menu.RecentRows);
            Expect(recent == $"# Recent apps | app A | app B | # Recent files | {fileNames} | # All apps",
                $"above All apps: the recent apps, then the recent files, each under its heading: {recent}");
            var top = menu.TopResults(menu.RecentRows.Count + 1);
            Expect(top.Take(menu.RecentRows.Count).SequenceEqual(menu.RecentRows)
                && menu.TopResults(100000).Count == menu.RecentRows.Count + menu.VisibleAppCount,
                "they are at the top of the list, and every app follows them");
            Expect(menu.ListHeader == null, "the heading over the list is hidden: the list has its own headings, which scroll with it");
            // The rows the recent files brought are laid out before they are looked at.
            menu.UpdateLayout();
            Expect(menu.ListAtTop, "the menu opens at the top of its list, with nothing chosen");
            int otherColour = menu.HeadingsInOtherColour;
            Expect(otherColour == 0, $"the headings in the list are drawn in the menu's text colour: {otherColour} are not");
            bool icons = await WaitUntilAsync(() => files.All(file => file.Item.LargeIcon != null), 3000);
            Expect(icons, "each recent file has its icon");
            stage.Save(Path.Combine(directory, "start-menu-recent.png"));

            // The arrow keys pass the headings by.
            string moves = Shape(new[] { menu.MoveChoice(1), menu.MoveChoice(1), menu.MoveChoice(1), menu.MoveChoice(-1) }
                .Select(choice => choice ?? "none"));
            Expect(moves == $"app A | app B | {files[0].Name} | app B",
                $"the arrow keys go from row to row, past the headings: {moves}");

            // The recent files change while a recent app is chosen, as when they come in after the menu opens.
            menu.RecentFileSource = () => new List<FoundFile> { new(sheet, false) };
            menu.ReadRecentAgain();
            bool changed = await WaitUntilAsync(() => !menu.ReadingRecentFiles && menu.RecentFiles.Count == 1, 3000);
            string chosen = Shape(new[] { menu.Chosen ?? "none" });
            Expect(changed && chosen == "app B", $"the recent files read again while a row is chosen: it stays chosen: {chosen}");
            menu.RecentFileSource = () => made;
            menu.SetQuery("");

            // Typed: the results alone, under their own heading.
            menu.SetQuery("zzqr");
            bool searching = menu.ListHeader == "Results" && !menu.TopResults(1000).Any(name => name.StartsWith('#'));
            menu.SetQuery("");
            Expect(searching && menu.ListHeader == null && menu.TopResults(1).SingleOrDefault() == "# Recent apps",
                "while something is typed, no recent rows are shown; cleared, they are back");

            // Fewer of each, as the settings ask.
            settings.RecentAppsCount = 1;
            settings.RecentFilesCount = 1;
            await OpenAsync();
            recent = Shape(menu.RecentRows);
            Expect(recent == $"# Recent apps | app A | # Recent files | {files[0].Name} | # All apps",
                $"one of each asked for: the newest app and the newest file: {recent}");
            settings.RecentAppsCount = Recents.ShownAtFirst;
            settings.RecentFilesCount = Recents.ShownAtFirst;
            await OpenAsync();

            // An app opened from the menu goes first.
            menu.Remember(AppCatalog.PinPath(appB));
            await OpenAsync();
            recent = Shape(menu.RecentRows);
            Expect(settings.RecentApps?.FirstOrDefault() == keyB && recent.StartsWith("# Recent apps | app B | app A |", StringComparison.Ordinal),
                $"an app opened from the menu is first among the recent ones the next time it opens: {recent}");
            menu.Remember(report);
            menu.Remember(AppCatalog.AppsFolderPrefix + report);
            Expect(settings.RecentApps?.Count == 2 && settings.RecentApps[0] == keyB,
                "a pinned file opened is not kept among the recent apps: it is not in the list of apps");

            // Each switch.
            settings.ShowRecentFiles = false;
            await OpenAsync();
            recent = Shape(menu.RecentRows);
            Expect(recent == "# Recent apps | app B | app A | # All apps" && menu.RecentFiles.Count == 0,
                $"the recent files switched off: none are read or shown: {recent}");
            settings.ShowRecentApps = false;
            settings.ShowRecentFiles = true;
            await OpenAsync();
            recent = Shape(menu.RecentRows);
            Expect(recent == $"# Recent files | {fileNames} | # All apps",
                $"the recent apps switched off: none are shown: {recent}");
            menu.Remember(keyA);
            Expect(settings.RecentApps?.FirstOrDefault() == keyB, "the recent apps switched off: an app opened is not kept");
            settings.ShowRecentFiles = false;
            await OpenAsync();
            Expect(menu.RecentRows.Count == 0 && menu.ListHeader == "All apps" && !menu.TopResults(1).Any(name => name.StartsWith('#')),
                "both switched off: the list is All apps alone, as it was before there were recent ones");
            menu.RecentFileSource = () => new List<FoundFile>();
            settings.ShowRecentApps = true;
            settings.ShowRecentFiles = true;
            settings.RecentApps = null;
            await OpenAsync();
            Expect(menu.RecentRows.Count == 0 && menu.ListHeader == "All apps",
                "nothing recent yet: the list is All apps alone");

            // The switches on the settings window's Start menu page.
            var page = new SettingsView(host, SettingsPage.StartMenu) { Width = 880, Height = 700 };
            var pageStage = new Stage(page, 880, 700);
            try
            {
                await Task.Delay(400);
                CheckBox? Switch(string title) => RowTitled(page, title) is { } row ? Inside<CheckBox>(row).FirstOrDefault() : null;
                var apps = Switch("Recent apps");
                var recentFiles = Switch("Recent files");
                Expect(apps?.IsChecked == true && recentFiles?.IsChecked == true,
                    "the settings page has a switch for each, and both are on");
                // A click, as far as the page can tell: the box has its new state by the time it hears of one.
                void Flip(CheckBox? box, bool on)
                {
                    if (box == null) return;
                    box.IsChecked = on;
                    box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                settings.RecentApps = new List<string> { keyA };
                Flip(apps, false);
                Flip(recentFiles, false);
                Expect(!settings.ShowRecentApps && settings.RecentApps == null && !settings.ShowRecentFiles,
                    "switched off there: off in the settings, and the apps kept are let go of");
                Flip(apps, true);
                Flip(recentFiles, true);
                Expect(settings.ShowRecentApps && settings.ShowRecentFiles, "switched on again there, both are on again");

                // How many, next to each switch.
                Slider? HowManySlider(string title) => RowTitled(page, title) is { } row ? Inside<Slider>(row).FirstOrDefault() : null;
                var appsCount = HowManySlider("Recent apps");
                var filesCount = HowManySlider("Recent files");
                Expect(appsCount?.Value == Recents.ShownAtFirst && filesCount?.Value == Recents.ShownAtFirst
                    && appsCount.Minimum == 1 && appsCount.Maximum == Recents.MostShown,
                    $"the settings page has a slider for how many of each, at {Recents.ShownAtFirst}, from 1 to {Recents.MostShown}");
                if (appsCount != null) appsCount.Value = 7;
                if (filesCount != null) filesCount.Value = 2;
                Expect(settings.RecentAppsCount == 7 && settings.RecentFilesCount == 2, "moved there, the sliders set how many");
                Flip(apps, false);
                bool resting = appsCount?.IsEnabled == false && filesCount?.IsEnabled == true;
                Flip(apps, true);
                Expect(resting && appsCount?.IsEnabled == true, "a slider rests while its switch is off");
                pageStage.Save(Path.Combine(directory, "settings-recent-counts.png"));
            }
            finally
            {
                pageStage.Close();
            }

            settings.RecentApps = new List<string> { keyA };
            menu.RecentFileSource = () => made;
            await OpenAsync();
            menu.Detach();
            detached = true;
            Expect(menu.RecentRows.Count == 0 && menu.RecentFiles.Count == 0, "the menu closed: its recent rows are let go of");
        }
        finally
        {
            (settings.ShowRecentApps, settings.ShowRecentFiles, settings.RecentApps) = before;
            (settings.RecentAppsCount, settings.RecentFilesCount) = countsBefore;
            if (!detached) menu.Detach();
            stage.Close();
            await Task.Delay(100);
            try
            {
                Directory.Delete(folder, true);
            }
            catch
            {
                // Left in the self-test's folder; it is made again the next time.
            }
        }

        // Windows' own list of recent items. Only how many it has is kept.
        var clock = Stopwatch.StartNew();
        bool keeps = Recents.WindowsKeepsThem();
        var real = await Task.Run(Recents.Files);
        long readIn = clock.ElapsedMilliseconds;
        rows = await Task.Run(() => Recents.Rows(real, Recents.ShownAtFirst));
        int realRows = rows.Count;
        foreach (var row in rows) row.Dispose();
        return new
        {
            steps,
            windows = new { keepsThem = keeps, items = real.Count, readInMs = readIn, rows = realRows },
        };
    }
}
