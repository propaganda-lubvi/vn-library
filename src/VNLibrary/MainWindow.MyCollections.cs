using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.25 My Collections as a full in-app experience: the same tiles (a mosaic of real covers, the name and the game count) in TV
/// Mode and on the desktop; an opened collection shows its header first and then its poster rows fade in row by row (any press
/// skips the rest; the first cover takes input at once); B returns to the exact tile and the overview's scroll position.
/// </summary>
public partial class MainWindow
{
    /// <summary>One tile: <see cref="Id"/> null = All games.</summary>
    private sealed record CollectionTile(Guid? Id, string Name, IReadOnlyList<EntryViewModel> Games, int Count, bool Showing, string? Rule = null, string? Glyph = null,
        bool BuiltIn = false, bool Pinned = false, DateTime? Created = null);

    private List<CollectionTile> CollectionTiles()
    {
        // v1.29 order: All games, Favorites, then the user's collections (manual and smart; pinned first, then by the chosen sort),
        // then the other built-in smart collections (TV shows those in a collapsed "Smart collections" section).
        var ids = _vm.Entries.Select(x => x.Id).ToHashSet();
        var pinned = S.Settings.PinnedCollections;
        var list = new List<CollectionTile> { new(null, "All games", _vm.Entries.ToList(), _vm.Entries.Count, !_vm.HasActiveCollection, BuiltIn: true) };
        CollectionTile Builtin(SmartCollections.Smart s)
        {
            s = SmartCollections.For(s, GamesActive); // v1.65 Game Shelf: Playing, game descriptions
            var games = _vm.Entries.Where(e => _vm.InCollection(s.Id, e)).ToList();
            return new(s.Id, s.Name, games, games.Count, _vm.ActiveCollectionId == s.Id, s.Rule, s.Glyph, BuiltIn: true);
        }
        list.Add(Builtin(SmartCollections.Favorites));
        var mine = new Dictionary<Guid, CollectionTile>();
        foreach (var c in _vm.Collections.Items)
        {
            var games = c.Entries.Select(e => _vm.Entries.FirstOrDefault(x => x.Id == e)).OfType<EntryViewModel>().ToList();
            mine[c.Id] = new(c.Id, c.Name, games, _vm.Collections.Count(c.Id, ids), _vm.ActiveCollectionId == c.Id, Pinned: pinned.Contains(c.Id), Created: c.CreatedUtc);
        }
        // v1.26 the user's own smart collections (their rule is shown on the tile)
        foreach (var r in _vm.SmartRules.Items)
        {
            var games = _vm.Entries.Where(e => _vm.InCollection(r.Id, e)).ToList();
            mine[r.Id] = new(r.Id, r.Name, games, games.Count, _vm.ActiveCollectionId == r.Id, r.Filter.RuleText(_vm.TagName), "\uE945", Pinned: pinned.Contains(r.Id), Created: r.CreatedUtc);
        }
        foreach (var id in CollectionOrder.Arrange(mine.Values.Select(t => new CollectionOrder.Item(t.Id!.Value, t.Name, t.Created ?? default)), S.Settings.CollectionSort, pinned))
            list.Add(mine[id]);
        foreach (var s in SmartCollections.All.Where(s => s.Id != SmartCollections.Favorites.Id)) list.Add(Builtin(s));
        return list;
    }

    /// <summary>A tile button (TV: couch size with the TV cover focus ring; Desktop: smaller, the desktop focus visuals).</summary>
    private Button BuildCollectionTile(CollectionTile t, bool tv)
    {
        double w = tv ? 250 : 260, h = tv ? 356 : 170; // v1.27 TV: poster-shaped tiles (a 2 × 2 mosaic of covers keeps their shape)
        var face = new Grid { ClipToBounds = true };
        face.Children.Add(ColTileArt(t, tv)); // v1.73 automatic collections: their icon; others: cover, mosaic (no repeats) or Empty
        face.Children.Add(new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, Padding = tv ? new Thickness(18, 34, 18, 14) : new Thickness(14, 28, 14, 10),
            Background = new LinearGradientBrush(Color.FromArgb(0, 0x12, 0x0D, 0x0F), Color.FromArgb(0xF2, 0x12, 0x0D, 0x0F), 90),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = t.Name, FontSize = tv ? 25 : 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = t.Name },
                    new TextBlock { Text = CollectionMosaic.CountText(t.Count) + (t.Showing ? " · showing" : ""), FontSize = tv ? 18 : 13, // v1.73 no rule text (it was cut: "Local (non-Ste…)")
                        TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xDF, 0xD9)), Margin = new Thickness(0, 2, 0, 0) },
                },
            },
        });
        var b = new Button
        {
            Width = w, Height = h, Margin = tv ? new Thickness(0, 0, 34, 34) : new Thickness(0, 0, 22, 22), Content = face, Tag = "colcard", DataContext = t,
            Style = (Style)FindResource(tv ? "TvCover" : "CollectionTileButton"),
        };
        if (t.Glyph is { } glyph && !t.BuiltIn) // smart (v1.73 own rules only: the built-in ones show their icon as the picture): a small badge saying it's a rule, not a hand-made list
            face.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10), Width = tv ? 40 : 28, Height = tv ? 40 : 28,
                CornerRadius = new CornerRadius(tv ? 20 : 14), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x0C, 0x0E)), BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 18 : 13, Foreground = (Brush)FindResource("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                ToolTip = "Smart collection: " + t.Rule,
            });
        if (t.Pinned) // v1.29 a pinned collection of the user's: a small pin at the top left
            face.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10), Width = tv ? 40 : 28, Height = tv ? 40 : 28,
                CornerRadius = new CornerRadius(tv ? 20 : 14), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x0C, 0x0E)), BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = "\uE718", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 17 : 12, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                ToolTip = "Pinned",
            });
        System.Windows.Automation.AutomationProperties.SetName(b, $"{t.Name}, {CollectionMosaic.CountText(t.Count)}{(t.Rule is { } r2 ? $", smart: {r2}" : "")}{(t.Pinned ? ", pinned" : "")}{(t.Showing ? ", showing" : "")}");
        return b;
    }

    /// <summary>Real covers (1 fills, 2 side by side, 3 = one large and two small, 4 = 2 × 2); a missing cover is a title card; none: the collection icon.</summary>
    private UIElement BuildMosaic(IReadOnlyList<EntryViewModel> games, bool tv)
    {
        var shown = games.Take(4).ToList();
        if (shown.Count == 0)
            return new Grid
            {
                Background = (Brush)FindResource("T_B30E0A0B"),
                Children = { new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 54 : 38, Foreground = (Brush)FindResource("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, tv ? 40 : 30) } },
            };
        var grid = new Grid { Background = (Brush)FindResource("T_B30E0A0B") };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition());
        var cells = CollectionMosaic.Cells(shown.Count);
        for (int i = 0; i < cells.Count; i++)
        {
            var (c, r, cs, rs) = cells[i];
            var g = shown[i];
            // Bound, so artwork that arrives late (decoded off the UI thread) replaces the placeholder on the tile.
            UIElement cell = g.Cover is not null && !g.CoverIsPlaceholder
                ? BoundCover(g)
                : new Border
                {
                    Background = (Brush)FindResource("T_CC150F11"),
                    Child = new TextBlock { Text = g.Title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, TextAlignment = TextAlignment.Center, FontStyle = FontStyles.Italic,
                        FontFamily = (FontFamily)FindResource("SerifHeadingFont"), FontSize = tv ? 19 : 13.5, Margin = new Thickness(10, tv ? 16 : 12, 10, 10), VerticalAlignment = VerticalAlignment.Top, Foreground = (Brush)FindResource("T_FFEADFD9") }, // top: the tile's label is at the bottom
                };
            if (cell is Image img) RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var host = new Border { Child = cell, Margin = new Thickness(c == 0 && cs == 1 ? 0 : 1, r == 0 ? 0 : 1, c == 0 && cs == 1 ? 1 : 0, r == 0 && rs == 1 ? 1 : 0), ClipToBounds = true };
            Grid.SetColumn(host, c); Grid.SetRow(host, r); Grid.SetColumnSpan(host, cs); Grid.SetRowSpan(host, rs);
            grid.Children.Add(host);
        }
        return grid;
    }

    private static Image BoundCover(EntryViewModel g)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(EntryViewModel.Cover)) { Source = g });
        return img;
    }

    // ---------- TV: an opened collection ----------

    private bool _tvRevealPending;
    private readonly List<FrameworkElement> _tvRevealing = new();

    /// <summary>The header above the filters while a collection is shown in the TV Library.</summary>
    private void UpdateTvCollectionHead()
    {
        bool show = _tv && _tvPage == LibraryPage.Library && _vm.HasActiveCollection && !TvCollectionsOpen && !DiscoverOpen;
        TvCollectionHead.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        TvCollectionHeadName.Text = _vm.CollectionLabel;
        string? rule = SmartCollections.Get(_vm.ActiveCollectionId, GamesActive)?.Rule ?? _vm.SmartRules.Get(_vm.ActiveCollectionId)?.Filter.RuleText(_vm.TagName); // v1.26: user rules too
        TvCollectionHeadCount.Text = CollectionMosaic.CountText(_vm.ActiveCollectionId is Guid g ? _vm.CollectionCount(g) : _vm.Entries.Count) + (rule is not null ? $" · {rule}" : "");
        V6ColHead(); // v1.76 the opened view's breadcrumb
    }

    /// <summary>Header first, then the poster rows: all posters of a row together, a small shared rise; rows further down start together.</summary>
    private void StartTvCollectionReveal()
    {
        if (!_tvRevealPending) return;
        _tvRevealPending = false;
        SkipTvReveal();
        var level = TvMotion;
        UpdateTvCollectionHead();
        TvLibraryList.Opacity = 1; TvCollectionHead.Opacity = 1; // the rows below animate from 0 themselves
        if (level == MotionLevel.Off) return;
        if (TvCollectionHead.IsVisible) PanelEntrance(TvCollectionHead, 160, 8);
        TvLibraryList.UpdateLayout();
        var boxes = Enumerable.Range(0, TvLibraryList.Items.Count)
            .Select(i => TvLibraryList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement)
            .OfType<FrameworkElement>().Where(x => x.IsVisible).ToList();
        if (boxes.Count == 0) return;
        var rows = boxes.GroupBy(x => Math.Round(x.TransformToAncestor(TvLibraryList).Transform(new Point()).Y / 20)).OrderBy(gr => gr.Key).ToList();
        int baseDelay = Motion.Duration(level, 90); // the header settles first
        var dur = Ms(230);
        double rise = Motion.Offset(level, 14);
        for (int r = 0; r < rows.Count; r++)
        {
            var begin = TimeSpan.FromMilliseconds(baseDelay + Motion.RowDelay(level, r));
            foreach (var box in rows[r])
            {
                box.Opacity = 0;
                var fade = new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = MotionEase, FillBehavior = FillBehavior.Stop };
                fade.Completed += (_, _) => box.Opacity = 1;
                if (box.RenderTransform is not TranslateTransform tt) box.RenderTransform = tt = new TranslateTransform();
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, dur) { BeginTime = begin, EasingFunction = MotionEase, FillBehavior = FillBehavior.Stop });
                tt.Y = 0;
                box.BeginAnimation(OpacityProperty, fade);
                _tvRevealing.Add(box);
            }
        }
        Log.Info($"TV collection opened: header, then {rows.Count} row(s) fade in ({level}; {boxes.Count} poster(s))");
        if (DebugHooks) Dispatcher.BeginInvoke(() => { try { Log.Info($"Debug layout: filter bar at {TvFilterBar.TranslatePoint(new Point(), TvPages).Y:0}, transform {TvFilterBar.RenderTransform} Y={(TvFilterBar.RenderTransform as TranslateTransform)?.Y ?? (TvFilterBar.RenderTransform as TransformGroup)?.Value.OffsetY}; head at {TvCollectionHead.TranslatePoint(new Point(), TvPages).Y:0} h{TvCollectionHead.ActualHeight:0}; head transform {TvCollectionHead.RenderTransform?.Value.OffsetY}"); } catch { } }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Any press during the reveal: everything is shown at once (the press then acts as usual).</summary>
    private void SkipTvReveal()
    {
        if (_tvRevealPending) { _tvRevealPending = false; TvLibraryList.Opacity = 1; TvCollectionHead.Opacity = 1; }
        if (_tvRevealing.Count == 0) return;
        foreach (var box in _tvRevealing)
        {
            box.BeginAnimation(OpacityProperty, null); box.Opacity = 1;
            if (box.RenderTransform is TranslateTransform tt) { tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0; }
        }
        _tvRevealing.Clear();
        StopMotion(TvCollectionHead);
    }

    // ---------- Desktop: My Collections page ----------

    private bool DeskCollectionsOpen => DeskCollectionsPage.Visibility == Visibility.Visible;
    private Guid? _deskCollectionsFocus;
    private double _deskCollectionsScroll;

    /// <summary>Desktop My Collections: the same tiles; a click (or Enter / A) shows that collection in the Library.</summary>
    private void OpenDeskCollectionsPage(string how, Guid? focusId = null)
    {
        if (_tv) { OpenTvCollectionsPage(focusId ?? _vm.ActiveCollectionId, how); return; }
        _vm.Page = LibraryPage.Library;
        DeskCollectionsGrid.Children.Clear();
        Button? focus = null;
        foreach (var t in CollectionTiles())
        {
            var b = BuildCollectionTile(t, tv: false);
            b.Click += (_, _) => EnterDeskCollection(t.Id);
            b.PreviewMouseRightButtonDown += (_, e) => { e.Handled = true; DeskTile_RightClick(b, t); }; // v1.26 edit rule / rename / delete
            DeskCollectionsGrid.Children.Add(b);
            if (t.Id == (focusId ?? _deskCollectionsFocus ?? _vm.ActiveCollectionId)) focus = b;
        }
        int n = _vm.Collections.Items.Count, smartN = _vm.SmartRules.Items.Count;
        string yours = $"{n} collection{(n == 1 ? "" : "s")}" + (smartN > 0 ? $" and {smartN} smart collection{(smartN == 1 ? "" : "s")} of yours" : ""); // v1.26
        DeskCollectionsSub.Text = n + smartN == 0 ? "No collections yet. Make one with New, then add games from a game's menu (right click → Collections)."
            : $"{yours}. Click one to show it in the Library; right click for its rule, name or delete; Esc goes back.";
        bool wasOpen = DeskCollectionsOpen;
        DeskCollectionsPage.Visibility = Visibility.Visible;
        if (!wasOpen && SystemParameters.ClientAreaAnimation)
            DeskCollectionsPage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = MotionEase });
        DeskCollectionsScroll.UpdateLayout();
        DeskCollectionsScroll.ScrollToVerticalOffset(focusId is null && _deskCollectionsFocus is not null ? _deskCollectionsScroll : 0);
        var first = focus ?? DeskCollectionsGrid.Children.OfType<Button>().First();
        Dispatcher.BeginInvoke(() => { first.Focus(); first.BringIntoView(); }, DispatcherPriority.Loaded);
        Log.Info($"Desktop My Collections opened ({how}): {n} collection(s)");
    }

    private void EnterDeskCollection(Guid? id)
    {
        _deskCollectionsFocus = id ?? Guid.Empty;
        _deskCollectionsScroll = DeskCollectionsScroll.VerticalOffset;
        CloseDeskCollectionsPage(refocus: false);
        if (id is Guid g) OpenCollectionInLibrary(g, "Desktop My Collections");
        else { ShowCollection(null, "Desktop My Collections"); Dispatcher.BeginInvoke(() => FocusCover(null), DispatcherPriority.Loaded); }
    }

    private void CloseDeskCollectionsPage(bool refocus)
    {
        if (!DeskCollectionsOpen) return;
        DeskCollectionsPage.BeginAnimation(OpacityProperty, null);
        DeskCollectionsPage.Visibility = Visibility.Collapsed;
        DeskCollectionsGrid.Children.Clear();
        if (refocus) Dispatcher.BeginInvoke(() => { if (CollectionsButton.IsVisible) CollectionsButton.Focus(); else FocusCover(null); }, DispatcherPriority.Loaded);
    }

    private void DeskCollectionsBack_Click(object sender, RoutedEventArgs e) => CloseDeskCollectionsPage(refocus: true);
    private void DeskCollectionsManage_Click(object sender, RoutedEventArgs e) => OpenCollectionsMenu((FrameworkElement)sender, tv: false);

    /// <summary>Desktop controller on the page: B goes back; the D-pad moves between tiles; A opens.</summary>
    private bool HandleDeskCollectionsPad(NavCommand cmd)
    {
        if (!DeskCollectionsOpen) return false;
        if (cmd == NavCommand.Back) { CloseDeskCollectionsPage(refocus: true); return true; }
        if (cmd == NavCommand.Accept) { if (PadNavigator.FocusOf(this) is FrameworkElement f && DeskCollectionsPage.IsAncestorOf(f)) PadNavigator.Activate(f); return true; }
        if (cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right)
        {
            var moved = PadNavigator.Move(DeskCollectionsPage, cmd, null);
            moved?.BringIntoView(new Rect(-12, -12, moved.ActualWidth + 24, moved.ActualHeight + 24));
        }
        return true;
    }

    /// <summary>Esc / Backspace on the desktop page.</summary>
    private bool DeskCollectionsKey(KeyEventArgs e)
    {
        if (DeskCollectionsOpen && (e.Key == Key.Apps || (e.Key == Key.System && e.SystemKey == Key.F10)) && Keyboard.FocusedElement is Button { DataContext: CollectionTile ct } tb)
        { e.Handled = true; DeskTile_RightClick(tb, ct); return true; } // v1.26 the tile menu from the keyboard
        if (!DeskCollectionsOpen || e.Key is not (Key.Escape or Key.Back)) return false;
        e.Handled = true;
        CloseDeskCollectionsPage(refocus: true);
        return true;
    }
}
