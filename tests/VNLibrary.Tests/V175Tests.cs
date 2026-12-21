using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;

namespace VNLibrary.Tests;

/// <summary>v1.75: shared Details facts, the played state, Search VNDB ranking / filters / editions, the saved edition.</summary>
public class V175Tests
{
    [Fact]
    public void Facts_only_known_values_in_fixed_order()
    {
        var f = DetailsFacts.Build(66, 4791, 1620, 300, 4, ["ja", "en", "es", "ru", "zh-Hans", "zh-Hant", "ko"]);
        Assert.Equal(["VNDB rating", "Length", "Languages"], f.Select(x => x.Label));
        Assert.Equal("★ 6.6", f[0].Value);
        Assert.Equal("4,791 votes", f[0].Note);
        Assert.Equal("about 27 h", f[1].Value);
        Assert.Equal("EN · RU · JA  +3", f[2].Value); // zh-Hans + zh-Hant are one ZH
        Assert.Empty(DetailsFacts.Build(null, 0, null, 0, null, []));
    }

    [Fact]
    public void Length_uses_votes_else_category_never_a_placeholder()
    {
        Assert.Equal("Long", DetailsFacts.Length(1620, 0, 4));   // no votes behind the minutes
        Assert.Equal("about 45 min", DetailsFacts.Length(45, 3, 1));
        Assert.Null(DetailsFacts.Length(null, 0, null));
    }

    [Fact]
    public void Kicker_developer_then_year()
    {
        Assert.Equal("Overflow  ·  2005", DetailsFacts.Kicker(["Overflow"], "2005-04-28"));
        Assert.Equal("2005", DetailsFacts.Kicker([], "2005"));
        Assert.Equal("", DetailsFacts.Kicker(null, "TBA"));
    }

    [Fact]
    public void Played_state_separates_duration_and_session()
    {
        Assert.Equal("Not played yet", PlayedState.Played(0, null));
        Assert.Equal("No time recorded", PlayedState.Played(0, new DateTime(2026, 11, 23))); // the DDLC case
        Assert.Equal("No time recorded", PlayedState.Played(null, new DateTime(2026, 11, 23)));
        Assert.Equal(PlayTimeText.Duration(TimeSpan.FromSeconds(17000)), PlayedState.Played(17000, null));
    }

    [Theory]
    [InlineData("https://store.steampowered.com/app/2258770/The_Shell_Part_I/", 2258770)]
    [InlineData("steam:2258770", 2258770)]
    [InlineData("2258770", null)]          // a bare number is not taken for an AppID
    [InlineData("The Shell Part I: Inferno", null)]
    public void Steam_app_only_from_a_link(string q, int? app) => Assert.Equal(app, VndbSearch.SteamAppIn(q));

    [Fact]
    public void Under20_known_estimate_or_short_category_unknown_left_out()
    {
        Assert.True(VndbSearch.Under20(new DiscoverVn("v1", "a") { LengthMinutes = 360, LengthVotes = 10, LengthCategory = 3 }));
        Assert.False(VndbSearch.Under20(new DiscoverVn("v2", "b") { LengthMinutes = 1500, LengthVotes = 10, LengthCategory = 2 }));
        Assert.True(VndbSearch.Under20(new DiscoverVn("v3", "c") { LengthCategory = 2 }));
        Assert.False(VndbSearch.Under20(new DiscoverVn("v4", "d") { LengthCategory = 3 }));  // Medium spans past 20 h
        Assert.False(VndbSearch.Under20(new DiscoverVn("v5", "e")));
    }

    [Fact]
    public void Order_keeps_exact_first_then_sort_and_dedupes_with_edition()
    {
        var exact = new DiscoverVn("v810", "Kara no Shoujo") { VoteCount = 10 };
        var pop = new DiscoverVn("v1", "Popular") { VoteCount = 9000, Rating = 60, Released = "2010-01-01" };
        var rated = new DiscoverVn("v2", "Rated") { VoteCount = 50, Rating = 90, Released = "2024-05-01" };
        var ed = new WantEdition("r108125", "The Shell Part I: Inferno - Censored Edition", "2023-07-28", 2258770);
        var hits = new[] { new VsHit(rated, null, false), new VsHit(exact, null, false), new VsHit(pop, null, false), new VsHit(exact, ed, true) };
        Assert.Equal(["v810", "v1", "v2"], VndbSearch.Order(hits, VsSort.Popular).Select(h => h.Vn.Id));
        Assert.Equal(["v810", "v2", "v1"], VndbSearch.Order(hits, VsSort.Rated).Select(h => h.Vn.Id));
        Assert.Equal(["v810", "v2", "v1"], VndbSearch.Order(hits, VsSort.Newest).Select(h => h.Vn.Id));
        Assert.Equal(ed, VndbSearch.Order(hits, VsSort.Popular)[0].Edition);
    }

    [Fact]
    public void Exact_title_ignores_case_and_punctuation()
    {
        Assert.True(VndbSearch.ExactTitle(new DiscoverVn("v97", "Saya no Uta"), "saya no uta"));
        Assert.False(VndbSearch.ExactTitle(new DiscoverVn("v22591", "Saya no Uta - Derangement"), "saya no uta"));
    }

    [Fact]
    public void Recent_searches_newest_first_unique_capped()
    {
        var r = VndbSearch.Remember(["a", "B", "c"], "b");
        Assert.Equal(["b", "a", "c"], r);
        Assert.Equal(8, Enumerable.Range(0, 20).Aggregate(new List<string>(), (acc, i) => VndbSearch.Remember(acc, $"q{i}")).Count);
    }

    [Fact]
    public void Upsert_keeps_the_saved_edition_until_another_is_saved()
    {
        var ed = new WantEdition("r1", "Edition", "2023", 5);
        var list = WantToRead.Upsert([], new WantToReadItem { VnId = "v810", Title = "Kara no Shoujo", Edition = ed }, out _);
        list = WantToRead.Upsert(list, new WantToReadItem { VnId = "v810", Title = "Kara no Shoujo", Description = "x" }, out bool added);
        Assert.False(added);
        Assert.Equal(ed, list[0].Edition);
        var ed2 = ed with { ReleaseId = "r2" };
        list = WantToRead.Upsert(list, list[0] with { Edition = ed2 }, out _);
        Assert.Equal("r2", list[0].Edition!.ReleaseId);
    }

    [Fact]
    public void Filter_sends_language_and_release_to_vndb_not_length()
    {
        var f = VndbSearch.Filter("everlasting", new VsFilters(true, true, true)).ToJsonString();
        Assert.Contains("\"lang\",\"=\",\"en\"", f);
        Assert.Contains("\"released\"", f); Assert.Contains("today", f);
        Assert.DoesNotContain("length", f);
    }
}
