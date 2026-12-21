using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
/// v1.30 Discover Refine (reference: _work\v1.30\refs\refine-tags-midnight-train.jpeg): a full-screen TV screen in place of the
/// form under the posters. Source, Tags and Options are visited in any order with LB / RB; the Tags section shows large
/// illustrated cards for common VNDB tags (the verified ids of <see cref="DiscoverTagCatalog"/>) with the full catalog by name
/// below. Find suggestions is reachable from every section (Down at the end, or X). B closes a picker first, then leaves
/// Refine with the filters as they were (the search and results stay), back on the control that opened it.
/// </summary>
public partial class MainWindow
{
    private static readonly string[] RefSectionNames = ["Source", "Tags", "Options"];
    private static readonly string[] RefTitles = ["Where should suggestions start?", "What are you in the mood for?", "Anything else?"];
    private bool TvRefineOpen => TvRefinePage.Visibility == Visibility.Visible;
    private int _refSection = 1;
    private Views.DiscoverWindow.RefineState? _refSnapshot;
    private FrameworkElement? _refFrom;
    private readonly List<Button> _refCards = [];
    private int _refCard;
    private List<SetRow> _refRows = [];
    private (string Title, SetRow From, List<Button> Items)? _refPicker;
    private bool _refInit;

    private void TvDiscoverRefine_Click(object sender, RoutedEventArgs e) => OpenTvRefine(sender as FrameworkElement, "Refine button");
    private void TvDiscoverRetry_Click(object sender, RoutedEventArgs e) { Log.Info("TV Discover: Retry"); _discover?.Find(); }
    private void TvRefFind_Click(object sender, RoutedEventArgs e) => ApplyTvRefine("Find suggestions");

    /// <summary>v1.31 Match any tag ⇄ Match all tags (results must satisfy it; the next Find suggestions applies it).</summary>
    private void TvRefMode_Click(object sender, RoutedEventArgs e)
    {
        if (_discover is not { } d) return;
        d.TagMode = d.TagMode == TagMatch.All ? TagMatch.Any : TagMatch.All;
        Cue(UiCue.Navigate, "tag matching");
        Log.Info($"TV Refine: tag matching → {d.TagMode} ({d.TagsText})");
        UpdateRefTagControls();
        UpdateRefSelected();
        QueueTvHints();
    }

    private void TvRefClear_Click(object sender, RoutedEventArgs e) => ClearRefTags("Clear tags button");

    /// <summary>v1.31 Clear tags from the button or Y anywhere in Tags; focus stays where it was when it can (a card), else the search box.</summary>
    private void ClearRefTags(string how)
    {
        if (_discover is not { } d || d.Tags.Count == 0) return;
        bool onClear = ReferenceEquals(PadNavigator.FocusOf(this), TvRefClear);
        d.ClearTagsQuiet();
        Cue(UiCue.Back, "tags cleared");
        Log.Info($"TV Refine: tags cleared ({how})");
        foreach (var c in _refCards) UpdateRefCard(c);
        if (_refCards.Count != DiscoverTagCatalog.Suggested.Count) BuildRefCards(); // extra (searched) tags leave the row
        BuildRefMatches();
        UpdateRefSelected();
        if (onClear) Dispatcher.BeginInvoke(() => PadNavigator.SetFocus(TvRefSearch), DispatcherPriority.Loaded);
        QueueTvHints();
    }

    /// <summary>v1.31 Reset filters: the normal search (see <see cref="Views.DiscoverWindow.DefaultState"/>); Find suggestions applies it.</summary>
    private void ResetRefine()
    {
        if (_discover is not { } d) return;
        d.ResetFilters();
        Cue(UiCue.Back, "filters reset");
        Log.Info($"TV Refine: filters reset → {d.FilterSummary}");
        BuildRefSources();
        ShowRefSection(_refSection, focus: false);
        Dispatcher.BeginInvoke(() => { if (_refRows.FirstOrDefault(x => x.Key == "reset")?.Ui is { } u) PadNavigator.SetFocus(u); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    private void UpdateRefTagControls()
    {
        if (_discover is not { } d) return;
        TvRefMode.Content = d.TagMode == TagMatch.All ? "Match: all tags" : "Match: any tag";
        System.Windows.Automation.AutomationProperties.SetName(TvRefMode, d.TagMode == TagMatch.All ? "Tag matching: every chosen tag. Press to match any" : "Tag matching: any chosen tag. Press to match all");
        bool had = ReferenceEquals(PadNavigator.FocusOf(this), TvRefClear);
        TvRefClear.IsEnabled = d.Tags.Count > 0;
        if (had && !TvRefClear.IsEnabled) PadNavigator.SetFocus(TvRefSearch);
    }

    private void OpenTvRefine(FrameworkElement? from, string how, int? section = null)
    {
        if (_discover is not { } d || TvRefineOpen) return;
        if (!_refInit)
        {
            _refInit = true;
            TvRefSearch.TextChanged += (_, _) => { TvRefSearchHint.Visibility = TvRefSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; _discover?.SearchTagNames(TvRefSearch.Text); };
            TvRefCardsScroll.SizeChanged += (_, _) => SizeRefCards();
            // v1.38: when the viewport or the content changes height under a scrolled grid (a row above or below grows, cards
            // are rebuilt after a tag is added), the focused card and its whole ring are brought back into view; without
            // focus in the grid, a grid that was at its end stays at its end (the last row never ends up under the row below).
            TvRefCardsScroll.ScrollChanged += (_, e) =>
            {
                if (e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0) return;
                bool wasAtEnd = e.VerticalOffset - e.VerticalChange >= (e.ExtentHeight - e.ExtentHeightChange) - (e.ViewportHeight - e.ViewportHeightChange) - 1;
                Dispatcher.BeginInvoke(() =>
                {
                    if (PadNavigator.FocusOf(this) is Button fb && TvRefCards.IsAncestorOf(fb)) RevealRefCard(fb, "viewport changed");
                    else if (wasAtEnd) TvRefCardsScroll.ScrollToVerticalOffset(TvRefCardsScroll.ScrollableHeight);
                }, DispatcherPriority.Loaded);
            };
        }
        _refSnapshot = d.GetState();
        _refFrom = from ?? PadNavigator.FocusOf(this) as FrameworkElement;
        _refPicker = null;
        TvRefinePage.Visibility = Visibility.Visible;
        StyleRefineSurface(); // v1.61 Muted: a calm gradient from the current artwork's colour
        ShowRefSection(section ?? _refSection, focus: true);
        Cue(UiCue.Confirm, "Refine opened");
        if (Animate) PanelEntrance(TvRefineCard, 170, 14);
        Log.Info($"TV Discover: Refine opened ({how}); filters: {d.FilterSummary}");
    }

    /// <summary>B: the filters go back to how they were; the search and the posters are untouched.</summary>
    private void CloseTvRefine(string how)
    {
        if (!TvRefineOpen) return;
        // v1.61 before any suggestions, what was chosen stays as the draft (the start panel's Find suggestions uses it); with suggestions
        // on screen, B keeps them and the filters they were found with, as before
        bool keepDraft = _discover is { } dk && dk.CurrentRows.Count == 0 && !dk.GetState().SameAs(_refSnapshot ?? dk.GetState());
        if (_refSnapshot is { } snap && !keepDraft) _discover?.SetState(snap);
        if (keepDraft) Log.Info($"TV Discover: Refine closed before any suggestions; the chosen filters stay for Find suggestions: {_discover?.FilterSummary}");
        HideTvRefine();
        Cue(UiCue.Back, "Refine closed");
        Log.Info($"TV Discover: Refine closed ({how}); filters unchanged: {_discover?.FilterSummary}");
        UpdateTvDiscoverStatus();
        Dispatcher.BeginInvoke(() =>
        {
            if (_refFrom is { IsVisible: true } f) PadNavigator.SetFocus(f); else FocusTvDiscoverStrip();
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void ApplyTvRefine(string how)
    {
        if (_discover is not { } d || !TvRefineOpen) return;
        if (d.FindBlocker is { } why)
        {
            // Nothing to search with: say so here (Refine stays open, nothing else changes).
            TvRefSelected.Text = why; TvRefCheck.Visibility = Visibility.Collapsed;
            Cue(UiCue.Back, "Find blocked");
            Log.Info($"TV Discover: {how} from Refine not run: {why}");
            return;
        }
        HideTvRefine();
        Log.Info($"TV Discover: {how} from Refine: {d.FilterSummary}");
        Cue(UiCue.Confirm, "Find suggestions");
        PadNavigator.SetFocus(TvDiscoverRefine); // the new posters take focus when they arrive (SyncTvDiscoverStrip)
        d.Find();
        UpdateTvDiscoverStatus();
        QueueTvHints();
    }

    private void HideTvRefine()
    {
        TvRefinePage.Visibility = Visibility.Collapsed;
        _refPicker = null;
        HideRefPreview(); // v1.43
        if (OskOpen) CloseOsk(keep: true, "Refine closed");
    }

    // ---------- Sections ----------

    private void ShowRefSection(int section, bool focus)
    {
        if (_discover is not { } d) return;
        _refSection = Math.Clamp(section, 0, 2);
        _refPicker = null;
        HideRefPreview(); // v1.43
        TvRefTitle.Text = RefTitles[_refSection];
        TvRefTabRow.Children.Clear();
        for (int i = 0; i < 3; i++)
        {
            var t = new TextBlock { Text = RefSectionNames[i], FontSize = 26, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Center };
            if (i == _refSection) { t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); t.FontWeight = FontWeights.SemiBold; }
            else t.Foreground = (Brush)FindResource("T_FFF8F1EC");
            var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Opacity = i == _refSection ? 1 : 0 };
            bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var sp = new StackPanel { Margin = new Thickness(0, 0, 30, 0), Children = { t, bar } };
            int idx = i;
            sp.MouseLeftButtonUp += (_, _) => ShowRefSection(idx, focus: true);
            TvRefTabRow.Children.Add(sp);
        }
        bool tags = _refSection == 1;
        TvRefTagsView.Visibility = tags ? Visibility.Visible : Visibility.Collapsed;
        TvRefRowsScroll.Visibility = tags ? Visibility.Collapsed : Visibility.Visible;
        if (tags) { BuildRefSources(); BuildRefCards(); BuildRefMatches(); }
        else BuildRefRows();
        UpdateRefSelected();
        if (focus)
            Dispatcher.BeginInvoke(() =>
            {
                if (tags && _refCards.Count > 0) FocusRefCard(Math.Clamp(_refCard, 0, _refCards.Count - 1));
                else if (_refRows.FirstOrDefault(r => r.Ui is { IsVisible: true, IsEnabled: true }) is { Ui: { } u }) PadNavigator.SetFocus(u);
                else PadNavigator.SetFocus(TvRefFind);
                QueueTvHints();
            }, DispatcherPriority.Loaded);
    }

    private void UpdateRefSelected()
    {
        if (_discover is not { } d) return;
        var tags = d.Tags;
        // v1.34 the draft in words: General recommendations / Tags only: … / Like CLANNAD · … (applied only by Find suggestions)
        TvRefSelected.Text = _refSection == 1
            ? DiscoverBasis.Lead(d.Mode, d.StartGameTitle, d.TagsText) + (tags.Count == 0 && d.Mode != DiscoverBasis.ModeNone ? "  ·  any mood" : "") + (d.TagsFull ? "   (5 tags is the most)" : "")
            : d.FilterSummary;
        TvRefCheck.Visibility = Visibility.Visible;
        // v1.31 the Discover page still shows the results of the applied filters until Find suggestions
        TvRefPending.Visibility = d.Applied is not null && d.Pending ? Visibility.Visible : Visibility.Collapsed;
        TvRefPending.Text = "Not applied yet · Find suggestions to apply, B to keep the current results";
        UpdateRefHideSaved();
    }

    /// <summary>v1.32 the button beside Find suggestions shows the value being edited (and whether it differs from the applied one).</summary>
    private void UpdateRefHideSaved()
    {
        if (_discover is not { } d) return;
        bool on = d.HideWanted;
        TvRefHideSavedValue.Text = on ? "Hidden" : "Shown";
        TvRefHideSavedIcon.Text = on ? "\uED1A" : "\uE8A4";
        bool pending = d.Applied is { } a && a.State.HideWanted != on;
        System.Windows.Automation.AutomationProperties.SetName(TvRefHideSaved, $"Want to read titles: {(on ? "hidden" : "shown")}{(pending ? " (not applied yet)" : "")}. Press to {(on ? "show" : "hide")} them");
        System.Windows.Automation.AutomationProperties.SetHelpText(TvRefHideSaved, on ? "Show Want to read titles" : "Hide Want to read titles");
    }

    private void TvRefHideSaved_Click(object sender, RoutedEventArgs e)
    {
        if (_discover is not { } d) return;
        d.HideWanted = !d.HideWanted;
        Cue(UiCue.Navigate, "Refine: Want to read titles");
        Log.Info($"TV Refine: Hide titles in Want to read → {(d.HideWanted ? "on" : "off")} (button; {(d.Pending ? "not applied yet" : "same as applied")})");
        if (_refSection != 1) BuildRefRows();
        UpdateRefSelected();
        QueueTvHints();
    }

    // ---------- v1.34 Start from, at the top of Tags ----------

    /// <summary>
    /// No starting game (general recommendations, or the chosen tags only), Like [a game] (A opens the game list), My favorites (when
    /// there are some). The draft's choice is filled; nothing is applied before Find suggestions succeeds.
    /// </summary>
    private void BuildRefSources()
    {
        if (_discover is not { } d) return;
        TvRefSources.Children.Clear();
        void Chip(int mode, string text, string help, Action run)
        {
            bool on = d.Mode == mode;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (on) row.Children.Add(new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE73E", FontSize = 17, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("OnAccentBrush") });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520 });
            var b = new Button { Style = (Style)FindResource(on ? "TvAccentButton" : "TvButton"), Tag = "refsrc", DataContext = mode, Height = 56, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 0), Content = row };
            System.Windows.Automation.AutomationProperties.SetName(b, $"Start from: {text}{(on ? ", chosen" : "")}");
            System.Windows.Automation.AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            System.Windows.Automation.AutomationProperties.SetHelpText(b, help);
            b.Click += (_, _) => run();
            TvRefSources.Children.Add(b);
        }
        Chip(DiscoverBasis.ModeNone, DiscoverBasis.NoStartingGame, d.Mode == DiscoverBasis.ModeNone ? "Chosen: general recommendations, or your tags only" : "No starting game", () => ChooseRefSource(DiscoverBasis.ModeNone, "chip"));
        if (d.Games.Count > 0)
            Chip(DiscoverBasis.ModeGame, d.StartGameTitle is { } gt ? $"Like {gt}  ▾" : "Like a game in my library…", "Choose the game to start from", () => OpenRefGamePicker(fromTags: true));
        if (d.FavoriteCount > 0)
            Chip(DiscoverBasis.ModeFavorites, "Like my favorites", d.Mode == DiscoverBasis.ModeFavorites ? "Chosen: like my favorites" : "Like my favorites", () => ChooseRefSource(DiscoverBasis.ModeFavorites, "chip"));
    }

    private void ChooseRefSource(int mode, string how)
    {
        if (_discover is not { } d) return;
        bool focused = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "refsrc" };
        if (d.Mode != mode) { d.SetMode(mode); Cue(UiCue.Navigate, "Refine: start from"); }
        Log.Info($"TV Refine: start from → {d.ModeNames[d.Mode]} ({how}; {(d.Pending ? "not applied yet" : "same as applied")})");
        BuildRefSources();
        UpdateRefSelected();
        if (focused) Dispatcher.BeginInvoke(() => FocusRefSource(mode), DispatcherPriority.Loaded);
        QueueTvHints();
    }

    private void FocusRefSource(int mode)
    {
        var chips = TvRefSources.Children.OfType<Button>().ToList();
        if ((chips.FirstOrDefault(b => b.DataContext is int m && m == mode) ?? chips.FirstOrDefault()) is { } c) PadNavigator.SetFocus(c);
        QueueTvHints();
    }

    /// <summary>How many tag cards the first row holds (Down from Start from lands in it).</summary>
    private int RefFirstRowCount()
    {
        int n = 0;
        for (int i = 0; i < _refCards.Count; i++) { if (i > 0 && RefCardInRow(i, -1) is not null) break; n++; }
        return Math.Max(1, n);
    }

    // ---------- Tags: text-only cards (v1.32) ----------

    /// <summary>
    /// v1.32 the featured tags as clean text cards (the generated mood illustrations are gone; artwork may be chosen later). Each
    /// card has one fixed size; selecting only changes colours and opacities: the accent fill and edge, the check and the
    /// "Selected" line (always laid out). Focus is the white ring outside the card.
    /// </summary>
    private void BuildRefCards()
    {
        if (_discover is not { } d) return;
        var keepId = _refCards.ElementAtOrDefault(_refCard)?.DataContext is DiscoverTag kt ? kt.Id : null;
        TvRefCards.Children.Clear(); _refCards.Clear();
        var tags = DiscoverTagCatalog.Suggested.Concat(d.Tags.Where(t => DiscoverTagCatalog.Suggested.All(s => s.Id != t.Id))).ToList();
        for (int i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            // v1.61 one compact line: the mood's own colour (a soft wash on the left and its icon), the name, and a check when selected
            var (hue, glyph) = RefTagLook(tag.Name);
            var face = new Grid { ClipToBounds = true };
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            face.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var wash = new Border { Background = new LinearGradientBrush(Color.FromArgb(0x3D, hue.R, hue.G, hue.B), Color.FromArgb(0x00, hue.R, hue.G, hue.B), 0), IsHitTestVisible = false };
            Grid.SetColumnSpan(wash, 3);
            face.Children.Add(wash);
            var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 24, Width = 30, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(20, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(hue.R, hue.G, hue.B)), Tag = "icon" };
            face.Children.Add(icon);
            var name = new TextBlock { Text = tag.Name, FontSize = 25, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 1) };
            Grid.SetColumn(name, 1);
            face.Children.Add(name);
            var check = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0), Tag = "check", Opacity = 0,
                Child = new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("OnAccentBrush") } };
            check.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            Grid.SetColumn(check, 2);
            face.Children.Add(check);
            var b = new Button { Style = (Style)FindResource("TvRefCard"), Content = face, DataContext = tag };
            b.Click += (_, _) => ToggleRefTag(tag);
            b.GotFocus += (_, _) => { _refCard = _refCards.IndexOf(b); RevealRefCard(b, "focus"); QueueTvHints(); };
            _refCards.Add(b);
            TvRefCards.Children.Add(b);
            UpdateRefCard(b);
        }
        if (keepId is not null) _refCard = Math.Max(0, _refCards.FindIndex(c => c.DataContext is DiscoverTag t && t.Id == keepId));
        SizeRefCards();
    }

    private void UpdateRefCard(Button b)
    {
        if (b.DataContext is not DiscoverTag t || _discover is not { } d || b.Content is not Grid g) return;
        bool on = d.Tags.Any(x => x.Id == t.Id);
        b.Tag = on ? "selected" : null;
        // only colours and opacities change: the card's bounds, the art's framing and the gaps stay exactly as they were
        var name = g.Children.OfType<TextBlock>().First(x => x.Tag is not "icon");
        name.Foreground = (Brush)FindResource(on ? "T_FFF8F1EC" : "T_FFEADFD9"); // v1.61 the fill, edge and check say "selected"; the name stays readable
        foreach (var e in g.Children.OfType<FrameworkElement>()) if (e.Tag is "check" or "selline") e.Opacity = on ? 1 : 0;
        System.Windows.Automation.AutomationProperties.SetName(b, $"Tag {t.Name}{(on ? ", selected" : "")}");
        System.Windows.Automation.AutomationProperties.SetItemStatus(b, on ? "selected" : "");
    }

    /// <summary>v1.38 verification: where the tag cards' last row and the focus ring sit in the scroll viewport (layout px).</summary>
    private void LogRefBounds()
    {
        var sv = TvRefCardsScroll;
        if (_refCards.Count == 0) { Log.Info("Refine bounds: no cards"); return; }
        Rect R(FrameworkElement e) { try { return e.TransformToAncestor(sv).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); } catch (InvalidOperationException) { return Rect.Empty; } }
        var last = R(_refCards[^1]);
        var focused = PadNavigator.FocusOf(this) as FrameworkElement;
        var f = focused is not null && TvRefCards.IsAncestorOf(focused) ? R(focused) : Rect.Empty;
        double ring = 9; // the focus ring's outer edge beyond the card
        Log.Info($"Refine bounds: viewport {sv.ViewportWidth:0}x{sv.ViewportHeight:0}, offset {sv.VerticalOffset:0.#} of {sv.ScrollableHeight:0.#}, extent {sv.ExtentHeight:0.#}; {_refCards.Count} cards; last card bottom {last.Bottom:0.#} (ring {last.Bottom + ring:0.#}) → {(last.Bottom + ring <= sv.ViewportHeight + 0.5 ? "inside" : $"CLIPPED by {last.Bottom + ring - sv.ViewportHeight:0.#}")}; focused {(f.IsEmpty ? "-" : $"{f.Top:0.#}..{f.Bottom:0.#}, ring {f.Top - ring:0.#}..{f.Bottom + ring:0.#}")}");
    }

    /// <summary>
    /// v1.39 the focused tag card and its whole focus ring in view. The last row scrolls the grid to its very end (the strip's
    /// bottom margin holds the ring), so the bottom edges of Nakige / Utsuge never sit under the fixed search row; any other row
    /// gets the least scroll that shows the card from 26 px above to 26 px below (ring 12 px + its glow).
    /// </summary>
    private void RevealRefCard(Button b, string how)
    {
        void Place()
        {
            var sv = TvRefCardsScroll;
            if (!b.IsVisible || sv.ViewportHeight <= 0 || !TvRefCards.IsAncestorOf(b)) return;
            Rect r;
            try { r = b.TransformToAncestor(TvRefCards).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight)); } catch (InvalidOperationException) { return; }
            double top = r.Top + TvRefCards.Margin.Top - 26, bottom = r.Bottom + TvRefCards.Margin.Top + 26;
            bool lastRow = _refCards.Count > 0 && _refCards.All(c => c.TransformToAncestor(TvRefCards).Transform(new Point()).Y <= r.Top + 1);
            double at = sv.VerticalOffset, to = at;
            if (lastRow) to = sv.ScrollableHeight;
            else if (bottom > at + sv.ViewportHeight) to = bottom - sv.ViewportHeight;
            if (top < to) to = Math.Max(0, top);
            if (Math.Abs(to - at) > 0.5) sv.ScrollToVerticalOffset(to);
            if (DebugHooks) Log.Info($"Refine reveal ({how}): card {r.Top:0}–{r.Bottom:0}{(lastRow ? " (last row)" : "")}, offset {at:0.#} → {to:0.#} of {sv.ScrollableHeight:0.#}, viewport {sv.ViewportHeight:0}");
        }
        if (b.IsLoaded && b.ActualHeight > 0) Place();
        Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded); // again once a rebuilt grid has its final layout
    }

    /// <summary>v1.32 one size for every card: four across at Default UI (three at Large), a fixed height; never changed by selection.</summary>
    /// <remarks>v1.39 every card's own right margin (30) and the strip's left margin (22) are counted: before, four columns were
    /// planned but only three fitted, which added a row to scroll past. Height 168 → 160 (two-line names still fit).</remarks>
    private void SizeRefCards()
    {
        // v1.61 denser: one line per card, up to six across (five at a narrower page, four at Large UI); 76 high
        double avail = TvRefCardsScroll.ActualWidth - TvRefCards.Margin.Left - 4;
        int across = avail >= 6 * (250 + 18) ? 6 : avail >= 5 * (240 + 18) ? 5 : 4;
        double w = Math.Max(220, Math.Floor(avail / across) - 18);
        double h = 76;
        h = Math.Round(h); w = Math.Round(w);
        if (_refCards.Count > 0 && Math.Abs(_refCards[0].Height - h) < 1 && Math.Abs(_refCards[0].Width - w) < 1) return;
        foreach (var c in _refCards) { c.Height = h; c.Width = w; }
        Log.Info($"TV Refine: cards sized {w}×{h}");
    }

    /// <summary>v1.61 a modest colour and a simple icon per featured mood (other tags: the neutral tag icon in a soft grey-blue).</summary>
    private static ((byte R, byte G, byte B) Hue, string Glyph) RefTagLook(string name) => name switch
    {
        "Mystery" => ((0x6F, 0xA6, 0xDC), "\uE721"),         // cool blue, magnifier
        "Romance" => ((0xD8, 0x8C, 0xA3), "\uEB51"),         // muted rose, heart
        "Comedy" => ((0xE2, 0xB8, 0x62), "\uE76E"),          // warm amber, smile
        "Drama" => ((0xA9, 0x8F, 0xD8), "\uE708"),           // soft violet, moon
        "Horror" => ((0xB0, 0x48, 0x5C), "\uE7BA"),          // burgundy, warning
        "Slice of Life" => ((0x8E, 0xC4, 0x8A), "\uE706"),   // sage, sun
        "Science Fiction" => ((0x5F, 0xC4, 0xC4), "\uE909"), // teal, globe
        "Fantasy" => ((0xB7, 0x93, 0xE4), "\uE734"),         // lilac, star
        "School" => ((0x86, 0xB6, 0xE6), "\uE7BE"),          // sky, cap
        "Nakige" => ((0x8F, 0xAE, 0xCF), "\uE8BD"),          // blue-grey, message
        "Utsuge" => ((0x8A, 0x92, 0xB0), "\uE7C3"),          // slate, page
        _ => ((0x9A, 0xA8, 0xBE), "\uE8EC"),                 // tag
    };

    /// <summary>v1.32 the card in the row above / below that is nearest horizontally (null: no such row).</summary>
    private int? RefCardInRow(int from, int dir)
    {
        if (from < 0 || from >= _refCards.Count) return null;
        Point P(Button b) { try { return b.TransformToAncestor(TvRefCards).Transform(new Point(b.ActualWidth / 2, b.ActualHeight / 2)); } catch (InvalidOperationException) { return new Point(); } }
        var me = P(_refCards[from]);
        var rows = _refCards.Select((b, i) => (i, p: P(b))).Where(x => dir > 0 ? x.p.Y > me.Y + 10 : x.p.Y < me.Y - 10).ToList();
        if (rows.Count == 0) return null;
        double y = dir > 0 ? rows.Min(x => x.p.Y) : rows.Max(x => x.p.Y);
        return rows.Where(x => Math.Abs(x.p.Y - y) < 10).OrderBy(x => Math.Abs(x.p.X - me.X)).First().i;
    }

    private void FocusRefCard(int i)
    {
        if (_refCards.Count == 0) return;
        _refCard = Math.Clamp(i, 0, _refCards.Count - 1);
        PadNavigator.SetFocus(_refCards[_refCard]);
    }

    private void ToggleRefTag(DiscoverTag t)
    {
        if (_discover is not { } d) return;
        bool had = d.Tags.Any(x => x.Id == t.Id);
        var card = _refCards.FirstOrDefault(c => (c.DataContext as DiscoverTag)?.Id == t.Id);
        string Bounds() { try { var pt = card!.TransformToAncestor(TvRefCardsScroll).Transform(new Point()); return $"{pt.X:0},{pt.Y:0} {card.ActualWidth:0}×{card.ActualHeight:0}"; } catch { return "?"; } }
        string before = card is null ? "" : Bounds();
        if (!d.ToggleTag(t)) { _vm.SetStatus("Up to 5 tags. Remove one first."); Log.Info($"TV Refine: '{t.Name}' not added (5 tags chosen)"); return; }
        Cue(had ? UiCue.Back : UiCue.Confirm, $"tag {(had ? "removed" : "added")}");
        Log.Info($"TV Refine: tag {(had ? "removed" : "added")} '{t.Name}' → {string.Join(", ", d.Tags.Select(x => x.Name))}");
        if (card is not null) Dispatcher.BeginInvoke(() => Log.Info($"TV Refine: card '{t.Name}' bounds {before} → {Bounds()}"), DispatcherPriority.Loaded);
        foreach (var c in _refCards) UpdateRefCard(c);
        if (DiscoverTagCatalog.Suggested.All(s => s.Id != t.Id) && _refCards.All(c => (c.DataContext as DiscoverTag)?.Id != t.Id) != had) BuildRefCards();
        BuildRefMatches();
        UpdateRefSelected();
        QueueTvHints();
    }

    /// <summary>The full catalog: VNDB tag names matching the search box (A on the box opens the on-screen keyboard), and Clear.</summary>
    private void BuildRefMatches()
    {
        if (_discover is not { } d || !TvRefineOpen) return;
        var keep = PadNavigator.FocusOf(this) is FrameworkElement f && TvRefMatches.IsAncestorOf(f) ? TvRefMatches.Children.IndexOf(f) : -1;
        TvRefMatches.Children.Clear();
        UpdateRefTagControls();
        if (TvRefSearch.Text.Trim().Length >= 2)
        {
            foreach (var t in d.TagMatchesFound)
            {
                bool on = d.Tags.Any(x => x.Id == t.Id);
                var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "refmatch", Content = (on ? "✔  " : "+  ") + t.Name, Height = 56, FontSize = 21, Margin = new Thickness(0, 0, 14, 10), DataContext = t };
                System.Windows.Automation.AutomationProperties.SetName(b, $"{(on ? "Remove" : "Add")} tag {t.Name}");
                b.Click += (_, _) => ToggleRefTag(t);
                TvRefMatches.Children.Add(b);
            }
            if (d.TagMatchesFound.Count == 0 && d.TagSearchNote is { } note)
                TvRefMatches.Children.Add(new TextBlock { Text = note, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10), Foreground = (Brush)FindResource("T_FFEADFD9") });
        }
        if (keep >= 0) Dispatcher.BeginInvoke(() =>
        {
            var bs = TvRefMatches.Children.OfType<Button>().ToList();
            if (bs.Count > 0) PadNavigator.SetFocus(bs[Math.Min(keep, bs.Count - 1)]); else PadNavigator.SetFocus(TvRefSearch);
        }, DispatcherPriority.Loaded);
    }

    // ---------- Source and Options: rows ----------

    private void BuildRefRows()
    {
        if (_discover is not { } d) return;
        _refRows = _refSection == 0
            ?
            [
                new SetRow { Key = "mode", Label = "Start from", Kind = SetKind.Choice, Options = () => d.ModeNames, Index = () => d.Mode,
                    Choose = i => d.SetMode(i), Help = () => "" },
                new SetRow { Key = "game", Label = "Starting game", Kind = SetKind.Action, Verb = "Choose game", Visible = () => d.Mode == 0 && d.Games.Count > 0,
                    Value = () => d.GameIndex >= 0 ? d.Games[d.GameIndex].Title : "Choose…", Run = OpenRefGamePicker },
                new SetRow { Key = "favnote", Label = "Favorites", Kind = SetKind.Note, Visible = () => d.Mode == 1,
                    Value = () => d.FavoriteCount == 0 ? "none yet (game menu › Favorite)" : $"{d.FavoriteCount} game{(d.FavoriteCount == 1 ? "" : "s")}" },
            ]
            :
            [
                // v1.31 independent of owned games: saved titles can be left out of the posters and the list (v1.32 first, and beside Find)
                new SetRow { Key = "hidewanted", Label = "Hide titles in Want to read", Kind = SetKind.Toggle, Get = () => d.HideWanted, Set = v => d.HideWanted = v,
                    Help = () => d.HideWanted ? "Saved titles are left out of the suggestions (after Find suggestions)." : "Saved titles can appear among the suggestions, marked Saved." },
                new SetRow { Key = "lang", Label = "Language", Kind = SetKind.Choice, Options = () => d.LanguageNames, Index = () => d.LanguageIndex, Choose = i => d.LanguageIndex = i },
                new SetRow { Key = "length", Label = "Length", Kind = SetKind.Choice, Options = () => d.LengthNames, Index = () => d.LengthIndex, Choose = i => d.LengthIndex = i },
                new SetRow { Key = "owned", Label = "Include games I own", Kind = SetKind.Toggle, Get = () => d.IncludeOwned, Set = v => d.IncludeOwned = v },
                new SetRow { Key = "tagmode", Label = "Tags must match", Kind = SetKind.Choice, Options = () => ["Any chosen tag", "Every chosen tag"],
                    Index = () => d.TagMode == TagMatch.All ? 1 : 0, Choose = i => d.TagMode = i == 1 ? TagMatch.All : TagMatch.Any },
                new SetRow { Key = "reset", Label = "Reset filters", Kind = SetKind.Action, Verb = "Reset",
                    Value = () => "Back to the normal search: no starting game, any language and length, no tags", Run = ResetRefine },
            ];
        TvRefRows.Children.Clear();
        foreach (var r in _refRows) { r.Ui = null; if (r.Visible()) TvRefRows.Children.Add(BuildSetRow(r, onFocus: _ => QueueTvHints())); }
    }

    private void AdjustRefRow(SetRow r, int dir)
    {
        if (_discover is not { } d) return;
        switch (r.Kind)
        {
            case SetKind.Choice:
                int n = r.Options!().Count, i = r.Index!(), to = i;
                do to += dir; while (r.Key == "mode" && to >= 0 && to < n && !d.ModeAvailable(to));
                if (to < 0 || to >= n || to == i) return;
                r.Choose!(to);
                break;
            case SetKind.Toggle: r.Set!(!r.Get!()); break;
            default: return;
        }
        Cue(UiCue.Navigate, $"Refine: {r.Label}");
        Log.Info($"TV Refine: {r.Label} → {(r.Kind == SetKind.Toggle ? (r.Get!() ? "on" : "off") : r.Options!()[r.Index!()])}");
        var key = r.Key;
        BuildRefRows(); // Starting game appears or goes with the mode
        UpdateRefSelected();
        Dispatcher.BeginInvoke(() => { if (_refRows.FirstOrDefault(x => x.Key == key)?.Ui is { } u) PadNavigator.SetFocus(u); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    private void OpenRefGamePicker() => OpenRefGamePicker(fromTags: false);

    /// <summary>The library's games to start from (v1.34 also from the Tags section's "Like …" choice; B goes back where it was opened).</summary>
    private void OpenRefGamePicker(bool fromTags)
    {
        if (_discover is not { } d || d.Games.Count == 0) return;
        var from = fromTags ? new SetRow { Key = "srcgame", Label = "Starting game", Kind = SetKind.Action } : _refRows.First(r => r.Key == "game");
        if (fromTags) { TvRefTagsView.Visibility = Visibility.Collapsed; TvRefRowsScroll.Visibility = Visibility.Visible; }
        TvRefRows.Children.Clear();
        var items = new List<Button>();
        for (int i = 0; i < d.Games.Count; i++)
        {
            int idx = i;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = d.Games[i].Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (i == d.GameIndex)
            {
                var mark = new TextBlock { Text = "✓  Current", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
                mark.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(mark, 1); g.Children.Add(mark);
            }
            var b = new Button { Style = (Style)FindResource("TvSetRow"), Content = g, Tag = "setpick" };
            System.Windows.Automation.AutomationProperties.SetName(b, $"Starting game: {d.Games[i].Title}");
            b.Click += (_, _) => { d.GameIndex = idx; Log.Info($"TV Refine: starting game → {d.Games[idx].Title} ({(d.Pending ? "not applied yet" : "same as applied")})"); CloseRefPicker("chosen"); };
            items.Add(b);
            TvRefRows.Children.Add(b);
        }
        _refPicker = ("Starting game", from, items);
        TvRefTitle.Text = "Which game should they be like?";
        OpenRefPreview(items); // v1.43 the focused title on the right
        Cue(UiCue.Confirm, "Refine game picker");
        Dispatcher.BeginInvoke(() =>
        {
            var cur = items.ElementAtOrDefault(Math.Max(0, d.GameIndex)) ?? items.FirstOrDefault();
            if (cur is not null) { PadNavigator.SetFocus(cur); cur.BringIntoView(); }
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void CloseRefPicker(string why)
    {
        if (_refPicker is not { } p) return;
        _refPicker = null;
        HideRefPreview(); // v1.43
        TvRefTitle.Text = RefTitles[_refSection];
        if (why != "chosen") Cue(UiCue.Back, "Refine picker closed");
        if (p.From.Key == "srcgame")
        {
            // v1.34 back in Tags on the "Like …" choice (chosen: the game is now the start; B: as it was)
            ShowRefSection(1, focus: false);
            Dispatcher.BeginInvoke(() => { FocusRefSource(DiscoverBasis.ModeGame); QueueTvHints(); }, DispatcherPriority.Loaded);
            return;
        }
        BuildRefRows();
        UpdateRefSelected();
        Dispatcher.BeginInvoke(() => { if (_refRows.FirstOrDefault(x => x.Key == p.From.Key)?.Ui is { } u) PadNavigator.SetFocus(u); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    // ---------- Input ----------

    private void HandleTvRefinePad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (cmd is NavCommand.PrevTab or NavCommand.NextTab)
        {
            if (_refPicker is not null) return;
            int to = Math.Clamp(_refSection + (cmd == NavCommand.NextTab ? 1 : -1), 0, 2);
            if (to != _refSection) { ShowRefSection(to, focus: true); Cue(UiCue.Navigate, "Refine section"); Log.Info($"TV Refine: section {RefSectionNames[to]}"); }
            return;
        }
        if (cmd == NavCommand.Menu) { if (_refPicker is null) ApplyTvRefine("X"); return; }
        if (_refPicker is { } pk)
        {
            int at = pk.Items.FindIndex(b => ReferenceEquals(b, f));
            switch (cmd)
            {
                case NavCommand.Back: CloseRefPicker("B"); break;
                case NavCommand.Accept: if (at >= 0) PadNavigator.Activate(pk.Items[at]); break;
                case NavCommand.Up or NavCommand.Down:
                    int to = Math.Clamp((at < 0 ? 0 : at) + (cmd == NavCommand.Down ? 1 : -1), 0, pk.Items.Count - 1);
                    PadNavigator.SetFocus(pk.Items[to]); pk.Items[to].BringIntoView(new Rect(0, -10, pk.Items[to].ActualWidth, pk.Items[to].ActualHeight + 20));
                    break;
            }
            QueueTvHints();
            return;
        }
        if (cmd == NavCommand.Back) { CloseTvRefine("B"); return; }
        if (cmd == NavCommand.Details && _refSection == 1) { ClearRefTags("Y"); return; } // v1.31
        if (f is null || !TvRefinePage.IsAncestorOf(f)) { ShowRefSection(_refSection, focus: true); return; }
        bool onFind = ReferenceEquals(f, TvRefFind);
        if (ReferenceEquals(f, TvRefHideSaved)) // v1.32
        {
            switch (cmd)
            {
                case NavCommand.Right: PadNavigator.SetFocus(TvRefFind); break;
                case NavCommand.Accept: PadNavigator.Activate(f); break;
                case NavCommand.Up when _refSection == 1: PadNavigator.SetFocus(TvRefSearch); break;
                case NavCommand.Up: if (_refRows.Where(r => r.Ui is { IsVisible: true, IsEnabled: true }).LastOrDefault()?.Ui is { } last) PadNavigator.SetFocus(last); break;
            }
            QueueTvHints();
            return;
        }
        if (onFind && cmd == NavCommand.Left) { PadNavigator.SetFocus(TvRefHideSaved); QueueTvHints(); return; } // v1.32
        // Tags section
        if (_refSection == 1)
        {
            int card = _refCards.IndexOf(f as Button);
            bool inSearch = TvRefSearchRow.IsAncestorOf(f);
            if (f.Tag is "refsrc") // v1.34 Start from
            {
                var chips = TvRefSources.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
                int k = chips.IndexOf((Button)f);
                switch (cmd)
                {
                    case NavCommand.Left when k > 0: PadNavigator.SetFocus(chips[k - 1]); break;
                    case NavCommand.Right when k < chips.Count - 1: PadNavigator.SetFocus(chips[k + 1]); break;
                    case NavCommand.Down: FocusRefCard(Math.Min(_refCard, Math.Max(0, RefFirstRowCount() - 1))); break;
                    case NavCommand.Accept: PadNavigator.Activate(f); break;
                }
                QueueTvHints();
                return;
            }
            switch (cmd)
            {
                case NavCommand.Up when card >= 0 && RefCardInRow(card, -1) is null: FocusRefSource(_discover!.Mode); break; // v1.34 the first row: Start from
                case NavCommand.Left or NavCommand.Right when card >= 0: FocusRefCard(card + (cmd == NavCommand.Right ? 1 : -1)); break;
                case NavCommand.Up or NavCommand.Down when card >= 0:
                    // v1.32 rows of cards: Up / Down move between rows; Down from the last row goes to the tag search
                    if (RefCardInRow(card, cmd == NavCommand.Down ? 1 : -1) is int to) FocusRefCard(to);
                    else if (cmd == NavCommand.Down) PadNavigator.SetFocus(TvRefSearch);
                    break;
                case NavCommand.Accept when card >= 0: PadNavigator.Activate(f); break;
                case NavCommand.Left or NavCommand.Right when inSearch: PadNavigator.Move(TvRefSearchRow, cmd, null, (_, _) => { }); break;
                case NavCommand.Up when inSearch: FocusRefCard(_refCard); break;
                case NavCommand.Down when inSearch: PadNavigator.SetFocus(TvRefFind); break;
                case NavCommand.Accept when f is TextBox box: OpenOsk(box, "A on Refine's tag search"); break;
                case NavCommand.Accept when inSearch: PadNavigator.Activate(f); break;
                case NavCommand.Up when onFind: PadNavigator.SetFocus(TvRefSearch); break;
                case NavCommand.Accept when onFind: PadNavigator.Activate(f); break;
            }
            QueueTvHints();
            return;
        }
        // Source and Options
        var rows = _refRows.Where(r => r.Ui is { IsVisible: true, IsEnabled: true }).ToList();
        var row = rows.FirstOrDefault(r => ReferenceEquals(r.Ui, f));
        int i = row is null ? -1 : rows.IndexOf(row);
        switch (cmd)
        {
            case NavCommand.Up when onFind: if (rows.Count > 0) PadNavigator.SetFocus(rows[^1].Ui!); break;
            case NavCommand.Accept when onFind: PadNavigator.Activate(f); break;
            case NavCommand.Up when i > 0: PadNavigator.SetFocus(rows[i - 1].Ui!); break;
            case NavCommand.Down when i >= 0 && i < rows.Count - 1: PadNavigator.SetFocus(rows[i + 1].Ui!); break;
            case NavCommand.Down when i == rows.Count - 1: PadNavigator.SetFocus(TvRefFind); break;
            case NavCommand.Left or NavCommand.Right when row is not null: AdjustRefRow(row, cmd == NavCommand.Right ? 1 : -1); break;
            case NavCommand.Accept when row is not null:
                if (row.Kind == SetKind.Action) row.Run?.Invoke();
                else if (row.Kind == SetKind.Toggle) AdjustRefRow(row, 1);
                else if (row.Kind == SetKind.Choice) { int n = row.Options!().Count; if (row.Index!() >= n - 1) { row.Choose!(0); AdjustRefRow(row, 0); } else AdjustRefRow(row, 1); }
                break;
        }
        QueueTvHints();
    }

    private IEnumerable<(string Pad, string Key, string Text, Action Run)> TvRefineHints()
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (_refPicker is not null)
        {
            yield return ("A", "Enter", "Choose", () => HandleTvRefinePad(NavCommand.Accept));
            yield return ("B", "Esc", "Close list", () => HandleTvRefinePad(NavCommand.Back));
            yield break;
        }
        if (f?.DataContext is DiscoverTag t && _refCards.Contains(f as Button))
        {
            yield return ("A", "Enter", _discover?.Tags.Any(x => x.Id == t.Id) == true ? "Remove tag" : "Add tag", () => HandleTvRefinePad(NavCommand.Accept));
            yield return ("", "←/→", "Browse tags", () => { });
        }
        else if (f is TextBox) yield return ("A", "Enter", "Search all tags", () => HandleTvRefinePad(NavCommand.Accept));
        else if (f?.Tag is "refsrc") yield return ("A", "Enter", System.Windows.Automation.AutomationProperties.GetHelpText(f) is { Length: > 0 } sh ? sh : "Choose", () => HandleTvRefinePad(NavCommand.Accept)); // v1.34
        else if (ReferenceEquals(f, TvRefHideSaved)) yield return ("A", "Enter", System.Windows.Automation.AutomationProperties.GetHelpText(TvRefHideSaved), () => HandleTvRefinePad(NavCommand.Accept)); // v1.32
        else if (f?.Tag is "refmatch" or "refclear" or "refmode") yield return ("A", "Enter", f.Tag switch { "refclear" => "Clear tags", "refmode" => "Change matching", _ => "Add / remove" }, () => HandleTvRefinePad(NavCommand.Accept));
        else if (SetRowKind(f) is SetKind.Choice or SetKind.Toggle) yield return ("", "←/→", "Change", () => { });
        else if (SetRowKind(f) is SetKind.Action) yield return ("A", "Enter", _refRows.First(r => ReferenceEquals(r.Ui, f)).Key == "reset" ? "Reset filters" : "Choose game", () => HandleTvRefinePad(NavCommand.Accept));
        if (_refSection == 1 && _discover?.Tags.Count > 0 && f?.Tag is not "refclear") yield return ("Y", "Del", "Clear tags", () => ClearRefTags("footer")); // v1.31
        if (!ReferenceEquals(f, TvRefFind)) yield return ("X", "", "Find suggestions", () => ApplyTvRefine("footer"));
        else yield return ("A", "Enter", "Find suggestions", () => ApplyTvRefine("footer"));
        yield return ("LB", "", "", () => HandleTvRefinePad(NavCommand.PrevTab));
        yield return ("RB", "", "Sections", () => HandleTvRefinePad(NavCommand.NextTab));
        yield return ("B", "Esc", "Back", () => CloseTvRefine("footer"));
    }

    private SetKind? SetRowKind(FrameworkElement? f) => _refRows.FirstOrDefault(r => ReferenceEquals(r.Ui, f))?.Kind;

    private bool TvRefineKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.FocusedElement is TextBox && key is not (Key.Escape or Key.Up or Key.Down or Key.Enter)) return false; // typing
        NavCommand? c = key switch
        {
            Key.Escape or Key.Back => NavCommand.Back, Key.Up => NavCommand.Up, Key.Down => NavCommand.Down, Key.Left => NavCommand.Left, Key.Right => NavCommand.Right,
            Key.Enter or Key.Space => NavCommand.Accept, Key.PageUp => NavCommand.PrevTab, Key.PageDown => NavCommand.NextTab, Key.F => NavCommand.Menu, Key.Delete => NavCommand.Details, _ => null,
        };
        if (c is null) return false;
        if (Keyboard.FocusedElement is TextBox && c == NavCommand.Back) { PadNavigator.SetFocus(TvRefFind); return true; }
        HandleTvRefinePad(c.Value);
        return true;
    }

    // ---------- The Discover tab: summary and a compact status line ----------

    private void UpdateTvDiscoverStatus()
    {
        if (_discover is not { } d) return;
        // v1.31 the line under the heading names the filters the posters on screen were found with (not Refine's pending edits);
        // the status line says what is happening: searching, no matches, or a failed refresh (the previous posters stay, labelled).
        bool rows = d.CurrentRows.Count > 0;
        TvDiscoverSummary.Text = d.Applied is { } ap ? (rows || ap.Count == 0 ? ap.Summary + SavedShownNote(ap.State.HideWanted) : "") : "";
        TvDiscoverPending.Visibility = d.Applied is not null && d.Pending && !d.Busy && !TvRefineOpen ? Visibility.Visible : Visibility.Collapsed;
        TvDiscoverPending.Text = d.LastError is not null ? "New filters not applied: the search failed" : "Refine has changes not applied yet";
        string? text = d.Busy ? $"Searching VNDB… {(d.Requested is { } rq ? rq.Summary : "")}"
            : d.LastError is { } err ? (rows ? $"Couldn't refresh: {d.LastErrorTitle ?? "VNDB couldn't answer"}. Showing the previous {d.CurrentRows.Count} suggestion{(d.CurrentRows.Count == 1 ? "" : "s")}{(d.Applied is { } a0 ? $" ({a0.Summary})" : "")}." : err)
            : null; // no matches: the empty strip says so (nothing is relaxed)
        TvDiscoverStatusText.Text = text ?? "";
        TvDiscoverRetry.Visibility = !d.Busy && d.LastError is not null ? Visibility.Visible : Visibility.Collapsed;
        TvDiscoverStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (!rows) UpdateDiscoverStart(d); // v1.61 the start panel: one state at a time, buttons never move
        UpdateTvDiscoverCount();
        // A retry that failed leaves focus on Retry; a search that was started from Retry keeps it there until posters arrive.
        if (!TvDiscoverRetry.IsVisible && PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: false } gone && ReferenceEquals(gone, TvDiscoverRetry)) FocusTvDiscoverStrip();
        QueueTvHints();
    }

    /// <summary>v1.32 with Hide titles in Want to read off: how many saved titles the rail shows (so the setting is easy to find).</summary>
    private string SavedShownNote(bool hidden)
    {
        if (hidden) return "";
        var saved = Wishlist.Items().Select(i => i.VnId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = _dPool.Count(r => saved.Contains(r.Result.Vn.Id));
        return n == 0 ? "" : $"  ·  Want to read shown ({n} saved here)";
    }

    /// <summary>v1.31 "30 suggestions", or while a poster has focus its place in the list ("4 / 30"), so a strip that wraps
    /// around to the first poster never looks like more results.</summary>
    private void UpdateTvDiscoverCount()
    {
        int n = _dPool.Count;
        if (n == 0) { TvDiscoverStripCount.Text = _discover?.Applied is { Count: 0 } ? "0 suggestions" : ""; TvDiscoverStripCountPill.Visibility = TvDiscoverStripCount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; return; }
        TvDiscoverStripCountPill.Visibility = Visibility.Visible; // v1.55 the count's own pill
        // v1.34 the rail holds every suggestion once: the selected card's place is always its real position
        int at = Math.Clamp(_dFocus, 0, n - 1) + 1;
        TvDiscoverStripCount.Text = $"{at} / {n}";
        if (V8DiscoverOn) TvDiscoverStripCountPill.Visibility = Visibility.Collapsed; // v1.78 the position is in the page footer
        System.Windows.Automation.AutomationProperties.SetName(TvDiscoverStripCount, $"Suggestion {at} of {n}");
    }
}
