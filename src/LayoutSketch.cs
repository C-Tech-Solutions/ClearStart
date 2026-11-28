using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClearStart;

/// <summary>
/// A drawing of the start menu on the settings page: its three parts side by side, and the search box above or below
/// them. A part can be dragged to the left or the right, and the search box to the top or the bottom, the way Windows
/// lets its displays be dragged about. While something is held, the rest make way for it, so the drawing shows what
/// letting go will do. Nothing is changed until then; Escape, or losing the mouse to another window, puts it back.
/// </summary>
internal sealed class LayoutSketch : Border
{
    // The drawing of the menu sits in the middle of a darker area as wide as the page.
    private const double MenuWidth = 520, NarrowestMenu = 280, MenuHeight = 172, Around = 16;
    private const double Pad = 10, Gap = 6, SearchHeight = 26, SearchGap = 8;
    private static readonly Duration SlideTime = TimeSpan.FromMilliseconds(160);
    private static readonly IEasingFunction Ease = EaseOut();

    private static readonly Brush PartFill = Ui.Brush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PartHover = Ui.Brush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PartLine = Ui.Brush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    private readonly Func<StartMenuSettings> _menu;
    private readonly Action<Action> _change;
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, ClipToBounds = true, Focusable = true };
    private readonly Border _frame;
    private readonly Border _search;
    private readonly Dictionary<MenuPart, Border> _parts = new();
    private readonly Brush _heldFill;
    private readonly Brush _heldLine;

    // What the drawing shows: the settings, or while something is held, what letting go would make of them.
    private MenuPart[] _order = { MenuPart.Apps, MenuPart.Pinned, MenuPart.Places };
    private SearchBoxPlace _searchPlace = SearchBoxPlace.Top;
    private double _menuWidth = 940, _appsWidth = 270, _placesWidth = 180;

    // The drag under way: the part held, or the search box, and where on it the pointer took hold.
    private MenuPart? _heldPart;
    private bool _heldSearch;
    private Point _grip;
    private Point _pressed;
    private bool _moved;

    /// <param name="menu">The settings the drawing shows.</param>
    /// <param name="change">Applies a change to them the way every other control on the page does.</param>
    public LayoutSketch(Func<StartMenuSettings> menu, Action<Action> change)
    {
        _menu = menu;
        _change = change;
        var accent = SettingsView.AccentColor();
        _heldFill = Ui.Brush(Color.FromArgb(0x50, accent.R, accent.G, accent.B));
        _heldLine = Ui.Brush(accent);

        Height = MenuHeight + (2 * Around) + 2;
        Background = Ui.Brush(Color.FromArgb(0x30, 0x00, 0x00, 0x00));
        BorderBrush = Ui.Brush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);

        _frame = new Border
        {
            Height = MenuHeight,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
            BorderBrush = PartLine,
            BorderThickness = new Thickness(1),
        };
        _canvas.Children.Add(_frame);
        _search = Piece(0xE721, "Search", across: true);
        _search.Height = SearchHeight;
        _canvas.Children.Add(_search);
        foreach (var (part, glyph, name) in new[]
        {
            (MenuPart.Apps, 0xE71D, "All apps"),
            (MenuPart.Pinned, 0xE718, "Pinned apps"),
            (MenuPart.Places, 0xE8B7, "Places"),
        })
        {
            var piece = Piece(glyph, name, across: false);
            _parts[part] = piece;
            _canvas.Children.Add(piece);
        }
        // The drawing takes the keyboard only while something is held, for Escape; the rows below it are the way to
        // arrange the menu from the keyboard, so it is no stop for the Tab key.
        _canvas.FocusVisualStyle = null;
        KeyboardNavigation.SetIsTabStop(_canvas, false);
        AutomationProperties.SetName(_canvas,
            "A drawing of the start menu: drag a part or the search box to move it. The rows below do the same.");
        Child = _canvas;

        _canvas.MouseLeftButtonDown += (_, e) => Ui.Safe(() =>
        {
            if (!Press(e.GetPosition(_canvas))) return;
            _canvas.Focus();
            _canvas.CaptureMouse();
            e.Handled = true;
        }, "Taking hold of a part of the menu");
        _canvas.MouseMove += (_, e) => Ui.Safe(() =>
        {
            if (Holding) Drag(e.GetPosition(_canvas));
        }, "Dragging a part of the menu");
        _canvas.MouseLeftButtonUp += (_, e) => Ui.Safe(() =>
        {
            if (!Holding) return;
            Release();
            _canvas.ReleaseMouseCapture();
            e.Handled = true;
        }, "Letting go of a part of the menu");
        // Another window took the mouse, or the button came up where this could not see it.
        _canvas.LostMouseCapture += (_, _) => Ui.Safe(() => { if (Holding) Cancel(); }, "Putting the menu's parts back");
        _canvas.KeyDown += (_, e) => Ui.Safe(() =>
        {
            if (e.Key != Key.Escape || !Holding) return;
            Cancel();
            e.Handled = true;
        }, "Putting the menu's parts back");
        _canvas.SizeChanged += (_, _) => Place(animate: false);
    }

    /// <summary>
    /// Shows the settings as they are now. While a part or the search box is held, the drag goes on: the page also
    /// loads every control when a box for a place loses the keyboard, as it does to this drawing when a part is taken
    /// hold of. Letting go or calling the drag off loads the settings then.
    /// </summary>
    public void Load()
    {
        if (Holding) return;
        var menu = _menu();
        _order = menu.Parts;
        _searchPlace = menu.SearchBox;
        _menuWidth = menu.Width;
        (_appsWidth, _placesWidth) = StartMenuView.PartWidths(menu, menu.Width);
        Place(animate: IsVisible);
    }

    // ------------------------------------------------------------------ dragging

    /// <summary>Takes hold of the part or the search box at this point, if there is one there.</summary>
    internal bool Press(Point at)
    {
        if (Holding) return false;
        foreach (var (part, piece) in _parts)
        {
            if (PlaceOf(piece).Contains(at)) _heldPart = part;
        }
        if (_heldPart == null && PlaceOf(_search).Contains(at)) _heldSearch = true;
        if (HeldPiece is not { } held) return false;

        _grip = new Point(at.X - Canvas.GetLeft(held), at.Y - Canvas.GetTop(held));
        _pressed = at;
        _moved = false;
        // The one held is drawn over the rest, also while it slides into its place after it is let go.
        foreach (UIElement child in _canvas.Children) Panel.SetZIndex(child, child == held ? 1 : 0);
        Paint();
        return true;
    }

    /// <summary>Moves what is held with the pointer, and the rest to where they would go if it were let go here.</summary>
    internal void Drag(Point at)
    {
        if (HeldPiece is not { } held) return;
        if (!_moved && Math.Abs(at.X - _pressed.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(at.Y - _pressed.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _moved = true;

        if (_heldPart is { } part)
        {
            double width = WidthOf(part);
            double left = Math.Clamp(at.X - _grip.X, PartsLeft, Math.Max(PartsLeft, PartsLeft + Inner - width));
            Move(held, left, RowTop(_searchPlace), width, animate: false);
            // Of the three places the part could go, with the other two moved along to make room, the one nearest to
            // where it is held now.
            var others = _order.Where(each => each != part).ToList();
            var nearest = Enumerable.Range(0, _order.Length)
                .Select(place =>
                {
                    var order = others.ToList();
                    order.Insert(place, part);
                    return order.ToArray();
                })
                .MinBy(order => Math.Abs(LeftOf(part, order) - left))!;
            if (nearest.SequenceEqual(_order)) return;
            _order = nearest;
            Place(animate: true);
        }
        else
        {
            double top = Math.Clamp(at.Y - _grip.Y, SearchTop(SearchBoxPlace.Top), SearchTop(SearchBoxPlace.Bottom));
            Move(held, PartsLeft, top, Inner, animate: false);
            var place = top + (SearchHeight / 2) > Around + (MenuHeight / 2) ? SearchBoxPlace.Bottom : SearchBoxPlace.Top;
            if (place == _searchPlace) return;
            _searchPlace = place;
            Place(animate: true);
        }
    }

    /// <summary>Lets go: what the drawing shows now becomes the setting, and what was held slides into its place.</summary>
    internal void Release()
    {
        if (!Holding) return;
        var (part, search, moved, order, place) = (_heldPart, _heldSearch, _moved, _order, _searchPlace);
        Unhold();
        var menu = _menu();
        // A click that was no drag changes nothing, and neither does a part let go where it was. Once a change is
        // applied, the page loads every control again, and this drawing with it.
        if (moved && part != null && !order.SequenceEqual(menu.Parts)) _change(() => menu.Order = order.ToList());
        else if (moved && search && place != menu.SearchBox) _change(() => menu.SearchBox = place);
        else Load();
    }

    /// <summary>Calls the drag off: everything goes back to where the settings have it.</summary>
    internal void Cancel()
    {
        if (!Holding) return;
        Unhold();
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        Load();
    }

    private bool Holding => _heldPart != null || _heldSearch;

    private Border? HeldPiece => _heldPart is { } part ? _parts[part] : _heldSearch ? _search : null;

    private void Unhold()
    {
        _heldPart = null;
        _heldSearch = false;
        _moved = false;
        Paint();
    }

    // ------------------------------------------------------------------ for the self-test

    /// <summary>The parts from left to right as the drawing shows them, which while one is held is not the settings.</summary>
    internal MenuPart[] Showing => _order.ToArray();

    internal SearchBoxPlace SearchShowing => _searchPlace;

    /// <summary>Where a part is drawn just now, inside the drawing.</summary>
    internal Rect PartPlace(MenuPart part) => PlaceOf(_parts[part]);

    internal Rect SearchPlace() => PlaceOf(_search);

    // ------------------------------------------------------------------ drawing

    // How wide the drawing of the menu is: as wide as the page has room for, up to its usual width.
    private double DrawnWidth => Math.Clamp(_canvas.ActualWidth - (2 * Around), NarrowestMenu, MenuWidth);

    // The left edge of the parts, and how wide all three are together with the gaps between them.
    private double PartsLeft => Math.Round((_canvas.ActualWidth - DrawnWidth) / 2) + Pad;

    private double Inner => DrawnWidth - (2 * Pad);

    private static double RowHeight => MenuHeight - (2 * Pad) - SearchHeight - SearchGap;

    private static double RowTop(SearchBoxPlace search) =>
        Around + Pad + (search == SearchBoxPlace.Top ? SearchHeight + SearchGap : 0);

    private static double SearchTop(SearchBoxPlace search) =>
        Around + (search == SearchBoxPlace.Top ? Pad : MenuHeight - Pad - SearchHeight);

    /// <summary>A part's width in the drawing: the list of apps and the places as wide as in the menu, scaled down.</summary>
    private double WidthOf(MenuPart part)
    {
        double scale = Inner / Math.Max(1, _menuWidth - 36);
        double apps = Math.Round(_appsWidth * scale), places = Math.Round(_placesWidth * scale);
        return part switch
        {
            MenuPart.Apps => apps,
            MenuPart.Places => places,
            _ => Math.Max(0, Inner - apps - places - (2 * Gap)),
        };
    }

    /// <summary>Where a part's left edge is, with the parts in this order.</summary>
    private double LeftOf(MenuPart part, IReadOnlyList<MenuPart> order)
    {
        double left = PartsLeft;
        foreach (var each in order)
        {
            if (each == part) break;
            left += WidthOf(each) + Gap;
        }
        return left;
    }

    /// <summary>Puts every piece where the drawing has it, except the one held, which goes with the pointer.</summary>
    private void Place(bool animate)
    {
        if (_canvas.ActualWidth <= 0) return;
        _frame.Width = DrawnWidth;
        Canvas.SetLeft(_frame, PartsLeft - Pad);
        Canvas.SetTop(_frame, Around);
        if (!_heldSearch) Move(_search, PartsLeft, SearchTop(_searchPlace), Inner, animate);
        foreach (var (part, piece) in _parts)
        {
            piece.Height = RowHeight;
            if (part != _heldPart) Move(piece, LeftOf(part, _order), RowTop(_searchPlace), WidthOf(part), animate);
        }
        Paint();
    }

    /// <summary>
    /// Moves a piece, sliding it there or putting it there at once. All that slide at the same moment take the same
    /// time with the same easing, so pieces that are side by side stay side by side on the way. With Windows' animation
    /// effects off, nothing slides.
    /// </summary>
    private static void Move(FrameworkElement piece, double left, double top, double width, bool animate)
    {
        To(Canvas.LeftProperty, left);
        To(Canvas.TopProperty, top);
        To(WidthProperty, width);

        void To(DependencyProperty property, double value)
        {
            if (animate && Motion.On && !double.IsNaN((double)piece.GetValue(property)))
            {
                piece.BeginAnimation(property, new DoubleAnimation(value, SlideTime) { EasingFunction = Ease });
            }
            else
            {
                piece.BeginAnimation(property, null);
                piece.SetValue(property, value);
            }
        }
    }

    private static Rect PlaceOf(FrameworkElement piece)
    {
        double left = Canvas.GetLeft(piece), top = Canvas.GetTop(piece);
        return double.IsNaN(left) || double.IsNaN(top) || double.IsNaN(piece.Width)
            ? Rect.Empty
            : new Rect(left, top, Math.Max(0, piece.Width), Math.Max(0, piece.Height));
    }

    /// <summary>The one held in the accent color, the one under the pointer a little lighter.</summary>
    private void Paint()
    {
        foreach (var (part, piece) in _parts) Fill(piece, _heldPart == part);
        Fill(_search, _heldSearch);

        void Fill(Border piece, bool held)
        {
            piece.Background = held ? _heldFill : piece.IsMouseOver && !Holding ? PartHover : PartFill;
            piece.BorderBrush = held ? _heldLine : PartLine;
        }
    }

    /// <summary>A part of the menu, or the search box: its icon and its name.</summary>
    private Border Piece(int glyph, string name, bool across)
    {
        var content = new StackPanel
        {
            Orientation = across ? Orientation.Horizontal : Orientation.Vertical,
            HorizontalAlignment = across ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(across ? 11 : 4, 0, 4, 0),
        };
        content.Children.Add(new TextBlock
        {
            Text = ((char)glyph).ToString(),
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = across ? 12 : 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = across ? new Thickness(8, 0, 0, 1) : new Thickness(0, 6, 0, 0),
        });

        var piece = new Border
        {
            Background = PartFill,
            BorderBrush = PartLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(across ? SearchHeight / 2 : 5),
            Cursor = Cursors.SizeAll,
            Child = content,
        };
        piece.MouseEnter += (_, _) => Paint();
        piece.MouseLeave += (_, _) => Paint();
        return piece;
    }

    private static IEasingFunction EaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
