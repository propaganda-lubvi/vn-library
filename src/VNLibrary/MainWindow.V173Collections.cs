using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// TV Mode › My Collections (Wallpaper view). v1.73: captions below the tiles, a member row under the heading, Down / Up between them.
/// v1.74 refresh (the reference layout):
/// <list type="bullet">
/// <item><b>The collection rail</b>: one plain row of large portrait tiles at even spacing (no carousel wrap, no smaller or dimmed neighbours),
/// ending in a dashed <b>+ New</b> tile (the page's one create action; the header + is hidden here). Name and a smaller muted count under each
/// tile, the selected name in the accent colour; focus is a complete accent outline with room on all four sides.</item>
/// <item><b>Tiles</b>: one cover for one title, two distinct covers side by side for two, a 2×2 mosaic for three (the fourth cell left quiet)
/// and for four or more; an empty collection is a neutral tile. Built-in collections carry a small icon badge in the upper right; All games
/// is a mosaic without one; manual collections are identified by their artwork alone.</item>
/// <item><b>Header</b> under a thin divider: the selected collection's full name (serif) and count on the left, Open (primary), Rename (only
/// for your own collections) and ⋯ (the collection menu, where it has more than Open) on the right.</item>
/// <item><b>Titles row</b>: the selected collection's covers with their names below (… when long), scrolling sideways; an empty collection
/// shows a one-line note. Down from a tile enters it, Up returns to the same tile; Right past the last cover reaches the header actions.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private const double ColTileW = 196, ColTileH = 276, ColCapRowH = 70, ColMemberW = 128, ColMemberH = 184, ColMemberGap = 22, ColMemberNameH = 34;
    private const int ColMembersMax = 40;

    /// <summary>v1.74 the rail's last tile: creates a collection (the existing create-and-name flow). Not a collection.</summary>
    private sealed class ColNewTile { public static readonly ColNewTile Instance = new(); public override string ToString() => "New collection"; }

    private Border? _colMembersHost;
    private ScrollViewer? _colMembersScroll;
    private StackPanel? _colMembersRow;
    private TextBlock? _colMembersEmpty, _colHeadName, _colHeadCount;
    private StackPanel? _colHeadActs;
    private Button? _colOpen, _colRename, _colMore;
    private Guid? _colMembersFor;
    private bool _colMembersBuilt;
    private readonly Dictionary<string, int> _colMemberLast = new();
    private GridLength? _colCapLaneH;
    private Brush? _wallShadeOther;
    private bool _colShadeHooked;

    /// <summary>v1.74 the fade starts a lead-in above the rail's tiles (never cut by its row: at most the rows under the header) and ends at the
    /// bottom, so its top is transparent and nothing marks a line across the art.</summary>
    private double ColShadeHeight()
    {
        double avail = TvScaled.ActualHeight - (TvScaled.RowDefinitions[0].ActualHeight);
        if (_wallClip is not { IsVisible: true } || avail <= 0) return Math.Max(200, avail > 0 ? avail * 0.7 : 900);
        double top;
        try { top = _wallClip.TranslatePoint(new Point(0, 0), TvScaled).Y; } catch (InvalidOperationException) { return avail * 0.7; }
        return Math.Clamp(TvScaled.ActualHeight - top + 240, 200, avail);
    }
    private static readonly Brush ColShade = MakeColShade();
    private static Brush MakeColShade()
    {
        var stops = new GradientStopCollection();
        for (int s = 0; s <= 12; s++)
        {
            // reaches most of its strength by the tiles' labels (about half way down), then deepens gently to the bottom
            double t = s / 12.0, u = Math.Min(1, t * 1.7), e = u * u * (3 - 2 * u) * 0.82 + 0.18 * t;
            stops.Add(new GradientStop(Color.FromArgb((byte)(0xC8 * e), 0x0C, 0x0A, 0x10), t));
        }
        var b = new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1)); b.Freeze(); return b;
    }
    private static readonly System.Windows.Media.Effects.DropShadowEffect ColTextShadow = MakeColTextShadow();
    private static System.Windows.Media.Effects.DropShadowEffect MakeColTextShadow()
    { var e = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.75, Color = Color.FromRgb(0x05, 0x06, 0x0C) }; e.Freeze(); return e; }

    /// <summary>The picture part of a collection tile on the Desktop page (v1.73 rules: automatic collections show their icon).</summary>
    private UIElement ColTileArt(CollectionTile t, bool tv)
    {
        bool automatic = t.BuiltIn && t.Id is not null; // All games (Id null) keeps its mosaic
        if (automatic) return ColIconArt(t.Glyph ?? "", tv);
        if (t.Games.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            empty.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 46 : 32, Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.8 });
            empty.Children.Add(new TextBlock { Text = "Empty", FontSize = tv ? 19 : 13, Margin = new Thickness(0, 10, 0, 0), Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center });
            return new Border { Background = (Brush)FindResource("T_B30E0A0B"), BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0), Child = empty };
        }
        var distinct = ColDistinct(t);
        return BuildMosaic(distinct, tv);
    }

    /// <summary>Distinct covers only (a title listed twice, or two editions sharing one picture file, never fills two cells).</summary>
    private static List<EntryViewModel> ColDistinct(CollectionTile t) => t.Games.GroupBy(g => g.Model.EffectiveCoverFile ?? g.Id.ToString()).Select(gr => gr.First()).ToList();

    /// <summary>An automatic collection on the Desktop page: its own symbol, large, on the theme's raised surface with a soft accent wash.</summary>
    private UIElement ColIconArt(string glyph, bool tv)
    {
        var accent = (FindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x8F, 0xB8, 0xE8);
        var wash = new LinearGradientBrush(Color.FromArgb(0x40, accent.R, accent.G, accent.B), Color.FromArgb(0x08, accent.R, accent.G, accent.B), 90);
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 78 : 44, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        return new Grid { Background = (Brush)FindResource("T_B30E0A0B"), Children = { new Border { Background = wash }, icon } };
    }

    /// <summary>v1.74 the TV tile's picture: 0 → neutral, 1 → one cover, 2 → two side by side, 3 → one full-height cover on the left and two
    /// stacked on the right (v1.79; 1.74–1.78: 2×2 with the last cell quiet), 4+ → 2×2. Each title once.</summary>
    private UIElement ColTvTileArt(CollectionTile t)
    {
        var covers = ColDistinct(t).Take(4).ToList();
        var surface = (Brush)FindResource("T_B30E0A0B");
        if (covers.Count == 0)
        {
            var g0 = new Grid { Background = surface };
            if (!ColAutomatic(t) && t.Id is not null)
            {
                // v1.79 an empty manual collection (stays in the overview so games can be added): a clear collection icon
                var accent = (FindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x8F, 0xB8, 0xE8);
                g0.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(0x33, accent.R, accent.G, accent.B), Color.FromArgb(0x08, accent.R, accent.G, accent.B), 90) });
                var ic = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 64, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                ic.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
                AutomationProperties.SetName(ic, "Empty collection icon");
                g0.Children.Add(ic);
                return g0;
            }
            g0.Children.Add(new TextBlock { Text = t.BuiltIn && t.Glyph is { } gl ? gl : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 40, Opacity = 0.35,
                Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            return g0;
        }
        var grid = new Grid { Background = surface };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition());
        var cells = CollectionMosaic.Cells(covers.Count); // v1.79 the shared rule: 3 = one tall on the left, two stacked on the right
        for (int i = 0; i < cells.Count; i++)
        {
            var (c, r, cs, rs) = cells[i];
            UIElement cell = covers[i].Cover is not null && !covers[i].CoverIsPlaceholder ? BoundCover(covers[i])
                : new Border { Background = (Brush)FindResource("T_CC150F11"), Child = new TextBlock { Text = covers[i].Title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis,
                    TextAlignment = TextAlignment.Center, FontStyle = FontStyles.Italic, FontFamily = (FontFamily)FindResource("SerifHeadingFont"), FontSize = 17, Margin = new Thickness(8, 12, 8, 8), Foreground = (Brush)FindResource("T_FFEADFD9") } };
            if (cell is Image img) RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var host = new Border { Child = cell, ClipToBounds = true, Margin = new Thickness(c == 0 || cs == 2 ? 0 : 1.5, r == 0 || rs == 2 ? 0 : 1.5, c == 1 || cs == 2 ? 0 : 1.5, r == 1 || rs == 2 ? 0 : 1.5) };
            Grid.SetColumn(host, c); Grid.SetRow(host, r); Grid.SetColumnSpan(host, cs); Grid.SetRowSpan(host, rs);
            grid.Children.Add(host);
        }
        return grid;
    }

    private Style? _colNameStyle;

    /// <summary>The tile's name: the accent colour while its tile is the selection (the tile button's ItemStatus), else the light text colour.</summary>
    private Style ColNameStyle()
    {
        if (_colNameStyle is not null) return _colNameStyle;
        var st = new Style(typeof(TextBlock));
        st.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("T_FFF8F1EC")));
        var tr = new DataTrigger { Binding = new Binding("(AutomationProperties.ItemStatus)") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) }, Value = "selected" };
        tr.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("AccentBrush")));
        st.Triggers.Add(tr);
        return _colNameStyle = st;
    }

    /// <summary>A Wallpaper-view collection card: the tile (rounded, clipped) over its caption row (name, then a smaller muted count).</summary>
    private UIElement ColWallFace(CollectionTile t)
    {
        var face = new Grid();
        face.RowDefinitions.Add(new RowDefinition());
        face.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ColCapRowH) });
        var tile = new Grid();
        tile.Children.Add(ColTvTileArt(t));
        if (t.BuiltIn && t.Id is not null && t.Glyph is { } bg) tile.Children.Add(ColBadge(bg, HorizontalAlignment.Right, Brushes.White)); // built-in: a small readable badge
        else if (t.Glyph is { } glyph && !t.BuiltIn) tile.Children.Add(ColBadge(glyph, HorizontalAlignment.Right, (Brush)FindResource("AccentBrush"))); // own smart collection
        if (t.Pinned) tile.Children.Add(ColBadge("", HorizontalAlignment.Left, Brushes.White));
        var clip = new Border { Child = tile, CornerRadius = new CornerRadius(9) };
        Controls.RoundClip.SetRadius(clip, 9);
        face.Children.Add(clip);
        var name = new TextBlock { Text = t.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Style = ColNameStyle(), Tag = "colname" };
        var count = new TextBlock { Text = t.Count == 0 && t.Id is not null && !ColAutomatic(t) ? "0 games" : CollectionMosaic.CountText(t.Count), FontSize = 18, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.75 }; // v1.79 an empty manual collection: "0 games"
        count.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        var cap = new StackPanel { Margin = new Thickness(1, 12, 2, 0), Children = { name, count }, Effect = ColTextShadow };
        Grid.SetRow(cap, 1);
        face.Children.Add(cap);
        return face;
    }

    /// <summary>v1.74 the "+ New" tile's face: a dashed rounded outline on a light glass fill, + and "New" in the middle; no caption.</summary>
    private UIElement ColNewFace()
    {
        var face = new Grid();
        face.RowDefinitions.Add(new RowDefinition());
        face.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ColCapRowH) });
        var dash = new Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 3 }, Stroke = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)) };
        var plus = new TextBlock { Text = "+", FontSize = 50, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var label = new TextBlock { Text = "New", FontSize = 24, Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Style = ColNameStyle() };
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { plus, label } };
        face.Children.Add(new Grid { Children = { dash, mid } });
        return face;
    }

    private Border ColBadge(string glyph, HorizontalAlignment side, Brush fg) => new()
    {
        HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10), Width = 38, Height = 38, CornerRadius = new CornerRadius(19),
        Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x0C, 0x0E)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
        Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 17, Foreground = fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    // ---------- the header and the titles row ----------

    private Button ColHeadButton(string text, string tag, string name, bool primary, Action run)
    {
        var b = new Button { Style = (Style)FindResource(primary ? "TvAccentButton" : "TvButton"), Tag = tag, Height = 58, FontSize = 22, Padding = new Thickness(26, 0, 26, 0), Margin = new Thickness(18, 0, 0, 0),
            Content = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => run();
        return b;
    }

    private void EnsureColMembers()
    {
        if (_colMembersBuilt || _wallBody is null) return;
        _colMembersBuilt = true;
        _wallBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // the divider and the selected collection's header (name · count | Open · Rename · ⋯)
        var divider = new Border { Height = 1, Margin = new Thickness(14, 6, 14, 0), Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)) };
        _colHeadName = new TextBlock { FontSize = 54, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Bottom };
        _colHeadName.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        _colHeadName.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        AutomationProperties.SetName(_colHeadName, "Selected collection");
        _colHeadCount = new TextBlock { FontSize = 24, Margin = new Thickness(22, 0, 0, 9), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Bottom, TextWrapping = TextWrapping.NoWrap };
        _colHeadCount.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        var title = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_colHeadCount, Dock.Right);
        // the count stays beside the name: a long name is cut with … first
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _colHeadName, _colHeadCount } };
        title.Children.Add(nameRow);
        _colOpen = ColHeadButton("Open", "colopen", "Open collection", true, () => { if (WallSelectedData is CollectionTile t) { Log.Info($"My Collections: Open '{t.Name}' (header)"); EnterTvCollection(t.Id); } });
        _colRename = ColHeadButton("Rename", "colrename", "Rename collection", false, () => ColRenameSelected("header"));
        _colMore = ColHeadButton("⋯", "colmore", "Collection menu", false, () => ColMoreClick("button"));
        _colMore.Padding = new Thickness(22, 0, 22, 0);
        _colHeadActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _colOpen, _colRename, _colMore }, Tag = "colheadacts" };
        AutomationProperties.SetName(_colHeadActs, "Collection actions");
        var head = new Grid { Margin = new Thickness(14, 18, 14, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_colHeadActs, 1);
        head.Children.Add(title); head.Children.Add(_colHeadActs);
        AutomationProperties.SetName(head, "Collection header");
        // the titles: covers with their names below
        _colMembersRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 14, 14, 10) }; // the outline's room (ring 8 + 4)
        AutomationProperties.SetName(_colMembersRow, "Collection titles");
        _colMembersScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, CanContentScroll = false, Content = _colMembersRow };
        _colMembersEmpty = new TextBlock { FontSize = 22, Margin = new Thickness(14, 14, 0, 20), TextWrapping = TextWrapping.Wrap, MaxWidth = 900, Visibility = Visibility.Collapsed, Opacity = 0.85 };
        _colMembersEmpty.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        AutomationProperties.SetName(_colMembersEmpty, "Collection empty note");
        // a fixed height for the titles area (covers, names and the outline's room), so the rail never moves when an empty collection is selected
        var titles = new Grid { Height = 14 + ColMemberH + ColMemberNameH + 10, Children = { _colMembersScroll, _colMembersEmpty } };
        _colMembersEmpty.VerticalAlignment = VerticalAlignment.Top; _colMembersEmpty.HorizontalAlignment = HorizontalAlignment.Left;
        var stack = new StackPanel { Children = { divider, head, titles } };
        _colMembersHost = new Border { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, Child = stack, Tag = "colmembers" };
        AutomationProperties.SetName(_colMembersHost, "Collection titles row");
        Grid.SetRow(_colMembersHost, 2);
        _wallBody.Children.Add(_colMembersHost);
    }

    /// <summary>v1.74 Rename (header button): your own collection's existing rename flow; the same tile stays selected.</summary>
    private void ColRenameSelected(string how)
    {
        if (WallSelectedData is not CollectionTile { Id: Guid id } t) return;
        bool smart = _vm.SmartRules.Get(id) is not null, manual = _vm.Collections.Get(id) is not null;
        if (!smart && !manual) return;
        Log.Info($"My Collections: Rename '{t.Name}' ({how})");
        void Back() => OpenTvCollectionsPage(id, "renamed");
        if (smart) RenameSmart(id, Back); else { RenameCollection(id); Back(); }
    }

    /// <summary>v1.83.1 ⋯ (A or a click): the selected collection's menu.</summary>
    private void ColMoreClick(string how)
    {
        var sel = _wallItems.ElementAtOrDefault(_wallIndex);
        Log.Info($"My Collections: ⋯ ({how}) on {(sel?.DataContext is CollectionTile ct ? $"'{ct.Name}'" : sel?.DataContext?.GetType().Name ?? "nothing")} (index {_wallIndex} of {_wallItems.Count})");
        if (sel is not { DataContext: CollectionTile }) return;
        // closing its menu (B) comes back to ⋯ while it is still there (else the selected tile)
        OpenTvCollectionMenu(sel, onClose: () => Dispatcher.BeginInvoke(() =>
        {
            SyncColMembers();
            if (_colMore is { IsVisible: true }) ColFocus(_colMore, "collection menu closed"); else FocusWall(null, "collection menu closed");
            Log.Info($"My Collections: menu closed → {PadNavigator.DescribeFocus(this)}");
        }, System.Windows.Threading.DispatcherPriority.Loaded));
    }

    private bool ColOwn(CollectionTile t) => t.Id is Guid id && (_vm.Collections.Get(id) is not null || _vm.SmartRules.Get(id) is not null);
    /// <summary>The collection menu has more than Open / New collection (Share, Pin, Rename, Delete…).</summary>
    private bool ColHasMenu(CollectionTile t) => ColOwn(t) || t.Id is not null && t.Games.Count > 0;

    /// <summary>Shows (or hides) the header and titles row for the page and the selected tile. Cheap when nothing changed.</summary>
    private void SyncColMembers(bool force = false)
    {
        bool on = _tv && WallPage == "Collections" && _wallHost is { Visibility: Visibility.Visible } && _wallItems.Count > 0;
        SyncColCaptionLane(on);
        // the page's soft bottom fade reaches up past the tile captions here (two rows); the other pages keep the 1.57 height
        if (_wallShade is not null)
        {
            // v1.74 a deeper, longer fade here (two rows of labels over any wallpaper): eased stops, transparent at its top (no visible edge
            // across the art), about 80 % at the bottom; the other pages keep the 1.57 fade
            double h = on ? ColShadeHeight() : WallPH + 44 + WallCapH + 200;
            if (Math.Abs(_wallShade.Height - h) > 0.5) _wallShade.Height = h;
            if (on && !_colShadeHooked && _wallClip is not null) { _colShadeHooked = true; _wallClip.LayoutUpdated += (_, _) => { if (WallPage == "Collections" && _wallShade is { } ws && Math.Abs(ws.Height - ColShadeHeight()) > 1) ws.Height = ColShadeHeight(); }; }
            _wallShadeOther ??= _wallShade.Background;
            var want = on ? ColShade : _wallShadeOther;
            if (!ReferenceEquals(_wallShade.Background, want)) _wallShade.Background = want;
            if (on && _wallShade.Visibility != Visibility.Visible) _wallShade.Visibility = Visibility.Visible; // v1.74 Muted too (its corner gradient doesn't reach the middle of the rail)
        }
        if (!on) { if (_colMembersHost is { Visibility: Visibility.Visible }) _colMembersHost.Visibility = Visibility.Collapsed; return; }
        EnsureColMembers();
        _colMembersHost!.Visibility = Visibility.Visible;
        _colMembersHost.LayoutTransform = _mutedWallApplied ? MutedWallScale : Transform.Identity;
        double k = _mutedWallApplied ? MutedWallK : 1;
        double w = Math.Max(400, (_wallHost!.ActualWidth > 0 ? _wallHost.ActualWidth : 1600) / k - 24);
        if (Math.Abs(_colMembersHost.Width - w) > 0.5 || double.IsNaN(_colMembersHost.Width)) _colMembersHost.Width = w;
        var sel = WallSelectedData;
        if (sel is ColNewTile)
        {
            if (!force && _colMembersFor == Guid.Empty && (string?)_colMembersRow!.Tag == "new") return;
            bool hadNewFocus = _colMembersRow!.IsKeyboardFocusWithin;
            _colMembersFor = Guid.Empty; _colMembersRow.Tag = "new";
            _colHeadName!.Text = "New collection"; _colHeadCount!.Text = "";
            _colOpen!.Visibility = _colRename!.Visibility = _colMore!.Visibility = Visibility.Collapsed;
            _colMembersRow.Children.Clear();
            _colMembersScroll!.Visibility = Visibility.Collapsed;
            _colMembersEmpty!.Visibility = Visibility.Visible;
            _colMembersEmpty.Text = "Create a collection and name it. Add titles from a game's menu (X › Collections).";
            if (hadNewFocus) FocusWall(null, "titles row rebuilt");
            return;
        }
        if (sel is not CollectionTile t) return;
        var key = t.Id ?? Guid.Empty;
        string sig = $"{key}:{t.Name}:{t.Count}:{string.Join(",", t.Games.Take(ColMembersMax).Select(g => g.Id.ToString("N")[..6]))}";
        // the header follows the selection at once (cheap); the covers only when the collection or its titles changed
        _colHeadName!.Text = t.Name; _colHeadCount!.Text = t.Count == 0 && t.Id is not null && !ColAutomatic(t) ? "0 games" : CollectionMosaic.CountText(t.Count); // v1.79
        _colOpen!.Visibility = Visibility.Visible;
        _colRename!.Visibility = ColOwn(t) ? Visibility.Visible : Visibility.Collapsed;
        _colMore!.Visibility = ColHasMenu(t) ? Visibility.Visible : Visibility.Collapsed;
        if (!force && _colMembersFor == key && (string?)_colMembersRow!.Tag == sig) return;
        bool hadFocus = _colMembersRow!.IsKeyboardFocusWithin;
        _colMembersFor = key; _colMembersRow.Tag = sig;
        _colMembersRow.Children.Clear();
        foreach (var g in t.Games.Take(ColMembersMax))
        {
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "colmember", DataContext = g, Width = ColMemberW, Height = ColMemberH,
                Content = WallCoverFace(nameof(EntryViewModel.Cover), nameof(EntryViewModel.Title), entryBadges: false) };
            AutomationProperties.SetName(b, $"{g.Title} (in {t.Name})");
            b.Click += (_, _) => { PadNavigator.SetFocus(b); TvCoverAccept(g, b); };
            var name = new TextBlock { Text = g.Title, FontSize = 18, Width = ColMemberW, Margin = new Thickness(1, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Tag = "colmembername" };
            name.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            var cell = new StackPanel { Margin = new Thickness(0, 0, ColMemberGap, 0), Children = { b, name } };
            b.GotFocus += (_, _) => { cell.BringIntoView(new Rect(-14, 0, ColMemberW + 28, ColMemberH)); _colMemberLast[key.ToString()] = ColMemberButtons().IndexOf(b); };
            _colMembersRow.Children.Add(cell);
        }
        bool empty = t.Games.Count == 0;
        _colMembersScroll!.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _colMembersEmpty!.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _colMembersEmpty.Text = t.BuiltIn && t.Id is not null
            ? "Nothing here right now. Titles appear on their own when they match."
            : "This collection is empty. Add a title from its menu (X › Collections).";
        _colMembersScroll.ScrollToHorizontalOffset(0);
        Log.Info($"My Collections: '{t.Name}' titles row {(empty ? "empty" : $"{_colMembersRow.Children.Count} cover(s)")}{(t.Games.Count > ColMembersMax ? $" of {t.Games.Count}" : "")}; actions Open{(ColOwn(t) ? ", Rename" : "")}{(ColHasMenu(t) ? ", ⋯" : "")}");
        if (hadFocus) FocusWall(null, "titles row rebuilt");
    }

    /// <summary>v1.74 the strip's caption lane (the other pages' title under the strip) gives way to the collection header on this page.</summary>
    private void SyncColCaptionLane(bool collections)
    {
        if (_wallCapLane is null || _wallBody is null || _wallBody.RowDefinitions.Count < 2) return;
        var row = _wallBody.RowDefinitions[1];
        if (collections)
        {
            if (_wallCapLane.Visibility != Visibility.Collapsed || row.Height.Value > 0)
            {
                _colCapLaneH ??= row.Height;
                _wallCapLane.Visibility = Visibility.Collapsed; row.Height = new GridLength(0);
            }
        }
        else if (_colCapLaneH is { } h)
        {
            _colCapLaneH = null;
            if (!_mtWallApplied) { _wallCapLane.Visibility = Visibility.Visible; row.Height = h; }
        }
    }

    private bool InColMembers(FrameworkElement? f) => f is not null && _colMembersRow is not null && _colMembersHost is { IsVisible: true } && _colMembersRow.IsAncestorOf(f);
    private bool InColHead(FrameworkElement? f) => f is not null && _colHeadActs is not null && _colMembersHost is { IsVisible: true } && _colHeadActs.IsAncestorOf(f);

    private List<Button> ColMemberButtons() => _colMembersRow?.Children.OfType<StackPanel>().Select(c => c.Children.OfType<Button>().FirstOrDefault()).OfType<Button>().Where(b => b.IsVisible).ToList() ?? [];
    private List<Button> ColHeadButtons() => _colHeadActs?.Children.OfType<Button>().Where(b => b.IsVisible).ToList() ?? [];

    private void ColFocus(Button b, string what)
    {
        PadNavigator.SetFocus(b); OnTvFocus(b);
        Cue(UiCue.Navigate, what);
        QueueTvHints();
    }

    /// <summary>Down from a collection tile: its titles row (the cover visited last in this collection, else the first); an empty collection
    /// (or + New) has none, so its header actions.</summary>
    private bool ColMembersDown()
    {
        SyncColMembers();
        var list = ColMemberButtons();
        if (list.Count == 0)
        {
            if (ColHeadButtons().FirstOrDefault() is { } open) { ColFocus(open, "collection actions"); Log.Info($"My Collections: Down on an empty collection → {PadNavigator.DescribeFocus(this)}"); }
            else Log.Info("My Collections: Down on + New: focus stays on the tile");
            return true;
        }
        int at = _colMembersFor is Guid k && _colMemberLast.TryGetValue(k.ToString(), out var i) ? Math.Clamp(i, 0, list.Count - 1) : 0;
        ColFocus(list[at], "collection titles");
        Log.Info($"My Collections: Down → title {at + 1} of {list.Count} ({PadNavigator.DescribeFocus(this)})");
        return true;
    }

    private bool ColMembersPad(FrameworkElement f, NavCommand cmd)
    {
        var list = ColMemberButtons();
        int at = list.IndexOf((Button)f);
        switch (cmd)
        {
            case NavCommand.Left or NavCommand.Right:
                int to = at + (cmd == NavCommand.Right ? 1 : -1);
                if (to >= 0 && to < list.Count) ColFocus(list[to], "collection titles");
                else if (cmd == NavCommand.Right && ColHeadButtons().FirstOrDefault() is { } open) { ColFocus(open, "collection actions"); Log.Info("My Collections: Right past the last title → header actions"); }
                return true;
            case NavCommand.Up:
            case NavCommand.Back:
                FocusWall(null, cmd == NavCommand.Up ? "Up from the collection's titles" : "B from the collection's titles");
                Log.Info($"My Collections: {cmd} → {PadNavigator.DescribeFocus(this)}");
                return true;
            case NavCommand.Down: return true;
            case NavCommand.Accept: if (f.DataContext is EntryViewModel a) TvCoverAccept(a, f); return true;
            case NavCommand.Details: if (f.DataContext is EntryViewModel d) OpenTvDetails(d, "colmember", "Y on a collection's title"); return true;
            case NavCommand.Menu: OpenTvGameMenu(f); return true;
        }
        return false;
    }

    /// <summary>v1.74 the header actions: Left / Right along them (Left of the first: the last title, if any), Up the tile, Down the titles.</summary>
    private bool ColHeadPad(FrameworkElement f, NavCommand cmd)
    {
        var acts = ColHeadButtons();
        int at = acts.IndexOf((Button)f);
        switch (cmd)
        {
            case NavCommand.Left:
                if (at > 0) ColFocus(acts[at - 1], "collection actions");
                else if (ColMemberButtons().LastOrDefault() is { } last) ColFocus(last, "collection titles");
                return true;
            case NavCommand.Right: if (at >= 0 && at < acts.Count - 1) ColFocus(acts[at + 1], "collection actions"); return true;
            case NavCommand.Up: case NavCommand.Back: FocusWall(null, $"{cmd} from the collection actions"); return true;
            case NavCommand.Down: if (ColMemberButtons().Count > 0) ColMembersDown(); return true;
            case NavCommand.Details: case NavCommand.Menu: if (_colMore is { IsVisible: true }) ColMoreClick(cmd.ToString()); return true;
            // v1.83.1 A presses the focused action here: returning false let the old My Collections grid handler take A and drop it (⋯ was dead)
            case NavCommand.Accept: if (f is Button { IsEnabled: true } hb) PadNavigator.Activate(hb); return true;
        }
        return false;
    }

    /// <summary>Back from Details / the game menu opened on a title cover: that cover again (else its tile).</summary>
    private bool ColMemberRestore(EntryViewModel? vm)
    {
        if (WallPage != "Collections") return false;
        SyncColMembers();
        var b = ColMemberButtons().FirstOrDefault(x => ReferenceEquals(x.DataContext, vm) || x.DataContext is EntryViewModel e && e.Id == vm?.Id);
        if (b is null) return FocusWall(null, "restore (title gone)");
        TvRoot.UpdateLayout(); PadNavigator.SetFocus(b); OnTvFocus(b);
        return true;
    }

    private string DescribeColPage()
    {
        var sel = WallSelectedData;
        var t = sel as CollectionTile;
        var members = ColMemberButtons();
        string Box(FrameworkElement? e) { if (e is null || !e.IsVisible) return "-"; var r = e.TransformToAncestor(this).TransformBounds(new System.Windows.Rect(0, 0, e.ActualWidth, e.ActualHeight)); return $"{r.X:0},{r.Y:0},{r.Width:0},{r.Height:0}"; }
        var tiles = _wallItems.Select(b => b.DataContext is CollectionTile ct ? $"{ct.Name}={ct.Count}" : b.DataContext is ColNewTile ? "+New" : "?");
        var lefts = _wallItems.Where(b => b.IsVisible).Select(b => { try { return b.TransformToAncestor(this).TransformBounds(new System.Windows.Rect(b.RenderSize)); } catch (InvalidOperationException) { return Rect.Empty; } }).Where(r => !r.IsEmpty).ToList();
        var steps = lefts.Zip(lefts.Skip(1), (a, b) => b.Left - a.Left).Select(x => x.ToString("0")).Distinct();
        var sizes = lefts.Select(r => $"{r.Width:0}x{r.Height:0}").Distinct();
        var names = _colMembersRow?.Children.OfType<StackPanel>().Select(c => c.Children.OfType<TextBlock>().FirstOrDefault()).OfType<TextBlock>().Select(n =>
        {
            var probe = new TextBlock { Text = n.Text, FontSize = n.FontSize, FontFamily = n.FontFamily }; probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width > n.ActualWidth + 0.5 ? $"{n.Text}(…)" : n.Text;
        }) ?? [];
        string acts = string.Join(",", ColHeadButtons().Select(b => AutomationProperties.GetName(b)));
        return $"selected '{(sel is ColNewTile ? "+New" : t?.Name)}' ({t?.Count}); tiles [{string.Join(", ", tiles)}] sizes [{string.Join(",", sizes)}] steps [{string.Join(",", steps)}] ring {_wallRing?.Ring}; " +
               $"header '{_colHeadName?.Text}' '{_colHeadCount?.Text}' acts [{acts}]; titles [{string.Join(", ", names)}] empty '{(_colMembersEmpty?.IsVisible == true ? _colMembersEmpty.Text : "")}'; " +
               $"strip {Box(_wallClip)} header {Box(_colHeadActs)} members {Box(_colMembersHost)} caption lane {_wallCapLane?.Visibility} shade {_wallShade?.Visibility} {_wallShade?.ActualHeight:0}/{_wallShade?.Height:0} {(ReferenceEquals(_wallShade?.Background, ColShade) ? "col" : "other")} vis {_wallShade?.IsVisible} op {_wallShade?.Opacity} top {(_wallShade is { IsVisible: true } ws ? ws.TranslatePoint(new Point(0, 0), this).Y : -1):0} headplus {TvHeadNew.Visibility} window {ActualWidth:0}x{ActualHeight:0}; focus {PadNavigator.DescribeFocus(this)}";
    }
}
