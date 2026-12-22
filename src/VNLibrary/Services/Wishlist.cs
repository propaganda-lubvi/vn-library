using System.IO;
using System.Windows.Media;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;

namespace VNLibrary.Services;

/// <summary>
/// v1.21 Want to read: works saved from Discover on VNDB, kept in preview-data.json (deduplicated by VNDB work id). Saving only
/// stores information: it never launches, imports or opens anything. Details (synopsis without spoiler blocks, releases, Steam
/// store links VNDB lists, and the cover when the content filter allows it) are fetched once in the background so the list
/// works offline afterwards. All calls are on the UI thread except the fetch itself.
/// </summary>
public static class Wishlist
{
    public static event Action? Changed;

    public static List<WantToReadItem> Items() => App.Services.Store.LoadWantToRead();

    public static bool Contains(string? vnId) => WantToRead.Contains(Items(), vnId);

    public static WantToReadItem? Get(string vnId) => Items().FirstOrDefault(i => i.VnId == WantToRead.NormalizeId(vnId));

    /// <summary>v1.44 a background refresh's result: the read-change-write (and the ~500 KB file write) runs on a worker under the
    /// store's lock; <see cref="Changed"/> is raised back on the caller's thread, as <see cref="Save"/> does.</summary>
    private static async Task SaveRefreshedAsync(WantToReadItem item)
    {
        bool added = false;
        var list = await Task.Run(() => App.Services.Store.UpdateWantToRead(l => WantToRead.Upsert(l, item, out added)));
        Log.Info($"Want to read: {(added ? "saved" : "updated")} {item.VnId} '{item.Title}' ({list.Count} saved, written in the background)");
        RaiseBackgroundChange();
    }

    /// <summary>v1.44 true while <see cref="Changed"/> reports a change nobody pressed for (a refresh or prefetch finishing): pages
    /// may wait until the controller rests before rebuilding.</summary>
    public static bool BackgroundChange { get; private set; }

    /// <summary>v1.44 a change made by something the user didn't press right now (the phone inbox's sync): pages treat it as
    /// <see cref="BackgroundChange"/>.</summary>
    public static T AsBackground<T>(Func<T> change)
    {
        bool was = BackgroundChange;
        BackgroundChange = true;
        try { return change(); } finally { BackgroundChange = was; }
    }

    private static void RaiseBackgroundChange()
    {
        BackgroundChange = true;
        try { Changed?.Invoke(); } finally { BackgroundChange = false; }
    }

    public static bool Save(WantToReadItem item)
    {
        var list = WantToRead.Upsert(Items(), item, out bool added);
        App.Services.Store.SaveWantToRead(list);
        Log.Info($"Want to read: {(added ? "saved" : "updated")} {item.VnId} '{item.Title}' ({list.Count} saved)");
        Changed?.Invoke();
        return added;
    }

    /// <summary>
    /// v1.40 the one save path for a work found by its VNDB ID (Search VNDB, Details, Add from phone): saved from what VNDB
    /// returned for the work (deduplicated by VNDB ID: an entry that is already saved is left as it is), then its synopsis,
    /// releases, cover and media are fetched in the background, as after a Save in Discover. Returns true when it was added.
    /// A work and its remake are different VNDB works, so they stay separate entries; demos are releases, never works.
    /// </summary>
    public static bool SaveFound(DiscoverVn vn, string reason)
    {
        if (Contains(vn.Id)) { Log.Info($"Want to read: {vn.Id} '{vn.Title}' already saved ({reason}); left as it is"); return false; }
        Save(WantToRead.FromDiscover(vn, reason));
        _ = FetchAfterSaveAsync(WantToRead.NormalizeId(vn.Id) ?? vn.Id);
        return true;
    }

    /// <summary>v1.40 after a save: synopsis, releases and cover, then the page's media (quiet on failure; Update from VNDB retries).</summary>
    public static async Task FetchAfterSaveAsync(string vnId)
    {
        try { if (await RefreshDetailsAsync(vnId) is { } item) _ = PrefetchMediaAsync(item); }
        catch (Exception ex) { Log.Warn($"Want to read: details of {vnId} not fetched after save ({ex.Message})"); }
    }

    /// <summary>
    /// Removes a saved title on this PC. v1.43: the entry is kept as it was (cover and artwork files stay on disk) in the same
    /// Recently removed history as removals from the phone (<see cref="PhoneInbox.RecordLocalRemoval"/>), so My Profile — or the
    /// phone, by saving it again — can put back that same entry for 30 days. The phone's list follows at the next share.
    /// </summary>
    /// <summary>v1.83.1 puts the whole list back as it was before a step that failed later (Move to Want to read's rollback); nothing goes to
    /// Recently removed. False when even that couldn't be written.</summary>
    public static bool PutBack(List<WantToReadItem> before, string how)
    {
        try { App.Services.Store.SaveWantToRead(before); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Want to read: list not put back ({how}): {ex.Message}"); return false; }
        Log.Info($"Want to read: list put back as it was ({how}); {before.Count} saved");
        Changed?.Invoke();
        return true;
    }

    public static void Remove(string vnId, string how)
    {
        var item = Get(vnId);
        var list = WantToRead.Remove(Items(), vnId);
        App.Services.Store.SaveWantToRead(list);
        if (item is not null) PhoneInbox.RecordLocalRemoval(item, how);
        Log.Info($"Want to read: removed {vnId} '{item?.Title}' ({how}; kept 30 days in Recently removed); {list.Count} saved");
        Changed?.Invoke();
    }

    /// <summary>
    /// v1.42 a removal from the phone: only the list membership changes. The entry is returned as it was and its cover and artwork
    /// files stay on disk, so Restore on the phone can put back the same entry (Add from phone keeps it for 30 days). Null when the
    /// work wasn't saved.
    /// </summary>
    public static WantToReadItem? RemoveKeepingFiles(string vnId, string how)
    {
        var item = Get(vnId);
        if (item is null) return null;
        var list = WantToRead.Remove(Items(), vnId);
        App.Services.Store.SaveWantToRead(list);
        Log.Info($"Want to read: removed {item.VnId} '{item.Title}' ({how}; files kept for a restore); {list.Count} saved");
        Changed?.Invoke();
        return item;
    }

    /// <summary>v1.42 puts back an entry removed from the phone, as it was (true when it was added; a saved work is left alone).</summary>
    public static bool Restore(WantToReadItem item, string how)
    {
        if (Contains(item.VnId)) { Log.Info($"Want to read: {item.VnId} already saved; restore skipped ({how})"); return false; }
        bool added = Save(item);
        Log.Info($"Want to read: restored {item.VnId} '{item.Title}' ({how})");
        return added;
    }

    /// <summary>The cover and artwork copies of an entry; nothing when the work is saved again (its files use the same names).</summary>
    public static void DeleteFiles(WantToReadItem? item)
    {
        if (item is null || Contains(item.VnId)) return;
        foreach (var rel in new[] { item.CoverFile, item.BackgroundArt?.File, item.PosterArt?.File })
            if (rel is not null)
                try { var full = Path.Combine(App.Services.Paths.Root, rel); if (File.Exists(full)) File.Delete(full); } catch (Exception ex) { Log.Warn($"Want to read: file not deleted: {ex.Message}"); }
    }

    /// <summary>Remember that a library edition is this work (after an explicit import or a confirmed link).</summary>
    public static void Link(string vnId, Guid entryId)
    {
        if (Get(vnId) is not { } item) return;
        if (item.UnlinkedEntries.Contains(entryId)) { Relink(vnId, entryId); return; } // v1.39 an explicit link undoes an earlier unlink
        if (item.LinkedEntries.Contains(entryId)) return;
        Save(item with { LinkedEntries = item.LinkedEntries.Append(entryId).ToList() });
        Log.Info($"Want to read: {vnId} linked to library edition {entryId}");
    }

    /// <summary>v1.39 Unlink from library: detach one library entry from the saved work (both stay, with artwork and play time).
    /// Written directly (not through <see cref="Save"/>, which only ever adds links), so the unlink survives updates and restarts.</summary>
    public static void Unlink(string vnId, Guid entryId)
    {
        if (Get(vnId) is null) return;
        App.Services.Store.SaveWantToRead(WantToRead.Unlink(Items(), vnId, entryId));
        Log.Info($"Want to read: {vnId} unlinked from library edition {entryId} (kept: the saved title, the edition, its artwork and play time)");
        Changed?.Invoke();
    }

    /// <summary>v1.39 link an entry again that the user unlinked earlier.</summary>
    public static void Relink(string vnId, Guid entryId)
    {
        if (Get(vnId) is null) return;
        App.Services.Store.SaveWantToRead(WantToRead.Relink(Items(), vnId, entryId));
        Log.Info($"Want to read: {vnId} relinked to library edition {entryId}");
        Changed?.Invoke();
    }

    /// <summary>
    /// v1.31 the user's background or poster for a saved work: <paramref name="source"/> (a cached screenshot) is copied into the
    /// data folder, so it outlives the screenshot cache and works offline, and kept with its framing. It survives restarts and
    /// Update from VNDB; <see cref="ResetArt"/> goes back to automatic.
    /// </summary>
    public static bool SetArt(string vnId, WantArtSlot slot, string source, string? sourceUrl, ArtFraming framing)
    {
        if (Get(vnId) is not { } item || !File.Exists(source)) return false;
        string ext = Path.GetExtension(source) is { Length: >= 2 and <= 5 } x ? x : ".jpg";
        var rel = Path.Combine("art", "wishlist", $"{item.VnId}-{(slot == WantArtSlot.Background ? "background" : "poster")}{ext}");
        var full = Path.Combine(App.Services.Paths.Root, rel);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(full), StringComparison.OrdinalIgnoreCase)) File.Copy(source, full, overwrite: true);
        }
        catch (Exception ex) { Log.Warn($"Want to read: {slot} for {vnId} not saved: {ex.Message}"); return false; }
        var old = slot == WantArtSlot.Background ? item.BackgroundArt : item.PosterArt;
        if (old is not null && !string.Equals(old.File, rel, StringComparison.OrdinalIgnoreCase)) TryDelete(old.File);
        App.Services.Store.SaveWantToRead(WantToRead.SetArt(Items(), vnId, slot, new WantArtOverride(rel, sourceUrl, framing.Normalize(), DateTime.UtcNow)));
        Log.Info($"Want to read: {slot} for {vnId} set from {sourceUrl ?? source} (framing {framing.FocusX:0.###},{framing.FocusY:0.###} {framing.Fit} ×{framing.Zoom:0.##})");
        Changed?.Invoke();
        return true;
    }

    /// <summary>v1.31 back to automatic artwork for one slot (the copy is deleted).</summary>
    public static void ResetArt(string vnId, WantArtSlot slot)
    {
        if (Get(vnId) is not { } item) return;
        var old = slot == WantArtSlot.Background ? item.BackgroundArt : item.PosterArt;
        if (old is null) return;
        App.Services.Store.SaveWantToRead(WantToRead.SetArt(Items(), vnId, slot, null));
        TryDelete(old.File);
        Log.Info($"Want to read: {slot} for {vnId} reset to automatic");
        Changed?.Invoke();
    }

    private static void TryDelete(string rel)
    {
        try { var full = Path.Combine(App.Services.Paths.Root, rel); if (File.Exists(full)) File.Delete(full); } catch (Exception ex) { Log.Warn($"Want to read: {rel} not deleted: {ex.Message}"); }
    }

    private static readonly HashSet<string> Fetching = new();

    /// <summary>Fetch the synopsis, releases and cover (VNDB only). Returns the updated item, or null when it failed or was removed.</summary>
    public static async Task<WantToReadItem?> RefreshDetailsAsync(string vnId, CancellationToken ct = default) =>
        (await RefreshAsync(vnId, ct)).Item;

    /// <summary>v1.22: a fetch is running for this work (one request per work at a time).</summary>
    public static bool IsFetching(string vnId) { lock (Fetching) return Fetching.Contains(WantToRead.NormalizeId(vnId) ?? vnId); }

    /// <summary>v1.22 Update from VNDB: the outcome (updated / already up to date / failed with the reason / busy). Saved
    /// details are only replaced when VNDB returned something different; on failure nothing changes.</summary>
    public static async Task<(WantRefreshOutcome Outcome, WantToReadItem? Item, string? Error)> RefreshAsync(string vnId, CancellationToken ct = default)
    {
        vnId = WantToRead.NormalizeId(vnId) ?? vnId;
        lock (Fetching) if (!Fetching.Add(vnId)) return (WantRefreshOutcome.Busy, null, null);
        try
        {
            await DebugNetwork(ct);
            var client = App.Services.Vndb;
            var vn = await client.GetVnAsync(vnId, ct);
            var releases = await client.ReleasesForVnAsync(vnId, ct);
            if (Get(vnId) is not { } current) return (WantRefreshOutcome.Removed, null, null); // removed meanwhile
            var item = WantToRead.WithDetails(current, vn, releases, DateTime.UtcNow);
            if (!item.CoverHidden && item.ImageUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host.EndsWith("vndb.org"))
            {
                var (rel, full) = App.Services.Store.WantCoverPath(vnId);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    // v1.31 Discover already cached this cover (RemoteImages): copied, not downloaded again
                    if (!File.Exists(full) && App.Services.Screenshots.TryGet(url) is { } have) { File.Copy(have, full); Log.Info($"Want to read: cover for {vnId} reused from Discover's cache"); }
                    if (!File.Exists(full)) await client.DownloadAsync(url, full, ct);
                    item = item with { CoverFile = rel };
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"Want to read: cover for {vnId} not cached: {ex.Message}"); }
            }
            if (Get(vnId) is not { } latest) return (WantRefreshOutcome.Removed, null, null);
            if (!WantRefresh.Differs(latest, item))
            {
                // Nothing new: keep the saved item as it is (no rewrite, so the list doesn't rebuild under the controller focus).
                Log.Info($"Want to read: details for {vnId} already up to date");
                return (WantRefreshOutcome.AlreadyUpToDate, latest, null);
            }
            await SaveRefreshedAsync(item); // v1.44 off the UI thread: this lands while the user is moving around
            Log.Info($"Want to read: details for {vnId}: synopsis {(string.IsNullOrEmpty(item.Description) ? "none" : $"{item.Description.Length} chars")}, {item.Releases.Count} releases, Steam AppIDs [{string.Join(",", item.SteamAppIds)}], cover {(item.CoverHidden ? "hidden (content filter)" : item.CoverFile is null ? "not cached" : "cached")}");
            return (WantRefreshOutcome.Updated, item, null);
        }
        catch (OperationCanceledException) { return (WantRefreshOutcome.Failed, null, "The request was cancelled."); }
        catch (VndbException ex) { Log.Warn($"Want to read: details for {vnId} not fetched ({ex.Kind}): {ex.Message}"); return (WantRefreshOutcome.Failed, null, ex.Message); }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException) { Log.Warn($"Want to read: details for {vnId} not fetched: {ex.Message}"); return (WantRefreshOutcome.Failed, null, ex.Message); }
        finally { lock (Fetching) Fetching.Remove(vnId); }
    }

    private static readonly HashSet<string> Prefetching = new();

    /// <summary>
    /// v1.30 after an explicit Save: the media the Want to read page shows, fetched once in the background so it appears without
    /// Update from VNDB. One wide backdrop candidate (full size, the library's backdrop filter) and the first few permitted
    /// screenshot thumbnails; full-size screenshots wait until opened. Already cached files are not fetched again; one prefetch
    /// per work at a time. Failures are quiet (the saved title stays usable offline; Update from VNDB retries).
    /// </summary>
    public static async Task PrefetchMediaAsync(WantToReadItem item, CancellationToken ct = default)
    {
        lock (Prefetching) if (!Prefetching.Add(item.VnId)) return;
        int got = 0;
        try
        {
            var cache = App.Services.Screenshots;
            if (WantPage.ArtCandidates(item).FirstOrDefault() is { } art && cache.TryGet(art.Url) is null && await cache.GetAsync(art.Url) is not null) got++;
            foreach (var s in ScreenshotPicker.Gallery(item.Screenshots).Take(3))
            {
                ct.ThrowIfCancellationRequested();
                if (s.Thumbnail is { } t && cache.TryGet(t) is null && await cache.GetAsync(t) is not null) got++;
            }
            Log.Info($"Want to read: media for {item.VnId} prefetched after Save ({got} new file(s))");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"Want to read: media for {item.VnId} not prefetched: {ex.Message}"); }
        finally { lock (Prefetching) Prefetching.Remove(item.VnId); }
        if (got > 0) System.Windows.Application.Current?.Dispatcher.BeginInvoke(RaiseBackgroundChange);
    }

    /// <summary>Verification only (debug-window launches): VNLIBRARY_DEBUG_VNDB_DELAY_MS slows every details request down,
    /// VNLIBRARY_DEBUG_VNDB_FAIL=1 makes it fail like an unreachable server.</summary>
    private static async Task DebugNetwork(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_WINDOW") is not { Length: > 0 }) return;
        if (int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_VNDB_DELAY_MS"), out int ms) && ms > 0)
        {
            Log.Info($"Debug: VNDB details request delayed {ms} ms");
            await Task.Delay(ms, ct);
        }
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_VNDB_FAIL") == "1")
            throw new VndbException(VndbErrorKind.Offline, "VNDB couldn't be reached (simulated for testing)");
    }

    /// <summary>The poster: the user's own (framed) when set, else the cached cover (null when hidden by the content filter or not cached).</summary>
    public static ImageSource? Cover(WantToReadItem item, int decodeWidth = 300)
    {
        if (item.PosterArt is { Framing.Fit: ArtFit.Fit } pf && Art.LoadPosterFit(Path.Combine(App.Services.Paths.Root, pf.File), decodeWidth) is { } fitted) return fitted; // v1.55 Fit: the editor's own bitmap
        if (item.PosterArt is { } pa && Art.Load(Path.Combine(App.Services.Paths.Root, pa.File), Math.Max(decodeWidth * 3, 900)) is { } src)
            return Art.Framed(src, PosterAspect, pa.Framing, decodeWidth);
        return item.CoverHidden || item.CoverFile is null ? null : Art.LoadCover(Path.Combine(App.Services.Paths.Root, item.CoverFile), decodeWidth);
    }

    /// <summary>v1.31 the shelf poster's shape (width / height), shared by the framing editor's poster preview.</summary>
    public const double PosterAspect = 2.0 / 3.0;
}
