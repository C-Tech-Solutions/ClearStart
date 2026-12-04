using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ClearStart;

// The start menu's layout: its three parts in every order, the search box above or below them, and the list of
// apps made wider or narrower. Done in memory; the settings are put back as they were, and nothing is saved.
internal static partial class SelfTest
{
    /// <summary>
    /// The layout as the settings file holds it and as an older file gives it, a part moved the way the settings
    /// page moves it, where everything ends up in a menu drawn each way, and the settings page's own rows.
    /// </summary>
    private static async Task<object> CheckMenuLayoutAsync(ShellHost host, string directory, List<string> errors)
    {
        const MenuPart A = MenuPart.Apps, P = MenuPart.Pinned, L = MenuPart.Places;
        const SearchBoxPlace Top = SearchBoxPlace.Top, Bottom = SearchBoxPlace.Bottom;
        var steps = new List<string>();
        void Fail(string what) => errors.Add("Menu layout: " + what);
        string Named(IEnumerable<MenuPart> parts) => string.Join(" ", parts);
        string Told(StartMenuSettings menu) =>
            $"{Named(menu.Parts)}, {(menu.Order == null ? "not chosen" : "chosen")}, search {menu.SearchBox}, apps {menu.AppsWidth}";
        void Expect(string what, StartMenuSettings menu, string wanted)
        {
            string now = Told(menu);
            steps.Add($"{what}: {now}");
            if (now != wanted) Fail($"{what}: {now}, not {wanted}");
        }

        // The settings file: an order of its own, a file from before there was one, and orders that are not orders.
        void ExpectRead(string what, string startMenu, string wanted) =>
            Expect(what, Settings.Parse("{\"startMenu\":" + startMenu + "}").StartMenu, wanted);
        ExpectRead("nothing about the layout", "{}", "Apps Pinned Places, not chosen, search Top, apps 270");
        ExpectRead("an older file with the places on the left", """{"placesSide":"left"}""",
            "Places Apps Pinned, not chosen, search Top, apps 270");
        ExpectRead("an order of its own", """{"order":["places","pinned","apps"],"searchBox":"bottom","appsWidth":340}""",
            "Places Pinned Apps, chosen, search Bottom, apps 340");
        ExpectRead("an order and the older side, where the order counts",
            """{"placesSide":"left","order":["pinned","apps","places"]}""", "Pinned Apps Places, chosen, search Top, apps 270");
        ExpectRead("an order with a part missing", """{"order":["apps","pinned"]}""",
            "Apps Pinned Places, not chosen, search Top, apps 270");
        ExpectRead("an order with a part twice", """{"placesSide":"left","order":["apps","apps","places"]}""",
            "Places Apps Pinned, not chosen, search Top, apps 270");
        ExpectRead("an order with a part too many", """{"order":["apps","pinned","places","apps"]}""",
            "Apps Pinned Places, not chosen, search Top, apps 270");
        ExpectRead("an empty order, and a list of apps too narrow", """{"order":[],"appsWidth":9}""",
            "Apps Pinned Places, not chosen, search Top, apps 200");
        ExpectRead("no order, and a list of apps too wide", """{"order":null,"appsWidth":9000}""",
            "Apps Pinned Places, not chosen, search Top, apps 420");

        // Written and read back. An order nobody chose is left out of the file, so the older side still counts.
        var written = new Settings();
        written.StartMenu.PlacesSide = PlacesSide.Left;
        if (Settings.Write(written).Contains("\"order\"", StringComparison.Ordinal))
        {
            Fail("an order nobody chose was written to the settings file");
        }
        written.StartMenu.MovePart(A, 2);
        written.StartMenu.SearchBox = Bottom;
        written.StartMenu.AppsWidth = 330;
        Expect("written and read back", Settings.Parse(Settings.Write(written)).StartMenu,
            "Places Pinned Apps, chosen, search Bottom, apps 330");

        // A part moved: it swaps with the part that was there.
        void ExpectMove(string what, PlacesSide side, MenuPart part, int place, string wanted)
        {
            var menu = new StartMenuSettings { PlacesSide = side };
            menu.MovePart(part, place);
            Expect(what, menu, wanted + ", search Top, apps 270");
        }
        ExpectMove("all apps to the right", PlacesSide.Right, A, 2, "Places Pinned Apps, chosen");
        ExpectMove("the places to the middle", PlacesSide.Right, L, 1, "Apps Places Pinned, chosen");
        ExpectMove("the places to the right, from the left", PlacesSide.Left, L, 2, "Pinned Apps Places, chosen");
        ExpectMove("a part to where it is", PlacesSide.Left, A, 1, "Places Apps Pinned, not chosen");
        ExpectMove("a part to a place there is not", PlacesSide.Right, P, 3, "Apps Pinned Places, not chosen");

        var settings = Settings.Current.StartMenu;
        var before = (settings.Order, settings.PlacesSide, settings.SearchBox, settings.AppsWidth, settings.PlacesWidth,
            settings.Width, settings.Height, settings.ShowPlaces);
        try
        {
            settings.ShowPlaces = true;
            settings.Height = 640;

            // The menu drawn with the parts in an order: each part where it should be, as wide as it should be, the
            // gaps between them, and the search box above or below. The widths are what the settings ask for, or
            // what is left of that once the pinned tiles have their room.
            async Task DrawnAsync(MenuPart[] parts, bool chosen, SearchBoxPlace search, int width, int apps, int places,
                double appsWide, double placesWide, int? shown = null)
            {
                // As wide as the settings say, or as wide as a narrower screen would leave it.
                int drawn = shown ?? width;
                string name = $"startmenu-layout-{string.Join("-", parts).ToLowerInvariant()}-{drawn}.png";
                // Not chosen: the order comes from the older side alone. Chosen: the older side says the opposite.
                bool placesFirst = parts[0] == L;
                settings.Order = chosen ? parts.ToList() : null;
                settings.PlacesSide = placesFirst == chosen ? PlacesSide.Right : PlacesSide.Left;
                settings.SearchBox = search;
                settings.Width = width;
                settings.AppsWidth = apps;
                settings.PlacesWidth = places;

                var view = new StartMenuView(host, () => { }) { Width = drawn, Height = settings.Height };
                var stage = new Stage(view, drawn + 40, settings.Height + 40);
                try
                {
                    await Task.Delay(1500);
                    stage.Save(Path.Combine(directory, name));

                    var at = parts.Select(view.PartPlace).ToArray();
                    var box = view.SearchPlace();
                    steps.Add($"{name}: " + string.Join("; ", parts.Select((part, i) => $"{part} {at[i].Left:0.#} to {at[i].Right:0.#}"))
                        + $"; parts {at[0].Top:0.#} to {at[0].Bottom:0.#}, search {box.Top:0.#} to {box.Bottom:0.#}");

                    static bool Near(double one, double other) => Math.Abs(one - other) < 0.6;
                    void Wrong(string what) => Fail($"{name}: {what}");
                    if (Named(settings.Parts) != Named(parts)) Wrong($"the settings give {Named(settings.Parts)}");
                    if (!Near(at[0].Left, box.Left)) Wrong("the first part does not start where the search box does");
                    if (!Near(at[2].Right, box.Right)) Wrong("the last part does not end where the search box does");
                    for (int i = 0; i < 2; i++)
                    {
                        double gap = (parts[i], parts[i + 1]) switch
                        {
                            (A, P) or (P, A) => 14,
                            (P, L) or (L, P) => 10,
                            _ => 12,
                        };
                        if (!Near(at[i + 1].Left - at[i].Right, gap))
                        {
                            Wrong($"{parts[i]} and {parts[i + 1]} are {at[i + 1].Left - at[i].Right:0.#} apart, not {gap}");
                        }
                    }
                    int list = Array.IndexOf(parts, A), side = Array.IndexOf(parts, L), pins = Array.IndexOf(parts, P);
                    if (!Near(at[list].Width, appsWide)) Wrong($"the list of apps is {at[list].Width:0.#} wide, not {appsWide}");
                    // Beside the list of apps, the places give up 12 of their width as the gap.
                    double placesShown = placesWide - (Math.Abs(list - side) == 1 ? 12 : 0);
                    if (!Near(at[side].Width, placesShown)) Wrong($"the places are {at[side].Width:0.#} wide, not {placesShown}");
                    if (at[pins].Width < 100) Wrong($"the pinned tiles have {at[pins].Width:0.#} across, too little for one tile");
                    if (at.Any(part => !Near(part.Top, at[0].Top) || !Near(part.Bottom, at[0].Bottom) || part.Height < 400))
                    {
                        Wrong("the parts are not one row of the same height");
                    }
                    if (!Near(box.Height, 38)) Wrong($"the search box is {box.Height:0.#} tall, not 38");
                    if (search == Top ? !Near(box.Bottom + 16, at[0].Top) : !Near(at[0].Bottom + 16, box.Top))
                    {
                        Wrong($"the search box is not 16 {(search == Top ? "above" : "below")} the parts");
                    }
                }
                finally
                {
                    stage.Close();
                    view.Detach();
                }
            }

            // The two layouts there were before any order could be chosen, from the older side alone.
            await DrawnAsync(new[] { A, P, L }, false, Top, 940, 270, 180, 270, 180);
            await DrawnAsync(new[] { L, A, P }, false, Top, 940, 270, 180, 270, 180);
            // The four that are new, with the search box below in two of them and the list of apps at other widths.
            await DrawnAsync(new[] { L, P, A }, true, Bottom, 940, 270, 180, 270, 180);
            await DrawnAsync(new[] { A, L, P }, true, Top, 940, 340, 180, 340, 180);
            await DrawnAsync(new[] { P, A, L }, true, Bottom, 940, 200, 240, 200, 240);
            await DrawnAsync(new[] { P, L, A }, true, Top, 940, 420, 180, 420, 180);
            // The narrowest menu, with more asked of both widths than it has: the pinned tiles keep their room.
            await DrawnAsync(new[] { L, P, A }, true, Top, 640, 420, 340, 294, 140);
            // A menu set wider than its screen has room for, which is drawn as wide as the screen leaves it: the
            // parts are sized for that width, not for the one in the settings.
            await DrawnAsync(new[] { P, A, L }, true, Top, 940, 420, 340, 354, 140, shown: 700);

            // The settings page's own rows: a click moves the part, and the other rows show where the rest went.
            settings.Order = null;
            settings.PlacesSide = PlacesSide.Right;
            settings.SearchBox = Top;
            settings.Width = 940;
            settings.AppsWidth = 270;
            settings.PlacesWidth = 180;
            // At about the size the window opens at, scrolled to the Layout rows for the picture.
            var page = new SettingsView(host, SettingsPage.StartMenu) { Width = 880, Height = 700 };
            var pageStage = new Stage(page, 880, 700);
            try
            {
                await Task.Delay(400);
                string[] rows = { "All apps", "Pinned apps", "Places", "Search box" };
                string Rows() => string.Join(", ", rows.Select(row =>
                    $"{row} {Pills(page, row).FirstOrDefault(pill => pill.IsChecked == true)?.Content ?? "nothing"}"));
                void ExpectRows(string what, string wanted, string parts)
                {
                    string now = Rows();
                    steps.Add($"settings page, {what}: {now}");
                    if (now != wanted) Fail($"the settings page, {what}, shows {now}, not {wanted}");
                    if (Named(settings.Parts) != parts) Fail($"the settings page, {what}, left {Named(settings.Parts)}, not {parts}");
                }
                void Click(string row, string pill)
                {
                    var button = Pills(page, row).FirstOrDefault(found => (string)found.Content == pill);
                    if (button == null) Fail($"the settings page has no {pill} in the row {row}");
                    else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }

                ExpectRows("as it opens", "All apps Left, Pinned apps Middle, Places Right, Search box Top", "Apps Pinned Places");

                // The drawing of the menu above the rows. It shows the settings, and a part dragged in it moves the
                // others along to make room. Nothing changes until it is let go, and nothing at all after a click or a
                // drag called off. Its own methods stand in for the mouse, which a test cannot move.
                // The pictures are scrolled to the Layout group, wherever the rows above it put it.
                var layoutGroup = Inside<TextBlock>(page).FirstOrDefault(text => text.Text == "Layout");
                double layoutAt = layoutGroup == null ? 430 : Math.Max(0, layoutGroup.TranslatePoint(new Point(), page).Y - 24);
                page.ScrollForTest(layoutAt);
                var sketch = Inside<LayoutSketch>(page).FirstOrDefault();
                if (sketch == null)
                {
                    Fail("the settings page has no drawing of the menu");
                    return new { steps };
                }
                void ExpectSketch(string what, string wanted, string setting)
                {
                    string now = $"{Named(sketch.Showing)}, search {sketch.SearchShowing}";
                    steps.Add($"drawing, {what}: {now}; settings {Told(settings)}");
                    if (now != wanted) Fail($"the drawing, {what}, shows {now}, not {wanted}");
                    if (Told(settings) != setting) Fail($"the drawing, {what}, left the settings {Told(settings)}, not {setting}");
                }
                // Once everything has stopped sliding: the parts side by side in the order the settings give, together
                // as wide as the search box, and the search box above or below them.
                async Task ExpectDrawnAsync(string what)
                {
                    await Task.Delay(400);
                    var box = sketch.SearchPlace();
                    var parts = settings.Parts;
                    var at = parts.Select(sketch.PartPlace).ToArray();
                    steps.Add($"drawing, {what}: " + string.Join("; ", parts.Select((part, i) => $"{part} {at[i].Left:0.#} to {at[i].Right:0.#}"))
                        + $"; parts {at[0].Top:0.#} to {at[0].Bottom:0.#}, search {box.Top:0.#} to {box.Bottom:0.#}");
                    static bool Lined(double one, double other) => Math.Abs(one - other) < 0.6;
                    bool inOrder = Lined(at[0].Left, box.Left) && Lined(at[2].Right, box.Right)
                        && at[0].Right < at[1].Left && at[1].Right < at[2].Left
                        && at.All(part => Lined(part.Top, at[0].Top) && Lined(part.Height, at[0].Height));
                    bool searchPlaced = settings.SearchBox == Top ? box.Bottom < at[0].Top : at[0].Bottom < box.Top;
                    if (!inOrder || !searchPlaced) Fail($"the drawing, {what}, does not show the parts where the settings have them");
                }
                static Point Middle(Rect place) => new(place.Left + (place.Width / 2), place.Top + (place.Height / 2));
                // Takes hold of a part or the search box and drags it this far, in a few steps as a hand would.
                bool Dragged(Point from, Point to, Action? held = null)
                {
                    if (!sketch.Press(from)) return false;
                    held?.Invoke();
                    for (int step = 1; step <= 4; step++)
                    {
                        sketch.Drag(new Point(from.X + ((to.X - from.X) * step / 4), from.Y + ((to.Y - from.Y) * step / 4)));
                    }
                    return true;
                }
                const string AsItOpens = "Apps Pinned Places, not chosen, search Top, apps 270";

                await ExpectDrawnAsync("as it opens");
                ExpectSketch("as it opens", "Apps Pinned Places, search Top", AsItOpens);
                // A click that is no drag changes nothing, so the order does not even count as chosen.
                if (!sketch.Press(Middle(sketch.PartPlace(P)))) Fail("the drawing did not take hold of the pinned apps");
                sketch.Release();
                ExpectSketch("after a click", "Apps Pinned Places, search Top", AsItOpens);
                // All apps held at the right end: the others have moved along to the left, and the settings wait.
                var start = Middle(sketch.PartPlace(A));
                if (!Dragged(start, new Point(sketch.SearchPlace().Right - 4, start.Y))) Fail("the drawing did not take hold of all apps");
                ExpectSketch("all apps held at the right", "Pinned Places Apps, search Top", AsItOpens);
                if (sketch.PartPlace(A).Right > sketch.SearchPlace().Right + 0.6) Fail("the drawing let all apps go past the menu's edge");
                await Task.Delay(400);
                pageStage.Save(Path.Combine(directory, "settings-startmenu-drag.png"));
                // Called off, as Escape does: everything goes back, and the settings are as they were.
                sketch.Cancel();
                ExpectSketch("the drag called off", "Apps Pinned Places, search Top", AsItOpens);
                await ExpectDrawnAsync("the drag called off");

                Click("All apps", "Right");
                ExpectRows("all apps moved to the right", "All apps Right, Pinned apps Middle, Places Left, Search box Top",
                    "Places Pinned Apps");
                Click("Pinned apps", "Left");
                Click("Search box", "Bottom");
                ExpectRows("the pinned apps moved to the left and the search box below",
                    "All apps Right, Pinned apps Left, Places Middle, Search box Bottom", "Pinned Places Apps");
                if (settings.SearchBox != Bottom) Fail("the settings page did not put the search box below");
                page.ScrollForTest(layoutAt);
                await Task.Delay(200);
                pageStage.Save(Path.Combine(directory, "settings-startmenu-layout.png"));

                // The drawing follows the rows.
                ExpectSketch("after the rows were clicked", "Pinned Places Apps, search Bottom",
                    "Pinned Places Apps, chosen, search Bottom, apps 270");
                await ExpectDrawnAsync("after the rows were clicked");
                // The pinned apps dragged from the left to the right end and let go: the others move along, where the
                // rows would have swapped the pinned apps with all apps.
                start = Middle(sketch.PartPlace(P));
                if (Dragged(start, new Point(sketch.SearchPlace().Right - 4, start.Y))) sketch.Release();
                else Fail("the drawing did not take hold of the pinned apps");
                ExpectSketch("the pinned apps dragged to the right", "Places Apps Pinned, search Bottom",
                    "Places Apps Pinned, chosen, search Bottom, apps 270");
                ExpectRows("the pinned apps dragged to the right",
                    "All apps Middle, Pinned apps Right, Places Left, Search box Bottom", "Places Apps Pinned");
                await ExpectDrawnAsync("the pinned apps dragged to the right");
                // The search box dragged up past the parts and let go.
                start = Middle(sketch.SearchPlace());
                if (Dragged(start, new Point(start.X, sketch.PartPlace(L).Top))) sketch.Release();
                else Fail("the drawing did not take hold of the search box");
                ExpectSketch("the search box dragged up", "Places Apps Pinned, search Top", "Places Apps Pinned, chosen, search Top, apps 270");
                ExpectRows("the search box dragged up", "All apps Middle, Pinned apps Right, Places Left, Search box Top",
                    "Places Apps Pinned");
                await ExpectDrawnAsync("the search box dragged up");
                // A part dragged a little, not far enough to go to another place, changes nothing when it is let go.
                start = Middle(sketch.PartPlace(L));
                if (Dragged(start, new Point(start.X + 12, start.Y + 5))) sketch.Release();
                else Fail("the drawing did not take hold of the places");
                ExpectSketch("the places dragged a little", "Places Apps Pinned, search Top", "Places Apps Pinned, chosen, search Top, apps 270");
                // The page loads every control again while a part is held, as it does when a box for a place loses the
                // keyboard to the drawing: the drag goes on, and letting go applies it.
                start = Middle(sketch.PartPlace(A));
                if (Dragged(start, new Point(sketch.SearchPlace().Left + 4, start.Y), page.LoadValues)) sketch.Release();
                else Fail("the drawing did not take hold of all apps");
                ExpectSketch("all apps dragged to the left, with the page loaded again on the way", "Apps Places Pinned, search Top",
                    "Apps Places Pinned, chosen, search Top, apps 270");
                ExpectRows("all apps dragged to the left, with the page loaded again on the way",
                    "All apps Left, Pinned apps Right, Places Middle, Search box Top", "Apps Places Pinned");
                await ExpectDrawnAsync("all apps dragged to the left");
                // A wider list of apps is drawn wider.
                double narrower = sketch.PartPlace(A).Width;
                settings.AppsWidth = 400;
                page.LoadValues();
                await ExpectDrawnAsync("with the list of apps 400 wide");
                double wider = sketch.PartPlace(A).Width;
                steps.Add($"drawing, all apps 270 then 400 wide: {narrower:0.#} then {wider:0.#} across");
                if (wider < narrower * 1.3) Fail($"the drawing shows a list of apps 400 wide {wider:0.#} across, against {narrower:0.#} for 270");
            }
            finally
            {
                pageStage.Close();
            }
        }
        finally
        {
            (settings.Order, settings.PlacesSide, settings.SearchBox, settings.AppsWidth, settings.PlacesWidth,
                settings.Width, settings.Height, settings.ShowPlaces) = before;
        }
        return new { steps };
    }

    /// <summary>The choices of the settings row with this title, in the order they are shown.</summary>
    private static List<RadioButton> Pills(SettingsView page, string row)
    {
        var line = RowTitled(page, row);
        return line == null ? new List<RadioButton>() : Inside<RadioButton>(line).ToList();
    }

    /// <summary>The settings row with this title: what it is on the left, its control on the right.</summary>
    private static Grid? RowTitled(SettingsView page, string row) =>
        Inside<Grid>(page).FirstOrDefault(grid => grid.Children.Count == 2
            && grid.Children[0] is StackPanel { Children.Count: > 0 } caption
            && caption.Children[0] is TextBlock title && title.Text == row);

    private static IEnumerable<T> Inside<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var deeper in Inside<T>(child)) yield return deeper;
        }
    }
}
