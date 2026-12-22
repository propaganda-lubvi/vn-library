using System.Security.Cryptography;
using System.Text.Json;
using VNLibrary.Core.Storage;

namespace VNLibrary.Core.Models;

public enum RotationOrder { Ordered = 0, Shuffle = 1 }
public enum RotationEffect { Crossfade = 0, Instant = 1, Slide = 2 }

/// <summary>v1.52 one picture of a wallpaper set: a local copy (works offline), its own framing and where it came from.</summary>
public sealed class WallpaperSetEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Relative to the profile (art\rotations\&lt;hash&gt;.ext); shared by every entry with the same picture.</summary>
    public string File { get; set; } = "";
    public ArtFraming? Framing { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? Source { get; set; }
    public string? Page { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>v1.83 left out of the rotation (kept in the set, shown as "Skipped"); Include again brings it back.</summary>
    public bool Skipped { get; set; }
}

/// <summary>v1.52 a named, reusable wallpaper set: its pictures in order and how it plays.</summary>
public sealed class WallpaperSet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<WallpaperSetEntry> Entries { get; set; } = new();
    public RotationOrder Order { get; set; }
    /// <summary>Seconds between changes while the title is shown; 0 = no timer.</summary>
    public int IntervalSeconds { get; set; } = 300;
    /// <summary>A new picture each time the title is opened (selected, Details).</summary>
    public bool ChangeOnOpen { get; set; } = true;
    public RotationEffect Effect { get; set; }
}

public sealed class WallpaperSetsDoc
{
    public List<WallpaperSet> Sets { get; set; } = new();
    /// <summary>Library entry (VN edition or Game Shelf card) → the set it plays. A set can be used by several cards.</summary>
    public Dictionary<Guid, Guid> Assigned { get; set; } = new();
    /// <summary>The picture each card showed last (kept across restarts so "in order" continues).</summary>
    public Dictionary<Guid, Guid> Current { get; set; } = new();
    /// <summary>v1.55 library entry → the set it was last explicitly assigned (kept when the set stops for that title, e.g. a single
    /// background was applied), so the rotation panel can offer Resume.</summary>
    public Dictionary<Guid, Guid> LastAssigned { get; set; } = new();
}

/// <summary>
/// v1.52 wallpaper rotations: named sets of locally stored pictures (art\rotations, one file per picture content, shared between sets),
/// assigned to any number of cards, saved in wallpaper-sets.json next to the library (never in library.json or games.json, so other
/// builds leave it alone). Pure rules (next picture, shuffle without repeats, which files are still used) are static and tested.
/// </summary>
public sealed class WallpaperSetStore
{
    public const string FileName = "wallpaper-sets.json";
    public const string Folder = "art\\rotations";
    private readonly AppPaths _paths;
    private readonly object _gate = new();
    public WallpaperSetsDoc Doc { get; private set; } = new();

    public WallpaperSetStore(AppPaths paths) { _paths = paths; }

    public string PathName => Path.Combine(_paths.Root, FileName);

    public void Load()
    {
        lock (_gate)
        {
            try { Doc = File.Exists(PathName) ? JsonSerializer.Deserialize<WallpaperSetsDoc>(File.ReadAllText(PathName), JsonFile.Options) ?? new() : new(); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Log.Warn($"Wallpaper sets: {FileName} unreadable ({ex.Message}); starting empty"); Doc = new(); }
            foreach (var s in Doc.Sets) s.Entries ??= new();
            Doc.LastAssigned ??= new();
            foreach (var (k, v) in Doc.Assigned) Doc.LastAssigned.TryAdd(k, v); // v1.55 what plays now is the last assigned set
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try { JsonFile.Write(PathName, Doc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Wallpaper sets: not saved ({ex.Message})"); }
        }
    }

    public WallpaperSet? Get(Guid id) => Doc.Sets.FirstOrDefault(s => s.Id == id);
    public WallpaperSet? SetOf(Guid entryId) => Doc.Assigned.TryGetValue(entryId, out var sid) ? Get(sid) : null;
    public int UsedBy(Guid setId) => Doc.Assigned.Values.Count(v => v == setId);

    public string? Resolve(WallpaperSetEntry e) => _paths.ResolveArt(e.File);
    public bool Available(WallpaperSetEntry e) => Resolve(e) is { } p && File.Exists(p);
    /// <summary>v1.83 a picture the rotation may show: present and not skipped.</summary>
    public bool Playable(WallpaperSetEntry e) => !e.Skipped && Available(e);

    /// <summary>Copies a picture into the shared pool (named by its content, so the same picture is stored once) and returns its relative path.</summary>
    public string Store(string sourceFile)
    {
        var dir = Path.Combine(_paths.Root, Folder);
        Directory.CreateDirectory(dir);
        string hash;
        using (var s = File.OpenRead(sourceFile)) hash = Convert.ToHexString(SHA1.HashData(s)).ToLowerInvariant()[..20];
        var ext = Path.GetExtension(sourceFile).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".jxr")) ext = ".img";
        var name = hash + ext;
        var dest = Path.Combine(dir, name);
        if (!File.Exists(dest)) File.Copy(sourceFile, dest);
        return Path.Combine(Folder, name);
    }

    /// <summary>Removes the pool files no set refers to any more and no card uses as its background (<paramref name="activeFiles"/>).</summary>
    public int CollectGarbage(IEnumerable<string?> activeFiles)
    {
        var keep = Unused(Doc, activeFiles.Where(a => a is not null).Select(a => a!), PoolFiles());
        int n = 0;
        foreach (var f in keep) { try { File.Delete(Path.Combine(_paths.Root, f)); n++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        if (n > 0) Log.Info($"Wallpaper sets: {n} picture(s) no longer used were removed");
        return n;
    }

    private IEnumerable<string> PoolFiles()
    {
        var dir = Path.Combine(_paths.Root, Folder);
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir).Select(f => Path.Combine(Folder, Path.GetFileName(f))) : [];
    }

    /// <summary>The pool files (relative paths) that no set entry and no active background refers to.</summary>
    public static List<string> Unused(WallpaperSetsDoc doc, IEnumerable<string> activeFiles, IEnumerable<string> pool)
    {
        static string N(string p) => p.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        var used = doc.Sets.SelectMany(s => s.Entries).Select(e => N(e.File)).ToHashSet();
        foreach (var a in activeFiles) used.Add(N(a));
        return pool.Where(p => !used.Contains(N(p))).ToList();
    }

    /// <summary>
    /// The picture after <paramref name="current"/> among the available ones: in order (wrapping), or shuffled (any other available
    /// picture, never the same one twice in a row while there are two or more). Null when none is available.
    /// </summary>
    public static WallpaperSetEntry? Next(WallpaperSet set, Guid? current, Func<WallpaperSetEntry, bool> available, Random? rng = null)
    {
        var list = set.Entries.Where(available).ToList();
        if (list.Count == 0) return null;
        int at = current is Guid c ? list.FindIndex(e => e.Id == c) : -1;
        if (set.Order == RotationOrder.Shuffle && list.Count > 1)
        {
            var others = list.Where((_, i) => i != at).ToList();
            return others[(rng ?? Random.Shared).Next(others.Count)];
        }
        if (at < 0)
        {
            // the current picture was removed or is missing: the one after its old place in the full list, else the first
            int old = current is Guid c2 ? set.Entries.FindIndex(e => e.Id == c2) : -1;
            return old >= 0 ? set.Entries.Skip(old + 1).Concat(set.Entries.Take(old + 1)).FirstOrDefault(available) ?? list[0] : list[0];
        }
        return list[(at + 1) % list.Count];
    }

    /// <summary>The picture a card shows now: its remembered one while available, else the first available.</summary>
    public static WallpaperSetEntry? CurrentOf(WallpaperSet set, Guid? current, Func<WallpaperSetEntry, bool> available) =>
        set.Entries.FirstOrDefault(e => e.Id == current && available(e)) ?? set.Entries.FirstOrDefault(available);

    /// <summary>v1.54 same pool file (the pool names files by content, so the same picture always has the same relative path).</summary>
    public static bool SameFile(string? a, string? b)
    {
        static string N(string p) => p.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        if (a is null || b is null) return false;
        string na = N(a), nb = N(b);
        if (na == nb) return true;
        // pool files are named by their content hash; the extension follows the route the picture came in by (a picked ".png" that
        // is really a JPEG, the preview's ".jpg" copy of the same bytes), so the same content is the same hash whatever the extension
        string pool = Folder.ToLowerInvariant() + "\\";
        return na.StartsWith(pool, StringComparison.Ordinal) && nb.StartsWith(pool, StringComparison.Ordinal)
            && Path.GetFileNameWithoutExtension(na) == Path.GetFileNameWithoutExtension(nb);
    }

    /// <summary>
    /// v1.55 the set a title can resume when it plays none: the set last assigned to it (<see cref="WallpaperSetsDoc.LastAssigned"/>),
    /// else (data saved before v1.55) a set named exactly like the title. <c>Removed</c> names a last-assigned set that no longer exists.
    /// </summary>
    public static (WallpaperSet? Set, bool Inferred, bool Removed) ResumeCandidate(WallpaperSetsDoc doc, Guid entryId, string title)
    {
        if (doc.Assigned.ContainsKey(entryId)) return (null, false, false);
        if (doc.LastAssigned.TryGetValue(entryId, out var sid))
        {
            var last = doc.Sets.FirstOrDefault(s => s.Id == sid);
            return last is not null ? (last, false, false) : (null, false, true);
        }
        static string N(string t) => new string(t.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var named = doc.Sets.Where(s => N(s.Name) == N(title) && N(title).Length > 0).ToList();
        return named.Count == 1 ? (named[0], true, false) : (null, false, false);
    }

    /// <summary>v1.54 the set's entry for this stored file, if the picture is already in the set.</summary>
    public static WallpaperSetEntry? Find(WallpaperSet set, string file) => set.Entries.FirstOrDefault(e => SameFile(e.File, file));

    /// <summary>
    /// v1.54 adds a picture to a set unless the same stored picture is already in it. Every add path goes through here, so choosing a
    /// set marked "already in it" (or pressing A again before the page redraws) never makes a second copy. The same picture can still
    /// be in other sets. Returns the set's entry (the existing one when nothing was added) and whether it was added.
    /// </summary>
    public static (WallpaperSetEntry Entry, bool Added) AddUnique(WallpaperSet set, WallpaperSetEntry entry)
    {
        if (Find(set, entry.File) is { } existing) return (existing, false);
        set.Entries.Add(entry);
        return (entry, true);
    }

    /// <summary>Moves an entry one place (−1 up, +1 down); false at the ends.</summary>
    public static bool Move(WallpaperSet set, Guid entryId, int dir)
    {
        int i = set.Entries.FindIndex(e => e.Id == entryId), j = i + Math.Sign(dir);
        if (i < 0 || j < 0 || j >= set.Entries.Count) return false;
        (set.Entries[i], set.Entries[j]) = (set.Entries[j], set.Entries[i]);
        return true;
    }

    public static readonly int[] Intervals = [0, 60, 300, 900, 1800, 3600];
    public static string IntervalName(int s) => s switch { <= 0 => "Off", < 60 => $"{s} s", 60 => "1 minute", < 3600 => $"{s / 60} minutes", 3600 => "1 hour", _ => $"{s / 3600} hours" };
    public static string EffectName(RotationEffect e) => e switch { RotationEffect.Instant => "Instant", RotationEffect.Slide => "Gentle slide", _ => "Crossfade" };
    /// <summary>v1.53 what each effect does, in a few words (shown under the Effect row).</summary>
    public static string EffectHelp(RotationEffect e) => e switch
    {
        RotationEffect.Instant => "Switches to the next picture at once",
        RotationEffect.Slide => "Next picture drifts in from the right while it fades in (1.1 s)",
        _ => "Next picture fades in over the current one (0.9 s)",
    };
}
