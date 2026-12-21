using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.74.1 page switches in TV Mode (VN Library and Game Shelf: tabs, Game Shelf pages, the shelf switch) are one coherent cut.
/// Cause of the 1.74 flashes (frames recorded with framerec): every tab switch faded the whole page layer (<c>TvPages</c>) in from
/// 40 % opacity through a bitmap cache, while the scene behind it (wallpaper layers, Want to read's flat surface) switched at once.
/// In Muted the wallpaper's dimming gradients live in the page layer, so the incoming wallpaper showed undimmed (bright) and the
/// page appeared over it, translucent, for ~150 ms; the cache of the fading layer could still hold the outgoing page. Then the
/// destination title's picture arrived ~0.5 s later and crossfaded (765 ms) over the previous page's picture, so two pages' art
/// (and, from My Collections, its poster row's backdrop) were visible together. Game Shelf's poster backdrop used its own 300 ms
/// fades on the same layers, unsynchronised with the shared transition (a running crossfade's completion could re-show a layer).
/// Now: the page layer switches at once (no entrance fade on page switches); the scene for the new page is shown at once when it is
/// ready; until then a picture of another title is dropped for the theme background (never the previous page's wallpaper); stale
/// loads are dropped by the scene version as before; Game Shelf's backdrop uses the shared transition.
/// </summary>
public partial class MainWindow
{
    private long _tvPageCutAt;
    private string? _tvPageCutWhy;
    /// <summary>What the scene shows now ("vn:&lt;id&gt;" / "gs:&lt;id&gt;"; null: theme or unknown).</summary>
    private string? _tvArtShownKey;

    private long _tvArtShownTick;

    /// <summary>The scene now shows <paramref name="key"/>'s picture (and when it started to).</summary>
    private void NoteTvArtShown(string key) { _tvArtShownKey = key; _tvArtShownTick = Stopwatch.GetTimestamp(); _tvArtShownOwn = !TvPageCutActive || _tvPageCutDrawn; }
    /// <summary>The shown picture was applied after the switch's first frame (not by an intermediate step of the switch itself).</summary>
    private bool _tvArtShownOwn;
    private bool _tvPageCutDrawn;

    /// <summary>The selection is one of the Wallpaper view strip's titles (a poster or a Play Next row).</summary>
    private bool WallShows(ViewModels.EntryViewModel vm) => _wallItems.Any(b => ReferenceEquals(b.DataContext, vm) || b.DataContext is ViewModels.PlayNextRowViewModel r && ReferenceEquals(r.Entry, vm));

    /// <summary>A page switch: the page layer is shown as it is now (any running entrance ends) and the next scene change is a cut.</summary>
    private void MarkTvPageCut(string why)
    {
        _tvPageCutAt = Stopwatch.GetTimestamp();
        _tvPageCutWhy = why;
        _tvPageCutDrawn = false;
        Dispatcher.BeginInvoke(() => _tvPageCutDrawn = true, System.Windows.Threading.DispatcherPriority.Loaded); // after the switch's layout and frame
        StopMotion(TvPages);
    }

    /// <summary>A page switch happened in the last second (its scene changes are shown at once).</summary>
    private bool TvPageCutActive => _tvPageCutAt != 0 && Stopwatch.GetElapsedTime(_tvPageCutAt) < TimeSpan.FromMilliseconds(1000);

    /// <summary>Called with the scene subject the new page wants (before its picture loads): a picture of another subject is dropped at
    /// once for the theme background, so the new page never shows over the previous page's wallpaper.</summary>
    private void CutStaleTvArt(string? key, string title)
    {
        if (!TvPageCutActive || key == _tvArtShownKey) return;
        if (_tvArtShownKey is not null && _tvArtShownOwn && _tvArtShownTick > _tvPageCutAt) return; // already this page's own picture (shown after the switch was drawn): it stays until the next one is ready
        bool shown = TvArtA.Opacity > 0.01 || TvArtB.Opacity > 0.01 || (_tvArtSoft?.Opacity ?? 0) > 0.01;
        FinishTvArtTransition();
        ++_tvArtTransitionId; // a transition's completion still queued never re-shows a layer
        foreach (var layer in new UIElement[] { TvArtA, TvArtB }) { layer.BeginAnimation(OpacityProperty, null); layer.Opacity = 0; }
        if (_tvArtSoft is not null) { _tvArtSoft.BeginAnimation(OpacityProperty, null); _tvArtSoft.Opacity = 0; }
        var n = HeroVisual.Neutral;
        TvArtGradient.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(ThemeService.Map(n.Left), 0), new(ThemeService.Map(n.Mid), 0.55), new(ThemeService.Map(n.Right), 1),
        }, 0);
        ApplyTvDim();
        _tvArtShownKey = null;
        if (shown) Log.Info($"TV scene: page switch ({_tvPageCutWhy}) → theme background until '{title}' is ready (the previous page's picture dropped)");
    }

    /// <summary>A scene change belongs to the page switch (within its window): shown at once. Not consumed by the first change: one switch can
    /// update the scene more than once while the page builds (Want to read → the Library page under My Collections → the collection's
    /// title), and a crossfade between those would show two pages' pictures together.</summary>
    private bool TakeTvPageCut() => TvPageCutActive;
}
