using System.Globalization;

namespace VNLibrary.Core.Models;

/// <summary>
/// v1.26 TV Mode personalization: an accent colour for TV Mode, what fills the background, and the optional welcome screen.
/// Defaults keep TV Mode exactly as it was (theme accent, the selected game's artwork, no welcome screen).
/// </summary>
public static class TvAppearance
{
    public sealed record Accent(string Name, string Label, string? Hex);

    public const string ThemeAccent = "Theme";

    /// <summary>All are light enough that the dark text on accent buttons stays readable (see <see cref="ReadableOnAccent"/>).</summary>
    public static readonly IReadOnlyList<Accent> Accents =
    [
        new(ThemeAccent, "Follow the theme", null),
        new("Rose", "Rose", "#F2A488"),
        new("Sky", "Sky", "#8EC5FF"),
        new("Mint", "Mint", "#7FD8B5"),
        new("Gold", "Gold", "#F2CF6B"),
        new("Lilac", "Lilac", "#C3A6F5"),
    ];

    public static Accent AccentOf(string? name) => Accents.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Accents[0];

    public const string BackgroundArtwork = "Artwork", BackgroundImage = "Image", BackgroundTheme = "Theme";

    public static string Background(string? v) => v switch
    {
        BackgroundImage => BackgroundImage,
        BackgroundTheme => BackgroundTheme,
        _ => BackgroundArtwork,
    };

    /// <summary>What actually fills the background: a fixed image that no longer exists falls back to the theme background.</summary>
    public static string EffectiveBackground(string? mode, string? image, Func<string, bool> exists) =>
        Background(mode) == BackgroundImage && (string.IsNullOrWhiteSpace(image) || !exists(image!)) ? BackgroundTheme : Background(mode);

    // ---- v1.38 OLED Black ----

    /// <summary>The accent OLED Black uses while the TV accent follows the theme: near-white, so focus and primary actions are white.</summary>
    public const string OledAccentHex = "#F2F2F2";

    /// <summary>
    /// A theme colour as OLED Black shows it: no hue at all. Page and panel backgrounds go to true black (the darkest surfaces
    /// exactly #000000, raised surfaces a few steps above so cards and buttons still read), titles to pure white, secondary
    /// text (metadata, tags, synopsis) to a neutral grey that keeps at least 7:1 on black. Alpha is kept, so scrims and
    /// outlines stay what they were. Pictures are never passed through this.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) OledMap(byte a, byte r, byte g, byte b)
    {
        double y = 0.299 * r + 0.587 * g + 0.114 * b; // perceived lightness, 0..255
        double v = y switch
        {
            < 90 => Math.Max(0, y - 18) * 0.75,          // surfaces: page backgrounds (#0B0809, #150F11) → 0, #1A1416 → 3, #2A1D21 → 11
            < 200 => 64 + (y - 90) * (168 - 64) / 110.0, // muted text and outlines
            < 236 => 168 + (y - 200) * (196 - 168) / 36.0, // secondary text: neutral grey
            _ => 255,                                    // titles: white
        };
        byte k = (byte)Math.Round(Math.Clamp(v, 0, 255));
        return (a, k, k, k);
    }

    // ---- v1.61 Muted ----

    public const string ThemeMuted = "Muted";
    public const string ThemeOledBlack = "OLED Black";

    /// <summary>
    /// v1.63 the TV theme actually shown: OLED Black when it is chosen, otherwise Muted. Muted replaced the old Default look, so a fresh
    /// profile (tvTheme ""), one that used the old Default (""), one saved with "Muted" and any unknown value all get Muted.
    /// </summary>
    public static string EffectiveTheme(string? tvTheme, bool oledBlack) =>
        oledBlack ? ThemeOledBlack : string.Equals(tvTheme, ThemeMutedTest, StringComparison.OrdinalIgnoreCase) ? ThemeMutedTest : ThemeMuted;
    /// <summary>The accent Muted uses while the TV accent follows the theme: a soft dusk blue (focus glow, underline, primary actions).</summary>
    public const string MutedAccentHex = "#9CC8EC";

    /// <summary>
    /// A theme colour as Muted shows it: the warm near-black surfaces become a cool dusk slate (hue ~222°, low saturation) and, when
    /// they were translucent, a little more see-through, so less of every control is a heavy box; outlines and secondary text become
    /// a cool grey; titles a soft white. The lightness order is kept, so contrast between text and its surface stays what it was
    /// (surfaces only get darker or stay, text only lighter or stays). Pictures are never passed through this.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) MutedMap(byte a, byte r, byte g, byte b)
    {
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        static byte B8(double v) => (byte)Math.Round(Math.Clamp(v, 0, 255));
        if (y < 90)
        {
            // surfaces: #150F11 (y≈17) → #121827; keep the darkest darker than the raised ones
            double k = Math.Max(0, y) / 17.0;
            byte na = a == 0xFF ? a : B8(a * 0.82);
            return (na, B8(18 * k), B8(24 * k), B8(37 * k));
        }
        if (y < 200) return (a, B8(y * 0.93), B8(y * 0.99), B8(y * 1.09)); // outlines, muted text: cool grey
        return (a, B8(Math.Min(255, y * 0.985)), B8(Math.Min(255, y * 0.995)), B8(Math.Min(255, y * 1.02))); // text: soft white
    }

    // ---- v1.69 muted TEST (the plum redesign) ----

    /// <summary>v1.69 the plum redesign preset, chosen in TV Settings › Appearance › Theme. Older builds read it as Muted.</summary>
    public const string ThemeMutedTest = "muted TEST";

    /// <summary>The palette of muted TEST (dark). Shared by the colour map, the code-built surfaces and the on-screen keyboard.</summary>
    public static class Plum
    {
        public const string Background = "#18151D", Surface = "#24202B", Text = "#F0E8E5", Secondary = "#BFB3C1", Accent = "#DCA0B3", Border = "#493D4B";
        /// <summary>Controller focus: a bright warm white outline, easy to see from the couch over any picture.</summary>
        public const string Focus = "#FFF6F2";
        public const string Deep = "#110E14";
    }

    /// <summary>
    /// A theme colour as muted TEST shows it: warm near-black surfaces become the plum background (#18151D) and, a step up, the plum
    /// surface (#24202B); outlines and muted text a plum grey; secondary text #BFB3C1; titles the warm off-white #F0E8E5. The lightness
    /// order is kept (surfaces only darker or equal, text only lighter or equal), translucent surfaces stay a little see-through.
    /// Pictures are never passed through this.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) MutedTestMap(byte a, byte r, byte g, byte b)
    {
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        static byte B8(double v) => (byte)Math.Round(Math.Clamp(v, 0, 255));
        static (double, double, double) L((byte R, byte G, byte B) x, (byte R, byte G, byte B) z, double t) =>
            (x.R + (z.R - x.R) * t, x.G + (z.G - x.G) * t, x.B + (z.B - x.B) * t);
        (double R, double G, double B) c;
        byte na = a;
        if (y < 90)
        {
            // #0B0809 / #150F11 (y≈9..17) → deep … background; #1A1416..#2A1D21 (y≈21..32) → background … surface; lighter → a raised plum
            var deep = Parse(Plum.Deep); var bg = Parse(Plum.Background); var sf = Parse(Plum.Surface); var hi = Parse(Plum.Border);
            c = y <= 17 ? L(deep, bg, Math.Max(0, y) / 17.0) : y <= 32 ? L(bg, sf, (y - 17) / 15.0) : L(sf, hi, Math.Min(1, (y - 32) / 58.0));
            na = a == 0xFF ? a : B8(a * 0.9);
        }
        else if (y < 200)
        {
            // outlines and muted text: plum grey, from the border colour up to the secondary text colour
            var lo = Parse(Plum.Border); var hi = Parse(Plum.Secondary);
            c = L(lo, hi, (y - 90) / 110.0);
        }
        else if (y < 236) c = L(Parse(Plum.Secondary), (0xE2, 0xD8, 0xD8), (y - 200) / 36.0); // secondary text
        else c = L((0xE2, 0xD8, 0xD8), Parse(Plum.Text), Math.Min(1, (y - 236) / 19.0)); // titles
        return (na, B8(c.R), B8(c.G), B8(c.B));
    }

    /// <summary>The muted TEST equivalent of one of Muted's code-set dusk-blue colours (same alpha, same lightness role).</summary>
    public static (byte A, byte R, byte G, byte B) DuskToPlum(byte a, byte r, byte g, byte b)
    {
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        if (y > 120) return (a, r, g, b); // light colours (text, outlines) are not dusk surfaces
        // Muted's surfaces run from #0A0E18 (y≈13) to #2A334A (y≈50): plum deep → background → surface → border
        var deep = Parse(Plum.Deep); var bg = Parse(Plum.Background); var sf = Parse(Plum.Surface); var hi = Parse(Plum.Border);
        double t; (byte R, byte G, byte B) x, z;
        if (y <= 16) { x = deep; z = bg; t = y / 16.0; } else if (y <= 30) { x = bg; z = sf; t = (y - 16) / 14.0; } else { x = sf; z = hi; t = Math.Min(1, (y - 30) / 40.0); }
        static byte B8(double v) => (byte)Math.Round(Math.Clamp(v, 0, 255));
        return (a, B8(x.R + (z.R - x.R) * t), B8(x.G + (z.G - x.G) * t), B8(x.B + (z.B - x.B) * t));
    }

    // ---- Welcome screen ----

    public const string StartLibrary = "Library", StartContinue = "Continue", StartCollections = "Collections", StartLast = "Last";
    public static readonly IReadOnlyList<(string Value, string Label)> StartPages =
        [(StartLast, "Where I left off"), (StartLibrary, "Library"), (StartContinue, "Continue"), (StartCollections, "My Collections")];

    public static string StartPage(string? v) => StartPages.Any(p => p.Value == v) ? v! : StartLast;

    // ---- Colour helpers (sRGB, WCAG relative luminance) ----

    public static (byte R, byte G, byte B) Parse(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length == 8) h = h[2..];
        return (byte.Parse(h[..2], NumberStyles.HexNumber), byte.Parse(h[2..4], NumberStyles.HexNumber), byte.Parse(h[4..6], NumberStyles.HexNumber));
    }

    public static double Luminance((byte R, byte G, byte B) c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    public static double Contrast((byte R, byte G, byte B) a, (byte R, byte G, byte B) b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>The text colour on an accent fill: dark ink when it reads at 4.5:1 or better, otherwise white.</summary>
    public static (byte R, byte G, byte B) ReadableOnAccent((byte R, byte G, byte B) accent)
    {
        (byte, byte, byte) ink = (0x1A, 0x14, 0x12), white = (0xFF, 0xFF, 0xFF);
        return Contrast(accent, ink) >= 4.5 ? ink : white;
    }

    /// <summary>Lighter (k &gt; 1, toward white) or darker (k &lt; 1) version for hover / pressed states.</summary>
    public static (byte R, byte G, byte B) Shade((byte R, byte G, byte B) c, double k)
    {
        static byte S(byte v, double k) => (byte)Math.Clamp(Math.Round(k >= 1 ? v + (255 - v) * (k - 1) : v * k), 0, 255);
        return (S(c.R, k), S(c.G, k), S(c.B, k));
    }

    // ---- v1.80 Light / Dark ----

    /// <summary>v1.80 the colour mode chosen in the Menu drawer (Theme): Dark (every existing look) or Light.</summary>
    public const string ModeDark = "Dark", ModeLight = "Light";

    /// <summary>v1.80 Light is chosen ("" or anything unknown = Dark, so existing profiles keep their look).</summary>
    public static bool IsLight(string? colorMode) => string.Equals(colorMode, ModeLight, StringComparison.OrdinalIgnoreCase);

    /// <summary>The accent Light uses while the TV accent follows the theme: a deep navy (primary actions, underline, status values).</summary>
    public const string LightAccentHex = "#1E3A64";

    /// <summary>The Light palette (the day reference): pale cool surfaces, navy text.</summary>
    public static class Day
    {
        public const string Page = "#EEF2F7", Surface = "#FBFCFE", Raised = "#FFFFFF", Text = "#141D2E", Secondary = "#4A5468", Border = "#C9D1DE";
        /// <summary>Controller focus: a dark navy outline, visible over pale surfaces and (with its light halo) over dark pictures.</summary>
        public const string Focus = "#13203A";
        /// <summary>The vertical original title (crimson ink, as in the day reference).</summary>
        public const string Ink = "#9B2335";
    }

    /// <summary>
    /// A colour as Light shows it. Only near-neutral colours change (greys, the dark slate / plum / warm surfaces, off-white text,
    /// translucent white outlines); saturated colours (accents, danger red, OK green, badges) keep theirs, so their meaning stays.
    /// Dark surfaces and shading become pale cool surfaces (the darkest the deepest page tone, raised ones white), outlines and muted
    /// text a mid slate grey, light text a dark navy (the brightest the darkest). Alpha is kept: a translucent dark scrim becomes a
    /// translucent light veil. Pictures are never passed through this.
    /// </summary>
    public static (byte A, byte R, byte G, byte B) LightMap(byte a, byte r, byte g, byte b)
    {
        int mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
        double y = 0.299 * r + 0.587 * g + 0.114 * b;
        if (mx - mn >= 56 && y >= 36) return (a, r, g, b); // saturated: an accent or a semantic colour
        static byte B8(double v) => (byte)Math.Round(Math.Clamp(v, 0, 255));
        if (y < 100)
        {
            double l = 235 + 20 * Math.Clamp(y / 60.0, 0, 1); // the darkest → the page tone, raised (lighter) → white
            return (a, B8(l - 6), B8(l - 2), B8(l + 3));
        }
        if (y < 200)
        {
            double v = 70 + (200 - y) * 0.55; // outlines and secondary text: a mid slate grey (lighter original → darker here)
            return (a, B8(v - 4), B8(v), B8(v + 10));
        }
        double t = 22 + (255 - y) * 0.95; // text: navy, the brightest the darkest
        return (a, B8(t - 4), B8(t + 1), B8(t + 14));
    }

}
