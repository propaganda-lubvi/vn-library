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
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.29 TV Details and Read more: two states of one TV screen (inside the main window). Opening from a cover: the rail (or
/// the Library grid) moves down and out, the game's wide artwork expands into the background and the filmstrip comes in along
/// the lower edge. At rest the text sits on the left over a matte gradient; Read more keeps the title and the art still, slides
/// the filmstrip away and lets the synopsis take the freed room (right stick / keys scroll it; a thin indicator shows how far).
/// B closes Read more first (focus back on Read more, the filmstrip where it was), then Details (focus back on the cover, rail
/// position or menu row that opened it). Every transition starts from where things are, so a press mid-way reverses smoothly.
/// </summary>
public partial class MainWindow
{
    private bool _tvReadMore;
    /// <summary>Set once the opening transition has finished (the page underneath is then hidden from focus).</summary>
    private bool _tvDetailsSettled;
    private int _tvStripStart, _tvStripFocus;
    private List<TvShot> _tvFrames = new();
    private FrameworkElement? _tvDetailsLastAction, _tvDetailsLastMinor;
    // v1.32 Gallery View uses the same filmstrip with smaller thumbnails inside its own column
    private double FrameW => _tvGallery ? 240 : 360;
    private double FramePitch => _tvGallery ? 256 : 380;
    private double StripLeft => _tvGallery ? 26 : 92;

    // ---------- Open / close ----------

    private void OpenTvDetails(EntryViewModel vm, string part, string how, bool swap = false)
    {
        // v1.81.1 LB / RB inside Details (swap): the next title takes over in place. Until 1.81.0 a step closed Details first (no
        // animation: the Library page, its wallpaper strip / carousel and the tab header were restored and drawn) and then replayed the
        // whole entrance (backdrop 0 → 1 while that page faded out), so the Library showed through for ~100 ms each way.
        if (swap && TvDetailsOpen && !_tvDetailsClosing && !GamesActive) { SwapTvDetails(vm, part, how); return; }
        if (GamesActive && _tv) { OpenGsDetailsForEntry(vm, PadNavigator.FocusOf(this) as FrameworkElement, how); return; } // v1.45 Game Shelf Details
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Cue(UiCue.Confirm, $"Details opened ({how})"); // v1.28
        bool first = !_tvDetailsOpenedOnce;
        _tvDetailsOpenedOnce = true;
        UpdateTvDetailsSeries(vm); // v1.38
        LoadStoreFor(vm, "Details opened"); // v1.58.1 Steam store data (cached now, fresh in the background)
        UpdateTvDetailsSteam(vm);
        RequestDetailsSteamMedia(vm); // v1.62 trailer and news for every confirmed Steam edition (not only titles VNDB left gaps in)
        UpdateMyArtCounts(vm); // v1.53
        _tvDetailsFinishClose?.Invoke();
        if (TvDetailsOpen) CloseTvDetails("replaced", refocus: false, animate: false);
        _tvDetailsReturn = null; // v1.24: set again by the game menu when it opened Details
        _tvDetailsFrom = (vm.Id, part, _tvPage);
        _tvDetailsTabUnder = !_tv ? null : TvDiscoverPage.Visibility == Visibility.Visible ? TvDiscoverPage : TvCollectionsOpen ? TvCollectionsPage : null; // v1.44.1
        _tvDetailsLastAction = _tvDetailsLastMinor = null;
        _tvDetailsSettled = false;
        _tvReadMore = false;
        _tvReadOpener = null;
        ApplyTvDetailsLayout(); // v1.32 Legacy View or Gallery View (TV Mode › Details layout)
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        TvDetails.DataContext = vm;
        TvDetailsPosterImage.Source = vm.Cover;
        WatchTvDetails(vm);
        FillTvDetailsText(vm);
        MtApplyDetails(vm); // v1.69 muted TEST
        V81DetBgFor(vm); // v1.81 the first screenshot, blurred, behind the page
        RefreshSaves(vm, "TV Details opened"); // v1.23 Phase 5A
        _tvDescFull = TvDetailsDescription.Text = vm.HasDescription ? vm.Description : "No description yet.";
        TvDetailsDescription.FontStyle = vm.HasDescription ? FontStyles.Normal : FontStyles.Italic;
        ResetReadMoreVisuals();
        TvDetailsWide.Visibility = TvDetailsCoverHost.Visibility = Visibility.Collapsed;
        TvDetailsWide.Source = null; TvDetailsCover.Source = null;
        if (_tvDetailsUnder is not null) _tvDetailsUnder.Source = null; _tvDetailsArtAspect = null; // v1.50
        TvDetailsArtTint.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x16, 0x19));
        PrepareTvShots(vm);
        int v = ++_tvDetailsVersion;
        LoadTvDetailsArt(vm, v);
        LoadTvShots(vm, _tvShotSource);
        TvDetailsScroll.ScrollToTop();
        TvDetails.Visibility = Visibility.Visible;
        TvDetailsBackdrop.Visibility = Visibility.Visible;
        ShowTvDetailsCrumb(true);
        TvRoot.UpdateLayout();
        LayoutTvDetailsBackdrop();
        FitTvAbout();
        double uiMs = sw.Elapsed.TotalMilliseconds;
        var under = TvDetailsUnderlay(_tvPage);
        int ms = Motion.Duration(TvMotion, 300) * DetailsSlowMo; // v1.38.1 (slow motion: verification only)
        _tvDetailsSettleAt = Environment.TickCount64 + ms;
        if (ms > 0)
        {
            var level = TvMotion;
            var dur = TimeSpan.FromMilliseconds(ms);
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
            foreach (var u in under)
            {
                var tt = ShiftOf(u);
                var ua = new DoubleAnimation(0, Motion.Offset(level, 70), dur) { EasingFunction = easeIn };
                SlideCache(u, ua, inTvScale: true); // v1.38.2 one texture per moving block, not the whole page re-drawn every frame
                tt.BeginAnimation(TranslateTransform.YProperty, ua);
                // v1.38.1 the page is gone before Details' text (at 30 %) and screenshots (at 45 %) come in. It faded with an ease-in
                // over 80 % before, so the Continue covers were still ~80 % visible under the incoming large screenshot (overlap).
                u.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(ms * 0.28)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            }
            var bd = new DoubleAnimation(0, 1, dur) { EasingFunction = MotionEase };
            bd.Completed += (_, _) => { if (v == _tvDetailsVersion && TvDetailsOpen && !_tvDetailsClosing) SettleTvDetails(under); };
            TvDetailsBackdrop.BeginAnimation(OpacityProperty, bd);
            double z = level == MotionLevel.Full ? 1.07 : 1.025;
            var za = new DoubleAnimation(z, 1, TimeSpan.FromMilliseconds(ms * 1.3)) { EasingFunction = MotionEase };
            SlideCache(TvDetailsArtFrame, za, inTvScale: false); // the artwork (and its soft-edge mask) scaled as one texture
            TvDetailsArtZoom.BeginAnimation(ScaleTransform.ScaleXProperty, za);
            TvDetailsArtZoom.BeginAnimation(ScaleTransform.ScaleYProperty, za);
            var textIn = TimeSpan.FromMilliseconds(ms * 0.8);
            // Before a delayed animation starts WPF shows the base value: start from the hidden state so nothing flashes.
            TvDetailsColumn.Opacity = 0; TvDetailsShift.X = -Motion.Offset(level, 16);
            TvShotsPanel.Opacity = 0; TvShotsShift.Y = Motion.Offset(level, 70);
            var topIn = new DoubleAnimation(0, 1, textIn) { BeginTime = TimeSpan.FromMilliseconds(ms * 0.3), EasingFunction = MotionEase };
            var shotsIn = new DoubleAnimation(0, 1, textIn) { BeginTime = TimeSpan.FromMilliseconds(ms * 0.45), EasingFunction = MotionEase };
            SlideCache(TvDetailsColumn, topIn, inTvScale: true); // v1.72 the padded box: its texture holds the rings
            SlideCache(TvShotsPanel, shotsIn, inTvScale: true);
            TvDetailsColumn.BeginAnimation(OpacityProperty, topIn);
            TvDetailsShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Motion.Offset(level, 16), 0, textIn) { BeginTime = TimeSpan.FromMilliseconds(ms * 0.3), EasingFunction = MotionEase });
            TvShotsPanel.BeginAnimation(OpacityProperty, shotsIn);
            TvShotsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Motion.Offset(level, 70), 0, textIn) { BeginTime = TimeSpan.FromMilliseconds(ms * 0.45), EasingFunction = MotionEase });
            MeasureTvTransition($"details open{(first ? " (first)" : "")}", uiMs, ms);
            MeasureOpen($"Library Details open{(first ? " (first)" : "")} ({_tvPage}, {TvMotion})", sw); // v1.38.1 input readiness beside the frame timing
        }
        else
        {
            ClearDetailsAnimations();
            TvDetailsBackdrop.Opacity = 1;
            SettleTvDetails(under);
            MeasureOpen($"Library Details open{(first ? " (first)" : "")} ({_tvPage}, {TvMotion})", sw); // v1.38.1
        }
        PadNavigator.SetFocus(TvDetailsPlay);
        QueueTvHints();
        Dispatcher.BeginInvoke(() =>
        {
            Log.Info($"TV Mode: details for '{vm}' opened ({how}) from {part} on {_tvPage}; motion {TvMotion} ({ms} ms); UI work {uiMs:0} ms{(first ? " (first open)" : "")}; focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private bool _tvDetailsClosing;

    /// <summary>v1.81.1 Details shows another title without leaving: the page under it stays hidden, the header stays "… / Details",
    /// the backdrop stays opaque; the text, counter and actions change in one frame and the pictures follow as they load (the
    /// art keeps the theme tint meanwhile, the blurred background its previous picture until the new one is decoded).</summary>
    private void SwapTvDetails(EntryViewModel vm, string part, string how)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Cue(UiCue.Navigate, $"Details title ({how})");
        // an entrance still running ends where it was going (the page underneath hidden, Details fully in)
        ClearDetailsAnimations();
        TvDetailsBackdrop.Opacity = 1;
        var under = TvDetailsUnderlay(_tvDetailsFrom?.Page ?? _tvPage);
        foreach (var u in under) { u.BeginAnimation(OpacityProperty, null); u.Opacity = 0; }
        SettleTvDetails(under);
        _tvDetailsSettleAt = Environment.TickCount64;
        ++_tvShotsVersion;
        int v = ++_tvDetailsVersion;
        UpdateTvDetailsSeries(vm);
        LoadStoreFor(vm, "Details title changed");
        UpdateTvDetailsSteam(vm);
        RequestDetailsSteamMedia(vm);
        UpdateMyArtCounts(vm);
        var page = _tvDetailsFrom?.Page ?? _tvPage;
        _tvDetailsFrom = (vm.Id, part, page);
        _tvDetailsLastAction = _tvDetailsLastMinor = null;
        _tvReadMore = false;
        _tvReadOpener = null;
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        TvDetails.DataContext = vm;
        TvDetailsPosterImage.Source = vm.Cover;
        WatchTvDetails(vm);
        FillTvDetailsText(vm);
        MtApplyDetails(vm);
        V81DetBgFor(vm);
        RefreshSaves(vm, "TV Details title changed");
        _tvDescFull = TvDetailsDescription.Text = vm.HasDescription ? vm.Description : "No description yet.";
        TvDetailsDescription.FontStyle = vm.HasDescription ? FontStyles.Normal : FontStyles.Italic;
        ResetReadMoreVisuals();
        TvDetailsWide.Visibility = TvDetailsCoverHost.Visibility = Visibility.Collapsed;
        TvDetailsWide.Source = null; TvDetailsCover.Source = null;
        if (_tvDetailsUnder is not null) _tvDetailsUnder.Source = null; _tvDetailsArtAspect = null;
        TvDetailsArtTint.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x16, 0x19));
        PrepareTvShots(vm);
        LoadTvDetailsArt(vm, v);
        LoadTvShots(vm, _tvShotSource);
        TvDetailsScroll.ScrollToTop();
        ShowTvDetailsCrumb(true); // the counter ("Title 6 of 7") and the breadcrumb for this title; the tabs stay hidden
        TvRoot.UpdateLayout();
        LayoutTvDetailsBackdrop();
        FitTvAbout();
        PadNavigator.SetFocus(TvDetailsPlay);
        QueueTvHints();
        Log.Info($"TV Mode: details swapped to '{vm}' in place ({how}); UI work {sw.Elapsed.TotalMilliseconds:0} ms; under {string.Join(",", under.Select(u => u.Visibility))}; tabs {TvTabs.Visibility}");
    }

    /// <summary>
    /// v1.38.2 the Details slide's frame pacing. Measured on the LG TV (4K 120 Hz) and the 1080p 144 Hz monitor: the render thread
    /// re-drew each moving block in full every frame (every poster, text run, glow and mask of the page underneath, the Details
    /// text and screenshots), ~11–13 ms of render-thread CPU per frame with the GPU nearly idle, so it delivered ~80–90 fps in
    /// bursts (animation ticks 6, 7, 26 ms … : a ~25 Hz beat that reads as "30 FPS"). While a block only moves or fades it is
    /// drawn once into a texture (at the TV's scale, so it stays sharp at 4K) and then just composited; the cache is dropped
    /// when that block's animation ends, so live content (focus ring, pictures that arrive later) is drawn normally again.
    /// </summary>
    private void SlideCache(FrameworkElement el, AnimationTimeline anim, bool inTvScale)
    {
        if (DebugNoFx("slidecache")) return; // measurement only (Debug builds): the v1.38.1 behaviour
        var cache = new BitmapCache { RenderAtScale = CacheScale(el, inTvScale), SnapsToDevicePixels = true }; // v1.44.2 + monitor DPI
        el.CacheMode = cache;
        _slideCached.Add(el);
        anim.Completed += (_, _) => { if (ReferenceEquals(el.CacheMode, cache)) { el.CacheMode = null; _slideCached.Remove(el); } };
    }

    private readonly HashSet<FrameworkElement> _slideCached = new();

    /// <summary>v1.44.2 the scale a BitmapCache needs to hold an element at device resolution: the TV layout's scale (1920×1080
    /// enlarged to the screen) times the monitor's DPI scale (a cache is made in device-independent units and ignores both).</summary>
    private double CacheScale(Visual el, bool inTvScale)
    {
        double dpi = 1;
        try { dpi = VisualTreeHelper.GetDpi(el).DpiScaleX; } catch (InvalidOperationException) { }
        double tv = inTvScale ? Math.Max(1, TvScale.ScaleX) : 1;
        return Math.Clamp(tv * dpi, 1, 4);
    }

    /// <summary>v1.38.2 a slide cut short (B during the opening, a press during the close, Motion Off): no cached texture stays.</summary>
    private void DropSlideCaches()
    {
        foreach (var el in _slideCached) if (el.CacheMode is BitmapCache) el.CacheMode = null;
        _slideCached.Clear();
    }

    /// <summary>v1.38.1 verification only (VNLIBRARY_DEBUG_DETAILS_SLOWMO=N, 1–20): the Details open/close transition N times slower, so
    /// captures can show what is drawn at each point of it. 1 (no change) when unset.</summary>
    private static readonly int DetailsSlowMo = int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_DETAILS_SLOWMO"), out var sm) ? Math.Clamp(sm, 1, 20) : 1;

    /// <summary>The page under Details that moves down and out (and back): the Continue rail and queue, or the Library grid and its filters.</summary>
    private FrameworkElement[] TvDetailsUnderlay(LibraryPage page)
    {
        FrameworkElement[] parts = page switch
        {
            LibraryPage.Library => [TvLibraryScroll, TvLibCarousel, TvFilterBar, TvCollectionHead, TvNoResults, TvLibraryEmpty], // v1.31 + carousel
            LibraryPage.WantToRead => [TvWantPage],
            _ => [TvContinueScroll, TvContinueEmpty],
        };
        // v1.44.1 Details opened from My Profile while Discover or My Collections was the tab: that page leaves with the rest (it
        // drew under Details and took its input before)
        if (_wallHost is not null) parts = [.. parts, _wallHost]; // v1.56 the Wallpaper view's strip leaves with the page
        return _tvDetailsTabUnder is { } tab ? [.. parts, tab] : parts;
    }

    /// <summary>v1.44.1 the tab page (Discover, My Collections) under Details while it is open; kept so closing brings back the same one.</summary>
    private FrameworkElement? _tvDetailsTabUnder;

    private static TranslateTransform ShiftOf(UIElement u)
    {
        if (u.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        if (u.RenderTransform is TransformGroup g && g.Children.OfType<TranslateTransform>().FirstOrDefault() is { IsFrozen: false } gt) return gt; // a page entrance's transforms
        var n = new TranslateTransform();
        u.RenderTransform = n;
        return n;
    }

    /// <summary>The opening has finished: the page underneath is hidden (no focus, no hit testing) until Details closes.</summary>
    private void SettleTvDetails(FrameworkElement[] under)
    {
        _tvDetailsSettled = true;
        foreach (var u in under) if (u.Visibility == Visibility.Visible) u.Visibility = Visibility.Hidden;
    }

    private void ClearDetailsAnimations()
    {
        DropSlideCaches(); // v1.38.2
        TvDetailsBackdrop.BeginAnimation(OpacityProperty, null);
        TvDetailsArtZoom.BeginAnimation(ScaleTransform.ScaleXProperty, null); TvDetailsArtZoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        TvDetailsArtZoom.ScaleX = TvDetailsArtZoom.ScaleY = 1;
        TvDetailsColumn.BeginAnimation(OpacityProperty, null); TvDetailsColumn.Opacity = 1;
        TvDetailsShift.BeginAnimation(TranslateTransform.XProperty, null); TvDetailsShift.X = 0;
        foreach (var panel in new FrameworkElement[] { TvDetailsShotsSection, TvGallery }) { panel.BeginAnimation(OpacityProperty, null); panel.Opacity = 1; }
        foreach (var t in new[] { TvDetailsStripShift, TvGalleryShift }) { t.BeginAnimation(TranslateTransform.YProperty, null); t.Y = 0; }
    }

    private void CloseTvDetails(string how, bool refocus = true, bool animate = true)
    {
        if (!TvDetailsOpen || _tvDetailsClosing) { if (_tvDetailsClosing && !animate) _tvDetailsFinishClose?.Invoke(); return; }
        if (_detailsFromProfile && refocus) animate = false; // v1.44 back to My Profile: it fades in instead (the page under Details never shows)
        if (_newsDetour is not null && refocus) animate = false; // v1.63 back to a news article: it is there in the same frame
        _detailsFromProfile = false;
        var from = _tvDetailsFrom;
        _tvDetailsFrom = null;
        var menuReturn = _tvDetailsReturn; // v1.24: opened from the game menu → B goes back to its Details row
        _tvDetailsReturn = null;
        int v = ++_tvDetailsVersion;
        ++_tvShotsVersion;
        WatchTvDetails(null);
        var page = from?.Page ?? _tvPage;
        var under = TvDetailsUnderlay(page);
        _tvDetailsClosing = true;
        ShowTvDetailsCrumb(false); // the tabs are back at once (the page is coming back)
        V81DetailsClosing(how); // v1.81 the title position bar is not part of the faded column: gone with the first frame
        MinCoverLeaving("Details"); // v1.58.1 over Minimal: no tabs, toolbar or hints bar during the exit animation
        bool finished = false;
        void Finish()
        {
            if (finished) return;
            finished = true;
            _tvDetailsFinishClose = null;
            _tvDetailsClosing = false;
            ClearDetailsAnimations();
            foreach (var u in under)
            {
                u.BeginAnimation(OpacityProperty, null); u.Opacity = 1;
                var tt = ShiftOf(u); tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = 0;
                if (u.Visibility == Visibility.Hidden) u.Visibility = Visibility.Visible;
            }
            _tvDetailsTabUnder = null; // v1.44.1 (shown again with the rest of the page above)
            TvDetails.Visibility = Visibility.Collapsed;
            TvDetailsBackdrop.Visibility = Visibility.Collapsed;
            TvDetailsBackdrop.Opacity = 0;
            TvDetails.DataContext = null;
            TvDetailsShots.ItemsSource = null;
            _tvFrames = new();
            _tvReadMore = false;
            ResetReadMoreVisuals();
            ShowTvDetailsCrumb(false);
            _tvHeaderRoom = 0; FitTvHeader(); // v1.53 the tabs are back: fit the header for them (the fit made in Details left it overflowing)
            UpdateTvEmptyStates();
            TvRoot.UpdateLayout();
            if (refocus && menuReturn is not null && from is { } mf && mf.Page == _tvPage)
            {
                menuReturn();
                Log.Info($"TV Mode: details closed ({how}); back to the game menu");
            }
            else if (refocus && from is { } && MinRestoreDetailsFocus($"details closed ({how})")) { } // v1.58.1 Minimal: its Details button
            else if (refocus && from is { } f && f.Page == _tvPage)
            {
                FocusTvGame(_vm.Entries.FirstOrDefault(x => x.Id == f.Id), f.Part);
                Log.Info($"TV Mode: details closed ({how}); focus back on {PadNavigator.DescribeFocus(this)}");
            }
            else Log.Info($"TV Mode: details closed ({how})");
            UpdateTvHints(); // v1.61.2 the page's chrome and hints in this same frame (queued, the previous state showed for a frame)
            QueueTvHints();
        }
        var closeSw = System.Diagnostics.Stopwatch.StartNew(); // v1.38.1
        int ms = animate ? Motion.Duration(TvMotion, 240) * DetailsSlowMo : 0;
        if (ms == 0) { Finish(); if (animate) MeasureOpen($"Library Details back ({page}, {TvMotion})", closeSw); return; }
        var level = TvMotion;
        var dur = TimeSpan.FromMilliseconds(ms);
        // v1.38.1 Details' text and large screenshot leave first (35 %); the page rises after them (from 30 %), so the big
        // screenshot is never drawn over the Continue covers. Before, both ran from 0 and crossed for most of the close.
        var quick = TimeSpan.FromMilliseconds(ms * 0.35);
        var rise = TimeSpan.FromMilliseconds(ms * 0.70);
        var riseAt = TimeSpan.FromMilliseconds(ms * 0.30);
        var outEase = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        foreach (var u in under)
        {
            if (u.Visibility == Visibility.Hidden) u.Visibility = Visibility.Visible;
            var tt = ShiftOf(u);
            // start from where it is now (a press during the opening): held there until the rise begins, never a flash
            double y = tt.HasAnimatedProperties ? tt.Y : tt.Y == 0 ? Motion.Offset(level, 70) : tt.Y;
            double o = u.HasAnimatedProperties ? u.Opacity : u.Opacity >= 1 ? 0 : u.Opacity;
            tt.BeginAnimation(TranslateTransform.YProperty, null); tt.Y = y;
            u.BeginAnimation(OpacityProperty, null); u.Opacity = o;
            var ur = new DoubleAnimation(0, rise) { BeginTime = riseAt, EasingFunction = MotionEase };
            SlideCache(u, ur, inTvScale: true); // v1.38.2
            tt.BeginAnimation(TranslateTransform.YProperty, ur);
            u.BeginAnimation(OpacityProperty, new DoubleAnimation(1, rise) { BeginTime = riseAt, EasingFunction = MotionEase });
        }
        UpdateTvEmptyStates(); // the right page parts show again (Hidden → their real state) while they rise
        var topOut = new DoubleAnimation(0, quick) { EasingFunction = outEase };
        var shotsOut = new DoubleAnimation(0, quick) { EasingFunction = outEase };
        SlideCache(TvDetailsColumn, topOut, inTvScale: true); // v1.38.2
        SlideCache(TvShotsPanel, shotsOut, inTvScale: true);
        TvDetailsColumn.BeginAnimation(OpacityProperty, topOut);
        TvDetailsShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-Motion.Offset(level, 12), quick) { EasingFunction = outEase });
        TvShotsPanel.BeginAnimation(OpacityProperty, shotsOut);
        TvShotsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Motion.Offset(level, 70), quick) { EasingFunction = outEase });
        var bd = new DoubleAnimation(0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        SlideCache(TvDetailsBackdrop, bd, inTvScale: false); // v1.38.2 nothing inside it moves on the way out: one texture fading
        bd.Completed += (_, _) => Finish();
        _tvDetailsFinishClose = Finish; // v1.25: a press during the close ends it at once and then acts (Y right after B reopens)
        TvDetailsBackdrop.BeginAnimation(OpacityProperty, bd);
        MeasureTvTransition("details back", closeSw.Elapsed.TotalMilliseconds, ms); // v1.38.1
        MeasureOpen($"Library Details back ({page}, {TvMotion})", closeSw);
    }

    /// <summary>The header shows where Details is ("Continue / Details") instead of the five tabs.</summary>
    private void ShowTvDetailsCrumb(bool show)
    {
        TvTabs.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        TvDetailsCrumb.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TvDetailsCrumb.Text = _detailsFromProfile ? "My Profile  /  Details" : $"{TvTabName(CurrentTvTab)}  /  Details"; // v1.44.1
        if (show && V5LibOn && TvDetails.DataContext is ViewModels.EntryViewModel cvm) V5UpdateLibTop(cvm); // v1.75 "(B) Library", the shared breadcrumb style
    }

    // ---------- Backdrop ----------

    /// <summary>Sizes the art (right 76 %) and the cover fallback, and builds the matte gradients from the theme's background colour.</summary>
    private void LayoutTvDetailsBackdrop()
    {
        double w = TvRoot.ActualWidth, h = TvRoot.ActualHeight;
        if (w <= 0 || h <= 0) return;
        // v1.50 wide art keeps its proportions: the frame grows to the picture's own width at full height (right-aligned), so a
        // banner isn't cropped at the screen edge; its left part fades out under the text column instead
        TvDetailsArtFrame.Width = Math.Clamp(_tvDetailsArtAspect is double asp ? h * asp : 0, w * 0.76, w);
        TvDetailsArtFrame.Height = h;
        LayoutTvDetailsBand(w, h); // v1.50 very wide art (a banner): whole, across the top
        double ch = h * 0.70;
        var cover = TvDetailsCover.Source;
        double aspect = cover is { Width: > 0, Height: > 0 } ? cover.Width / cover.Height : 0.70;
        TvDetailsCoverFrame.Width = Math.Min(ch * aspect, w * 0.56);
        TvDetailsCoverFrame.Height = TvDetailsCoverFrame.Width / aspect;
        TvDetailsCoverHost.Margin = new Thickness(0, 0, w * 0.12, h * 0.04);
        var bg = (TvRoot.TryFindResource("BgBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x15, 0x0F, 0x11);
        var ink = Color.FromRgb((byte)(bg.R * 0.7), (byte)(bg.G * 0.7), (byte)(bg.B * 0.7)); // matte: a little darker than the theme ground
        Color A(double a) => Color.FromArgb((byte)Math.Round(255 * a), ink.R, ink.G, ink.B);
        // The text column's right edge decides where the gradient ends (it scales with the TV UI size).
        double edge = 0.47;
        try { edge = Math.Clamp(TvDetailsTop.TranslatePoint(new Point(TvDetailsTop.ActualWidth, 0), TvRoot).X / w, 0.3, 0.8); } catch (InvalidOperationException) { }
        TvDetailsLeftScrim.Background = new LinearGradientBrush(new GradientStopCollection
        {
            // v1.50 a broader, smoother fade (no flat block ending abruptly)
            new(A(0.96), 0), new(A(0.90), edge * 0.70), new(A(0.76), edge), new(A(0.48), Math.Min(1, edge + 0.12)), new(A(0.20), Math.Min(1, edge + 0.26)), new(A(0), Math.Min(1, edge + 0.40)),
        }, new Point(0, 0), new Point(1, 0));
        double stripTop = h * 0.66;
        if (!_tvGallery) try { stripTop = TvDetailsShotsSection.TranslatePoint(new Point(), TvRoot).Y; } catch (InvalidOperationException) { }
        else stripTop = h * 0.78; // v1.32 Gallery View: only a soft floor under the thumbnails
        double bh = Math.Max(120, h - stripTop + h * 0.12);
        TvDetailsBottomScrim.Height = bh;
        TvDetailsBottomScrim.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(A(0), 0), new(A(0.62), 0.28), new(A(0.88), 0.55), new(A(0.95), 1),
        }, new Point(0, 0), new Point(0, 1));
        TvDetailsTopScrim.Height = h * 0.16;
        TvDetailsTopScrim.Background = new LinearGradientBrush(new GradientStopCollection { new(A(0.7), 0), new(A(0), 1) }, new Point(0, 0), new Point(0, 1));
    }

    /// <summary>Wide artwork on the right (subject framing kept); otherwise the cover, large, over its colours (decoded off the UI thread).</summary>
    private void LoadTvDetailsArt(EntryViewModel vm, int v)
    {
        var entry = vm.Model;
        var paths = S.Paths; var shots = S.Screenshots;
        double frameW = Math.Max(1200, TvRoot.ActualWidth * 0.76 * VisualTreeHelperDpi());
        Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var choice = ResolveHeroArt(entry, paths, shots, allowDownload: false);
            int native = choice.Path is not null && Art.PixelSize(choice.Path) is { } px ? px.Width : 0;
            int decode = (int)Math.Min(3840, frameW);
            if (native > 0) decode = Math.Min(decode, native);
            // v1.50 a screenshot (or a picture with game UI / text) is decoded smaller and mildly blurred: a background, not a
            // picture to read; the gallery's own frames stay sharp. Everything else keeps its full detail.
            // a custom background smaller than a wallpaper is usually a game screenshot set as background (Tsui no Sora Remake): soft too
            bool shot = choice.Kind == HeroArtKind.Screenshot || (choice.Kind == HeroArtKind.Background && native is > 0 and < 2400);
            bool ui = choice.Display == HeroDisplay.Wide && choice.Path is not null && (shot || choice.Kind == HeroArtKind.Background) && Art.GameUi(choice.Path)?.HasUi == true;
            BitmapSource? wide = choice.Display == HeroDisplay.Wide && choice.Path is not null
                ? (shot || ui ? Art.LoadSoft(choice.Path, Math.Min(decode, 1280), ui ? 3 : 2) : LoadCached(choice.Path, decode)) : null;
            BitmapSource? under = wide is not null ? Art.LoadSoft(choice.Path, 160, 6) : null; // fills around a picture that can't cover the frame
            string? coverPath = paths.ResolveArt(entry.EffectiveCoverFile) is { } cp && System.IO.File.Exists(cp) ? cp : null;
            BitmapSource? cover = coverPath is not null ? Art.LoadUpTo(coverPath, 900) : null;
            var colors = Palette(choice.Path ?? coverPath);
            return (Wide: wide, Framing: choice.Framing, Cover: cover, Kind: choice.Kind, Colors: colors, Ms: sw.Elapsed.TotalMilliseconds, Under: under, Soft: shot || ui, Ui: ui,
                Aspect: choice.Size.Width > 0 && choice.Size.Height > 0 ? (double?)choice.Size.Width / choice.Size.Height : null);
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) { Log.Warn($"Details art for '{vm}' failed: {t.Exception?.GetBaseException().Message}"); return; }
            if (v != _tvDetailsVersion || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return; // another game by now
            var r = t.Result;
            TvDetailsPosterImage.Source = (ImageSource?)r.Cover ?? vm.Cover;
            var (l, m, rr) = r.Colors;
            static Color Scale(Color c, double k) => Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
            TvDetailsArtTint.Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(ThemeService.Map(Scale(l, 0.36)), 0), new(ThemeService.Map(Scale(m, 0.46)), 0.55), new(ThemeService.Map(Scale(rr, 0.55)), 1), // v1.50 the image's own colours behind the text
            }, 0);
            // v1.50 explicit framing keeps the 76 % frame; automatic wide art (not a 4:3 screenshot) takes its own width
            // v1.52 a chosen wallpaper covers the page with its own framing (Fill or Fit, zoom, position), as in the Library scene and the preview
            bool customBg = r.Kind == HeroArtKind.Background;
            _tvDetailsWholeWallpaper = customBg;
            TvDetailsWide.ForceFit = customBg && r.Framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill;
            TvDetailsWide.MaxUpscale = customBg ? 0 : 3.2; TvDetailsWide.MaxOverflow = customBg ? 0 : 2.2;
            TvDetailsWide.SoftEdges = customBg;
            TvDetailsWide.BlendExposedEdges = false;
            _tvDetailsArtAspect = r.Wide is not null && r.Framing is null && r.Kind != HeroArtKind.Screenshot ? r.Aspect : null;
            EnsureTvDetailsUnder();
            _tvDetailsUnder!.Source = r.Under;
            LayoutTvDetailsBackdrop(); // the theme may follow this game's artwork: the matte gradients take its ground colour
            if (r.Wide is not null)
            {
                TvDetailsWide.Framing = r.Framing;
                TvDetailsWide.Source = r.Wide;
                TvDetailsWide.Visibility = Visibility.Visible;
            }
            else
            {
                TvDetailsCover.Source = (ImageSource?)r.Cover ?? vm.Cover;
                TvDetailsCoverHost.Visibility = Visibility.Visible;
                LayoutTvDetailsBackdrop();
            }
            if (Environment.TickCount64 > _tvDetailsSettleAt) FadeInPicture(r.Wide is not null ? TvDetailsArtFrame : TvDetailsCoverHost);
            Log.Info($"TV Mode: details art for '{vm}': {(r.Wide is not null ? $"wide {r.Kind} {r.Wide.PixelWidth}x{r.Wide.PixelHeight}{(r.Soft ? $" (mildly blurred{(r.Ui ? ", game UI" : "")})" : "")}, frame {TvDetailsArtFrame.Width * VisualTreeHelperDpi():0}px{(_tvDetailsArtAspect is null ? "" : " (own proportions)")}" : r.Cover is not null ? "cover (fallback, large on the right)" : "generated cover")}, decoded in {r.Ms:0} ms off the UI thread");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---------- Synopsis: short at rest, Read more ----------

    /// <summary>
    /// At rest the synopsis shows as many whole lines as fit between the title and Play (2 to 5); Read more appears when text is
    /// hidden or there is a newest save to read. Expanded, the synopsis host reaches down to the footer.
    /// </summary>
    /// <summary>v1.31 the whole synopsis (Read more shows it; at rest a measured preview that ends at a word with "…").</summary>
    private string _tvDescFull = "";

    private void FitTvAbout()
    {
        if (!TvDetailsOpen) return;
        if (V5LibOn && _tvGallery) V7LayoutLib(_tvReadMore ? "reader" : "open", refit: !_tvReadMore); // v1.77 column, gutter, gallery, refit
        double lh = TvDetailsDescription.LineHeight;
        double width = Math.Max(200, TvDetailsReadHost.Width - TvDetailsScrollContent.Margin.Right);
        if (TvDetailsDescription.Text != _tvDescFull) TvDetailsDescription.Text = _tvDescFull;
        var probe = new TextBlock { Text = _tvDescFull, FontSize = TvDetailsDescription.FontSize, FontFamily = TvDetailsDescription.FontFamily, LineHeight = lh,
            LineStackingStrategy = TvDetailsDescription.LineStackingStrategy, TextWrapping = TextWrapping.Wrap };
        probe.Measure(new Size(width, double.PositiveInfinity));
        int total = Math.Max(1, (int)Math.Round(probe.DesiredSize.Height / lh));
        if (_tvReadMore)
        {
            TvDetailsReadHost.BeginAnimation(HeightProperty, null);
            TvDetailsReadHost.Height = ReadMoreHeight();
            UpdateTvReadMask();
            return;
        }
        double top = 0;
        try { top = TvDetailsReadHost.TranslatePoint(new Point(), TvDetails).Y; } catch (InvalidOperationException) { }
        TvDetailsMinor.Visibility = _tvGallery ? Visibility.Collapsed : Visibility.Visible; // v1.32 Gallery View: Status / Note are in the game menu
        TvRoot.UpdateLayout();
        // v1.71 everything between the synopsis and the actions (Muted's Status / Played / Last session rows) is part of the column too:
        // 1.70 left it out, so a long title pushed Play, ⋯, Read more and their focus rings below the page. The action row keeps room for
        // its whole focus outline (FocusReserve) under its last button.
        MtCompactDetailRows(false);
        if (V5LibOn && _v5LReadRow is not null) _v5LReadRow.Visibility = Visibility.Visible; // v1.75 measured with the Read more link's row (kept when cut)
        TvRoot.UpdateLayout();
        double Room() => TvDetails.ActualHeight - TvDetailsShotsSection.ActualHeight - top - TvDetailsActionsHost.ActualHeight - TvDetailsActionsHost.Margin.Top - BetweenSynopsisAndActions() - DetailsFocusReserve;
        double room = Room();
        if (_tvGallery && room < 2 * lh) { MtCompactDetailRows(true); TvRoot.UpdateLayout(); room = Room(); }
        if (room < 2 * lh)
        {
            // A long title at a large TV UI size: the quiet row (Status, Note, Close) gives way so nothing overlaps the filmstrip.
            // Status and Note stay in the game menu (X); B closes.
            TvDetailsMinor.Visibility = Visibility.Collapsed;
            TvRoot.UpdateLayout();
            room = Room();
        }
        // v1.30: up to six lines at rest. v1.33 Gallery View: the left column has no filmstrip under it, so the preview takes the
        // measured room (title, info, actions and UI size included) less one line of air above the footer, up to nine lines.
        // v1.71 Gallery View may show no preview line at all (Read more then holds the whole synopsis): the actions always stay on the page
        int lines = _tvGallery ? Math.Clamp((int)Math.Floor((room - lh) / lh), 0, 9) : Math.Clamp((int)Math.Floor(room / lh), 1, 6);
        if (_tvGallery && lines < 2 && room >= 2 * lh) lines = Math.Clamp((int)Math.Floor(room / lh), 0, 2); // the air line gives way first
        if (V5LibOn) lines = Math.Min(Math.Clamp((int)Math.Floor(room / lh), 0, 9), 4); // v1.75 a short preview (about four lines); Read more for the rest
        bool hidden = total > lines;
        int shown = Math.Min(lines, total);
        if (hidden && shown == 0) TvDetailsDescription.Text = "";
        else if (hidden)
        {
            // v1.31 the preview ends cleanly at a word with "…" (measured at this width and UI size); Read more shows it all.
            double tw = TvDetailsDescription.ActualWidth > 50 ? TvDetailsDescription.ActualWidth : width;
            var (preview, cut) = Controls.SynopsisFit.Fit(_tvDescFull, TvDetailsDescription, tw, shown);
            TvDetailsDescription.Text = preview;
            hidden = cut;
        }
        TvDetailsReadHost.BeginAnimation(HeightProperty, null);
        TvDetailsReadHost.Height = shown == 0 ? 0 : shown * lh + 2;
        bool saves = TvSaveSection.Visibility == Visibility.Visible;
        TvDetailsMore.Visibility = hidden || saves ? Visibility.Visible : Visibility.Collapsed;
        if (V5LibOn && _v5LReadRow is not null) { _v5LReadRow.Visibility = TvDetailsMore.Visibility; _v5LReadGlyph!.Content = _tvPadPrompts ? PadGlyph("Y", 0.8) : null; TvDetailsMore.Visibility = Visibility.Collapsed; } // v1.75 the link under the synopsis
        UpdateTvReadMask();
        Log.Info($"TV Mode: synopsis shows {shown} of {total} lines at rest ({(hidden ? "Read more" : saves ? "Read more: newest save" : "complete")}; room {room:0}{(_mtRowsCompact ? ", compact rows" : "")})");
        Dispatcher.BeginInvoke(LogDetailsActionsFit, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>v1.71 room under the action row's last button for its whole focus outline (ring and halo).</summary>
    private const double DetailsFocusReserve = 24;

    /// <summary>v1.71 the visible column parts between the synopsis and the actions (Muted's fact rows).</summary>
    private double BetweenSynopsisAndActions()
    {
        double a = 0; bool past = false;
        foreach (UIElement c in TvDetailsTop.Children)
        {
            if (ReferenceEquals(c, TvDetailsReadHost)) { past = true; continue; }
            if (ReferenceEquals(c, TvDetailsActionsHost)) break;
            if (past && c is FrameworkElement fe && fe.Visibility == Visibility.Visible) a += fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom;
        }
        return a;
    }

    /// <summary>v1.71 verification: where the action row ends against the page (both in window pixels).</summary>
    private void LogDetailsActionsFit()
    {
        if (!TvDetailsOpen || _tvReadMore || Math.Abs(TvDetailsActionsShift.Y) > 0.5 || TvDetailsActionsHost.Opacity < 0.99) return; // not mid-way through Read more's slide
        try
        {
            double dpi = VisualTreeHelperDpi();
            double pageBottom = TvDetails.TranslatePoint(new Point(0, TvDetails.ActualHeight), this).Y * dpi;
            var last = TvDetailsActions.Children.OfType<FrameworkElement>().Where(b => b.IsVisible).Select(b => b.TranslatePoint(new Point(0, b.ActualHeight), this).Y * dpi).DefaultIfEmpty(0).Max();
            Log.Info($"TV Mode: details actions end at {last:0} of page {pageBottom:0} ({(last + 6 * dpi <= pageBottom ? "visible with the focus outline" : "CLIPPED")}); title {TvDetailsTitle.FontSize:0}px");
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>The synopsis host's height when Read more is open: from its top down to just above the footer.</summary>
    private double ReadMoreHeight()
    {
        double top = 0;
        try { top = TvDetailsReadHost.TranslatePoint(new Point(), TvDetails).Y; } catch (InvalidOperationException) { }
        return Math.Max(200, TvDetails.ActualHeight - top - 6);
    }

    private void ResetReadMoreVisuals()
    {
        TvDetailsInfo.Visibility = V5LibOn ? Visibility.Collapsed : Visibility.Visible; // v1.75 the record is shown once (in the facts block)
        TvDetailsSynopsisLabel.Visibility = Visibility.Collapsed;
        TvDetailsActionsHost.Visibility = Visibility.Visible;
        TvDetailsActionsHost.BeginAnimation(OpacityProperty, null); TvDetailsActionsHost.Opacity = 1;
        TvDetailsActionsShift.BeginAnimation(TranslateTransform.YProperty, null); TvDetailsActionsShift.Y = 0;
        TvDetailsReadHost.BeginAnimation(HeightProperty, null);
        TvDetailsScrollBar.Visibility = Visibility.Collapsed;
        TvDetailsAbout.Focusable = false;
        ShowTvDetailsLayoutParts(); // v1.32 the filmstrip (Legacy) or the gallery (Gallery View)
    }

    private void TvDetailsMore_Click(object sender, RoutedEventArgs e) { _tvReadOpener = TvDetailsMore; SetTvReadMore(true, "Read more"); }

    /// <summary>v1.32 where focus goes when the full Synopsis closes: the control that opened it (Read more, or what had focus at Y).</summary>
    private FrameworkElement? _tvReadOpener;
    /// <summary>v1.32 Read more is offered (the synopsis is cut, or a newest save is listed), so Y opens the full Synopsis.</summary>
    private bool TvSynopsisAvailable => TvDetailsOpen && !_tvReadMore && (TvDetailsMore.Visibility == Visibility.Visible || _v5LReadRow is { Visibility: Visibility.Visible }); // v1.75 the Read more link

    /// <summary>A on the expanded synopsis: nothing to do (it is a reading position; B closes it).</summary>
    private void TvDetailsAbout_Click(object sender, RoutedEventArgs e) { }

    /// <summary>
    /// Read more: the info line gives way to a "Synopsis" label, Play and the filmstrip slide down and away, and the synopsis grows
    /// into the room. Closing reverses it and puts focus back on Read more (the filmstrip keeps its position).
    /// </summary>
    private void SetTvReadMore(bool open, string how, bool focusSave = false)
    {
        if (!TvDetailsOpen || open == _tvReadMore) { if (open && focusSave) FocusSaveInReadMore(); return; }
        _tvReadMore = open;
        var level = TvMotion;
        int ms = Motion.Duration(level, 260);
        var dur = TimeSpan.FromMilliseconds(ms);
        double from = TvDetailsReadHost.ActualHeight;
        if (open)
        {
            TvDetailsDescription.Text = _tvDescFull; // v1.31 the whole synopsis (the preview was cut at a word)
            WidenTvReadColumn(true); // v1.32 Gallery View: the synopsis takes the gallery's room too
            Cue(UiCue.Confirm, "Read more");
            TvDetailsInfo.Visibility = Visibility.Collapsed;
            if (_v5LMeta is not null) { _v5LMeta.Visibility = Visibility.Collapsed; _v5LReadRow!.Visibility = Visibility.Collapsed; } // v1.75
            TvDetailsSynopsisLabel.Visibility = Visibility.Visible;
            TvDetailsAbout.Focusable = true;
            TvDetailsScroll.ScrollToTop();
            TvRoot.UpdateLayout();
            double to = ReadMoreHeight();
            if (ms == 0)
            {
                TvDetailsReadHost.BeginAnimation(HeightProperty, null); TvDetailsReadHost.Height = to;
                TvDetailsActionsHost.Visibility = Visibility.Hidden;
                TvShotsPanel.Visibility = Visibility.Hidden;
            }
            else
            {
                // The filmstrip and Play leave first; the synopsis grows into the room once it is clearing.
                var grow = new DoubleAnimation(from, to, dur) { EasingFunction = MotionEase, BeginTime = TimeSpan.FromMilliseconds(ms * 0.28) };
                grow.Completed += (_, _) => { if (_tvReadMore && TvDetailsOpen) { TvDetailsReadHost.BeginAnimation(HeightProperty, null); TvDetailsReadHost.Height = to; UpdateTvReadMask(); } };
                TvDetailsReadHost.BeginAnimation(HeightProperty, grow);
                var away = new DoubleAnimation(Motion.Offset(level, 110), TimeSpan.FromMilliseconds(ms * 0.7)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                away.Completed += (_, _) => { if (_tvReadMore && TvDetailsOpen) TvShotsPanel.Visibility = Visibility.Hidden; };
                TvShotsShift.BeginAnimation(TranslateTransform.YProperty, away);
                TvShotsPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms * 0.5)));
                var actions = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms * 0.4));
                actions.Completed += (_, _) => { if (_tvReadMore && TvDetailsOpen) TvDetailsActionsHost.Visibility = Visibility.Hidden; };
                TvDetailsActionsHost.BeginAnimation(OpacityProperty, actions);
                TvDetailsActionsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Motion.Offset(level, 24), dur) { EasingFunction = MotionEase });
                TvDetailsSynopsisLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = MotionEase });
            }
            PadNavigator.SetFocus(TvDetailsAbout);
            Dispatcher.BeginInvoke(() => { UpdateTvReadMask(); if (focusSave) FocusSaveInReadMore(); }, DispatcherPriority.Loaded);
            Log.Info($"TV Mode: Read more for '{TvDetails.DataContext}' ({how}; {level})");
        }
        else
        {
            Cue(UiCue.Back, "Read more closed");
            TvDetailsAbout.Focusable = false;
            TvDetailsSynopsisLabel.Visibility = Visibility.Collapsed;
            TvDetailsInfo.Visibility = V5LibOn ? Visibility.Collapsed : Visibility.Visible;
            if (_v5LMeta is not null && V5LibOn) _v5LMeta.Visibility = Visibility.Visible; // v1.75
            TvDetailsActionsHost.Visibility = Visibility.Visible;
            WidenTvReadColumn(false);
            ShowTvDetailsLayoutParts();
            TvDetailsScrollBar.Visibility = Visibility.Collapsed;
            TvRoot.UpdateLayout();
            // The resting height: measured as at open (FitTvAbout), then animated to from where the host is now.
            FitTvAbout();
            double to = TvDetailsReadHost.Height;
            if (ms == 0)
            {
                TvDetailsActionsHost.BeginAnimation(OpacityProperty, null); TvDetailsActionsHost.Opacity = 1;
                TvDetailsActionsShift.BeginAnimation(TranslateTransform.YProperty, null); TvDetailsActionsShift.Y = 0;
                TvShotsPanel.BeginAnimation(OpacityProperty, null); TvShotsPanel.Opacity = 1;
                TvShotsShift.BeginAnimation(TranslateTransform.YProperty, null); TvShotsShift.Y = 0;
                TvDetailsScroll.ScrollToTop();
            }
            else
            {
                var shrink = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms * 0.75)) { EasingFunction = MotionEase };
                shrink.Completed += (_, _) => { if (!_tvReadMore && TvDetailsOpen) { TvDetailsReadHost.BeginAnimation(HeightProperty, null); TvDetailsReadHost.Height = to; UpdateTvReadMask(); } };
                TvDetailsReadHost.BeginAnimation(HeightProperty, shrink);
                ScrollTvSynopsisTo(0);
                // The synopsis shortens first; Play and the filmstrip come back as it clears their room. A delayed animation shows the
                // base value until it starts, so the base values are set to where things are now (no flash).
                var later = TimeSpan.FromMilliseconds(ms * 0.3);
                TvShotsShift.Y = TvShotsShift.Y; TvShotsPanel.Opacity = TvShotsPanel.Opacity;
                TvDetailsActionsHost.Opacity = TvDetailsActionsHost.Opacity; TvDetailsActionsShift.Y = TvDetailsActionsShift.Y;
                TvShotsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = MotionEase, BeginTime = later });
                TvShotsPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, dur) { EasingFunction = MotionEase, BeginTime = later });
                TvDetailsActionsHost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, dur) { EasingFunction = MotionEase, BeginTime = later });
                TvDetailsActionsShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = MotionEase, BeginTime = later });
            }
            var opener = _tvReadOpener;
            _tvReadOpener = null;
            if (opener is { DataContext: TvShot shot } && TvDetailsShots.IsAncestorOf(opener)) FocusTvFrame(shot.Index); // v1.32 the same frame
            else if (opener is not null && TvDetails.IsAncestorOf(opener) && opener.Focusable && opener.Visibility == Visibility.Visible && !ReferenceEquals(opener, TvDetailsAbout)) PadNavigator.SetFocus(opener);
            else PadNavigator.SetFocus(TvDetailsMore.IsVisible ? TvDetailsMore : TvDetailsPlay);
            Log.Info($"TV Mode: Read more closed ({how}); focus {PadNavigator.DescribeFocus(this)}; filmstrip at {_tvStripFocus + 1}");
        }
        QueueTvHints();
    }

    /// <summary>Launch menu → Newest save: Read more open with the save section in view (Show thumbnail focused when it has one).</summary>
    private void FocusSaveInReadMore()
    {
        if (!_tvReadMore || TvSaveSection.Visibility != Visibility.Visible) return;
        if (TvSaveThumbButton.IsVisible) { PadNavigator.SetFocus(TvSaveThumbButton); TvDetailsReveal(TvSaveThumbButton); }
        else TvDetailsReveal(TvSaveSection);
        QueueTvHints();
    }

    /// <summary>The synopsis fades where text continues (below at rest; above and below while scrolling in Read more).</summary>
    private void UpdateTvReadMask()
    {
        double h = TvDetailsReadHost.ActualHeight;
        if (h <= 0) return;
        var sv = TvDetailsScroll;
        bool more = _tvReadMore ? sv.ScrollableHeight - sv.VerticalOffset > 1 : TvDetailsMore.Visibility == Visibility.Visible && TvDetailsScrollContent.ActualHeight > h + 2;
        // v1.74.1 no top / bottom text fades (at rest the preview is whole lines that end cleanly; in Read more the clip is plain and the
        // indicator shows there is more). 1.29–1.74 built a new OpacityMask brush on every scroll change, and a masked scroll view
        // re-renders the whole text through an off-screen layer on every frame of a scroll.
        if (sv.OpacityMask is not null) sv.OpacityMask = null;
        _ = more;
        // The thin indicator: only while Read more has more than fits.
        bool bar = _tvReadMore && sv.ScrollableHeight > 1;
        TvDetailsScrollBar.Visibility = bar ? Visibility.Visible : Visibility.Collapsed;
        if (!bar) return;
        double track = Math.Max(1, TvDetailsScrollBar.ActualHeight > 0 ? TvDetailsScrollBar.ActualHeight : h - 14);
        double thumb = Math.Max(36, track * sv.ViewportHeight / Math.Max(1, sv.ExtentHeight));
        if (Math.Abs(TvDetailsScrollThumb.Height - thumb) > 0.5) TvDetailsScrollThumb.Height = thumb; // v1.74.1 no layout per scroll frame
        TvDetailsScrollThumbShift.Y = (track - thumb) * (sv.VerticalOffset / sv.ScrollableHeight);
    }

    // A short glide for D-pad / arrow-key scrolling of the synopsis (the stick scrolls continuously by itself).
    private double _tvScrollFrom, _tvScrollTo;
    private long _tvScrollStart;
    private int _tvScrollMs;
    private bool _tvScrollHooked;

    /// <summary>v1.74.1 Up / Down (and hold repeats) in Read more: the frame-clock follower shared with Discover / Want to read Details.
    /// 1.29–1.74 restarted a 150 ms ease on every repeat (120 ms apart), so a held button moved in uneven surges.</summary>
    private void ScrollTvSynopsis(double delta)
    {
        if (_tvScrollHooked) { CompositionTarget.Rendering -= OnTvScrollFrame; _tvScrollHooked = false; }
        SynUse(TvDetailsScroll, () => _tvReadMore && TvDetailsOpen);
        SynNudgeView(delta);
    }

    /// <summary>Where Read more's synopsis is heading (the follower's target while it moves).</summary>
    private double TvSynopsisHeading => _tvScrollHooked ? _tvScrollTo : _synClock?.Running == true && ReferenceEquals(_synView, TvDetailsScroll) ? _synTarget : TvDetailsScroll.VerticalOffset;

    private void ScrollTvSynopsisTo(double target)
    {
        target = Math.Clamp(target, 0, Math.Max(0, TvDetailsScroll.ScrollableHeight));
        if (ReferenceEquals(_synView, TvDetailsScroll)) SynStop(); // v1.74.1 one mover at a time
        _tvScrollMs = Motion.Duration(TvMotion, 150);
        if (_tvScrollMs == 0) { if (_tvScrollHooked) { CompositionTarget.Rendering -= OnTvScrollFrame; _tvScrollHooked = false; } TvDetailsScroll.ScrollToVerticalOffset(target); return; }
        _tvScrollFrom = TvDetailsScroll.VerticalOffset;
        _tvScrollTo = target;
        _tvScrollStart = Environment.TickCount64;
        if (!_tvScrollHooked) { CompositionTarget.Rendering += OnTvScrollFrame; _tvScrollHooked = true; }
    }

    private void OnTvScrollFrame(object? sender, EventArgs e)
    {
        double t = Math.Clamp((Environment.TickCount64 - _tvScrollStart) / (double)Math.Max(1, _tvScrollMs), 0, 1);
        double k = 1 - Math.Pow(1 - t, 3);
        TvDetailsScroll.ScrollToVerticalOffset(_tvScrollFrom + (_tvScrollTo - _tvScrollFrom) * k);
        if (t >= 1 || !TvDetailsOpen) { CompositionTarget.Rendering -= OnTvScrollFrame; _tvScrollHooked = false; }
    }

    // ---------- Filmstrip ----------

    /// <summary>One frame of the filmstrip (opens the shared viewer at its index, in its source); the picture loads when it comes near view.</summary>
    public sealed class TvShot(ImageSource? image, string name, int index, bool personal, string label) : ObservableObject
    {
        private ImageSource? _image = image;
        public ImageSource? Image { get => _image; set => Set(ref _image, value); }
        public string Name { get; } = name;
        public int Index { get; } = index;
        public bool Personal { get; } = personal;
        public string Label { get; } = label;
        public bool HasLabel => Label.Length > 0;
        internal bool Requested;
        /// <summary>v1.54 a My Artwork picture (its pool file and item): never cached with the screenshots; A opens its actions.</summary>
        internal string? ArtPath;
        internal Guid ArtItem;
        /// <summary>v1.62 the saved quarter turn of this My Artwork picture (the wallpaper's own framing), applied on decode.</summary>
        internal int ArtTurn;
        /// <summary>v1.49 the picture is VNDB's small thumbnail (about 136 px), standing in until the full screenshot is on this PC.</summary>
        internal bool Standin;
        private bool _isCurrent;
        /// <summary>v1.32 Gallery View: the thumbnail shown large (an accent bar; focus is the ring).</summary>
        public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    }

    private int TvStripVisible => PosterStrip.Visible(Math.Max(FrameW, TvDetailsStripClip.ActualWidth - StripLeft - 40), FramePitch, FrameW);

    /// <summary>
    /// Every screenshot of one source as a frame (placeholders at once, so nothing jumps); pictures load for the frames in and
    /// near view. VNDB: the cached full image or thumbnail (downloaded if needed, the content filter already applied); mine: the
    /// files on this PC. A plain sentence when a source is empty.
    /// </summary>
    private void LoadTvShots(EntryViewModel vm, ShotSource source)
    {
        if (source == ShotSource.Art) { LoadTvArtFrames(vm); return; } // v1.54 the third tab
        ++_tvShotsVersion;
        bool mine = source == ShotSource.Mine;
        var gallery = vm.Gallery.ToList();
        var personal = vm.Personal.ToList();
        int total = mine ? personal.Count : gallery.Count;
        string where = mine ? "My screenshots" : "VNDB";
        TvDetailsNoShots.Visibility = total > 0 ? Visibility.Collapsed : Visibility.Visible;
        TvDetailsNoShots.Text = mine
            ? vm.IsSteam ? "No screenshots of your own yet. Screenshots you take in the game (Steam's F12 or VN Library's capture key) appear here."
                         : "No screenshots of your own yet. Press the capture key in the game (Settings → Screenshots) and they appear here."
            : vm.HasVndb ? "No VNDB screenshots for this edition (or all are hidden by the content filter)." : "No VNDB screenshots: this edition isn't linked to VNDB.";
        TvDetailsStripClip.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        _tvFrames = Enumerable.Range(0, total).Select(i => new TvShot(null, mine ? $"My screenshot {i + 1} of {total}" : $"Screenshot {i + 1} of {total} from VNDB", i, mine,
            mine ? (personal[i].FromSteam ? "Steam" : "VN Library") : "")).ToList();
        // v1.38.1 pictures decoded before (an earlier open, or ahead while the game had focus) are there on the first frame
        int cachedFrames = 0;
        foreach (var fr in _tvFrames)
            if (CachedDetailsThumb(vm.Id, mine, fr.Index) is { } have) { fr.Image = have; fr.Requested = true; cachedFrames++; }
        if (cachedFrames > 0) TouchDetailsPics(vm.Id);
        TvDetailsShots.ItemsSource = _tvFrames;
        // v1.33 Gallery View: each source comes back to its own last picture while this title's Details stays open
        int startAt = _tvGallery && total > 0 && _galPos.TryGetValue(source, out var kept) ? Math.Clamp(kept, 0, total - 1) : 0;
        _tvStripStart = 0;
        _tvStripFocus = startAt;
        TvDetailsShots.BeginAnimation(Canvas.LeftProperty, null);
        Canvas.SetLeft(TvDetailsShots, StripLeft);
        UpdateTvStripCount();
        if (_tvGallery) { _galIndex = -1; TvGalleryPreview.Source = null; SelectTvGalleryShot(startAt, total == 0 ? TvDetailsNoShots.Text : null); } // v1.32 (v1.34: never the other source's picture)
        if (total == 0) return;
        Dispatcher.BeginInvoke(() => FollowTvStrip(startAt, animate: false), DispatcherPriority.Loaded);
        Log.Info($"TV Mode: details filmstrip for '{vm}': {where}, {total} frame(s){(cachedFrames > 0 ? $", {cachedFrames} already decoded" : "")}");
    }

    private void UpdateTvStripCount()
    {
        int n = _tvFrames.Count;
        bool focused = PadNavigator.FocusOf(this) is FrameworkElement { DataContext: TvShot } && TvDetailsShots.IsKeyboardFocusWithin;
        _ = focused; // v1.30: plain metadata for the active source (the frame ring shows which picture has focus)
        TvDetailsShotsCount.Text = n == 0 ? "" : n == 1 ? "1 picture" : $"{n} pictures";
    }

    /// <summary>Keep frame <paramref name="index"/> in view (the strip glides one frame at a time at the edges); frames out of view take no focus.</summary>
    private void FollowTvStrip(int index, bool animate = true)
    {
        int n = _tvFrames.Count;
        if (n == 0) return;
        int vis = TvStripVisible;
        int start = PosterStrip.Follow(_tvStripStart, index, vis, n);
        double to = StripLeft - start * FramePitch;
        double now = Canvas.GetLeft(TvDetailsShots); if (double.IsNaN(now)) now = StripLeft;
        bool moved = start != _tvStripStart || Math.Abs(now - to) > 0.5 && !TvDetailsShots.HasAnimatedProperties;
        _tvStripStart = start;
        if (moved)
        {
            int ms = animate ? Motion.StripGlide(TvMotion) : 0;
            if (ms == 0) { TvDetailsShots.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(TvDetailsShots, to); }
            else TvDetailsShots.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
        }
        for (int i = 0; i < n; i++)
            if (TvFrameButton(i) is { } b) b.Focusable = i >= start && i < start + vis;
        EnsureTvFrames(start - 1, start + vis + 2);
    }

    private FrameworkElement? TvFrameButton(int index)
    {
        if (index < 0 || index >= _tvFrames.Count) return null;
        if (TvDetailsShots.ItemContainerGenerator.ContainerFromIndex(index) is not DependencyObject c) return null;
        return Find(c);
        static FrameworkElement? Find(DependencyObject d)
        {
            for (int k = 0; k < VisualTreeHelper.GetChildrenCount(d); k++)
            {
                var ch = VisualTreeHelper.GetChild(d, k);
                if (ch is Button { Tag: "dshot" } b) return b;
                if (Find(ch) is { } f) return f;
            }
            return null;
        }
    }

    private bool FocusTvFrame(int index)
    {
        int n = _tvFrames.Count;
        if (n == 0) return false;
        index = Math.Clamp(index, 0, n - 1);
        _tvStripFocus = index;
        FollowTvStrip(index);
        TvDetailsShots.UpdateLayout();
        if (TvFrameButton(index) is not { } b) return false;
        b.Focusable = true;
        PadNavigator.SetFocus(b);
        UpdateTvStripCount();
        if (_tvGallery) SelectTvGalleryShot(index); // v1.32 the large preview follows
        QueueTvHints();
        return true;
    }

    /// <summary>Decode the pictures of frames <paramref name="from"/>..<paramref name="to"/> that haven't been asked for yet.</summary>
    private void EnsureTvFrames(int from, int to)
    {
        if (TvDetails.DataContext is not EntryViewModel vm) return;
        var want = new List<TvShot>();
        for (int i = Math.Max(0, from); i <= Math.Min(_tvFrames.Count - 1, to); i++)
            if (!_tvFrames[i].Requested) { _tvFrames[i].Requested = true; want.Add(_tvFrames[i]); }
        if (want.Count == 0) return;
        int v = _tvShotsVersion;
        var gallery = vm.Gallery.ToList();
        var personal = vm.Personal.ToList();
        var shots = S.Screenshots;
        int cell = TvDevicePixels(FrameW, 240, 1280); // v1.49 the cell's own pixels: decoded no wider than the file (never enlarged by the decoder)
        Task.Run(async () =>
        {
            var pics = new List<(TvShot Frame, BitmapSource? Bmp, bool Standin)>();
            foreach (var f in want)
            {
                if (v != _tvShotsVersion) break;
                BitmapSource? b = null;
                bool standin = false;
                try
                {
                    if (f.ArtPath is { } ap) b = Art.LoadTurned(ap, cell, f.ArtTurn); // v1.54 My Artwork (v1.62 in its saved orientation)
                    else if (f.Personal) { if (f.Index < personal.Count && System.IO.File.Exists(personal[f.Index].Path)) b = Art.LoadUpTo(personal[f.Index].Path, cell); }
                    else if (f.Index < gallery.Count)
                    {
                        var g = gallery[f.Index];
                        string? p = shots.TryGet(g.Url);
                        // VNDB's thumbnail only stands in (the strip stays light: no full download for the strip itself); the cell
                        // gets the full screenshot once it is on this PC (shown large, or an earlier visit)
                        if (p is null && g.Thumbnail is { } tu) { p = shots.TryGet(tu) ?? await shots.GetAsync(tu); standin = p is not null; }
                        if (p is not null && System.IO.File.Exists(p)) b = Art.LoadUpTo(p, cell);
                    }
                }
                catch (Exception ex) { Log.Warn($"Details frame {f.Index + 1} failed: {ex.Message}"); }
                pics.Add((f, b, standin));
            }
            return pics;
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            foreach (var (f, b, standin) in t.Result) if (!standin && f.ArtPath is null) KeepDetailsThumb(vm.Id, f.Personal, f.Index, b); // v1.38.1 for the next open (v1.49 never a stand-in)
            if (v != _tvShotsVersion || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
            AfterTvDetailsSettled(() =>
            {
                if (v != _tvShotsVersion) return;
                foreach (var (f, b, standin) in t.Result) { f.Image = b; f.Standin = standin && b is not null; }
                int missing = t.Result.Count(r => r.Bmp is null);
                if (missing > 0) Log.Info($"TV Mode: {missing} of {t.Result.Count} filmstrip pictures unavailable (offline or missing files)");
            });
            // v1.71 a VNDB thumbnail stand-in is tiny (136x77 for Sakura no Uta) and was only replaced once that frame was shown large, so
            // later cells looked soft beside the first: the full screenshots of these cells are fetched now (one at a time, in the
            // background) and each cell is decoded at its own size
            var soft = t.Result.Where(r => r.Standin && r.Frame.ArtPath is null && !r.Frame.Personal && r.Frame.Index < gallery.Count).Select(r => r.Frame).ToList();
            if (soft.Count > 0) _ = UpgradeTvStandins(vm, soft, gallery, cell, v);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async Task UpgradeTvStandins(EntryViewModel vm, List<TvShot> frames, List<VndbImage> gallery, int cell, int v)
    {
        var shots = S.Screenshots;
        int done = 0;
        foreach (var f in frames)
        {
            if (v != _tvShotsVersion || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
            var g = gallery[f.Index];
            var bmp = await Task.Run(async () =>
            {
                try { var p = shots.TryGet(g.Url) ?? await shots.GetAsync(g.Url); return p is not null && System.IO.File.Exists(p) ? Art.LoadUpTo(p, cell) : null; }
                catch (Exception ex) { Log.Warn($"Details frame {f.Index + 1}: full screenshot for the strip failed: {ex.Message}"); return null; }
            });
            if (bmp is null || v != _tvShotsVersion || !ReferenceEquals(TvDetails.DataContext, vm)) continue;
            if (!f.Standin && f.Image is BitmapSource cur && cur.PixelWidth >= bmp.PixelWidth) continue; // already upgraded (shown large)
            f.Image = bmp; f.Standin = false; KeepDetailsThumb(vm.Id, false, f.Index, bmp);
            done++;
        }
        if (done > 0) Log.Info($"TV Mode: {done} filmstrip cell(s) upgraded from VNDB thumbnails to the full screenshots (cell {cell} px)");
    }

    private void TvDetailsShot_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TvShot shot || TvDetails.DataContext is not EntryViewModel vm) return;
        _tvStripFocus = shot.Index;
        if (shot.ArtPath is not null) { OpenTvArtViewer(vm, shot.Index, sender as IInputElement); return; } // v1.56 My Artwork: the full-screen viewer (≡ / X: its actions)
        _tvViewerFromStrip = shot.Personal;
        OpenTvViewer(vm, shot.Index, shot.Personal, sender as IInputElement);
    }

    /// <summary>The viewer was opened from the filmstrip (with its source): closing it focuses the frame it showed last.</summary>
    private bool? _tvViewerFromStrip;

    /// <summary>Viewer closed in TV Details: back on the exact frame (the one shown last) of the same source.</summary>
    private bool ReturnFromViewerToStrip(int viewerIndex)
    {
        if (_tvViewerFromStrip is not bool personal || !TvDetailsOpen) return false;
        _tvViewerFromStrip = null;
        if ((_tvShotSource == ShotSource.Mine) != personal) return false;
        return FocusTvFrame(viewerIndex);
    }

    // ---------- D-pad ----------

    /// <summary>
    /// v1.29 Details focus order: Play / Read more, then Status / Note / Close, then the source tabs, then the filmstrip. Up / Down
    /// move between these rows (each remembers its last control); Left / Right move along a row (the filmstrip glides). Read more:
    /// Up / Down scroll the synopsis (then Show thumbnail when a save is listed).
    /// </summary>
    private FrameworkElement? TvDetailsNavMove(FrameworkElement f, NavCommand cmd)
    {
        if (_tvReadMore)
        {
            double step = TvDetailsDescription.LineHeight * 3;
            if (cmd == NavCommand.Up)
            {
                if (ReferenceEquals(f, TvSaveThumbButton)) { PadNavigator.SetFocus(TvDetailsAbout); ScrollTvSynopsis(-step); return TvDetailsAbout; }
                ScrollTvSynopsis(-step);
            }
            else if (cmd == NavCommand.Down)
            {
                bool atEnd = TvDetailsScroll.ScrollableHeight - TvSynopsisHeading < 2; // v1.74.1 the follower's target too
                if (atEnd && TvSaveThumbButton.IsVisible && !ReferenceEquals(f, TvSaveThumbButton)) { PadNavigator.SetFocus(TvSaveThumbButton); TvDetailsReveal(TvSaveThumbButton); return TvSaveThumbButton; }
                ScrollTvSynopsis(step);
            }
            return null;
        }
        // v1.38.2 Series is back in the action row (as in v1.38.0): it moves like Play and Read more, no special case
        if (_tvGallery) return TvGalleryNavMove(f, cmd); // v1.32 two columns: actions on the left, source tabs and thumbnails on the right
        var rows = new List<List<FrameworkElement>>
        {
            PadNavigator.Collect(TvDetailsActions, null).Where(b => b.IsVisible).ToList(),
            PadNavigator.Collect(TvDetailsMinor, null).Where(b => b.IsVisible).ToList(),
            TvShotTabs(),
        };
        bool inStrip = f.DataContext is TvShot && TvDetailsShots.IsAncestorOf(f);
        int row = inStrip ? 3 : rows.FindIndex(r => r.Contains(f));
        if (row < 0) { PadNavigator.SetFocus(TvDetailsPlay); return TvDetailsPlay; }
        FrameworkElement? target = null;
        switch (cmd)
        {
            case NavCommand.Left or NavCommand.Right when inStrip:
                int i = f.DataContext is TvShot ts ? ts.Index : _tvStripFocus;
                int next = i + (cmd == NavCommand.Right ? 1 : -1);
                if (next >= 0 && next < _tvFrames.Count) FocusTvFrame(next);
                return null;
            case NavCommand.Left or NavCommand.Right:
                var r0 = rows[row];
                int k = r0.IndexOf(f) + (cmd == NavCommand.Right ? 1 : -1);
                if (k >= 0 && k < r0.Count) target = r0[k];
                break;
            // v1.55 Play / Read more / Series wrap onto lines: Up / Down first move between the row's rendered lines
            case NavCommand.Up or NavCommand.Down when row <= 1 && WrapLineMove(rows[row], f, cmd == NavCommand.Up ? -1 : 1) is { } line:
                target = line;
                break;
            case NavCommand.Down:
                if (row == 0) target = Remembered(_tvDetailsLastMinor, rows[1]) ?? CheckedTab();
                else if (row == 1) target = CheckedTab();
                else if (row == 2) { if (_tvFrames.Count > 0) { FocusTvFrame(_tvStripFocus); return null; } }
                if (row == 0) _tvDetailsLastAction = f;
                if (row == 1) _tvDetailsLastMinor = f;
                break;
            case NavCommand.Up:
                if (row == 3) target = CheckedTab();
                else if (row == 2) target = Remembered(_tvDetailsLastMinor, rows[1]) ?? Remembered(_tvDetailsLastAction, rows[0]);
                else if (row == 1) { _tvDetailsLastMinor = f; target = Remembered(_tvDetailsLastAction, rows[0]); }
                break;
        }
        if (target is null) return null;
        PadNavigator.SetFocus(target);
        UpdateTvStripCount();
        QueueTvHints();
        return target;

        FrameworkElement? CheckedTab() => CheckedShotTab();
        static FrameworkElement? Remembered(FrameworkElement? last, List<FrameworkElement> row) => last is not null && row.Contains(last) ? last : row.FirstOrDefault();
    }

    /// <summary>A control inside the synopsis scroll shown whole (room for its ring); a filmstrip frame brought into view.</summary>
    private void TvDetailsReveal(FrameworkElement el)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!el.IsVisible) return;
            if (el.DataContext is TvShot s && TvDetailsShots.IsAncestorOf(el)) { FollowTvStrip(s.Index); return; }
            if (!TvDetailsScroll.IsAncestorOf(el)) return;
            double top, bottom;
            try
            {
                top = el.TransformToAncestor(TvDetailsScrollContent).Transform(new Point()).Y + TvDetailsScrollContent.Margin.Top;
                bottom = top + el.ActualHeight;
            }
            catch (InvalidOperationException) { return; }
            double target = ScrollLogic.RevealOffset(TvDetailsScroll.VerticalOffset, TvDetailsScroll.ViewportHeight, TvDetailsScroll.ScrollableHeight, top, bottom, TvRevealPad, false);
            if (Math.Abs(target - TvDetailsScroll.VerticalOffset) > 0.5) ScrollTvSynopsisTo(target);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The footer hints for Details (what A, B, X and the stick do on the focused control).</summary>
    private void AddTvDetailsHints(FrameworkElement? f, bool pad, Action<string, string, string, Action> add)
    {
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        if (_tvReadMore)
        {
            if (ReferenceEquals(f, TvSaveThumbButton)) add("A", "Enter", TvSaveThumbButtonText.Text, Cmd(NavCommand.Accept));
            if (TvDetailsScroll.ScrollableHeight > 1) add(pad ? "RS" : "", "↑/↓", "Scroll", () => { });
            add("B", "Esc", "Close synopsis", Cmd(NavCommand.Back));
            return;
        }
        if (V5LibOn) { V5LibHints(f, add); return; } // v1.75 the shared layout's footer
        bool canRead = TvSynopsisAvailable; // v1.32 Y: the full Synopsis
        string? a = (f?.Tag as string) switch
        {
            "dplay" => "Play", "dclose" => "Close details", "dmore" => "Read more", "dshot" => (f?.DataContext as TvShot)?.ArtPath is not null ? "Picture actions" : _tvGallery ? "Fullscreen" : "View screenshot", "dstatus" => "Set status",
            "dnote" => (TvDetails.DataContext as EntryViewModel)?.NoteActionText ?? "Note",
            "dtabv" => TvShotTabVndb.IsChecked == true ? null : "Show official screenshots",
            "dtabm" => TvShotTabMine.IsChecked == true ? null : "Show my screenshots",
            "dtaba" => TvMyArtTab.IsChecked == true ? null : "Show My Artwork",
            "ddseries" => "Open series", // v1.38.1
            _ => null,
        };
        if (a is not null) add("A", "Enter", a, Cmd(NavCommand.Accept));
        if (f?.Tag is "dshot" && _tvFrames.Count > 1) add("", "←/→", _tvGallery ? "Browse screenshots" : "Browse", () => { });
        if (canRead && f?.Tag is not "dmore") add("Y", "I", "Read more", Cmd(NavCommand.Details));
        add("X", "Menu", f?.Tag is "dshot" ? "Picture actions" : "Game menu", Cmd(NavCommand.Menu));
        add("B", "Esc", "Back", Cmd(NavCommand.Back));
    }
}
