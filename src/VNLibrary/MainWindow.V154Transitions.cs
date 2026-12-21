using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Models;

namespace VNLibrary;

/// <summary>
/// v1.54 scene wallpaper transitions (VN Library and Game Shelf, Grid and Carousel):
/// <list type="bullet">
/// <item>The selected title changes (a move, a return to a title, Change on poster focus): one shared Crossfade. The new picture is
/// decoded first (the old one stays fully visible meanwhile), then fades in above the old one, which is removed only after it. v1.53
/// faded both layers at once, so the scene dipped toward the colour behind halfway, and a return used the set's own effect.</item>
/// <item>The same title's set advances on its timer: the set's effect (Crossfade blends, Gentle slide drifts in from the right while it
/// fades, Instant switches at once).</item>
/// <item>Every transition starts its clock only after the new picture has been drawn once. A 4K picture's first draw (its upload) took
/// long enough on the TV that the animation's time had nearly run out when the first frame appeared: Gentle slide looked like a pause
/// followed by a jump to its last frame.</item>
/// <item>A picture arriving while a transition runs first completes the running one (no queue of animations for passed titles;
/// stale loads are already dropped by the scene's version check).</item>
/// </list>
/// Verification: VNLIBRARY_DEBUG_ART_SLOWMO=N stretches the durations N times (for captures); VNLIBRARY_DEBUG_ART_PROBE=1 logs every
/// rendered frame of a transition (elapsed ms, both layers' opacity, the slide offset).
/// </summary>
public partial class MainWindow
{
    internal const int TitleCrossfadeMs = 450;
    private Action? _tvArtFinish;
    private Guid? _tvArtShownFor;
    private int _tvArtTransitionId;
    private static readonly double ArtSlowmo = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_ART_SLOWMO") is { } sm && double.TryParse(sm, out var f) && f > 0 ? f : 1;
    private static readonly bool ArtProbe = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_ART_PROBE") == "1";

    /// <summary>Completes a running scene transition at once (the picture fading in becomes the only one shown).</summary>
    private void FinishTvArtTransition()
    {
        var f = _tvArtFinish; _tvArtFinish = null;
        f?.Invoke();
    }

    /// <summary>
    /// The scene changes from <paramref name="front"/> (shown) to <paramref name="back"/> (already holding the new picture, or none).
    /// <paramref name="setEffect"/>: the same title's set advanced on its timer; null: a title change (the shared Crossfade).
    /// </summary>
    private void RunTvArtTransition(FramedImage back, FramedImage front, bool hasPicture, RotationEffect? setEffect, string title)
    {
        int id = ++_tvArtTransitionId;
        var kind = setEffect ?? RotationEffect.Crossfade;
        string what = setEffect is null ? "title change: Crossfade" : $"timer: {WallpaperSetStore.EffectName(kind)}";
        Panel.SetZIndex(back, 1); Panel.SetZIndex(front, 0);
        back.BeginAnimation(OpacityProperty, null); front.BeginAnimation(OpacityProperty, null);
        back.RenderTransform = Transform.Identity;
        bool frontShown = front.Source is not null && front.Opacity > 0.05;
        TranslateTransform? slideRef = null;
        void Done()
        {
            if (id != _tvArtTransitionId) return;
            back.BeginAnimation(OpacityProperty, null); front.BeginAnimation(OpacityProperty, null);
            back.Opacity = hasPicture ? 1 : 0; front.Opacity = 0;
            if (back.RenderTransform is TranslateTransform tt) { tt.BeginAnimation(TranslateTransform.XProperty, null); tt.X = 0; }
            if (slideRef is not null) { slideRef.BeginAnimation(TranslateTransform.XProperty, null); slideRef.X = 0; }
            back.RenderTransform = Transform.Identity;
            _tvArtFinish = null;
        }
        bool cut = setEffect is null && TakeTvPageCut(); // v1.74.1 a page switch: the new page's scene at once (no crossfade over the previous page's picture)
        if (cut) what = $"page switch: {_tvPageCutWhy}";
        if (cut || !Animate || DebugNoFx("art") || (kind == RotationEffect.Instant && setEffect is not null))
        {
            Done();
            Log.Info($"TV scene: '{title}' ({what}{(Animate ? "" : ", motion off")}) at once");
            return;
        }
        _tvArtFinish = Done;
        int ms = (int)(Motion.Duration(TvMotion, setEffect is null ? TitleCrossfadeMs : kind == RotationEffect.Slide ? 1100 : 900) * ArtSlowmo);
        var dur = TimeSpan.FromMilliseconds(ms);
        if (!hasPicture)
        {
            // no picture for this title: the old one fades out to the theme colours
            back.Opacity = 0;
            var outA = new DoubleAnimation(front.Opacity, 0, dur) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } };
            outA.Completed += (_, _) => Done();
            front.BeginAnimation(OpacityProperty, outA);
            Log.Info($"TV scene: '{title}' ({what}) fades to the theme ({ms} ms)");
            return;
        }
        back.Opacity = 0.004; // drawn (its picture uploaded) before the clock starts, but not visible
        if (!frontShown) front.Opacity = 0;
        TranslateTransform? slide = null;
        if (kind == RotationEffect.Slide && setEffect is not null)
        {
            slide = slideRef = new TranslateTransform(Math.Max(24, back.ActualWidth * 0.035), 0);
            back.RenderTransform = slide;
        }
        WhenDrawn(back, () =>
        {
            if (id != _tvArtTransitionId) return;
            var started = System.Diagnostics.Stopwatch.StartNew();
            var fade = new DoubleAnimation(0, 1, dur) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } };
            fade.Completed += (_, _) => Done();
            if (slide is not null) slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            back.BeginAnimation(OpacityProperty, fade);
            Log.Info($"TV scene: '{title}' ({what}) {ms} ms{(frontShown ? " over the previous picture" : " from the theme")}");
            if (ArtProbe) ProbeTvArt(id, back, front, slide, started, ms);
        });
    }

    /// <summary>Runs <paramref name="start"/> once <paramref name="el"/> has been part of two rendered frames (or after 250 ms at most).</summary>
    private void WhenDrawn(UIElement el, Action start)
    {
        int frames = 0; bool ran = false;
        EventHandler? h = null;
        DispatcherTimer? safety = null;
        void Go() { if (ran) return; ran = true; if (h is not null) CompositionTarget.Rendering -= h; safety?.Stop(); start(); }
        h = (_, _) => { if (++frames >= 2) Go(); };
        CompositionTarget.Rendering += h;
        safety = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Go(), Dispatcher);
        safety.Start();
    }

    /// <summary>Debug: every rendered frame of one transition (elapsed, opacities, slide offset), then a one-line summary.</summary>
    private void ProbeTvArt(int id, FramedImage back, FramedImage front, TranslateTransform? slide, System.Diagnostics.Stopwatch sw, int ms)
    {
        var frames = new List<string>();
        EventHandler? h = null;
        h = (_, _) =>
        {
            frames.Add($"{sw.ElapsedMilliseconds}:{back.Opacity:0.00}/{front.Opacity:0.00}{(slide is null ? "" : $"@{slide.X:0}")}");
            if (sw.ElapsedMilliseconds < ms + 200 && id == _tvArtTransitionId) return;
            CompositionTarget.Rendering -= h;
            int mid = frames.Count(f => { var o = double.Parse(f.Split(':')[1].Split('/')[0]); return o > 0.05 && o < 0.95; });
            Log.Info($"TV scene probe: {frames.Count} frames, {mid} intermediate (new picture between 5 % and 95 %): {string.Join(" ", frames)}");
        };
        CompositionTarget.Rendering += h;
    }
}
