using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Steam;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.64 a Steam game that isn't saved anywhere, previewed inside the launcher on the Discover / Details page (a news card for a game you
/// don't have, a Series part on Steam that isn't in your library): the store's name, the cover (Steam's library capsule), developer and
/// release, the short description and the store's screenshots, with one save action — Save to Want to read when VNDB links this AppID to
/// exactly one work (a visual novel), else Save to Want to play — and a separate Open in Steam. Nothing is created until a save is pressed.
/// The row's id is "steam:&lt;AppID&gt;"; B runs the opener's return (back to the article or the Series shelf).
/// </summary>
public partial class MainWindow
{
    private int? DdSteamApp => DdRow?.Result.Vn.Id is { } s && s.StartsWith("steam:", StringComparison.Ordinal) && int.TryParse(s.AsSpan(6), out int a) ? a : null;
    private string _ddSteamCrumb = "STEAM  /  DETAILS";
    /// <summary>The VNDB work this AppID belongs to (Save to Want to read), null while unknown; "" when VNDB has none (Want to play).</summary>
    private (int App, string? VnId, DiscoverVn? Vn)? _ddSteamVn;
    private SteamStoreInfo? _ddSteamInfo;

    private void OpenSteamPreview(int app, string? title, string crumb, Action back, string how, System.Windows.Media.ImageSource? cover = null)
    {
        var vn = new DiscoverVn($"steam:{app}", string.IsNullOrWhiteSpace(title) ? $"Steam app {app}" : title.Trim()) { ImageUrl = GameCatalog.SteamCover(app) };
        var row = new Views.DiscoverRow { Result = new DiscoverResult(vn, 0, "", false), IsSaved = false, Cover = cover }; // v1.83 a Series card's cover is shown from the first frame
        _ddSteamCrumb = crumb; _ddSteamVn = null; _ddSteamInfo = null;
        _ddStandalone = true; _ddReturn = back; _ddFromVs = false;
        _ddTrail.Clear();
        _ddList = [row]; _ddIndex = 0; _ddOrder = [0]; _ddWant = false;
        OpenDdPage();
        Dispatcher.BeginInvoke(FocusDdActions, DispatcherPriority.Loaded);
        Log.Info($"Steam preview: AppID {app} '{vn.Title}' inside the launcher ({how}); nothing saved");
        // the cover: Steam's own capsule (new apps keep it under a hashed folder: the store API names it), else the classic address
        _ = Task.Run(async () =>
        {
            string url = await S.Catalog.SteamAssetsAsync(app) is { Capsule: { } cap } ? cap : GameCatalog.SteamCover(app);
            return await RemoteImages.LoadAsync(url, 460) ?? (url != GameCatalog.SteamCover(app) ? await RemoteImages.LoadAsync(GameCatalog.SteamCover(app), 460) : null);
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } img) { row.Cover = img; if (TvDdOpen && ReferenceEquals(DdRow, row)) ShowDdSingleArt(row); }
            else Log.Info($"Steam preview: AppID {app} has no capsule picture{(row.Cover is not null ? " (the Series card's cover stays)" : " (the title card shows its name)")}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>ShowDd for a Steam row: the store page instead of VNDB (called after the common title / actions setup).</summary>
    private void ShowDdSteam(Views.DiscoverRow r, int app, int version)
    {
        TvDdCrumb.Text = _ddSteamCrumb;
        TvDdRailHead.Text = "Title";
        TvDdSynopsis.Text = "Getting the store page from Steam…";
        var store = S.SteamStore;
        Task.Run(async () => { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12)); try { return await store.GetAsync(app, null, ct: cts.Token); } catch (Exception ex) when (ex is OperationCanceledException or System.Net.Http.HttpRequestException) { return null; } })
            .ContinueWith(t =>
            {
                if (version != _ddVersion || !TvDdOpen || DdSteamApp != app) return;
                var info = t.IsCompletedSuccessfully ? t.Result : null;
                _ddSteamInfo = info;
                if (info is null)
                {
                    TvDdSynopsis.Text = "Steam can't be reached right now. The title, its cover and Open in Steam still work.";
                    ShowDdShots(r.Result.Vn.Id, [], version, vndbNote: "Couldn't load screenshots from Steam.");
                    BuildDdActions(r, null);
                    Log.Info($"Steam preview: AppID {app} store page unavailable");
                    return;
                }
                if (info.Name is { Length: > 0 } name && name != r.Title) TvDdTitle.Text = name;
                var facts = new[] { info.Developer, info.ComingSoon ? $"Coming {info.Released}" : info.Released is { Length: > 0 } rel ? $"Released {rel}" : null }.Where(x => !string.IsNullOrWhiteSpace(x));
                TvDdTags.Text = string.Join("  ·  ", facts);
                _ddSynFull = info.Description is { Length: > 0 } d ? d : "Steam has no description for this game.";
                TvDdSynopsis.Text = _ddSynFull;
                var shots = info.Shots.Select(s => new VndbImage(s.Url, s.Width, s.Height, 0, 0, s.Thumb)).ToList();
                ShowDdShots(r.Result.Vn.Id, shots, version, vndbNote: shots.Count == 0 ? "Steam has no screenshots for this game." : null);
                BuildDdActions(r, info.Description);
                Dispatcher.BeginInvoke(() => { if (version != _ddVersion) return; FitDdSynopsis(); BuildDdActions(r, info.Description); }, DispatcherPriority.Loaded);
                Log.Info($"Steam preview: AppID {app} '{info.Name}' — {info.Developer}, {info.Released}; {shots.Count} screenshot(s)");
            }, TaskScheduler.FromCurrentSynchronizationContext());
        // which Want list it belongs to: VNDB's own Steam links name the work (a visual novel), else it is a game
        if (_ddSteamVn?.App != app)
        {
            _ddSteamVn = (app, null, null);
            var vndb = S.Vndb;
            Task.Run(async () =>
            {
                try
                {
                    var rels = await vndb.ReleasesBySteamAppIdAsync(app);
                    var works = rels.Where(x => !x.Patch && x.Official && (x.SteamAppIds.Count == 0 || x.SteamAppIds.Contains(app))).SelectMany(x => x.Vns).Select(v => v.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (works.Count != 1) return (app, VnId: "", Vn: (DiscoverVn?)null);
                    var vn = await vndb.GetVnAsync(works[0]);
                    return (app, VnId: works[0], Vn: vn is null ? null : new DiscoverVn(vn.Id, vn.Title) { AltTitle = vn.AltTitle, Released = vn.Released, ImageUrl = vn.Image?.Url, ImageSexual = vn.Image?.Sexual ?? 0 });
                }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or VndbException or OperationCanceledException) { return (app, VnId: (string?)null, Vn: (DiscoverVn?)null); }
            }).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                _ddSteamVn = t.Result;
                Log.Info($"Steam preview: AppID {app} on VNDB → {(t.Result.VnId is null ? "VNDB not reachable" : t.Result.VnId.Length == 0 ? "no single work (a game: Want to play)" : $"{t.Result.VnId} (a visual novel: Want to read)")}");
                if (TvDdOpen && DdSteamApp == app && DdRow is { } now) BuildDdActions(now, _ddSynFull.Length > 0 ? _ddSynFull : null);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    /// <summary>The preview's actions: the one save that fits (or its saved state), Read more, Open in Steam.</summary>
    private void BuildDdSteamActions(Views.DiscoverRow r, int app, string? synopsis, string? keep)
    {
        void Add(string key, string text, string name, bool primary, Action run, bool enabled = true)
        {
            var b = new Button { Style = (Style)FindResource(primary ? "TvAccentButton" : "TvButton"), Tag = "dd" + key, Content = text, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12),
                VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = enabled };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            System.Windows.Automation.AutomationProperties.SetHelpText(b, text);
            b.Click += (_, _) => run();
            TvDdActions.Children.Add(b);
        }
        string title = _ddSteamInfo?.Name ?? r.Title;
        var vnState = _ddSteamVn is { } sv && sv.App == app ? sv : (app, (string?)null, (DiscoverVn?)null);
        if (vnState.Item2 is null && !GamesActive)
            // v1.65 enabled (not greyed out) while VNDB is asked which list it belongs to: a disabled first action can't take focus, so a
            // fresh preview's focus stayed on the one-card Title rail, where the first Right did nothing
            Add("save", "Save…", "Checking VNDB for this game", true, () => _vm.SetStatus("Checking VNDB for this game…"));
        else if (vnState.Item2 is { Length: > 0 } vnId && vnState.Item3 is { } dvn && !GamesActive)
        {
            bool saved = Wishlist.Contains(vnId);
            Add("save", saved ? "Saved in Want to read" : "Save to Want to read", saved ? $"{dvn.Title} is in Want to read" : $"Save {title} to Want to read", !saved, () =>
            {
                if (Wishlist.Contains(vnId)) return;
                Wishlist.SaveFound(dvn, "Steam preview");
                _ = FetchDdSavedAsync(vnId);
                UpdateWishlistCount();
                Log.Info($"Steam preview: AppID {app} saved to Want to read as {vnId} '{dvn.Title}'");
                _vm.SetStatus($"Saved “{dvn.Title}” to Want to read.");
                BuildDdActions(r, synopsis);
            });
        }
        else
        {
            string gid = $"steam:{app}";
            bool saved = GameWant(gid) is not null;
            Add("save", saved ? "Saved in Want to play" : "Save to Want to play", saved ? $"{title} is in Want to play" : $"Save {title} to Want to play", !saved, () =>
            {
                if (GameWant(gid) is not null) return;
                SaveWantGame(new GameHit(gid, title, null, "On Steam", GameCatalog.SteamCover(app), true), null, "Steam preview");
                Log.Info($"Steam preview: AppID {app} saved to Want to play");
                _vm.SetStatus($"Saved “{title}” to Want to play (Game Shelf).");
                BuildDdActions(r, synopsis);
            });
        }
        if (synopsis is { Length: > 0 } && _ddSynCut) Add("more", "Read more", "Read more of the description", false, () => SetDdSynopsis(true, "Read more"));
        Add("steamstore", "Open in Steam ↗", $"Open {title} in Steam (outside VN Library)", false, () => OpenSteamUrl($"https://store.steampowered.com/app/{app}/", "Steam preview"));
        RefocusDdAction(keep);
    }
}
