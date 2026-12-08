using System.Collections;
using System.Collections.ObjectModel;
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
/// tools that match (see <see cref="WindowsFeatures"/>) and the files and folders Windows' search index has by that
/// name (see <see cref="FileSearch"/>); Enter opens the best match. The pinned tiles can be dragged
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

    /// <summary>The files and folders found for what is typed: the last rows of the results.</summary>
    private readonly List<FileResult> _files = new();
    /// <summary>Waits for a pause in the typing before files are looked for.</summary>
    private readonly DispatcherTimer _findSoon;
    private bool _finding;
    private string? _commandFor;
    private bool _isCommand;
    private bool _detached;

    /// <summary>How long the typing must pause before files are looked for.</summary>
    internal static readonly TimeSpan FindAfter = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Finds files by name, away from the UI's thread; null when it could not. Windows' search index, but nothing at
    /// all in the self-test and the screenshot mode: their pictures must not show the files of the PC they are made
    /// on, so they put a made-up one in.
    /// </summary>
    internal Func<string, List<FoundFile>?> FindFiles { get; set; }

    /// <summary>
    /// The rows above All apps while nothing is typed: a heading and the recent apps, a heading and the recent files,
    /// and the heading of All apps. Empty with nothing recent to show.
    /// </summary>
    private readonly ObservableCollection<object> _recent = new();
    /// <summary>The list while nothing is typed and something recent is shown: <see cref="_recent"/>, then every app.</summary>
    private readonly CompositeCollection _idle;
    /// <summary>The files last opened, as the menu shows them.</summary>
    private readonly List<FileResult> _recentFiles = new();
    private bool _readingRecent;
    private bool _readAgain;

    /// <summary>
    /// Reads Windows' recent items, away from the UI thread. Nothing at all in the self-test and the screenshot mode,
    /// as for <see cref="FindFiles"/>: they put made-up files in.
    /// </summary>
    internal Func<List<FoundFile>> RecentFileSource { get; set; }

    /// <summary>Marks a drag as one of ours; what is dragged is kept in <see cref="_dragging"/>.</summary>
    private const string DragFormat = "ClearStart.StartTile";

    /// <summary>The folder open as a tray over the menu (see <see cref="OpenFolder"/>), or null.</summary>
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
        _idle = new CompositeCollection
        {
            new CollectionContainer { Collection = _recent },
            new CollectionContainer { Collection = _apps },
        };
        AppList.ItemTemplateSelector = new ResultTemplates((DataTemplate)Resources["AppTemplate"],
            (DataTemplate)Resources["FeatureTemplate"], (DataTemplate)Resources["FileTemplate"],
            (DataTemplate)Resources["RecentAppTemplate"], (DataTemplate)Resources["HeadingTemplate"]);
        AppList.ItemContainerStyleSelector = new RowStyles((Style)Resources["AppRow"], (Style)Resources["HeadingRow"]);
        FindFiles = host.Mode == HostMode.SelfTest ? _ => new List<FoundFile>() : FileSearch.Find;
        RecentFileSource = host.Mode == HostMode.SelfTest ? () => new List<FoundFile>() : Recents.Files;
        _findSoon = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = FindAfter };
        _findSoon.Tick += (_, _) => FindNow();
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
        // Read now, so they are there the first time the menu opens.
        RefreshRecent();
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

    /// <summary>The pins changed: the tiles chosen here show again, and the menu fits again, as does an open folder's tray.</summary>
    private void StartPinsChanged()
    {
        ApplyShown();
        FitChanged?.Invoke();
        if (_openFolder != null) FitTray();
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
    /// two tiles wide and one tile one. An open folder's tray goes over the whole menu, and needs no more. With none shown
    /// it keeps the whole width, for the hint and for apps to be dropped on. The list of apps and the places keep the
    /// widths they have in the whole width.</para>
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
        // And how many rows show at the tallest, which the board of tiles on the settings page shows too.
        if (PinScroller.ActualHeight > 0)
        {
            _host.Pins.Rows = Math.Max(1, (int)Math.Floor((PinScroller.ActualHeight + 0.5) / (TileGrid.CellHeight * _pinScale)));
        }
        double across = width;
        if (PinGrid is { UsedColumns: > 0 } grid && grid.Columns > grid.UsedColumns)
        {
            // Whole places only, rounded down, so the tiles still go across as they did and the room to spare stays.
            across -= Math.Floor((grid.Columns - grid.UsedColumns) * TileGrid.CellWidth * _pinScale);
            LayOut(across);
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
        RefreshRecent();
        AppList.SelectedIndex = -1;
        ScrollToTop();
        EndMotion();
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
        _detached = true;
        _findSoon.Stop();
        DropFiles(_ => true);
        AppList.ItemsSource = null;
        _recent.Clear();
        foreach (var file in _recentFiles) file.Dispose();
        _recentFiles.Clear();
        CollectionChangedEventManager.RemoveHandler(_host.Pins.Start, Pins_Changed);
        _host.Pins.StartChanged -= StartPinsChanged;
        ((INotifyCollectionChanged)_apps).CollectionChanged -= Apps_Changed;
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
        // Searching, the list of apps is wanted: an open folder's tray goes out of its way.
        if (_query.Length > 0 && _openFolder != null) OpenFolder(null, animate: true);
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
        FilesFor();
        // Cleared: the recent apps as the list of apps is now. One removed while something was typed is not shown.
        if (_query.Length == 0) ShowRecent();
        ShowResults(keepSelection: false);
    }, "Search");

    /// <summary>
    /// Every app; or while searching, the apps and the Windows settings and tools that match, best first. At the same
    /// rank an app comes first, and a setting or tool with the same name as an app in the list is left out. The
    /// files and folders found come last: they come in a moment after the rest, and must not push it down.
    /// </summary>
    /// <param name="keepSelection">The row chosen stays chosen, if it is still in the list; nothing typed, the list
    /// also stays where it is scrolled to.</param>
    /// <param name="selected">The row chosen, when the change that brings this about has taken it out of the list.</param>
    private void ShowResults(bool keepSelection, object? selected = null)
    {
        selected = keepSelection ? selected ?? AppList.SelectedItem : null;
        bool searching = _query.Length > 0;
        // With something recent above them, All apps have a heading of their own in the list, which scrolls with it.
        AppHeader.Visibility = searching || _recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!searching)
        {
            IEnumerable idle = _recent.Count > 0 ? _idle : _apps;
            if (!ReferenceEquals(AppList.ItemsSource, idle)) AppList.ItemsSource = idle;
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
            var others = apps.Select(app => (Item: (object)app, Rank: Rank(app.DisplayName, _query)))
                .Concat(features)
                .OrderBy(match => match.Rank)
                .Select(match => match.Item)
                .ToList();
            // A command Windows can run, which no app or setting matches, is what Enter runs, as it was before files
            // were found. A file must not take the key from it: "dxdiag", with a DxDiag.txt among the documents.
            bool command = others.Count == 0 && _files.Count > 0 && TypedIsCommand;
            AppList.ItemsSource = command ? others : others.Concat(_files).ToList();
        }

        int count = AppList.Items.Count;
        ShowNoResults();
        if (selected != null && AppList.Items.Contains(selected))
        {
            AppList.SelectedItem = selected;
            // Recent rows put in above it must not push it out of sight. Found files come below the results instead.
            if (!searching) AppList.ScrollIntoView(selected);
            return;
        }
        AppList.SelectedIndex = searching && count > 0 ? 0 : -1;
        if (searching || !keepSelection) ScrollToTop();
    }

    /// <summary>
    /// Apps installed or removed: while searching, the results are made again, once the list has changed; else the
    /// recent apps, so none taken out of the list stays among them.
    /// </summary>
    private void Apps_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_refreshing || _resultsPending) return;
        _resultsPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _resultsPending = false;
            if (_query.Length > 0 && AppList.ItemsSource != null) Ui.Safe(() => ShowResults(keepSelection: true), "Search");
            else if (_query.Length == 0) Ui.Safe(ShowRecent, "Recent");
        }));
    }

    private void ScrollToTop()
    {
        if (AppList.Items.Count > 0) AppList.ScrollIntoView(AppList.Items[0]);
    }

    /// <summary>Says that nothing matches, once that is so: not while files are still being looked for.</summary>
    private void ShowNoResults() =>
        NoResults.Visibility = _query.Length > 0 && AppList.Items.Count == 0 && !_findSoon.IsEnabled && !_finding
            ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ files found

    private bool FilesWanted => Settings.Current.StartMenu.SearchFiles && FileSearch.Enough(_query);

    /// <summary>Whether Windows can run what is typed as it is. Looked up once for each thing typed, when it is asked.</summary>
    private bool TypedIsCommand
    {
        get
        {
            if (_commandFor != _query) (_commandFor, _isCommand) = (_query, Launcher.IsCommand(_query));
            return _isCommand;
        }
    }

    /// <summary>
    /// What is typed has changed. The files found for what it was stay while their names still go with it, so their
    /// rows do not blink with every letter, and files are looked for again once the typing pauses.
    /// </summary>
    private void FilesFor()
    {
        _findSoon.Stop();
        bool wanted = FilesWanted;
        DropFiles(file => !wanted || !FileSearch.StillMatches(file.FileName, _query));
        if (wanted && !_detached) _findSoon.Start();
    }

    private void DropFiles(Func<FileResult, bool> which)
    {
        foreach (var file in _files.Where(which).ToList())
        {
            _files.Remove(file);
            file.Dispose();
        }
    }

    /// <summary>
    /// Looks for the files that go with what is typed, and shows them. The index is asked and the rows are made off
    /// this thread: either can wait on a disk or a share. One search at a time: if more was typed while it ran, its
    /// answer is for something else and is dropped, and it looks again for what is typed now: at once when the pause
    /// after the typing is over, and when that pause ends otherwise.
    /// </summary>
    private async void FindNow()
    {
        _findSoon.Stop();
        if (_finding || _detached) return;
        _finding = true;
        try
        {
            while (!_detached && FilesWanted)
            {
                string query = _query;
                var find = FindFiles;
                var rows = await Task.Run(() => FileSearch.Rows(find(query), query));
                if (_detached || query != _query)
                {
                    foreach (var row in rows) row.Dispose();
                    if (_detached) return;
                    if (_findSoon.IsEnabled) break;   // still typing: the search starts when the typing pauses
                    continue;
                }
                ShowFiles(rows);
                break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not look for files", ex);
        }
        finally
        {
            _finding = false;
            if (!_detached) ShowNoResults();
        }
    }

    /// <summary>
    /// Puts the rows made for the files found below the other results. A file shown already keeps the row it has,
    /// and its icon; the row made for it again is let go of.
    /// </summary>
    private void ShowFiles(List<FileResult> rows)
    {
        var before = _files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var now = new List<FileResult>();
        foreach (var row in rows)
        {
            if (before.Remove(row.Path, out var shown))
            {
                now.Add(shown);
                row.Dispose();
            }
            else now.Add(row);
        }
        bool same = now.SequenceEqual(_files);
        _files.Clear();
        _files.AddRange(now);
        if (!same) ShowResults(keepSelection: true);
        // Only now: a row let go of while it was still shown would have nothing to show.
        foreach (var gone in before.Values) gone.Dispose();
    }

    // ------------------------------------------------------------------ recent apps and files

    /// <summary>The menu opens: the recent apps as the settings have them now, and the recent files read again.</summary>
    private void RefreshRecent()
    {
        ShowRecent();
        ReadRecentFiles();
    }

    /// <summary>
    /// Puts the recent apps and files the settings ask for in the rows above All apps, and shows them if nothing is
    /// typed. Nothing recent to show: no rows, and the list is as it was before there were any.
    /// </summary>
    private void ShowRecent()
    {
        if (_detached) return;
        var settings = Settings.Current.StartMenu;
        var rows = new List<object>();
        if (settings.ShowRecentApps)
        {
            var apps = Recents.Apps(settings.RecentApps, _host.Apps.Apps, settings.RecentAppsCount);
            if (apps.Count > 0)
            {
                rows.Add(new ListHeading("Recent apps", First: true));
                rows.AddRange(apps.Select(app => new RecentApp(app)));
            }
        }
        if (settings.ShowRecentFiles && _recentFiles.Count > 0)
        {
            rows.Add(new ListHeading("Recent files", First: rows.Count == 0));
            rows.AddRange(_recentFiles);
        }
        if (rows.Count > 0) rows.Add(new ListHeading("All apps", First: false));
        if (rows.SequenceEqual(_recent)) return;

        // The rows change while the menu is open too: the recent files come a moment after it opens. A row chosen with
        // the arrow keys stays chosen; taken out of the list with the rows it is among, it is put back as it was.
        object? selected = AppList.SelectedItem;
        _recent.Clear();
        foreach (var row in rows) _recent.Add(row);
        if (_query.Length == 0) ShowResults(keepSelection: true, selected);
    }

    /// <summary>
    /// Reads Windows' recent items again, away from this thread, and shows the newest files. One read at a time: asked
    /// again during one, it reads once more after it.
    /// </summary>
    private async void ReadRecentFiles()
    {
        if (_detached) return;
        if (!Settings.Current.StartMenu.ShowRecentFiles)
        {
            ShowRecentFiles(new List<FileResult>());
            return;
        }
        if (_readingRecent)
        {
            _readAgain = true;
            return;
        }
        _readingRecent = true;
        try
        {
            do
            {
                _readAgain = false;
                var read = RecentFileSource;
                int count = Settings.Current.StartMenu.RecentFilesCount;
                var rows = await Task.Run(() => Recents.Rows(read(), count));
                if (_detached)
                {
                    foreach (var row in rows) row.Dispose();
                    return;
                }
                ShowRecentFiles(rows);
            }
            while (_readAgain && !_detached);
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the recent files", ex);
        }
        finally
        {
            _readingRecent = false;
        }
    }

    /// <summary>
    /// Shows the rows made for the recent files. A file shown already keeps the row it has, and its icon; the row made
    /// for it again is let go of.
    /// </summary>
    private void ShowRecentFiles(List<FileResult> rows)
    {
        var before = _recentFiles.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var now = new List<FileResult>();
        foreach (var row in rows)
        {
            if (before.Remove(row.Path, out var shown))
            {
                now.Add(shown);
                row.Dispose();
            }
            else now.Add(row);
        }
        _recentFiles.Clear();
        _recentFiles.AddRange(now);
        ShowRecent();
        // Only now: a row let go of while it was still shown would have nothing to show.
        foreach (var gone in before.Values) gone.Dispose();
    }

    /// <summary>
    /// An app opened from the menu goes first among the recent ones, while they are kept. Only an app of the list of
    /// apps: a pinned file or folder would never be shown there, and would take the place of one that is. Not while
    /// the settings file could not be read: the settings in use are only the defaults, and an app opened is not the
    /// user changing a setting, so it must not write them over the file.
    /// </summary>
    /// <param name="key">The app as a pin of it stores it.</param>
    internal void Remember(string? key)
    {
        var settings = Settings.Current.StartMenu;
        if (Settings.ReadFailed || !settings.ShowRecentApps || string.IsNullOrEmpty(key)) return;
        if (!_host.Apps.Apps.Any(app => string.Equals(AppCatalog.PinPath(app), key, StringComparison.OrdinalIgnoreCase))) return;
        if (Recents.Remember(settings, key)) _host.Edited(SettingsChange.None);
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
        // On an app in an open folder's tray, Enter opens that app, as the app's own button takes it.
        if (e.Key == Key.Enter && FolderTray.IsKeyboardFocusWithin) return;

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
        // A heading is passed over: on to the next row the way the keys go, or back from the end of the list.
        int step = delta > 0 ? 1 : -1;
        int row = RowFrom(index, step);
        if (row < 0) row = RowFrom(index, -step);
        if (row < 0) return;
        AppList.SelectedIndex = row;
        if (AppList.SelectedItem != null) AppList.ScrollIntoView(AppList.SelectedItem);
    }

    /// <summary>The first row from an index on, the way given, that is not a heading; -1 if there is none.</summary>
    private int RowFrom(int index, int step)
    {
        for (; index >= 0 && index < AppList.Items.Count; index += step)
        {
            if (AppList.Items[index] is not ListHeading) return index;
        }
        return -1;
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
        if (item is RecentApp recent) item = recent.App;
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
                // Kept among the recent ones only if it opened: not when the administrator prompt was turned down.
                if (_host.OpenOn(monitor, app.DisplayName, keys, on => Launcher.Launch(app, elevated, on), closesMenu: true))
                {
                    Remember(pin?.Path ?? AppCatalog.PinPath(app));
                }
                break;
            case WindowsFeature feature:
                // A settings page is not a program, and cannot run as administrator.
                Launcher.Run(feature.Target, elevated: elevated && feature.CanElevate);
                break;
            case FileResult file:
                IntPtr screen = PresentationSource.FromVisual(this) is HwndSource window
                    ? Native.MonitorFromWindow(window.Handle, 0 /* MONITOR_DEFAULTTONULL */)
                    : IntPtr.Zero;
                // A program's windows are told apart as a pin's are; a document opens in whatever opens it.
                var fileKeys = screen != IntPtr.Zero && file.IsProgram
                    ? new PinnedItem(file.Path, file.Item).AppKeys
                    : Array.Empty<string>();
                // Only a program can run as administrator.
                _host.OpenOn(screen, file.Name, fileKeys,
                    on => Launcher.Launch(file.Item, elevated && file.IsProgram, on), closesMenu: true);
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
        string? path = pressed switch
        {
            RecentApp recent => AppCatalog.PinPath(recent.App),
            ShellItem app => AppCatalog.PinPath(app),
            FileResult file => file.Path,
            _ => null,
        };
        if (path is not { Length: > 0 }) return;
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
        if ((element.DataContext is RecentApp recent ? recent.App : element.DataContext) is ShellItem app)
        {
            e.Handled = true;
            Ui.Safe(() => ShowItemMenu(element, app, AppCatalog.PinPath(app)), "App menu");
        }
        else if (element.DataContext is WindowsFeature feature)
        {
            e.Handled = true;
            Ui.Safe(() => ShowFeatureMenu(element, feature), "Feature menu");
        }
        else if (element.DataContext is FileResult file)
        {
            e.Handled = true;
            Ui.Safe(() => Ui.ShowMenu(element, PlacementMode.MousePoint, ItemEntries(file.Item, file.Path, null, file)), "File menu");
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

    /// <param name="found">The file or folder among the search results that the menu is for, if it is for one.</param>
    private List<MenuEntry> ItemEntries(ShellItem item, string? path, PinnedItem? tile, FileResult? found = null)
    {
        bool hasPath = !string.IsNullOrEmpty(path);
        // A folder has a place to show and properties too: one found, and one pinned. Windows said which a pin is
        // when the pin was read; the disk is not asked again here, where a share out of reach would hold the menu up.
        string? file = AppCatalog.FileOf(path)
            ?? (found is { IsFolder: true } || (tile != null && item.IsFolder && item.IsFileSystem) ? path : null);
        var pins = _host.Pins;
        object opened = (object?)found ?? item;

        var entries = new List<MenuEntry>
        {
            new("Open", () => Open(opened)),
            new("Run as administrator", found is { IsProgram: false } ? null : () => Open(opened, elevated: true)),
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

    /// <summary>The menu between the tiles.</summary>
    private List<MenuEntry> PinsAreaEntries()
    {
        var pins = _host.Pins;
        var entries = new List<MenuEntry>
        {
            new("Sort A to Z", pins.Start.Count > 1 ? () => Rearrange(() => pins.SortStart(null)) : null),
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
        bool none = !_host.Pins.Start.Any(tile => tile.ShownInMenu);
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
    /// Opens a folder as a tray over the menu: its apps on a card of their own, over its tile, with the rest of the menu
    /// dimmed behind it. Null closes it. With <paramref name="animate"/>, the tray grows out of the folder's tile, and
    /// closing, goes back into it. A click outside the tray or Esc closes it, and so does dragging one of its apps out
    /// of it, which can then be dropped among the pins (see <see cref="LeaveTray"/>).
    /// </summary>
    private void OpenFolder(PinFolder? folder, bool animate = false)
    {
        CommitFolderName();
        if (folder != null && !_host.Pins.Start.Contains(folder)) folder = null;
        if (ReferenceEquals(folder, _openFolder)) return;
        var from = _openFolder;
        // Closing, the tray goes back from how it looks now, even part of the way open.
        var shown = from != null && FolderLayer.IsVisible ? LookOfTray() : (TrayLook?)null;
        StopFolderMotion();
        _openFolder = folder;
        animate &= Motion.On && IsVisible;
        if (folder == null)
        {
            FolderName.Text = "";
            // The keys go back to the menu, and clicks and drags to the pins at once, while the tray is still going.
            if (FolderTray.IsKeyboardFocusWithin) FocusSearch();
            FolderLayer.IsHitTestVisible = false;
            // Back at the pins, which may have changed while the folder was open.
            FitChanged?.Invoke();
            if (animate && from != null) PlayTrayMotion(opening: false, TileBounds(from, FolderLayer), TileOf(from), shown);
            else HideTray();
            return;
        }

        FolderName.Text = folder.Name;
        FolderList.ItemsSource = folder.Items;
        FolderLayer.Visibility = Visibility.Visible;
        FolderLayer.IsHitTestVisible = true;
        FolderScroller.ScrollToVerticalOffset(0);
        UpdateLayout();
        FitTray();
        if (animate) PlayTrayMotion(opening: true, TileBounds(folder, FolderLayer), null);
    }

    /// <summary>
    /// Sizes the open folder's tray for its apps, about as many across as down: two medium tiles' places across at
    /// least, four at most, and as many as its widest app needs, but no more than fit in the menu. Taller than the menu,
    /// its apps scroll. It goes over the folder's tile, as near as it fits in the menu.
    /// </summary>
    private void FitTray()
    {
        if (_openFolder is not { } folder) return;
        double area = folder.Items.Sum(pin => pin.Size switch
        {
            TileSize.Small => 0.25,
            TileSize.Wide => 2.0,
            TileSize.Large => 4.0,
            _ => 1.0,
        });
        int widest = folder.Items.Any(pin => pin.Size is TileSize.Wide or TileSize.Large) ? 2 : 1;
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(area)), Math.Max(2, widest), 4);
        var room = FolderLayer.RenderSize;
        double sides = FolderTray.Padding.Left + FolderTray.Padding.Right
            + FolderTray.BorderThickness.Left + FolderTray.BorderThickness.Right;
        if (room.Width > 0) columns = Math.Clamp((int)((room.Width - sides) / (TileGrid.CellWidth * _pinScale)), 1, columns);
        FolderList.Width = columns * TileGrid.CellWidth;
        FolderTray.MaxWidth = room.Width > 0 ? room.Width : double.PositiveInfinity;
        FolderTray.MaxHeight = room.Height > 0 ? room.Height : double.PositiveInfinity;
        UpdateLayout();
        // Scrolling, the tray's scroll bar goes beside its apps: where they would not fit beside it, one fewer across.
        if (columns > 1 && room.Width > 0 && FolderScroller.ComputedVerticalScrollBarVisibility == Visibility.Visible
            && sides + columns * TileGrid.CellWidth * _pinScale + SystemParameters.VerticalScrollBarWidth > room.Width)
        {
            FolderList.Width = --columns * TileGrid.CellWidth;
            UpdateLayout();
        }

        var size = FolderTray.RenderSize;
        var over = TileBounds(folder, FolderLayer) is { } tile ? Center(tile) : new Point(room.Width / 2, room.Height / 2);
        Canvas.SetLeft(FolderTray, Math.Clamp(over.X - size.Width / 2, 0, Math.Max(0, room.Width - size.Width)));
        Canvas.SetTop(FolderTray, Math.Clamp(over.Y - size.Height / 2, 0, Math.Max(0, room.Height - size.Height)));
    }

    /// <summary>The open folder's tray goes, at once: the menu closed, or the tray done closing.</summary>
    private void HideTray()
    {
        FolderLayer.Visibility = Visibility.Collapsed;
        FolderList.ItemsSource = null;
        ScaleBoth(_trayScale, null, 1, 0, null);
        Motion.Set(FolderTray, OpacityProperty, 1);
        Motion.Set(FolderScrim, OpacityProperty, 1);
    }

    /// <summary>
    /// Something dragged out of the open folder's tray: one of its apps takes the tray away, so it can be dropped
    /// among the pins, or on another tile. Let go anywhere else, it stays in the folder.
    /// </summary>
    private void LeaveTray(object? dragged)
    {
        if (dragged is PinnedItem pin && _openFolder != null && _openFolder.Items.Contains(pin)) OpenFolder(null, animate: true);
    }

    private void FolderScrim_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        HideDropMarks();
        Ui.Safe(() => LeaveTray(_dragging), "Drag");
    }

    /// <summary>A click outside the open folder's tray closes it.</summary>
    private void FolderScrim_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Ui.Safe(() => OpenFolder(null, animate: true), "Close folder");
    }

    /// <summary>Right-click in the open folder's tray, between its apps.</summary>
    private void Tray_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || _openFolder is not { } folder) return;
        e.Handled = true;
        Ui.ShowMenu(FolderTray, PlacementMode.MousePoint, FolderEntries(folder));
    }

    private List<MenuEntry> FolderEntries(PinFolder folder) => new()
    {
        new("Rename", () => RenameFolder(folder)),
        new("Sort A to Z", folder.Items.Count > 1 ? () => Rearrange(() => _host.Pins.SortStart(folder)) : null),
        new(null, null),
        new("Close", () => OpenFolder(null, animate: true)),
    };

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

    // ------------------------------------------------------------------ dragging

    private void Tile_Press(object sender, MouseButtonEventArgs e)
    {
        _pressedTile = (sender as FrameworkElement)?.DataContext as IStartTile;
        _pressedAt = e.GetPosition(this);
        // So it lands as it is held, not with its corner under the pointer.
        var element = (DependencyObject)sender;
        _grab = (PinList.ContainerFromElement(element) ?? FolderList.ContainerFromElement(element)) is UIElement cell
            ? e.GetPosition(cell)
            : null;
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

    /// <summary>The tiles a drop goes among: the open folder's, or the pins.</summary>
    private ItemsControl ShownList => _openFolder != null ? FolderList : PinList;

    /// <summary>Where the marks of a drop among <see cref="ShownList"/> are drawn, and a drop's point is taken in.</summary>
    private Canvas ShownDropLayer => _openFolder != null ? FolderDropLayer : DropLayer;

    /// <summary>Where a drop would go, <paramref name="at"/> a point in <see cref="ShownDropLayer"/>.</summary>
    private PinDrop DropPlace(object dragged, Point at)
    {
        if (_openFolder == null && PinGrid is { } grid) return GridDrop(grid, dragged, at);

        var list = ShownList;
        var layer = ShownDropLayer;
        var items = list.Items;
        var cells = new List<(int Index, IStartTile Tile, Rect Bounds)>();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is IStartTile tile && list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement cell
                && cell.IsVisible && cell.ActualWidth > 0)
            {
                cells.Add((i, tile, cell.TransformToVisual(layer).TransformBounds(new Rect(cell.RenderSize))));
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
    /// just under them. The tiles in the way are bumped along when it lands (see <see cref="PinStore.PlaceAt"/>).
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
    /// long as the menu has room for one; near or below their bottom, one more row. Once there, each stays until the
    /// drag ends: the menu grows round it once, and does not go back and forth as the pointer moves with it. Returns
    /// true when either came.
    /// </summary>
    private bool OfferSpares(DragEventArgs e)
    {
        if (_openFolder != null || PinGrid is not { } grid) return false;
        var at = e.GetPosition(grid);
        int columns = grid.UsedColumns - (grid.SpareColumn ? 1 : 0);
        int rows = grid.UsedRows - (grid.SpareRow ? 1 : 0);
        bool column = grid.SpareColumn || (columns > 0 && columns < _host.Pins.Columns
            && at.X > columns * TileGrid.CellWidth - TileGrid.CellWidth / 4);
        bool row = grid.SpareRow || (rows > 0 && at.Y > rows * TileGrid.CellHeight - TileGrid.CellHeight / 4);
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
        // Raised too as the mouse goes from one tile to the next, still over the pins. A spare row or column stays until
        // the drag ends (see OfferSpares): the menu shrinking under the pointer would bring it back over the pins.
        var at = e.GetPosition(PinsArea);
        if (new Rect(PinsArea.RenderSize).Contains(at)) return;
        HideDropMarks();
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

    /// <summary>One of the open folder's apps dragged over its tray: it moves among them, where the line shows.</summary>
    private void Tray_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_dragging is not { } dragged || !e.Data.GetDataPresent(DragFormat) || _openFolder == null)
        {
            e.Effects = DragDropEffects.None;
            HideDropMarks();
            return;
        }
        e.Effects = dragged is string ? DragDropEffects.Copy : DragDropEffects.Move;

        // Near the top or the bottom, the apps scroll.
        var at = e.GetPosition(FolderScroller);
        const double edge = 20;
        if (at.Y < edge) FolderScroller.ScrollToVerticalOffset(FolderScroller.VerticalOffset - 12);
        else if (at.Y > FolderScroller.ActualHeight - edge) FolderScroller.ScrollToVerticalOffset(FolderScroller.VerticalOffset + 12);

        ShowDropMark(DropPlace(dragged, e.GetPosition(FolderDropLayer)));
    }

    private void Tray_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDropMarks();
        if (_dragging is not { } dragged || !e.Data.GetDataPresent(DragFormat) || _openFolder is not { } folder) return;
        var drop = DropPlace(dragged, e.GetPosition(FolderDropLayer));
        AfterDrop(dragged, () => Place(dragged, drop, folder));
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
        PinList.LayoutTransform = FolderList.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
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
        var layer = ShownDropLayer;
        if (ShownList.ItemContainerGenerator.ContainerFromIndex(tile) is not FrameworkElement cell) return;
        var bounds = cell.TransformToVisual(layer).TransformBounds(new Rect(cell.RenderSize));
        var at = new Point(bounds.Left + bounds.Width * across, bounds.Top + bounds.Height / 2);
        if (lift && TileOf(dragged) is { } source) LiftGhost(source, dragged, layer.TranslatePoint(at, MotionLayer));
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

    /// <summary>Drags something out of the open folder's tray, as far as the dimmed menu round it, and no further.</summary>
    internal void DragOutOfTray(object dragged) => LeaveTray(dragged);

    /// <summary>Where the open folder's tray is, in the menu's own terms, as drawn; null while none is shown.</summary>
    internal Rect? TrayPlace()
    {
        UpdateLayout();
        return FolderLayer.IsVisible ? FolderTray.TransformToVisual(this).TransformBounds(new Rect(FolderTray.RenderSize)) : null;
    }

    /// <summary>How many medium tiles' places across the open folder's tray is; 0 while none is shown.</summary>
    internal int TrayColumns()
    {
        UpdateLayout();
        return FolderLayer.IsVisible && Below<TileGrid>(FolderList) is { } grid ? grid.Columns : 0;
    }

    /// <summary>Where each of the open folder's apps is in its tray, in the menu's own terms, as drawn.</summary>
    internal List<Rect> TrayTilePlaces()
    {
        UpdateLayout();
        return FolderList.Items.Cast<object>()
            .Select(item => FolderList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement { IsVisible: true } cell
                ? cell.TransformToVisual(this).TransformBounds(new Rect(cell.RenderSize))
                : Rect.Empty)
            .ToList();
    }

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
        if (_openFolder == null && FolderLayer.Visibility == Visibility.Visible) return "the closed folder's tray is still shown";
        if (_trayScale.ScaleX != 1 || _trayScale.ScaleY != 1 || FolderTray.Opacity != 1 || FolderScrim.Opacity != 1)
        {
            return "the folder's tray is not at full size";
        }
        foreach (var item in PinList.Items.Cast<object>().Concat(FolderList.Items.Cast<object>()))
        {
            if (TileOf(item) is not { } tile) continue;
            if (tile.Opacity != 1) return $"a tile is at opacity {tile.Opacity}";
            if (!tile.RenderTransform.Value.IsIdentity) return "a tile is still moved or scaled";
        }
        return null;
    }

    internal List<string> TopResults(int count) =>
        AppList.Items.Cast<object>().Take(count).Select(RowName).ToList();

    private static string RowName(object? item) => item switch
    {
        ShellItem app => app.DisplayName ?? "?",
        RecentApp recent => recent.App.DisplayName ?? "?",
        WindowsFeature feature => feature.Name,
        FileResult file => file.Name,
        ListHeading heading => "# " + heading.Text,
        _ => "?",
    };

    /// <summary>The rows above All apps while nothing is typed, as <see cref="TopResults"/> names them.</summary>
    internal List<string> RecentRows => _recent.Select(RowName).ToList();

    /// <summary>The recent files shown, in their order.</summary>
    internal IReadOnlyList<FileResult> RecentFiles => _recentFiles.ToList();

    internal bool ReadingRecentFiles => _readingRecent;

    /// <summary>Windows' recent items read again while the menu stays open, as when they come in after it opens.</summary>
    internal void ReadRecentAgain() => ReadRecentFiles();

    /// <summary>The row chosen, as <see cref="TopResults"/> names it; null for none.</summary>
    internal string? Chosen => AppList.SelectedItem == null ? null : RowName(AppList.SelectedItem);

    /// <summary>The heading over the list, when it shows: "All apps" or "Results".</summary>
    internal string? ListHeader => AppHeader.Visibility == Visibility.Visible ? AppHeader.Text : null;

    /// <summary>Whether the list is scrolled all the way up, with nothing chosen in it.</summary>
    internal bool ListAtTop => AppList.SelectedIndex < 0 && Below<ScrollViewer>(AppList) is { VerticalOffset: 0 };

    /// <summary>How many headings in the list are not drawn in the colour of the heading over it; 0 when all are.</summary>
    internal int HeadingsInOtherColour => _recent.OfType<ListHeading>().Count(heading =>
        AppList.ItemContainerGenerator.ContainerFromItem(heading) is not ListBoxItem row
        || (row.Foreground as SolidColorBrush)?.Color != (AppHeader.Foreground as SolidColorBrush)?.Color);

    /// <summary>The arrow keys, as far as the list can tell; then the row chosen, as <see cref="TopResults"/> names it.</summary>
    internal string? MoveChoice(int delta)
    {
        MoveSelection(delta);
        return AppList.SelectedItem == null ? null : RowName(AppList.SelectedItem);
    }

    /// <summary>The files and folders among the search results, in their order.</summary>
    internal IReadOnlyList<FileResult> FoundFiles => _files.ToList();

    /// <summary>Whether files are being looked for, or are about to be.</summary>
    internal bool LookingForFiles => _findSoon.IsEnabled || _finding;

    internal bool SaysNothingMatches => NoResults.Visibility == Visibility.Visible;

    internal List<MenuEntry> FileMenu(FileResult file) => ItemEntries(file.Item, file.Path, null, file);

    /// <summary>
    /// The row for each kind of thing in the list: an app, a Windows setting or tool, a file found or opened lately, a
    /// recent app, a heading.
    /// </summary>
    private sealed class ResultTemplates : DataTemplateSelector
    {
        private readonly DataTemplate _app;
        private readonly DataTemplate _feature;
        private readonly DataTemplate _file;
        private readonly DataTemplate _recent;
        private readonly DataTemplate _heading;

        public ResultTemplates(DataTemplate app, DataTemplate feature, DataTemplate file, DataTemplate recent, DataTemplate heading)
        {
            _app = app;
            _feature = feature;
            _file = file;
            _recent = recent;
            _heading = heading;
        }

        public override DataTemplate SelectTemplate(object item, DependencyObject container) => item switch
        {
            WindowsFeature => _feature,
            FileResult => _file,
            RecentApp => _recent,
            ListHeading => _heading,
            _ => _app,
        };
    }

    /// <summary>A heading's row, which takes no clicks and no highlight, or the row of anything else.</summary>
    private sealed class RowStyles : StyleSelector
    {
        private readonly Style _row;
        private readonly Style _heading;

        public RowStyles(Style row, Style heading)
        {
            _row = row;
            _heading = heading;
        }

        public override Style SelectStyle(object item, DependencyObject container) => item is ListHeading ? _heading : _row;
    }

    /// <summary>The usual look for an item, or another for the other kind: a folder's tile among the pinned ones.</summary>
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

/// <summary>A heading among the rows of the list of apps: over the recent apps, the recent files, and All apps.</summary>
/// <param name="First">The one at the top of the list, which has no room above it.</param>
internal sealed record ListHeading(string Text, bool First);

/// <summary>
/// An app among the recent ones above All apps. A row of its own: the app is among All apps below it too, and a list
/// holding the same thing twice cannot tell which of the two is chosen.
/// </summary>
internal sealed record RecentApp(ShellItem App);
