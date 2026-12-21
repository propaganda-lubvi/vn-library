using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.69 "muted TEST": a TV Mode appearance preset (TV Settings › Appearance › Theme) beside Muted and OLED Black. It is Muted's
/// behaviour (underlined tabs, local gradients, wallpapers keep their colours) with a plum palette and redesigned screens:
/// <list type="bullet">
/// <item>Palette (<see cref="TvAppearance.Plum"/>): background #18151D, surfaces #24202B, text #F0E8E5, secondary #BFB3C1, accent #DCA0B3,
/// border #493D4B; every theme colour inside TV Mode goes through <see cref="TvAppearance.MutedTestMap"/>, Muted's code-set slate
/// surfaces through <see cref="Dusk"/>. Pictures (covers, wallpapers, screenshots) are never recoloured.</item>
/// <item>Focus: a bright warm-white 4 px ring (<see cref="PadNavigator.RingColor"/>).</item>
/// <item>Screens: Library home (V169Home), Library Details (V169Details), Discover start / results / details (V169Discover).</item>
/// </list>
/// The user's choice is <c>tvTheme = "muted TEST"</c>; Muted stays the default and nothing changes until the preset is chosen.
/// Older builds read the value as Muted.
/// </summary>
public partial class MainWindow
{
    private static Color Hex(string h) { var c = TvAppearance.Parse(h); return Color.FromRgb(c.R, c.G, c.B); }
    private static readonly Color PlumBg = Hex(TvAppearance.Plum.Background), PlumSurface = Hex(TvAppearance.Plum.Surface),
        PlumText = Hex(TvAppearance.Plum.Text), PlumSecondary = Hex(TvAppearance.Plum.Secondary), PlumAccent = Hex(TvAppearance.Plum.Accent),
        PlumBorder = Hex(TvAppearance.Plum.Border), PlumFocus = Hex(TvAppearance.Plum.Focus);

    private static SolidColorBrush Fz(Color c, byte a = 0xFF) { var b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)); b.Freeze(); return b; }

    /// <summary>muted TEST colours beyond the mapped theme keys (ApplyTvMuted, while the preset is chosen).</summary>
    private void MtPutExtras()
    {
        Put("BgBrush", PlumBg);
        Put("MtSurfaceBrush", PlumSurface);
        Put("MtBorderBrush", PlumBorder);
        Put("MtTextBrush", PlumText);
        Put("MtSecondaryBrush", PlumSecondary);
    }

    /// <summary>v1.70 the same keys under Muted (the redesigned layouts are shared): Muted's slate surface and outline, its own text.
    /// BgBrush is left as Muted always had it.</summary>
    private void MutedPutExtras()
    {
        Put("MtSurfaceBrush", Color.FromRgb(0x1B, 0x23, 0x35));
        Put("MtBorderBrush", Color.FromRgb(0x3A, 0x45, 0x5E));
        Put("MtTextBrush", Color.FromRgb(0xEE, 0xF1, 0xF6));
        Put("MtSecondaryBrush", Color.FromRgb(0xB4, 0xBD, 0xCC));
    }

    /// <summary>A hairline rule between the redesigned blocks (plum under muted TEST, slate under Muted).</summary>
    private Brush MtRuleBrush => Fz(LightChosen ? Hex(TvAppearance.Day.Border) : MtChosen ? PlumBorder : Color.FromRgb(0x3A, 0x45, 0x5E), LightChosen ? (byte)0xCC : (byte)0x66);

    /// <summary>The focus ring for the current preset (white 3 px everywhere else).</summary>
    private void ApplyMtRing()
    {
        bool mt = MtOn;
        PadNavigator.RingColor = LightOn ? Hex(TvAppearance.Day.Focus) : mt ? PlumFocus : Colors.White; // v1.80 Light: a navy ring
        PadNavigator.RingWidth = mt ? 4 : 3;
        V80PutRing();
        MtSyncDiscover();
    }

    /// <summary>The preset was switched to or from muted TEST: the redesigned screens re-lay out in place (selection and focus kept).</summary>
    private void MtThemeChanged()
    {
        ApplyMtRing();
        Log.Info($"Theme layouts: muted TEST palette {(MtChosen ? "on" : "off")}, redesigned screens {(MtLay || MutedChosen ? "on" : "off")}");
        MtRepaintSurfaces();
        MtRelayoutAll();
    }

    /// <summary>Every redesigned screen that is open re-applies its layout (filled in by the screen parts).</summary>
    partial void MtRelayoutScreens();

    private void MtRelayoutAll() => MtRelayoutScreens();
}
