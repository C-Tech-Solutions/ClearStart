using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using ManagedShell.AppBar;
using ManagedShell.ShellFolders;

namespace ClearStart;

/// <summary>
/// The start menu's pinned tiles on the settings page, drawn smaller, to arrange: a tile is dragged to another place, the
/// others making way for it as they do in the menu, and a click on one chooses it, to change its size or unpin it. The
/// board is as big as the menu's room for tiles, and a button over it pins another app.
/// <para>While each monitor has its own pinned apps, a row of monitors on top chooses whose tiles the board shows. The
/// tiles hidden on that monitor wait in a tray under the board: dragged onto the board they show there again, and a tile
/// dragged into the tray is hidden there. Where tiles sit and how big they are is the same on every monitor; a monitor
/// only leaves some out, and the rest close up as they do in its menu.</para>
/// </summary>
internal sealed class PinBoard : Border
{
    // The tiles are drawn at most this big next to the menu's own, smaller where the page is too narrow for them.
    private const double MostScale = 0.74, LeastScale = 0.3;
    // How far round the board a tile let go still lands on it, in the page's own units.
    private const double DropSlack = 24;
    private const double SlideTime = 170;
    private const double TileMargin = 3;

    private static readonly Brush TileFill = Ui.Brush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TileHover = Ui.Brush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TileLine = Ui.Brush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
    private static readonly Brush CellFill = Ui.Brush(Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF));
    private static readonly Brush WellFill = Ui.Brush(Color.FromArgb(0x30, 0x00, 0x00, 0x00));
    private static readonly Brush WellLine = Ui.Brush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TrayLine = Ui.Brush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly Brush GhostBack = Ui.Brush(Color.FromRgb(0x26, 0x26, 0x26));

    private static readonly (TileSize Size, string Name)[] Sizes =
    {
        (TileSize.Small, "Small"), (TileSize.Medium, "Medium"), (TileSize.Wide, "Wide"), (TileSize.Large, "Large"),
    };

    private readonly ShellHost _host;
    private readonly Action<Action> _change;
    private readonly Brush _pickedFill, _pickedLine, _heldFill;

    // Everything is in one grid, so a drag can take the mouse for all of it, with the tile held drawn over the rest.
    private readonly Grid _root = new() { Focusable = true, FocusVisualStyle = null };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };

    private readonly FlowRow _header;
    private readonly WrapPanel _monitors = new();
    private readonly Border _monitorTrack;
    private readonly TextBlock _count = Note("");
    private readonly Button _showAll;
    private readonly Button _add;

    private readonly Border _well;
    private readonly ScaleTransform _scale = new(MostScale, MostScale);
    private readonly Grid _stage = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Cells _cells = new();
    private readonly TileGrid _grid = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _empty = Note("Nothing is pinned to Start yet. Choose “Pin an app” to pin one.");

    private readonly Grid _tray = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Rectangle _trayEdge;
    private readonly TextBlock _trayTitle = Note("");
    private readonly WrapPanel _chips = new();
    private readonly TextBlock _trayEmpty = Note("");

    private readonly Border _footer;
    private readonly TextBlock _footHint = Note("");
    private readonly FlowRow _chosen;
    private readonly Image _chosenIcon = new() { Width = 24, Height = 24 };
    private readonly ContentControl _chosenPlate = new() { Width = 24, Height = 24, Focusable = false };
    private readonly TextBlock _chosenName = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _chosenWhat = Note("");
    private readonly List<(TileSize Size, RadioButton Button)> _sizeButtons = new();
    private readonly Border _sizeTrack;
    private readonly Button _hide;
    private readonly Button _unpin;

    private readonly Dictionary<IStartTile, BoardTile> _views = new();
    private readonly Dictionary<IStartTile, Border> _chipOf = new();
    private List<Monitor> _screens = new();

    // Whether each monitor has its own tiles, and the one whose tiles the board shows; and the tile chosen, for the row
    // under the board.
    private bool _each;
    private string? _device;
    private IStartTile? _picked;

    // The list of apps to pin, while it is open, and when it last closed.
    private Popup? _picker;
    private DateTime _pickerClosed;

    // The drag under way: the tile held, whether it came from the tray, where on it the pointer took hold (in the
    // board's own units), and where it is now.
    private IStartTile? _held;
    private bool _heldFromTray;
    private Point _pressed, _at, _grab;
    private bool _moved;
    private TileSpot? _marked;
    private BoardTile? _ghost;
    private Border? _ghostCard;
    private readonly Border _mark;
    private bool _loadQueued;

    /// <param name="host">The pins, and each monitor's choice of them.</param>
    /// <param name="change">Applies a change the way every other control on the page does, which loads them all again.</param>
    public PinBoard(ShellHost host, Action<Action> change)
    {
        _host = host;
        _change = change;
        var accent = SettingsView.AccentColor();
        _pickedFill = Ui.Brush(Color.FromArgb(0x3A, accent.R, accent.G, accent.B));
        _pickedLine = Ui.Brush(accent);
        _heldFill = Ui.Brush(Color.FromArgb(0x26, accent.R, accent.G, accent.B));

        // ---- on top: a button to pin another app; and while each monitor has its own tiles, the monitors, how many tiles
        // the chosen one shows, and a button to show them all there again
        _monitorTrack = Track(_monitors);
        _showAll = TextButton(0xE890, "Show all", () => Apply(() => _host.ShowAllStartTilesOn(_device), place: false));
        _showAll.Margin = new Thickness(0, 0, 10, 0);
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        _add = TextButton(0xE710, "Pin an app", ShowPicker, "Opening the list of apps to pin");
        _add.ToolTip = "Pin another app to Start: choose it from the list of apps, or browse for a program";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_showAll);
        buttons.Children.Add(_add);
        _header = new FlowRow(_monitorTrack, _count, buttons, setFirst: true, least: 170) { Margin = new Thickness(0, 0, 0, 10) };

        // ---- the board: a place for every tile the menu has room for, and the tiles on them
        _stage.LayoutTransform = _scale;
        _stage.Children.Add(_cells);
        _stage.Children.Add(_grid);
        KeyboardNavigation.SetTabNavigation(_grid, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(_grid, KeyboardNavigationMode.None);
        AutomationProperties.SetName(_grid, "Pinned tiles: drag one to move it, or choose one to change it");
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Margin = new Thickness(0, 18, 0, 18);
        var inWell = new Grid();
        inWell.Children.Add(_stage);
        inWell.Children.Add(_empty);
        _well = new Border
        {
            Background = WellFill,
            BorderBrush = WellLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = inWell,
        };
        _well.SizeChanged += (_, e) => { if (e.WidthChanged) Rescale(); };
        _grid.AddHandler(TileGrid.ExtentChangedEvent, new RoutedEventHandler((_, _) => ShowCells()));

        // ---- under it, while each monitor has its own: the tiles hidden on this one
        _trayEdge = new Rectangle
        {
            RadiusX = 8,
            RadiusY = 8,
            Stroke = TrayLine,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = Brushes.Transparent,
        };
        _tray.Children.Add(_trayEdge);
        var inTray = new StackPanel { Margin = new Thickness(12, 9, 12, 6) };
        _trayTitle.Margin = new Thickness(0, 0, 0, 7);
        inTray.Children.Add(_trayTitle);
        inTray.Children.Add(_chips);
        _trayEmpty.Opacity = 0.45;
        _trayEmpty.Margin = new Thickness(0, 0, 0, 4);
        inTray.Children.Add(_trayEmpty);
        _tray.Children.Add(inTray);

        // ---- last: the tile chosen, with its size and what else can be done with it
        _chosenIcon.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(_chosenIcon, BitmapScalingMode.HighQuality);
        _chosenPlate.VerticalAlignment = VerticalAlignment.Center;
        var named = new Grid();
        named.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        named.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var picture = new Grid { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        picture.Children.Add(_chosenIcon);
        picture.Children.Add(_chosenPlate);
        named.Children.Add(picture);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(_chosenName);
        _chosenWhat.Margin = new Thickness(0, 1, 0, 0);
        _chosenWhat.TextWrapping = TextWrapping.NoWrap;
        _chosenWhat.TextTrimming = TextTrimming.CharacterEllipsis;
        words.Children.Add(_chosenWhat);
        Grid.SetColumn(words, 1);
        named.Children.Add(words);
        var sizes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (size, name) in Sizes)
        {
            var button = new RadioButton { Content = name, Style = StyleOf("ChoicePill"), GroupName = "TileSize" + GetHashCode() };
            var chosen = size;
            button.Click += (_, _) => Ui.Safe(() => SizeChosen(chosen), "Changing a tile's size");
            AutomationProperties.SetName(button, name + " tile");
            sizes.Children.Add(button);
            _sizeButtons.Add((size, button));
        }
        _sizeTrack = Track(sizes);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        // Just their icons, with tips, to leave the tile's name room.
        _hide = TextButton(0xED1A, "", () => { if (_picked is { } tile) Apply(() => _host.ShowStartTileOn(_device, tile, Hidden(tile)), place: false); },
            "Hiding or showing a tile on a monitor");
        _hide.Margin = new Thickness(0, 0, 6, 0);
        _unpin = TextButton(0xE77A, "", () => { if (_picked is { } tile) Remove(tile); }, "Unpinning a tile");
        actions.Children.Add(_hide);
        actions.Children.Add(_unpin);
        // In a narrow window the sizes go on a line of their own, under the tile's name and what can be done with it.
        _chosen = new FlowRow(_sizeTrack, named, actions, setFirst: false, least: 130);
        var foot = new Grid();
        foot.Children.Add(_footHint);
        foot.Children.Add(_chosen);
        _footHint.VerticalAlignment = VerticalAlignment.Center;
        _footer = new Border
        {
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(12, 8, 8, 8),
            MinHeight = 50,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)),
            Child = foot,
        };

        var column = new StackPanel();
        column.Children.Add(_header);
        column.Children.Add(_well);
        column.Children.Add(_tray);
        column.Children.Add(_footer);
        _root.Children.Add(column);
        _root.Children.Add(_overlay);
        _mark = new Border
        {
            BorderBrush = _pickedLine,
            BorderThickness = new Thickness(2),
            Background = _heldFill,
            Visibility = Visibility.Collapsed,
        };
        _overlay.Children.Add(_mark);
        KeyboardNavigation.SetIsTabStop(_root, false);
        Child = _root;

        _root.MouseMove += (_, e) => Ui.Safe(() => { if (_held != null) Drag(e.GetPosition(_root)); }, "Dragging a pinned tile");
        _root.MouseLeftButtonUp += (_, e) => Ui.Safe(() =>
        {
            if (_held == null) return;
            _at = e.GetPosition(_root);
            Release();
            e.Handled = true;
        }, "Letting go of a pinned tile");
        // Another window took the mouse, or the button came up where this could not see it.
        _root.LostMouseCapture += (_, _) => Ui.Safe(() => { if (_held != null) Cancel(); }, "Putting a pinned tile back");
        _root.PreviewKeyDown += (_, e) => Ui.Safe(() =>
        {
            if (e.Key != Key.Escape || _held == null) return;
            Cancel();
            e.Handled = true;
        }, "Putting a pinned tile back");
        _grid.KeyDown += (_, e) => Ui.Safe(() => TileKey(e), "Moving between the pinned tiles");

        // The pins changed somewhere else, in the menu or from Windows: the board follows, once that change is done.
        Loaded += (_, _) =>
        {
            _host.Pins.StartChanged -= QueueLoad;
            _host.Pins.StartChanged += QueueLoad;
            // And any change made while another page was shown.
            QueueLoad();
        };
        Unloaded += (_, _) => _host.Pins.StartChanged -= QueueLoad;
    }

    /// <summary>
    /// Shows the pins as they are now, and for the monitor chosen. While a tile is held this waits: letting go or calling
    /// the drag off loads them then.
    /// </summary>
    public void Load()
    {
        if (_held != null) return;
        bool each = LoadMonitors();
        var here = each ? _host.StartPinsShownOn(_device) : null;
        var tiles = _host.Pins.Start.ToList();
        if (_picked != null && !tiles.Contains(_picked)) _picked = null;

        // The board's tiles, in the order the pins have them, as the tiles without a spot go in that order.
        foreach (var gone in _views.Keys.Except(tiles).ToList()) _views.Remove(gone);
        var views = tiles.Select(tile => _views.TryGetValue(tile, out var view) ? view : _views[tile] = NewTile(tile)).ToList();
        if (!views.SequenceEqual(_grid.Children.Cast<UIElement>()))
        {
            _grid.Children.Clear();
            foreach (var view in views) _grid.Children.Add(view);
        }
        foreach (var view in views)
        {
            var tile = view.Tile;
            view.Refresh();
            TileGrid.SetSize(view, tile.Size);
            TileGrid.SetSpot(view, tile.Spot);
            view.Visibility = PinStore.Shows(tile, here) ? Visibility.Visible : Visibility.Collapsed;
            view.Opacity = 1;
            view.Picked = ReferenceEquals(tile, _picked);
        }

        // As many places across as the menu has room for, or as the tiles shown reach, whichever is more.
        int reach = tiles.Where(tile => tile.Spot != null && PinStore.Shows(tile, here))
            .Select(tile => (tile.Spot!.Value.X + TileSpot.Footprint(tile.Size).Across + 1) / 2)
            .DefaultIfEmpty(0).Max();
        int columns = Math.Max(2, Math.Max(_host.Pins.Columns, reach));
        _grid.Width = columns * TileGrid.CellWidth;
        _stage.Visibility = tiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        LoadTray(each, here, tiles);
        string where = MonitorName(_device);
        _count.Text = here == null
            ? "Shows every pinned app, and the ones pinned later"
            : $"Shows {tiles.Count(tile => PinStore.Shows(tile, here))} of {tiles.Count}";
        _showAll.IsEnabled = here != null;
        _showAll.ToolTip = $"Show every pinned app on {where} again, and the ones pinned later";
        LoadFooter(each);
        Rescale();
        ShowCells();
    }

    private void QueueLoad()
    {
        if (_loadQueued) return;
        _loadQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _loadQueued = false;
            Ui.Safe(Load, "Showing the pinned tiles");
        }));
    }

    // ------------------------------------------------------------------ the monitors

    /// <summary>Fills the row of monitors, while each has its own pinned apps; whether that is so.</summary>
    private bool LoadMonitors()
    {
        bool each = Settings.Current.StartMenu.PinsPerMonitor;
        if (each)
        {
            var screens = Monitors();
            var names = screens.Select(screen => screen.Device).ToList();
            // The whole monitor, so a new main display or size relabels the pills even when the names stay the same.
            if (!screens.SequenceEqual(_screens))
            {
                _screens = screens;
                _monitors.Children.Clear();
                foreach (var screen in screens)
                {
                    var pill = new RadioButton
                    {
                        Content = MonitorName(screen.Device) + (screen.Primary ? "  ·  Main" : ""),
                        Style = StyleOf("ChoicePill"),
                        GroupName = "Monitor" + GetHashCode(),
                        Tag = screen.Device,
                        ToolTip = $"{TaskbarSettings.MonitorKey(screen.Device)}{(screen.Primary ? ", the main display" : "")}, " +
                                  $"{screen.Width} × {screen.Height}",
                    };
                    string device = screen.Device;
                    pill.Click += (_, _) => Ui.Safe(() => SelectMonitor(device), "Choosing a monitor's pinned apps");
                    _monitors.Children.Add(pill);
                }
            }
            if (_device == null || !names.Contains(_device))
            {
                _device = screens.FirstOrDefault(screen => screen.Primary)?.Device ?? names.FirstOrDefault();
            }
            foreach (RadioButton pill in _monitors.Children) pill.IsChecked = Equals(pill.Tag, _device);
        }
        _each = each &= _device != null;
        foreach (var part in new UIElement[] { _monitorTrack, _count, _showAll }) part.Visibility = each ? Visibility.Visible : Visibility.Collapsed;
        return each;
    }

    /// <summary>A monitor as the board lists it.</summary>
    internal sealed record Monitor(string Device, bool Primary, int Width, int Height);

    /// <summary>Made-up monitors in place of the PC's own, for the pictures in the docs; null for the PC's own.</summary>
    internal static IReadOnlyList<Monitor>? StandInMonitors { get; set; }

    private static List<Monitor> Monitors()
    {
        if (StandInMonitors != null) return StandInMonitors.ToList();
        try
        {
            return AppBarScreen.FromAllScreens()
                .Select(screen => new Monitor(screen.DeviceName, screen.Primary, (int)screen.Bounds.Width, (int)screen.Bounds.Height))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list the monitors: " + ex.Message);
            return new List<Monitor>();
        }
    }

    /// <summary>The board shows the tiles of this monitor.</summary>
    internal void SelectMonitor(string device)
    {
        _device = device;
        Load();
    }

    /// <summary>A display as the board names it: "Display 2".</summary>
    private static string MonitorName(string? device)
    {
        string key = TaskbarSettings.MonitorKey(device);
        string number = new(key.Where(char.IsDigit).ToArray());
        return number.Length > 0 ? "Display " + number : key.Length > 0 ? key : "this monitor";
    }

    private bool Hidden(IStartTile tile) => !PinStore.Shows(tile, _host.StartPinsShownOn(_device));

    /// <summary>The pins the board's monitor shows, as <see cref="PinStore.Shows"/> takes them: null for all of them.</summary>
    private HashSet<string>? ShownHere() => _each ? _host.StartPinsShownOn(_device) : null;

    // ------------------------------------------------------------------ the tray

    private void LoadTray(bool each, HashSet<string>? here, List<IStartTile> tiles)
    {
        _tray.Visibility = each ? Visibility.Visible : Visibility.Collapsed;
        _chips.Children.Clear();
        _chipOf.Clear();
        if (!each) return;
        string where = MonitorName(_device);
        _trayTitle.Text = $"Hidden on {where}";
        foreach (var tile in tiles.Where(tile => !PinStore.Shows(tile, here)))
        {
            var chip = NewChip(tile);
            _chipOf[tile] = chip;
            _chips.Children.Add(chip);
        }
        _trayEmpty.Text = $"Drag a tile here to hide it on {where}.";
        _trayEmpty.Visibility = _chipOf.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _chips.Visibility = _chipOf.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        PaintTray(false);
    }

    private Border NewChip(IStartTile tile)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Picture(tile, 18));
        row.Children.Add(new TextBlock
        {
            Text = tile.Name,
            FontSize = 12.5,
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 1),
        });
        var chip = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 4, 11, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Cursor = Cursors.Hand,
            Child = row,
            ToolTip = TipOf(tile),
            Focusable = true,
            FocusVisualStyle = null,
        };
        AutomationProperties.SetName(chip, tile.Name);
        PaintChip(chip, tile);
        chip.MouseEnter += (_, _) => PaintChip(chip, tile);
        chip.MouseLeave += (_, _) => PaintChip(chip, tile);
        // From the keyboard: Tab to one chooses it, for the row under the board; the menu key opens its menu.
        chip.GotKeyboardFocus += (_, _) => { if (_held == null && !ReferenceEquals(_picked, tile)) Pick(tile); };
        chip.KeyDown += (_, e) => Ui.Safe(() =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key != Key.Apps && !(key == Key.F10 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) return;
            OpenMenu(tile, chip, keyboard: true);
            e.Handled = true;
        }, "Opening a hidden tile's menu");
        chip.PreviewMouseLeftButtonDown += (_, e) => Ui.Safe(() =>
        {
            if (!Press(tile, e.GetPosition(_root))) return;
            _root.Focus();
            _root.CaptureMouse();
            e.Handled = true;
        }, "Taking hold of a hidden tile");
        chip.MouseRightButtonUp += (_, e) => Ui.Safe(() =>
        {
            Pick(tile);
            OpenMenu(tile, chip, keyboard: false);
            e.Handled = true;
        }, "Opening a hidden tile's menu");
        return chip;
    }

    private void PaintChip(Border chip, IStartTile tile)
    {
        bool picked = ReferenceEquals(tile, _picked);
        chip.Background = picked ? _pickedFill : chip.IsMouseOver ? TileHover : TileFill;
        chip.BorderBrush = picked ? _pickedLine : TileLine;
    }

    /// <summary>The tray in the accent color while a tile from the board is held over it.</summary>
    private void PaintTray(bool over)
    {
        _trayEdge.Fill = over ? _heldFill : Brushes.Transparent;
        _trayEdge.Stroke = over ? _pickedLine : TrayLine;
    }

    // ------------------------------------------------------------------ the tile chosen

    private void Pick(IStartTile? tile)
    {
        _picked = tile;
        foreach (var view in _views.Values) view.Picked = ReferenceEquals(view.Tile, tile);
        foreach (var (each, chip) in _chipOf) PaintChip(chip, each);
        LoadFooter(_each);
    }

    private void LoadFooter(bool each)
    {
        var tile = _picked;
        _chosen.Visibility = tile == null ? Visibility.Collapsed : Visibility.Visible;
        _footHint.Visibility = tile == null ? Visibility.Visible : Visibility.Collapsed;
        _footHint.Text = Hint(each);
        if (tile == null) return;

        if (tile is PinnedItem pin)
        {
            _chosenIcon.SetBinding(Image.SourceProperty, new Binding("Item.ExtraLargeIcon") { Source = pin });
            _chosenIcon.Visibility = Visibility.Visible;
            _chosenPlate.Visibility = Visibility.Collapsed;
        }
        else
        {
            _chosenPlate.Content = Picture(tile, 24);
            _chosenPlate.Visibility = Visibility.Visible;
            _chosenIcon.Visibility = Visibility.Collapsed;
        }
        _chosenName.Text = tile.Name;
        bool hidden = each && Hidden(tile);
        _chosenWhat.Text = (tile is PinFolder folder ? $"Folder of {folder.Items.Count}" : "App") +
                           (hidden ? "  ·  Hidden here" : "");
        foreach (var (size, button) in _sizeButtons) button.IsChecked = tile.Size == size;
        _hide.Visibility = each ? Visibility.Visible : Visibility.Collapsed;
        SetText(_hide, hidden ? 0xE890 : 0xED1A, "", hidden ? "Show" : "Hide");
        _hide.ToolTip = hidden ? $"Show it in the start menu on {MonitorName(_device)}" : $"Hide it in the start menu on {MonitorName(_device)}";
        bool isFolder = tile is PinFolder;
        SetText(_unpin, isFolder ? 0xE8B7 : 0xE77A, "", isFolder ? "Ungroup" : "Unpin");
        _unpin.ToolTip = isFolder ? "Ungroup the apps in this folder" : "Unpin it from Start";
    }

    /// <summary>What the row under the board says while no tile is chosen.</summary>
    private string Hint(bool each) =>
        _host.Pins.Start.Count == 0
            ? "Pinned apps show here, to arrange."
            : (each
                  ? "Drag a tile to move it, or into the tray to hide it on this monitor. Click one to change its size."
                  : "Drag a tile to move it. Click one to change its size or unpin it.")
              + (_cells.Rows > _cells.Fold ? " The menu scrolls to the rows under the dashed line." : "");

    private void SizeChosen(TileSize size)
    {
        if (_picked is not { } tile) return;
        if (tile.Size == size)
        {
            LoadFooter(_each);
            return;
        }
        Apply(() => _host.Pins.Resize(tile, size, ShownHere()));
    }

    private void Remove(IStartTile tile)
    {
        if (tile is PinFolder folder) Apply(() => _host.Pins.Ungroup(folder));
        else if (tile is PinnedItem pin) Apply(() => _host.Pins.UnpinFromStart(pin.Path), place: false);
    }

    private void OpenMenu(IStartTile tile, UIElement target, bool keyboard)
    {
        bool each = _each;
        var entries = new List<MenuEntry>
        {
            new("Size", null, Children: Sizes
                .Select(option => new MenuEntry(option.Name, () => SizeOf(tile, option.Size), Checked: tile.Size == option.Size))
                .ToList()),
        };
        if (each)
        {
            bool hidden = Hidden(tile);
            entries.Add(new(hidden ? $"Show on {MonitorName(_device)}" : $"Hide on {MonitorName(_device)}",
                () => Apply(() => _host.ShowStartTileOn(_device, tile, hidden), place: false)));
        }
        entries.Add(new(null, null));
        entries.Add(new MenuEntry(tile is PinFolder ? "Ungroup apps" : "Unpin from Start", () => Remove(tile)));
        Ui.ShowMenu(target, keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint, entries);
    }

    private void SizeOf(IStartTile tile, TileSize size)
    {
        if (tile.Size != size) Apply(() => _host.Pins.Resize(tile, size, ShownHere()));
    }

    // ------------------------------------------------------------------ changes, and the tiles sliding to their places

    /// <summary>
    /// Makes a change, then slides each tile from where it was to where it is now. <paramref name="dropped"/>, the tile
    /// just let go, slides from where it was let go, <paramref name="from"/>. <paramref name="place"/> is false for a
    /// change that only shows or hides tiles, which leaves where they are kept alone.
    /// </summary>
    private void Apply(Action action, IStartTile? dropped = null, Rect? from = null, bool place = true)
    {
        var before = new Dictionary<IStartTile, Rect>();
        foreach (var (tile, view) in _views)
        {
            if (Where(view) is { } rect) before[tile] = rect;
        }
        _change(() =>
        {
            // Pins from before tiles had spots get them as this board shows them first, so the change lands where it shows.
            if (place) _host.Pins.PlaceAsShown(ShownHere());
            action();
        });
        if (!Motion.On) return;
        _root.UpdateLayout();
        double scale = _scale.ScaleX;
        foreach (var (tile, view) in _views)
        {
            if (view.Visibility != Visibility.Visible) continue;
            var move = view.RenderTransform as TranslateTransform ?? new TranslateTransform();
            view.RenderTransform = move;
            Motion.Set(move, TranslateTransform.XProperty, 0);
            Motion.Set(move, TranslateTransform.YProperty, 0);
            if (Where(view) is not { } now) continue;
            Rect? was = ReferenceEquals(tile, dropped) && from != null ? from : before.TryGetValue(tile, out var rect) ? rect : null;
            if (was is not { } start)
            {
                Motion.To(view, OpacityProperty, 1, SlideTime, Motion.Out, from: 0);
                continue;
            }
            double dx = (start.X - now.X) / scale, dy = (start.Y - now.Y) / scale;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;
            Motion.To(move, TranslateTransform.XProperty, 0, SlideTime, Motion.Out, from: dx);
            Motion.To(move, TranslateTransform.YProperty, 0, SlideTime, Motion.Out, from: dy);
        }
    }

    /// <summary>Where a tile is drawn just now, on the board as a whole; null for one not shown.</summary>
    private Rect? Where(FrameworkElement view)
    {
        if (!view.IsVisible || view.RenderSize.IsEmpty) return null;
        try
        {
            return view.TransformToVisual(_root).TransformBounds(new Rect(view.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ dragging

    /// <summary>Takes hold of a tile, on the board or in the tray, at this point on the board as a whole.</summary>
    internal bool Press(IStartTile tile, Point at)
    {
        if (_held != null) return false;
        bool fromTray = _chipOf.ContainsKey(tile);
        if (fromTray)
        {
            var (across, down) = TileSpot.Footprint(tile.Size);
            _grab = new Point(across * TileGrid.HalfWidth / 2, down * TileGrid.HalfHeight / 2);
        }
        else
        {
            if (!_views.TryGetValue(tile, out var view)) return false;
            var place = _grid.PlaceOf(view);
            if (place.IsEmpty) return false;
            var point = _root.TranslatePoint(at, _grid);
            _grab = new Point(point.X - place.X, point.Y - place.Y);
        }
        (_held, _heldFromTray, _pressed, _at, _moved) = (tile, fromTray, at, at, false);
        return true;
    }

    /// <summary>Moves the tile held with the pointer, and marks where it would go if it were let go here.</summary>
    internal void Drag(Point at)
    {
        if (_held is not { } tile) return;
        _at = at;
        if (!_moved && Math.Abs(at.X - _pressed.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(at.Y - _pressed.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (!_moved)
        {
            _moved = true;
            StartGhost(tile);
        }

        double scale = _scale.ScaleX;
        Canvas.SetLeft(_ghostCard!, at.X - (_grab.X - TileMargin) * scale);
        Canvas.SetTop(_ghostCard!, at.Y - (_grab.Y - TileMargin) * scale);

        bool overTray = OverTray(at);
        PaintTray(overTray);
        _marked = overTray ? null : SpotAt(at);
        if (_marked is { } spot)
        {
            var (across, down) = TileSpot.Footprint(tile.Size);
            var box = new Rect(spot.X * TileGrid.HalfWidth + TileMargin, spot.Y * TileGrid.HalfHeight + TileMargin,
                across * TileGrid.HalfWidth - (2 * TileMargin), down * TileGrid.HalfHeight - (2 * TileMargin));
            var drawn = _grid.TransformToVisual(_root).TransformBounds(box);
            Canvas.SetLeft(_mark, drawn.X);
            Canvas.SetTop(_mark, drawn.Y);
            _mark.Width = drawn.Width;
            _mark.Height = drawn.Height;
            _mark.CornerRadius = new CornerRadius(8 * scale);
            _mark.Visibility = Visibility.Visible;
        }
        else
        {
            _mark.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Lets go: on the board, the tile goes where it was let go, the others making way; in the tray, it is hidden on
    /// this monitor. A click that was no drag chooses the tile.
    /// </summary>
    internal void Release()
    {
        if (_held is not { } tile) return;
        var (fromTray, moved, at) = (_heldFromTray, _moved, _at);
        var ghost = _ghost is { } held ? Where(held) : null;
        // Over the tray, as the drag shows it: one from the board is hidden, and one from the tray stays hidden.
        bool overTray = moved && OverTray(at);
        bool toTray = overTray && !fromTray;
        var spot = moved && !overTray ? SpotAt(at) : null;
        Unhold();

        if (!moved)
        {
            // A click: choose it, and catch up with any change to the pins that came while it was held.
            _picked = tile;
            Load();
            return;
        }
        if (toTray)
        {
            Pick(tile);
            Apply(() => _host.ShowStartTileOn(_device, tile, false), place: false);
            return;
        }
        if (spot is { } shown && (fromTray || shown != ShownSpot(tile)))
        {
            // One shown again goes to the first of any columns and rows hidden here before the spot, which may be its own.
            var whole = _grid.WholeSpot(shown, first: fromTray);
            _picked = tile;
            Apply(() =>
            {
                if (fromTray) _host.ShowStartTileOn(_device, tile, true);
                // A tile hidden on this monitor is not in the way, though its place looks empty on the board.
                _host.Pins.PlaceAt(tile, whole, ShownHere());
            }, tile, ghost);
            return;
        }
        // Let go where it was, or off the board: everything as it was.
        _picked = tile;
        Load();
    }

    /// <summary>Calls the drag off: the tile goes back.</summary>
    internal void Cancel()
    {
        if (_held == null) return;
        Unhold();
        Load();
    }

    private void Unhold()
    {
        _held = null;
        _moved = false;
        _marked = null;
        if (_ghostCard != null) _overlay.Children.Remove(_ghostCard);
        (_ghost, _ghostCard) = (null, null);
        _mark.Visibility = Visibility.Collapsed;
        PaintTray(false);
        if (_root.IsMouseCaptured) _root.ReleaseMouseCapture();
    }

    private void StartGhost(IStartTile tile)
    {
        var (across, down) = TileSpot.Footprint(tile.Size);
        _ghost = new BoardTile(tile, this)
        {
            Margin = new Thickness(0),
            Width = across * TileGrid.HalfWidth - (2 * TileMargin),
            Height = down * TileGrid.HalfHeight - (2 * TileMargin),
        };
        _ghost.SetValue(TileGrid.ShownProperty, tile.Size);
        _ghost.Refresh();
        _ghost.Picked = true;
        // On a solid card, so the tiles it passes over don't show through it.
        _ghostCard = new Border
        {
            Background = GhostBack,
            CornerRadius = new CornerRadius(8),
            Child = _ghost,
            LayoutTransform = new ScaleTransform(_scale.ScaleX, _scale.ScaleY),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Direction = 270 },
        };
        _overlay.Children.Add(_ghostCard);
        // What it was taken from stays, faint, until it is let go.
        if (_views.TryGetValue(tile, out var view) && view.IsVisible) view.Opacity = 0.3;
        if (_chipOf.TryGetValue(tile, out var chip)) chip.Opacity = 0.3;
    }

    private bool OverTray(Point at)
    {
        if (_tray.Visibility != Visibility.Visible || !_tray.IsVisible) return false;
        var box = _tray.TransformToVisual(_root).TransformBounds(new Rect(_tray.RenderSize));
        box.Inflate(6, 6);
        return box.Contains(at);
    }

    /// <summary>
    /// The spot on the board, as it shows the tiles, that the tile held would go to if let go here; null off the board.
    /// A tile can go with its top in the row under the tiles, and as far across as the menu has room for in the grid
    /// every monitor shares, even where the board shows more: tiles from a wider menu reaching further, or columns of
    /// tiles hidden on this monitor closed up.
    /// </summary>
    private TileSpot? SpotAt(Point at)
    {
        if (_held is not { } tile || _stage.Visibility != Visibility.Visible) return null;
        var well = _well.TransformToVisual(_root).TransformBounds(new Rect(_well.RenderSize));
        well.Inflate(DropSlack, DropSlack);
        if (!well.Contains(at)) return null;
        var point = _root.TranslatePoint(at, _grid);
        var (across, down) = TileSpot.Footprint(tile.Size);
        int step = tile.Size == TileSize.Small ? 1 : 2;
        int x = step * (int)Math.Round((point.X - _grab.X) / (TileGrid.HalfWidth * step));
        int y = step * (int)Math.Round((point.Y - _grab.Y) / (TileGrid.HalfHeight * step));
        x = Math.Clamp(x, 0, Math.Max(0, (_cells.Columns * 2) - across) / step * step);
        // Back from the right while the tile would reach past the menu's edge in the grid every monitor shares.
        int edge = Math.Max(1, _host.Pins.Columns) * 2;
        while (x > 0 && _grid.WholeSpot(new TileSpot(x, 0), first: _heldFromTray).X + across > edge) x -= step;
        y = Math.Clamp(y, 0, Math.Max(0, Math.Min((_cells.Rows * 2) - down, (_grid.UsedRows * 2) + 1)) / step * step);
        return new TileSpot(x, y);
    }

    private TileSpot? ShownSpot(IStartTile tile) =>
        _views.TryGetValue(tile, out var view) && _grid.PlaceOf(view) is { IsEmpty: false } place
            ? TileGrid.ShownSpot(place)
            : null;

    // ------------------------------------------------------------------ pinning another app

    private const double PickerWidth = 320;

    /// <summary>Opens the list of apps to pin, under the button.</summary>
    private void ShowPicker()
    {
        // The click that closes the list lands on the button it hangs from; without this pause it would open again.
        if (_picker != null || (DateTime.UtcNow - _pickerClosed).TotalMilliseconds < 300) return;
        var popup = new Popup
        {
            PlacementTarget = _add,
            Placement = PlacementMode.Bottom,
            // Its right edge under the button's, as the button is at the right of the board.
            HorizontalOffset = _add.ActualWidth - PickerWidth,
            VerticalOffset = 4,
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Fade,
        };
        var (panel, search) = NewPicker(() => popup.IsOpen = false);
        popup.Child = panel;
        popup.Opened += (_, _) => Keyboard.Focus(search);
        popup.Closed += (_, _) =>
        {
            _pickerClosed = DateTime.UtcNow;
            if (ReferenceEquals(_picker, popup)) _picker = null;
        };
        _picker = popup;
        popup.IsOpen = true;
    }

    /// <summary>
    /// The list of apps to pin: a search box, the apps not pinned yet, and a way to browse for any other program or file.
    /// A click on an app, or Enter for the one chosen, pins it; <paramref name="close"/> closes the list first.
    /// </summary>
    internal (Border Panel, TextBox Search) NewPicker(Action close)
    {
        var search = new TextBox { Style = StyleOf("DarkTextBox"), Height = 32 };
        AutomationProperties.SetName(search, "Search for an app to pin");
        var placeholder = Note("Search apps");
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(10, 0, 0, 1);
        var box = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        box.Children.Add(search);
        box.Children.Add(placeholder);

        var list = new ListBox
        {
            Height = 300,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Focusable = false,
            ItemContainerStyle = (Style)Application.Current.FindResource("PickRow"),
            ItemTemplate = (DataTemplate)Application.Current.FindResource("AppPickTemplate"),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        AutomationProperties.SetName(list, "Apps to pin to Start");
        var none = Note("");
        none.Margin = new Thickness(8, 8, 8, 0);
        none.VerticalAlignment = VerticalAlignment.Top;
        var shown = new Grid();
        shown.Children.Add(list);
        shown.Children.Add(none);

        var browse = new Button
        {
            Style = StyleOf("FlatButton"),
            Height = 34,
            Padding = new Thickness(10, 0, 10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            ToolTip = "Pin a program or file that is not in the list of apps",
            // Tab from the search box reaches it, shown as the mouse over it would be.
            Focusable = true,
        };
        SetText(browse, 0xE8E5, "Browse for a program…");
        browse.IsKeyboardFocusedChanged += (_, _) => browse.Background = browse.IsKeyboardFocused
            ? (Brush)Application.Current.FindResource("HoverBrush")
            : Brushes.Transparent;
        var foot = new Border
        {
            BorderBrush = (Brush)Application.Current.FindResource("MenuBorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(0, 6, 0, 0),
            Child = browse,
        };

        void Filter()
        {
            string typed = search.Text.Trim();
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var apps = AppsToPin(typed);
            list.ItemsSource = apps;
            list.SelectedIndex = apps.Count > 0 ? 0 : -1;
            if (apps.Count > 0) list.ScrollIntoView(apps[0]);
            none.Text = typed.Length == 0 ? "Every app in the list is pinned already." : $"No app to pin is called “{typed}”.";
            none.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        void Choose(object? app)
        {
            if (app is not ShellItem item || AppCatalog.PinPath(item) is not { } path) return;
            close();
            PinApp(path);
        }

        search.TextChanged += (_, _) => Ui.Safe(Filter, "Looking for an app to pin");
        search.PreviewKeyDown += (_, e) => Ui.Safe(() =>
        {
            switch (e.Key)
            {
                case Key.Down or Key.Up when list.Items.Count > 0:
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
                    list.ScrollIntoView(list.SelectedItem);
                    break;
                case Key.Enter:
                    Choose(list.SelectedItem);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }, "Choosing an app to pin");
        list.PreviewMouseLeftButtonUp += (_, e) => Ui.Safe(() =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem row)
            {
                Choose(row.DataContext);
            }
        }, "Pinning an app");
        browse.Click += (_, _) => Ui.Safe(() =>
        {
            close();
            Browse();
        }, "Browsing for a program to pin");
        Filter();

        var column = new DockPanel();
        DockPanel.SetDock(box, Dock.Top);
        column.Children.Add(box);
        DockPanel.SetDock(foot, Dock.Bottom);
        column.Children.Add(foot);
        column.Children.Add(shown);
        var panel = new Border
        {
            Width = PickerWidth,
            Background = (Brush)Application.Current.FindResource("MenuBackgroundBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("MenuBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Child = column,
        };
        TextElement.SetForeground(panel, Brushes.White);
        // Esc closes it from the search box or the browse button alike.
        panel.PreviewKeyDown += (_, e) => Ui.Safe(() =>
        {
            if (e.Key != Key.Escape) return;
            close();
            e.Handled = true;
        }, "Closing the list of apps to pin");
        return (panel, search);
    }

    /// <summary>
    /// The apps in the list of apps that are not pinned to Start, in a folder or not, by name; with words typed, the ones
    /// whose names have them, those that start with them first.
    /// </summary>
    internal List<ShellItem> AppsToPin(string typed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return _host.Apps.Apps
            .Where(app => AppCatalog.PinPath(app) is { } path && seen.Add(path) && !_host.Pins.IsPinnedToStart(path))
            .Where(app => typed.Length == 0 || (app.DisplayName ?? "").Contains(typed, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(app => typed.Length > 0 && (app.DisplayName ?? "").StartsWith(typed, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(app => app.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Cast<ShellItem>()
            .ToList();
    }

    /// <summary>Any program or file, chosen in a dialog box, pinned.</summary>
    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a program to pin to Start",
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.url;*.appref-ms|All files|*.*",
            // A shortcut is pinned as it is, not the program it opens.
            DereferenceLinks = false,
        };
        var owner = Window.GetWindow(this);
        if ((owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true) PinApp(dialog.FileName);
    }

    /// <summary>
    /// Pins an app to Start, in the first free place after the tiles; while each monitor has its own tiles, it shows on
    /// the one the board shows. It is chosen on the board, to be moved or sized.
    /// </summary>
    internal void PinApp(string path)
    {
        PinnedItem? pinned = null;
        Apply(() =>
        {
            pinned = _host.Pins.PinToStart(path, null, -1);
            if (_each) _host.ShowNewStartPinOn(_device, pinned);
        });
        if (pinned == null)
        {
            Log.Warn($"Could not pin {path} to Start from the settings page");
            return;
        }
        // An app browsed for that is pinned already in a folder has no tile of its own: its folder is chosen instead.
        IStartTile? tile = _host.Pins.Start.Contains(pinned) ? pinned : _host.Pins.FolderOf(pinned);
        Pick(tile);
        if (tile != null && _views.TryGetValue(tile, out var view)) view.Focus();
    }

    // ------------------------------------------------------------------ the keyboard

    private void TileKey(KeyEventArgs e)
    {
        if (e.OriginalSource is not BoardTile from) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            OpenMenu(from.Tile, from, keyboard: true);
            e.Handled = true;
            return;
        }
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        e.Handled = true;
        if (Where(from) is not { } here) return;
        var centre = new Point(here.X + (here.Width / 2), here.Y + (here.Height / 2));
        BoardTile? best = null;
        double bestScore = double.MaxValue;
        foreach (var view in _views.Values)
        {
            if (view == from || Where(view) is not { } there) continue;
            var other = new Point(there.X + (there.Width / 2), there.Y + (there.Height / 2));
            double ahead = key switch
            {
                Key.Left => centre.X - other.X,
                Key.Right => other.X - centre.X,
                Key.Up => centre.Y - other.Y,
                _ => other.Y - centre.Y,
            };
            if (ahead < 4) continue;
            double aside = key is Key.Left or Key.Right ? Math.Abs(other.Y - centre.Y) : Math.Abs(other.X - centre.X);
            double score = ahead + (2 * aside);
            if (score < bestScore) (best, bestScore) = (view, score);
        }
        best?.Focus();
    }

    // ------------------------------------------------------------------ drawing

    private BoardTile NewTile(IStartTile tile)
    {
        var view = new BoardTile(tile, this) { Margin = new Thickness(TileMargin) };
        view.PreviewMouseLeftButtonDown += (_, e) => Ui.Safe(() =>
        {
            if (!Press(tile, e.GetPosition(_root))) return;
            view.Focus();
            _root.CaptureMouse();
            e.Handled = true;
        }, "Taking hold of a pinned tile");
        view.MouseRightButtonUp += (_, e) => Ui.Safe(() =>
        {
            Pick(tile);
            OpenMenu(tile, view, keyboard: false);
            e.Handled = true;
        }, "Opening a pinned tile's menu");
        view.GotKeyboardFocus += (_, _) => { if (_held == null && !ReferenceEquals(_picked, tile)) Pick(tile); };
        return view;
    }

    /// <summary>The tiles as big as the page has room for, up to <see cref="MostScale"/>.</summary>
    private void Rescale()
    {
        double room = _well.ActualWidth - _well.Padding.Left - _well.Padding.Right - 2;
        if (room <= 0 || double.IsNaN(_grid.Width)) return;
        double scale = Math.Clamp(room / _grid.Width, LeastScale, MostScale);
        if (Math.Abs(scale - _scale.ScaleX) < 0.001) return;
        _scale.ScaleX = scale;
        _scale.ScaleY = scale;
    }

    /// <summary>
    /// The empty places drawn under the tiles: as many across and down as the menu shows without scrolling, so the board
    /// keeps its size while tiles are moved and made bigger. Only tiles that go past the menu's last row, where it
    /// scrolls, make it longer, with room under them for the tallest tile to be dropped below them all.
    /// </summary>
    private void ShowCells()
    {
        int columns = double.IsNaN(_grid.Width) ? 2 : (int)Math.Round(_grid.Width / TileGrid.CellWidth);
        int fold = Math.Max(1, _host.Pins.Rows);
        int spare = _host.Pins.Start.Select(tile => (TileSpot.Footprint(tile.Size).Down + 1) / 2).DefaultIfEmpty(1).Max();
        bool scrolled = _cells.Rows > _cells.Fold;
        _cells.Show(columns, Math.Max(fold, _grid.UsedRows + spare), fold);
        if (scrolled != _cells.Rows > _cells.Fold) _footHint.Text = Hint(_each);
    }

    private static string TipOf(IStartTile tile) =>
        tile is PinFolder folder ? $"{folder.Name}: a folder of {folder.Items.Count}" : tile.Name;

    /// <summary>A tile's picture this many pixels across: an app's icon, or a folder's first four apps.</summary>
    private static FrameworkElement Picture(IStartTile tile, double size)
    {
        if (tile is PinnedItem pin)
        {
            var image = new Image { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            // The icon may still be loading; the binding picks it up when it arrives.
            image.SetBinding(Image.SourceProperty, new Binding(size > 24 ? "Item.ExtraLargeIcon" : "Item.LargeIcon") { Source = pin });
            return image;
        }
        return new Viewbox { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Child = Plate((PinFolder)tile) };
    }

    /// <summary>A folder's picture: its first four apps drawn small, two by two, as on its tile in the menu.</summary>
    private static Border Plate(PinFolder folder)
    {
        var grid = new UniformGrid { Columns = 2, Rows = 2 };
        foreach (var pin in folder.Preview)
        {
            var image = new Image { Width = 14, Height = 14 };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.SetBinding(Image.SourceProperty, new Binding("Item.LargeIcon") { Source = pin });
            grid.Children.Add(image);
        }
        return new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(6),
            Background = Ui.Brush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(3),
            Child = grid,
        };
    }

    private static Border Track(Panel content) => new()
    {
        Background = Ui.Brush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
        BorderBrush = WellLine,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(2),
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = content,
    };

    private static Button TextButton(int glyph, string text, Action action, string? what = null)
    {
        var button = new Button { Style = StyleOf("DialogButton") };
        SetText(button, glyph, text);
        button.Click += (_, _) => Ui.Safe(action, what ?? text);
        return button;
    }

    /// <summary>An icon and words on a button; with no words, just the icon, named for screen readers.</summary>
    private static void SetText(Button button, int glyph, string text, string? name = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = ((char)glyph).ToString(),
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = text.Length > 0 ? 13 : 15,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, text.Length > 0 ? 7 : 0, 0),
        });
        if (text.Length > 0) row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        button.Content = row;
        AutomationProperties.SetName(button, name ?? text);
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.65,
        TextWrapping = TextWrapping.Wrap,
    };

    private static Style StyleOf(string key) => (Style)Application.Current.FindResource(key);

    // ------------------------------------------------------------------ for the self-test

    /// <summary>The tiles the board shows, in the order the pins have them.</summary>
    internal IReadOnlyList<IStartTile> OnBoard => _views.Where(pair => pair.Value.Visibility == Visibility.Visible)
        .Select(pair => pair.Key).Where(_host.Pins.Start.Contains).OrderBy(_host.Pins.Start.IndexOf).ToList();

    /// <summary>The tiles in the tray, hidden on the monitor chosen.</summary>
    internal IReadOnlyList<IStartTile> InTray => _chipOf.Keys.ToList();

    internal IStartTile? Picked => _picked;

    internal string? Device => _device;

    internal bool ShowsMonitors => _each;

    /// <summary>How many rows of places the board shows, and how many of them the menu shows without scrolling.</summary>
    internal (int Rows, int Fold) RowsShown => (_cells.Rows, _cells.Fold);

    /// <summary>The list of apps to pin, while it is open.</summary>
    internal Popup? Picker => _picker;

    internal int ColumnsShown => _cells.Columns;

    /// <summary>Where each part of the row over the board is, on the board: the monitors, the note and the buttons.</summary>
    internal IReadOnlyList<(string Name, Rect Box)> HeaderParts => Boxes(
        ("the monitors", _monitorTrack), ("the note", _count), ("Show all", _showAll), ("Pin an app", _add));

    /// <summary>Where each part of the row under the board is, on the board, while a tile is chosen: its name, the sizes,
    /// and the buttons to hide and unpin it.</summary>
    internal IReadOnlyList<(string Name, Rect Box)> FooterParts => Boxes(
        ("the tile's name", _chosenName), ("the sizes", _sizeTrack), ("Hide", _hide), ("Unpin", _unpin));

    private IReadOnlyList<(string Name, Rect Box)> Boxes(params (string Name, FrameworkElement Part)[] parts) =>
        parts.Where(part => part.Part.IsVisible).Select(part => (part.Name, Where(part.Part) ?? Rect.Empty)).ToList();

    /// <summary>The spot a tile is shown at on the board.</summary>
    internal TileSpot? SpotShown(IStartTile tile) => ShownSpot(tile);

    /// <summary>The middle of a tile on the board, or of its chip in the tray, on the board as a whole.</summary>
    internal Point? CentreOf(IStartTile tile)
    {
        FrameworkElement? element = _chipOf.TryGetValue(tile, out var chip) ? chip : _views.TryGetValue(tile, out var view) ? view : null;
        return element != null && Where(element) is { } rect ? new Point(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2)) : null;
    }

    /// <summary>Where the middle of a tile of this size is when it sits at this spot, as the board shows the tiles.</summary>
    internal Point SpotPoint(TileSpot spot, TileSize size)
    {
        var (across, down) = TileSpot.Footprint(size);
        return _grid.TranslatePoint(new Point((spot.X + (across / 2.0)) * TileGrid.HalfWidth,
            (spot.Y + (down / 2.0)) * TileGrid.HalfHeight), _root);
    }

    internal Point TrayPoint
    {
        get
        {
            var box = _tray.TransformToVisual(_root).TransformBounds(new Rect(_tray.RenderSize));
            return new Point(box.X + (box.Width / 2), box.Y + (box.Height / 2));
        }
    }

    internal void Choose(IStartTile? tile) => Pick(tile);

    internal void ChooseSize(TileSize size) => SizeChosen(size);

    internal void ToggleHidden() => _hide.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    internal void RemoveChosen() => _unpin.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>Whether the place the tile held would go to is marked on the board.</summary>
    internal bool Marking => _mark.Visibility == Visibility.Visible;

    /// <summary>The spot marked for the tile held, as the board shows the tiles; null with none marked.</summary>
    internal TileSpot? MarkedSpot => _marked;

    internal bool TrayLit => !ReferenceEquals(_trayEdge.Fill, Brushes.Transparent);

    // ------------------------------------------------------------------ the parts

    /// <summary>
    /// A pinned tile on the board, drawn as the menu draws it: an icon, with the name under it, beside it on a wide one,
    /// and none on a small one.
    /// </summary>
    /// <summary>A row of three parts that keeps each at its own size, whatever the room: a part of a set size, one that
    /// takes the room the others leave, and a part of a set size at the end. When a narrow window has no room for the
    /// three side by side, the first of them goes on a line of its own, over the other two or under them; and the part
    /// that takes what is left goes under the end's when it has no room beside it either.</summary>
    private sealed class FlowRow : Panel
    {
        private const double Gap = 12, LineGap = 8;

        private readonly UIElement _set, _fill, _end;
        private readonly bool _setFirst;
        private readonly double _least;
        private bool _oneLine, _fillBeside;

        /// <param name="set">The part of a set size that goes on a line of its own in a narrow window.</param>
        /// <param name="fill">The part that takes the room the others leave.</param>
        /// <param name="end">The part of a set size at the end of the row.</param>
        /// <param name="setFirst">Whether the set part starts the row, and so goes over the others in a narrow window;
        /// otherwise it is between the other two, and goes under them.</param>
        /// <param name="least">The least room the filling part is given beside the others, unless it needs less.</param>
        public FlowRow(UIElement set, UIElement fill, UIElement end, bool setFirst, double least)
        {
            _set = set;
            _fill = fill;
            _end = end;
            _setFirst = setFirst;
            _least = least;
            Children.Add(setFirst ? set : fill);
            Children.Add(setFirst ? fill : set);
            Children.Add(end);
        }

        protected override Size MeasureOverride(Size available)
        {
            // Each part as wide as it likes first; a part that is not shown takes no room.
            var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement part in Children) part.Measure(any);
            double width = available.Width, set = _set.DesiredSize.Width, end = _end.DesiredSize.Width;
            bool fills = _fill.DesiredSize.Width > 0;
            double least = Math.Min(_fill.DesiredSize.Width, _least);
            double gaps = Gap * Math.Max(0, (set > 0 ? 1 : 0) + (fills ? 1 : 0) + (end > 0 ? 1 : 0) - 1);

            _oneLine = double.IsPositiveInfinity(width) || set + least + end + gaps <= width;
            if (_oneLine)
            {
                if (fills && !double.IsPositiveInfinity(width)) _fill.Measure(new Size(width - set - end - gaps, double.PositiveInfinity));
                return new Size(
                    set + _fill.DesiredSize.Width + end + gaps,
                    Math.Max(_set.DesiredSize.Height, Math.Max(_fill.DesiredSize.Height, _end.DesiredSize.Height)));
            }

            // The set part on a line of its own, wrapping there when it can and has to.
            _set.Measure(new Size(width, double.PositiveInfinity));
            double beside = BesideEnd(width);
            _fillBeside = fills && beside >= least;
            if (fills) _fill.Measure(new Size(_fillBeside ? beside : width, double.PositiveInfinity));
            double others = Under(EndLine, _fillBeside ? 0 : _fill.DesiredSize.Height);
            return new Size(width, _setFirst ? Under(_set.DesiredSize.Height, others) : Under(others, _set.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            double width = final.Width, set = _set.DesiredSize.Width, end = _end.DesiredSize.Width;
            if (_oneLine)
            {
                // The end at the end, the set part at the start or next to the end, and the filling part in the rest.
                double from = _setFirst && set > 0 ? set + Gap : 0;
                double to = BesideEnd(width) - (!_setFirst && set > 0 ? set + Gap : 0);
                Place(_set, _setFirst ? 0 : to + Gap, set, 0, final.Height);
                Place(_fill, from, to - from, 0, final.Height);
                Place(_end, width - end, end, 0, final.Height);
                return final;
            }

            double fillUnder = _fillBeside ? 0 : _fill.DesiredSize.Height;
            double top = _setFirst ? Under(_set.DesiredSize.Height, EndLine) - EndLine : 0;
            Place(_end, width - end, end, top, EndLine);
            if (_fillBeside) Place(_fill, 0, BesideEnd(width), top, EndLine);
            else Place(_fill, 0, width, Under(top + EndLine, fillUnder) - fillUnder, fillUnder);
            double others = Under(EndLine, fillUnder);
            Place(_set, 0, set, _setFirst ? 0 : Under(others, _set.DesiredSize.Height) - _set.DesiredSize.Height, _set.DesiredSize.Height);
            return final;
        }

        /// <summary>How tall the line of the end part is, with the filling part when it is beside it.</summary>
        private double EndLine => Math.Max(_end.DesiredSize.Height, _fillBeside ? _fill.DesiredSize.Height : 0);

        /// <summary>The room beside the end part, in a row this wide.</summary>
        private double BesideEnd(double width) => width - _end.DesiredSize.Width - (_end.DesiredSize.Width > 0 ? Gap : 0);

        /// <summary>The height of one line under another, with room between them when there are both.</summary>
        private static double Under(double over, double line) => over > 0 && line > 0 ? over + LineGap + line : over + line;

        /// <summary>Puts a part in this much of the row's width, at its own height in the middle of its line's.</summary>
        private static void Place(UIElement part, double x, double width, double top, double line) => part.Arrange(new Rect(
            Math.Max(0, x), top + Math.Max(0, Math.Floor((line - part.DesiredSize.Height) / 2)), Math.Max(0, width), part.DesiredSize.Height));
    }

    private sealed class BoardTile : Border
    {
        private readonly PinBoard _board;
        private readonly StackPanel _face = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Image? _icon;
        private readonly Viewbox? _plate;
        private readonly TextBlock _label = new()
        {
            FontSize = 15,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
        };
        private bool _picked;
        private IReadOnlyList<PinnedItem>? _preview;

        public BoardTile(IStartTile tile, PinBoard board)
        {
            Tile = tile;
            _board = board;
            CornerRadius = new CornerRadius(8);
            BorderThickness = new Thickness(1);
            Cursor = Cursors.Hand;
            Focusable = true;
            FocusVisualStyle = null;
            SnapsToDevicePixels = true;
            if (tile is PinnedItem)
            {
                _icon = new Image();
                RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
                _face.Children.Add(_icon);
            }
            else
            {
                _plate = new Viewbox();
                _face.Children.Add(_plate);
            }
            _face.Children.Add(_label);
            Child = _face;
            MouseEnter += (_, _) => Paint();
            MouseLeave += (_, _) => Paint();
            Shape();
            Paint();
        }

        public IStartTile Tile { get; }

        public bool Picked
        {
            set
            {
                _picked = value;
                Paint();
            }
        }

        /// <summary>The name, and a folder's picture of its first apps, as they are now.</summary>
        public void Refresh()
        {
            _label.Text = Tile.Name;
            ToolTip = TipOf(Tile);
            AutomationProperties.SetName(this, Tile.Name);
            if (Tile is PinFolder folder && _plate != null && (_preview == null || !_preview.SequenceEqual(folder.Preview)))
            {
                _preview = folder.Preview;
                _plate.Child = Plate(folder);
            }
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == TileGrid.ShownProperty) Shape();
        }

        /// <summary>Lays the icon and the name out for the size the tile is drawn at.</summary>
        private void Shape()
        {
            var size = TileGrid.GetShown(this);
            bool wide = size == TileSize.Wide;
            double icon = size switch
            {
                TileSize.Small => 26,
                TileSize.Large => 84,
                _ => 42,
            };
            _face.Orientation = wide ? Orientation.Horizontal : Orientation.Vertical;
            _face.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            var iconMargin = wide ? new Thickness(18, 0, 0, 0) : new Thickness(0);
            if (_icon != null)
            {
                (_icon.Width, _icon.Height, _icon.Margin) = (icon, icon, iconMargin);
                _icon.SetBinding(Image.SourceProperty,
                    new Binding(size == TileSize.Large ? "Item.JumboIcon" : "Item.ExtraLargeIcon") { Source = Tile });
            }
            if (_plate != null) (_plate.Width, _plate.Height, _plate.Margin) = (icon, icon, iconMargin);

            _label.Visibility = size == TileSize.Small ? Visibility.Collapsed : Visibility.Visible;
            _label.FontSize = size == TileSize.Large ? 17 : wide ? 16 : 15;
            _label.TextAlignment = wide ? TextAlignment.Left : TextAlignment.Center;
            _label.TextWrapping = wide ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _label.MaxHeight = wide ? 44 : double.PositiveInfinity;
            _label.Width = wide ? 120 : double.NaN;
            _label.MaxWidth = wide ? double.PositiveInfinity : size == TileSize.Large ? 180 : 86;
            _label.VerticalAlignment = wide ? VerticalAlignment.Center : VerticalAlignment.Top;
            _label.Margin = wide ? new Thickness(14, 0, 8, 0) : new Thickness(4, size == TileSize.Large ? 12 : 7, 4, 0);
        }

        private void Paint()
        {
            Background = _picked ? _board._pickedFill : IsMouseOver ? TileHover : TileFill;
            BorderBrush = _picked ? _board._pickedLine : TileLine;
            BorderThickness = new Thickness(_picked ? 2 : 1);
        }
    }

    /// <summary>
    /// The empty places on the board, drawn faintly under the tiles. Rows past the ones the menu shows without scrolling
    /// are fainter still, under a dashed line.
    /// </summary>
    private sealed class Cells : FrameworkElement
    {
        private static readonly Brush ScrolledFill = Ui.Brush(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF));
        private static readonly Pen FoldLine = Frozen(new Pen(Ui.Brush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 2)
        {
            DashStyle = new DashStyle(new double[] { 3, 3 }, 0),
        });

        public int Columns { get; private set; }

        public int Rows { get; private set; }

        /// <summary>How many rows the menu shows without scrolling.</summary>
        public int Fold { get; private set; }

        public void Show(int columns, int rows, int fold)
        {
            if (columns == Columns && rows == Rows && fold == Fold) return;
            (Columns, Rows, Fold) = (columns, rows, fold);
            Width = columns * TileGrid.CellWidth;
            Height = rows * TileGrid.CellHeight;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            const double inset = 4;
            for (int row = 0; row < Rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    drawing.DrawRoundedRectangle(row < Fold ? CellFill : ScrolledFill, null, new Rect(
                        (column * TileGrid.CellWidth) + inset, (row * TileGrid.CellHeight) + inset,
                        TileGrid.CellWidth - (2 * inset), TileGrid.CellHeight - (2 * inset)), 8, 8);
                }
            }
            if (Fold < Rows)
            {
                double y = Fold * TileGrid.CellHeight;
                drawing.DrawLine(FoldLine, new Point(inset, y), new Point((Columns * TileGrid.CellWidth) - inset, y));
            }
        }

        private static Pen Frozen(Pen pen)
        {
            pen.Freeze();
            return pen;
        }
    }
}
