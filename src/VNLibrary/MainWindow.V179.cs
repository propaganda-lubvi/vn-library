using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.79 (on top of 1.78):
/// <list type="bullet">
/// <item><b>Discover</b>: the 1.77 workflow is back (the landing screen with its mode cards stays until a mode is chosen; Refine, Shuffle,
/// Next and the applied filters at the top; the 1.77 bindings: A / X the action menu, Y Details, B the Discover tab). The 1.78 redesign
/// (<see cref="V8DiscoverOn"/>) is off, so it no longer starts For you by itself or takes Y for its Refine drawer. Kept from 1.78 inside
/// the restored layout (<see cref="V8PreviewOn"/>): the title, tags, synopsis and picture filled in one pass, decoded pictures kept for a
/// revisit, the counter on the picture with the dots under it, and a reserved synopsis height (the centred text block no longer moves
/// when the synopsis arrives, which drew the title in two places).</item>
/// <item><b>Blurred artwork backgrounds</b> behind Discover's results (the screenshot in the preview) and Want to read (the selected title's
/// screenshot, else its cover), dimmed by the picture's own brightness so text and the focus ring stay readable.</item>
/// <item><b>Exit confirmation</b> inside the Menu drawer (Cancel / B back to Exit launcher).</item>
/// <item><b>My Collections</b>: empty automatic collections are hidden from the overview; empty manual ones show a collection icon and
/// "0 games".</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>The 1.78 preview pipeline (one-pass fill, kept pictures, counter on the picture) inside the restored 1.77 results layout.</summary>
    private bool V8PreviewOn => V8On && _mtResApplied;

    private bool _v9PrevApplied;

    /// <summary>Every MtApplyResults pass: the restored layout's small 1.78 extras (idempotent).</summary>
    private void V9SyncPreviewLayout()
    {
        bool on = V8PreviewOn && !V8DiscoverOn;
        if (on == _v9PrevApplied) return;
        _v9PrevApplied = on;
        // the synopsis keeps its two lines while it loads (the text block is centred: a late synopsis moved the title)
        TvDiscoverSyn.MinHeight = on ? TvDiscoverSyn.MaxHeight : 0;
        TvDiscoverShotCount.Visibility = on ? Visibility.Collapsed : Visibility.Visible; // the counter is on the picture
        if (!on)
        {
            TvDiscoverPager.Margin = new Thickness(0, 8, 0, 0);
            TvDiscoverPager.HorizontalAlignment = _mtResApplied ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            if (_v8ShotPill is not null) _v8ShotPill.Visibility = Visibility.Collapsed;
        }
        Log.Info($"v1.79 Discover: {(on ? "1.77 results layout with the 1.78 preview (one pass, kept pictures, counter on the picture)" : "preview extras off")}");
    }

    private (double X, double W)? _v9PicHero;

    /// <summary>The dots and arrows centred under the framed picture (restored layout: the pager keeps its row under the picture).</summary>
    private void V9CenterPager()
    {
        if (V8DiscoverOn || !V8PreviewOn || _v9PicHero is not { } pic || !TvDiscoverPage.IsVisible) return;
        double cx;
        try { cx = TvDiscoverHero.TransformToVisual(TvDiscoverPage).Transform(new Point(pic.X + pic.W / 2, 0)).X; } catch (InvalidOperationException) { return; }
        TvDiscoverPager.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double pw = TvDiscoverPager.DesiredSize.Width - TvDiscoverPager.Margin.Left - TvDiscoverPager.Margin.Right;
        var m = new Thickness(Math.Max(0, Math.Round(cx - pw / 2)), 8, 0, 0);
        if (TvDiscoverPager.HorizontalAlignment != HorizontalAlignment.Left) TvDiscoverPager.HorizontalAlignment = HorizontalAlignment.Left;
        if (m != TvDiscoverPager.Margin) TvDiscoverPager.Margin = m;
    }

    // ===================================================================================================================== blurred backgrounds

    private Grid? _v9Bg;
    private Image? _v9BgA, _v9BgB;
    private Border? _v9BgDim, _v9BgLeft, _v9BgRight;
    private string? _v9BgKey;      // the picture asked for last (path)
    private string? _v9BgShown;    // the picture on screen
    private int _v9BgVer;
    private readonly Dictionary<string, (BitmapSource Bmp, double Lum)> _v9Soft = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _v9SoftOrder = new();
    private const int V9SoftKeep = 32;
    private DispatcherTimer? _v9WantTimer;
    private string? _v9WantFetching;

    private void V9EnsureBg()
    {
        if (_v9Bg is not null) return;
        _v9BgA = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _v9BgB = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
        RenderOptions.SetBitmapScalingMode(_v9BgA, BitmapScalingMode.Linear);
        RenderOptions.SetBitmapScalingMode(_v9BgB, BitmapScalingMode.Linear);
        _v9BgDim = new Border { Background = new SolidColorBrush(Color.FromRgb(0x08, 0x0B, 0x13)), Opacity = 0.62 };
        // the text column (left) and the rail / footer (bottom) get a little more shade
        var side = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x8C, 0x08, 0x0B, 0x13), 0), new(Color.FromArgb(0x40, 0x08, 0x0B, 0x13), 0.45), new(Color.FromArgb(0x00, 0x08, 0x0B, 0x13), 0.75),
        }, new Point(0, 0), new Point(1, 0));
        side.Freeze();
        var foot = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0x08, 0x0B, 0x13), 0.55), new(Color.FromArgb(0x73, 0x08, 0x0B, 0x13), 1),
        }, new Point(0, 0), new Point(0, 1));
        foot.Freeze();
        var right = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0x08, 0x0B, 0x13), 0.4), new(Color.FromArgb(0x59, 0x08, 0x0B, 0x13), 0.7), new(Color.FromArgb(0x8C, 0x08, 0x0B, 0x13), 1),
        }, new Point(0, 0), new Point(1, 0));
        right.Freeze();
        _v9BgLeft = new Border { Background = side };    // Discover: the text column on the left
        _v9BgRight = new Border { Background = right, Visibility = Visibility.Collapsed }; // Want to read: the details panel on the right
        _v9Bg = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed, ClipToBounds = true, Children = { _v9BgA, _v9BgB, _v9BgDim, _v9BgLeft, _v9BgRight, new Border { Background = foot } } };
        AutomationProperties.SetName(_v9Bg, "Blurred artwork background");
        TvRoot.Children.Insert(TvRoot.Children.IndexOf(TvDiscoverHero), _v9Bg); // over the page surfaces (Muted / Want), under Discover's preview
        TvDiscoverPage.IsVisibleChanged += (_, _) => V9SyncBg("Discover shown / hidden");
        TvDdPage.IsVisibleChanged += (_, _) => V9SyncBg("Details shown / hidden");
        TvWantPage.IsVisibleChanged += (_, _) => V9SyncBg("Want to read shown / hidden");
        TvDiscoverStripEmpty.IsVisibleChanged += (_, _) => V9SyncBg("Discover landing shown / hidden"); // v1.81.2
        TvDiscoverStartRow.IsVisibleChanged += (_, _) => V9SyncBg("Discover landing shown / hidden");
    }

    /// <summary>Which page wants a blurred background now (null: none: the normal dark surface).</summary>
    private string? V9BgPage()
    {
        if (!V8On || MinChrome) return null;
        if (DiscoverOpen && TvDiscoverPage.IsVisible && !TvDdOpen && V80DiscoverLanding) return "Landing"; // v1.81.2
        if (DiscoverOpen && TvDiscoverPage.IsVisible && !TvDdOpen && _dPool.Count > 0 && V8PreviewOn) return "Discover";
        if (V8WantOn && TvWantPage.IsVisible && _want is not null) return "Want";
        return null;
    }

    /// <summary>The page or its selection changed: show, update or hide the layer.</summary>
    private void V9SyncBg(string why, bool keepWhileLoading = false)
    {
        V9EnsureBg();
        string? page = V9BgPage();
        // a newly selected suggestion whose picture is still loading keeps the previous background until its own arrives
        if (keepWhileLoading && page == "Discover" && (_dpShots.Count == 0 || TvDiscoverHeroImg.Opacity < 0.5) && _v9Bg!.Visibility == Visibility.Visible) return;
        string? path = page switch
        {
            "Discover" => _dpShots.Count > 0 && _dpIndex >= 0 && _dpIndex < _dpShots.Count && TvDiscoverHeroImg.Source is not null ? S.Screenshots.TryGet(_dpShots[_dpIndex].Url) : null,
            "Want" => V9WantArt(_want!, out _),
            "Landing" => V812LandingArt(),
            _ => null,
        };
        V9ShowBg(path, $"{page ?? "no page"}: {why}");
    }

    /// <summary>The selected saved title's art: a cached screenshot, else its cover (a screenshot not cached yet is fetched once the
    /// selection rests, then shown if the title is still selected).</summary>
    private string? V9WantArt(WantCard c, out VNLibrary.Core.Vndb.VndbImage? missing)
    {
        var i = c.Item;
        missing = null;
        foreach (var shot in WantPage.ArtCandidates(i).Concat(WantPage.ArtFallbacks(i)).Take(8))
        {
            if (S.Screenshots.TryGet(shot.Url) is { } p) return p;
            missing ??= shot;
        }
        string? rel = i.PosterArt?.File ?? (i.CoverHidden ? null : i.CoverFile);
        if (rel is not null && System.IO.Path.Combine(S.Paths.Root, rel) is var cp && System.IO.File.Exists(cp)) return cp;
        return null;
    }

    /// <summary>ShowWant's part: the background follows the selected title (a missing screenshot is fetched after a short rest).</summary>
    private void V9WantSelected(WantCard? c)
    {
        if (!_tv) return;
        V9SyncBg("Want to read selection");
        _v9WantTimer?.Stop();
        if (c is null || V9BgPage() != "Want") return;
        V9WantArt(c, out var missing);
        if (missing is null || _v9WantFetching == missing.Url) return;
        _v9WantTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(450) };
        _v9WantTimer.Tick -= V9WantFetchTick; _v9WantTimer.Tick += V9WantFetchTick;
        _v9WantTimer.Tag = (c, missing);
        _v9WantTimer.Start();
    }

    private async void V9WantFetchTick(object? s, EventArgs e)
    {
        _v9WantTimer!.Stop();
        if (_v9WantTimer.Tag is not (WantCard c, VNLibrary.Core.Vndb.VndbImage shot) || !ReferenceEquals(_want, c)) return;
        _v9WantFetching = shot.Url;
        string? p = null;
        try { p = await S.Screenshots.GetAsync(shot.Url); } catch (Exception ex) { Log.Info($"v1.79 Want background: screenshot for {c.VnId} not fetched ({ex.Message})"); }
        finally { if (_v9WantFetching == shot.Url) _v9WantFetching = null; }
        if (p is null) return;
        if (!ReferenceEquals(_want, c)) { Log.Info($"v1.79 Want background: {c.VnId}'s screenshot arrived after the selection moved on; not shown"); return; }
        V9SyncBg("Want to read screenshot fetched");
    }

    /// <summary>A soft (blurred, small) copy of <paramref name="path"/> behind the page, made off the UI thread and kept; a late copy for a
    /// picture that is no longer wanted is dropped.</summary>
    private void V9ShowBg(string? path, string why)
    {
        if (path is null)
        {
            _v9BgKey = null;
            if (_v9Bg!.Visibility != Visibility.Collapsed) { _v9Bg.Visibility = Visibility.Collapsed; _v9BgShown = null; _v9BgA!.Source = null; _v9BgB!.Source = null; Log.Info($"v1.79 background: normal dark surface ({why})"); }
            return;
        }
        if (string.Equals(path, _v9BgKey, StringComparison.OrdinalIgnoreCase) && _v9Bg!.Visibility == Visibility.Visible) return;
        _v9BgKey = path;
        int v = ++_v9BgVer;
        if (_v9Soft.TryGetValue(path, out var have)) { V9Present(path, have.Bmp, have.Lum, $"{why}; kept"); return; }
        Task.Run(() =>
        {
            if (v != System.Threading.Volatile.Read(ref _v9BgVer)) return default((BitmapSource, double)?);
            var soft = Art.LoadSoft(path, 160, 6);
            return soft is null ? default((BitmapSource, double)?) : (soft, V9Luminance(soft));
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || t.Result is not ({ } bmp, var lum)) { if (v == _v9BgVer) Log.Info($"v1.79 background: {System.IO.Path.GetFileName(path)} couldn't be softened; previous kept"); return; }
            V9KeepSoft(path, bmp, lum);
            if (v != _v9BgVer || !string.Equals(_v9BgKey, path, StringComparison.OrdinalIgnoreCase)) { Log.Info($"v1.79 background: {System.IO.Path.GetFileName(path)} arrived late (the selection moved on); dropped"); return; }
            if (V9BgPage() is null) return;
            V9Present(path, bmp, lum, why);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void V9KeepSoft(string key, BitmapSource b, double lum)
    {
        if (_v9Soft.ContainsKey(key)) { _v9SoftOrder.Remove(key); _v9SoftOrder.AddFirst(key); return; }
        _v9Soft[key] = (b, lum); _v9SoftOrder.AddFirst(key);
        while (_v9SoftOrder.Count > V9SoftKeep) { _v9Soft.Remove(_v9SoftOrder.Last!.Value); _v9SoftOrder.RemoveLast(); }
    }

    private void V9Present(string path, BitmapSource bmp, double lum, string why)
    {
        // brighter pictures get more shade (0.50 for a dark picture … 0.80 for a white one)
        string? page = V9BgPage();
        double dim = page == "Landing" ? V812LandingDim(lum) : Math.Clamp(0.50 + 0.32 * lum, 0.50, 0.80);
        _v9BgDim!.Opacity = dim;
        bool want = page == "Want";
        _v9BgLeft!.Visibility = want ? Visibility.Collapsed : Visibility.Visible;
        _v9BgRight!.Visibility = want ? Visibility.Visible : Visibility.Collapsed;
        bool first = _v9Bg!.Visibility != Visibility.Visible || _v9BgA!.Source is null;
        _v9Bg.Visibility = Visibility.Visible;
        if (first || !Animate || DebugNoFx("art"))
        {
            _v9BgB!.BeginAnimation(OpacityProperty, null); _v9BgB.Opacity = 0; _v9BgB.Source = null;
            _v9BgA!.Source = bmp;
        }
        else
        {
            // the new picture fades in over the old one, then takes its place
            _v9BgB!.BeginAnimation(OpacityProperty, null);
            if (_v9BgB.Source is not null && _v9BgB.Opacity > 0.5) _v9BgA.Source = _v9BgB.Source;
            _v9BgB.Source = bmp; _v9BgB.Opacity = 0;
            var a = new DoubleAnimation(0, 1, Ms(200)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            a.Completed += (_, _) => { if (ReferenceEquals(_v9BgB.Source, bmp)) { _v9BgA.Source = bmp; _v9BgB.BeginAnimation(OpacityProperty, null); _v9BgB.Opacity = 0; _v9BgB.Source = null; } };
            _v9BgB.BeginAnimation(OpacityProperty, a);
        }
        _v9BgShown = path;
        AutomationProperties.SetHelpText(_v9Bg, $"{System.IO.Path.GetFileName(path)}; dim {dim:0.00}");
        if (page == "Landing" && LightChosen) V80QueueLightWalk(); // v1.81.2 the Light recolouring covers the new layer too
        Log.Info($"v1.79 background: {System.IO.Path.GetFileName(path)} (luminance {lum:0.00}, dim {dim:0.00}; {why})");
    }

    /// <summary>The mean relative luminance (0–1) of a small picture.</summary>
    private static double V9Luminance(BitmapSource b)
    {
        var src = b.Format == PixelFormats.Bgra32 || b.Format == PixelFormats.Pbgra32 ? b : new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);
        double sum = 0;
        for (int i = 0; i < px.Length; i += 4) sum += (0.0722 * px[i] + 0.7152 * px[i + 1] + 0.2126 * px[i + 2]) / 255.0;
        return px.Length == 0 ? 0 : sum / (px.Length / 4);
    }

    /// <summary>Verification: the layer's state.</summary>
    private string DescribeV9Bg() => $"page {V9BgPage() ?? "none"}, visible {_v9Bg?.Visibility == Visibility.Visible}, shown {(_v9BgShown is null ? "none" : System.IO.Path.GetFileName(_v9BgShown))}, wanted {(_v9BgKey is null ? "none" : System.IO.Path.GetFileName(_v9BgKey))}, dim {_v9BgDim?.Opacity:0.00}, kept {_v9Soft.Count}";

    // ===================================================================================================================== exit confirmation

    /// <summary>Menu › Exit launcher: the confirmation in the same drawer (Cancel first). Cancel or B: the Menu again, on Exit launcher.</summary>
    private void V9MenuExitConfirm(V8Drawer menu)
    {
        var exitRow = menu.Rows.FirstOrDefault(r => menu.Specs[r].Key == "exit");
        var menuOpener = menu.Opener;
        var d = V8BuildDrawer("Exit", "Exit VN Library?");
        if (d.Rows.Count == 0)
        {
            d.Sub.Text = "Closes the app. Your library is already saved.";
            V8AddRow(d, false, "cancel", "", "Cancel", run: () => V8CloseDrawer("Cancel"), aLabel: "Cancel");
            V8AddRow(d, false, "exit", "", "Exit VN Library", run: () =>
            {
                V8CloseDrawer("Exit VN Library", restore: false);
                ExitConfirmed("Menu › Exit launcher");
            }, aLabel: "Exit");
        }
        d.Sub.Visibility = Visibility.Visible;
        d.OnClosed = how =>
        {
            // Cancel / B / ≡: back to the Menu on Exit launcher; a click outside closes both (focus where the Menu was opened)
            if (how == "click outside") { if (menuOpener is { IsVisible: true } o && IsAncestorOf(o)) { PadNavigator.SetFocus(o); OnTvFocus(o); } else EnsureTvFocus(); Log.Info("Menu › Exit: closed by a click outside"); return; }
            Log.Info($"Menu › Exit: cancelled ({how}); back to the Menu on Exit launcher");
            V8ShowDrawer(menu, menuOpener, exitRow, $"exit cancelled ({how})", animate: false);
        };
        V8ShowDrawer(d, menuOpener, d.Rows[0], "Menu › Exit launcher", animate: false);
        Log.Info("Menu › Exit: asking to confirm exit in the drawer (Cancel focused)");
    }

    // ===================================================================================================================== My Collections

    /// <summary>A collection that fills itself by a rule (built-in smart collections and your own smart ones; not All games).</summary>
    private static bool ColAutomatic(CollectionTile t) => t.Id is not null && (t.BuiltIn || t.Rule is not null);

    /// <summary>The My Collections overview: every collection except automatic ones with nothing in them (they return when a game matches).</summary>
    private List<CollectionTile> OverviewTiles() => CollectionTiles().Where(t => !(ColAutomatic(t) && t.Count == 0)).ToList();
}
