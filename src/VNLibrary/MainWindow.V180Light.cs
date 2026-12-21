using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.80 Light / Dark (Menu › Theme). Dark is every existing look (Muted, OLED Black, muted TEST, the desktop themes) and the default;
/// Light is the day reference: pale cool surfaces, navy text, a navy focus ring and primary actions, and light shading where text sits
/// over a wallpaper. Light builds on the Muted layouts (one set of layouts, two palettes).
/// <list type="bullet">
/// <item>Theme colours: every design colour goes through <see cref="TvAppearance.LightMap"/> where Muted's map runs (TV Mode), and
/// <see cref="ThemeService"/> post-maps the desktop windows' theme brushes the same way.</item>
/// <item>Colours set in code or literally in XAML (surfaces, shading gradients, text shadows): a scoped recolouring maps each element's
/// own (local) brushes when it is loaded, and again after input while Light is on; switching back to Dark restores the exact original
/// brush of every element it changed. Saturated colours (accents, danger, OK, badges) and pictures are never changed; text on a
/// saturated fill keeps its colour.</item>
/// <item>Switching applies in place: nothing is rebuilt, so the page, selection, wallpaper framing and focus stay.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>Light is chosen (Menu › Theme). Existing profiles and fresh ones are Dark.</summary>
    private bool LightChosen => TvAppearance.IsLight(S.Settings.ColorMode);
    private bool LightOn => _tv && LightChosen;

    private static Color LightC(Color c) { var m = TvAppearance.LightMap(c.A, c.R, c.G, c.B); return Color.FromArgb(m.A, m.R, m.G, m.B); }

    // ===================================================================================================================== choice

    private void ChooseColorMode(bool light, string how)
    {
        if (light == LightChosen) return;
        bool wasLay = MutedChosen, wasMt = MtChosen;
        var focus = PadNavigator.FocusOf(this) as FrameworkElement;
        S.Settings.ColorMode = light ? TvAppearance.ModeLight : TvAppearance.ModeDark;
        S.SaveSettings();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        V80ApplyColorMode();
        if (_tv)
        {
            ApplyTvLook();
            if (wasLay != MutedChosen || wasMt != MtChosen) MtThemeChanged(); // OLED Black / muted TEST under Dark: the layouts switch in place
        }
        foreach (var d in _v8Drawers.Values) V80StyleDrawer(d);
        V80LightWalkAll(light ? "switched to Light" : "switched to Dark");
        if (focus is { IsVisible: true } && !ReferenceEquals(PadNavigator.FocusOf(this), focus)) PadNavigator.SetFocus(focus);
        Log.Info($"v1.80 Theme → {(light ? "Light" : "Dark")} ({how}) in {sw.ElapsedMilliseconds} ms; focus {PadNavigator.DescribeFocus(this)}");
    }

    /// <summary>Everything outside TV Mode's resources that follows the mode: desktop theme brushes, the window caption, the walk hook.</summary>
    private void V80ApplyColorMode()
    {
        V80HookLoaded();
        ThemeService.SetLight(LightChosen);
        if (LightChosen) Dispatcher.BeginInvoke(() => V80LightWalkAll("start"), DispatcherPriority.Loaded);
    }

    /// <summary>Light's own values for the shared layouts' code-set keys (Muted's slate values in Dark).</summary>
    private void V80PutLightExtras()
    {
        Put("MtSurfaceBrush", Hex(TvAppearance.Day.Surface));
        Put("MtBorderBrush", Hex(TvAppearance.Day.Border));
        Put("MtTextBrush", Hex(TvAppearance.Day.Text));
        Put("MtSecondaryBrush", Hex(TvAppearance.Day.Secondary));
        // the dialog card: near-opaque white (Dark: 94 % slate)
        Put("T_F51D1518", Color.FromArgb(0xF5, 0xFB, 0xFC, 0xFE));
    }

    /// <summary>The focus ring of every TV control and the open tab's text: navy under Light, white otherwise.</summary>
    private void V80PutRing()
    {
        if (LightOn)
        {
            TvRoot.Resources["TvRingBrush"] = V80Fz(Hex(TvAppearance.Day.Focus));
            TvRoot.Resources["TvTabActiveText"] = V80Fz(Hex(TvAppearance.Day.Text));
        }
        else { TvRoot.Resources.Remove("TvRingBrush"); TvRoot.Resources.Remove("TvTabActiveText"); }
    }

    // ===================================================================================================================== Menu › Theme

    private Button? _v80MenuTheme;

    /// <summary>Menu drawer row: Theme ‹ Dark | Light › (Left / Right or A change it; the drawer stays open on the row).</summary>
    private void V80AddThemeRow(V8Drawer d)
    {
        _v80MenuTheme = V8AddRow(d, false, "mode", "", "Mode", value: () => LightChosen ? "Light" : "Dark", step: _ => ChooseColorMode(!LightChosen, "Menu › Mode")); // v1.81 Mode (Dark / Light); Theme (the presets) is added above it
        // after Library (the shelf switch): both are appearance choices of the launcher
        if (_v8MenuLibrary is not null && d.Top.Children.Contains(_v80MenuTheme))
        {
            d.Top.Children.Remove(_v80MenuTheme);
            d.Top.Children.Insert(d.Top.Children.IndexOf(_v8MenuLibrary) + 1, _v80MenuTheme);
            d.Rows.Remove(_v80MenuTheme); d.Rows.Insert(d.Rows.IndexOf(_v8MenuLibrary) + 1, _v80MenuTheme);
        }
        V81AddPresetRow(d); // v1.81 Theme above Mode
    }

    /// <summary>The drawer's own fixed colours (panel, rows, scrim) for the current mode.</summary>
    private void V80StyleDrawer(V8Drawer d)
    {
        bool light = LightChosen;
        d.Panel.Background = light ? V80Fz(Hex(TvAppearance.Day.Surface)) : V8PanelBrush;
        if (d.Root.Children.OfType<Border>().FirstOrDefault() is { } scrim) scrim.Background = light ? V80Fz(Color.FromArgb(0x8C, 0xE4, 0xE9, 0xF1)) : V8Scrim;
        foreach (var r in d.Rows) r.Background = light ? V80Fz(Hex(TvAppearance.Day.Page)) : V8RowBrush;
    }

    private static SolidColorBrush V80Fz(Color c) { var b = new SolidColorBrush(c); b.Freeze(); V80Aware.AddOrUpdate(b, true); return b; }

    /// <summary>Brushes made for the current mode by theme-aware code: the recolouring never maps them again.</summary>
    private static readonly ConditionalWeakTable<Brush, object> V80Aware = new();

    /// <summary>
    /// A colour that is already a Light-map output (pale surface, slate grey or navy text, each with its own fixed cool tint): code that
    /// builds its colours through <see cref="Dusk"/> under Light made it, and mapping it again would turn a pale surface into navy.
    /// </summary>
    private static bool V80IsLightTone(Color c)
    {
        int dg = c.G - c.R, db = c.B - c.G;
        return (dg == 4 && (db == 5 || c.B == 255 && db is >= 0 and < 5)) || (dg == 4 && db == 10) || (dg == 5 && db == 13);
    }

    // ===================================================================================================================== recolouring

    private sealed class V80Orig { public readonly Dictionary<DependencyProperty, (object Orig, object Mapped)> Props = new(); }
    private readonly ConditionalWeakTable<DependencyObject, V80Orig> _v80Orig = new();
    private bool _v80Hooked, _v80WalkQueued;
    private int _v80Mapped, _v80Walks;
    private double _v80WalkMs;

    /// <summary>Background, Foreground and BorderBrush are each one property shared by Border, Panel, Control and TextBlock (AddOwner).</summary>
    private static readonly DependencyProperty[] V80BrushProps =
        new[] { Panel.BackgroundProperty, Border.BackgroundProperty, Control.BackgroundProperty, TextBlock.BackgroundProperty, TextElement.ForegroundProperty, Control.ForegroundProperty,
                TextBlock.ForegroundProperty, Border.BorderBrushProperty, Control.BorderBrushProperty, Shape.FillProperty, Shape.StrokeProperty }.Distinct().ToArray();

    /// <summary>Every element that enters a window while Light is on gets its own brushes mapped (one class handler for the app).</summary>
    private void V80HookLoaded()
    {
        if (_v80Hooked) return;
        _v80Hooked = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is FrameworkElement fe && TvAppearance.IsLight(S.Settings.ColorMode)) V80MapElement(fe, true);
        }));
        // colours set in code after an element was loaded (a chosen chip, a focused row's fill): mapped after each focus change / click
        EventManager.RegisterClassHandler(typeof(UIElement), System.Windows.Input.Keyboard.GotKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, _) => V80QueueLightWalk()), true);
        PreviewMouseUp += (_, _) => V80QueueLightWalk();
    }

    /// <summary>After input (or a page change) while Light is on: colours set in code since the elements were loaded are mapped too.</summary>
    private void V80QueueLightWalk()
    {
        if (!LightChosen || _v80WalkQueued) return;
        _v80WalkQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _v80WalkQueued = false;
            if (!LightChosen) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            V80Walk(_tv ? TvRoot : this, true);
            foreach (Window w in OwnedWindows) V80Walk(w, true);
            _v80WalkMs = Math.Max(_v80WalkMs, sw.Elapsed.TotalMilliseconds); _v80Walks++;
        }, DispatcherPriority.ContextIdle);
    }

    private void V80LightWalkAll(string why)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int before = _v80Mapped;
        foreach (Window w in Application.Current.Windows) V80Walk(w, LightChosen);
        Log.Info($"v1.80 Light recolouring ({why}): {(LightChosen ? $"{_v80Mapped - before} brush(es) mapped" : "originals restored")} in {sw.ElapsedMilliseconds} ms");
    }

    private void V80Walk(DependencyObject root, bool light)
    {
        if (root is FrameworkElement fe)
        {
            if (light) { if (fe.Visibility == Visibility.Collapsed) return; V80MapElement(fe, false); }
            else V80Restore(fe);
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) V80Walk(VisualTreeHelper.GetChild(root, i), light);
    }

    /// <summary>Map this element's own brushes (and a dark text shadow) once; values that came from resources, bindings or styles are
    /// left alone (the resource maps carry them).</summary>
    private void V80MapElement(FrameworkElement fe, bool loading)
    {
        if (fe is Image || fe is MediaElement || V80Keep(fe)) return;
        var rec = _v80Orig.GetValue(fe, _ => new V80Orig());
        foreach (var dp in V80BrushProps)
        {
            var local = fe.ReadLocalValue(dp);
            if (local == DependencyProperty.UnsetValue || local is not Brush brush) continue;
            if (rec.Props.TryGetValue(dp, out var had) && ReferenceEquals(had.Mapped, brush)) continue; // already ours
            bool fg = dp.Name == "Foreground";
            if (fg && V80OnSaturatedFill(fe)) continue;
            var mapped = V80MapBrush(brush);
            if (mapped is null) continue;
            rec.Props[dp] = (brush, mapped);
            fe.SetValue(dp, mapped);
            _v80Mapped++;
        }
        if (fe.ReadLocalValue(EffectProperty) is DropShadowEffect ds && (fe is TextBlock || fe is Panel { Background: null } || fe is ContentPresenter))
        {
            if (!(rec.Props.TryGetValue(EffectProperty, out var had) && ReferenceEquals(had.Mapped, ds)))
            {
                double y = 0.299 * ds.Color.R + 0.587 * ds.Color.G + 0.114 * ds.Color.B;
                if (y < 100)
                {
                    var nd = new DropShadowEffect { Color = Color.FromRgb(0xF4, 0xF7, 0xFB), BlurRadius = ds.BlurRadius, ShadowDepth = 0, Direction = ds.Direction, Opacity = Math.Min(0.9, ds.Opacity), RenderingBias = ds.RenderingBias };
                    nd.Freeze();
                    rec.Props[EffectProperty] = (ds, nd);
                    fe.Effect = nd;
                }
            }
        }
    }

    /// <summary>Surfaces that stay dark in Light: the picture viewers and the trailer player (pictures read best on black).</summary>
    private static bool V80Keep(FrameworkElement fe) => fe.Tag is "v80keep";

    private void V80Restore(FrameworkElement fe)
    {
        if (!_v80Orig.TryGetValue(fe, out var rec)) return;
        foreach (var (dp, (orig, mapped)) in rec.Props.ToList())
        {
            if (ReferenceEquals(fe.ReadLocalValue(dp), mapped)) fe.SetValue(dp, orig);
            rec.Props.Remove(dp);
        }
    }

    /// <summary>Text on a saturated, mostly opaque fill (a glyph badge, an accent chip) keeps its colour.</summary>
    private static bool V80OnSaturatedFill(FrameworkElement fe)
    {
        DependencyObject? d = fe;
        for (int i = 0; i < 4 && d is not null; i++)
        {
            Brush? bg = d switch { Border b => b.Background, Panel p => p.Background, Control c => c.Background, _ => null };
            if (bg is SolidColorBrush sb && sb.Color.A > 0x80)
            {
                var c = sb.Color;
                return Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) >= 56;
            }
            d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private static Brush? V80MapBrush(Brush b)
    {
        if (b.HasAnimatedProperties || V80Aware.TryGetValue(b, out _)) return null;
        switch (b)
        {
            case SolidColorBrush s:
            {
                if (V80IsLightTone(s.Color)) return null;
                var c = LightC(s.Color);
                if (c == s.Color) return null;
                var n = new SolidColorBrush(c) { Opacity = s.Opacity }; n.Freeze(); return n;
            }
            case GradientBrush g:
            {
                bool any = false;
                var n = g.Clone();
                if (n.GradientStops.All(st => st.Color.A == 0 || V80IsLightTone(st.Color))) return null;
                foreach (var st in n.GradientStops) { if (V80IsLightTone(st.Color)) continue; var c = LightC(st.Color); if (c != st.Color) { st.Color = c; any = true; } }
                if (!any) return null;
                if (n.CanFreeze) n.Freeze();
                return n;
            }
            default: return null;
        }
    }

    // ===================================================================================================================== debug

    private string DescribeV80Light()
    {
        var fg = TvRoot.TryFindResource("T_FFF8F1EC") as SolidColorBrush; var bg = TvRoot.TryFindResource("MtSurfaceBrush") as SolidColorBrush;
        return $"mode {(LightChosen ? "Light" : "Dark")}, tv {_tv}, muted {MutedOn}, title text {fg?.Color}, surface {bg?.Color}, accent {(TvRoot.TryFindResource("AccentBrush") as SolidColorBrush)?.Color}, ring {PadNavigator.RingColor}, " +
               $"mapped {_v80Mapped}, walks {_v80Walks} (longest {_v80WalkMs:0.0} ms), desktop light {ThemeService.Light}; menu row {(_v80MenuTheme is null ? "-" : AutomationProperties.GetName(_v80MenuTheme))}";
    }
}
