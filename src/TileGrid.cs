using System.Windows;
using System.Windows.Controls;

namespace ClearStart;

/// <summary>
/// Lays the start menu's pinned tiles out in order, row by row, on a grid of medium tiles' places. A wide tile takes two
/// places side by side, a large one two by two, and small tiles go four to a place. A tile goes in the first place at
/// or after the one before it that it fits in, so a gap it does not fit is left as it is and the tiles keep their
/// order. With every tile medium this is the same as a wrap panel. Where only one medium tile fits across, wide and
/// large tiles are drawn medium; <see cref="ShownProperty"/> tells each tile the size it is drawn at.
/// </summary>
public sealed class TileGrid : Panel
{
    /// <summary>A medium tile's place, its margin included.</summary>
    public const double CellWidth = 100, CellHeight = 92;

    public static readonly DependencyProperty SizeProperty = DependencyProperty.RegisterAttached(
        "Size", typeof(TileSize), typeof(TileGrid),
        new FrameworkPropertyMetadata(TileSize.Medium,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static TileSize GetSize(UIElement element) => (TileSize)element.GetValue(SizeProperty);

    public static void SetSize(UIElement element, TileSize value) => element.SetValue(SizeProperty, value);

    /// <summary>The size a tile is drawn at, set by the grid: its own, or medium where it does not fit across.</summary>
    public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(TileSize), typeof(TileGrid), new FrameworkPropertyMetadata(TileSize.Medium));

    public static TileSize GetShown(UIElement element) => (TileSize)element.GetValue(ShownProperty);

    /// <summary>How many medium tiles fit across, as last measured.</summary>
    internal int Columns { get; private set; } = 4;

    /// <summary>How many medium tiles' places across the shown tiles reach, as last measured; 0 with none shown.</summary>
    internal int UsedColumns { get; private set; }

    /// <summary>
    /// Raised, bubbling, when a measure finds the tiles taking more or less room across or down than before, or a tile
    /// drawn smaller than its size where none was, or the other way round: a tile made wide where only one fits across.
    /// </summary>
    public static readonly RoutedEvent ExtentChangedEvent = EventManager.RegisterRoutedEvent(
        "ExtentChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TileGrid));

    private Size _extent;

    private bool _drawnSmaller;

    protected override Size MeasureOverride(Size available)
    {
        var places = Places(available.Width);
        bool drawnSmaller = false;
        for (int i = 0; i < places.Length; i++)
        {
            var child = InternalChildren[i];
            var drawn = Drawn(GetSize(child), Columns);
            child.SetValue(ShownProperty, drawn);
            drawnSmaller |= child.Visibility != Visibility.Collapsed && drawn != GetSize(child);
        }
        var extent = new Size();
        for (int i = 0; i < places.Length; i++)
        {
            InternalChildren[i].Measure(places[i].Size);
            extent.Width = Math.Max(extent.Width, places[i].Right);
            extent.Height = Math.Max(extent.Height, places[i].Bottom);
        }
        UsedColumns = (int)Math.Ceiling(extent.Width / CellWidth);
        if (extent != _extent || drawnSmaller != _drawnSmaller)
        {
            (_extent, _drawnSmaller) = (extent, drawnSmaller);
            RaiseEvent(new RoutedEventArgs(ExtentChangedEvent, this));
        }
        return extent;
    }

    protected override Size ArrangeOverride(Size final)
    {
        var places = Places(final.Width);
        for (int i = 0; i < places.Length; i++) InternalChildren[i].Arrange(places[i]);
        return final;
    }

    private Rect[] Places(double width)
    {
        // As many medium tiles across as fit; unbounded, as many as a wrap panel would put in a row of four.
        Columns = double.IsInfinity(width) || double.IsNaN(width) ? 4 : Math.Max(1, (int)(width / CellWidth));
        // A tile the start menu does not show on this monitor takes no room.
        var shown = Enumerable.Range(0, InternalChildren.Count)
            .Where(i => InternalChildren[i].Visibility != Visibility.Collapsed).ToList();
        var placed = Place(shown.Select(i => GetSize(InternalChildren[i])).ToList(), Columns);
        var places = new Rect[InternalChildren.Count];
        for (int i = 0; i < shown.Count; i++) places[shown[i]] = placed[i];
        return places;
    }

    /// <summary>The size a tile of <paramref name="size"/> is drawn at: wide and large ones need two medium tiles across.</summary>
    internal static TileSize Drawn(TileSize size, int columns) =>
        columns < 2 && size is TileSize.Wide or TileSize.Large ? TileSize.Medium : size;

    /// <summary>Where each tile goes, given their sizes in order and how many medium tiles fit across.</summary>
    internal static Rect[] Place(IReadOnlyList<TileSize> sizes, int columns)
    {
        var places = new Rect[sizes.Count];
        var taken = new List<bool[]>();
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
            for (int r = row; r < row + down; r++)
            {
                for (int c = column; c < column + across; c++) taken[r][c] = true;
            }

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
}
