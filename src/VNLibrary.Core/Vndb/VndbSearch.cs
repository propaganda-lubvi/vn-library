using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VNLibrary.Core.Models;

namespace VNLibrary.Core.Vndb;

/// <summary>v1.75 a saved work's chosen edition (see <see cref="WantToReadItem.Edition"/>).</summary>
public sealed record WantEdition(string ReleaseId, string Title, string? Released, int? SteamAppId);

/// <summary>v1.75 Search VNDB's sort modes and filters.</summary>
public enum VsSort { Popular, Rated, Newest }

public sealed record VsFilters(bool English, bool Released, bool Under20)
{
    public static readonly VsFilters None = new(false, false, false);
    public bool Any => English || Released || Under20;
}

/// <summary>A result: the work, and the verified edition the query named (a release title, or the release of a Steam link), if any.</summary>
public sealed record VsHit(DiscoverVn Vn, WantEdition? Edition, bool Exact);

/// <summary>
/// v1.75 Search VNDB's ranking and filters (TV Mode › Want to read › Search VNDB).
/// <list type="bullet">
/// <item>Exact matches first: a work whose title or original title equals the query, or whose verified release (edition) does; then the
/// rest in the chosen order: Most popular = VNDB vote count, Best rated = rating (votes break ties), Newest = release date (unknown last).
/// Popularity orders an ambiguous query ("everlasting") without burying an exact title.</item>
/// <item>Filters go to VNDB with the query (English, released), so they apply to the whole result set; Under 20 h also asks VNDB for
/// length categories up to Medium and then keeps a work only when its known estimate is under 20 h, or (no estimate) its category fits
/// entirely below 20 h (Very short, Short). Unknown lengths are left out of that filter.</item>
/// <item>A Steam store URL or "steam:AppID" looks up the releases VNDB links to that AppID (the edition keeps its store identity);
/// a title alias alone never produces a store link.</item>
/// </list>
/// </summary>
public static class VndbSearch
{
    public const int Page = 60;
    public const int UnderMinutes = 20 * 60;

    private static readonly Regex SteamLink = new(@"(?:store\.steampowered\.com/app/|steamcommunity\.com/app/|^steam:)(\d{2,9})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The Steam AppID in a pasted store URL or "steam:123", else null (a bare number is not taken for an AppID).</summary>
    public static int? SteamAppIn(string? query) =>
        query is { Length: > 0 } q && SteamLink.Match(q.Trim()) is { Success: true } m && int.TryParse(m.Groups[1].Value, out int a) && a > 0 ? a : null;

    public static bool Searchable(string? query) => SteamAppIn(query) is not null || VndbTitleSearch.Searchable(query);

    /// <summary>The VNDB filter for the query and filters (a new node each call: a node can belong to one request only).</summary>
    public static JsonNode Filter(string query, VsFilters f)
    {
        var (q, _) = VndbTitleSearch.Request(query);
        var parts = new List<JsonNode> { q };
        if (f.English) parts.Add(new JsonArray("lang", "=", "en"));
        if (f.Released) parts.Add(new JsonArray("released", "<=", "today"));
        // Under 20 h is decided per work (VndbSearch.Under20): VNDB has no range filter for the length estimate
        return parts.Count == 1 ? parts[0] : new JsonArray(new JsonNode[] { "and" }.Concat(parts).ToArray());
    }

    /// <summary>VNDB's sort for a mode (always descending).</summary>
    public static string SortField(VsSort s) => s switch { VsSort.Rated => "rating", VsSort.Newest => "released", _ => "votecount" };

    /// <summary>Under 20 h: a known estimate under 20 hours, or (no estimate) Very short / Short. Unknown: false.</summary>
    public static bool Under20(DiscoverVn v) =>
        v.LengthMinutes is int m && m > 0 && v.LengthVotes > 0 ? m < UnderMinutes : v.LengthCategory is 1 or 2;

    /// <summary>Released: a full date or year in the past (TBA and future dates are unreleased).</summary>
    public static bool IsReleased(string? released, DateTime today) =>
        released is { Length: >= 4 } r && char.IsDigit(r[0]) && string.CompareOrdinal(r, today.ToString("yyyy-MM-dd")[..Math.Min(r.Length, 10)]) <= 0;

    private static string Key(string? s) => WantSearch.Normalize(s).Replace(" ", "");

    /// <summary>The query names this work exactly (its title or original title).</summary>
    public static bool ExactTitle(DiscoverVn v, string query)
    {
        string q = Key(query);
        return q.Length > 0 && (Key(v.Title) == q || Key(v.AltTitle) == q);
    }

    /// <summary>The query names this release exactly (its title or original title): a verified edition.</summary>
    public static bool ExactRelease(VndbRelease r, string query)
    {
        string q = Key(query);
        return q.Length > 0 && (Key(r.Title) == q || Key(r.AltTitle) == q);
    }

    /// <summary>An edition from a release (its first Steam AppID VNDB links, when any).</summary>
    public static WantEdition EditionOf(VndbRelease r, int? preferApp = null) =>
        new(r.Id, r.Title, r.Released, preferApp is int p && r.SteamAppIds.Contains(p) ? p : r.SteamAppIds.FirstOrDefault() is int a and > 0 ? a : null);

    /// <summary>Orders hits: exact first (in the order found), then the rest by the sort mode. Deduplicates by work (an edition wins).</summary>
    public static List<VsHit> Order(IEnumerable<VsHit> hits, VsSort sort)
    {
        var byWork = new Dictionary<string, VsHit>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var h in hits)
        {
            if (byWork.TryGetValue(h.Vn.Id, out var have))
            {
                byWork[h.Vn.Id] = have with { Edition = have.Edition ?? h.Edition, Exact = have.Exact || h.Exact };
                continue;
            }
            byWork[h.Vn.Id] = h; order.Add(h.Vn.Id);
        }
        var list = order.Select(id => byWork[id]).ToList();
        var exact = list.Where(h => h.Exact).ToList();
        var rest = list.Where(h => !h.Exact);
        rest = sort switch
        {
            VsSort.Rated => rest.OrderByDescending(h => h.Vn.Rating ?? -1).ThenByDescending(h => h.Vn.VoteCount),
            VsSort.Newest => rest.OrderByDescending(h => h.Vn.Released is { Length: >= 4 } r && char.IsDigit(r[0]) ? r : "").ThenByDescending(h => h.Vn.VoteCount),
            _ => rest.OrderByDescending(h => h.Vn.VoteCount).ThenByDescending(h => h.Vn.Rating ?? -1),
        };
        return exact.Concat(rest).ToList();
    }

    /// <summary>The card's short second line: year (or Unreleased), length, rating — only what is known.</summary>
    public static string CardLine(DiscoverVn v, WantEdition? e)
    {
        var parts = new List<string>();
        string? rel = e?.Released ?? v.Released;
        if (DetailsFacts.Year(rel) is { } y) parts.Add(y);
        if (DetailsFacts.Length(v.LengthMinutes, v.LengthVotes, v.LengthCategory) is { } l) parts.Add(l.Replace("about ", "~"));
        if (v.Rating is double r && r > 0) parts.Add($"★ {r / 10:0.0}");
        return string.Join(" · ", parts);
    }

    /// <summary>Recent searches: this one first, no duplicates (case-insensitive), at most 8.</summary>
    public static List<string> Remember(IEnumerable<string> recent, string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return recent.ToList();
        return new[] { q }.Concat(recent.Where(r => !string.Equals(r.Trim(), q, StringComparison.OrdinalIgnoreCase))).Take(8).ToList();
    }
}
