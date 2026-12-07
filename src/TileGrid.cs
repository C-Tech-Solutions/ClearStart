using System.Windows;
using System.Windows.Controls;

namespace ClearStart;

/// <summary>
/// Where a start menu tile sits on the grid of pinned tiles, counted in halves of a medium tile's place: across from the
/// left and down from the top. A small tile can sit at any half; bigger ones sit at whole places, at even numbers.
/// </summary>
public readonly record struct TileSpot(int X, int Y)
{
    /// <summary>How many halves of a medium tile's place a tile of this size takes, across and down.</summary>
    public static (int Across, int Down) Footprint(TileSize size) => size switch
    {
        TileSize.Small => (1, 1),
        TileSize.Wide => (4, 2),
        TileSize.Large => (4, 4),
        _ => (2, 2),
    };

    /// <summary>
    /// This spot made one a tile of <paramref name="size"/> can sit at: no further left or up than the grid goes, and
    /// at a whole place, rounded down, for one bigger than small.
    /// </summary>
    public TileSpot For(TileSize size)
    {
        int x = Math.Max(0, X), y = Math.Max(0, Y);
        return size == TileSize.Small ? new(x, y) : new(x / 2 * 2, y / 2 * 2);
    }

    /// <summary>The columns and rows of places that tiles at these spots are in, each in order.</summary>
    internal static (int[] Columns, int[] Rows) PlacesOf(IEnumerable<(TileSpot Spot, TileSize Size)> tiles)
    {
        var columns = new SortedSet<int>();
        var rows = new SortedSet<int>();
        foreach (var (spot, size) in tiles)
        {
            var (across, down) = Footprint(size);
            for (int c = spot.X / 2; c <= (spot.X + across - 1) / 2; c++) columns.Add(c);
            for (int r = spot.Y / 2; r <= (spot.Y + down - 1) / 2; r++) rows.Add(r);
        }
        return (columns.ToArray(), rows.ToArray());
    }
}

/// <summary>
/// Lays the start menu's pinned tiles out on a grid of medium tiles' places. A wide tile takes two places side by side,
/// a large one two by two, and a small one a quarter of one.
/// <para>A tile with a <see cref="SpotProperty"/> goes there, less the columns and rows of places that no tile shown
/// here is in, so a tile not shown on this monitor leaves no gap. Tiles without one, in a folder or from before tiles
/// had spots, go in order, row by row: each in the first place at or after the one before it that it fits in, small
/// ones four to a place. With every tile medium and none placed, this is the same as a wrap panel.</para>
/// A placed tile that does not fit where it is put, further right than the grid goes as it is, goes in order with those
/// without one; where only one medium tile fits across, wide and large tiles are drawn medium.
/// <see cref="ShownProperty"/> tells each tile the size it is drawn at.
/// </summary>
public sealed class TileGrid : Panel
{
    /// <summary>A medium tile's place, its margin included.</summary>
    public const double CellWidth = 100, CellHeight = 92;

    /// <summary>Half of a medium tile's place, which <see cref="TileSpot"/> counts in.</summary>
    public const double HalfWidth = CellWidth / 2, HalfHeight = CellHeight / 2;

    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(TileSize), typeof(TileGrid),
        new FrameworkPropertyMetadata(TileSize.Medium,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static TileSize GetSize(UIElement element) => (TileSize)element.GetValue(SizeProperty);

    public static void SetSize(UIElement element, TileSize value) => element.SetValue(SizeProperty, value);

    /// <summary>Where a tile sits on the grid; null for one that goes in order after the ones before it.</summary>
    public static readonly DependencyProperty SpotProperty = DependencyProperty.RegisterAttached(
        "Spot", typeof(TileSpot?), typeof(TileGrid),
        new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static TileSpot? GetSpot(UIElement element) => (TileSpot?)element.GetValue(SpotProperty);

    public static void SetSpot(UIElement element, TileSpot? value) => element.SetValue(SpotProperty, value);

    /// <summary>The size a tile is drawn at, set by the grid: its own, or medium where it does not fit across.</summary>
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(TileSize), typeof(TileGrid), new FrameworkPropertyMetadata(TileSize.Medium));

    public static TileSize GetShown(UIElement element) => (TileSize)element.GetValue(ShownProperty);

    /// <summary>How many medium tiles fit across, as last measured.</summary>
    internal int Columns { get; private set; } = 4;

    /// <summary>
    /// How many medium tiles' places across the shown tiles reach, as last measured, with the spare column while there
    /// is one; 0 with none shown.
    /// </summary>
    internal int UsedColumns { get; private set; }

    /// <summary>How many rows of places down the shown tiles reach, as last measured, with the spare row while there is one.</summary>
    internal int UsedRows { get; private set; }

    private bool _spareColumn, _spareRow;

    /// <summary>
    /// One empty column of places more after the tiles, to drop a tile in: while a tile is dragged near their right.
    /// </summary>
    internal bool SpareColumn
    {
        get => _spareColumn;
        set
        {
            if (_spareColumn == value) return;
            _spareColumn = value;
            InvalidateMeasure();
        }
    }

    /// <summary>One empty row of places more under the tiles, to drop a tile in: while a tile is dragged near their bottom.</summary>
    internal bool SpareRow
    {
        get => _spareRow;
        set
        {
            if (_spareRow == value) return;
            _spareRow = value;
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// Raised, bubbling, when a measure finds the tiles taking more or less room across or down than before, or a tile
    /// not where it is put, or drawn smaller than its size, where none was, or the other way round: a tile made wide
    /// where only one fits across, or put further right than the grid goes as it is.
    /// </summary>
    public static readonly RoutedEvent ExtentChangedEvent = EventManager.RegisterRoutedEvent(
        "ExtentChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TileGrid));

    private Size _extent;

    private bool _squeezed;

    // The columns and rows of places that the shown tiles' spots name, in order: the grid's column i is _columns[i].
    private int[] _columns = Array.Empty<int>(), _rows = Array.Empty<int>();

    // Where each tile was put at the last arrange.
    private Rect[] _arranged = Array.Empty<Rect>();

    protected override Size MeasureOverride(Size available)
    {
        var (places, misplaced) = Places(available.Width);
        bool drawnSmaller = false;
        for (int i = 0; i < places.Length; i++)
        {
            var child = InternalChildren[i];
            if (child.Visibility == Visibility.Collapsed) continue;
            var drawn = DrawnIn(places[i], GetSize(child));
            child.SetValue(ShownProperty, drawn);
            drawnSmaller |= drawn != GetSize(child);
        }
        var extent = new Size();
        for (int i = 0; i < places.Length; i++)
        {
            InternalChildren[i].Measure(places[i].Size);
            extent.Width = Math.Max(extent.Width, places[i].Right);
            extent.Height = Math.Max(extent.Height, places[i].Bottom);
        }
        UsedColumns = (int)Math.Ceiling(extent.Width / CellWidth - 0.001);
        UsedRows = (int)Math.Ceiling(extent.Height / CellHeight - 0.001);
        if (SpareColumn && UsedColumns > 0) extent.Width = ++UsedColumns * CellWidth;
        if (SpareRow && UsedRows > 0) extent.Height = ++UsedRows * CellHeight;
        bool squeezed = drawnSmaller || misplaced;
        if (extent != _extent || squeezed != _squeezed)
        {
            (_extent, _squeezed) = (extent, squeezed);
            RaiseEvent(new RoutedEventArgs(ExtentChangedEvent, this));
        }
        return extent;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (places, _) = Places(final.Width);
        for (int i = 0; i < places.Length; i++) InternalChildren[i].Arrange(places[i]);
        _arranged = places;
        return final;
    }

    /// <summary>The size a tile laid in <paramref name="place"/> is drawn at: medium where its own does not fit there.</summary>
    private static TileSize DrawnIn(Rect place, TileSize size) =>
        size is TileSize.Wide or TileSize.Large && place.Width < CellWidth * 1.5 ? TileSize.Medium : size;

    /// <summary>
    /// Where each tile goes, and whether any tile with a spot could not go there: one further right than the grid goes
    /// as it is, or on another.
    /// </summary>
    private (Rect[] Places, bool Misplaced) Places(double width)
    {
        // As many medium tiles across as fit; unbounded, as many as a wrap panel would put in a row of four.
        Columns = double.IsInfinity(width) || double.IsNaN(width) ? 4 : Math.Max(1, (int)(width / CellWidth));
        var places = new Rect[InternalChildren.Count];
        // A tile the start menu does not show on this monitor takes no room.
        var shown = Enumerable.Range(0, InternalChildren.Count)
            .Where(i => InternalChildren[i].Visibility != Visibility.Collapsed).ToList();

        // The placed tiles, less the columns and rows of places that none of them is in.
        var placed = shown.Where(i => GetSpot(InternalChildren[i]) != null).ToList();
        (_columns, _rows) = TileSpot.PlacesOf(placed.Select(i => (SpotOf(i).Spot, GetSize(InternalChildren[i]))));
        var columnOf = _columns.Select((column, at) => (column, at)).ToDictionary(pair => pair.column, pair => pair.at);
        var rowOf = _rows.Select((row, at) => (row, at)).ToDictionary(pair => pair.row, pair => pair.at);

        var halves = new List<bool[]>();
        var left = new HashSet<int>(shown.Except(placed));
        bool misplaced = false;
        foreach (int i in placed.OrderBy(i => SpotOf(i).Spot.Y).ThenBy(i => SpotOf(i).Spot.X))
        {
            var (spot, across, down) = SpotOf(i);
            var at = new TileSpot(columnOf[spot.X / 2] * 2 + spot.X % 2, rowOf[spot.Y / 2] * 2 + spot.Y % 2);
            if (at.X + across > Columns * 2 || !Free(halves, at.Y, at.X, across, down, Columns * 2))
            {
                left.Add(i);
                misplaced = true;
                continue;
            }
            Take(halves, at.Y, at.X, across, down);
            places[i] = new Rect(at.X * HalfWidth, at.Y * HalfHeight, across * HalfWidth, down * HalfHeight);
        }

        // The others, in their order, round the placed ones: a place with any of a placed tile in it is taken.
        var rest = shown.Where(left.Contains).ToList();
        if (rest.Count > 0)
        {
            var taken = new List<bool[]>();
            for (int r = 0; r < halves.Count; r++)
            {
                for (int c = 0; c < Columns * 2; c++)
                {
                    if (!halves[r][c]) continue;
                    while (taken.Count <= r / 2) taken.Add(new bool[Columns]);
                    taken[r / 2][c / 2] = true;
                }
            }
            var laid = Place(rest.Select(i => GetSize(InternalChildren[i])).ToList(), Columns, taken);
            for (int k = 0; k < rest.Count; k++) places[rest[k]] = laid[k];
        }
        return (places, misplaced);

        (TileSpot Spot, int Across, int Down) SpotOf(int i)
        {
            var child = InternalChildren[i];
            var size = GetSize(child);
            var (across, down) = TileSpot.Footprint(size);
            return (GetSpot(child)!.Value.For(size), across, down);
        }
    }

    /// <summary>
    /// The spot on the whole grid, shown tiles or not, of a spot on this one: the columns and rows of places that only
    /// tiles not shown here are in are counted back in. Past the tiles, it is as far past the last of them.
    /// <paramref name="first"/>: where such columns or rows come just before the spot, the first of them, for a tile
    /// shown here again, which may be the one in them.
    /// </summary>
    internal TileSpot WholeSpot(TileSpot shown, bool first = false) =>
        new(Whole(_columns, shown.X, first), Whole(_rows, shown.Y, first));

    /// <summary>
    /// How many columns of places on this grid are in the first <paramref name="whole"/> columns of the whole grid:
    /// those the tiles shown here are in, and those past them up to its edge.
    /// </summary>
    internal int PlacesWithin(int whole) =>
        _columns.Count(column => column < whole) + Math.Max(0, whole - (_columns.Length == 0 ? 0 : _columns[^1] + 1));

    private static int Whole(int[] kept, int half, bool first)
    {
        int place = half / 2;
        int whole = place >= kept.Length ? (kept.Length == 0 ? 0 : kept[^1] + 1) + place - kept.Length
            : !first ? kept[place]
            : place == 0 ? 0
            : kept[place - 1] + 1;
        return whole * 2 + half % 2;
    }

    /// <summary>Where a tile was laid at the last arrange, in this grid's own units; empty for one not shown.</summary>
    internal Rect PlaceOf(UIElement child)
    {
        int i = InternalChildren.IndexOf(child);
        return i >= 0 && i < _arranged.Length && child.Visibility != Visibility.Collapsed ? _arranged[i] : Rect.Empty;
    }

    /// <summary>The spot a tile laid in <paramref name="place"/> is shown at, on this grid.</summary>
    internal static TileSpot ShownSpot(Rect place) =>
        new((int)Math.Round(place.X / HalfWidth), (int)Math.Round(place.Y / HalfHeight));

    /// <summary>The size a tile of <paramref name="size"/> is drawn at: wide and large ones need two medium tiles across.</summary>
    internal static TileSize Drawn(TileSize size, int columns) =>
        columns < 2 && size is TileSize.Wide or TileSize.Large ? TileSize.Medium : size;

    /// <summary>
    /// Where each tile goes, given their sizes in order and how many medium tiles fit across, round the places already
    /// <paramref name="taken"/> (rows of places, then columns; none if null).
    /// </summary>
    internal static Rect[] Place(IReadOnlyList<TileSize> sizes, int columns, List<bool[]>? taken = null)
    {
        var places = new Rect[sizes.Count];
        taken ??= new List<bool[]>();
        int row = 0, column = 0;
        // A place that small tiles are filling: the next small one goes in it, after the ones there.
        int smallRow = 0, smallColumn = 0, smalls = 4;

        for (int i = 0; i < sizes.Count; i++)
        {
            var size = Drawn(sizes[i], columns);
            if (size == TileSize.Small && smalls < 4)
            {
                places[i] = SmallPlace(smallRow, smallColumn, smalls++);
                continue;
            }

            var (across, down) = size switch
            {
                TileSize.Wide => (2, 1),
                TileSize.Large => (2, 2),
                _ => (1, 1),
            };
            (row, column) = FirstFree(taken, row, column, across, down, columns);
            Take(taken, row, column, across, down);

            if (size == TileSize.Small)
            {
                (smallRow, smallColumn, smalls) = (row, column, 1);
                places[i] = SmallPlace(row, column, 0);
            }
            else
            {
                smalls = 4;
                places[i] = new Rect(column * CellWidth, row * CellHeight, across * CellWidth, down * CellHeight);
            }
        }
        return places;
    }

    /// <summary>One of the four quarters of a medium tile's place, left to right and then down.</summary>
    private static Rect SmallPlace(int row, int column, int quarter) => new(
        column * CellWidth + quarter % 2 * CellWidth / 2, row * CellHeight + quarter / 2 * CellHeight / 2,
        CellWidth / 2, CellHeight / 2);

    /// <summary>The first free place at or after <paramref name="row"/> and <paramref name="column"/>, row by row.</summary>
    private static (int Row, int Column) FirstFree(List<bool[]> taken, int row, int column, int across, int down, int columns)
    {
        for (int r = row; ; r++)
        {
            for (int c = r == row ? column : 0; c + across <= columns; c++)
            {
                if (Free(taken, r, c, across, down, columns)) return (r, c);
            }
        }
    }

    private static bool Free(List<bool[]> taken, int row, int column, int across, int down, int columns)
    {
        while (taken.Count < row + down) taken.Add(new bool[columns]);
        for (int r = row; r < row + down; r++)
        {
            for (int c = column; c < column + across; c++)
            {
                if (taken[r][c]) return false;
            }
        }
        return true;
    }

    private static void Take(List<bool[]> taken, int row, int column, int across, int down)
    {
        for (int r = row; r < row + down; r++)
        {
            for (int c = column; c < column + across; c++) taken[r][c] = true;
        }
    }
}
