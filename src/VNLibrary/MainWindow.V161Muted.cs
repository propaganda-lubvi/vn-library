using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.61 the "Muted" TV Mode theme (TV Settings › Appearance › Theme; the dusk mockups). v1.63: the default appearance (Theme: Muted (default) · OLED Black).
/// <list type="bullet">
/// <item>Colours: every theme colour inside TV Mode goes through <see cref="TvAppearance.MutedMap"/> (warm near-black surfaces become a
/// cool dusk slate, translucent ones a little more see-through; outlines and secondary text a cool grey; titles a soft white), the
/// same scoped way OLED Black works. The accent is a soft dusk blue unless a TV accent was chosen. Danger / warning / OK colours are
/// semantic and keep their own colours (ThemeService never registers them), so errors and destructive actions stay recognizable.</item>
/// <item>Chrome: header tabs are plain text with an accent underline on the open page (<c>TvTabMuted</c>); controller focus is a separate
/// light outline. Tab, crumb and clock chips and the Wallpaper caption backing go away; shared gradients take their place.</item>
/// <item>Wallpapers keep their colours: the full-screen "Dim wallpapers" layer is not drawn on the wallpaper-first views (Wallpaper,
/// Minimal, Discover); local gradients (<c>TvMutedTop</c> along the top, <c>TvMutedBottom</c> from the lower left, <c>TvMutedFoot</c>
/// under the hints bar) carry the text. Pages full of text (grids, rails) keep the user's dim choice.</item>
/// <item>Sheets and dialogs: a lighter scrim and the translucent slate card; Browse in Minimal is a compact panel (icon + label rows,
/// a VN Library | Game Shelf switch) in the same place.</item>
/// </list>
/// Switching applies in place: nothing is rebuilt, so the selected title, filters, scroll position and focus stay.
/// </summary>
public partial class MainWindow
{
    private readonly List<string> _mutedKeys = new();
    private bool _mutedApplied;

    /// <summary>
    /// The Muted theme is in effect. v1.63 Muted is the default appearance: every profile that has not chosen OLED Black gets it,
    /// whatever tvTheme says ("" = the old Default, which no longer exists, "Muted", or anything unknown). OLED Black keeps its saved choice.
    /// </summary>
    private bool MutedChosen => LightChosen || TvAppearance.EffectiveTheme(S.Settings.TvTheme, S.Settings.TvOledBlack) != TvAppearance.ThemeOledBlack; // v1.69 muted TEST builds on Muted; v1.80 Light too
    private bool MutedOn => _tv && MutedChosen;
    /// <summary>v1.69 the muted TEST preset (plum palette + the redesigned Library, Details and Discover screens) is chosen.</summary>
    private bool MtChosen => !LightChosen && TvAppearance.EffectiveTheme(S.Settings.TvTheme, S.Settings.TvOledBlack) == TvAppearance.ThemeMutedTest; // v1.80 Light has its own palette
    /// <summary>v1.69 muted TEST is in effect (TV Mode).</summary>
    private bool MtOn => _tv && MtChosen;
    /// <summary>v1.70 the redesigned Library home, Details and Discover layouts (first shipped as muted TEST) are in effect: every Muted
    /// theme (Muted with its own slate palette, muted TEST with plum). OLED Black keeps the older layouts.</summary>
    private bool MtLay => MutedOn;

    /// <summary>The theme row's index (v1.63: Muted, the default, 0; OLED Black 1). The old Default entry is gone.</summary>
    private int TvThemeIndex => S.Settings.TvOledBlack ? 1 : MtChosen ? 2 : 0;
    private static readonly string[] TvThemeNames = ["Muted (default)", "OLED Black", "muted TEST"]; // v1.69 muted TEST

    private void ChooseTvTheme(int i, string how)
    {
        if (i == TvThemeIndex) return;
        bool wasMt = MtChosen, wasLay = MutedChosen;
        S.Settings.TvOledBlack = i == 1;
        // v1.63 written out so the saved value says what is shown; v1.69 muted TEST is its own value (older builds read it as Muted)
        S.Settings.TvTheme = i == 2 ? TvAppearance.ThemeMutedTest : TvAppearance.ThemeMuted;
        S.SaveSettings();
        var focus = PadNavigator.FocusOf(this) as FrameworkElement;
        ApplyTvLook();
        if (wasMt != MtChosen || wasLay != MutedChosen) MtThemeChanged(); // v1.69 the redesigned screens switch layout in place (v1.70 also Muted ↔ OLED Black)
        if (focus is { IsVisible: true } && !ReferenceEquals(PadNavigator.FocusOf(this), focus)) PadNavigator.SetFocus(focus);
        Log.Info($"TV Settings: Theme → {TvThemeNames[i]} ({how}); focus {PadNavigator.DescribeFocus(this)}");
    }

    /// <summary>Put Muted on or off for TV Mode (TV Mode start / end, the theme row, ApplyTvLook).</summary>
    public void ApplyTvMuted()
    {
        bool on = MutedOn;
        foreach (var k in _mutedKeys) TvRoot.Resources.Remove(k);
        _mutedKeys.Clear();
        if (on)
        {
            foreach (var (name, a, r, g, b) in ThemeService.DesignColors())
            {
                if (name.Contains("Accent", StringComparison.Ordinal) || AccentTintKeys.Contains(name)) continue; // the accent: ApplyTvAccent
                var m = LightChosen ? TvAppearance.LightMap(a, r, g, b) : MtChosen ? TvAppearance.MutedTestMap(a, r, g, b) : TvAppearance.MutedMap(a, r, g, b); // v1.69 muted TEST: plum; v1.80 Light
                Put(name, Color.FromArgb(m.A, m.R, m.G, m.B));
            }
            // the chips behind tabs, crumb and clock and the Wallpaper caption backing: gone (the shared gradients carry that text);
            // the active tab is the underline of TvTabMuted, not a filled chip
            Put("TvChipBrush", Color.FromArgb(0x00, 0x12, 0x18, 0x27));
            Put("TvCaptionBrush", Color.FromArgb(0x00, 0x12, 0x18, 0x27));
            Put("TvTabActiveBrush", Color.FromArgb(0x00, 0x12, 0x18, 0x27));
            // v1.61.1 dialog cards (sheets such as Find a background, Refine's and Settings' panels, the TV notices): MutedMap made the
            // card 79 % opaque, so the wallpaper and the previous screen's controls read through it. A denser blue-grey (94 %) keeps a
            // hint of translucency at the edges of the shadow but a readable surface behind text.
            Put("T_F51D1518", MutedCard);
            if (LightChosen) V80PutLightExtras(); else if (MtChosen) MtPutExtras(); else MutedPutExtras(); // v1.69 plum page background, borders, focus; v1.70 Muted's own slate values for the shared layouts; v1.80 Light
        }
        // v1.61.1 inside a sheet the focused row's fill was a light 25 % white over a see-through card: it got lighter than the text could
        // carry on a bright wallpaper. Muted: a quiet steel tint; the white ring still marks focus.
        if (on) TvSheetCard.Resources["T_40F4ECE7"] = MutedRowFocus; else TvSheetCard.Resources.Remove("T_40F4ECE7");
        foreach (var tab in new[] { TvTabLibrary, TvTabCollections, TvTabContinue, TvTabWishlist, TvTabDiscover })
            tab.Style = (Style)FindResource(on ? "TvTabMuted" : "TvTab");
        TvMutedTop.Visibility = TvMutedBottom.Visibility = TvMutedFoot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TvSheetScrim.Background = on ? MutedSheetScrim : SheetScrim;
        // the hints bar: a light translucent strip over the bottom gradient instead of a heavy dark bar
        if (on) TvFooter.Background = MutedFooter; else TvFooter.SetResourceReference(Border.BackgroundProperty, "T_E6150F11");
        if (on != _mutedApplied) Log.Info(on ? $"Muted on: {_mutedKeys.Count} theme colours dusk slate, underline tabs, local gradients; accent {(TvAppearance.AccentOf(S.Settings.TvAccent).Hex is null ? "dusk blue" : S.Settings.TvAccent)}" : "Muted off");
        _mutedApplied = on;
        ApplyTvDim();
        ApplyMtRing(); // v1.69
        StyleMutedPanels();
        TvSettingsBack.Background = on ? MutedPage() : MatteRefine;
        if (_profRoot is not null) ApplyProfileLook(_profLook); // My Profile (and Friends) has its own palette: re-derive it
        if (_tv) { RefreshWall(); SyncMutedWall(); if (GsPageShown) BuildGsPage(); } // v1.61.1 Muted Wallpaper: compact strip and one-row header on, or back (selection and focus kept)
    }

    private void Put(string key, Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        TvRoot.Resources[key] = brush;
        _mutedKeys.Add(key);
    }

    private Brush MutedFooter => SheetBrush(new SolidColorBrush(Dusk(Color.FromArgb(0x99, 0x0D, 0x12, 0x20))));

    /// <summary>A lighter scrim behind sheets in Muted: the page stays visible around the translucent card.</summary>
    private Brush MutedSheetScrim => SheetBrush(new SolidColorBrush(Dusk(Color.FromArgb(0xA8, 0x08, 0x0C, 0x16)))); // v1.61.1 0x73 → 0xA8: the page behind stays visible but its controls no longer compete with the sheet

    /// <summary>v1.61.1 Muted's dialog card colour (see ApplyTvMuted) and the focused row fill inside sheets.</summary>
    private Color MutedCard => Dusk(Color.FromArgb(0xF0, 0x1B, 0x23, 0x35));
    private Brush MutedRowFocus => SheetBrush(new SolidColorBrush(LightChosen ? Color.FromArgb(0x26, 0x1E, 0x3A, 0x64) : MtChosen ? Color.FromArgb(0x40, 0xDC, 0xA0, 0xB3) : Color.FromArgb(0x38, 0x7E, 0x96, 0xC4)));

    /// <summary>
    /// v1.69 one of Muted's code-set dusk-slate surface colours as the active preset shows it: unchanged under Muted, the plum
    /// equivalent (same alpha and lightness role) under muted TEST. Text and outline colours pass through.
    /// </summary>
    private Color Dusk(Color c)
    {
        if (LightChosen) return LightC(c); // v1.80 Light: the pale equivalent (same alpha and role)
        if (!MtChosen) return c;
        var m = TvAppearance.DuskToPlum(c.A, c.R, c.G, c.B);
        return Color.FromArgb(m.A, m.R, m.G, m.B);
    }

    /// <summary>
    /// v1.61 wallpaper-first views under Muted: the wallpaper keeps its colours (no full-screen dim); the local gradients carry the text.
    /// </summary>
    private bool MutedWallpaperFirst =>
        MutedOn && (DiscoverOpen || MinOn || WallPageName() is { } p && PageView(p) is "Wallpaper" or MinimalView);

    /// <summary>v1.61 panels that keep a fixed (code-set) colour get the Muted surfaces too (Discover empty state, Refine page).</summary>
    private void StyleMutedPanels()
    {
        StyleDiscoverStart();
        StyleRefineSurface();
    }
}
