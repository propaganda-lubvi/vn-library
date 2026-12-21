using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.35 (reference: the Subarashiki Hibi "Single title" mockup):
/// <list type="bullet">
/// <item>The left stick's horizontal tilt changes the screenshot on Discover browse and in Details (Discover and Want to read),
/// one frame per tilt, wherever focus is; the D-pad keeps moving focus. Elsewhere the stick moves focus as before.</item>
/// <item>Want to read › Details can be a single title over its own artwork with Previous · 4 / 14 · Next instead of the title rail
/// (Settings › TV Mode › Want to read Details; "With title rail" stays the default).</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ---------- Left stick: screenshots ----------

    /// <summary>
    /// The stick browses screenshots: TV Discover browse (the selected title has two or more) and Details (the shown source has two
    /// or more, the full synopsis closed), with nothing in front (menus, sheets, Refine, Settings, the viewer, dialogs).
    /// </summary>
    public bool StickBrowsesFrames()
    {
        if (!_tv || _tvTransition || TvWelcomeOpen || OskOpen || FrameEditorOpen) return false;
        if (TvControllerOpen || TvSettingsOpen || TvRefineOpen || TvSheetOpen || ShuffleOpen || TvCollectionsOpen) return false;
        if (NoteOverlay.Visibility == Visibility.Visible || PickerOverlay.Visibility == Visibility.Visible || ViewerOverlay.Visibility == Visibility.Visible
            || DescriptionOverlay.Visibility == Visibility.Visible || DetailsOverlay.Visibility == Visibility.Visible || OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return false;
        if (TvDdOpen) return !_ddReadMore && DdShotCount >= 2;
        if (DiscoverOpen && TvDiscoverPage.IsVisible && !TvDetailsOpen) // v1.44.1 not under Details from My Profile
        {
            if (PadNavigator.FocusOf(this) is FrameworkElement f && TvHeader.IsAncestorOf(f)) return false; // the tab row keeps its Left / Right
            return _dpShots.Count >= 2 && TvDiscoverPager.Visibility == Visibility.Visible;
        }
        return false;
    }

    /// <summary>One frame back or forward on the screen that has the screenshots; focus stays where it is.</summary>
    private void HandleStickFrame(NavCommand cmd)
    {
        int dir = cmd == NavCommand.FrameNext ? 1 : -1;
        if (TvDdOpen)
        {
            int to = _ddShot + dir;
            if (to < 0 || to >= DdShotCount) { Log.Info($"TV Discover details: left stick at the {(to < 0 ? "first" : "last")} screenshot ({_ddShot + 1} / {DdShotCount})"); return; }
            // focus on the strip follows the picture (the strip shows three; the old tile could scroll away); anywhere else it stays
            bool inStrip = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "ddshot" };
            SelectDdShot(to, focus: inStrip);
            Cue(UiCue.Navigate, "screenshot");
            Log.Info($"TV Discover details: left stick → screenshot {_ddShot + 1} / {DdShotCount}; focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
            return;
        }
        if (DiscoverOpen)
        {
            int before = _dpIndex;
            StepDiscoverFrame(dir, "left stick");
            if (_dpIndex == before) Log.Info($"TV Discover preview: left stick at the {(dir < 0 ? "first" : "last")} screenshot ({_dpIndex + 1} / {_dpShots.Count})");
            QueueTvHints();
        }
    }

    // ---------- Poster size ----------

    /// <summary>
    /// The rails' poster size for the TV layout's height (the 1920×1080 design divided by the UI size): 132×198 with room (Default,
    /// Compact), 112×168 in Large, so the browse text, Details' large screenshot and the actions keep their room. Cards already
    /// built are resized; the clips follow; the browse title keeps one line when the layout is short.
    /// </summary>
    private void ApplyRailCardSize()
    {
        double layoutH = 1080 / Math.Max(0.5, S.Settings.TvUiScale);
        double h = V8DiscoverOn ? V8RailH() : layoutH >= 1000 ? 198 : 168; // v1.78 ten large covers across the page
        TvDiscoverTitle.MaxHeight = layoutH >= 1000 ? 144 : 72;
        TvDiscoverStripClip.Height = TvDdRailClip.Height = h + 64;
        if (V8DiscoverOn) { TvDiscoverStripClip.Height = h + 34; TvDiscoverTitle.MaxHeight = TvDiscoverTitle.LineHeight * 3; Dispatcher.BeginInvoke(V8LayoutDiscover, System.Windows.Threading.DispatcherPriority.Loaded); } // no captions: the ring's room only
        if (Math.Abs(h - _railH) < 0.5) return;
        _railH = h;
        foreach (var rail in new Panel[] { TvDiscoverStrip, TvDdRail })
            foreach (var sp in rail.Children.OfType<StackPanel>())
            {
                sp.Width = DItemW;
                if (sp.Children.Count > 0 && sp.Children[0] is Button b) { b.Width = DItemW; b.Height = DItemH; }
            }
        Log.Info($"TV rails: posters {DItemW:0}x{DItemH:0} (layout height {layoutH:0})");
        if (TvDdOpen) PlaceDdRail();
    }

    // ---------- Want to read › Single title ----------

    private bool WantSingleLayout => string.Equals(S.Settings.TvWantDetailsLayout, "Single", StringComparison.OrdinalIgnoreCase);
    /// <summary>Details shows one saved title with Previous / Next (not linked works: those keep the rail's layout).</summary>
    private bool DdSingle => TvDdOpen && _ddWant && _ddTrail.Count == 0 && WantSingleLayout;
    private int _ddArtVer;

    /// <summary>The parts each layout has: the title rail, or the artwork, the Previous / Next bar and no divider.</summary>
    private void ApplyDdLayout()
    {
        bool single = DdBar; // v1.69 muted TEST: Discover's suggestion arrows use Single title's bar
        if (!single && !_ddReadMore) EnsureDdRail(); // v1.44 built only when shown
        TvDdRailBlock.Visibility = single || _ddReadMore ? Visibility.Collapsed : Visibility.Visible;
        TvDdSingleBar.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        TvDdSingleArt.Visibility = Visibility.Visible; // v1.48 every Details view (Discover, Series parts, linked works) has its title's backdrop
        // v1.36 Single title keeps the divider's room (hidden): the text column never runs into the gallery (a long two-line title)
        TvDdDivider.Visibility = single ? Visibility.Hidden : _ddReadMore ? Visibility.Collapsed : Visibility.Visible;
        ShowDdSinglePoster(single || MtDdOn ? DdRow : null); // v1.36 the poster beside the title (v1.75 every Muted route)
        if (!single)
        {
            TvDdCrumbBar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            TvDdPreviewFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        }
        MtApplyDdLayout(); // v1.69 muted TEST
        ApplyDdExperiment(); // v1.67 a Series part in the experimental layout (or the stock layout put back)
        V5ApplyDd(); // v1.75 the shared Details layout
    }

    private bool DdHasPrev => _ddIndex > 0;
    private bool DdHasNext => _ddIndex < _ddList.Count - 1;

    /// <summary>
    /// Previous · 4 / 14 · Next: the saved list's order. The button at an end is disabled: dimmed, it does nothing and says so. It
    /// keeps focus when it just took you there (moving focus to the other button would make the next A press go back the other
    /// way); the D-pad and Down from the page never land on it.
    /// </summary>
    private void UpdateDdSingleBar()
    {
        if (!DdBar) return;
        int n = _ddList.Count;
        bool mt = MtDdBar; // v1.69 "Suggestion 3 of 30"
        TvDdSingleHead.Visibility = mt ? Visibility.Collapsed : Visibility.Visible;
        TvDdSinglePos.Text = mt ? $"Suggestion {_ddIndex + 1} of {n}" : $"{_ddIndex + 1} / {n}";
        AutomationProperties.SetName(TvDdSinglePos, $"{(mt ? "Suggestion" : "Saved title")} {_ddIndex + 1} of {n}");
        foreach (var (b, ok, what) in new[] { (TvDdPrev, DdHasPrev, "Previous"), (TvDdNext, DdHasNext, "Next") })
        {
            b.Opacity = ok ? 1 : 0.38;
            b.Cursor = ok ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
            AutomationProperties.SetName(b, ok ? $"{what} {(mt ? "suggestion" : "saved title")}" : $"{what} {(mt ? "suggestion" : "saved title")}, unavailable ({(what == "Next" ? "this is the last" : "this is the first")})");
            AutomationProperties.SetItemStatus(b, ok ? "" : "disabled");
        }
    }

    private void TvDdPrev_Click(object sender, RoutedEventArgs e) { e.Handled = true; StepDdTitle(-1, "Previous"); }
    private void TvDdNext_Click(object sender, RoutedEventArgs e) { e.Handled = true; StepDdTitle(1, "Next"); }

    /// <summary>The previous / next saved title: the whole page changes, its synopsis from the top.</summary>
    private void StepDdTitle(int dir, string how)
    {
        int to = _ddIndex + dir;
        if (!DdBar || to < 0 || to >= _ddList.Count) { Log.Info($"TV Want to read details: {how} at the {(dir < 0 ? "first" : "last")} saved title (disabled: nothing happens)"); return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ddIndex = to;
        ShowDd();
        Cue(UiCue.Navigate, "saved title");
        if (Animate && !DebugNoFx("single")) PanelEntrance(TvDdBody, 170, 10, cache: !DebugNoFx("ddcache")); // v1.38.3 one texture while it rises
        MeasureTvTransition($"want details {how}", sw.Elapsed.TotalMilliseconds, 600); // v1.38.3 frame pacing of the switch and what follows it (art, glow)
#if DEBUG
        if (DebugNoFx("listanims")) foreach (int at in new[] { 60, 150, 250, 400 }) { var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(at) }; t.Tick += (_, _) => { t.Stop(); LogAnimated($"{at} ms after {how}"); }; t.Start(); }
#endif
        // focus stays on the button pressed (also when it is now at its end: it is dimmed and does nothing)
        PadNavigator.SetFocus(dir < 0 ? TvDdPrev : TvDdNext);
        Log.Info($"TV Want to read details: {how} → {_ddIndex + 1} / {_ddList.Count} '{DdRow?.Title}'; focus {PadNavigator.DescribeFocus(this)}");
        QueueTvHints();
    }

#if DEBUG
    /// <summary>v1.38.3 measurement only: every visible element with a running animation (on itself or its transforms), with its size and cache.</summary>
    private void LogAnimated(string when)
    {
        var hits = new List<string>();
        void Walk(DependencyObject d)
        {
            if (d is UIElement u && u.IsVisible)
            {
                bool own = u.HasAnimatedProperties || u.RenderTransform is Animatable { HasAnimatedProperties: true }
                    || u.RenderTransform is TransformGroup g && g.Children.Any(c => c.HasAnimatedProperties);
                if (own && u is FrameworkElement fe) hits.Add($"{(fe.Name is { Length: > 0 } n ? n : fe.GetType().Name)} {fe.ActualWidth:0}x{fe.ActualHeight:0} o{fe.Opacity:0.00}{(fe.CacheMode is not null ? " cached" : "")}{(fe.Effect is not null ? " fx" : "")}");
            }
            if (d is Visual) for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(this);
        Log.Info($"Debug anims {when}: {(hits.Count == 0 ? "none" : string.Join(" | ", hits))}");
    }
#endif

    /// <summary>The bar's place for focus: Next, or Previous at the last title.</summary>
    private void FocusDdSingleBar()
    {
        var b = DdHasNext ? TvDdNext : DdHasPrev ? TvDdPrev : null;
        if (b is not null) PadNavigator.SetFocus(b); else FocusDdActions();
        QueueTvHints();
    }

    /// <summary>Single title's D-pad rules for its own parts (the bar; Down to the bar from the actions and the strip). False: the shared rules.</summary>
    private bool HandleDdSinglePad(FrameworkElement? f, NavCommand cmd)
    {
        if (!DdBar || f is null || MtDdOn) return false; // v1.75 the shared layout has no bottom bar (LB / RB browse)
        string tag = f.Tag as string ?? "";
        if (tag is "ddprev" or "ddnext")
        {
            switch (cmd)
            {
                case NavCommand.Left when tag == "ddnext" && DdHasPrev: PadNavigator.SetFocus(TvDdPrev); break;
                case NavCommand.Right when tag == "ddprev" && DdHasNext: PadNavigator.SetFocus(TvDdNext); break;
                case NavCommand.Up:
                    var cur = TvDdShots.Children.OfType<Button>().ElementAtOrDefault(_ddShot);
                    if (cur is { IsVisible: true }) PadNavigator.SetFocus(cur); else FocusDdActions();
                    break;
                case NavCommand.Accept: StepDdTitle(tag == "ddprev" ? -1 : 1, $"A on {(tag == "ddprev" ? "Previous" : "Next")}"); return true;
                case NavCommand.Menu: if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmanage") is { } mb) OpenDdWantMenu(mb); break;
            }
            QueueTvHints();
            return true;
        }
        if (cmd == NavCommand.Down && (tag == "ddshot" || TvDdActions.IsAncestorOf(f) || TvDdLinks.IsAncestorOf(f)))
        {
            FocusDdSingleBar();
            return true;
        }
        return false;
    }

    /// <summary>
    /// The page's backdrop: the title's recognizable artwork (the user's own background, a linked game's wide art, a cached screenshot
    /// without game UI), else its poster, enlarged and dimmed; a soft copy behind the text column only; a glow in its colour.
    /// Loaded off the UI thread and tagged with the title, so a late picture never lands on another one.
    /// </summary>
    private void ShowDdSingleArt(Views.DiscoverRow r)
    {
        if (!TvDdOpen) return; // v1.48 not only Single title: Discover, a Series part and a linked work get the same treatment
        _ddArtPosterOnly = false;
        int v = ++_ddArtVer;
        string id = r.Result.Vn.Id;
        var item = Wishlist.Get(id);
        var lib = _vm.Entries.Select(x => x.Model).ToList();
        var linkedIds = item is null ? [] : WantToRead.Match(item, lib).Select(m => m.EntryId).ToHashSet();
        var linked = lib.Where(e => linkedIds.Contains(e.Id)).ToList();
        var paths = S.Paths;
        var shots = S.Screenshots;
        var poster = r.Cover as BitmapSource;
        double dpi = VisualTreeHelperDpi();
        int width = (int)Math.Min(2560, Math.Max(1280, TvRoot.ActualWidth * dpi));
        // the cover file itself (content filter respected) for a sharper poster backdrop; the user's own poster is framed on the UI thread
        string? coverFile = item is { PosterArt: null, CoverHidden: false, CoverFile: { } cf } ? System.IO.Path.Combine(paths.Root, cf) : null;
        Task.Run(() =>
        {
            var choice = item is null ? HeroArtChoice.None : ResolveWantArt(item, linked, paths, shots);
            // a screenshot with game UI (a text box, a menu bar) isn't the title's artwork: its poster is used instead
            if (choice.Kind == HeroArtKind.Screenshot && choice.Framing is not null) choice = HeroArtChoice.None;
            BitmapSource? src = null, soft = null, cover = null;
            if (choice.Path is { } p && Art.LoadUpTo(p, width) is { } s1) { src = s1; soft = Art.LoadSoft(p, 320, 4); }
            else if (coverFile is not null && Art.LoadCover(coverFile, 1000) is { } c1) { cover = c1; soft = Art.LoadSoft(coverFile, 200, 6); }
            var pal = choice.Path is { } pp ? ThemeFor(pp) : coverFile is not null ? ThemeFor(coverFile) : null;
            return (src, choice.Framing, soft, cover, choice.Kind, pal);
        }).ContinueWith(t =>
        {
            if (v != _ddArtVer || !TvDdOpen || DdRow?.Result.Vn.Id != id) { Log.Info($"TV Want to read details: artwork for {id} arrived late; dropped"); return; }
            if (!t.IsCompletedSuccessfully) { Log.Warn($"TV Want to read details: artwork for {id} failed ({t.Exception?.GetBaseException().Message})"); return; }
            var (src, framing, soft, cover, kind, pal) = t.Result;
            BitmapSource? art;
            string what;
            if (src is not null) { art = framing is { } fr ? Art.Framed(src, 16.0 / 9, fr, Math.Min(width, src.PixelWidth)) : src; what = $"{kind} artwork"; }
            else if (cover is not null) { art = cover; what = "poster (no wide artwork on this PC)"; _ddArtPosterOnly = !DdSingle; } // v1.48 outside Want's Single title: its screenshot once known
            else if (item is { PosterArt: not null } && Wishlist.Cover(item, 900) is BitmapSource own) { art = own; soft = TinyCover.Of(own); what = "own poster"; }
            else { art = poster; soft = TinyCover.Of(poster); what = poster is null ? "nothing (no permitted artwork)" : "poster"; _ddArtPosterOnly = !DdSingle; } // v1.48 a VNDB screenshot replaces it once known
            TvDdSingleImg.Source = art;
            TvDdSingleSoft.Source = soft;
            _ddArtKind = src is not null ? kind : null; // v1.69 the Series experiment's backdrop follows only a screenshot
            ApplyDdSingleHighlight(pal);
            if (DdExpActive && _ddArtKind is not HeroArtKind.Background && _ddShot > 0) DdExpBackdropFollow(_ddShot);
            if (Animate && !DebugNoFx("single") && !DebugNoFx("ddartfade"))
            {
                // v1.38.3 the full-screen artwork (picture, soft copy, shades) fades in as one texture, not re-composed every frame
                var fade = new DoubleAnimation(0.35, 1, Ms(240)) { EasingFunction = MotionEase };
                if (!DebugNoFx("ddcache")) SlideCache(TvDdSingleArt, fade, inTvScale: true);
                TvDdSingleArt.BeginAnimation(OpacityProperty, fade);
            }
            Log.Info($"TV {(DdSingle ? "Want to read details: single title" : "Details: backdrop of")} '{r.Title}' over its {what}{(art is null ? " (dark page)" : $" {art.PixelWidth}x{art.PixelHeight}")}");
            if (_ddArtPosterOnly && _ddShots.Count > 0) UpgradeDdArtFromShots(id);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>A restrained highlight from the artwork's palette (the crumb bar, the picture's outline, a faint glow); the theme accent without one.</summary>
    private void ApplyDdSingleHighlight(ThemePalette? pal)
    {
        if (pal is null || pal.Name == ThemePalette.Neutral.Name)
        {
            TvDdCrumbBar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            TvDdPreviewFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            TvDdSingleGlow.Background = null;
            return;
        }
        var (rr, gg, bb) = ThemeColors.FromHsl(pal.AccentHue, Math.Clamp(pal.AccentSaturation, 0.35, 0.7), 0.7);
        var c = Color.FromRgb(rr, gg, bb);
        TvDdCrumbBar.Background = new SolidColorBrush(c);
        TvDdPreviewFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x8C, c.R, c.G, c.B));
        TvDdSingleGlow.Background = new RadialGradientBrush(Color.FromArgb(0xFF, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B))
        { Center = new Point(0.66, 0.42), GradientOrigin = new Point(0.66, 0.42), RadiusX = 0.42, RadiusY = 0.55 };
    }

    /// <summary>
    /// Read more / Y in Single title: the full synopsis on the same page (the screenshot and Previous / Next stay), the text column
    /// gliding to where the preview stopped; B or Y back.
    /// </summary>
    private void OpenDdSingleSynopsis(string how)
    {
        var opener = PadNavigator.FocusOf(this) as FrameworkElement;
        double previewH = TvDdSynopsis.ActualHeight;
        _ddReadMore = true;
        _ddSynOpener = opener is not null && TvDdPage.IsAncestorOf(opener) ? opener : null;
        TvDdActions.Visibility = Visibility.Collapsed;
        TvDdLinks.Visibility = Visibility.Collapsed;
        TvDdSynopsis.Text = _ddSynFull;
        TvDdSynStop.Focusable = true;
        TvDdSynScroll.ScrollToTop();
        TvDdCard.UpdateLayout();
        LayoutDdSynopsisView();
        PadNavigator.SetFocus(TvDdSynStop);
        Cue(UiCue.Confirm, "Synopsis");
        // where the preview's last full line was, two lines kept for context
        double to = Math.Clamp(previewH - 2 * 35, 0, TvDdSynScroll.ScrollableHeight);
        GlideDdSynopsis(to);
        Log.Info($"TV Want to read details: single title synopsis opened ({how}); {TvDdSynScroll.ExtentHeight:0} px of text in {TvDdSynScroll.ViewportHeight:0} px, glides to {to:0}");
        QueueTvHints();
    }

    private DispatcherTimer? _ddGlide;

    /// <summary>A short eased scroll of the synopsis (instant without motion).</summary>
    private void GlideDdSynopsis(double to)
    {
        if (!_synOff.Contains("clock")) { SynGlide(to, 380); return; } // v1.74 the frame clock (1.35–1.73: a 15 ms DispatcherTimer, ticks 15–31 ms apart)
        _ddGlide?.Stop();
        var sv = TvDdSynScroll;
        if (!Animate || to <= 0) { sv.ScrollToVerticalOffset(to); return; }
        double from = sv.VerticalOffset;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double ms = Math.Max(1, Ms(380).TotalMilliseconds);
        _ddGlide = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (s, _) =>
        {
            double k = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
            double e = 1 - Math.Pow(1 - k, 3);
            if (!_ddReadMore) { ((DispatcherTimer)s!).Stop(); return; }
            sv.ScrollToVerticalOffset(from + (to - from) * e);
            if (k >= 1) ((DispatcherTimer)s!).Stop();
        }, Dispatcher);
        _ddGlide.Start();
    }
}

/// <summary>v1.35 a tiny copy of a cover that, drawn large with smooth scaling, is a soft fill behind the whole poster.</summary>
internal static class TinyCover
{
    private static readonly ConditionalWeakTable<ImageSource, BitmapSource> Cache = new();

    public static BitmapSource? Of(ImageSource? src)
    {
        if (src is not BitmapSource bs || bs.PixelWidth < 2) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(bs, out var hit)) return hit;
            double k = 14.0 / bs.PixelWidth;
            var tiny = new TransformedBitmap(bs, new ScaleTransform(k, k));
            tiny.Freeze();
            Cache.AddOrUpdate(bs, tiny);
            return tiny;
        }
    }

    public static readonly IValueConverter Converter = new Conv();

    private sealed class Conv : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Of(value as ImageSource);
        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
