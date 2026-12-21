using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.77 cut-off content at the edges:
/// <list type="bullet">
/// <item>My Collections (the plain rail): a move to a tile rests on the tile grid (RingStrip.SnapPlain), so the leftmost tile in view
/// is whole with its label and ring; where more tiles continue, the edge fades softly (never over the focused tile, which keeps a
/// full step of room from either edge).</item>
/// <item>Want to read (Grid view): the grid's viewport is a whole number of rows (the rest of the column is bottom padding with a quiet
/// "more below" cue), and Up / Down scroll by whole rows, so the focused cover, its caption and its ring are always complete and no
/// chopped tops of the next row show at the bottom. Poster sizes are unchanged.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== My Collections rail fade

    private string _v7FadeState = "";
    private bool _v7FadeHooked;
    private const double V7FadeW = 56;

    private void V7SyncColFade()
    {
        if (_wallScroll is null || _wallRing is null) return;
        if (!_v7FadeHooked) { _v7FadeHooked = true; _wallRing.Moved += V7SyncColFade; _wallScroll.SizeChanged += (_, _) => V7SyncColFade(); }
        bool on = WallPage == "Collections" && _wallHost is { Visibility: Visibility.Visible };
        double w = _wallScroll.ActualWidth;
        bool left = on && _wallRing.Pos > 0.5, right = on && _wallRing.Pos < _wallRing.PlainMax - 0.5;
        string state = on && w > 4 * V7FadeW ? $"{left}{right}{w:0}" : "off";
        if (state == _v7FadeState) return;
        _v7FadeState = state;
        if (state == "off" || (!left && !right)) { _wallScroll.OpacityMask = null; return; }
        double f = V7FadeW / w;
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        b.GradientStops.Add(new GradientStop(Color.FromArgb(left ? (byte)0x26 : (byte)0xFF, 0, 0, 0), 0));
        b.GradientStops.Add(new GradientStop(Colors.Black, f));
        b.GradientStops.Add(new GradientStop(Colors.Black, 1 - f));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(right ? (byte)0x26 : (byte)0xFF, 0, 0, 0), 1));
        b.Freeze();
        _wallScroll.OpacityMask = b;
        Log.Info($"v1.77 My Collections rail: edge fade {(left ? "left " : "")}{(right ? "right" : "")} (offset {_wallRing.Pos:0} of {_wallRing.PlainMax:0})");
    }

    /// <summary>The rail's tiles in view: whole or cut, with the focused tile's bounds (verification).</summary>
    private string DescribeColRail()
    {
        if (_wallScroll is null || WallPage != "Collections") return "not on My Collections";
        Rect view;
        try { view = _wallScroll.TransformToAncestor(this).TransformBounds(new Rect(_wallScroll.RenderSize)); } catch (InvalidOperationException) { return "?"; }
        var parts = new List<string>();
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            if (!b.IsVisible) continue;
            Rect r;
            try { r = b.TransformToAncestor(this).TransformBounds(new Rect(b.RenderSize)); } catch (InvalidOperationException) { continue; }
            if (r.Right <= view.Left || r.Left >= view.Right) continue;
            bool whole = r.Left >= view.Left - 0.5 && r.Right <= view.Right + 0.5;
            bool ringRoom = r.Left - 8 >= view.Left - 0.5 && r.Right + 8 <= view.Right + 0.5;
            parts.Add($"{i + 1}{(i == _wallIndex ? "*" : "")} {(whole ? ringRoom ? "whole" : "whole-noring" : "cut")} {r.Left:0}-{r.Right:0}");
        }
        return $"view {view.Left:0}-{view.Right:0}, offset {_wallRing?.Pos:0} of {_wallRing?.PlainMax:0}, fade '{_v7FadeState}': {string.Join(", ", parts)}";
    }

    // ===================================================================================================================== Want to read: whole rows

    private TextBlock? _v7WantMore;
    private bool _v7WantHooked;
    private double _v7WantRowH;
    private int _v7WantRows, _v7WantAllRows;

    private UniformGrid? V7WantGrid() => FindVisual<UniformGrid>(TvWantList);

    /// <summary>The grid's viewport as a whole number of rows (when the grid is taller than the column): the leftover height is
    /// bottom padding, with a quiet cue while rows continue below.</summary>
    private void V7FitWantRows()
    {
        if (!_v7WantHooked)
        {
            _v7WantHooked = true;
            if (TvWantScroll.Parent is FrameworkElement pg) pg.SizeChanged += (_, _) => V7QueueWantRows();
            TvWantList.SizeChanged += (_, _) => V7QueueWantRows();
            TvWantScroll.ScrollChanged += (_, _) => V7SyncWantMore();
            _v7WantMore = new TextBlock
            {
                Text = "⌄", FontSize = 30, Opacity = 0.55, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false, Visibility = Visibility.Collapsed, Margin = new Thickness(14, 0, 0, 0),
            };
            _v7WantMore.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
            AutomationProperties.SetName(_v7WantMore, "More rows below");
            if (TvWantScroll.Parent is Grid pgrid)
            {
                Grid.SetRow(_v7WantMore, Grid.GetRow(TvWantScroll)); Grid.SetColumn(_v7WantMore, Grid.GetColumn(TvWantScroll));
                pgrid.Children.Add(_v7WantMore);
            }
        }
        if (TvWantScroll.Parent is not Grid g || V7WantGrid() is not { } ug || ug.Children.Count == 0 || ug.Children[0] is not FrameworkElement cell0) return;
        int rowsAll = (int)Math.Ceiling(ug.Children.Count / (double)Math.Max(1, ug.Columns));
        double rowH = rowsAll > 0 && ug.ActualHeight > 1 ? ug.ActualHeight / rowsAll : cell0.ActualHeight; // the grid's real row pitch (cell + its margins)
        int row = Grid.GetRow(TvWantScroll);
        double allot = row < g.RowDefinitions.Count ? g.RowDefinitions[row].ActualHeight : 0;
        if (rowH <= 1 || allot <= 1) return;
        double top = TvWantList.Margin.Top;
        int fit = Math.Max(1, (int)Math.Floor((allot - top - 24) / rowH)); // 24: the cue's own band under the last row
        int rows = rowsAll;
        double h = rows > fit ? top + fit * rowH : double.NaN;
        // v1.78 the redesign: the viewport takes the whole column; rows still rest whole at the top, the next row peeks under a fade, and the
        // list's bottom room makes the last scroll position a row boundary too (no cut row at the top at the end)
        double bottomRoom = V8WantOn && rows > fit ? Math.Max(40, Math.Floor(allot - top - fit * rowH)) : 40;
        if (Math.Abs(TvWantList.Margin.Bottom - bottomRoom) > 0.5) TvWantList.Margin = new Thickness(TvWantList.Margin.Left, top, TvWantList.Margin.Right, bottomRoom);
        if (V8WantOn && rows > fit) h = Math.Floor(allot);
        bool changed = Math.Abs(_v7WantRowH - rowH) > 0.5 || _v7WantRows != fit || (double.IsNaN(h) != double.IsNaN(TvWantScroll.Height)) || (!double.IsNaN(h) && Math.Abs(TvWantScroll.Height - h) > 0.5);
        _v7WantRowH = rowH; _v7WantRows = fit; _v7WantAllRows = rows;
        if (!changed) { V7SyncWantMore(); return; }
        TvWantScroll.VerticalAlignment = VerticalAlignment.Top;
        TvWantScroll.Height = h;
        if (_v7WantMore is not null) _v7WantMore.Margin = new Thickness(14, double.IsNaN(h) ? 0 : V8WantOn ? h - 40 : h - 6, 0, 0);
        Log.Info($"v1.77 Want to read: grid viewport {(double.IsNaN(h) ? "auto (all rows fit)" : $"{fit} whole row(s), {h:0}")} of {allot:0} (row {rowH:0}, {rows} rows, {ug.Columns} columns)");
        Dispatcher.BeginInvoke(() => { V7SnapWantOffset("fit"); V7SyncWantMore(); }, DispatcherPriority.Loaded);
    }

    private bool _v7WantRowsQueued;
    private void V7QueueWantRows()
    {
        if (_v7WantRowsQueued) return;
        _v7WantRowsQueued = true;
        Dispatcher.BeginInvoke(() => { _v7WantRowsQueued = false; V7FitWantRows(); }, DispatcherPriority.Loaded);
    }

    private void V7SyncWantMore()
    {
        if (_v7WantMore is null) return;
        // rows continue below the last one in view (the list's bottom padding alone is not "more")
        double lastFirst = Math.Min(TvWantScroll.ScrollableHeight, V7WantRowOffset(_v7WantAllRows - _v7WantRows));
        bool more = TvWantScroll.IsVisible && !double.IsNaN(TvWantScroll.Height) && TvWantScroll.VerticalOffset < lastFirst - 1;
        var v = more ? Visibility.Visible : Visibility.Collapsed;
        if (_v7WantMore.Visibility != v) _v7WantMore.Visibility = v;
        V8SyncWantFade(); // v1.78 the peeking row's fade follows
    }

    private double V7WantRowOffset(int first) => first <= 0 ? 0 : TvWantList.Margin.Top + first * _v7WantRowH;

    /// <summary>Up / Down / focus on a cover: scroll by whole rows so that row is complete (cover, caption and ring).</summary>
    private bool V7WantReveal(FrameworkElement el)
    {
        if (_v7WantRowH <= 1 || double.IsNaN(TvWantScroll.Height) || !TvWantList.IsAncestorOf(el)) return false;
        double y;
        try { y = el.TransformToAncestor(TvWantList).Transform(new Point(0, el.ActualHeight / 2)).Y; } catch (InvalidOperationException) { return false; }
        int row = Math.Max(0, (int)Math.Floor((y - TvWantList.Margin.Top) / _v7WantRowH));
        double off = V8WantOffset; // v1.78 the glide's target while it runs
        int first = off <= 0.5 ? 0 : (int)Math.Round((off - TvWantList.Margin.Top) / _v7WantRowH);
        if (row < first) first = row;
        else if (row > first + _v7WantRows - 1) first = row - _v7WantRows + 1;
        double to = Math.Clamp(V7WantRowOffset(first), 0, TvWantScroll.ScrollableHeight);
        if (Math.Abs(to - off) > 0.5) V8WantScrollTo(to, animate: true); // v1.78 one short glide (at once outside the redesign)
        return true;
    }

    /// <summary>A restored or dragged offset back on a row boundary (the nearest; the selected cover stays in view).</summary>
    private void V7SnapWantOffset(string why)
    {
        if (_v7WantRowH <= 1 || double.IsNaN(TvWantScroll.Height) || !TvWantScroll.IsVisible || _v8WantAnim) return; // v1.78 a glide ends on a row
        double off = TvWantScroll.VerticalOffset;
        int first = off <= 0.5 ? 0 : (int)Math.Round((off - TvWantList.Margin.Top) / _v7WantRowH);
        double to = Math.Clamp(V7WantRowOffset(first), 0, TvWantScroll.ScrollableHeight);
        if (Math.Abs(to - off) > 0.5) { TvWantScroll.ScrollToVerticalOffset(to); Log.Info($"v1.77 Want to read: offset {off:0} → row {first + 1} ({to:0}) ({why})"); }
        if (PadNavigator.FocusOf(this) is FrameworkElement { Tag: "wcover" } f && TvWantList.IsAncestorOf(f)) Dispatcher.BeginInvoke(() => V7WantReveal(f), DispatcherPriority.Loaded);
    }

    private string DescribeWantRows()
    {
        var parts = new List<string>();
        Rect view;
        try { view = TvWantScroll.TransformToAncestor(this).TransformBounds(new Rect(TvWantScroll.RenderSize)); } catch (InvalidOperationException) { return "?"; }
        int cut = 0;
        // what shows: each cover with its caption (the cell's transparent padding around them is not content)
        foreach (var card in _wantCards)
            if (TvWantPart(card, "wcover") is FrameworkElement cv && cv.IsVisible && VisualTreeHelper.GetParent(cv) is FrameworkElement c)
            {
                Rect r;
                try { r = c.TransformToAncestor(this).TransformBounds(new Rect(c.RenderSize)); } catch (InvalidOperationException) { continue; }
                if (r.Bottom <= view.Top + 0.5 || r.Top >= view.Bottom - 0.5) continue;
                if (r.Top < view.Top - 0.5 || r.Bottom > view.Bottom + 0.5) cut++;
            }
        string focus = "none";
        if (PadNavigator.FocusOf(this) is FrameworkElement f && TvWantList.IsAncestorOf(f) && VisualTreeHelper.GetParent(f) is FrameworkElement cap)
        {
            try { var r = cap.TransformToAncestor(this).TransformBounds(new Rect(cap.RenderSize)); var fr = f.TransformToAncestor(this).TransformBounds(new Rect(f.RenderSize)); focus = $"cell {r.Top:0}-{r.Bottom:0} cover {fr.Top:0}-{fr.Bottom:0} ring {(fr.Top - 10 >= view.Top - 0.5 && r.Bottom <= view.Bottom + 0.5 ? "whole" : "CUT")}"; }
            catch (InvalidOperationException) { }
        }
        return $"view {view.Top:0}-{view.Bottom:0}, row {_v7WantRowH:0} x {_v7WantRows}, offset {TvWantScroll.VerticalOffset:0} of {TvWantScroll.ScrollableHeight:0}, cut covers {cut}, more cue {_v7WantMore?.Visibility}; focus {focus}";
    }
}

public partial class MainWindow
{
    private bool _v7ColFitted;

    /// <summary>v1.77 cause of the solo poster sometimes sitting left of the corner: on a reopen the strip was rebuilt and fitted while
    /// the opened view's state was not complete yet (V6FitColStrip returned false), so it got the Library carousel's fit (a ring of whole
    /// cards) and nothing fitted it again. After every refresh in the opened view the fit runs once more after layout.</summary>
    private void V7EnsureColFit()
    {
        if (!ColView) { _v7ColFitted = false; return; }
        _v7ColFitted = false;
        Dispatcher.BeginInvoke(() =>
        {
            if (!ColView || _v7ColFitted) return;
            FitWallStrip();
            if (_v7ColFitted)
            {
                if (_wallIndex >= 0) WallScrollTo(_wallIndex, animate: false);
                Log.Info("v1.77 opened collection: fitted again after the refresh (the first fit ran before the view was complete)");
            }
        }, DispatcherPriority.Loaded);
    }
}
