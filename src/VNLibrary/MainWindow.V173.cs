using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.73:
/// <list type="bullet">
/// <item><b>Show original titles</b> (Settings › Appearance, <c>showOriginalTitles</c>): one switch for the secondary original-language
/// line wherever it is drawn (Library home caption, Details, Discover / Series part Details, Want to read, Want search results).
/// Off collapses the line (no gap). Applies at once; search is unaffected.</item>
/// <item><b>Library home bottom inset</b>: the caption block's buttons end on the same line as the poster row's covers
/// (<see cref="MtAlignHomeBottom"/>), measured, so it holds at every UI size and resolution.</item>
/// <item><b>Carousel neighbours</b>: opaque covers under a black veil (<see cref="WallSideDim"/>) instead of 76 % opacity, which let the
/// wallpaper bleed through and washed light covers out.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ---------- Show original titles ----------

    /// <summary>The original-title line for <paramref name="title"/> as the setting says ("" = collapse it).</summary>
    internal string AltLine(string? original, string? title) => OriginalTitleLine.For(original, title, S.Settings.ShowOriginalTitles);

    internal void SetShowOriginalTitles(bool on, string how)
    {
        if (S.Settings.ShowOriginalTitles == on) return;
        S.Settings.ShowOriginalTitles = on;
        S.SaveSettings();
        Log.Info($"Show original titles → {(on ? "on" : "off")} ({how})");
        RefreshOriginalTitleLines();
    }

    /// <summary>Redraws every place that shows the line now (the pages behind Settings included), keeping focus and scroll.</summary>
    private void RefreshOriginalTitleLines()
    {
        try
        {
            MtUpdateWallCap();
            if (_mtWallApplied) Dispatcher.BeginInvoke(MtFitWallCap, System.Windows.Threading.DispatcherPriority.Loaded);
            if (TvDetailsOpen && TvDetails.DataContext is EntryViewModel vm) MtApplyDetails(vm);
            if (TvDdOpen && DdRow is { } r) MtFillDdMeta(r);
            if (_want is { } w) ShowWant(w, keepScroll: true);
            string lines = string.Join(" | ", new[] { ("home", _mtWallAlt), ("details", _mtDetAlt), ("discover", _mtDdAlt) }
                .Where(x => x.Item2 is not null).Select(x => $"{x.Item1} '{x.Item2!.Text}' {x.Item2.Visibility}"));
            Log.Info($"Show original titles: lines now {lines}; want '{TvWantAlt.Text}' {TvWantAlt.Visibility}");
        }
        catch (Exception ex) { Log.Warn($"Show original titles: refresh failed: {ex.Message}"); }
    }

    // ---------- Library home: one bottom line for the actions and the poster row ----------

    /// <summary>Moves the lower-left caption so the bottom of Play / Details is the bottom of the poster row's covers. The inset is
    /// measured from the strip (the selected cover's own box; a neighbour's scale is anchored at its bottom, so every cover shares that
    /// line), so it follows 4K / 1080p and every UI size without constants of its own.</summary>
    private void MtAlignHomeBottom()
    {
        var anchorBtn = _alChoose is { IsVisible: true } ac ? ac : _wallPlay; // v1.82 the Add game tile: Choose folder stands where Play was
        if (!_mtWallApplied || _mtWallCap is null || _wallHost is null || anchorBtn is null || !anchorBtn.IsVisible || _wallHost.ActualHeight <= 0) return;
        var poster = _wallItems.ElementAtOrDefault(_wallIndex) ?? _wallItems.FirstOrDefault(b => b.IsVisible);
        if (poster is null || !poster.IsVisible || !_wallHost.IsAncestorOf(poster)) return;
        try
        {
            double coverBottom = poster.TransformToAncestor(_wallHost).TransformBounds(new Rect(0, 0, poster.ActualWidth, poster.ActualHeight)).Bottom + (ColView ? V6LabelRoom : 0); // v1.76 the labels under the covers
            double inset = _wallHost.ActualHeight - coverBottom; // the shared bottom inset
            double playBottom = anchorBtn.TransformToAncestor(_mtWallCap).TransformBounds(new Rect(0, 0, anchorBtn.ActualWidth, anchorBtn.ActualHeight)).Bottom;
            double below = _mtWallCap.ActualHeight - playBottom; // the caption's own room under its buttons
            double margin = inset - below; // may be negative: the strip itself reaches below the page row (into the footer band)
            if (Math.Abs(_mtWallCap.Margin.Bottom - margin) > 0.5)
            {
                var m = _mtWallCap.Margin;
                _mtWallCap.Margin = new Thickness(m.Left, m.Top, m.Right, margin);
                Log.Info($"Home bottom line: inset {inset:0.#} (cover bottom {coverBottom:0.#} of {_wallHost.ActualHeight:0.#}); caption margin {margin:0.#} (buttons {below:0.#} above the caption's edge)");
            }
        }
        catch (InvalidOperationException) { } // not in the same visual tree yet: the next layout pass measures again
    }

    // ---------- Continue (Wallpaper view) ----------

    /// <summary>What Continue's Wallpaper strip shows: the recently played titles (<see cref="RecentPlays.Pick"/>: any manual status, newest
    /// first; the same list as the Rail view), then the Play Next rows whose game isn't already among them, in queue order.</summary>
    private List<object> ContinueWallData()
    {
        // v1.77 two sections: Continue (recently played, not Finished, not queued) and then Play Next (every queued row, in queue
        // order; membership is only the queue). 1.73–1.76 merged a queued title into its recent poster, so a title just added could
        // not be found, and a Finished title stayed.
        var queued = _vm.PlayNext.Select(r => r.Id).ToHashSet(); // a row's id is its entry's id (set before the row has its Entry)
        var list = new List<object>(_tvRecent.Where(v => !queued.Contains(v.Id)));
        list.AddRange(_vm.PlayNext);
        return list;
    }

    /// <summary>The Continue strip's item for a game (its recent-play poster first) or for a Play Next row.</summary>
    private object? ContinueWallFind(EntryViewModel? vm, Guid? rowId)
    {
        var items = ContinueWallData();
        if (rowId is Guid g && items.OfType<PlayNextRowViewModel>().FirstOrDefault(r => r.Id == g) is { } byRow) return byRow;
        if (vm is null) return null;
        return items.FirstOrDefault(o => o is EntryViewModel v && v.Id == vm.Id) ?? items.OfType<PlayNextRowViewModel>().FirstOrDefault(r => r.Entry?.Id == vm.Id);
    }

    private string DescribeWallItems() =>
        $"{WallPage} [{string.Join(", ", _wallItems.Select((b, i) => $"{i + 1} '{WallTitleOf(b.DataContext)}' {(b.DataContext is PlayNextRowViewModel ? "queue" : b.DataContext is EntryViewModel ? "recent" : b.DataContext?.GetType().Name)}{(i == _wallIndex ? " *" : "")}"))}]";

    private string DescribeWallStyle() =>
        string.Join(", ", _wallItems.Where(b => b.IsVisible).Select((b, i) => $"'{WallTitleOf(b.DataContext)}' scale {Controls.RingStrip.PartsOf(b).Scale.ScaleX:0.00} opacity {b.Opacity:0.00} veil {WallDimOf(b):0.00}"));

    // ---------- carousel neighbours ----------

    /// <summary>The black veil over a carousel neighbour (the cover itself stays opaque). 0.22: FLOWERS (light) and Tsui (dark) both read as
    /// "behind" on the same wallpaper without going muddy.</summary>
    private const double WallSideDim = 0.22;

    private static void SetWallDim(Button b, double to, bool animate)
    {
        if (b.Template?.FindName("Dim", b) is not FrameworkElement dim) { b.ApplyTemplate(); if (b.Template?.FindName("Dim", b) is not FrameworkElement d2) return; dim = d2; }
        if (animate) dim.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(170)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        else { dim.BeginAnimation(OpacityProperty, null); dim.Opacity = to; }
    }

    private static double WallDimOf(Button b) => b.Template?.FindName("Dim", b) is FrameworkElement d ? d.Opacity : 0;
}
