using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.75 one TV Details layout for every route (the "TV Details — Library &amp; Discover" reference), under Muted. This part is the
/// shared Details page that Discover, Want to read, Series parts and Search VNDB results open (TvDdPage); Library Details gets the
/// same presentation in <c>MainWindow.V175Library.cs</c> through the same builders (<see cref="V5FillFacts"/>, <see cref="V5FillTags"/>,
/// <see cref="DetailsFacts"/>).
/// <list type="bullet">
/// <item>Top: "(B) Want to read" (the route that opened it) at the left; "LB  Saved 4 of 29  RB" at the right when the route has a list.</item>
/// <item>Left: the cover beside developer · year, original title (Show original titles) and the title (two lines, smaller before it is
/// ever cut); a state pill; VNDB rating · Length · Languages; three tags and "+N tags"; the synopsis preview (up to four whole lines,
/// the 1.74.1 fit) with "(Y) Read more" only when text is hidden; one action row right under it: the primary action, the route's
/// secondary actions (Series, Trailer &amp; news, Play) and More (Previous work, Sequel, Open on VNDB, saved-title management).</item>
/// <item>Right: the gallery. Source tabs with real counts (empty sources hidden), "LT 1 / 10 RT", the picture's own frame (a 4:3
/// screenshot gets a 4:3 frame inside the fixed viewport: never stretched, cropped or barred), the strip below (never moves).</item>
/// <item>Controller: LB / RB the previous / next title of the route's list (focus stays on the same action), LT / RT the previous / next
/// screenshot (focus stays), X More, Y Read more, B back to the opener. Keys: Page Up / Down titles, comma / period screenshots.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private Grid? _v5Top;
    private ContentControl? _v5BackGlyph;
    private TextBlock? _v5Crumb, _v5Pos;
    private Button? _v5Back, _v5Prev, _v5Next;
    private ContentControl? _v5PrevGlyph, _v5NextGlyph, _v5LtGlyph, _v5RtGlyph;
    private Border? _v5Pill;
    private TextBlock? _v5PillText;
    private StackPanel? _v5ReadRow;
    private Button? _v5ReadBtn;
    private ContentControl? _v5ReadGlyph;
    private Border? _v5Filler;
    private List<(UIElement El, Dock Dock)>? _v5Orig;
    private bool _v5Order;

    /// <summary>LT / RT reach the page under them (elsewhere they are dropped before any page sees them).</summary>
    private bool V5TriggersWanted => !OskOpen && !TvSheetOpen && ViewerOverlay.Visibility != Visibility.Visible
        && (TvDdOpen && MtDdOn && !_ddReadMore || TvDetailsOpen && V5LibOn && !_tvReadMore || V8DiscoverTriggers); // v1.78 Discover modes

    // ===================================================================================================================== layout

    /// <summary>ApplyDdLayout's v1.75 part (after the Muted part): the top bar, the dock order, the poster, no rail or bottom bar.</summary>
    private void V5ApplyDd()
    {
        bool on = MtDdOn;
        V5EnsureDd();
        if (TvDdCrumb.Parent is FrameworkElement crumbRow) crumbRow.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _v5Top!.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        V5DdOrder(on && !_ddReadMore);
        if (on)
        {
            TvDdRailBlock.Visibility = Visibility.Collapsed; // the position is at the top; LB / RB browse
            TvDdSingleBar.Visibility = Visibility.Collapsed;
            TvDdDivider.Visibility = _ddReadMore ? Visibility.Collapsed : Visibility.Hidden; // its room stays: the text never runs into the gallery
            TvDdCard.Margin = new Thickness(72, 30, 72, 104);
            V6TitleDd(); // v1.76 separate title rows
            V5UpdateDdTop();
        }
        else TvDdCard.Margin = new Thickness(72, 30, 72, 108);
    }

    private void V5EnsureDd()
    {
        if (_v5Top is not null) return;
        Controls.TitleFit.SetLines(TvDdTitle, 2);
        Controls.TitleFit.SetMinFontSize(TvDdTitle, 40); // a long name gets smaller before it is ever cut (two lines at Compact)
        // the top bar: (B) route at the left, LB · position · RB at the right
        _v5BackGlyph = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        _v5Crumb = MtText("", 26, "T_FFF8F1EC");
        _v5Crumb.TextWrapping = TextWrapping.NoWrap; _v5Crumb.TextTrimming = TextTrimming.CharacterEllipsis;
        _v5Back = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Tag = "v5back",
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _v5BackGlyph, _v5Crumb } } };
        AutomationProperties.SetName(_v5Back, "Back");
        _v5Back.Click += (_, _) => HandleTvDdPad(NavCommand.Back);
        _v5Pos = MtText("", 25, "T_FFF8F1EC");
        _v5Pos.TextWrapping = TextWrapping.NoWrap; _v5Pos.Margin = new Thickness(16, 0, 16, 0);
        AutomationProperties.SetName(_v5Pos, "Position");
        (_v5Prev, _v5PrevGlyph) = V5StepButton("LB", "", "Previous title", () => V5StepDd(-1, "click"));
        (_v5Next, _v5NextGlyph) = V5StepButton("RB", "", "Next title", () => V5StepDd(1, "click"));
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _v5Prev, _v5Pos, _v5Next } };
        AutomationProperties.SetName(right, "Title position");
        _v5Top = new Grid { Height = 50, Visibility = Visibility.Collapsed, Children = { _v5Back, right } };
        TvDdCard.Children.Add(_v5Top);
        // the state pill under the title
        _v5PillText = MtText("", 20, "AccentHoverBrush", FontWeights.SemiBold);
        _v5PillText.TextWrapping = TextWrapping.NoWrap;
        _v5Pill = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 4, 16, 6), Margin = new Thickness(2, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = _v5PillText, Visibility = Visibility.Collapsed };
        _v5Pill.SetResourceReference(Border.BackgroundProperty, "MtSurfaceBrush");
        AutomationProperties.SetName(_v5Pill, "State");
        TvDdHeadText.Children.Add(_v5Pill);
        // "(Y) Read more" under the synopsis: only when text is hidden
        (_v5ReadRow, _v5ReadBtn, _v5ReadGlyph) = V5ReadMoreRow("ddmore", () => { if (DdSynopsisAvailable) SetDdSynopsis(true, "Read more"); });
        _v5Filler = new Border { IsHitTestVisible = false };
        TvDdActions.SizeChanged += (_, e) => { if (_v5Order && e.HeightChanged && !_ddReadMore) Dispatcher.BeginInvoke(FitDdSynopsis, DispatcherPriority.Loaded); };
    }

    private (Button, ContentControl) V5StepButton(string pad, string glyph, string name, Action run)
    {
        var g = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        var b = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Padding = new Thickness(6), Content = g, Tag = pad };
        AutomationProperties.SetName(b, name);
        b.Click += (_, e) => { e.Handled = true; run(); };
        return (b, g);
    }

    /// <summary>The "(Y) Read more" link row (Discover Details and Library Details share its look).</summary>
    private (StackPanel Row, Button Btn, ContentControl Glyph) V5ReadMoreRow(string tag, Action run)
    {
        var glyph = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var text = MtText("Read more", 23, "AccentHoverBrush", FontWeights.SemiBold);
        text.TextWrapping = TextWrapping.NoWrap;
        var b = new Button { Style = (Style)FindResource("TvQuietButton"), BorderBrush = Brushes.Transparent, Tag = tag, Height = 50, Padding = new Thickness(12, 0, 16, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, text } } };
        AutomationProperties.SetName(b, "Read more of the synopsis");
        AutomationProperties.SetHelpText(b, "Read more");
        b.Click += (_, _) => run();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 4, 0, 0), Visibility = Visibility.Collapsed, Children = { b } };
        AutomationProperties.SetName(row, "Read more");
        return (row, b, glyph);
    }

    /// <summary>
    /// The text column's order: the synopsis docks at the top under the facts (its height is its fitted lines), then Read more, then the
    /// action row right under it, then empty room; the stock order (actions at the bottom, the synopsis filling) when off.
    /// </summary>
    private void V5DdOrder(bool on)
    {
        if (on == _v5Order) return;
        _v5Orig ??= TvDdInfo.Children.Cast<UIElement>().Select(e => (e, DockPanel.GetDock(e))).ToList();
        _v5Order = on;
        TvDdInfo.Children.Clear();
        if (!on)
        {
            foreach (var (el, dock) in _v5Orig) { DockPanel.SetDock(el, dock); TvDdInfo.Children.Add(el); }
            TvDdSynHost.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }
        // the meta block may have been added after the original order was taken
        var tops = new List<UIElement> { TvDdHead };
        if (_mtDdMeta is not null) tops.Add(_mtDdMeta);
        tops.AddRange([TvDdSynLabel, TvDdSynHost, _v5ReadRow!, TvDdLinks, TvDdActions]);
        foreach (var el in tops) { DockPanel.SetDock(el, Dock.Top); TvDdInfo.Children.Add(el); }
        TvDdInfo.Children.Add(_v5Filler!);
        TvDdSynHost.VerticalAlignment = VerticalAlignment.Top;
    }

    /// <summary>The synopsis room when it docks at the top: what the column leaves after everything else in it (at most four lines are used).</summary>
    private double V5DdSynRoom()
    {
        double used = 0;
        foreach (FrameworkElement el in TvDdInfo.Children.OfType<FrameworkElement>())
        {
            if (ReferenceEquals(el, TvDdSynHost) || ReferenceEquals(el, _v5Filler) || el.Visibility == Visibility.Collapsed) continue;
            used += el.ActualHeight + el.Margin.Top + el.Margin.Bottom;
        }
        // Read more takes its row only when the text is cut: reserve it so the fit doesn't flip between cut and whole
        if (_v5ReadRow is { Visibility: Visibility.Collapsed }) used += 54;
        return TvDdInfo.ActualHeight - used - TvDdSynHost.Margin.Top - 8 - V6RingRoom; // v1.76 the action row's focus outline too
    }

    /// <summary>The top bar's texts and glyphs: the route at the left, "Saved 4 of 29" with LB / RB when the route has a list.</summary>
    private void V5UpdateDdTop()
    {
        if (_v5Top is null) return;
        string route = _ddFromVs ? "Search VNDB" : _ddWant ? "Want to read" : _seriesReturnId is not null && _ddStandalone ? "Series" : _ddReturn is not null ? "Profile" : _ddStandalone ? "Back" : "Discover";
        _v5Crumb!.Text = _ddTrail.Count > 0 ? $"{route}  /  {_ddTrail.Peek().Title}" : route;
        AutomationProperties.SetName(_v5Back!, $"Back to {(_ddTrail.Count > 0 ? _ddTrail.Peek().Title : route)}");
        _v5BackGlyph!.Content = _tvPadPrompts ? PadGlyph("B", 0.85) : new TextBlock { Text = "", FontSize = 22, FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("T_FFF8F1EC") };
        bool list = _ddTrail.Count == 0 && _ddList.Count > 1;
        ((FrameworkElement)_v5Pos!.Parent).Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        if (!list) return;
        string noun = _ddFromVs ? "Result" : _ddWant ? "Saved" : _ddStandalone ? "Part" : "Suggestion";
        _v5Pos.Text = $"{noun} {_ddIndex + 1} of {_ddList.Count}";
        AutomationProperties.SetName(_v5Pos, _v5Pos.Text);
        V5StepGlyphs(_v5PrevGlyph!, _v5NextGlyph!, _v5Prev!, _v5Next!, _ddIndex > 0, _ddIndex < _ddList.Count - 1);
    }

    private void V5StepGlyphs(ContentControl pg, ContentControl ng, Button pb, Button nb, bool hasPrev, bool hasNext)
    {
        FrameworkElement G(string pad, string icon) => _tvPadPrompts ? PadGlyph(pad, 0.85)
            : new TextBlock { Text = icon, FontSize = 20, FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("T_FFF8F1EC") };
        pg.Content = G("LB", ""); ng.Content = G("RB", "");
        pb.Opacity = hasPrev ? 1 : 0.35; nb.Opacity = hasNext ? 1 : 0.35;
        AutomationProperties.SetItemStatus(pb, hasPrev ? "" : "disabled"); AutomationProperties.SetItemStatus(nb, hasNext ? "" : "disabled");
    }

    // ===================================================================================================================== actions

    /// <summary>
    /// After the route's actions are built (BuildDdActions): one row under the synopsis. Read more moves to its link under the synopsis;
    /// Open on VNDB, Manage saved title, Previous work and Sequel go to More; Series and Trailer &amp; news stay on the row; More is last.
    /// </summary>
    private void V5AfterDdActions(Views.DiscoverRow r)
    {
        if (!MtDdOn) { _v5ReadRow?.SetValue(VisibilityProperty, Visibility.Collapsed); return; }
        V5EnsureDd();
        TvDdActions.MinHeight = 0;
        foreach (var b in TvDdActions.Children.OfType<Button>().Where(b => b.Tag as string is "ddmore" or "ddvndb" or "ddmanage").ToList())
        {
            if (b.IsKeyboardFocusWithin) _ddKeepPending ??= "ddmtmore";
            TvDdActions.Children.Remove(b);
        }
        if (!TvDdActions.Children.OfType<Button>().Any(b => b.Tag as string == "ddmtmore") && DdSteamApp is null)
        {
            var dots = new TextBlock { Text = "More", VerticalAlignment = VerticalAlignment.Center };
            var mb = new Button { Style = (Style)FindResource("TvButton"), Tag = "ddmtmore", Content = dots, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(mb, "More actions");
            AutomationProperties.SetHelpText(mb, "More");
            mb.Click += (_, _) => V5OpenDdMore(mb);
            TvDdActions.Children.Add(mb);
        }
        else if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtmore") is { } old && old.Content is TextBlock ot)
        {
            // the Discover branch's ⋯ button: the same labelled More (its own handler is replaced: the sheet has every secondary action)
            var nb = new Button { Style = old.Style, Tag = "ddmtmore", Content = new TextBlock { Text = "More", VerticalAlignment = VerticalAlignment.Center }, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = old.Margin, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(nb, "More actions"); AutomationProperties.SetHelpText(nb, "More");
            nb.Click += (_, _) => V5OpenDdMore(nb);
            int at = TvDdActions.Children.IndexOf(old);
            bool had = old.IsKeyboardFocusWithin;
            TvDdActions.Children.RemoveAt(at);
            TvDdActions.Children.Insert(at, nb);
            if (had) _ddKeepPending ??= "ddmtmore";
        }
        // Want to read: a primary that would only open VNDB gives way to Add to Library (Open on VNDB stays in More)
        if (_ddWant && TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddwprimary" && b.Content as string == "Open on VNDB") is { } vp
            && TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddaddlib") is { } al)
        {
            if (vp.IsKeyboardFocusWithin) _ddKeepPending = "ddaddlib";
            TvDdActions.Children.Remove(vp);
            TvDdActions.Children.Remove(al);
            al.Style = (Style)FindResource("TvAccentButton");
            TvDdActions.Children.Insert(0, al);
        }
        V5SyncDdSeries();
        V6SyncDdLinks(); // v1.76 Previous work / Sequel on the row
        // order: primary first, then the route's own actions, Series, Trailer & news, More, Retry last
        var more = TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtmore");
        if (more is not null) { TvDdActions.Children.Remove(more); int ri = TvDdActions.Children.OfType<Button>().ToList().FindIndex(b => b.Tag as string == "ddretry"); if (ri >= 0) TvDdActions.Children.Insert(ri, more); else TvDdActions.Children.Add(more); }
        V5SyncReadRow();
        V5UpdatePill(r);
        V5UpdateDdTop();
        if (_ddKeepPending is { } k) RefocusDdAction(k);
        V6QueueDdFit(); // v1.76 one line; what does not fit goes into More
    }

    /// <summary>Series as a row action (the hidden link row's Series button tells whether this work has one).</summary>
    private void V5SyncDdSeries()
    {
        if (!MtDdOn) return;
        TvDdLinks.Visibility = Visibility.Collapsed; // its links are in More, Series is on the row
        V6SyncDdLinks(); // v1.76 the links arrived: Previous work / Sequel on the row
        bool has = TvDdLinks.Children.OfType<Button>().Any(b => b.Tag as string == "ddseries");
        var cur = TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtseries");
        if (!has) { if (cur is not null) { TvDdActions.Children.Remove(cur); _v6DdHidden.Remove(cur); V6QueueDdFit(); } return; }
        if (cur is not null || DdRow is not { } r) return;
        var sb = new Button { Style = (Style)FindResource("TvButton"), Tag = "ddmtseries", Content = "Series", Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(sb, "Series"); AutomationProperties.SetHelpText(sb, "Open the series shelf");
        string id = r.Result.Vn.Id, title = r.Title;
        sb.Click += (_, _) => OpenSeries(id, title, sb, "Details");
        var anchor = TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string is "ddmedia" or "ddmtmore" or "ddretry");
        if (anchor is not null) TvDdActions.Children.Insert(TvDdActions.Children.IndexOf(anchor), sb); else TvDdActions.Children.Add(sb);
        V8OrderDdRow(); // v1.80 right after the primary
        V6QueueDdFit(); // v1.80 Series that arrives after the row's fit is fitted too (1.79 only refreshed the hints)
        QueueTvHints();
    }

    private void V5SyncReadRow()
    {
        if (_v5ReadRow is null) return;
        bool show = MtDdOn && DdSynopsisAvailable;
        _v5ReadRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _v5ReadGlyph!.Content = _tvPadPrompts ? PadGlyph("Y", 0.8) : null;
        _v5ReadGlyph.Visibility = _tvPadPrompts ? Visibility.Visible : Visibility.Collapsed;
        if (!show && _v5ReadBtn!.IsKeyboardFocusWithin) FocusDdActions();
    }

    /// <summary>"In Want to read", "In Library", "Demo in Library" (with "· on Steam" for a confirmed Steam edition); nothing for a new title.</summary>
    private void V5UpdatePill(Views.DiscoverRow r)
    {
        if (_v5Pill is null) return;
        string id = r.Result.Vn.Id;
        var mine = LibraryEditionsOf(id);
        bool full = mine.Any(e => !e.Model.IsDemo);
        var parts = new List<string>();
        if (full) parts.Add("In Library"); else if (mine.Count > 0) parts.Add("Demo in Library");
        if (Wishlist.Contains(id)) parts.Insert(0, full ? "Saved" : "In Want to read");
        if (Wishlist.Get(id)?.Edition is { } ed) parts.Insert(0, $"Edition: {ed.Title}{(DetailsFacts.Year(ed.Released) is { } ey ? $" ({ey})" : "")}"); // v1.75 the saved edition
        if (parts.Count > 0 && (mine.Any(e => e.Model.SteamAppId is int) || VnSteamEditions(id).Count > 0)) parts.Add("on Steam");
        V81DdLine(id, parts); // v1.81 one plain line: Steam · In Library · Saved · Last played …
    }

    /// <summary>More: everything secondary for this route (the existing actions, nothing new): saved-title management, Remove from Want
    /// to read, Previous work / Sequel, Open on VNDB, Play Next.</summary>
    private void V5OpenDdMore(Button anchor)
    {
        if (DdRow is not { } r) return;
        string id = r.Result.Vn.Id;
        var rows = new List<SheetRow>();
        V6HiddenRows(rows, _v6DdHidden.Where(b => b.Tag as string != "ddmtlink" && TvDdActions.Children.Contains(b)), "ddhidden"); // v1.76 what did not fit on the row (v1.80 only buttons of this row: a rebuild leaves none stale)
        if (_ddWant && _wantCards.Any(c => c.VnId == id))
            rows.Add(new(null, false, "Manage saved title…", false, "Manage saved title", () => Dispatcher.BeginInvoke(() => OpenDdWantMenu(anchor), DispatcherPriority.Loaded)) { Glyph = "", Key = "manage", Note = "Link, import, artwork, remove" });
        else if (Wishlist.Contains(id))
            rows.Add(new(null, false, "Remove from Want to read", false, $"Remove {r.Title} from Want to read", () =>
            {
                ToggleDdSaved(r); RefreshTvDiscoverBadges(); UpdateWishlistCount(); _ddHiddenDirty = true;
                Log.Info($"v1.75 Details: removed {id} from Want to read (More)");
                BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null); RefocusDdAction("ddsave");
            }) { Glyph = "", Key = "remove" });
        foreach (var lb in TvDdLinks.Children.OfType<Button>().Where(b => b.DataContext is VndbRelations.Link))
        {
            var l = (VndbRelations.Link)lb.DataContext;
            if (V6DdLinkButton(l.Id) is { Visibility: Visibility.Visible }) continue; // v1.76 on the row already
            rows.Add(new(null, false, $"{l.Label}: {l.Title}", false, $"{l.Label}: {l.Title}", () => OpenDdLink(l, anchor)) { Glyph = l.Kind == VndbRelations.LinkKind.Previous ? "" : "", Key = "link:" + l.Id });
        }
        var mine = LibraryEditionsOf(id);
        if (mine.Count > 0 && mine.FirstOrDefault(x => !_queue.Contains(x.Id)) is { } qe && !mine.Any(x => _queue.Contains(x.Id)))
            rows.Add(new(null, false, "Add to Play Next", false, "Add to Play Next", () => { AddToPlayNext(qe, "Details (More)"); RefocusDdAction("ddmtmore"); }) { Glyph = "", Key = "queue" });
        if (!id.StartsWith("steam:", StringComparison.Ordinal))
            rows.Add(new(null, false, "Open on VNDB", false, "Open on VNDB in the browser", () => { OpenExternal(VndbUrls.Page(id), "VNDB page"); RefocusDdAction("ddmtmore"); }) { Glyph = "", Key = "vndb" });
        if (rows.Count == 0) return;
        Log.Info($"v1.75 Details: More for {id}: {string.Join(", ", rows.Select(x => x.Key))}");
        OpenTvSheet(r.Title, "More", rows, anchor, "details more", focusKey: rows[0].Key, onCancel: () => RefocusDdAction("ddmtmore"), width: TvMenuWidth);
    }

    // ===================================================================================================================== input

    /// <summary>The previous / next title of the route's list; focus stays on the action it was on (by its tag).</summary>
    private void V5StepDd(int dir, string how)
    {
        if (!MtDdOn || _ddTrail.Count > 0 || _ddReadMore) return;
        int to = _ddIndex + dir;
        if (to < 0 || to >= _ddList.Count) { Log.Info($"v1.75 Details: {how} at the {(dir < 0 ? "first" : "last")} title of {_ddList.Count} (nothing happens)"); return; }
        string? keep = PadNavigator.FocusOf(this) is FrameworkElement { Tag: string t } f && (TvDdActions.IsAncestorOf(f) || t == "ddmore") ? t : null;
        bool onShot = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "ddshot" };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ddIndex = to;
        ShowDd();
        Cue(UiCue.Navigate, "details title");
        if (Animate) PanelEntrance(TvDdBody, 150, 8, cache: true);
        if (onShot) Dispatcher.BeginInvoke(() => { if (TvDdShots.Children.OfType<Button>().ElementAtOrDefault(Math.Max(0, _ddShot)) is { IsVisible: true } sb) PadNavigator.SetFocus(sb); else FocusDdActions(); }, DispatcherPriority.Loaded);
        else RefocusDdAction(keep ?? "ddsave");
        if (keep is null && !onShot) Dispatcher.BeginInvoke(FocusDdActions, DispatcherPriority.Loaded);
        MeasureTvTransition($"details {how}", sw.Elapsed.TotalMilliseconds, 400);
        Log.Info($"v1.75 Details: {how} → {_ddIndex + 1} / {_ddList.Count} '{DdRow?.Title}'");
        QueueTvHints();
    }

    /// <summary>LT / RT (comma / period): the previous / next screenshot; focus stays where it is.</summary>
    private void V5DdShot(int dir, string how)
    {
        int n = DdShotCount;
        if (n <= 1 || _ddShot < 0) return;
        int to = _ddShot + dir;
        if (to < 0 || to >= n) { Log.Info($"v1.75 Details: {how} at the {(dir < 0 ? "first" : "last")} screenshot"); return; }
        bool onShot = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "ddshot" };
        SelectDdShot(to, focus: onShot);
        Cue(UiCue.Navigate, "screenshot");
        Log.Info($"v1.75 Details: {how} → screenshot {to + 1} / {n}; focus {PadNavigator.DescribeFocus(this)}");
        QueueTvHints();
    }

    /// <summary>v1.75 rules first in HandleTvDdPad (shared layout only). True when handled.</summary>
    private bool V5DdPad(FrameworkElement? f, NavCommand cmd, List<Button> actions)
    {
        if (!MtDdOn || _ddReadMore) return false;
        string tag = f?.Tag as string ?? "";
        switch (cmd)
        {
            case NavCommand.PrevTab or NavCommand.NextTab: V5StepDd(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); return true;
            case NavCommand.TriggerPrev or NavCommand.TriggerNext: V5DdShot(cmd == NavCommand.TriggerNext ? 1 : -1, cmd == NavCommand.TriggerNext ? "RT" : "LT"); return true;
            case NavCommand.Menu when tag != "ddrail":
                if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtmore" && b.IsVisible) is { } mb) { PadNavigator.SetFocus(mb); V5OpenDdMore(mb); }
                return true;
        }
        var tagsBtn = _mtDdTags?.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible);
        bool read = _v5ReadRow is { Visibility: Visibility.Visible };
        if (tag == "ddmore" && _v5ReadRow?.IsAncestorOf(f!) == true)
        {
            switch (cmd)
            {
                case NavCommand.Up: if (tagsBtn is not null) PadNavigator.SetFocus(tagsBtn); break;
                case NavCommand.Down: if (actions.Count > 0) PadNavigator.SetFocus(actions[0]); break;
                case NavCommand.Right: if (TvDdShots.Children.OfType<Button>().ElementAtOrDefault(_ddShot) is { IsVisible: true } cs) PadNavigator.SetFocus(cs); break;
                case NavCommand.Accept: PadNavigator.Activate(f!); break;
                case NavCommand.Back: CloseTvDiscoverDetails("B"); return true;
                default: return false;
            }
            QueueTvHints();
            return true;
        }
        if (cmd == NavCommand.Up && f is Button fb && TvDdActions.IsAncestorOf(fb) && read) { PadNavigator.SetFocus(_v5ReadBtn!); QueueTvHints(); return true; }
        if (cmd == NavCommand.Down && tag == "ddtagsmore" && read) { PadNavigator.SetFocus(_v5ReadBtn!); QueueTvHints(); return true; }
        if (cmd == NavCommand.Down && tag is "ddshot" or "ddsrc") { if (tag == "ddsrc" && TvDdShots.Children.OfType<Button>().ElementAtOrDefault(_ddShot) is { IsVisible: true } c2) PadNavigator.SetFocus(c2); QueueTvHints(); return true; }
        return false;
    }

    /// <summary>The footer under the shared layout: only what works now (A the focused action, X More, Y Read more, LT / RT, LB / RB, B).</summary>
    private IEnumerable<(string Pad, string Key, string Text, Action Run)> V5DdHints(FrameworkElement? f)
    {
        string tag = f?.Tag as string ?? "";
        if (tag == "ddshot") yield return ("A", "Enter", "View screenshot", () => HandleTvDdPad(NavCommand.Accept));
        else if (tag == "ddsrc") yield return ("A", "Enter", "Show these screenshots", () => HandleTvDdPad(NavCommand.Accept));
        else if (tag == "ddtagsmore") yield return ("A", "Enter", "All tags", () => HandleTvDdPad(NavCommand.Accept));
        else if (f is Button b && (TvDdActions.IsAncestorOf(b) || ReferenceEquals(b, _v5ReadBtn)))
            yield return ("A", "Enter", AutomationProperties.GetHelpText(b) is { Length: > 0 } h ? h : AutomationProperties.GetName(b), () => HandleTvDdPad(NavCommand.Accept));
        if (TvDdActions.Children.OfType<Button>().Any(x => x.Tag as string == "ddmtmore" && x.IsVisible)) yield return ("X", "", "More", () => HandleTvDdPad(NavCommand.Menu));
        if (DdSynopsisAvailable) yield return ("Y", "I", "Read more", () => HandleTvDdPad(NavCommand.Details));
        if (DdShotCount > 1) { yield return ("LT", ",", "", () => V5DdShot(-1, "footer")); yield return ("RT", ".", "Screenshots", () => V5DdShot(1, "footer")); }
        if (_ddTrail.Count == 0 && _ddList.Count > 1) { yield return ("LB", "PgUp", "", () => V5StepDd(-1, "footer")); yield return ("RB", "PgDn", "Previous / next title", () => V5StepDd(1, "footer")); }
        yield return ("B", "Esc", DdBackText, () => HandleTvDdPad(NavCommand.Back));
    }

    /// <summary>Keys for the shared layout: Page Up / Down = LB / RB (titles), comma / period = LT / RT (screenshots), X = More.</summary>
    private NavCommand? V5DdKey(Key key) => !MtDdOn || _ddReadMore ? null : key switch
    {
        Key.PageUp => NavCommand.PrevTab, Key.PageDown => NavCommand.NextTab, Key.OemComma => NavCommand.TriggerPrev, Key.OemPeriod => NavCommand.TriggerNext, Key.X => NavCommand.Menu, _ => null,
    };

    // ===================================================================================================================== shared builders

    /// <summary>VNDB rating · Length · Languages as equal columns (labels quiet, values bold); hidden when nothing is known.
    /// v1.77: a fact that carries its parts (languages) is fitted into its own cell width; <paramref name="avail"/> is the row's width.</summary>
    private void V5FillFacts(Grid g, IReadOnlyList<DetailsFacts.Fact> facts, double avail = 0)
    {
        g.Children.Clear(); g.ColumnDefinitions.Clear();
        g.Tag = facts;
        for (int i = 0; i < facts.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var lbl = MtText(facts[i].Label, 20, "T_FFEADFD9"); lbl.Opacity = 0.85; lbl.TextWrapping = TextWrapping.NoWrap;
            var val = MtText(facts[i].Value, 27, "T_FFF8F1EC", FontWeights.SemiBold); val.TextWrapping = TextWrapping.NoWrap; val.TextTrimming = TextTrimming.CharacterEllipsis; val.Margin = new Thickness(0, 4, 12, 0);
            var col = new StackPanel { Tag = facts[i] };
            col.Children.Add(lbl);
            if (facts[i].Note is { } note)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = val.Margin };
                val.Margin = new Thickness(0);
                var n = MtText(note, 18, "T_FFEADFD9"); n.Opacity = 0.8; n.Margin = new Thickness(10, 0, 0, 2); n.VerticalAlignment = VerticalAlignment.Bottom; n.TextWrapping = TextWrapping.NoWrap;
                row.Children.Add(val); row.Children.Add(n);
                col.Children.Add(row);
            }
            else col.Children.Add(val);
            // v1.77 a fact with parts (languages): the full list stays in the accessible name and the tooltip even when the cell fits fewer codes
            string full = facts[i].Parts is { Count: > 0 } ps ? string.Join(", ", ps) : facts[i].Value;
            AutomationProperties.SetName(col, $"{facts[i].Label}: {full}{(facts[i].Note is { } nn ? $" ({nn})" : "")}");
            if (facts[i].Parts is { Count: > 0 }) { val.Tag = "v7lang"; val.ToolTip = full; }
            Grid.SetColumn(col, i);
            g.Children.Add(col);
        }
        g.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        V7HookFacts(g);
        V7FitFacts(g, avail);
    }

    /// <summary>The tag filter every route uses: no lies; spoiler and adult tags only on request; content tags first.</summary>
    private static (List<VndbTag> Chips, int More, int Hidden, List<VndbTag> All) V5PickTags(IReadOnlyList<VndbTag>? tags, bool showSpoilers, int lead = 3)
    {
        var all = tags?.Where(t => !t.Lie).OrderByDescending(t => t.Rating).ToList() ?? [];
        var safe = all.Where(t => t.Spoiler == 0 && t.Category != "ero").ToList();
        var pool = showSpoilers ? all : safe;
        var chips = pool.Where(t => t.Category == "cont").Take(lead).ToList();
        if (chips.Count < lead) chips.AddRange(pool.Where(t => !chips.Contains(t)).Take(lead - chips.Count));
        return (chips, pool.Count - chips.Count, all.Count - safe.Count, all);
    }

    // v1.77 V5FillTags (measured pills, reserved "+N tags" button and focus outline, one row) lives in MainWindow.V177.cs

    // ===================================================================================================================== gallery frame

    /// <summary>
    /// The picture's own frame: the largest box with the picture's aspect ratio inside the fixed viewport (vw × vh), so a 4:3 screenshot
    /// is framed 4:3 and a wide one wide; the viewport, strip and counter never move. Nothing is stretched or cropped (Uniform).
    /// </summary>
    private static void V5FitFrame(FrameworkElement frame, Image img, double vw, double vh, double border = 2)
    {
        if (vw <= 0 || vh <= 0) return;
        if (img.Source is not ImageSource src || src.Width <= 0 || src.Height <= 0) { frame.Width = vw; frame.Height = vh; img.MaxWidth = Math.Max(1, vw - border); img.MaxHeight = Math.Max(1, vh - border); return; }
        double a = src.Width / src.Height;
        double w = vw, h = vw / a;
        if (h > vh) { h = vh; w = vh * a; }
        frame.Width = Math.Round(w); frame.Height = Math.Round(h);
        img.MaxWidth = Math.Max(1, frame.Width - border); img.MaxHeight = Math.Max(1, frame.Height - border);
    }

    // ===================================================================================================================== gallery header

    private StackPanel? _v5CountRow;

    /// <summary>"LT  1 / 10  RT" at the gallery's upper right (the triggers only when there is more than one picture and prompts are on).</summary>
    private void V5SyncShotGlyphs()
    {
        if (!MtDdOn) { if (_v5CountRow is not null) { _v5LtGlyph!.Content = _v5RtGlyph!.Content = null; } return; }
        if (_v5CountRow is null)
        {
            var parent = (Panel)TvDdShotCount.Parent;
            parent.Children.Remove(TvDdShotCount);
            TvDdShotCount.Margin = new Thickness(12, 0, 12, 0);
            TvDdShotCount.HorizontalAlignment = HorizontalAlignment.Center;
            _v5LtGlyph = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
            _v5RtGlyph = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
            var lt = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = _v5LtGlyph, Padding = new Thickness(4) };
            var rt = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = _v5RtGlyph, Padding = new Thickness(4) };
            AutomationProperties.SetName(lt, "Previous screenshot"); AutomationProperties.SetName(rt, "Next screenshot");
            lt.Click += (_, e) => { e.Handled = true; V5DdShot(-1, "click"); };
            rt.Click += (_, e) => { e.Handled = true; V5DdShot(1, "click"); };
            _v5CountRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 10), Children = { lt, TvDdShotCount, rt } };
            Grid.SetRow(_v5CountRow, 0);
            parent.Children.Add(_v5CountRow);
        }
        bool many = DdShotCount > 1;
        FrameworkElement G(string pad, string icon) => V81Trigger(pad); // v1.81 outlined trigger glyphs in every input mode
        _v5LtGlyph!.Content = many ? G("LT", "\uE76B") : null;
        _v5RtGlyph!.Content = many ? G("RT", "\uE76C") : null;
        _v5LtGlyph.Opacity = _ddShot > 0 ? 1 : 0.35; _v5RtGlyph.Opacity = _ddShot < DdShotCount - 1 ? 1 : 0.35;
    }

    /// <summary>Source tab labels under the shared layout: "Screenshots 10", "My screenshots 3" (an empty source has no tab).</summary>
    private string V5SrcLabel(bool mine, int count) => $"{(mine ? "My screenshots" : DdSteamApp is not null ? "Steam screenshots" : "Screenshots")}  {count}";

    // ===================================================================================================================== meta

    /// <summary>The shared layout's facts and tags for a Discover / Want / Series row (the saved data, the row and VNDB's work, first known wins).</summary>
    private void V5FillDdMeta(Views.DiscoverRow r, VndbVn? vn)
    {
        var dv = r.Result.Vn;
        var saved = Wishlist.Get(dv.Id);
        var langs = vn?.Languages is { Count: > 0 } vl ? vl : dv.Languages.Count > 0 ? dv.Languages : (IReadOnlyList<string>?)saved?.Languages ?? [];
        var facts = DetailsFacts.Build(dv.Rating ?? saved?.Rating ?? vn?.Rating, dv.VoteCount > 0 ? dv.VoteCount : saved?.VoteCount ?? vn?.VoteCount ?? 0,
            vn?.LengthMinutes ?? dv.LengthMinutes ?? saved?.LengthMinutes, vn is not null ? vn.LengthVotes : dv.LengthVotes > 0 ? dv.LengthVotes : -1,
            vn?.LengthCategory ?? dv.LengthCategory ?? saved?.LengthCategory, langs);
        double metaW = V7DdInfoWidth(); // v1.77 the text column's real width: facts and tags are fitted to it
        V5FillFacts(_mtDdFacts!, facts, metaW);
        V5FillTags(_mtDdTags!, vn?.Tags, _mtShowSpoilerTags, "ddtagsmore", MtOpenTagSheet, metaW);
        Log.Info($"v1.75 Details meta: {dv.Id} facts {string.Join(" | ", facts.Select(f => $"{f.Label} {f.Value}{(f.Note is { } n ? $" ({n})" : "")}"))}; tags {string.Join(", ", _mtDdTags!.Children.OfType<Border>().Select(b => (b.Child as TextBlock)?.Text))}{(_mtDdTags.Children.OfType<Button>().FirstOrDefault()?.Content is TextBlock mt ? $" [{mt.Text}]" : "")}");
    }

    /// <summary>Want to read opens from the saved data (works offline); the shared layout also asks VNDB's work (cached per session) for its
    /// tags, rating and Previous work / Sequel, so the same title reads the same from Want to read and from Discover.</summary>
    private void V5FetchSavedMeta(Views.DiscoverRow r, int version)
    {
        if (!MtDdOn) return;
        string id = r.Result.Vn.Id;
        if (!_ddVn.TryGetValue(id, out var task) || task.IsFaulted) _ddVn[id] = task = FetchDdVn(id);
        task.ContinueWith(t =>
        {
            if (version != _ddVersion || !TvDdOpen || !MtDdOn) return;
            if (!t.IsCompletedSuccessfully || t.Result is not { } vn) { Log.Info($"v1.75 Details: {id} VNDB work not loaded; the saved facts stay"); if (t.IsFaulted) _ddVn.Remove(id); return; }
            MtFillDdMeta(r, vn);
            ShowDdLinks(vn);
            if (_ddWant && Wishlist.Get(id) is { } saved) ShowDdSeriesLink(id, saved.Title, version);
            BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// v1.83 Want to read → Details (Sakura no Toki): the page drew from the saved data and VNDB's tags, rating, length and Previous work /
    /// Sequel were applied on a later dispatcher turn (a continuation, even when the work was already in memory), so the tag row and the
    /// links appeared after the first frame and pushed the synopsis, the Y Read more hint and the actions down. Now a work in memory is
    /// applied in the same turn, before the first frame; otherwise the text column waits (laid out, focus on its actions, at most
    /// 1.5 s) and shows once with everything in place. After the wait the tag row keeps its room and a late answer only fills facts and
    /// tags there (its links are shown on the next visit), so nothing moves under the reader.
    /// </summary>
    private void V83SavedMeta(Views.DiscoverRow r, int version)
    {
        if (!MtDdOn) return;
        string id = r.Result.Vn.Id;
        if (_ddVn.TryGetValue(id, out var task) && task.IsCompletedSuccessfully && task.Result is { } known)
        {
            // applied now; the column shows once the queued fits (synopsis room, action row) have run, so its first frame is the final one
            TvDdInfo.BeginAnimation(OpacityProperty, null);
            TvDdInfo.Opacity = 0;
            V83ApplySavedMeta(r, known, version);
            Dispatcher.BeginInvoke(() =>
            {
                if (version != _ddVersion) return;
                if (TvDdInfo.ActualWidth > 1) { FitDdSynopsis(); TvDdInfo.UpdateLayout(); }
                TvDdInfo.Opacity = 1;
                Log.Info($"v1.83 Details: {id} VNDB work in memory: tags, facts and links applied before the column shows");
            }, DispatcherPriority.ContextIdle);
            return;
        }
        if (task is null || task.IsFaulted) _ddVn[id] = task = FetchDdVn(id);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool revealed = false;
        TvDdInfo.BeginAnimation(OpacityProperty, null);
        TvDdInfo.Opacity = 0;
        void Reveal(string why)
        {
            if (revealed) return;
            revealed = true;
            if (version != _ddVersion) return;
            // after the fits queued by the arrival (synopsis room, action row): the column appears where it stays
            Dispatcher.BeginInvoke(() =>
            {
                if (version != _ddVersion) return;
                if (TvDdInfo.ActualWidth > 1) { FitDdSynopsis(); TvDdInfo.UpdateLayout(); }
                TvDdInfo.BeginAnimation(OpacityProperty, null);
                if (Animate) TvDdInfo.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
                TvDdInfo.Opacity = 1;
                Log.Info($"v1.83 Details: {id} text column shown ({why}, {sw.ElapsedMilliseconds} ms)");
            }, DispatcherPriority.ContextIdle);
        }
        var wait = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(1500), System.Windows.Threading.DispatcherPriority.Normal, (s, _) =>
        {
            ((System.Windows.Threading.DispatcherTimer)s!).Stop();
            if (version != _ddVersion || revealed) return;
            if (_mtDdTags is { } tg) tg.MinHeight = Math.Max(tg.ActualHeight, 44); // the tag row keeps its room for a late answer
            Reveal("VNDB slow: saved facts first");
        }, Dispatcher);
        task.ContinueWith(t =>
        {
            wait.Stop();
            if (version != _ddVersion || !TvDdOpen || !MtDdOn) { Reveal("left"); return; }
            if (!t.IsCompletedSuccessfully || t.Result is not { } vn)
            {
                Log.Info($"v1.83 Details: {id} VNDB work not loaded; the saved facts stay");
                if (t.IsFaulted) _ddVn.Remove(id);
                Reveal("no VNDB work");
                return;
            }
            if (!revealed) { V83ApplySavedMeta(r, vn, version); Reveal("tags, facts and links together"); }
            else { MtFillDdMeta(r, vn); Log.Info($"v1.83 Details: {id} late VNDB answer filled facts and tags in their kept room (links on the next visit)"); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void V83ApplySavedMeta(Views.DiscoverRow r, VndbVn vn, int version)
    {
        string id = r.Result.Vn.Id;
        if (_mtDdTags is { } tg) tg.MinHeight = 0;
        MtFillDdMeta(r, vn);
        ShowDdLinks(vn);
        if (_ddWant && Wishlist.Get(id) is { } saved) ShowDdSeriesLink(id, saved.Title, version);
        BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null);
        if (TvDdInfo.ActualWidth > 1) { TvDdInfo.UpdateLayout(); FitDdSynopsis(); V6QueueDdFit(); }
    }
}
