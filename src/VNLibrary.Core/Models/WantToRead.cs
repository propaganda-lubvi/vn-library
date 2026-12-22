using VNLibrary.Core.Vndb;

namespace VNLibrary.Core.Models;

/// <summary>v1.21: one release of a saved work, as cached for offline browsing.</summary>
public sealed record WantRelease
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Released { get; init; }
    public List<string> Languages { get; init; } = new();
    public List<string> Platforms { get; init; } = new();
    /// <summary>Steam AppIDs VNDB lists as store links for this release.</summary>
    public List<int> SteamAppIds { get; init; } = new();
    public bool Official { get; init; } = true;
    public bool Patch { get; init; }
    /// <summary>v1.39 VNDB's release type for this work: "complete", "partial" or "trial" (a demo); null in data saved before v1.39.</summary>
    public string? RType { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Trial => string.Equals(RType, "trial", StringComparison.OrdinalIgnoreCase);

    /// <summary>A trial, or (release type not fetched yet) a release whose title says it is a demo.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LikelyTrial => Trial || (RType is null && DemoRules.TitleHint(Title));
}

/// <summary>
/// v1.21 Want to read: a work saved from Discover on VNDB. It is not a library entry: saving never launches or imports anything.
/// Keyed by VNDB work id; everything needed to browse it offline is cached here (title, plain synopsis without spoiler blocks,
/// languages, releases, and the cover file when the cover may be shown).
/// </summary>
public sealed record WantToReadItem
{
    public string VnId { get; init; } = "";
    public string Title { get; init; } = "";
    public string? AltTitle { get; init; }
    public string? Released { get; init; }
    /// <summary>Plain text, VNDB spoiler blocks removed (<see cref="VndbText.Clean"/>). Null until details were fetched.</summary>
    public string? Description { get; init; }
    public List<string> Languages { get; init; } = new();
    public int? LengthCategory { get; init; }
    public int? LengthMinutes { get; init; }
    public double? Rating { get; init; }
    public int VoteCount { get; init; }
    public List<string> Developers { get; init; } = new();
    public string? ImageUrl { get; init; }
    public double ImageSexual { get; init; }
    public double ImageViolence { get; init; }
    /// <summary>Cached cover (relative to the data folder); never stored for a cover the content filter hides.</summary>
    public string? CoverFile { get; init; }
    public List<WantRelease> Releases { get; init; } = new();
    /// <summary>Why Discover suggested it (shown as a reminder).</summary>
    public string? Reason { get; init; }
    public DateTime AddedUtc { get; init; }
    /// <summary>When the synopsis and releases were last fetched (null: only what Discover had).</summary>
    public DateTime? DetailsUtc { get; init; }
    /// <summary>A library edition the user explicitly linked or imported for this work.</summary>
    public List<Guid> LinkedEntries { get; init; } = new();
    /// <summary>v1.39 library editions the user unlinked from this work: never matched again (by VNDB link, Steam AppID or an
    /// earlier explicit link) until relinked. The editions themselves, their artwork and play time are untouched.</summary>
    public List<Guid> UnlinkedEntries { get; init; } = new();
    /// <summary>v1.23: VNDB's screenshots of the work (URLs and content ratings only). The page shows one as wide artwork only
    /// when it passes the library's screenshot filter and is already in the screenshot cache (works offline).</summary>
    public List<VndbImage> Screenshots { get; init; } = new();
    /// <summary>v1.31 the user's background (TV backdrop / Desktop banner); null = automatic. Kept by Update from VNDB.</summary>
    public WantArtOverride? BackgroundArt { get; init; }
    /// <summary>v1.31 the user's poster (the shelf cover); null = the VNDB cover. Kept by Update from VNDB.</summary>
    public WantArtOverride? PosterArt { get; init; }
    /// <summary>v1.75 the edition the user saved (a verified VNDB release: its name, date and, when VNDB links one, its Steam AppID).
    /// Null = the work itself. Chosen from Search VNDB (an exact release title, or the release a Steam URL / AppID belongs to); never guessed.</summary>
    public WantEdition? Edition { get; init; }
    /// <summary>v1.82 an installation on this PC added with Add local game › Want to read (launch file, settings app, folder). Carried into
    /// the Library card when the title is added to Library, so Play works without another import. Null = none.</summary>
    public WantLocalInstall? Local { get; init; }

    /// <summary>The same rule as library covers: a flagged cover is hidden (and not cached) only with Hide NSFW artwork on (v1.39).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CoverHidden => ArtFilter.Hides(ImageSexual, ImageViolence);

    /// <summary>Steam AppIDs from VNDB's release data for official, non-patch releases (a store page VNDB links to), demos included.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int> SteamAppIds => Releases.Where(r => r.Official && !r.Patch).SelectMany(r => r.SteamAppIds).Distinct().ToList();

    /// <summary>v1.39 Steam AppIDs of the full work: official, non-patch, non-trial releases (complete before partial).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    /// <remarks>Without release types (saved before v1.39, until the next update): a release named exactly like the work comes
    /// first, so a differently named demo or prologue ("… - Episode 0") isn't taken for the work's store page.</remarks>
    public IReadOnlyList<int> FullSteamAppIds => Releases.Where(r => r.Official && !r.Patch && !r.LikelyTrial)
        .OrderBy(r => string.Equals(r.RType, "complete", StringComparison.OrdinalIgnoreCase) ? 0 : string.Equals(r.RType, "partial", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
        .ThenBy(r => string.Equals(r.Title.Trim(), Title.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .SelectMany(r => r.SteamAppIds).Distinct().ToList();

    /// <summary>v1.39 the releases with Steam pages were saved before release types were kept: one quiet update fetches them.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsReleaseTypes => DetailsUtc is not null && Releases.Any(r => r.Official && !r.Patch && r.SteamAppIds.Count > 0 && r.RType is null);

    /// <summary>v1.39 Steam AppIDs VNDB lists only for trial (demo) releases of this work.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int> TrialSteamAppIds => Releases.Where(r => r.Official && !r.Patch && r.LikelyTrial).SelectMany(r => r.SteamAppIds).Distinct().Except(FullSteamAppIds).ToList();

    [System.Text.Json.Serialization.JsonIgnore]
    public string VndbUrl => $"https://vndb.org/{VnId}";
}

/// <summary>
/// v1.31 the user's own artwork for one slot of a saved work (background or poster): a copy in the data folder (it outlives the
/// screenshot cache and works offline), where it came from, and its framing. Null slot: automatic artwork.
/// </summary>
public sealed record WantArtOverride(string File, string? SourceUrl, ArtFraming Framing, DateTime SetUtc);

public enum WantArtSlot { Background, Poster }

/// <summary>How a saved work relates to the playable library.</summary>
public enum WantLinkKind { None, VndbLink, SteamAppId, Linked }

/// <summary>A library edition of a saved work. <see cref="Demo"/>: a demo of it (never counts as owning the work).</summary>
public sealed record WantLibraryMatch(Guid EntryId, string Title, string? Edition, WantLinkKind Kind, bool Demo = false);

/// <summary>v1.21 Want to read rules (dedup by work id, matching to the library). No UI, no I/O.</summary>
public static class WantToRead
{
    /// <summary>"V123", " v123 " → "v123"; anything that isn't a VNDB work id → null.</summary>
    public static string? NormalizeId(string? id)
    {
        var t = id?.Trim().ToLowerInvariant();
        return t is { Length: > 1 } && t[0] == 'v' && t[1..].All(char.IsAsciiDigit) ? t : null;
    }

    public static bool Contains(IEnumerable<WantToReadItem> list, string? vnId) =>
        NormalizeId(vnId) is { } id && list.Any(i => NormalizeId(i.VnId) == id);

    /// <summary>Add or refresh (same work id: the newer details replace the old, keeping when it was added and its links).</summary>
    public static List<WantToReadItem> Upsert(IEnumerable<WantToReadItem> list, WantToReadItem item, out bool added)
    {
        var id = NormalizeId(item.VnId) ?? throw new ArgumentException($"Not a VNDB work id: {item.VnId}");
        var result = list.Where(i => NormalizeId(i.VnId) is { } x).ToList();
        int at = result.FindIndex(i => NormalizeId(i.VnId) == id);
        added = at < 0;
        var normalized = item with { VnId = id };
        if (added) result.Insert(0, normalized with { AddedUtc = item.AddedUtc == default ? DateTime.UtcNow : item.AddedUtc });
        else
        {
            var old = result[at];
            result[at] = normalized with
            {
                AddedUtc = old.AddedUtc,
                LinkedEntries = old.LinkedEntries.Union(item.LinkedEntries).ToList(),
                UnlinkedEntries = old.UnlinkedEntries.Union(item.UnlinkedEntries).Except(item.LinkedEntries).ToList(),
                Reason = item.Reason ?? old.Reason,
                CoverFile = item.CoverFile ?? old.CoverFile,
                Description = item.Description ?? old.Description,
                DetailsUtc = item.DetailsUtc ?? old.DetailsUtc,
                Releases = item.Releases.Count > 0 ? item.Releases : old.Releases,
                Screenshots = item.Screenshots.Count > 0 ? item.Screenshots : old.Screenshots,
                // v1.31 the user's artwork is only changed by SetArt (choose / reset), never by a details update
                BackgroundArt = old.BackgroundArt,
                PosterArt = old.PosterArt,
                Edition = item.Edition ?? old.Edition, // v1.75 changed only by saving another edition
                Local = item.Local ?? old.Local, // v1.82 a details update never drops the local installation
            };
        }
        // Duplicates that came in some other way (an older file, a merge) collapse to the first occurrence.
        return result.DistinctBy(i => i.VnId).ToList();
    }

    /// <summary>v1.31 set or reset (null) one artwork slot of a saved work; everything else stays.</summary>
    public static List<WantToReadItem> SetArt(IEnumerable<WantToReadItem> list, string vnId, WantArtSlot slot, WantArtOverride? art) =>
        list.Select(i => NormalizeId(i.VnId) != NormalizeId(vnId) ? i : slot == WantArtSlot.Background ? i with { BackgroundArt = art } : i with { PosterArt = art }).ToList();

    public static List<WantToReadItem> Remove(IEnumerable<WantToReadItem> list, string vnId) =>
        list.Where(i => NormalizeId(i.VnId) != NormalizeId(vnId)).ToList();

    /// <summary>
    /// Library editions that are this work: linked to the same VNDB work, a Steam edition of a Steam AppID VNDB lists for one of
    /// its releases, or explicitly linked. Separate editions stay separate matches (a Steam and a local copy are both listed).
    /// </summary>
    /// <remarks>v1.39 an edition the user unlinked is never a match; a demo (its own classification, or a Steam AppID VNDB lists
    /// only for a trial release) is a match flagged <see cref="WantLibraryMatch.Demo"/>.</remarks>
    public static List<WantLibraryMatch> Match(WantToReadItem item, IEnumerable<LibraryEntry> library)
    {
        var id = NormalizeId(item.VnId);
        var apps = item.SteamAppIds.ToHashSet();
        var trialApps = item.TrialSteamAppIds.ToHashSet();
        var unlinked = item.UnlinkedEntries.ToHashSet();
        var result = new List<WantLibraryMatch>();
        foreach (var e in library)
        {
            if (unlinked.Contains(e.Id)) continue;
            WantLinkKind kind =
                item.LinkedEntries.Contains(e.Id) ? WantLinkKind.Linked
                : id is not null && NormalizeId(e.VndbId) == id ? WantLinkKind.VndbLink
                : e.Source == EntrySource.Steam && e.SteamAppId is int app && apps.Contains(app) ? WantLinkKind.SteamAppId
                : WantLinkKind.None;
            if (kind == WantLinkKind.None) continue;
            bool demo = e.Demo?.Manual ?? (e.IsDemo || (e.Source == EntrySource.Steam && e.SteamAppId is int a2 && trialApps.Contains(a2)));
            result.Add(new(e.Id, e.Title, e.Edition, kind, demo));
        }
        return result;
    }

    /// <summary>v1.39 Unlink from library: the edition is detached from this work (kept in the library with its art and play time)
    /// and stays detached through Update from VNDB and restarts, until <see cref="Relink"/>.</summary>
    public static List<WantToReadItem> Unlink(IEnumerable<WantToReadItem> list, string vnId, Guid entryId) =>
        list.Select(i => NormalizeId(i.VnId) != NormalizeId(vnId) ? i : i with
        {
            LinkedEntries = i.LinkedEntries.Where(x => x != entryId).ToList(),
            UnlinkedEntries = i.UnlinkedEntries.Contains(entryId) ? i.UnlinkedEntries : i.UnlinkedEntries.Append(entryId).ToList(),
        }).ToList();

    /// <summary>v1.39 relink an edition the user unlinked earlier (an explicit link, so it matches whatever its metadata says).</summary>
    public static List<WantToReadItem> Relink(IEnumerable<WantToReadItem> list, string vnId, Guid entryId) =>
        list.Select(i => NormalizeId(i.VnId) != NormalizeId(vnId) ? i : i with
        {
            UnlinkedEntries = i.UnlinkedEntries.Where(x => x != entryId).ToList(),
            LinkedEntries = i.LinkedEntries.Contains(entryId) ? i.LinkedEntries : i.LinkedEntries.Append(entryId).ToList(),
        }).ToList();

    /// <summary>
    /// v1.39 the Steam store page of the full work: a non-trial release's AppID VNDB lists, else the full game Steam names as the
    /// parent of a demo of this work (<paramref name="demoParents"/>: demo AppID → full AppID, from Steam's own app data or a
    /// classified library demo). Null when neither is known (a demo's page is never offered as the work's store page).
    /// </summary>
    public static int? StoreAppId(WantToReadItem item, IReadOnlyDictionary<int, int>? demoParents = null, IEnumerable<int>? linkedDemoParents = null)
    {
        if (item.FullSteamAppIds.FirstOrDefault() is int full and > 0) return full;
        if (demoParents is not null)
            foreach (var t in item.TrialSteamAppIds)
                if (demoParents.TryGetValue(t, out int p) && p > 0) return p;
        return linkedDemoParents?.FirstOrDefault(p => p > 0) is int lp and > 0 ? lp : null;
    }

    /// <summary>Steam AppIDs of this work that are installed but not yet a Steam edition in the library (offer an import).</summary>
    /// <remarks>v1.39 only the full work's AppIDs (a demo VNDB lists is never offered as the work's import).</remarks>
    public static List<int> InstalledNotImported(WantToReadItem item, IEnumerable<int> installedAppIds, IEnumerable<LibraryEntry> library)
    {
        var have = Steam.SteamImportRules.SteamAppIds(library);
        var installed = installedAppIds.ToHashSet();
        return item.FullSteamAppIds.Where(a => installed.Contains(a) && !have.Contains(a)).ToList();
    }

    /// <summary>Only a vndb.org work page or a store.steampowered.com app page is ever opened (explicit action).</summary>
    public static string SteamStoreUrl(int appId) => $"https://store.steampowered.com/app/{appId}/";

    /// <summary>The release line shown on a saved work: languages (English, Russian first), first release date, platforms.</summary>
    public static string ReleaseSummary(WantToReadItem item)
    {
        var parts = new List<string>();
        var langs = LanguageOrder.Order(item.Languages).Select(LanguageNames.Display).Distinct().ToList();
        if (langs.Count > 0) parts.Add($"Available in {string.Join(", ", langs.Take(5))}{(langs.Count > 5 ? $" +{langs.Count - 5}" : "")}");
        if (item.Released is { Length: >= 4 } r) parts.Add($"First released {r}");
        var platforms = item.Releases.SelectMany(x => x.Platforms).Distinct(StringComparer.OrdinalIgnoreCase).Select(PlatformName).Distinct().Take(4).ToList();
        if (platforms.Count > 0) parts.Add(string.Join(" / ", platforms));
        if (item.LengthMinutes is int m && m > 0) parts.Add($"about {PlayTimeText.Duration(TimeSpan.FromMinutes(m))} (VNDB estimate)");
        else if (item.LengthCategory is int c) parts.Add(VndbDiscovery.LengthName(c));
        return string.Join("  ·  ", parts);
    }

    private static string PlatformName(string p) => p.ToLowerInvariant() switch
    {
        "win" => "Windows", "lin" => "Linux", "mac" => "macOS", "and" => "Android", "ios" => "iOS", "swi" => "Switch",
        "ps4" => "PS4", "ps5" => "PS5", "psv" => "PS Vita", "web" => "Browser", _ => p.ToUpperInvariant(),
    };

    /// <summary>A saved item from a Discover result (what Discover already knows; details are fetched separately).</summary>
    public static WantToReadItem FromDiscover(DiscoverVn v, string? reason) => new()
    {
        VnId = NormalizeId(v.Id) ?? v.Id,
        Title = v.Title,
        AltTitle = v.AltTitle,
        Released = v.Released,
        Languages = v.Languages.ToList(),
        LengthCategory = v.LengthCategory,
        LengthMinutes = v.LengthVotes > 0 ? v.LengthMinutes : null,
        Rating = v.Rating,
        VoteCount = v.VoteCount,
        Developers = v.Developers.Select(d => d.Name).ToList(),
        ImageUrl = v.ImageUrl,
        ImageSexual = v.ImageSexual,
        ImageViolence = v.ImageViolence,
        Reason = reason,
        AddedUtc = DateTime.UtcNow,
    };

    /// <summary>Merge fetched details (work + releases) into a saved item.</summary>
    public static WantToReadItem WithDetails(WantToReadItem item, VndbVn? vn, IEnumerable<VndbRelease> releases, DateTime nowUtc) => item with
    {
        Title = vn?.Title is { Length: > 0 } t ? t : item.Title,
        AltTitle = vn?.AltTitle ?? item.AltTitle,
        Released = vn?.Released ?? item.Released,
        Description = vn is null ? item.Description : VndbText.Clean(vn.Description),
        Languages = vn?.Languages.Count > 0 ? vn.Languages.ToList() : item.Languages,
        ImageUrl = vn?.Image?.Url ?? item.ImageUrl,
        ImageSexual = vn?.Image?.Sexual ?? item.ImageSexual,
        ImageViolence = vn?.Image?.Violence ?? item.ImageViolence,
        Screenshots = vn is null ? item.Screenshots : vn.Screenshots.ToList(),
        Releases = releases.Where(r => r.Vns.Count == 0 || r.Vns.Any(x => NormalizeId(x.Id) == NormalizeId(item.VnId)))
            .Select(r => new WantRelease
            {
                Id = r.Id, Title = r.Title, Released = r.Released, Languages = r.Languages.Where(l => !l.Mtl).Select(l => l.Code).Distinct().ToList(),
                Platforms = r.Platforms.ToList(), SteamAppIds = r.SteamAppIds.ToList(), Official = r.Official, Patch = r.Patch, RType = r.RTypeFor(item.VnId),
            }).ToList(),
        DetailsUtc = nowUtc,
    };
}

/// <summary>v1.22: what one "Update from VNDB" press did (shown on the button and in the status line).</summary>
public enum WantRefreshOutcome { Updated, AlreadyUpToDate, Failed, Busy, Removed }

/// <summary>v1.22 Update from VNDB rules: compare what was saved with what VNDB returned; the user-facing wording. No UI, no I/O.</summary>
public static class WantRefresh
{
    /// <summary>True when the fetched details differ from the saved ones in anything the list shows (the fetch time itself doesn't count).</summary>
    public static bool Differs(WantToReadItem saved, WantToReadItem fetched)
    {
        if (saved.DetailsUtc is null) return true; // the first fetch always counts as an update
        static string Rel(WantRelease r) => $"{r.Id}|{r.Title}|{r.Released}|{string.Join(",", r.Languages)}|{string.Join(",", r.Platforms)}|{string.Join(",", r.SteamAppIds)}|{r.Official}|{r.Patch}|{r.RType}";
        return saved.Title != fetched.Title || saved.AltTitle != fetched.AltTitle || saved.Released != fetched.Released
            || (saved.Description ?? "") != (fetched.Description ?? "") || saved.LengthCategory != fetched.LengthCategory || saved.LengthMinutes != fetched.LengthMinutes
            || saved.Rating != fetched.Rating || saved.VoteCount != fetched.VoteCount || saved.ImageUrl != fetched.ImageUrl || saved.CoverFile != fetched.CoverFile
            || saved.ImageSexual != fetched.ImageSexual || saved.ImageViolence != fetched.ImageViolence
            || !saved.Languages.SequenceEqual(fetched.Languages) || !saved.Developers.SequenceEqual(fetched.Developers)
            || !saved.Releases.Select(Rel).SequenceEqual(fetched.Releases.Select(Rel))
            || !saved.Screenshots.Select(x => x.Url).SequenceEqual(fetched.Screenshots.Select(x => x.Url)); // v1.23 wide artwork
    }

    /// <summary>The button's label for an outcome.</summary>
    public static string ButtonText(WantRefreshOutcome? o) => o switch
    {
        null => "Update from VNDB",
        WantRefreshOutcome.Busy => "Updating…",
        WantRefreshOutcome.Updated => "Updated",
        WantRefreshOutcome.AlreadyUpToDate => "Already up to date",
        WantRefreshOutcome.Failed => "Retry update",
        _ => "Update from VNDB",
    };

    /// <summary>The status line after a press (the saved details always stay visible).</summary>
    public static string StatusText(WantRefreshOutcome o, string title, string? error) => o switch
    {
        WantRefreshOutcome.Busy => $"Updating “{title}” from VNDB… The saved details stay here meanwhile.",
        WantRefreshOutcome.Updated => $"Updated “{title}” from VNDB. Saved for offline browsing.",
        WantRefreshOutcome.AlreadyUpToDate => $"“{title}” is already up to date with VNDB.",
        WantRefreshOutcome.Removed => $"“{title}” was removed from Want to read.",
        _ => $"Couldn't update “{title}”: {(string.IsNullOrWhiteSpace(error) ? "VNDB couldn't be reached." : error!.TrimEnd('.') + ".")} What was saved is still here. Press Retry update to try again.",
    };
}

/// <summary>v1.23: the first action shown on a saved work (the page's main button).</summary>
public enum WantPrimary { OpenInLibrary, ImportFromSteam, ViewOnSteam, OpenOnVndb }

/// <summary>v1.23 Want to read page rules: the primary action, the short synopsis and the artwork candidates. No UI, no I/O.</summary>
public static class WantPage
{
    /// <summary>In the library → open it there; installed on Steam but not imported → import; a Steam page → view it; else VNDB.</summary>
    public static WantPrimary Primary(int libraryMatches, int importable, int steamApps) =>
        libraryMatches > 0 ? WantPrimary.OpenInLibrary
        : importable > 0 ? WantPrimary.ImportFromSteam
        : steamApps > 0 ? WantPrimary.ViewOnSteam
        : WantPrimary.OpenOnVndb;

    /// <summary>The first paragraph, cut at a sentence (or word) boundary near <paramref name="maxChars"/>.</summary>
    public static string ShortSynopsis(string? description, int maxChars = 260)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        var text = description.Replace("\r", "").Trim();
        int para = text.IndexOf("\n\n", StringComparison.Ordinal);
        if (para > 40) text = text[..para];
        text = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= maxChars) return text;
        int cut = text.LastIndexOfAny(['.', '!', '?', '。'], maxChars);
        if (cut >= maxChars / 2) return text[..(cut + 1)];
        int space = text.LastIndexOf(' ', maxChars);
        return (space > maxChars / 2 ? text[..space] : text[..maxChars]).TrimEnd(',', ';', ':', ' ') + "…";
    }

    /// <summary>Screenshots that may be the page's wide artwork: the library's automatic-backdrop rule (suitable, near-safe, wide).</summary>
    public static IEnumerable<VndbImage> ArtCandidates(WantToReadItem item) => ScreenshotPicker.HeroCandidates(item.Screenshots);

    /// <summary>v1.58 smaller landscape screenshots for the TV backdrop when no wide one exists (<see cref="ScreenshotPicker.FallbackCandidates"/>).</summary>
    public static IEnumerable<VndbImage> ArtFallbacks(WantToReadItem item) => ScreenshotPicker.FallbackCandidates(item.Screenshots);
}
