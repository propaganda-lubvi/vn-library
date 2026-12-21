using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNLibrary.Core.Input;
using VNLibrary.Core.Vndb;
using VNLibrary.Core;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.74 verification helpers and small fixes (Continue ring room, Want card metadata, synopsis fit, My Collections refresh).
/// </summary>
public partial class MainWindow
{
    /// <summary>v1.74 debug verbs (verification only; <see cref="DebugByName"/> asks here first).</summary>
    private bool DebugV174(string verb, string name)
    {
        switch (verb)
        {
            case "synfx": DebugSynFx(name); return true;
            case "synfit": Log.Info($"Debug synfit ({name}): {DescribeSynopsisFit()}"); return true;
            case "ringpx": Log.Info($"Debug ringpx ({name}): {DescribeRingPixels()}"); return true;
            case "wantmeta":
                if (name is "on" or "off") SetWantCardMeta(name == "on", "debug");
                Log.Info($"Debug wantmeta ({name}): {DescribeWantMeta()}"); return true;
            default: return false;
        }
    }

    // ================================================================================================ synopsis motion (item 4)

    /// <summary>Verification only (debug verb synfx): parts of the full-synopsis path switched off to attribute frame cost
    /// ("mask": the soft top / bottom edges, "art": the single-title artwork behind the text, "clock": the 1.73 timer and jumps).</summary>
    private readonly HashSet<string> _synOff = new();
    private (bool, bool, double)? _synMaskKey;
    private Brush? _synMask;
    private Controls.FrameClock? _synClock;
    private double _synTarget, _synFrom, _synMs;
    private bool _synEased;
    private readonly System.Diagnostics.Stopwatch _synSw = new();
    private readonly List<double> _synTicks = new();
    private double _synStepMs;

    /// <summary>v1.74 an eased glide of the full synopsis to <paramref name="to"/> (opening: to the preview's last lines), one step per
    /// displayed frame (<see cref="Controls.FrameClock"/>); instant without motion.</summary>
    private void SynGlide(double to, double ms)
    {
        SynUse(TvDdSynScroll, () => _ddReadMore && TvDdOpen);
        var sv = TvDdSynScroll;
        to = Math.Clamp(to, 0, sv.ScrollableHeight);
        if (!Animate || ms <= 0) { SynStop(); sv.ScrollToVerticalOffset(to); return; }
        _synFrom = sv.VerticalOffset; _synTarget = to; _synMs = Math.Max(1, Ms((int)ms).TotalMilliseconds); _synEased = true;
        SynStart();
    }

    /// <summary>v1.74 Up / Down (and their hold repeats): the target moves by <paramref name="delta"/> and the text follows it smoothly, so a
    /// held button scrolls continuously instead of jumping 120 units eight times a second.</summary>
    private void SynNudge(double delta) { SynUse(TvDdSynScroll, () => _ddReadMore && TvDdOpen); SynNudgeView(delta); }

    /// <summary>v1.74.1 the scroll view the frame clock moves: Discover / Want to read Details (TvDdSynScroll), Library Details' Read more
    /// (TvDetailsScroll) or Game Shelf's description (its Read more view). Switching views ends the previous motion.</summary>
    private ScrollViewer? _synView;
    private Func<bool>? _synAlive;
    private double _synPx = 1;

    private void SynUse(ScrollViewer sv, Func<bool> alive)
    {
        if (!ReferenceEquals(_synView, sv)) { SynStop(); _synView = sv; }
        _synAlive = alive;
    }

    /// <summary>Up / Down on the view chosen by <see cref="SynUse"/>.</summary>
    private void SynNudgeView(double delta)
    {
        var sv = _synView ?? TvDdSynScroll;
        double basis = _synClock?.Running == true ? _synTarget : sv.VerticalOffset;
        _synTarget = Math.Clamp(basis + delta, 0, sv.ScrollableHeight);
        if (!Animate) { SynStop(); sv.ScrollToVerticalOffset(_synTarget); return; }
        _synEased = false;
        SynStart();
    }

    private void SynStart()
    {
        _synClock ??= new Controls.FrameClock(Dispatcher, SynTick);
        if (!_synClock.Running)
        {
            _synTicks.Clear(); _synStepMs = 0; _synSw.Restart();
            // v1.74.1 device pixels per scroll unit (window DPI × the TV UI scale): offsets are kept on whole device pixels so the text's
            // glyphs are only moved, never re-rasterized at a new sub-pixel position on every frame
            try { var sv0 = _synView ?? TvDdSynScroll; var m = sv0.TransformToAncestor(this).Transform(new Point(0, 1)).Y - sv0.TransformToAncestor(this).Transform(new Point(0, 0)).Y; _synPx = Math.Max(0.25, m * VisualTreeHelper.GetDpi(this).DpiScaleY); }
            catch (InvalidOperationException) { _synPx = 1; }
        }
        else if (_synEased) _synSw.Restart();
        _synClock.Start();
    }

    private void SynStop()
    {
        if (_synClock?.Running != true) return;
        _synClock.Stop();
        if (_synTicks.Count >= 3)
        {
            var x = _synTicks.Skip(1).OrderBy(v => v).ToList();
            double P(double q) => x[Math.Clamp((int)Math.Ceiling(q * x.Count) - 1, 0, x.Count - 1)];
            Log.Info($"TV synopsis motion: {_synTicks.Count} frames, interval median {P(0.5):0.0} ms p95 {P(0.95):0.0} worst {x[^1]:0.0}; UI step {_synStepMs / _synTicks.Count:0.00} ms each; off [{string.Join(",", _synOff)}]");
        }
    }

    private void SynTick(double dt)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _synTicks.Add(dt);
        var sv = _synView ?? TvDdSynScroll;
        if (_synAlive?.Invoke() == false) { SynStop(); return; }
        double Px(double y) => Math.Round(y * _synPx) / _synPx; // whole device pixels
        if (_synEased)
        {
            double k = Math.Min(1, _synSw.Elapsed.TotalMilliseconds / _synMs), e = 1 - Math.Pow(1 - k, 3);
            sv.ScrollToVerticalOffset(k >= 1 ? _synTarget : Px(_synFrom + (_synTarget - _synFrom) * e));
            if (k >= 1) SynStop();
        }
        else
        {
            double d = _synTarget - sv.VerticalOffset;
            if (Math.Abs(d) < 0.5 || Math.Abs(d) * _synPx < 1) { sv.ScrollToVerticalOffset(_synTarget); SynStop(); }
            else
            {
                double next = Px(sv.VerticalOffset + d * (1 - Math.Exp(-Math.Clamp(dt, 1, 50) / 55.0)));
                if (Math.Abs(next - sv.VerticalOffset) < 0.01) next = sv.VerticalOffset + Math.Sign(d) / _synPx; // at least one pixel per frame
                sv.ScrollToVerticalOffset(next);
            }
        }
        _synStepMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>Verification: "synfx:mask=0,art=0,clock=0" (0 = off) or "synfx:reset".</summary>
    private void DebugSynFx(string arg)
    {
        if (arg == "reset") _synOff.Clear();
        foreach (var kv in arg.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = kv.Split('=');
            if (p.Length == 2) { if (p[1] == "0") _synOff.Add(p[0]); else _synOff.Remove(p[0]); }
        }
        _synMaskKey = null;
        TvDdSingleArt.Visibility = _synOff.Contains("art") ? Visibility.Hidden : TvDdSingleArt.Visibility == Visibility.Hidden ? Visibility.Visible : TvDdSingleArt.Visibility;
        TvArtHost.Visibility = _synOff.Contains("scene") ? Visibility.Hidden : Visibility.Visible;
        if (_ddReadMore) UpdateDdSynBar();
        Log.Info($"Debug synfx: off [{string.Join(",", _synOff)}]");
    }

    // ================================================================================================ Want to read: card metadata

    /// <summary>v1.74 the Want to read page menu's toggle (Muted: Filters; other themes: the Sort sheet): a second caption line under each
    /// cover. A stays in the menu (the row redraws as On / Off).</summary>
    private SheetRow WantCardMetaRow(Action reopen)
    {
        bool on = S.Settings.TvWantCardMeta;
        return new SheetRow(null, false, "Show card metadata", on, $"Show card metadata: {(on ? "on" : "off")}", () => { SetWantCardMeta(!S.Settings.TvWantCardMeta, "page menu"); reopen(); })
        {
            Glyph = on ? null : "", SavedText = "On", Stay = true, Key = "cardmeta", Sub = "Length, Steam and library under each cover",
        };
    }

    /// <summary>v1.74 shows or hides the second caption line on every Want to read card (saved). The selected title stays selected and keeps
    /// its place on screen: the grid's rows change height, so the scroll offset is corrected by the selected card's own move.</summary>
    internal void SetWantCardMeta(bool on, string how)
    {
        S.Settings.TvWantCardMeta = on; S.SaveSettings();
        var sel = _want;
        double? before = WantCardY(sel);
        foreach (var c in _wantCards) c.ShowMeta = on;
        V8WantCaptions(); // v1.78 the title line comes with the metadata
        TvWantList.UpdateLayout();
        if (before is double y0 && WantCardY(sel) is double y1 && Math.Abs(y1 - y0) > 0.5)
            TvWantScroll.ScrollToVerticalOffset(Math.Clamp(TvWantScroll.VerticalOffset + (y1 - y0), 0, TvWantScroll.ScrollableHeight));
        Log.Info($"TV Want to read: card metadata {(on ? "shown" : "hidden")} ({how}, saved); selected '{sel?.Title}' at {WantCardY(sel):0} (was {before:0}), scroll {TvWantScroll.VerticalOffset:0}");
    }

    /// <summary>The selected card's top in the grid's viewport (null when it isn't realised).</summary>
    private double? WantCardY(WantCard? c)
    {
        if (c is null || !TvWantScroll.IsVisible || TvWantPart(c, "wcover") is not FrameworkElement cover) return null;
        try { return cover.TranslatePoint(new Point(0, 0), TvWantScroll).Y; } catch (InvalidOperationException) { return null; }
    }

    // ================================================================================================ verification

    /// <summary>v1.74 verification: the Details synopsis preview (Want to read / Discover) and the library TV Details preview.</summary>
    internal string DescribeSynopsisFit()
    {
        static string End(string t) { t = t.Replace("\n", "⏎"); return t.Length > 60 ? "…" + t[^60..] : t; }
        var (body, credit) = SynopsisCredit.Split(_ddSynFull);
        bool readMore = TvDdActions.Children.OfType<Button>().Any(b => b.Tag as string is "ddmore" or "more" && b.IsVisible) || _v5ReadRow is { IsVisible: true }; // v1.75 the link row
        string dd = TvDdOpen
            ? $"dd: full {_ddSynFull.Length} chars (body {body.Length}, credit '{credit}'), shown {TvDdSynopsis.Text.Length} ending '{End(TvDdSynopsis.Text)}', cut {_ddSynCut}, Read more button {readMore}, Y offered {DdSynopsisAvailable}, " +
              $"open {_ddReadMore}, text {TvDdSynopsis.ActualWidth:0}x{TvDdSynopsis.ActualHeight:0} in view {TvDdSynScroll.ViewportHeight:0} (extent {TvDdSynScroll.ExtentHeight:0}, offset {TvDdSynScroll.VerticalOffset:0} of {TvDdSynScroll.ScrollableHeight:0})"
            : "dd: closed";
        string tv = TvDetailsOpen ? $"tv: full {_tvDescFull.Length}, shown ending '{End(TvDetailsDescription.Text)}', Read more {(_v5LReadRow is { Visibility: Visibility.Visible } ? Visibility.Visible : TvDetailsMore.Visibility)}, open {_tvReadMore}" : "tv: closed";
        // v1.74.1 the fades (any OpacityMask on the synopsis views) and the Game Shelf description
        string masks = $"masks dd {(TvDdSynScroll.OpacityMask is null ? "none" : "SET")}, tv {(TvDetailsScroll.OpacityMask is null ? "none" : "SET")}";
        string tvh = TvDetailsOpen ? $"tv text {TvDetailsDescription.ActualHeight:0} in host {TvDetailsReadHost.ActualHeight:0} (view {TvDetailsScroll.ViewportHeight:0}, offset {TvDetailsScroll.VerticalOffset:0} of {TvDetailsScroll.ScrollableHeight:0}), bar {TvDetailsScrollBar.Visibility}" : "";
        string gd = GsDetailsOpen && _gdText is not null ? $"gd: full {_gdDescFull.Length}, shown {_gdText.Text.Length} ending '{End(_gdText.Text)}', text {_gdText.ActualHeight:0} of max {_gdText.MaxHeight:0}, cut {GdDescriptionCut()}, read open {GdReadOpen}{(GdReadOpen ? $" offset {_gdReadScroll!.VerticalOffset:0} of {_gdReadScroll.ScrollableHeight:0}" : "")}" : "gd: closed";
        return $"{dd}; {tv}; {tvh}; {gd}; {masks}; focus {PadNavigator.DescribeFocus(this)}";
    }

    /// <summary>v1.74 verification: the setting, the caption lines shown, card heights (all equal?), the selected card's line and the panel's
    /// Length fact (the same resolved length).</summary>
    internal string DescribeWantMeta()
    {
        var heights = _wantCards.Select(c => TvWantPart(c, "wcover")?.Parent as FrameworkElement).OfType<FrameworkElement>().Where(p => p.IsVisible)
            .Select(p => Math.Round(p.ActualHeight)).Distinct().ToList();
        int shown = _wantCards.Count(c => c.ShowMeta), withText = _wantCards.Count(c => c.MetaText.Length > 0);
        string panelLen = TvWantFactsGrid.Children.OfType<FrameworkElement>().Select(System.Windows.Automation.AutomationProperties.GetName).FirstOrDefault(n => n.StartsWith("Length")) ?? "no Length fact";
        int mismatch = _wantCards.Count(c => WantFacts.Length(c.Item.LengthMinutes, c.Item.LengthCategory) is { } l && !c.MetaText.EndsWith(l));
        return $"setting {(S.Settings.TvWantCardMeta ? "on" : "off")}; cards {_wantCards.Count}, meta line shown on {shown}, with text {withText}, 'Saved' {_wantCards.Count(c => c.MetaText.Contains("Saved"))}, length mismatches {mismatch}; " +
               $"card heights [{string.Join(",", heights)}]; selected '{_want?.Title}' meta '{_want?.MetaText}' panel '{panelLen}'; scroll {TvWantScroll.VerticalOffset:0} of {TvWantScroll.ScrollableHeight:0}; selected y {WantCardY(_want):0}; focus {PadNavigator.DescribeFocus(this)}";
    }

    /// <summary>v1.74 the focus outline as actually rendered: the window is rendered to a bitmap (clips, transforms and effects applied as on
    /// screen) and each side of the focused control's "Ring" part is sampled along a line through the middle of its stroke. A side is
    /// complete when nearly every sample is the ring's white; a clip shows up as a run of non-white samples at that end.</summary>
    internal string DescribeRingPixels()
    {
        if (PadNavigator.FocusOf(this) is not Control f || !f.IsVisible) return "no visible focus";
        if (f.Template?.FindName("Ring", f) is not Border ring || ring.ActualWidth <= 0) return $"{f.GetType().Name} has no Ring part";
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) return "window not laid out";
        var rtb = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        rtb.Render(this);
        var px = new byte[w * h * 4];
        rtb.CopyPixels(px, w * 4, 0);
        Rect r;
        try { r = ring.TransformToAncestor(this).TransformBounds(new Rect(ring.RenderSize)); } catch (InvalidOperationException) { return "ring not in the window"; }
        r = new Rect(r.X * dpi.DpiScaleX, r.Y * dpi.DpiScaleY, r.Width * dpi.DpiScaleX, r.Height * dpi.DpiScaleY);
        double t = ring.BorderThickness.Left * dpi.DpiScaleX, rad = ring.CornerRadius.TopLeft * dpi.DpiScaleX;
        double mid = t / 2; // the middle of the stroke, in from the outer edge
        // the ring's own colour (white on posters, the accent on collection tiles), with a small tolerance for anti-aliasing
        var rc = (ring.BorderBrush as SolidColorBrush)?.Color ?? Colors.White;
        bool White(int x, int y)
        {
            if (x < 0 || y < 0 || x >= w || y >= h) return false;
            int i = (y * w + x) * 4;
            byte b = px[i], g = px[i + 1], rr = px[i + 2];
            return Math.Abs(rr - rc.R) < 40 && Math.Abs(g - rc.G) < 40 && Math.Abs(b - rc.B) < 40;
        }
        string Side(string n, Func<double, (double X, double Y)> at, double len)
        {
            int total = 0, hit = 0, firstMiss = -1, lastMiss = -1;
            for (double s = rad; s <= len - rad; s += 1)
            {
                var (x, y) = at(s);
                total++;
                if (White((int)Math.Floor(x), (int)Math.Floor(y))) hit++;
                else { if (firstMiss < 0) firstMiss = (int)s; lastMiss = (int)s; }
            }
            double pc = total == 0 ? 0 : 100.0 * hit / total;
            return $"{n} {pc:0}%{(pc < 97 && firstMiss >= 0 ? $" (missing {firstMiss}..{lastMiss})" : "")}";
        }
        var sides = new[]
        {
            Side("left", s => (r.Left + mid, r.Top + s), r.Height),
            Side("right", s => (r.Right - mid, r.Top + s), r.Height),
            Side("top", s => (r.Left + s, r.Top + mid), r.Width),
            Side("bottom", s => (r.Left + s, r.Bottom - mid), r.Width),
        };
        bool all = sides.All(x => int.TryParse(x.Split(' ')[1].TrimEnd('%'), out int v) && v >= 97);
        string name = System.Windows.Automation.AutomationProperties.GetName(f);
        return $"'{name}' ring #{rc.R:X2}{rc.G:X2}{rc.B:X2} {r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0} px: {string.Join(", ", sides)} => {(all ? "COMPLETE" : "CUT")}";
    }
}
