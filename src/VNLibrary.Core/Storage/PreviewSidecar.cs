using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VNLibrary.Core.Storage;

/// <summary>
/// v1.16 shared-profile protection. The stable build (1.2) shares the data folder but does not know the fields added since
/// (favorites, statuses, notes, session lengths, play time, …), so its next save silently drops them from library.json and
/// settings.json. This build therefore keeps its own copy of those fields in <c>preview-data.json</c>, keyed by the existing
/// entry ids, which the stable build never touches. library.json still receives them too, so older previews keep reading them.
///
/// Merge rule on load, per field: the sidecar is authoritative. A value found in library.json/settings.json is adopted only when
/// this build has never written or read that exact value for that field before ("seen" hashes) — i.e. it was written by another
/// build (first-run migration, or an edit made in an older preview). A field missing from the file (stable save) or holding an
/// already-seen value (a stale copy) never overrides the sidecar, so a cleared note cannot come back. Migration is just this
/// merge, so it is idempotent and safe to retry: until the sidecar is written, library.json still has the values.
/// </summary>
public sealed class PreviewSidecar
{
    public const string FileName = "preview-data.json";
    public const int SeenCap = 16;

    /// <summary>Entry fields (JSON names) the stable build does not know. Keep in sync with <see cref="Models.LibraryEntry"/>.</summary>
    public static readonly string[] EntryFields =
    [
        "favorite", "pinned", "readingStatus", "readingNote", "lastSessionSeconds", "aliases", "importedTitle",
        "bannerOrigin", "captureWithVnLibrary", "playTimeSeconds", "vndbExtra",
        "demo", // v1.39
        "autoBackgroundFraming", // v1.71
        "settingsExePath", // v1.82
    ];

    /// <summary>Settings fields (JSON names) the stable build does not know. Keep in sync with <see cref="Models.AppSettings"/>.</summary>
    public static readonly string[] SettingsFields =
    [
        "glassEnabled", "theme", "showContinueBanner", "screenshotKey", "shutterSound", "librarySort", "textScale",
        "controllerNavigation", "returnToLauncherOnExit", "tvUiSize", "tvLaunchSheet", "tvMotion",
        "tvAccent", "tvBackground", "tvBackgroundImage", "tvWelcome", "tvWelcomeImage", "tvWelcomeStart", "tvLastPage", // v1.26
        "tvLibraryView", // v1.31
        "tvDetailsLayout", // v1.32
        "discoverSource", // v1.34
        "tvWantDetailsLayout", // v1.35
        "tvLibrarySort", "tvWantSort", // v1.36
        "tvVnRecentSearches", // v1.75
        "tvSounds", "tvSoundVolume", // v1.28
        "collectionSort", "pinnedCollections", // v1.29
        "keepGameWindowsInOrder", "tvOledBlack", "tvCinematicLighting", "tvIdleScreen", "tvIdleMinutes", "tvIdleShowTitle", // v1.38
        "hideNsfwArtwork", // v1.39
        "startupMode", // v1.40
        "tvWantPosterAction", "profileName", "profileAvatar", // v1.43
        "profileFavorite", "profileBackground", "profileBackgroundLabel", // v1.44
        "profileBackgroundFraming", "profileAvatarSource", "profileAvatarFraming", // v1.44.2
        "activeShelf", "gameTvLastPage", "gameLastSelectedEntry", "profileFavoriteGame", // v1.45
        "gameSteamView", // v1.48
        "tvWallpaperDim", // v1.53
        "tvPageViews", // v1.56
        "friendsOverlay", "friendsOverlayKey", "trailerVolume", "trailerMuted", // v1.60
        "friendsOverlayPad", "friendsOverlayPos", // v1.60.1 (missed in 1.60.1), v1.60.2
        "tvTheme", // v1.61
        "colorMode", // v1.80
        "tvControlGuide", "tvWallNeighbors", "tvWallOnlyMode", "tvWallOnlyInterval", "tvWallOnlyIdle", "tvWallSingle", "whatsNewSeen", "profileAvatarUpdatedMs", "profileHandle", // v1.61.2
    ];

    /// <summary>The session length only belongs to the launch that started at this time; another build's launch invalidates it.</summary>
    private const string SessionField = "lastSessionSeconds", SessionAnchor = "lastSessionAt", AnchorSource = "lastPlayedUtc";

    private readonly string _path;
    private JsonObject _root;

    public PreviewSidecar(string dataRoot)
    {
        _path = Path.Combine(dataRoot, FileName);
        _root = JsonFile.ReadNode(_path) as JsonObject ?? new JsonObject();
        _root["version"] = 1;
    }

    public bool Exists => File.Exists(_path);

    private JsonObject Section(string name) => _root[name] as JsonObject ?? (JsonObject)(_root[name] = new JsonObject());

    private JsonObject Record(string section, string key)
    {
        var s = Section(section);
        return s[key] as JsonObject ?? (JsonObject)(s[key] = new JsonObject());
    }

    /// <summary>Merge the sidecar into a raw library document (entries array) before it is deserialized. Returns true when values were adopted.</summary>
    public bool MergeLibrary(JsonNode? doc)
    {
        bool adopted = false;
        if (doc?["entries"] is not JsonArray entries) return false;
        foreach (var e in entries.OfType<JsonObject>())
        {
            var id = Key(e["id"]);
            if (id is null) continue;
            adopted |= Merge(e, Record("entries", id), EntryFields, anchorSession: true);
        }
        return adopted;
    }

    public bool MergeSettings(JsonObject? settings) =>
        settings is not null && Merge(settings, Record("settings", "app"), SettingsFields, anchorSession: false);

    /// <summary>Record what is about to be written to library.json (call before writing it).</summary>
    public void CaptureLibrary(JsonNode doc)
    {
        if (doc["entries"] is not JsonArray entries) return;
        foreach (var e in entries.OfType<JsonObject>())
            if (Key(e["id"]) is { } id) Capture(e, Record("entries", id), EntryFields, anchorSession: true);
    }

    public void CaptureSettings(JsonObject settings) => Capture(settings, Record("settings", "app"), SettingsFields, anchorSession: false);

    /// <summary>An edition was deleted in this build: forget its preview fields.</summary>
    public void Forget(Guid id) => Section("entries").Remove(id.ToString());

    /// <summary>
    /// v1.44 write-behind (the app turns it on; tests and tools keep the synchronous save). The file is ~500 KB (Want to read keeps
    /// synopses, releases and screenshots), and every save — a setting, a status, a saved title — rewrote it with a flush to disk
    /// on the UI thread: 10–30 ms, in the middle of navigation (a tab switch saves the start page 2 s later; a phone import or a
    /// background refresh lands while the user moves). Now the caller only serializes (the store's lock is held, so the tree can't
    /// change meanwhile) and one background writer writes the newest version atomically, as before. <see cref="FlushAll"/> waits
    /// for it: at exit and before a backup reads the data folder.
    /// </summary>
    public static bool WriteBehind { get; set; }

    private readonly object _writeLock = new();
    private byte[]? _pending;
    private bool _writing;
    private static readonly List<PreviewSidecar> Writers = [];

    public void Save()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!WriteBehind) JsonFile.WriteNode(_path, _root);
        else
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_root, JsonFile.Options);
            lock (_writeLock)
            {
                _pending = bytes;
                if (!_writing) { _writing = true; lock (Writers) Writers.Add(this); _ = Task.Run(WriteLoop); }
            }
        }
        PerfCounters.Add(ref PerfCounters.SidecarSaves, ref PerfCounters.SidecarSaveTicks, t0);
        double ms = PerfCounters.Ms(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
        if (ms >= 8) Log.Info($"Perf: {FileName} saved in {ms:0} ms ({(Thread.CurrentThread.IsThreadPoolThread ? "background" : $"thread {Environment.CurrentManagedThreadId}")})");
    }

    private void WriteLoop()
    {
        while (true)
        {
            byte[]? next;
            lock (_writeLock)
            {
                next = _pending; _pending = null;
                if (next is null) { _writing = false; lock (Writers) Writers.Remove(this); Monitor.PulseAll(_writeLock); return; }
            }
            try { JsonFile.WriteBytes(_path, next); }
            catch (Exception ex) { Log.Error($"Could not save {FileName}", ex); }
        }
    }

    /// <summary>Waits until this file's newest version is on disk (at most <paramref name="timeoutMs"/>).</summary>
    public void Flush(int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        lock (_writeLock)
            while (_writing && Environment.TickCount64 < until) Monitor.Wait(_writeLock, 100);
    }

    /// <summary>v1.44 every write-behind save still running, finished (exit, backup, import).</summary>
    public static void FlushAll()
    {
        List<PreviewSidecar> list;
        lock (Writers) list = [.. Writers];
        foreach (var w in list) w.Flush();
    }

    // ---- v1.18 Play Next queue: lives only here (library.json never had it), so no build's save of library.json can touch it ----

    public const string PlayNextSection = "playNext";

    /// <summary>The saved queue in order; unreadable items are skipped.</summary>
    public List<Models.PlayNextItem> ReadPlayNext()
    {
        var list = new List<Models.PlayNextItem>();
        if (_root[PlayNextSection]?["items"] is not JsonArray items) return list;
        foreach (var o in items.OfType<JsonObject>())
        {
            if (Key(o["id"]) is not { } id) continue;
            string title = o["title"] is JsonValue t && t.TryGetValue(out string? ts) ? ts ?? "" : "";
            string? edition = o["edition"] is JsonValue ev && ev.TryGetValue(out string? es) ? es : null;
            DateTime added = o["addedUtc"] is JsonValue av && av.TryGetValue(out DateTime ad) ? ad : default;
            list.Add(new Models.PlayNextItem(Guid.Parse(id), title, edition, added));
        }
        return list;
    }

    public void WritePlayNext(IEnumerable<Models.PlayNextItem> items)
    {
        var arr = new JsonArray();
        foreach (var i in items)
            arr.Add(new JsonObject { ["id"] = i.Id.ToString(), ["title"] = i.Title, ["edition"] = i.Edition, ["addedUtc"] = i.AddedUtc });
        _root[PlayNextSection] = new JsonObject { ["items"] = arr, ["savedUtc"] = DateTime.UtcNow };
    }

    // ---- v1.19 collections: also only here ----

    public const string CollectionsSection = "collections";

    public (List<Models.LibraryCollection> Items, Guid? Active) ReadCollections()
    {
        var list = new List<Models.LibraryCollection>();
        var sec = _root[CollectionsSection] as JsonObject;
        if (sec?["items"] is JsonArray items)
            foreach (var o in items.OfType<JsonObject>())
            {
                if (Key(o["id"]) is not { } id) continue;
                string name = o["name"] is JsonValue n && n.TryGetValue(out string? ns) ? ns ?? "" : "";
                DateTime created = o["createdUtc"] is JsonValue cv && cv.TryGetValue(out DateTime cd) ? cd : default;
                var entries = (o["entries"] as JsonArray)?.Select(Key).Where(k => k is not null).Select(k => Guid.Parse(k!)).ToList() ?? new List<Guid>();
                list.Add(new Models.LibraryCollection { Id = Guid.Parse(id), Name = name, Entries = entries, CreatedUtc = created });
            }
        Guid? active = Key(sec?["active"]) is { } a ? Guid.Parse(a) : null;
        return (list, active);
    }

    public void WriteCollections(IEnumerable<Models.LibraryCollection> items, Guid? active)
    {
        var arr = new JsonArray();
        foreach (var c in items)
        {
            var e = new JsonArray();
            foreach (var id in c.Entries) e.Add(id.ToString());
            arr.Add(new JsonObject { ["id"] = c.Id.ToString(), ["name"] = c.Name, ["entries"] = e, ["createdUtc"] = c.CreatedUtc });
        }
        _root[CollectionsSection] = new JsonObject { ["items"] = arr, ["active"] = active?.ToString(), ["savedUtc"] = DateTime.UtcNow };
    }

    // ---- v1.21 Want to read: also only here (works outside the library, keyed by VNDB work id) ----

    public const string WantToReadSection = "wantToRead";
    private static readonly JsonSerializerOptions WantJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>v1.37 reading also accepts enum names (e.g. a framing mode written as "Fill" by hand or by another build); writing
    /// keeps numbers, so older builds still read what this one saves.</summary>
    private static readonly JsonSerializerOptions WantReadJson = new(WantJson) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static Models.WantToReadItem? TryReadWant(JsonObject o)
    {
        try { return o.Deserialize<Models.WantToReadItem>(WantReadJson); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>The saved works, newest first; duplicate items are skipped. An item this build can't read is skipped here (with a
    /// warning) but stays in the file: <see cref="WriteWantToRead"/> keeps it (v1.37).</summary>
    public List<Models.WantToReadItem> ReadWantToRead()
    {
        var list = new List<Models.WantToReadItem>();
        if (_root[WantToReadSection]?["items"] is not JsonArray items) return list;
        foreach (var o in items.OfType<JsonObject>())
        {
            if (TryReadWant(o) is { } i && Models.WantToRead.NormalizeId(i.VnId) is { } id)
            {
                _wantReadable.AddOrUpdate(o, i);
                if (list.Any(x => x.VnId == id)) continue;
                var item = i with { VnId = id };
                if ((o["vnId"] as JsonValue)?.ToString() == id) _wantNodes.AddOrUpdate(item, o); // v1.44 unchanged, it is written back as read
                list.Add(item);
            }
            else Log.Warn($"Want to read: a saved item ({(o["vnId"] as JsonValue)?.ToString() ?? "no id"}) couldn't be read; it is kept in {FileName} unchanged");
        }
        return list;
    }

    /// <summary>
    /// Replaces the saved works. v1.37: items already in the file that this build can't read are carried over unchanged (they were
    /// never shown, so no user action can have removed them), unless the new list has a readable item for the same work id.
    /// Before, any Want to read change rewrote the section from what was read and erased them.
    /// </summary>
    public void WriteWantToRead(IEnumerable<Models.WantToReadItem> items)
    {
        var list = items.ToList();
        var ids = new HashSet<string>();
        foreach (var i in list) if (Models.WantToRead.NormalizeId(i.VnId) is { } id) ids.Add(id);
        // v1.37 items this build can't read are carried over. v1.44: nodes known to be readable (written or read here) aren't
        // deserialized again to find that out (that was a full read of the list inside every save: ~25 ms on the UI thread).
        var carry = new List<JsonNode>();
        if (_root[WantToReadSection]?["items"] is JsonArray old)
        {
            foreach (var o in old.OfType<JsonObject>())
            {
                if (_wantReadable.TryGetValue(o, out _) || TryReadWant(o) is { } r && Models.WantToRead.NormalizeId(r.VnId) is not null) continue; // readable: the caller's list decides
                var oid = Models.WantToRead.NormalizeId((o["vnId"] as JsonValue)?.ToString());
                if (oid is not null && ids.Contains(oid)) continue; // saved again in a readable form
                carry.Add(o.DeepClone());
            }
            old.Clear(); // its nodes are free to be placed in the new list
        }
        var arr = new JsonArray();
        foreach (var i in list)
        {
            // v1.44 an unchanged item (the same record as last written) keeps its node: only new or changed items are serialized
            if (!_wantNodes.TryGetValue(i, out var node) || node.Parent is not null)
            {
                node = JsonSerializer.SerializeToNode(i, WantJson)!.AsObject();
                _wantNodes.AddOrUpdate(i, node);
                _wantReadable.AddOrUpdate(node, i);
            }
            arr.Add(node);
        }
        foreach (var c in carry) arr.Add(c);
        _root[WantToReadSection] = new JsonObject { ["items"] = arr, ["savedUtc"] = DateTime.UtcNow };
    }

    /// <summary>v1.44 the node each saved item was last written as, and the nodes known to be readable by this build.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Models.WantToReadItem, JsonObject> _wantNodes = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, Models.WantToReadItem> _wantReadable = new();

    // ---- v1.26 personal tags, saved filters, user smart collections: own sections, only here ----

    public const string TagsSection = "tags", SavedFiltersSection = "savedFilters", SmartCollectionsSection = "smartCollections", BookmarksSection = "bookmarks";

    /// <summary>Every section a portable backup carries besides the entries (all of them live only in this file).</summary>
    public static readonly string[] PersonalSections = [CollectionsSection, PlayNextSection, WantToReadSection, TagsSection, SavedFiltersSection, SmartCollectionsSection, BookmarksSection];

    public List<Models.Bookmark> ReadBookmarks() => Models.BookmarkSet.FromJson(_root[BookmarksSection]?["items"]);

    public void WriteBookmarks(IEnumerable<Models.Bookmark> items) =>
        _root[BookmarksSection] = new JsonObject { ["items"] = Models.BookmarkSet.ToJson(items), ["savedUtc"] = DateTime.UtcNow };

    public List<Models.PersonalTag> ReadTags() => Models.PersonalJson.Tags(_root[TagsSection]?["items"]);

    public void WriteTags(IEnumerable<Models.PersonalTag> tags) =>
        _root[TagsSection] = new JsonObject { ["items"] = Models.PersonalJson.Tags(tags), ["savedUtc"] = DateTime.UtcNow };

    public List<Models.NamedFilter> ReadNamed(string section) => Models.PersonalJson.Named(_root[section]?["items"]);

    public void WriteNamed(string section, IEnumerable<Models.NamedFilter> items) =>
        _root[section] = new JsonObject { ["items"] = Models.PersonalJson.Named(items), ["savedUtc"] = DateTime.UtcNow };

    /// <summary>v1.26 portable backup: a copy of a whole section (null when absent).</summary>
    public JsonNode? Raw(string section) => _root[section]?.DeepClone();

    /// <summary>v1.26 portable backup: replace a whole section.</summary>
    public void SetRaw(string section, JsonNode? value)
    {
        if (value is null) _root.Remove(section); else _root[section] = value.DeepClone();
    }

    private static bool Merge(JsonObject target, JsonObject rec, string[] fields, bool anchorSession)
    {
        bool adopted = false;
        var values = rec["values"] as JsonObject;
        foreach (var f in fields)
        {
            var present = target[f];
            if (present is not null && present.GetValueKind() != JsonValueKind.Null && !Seen(rec, f, present))
            {
                // A value this build has never seen: written by another build (migration from v1.15, or an older preview's edit).
                values ??= (JsonObject)(rec["values"] = new JsonObject());
                values[f] = present.DeepClone();
                MarkSeen(rec, f, present);
                if (anchorSession && f == SessionField) rec[SessionAnchor] = target[AnchorSource]?.DeepClone();
                adopted = true;
                continue;
            }
            if (values is null || !values.ContainsKey(f)) continue; // nothing recorded: keep the file's value / default
            var v = values[f];
            if (v is null || v.GetValueKind() == JsonValueKind.Null) target.Remove(f);
            else target[f] = v.DeepClone();
        }
        if (anchorSession && values?[SessionField] is not null &&
            !JsonNode.DeepEquals(rec[SessionAnchor], target[AnchorSource]))
            target.Remove(SessionField); // another build launched the game since: that length no longer describes the last session
        return adopted;
    }

    private static void Capture(JsonObject source, JsonObject rec, string[] fields, bool anchorSession)
    {
        var values = rec["values"] as JsonObject ?? (JsonObject)(rec["values"] = new JsonObject());
        foreach (var f in fields)
        {
            var v = source[f];
            if (v is null || v.GetValueKind() == JsonValueKind.Null) { values[f] = null; continue; } // explicit "cleared"
            values[f] = v.DeepClone();
            MarkSeen(rec, f, v);
        }
        if (anchorSession) rec[SessionAnchor] = source[AnchorSource]?.DeepClone();
    }

    private static bool Seen(JsonObject rec, string field, JsonNode value) =>
        rec["seen"]?[field] is JsonArray a && a.Any(h => h?.GetValue<string>() == Hash(value));

    private static void MarkSeen(JsonObject rec, string field, JsonNode value)
    {
        var seen = rec["seen"] as JsonObject ?? (JsonObject)(rec["seen"] = new JsonObject());
        var a = seen[field] as JsonArray ?? (JsonArray)(seen[field] = new JsonArray());
        var h = Hash(value);
        if (a.Any(x => x?.GetValue<string>() == h)) return;
        a.Add(h);
        while (a.Count > SeenCap) a.RemoveAt(0);
    }

    private static string Hash(JsonNode value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToJsonString())), 0, 12);

    private static string? Key(JsonNode? id) =>
        id is JsonValue v && v.TryGetValue(out string? s) && Guid.TryParse(s, out var g) ? g.ToString() : null;
}
