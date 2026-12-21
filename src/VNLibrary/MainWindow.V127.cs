using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.27 TV Mode navigation and presentation:
/// <list type="bullet">
/// <item>Five top-level tabs: Library · My Collections · Continue · Want to read · Discover (LB / RB, Ctrl+Tab). My Collections and
/// Discover are the existing pages, shown as tabs (their state is kept between visits).</item>
/// <item>Discover: a large strip of suggested posters. Shuffle and Next bring a new set in from the right while the previous posters
/// move off to the left; Left / Right at the edges glide one poster. A poster's actions are explicit (Save, Add to Play Next for a
/// game you own, Show in results, Open on VNDB); nothing is queued by itself.</item>
/// <item>Play Next: a numbered poster row in queue order with one action bar for the focused poster (Play, Earlier, Later, Remove);
/// a single queued game is one large poster with the bar beside it.</item>
/// <item>Want to read: the description scrolls on its own; the actions stay pinned and whole (one full-width main action, then two columns).</item>
/// </list>
/// Strips only move on input (never by themselves) and every glide is interruptible: focus moves at once and a new press continues
/// from wherever the posters are. Motion: Full is a slow, visible glide, Subtle a short one, Off jumps (Core <see cref="Motion"/>).
/// </summary>
public partial class MainWindow
{
    // =====================================================================================================================
    // Section 1: tabs
    // =====================================================================================================================

    private enum TvTab { Library, Collections, Continue, Want, Discover }
    private static readonly TvTab[] TvTabOrder = [TvTab.Library, TvTab.Collections, TvTab.Continue, TvTab.Want, TvTab.Discover];

    /// <summary>The Library grid shows something opened from My Collections (a collection or All games): that tab stays lit and B returns to its tile.</summary>
    private bool _tvColSub;
    /// <summary>The My Collections tile focused last (All games = null), so the tab comes back to it.</summary>
    private Guid? _tvColLast;

    private TvTab CurrentTvTab =>
        GsPageShown ? _gsTab!.Value // v1.45 Game Shelf's Want to play / Discover
        : DiscoverOpen ? TvTab.Discover
        : TvCollectionsOpen || (_tvPage == LibraryPage.Library && (_tvColSub || _vm.HasActiveCollection)) ? TvTab.Collections
        : _tvPage switch { LibraryPage.Continue => TvTab.Continue, LibraryPage.WantToRead => TvTab.Want, _ => TvTab.Library };

    private Button TvTabButton(TvTab t) => t switch
    {
        TvTab.Collections => TvTabCollections, TvTab.Continue => TvTabContinue, TvTab.Want => TvTabWishlist, TvTab.Discover => TvTabDiscover, _ => TvTabLibrary,
    };

    private static string TvTabName(TvTab t) => t switch
    {
        TvTab.Collections => "My Collections", TvTab.Continue => "Continue", TvTab.Want => "Want to read", TvTab.Discover => "Discover", _ => "Library",
    };
    private string TvTabTitle(TvTab t) => GamesActive && t == TvTab.Want ? "Want to play" : TvTabName(t); // v1.45

    private static int TvTabIndex(TvTab t) => Array.IndexOf(TvTabOrder, t);

    private bool IsTvTabButton(object? f) => f is Button b && TvTabs.Children.Contains(b);

    /// <summary>LB / RB (Ctrl+Tab): one tab left or right; the ends stay where they are.</summary>
    private void StepTvTab(int dir, string how)
    {
        var cur = CurrentTvTab;
        int at = TvTabIndex(cur), to = Math.Clamp(at + dir, 0, TvTabOrder.Length - 1);
        if (to == at) { Log.Info($"Tabs: {how} on {TvTabName(cur)} (already the {(dir < 0 ? "first" : "last")} tab)"); return; }
        GoTvTab(TvTabOrder[to], how);
    }

    /// <summary>Open a top-level TV page. My Collections and Discover keep their focus, filters and results between visits.</summary>
    private void GoTvTab(TvTab tab, string how)
    {
        var from = CurrentTvTab;
        if (from != tab && _vm.Status.Length > 0) { Log.Info($"Status cleared on the way to {TvTabTitle(tab)}: “{_vm.Status}”"); _vm.SetStatus(""); } // v1.55 a status belongs to the screen that said it
        var swTab = System.Diagnostics.Stopwatch.StartNew(); // v1.30 hitch measurement
        if (from != tab) MarkTvPageCut($"{TvTabTitle(from)} → {TvTabTitle(tab)}"); // v1.74.1 one coherent cut (page layer and scene)
        if (TvDetailsOpen) CloseTvDetails("page changed", refocus: false, animate: false);
        if (GsDetailsOpen) CloseGsDetails("page changed", refocus: false); // v1.45
        if (GamesActive && tab is TvTab.Want or TvTab.Discover) { ShowGsPage(tab, how); WatchTvFrames($"{TvTabName(from)} → {TvTabName(CurrentTvTab)} ({how})", swTab); return; } // v1.45 Game Shelf's own pages
        if (GsPageShown) { HideGsPage(); _tvPage = LibraryPage.Library; }
        switch (tab)
        {
            case TvTab.Collections:
                if (from == TvTab.Collections && !TvCollectionsOpen) { OpenTvCollectionsPage(_vm.ActiveCollectionId, $"tab, {how}"); break; } // in a collection: back to its tile
                OpenTvCollectionsPage(_vm.HasActiveCollection ? _vm.ActiveCollectionId : _tvColLast, $"tab, {how}");
                break;
            case TvTab.Discover:
                OpenDiscover(null, $"tab, {how}");
                break;
            default:
                if (TvCollectionsOpen) CloseTvCollectionsPage(refocus: false);
                if (tab == TvTab.Library) LeaveTvCollection($"Library tab ({how})");
                if (tab == TvTab.Library && from != TvTab.Library) RestoreLibWallSelection(how); // v1.61.3
                TvSwitch(tab switch { TvTab.Continue => LibraryPage.Continue, TvTab.Want => LibraryPage.WantToRead, _ => LibraryPage.Library }, how);
                break;
        }
        var now = CurrentTvTab;
        if (from != now)
        {
            if (tab is TvTab.Collections or TvTab.Discover) Log.Info($"TV Mode: {TvTabName(now)} ({how})");
            // v1.74.1 an immediate switch (the page-layer fade is gone; MarkTvPageCut above)
        }
        UpdateTvTabs();
        // v1.74.1 the scene once more now that the page is built (its strip's selection, its collection tile): the first frame of the new
        // page shows the destination's own picture (in memory) or the theme, never the previous page's selection
        if (from != CurrentTvTab && TvPageCutActive && !GsPageShown) UpdateTvArt();
        if (from != CurrentTvTab) WatchTvFrames($"{TvTabName(from)} → {TvTabName(CurrentTvTab)} ({how})", swTab);
    }

    /// <summary>Back on the My Collections tab: the tile focused last (or the first one).</summary>
    private void FocusTvCollectionTile(Guid? id)
    {
        if (WallPage == "Collections" && FocusWall(OverviewTiles().FirstOrDefault(t => t.Id == id))) return; // v1.56 the Wallpaper view
        var tiles = TvCollectionsGrid.Children.OfType<Button>().ToList();
        if (tiles.Count == 0) return;
        var t = tiles.FirstOrDefault(b => b.DataContext is CollectionTile ct && ct.Id == id) ?? tiles[0];
        PadNavigator.SetFocus(t);
        t.BringIntoView(new Rect(-30, -30, t.ActualWidth + 60, t.ActualHeight + 60));
        QueueTvHints();
    }

    /// <summary>The Library tab shows all games: a collection opened from My Collections belongs to that tab.</summary>
    private void LeaveTvCollection(string why)
    {
        _tvColSub = false;
        if (_vm.HasActiveCollection) ShowCollection(null, why);
    }

    private void UpdateTvTabs()
    {
        var cur = CurrentTvTab;
        foreach (var t in TvTabOrder) TvTabButton(t).Tag = t == cur ? "active" : "";
        if (_tv && !TvWelcomeOpen) RememberTvPage(cur switch { TvTab.Collections => "Collections", TvTab.Discover => "Discover", TvTab.Want when GsPageShown => "WantToRead", _ => _tvPage.ToString() }); // where I left off
        UpdateTvGlyphs();
    }

    /// <summary>The bumper glyph sits on the tab each bumper goes to; tooltips name the keyboard shortcut.</summary>
    private void UpdateTvTabGlyphs()
    {
        var cur = CurrentTvTab;
        int at = TvTabIndex(cur);
        foreach (var t in TvTabOrder)
        {
            int i = TvTabIndex(t);
            var b = TvTabButton(t);
            var lb = (ContentControl)FindName(b.Name + "Lb");
            var rb = (ContentControl)FindName(b.Name + "Rb");
            bool prev = i == at - 1, next = i == at + 1;
            lb.Content = _tvPadPrompts && prev ? PadGlyph("LB") : null;
            lb.Visibility = lb.Content is null ? Visibility.Collapsed : Visibility.Visible;
            rb.Content = _tvPadPrompts && next ? PadGlyph("RB") : null;
            rb.Visibility = rb.Content is null ? Visibility.Collapsed : Visibility.Visible;
            b.ToolTip = TvTabTitle(t) + (prev ? (_tvPadPrompts ? " (LB)" : " (Ctrl+Shift+Tab)") : next ? (_tvPadPrompts ? " (RB)" : " (Ctrl+Tab)") : "");
        }
        FitTvHeader();
    }

    private bool _tvHeaderFitQueued;
    private double _tvHeaderRoom = -1;
    private string _tvHeaderGlyphs = "";
    private string GlyphKey() => $"{CurrentTvTab}|{_tvPadPrompts}|{TvTabWishlistText.Text}|{_mutedSlimApplied}|{_mutedLibApplied}|{TvHeadNew.Visibility}";

    /// <summary>
    /// Five tabs, the clock and three buttons share one header row. When they don't fit (Large TV UI, a long Want to read count),
    /// the least useful text goes first: the app name (the icon stays), then the Settings label, the clock and the Desktop Mode label.
    /// </summary>
    private void FitTvHeader()
    {
        if (!_tv || _tvHeaderFitQueued) return;
        _tvHeaderFitQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _tvHeaderFitQueued = false;
            // The room the window gives the header (logical units), never the header's own width: hiding labels must not
            // change the room, or the fit would go back and forth.
            double scale = TvScale.ScaleX > 0 ? TvScale.ScaleX : 1;
            double room = Math.Floor(TvRoot.ActualWidth / scale - TvHeader.Margin.Left - TvHeader.Margin.Right);
            if (room <= 0) return;
            if (Math.Abs(room - _tvHeaderRoom) < 1 && _tvHeaderGlyphs == GlyphKey()) return; // nothing changed
            _tvHeaderRoom = room; _tvHeaderGlyphs = GlyphKey();
            // v1.61.1 Muted Wallpaper's one-row header: the brand (the shelf switch names it), the clock, the Settings label and the Desktop
            // Mode button (it is in the ≡ Window menu) give way first; then the Search / Filters labels (their icons stay) before anything else
            bool slim = _mutedSlimApplied; // v1.61.2 every page under Muted (1.61.1: Library + Wallpaper)
            UIElement[] gone = slim ? [TvBrandIcon, TvBrandText, TvClock, TvSettingsText, TvDesktopButton, TvPhoneSyncText] : [];
            UIElement[] steps = slim ? [TvHeadNoCustom, TvHeadSearchText, TvHeadFiltersText] /* v1.61.3 the short note goes first */ // the ≡ button stays: it holds Desktop Mode here
                : [TvBrandText, TvSettingsText, TvClock, TvDesktopText, TvPhoneSyncText, TvWindowButton, TvDesktopButton]; // v1.46 then whole buttons with other routes: Window (≡ Menu anywhere), Desktop Mode (B › Exit TV Mode, F11); before, at 1080p Large it was cut off the edge // v1.46 the sync label goes last (its phone icon stays)
            foreach (var s in new UIElement[] { TvBrandIcon, TvBrandText, TvSettingsText, TvClock, TvDesktopText, TvPhoneSyncText, TvWindowButton, TvDesktopButton, TvHeadSearchText, TvHeadFiltersText }) s.Visibility = Visibility.Visible;
            if (TvHeadNoCustom.Tag is "fit") TvHeadNoCustom.Visibility = Visibility.Visible; // v1.61.3 only if the fit hid it (UpdateQuickOpener decides whether it applies)
            foreach (var s in gone) s.Visibility = Visibility.Collapsed;
            if (_v8HeaderApplied) foreach (var s in V8HeaderHidden) s.Visibility = Visibility.Collapsed; // v1.78 in the Menu drawer
            TvBrandRule.Margin = slim ? new Thickness(24, 0, 20, 0) : new Thickness(36, 0, 24, 0);
            TvShelfSwitch.Margin = new Thickness(slim ? 0 : 22, 0, 0, 0);
            int hidden = 0;
            while (Need() > room && hidden < steps.Length)
            {
                if (steps[hidden] is FrameworkElement hf && ReferenceEquals(hf, TvHeadNoCustom)) { if (hf.Visibility == Visibility.Visible) hf.Tag = "fit"; }
                steps[hidden].Visibility = Visibility.Collapsed;
                if (hidden == 0) TvBrandRule.Margin = new Thickness(20, 0, 16, 0);
                hidden++;
            }
            if (hidden > 0) Log.Info($"TV header: {hidden} label(s) hidden to fit the tabs ({room:0} px)");
            Dispatcher.BeginInvoke(() => Verify(hidden), DispatcherPriority.ContextIdle);

            // After layout: the arranged widths are what counts (glyphs, fonts); hide one more label while they still overlap.
            void Verify(int h)
            {
                if (h >= steps.Length) return;
                if (TvHeaderLeft.ActualWidth + TvHeaderRight.ActualWidth + 20 <= room) return;
                if (ReferenceEquals(steps[h], TvHeadNoCustom) && TvHeadNoCustom.Visibility == Visibility.Visible) TvHeadNoCustom.Tag = "fit";
                steps[h].Visibility = Visibility.Collapsed;
                if (h == 0) TvBrandRule.Margin = new Thickness(20, 0, 16, 0);
                Log.Info($"TV header: one more label hidden after layout ({h + 1} in all)");
                Dispatcher.BeginInvoke(() => Verify(h + 1), DispatcherPriority.ContextIdle);
            }
        }, DispatcherPriority.Loaded);

        double Need()
        {
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            TvHeaderLeft.Measure(inf); TvHeaderRight.Measure(inf);
            // Room for both bumper glyphs even on the first and last tab, so the header looks the same on every tab.
            int glyphs = TvTabOrder.Count(t => ((FrameworkElement)FindName(TvTabButton(t).Name + "Lb")).Visibility == Visibility.Visible || ((FrameworkElement)FindName(TvTabButton(t).Name + "Rb")).Visibility == Visibility.Visible);
            return TvHeaderLeft.DesiredSize.Width + TvHeaderRight.DesiredSize.Width + 20 + (_tvPadPrompts ? Math.Max(0, 2 - glyphs) * 58 : 0);
        }
    }

    // =====================================================================================================================
    // Section 2: Discover tab (poster strip + the existing form)
    // =====================================================================================================================

    // v1.35 compact upright posters (2:3, the shelf's shape; v1.34 had 16:9 screenshots), sized for the room the TV UI size leaves
    private const double DGap = 16;
    private double _railH = 198;
    private double DItemH => _railH;
    private double DItemW => Math.Round(_railH * 2 / 3);
    private double DPitch => DItemW + DGap;
    private List<Views.DiscoverRow> _dPool = new();
    /// <summary>Pool indexes in strip order (Next and Right at the end append; Shuffle appends a new order).</summary>
    private readonly List<int> _dSeq = new();
    /// <summary>The order the pool repeats in (after Shuffle, the shuffled order).</summary>
    private List<int> _dOrder = new();
    private int _dStart, _dFocus, _dGlide;

    /// <summary>v1.28 the strip's position (Canvas.Left, including a running glide).</summary>
    private double DiscoverX { get { double v = Canvas.GetLeft(TvDiscoverStrip); return double.IsNaN(v) ? 0 : v; } }

    /// <summary>v1.28 place the strip at once (stops a running glide).</summary>
    private void SetDiscoverX(double x) { TvDiscoverStrip.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(TvDiscoverStrip, x); }
    private object? _dSource;

    private bool TvDiscoverInStrip(DependencyObject? d) => d is Visual v && (TvDiscoverStrip.IsAncestorOf(v) || TvDiscoverStripHead.IsAncestorOf(v) || TvDiscoverStripEmpty.IsAncestorOf(v) || TvDiscoverStatus.IsAncestorOf(v)
        || TvDiscoverInfo.IsAncestorOf(v) || TvDiscoverPager.IsAncestorOf(v)); // v1.34 the preview's actions and screenshot selector

    private int TvDiscoverVisible => PosterStrip.Visible(Math.Max(DItemW, TvDiscoverStripClip.ActualWidth - 28), DPitch, DItemW); // v1.34 14 px for the ring on each side

    /// <summary>The form's results changed (a search finished, failed or was cleared): a new set of posters arrives from the right.</summary>
    private void OnDiscoverResultsChanged()
    {
        SaveDiscoverSource(); // v1.34 a search succeeded: its "Start from" is the saved choice
        if (!_tv) { _dSource = null; return; }
        Dispatcher.BeginInvoke(() => SyncTvDiscoverStrip(arrive: true), DispatcherPriority.Loaded);
    }

    private void SyncTvDiscoverStrip(bool arrive)
    {
        var rows = _discover?.CurrentRows ?? [];
        if (ReferenceEquals(rows, _dSource) && TvDiscoverStrip.Children.Count == _dSeq.Count) { RefreshTvDiscoverBadges(); return; }
        // A poster, the empty strip's button or nothing had focus: the strip keeps it (on the first poster when a new set arrives).
        var had = PadNavigator.FocusOf(this) as FrameworkElement;
        bool hadPosterFocus = TvDiscoverPage.IsVisible && (had is null or Window || had is { Tag: "dposter" } || ReferenceEquals(had, TvDiscoverFind) || !had.IsVisible
            || (_dStripFallback && ReferenceEquals(had, _discover?.FindButton)) // v1.29: the empty strip had sent focus to Find; the first set takes it back
            || (arrive && (ReferenceEquals(had, _discover?.FindButton) || ReferenceEquals(had, _discover?.CancelSearchButton) || ReferenceEquals(had, TvDiscoverRefine) || ReferenceEquals(had, TvDiscoverRetry)))); // a search just finished: its posters
        _dStripFallback = false;
        _dSource = rows;
        _dPool = VisibleDiscoverRows(rows); // v1.32 Hide titles in Want to read also covers titles saved after the search
        _dOrder = Enumerable.Range(0, _dPool.Count).ToList();
        _dSeq.Clear(); _dSeq.AddRange(_dOrder);
        _dStart = 0; _dFocus = 0;
        RebuildTvDiscoverStrip();
        SetDiscoverX(0);
        if (arrive && _dPool.Count > 0 && TvDiscoverPage.IsVisible && !TvSheetOpen) ArriveFromRight(TvDiscoverStrip, DPitch);
        if (hadPosterFocus) { if (_dSeq.Count > 0) FocusTvDiscoverPoster(_dFocus); else FocusTvDiscoverStrip(); }
        NoteTvDiscoverArt(); // v1.33 a new set: its selected title's backdrop
        PrefetchDiscoverMedia(_dPool); // v1.34 one request: every suggestion's synopsis and screenshots
        Log.Info($"TV Discover strip: {_dPool.Count} suggestion(s){(arrive ? " arrived" : "")}; focus was {(had is null ? "none" : System.Windows.Automation.AutomationProperties.GetName(had))}{(hadPosterFocus ? " → first poster" : "")}; now {PadNavigator.DescribeFocus(this)}");
    }

    private void RebuildTvDiscoverStrip()
    {
        TvDiscoverStrip.Children.Clear();
        foreach (var i in _dSeq) TvDiscoverStrip.Children.Add(BuildTvDiscoverPoster(_dPool[i]));
        bool any = _dPool.Count > 0;
        TvDiscoverStrip.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        TvDiscoverStripEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        TvDiscoverRailHeading.Visibility = any ? Visibility.Visible : Visibility.Collapsed; // v1.61 the start panel has its own heading
        TvDiscoverShuffle.Visibility = _dPool.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        TvDiscoverNext.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        UpdateTvDiscoverCount();
        UpdateTvDiscoverFocusable();
        RefreshTvDiscoverBadges();
        MtSyncDiscover(); // v1.69
    }

    /// <summary>v1.34 a compact rail card (see <see cref="BuildRailCard"/>); a click selects it, a click on the selected one opens its actions.</summary>
    private FrameworkElement BuildTvDiscoverPoster(Views.DiscoverRow r)
    {
        var item = BuildRailCard(r, "dposter", DItemW, DItemH, DGap);
        var b = (Button)((Panel)item).Children[0];
        b.Click += (_, _) =>
        {
            int seq = TvDiscoverStrip.Children.IndexOf(item);
            if (seq >= 0 && seq != _dFocus) { FocusTvDiscoverPoster(seq); Cue(UiCue.Navigate, "suggestion"); return; }
            OpenTvDiscoverSheet(r, b);
        };
        return item;
    }

    /// <summary>The suggestion's cover when it has loaded (v1.31: one shared, cached download per title; see RemoteImages).</summary>
    private static ImageSource? TvDiscoverCover(Views.DiscoverRow r) => r.Cover;

    private void RefreshTvDiscoverBadges()
    {
        SetRailBadges(TvDiscoverStrip);
        if (TvDdOpen && !_ddWant) SetRailBadges(TvDdRail); // v1.35 the Details rail shows Saved too
        if (_discover?.Applied is { } ap && _dPool.Count > 0) TvDiscoverSummary.Text = ap.Summary + SavedShownNote(ap.State.HideWanted); // v1.32
        UpdateTvDiscoverSave(); // v1.34 the preview's Save / Saved follows
    }

    /// <summary>Each card's badge: Play Next #n, Saved, or In your library.</summary>
    private void SetRailBadges(Panel rail)
    {
        var saved = Wishlist.Items().Select(i => i.VnId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in rail.Children.OfType<Panel>())
        {
            if (item.Children[0] is not Button { DataContext: Views.DiscoverRow r, Content: Grid face } || face.Children.OfType<Border>().FirstOrDefault(x => x.Tag is "badge") is not Border badge) continue;
            var mine = LibraryEditionsOf(r.Result.Vn.Id);
            int q = mine.Select(m => _queue.IndexOf(m.Id)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            bool full = mine.Any(m => !m.Model.IsDemo); // v1.39 a demo isn't the work
            string? text = q >= 0 ? $"Play Next #{q + 1}" : saved.Contains(r.Result.Vn.Id) ? "Saved" : full || (r.Owned && mine.Count == 0) ? "In your library" : mine.Count > 0 ? "Demo in library" : null;
            ((TextBlock)badge.Child).Text = text ?? "";
            badge.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
        V8RailBadges(rail); // v1.78 Saved as a check mark
    }

    private List<EntryViewModel> LibraryEditionsOf(string vnId) =>
        _vm.Entries.Where(e => string.Equals(e.Model.VndbId, vnId, StringComparison.OrdinalIgnoreCase)).ToList();

    private FrameworkElement? TvDiscoverPoster(int seqIndex) =>
        seqIndex >= 0 && seqIndex < TvDiscoverStrip.Children.Count && TvDiscoverStrip.Children[seqIndex] is Panel p ? p.Children[0] as FrameworkElement : null;

    /// <summary>Only posters in view take focus (the clipped ones beside them are never landed on by spatial moves).</summary>
    private void UpdateTvDiscoverFocusable()
    {
        int v = TvDiscoverVisible;
        for (int i = 0; i < TvDiscoverStrip.Children.Count; i++)
            if (TvDiscoverPoster(i) is { } b) b.Focusable = i >= _dStart && i < _dStart + v;
        EmphasizeTvDiscover(); // v1.31 the carousel's selected-cover emphasis
    }

    private bool FocusTvDiscoverPoster(int seqIndex)
    {
        if (_dSeq.Count == 0) return false;
        seqIndex = Math.Clamp(seqIndex, 0, _dSeq.Count - 1);
        _dFocus = seqIndex;
        int start = PosterStrip.Follow(_dStart, seqIndex, TvDiscoverVisible, _dSeq.Count);
        if (start != _dStart) { _dStart = start; GlideTvDiscover(); }
        UpdateTvDiscoverFocusable();
        if (TvDiscoverPoster(seqIndex) is not { } b) return false;
        PadNavigator.SetFocus(b);
        RevealInTvDiscover(b, top: true);
        UpdateTvDiscoverCount();
        NoteTvDiscoverArt(); // v1.33
        QueueTvHints();
        return true;
    }

    /// <summary>The strip (the remembered poster), or its first button when there are no suggestions yet.</summary>
    private bool _dStripFallback;
    private void FocusTvDiscoverStrip()
    {
        if (_dSeq.Count > 0) { FocusTvDiscoverPoster(_dFocus); return; }
        // v1.29: no suggestions yet: the one Find suggestions, in the filters (the page shows from its top when it fits)
        // v1.30: no suggestions yet: the empty strip's Refine and find (the form is gone from TV)
        TvDiscoverScroll.ScrollToVerticalOffset(0);
        PadNavigator.SetFocus(TvDiscoverFind.IsVisible ? (_dStartFocus is { IsVisible: true } sf ? sf : TvDiscoverFind) : TvDiscoverRefine); // v1.61 the start button used last
        QueueTvHints();
    }

    /// <summary>v1.34 Left / Right in the rail: the neighbouring suggestion; the rail ends at its first and last card (no wraparound,
    /// so the position "12 / 30" is always the real one).</summary>
    private void TvDiscoverStep(int dir)
    {
        int to = _dFocus + dir;
        if (to < 0 || to >= _dSeq.Count) { NudgeTvDiscover(); return; }
        FocusTvDiscoverPoster(to);
        Cue(UiCue.Navigate, "suggestion");
    }

    private int NextPoolIndex(int poolIndex)
    {
        int at = _dOrder.IndexOf(poolIndex);
        return _dOrder[(at + 1) % _dOrder.Count];
    }

    private void AppendTvDiscover(int n)
    {
        for (int k = 0; k < n; k++)
        {
            int next = _dSeq.Count == 0 ? _dOrder[0] : NextPoolIndex(_dSeq[^1]);
            _dSeq.Add(next);
            TvDiscoverStrip.Children.Add(BuildTvDiscoverPoster(_dPool[next]));
        }
        RefreshTvDiscoverBadges();
    }

    /// <summary>Left at the first poster of an endless strip: the previous one is put in front without a visible jump.</summary>
    private void PrependTvDiscover()
    {
        int at = _dOrder.IndexOf(_dSeq[0]);
        int prev = _dOrder[(at - 1 + _dOrder.Count) % _dOrder.Count];
        _dSeq.Insert(0, prev);
        TvDiscoverStrip.Children.Insert(0, BuildTvDiscoverPoster(_dPool[prev]));
        double x = DiscoverX; // the current (possibly animated) position
        SetDiscoverX(x - DPitch);
        _dStart++; _dFocus++;
        RefreshTvDiscoverBadges();
    }

    /// <summary>Next: the following set glides in from the right, the current one leaves to the left.</summary>
    private void TvDiscoverNext_Click(object sender, RoutedEventArgs e) => TvDiscoverPage_Next("Next");

    private void TvDiscoverPage_Next(string how)
    {
        int v = TvDiscoverVisible, n = _dSeq.Count;
        if (_dPool.Count == 0) return;
        int last = Math.Max(0, n - v);
        if (_dStart >= last && _dFocus >= n - 1) { NudgeTvDiscover(); Log.Info($"TV Discover: {how} — at the end of the {n} suggestion(s)"); _vm.SetStatus("That's the last suggestion. Shuffle or Refine for others."); return; }
        // v1.34 the next set of cards (the last set stops at the end); the selection moves with it
        int offset = Math.Clamp(_dFocus - _dStart, 0, v - 1);
        int newStart = Math.Min(_dStart + v, last);
        int focus = newStart == _dStart ? n - 1 : Math.Min(n - 1, newStart + offset);
        _dStart = newStart;
        bool onPoster = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "dposter" };
        GlideTvDiscover();
        _dFocus = focus;
        UpdateTvDiscoverFocusable();
        if (onPoster) FocusTvDiscoverPoster(_dFocus); else { UpdateTvDiscoverCount(); NoteTvDiscoverArt(); }
        Log.Info($"TV Discover: {how} → cards {_dStart + 1}–{Math.Min(n, _dStart + v)} of {n}, selected {_dFocus + 1} ({TvMotion})");
    }

    /// <summary>Shuffle: a new order; its first set arrives from the right (the shown posters go last in the new order).</summary>
    private void TvDiscoverShuffle_Click(object sender, RoutedEventArgs e)
    {
        int n = _dPool.Count;
        if (n < 2) return;
        // v1.34 a new order of the same suggestions (the shown ones go last); the rail starts again at its first card
        int v = TvDiscoverVisible;
        var shown = _dSeq.Skip(_dStart).Take(v).ToHashSet();
        var rest = Enumerable.Range(0, n).Where(i => !shown.Contains(i)).OrderBy(_ => _shuffleRandom.Next()).ToList();
        var again = shown.OrderBy(_ => _shuffleRandom.Next()).ToList();
        _dOrder = rest.Concat(again).ToList();
        bool onPoster = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "dposter" };
        _dSeq.Clear(); _dSeq.AddRange(_dOrder);
        _dStart = 0; _dFocus = 0;
        RebuildTvDiscoverStrip();
        SetDiscoverX(0);
        ArriveFromRight(TvDiscoverStrip, DPitch);
        if (onPoster) FocusTvDiscoverPoster(0); else { UpdateTvDiscoverFocusable(); UpdateTvDiscoverCount(); NoteTvDiscoverArt(); }
        Log.Info($"TV Discover: shuffled {n} suggestion(s); first now '{_dPool[_dSeq[0]].Title}' ({TvMotion})");
    }

    private void TvDiscoverFind_Click(object sender, RoutedEventArgs e) { if (MtLay) MtForYou("start card"); else DiscoverStartFind("start panel"); } // v1.69 muted TEST: For you // v1.61 searches (v1.30: opened Refine)

    /// <summary>Posters glide to the window (from wherever they are now, so rapid presses never wait or jump).</summary>
    private void GlideTvDiscover()
    {
        double to = -_dStart * DPitch;
        int ms = Motion.StripGlide(TvMotion);
        int version = ++_dGlide;
        if (ms == 0) { SetDiscoverX(to); TrimTvDiscover(); return; }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase };
        a.Completed += (_, _) => { if (version == _dGlide) { SetDiscoverX(to); TrimTvDiscover(); } };
        TvDiscoverStrip.BeginAnimation(Canvas.LeftProperty, a);
    }

    /// <summary>After a glide: posters far behind are dropped (no visible change), so an endless strip stays small.</summary>
    private void TrimTvDiscover()
    {
        if (_dSeq.Count == _dOrder.Count) return; // v1.34 the rail holds every suggestion once (nothing to drop)
        int v = TvDiscoverVisible, drop = _dStart - v; // keep one set behind for Left
        if (drop <= 0) return;
        for (int k = 0; k < drop; k++) { _dSeq.RemoveAt(0); TvDiscoverStrip.Children.RemoveAt(0); }
        _dStart -= drop; _dFocus = Math.Max(0, _dFocus - drop);
        SetDiscoverX(-_dStart * DPitch);
        UpdateTvDiscoverFocusable();
    }

    /// <summary>A short push when nothing more can come in (all suggestions are already in view). Off: nothing.</summary>
    private void NudgeTvDiscover()
    {
        int ms = Motion.StripGlide(TvMotion);
        if (ms == 0) return;
        double x = -_dStart * DPitch;
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(ms + 60) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(x - Motion.Offset(TvMotion, 14), KeyTime.FromPercent(0.35), MotionEase));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromPercent(1), MotionEase));
        TvDiscoverStrip.BeginAnimation(Canvas.LeftProperty, a);
    }

    /// <summary>A whole set arrives from the right edge (Full: from a full poster away, fading in; Subtle: a short slide; Off: at once).</summary>
    private void ArriveFromRight(FrameworkElement panel, double pitch)
    {
        var level = TvMotion;
        int ms = Motion.StripGlide(level);
        if (ms == 0) return;
        double x = Canvas.GetLeft(panel); if (double.IsNaN(x)) x = 0;
        double from = x + pitch * Motion.StripArrival(level) * 2;
        var slide = new DoubleAnimation(from, x, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase };
        slide.Completed += (_, _) => { if (Math.Abs(Canvas.GetLeft(panel) - x) < 0.5) { panel.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(panel, x); } };
        panel.BeginAnimation(Canvas.LeftProperty, slide);
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(level == MotionLevel.Full ? 0 : 0.4, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
    }

    /// <summary>The page scrolls so the control is whole with room for its ring (posters: the strip from the top of the page).</summary>
    private void RevealInTvDiscover(FrameworkElement el, bool top)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!el.IsVisible || !TvDiscoverScroll.IsAncestorOf(el)) return;
            if (top) { TvDiscoverScroll.ScrollToVerticalOffset(0); return; }
            double y, section;
            try { y = el.TransformToAncestor(TvDiscoverStack).Transform(new Point()).Y; section = TvDiscoverRefineHead.TransformToAncestor(TvDiscoverStack).Transform(new Point()).Y - 6; }
            catch (InvalidOperationException) { return; }
            double h = el.ActualHeight, off = TvDiscoverScroll.VerticalOffset, view = TvDiscoverScroll.ViewportHeight;
            double target = ScrollLogic.RevealOffset(off, view, TvDiscoverScroll.ScrollableHeight, y, y + h, TvRevealPad + 10, preferTop: false);
            // v1.29: in the filters / results, the page never rests with the strip half scrolled away: at most the strip is shown
            // whole (offset 0, when the control fits that way) or the Refine section starts right under the fixed heading.
            if (target < section) target = y + h + TvRevealPad + 10 <= view ? 0 : section;
            // A filter control (not a result row) shows the whole Refine section from its start whenever it fits that way.
            else if (DiscoverRowOf(el) is null && y + h + TvRevealPad + 10 - section <= view) target = section;
            target = Math.Clamp(target, 0, TvDiscoverScroll.ScrollableHeight);
            if (Math.Abs(target - off) > 0.5) TvDiscoverScroll.ScrollToVerticalOffset(target);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>A or X on a suggested poster: what can be done with it. Adding to Play Next is offered only for a game you own.</summary>
    private void OpenTvDiscoverSheet(Views.DiscoverRow r, FrameworkElement anchor, string? focusKey = null)
    {
        if (_discover is not { } d) return;
        int seq = _dFocus;
        void Back() => Dispatcher.BeginInvoke(() => { if (!ApplyDiscoverHidden(r, "actions closed")) FocusTvDiscoverPoster(seq); }, DispatcherPriority.Loaded); // v1.32
        void Again(string key) => Dispatcher.BeginInvoke(() => OpenTvDiscoverSheet(r, anchor, key), DispatcherPriority.Loaded);
        bool saved = Wishlist.Contains(r.Result.Vn.Id);
        var rows = new List<SheetRow>
        {
            new(null, false, saved ? "Remove from Want to read" : "Save to Want to read", false, saved ? "Remove from Want to read" : "Save to Want to read",
                () => { d.ToggleSave(r); RefreshTvDiscoverBadges(); UpdateWishlistCount(); Again("save"); }) { Glyph = saved ? "" : "", Primary = !saved, Key = "save" },
        };
        var mine = LibraryEditionsOf(r.Result.Vn.Id);
        if (mine.Count > 0)
        {
            var e = mine.FirstOrDefault(x => _queue.Contains(x.Id)) ?? mine[0];
            int at = _queue.IndexOf(e.Id);
            rows.Add(at >= 0
                ? new SheetRow(null, false, $"In Play Next (#{at + 1})", true, "Already in Play Next", () => { }) { Glyph = "", Enabled = false, SavedText = "Queued", Key = "queue" }
                : new SheetRow(null, false, mine.Count > 1 ? $"Add to Play Next ({e.EditionSourceText})" : "Add to Play Next", false, "Add to Play Next",
                    () => { AddToPlayNext(e, "Discover suggestion (TV)"); RefreshTvDiscoverBadges(); Again("queue"); }) { Glyph = "", Key = "queue" });
        }
        rows.Add(new(null, false, "Details", false, "Details: synopsis, screenshots and actions", () => Dispatcher.BeginInvoke(() => OpenTvDiscoverDetails(r, "actions menu"), DispatcherPriority.Loaded)) { Glyph = "\uE946", Key = "details" }); // v1.30
        rows.Add(new(null, false, "Open on VNDB", false, "Open on VNDB in the browser", () => { d.OpenOnVndb(r); Back(); }) { Glyph = "", Key = "vndb" });
        string sub = r.Reason + (mine.Any(m => !m.Model.IsDemo) ? " · In your library" : mine.Count > 0 ? " · Demo in library" : "");
        Log.Info($"TV Discover: actions for {r.Result.Vn.Id} '{r.Title}' ({(saved ? "saved" : "not saved")}, {mine.Count} edition(s) owned)");
        OpenTvSheet(r.Title, sub, rows, anchor, "discover suggestion", focusKey: focusKey, onCancel: Back, width: TvMenuWidth);
    }

    private void UpdateWishlistCount() => UpdateWishlistButtons();

    private static FrameworkElement? FindTagged(DependencyObject root, string tag) => PadNavigator.Collect(root, null).FirstOrDefault(b => b.Tag as string == tag);

    /// <summary>Controller on the Discover tab (the header is handled like on every page).</summary>
    private void HandleTvDiscoverPad(NavCommand cmd)
    {
        if (_discover is not { } d) return;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inForm = f is not null && _discoverRoot?.IsAncestorOf(f) == true;
        bool inStrip = f is not null && TvDiscoverInStrip(f);
        if (cmd is NavCommand.PrevTab or NavCommand.NextTab) { StepTvTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); return; }
        if (!inForm && V8DiscoverPad(f, cmd)) return; // v1.78 A Details, X Want to read, Y Refine, LT / RT modes, the preview's arrows
        if (!inForm && !inStrip) { FocusTvDiscover(); return; }
        if (inForm)
        {
            if (cmd == NavCommand.Accept && f is TextBox box) { OpenOsk(box, "A on Discover's tag search"); return; }
            if (cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right)
            {
                var moved = PadNavigator.Move(_discoverRoot!, cmd, null, (_, _) => { }, rowFirst: true);
                if (moved is null)
                {
                    if (cmd == NavCommand.Up && _dSeq.Count == 0) { TvDiscoverScroll.ScrollToVerticalOffset(0); PadNavigator.SetFocus(TvTabDiscover); QueueTvHints(); } // v1.29 nothing above but the tabs
                    else if (cmd == NavCommand.Up) FocusTvDiscoverStrip();
                    else if (cmd == NavCommand.Down) TvDiscoverScroll.ScrollToVerticalOffset(TvDiscoverScroll.VerticalOffset + 160);
                    return;
                }
                RevealInTvDiscover(DiscoverRowOf(moved) ?? moved, top: false);
                QueueTvHints();
                return;
            }
            if (d.HandlePad(cmd)) { if (PadNavigator.FocusOf(this) is FrameworkElement now && _discoverRoot!.IsAncestorOf(now)) RevealInTvDiscover(now, top: false); QueueTvHints(); return; }
            switch (cmd)
            {
                case NavCommand.Back: Log.Info("TV Discover: B → suggestions"); FocusTvDiscoverStrip(); break; // the top of the page, then the tabs
                case NavCommand.Accept: PadNavigator.Activate(f!); break;
            }
            return;
        }
        // The strip and its buttons
        if (HandleTvDiscoverBrowse(f!, cmd)) return; // v1.34 the preview's actions and screenshot selector, Up from the rail
        if (f!.Tag is "dposter")
        {
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right: TvDiscoverStep(cmd == NavCommand.Right ? 1 : -1); return;
                case NavCommand.Down: return; // v1.34 the rail is the bottom of the page
                case NavCommand.Accept or NavCommand.Menu: if (f.DataContext is Views.DiscoverRow r) OpenTvDiscoverSheet(r, f); return;
                case NavCommand.Details: if (f.DataContext is Views.DiscoverRow dr) OpenTvDiscoverDetails(dr, "Y"); return; // v1.30
                case NavCommand.Back: PadNavigator.SetFocus(TvTabDiscover); QueueTvHints(); return;
            }
            return;
        }
        if (MtStartPad(f, cmd)) return; // v1.69 muted TEST: the 2×2 cards and the mood chips
        if (V80DiscoverToolbarPad(f, cmd)) return; // v1.80 Left / Right in reading order, Down to the selected suggestion
        switch (cmd)
        {
            case NavCommand.Left or NavCommand.Right:
                var side = PadNavigator.Move(TvDiscoverStatus.IsAncestorOf(f) ? TvDiscoverStatus : TvDiscoverStartRow.IsAncestorOf(f) ? TvDiscoverStartRow : TvDiscoverStripHead, cmd, null, (_, _) => { }); // v1.61 the start panel's row
                if (side is not null) QueueTvHints();
                return;
            case NavCommand.Up:
                // v1.34 Retry (under the heading) and the empty rail's Find go up to Refine; the heading goes up to the tabs
                if (ReferenceEquals(f, TvDiscoverRetry) || TvDiscoverStartRow.IsAncestorOf(f)) { PadNavigator.SetFocus(TvDiscoverRefine); QueueTvHints(); return; }
                PadNavigator.SetFocus(TvTabDiscover); QueueTvHints(); return;
            case NavCommand.Down:
                if (TvDiscoverStartRow.IsAncestorOf(f)) return;
                if (TvDiscoverRetry.IsVisible && !ReferenceEquals(f, TvDiscoverRetry)) PadNavigator.SetFocus(TvDiscoverRetry);
                else if (_dSeq.Count > 0) { if (TvDiscoverSave.IsVisible) PadNavigator.SetFocus(TvDiscoverSave); else FocusTvDiscoverPoster(_dFocus); }
                else if (TvDiscoverFind.IsVisible) PadNavigator.SetFocus(TvDiscoverFind);
                QueueTvHints();
                return;
            case NavCommand.Accept: PadNavigator.Activate(f); QueueTvHints(); return;
            case NavCommand.Back: PadNavigator.SetFocus(TvTabDiscover); QueueTvHints(); return;
        }
    }

    private void FocusDiscoverForm()
    {
        var target = (_discoverFocus is { IsVisible: true } k && _discoverRoot?.IsAncestorOf(k) == true ? k : null)
            ?? _discover?.FindButton;
        if (target is null) return;
        PadNavigator.SetFocus(target);
        RevealInTvDiscover(DiscoverRowOf(target) ?? target, top: false);
        QueueTvHints();
    }

    private static FrameworkElement? DiscoverRowOf(DependencyObject? d)
    {
        while (d is not null and not ContentPresenter) { if (d is Border { Name: "Row" } b) return b; d = VisualTreeHelper.GetParent(d); }
        return null;
    }

    /// <summary>Back on the Discover tab: where it was left (a poster, a button or a field), else the strip.</summary>
    private void FocusTvDiscover()
    {
        if (ApplyDiscoverHidden(_dSeq.Count > 0 && _dFocus < _dSeq.Count && _dSeq[_dFocus] < _dPool.Count ? _dPool[_dSeq[_dFocus]] : null, "back on Discover")) return; // v1.32 saved elsewhere meanwhile
        if (_discoverFocus is { IsVisible: true } f && (_discoverRoot?.IsAncestorOf(f) == true || TvDiscoverInStrip(f)))
        {
            if (f.Tag is "dposter") { FocusTvDiscoverPoster(_dFocus); return; }
            PadNavigator.SetFocus(f);
            RevealInTvDiscover(DiscoverRowOf(f) ?? f, top: TvDiscoverInStrip(f));
            QueueTvHints();
            return;
        }
        FocusTvDiscoverStrip();
    }

    private void HideTvDiscoverTab()
    {
        if (!DiscoverOpen) return;
        HideDiscoverPage();
        UpdateTvEmptyStates();
    }

    // =====================================================================================================================
    // Section 3: Play Next as a poster row
    // =====================================================================================================================

    private const double QItemW = 196, QGap = 28, QPitch = QItemW + QGap;
    private int _qStart, _qGlide;

    /// <summary>A control of the TV queue (a poster or the action bar) or of the Desktop queue list.</summary>
    private bool IsQueueControl(DependencyObject? d) => d is Visual v && (QueueList.IsAncestorOf(v) || (_tv && TvQueueBar.IsAncestorOf(v)));

    private int TvQueueVisible => _vm.PlayNext.Count <= 1 ? 1 : PosterStrip.Visible(Math.Max(QItemW, TvQueueClip.ActualWidth - 32 - 30), QPitch, QItemW);

    /// <summary>One poster: large, with the bar beside it. More: a clipped row (the next poster peeks in) with the bar below.</summary>
    private void LayoutTvQueue()
    {
        int n = _vm.PlayNext.Count;
        UpdateTvQueueEntry(); // v1.29 the compact entry
        TvQueueArea.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvQueueBar.Visibility = Visibility.Collapsed; // v1.29: a poster's actions are in its X menu
        if (n == 0) { TvQueueBar.DataContext = null; return; }
        if (n == 1) TvQueueClip.Width = 32 + 262 + 30; // the large poster and room for its ring
        else
        {
            double room = TvContinueScroll.ActualWidth > 0 ? TvContinueScroll.ActualWidth - 8 : 1100;
            TvQueueClip.Width = Math.Max(QPitch * 2 + 62, Math.Min(1700, room));
        }
        if (TvQueueBar.DataContext is not PlayNextRowViewModel shown || !_vm.PlayNext.Contains(shown)) TvQueueBar.DataContext = _vm.PlayNext[0];
        _qStart = PosterStrip.Clamp(_qStart, TvQueueVisible, n);
        if (TvQueueBar.DataContext is PlayNextRowViewModel row) FollowTvQueue(_vm.PlayNext.IndexOf(row), animate: false);
    }

    /// <summary>Keep poster <paramref name="index"/> in view: the row glides one poster at a time at the edges.</summary>
    private void FollowTvQueue(int index, bool animate = true)
    {
        int n = _vm.PlayNext.Count;
        if (n == 0) return;
        int v = TvQueueVisible;
        int start = PosterStrip.Follow(_qStart, index, v, n);
        double to = -start * QPitch;
        // The row moves by Canvas.Left (a layout position), so it is always drawn where focus logic thinks it is.
        double now = Canvas.GetLeft(TvPlayNextList); if (double.IsNaN(now)) now = 0;
        bool moved = start != _qStart || (Math.Abs(now - to) > 0.5 && !TvPlayNextList.HasAnimatedProperties);
        if (moved) Log.Info($"Play Next row: poster {index + 1} of {n} → showing {start + 1}–{Math.Min(n, start + v)} ({v} fit in {TvQueueClip.ActualWidth:0} px; {(animate ? TvMotion.ToString() : "at once")})");
        _qStart = start;
        if (moved)
        {
            int ms = animate ? Motion.StripGlide(TvMotion) : 0;
            int version = ++_qGlide;
            if (ms == 0) { TvPlayNextList.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(TvPlayNextList, to); }
            else
            {
                var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase };
                a.Completed += (_, _) => { if (version == _qGlide) { Canvas.SetLeft(TvPlayNextList, to); TvPlayNextList.BeginAnimation(Canvas.LeftProperty, null); } };
                TvPlayNextList.BeginAnimation(Canvas.LeftProperty, a);
            }
        }
        for (int i = 0; i < n; i++)
            if (TvQueuePoster(i) is { } p) p.Focusable = i >= _qStart && i < _qStart + v;
    }

    private FrameworkElement? TvQueuePoster(int index)
    {
        if (index < 0 || index >= _vm.PlayNext.Count) return null;
        if (TvPlayNextList.ItemContainerGenerator.ContainerFromIndex(index) is not DependencyObject c) return null;
        return FindPoster(c);

        // A raw search: posters out of view are not focusable, and the focus helpers skip those.
        static FrameworkElement? FindPoster(DependencyObject d)
        {
            for (int k = 0; k < VisualTreeHelper.GetChildrenCount(d); k++)
            {
                var ch = VisualTreeHelper.GetChild(d, k);
                if (ch is Button { Tag: "qposter" } b) return b;
                if (FindPoster(ch) is { } found) return found;
            }
            return null;
        }
    }

    private void QueuePoster_Click(object sender, RoutedEventArgs e)
    {
        if (QueueRowOf(sender) is not { } row || sender is not FrameworkElement poster) return;
        // v1.29: A goes through the TV launch menu (Play first), like a rail or Library cover; a game that can't start: its actions
        if (row.CanPlay && row.Entry is { } vm) { TvCoverAccept(vm, poster); return; }
        if (row.Entry is { } other) OpenTvGameSheet(other, poster, "qposter", row.Id);
        else OpenTvQueueRowSheet(row, poster);
    }

    /// <summary>A reorder: the two posters trade places with a glide (the row follows the moved one).</summary>
    private void AnimateTvQueueSwap(int from, int to)
    {
        int ms = Motion.StripGlide(TvMotion);
        if (!_tv || ms == 0 || from == to) return;
        Dispatcher.BeginInvoke(() =>
        {
            void Slide(int index, double dx)
            {
                if (TvPlayNextList.ItemContainerGenerator.ContainerFromIndex(index) is not UIElement c) return;
                if (c.RenderTransform is not TranslateTransform tt) c.RenderTransform = tt = new TranslateTransform();
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
            }
            Slide(to, (from - to) * QPitch);
            Slide(from, (to - from) * QPitch);
        }, DispatcherPriority.Loaded);
    }

    // =====================================================================================================================
    // Section 4: Want to read actions
    // =====================================================================================================================

    /// <summary>v1.72 one full-width main action, then one row: Screenshots · Open on VNDB (whichever apply, sharing the room) and ⋯ at
    /// the end (Update from VNDB, Add to Library, linking, artwork, Remove from Want to read). Never scrolled, never clipped.</summary>
    private void LayoutTvWantActions()
    {
        TvWantRefresh.Visibility = Visibility.Collapsed; // in ⋯ since 1.72
        var list = new[] { TvWantShots, TvWantVndb }.Where(b => b.Visibility == Visibility.Visible).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            bool span = list.Count == 1;
            Grid.SetRow(b, 2); Grid.SetColumn(b, span ? 0 : i); Grid.SetColumnSpan(b, span ? 2 : 1);
            b.Margin = span ? new Thickness(0, 16, 8, 0) : i == 0 ? new Thickness(0, 16, 8, 0) : new Thickness(8, 16, 8, 0);
        }
        Grid.SetRow(TvWantMore, 2); Grid.SetColumn(TvWantMore, 2);
        TvWantMore.Margin = new Thickness(list.Count == 0 ? 0 : 8, 16, 0, 0);
    }

    /// <summary>A soft edge shows the description continues under the actions (only when it does).</summary>
    private void UpdateTvWantFade()
    {
        var sv = TvWantPanelScroll;
        TvWantPanelFade.Visibility = sv.ScrollableHeight > 1 && sv.VerticalOffset < sv.ScrollableHeight - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Verification without VNDB: VNLIBRARY_DEBUG_DISCOVER_FAKE=N shows N suggestions made from library games (owned, with their
    /// covers and VNDB ids) and, past those, made-up works without covers. Nothing is fetched or saved by this.
    /// </summary>
    private void DebugFillDiscover(Views.DiscoverWindow d)
    {
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_DISCOVER_FAKE") is not { } v || !int.TryParse(v, out int n) || n <= 0) return;
        var lib = _vm.Entries.Where(e => e.Cover is not null && !e.CoverIsPlaceholder).GroupBy(e => e.Model.VndbId ?? e.Id.ToString()).Select(g => g.First()).ToList();
        string[] reasons = ["Same developer", "Shares tags: Drama, Romance", "Like your favorites", "Highly rated · Mystery"];
        var rows = new List<Views.DiscoverRow>();
        for (int i = 0; i < n; i++)
        {
            if (i < lib.Count)
            {
                var e = lib[i];
                var vn = new Core.Vndb.DiscoverVn(e.Model.VndbId ?? $"v9{i:000}", e.Title) { Released = "2010-01-01", Languages = ["en", "ja"] };
                rows.Add(new Views.DiscoverRow { Result = new Core.Vndb.DiscoverResult(vn, 1 - i * 0.01, reasons[i % reasons.Length], e.Model.VndbId is not null), Cover = e.Cover });
            }
            else
            {
                var vn = new Core.Vndb.DiscoverVn($"v99{i:00}", $"Suggested work {i + 1}") { Released = "2015-05-05", Languages = ["en"] };
                rows.Add(new Views.DiscoverRow { Result = new Core.Vndb.DiscoverResult(vn, 0.5, reasons[i % reasons.Length], false), CoverNote = "No cover" });
            }
        }
        Log.Info($"Discover: debug suggestions ({rows.Count}, {Math.Min(n, lib.Count)} from the library)");
        Dispatcher.BeginInvoke(() => d.DebugShow(rows, $"{rows.Count} suggestions (debug, offline)"), DispatcherPriority.Loaded);
    }

    private void InitV127()
    {
        // The rows live in Canvases (full width, no layout clip): their height follows the posters and captions.
        TvDiscoverStrip.SizeChanged += (_, e) => TvDiscoverCanvas.Height = TvDiscoverStrip.Visibility == Visibility.Visible ? e.NewSize.Height + 50 : 0;
        TvDiscoverStrip.IsVisibleChanged += (_, _) => TvDiscoverCanvas.Height = TvDiscoverStrip.Visibility == Visibility.Visible ? TvDiscoverStrip.ActualHeight + 50 : 0;
        TvPlayNextList.SizeChanged += (_, e) => { TvQueueCanvas.Height = e.NewSize.Height + 54; TvQueueCanvas.Width = e.NewSize.Width + 76; };
        TvRoot.SizeChanged += (_, _) => FitTvHeader();
        TvWantPanelScroll.ScrollChanged += (_, _) => UpdateTvWantFade();
        TvContinueScroll.SizeChanged += (_, e) => { if (e.WidthChanged && _tv) LayoutTvQueue(); };
        TvDiscoverStripClip.SizeChanged += (_, e) => { if (e.WidthChanged && _tv) { _dStart = PosterStrip.Clamp(_dStart, TvDiscoverVisible, _dSeq.Count); SetDiscoverX(-_dStart * DPitch); UpdateTvDiscoverFocusable(); } };
    }
}
