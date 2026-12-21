using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.75 TV Mode › My Collections › + New: a built-in panel ("New collection — create + add games") instead of the desktop name dialog,
/// in VN Library and Game Shelf (both use the active shelf's collections and titles). Left: the live cover (neutral, one cover, a
/// mosaic), the name (on-screen keyboard) and the type (Manual; Smart (rules) on VN Library, where the saved rule model and its TV
/// editor exist). Right: the shelf's real covers in a scrolling grid, a search field, filters from existing data (Not in any
/// collection, Unfinished, Steam, Favorites) and the selected count; A toggles a title (the check is a filled badge, the focus a ring
/// around the card); filtering keeps the choices. Create commits the name and the members together (an empty manual collection is
/// allowed), closes the panel and selects the new collection; B / Cancel discards the draft and returns to + New. The keyboard closes
/// first on B. Controller: Up / Down / Left / Right across name, type, search, filters, grid and footer; Y search, X rename, ≡ Create.
/// </summary>
public partial class MainWindow
{
    private Grid? _cnRoot;
    private Border? _cnCard;
    private TextBox? _cnName, _cnSearch;
    private TextBlock? _cnSearchHint, _cnCount, _cnTypeNote, _cnGridNote;
    private Button? _cnClose, _cnManual, _cnSmart, _cnCancel, _cnCreate;
    private WrapPanel? _cnChips, _cnGrid;
    private ScrollViewer? _cnScroll;
    private Grid? _cnPreview;
    private readonly List<Guid> _cnSel = new();
    private readonly List<(Button Btn, EntryViewModel Vm, Border Check, TextBlock Mark)> _cnTiles = new();
    private string _cnFilter = "all";
    private bool _cnSmartType;
    private FrameworkElement? _cnAnchor;
    private Button? _cnLastTile;
    private int _cnCols = 6;

    private bool CnOpen => _cnRoot is { Visibility: Visibility.Visible };

    /// <summary>+ New in TV Mode (header +, the page's + New tile or button).</summary>
    private void OpenCnPanel(FrameworkElement? anchor, string how)
    {
        if (!_tv || CnOpen) return;
        BuildCn();
        _cnAnchor = anchor;
        _cnSel.Clear();
        _cnFilter = "all";
        _cnSmartType = false;
        _cnName!.Text = _vm.Collections.UniqueName("New collection");
        _cnSearch!.Text = "";
        _cnSmart!.Visibility = GamesActive ? Visibility.Collapsed : Visibility.Visible; // smart rules are VN Library's (their TV editor)
        ((Border)_cnRoot!.Children[0]).Background = MutedOn ? MutedSheetScrim : SheetScrim;
        _cnRoot.Visibility = Visibility.Visible;
        SizeCn();
        BuildCnChips();
        BuildCnTiles();
        SyncCnType();
        SyncCnSelection();
        if (Animate) PanelEntrance(_cnCard!, 150, 14);
        Cue(UiCue.Confirm, "new collection");
        _cnRoot.UpdateLayout();
        CnFocus(_cnTiles.FirstOrDefault().Btn ?? (FrameworkElement)_cnName);
        Log.Info($"New collection panel: opened ({how}) on {(GamesActive ? "Game Shelf" : "VN Library")}; {_cnTiles.Count} title(s); focus {PadNavigator.DescribeFocus(this)}");
    }

    private void BuildCn()
    {
        if (_cnRoot is not null) return;
        _cnRoot = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_cnRoot, "New collection");
        var scrim = new Border();
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; CloseCn(false, "click outside"); };
        _cnRoot.Children.Add(scrim);
        _cnCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(26),
            BorderThickness = new Thickness(1.5), Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.55, Color = Colors.Black },
        };
        _cnCard.SetResourceReference(Border.BackgroundProperty, "T_F51D1518");
        _cnCard.SetResourceReference(Border.BorderBrushProperty, "T_40F2A488");
        var dock = new DockPanel { LastChildFill = true };
        // head: title and close
        var title = new TextBlock { Text = "New collection", FontSize = 44, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _cnClose = new Button { Style = (Style)FindResource("TvButton"), Tag = "cnclose", Width = 64, Height = 64, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right,
            Content = new TextBlock { Text = "", FontSize = 20, FontFamily = (FontFamily)FindResource("IconFont"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        AutomationProperties.SetName(_cnClose, "Close (discard)");
        _cnClose.Click += (_, _) => CloseCn(false, "close button");
        var head = new Grid { Margin = new Thickness(48, 30, 36, 22), Children = { title, _cnClose } };
        var headHolder = new Border { BorderThickness = new Thickness(0, 0, 0, 1.5), BorderBrush = MtRuleBrush, Child = head };
        DockPanel.SetDock(headHolder, Dock.Top);
        dock.Children.Add(headHolder);
        // footer: Cancel · Create · N
        _cnCancel = new Button { Style = (Style)FindResource("TvButton"), Tag = "cncancel", Height = 62, FontSize = 22, Padding = new Thickness(30, 0, 30, 0), Margin = new Thickness(0, 0, 20, 0), Content = "Cancel" };
        AutomationProperties.SetName(_cnCancel, "Cancel (discard)");
        _cnCancel.Click += (_, _) => CloseCn(false, "Cancel");
        _cnCreate = new Button { Style = (Style)FindResource("TvAccentButton"), Tag = "cncreate", Height = 62, FontSize = 22, Padding = new Thickness(34, 0, 34, 0), MinWidth = 300, Content = "Create" };
        _cnCreate.Click += (_, _) => CreateCn("Create");
        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(36, 18, 48, 26), Children = { _cnCancel, _cnCreate } };
        var footHolder = new Border { BorderThickness = new Thickness(0, 1.5, 0, 0), BorderBrush = MtRuleBrush, Child = foot };
        DockPanel.SetDock(footHolder, Dock.Bottom);
        dock.Children.Add(footHolder);
        // body: left (preview, name, type) | right (games)
        var body = new Grid { Margin = new Thickness(48, 26, 36, 6) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(440) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Margin = new Thickness(0, 0, 40, 0) };
        left.Children.Add(MtKicker("PREVIEW"));
        _cnPreview = new Grid { Width = 260, Height = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 10) };
        AutomationProperties.SetName(_cnPreview, "Collection cover preview");
        left.Children.Add(new Border { CornerRadius = new CornerRadius(16), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Child = _cnPreview });
        var cap = MtText("Cover builds itself from the games you pick", 19, "T_FFEADFD9"); cap.Opacity = 0.85;
        left.Children.Add(cap);
        left.Children.Add(CnLabel("Name", 26));
        _cnName = new TextBox { Style = (Style)FindResource("TvSearch"), Tag = "cnname", FontSize = 26, Height = 64, Padding = new Thickness(18, 0, 18, 0), MaxLength = CollectionSet.MaxNameLength };
        AutomationProperties.SetName(_cnName, "Collection name");
        left.Children.Add(_cnName);
        left.Children.Add(CnLabel("Type", 24));
        _cnManual = CnSeg("Manual", "cnmanual", () => SetCnType(false));
        _cnSmart = CnSeg("Smart (rules)", "cnsmart", () => SetCnType(true));
        left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _cnManual, _cnSmart } });
        _cnTypeNote = MtText("", 18, "T_FFEADFD9"); _cnTypeNote.Opacity = 0.85; _cnTypeNote.Margin = new Thickness(2, 12, 0, 0);
        left.Children.Add(_cnTypeNote);
        body.Children.Add(left);
        var right = new DockPanel { LastChildFill = true };
        Grid.SetColumn(right, 1);
        var rightHead = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var add = new TextBlock { Text = "Add games", FontSize = 30, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        add.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _cnCount = MtText("", 19, "OnAccentBrush", FontWeights.SemiBold); _cnCount.TextWrapping = TextWrapping.NoWrap;
        var countPill = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 3, 14, 5), Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = _cnCount };
        countPill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _cnSearch = new TextBox { Style = (Style)FindResource("TvSearch"), Tag = "cnsearch", FontSize = 22, Height = 58, Width = 420 };
        AutomationProperties.SetName(_cnSearch, "Search your library");
        _cnSearchHint = MtText(GamesActive ? "Search your games" : "Search your library", 21, "MutedBrush"); _cnSearchHint.Margin = new Thickness(54, 0, 0, 1); _cnSearchHint.IsHitTestVisible = false;
        var sIcon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 20, Margin = new Thickness(22, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        sIcon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var searchCell = new Grid { Children = { _cnSearch, sIcon, _cnSearchHint } };
        DockPanel.SetDock(searchCell, Dock.Right);
        rightHead.Children.Add(searchCell);
        rightHead.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { add, countPill } });
        DockPanel.SetDock(rightHead, Dock.Top);
        right.Children.Add(rightHead);
        _cnChips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(_cnChips, "Filters");
        DockPanel.SetDock(_cnChips, Dock.Top);
        right.Children.Add(_cnChips);
        _cnGridNote = MtText("", 21, "T_FFEADFD9"); _cnGridNote.Margin = new Thickness(4, 20, 0, 0); _cnGridNote.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_cnGridNote, Dock.Top);
        right.Children.Add(_cnGridNote);
        _cnGrid = new WrapPanel { Margin = new Thickness(14, 14, 14, 14) }; // room for the focus ring of the outer tiles
        AutomationProperties.SetName(_cnGrid, "Games");
        _cnScroll = new ScrollViewer { Content = _cnGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, PanningMode = PanningMode.VerticalOnly, Margin = new Thickness(-14, 0, -14, 0) };
        right.Children.Add(_cnScroll);
        body.Children.Add(right);
        dock.Children.Add(body);
        _cnCard.Child = dock;
        _cnRoot.Children.Add(_cnCard);
        _cnSearch.TextChanged += (_, _) => { _cnSearchHint.Visibility = _cnSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; if (CnOpen) BuildCnTiles(); };
        _cnName.TextChanged += (_, _) => { if (CnOpen) SyncCnSelection(); };
        _cnScroll.SizeChanged += (_, e) => { if (CnOpen && e.WidthChanged) SizeCnTiles(); };
        // above the pages, below the choice sheet (the rule editor and the keyboard open over it), like the launcher panels
        if (TvSheet.Parent is Panel host && host.Children.IndexOf(TvSheet) is var at and >= 0) { host.Children.Insert(at, _cnRoot); Panel.SetZIndex(_cnRoot, Panel.GetZIndex(TvSheet)); }
        else TvRoot.Children.Add(_cnRoot);
        Grid.SetRowSpan(_cnRoot, 3);
        _cnRoot.SizeChanged += (_, _) => SizeCn();
    }

    private TextBlock CnLabel(string text, double top)
    {
        var t = MtText(text, 22, "T_FFF8F1EC", FontWeights.SemiBold);
        t.Margin = new Thickness(2, top, 0, 10);
        return t;
    }

    private Button CnSeg(string text, string tag, Action run)
    {
        var b = new Button { Style = (Style)FindResource("TvButton"), Tag = tag, Height = 58, FontSize = 21, Padding = new Thickness(26, 0, 26, 0), Margin = new Thickness(0, 0, 12, 0), Content = text };
        AutomationProperties.SetName(b, $"Type: {text}");
        b.Click += (_, _) => run();
        return b;
    }

    /// <summary>The card fits the screen at every TV size (the footer and every focus ring stay on screen).</summary>
    private void SizeCn()
    {
        if (_cnCard is null) return;
        double h = (TvRoot.ActualHeight > 0 ? TvRoot.ActualHeight : 1080) / Math.Max(0.5, TvScale.ScaleY);
        double w = (TvRoot.ActualWidth > 0 ? TvRoot.ActualWidth : 1920) / Math.Max(0.5, TvScale.ScaleX);
        _cnCard.Width = Math.Clamp(w - 220, 1300, 1900);
        _cnCard.Height = Math.Clamp(h - 170, 760, 1120);
        SizeCnTiles();
    }

    // ---------- filters and tiles ----------

    private IEnumerable<EntryViewModel> CnPool()
    {
        var inAny = _vm.Collections.Items.SelectMany(c => c.Entries).ToHashSet();
        IEnumerable<EntryViewModel> all = _vm.Entries.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase);
        all = _cnFilter switch
        {
            "none" => all.Where(e => !inAny.Contains(e.Id)),
            "unfinished" => all.Where(e => e.Status is not ReadingStatus.Finished),
            "steam" => all.Where(e => e.Model.SteamAppId is int),
            "fav" => all.Where(e => e.Model.Favorite),
            _ => all,
        };
        var words = WantSearch.Words(_cnSearch?.Text);
        if (words.Length > 0) all = all.Where(e => words.All(w => WantSearch.Normalize(e.Title).Contains(w) || (e.Model.Aliases ?? []).Any(a => WantSearch.Normalize(a).Contains(w))));
        return all;
    }

    /// <summary>Filters from existing data, only those with titles behind them (All always).</summary>
    private void BuildCnChips()
    {
        _cnChips!.Children.Clear();
        var inAny = _vm.Collections.Items.SelectMany(c => c.Entries).ToHashSet();
        var list = new List<(string Key, string Text, int N)>
        {
            ("all", "All", _vm.Entries.Count),
            ("none", "Not in any collection", _vm.Entries.Count(e => !inAny.Contains(e.Id))),
            ("unfinished", "Unfinished", _vm.Entries.Count(e => e.Status is not ReadingStatus.Finished)),
            ("steam", "Steam", _vm.Entries.Count(e => e.Model.SteamAppId is int)),
            ("fav", "Favorites", _vm.Entries.Count(e => e.Model.Favorite)),
        };
        foreach (var (key, text, n) in list.Where(x => x.Key == "all" || x.N > 0))
        {
            bool on = key == _cnFilter;
            var b = new Button { Style = (Style)FindResource(on ? "TvAccentButton" : "TvButton"), Tag = "cnchip", DataContext = key, Height = 48, FontSize = 19, Padding = new Thickness(20, 0, 20, 0), Margin = new Thickness(0, 0, 12, 8),
                Content = new TextBlock { Text = $"{text}  {n}", TextWrapping = TextWrapping.NoWrap } };
            AutomationProperties.SetName(b, $"Filter: {text}, {n}");
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            b.Click += (_, _) => SetCnFilter(key);
            _cnChips.Children.Add(b);
        }
    }

    private void SetCnFilter(string key)
    {
        if (_cnFilter == key) return;
        _cnFilter = key;
        BuildCnChips();
        BuildCnTiles();
        if (_cnChips!.Children.OfType<Button>().FirstOrDefault(b => (string)b.DataContext == key) is { } nb) PadNavigator.SetFocus(nb);
        Log.Info($"New collection panel: filter '{key}' → {_cnTiles.Count} title(s); {_cnSel.Count} selected (kept)");
        QueueTvHints();
    }

    private void BuildCnTiles()
    {
        bool focusIn = PadNavigator.FocusOf(this) is FrameworkElement f && _cnGrid!.IsAncestorOf(f);
        _cnGrid!.Children.Clear(); _cnTiles.Clear(); _cnLastTile = null;
        foreach (var vm in CnPool())
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding(nameof(EntryViewModel.Cover)) { Source = vm });
            var face = new Grid { Background = DiscoverFaceBrush };
            face.Children.Add(new TextBlock { Text = vm.Title, FontSize = 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10), Foreground = (Brush)FindResource("T_FFEADFD9") });
            face.Children.Add(img);
            var mark = new TextBlock { Text = "", FontSize = 18, FontWeight = FontWeights.Bold, FontFamily = (FontFamily)FindResource("IconFont"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var check = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(21), BorderThickness = new Thickness(2.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 10, 0), Child = mark };
            face.Children.Add(check);
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "cntile", Content = face, DataContext = vm };
            AutomationProperties.SetName(b, vm.Title);
            var title = MtText(vm.Title, 19, "T_FFF8F1EC"); title.TextWrapping = TextWrapping.NoWrap; title.TextTrimming = TextTrimming.CharacterEllipsis; title.Margin = new Thickness(2, 10, 2, 0);
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, 20), Children = { b, title } };
            b.Click += (_, _) => ToggleCn(vm, b, "click");
            b.GotFocus += (_, _) => { _cnLastTile = b; CnReveal(cell); };
            _cnGrid.Children.Add(cell);
            _cnTiles.Add((b, vm, check, mark));
        }
        _cnGridNote!.Text = _cnTiles.Count == 0 ? (WantSearch.Words(_cnSearch?.Text).Length > 0 ? "No titles match the search." : "No titles in this filter.") : "";
        _cnGridNote.Visibility = _cnTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeCnTiles();
        SyncCnMarks();
        if (focusIn) CnFocus(_cnTiles.FirstOrDefault().Btn ?? (FrameworkElement)_cnSearch!);
    }

    /// <summary>As many columns as fit at a useful size (about six at the reference scale); each tile 2:3.</summary>
    private void SizeCnTiles()
    {
        if (_cnScroll is null || _cnGrid is null) return;
        double room = (_cnScroll.ActualWidth > 0 ? _cnScroll.ActualWidth : 1200) - 28 - 4;
        const double gap = 26;
        _cnCols = Math.Clamp((int)Math.Floor((room + gap) / (170 + gap)), 3, 8);
        double w = Math.Floor((room - (_cnCols - 1) * gap) / _cnCols);
        int i = 0;
        foreach (var cell in _cnGrid.Children.OfType<StackPanel>())
        {
            cell.Width = w; cell.Margin = new Thickness(0, 0, (++i % _cnCols) == 0 ? 0 : gap, 20);
            if (cell.Children[0] is Button b) { b.Width = w; b.Height = Math.Round(w * 1.5); }
        }
    }

    private void CnReveal(FrameworkElement cell)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!cell.IsVisible || _cnScroll is null) return;
            var top = cell.TranslatePoint(new Point(0, 0), _cnScroll).Y;
            double pad = 18, bottom = top + cell.ActualHeight;
            if (top < pad) _cnScroll.ScrollToVerticalOffset(Math.Max(0, _cnScroll.VerticalOffset + top - pad));
            else if (bottom > _cnScroll.ViewportHeight - pad) _cnScroll.ScrollToVerticalOffset(_cnScroll.VerticalOffset + bottom - _cnScroll.ViewportHeight + pad);
        }, DispatcherPriority.Loaded);
    }

    private void ToggleCn(EntryViewModel vm, Button b, string how)
    {
        if (_cnSmartType) return; // a smart collection's rules choose its titles
        if (!_cnSel.Remove(vm.Id)) _cnSel.Add(vm.Id);
        Cue(UiCue.Navigate, "toggle");
        SyncCnMarks();
        SyncCnSelection();
        PadNavigator.SetFocus(b);
        Log.Info($"New collection panel: '{vm.Title}' {(_cnSel.Contains(vm.Id) ? "selected" : "unselected")} ({how}); {_cnSel.Count} selected");
        QueueTvHints();
    }

    private void SyncCnMarks()
    {
        foreach (var (btn, vm, check, mark) in _cnTiles)
        {
            bool on = _cnSel.Contains(vm.Id);
            if (on) { check.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); check.SetResourceReference(Border.BorderBrushProperty, "AccentBrush"); }
            else { check.Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)); check.BorderBrush = Brushes.White; }
            mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            mark.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            AutomationProperties.SetItemStatus(btn, on ? "selected" : "");
            AutomationProperties.SetName(btn, $"{vm.Title}{(on ? ", selected" : "")}");
            btn.Opacity = _cnSmartType ? 0.45 : 1;
        }
    }

    /// <summary>The count pill, the Create button's real count and the live cover.</summary>
    private void SyncCnSelection()
    {
        int n = _cnSel.Count;
        _cnCount!.Text = $"{n} selected";
        _cnCreate!.Content = _cnSmartType ? "Create · choose rules" : $"Create · {n} {(GamesActive ? (n == 1 ? "game" : "games") : (n == 1 ? "title" : "titles"))}";
        AutomationProperties.SetName(_cnCreate, $"Create {(_cnName!.Text.Trim().Length > 0 ? _cnName.Text.Trim() : "collection")} with {n} {(n == 1 ? "title" : "titles")}");
        _cnCreate.IsEnabled = CollectionSet.CleanName(_cnName.Text).Length > 0;
        // the preview: neutral with no title, one cover for one, a 2×2 mosaic for several (the first four picked)
        _cnPreview!.Children.Clear(); _cnPreview.RowDefinitions.Clear(); _cnPreview.ColumnDefinitions.Clear();
        _cnPreview.Background = MtPageBrush();
        var picked = _cnSel.Select(id => _vm.Entries.FirstOrDefault(e => e.Id == id)).OfType<EntryViewModel>().ToList();
        Image Cov(EntryViewModel vm) { var i = new Image { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); i.SetBinding(Image.SourceProperty, new Binding(nameof(EntryViewModel.Cover)) { Source = vm }); return i; }
        if (picked.Count == 0)
        {
            var g = new TextBlock { Text = "", FontSize = 54, FontFamily = (FontFamily)FindResource("IconFont"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.5 };
            g.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            _cnPreview.Children.Add(g);
        }
        else if (picked.Count == 1) _cnPreview.Children.Add(Cov(picked[0]));
        else
        {
            _cnPreview.RowDefinitions.Add(new RowDefinition()); _cnPreview.RowDefinitions.Add(new RowDefinition());
            _cnPreview.ColumnDefinitions.Add(new ColumnDefinition()); _cnPreview.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 4; i++)
            {
                FrameworkElement cell = i < picked.Count ? Cov(picked[i]) : new Border { Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) };
                cell.Margin = new Thickness(i % 2 == 1 ? 1.5 : 0, i >= 2 ? 1.5 : 0, i % 2 == 0 ? 1.5 : 0, i < 2 ? 1.5 : 0);
                Grid.SetRow(cell, i / 2); Grid.SetColumn(cell, i % 2);
                _cnPreview.Children.Add(cell);
            }
        }
        AutomationProperties.SetItemStatus(_cnPreview, picked.Count == 0 ? "neutral" : picked.Count == 1 ? "one cover" : "mosaic");
    }

    private void SetCnType(bool smart)
    {
        if (smart && GamesActive) return;
        _cnSmartType = smart;
        SyncCnType();
        SyncCnMarks();
        SyncCnSelection();
        PadNavigator.SetFocus(smart ? _cnSmart! : _cnManual!);
        Log.Info($"New collection panel: type {(smart ? "Smart (rules)" : "Manual")}");
        QueueTvHints();
    }

    private void SyncCnType()
    {
        _cnManual!.Style = (Style)FindResource(_cnSmartType ? "TvButton" : "TvAccentButton");
        _cnSmart!.Style = (Style)FindResource(_cnSmartType ? "TvAccentButton" : "TvButton");
        AutomationProperties.SetItemStatus(_cnManual, _cnSmartType ? "" : "selected");
        AutomationProperties.SetItemStatus(_cnSmart, _cnSmartType ? "selected" : "");
        _cnTypeNote!.Text = _cnSmartType ? "Smart: fills itself from rules (for example Steam + not finished). You choose the rules next." : GamesActive ? "Manual: you pick the games." : "Manual: you pick the titles. Smart: fills itself from rules.";
    }

    // ---------- create / cancel ----------

    private void CreateCn(string how)
    {
        if (!CnOpen) return;
        string name = CollectionSet.CleanName(_cnName!.Text);
        if (name.Length == 0) { CnFocus(_cnName); return; }
        if (_cnSmartType && !GamesActive)
        {
            var sc = _vm.SmartRules.Create(name, LibraryFilter.None);
            if (sc is null) return;
            Log.Info($"New collection panel: smart collection '{sc.Name}' created ({how}); choosing its rules");
            CloseCn(true, "created smart");
            if (TvCollectionsOpen) OpenTvCollectionsPage(sc.Id, "new smart");
            var anchor = (FrameworkElement?)_cnAnchor ?? TvRoot;
            Dispatcher.BeginInvoke(() => OpenTvRuleEditor(sc.Id, anchor, () => { if (TvCollectionsOpen) OpenTvCollectionsPage(sc.Id, "rule editor closed"); CnSelectMade(sc.Id); }), DispatcherPriority.Loaded);
            return;
        }
        var c = _vm.Collections.Create(name);
        if (c is null) return;
        var members = _cnSel.Where(id => _vm.Entries.Any(e => e.Id == id)).ToList();
        if (members.Count > 0) _vm.Collections.SetEntries(c.Id, members); // the name and the members together
        _vm.RaiseCollection();
        _vm.SetStatus(members.Count == 0 ? $"Created {c.Name}." : $"Created {c.Name} with {members.Count} {(members.Count == 1 ? "title" : "titles")}.");
        Log.Info($"New collection panel: '{c.Name}' created ({how}) with {members.Count} member(s): {string.Join(" | ", members.Select(id => _vm.Entries.First(e => e.Id == id).Title))}");
        CloseCn(true, "created");
        if (_tv) RefreshTvLists("collection created");
        CnSelectMade(c.Id);
    }

    /// <summary>The new collection becomes the page's selection (its member covers show); no dialog takes focus.</summary>
    private void CnSelectMade(Guid id)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (WallPage == "Collections")
            {
                RefreshWall();
                if (_wallItems.FirstOrDefault(x => x.DataContext is CollectionTile ct && ct.Id == id) is { } nb) FocusWall(nb.DataContext, "new collection");
            }
            else if (TvCollectionsOpen) OpenTvCollectionsPage(id, "new collection");
            QueueTvHints();
            Log.Info($"New collection panel: selected the new collection; focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void CloseCn(bool created, string how)
    {
        if (!CnOpen) return;
        if (OskOpen) CloseOsk(keep: false, "panel closed");
        _cnRoot!.Visibility = Visibility.Collapsed;
        Cue(created ? UiCue.Confirm : UiCue.Back, "new collection closed");
        if (!created)
        {
            _cnSel.Clear(); // the draft is discarded
            var a = _cnAnchor;
            Dispatcher.BeginInvoke(() =>
            {
                // back on + New (the Wallpaper view's tile may have been rebuilt meanwhile: look it up again)
                if (a is { IsVisible: true }) PadNavigator.SetFocus(a);
                else if (WallPage == "Collections" && _wallItems.FirstOrDefault(x => x.DataContext is ColNewTile) is { } nt) FocusWall(nt.DataContext, "new collection cancelled");
                else if (TvHeadNew.IsVisible) PadNavigator.SetFocus(TvHeadNew);
                else EnsureTvFocus();
                QueueTvHints();
                Log.Info($"New collection panel: closed ({how}; draft discarded); focus {PadNavigator.DescribeFocus(this)}");
            }, DispatcherPriority.Loaded);
        }
        else Log.Info($"New collection panel: closed ({how})");
        QueueTvHints();
    }

    // ---------- input ----------

    private void CnFocus(FrameworkElement? f)
    {
        if (f is null) return;
        PadNavigator.SetFocus(f);
        if (f is TextBox tb) tb.CaretIndex = tb.Text.Length;
        QueueTvHints();
    }

    private List<Button> CnChipList() => _cnChips!.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
    private List<Button> CnTypeList() => new[] { _cnManual!, _cnSmart! }.Where(b => b.IsVisible).ToList();

    /// <summary>The controller while the panel is open (the keyboard and the rule editor's sheet go first). True: handled.</summary>
    private bool CnPad(NavCommand cmd)
    {
        if (!CnOpen || OskOpen || TvSheetOpen) return false;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (f is null || !_cnCard!.IsAncestorOf(f)) { CnFocus(_cnTiles.FirstOrDefault().Btn ?? (FrameworkElement)_cnName!); return true; }
        string tag = f.Tag as string ?? "";
        var chips = CnChipList(); var types = CnTypeList();
        int ti = _cnTiles.FindIndex(t => ReferenceEquals(t.Btn, f));
        FrameworkElement? firstTile = _cnTiles.FirstOrDefault().Btn;
        FrameworkElement? lastTile = _cnLastTile is { IsVisible: true } lt ? lt : firstTile;
        switch (cmd)
        {
            case NavCommand.Back: CloseCn(false, "B"); return true;
            case NavCommand.Window: CreateCn("≡ Menu"); return true;
            case NavCommand.Details: CnFocus(_cnSearch); OpenOsk(_cnSearch!, "Y on the New collection panel"); return true;
            case NavCommand.Menu: CnFocus(_cnName); OpenOsk(_cnName!, "X on the New collection panel"); return true;
            case NavCommand.Accept:
                if (f is TextBox box) { OpenOsk(box, "A on the New collection panel"); return true; }
                if (ti >= 0) { ToggleCn(_cnTiles[ti].Vm, _cnTiles[ti].Btn, "A"); return true; }
                if (f is Button ab) ab.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, ab));
                return true;
            case NavCommand.PrevTab or NavCommand.NextTab when chips.Count > 0:
            {
                int cur = chips.FindIndex(c => (string)c.DataContext == _cnFilter);
                int next = Math.Clamp(cur + (cmd == NavCommand.NextTab ? 1 : -1), 0, chips.Count - 1);
                if (next != cur) SetCnFilter((string)chips[next].DataContext);
                return true;
            }
        }
        // the left column: name → type → footer; Right enters the right column
        if (ReferenceEquals(f, _cnName))
        {
            switch (cmd)
            {
                case NavCommand.Down: CnFocus(types.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "selected") ?? types[0]); break;
                case NavCommand.Right: CnFocus(_cnSearch); break;
                case NavCommand.Up: CnFocus(_cnClose); break;
            }
            return true;
        }
        if (tag is "cnmanual" or "cnsmart")
        {
            int k = types.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Up: CnFocus(_cnName); break;
                case NavCommand.Down: CnFocus(_cnCancel); break;
                case NavCommand.Left when k > 0: CnFocus(types[k - 1]); break;
                case NavCommand.Right when k < types.Count - 1: CnFocus(types[k + 1]); break;
                case NavCommand.Right: CnFocus(firstTile ?? (FrameworkElement?)chips.FirstOrDefault() ?? _cnSearch); break;
            }
            return true;
        }
        if (tag == "cnclose")
        {
            switch (cmd) { case NavCommand.Down: CnFocus(_cnSearch); break; case NavCommand.Left: CnFocus(_cnName); break; }
            return true;
        }
        if (ReferenceEquals(f, _cnSearch))
        {
            switch (cmd)
            {
                case NavCommand.Down: CnFocus((FrameworkElement?)chips.FirstOrDefault() ?? firstTile ?? _cnCreate); break;
                case NavCommand.Left: CnFocus(_cnName); break;
                case NavCommand.Up: CnFocus(_cnClose); break;
            }
            return true;
        }
        if (tag == "cnchip")
        {
            int k = chips.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: CnFocus(chips[k - 1]); break;
                case NavCommand.Left: CnFocus(types.FirstOrDefault() ?? (FrameworkElement)_cnName!); break;
                case NavCommand.Right when k < chips.Count - 1: CnFocus(chips[k + 1]); break;
                case NavCommand.Up: CnFocus(_cnSearch); break;
                case NavCommand.Down: CnFocus(firstTile ?? _cnCreate); break;
            }
            return true;
        }
        if (ti >= 0)
        {
            int n = _cnTiles.Count, col = ti % _cnCols;
            switch (cmd)
            {
                case NavCommand.Left when col > 0: CnFocus(_cnTiles[ti - 1].Btn); break;
                case NavCommand.Left: CnFocus(types.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "selected") ?? (FrameworkElement)_cnName!); break;
                case NavCommand.Right when col < _cnCols - 1 && ti + 1 < n: CnFocus(_cnTiles[ti + 1].Btn); break;
                case NavCommand.Up when ti >= _cnCols: CnFocus(_cnTiles[ti - _cnCols].Btn); break;
                case NavCommand.Up: CnFocus((FrameworkElement?)chips.FirstOrDefault(c => (string)c.DataContext == _cnFilter) ?? _cnSearch); break;
                case NavCommand.Down when ti + _cnCols < n: CnFocus(_cnTiles[ti + _cnCols].Btn); break;
                case NavCommand.Down when ti / _cnCols < (n - 1) / _cnCols: CnFocus(_cnTiles[n - 1].Btn); break; // the shorter last row
                case NavCommand.Down: CnFocus(_cnCreate); break;
            }
            return true;
        }
        if (tag is "cncancel" or "cncreate")
        {
            switch (cmd)
            {
                case NavCommand.Left when tag == "cncreate": CnFocus(_cnCancel); break;
                case NavCommand.Right when tag == "cncancel": CnFocus(_cnCreate); break;
                case NavCommand.Up when tag == "cncancel": CnFocus(types.FirstOrDefault() ?? (FrameworkElement)_cnName!); break;
                case NavCommand.Up: CnFocus(lastTile ?? (FrameworkElement?)chips.FirstOrDefault() ?? _cnSearch); break;
            }
            return true;
        }
        return true; // nothing under the panel reacts while it is open
    }

    /// <summary>Keys while the panel is open: arrows / Enter / Esc as the controller; typing in the two fields as usual.</summary>
    private bool CnKey(KeyEventArgs e)
    {
        if (!CnOpen || OskOpen || TvSheetOpen) return false;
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
        CnPad(n);
        return true;
    }

    /// <summary>The footer while the panel is open (only what works on the focused control).</summary>
    private void CnHints(Action<string, string, string, Action> add)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string a = f switch
        {
            TextBox => "Keyboard",
            Button { Tag: "cntile" } b => AutomationProperties.GetItemStatus(b) == "selected" ? "Unselect" : "Select",
            Button { Tag: "cncreate" } => "Create",
            Button { Tag: "cncancel" or "cnclose" } => "Cancel",
            Button { Tag: "cnchip" } => "Filter",
            _ => "Select",
        };
        if (!(_cnSmartType && f is Button { Tag: "cntile" })) add("A", "Enter", a, () => CnPad(NavCommand.Accept));
        add("Y", "", "Search", () => CnPad(NavCommand.Details));
        add("X", "", "Rename", () => CnPad(NavCommand.Menu));
        add("≡", "Ctrl+Enter", "Create", () => CnPad(NavCommand.Window));
        add("B", "Esc", "Cancel", () => CnPad(NavCommand.Back));
    }
}
