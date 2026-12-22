using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.56 TV Mode's Wallpaper view (mockups: the approved VN Library and Game Shelf references). Library, My Collections, Continue
/// (Play Next) and Want to read / Want to play can show their titles as one horizontally scrolling poster strip near the bottom,
/// leaving the centre to the scene wallpaper, with the selected title's name and status / play time on a readable surface beside
/// the strip. The page's own toolbar stays at the top (Up reaches it, Down comes back to the poster focused last). The view is
/// chosen per page and shelf (View button, kept in <c>tvPageViews</c>), and the existing card actions are used unchanged:
/// Library A = the cover action, Y Details, X Game menu; Continue A Play, Y Details; Want A Details, X its actions; My Collections
/// A opens the collection, Y / X its menu. The scene, framing, title cross-fade and wallpaper rotation are the existing
/// <see cref="UpdateTvArt"/> path: the strip only changes the selection (rapid moves wait for the selection to rest, as before).
/// </summary>
public partial class MainWindow
{
    private const double WallPW = 176, WallPH = 264, WallGap = 22;
    /// <summary>v1.61.3 My Collections' cards in the Wallpaper view: a step larger than the posters (1.61.2 scaled them to the poster
    /// height, which made the mosaics and names small); the row still sits low over the wallpaper.</summary>
    private const double WallColH = 304;
    private const double WallCapH = 124, WallCapW = 560; // v1.58 124 (was 132): two title lines + the status line, less air below // v1.57 the caption lane under the strip: two title lines + one metadata line

    // ---------- the setting ----------

    private string WallShelfKey => GamesActive ? "games" : "vn";

    /// <summary>The view chosen for a page on the current shelf ("Grid" when none; the Library falls back to the v1.31 setting).</summary>
    private string PageView(string page) =>
        S.Settings.TvPageViews.TryGetValue($"{WallShelfKey}:{page}", out var v) && v.Length > 0 ? v
        : page == "Library" && string.Equals(S.Settings.TvLibraryView, "Carousel", StringComparison.OrdinalIgnoreCase) ? "Carousel"
        : page == "Continue" ? "Rail" : "Grid";

    /// <summary>The page on screen that offers a Wallpaper view (null: Discover, Details pages, the welcome screen…).</summary>
    private string? WallPageName()
    {
        if (!_tv || TvWelcomeOpen) return null;
        if (GsPageShown) return _gsTab == TvTab.Want ? "Want" : null;
        if (DiscoverOpen) return null;
        if (TvCollectionsOpen) return "Collections";
        return _tvPage switch { LibraryPage.Continue => "Continue", LibraryPage.WantToRead => null, _ => "Library" }; // v1.72 Want to read: one layout (grid + title panel on a flat page)
    }

    /// <summary>The page shown in the Wallpaper view now (null when the page uses another view).</summary>
    private string? WallPage => WallPageName() is { } p && PageView(p) is "Wallpaper" or MinimalView ? p : null; // v1.58 Minimal is the Library's Wallpaper view without the interface
    private bool WallOn => WallPage is not null;

    private static string PageViewLabel(string page) => page switch { "Collections" => "My Collections", "Continue" => "Play Next", "Want" => "Want list", _ => "Library" };

    /// <summary>View button: the page's layouts, the current one marked; the choice is kept for this page on this shelf.</summary>
    private void OpenPageViewSheet(string page, FrameworkElement anchor)
    {
        string cur = PageView(page);
        string[] views = page switch { "Library" => ["Grid", "Carousel", "Wallpaper", MinimalView], "Continue" => ["Rail", "Wallpaper"], _ => ["Grid", "Wallpaper"] };
        var rows = views.Select(v => new SheetRow(null, false, v, v == cur, $"View: {v}", () => ApplyPageView(page, v, $"View sheet ({page})"))
        {
            Glyph = v switch { "Carousel" => "", "Wallpaper" => "", MinimalView => "", "Rail" => "", _ => "" },
            SavedText = "Showing", Key = "view_" + v.ToLowerInvariant(),
            Note = v switch
            {
                "Wallpaper" => "Bottom strip",
                MinimalView => "Artwork only · Up: Browse",
                "Carousel" => "Large cover",
                "Rail" => "Recent + queue",
                _ => "Rows",
            },
        }).ToList();
        OpenTvSheet("View", $"{PageViewLabel(page)} · {(GamesActive ? "Game Shelf" : "VN Library")}", rows, anchor, "page view", focusKey: "view_" + cur.ToLowerInvariant());
    }

    private void TvPageView_Click(object sender, RoutedEventArgs e)
    {
        string page = ReferenceEquals(sender, TvColViewButton) ? "Collections" : ReferenceEquals(sender, TvQueueViewButton) || ReferenceEquals(sender, TvContinueEmptyView) ? "Continue" : "Want";
        OpenPageViewSheet(page, (FrameworkElement)sender);
    }

    /// <summary>Changes a page's view on this shelf. The selection, filters and scroll position are kept; focus goes to the selected title.</summary>
    private void ApplyPageView(string page, string view, string how)
    {
        string before = PageView(page);
        var sel = _vm.Selected;
        S.Settings.TvPageViews[$"{WallShelfKey}:{page}"] = view;
        if (page == "Library" && view is "Grid" or "Carousel") S.Settings.TvLibraryView = view; // older previews read this one
        S.SaveSettings();
        Log.Info($"TV view: {WallShelfKey} {page} {before} → {view} ({how}; selected '{sel?.Title}')");
        if (before == view) { QueueTvHints(); return; }
        _wallBuilt = null;
        if (page == "Library") ApplyLibraryLayout(sel);
        else if (page == "Collections" && TvCollectionsOpen) OpenTvCollectionsPage(_tvColLast, "view changed");
        else if (page == "Want" && GsPageShown) { BuildGsPage(); UpdateTvEmptyStates(); }
        else UpdateTvEmptyStates();
        UpdatePageViewButtons();
        ApplyTvDim(); // v1.61 Muted: the wallpaper-first views have no full-screen dim
        Cue(UiCue.Confirm, "page view");
        // focus: the selected title in the new view (switching never loses the selection)
        Dispatcher.BeginInvoke(() =>
        {
            if (!_tv || OverlayOpen && !TvCollectionsOpen && !GsPageShown || TvSheetOpen) return;
            switch (page)
            {
                case "Library": FocusTvGame(sel, "cover"); break;
                case "Continue": FocusTvGame(sel, "qposter"); break;
                case "Collections": FocusTvCollectionTile(_tvColLast); break;
                case "Want" when GsPageShown: GsRestoreFocus(null); break;
                default: FocusWantCard(null); break;
            }
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void UpdatePageViewButtons()
    {
        if (!_tv) return;
        TvColViewButtonText.Text = $"View: {PageView("Collections")}";
        TvWantViewButtonText.Text = $"View: {PageView("Want")}";
        TvQueueViewButtonText.Text = $"View: {PageView("Continue")}";
        TvContinueEmptyViewText.Text = $"View: {PageView("Continue")}";
        AutomationProperties.SetName(TvColViewButton, $"Collections view: {PageView("Collections")}");
        AutomationProperties.SetName(TvWantViewButton, $"Want to read view: {PageView("Want")}");
        AutomationProperties.SetName(TvQueueViewButton, $"Continue view: {PageView("Continue")}");
        if (_wallBarView is not null) _wallBarViewText!.Text = $"View: {PageView("Continue")}";
    }

    // ---------- the strip ----------

    private Grid? _wallHost, _wallBody, _wallClip;
    private Border? _wallShade, _wallCaption, _wallEmptyBox;
    private Canvas? _wallCapLane;
    private StackPanel? _wallText;
    private ScrollViewer? _wallScroll;
    private StackPanel? _wallRow, _wallActions;
    private WrapPanel? _wallBar;
    private Button? _wallBarView, _wallPlay, _wallDetails;
    private TextBlock? _wallTitle, _wallLine, _wallEmptyText, _wallBarViewText;
    private readonly List<Button> _wallItems = new();
    private int _wallIndex = -1;
    private string? _wallBuilt;
    private EntryViewModel? _wallArtEntry;
    private readonly Dictionary<string, FrameworkElement> _wallBarLast = new();
    private DispatcherTimer? _wallGlide, _wallSettle;
    private double _wallGlideTo;
    private long _wallLastMove, _wallMovedAt;
    private int _wallMovedTo = -1;

    private void EnsureWallHost()
    {
        if (_wallHost is not null) return;
        _wallHost = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_wallHost, "Wallpaper view");
        Grid.SetRow(_wallHost, 1); Grid.SetColumnSpan(_wallHost, 2);
        Panel.SetZIndex(_wallHost, 6); // over My Collections and the Game Shelf pages (5), under Details and sheets
        // v1.57 one smooth local fade behind the strip and its caption that runs down to the screen's bottom edge (it spans the footer
        // row, so there is no seam where the page row ends). It lives in TvScaled under the pages and the footer; the wallpaper above
        // stays untouched and Dim wallpapers still applies. Eased stops (no visible band); the bottom keeps the wallpaper visible.
        var shadeStops = new GradientStopCollection();
        for (int s = 0; s <= 10; s++)
        {
            double t = s / 10.0, ease = t * t * (3 - 2 * t); // smoothstep
            shadeStops.Add(new GradientStop(Color.FromArgb((byte)(0x8E * ease), 0x0E, 0x0A, 0x0C), t));
        }
        _wallShade = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, Height = WallPH + 44 + WallCapH + 200, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Background = new LinearGradientBrush(shadeStops, new Point(0, 0), new Point(0, 1)),
        };
        AutomationProperties.SetName(_wallShade, "Wallpaper strip fade"); _wallShade.Name = "WallShade";
        Grid.SetRow(_wallShade, 1); Grid.SetRowSpan(_wallShade, 2);
        TvScaled.Children.Insert(0, _wallShade); // first child: drawn under the pages, the header and the footer
        // Continue's compact toolbar (the page's own toolbar is hidden with the rail): Pick something, Pick from my library, View
        _wallBar = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 0, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_wallBar, "Play Next toolbar");
        _wallBar.Children.Add(WallBarButton("Pick something", "", "shuffle", b => Shuffle_Click(b, new RoutedEventArgs()), "TV Wallpaper Pick something"));
        _wallBar.Children.Add(WallBarButton("Pick from my library", "", "pick", b => PickFromLibrary_Click(b, new RoutedEventArgs()), "TV Wallpaper Pick from my library"));
        _wallBarView = WallBarButton("View: Wallpaper", "", "qview", b => OpenPageViewSheet("Continue", b), "Continue view (Wallpaper)", chevron: true);
        _wallBarViewText = ((StackPanel)_wallBarView.Content).Children.OfType<TextBlock>().ElementAt(1);
        _wallBar.Children.Add(_wallBarView);
        _wallHost.Children.Add(_wallBar);

        // v1.57 the strip over a fixed caption lane: the selected title's caption sits directly under its poster
        _wallBody = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        _wallBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _wallBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(WallCapH) });
        _wallClip = new Grid { ClipToBounds = true, Height = WallPH + 44, HorizontalAlignment = HorizontalAlignment.Left };
        _wallScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, CanContentScroll = false };
        _wallRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 22, 14, 22) };
        AutomationProperties.SetName(_wallRow, "Wallpaper poster strip");
        _wallScroll.Content = _wallRow;
        _wallClip.Children.Add(_wallScroll);
        _wallBody.Children.Add(_wallClip);
        // v1.61.2 the ring strip: follows the pointer both ways, coasts on release, wraps (1.61.1 stopped at an end and sprang back)
        _wallRing = new Controls.RingStrip(_wallScroll, _wallRow, () => _wallItems, () => WallStep, "Wallpaper strip") { HeldOverride = () => DebugHooks && DebugMouseHeld, Animate = () => Animate && !DebugNoFx("wallglide") };
        _wallRing.Moved += () => { WallRealize(); WallPlaceCaption(); };
        _wallRing.Clicked += b => { if (b is Button wb) { PadNavigator.SetFocus(wb); wb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, wb)); } }; // a click (no drag): selects, a second one opens
        _wallScroll.PreviewMouseWheel += (_, e) => { StopWallGlide(); _wallRing.Wheel(e.Delta); e.Handled = true; };

        // v1.57 the selected title directly under its poster: two title lines and one metadata line are always reserved (the lane has
        // a fixed height), so the strip never moves when focus changes. The caption slides along the lane with the poster and is kept
        // on-screen at both ends (WallPlaceCaption). Readability on bright art without Dim: a soft radial glow behind the text (no box
        // edge) and a light text shadow.
        _wallTitle = new TextBlock { FontFamily = (FontFamily)FindResource("SerifDisplayFont"), FontWeight = FontWeights.SemiBold, FontSize = 36, LineHeight = 42, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, MaxHeight = 84, Foreground = Brushes.White };
        AutomationProperties.SetName(_wallTitle, "Selected title");
        _wallLine = new TextBlock { FontSize = 22, Margin = new Thickness(0, 4, 0, 0), Height = 30, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xE8, 0xE2)) };
        AutomationProperties.SetName(_wallLine, "Selected title status");
        _wallActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        _wallPlay = WallBarButton("Play", "", "wallplay", _ => WallPlaySelected("Play button"), "Play selected", primary: true);
        _wallDetails = WallBarButton("Details", "", "walldetails", b => WallDetailsSelected(b, "Details button"), "Details of selected");
        _wallActions.Children.Add(_wallPlay); _wallActions.Children.Add(_wallDetails);
        _wallText = new StackPanel { Width = WallCapW, Children = { _wallTitle, _wallLine } };
        _wallText.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.85, Color = Color.FromRgb(0x08, 0x05, 0x06) };
        var capRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _wallText, _wallActions } };
        _wallCaption = new Border
        {
            Child = capRow, Padding = new Thickness(0, 6, 0, 0),
            // a soft glow under the text only (it fades to nothing: no box, no edge)
            Background = new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0x58, 0x0C, 0x08, 0x0A), 0), new(Color.FromArgb(0x30, 0x0C, 0x08, 0x0A), 0.5), new(Color.FromArgb(0x10, 0x0C, 0x08, 0x0A), 0.8), new(Color.FromArgb(0x00, 0x0C, 0x08, 0x0A), 1),
            }) { RadiusX = 0.75, RadiusY = 0.95 },
        };
        AutomationProperties.SetName(_wallCaption, "Wallpaper caption"); _wallCaption.Name = "WallCaption"; _wallTitle.Name = "WallCaptionTitle";
        _wallCapLane = new Canvas { Height = WallCapH, ClipToBounds = false };
        AutomationProperties.SetName(_wallCapLane, "Wallpaper caption lane");
        _wallCapLane.Children.Add(_wallCaption);
        Grid.SetRow(_wallCapLane, 1);
        _wallBody.Children.Add(_wallCapLane);
        _wallHost.Children.Add(_wallBody);
        _wallScroll.ScrollChanged += (_, _) => { WallRealize(); WallPlaceCaption(); };
        _wallCaption.SizeChanged += (_, _) => WallPlaceCaption();

        _wallEmptyText = new TextBlock { FontSize = 24, TextWrapping = TextWrapping.Wrap, MaxWidth = 900, Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0xF1, 0xEC)) };
        _wallEmptyBox = new Border
        {
            Child = _wallEmptyText, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(20, 0, 0, 60), Padding = new Thickness(28, 18, 30, 20),
            CornerRadius = new CornerRadius(18), Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x0D, 0x0F)), Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_wallEmptyBox, "Wallpaper view empty");
        _wallHost.Children.Add(_wallEmptyBox);
        TvPages.Children.Add(_wallHost);
        _wallHost.SizeChanged += (_, _) => { if (_mutedWallApplied) FitMutedCaptionWidth(); FitWallStrip(); WallPlaceCaption(); MtFitWallCap(); };
        _wallRow.SizeChanged += (_, _) => FitWallStrip();
    }

    /// <summary>v1.57 creates the faces of the posters in view (plus a few each side) and drops faces far outside it.</summary>
    private void WallRealize()
    {
        if (_wallScroll is null || _wallItems.Count == 0) return;
        double off = _wallScroll.HorizontalOffset, view = _wallScroll.ViewportWidth > 0 ? _wallScroll.ViewportWidth : (_wallHost?.ActualWidth ?? 0);
        if (view <= 0) view = 3000;
        if (_wallRing is { Ring: true } ring) { WallRealizeRing(ring, view); return; } // v1.61.2
        double x = _wallRow!.Margin.Left;
        int first = -1, last = -1;
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            double w = b.Width + b.Margin.Right;
            if (first < 0 && x + w >= off) first = i;
            if (x <= off + view) last = i;
            x += w;
        }
        if (first < 0) first = 0;
        if (last < first) last = first;
        int lo = Math.Max(0, first - WallRealizeAhead), hi = Math.Min(_wallItems.Count - 1, last + WallRealizeAhead);
        for (int i = lo; i <= hi; i++)
        {
            var b = _wallItems[i];
            if (_wallRealized.Add(b) && _wallFaces.TryGetValue(b, out var f)) { b.Content = f(); StyleWallFace(b, WallSingle || MinOn, false); } // v1.61.3 carousel face
        }
        // the selected poster always has its face (focus restore before a scroll)
        if (_wallItems.ElementAtOrDefault(_wallIndex) is { } sel && _wallRealized.Add(sel) && _wallFaces.TryGetValue(sel, out var sf)) { sel.Content = sf(); StyleWallFace(sel, WallSingle || MinOn, false); }
        int keepLo = first - WallKeepAhead, keepHi = last + WallKeepAhead;
        foreach (var b in _wallRealized.ToList())
        {
            int i = _wallItems.IndexOf(b);
            if (i >= 0 && (i < keepLo || i > keepHi) && i != _wallIndex && !b.IsKeyboardFocusWithin) { b.Content = null; _wallRealized.Remove(b); }
        }
    }

    /// <summary>v1.57 the caption under the selected poster: left-aligned under it, or right-aligned to its right edge when the strip's
    /// end leaves no room; never beyond the page on either side.</summary>
    private void WallPlaceCaption()
    {
        if (_wallCaption is null || _wallHost is null || _wallCapLane is null) return;
        var b = _wallItems.ElementAtOrDefault(_wallIndex);
        double hostW = _wallHost.ActualWidth;
        if (b is null || hostW <= 0 || !b.IsLoaded) return;
        Point p;
        try { p = b.TranslatePoint(new Point(0, 0), _wallCapLane); } catch (InvalidOperationException) { return; }
        if (_mutedWallApplied)
        {
            // v1.61.1 Muted: the caption stays at the strip's left edge (under the first poster), the actions beside it
            if (_wallTitle!.TextAlignment != TextAlignment.Left) { _wallTitle.TextAlignment = TextAlignment.Left; _wallLine!.TextAlignment = TextAlignment.Left; }
            Canvas.SetLeft(_wallCaption, Math.Round(_wallRow!.Margin.Left * MutedWallK));
            WallFooterLift();
            return;
        }
        double capW = _wallCaption.ActualWidth > 0 ? _wallCaption.ActualWidth : WallCapW;
        double left = p.X, right = p.X + b.ActualWidth;
        bool fitsLeft = left + capW <= hostW;
        double x = fitsLeft ? Math.Max(0, left) : Math.Max(0, right - capW);
        x = Math.Clamp(x, 0, Math.Max(0, hostW - capW));
        var align = fitsLeft ? TextAlignment.Left : TextAlignment.Right;
        if (_wallTitle!.TextAlignment != align) { _wallTitle.TextAlignment = align; _wallLine!.TextAlignment = align; }
        // the actions (Continue) stay after the text: with right alignment the whole row still ends at the poster's right edge
        Canvas.SetLeft(_wallCaption, Math.Round(x));
        WallFooterLift();
    }

    /// <summary>v1.58 the compact hints rise into the caption lane's unused room (a one-line title leaves ~40 units), so they sit just
    /// under the game info instead of below an empty gap; the strip and caption themselves never move.</summary>
    private void WallFooterLift()
    {
        if (!_wallFooterCompact || _wallCaption is null || _minChromeApplied) return;
        if (ControlGuide) { var own = new Thickness(72, 6, 72, 30); if (TvFooter.Margin != own) TvFooter.Margin = own; return; } // v1.61.2 shown: its own row, never over the caption
        double used = _wallCaption.Visibility == Visibility.Visible ? _wallCaption.ActualHeight : 0;
        double spare = Math.Max(0, WallCapH - used - 8);
        spare = Math.Round(spare);
        var m = new Thickness(72, 6 - spare, 72, 30 + spare); // the footer row keeps its height (6 + 58 + 30), so the page above never moves
        if (TvFooter.Margin != m) TvFooter.Margin = m;
    }

    /// <summary>v1.57 the footer in the Wallpaper view: a compact backing sized to the hints (not the near full-width bar), so the
    /// wallpaper stays visible across the rest of the bottom; restored for every other page.</summary>
    private void WallFooter(bool on)
    {
        if (on == _wallFooterCompact) return;
        _wallFooterCompact = on;
        TvFooter.HorizontalAlignment = on ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        TvStatus.MaxWidth = on ? 640 : double.PositiveInfinity;
        TvStatus.Margin = on ? new Thickness(28, 0, 4, 0) : new Thickness(36, 0, 0, 0);
        if (!on) TvFooter.Margin = new Thickness(72, 6, 72, 30);
        else WallFooterLift();
        Log.Info($"TV Wallpaper view: footer {(on ? "compact (sized to the hints)" : "full width")}");
    }
    private bool _wallFooterCompact;

    private Button WallBarButton(string text, string glyph, string tag, Action<Button> run, string name, bool primary = false, bool chevron = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 19, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        ic.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        row.Children.Add(ic);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (chevron) row.Children.Add(new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 13, Margin = new Thickness(14, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("MutedBrush") });
        var b = new Button { Style = (Style)FindResource(primary ? "TvAccentButton" : "TvButton"), Tag = tag, Content = row, Height = 56, FontSize = 21, Padding = new Thickness(22, 0, 24, 0), Margin = new Thickness(0, 0, 16, 6) };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => run(b);
        return b;
    }

    /// <summary>v1.72 room for the focus outline on each side of Single poster's lone card (strip units): the ring is drawn 6 units outside the
    /// card plus its soft edge; the strip.s clip already has room above and below; this gives the sides the same.</summary>
    private const double WallSingleRingRoom = 12;

    /// <summary>v1.74 the carousel's free room at each end of its view (strip units) for the selected poster's focus outline (8 units
    /// outside the card): the ring strip's rest grid starts this far in (<see cref="Controls.RingStrip.Inset"/>). Less than the gap between
    /// posters, so no sliver of the next poster shows in it.</summary>
    private const double WallRingRoom = 12;

    /// <summary>v1.71 one poster's width in strip units (Single poster's strip in the Muted layouts).</summary>
    private double WallSingleCardW() => _wallItems.FirstOrDefault() is { Width: > 0 } c ? c.Width : WallPW;

    /// <summary>The strip's visible width: the whole page width (v1.57: the caption is under the poster now, not beside the strip).</summary>
    private void FitWallStrip()
    {
        if (_wallHost is null || _wallClip is null || _wallRow is null) return;
        double avail = _wallHost.ActualWidth;
        if (avail <= 0) return;
        if (V6FitColStrip(avail)) return; // v1.76 an opened collection: right-anchored plain row
        V6ResetColStrip();
        bool colRail = WallPage == "Collections"; // v1.74 My Collections: a full-width plain rail
        if (_mutedWallApplied) avail = avail * (colRail ? 1 : 0.5) / MutedWallK - (colRail ? 24 : 0); // v1.61.1 Muted: a compact strip at the lower left (its own units are scaled)
        double want = _wallRow.ActualWidth + _wallRow.Margin.Left + _wallRow.Margin.Right;
        double width = Math.Min(Math.Max(WallPW * 2, avail), Math.Max(WallPW, want));
        // v1.63 a carousel (ring) is a whole number of cards wide: n steps less one gap, flush with the first and last card, so the row
        // never ends in a cut-off poster (1.62 at 4K Large: 897 units = 4.5 posters). At least three cards (one each side of the selected).
        int count = _wallItems.Count(b => b.Visibility == Visibility.Visible);
        _wallCards = 0;
        if (count >= 2 && !WallSingle && !colRail && _wallItems.FirstOrDefault() is { } f0)
        {
            double step = WallStep, gap = Math.Max(0, step - (f0.Width > 0 ? f0.Width : WallPW));
            int n = Math.Clamp((int)Math.Floor((Math.Max(WallPW * 2, avail) - 2 * WallRingRoom + gap) / step + 1e-6), Math.Min(3, count), count);
            // the ScrollViewer's own chrome (the theme's ScrollViewer padding, 8 units) sits between the clip and the view
            // v1.74 plus the focus outline's room at both ends (the ring is drawn 8 units outside the card; 1.63–1.73 cut it on the
            // outermost poster: the view ended exactly at the card edge)
            width = n * step - gap + 2 * WallRingRoom + WallScrollChrome();
            _wallCards = n * step - gap + 2 * WallRingRoom;
        }
        // v1.71 Muted layouts (the strip is right-aligned): Single poster is one card wide, so the poster sits in the lower-right corner with
        // the same right and bottom margins as the carousel's rightmost poster (1.70 kept the carousel's width: the poster sat at its left end)
        bool singleRight = WallSingle && _mtWallApplied && _wallItems.FirstOrDefault() is not null;
        // v1.72 plus the focus outline's room on both sides (1.71 made the view exactly one card wide, so the ring was cut left and right)
        if (singleRight) width = WallSingleCardW() + 2 * WallSingleRingRoom + WallScrollChrome();
        // the lone poster is flush with its one-card view (the row's side margins would make it scroll by a margin's width)
        // the carousel draws its neighbours at WallSideScale around their centres, so the rightmost visible poster ends inside its slot:
        // the lone poster takes the same right and bottom margins as that visible poster
        var inset = singleRight && _wallItems.FirstOrDefault() is { } c0
            ? new Thickness(0, 0, (1 - WallSideScale) / 2 * WallSingleCardW() - WallSingleRingRoom, (1 - WallSideScale) / 2 * (c0.Height > 0 ? c0.Height : c0.ActualHeight))
            : new Thickness(0);
        if (_wallClip.Margin != inset) _wallClip.Margin = inset;
        double side = singleRight ? WallSingleRingRoom : 14; // v1.72 the ring's room is the row's margin, so the poster stays where 1.71 put it
        if (Math.Abs(_wallRow.Margin.Left - side) > 0.1) _wallRow.Margin = new Thickness(side, _wallRow.Margin.Top, side, _wallRow.Margin.Bottom);
        if (Math.Abs(_wallClip.Width - width) > 0.5 || double.IsNaN(_wallClip.Width))
        {
            _wallClip.Width = width;
            Log.Info($"TV Wallpaper view: strip width {width:0} (avail {avail:0}, {(_wallCards > 0 ? $"{_wallCards:0} = whole cards" : "plain")}, view {_wallScroll?.ViewportWidth:0})");
        }
        if (_wallRing is not null) _wallRing.Inset = _wallCards > 0 ? WallRingRoom : 0;
        Dispatcher.BeginInvoke(() =>
        {
            if (_wallRing is null) return;
            // v1.63 the chrome is known only after layout: correct the clip so the view itself is the whole number of cards
            if (_wallCards > 0 && !WallSingle && _wallClip is { } wc && Math.Abs(wc.Width - (_wallCards + WallScrollChrome())) > 0.5) { wc.Width = _wallCards + WallScrollChrome(); wc.UpdateLayout(); }
            if (WallSingle && _mtWallApplied && _wallClip is { } sc && Math.Abs(sc.Width - (WallSingleCardW() + 2 * WallSingleRingRoom + WallScrollChrome())) > 0.5)
            {
                sc.Width = WallSingleCardW() + 2 * WallSingleRingRoom + WallScrollChrome(); sc.UpdateLayout();
                Log.Info($"TV Wallpaper view: Single poster at the lower right (strip {sc.Width:0} = one card)");
            }
            if (WallSingle && _mtWallApplied && _wallScroll is { HorizontalOffset: > 0.5 } ss) ss.ScrollToHorizontalOffset(0);
            if (_mtWallApplied) MtFitWallCap();
            _wallRing.Refresh(); // v1.61.2 ring or plain for the new width
            // v1.63 a new width (first layout, Muted's compact strip, the one-row header, UI size) re-anchors the selected poster on the
            // card grid: 1.62 kept the old position, so after a resize the selection could sit outside the row or a poster be cut off
            if (!_wallRing.Moving && _wallIndex >= 0 && Math.Abs(_wallRing.ViewWidth - _wallRingView) > 0.5) { _wallRingView = _wallRing.ViewWidth; WallScrollTo(_wallIndex, animate: false); }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Called whenever the TV pages change (UpdateTvEmptyStates): shows the strip for the page in the Wallpaper view and hides that page's own grid.</summary>
    private void RefreshWall()
    {
        var page = WallPage;
        UpdatePageViewButtons();
        if (page is null || !_tv)
        {
            if (_wallHost is { Visibility: not Visibility.Collapsed }) { _wallHost.Visibility = Visibility.Collapsed; Log.Info("TV Wallpaper view: off"); }
            if (_wallShade is not null) _wallShade.Visibility = Visibility.Collapsed;
            if (_colMembersHost is not null) _colMembersHost.Visibility = Visibility.Collapsed; // v1.73
            WallFooter(false);
            _wallBuilt = null;
            _wallArtEntry = null;
            if (_tv) RestorePageChrome();
            SyncMutedWall(); // v1.61.1
            SyncMinimalChrome(); // v1.58
            V81SyncContinue("page left"); // v1.81
            return;
        }
        EnsureWallHost();
        // the page's own body gives way to the strip (its toolbar stays)
        int count = WallItemCount(page);
        switch (page)
        {
            case "Library":
                TvLibraryScroll.Visibility = TvLibCarousel.Visibility = Visibility.Collapsed;
                break;
            case "Continue":
                TvContinueScroll.Visibility = TvContinueEmpty.Visibility = Visibility.Collapsed;
                break;
            case "Want" when GsPageShown:
                if (_gsScroll is not null) _gsScroll.Visibility = Visibility.Collapsed;
                if (GsHeadBox() is { } hb) hb.Visibility = Visibility.Collapsed;
                break;
            case "Want":
                TvWantScroll.Visibility = TvWantPanel.Visibility = Visibility.Collapsed;
                // v1.58 the toolbar spans the page (the hidden details column clipped it: From phone pushed the count and buttons off)
                if (Grid.GetColumnSpan(TvWantToolbar) != 2) { Grid.SetColumnSpan(TvWantToolbar, 2); Dispatcher.BeginInvoke(FitWantToolbar, DispatcherPriority.Loaded); }
                break;
            case "Collections":
                TvCollectionsScroll.Visibility = TvCollectionsSub.Visibility = TvCollectionsTitle.Visibility = Visibility.Collapsed;
                break;
        }
        _wallBar!.Visibility = page == "Continue" && !MutedOn ? Visibility.Visible : Visibility.Collapsed; // v1.61.3 Muted: Pick… are header actions
        // nothing to show: the page's own empty state where it has one (Library, Want to read), else a short message here
        string? empty = count > 0 ? null : page switch
        {
            "Continue" => "Nothing played yet, and Play Next is empty. Choose Pick from my library, or add a game from its menu (X › Play Next).",
            "Want" when GsPageShown => "Nothing saved yet. Find games on Discover and save them here.",
            "Collections" => "No collections yet.",
            _ => null,
        };
        bool ownEmpty = count == 0 && empty is null;
        _wallBody!.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _wallShade!.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _wallEmptyBox!.Visibility = empty is not null ? Visibility.Visible : Visibility.Collapsed;
        if (empty is not null) _wallEmptyText!.Text = empty;
        bool show = !ownEmpty || page == "Continue";
        if (!show) { _wallHost!.Visibility = Visibility.Collapsed; _wallShade!.Visibility = Visibility.Collapsed; WallFooter(false); V81SyncContinue("page hidden"); return; }
        WallFooter(!TvDetailsOpen && !TvSheetOpen && !TvSettingsOpen);
        if (_wallHost!.Visibility == Visibility.Collapsed) { _wallHost.Visibility = Visibility.Visible; Log.Info($"TV Wallpaper view: {WallShelfKey} {page} ({count} item(s))"); }
        string key = $"{WallShelfKey}:{page}:{WallSignature(page)}";
        if (key != _wallBuilt) BuildWall(page, key);
        SyncMutedWall(); // v1.61.1 Muted: compact strip, one-row header
        SyncColMembers(); // v1.73 My Collections' member row (hidden on the other pages)
        SyncMinimalChrome(); // v1.58 Minimal: header, toolbar and footer hidden, the strip above the title block
        V6PlaceLabels(); // v1.76
        V7PlaceSections(); // v1.77 Continue | Play Next labels
        V7SyncColFade(); // v1.77 My Collections: soft edges where tiles continue
        V7EnsureColFit(); // v1.77 an opened collection always gets its own fit (solo poster at the lower right)
        V6QueueStripGuard("refresh"); // v1.76 item 7: a Carousel page never ends up without posters in view
        V81SyncContinue("refresh"); // v1.81 Continue: the lead title at the lower left, the others as rows at the lower right
    }

    /// <summary>Back to the normal view: the parts the Wallpaper view hid on pages that are not rebuilt on every visit.</summary>
    private void RestorePageChrome()
    {
        if (Grid.GetColumnSpan(TvWantToolbar) != 1) { Grid.SetColumnSpan(TvWantToolbar, 1); Dispatcher.BeginInvoke(FitWantToolbar, DispatcherPriority.Loaded); } // v1.58
        TvCollectionsSub.Visibility = TvCollectionsTitle.Visibility = Visibility.Visible;
        if (TvCollectionsOpen) TvCollectionsScroll.Visibility = Visibility.Visible;
        if (_gsScroll is not null) _gsScroll.Visibility = Visibility.Visible;
        if (GsHeadBox() is { } hb) hb.Visibility = Visibility.Visible;
    }

    private Border? GsHeadBox() => _gsTitle?.Parent is StackPanel sp ? sp.Parent as Border : null;

    private int WallItemCount(string page) => page switch
    {
        "Library" => _tvLibrary.Count + (ColAddWanted ? 1 : 0) + (AlTileWanted ? 1 : 0), // v1.76 + Add games; v1.82 + Add game
        "Continue" => ContinueWallData().Count, // v1.73 recently played + Play Next
        "Want" when GsPageShown => _gdoc.Want.Count,
        "Want" => _wantCards.Count,
        "Collections" => OverviewTiles().Count, // v1.79 empty automatic collections hidden
        _ => 0,
    };

    /// <summary>What the strip shows, so it is rebuilt only when the list (or its order) changed.</summary>
    private string WallSignature(string page)
    {
        IEnumerable<string> ids = page switch
        {
            "Library" => _tvLibrary.Select(v => v.Id.ToString("N")[..8]).Append(ColAddWanted ? "+add" : "").Append(AlTileWanted ? "+local" : ""), // v1.76; v1.82
            "Continue" => ContinueWallData().Select(o => o is EntryViewModel v ? "e" + v.Id.ToString("N")[..8] : o is PlayNextRowViewModel r ? r.Id.ToString("N")[..8] + (r.Entry is null ? "x" : "") : ""),
            "Want" when GsPageShown => _gdoc.Want.Select(w => w.Id + (w.CoverFile ?? "")),
            "Want" => _wantCards.Select(c => c.VnId + (c.Cover is null ? "" : "c")),
            "Collections" => OverviewTiles().Select(t => $"{t.Id}:{t.Name}:{t.Count}:{t.Pinned}"),
            _ => [],
        };
        int h = 17;
        int n = 0;
        foreach (var s in ids) { h = unchecked(h * 31 + StringComparer.Ordinal.GetHashCode(s)); n++; }
        return $"{n}:{h:x}";
    }

    private void BuildWall(string page, string key)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        object? keep = _wallIndex >= 0 && _wallIndex < _wallItems.Count ? _wallItems[_wallIndex].DataContext : null;
        int keepAt = keep is null ? -1 : _wallIndex; // v1.79
        bool hadFocus = page == "Collections" && _wallRow!.IsKeyboardFocusWithin; // v1.79 a rebuilt overview keeps focus on its rail
        _wallRow!.Children.Clear();
        _wallItems.Clear();
        _wallFaces.Clear(); _wallRealized.Clear();
        _wallBuilt = key;
        if (_wallRing is not null) { _wallRing.NoWrap = page == "Collections"; _wallRing.SnapPlain = page == "Collections"; } // v1.74 a plain rail (no carousel wrap); v1.77 resting on whole tiles
        switch (page)
        {
            case "Library":
                foreach (var vm in _tvLibrary) AddWallItem(vm, "cover", () => WallCoverFace(nameof(EntryViewModel.Cover), nameof(EntryViewModel.Title), entryBadges: true), vm.Title);
                V6AddColTile(); // v1.76 an opened manual collection ends in + Add games
                AlAddTile(); // v1.82 the whole library ends in + Add game (a UI action, never a game)
                break;
            case "Continue":
                // v1.73 recently played first (newest first, any status), then the Play Next rows not already shown (1.56–1.72: Play Next only,
                // so a title played today never appeared here unless it was queued)
                foreach (var o in ContinueWallData())
                {
                    if (o is EntryViewModel rv) AddWallItem(rv, "cover", () => WallCoverFace(nameof(EntryViewModel.Cover), nameof(EntryViewModel.Title), entryBadges: true), $"Recently played: {rv.Title}");
                    else if (o is PlayNextRowViewModel row) AddWallItem(row, "qposter", () => WallCoverFace(nameof(PlayNextRowViewModel.Cover), nameof(PlayNextRowViewModel.Title)), $"Play Next {row.Position}: {row.Title}");
                }
                break;
            case "Want" when GsPageShown:
                foreach (var w in _gdoc.Want)
                {
                    var card = GsCardFor(w.Id, w.Title, w.Year, w.Note, w.CoverUrl, null, w.CoverFile);
                    AddWallItem(card, "gscard", () => WallCoverFace(nameof(GsCard.Cover), nameof(GsCard.Title)), card.Title);
                }
                break;
            case "Want":
                foreach (var c in _wantCards) AddWallItem(c, "wcover", () => WallCoverFace(nameof(WantCard.Cover), nameof(WantCard.Title)), c.Title);
                break;
            case "Collections":
                // v1.73 a tile with its name and count below it (TvColWallCard), poster-wide, so the strip keeps the posters' rhythm
                foreach (var t in OverviewTiles()) // v1.79 empty automatic collections hidden (they return when a game matches)
                {
                    var ct = t;
                    AddWallItem(ct, "colcard", () => ColWallFace(ct), $"{ct.Name}, {(ct.Count == 0 && ct.Id is not null && !ColAutomatic(ct) ? "0 games" : CollectionMosaic.CountText(ct.Count))}{(ct.Pinned ? ", pinned" : "")}{(ct.Showing ? ", showing" : "")}",
                        nativeW: ColTileW, nativeH: ColTileH + ColCapRowH, style: "TvColWallCard");
                }
                // v1.74 the rail ends in + New (the page's create action), the same size as its neighbours
                AddWallItem(ColNewTile.Instance, "colnew", ColNewFace, "New collection", nativeW: ColTileW, nativeH: ColTileH + ColCapRowH, style: "TvColNewCard");
                _wallItems[^1].Margin = new Thickness(0);
                break;
        }
        // v1.61.3 the strip's height follows its cards (My Collections' cards are a step taller than posters)
        double clipH = (_wallItems.FirstOrDefault()?.Height ?? WallPH) + 44;
        if (Math.Abs(_wallClip!.Height - clipH) > 0.5) _wallClip.Height = clipH;
        _wallRow.UpdateLayout();
        FitWallStrip();
        WallRealize(); // the faces in view (more follow the scroll position)
        // the same title stays selected (by identity, else by id)
        int at = keep is null ? -1 : _wallItems.FindIndex(b => ReferenceEquals(b.DataContext, keep) || SameWallItem(b.DataContext, keep));
        _wallIndex = at >= 0 ? at : Math.Clamp(WallCurrentIndex(page), 0, Math.Max(0, _wallItems.Count - 1));
        // v1.79 the selected collection left the overview (an automatic one became empty): its neighbour, never the + New tile
        if (at < 0 && page == "Collections" && keep is CollectionTile gone && keepAt >= 0)
        {
            int last = Math.Max(0, _wallItems.Count - 2);
            _wallIndex = Math.Clamp(keepAt, 0, last);
            if (_wallItems.Count > _wallIndex && _wallItems[_wallIndex].DataContext is CollectionTile nt) _tvColLast = nt.Id;
            Log.Info($"v1.79 My Collections: '{gone.Name}' is empty and hidden; selection moves to {(_wallItems.Count > _wallIndex && _wallItems[_wallIndex].DataContext is CollectionTile st ? st.Name : "the next tile")}");
        }
        if (_wallItems.Count == 0) _wallIndex = -1;
        MarkWallSelected();
        UpdateWallCaption();
        WallScrollTo(_wallIndex, animate: false);
        _wallSingleKey = null; ApplyWallPresentation(); // v1.61.3 this page's own presentation (a new strip starts as a carousel)
        WarmWallFaces(key); // v1.61.3
        SyncColMembers(force: true); // v1.73 My Collections: the selected collection's titles
        if (hadFocus && _wallItems.Count > 0)
            Dispatcher.BeginInvoke(() =>
            {
                if (PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: true } now && !ReferenceEquals(now, this) && !_wallRow!.IsAncestorOf(now) && _wallItems.All(x => !ReferenceEquals(x, now))) return; // focus went somewhere on purpose
                if (_wallIndex >= 0 && _wallIndex < _wallItems.Count && WallOn) { FocusWall(null, "overview rebuilt"); Log.Info($"v1.79 My Collections: overview rebuilt; focus on {PadNavigator.DescribeFocus(this)}"); }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        Log.Info($"TV Wallpaper view: {WallShelfKey} {page} strip built, {_wallItems.Count} poster(s), selected {_wallIndex + 1} ({sw.ElapsedMilliseconds} ms)");
    }

    private static bool SameWallItem(object? a, object? b) => (a, b) switch
    {
        (EntryViewModel x, EntryViewModel y) => x.Id == y.Id,
        (PlayNextRowViewModel x, PlayNextRowViewModel y) => x.Id == y.Id,
        (WantCard x, WantCard y) => x.VnId == y.VnId,
        (GsCard x, GsCard y) => x.Id == y.Id,
        (CollectionTile x, CollectionTile y) => x.Id == y.Id,
        (ColNewTile, ColNewTile) => true,
        (LibAddTile, LibAddTile) => true, // v1.82
        _ => false,
    };

    /// <summary>The page's own current item (where the other views are): the selected game, the shown saved title, the last tile…</summary>
    private int WallCurrentIndex(string page)
    {
        Func<object?, bool> match = page switch
        {
            "Library" => o => o is EntryViewModel v && v.Id == _vm.Selected?.Id,
            "Continue" => o => o is PlayNextRowViewModel r && (r.Id == _tvQueueLast || r.Entry is { } e && e.Id == _vm.Selected?.Id) || o is EntryViewModel v && v.Id == _vm.Selected?.Id,
            "Want" when GsPageShown => o => o is GsCard c && c.Id == _gsFocusId.GetValueOrDefault(TvTab.Want),
            "Want" => o => o is WantCard c && ReferenceEquals(c, _want),
            "Collections" => o => o is CollectionTile t && t.Id == _tvColLast,
            _ => _ => false,
        };
        // Continue: a remembered queue row wins over the selected game (both may be in the queue)
        if (page == "Continue" && _tvQueueLast is Guid ql && _wallItems.FindIndex(b => b.DataContext is PlayNextRowViewModel r && r.Id == ql) is var qi and >= 0) return qi;
        return Math.Max(0, _wallItems.FindIndex(b => match(b.DataContext)));
    }

    private UIElement WallCoverFace(string coverPath, string titlePath, bool entryBadges = false)
    {
        var title = new TextBlock { FontFamily = (FontFamily)FindResource("SerifHeadingFont"), FontStyle = FontStyles.Italic, FontSize = 21, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14), Foreground = (Brush)FindResource("MutedBrush") };
        title.SetBinding(TextBlock.TextProperty, new Binding(titlePath));
        // v1.57 a tile-sized copy owned by the face (Controls.TileImage): the strip no longer keeps every cover's render copy alive
        var img = new Controls.TileImage { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Controls.TileImage.PictureProperty, new Binding(coverPath));
        var g = new Grid { Children = { title, img } };
        if (entryBadges) { g.Children.Add(DemoRibbonFor(0.5, 92)); g.Children.Add(CarouselFavoriteBadge()); }
        return g;
    }

    // v1.57 virtualized faces: every poster keeps its slot (a sized, focusable button: navigation, focus restore and scrolling are
    // unchanged), but its face (image binding, badges) exists only near the viewport. v1.56 built all of them up front.
    private readonly Dictionary<Button, Func<UIElement>> _wallFaces = new();
    private readonly HashSet<Button> _wallRealized = new();
    private const int WallRealizeAhead = 6, WallKeepAhead = 18;

    private void AddWallItem(object data, string tag, Func<UIElement> makeFace, string name, double scale = 1, double nativeW = WallPW, double nativeH = WallPH, string style = "TvRailCard")
    {
        Func<UIElement> factory = () =>
        {
            var face = makeFace();
            // a larger tile (My Collections) is scaled inside the button: a LayoutTransform on the button would clip its focus ring
            if (Math.Abs(scale - 1) > 0.001 && face is FrameworkElement fe) { fe.Width = nativeW; fe.Height = nativeH; face = new Viewbox { Stretch = Stretch.Uniform, Child = fe }; }
            return face;
        };
        var b = new Button { Style = (Style)FindResource(style), Tag = tag, DataContext = data, Width = nativeW * scale, Height = nativeH * scale, Margin = new Thickness(0, 0, WallGap, 0) };
        _wallFaces[b] = factory;
        AutomationProperties.SetName(b, name);
        b.Click += (_, e) => WallClicked(b);
        b.GotFocus += (_, _) => { if (_wallItems.Contains(b)) WallFocused(b, "focus"); };
        _wallRow!.Children.Add(b);
        _wallItems.Add(b);
    }

    private void MarkWallSelected()
    {
        for (int i = 0; i < _wallItems.Count; i++) AutomationProperties.SetItemStatus(_wallItems[i], i == _wallIndex ? "selected" : "");
    }

    /// <summary>A poster got focus (D-pad, keyboard, mouse or a restore): it becomes the page's selection; the scene follows once it rests.</summary>
    private void WallFocused(FrameworkElement f, string how)
    {
        int i = _wallItems.IndexOf(f as Button ?? new Button());
        if (i < 0) return;
        bool moved = i != _wallIndex;
        if (moved) { _wallMovedAt = Environment.TickCount64; _wallMovedTo = i; } // a click that focused this poster only selects it
        _wallIndex = i;
        if (!_wallRealized.Contains(f as Button ?? new Button())) WallRealize(); // v1.57 a focus restore far from the view
        if (moved) MarkWallSelected();
        ApplyWallPresentation(animate: moved); // v1.61.3 Carousel faces / Single poster in the first slot (per page)
        UpdateWallCaption();
        WallScrollTo(i, animate: moved);
        long now = Environment.TickCount64;
        bool rapid = moved && now - _wallLastMove < 470;
        if (moved) _wallLastMove = now;
        switch (f.DataContext)
        {
            case EntryViewModel vm:
                _tvFocus = (vm.Id, "cover");
                if (WallPage == "Library") _libWallSel[WallShelfKey] = vm.Id; // v1.61.3 the Library tab's own selection
                foreach (var nearby in _wallItems.Skip(Math.Max(0, i - 4)).Take(10).Select(b => b.DataContext).OfType<EntryViewModel>()) RequestSteamCover(nearby);
                if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm; // the scene, Details and the game menu follow (rapid moves wait to rest)
                QueueDetailsPrefetch(vm);
                break;
            case PlayNextRowViewModel row:
                _tvFocus = (row.Id, "qposter"); _tvQueueLast = row.Id;
                if (row.Entry is { } qvm && !ReferenceEquals(_vm.Selected, qvm)) _vm.Selected = qvm;
                break;
            case WantCard wc:
                _tvFocus = (null, "wcover");
                if (!ReferenceEquals(_want, wc)) WallSettle(rapid, () => { if (ReferenceEquals(WallSelectedData, wc) && !ReferenceEquals(_want, wc)) ShowWant(wc, keepScroll: true); });
                break;
            case GsCard gc:
                _gsFocusId[TvTab.Want] = gc.Id;
                GsArtFollow(gc); // waits for focus to settle (140 ms) itself
                break;
            case ColNewTile:
                SyncColMembers(); // v1.74 the header says what + New does
                break;
            case CollectionTile t:
                _tvColLast = t.Id;
                SyncColMembers(); // v1.73
                var art = t.Games.OrderByDescending(g => g.EffectiveLastPlayedUtc ?? DateTime.MinValue).FirstOrDefault();
                if (!ReferenceEquals(art, _wallArtEntry))
                {
                    _wallArtEntry = art;
                    WallSettle(rapid, () => { if (ReferenceEquals(WallSelectedData, t) || WallSelectedData is CollectionTile ct && ct.Id == t.Id) UpdateTvArtForSelection(); });
                }
                break;
        }
        if (moved && how != "restore") Log.Info($"TV Wallpaper view: {i + 1} of {_wallItems.Count} '{WallTitleOf(f.DataContext)}' ({how})");
        if (DebugHooks && f is Button db && db.Template?.FindName("Ring", db) is FrameworkElement ring) Log.Info($"Debug wall focus: IsFocused {db.IsFocused}, kb {db.IsKeyboardFocused}, ring opacity {ring.Opacity}, ring size {ring.ActualWidth:0}x{ring.ActualHeight:0}");
        QueueTvHints();
    }

    private object? WallSelectedData => _wallIndex >= 0 && _wallIndex < _wallItems.Count ? _wallItems[_wallIndex].DataContext : null;

    /// <summary>Selection-driven work that is heavier than the caption: at once for a single press, after a short rest while a direction is held.</summary>
    private void WallSettle(bool rapid, Action run)
    {
        _wallSettle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(ArtSettleMs), DispatcherPriority.Background, (_, _) => { _wallSettle!.Stop(); (_wallSettle.Tag as Action)?.Invoke(); }, Dispatcher);
        _wallSettle.Stop();
        if (!rapid) { _wallSettle.Tag = null; run(); return; }
        _wallSettle.Tag = run;
        _wallSettle.Start();
    }

    private static string WallTitleOf(object? o) => o switch
    {
        EntryViewModel v => v.Title, PlayNextRowViewModel r => r.Title, WantCard c => c.Title, GsCard g => g.Title, CollectionTile t => t.Name, ColNewTile => "New collection",
        LibAddTile => "Add a game from this PC", _ => "", // v1.82
    };

    private void UpdateWallCaption()
    {
        if (_wallTitle is null) return;
        var o = WallSelectedData;
        string line = "";
        switch (o)
        {
            case EntryViewModel v when WallPage == "Continue": line = RecentPlays.Meta(v.Model, DateTime.UtcNow) ?? WallEntryLine(v); break; // v1.73 "Today · 2 min session"
            case EntryViewModel v: line = WallEntryLine(v); break;
            case PlayNextRowViewModel r:
                line = r.Entry is { } e ? WallEntryLine(e) : r.StateLabel;
                line = (_vm.PlayNext.Count > 1 ? $"Play Next · {r.Position} of {_vm.PlayNext.Count}" : "Play Next") + (line.Length > 0 ? " · " + line : ""); // v1.73 the queue's own numbering; v1.77 always named
                break;
            case WantCard c:
                line = string.Join(" · ", new[] { c.Item.Released?.Length >= 4 ? c.Item.Released[..4] : null, c.StateText.Length > 0 ? c.StateText : "Saved" }.Where(x => !string.IsNullOrEmpty(x)));
                break;
            case GsCard g: line = string.Join(" · ", new[] { g.Line, GsPlayText(g) }.Where(x => !string.IsNullOrEmpty(x))); break;
            case CollectionTile t: line = CollectionMosaic.CountText(t.Count) + (t.Rule is { } rule ? $" · {rule}" : ""); break;
            case LibAddTile: line = "Choose the folder an installed visual novel is in"; break; // v1.82
        }
        _wallTitle.Text = WallTitleOf(o);
        _wallLine!.Text = line;
        _wallLine.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // v1.77 the opened collection's Add games tile keeps the selected game's actions too (the caption above already shows that game)
        var subject = o is ColAddTile && ColView ? V6CapSubject() : o;
        bool cont = subject is PlayNextRowViewModel || subject is EntryViewModel && WallPage == "Continue";
        bool entry = _mutedWallApplied && subject is EntryViewModel; // v1.61.1 Muted: Details and Play beside a library title too
        _wallActions!.Visibility = cont || entry ? Visibility.Visible : Visibility.Collapsed;
        if (cont) _wallPlay!.IsEnabled = subject is PlayNextRowViewModel { CanPlay: true } || subject is EntryViewModel;
        else if (entry) _wallPlay!.IsEnabled = true;
        if (AlTileCaption()) { } // v1.82 the Add game tile: Choose folder in the actions' place
        _wallCaption!.Visibility = o is null ? Visibility.Collapsed : Visibility.Visible;
        WallPlaceCaption();
        UpdateMinCaption(); // v1.58
        MtUpdateWallCap(); // v1.69 muted TEST
    }

    /// <summary>"Reading · 7 h 36 min" (VN Library) or "12 h 40 min played" (Game Shelf), as the mockups show.</summary>
    private static string WallEntryLine(EntryViewModel v)
    {
        string? play = v.CoverPlayDisplayText;
        if (v.HasStatus && !string.IsNullOrEmpty(play)) return $"{v.StatusText} · {play}";
        if (v.HasStatus) return v.StatusText;
        if (!string.IsNullOrEmpty(play)) return play!.Contains("played", StringComparison.OrdinalIgnoreCase) ? play : $"{play} played";
        return v.EditionCue ?? "Not played yet";
    }

    private string? GsPlayText(GsCard g) => GameEntryFor(g.Id) is { } e ? WallEntryLine(e) : null;

    // ---------- scrolling ----------

    /// <summary>Keeps the selected poster in view with one poster of context on each side (a short glide; Motion Off jumps).</summary>
    private Controls.RingStrip? _wallRing;
    private double _wallRingView = -1, _wallCards;
    private double WallScrollChrome() => _wallScroll is { ActualWidth: > 0, ViewportWidth: > 0 } sv ? Math.Max(0, sv.ActualWidth - sv.ViewportWidth) : 0;
    private double WallStep => _wallItems.FirstOrDefault() is { } f0 ? (f0.Width > 0 ? f0.Width : WallPW) + f0.Margin.Right : WallPW + WallGap;

    private void WallScrollTo(int i, bool animate)
    {
        if (_wallScroll is null || i < 0 || i >= _wallItems.Count) return;
        _wallScroll.UpdateLayout();
        if (WallSingle && _mtWallApplied) { StopWallGlide(); _wallRing?.Stop(); if (_wallScroll.HorizontalOffset != 0) _wallScroll.ScrollToHorizontalOffset(0); return; } // v1.71 the lone poster fills its one-card view
        if (_wallRing is not null) // v1.61.2 one engine for every move (keyboard, controller, click, drag): the short way round a ring
        {
            double st = WallStep, vw = _wallScroll.ViewportWidth;
            if (vw <= 0) return;
            StopWallGlide();
            _wallRing.EnsureVisible(i, Math.Min(st, Math.Max(0, (vw - 2 * _wallRing.Inset - st) / 2)), animate && Animate && !DebugNoFx("wallglide"));
            return;
        }
        var b = _wallItems[i];
        double step = (b.ActualWidth > 0 ? b.ActualWidth : WallPW) + WallGap;
        double left = _wallRow!.Margin.Left + i * step, right = left + step - WallGap;
        double view = _wallScroll.ViewportWidth, off = _glideTarget();
        if (view <= 0) return;
        double pad = Math.Min(step, Math.Max(0, (view - step) / 2));
        double to = off;
        if (left - pad < off) to = left - pad;
        else if (right + pad + _wallRow.Margin.Right > off + view) to = right + pad + _wallRow.Margin.Right - view;
        to = Math.Clamp(to, 0, Math.Max(0, _wallScroll.ExtentWidth - view));
        if (Math.Abs(to - _wallScroll.HorizontalOffset) < 0.5) { StopWallGlide(); return; }
        if (!animate || !Animate || DebugNoFx("wallglide")) { StopWallGlide(); _wallScroll.ScrollToHorizontalOffset(to); return; }
        _wallGlideTo = to;
        _wallGlide ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) =>
        {
            double cur = _wallScroll.HorizontalOffset, d = _wallGlideTo - cur;
            if (Math.Abs(d) < 1) { _wallScroll.ScrollToHorizontalOffset(_wallGlideTo); StopWallGlide(); return; }
            _wallScroll.ScrollToHorizontalOffset(cur + d * 0.32);
        }, Dispatcher);
        _wallGlide.Tag = true;
        _wallGlide.Start();

        double _glideTarget() => _wallGlide is { IsEnabled: true } ? _wallGlideTo : _wallScroll.HorizontalOffset;
    }

    private void StopWallGlide() => _wallGlide?.Stop();

    /// <summary>v1.63 verification: the posters drawn in the strip's view (left..right in view units, render transforms included):
    /// "complete N, partial M, view W, selected #i complete|partial|hidden; lefts a,b,c; partial: title@x..x2".</summary>
    private string DescribeWallRow()
    {
        if (_wallScroll is null || _wallItems.Count == 0) return "no strip";
        double view = _wallScroll.ViewportWidth;
        var full = new List<(double L, double R, int I)>(); var part = new List<string>();
        string selState = "hidden";
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            if (!b.IsVisible || b.ActualWidth <= 0) continue;
            Rect r;
            try { r = b.TransformToAncestor(_wallScroll).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight)); } catch (InvalidOperationException) { continue; }
            if (r.Right <= 0.5 || r.Left >= view - 0.5) continue;
            bool complete = r.Left >= -0.5 && r.Right <= view + 0.5;
            if (complete) full.Add((r.Left, r.Right, i)); else part.Add($"'{WallTitleOf(b.DataContext)}'@{r.Left:0}..{r.Right:0}");
            if (i == _wallIndex) selState = complete ? "complete" : "partial";
        }
        full.Sort((a, c) => a.L.CompareTo(c.L));
        var centres = full.Select(f => (f.L + f.R) / 2).ToList();
        var steps = centres.Zip(centres.Skip(1), (a, c) => c - a).ToList();
        string even = steps.Count == 0 ? "n/a" : steps.Max() - steps.Min() < 1 ? $"even {steps[0]:0}" : $"UNEVEN {string.Join("/", steps.Select(x => x.ToString("0")))}";
        return $"complete {full.Count}, partial {part.Count}, view {view:0}, selected #{_wallIndex + 1} '{WallTitleOf(WallSelectedData)}' {selState}; spacing {even}; order {string.Join(",", full.Select(f => f.I + 1))}; first left {(full.Count > 0 ? full[0].L : 0):0}, last right {(full.Count > 0 ? full[^1].R : 0):0}" +
               (part.Count > 0 ? $"; partial: {string.Join(", ", part)}" : "") + $"; caption '{_wallTitle?.Text}'";
    }

    // ---------- focus ----------

    /// <summary>Focus the strip's selected poster (or <paramref name="data"/>'s); false when the Wallpaper view isn't showing posters.</summary>
    private bool FocusWall(object? data = null, string how = "restore")
    {
        if (!WallOn) return false;
        RefreshWall();
        if (V81SceneOn) return V81Focus(data, null, how); // v1.81 the Continue scene
        if (_wallItems.Count == 0 || _wallHost is not { IsVisible: true } && _wallHost?.Visibility != Visibility.Visible) return false;
        int i = data is null ? _wallIndex : _wallItems.FindIndex(b => ReferenceEquals(b.DataContext, data) || SameWallItem(b.DataContext, data));
        if (i < 0) i = Math.Clamp(_wallIndex, 0, _wallItems.Count - 1);
        var b = _wallItems[i];
        WallReveal(b); // v1.61.3
        TvRoot.UpdateLayout();
        PadNavigator.SetFocus(b);
        WallFocused(b, how);
        return true;
    }

    /// <summary>FocusTvGame / FocusQueue in the Wallpaper view: Library and Continue posters (by game or Play Next row), Continue's Pick button.</summary>
    private bool WallFocusFor(EntryViewModel? vm, string part, Guid? rowId = null)
    {
        var page = WallPage;
        if (page == "Continue" && V81FocusFor(vm, part, rowId)) return true; // v1.81 the Continue scene
        if (part == "colmember" && page == "Collections") return ColMemberRestore(vm); // v1.73 back to the collection's title
        if (page is not ("Library" or "Continue")) return false;
        if (part is "walldetails" or "wallplay")
        {
            // v1.61.1 back from Details / the launch menu opened from the caption: that button, on the same title
            object? sel = page == "Library" ? vm : ContinueWallFind(vm, rowId);
            if (!FocusWall(sel, "restore")) return false;
            var btn = part == "walldetails" ? _wallDetails : _wallPlay;
            if (btn is { IsVisible: true, IsEnabled: true }) { TvRoot.UpdateLayout(); PadNavigator.SetFocus(btn); OnTvFocus(btn); }
            return true;
        }
        if (page == "Continue" && part == "pick")
        {
            EnsureWallHost(); RefreshWall();
            var pick = _wallBar!.Children.OfType<Button>().First(b => b.Tag is "pick");
            PadNavigator.SetFocus(pick); OnTvFocus(pick); return true;
        }
        object? data = page == "Library" ? vm : ContinueWallFind(vm, rowId);
        if (FocusWall(data)) return true;
        if (page == "Continue" && ContinueWallData().Count == 0 && TvHeadPickLib.IsVisible) { PadNavigator.SetFocus(TvHeadPickLib); OnTvFocus(TvHeadPickLib); return true; } // v1.61.3 Muted
        if (page == "Continue" && ContinueWallData().Count == 0 && _wallBar is { IsVisible: true })
        {
            var pick = _wallBar.Children.OfType<Button>().First(b => b.Tag is "pick");
            PadNavigator.SetFocus(pick); OnTvFocus(pick); return true;
        }
        return false;
    }

    private bool InWall(FrameworkElement? f) => f is not null && _wallHost is { Visibility: Visibility.Visible } && _wallRow!.IsAncestorOf(f);
    private bool InWallActions(FrameworkElement? f) => f is not null && _wallActions is { IsVisible: true } && _wallActions.IsAncestorOf(f);

    /// <summary>The page toolbar above the strip (Up from a poster goes there; Down from it comes back).</summary>
    private FrameworkElement? WallToolbar(string page) => page switch
    {
        "Library" => TvFilterBar,
        "Continue" => _wallBar,
        "Want" when GsPageShown => _gsBar,
        "Want" => TvWantToolbar,
        "Collections" => TvCollectionsToolbar,
        _ => null,
    };

    private void FocusWallToolbar(string page)
    {
        if (WallToolbar(page) is not { } bar) return;
        var items = PadNavigator.Collect(bar, null).Where(x => x.IsVisible).ToList();
        if (items.Count == 0) { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); return; }
        var last = _wallBarLast.GetValueOrDefault($"{WallShelfKey}:{page}");
        // the View button by default (the control that brought the user here), else the first
        var target = last is not null && items.Contains(last) ? last
            : items.FirstOrDefault(x => x.Tag is "libview" or "wview" or "colview" or "qview" or "gsview") ?? items[0];
        PadNavigator.SetFocus(target);
        OnTvFocus(target);
        Log.Info($"TV Wallpaper view: Up → toolbar ({AutomationProperties.GetName(target)})");
    }

    // ---------- input ----------

    /// <summary>Controller and arrow keys while the Wallpaper view shows: the strip, its Continue actions, and Down from the toolbar.</summary>
    private bool WallPad(FrameworkElement? f, NavCommand cmd)
    {
        var page = WallPage;
        if (DebugHooks && cmd is NavCommand.Left or NavCommand.Right && f is not null && _wallRow?.IsAncestorOf(f) == true)
            Log.Info($"Debug wallpad: {cmd} page {page ?? "none"}, host {_wallHost?.Visibility}, in strip {InWall(f)}, item {_wallItems.IndexOf(f as Button) + 1} of {_wallItems.Count}, ring {_wallRing?.Ring}");
        if (page is null || _wallHost is not { Visibility: Visibility.Visible }) return false;
        if (V81Pad(f, cmd)) return true; // v1.81 the Continue scene
        if (MinimalPad(f, cmd)) return true; // v1.58 Minimal
        if (f is null) return false;
        if (V6ColPad(f, cmd)) return true; // v1.76 an opened collection: X = its actions, A on + Add games
        if (InColMembers(f)) return ColMembersPad(f, cmd); // v1.73 My Collections: the selected collection's titles
        if (InColHead(f)) return ColHeadPad(f, cmd); // v1.74 its header actions
        if (InWall(f) && cmd == NavCommand.Down && page == "Collections") return ColMembersDown(); // v1.73
        if (InWall(f))
        {
            int i = _wallItems.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right:
                    int to = i + (cmd == NavCommand.Right ? 1 : -1);
                    // v1.62 across the ring's seam: the last and first posters are drawn side by side (ring), and Single poster wraps the
                    // same way, so Right on the last selects the first and Left on the first the last (1.61.2–1.61.3 stopped there:
                    // the visible neighbour couldn't be reached in that direction; going all the way round the other way could)
                    int n = _wallItems.Count;
                    if ((to < 0 || to >= n) && n > 1 && _wallRing is { } wr && (wr.Ring || wr.Suspended))
                    {
                        to = (to + n) % n;
                        Log.Info($"TV Wallpaper view: {cmd} wraps {i + 1} → {to + 1} of {n} ({(wr.Suspended ? "single poster" : "ring")})");
                    }
                    if (to == i) return true; // one poster: nothing to move to
                    if (to >= 0 && to < _wallItems.Count)
                    {
                        var b = _wallItems[to];
                        WallReveal(b); // v1.61.3 Single poster: the next title takes the one slot
                        PadNavigator.SetFocus(b);
                        WallFocused(b, cmd.ToString());
                        Cue(UiCue.Navigate, "wallpaper strip");
                    }
                    else if (cmd == NavCommand.Right && _wallActions!.IsVisible && _wallPlay!.IsEnabled) { PadNavigator.SetFocus(_wallPlay); QueueTvHints(); }
                    else if (cmd == NavCommand.Right && _wallActions!.IsVisible) { PadNavigator.SetFocus(_wallDetails!); QueueTvHints(); }
                    return true;
                case NavCommand.Up:
                    // v1.61.3 the header (1.61.2 Muted opened Browse): Muted goes to the open page's tab unless a search row is open under the
                    // header (then that row, and Up again the header); the other themes keep their page toolbar between header and strip
                    if (MutedOn && !(page is "Library" or "Want" && WallToolbar(page) is { IsVisible: true } sb && PadNavigator.Collect(sb, null).Any(x => x.IsVisible && x is TextBox)))
                    { WallUpToHeader(page); return true; }
                    FocusWallToolbar(page);
                    return true;
                case NavCommand.Down:
                    // v1.61.1 Muted: the caption's Details / Play are below the strip
                    if (_mutedWallApplied && _wallActions!.IsVisible && WallActs().FirstOrDefault() is { } first) { PadNavigator.SetFocus(first); Cue(UiCue.Navigate, "wallpaper actions"); QueueTvHints(); }
                    return true; // the strip is the bottom row
                case NavCommand.Accept:
                    WallActivate((Button)f, "A");
                    return true;
                case NavCommand.Details:
                    WallDetailsSelected(f, "Y");
                    return true;
                case NavCommand.Menu:
                    WallMenu(f);
                    return true;
                case NavCommand.Back:
                    WallBack(f, page);
                    return true;
            }
            return false;
        }
        if (InWallActions(f))
        {
            var acts = WallActs();
            int at = acts.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left: if (at > 0) PadNavigator.SetFocus(acts[at - 1]); else FocusWall(); return true;
                case NavCommand.Right:
                    if (at >= 0 && at < acts.Count - 1) PadNavigator.SetFocus(acts[at + 1]);
                    else if (_mtWallApplied) FocusWall(null, "Right from the actions"); // v1.73 the poster row is to their right
                    return true;
                case NavCommand.Up: if (_mutedWallApplied) FocusWall(null, "Up from the actions"); else FocusWallToolbar(page); return true; // v1.61.1 Muted: the strip is above them
                case NavCommand.Down: return true; // v1.80.1 the 1.79 home again: the caption is at the bottom, nothing below the actions
                case NavCommand.Back: FocusWall(); return true;
                case NavCommand.Details: WallDetailsSelected(f, "Y"); return true;
                case NavCommand.Menu: if (_wallItems.ElementAtOrDefault(_wallIndex) is { } sel) WallMenu(sel); return true;
            }
            return false; // A presses the button
        }
        if (cmd == NavCommand.Down && WallToolbar(page) is { } bar && bar.IsAncestorOf(f) && _wallItems.Count > 0 && _wallBody!.IsVisible)
        {
            // Down from the toolbar: its wrapped second line first, else the poster focused last
            var line = PadNavigator.Move(bar, cmd, null, (_, _) => { });
            if (line is not null) { OnTvFocus(line); return true; }
            _wallBarLast[$"{WallShelfKey}:{page}"] = f;
            FocusWall(null, "Down from the toolbar");
            Log.Info($"TV Wallpaper view: Down from the toolbar → {PadNavigator.DescribeFocus(this)}");
            return true;
        }
        return false;
    }

    private void WallClicked(Button b)
    {
        // a click on another poster selects it (the wallpaper follows); a click on the selected one opens it
        int i = _wallItems.IndexOf(b);
        // the press focused it first (GotFocus ran before Click): it became the selection just now, so this click only selects
        bool justSelected = _wallMovedTo == i && Environment.TickCount64 - _wallMovedAt < 400;
        if (i != _wallIndex || justSelected)
        {
            if (i != _wallIndex) { PadNavigator.SetFocus(b); WallFocused(b, "click"); }
            Log.Info($"TV Wallpaper view: click selects '{WallTitleOf(b.DataContext)}' (a second click opens it)");
            return;
        }
        if (MinChrome && _minTitles) { CloseMinTitles("click on the selected poster"); return; } // v1.58.1 chooses it (never a launch)
        if (MinChrome) { _minGuardUntil = 0; MinFocusButton(_minDetails!, "click on the selected poster"); return; } // v1.58 never launches from a poster
        WallActivate(b, "click");
    }

    /// <summary>A / Enter / click on the selected poster: the page's own action.</summary>
    private void WallActivate(Button b, string how)
    {
        switch (b.DataContext)
        {
            case EntryViewModel vm: TvCoverAccept(vm, b); break;
            case PlayNextRowViewModel row when row.Entry is { } e && row.CanPlay: Launch(e, "TV Mode Play Next (Wallpaper view)"); break;
            case PlayNextRowViewModel row: OpenTvGameMenu(b); break;
            case WantCard c: if (!ReferenceEquals(_want, c)) ShowWant(c, keepScroll: true); OpenWantDetails(c, $"Wallpaper view {how}"); break;
            case GsCard g: OpenGsDetailsForCard(g, b, $"Wallpaper view {how}"); break;
            case CollectionTile t: EnterTvCollection(t.Id); break;
            case ColAddTile: OpenAddGames(b, how); break; // v1.76
            case LibAddTile: OpenAddLocal(b, $"Add game tile ({how})"); break; // v1.82 straight to the folder browser
            case ColNewTile: // v1.74 the existing create-and-name flow; the new collection becomes the rail's selection
                {
                    Log.Info($"My Collections: + New ({how})");
                    var before = _vm.Collections.Items.Select(c => c.Id).ToHashSet();
                    TvColNew_Click(b, new RoutedEventArgs());
                    if (_vm.Collections.Items.FirstOrDefault(c => !before.Contains(c.Id)) is { } made && WallPage == "Collections")
                    {
                        RefreshWall();
                        if (_wallItems.FirstOrDefault(x => x.DataContext is CollectionTile ct && ct.Id == made.Id) is { } nb) { FocusWall(nb.DataContext, "new collection"); Log.Info($"My Collections: '{made.Name}' created and selected"); }
                    }
                    break;
                }
        }
        Log.Info($"TV Wallpaper view: {how} on '{WallTitleOf(b.DataContext)}'");
    }

    /// <summary>The caption's actions in their on-screen order (v1.73: Play, Details).</summary>
    private List<Button> WallActs() => _wallActions!.Children.OfType<Button>().Where(x => x.IsVisible && x.IsEnabled).ToList();

    private void WallPlaySelected(string how)
    {
        // v1.61.1 Muted: Play beside a library title is the cover action (Launch, or the launch menu when that setting is on)
        if (WallSelectedData is EntryViewModel vm) { TvCoverAccept(vm, _wallPlay!); Log.Info($"TV Wallpaper view: Play '{vm.Title}' ({how})"); return; }
        if (WallSelectedData is PlayNextRowViewModel { Entry: { } e, CanPlay: true }) { Launch(e, $"TV Mode Play Next (Wallpaper view, {how})"); Log.Info($"TV Wallpaper view: Play '{e.Title}' ({how})"); }
        // v1.77 on the Add games tile Play is the last game shown (the caption's own subject)
        if (WallSelectedData is ColAddTile && V6CapSubject() is { } cv) { TvCoverAccept(cv, _wallPlay!); Log.Info($"TV Wallpaper view: Play '{cv.Title}' ({how}; Add games tile)"); }
    }

    private void WallDetailsSelected(FrameworkElement from, string how)
    {
        var sel = _wallItems.ElementAtOrDefault(_wallIndex);
        if (sel is null) return;
        switch (sel.DataContext)
        {
            case ColAddTile when V6CapSubject() is { } last: // v1.77 the selected game's Details
                OpenTvDetails(last, ReferenceEquals(from, _wallDetails) ? "walldetails" : "coladd", how);
                break;
            case EntryViewModel or PlayNextRowViewModel:
                // v1.61.1 from the caption's Details button: Back returns to that button (the same title stays selected)
                if (TvGameOf(sel) is { } vm) OpenTvDetails(vm, ReferenceEquals(from, _wallDetails) ? "walldetails" : sel.Tag as string ?? "cover", how);
                break;
            case WantCard c: if (!ReferenceEquals(_want, c)) ShowWant(c, keepScroll: true); OpenWantDetails(c, how); break;
            case GsCard g: OpenGsDetailsForCard(g, sel, how); break;
            case CollectionTile: OpenTvCollectionMenu(sel); break;
        }
        Log.Info($"TV Wallpaper view: Details ({how}) on '{WallTitleOf(sel.DataContext)}'");
    }

    private void WallMenu(FrameworkElement f)
    {
        switch (f.DataContext)
        {
            case EntryViewModel or PlayNextRowViewModel: OpenTvGameMenu(f); break;
            case WantCard c: if (!ReferenceEquals(_want, c)) ShowWant(c, keepScroll: true); OpenWantMenu(f, "X"); break;
            case GsCard g: OpenGsCardSheet(g, f); break;
            case CollectionTile: OpenTvCollectionMenu(f); break;
        }
    }

    private void WallBack(FrameworkElement f, string page)
    {
        switch (page)
        {
            case "Collections": PadNavigator.SetFocus(TvDesktopButton); Log.Info("TV My Collections (Wallpaper view): B → header"); break;
            case "Want" when GsPageShown:
                if (_gsFromProfile) GsBackToProfile("B");
                else FocusWallToolbar(page);
                break;
            default: TvBack(f, inTv: true); break;
        }
        QueueTvHints();
    }

    /// <summary>Footer hints for the strip and the Continue actions (null: not in the Wallpaper view).</summary>
    private bool WallHints(FrameworkElement? f, Action<string, string, string, Action> add)
    {
        if (V81Hints(f, add)) return true; // v1.81 the Continue scene
        if (!InWall(f) && !InWallActions(f)) return false;
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        var sel = WallSelectedData;
        if (InWallActions(f)) add("A", "Enter", ReferenceEquals(f, _wallPlay) ? "Play" : f?.Tag as string == "alchoose" ? "Choose folder" : "Details", Cmd(NavCommand.Accept));
        else
            add("A", "Enter", sel switch
            {
                EntryViewModel => S.Settings.TvLaunchSheet ? "Choose" : "Play",
                PlayNextRowViewModel { CanPlay: true } => "Play",
                PlayNextRowViewModel => "Actions",
                CollectionTile => "Show its games",
                ColNewTile => "New collection",
                ColAddTile => "Add games",
                LibAddTile => "Choose folder", // v1.82
                _ => "Details",
            }, Cmd(NavCommand.Accept));
        if (sel is EntryViewModel or PlayNextRowViewModel { Entry: not null }) add("Y", "I", "Details", Cmd(NavCommand.Details));
        if (sel is CollectionTile) add("Y", "I", "Collection menu", Cmd(NavCommand.Details));
        if (ColView) V6ColHints(add); // v1.76 X = the collection's actions
        else if (sel is not ColNewTile) add("X", "Menu", sel is EntryViewModel or PlayNextRowViewModel ? "Game menu" : sel is CollectionTile ? "" : "Actions", Cmd(NavCommand.Menu));
        add("LB", "Ctrl+Shift+Tab", "", Cmd(NavCommand.PrevTab));
        add("RB", "Ctrl+Tab", "", Cmd(NavCommand.NextTab));
        add("B", "Esc", "Back", Cmd(NavCommand.Back));
        return true;
    }
}
