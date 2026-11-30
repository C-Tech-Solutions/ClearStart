using System.IO;

namespace ClearStart;

// The start menu as tall as its pinned tiles need: shorter with fewer of them, up to the height the settings give.
// Done in memory on menus of its own. The caller puts the pins back as they were; the other settings are put back here.
internal static partial class SelfTest
{
    /// <summary>
    /// Fits menus with more and more medium tiles, with a large tile, with the tiles drawn bigger and with the places
    /// shown. Each must leave no room under both its tiles and its places, show all of them unless it is as tall as the
    /// settings allow, and be no shorter than <see cref="StartMenuView.ShortestHeight"/>. A tile pinned while the menu
    /// is open must ask it to fit again.
    /// </summary>
    private static async Task<object> CheckMenuFitsPinsAsync(ShellHost host, string directory, List<string> errors)
    {
        var steps = new List<string>();
        var settings = Settings.Current.StartMenu;
        var paths = host.Apps.Apps.Select(app => AppCatalog.PinPath(app)).OfType<string>()
            .Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToList();
        if (paths.Count < 24) return new { steps, skipped = $"only {paths.Count} app(s) to pin" };

        const int width = 940, full = 640;
        double shortest = StartMenuView.ShortestHeight;
        var before = (settings.Width, settings.Height, settings.PinScale, settings.ShowPlaces, settings.Places,
            settings.PlacesRowHeight, settings.Order, settings.PlacesSide, settings.AppsWidth, settings.PlacesWidth,
            settings.SearchBox, settings.PinsPerMonitor);
        try
        {
            (settings.Width, settings.Height, settings.Order, settings.PlacesSide) = (width, full, null, PlacesSide.Right);
            (settings.AppsWidth, settings.PlacesWidth, settings.SearchBox) = (270, 180, SearchBoxPlace.Top);
            (settings.Places, settings.PlacesRowHeight, settings.PinsPerMonitor) = (StartMenuSettings.DefaultPlaces(), 36, false);

            void Pin(int count, Dictionary<string, TileSize>? sizes = null)
            {
                settings.Pinned = paths.Take(count).ToList();
                settings.PinFolders = null;
                settings.TileSizes = sizes;
                host.Pins.ReloadStart();
            }

            async Task<(double Height, double Pins)> FitAsync(string what, int count, int scale = 100, bool places = false,
                Dictionary<string, TileSize>? sizes = null, string? picture = null)
            {
                (settings.PinScale, settings.ShowPlaces) = (scale, places);
                Pin(count, sizes);
                var view = new StartMenuView(host, () => { }) { Width = width, Height = full };
                var stage = new Stage(view, width + 40, full + 40);
                try
                {
                    await Task.Delay(300);
                    double height = view.FittedHeight(width, full);
                    view.Height = height;
                    view.UpdateLayout();
                    var (pins, placesLeft) = view.RoomLeft();
                    steps.Add($"{what}: {height:0.#} tall; {pins:0.#} left under the tiles"
                        + (places ? $", {placesLeft:0.#} under the places" : ""));

                    bool tallest = height >= full - 0.01, shortestOne = height <= shortest + 0.01;
                    if (height > full + 0.01 || height < shortest - 0.01)
                    {
                        errors.Add($"Menu fit ({what}): {height:0.#} tall, outside {shortest:0} to {full}");
                    }
                    if (!tallest && pins < -0.5) errors.Add($"Menu fit ({what}): the tiles are cut off by {-pins:0.#}");
                    if (!tallest && placesLeft < -0.5) errors.Add($"Menu fit ({what}): the places scroll by {-placesLeft:0.#}");
                    if (!tallest && !shortestOne && Math.Min(pins, placesLeft) > 1)
                    {
                        errors.Add($"Menu fit ({what}): {Math.Min(pins, placesLeft):0.#} left under both the tiles and the places");
                    }
                    // Fitting tries the menu at its full height in the corner; it must end up back in the middle of its stage.
                    var at = System.Windows.Media.VisualTreeHelper.GetOffset(view);
                    if (Math.Abs(at.X - 20) > 0.5 || Math.Abs(at.Y - (full + 40 - height) / 2) > 0.5)
                    {
                        errors.Add($"Menu fit ({what}): laid out at {at.X:0.#},{at.Y:0.#}, not in the middle of its stage");
                    }
                    if (picture != null) stage.Save(Path.Combine(directory, picture));
                    return (height, pins);
                }
                finally
                {
                    stage.Close();
                    view.Detach();
                }
            }

            var none = await FitAsync("nothing pinned", 0);
            var eight = await FitAsync("8 medium tiles, two rows", 8);
            var four = await FitAsync("16 medium tiles, four rows", 16, picture: "startmenu-fit-four-rows.png");
            var five = await FitAsync("20 medium tiles, five rows", 20);
            var six = await FitAsync("24 medium tiles, six rows", 24);
            var large = await FitAsync("a large tile and 12 medium ones, four rows", 13,
                sizes: new Dictionary<string, TileSize>(StringComparer.OrdinalIgnoreCase) { [paths[0]] = L });
            var bigger = await FitAsync("8 medium tiles at 130%", 8, scale: 130);
            var places = await FitAsync("nothing pinned, with the places", 0, places: true, picture: "startmenu-fit-places.png");

            if (Math.Abs(none.Height - shortest) > 0.5 || Math.Abs(eight.Height - shortest) > 0.5)
            {
                errors.Add($"Menu fit: with nothing or two rows pinned the menu should be {shortest:0} tall, "
                    + $"not {none.Height:0.#} and {eight.Height:0.#}");
            }
            if (four.Height <= shortest + 0.5) errors.Add($"Menu fit: four rows of tiles should make the menu taller than {shortest:0}");
            if (Math.Abs(five.Height - four.Height - TileGrid.CellHeight) > 1)
            {
                errors.Add($"Menu fit: a fifth row should add {TileGrid.CellHeight:0}, not {five.Height - four.Height:0.#}");
            }
            if (five.Height >= full - 0.5) errors.Add($"Menu fit: five rows of medium tiles should fit under {full}");
            if (Math.Abs(six.Height - full) > 0.5 || six.Pins >= 0)
            {
                errors.Add($"Menu fit: six rows should make the menu {full} tall with the tiles scrolling, "
                    + $"not {six.Height:0.#} with {six.Pins:0.#} left");
            }
            if (Math.Abs(large.Height - four.Height) > 0.5)
            {
                errors.Add($"Menu fit: a large tile should take four tiles' room ({four.Height:0.#}), not {large.Height:0.#}");
            }
            if (bigger.Height <= eight.Height + 0.5) errors.Add("Menu fit: tiles drawn bigger should make the menu taller");
            if (places.Height <= shortest + 0.5) errors.Add($"Menu fit: the places should keep the menu taller than {shortest:0}");

            // A tile pinned in an open menu, starting a fifth row, asks the menu to fit again.
            (settings.PinScale, settings.ShowPlaces) = (100, false);
            Pin(16);
            var open = new StartMenuView(host, () => { }) { Width = width, Height = full };
            var onStage = new Stage(open, width + 40, full + 40);
            try
            {
                await Task.Delay(300);
                int asked = 0;
                open.FitChanged += () => asked++;
                Pin(17);
                await Task.Delay(300);
                steps.Add($"a 17th tile pinned in an open menu: asked to fit {asked} time(s)");
                if (asked == 0) errors.Add("Menu fit: a tile pinned in an open menu, starting a fifth row, did not ask it to fit again");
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
