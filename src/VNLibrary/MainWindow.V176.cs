using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.76 Details fixes on the shared TV Details layout (Library, Continue, Discover, Want to read, Search VNDB):
/// <list type="bullet">
/// <item>Title rows: developer · year, title and badges are separate rows with explicit gaps; the title's line height comes from the
/// font's own line spacing (1.75 used 1.09–1.16 of the size, so the serif's ascenders reached into the developer line), and its width
/// ends at the text column (Library's title row borrowed the cover's extra width and ran into the gallery). TitleFit still wraps to
/// two lines and steps the size down before any ellipsis; a cut title is readable in full in the reader (Y).</item>
/// <item>Action row: one line. Secondary actions that don't fit at the measured width move into More (their controller access stays:
/// More lists them first); Previous work / Sequel are row actions ("Sequel · Title") next to one Series.</item>
/// <item>Synopsis preview: the room the column leaves after the action row and its focus outline (no four-line cap); the reader (Y) is
/// a dedicated view: compact header with the full title, the complete text in a tall scrolling area.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>Room kept around a focused control for its ring (6 outside) and glow (9 more).</summary>
    private const double V6RingRoom = 16;

    // ===================================================================================================================== titles

    /// <summary>Line height for a display title: the font's own line spacing (never tighter than 1.2 of the size).</summary>
    private static double V6TitleLine(TextBlock t, double size) => Math.Ceiling(size * Math.Max(1.2, (t.FontFamily?.LineSpacing ?? 1.2) + 0.02));

    /// <summary>Gives a fitted title its real line height and re-captures TitleFit's base (size / line ratio / lines).</summary>
    private static void V6FitTitle(TextBlock title, double baseSize, int lines)
    {
        double lh = V6TitleLine(title, baseSize);
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        Controls.TitleFit.SetLines(title, lines);
        if (Math.Abs(title.LineHeight - lh) > 0.5 || Math.Abs(title.FontSize - baseSize) > 0.01)
        {
            title.LineHeight = lh;
            title.FontSize = baseSize - 0.5; title.FontSize = baseSize; // TitleFit re-captures on a size set from code
        }
        title.MaxHeight = lh * lines + 2;
    }

    /// <summary>Shared Details (TvDdPage): kicker / alt / title / pill as separate rows.</summary>
    private void V6TitleDd()
    {
        if (!MtDdOn) return;
        V6FitTitle(TvDdTitle, 62, 2);
        TvDdTitle.Margin = new Thickness(0, 4, 0, 0);
        if (_mtDdKicker is not null) _mtDdKicker.Margin = new Thickness(4, 4, 0, 8);
        if (_mtDdAlt is not null) _mtDdAlt.Margin = new Thickness(4, 0, 0, 6);
        if (_v5Pill is not null) _v5Pill.Margin = new Thickness(2, 14, 0, 0);
    }

    /// <summary>Library Details: the same rows; the title ends at the text column (not under the gallery).</summary>
    private void V6TitleLib()
    {
        if (!V5LibOn) return;
        V6FitTitle(TvDetailsTitle, 60, 2);
        TvDetailsTitle.Margin = new Thickness(0, 4, 0, 0);
        if (_v5LKicker is not null) _v5LKicker.Margin = new Thickness(4, 4, 0, 8);
        if (_mtDetAlt is not null) _mtDetAlt.Margin = new Thickness(2, 0, 0, 6);
        if (_v5LPill is not null) _v5LPill.Margin = new Thickness(2, 14, 0, 0);
        // the head borrows the cover's extra width (negative right margin); the title column gives it back
        if (TvDetailsTitle.Parent is FrameworkElement col)
        {
            double back = Math.Max(0, -TvDetailsHead.Margin.Right);
            if (Math.Abs(col.Margin.Right - back) > 0.5) col.Margin = new Thickness(col.Margin.Left, col.Margin.Top, back, col.Margin.Bottom);
        }
    }

    /// <summary>True when the title had to be cut even at its smallest size (the reader then shows it whole).</summary>
    private static bool V6TitleCut(TextBlock t) => t.IsVisible && Controls.TitleFit.Describe(t).Contains("TRIMMED", StringComparison.Ordinal);

    private bool V6DdTitleCut => MtDdOn && V6TitleCut(TvDdTitle);

    // ===================================================================================================================== action row (shared Details)

    private readonly List<Button> _v6DdHidden = new();
    private bool _v6DdFitHooked, _v6DdFitQueued;

    /// <summary>Lower keeps its place longer. The primary (first) and More always stay.</summary>
    /// <remarks>v1.80 Series keeps its place longest (it sits right after the primary); Trailer &amp; news goes into More first, then
    /// Previous work, then Sequel (1.79 kept a Sequel link before Series, so a middle part with both links lost Series to More while
    /// the last part, with only Previous work, kept it).</remarks>
    private static int V6Keep(Button b) => (b.Tag as string) switch
    {
        "ddmtlink" when b.DataContext is VndbRelations.Link { Kind: VndbRelations.LinkKind.Previous } => 5,
        "ddmtlink" => 4, "ddmtseries" => 1, "ddmedia" => 6, "ddplay" => 0, _ => 3,
    };

    /// <summary>The row's rank (v1.80): primary → Series → the route's own actions → Sequel / Previous work → Trailer &amp; news → More → Retry.</summary>
    private static int V8RowRank(Button b, int index) => index == 0 && b.Tag as string is not ("ddmtseries" or "ddmtlink" or "ddmedia" or "ddmtmore" or "ddretry") ? 0 : (b.Tag as string) switch
    {
        "ddmtseries" => 1,
        "ddmtlink" when b.DataContext is VndbRelations.Link { Kind: VndbRelations.LinkKind.Previous } => 4,
        "ddmtlink" => 3, "ddmedia" => 5, "ddmtmore" => 6, "ddretry" => 7, _ => 2,
    };

    /// <summary>
    /// v1.80 one order for the shared Details row, whatever arrived first (relationship data and Steam media load after the row is
    /// built; returning from another title rebuilds it). Children move only when the order differs; focus stays on its button.
    /// </summary>
    private void V8OrderDdRow()
    {
        var all = TvDdActions.Children.OfType<Button>().ToList();
        if (all.Count < 2) return;
        var want = all.Select((b, i) => (b, r: V8RowRank(b, i), i)).OrderBy(x => x.r).ThenBy(x => x.i).Select(x => x.b).ToList();
        if (want.SequenceEqual(all)) return;
        var focused = all.FirstOrDefault(b => b.IsKeyboardFocusWithin);
        foreach (var b in all) TvDdActions.Children.Remove(b);
        foreach (var b in want) TvDdActions.Children.Add(b);
        if (focused is not null && !focused.IsKeyboardFocusWithin) PadNavigator.SetFocus(focused);
    }

    private void V6QueueDdFit()
    {
        if (!MtDdOn || _ddReadMore) return;
        // v1.77 when the column is laid out the fit runs now (the same dispatcher turn as the rebuild), so no frame ever shows the
        // row before its fit (Series on the row with More wrapped, then Series in More)
        if (TvDdInfo.ActualWidth > V6RingRoom + 1) { V6FitDdRow(); return; }
        V6QueueDdFitDeferred();
    }

    private void V6QueueDdFitDeferred()
    {
        if (_v6DdFitQueued) return;
        _v6DdFitQueued = true;
        Dispatcher.BeginInvoke(() => { _v6DdFitQueued = false; V6FitDdRow(); }, DispatcherPriority.Loaded);
    }

    /// <summary>One line of actions at the column's width: the lowest-priority secondary actions move into More until it fits.</summary>
    private void V6FitDdRow()
    {
        if (!_v6DdFitHooked) { _v6DdFitHooked = true; TvDdInfo.SizeChanged += (_, e) => { if (e.WidthChanged && MtDdOn) V6QueueDdFitDeferred(); }; }
        if (!MtDdOn || _ddReadMore) return;
        V8OrderDdRow(); // v1.80
        var all = TvDdActions.Children.OfType<Button>().ToList();
        foreach (var b in _v6DdHidden) if (all.Contains(b)) b.Visibility = Visibility.Visible;
        _v6DdHidden.Clear();
        double avail = TvDdInfo.ActualWidth - V6RingRoom;
        if (avail <= 0) { V6QueueDdFitDeferred(); return; }
        if (all.Count == 0) return;
        var more = all.FirstOrDefault(b => b.Tag as string == "ddmtmore");
        double W(Button b) { b.ApplyTemplate(); b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return b.DesiredSize.Width; }
        double total = all.Where(b => b.Visibility != Visibility.Collapsed).Sum(W);
        if (more is not null)
        {
            var drop = all.Skip(1).Where(b => !ReferenceEquals(b, more) && b.Tag as string != "ddretry" && b.Visibility != Visibility.Collapsed)
                .OrderByDescending(V6Keep).ThenByDescending(all.IndexOf).ToList();
            foreach (var b in drop)
            {
                if (total <= avail) break;
                total -= W(b);
                bool had = b.IsKeyboardFocusWithin;
                b.Visibility = Visibility.Collapsed;
                _v6DdHidden.Add(b);
                if (had) PadNavigator.SetFocus(more);
            }
        }
        Log.Info($"v1.76 Details row: {all.Count(b => b.Visibility == Visibility.Visible)} on the row ({total:0} of {avail:0}){(_v6DdHidden.Count > 0 ? $"; in More: {string.Join(", ", _v6DdHidden.Select(V6ActionText))}" : "")}");
        QueueTvHints();
    }

    private static string V6ActionText(Button b) => AutomationProperties.GetHelpText(b) is { Length: > 0 } h && !h.StartsWith("Open ", StringComparison.Ordinal) ? h
        : b.Content switch { string s => s, TextBlock t => t.Text, StackPanel sp => string.Join(" ", sp.Children.OfType<TextBlock>().Select(x => x.Text).Where(x => x != "→")), _ => AutomationProperties.GetName(b) };

    /// <summary>Rows for the actions that didn't fit (first in More; each runs the button's own click).</summary>
    private void V6HiddenRows(List<SheetRow> rows, IEnumerable<Button> hidden, string key)
    {
        int at = 0;
        foreach (var b in hidden.ToList())
        {
            var btn = b;
            string text = btn.DataContext is VndbRelations.Link l ? $"{l.Label}: {l.Title}" : V6ActionText(btn);
            rows.Insert(at++, new SheetRow(null, false, text, false, text, () => btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btn))) { Key = $"{key}:{at}" });
        }
    }

    /// <summary>Previous work / Sequel as row actions ("Sequel · Beskonechnoye Leto 2"), one per verified link, after Series.</summary>
    private void V6SyncDdLinks()
    {
        if (!MtDdOn) return;
        var links = TvDdLinks.Children.OfType<Button>().Select(b => b.DataContext).OfType<VndbRelations.Link>().ToList();
        var cur = TvDdActions.Children.OfType<Button>().Where(b => b.Tag as string == "ddmtlink").ToList();
        if (cur.Select(b => ((VndbRelations.Link)b.DataContext).Id).SequenceEqual(links.Select(l => l.Id))) return;
        string? focused = cur.FirstOrDefault(b => b.IsKeyboardFocusWithin)?.DataContext is VndbRelations.Link fl ? fl.Id : null;
        foreach (var b in cur) { TvDdActions.Children.Remove(b); _v6DdHidden.Remove(b); }
        foreach (var l in links)
        {
            var label = new TextBlock { Text = l.Label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "AccentHoverBrush");
            var name = new TextBlock { Text = l.Title, MaxWidth = 330, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "ddmtlink", DataContext = l, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12), VerticalContentAlignment = VerticalAlignment.Center,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, new TextBlock { Text = "  ·  ", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 }, name } } };
            AutomationProperties.SetName(b, $"{l.Label}: {l.Title}");
            AutomationProperties.SetHelpText(b, $"Open {l.Label.ToLowerInvariant()}");
            var link = l;
            b.Click += (_, _) => OpenDdLink(link, b);
            var anchor = TvDdActions.Children.OfType<Button>().FirstOrDefault(x => x.Tag as string is "ddmedia" or "ddmtmore" or "ddretry");
            if (anchor is not null) TvDdActions.Children.Insert(TvDdActions.Children.IndexOf(anchor), b); else TvDdActions.Children.Add(b);
            if (focused == l.Id) Dispatcher.BeginInvoke(() => { if (b.IsVisible) PadNavigator.SetFocus(b); }, DispatcherPriority.Loaded);
        }
        Log.Info($"v1.76 Details: relationship actions {(links.Count == 0 ? "none" : string.Join(", ", links.Select(l => $"{l.Label} {l.Id}")))}");
        V6QueueDdFit();
        QueueTvHints();
    }

    /// <summary>The row action for a link (null when it isn't on the row now).</summary>
    private Button? V6DdLinkButton(string id) => TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtlink" && (b.DataContext as VndbRelations.Link)?.Id == id);

    // ===================================================================================================================== synopsis reader (shared Details)

    private bool _v6ReaderOn;

    /// <summary>The dedicated reading view: the cover, facts, tags and Read more give way to a compact header (the full title) and the
    /// complete text in a tall scrolling area; closing restores the page.</summary>
    private void V6DdReader(bool open)
    {
        if (open == _v6ReaderOn) return;
        if (open && !MtDdOn) return;
        _v6ReaderOn = open;
        if (open)
        {
            TvDdHead.Visibility = Visibility.Collapsed;
            if (_mtDdMeta is not null) _mtDdMeta.Visibility = Visibility.Collapsed;
            if (_v5ReadRow is not null) _v5ReadRow.Visibility = Visibility.Collapsed;
            TvDdSynLabel.Inlines.Clear();
            var kick = new Run("SYNOPSIS") { FontSize = 20, FontWeight = FontWeights.SemiBold };
            kick.SetResourceReference(TextElement.ForegroundProperty, "AccentHoverBrush");
            var title = new Run(DdRow?.Title ?? "") { FontSize = 40, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextElement.FontFamilyProperty, "SerifDisplayFont");
            title.SetResourceReference(TextElement.ForegroundProperty, "T_FFF8F1EC");
            TvDdSynLabel.Inlines.Add(kick); TvDdSynLabel.Inlines.Add(new LineBreak()); TvDdSynLabel.Inlines.Add(title);
            TvDdSynLabel.TextWrapping = TextWrapping.Wrap;
            TvDdSynLabel.LineHeight = double.NaN;
            TvDdSynLabel.Margin = new Thickness(4, 6, 0, 6);
            TvDdSynLabel.Visibility = Visibility.Visible;
            TvDdSynHost.Margin = new Thickness(4, 18, 0, 0);
            V5DdOrder(false); // the stock order: the text host fills the column (the shared layout docks it at the top, sized to the preview)
        }
        else
        {
            TvDdHead.Visibility = Visibility.Visible;
            TvDdSynLabel.Inlines.Clear();
            TvDdSynLabel.Text = "Synopsis";
            TvDdSynLabel.Margin = new Thickness(4, 16, 0, 0);
            TvDdSynHost.Margin = new Thickness(4, 14, 0, 0);
            V5DdOrder(MtDdOn); // the shared order again (synopsis under the facts, Read more, the action row)
            V5SyncReadRow(); // Read more (the opener) is back before focus returns to it
        }
        Log.Info($"v1.76 Details: reader {(open ? "open (compact header, full text)" : "closed")}");
    }

    /// <summary>B from the reader: focus back on the control that opened it once it is laid out again (the Read more link is re-added to
    /// the column in the same pass); the first action when that control is gone.</summary>
    private void V6RestoreReaderOpener(FrameworkElement? back)
    {
        TvDdSynStop.Focusable = true; // keeps focus inside the page for the one pass
        Dispatcher.BeginInvoke(() =>
        {
            TvDdSynStop.Focusable = false;
            if (!TvDdOpen || _ddReadMore) return;
            V5SyncReadRow(); TvDdCard.UpdateLayout();
            Log.Info($"v1.76 Details: reader opener {(back is null ? "none" : AutomationProperties.GetName(back))} visible {back?.IsVisible}, in page {(back is not null && TvDdPage.IsAncestorOf(back))}; read row {_v5ReadRow?.Visibility} in column {(_v5ReadRow is not null && TvDdInfo.Children.Contains(_v5ReadRow))}; order {_v5Order}; available {DdSynopsisAvailable}, cut {_ddSynCut}");
            if (back is { IsVisible: true, Focusable: true } && TvDdPage.IsAncestorOf(back)) PadNavigator.SetFocus(back);
            else FocusDdActions();
            Log.Info($"v1.76 Details: reader closed; focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    // ===================================================================================================================== Library Details row

    private readonly List<Button> _v6LibHidden = new();
    private bool _v6LibHooked;

    /// <summary>Library Details: Play / Resume and More always on one line; Trailer &amp; news, then Series, move into More when the
    /// column is too narrow for them (More lists them above the game menu).</summary>
    private void V6FitLibRow()
    {
        if (!_v6LibHooked) { _v6LibHooked = true; TvDetailsTop.SizeChanged += (_, e) => { if (e.WidthChanged && TvDetailsOpen && V5LibOn && !_tvReadMore) Dispatcher.BeginInvoke(V6FitLibRow, DispatcherPriority.Loaded); }; }
        foreach (var b in _v6LibHidden) b.Visibility = Visibility.Visible;
        _v6LibHidden.Clear();
        if (!V5LibOn || !TvDetailsOpen || _tvReadMore) return;
        var all = TvDetailsActions.Children.OfType<Button>().Where(b => b.Visibility != Visibility.Collapsed).ToList();
        double avail = (TvDetailsTop.ActualWidth > 0 ? TvDetailsTop.ActualWidth : TvDetailsTop.Width) - V6RingRoom;
        double W(Button b) { b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return b.DesiredSize.Width; }
        double total = all.Sum(W);
        if (_mtDetMenu is { Visibility: Visibility.Visible })
            foreach (var b in all.Where(b => b.Tag as string is "dsteam" or "ddseries").OrderBy(b => b.Tag as string == "dsteam" ? 0 : 1))
            {
                if (total <= avail) break;
                total -= W(b);
                bool had = b.IsKeyboardFocusWithin;
                b.Visibility = Visibility.Collapsed;
                _v6LibHidden.Add(b);
                if (had) PadNavigator.SetFocus(_mtDetMenu);
            }
        Log.Info($"v1.76 Library Details row: {all.Count - _v6LibHidden.Count} on the row ({total:0} of {avail:0}){(_v6LibHidden.Count > 0 ? $"; in More: {string.Join(", ", _v6LibHidden.Select(V6ActionText))}" : "")}");
    }

    /// <summary>More in Library Details: the actions that didn't fit, then the game menu.</summary>
    private void V6LibMore(Button anchor)
    {
        if (_v6LibHidden.Count == 0 || TvDetails.DataContext is not ViewModels.EntryViewModel vm) { OpenTvGameMenu(anchor); return; }
        var rows = new List<SheetRow>();
        V6HiddenRows(rows, _v6LibHidden, "libhidden");
        rows.Add(new SheetRow(null, false, "Game menu…", false, "Game menu", () => Dispatcher.BeginInvoke(() => OpenTvGameMenu(anchor), DispatcherPriority.Loaded)) { Key = "gamemenu", Opens = true });
        OpenTvSheet(vm.Title, "More", rows, anchor, "details more", focusKey: rows[0].Key, width: TvMenuWidth);
    }

    // ===================================================================================================================== verification

    /// <summary>v1.76 debug verbs (verification only).</summary>
    private bool DebugV176(string verb, string name)
    {
        switch (verb)
        {
            case "clipchk": Log.Info($"Debug clipchk ({name}): {DescribeFocusClip()}"); return true;
            case "titles": Log.Info($"Debug titles ({name}): {DescribeTitles()}"); return true;
            case "ddrow": Log.Info($"Debug ddrow ({name}): {string.Join(" | ", TvDdActions.Children.OfType<Button>().Select(b => $"{V6ActionText(b)}{(b.Visibility == Visibility.Visible ? "" : " [More]")}"))}; links row {TvDdLinks.Visibility}"); return true;
            case "librow": Log.Info($"Debug librow ({name}): {string.Join(" | ", TvDetailsActions.Children.OfType<Button>().Where(b => b.Visibility != Visibility.Collapsed || _v6LibHidden.Contains(b)).Select(b => $"{V6ActionText(b)}{(b.Visibility == Visibility.Visible ? "" : " [More]")}"))}"); return true;
            case "syn": Log.Info($"Debug syn ({name}): reader {_ddReadMore}, cut {_ddSynCut}, preview '{(TvDdSynopsis.Text.Length > 60 ? "…" + TvDdSynopsis.Text[^60..] : TvDdSynopsis.Text).ReplaceLineEndings(" ")}', viewport {TvDdSynScroll.ViewportHeight:0} of extent {TvDdSynScroll.ExtentHeight:0}, offset {TvDdSynScroll.VerticalOffset:0}, read row {_v5ReadRow?.Visibility}"); return true;
            default: return DebugV177(verb, name) || DebugV176Col(verb, name);
        }
    }

    private string DescribeTitles()
    {
        var parts = new List<string>();
        void One(string n, TextBlock? t, TextBlock? k)
        {
            if (t is null || !t.IsVisible) return;
            string gap = "";
            if (k is { IsVisible: true })
            {
                try
                {
                    var kb = k.TransformToAncestor(this).TransformBounds(new Rect(k.RenderSize));
                    var tb = t.TransformToAncestor(this).TransformBounds(new Rect(t.RenderSize));
                    // the glyphs' top: the line box minus the font's ascent beyond it (BlockLineHeight centres the font's height in the line)
                    double over = Math.Max(0, (t.FontFamily.LineSpacing * t.FontSize - t.LineHeight) / 2);
                    gap = $", gap to kicker {tb.Top - over - kb.Bottom:0.0}";
                }
                catch (InvalidOperationException) { }
            }
            string right = "";
            try { var tb = t.TransformToAncestor(this).TransformBounds(new Rect(t.RenderSize)); right = $", right edge {tb.Right:0}"; } catch (InvalidOperationException) { }
            parts.Add($"{n}: {Controls.TitleFit.Describe(t)}, line {t.LineHeight:0}{gap}{right}");
        }
        One("dd", TvDdTitle, _mtDdKicker);
        One("lib", TvDetailsTitle, _v5LKicker);
        One("wall", _mtWallTitle, _mtWallKicker);
        if (TvDetailsOpen && TvGallery.IsVisible) try { parts.Add($"gallery left {TvGallery.TransformToAncestor(this).TransformBounds(new Rect(TvGallery.RenderSize)).Left:0}"); } catch (InvalidOperationException) { }
        if (TvDdOpen && TvDdShotsCol.IsVisible) try { parts.Add($"dd gallery left {TvDdShotsCol.TransformToAncestor(this).TransformBounds(new Rect(TvDdShotsCol.RenderSize)).Left:0}"); } catch (InvalidOperationException) { }
        return parts.Count == 0 ? "no title visible" : string.Join(" || ", parts);
    }

    /// <summary>The focused control's ring and glow (16 units around it) against every ancestor that clips (ClipToBounds, Clip, scroll
    /// viewports, the window): "complete" or which ancestor cuts which side. Ancestors with a cache are listed too.</summary>
    internal string DescribeFocusClip()
    {
        if (PadNavigator.FocusOf(this) is not FrameworkElement f || !f.IsVisible) return "no visible focus";
        Rect me;
        try { me = f.TransformToAncestor(this).TransformBounds(new Rect(f.RenderSize)); } catch (InvalidOperationException) { return "not in the window"; }
        var need = me; need.Inflate(V6RingRoom * (TvScale.ScaleX > 0 ? TvScale.ScaleX : 1), V6RingRoom * (TvScale.ScaleY > 0 ? TvScale.ScaleY : 1));
        var cuts = new List<string>(); var caches = new List<string>();
        for (DependencyObject? d = VisualTreeHelper.GetParent(f); d is not null && !ReferenceEquals(d, this); d = VisualTreeHelper.GetParent(d))
        {
            if (d is not FrameworkElement a) continue;
            string an = a.Name.Length > 0 ? a.Name : a.GetType().Name;
            if (a.CacheMode is not null) caches.Add(an);
            bool clips = a.ClipToBounds || a.Clip is not null || a is ScrollContentPresenter;
            if (!clips) continue;
            Rect box;
            try { box = a.TransformToAncestor(this).TransformBounds(a.Clip?.Bounds ?? new Rect(a.RenderSize)); } catch (InvalidOperationException) { continue; }
            var sides = new List<string>();
            if (need.Left < box.Left - 0.5) sides.Add($"left {box.Left - need.Left:0}");
            if (need.Right > box.Right + 0.5) sides.Add($"right {need.Right - box.Right:0}");
            if (need.Top < box.Top - 0.5) sides.Add($"top {box.Top - need.Top:0}");
            if (need.Bottom > box.Bottom + 0.5) sides.Add($"bottom {need.Bottom - box.Bottom:0}");
            if (sides.Count > 0) cuts.Add($"{an} cuts {string.Join(", ", sides)}");
        }
        if (need.Left < 0 || need.Top < 0 || need.Right > ActualWidth || need.Bottom > ActualHeight) cuts.Add("window edge");
        return $"{PadNavigator.DescribeFocus(this)} at {me.Left:0},{me.Top:0} {me.Width:0}x{me.Height:0}: {(cuts.Count == 0 ? "complete" : string.Join("; ", cuts))}{(caches.Count > 0 ? $" (cached: {string.Join(", ", caches)})" : "")}";
    }
}
