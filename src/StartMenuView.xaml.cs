using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ManagedShell.Common.Helpers;
using ManagedShell.ShellFolders;

namespace ClearStart;

/// <summary>
/// The contents of the start menu: a search box, every installed app, the pinned tiles, and a
/// column of places and power actions. Typing filters the app list, and adds the Windows settings and
/// tools that match (see <see cref="WindowsFeatures"/>); Enter opens the best match. The pinned tiles can be dragged
/// into another order or onto one another to make a folder, and an app dragged from the list onto them is pinned.
/// </summary>
public partial class StartMenuView : UserControl
{
    private readonly ShellHost _host;
    private readonly Action _close;
    private readonly ListCollectionView _apps;
    private string _query = "";
    private object? _pressedApp;
    private bool _refreshing;
    private bool _resultsPending;

    /// <summary>Marks a drag as one of ours; what is dragged is kept in <see cref="_dragging"/>.</summary>
    private const string DragFormat = "ClearStart.StartTile";

    /// <summary>The folder shown in place of the pins, or null.</summary>
    private PinFolder? _openFolder;
    private Point _pressedAt;
    private IStartTile? _pressedTile;
    /// <summary>Where on its tile the tile being dragged was taken hold of; null for an app from the list.</summary>
    private Point? _grab;
    /// <summary>While dragging: a tile, or the pin path of an app from the list that is not pinned yet.</summary>
    private object? _dragging;

    /// <summary>The monitor the menu is open on, as Windows names it; null before it first opens.</summary>
    private string? _device;

    /// <summary>What the hint among the pins says when nothing is pinned at all.</summary>
    private readonly string _nothingPinned;

    internal StartMenuView(ShellHost host, Action close)
    {
        _host = host;
        _close = close;
        InitializeComponent();
        SetUpMotion();

        var settings = Settings.Current.StartMenu;
        Chrome.Background = Ui.Backdrop(settings.Appearance,
            Settings.ParseColor(settings.Tint, Color.FromArgb(0xCC, 0x1C, 0x1C, 0x1C)));

        _apps = new ListCollectionView(host.Apps.Apps)
        {
            CustomSort = new AppOrder(this),
            Filter = item => item is ShellItem app && Rank(app.DisplayName, _query) >= 0,
        };
        AppList.ItemTemplateSelector = new TwoTemplates(
            (DataTemplate)Resources["AppTemplate"], (DataTemplate)Resources["FeatureTemplate"], item => item is WindowsFeature);
        AppList.ItemsSource = _apps;
        ((INotifyCollectionChanged)_apps).CollectionChanged += Apps_Changed;
        PinList.ItemTemplateSelector = new TwoTemplates(
            (DataTemplate)Resources["TileTemplate"], (DataTemplate)Resources["FolderTileTemplate"], item => item is PinFolder);
        PinList.ItemsSource = host.Pins.Start;
        UserName.Text = host.UserName;
        ArrangeParts(settings);
        // On a screen narrower than the menu is set to be, the menu is narrower too: its parts are sized again for
        // the width it gets. Once the menu has been fitted to its pins, FittedSize sizes them for the room it had.
        SizeChanged += (_, e) => { if (e.WidthChanged && double.IsNaN(_fittedIn)) SizeParts(settings, e.NewSize.Width); };
        ArrangePlaces(settings);
        ScalePins(settings.PinScale);
        // The pins take more or less room, across or down: the menu fits them again (see FittedSize).
        PinList.AddHandler(TileGrid.ExtentChangedEvent, new RoutedEventHandler((_, _) => FitChanged?.Invoke()));

        CollectionChangedEventManager.AddHandler(host.Pins.Start, Pins_Changed);
        // A pin moved into a folder that was not shown here brings the folder with it, once the move is done.
        host.Pins.StartChanged += StartPinsChanged;
        _nothingPinned = PinHint.Text;
        ApplyShown();
    }

    /// <summary>The menu opens on a monitor: it shows the pinned tiles chosen for that one.</summary>
    internal void ShowOn(string? device)
    {
        _device = device;
        ApplyShown();
    }

    /// <summary>
    /// Shows the tiles chosen for the monitor the menu is on and hides the others (see
    /// <see cref="ShellHost.StartPinsShownOn"/>). The apps in a folder show with it.
    /// </summary>
    private void ApplyShown()
    {
        var shown = _host.StartPinsShownOn(_device);
        foreach (var tile in _host.Pins.Start)
        {
            tile.ShownInMenu = PinStore.Shows(tile, shown);
            if (tile is PinFolder folder)
            {
                foreach (var pin in folder.Items) pin.ShownInMenu = true;
            }
        }
        UpdatePinHint();
    }

    /// <summary>
    /// The pins changed: the tiles chosen here show again, and the menu fits again, as an app put in a folder can need
    /// more room across for the folder without its tile changing size.
    /// </summary>
    private void StartPinsChanged()
    {
        ApplyShown();
        FitChanged?.Invoke();
    }

    /// <summary>The shortest the menu gets, however few its pins: the list of apps keeps room for a search's results.</summary>
    internal const double ShortestHeight = 420;

    /// <summary>What the menu needs to fit may have changed: its pins, a folder closing, or its places.</summary>
    internal event Action? FitChanged;

    /// <summary>While a folder is open the menu keeps its height; closing the folder fits the menu to its pins again.</summary>
    internal bool HoldsHeight => _openFolder != null;

    /// <summary>The width the menu was last fitted in (see <see cref="FittedSize"/>); NaN until it is first fitted.</summary>
    private double _fittedIn = double.NaN;

    /// <summary>
    /// How big the menu needs to be, at most <paramref name="width"/> by <paramref name="height"/>.
    /// <para>Across, it loses the columns of tile places that no shown tile reaches, so two medium tiles make the pins
    /// two tiles wide and one tile one. A folder counts as wide as its apps go when it is open. With none shown it keeps
    /// the whole width, for the hint and for apps to be dropped on. The list of apps and the places keep the widths they
    /// have in the whole width.</para>
    /// <para>Down, it is tall enough for its pinned tiles with no room left under them, and for its places without
    /// scrolling, but never shorter than <see cref="ShortestHeight"/>.</para>
    /// More tiles, bigger ones or a bigger tile scale need more room. Lays the menu out in the room it is given to see,
    /// then has its parent lay it out again where and as big as it really is.
    /// </summary>
    internal Size FittedSize(double width, double height)
    {
        _fittedIn = width;
        SizeParts(Settings.Current.StartMenu, width);
        LayOut(width);
        // How many go across at most, which a tile moved or made bigger stays within.
        if (PinGrid is { } whole) _host.Pins.Columns = whole.Columns;
        double across = width;
        if (PinGrid is { UsedColumns: > 0 } grid && grid.Columns > grid.UsedColumns)
        {
            // A folder opens in the pins' place, which keeps its size: it keeps the columns the folder's apps fill.
            int keep = Math.Max(grid.UsedColumns, FolderColumns(grid.Columns));
            // Whole places only, rounded down, so the tiles still go across as they did and the room to spare stays.
            across -= Math.Floor((grid.Columns - keep) * TileGrid.CellWidth * _pinScale);
            if (keep < grid.Columns) LayOut(across);
        }
        var (pins, places) = RoomLeft();
        // Otherwise the menu could stay at the corner and size it was tried at, when nothing else changes.
        (VisualTreeHelper.GetParent(this) as UIElement)?.InvalidateMeasure();
        return new Size(across, Math.Max(height - Math.Max(0, Math.Min(pins, places)), Math.Min(ShortestHeight, height)));

        void LayOut(double wide)
        {
            var size = new Size(wide, height);
            Measure(size);
            Arrange(new Rect(size));
        }
    }

    /// <summary>How many medium tiles' places across the apps in the widest folder shown fill, with <paramref name="columns"/> across.</summary>
    private int FolderColumns(int columns) => _host.Pins.Start.OfType<PinFolder>().Where(folder => folder.ShownInMenu)
        .SelectMany(folder => TileGrid.Place(folder.Items.Select(pin => pin.Size).ToList(), columns))
        .Select(place => (int)Math.Ceiling(place.Right / TileGrid.CellWidth)).DefaultIfEmpty(0).Max();

    /// <summary>The panel the pinned tiles are laid out on; null until the menu has been laid out.</summary>
    private TileGrid? PinGrid => _pinGrid ??= Below<TileGrid>(PinList);

    private TileGrid? _pinGrid;

    /// <summary>The first <typeparamref name="T"/> under <paramref name="root"/>, looking down one branch after another.</summary>
    private static T? Below<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? Below<T>(child)) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// The room the pinned tiles and the places leave under them as laid out now, less than none where they scroll.
    /// Places that are not shown need none.
    /// </summary>
    internal (double Pins, double Places) RoomLeft() => (
        PinScroller.ActualHeight - PinCard.DesiredSize.Height,
        PlaceScroller.Visibility == Visibility.Visible
            ? PlaceScroller.ActualHeight - PlaceList.DesiredSize.Height
            : double.PositiveInfinity);

    /// <summary>True when the menu knows which monitor it is on, so the tiles can be chosen for that monitor.</summary>
    private bool KnowsMonitor => !string.IsNullOrEmpty(_device);

    /// <summary>True when the tiles shown are chosen for each monitor, and the menu knows which monitor it is on.</summary>
    private bool ChoosesHere => Settings.Current.StartMenu.PinsPerMonitor && KnowsMonitor;

    /// <summary>
    /// Whether a tile's menu offers to hide it on this monitor: while the tiles are chosen for each monitor, or, with
    /// more than one taskbar, to start choosing them. With one, that would be unpinning it by another name.
    /// </summary>
    private bool OffersHideHere => ChoosesHere || (KnowsMonitor && _host.BarCount > 1);

    /// <summary>Changes which tiles show on this monitor; the others close up or make room.</summary>
    private void ShowHere(Action change) => Rearrange(() =>
    {
        change();
        ApplyShown();
    });

    /// <summary>
    /// A tile shown or hidden on this monitor by choice. Chosen while every monitor shows them all, it switches on
    /// choosing them for each monitor, this one starting from every tile, as it showed them.
    /// </summary>
    private void ChooseHere(IStartTile tile, bool show) => ShowHere(() =>
    {
        _host.SetStartPinsPerMonitor(true, startFromAllOn: _device);
        _host.ShowStartTileOn(_device, tile, show);
    });

    /// <summary>
    /// The pinned apps on this monitor, from the menu between the pins: whether they are chosen for each monitor, all of
    /// them, and then each tile, ticked when it shows, and the settings page. Ticking or unticking one makes it only the
    /// ticked ones, and switches choosing them for each monitor on if it was off; "All of them" leaves the switch as it is.
    /// </summary>
    private List<MenuEntry> PinnedHereEntries()
    {
        bool each = Settings.Current.StartMenu.PinsPerMonitor;
        bool all = _host.StartPinsShownOn(_device) == null;
        var entries = new List<MenuEntry>
        {
            new("Choose them for each monitor", () => Rearrange(() =>
            {
                _host.SetStartPinsPerMonitor(!each);
                ApplyShown();
            }), Checked: each),
            new(null, null),
            new("All of them", () => ShowHere(() => _host.ShowAllStartTilesOn(_device)), Checked: all),
        };
        var tiles = _host.Pins.Start.ToList();
        if (tiles.Count > 0) entries.Add(new MenuEntry(null, null));
        foreach (var tile in tiles)
        {
            bool here = tile.ShownInMenu;
            entries.Add(new MenuEntry(tile is PinFolder ? tile.Name + " (folder)" : tile.Name,
                () => ChooseHere(tile, !here), Checked: here));
        }
        entries.Add(new MenuEntry(null, null));
        entries.Add(new MenuEntry("More in Settings…", () => { _close(); _host.ShowSettings(SettingsPage.StartMenu); }));
        return entries;
    }

    /// <summary>Where a tile is among those shown, counting from 0; -1 when it is not shown.</summary>
    private static int ShownIndex(IList list, IStartTile tile) =>
        list.Cast<IStartTile>().Where(other => other.ShownInMenu).ToList().IndexOf(tile);

    /// <summary>True for a tile shown first: first in its folder, or at the top left of the pins.</summary>
    private bool ShownFirst(IStartTile tile, PinFolder? folder) => folder != null
        ? ShownIndex(folder.Items, tile) == 0
        : PinList.ItemContainerGenerator.ContainerFromItem(tile) is UIElement cell && PinGrid is { } grid
            && grid.PlaceOf(cell) is { IsEmpty: false } place && TileGrid.ShownSpot(place) == default;

    /// <summary>Back to the unfiltered list, ready for the next time the menu opens.</summary>
    internal void Reset()
    {
        SearchBox.Clear();
        AppList.SelectedIndex = -1;
        ScrollToTop();
        EndMotion();
        _pinsOffset = 0;
        OpenFolder(null);
    }

    internal void FocusSearch()
    {
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }

    /// <summary>Called when the menu window closes, so the shared app list does not keep this view alive.</summary>
    internal void Detach()
    {
        EndMotion();
        CollectionChangedEventManager.RemoveHandler(_host.Pins.Start, Pins_Changed);
        _host.Pins.StartChanged -= StartPinsChanged;
        ((INotifyCollectionChanged)_apps).CollectionChanged -= Apps_Changed;
        AppList.ItemsSource = null;
        PinList.ItemsSource = null;
        _apps.DetachFromSourceCollection();
    }

    // ------------------------------------------------------------------ search

    /// <summary>
    /// How well a name matches what was typed; lower is better, -1 is no match.
    /// 0 exact, 1 starts with it, 2 a later word starts with it, 3 contains it, 4 initials ("vsc" = Visual Studio Code).
    /// </summary>
    internal static int Rank(string? name, string query)
    {
        if (query.Length == 0) return 0;
        if (string.IsNullOrEmpty(name)) return -1;

        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        if (name.Equals(query, ignoreCase)) return 0;
        if (name.StartsWith(query, ignoreCase)) return 1;

        bool contains = false;
        for (int at = name.IndexOf(query, ignoreCase); at >= 0; at = name.IndexOf(query, at + 1, ignoreCase))
        {
            contains = true;
            if (at > 0 && !char.IsLetterOrDigit(name[at - 1])) return 2;
        }
        if (contains) return 3;

        if (query.Length >= 2 && Initials(name).StartsWith(query, ignoreCase)) return 4;
        return -1;
    }

    private static string Initials(string name)
    {
        var initials = new System.Text.StringBuilder();
        bool atWordStart = true;
        foreach (char c in name)
        {
            if (!char.IsLetterOrDigit(c))
            {
                atWordStart = true;
            }
            else if (atWordStart)
            {
                initials.Append(c);
                atWordStart = false;
            }
        }
        return initials.ToString();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Ui.Safe(() =>
    {
        _query = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppHeader.Text = _query.Length == 0 ? "All apps" : "Results";

        _refreshing = true;
        try
        {
            _apps.Refresh();
        }
        finally
        {
            _refreshing = false;
        }
        ShowResults(keepSelection: false);
    }, "Search");

    /// <summary>
    /// Every app; or while searching, the apps and the Windows settings and tools that match, best first. At the same
    /// rank an app comes first, and a setting or tool with the same name as an app in the list is left out.
    /// </summary>
    private void ShowResults(bool keepSelection)
    {
        object? selected = keepSelection ? AppList.SelectedItem : null;
        bool searching = _query.Length > 0;
        if (!searching)
        {
            if (!ReferenceEquals(AppList.ItemsSource, _apps)) AppList.ItemsSource = _apps;
        }
        else
        {
            var apps = _apps.OfType<ShellItem>().ToList();
            var names = new HashSet<string>(apps.Select(app => app.DisplayName ?? ""), StringComparer.OrdinalIgnoreCase);
            // One letter brings up apps only; the list of settings is long, and a second letter narrows it.
            var features = _query.Length < 2
                ? new List<(object Item, int Rank)>()
                : WindowsFeatures.All
                    .Where(feature => !names.Contains(feature.Name))
                    .Select(feature => (Item: (object)feature, Rank: feature.Rank(_query)))
                    .Where(match => match.Rank >= 0)
                    .OrderBy(match => match.Rank)
                    .ThenBy(match => ((WindowsFeature)match.Item).Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            // The apps are in order already; a stable sort by rank alone keeps them so, and ahead of the features.
            AppList.ItemsSource = apps.Select(app => (Item: (object)app, Rank: Rank(app.DisplayName, _query)))
                .Concat(features)
                .OrderBy(match => match.Rank)
                .Select(match => match.Item)
                .ToList();
        }

        int count = AppList.Items.Count;
        NoResults.Visibility = searching && count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selected != null && AppList.Items.Contains(selected))
        {
            AppList.SelectedItem = selected;
            return;
        }
        AppList.SelectedIndex = searching && count > 0 ? 0 : -1;
        ScrollToTop();
    }

    /// <summary>Apps installed or removed while searching: the results are made again, once the list has changed.</summary>
    private void Apps_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshing || _resultsPending || _query.Length == 0) return;
        _resultsPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _resultsPending = false;
            if (_query.Length > 0 && AppList.ItemsSource != null) Ui.Safe(() => ShowResults(keepSelection: true), "Search");
        }));
    }

    private void ScrollToTop()
    {
        if (AppList.Items.Count > 0) AppList.ScrollIntoView(AppList.Items[0]);
    }

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Renaming a folder: Enter keeps the name, Esc puts the old one back. The other keys are the text box's.
        if (FolderName.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                e.Handled = true;
                if (e.Key == Key.Escape) FolderName.Text = _openFolder?.Name ?? "";
                else CommitFolderName();
                FocusSearch();
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                MoveSelection(1);
                break;
            case Key.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case Key.PageDown:
                e.Handled = true;
                MoveSelection(10);
                break;
            case Key.PageUp:
                e.Handled = true;
                MoveSelection(-10);
                break;
            case Key.Enter:
                e.Handled = true;
                Ui.Safe(OpenSelection, "Open");
                break;
            case Key.Escape:
                e.Handled = true;
                if (SearchBox.Text.Length > 0) SearchBox.Clear();
                else if (_openFolder != null) OpenFolder(null, animate: true);
                else _close();
                break;
        }
    }

    private void MoveSelection(int delta)
    {
        int count = AppList.Items.Count;
        if (count == 0) return;

        int index = AppList.SelectedIndex < 0
            ? (delta > 0 ? 0 : count - 1)
            : Math.Clamp(AppList.SelectedIndex + delta, 0, count - 1);
        AppList.SelectedIndex = index;
        if (AppList.SelectedItem != null) AppList.ScrollIntoView(AppList.SelectedItem);
    }

    /// <summary>Enter: the highlighted result, else the best match, else run the text as a command.</summary>
    private void OpenSelection()
    {
        bool elevated = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);

        object? item = AppList.SelectedItem;
        if (item == null && _query.Length > 0 && AppList.Items.Count > 0) item = AppList.Items[0];

        if (item != null)
        {
            Open(item, elevated);
        }
        else if (_query.Length > 0)
        {
            string command = _query;
            _close();
            Launcher.Run(command, elevated: elevated);
        }
    }

    // ------------------------------------------------------------------ apps and pins

    /// <summary>
    /// Opens an app, or a Windows setting or tool from the search results. An app opens on the monitor the menu is on
    /// (see <see cref="ShellHost.OpenOn"/>).
    /// </summary>
    /// <param name="pin">The tile the app was opened from, if it was one.</param>
    private void Open(object item, bool elevated = false, PinnedItem? pin = null)
    {
        switch (item)
        {
            case ShellItem app:
                IntPtr monitor = PresentationSource.FromVisual(this) is HwndSource source
                    ? Native.MonitorFromWindow(source.Handle, 0 /* MONITOR_DEFAULTTONULL */)
                    : IntPtr.Zero;
                // What tells the app's windows apart, worked out as for a pin of it.
                var keys = monitor == IntPtr.Zero ? Array.Empty<string>()
                    : (pin ?? (AppCatalog.PinPath(app) is { } path ? new PinnedItem(path, app) : null))?.AppKeys
                        ?? Array.Empty<string>();
                _host.OpenOn(monitor, app.DisplayName, keys, on => Launcher.Launch(app, elevated, on), closesMenu: true);
                break;
            case WindowsFeature feature:
                // A settings page is not a program, and cannot run as administrator.
                Launcher.Run(feature.Target, elevated: elevated && feature.CanElevate);
                break;
            default:
                return;
        }
        _close();
    }

    private void App_Press(object sender, MouseButtonEventArgs e)
    {
        _pressedApp = (sender as FrameworkElement)?.DataContext;
        _pressedAt = e.GetPosition(this);
        _grab = null;
    }

    /// <summary>An app dragged from the list: dropped on the pins, it is pinned there. One pinned already moves.</summary>
    private void App_Move(object sender, MouseEventArgs e)
    {
        if (_pressedApp == null || e.LeftButton != MouseButtonState.Pressed || !DraggedFar(e.GetPosition(this))) return;
        var pressed = _pressedApp;
        // A drag is not a click, whatever it was dragged.
        _pressedApp = null;
        if (pressed is not ShellItem app || AppCatalog.PinPath(app) is not { Length: > 0 } path) return;
        object dragged = (object?)_host.Pins.FindStart(path) ?? path;
        Ui.Safe(() => Drag((FrameworkElement)sender, dragged), "Drag");
    }

    private void App_Click(object sender, MouseButtonEventArgs e)
    {
        // Only a press and release on the same row counts, so ending a scrollbar drag over a row opens nothing.
        var pressed = _pressedApp;
        _pressedApp = null;
        if ((sender as FrameworkElement)?.DataContext is { } item && ReferenceEquals(item, pressed))
        {
            Ui.Safe(() => Open(item), "Open");
        }
    }

    private void App_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        if (element.DataContext is ShellItem app)
        {
            e.Handled = true;
            Ui.Safe(() => ShowItemMenu(element, app, AppCatalog.PinPath(app)), "App menu");
        }
        else if (element.DataContext is WindowsFeature feature)
        {
            e.Handled = true;
            Ui.Safe(() => ShowFeatureMenu(element, feature), "Feature menu");
        }
    }

    /// <summary>Right-click on a Windows setting or tool: open it, or keep it in the column of places.</summary>
    private void ShowFeatureMenu(UIElement target, WindowsFeature feature)
    {
        var places = Settings.Current.StartMenu.Places;
        var place = places.FirstOrDefault(entry =>
            string.Equals(entry.Target?.Trim(), feature.Target, StringComparison.OrdinalIgnoreCase));

        void Edit(Action change)
        {
            change();
            ShowPlaces();
            _host.Edited(SettingsChange.None);
        }

        var entries = new List<(string? Header, Action? Action)>
        {
            ("Open", () => Open(feature)),
            ("Run as administrator", feature.CanElevate ? () => Open(feature, elevated: true) : null),
            (null, null),
        };
        entries.Add(place == null
            ? ("Add to places", () => Edit(() =>
                places.Add(new PlaceEntry { Name = feature.Name, Target = feature.Target, Glyph = feature.Glyph })))
            : ("Remove from places", () => Edit(() => places.Remove(place))));
        Ui.ShowMenu(target, entries.ToArray());
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        switch ((sender as FrameworkElement)?.DataContext)
        {
            case PinnedItem pin:
                bool elevated = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
                Ui.Safe(() => Open(pin.Item, elevated, pin), "Open");
                break;
            case PinFolder folder:
                Ui.Safe(() => OpenFolder(folder, animate: true), "Open folder");
                break;
        }
    }

    private void Pin_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        switch (element.DataContext)
        {
            case PinnedItem pin:
                e.Handled = true;
                Ui.Safe(() => ShowItemMenu(element, pin.Item, pin.Path, pin), "Pin menu");
                break;
            case PinFolder folder:
                e.Handled = true;
                Ui.Safe(() => ShowFolderMenu(element, folder), "Folder menu");
                break;
        }
    }

    /// <param name="path">What a pin of this item stores: a file path, or the app's id in the apps folder.</param>
    /// <param name="tile">The pinned tile right-clicked, which can also be moved; null for an app in the list.</param>
    private void ShowItemMenu(UIElement target, ShellItem item, string? path, PinnedItem? tile = null) =>
        Ui.ShowMenu(target, PlacementMode.MousePoint, ItemEntries(item, path, tile));

    private List<MenuEntry> ItemEntries(ShellItem item, string? path, PinnedItem? tile)
    {
        bool hasPath = !string.IsNullOrEmpty(path);
        string? file = AppCatalog.FileOf(path);
        var pins = _host.Pins;

        var entries = new List<MenuEntry>
        {
            new("Open", () => Open(item)),
            new("Run as administrator", () => Open(item, elevated: true)),
            new(null, null),
        };

        if (pins.IsPinnedToStart(path)) entries.Add(new("Unpin from Start", () => Rearrange(() => pins.UnpinFromStart(path!))));
        else entries.Add(new("Pin to Start", hasPath
            ? () => ShowHere(() => _host.ShowNewStartPinOn(_device, pins.PinToStart(path!, null, -1)))
            : null));

        if (pins.IsPinnedToTaskbar(path)) entries.Add(new("Unpin from taskbar", () => pins.UnpinFromTaskbar(path!)));
        else entries.Add(new("Pin to taskbar", hasPath ? () => pins.PinToTaskbar(path!) : null));

        if (tile != null) entries.AddRange(TileEntries(tile));

        entries.Add(new(null, null));
        entries.Add(new("Open file location", file != null ? () => { Launcher.ShowInExplorer(file); _close(); } : null));
        // The shortcut's for a pinned shortcut, the program's for a desktop app; a Store app has no file to show.
        entries.Add(new("Properties", file != null ? () => { Launcher.ShowProperties(file); _close(); } : null));
        return entries;
    }

    /// <summary>Moving a pinned tile, for those who would rather not drag: to the front, or into or out of a folder.</summary>
    private List<MenuEntry> TileEntries(PinnedItem pin)
    {
        var pins = _host.Pins;
        var folder = pins.FolderOf(pin);
        IList list = folder == null ? pins.Start : folder.Items;

        var folders = pins.Start.OfType<PinFolder>().Where(other => !ReferenceEquals(other, folder))
            .Select(other => new MenuEntry(other.Name, () => Rearrange(() => pins.MoveStart(pin, other, -1))))
            .ToList();
        if (folders.Count > 0) folders.Add(new(null, null));
        folders.Add(new("New folder", () =>
        {
            if (pins.NewFolder(pin) is { } made) RenameFolder(made);
        }));

        var entries = new List<MenuEntry>
        {
            new(null, null),
            SizeMenu(pin),
            new("Move to front", ShownFirst(pin, folder) ? null : () => Rearrange(() =>
            {
                if (folder != null) pins.MoveStart(pin, folder, 0);
                else pins.MoveToFront(pin);
            })),
            new("Move to folder", null, Children: folders),
        };
        if (folder != null) entries.Add(new("Take out of folder", () => Rearrange(() => pins.MoveOutOfFolder(pin))));
        entries.Add(new("Sort A to Z", list.Count > 1 ? () => Rearrange(() => pins.SortStart(folder)) : null));
        // In a folder, an app goes with the folder.
        if (folder == null && OffersHideHere)
        {
            entries.Add(new("Hide on this monitor", () => ChooseHere(pin, false)));
        }
        return entries;
    }

    private void ShowFolderMenu(UIElement target, PinFolder folder)
    {
        var pins = _host.Pins;
        if (!pins.Start.Contains(folder)) return;
        var entries = new List<MenuEntry>
        {
            new("Open", () => OpenFolder(folder, animate: true)),
            new("Rename", () => RenameFolder(folder)),
            new(null, null),
            SizeMenu(folder),
            new("Move to front", ShownFirst(folder, null) ? null : () => Rearrange(() => pins.MoveToFront(folder))),
            new("Sort its apps A to Z", folder.Items.Count > 1 ? () => pins.SortStart(folder) : null),
            new(null, null),
            new("Ungroup apps", () => Rearrange(() => pins.Ungroup(folder))),
        };
        if (OffersHideHere)
        {
            entries.Add(new("Hide on this monitor", () => ChooseHere(folder, false)));
        }
        Ui.ShowMenu(target, PlacementMode.MousePoint, entries);
    }

    private static readonly TileSize[] TileSizes = { TileSize.Small, TileSize.Medium, TileSize.Wide, TileSize.Large };

    /// <summary>The sizes a tile can be, the one it is now ticked.</summary>
    private MenuEntry SizeMenu(IStartTile tile) => new("Size", null, Children: TileSizes
        .Select(size => new MenuEntry(size.ToString(), () => Resize(tile, size), Checked: size == tile.Size))
        .ToList());

    /// <summary>A tile made another size grows into its new place as the others make room.</summary>
    internal void Resize(IStartTile tile, TileSize size)
    {
        if (tile.Size == size) return;
        Rearrange(() => _host.Pins.Resize(tile, size));
        if (TileOf(tile) is { } own) ScaleBoth(Parts(own).Scale, 0.85, 1, 260, Motion.Pop);
    }

    /// <summary>Right-click between the tiles.</summary>
    private void Pins_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        Ui.ShowMenu(PinsArea, PlacementMode.MousePoint, PinsAreaEntries());
    }

    /// <summary>The menu between the tiles: the pins', or the open folder's.</summary>
    private List<MenuEntry> PinsAreaEntries()
    {
        var folder = _openFolder;
        var pins = _host.Pins;
        IList list = folder == null ? pins.Start : folder.Items;
        if (folder != null)
        {
            return new List<MenuEntry>
            {
                new("Back to the pins", () => OpenFolder(null, animate: true)),
                new("Sort A to Z", list.Count > 1 ? () => Rearrange(() => pins.SortStart(folder)) : null),
            };
        }
        var entries = new List<MenuEntry>
        {
            new("Sort A to Z", list.Count > 1 ? () => Rearrange(() => pins.SortStart(null)) : null),
        };
        if (KnowsMonitor) entries.Add(new("Pinned apps on this monitor", null, Children: PinnedHereEntries()));
        return entries;
    }

    private void Pins_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The open folder was ungrouped, emptied, or read again from the settings.
        if (_openFolder != null && !_host.Pins.Start.Contains(_openFolder)) OpenFolder(null);
        ApplyShown();
    }

    /// <summary>Says how to pin an app when no tile shows: nothing is pinned, or nothing is chosen for this monitor.</summary>
    private void UpdatePinHint()
    {
        bool none = _openFolder == null && !_host.Pins.Start.Any(tile => tile.ShownInMenu);
        PinHint.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (none)
        {
            PinHint.Text = _host.Pins.Start.Count == 0
                ? _nothingPinned
                : "None of the pinned apps is chosen for this monitor. Right-click here to choose some, or drag an app here.";
        }
    }

    // ------------------------------------------------------------------ folders

    /// <summary>
    /// Shows a folder's pins in place of the start menu's own (null: back to those). With <paramref name="animate"/>,
    /// the folder grows out of its tile, and closing, goes back into it.
    /// </summary>
    private void OpenFolder(PinFolder? folder, bool animate = false)
    {
        CommitFolderName();
        if (folder != null && !_host.Pins.Start.Contains(folder)) folder = null;
        if (ReferenceEquals(folder, _openFolder) && PinList.ItemsSource != null) return;
        var from = _openFolder;
        StopFolderMotion();
        BitmapSource? before = null;
        Rect? tile = null;
        if (animate && Motion.On && IsVisible)
        {
            UpdateLayout();
            before = Snapshot(PinStage);
            if (folder != null) tile = TileBounds(folder);
        }

        if (from == null) _pinsOffset = PinScroller.VerticalOffset;
        _openFolder = folder;
        PinList.ItemsSource = folder == null ? _host.Pins.Start : folder.Items;
        PinCard.Background = folder == null ? null : FolderCardBrush;
        PinCard.Padding = new Thickness(folder == null ? 0 : 4);
        PinsHeader.Visibility = folder == null ? Visibility.Visible : Visibility.Hidden;
        FolderHeader.Visibility = folder == null ? Visibility.Collapsed : Visibility.Visible;
        FolderName.Text = folder?.Name ?? "";
        // Back at the pins, they are where they were left.
        PinScroller.ScrollToVerticalOffset(folder == null ? _pinsOffset : 0);
        UpdatePinHint();
        // Back at the pins, which may have changed while the folder was open.
        if (folder == null && from != null) FitChanged?.Invoke();
        if (before == null) return;

        UpdateLayout();
        FrameworkElement? closedInto = null;
        if (folder == null && from != null)
        {
            tile = TileBounds(from);
            closedInto = TileOf(from);
        }
        Motion.To(folder == null ? PinsHeader : FolderHeader, OpacityProperty, 1, 200, Motion.Out, from: 0);
        PlayFolderMotion(before, opening: folder != null, tile, closedInto);
    }

    /// <summary>Opens the folder and puts the cursor in its name, all of it chosen, ready to be typed over.</summary>
    private void RenameFolder(PinFolder folder)
    {
        OpenFolder(folder, animate: true);
        if (_openFolder != folder) return;
        FolderName.Focus();
        Keyboard.Focus(FolderName);
        FolderName.SelectAll();
    }

    private void CommitFolderName()
    {
        if (_openFolder == null) return;
        if (FolderName.Text != _openFolder.Name) _host.Pins.RenameFolder(_openFolder, FolderName.Text);
        // A blank name comes back as the usual one.
        FolderName.Text = _openFolder.Name;
    }

    private void FolderName_LostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Ui.Safe(CommitFolderName, "Rename folder");

    private void FolderBack_Click(object sender, RoutedEventArgs e) =>
        Ui.Safe(() => OpenFolder(null, animate: true), "Close folder");

    // ------------------------------------------------------------------ dragging

    private void Tile_Press(object sender, MouseButtonEventArgs e)
    {
        _pressedTile = (sender as FrameworkElement)?.DataContext as IStartTile;
        _pressedAt = e.GetPosition(this);
        // So it lands as it is held, not with its corner under the pointer.
        _grab = PinList.ContainerFromElement((DependencyObject)sender) is UIElement cell ? e.GetPosition(cell) : null;
    }

    private void Tile_Move(object sender, MouseEventArgs e)
    {
        if (_pressedTile == null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressedTile = null;
            return;
        }
        if (!DraggedFar(e.GetPosition(this))) return;
        var tile = _pressedTile;
        _pressedTile = null;
        Ui.Safe(() => Drag((FrameworkElement)sender, tile), "Drag");
    }

    private bool DraggedFar(Point now) =>
        Math.Abs(now.X - _pressedAt.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(now.Y - _pressedAt.Y) >= SystemParameters.MinimumVerticalDragDistance;

    /// <summary>
    /// Drags a tile, or an app's pin path, until it is dropped. Its icon floats under the pointer meanwhile, and the
    /// one dragged stays faint in its place; let go anywhere else, the icon goes back there.
    /// </summary>
    private void Drag(FrameworkElement source, object dragged)
    {
        _dragging = dragged;
        _pressedApp = null;
        _pressedTile = null;
        _dropped = false;
        try
        {
            // The button or list keeps the mouse otherwise, and would take the drop for a click.
            Mouse.Capture(null);
            LiftGhost(source, dragged);
            Motion.Set(source, OpacityProperty, source.DataContext is IStartTile ? 0.25 : 0.6);
            DragDrop.DoDragDrop(source, new DataObject(DragFormat, "ClearStart"),
                dragged is string ? DragDropEffects.Copy : DragDropEffects.Move);
        }
        finally
        {
            _dragging = null;
            HideDropMarks();
            NoSpares();
            if (_dropped) Restore(source);
            else ReturnGhost(source);
        }
    }

    /// <summary>
    /// Where a drop would go: at a spot on the grid (<paramref name="Spot"/>, on the whole grid, shown tiles or not),
    /// before or after an app in an open folder (<paramref name="Index"/>, counting its apps as they are now), or onto a
    /// tile (<paramref name="Onto"/>), into a folder or to make a folder of the two. <paramref name="Moves"/> is false for
    /// a tile dropped where it already is.
    /// </summary>
    private readonly record struct PinDrop(int Index, IStartTile? Onto, Rect Mark, bool Moves, TileSpot? Spot = null);

    private PinDrop DropPlace(object dragged, Point at)
    {
        if (_openFolder == null && PinGrid is { } grid) return GridDrop(grid, dragged, at);

        var items = PinList.Items;
        var cells = new List<(int Index, IStartTile Tile, Rect Bounds)>();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is IStartTile tile && PinList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement cell
                && cell.IsVisible && cell.ActualWidth > 0)
            {
                cells.Add((i, tile, cell.TransformToVisual(DropLayer).TransformBounds(new Rect(cell.RenderSize))));
            }
        }
        // One not shown here, dragged in from the list, lands even next to where it is.
        int own = dragged is IStartTile { ShownInMenu: true } draggedTile ? items.IndexOf(draggedTile) : -1;
        if (cells.Count == 0) return new PinDrop(items.Count, null, Rect.Empty, own < 0);

        int index;
        Rect mark;
        if (at.Y > cells.Max(cell => cell.Bounds.Bottom))
        {
            // Below the tiles: after the last one.
            var last = cells[^1].Bounds;
            index = items.Count;
            mark = LineAt(last.Right, last);
        }
        else
        {
            var (near, tile, bounds) = cells.OrderBy(cell => Distance(cell.Bounds, at)).First();
            double across = (at.X - bounds.Left) / bounds.Width;
            double down = (at.Y - bounds.Top) / bounds.Height;
            if (across is >= 0.25 and <= 0.75 && down is >= 0.2 and <= 0.8 && CanDropOnto(dragged, tile))
            {
                return new PinDrop(-1, tile, bounds, true);
            }
            bool after = across > 0.5;
            index = after ? near + 1 : near;
            mark = LineAt(after ? bounds.Right : bounds.Left, bounds);
        }
        return new PinDrop(index, null, mark, own < 0 || (index != own && index != own + 1));

        static Rect LineAt(double x, Rect cell) => new(x - 1.5, cell.Top + 8, 3, Math.Max(0, cell.Height - 16));

        static double Distance(Rect bounds, Point point)
        {
            double x = Math.Max(Math.Max(bounds.Left - point.X, 0), point.X - bounds.Right);
            double y = Math.Max(Math.Max(bounds.Top - point.Y, 0), point.Y - bounds.Bottom);
            return x * x + y * y;
        }
    }

    /// <summary>
    /// Where a drop on the pins would go with no folder open: onto the middle of a tile it can join; anywhere else, at
    /// the spot under the dragged tile as it is held, its corner at the nearest place (the nearest half of one for a
    /// small tile). No further right than the pins go, with the spare column while there is one, and no further down than
    /// just under them. The tiles in the way move down when it lands (see <see cref="PinStore.PlaceAt"/>).
    /// </summary>
    private PinDrop GridDrop(TileGrid grid, object dragged, Point at)
    {
        for (int i = 0; i < PinList.Items.Count; i++)
        {
            if (PinList.Items[i] is not IStartTile tile || !CanDropOnto(dragged, tile)
                || PinList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement { IsVisible: true } cell)
            {
                continue;
            }
            var bounds = cell.TransformToVisual(DropLayer).TransformBounds(new Rect(cell.RenderSize));
            double across = (at.X - bounds.Left) / bounds.Width, down = (at.Y - bounds.Top) / bounds.Height;
            if (across is >= 0.25 and <= 0.75 && down is >= 0.2 and <= 0.8) return new PinDrop(-1, tile, bounds, true);
        }

        var size = dragged is IStartTile held ? held.Size : TileSize.Medium;
        var (wide, high) = TileSpot.Footprint(size);
        int step = size == TileSize.Small ? 1 : 2;
        var point = DropLayer.TranslatePoint(at, grid);
        // An app from the list is held by its middle.
        var grab = _grab ?? new Point(wide * TileGrid.HalfWidth / 2, high * TileGrid.HalfHeight / 2);
        int x = step * (int)Math.Round((point.X - grab.X) / (TileGrid.HalfWidth * step));
        int y = step * (int)Math.Round((point.Y - grab.Y) / (TileGrid.HalfHeight * step));
        int columns = Math.Max(grid.Columns, grid.UsedColumns);
        int rows = grid.UsedRows - (grid.SpareRow ? 1 : 0);
        var spot = new TileSpot(Math.Clamp(x, 0, Math.Max(0, columns * 2 - wide)), Math.Clamp(y, 0, Math.Max(0, rows * 2)));

        // A tile shown here, dropped at the spot it is shown at, stays.
        bool moves = !(dragged is IStartTile && PinList.ItemContainerGenerator.ContainerFromItem(dragged) is UIElement own
            && grid.PlaceOf(own) is { IsEmpty: false } ownPlace && TileGrid.ShownSpot(ownPlace) == spot);
        var slot = new Rect(spot.X * TileGrid.HalfWidth, spot.Y * TileGrid.HalfHeight,
            wide * TileGrid.HalfWidth, high * TileGrid.HalfHeight);
        var mark = Rect.Inflate(grid.TransformToVisual(DropLayer).TransformBounds(slot), -3, -3);
        return new PinDrop(-1, null, mark, moves, grid.WholeSpot(spot));
    }

    /// <summary>
    /// While a tile is dragged near the right of the pins, the grid takes one more column of places to drop it in, as
    /// long as the menu has room for one; near or below their bottom, one more row. Once there, each stays while the
    /// pointer is over it or near, as the menu grows round it. Returns true when either came or went.
    /// </summary>
    private bool OfferSpares(DragEventArgs e)
    {
        if (_openFolder != null || PinGrid is not { } grid) return false;
        var at = e.GetPosition(grid);
        int columns = grid.UsedColumns - (grid.SpareColumn ? 1 : 0);
        int rows = grid.UsedRows - (grid.SpareRow ? 1 : 0);
        bool column = columns > 0 && columns < _host.Pins.Columns
            && at.X > columns * TileGrid.CellWidth - TileGrid.CellWidth / (grid.SpareColumn ? 2 : 4);
        bool row = rows > 0 && at.Y > rows * TileGrid.CellHeight - TileGrid.CellHeight / (grid.SpareRow ? 2 : 4);
        if (column == grid.SpareColumn && row == grid.SpareRow) return false;
        grid.SpareColumn = column;
        grid.SpareRow = row;
        return true;
    }

    private void NoSpares()
    {
        if (PinGrid is not { } grid) return;
        grid.SpareColumn = false;
        grid.SpareRow = false;
    }

    /// <summary>A folder takes any pin not in it already; two pins make a folder, but not inside a folder.</summary>
    private bool CanDropOnto(object dragged, IStartTile target)
    {
        if (dragged is PinFolder || ReferenceEquals(dragged, target)) return false;
        return target switch
        {
            PinFolder folder => dragged is not PinnedItem pin || !folder.Items.Contains(pin),
            PinnedItem onto => _openFolder == null && !(dragged is string path
                && string.Equals(path, onto.Path, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    private void Pins_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_dragging is not { } dragged || !e.Data.GetDataPresent(DragFormat))
        {
            e.Effects = DragDropEffects.None;
            HideDropMarks();
            return;
        }
        e.Effects = dragged is string ? DragDropEffects.Copy : DragDropEffects.Move;

        // Near the top or the bottom, the tiles scroll.
        var at = e.GetPosition(PinsArea);
        const double edge = 28;
        if (at.Y < edge) PinScroller.ScrollToVerticalOffset(PinScroller.VerticalOffset - 12);
        else if (at.Y > PinsArea.ActualHeight - edge) PinScroller.ScrollToVerticalOffset(PinScroller.VerticalOffset + 12);

        if (OfferSpares(e)) UpdateLayout();
        ShowDropMark(DropPlace(dragged, e.GetPosition(DropLayer)));
    }

    private void Pins_DragLeave(object sender, DragEventArgs e)
    {
        // Raised too as the mouse goes from one tile to the next, still over the pins.
        var at = e.GetPosition(PinsArea);
        if (new Rect(PinsArea.RenderSize).Contains(at)) return;
        HideDropMarks();
        NoSpares();
    }

    private void Pins_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDropMarks();
        if (_dragging is not { } dragged || !e.Data.GetDataPresent(DragFormat)) return;
        var drop = DropPlace(dragged, e.GetPosition(DropLayer));
        var folder = _openFolder;
        AfterDrop(dragged, () => Place(dragged, drop, folder));
    }

    /// <summary>Puts what was dropped where the drop showed it would go, in the folder that was open then (or none).</summary>
    private void Place(object dragged, PinDrop drop, PinFolder? folder)
    {
        if (!drop.Moves) return;
        var pins = _host.Pins;
        if (dragged is string path)
        {
            PinnedItem? pinned;
            switch (drop.Onto)
            {
                case PinFolder into:
                    pinned = pins.PinToStart(path, into, -1);
                    break;
                case PinnedItem onto:
                    pinned = pins.PinToStart(path, null, -1);
                    if (pinned != null) pins.Group(pinned, onto);
                    break;
                default:
                    pinned = drop.Spot is { } spot ? pins.PinToStart(path, spot) : pins.PinToStart(path, folder, drop.Index);
                    break;
            }
            // Pinned here, so it shows here, whichever tiles were chosen for this monitor.
            _host.ShowNewStartPinOn(_device, pinned);
            ApplyShown();
            return;
        }
        if (dragged is not IStartTile tile) return;
        switch (drop.Onto)
        {
            case PinFolder into:
                pins.MoveStart(tile, into, -1);
                break;
            case PinnedItem onto when tile is PinnedItem pin:
                pins.Group(pin, onto);
                break;
            default:
                if (drop.Spot is { } spot) pins.PlaceAt(tile, spot);
                else if (folder != null) pins.MoveStart(tile, folder, drop.Index);
                break;
        }
        // An app pinned already but not shown on this monitor, dragged in from the list, shows here now.
        if (tile is PinnedItem moved)
        {
            _host.ShowNewStartPinOn(_device, moved);
            ApplyShown();
        }
    }

    private void ShowDropMark(PinDrop drop)
    {
        if (!drop.Moves || drop.Mark.IsEmpty)
        {
            HideDropMarks();
            return;
        }
        HoverOnto(drop.Onto);
        var shown = drop.Onto != null ? DropTarget : drop.Spot != null ? DropSlot : DropLine;
        var mark = drop.Onto != null ? Rect.Inflate(drop.Mark, -2, -2) : drop.Mark;
        Canvas.SetLeft(shown, mark.Left);
        Canvas.SetTop(shown, mark.Top);
        shown.Width = Math.Max(0, mark.Width);
        shown.Height = Math.Max(0, mark.Height);
        foreach (var other in new[] { DropSlot, DropLine, DropTarget })
        {
            other.Visibility = other == shown ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void HideDropMarks()
    {
        DropSlot.Visibility = Visibility.Collapsed;
        DropLine.Visibility = Visibility.Collapsed;
        DropTarget.Visibility = Visibility.Collapsed;
        HoverOnto(null);
    }

    /// <summary>A pin dropped on the arrow back to the pins comes out of the open folder.</summary>
    private void FolderBack_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = _dragging is PinnedItem pin && _openFolder != null && _openFolder.Items.Contains(pin)
            ? DragDropEffects.Move
            : DragDropEffects.None;
    }

    private void FolderBack_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_dragging is not PinnedItem pin || _openFolder == null || !_openFolder.Items.Contains(pin)) return;
        AfterDrop(pin, () => _host.Pins.MoveOutOfFolder(pin));
    }

    // ------------------------------------------------------------------ right column

    private void User_Click(object sender, RoutedEventArgs e)
    {
        Launcher.Run("ms-settings:yourinfo");
        _close();
    }

    /// <summary>
    /// The menu's three parts side by side in the order the settings give, the list of apps and the places as
    /// wide as they say, and the search box above or below them.
    /// </summary>
    private void ArrangeParts(StartMenuSettings settings)
    {
        var parts = _parts = settings.Parts;
        for (int i = 0; i < parts.Length; i++) Grid.SetColumn(PanelOf(parts[i]), i);
        SizeParts(settings, settings.Width);

        // The gaps between them. The pinned tiles keep 14 from the list of apps and 10 from the places. The places
        // keep 12 from the list of apps when the two are side by side, out of their own width.
        int list = Array.IndexOf(parts, MenuPart.Apps), pins = Array.IndexOf(parts, MenuPart.Pinned),
            side = Array.IndexOf(parts, MenuPart.Places);
        double Gap(int place) => place < 0 || place >= parts.Length ? 0 : parts[place] == MenuPart.Apps ? 14 : 10;
        PinsPanel.Margin = new Thickness(Gap(pins - 1), 0, Gap(pins + 1), 0);
        PlacesPanel.Margin = new Thickness(list == side - 1 ? 12 : 0, 0, list == side + 1 ? 12 : 0, 0);

        bool below = settings.SearchBox == SearchBoxPlace.Bottom;
        var rows = MenuGrid.RowDefinitions;
        rows[below ? 1 : 0].Height = GridLength.Auto;
        rows[below ? 0 : 1].Height = new GridLength(1, GridUnitType.Star);
        Grid.SetRow(SearchBar, below ? 1 : 0);
        SearchBar.Margin = below ? new Thickness(0, 16, 0, 0) : new Thickness(0, 0, 0, 16);
        foreach (var part in parts) Grid.SetRow(PanelOf(part), below ? 0 : 1);
    }

    /// <summary>The parts from left to right, as this menu was arranged.</summary>
    private MenuPart[] _parts = Array.Empty<MenuPart>();

    /// <summary>
    /// Makes the list of apps and the places as wide as the settings say, in a menu this wide. However wide they
    /// are asked to be, some pinned tiles keep their room. The width is the menu's own, which is less than the
    /// settings say on a screen too narrow for it.
    /// </summary>
    private void SizeParts(StartMenuSettings settings, double width)
    {
        var (apps, places) = PartWidths(settings, width);
        var columns = MenuGrid.ColumnDefinitions;
        for (int i = 0; i < _parts.Length; i++)
        {
            columns[i].Width = _parts[i] switch
            {
                MenuPart.Apps => new GridLength(apps),
                MenuPart.Places => new GridLength(places),
                _ => new GridLength(1, GridUnitType.Star),
            };
        }
        UserName.MaxWidth = places - 62;
    }

    /// <summary>
    /// How wide the list of apps and the places are in a menu this wide. The pinned tiles have what is left, which
    /// is never less than 170. The settings page's drawing of the menu uses the same widths.
    /// </summary>
    internal static (double Apps, double Places) PartWidths(StartMenuSettings settings, double width)
    {
        double room = width - 36 - 170;
        double apps = Math.Clamp(settings.AppsWidth, 200, Math.Max(200, room - 140));
        double places = Math.Clamp(settings.PlacesWidth, 140, Math.Max(140, room - apps));
        return (apps, places);
    }

    private FrameworkElement PanelOf(MenuPart part) => part switch
    {
        MenuPart.Apps => AppsPanel,
        MenuPart.Pinned => PinsPanel,
        _ => PlacesPanel,
    };

    /// <summary>The list of places as the settings describe it: how tall its entries are, and whether they have icons.</summary>
    private void ArrangePlaces(StartMenuSettings settings)
    {
        // An entry's icon and text grow and shrink with its height; 36 is the usual one.
        double row = Math.Clamp(settings.PlacesRowHeight, 28, 52);
        double glyph = Math.Round(row * 0.44);
        Resources["PlaceRowHeight"] = row;
        Resources["PlaceGlyphSize"] = glyph;
        Resources["PlaceGlyphWidth"] = glyph + 4;
        Resources["PlaceFontSize"] = Math.Clamp(Math.Round(row * 0.36), 12.0, 17.0);
        Resources["PlaceGlyphVisibility"] = settings.PlacesShowIcons ? Visibility.Visible : Visibility.Collapsed;
        Resources["PlaceTextMargin"] = settings.PlacesShowIcons ? new Thickness(12, 0, 0, 0) : new Thickness(2, 0, 0, 0);

        ShowPlaces();
    }

    /// <summary>
    /// The pinned tiles drawn bigger or smaller, as the settings ask, their icons and names with them; fewer or more go
    /// across. 100 is the usual size.
    /// </summary>
    private void ScalePins(int percent)
    {
        double scale = _pinScale = Math.Clamp(percent, 70, 150) / 100.0;
        PinList.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
    }

    /// <summary>How big the pinned tiles are drawn, 1 being the usual size (see <see cref="ScalePins"/>).</summary>
    private double _pinScale = 1;

    /// <summary>Lists the places again, after the list changed.</summary>
    private void ShowPlaces()
    {
        var settings = Settings.Current.StartMenu;
        bool any = settings.ShowPlaces && settings.Places.Count > 0;
        PlaceList.ItemsSource = any ? settings.Places.ToList() : null;
        PlaceScroller.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        PlaceRule.Visibility = PlaceScroller.Visibility;
        FitChanged?.Invoke();
    }

    private void Place_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlaceEntry place) return;
        if (string.IsNullOrWhiteSpace(place.Target) || place.IsDivider) return;
        _close();
        Launcher.Run(place.Target);
    }

    private void Place_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not PlaceEntry place) return;
        e.Handled = true;
        Ui.Safe(() => ShowPlaceMenu(element, place), "Place menu");
    }

    /// <summary>Right-click on a place: move it, remove it, or go and change the whole list.</summary>
    private void ShowPlaceMenu(UIElement target, PlaceEntry place)
    {
        var places = Settings.Current.StartMenu.Places;
        int at = places.IndexOf(place);
        if (at < 0) return;

        void Edit(Action change)
        {
            change();
            ShowPlaces();
            // Saved shortly; nothing else needs to hear of it, and the menu stays open.
            _host.Edited(SettingsChange.None);
        }

        var entries = new List<(string? Header, Action? Action)>();
        if (!place.IsDivider && !string.IsNullOrWhiteSpace(place.Target))
        {
            entries.Add(("Open", () => { _close(); Launcher.Run(place.Target); }));
            if (Launcher.HasProperties(place.Target))
            {
                entries.Add(("Properties", () => { Launcher.ShowProperties(place.Target); _close(); }));
            }
            entries.Add((null, null));
        }
        entries.Add(("Move up", at > 0 ? () => Edit(() => { places.RemoveAt(at); places.Insert(at - 1, place); }) : null));
        entries.Add(("Move down", at < places.Count - 1
            ? () => Edit(() => { places.RemoveAt(at); places.Insert(at + 1, place); })
            : null));
        entries.Add(("Add a line below", () => Edit(() => places.Insert(at + 1, PlaceEntry.Divider()))));
        entries.Add((place.IsDivider ? "Remove this line" : "Remove from this list", () => Edit(() => places.RemoveAt(at))));
        entries.Add((null, null));
        entries.Add(("Customize this list…", () => { _close(); _host.ShowSettings(SettingsPage.StartMenu); }));
        Ui.ShowMenu(target, entries.ToArray());
    }

    /// <summary>The gear opens Windows' settings, like the one in Windows' start menu.</summary>
    private void Settings_Click(object sender, RoutedEventArgs e) => OpenWindowsSettings();

    /// <summary>ClearStart's own settings are a right-click away (and on a bar's right-click menu).</summary>
    private void Settings_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Ui.ShowMenu(SettingsButton,
            ("Windows Settings", OpenWindowsSettings),
            ("ClearStart settings", () => { _close(); _host.ShowSettings(SettingsPage.StartMenu); }));
    }

    private void OpenWindowsSettings()
    {
        _close();
        Launcher.Run("ms-settings:");
    }

    private void Power_Click(object sender, RoutedEventArgs e) => Ui.ShowMenu(PowerButton,
        ("Lock", () => Leave(() => ShellHelper.Lock())),
        ("Sign out", () => Leave(() => ShellHelper.Logoff())),
        (null, null),
        ("Sleep", () => Leave(() => PowerHelper.Sleep())),
        ("Restart", () => Leave(() => PowerHelper.Reboot())),
        ("Shut down", () => Leave(() => PowerHelper.Shutdown())));

    private void Leave(Action action)
    {
        _close();
        Ui.Safe(action, "Power action");
    }

    // ------------------------------------------------------------------ self-test support

    internal void SetQuery(string text) => SearchBox.Text = text;

    internal int VisibleAppCount => _apps.Count;

    /// <summary>How many pinned tiles have been made and filled in: none until the menu has been laid out once.</summary>
    internal int PinTilesMade => Enumerable.Range(0, PinList.Items.Count).Count(i =>
        PinList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement cell && VisualTreeHelper.GetChildrenCount(cell) > 0);

    internal void ShowFolder(PinFolder? folder, bool animate = false) => OpenFolder(folder, animate);

    internal PinFolder? ShownFolder => _openFolder;

    /// <summary>Where one of the three parts is, in the menu's own terms, as drawn.</summary>
    internal Rect PartPlace(MenuPart part) => PlaceOf(PanelOf(part));

    /// <summary>Where the search box is, in the menu's own terms, as drawn.</summary>
    internal Rect SearchPlace() => PlaceOf(SearchBar);

    private Rect PlaceOf(FrameworkElement element)
    {
        UpdateLayout();
        return element.TransformToVisual(this).TransformBounds(new Rect(element.RenderSize));
    }

    /// <summary>
    /// Drops a tile, or an app's pin path, on a tile shown as a drag would: that far across it (0 to 1), halfway down.
    /// With <paramref name="lift"/>, the dragged tile's icon floats there first, and flies to where it lands.
    /// </summary>
    internal void DropOnTile(object dragged, int tile, double across, bool lift = false)
    {
        UpdateLayout();
        if (PinList.ItemContainerGenerator.ContainerFromIndex(tile) is not FrameworkElement cell) return;
        var bounds = cell.TransformToVisual(DropLayer).TransformBounds(new Rect(cell.RenderSize));
        var at = new Point(bounds.Left + bounds.Width * across, bounds.Top + bounds.Height / 2);
        if (lift && TileOf(dragged) is { } source) LiftGhost(source, dragged, DropLayer.TranslatePoint(at, MotionLayer));
        _grab = null;
        var drop = DropPlace(dragged, at);
        Settle(dragged, () => Place(dragged, drop, _openFolder));
    }

    /// <summary>
    /// Drops a tile, or an app's pin path, on the pins as a drag would, held near its top left corner, with that corner
    /// at <paramref name="spot"/> on the grid as it is shown.
    /// </summary>
    internal void DropAt(object dragged, TileSpot spot, bool lift = false)
    {
        UpdateLayout();
        if (PinGrid is not { } grid) return;
        const double held = 8;
        var at = grid.TranslatePoint(new Point(spot.X * TileGrid.HalfWidth + held, spot.Y * TileGrid.HalfHeight + held), DropLayer);
        if (lift && TileOf(dragged) is { } source) LiftGhost(source, dragged, DropLayer.TranslatePoint(at, MotionLayer));
        _grab = new Point(held, held);
        var drop = DropPlace(dragged, at);
        _grab = null;
        Settle(dragged, () => Place(dragged, drop, _openFolder));
    }

    /// <summary>Where each tile is shown on the grid; null for one that is not shown.</summary>
    internal List<TileSpot?> ShownSpots()
    {
        UpdateLayout();
        return PinList.Items.Cast<object>()
            .Select(item => PinList.ItemContainerGenerator.ContainerFromItem(item) is UIElement cell && PinGrid is { } grid
                && grid.PlaceOf(cell) is { IsEmpty: false } place ? TileGrid.ShownSpot(place) : (TileSpot?)null)
            .ToList();
    }

    /// <summary>How many medium tiles' places across and down the shown tiles take, as laid out now.</summary>
    internal (int Columns, int Rows) UsedPlaces()
    {
        UpdateLayout();
        return PinGrid is { } grid ? (grid.UsedColumns, grid.UsedRows) : (0, 0);
    }

    internal bool Floating => Ghost.Visibility == Visibility.Visible;

    /// <summary>Where each tile shown is, in the menu's own terms, as drawn; empty for one that is not.</summary>
    internal List<Rect> TilePlaces()
    {
        UpdateLayout();
        return PinList.Items.Cast<object>()
            .Select(item => PinList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement { IsVisible: true } cell
                ? cell.TransformToVisual(this).TransformBounds(new Rect(cell.RenderSize))
                : Rect.Empty)
            .ToList();
    }

    /// <summary>How many medium tiles fit across the pins, as drawn; 0 with none shown.</summary>
    internal int TileColumns()
    {
        UpdateLayout();
        return PinList.Items.Cast<object>().Select(item => PinList.ItemContainerGenerator.ContainerFromItem(item))
            .OfType<Visual>().Select(cell => VisualTreeHelper.GetParent(cell)).OfType<TileGrid>().FirstOrDefault()?.Columns ?? 0;
    }

    /// <summary>For each tile, how far its name reaches past the right of its place; 0 when it stays inside.</summary>
    internal List<double> TileNameOverflow()
    {
        UpdateLayout();
        return PinList.Items.Cast<object>()
            .Select(item => PinList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement { IsVisible: true } cell
                && FindNamed(cell, "Label") is { } label
                    ? Math.Max(0, label.TransformToAncestor(cell).TransformBounds(new Rect(label.RenderSize)).Right - cell.RenderSize.Width)
                    : 0)
            .ToList();
    }

    /// <summary>A pinned tile's right-click menu.</summary>
    internal List<MenuEntry> TileMenu(PinnedItem pin) => ItemEntries(pin.Item, pin.Path, pin);

    /// <summary>An app's right-click menu in the list.</summary>
    internal List<MenuEntry> AppMenu(ShellItem app) => ItemEntries(app, AppCatalog.PinPath(app), null);

    /// <summary>The right-click menu between the tiles.</summary>
    internal List<MenuEntry> PinsAreaMenu() => PinsAreaEntries();

    /// <summary>What the hint among the pins says; null while it is not shown.</summary>
    internal string? PinHintShown => PinHint.Visibility == Visibility.Visible ? PinHint.Text : null;

    /// <summary>What is still moved, scaled, faint or shown once every animation should be over; null when nothing.</summary>
    internal string? Unsettled()
    {
        if (Ghost.Visibility == Visibility.Visible) return "the dragged icon is still floating";
        if (PinsBefore.Visibility == Visibility.Visible) return "the picture of the pins before is still shown";
        if (_stageScale.ScaleX != 1 || _stageScale.ScaleY != 1 || PinStage.Opacity != 1) return "the pins are not back at full size";
        foreach (var item in PinList.Items)
        {
            if (TileOf(item) is not { } tile) continue;
            if (tile.Opacity != 1) return $"a tile is at opacity {tile.Opacity}";
            if (!tile.RenderTransform.Value.IsIdentity) return "a tile is still moved or scaled";
        }
        return null;
    }

    internal List<string> TopResults(int count) =>
        AppList.Items.Cast<object>().Take(count).Select(item => item switch
        {
            ShellItem app => app.DisplayName ?? "?",
            WindowsFeature feature => feature.Name,
            _ => "?",
        }).ToList();

    /// <summary>The usual look for an item, or another for the other kind: a Windows setting's row, a folder's tile.</summary>
    private sealed class TwoTemplates : DataTemplateSelector
    {
        private readonly DataTemplate _usual;
        private readonly DataTemplate _other;
        private readonly Func<object, bool> _isOther;

        public TwoTemplates(DataTemplate usual, DataTemplate other, Func<object, bool> isOther)
        {
            _usual = usual;
            _other = other;
            _isOther = isOther;
        }

        public override DataTemplate SelectTemplate(object item, DependencyObject container) =>
            _isOther(item) ? _other : _usual;
    }

    /// <summary>Best matches first while searching; otherwise alphabetical.</summary>
    private sealed class AppOrder : IComparer
    {
        private readonly StartMenuView _owner;

        public AppOrder(StartMenuView owner) => _owner = owner;

        public int Compare(object? x, object? y)
        {
            string a = (x as ShellItem)?.DisplayName ?? "";
            string b = (y as ShellItem)?.DisplayName ?? "";

            string query = _owner._query;
            if (query.Length > 0)
            {
                int difference = Rank(a, query) - Rank(b, query);
                if (difference != 0) return difference;
            }
            return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }
    }
}
