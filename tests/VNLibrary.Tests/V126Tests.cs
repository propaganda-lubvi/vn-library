using System.Text.Json.Nodes;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;

namespace VNLibrary.Tests;

/// <summary>v1.26 personal tags, the extended Library filter, saved filters and user smart collections.</summary>
public sealed class V126TagTests
{
    private static LibraryEntry E(string title, EntrySource src = EntrySource.Local, ReadingStatus? st = null, bool fav = false, bool played = false) =>
        new() { Title = title, Source = src, ReadingStatus = st, Favorite = fav, LastPlayedUtc = played ? DateTime.UtcNow.AddDays(-1) : null };

    [Fact]
    public void Tags_are_unique_by_name_ignoring_case_and_hash()
    {
        var set = new TagSet();
        var a = set.Create("Comfy")!;
        Assert.Same(a, set.Create("  #comfy "));
        Assert.Single(set.Items);
        Assert.Null(set.Create("  # "));
    }

    [Fact]
    public void Rename_refuses_a_name_another_tag_has_and_keeps_assignments()
    {
        var set = new TagSet();
        var a = set.Create("comfy")!; var b = set.Create("rainy")!;
        var game = Guid.NewGuid();
        set.Assign(a.Id, game);
        Assert.False(set.Rename(a.Id, "RAINY"));
        Assert.True(set.Rename(a.Id, "cozy"));
        Assert.Equal("cozy", set.Get(a.Id)!.Name);
        Assert.True(set.Has(a.Id, game));
        Assert.Equal("cozy", set.Label(game));
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void Toggle_assign_and_prune()
    {
        var set = new TagSet();
        var t = set.Create("x")!;
        Guid g1 = Guid.NewGuid(), g2 = Guid.NewGuid();
        Assert.True(set.Toggle(t.Id, g1));
        Assert.False(set.Toggle(t.Id, g1));
        set.Assign(t.Id, g1); set.Assign(t.Id, g2);
        Assert.Equal(1, set.Prune([g1]));
        Assert.Equal([g1], set.Get(t.Id)!.Entries);
    }

    [Fact]
    public void Changed_fires_once_per_change()
    {
        var set = new TagSet();
        int n = 0; set.Changed += () => n++;
        var t = set.Create("a")!; set.Create("A"); set.Assign(t.Id, Guid.NewGuid()); set.Rename(t.Id, "b"); set.Delete(t.Id);
        Assert.Equal(4, n);
    }

    [Fact]
    public void Filter_by_tag_matches_any_ticked_tag()
    {
        var tags = new TagSet();
        var comfy = tags.Create("comfy")!; var rainy = tags.Create("rainy")!; var other = tags.Create("other")!;
        var a = E("A"); var b = E("B"); var c = E("C");
        tags.Assign(comfy.Id, a.Id); tags.Assign(rainy.Id, b.Id); tags.Assign(other.Id, c.Id);
        var f = LibraryFilter.None.WithTag(comfy.Id, true).WithTag(rainy.Id, true);
        Assert.True(f.Matches(a, tags.IdsOf));
        Assert.True(f.Matches(b, tags.IdsOf));
        Assert.False(f.Matches(c, tags.IdsOf));
        Assert.False(f.Matches(a)); // no tag lookup: a tag rule can't match
    }

    [Fact]
    public void Source_and_played_and_favorites_combine_with_and()
    {
        var f = new LibraryFilter(FavoritesOnly: true) { Source = SourceFilter.Steam, Played = PlayedFilter.NeverPlayed };
        Assert.True(f.Matches(E("a", EntrySource.Steam, fav: true)));
        Assert.False(f.Matches(E("b", EntrySource.Local, fav: true)));
        Assert.False(f.Matches(E("c", EntrySource.Steam, fav: true, played: true)));
        Assert.False(f.Matches(E("d", EntrySource.Steam)));
        Assert.True(f.IsActive);
        Assert.False(LibraryFilter.None.IsActive);
    }

    [Fact]
    public void SameAs_compares_sets_by_content()
    {
        var t = Guid.NewGuid();
        var a = new LibraryFilter(false, new HashSet<ReadingStatus?> { ReadingStatus.Reading }).WithTag(t, true);
        var b = new LibraryFilter(false, new HashSet<ReadingStatus?> { ReadingStatus.Reading }).WithTag(t, true);
        Assert.True(a.SameAs(b));
        Assert.False(a.SameAs(b with { Played = PlayedFilter.Played }));
        Assert.True(LibraryFilter.None.SameAs(new LibraryFilter(false, new HashSet<ReadingStatus?>())));
    }

    [Fact]
    public void Describe_and_rule_text_name_every_criterion()
    {
        var tags = new TagSet(); var t = tags.Create("comfy")!;
        var f = new LibraryFilter(true, new HashSet<ReadingStatus?> { ReadingStatus.OnHold, ReadingStatus.Reading }) { Source = SourceFilter.Local, Played = PlayedFilter.Played }.WithTag(t.Id, true);
        Assert.Equal("Favorites · Reading, On hold · #comfy · Local games · Played", f.Describe(id => tags.Get(id)?.Name));
        Assert.Equal("Favorites, status Reading or On hold, tagged #comfy, on this PC, played", f.RuleText(id => tags.Get(id)?.Name));
        Assert.Equal("Every game", LibraryFilter.None.RuleText(null));
    }

    [Fact]
    public void Filter_json_round_trips_and_ignores_junk()
    {
        var t = Guid.NewGuid();
        var f = new LibraryFilter(true, new HashSet<ReadingStatus?> { ReadingStatus.Finished, null }) { Source = SourceFilter.Steam, Played = PlayedFilter.NeverPlayed }.WithTag(t, true);
        var back = PersonalJson.Filter(PersonalJson.Filter(f));
        Assert.True(f.SameAs(back));
        var junk = JsonNode.Parse("""{"favoritesOnly":"yes","statuses":["Nope","Completed",3],"tags":["not-a-guid"],"source":"Moon","played":7}""");
        var j = PersonalJson.Filter(junk);
        Assert.False(j.FavoritesOnly);
        Assert.Equal([ReadingStatus.Finished], j.Statuses!.ToList());
        Assert.Null(j.Tags);
        Assert.Equal(SourceFilter.Any, j.Source);
    }

    [Fact]
    public void Named_filters_update_rename_delete_and_forget_deleted_tags()
    {
        var set = new NamedFilterSet("Saved filter");
        var tag = Guid.NewGuid();
        var f = set.Create("Comfy", LibraryFilter.None.WithTag(tag, true))!;
        var g = set.Create("comfy", new LibraryFilter(true))!;
        Assert.Equal("comfy 2", g.Name);
        Assert.False(set.Update(f.Id, LibraryFilter.None.WithTag(tag, true))); // same rule: no change
        var other = Guid.NewGuid();
        Assert.True(set.Update(f.Id, new LibraryFilter(true).WithTag(tag, true).WithTag(other, true)));
        Assert.Equal(1, set.ForgetTag(tag)); // it also asks for another tag: the deleted one goes
        Assert.Equal([other], set.Get(f.Id)!.Filter.Tags!.ToList());
        Assert.True(set.Get(f.Id)!.Filter.FavoritesOnly);
        Assert.Equal(0, set.ForgetTag(other)); // its only tag: kept, so the rule matches nothing instead of every game
        Assert.Single(set.UsingTag(other));
        Assert.Equal("Favorites · #(deleted tag)", set.Get(f.Id)!.Filter.Describe(_ => null));
        Assert.True(set.Rename(g.Id, "Favs"));
        Assert.True(set.Delete(g.Id));
        Assert.Single(set.Items);
    }
}

/// <summary>v1.26 persistence: tags, saved filters and smart collections live in their own preview-data.json sections.</summary>
public sealed class V126SidecarTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vnl-v126-" + Guid.NewGuid().ToString("N"));
    public V126SidecarTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Sections_round_trip_through_a_restart()
    {
        var store = new LibraryStore(new AppPaths(_dir));
        var tags = new TagSet(); var t = tags.Create("comfy")!; var game = Guid.NewGuid(); tags.Assign(t.Id, game);
        var smart = new NamedFilterSet("Smart collection"); var s = smart.Create("Comfy reads", new LibraryFilter(false, new HashSet<ReadingStatus?> { ReadingStatus.Reading }).WithTag(t.Id, true))!;
        var saved = new NamedFilterSet("Saved filter"); saved.Create("Steam", LibraryFilter.None with { Source = SourceFilter.Steam });
        store.SaveTags(tags.Items);
        store.SaveNamed(PreviewSidecar.SmartCollectionsSection, smart.Items);
        store.SaveNamed(PreviewSidecar.SavedFiltersSection, saved.Items);

        var again = new LibraryStore(new AppPaths(_dir));
        var t2 = new TagSet(again.LoadTags());
        Assert.True(t2.Has(t.Id, game));
        var s2 = again.LoadNamed(PreviewSidecar.SmartCollectionsSection).Single();
        Assert.Equal(s.Id, s2.Id);
        Assert.True(s.Filter.SameAs(s2.Filter));
        Assert.Equal(SourceFilter.Steam, again.LoadNamed(PreviewSidecar.SavedFiltersSection).Single().Filter.Source);
    }

    [Fact]
    public void Older_builds_saving_collections_leave_the_new_sections_alone()
    {
        var store = new LibraryStore(new AppPaths(_dir));
        var tags = new TagSet(); tags.Create("keep me");
        store.SaveTags(tags.Items);
        // What v1.25 does: rewrite collections, Play Next and library entries (it knows nothing of the new sections).
        store.SaveCollections([new LibraryCollection { Name = "Manual" }], null);
        store.SavePlayNext([]);
        store.Save([new LibraryEntry { Title = "x" }]);
        var again = new LibraryStore(new AppPaths(_dir));
        Assert.Equal("keep me", again.LoadTags().Single().Name);
        Assert.Equal("Manual", again.LoadCollections().Items.Single().Name);
    }
}

/// <summary>v1.26 TV appearance: readable text on every accent, and the background fallbacks.</summary>
public sealed class V126AppearanceTests
{
    [Fact]
    public void Every_accent_has_readable_text_on_it()
    {
        foreach (var a in TvAppearance.Accents.Where(a => a.Hex is not null))
        {
            var c = TvAppearance.Parse(a.Hex!);
            Assert.True(TvAppearance.Contrast(c, TvAppearance.ReadableOnAccent(c)) >= 4.5, a.Name);
            // and the accent itself stands out on TV Mode's dark panels (#150F11)
            Assert.True(TvAppearance.Contrast(c, (0x15, 0x0F, 0x11)) >= 3, a.Name + " on dark");
        }
    }

    [Fact]
    public void Dark_accent_gets_white_text()
        => Assert.Equal(((byte)255, (byte)255, (byte)255), TvAppearance.ReadableOnAccent(TvAppearance.Parse("#203060")));

    [Fact]
    public void Missing_fixed_image_falls_back_to_the_theme_background()
    {
        Assert.Equal(TvAppearance.BackgroundTheme, TvAppearance.EffectiveBackground("Image", @"C:\nope.png", _ => false));
        Assert.Equal(TvAppearance.BackgroundTheme, TvAppearance.EffectiveBackground("Image", null, _ => true));
        Assert.Equal(TvAppearance.BackgroundImage, TvAppearance.EffectiveBackground("Image", @"C:\yes.png", _ => true));
        Assert.Equal(TvAppearance.BackgroundArtwork, TvAppearance.EffectiveBackground("weird", null, _ => true));
    }

    [Fact]
    public void Unknown_values_fall_back_to_defaults()
    {
        Assert.Null(TvAppearance.AccentOf("Purple-ish").Hex);
        Assert.Equal(TvAppearance.StartLast, TvAppearance.StartPage("Moon"));
        Assert.Equal(TvAppearance.StartCollections, TvAppearance.StartPage("Collections"));
    }

    [Fact]
    public void New_tv_settings_are_protected_from_stable_saves()
    {
        foreach (var f in new[] { "tvAccent", "tvBackground", "tvBackgroundImage", "tvWelcome", "tvWelcomeImage", "tvWelcomeStart", "tvLastPage" })
            Assert.Contains(f, PreviewSidecar.SettingsFields);
    }
}
