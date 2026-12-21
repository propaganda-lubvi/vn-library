using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

public partial class MainWindow
{
    /// <summary>
    /// v1.33 TV Want to read: Up / Down between saved-title rows by the poster's place in the whole grid. Before, Up used the
    /// spatial pick over the TV root: once the row above had scrolled out of view its rect lay above the fixed header, so the
    /// active tab (a short hop up) beat the real previous row and Up jumped to the header. Now Up goes to the previous row in the
    /// same column (the nearest poster when that row is shorter) and is revealed whole; only the first row goes up to the header.
    /// Down goes to the next row the same way and stays on the last row (v1.32 fell through to the spatial pick there, which
    /// could land in the side panel).
    /// </summary>
    private bool WantGridMove(FrameworkElement f, NavCommand cmd)
    {
        var cells = new List<(FrameworkElement Cover, Rect R)>();
        foreach (var c in _wantCards)
            if (TvWantPart(c, "wcover") is { IsVisible: true } cover && TvWantList.IsAncestorOf(cover))
                cells.Add((cover, cover.TransformToAncestor(TvWantList).TransformBounds(new Rect(cover.RenderSize))));
        int me = cells.FindIndex(x => ReferenceEquals(x.Cover, f));
        if (me < 0) return false;
        var rects = cells.Select(x => new NavRect(x.R.X, x.R.Y, x.R.Width, x.R.Height)).ToList();
        int to = GridNav.Step(rects, me, up: cmd == NavCommand.Up);
        // v1.72 the toolbar (Add from phone; Muted's search row; Sort in the older themes) sits between the first row and the tabs:
        // its control nearest above the cover (v1.36: Sort)
        var bar = PadNavigator.Collect(TvWantToolbar, null).Where(x => x.IsVisible && x.IsEnabled).ToList();
        if (to == GridNav.AboveFirst && bar.Count > 0)
        {
            double cx = f.TransformToAncestor(this).Transform(new Point(f.ActualWidth / 2, 0)).X;
            var near = bar.OrderBy(x => Math.Abs(x.TransformToAncestor(this).Transform(new Point(x.ActualWidth / 2, 0)).X - cx)).First();
            Log.Info($"TV Want to read: Up from the first row → toolbar {System.Windows.Automation.AutomationProperties.GetName(near)}");
            PadNavigator.SetFocus(near); OnTvFocus(near);
            V8WantScrollTo(0, animate: true); // v1.78
            return true;
        }
        if (to == GridNav.AboveFirst)
        {
            var tab = TvTabButton(CurrentTvTab);
            Log.Info($"TV Want to read: Up from the first row → {TvTabName(CurrentTvTab)} tab");
            PadNavigator.SetFocus(tab); OnTvFocus(tab);
            V8WantScrollTo(0, animate: true); // v1.78
            return true;
        }
        if (to == GridNav.BelowLast) { TvReveal(f); return true; } // the last row: stay (the side panel is reached with Right)
        var (row, rows) = GridNav.RowInfo(rects, me);
        Log.Info($"TV Want to read: {cmd} row {row} → row {GridNav.RowInfo(rects, to).Row} of {rows}");
        var target = cells[to].Cover;
        if (V8WantOn) V7WantReveal(target); // v1.78 the glide starts with the focus move (TvReveal runs after layout)
        PadNavigator.SetFocus(target); OnTvFocus(target); TvReveal(target);
        return true;
    }

    // ---------- v1.33 Gallery View: LB / RB choose the screenshot source inside Details ----------

    /// <summary>Each source's last picture while this title's Details is open (cleared when another title opens).</summary>
    private readonly Dictionary<ShotSource, int> _galPos = new();

    private bool TvBothShotSources => TvDetails.DataContext is EntryViewModel vm && new[] { vm.Gallery.Count, vm.Personal.Count, MyArtCount(vm) }.Count(n => n > 0) > 1; // v1.54 two or more of the three

    /// <summary>LB / RB glyphs beside My screenshots / VNDB: Gallery View, controller prompts, and only when both have pictures.</summary>
    private void UpdateTvShotTabGlyphs()
    {
        bool on = _tv && _tvPadPrompts && _tvGallery && TvBothShotSources && !V5LibOn; // v1.75 LB / RB browse titles in the shared layout
        TvShotTabMineLb.Content = on ? PadGlyph("LB", 0.8) : null;
        TvShotTabVndbRb.Content = on ? PadGlyph("RB", 0.8) : null;
        TvShotTabMineLb.Visibility = TvShotTabMineLb.Content is null ? Visibility.Collapsed : Visibility.Visible;
        TvShotTabVndbRb.Visibility = TvShotTabVndbRb.Content is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- v1.33 Discover: opaque posters and the focused suggestion's own backdrop ----------

    /// <summary>An opaque poster face in the theme's dark tone (the T_B30E0A0B colour without its transparency).</summary>
    private Brush DiscoverFaceBrush
    {
        get
        {
            var c = (TryFindResource("T_B30E0A0B") as SolidColorBrush)?.Color ?? Color.FromRgb(0x0E, 0x0A, 0x0B);
            var b = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)); b.Freeze();
            return b;
        }
    }

    private string? _dArtId;
    private bool _dArtHooked;

    /// <summary>The suggestion the Discover backdrop belongs to: the focused (selected) poster's title.</summary>
    private Views.DiscoverRow? DiscoverArtRow => _dSeq.Count > 0 && _dFocus >= 0 && _dFocus < _dSeq.Count && _dSeq[_dFocus] < _dPool.Count ? _dPool[_dSeq[_dFocus]] : null;

    /// <summary>Called when the Discover selection may have changed: a new title gets its own backdrop at once.</summary>
    private void NoteTvDiscoverArt()
    {
        if (!_tv || !DiscoverOpen) return;
        ShowDiscoverPreview(); // v1.34 the preview follows the selection (its own versions)
        string? id = DiscoverArtRow?.Result.Vn.Id;
        if (id == _dArtId) return;
        UpdateTvArt();
    }

    /// <summary>
    /// v1.33 the TV backdrop while Discover shows (Artwork background setting only; a fixed image or the theme background are
    /// handled before this). Before, Discover kept whatever the Library or Continue page had shown last (often a screenshot
    /// with its text box), which read as if it belonged to the focused suggestion and showed through the faded posters.
    /// Now every selection change drops the previous picture at once (neutral dark), then shows the focused suggestion's own
    /// cover, reduced to a tiny size and blurred, stretched over the screen under a strong dim: its colours and shapes, never
    /// readable text or detail behind the posters and labels. VNDB screenshots aren't used here: most carry a text box that the
    /// game-UI check doesn't always catch. No cover (or a hidden one): neutral dark. Every step is checked against the backdrop
    /// version, so a late answer never lands on another title.
    /// </summary>
    private bool ShowTvDiscoverArt(int v)
    {
        if (!_dArtHooked)
        {
            _dArtHooked = true;
            TvDiscoverPage.IsVisibleChanged += (_, _) => { if (_tv) { _dArtId = null; Dispatcher.BeginInvoke(UpdateTvArt, DispatcherPriority.Loaded); } };
        }
        if (!TvDiscoverPage.IsVisible) return false;
        var r = DiscoverArtRow;
        _dArtId = r?.Result.Vn.Id;
        ApplyTvDim(); // v1.53 (Discover's blurred cover below keeps its own stronger dim: it is a colour field, not a wallpaper)
        // v1.56 no suggestion of its own (nothing found yet, or back from My Profile): the last title's wallpaper stays, with its
        // framing. Before, this dropped to a flat neutral field that also stayed after the profile round trip.
        if (r is null) { if (!RestoreLastTitleArt("Discover, no suggestion selected")) ShowShelfFallbackArt(v, "Discover, no suggestion selected"); return true; } // v1.58 never a blank field
        // Drop the previous picture now (a short fade), so nothing from another title lingers.
        foreach (var layer in new[] { TvArtA, TvArtB }) FadeArt(layer, 0, TvPageCutActive ? 0 : 160); // v1.74.1 a page switch: at once
        _tvArtShownKey = null;
        SetDiscoverGradient(null);
        string id = r.Result.Vn.Id, title = r.Title;
        var shots = S.Screenshots;
        string? coverUrl = r.CoverUrl;
        Task.Run(async () =>
        {
            string? path = coverUrl is null ? null : await shots.GetAsync(coverUrl).ConfigureAwait(false);
            if (path is null) return (Soft: (BitmapSource?)null, Lum: 0.0);
            var soft = Art.LoadSoft(path, 48, 5);
            return (Soft: soft, Lum: soft is null ? 0 : Luminance(soft));
        }).ContinueWith(t =>
        {
            if (v != _tvArtVersion || !_tv || !TvDiscoverPage.IsVisible) return; // another title by now: dropped
            if (!t.IsCompletedSuccessfully || t.Result.Soft is not { } soft) { RestoreLastTitleArt($"Discover, '{title}' ({id}) has no cover"); return; } // v1.56
            var brush = new ImageBrush(soft) { Stretch = Stretch.UniformToFill }; brush.Freeze();
            TvArtGradient.Background = brush;
            // A strong dim (stronger again for a light cover) keeps posters, titles and reasons readable.
            byte a = t.Result.Lum > 0.45 ? (byte)0xE0 : (byte)0xC8;
            TvArtDim.Background = MutedOn ? new SolidColorBrush(Dusk(Color.FromArgb(a, 0x0D, 0x12, 0x20))) : new SolidColorBrush(Color.FromArgb(a, 0x15, 0x0F, 0x11)); // v1.61 Muted: slate
            Log.Info($"TV Discover backdrop: '{title}' ({id}) → its own cover, blurred (brightness {t.Result.Lum:0.00}, dim {a * 100 / 255}%)");
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;
    }

    /// <summary>v1.56 the fallback for a page without a title of its own: the wallpaper shown last (its layer, framing, palette and
    /// the normal dimming) comes back; any title selected later replaces it through <see cref="UpdateTvArt"/>.</summary>
    private bool RestoreLastTitleArt(string why)
    {
        var shown = _tvArtFrontA ? TvArtA : TvArtB; // after UpdateTvArt's flip, the "front" layer is the one showing
        var other = _tvArtFrontA ? TvArtB : TvArtA;
        if (_tvArtLastGradient is { } g) TvArtGradient.Background = g;
        ApplyTvDim();
        if (shown.Source is null && other.Source is not null) (shown, other) = (other, shown);
        if (shown.Source is not null) { FadeArt(shown, 1, 160); FadeArt(other, 0, 160); }
        Log.Info($"TV backdrop: {why} → keeps the last title wallpaper{(shown.Source is null ? " (none shown yet: its colours)" : "")}");
        return shown.Source is not null;
    }

    private static double Luminance(BitmapSource b)
    {
        var bgra = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        double sum = 0;
        for (int i = 0; i < px.Length; i += 4) sum += TvAppearance.Luminance((px[i + 2], px[i + 1], px[i]));
        return sum / Math.Max(1, w * h);
    }

    /// <summary>The theme's neutral dark gradient (while a cover loads, or when there is none).</summary>
    private void SetDiscoverGradient((Color L, Color M, Color R)? pal)
    {
        var n = HeroVisual.Neutral;
        var (l, m, r) = pal ?? (n.Left, n.Mid, n.Right);
        TvArtGradient.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(ThemeService.Map(l), 0), new(ThemeService.Map(m), 0.55), new(ThemeService.Map(r), 1),
        }, 20);
    }

    private void FadeArt(UIElement e, double to, int ms)
    {
        if (!Animate || DebugNoFx("art")) { e.BeginAnimation(OpacityProperty, null); e.Opacity = to; return; }
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(to, Ms(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
    }
}
