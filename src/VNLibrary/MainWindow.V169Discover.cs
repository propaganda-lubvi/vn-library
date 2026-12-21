using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.69 muted TEST: Discover start, results and details (the third, fourth and fifth design references). Only while the preset is on;
/// every change is put back exactly when it is switched off. The existing Discover behaviour is reused throughout (Refine, the search,
/// the Suggestions rail, Save, Details, the gallery and the viewer).
/// <list type="bullet">
/// <item>Page surface: a quiet plum gradient under Discover and Discover Details instead of the wallpaper or a full-screen screenshot.</item>
/// <item>Start: "Find something new" with four large cards in a 2×2 grid (For you · By mood · Like a game in my library · Like my
/// favorites) and Quick moods chips below (each sets Refine's tag or length and searches).</item>
/// <item>Results: the recommendation modes, Hide saved, Shuffle and Refine at the top; the title, tags, reason, synopsis and actions on the
/// left; the screenshot framed on the right (whole, never cropped or stretched) with its own pager; the Suggestions rail at the bottom.</item>
/// <item>Details: cover, developer · year, original title, title, VNDB rating / length / languages, a few tags with "+N tags" (the full list
/// and a spoiler / adult toggle), synopsis, Series links and actions on the left; the gallery on the right; Previous · "Suggestion n of N"
/// · Next in place of the rail.</item>
/// <item>Primary action: Want to read → (saved) Add to Library → In Library, on the same button (no duplicates; removal is in ⋯).</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== shared

    private Border? _mtBg;

    /// <summary>The page surface of the redesigned screens (soft lift at the upper left, deeper toward the lower right): plum under muted
    /// TEST, Muted's dusk slate otherwise (v1.70).</summary>
    private Brush MtPageBrush()
    {
        var stops = MtChosen
            ? new GradientStopCollection { new(Color.FromRgb(0x22, 0x1D, 0x28), 0), new(Color.FromRgb(0x18, 0x15, 0x1D), 0.45), new(Color.FromRgb(0x14, 0x11, 0x18), 1) }
            : new GradientStopCollection { new(Color.FromRgb(0x1A, 0x21, 0x31), 0), new(Color.FromRgb(0x11, 0x16, 0x22), 0.45), new(Color.FromRgb(0x0C, 0x10, 0x19), 1) };
        var g = new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 1));
        g.Freeze();
        return g;
    }

    /// <summary>v1.70 the page surfaces that were painted once follow a theme switch (Muted ↔ muted TEST).</summary>
    private void MtRepaintSurfaces()
    {
        if (_mtBg is not null) _mtBg.Background = MtPageBrush();
        if (_mtDetBg is not null) _mtDetBg.Background = MtPageBrush();
        if (_mtDdApplied) TvDdSingleArt.Background = MtPageBrush();
        foreach (var b in _mtRules) b.Background = MtRuleBrush;
        SyncWantSurface(); // v1.72
    }

    private readonly List<Border> _mtRules = new();
    private Border MtRule(Thickness margin, double width = double.NaN)
    {
        var b = new Border { Height = 1, Margin = margin, Background = MtRuleBrush, Width = width, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        _mtRules.Add(b);
        return b;
    }

    /// <summary>Discover Details is shown in the redesign (not Want to read's saved-title Details, not a Series part's experimental layout).</summary>
    private bool MtDdOn => MtLay && TvDdOpen && !DdExpActive; // v1.75 Want to read and Series parts too (one shared layout)
    /// <summary>The suggestion arrows with "Suggestion n of N" replace the rail (Discover's own list of suggestions).</summary>
    private bool MtDdBar => MtDdOn && !_ddReadMore && _ddTrail.Count == 0 && !_ddStandalone && _ddList.Count > 1;
    /// <summary>Single title's bar and Discover's suggestion arrows share the same buttons and rules.</summary>
    private bool DdBar => DdSingle || MtDdBar;

    private bool _mtHooked;

    private void MtHook()
    {
        if (_mtHooked) return;
        _mtHooked = true;
        _mtBg = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Background = MtPageBrush() };
        AutomationProperties.SetName(_mtBg, "muted TEST page surface");
        TvRoot.Children.Insert(TvRoot.Children.IndexOf(TvArtHost) + 1, _mtBg);
        TvDiscoverPage.IsVisibleChanged += (_, _) => MtSyncDiscover();
        TvDdPage.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(MtSyncDiscover, DispatcherPriority.Loaded);
        TvDiscoverHero.SizeChanged += (_, _) => MtReplaceHero();
        TvDiscoverInfo.SizeChanged += (_, _) => MtReplaceHero();
    }

    partial void MtRelayoutScreens()
    {
        MtSyncDiscover();
        if (TvDdOpen && DdRow is { } r) { ApplyDdLayout(); UpdateDdSingleBar(); BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null); MtFillDdMeta(r); }
        if (_dpShots.Count > 0 && _dpIndex >= 0) ShowDiscoverFrame(_dpIndex, "theme switched");
        UpdateTvDiscoverSave();
        MtRelayoutLibrary();
    }

    /// <summary>Everything on the Discover page that depends on the preset (cheap; runs on page and state changes).</summary>
    private void MtSyncDiscover()
    {
        MtHook();
        bool on = MtLay;
        bool page = TvDiscoverPage.IsVisible, dd = TvDdOpen;
        _mtBg!.Visibility = on && (page || dd && !_ddWant && !DdExpActive) ? Visibility.Visible : Visibility.Collapsed;
        MtApplyStart(on);
        MtApplyResults(on);
    }

    private static TextBlock MtText(string text, double size, string brushKey, FontWeight? weight = null, string? font = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (weight is { } w) t.FontWeight = w;
        t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        if (font is not null) t.SetResourceReference(TextBlock.FontFamilyProperty, font);
        return t;
    }

    // ===================================================================================================================== start

    private bool _mtStartApplied;
    private TextBlock? _mtStartKicker;
    private StackPanel? _mtMoods;
    private readonly Dictionary<Button, (object Content, double W, double H, Thickness Pad, Thickness Margin, HorizontalAlignment Hca)> _mtStartOrig = new();
    private readonly Dictionary<Button, (TextBlock Title, TextBlock Sub)> _mtCardText = new();

    private const double MtCardW = 780, MtCardH = 128, MtCardGap = 24;

    private static readonly (string Label, string? TagId, int Length)[] MtMoodChips =
    [
        ("Melancholic", "g693", 0), ("Mystery", "g19", 0), ("Slice of life", "g454", 0), ("Romance", "g96", 0), ("Sci-fi", "g105", 0), ("Short · 2–10 h", null, 2),
    ];

    private void MtApplyStart(bool on)
    {
        if (_tv) V9SyncBg("Discover landing"); // v1.81.2 (also registers the landing's visibility hooks)
        if (on == _mtStartApplied) { if (on) MtSyncStart(); return; }
        _mtStartApplied = on;
        var panel = TvDiscoverStripEmpty;
        var inner = (StackPanel)panel.Child;
        if (on)
        {
            ((Panel)panel.Parent).Children.Remove(panel);
            TvDiscoverPage.Children.Add(panel);
            Grid.SetRow(panel, 0); Grid.SetRowSpan(panel, 4); Panel.SetZIndex(panel, 10);
            panel.Margin = new Thickness(20, 0, 0, 40); panel.Padding = new Thickness(0); panel.CornerRadius = new CornerRadius(0);
            panel.VerticalAlignment = VerticalAlignment.Center;
            panel.Background = null;
            _mtStartKicker ??= MtKicker("DISCOVER");
            inner.Children.Insert(0, _mtStartKicker);
            TvDiscoverStripEmptyTitle.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
            TvDiscoverStripEmptyTitle.FontSize = 96; TvDiscoverStripEmptyTitle.FontWeight = FontWeights.SemiBold; TvDiscoverStripEmptyTitle.Margin = new Thickness(-4, 6, 0, 0);
            TvDiscoverStripEmptyText.FontSize = 27; TvDiscoverStripEmptyText.Margin = new Thickness(0, 4, 0, 0); TvDiscoverStripEmptyText.MaxWidth = 1400;
            TvDiscoverStartRow.Margin = new Thickness(0, 44, 0, 0);
            TvDiscoverStartRow.Width = 2 * (MtCardW + MtCardGap);
            MtCard(TvDiscoverFind, "", "For you", "Suggestions picked for you on VNDB");
            MtCard(TvDiscoverByMood, "", "By mood", "Pick how you want to feel tonight");
            MtCard(TvDiscoverLikeGame, "", "Like a game in my library", "Choose one title, get its neighbours");
            MtCard(TvDiscoverLikeFavs, "", "Like my favorites", "Based on the titles you starred");
            _mtMoods ??= BuildMtMoods();
            inner.Children.Add(_mtMoods);
        }
        else
        {
            ((Panel)panel.Parent).Children.Remove(panel);
            TvDiscoverStripClip.Children.Add(panel);
            Grid.SetRow(panel, 0); Grid.SetRowSpan(panel, 1); Panel.SetZIndex(panel, 0);
            panel.Margin = new Thickness(14, 8, 0, 8); panel.Padding = new Thickness(30, 18, 180, 20); panel.CornerRadius = new CornerRadius(18, 0, 0, 18);
            panel.VerticalAlignment = VerticalAlignment.Top;
            if (_mtStartKicker is not null) inner.Children.Remove(_mtStartKicker);
            if (_mtMoods is not null) inner.Children.Remove(_mtMoods);
            TvDiscoverStripEmptyTitle.SetResourceReference(TextBlock.FontFamilyProperty, "SerifHeadingFont");
            TvDiscoverStripEmptyTitle.FontSize = 34; TvDiscoverStripEmptyTitle.Margin = new Thickness(0);
            TvDiscoverStripEmptyText.FontSize = 21; TvDiscoverStripEmptyText.Margin = new Thickness(0, 6, 0, 0); TvDiscoverStripEmptyText.MaxWidth = 1000;
            TvDiscoverStartRow.Margin = new Thickness(0, 16, 0, 0);
            TvDiscoverStartRow.Width = double.NaN;
            foreach (var (b, o) in _mtStartOrig) { b.Content = o.Content; b.Width = o.W; b.Height = o.H; b.Padding = o.Pad; b.Margin = o.Margin; b.HorizontalContentAlignment = o.Hca; b.IsEnabled = true; }
            _mtStartOrig.Clear(); _mtCardText.Clear();
            StyleDiscoverStart();
            if (_discover is { } d) UpdateDiscoverStart(d);
        }
        MtSyncStart();
        Log.Info($"muted TEST: Discover start {(on ? "cards (2×2) and quick moods" : "back to the start panel")}");
    }

    private TextBlock MtKicker(string text)
    {
        var k = MtText(text, 21, "AccentBrush", FontWeights.SemiBold);
        k.TextWrapping = TextWrapping.NoWrap;
        k.Margin = new Thickness(2, 0, 0, 0);
        k.Text = string.Join(" ", text.ToCharArray()); // a little letter spacing (WPF has none)
        return k;
    }

    private void MtCard(Button b, string glyph, string title, string sub)
    {
        _mtStartOrig[b] = (b.Content, b.Width, b.Height, b.Padding, b.Margin, b.HorizontalContentAlignment);
        var icon = new TextBlock { Text = glyph, FontSize = 34, Width = 56, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        var t = new TextBlock { Text = title, FontSize = 29, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        var s = new TextBlock { Text = sub, FontSize = 21, Margin = new Thickness(0, 4, 0, 0), Opacity = 0.82, TextTrimming = TextTrimming.CharacterEllipsis };
        s.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { t, s } };
        var g = new DockPanel { LastChildFill = true, Width = MtCardW - 36 - 30 - 6, HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(icon, Dock.Left);
        g.Children.Add(icon); g.Children.Add(text);
        b.Content = g;
        b.Width = MtCardW; b.Height = MtCardH; b.Padding = new Thickness(36, 0, 30, 0); b.Margin = new Thickness(0, 0, MtCardGap, MtCardGap);
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        _mtCardText[b] = (t, s);
    }

    private StackPanel BuildMtMoods()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 0) };
        AutomationProperties.SetName(row, "Quick moods");
        var label = MtText("Quick moods", 22, "T_FFEADFD9");
        label.Margin = new Thickness(0, 0, 26, 0);
        row.Children.Add(label);
        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, tag, len) in MtMoodChips)
        {
            var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "dmood", Height = 56, FontSize = 22, Padding = new Thickness(26, 0, 26, 0), Margin = new Thickness(0, 0, 16, 0), Content = text };
            AutomationProperties.SetName(b, $"Quick mood: {text}");
            b.Click += (_, _) => MtQuickMood(text, tag, len);
            chips.Children.Add(b);
        }
        row.Children.Add(chips);
        return row;
    }

    /// <summary>The start cards follow the search state (Searching… / Try again on For you) and what is available.</summary>
    private void MtSyncStart()
    {
        bool on = _mtStartApplied;
        bool start = TvDiscoverStripEmpty.Visibility == Visibility.Visible;
        TvDiscoverHeadBlock.Visibility = on && start && TvDiscoverStatus.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (!on || _discover is not { } d) return;
        if (_mtCardText.TryGetValue(TvDiscoverFind, out var find))
        {
            find.Title.Text = d.Busy ? "Searching…" : d.LastError is not null ? "Try again" : "For you";
            find.Sub.Text = d.Busy ? "Looking on VNDB" : d.LastError is not null ? "VNDB didn't answer" : "Suggestions picked for you on VNDB";
        }
        TvDiscoverLikeGame.Visibility = TvDiscoverLikeFavs.Visibility = Visibility.Visible; // the 2×2 grid keeps its shape
        TvDiscoverLikeGame.IsEnabled = d.Games.Count > 0;
        TvDiscoverLikeFavs.IsEnabled = d.FavoriteCount > 0;
        if (_mtCardText.TryGetValue(TvDiscoverLikeGame, out var lg)) lg.Sub.Text = d.Games.Count > 0 ? "Choose one title, get its neighbours" : "Add a visual novel to your Library first";
        if (_mtCardText.TryGetValue(TvDiscoverLikeFavs, out var lf)) lf.Sub.Text = d.FavoriteCount > 0 ? "Based on the titles you starred" : "Star a title (game menu › Favorite) to use this";
        TvDiscoverStripEmptyTitle.Visibility = Visibility.Visible;
    }

    /// <summary>For you (start card and mode): general recommendations — no starting game, no tags, any length — searched at once.</summary>
    private void MtForYou(string how)
    {
        if (_discover is not { } d || d.Busy) { DiscoverStartFind(how); return; }
        d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = 0;
        Log.Info($"muted TEST: For you ({how}): general recommendations");
        DiscoverStartFind(how);
    }

    /// <summary>A quick mood chip: that one tag (or the Short length), no starting game, searched at once (Refine shows the same choice).</summary>
    private void MtQuickMood(string label, string? tagId, int length)
    {
        if (_discover is not { } d) return;
        if (d.Busy) { Log.Info($"muted TEST: quick mood {label} while searching: ignored"); return; }
        d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = length;
        if (tagId is not null && DiscoverTagCatalog.Suggested.FirstOrDefault(t => t.Id == tagId) is { } tag) d.ToggleTag(tag);
        _dStartFocus = PadNavigator.FocusOf(this) as Button;
        Log.Info($"muted TEST: quick mood '{label}' → {(tagId is not null ? $"tag {tagId}" : $"length {length}")}");
        DiscoverStartFind($"quick mood {label}");
    }

    /// <summary>Controller moves inside the start cards and the mood chips: by position (2×2 grid, then the chips row). True when handled.</summary>
    private bool MtStartPad(FrameworkElement f, NavCommand cmd)
    {
        if (!_mtStartApplied || !TvDiscoverStripEmpty.IsAncestorOf(f) || cmd is not (NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right)) return false;
        var moved = PadNavigator.Move(TvDiscoverStripEmpty, cmd, null, (_, _) => { });
        if (moved is null && cmd == NavCommand.Up) PadNavigator.SetFocus(TvTabDiscover);
        QueueTvHints();
        return true;
    }

    // ===================================================================================================================== results

    private bool _mtResApplied;
    private StackPanel? _mtModes;
    private Button? _mtHideSaved;
    private Border? _mtHeroFrame;
    private (Brush? Bg, Brush? Line)? _mtRailPill;

    private void MtApplyResults(bool on)
    {
        if (on != _mtResApplied)
        {
            _mtResApplied = on;
            foreach (var shade in TvDiscoverHeroArt.Children.OfType<Border>().Where(b => !ReferenceEquals(b, _mtHeroFrame))) shade.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            TvDiscoverInfoBacking.Opacity = on ? 0 : 1;
            TvDiscoverInfo.VerticalAlignment = on ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            TvDiscoverInfo.MaxWidth = on ? 860 : 1060;
            TvDiscoverInfo.Margin = new Thickness(20, 0, 0, on ? 30 : 6);
            TvDiscoverPager.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            _mtRailPill ??= (TvDiscoverRailHeading.Background, TvDiscoverRailHeading.BorderBrush);
            TvDiscoverRailHeading.Background = on ? Brushes.Transparent : _mtRailPill.Value.Bg;
            TvDiscoverRailHeading.BorderBrush = on ? Brushes.Transparent : _mtRailPill.Value.Line;
            if (TvDiscoverRailHeading.Child is TextBlock rh) { if (on) rh.SetResourceReference(TextBlock.FontFamilyProperty, "SerifHeadingFont"); else rh.ClearValue(TextBlock.FontFamilyProperty); rh.FontSize = on ? 30 : 24; }
            TvDiscoverStripCountPill.Background = on ? Brushes.Transparent : _mtRailPill.Value.Bg;
            TvDiscoverStripCountPill.BorderBrush = on ? Brushes.Transparent : _mtRailPill.Value.Line;
            if (on)
            {
                _mtModes ??= BuildMtModes();
                if (!TvDiscoverStripHead.Children.Contains(_mtModes)) TvDiscoverStripHead.Children.Insert(0, _mtModes);
            }
            else if (_mtModes is not null) TvDiscoverStripHead.Children.Remove(_mtModes);
            if (_mtHeroFrame is not null) _mtHeroFrame.Visibility = Visibility.Collapsed;
            if (_mtHeroGlow is not null) _mtHeroGlow.Visibility = Visibility.Collapsed;
            if (!on) { TvDiscoverHeroImg.Clip = null; ResetHeroPlacement(); }
            Log.Info($"muted TEST: Discover results {(on ? "framed screenshot on the right, modes on top" : "full-screen preview")}");
        }
        if (on) MtSyncModes();
        V8SyncDiscover(); // v1.78
    }

    private StackPanel BuildMtModes()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 6) };
        AutomationProperties.SetName(p, "Recommendation modes");
        Button Mode(string key, string label, Action run)
        {
            var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "dmode", DataContext = key, Height = 52, FontSize = 20, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 8, 0), Content = label };
            AutomationProperties.SetName(b, $"Mode: {label}");
            b.Click += (_, _) => run();
            p.Children.Add(b);
            return b;
        }
        Mode("general", "For you", () => MtForYou("mode bar"));
        Mode("mood", "By mood", () => TvDiscoverByMood_Click(TvDiscoverByMood, new RoutedEventArgs()));
        Mode("game", "Like a game", () => { if (_discover?.Games.Count > 0) TvDiscoverLikeGame_Click(TvDiscoverLikeGame, new RoutedEventArgs()); });
        Mode("favs", "Like favorites", () => { if (_discover?.FavoriteCount > 0) TvDiscoverLikeFavs_Click(TvDiscoverLikeFavs, new RoutedEventArgs()); });
        var hide = new TextBlock { FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        _mtHideSaved = new Button { Style = (Style)FindResource("TvButton"), Tag = "dhidesaved", Height = 52, FontSize = 20, Padding = new Thickness(20, 0, 22, 0), Margin = new Thickness(18, 0, 0, 0), Content = hide };
        _mtHideSaved.Click += (_, _) => MtToggleHideSaved();
        p.Children.Add(_mtHideSaved);
        return p;
    }

    /// <summary>The applied mode is filled; Hide saved shows its state (☐ / ☑).</summary>
    private void MtSyncModes()
    {
        if (_mtModes is null || _discover is not { } d) return;
        string active = d.AppliedKind switch
        {
            DiscoverBasisKind.LikeGame => "game", DiscoverBasisKind.LikeFavorites => "favs", DiscoverBasisKind.TagsOnly => "mood", DiscoverBasisKind.General => "general", _ => "",
        };
        foreach (var b in _mtModes.Children.OfType<Button>().Where(x => x.Tag as string == "dmode"))
        {
            bool on = (string)b.DataContext == active;
            var st = (Style)FindResource(on ? "TvAccentButton" : "TvButton");
            if (!ReferenceEquals(b.Style, st)) b.Style = st;
            AutomationProperties.SetItemStatus(b, on ? "current" : "");
            b.IsEnabled = (string)b.DataContext switch { "game" => d.Games.Count > 0, "favs" => d.FavoriteCount > 0, _ => true };
        }
        if (_mtHideSaved?.Content is TextBlock t)
        {
            bool hide = DiscoverHideApplied;
            t.Text = (hide ? "☑" : "☐") + "  Hide saved";
            AutomationProperties.SetName(_mtHideSaved, $"Hide saved titles: {(hide ? "on" : "off")}");
        }
    }

    /// <summary>Hide saved: titles in Want to read leave (or come back to) the rail at once, without a new search.</summary>
    private void MtToggleHideSaved()
    {
        if (_discover is not { } d) return;
        bool to = !DiscoverHideApplied;
        d.SetHideApplied(to);
        var near = DiscoverArtRow;
        bool moved = ApplyDiscoverHidden(near, to ? "Hide saved on" : "Hide saved off");
        MtSyncModes();
        if (_mtHideSaved is not null && !_mtHideSaved.IsKeyboardFocusWithin && moved) { }
        if (_mtHideSaved is { IsVisible: true }) PadNavigator.SetFocus(_mtHideSaved);
        Cue(UiCue.Confirm, "hide saved");
        Log.Info($"muted TEST: Hide saved → {(to ? "on" : "off")}; {_dPool.Count} suggestion(s) shown");
        QueueTvHints();
    }

    /// <summary>The room for the framed screenshot (hero units): right of the text, below the top controls, above the pager / rail.</summary>
    private Rect MtHeroRoom()
    {
        if (V8HeroRoom() is { } v8room) return v8room; // v1.78 right of the left column, under the modes, above the arrows
        double W = TvDiscoverHero.ActualWidth;
        double k = TvScale.ScaleX > 0 ? TvScale.ScaleX : 1;
        Rect Of(FrameworkElement e) => e.IsVisible || e.Visibility == Visibility.Hidden
            ? e.TransformToVisual(TvDiscoverHero).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)) : Rect.Empty;
        var head = Of(TvDiscoverHeadBlock); var tabs = Of(TvHeader); var info = Of(TvDiscoverInfo);
        var pager = Of(TvDiscoverPager); var rail = Of(TvDiscoverRailBlock);
        double top = Math.Max(head.IsEmpty ? 0 : head.Bottom, tabs.IsEmpty ? 0 : tabs.Bottom) + 34 * k;
        double bottom = !pager.IsEmpty && pager.Height > 0 ? pager.Top - 14 * k : !rail.IsEmpty ? rail.Top - 40 * k : TvDiscoverHero.ActualHeight * 0.7;
        double right = W - 92 * k;
        double left = Math.Max(W * 0.44, info.IsEmpty ? 0 : info.Right + 64 * k);
        return new Rect(new Point(left, top), new Point(Math.Max(left + 1, right), Math.Max(top + 1, bottom)));
    }

    /// <summary>The screenshot whole (aspect kept, never cropped, at most 2.5× enlarged), framed with rounded corners at the right of its room.</summary>
    private string MtPlaceHero(BitmapSource bmp)
    {
        _heroBounded = null;
        var room = MtHeroRoom();
        double dpi = VisualTreeHelperDpi();
        double ar = (double)bmp.PixelWidth / Math.Max(1, bmp.PixelHeight);
        double w = Math.Min(room.Width, room.Height * ar), h = w / ar;
        double cap = HeroLayout.MaxEnlargement * bmp.PixelWidth / dpi; // a small picture stays sharp
        if (w > cap) { w = cap; h = w / ar; }
        double x = room.Right - w, y = V8DiscoverOn ? room.Top : room.Top + (room.Height - h) / 2; // v1.78 top-aligned with the title
        var img = TvDiscoverHeroImg;
        img.Stretch = Stretch.Fill; img.Width = w; img.Height = h;
        img.HorizontalAlignment = HorizontalAlignment.Left; img.VerticalAlignment = VerticalAlignment.Top;
        img.Margin = new Thickness(x, y, 0, 0);
        img.OpacityMask = null; TvDiscoverHeroFeather.OpacityMask = null;
        img.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 18, 18);
        Panel.SetZIndex(TvDiscoverHeroFeather, 5);
        TvDiscoverHeroSoft.Source = null; TvDiscoverHeroSoft.Visibility = Visibility.Collapsed;
        if (_mtHeroFrame is null)
        {
            _mtHeroFrame = new Border { CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(2), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 10, Direction = 270, Opacity = 0.5, Color = Colors.Black } };
            _mtHeroFrame.SetResourceReference(Border.BackgroundProperty, "MtSurfaceBrush");
            _mtHeroFrame.SetResourceReference(Border.BorderBrushProperty, "MtBorderBrush");
            TvDiscoverHeroArt.Children.Insert(0, _mtHeroFrame);
        }
        _mtHeroFrame.Visibility = Visibility.Visible;
        _mtHeroFrame.Width = w + 8; _mtHeroFrame.Height = h + 8; _mtHeroFrame.Margin = new Thickness(x - 4, y - 4, 0, 0);
        MtPlaceGlow(bmp, x, y, w, h);
        V8PlaceShotControls(x, y, w, h); // v1.78 the counter on the picture, the dots and arrows under it
        return $"framed (whole, Muted layout): {w * dpi:0}x{h * dpi:0} at {x * dpi:0},{y * dpi:0} in room {room.Left * dpi:0},{room.Top * dpi:0} {room.Width * dpi:0}x{room.Height * dpi:0} (whole picture, enlarged {w * dpi / bmp.PixelWidth:0.00}x)";
    }

    private Image? _mtHeroGlow;
    private BitmapSource? _mtGlowFrom, _mtGlowTiny;

    /// <summary>
    /// v1.70 a very faint colour glow around the framed screenshot that fades into the page: the picture's own colours from a tiny copy
    /// (about 16 px wide, smoothed when drawn large), so there is no blur effect to render; text and the rail stay on the dark page.
    /// </summary>
    private void MtPlaceGlow(BitmapSource bmp, double x, double y, double w, double h)
    {
        if (_mtHeroGlow is null)
        {
            _mtHeroGlow = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Opacity = 0.30,
                OpacityMask = new RadialGradientBrush(new GradientStopCollection { new(Color.FromArgb(0xFF, 0, 0, 0), 0), new(Color.FromArgb(0x80, 0, 0, 0), 0.55), new(Color.FromArgb(0, 0, 0, 0), 1) }) };
            RenderOptions.SetBitmapScalingMode(_mtHeroGlow, BitmapScalingMode.Linear);
            AutomationProperties.SetName(_mtHeroGlow, "Preview glow");
            TvDiscoverHeroArt.Children.Insert(0, _mtHeroGlow);
        }
        if (!ReferenceEquals(bmp, _mtGlowFrom))
        {
            _mtGlowFrom = bmp;
            double k = 16.0 / Math.Max(1, bmp.PixelWidth);
            var tiny = new TransformedBitmap(bmp, new ScaleTransform(k, k));
            tiny.Freeze();
            _mtGlowTiny = tiny;
        }
        double padX = w * 0.22, padY = h * 0.30;
        _mtHeroGlow.Source = _mtGlowTiny;
        _mtHeroGlow.Width = w + 2 * padX; _mtHeroGlow.Height = h + 2 * padY;
        _mtHeroGlow.Margin = new Thickness(x - padX, y - padY, 0, 0);
        _mtHeroGlow.Visibility = Visibility.Visible;
    }

    private void MtReplaceHero()
    {
        if (MtLay && _mtResApplied && TvDiscoverHeroImg.Source is BitmapSource b && TvDiscoverPage.IsVisible) MtPlaceHero(b);
    }

    // ---------- the primary action (results and details) ----------

    private enum MtPrimary { Save, AddToLibrary, InLibrary }

    private MtPrimary MtPrimaryOf(string vnId) => LibraryEditionsOf(vnId).Count > 0 ? MtPrimary.InLibrary : Wishlist.Contains(vnId) ? MtPrimary.AddToLibrary : MtPrimary.Save;

    /// <summary>Runs the primary action for this title: save it; add the saved title to Library (the existing Want to read flow); or nothing
    /// (it is in Library already: never a second card). Returns the log text.</summary>
    private string MtRunPrimary(Views.DiscoverRow r, string how)
    {
        string id = r.Result.Vn.Id;
        switch (MtPrimaryOf(id))
        {
            case MtPrimary.Save:
                _discover?.ToggleSave(r);
                Cue(UiCue.Confirm, "saved");
                return $"saved {id} to Want to read ({how})";
            case MtPrimary.AddToLibrary:
                if (Wishlist.Get(id) is not { } item) return $"{id}: not saved (nothing added)";
                var vm = AddWantItemToLibrary(item, $"Discover ({how})");
                _wantInstalled = null;
                Cue(vm is not null ? UiCue.Confirm : UiCue.Back, "add to library");
                return vm is null ? $"{id}: Add to Library did nothing" : $"added {id} to Library as '{vm.Title}' ({how})";
            default:
                _vm.SetStatus($"\"{r.Title}\" is already in your Library.");
                return $"{id} is already in Library: nothing added ({how})";
        }
    }

    private static (string Label, string Glyph) MtPrimaryLabel(MtPrimary p) => p switch
    {
        MtPrimary.Save => ("Want to read", ""), MtPrimary.AddToLibrary => ("Add to Library", ""), _ => ("In Library", ""),
    };

    /// <summary>Results' Save button under muted TEST (three states on the same button; called from UpdateTvDiscoverSave).</summary>
    private bool MtUpdateDiscoverSave()
    {
        if (!MtLay) { MtRestoreSaveLabels(); return false; }
        var r = DiscoverArtRow;
        var p = r is null ? MtPrimary.Save : MtPrimaryOf(r.Result.Vn.Id);
        var (label, glyph) = MtPrimaryLabel(p);
        _mtSaveOrig ??= (((TextBlock)TvDiscoverSaveOff.Children[1]).Text, ((TextBlock)TvDiscoverSaveOn.Children[1]).Text, ((TextBlock)TvDiscoverSaveOn.Children[0]).Text);
        bool off = p == MtPrimary.Save;
        ((TextBlock)TvDiscoverSaveOff.Children[1]).Text = "Want to read";
        ((TextBlock)TvDiscoverSaveOn.Children[1]).Text = off ? "Add to Library" : label; // both laid out: one width
        ((TextBlock)TvDiscoverSaveOn.Children[0]).Text = glyph;
        TvDiscoverSaveOff.Visibility = off ? Visibility.Visible : Visibility.Hidden;
        TvDiscoverSaveOn.Visibility = off ? Visibility.Hidden : Visibility.Visible;
        TvDiscoverSave.MinWidth = 300;
        var style = (Style)FindResource(p == MtPrimary.InLibrary ? "TvButton" : "TvAccentButton");
        if (!ReferenceEquals(TvDiscoverSave.Style, style)) TvDiscoverSave.Style = style;
        AutomationProperties.SetName(TvDiscoverSave, r is null ? "Want to read" : p switch
        {
            MtPrimary.Save => $"Save {r.Title} to Want to read", MtPrimary.AddToLibrary => $"Add {r.Title} to Library", _ => $"{r.Title} is in your Library",
        });
        AutomationProperties.SetHelpText(TvDiscoverSave, label);
        return true;
    }

    private (string Off, string On, string OnGlyph)? _mtSaveOrig;

    private void MtRestoreSaveLabels()
    {
        if (_mtSaveOrig is not { } o) return;
        ((TextBlock)TvDiscoverSaveOff.Children[1]).Text = o.Off;
        ((TextBlock)TvDiscoverSaveOn.Children[1]).Text = o.On;
        ((TextBlock)TvDiscoverSaveOn.Children[0]).Text = o.OnGlyph;
        TvDiscoverSave.MinWidth = 0;
        _mtSaveOrig = null;
    }

    /// <summary>Results' Save under muted TEST. True when handled (the stock toggle otherwise).</summary>
    private bool MtDiscoverSaveClick()
    {
        if (!MtLay || DiscoverArtRow is not { } r) return false;
        var before = MtPrimaryOf(r.Result.Vn.Id);
        string what = MtRunPrimary(r, "results");
        Log.Info($"muted TEST: Discover primary {before} → {MtPrimaryOf(r.Result.Vn.Id)}: {what}");
        RefreshTvDiscoverBadges(); UpdateWishlistCount(); UpdateTvDiscoverSave();
        if (before == MtPrimary.Save && ApplyDiscoverHidden(r, "saved from the preview"))
            Dispatcher.BeginInvoke(() => { if (TvDiscoverSave.IsVisible) PadNavigator.SetFocus(TvDiscoverSave); QueueTvHints(); }, DispatcherPriority.Loaded);
        QueueTvHints();
        return true;
    }

    // ===================================================================================================================== details

    private StackPanel? _mtDdMeta;
    private TextBlock? _mtDdKicker, _mtDdAlt;
    private Grid? _mtDdFacts;
    private WrapPanel? _mtDdTags;
    private bool _mtShowSpoilerTags;
    private VndbVn? _mtDdVn;
    private bool _mtDdApplied;

    /// <summary>ApplyDdLayout's muted TEST part: the plum page instead of the title's busy backdrop, the poster, the meta block, no rail.</summary>
    private void MtApplyDdLayout()
    {
        bool on = MtDdOn;
        MtHook();
        if (_mtDdMeta is null)
        {
            _mtDdKicker = MtKicker("");
            _mtDdKicker.Margin = new Thickness(4, 6, 0, 2);
            _mtDdAlt = MtText("", 26, "T_FFEADFD9", font: "SerifHeadingFont");
            _mtDdAlt.Margin = new Thickness(4, 0, 0, 2);
            _mtDdAlt.TextTrimming = TextTrimming.CharacterEllipsis; _mtDdAlt.TextWrapping = TextWrapping.NoWrap;
            _mtDdFacts = new Grid { Margin = new Thickness(0, 22, 0, 0) };
            _mtDdTags = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            AutomationProperties.SetName(_mtDdTags, "Tags");
            _mtDdMeta = new StackPanel { Children = { MtRule(new Thickness(0, 22, 0, 0)), _mtDdFacts, MtRule(new Thickness(0, 18, 0, 0)), _mtDdTags } };
            AutomationProperties.SetName(_mtDdMeta, "Facts and tags");
            DockPanel.SetDock(_mtDdMeta, Dock.Top);
            TvDdInfo.Children.Insert(TvDdInfo.Children.IndexOf(TvDdHead) + 1, _mtDdMeta);
            TvDdHeadText.Children.Insert(0, _mtDdKicker);
            TvDdHeadText.Children.Insert(1, _mtDdAlt);
        }
        if (on != _mtDdApplied || on)
        {
            _mtDdApplied = on;
            _mtDdMeta.Visibility = on && !_ddReadMore ? Visibility.Visible : Visibility.Collapsed;
            _mtDdKicker!.Visibility = _mtDdAlt!.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            TvDdTags.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            // the backdrop: a quiet plum page, never the busy screenshot at full sharpness behind everything
            TvDdSingleArt.Background = on ? MtPageBrush() : null;
            foreach (UIElement c in TvDdSingleArt.Children) c.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            // v1.77 the divider's room stays (Hidden: not drawn, but the gutter between the text column and the gallery is real)
            TvDdDivider.Visibility = on ? Visibility.Hidden : TvDdDivider.Visibility;
            if (on) TvDdPreviewFrame.SetResourceReference(Border.BackgroundProperty, "MtSurfaceBrush"); else TvDdPreviewFrame.Background = new SolidColorBrush(Color.FromRgb(0x15, 0x11, 0x0F));
            TvDdCrumbBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
        if (_mtBg is not null) _mtBg.Visibility = MtLay && (TvDiscoverPage.IsVisible || MtDdOn) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The meta block from what is known now (the suggestion, the saved data) and, once fetched, VNDB's entry.</summary>
    private void MtFillDdMeta(Views.DiscoverRow r, VndbVn? vn = null)
    {
        if (vn is not null) _mtDdVn = vn;
        else if (_mtDdVn?.Id != r.Result.Vn.Id) _mtDdVn = null;
        if (!MtDdOn || _mtDdMeta is null) return;
        vn = _mtDdVn;
        var dv = r.Result.Vn;
        var saved = Wishlist.Get(dv.Id);
        string? dev = dv.Developers.Select(d => d.Name).FirstOrDefault() ?? saved?.Developers.FirstOrDefault() ?? vn?.Developers.FirstOrDefault(); // v1.75 Library/Want: VNDB's developers too
        string? released = vn?.Released ?? dv.Released ?? saved?.Released;
        string? year = released is { Length: >= 4 } rs && int.TryParse(rs[..4], out _) ? rs[..4] : null;
        var kick = string.Join("  ·  ", new[] { dev, year }.Where(x => !string.IsNullOrWhiteSpace(x)));
        _mtDdKicker!.Text = string.Join(" ", kick.ToUpperInvariant().ToCharArray());
        _mtDdKicker.Visibility = kick.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        string? alt = vn?.AltTitle ?? dv.AltTitle ?? saved?.AltTitle;
        _mtDdAlt!.Text = AltLine(alt, r.Title); // v1.73 Show original titles (Discover and Series parts)
        _mtDdAlt.Visibility = _mtDdAlt.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        V5FillDdMeta(r, vn); // v1.75 the shared facts / tags (every route)
    }

    /// <summary>The full tag list with the spoiler / adult toggle first (B returns to "+N tags").</summary>
    private void MtOpenTagSheet(Button anchor)
    {
        if (DdRow is not { } r || _mtDdVn is not { } vn) return;
        var all = vn.Tags.Where(t => !t.Lie).OrderByDescending(t => t.Rating).ToList();
        int hidden = all.Count(t => t.Spoiler > 0 || t.Category == "ero");
        var rows = new List<SheetRow>
        {
            new(null, false, _mtShowSpoilerTags ? "Hide spoiler and adult tags" : "Show spoiler and adult tags", false, "Spoiler and adult tags", () =>
            {
                _mtShowSpoilerTags = !_mtShowSpoilerTags;
                Log.Info($"muted TEST Details: spoiler and adult tags {(_mtShowSpoilerTags ? "shown" : "hidden")}");
                MtFillDdMeta(r);
                Dispatcher.BeginInvoke(() => { if (_mtDdTags?.Children.OfType<Button>().FirstOrDefault() is { } nb) MtOpenTagSheet(nb); }, DispatcherPriority.Loaded);
            }) { Glyph = _mtShowSpoilerTags ? "" : "", Key = "spoilers", Note = $"{hidden} hidden" },
        };
        foreach (var t in all.Where(t => _mtShowSpoilerTags || (t.Spoiler == 0 && t.Category != "ero")))
            rows.Add(new(null, false, t.Name, false, t.Name, () => Dispatcher.BeginInvoke(() => { if (anchor.IsVisible) PadNavigator.SetFocus(anchor); }, DispatcherPriority.Loaded))
            { Key = "tag:" + t.Name, Note = t.Spoiler > 0 ? "spoiler" : t.Category == "ero" ? "adult" : t.Category == "tech" ? "technical" : null });
        Log.Info($"muted TEST Details: tag list for {vn.Id}: {rows.Count - 1} shown, {hidden} spoiler/adult {(_mtShowSpoilerTags ? "included" : "hidden")}");
        OpenTvSheet($"Tags · {r.Title}", _mtShowSpoilerTags ? "All tags, spoilers and adult tags included" : $"Spoiler and adult tags hidden ({hidden})", rows, anchor, "tags", focusKey: "spoilers", width: TvMenuWidth);
    }

    /// <summary>The ⋯ beside the primary action (muted TEST): Remove from Want to read (the primary no longer toggles), Open on VNDB.</summary>
    private void MtOpenDdMore(Button anchor)
    {
        if (DdRow is not { } r) return;
        string id = r.Result.Vn.Id;
        var rows = new List<SheetRow>();
        if (Wishlist.Contains(id))
            rows.Add(new(null, false, "Remove from Want to read", false, $"Remove {r.Title} from Want to read", () =>
            {
                ToggleDdSaved(r); RefreshTvDiscoverBadges(); UpdateWishlistCount(); _ddHiddenDirty = true;
                Log.Info($"muted TEST Details: removed {id} from Want to read (⋯)");
                BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null); RefocusDdAction("ddsave");
            }) { Glyph = "", Key = "remove" });
        rows.Add(new(null, false, "Open on VNDB", false, "Open on VNDB in the browser", () => { _discover?.OpenOnVndb(r); RefocusDdAction("ddmtmore"); }) { Glyph = "", Key = "vndb" });
        Log.Info($"muted TEST Details: ⋯ for {id}: {string.Join(", ", rows.Select(x => x.Key))}");
        OpenTvSheet(r.Title, "More", rows, anchor, "details more", focusKey: rows[0].Key, onCancel: () => RefocusDdAction("ddmtmore"), width: TvMenuWidth);
    }

    /// <summary>Controller rules for the meta block's "+N tags" (between the title and the links / actions). True when handled.</summary>
    private bool MtDdPad(FrameworkElement? f, NavCommand cmd, List<Button> actions, Button? current)
    {
        if (!MtDdOn || f is null) return false;
        var tagsBtn = _mtDdTags?.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible);
        if (f.Tag as string == "ddtagsmore")
        {
            switch (cmd)
            {
                case NavCommand.Down:
                    if (TvDdLinks.IsVisible && TvDdLinks.Children.OfType<Button>().FirstOrDefault() is { } l0) PadNavigator.SetFocus(l0);
                    else if (actions.Count > 0) PadNavigator.SetFocus(actions[0]);
                    break;
                case NavCommand.Right when current is { IsVisible: true }: PadNavigator.SetFocus(current); break;
                case NavCommand.Accept: PadNavigator.Activate(f); break;
                case NavCommand.Back: CloseTvDiscoverDetails("B"); break;
            }
            QueueTvHints();
            return true;
        }
        if (cmd == NavCommand.Up && tagsBtn is not null)
        {
            bool inLinks = TvDdLinks.IsAncestorOf(f);
            bool firstRowAction = TvDdActions.IsAncestorOf(f) && !(TvDdLinks.IsVisible && TvDdLinks.Children.OfType<Button>().Any());
            if (inLinks || firstRowAction) { PadNavigator.SetFocus(tagsBtn); QueueTvHints(); return true; }
        }
        return false;
    }
}
