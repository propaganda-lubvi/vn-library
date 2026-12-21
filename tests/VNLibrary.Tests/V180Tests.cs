using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;

namespace VNLibrary.Tests;

/// <summary>v1.80: the Library home caption rules, the Light colour map and the Theme (colour mode) setting.</summary>
public class V180Tests
{
    [Fact]
    public void Vertical_original_title_only_for_short_cjk_script()
    {
        var v = HomeCaption.Vertical("素晴らしき日々", 9);
        Assert.NotNull(v);
        Assert.Equal(7, v!.Count);
        Assert.All(v, g => Assert.False(g.Turn));
        Assert.Null(HomeCaption.Vertical("終ノ空 remake", 9));              // Latin letters: horizontal
        Assert.Null(HomeCaption.Vertical("CLANNAD", 9));
        Assert.Null(HomeCaption.Vertical("", 9));
        Assert.Null(HomeCaption.Vertical("あいうえおかきくけこさし", 9));     // too long
        var dash = HomeCaption.Vertical("ルートダブル", 9);
        Assert.NotNull(dash);
        Assert.True(dash![1].Turn);                                          // the long vowel mark is turned
    }

    [Theory]
    [InlineData("素晴らしき日々～不連続存在～")]
    [InlineData("素晴らしき日々 ～不連続存在～")]
    [InlineData("素晴らしき日々〜不連続存在〜")]
    [InlineData("素晴らしき日々~不連続存在~")]
    public void A_subtitle_leaves_the_main_title_for_the_column(string original)
    {
        var v = HomeCaption.Vertical(original, 9);
        Assert.NotNull(v);
        Assert.Equal("素晴らしき日々", string.Concat(v!.Select(g => g.Glyph)));
    }

    [Fact]
    public void Excerpt_keeps_whole_sentences_and_drops_markup()
    {
        string syn = "The same few days in July, seen by different people. Nobody agrees on what is real. [url=https://x]Link[/url] And then more text follows here for a while.\n\n[From Steam]";
        var e = HomeCaption.Excerpt(syn, 90);
        Assert.Equal("The same few days in July, seen by different people. Nobody agrees on what is real.", e);
        Assert.Equal("", HomeCaption.Excerpt(null));
        Assert.DoesNotContain("[", HomeCaption.Excerpt("[spoiler]secret[/spoiler] A plain start.", 200));
        var cut = HomeCaption.Excerpt(new string('a', 30) + " " + string.Join(" ", Enumerable.Repeat("word", 80)), 120);
        Assert.EndsWith("…", cut);
        Assert.True(cut.Length <= 121);
    }

    [Fact]
    public void Meta_line_has_status_then_known_facts()
    {
        Assert.Equal(["Reading", "7 h 37 min played", "Last session 3 days ago"], HomeCaption.Meta("Reading", "7 h 37 min played", "3 days ago"));
        Assert.Equal(["No status", "Not played yet"], HomeCaption.Meta("No status", "Not played yet", null));
    }

    [Fact]
    public void Light_map_inverts_neutral_tones_and_keeps_saturated_ones()
    {
        var surface = TvAppearance.LightMap(0xFF, 0x15, 0x0F, 0x11);   // the warm near-black page
        Assert.True(TvAppearance.Luminance((surface.R, surface.G, surface.B)) > 0.8);
        var text = TvAppearance.LightMap(0xFF, 0xF8, 0xF1, 0xEC);      // the title white
        Assert.True(TvAppearance.Contrast((text.R, text.G, text.B), (surface.R, surface.G, surface.B)) >= 7, "titles keep at least 7:1 on the page");
        var muted = TvAppearance.LightMap(0xFF, 0xC8, 0xB9, 0xB2);     // secondary text
        Assert.True(TvAppearance.Contrast((muted.R, muted.G, muted.B), (surface.R, surface.G, surface.B)) >= 4.5, "secondary text keeps 4.5:1");
        var red = TvAppearance.LightMap(0xFF, 0xE0, 0x50, 0x50);       // danger red: unchanged
        Assert.Equal((0xE0, 0x50, 0x50), (red.R, red.G, red.B));
        var scrim = TvAppearance.LightMap(0xA6, 0x07, 0x0A, 0x12);    // a translucent dark scrim → a translucent light veil
        Assert.Equal(0xA6, scrim.A);
        Assert.True(scrim.R > 200);
    }

    [Fact]
    public void Color_mode_defaults_to_dark_and_is_kept_by_the_sidecar()
    {
        Assert.Equal(TvAppearance.ModeDark, new AppSettings().ColorMode);
        Assert.False(TvAppearance.IsLight(""));
        Assert.False(TvAppearance.IsLight(null));
        Assert.True(TvAppearance.IsLight("light"));
        Assert.Contains("colorMode", PreviewSidecar.SettingsFields);
    }
}
