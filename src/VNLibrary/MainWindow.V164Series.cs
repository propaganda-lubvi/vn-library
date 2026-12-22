using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.64 Series for titles added through Steam (ef - the first tale.):
/// <list type="bullet">
/// <item><b>The VNDB link.</b> A Steam import never linked VNDB (Add from Steam, Quick Search, the picker), so a Steam edition had no work and
/// Details had no Series button. Now a VN Library Steam edition without a link is linked to its work when VNDB's own Steam links name
/// exactly one work for its AppID (official, not a patch) — new imports at once, existing ones when their Details open or shortly after
/// start. Only VNDB fields change (as Find on VNDB → Link the work itself); title, cover and everything else stay. Each edition is tried
/// once (cache\vndb-steam-autolink.json), so an edition you unlink stays unlinked; a demo is left alone.</item>
/// <item><b>Parts that are Steam releases.</b> VNDB has one work for ef (v88 "ef - a fairy tale of the two.") whose Steam releases are
/// partial: the first tale (1144300) and the latter tale (1145030). Work relations can't show that, so the shelf gets a "Series" row of
/// the work's partial, official, non-patch releases that have a Steam AppID — one part per AppID, in release order. A part whose AppID
/// is in the launcher opens that entry's own Details; one that isn't opens its Steam preview (nothing is added). B comes back to the
/// shelf on that part.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ---------- the VNDB link for Steam editions ----------

    private string AutoLinkCachePath => Path.Combine(S.Paths.Root, "cache", "vndb-steam-autolink.json");
    private Dictionary<string, string>? _autoLinkTried; // entry id → the work linked, or "" (VNDB named none or several)
    private readonly HashSet<Guid> _autoLinkRunning = new();

    private Dictionary<string, string> AutoLinkTried()
    {
        if (_autoLinkTried is not null) return _autoLinkTried;
        try { _autoLinkTried = File.Exists(AutoLinkCachePath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AutoLinkCachePath)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _autoLinkTried = new(); }
        return _autoLinkTried;
    }

    private void SaveAutoLinkTried()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(AutoLinkCachePath)!); File.WriteAllText(AutoLinkCachePath, JsonSerializer.Serialize(AutoLinkTried())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Series: auto-link cache not saved ({ex.GetType().Name})"); }
    }

    /// <summary>VN Library's editions (whichever shelf is shown).</summary>
    private IEnumerable<EntryViewModel> VnShelfCards => GamesActive ? _shelfVn : _vm.Entries.ToList();

    private bool AutoLinkCandidate(EntryViewModel vm) =>
        vm.Model.SteamAppId is int app && app > 0 && string.IsNullOrEmpty(vm.Model.VndbId) && !vm.Model.IsDemo
        && !AutoLinkTried().ContainsKey(vm.Id.ToString("N")) && VnShelfCards.Contains(vm) && DebugEnv("VNLIBRARY_DEBUG_NO_AUTOLINK") is not { Length: > 0 };

    /// <summary>Links a VN Library Steam edition to its VNDB work by VNDB's own Steam links (one work only). True when it linked.</summary>
    private async Task<bool> AutoLinkVndbAsync(EntryViewModel vm, string how)
    {
        if (!AutoLinkCandidate(vm) || !_autoLinkRunning.Add(vm.Id)) return false;
        int app = vm.Model.SteamAppId!.Value;
        try
        {
            var rels = await S.Vndb.ReleasesBySteamAppIdAsync(app);
            var works = rels.Where(r => !r.Patch && r.Official && (r.SteamAppIds.Count == 0 || r.SteamAppIds.Contains(app)) && !r.Vns.All(v => r.IsTrialOf(v.Id)))
                .SelectMany(r => r.Vns).Select(v => v.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (works.Count != 1)
            {
                AutoLinkTried()[vm.Id.ToString("N")] = ""; SaveAutoLinkTried();
                Log.Info($"Series: '{vm.Title}' (AppID {app}) not linked to VNDB automatically ({how}): VNDB's Steam links name {(works.Count == 0 ? "no work" : $"{works.Count} works [{string.Join(", ", works)}]")}");
                return false;
            }
            var vn = await S.Vndb.GetVnAsync(works[0]);
            if (vn is null || !string.IsNullOrEmpty(vm.Model.VndbId) || !VnShelfCards.Contains(vm)) return false; // gone or linked meanwhile
            var updated = vm.Model.Clone();
            VndbLink.Apply(updated, vm.Model, new VndbLinkResult(vn.Id, null, VndbMatcher.BuildDetails(vn, null, null, DateTime.UtcNow), null, ApplyTitle: false, ApplyCover: false), S.Store);
            vm.Update(updated);
            AutoLinkTried()[vm.Id.ToString("N")] = vn.Id; SaveAutoLinkTried();
            bool saved = GamesActive ? SaveBothShelves("VNDB link from Steam") : SaveLibrary();
            Log.Info($"Series: '{vm.Title}' (AppID {app}) linked to VNDB {vn.Id} '{vn.Title}' by VNDB's Steam release links ({how}); title and artwork unchanged; saved {saved}");
            if (!GamesActive) _vm.OnEntryChanged();
            if (TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, vm)) UpdateTvDetailsSeries(vm);
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or VndbException or OperationCanceledException or IOException)
        {
            Log.Info($"Series: '{vm.Title}' (AppID {app}) VNDB link not checked now ({ex.GetBaseException().Message}); tried again later");
            return false;
        }
        finally { _autoLinkRunning.Remove(vm.Id); }
    }

    /// <summary>After start: existing Steam editions without a VNDB link, one at a time, at idle.</summary>
    private void QueueAutoLinkExisting()
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher) { Interval = TimeSpan.FromSeconds(12) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            foreach (var vm in VnShelfCards.Where(AutoLinkCandidate).ToList()) await AutoLinkVndbAsync(vm, "existing Steam edition");
        };
        timer.Start();
    }

    // ---------- the Steam releases of a work as parts ----------

    private sealed record SteamPart(int App, string Title, string? Released);
    private readonly Dictionary<string, List<SteamPart>> _steamParts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _steamPartsAsked = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The AppID of the edition whose Details opened the shelf (its part is "Current").</summary>
    private int? _seriesFromApp;
    private EntryViewModel? _seriesUnderVm;

    private async Task<List<SteamPart>> SteamPartsAsync(string vnId)
    {
        if (_steamParts.TryGetValue(vnId, out var have)) return have;
        if (!_steamPartsAsked.Add(vnId)) return [];
        try
        {
            var rels = await S.Vndb.ReleasesForVnAsync(vnId);
            var owned = SteamOwned.LoadCached()?.Games.GroupBy(g => g.AppId).ToDictionary(g => g.Key, g => g.First().Name);
            var parts = rels.Where(r => r.Official && !r.Patch && r.RTypeFor(vnId) == "partial" && r.SteamAppIds.Count > 0)
                .GroupBy(r => r.SteamAppIds[0])
                .Select(g =>
                {
                    int app = g.Key;
                    string? released = g.Select(r => r.Released).Where(d => d is { Length: >= 4 }).OrderBy(d => d, StringComparer.Ordinal).FirstOrDefault();
                    string title = VnShelfCards.FirstOrDefault(v => v.Model.SteamAppId == app)?.Title
                        ?? (owned?.GetValueOrDefault(app) is { Length: > 0 } on ? on : g.Select(r => r.Title).OrderBy(t => t.Length).First());
                    return new SteamPart(app, title, released);
                })
                .OrderBy(p => p.Released ?? "9999", StringComparer.Ordinal).ThenBy(p => p.App).ToList();
            if (parts.Count < 2) parts = [];
            _steamParts[vnId] = parts;
            Log.Info($"Series: {vnId} Steam parts (partial releases with an AppID): {(parts.Count == 0 ? "none" : string.Join(" → ", parts.Select(p => $"{p.App} '{p.Title}' {p.Released}")))}");
            return parts;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or VndbException or OperationCanceledException)
        {
            _steamPartsAsked.Remove(vnId);
            Log.Info($"Series: {vnId} Steam parts not checked now ({ex.GetBaseException().Message})");
            return [];
        }
    }

    private bool HasSteamParts(string vnId) => _steamParts.TryGetValue(vnId, out var p) && p.Count >= 2;

    /// <summary>The shelf with the work's Steam parts first (when it has them).</summary>
    private SeriesShelf WithSteamParts(SeriesShelf shelf, string vnId)
    {
        if (!_steamParts.TryGetValue(vnId, out var parts) || parts.Count < 2) return shelf;
        var row = new SeriesRow(SeriesRowKind.Main, "Series", parts.Select(p => new SeriesPart($"steam:{p.App}", p.Title, p.Released, Current: p.App == _seriesFromApp)).ToList());
        // the work itself is not a part of its own halves: the VNDB rows follow without it when it was alone
        var rest = shelf.Rows.Where(r => !(r.Parts.Count == 1 && string.Equals(r.Parts[0].Id, vnId, StringComparison.OrdinalIgnoreCase))).ToList();
        return new SeriesShelf([row, .. rest], shelf.Complete);
    }

    private static int? SteamPartApp(string id) => id.StartsWith("steam:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(6), out int a) ? a : null;

    /// <summary>The entry that has a Steam part's AppID (VN Library first, then Game Shelf), with its shelf.</summary>
    private (EntryViewModel Vm, Shelf On)? SteamPartEntry(int app) =>
        ShelfCardWithApp(Shelf.Vn, app) is { } v ? (v, Shelf.Vn) : ShelfCardWithApp(Shelf.Games, app) is { } g ? (g, Shelf.Games) : null;

    private Views.DiscoverRow SteamPartCard(SeriesPart p, int app)
    {
        var vn = new DiscoverVn(p.Id, p.Title) { Released = p.Released };
        var mine = SteamPartEntry(app);
        var row = new Views.DiscoverRow { Result = new DiscoverResult(vn, 0, "", mine is not null), IsSaved = false };
        if (mine?.Vm.Cover is { } c) row.Cover = c;
        else _ = RemoteImages.LoadAsync(GameCatalog.SteamCover(app), 460).ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result is { } img) row.Cover = img; }, TaskScheduler.FromCurrentSynchronizationContext());
        return row;
    }

    /// <summary>A Steam part chosen on the shelf: its own Details when it's in the launcher, else its Steam preview; B: the shelf again.</summary>
    private void OpenSteamSeriesPart(SeriesPart p, int app)
    {
        if (p.Current) { CloseSeries("current part's Details"); return; }
        _seriesReturnId = p.Id;
        _seriesReturnOffset = _seriesScroll?.HorizontalOffset;
        _seriesRoot!.Visibility = Visibility.Collapsed; // kept as it is: B returns here
        var under = _seriesUnderVm;
        Action back = () =>
        {
            if (under is not null && !(TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, under)) && _vm.Entries.Contains(under)) OpenTvDetails(under, "play", "back to the Series shelf");
            if (!ReturnToSeries("B from a Steam part")) EnsureTvFocus();
        };
        if (SteamPartEntry(app) is { On: Shelf.Vn } e && !GamesActive)
        {
            Log.Info($"Series: Steam part {app} '{p.Title}' is in VN Library as '{e.Vm.Title}' ({e.Vm.Id}): its own Details");
            OpenTvDetails(e.Vm, "play", "Series part (Steam)");
            _tvDetailsReturn = back;
            return;
        }
        Log.Info($"Series: Steam part {app} '{p.Title}' isn't in VN Library: its Steam preview");
        OpenSteamPreview(app, p.Title, "SERIES  /  DETAILS", back, "Series part", cover: _seriesCards.TryGetValue(p.Id, out var card) ? card.Cover : null); // v1.83 the card's cover at once
    }
}
