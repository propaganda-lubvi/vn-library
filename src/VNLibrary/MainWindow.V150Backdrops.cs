using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.50 backgrounds follow the focused card, without A or Details: Game Shelf's Want to play / Discover pages (the TV background takes
/// the focused poster's art instead of the last library selection), Game Shelf › Series and VN Library › Series (their own
/// <see cref="FocusBackdrop"/>). Each title's own screenshot or wide art; else its cover blurred over its colours; else neutral.
/// Loads start once focus settles (~140 ms), off the UI thread; a newer focus discards older results.
/// </summary>
public partial class MainWindow
{
    private (string Key, Func<FocusArt?> Resolve)? _gsArtFocus;
    private DispatcherTimer? _gsArtSettle;
    private Image? _tvArtSoft;

    /// <summary>What a Game Shelf title can show (resolved off the UI thread; the lookups that touch UI state happen here, first).</summary>
    private Func<FocusArt?> GsFocusArt(string id, ImageSource? coverImage)
    {
        var entry = (GameEntryFor(id) ?? (FindMetaByAlso(id) is Guid eid ? GameVms.FirstOrDefault(v => v.Id == eid) : null))?.Model;
        var paths = S.Paths; var shots = S.Screenshots; var games = S.Games;
        var cover = coverImage is Freezable { IsFrozen: true } ? coverImage : null;
        return () =>
        {
            if (entry is not null)
            {
                var ch = ResolveHeroArt(entry, paths, shots, allowDownload: false);
                if (ch.Display == HeroDisplay.Wide && ch.Path is not null) return new FocusArt(ch.Path, null, WideFraming: ch.Framing); // v1.69 saved framing
            }
            var info = games.ReadInfo(id);
            var shot = info?.Shots.Select(s => paths.ResolveArt(s.File)).FirstOrDefault(p => p is not null && File.Exists(p));
            if (shot is not null) return new FocusArt(shot, null);
            string? cp = paths.ResolveArt(entry?.EffectiveCoverFile);
            if (cp is null || !File.Exists(cp)) cp = paths.ResolveArt(info?.CoverFile);
            if ((cp is null || !File.Exists(cp)) && Directory.Exists(games.CacheDir(id))) cp = Directory.EnumerateFiles(games.CacheDir(id), "cover.*").FirstOrDefault();
            return cp is null && cover is null ? null : new FocusArt(null, cp is not null && File.Exists(cp) ? cp : null, null, cover);
        };
    }

    private Guid? FindMetaByAlso(string id) => AllGameMeta.FirstOrDefault(m => m.IgdbId == id)?.EntryId;

    /// <summary>A Game Shelf page's poster got focus: the TV background follows it once focus settles.</summary>
    private void GsArtFollow(GsCard c)
    {
        if (!_tv) return;
        if (_gsArtFocus?.Key == c.Id) return;
        _gsArtFocus = (c.Id, GsFocusArt(c.Id, c.Cover));
        _gsArtSettle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(140), DispatcherPriority.Background, (_, _) => { _gsArtSettle!.Stop(); if (GsPageShown) UpdateTvArt(); }, Dispatcher);
        _gsArtSettle.Stop();
        ++_tvArtVersion; // a load still running for the previous poster is dropped
        if (TvPageCutActive && GsPageShown) { Dispatcher.BeginInvoke(() => { if (GsPageShown && _gsArtFocus?.Key == c.Id) UpdateTvArt(); }, DispatcherPriority.Loaded); return; } // v1.74.1 a page switch: no settle wait
        _gsArtSettle.Start();
    }

    /// <summary>The TV background for the focused Game Shelf poster (see <see cref="UpdateTvArt"/>).</summary>
    private bool ShowTvFocusArt(int v)
    {
        if (!GsPageShown || _gsArtFocus is not { } gf) return false;
        double w = Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi());
        CutStaleTvArt($"gs:{gf.Key}", gf.Key); // v1.74.1 a page or shelf switch: never the previous page's picture under this page
        Task.Run(() =>
        {
            var art = gf.Resolve();
            BitmapSource? bmp = null, soft = null;
            if (art?.WidePath is { } wp)
            {
                int native = Art.PixelSize(wp)?.Width ?? 0;
                int decode = (int)Math.Min(3840, w); if (native > 0) decode = Math.Min(decode, native);
                bmp = LoadCached(wp, decode);
            }
            if (bmp is null && art is not null) soft = Art.LoadSoft(art.CoverPath, 96, 6) ?? Art.SoftenImage(art.CoverImage, 96, 6);
            var colors = art?.WidePath is { } p1 ? Palette(p1) : art?.CoverPath is { } p2 ? Palette(p2) : soft is not null ? EdgePalette(soft) : Palette(null);
            return (Bmp: bmp, Soft: soft, Colors: colors, What: bmp is not null ? $"wide {bmp.PixelWidth}x{bmp.PixelHeight}" : soft is not null ? "blurred cover" : "neutral", Fr: art?.WideFraming);
        }).ContinueWith(t =>
        {
            if (t.IsFaulted || v != _tvArtVersion || !_tv || !GsPageShown) return;
            var (bmp, soft, (l, m, r), what, wfr) = t.Result;
            ApplyTvDim(); // v1.53
            SetTvContrastTint(bmp is null && soft is null ? null : m);
            TvArtGradient.Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(ThemeService.Map(Dk(l)), 0), new(ThemeService.Map(Dk(m)), 0.55), new(ThemeService.Map(Dk(r)), 1),
            }, 0);
            SetTvArtSoft(soft);
            var front = _tvArtFrontA ? TvArtA : TvArtB;
            var back = _tvArtFrontA ? TvArtB : TvArtA;
            var gfr = bmp is not null ? wfr : null; // v1.69 the wallpaper's saved framing (same as the Library scene)
            back.ForceFit = gfr?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill; back.BlendExposedEdges = false; back.SoftEdges = gfr is not null;
            FinishTvArtTransition(); // v1.74.1 the shared transition (1.50–1.74 faded both layers here on their own 300 ms clocks, so a
                                     // running title crossfade's completion could re-show the layer this one was fading out)
            back.Source = bmp; back.Framing = gfr;
            MtSceneFit(back, null, null, false); // v1.69 full screen (the Library scene's narrow-art placement is not for Game Shelf pages)
            RunTvArtTransition(back, front, bmp is not null, null, gf.Key);
            _tvArtShownFor = null; NoteTvArtShown($"gs:{gf.Key}");
            _tvArtFrontA = !_tvArtFrontA;
            Log.Info($"TV Mode: Game Shelf background follows '{gf.Key}' → {what}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;
        static Color Dk(Color c) => Color.FromRgb((byte)(c.R * 0.55), (byte)(c.G * 0.55), (byte)(c.B * 0.55));
    }

    private static (Color, Color, Color) EdgePalette(BitmapSource b) { var e = ArtEdges.All(b); return (e.Left, Color.FromRgb((byte)((e.Top.R + e.Bottom.R) / 2), (byte)((e.Top.G + e.Bottom.G) / 2), (byte)((e.Top.B + e.Bottom.B) / 2)), e.Right); }

    /// <summary>The blurred-cover layer of the TV background (above the gradient, under the wide art).</summary>
    private void SetTvArtSoft(BitmapSource? soft)
    {
        if (_tvArtSoft is null)
        {
            if (soft is null) return;
            _tvArtSoft = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(_tvArtSoft, BitmapScalingMode.Linear);
            TvArtHost.Children.Insert(TvArtHost.Children.IndexOf(TvArtGradient) + 1, _tvArtSoft);
        }
        if (soft is not null) _tvArtSoft.Source = soft;
        TvFade(_tvArtSoft, soft is null ? 0 : 0.6);
    }

    private void TvFade(UIElement e, double to)
    {
        if (!Animate || DebugNoFx("art") || TvPageCutActive) { e.BeginAnimation(OpacityProperty, null); e.Opacity = to; return; } // v1.74.1 a page switch: at once
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(to, Ms(300)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } });
    }

    /// <summary>The Game Shelf page closed (or emptied): the TV background goes back to the library's selection.</summary>
    private void GsArtRelease(string why)
    {
        if (_gsArtFocus is null) return;
        _gsArtFocus = null; _gsArtSettle?.Stop();
        Log.Info($"TV Mode: Game Shelf background released ({why})");
        UpdateTvArt();
    }

    // ---------- Series backdrops ----------

    private FocusBackdrop? _gdSeriesBackdrop, _vnSeriesBackdrop;

    private FocusBackdrop NewSeriesBackdrop(string name) => new() { Name2 = name, Animate = Animate, DecodeWidth = (int)Math.Min(2560, Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi())) };

    /// <summary>The readability shade over a Series backdrop: darker on the left (heading) and at the bottom (footer), the art open on the right.</summary>
    private static Grid SeriesShade() => new()
    {
        IsHitTestVisible = false,
        Children =
        {
            new Border { Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0xD8, 0x0B, 0x08, 0x09), 0), new(Color.FromArgb(0x9A, 0x0B, 0x08, 0x09), 0.45), new(Color.FromArgb(0x60, 0x0B, 0x08, 0x09), 1) }, 0) },
            new Border { Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0x70, 0x0B, 0x08, 0x09), 0), new(Color.FromArgb(0x00, 0x0B, 0x08, 0x09), 0.3), new(Color.FromArgb(0x00, 0x0B, 0x08, 0x09), 0.62), new(Color.FromArgb(0xE0, 0x0B, 0x08, 0x09), 1) }, 90) },
        },
    };
}

public partial class MainWindow
{
    /// <summary>VN Series: the focused part's art: a library edition's background / banner / screenshot, else its Want to read art,
    /// else the card's own wide picture, else its cover blurred.</summary>
    private void SeriesBackdropFollow(string vnId, Views.DiscoverRow row)
    {
        if (_vnSeriesBackdrop is null) return;
        if (S.Settings.TvOledBlack) { _vnSeriesBackdrop.Clear(); return; } // OLED Black keeps true black
        var editions = LibraryEditionsOf(vnId).Select(v => v.Model).ToList();
        var want = Wishlist.Get(vnId);
        var paths = S.Paths; var shots = S.Screenshots;
        var wide = row.Wide is Freezable { IsFrozen: true } ? row.Wide : null;
        var cover = row.Cover is Freezable { IsFrozen: true } ? row.Cover : null;
        _vnSeriesBackdrop.Request(vnId, () =>
        {
            foreach (var e in editions)
            {
                var ch = ResolveHeroArt(e, paths, shots, allowDownload: false);
                if (ch.Display == HeroDisplay.Wide && ch.Path is not null) return new FocusArt(ch.Path, null, WideFraming: ch.Framing); // v1.69 the saved framing too
            }
            if (want is not null)
            {
                var ch = ResolveWantArt(want, editions, paths, shots);
                if (ch.Display == HeroDisplay.Wide && ch.Path is not null) return new FocusArt(ch.Path, null, WideFraming: ch.Framing);
            }
            if (wide is not null) return new FocusArt(null, null, wide);
            var cp = editions.Select(e => paths.ResolveArt(e.EffectiveCoverFile)).FirstOrDefault(p => p is not null && File.Exists(p));
            return cp is null && cover is null ? null : new FocusArt(null, cp, null, cover);
        });
    }
}

public partial class MainWindow
{
    /// <summary>v1.50 the Details art's own aspect when the frame should take it (automatic wide art); null = the 76 % frame.</summary>
    private double? _tvDetailsArtAspect;
    private bool _tvDetailsWholeWallpaper;
    private Image? _tvDetailsUnder;
    /// <summary>The art frame's soft top and bottom edges (as in the XAML; OLED Black's switch used to leave the frame without them).</summary>
    private static readonly Brush TvDetailsFrameMask = MakeFrameMask();
    private static Brush MakeFrameMask()
    {
        var m = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 0, 0, 0), 0), new(Colors.Black, 0.14), new(Colors.Black, 0.9), new(Color.FromArgb(0x40, 0, 0, 0), 1) }, new Point(0, 0), new Point(0, 1));
        m.Freeze();
        return m;
    }

    /// <summary>
    /// v1.50 art much wider than the screen (a 3:1 banner such as Sakura no Uta's) isn't enlarged to the screen's height and cropped:
    /// it is shown whole across the full width at the top, fading out below into the blurred copy that fills the screen.
    /// </summary>
    private void LayoutTvDetailsBand(double w, double h)
    {
        bool oled = S.Settings.TvOledBlack;
        if (_tvDetailsUnder is not null) _tvDetailsUnder.Visibility = oled ? Visibility.Collapsed : Visibility.Visible; // OLED Black draws no artwork wash
        if (oled) { TvDetailsArtFrame.OpacityMask = Brushes.Transparent; return; }
        if (_tvDetailsWholeWallpaper)
        {
            TvDetailsArtFrame.Width = w;
            TvDetailsArtFrame.VerticalAlignment = VerticalAlignment.Stretch;
            TvDetailsArtFrame.OpacityMask = TvDetailsFrameMask;
        }
        else if (_tvDetailsArtAspect is double a && a > w / h * 1.3)
        {
            TvDetailsArtFrame.Width = w;
            TvDetailsArtFrame.Height = Math.Max(h * 0.45, w / a);
            TvDetailsArtFrame.VerticalAlignment = VerticalAlignment.Top;
            var band = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0x30, 0, 0, 0), 0), new(Colors.Black, 0.16), new(Colors.Black, 0.62), new(Color.FromArgb(0, 0, 0, 0), 1) }, new Point(0, 0), new Point(0, 1));
            band.Freeze();
            TvDetailsArtFrame.OpacityMask = band;
        }
        else
        {
            TvDetailsArtFrame.VerticalAlignment = VerticalAlignment.Stretch;
            TvDetailsArtFrame.OpacityMask = TvDetailsFrameMask;
        }
    }

    /// <summary>
    /// v1.50 VN Details backdrop blending: a pre-blurred copy of the same picture fills the frame under the sharp one (a picture that
    /// can't cover the frame never ends in a seam), and both fade out broadly to the left into the image's own colours (the tint)
    /// instead of ending in a vertical edge beside the text column.
    /// </summary>
    private void EnsureTvDetailsUnder()
    {
        if (_tvDetailsUnder is not null) return;
        _tvDetailsUnder = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(_tvDetailsUnder, BitmapScalingMode.Linear);
        // full screen, under the sharp picture's frame: it continues the picture wherever the frame doesn't reach
        var host = (Panel)TvDetailsArtFrame.Parent;
        host.Children.Insert(host.Children.IndexOf(TvDetailsArtFrame), _tvDetailsUnder);
        var fade = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0, 0, 0, 0), 0), new(Color.FromArgb(0x50, 0, 0, 0), 0.14), new(Color.FromArgb(0xB0, 0, 0, 0), 0.30), new(Colors.Black, 0.46), new(Colors.Black, 1),
        }, new Point(0, 0), new Point(1, 0));
        fade.Freeze();
        _tvDetailsUnder.OpacityMask = fade;
        TvDetailsWide.OpacityMask = fade;
    }
}
