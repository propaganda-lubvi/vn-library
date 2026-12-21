using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.75 TV Mode › Want to read › Search VNDB (reference "TV Search VNDB — grid + preview"). Search saved stays the local filter; the
/// always-visible Search VNDB button opens this screen.
/// <list type="bullet">
/// <item>Typing (a keyboard or the on-screen keyboard) searches after 300 ms; Enter / Done at once. Every request takes a ticket and is
/// cancelled by the next one or by closing the page: an older answer (results or covers) never lands on the current state.</item>
/// <item>Empty query: recent searches and Popular on VNDB. With a query: loading placeholders (not focusable), results, no results, or
/// the error with Try again. The count says when only the first page is loaded.</item>
/// <item>Most popular · Best rated · Newest and Has English · Released only · Under 20 h (<see cref="VndbSearch"/>): exact title or verified
/// edition first, then the chosen order; the filters go to VNDB with the query.</item>
/// <item>Editions: an exact VNDB release title, or a Steam store URL / steam:AppID, shows that edition (name, date, canonical title as
/// context) and keeps it through Details and saving (<see cref="WantToReadItem.Edition"/>). Already saved under another edition: the panel
/// says so and offers to keep this edition instead. Different works (Parts I, II, III) stay separate.</item>
/// <item>The grid (about five columns) and the focused result's panel: facts from the shared Details builder, one primary action (Add to
/// Want to read · Open in Library · Remove from Want to read with confirmation), Open details &amp; screenshots (X), Read description (Y in
/// the panel, only with a description). Adding / removing updates the badge, panel and count in place.</item>
/// <item>Controller: D-pad through field, sort / filter row, grid and panel; LB / RB move focus along the sort / filter row (A switches);
/// Y keyboard (field and grid), X Details, B closes the keyboard / description / Details first, then returns to Search VNDB on Want to read.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private sealed class VsCard
    {
        public required VsHit Hit { get; init; }
        public required Views.DiscoverRow Row { get; init; }
        public required Button Btn { get; init; }
        public required StackPanel Badges { get; init; }
        public required StackPanel Cell { get; init; }
    }

    private bool TvVsOpen => TvVsPage.Visibility == Visibility.Visible;
    private readonly LatestOnly _vsLatest = new();
    private CancellationTokenSource? _vsCts;
    private DispatcherTimer? _vsDebounce, _vsPanelTimer;
    private readonly List<VsCard> _vsCards = new();
    private List<VsHit>? _vsPopular;
    private string _vsShownQuery = "";
    private VsSort _vsSort = VsSort.Popular;
    private VsFilters _vsFilters = VsFilters.None;
    private int _vsCols = 5, _vsSel = -1;
    private bool _vsDescOpen;
    private Button? _vsDescOpener;
    private Storyboard? _vsSpin;
    /// <summary>Details was opened from a Search VNDB result (B comes back to it).</summary>
    private bool _ddFromVs;
    private bool _vsHooked;

    private void TvWantVndbSearch_Click(object sender, RoutedEventArgs e) => OpenVs("Search VNDB button");
    private void TvVsCrumb_Click(object sender, RoutedEventArgs e) => CloseVs("breadcrumb");
    private void TvVsRetry_Click(object sender, RoutedEventArgs e) => RunVsSearchNow("Try again");

    private void OpenVs(string how)
    {
        if (!_tv || TvVsOpen) return;
        if (!_vsHooked)
        {
            _vsHooked = true;
            TvVsScroll.SizeChanged += (_, e) => { if (e.WidthChanged && TvVsOpen) SizeVsCards(); };
        }
        TvVsBack.Background = MtLay ? MtPageBrush() : new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09));
        TvVsPage.Visibility = Visibility.Visible;
        if (Animate) PanelEntrance(TvVsCard, 160, 14);
        Cue(UiCue.Confirm, "Search VNDB opened");
        SyncVsGlyphs();
        BuildVsChips();
        if (TvVsBox.Text.Trim().Length == 0) ShowVsEmptyState();
        else if (_vsCards.Count == 0) RunVsSearchNow("reopened");
        Log.Info($"TV Search VNDB opened ({how}); query '{TvVsBox.Text}', {_vsCards.Count} result(s) kept; sort {_vsSort}; filters {VsFilterText()}");
        Dispatcher.BeginInvoke(() =>
        {
            PadNavigator.SetFocus(TvVsBox);
            if (TvVsBox.Text.Length == 0 && _tvPadPrompts) OpenOsk(TvVsBox, "Search VNDB opened");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void CloseVs(string how)
    {
        if (!TvVsOpen) return;
        if (OskOpen) CloseOsk(keep: true, "Search VNDB closed");
        _vsDebounce?.Stop();
        _vsLatest.Cancel(); _vsCts?.Cancel(); // an answer still on its way is dropped (results and covers)
        SetVsBusy(false);
        _vsDescOpen = false;
        TvVsPage.Visibility = Visibility.Collapsed;
        Cue(UiCue.Back, "Search VNDB closed");
        Log.Info($"TV Search VNDB closed ({how})");
        Dispatcher.BeginInvoke(() => { if (TvWantVndbSearch.IsVisible) { PadNavigator.SetFocus(TvWantVndbSearch); OnTvFocus(TvWantVndbSearch); } else EnsureTvFocus(); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    private void SyncVsGlyphs()
    {
        TvVsCrumbGlyph.Content = _tvPadPrompts ? PadGlyph("B", 0.85) : new TextBlock { Text = "", FontSize = 22, FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("T_FFF8F1EC") };
        TvVsKeyGlyph.Content = _tvPadPrompts ? PadGlyph("Y", 0.8) : null;
        TvVsKeyHint.Visibility = _tvPadPrompts ? Visibility.Visible : Visibility.Collapsed;
        TvVsBox.Padding = new Thickness(70, 0, _tvPadPrompts ? 230 : 30, 0);
    }

    // ===================================================================================================================== typing

    private void TvVsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        TvVsHint.Visibility = TvVsBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!TvVsOpen) return;
        _vsDebounce ??= MakeVsDebounce();
        _vsDebounce.Stop();
        if (TvVsBox.Text.Trim().Length == 0)
        {
            _vsLatest.Cancel(); _vsCts?.Cancel();
            SetVsBusy(false);
            ShowVsEmptyState();
            return;
        }
        if (!VndbSearch.Searchable(TvVsBox.Text))
        {
            _vsLatest.Cancel(); _vsCts?.Cancel();
            SetVsBusy(false);
            SetVsStatus("Type at least two letters", error: false);
            return;
        }
        _vsDebounce.Start();
    }

    private DispatcherTimer MakeVsDebounce()
    {
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(300) };
        t.Tick += (_, _) => { t.Stop(); _ = RunVsSearchAsync(TvVsBox.Text, "typing"); };
        return t;
    }

    private void RunVsSearchNow(string how) { _vsDebounce?.Stop(); if (VndbSearch.Searchable(TvVsBox.Text)) _ = RunVsSearchAsync(TvVsBox.Text, how); }

    // ===================================================================================================================== search

    private string VsFilterText() => _vsFilters.Any ? string.Join("+", new[] { _vsFilters.English ? "English" : null, _vsFilters.Released ? "Released" : null, _vsFilters.Under20 ? "Under20h" : null }.Where(x => x is not null)) : "none";

    /// <summary>One search; shown only while it is the newest (a slow older answer is dropped, cancelled where possible).</summary>
    private async Task RunVsSearchAsync(string query, string how)
    {
        query = query.Trim();
        int ticket = _vsLatest.Next();
        _vsCts?.Cancel();
        var cts = _vsCts = new CancellationTokenSource();
        var ct = cts.Token;
        var sort = _vsSort; var filters = _vsFilters;
        SetVsBusy(true);
        SetVsStatus("Searching…", error: false);
        TvVsRetry.Visibility = Visibility.Collapsed;
        if (_vsShownQuery != query || _vsCards.Count == 0) ShowVsPlaceholders();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log.Info($"TV Search VNDB: '{query}' ({how}, ticket {ticket}, sort {sort}, filters {VsFilterText()})");
        try
        {
            await DebugVsNetwork(query, ct);
            var hits = new List<VsHit>();
            bool more = false;
            var today = DateTime.Today;
            bool Keep(DiscoverVn v) => (!filters.English || v.Languages.Contains("en")) && (!filters.Released || VndbSearch.IsReleased(v.Released, today)) && (!filters.Under20 || VndbSearch.Under20(v));
            if (VndbSearch.SteamAppIn(query) is int app)
            {
                // a Steam store link: the releases VNDB links to that AppID name the edition (never guessed from a title)
                var rels = await S.Vndb.ReleasesBySteamAppIdAsync(app, ct);
                var ids = rels.SelectMany(r => r.Vns.Select(v => v.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var works = ids.Count == 0 ? new List<DiscoverVn>() : await S.Vndb.DiscoverByIdsAsync(ids, VndbDiscovery.VnFields, ct);
                foreach (var w in works)
                {
                    var rel = rels.Where(r => r.Vns.Any(v => string.Equals(v.Id, w.Id, StringComparison.OrdinalIgnoreCase))).OrderBy(r => r.IsTrialOf(w.Id)).First();
                    hits.Add(new VsHit(w, VndbSearch.EditionOf(rel, app), true));
                }
                Log.Info($"TV Search VNDB: Steam AppID {app} → {rels.Count} release(s), work(s) {string.Join(", ", works.Select(w => w.Id))}");
            }
            else if (VndbTitleSearch.IdIn(query) is not null)
            {
                var (f, _) = VndbTitleSearch.Request(query);
                hits.AddRange((await S.Vndb.DiscoverAsync(f, VndbDiscovery.VnFields, 1, ct, null, false)).Select(v => new VsHit(v, null, true)));
            }
            else
            {
                int page = filters.Under20 ? 100 : VndbSearch.Page; // Under 20 h is decided per work: a larger page first
                var main = await S.Vndb.DiscoverAsync(VndbSearch.Filter(query, filters), VndbDiscovery.VnFields, page, ct, VndbSearch.SortField(sort), reverse: true);
                more = main.Count >= page;
                var top = await S.Vndb.DiscoverAsync(VndbSearch.Filter(query, filters), VndbDiscovery.VnFields, 8, ct, "searchrank", false);
                // verified editions: a release whose own title is the query (its work is shown under that edition's name)
                var rels = (await S.Vndb.SearchReleasesAsync(query, 10, ct)).Where(r => VndbSearch.ExactRelease(r, query) && r.Official && !r.Patch).ToList();
                var relWorkIds = rels.SelectMany(r => r.Vns.Select(v => v.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var known = main.Concat(top).GroupBy(v => v.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                var missing = relWorkIds.Where(id => !known.ContainsKey(id)).ToList();
                if (missing.Count > 0) foreach (var w in await S.Vndb.DiscoverByIdsAsync(missing, VndbDiscovery.VnFields, ct)) known[w.Id] = w;
                foreach (var r in rels)
                    foreach (var (vid, _) in r.Vns)
                        if (known.TryGetValue(vid, out var w) && !ExactTitleOf(w)) hits.Add(new VsHit(w, VndbSearch.EditionOf(r), true));
                foreach (var w in top.Where(ExactTitleOf)) hits.Add(new VsHit(w, null, true));
                foreach (var w in main) hits.Add(new VsHit(w, null, false));
                bool ExactTitleOf(DiscoverVn v) => VndbSearch.ExactTitle(v, query);
                if (rels.Count > 0) Log.Info($"TV Search VNDB: '{query}' verified edition(s): {string.Join(", ", rels.Select(r => $"{r.Id} '{r.Title}' {r.Released} → {string.Join("/", r.Vns.Select(v => v.Id))}{(r.SteamAppIds.Count > 0 ? $" steam {string.Join("/", r.SteamAppIds)}" : "")}"))}");
            }
            var ordered = VndbSearch.Order(hits.Where(h => Keep(h.Vn)), sort);
            if (!_vsLatest.IsCurrent(ticket) || ct.IsCancellationRequested || !TvVsOpen) { Log.Info($"TV Search VNDB: answer for '{query}' (ticket {ticket}, {ordered.Count} results, {sw.ElapsedMilliseconds} ms) dropped: a newer query is current"); return; }
            SetVsBusy(false);
            ShowVsResults(query, ordered);
            SetVsStatus(ordered.Count == 0 ? "No results" : more ? $"{ordered.Count}+ results · first {ordered.Count} loaded" : $"{ordered.Count} result{(ordered.Count == 1 ? "" : "s")}", error: false);
            if (ordered.Count == 0) ShowVsNote($"No VNDB titles match “{query}”{(filters.Any ? " with these filters" : "")}. Try another spelling, the original title{(filters.Any ? ", or fewer filters" : "")}.");
            S.Settings.TvVnRecentSearches = VndbSearch.Remember(S.Settings.TvVnRecentSearches, query);
            S.SaveSettings();
            Log.Info($"TV Search VNDB: '{query}' → {ordered.Count} result(s){(more ? " (more on VNDB)" : "")} in {sw.ElapsedMilliseconds} ms: {string.Join(" | ", ordered.Take(8).Select(h => $"{h.Vn.Id} {(h.Edition is { } e ? $"[{e.Title}] " : "")}{h.Vn.Title} ({h.Vn.VoteCount}){(h.Exact ? " exact" : "")}"))}");
        }
        catch (OperationCanceledException) when (!_vsLatest.IsCurrent(ticket) || ct.IsCancellationRequested) { Log.Info($"TV Search VNDB: '{query}' (ticket {ticket}) cancelled by a newer query"); }
        catch (Exception ex)
        {
            if (ex is not (VndbException or System.Net.Http.HttpRequestException or OperationCanceledException or System.IO.IOException)) Log.Error($"TV Search VNDB: '{query}' failed unexpectedly: {ex}");
            if (!_vsLatest.IsCurrent(ticket) || !TvVsOpen) return;
            SetVsBusy(false);
            ClearVsCards();
            SetVsStatus("Search failed", error: true);
            ShowVsNote($"VNDB couldn't be searched: {ex.Message}");
            TvVsRetry.Visibility = Visibility.Visible;
            Log.Warn($"TV Search VNDB: '{query}' failed: {ex.Message}");
        }
    }

    /// <summary>Verification only (debug-window launches): VNLIBRARY_DEBUG_VS_SLOW="text:ms" delays queries starting with text (not
    /// cancellable: an old answer really arrives late); VNLIBRARY_DEBUG_VNDB_FAIL=1 fails like an unreachable server.</summary>
    private static async Task DebugVsNetwork(string query, CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_WINDOW") is not { Length: > 0 }) return;
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_VS_SLOW") is { Length: > 0 } slow && slow.Split(':') is [var pre, var msText]
            && int.TryParse(msText, out int ms) && query.StartsWith(pre, StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"Debug: Search VNDB '{query}' delayed {ms} ms");
            await Task.Delay(ms, CancellationToken.None);
        }
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_VNDB_FAIL") == "1")
            throw new VndbException(VndbErrorKind.Offline, "VNDB couldn't be reached (simulated for testing)");
    }

    private void SetVsStatus(string text, bool error)
    {
        TvVsStatus.Text = text;
        TvVsStatus.Foreground = error ? (Brush)FindResource("DangerBrush") : (Brush)FindResource("T_FFEADFD9");
        AutomationProperties.SetName(TvVsStatus, text);
    }

    private void SetVsBusy(bool busy)
    {
        TvVsSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy && _vsSpin is null)
        {
            var a = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
            Storyboard.SetTarget(a, TvVsSpinner); Storyboard.SetTargetProperty(a, new PropertyPath("RenderTransform.Angle"));
            _vsSpin = new Storyboard { Children = { a } };
            _vsSpin.Begin();
        }
        else if (!busy && _vsSpin is not null) { _vsSpin.Stop(); _vsSpin = null; }
    }

    // ===================================================================================================================== sorts and filters

    private void BuildVsChips()
    {
        TvVsChips.Children.Clear();
        var lb = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 8), Content = _tvPadPrompts ? PadGlyph("LB", 0.85) : null };
        TvVsChips.Children.Add(lb);
        foreach (var (s, label) in new[] { (VsSort.Popular, "Most popular"), (VsSort.Rated, "Best rated"), (VsSort.Newest, "Newest") })
            TvVsChips.Children.Add(VsChip(label, "vssort", s.ToString(), _vsSort == s, () => SetVsSort(s)));
        TvVsChips.Children.Add(new Border { Width = 1.5, Height = 40, Margin = new Thickness(6, 0, 18, 8), VerticalAlignment = VerticalAlignment.Center, Background = MtRuleBrush });
        TvVsChips.Children.Add(VsChip("Has English", "vsfilter", "en", _vsFilters.English, () => SetVsFilters(_vsFilters with { English = !_vsFilters.English }, "en")));
        TvVsChips.Children.Add(VsChip("Released only", "vsfilter", "rel", _vsFilters.Released, () => SetVsFilters(_vsFilters with { Released = !_vsFilters.Released }, "rel")));
        TvVsChips.Children.Add(VsChip("Under 20 h", "vsfilter", "u20", _vsFilters.Under20, () => SetVsFilters(_vsFilters with { Under20 = !_vsFilters.Under20 }, "u20")));
        TvVsChips.Children.Add(new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 8), Content = _tvPadPrompts ? PadGlyph("RB", 0.85) : null });
    }

    private Button VsChip(string label, string tag, string key, bool on, Action run)
    {
        var text = new StackPanel { Orientation = Orientation.Horizontal };
        if (on && tag == "vsfilter") text.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        text.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Style = (Style)FindResource(on ? "TvAccentButton" : "TvButton"), Tag = tag, DataContext = key, Height = 54, FontSize = 21, Padding = new Thickness(24, 0, 24, 0), Margin = new Thickness(0, 0, 12, 8), Content = text };
        AutomationProperties.SetName(b, $"{(tag == "vssort" ? "Sort" : "Filter")}: {label}");
        AutomationProperties.SetItemStatus(b, on ? "on" : "");
        b.Click += (_, _) => run();
        return b;
    }

    private void SetVsSort(VsSort s)
    {
        if (_vsSort == s) return;
        _vsSort = s;
        AfterVsChipChange("vssort", s.ToString());
    }

    private void SetVsFilters(VsFilters f, string key)
    {
        _vsFilters = f;
        AfterVsChipChange("vsfilter", key);
    }

    private void AfterVsChipChange(string tag, string key)
    {
        BuildVsChips();
        if (TvVsChips.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == tag && (string)b.DataContext == key) is { } nb) PadNavigator.SetFocus(nb);
        Cue(UiCue.Navigate, "search option");
        Log.Info($"TV Search VNDB: sort {_vsSort}, filters {VsFilterText()}");
        if (TvVsBox.Text.Trim().Length > 0) RunVsSearchNow("sort / filter");
        else ShowVsEmptyState();
        QueueTvHints();
    }

    // ===================================================================================================================== grid

    private void ClearVsCards()
    {
        bool focusIn = PadNavigator.FocusOf(this) is FrameworkElement ff && (TvVsGrid.IsAncestorOf(ff) || TvVsSide.IsAncestorOf(ff) || TvVsEmpty.IsAncestorOf(ff));
        _vsCards.Clear();
        TvVsGrid.Children.Clear();
        TvVsEmpty.Children.Clear();
        _vsSel = -1;
        ShowVsPanel(null);
        if (focusIn) { PadNavigator.SetFocus(TvVsBox); OnTvFocus(TvVsBox); }
    }

    private void ShowVsNote(string text)
    {
        var t = MtText(text, 23, "T_FFEADFD9"); t.Margin = new Thickness(4, 18, 0, 0); t.MaxWidth = 1100; t.HorizontalAlignment = HorizontalAlignment.Left;
        TvVsEmpty.Children.Add(t);
    }

    /// <summary>Loading: quiet placeholders where the cards will be (not focusable, never a stale title).</summary>
    private void ShowVsPlaceholders()
    {
        ClearVsCards();
        var (w, h) = VsCardSize();
        for (int i = 0; i < _vsCols * 2; i++)
        {
            var cell = new StackPanel { Width = w, Margin = VsCellMargin(i) };
            cell.Children.Add(new Border { Width = w, Height = h, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)) });
            cell.Children.Add(new Border { Width = w * 0.75, Height = 20, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)) });
            cell.Children.Add(new Border { Width = w * 0.45, Height = 16, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)) });
            AutomationProperties.SetName(cell, "Loading");
            TvVsGrid.Children.Add(cell);
        }
    }

    /// <summary>Empty query: recent searches (A searches again) and Popular on VNDB (cards like results).</summary>
    private void ShowVsEmptyState()
    {
        ClearVsCards();
        _vsShownQuery = "";
        SetVsStatus("", error: false);
        TvVsRetry.Visibility = Visibility.Collapsed;
        var recent = S.Settings.TvVnRecentSearches;
        if (recent.Count > 0)
        {
            var head = MtKicker("RECENT SEARCHES"); head.Margin = new Thickness(4, 6, 0, 12);
            TvVsEmpty.Children.Add(head);
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 18) };
            AutomationProperties.SetName(row, "Recent searches");
            foreach (var q in recent)
            {
                var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "vsrecent", Height = 52, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 12, 10),
                    Content = new TextBlock { Text = q, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 } };
                AutomationProperties.SetName(b, $"Search again: {q}");
                b.Click += (_, _) => { TvVsBox.Text = q; TvVsBox.CaretIndex = q.Length; RunVsSearchNow("recent search"); };
                row.Children.Add(b);
            }
            TvVsEmpty.Children.Add(row);
        }
        var pop = MtKicker("POPULAR ON VNDB"); pop.Margin = new Thickness(4, 6, 0, 14);
        TvVsEmpty.Children.Add(pop);
        if (_vsPopular is { } have) { RenderVsCards(have); return; }
        int ticket = _vsLatest.Next();
        _ = LoadVsPopularAsync(ticket);
    }

    private async Task LoadVsPopularAsync(int ticket)
    {
        try
        {
            var list = await S.Vndb.DiscoverAsync(new System.Text.Json.Nodes.JsonArray("votecount", ">=", 5000), VndbDiscovery.VnFields, 10, CancellationToken.None, "votecount", reverse: true);
            _vsPopular = list.Select(v => new VsHit(v, null, false)).ToList();
            if (!_vsLatest.IsCurrent(ticket) || !TvVsOpen || TvVsBox.Text.Trim().Length > 0) return;
            RenderVsCards(_vsPopular);
            Log.Info($"TV Search VNDB: Popular on VNDB ({list.Count}): {string.Join(" | ", list.Take(5).Select(v => v.Title))}");
        }
        catch (Exception ex) when (ex is VndbException or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if (_vsLatest.IsCurrent(ticket) && TvVsOpen && TvVsBox.Text.Trim().Length == 0) ShowVsNote("Popular titles can't be loaded right now. Type a title to search.");
        }
    }

    private void ShowVsResults(string query, List<VsHit> hits)
    {
        ClearVsCards();
        _vsShownQuery = query;
        TvVsScroll.ScrollToVerticalOffset(0);
        RenderVsCards(hits);
    }

    private (double W, double H) VsCardSize()
    {
        double room = (TvVsScroll.ActualWidth > 0 ? TvVsScroll.ActualWidth : 1500) - 32 - 2;
        const double gap = 34;
        _vsCols = Math.Clamp((int)Math.Floor((room + gap) / (200 + gap)), 3, 6);
        double w = Math.Floor((room - (_vsCols - 1) * gap) / _vsCols);
        return (w, Math.Round(w * 1.42));
    }

    private Thickness VsCellMargin(int i) => new(0, 0, (i + 1) % _vsCols == 0 ? 0 : 34, 30);

    private void SizeVsCards()
    {
        var (w, h) = VsCardSize();
        int i = 0;
        foreach (var cell in TvVsGrid.Children.OfType<StackPanel>())
        {
            cell.Width = w; cell.Margin = VsCellMargin(i++);
            if (cell.Children[0] is FrameworkElement first) { first.Width = w; first.Height = h; }
        }
    }

    private void RenderVsCards(IEnumerable<VsHit> hits)
    {
        var (w, h) = VsCardSize();
        foreach (var hit in hits)
        {
            var vn = hit.Edition is { } ed ? hit.Vn with { Title = ed.Title, AltTitle = hit.Vn.Title, Released = ed.Released ?? hit.Vn.Released } : hit.Vn;
            var row = Views.DiscoverWindow.MakeRow(new DiscoverResult(vn, 0, "Found with Search VNDB", OwnsFullEdition(vn.Id)));
            row.IsSaved = Wishlist.Contains(vn.Id);
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new Binding("Cover") { Source = row });
            var badges = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 0, 12) };
            var face = new Grid { Background = DiscoverFaceBrush };
            face.Children.Add(new TextBlock { Text = row.CoverNote.Length > 0 ? row.CoverNote : vn.Title, FontSize = 16, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(10), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFEADFD9") });
            face.Children.Add(img);
            face.Children.Add(badges);
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "vscard", Width = w, Height = h, Content = face };
            var title = new TextBlock { Text = vn.Title, FontSize = 23, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 14, 2, 0) };
            title.SetResourceReference(TextBlock.FontFamilyProperty, "SerifSubheadingFont");
            title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
            string line2 = hit.Edition is not null ? $"{hit.Vn.Title}{(DetailsFacts.Year(vn.Released) is { } y ? $" · {y}" : "")}" : VndbSearch.CardLine(vn, null);
            var sub = MtText(line2, 19, "T_FFEADFD9"); sub.TextWrapping = TextWrapping.NoWrap; sub.TextTrimming = TextTrimming.CharacterEllipsis; sub.Margin = new Thickness(2, 4, 2, 0);
            var cell = new StackPanel { Width = w, Margin = VsCellMargin(_vsCards.Count), Children = { b, title, sub } };
            var card = new VsCard { Hit = hit with { Vn = vn }, Row = row, Btn = b, Badges = badges, Cell = cell };
            int at = _vsCards.Count;
            b.GotFocus += (_, _) => { _vsSel = at; RevealVsCard(cell); ScheduleVsPanel(); QueueTvHints(); };
            b.Click += (_, _) => { if (_vsSel != at) { PadNavigator.SetFocus(b); return; } VsPrimary(at, "click"); };
            _vsCards.Add(card);
            TvVsGrid.Children.Add(cell);
            UpdateVsCard(at);
        }
        if (_vsSel < 0 && _vsCards.Count > 0) { _vsSel = 0; ShowVsPanel(_vsCards[0]); } // the panel shows the first result until a card has focus
        QueueTvHints();
    }

    private void UpdateVsCard(int i)
    {
        var c = _vsCards[i];
        string id = c.Row.Result.Vn.Id;
        bool saved = Wishlist.Contains(id);
        c.Row.IsSaved = saved;
        bool lib = OwnsFullEdition(id);
        c.Badges.Children.Clear();
        void Badge(string text, bool accent)
        {
            var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold };
            t.SetResourceReference(TextBlock.ForegroundProperty, accent ? "OnAccentBrush" : "T_FFF8F1EC");
            var bd = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = t };
            if (accent) bd.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); else bd.Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x12, 0x18));
            c.Badges.Children.Add(bd);
        }
        if (!VndbSearch.IsReleased(c.Row.Result.Vn.Released, DateTime.Today)) Badge("UNRELEASED", false);
        if (lib) Badge("IN LIBRARY", true); else if (saved) Badge("SAVED", true);
        AutomationProperties.SetName(c.Btn, $"{c.Row.Result.Vn.Title}{(c.Hit.Edition is not null ? $" (edition of {c.Hit.Vn.AltTitle})" : "")}. {VndbSearch.CardLine(c.Row.Result.Vn, null)}{(lib ? ". In Library" : saved ? ". Saved" : "")}");
        AutomationProperties.SetItemStatus(c.Btn, lib ? "in library" : saved ? "saved" : "");
    }

    private void RevealVsCard(FrameworkElement cell)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!cell.IsVisible) return;
            var top = cell.TransformToAncestor((Visual)TvVsScroll.Content).Transform(new Point(0, 0)).Y;
            double pad = 24, view = TvVsScroll.ViewportHeight, off = TvVsScroll.VerticalOffset;
            if (top - pad < off) TvVsScroll.ScrollToVerticalOffset(Math.Max(0, top - pad));
            else if (top + cell.ActualHeight + pad > off + view) TvVsScroll.ScrollToVerticalOffset(top + cell.ActualHeight + pad - view);
        }, DispatcherPriority.Loaded);
    }

    private void FocusVsRow(int i, bool action)
    {
        if (_vsCards.Count == 0) { PadNavigator.SetFocus(TvVsBox); OnTvFocus(TvVsBox); return; }
        i = Math.Clamp(i, 0, _vsCards.Count - 1);
        PadNavigator.SetFocus(_vsCards[i].Btn);
        OnTvFocus(_vsCards[i].Btn);
        if (action) FocusVsPanelPrimary();
        QueueTvHints();
    }

    // ===================================================================================================================== the panel

    private Button? _vsPrimaryBtn, _vsDetailsBtn, _vsReadBtn, _vsEditionBtn;

    /// <summary>The panel follows focus after a short settle (holding the D-pad never builds it for every card passed).</summary>
    private void ScheduleVsPanel()
    {
        if (_vsSel < 0) return;
        if (_vsPanelTimer is null)
        {
            _vsPanelTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(90) };
            _vsPanelTimer.Tick += (_, _) => { _vsPanelTimer.Stop(); if (TvVsOpen && _vsSel >= 0 && _vsSel < _vsCards.Count) ShowVsPanel(_vsCards[_vsSel]); };
        }
        _vsPanelTimer.Stop(); _vsPanelTimer.Start();
    }

    private void ShowVsPanel(VsCard? c)
    {
        _vsDescOpen = false;
        TvVsSideBody.Children.Clear();
        _vsPrimaryBtn = _vsDetailsBtn = _vsReadBtn = _vsEditionBtn = null;
        TvVsSide.Visibility = c is null ? Visibility.Hidden : Visibility.Visible;
        if (c is null) return;
        var vn = c.Row.Result.Vn;
        string id = vn.Id;
        string kick = DetailsFacts.Kicker(vn.Developers.Select(d => d.Name), vn.Released);
        string yearFirst = string.Join("  ·  ", new[] { DetailsFacts.Year(vn.Released), string.Join(", ", vn.Developers.Take(2).Select(d => d.Name)) }.Where(x => !string.IsNullOrEmpty(x)));
        _ = kick;
        var k = MtKicker(yearFirst.ToUpperInvariant()); k.TextWrapping = TextWrapping.Wrap;
        if (yearFirst.Length > 0) TvVsSideBody.Children.Add(k);
        var title = new TextBlock { Text = vn.Title, FontSize = 46, LineHeight = 54, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 3 * 54 + 2, TextTrimming = TextTrimming.WordEllipsis, Margin = new Thickness(0, 10, 0, 0) };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        Controls.TitleFit.SetLines(title, 3); Controls.TitleFit.SetMinFontSize(title, 32);
        TvVsSideBody.Children.Add(title);
        string ctx = c.Hit.Edition is { } ed ? $"Edition of {c.Hit.Vn.AltTitle}{(ed.SteamAppId is int sa ? $" · Steam {sa}" : "")}" : AltLine(vn.AltTitle, vn.Title);
        if (ctx.Length > 0) { var ct = MtText(ctx, 22, "T_FFEADFD9"); ct.Margin = new Thickness(0, 6, 0, 0); TvVsSideBody.Children.Add(ct); }
        TvVsSideBody.Children.Add(MtRule(new Thickness(0, 22, 0, 0)));
        // facts: rating with votes, length, languages (the shared Details builder; two rows in the narrow panel)
        var facts = DetailsFacts.Build(vn.Rating, vn.VoteCount, vn.LengthMinutes, vn.LengthVotes, vn.LengthCategory, vn.Languages);
        var g1 = new Grid { Margin = new Thickness(0, 20, 0, 0) }; V5FillFacts(g1, facts.Where(f => f.Label != "Languages").ToList());
        var g2 = new Grid { Margin = new Thickness(0, 18, 0, 0) }; V5FillFacts(g2, facts.Where(f => f.Label == "Languages").ToList());
        TvVsSideBody.Children.Add(g1); TvVsSideBody.Children.Add(g2);
        if (facts.Count == 0) { var none = MtText("VNDB has no rating, length or languages for this title yet.", 20, "T_FFEADFD9"); none.Margin = new Thickness(0, 18, 0, 0); TvVsSideBody.Children.Add(none); }
        TvVsSideBody.Children.Add(MtRule(new Thickness(0, 22, 0, 0)));
        // Read description: only once VNDB's work has one (fetched for the focused card; cached per session)
        var (readRow, readBtn, readGlyph) = V5ReadMoreRow("vsread", () => OpenVsDescription());
        ((TextBlock)((StackPanel)readBtn.Content).Children[1]).Text = "Read description";
        AutomationProperties.SetName(readBtn, "Read description"); AutomationProperties.SetHelpText(readBtn, "Read description");
        readGlyph.Content = null; readRow.Margin = new Thickness(-12, 14, 0, 0);
        _vsReadBtn = readBtn;
        TvVsSideBody.Children.Add(readRow);
        if (!_ddVn.TryGetValue(id, out var task) || task.IsFaulted) _ddVn[id] = task = FetchDdVn(id);
        var shown = c;
        task.ContinueWith(t =>
        {
            if (!TvVsOpen || _vsSel < 0 || _vsSel >= _vsCards.Count || !ReferenceEquals(_vsCards[_vsSel], shown) || !ReferenceEquals(_vsReadBtn, readBtn)) return; // another card by now
            bool has = t.IsCompletedSuccessfully && t.Result is { } w && Core.Vndb.VndbText.Clean(w.Description).Length > 0;
            readRow.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            QueueTvHints();
        }, TaskScheduler.FromCurrentSynchronizationContext());
        // the state and the primary action
        var saved = Wishlist.Get(id);
        bool lib = OwnsFullEdition(id);
        if (saved is not null || lib)
        {
            string state = lib ? "In your Library" + (saved is not null ? " · also in Want to read" : "") : saved!.Edition is { } se ? $"Saved as {se.Title}" : $"Saved{(c.Hit.Edition is not null ? $" as {saved.Title}" : "")}";
            var st = MtText("  " + state, 21, "AccentHoverBrush", FontWeights.SemiBold); st.Margin = new Thickness(2, 10, 0, 0);
            TvVsSideBody.Children.Add(st);
        }
        string pLabel = lib ? "Open in Library" : saved is not null ? "Remove from Want to read" : "Add to Want to read";
        _vsPrimaryBtn = new Button { Style = (Style)FindResource(saved is not null && !lib ? "TvButton" : "TvAccentButton"), Tag = "vsprimary", Height = 76, FontSize = 25, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 18, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new ContentControl { Focusable = false, Content = _tvPadPrompts ? PadGlyph("A", 0.9) : null, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = pLabel, VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_vsPrimaryBtn, $"{pLabel}: {vn.Title}"); AutomationProperties.SetHelpText(_vsPrimaryBtn, pLabel);
        int at = _vsCards.IndexOf(c);
        _vsPrimaryBtn.Click += (_, _) => VsPrimary(at, "panel");
        TvVsSideBody.Children.Add(_vsPrimaryBtn);
        if (saved is not null && !lib && c.Hit.Edition is { } he && saved.Edition?.ReleaseId != he.ReleaseId)
        {
            _vsEditionBtn = new Button { Style = (Style)FindResource("TvButton"), Tag = "vsedition", Height = 60, FontSize = 21, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 14, 0, 0), Content = "Keep this edition instead" };
            AutomationProperties.SetName(_vsEditionBtn, $"Keep {he.Title} as the saved edition"); AutomationProperties.SetHelpText(_vsEditionBtn, "Keep this edition");
            _vsEditionBtn.Click += (_, _) => VsKeepEdition(at);
            TvVsSideBody.Children.Add(_vsEditionBtn);
        }
        _vsDetailsBtn = new Button { Style = (Style)FindResource("TvPlainTarget"), Tag = "vsdetails", Height = 60, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Cursor = Cursors.Hand };
        var dt = MtText("Open details & screenshots", 22, "T_FFF8F1EC"); dt.TextWrapping = TextWrapping.NoWrap;
        _vsDetailsBtn.Content = new Border { Padding = new Thickness(18, 8, 18, 8), CornerRadius = new CornerRadius(12), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new ContentControl { Focusable = false, Content = _tvPadPrompts ? PadGlyph("X", 0.8) : null, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }, dt } } };
        _vsDetailsBtn.Style = (Style)FindResource("TvQuietButton");
        _vsDetailsBtn.BorderBrush = Brushes.Transparent;
        AutomationProperties.SetName(_vsDetailsBtn, "Open details and screenshots"); AutomationProperties.SetHelpText(_vsDetailsBtn, "Details");
        _vsDetailsBtn.Click += (_, _) => OpenVsDetails(at);
        TvVsSideBody.Children.Add(_vsDetailsBtn);
    }

    private void FocusVsPanelPrimary() { if (_vsSel >= 0 && _vsSel < _vsCards.Count) { ShowVsPanelNow(); if (_vsPrimaryBtn is { } p) PadNavigator.SetFocus(p); } }
    private void ShowVsPanelNow() { _vsPanelTimer?.Stop(); if (_vsSel >= 0 && _vsSel < _vsCards.Count && (_vsPrimaryBtn is null || !TvVsSide.IsVisible)) ShowVsPanel(_vsCards[_vsSel]); }

    /// <summary>The description in the panel (Up / Down scroll); B or Y back to Read description.</summary>
    private void OpenVsDescription()
    {
        if (_vsSel < 0 || _vsSel >= _vsCards.Count) return;
        var c = _vsCards[_vsSel];
        if (!_ddVn.TryGetValue(c.Row.Result.Vn.Id, out var t) || !t.IsCompletedSuccessfully || t.Result is not { } vn) return;
        string text = Core.Vndb.VndbText.Clean(vn.Description);
        if (text.Length == 0) return;
        _vsDescOpener = _vsReadBtn;
        _vsDescOpen = true;
        TvVsSideBody.Children.Clear();
        var h = MtText(c.Row.Result.Vn.Title, 30, "T_FFF8F1EC", FontWeights.SemiBold, "SerifHeadingFont");
        TvVsSideBody.Children.Add(h);
        var body = MtText(text, 22, "T_FFF8F1EC"); body.LineHeight = 34; body.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; body.VerticalAlignment = VerticalAlignment.Top;
        var stop = new Button { Style = (Style)FindResource("TvPlainTarget"), Tag = "vsdesc", Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(stop, "Description");
        var sv = new ScrollViewer { Content = stop, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, MaxHeight = Math.Max(300, TvVsScroll.ActualHeight - 140), Margin = new Thickness(0, 18, 0, 0) };
        TvVsSideBody.Children.Add(sv);
        PadNavigator.SetFocus(stop);
        Cue(UiCue.Confirm, "description");
        Log.Info($"TV Search VNDB: description of {vn.Id} ({text.Length} characters)");
        QueueTvHints();
    }

    private void CloseVsDescription()
    {
        if (!_vsDescOpen) return;
        _vsDescOpen = false;
        if (_vsSel >= 0 && _vsSel < _vsCards.Count) ShowVsPanel(_vsCards[_vsSel]);
        Dispatcher.BeginInvoke(() => { if (_vsReadBtn is { IsVisible: true } r) PadNavigator.SetFocus(r); else if (_vsPrimaryBtn is { } p) PadNavigator.SetFocus(p); QueueTvHints(); }, DispatcherPriority.Loaded);
        Cue(UiCue.Back, "description closed");
    }

    // ===================================================================================================================== actions

    /// <summary>The primary action: Add to Want to read (the chosen edition kept), Open in Library, or Remove (after confirmation).</summary>
    private void VsPrimary(int i, string how)
    {
        if (i < 0 || i >= _vsCards.Count) return;
        var c = _vsCards[i];
        var vn = c.Hit.Edition is not null ? c.Hit.Vn with { Title = c.Hit.Vn.AltTitle ?? c.Hit.Vn.Title, AltTitle = null } : c.Hit.Vn; // the work's own title is saved
        string id = vn.Id;
        var anchor = PadNavigator.FocusOf(this) as FrameworkElement ?? c.Btn;
        if (OwnsFullEdition(id))
        {
            var e = LibraryEditionsOf(id).FirstOrDefault(x => !x.Model.IsDemo);
            Log.Info($"TV Search VNDB: Open in Library {id} → '{e?.Title}' ({how})");
            CloseVs("Open in Library");
            TvSwitch(LibraryPage.Library, "Search VNDB › Open in Library");
            if (e is not null) Dispatcher.BeginInvoke(() => { _vm.Selected = e; FocusTvGame(e, "cover"); QueueTvHints(); }, DispatcherPriority.Loaded);
            return;
        }
        if (Wishlist.Contains(id))
        {
            var title = Wishlist.Get(id)?.Title ?? vn.Title;
            OpenTvSheet($"Remove “{title}”?", "It leaves Want to read (kept 30 days in Recently removed).", new List<SheetRow>
            {
                new(null, false, "Remove from Want to read", false, $"Remove {title} from Want to read", () =>
                {
                    Wishlist.Remove(id, "Search VNDB");
                    AfterVsSaveChange(i, $"removed {id} '{title}'");
                }) { Glyph = "", Primary = true, Key = "remove" },
                new(null, false, "Keep it", false, "Keep it in Want to read", () => { }) { Glyph = "", Key = "keep" },
            }, anchor, "search vndb remove", focusKey: "keep", width: TvMenuWidth);
            return;
        }
        var item = WantToRead.FromDiscover(vn, "Found with Search VNDB") with { Edition = c.Hit.Edition };
        Wishlist.Save(item);
        _ = Wishlist.FetchAfterSaveAsync(WantToRead.NormalizeId(id) ?? id);
        if (c.Hit.Edition?.SteamAppId is int app) _wantSteamEdition[WantToRead.NormalizeId(id) ?? id] = app;
        AfterVsSaveChange(i, $"added {id} '{vn.Title}'{(c.Hit.Edition is { } ed ? $" as the edition '{ed.Title}' ({ed.ReleaseId}{(ed.SteamAppId is int sa ? $", Steam {sa}" : "")})" : "")}");
    }

    private void VsKeepEdition(int i)
    {
        var c = _vsCards[i];
        if (c.Hit.Edition is not { } ed || Wishlist.Get(c.Hit.Vn.Id) is not { } item) return;
        Wishlist.Save(item with { Edition = ed });
        if (ed.SteamAppId is int app) _wantSteamEdition[item.VnId] = app;
        AfterVsSaveChange(i, $"edition of {item.VnId} is now '{ed.Title}' ({ed.ReleaseId})");
    }

    /// <summary>After a save / remove: the badges, the panel and the saved count change in place (focus and results stay).</summary>
    private void AfterVsSaveChange(int i, string what)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string? keep = f?.Tag as string;
        for (int k = 0; k < _vsCards.Count; k++) if (string.Equals(_vsCards[k].Row.Result.Vn.Id, _vsCards[i].Row.Result.Vn.Id, StringComparison.OrdinalIgnoreCase)) UpdateVsCard(k);
        UpdateWishlistCount();
        Cue(UiCue.Confirm, "saved state");
        if (_vsSel == i) ShowVsPanel(_vsCards[i]);
        Dispatcher.BeginInvoke(() =>
        {
            FrameworkElement? target = keep switch { "vsprimary" or "vsedition" => _vsPrimaryBtn, "vscard" => _vsCards[i].Btn, _ => null };
            if (target is { IsVisible: true }) PadNavigator.SetFocus(target);
            else if (TvVsSide.IsKeyboardFocusWithin == false && PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) PadNavigator.SetFocus(_vsCards[i].Btn);
            QueueTvHints();
        }, DispatcherPriority.Loaded);
        _vm.SetStatus(what.StartsWith("added", StringComparison.Ordinal) ? "Saved to Want to read." : what.StartsWith("removed", StringComparison.Ordinal) ? "Removed from Want to read." : "Saved edition updated.");
        Log.Info($"TV Search VNDB: {what}; {Wishlist.Items().Count} saved");
    }

    /// <summary>v1.40 the Want to read page on one saved title (Added from phone).</summary>
    private void ShowSavedOnWant(string vnId, string how)
    {
        var id = WantToRead.NormalizeId(vnId);
        if (_tvPage != LibraryPage.WantToRead || DiscoverOpen) TvSwitch(LibraryPage.WantToRead, how);
        if (WantFiltering && !_wantCards.Any(c => c.VnId == id)) ClearWantSearch("the saved title isn't among the search results");
        ReloadWant(id, keepScroll: false);
        UpdateTvEmptyStates();
        var card = _wantCards.FirstOrDefault(c => c.VnId == id);
        Dispatcher.BeginInvoke(() => { FocusWantCard(card); QueueTvHints(); }, DispatcherPriority.Loaded);
        Cue(UiCue.Confirm, "open saved");
        Log.Info($"TV Want to read: {how} {id} → '{card?.Title}'");
    }

    private void OpenVsDetails(int at)
    {
        if (TvDdOpen || at < 0 || at >= _vsCards.Count) return;
        foreach (var c in _vsCards)
        {
            c.Row.IsSaved = Wishlist.Contains(c.Row.Result.Vn.Id);
            if (c.Hit.Edition?.SteamAppId is int app) _wantSteamEdition[c.Row.Result.Vn.Id] = app; // the edition's store identity in Details
        }
        _ddFromVs = true;
        _ddStandalone = false;
        _ddTrail.Clear();
        _ddList = _vsCards.Select(c => c.Row).ToList();
        _ddIndex = at;
        _ddOrder = Enumerable.Range(0, _ddList.Count).ToList();
        _ddWant = false;
        OpenDdPage();
        Log.Info($"TV Search VNDB: Details of {_vsCards[at].Row.Result.Vn.Id} '{_vsCards[at].Row.Title}' ({at + 1} of {_ddList.Count})");
    }

    /// <summary>B in Details opened from a result: back on the result shown last (LB / RB may have moved), states refreshed; query, sort,
    /// filters and scroll are as they were (the grid was never rebuilt).</summary>
    private void CloseVsDetails(Views.DiscoverRow? shown, string how)
    {
        _ddFromVs = false;
        _ddArtVer++; TvDdSingleImg.Source = TvDdSingleSoft.Source = null;
        for (int i = 0; i < _vsCards.Count; i++) UpdateVsCard(i);
        int at = shown is null ? Math.Max(0, _vsSel) : Math.Max(0, _vsCards.FindIndex(c => ReferenceEquals(c.Row, shown)));
        Dispatcher.BeginInvoke(() => { FocusVsRow(at, action: false); if (at >= 0 && at < _vsCards.Count) { _vsSel = at; ShowVsPanel(_vsCards[at]); } QueueTvHints(); }, DispatcherPriority.Loaded);
        Log.Info($"TV Search VNDB: Details closed ({how}) → result {at + 1} '{shown?.Title}'; scroll {TvVsScroll.VerticalOffset:0}");
    }

    // ===================================================================================================================== input

    private List<Button> VsChipButtons() => TvVsChips.Children.OfType<Button>().ToList();
    private List<Button> VsRecentButtons() => TvVsEmpty.Children.OfType<WrapPanel>().SelectMany(w => w.Children.OfType<Button>()).ToList();
    private List<Button> VsSideButtons() => new[] { _vsReadBtn, _vsPrimaryBtn, _vsEditionBtn, _vsDetailsBtn }.Where(b => b is { IsVisible: true }).Select(b => b!).ToList();

    private void VsFocus(FrameworkElement? f) { if (f is null) return; PadNavigator.SetFocus(f); OnTvFocus(f); QueueTvHints(); }

    private void HandleTvVsPad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inPage = f is not null && TvVsPage.IsAncestorOf(f) && f.IsVisible;
        if (!inPage) { VsFocus(TvVsBox); return; }
        string tag = f!.Tag as string ?? "";
        var chips = VsChipButtons(); var recent = VsRecentButtons(); var side = VsSideButtons();
        int ci = tag == "vscard" ? _vsCards.FindIndex(c => ReferenceEquals(c.Btn, f)) : -1;
        bool inSide = TvVsSide.IsAncestorOf(f);
        if (_vsDescOpen)
        {
            switch (cmd)
            {
                case NavCommand.Back or NavCommand.Details: CloseVsDescription(); break;
                case NavCommand.Up or NavCommand.Down when f.Parent is ScrollViewer sv: sv.ScrollToVerticalOffset(sv.VerticalOffset + (cmd == NavCommand.Down ? 120 : -120)); break;
            }
            QueueTvHints();
            return;
        }
        switch (cmd)
        {
            case NavCommand.Back: CloseVs("B"); return;
            case NavCommand.Details when inSide: if (_vsReadBtn is { IsVisible: true }) OpenVsDescription(); return; // Y in the panel: the description (only when there is one)
            case NavCommand.Details: VsFocus(TvVsBox); OpenOsk(TvVsBox, "Y on Search VNDB"); return;
            case NavCommand.Menu when ci >= 0: OpenVsDetails(ci); return;
            case NavCommand.Menu when inSide && _vsSel >= 0: OpenVsDetails(_vsSel); return;
            case NavCommand.PrevTab or NavCommand.NextTab:
            {
                // LB / RB move focus along the sort / filter row (A switches the one focused)
                int k = chips.IndexOf(f as Button ?? new Button());
                if (k < 0) { VsFocus(chips.FirstOrDefault(c => AutomationProperties.GetItemStatus(c) == "on" && c.Tag as string == "vssort") ?? chips.FirstOrDefault()); return; }
                int to = Math.Clamp(k + (cmd == NavCommand.NextTab ? 1 : -1), 0, chips.Count - 1);
                VsFocus(chips[to]);
                return;
            }
            case NavCommand.Accept:
                if (f is TextBox box) { OpenOsk(box, "A on Search VNDB"); return; }
                if (ci >= 0) { VsPrimary(ci, "A"); return; }
                PadNavigator.Activate(f);
                return;
        }
        // movement
        if (ReferenceEquals(f, TvVsBox))
        {
            if (cmd == NavCommand.Down) VsFocus(chips.FirstOrDefault());
            else if (cmd == NavCommand.Right && _vsCards.Count > 0) FocusVsPanelPrimary();
            return;
        }
        if (tag is "vssort" or "vsfilter")
        {
            int k = chips.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: VsFocus(chips[k - 1]); break;
                case NavCommand.Right when k < chips.Count - 1: VsFocus(chips[k + 1]); break;
                case NavCommand.Up: VsFocus(TvVsBox); break;
                case NavCommand.Down: VsFocus((FrameworkElement?)(TvVsRetry.IsVisible ? TvVsRetry : null) ?? recent.FirstOrDefault() ?? (FrameworkElement?)_vsCards.FirstOrDefault()?.Btn); break;
            }
            return;
        }
        if (tag == "vsrecent")
        {
            int k = recent.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: VsFocus(recent[k - 1]); break;
                case NavCommand.Right when k < recent.Count - 1: VsFocus(recent[k + 1]); break;
                case NavCommand.Up: VsFocus(chips.FirstOrDefault()); break;
                case NavCommand.Down: VsFocus(_vsCards.FirstOrDefault()?.Btn); break;
            }
            return;
        }
        if (ReferenceEquals(f, TvVsRetry))
        {
            if (cmd == NavCommand.Up) VsFocus(chips.FirstOrDefault());
            return;
        }
        if (ci >= 0)
        {
            int n = _vsCards.Count, col = ci % _vsCols;
            switch (cmd)
            {
                case NavCommand.Left when col > 0: VsFocus(_vsCards[ci - 1].Btn); break;
                case NavCommand.Right when col < _vsCols - 1 && ci + 1 < n: VsFocus(_vsCards[ci + 1].Btn); break;
                case NavCommand.Right: FocusVsPanelPrimary(); break;
                case NavCommand.Up when ci >= _vsCols: VsFocus(_vsCards[ci - _vsCols].Btn); break;
                case NavCommand.Up: VsFocus((FrameworkElement?)recent.LastOrDefault() ?? chips.FirstOrDefault(c => AutomationProperties.GetItemStatus(c) == "on" && c.Tag as string == "vssort")); break;
                case NavCommand.Down when ci + _vsCols < n: VsFocus(_vsCards[ci + _vsCols].Btn); break;
                case NavCommand.Down when ci / _vsCols < (n - 1) / _vsCols: VsFocus(_vsCards[n - 1].Btn); break;
            }
            return;
        }
        if (inSide)
        {
            int k = side.IndexOf(f as Button ?? new Button());
            switch (cmd)
            {
                case NavCommand.Up when k > 0: VsFocus(side[k - 1]); break;
                case NavCommand.Up: VsFocus(TvVsBox); break;
                case NavCommand.Down when k >= 0 && k < side.Count - 1: VsFocus(side[k + 1]); break;
                case NavCommand.Left: FocusVsRow(Math.Max(0, _vsSel), action: false); break;
            }
        }
    }

    /// <summary>The physical keyboard in the field: Enter searches now, Down → results, Esc closes.</summary>
    private bool VsBoxKey(Key key)
    {
        switch (key)
        {
            case Key.Enter: RunVsSearchNow("Enter"); return true;
            case Key.Down: HandleTvVsPad(NavCommand.Down); return true;
            case Key.Escape: CloseVs("Esc"); return true;
            default: return false;
        }
    }

    private IEnumerable<(string Pad, string Key, string Text, Action Run)> TvVsHints(FrameworkElement? f)
    {
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        string tag = f?.Tag as string ?? "";
        bool inSide = f is not null && TvVsSide.IsAncestorOf(f);
        if (_vsDescOpen) { yield return ("RS", "↑/↓", "Scroll", () => { }); yield return ("B", "Esc", "Close description", Cmd(NavCommand.Back)); yield break; }
        int ci = tag == "vscard" ? _vsCards.FindIndex(c => ReferenceEquals(c.Btn, f)) : -1;
        if (f is TextBox) yield return ("A", "", "Keyboard", Cmd(NavCommand.Accept));
        else if (ci >= 0) yield return ("A", "Enter", OwnsFullEdition(_vsCards[ci].Row.Result.Vn.Id) ? "Open in Library" : Wishlist.Contains(_vsCards[ci].Row.Result.Vn.Id) ? "Remove" : "Add", Cmd(NavCommand.Accept));
        else if (tag is "vssort") yield return ("A", "Enter", "Sort", Cmd(NavCommand.Accept));
        else if (tag is "vsfilter") yield return ("A", "Enter", AutomationProperties.GetItemStatus(f!) == "on" ? "Filter off" : "Filter on", Cmd(NavCommand.Accept));
        else if (tag == "vsrecent") yield return ("A", "Enter", "Search", Cmd(NavCommand.Accept));
        else if (f is Button b && inSide) yield return ("A", "Enter", AutomationProperties.GetHelpText(b) is { Length: > 0 } h ? h : AutomationProperties.GetName(b), Cmd(NavCommand.Accept));
        else if (ReferenceEquals(f, TvVsRetry)) yield return ("A", "Enter", "Try again", Cmd(NavCommand.Accept));
        if (ci >= 0 || inSide && _vsSel >= 0) yield return ("X", "", "Details", Cmd(NavCommand.Menu));
        if (inSide && _vsReadBtn is { IsVisible: true }) yield return ("Y", "", "Read description", Cmd(NavCommand.Details));
        else if (!inSide) yield return ("Y", "", "Keyboard", Cmd(NavCommand.Details));
        if (f is TextBox && !_tvPadPrompts) yield return ("", "Enter", "Search", () => RunVsSearchNow("footer"));
        yield return ("LB", "", "", Cmd(NavCommand.PrevTab)); yield return ("RB", "", "Sort & filters", Cmd(NavCommand.NextTab));
        yield return ("B", "Esc", "Back", Cmd(NavCommand.Back));
    }
}
