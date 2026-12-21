using System.Text.Json.Nodes;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;

namespace VNLibrary.Tests;

/// <summary>v1.44: My Profile's adaptive look and Favorite VN; the Want to read cache and write-behind saves (TV stutter fixes).</summary>
public class V144ProfileLookTests
{
    private static byte[] Solid(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = b; px[i * 4 + 1] = g; px[i * 4 + 2] = r; px[i * 4 + 3] = 255; }
        return px;
    }

    private static byte[] Gradient(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4; byte v = (byte)(255 * x / (w - 1));
                px[i] = 255; px[i + 1] = v; px[i + 2] = (byte)(v / 2); px[i + 3] = 255;
            }
        return px;
    }

    public static IEnumerable<object[]> Pictures() =>
    [
        ["white", Solid(48, 27, 255, 255, 255)],
        ["saturated yellow", Solid(48, 27, 255, 230, 0)],
        ["pastel pink", Solid(48, 27, 248, 200, 214)],
        ["near black", Solid(48, 27, 8, 8, 12)],
        ["sky gradient", Gradient(48, 27)],
    ];

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Muted_text_stays_readable_over_the_brightest_part_of_any_picture(string _, byte[] px)
    {
        var look = ProfileLook.From(px, 48, 27);
        var bright = ProfileLook.Percentile(px, 48, 27, 0, 48, 0.9);
        Assert.True(ProfileLook.Contrast(look.Muted, ProfileLook.Blend(bright, look.Surface, look.SurfaceAlpha)) >= ProfileLook.MinContrast);
        Assert.True(ProfileLook.Contrast(look.Text, ProfileLook.Blend(bright, look.Surface, look.SurfaceAlpha)) >= ProfileLook.MinContrast);
        var left = ProfileLook.Percentile(px, 48, 27, 0, 24, 0.9);
        Assert.True(ProfileLook.Contrast(look.Muted, ProfileLook.Blend(left, look.Surface, look.ScrimAlpha)) >= ProfileLook.MinContrast);
    }

    [Fact]
    public void Dark_pictures_keep_a_light_overlay_and_bright_ones_get_a_stronger_one()
    {
        var dark = ProfileLook.From(Solid(48, 27, 8, 8, 12), 48, 27);
        var white = ProfileLook.From(Solid(48, 27, 255, 255, 255), 48, 27);
        Assert.True(dark.ScrimAlpha < white.ScrimAlpha);
        Assert.True(dark.SurfaceAlpha <= 0.45);
    }

    [Fact]
    public void A_grey_picture_gives_the_neutral_blue_grey_accent_and_the_accent_is_light()
    {
        var grey = ProfileLook.From(Solid(48, 27, 128, 128, 128), 48, 27);
        Assert.Equal("neutral", grey.Name);
        Assert.True(ProfileLook.Luminance(grey.Accent) > 0.35);
        var pink = ProfileLook.From(Solid(48, 27, 230, 120, 160), 48, 27);
        Assert.True(ProfileLook.Luminance(pink.Accent) > 0.35);
        Assert.True(ProfileLook.Contrast(pink.Accent, pink.OnAccent) >= 4.5);
    }

    [Fact]
    public void The_look_round_trips_through_its_cache_file_text()
    {
        var look = ProfileLook.From(Gradient(48, 27), 48, 27);
        Assert.Equal(look, ProfileLook.Parse(look.Serialize()));
        Assert.Null(ProfileLook.Parse("nonsense"));
        Assert.Null(ProfileLook.Parse(null));
    }

    [Fact]
    public void New_settings_live_in_the_preview_sidecar()
    {
        foreach (var f in new[] { "profileFavorite", "profileBackground", "profileBackgroundLabel" })
            Assert.Contains(f, PreviewSidecar.SettingsFields);
    }
}

public class V144FavoriteTests
{
    private static LibraryEntry E(string title, string? vndb, bool demo = false, int? app = null, long play = 0, DateTime? last = null) =>
        new() { Title = title, VndbId = vndb, Demo = demo ? new DemoInfo { Manual = true } : null, Source = app is null ? EntrySource.Local : EntrySource.Steam, SteamAppId = app, PlayTimeSeconds = play, LastPlayedUtc = last };

    [Fact]
    public void The_favorite_is_a_work_and_its_full_edition_stands_for_it()
    {
        var demo = E("SubaHibi demo", "v3144", demo: true, last: DateTime.UtcNow);
        var full = E("SubaHibi", "v3144", last: DateTime.UtcNow.AddDays(-3));
        var lib = new[] { E("CLANNAD", "v4"), demo, full };
        Assert.Same(full, ProfileStats.FavoriteEdition(lib, "v3144", e => e.LastPlayedUtc));
        Assert.Null(ProfileStats.FavoriteEdition(lib, "v999", e => e.LastPlayedUtc));
        Assert.Null(ProfileStats.FavoriteEdition(lib, null, e => e.LastPlayedUtc));
        var unlinked = E("Homebrew", null);
        Assert.Same(unlinked, ProfileStats.FavoriteEdition([unlinked], ProfileStats.WorkKey(unlinked), e => e.LastPlayedUtc));
    }

    [Fact]
    public void A_works_play_time_adds_its_editions_and_counts_one_Steam_app_once()
    {
        var eds = new[] { E("A", "v1", app: 10, play: 3600), E("A (2nd)", "v1", app: 10, play: 3000), E("A local", "v1", play: 600) };
        Assert.Equal(4200, ProfileStats.WorkPlaySeconds(eds, e => e.PlayTimeSeconds));
    }
}

/// <summary>v1.80 runs alone: one test switches the process-wide PreviewSidecar.WriteBehind on, which deferred other classes' sidecar saves
/// when they ran in parallel (V119 Collections_persist_and_survive_library_saves then read back no active collection, intermittently).</summary>
[CollectionDefinition("Sidecar write-behind", DisableParallelization = true)]
public class SidecarWriteBehindCollection { }

[Collection("Sidecar write-behind")]
public class V144WantStoreTests
{
    private static WantToReadItem W(string id, string title, string? desc = null) => new() { VnId = id, Title = title, Description = desc, Languages = ["en"] };

    [Fact]
    public void Reads_come_from_memory_and_each_caller_gets_its_own_list()
    {
        using var t = new TempDir();
        var store = new LibraryStore(new AppPaths(t.Path));
        store.SaveWantToRead([W("v1", "One"), W("V2", "Two")]);
        var a = store.LoadWantToRead();
        a.Clear();
        var b = store.LoadWantToRead();
        Assert.Equal(["v1", "v2"], b.Select(i => i.VnId)); // ids normalized as a read from the file gives them
        Assert.Equal(b.Select(i => i.VnId), new LibraryStore(new AppPaths(t.Path)).LoadWantToRead().Select(i => i.VnId));
    }

    [Fact]
    public void Writing_unchanged_items_again_gives_the_same_file_as_a_fresh_write()
    {
        using var t1 = new TempDir();
        using var t2 = new TempDir();
        var items = new List<WantToReadItem> { W("v1", "One", "long synopsis"), W("v2", "Two") };
        var s1 = new LibraryStore(new AppPaths(t1.Path));
        s1.SaveWantToRead(items);
        var again = s1.LoadWantToRead();
        s1.SaveWantToRead([.. again, W("v3", "Three")]); // v1 and v2 reuse their nodes
        var s2 = new LibraryStore(new AppPaths(t2.Path));
        s2.SaveWantToRead([.. items, W("v3", "Three")]);
        static JsonNode? Items(string dir) => JsonNode.Parse(File.ReadAllText(Path.Combine(dir, PreviewSidecar.FileName)))!["wantToRead"]!["items"];
        Assert.Equal(Items(t2.Path)!.ToJsonString(), Items(t1.Path)!.ToJsonString());
    }

    [Fact]
    public void Update_reads_changes_and_writes_in_one_step()
    {
        using var t = new TempDir();
        var store = new LibraryStore(new AppPaths(t.Path));
        store.SaveWantToRead([W("v1", "One")]);
        var saved = store.UpdateWantToRead(l => WantToRead.Upsert(l, W("v1", "One", "now with a synopsis"), out _));
        Assert.Single(saved);
        Assert.Equal("now with a synopsis", new LibraryStore(new AppPaths(t.Path)).LoadWantToRead()[0].Description);
    }

    [Fact]
    public void An_unreadable_saved_item_is_still_kept_after_cached_writes()
    {
        using var t = new TempDir();
        var file = Path.Combine(t.Path, PreviewSidecar.FileName);
        File.WriteAllText(file, """{ "wantToRead": { "items": [ { "vnId": "v7", "title": "Odd", "releases": "not a list" }, { "vnId": "v8", "title": "Fine" } ] } }""");
        var store = new LibraryStore(new AppPaths(t.Path));
        var list = store.LoadWantToRead();
        Assert.Equal(["v8"], list.Select(i => i.VnId));
        store.SaveWantToRead([.. list, W("v9", "New")]);
        store.SaveWantToRead(store.LoadWantToRead());
        var ids = JsonNode.Parse(File.ReadAllText(file))!["wantToRead"]!["items"]!.AsArray().Select(n => (string?)n!["vnId"]).ToList();
        Assert.Equal(["v8", "v9", "v7"], ids);
    }

    [Fact]
    public void Write_behind_saves_land_on_disk_with_the_newest_content_after_a_flush()
    {
        using var t = new TempDir();
        PreviewSidecar.WriteBehind = true;
        try
        {
            var store = new LibraryStore(new AppPaths(t.Path));
            for (int i = 1; i <= 5; i++) store.SaveWantToRead(Enumerable.Range(1, i).Select(n => W($"v{n}", $"T{n}")).ToList());
            PreviewSidecar.FlushAll();
            store.Sidecar.Flush();
            var items = JsonNode.Parse(File.ReadAllText(Path.Combine(t.Path, PreviewSidecar.FileName)))!["wantToRead"]!["items"]!.AsArray();
            Assert.Equal(5, items.Count);
        }
        finally { PreviewSidecar.WriteBehind = false; }
    }
}
