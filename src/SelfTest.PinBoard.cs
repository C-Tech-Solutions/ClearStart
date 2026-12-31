using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ManagedShell.AppBar;

namespace ClearStart;

// The settings page's board of pinned tiles, on a page of its own off the screen. Done in memory with apps from the
// list, through the calls the mouse makes, on the PC's own monitors; the monitors' entries, the switch and the menu's
// width and rows are put back after, and the caller puts back the pins. Nothing is saved.
internal static partial class SelfTest
{
    /// <summary>
    /// A click choosing a tile, tiles dragged to new places and the others making way, a drag called off or let go off
    /// the board, a tile's size changed, and with the switch on, tiles dragged into the tray to hide them on a monitor
    /// and out of it to show them there again, the button for it, "Show all", another monitor, a tile unpinned and a
    /// folder ungrouped; the board as tall as the menu, and another app pinned from the list of apps.
    /// </summary>
    private static async Task<object> CheckPinBoardAsync(ShellHost host, string directory, List<string> errors)
    {
        var settings = Settings.Current.StartMenu;
        var taskbar = Settings.Current.Taskbar;
        var pins = host.Pins;
        var start = pins.Start;
        var paths = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
        if (paths.Count < 5) return new { skipped = $"only {paths.Count} app(s) to pin" };
        var screens = AppBarScreen.FromAllScreens().ToList();
        if (screens.Count == 0) return new { skipped = "no monitors" };
        string main = (screens.FirstOrDefault(screen => screen.Primary) ?? screens[0]).DeviceName;

        bool switchBefore = settings.PinsPerMonitor;
        var monitorsBefore = taskbar.Monitors;
        int columnsBefore = pins.Columns;
        int rowsBefore = pins.Rows;
        var steps = new List<string>();
        try
        {
            taskbar.Monitors = new Dictionary<string, MonitorSettings>(StringComparer.OrdinalIgnoreCase);
            settings.PinsPerMonitor = false;
            settings.Pinned = paths.ToList();
            settings.PinFolders = new List<PinFolderEntry> { new() { Name = "Tools", Items = new List<string> { paths[3], paths[4] } } };
            settings.TileSizes = null;
            settings.TilePlaces = null;
            pins.Columns = 4;
            pins.Rows = 5;
            pins.ReloadStart();

            // The tiles as numbers, each the app's place in the list above; a folder as [its apps].
            string Name(IStartTile tile) => tile is PinFolder folder
                ? $"[{string.Join(" ", folder.Items.Select(pin => paths.IndexOf(pin.Path)))}]"
                : paths.IndexOf(((PinnedItem)tile).Path).ToString();
            PinnedItem Pin(int app) => pins.FindStart(paths[app]) ?? throw new InvalidOperationException($"app {app} is not pinned");
            PinFolder? Folder() => start.OfType<PinFolder>().FirstOrDefault();

            var page = new SettingsView(host, SettingsPage.StartMenu) { Width = 880, Height = 700 };
            var pageStage = new Stage(page, 880, 700);
            try
            {
                await Task.Delay(400);
                var board = Inside<PinBoard>(page).FirstOrDefault()
                    ?? throw new InvalidOperationException("the Start menu page has no board of pinned tiles");
                var row = RowTitled(page, "Arrange the pinned apps");
                double top = (row ?? (FrameworkElement)board).TranslatePoint(new Point(), page).Y;
                page.ScrollForTest(Math.Max(0, top - 70));
                await Task.Delay(300);
                // The same place again after the page's width has changed, for the pictures.
                async Task ToBoardAsync()
                {
                    page.ScrollForTest(0);
                    await Task.Delay(100);
                    page.ScrollForTest(Math.Max(0, (row ?? (FrameworkElement)board).TranslatePoint(new Point(), page).Y - 70));
                    await Task.Delay(200);
                }

                // The board's tiles, read row by row as it shows them, and where they are: the same as the pins have them
                // while none is hidden.
                string Shown() => string.Join(" ", board.OnBoard
                    .OrderBy(tile => board.SpotShown(tile)?.Y ?? int.MaxValue).ThenBy(tile => board.SpotShown(tile)?.X ?? int.MaxValue)
                    .Select(Name));
                void Expect(string what, string shown, bool asKept = true)
                {
                    string now = Shown();
                    string tray = string.Join(" ", board.InTray.Select(Name));
                    string spots = string.Join(" ", board.OnBoard.Select(tile => $"{Name(tile)}@{board.SpotShown(tile)?.X},{board.SpotShown(tile)?.Y}"));
                    steps.Add($"{what}: {now} ({spots})" + (tray.Length > 0 ? $"; hidden: {tray}" : ""));
                    if (now != shown) errors.Add($"Pin board ({what}): it shows {now}, not {shown}");
                    if (!asKept) return;
                    foreach (var tile in board.OnBoard.Where(tile => tile.Spot != null && board.SpotShown(tile) != tile.Spot))
                    {
                        errors.Add($"Pin board ({what}): {Name(tile)} is shown at {board.SpotShown(tile)}, not where it is kept, {tile.Spot}");
                    }
                }
                void ExpectHidden(string what, string hidden)
                {
                    string tray = string.Join(" ", board.InTray.Select(Name));
                    string chosen = host.StartPinsShownOn(main) is { } shownThere
                        ? string.Join(" ", start.Where(tile => !PinStore.Shows(tile, shownThere)).Select(Name))
                        : "";
                    if (tray != hidden) errors.Add($"Pin board ({what}): the tray holds \"{tray}\", not \"{hidden}\"");
                    if (chosen != hidden) errors.Add($"Pin board ({what}): the main display hides \"{chosen}\", not \"{hidden}\"");
                }
                // A drag as the mouse makes it: taken at the tile's middle, moved there in a few steps, let go.
                async Task DragAsync(IStartTile tile, Point to, string? picture = null, Action? whileHeld = null)
                {
                    var from = board.CentreOf(tile) ?? throw new InvalidOperationException($"{Name(tile)} is not on the board");
                    if (!board.Press(tile, from)) throw new InvalidOperationException($"{Name(tile)} could not be taken hold of");
                    for (int step = 1; step <= 4; step++)
                    {
                        board.Drag(new Point(from.X + ((to.X - from.X) * step / 4), from.Y + ((to.Y - from.Y) * step / 4)));
                    }
                    whileHeld?.Invoke();
                    if (picture != null)
                    {
                        await Task.Delay(150);
                        pageStage.Save(Path.Combine(directory, picture));
                    }
                    board.Release();
                    await Task.Delay(350);
                }

                // Off, as it starts: one board, every tile on it, as many places across as the menu has room for.
                Expect("off, as pinned", "0 1 2 [3 4]");
                if (board.ShowsMonitors || board.InTray.Count > 0) errors.Add("Pin board: with the switch off, it should show no monitors and no tray");
                if (board.ColumnsShown != 4) errors.Add($"Pin board: it shows {board.ColumnsShown} places across, not the menu's 4");
                pageStage.Save(Path.Combine(directory, "settings-pin-board.png"));

                // As many rows as the menu shows at its tallest, however few the tiles use, and a button to pin another app.
                if (board.RowsShown != (5, 5)) errors.Add($"Pin board: it shows {board.RowsShown.Rows} rows, the menu's last at {board.RowsShown.Fold}, not 5 and 5");
                if (!Inside<Button>(board).Any(button => AutomationProperties.GetName(button) == "Pin an app")) errors.Add("Pin board: there is no \"Pin an app\" button");

                // A menu with room for only a row: the board shows the rows past it under a dashed line, with a row to
                // spare, and the note under the board says the menu scrolls to them.
                pins.Rows = 1;
                page.LoadValues();
                await Task.Delay(200);
                if (board.RowsShown != (2, 1)) errors.Add($"Pin board: with the menu's room for a row, it shows {board.RowsShown.Rows} rows, the menu's last at {board.RowsShown.Fold}, not 2 and 1");
                if (!Inside<TextBlock>(board).Any(text => text.IsVisible && text.Text.Contains("dashed line")))
                {
                    errors.Add("Pin board: past the menu's last row, the note under the board does not say the menu scrolls");
                }
                pageStage.Save(Path.Combine(directory, "settings-pin-board-fold.png"));
                pins.Rows = 5;
                page.LoadValues();
                await Task.Delay(200);
                if (board.RowsShown != (5, 5)) errors.Add($"Pin board: back to the menu's room for 5 rows, it shows {board.RowsShown.Rows}, the menu's last at {board.RowsShown.Fold}");
                if (Inside<TextBlock>(board).Any(text => text.IsVisible && text.Text.Contains("dashed line")))
                {
                    errors.Add("Pin board: with every row in the menu's room, the note under the board still says the menu scrolls");
                }

                // An app browsed for that is pinned already, in a folder: nothing moves, and its folder is chosen.
                board.PinApp(paths[3]);
                await Task.Delay(200);
                if (!ReferenceEquals(board.Picked, Folder())) errors.Add("Pin board: an app pinned again that is in a folder should choose its folder");
                Expect("an app in a folder pinned again", "0 1 2 [3 4]");

                // A click, a press let go where it was, chooses a tile; its size and what can be done with it show under
                // the board.
                var one = Pin(1);
                if (!board.Press(one, board.CentreOf(one) ?? default)) errors.Add("Pin board: a tile could not be clicked");
                board.Release();
                if (!ReferenceEquals(board.Picked, one)) errors.Add("Pin board: a click on a tile did not choose it");
                await Task.Delay(200);
                pageStage.Save(Path.Combine(directory, "settings-pin-board-chosen.png"));

                // Dragged to the top left: the place is marked while it is held, and the tiles in the way make room.
                bool marked = false;
                await DragAsync(Pin(2), board.SpotPoint(default, Pin(2).Size), "settings-pin-board-drag.png", () => marked = board.Marking);
                if (!marked) errors.Add("Pin board: the place a held tile would go to was not marked");
                Expect("2 dragged to the top left", "2 0 1 [3 4]");
                if (!ReferenceEquals(board.Picked, Pin(2))) errors.Add("Pin board: a tile dragged should be the one chosen after");

                // Dragged under the others, to a row of its own; the place it left closes up.
                await DragAsync(Pin(1), board.SpotPoint(new TileSpot(0, 2), Pin(1).Size));
                Expect("1 dragged to the row under", "2 0 [3 4] 1");
                if (board.SpotShown(Pin(1)) != new TileSpot(0, 2)) errors.Add($"Pin board: 1 dragged to 0,2 is shown at {board.SpotShown(Pin(1))}");

                // Called off, or let go off the board: nothing moves.
                var before = start.ToDictionary(tile => tile, tile => tile.Spot);
                var zero = Pin(0);
                var at = board.CentreOf(zero) ?? default;
                board.Press(zero, at);
                board.Drag(new Point(at.X + 120, at.Y + 60));
                board.Cancel();
                await DragAsync(zero, new Point(-400, -400));
                if (start.Any(tile => before.TryGetValue(tile, out var spot) && spot != tile.Spot) || board.Marking)
                {
                    errors.Add("Pin board: a drag called off, or let go off the board, moved a tile");
                }
                Expect("a drag called off, and one let go off the board", "2 0 [3 4] 1");

                // Another size, from the choices under the board: the tiles in its way make room.
                board.Choose(zero);
                board.ChooseSize(TileSize.Wide);
                await Task.Delay(350);
                if (zero.Size != TileSize.Wide) errors.Add($"Pin board: 0 made wide is {zero.Size}");
                // Wide, it reaches the folder's place, and the folder moves down a row.
                Expect("0 made wide", "2 0 1 [3 4]");
                pageStage.Save(Path.Combine(directory, "settings-pin-board-wide.png"));
                board.ChooseSize(TileSize.Medium);
                await Task.Delay(350);
                if (zero.Size != TileSize.Medium) errors.Add($"Pin board: 0 made medium again is {zero.Size}");

                // On: the monitors, the main display chosen, nothing hidden yet.
                settings.PinsPerMonitor = true;
                page.LoadValues();
                await Task.Delay(200);
                if (!board.ShowsMonitors || board.Device != main) errors.Add($"Pin board: switched on, it shows {board.Device ?? "no monitor"}, not the main display");
                ExpectHidden("switched on", "");

                // A narrow window: the row over the board and the one under it go onto more lines. Every part of them
                // stays whole and at its own size, none over another, and the note keeps room for its words.
                var chosenBefore = board.Picked;
                board.Choose(Pin(0));
                await Task.Delay(100);
                var wide = board.HeaderParts.Concat(board.FooterParts).ToDictionary(part => part.Name, part => part.Box);
                var lines = new List<string>();
                foreach (double width in new[] { 760.0, 684, 600 })
                {
                    page.Width = width;
                    await Task.Delay(200);
                    await ToBoardAsync();
                    foreach (var parts in new[] { board.HeaderParts, board.FooterParts })
                    {
                        lines.Add($"{width} (board {board.ActualWidth:0}): " + string.Join(", ", parts.Select(part => $"{part.Name} {part.Box.Width:0}x{part.Box.Height:0} at {part.Box.X:0},{part.Box.Y:0}")));
                        if (parts.Count != 4) errors.Add($"Pin board: in a page {width} wide, a part of the rows around the board is gone");
                        foreach (var (name, box) in parts)
                        {
                            if (box.IsEmpty || box.Width < 1 || box.Left < -0.5 || box.Right > board.ActualWidth + 0.5)
                            {
                                errors.Add($"Pin board: in a page {width} wide, {name} is cut off");
                            }
                            if (name is not ("the note" or "the monitors" or "the tile's name") && (Math.Abs(box.Height - wide[name].Height) > 0.5 || Math.Abs(box.Width - wide[name].Width) > 0.5))
                            {
                                errors.Add($"Pin board: in a page {width} wide, {name} is {box.Width:0} by {box.Height:0}, not {wide[name].Width:0} by {wide[name].Height:0}");
                            }
                            if (name == "the note" && (box.Height > 54 || box.Width < Math.Min(wide[name].Width, 120)))
                            {
                                errors.Add($"Pin board: in a page {width} wide, the note over the board is squeezed to {box.Width:0} by {box.Height:0}");
                            }
                            if (parts.Any(other => other.Name != name && Rect.Inflate(other.Box, -0.5, -0.5).IntersectsWith(Rect.Inflate(box, -0.5, -0.5))))
                            {
                                errors.Add($"Pin board: in a page {width} wide, {name} is over another part of its row");
                            }
                        }
                    }
                    pageStage.Save(Path.Combine(directory, $"settings-pin-board-narrow-{width}.png"));
                    board.BringIntoView(new Rect(0, board.ActualHeight - 10, 10, 10));
                    await Task.Delay(150);
                    pageStage.Save(Path.Combine(directory, $"settings-pin-board-narrow-{width}-under.png"));
                }
                steps.Add("the rows around the board, narrower: " + string.Join(" | ", lines));
                page.Width = 880;
                board.Choose(chosenBefore);
                await Task.Delay(200);
                await ToBoardAsync();

                // Into the tray: hidden there, the rest closing up; out of it, shown there again where it is dropped.
                bool lit = false;
                await DragAsync(Pin(1), board.TrayPoint, "settings-pin-board-to-tray.png", () => lit = board.TrayLit);
                if (!lit) errors.Add("Pin board: the tray was not lit while a tile was held over it");
                ExpectHidden("1 dragged into the tray", "1");
                Expect("1 dragged into the tray", "2 0 [3 4]", asKept: false);
                pageStage.Save(Path.Combine(directory, "settings-pin-board-hidden.png"));
                await DragAsync(Pin(1), board.SpotPoint(new TileSpot(2, 2), Pin(1).Size));
                ExpectHidden("1 dragged out of the tray", "");
                Expect("1 dragged out of the tray, under 0", "2 0 1 [3 4]");
                if (board.SpotShown(Pin(1)) != new TileSpot(2, 2)) errors.Add($"Pin board: 1 dragged out of the tray to 2,2 is shown at {board.SpotShown(Pin(1))}");

                // The first tile hidden, its column closing up, then dropped back on the top left: it goes there, not
                // after the tile that showed first while it was hidden.
                await DragAsync(Pin(2), board.TrayPoint);
                ExpectHidden("2 dragged into the tray", "2");
                await DragAsync(Pin(2), board.SpotPoint(default, Pin(2).Size));
                ExpectHidden("2 dragged back to the top left", "");
                Expect("2 dragged back to the top left", "2 0 1 [3 4]");

                // The button under the board, and a folder, which goes with its apps.
                board.Choose(Pin(2));
                board.ToggleHidden();
                ExpectHidden("2 hidden with the button", "2");
                board.ToggleHidden();
                ExpectHidden("2 shown with the button", "");
                await DragAsync(Folder()!, board.TrayPoint);
                ExpectHidden("the folder dragged into the tray", "[3 4]");

                // Another monitor has its own choice; "Show all" brings every tile back on the one chosen.
                if (screens.FirstOrDefault(screen => screen.DeviceName != main) is { } other)
                {
                    board.SelectMonitor(other.DeviceName);
                    await Task.Delay(200);
                    if (board.Device != other.DeviceName || board.InTray.Count > 0) errors.Add("Pin board: another monitor should show its own tiles, none hidden");
                    board.SelectMonitor(main);
                    await Task.Delay(200);
                    if (board.InTray.Count != 1) errors.Add("Pin board: back on the main display, the folder should still be hidden there");
                }
                var showAll = Inside<Button>(board).FirstOrDefault(button => AutomationProperties.GetName(button) == "Show all");
                if (showAll == null) errors.Add("Pin board: there is no \"Show all\" button");
                else
                {
                    showAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Task.Delay(300);
                    if (host.StartPinsShownOn(main) != null || board.InTray.Count > 0) errors.Add("Pin board: \"Show all\" did not show every tile again");
                }

                // Unpinned, and a folder ungrouped, from the button under the board.
                board.Choose(Pin(2));
                board.RemoveChosen();
                await Task.Delay(300);
                if (pins.FindStart(paths[2]) != null) errors.Add("Pin board: \"Unpin\" did not unpin the tile chosen");
                board.Choose(Folder());
                board.RemoveChosen();
                await Task.Delay(300);
                if (Folder() != null) errors.Add("Pin board: \"Ungroup\" did not ungroup the folder chosen");
                Expect("2 unpinned, the folder ungrouped", "0 1 3 4");

                // Off again: one board, the tray and the monitors gone.
                settings.PinsPerMonitor = false;
                page.LoadValues();
                if (board.ShowsMonitors || board.InTray.Count > 0) errors.Add("Pin board: switched off again, the monitors and the tray should go");

                // Pins from before tiles had spots, the first hidden here though the menu last showed it: a tile dropped
                // goes where the board shows, not where the menu's monitor would have put it.
                settings.Pinned = paths.Take(4).ToList();
                settings.PinFolders = null;
                settings.TilePlaces = null;
                pins.ReloadStart();
                settings.PinsPerMonitor = true;
                host.ShowStartTileOn(main, Pin(0), false);
                page.LoadValues();
                await Task.Delay(300);
                foreach (var tile in start) tile.ShownInMenu = true;
                Expect("unplaced, 0 hidden", "1 2 3", asKept: false);
                // Showing them all only shows them: none is given a place, so the order stays as pinned.
                if (showAll != null)
                {
                    showAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await Task.Delay(300);
                    Expect("unplaced, all shown again", "0 1 2 3", asKept: false);
                    if (start.Any(tile => tile.Spot != null)) errors.Add("Pin board: \"Show all\" gave unplaced tiles places");
                    host.ShowStartTileOn(main, Pin(0), false);
                    page.LoadValues();
                    await Task.Delay(300);
                }
                await DragAsync(Pin(3), board.SpotPoint(board.SpotShown(Pin(2)) ?? default, Pin(3).Size));
                Expect("unplaced, 3 dragged onto 2", "1 3 2");

                // The first three columns hidden here, closing up: the board shows more places across than the grid every
                // monitor shares has past its last column, and none of them is marked; a tile goes to the place marked
                // (the one there moving back, here into a column hidden here, which opens again: the tile hidden in that
                // place is not in its way, and takes the place the dragged one left).
                settings.Pinned = paths.ToList();
                settings.TilePlaces = null;
                pins.ReloadStart();
                foreach (var tile in start) tile.ShownInMenu = true;
                pins.PlaceAt(Pin(4), new TileSpot(6, 2));
                host.ShowAllStartTilesOn(main);
                foreach (int app in new[] { 0, 1, 2 }) host.ShowStartTileOn(main, Pin(app), false);
                page.LoadValues();
                await Task.Delay(300);
                Expect("0 1 2 hidden, 3 over 4 in the last column", "3 4", asKept: false);
                TileSpot? mark = null;
                await DragAsync(Pin(4), board.SpotPoint(new TileSpot(2, 0), Pin(4).Size), whileHeld: () => mark = board.MarkedSpot);
                if (mark?.X != 0) errors.Add($"Pin board: held right of the last column there is, it is marked at {mark}");
                if (Pin(4).Spot != new TileSpot(6, 0)) errors.Add($"Pin board: 4, marked on the top of the last column, is kept at {Pin(4).Spot}");
                if (Pin(3).Spot != new TileSpot(4, 0) || Pin(2).Spot != new TileSpot(6, 2))
                {
                    errors.Add($"Pin board: 4 dropped on 3 left 3 at {Pin(3).Spot} and 2, hidden, at {Pin(2).Spot}, not 4,0 and 6,2");
                }
                Expect("4 held right of the last column", "3 4", asKept: false);

                // A large tile, two rows high, dropped under the others: its top goes in the row under them, and none of
                // them moves. The menu has room for a row only here, so the board is no taller than the tiles and the
                // room it keeps under them.
                pins.Rows = 1;
                host.ShowAllStartTilesOn(main);
                page.LoadValues();
                await Task.Delay(300);
                board.Choose(Pin(1));
                board.ChooseSize(TileSize.Large);
                await Task.Delay(350);
                var others = start.Where(tile => !ReferenceEquals(tile, Pin(1))).ToList();
                int under = others.Max(tile => (board.SpotShown(tile)?.Y ?? 0) + TileSpot.Footprint(tile.Size).Down);
                var othersBefore = others.ToDictionary(tile => tile, tile => tile.Spot);
                Expect("1 made large", Shown());
                mark = null;
                await DragAsync(Pin(1), board.SpotPoint(new TileSpot(0, under), TileSize.Large), whileHeld: () => mark = board.MarkedSpot);
                if (mark?.Y != under) errors.Add($"Pin board: a large tile held under the others is marked at {mark}, not with its top at {under}");
                if (others.Any(tile => othersBefore[tile] != tile.Spot)) errors.Add("Pin board: a large tile dropped under the others moved them");
                if (board.SpotShown(Pin(1)) != mark) errors.Add($"Pin board: 1 was marked at {mark} but is shown at {board.SpotShown(Pin(1))}");
                Expect("1, large, dragged under the others", Shown());
                pins.Rows = 5;

                // A tile hidden here in a row with tiles shown: 1, between 0 and 2 and over 3. Its place looks empty on
                // the board, and a tile dropped there goes there: 1 takes the place it left and no tile shown moves,
                // whatever the menu last showed.
                settings.Pinned = paths.Take(4).ToList();
                settings.TileSizes = null;
                settings.TilePlaces = new Dictionary<string, TilePlace?>(StringComparer.OrdinalIgnoreCase)
                {
                    [paths[0]] = new() { Column = 0, Row = 0 },
                    [paths[1]] = new() { Column = 1, Row = 0 },
                    [paths[2]] = new() { Column = 2, Row = 0 },
                    [paths[3]] = new() { Column = 1, Row = 1 },
                };
                pins.ReloadStart();
                foreach (var tile in start) tile.ShownInMenu = true;
                host.ShowAllStartTilesOn(main);
                host.ShowStartTileOn(main, Pin(1), false);
                page.LoadValues();
                await Task.Delay(300);
                Expect("1 hidden between 0 and 2, over 3", "0 2 3", asKept: false);
                await DragAsync(Pin(3), board.SpotPoint(new TileSpot(2, 0), TileSize.Medium));
                if (Pin(0).Spot != new TileSpot(0, 0) || Pin(1).Spot != new TileSpot(2, 2) || Pin(2).Spot != new TileSpot(4, 0)
                    || Pin(3).Spot != new TileSpot(2, 0))
                {
                    errors.Add($"Pin board: 3 dragged to the place 1, hidden, is in left 0 to 3 at {Pin(0).Spot}, {Pin(1).Spot}, {Pin(2).Spot}, {Pin(3).Spot}");
                }
                Expect("3 dragged to the place 1, hidden, is in", "0 3 2", asKept: false);

                // A wide tile hidden between two shown ones, its columns closed up: dragged back out of the tray between
                // them, it goes there again, and neither of them moves.
                settings.Pinned = paths.Take(3).ToList();
                settings.TileSizes = new Dictionary<string, TileSize>(StringComparer.OrdinalIgnoreCase) { [paths[1]] = TileSize.Wide };
                settings.TilePlaces = null;
                pins.ReloadStart();
                foreach (var tile in start) tile.ShownInMenu = true;
                pins.PlaceAt(Pin(2), new TileSpot(6, 0));
                host.ShowAllStartTilesOn(main);
                host.ShowStartTileOn(main, Pin(1), false);
                page.LoadValues();
                await Task.Delay(300);
                Expect("1, wide, hidden between 0 and 2", "0 2", asKept: false);
                mark = null;
                await DragAsync(Pin(1), board.SpotPoint(new TileSpot(2, 0), TileSize.Wide), whileHeld: () => mark = board.MarkedSpot);
                if (mark != new TileSpot(2, 0)) errors.Add($"Pin board: 1, wide, held between 0 and 2 is marked at {mark}, not 2,0");
                if (Pin(0).Spot != new TileSpot(0, 0) || Pin(1).Spot != new TileSpot(2, 0) || Pin(2).Spot != new TileSpot(6, 0))
                {
                    errors.Add($"Pin board: 1, wide, dragged back between 0 and 2 left them at {Pin(0).Spot}, {Pin(1).Spot}, {Pin(2).Spot}");
                }
                Expect("1, wide, dragged back between 0 and 2", "0 1 2");

                // Another app pinned from the list "Pin an app" opens, made here on a page of its own rather than opened
                // over the screen: it has the apps not pinned yet, found by name, and Enter pins the first one, in the
                // first free place, shown on this monitor and chosen; Escape closes it.
                bool Same(string? path, string other) => string.Equals(path, other, StringComparison.OrdinalIgnoreCase);
                var notPinned = board.AppsToPin("").Select(app => AppCatalog.PinPath(app)).ToList();
                if (notPinned.Any(path => paths.Take(3).Any(pinned => Same(path, pinned))) || !notPinned.Any(path => Same(path, paths[3])))
                {
                    errors.Add("Pin board: the list of apps to pin should leave out the apps pinned and have the others");
                }
                string named = host.Apps.Apps.First(app => Same(AppCatalog.PinPath(app), paths[3])).DisplayName ?? "";
                var picked = board.AppsToPin(named).FirstOrDefault();
                string? pickedPath = picked == null ? null : AppCatalog.PinPath(picked);
                if (pickedPath == null) errors.Add($"Pin board: the list of apps to pin finds nothing called \"{named}\"");
                bool closed = false;
                var (picker, search) = board.NewPicker(() => closed = true);
                var pickerStage = new Stage(picker, 340, 430);
                try
                {
                    await Task.Delay(300);
                    pickerStage.Save(Path.Combine(directory, "settings-pin-board-add.png"));
                    void PressKey(Key key) => search.RaiseEvent(
                        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    search.Text = named;
                    PressKey(Key.Enter);
                    await Task.Delay(350);
                    var added = pins.FindStart(pickedPath);
                    if (!closed) errors.Add("Pin board: Enter in the list of apps to pin did not close it");
                    if (added == null) errors.Add($"Pin board: Enter in the list of apps to pin did not pin \"{named}\"");
                    else
                    {
                        if (!ReferenceEquals(board.Picked, added)) errors.Add("Pin board: an app pinned from the list should be the tile chosen");
                        if (host.StartPinsShownOn(main) is { } shown && !shown.Contains(added.Path)) errors.Add("Pin board: an app pinned from the list is not shown on the monitor the board shows");
                        if (board.SpotShown(added) != new TileSpot(0, 2)) errors.Add($"Pin board: an app pinned from the list is shown at {board.SpotShown(added)}, not in the first free place, 0,2");
                        if (board.AppsToPin("").Any(app => Same(AppCatalog.PinPath(app), added.Path))) errors.Add("Pin board: an app pinned from the list is still in it");
                        Expect("an app pinned from the list", $"0 1 2 {Name(added)}");
                    }
                    closed = false;
                    PressKey(Key.Escape);
                    if (!closed) errors.Add("Pin board: Escape in the list of apps to pin did not close it");
                    if (board.Picker != null) errors.Add("Pin board: the list of apps to pin opened over the screen");
                }
                finally
                {
                    pickerStage.Close();
                }
            }
            finally
            {
                pageStage.Close();
            }
            return new { steps };
        }
        finally
        {
            settings.PinsPerMonitor = switchBefore;
            taskbar.Monitors = monitorsBefore;
            pins.Columns = columnsBefore;
            pins.Rows = rowsBefore;
        }
    }
}
