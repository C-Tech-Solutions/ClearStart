using System.IO;
using System.Windows;

namespace ClearStart;

// The start menu as big as its pinned tiles need: narrower with fewer of them across, shorter with fewer rows, up to the
// size the settings give. Done in memory on menus of its own. The caller puts the pins back as they were; the other
// settings are put back here.
internal static partial class SelfTest
{
    /// <summary>
    /// Fits menus with one tile and more and more medium tiles, with a large tile, with the tiles drawn bigger and with
    /// the places shown, and with a folder. Across, each must lose just the columns its tiles do not reach, keep its tiles
    /// going across as they did, and keep the list of apps and the places as wide as before; a folder, opened, must show
    /// its apps on a tray inside the menu, about as many across as down. Down, each must leave no room under both
    /// its tiles and its places, show all of them unless it is as tall as the settings allow, and be no shorter than
    /// <see cref="StartMenuView.ShortestHeight"/>. A tile made wide, and tiles pinned, while the menu is open must ask it
    /// to fit again.
    /// </summary>
    private static async Task<object> CheckMenuFitsPinsAsync(ShellHost host, string directory, List<string> errors)
    {
        var steps = new List<string>();
        var settings = Settings.Current.StartMenu;
        var paths = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToList();
        if (paths.Count < 24) return new { steps, skipped = $"only {paths.Count} app(s) to pin" };

        // Four medium tiles fit across the pins in a menu this wide, and five rows of them in one this tall.
        const int width = 940, full = 640, appsWidth = 270, placesWidth = 180;
        double shortest = StartMenuView.ShortestHeight;
        var before = (settings.Width, settings.Height, settings.PinScale, settings.ShowPlaces, settings.Places,
            settings.PlacesRowHeight, settings.Order, settings.PlacesSide, settings.AppsWidth, settings.PlacesWidth,
            settings.SearchBox, settings.PinsPerMonitor);
        try
        {
            (settings.Width, settings.Height, settings.Order, settings.PlacesSide) = (width, full, null, PlacesSide.Right);
            (settings.AppsWidth, settings.PlacesWidth, settings.SearchBox) = (appsWidth, placesWidth, SearchBoxPlace.Top);
            (settings.Places, settings.PlacesRowHeight, settings.PinsPerMonitor) = (StartMenuSettings.DefaultPlaces(), 36, false);

            // folder: how many of the pins, from the first, are in one folder; spots: where the first ones sit, in
            // places across and down.
            void Pin(int count, Dictionary<string, TileSize>? sizes = null, int folder = 0, params (double Column, double Row)[] spots)
            {
                settings.Pinned = paths.Take(count).ToList();
                settings.PinFolders = folder > 0
                    ? new List<PinFolderEntry> { new() { Name = "Tools", Items = paths.Take(folder).ToList() } }
                    : null;
                settings.TileSizes = sizes;
                settings.TilePlaces = spots.Length > 0
                    ? spots.Select((spot, i) => (Path: paths[i], Place: new TilePlace { Column = spot.Column, Row = spot.Row }))
                        .ToDictionary(pair => pair.Path, pair => (TilePlace?)pair.Place, StringComparer.OrdinalIgnoreCase)
                    : null;
                host.Pins.ReloadStart();
            }

            Dictionary<string, TileSize> FirstIs(TileSize size) => new(StringComparer.OrdinalIgnoreCase) { [paths[0]] = size };

            // across: how many medium tiles should then fit across the pins (0 with none pinned); wide: how wide the menu
            // should then be.
            async Task<Size> FitAsync(string what, int count, int across, double wide, int scale = 100, bool places = false,
                Dictionary<string, TileSize>? sizes = null, string? picture = null, int folder = 0,
                (double Column, double Row)[]? spots = null)
            {
                (settings.PinScale, settings.ShowPlaces) = (scale, places);
                Pin(count, sizes, folder, spots ?? []);
                var view = new StartMenuView(host, () => { }) { Width = width, Height = full };
                var stage = new Stage(view, width + 40, full + 40);
                try
                {
                    await Task.Delay(300);
                    var size = view.FittedSize(width, full);
                    (view.Width, view.Height) = (size.Width, size.Height);
                    view.UpdateLayout();
                    var (pins, placesLeft) = view.RoomLeft();
                    int columns = view.TileColumns();
                    steps.Add($"{what}: {size.Width:0.#} wide, {columns} tile(s) across; {size.Height:0.#} tall, "
                        + $"{pins:0.#} left under the tiles" + (places ? $", {placesLeft:0.#} under the places" : ""));

                    if (Math.Abs(size.Width - wide) > 0.5) errors.Add($"Menu fit ({what}): {size.Width:0.#} wide, not {wide:0}");
                    if (columns != across) errors.Add($"Menu fit ({what}): {columns} tile(s) fit across, not {across}");
                    var apps = view.PartPlace(MenuPart.Apps);
                    var side = view.PartPlace(MenuPart.Places);
                    if (Math.Abs(apps.Width - appsWidth) > 0.5 || Math.Abs(side.Width - placesWidth) > 0.5)
                    {
                        errors.Add($"Menu fit ({what}): the list of apps is {apps.Width:0.#} wide and the places "
                            + $"{side.Width:0.#}, not {appsWidth} and {placesWidth}");
                    }
                    var pinsPart = view.PartPlace(MenuPart.Pinned);
                    if (view.TilePlaces().Any(tile => !tile.IsEmpty && tile.Right > pinsPart.Right + 0.5))
                    {
                        errors.Add($"Menu fit ({what}): a tile reaches past the right of the pins");
                    }

                    bool tallest = size.Height >= full - 0.01, shortestOne = size.Height <= shortest + 0.01;
                    if (size.Height > full + 0.01 || size.Height < shortest - 0.01)
                    {
                        errors.Add($"Menu fit ({what}): {size.Height:0.#} tall, outside {shortest:0} to {full}");
                    }
                    if (!tallest && pins < -0.5) errors.Add($"Menu fit ({what}): the tiles are cut off by {-pins:0.#}");
                    if (!tallest && placesLeft < -0.5) errors.Add($"Menu fit ({what}): the places scroll by {-placesLeft:0.#}");
                    if (!tallest && !shortestOne && Math.Min(pins, placesLeft) > 1)
                    {
                        errors.Add($"Menu fit ({what}): {Math.Min(pins, placesLeft):0.#} left under both the tiles and the places");
                    }
                    // Fitting tries the menu at its full size in the corner; it must end up back in the middle of its stage.
                    var at = System.Windows.Media.VisualTreeHelper.GetOffset(view);
                    if (Math.Abs(at.X - (width + 40 - size.Width) / 2) > 0.5 || Math.Abs(at.Y - (full + 40 - size.Height) / 2) > 0.5)
                    {
                        errors.Add($"Menu fit ({what}): laid out at {at.X:0.#},{at.Y:0.#}, not in the middle of its stage");
                    }
                    if (picture != null) stage.Save(Path.Combine(directory, picture));
                    // Open, a folder's apps go on a tray over the menu, which keeps its size: about as many across as
                    // down, two at least, and all inside the menu.
                    if (folder > 0)
                    {
                        view.ShowFolder(host.Pins.Start.OfType<PinFolder>().First());
                        await Task.Delay(300);
                        int open = view.TrayColumns(), want = Math.Clamp((int)Math.Ceiling(Math.Sqrt(folder)), 2, 4);
                        var tray = view.TrayPlace();
                        steps.Add($"{what}, open: {open} app(s) across the tray, at {tray}");
                        if (open != want) errors.Add($"Menu fit ({what}): the open folder's tray has {open} app(s) across, not {want}");
                        if (tray is not { } bounds)
                        {
                            errors.Add($"Menu fit ({what}): the open folder's tray is not shown");
                        }
                        else
                        {
                            if (bounds.Left < -0.5 || bounds.Top < -0.5 || bounds.Right > size.Width + 0.5 || bounds.Bottom > size.Height + 0.5)
                            {
                                errors.Add($"Menu fit ({what}): the open folder's tray, at {bounds}, is not all inside the menu");
                            }
                            var inTray = view.TrayTilePlaces();
                            if (inTray.Count != folder || inTray.Any(app => app.IsEmpty || app.Left < bounds.Left - 0.5 || app.Right > bounds.Right + 0.5))
                            {
                                errors.Add($"Menu fit ({what}): the open folder's apps are not all shown across its tray");
                            }
                        }
                        view.ShowFolder(null);
                    }
                    return size;
                }
                finally
                {
                    stage.Close();
                    view.Detach();
                }
            }

            var none = await FitAsync("nothing pinned", 0, 0, width);
            await FitAsync("1 medium tile", 1, 1, width - 300);
            var two = await FitAsync("2 medium tiles", 2, 2, width - 200, picture: "startmenu-fit-two-tiles.png");
            await FitAsync("a large tile and 1 medium one", 2, 3, width - 100, sizes: FirstIs(TileSize.Large));
            var eight = await FitAsync("8 medium tiles, two rows", 8, 4, width);
            var four = await FitAsync("16 medium tiles, four rows", 16, 4, width, picture: "startmenu-fit-four-rows.png");
            var five = await FitAsync("20 medium tiles, five rows", 20, 4, width);
            var six = await FitAsync("24 medium tiles, six rows", 24, 4, width);
            var large = await FitAsync("a large tile and 12 medium ones, four rows", 13, 4, width, sizes: FirstIs(TileSize.Large));
            // At 130% three medium tiles fit across: two of them leave one place, 130 wide.
            await FitAsync("2 medium tiles at 130%", 2, 2, width - 130, scale: 130);
            var bigger = await FitAsync("8 medium tiles at 130%", 8, 3, width, scale: 130);
            var places = await FitAsync("nothing pinned, with the places", 0, 0, width, places: true, picture: "startmenu-fit-places.png");
            var twoPlaces = await FitAsync("2 medium tiles, with the places", 2, 2, width - 200, places: true);
            // A folder's tile takes one place, and its apps go on a tray over the menu when it is open.
            await FitAsync("a folder of 3 apps, alone", 3, 1, width - 300, folder: 3);
            await FitAsync("a folder of 6 apps, alone", 6, 1, width - 300, folder: 6);

            // Put where they are wanted: tiles in one column make a menu one tile wide, small ones too, and a column a
            // file left empty closes up.
            await FitAsync("3 medium tiles in a column", 3, 1, width - 300, picture: "startmenu-fit-column.png",
                spots: [(0, 0), (0, 1), (0, 2)]);
            await FitAsync("3 small tiles in a column", 3, 1, width - 300,
                sizes: new(StringComparer.OrdinalIgnoreCase) { [paths[0]] = TileSize.Small, [paths[1]] = TileSize.Small, [paths[2]] = TileSize.Small },
                spots: [(0, 0), (0, 0.5), (0, 1)]);
            await FitAsync("2 medium tiles with an empty column between them", 2, 2, width - 200, spots: [(0, 0), (2, 0)]);
            await FitAsync("a large tile with a medium one under it", 2, 2, width - 200,
                sizes: FirstIs(TileSize.Large), spots: [(0, 0), (0, 2)]);

            if (Math.Abs(none.Height - shortest) > 0.5 || Math.Abs(two.Height - shortest) > 0.5 || Math.Abs(eight.Height - shortest) > 0.5)
            {
                errors.Add($"Menu fit: with nothing, one row or two rows pinned the menu should be {shortest:0} tall, "
                    + $"not {none.Height:0.#}, {two.Height:0.#} and {eight.Height:0.#}");
            }
            if (four.Height <= shortest + 0.5) errors.Add($"Menu fit: four rows of tiles should make the menu taller than {shortest:0}");
            if (Math.Abs(five.Height - four.Height - TileGrid.CellHeight) > 1)
            {
                errors.Add($"Menu fit: a fifth row should add {TileGrid.CellHeight:0}, not {five.Height - four.Height:0.#}");
            }
            if (five.Height >= full - 0.5) errors.Add($"Menu fit: five rows of medium tiles should fit under {full}");
            if (Math.Abs(six.Height - full) > 0.5) errors.Add($"Menu fit: six rows should make the menu {full} tall, not {six.Height:0.#}");
            if (Math.Abs(large.Height - four.Height) > 0.5)
            {
                errors.Add($"Menu fit: a large tile should take four tiles' room ({four.Height:0.#}), not {large.Height:0.#}");
            }
            if (bigger.Height <= eight.Height + 0.5) errors.Add("Menu fit: tiles drawn bigger should make the menu taller");
            if (places.Height <= shortest + 0.5) errors.Add($"Menu fit: the places should keep the menu taller than {shortest:0}");
            if (Math.Abs(twoPlaces.Height - places.Height) > 0.5)
            {
                errors.Add($"Menu fit: two tiles with the places should be as tall as the places need ({places.Height:0.#}), "
                    + $"not {twoPlaces.Height:0.#}");
            }

            // In an open menu, sized as fitted as the menu's window is: the only tile, made wide, is still drawn medium in
            // a menu one tile wide, so nothing it shows changes, but it must ask the menu to fit again; a tile made wide
            // beside another takes a third place across but no more rows; then pinning more tiles starts more rows.
            (settings.PinScale, settings.ShowPlaces) = (100, false);
            Pin(1);
            var open = new StartMenuView(host, () => { }) { Width = width, Height = full };
            var onStage = new Stage(open, width + 40, full + 40);
            try
            {
                await Task.Delay(300);
                Size Refit()
                {
                    // The menu's window gives it no size of its own, so fitting can try it bigger than it is now.
                    (open.Width, open.Height) = (double.NaN, double.NaN);
                    var size = open.FittedSize(width, full);
                    (open.Width, open.Height) = (size.Width, size.Height);
                    open.UpdateLayout();
                    return size;
                }

                int asked = 0;
                open.FitChanged += () => asked++;
                async Task<Size> AfterAsync(string what, Action change, double wide, double? tall = null)
                {
                    Refit();
                    asked = 0;
                    change();
                    await Task.Delay(300);
                    // Counted before fitting again, which lays the tiles out wider and can ask by itself.
                    int heard = asked;
                    var size = Refit();
                    steps.Add($"{what}: asked to fit {heard} time(s); then {size.Width:0.#} wide, {size.Height:0.#} tall");
                    if (heard == 0) errors.Add($"Menu fit: {what} did not ask the menu to fit again");
                    if (Math.Abs(size.Width - wide) > 0.5 || (tall is { } t && Math.Abs(size.Height - t) > 0.5))
                    {
                        errors.Add($"Menu fit: after {what} the menu should be {wide} wide"
                            + (tall is { } h ? $" and {h:0.#} tall" : "") + $", not {size.Width:0.#} by {size.Height:0.#}");
                    }
                    return size;
                }

                await AfterAsync("the only tile made wide in an open menu", () => host.Pins.Resize(host.Pins.Start[0], TileSize.Wide),
                    width - 200);
                Pin(2);
                // The one on the right: made wide where it is, it pushes nothing down.
                await AfterAsync("a tile made wide beside another in an open menu",
                    () => host.Pins.Resize(host.Pins.Start[1], TileSize.Wide), width - 100);
                // An app put in a closed folder: the folder's tile keeps its size, and its apps open on a tray over the
                // menu, so the menu is asked to fit and stays one tile wide.
                Pin(2, folder: 2);
                await AfterAsync("an app put in a closed folder in an open menu",
                    () => host.Pins.PinToStart(paths[2], host.Pins.Start.OfType<PinFolder>().First(), -1), width - 300);
                await AfterAsync("17 tiles pinned in the open menu", () => Pin(17), width, five.Height);
            }
            finally
            {
                onStage.Close();
                open.Detach();
            }
        }
        finally
        {
            (settings.Width, settings.Height, settings.PinScale, settings.ShowPlaces, settings.Places,
                settings.PlacesRowHeight, settings.Order, settings.PlacesSide, settings.AppsWidth, settings.PlacesWidth,
                settings.SearchBox, settings.PinsPerMonitor) = before;
        }
        return new { steps };
    }
}
