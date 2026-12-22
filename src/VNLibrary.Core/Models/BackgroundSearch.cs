using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VNLibrary.Core.Models;

/// <summary>v1.50 the smallest original a background search accepts.</summary>
public enum BgSize { P1440 = 0, P2160 = 1, Any = 2, /** v1.83 */ P1080 = 3 }

/// <summary>v1.51 adds SteamGridDB Heroes (native), and images that come from the web panel, a pasted link or a local file.</summary>
public enum BgSource { Wallhaven = 0, Danbooru = 1, SteamGridDb = 2, Web = 3, Link = 4, File = 5, AlphaCoders = 6, Official = 7 }

/// <summary>v1.53 the picture's shape, separate from its minimum size (portrait posters aren't held to landscape 1440p/4K rules).</summary>
public enum BgShape { Any = 0, Landscape = 1, Portrait = 2, Square = 3 }

/// <summary>v1.53 shape and minimum-size rules (tested).</summary>
public static class ShapeRules
{
    public static bool Is(int w, int h, BgShape s) => w > 0 && h > 0 && s switch
    {
        BgShape.Landscape => w > h * 1.05,
        BgShape.Portrait => h > w * 1.05,
        BgShape.Square => Math.Abs(w - h) <= Math.Max(w, h) * 0.05,
        _ => true,
    };
    public static string Name(BgShape s) => s switch { BgShape.Landscape => "Landscape", BgShape.Portrait => "Portrait", BgShape.Square => "Square", _ => "Any shape" };
    public static BgShape Next(BgShape s) => (BgShape)(((int)s + 1) % 4);
    /// <summary>Poster minimum sizes (width × height); (0, 0) = any size.</summary>
    public static readonly (int W, int H)[] PosterMins = [(0, 0), (600, 900), (800, 1200), (1080, 1620)];
    public static string MinName((int W, int H) m) => m.W <= 0 || m.H <= 0 ? "Any size" : $"{m.W}×{m.H} or larger";
    /// <summary>Both dimensions at least the minimum, compared in the picture's own orientation.</summary>
    public static bool MeetsMin(int w, int h, (int W, int H) m) => m.W <= 0 || m.H <= 0 || (w >= m.W && h >= m.H);
    /// <summary>"800x1200" or "800×1200" or "800 1200" → (800, 1200); null when it isn't two sensible numbers.</summary>
    public static (int W, int H)? ParseMin(string? text)
    {
        var parts = System.Text.RegularExpressions.Regex.Matches(text ?? "", @"\d+").Select(m => int.Parse(m.Value)).ToList();
        return parts.Count == 2 && parts[0] is >= 16 and <= 20000 && parts[1] is >= 16 and <= 20000 ? (parts[0], parts[1]) : null;
    }
}

/// <summary>One search result: a thumbnail to show, the original (downloaded only to preview or apply) and where it comes from.</summary>
public sealed record BgHit(BgSource Source, string Id, string ThumbUrl, string OriginalUrl, string PageUrl, int Width, int Height, string? Credit)
{
    /// <summary>v1.83 where the picture comes from, when the source says: "Official art", "Fan art", "Official screenshot", "Your screenshot",
    /// "Community art"; null = unknown (shown as such, never guessed).</summary>
    public string? Provenance { get; init; }
    /// <summary>v1.83 the provenance as shown on a card or the full-screen result.</summary>
    public string ProvenanceText => Provenance ?? (Source is BgSource.File or BgSource.Link or BgSource.Web ? "Source unknown" : "Provenance unknown");
    /// <summary>v1.51 0×0 = the source gives no reliable size (web results): the real size is shown once the bytes are verified.</summary>
    public string Dimensions => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "size unknown";
    public string SourceName => Source switch
    {
        BgSource.Wallhaven => "wallhaven.cc",
        BgSource.Danbooru => "danbooru.donmai.us",
        BgSource.SteamGridDb => "steamgriddb.com",
        BgSource.AlphaCoders => "wall.alphacoders.com",
        BgSource.Official => Uri.TryCreate(PageUrl, UriKind.Absolute, out var ou) ? ou.Host.Replace("www.", "") : "official cover",
        BgSource.File => "local file",
        _ => Uri.TryCreate(PageUrl.Length > 0 ? PageUrl : OriginalUrl, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "web",
    };
}

/// <summary>v1.51 one SteamGridDB game (when a search is ambiguous the user chooses the intended title).</summary>
public sealed record SgdbGame(int Id, string Name, int? Year);

/// <summary>State: "ok", "none" (no matches), "offline", "rate_limited", "error". <see cref="More"/>: another page exists.</summary>
/// <summary>v1.51 <see cref="Choices"/>: SteamGridDB found several games for the text ("choose"); "nokey": SteamGridDB needs the user's key.</summary>
/// <summary>v1.52 <see cref="SizeFiltered"/>: results the source had that are smaller than the chosen size (shown as a hint, never as hits);
/// <see cref="Game"/>: the SteamGridDB game the heroes belong to (with <see cref="Choices"/> = every match, strongest first, for Change game).</summary>
public sealed record BgSearchResult(string State, IReadOnlyList<BgHit> Hits, bool More, string? Tag = null, IReadOnlyList<SgdbGame>? Choices = null, int SizeFiltered = 0, SgdbGame? Game = null, int Weak = 0)
{
    public static BgSearchResult Fail(string state) => new(state, [], false);
}

/// <summary>
/// v1.50 "Find a background…": pure rules (tested) for the two documented APIs. Wallhaven (wallhaven.cc/help/api): SFW only
/// (purity=100), landscape, <c>atleast</c> = the size on the original file; results carry the original's dimensions. Danbooru
/// (danbooru.donmai.us/wiki_pages/help:api): the title's copyright tag (tags.json, category 3), then posts with <c>rating:g</c>
/// (General only); anonymous searches allow two tags, so the size is checked here on each post's original width and height.
/// Wide 16:9 results come first; nothing narrower than square is offered.
/// </summary>
public static class BackgroundSearchRules
{
    public static (int W, int H) Min(BgSize s) => s switch { BgSize.P2160 => (3840, 2160), BgSize.P1440 => (2560, 1440), BgSize.P1080 => (1920, 1080), _ => (0, 0) };
    public static string SizeName(BgSize s) => s switch { BgSize.P2160 => "4K or larger", BgSize.P1440 => "1440p or larger", BgSize.P1080 => "1080p or larger", _ => "any size" };
    public static BgSize NextSize(BgSize s) => s switch { BgSize.P1440 => BgSize.P2160, BgSize.P2160 => BgSize.Any, _ => BgSize.P1440 };
    /// <summary>v1.83 the sizes in order, smallest first (the Find a background page steps through them with Left / Right).</summary>
    public static readonly BgSize[] SizeOrder = [BgSize.Any, BgSize.P1080, BgSize.P1440, BgSize.P2160];
    /// <summary>v1.83 one step along <see cref="SizeOrder"/> (clamped at the ends).</summary>
    public static BgSize StepSize(BgSize s, int d) => SizeOrder[Math.Clamp(Array.IndexOf(SizeOrder, s) + d, 0, SizeOrder.Length - 1)];
    /// <summary>v1.83 the next lower threshold to offer when few results fit (1440p / 4K → 1080p, 1080p → any size); null at Any.</summary>
    public static BgSize? Lower(BgSize s) => s switch { BgSize.P2160 or BgSize.P1440 => BgSize.P1080, BgSize.P1080 => BgSize.Any, _ => null };
    /// <summary>v1.83 the short label a result shows for the largest threshold it meets ("fits 1440p").</summary>
    public static string FitsLabel(int w, int h) => Fits(w, h, BgSize.P2160) ? "fits 4K" : Fits(w, h, BgSize.P1440) ? "fits 1440p" : Fits(w, h, BgSize.P1080) ? "fits 1080p" : "below 1080p";

    /// <summary>v1.52 one rule for every native source, on both dimensions: Any = any valid image; 1440p+ = at least 2560×1440; 4K+ = at
    /// least 3840×2160 (a 3840×1240 banner is "Any size" only).</summary>
    public static bool Fits(int w, int h, BgSize s) { var (mw, mh) = Min(s); return w > 0 && h > 0 && w >= mw && h >= mh; }

    /// <summary>v1.58 a wide banner (SteamGridDB hero: about 3.1:1) is at least this wide for its height.</summary>
    public const double WideAssetAspect = 2.2;
    public static bool IsWideAsset(int w, int h) => w > 0 && h > 0 && (double)w / h >= WideAssetAspect;

    /// <summary>v1.58 SteamGridDB heroes: a wide banner qualifies for 1440p+ / 4K+ by its original width alone (≥ 2560 / ≥ 3840), since
    /// no hero is 1440 px tall (3840×1240 is their largest size); anything else keeps the usual rule on both dimensions.
    /// Silent Hill 2 (2024): 3840×1240 → 1440p+ and 4K+; 1920×620 → Any size only.</summary>
    public static bool FitsHero(int w, int h, BgSize s) => IsWideAsset(w, h) ? w >= Min(s).W : Fits(w, h, s);

    /// <summary>16:9 (and 16:10) first, then the rest in the source's own order.</summary>
    public static List<BgHit> Order(IEnumerable<BgHit> hits) =>
        hits.Select((h, i) => (h, i)).OrderBy(x => Math.Abs((double)x.h.Width / x.h.Height - 16.0 / 9) < 0.12 ? 0 : 1).ThenBy(x => x.i).Select(x => x.h).ToList();

    /// <summary>v1.83 <paramref name="animeOnly"/>: Wallhaven's Anime category only (a visual novel's art is filed there), so a short or common
    /// title ("FLOWERS") no longer returns photographs.</summary>
    public static string WallhavenQuery(string apiBase, string q, BgSize s, int page, BgShape shape = BgShape.Landscape, bool animeOnly = false) =>
        $"{apiBase.TrimEnd('/')}/search?q={Uri.EscapeDataString(q.Trim())}&categories={(animeOnly ? "010" : "111")}&purity=100{(s == BgSize.Any ? "" : $"&atleast={Min(s).W}x{Min(s).H}")}{shape switch { BgShape.Landscape => "&ratios=landscape", BgShape.Portrait => "&ratios=portrait", BgShape.Square => "&ratios=1x1", _ => "" }}&sorting=relevance&page={Math.Max(1, page)}";

    public static BgSearchResult ParseWallhaven(JsonNode? d, BgSize s)
    {
        if (d?["data"] is not JsonArray arr) return BgSearchResult.Fail("error");
        var hits = new List<BgHit>();
        int small = 0;
        foreach (var x in arr)
        {
            if (x is null) continue;
            if (!string.Equals(x["purity"]?.ToString(), "sfw", StringComparison.OrdinalIgnoreCase)) continue; // asked for SFW only; never trusted blindly
            int w = Int(x["dimension_x"]), h = Int(x["dimension_y"]);
            string? path = x["path"]?.ToString(), thumb = x["thumbs"]?["small"]?.ToString() ?? x["thumbs"]?["large"]?.ToString(), page = x["url"]?.ToString();
            if (!Https(path) || !Https(thumb) || !Https(page)) continue;
            if (!Fits(w, h, s)) { small++; continue; }
            hits.Add(new BgHit(BgSource.Wallhaven, x["id"]?.ToString() ?? path!, thumb!, path!, page!, w, h, Https(x["source"]?.ToString()) ? x["source"]!.ToString() : null));
        }
        int cur = Int(d["meta"]?["current_page"]), last = Int(d["meta"]?["last_page"]);
        return new BgSearchResult(hits.Count == 0 && cur <= 1 ? "none" : "ok", Order(hits), last > cur, SizeFiltered: small);
    }

    /// <summary>A Danbooru tag from a title: "Sakura no Uta" → "sakura_no_uta" (used to look up the copyright tag).</summary>
    public static string TagWords(string title)
    {
        var t = ImageSearch.SearchTitle(title, vn: true).ToLowerInvariant(); // v1.53 the colon's second half stays: "alien_isolation", not "alien"
        t = Regex.Replace(t, @"[^\p{L}\p{N}]+", "_").Trim('_');
        return t;
    }

    public static string DanbooruTagsQuery(string apiBase, string title) =>
        $"{apiBase.TrimEnd('/')}/tags.json?search[name_matches]={Uri.EscapeDataString("*" + TagWords(title).Replace('_', '*') + "*")}&search[category]=3&search[hide_empty]=yes&search[order]=count&limit=10"; // words in order: "tsui_no_sora_(remake)" too

    /// <summary>v1.83 the tags query by prefix ("flowers*": flowers_(innocent_grey), air_(visual_novel)…), asked before the looser one.</summary>
    public static string DanbooruTagsPrefixQuery(string apiBase, string title) =>
        $"{apiBase.TrimEnd('/')}/tags.json?search[name_matches]={Uri.EscapeDataString(TagWords(title) + "*")}&search[category]=3&search[hide_empty]=yes&search[order]=count&limit=20";

    /// <summary>Qualifiers that mark a copyright tag as a game / visual novel ("air_(visual_novel)").</summary>
    private static readonly string[] GameQualifiers = ["visual_novel", "game", "eroge", "galge", "series", "novel"];

    /// <summary>
    /// The copyright tag for the title. v1.83 general rules for short or ambiguous titles (no title is special-cased): a qualified tag
    /// whose qualifier names a hint (the developer: "flowers_(innocent_grey)"), then the exact name, then a game qualifier
    /// ("air_(visual_novel)"), then the most used qualified tag of the same name, and only then a tag containing the words as whole
    /// words ("school_days" in "school_days_hq"; never "fairy_tail" for "air"). Null when nothing fits.
    /// </summary>
    public static string? PickTag(JsonNode? d, string title, IEnumerable<string>? hints = null)
    {
        if (d is not JsonArray arr) return null;
        var words = TagWords(title);
        if (words.Length == 0) return null;
        var tags = arr.Where(t => t is not null && Int(t["category"]) == 3 && t["is_deprecated"]?.GetValue<bool>() != true)
            .Select(t => (Name: t!["name"]?.ToString() ?? "", Count: Int(t["post_count"]))).Where(t => t.Name.Length > 0 && t.Count > 0).ToList();
        static string Plain(string n) => Regex.Replace(n, "[^a-z0-9]+", "");
        string? Qualifier(string n) => n.StartsWith(words + "_(", StringComparison.Ordinal) && n.EndsWith(')') ? n[(words.Length + 2)..^1] : null;
        var hintWords = (hints ?? []).Select(h => Plain(h.ToLowerInvariant())).Where(h => h.Length >= 3).ToList();
        var qualified = tags.Select(t => (t.Name, t.Count, Q: Qualifier(t.Name))).Where(t => t.Q is not null).ToList();
        var byHint = qualified.Where(t => hintWords.Any(h => Plain(t.Q!).Contains(h) || h.Contains(Plain(t.Q!)))).OrderByDescending(t => t.Count).FirstOrDefault();
        if (byHint.Name is not null) return byHint.Name;
        if (tags.FirstOrDefault(t => t.Name == words).Name is { } exact) return exact;
        if (tags.FirstOrDefault(t => Plain(t.Name) == Plain(words)).Name is { } plain) return plain;
        var game = qualified.Where(t => GameQualifiers.Any(g => t.Q!.Contains(g))).OrderByDescending(t => t.Count).FirstOrDefault();
        if (game.Name is not null) return game.Name;
        if (qualified.OrderByDescending(t => t.Count).FirstOrDefault().Name is { } anyQ) return anyQ;
        // whole words only: the words start the tag or follow an underscore, and end at an underscore, a bracket or the end
        var whole = new Regex($"(^|_){Regex.Escape(words)}($|_|\\()");
        return tags.Where(t => whole.IsMatch(t.Name)).OrderByDescending(t => t.Count).FirstOrDefault().Name;
    }

    public static string DanbooruPostsQuery(string apiBase, string tag, int page) =>
        $"{apiBase.TrimEnd('/')}/posts.json?tags={Uri.EscapeDataString(tag + " rating:g")}&limit=100&page={Math.Max(1, page)}";

    public static BgSearchResult ParseDanbooru(JsonNode? d, BgSize s, string tag)
    {
        if (d is not JsonArray arr) return BgSearchResult.Fail("error");
        var hits = new List<BgHit>();
        int small = 0;
        foreach (var p in arr)
        {
            if (p is null || p["rating"]?.ToString() != "g") continue; // General only, checked on every post
            int w = Int(p["image_width"]), h = Int(p["image_height"]);
            string? file = p["file_url"]?.ToString(), thumb = p["preview_file_url"]?.ToString() ?? p["large_file_url"]?.ToString();
            if (!Https(file) || !Https(thumb)) continue;
            if (!Fits(w, h, s)) { small++; continue; }
            string id = p["id"]?.ToString() ?? "";
            // v1.83 the post's own tags say whether it is official art; everything else on Danbooru is fan art
            bool official = $" {p["tag_string_general"]} {p["tag_string_meta"]} {p["tag_string"]} ".Contains(" official_art ", StringComparison.Ordinal);
            hits.Add(new BgHit(BgSource.Danbooru, id, thumb!, file!, $"https://danbooru.donmai.us/posts/{id}", w, h, Https(p["source"]?.ToString()) ? p["source"]!.ToString() : null) { Provenance = official ? "Official art" : "Fan art" });
        }
        return new BgSearchResult(hits.Count == 0 ? "none" : "ok", Order(hits), arr.Count >= 100, tag, SizeFiltered: small);
    }

    /// <summary>The browser search (Pinterest) the user can open themselves: never fetched by the launcher.</summary>
    public static string PinterestUrl(string title) => "https://www.pinterest.com/search/pins/?q=" + Uri.EscapeDataString(ImageSearch.Query(title));

    // ---------- v1.51 web search pages (the regular sites, shown in the launcher's web panel or the default browser; never scraped) ----------

    /// <summary>Google Images for exactly the given text (v1.52: the Large size filter for 1440p+ and 4K+, the closest one the site offers;
    /// none for Any size). SafeSearch is the site's own setting. The real size is always checked on the downloaded bytes.</summary>
    public static string GoogleImagesUrl(string query, BgSize size = BgSize.P1440) =>
        "https://www.google.com/search?tbm=isch" + (size == BgSize.Any ? "" : "&tbs=isz:l") + "&q=" + Uri.EscapeDataString(query.Trim());

    /// <summary>
    /// v1.52 the Google Images text from the picker's text and size: "Silent Hill 2" + 4K → "Silent Hill 2 4K wallpaper"; Any size →
    /// "Silent Hill 2 wallpaper". A size word or "wallpaper"/"background" already in the text is not added again.
    /// </summary>
    public static string GoogleQuery(string text, BgSize size)
    {
        var q = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        var words = Regex.Split(q.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToHashSet();
        bool Has(params string[] any) => any.Any(words.Contains);
        string? sizeWord = size switch
        {
            BgSize.P2160 when !Has("4k", "2160p", "uhd", "8k") => "4K",
            BgSize.P1440 when !Has("1440p", "qhd", "2k", "4k", "2160p", "uhd") => "1440p",
            _ => null,
        };
        if (sizeWord is not null) q += " " + sizeWord;
        if (!Has("wallpaper", "wallpapers", "background", "backgrounds", "wallpaperengine")) q += " wallpaper";
        return q.Trim();
    }
    public static string PinterestSearchUrl(string query) => "https://www.pinterest.com/search/pins/?q=" + Uri.EscapeDataString(query.Trim());

    /// <summary>A pasted text that can be an image link: an absolute https (or test loopback) URL, or a data:image URI. Null otherwise.</summary>
    public static string? ImageLink(string? text)
    {
        var t = text?.Trim().Trim('"', '<', '>');
        if (string.IsNullOrEmpty(t) || t.Length > 4000 && !t.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        if (t.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) && t.Contains(";base64,", StringComparison.OrdinalIgnoreCase)) return t;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.AbsoluteUri : null;
    }

    /// <summary>
    /// What the verified bytes are, for the preview: null = a usable original; otherwise why it is probably not the original
    /// (a thumbnail, or smaller than the source claimed). Decided on the real decoded size, never on the URL.
    /// </summary>
    public static string? ThumbnailWarning(int w, int h, int claimedW, int claimedH)
    {
        if (claimedW > 0 && w > 0 && w * 2 <= claimedW) return $"This is a {w}×{h} copy; the source says the original is {claimedW}×{claimedH}. Open the source for the original.";
        if (w > 0 && (w < 800 || h < 450)) return $"This is only {w}×{h}, probably a thumbnail. Open the source page for the original, or import a file.";
        return null;
    }

    // ---------- v1.51 SteamGridDB Heroes (steamgriddb.com/api/v2, the user's own key) ----------

    public static string SgdbSearchQuery(string apiBase, string term) => $"{apiBase.TrimEnd('/')}/search/autocomplete/{Uri.EscapeDataString(term.Trim())}";

    /// <summary>Heroes of a Steam AppID or a SteamGridDB game: static images, nsfw and humor off (also checked on each result).</summary>
    public static string SgdbHeroesQuery(string apiBase, int? steamAppId, int? gameId, int page) =>
        $"{apiBase.TrimEnd('/')}/heroes/{(steamAppId is int a ? $"steam/{a}" : $"game/{gameId}")}?types=static&nsfw=false&humor=false&page={Math.Max(0, page - 1)}";

    public static List<SgdbGame> ParseSgdbGames(JsonNode? d)
    {
        var list = new List<SgdbGame>();
        if (d?["data"] is not JsonArray arr) return list;
        foreach (var x in arr)
        {
            int id = Int(x?["id"]); string? name = x?["name"]?.ToString();
            if (id <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            long rd = 0; try { rd = x!["release_date"]?.GetValue<long>() ?? 0; } catch (Exception e) when (e is InvalidOperationException or FormatException) { }
            list.Add(new SgdbGame(id, name!, rd > 0 ? DateTimeOffset.FromUnixTimeSeconds(rd).Year : null));
        }
        return list;
    }

    /// <summary>The game a text means: an exact name match (case-insensitive), or the only result; null = the user has to choose.</summary>
    public static SgdbGame? PickSgdbGame(IReadOnlyList<SgdbGame> games, string term)
    {
        if (games.Count == 1) return games[0];
        var exact = games.Where(g => string.Equals(g.Name.Trim(), term.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return exact.Count == 1 ? exact[0] : null;
    }

    /// <summary>Heroes are wide banners (3840×1240, 1920×620). v1.52 the same size rule as every source, on both dimensions: a 3840×1240
    /// banner is shown under Any size only (the ones left out are counted in <see cref="BgSearchResult.SizeFiltered"/>).</summary>
    public static BgSearchResult ParseSgdbHeroes(JsonNode? d, BgSize s, int page)
    {
        if (d?["data"] is not JsonArray arr) return BgSearchResult.Fail("error");
        var hits = new List<BgHit>();
        int small = 0;
        foreach (var x in arr)
        {
            if (x is null || x["nsfw"]?.ToString() == "true" || x["humor"]?.ToString() == "true") continue;
            int w = Int(x["width"]), h = Int(x["height"]);
            string? url = x["url"]?.ToString(), thumb = x["thumb"]?.ToString() ?? url;
            if (!Https(url) || !Https(thumb)) continue;
            if (!FitsHero(w, h, s)) { small++; continue; } // v1.58 wide heroes by their width
            string id = x["id"]?.ToString() ?? url!;
            string? author = x["author"]?["name"]?.ToString();
            hits.Add(new BgHit(BgSource.SteamGridDb, id, thumb!, url!, $"https://www.steamgriddb.com/hero/{id}", w, h, author is { Length: > 0 } ? $"https://www.steamgriddb.com/hero/{id} ({author})" : null));
        }
        return new BgSearchResult(hits.Count == 0 && page <= 1 ? "none" : "ok", hits, arr.Count >= 50, SizeFiltered: small);
    }

    /// <summary>
    /// v1.53 Wallpaper Abyss (Alpha Coders) API 4.0 (api.alphacoders.com/api/instructions): GET /search, the key as <c>auth</c>,
    /// desktop wallpapers only, best rated first, 30 per page, the size as width/height with operator=min. The key is never logged:
    /// the URL with it is built only inside the client.
    /// </summary>
    public static string AlphaCodersQuery(string apiBase, string term, BgSize s, int page, string key) =>
        $"{apiBase.TrimEnd('/')}/search?auth={Uri.EscapeDataString(key.Trim())}&term={Uri.EscapeDataString(term.Trim().Length > 128 ? term.Trim()[..128] : term.Trim())}&content_type=wallpaper&sort=highest_rated&page={Math.Max(1, page)}"
        + (s == BgSize.Any ? "" : $"&width={Min(s).W}&height={Min(s).H}&operator=min");

    /// <summary>
    /// v1.55 Wallpaper Abyss matches single words: "Tsui no Sora Remake" returned No Game No Life's Sora, Resident Evil 4's "Separate Ways
    /// remake", Kingdom Hearts and Final Fantasy VII Remake, none of them the title. A hit is relevant when its name, its description
    /// (alt text) or one of its tags holds the whole search text as a phrase, or a tag is the title without its edition words
    /// ("Tsui no Sora" for "Tsui no Sora Remake"). Everything else is a weak match, shown only on Broader search.
    /// </summary>
    public static bool AlphaCodersRelevant(JsonNode x, string term)
    {
        var t = Norm(term);
        if (t.Length == 0) return true;
        var tags = (x["tags"] as JsonArray)?.Select(g => Norm(g is JsonObject o ? o["name"]?.ToString() ?? "" : g?.ToString() ?? "")).Where(g => g.Length > 0).ToList() ?? [];
        bool Has(string? text) => text is not null && (" " + Norm(text) + " ").Contains(" " + t + " ", StringComparison.Ordinal);
        if (Has(x["name"]?.ToString()) || Has(x["alt_text"]?.ToString()) || tags.Any(g => (" " + g + " ").Contains(" " + t + " ", StringComparison.Ordinal))) return true;
        var bare = BareTitle(t);
        return bare.Length >= 4 && bare != t && tags.Any(g => g == bare || g.StartsWith(bare + " ", StringComparison.Ordinal));
    }

    private static readonly string[] EditionWords = ["remake", "remastered", "remaster", "standalone", "hd", "definitive edition", "complete edition", "edition", "director s cut", "anniversary"];

    /// <summary>v1.55 a normalized title without trailing edition words ("tsui no sora remake" → "tsui no sora").</summary>
    public static string BareTitle(string normalized)
    {
        var t = normalized;
        for (bool cut = true; cut;)
        {
            cut = false;
            foreach (var w in EditionWords)
                if (t.EndsWith(" " + w, StringComparison.Ordinal)) { t = t[..^(w.Length + 1)].TrimEnd(); cut = true; }
        }
        return t;
    }

    public static BgSearchResult ParseAlphaCoders(JsonNode? d, BgSize s, int page, string? relevantTo = null)
    {
        if (d is null) return BgSearchResult.Fail("error");
        if (d["success"]?.ToString() is "false" or "False")
            return BgSearchResult.Fail(d["error"]?.ToString() switch { "invalid_auth" or "missing_auth" => "badkey", "rate_limit" => "rate_limited", "invalid_page" => "none", _ => "error" });
        if (d["contents"] is not JsonArray arr) return BgSearchResult.Fail("error");
        var hits = new List<BgHit>();
        int small = 0, weak = 0;
        foreach (var x in arr)
        {
            if (x is null) continue;
            int w = Int(x["width"]), h = Int(x["height"]);
            string? src = x["src"]?.ToString(), thumb = x["thumb_350"]?.ToString() ?? x["thumb"]?.ToString() ?? x["thumb_800"]?.ToString(), pageUrl = x["url_page"]?.ToString();
            if (!Https(src) || !Https(thumb)) continue;
            if (relevantTo is not null && !AlphaCodersRelevant(x, relevantTo)) { weak++; continue; }
            if (!Fits(w, h, s)) { small++; continue; }
            string id = x["content_id"]?.ToString() ?? src!;
            hits.Add(new BgHit(BgSource.AlphaCoders, id, thumb!, src!, Https(pageUrl) ? pageUrl! : $"https://wall.alphacoders.com/big.php?i={id}", w, h, null));
        }
        return new BgSearchResult(hits.Count == 0 && page <= 1 ? "none" : "ok", Order(hits), arr.Count >= 30, SizeFiltered: small, Weak: weak);
    }

    /// <summary>v1.52 a game's poster for the edition chooser: static 600×900 grids, nsfw and humor off.</summary>
    public static string SgdbPosterQuery(string apiBase, int gameId) =>
        $"{apiBase.TrimEnd('/')}/grids/game/{gameId}?dimensions=600x900&types=static&nsfw=false&humor=false";

    public static string? ParseSgdbPoster(JsonNode? d)
    {
        if (d?["data"] is not JsonArray arr) return null;
        foreach (var x in arr)
        {
            if (x is null || x["nsfw"]?.ToString() == "true" || x["humor"]?.ToString() == "true") continue;
            var t = x["thumb"]?.ToString() ?? x["url"]?.ToString();
            if (Https(t)) return t;
        }
        return null;
    }

    private static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();

    /// <summary>
    /// v1.52 the edition chooser's order: the strongest matches first, by year within each group. 0 = the name is the text ("Silent Hill 2"
    /// 2001 and 2024 side by side); 1 = the text and then more ("Silent Hill 2: Restless Dreams", regional editions); 2 = the text inside a
    /// longer name; 3 = every word of the text somewhere; 4 = weaker matches (other entries of the series). Unknown years last in a group.
    /// </summary>
    public static List<(SgdbGame Game, int Group)> RankSgdbGames(IEnumerable<SgdbGame> games, string term)
    {
        var t = Norm(term);
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int Group(SgdbGame g)
        {
            var n = Norm(g.Name);
            if (n == t) return 0;
            if (t.Length > 0 && n.StartsWith(t + " ", StringComparison.Ordinal)) return 1;
            if (t.Length > 0 && (" " + n + " ").Contains(" " + t + " ", StringComparison.Ordinal)) return 2;
            var nw = n.Split(' ').ToHashSet();
            return words.Length > 0 && words.All(nw.Contains) ? 3 : 4;
        }
        return games.Select((g, i) => (g, grp: Group(g), i)).OrderBy(x => x.grp).ThenBy(x => x.g.Year ?? int.MaxValue).ThenBy(x => x.i)
            .Select(x => (x.g, x.grp)).ToList();
    }

    internal static bool Https(string? u) => u is not null && u.Length < 600
        && (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)); // the local stand-in in tests
    private static int Int(JsonNode? n) { try { return n is null ? 0 : n.GetValue<int>(); } catch (Exception e) when (e is InvalidOperationException or FormatException) { return int.TryParse(n?.ToString(), out var v) ? v : 0; } }
}

/// <summary>
/// v1.50 the background search's network side. Only called on an explicit search; thumbnails are fetched into memory for the grid,
/// originals only for a preview or Apply. Base addresses can be pointed at a local stand-in (VNLIBRARY_DEBUG_WALLHAVEN_API,
/// VNLIBRARY_DEBUG_DANBOORU_API) for tests. A 429 is "rate_limited"; no connection is "offline"; neither blocks the UI.
/// </summary>
public sealed class BackgroundSearchClient
{
    private readonly HttpClient _http;
    public string WallhavenApi { get; }
    public string DanbooruApi { get; }

    public string SteamGridDbApi { get; }
    /// <summary>v1.51 the user's SteamGridDB key (read when needed; null = SteamGridDB is skipped, the other sources still work).</summary>
    public Func<string?> SteamGridDbKey { get; set; } = () => null;
    /// <summary>v1.53 the Wallpaper Abyss (Alpha Coders) key (Settings › Integrations); none: the source answers "nokey".</summary>
    public Func<string?> AlphaCodersKey { get; set; } = () => null;
    public string AlphaCodersApi { get; init; } = "https://api.alphacoders.com/4.0";

    /// <summary>v1.53 Wallpaper Abyss search; failures are told apart (no key, refused key, rate limit, offline, unreadable/empty).</summary>
    public async Task<BgSearchResult> SearchAlphaCodersAsync(string query, BgSize size, int page, CancellationToken ct, bool broader = false)
    {
        var key = AlphaCodersKey();
        if (string.IsNullOrWhiteSpace(key)) return BgSearchResult.Fail("nokey");
        if (string.IsNullOrWhiteSpace(query)) return BgSearchResult.Fail("none");
        // v1.55 the outbound term is logged (never the key); normal search keeps only hits that name the title (AlphaCodersRelevant)
        Log.Info($"Background search (Wallpaper Abyss): term '{query.Trim()}' page {page}{(broader ? " (broader: weak matches kept)" : "")}");
        try { return BackgroundSearchRules.ParseAlphaCoders(await Get(BackgroundSearchRules.AlphaCodersQuery(AlphaCodersApi, query, size, page, key), ct, okStatus: true).ConfigureAwait(false), size, page, broader ? null : query); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Limited) { return BgSearchResult.Fail("rate_limited"); }
        catch (Empty e) { Log.Warn($"Background search (Wallpaper Abyss): empty answer ({e.Message})"); return BgSearchResult.Fail("empty"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Log.Info($"Background search (Wallpaper Abyss): no connection ({ex.GetType().Name})"); return BgSearchResult.Fail("offline"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { Log.Warn($"Background search (Wallpaper Abyss): unreadable answer ({ex.GetType().Name})"); return BgSearchResult.Fail("error"); }
    }

    public BackgroundSearchClient(string? wallhavenApi = null, string? danbooruApi = null, HttpClient? http = null, string? steamGridDbApi = null)
    {
        WallhavenApi = wallhavenApi ?? "https://wallhaven.cc/api/v1";
        DanbooruApi = danbooruApi ?? "https://danbooru.donmai.us";
        SteamGridDbApi = steamGridDbApi ?? "https://www.steamgriddb.com/api/v2";
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (http is null) _http.DefaultRequestHeaders.UserAgent.ParseAdd("VNLibrary/1.51 (local game launcher)");
    }

    /// <summary>
    /// v1.51 SteamGridDB Heroes: by a confirmed Steam AppID, by a chosen SteamGridDB game, or by text (autocomplete; one clear match is
    /// used, several come back as <see cref="BgSearchResult.Choices"/> for the user to pick). Without a key: "nokey".
    /// </summary>
    public async Task<BgSearchResult> SearchSteamGridDbAsync(string query, int? steamAppId, int? gameId, BgSize size, int page, CancellationToken ct)
    {
        var key = SteamGridDbKey();
        if (string.IsNullOrWhiteSpace(key)) return BgSearchResult.Fail("nokey");
        try
        {
            List<SgdbGame>? ranked = null;
            SgdbGame? picked = null;
            if (steamAppId is null && gameId is null)
            {
                if (string.IsNullOrWhiteSpace(query)) return BgSearchResult.Fail("none");
                var games = BackgroundSearchRules.ParseSgdbGames(await Get(BackgroundSearchRules.SgdbSearchQuery(SteamGridDbApi, query), ct, key).ConfigureAwait(false));
                if (games.Count == 0) return BgSearchResult.Fail("none");
                ranked = BackgroundSearchRules.RankSgdbGames(games, query).Select(x => x.Game).ToList();
                if (BackgroundSearchRules.PickSgdbGame(games, query) is not { } g) return new BgSearchResult("choose", [], false, Choices: ranked);
                gameId = g.Id; picked = g;
            }
            var r = BackgroundSearchRules.ParseSgdbHeroes(await Get(BackgroundSearchRules.SgdbHeroesQuery(SteamGridDbApi, steamAppId, gameId, page), ct, key).ConfigureAwait(false), size, page);
            return r with { Tag = steamAppId is int a ? $"steam:{a}" : $"sgdb:{gameId}", Choices = ranked, Game = picked };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Limited) { return BgSearchResult.Fail("rate_limited"); }
        catch (Unauthorized) { Log.Info("Background search (SteamGridDB): key refused"); return BgSearchResult.Fail("badkey"); }
        catch (HttpRequestException ex) when (ex.Message == "HTTP 404") { return BgSearchResult.Fail("none"); }
        catch (Empty e) { Log.Warn($"Background search (SteamGridDB): empty answer ({e.Message}), after one retry"); return BgSearchResult.Fail("empty"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { Log.Info($"Background search (SteamGridDB): no connection ({ex.GetType().Name})"); return BgSearchResult.Fail("offline"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { Log.Warn($"Background search (SteamGridDB): unreadable answer ({ex.Message})"); return BgSearchResult.Fail("error"); }
    }

    /// <summary>v1.52 every SteamGridDB game for a text, strongest match first (Change game); "nokey"/"offline"/… as for a search.</summary>
    public async Task<BgSearchResult> SteamGridDbGamesAsync(string query, CancellationToken ct)
    {
        var key = SteamGridDbKey();
        if (string.IsNullOrWhiteSpace(key)) return BgSearchResult.Fail("nokey");
        try
        {
            var games = BackgroundSearchRules.ParseSgdbGames(await Get(BackgroundSearchRules.SgdbSearchQuery(SteamGridDbApi, query), ct, key).ConfigureAwait(false));
            return games.Count == 0 ? BgSearchResult.Fail("none") : new BgSearchResult("choose", [], false, Choices: BackgroundSearchRules.RankSgdbGames(games, query).Select(x => x.Game).ToList());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Limited) { return BgSearchResult.Fail("rate_limited"); }
        catch (Unauthorized) { return BgSearchResult.Fail("badkey"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return BgSearchResult.Fail("offline"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return BgSearchResult.Fail("error"); }
    }

    /// <summary>v1.52 the thumbnail URL of a game's poster (edition chooser), or null.</summary>
    public async Task<string?> SteamGridDbPosterAsync(int gameId, CancellationToken ct)
    {
        var key = SteamGridDbKey();
        if (string.IsNullOrWhiteSpace(key)) return null;
        try { return BackgroundSearchRules.ParseSgdbPoster(await Get(BackgroundSearchRules.SgdbPosterQuery(SteamGridDbApi, gameId), ct, key).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is Limited or Unauthorized or HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>v1.51 what a download gave: the bytes, or why there are none ("http 404", "not an image (text/html)", "too large", "offline").</summary>
    public sealed record Fetch(byte[]? Bytes, string? Error, string? ContentType);

    /// <summary>v1.51 an original for the preview: any HTTP(S) URL the user chose (or a data:image URI), with the page as Referer when known.
    /// A text/HTML answer is refused before decoding (a page, not the image).</summary>
    public async Task<Fetch> FetchAsync(string url, long maxBytes, string? referer, CancellationToken ct)
    {
        if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            int comma = url.IndexOf(',');
            try { var b = Convert.FromBase64String(url[(comma + 1)..]); return b.Length > maxBytes ? new(null, "too large", null) : new(b, null, url[5..url.IndexOf(';')]); }
            catch (FormatException) { return new(null, "unreadable data link", null); }
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (referer is not null && Uri.TryCreate(referer, UriKind.Absolute, out var rf) && rf.Scheme is "https" or "http") req.Headers.Referrer = rf;
            req.Headers.Accept.ParseAdd("image/avif,image/webp,image/png,image/jpeg,image/*;q=0.8,*/*;q=0.5");
            using var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) return new(null, $"HTTP {(int)r.StatusCode}", null);
            var type = r.Content.Headers.ContentType?.MediaType;
            if (type is not null && (type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || type.Contains("json") || type.Contains("xml") && !type.Contains("svg")))
                return new(null, $"not an image ({type}): probably a web page", type);
            if (r.Content.Headers.ContentLength > maxBytes) return new(null, "too large", type);
            var bytes = await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length > maxBytes ? new(null, "too large", type) : new(bytes, null, type);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException) { return new(null, ex is TaskCanceledException ? "timed out" : "couldn't connect", null); }
    }

    /// <summary>v1.53 SteamGridDB grids (posters, 600×900 and larger) by Steam AppID or SteamGridDB game, for Find a poster.</summary>
    public async Task<BgSearchResult> SearchSteamGridDbGridsAsync(string query, int? steamAppId, int? gameId, int page, CancellationToken ct)
    {
        var key = SteamGridDbKey();
        if (string.IsNullOrWhiteSpace(key)) return BgSearchResult.Fail("nokey");
        try
        {
            if (steamAppId is null && gameId is null)
            {
                var games = BackgroundSearchRules.ParseSgdbGames(await Get(BackgroundSearchRules.SgdbSearchQuery(SteamGridDbApi, query), ct, key).ConfigureAwait(false));
                if (BackgroundSearchRules.PickSgdbGame(games, query) is not { } g) return BgSearchResult.Fail("none");
                gameId = g.Id;
            }
            var url = $"{SteamGridDbApi.TrimEnd('/')}/grids/{(steamAppId is int a ? $"steam/{a}" : $"game/{gameId}")}?dimensions=600x900,660x930,342x482&types=static&nsfw=false&humor=false&page={Math.Max(0, page - 1)}";
            var d = await Get(url, ct, key).ConfigureAwait(false);
            if (d?["data"] is not JsonArray arr) return BgSearchResult.Fail("error");
            var hits = new List<BgHit>();
            foreach (var x in arr)
            {
                if (x is null || x["nsfw"]?.ToString() == "true" || x["humor"]?.ToString() == "true") continue;
                string? u = x["url"]?.ToString(), t = x["thumb"]?.ToString() ?? u; string id = x["id"]?.ToString() ?? u ?? "";
                if (!Https(u) || !Https(t)) continue;
                hits.Add(new BgHit(BgSource.SteamGridDb, "grid" + id, t!, u!, $"https://www.steamgriddb.com/grid/{id}", Int(x["width"]), Int(x["height"]), null));
            }
            return new BgSearchResult(hits.Count == 0 && page <= 1 ? "none" : "ok", hits, arr.Count >= 50);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Limited) { return BgSearchResult.Fail("rate_limited"); }
        catch (Unauthorized) { return BgSearchResult.Fail("badkey"); }
        catch (HttpRequestException ex) when (ex.Message == "HTTP 404") { return BgSearchResult.Fail("none"); }
        catch (Empty) { return BgSearchResult.Fail("empty"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return BgSearchResult.Fail("offline"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { Log.Warn($"Background search (SteamGridDB grids): unreadable answer ({ex.GetType().Name})"); return BgSearchResult.Fail("error"); }
    }

    private static bool Https(string? u) => u is not null && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    private static int Int(JsonNode? n) { try { return n is null ? 0 : n.GetValue<int>(); } catch (Exception e) when (e is InvalidOperationException or FormatException) { return int.TryParse(n?.ToString(), out var v) ? v : 0; } }

    /// <summary>v1.53 the shape to ask Wallhaven for (Landscape for backgrounds, as before; Portrait for posters…).</summary>
    public BgShape WallhavenShape { get; set; } = BgShape.Landscape;

    public async Task<BgSearchResult> SearchAsync(BgSource src, string query, BgSize size, int page, string? knownTag, CancellationToken ct, BgShape shape = BgShape.Landscape,
        IReadOnlyList<string>? tagHints = null, bool animeOnly = false)
    {
        if (string.IsNullOrWhiteSpace(query)) return BgSearchResult.Fail("none");
        try
        {
            if (src == BgSource.Wallhaven)
                return BackgroundSearchRules.ParseWallhaven(await Get(BackgroundSearchRules.WallhavenQuery(WallhavenApi, query, size, page, shape, animeOnly), ct).ConfigureAwait(false), size);
            // v1.83 the prefix list first (qualified tags of the same name), then the looser "words anywhere" list
            var tag = knownTag ?? BackgroundSearchRules.PickTag(await Get(BackgroundSearchRules.DanbooruTagsPrefixQuery(DanbooruApi, query), ct).ConfigureAwait(false), query, tagHints)
                ?? BackgroundSearchRules.PickTag(await Get(BackgroundSearchRules.DanbooruTagsQuery(DanbooruApi, query), ct).ConfigureAwait(false), query, tagHints);
            if (tag is null) return BgSearchResult.Fail("none");
            return BackgroundSearchRules.ParseDanbooru(await Get(BackgroundSearchRules.DanbooruPostsQuery(DanbooruApi, tag, page), ct).ConfigureAwait(false), size, tag);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Limited) { Log.Info($"Background search ({src}): rate limited"); return BgSearchResult.Fail("rate_limited"); }
        catch (Empty e) { Log.Warn($"Background search ({src}): empty answer ({e.Message}), after one retry"); return BgSearchResult.Fail("empty"); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Info($"Background search ({src}): no connection ({ex.GetType().Name})");
            return BgSearchResult.Fail("offline");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            Log.Warn($"Background search ({src}): unreadable answer ({ex.Message})");
            return BgSearchResult.Fail("error");
        }
    }

    public async Task<byte[]?> BytesAsync(string url, long maxBytes, CancellationToken ct)
    {
        try
        {
            using var r = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode || r.Content.Headers.ContentLength > maxBytes) return null;
            var b = await r.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return b.Length > maxBytes ? null : b;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    private sealed class Limited : Exception;
    private sealed class Unauthorized : Exception;
    /// <summary>v1.53 a provider answered without a body (seen live: SteamGridDB, 007 First Light, 2026-12-11 22:01, HTTP success and
    /// zero bytes; the same request answered 28 heroes later). Told apart from an unreadable answer and from "no matches".</summary>
    private sealed class Empty(string what) : Exception(what);

    /// <param name="okStatus">v1.53 read the body of an error status too (Alpha Coders explains failures in JSON).</param>
    private async Task<JsonNode?> Get(string url, CancellationToken ct, string? bearer = null, bool okStatus = false)
    {
        for (int attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (bearer is not null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer.Trim());
            using var r = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (r.StatusCode == (HttpStatusCode)429) throw new Limited();
            if (bearer is not null && r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new Unauthorized();
            if (!r.IsSuccessStatusCode && !okStatus) throw new HttpRequestException($"HTTP {(int)r.StatusCode}");
            var body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                // an empty answer once is retried after a short pause; twice is the provider's problem, reported as such
                if (attempt == 1) { await Task.Delay(700, ct).ConfigureAwait(false); continue; }
                throw new Empty($"HTTP {(int)r.StatusCode}, {r.Content.Headers.ContentType?.MediaType ?? "no type"}, 0 bytes");
            }
            return JsonNode.Parse(body);
        }
    }
}

/// <summary>
/// v1.51 the user's SteamGridDB API key (steamgriddb.com → Preferences → API), kept only on this PC in <c>steamgriddb.key</c> next to
/// the profile, encrypted with Windows DPAPI for the current user (like the Steam Web API key). Never logged or shown again.
/// </summary>
public sealed class SteamGridDbKeyStore(string root)
{
    public const string FileName = "steamgriddb.key";
    public string PathName => System.IO.Path.Combine(root, FileName);
    public bool HasKey => System.IO.File.Exists(PathName);
    public static bool LooksLikeKey(string? k) => k is not null && k.Trim().Length is >= 24 and <= 64 && k.Trim().All(char.IsAsciiLetterOrDigit);

    public void Save(string key)
    {
        if (!LooksLikeKey(key)) throw new ArgumentException("A SteamGridDB API key is 32 letters and digits (steamgriddb.com → Preferences → API).");
        System.IO.File.WriteAllBytes(PathName, Steam.SteamOwnedService.Dpapi.Protect(System.Text.Encoding.UTF8.GetBytes(key.Trim())));
    }

    public void Forget() { try { System.IO.File.Delete(PathName); } catch (System.IO.IOException) { } }

    public string? Read()
    {
        try { return HasKey ? System.Text.Encoding.UTF8.GetString(Steam.SteamOwnedService.Dpapi.Unprotect(System.IO.File.ReadAllBytes(PathName))) : null; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}

/// <summary>v1.53 the user's Wallpaper Abyss (Alpha Coders) API key (api.alphacoders.com), kept only on this PC in <c>alphacoders.key</c>,
/// encrypted with Windows DPAPI for the current user like the SteamGridDB key. Never logged or shown again; never in backups.</summary>
public sealed class AlphaCodersKeyStore(string root)
{
    public const string FileName = "alphacoders.key";
    public string PathName => System.IO.Path.Combine(root, FileName);
    public bool HasKey => System.IO.File.Exists(PathName);
    public static bool LooksLikeKey(string? k) => k is not null && k.Trim().Length is >= 16 and <= 80 && k.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public void Save(string key)
    {
        if (!LooksLikeKey(key)) throw new ArgumentException("That doesn't look like an Alpha Coders API key (letters and digits, from api.alphacoders.com).");
        System.IO.File.WriteAllBytes(PathName, Steam.SteamOwnedService.Dpapi.Protect(System.Text.Encoding.UTF8.GetBytes(key.Trim())));
    }

    public void Forget() { try { System.IO.File.Delete(PathName); } catch (System.IO.IOException) { } }

    public string? Read()
    {
        try { return HasKey ? System.Text.Encoding.UTF8.GetString(Steam.SteamOwnedService.Dpapi.Unprotect(System.IO.File.ReadAllBytes(PathName))) : null; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
