using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Core;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.72 verification: is the focused control's whole focus outline on screen? TV controls draw their own ring in their template
/// (a "Ring" border 6 px outside the button, a "Halo" glow 9 px outside), so any clip on an ancestor (a strip's clip, a scroll
/// viewport, a layout clip) cuts it. This walks the control and every ancestor up to the window, intersects their visual clips
/// and reports the ring against what is left, in the window's device pixels.
/// </summary>
public partial class MainWindow
{
    internal string DescribeRingFit(string? within = null)
    {
        if (PadNavigator.FocusOf(this) is not FrameworkElement f || !f.IsVisible) return "no visible focus";
        var dpi = VisualTreeHelper.GetDpi(this);
        Rect Dev(Rect r) => new(r.X * dpi.DpiScaleX, r.Y * dpi.DpiScaleY, r.Width * dpi.DpiScaleX, r.Height * dpi.DpiScaleY);
        Rect ToWin(Visual v, Rect r) { try { return Dev(v.TransformToAncestor(this).TransformBounds(r)); } catch (InvalidOperationException) { return Rect.Empty; } }

        // the ring: the template's Ring part when the control has one, else everything the control draws (a poster's own ring)
        FrameworkElement? ringPart = (f as Control)?.Template?.FindName("Ring", f) as FrameworkElement;
        Rect ring = ringPart is { ActualWidth: > 0 } ? ToWin(ringPart, new Rect(ringPart.RenderSize)) : Rect.Empty;
        Rect drawn = ToWin(f, VisualTreeHelper.GetDescendantBounds(f));
        Rect own = ToWin(f, new Rect(f.RenderSize));
        if (ring.IsEmpty) ring = drawn.IsEmpty ? own : drawn;
        drawn.Union(own);

        // what the ancestors leave visible (their clips, then the window's client area)
        Rect visible = new(0, 0, ActualWidth * dpi.DpiScaleX, ActualHeight * dpi.DpiScaleY);
        var clips = new List<string>();
        DependencyObject? cur = f;
        while (cur is Visual v && !ReferenceEquals(v, this))
        {
            if (VisualTreeHelper.GetClip(v) is { } g && !g.Bounds.IsEmpty)
            {
                var cr = ToWin(v, g.Bounds);
                if (!cr.IsEmpty) { visible.Intersect(cr); clips.Add($"{Label(v)} {R(cr)}"); }
            }
            cur = VisualTreeHelper.GetParent(v);
        }
        string Cut(Rect r)
        {
            if (visible.IsEmpty) return "HIDDEN";
            double l = Math.Max(0, visible.Left - r.Left), t = Math.Max(0, visible.Top - r.Top), rr = Math.Max(0, r.Right - visible.Right), b = Math.Max(0, r.Bottom - visible.Bottom);
            return l + t + rr + b < 0.75 ? "complete" : $"CLIPPED left {l:0} top {t:0} right {rr:0} bottom {b:0}";
        }
        // the space between the ring and the nearest clip edge on each side (how much room it has)
        string Room(Rect r) => visible.IsEmpty ? "" : $"room L {r.Left - visible.Left:0} T {r.Top - visible.Top:0} R {visible.Right - r.Right:0} B {visible.Bottom - r.Bottom:0}";
        string name = System.Windows.Automation.AutomationProperties.GetName(f);
        // optionally: the ring against a container's own box (a texture cache of that box holds only what is inside it)
        string box = "";
        if (within is { Length: > 0 } && FindName(within) is FrameworkElement wb && wb.IsVisible)
        {
            var b = ToWin(wb, new Rect(wb.RenderSize));
            double l = Math.Max(0, b.Left - drawn.Left), t = Math.Max(0, b.Top - drawn.Top), r = Math.Max(0, drawn.Right - b.Right), bt = Math.Max(0, drawn.Bottom - b.Bottom);
            box = $"; inside {within} {R(b)}: {(l + t + r + bt < 0.75 ? "complete" : $"OUTSIDE left {l:0} top {t:0} right {r:0} bottom {bt:0}")}";
        }
        return $"{f.GetType().Name} '{(name.Length > 0 ? name : f.Name)}' ring {R(ring)} {Cut(ring)} ({Room(ring)}); glow {R(drawn)} {Cut(drawn)}; visible {R(visible)}; clips [{string.Join("; ", clips)}]{box}";

        static string R(Rect r) => r.IsEmpty ? "empty" : $"{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}";
        static string Label(Visual v) => v is FrameworkElement { Name.Length: > 0 } fe ? fe.Name : v.GetType().Name;
    }

    // ================================================================================================ v1.72 Want to read (TV, VN Library)

    private Border? _wantSurface;

    /// <summary>The VN Library's Want to read page is what TV Mode shows (its own Details, Discover and the Game Shelf excluded).</summary>
    private bool WantFlatPage => _tv && _tvPage == LibraryPage.WantToRead && !GsPageShown && !DiscoverOpen && !TvDdOpen && !TvDetailsOpen;

    private void InitV172()
    {
        // the page surface: the theme's own flat colour over the scene (no title wallpaper, screenshot or blurred art behind this page)
        _wantSurface = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_wantSurface, "Want to read page surface");
        TvRoot.Children.Insert(TvRoot.Children.IndexOf(TvArtHost) + 1, _wantSurface);
        TvWantPage.IsVisibleChanged += (_, _) => SyncWantSurface();
        TvWantEmpty.IsVisibleChanged += (_, _) => SyncWantSurface();
        TvDdPage.IsVisibleChanged += (_, _) => SyncWantSurface(); // a saved title's Details keeps its own backdrop
        TvDiscoverPage.IsVisibleChanged += (_, _) => SyncWantSurface();
        TvWantScroll.SizeChanged += (_, e) => { if (e.WidthChanged) FitWantGrid(); };
        TvWantList.Loaded += (_, _) => FitWantGrid();
        TvWantHead.SizeChanged += (_, _) => FitWantToolbar();
    }

    /// <summary>Shows or hides the flat surface (and repaints it for the active theme: Muted / muted TEST page brush, else the theme's
    /// background colour).</summary>
    private void SyncWantSurface()
    {
        if (_wantSurface is null) return;
        bool on = WantFlatPage && (TvWantPage.IsVisible || TvWantEmpty.IsVisible);
        if (on)
        {
            if (MtLay) _wantSurface.Background = MtPageBrush();
            else _wantSurface.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        }
        SyncWantPhoneEntry();
        V8SyncWant(); // v1.78
        if (_tv) V9SyncBg("Want to read surface"); // v1.79
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        if (_wantSurface.Visibility != v)
        {
            _wantSurface.Visibility = v;
            Log.Info($"TV Want to read: {(on ? "flat page surface (no title art behind the page)" : "page surface off")}");
        }
    }

    /// <summary>
    /// One phone entry point on Want to read: with a phone connected the toolbar's Add from phone (its sheet also has Sync now) replaces
    /// the header's Sync from phone icon on this page; every other page keeps the header icon, and so does this one without a phone.
    /// </summary>
    private void SyncWantPhoneEntry()
    {
        if (_v8HeaderApplied) { if (TvPhoneSyncButton.Visibility != Visibility.Collapsed) TvPhoneSyncButton.Visibility = Visibility.Collapsed; return; } // v1.78 phone actions are in the Menu drawer
        bool hide = WantFlatPage && TvWantPage.IsVisible && TvWantPhone.Visibility == Visibility.Visible;
        var v = hide ? Visibility.Collapsed : Visibility.Visible;
        if (TvPhoneSyncButton.Visibility == v) return;
        if (hide && PadNavigator.FocusOf(this) is { } fo && ReferenceEquals(fo, TvPhoneSyncButton)) { PadNavigator.SetFocus(TvWantPhone); OnTvFocus(TvWantPhone); }
        TvPhoneSyncButton.Visibility = v;
        _tvHeaderRoom = -1; FitTvHeader();
        Log.Info($"TV Want to read: phone entry {(hide ? "Add from phone in the toolbar (header Sync from phone hidden on this page)" : "header Sync from phone shown")}");
    }

    /// <summary>
    /// Even columns across the cover column: as many as fit at about 232 units a cover plus a 40-unit gap (2–8); every cell keeps half
    /// the gap on each side (room for the 10-unit focus outline on all four sides, also at a row's ends and on the first row). The cover
    /// is 2:3-ish (1.43) of the cell's card width, so every card in the grid has the same size.
    /// </summary>
    private void FitWantGrid()
    {
        if (!TvWantScroll.IsLoaded) return;
        double avail = (TvWantScroll.ViewportWidth > 0 ? TvWantScroll.ViewportWidth : TvWantScroll.ActualWidth) - TvWantList.Margin.Left - TvWantList.Margin.Right;
        if (avail < 200) return;
        const double target = 232, gap = 40;
        int cols = Math.Clamp((int)Math.Floor((avail + 0.5) / (target + gap)), 2, 8);
        double card = avail / cols - gap;
        double coverH = Math.Round(card * 1.43);
        if (TvWantList.Tag is not double old || Math.Abs(old - coverH) > 0.5) TvWantList.Tag = coverH;
        if (FindVisual<UniformGrid>(TvWantList) is { } g && g.Columns != cols)
        {
            g.Columns = cols;
            Log.Info($"TV Want to read: grid {cols} columns, cover {card:0}x{coverH:0} (column {avail:0})");
        }
        V7QueueWantRows(); // v1.77 a whole number of rows in view
        V8WantCaptions(); // v1.78 covers only unless Show card metadata
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindVisual<T>(c) is { } d) return d;
        }
        return null;
    }

    /// <summary>The toolbar beside the heading when both fit in the cover column, else on its own row under the heading.</summary>
    private void PlaceWantToolbar()
    {
        if (!TvWantToolbar.IsLoaded || !TvWantHead.IsLoaded) return;
        TvWantToolbar.UpdateLayout();
        double col = TvWantScroll.ActualWidth > 0 ? TvWantScroll.ActualWidth + TvWantScroll.Margin.Left : TvWantPage.ActualWidth - TvWantPanelCol.ActualWidth;
        double head = TvWantHead.ActualWidth + TvWantHead.Margin.Left + TvWantHead.Margin.Right;
        double bar = TvWantToolbar.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth + c.Margin.Left + c.Margin.Right);
        bool beside = bar <= 0.5 || head + bar + 24 + TvWantToolbar.Margin.Right <= col; // an empty toolbar stays beside (it takes no room)
        int row = beside ? 0 : 1;
        if (Grid.GetRow(TvWantToolbar) != row)
        {
            Grid.SetRow(TvWantToolbar, row);
            TvWantToolbar.HorizontalAlignment = beside ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            TvWantToolbar.Margin = beside ? new Thickness(20, 0, 14, 8) : new Thickness(34, 0, 14, 10);
            Log.Info($"TV Want to read: toolbar {(beside ? "beside the heading" : "on its own row")} (heading {head:0} + toolbar {bar:0} in {col:0})");
        }
    }

    /// <summary>The heading's count: the real number of saved titles ("5 of 28 titles" while a search filters them).</summary>
    private void UpdateWantCount() => TvWantCount.Text = WantFacts.Count(_wantCards.Count, Wishlist.Items().Count, WantFiltering);

    /// <summary>Length · Released / Languages · Platforms as compact label-over-value pairs, real values only (nothing for unknowns).</summary>
    private void FillWantFacts(WantToReadItem i)
    {
        var facts = new List<(string Label, string Value)>();
        if (WantFacts.Length(i.LengthMinutes, i.LengthCategory) is { } len) facts.Add(("Length", len));
        if (WantFacts.Released(i.Released) is { } rel) facts.Add(("Released", rel));
        if (WantFacts.Languages(i.Languages) is { } lang) facts.Add(("Languages", lang));
        if (WantFacts.Platforms(i.Releases.SelectMany(r => r.Platforms)) is { } plat) facts.Add(("Platforms", plat));
        var g = TvWantFactsGrid;
        g.Children.Clear(); g.RowDefinitions.Clear();
        for (int k = 0; k < facts.Count; k++)
        {
            if (k % 2 == 0) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = new StackPanel { Margin = new Thickness(k % 2 == 0 ? 0 : 12, 0, 0, 16) };
            var l = new TextBlock { Text = facts[k].Label, FontSize = 18 };
            l.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var v = new TextBlock { Text = facts[k].Value, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            v.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
            cell.Children.Add(l); cell.Children.Add(v);
            AutomationProperties.SetName(cell, $"{facts[k].Label}: {facts[k].Value}");
            Grid.SetRow(cell, k / 2); Grid.SetColumn(cell, k % 2);
            g.Children.Add(cell);
        }
        g.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantChips.Visibility = Visibility.Collapsed; // the 1.24 chips say the same; the TV panel shows the labels above
    }

    /// <summary>v1.72 verification: the Want to read page's layout (grid, toolbar, panel, surface) in device pixels.</summary>
    internal string DescribeWantPage()
    {
        if (!TvWantPage.IsVisible) return $"page hidden (empty state {(TvWantEmpty.IsVisible ? "shown" : "hidden")}, surface {_wantSurface?.Visibility})";
        var dpi = VisualTreeHelper.GetDpi(this);
        string Box(FrameworkElement e) { if (!e.IsVisible) return "hidden"; var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left * dpi.DpiScaleX:0},{r.Top * dpi.DpiScaleY:0},{r.Right * dpi.DpiScaleX:0},{r.Bottom * dpi.DpiScaleY:0}"; }
        var g = FindVisual<UniformGrid>(TvWantList);
        var covers = _wantCards.Select(c => TvWantPart(c, "wcover")).OfType<FrameworkElement>().Where(b => b.IsVisible).Take(Math.Max(1, g?.Columns ?? 1)).ToList();
        var firstRow = covers.Select(b => b.TransformToAncestor(this).TransformBounds(new Rect(b.RenderSize))).ToList();
        var gaps = firstRow.Zip(firstRow.Skip(1), (a, b) => (b.Left - a.Right) * dpi.DpiScaleX).Select(x => x.ToString("0")).ToList();
        var bars = TvWantToolbar.Children.OfType<FrameworkElement>().Where(c => c.IsVisible).Select(c => AutomationProperties.GetName(c) is { Length: > 0 } n ? n : c.Name);
        return $"heading '{TvWantHeading.Text}' count '{TvWantCount.Text}' at {Box(TvWantHead)}; toolbar row {Grid.GetRow(TvWantToolbar)} [{string.Join(", ", bars)}] at {Box(TvWantToolbar)}; "
            + $"grid {g?.Columns} columns, first row covers {string.Join(" ", firstRow.Select(r => $"{r.Left * dpi.DpiScaleX:0}-{r.Right * dpi.DpiScaleX:0}"))}, gaps {string.Join("/", gaps)}; scroll {Box(TvWantScroll)} offset {TvWantScroll.VerticalOffset:0} of {TvWantScroll.ScrollableHeight:0}; "
            + $"panel {Box(TvWantPanel)}; cards {_wantCards.Count}, meta saying Saved {_wantCards.Count(c => c.MetaText.Contains("Saved"))}, with Steam {_wantCards.Count(c => c.MetaText.Contains("Steam"))}; surface {_wantSurface?.Visibility}; scene art {(TvArtA.Opacity > 0 || TvArtB.Opacity > 0 ? "under the surface" : "none")}";
    }

    /// <summary>v1.72 verification: the selected-title panel's texts and actions.</summary>
    internal string DescribeWantPanel()
    {
        if (!TvWantPanel.IsVisible) return "panel hidden";
        var facts = TvWantFactsGrid.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName);
        var acts = new[] { TvWantPrimary, TvWantShots, TvWantVndb, TvWantMore, TvWantRefresh }.Where(b => b.IsVisible)
            .Select(b => ReferenceEquals(b, TvWantPrimary) ? $"primary '{TvWantPrimaryText.Text}'" : ReferenceEquals(b, TvWantShots) ? $"'{TvWantShotsText.Text}'" : ReferenceEquals(b, TvWantMore) ? "⋯" : AutomationProperties.GetName(b));
        // the current card's caption: one line, cut with "…" when the title is longer than the card
        string cap = "none";
        if (_want is { } wc && TvWantPart(wc, "wcover") is { Parent: Panel card } && card.Children.OfType<TextBlock>().FirstOrDefault() is { } ct)
        {
            var probe = new TextBlock { Text = ct.Text, FontFamily = ct.FontFamily, FontSize = ct.FontSize, FontWeight = ct.FontWeight };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            cap = $"'{ct.Text}' {(probe.DesiredSize.Width > ct.ActualWidth + 0.5 ? "cut with …" : "whole")} ({probe.DesiredSize.Width:0} in {ct.ActualWidth:0}), {ct.ActualHeight:0} tall";
        }
        return $"title '{TvWantTitle.Text}' alt '{TvWantAlt.Text}' state '{TvWantState.Text}' synopsis {TvWantSynopsis.Text.Length} chars; facts [{string.Join(" | ", facts)}]; actions [{string.Join(", ", acts)}]; caption {cap}";
    }
}
