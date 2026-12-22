using System.Text.Json.Nodes;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;

namespace VNLibrary.Tests;

/// <summary>v1.83 Game menu / artwork redesign: blur presets, 1080p size, ambiguous-title tags, quick bookmarks, series identity.</summary>
public class V183Tests
{
    [Fact]
    public void Blur_is_its_own_setting_kept_through_normalize_and_turns()
    {
        var f = new ArtFraming(0.3, 0.6, ArtFit.Extend, 0.8) { Blur = ArtBlur.Soft };
        Assert.Equal(ArtBlur.Soft, f.Normalize().Blur);
        Assert.Equal(ArtBlur.Soft, f.Turned(90).Blur);
        Assert.False(new ArtFraming { Blur = ArtBlur.Strong }.IsDefault); // a blur alone is a saved choice
        Assert.True(new ArtFraming { Blur = ArtBlur.Default }.IsDefault);
        Assert.Equal(ArtBlur.Off, ArtFraming.StepBlur(ArtBlur.Default, 1));
        Assert.Equal(ArtBlur.Strong, ArtFraming.StepBlur(ArtBlur.Default, -1));
        Assert.Equal(ArtBlur.Default, ArtFraming.StepBlur(ArtBlur.Strong, 1));
        Assert.Equal(ArtBlur.Default, (new ArtFraming { Blur = (ArtBlur)42 }).Normalize().Blur);
        var json = System.Text.Json.JsonSerializer.Serialize(f);
        Assert.Equal(ArtBlur.Soft, System.Text.Json.JsonSerializer.Deserialize<ArtFraming>(json)!.Blur);
    }

    [Fact]
    public void Size_steps_include_1080p_and_lowering_offers_it()
    {
        Assert.Equal(BgSize.P1080, BackgroundSearchRules.StepSize(BgSize.P1440, -1));
        Assert.Equal(BgSize.Any, BackgroundSearchRules.StepSize(BgSize.Any, -1)); // clamped
        Assert.Equal(BgSize.P2160, BackgroundSearchRules.StepSize(BgSize.P2160, 1));
        Assert.Equal(BgSize.P1080, BackgroundSearchRules.Lower(BgSize.P2160));
        Assert.Equal(BgSize.P1080, BackgroundSearchRules.Lower(BgSize.P1440));
        Assert.Equal(BgSize.Any, BackgroundSearchRules.Lower(BgSize.P1080));
        Assert.Null(BackgroundSearchRules.Lower(BgSize.Any));
        Assert.True(BackgroundSearchRules.Fits(1920, 1080, BgSize.P1080));
        Assert.False(BackgroundSearchRules.Fits(1919, 1080, BgSize.P1080));
        Assert.Equal("fits 1440p", BackgroundSearchRules.FitsLabel(3500, 2000));
        Assert.Equal("fits 4K", BackgroundSearchRules.FitsLabel(3840, 2160));
        Assert.Equal("below 1080p", BackgroundSearchRules.FitsLabel(1280, 720));
        Assert.Equal("1080p or larger", BackgroundSearchRules.SizeName(BgSize.P1080));
    }

    [Fact]
    public void Ambiguous_titles_pick_a_qualified_or_whole_word_copyright_tag()
    {
        var flowers = JsonNode.Parse("""[{"name":"flowers","post_count":40,"category":3},{"name":"flowers_(innocent_grey)","post_count":900,"category":3},{"name":"flowers_(band)","post_count":30,"category":3}]""");
        Assert.Equal("flowers_(innocent_grey)", BackgroundSearchRules.PickTag(flowers, "FLOWERS", ["Innocent Grey"])); // the developer names the qualifier
        Assert.Equal("flowers", BackgroundSearchRules.PickTag(flowers, "FLOWERS")); // no hint: the exact name
        var air = JsonNode.Parse("""[{"name":"fairy_tail","post_count":99000,"category":3},{"name":"air_(visual_novel)","post_count":5000,"category":3},{"name":"air_gear","post_count":3000,"category":3}]""");
        Assert.Equal("air_(visual_novel)", BackgroundSearchRules.PickTag(air, "AIR")); // a game qualifier, never fairy_tail
        var lucky = JsonNode.Parse("""[{"name":"lucky_star","post_count":20000,"category":3},{"name":"lucky_star_(game)","post_count":10,"category":3}]""");
        Assert.Equal("lucky_star", BackgroundSearchRules.PickTag(lucky, "Lucky Star"));
        var school = JsonNode.Parse("""[{"name":"school_days","post_count":4000,"category":3},{"name":"school_days_hq","post_count":50,"category":3},{"name":"preschool_days","post_count":9000,"category":3}]""");
        Assert.Equal("school_days", BackgroundSearchRules.PickTag(school, "School Days"));
        var clannad = JsonNode.Parse("""[{"name":"clannad","post_count":30000,"category":3},{"name":"clannad_after_story","post_count":500,"category":3}]""");
        Assert.Equal("clannad", BackgroundSearchRules.PickTag(clannad, "CLANNAD"));
        Assert.Null(BackgroundSearchRules.PickTag(JsonNode.Parse("""[{"name":"fairy_tail","post_count":99000,"category":3}]"""), "AIR")); // no whole-word match: nothing
        Assert.Contains("name_matches%5D=flowers%2A", BackgroundSearchRules.DanbooruTagsPrefixQuery("https://danbooru.donmai.us", "FLOWERS").Replace("[", "%5B").Replace("]", "%5D"));
        Assert.Contains("categories=010", BackgroundSearchRules.WallhavenQuery("https://wallhaven.cc/api/v1", "FLOWERS", BgSize.P1440, 1, animeOnly: true));
        Assert.Contains("categories=111", BackgroundSearchRules.WallhavenQuery("https://wallhaven.cc/api/v1", "Alien", BgSize.P1440, 1));
    }

    [Fact]
    public void Danbooru_marks_official_art_and_fan_art()
    {
        var posts = JsonNode.Parse("""[{"id":1,"rating":"g","image_width":3500,"image_height":2000,"file_url":"https://x/a.jpg","preview_file_url":"https://x/a_t.jpg","tag_string_general":"1girl official_art"},{"id":2,"rating":"g","image_width":3500,"image_height":2000,"file_url":"https://x/b.jpg","preview_file_url":"https://x/b_t.jpg","tag_string_general":"1girl"}]""");
        var r = BackgroundSearchRules.ParseDanbooru(posts, BgSize.P1440, "flowers_(innocent_grey)");
        Assert.Equal("Official art", r.Hits.Single(h => h.Id == "1").Provenance);
        Assert.Equal("Fan art", r.Hits.Single(h => h.Id == "2").Provenance);
        Assert.Equal("Source unknown", new BgHit(BgSource.File, "f", "a", "a", "", 0, 0, null).ProvenanceText);
    }

    [Fact]
    public void Quick_bookmark_keeps_its_screenshot_and_play_time()
    {
        var set = new BookmarkSet();
        var entry = Guid.NewGuid();
        var at = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        var b = set.Add(entry, "Bookmark 22 Dec · 2 h played", null, @"C:\shots\a.png", 7200, at)!;
        var back = BookmarkSet.FromJson(JsonNode.Parse(BookmarkSet.ToJson(set.Items).ToJsonString()));
        Assert.Equal(@"C:\shots\a.png", back.Single().Shot);
        Assert.Equal(7200, back.Single().PlayedSeconds);
        Assert.Equal(at, back.Single().SessionUtc);
        var plain = set.Add(entry, "No screenshot", null)!;
        Assert.Null(plain.Shot); Assert.Null(plain.PlayedSeconds);
    }

    /// <summary>The ef case in general form: a parent work and two installments sharing its metadata. The edition installed from the first
    /// installment's Steam release is linked to the parent; its identity, cover and Play target come from stable ids, and no "part 0" shows.</summary>
    [Fact]
    public void Parent_and_two_installments_resolve_by_stable_ids()
    {
        var parts = new List<SeriesPart> { new("steam:1001", "Tale one.", "2008", false), new("steam:1002", "Tale two.", "2008", false) };
        var edition = new LibraryEntry { Title = "Tale one.", Source = EntrySource.Steam, SteamAppId = 1001, VndbId = "v500" }; // v500 = the parent work
        int at = SeriesIdentity.CurrentIndex(parts, edition.SteamAppId, edition.VndbId);
        Assert.Equal(0, at); // its own release by AppID, not "Tale" similarity
        Assert.Equal("part 1 of 2", SeriesIdentity.PartLabel(parts, at));
        // opened without the edition (from the parent's own page): no current part, and no "part 0 of 2"
        Assert.Equal(-1, SeriesIdentity.CurrentIndex(parts, null, "v500"));
        Assert.Null(SeriesIdentity.PartLabel(parts, -1));
        Assert.Null(SeriesIdentity.PartLabel(parts.Take(1).ToList(), 0)); // a lone part has no counter
        // a similar title alone never claims a sibling
        var other = new LibraryEntry { Title = "Tale two", Source = EntrySource.Local, VndbId = "v500" };
        Assert.Equal(-1, SeriesIdentity.CurrentIndex(parts, other.SteamAppId, other.VndbId));
        // covers: the member's own (the second one's Steam capsule), never the parent's; a missing one keeps the placeholder
        string? Edition(string id) => id == "steam:1001" ? "art/one.jpg" : null;
        string? Saved(string id) => null;
        string? Own(string id) => id == "steam:1002" ? "https://cdn/1002/library_600x900.jpg" : null;
        Assert.Equal("art/one.jpg", SeriesIdentity.CoverFor(parts[0], Edition, Saved, Own));
        Assert.Equal("https://cdn/1002/library_600x900.jpg", SeriesIdentity.CoverFor(parts[1], Edition, Saved, Own));
        Assert.Null(SeriesIdentity.CoverFor(new SeriesPart("v999", "Unknown", null, false), Edition, Saved, Own));
        // Play target: the installed release itself (resolution changes nothing)
        Assert.Equal(1001, edition.SteamAppId);
        Assert.Equal("v500", edition.VndbId);
    }
}
