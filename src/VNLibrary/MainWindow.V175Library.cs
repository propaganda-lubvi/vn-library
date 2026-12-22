using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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
/// v1.75 Library Details in the shared TV Details layout (Muted, Gallery View), with the same builders as the Discover / Want to read /
/// Series Details page (<c>MainWindow.V175Details.cs</c>): developer · year above the title (two lines, smaller before it is cut), a state
/// pill, VNDB rating · Length · Languages from VNDB's work (the same data and filters as Discover), then the user's own record once
/// (Status · Played · Last session: a dated session without a recorded duration reads "No time recorded"), three tags and "+N tags",
/// the synopsis preview (up to four whole lines, the 1.74.1 fit) with "(Y) Read more" only when text is hidden, and one action row
/// (Play / Resume, Trailer &amp; news, Series, More = the game menu). The duplicate status / play line under the title is gone.
/// LB / RB open the previous / next title of the shelf it was opened from ("Title 4 of 7"); LT / RT change the screenshot; focus stays.
/// </summary>
public partial class MainWindow
{
    private bool V5LibOn => MtLay && _tvGallery;

    private TextBlock? _v5LKicker;
    private Border? _v5LPill;
    private TextBlock? _v5LPillText;
    private StackPanel? _v5LMeta;
    private Grid? _v5LFacts, _v5LMine;
    private WrapPanel? _v5LTags;
    private StackPanel? _v5LReadRow;
    private Button? _v5LReadBtn;
    private ContentControl? _v5LReadGlyph;
    private StackPanel? _v5LPosBar, _v5LCountRow;
    private TextBlock? _v5LPos;
    private Button? _v5LPrev, _v5LNext;
    private ContentControl? _v5LPrevG, _v5LNextG, _v5LLtG, _v5LRtG;
    private VndbVn? _v5LVn;
    private bool _v5LSpoilers;
    private int _v5LVer;

    /// <summary>MtApplyDetails' v1.75 part (every open, relayout and theme switch).</summary>
    private void V5ApplyLib(EntryViewModel vm)
    {
        bool on = V5LibOn;
        if (_v5LMeta is null && !on) return;
        V5EnsureLib();
        foreach (var el in new FrameworkElement[] { _v5LKicker!, _v5LMeta!, _v5LPosBar! }) el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (_mtDetRows is not null && on) _mtDetRows.Visibility = Visibility.Collapsed; // the record is in the facts block (once)
        Controls.TitleFit.SetLines(TvDetailsTitle, on ? 2 : 3);
        Controls.TitleFit.SetMinFontSize(TvDetailsTitle, on ? 40 : 44);
        double fs = TvDetailsTitle.FontSize; TvDetailsTitle.FontSize = 63.5; TvDetailsTitle.FontSize = 64; _ = fs; // re-capture the line count
        V6TitleLib(); // v1.76 the font's own line height, the title inside the column
        TvGallery.Margin = new Thickness(0, on ? 62 : 0, 0, 4);
        if (_mtDetMenu is not null)
        {
            if (on) { _mtDetMenu.Content = new TextBlock { Text = "More", VerticalAlignment = VerticalAlignment.Center }; _mtDetMenu.Width = double.NaN; _mtDetMenu.Padding = new Thickness(26, 0, 26, 0); }
            AutomationProperties.SetHelpText(_mtDetMenu, "More");
        }
        if (!on) { _v5LPill!.Visibility = Visibility.Collapsed; _v5LReadRow!.Visibility = Visibility.Collapsed; TvDetailsCrumbPlain(); return; }
        TvDetailsInfo.Visibility = Visibility.Collapsed; TvDetailsLastLine.Visibility = Visibility.Collapsed;
        V7LayoutLib("open", refit: false); // v1.77 column, gutter and gallery from the page width (after reserving both)
        int ver = ++_v5LVer;
        string? id = WantToRead.NormalizeId(vm.Model.VndbId);
        _v5LVn = id is not null && _ddVn.TryGetValue(id, out var have) && have.IsCompletedSuccessfully ? have.Result : null;
        V5FillLibMeta(vm);
        V5UpdateLibTop(vm);
        if (id is not null && _v5LVn is null)
        {
            if (!_ddVn.TryGetValue(id, out var task) || task.IsFaulted) _ddVn[id] = task = FetchDdVn(id);
            task.ContinueWith(t =>
            {
                if (ver != _v5LVer || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
                if (!t.IsCompletedSuccessfully || t.Result is null) { if (t.IsFaulted) _ddVn.Remove(id); Log.Info($"v1.75 Library Details: VNDB work {id} not loaded; the known facts stay"); return; }
                _v5LVn = t.Result;
                V5FillLibMeta(vm);
                if (!_tvReadMore) FitTvAbout();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void V5EnsureLib()
    {
        if (_v5LMeta is not null) return;
        _v5LKicker = MtKicker("");
        _v5LKicker.Margin = new Thickness(4, 6, 0, 4);
        if (TvDetailsTitle.Parent is Panel tp) tp.Children.Insert(0, _v5LKicker);
        _v5LPillText = MtText("", 20, "AccentHoverBrush", FontWeights.SemiBold); _v5LPillText.TextWrapping = TextWrapping.NoWrap;
        _v5LPill = new Border { CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 4, 16, 6), Margin = new Thickness(2, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = _v5LPillText, Visibility = Visibility.Collapsed };
        _v5LPill.SetResourceReference(Border.BackgroundProperty, "MtSurfaceBrush");
        if (TvDetailsEdition.Parent is Panel ep) ep.Children.Insert(ep.Children.IndexOf(TvDetailsEdition) + 1, _v5LPill);
        _v5LFacts = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        _v5LMine = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        _v5LTags = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        AutomationProperties.SetName(_v5LTags, "Tags");
        AutomationProperties.SetName(_v5LMine, "Your record");
        _v5LMeta = new StackPanel { Margin = new Thickness(2, 0, 0, 0), Children = { MtRule(new Thickness(0, 20, 0, 0)), _v5LFacts, _v5LMine, MtRule(new Thickness(0, 18, 0, 0)), _v5LTags } };
        AutomationProperties.SetName(_v5LMeta, "Facts and tags");
        TvDetailsTop.Children.Insert(TvDetailsTop.Children.IndexOf(TvDetailsHead) + 1, _v5LMeta);
        (_v5LReadRow, _v5LReadBtn, _v5LReadGlyph) = V5ReadMoreRow("dv5read", () => { _tvReadOpener = _v5LReadBtn; SetTvReadMore(true, "Read more"); });
        _v5LReadRow.Margin = new Thickness(-6, 6, 0, 0);
        TvDetailsTop.Children.Insert(TvDetailsTop.Children.IndexOf(TvDetailsReadHost) + 1, _v5LReadRow);
        // "LB  Title 4 of 7  RB" at the upper right (the shelf it was opened from), "LT 1 / 10 RT" beside the gallery's tabs
        _v5LPos = MtText("", 25, "T_FFF8F1EC"); _v5LPos.TextWrapping = TextWrapping.NoWrap; _v5LPos.Margin = new Thickness(16, 0, 16, 0);
        (_v5LPrev, _v5LPrevG) = V5StepButton("LB", "", "Previous title", () => V5StepLib(-1, "click"));
        (_v5LNext, _v5LNextG) = V5StepButton("RB", "", "Next title", () => V5StepLib(1, "click"));
        _v5LPosBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 4, 0), Children = { _v5LPrev, _v5LPos, _v5LNext } };
        AutomationProperties.SetName(_v5LPosBar, "Title position");
        Grid.SetRowSpan(_v5LPosBar, 2);
        TvDetails.Children.Add(_v5LPosBar);
        TvGalleryCount.Margin = new Thickness(12, 0, 12, 0);
        if (TvGalleryCount.Parent is Panel cp) cp.Children.Remove(TvGalleryCount);
        _v5LLtG = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        _v5LRtG = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        var lt = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = _v5LLtG, Padding = new Thickness(4) };
        var rt = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = _v5LRtG, Padding = new Thickness(4) };
        AutomationProperties.SetName(lt, "Previous screenshot"); AutomationProperties.SetName(rt, "Next screenshot");
        lt.Click += (_, e) => { e.Handled = true; V5LibShot(-1, "click"); };
        rt.Click += (_, e) => { e.Handled = true; V5LibShot(1, "click"); };
        _v5LCountRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 12), Children = { lt, TvGalleryCount, rt } };
        TvGallery.Children.Add(_v5LCountRow); // row 0, right of the tabs
    }

    /// <summary>Kicker, pill, VNDB facts, the user's record and tags (only known values; nothing invented).</summary>
    private void V5FillLibMeta(EntryViewModel vm)
    {
        var d = vm.Model.Vndb;
        var vn = _v5LVn;
        string kick = DetailsFacts.Kicker(vn?.Developers ?? [], vn?.Released ?? d?.Released);
        _v5LKicker!.Text = string.Join(" ", kick.ToUpperInvariant().ToCharArray());
        _v5LKicker.Visibility = kick.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var langs = vn?.Languages is { Count: > 0 } vl ? vl : d?.Languages.Where(l => !l.Mtl).Select(l => l.Code).ToList() ?? [];
        var facts = DetailsFacts.Build(vn?.Rating, vn?.VoteCount ?? 0, vn?.LengthMinutes, vn?.LengthVotes ?? 0, vn?.LengthCategory, langs);
        double metaW = TvDetailsTop.Width > 0 && !double.IsNaN(TvDetailsTop.Width) ? TvDetailsTop.Width - 4 : Math.Max(200, TvDetailsTop.ActualWidth - 4); // v1.77 the column's real width
        V5FillFacts(_v5LFacts!, facts, metaW);
        var mine = new List<DetailsFacts.Fact>
        {
            new("Status", vm.Status is null ? "Not set" : ReadingStatusText.Name(vm.Status, GamesActive)),
            new("Played", PlayedState.Played(vm.EffectivePlaySeconds, vm.EffectiveLastPlayedUtc)),
        };
        if (vm.EffectiveLastPlayedUtc is DateTime lp) mine.Add(new("Last session", V7LastSessionText(lp, DateTime.UtcNow)));
        V5FillFacts(_v5LMine!, mine, metaW);
        if (vm.Status is not null && _v5LMine!.Children.Count > 0 && _v5LMine.Children[0] is StackPanel sc && sc.Children.Count > 1 && sc.Children[1] is TextBlock sv) sv.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        V5FillTags(_v5LTags!, vn?.Tags, _v5LSpoilers, "dv5tags", V5OpenLibTags, metaW);
        var pill = new List<string>();
        if (vm.Model.IsDemo) pill.Add("Demo");
        if (vm.Model.SteamAppId is int) pill.Add("on Steam");
        _v5LPillText!.Text = string.Join(" · ", pill);
        _v5LPill!.Visibility = pill.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        V81LibLine(vm); // v1.81 one plain line: Steam · Last played today
        Log.Info($"v1.75 Library Details: '{vm.Title}' kicker '{kick}'; facts {string.Join(" | ", facts.Select(f => $"{f.Label} {f.Value}"))}; record {string.Join(" | ", mine.Select(f => $"{f.Label} {f.Value}"))}; tags {_v5LTags!.Children.Count}{(vn is null ? " (VNDB work not loaded yet)" : "")}");
    }

    private void V5OpenLibTags(Button anchor)
    {
        if (_v5LVn is not { } vn || TvDetails.DataContext is not EntryViewModel vm) return;
        var all = vn.Tags.Where(t => !t.Lie).OrderByDescending(t => t.Rating).ToList();
        int hidden = all.Count(t => t.Spoiler > 0 || t.Category == "ero");
        var rows = new List<SheetRow>
        {
            new(null, false, _v5LSpoilers ? "Hide spoiler and adult tags" : "Show spoiler and adult tags", false, "Spoiler and adult tags", () =>
            {
                _v5LSpoilers = !_v5LSpoilers;
                V5FillLibMeta(vm); FitTvAbout();
                Dispatcher.BeginInvoke(() => { if (_v5LTags?.Children.OfType<Button>().FirstOrDefault() is { } nb) { PadNavigator.SetFocus(nb); V5OpenLibTags(nb); } }, DispatcherPriority.Loaded);
            }) { Glyph = _v5LSpoilers ? "" : "", Key = "spoilers", Note = $"{hidden} hidden" },
        };
        foreach (var t in all.Where(t => _v5LSpoilers || (t.Spoiler == 0 && t.Category != "ero")))
            rows.Add(new(null, false, t.Name, false, t.Name, () => Dispatcher.BeginInvoke(() => { if (anchor.IsVisible) PadNavigator.SetFocus(anchor); }, DispatcherPriority.Loaded))
            { Key = "tag:" + t.Name, Note = t.Spoiler > 0 ? "spoiler" : t.Category == "ero" ? "adult" : t.Category == "tech" ? "technical" : null });
        OpenTvSheet($"Tags · {vm.Title}", _v5LSpoilers ? "All tags, spoilers and adult tags included" : $"Spoiler and adult tags hidden ({hidden})", rows, anchor, "tags", focusKey: "spoilers", width: TvMenuWidth);
    }

    // ---------- the top: (B) Library · LB Title 4 of 7 RB ----------

    /// <summary>The shelf Details was opened from, in its order (Continue's rail, else the Library page's shown titles).</summary>
    private List<EntryViewModel> V5LibList()
    {
        if (_tvDetailsFrom is { } from && from.Page == LibraryPage.Continue && V81SceneBuilt)
            return V81Order(); // v1.81 the Continue scene's order: the lead title, Also in progress, Play Next
        if (_tvDetailsFrom is { } from0 && from0.Page == LibraryPage.Continue)
            return _railPosters.Select(b => b.DataContext as EntryViewModel).OfType<EntryViewModel>().Distinct().ToList();
        return _vm.View.Cast<object>().OfType<EntryViewModel>().ToList();
    }

    private void V5UpdateLibTop(EntryViewModel vm)
    {
        // the header's breadcrumb in the shared style: (B) Library
        if (TvDetailsCrumb.Visibility == Visibility.Visible)
        {
            string route = _detailsFromProfile ? "My Profile" : TvTabName(CurrentTvTab);
            TvDetailsCrumb.Inlines.Clear();
            if (_tvPadPrompts) { var g = PadGlyph("B", 0.8); g.Margin = new Thickness(0, 0, 12, -4); TvDetailsCrumb.Inlines.Add(new InlineUIContainer(g) { BaselineAlignment = BaselineAlignment.Center }); }
            TvDetailsCrumb.Inlines.Add(new Run(route));
        }
        var list = V5LibList();
        int at = list.IndexOf(vm);
        bool show = at >= 0 && list.Count > 1;
        _v5LPosBar!.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        _v5LPos!.Text = $"{(GamesActive ? "Game" : "Title")} {at + 1} of {list.Count}";
        AutomationProperties.SetName(_v5LPos, _v5LPos.Text);
        V5StepGlyphs(_v5LPrevG!, _v5LNextG!, _v5LPrev!, _v5LNext!, at > 0, at < list.Count - 1);
    }

    /// <summary>The header's breadcrumb as text again (another layout).</summary>
    private void TvDetailsCrumbPlain()
    {
        if (TvDetailsCrumb.Inlines.OfType<InlineUIContainer>().Any()) TvDetailsCrumb.Text = TvDetailsCrumb.Inlines.OfType<Run>().LastOrDefault()?.Text is { } t ? $"{t}  /  Details" : "Details";
    }

    /// <summary>LB / RB: the previous / next title of the shelf (Details of that title; focus on the same action).</summary>
    private void V5StepLib(int dir, string how)
    {
        if (!V5LibOn || _tvReadMore || TvDetails.DataContext is not EntryViewModel vm) return;
        var list = V5LibList();
        int at = list.IndexOf(vm), to = at + dir;
        if (at < 0 || to < 0 || to >= list.Count) { Log.Info($"v1.75 Library Details: {how} at the {(dir < 0 ? "first" : "last")} title (nothing happens)"); return; }
        string? keep = PadNavigator.FocusOf(this) is FrameworkElement { Tag: string t } f && TvDetailsActions.IsAncestorOf(f) ? t : null;
        var part = _tvDetailsFrom?.Part ?? "cover";
        var ret = _tvDetailsReturn;
        OpenTvDetails(list[to], part, how, swap: true); // v1.81.1 in place: Details never leaves between titles
        _tvDetailsReturn = ret; // the game menu that opened the first one still gets B
        if (keep is not null) Dispatcher.BeginInvoke(() => { if (TvDetailsActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == keep && b.IsVisible) is { } b) PadNavigator.SetFocus(b); QueueTvHints(); }, DispatcherPriority.Loaded);
        Log.Info($"v1.75 Library Details: {how} → {to + 1} / {list.Count} '{list[to].Title}'");
    }

    /// <summary>LT / RT: the previous / next picture of the shown source (focus stays).</summary>
    private void V5LibShot(int dir, string how)
    {
        int n = _tvFrames.Count;
        if (n <= 1 || _galIndex < 0) return;
        int to = _galIndex + dir;
        if (to < 0 || to >= n) return;
        bool onFrame = PadNavigator.FocusOf(this) is FrameworkElement { DataContext: TvShot } fe && TvDetailsShots.IsAncestorOf(fe);
        if (onFrame) FocusTvFrame(to); else { SelectTvGalleryShot(to); FollowTvStrip(to); }
        Cue(UiCue.Navigate, "screenshot");
        Log.Info($"v1.75 Library Details: {how} → picture {to + 1} / {n}");
        QueueTvHints();
    }

    /// <summary>"LT 1 / 10 RT" beside the tabs; empty sources have no tab; the tabs carry no LB / RB (those browse titles here).</summary>
    private void V5LibGallery(int vndb, int mine, int art)
    {
        if (!V5LibOn || _v5LCountRow is null) return;
        bool many = _tvFrames.Count > 1;
        FrameworkElement G(string pad, string icon) => V81Trigger(pad); // v1.81 outlined trigger glyphs in every input mode (icon kept for the old layout)
        _v5LLtG!.Content = many ? G("LT", "") : null;
        _v5LRtG!.Content = many ? G("RT", "") : null;
        _v5LLtG.Opacity = _galIndex > 0 ? 1 : 0.35; _v5LRtG.Opacity = _galIndex < _tvFrames.Count - 1 ? 1 : 0.35;
        foreach (var tb in LogicalTreeHelper.GetChildren(TvShotTabVndb).OfType<DependencyObject>().SelectMany(V5Texts)) if (tb.Text is "Official screenshots") tb.Text = "Screenshots";
        foreach (var (tab, count, src) in new[] { ((FrameworkElement)TvShotTabVndb, vndb, ShotSource.Vndb), (TvShotTabMine, mine, ShotSource.Mine), (TvMyArtTab, art, ShotSource.Art) })
            tab.Visibility = count > 0 || _tvShotSource == src ? Visibility.Visible : Visibility.Collapsed;
        V81LibTabs(); // v1.81 quieter inactive tabs
    }

    private static IEnumerable<TextBlock> V5Texts(DependencyObject d)
    {
        if (d is TextBlock t) yield return t;
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) foreach (var x in V5Texts(c)) yield return x;
    }

    private void V5LibGalleryNow() { if (TvDetailsOpen && TvDetails.DataContext is EntryViewModel vm) V5LibGallery(vm.Gallery.Count, vm.Personal.Count, MyArtCount(vm)); }

    // ---------- input ----------

    /// <summary>v1.75 rules first inside Library Details (shared layout). True when handled.</summary>
    private bool V5LibPad(FrameworkElement? f, NavCommand cmd)
    {
        if (!V5LibOn || _tvReadMore) return false;
        switch (cmd)
        {
            case NavCommand.PrevTab or NavCommand.NextTab: V5StepLib(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); return true;
            case NavCommand.TriggerPrev or NavCommand.TriggerNext: V5LibShot(cmd == NavCommand.TriggerNext ? 1 : -1, cmd == NavCommand.TriggerNext ? "RT" : "LT"); return true;
        }
        if (f is null) return false;
        var tagsBtn = _v5LTags?.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible);
        bool read = _v5LReadRow is { Visibility: Visibility.Visible };
        string tag = f.Tag as string ?? "";
        var actions = PadNavigator.Collect(TvDetailsActions, null).Where(b => b.IsVisible).ToList();
        if (tag == "dv5read")
        {
            switch (cmd)
            {
                case NavCommand.Up: if (tagsBtn is not null) PadNavigator.SetFocus(tagsBtn); return true;
                case NavCommand.Down: PadNavigator.SetFocus(TvDetailsPlay.IsVisible ? TvDetailsPlay : actions.FirstOrDefault() ?? f); return true;
                case NavCommand.Right: return false;
            }
            return false;
        }
        if (tag == "dv5tags")
        {
            switch (cmd)
            {
                case NavCommand.Down: PadNavigator.SetFocus(read ? _v5LReadBtn! : TvDetailsPlay); return true;
                case NavCommand.Up or NavCommand.Left: return true;
                case NavCommand.Right: PadNavigator.SetFocus(TvDetailsPlay); return true;
            }
            return false;
        }
        if (cmd == NavCommand.Up && actions.Contains(f))
        {
            // only from the row's first line (a wrapped second line goes up to the first one)
            double top = actions.Min(a => a.TranslatePoint(new Point(), TvDetailsActions).Y);
            if (f.TranslatePoint(new Point(), TvDetailsActions).Y <= top + 4)
            {
                if (read) { PadNavigator.SetFocus(_v5LReadBtn!); return true; }
                if (tagsBtn is not null) { PadNavigator.SetFocus(tagsBtn); return true; }
            }
        }
        return false;
    }

    /// <summary>The footer for Library Details under the shared layout (only what works now).</summary>
    private void V5LibHints(FrameworkElement? f, Action<string, string, string, Action> add)
    {
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        string tag = f?.Tag as string ?? "";
        string? a = tag switch
        {
            "dplay" => (TvDetailsPlay.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "Play",
            "dshot" => (f?.DataContext as TvShot)?.ArtPath is not null ? "Picture actions" : "Fullscreen",
            "dv5read" => "Read more", "dv5tags" => "All tags", "ddseries" => "Open series", "dmtmenu" => "More", "dsteam" => "Trailer & news",
            "dtabv" => TvShotTabVndb.IsChecked == true ? null : "Show screenshots", "dtabm" => TvShotTabMine.IsChecked == true ? null : "Show my screenshots", "dtaba" => TvMyArtTab.IsChecked == true ? null : "Show My Artwork",
            _ => f is Button b && TvDetailsActions.IsAncestorOf(b) ? AutomationProperties.GetHelpText(b) is { Length: > 0 } h ? h : AutomationProperties.GetName(b) : null,
        };
        if (a is not null) add("A", "Enter", a, Cmd(NavCommand.Accept));
        add("X", "Menu", tag == "dshot" ? "Picture actions" : "More", Cmd(NavCommand.Menu));
        if (TvSynopsisAvailable) add("Y", "I", "Read more", Cmd(NavCommand.Details));
        if (_tvFrames.Count > 1) { add("LT", ",", "", () => V5LibShot(-1, "footer")); add("RT", ".", "Screenshots", () => V5LibShot(1, "footer")); }
        if (V7GalleryTabsAvailable) add("⧉", "G", "Gallery tab", () => V7CycleGalleryTab("footer")); // v1.77 View: Screenshots / My screenshots / My Artwork
        if (_v5LPosBar is { Visibility: Visibility.Visible }) { add("LB", "PgUp", "", () => V5StepLib(-1, "footer")); add("RB", "PgDn", "Previous / next title", () => V5StepLib(1, "footer")); }
        add("B", "Esc", "Back", Cmd(NavCommand.Back));
    }

    /// <summary>Keys inside Library Details (shared layout): Page Up / Down titles, comma / period screenshots.</summary>
    private bool V5LibKey(Key key)
    {
        if (!TvDetailsOpen || !V5LibOn || _tvReadMore) return false;
        switch (key)
        {
            case Key.PageUp: V5StepLib(-1, "Page Up"); return true;
            case Key.G: V7CycleGalleryTab("G"); return true; // v1.77
            case Key.PageDown: V5StepLib(1, "Page Down"); return true;
            case Key.OemComma: V5LibShot(-1, ","); return true;
            case Key.OemPeriod: V5LibShot(1, "."); return true;
        }
        return false;
    }

    /// <summary>The action row's order and size under the shared layout: Play / Resume, Trailer &amp; news, Series, More.</summary>
    private void V5LibActions()
    {
        if (!V5LibOn) return;
        AlSyncDetailsSettings(TvDetails.DataContext as EntryViewModel); // v1.82 Settings (the saved settings app) beside Play
        int Rank(Button b) => b.Tag as string switch { "dplay" => 0, "dalsettings" => 1, "dsteam" => 1, "ddseries" => 2, "dmtmenu" => 3, "dmore" => 4, _ => 5 };
        var btns = TvDetailsActions.Children.OfType<Button>().OrderBy(Rank).ToList();
        if (btns.SequenceEqual(TvDetailsActions.Children.OfType<Button>()) && btns.All(b => b.Height == 64)) { V6FitLibRow(); return; } // v1.76
        var focus = btns.FirstOrDefault(b => b.IsKeyboardFocusWithin);
        TvDetailsActions.Children.Clear();
        foreach (var b in btns)
        {
            b.Height = 64; b.Margin = new Thickness(0, 0, 16, 14);
            b.Padding = new Thickness(b.Tag as string == "dplay" ? 34 : 24, 0, b.Tag as string == "dplay" ? 34 : 24, 0);
            b.FontSize = b.Tag as string == "dplay" ? 26 : 23;
            if (b.Content is StackPanel sp && b.Tag as string is "dsteam" or "ddseries")
                foreach (var t in sp.Children.OfType<TextBlock>()) { if (t.Text == "→") t.Visibility = Visibility.Collapsed; else t.FontSize = t.FontSize >= 24 ? 23 : 20; }
            TvDetailsActions.Children.Add(b);
        }
        if (focus is not null) PadNavigator.SetFocus(focus);
        V6FitLibRow(); // v1.76 one line; Trailer & news / Series into More when narrow
    }
}
