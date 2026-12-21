using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.77 Details pass:
/// <list type="bullet">
/// <item>Library Details: one real gutter between the text column and the gallery; the text column is measured from the page width
/// after reserving that gutter and the gallery, and the gallery gives way first at tight sizes. The synopsis reader's wider text host
/// is its own constraint: closing restores the column, title fit, meta rows and action row before the next frame.</item>
/// <item>Meta rows: tags are measured (the real pill widths, the "+N tags" button, its spacing and the focus outline) against the
/// cell's width in one row, and N counts every tag that is not shown; languages keep the complete overflow count inside the facts
/// cell ("EN · RU · AR  +15" → "EN · RU  +16"), with the full list in the column's accessible name and tooltip.</item>
/// <item>Sequel → B: the back stack keeps the loaded state (and the gallery's picture), a cached work is shown in the same
/// dispatcher turn, pending content holds the synopsis room so the action row stays in place, and the action-row fit runs before
/// the frame is drawn.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    internal const double V7Gutter = 56;      // Library Details: between the text column's right edge and the gallery
    internal const double V7GalleryMin = 560; // the gallery gives way first at tight sizes
    internal const double V7LibColMax = 780;  // Library Details' text column (v1.75: room for one action row)
    internal const double V7LibColMin = 480;

    /// <summary>The Library Details column's left offset inside TvDetails (Border margin 6 + padding 14).</summary>
    private double V7ColumnOffset => TvDetailsColumn.Margin.Left + TvDetailsColumn.Padding.Left;

    /// <summary>The Library Details text column width for a page width: 780 when there is room; at tight sizes the gallery gives way to
    /// 560 first, then the text column goes below 780.</summary>
    private double V7LibColumnWidth(double pageW) =>
        Math.Max(V7LibColMin, Math.Min(V7LibColMax, pageW - V7ColumnOffset - V7Gutter - V7GalleryMin));

    private double _v7LibCol = -1;

    /// <summary>Places the Library Details text column and its reader host, then the gallery from what is left after the gutter.
    /// While the synopsis reader is open the reader's own, wider host is used; the Details constraints are kept in <see cref="_v7LibCol"/>.</summary>
    private void V7LayoutLib(string why, bool refit)
    {
        if (!TvDetailsOpen || !_tvGallery) return;
        double w = TvDetails.ActualWidth;
        if (w <= 0) return;
        bool reading = _tvReadMore;
        double detailsCol = V7LibColumnWidth(w);
        double left = reading ? Math.Max(V7LibColMin, Math.Min(1100, w - 2 * V7Gutter)) : detailsCol;
        double host = reading ? Math.Max(240, left - 60) : Math.Max(240, left - 40);
        bool moved = Math.Abs(TvDetailsTop.Width - left) > 0.5 || Math.Abs(TvDetailsReadHost.Width - host) > 0.5;
        if (Math.Abs(TvDetailsTop.Width - left) > 0.5) TvDetailsTop.Width = left;
        if (Math.Abs(TvDetailsReadHost.Width - host) > 0.5) TvDetailsReadHost.Width = host;
        LayoutTvGallery();
        if (reading) { _v7LibCol = detailsCol; return; }
        bool changed = moved || Math.Abs(_v7LibCol - detailsCol) > 0.5;
        _v7LibCol = detailsCol;
        if (refit && changed) V7RefitLibDetails(why);
    }

    /// <summary>After a column change (open, resize, reader closed): the title, the meta rows and the action row are fitted again at
    /// once, in the same dispatcher turn, so the first frame already shows the final layout.</summary>
    private void V7RefitLibDetails(string why)
    {
        if (!V5LibOn || !TvDetailsOpen || _tvReadMore || TvDetails.DataContext is not EntryViewModel vm) return;
        TvDetails.UpdateLayout();
        Controls.TitleFit.FitNow(TvDetailsTitle);
        V5FillLibMeta(vm);
        V6FitLibRow();
        Log.Info($"v1.77 Library Details layout ({why}): column {TvDetailsTop.Width:0}, gallery {TvGallery.Width:0} at x {(TvDetails.ActualWidth - TvGallery.Width):0} (gutter {V7Gutter:0}); title {TvDetailsTitle.FontSize:0} px, {TvDetailsTitle.ActualWidth:0} wide; {DescribeV177Meta()}");
    }

    // ===================================================================================================================== tags (measured, one row)

    /// <summary>The data a tag row was filled from, so it can be rebuilt when its width changes (resize, reader closed).</summary>
    private sealed record V7TagState(IReadOnlyList<VndbTag>? Tags, bool ShowSpoilers, string MoreTag, Action<Button> OpenAll);

    private readonly Dictionary<WrapPanel, double> _v7TagWidth = new();
    private readonly HashSet<WrapPanel> _v7TagHooked = new();

    /// <summary>Three (or fewer) tag pills and "+N tags": pill widths are measured; the button, its spacing and the focus outline room
    /// are reserved first, and only the pills that fit beside the button are shown in the row. N includes every tag not shown.</summary>
    private void V5FillTags(WrapPanel host, IReadOnlyList<VndbTag>? tags, bool showSpoilers, string moreTag, Action<Button> openAll, double avail = 0)
    {
        var st = new V7TagState(tags, showSpoilers, moreTag, openAll);
        host.Tag = st;
        if (_v7TagHooked.Add(host))
            host.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged || host.Tag is not V7TagState s2 || e.NewSize.Width <= 1) return;
                if (_v7TagWidth.TryGetValue(host, out double last) && Math.Abs(last - e.NewSize.Width) < 0.5) return;
                V7BuildTags(host, s2, e.NewSize.Width, "width");
            };
        V7BuildTags(host, st, avail > 1 ? avail : host.ActualWidth, "fill");
    }

    private void V7BuildTags(WrapPanel host, V7TagState st, double avail, string why)
    {
        // keep focus on the row's control (a rebuild can replace the button it was on)
        string? focusedName = null;
        if (PadNavigator.FocusOf(this) is FrameworkElement fo && host.IsAncestorOf(fo)) focusedName = AutomationProperties.GetName(fo);
        host.Children.Clear();
        var (chips, more, hidden, all) = V5PickTags(st.Tags, st.ShowSpoilers);
        int pool = chips.Count + more;
        double fitW = avail > 1 ? Math.Max(0, avail - V6RingRoom) : 0; // the focus outline's room at the row's right end
        Border Pill(VndbTag t)
        {
            var tx = MtText(t.Name, 21, "T_FFF8F1EC"); tx.TextWrapping = TextWrapping.NoWrap; tx.TextTrimming = TextTrimming.CharacterEllipsis; tx.MaxWidth = 320;
            var chip = new Border { CornerRadius = new CornerRadius(22), Padding = new Thickness(20, 6, 20, 8), Margin = new Thickness(0, 0, 12, 12), Child = tx, BorderThickness = new Thickness(1) };
            chip.SetResourceReference(Border.BackgroundProperty, "MtSurfaceBrush");
            chip.SetResourceReference(Border.BorderBrushProperty, "MtBorderBrush");
            AutomationProperties.SetName(chip, $"Tag: {t.Name}");
            return chip;
        }
        Button MoreButton(string label)
        {
            var b = new Button { Style = (Style)FindResource("TvButton"), Tag = st.MoreTag, Height = 46, FontSize = 20, Padding = new Thickness(20, 0, 20, 0), Margin = new Thickness(0, 0, 12, 12),
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center } };
            AutomationProperties.SetName(b, $"All tags: {all.Count}{(hidden > 0 && !st.ShowSpoilers ? $", {hidden} spoiler or adult hidden" : "")}");
            AutomationProperties.SetHelpText(b, "All tags");
            b.Click += (_, _) => st.OpenAll(b);
            return b;
        }
        static double Measure(UIElement e)
        {
            if (e is FrameworkElement fe) fe.ApplyTemplate();
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return e.DesiredSize.Width; // includes the control's own Margin
        }
        string ButtonLabel(int shown) { int left = pool - shown; return left > 0 ? $"+ {left} tags" : "All tags"; }
        bool HasMore(int shown) => pool - shown > 0 || hidden > 0;
        int lead = Math.Min(chips.Count, 3);
        int take = lead;
        if (fitW > 0)
        {
            take = 0;
            for (int k = lead; k >= 0; k--)
            {
                double total = 0;
                for (int i = 0; i < k; i++) total += Measure(Pill(chips[i]));
                if (HasMore(k)) total += Measure(MoreButton(ButtonLabel(k)));
                if (total <= fitW) { take = k; break; }
            }
        }
        for (int i = 0; i < take; i++) host.Children.Add(Pill(chips[i]));
        if (HasMore(take)) host.Children.Add(MoreButton(ButtonLabel(take)));
        host.Visibility = host.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _v7TagWidth[host] = avail > 1 ? avail : -1;
        if (focusedName is { Length: > 0 } && host.Children.OfType<FrameworkElement>().FirstOrDefault(c => AutomationProperties.GetName(c) == focusedName) is { IsVisible: true } again)
            PadNavigator.SetFocus(again);
        Log.Info($"v1.77 Details tags ({why}): {take} pill(s) + {(HasMore(take) ? ButtonLabel(take) : "none")} on {avail:0} (outline {V6RingRoom:0}); hidden in all {all.Count - take}");
        if (why == "width") QueueTvHints();
    }

    // ===================================================================================================================== facts (languages fit their cell)

    private readonly HashSet<Grid> _v7FactsHooked = new();

    private void V7HookFacts(Grid g)
    {
        if (!_v7FactsHooked.Add(g)) return;
        g.SizeChanged += (_, e) => { if (e.WidthChanged) V7FitFacts(g, e.NewSize.Width); };
    }

    /// <summary>Fits every fact that carries its parts (languages) into its own column cell: the codes and the complete "+N" count
    /// stay whole; fewer codes are shown when the cell is tight ("EN · RU · AR  +15" → "EN · RU  +16").</summary>
    private void V7FitFacts(Grid g, double avail = 0)
    {
        if (g.Visibility != Visibility.Visible || g.ColumnDefinitions.Count == 0) return;
        double w = avail > 1 ? avail : g.ActualWidth;
        if (w <= 1) return;
        double cell = w / g.ColumnDefinitions.Count - 12 - 2; // the value's right margin + rounding
        if (cell <= 20) return;
        foreach (var col in g.Children.OfType<StackPanel>())
        {
            if (col.Tag is not DetailsFacts.Fact { Parts.Count: > 0 } fact) continue;
            var val = col.Children.OfType<TextBlock>().FirstOrDefault(t => (t.Tag as string) == "v7lang");
            if (val is null) continue;
            string fit = V7FitLanguages(fact.Parts!, val, cell);
            if (val.Text != fit) val.Text = fit;
        }
    }

    private static string V7FitLanguages(IReadOnlyList<string> parts, TextBlock proto, double maxW)
    {
        int n = parts.Count;
        if (n == 0) return "";
        for (int k = Math.Min(3, n); k >= 1; k--)
        {
            string s = DetailsFacts.LanguagesText(parts, k);
            if (V7TextWidth(s, proto) <= maxW) return s;
        }
        string only = $"+{n}"; // the complete overflow count always stays
        return V7TextWidth(only, proto) <= maxW ? only : only;
    }

    private static double V7TextWidth(string text, TextBlock proto)
    {
        var t = new TextBlock { Text = text, FontFamily = proto.FontFamily, FontSize = proto.FontSize, FontWeight = proto.FontWeight, FontStyle = proto.FontStyle, FontStretch = proto.FontStretch };
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return t.DesiredSize.Width;
    }

    /// <summary>The width the shared Details facts / tags cells have: the text column, or a share of the body before the first layout.</summary>
    private double V7DdInfoWidth()
    {
        if (TvDdInfo.ActualWidth > 1) return TvDdInfo.ActualWidth;
        double body = TvDdBody.ActualWidth > 1 ? TvDdBody.ActualWidth : 1893;
        return Math.Max(200, (body - 73) * (DdExpActive ? 0.40 : 0.45));
    }

    // ===================================================================================================================== pending synopsis (stable action row)

    private int _v7PendingVersion = -1;

    /// <summary>While a work loads: the synopsis placeholder fills the column's room (the same space the fitted preview takes), so
    /// the action row stays where the loaded page puts it.</summary>
    private void V7QueuePendingSynopsis(int version)
    {
        _v7PendingVersion = version;
        // v1.77 frames: applied at Loaded the loading page drew 4–5 frames with its actions high, then moved them down. When the column is
        // laid out the room is reserved now, before the first frame of the new title.
        if (TvDdInfo.ActualWidth > 1 && _v5Order)
        {
            TvDdInfo.UpdateLayout();
            V7ApplyPendingSynopsis(version);
            if (TvDdSynScroll.MinHeight > 0) { TvDdInfo.UpdateLayout(); V6QueueDdFit(); return; }
        }
        Dispatcher.BeginInvoke(() => V7ApplyPendingSynopsis(version), DispatcherPriority.Loaded);
    }

    private void V7ApplyPendingSynopsis(int version)
    {
        if (version != _ddVersion || version != _v7PendingVersion || !TvDdOpen || _ddReadMore || _ddSynFull.Length > 0 || !_v5Order) return;
        if (TvDdInfo.ActualWidth <= 1) { Dispatcher.BeginInvoke(() => V7ApplyPendingSynopsis(version), DispatcherPriority.Loaded); return; }
        double room = Math.Max(0, V5DdSynRoom());
        if (room > 0 && Math.Abs(TvDdSynScroll.MinHeight - room) > 0.5)
        {
            TvDdSynScroll.MinHeight = room;
            Log.Info($"v1.77 Details pending: synopsis holds {room:0} (column {TvDdInfo.ActualWidth:0}x{TvDdInfo.ActualHeight:0})");
        }
    }

    private void V7ClearPendingSynopsis()
    {
        _v7PendingVersion = -1;
        if (TvDdSynScroll.MinHeight > 0) TvDdSynScroll.MinHeight = 0;
    }

    // ===================================================================================================================== back stack (Sequel → B)

    /// <summary>What the work Details was left on: its picture / source inside the gallery (the list and index are in the trail).</summary>
    private sealed class V7DdSnap
    {
        public int Depth;
        public int Shot = -1;
        public DdSource Src;
        public int VndbPos = -1, MinePos = -1;
        public ImageSource? Preview; // the decoded picture shown, so Back draws it on its first frame
    }

    private readonly Stack<V7DdSnap> _v7Snaps = new();

    private void V7SnapshotForLink()
    {
        // called right after OpenDdLink pushed its trail step: that step's depth is the trail's count now
        if (_ddTrail.Count <= 1) _v7Snaps.Clear(); // a new root: nothing older belongs to this trail
        _v7Snaps.Push(new V7DdSnap
        {
            Depth = _ddTrail.Count, Shot = _ddShot, Src = _ddSrc, Preview = TvDdPreview.Source,
            VndbPos = _ddSrcPos.GetValueOrDefault(DdSource.Vndb, -1), MinePos = _ddSrcPos.GetValueOrDefault(DdSource.Mine, -1),
        });
    }

    /// <summary>The snapshot of the trail depth popped by CloseDdLink (null for a trail step that had no snapshot, e.g. a Series part).</summary>
    private V7DdSnap? V7TakeSnap(int depthBeforePop)
    {
        var snap = _v7Snaps.Count > 0 && _v7Snaps.Peek().Depth == depthBeforePop ? _v7Snaps.Pop() : null;
        if (_ddTrail.Count == 0) _v7Snaps.Clear();
        return snap;
    }

    /// <summary>Puts the gallery back on the source and picture it showed before the link was opened (after ShowDd rebuilt it).</summary>
    private void V7RestoreDdShots(V7DdSnap? snap)
    {
        if (snap is null || !TvDdOpen || snap.Shot < 0) return;
        if (snap.VndbPos >= 0) _ddSrcPos[DdSource.Vndb] = snap.VndbPos;
        if (snap.MinePos >= 0) _ddSrcPos[DdSource.Mine] = snap.MinePos;
        if (snap.Src == DdSource.Mine && _ddMine.Count > 0) _ddSrc = DdSource.Mine;
        int n = DdShotCount;
        if (n <= 0) return;
        _ddSrcPos[_ddSrc] = Math.Clamp(snap.Shot, 0, n - 1);
        BuildDdSrcTabs();
        BuildDdThumbs();
        SelectDdShot(_ddSrcPos[_ddSrc], focus: false);
        if (TvDdPreview.Source is null && snap.Preview is not null && _ddSrcPos[_ddSrc] == snap.Shot)
        {
            TvDdPreview.Source = snap.Preview; // the same picture, already decoded (its own load replaces it with the same image)
            if (TvDdShotsNote.Text == "Loading screenshot…") TvDdShotsNote.Text = "";
            Log.Info($"v1.77 Details: back stack picture {snap.Shot + 1} shown at once");
        }
    }

    /// <summary>Focus on the action that opened the linked work (Sequel / Previous work), or More when it sat in More: at once,
    /// now that the row is already fitted. False when it is not on the row (the caller falls back to the rail).</summary>
    private bool V7FocusLinkNow(string linkId)
    {
        if (!TvDdOpen || _ddReadMore || !MtDdOn) return false;
        // ShowDd's synchronous rebuild kept the outgoing page's focused action ("ddsave") as a pending refocus (BuildDdActionsCore → RefocusDdAction,
        // Loaded priority): it ran after this and put focus on Want to read. The opener is the target, so that pending refocus is dropped.
        _ddKeepPending = null;
        var b = V6DdLinkButton(linkId);
        if (b is not null && b.Visibility == Visibility.Visible)
        {
            PadNavigator.SetFocus(b); QueueTvHints();
            Log.Info($"v1.77 Details: focus on the opener {linkId} in the first frame ({PadNavigator.DescribeFocus(this)})");
            return true;
        }
        if (b is not null && _v6DdHidden.Contains(b) && TvDdActions.Children.OfType<Button>().FirstOrDefault(x => x.Tag as string == "ddmtmore" && x.Visibility == Visibility.Visible) is { } more)
        {
            PadNavigator.SetFocus(more); QueueTvHints();
            Log.Info($"v1.77 Details: the opener {linkId} is in More; focus on More ({PadNavigator.DescribeFocus(this)})");
            return true;
        }
        return false;
    }

    // ===================================================================================================================== verification

    private string DescribeV177Meta()
    {
        string Rect(FrameworkElement e, Visual rel, Rect? clip = null)
        {
            try
            {
                var r = e.TransformToAncestor(rel).TransformBounds(new Rect(e.RenderSize));
                return $"{r.Left:0}-{r.Right:0}";
            }
            catch (InvalidOperationException) { return "?"; }
        }
        string Tags(WrapPanel? w, Visual rel)
        {
            if (w is null) return "none";
            var parts = w.Children.Cast<UIElement>().Select(c => c switch
            {
                Border b when b.Child is TextBlock bt => $"'{bt.Text}' {Rect(b, rel)}",
                Button mb when mb.Content is TextBlock mt => $"[{mt.Text}] {Rect(mb, rel)}",
                _ => "?",
            });
            return $"{(w.Visibility == Visibility.Visible ? "on" : "off")} {Rect(w, rel)}: {string.Join(", ", parts)}";
        }
        string Facts(Grid? g, Visual rel)
        {
            if (g is null || g.Visibility != Visibility.Visible) return "hidden";
            var parts = g.Children.OfType<StackPanel>().Select(col =>
            {
                var val = col.Children.OfType<TextBlock>().LastOrDefault(t => (t.Tag as string) == "v7lang") ?? col.Children.OfType<StackPanel>().SelectMany(s => s.Children.OfType<TextBlock>()).FirstOrDefault(t => t.FontSize > 24);
                val ??= col.Children.OfType<TextBlock>().LastOrDefault();
                bool lang = (val?.Tag as string) == "v7lang";
                string full = lang ? $" text {Rect(val!, rel)} [{AutomationProperties.GetName(col)}]" : "";
                return $"{(lang ? "lang " : "")}'{val?.Text}' {Rect(col, rel)}{full}";
            });
            return $"{Rect(g, rel)} facts [{string.Join(" | ", parts)}]";
        }
        if (V5LibOn && TvDetailsOpen)
        {
            double gl = 0, gr = 0;
            try { var r = TvGallery.TransformToAncestor(TvDetails).TransformBounds(new Rect(TvGallery.RenderSize)); gl = r.Left; gr = r.Right; } catch (InvalidOperationException) { }
            return $"Library col {TvDetailsTop.Width:0} (right {V7ColumnOffset + TvDetailsTop.Width:0}) gallery {gl:0}-{gr:0} gutter {(gl - V7ColumnOffset - TvDetailsTop.Width):0}; {Facts(_v5LFacts, TvDetails)}; tags {Tags(_v5LTags, TvDetails)}";
        }
        if (MtDdOn && TvDdOpen)
        {
            double dl = 0, dr = 0;
            try { var r = TvDdInfo.TransformToAncestor(TvDdBody).TransformBounds(new Rect(TvDdInfo.RenderSize)); dl = r.Left; dr = r.Right; var g = TvDdShotsCol.TransformToAncestor(TvDdBody).TransformBounds(new Rect(TvDdShotsCol.RenderSize)); return $"Details col {dl:0}-{dr:0} gallery {g.Left:0}-{g.Right:0} gutter {(g.Left - dr):0}; {Facts(_mtDdFacts, TvDdInfo)}; tags {Tags(_mtDdTags, TvDdInfo)}"; } catch (InvalidOperationException) { }
        }
        return "not in Details";
    }

    private string RectOf(FrameworkElement e)
    {
        try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"@{r.Left:0},{r.Top:0}-{r.Right:0},{r.Bottom:0}"; }
        catch (InvalidOperationException) { return "@?"; }
    }

    private bool DebugV177(string verb, string name)
    {
        switch (verb)
        {
            case "meta": Log.Info($"Debug meta ({name}): {DescribeV177Meta()}"); return true;
            case "libread": Log.Info($"Debug libread ({name}): reader {_tvReadMore}, read host {TvDetailsReadHost.Width:0}, column {TvDetailsTop.Width:0}, gallery {TvGallery.Width:0}, title {TvDetailsTitle.FontSize:0}"); return true;
            case "gal": Log.Info($"Debug gal ({name}): source {ShotSourceName(_tvShotSource)} at {_galIndex + 1} / {_tvFrames.Count}; tabs [{string.Join(", ", TvShotTabs().Select(t => AutomationProperties.GetName(t)))}]; mine {(TvDetails.DataContext as EntryViewModel)?.Personal.Count}; focus {PadNavigator.DescribeFocus(this)}"); return true;
            case "colcap":
            {
                string B(Button? b)
                {
                    if (b is null) return "none";
                    string r = RectOf(b);
                    return $"'{AutomationProperties.GetName(b)}' {b.Visibility}/{(b.IsVisible ? "vis" : "out")}/{(b.IsEnabled ? "on" : "off")} {r}";
                }
                var add = _wallItems.FirstOrDefault(x => x.DataContext is ColAddTile) as Button;
                string addInfo = add is null ? "none" : $"{AutomationProperties.GetName(add)} at {RectOf(add)}";
                string strip = string.Join(", ", _wallItems.Select(x => WallTitleOf(x.DataContext) + " " + RectOf(x)));
                Log.Info($"Debug colcap ({name}): actions {_wallActions?.Visibility} [{B(_wallPlay)} | {B(_wallDetails)}]; caption {_mtWallCap?.Visibility} '{_mtWallTitle?.Text}'; add tile {addInfo}; strip [{strip}]; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "ddpend": Log.Info($"Debug ddpend ({name}): synopsis min {TvDdSynScroll.MinHeight:0} max {TvDdSynScroll.MaxHeight:0} actual {TvDdSynScroll.ActualHeight:0}; text '{TvDdSynopsis.Text[..Math.Min(40, TvDdSynopsis.Text.Length)]}'; actions [{string.Join(" | ", TvDdActions.Children.OfType<Button>().Select(b => V6ActionText(b)))}]"); return true;
            default: return DebugV177Play(verb, name);
        }
    }
}
