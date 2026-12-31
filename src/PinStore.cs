using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using ManagedShell.ShellFolders;

namespace ClearStart;

/// <summary>A tile among the start menu's pins: an app, or a folder of them.</summary>
internal interface IStartTile
{
    string Name { get; }

    /// <summary>How big its tile is. Change it through <see cref="PinStore.Resize"/>, which keeps it.</summary>
    TileSize Size { get; set; }

    /// <summary>
    /// Whether the start menu shows it on the monitor it is open on, as the menu worked out with
    /// <see cref="PinStore.Shows"/>. The apps in a folder show with it.
    /// </summary>
    bool ShownInMenu { get; set; }

    /// <summary>
    /// Where it sits among the start menu's tiles. Null for a pin in a folder, and for the tiles from before they had
    /// spots, which go in order until the first change gives each the spot it is shown at.
    /// </summary>
    TileSpot? Spot { get; set; }
}

internal sealed class PinnedItem : IStartTile, INotifyPropertyChanged
{
    private TileSize _size;

    public PinnedItem(string path, ShellItem item)
    {
        Path = path;
        Item = item;
    }

    public TileSize Size
    {
        get => _size;
        set
        {
            if (_size == value) return;
            _size = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Size)));
        }
    }

    private bool _shownInMenu = true;

    public bool ShownInMenu
    {
        get => _shownInMenu;
        set
        {
            if (_shownInMenu == value) return;
            _shownInMenu = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShownInMenu)));
        }
    }

    private TileSpot? _spot;

    public TileSpot? Spot
    {
        get => _spot;
        set
        {
            if (_spot == value) return;
            _spot = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Spot)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>What is stored in settings: a file path, or a shell parsing name for apps without one.</summary>
    public string Path { get; }

    public ShellItem Item { get; }

    public string Name => string.IsNullOrEmpty(Item.DisplayName)
        ? System.IO.Path.GetFileNameWithoutExtension(Path)
        : Item.DisplayName;

    // Worked out once. At startup a worker thread does it for the taskbar pins while the bars are built (see
    // PinStore.Reload), and a bar can ask for a pin before the worker gets to it. Neither waits for the other: both
    // come to the same answer, and the first one kept is the one everybody gets.
    private Resolution? _resolution;

    /// <summary>The program file this pin starts, if it starts one (Store apps do not).</summary>
    public string? TargetFile => Resolve().TargetFile;

    /// <summary>
    /// What identifies this pin's app among the open windows, so they can share one button: the app IDs it has (its
    /// own, and the one Windows' taskbar knows it by) and the program file it starts.
    /// </summary>
    public IReadOnlyList<string> AppKeys => Resolve().AppKeys;

    private Resolution Resolve()
    {
        var resolution = Volatile.Read(ref _resolution);
        if (resolution != null) return resolution;
        resolution = WorkOut();
        return Interlocked.CompareExchange(ref _resolution, resolution, null) ?? resolution;
    }

    private Resolution WorkOut()
    {
        string? targetFile = null;
        try
        {
            var keys = new List<string>(2);
            if (Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                targetFile = ShellLink.TargetOf(Path);

                // The built-in File Explorer pin points at a shell location, not at a file.
                string explorer = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (targetFile == null && System.IO.Path.GetFileNameWithoutExtension(Path)
                        .Equals("File Explorer", StringComparison.OrdinalIgnoreCase))
                {
                    targetFile = explorer;
                }

                // The app list knows an app that gives itself an app ID by that ID, so a pin of it from there is the
                // same app. File Explorer's shortcut gives none, so it gets the ID the app list has for File Explorer.
                string? appId = ShellLink.AppIdOf(Path);
                if (appId == null && string.Equals(targetFile, explorer, StringComparison.OrdinalIgnoreCase))
                    appId = FileExplorerAppId;
                if (appId != null) keys.Add(AppKey.ForAppId(appId));

                // Windows' own answer: the app ID its taskbar puts windows on this shortcut by. It knows what the
                // shortcut does not say, such as the ID Windows works out for a program that names none.
                if (AppResolver.ForShortcut(Path) is { } resolved) AppKey.Add(keys, AppKey.ForAppId(resolved));
            }
            else if (Path.StartsWith(AppCatalog.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // An app from the app list is named by its app ID there, desktop programs included, and Windows' taskbar
                // puts its windows on it by that ID.
                targetFile = AppCatalog.FileOf(Path);
                string appId = Path[AppCatalog.AppsFolderPrefix.Length..];
                if (appId.Length > 0) keys.Add(AppKey.ForAppId(appId));
            }
            else
            {
                targetFile = AppCatalog.FileOf(Path);
                if (targetFile != null && targetFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    AppResolver.ForProgram(targetFile) is { } resolved)
                {
                    keys.Add(AppKey.ForAppId(resolved));
                }
            }

            if (!string.IsNullOrEmpty(targetFile)) AppKey.Add(keys, AppKey.ForFile(targetFile));
            return new Resolution(targetFile, keys.ToArray());
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not work out which app '{Path}' starts: {ex.Message}");
            return new Resolution(targetFile, Array.Empty<string>());
        }
    }

    private sealed record Resolution(string? TargetFile, string[] AppKeys);

    /// <summary>File Explorer's app ID in the app list.</summary>
    internal const string FileExplorerAppId = "Microsoft.Windows.Explorer";
}

/// <summary>A folder of pinned apps in the start menu. It always holds at least one: an empty folder goes.</summary>
internal sealed class PinFolder : IStartTile, INotifyPropertyChanged
{
    public const string DefaultName = "Folder";

    private string _name;

    public PinFolder(string name, IEnumerable<PinnedItem> items)
    {
        _name = ValidName(name);
        Items = new ObservableCollection<PinnedItem>(items);
        Items.CollectionChanged += (_, _) => Changed(nameof(Preview));
    }

    public string Name
    {
        get => _name;
        set
        {
            value = ValidName(value);
            if (_name == value) return;
            _name = value;
            Changed(nameof(Name));
        }
    }

    public ObservableCollection<PinnedItem> Items { get; }

    private TileSize _size;

    public TileSize Size
    {
        get => _size;
        set
        {
            if (_size == value) return;
            _size = value;
            Changed(nameof(Size));
        }
    }

    private bool _shownInMenu = true;

    public bool ShownInMenu
    {
        get => _shownInMenu;
        set
        {
            if (_shownInMenu == value) return;
            _shownInMenu = value;
            Changed(nameof(ShownInMenu));
        }
    }

    private TileSpot? _spot;

    public TileSpot? Spot
    {
        get => _spot;
        set
        {
            if (_spot == value) return;
            _spot = value;
            Changed(nameof(Spot));
        }
    }

    /// <summary>The first four, drawn small on the folder's tile.</summary>
    public IReadOnlyList<PinnedItem> Preview => Items.Take(4).ToList();

    public event PropertyChangedEventHandler? PropertyChanged;

    internal static string ValidName(string? name) => string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();

    private void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

/// <summary>
/// The pinned launchers on the taskbar and the pinned tiles in the start menu.
/// Until the user changes a list here, it mirrors what was pinned in Windows; the first
/// change copies the list into our settings file, after which it is ours.
/// </summary>
internal sealed class PinStore
{
    public ObservableCollection<PinnedItem> Taskbar { get; } = new();

    private readonly ObservableCollection<IStartTile> _start = new();
    private bool _startLoaded;

    /// <summary>Off for a self-test, which changes the pins in memory only and must leave the settings file alone.</summary>
    public bool Saves { get; set; } = true;

    /// <summary>
    /// After the start menu's pins changed and were written to the settings, the monitors' lists of tiles with them:
    /// a change inside a folder too, which the tiles themselves do not show.
    /// </summary>
    public event Action? StartChanged;

    /// <summary>The start menu's tiles in order: pinned apps, and folders of them.</summary>
    // The taskbar does not need Start-menu shortcuts, shell metadata or their larger icons.
    public ObservableCollection<IStartTile> Start
    {
        get
        {
            if (!_startLoaded)
            {
                _startLoaded = true;
                FillStart();
                Log.Info($"Start-menu pins loaded: {StartPins.Count()}");
            }
            return _start;
        }
    }

    /// <summary>Every pinned app in the start menu, those in folders too.</summary>
    public IEnumerable<PinnedItem> StartPins =>
        Start.SelectMany(tile => tile is PinFolder folder ? folder.Items : Enumerable.Repeat((PinnedItem)tile, 1));

    /// <summary>The pins a tile stands for, named the way the settings file names them: its own, or a folder's.</summary>
    internal static IEnumerable<string> PathsOf(IStartTile tile) =>
        tile is PinFolder folder ? folder.Items.Select(pin => pin.Path) : new[] { ((PinnedItem)tile).Path };

    /// <summary>
    /// Whether a menu that shows these pins (null: all of them) shows a tile. A folder shows, with all its apps, when
    /// any of them is among them.
    /// </summary>
    internal static bool Shows(IStartTile tile, HashSet<string>? shown) => shown == null || PathsOf(tile).Any(shown.Contains);

    public void Reload()
    {
        Fill(Taskbar, TaskbarPinPaths(Settings.Current.Taskbar.Pinned), taskbar: true);
        WorkOutAppsInBackground(Taskbar.ToArray());
        if (_startLoaded) FillStart();
        Log.Info($"Taskbar pins loaded: {Taskbar.Count}; Start-menu pins {(_startLoaded ? "refreshed" : "deferred")}");
    }

    /// <summary>Reads the start menu's pins again from the settings, leaving the taskbar's alone.</summary>
    internal void ReloadStart()
    {
        if (_startLoaded) FillStart();
        else _ = Start;
    }

    /// <summary>What the taskbar pins are: the settings' own list, or else what is pinned to the Windows taskbar.</summary>
    internal static List<string> TaskbarPinPaths(List<string>? pinned) => pinned ?? ReadWindowsTaskbarPins();

    /// <summary>
    /// Reads each pin's shortcut on a worker thread, to find which app it starts, so the bars being built next do not
    /// have to stop for it. A bar that gets to a pin first reads it itself.
    /// </summary>
    private static void WorkOutAppsInBackground(PinnedItem[] pins)
    {
        if (pins.Length == 0) return;
        try
        {
            Task.Run(() =>
            {
                foreach (var pin in pins) _ = pin.AppKeys;
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not start reading the pinned shortcuts in the background: " + ex.Message);
        }
    }

    public bool IsPinnedToStart(string? path) => FindStart(path) != null;

    public bool IsPinnedToTaskbar(string? path) => Contains(Taskbar, path);

    public void PinToStart(string path) => PinToStart(path, null, -1);

    /// <summary>
    /// Pins an app to Start: into a folder, at a place among its apps (-1: at the end), or (folder null) among the tiles,
    /// in the first free spot after the last of them. Returns the pin, or null if it could not be loaded. An app pinned
    /// already stays where it is.
    /// </summary>
    public PinnedItem? PinToStart(string path, PinFolder? folder, int index)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (FindStart(path) is { } pinned) return pinned;
        var pin = Create(path, taskbar: false);
        if (pin == null) return null;
        if (folder != null && !Start.Contains(folder)) folder = null;
        if (folder != null)
        {
            Insert(folder.Items, pin, index);
        }
        else
        {
            EnsurePlaced();
            var after = AfterLast();
            _start.Add(pin);
            pin.Spot = FreeSpot(pin.Size, after);
        }
        PersistStart();
        return pin;
    }

    /// <summary>
    /// Pins an app to Start at a spot among the tiles, the tiles in its way bumped along (see <see cref="Put"/>). Returns
    /// the pin, or null if it could not be loaded. An app pinned already stays where it is.
    /// <paramref name="shownHere"/>: the pins shown on the monitor it is pinned on, as <see cref="Shows"/> takes them.
    /// </summary>
    public PinnedItem? PinToStart(string path, TileSpot at, HashSet<string>? shownHere = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (FindStart(path) is { } pinned) return pinned;
        var pin = Create(path, taskbar: false);
        if (pin == null) return null;
        EnsurePlaced();
        _start.Add(pin);
        Put(pin, at, shownHere);
        return pin;
    }

    public void UnpinFromStart(string path)
    {
        if (FindStart(path) is not { } pin) return;
        TakeOut(pin);
        pin.Item.Dispose();
        CloseUp();
        PersistStart();
    }

    /// <summary>The start menu's pin of this app, in a folder or not.</summary>
    public PinnedItem? FindStart(string? path) => path == null
        ? null
        : StartPins.FirstOrDefault(pin => string.Equals(pin.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>The folder a pin is in; null when it is not in one.</summary>
    public PinFolder? FolderOf(PinnedItem pin) => Start.OfType<PinFolder>().FirstOrDefault(folder => folder.Items.Contains(pin));

    /// <summary>
    /// Moves a pin into a folder, or within one, to a place among its apps (-1: at the end). The place counts the apps
    /// as they are before the move, the way a drop shows it. A folder does not go in a folder; one left empty goes.
    /// </summary>
    public void MoveStart(IStartTile tile, PinFolder folder, int index)
    {
        if (tile is PinFolder || !Start.Contains(folder)) return;
        var from = ListContaining(tile);
        if (from == null) return;
        var to = folder.Items;
        int at = from.IndexOf(tile);

        if (ReferenceEquals(from, to))
        {
            if (index < 0 || index > to.Count) index = to.Count;
            if (index > at) index--;
            if (index == at) return;
            from.RemoveAt(at);
            from.Insert(index, tile);
        }
        else
        {
            // Placed first and the old folder emptied after, so the place counts the apps as the drop saw them.
            from.RemoveAt(at);
            Insert(to, tile, index);
            RemoveIfEmpty(from);
            tile.Spot = null;
            CloseUp();
        }
        PersistStart();
    }

    /// <summary>
    /// Puts a tile at a spot among the tiles, out of its folder if it is in one. The tiles in its way are bumped along to
    /// make room for it (see <see cref="Put"/>), and the columns and rows of places left empty close up.
    /// <paramref name="shownHere"/>: the pins shown on the monitor it is done on, as <see cref="Shows"/> takes them.
    /// </summary>
    public void PlaceAt(IStartTile tile, TileSpot at, HashSet<string>? shownHere = null)
    {
        var from = ListContaining(tile);
        if (from == null) return;
        EnsurePlaced();
        if (!ReferenceEquals(from, _start))
        {
            from.Remove(tile);
            RemoveIfEmpty(from);
            _start.Add(tile);
        }
        Put(tile, at, shownHere);
    }

    /// <summary>
    /// Gives tiles from before they had spots the ones a monitor shows them at, as <see cref="EnsurePlaced"/> does for the
    /// one the menu was last on: those shown there (<paramref name="shown"/>, as <see cref="Shows"/> takes it) in order,
    /// then the others after them. For the board in Settings, so a change made there lands where the board showed it.
    /// </summary>
    internal void PlaceAsShown(HashSet<string>? shown)
    {
        if (_start.All(tile => tile.Spot != null)) return;
        EnsurePlaced(tile => Shows(tile, shown));
        PersistStart();
    }

    /// <summary>To the top left of the tiles, the others making way.</summary>
    public void MoveToFront(IStartTile tile, HashSet<string>? shownHere = null) => PlaceAt(tile, default, shownHere);

    /// <summary>One pin dropped on another: a new folder holding both, where the one dropped on was.</summary>
    public PinFolder? Group(PinnedItem pin, PinnedItem onto)
    {
        if (ReferenceEquals(pin, onto) || !Start.Contains(onto) || ListContaining(pin) == null) return null;
        EnsurePlaced();
        TakeOut(pin);
        // As big as the tile it takes the place of, and in its spot, so the tiles round it stay where they are.
        var folder = new PinFolder(PinFolder.DefaultName, Array.Empty<PinnedItem>()) { Size = onto.Size, Spot = onto.Spot };
        int at = _start.IndexOf(onto);
        // Taken out and put in, not replaced: a replaced tile keeps its look, the pin's, for a moment.
        _start.RemoveAt(at);
        (onto.Spot, pin.Spot) = (null, null);
        folder.Items.Add(onto);
        folder.Items.Add(pin);
        _start.Insert(at, folder);
        CloseUp();
        PersistStart();
        return folder;
    }

    /// <summary>A new folder holding just this pin: where the pin was, or after the folder it was in.</summary>
    public PinFolder? NewFolder(PinnedItem pin)
    {
        if (ListContaining(pin) == null) return null;
        EnsurePlaced();
        var old = FolderOf(pin);
        int at = old == null ? _start.IndexOf(pin) : _start.IndexOf(old) + 1;
        var spot = old == null ? pin.Spot : old.Spot;
        TakeOut(pin);
        if (old != null && !_start.Contains(old)) at--;
        var folder = new PinFolder(PinFolder.DefaultName, new[] { pin }) { Size = old == null ? pin.Size : TileSize.Medium };
        _start.Insert(Math.Clamp(at, 0, _start.Count), folder);
        folder.Spot = old == null ? spot : FreeSpot(folder.Size, spot ?? default);
        pin.Spot = null;
        CloseUp();
        PersistStart();
        return folder;
    }

    /// <summary>Out of its folder, to the first free spot after the folder.</summary>
    public void MoveOutOfFolder(PinnedItem pin)
    {
        if (FolderOf(pin) is not { } folder) return;
        EnsurePlaced();
        var near = folder.Spot ?? default;
        folder.Items.Remove(pin);
        RemoveIfEmpty(folder.Items);
        _start.Add(pin);
        pin.Spot = FreeSpot(pin.Size, near);
        CloseUp();
        PersistStart();
    }

    /// <summary>
    /// Makes a tile, in a folder or not, or a folder's own tile, another size. Among the tiles it keeps its spot, as far
    /// as it fits in the menu, and the tiles in its way move down; one hidden on the monitor it is done on moves out of
    /// the way instead (see <see cref="OutOfTheWay"/>). <paramref name="shownHere"/>: the pins shown on that monitor,
    /// as <see cref="Shows"/> takes them.
    /// </summary>
    public void Resize(IStartTile tile, TileSize size, HashSet<string>? shownHere = null)
    {
        if (tile.Size == size || ListContaining(tile) == null) return;
        bool among = _start.Contains(tile);
        if (among) EnsurePlaced();
        tile.Size = size;
        if (among)
        {
            tile.Spot = Fit(tile.Spot ?? default, size);
            var hidden = HiddenHere(shownHere, tile);
            MakeWay(tile, hidden);
            OutOfTheWay(hidden, null);
            CloseUp();
        }
        PersistStart();
    }

    public void RenameFolder(PinFolder folder, string? name)
    {
        string old = folder.Name;
        folder.Name = name ?? "";
        if (folder.Name != old && _start.Contains(folder)) PersistStart();
    }

    /// <summary>The folder goes: its first pin takes its spot, and the others the free spots after it.</summary>
    public void Ungroup(PinFolder folder)
    {
        int at = _start.IndexOf(folder);
        if (at < 0) return;
        EnsurePlaced();
        var near = folder.Spot ?? default;
        var pins = folder.Items.ToList();
        folder.Items.Clear();
        _start.RemoveAt(at);
        for (int i = 0; i < pins.Count; i++)
        {
            _start.Insert(at + i, pins[i]);
            if (i == 0)
            {
                pins[i].Spot = Fit(near, pins[i].Size);
                MakeWay(pins[i]);
            }
            else
            {
                pins[i].Spot = FreeSpot(pins[i].Size, near);
            }
        }
        CloseUp();
        PersistStart();
    }

    /// <summary>
    /// Puts the apps in a folder in order of name; or (folder null) the start menu's own tiles, folders among them, row
    /// by row, as many places across as they take now.
    /// </summary>
    public void SortStart(PinFolder? folder)
    {
        var list = ListOf(folder);
        var sorted = list.Cast<IStartTile>().OrderBy(tile => tile.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (folder == null)
        {
            EnsurePlaced();
            int across = Math.Max((Extent().X + 1) / 2,
                sorted.Select(tile => (TileSpot.Footprint(tile.Size).Across + 1) / 2).DefaultIfEmpty(1).Max());
            // The tiles shown on the monitor the menu is on go first, so those hidden there leave no gaps between them.
            sorted = sorted.Where(tile => tile.ShownInMenu).Concat(sorted.Where(tile => !tile.ShownInMenu)).ToList();
            var spots = TileGrid.Place(sorted.Select(tile => tile.Size).ToList(), across).Select(TileGrid.ShownSpot).ToList();
            if (sorted.Select((tile, i) => tile.Spot == spots[i]).All(same => same)) return;
            for (int i = 0; i < sorted.Count; i++) sorted[i].Spot = spots[i];
            CloseUp();
            PersistStart();
            return;
        }
        if (sorted.SequenceEqual(list.Cast<IStartTile>())) return;
        for (int i = 0; i < sorted.Count; i++)
        {
            int at = list.IndexOf(sorted[i]);
            if (at != i)
            {
                list.RemoveAt(at);
                list.Insert(i, sorted[i]);
            }
        }
        PersistStart();
    }

    // ------------------------------------------------------------------ the tiles' spots

    /// <summary>
    /// How many medium tiles fit across the start menu at its widest, as the menu last found: tiles are put no further
    /// right than that.
    /// </summary>
    internal int Columns { get; set; } = 4;

    /// <summary>
    /// How many rows of tiles the start menu shows at its tallest without scrolling, as the menu last found: the board of
    /// tiles on the settings page shows that many at least.
    /// </summary>
    internal int Rows { get; set; } = 5;

    private IEnumerable<IStartTile> Placed() => _start.Where(tile => tile.Spot != null);

    /// <summary>
    /// Gives each of the tiles a spot. Tiles from before they had spots get the ones they are shown at, going in order:
    /// those shown on the monitor the menu was last on, so nothing there moves, then the ones hidden there after them.
    /// A tile without one among placed tiles gets the first free spot after the last of them.
    /// </summary>
    private void EnsurePlaced(Func<IStartTile, bool>? shownHere = null)
    {
        var tiles = _start.ToList();
        if (tiles.All(tile => tile.Spot != null)) return;
        if (tiles.All(tile => tile.Spot == null))
        {
            var shown = tiles.Where(shownHere ?? (tile => tile.ShownInMenu)).ToList();
            var places = TileGrid.Place(shown.Select(tile => tile.Size).ToList(), Math.Max(2, Columns));
            for (int i = 0; i < shown.Count; i++) shown[i].Spot = TileGrid.ShownSpot(places[i]);
        }
        foreach (var tile in tiles.Where(tile => tile.Spot == null)) tile.Spot = FreeSpot(tile.Size, AfterLast());
    }

    /// <summary>
    /// Puts a tile among the tiles at a spot and keeps the change. A tile in its way is bumped along to the next place,
    /// in the order the tiles are read, row by row, and one it lands on is bumped in turn, until one finds an empty place:
    /// back toward where the tile came from, or on toward the end. The way that needs fewer rows, then moves fewer tiles,
    /// is taken. They wrap within as many places across as the tiles take now, so the pins only widen when the tile put
    /// there reaches further right.
    /// <para>A tile hidden on the monitor this is done on (<paramref name="shownHere"/>: the pins shown there, as
    /// <see cref="Shows"/> takes them) is not in the way: the others are bumped as if it were not among them, and it
    /// moves out of the way of any that covers it then (see <see cref="OutOfTheWay"/>).</para>
    /// </summary>
    private void Put(IStartTile tile, TileSpot at, HashSet<string>? shownHere = null)
    {
        var from = tile.Spot;
        int wide = Math.Min(Columns * 2, (Extent().X + 1) / 2 * 2);
        tile.Spot = Fit(at, tile.Size);
        var hidden = HiddenHere(shownHere, tile);
        BumpAlong(tile, from, Math.Max(wide, tile.Spot.Value.X + TileSpot.Footprint(tile.Size).Across), hidden);
        OutOfTheWay(hidden, from);
        CloseUp();
        PersistStart();
    }

    /// <summary>
    /// The tiles, other than <paramref name="but"/>, hidden on the monitor a change is made on, given the pins shown
    /// there (as <see cref="Shows"/> takes them): none where every tile shows. Each keeps its place on the grid every
    /// monitor shares, and there that place looks empty, so nothing done there treats it as in the way.
    /// </summary>
    private List<IStartTile> HiddenHere(HashSet<string>? shownHere, IStartTile but) => shownHere == null
        ? new List<IStartTile>()
        : Placed().Where(tile => !ReferenceEquals(tile, but) && !Shows(tile, shownHere)).ToList();

    /// <summary>
    /// Gives another spot to each of the tiles <paramref name="hidden"/> on the monitor a change was made on that
    /// another tile covers now: the one the moved tile left (<paramref name="left"/>; null for none), where it fits
    /// with nothing in its way, or else the first free one after its own. On the monitors that show it, it has moved
    /// there.
    /// </summary>
    private void OutOfTheWay(List<IStartTile> hidden, TileSpot? left)
    {
        foreach (var tile in hidden.OrderBy(tile => tile.Spot!.Value.Y).ThenBy(tile => tile.Spot!.Value.X).ToList())
        {
            var spot = tile.Spot!.Value;
            var others = Placed().Where(other => !ReferenceEquals(other, tile)).ToList();
            if (!others.Any(other => Overlap(spot, tile.Size, other))) continue;
            // Taken from among the tiles while a spot is looked for, so its own does not count as taken.
            tile.Spot = null;
            tile.Spot = left is { } free && Fit(free, tile.Size) is var there && !others.Any(other => Overlap(there, tile.Size, other))
                ? there
                : FreeSpot(tile.Size, spot);
        }
    }

    /// <summary>
    /// Moves the tiles that <paramref name="put"/> covers, and those they then cover, along the rows (see
    /// <see cref="Put"/>). <paramref name="from"/> is where it was before; null for one that was not among the tiles.
    /// The tiles <paramref name="hidden"/> on the monitor it is done on stay, and are not in the way.
    /// </summary>
    private void BumpAlong(IStartTile put, TileSpot? from, int wide, List<IStartTile> hidden)
    {
        var spot = put.Spot!.Value;
        var others = Placed().Where(tile => !ReferenceEquals(tile, put) && !hidden.Contains(tile)).ToList();
        if (!others.Any(other => Overlap(spot, put.Size, other))) return;

        var on = Bumped(put, others, wide, back: false)!;
        var back = Bumped(put, others, wide, back: true);
        var take = on;
        if (back != null)
        {
            var (onRows, onMoved) = Cost(on);
            var (backRows, backMoved) = Cost(back);
            // On a tie, the tiles move toward the place the tile left.
            bool cameFromBefore = from is { } was && (was.Y < spot.Y || (was.Y == spot.Y && was.X < spot.X));
            if (backRows < onRows || (backRows == onRows
                    && (backMoved < onMoved || (backMoved == onMoved && cameFromBefore))))
            {
                take = back;
            }
        }
        foreach (var (tile, at) in take) tile.Spot = at;

        (int Rows, int Moved) Cost(Dictionary<IStartTile, TileSpot> spots) => (
            TileSpot.PlacesOf(spots.Select(pair => (pair.Value, pair.Key.Size)).Append((spot, put.Size))).Rows.Length,
            spots.Count(pair => pair.Key.Spot != pair.Value));
    }

    /// <summary>
    /// Where <paramref name="others"/> go with <paramref name="put"/> where it is now: each, in the order they are read
    /// (<paramref name="back"/>: the other way), stays unless it covers one settled already, and then goes to the first
    /// spot after it that covers none (<paramref name="back"/>: the last one before it). Null when going back runs out of
    /// spots before the top left.
    /// </summary>
    private static Dictionary<IStartTile, TileSpot>? Bumped(IStartTile put, List<IStartTile> others, int wide, bool back)
    {
        var settled = new List<(TileSpot Spot, TileSize Size)> { (put.Spot!.Value, put.Size) };
        var spots = new Dictionary<IStartTile, TileSpot>();
        var order = others.OrderBy(tile => tile.Spot!.Value.Y).ThenBy(tile => tile.Spot!.Value.X).ToList();
        if (back) order.Reverse();
        foreach (var tile in order)
        {
            var spot = tile.Spot!.Value;
            if (settled.Any(other => Overlap(spot, tile.Size, other.Spot, other.Size)))
            {
                if (NextFree(spot, tile.Size, Math.Max(wide, TileSpot.Footprint(tile.Size).Across), back, settled)
                    is not { } free)
                {
                    return null;
                }
                spot = free;
            }
            settled.Add((spot, tile.Size));
            spots[tile] = spot;
        }
        return spots;
    }

    /// <summary>
    /// The first spot after <paramref name="from"/>, row by row within <paramref name="wide"/> halves of a place across,
    /// where a tile of this size covers none of <paramref name="taken"/>; <paramref name="back"/>: the last one before it,
    /// or null when there is none.
    /// </summary>
    private static TileSpot? NextFree(TileSpot from, TileSize size, int wide, bool back,
        List<(TileSpot Spot, TileSize Size)> taken)
    {
        int step = size == TileSize.Small ? 1 : 2;
        // The furthest right a tile of this size starts.
        int last = (wide - TileSpot.Footprint(size).Across) / step * step;
        int x = from.X / step * step, y = from.Y / step * step;
        if (back && x > last) x = last + step;
        while (true)
        {
            x += back ? -step : step;
            if (x > last) (x, y) = (0, y + step);
            else if (x < 0) (x, y) = (last, y - step);
            if (y < 0) return null;
            var spot = new TileSpot(x, y);
            if (!taken.Any(other => Overlap(spot, size, other.Spot, other.Size))) return spot;
        }
    }

    /// <summary>
    /// A spot a tile of this size can be put at: at a whole place if it is not small, and no further right than the menu
    /// goes.
    /// </summary>
    private TileSpot Fit(TileSpot spot, TileSize size)
    {
        spot = spot.For(size);
        int most = Math.Max(0, Columns * 2 - TileSpot.Footprint(size).Across);
        return spot.X <= most ? spot : new TileSpot(most, spot.Y).For(size);
    }

    /// <summary>How far across and down the tiles reach, in halves of a place.</summary>
    private TileSpot Extent()
    {
        int x = 0, y = 0;
        foreach (var tile in Placed())
        {
            var (across, down) = TileSpot.Footprint(tile.Size);
            x = Math.Max(x, tile.Spot!.Value.X + across);
            y = Math.Max(y, tile.Spot!.Value.Y + down);
        }
        return new TileSpot(x, y);
    }

    /// <summary>The spot just after the last tile, row by row; the top left with none.</summary>
    private TileSpot AfterLast()
    {
        var last = Placed().OrderBy(tile => tile.Spot!.Value.Y).ThenBy(tile => tile.Spot!.Value.X).LastOrDefault();
        return last?.Spot is { } spot ? new TileSpot(spot.X + TileSpot.Footprint(last.Size).Across, spot.Y) : default;
    }

    /// <summary>
    /// The first spot, row by row from <paramref name="from"/>, where a tile of this size covers no other: within as many
    /// places across as the tiles take now, or as the tile needs, but no more than fit in the menu.
    /// </summary>
    private TileSpot FreeSpot(TileSize size, TileSpot from)
    {
        int across = TileSpot.Footprint(size).Across;
        int step = size == TileSize.Small ? 1 : 2;
        int wide = Math.Max(across, Math.Min(Columns * 2, (Extent().X + 1) / 2 * 2));
        var tiles = Placed().ToList();
        int x = Math.Max(0, from.X);
        for (int y = Math.Max(0, from.Y) / step * step; ; y += step, x = 0)
        {
            for (x = (x + step - 1) / step * step; x + across <= wide; x += step)
            {
                var spot = new TileSpot(x, y);
                if (!tiles.Any(other => Overlap(spot, size, other))) return spot;
            }
        }
    }

    private static bool Overlap(TileSpot spot, TileSize size, IStartTile other) =>
        other.Spot is { } at && Overlap(spot, size, at, other.Size);

    private static bool Overlap(TileSpot spot, TileSize size, TileSpot at, TileSize otherSize)
    {
        var (across, down) = TileSpot.Footprint(size);
        var (otherAcross, otherDown) = TileSpot.Footprint(otherSize);
        return spot.X < at.X + otherAcross && at.X < spot.X + across && spot.Y < at.Y + otherDown && at.Y < spot.Y + down;
    }

    /// <summary>
    /// Moves each tile that covers another down below it, row by row from the top. <paramref name="keep"/> stays where it
    /// is, and the others make way for it. For a tile made bigger, or a folder's apps let out, where it is. The tiles
    /// <paramref name="hidden"/> on the monitor it is done on stay, and are not in the way.
    /// </summary>
    private void MakeWay(IStartTile? keep, List<IStartTile>? hidden = null)
    {
        var settled = new List<IStartTile>();
        if (keep?.Spot != null) settled.Add(keep);
        foreach (var tile in Placed().Where(tile => !ReferenceEquals(tile, keep) && hidden?.Contains(tile) != true)
                     .OrderBy(tile => tile.Spot!.Value.Y).ThenBy(tile => tile.Spot!.Value.X).ToList())
        {
            while (settled.FirstOrDefault(other => Overlap(tile.Spot!.Value, tile.Size, other)) is { } under)
            {
                int below = under.Spot!.Value.Y + TileSpot.Footprint(under.Size).Down;
                tile.Spot = new TileSpot(tile.Spot!.Value.X, tile.Size == TileSize.Small ? below : (below + 1) / 2 * 2);
            }
            settled.Add(tile);
        }
    }

    /// <summary>Closes up the columns and rows of places that no tile is in, so the tiles take no more room than they fill.</summary>
    private void CloseUp()
    {
        var tiles = Placed().ToList();
        var (columns, rows) = TileSpot.PlacesOf(tiles.Select(tile => (tile.Spot!.Value, tile.Size)));
        foreach (var tile in tiles)
        {
            var spot = tile.Spot!.Value;
            tile.Spot = new TileSpot(Array.IndexOf(columns, spot.X / 2) * 2 + spot.X % 2,
                Array.IndexOf(rows, spot.Y / 2) * 2 + spot.Y % 2);
        }
    }

    /// <summary>Puts the tiles in the order they are read in, row by row, so the settings list them so.</summary>
    private void InReadingOrder()
    {
        if (!Placed().Any()) return;
        var order = _start.OrderBy(tile => tile.Spot?.Y ?? int.MaxValue).ThenBy(tile => tile.Spot?.X ?? int.MaxValue).ToList();
        for (int i = 0; i < order.Count; i++)
        {
            int at = _start.IndexOf(order[i]);
            if (at != i) _start.Move(at, i);
        }
    }

    /// <summary>A spot kept in the settings, as a tile of this size can sit at it; null for none, or one that makes no sense.</summary>
    private static TileSpot? SpotOf(TilePlace? place, TileSize size) =>
        place is { Column: >= 0 and <= 1000, Row: >= 0 and <= 10000 }
            ? new TileSpot((int)Math.Round(place.Column * 2), (int)Math.Round(place.Row * 2)).For(size)
            : null;

    private static TilePlace? PlaceOf(TileSpot? spot) =>
        spot is { } at ? new TilePlace { Column = at.X / 2.0, Row = at.Y / 2.0 } : null;

    // ------------------------------------------------------------------ the taskbar's pins

    public void PinToTaskbar(string path) => Add(Taskbar, path);

    /// <summary>
    /// Moves a taskbar pin to just before or just after another one, the way a drag along a bar puts it. Like pinning,
    /// the first move makes the list ClearStart's own. False when nothing moved.
    /// </summary>
    public bool MoveOnTaskbar(PinnedItem pin, PinnedItem beside, bool after)
    {
        int from = Taskbar.IndexOf(pin);
        int at = Taskbar.IndexOf(beside);
        if (from < 0 || at < 0 || ReferenceEquals(pin, beside)) return false;
        int to = after ? at + 1 : at;
        // Counted as the list is before the move: taking the pin out first shifts everything after it back by one.
        if (to > from) to--;
        if (to == from) return false;
        Taskbar.Move(from, to);
        Persist(Taskbar);
        return true;
    }

    public void UnpinFromTaskbar(string path) => Remove(Taskbar, path);

    private static string WindowsPinFolder(string leaf) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned", leaf);

    private static List<string> ReadWindowsPins(string leaf)
    {
        try
        {
            string folder = WindowsPinFolder(leaf);
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "*.lnk")
                .OrderBy(file => Path.GetFileName(file), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read the Windows pinned items: " + ex.Message);
            return new List<string>();
        }
    }

    /// <summary>
    /// The apps pinned to the Windows taskbar, in its order and with the Store apps among them; or, when Windows' list
    /// cannot be read, the shortcuts in its pinned folder, by name.
    /// </summary>
    private static List<string> ReadWindowsTaskbarPins()
    {
        var pins = WindowsTaskbarPins.Read();
        return pins.Count > 0 ? pins : ReadWindowsPins("TaskBar");
    }

    /// <summary>
    /// Pins each app on the Windows taskbar that is not pinned here yet, after the others and in Windows' order.
    /// Returns how many it pinned.
    /// </summary>
    public int BringOverWindowsPins() => BringOver(ReadWindowsTaskbarPins());

    /// <summary>
    /// Pins these to the taskbar after the others, leaving out each one that is there already: by the same path, or as
    /// the same program under the same name, as Windows' own shortcut to an app pinned here from the app list is. Web
    /// apps share one program, but each has a name of its own, so each still comes over.
    /// </summary>
    internal int BringOver(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || Contains(Taskbar, path)) continue;
            var pin = Create(path, taskbar: true);
            if (pin == null) continue;
            if (Taskbar.Any(other => SameApp(other, pin)))
            {
                pin.Item.Dispose();
                continue;
            }
            Taskbar.Add(pin);
            added++;
        }
        if (added > 0) Persist(Taskbar);
        return added;
    }

    /// <summary>
    /// Pins these to Start after the other tiles, in their order, leaving out each one that is pinned there already: by
    /// the same path, or as the same program under the same name (see <see cref="BringOver"/>). They are the apps pinned
    /// to Windows' own Start menu, which are pinned on no monitor in particular: with the pinned apps chosen for each
    /// monitor, a monitor with a choice of its own shows them too. Returns the pins it made.
    /// </summary>
    internal IReadOnlyList<PinnedItem> BringOverToStart(IEnumerable<string> paths)
    {
        var added = new List<PinnedItem>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || FindStart(path) != null) continue;
            var pin = Create(path, taskbar: false);
            if (pin == null) continue;
            if (StartPins.Any(other => SameApp(other, pin)))
            {
                pin.Item.Dispose();
                continue;
            }
            if (added.Count == 0) EnsurePlaced();
            var after = AfterLast();
            _start.Add(pin);
            pin.Spot = FreeSpot(pin.Size, after);
            added.Add(pin);
        }
        if (added.Count == 0) return added;
        if (Settings.Current.StartMenu.PinsPerMonitor)
            Settings.Current.Taskbar.ShowStartPinsEverywhere(added.Select(pin => pin.Path).ToList());
        PersistStart();
        return added;
    }

    private static bool SameApp(PinnedItem one, PinnedItem other) =>
        string.Equals(one.Name, other.Name, StringComparison.CurrentCultureIgnoreCase) &&
        one.AppKeys.Intersect(other.AppKeys, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>
    /// The start menu's tiles from the settings. Every pin is in the plain list, a folder's pins together where the
    /// folder is, so a ClearStart without folders still shows them all; the folders only say which go together. A pin
    /// that is not in the plain list any more is not in a folder either.
    /// </summary>
    private void FillStart()
    {
        var settings = Settings.Current.StartMenu;
        var paths = settings.Pinned ?? ReadWindowsPins("StartMenu");
        var pinned = new HashSet<string>(paths.Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.OrdinalIgnoreCase);
        // A monitor's list edited by hand may name only some of a folder's apps. The folder shows whole, so all of them
        // are listed before a change takes out the one that named it.
        if (settings.Pinned != null)
        {
            Settings.Current.Taskbar.FitStartPins(paths.Where(path => !string.IsNullOrWhiteSpace(path)).ToList(),
                (settings.PinFolders ?? new List<PinFolderEntry>()).Select(entry => entry.Items));
        }

        // Which folder each pin is in. One listed in two stays in the first.
        var folderOf = new Dictionary<string, PinFolderEntry>(StringComparer.OrdinalIgnoreCase);
        if (settings.Pinned != null)
        {
            foreach (var entry in settings.PinFolders ?? new List<PinFolderEntry>())
            {
                foreach (string path in entry.Items) folderOf.TryAdd(path, entry);
            }
        }

        foreach (var tile in _start.ToList())
        {
            foreach (var pin in tile is PinFolder folder ? folder.Items.ToList() : new List<PinnedItem> { (PinnedItem)tile })
            {
                pin.Item.Dispose();
            }
        }
        _start.Clear();

        var sizes = new Dictionary<string, TileSize>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, TilePlace?>? places = null;
        if (settings.Pinned != null)
        {
            foreach (var (path, size) in settings.TileSizes ?? new Dictionary<string, TileSize>()) sizes.TryAdd(path, size);
            foreach (var (path, place) in settings.TilePlaces ?? new Dictionary<string, TilePlace?>())
            {
                (places ??= new Dictionary<string, TilePlace?>(StringComparer.OrdinalIgnoreCase)).TryAdd(path, place);
            }
        }
        PinnedItem? Pin(string path)
        {
            var pin = Create(path, taskbar: false);
            if (pin != null) pin.Size = sizes.GetValueOrDefault(path);
            return pin;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || seen.Contains(path)) continue;
            if (folderOf.TryGetValue(path, out var entry))
            {
                // The folder goes where the first of its pins is, with all of them in it.
                var items = entry.Items
                    .Where(item => pinned.Contains(item) && ReferenceEquals(folderOf[item], entry) && seen.Add(item))
                    .Select(Pin)
                    .OfType<PinnedItem>()
                    .ToList();
                if (items.Count > 0)
                {
                    _start.Add(new PinFolder(entry.Name, items) { Size = entry.Size, Spot = SpotOf(entry.Place, entry.Size) });
                }
                continue;
            }

            seen.Add(path);
            if (Pin(path) is { } pin)
            {
                pin.Spot = SpotOf(places?.GetValueOrDefault(path), pin.Size);
                _start.Add(pin);
            }
        }

        // Tiles kept with spots: any on another, as a file edited by hand may have them, move down below it, any
        // without one go after the last, and the rows and columns left empty close up.
        if (Placed().Any())
        {
            MakeWay(null);
            EnsurePlaced();
            CloseUp();
            InReadingOrder();
        }
    }

    private IList ListOf(PinFolder? folder) => folder == null ? Start : folder.Items;

    /// <summary>The list a tile is in: the start menu's own, or a folder's. Null when it is in neither.</summary>
    private IList? ListContaining(IStartTile tile)
    {
        if (Start.Contains(tile)) return _start;
        return tile is PinnedItem pin ? FolderOf(pin)?.Items : null;
    }

    private static void Insert(IList list, object item, int index) =>
        list.Insert(index < 0 || index > list.Count ? list.Count : index, item);

    /// <summary>Takes a pin out of the tiles or its folder; a folder left empty goes.</summary>
    private void TakeOut(PinnedItem pin)
    {
        if (ListContaining(pin) is not { } list) return;
        list.Remove(pin);
        RemoveIfEmpty(list);
    }

    private void RemoveIfEmpty(IList list)
    {
        if (list.Count == 0 && _start.OfType<PinFolder>().FirstOrDefault(folder => ReferenceEquals(folder.Items, list)) is { } empty)
        {
            _start.Remove(empty);
        }
    }

    private void PersistStart()
    {
        InReadingOrder();
        var paths = new List<string>();
        var folders = new List<PinFolderEntry>();
        var sizes = new Dictionary<string, TileSize>(StringComparer.OrdinalIgnoreCase);
        var places = new Dictionary<string, TilePlace?>(StringComparer.OrdinalIgnoreCase);
        foreach (var tile in _start)
        {
            if (tile is PinFolder folder)
            {
                var items = folder.Items.Select(pin => pin.Path).ToList();
                paths.AddRange(items);
                folders.Add(new PinFolderEntry { Name = folder.Name, Items = items, Size = folder.Size, Place = PlaceOf(folder.Spot) });
                foreach (var pin in folder.Items.Where(pin => pin.Size != TileSize.Medium)) sizes.TryAdd(pin.Path, pin.Size);
            }
            else if (tile is PinnedItem pin)
            {
                paths.Add(pin.Path);
                if (pin.Size != TileSize.Medium) sizes.TryAdd(pin.Path, pin.Size);
                if (pin.Spot != null) places.TryAdd(pin.Path, PlaceOf(pin.Spot));
            }
        }
        Settings.Current.StartMenu.Pinned = paths;
        Settings.Current.StartMenu.PinFolders = folders.Count > 0 ? folders : null;
        Settings.Current.StartMenu.TileSizes = sizes.Count > 0 ? sizes : null;
        Settings.Current.StartMenu.TilePlaces = places.Count > 0 ? places : null;
        Settings.Current.Taskbar.FitStartPins(paths, folders.Select(folder => folder.Items));
        if (Saves) Settings.Save();
        StartChanged?.Invoke();
    }

    private static void Fill(ObservableCollection<PinnedItem> target, IEnumerable<string> paths, bool taskbar = false)
    {
        var old = target.ToList();
        target.Clear();
        foreach (var item in old)
        {
            item.Item.Dispose();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !seen.Add(path)) continue;
            var item = Create(path, taskbar);
            if (item != null) target.Add(item);
        }
    }

    private static PinnedItem? Create(string path, bool taskbar)
    {
        try
        {
            var item = new ShellItem(path);
            if (item.Loaded)
            {
                if (taskbar)
                {
                    // The icon is read on another thread, and the first thing that thread needs is this item's id
                    // list. Windows runs that call on this thread, so asked for there it waits until this thread is
                    // free: at start-up, until the bars are up and docked. Asked for here, the library keeps it and
                    // the other thread needs nothing from this one.
                    _ = item.AbsolutePidl;
                    // Prioritize the one size taskbar buttons use. Start tiles request their own size on demand.
                    _ = item.LargeIcon;
                }
                return new PinnedItem(path, item);
            }

            item.Dispose();
            Log.Warn($"Pinned item not found, skipping: {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Pinned item could not be loaded ({path}): {ex.Message}");
        }
        return null;
    }

    private static bool Contains(ObservableCollection<PinnedItem> list, string? path) =>
        path != null && list.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));

    private void Add(ObservableCollection<PinnedItem> list, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Contains(list, path)) return;
        var item = Create(path, ReferenceEquals(list, Taskbar));
        if (item == null) return;
        list.Add(item);
        Persist(list);
    }

    private void Remove(ObservableCollection<PinnedItem> list, string path)
    {
        var item = list.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;
        list.Remove(item);
        item.Item.Dispose();
        Persist(list);
    }

    private void Persist(ObservableCollection<PinnedItem> list)
    {
        Settings.Current.Taskbar.Pinned = list.Select(p => p.Path).ToList();
        if (Saves) Settings.Save();
    }
}
