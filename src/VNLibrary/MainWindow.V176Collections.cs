using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.76 an opened collection (My Collections › A) in the Wallpaper home layout, after the "Opened collection" reference:
/// <list type="bullet">
/// <item>Under the tabs (My Collections stays lit): "(B) Collections / Winter reads  2 games  (X) Rename · Add games" — X lists the
/// actions the collection really has (manual: Rename, Add games; your smart collection: Rename, Edit rules; a built-in one: none).</item>
/// <item>The selected game's wallpaper fills the screen (the existing scene path: settle, stale-load guard, transitions). Lower left:
/// "1 OF 2", the title (as supplied; a subtitle only when the data has one), Status · Played · Last session (status once), Play /
/// Resume and Details. Lower right: the covers with short single-line labels, right-anchored at the normal edge inset (a lone cover
/// sits in the corner), a dashed "+ Add games" tile last for a manual collection; long collections scroll and keep focus whole.</item>
/// <item>An empty manual collection shows only the Add games tile (no empty game summary).</item>
/// </list>
/// The Add games drawer: the collection stays at the left (name, "2 games + 2 new", a bounded live preview: members, then staged covers
/// with a dashed border and NEW), a dark panel at the right (≈43 %): "Add to …" with "N selected", Search your library (Y keyboard),
/// filters Not in this collection · All · Unfinished · Want to read (LB / RB), a four-column grid (A toggles; members dimmed "In
/// collection" under All and never selectable), a fixed footer (A Select, B Cancel, ≡ Add N games). Search and filters keep the staged
/// titles; Add commits them together (no duplicates), the opened collection updates at once and focus returns to a visible control.
/// </summary>
public partial class MainWindow
{
    /// <summary>The opened collection's last tile (manual collections): opens the drawer. Not a game.</summary>
    private sealed class ColAddTile { public static readonly ColAddTile Instance = new(); public override string ToString() => "Add games"; }

    /// <summary>An opened collection (from My Collections) shown in the Muted Wallpaper home layout.</summary>
    private bool ColView => _tv && _tvColSub && _vm.ActiveCollectionId is Guid && _tvPage == LibraryPage.Library && !TvCollectionsOpen && !DiscoverOpen && MtLay
        && PageView("Library") is "Wallpaper";

    private LibraryCollection? ColViewManual => ColView && _vm.ActiveCollectionId is Guid g ? _vm.Collections.Get(g) : null;
    /// <summary>The strip ends in the Add games tile (a manual collection in the opened view).</summary>
    private bool ColAddWanted => ColViewManual is not null && !GsPageShown;

    private EntryViewModel? _v6ColLast;

    // ===================================================================================================================== header

    private StackPanel? _v6Crumb, _v6CrumbX;
    private ContentControl? _v6CrumbB, _v6CrumbXg;
    private TextBlock? _v6CrumbXText;

    /// <summary>UpdateTvCollectionHead's v1.76 part: the breadcrumb row in the opened view (the 1.25 icon header elsewhere).</summary>
    private void V6ColHead()
    {
        bool on = ColView && TvCollectionHead.Visibility == Visibility.Visible;
        if (_v6Crumb is null)
        {
            if (!on) return;
            _v6CrumbB = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var col = MtText("Collections", 25, "T_FFEADFD9"); col.VerticalAlignment = VerticalAlignment.Center;
            var slash = MtText("/", 25, "T_FFEADFD9"); slash.Opacity = 0.5; slash.Margin = new Thickness(22, 0, 22, 0); slash.VerticalAlignment = VerticalAlignment.Center;
            var back = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _v6CrumbB, col } } };
            AutomationProperties.SetName(back, "Back to Collections");
            back.Click += (_, _) => HandleTvPad(NavCommand.Back);
            _v6Crumb = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { back, slash } };
            _v6CrumbXg = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _v6CrumbXText = MtText("", 23, "T_FFEADFD9"); _v6CrumbXText.VerticalAlignment = VerticalAlignment.Center;
            var xb = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _v6CrumbXg, _v6CrumbXText } } };
            AutomationProperties.SetName(xb, "Collection actions");
            xb.Click += (_, _) => V6ColActions(TvCollectionHead, "header");
            _v6CrumbX = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 6, 0, 0), Children = { xb } };
            TvCollectionHead.Children.Insert(0, _v6Crumb);
            TvCollectionHead.Children.Add(_v6CrumbX);
        }
        _v6Crumb.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (TvCollectionHead.Children.OfType<TextBlock>().FirstOrDefault(t => t.Style == (Style)FindResource("Icon")) is { } icon) icon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        var acts = on ? V6ColActionNames() : [];
        _v6CrumbX!.Visibility = acts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        _v6CrumbB!.Content = _tvPadPrompts ? PadGlyph("B", 0.8) : new TextBlock { Text = "", FontSize = 20, FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("T_FFEADFD9") };
        _v6CrumbXg!.Content = _tvPadPrompts ? PadGlyph("X", 0.8) : null;
        _v6CrumbXText!.Text = string.Join(" · ", acts);
        TvCollectionHeadName.FontSize = 40;
        TvCollectionHeadCount.Text = CollectionMosaic.CountText(_vm.ActiveCollectionId is Guid g ? _vm.CollectionCount(g) : 0).Replace("Empty", "0 games");
    }

    private List<string> V6ColActionNames()
    {
        if (_vm.ActiveCollectionId is not Guid id) return [];
        if (_vm.Collections.Get(id) is not null) return ["Rename", "Add games"];
        if (_vm.SmartRules.Get(id) is not null) return ["Rename", "Edit rules"];
        return [];
    }

    /// <summary>X in the opened view: the collection's own actions (nothing for a built-in one).</summary>
    private void V6ColActions(FrameworkElement anchor, string how)
    {
        if (_vm.ActiveCollectionId is not Guid id) return;
        var rows = new List<SheetRow>();
        if (_vm.Collections.Get(id) is { } c)
        {
            rows.Add(new SheetRow(null, false, "Add games", false, $"Add games to {c.Name}", () => Dispatcher.BeginInvoke(() => OpenAddGames(anchor, "X › Add games"), DispatcherPriority.Loaded)) { Glyph = "", Key = "add", Primary = true });
            rows.Add(new SheetRow(null, false, "Rename", false, $"Rename {c.Name}", () => { RenameCollection(id); UpdateTvCollectionHead(); V6RefocusCol(); }) { Glyph = "", Key = "rename" });
        }
        else if (_vm.SmartRules.Get(id) is { } sc)
        {
            rows.Add(new SheetRow(null, false, "Rename", false, $"Rename {sc.Name}", () => RenameSmart(id, () => { UpdateTvCollectionHead(); V6RefocusCol(); })) { Glyph = "", Key = "rename" });
            rows.Add(new SheetRow(null, false, "Edit rules", false, $"Edit the rules of {sc.Name}", () => Dispatcher.BeginInvoke(() => OpenTvRuleEditor(id, anchor, () => { RefreshTvLists("rules edited"); UpdateTvCollectionHead(); V6RefocusCol(); }), DispatcherPriority.Loaded)) { Glyph = "", Key = "rules" });
        }
        if (rows.Count == 0) { Log.Info($"v1.76 opened collection: X has no actions for '{_vm.CollectionLabel}' (built-in)"); return; }
        Log.Info($"v1.76 opened collection: actions for '{_vm.CollectionLabel}' ({how}): {string.Join(", ", rows.Select(r => r.Key))}");
        OpenTvSheet(_vm.CollectionLabel, "Collection", rows, anchor, "collection actions", focusKey: rows[0].Key, onCancel: V6RefocusCol, width: TvMenuWidth);
    }

    private void V6RefocusCol() => Dispatcher.BeginInvoke(() =>
    {
        if (!ColView) return;
        if (WallSelectedData is { } d && FocusWall(d, "collection actions")) { QueueTvHints(); return; }
        FocusWall(null, "collection actions"); QueueTvHints();
    }, DispatcherPriority.Loaded);

    // ===================================================================================================================== strip

    /// <summary>The dashed tile's face (the same look as My Collections' + New).</summary>
    private UIElement ColAddFace()
    {
        var dash = new Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 3 }, Stroke = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)) };
        var plus = new TextBlock { Text = "+", FontSize = 46, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var label = new TextBlock { Text = "Add games", FontSize = 22, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        return new Grid { Children = { dash, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { plus, label } } } };
    }

    /// <summary>BuildWall's Library part: the tile after the games (manual collections in the opened view).</summary>
    private void V6AddColTile()
    {
        if (_wallRing is not null && ColView) _wallRing.NoWrap = true; // a plain, right-anchored row (no carousel wrap or centring)
        if (!ColAddWanted) return;
        AddWallItem(ColAddTile.Instance, "coladd", ColAddFace, $"Add games to {_vm.CollectionLabel}", style: "TvColAddCard"); // v1.77 one plain tile: face, hit target and ring share the bounds
    }

    /// <summary>FitWallStrip in the opened view: a plain row, as wide as its cards (at most what the summary leaves), anchored at the right
    /// with the page's edge inset, so one cover sits in the lower-right corner. False when not in the opened view.</summary>
    private bool V6FitColStrip(double hostW)
    {
        if (!ColView || _wallClip is null || _wallRow is null || !_mutedWallApplied) return false;
        double avail = hostW * 0.52 / MutedWallK;
        // the cards themselves (the row stretches to the view, so its own width says nothing): widths + gaps + the ring room at both ends
        // v1.77 V6RingRoom each side (the outline 8 + soft glow): the whole outline stays inside the clip
        double want = _wallItems.Where(b => b.Visibility != Visibility.Collapsed).Sum(b => (b.Width > 0 ? b.Width : WallPW) + b.Margin.Right) - WallGap + 2 * V6RingRoom + 4;
        // v1.77 + 6 units of slack: an exact fit left the extent a few units wider than the view (rounding), so the plain strip scrolled
        // by 2 px and clipped the first card's ring on the left
        double width = Math.Min(avail, Math.Max(WallPW + 2 * V6RingRoom, want)) + WallScrollChrome() + 6;
        // v1.77 the poster's outline glow reaches 18 units: 4 more on the left than the ring room (clipchk measured 2 px cut)
        if (Math.Abs(_wallRow.Margin.Left - (V6RingRoom + 4)) > 0.1) _wallRow.Margin = new Thickness(V6RingRoom + 4, _wallRow.Margin.Top, V6RingRoom, _wallRow.Margin.Bottom);
        if (_wallClip.Margin != new Thickness(0)) _wallClip.Margin = new Thickness(0);
        if (Math.Abs(_wallClip.Width - width) > 0.5 || double.IsNaN(_wallClip.Width))
        {
            _wallClip.Width = width;
            Log.Info($"v1.76 opened collection: strip {width:0} wide ({_wallItems.Count} card(s), right-anchored{(want > avail ? ", scrolls" : "")})");
        }
        _wallCards = 0;
        V6RaiseColStrip(); // the labels' room under the covers
        if (_wallRing is not null) { _wallRing.NoWrap = true; _wallRing.Inset = 0; }
        Dispatcher.BeginInvoke(() =>
        {
            _wallRing?.Refresh();
            if (_wallScroll is { } sv && want <= avail && sv.HorizontalOffset > 0.5) sv.ScrollToHorizontalOffset(0); // everything fits: no offset
            if (_mtWallApplied) MtFitWallCap(); V6PlaceLabels();
        }, DispatcherPriority.Loaded);
        _v7ColFitted = true;
        return true;
    }

    // ---------- labels under the covers ----------

    private Canvas? _v6Labels;
    private bool _v6LabelsHooked;

    /// <summary>One single-line, width-measured label under each cover in the opened view (the selected one in the accent colour).</summary>
    private void V6PlaceLabels()
    {
        bool on = ColView && _wallHost is { Visibility: Visibility.Visible } && _wallScroll is not null && !_agOpen;
        if (_v6Labels is null)
        {
            if (!on || _wallHost is null) return;
            _v6Labels = new Canvas { IsHitTestVisible = false, ClipToBounds = false };
            AutomationProperties.SetName(_v6Labels, "Cover labels");
            Grid.SetRowSpan(_v6Labels, 9); Grid.SetColumnSpan(_v6Labels, 9);
            _wallHost.Children.Add(_v6Labels);
        }
        if (!_v6LabelsHooked && _wallScroll is not null) { _v6LabelsHooked = true; _wallScroll.ScrollChanged += (_, _) => { if (ColView) V6PlaceLabels(); }; if (_wallRing is not null) _wallRing.Moved += () => { if (ColView) V6PlaceLabels(); }; }
        _v6Labels.Children.Clear();
        _v6Labels.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        Rect view;
        try { view = _wallScroll!.TransformToVisual(_wallHost!).TransformBounds(new Rect(_wallScroll.RenderSize)); } catch (InvalidOperationException) { return; }
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            if (b.DataContext is not EntryViewModel vm || !b.IsVisible) continue;
            Rect r;
            try { r = b.TransformToVisual(_wallHost!).TransformBounds(new Rect(b.RenderSize)); } catch (InvalidOperationException) { continue; }
            if (r.Right < view.Left + 4 || r.Left > view.Right - 4) continue;
            var t = MtText(vm.Title, 22, i == _wallIndex ? "AccentHoverBrush" : "T_FFF8F1EC", i == _wallIndex ? FontWeights.SemiBold : FontWeights.Normal);
            t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.Width = Math.Max(40, Math.Min(r.Width, view.Right - r.Left)) ;
            t.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9, Color = Colors.Black };
            Canvas.SetLeft(t, r.Left + 2); Canvas.SetTop(t, r.Bottom + 12);
            _v6Labels.Children.Add(t);
        }
    }

    // ---------- caption ----------

    /// <summary>MtUpdateWallCap's subject: the selected game; on the Add games tile the last game shown (nothing in an empty collection).</summary>
    private EntryViewModel? V6CapSubject()
    {
        var sel = WallSelectedData;
        if (sel is EntryViewModel vm) { if (ColView) _v6ColLast = vm; return vm; }
        if (sel is ColAddTile && _v6ColLast is { } last && _tvLibrary.Contains(last)) return last;
        return null;
    }

    /// <summary>The kicker in the opened view: the position ("1 OF 2"); the status is shown once, in the facts.</summary>
    private string? V6ColKicker(EntryViewModel vm)
    {
        if (!ColView) return null;
        int i = _tvLibrary.IndexOf(vm);
        return i < 0 ? null : $"{i + 1} OF {_tvLibrary.Count}";
    }

    // ---------- input ----------

    /// <summary>WallPad's v1.76 part (opened view): X = collection actions, A on Add games = the drawer. True when handled.</summary>
    private bool V6ColPad(FrameworkElement? f, NavCommand cmd)
    {
        if (!ColView || f is null || !InWall(f) && !InWallActions(f)) return false;
        if (cmd == NavCommand.Menu) { V6ColActions(f, "X"); return true; }
        if (f.DataContext is ColAddTile && cmd is NavCommand.Accept) { OpenAddGames(f, "A on Add games"); return true; }
        if (f.DataContext is ColAddTile && cmd is NavCommand.Details) return true; // no Details for the tile
        if (f.DataContext is ColAddTile && cmd is NavCommand.Back) { OpenTvCollectionsPage(_vm.ActiveCollectionId, "B in a collection"); return true; } // like B on a cover: back to its tile
        return false;
    }

    private void V6ColHints(Action<string, string, string, Action> add)
    {
        var acts = V6ColActionNames();
        if (acts.Count > 0) add("X", "Menu", string.Join(" · ", acts), () => HandleTvPad(NavCommand.Menu));
    }

    // ===================================================================================================================== the drawer

    private Grid? _agRoot;
    private Border? _agPanel;
    private TextBox? _agSearch;
    private TextBlock? _agTitle, _agCount, _agSearchHint, _agName, _agTally, _agNote;
    private StackPanel? _agChips, _agPreview;
    private ContentControl? _agLb, _agRb, _agYg, _agBack, _agAg, _agBg, _agMenuG;
    private WrapPanel? _agGrid;
    private ScrollViewer? _agScroll;
    private Button? _agAdd, _agCancel;
    private readonly List<Guid> _agSel = new();
    private readonly List<(Button Btn, EntryViewModel Vm, Border Check, TextBlock Mark, bool Member)> _agTiles = new();
    private string _agFilter = "notin";
    private Guid _agFor;
    private FrameworkElement? _agAnchor;
    private bool _agOpen;
    private TextBlock? _agIcon;
    private Button? _agLastTile;
    private const int AgCols = 4;

    private bool AgOpen => _agOpen;

    /// <summary>The dashed tile or X › Add games: the drawer for the opened manual collection.</summary>
    private void OpenAddGames(FrameworkElement? anchor, string how)
    {
        if (!_tv || _agOpen || ColViewManual is not { } c) return;
        BuildAg();
        _agFor = c.Id;
        _agAnchor = anchor;
        _agSel.Clear();
        _agFilter = "notin";
        _agSearch!.Text = "";
        _agOpen = true;
        _agRoot!.Visibility = Visibility.Visible;
        if (_wallHost is not null) _wallHost.Opacity = 0; // the collection's own summary and strip give way to the preview
        TvCollectionHead.Visibility = Visibility.Hidden;
        SizeAg();
        BuildAgChips();
        BuildAgTiles();
        SyncAg();
        if (Animate) PanelEntrance(_agPanel!, 150, 0);
        Cue(UiCue.Confirm, "add games");
        _agRoot.UpdateLayout();
        AgFocus(_agTiles.FirstOrDefault(t => !t.Member).Btn ?? _agTiles.FirstOrDefault().Btn ?? (FrameworkElement)_agSearch);
        Log.Info($"v1.76 Add games: opened ({how}) for '{c.Name}' ({c.Entries.Count} member(s)) on {(GamesActive ? "Game Shelf" : "VN Library")}; {_agTiles.Count} title(s) in '{_agFilter}'; focus {PadNavigator.DescribeFocus(this)}");
        QueueTvHints();
    }

    private void BuildAg()
    {
        if (_agRoot is not null) { _agSearchHint!.Text = GamesActive ? "Search your games" : "Search your library"; return; }
        _agRoot = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_agRoot, "Add games");
        _agRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _agRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(800) });
        // left: the collection, dimmed wallpaper behind
        var scrim = new Border { Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0xF2, 0x08, 0x0C, 0x14), 0), new(Color.FromArgb(0xC4, 0x08, 0x0C, 0x14), 0.5), new(Color.FromArgb(0xEE, 0x08, 0x0C, 0x14), 1) }, 90) };
        Grid.SetColumnSpan(scrim, 2);
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; CloseAg(false, "click outside"); };
        _agRoot.Children.Add(scrim);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(80, 0, 60, 70) };
        _agBack = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var backText = MtText("Back to collection", 25, "T_FFEADFD9"); backText.VerticalAlignment = VerticalAlignment.Center;
        var backBtn = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _agBack, backText } } };
        backBtn.Click += (_, _) => CloseAg(false, "Back to collection");
        AutomationProperties.SetName(backBtn, "Back to collection (cancel)");
        left.Children.Add(backBtn);
        _agName = new TextBlock { FontSize = 72, FontWeight = FontWeights.SemiBold, FontStyle = FontStyles.Italic, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 26, 0, 0) };
        _agName.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        _agName.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _agTally = new TextBlock { FontSize = 26, Margin = new Thickness(22, 0, 0, 14), VerticalAlignment = VerticalAlignment.Bottom, TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetName(_agTally, "Collection count");
        _agName.MaxWidth = 900;
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _agName, _agTally } };
        left.Children.Add(nameRow);
        _agPreview = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 0), Height = 262, ClipToBounds = true };
        AutomationProperties.SetName(_agPreview, "Live preview");
        left.Children.Add(_agPreview);
        var cap = MtText("Live preview — the collection updates as you pick", 21, "T_FFEADFD9"); cap.Opacity = 0.8; cap.Margin = new Thickness(0, 18, 0, 0);
        left.Children.Add(cap);
        _agRoot.Children.Add(left);
        // right: the panel
        _agPanel = new Border { BorderThickness = new Thickness(1.5, 0, 0, 0), BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) };
        _agPanel.SetResourceReference(Border.BackgroundProperty, "T_F51D1518");
        Grid.SetColumn(_agPanel, 1);
        var dock = new DockPanel { LastChildFill = true };
        // header
        _agTitle = new TextBlock { FontSize = 46, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        _agTitle.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        _agTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _agCount = MtText("", 20, "OnAccentBrush", FontWeights.SemiBold); _agCount.TextWrapping = TextWrapping.NoWrap;
        var pill = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(16, 4, 16, 6), Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = _agCount };
        pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        AutomationProperties.SetName(pill, "Selected count");
        var head = new DockPanel { Margin = new Thickness(48, 44, 48, 22), LastChildFill = true };
        DockPanel.SetDock(pill, Dock.Right);
        head.Children.Add(pill); head.Children.Add(_agTitle);
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        // search
        _agSearch = new TextBox { Style = (Style)FindResource("TvSearch"), Tag = "agsearch", FontSize = 24, Height = 66 };
        AutomationProperties.SetName(_agSearch, "Search your library");
        _agSearchHint = MtText(GamesActive ? "Search your games" : "Search your library", 23, "MutedBrush"); _agSearchHint.Margin = new Thickness(60, 0, 0, 1); _agSearchHint.IsHitTestVisible = false; _agSearchHint.VerticalAlignment = VerticalAlignment.Center;
        var sIcon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 21, Margin = new Thickness(24, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        sIcon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _agIcon = sIcon;
        _agYg = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var kb = MtText("Keyboard", 21, "T_FFEADFD9"); kb.VerticalAlignment = VerticalAlignment.Center;
        var kbRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0), IsHitTestVisible = false, Children = { _agYg, kb } };
        var searchCell = new Grid { Margin = new Thickness(48, 0, 48, 18), Children = { _agSearch, sIcon, _agSearchHint, kbRow } };
        DockPanel.SetDock(searchCell, Dock.Top);
        dock.Children.Add(searchCell);
        // filters
        _agLb = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        _agRb = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        _agChips = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(_agChips, "Filters");
        var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(48, 0, 30, 6), Children = { _agLb, _agChips, _agRb } };
        DockPanel.SetDock(chipRow, Dock.Top);
        dock.Children.Add(chipRow);
        // footer (always visible)
        _agAg = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        _agBg = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var selText = MtText("Select", 22, "T_FFEADFD9"); selText.VerticalAlignment = VerticalAlignment.Center;
        var canText = MtText("Cancel", 22, "T_FFEADFD9"); canText.VerticalAlignment = VerticalAlignment.Center;
        _agCancel = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Tag = "agcancel", Margin = new Thickness(30, 0, 0, 0), Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _agBg, canText } } };
        AutomationProperties.SetName(_agCancel, "Cancel (discard)");
        _agCancel.Click += (_, _) => CloseAg(false, "Cancel");
        var hints = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { _agAg, selText } }, _agCancel } };
        _agMenuG = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var addText = new TextBlock { Text = "Add games", VerticalAlignment = VerticalAlignment.Center };
        _agAdd = new Button { Style = (Style)FindResource("TvAccentButton"), Tag = "agadd", Height = 70, FontSize = 25, Padding = new Thickness(24, 0, 34, 0), HorizontalAlignment = HorizontalAlignment.Right,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _agMenuG, addText } } };
        _agAdd.Click += (_, _) => CommitAg("Add button");
        var foot = new DockPanel { Margin = new Thickness(48, 22, 48, 34), LastChildFill = false };
        DockPanel.SetDock(_agAdd, Dock.Right);
        foot.Children.Add(_agAdd); foot.Children.Add(hints);
        var footHolder = new Border { BorderThickness = new Thickness(0, 1.5, 0, 0), BorderBrush = MtRuleBrush, Child = foot };
        DockPanel.SetDock(footHolder, Dock.Bottom);
        dock.Children.Add(footHolder);
        _agNote = MtText("", 22, "T_FFEADFD9"); _agNote.Margin = new Thickness(48, 20, 48, 0); _agNote.TextWrapping = TextWrapping.Wrap; _agNote.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_agNote, Dock.Top);
        dock.Children.Add(_agNote);
        // the grid: room for the focus ring of the outer cards inside the scroll view
        _agGrid = new WrapPanel { Margin = new Thickness(V6RingRoom, V6RingRoom, V6RingRoom, V6RingRoom) };
        AutomationProperties.SetName(_agGrid, "Games");
        _agScroll = new ScrollViewer { Content = _agGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, PanningMode = PanningMode.VerticalOnly, Margin = new Thickness(48 - V6RingRoom, 6, 48 - V6RingRoom, 0) };
        dock.Children.Add(_agScroll);
        _agPanel.Child = dock;
        _agRoot.Children.Add(_agPanel);
        _agSearch.TextChanged += (_, _) => { _agSearchHint.Visibility = _agSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; if (_agOpen) { BuildAgTiles(); SyncAg(); } };
        _agScroll.SizeChanged += (_, e) => { if (_agOpen && e.WidthChanged) SizeAgTiles(); };
        _agRoot.SizeChanged += (_, _) => { if (_agOpen) { SizeAg(); SyncAgPreview(); } };
        if (TvSheet.Parent is Panel host && host.Children.IndexOf(TvSheet) is var at and >= 0) { host.Children.Insert(at, _agRoot); Panel.SetZIndex(_agRoot, Panel.GetZIndex(TvSheet)); }
        else TvRoot.Children.Add(_agRoot);
        Grid.SetRowSpan(_agRoot, 3);
    }

    /// <summary>The panel takes ~43 % of a wide screen (layout units), never less than four readable columns.</summary>
    private void SizeAg()
    {
        if (_agRoot is null) return;
        double w = (TvRoot.ActualWidth > 0 ? TvRoot.ActualWidth : 1920) / Math.Max(0.5, TvScale.ScaleX);
        double pw = Math.Clamp(Math.Round(w * 0.43), 760, 1200);
        if (Math.Abs(_agRoot.ColumnDefinitions[1].Width.Value - pw) > 0.5) _agRoot.ColumnDefinitions[1].Width = new GridLength(pw);
        SizeAgTiles();
    }

    // ---------- filters and cards ----------

    private HashSet<Guid> AgMembers() => _vm.Collections.Get(_agFor)?.Entries.ToHashSet() ?? [];

    /// <summary>Want to read on VN Library: library titles whose VNDB work is saved there, or marked Plan to read (the collection model holds
    /// library entries only, so a saved-only work without a library edition is never offered). None on Game Shelf.</summary>
    private bool AgWanted(EntryViewModel e) => !GamesActive && (e.Status is ReadingStatus.PlanToRead || WantToRead.NormalizeId(e.Model.VndbId) is { } id && Wishlist.Contains(id));

    private IEnumerable<EntryViewModel> AgPool(string filter)
    {
        var members = AgMembers();
        IEnumerable<EntryViewModel> all = _vm.Entries.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase);
        all = filter switch
        {
            "notin" => all.Where(e => !members.Contains(e.Id)),
            "unfinished" => all.Where(e => e.Status is not ReadingStatus.Finished),
            "want" => all.Where(AgWanted),
            _ => all,
        };
        var words = WantSearch.Words(_agSearch?.Text);
        if (words.Length > 0) all = all.Where(e => words.All(w => WantSearch.Normalize(e.Title).Contains(w) || (e.Model.Aliases ?? []).Any(a => WantSearch.Normalize(a).Contains(w))));
        return all;
    }

    private List<(string Key, string Text)> AgFilters()
    {
        var list = new List<(string, string)> { ("notin", "Not in this collection"), ("all", "All"), ("unfinished", "Unfinished") };
        if (!GamesActive && _vm.Entries.Any(AgWanted)) list.Add(("want", "Want to read"));
        return list;
    }

    private void BuildAgChips()
    {
        _agChips!.Children.Clear();
        foreach (var (key, text) in AgFilters())
        {
            bool on = key == _agFilter;
            var b = new Button { Style = (Style)FindResource(on ? "TvAccentButton" : "TvButton"), Tag = "agchip", DataContext = key, Height = 54, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 12, 0),
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center } };
            AutomationProperties.SetName(b, $"Filter: {text}");
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            b.Click += (_, _) => SetAgFilter(key, "click");
            _agChips.Children.Add(b);
        }
        // labels stay whole: a narrow panel shortens the chips' padding before anything would be cut
        _agChips.UpdateLayout();
        double room = (_agRoot!.ColumnDefinitions[1].Width.Value) - 48 - 30 - 120;
        double need = _agChips.Children.OfType<Button>().Sum(b => { b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return b.DesiredSize.Width; });
        if (need > room) foreach (var b in _agChips.Children.OfType<Button>()) { b.Padding = new Thickness(14, 0, 14, 0); b.FontSize = 19; b.Margin = new Thickness(0, 0, 8, 0); }
    }

    private void SetAgFilter(string key, string how)
    {
        if (_agFilter == key) return;
        _agFilter = key;
        BuildAgChips();
        BuildAgTiles();
        SyncAg();
        if (how != "LB/RB" && _agChips!.Children.OfType<Button>().FirstOrDefault(b => (string)b.DataContext == key) is { } nb) PadNavigator.SetFocus(nb);
        else if (how == "LB/RB" && PadNavigator.FocusOf(this) is FrameworkElement f && !f.IsVisible) AgFocus(_agTiles.FirstOrDefault().Btn ?? (FrameworkElement?)_agChips.Children.OfType<Button>().FirstOrDefault() ?? _agSearch);
        Cue(UiCue.Navigate, "filter");
        Log.Info($"v1.76 Add games: filter '{key}' ({how}) → {_agTiles.Count} title(s) ({_agTiles.Count(t => t.Member)} in the collection); {_agSel.Count} staged (kept)");
        QueueTvHints();
    }

    private void BuildAgTiles()
    {
        var ff = PadNavigator.FocusOf(this) as FrameworkElement;
        bool focusIn = ff is not null && _agGrid!.IsAncestorOf(ff);
        Guid? keep = focusIn && ff!.DataContext is EntryViewModel kv ? kv.Id : null;
        _agGrid!.Children.Clear(); _agTiles.Clear(); _agLastTile = null;
        var members = AgMembers();
        foreach (var vm in AgPool(_agFilter))
        {
            bool member = members.Contains(vm.Id);
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(EntryViewModel.Cover)) { Source = vm });
            var face = new Grid { Background = DiscoverFaceBrush };
            face.Children.Add(new TextBlock { Text = vm.Title, FontSize = 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10), Foreground = (Brush)FindResource("T_FFEADFD9") });
            face.Children.Add(img);
            var mark = new TextBlock { Text = "", FontSize = 18, FontWeight = FontWeights.Bold, FontFamily = (FontFamily)FindResource("IconFont"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var check = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(2.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 12, 0), Child = mark };
            var selEdge = new Border { BorderThickness = new Thickness(4), CornerRadius = new CornerRadius(8), IsHitTestVisible = false, Tag = "agsel" };
            face.Children.Add(selEdge);
            if (!member) face.Children.Add(check);
            else
            {
                face.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x0A, 0x0E, 0x16)) });
                var tagText = new TextBlock { Text = "IN COLLECTION", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 0xF0, 0xEE, 0xEC)) };
                face.Children.Add(new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x10, 0x14, 0x1E)), Child = tagText });
            }
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "agtile", Content = face, DataContext = vm };
            var title = MtText(vm.Title, 21, member ? "T_FFEADFD9" : "T_FFF8F1EC"); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.Margin = new Thickness(2, 12, 2, 0);
            if (member) title.Opacity = 0.7;
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, 26), Children = { b, title } };
            b.Click += (_, _) => ToggleAg(vm, b, "click");
            b.GotFocus += (_, _) => { _agLastTile = b; AgReveal(cell); SyncAgTitles(); };
            b.LostFocus += (_, _) => SyncAgTitles();
            _agGrid.Children.Add(cell);
            _agTiles.Add((b, vm, check, mark, member));
        }
        _agNote!.Text = _agTiles.Count == 0 ? (WantSearch.Words(_agSearch?.Text).Length > 0 ? "No titles match the search." : _agFilter == "notin" ? "Every title is in this collection already." : "No titles in this filter.") : "";
        _agNote.Visibility = _agTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeAgTiles();
        SyncAgMarks();
        if (focusIn) AgFocus((keep is Guid k ? _agTiles.FirstOrDefault(t => t.Vm.Id == k).Btn : null) ?? _agTiles.FirstOrDefault().Btn ?? (FrameworkElement)_agSearch!);
    }

    private void SizeAgTiles()
    {
        if (_agScroll is null || _agGrid is null) return;
        double room = (_agScroll.ActualWidth > 0 ? _agScroll.ActualWidth : _agRoot!.ColumnDefinitions[1].Width.Value - 96 + 2 * V6RingRoom) - 2 * V6RingRoom - 2;
        const double gap = 26;
        double w = Math.Floor((room - (AgCols - 1) * gap) / AgCols);
        int i = 0;
        foreach (var cell in _agGrid.Children.OfType<StackPanel>())
        {
            cell.Width = w; cell.Margin = new Thickness(0, 0, (++i % AgCols) == 0 ? 0 : gap, 26);
            if (cell.Children[0] is Button b) { b.Width = w; b.Height = Math.Round(w * 1.4); }
        }
    }

    private void AgReveal(FrameworkElement cell) => Dispatcher.BeginInvoke(() =>
    {
        if (!cell.IsVisible || _agScroll is null) return;
        var top = cell.TranslatePoint(new Point(0, 0), _agScroll).Y;
        double pad = V6RingRoom + 4, bottom = top + cell.ActualHeight;
        if (top < pad) _agScroll.ScrollToVerticalOffset(Math.Max(0, _agScroll.VerticalOffset + top - pad));
        else if (bottom > _agScroll.ViewportHeight - pad) _agScroll.ScrollToVerticalOffset(_agScroll.VerticalOffset + bottom - _agScroll.ViewportHeight + pad);
    }, DispatcherPriority.Loaded);

    private void ToggleAg(EntryViewModel vm, Button b, string how)
    {
        var t = _agTiles.FirstOrDefault(x => x.Vm.Id == vm.Id);
        if (t.Member) { Cue(UiCue.Navigate, "in collection"); Log.Info($"v1.76 Add games: '{vm.Title}' is in the collection already (not selectable)"); return; }
        if (!_agSel.Remove(vm.Id)) _agSel.Add(vm.Id);
        Cue(UiCue.Navigate, "toggle");
        SyncAg();
        PadNavigator.SetFocus(b);
        Log.Info($"v1.76 Add games: '{vm.Title}' {(_agSel.Contains(vm.Id) ? "staged" : "unstaged")} ({how}); {_agSel.Count} staged");
        QueueTvHints();
    }

    private void SyncAgMarks()
    {
        foreach (var (btn, vm, check, mark, member) in _agTiles)
        {
            bool on = _agSel.Contains(vm.Id);
            if (on) { check.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); check.SetResourceReference(Border.BorderBrushProperty, "AccentBrush"); }
            else { check.Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)); check.BorderBrush = Brushes.White; }
            mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            mark.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            if (btn.Content is Grid fg && fg.Children.OfType<Border>().FirstOrDefault(x => x.Tag as string == "agsel") is { } edge) { if (on) edge.SetResourceReference(Border.BorderBrushProperty, "AccentBrush"); else edge.BorderBrush = Brushes.Transparent; }
            AutomationProperties.SetItemStatus(btn, member ? "in collection" : on ? "selected" : "");
            AutomationProperties.SetName(btn, $"{vm.Title}{(member ? ", in collection" : on ? ", selected" : "")}");
        }
        SyncAgTitles();
    }

    /// <summary>The focused card's name in the accent colour, the selected ones bold.</summary>
    private void SyncAgTitles()
    {
        foreach (var (btn, vm, _, _, member) in _agTiles)
            if (btn.Parent is StackPanel sp && sp.Children.Count > 1 && sp.Children[1] is TextBlock t)
            {
                t.SetResourceReference(TextBlock.ForegroundProperty, btn.IsKeyboardFocused ? "AccentHoverBrush" : member ? "T_FFEADFD9" : "T_FFF8F1EC");
                t.FontWeight = _agSel.Contains(vm.Id) || btn.IsKeyboardFocused ? FontWeights.SemiBold : FontWeights.Normal;
            }
    }

    /// <summary>The count pill, the footer button, the left side's tally and its live preview.</summary>
    private void SyncAg()
    {
        var c = _vm.Collections.Get(_agFor);
        string name = c?.Name ?? _vm.CollectionLabel;
        int n = _agSel.Count, have = _vm.CollectionCount(_agFor);
        _agTitle!.Text = $"Add to {name}";
        _agName!.Text = name;
        _agCount!.Text = $"{n} selected";
        _agTally!.Inlines.Clear();
        _agTally.Inlines.Add(new System.Windows.Documents.Run(CollectionMosaic.CountText(have).Replace("Empty", "0 games")) { Foreground = (Brush)FindResource("T_FFEADFD9") });
        if (n > 0) _agTally.Inlines.Add(new System.Windows.Documents.Run($"  + {n} new") { Foreground = (Brush)FindResource("AccentHoverBrush"), FontWeight = FontWeights.SemiBold });
        string noun = GamesActive ? (n == 1 ? "game" : "games") : (n == 1 ? "title" : "titles");
        ((TextBlock)((StackPanel)_agAdd!.Content).Children[1]).Text = n == 0 ? $"Add {(GamesActive ? "games" : "titles")}" : $"Add {n} {noun}";
        _agAdd.IsEnabled = n > 0;
        AutomationProperties.SetName(_agAdd, n == 0 ? "Add (nothing selected)" : $"Add {n} {noun} to {name}");
        _agBack!.Content = _tvPadPrompts ? PadGlyph("B", 0.85) : null;
        _agYg!.Content = _tvPadPrompts ? PadGlyph("Y", 0.8) : null;
        _agLb!.Content = _tvPadPrompts ? PadGlyph("LB", 0.85) : null; _agRb!.Content = _tvPadPrompts ? PadGlyph("RB", 0.85) : null;
        _agAg!.Content = _tvPadPrompts ? PadGlyph("A", 0.8) : null; _agBg!.Content = _tvPadPrompts ? PadGlyph("B", 0.8) : null;
        _agMenuG!.Content = _tvPadPrompts ? PadGlyph("≡", 0.85) : null;
        _agMenuG.Visibility = _tvPadPrompts ? Visibility.Visible : Visibility.Collapsed;
        SyncAgMarks();
        SyncAgPreview();
    }

    /// <summary>Current members, then the staged titles (dashed, NEW), bounded to the left side's width: when they don't all fit, the staged
    /// titles stay and the members give way to a "+N" chip.</summary>
    private void SyncAgPreview()
    {
        if (_agPreview is null || _agRoot is null) return;
        _agPreview.Children.Clear();
        const double cw = 172, ch = 248, gap = 22;
        double leftW = Math.Max(300, (_agRoot.ActualWidth > 0 ? _agRoot.ActualWidth : 1920) - _agRoot.ColumnDefinitions[1].Width.Value - 80 - 60);
        int slots = Math.Max(1, (int)Math.Floor((leftW + gap) / (cw + gap)));
        var members = (_vm.Collections.Get(_agFor)?.Entries ?? []).Select(id => _vm.Entries.FirstOrDefault(e => e.Id == id)).OfType<EntryViewModel>().ToList();
        var staged = _agSel.Select(id => _vm.Entries.FirstOrDefault(e => e.Id == id)).OfType<EntryViewModel>().ToList();
        int total = members.Count + staged.Count;
        int showStaged = Math.Min(staged.Count, total > slots ? slots - 1 : slots);
        int showMembers = Math.Min(members.Count, (total > slots ? slots - 1 : slots) - showStaged);
        int hidden = total - showStaged - showMembers;
        FrameworkElement Cover(EntryViewModel vm, bool isNew)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(EntryViewModel.Cover)) { Source = vm });
            var inner = new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = DiscoverFaceBrush, Child = img, Margin = isNew ? new Thickness(4) : new Thickness(0) };
            var g = new Grid { Width = cw, Height = ch - 14, Margin = new Thickness(0, 14, gap, 0), Children = { inner } };
            if (isNew)
            {
                g.Children.Add(new Rectangle { RadiusX = 14, RadiusY = 14, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 3 }, Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) });
                var nt = new TextBlock { Text = "NEW", FontSize = 16, FontWeight = FontWeights.Bold };
                nt.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
                var badge = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 2, 12, 4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -14, 8, 0), Child = nt };
                badge.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                g.Children.Add(badge);
            }
            AutomationProperties.SetName(g, $"{vm.Title}{(isNew ? " (new)" : "")}");
            return g;
        }
        foreach (var m in members.Take(showMembers)) _agPreview.Children.Add(Cover(m, false));
        if (hidden > 0)
        {
            var more = MtText($"+{hidden}", 30, "T_FFF8F1EC", FontWeights.SemiBold); more.HorizontalAlignment = HorizontalAlignment.Center; more.VerticalAlignment = VerticalAlignment.Center;
            var chip = new Border { Width = cw * 0.6, Height = ch - 14, Margin = new Thickness(0, 14, gap, 0), CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Child = more };
            AutomationProperties.SetName(chip, $"{hidden} more");
            _agPreview.Children.Add(chip);
        }
        foreach (var s in staged.Take(showStaged)) _agPreview.Children.Add(Cover(s, true));
        if (total == 0)
        {
            var empty = MtText("Nothing in this collection yet", 22, "T_FFEADFD9"); empty.Opacity = 0.75; empty.VerticalAlignment = VerticalAlignment.Center;
            _agPreview.Children.Add(empty);
        }
        _agPreview.MaxWidth = leftW;
        AutomationProperties.SetItemStatus(_agPreview, $"{showMembers} member(s), {showStaged} new{(hidden > 0 ? $", +{hidden}" : "")}");
    }

    // ---------- commit / cancel ----------

    private void CommitAg(string how)
    {
        if (!_agOpen) return;
        if (_agSel.Count == 0) { Cue(UiCue.Navigate, "nothing selected"); return; }
        if (_vm.Collections.Get(_agFor) is not { } c) { CloseAg(false, "collection gone"); return; }
        bool wasEmpty = _vm.CollectionCount(c.Id) == 0;
        var before = _vm.Selected;
        var add = _agSel.Distinct().Where(id => !c.Entries.Contains(id) && _vm.Entries.Any(e => e.Id == id)).ToList();
        _vm.Collections.SetEntries(c.Id, c.Entries.Concat(add).Distinct().ToList()); // together; never a duplicate
        SaveCollections();
        _vm.RaiseCollection();
        _vm.SetStatus($"Added {add.Count} {(add.Count == 1 ? "title" : "titles")} to {c.Name}.");
        Log.Info($"v1.76 Add games: {add.Count} added to '{c.Name}' ({how}): {string.Join(" | ", add.Select(id => _vm.Entries.First(e => e.Id == id).Title))}; now {c.Entries.Count}");
        var firstNew = add.Select(id => _vm.Entries.FirstOrDefault(e => e.Id == id)).OfType<EntryViewModel>().FirstOrDefault();
        CloseAg(true, how);
        RefreshTvLists("games added to the collection");
        UpdateTvEmptyStates();
        UpdateTvCollectionHead();
        var target = !wasEmpty && before is not null && _tvLibrary.Contains(before) ? before : firstNew is not null && _tvLibrary.Contains(firstNew) ? firstNew : _tvLibrary.FirstOrDefault();
        Dispatcher.BeginInvoke(() =>
        {
            RefreshWall();
            if (target is not null && FocusWall(target, "games added")) { }
            else EnsureTvFocus();
            V6PlaceLabels();
            QueueTvHints();
            Log.Info($"v1.76 Add games: back in '{c.Name}' on '{target?.Title}'; focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void CloseAg(bool added, string how)
    {
        if (!_agOpen) return;
        if (OskOpen) CloseOsk(keep: false, "drawer closed");
        _agOpen = false;
        _agRoot!.Visibility = Visibility.Collapsed;
        if (_wallHost is not null) _wallHost.Opacity = 1;
        UpdateTvCollectionHead();
        Cue(added ? UiCue.Confirm : UiCue.Back, "add games closed");
        if (!added)
        {
            int staged = _agSel.Count;
            _agSel.Clear(); // the draft is discarded
            var a = _agAnchor;
            Dispatcher.BeginInvoke(() =>
            {
                if (a is { IsVisible: true, Focusable: true }) PadNavigator.SetFocus(a);
                else if (_wallItems.FirstOrDefault(x => x.DataContext is ColAddTile) is { } t) FocusWall(t.DataContext, "add games cancelled");
                else if (WallSelectedData is { } d) FocusWall(d, "add games cancelled");
                else EnsureTvFocus();
                V6PlaceLabels();
                QueueTvHints();
                Log.Info($"v1.76 Add games: closed ({how}; {staged} staged discarded); focus {PadNavigator.DescribeFocus(this)}");
            }, DispatcherPriority.Loaded);
        }
        QueueTvHints();
    }

    // ---------- input ----------

    private void AgFocus(FrameworkElement? f)
    {
        if (f is null) return;
        PadNavigator.SetFocus(f);
        if (f is TextBox tb) tb.CaretIndex = tb.Text.Length;
        QueueTvHints();
    }

    private List<Button> AgChipList() => _agChips!.Children.OfType<Button>().Where(b => b.IsVisible).ToList();

    /// <summary>The controller while the drawer is open (the keyboard goes first). Nothing behind it takes focus. True: handled.</summary>
    private bool AgPad(NavCommand cmd)
    {
        if (!_agOpen || OskOpen || TvSheetOpen) return false;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (f is null || !_agPanel!.IsAncestorOf(f)) { AgFocus(_agTiles.FirstOrDefault().Btn ?? (FrameworkElement)_agSearch!); return true; }
        string tag = f.Tag as string ?? "";
        var chips = AgChipList();
        int ti = _agTiles.FindIndex(t => ReferenceEquals(t.Btn, f));
        FrameworkElement? firstTile = _agTiles.FirstOrDefault().Btn;
        switch (cmd)
        {
            case NavCommand.Back: CloseAg(false, "B"); return true;
            case NavCommand.Window: CommitAg("≡ Menu"); return true;
            case NavCommand.Details: AgFocus(_agSearch); OpenOsk(_agSearch!, "Y in Add games"); return true;
            case NavCommand.Menu: return true;
            case NavCommand.Accept:
                if (f is TextBox box) { OpenOsk(box, "A in Add games"); return true; }
                if (ti >= 0) { ToggleAg(_agTiles[ti].Vm, _agTiles[ti].Btn, "A"); return true; }
                if (f is Button ab && ab.IsEnabled) ab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, ab));
                return true;
            case NavCommand.PrevTab or NavCommand.NextTab when chips.Count > 0:
            {
                int cur = chips.FindIndex(c => (string)c.DataContext == _agFilter);
                int next = Math.Clamp(cur + (cmd == NavCommand.NextTab ? 1 : -1), 0, chips.Count - 1);
                if (next != cur) SetAgFilter((string)chips[next].DataContext, "LB/RB");
                return true;
            }
        }
        if (ReferenceEquals(f, _agSearch))
        {
            if (cmd == NavCommand.Down) AgFocus((FrameworkElement?)chips.FirstOrDefault(c => (string)c.DataContext == _agFilter) ?? firstTile ?? _agAdd);
            return true;
        }
        if (tag == "agchip")
        {
            int k = chips.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: AgFocus(chips[k - 1]); break;
                case NavCommand.Right when k < chips.Count - 1: AgFocus(chips[k + 1]); break;
                case NavCommand.Up: AgFocus(_agSearch); break;
                case NavCommand.Down: AgFocus(firstTile ?? (_agAdd!.IsEnabled ? _agAdd : null)); break;
            }
            return true;
        }
        if (ti >= 0)
        {
            int n = _agTiles.Count, col = ti % AgCols;
            switch (cmd)
            {
                case NavCommand.Left when col > 0: AgFocus(_agTiles[ti - 1].Btn); break;
                case NavCommand.Right when col < AgCols - 1 && ti + 1 < n: AgFocus(_agTiles[ti + 1].Btn); break;
                case NavCommand.Up when ti >= AgCols: AgFocus(_agTiles[ti - AgCols].Btn); break;
                case NavCommand.Up: AgFocus((FrameworkElement?)chips.FirstOrDefault(c => (string)c.DataContext == _agFilter) ?? _agSearch); break;
                case NavCommand.Down when ti + AgCols < n: AgFocus(_agTiles[ti + AgCols].Btn); break;
                case NavCommand.Down when ti / AgCols < (n - 1) / AgCols: AgFocus(_agTiles[n - 1].Btn); break;
                case NavCommand.Down when _agAdd!.IsEnabled: AgFocus(_agAdd); break;
            }
            return true;
        }
        if (tag == "agadd")
        {
            if (cmd == NavCommand.Up) AgFocus(_agLastTile is { IsVisible: true } lt ? lt : firstTile ?? (FrameworkElement?)chips.FirstOrDefault() ?? _agSearch);
            return true;
        }
        return true;
    }

    private bool AgKey(KeyEventArgs e)
    {
        if (!_agOpen || OskOpen || TvSheetOpen) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool inBox = Keyboard.FocusedElement is TextBox;
        NavCommand? nav = key switch
        {
            Key.Escape => NavCommand.Back, Key.Up => NavCommand.Up, Key.Down => NavCommand.Down,
            Key.Left or Key.Right when !inBox => key == Key.Left ? NavCommand.Left : NavCommand.Right,
            Key.Enter when inBox => NavCommand.Down,
            Key.Enter or Key.Space when !inBox => NavCommand.Accept,
            Key.PageUp => NavCommand.PrevTab, Key.PageDown => NavCommand.NextTab,
            _ => null,
        };
        if (key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) nav = NavCommand.Window;
        if (nav is not { } n) return false;
        e.Handled = true;
        AgPad(n);
        return true;
    }

    private void AgHints(Action<string, string, string, Action> add)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string a = f switch
        {
            TextBox => "Keyboard",
            Button { Tag: "agtile" } b => AutomationProperties.GetItemStatus(b) switch { "in collection" => "In collection", "selected" => "Unselect", _ => "Select" },
            Button { Tag: "agadd" } => "Add",
            Button { Tag: "agchip" } => "Filter",
            _ => "Select",
        };
        add("A", "Enter", a, () => AgPad(NavCommand.Accept));
        add("Y", "", "Keyboard", () => AgPad(NavCommand.Details));
        add("LB / RB", "PgUp / PgDn", "Filter", () => { });
        if (_agSel.Count > 0) add("≡", "Ctrl+Enter", $"Add {_agSel.Count}", () => AgPad(NavCommand.Window));
        add("B", "Esc", "Cancel", () => AgPad(NavCommand.Back));
    }

    // ===================================================================================================================== verification

    private bool DebugV176Col(string verb, string name)
    {
        switch (verb)
        {
            case "colinfo":
            {
                string strip = string.Join(", ", _wallItems.Select((b, i) =>
                {
                    string r = "";
                    try { var rc = b.TransformToAncestor(this).TransformBounds(new Rect(b.RenderSize)); r = $"@{rc.Left:0},{rc.Top:0}-{rc.Right:0},{rc.Bottom:0}"; } catch (InvalidOperationException) { }
                    return $"{(b.DataContext is ColAddTile ? "+Add" : WallTitleOf(b.DataContext))}{(i == _wallIndex ? "*" : "")}{r}";
                }));
                string cap = _mtWallCap is { IsVisible: true } ? $"'{_mtWallKicker?.Text}' / '{_mtWallTitle?.Text}'" : "hidden";
                Log.Info($"Debug colinfo ({name}): view {ColView}, manual {ColViewManual is not null}, window {ActualWidth:0}x{ActualHeight:0}; head '{TvCollectionHeadName.Text}' '{TvCollectionHeadCount.Text}' x '{_v6CrumbXText?.Text}' ({_v6CrumbX?.Visibility}); caption {cap}; strip [{strip}]; labels {_v6Labels?.Children.Count ?? 0}");
                return true;
            }
            case "ag":
            {
                string tiles = string.Join(", ", _agTiles.Take(12).Select(t => $"{t.Vm.Title}{(t.Member ? "[in]" : _agSel.Contains(t.Vm.Id) ? "[x]" : "")}"));
                Log.Info($"Debug ag ({name}): open {_agOpen}, filter {_agFilter}, chips [{string.Join(", ", AgChipList().Select(b => (b.Content as TextBlock)?.Text))}], staged {_agSel.Count} [{string.Join(" | ", _agSel.Select(id => _vm.Entries.FirstOrDefault(e => e.Id == id)?.Title))}], tiles {_agTiles.Count} [{tiles}], tally '{(_agTally is null ? "" : new System.Windows.Documents.TextRange(_agTally.ContentStart, _agTally.ContentEnd).Text)}', preview {(_agPreview is null ? "" : AutomationProperties.GetItemStatus(_agPreview))}, add '{AutomationProperties.GetName(_agAdd ?? new Button())}' enabled {_agAdd?.IsEnabled}");
                return true;
            }
            case "agicon":
            {
                var mk = _agTiles.Select(t => t.Mark).FirstOrDefault(m => m.Visibility == Visibility.Visible);
                string D(TextBlock? t) => t is null ? "none" : $"'{(t.Text.Length > 0 ? ((int)t.Text[0]).ToString("X4") : "")}' {t.ActualWidth:0}x{t.ActualHeight:0} vis {t.IsVisible} font {t.FontFamily?.Source} size {t.FontSize} fg {t.Foreground} op {t.Opacity}";
                Log.Info($"Debug agicon ({name}): search {D(_agIcon)}; mark {D(mk)}");
                return true;
            }
            case "agfilter": if (_agOpen) SetAgFilter(name, "debug"); return true;
            case "agtoggle":
                if (_agOpen && _agTiles.FirstOrDefault(t => t.Vm.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { Btn: not null } at) ToggleAg(at.Vm, at.Btn, "debug");
                return true;
            case "agsearch": if (_agOpen) _agSearch!.Text = name; return true;
            case "carinfo": Log.Info($"Debug carinfo ({name}): {DescribeWallStrip()}"); return true;
            default: return false;
        }
    }
}

public partial class MainWindow
{
    /// <summary>Room under the covers for their labels in the opened view (layout units of the page).</summary>
    private const double V6LabelRoom = 48;
    private bool _v6BodyRaised;

    /// <summary>Back to the home strip's own bottom margin after the opened view raised it for the labels.</summary>
    private void V6ResetColStrip()
    {
        if (!_v6BodyRaised || _wallBody is null) return;
        _v6BodyRaised = false;
        _wallBody.Margin = new Thickness(0, 0, 0, _mtWallApplied ? 14 : 4);
        V6PlaceLabels();
    }

    private void V6RaiseColStrip()
    {
        if (_wallBody is null) return;
        var want = new Thickness(0, 0, 0, 14 + V6LabelRoom);
        if (_wallBody.Margin != want) _wallBody.Margin = want;
        _v6BodyRaised = true;
    }
}

public partial class MainWindow
{
    /// <summary>v1.76 verification (item 7): what the Wallpaper strip really shows — the presentation the setting asks for, the host / body /
    /// clip state, the ring, and how many posters are inside the strip's visible view (not just Visible).</summary>
    private string DescribeWallStrip()
    {
        if (_wallHost is null || _wallClip is null || _wallScroll is null) return "no strip built";
        Rect view = Rect.Empty;
        try { if (_wallScroll.IsVisible) view = _wallScroll.TransformToAncestor(this).TransformBounds(new Rect(_wallScroll.RenderSize)); } catch (InvalidOperationException) { }
        int shown = 0, vis = 0;
        var faces = new List<string>();
        foreach (var b in _wallItems)
        {
            if (b.Visibility == Visibility.Visible) vis++;
            if (!b.IsVisible || view.IsEmpty) continue;
            Rect r;
            try { r = b.TransformToAncestor(this).TransformBounds(new Rect(b.RenderSize)); } catch (InvalidOperationException) { continue; }
            var x = Rect.Intersect(r, view);
            if (!x.IsEmpty && x.Width > r.Width * 0.5 && b.Opacity > 0.05) shown++;
            if (faces.Count < 3) faces.Add($"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0} o{b.Opacity:0.00} s{Controls.RingStrip.PartsOf(b).Scale.ScaleX:0.00}");
        }
        return $"page {WallPage ?? "none"}, key {WallPresKey}, {(WallSingle ? "Single poster" : "Carousel")} (applied {(_wallSingleApplied ? "single" : "carousel")} for {_wallSingleKey}); " +
            $"host {_wallHost.Visibility}/o{_wallHost.Opacity:0.00}, body {_wallBody?.Visibility}, clip {_wallClip.Visibility} w{_wallClip.ActualWidth:0} o{_wallClip.Opacity:0.00}, scroll vp {_wallScroll.ViewportWidth:0} off {_wallScroll.HorizontalOffset:0}; " +
            $"ring {(_wallRing is null ? "none" : $"{(_wallRing.Ring ? "ring" : "plain")} pos {_wallRing.Pos:0} susp {_wallRing.Suspended} moving {_wallRing.Moving}")}; items {_wallItems.Count} (visible {vis}, in view {shown}), selected {_wallIndex + 1}; " +
            $"view {(view.IsEmpty ? "none" : $"{view.Left:0},{view.Top:0} {view.Width:0}x{view.Height:0}")}; first [{string.Join(" | ", faces)}]; focus {PadNavigator.DescribeFocus(this)}";
    }
}

public partial class MainWindow
{
    private bool _v6GuardQueued;

    /// <summary>v1.76 item 7 safety net (the original trigger was not reproduced): after a Wallpaper-view refresh, a Carousel page with titles
    /// must have posters inside the strip's view. If none are, the state is logged (to find the trigger) and the strip is laid out again.</summary>
    private void V6QueueStripGuard(string why)
    {
        if (_v6GuardQueued || !_tv) return;
        _v6GuardQueued = true;
        Dispatcher.BeginInvoke(() => { _v6GuardQueued = false; V6StripGuard(why); }, DispatcherPriority.ContextIdle);
    }

    private int V6PostersInView()
    {
        if (_wallScroll is not { IsVisible: true }) return -1;
        Rect view;
        try { view = _wallScroll.TransformToAncestor(this).TransformBounds(new Rect(_wallScroll.RenderSize)); } catch (InvalidOperationException) { return -1; }
        int n = 0;
        foreach (var b in _wallItems)
        {
            if (!b.IsVisible) continue;
            try { var r = b.TransformToAncestor(this).TransformBounds(new Rect(b.RenderSize)); var x = Rect.Intersect(r, view); if (!x.IsEmpty && x.Width > r.Width * 0.5) n++; } catch (InvalidOperationException) { }
        }
        return n;
    }

    private void V6StripGuard(string why)
    {
        if (WallPage is null || WallSingle || MinOn || _wallOnly || _wallItems.Count == 0 || _wallRing is null || _wallRing.Moving) return;
        if (_wallHost is not { IsVisible: true } || _wallBody is not { IsVisible: true } || TvDetailsOpen || TvSheetOpen || _agOpen) return;
        int n = V6PostersInView();
        if (n != 0) return;
        Log.Warn($"v1.76 strip guard ({why}): Carousel with {_wallItems.Count} title(s) but no poster in view — {DescribeWallStrip()}");
        foreach (var b in _wallItems) if (b.Visibility != Visibility.Visible) b.Visibility = Visibility.Visible;
        _wallSingleKey = null; // ApplyWallPresentation lays the strip out again
        ApplyWallPresentation();
        _wallRow?.UpdateLayout();
        _wallRing.Refresh();
        FitWallStrip();
        WallRealize();
        if (_wallIndex >= 0) WallScrollTo(_wallIndex, animate: false);
        UpdateLayout();
        Log.Warn($"v1.76 strip guard: after relayout {V6PostersInView()} poster(s) in view");
    }
}
