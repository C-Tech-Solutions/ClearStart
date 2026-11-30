using System.IO;

namespace ClearStart;

// The start menu's pinned tiles and folders. Done in memory with apps from the list; the caller reads the pins back
// from the settings as they were afterwards, and nothing is saved.
internal static partial class SelfTest
{
    /// <summary>
    /// Tiles dropped on one another to make a folder, moved, put into a folder and taken out, renamed, sorted and
    /// unpinned, the way a drag or the right-click menu does it, and read back through the settings file.
    /// </summary>
    private static async Task<object> CheckPinFoldersAsync(ShellHost host, StartMenuView menu, Stage stage, string directory,
        List<string> errors)
    {
        var settings = Settings.Current.StartMenu;
        var pins = host.Pins;
        var start = pins.Start;
        var paths = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();

        menu.SetQuery("");
        menu.ShowFolder(null);
        settings.Pinned = paths.Take(4).ToList();
        settings.PinFolders = null;
        settings.TileSizes = null;
        settings.TilePlaces = null;
        pins.ReloadStart();
        if (paths.Count < 5 || start.Count < 4) return new { skipped = $"only {paths.Count} app(s) to pin" };

        // The tiles as numbers, each the app's place in the list above; a folder as [name: its apps].
        string Shape() => string.Join(" ", start.Select(tile => tile is PinFolder folder
            ? $"[{folder.Name}: {string.Join(" ", folder.Items.Select(pin => paths.IndexOf(pin.Path)))}]"
            : paths.IndexOf(((PinnedItem)tile).Path).ToString()));
        PinnedItem Pin(int app) => pins.FindStart(paths[app]) ?? throw new InvalidOperationException($"app {app} is not pinned");
        // Where each tile sits, in halves of a place across and down, in the same order; "-" for none.
        string Spots() => string.Join(" ", start.Select(tile => tile.Spot is { } spot ? $"{spot.X},{spot.Y}" : "-"));
        var steps = new List<string>();
        void Expect(string what, string shape, string? spots = null)
        {
            string now = Shape(), at = Spots();
            steps.Add($"{what}: {now} at {at}");
            if (now != shape) errors.Add($"Pinned folders ({what}): the tiles are {now}, not {shape}");
            if (spots != null && at != spots) errors.Add($"Pinned folders ({what}): the tiles are at {at}, not {spots}");
        }

        Expect("pinned", "0 1 2 3", "- - - -");
        menu.DropOnTile(Pin(1), 0, 0.5);
        Expect("1 dropped on 0", "[Folder: 0 1] 2 3", "0,0 2,0 4,0");
        menu.DropAt(Pin(3), new TileSpot(2, 0));
        Expect("3 dropped where 2 is, 2 bumped along into the place 3 left", "[Folder: 0 1] 3 2", "0,0 2,0 4,0");
        menu.DropOnTile(Pin(2), 0, 0.5);
        Expect("2 dropped on the folder", "[Folder: 0 1 2] 3", "0,0 2,0");
        menu.DropAt(Pin(3), new TileSpot(2, 0));
        Expect("3 dropped where it is already", "[Folder: 0 1 2] 3", "0,0 2,0");
        menu.DropOnTile(Pin(3), 1, 0.5);
        Expect("3 dropped on itself", "[Folder: 0 1 2] 3", "0,0 2,0");

        var folder = (PinFolder)start[0];
        pins.RenameFolder(folder, "   ");
        if (folder.Name != PinFolder.DefaultName) errors.Add($"Pinned folders: a blank name became \"{folder.Name}\", not \"Folder\"");
        pins.RenameFolder(folder, "  Tools ");
        Expect("renamed", "[Tools: 0 1 2] 3");
        bool listed = settings.Pinned is { } pinned && pinned.SequenceEqual(paths.Take(4))
            && settings.PinFolders is [{ Name: "Tools" } entry] && entry.Items.SequenceEqual(paths.Take(3));
        if (!listed) errors.Add("Pinned folders: the settings do not list the pins and the folder as the menu shows them");
        bool kept = settings.PinFolders is [{ Place: { Column: 0, Row: 0 } }]
            && settings.TilePlaces is { Count: 1 } places && places.GetValueOrDefault(paths[3]) is { Column: 1, Row: 0 };
        if (!kept) errors.Add("Pinned folders: the settings do not keep where the folder and the tile are");

        // Through the settings file and back.
        var read = Settings.Parse(Settings.Write(Settings.Current));
        settings.Pinned = read.StartMenu.Pinned;
        settings.PinFolders = read.StartMenu.PinFolders;
        settings.TilePlaces = read.StartMenu.TilePlaces;
        pins.ReloadStart();
        Expect("read back from the file", "[Tools: 0 1 2] 3", "0,0 2,0");
        if (!pins.IsPinnedToStart(paths[2])) errors.Add("Pinned folders: an app in a folder should count as pinned to Start");

        // In the open folder: moved, and an app from the list dragged in.
        menu.ShowFolder((PinFolder)start[0]);
        menu.DropOnTile(Pin(0), 2, 0.9);
        Expect("0 moved to the end of the folder", "[Tools: 1 2 0] 3");
        menu.DropOnTile(paths[4], 0, 0.1);
        Expect("4 dragged from the list to the front of the folder", "[Tools: 4 1 2 0] 3");
        pins.MoveOutOfFolder(Pin(1));
        // The first free place after the folder, in the two columns the tiles take: under it.
        Expect("1 taken out of the folder", "[Tools: 4 2 0] 3 1", "0,0 2,0 0,2");
        if (menu.ShownFolder != start[0]) errors.Add("Pinned folders: the folder should stay open while it has apps in it");
        // Dragged out of the tray, an app takes the tray away, and can be dropped among the pins.
        menu.DragOutOfTray(Pin(2));
        if (menu.ShownFolder != null) errors.Add("Pinned folders: an app dragged out of the folder's tray should close it");
        menu.DropAt(Pin(2), new TileSpot(2, 2));
        Expect("2 dragged out of the folder, beside 1", "[Tools: 4 0] 3 1 2", "0,0 2,0 0,2 2,2");
        menu.ShowFolder((PinFolder)start[0]);

        folder = (PinFolder)start[0];
        pins.SortStart(folder);
        var names = folder.Items.Select(pin => pin.Name).ToList();
        steps.Add("folder sorted: " + Shape());
        if (!names.SequenceEqual(names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)))
        {
            errors.Add("Pinned folders: sorted, the folder's apps are not in order of name: " + string.Join(", ", names));
        }

        foreach (int app in new[] { 4, 2, 0 }) pins.UnpinFromStart(paths[app]);
        if (menu.ShownFolder != null) errors.Add("Pinned folders: the folder's tray should close when its folder goes");
        // The place the folder had stays empty: the others stay where they are.
        Expect("the folder's apps unpinned", "3 1", "2,0 0,2");
        if (settings.PinFolders != null) errors.Add("Pinned folders: with no folders left, the settings should list none");

        // An app from the list dropped on a pin: a new folder with both, where the pin was.
        menu.DropOnTile(paths[0], 0, 0.5);
        Expect("0 dragged from the list onto 3", "[Folder: 3 0] 1", "2,0 0,2");
        pins.Ungroup((PinFolder)start[0]);
        Expect("ungrouped", "3 1 0", "2,0 0,2 2,2");

        // The same with the motion: the icon lifted and flown to its place, a folder's tray opened out of its tile
        // and closed again before it was done. Pictures part of the way, and once it is all over, nothing is left
        // moved, faint or shown. The tiles were made again just now; their icons come first.
        await Task.Delay(1000);
        menu.DropAt(Pin(0), new TileSpot(0, 0), lift: true);
        Expect("0 lifted and dropped in the empty place at the top left", "0 3 1", "0,0 2,0 0,2");
        if (Motion.On && !menu.Floating) errors.Add("Pinned folders: a dropped tile's icon should fly to its place");
        await Task.Delay(80);
        stage.Save(Path.Combine(directory, "startmenu-pin-landing.png"));
        await Task.Delay(500);
        menu.DropOnTile(Pin(1), 0, 0.5, lift: true);
        Expect("1 lifted and dropped on 0, its row closing up", "[Folder: 0 1] 3", "0,0 2,0");
        await Task.Delay(500);
        menu.ShowFolder((PinFolder)start[0], animate: true);
        await Task.Delay(90);
        stage.Save(Path.Combine(directory, "startmenu-folder-opening.png"));
        menu.ShowFolder(null, animate: true);
        await Task.Delay(90);
        stage.Save(Path.Combine(directory, "startmenu-folder-closing.png"));
        await Task.Delay(1000);
        if (menu.Unsettled() is { } left) errors.Add("Pinned folders: after the animations, " + left);

        // Dropped where another tile is, the tiles from there on are bumped along the rows, wrapping within as many
        // places across as the tiles take, until one finds an empty place: two across stay two, one stays one. A tile
        // moved further on has those between move back into the place it left.
        void Lay(params (double Column, double Row)[] at)
        {
            settings.Pinned = paths.Take(at.Length).ToList();
            settings.PinFolders = null;
            settings.TileSizes = null;
            settings.TilePlaces = new Dictionary<string, TilePlace?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < at.Length; i++) settings.TilePlaces[paths[i]] = new TilePlace { Column = at[i].Column, Row = at[i].Row };
            pins.ReloadStart();
        }
        Lay((0, 0), (1, 0), (0, 1), (1, 1));
        Expect("laid out two across", "0 1 2 3", "0,0 2,0 0,2 2,2");
        menu.DropAt(paths[4], new TileSpot(2, 0));
        Expect("4 dragged from the list onto 1, the rest bumped along, two across", "0 4 1 2 3", "0,0 2,0 0,2 2,2 0,4");
        menu.DropAt(Pin(0), new TileSpot(0, 2));
        Expect("0 dropped where 1 is, 4 and 1 moving back into its place", "4 1 0 2 3", "0,0 2,0 0,2 2,2 0,4");
        menu.DropAt(Pin(3), new TileSpot(2, 0));
        Expect("3 dropped where 1 is, the rest bumped along into the place it left", "4 3 1 0 2", "0,0 2,0 0,2 2,2 0,4");
        Lay((0, 0), (0, 1), (0, 2));
        menu.DropAt(paths[3], new TileSpot(0, 2));
        Expect("3 dragged from the list onto 1, one across", "0 3 1 2", "0,0 0,2 0,4 0,6");
        menu.DropAt(Pin(2), new TileSpot(2, 0));
        Expect("2 dropped in the spare column beside 0", "0 2 3 1", "0,0 2,0 0,2 0,4");

        // Edited by hand: a folder listing an app that is not pinned, and an app listed in two folders (the first keeps it).
        settings.Pinned = new List<string> { paths[0], paths[1], paths[3] };
        settings.PinFolders = new List<PinFolderEntry>
        {
            new() { Name = "A", Items = new List<string> { paths[1], paths[2], paths[0] } },
            new() { Name = "B", Items = new List<string> { paths[0], paths[3] } },
        };
        settings.TilePlaces = null;
        pins.ReloadStart();
        Expect("hand-edited", "[A: 1 0] [B: 3]");

        // Pictures: a folder among the pins, then open.
        settings.Pinned = paths.ToList();
        settings.PinFolders = new List<PinFolderEntry> { new() { Name = "Tools", Items = paths.Skip(1).Take(4).ToList() } };
        settings.TilePlaces = null;
        pins.ReloadStart();
        await Task.Delay(1500);
        stage.Save(Path.Combine(directory, "startmenu-folder.png"));
        menu.ShowFolder(start.OfType<PinFolder>().First());
        await Task.Delay(1000);
        stage.Save(Path.Combine(directory, "startmenu-folder-open.png"));
        menu.ShowFolder(null);
        return steps;
    }
}
