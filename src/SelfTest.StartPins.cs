using System.IO;

namespace ClearStart;

// The start menu's pinned tiles chosen monitor by monitor. Done in memory with apps from the list, through the calls
// the menu and the settings page make, on two made-up displays; the monitors' entries and the switch are put back
// after, and the caller puts back the pins. Nothing is saved.
internal static partial class SelfTest
{
    /// <summary>
    /// The switch and a tile's choice from the menu between the pins, tiles and a folder hidden on one monitor and shown
    /// on another, the tiles left closing up, an app pinned there
    /// showing there, pins moved into and out of a folder and unpinned, all of them shown again, and the choices read
    /// back through the settings file.
    /// </summary>
    private static async Task<object> CheckStartPinsPerMonitorAsync(ShellHost host, StartMenuView menu, Stage stage,
        string directory, List<string> errors)
    {
        var settings = Settings.Current.StartMenu;
        var taskbar = Settings.Current.Taskbar;
        var pins = host.Pins;
        var start = pins.Start;
        var paths = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
        if (paths.Count < 6) return new { skipped = $"only {paths.Count} app(s) to pin" };

        const string here = @"\\.\DISPLAY91", there = @"\\.\DISPLAY92";
        bool switchBefore = settings.PinsPerMonitor;
        var monitorsBefore = taskbar.Monitors;
        var steps = new List<string>();
        try
        {
            taskbar.Monitors = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
            menu.SetQuery("");
            menu.ShowFolder(null);
            settings.Pinned = paths.Take(5).ToList();
            settings.PinFolders = new List<PinFolderEntry> { new() { Name = "Tools", Items = new List<string> { paths[3], paths[4] } } };
            settings.TileSizes = null;
            settings.TilePlaces = null;
            pins.ReloadStart();

            // The tiles as numbers, each the app's place in the list above; a folder as [its apps].
            string Name(IStartTile tile) => tile is PinFolder folder
                ? $"[{string.Join(" ", folder.Items.Select(pin => paths.IndexOf(pin.Path)))}]"
                : paths.IndexOf(((PinnedItem)tile).Path).ToString();
            PinnedItem Pin(int app) => pins.FindStart(paths[app]) ?? throw new InvalidOperationException($"app {app} is not pinned");
            PinFolder Folder() => start.OfType<PinFolder>().First();
            string Chosen(string device) => taskbar.ForMonitor(device)?.StartPins is { } list
                ? string.Join(" ", list.Select(path => paths.IndexOf(path)))
                : "all";

            // What the menu shows, and what it draws: the same tiles, closed up, so the tiles shown start where the
            // first tile is with nothing hidden: no column or row is left empty for the hidden ones.
            var first = menu.TilePlaces()[0];
            void Expect(string what, string shown)
            {
                var places = menu.TilePlaces();
                string now = string.Join(" ", start.Where(tile => tile.ShownInMenu).Select(Name));
                string drawn = string.Join(" ", start.Where((_, i) => !places[i].IsEmpty).Select(Name));
                steps.Add($"{what}: {now}; chosen here: {Chosen(here)}");
                if (now != shown) errors.Add($"Start pins per monitor ({what}): the menu shows {now}, not {shown}");
                if (drawn != now) errors.Add($"Start pins per monitor ({what}): the menu draws {drawn}, not {now}");
                var drawnAt = places.Where(place => !place.IsEmpty).ToList();
                double left = drawnAt.Select(place => place.X).DefaultIfEmpty(first.X).Min();
                double top = drawnAt.Select(place => place.Y).DefaultIfEmpty(first.Y).Min();
                if (shown.Length > 0 && (Math.Abs(left - first.X) > 0.5 || Math.Abs(top - first.Y) > 0.5))
                {
                    errors.Add($"Start pins per monitor ({what}): the tiles shown start at {left:0},{top:0}, " +
                        $"not where the first tile goes ({first.X:0},{first.Y:0}); the hidden ones should take no room");
                }
            }
            void ExpectChosen(string what, string device, string chosen)
            {
                if (Chosen(device) != chosen) errors.Add($"Start pins per monitor ({what}): {TaskbarSettings.MonitorKey(device)} has {Chosen(device)} chosen, not {chosen}");
            }
            MenuEntry Entry(IEnumerable<MenuEntry> entries, string header) =>
                entries.FirstOrDefault(entry => entry.Header == header)
                ?? throw new InvalidOperationException($"no \"{header}\" in the menu");

            // Off, as it starts: every tile everywhere. The menu between the pins offers the switch, unticked, all the
            // tiles, ticked, and the settings; with one taskbar, a tile's own menu does not offer to hide it here.
            settings.PinsPerMonitor = false;
            menu.ShowOn(here);
            Expect("off", "0 1 2 [3 4]");
            List<MenuEntry> PinnedHere() => Entry(menu.PinsAreaMenu(), "Pinned apps on this monitor").Children!.ToList();
            MenuEntry TileEntry(IStartTile tile)
            {
                var entries = PinnedHere();
                return entries[entries.FindIndex(entry => entry.Header == "All of them") + 2 + start.IndexOf(tile)];
            }
            var offered = PinnedHere();
            if (Entry(offered, "Choose them for each monitor").Checked || !Entry(offered, "All of them").Checked ||
                start.Any(tile => !TileEntry(tile).Checked) || Entry(offered, "More in Settings…").Action == null)
            {
                errors.Add("Start pins per monitor: with the switch off, the menu between the pins should offer it unticked, " +
                    "every tile ticked, and the settings");
            }
            if (menu.TileMenu(Pin(1)).Any(entry => entry.Header == "Hide on this monitor"))
            {
                errors.Add("Start pins per monitor: with the switch off and one taskbar, a tile's menu should not offer to hide it on this monitor");
            }

            // Pinned from an app's menu, or "All of them" chosen, with the switch off: it stays off.
            var app5 = host.Apps.Apps.First(app => string.Equals(AppCatalog.PinPath(app), paths[5], StringComparison.OrdinalIgnoreCase));
            Entry(menu.AppMenu(app5), "Pin to Start").Action!();
            Expect("5 pinned with the switch off", "0 1 2 [3 4] 5");
            Entry(PinnedHere(), "All of them").Action!();
            if (settings.PinsPerMonitor) errors.Add("Start pins per monitor: pinning an app or choosing all of them switched it on");
            pins.UnpinFromStart(paths[5]);

            // Switched on from that menu, and off again.
            Entry(PinnedHere(), "Choose them for each monitor").Action!();
            if (!settings.PinsPerMonitor) errors.Add("Start pins per monitor: \"Choose them for each monitor\" did not switch it on");
            Expect("on from the menu, nothing chosen yet", "0 1 2 [3 4]");
            if (!Entry(PinnedHere(), "Choose them for each monitor").Checked || !Entry(PinnedHere(), "All of them").Checked)
            {
                errors.Add("Start pins per monitor: switched on, before any is chosen, the switch and \"All of them\" should be ticked");
            }
            Entry(PinnedHere(), "Choose them for each monitor").Action!();
            if (settings.PinsPerMonitor) errors.Add("Start pins per monitor: \"Choose them for each monitor\" did not switch it off");

            // A tile unticked there with the switch off switches it on, this monitor starting from every tile, as it
            // showed them, not from a choice kept for it from before. The other monitor still shows them all.
            taskbar.EnsureMonitor(here).StartPins = new List<string> { paths[0] };
            TileEntry(Pin(2)).Action!();
            if (!settings.PinsPerMonitor) errors.Add("Start pins per monitor: a tile unticked in the menu with the switch off did not switch it on");
            Expect("2 unticked with the switch off", "0 1 [3 4]");
            ExpectChosen("2 unticked with the switch off", here, "0 1 3 4");
            ExpectChosen("2 unticked with the switch off, the other monitor", there, "all");
            TileEntry(Pin(2)).Action!();
            Expect("2 ticked again", "0 1 2 [3 4]");
            ExpectChosen("2 ticked again", here, "0 1 2 3 4");

            // Hidden from a tile's own menu; the others close up. The other monitor still shows them all.
            Entry(menu.TileMenu(Pin(1)), "Hide on this monitor").Action!();
            Expect("1 hidden from its menu", "0 2 [3 4]");
            ExpectChosen("1 hidden", here, "0 2 3 4");
            ExpectChosen("1 hidden, the other monitor", there, "all");
            await Task.Delay(400);
            stage.Save(Path.Combine(directory, "startmenu-pins-per-monitor.png"));
            menu.ShowOn(there);
            Expect("on the other monitor", "0 1 2 [3 4]");
            menu.ShowOn(here);
            Expect("back on the first", "0 2 [3 4]");
            if (Entry(menu.TileMenu(Pin(2)), "Move to front").Action == null)
            {
                errors.Add("Start pins per monitor: the second tile shown should be able to move to the front");
            }

            // Tiles from before they had spots, 1 hidden here: the first drop puts them where they are shown here, so it
            // lands where it is aimed. 0 dropped where 2 is shown swaps with it, 2 moving back into the place 0 left;
            // laid out with 1, it would land on 1's spot and leave 2 where it was. Then the spots are put back.
            var keptPins = Settings.Parse(Settings.Write(Settings.Current)).StartMenu;
            settings.TilePlaces = null;
            foreach (var entry in settings.PinFolders ?? []) entry.Place = null;
            pins.ReloadStart();
            menu.ShowOn(here);
            menu.DropAt(Pin(0), new TileSpot(2, 0));
            Expect("tiles from before, 0 dropped where 2 is shown", "2 0 [3 4]");
            (settings.Pinned, settings.PinFolders, settings.TilePlaces) = (keptPins.Pinned, keptPins.PinFolders, keptPins.TilePlaces);
            pins.ReloadStart();
            menu.ShowOn(here);
            Expect("tiles from before, spots put back", "0 2 [3 4]");

            // A folder goes whole, from the menu between the pins.
            Entry(PinnedHere(), "Tools (folder)").Action!();
            Expect("the folder unticked", "0 2");
            ExpectChosen("the folder unticked", here, "0 2");

            // Into a folder, an app takes the folder with it; out of it, it stays. Unpinned, it leaves the lists.
            pins.MoveStart(Pin(2), Folder(), -1);
            Expect("2 put in the hidden folder", "0 [3 4 2]");
            ExpectChosen("2 put in the folder", here, "0 3 4 2");
            pins.MoveOutOfFolder(Pin(2));
            Expect("2 taken out of the folder", "0 [3 4] 2");
            pins.UnpinFromStart(paths[0]);
            Expect("0 unpinned", "[3 4] 2");
            ExpectChosen("0 unpinned", here, "3 4 2");

            // Pinned in this monitor's menu, an app shows here, whatever was chosen, where it is dropped: on the grid
            // as it is shown here, without the column that only 1, hidden, is in. 1 stays first.
            menu.DropAt(paths[0], new TileSpot(2, 2));
            Expect("0 dragged in from the list, to the empty place under the folder", "[3 4] 2 0");
            ExpectChosen("0 dragged in", here, "3 4 2 0");
            menu.DropAt(paths[5], new TileSpot(2, 4));
            Expect("5 dragged in under the last row", "[3 4] 2 0 5");
            ExpectChosen("5 dragged in", here, "3 4 2 0 5");
            // An app pinned already but hidden here, dragged in from the list (which drags its pin), shows here, where it
            // is dropped; the column it leaves closes up.
            menu.DropAt(Pin(1), new TileSpot(0, 0));
            Expect("1, pinned but hidden, dragged in from the list to the top left", "1 [3 4] 2 0 5");
            ExpectChosen("1 dragged in", here, "1 3 4 2 0 5");

            // Every one switched off: the hint says why the menu is empty.
            foreach (var tile in start.ToList()) host.ShowStartTileOn(here, tile, false);
            menu.ShowOn(here);
            Expect("all switched off", "");
            ExpectChosen("all switched off", here, "");
            string? hint = menu.PinHintShown;
            if (hint == null || !hint.Contains("chosen for this monitor"))
            {
                errors.Add($"Start pins per monitor: with none shown, the hint says \"{hint}\", not that none is chosen here");
            }
            taskbar.Tidy();
            if (taskbar.ForMonitor(here)?.StartPins is not { Count: 0 }) errors.Add("Start pins per monitor: tidied, an empty choice should be kept");

            // Through the settings file and back, and a hand-edited one.
            host.ShowStartTileOn(here, Pin(2), true);
            var read = Settings.Parse(Settings.Write(Settings.Current));
            if (!read.StartMenu.PinsPerMonitor || read.Taskbar.ForMonitor(here)?.StartPins is not [var kept] ||
                !string.Equals(kept, paths[2], StringComparison.OrdinalIgnoreCase) || read.Taskbar.ForMonitor(there) != null)
            {
                errors.Add("Start pins per monitor: the switch and the chosen tiles did not come back from the settings file");
            }
            var rough = Settings.Parse("""
                {"startMenu":{"pinsPerMonitor":true},"taskbar":{"monitors":{"display9":{"startPins":[null,"  ","C:\\a.lnk"]}}}}
                """);
            if (!rough.StartMenu.PinsPerMonitor || rough.Taskbar.ForMonitor(@"\\.\DISPLAY9")?.StartPins is not { Count: 1 } ||
                Settings.Parse("{}").StartMenu.PinsPerMonitor)
            {
                errors.Add("Start pins per monitor: a hand-edited file was not read as meant");
            }

            // All of them again, from the menu; switched off, every monitor shows them all and keeps its choice.
            Entry(PinnedHere(), "All of them").Action!();
            Expect("all of them again", "1 [3 4] 2 0 5");
            ExpectChosen("all of them again", here, "all");
            host.ShowStartTileOn(here, Pin(5), false);
            settings.PinsPerMonitor = false;
            menu.ShowOn(here);
            Expect("switched off", "1 [3 4] 2 0 5");
            ExpectChosen("switched off", here, "1 3 4 2 0");

            // Chosen by hand in the file, one app of a folder brings the folder; it stays when that app is unpinned.
            settings.PinsPerMonitor = true;
            taskbar.EnsureMonitor(there).StartPins = new List<string> { paths[3] };
            pins.ReloadStart();
            ExpectChosen("one app of the folder chosen by hand", there, "3 4");
            pins.UnpinFromStart(paths[3]);
            menu.ShowOn(there);
            Expect("the app that named the folder unpinned, on the other monitor", "[4]");
            ExpectChosen("the app that named the folder unpinned", there, "4");

            // A tile hidden here keeps its place on the grid every monitor shares, and here that place looks empty: 1,
            // between 0 and 2 and over 4. What is done here goes as if 1 were not there, and 1 moves out of the way.
            string Spots() => string.Join(" ", paths.Take(5).Select(path => pins.FindStart(path)?.Spot is { } spot ? $"{spot.X},{spot.Y}" : "-"));
            void LayWithOneHidden()
            {
                settings.PinsPerMonitor = true;
                settings.Pinned = paths.Take(5).ToList();
                settings.PinFolders = null;
                settings.TileSizes = null;
                settings.TilePlaces = new Dictionary<string, TilePlace?>(StringComparer.OrdinalIgnoreCase)
                {
                    [paths[0]] = new() { Column = 0, Row = 0 },
                    [paths[1]] = new() { Column = 1, Row = 0 },
                    [paths[2]] = new() { Column = 2, Row = 0 },
                    [paths[3]] = new() { Column = 0, Row = 1 },
                    [paths[4]] = new() { Column = 1, Row = 1 },
                };
                pins.ReloadStart();
                taskbar.EnsureMonitor(here).StartPins = new List<string> { paths[0], paths[2], paths[3], paths[4] };
                taskbar.EnsureMonitor(there).StartPins = null;
                menu.ShowOn(here);
            }
            void ExpectSpots(string what, string spots)
            {
                string now = Spots();
                steps.Add($"{what}: 0 to 4 at {now}");
                if (now != spots) errors.Add($"Start pins per monitor ({what}): the tiles 0 to 4 are at {now}, not {spots}");
            }
            LayWithOneHidden();
            ExpectSpots("1 hidden between 0 and 2", "0,0 2,0 4,0 0,2 2,2");
            // Dropped on the place: it goes there, 1 takes the place it left, and no tile shown moves.
            menu.DropAt(Pin(4), new TileSpot(2, 0));
            ExpectSpots("4 dropped on the place 1, hidden, is in", "0,0 2,2 4,0 0,2 2,0");
            // Dropped on the tile before it: that tile is bumped into the place, as into an empty one, and 2 stays.
            LayWithOneHidden();
            menu.DropAt(Pin(3), new TileSpot(0, 0));
            ExpectSpots("3 dropped on 0, next to the place 1, hidden, is in", "2,0 0,2 4,0 0,0 2,2");
            // An app from the list dropped on it: no place is left for 1 to take, so it goes to the first free one after.
            LayWithOneHidden();
            menu.DropAt(paths[5], new TileSpot(2, 0));
            ExpectSpots("5 dragged in from the list to the place 1, hidden, is in", "0,0 4,2 4,0 0,2 2,2");
            if (pins.FindStart(paths[5])?.Spot != new TileSpot(2, 0))
            {
                errors.Add($"Start pins per monitor: 5, dragged in to the place 1, hidden, is in, is at {pins.FindStart(paths[5])?.Spot}, not 2,0");
            }
            pins.UnpinFromStart(paths[5]);
            // The tile before it made wide: it grows over the place, and the tiles under it stay.
            LayWithOneHidden();
            menu.Resize(Pin(0), TileSize.Wide);
            ExpectSpots("0 made wide over the place 1, hidden, is in", "0,0 4,2 4,0 0,2 2,2");
            // On a monitor that shows 1, it is in the way as any tile is: 4 dropped on it bumps it along.
            LayWithOneHidden();
            menu.ShowOn(there);
            menu.DropAt(Pin(4), new TileSpot(2, 0));
            ExpectSpots("4 dropped on 1 on a monitor that shows it", "0,0 4,0 0,2 2,2 2,0");

            settings.PinsPerMonitor = true;
            menu.ShowOn(here);
            return new { steps, menu = MenuLines(menu.PinsAreaMenu(), "") };
        }
        finally
        {
            settings.PinsPerMonitor = switchBefore;
            taskbar.Monitors = monitorsBefore;
            menu.ShowOn(null);
        }
    }
}
