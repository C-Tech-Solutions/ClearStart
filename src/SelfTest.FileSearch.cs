using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ClearStart;

// Files found by the start menu's search. What the index is asked, and the order of what it finds, are checked on
// made-up names. The menu is tried with a finder of the self-test's own, over files in a folder of its own: none of
// the PC's files is shown, and nothing is opened. Windows' real index is asked twice, to see whether it answers; only
// how many it finds is kept.
internal static partial class SelfTest
{
    private static async Task<object> CheckFileSearchAsync(ShellHost host, string directory, List<string> errors)
    {
        var steps = new List<string>();
        void Expect(bool ok, string what)
        {
            steps.Add((ok ? "" : "NOT SO: ") + what);
            if (!ok) errors.Add("File search: not so: " + what);
        }

        // What the index is asked. Only the letters and digits typed get there.
        string Words(string query) => string.Join("|", FileSearch.Words(query));
        Expect(Words("  my-file (2).TXT ") == "my|file|2|TXT", "the words of what is typed are its runs of letters and digits");
        Expect(Words("a b c d e f g h") == "a|b|c|d|e|f", "no more than six words are asked for");
        Expect(Words(new string('x', 100)).Length == 40, "a long word is cut to 40 letters");
        Expect(Words("\U00020BB7\u7530 x") == "\U00020BB7\u7530|x" && FileSearch.Enough("\U00020BB7\u7530")
            && !FileSearch.Enough("\U00020BB7"), "a letter that takes two chars is a letter like any other, and counts as one");
        Expect(!FileSearch.Enough("") && !FileSearch.Enough("a") && !FileSearch.Enough("# - !") && FileSearch.Sql("a", 5) == null
            && FileSearch.Enough("ab") && FileSearch.Enough("a b"), "files are asked for from two letters or digits on");
        Expect(!FileSearch.Enough(@"C:\Tools") && !FileSearch.Enough("shell:startup") && !FileSearch.Enough("docs/report"),
            "a path or an address typed is not looked for among the files");
        Expect(Launcher.IsCommand("cmd") && Launcher.IsCommand("services.msc") && Launcher.IsCommand(@"C:\Tools")
            && Launcher.IsCommand("shell:startup") && !Launcher.IsCommand("zzqf") && !Launcher.IsCommand("zzqf tool")
            && !Launcher.IsCommand("cmd now") && !Launcher.IsCommand(""),
            "a path, an address and the name of a program Windows finds by itself are commands; other words are not");
        const string asked = "SELECT TOP 5 System.ItemUrl, System.FileAttributes FROM SystemIndex WHERE scope='file:' " +
            "AND CONTAINS(System.FileName, '\"it*\" AND \"s*\" AND \"x*\" AND \"DROP*\" AND \"TABLE*\" AND \"y*\"') " +
            "ORDER BY System.Search.Rank DESC";
        Expect(FileSearch.Sql("it's \"x\"; DROP TABLE y -- %_[]", 5) == asked, "quotes and other signs typed do not reach the index");

        Expect(FileSearch.PathOf("file:C:/Users/me/My Files/a b.txt") == @"C:\Users\me\My Files\a b.txt"
            && FileSearch.PathOf("file://server/share/a.txt") == @"\\server\share\a.txt"
            && FileSearch.PathOf("mapi://mail/1") == null && FileSearch.PathOf("file:a.txt") == null
            && FileSearch.PathOf(null) == null, "the index's addresses are read as paths, and what is not a file's is left out");

        // The best of what the index finds, in the menu's order.
        var made = new List<FoundFile>
        {
            new(@"C:\Stuff\stool.txt", false),
            new(@"C:\Stuff\notes about tool.txt", false),
            new(@"C:\Stuff\tool list.docx", false),
            new(@"C:\Menu\Programs\Tool.lnk", false),
            new(@"C:\Stuff\my tool.exe", false),
            new(@"C:\Stuff\Toolbox", true),
            new(@"C:\Stuff\Tool.exe", false),
            new(@"c:\stuff\TOOL.EXE", false),
        };
        string Best(int most) => string.Join(", ",
            FileSearch.Best(made, "tool", most, new[] { @"C:\Menu" }).Select(file => file.FileName));
        Expect(Best(8) == "Tool.exe, Toolbox, tool list.docx, my tool.exe, notes about tool.txt, stool.txt",
            "names that start with what is typed come first, and among them a program, then a folder, then the rest; " +
            $"each file once, and none from the Start menu's folders: {Best(8)}");
        Expect(Best(2) == "Tool.exe, Toolbox", "only the best are kept");
        var dotted = new List<FoundFile> { new(@"C:\Stuff\my tool.exe", true), new(@"C:\Stuff\Tool.exe", false) };
        string withExtension = string.Join(", ",
            FileSearch.Best(dotted, "tool.exe", 8, Array.Empty<string>()).Select(file => file.FileName));
        Expect(withExtension == "Tool.exe, my tool.exe",
            $"a name typed with its extension comes first as well: {withExtension}");

        const string home = @"C:\Users\me";
        Expect(FileSearch.Where(@"C:\Users\me\Downloads\a.exe", home) == "Downloads"
            && FileSearch.Where(@"C:\Users\me\Documents\Work\", home) == "Documents"
            && FileSearch.Where(@"C:\Users\me\a.exe", home) == "me"
            && FileSearch.Where(@"D:\Tools\a.exe", home) == @"D:\Tools"
            && FileSearch.Where(@"C:\Users\meg\a.exe", home) == @"C:\Users\meg",
            "the folder under a file's name is given from the user's own folder on, and in full outside it");
        Expect(FileSearch.StillMatches("Quarterly Report.docx", "rep q") && !FileSearch.StillMatches("Quarterly Report.docx", "repx")
            && !FileSearch.StillMatches("Quarterly Report.docx", "#"), "a file stays while its name has every word typed");

        // The menu, with a finder of the self-test's own over three things in a folder of its own.
        string folder = Path.Combine(directory, "files to find");
        string program = Path.Combine(folder, "Zzqf tool.exe");
        string notes = Path.Combine(folder, "Zzqf notes.txt");
        string inner = Path.Combine(folder, "Zzqf folder");
        Directory.CreateDirectory(inner);
        File.WriteAllBytes(program, []);
        File.WriteAllText(notes, "Made by ClearStart's self-test.");

        var all = new List<FoundFile> { new(notes, false), new(inner, true), new(program, false) };
        List<FoundFile>? Answer(string query) => all.Where(file => FileSearch.StillMatches(file.FileName, query)).ToList();
        var askedFor = new List<string>();
        Func<string, List<FoundFile>?> respond = Answer;
        void Respond(Func<string, List<FoundFile>?> with)
        {
            lock (askedFor) respond = with;
        }
        int Asked()
        {
            lock (askedFor) return askedFor.Count;
        }
        string AskedFor(int from)
        {
            lock (askedFor) return string.Join(", ", askedFor.Skip(from).Select(query => $"\"{query}\""));
        }

        var settings = Settings.Current.StartMenu;
        bool searchFiles = settings.SearchFiles;
        var menu = new StartMenuView(host, () => { }) { Width = settings.Width, Height = settings.Height };
        menu.FindFiles = query =>
        {
            Func<string, List<FoundFile>?> now;
            lock (askedFor)
            {
                askedFor.Add(query);
                now = respond;
            }
            return now(query);
        };
        string Found() => string.Join(", ", menu.FoundFiles.Select(file => file.FileName));
        Task<bool> SettledAsync() => WaitUntilAsync(() => !menu.LookingForFiles, 3000);

        var stage = new Stage(menu, settings.Width + 40, settings.Height + 40);
        using var first = new ManualResetEventSlim(false);
        using var second = new ManualResetEventSlim(false);
        using var held = new ManualResetEventSlim(false);
        using var early = new ManualResetEventSlim(false);
        bool detached = false;
        List<string>? lines = null;
        try
        {
            settings.SearchFiles = true;
            await Task.Delay(300);

            // One letter would bring up half the disk.
            menu.SetQuery("z");
            bool waiting = menu.LookingForFiles;
            await Task.Delay(400);
            Expect(!waiting && Asked() == 0 && menu.FoundFiles.Count == 0, "one letter typed: files are not looked for");

            // Typed without a pause: asked once, for all of it.
            foreach (string typed in new[] { "zz", "zzq", "zzqf" }) menu.SetQuery(typed);
            bool looking = menu.LookingForFiles, saidNothing = menu.SaysNothingMatches;
            bool settled = await SettledAsync();
            Expect(looking && settled && AskedFor(0) == "\"zzqf\"", $"typed without a pause, the files are asked for once: {AskedFor(0)}");
            Expect(Found() == "Zzqf tool.exe, Zzqf folder, Zzqf notes.txt", $"found, a program first, then a folder, then the rest: {Found()}");
            var files = menu.FoundFiles;
            if (files.Count != 3) return new { steps };
            var rows = menu.TopResults(1000);
            Expect(rows.TakeLast(3).SequenceEqual(files.Select(file => file.Name)), "the files come after the apps and settings found");
            Expect(!saidNothing && !menu.SaysNothingMatches, "\"Nothing matches\" is not said while files are looked for, nor with files found");
            Expect(files[0].Where == FileSearch.Where(program) && files[0].Where.EndsWith("files to find", StringComparison.Ordinal)
                && files[0].IsProgram && files[1].IsFolder && !files[2].IsProgram && !files[2].IsFolder,
                "each says the folder it is in, and is known as a program, a folder or another file");
            // The rows are made away from this thread. What the menu shows of them is asked for on it.
            bool icons = await WaitUntilAsync(() => files.All(file => file.Item.LargeIcon != null), 3000);
            Expect(icons && files[0].Name.StartsWith("Zzqf tool", StringComparison.Ordinal),
                "each row, made away from the menu's thread, has its name and its icon");

            // Typed on while a search runs: its answer, for what was typed before, is dropped, and it looks again.
            var tool = files[0];
            Respond(query =>
            {
                if (query == "zzqf t")
                {
                    first.Wait(5000);
                    return new List<FoundFile> { new(inner, true) };   // not what goes with it, to tell it by
                }
                if (query == "zzqf to") second.Wait(5000);
                return Answer(query);
            });
            int before = Asked();
            menu.SetQuery("zzqf t");
            string kept = Found();
            bool sameRow = ReferenceEquals(menu.FoundFiles.FirstOrDefault(), tool);
            bool running = await WaitUntilAsync(() => Asked() == before + 1, 2000);
            menu.SetQuery("zzqf to");
            await Task.Delay(400);
            bool oneAtATime = Asked() == before + 1;
            first.Set();
            bool again = await WaitUntilAsync(() => Asked() == before + 2, 2000);
            await Task.Delay(150);
            string meanwhile = Found();
            second.Set();
            settled = await SettledAsync();
            Expect(kept == "Zzqf tool.exe, Zzqf notes.txt" && sameRow,
                $"typed on, the files that still match keep their rows until the new ones are found: {kept}");
            Expect(running && oneAtATime && again && AskedFor(before) == "\"zzqf t\", \"zzqf to\"",
                $"typed on during a search, one search runs at a time, then one for what is typed now: {AskedFor(before)}");
            Expect(meanwhile == "Zzqf tool.exe" && settled && Found() == "Zzqf tool.exe"
                && ReferenceEquals(menu.FoundFiles.FirstOrDefault(), tool),
                $"the answer for what was typed before is not shown: {meanwhile}, then {Found()}");

            // An answer that is out of date before the pause after the typing is over: the next search waits for
            // the pause, and runs once.
            Respond(query =>
            {
                if (query == "zzqf no") early.Wait(5000);
                return Answer(query);
            });
            before = Asked();
            menu.SetQuery("zzqf no");
            running = await WaitUntilAsync(() => Asked() == before + 1, 2000);
            menu.SetQuery("zzqf not");
            early.Set();
            settled = await SettledAsync();
            await Task.Delay(400);
            Expect(running && settled && AskedFor(before) == "\"zzqf no\", \"zzqf not\"" && Found() == "Zzqf notes.txt",
                $"an answer out of date before the typing pauses: the files are asked for once more, not twice: {AskedFor(before)}");
            Respond(Answer);

            before = Asked();
            menu.SetQuery("");
            bool cleared = menu.FoundFiles.Count == 0 && !menu.LookingForFiles;
            await Task.Delay(400);
            Expect(cleared && Asked() == before, "the box cleared: the files go at once, and no more are looked for");

            // More files that are gone than the menu has rows, and ahead of the one that is there by their names.
            var stale = Enumerable.Range(1, FileSearch.Shown + 1)
                .Select(number => new FoundFile(Path.Combine(folder, $"Zzqf gone {number}.txt"), false))
                .Append(new FoundFile(notes, false))
                .ToList();
            Respond(_ => stale);
            menu.SetQuery("zzqf");
            await SettledAsync();
            Expect(Found() == "Zzqf notes.txt",
                $"files that are gone since the index last looked are left out, and do not take the rows of one that is there: {Found()}");

            Respond(_ => null);
            menu.SetQuery("zzqf n");
            await SettledAsync();
            bool alone = menu.TopResults(10).Count == 0;
            Expect(menu.FoundFiles.Count == 0 && (!alone || menu.SaysNothingMatches),
                "with no answer from the index no files are shown, and it says nothing matches when nothing else does");

            // A command that no app or setting matches keeps the Enter key: a file found for it is not shown.
            settings.SearchFiles = false;
            string? command = null;
            foreach (string name in new[] { "whoami", "forfiles", "takeown", "xcopy" })
            {
                menu.SetQuery(name);
                if (!Launcher.IsCommand(name) || menu.TopResults(1).Count > 0) continue;
                command = name;
                break;
            }
            settings.SearchFiles = true;
            Respond(_ => new List<FoundFile> { new(notes, false) });
            if (command == null)
            {
                steps.Add("a command that nothing else matches: not tried, each one tried has an app or a setting by its name");
            }
            else
            {
                menu.SetQuery("");
                menu.SetQuery(command);
                await SettledAsync();
                bool left = menu.FoundFiles.Count == 1 && menu.TopResults(10).Count == 0 && menu.SaysNothingMatches;
                menu.SetQuery(command + " n");
                await SettledAsync();
                Expect(left && menu.FoundFiles.Count == 1 && menu.TopResults(10).LastOrDefault() == menu.FoundFiles[0].Name,
                    $"\"{command}\", a command that nothing else matches, is left for Enter to run: a file found for it " +
                    "is not shown, and is shown once more is typed");
            }

            // The switch for it on the settings window's Start menu page, and the settings file's own word for it.
            Expect(Settings.Parse("{}").StartMenu.SearchFiles
                && !Settings.Parse("""{"startMenu":{"searchFiles":false}}""").StartMenu.SearchFiles,
                "files are looked for unless the settings file has startMenu.searchFiles as false");
            var page = new SettingsView(host, SettingsPage.StartMenu) { Width = 880, Height = 700 };
            var pageStage = new Stage(page, 880, 700);
            try
            {
                await Task.Delay(400);
                var row = RowTitled(page, "Find files and folders too");
                var toggle = row == null ? null : Inside<CheckBox>(row).FirstOrDefault();
                Expect(toggle?.IsChecked == true, "the settings page has a switch for the files, and it is on");
                // A click, as far as the page can tell: the box has its new state by the time it hears of one.
                void Flip(bool on)
                {
                    if (toggle == null) return;
                    toggle.IsChecked = on;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }

                Flip(false);
                Respond(Answer);
                before = Asked();
                menu.SetQuery("zzqf");
                waiting = menu.LookingForFiles;
                await Task.Delay(400);
                Expect(!settings.SearchFiles && !waiting && Asked() == before && menu.FoundFiles.Count == 0,
                    "switched off on the settings page, files are not looked for");
                pageStage.Save(Path.Combine(directory, "settings-startmenu-search.png"));

                Flip(true);
                Expect(settings.SearchFiles && toggle?.IsChecked == true, "switched on again there, the setting is on again");
            }
            finally
            {
                pageStage.Close();
                settings.SearchFiles = true;
            }

            // The right-click menu of each kind. Nothing is opened.
            menu.SetQuery("");
            menu.SetQuery("zzqf");
            await SettledAsync();
            files = menu.FoundFiles;
            Expect(files.Count == 3, $"found again: {Found()}");
            if (files.Count != 3) return new { steps };
            MenuEntry? Line(FileResult file, string header) => menu.FileMenu(file).FirstOrDefault(entry => entry.Header == header);
            bool Can(FileResult file, string header) => Line(file, header)?.Action != null;
            bool Cannot(FileResult file, string header) => Line(file, header) is { Action: null };
            var (app, dir, doc) = (files[0], files[1], files[2]);
            lines = MenuLines(menu.FileMenu(app), "");
            Expect(Can(app, "Open") && Can(app, "Run as administrator") && Can(app, "Pin to Start") && Can(app, "Pin to taskbar")
                && Can(app, "Open file location") && Can(app, "Properties"),
                "a program found can be opened, run as administrator, pinned, and shown in its folder");
            Expect(Can(doc, "Open") && Cannot(doc, "Run as administrator") && Can(doc, "Pin to Start")
                && Can(doc, "Open file location") && Can(doc, "Properties"),
                "a file found that is not a program can be opened, pinned and shown in its folder, but not run as administrator");
            Expect(Can(dir, "Open") && Cannot(dir, "Run as administrator") && Can(dir, "Pin to Start")
                && Can(dir, "Open file location") && Can(dir, "Properties"),
                "a folder found can be opened, pinned and shown where it is");

            // Pinned from that menu, and unpinned again.
            bool wasPinned = host.Pins.IsPinnedToStart(program);
            Line(app, "Pin to Start")?.Action?.Invoke();
            bool pinned = host.Pins.IsPinnedToStart(program) && Can(app, "Unpin from Start") && Line(app, "Pin to Start") == null;
            Line(app, "Unpin from Start")?.Action?.Invoke();
            await Task.Delay(400);
            Expect(!wasPinned && pinned && !host.Pins.IsPinnedToStart(program),
                "Pin to Start on a program found pins it, and Unpin from Start takes it off again");

            // A folder pinned from there: its tile shows where the folder is, as its row does.
            bool folderWasPinned = host.Pins.IsPinnedToStart(dir.Path);
            Line(dir, "Pin to Start")?.Action?.Invoke();
            var folderTile = host.Pins.FindStart(dir.Path);
            bool tileShows = folderTile != null && menu.TileMenu(folderTile)
                .Count(entry => entry.Header is "Open file location" or "Properties" && entry.Action != null) == 2;
            Line(dir, "Unpin from Start")?.Action?.Invoke();
            await Task.Delay(400);
            Expect(!folderWasPinned && tileShows && !host.Pins.IsPinnedToStart(dir.Path),
                "a folder found and pinned has Open file location and Properties on its tile too");

            // The menu closed while a search runs.
            Respond(query =>
            {
                held.Wait(5000);
                return Answer(query);
            });
            before = Asked();
            menu.SetQuery("zzqf fo");
            running = await WaitUntilAsync(() => Asked() == before + 1, 2000);
            menu.Detach();
            detached = true;
            held.Set();
            await Task.Delay(300);
            Expect(running && menu.FoundFiles.Count == 0 && !menu.LookingForFiles,
                "the menu closed during a search: its answer is not shown");
        }
        finally
        {
            first.Set();
            second.Set();
            held.Set();
            early.Set();
            settings.SearchFiles = searchFiles;
            if (host.Pins.IsPinnedToStart(program)) host.Pins.UnpinFromStart(program);
            if (!detached) menu.Detach();
            stage.Close();
            // A search still held would use the signals after they are gone.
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

        // Windows' own index, asked for a word no file has and for a common beginning. Only how many it finds is kept.
        async Task<string> AskIndexAsync(string query)
        {
            var clock = Stopwatch.StartNew();
            var found = await Task.Run(() => FileSearch.Find(query));
            return found == null ? "no answer" : $"{found.Count} found in {clock.ElapsedMilliseconds} ms";
        }
        string none = await AskIndexAsync("zzqxjvkwq");
        string common = await AskIndexAsync("re");

        return new { steps, menu = lines, index = new { wordNoFileHas = none, commonBeginning = common } };
    }
}
