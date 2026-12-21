using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Steam;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.62 Trailer &amp; news for every title with a confirmed Steam edition, in both libraries and wherever Details opens: Library
/// Details, Want to read / Discover Details and Game Details (Library, Want to play, catalog results).
/// <list type="bullet">
/// <item><b>Why it was only on Sakura no Uta's demo</b>: 1.58.1–1.61.3 asked the store only for an entry VNDB had left a gap in
/// (<see cref="EntryViewModel.WantsStore"/>: no description, no screenshots or no VNDB data), and only Library Details had the button.
/// A VNDB title with its own text and screenshots, every Want to read title and every Game Shelf game never asked.</item>
/// <item><b>Which app</b>: the exact Steam edition only. A library card: its own AppID (a demo's full game from Steam's appinfo).
/// A saved VNDB title: the Steam AppIDs VNDB's releases link (official, not patches) and any library edition of it; one is used
/// as it is, several are offered as editions to choose (full game, demo) and the choice is kept for the session. A game: its card's
/// AppID, else steam:&lt;id&gt; among its ids, else the catalog's Steam link. Never a similar title.</item>
/// <item><b>States</b>: asking (no entry point yet), a trailer and / or news (shown), Steam answered with neither (left out), and the
/// store couldn't be reached (the entry point stays and the page says so with Try again; never "no trailer").</item>
/// <item>The store answer is the existing per-app cache (<c>cache\steam-store</c>, a week; a day while the game is coming) and its
/// reader; requests for the same app share one task; an answer for a title that is no longer shown only fills the cache.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>The Steam edition Trailer &amp; news is about. <paramref name="FullAppId"/>: a demo's full game, when known.</summary>
    internal sealed record SteamMediaSubject(string Title, int AppId, int? FullAppId, string Where);

    private readonly Dictionary<int, (SteamStoreInfo? Info, bool Failed)> _steamMedia = new();
    private readonly Dictionary<int, Task> _steamMediaLoads = new();
    /// <summary>A saved VNDB title's chosen Steam edition (several linked): VNDB id → AppID, for this session.</summary>
    private readonly Dictionary<string, int> _wantSteamEdition = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What is known now: this session's answer, else the cache (any age), else nothing.</summary>
    private (SteamStoreInfo? Info, bool Failed) MediaFor(SteamMediaSubject subj)
    {
        if (_steamMedia.TryGetValue(subj.AppId, out var m)) return m;
        var c = S.SteamStore.Cached(subj.AppId);
        return (c is { Version: >= SteamStoreInfo.CurrentVersion } ? c : c is { HasMedia: true } ? c : null, false);
    }

    /// <summary>The entry point's label for what is known, or null when it is left out (still asking, or confirmed empty).</summary>
    private static string? SteamMediaLabel(SteamStoreInfo? s, bool failed) =>
        s is null ? (failed ? "Trailer & news" : null)
        : s.Trailer is not null && s.News.Count > 0 ? "Trailer & news"
        : s.Trailer is not null ? (s.NewsFailed ? "Trailer & news" : "Trailer")
        : s.News.Count > 0 ? "Steam news"
        : s.NewsFailed || failed ? "Trailer & news"
        : null;

    /// <summary>Asks the store (once per app at a time; cached answers that are fresh come back at once) and calls
    /// <paramref name="arrived"/> on the UI thread. The caller checks that its title is still the one shown.</summary>
    private void EnsureSteamMedia(SteamMediaSubject subj, Action arrived, bool force = false)
    {
        int app = subj.AppId;
        if (!force && _steamMediaLoads.TryGetValue(app, out var running)) { running.ContinueWith(_ => Dispatcher.BeginInvoke(arrived), TaskScheduler.Default); return; }
        if (!force && _steamMedia.TryGetValue(app, out var known) && known.Info is { } ki && !known.Failed && SteamStoreReader.Fresh(ki, DateTime.UtcNow)) { arrived(); return; }
        var reader = S.SteamStore;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var task = Task.Run(() => reader.GetWithStateAsync(app, subj.FullAppId, force));
        _steamMediaLoads[app] = task;
        task.ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _steamMediaLoads.Remove(app);
            var (info, failed) = t.IsCompletedSuccessfully ? t.Result : (null, true);
            var had = _steamMedia.TryGetValue(app, out var h) ? h.Info : null;
            _steamMedia[app] = (info ?? had, failed);
            Log.Info($"Steam media: AppID {app} for '{subj.Title}' ({subj.Where}) {(failed ? (info ?? had) is null ? "unavailable (request failed, nothing cached)" : "request failed; the cached answer is kept" : $"trailer {(info?.Trailer is null ? "none" : info.Trailer.FromFullGame ? "from the full game" : "own")}, {info?.News.Count ?? 0} news{(info?.NewsFromBase == true ? " from the full game" : "")}{(info?.NewsFailed == true ? " (news failed)" : "")}")} in {sw.ElapsedMilliseconds} ms");
            arrived();
        }), TaskScheduler.Default);
    }

    private void RetrySteamMedia(SteamMediaSubject subj, FrameworkElement anchor)
    {
        Log.Info($"Steam media: Try again for AppID {subj.AppId} ('{subj.Title}')");
        _mStatus!.Text = "";
        EnsureSteamMedia(subj, () =>
        {
            if (!MediaOpen || _mediaKind != "hub" || _hubFrom is not { } hf || hf.Subj.AppId != subj.AppId) return; // the page moved on
            OpenStoreHub(subj, anchor, null);
        }, force: true);
    }

    // ---------- Library Details ----------

    private SteamMediaSubject? LibrarySubject(EntryViewModel vm) =>
        vm.StoreAppId is int app ? new SteamMediaSubject(vm.Title, app, vm.Model.Demo?.FullSteamAppId, GamesActive ? "Game Shelf" : "VN Library") : null;

    /// <summary>Details opened (or stepped) on <paramref name="vm"/>: ask for its media; the button follows the answer while it is shown.</summary>
    private void RequestDetailsSteamMedia(EntryViewModel vm)
    {
        if (LibrarySubject(vm) is not { } subj) return;
        EnsureSteamMedia(subj, () => { if (TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, vm)) UpdateTvDetailsSteam(vm); });
    }

    // ---------- Want to read / Discover Details ----------

    /// <summary>The Steam editions a VNDB title is linked to: library editions of it with an AppID (exact), then the AppIDs VNDB's own
    /// releases link (official, not patches), demos marked. Distinct by AppID.</summary>
    private List<(int App, string Label, bool Demo)> VnSteamEditions(string vnId)
    {
        var list = new List<(int App, string Label, bool Demo)>();
        foreach (var e in LibraryEditionsOf(vnId))
            if (e.Model.SteamAppId is int a && a > 0 && list.All(x => x.App != a)) list.Add((a, e.Title, e.Model.IsDemo));
        if (Wishlist.Get(vnId) is { } item)
            foreach (var r in item.Releases.Where(r => r.Official && !r.Patch))
                foreach (var a in r.SteamAppIds)
                    if (a > 0 && list.All(x => x.App != a)) list.Add((a, r.Title, r.LikelyTrial));
        return list;
    }

    /// <summary>v1.62 a demo edition's full game for missing trailer / news: the title's one non-demo Steam edition (VNDB links both to
    /// the same work, so it is verified, not guessed); null for a full game, or when there are none or several full editions.</summary>
    internal static int? DemoFullOf(List<(int App, string Label, bool Demo)> eds, int app)
    {
        if (eds.FirstOrDefault(x => x.App == app) is not { Demo: true }) return null;
        var full = eds.Where(x => !x.Demo).Select(x => x.App).Distinct().ToList();
        return full.Count == 1 ? full[0] : null;
    }

    private Button? _ddMediaBtn;
    private int _ddMediaVer;

    /// <summary>Called after the Details actions are built: Trailer &amp; news for the title shown, when it has a confirmed Steam edition.</summary>
    private void SyncDdSteamMedia(Views.DiscoverRow r)
    {
        string id = r.Result.Vn.Id;
        int ver = ++_ddMediaVer;
        var eds = VnSteamEditions(id);
        if (eds.Count == 0) { Log.Info($"Steam media: {id} '{r.Title}' has no confirmed Steam edition (VNDB only); no Trailer & news"); return; }
        var b = new Button { Style = (Style)FindResource("TvButton"), Tag = "ddmedia", Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12), VerticalContentAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var vndbBtn = TvDdActions.Children.OfType<Button>().FirstOrDefault(x => x.Tag as string is "ddvndb" or "ddmanage");
        if (vndbBtn is not null) TvDdActions.Children.Insert(TvDdActions.Children.IndexOf(vndbBtn), b); else TvDdActions.Children.Add(b);
        _ddMediaBtn = b;
        if (eds.Count > 1 && !_wantSteamEdition.ContainsKey(id))
        {
            // several Steam editions (full game, demo, another release): the user picks the edition; nothing is guessed
            b.Content = "Trailer & news…"; b.Visibility = Visibility.Visible;
            AutomationProperties.SetName(b, "Trailer and news: choose the Steam edition");
            AutomationProperties.SetHelpText(b, $"{eds.Count} Steam editions are linked to this title");
            b.Click += (_, _) => ChooseVnSteamEdition(r, eds, b);
            Log.Info($"Steam media: {id} '{r.Title}' has {eds.Count} Steam editions ({string.Join(", ", eds.Select(e => $"{e.App}{(e.Demo ? " demo" : "")}"))}); the edition is chosen on open");
            return;
        }
        int app = eds.Count == 1 ? eds[0].App : _wantSteamEdition[id];
        var ed = eds.FirstOrDefault(e => e.App == app);
        var subj = new SteamMediaSubject(r.Title, app, DemoFullOf(eds, app), _ddWant ? "Want to read" : "Discover");
        void Sync()
        {
            if (ver != _ddMediaVer || !TvDdOpen || !ReferenceEquals(_ddMediaBtn, b)) return; // another title by now
            var (s, failed) = MediaFor(subj);
            var label = SteamMediaLabel(s, failed);
            // v1.80 a label that arrives after the row's fit: the row is fitted again (one line); one the fit moved into More stays there
            bool inMore = _v6DdHidden.Contains(b);
            bool was = b.Visibility == Visibility.Visible;
            b.Content = label ?? ""; b.Visibility = label is null || inMore ? Visibility.Collapsed : Visibility.Visible;
            if (label is not null && !inMore && !was) V6QueueDdFit();
            AutomationProperties.SetName(b, $"{label ?? "Trailer and news"}{(eds.Count > 1 ? $" ({ed.Label})" : "")} · Steam AppID {app}");
            if (label is not null) Log.Info($"Steam media: Want/Discover Details entry point '{label}' for {id} '{r.Title}' (AppID {app})");
            AutomationProperties.SetHelpText(b, failed && s is null ? "Steam couldn't be reached" : $"Steam AppID {app}");
        }
        b.Click += (_, _) => OpenStoreHub(subj, b, null);
        Sync();
        EnsureSteamMedia(subj, Sync);
    }

    private void ChooseVnSteamEdition(Views.DiscoverRow r, List<(int App, string Label, bool Demo)> eds, Button anchor)
    {
        string id = r.Result.Vn.Id;
        var rows = eds.OrderBy(e => e.Demo).Select(e => new SheetRow(null, false, e.Label, false, $"{e.Label}, Steam AppID {e.App}", () =>
        {
            _wantSteamEdition[id] = e.App;
            Log.Info($"Steam media: {id} edition chosen: AppID {e.App} '{e.Label}'{(e.Demo ? " (demo)" : "")}");
            int? full = DemoFullOf(eds, e.App);
            OpenStoreHub(new SteamMediaSubject(r.Title, e.App, full, _ddWant ? "Want to read" : "Discover"), anchor, null);
            EnsureSteamMedia(new SteamMediaSubject(r.Title, e.App, full, "edition chosen"), () =>
            {
                if (MediaOpen && _mediaKind == "hub" && _hubFrom is { } hf && hf.Subj.AppId == e.App) OpenStoreHub(hf.Subj, anchor, null);
            });
        }) { Key = $"ed{e.App}", Glyph = "\uE714", Note = $"{(e.Demo ? "Demo" : "Full game")} · AppID {e.App}" }).ToList();
        OpenTvSheet("Which Steam edition?", $"{r.Title} · {eds.Count} editions on Steam", rows, anchor, "steam edition", width: Math.Clamp(TvLayoutWidth() - 400, 600, 900));
    }

    // ---------- Game Details ----------

    private Button? _gdMediaBtn;

    /// <summary>The game's exact Steam AppID: its card's, else steam:&lt;id&gt; as its id or among its ids, else the catalog's Steam link.</summary>
    private int? GdSteamApp()
    {
        if (GdEntry() is { Model.SteamAppId: int a } && a > 0) return a;
        var id = GdId();
        if (id is not null && id.StartsWith("steam:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int b) && b > 0) return b;
        if (GdEntry() is { } e)
        {
            var ids = (FindMeta(e.Id)?.AlsoIds ?? []).Where(x => x.StartsWith("steam:", StringComparison.Ordinal)).Select(x => int.TryParse(x.AsSpan(6), out int v) ? v : 0).Where(v => v > 0).Distinct().ToList();
            if (ids.Count == 1) return ids[0];
        }
        return _gdInfo?.SteamAppId is int c && c > 0 ? c : null;
    }

    /// <summary>Called after the Game Details actions are built.</summary>
    private void SyncGdSteamMedia()
    {
        if (_gdActions is null) return;
        if (GdSteamApp() is not int app) { _gdMediaBtn = null; return; }
        var subj = new SteamMediaSubject(GdTitle(), app, null, "Game Details");
        var b = GsBarButton("Trailer & news", "\uE714", "gda-steammedia", () => OpenStoreHub(subj, _gdMediaBtn ?? (FrameworkElement)_gdActions, null), false);
        b.Margin = new Thickness(0, 0, 16, 14); b.Height = 66; b.FontSize = 23; b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Visibility = Visibility.Collapsed;
        var more = _gdActions.Children.OfType<Button>().FirstOrDefault(x => x.Tag as string == "gda-more");
        if (more is not null) _gdActions.Children.Insert(_gdActions.Children.IndexOf(more), b); else _gdActions.Children.Add(b);
        _gdMediaBtn = b;
        int ver = _gdVer;
        void Sync()
        {
            if (!GsDetailsOpen || ver != _gdVer || !ReferenceEquals(_gdMediaBtn, b)) return;
            var (s, failed) = MediaFor(subj);
            var label = SteamMediaLabel(s, failed);
            b.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
            if (label is not null) SetGsBarButtonText(b, label);
            AutomationProperties.SetName(b, $"{label ?? "Trailer and news"} · Steam AppID {app}");
            if (label is not null) Log.Info($"Steam media: Game Details entry point '{label}' for '{subj.Title}' (AppID {app})");
        }
        Sync();
        EnsureSteamMedia(subj, Sync);
    }

    /// <summary>A Game Details bar button's label (its icon kept).</summary>
    private static void SetGsBarButtonText(Button b, string text)
    {
        if (b.Content is Panel p && p.Children.OfType<TextBlock>().LastOrDefault() is { } tb) tb.Text = text;
        else if (b.Content is string) b.Content = text;
    }
}
