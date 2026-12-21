using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using VNLibrary.Controls;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.58 Minimal: an optional interface of the Library's Wallpaper view on both shelves (the CLANNAD mockup). At rest the artwork
/// fills the screen; the title, one metadata line and small Details / Play buttons sit bottom-left over a local gradient; the top
/// of the screen and the bottom edge stay clear (no header, toolbar or hints bar). Up (D-pad / arrow key) opens a compact Browse
/// menu (the existing TV sheet): the shelf switch and every top-level destination, each opened through its existing route and
/// view. Mouse users get a Browse button when the pointer nears the top edge.
///
/// Focus: "the artwork" is the selected poster of the existing Wallpaper strip; the strip shows while browsing (Left / Right) and
/// recedes when idle. Down or A from the artwork goes to the action buttons (A never launches from a poster); Left / Right move
/// between those buttons; Up / B return to the artwork. B on the artwork leaves Minimal for the ordinary Wallpaper view with the same
/// title selected. A destination opened from Browse comes back here when B would otherwise leave that page for the header.
/// </summary>
public partial class MainWindow
{
    private const string MinimalView = "Minimal";

    /// <summary>The Library shows the Minimal interface now (its page and view, nothing full-screen over it).</summary>
    private bool MinOn => _tv && WallPage == "Library" && PageView("Library") == MinimalView;

    /// <summary>Minimal is on and owns the screen (no Details, Settings, Profile… over it; a sheet keeps the chrome hidden).</summary>
    private bool MinChrome => MinOn && !TvDetailsOpen && !TvSettingsOpen && !TvControllerOpen && !ProfileOpen && !GsDetailsOpen && !SeriesOpen && !TvVsOpen && !TvDdOpen
        && !GameMenuOpen && !ShuffleOpen && ViewerOverlay.Visibility != Visibility.Visible && !TvWelcomeOpen;

    private Border? _minShade;
    private StackPanel? _minBlock, _minButtons;
    private TextBlock? _minTitle, _minLine;
    private Button? _minDetails, _minPlay, _minBrowseTarget;
    private DispatcherTimer? _minRecede, _minTargetTimer;
    private bool _minStripShown, _minChromeApplied;
    /// <summary>v1.58.1 Minimal is under a full-screen page (Details, Game Details, Settings, My Profile, Series): the page above has
    /// the header (crumb) and footer (hints) back, but the Library parts that Minimal hides (filter bar, strip, caption lane) stay
    /// hidden, so closing that page never shows the regular Library for a few frames.</summary>
    private bool _minCovered;
    /// <summary>v1.58.1 a page over Minimal is closing (its exit animation runs): header and footer are already hidden again.</summary>
    private bool _minLeaving;
    /// <summary>v1.58.1 Browse › Titles: the compact poster carousel is open (Left / Right choose, A / B close it on that title).</summary>
    private bool _minTitles;
    /// <summary>A destination was opened from Browse: B at that page's top level returns to Minimal (shelf it was opened on).</summary>
    private bool _minTrip;
    /// <summary>Repeated A guard: while A keeps being pressed after it was used on a poster, no Play reached by those presses launches.</summary>
    private long _minGuardUntil;

    private void EnsureMinimal()
    {
        if (_minBlock is not null) return;
        EnsureWallHost();
        // a soft local gradient behind the text only: bottom-left, fading out well before the centre (the rest of the art untouched)
        _minShade = new Border
        {
            IsHitTestVisible = false, Visibility = Visibility.Collapsed, Name = "MinShade",
            Background = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0xB4, 0x0A, 0x07, 0x09), 0), new(Color.FromArgb(0x7A, 0x0A, 0x07, 0x09), 0.35), new(Color.FromArgb(0x28, 0x0A, 0x07, 0x09), 0.7), new(Color.FromArgb(0x00, 0x0A, 0x07, 0x09), 1),
            }) { Center = new Point(0, 1), GradientOrigin = new Point(0, 1), RadiusX = 0.62, RadiusY = 0.78 },
        };
        AutomationProperties.SetName(_minShade, "Minimal text gradient");
        Grid.SetRowSpan(_minShade, 3);
        TvScaled.Children.Insert(0, _minShade);

        _minTitle = new TextBlock
        {
            FontFamily = (FontFamily)FindResource("SerifDisplayFont"), FontWeight = FontWeights.SemiBold, FontSize = 62, LineHeight = 70, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, MaxHeight = 140, MaxWidth = 1300, Foreground = Brushes.White, Name = "MinTitle",
        };
        AutomationProperties.SetName(_minTitle, "Minimal title");
        _minLine = new TextBlock { FontSize = 27, Margin = new Thickness(2, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 1300, Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xE8, 0xE2)) };
        AutomationProperties.SetName(_minLine, "Minimal metadata");
        var text = new StackPanel { Children = { _minTitle, _minLine } };
        text.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 0, Opacity = 0.8, Color = Color.FromRgb(0x08, 0x05, 0x06) };
        _minDetails = MinActionButton("Details", "", "mindetails", "Minimal Details", () => MinDetails(_minDetails!, "Minimal Details button"));
        _minPlay = MinActionButton("Play", "", "minplay", "Minimal Play", () => MinPlay("Play button"));
        _minButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 0), Children = { _minDetails, _minPlay } };
        AutomationProperties.SetName(_minButtons, "Minimal actions");
        // v1.58.1 no automatic hint row here any more: the controls are explained inside Browse
        _minBlock = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 54), Visibility = Visibility.Collapsed, Children = { text, _minButtons } };
        AutomationProperties.SetName(_minBlock, "Minimal interface"); _minBlock.Name = "MinBlock";
        _wallHost!.Children.Add(_minBlock);
        _minBlock.SizeChanged += (_, _) => PlaceMinStrip();

        // mouse: a Browse target near the top edge (the top stays clear otherwise)
        _minBrowseTarget = WallBarButton("Browse", "", "minbrowse", b => OpenMinBrowse(b, "Browse button"), "Minimal Browse");
        _minBrowseTarget.VerticalAlignment = VerticalAlignment.Top; _minBrowseTarget.HorizontalAlignment = HorizontalAlignment.Left;
        _minBrowseTarget.Margin = new Thickness(72, 34, 0, 0); _minBrowseTarget.Visibility = Visibility.Collapsed;
        Grid.SetRowSpan(_minBrowseTarget, 3); Panel.SetZIndex(_minBrowseTarget, 150);
        TvScaled.Children.Add(_minBrowseTarget);
        TvRoot.MouseMove += (_, e) => { if (MinChrome && !TvSheetOpen) MinPointer(e.GetPosition(TvScaled), "mouse"); };
        TvRoot.MouseLeave += (_, _) => { if (_minBrowseTarget.IsVisible && !_minBrowseTarget.IsMouseOver) HideMinTarget(); };
        // v1.58.1 Settings closes from several routes: whichever closes it, Minimal is whole before the next frame
        TvSettingsPage.IsVisibleChanged += (_, e) => { if (e.NewValue is false) MinCoverClosed("Settings"); };
    }

    private Button MinActionButton(string text, string glyph, string tag, string name, Action run)
    {
        var b = WallBarButton(text, glyph, tag, _ => run(), name);
        b.Height = 56; b.FontSize = 24; b.Padding = new Thickness(22, 0, 26, 0); b.Margin = new Thickness(0, 0, 16, 0);
        // v1.58.1 readable from the couch: the focused action is filled (light, dark text) on top of the ring, the other stays glass
        var onBg = new SolidColorBrush(Color.FromRgb(0xF6, 0xEF, 0xEA)); var onFg = new SolidColorBrush(Color.FromRgb(0x17, 0x11, 0x13));
        b.GotKeyboardFocus += (_, _) => { b.Background = onBg; b.Foreground = onFg; };
        b.LostKeyboardFocus += (_, _) => { b.ClearValue(BackgroundProperty); b.ClearValue(ForegroundProperty); };
        return b;
    }

    /// <summary>v1.58.1 a full-screen page over Minimal starts to close: the header (Details' crumb row) and the footer go before the
    /// first frame of the exit animation, so the regular Library chrome never shows under it.</summary>
    private void MinCoverLeaving(string what)
    {
        if (!_minCovered || !MinOn) return;
        _minLeaving = true;
        TvHeader.Visibility = Visibility.Hidden;
        TvFooter.Visibility = Visibility.Collapsed;
        TvFilterBar.Visibility = Visibility.Collapsed;
        Log.Info($"TV Minimal: {what} closing; header and footer hidden before its exit animation");
    }

    /// <summary>v1.58.1 a page over Minimal has closed: Minimal's chrome is applied now, in the same pass (no frame of the Library).</summary>
    private void MinCoverClosed(string what)
    {
        if (!MinOn || !(_minCovered || _minChromeApplied)) return;
        if (_minCovered) MinCoverLeaving(what);
        SyncMinimalChrome();
        if (_minChromeApplied) TvFooter.Visibility = Visibility.Collapsed;
    }

    /// <summary>v1.58.1 back from Details / Game Details opened here: focus on Minimal's Details button (the same title stays selected).</summary>
    private bool MinRestoreDetailsFocus(string how)
    {
        if (!MinChrome || _minDetails is null) return false;
        SyncMinimalChrome();
        if (!_minChromeApplied) return false;
        TvRoot.UpdateLayout();
        PadNavigator.SetFocus(_minDetails);
        Log.Info($"TV Minimal: {how}; focus back on Minimal Details ('{WallTitleOf(WallSelectedData)}')");
        QueueTvHints();
        return true;
    }

    /// <summary>Called by RefreshWall and on every hints pass: the chrome around Minimal (header, toolbar, footer, gradient, strip).</summary>
    private void SyncMinimalChrome()
    {
        bool wall = _wallHost is { Visibility: Visibility.Visible } && _wallItems.Count > 0;
        bool on = MinChrome && wall;
        if (on) EnsureMinimal();
        if (_minBlock is null) { WallDrop(); return; }
        // v1.58.1 covered: Minimal stays Minimal under a full-screen page (it used to restore the Library chrome underneath, which
        // then showed for the length of the page's exit animation: the flash after Details)
        bool covered = !on && wall && MinOn && (_minChromeApplied || _minCovered);
        if (covered)
        {
            if (!_minCovered) Log.Info("TV Minimal: covered by a full-screen page (the Library chrome stays hidden under it)");
            _minCovered = true;
            _minChromeApplied = false;
            if (_minTitles) CloseMinTitles("covered", refocus: false);
            TvHeader.Visibility = _minLeaving ? Visibility.Hidden : Visibility.Visible; // the page above uses it (Details' crumb)
            TvFilterBar.Visibility = Visibility.Collapsed;
            _minShade!.Visibility = Visibility.Visible;
            _minBlock.Visibility = Visibility.Visible;
            _wallShade!.Visibility = Visibility.Collapsed;
            _wallCapLane!.Visibility = Visibility.Collapsed;
            _wallBody!.RowDefinitions[1].Height = new GridLength(0);
            _minRecede?.Stop();
            _wallClip!.BeginAnimation(OpacityProperty, null); _wallClip.Opacity = 0; _wallClip.IsHitTestVisible = false; _minStripShown = false;
            WallDrop();
            return;
        }
        bool wasCovered = _minCovered;
        _minCovered = false; _minLeaving = false;
        bool changed = on != _minChromeApplied;
        if (!on && !changed && !wasCovered) { WallDrop(); return; }
        _minChromeApplied = on;
        if (on)
        {
            // idempotent: RefreshWall / UpdateTvEmptyStates show the page chrome again on every pass
            TvHeader.Visibility = Visibility.Hidden; // keeps the layout (no reflow of the page) and is not focusable
            TvFilterBar.Visibility = Visibility.Collapsed;
            TvFooter.Visibility = Visibility.Collapsed;
            _minShade!.Visibility = Visibility.Visible;
            _minBlock.Visibility = Visibility.Visible;
            _wallShade!.Visibility = Visibility.Collapsed;
            _wallCapLane!.Visibility = Visibility.Collapsed;
            _wallBody!.RowDefinitions[1].Height = new GridLength(0);
            UpdateMinCaption();
            WallDrop();
            if (!changed) return;
            PlaceMinStrip();
            if (wasCovered) { Log.Info($"TV Minimal: uncovered ('{WallTitleOf(WallSelectedData)}'), still Minimal"); return; }
            _minStripShown = true; ShowMinStrip(false, "entered");
            Log.Info($"TV Minimal: on ({WallShelfKey}, '{WallTitleOf(WallSelectedData)}'); header, toolbar and footer hidden");
            return;
        }
        if (_minTitles) CloseMinTitles("Minimal off", refocus: false);
        TvHeader.Visibility = Visibility.Visible;
        if (TvFooter.Visibility == Visibility.Collapsed) TvFooter.Visibility = ControlGuide || HintsNeeded ? Visibility.Visible : Visibility.Hidden; // v1.61.2
        if (_tvPage == LibraryPage.Library && !TvCollectionsOpen && !DiscoverOpen && !GsPageShown && (_vm.Entries.Count > 0 || GamesActive) && !MutedBarHidden) TvFilterBar.Visibility = Visibility.Visible;
        _minShade!.Visibility = Visibility.Collapsed;
        _minBlock.Visibility = Visibility.Collapsed;
        _wallShade!.Visibility = WallOn && _wallItems.Count > 0 && _wallHost is { Visibility: Visibility.Visible } ? Visibility.Visible : Visibility.Collapsed;
        _wallCapLane!.Visibility = Visibility.Visible;
        _wallBody!.RowDefinitions[1].Height = new GridLength(WallCapH);
        HideMinTarget();
        _minRecede?.Stop();
        _wallClip!.BeginAnimation(OpacityProperty, null); _wallClip.Opacity = 1; _wallClip.IsHitTestVisible = true; _minStripShown = false;
        _wallBody.Margin = new Thickness(0, 0, 0, 4);
        WallDrop();
        Log.Info("TV Minimal: off");
    }

    /// <summary>
    /// v1.58.1 the ordinary Wallpaper view has no hints bar (its shortcuts still work); the poster row and the selected title's caption
    /// move down together into the footer row it leaves, so more of the wallpaper shows. A render offset, not a layout change: nothing
    /// reflows when a sheet or Details brings the footer back for its own hints. Minimal and every other page: no offset.
    /// </summary>
    private void WallDrop()
    {
        if (_wallBody is null) return;
        double y = _wallHost is { Visibility: Visibility.Visible } && WallPage is not null && !_minChromeApplied && !_minCovered && !MinOn ? WallDropBy : 0;
        if (_wallBody.RenderTransform is not TranslateTransform t || t.IsFrozen) _wallBody.RenderTransform = t = new TranslateTransform();
        if (Math.Abs(t.Y - y) < 0.5) return;
        t.Y = y;
        Log.Info($"TV Wallpaper view: strip and caption {(y > 0 ? $"{y:0} lower (no hints bar)" : "at the page's bottom")}");
    }

    /// <summary>The footer row is 94 high (6 + 58 + 30); the caption lane's bottom then sits 34 above the screen's edge.</summary>
    private const double WallDropBy = 64;

    /// <summary>The strip sits just above the title block while it shows.</summary>
    private void PlaceMinStrip()
    {
        if (_minBlock is null || _wallBody is null || !_minChromeApplied) return;
        _wallBody.Margin = new Thickness(0, 0, 0, _minBlock.ActualHeight + _minBlock.Margin.Bottom + 6);
    }

    private void UpdateMinCaption()
    {
        if (_minTitle is null) return;
        var vm = WallSelectedData as EntryViewModel;
        _minTitle.Text = vm?.Title ?? "";
        _minLine!.Text = vm is null ? "" : MinMetaLine(vm);
        _minLine.Visibility = _minLine.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool canPlay = vm is not null && !HasNoLaunch(vm.Model);
        if (!canPlay && _minPlay!.IsKeyboardFocusWithin) PadNavigator.SetFocus(_minDetails!);
        _minPlay!.Visibility = canPlay ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_minPlay, vm is null ? "Minimal Play" : $"Minimal Play {vm.Title}");
        StyleMinTitles(); // v1.58.1 the carousel follows the selection
    }

    /// <summary>"On hold · 8 h 16 min · 30 Nov": status, play time and the last time it was played (the mockup's line).</summary>
    internal static string MinMetaLine(EntryViewModel v)
    {
        var parts = new List<string>();
        if (v.HasStatus) parts.Add(v.StatusText);
        if (v.EffectivePlaySeconds is long secs && secs >= 60) // the time played (the play text can be a relative date, which the date below already says)
        {
            long m = secs / 60;
            parts.Add(m >= 60 ? (m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60} min") : $"{m} min");
        }
        if (v.EffectiveLastPlayedUtc is DateTime last)
        {
            var local = last.ToLocalTime();
            parts.Add(local.ToString(local.Year == DateTime.Now.Year ? "d MMM" : "d MMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-GB")));
        }
        if (parts.Count == 0) parts.Add(v.EditionCue ?? "Not played yet");
        return string.Join(" · ", parts);
    }

    // ---------- strip reveal (Browse › Titles only) ----------

    /// <summary>v1.58.1 the poster strip shows only while Browse › Titles is open; Left / Right on the artwork change the title with
    /// the strip hidden (the wallpaper, title and line follow).</summary>
    private void ShowMinStrip(bool show, string why)
    {
        if (_wallClip is null) return;
        if (show == _minStripShown) return;
        _minStripShown = show;
        _wallClip.IsHitTestVisible = show;
        double to = show ? 1 : 0;
        if (Animate) _wallClip.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(show ? 180 : 260)) { EasingFunction = new QuadraticEase() });
        else { _wallClip.BeginAnimation(OpacityProperty, null); _wallClip.Opacity = to; }
        Log.Info($"TV Minimal: strip {(show ? "shown" : "hidden")} ({why})");
    }

    // ---------- Browse › Titles: the compact poster carousel ----------

    private const double MinTitlesSide = 0.8;

    private void OpenMinTitles(string how)
    {
        if (!MinChrome || _wallItems.Count == 0) return;
        _minTitles = true;
        HideMinTarget();
        var sel = _wallItems.ElementAtOrDefault(_wallIndex) ?? _wallItems[0];
        PadNavigator.SetFocus(sel);
        WallFocused(sel, "titles");
        StyleMinTitles();
        PlaceMinStrip();
        ShowMinStrip(true, "Browse › Titles");
        Cue(UiCue.Confirm, "Minimal titles");
        Log.Info($"TV Minimal: Titles carousel opened ({how}) on '{WallTitleOf(sel.DataContext)}'");
        QueueTvHints();
    }

    /// <summary>Back to Minimal on the title the carousel shows now (never a launch).</summary>
    private void CloseMinTitles(string how, bool refocus = true)
    {
        if (!_minTitles) return;
        _minTitles = false;
        foreach (var b in _wallItems) { b.BeginAnimation(OpacityProperty, null); b.ClearValue(OpacityProperty); var sc = RingStrip.PartsOf(b).Scale; sc.BeginAnimation(ScaleTransform.ScaleXProperty, null); sc.BeginAnimation(ScaleTransform.ScaleYProperty, null); sc.ScaleX = sc.ScaleY = 1; } // v1.61.3 the scale only (the ring keeps its offset)
        StyleWallCarousel(false);
        ShowMinStrip(false, $"Titles closed ({how})");
        if (refocus) FocusWall(null, "Titles closed");
        Log.Info($"TV Minimal: Titles carousel closed ({how}) on '{WallTitleOf(WallSelectedData)}'");
        if (refocus) QueueTvHints();
    }

    /// <summary>The selected cover at full size and fully opaque; its neighbours smaller and slightly translucent, further ones fainter.</summary>
    private void StyleMinTitles()
    {
        if (!_minTitles) return;
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            int d = Math.Abs(i - _wallIndex);
            double s = d == 0 ? 1 : MinTitlesSide, o = d == 0 ? 1 : d == 1 ? 0.62 : 0.42;
            var st = RingStrip.PartsOf(b).Scale; // v1.61.3 the scale part of the poster's group (1.61.2 replaced the ring's offset)
            if (Animate && Math.Abs(st.ScaleX - s) > 0.001)
            {
                var a = new DoubleAnimation(s, TimeSpan.FromMilliseconds(150)) { EasingFunction = new QuadraticEase() };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            else { st.BeginAnimation(ScaleTransform.ScaleXProperty, null); st.BeginAnimation(ScaleTransform.ScaleYProperty, null); st.ScaleX = st.ScaleY = s; }
            b.Opacity = o;
        }
    }

    // ---------- mouse ----------

    /// <summary>The pointer near the top edge shows the Browse target (the strip stays hidden: Browse › Titles opens it).</summary>
    private void MinPointer(Point p, string how)
    {
        if (_minBrowseTarget is null) return;
        if (p.Y < 150)
        {
            if (!_minBrowseTarget.IsVisible) { _minBrowseTarget.Visibility = Visibility.Visible; Log.Info($"TV Minimal: Browse target shown ({how} near the top edge, y {p.Y:0})"); }
            _minTargetTimer?.Stop();
        }
        else if (_minBrowseTarget.IsVisible && !_minBrowseTarget.IsMouseOver)
        {
            _minTargetTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(1200), DispatcherPriority.Background, (_, _) => { _minTargetTimer!.Stop(); if (!(_minBrowseTarget?.IsMouseOver ?? false)) HideMinTarget(); }, Dispatcher);
            if (!_minTargetTimer.IsEnabled) _minTargetTimer.Start();
        }
    }

    private void HideMinTarget()
    {
        if (_minBrowseTarget is { Visibility: Visibility.Visible }) { _minBrowseTarget.Visibility = Visibility.Collapsed; Log.Info("TV Minimal: Browse target hidden"); }
    }

    // ---------- input ----------

    private bool InMinButtons(FrameworkElement? f) => f is not null && _minButtons is { IsVisible: true } && _minButtons.IsAncestorOf(f);

    /// <summary>Left / Right on the artwork or in Titles: the next title (wallpaper, title and line follow).</summary>
    private void MinStep(FrameworkElement f, NavCommand cmd)
    {
        int i = _wallItems.IndexOf((Button)f), to = i + (cmd == NavCommand.Right ? 1 : -1);
        if (to >= 0 && to < _wallItems.Count) { var b = _wallItems[to]; WallReveal(b); PadNavigator.SetFocus(b); WallFocused(b, _minTitles ? $"Titles {cmd}" : $"Minimal {cmd}"); Cue(UiCue.Navigate, _minTitles ? "minimal titles" : "minimal artwork"); }
        UpdateMinCaption();
    }

    /// <summary>Controller and arrow keys in Minimal (before the ordinary Wallpaper view's handling).</summary>
    private bool MinimalPad(FrameworkElement? f, NavCommand cmd)
    {
        if (!MinChrome || _wallItems.Count == 0) return false;
        if (f is null || (!InWall(f) && !InMinButtons(f) && !ReferenceEquals(f, _minBrowseTarget)))
        {
            if (cmd is NavCommand.PrevTab or NavCommand.NextTab or NavCommand.Window) return false;
            if (_minTitles) CloseMinTitles("focus restored", refocus: false);
            FocusWall(null, "Minimal: focus restored");
            return true;
        }
        if (ReferenceEquals(f, _minBrowseTarget))
        {
            if (cmd == NavCommand.Accept) return false; // presses it
            HideMinTarget(); FocusWall(null, "Minimal"); return true;
        }
        if (InWall(f) && _minTitles)
        {
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right: MinStep(f, cmd); return true;
                // A chooses the title shown (never a launch); B / Up / Down close on it too
                case NavCommand.Accept or NavCommand.Back or NavCommand.Up or NavCommand.Down: _minGuardUntil = cmd == NavCommand.Accept ? Environment.TickCount64 + 1500 : 0; CloseMinTitles(cmd.ToString()); return true;
                case NavCommand.Details: CloseMinTitles("Y", refocus: false); MinDetails(f, "Y (Minimal Titles)"); return true;
                case NavCommand.Menu: WallMenu(f); return true;
            }
            return false;
        }
        if (InWall(f))
        {
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right: MinStep(f, cmd); return true; // v1.58.1 the strip stays hidden
                case NavCommand.Up: OpenMinBrowse(f, "Up"); return true;
                case NavCommand.Down: MinFocusButton(_minDetails!, "Down"); return true;
                case NavCommand.Accept:
                    // a poster never launches here: A goes to the actions (Details first); a further A opens Details, never Play
                    _minGuardUntil = Environment.TickCount64 + 1500;
                    MinFocusButton(_minDetails!, "A on the artwork");
                    return true;
                case NavCommand.Details: MinDetails(f, "Y (Minimal)"); return true;
                case NavCommand.Menu: WallMenu(f); return true;
                case NavCommand.Back: ExitMinimal("B"); return true;
            }
            return false;
        }
        // the action buttons
        var acts = new[] { _minDetails!, _minPlay! }.Where(x => x.IsVisible && x.IsEnabled).ToList();
        int at = acts.IndexOf((Button)f);
        switch (cmd)
        {
            case NavCommand.Left: if (at > 0) MinFocusButton(acts[at - 1], "Left"); return true;
            case NavCommand.Right: if (at >= 0 && at < acts.Count - 1) MinFocusButton(acts[at + 1], "Right"); return true;
            case NavCommand.Up or NavCommand.Back: FocusWall(null, $"Minimal: {cmd} from the actions"); Log.Info($"TV Minimal: {cmd} → artwork"); return true;
            case NavCommand.Down: return true;
            case NavCommand.Details: MinDetails(f, "Y (Minimal)"); return true;
            case NavCommand.Menu: if (_wallItems.ElementAtOrDefault(_wallIndex) is { } sel) WallMenu(sel); return true;
        }
        return false; // A presses the button
    }

    private void MinFocusButton(Button b, string how)
    {
        PadNavigator.SetFocus(b);
        ShowMinStrip(false, "actions");
        Log.Info($"TV Minimal: {how} → {AutomationProperties.GetName(b)}");
        QueueTvHints();
    }

    /// <summary>Details from Minimal: the page opens with focus on its synopsis, not on Play, so pressing A again never launches;
    /// Play there is one deliberate move away.</summary>
    private void MinDetails(FrameworkElement from, string how)
    {
        WallDetailsSelected(from, how);
        Dispatcher.BeginInvoke(() =>
        {
            var f = PadNavigator.FocusOf(this) as FrameworkElement;
            // Read more (A only expands the synopsis), else Close (A returns here): never a launch
            if (TvDetailsOpen && ReferenceEquals(f, TvDetailsPlay)) { PadNavigator.SetFocus(TvDetailsMore.IsVisible ? TvDetailsMore : TvDetailsClose); QueueTvHints(); }
            else if (GsDetailsOpen && f?.Tag is "gda-play" or "gda-link") FocusGdAction(PadNavigator.Collect(_gdRoot!, null).Any(x => x.IsVisible && x.Tag is "gda-read") ? "gda-read" : "gda-more");
            else return;
            Log.Info($"TV Minimal: Details opened with focus on {PadNavigator.DescribeFocus(this)} (Play needs a deliberate press)");
        }, DispatcherPriority.ContextIdle);
    }

    private void MinPlay(string how)
    {
        if (WallSelectedData is not EntryViewModel vm || HasNoLaunch(vm.Model)) return;
        Log.Info($"TV Minimal: Play '{vm.Title}' ({how})");
        Launch(vm, "TV Minimal Play");
    }

    /// <summary>B on the artwork: the ordinary Wallpaper view, same title selected.</summary>
    private void ExitMinimal(string how)
    {
        var sel = _vm.Selected;
        Log.Info($"TV Minimal: {how} → Wallpaper view ('{sel?.Title}')");
        _minTrip = false;
        ApplyPageView("Library", "Wallpaper", $"Minimal {how}");
    }

    /// <summary>
    /// Repeated-A guard (Minimal): A on a poster moves to Details; A again opens Details. While A keeps coming (each within 1.5 s of
    /// the last), a Play button or Play row that those presses reach is not activated. Any other input ends the guard, so Play is
    /// one deliberate press away. Returns true when the press was swallowed.
    /// </summary>
    private bool MinRepeatGuard(NavCommand cmd)
    {
        if (_minGuardUntil == 0) return false;
        long now = Environment.TickCount64;
        if (cmd != NavCommand.Accept || now > _minGuardUntil) { _minGuardUntil = 0; return false; }
        _minGuardUntil = now + 1500;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool play = f is not null && (ReferenceEquals(f, TvDetailsPlay) || f.Tag is "dplay" or "gda-play" or "minplay" || (TvSheetOpen && f is Button sb && _sheetRowKeys.TryGetValue(sb, out var k) && k == "play"));
        if (!play) return false;
        Log.Info($"TV Minimal: repeated A on {f!.Tag ?? AutomationProperties.GetName(f)} ignored (Play needs a deliberate press)");
        return true;
    }

    // ---------- Browse ----------

    /// <summary>v1.58.1 the controls of Minimal, said once inside Browse (the screen itself carries no hint row).</summary>
    private string MinBrowseHelp => _tvPadPrompts
        ? "◀ ▶ change title  ·  ▼ / A Details and Play  ·  B Wallpaper view"
        : "← → change title  ·  ↓ / Enter Details and Play  ·  Esc Wallpaper view";

    private void OpenMinBrowse(FrameworkElement? from, string how)
    {
        HideMinTarget();
        var anchor = _wallItems.ElementAtOrDefault(_wallIndex) ?? from ?? (FrameworkElement)TvTabLibrary;
        bool games = GamesActive;
        string want = games ? "Want to play" : "Want to read";
        var rows = new List<SheetRow>
        {
            // v1.58.1 the poster carousel, on purpose only (Left / Right on the artwork keep it hidden)
            new(null, false, "Titles", false, "Browse: Titles", () => Dispatcher.BeginInvoke(() => OpenMinTitles("Browse"), DispatcherPriority.ContextIdle)) { Glyph = "", Note = "Poster carousel", Key = "titles" },
            // one row switches shelves (the other shelf opens on its Library, in Minimal too)
            games ? new(null, false, "VN Library", false, "Browse: VN Library", () => MinShelf(Core.Games.Shelf.Vn)) { Glyph = "", Note = "Switch shelf", Key = "shelf_vn" }
                  : new(null, false, "Game Shelf", false, "Browse: Game Shelf", () => MinShelf(Core.Games.Shelf.Games)) { Glyph = "", Note = "Switch shelf", Key = "shelf_games" },
            new(null, false, "Library", false, "Browse: Library", () => MinLibrary()) { Glyph = "", Note = "Search · Sort · Filters", Key = "library" },
            // v1.61.3 the Library's view (Wallpaper, Grid, Carousel, Minimal) without leaving through another page first
            new(null, false, "View", false, "Browse: View", () => OpenPageViewSheet("Library", anchor)) { Glyph = "", Note = "Minimal", Opens = true, Key = "view" },
            new(null, false, "Continue", false, "Browse: Continue", () => MinGo(TvTab.Continue)) { Glyph = "", Note = "Recent · Play Next", Key = "continue" },
            new(null, false, "My Collections", false, "Browse: My Collections", () => MinGo(TvTab.Collections)) { Glyph = "", Key = "collections" },
            new(null, false, want, false, $"Browse: {want}", () => MinGo(TvTab.Want)) { Glyph = "", Note = "Search · From phone", Key = "want" },
            new(null, false, "Discover", false, "Browse: Discover", () => MinGo(TvTab.Discover)) { Glyph = "", Note = "Refine · Find suggestions", Key = "discover" },
            new(null, false, "My Profile", false, "Browse: My Profile", () => { _minTrip = false; OpenProfile(anchor, "Minimal Browse"); }) { Glyph = "", Key = "profile" },
            new(null, false, "Settings", false, "Browse: Settings", () => { _minTrip = false; OpenSettings(anchor, "Minimal Browse"); }) { Glyph = "", Key = "settings" },
            // v1.58.1 the window, without leaving Minimal for the header
            new(null, false, "Minimize", false, "Browse: Minimize", () => { _minTrip = false; MinimizeFromMenu("Minimal Browse"); }) { Glyph = "", Key = "minimize" },
            new(null, false, "Exit TV Mode", false, "Browse: Exit TV Mode", () => { _minTrip = false; Dispatcher.BeginInvoke(() => ExitTvMode("Minimal Browse"), DispatcherPriority.ContextIdle); }) { Glyph = "", Note = "Desktop Mode", Key = "exittv" },
        };
        if (MutedOn)
        {
            // v1.61 Muted: the compact Browse panel (the mockup): icon + label rows, the shelf switch as VN Library | Game Shelf
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                rows[i] = r.Key is "shelf_vn" or "shelf_games" ? r with { Note = null, Segments = ("VN Library", "Game Shelf", games ? 1 : 0) } : r with { Note = null };
            }
            var shelf = rows.First(r => r.Segments is not null);
            rows.Remove(shelf); rows.Insert(0, shelf); // the switch first, as in the mockup; focus still starts on Titles
        }
        Log.Info($"TV Minimal: Browse opened ({how}{(MutedOn ? ", compact" : "")})");
        OpenTvSheet("Browse", MutedOn ? "" : MinBrowseHelp, rows, anchor, "browse", focusKey: "titles", width: MutedOn ? 470 : 700, compact: MutedOn,
            onCancel: () => { FocusWall(null, "Browse closed"); Log.Info("TV Minimal: Browse closed (B), focus back on the artwork"); });
    }

    private void MinGo(TvTab tab)
    {
        _minTrip = true;
        Log.Info($"TV Minimal: Browse → {TvTabTitle(tab)} (B there comes back here)");
        GoTvTab(tab, "Minimal Browse");
        QueueTvHints();
    }

    /// <summary>Browse › Library: the Library with its toolbar (Search, Sort, filters): the ordinary Wallpaper view, same title.</summary>
    private void MinLibrary()
    {
        _minTrip = false;
        ApplyPageView("Library", "Wallpaper", "Minimal Browse › Library");
        Dispatcher.BeginInvoke(() => { if (WallPage == "Library") FocusWallToolbar("Library"); QueueTvHints(); }, DispatcherPriority.ContextIdle);
    }

    /// <summary>Switch shelves from Browse: the other shelf opens on its Library in Minimal too.</summary>
    private void MinShelf(Core.Games.Shelf to)
    {
        var cur = GamesActive ? Core.Games.Shelf.Games : Core.Games.Shelf.Vn;
        if (to == cur) { FocusWall(null, "Browse: same shelf"); return; }
        string key = to == Core.Games.Shelf.Games ? "games" : "vn";
        _minTrip = false;
        // v1.61.3 navigation only: the other library opens on its Library in its own last chosen view (1.61.2 saved Minimal for it here,
        // so Wallpaper users ended up in Minimal); with no view of its own yet, Minimal is carried across
        Log.Info($"TV Minimal: Browse → shelf {key} (its Library in its own view)");
        SwitchShelf(to, "Minimal Browse");
        if (CurrentTvTab != TvTab.Library || TvCollectionsOpen || _vm.HasActiveCollection) GoTvTab(TvTab.Library, "Minimal Browse shelf");
        if (!S.Settings.TvPageViews.ContainsKey($"{key}:Library")) CarryPageView(TvTab.Library, MinimalView, "Minimal Browse");
        _wallBuilt = null;
        UpdateTvEmptyStates();
        Dispatcher.BeginInvoke(() => { if (!FocusWall(null, "shelf switched")) FocusTvGame(_vm.Selected, "cover"); SyncMinimalChrome(); QueueTvHints(); }, DispatcherPriority.ContextIdle);
        Log.Info($"TV Minimal: shelf {key} Library view {PageView("Library")}");
    }

    /// <summary>After any routed command: B that left a page opened from Browse for the header comes back to Minimal.</summary>
    private bool MinTripBack(NavCommand cmd, FrameworkElement? before)
    {
        if (!_minTrip || cmd != NavCommand.Back || TvPageCovered) return false;
        if (PadNavigator.FocusOf(this) is not FrameworkElement now || !InTvHeader(now) || InTvHeader(before)) return false;
        _minTrip = false;
        Log.Info($"TV Minimal: B at the top of {TvTabTitle(CurrentTvTab)} → back to Minimal");
        GoTvTab(TvTab.Library, "Minimal trip back");
        Dispatcher.BeginInvoke(() => { FocusWall(null, "trip back"); SyncMinimalChrome(); QueueTvHints(); }, DispatcherPriority.ContextIdle);
        return true;
    }

    /// <summary>The footer's B text on a page opened from Browse, where B would leave for the header.</summary>
    private bool MinTripHere => _minTrip && CurrentTvTab != TvTab.Library && PageView("Library") == MinimalView;
}

public partial class MainWindow
{
    /// <summary>v1.58 Esc = B, including the way back to Minimal from a page opened from Browse.</summary>
    private void TvEscBack()
    {
        var before = PadNavigator.FocusOf(this) as FrameworkElement;
        HandleTvPad(NavCommand.Back);
        MinTripBack(NavCommand.Back, before);
    }
}

public partial class MainWindow
{
    private readonly HashSet<Guid> _tvFallbackAsked = new();

    /// <summary>v1.58 a library title with no wallpaper and no wide screenshot: download its best smaller landscape screenshot once
    /// (into the screenshot cache) and show it if the title is still the scene's subject. Failures stay quiet (gradient remains).</summary>
    private async Task CacheTvFallbackShotAsync(LibraryEntry entry)
    {
        if (!_tvFallbackAsked.Add(entry.Id)) return;
        var shot = Core.Vndb.ScreenshotPicker.FallbackCandidates(entry.Vndb?.Screenshots).FirstOrDefault();
        if (shot is null || S.Screenshots.TryGet(shot.Url) is not null) return;
        try
        {
            var p = await S.Screenshots.GetAsync(shot.Url);
            Log.Info($"TV scene: fallback screenshot for '{entry.Title}' {(p is null ? "not cached" : $"cached ({shot.Width}x{shot.Height})")}");
            if (p is not null && _tv && _vm.Selected?.Id == entry.Id) UpdateTvArt();
        }
        catch (Exception ex) { Log.Warn($"TV scene: fallback screenshot for '{entry.Title}' not cached: {ex.Message}"); }
    }
}

public partial class MainWindow
{
    /// <summary>v1.58 per shelf: the title whose wallpaper showed last, and the one picked for a page without a title (kept stable).</summary>
    private readonly Dictionary<string, Guid> _lastUsableArt = new(), _shelfArtPick = new();

    /// <summary>
    /// v1.58 a page without a title of its own (the empty Discover page) and nothing shown yet: a wallpaper that already exists on
    /// this shelf. The last usable one first, else the first title with a wide picture; chosen once and kept while navigating
    /// (no download, no portrait cover). Nothing on the shelf: the theme stays.
    /// </summary>
    private void ShowShelfFallbackArt(int v, string why)
    {
        string key = WallShelfKey;
        Guid? pick = _shelfArtPick.TryGetValue(key, out var p0) ? p0 : _lastUsableArt.TryGetValue(key, out var p1) ? p1 : null;
        var entries = _vm.Entries.Select(e => e.Model).ToList();
        var paths = S.Paths; var shots = S.Screenshots;
        int decode = (int)Math.Min(3840, Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi()));
        Task.Run(() =>
        {
            var order = pick is Guid g ? entries.Where(e => e.Id == g).Concat(entries.Where(e => e.Id != g)) : entries;
            foreach (var e in order.Take(60))
            {
                var c = ResolveHeroArt(e, paths, shots, allowDownload: false, screenshotFallback: true);
                if (c.Display != HeroDisplay.Wide || c.Path is null) continue;
                int native = Art.PixelSize(c.Path) is { } px ? px.Width : 0;
                if (LoadCached(c.Path, native > 0 ? Math.Min(decode, native) : decode) is { } bmp) return (Entry: e, Choice: c, Bmp: bmp, Colors: Palette(c.Path));
            }
            return (Entry: (LibraryEntry?)null, Choice: HeroArtChoice.None, Bmp: (BitmapSource?)null, Colors: Palette(null));
        }).ContinueWith(t =>
        {
            if (v != _tvArtVersion || !_tv || t.IsFaulted) return;
            var (e, c, bmp, (l, m, r)) = t.Result;
            if (e is null || bmp is null) { Log.Info($"TV backdrop: {why} → no wallpaper on this shelf yet (theme)"); return; }
            _shelfArtPick[key] = e.Id;
            static Color Dk(Color x) => Color.FromRgb((byte)(x.R * 0.55), (byte)(x.G * 0.55), (byte)(x.B * 0.55));
            TvArtGradient.Background = _tvArtLastGradient = new LinearGradientBrush(new GradientStopCollection { new(ThemeService.Map(Dk(l)), 0), new(ThemeService.Map(Dk(m)), 0.55), new(ThemeService.Map(Dk(r)), 1) }, 0);
            ApplyTvDim();
            FinishTvArtTransition();
            var front = _tvArtFrontA ? TvArtA : TvArtB;
            var back = _tvArtFrontA ? TvArtB : TvArtA;
            back.BlendExposedEdges = false;
            bool custom = c.Kind == HeroArtKind.Background;
            back.ForceFit = custom && c.Framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill;
            back.SoftEdges = custom;
            back.Source = bmp;
            back.Framing = c.Framing;
            RunTvArtTransition(back, front, true, null, e.Title);
            _tvArtShownFor = e.Id; NoteTvArtShown($"vn:{e.Id:N}"); // v1.74.1
            _tvArtFrontA = !_tvArtFrontA;
            Log.Info($"TV backdrop: {why} → '{e.Title}' wallpaper from this shelf ({(pick == e.Id ? "kept" : "picked once")}, {c.Kind} {bmp.PixelWidth}x{bmp.PixelHeight})");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}

public partial class MainWindow
{
    /// <summary>v1.58 where B goes from Discover Details, named for the route that opened it (a Series part said "Back to Discover").</summary>
    private string DdBackText =>
        _ddTrail.Count > 0 ? $"Back to {_ddTrail.Peek().Title}"
        : _ddWant ? "Back to Want to read"
        : _seriesReturnId is not null ? "Back to Series"
        : _ddStandalone ? "Back"
        : "Back to Discover";
}

public partial class MainWindow
{
    /// <summary>v1.58 id → local cover file of the last library snapshot (read by the phone sync to make thumbnails).</summary>
    private IReadOnlyDictionary<string, string> _phoneCoverFiles = new Dictionary<string, string>();
}
