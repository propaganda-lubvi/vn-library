using System.Text.Json.Nodes;

namespace VNLibrary.Core.Models;

/// <summary>
/// v1.26 a lightweight bookmark for one edition (Steam or local): a short title ("Chapter 3: the rooftop", "Before the route
/// split") and an optional note. Kept in VN Library's own data (preview-data.json "bookmarks"), never in the game's saves.
/// </summary>
public sealed record Bookmark
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid EntryId { get; init; }
    public string Title { get; init; } = "";
    public string? Note { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; init; }
    /// <summary>v1.83 Quick bookmark: a screenshot of the game from its latest session (an existing capture or Steam screenshot; never the launcher).</summary>
    public string? Shot { get; init; }
    /// <summary>v1.83 the recorded play time when the bookmark was made, and when that session ended.</summary>
    public long? PlayedSeconds { get; init; }
    public DateTime? SessionUtc { get; init; }
}

public sealed class BookmarkSet
{
    public const int MaxTitleLength = 80, MaxNoteLength = 2000;
    private readonly List<Bookmark> _items = new();
    public IReadOnlyList<Bookmark> Items => _items;
    public event Action? Changed;

    public BookmarkSet() { }
    public BookmarkSet(IEnumerable<Bookmark> items)
    {
        foreach (var b in items)
        {
            var t = CleanTitle(b.Title);
            if (t.Length == 0 || b.EntryId == Guid.Empty || _items.Any(x => x.Id == b.Id)) continue;
            _items.Add(b with { Title = t, Note = CleanNote(b.Note) });
        }
    }

    public static string CleanTitle(string? s)
    {
        var t = string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length > MaxTitleLength ? t[..MaxTitleLength].TrimEnd() : t;
    }

    public static string? CleanNote(string? s)
    {
        var t = (s ?? "").Replace("\r\n", "\n").Trim();
        if (t.Length == 0) return null;
        return t.Length > MaxNoteLength ? t[..MaxNoteLength] : t;
    }

    public Bookmark? Get(Guid id) => _items.FirstOrDefault(b => b.Id == id);

    /// <summary>The edition's bookmarks, newest first.</summary>
    public IReadOnlyList<Bookmark> Of(Guid entryId) => _items.Where(b => b.EntryId == entryId).OrderByDescending(b => b.UpdatedUtc ?? b.CreatedUtc).ToList();

    public int Count(Guid entryId) => _items.Count(b => b.EntryId == entryId);

    public Bookmark? Add(Guid entryId, string title, string? note, string? shot = null, long? playedSeconds = null, DateTime? sessionUtc = null)
    {
        var t = CleanTitle(title);
        if (t.Length == 0 || entryId == Guid.Empty) return null;
        var b = new Bookmark { EntryId = entryId, Title = t, Note = CleanNote(note), Shot = string.IsNullOrWhiteSpace(shot) ? null : shot, PlayedSeconds = playedSeconds, SessionUtc = sessionUtc };
        _items.Add(b);
        Changed?.Invoke();
        return b;
    }

    public bool Update(Guid id, string title, string? note)
    {
        int i = _items.FindIndex(b => b.Id == id);
        var t = CleanTitle(title);
        if (i < 0 || t.Length == 0) return false;
        var n = CleanNote(note);
        if (_items[i].Title == t && _items[i].Note == n) return false;
        _items[i] = _items[i] with { Title = t, Note = n, UpdatedUtc = DateTime.UtcNow };
        Changed?.Invoke();
        return true;
    }

    public bool Delete(Guid id)
    {
        if (_items.RemoveAll(b => b.Id == id) == 0) return false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Drops bookmarks of editions no longer in the library.</summary>
    public int Prune(IEnumerable<Guid> libraryIds)
    {
        var live = libraryIds.ToHashSet();
        int n = _items.RemoveAll(b => !live.Contains(b.EntryId));
        if (n > 0) Changed?.Invoke();
        return n;
    }

    public static JsonArray ToJson(IEnumerable<Bookmark> items)
    {
        var arr = new JsonArray();
        foreach (var b in items)
        {
            var o = new JsonObject { ["id"] = b.Id.ToString(), ["entryId"] = b.EntryId.ToString(), ["title"] = b.Title, ["createdUtc"] = b.CreatedUtc };
            if (b.Note is { } n) o["note"] = n;
            if (b.UpdatedUtc is { } u) o["updatedUtc"] = u;
            if (b.Shot is { } sh) o["shot"] = sh;
            if (b.PlayedSeconds is { } ps) o["playedSeconds"] = ps;
            if (b.SessionUtc is { } su) o["sessionUtc"] = su;
            arr.Add(o);
        }
        return arr;
    }

    public static List<Bookmark> FromJson(JsonNode? node)
    {
        var list = new List<Bookmark>();
        if (node is not JsonArray arr) return list;
        foreach (var o in arr.OfType<JsonObject>())
        {
            if (!PersonalJson.TryGuid(o["id"], out var id) || !PersonalJson.TryGuid(o["entryId"], out var entry)) continue;
            string title = o["title"] is JsonValue t && t.TryGetValue(out string? ts) ? ts ?? "" : "";
            string? note = o["note"] is JsonValue nv && nv.TryGetValue(out string? ns) ? ns : null;
            var created = o["createdUtc"] is JsonValue cv && cv.TryGetValue(out DateTime cd) ? cd : default;
            DateTime? updated = o["updatedUtc"] is JsonValue uv && uv.TryGetValue(out DateTime ud) ? ud : null;
            string? shot = o["shot"] is JsonValue sv && sv.TryGetValue(out string? ss) ? ss : null;
            long? played = o["playedSeconds"] is JsonValue pv && pv.TryGetValue(out long pl) ? pl : null;
            DateTime? session = o["sessionUtc"] is JsonValue qv && qv.TryGetValue(out DateTime qd) ? qd : null;
            list.Add(new Bookmark { Id = id, EntryId = entry, Title = title, Note = note, CreatedUtc = created, UpdatedUtc = updated, Shot = shot, PlayedSeconds = played, SessionUtc = session });
        }
        return list;
    }
}
