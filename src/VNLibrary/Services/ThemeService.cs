using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;

namespace VNLibrary.Services;

/// <summary>
/// Recolours VN Library's own resources for "Follow novel artwork" (v1.6).
/// <para>
/// The themable keys are the warm palette brushes and the generated <c>T_*</c> tints in Themes/Theme.xaml (semantic
/// colours such as warnings, errors, destructive red, Steam blue and OK green are excluded). XAML refers to them with
/// <c>DynamicResource</c>. WPF freezes brushes that styles and templates pick up, so colours can't be animated in place:
/// instead each VN Library window has one merged theme dictionary (<see cref="Attach"/>), and a transition replaces it
/// with freshly interpolated brushes 25 times a second for <see cref="Fade"/> (one resource refresh per window per frame).
/// Gradients that need per-stop colours are registered with <see cref="TrackGradient"/>.
/// </para>
/// Only this process's windows change (including their DWM caption colour); Windows' colours and other apps don't.
/// </summary>
public static class ThemeService
{
    private sealed record Key(string Name, Argb Original);
    private sealed class GradientSlot
    {
        public required GradientBrush Brush;
        public required Argb[] Originals;
        public Argb[] From = [];
    }

    private static readonly List<Key> Keys = new();
    private static readonly List<(ResourceDictionary Dictionary, object Key, Argb Original)> AccentColors = new();
    private static readonly List<Window> Windows = new();
    private static readonly List<GradientSlot> Gradients = new();
    private static readonly HashSet<string> Semantic = new(StringComparer.Ordinal)
    {
        "DangerBrush", "WarnBrush", "OkBrush", "SteamBadgeBrush", "SteamBadgeText",
    };
    private const string ThemeTag = "VNLibrary.ThemeDictionary";

    /// <summary>What is on screen now (mid-transition: the interpolated colours), per key.</summary>
    private static readonly Dictionary<string, Argb> Shown = new(StringComparer.Ordinal);
    private static Dictionary<string, Argb> _from = new(StringComparer.Ordinal), _to = new(StringComparer.Ordinal);
    private static DispatcherTimer? _timer;
    private static DateTime _start;

    public static ThemePalette Current { get; private set; } = ThemePalette.Warm;
    /// <summary>v1.80 Light (Menu › Theme): every theme brush of the app's own windows also goes through <see cref="TvAppearance.LightMap"/>.</summary>
    public static bool Light { get; private set; }
    private static Argb Post(Argb c) { if (!Light) return c; var m = TvAppearance.LightMap(c.A, c.R, c.G, c.B); return new Argb(m.A, m.R, m.G, m.B); }

    /// <summary>A named key under Light: accents go deep enough for white text and for text on pale surfaces (hue kept); the text on an
    /// accent is white; everything else goes through the Light map.</summary>
    private static Argb Post(string name, Argb c)
    {
        if (!Light) return c;
        if (name.Contains("OnAccent", StringComparison.Ordinal)) return new Argb(c.A, 0xFF, 0xFF, 0xFF);
        if (name.Contains("Accent", StringComparison.Ordinal)) return DeepAccent(c);
        return Post(c);
    }

    private static Argb DeepAccent(Argb c)
    {
        double l = TvAppearance.Luminance((c.R, c.G, c.B));
        if (l <= 0.14) return c;
        double k = Math.Sqrt(0.14 / l);
        return new Argb(c.A, (byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
    }

    /// <summary>v1.80 Light on or off for the desktop windows: applied at once (no fade), the palette unchanged.</summary>
    public static void SetLight(bool on)
    {
        if (on == Light) return;
        Light = on;
        if (Keys.Count == 0) return;
        _timer?.Stop();
        _from = new Dictionary<string, Argb>(Shown, StringComparer.Ordinal);
        _to = Keys.ToDictionary(k => k.Name, k => Post(k.Name, ThemeColors.Map(k.Original, Current)), StringComparer.Ordinal);
        foreach (var g in Gradients) g.From = g.Brush.GradientStops.Select(s => ToArgb(s.Color)).ToArray();
        foreach (Window w in Application.Current.Windows) ApplyCaption(w);
        Step(1);
        Changed?.Invoke();
        Log.Info($"Theme: desktop windows {(on ? "Light" : "Dark")}");
    }
    public static event Action? Changed;
    public static TimeSpan Fade { get; } = TimeSpan.FromMilliseconds(420);

    /// <summary>Read the themable keys from the application's own dictionaries. Call once at startup.</summary>
    public static void Init(Application app)
    {
        Register(app.Resources);
        foreach (var k in Keys) Shown[k.Name] = Post(k.Name, k.Original);
        Log.Info($"Theme: {Keys.Count} themable brushes, {AccentColors.Count} accent colour keys");
    }

    private static void Register(ResourceDictionary d)
    {
        // WPF's own Fluent dictionaries (added by ThemeMode) are left alone: their semantic fills keep their colours.
        if (d.Source?.OriginalString.Contains("PresentationFramework.Fluent", StringComparison.OrdinalIgnoreCase) == true) return;
        foreach (var md in d.MergedDictionaries) Register(md);
        foreach (var key in d.Keys.Cast<object>().ToList())
        {
            if (key is not string name) continue;
            object? value;
            try { value = d[key]; } catch { continue; }
            if (value is SolidColorBrush b && !Semantic.Contains(name) && Keys.All(k => k.Name != name))
                Keys.Add(new Key(name, ToArgb(b.Color)));
            else if (value is Color c && name.StartsWith("SystemAccentColor", StringComparison.Ordinal))
                AccentColors.Add((d, key, ToArgb(c))); // Fluent controls read these with DynamicResource
        }
    }

    /// <summary>v1.38 every themable brush key with the colour it was designed with (for a scoped re-colouring such as OLED Black).</summary>
    public static IEnumerable<(string Name, byte A, byte R, byte G, byte B)> DesignColors() => Keys.Select(k => (k.Name, k.Original.A, k.Original.R, k.Original.G, k.Original.B));

    /// <summary>Give a VN Library window the theme dictionary (current colours) and keep its caption in step.</summary>
    public static void Attach(Window w)
    {
        if (Keys.Count == 0 || Windows.Contains(w)) return;
        w.Resources.MergedDictionaries.Insert(0, BuildDictionary());
        Windows.Add(w);
        w.Closed += (_, _) => Windows.Remove(w);
    }

    private static ResourceDictionary BuildDictionary()
    {
        var dict = new ResourceDictionary();
        foreach (var k in Keys)
        {
            var b = new SolidColorBrush(FromArgb(Shown[k.Name]));
            b.Freeze();
            dict[k.Name] = b;
        }
        // Fluent controls (check boxes, radio buttons, sliders) read the accent colour keys; at window level they win over
        // the Fluent dictionary, which otherwise follows the Windows accent.
        foreach (var (_, key, original) in AccentColors) dict[key] = FromArgb(ThemeColors.Map(original, Current));
        var accent = ThemeColors.Map(AccentColors.FirstOrDefault(c => Equals(c.Key, "SystemAccentColor")).Original, Current);
        foreach (var extra in new[] { "SystemAccentColorDark2", "SystemAccentColorDark3" })
            if (!dict.Contains(extra) && AccentColors.Count > 0) dict[extra] = FromArgb(Darken(accent, extra.EndsWith('2') ? 0.72 : 0.55));
        dict[ThemeTag] = true; // marks VN Library's theme dictionary
        return dict;
    }

    /// <summary>
    /// Recolour a gradient with the theme. Stops bound to a <c>T_*</c> tint (GradientStop Color="{Binding Color, Source=...}")
    /// or holding a plain colour take that colour as their warm original. The brush must belong to one window's elements
    /// (not a shared style), so it stays unfrozen.
    /// </summary>
    public static void TrackGradient(GradientBrush? g)
    {
        if (g is null || g.IsFrozen || Gradients.Any(x => ReferenceEquals(x.Brush, g))) return;
        var originals = new Argb[g.GradientStops.Count];
        for (int i = 0; i < originals.Length; i++)
        {
            var stop = g.GradientStops[i];
            var src = BindingOperations.GetBinding(stop, GradientStop.ColorProperty)?.Source as SolidColorBrush;
            originals[i] = ToArgb(src?.Color ?? stop.Color);
            BindingOperations.ClearBinding(stop, GradientStop.ColorProperty);
            stop.Color = FromArgb(Post(ThemeColors.Map(originals[i], Current)));
        }
        Gradients.Add(new GradientSlot { Brush = g, Originals = originals });
    }

    /// <summary>A window's current brush for a themable key.</summary>
    public static Brush BrushFor(FrameworkElement e, string key) => (Brush)e.FindResource(key);

    /// <summary>Recolour a warm-theme colour for the current palette (for colours computed in code).</summary>
    public static Color Map(Color warm) => FromArgb(Post(ThemeColors.Map(ToArgb(warm), Current)));

    /// <summary>
    /// Apply a palette to every open VN Library window. The transition starts from what is on screen, so a newer call
    /// (rapid selection) simply retargets it; nothing older can be applied afterwards.
    /// </summary>
    public static void Apply(ThemePalette palette, bool animate = true)
    {
        if (palette.NearlyEquals(Current) && palette.IsWarm == Current.IsWarm) return;
        Current = palette;
        _from = new Dictionary<string, Argb>(Shown, StringComparer.Ordinal);
        _to = Keys.ToDictionary(k => k.Name, k => Post(k.Name, ThemeColors.Map(k.Original, palette)), StringComparer.Ordinal);
        foreach (var g in Gradients) g.From = g.Brush.GradientStops.Select(s => ToArgb(s.Color)).ToArray();
        foreach (var (d, key, original) in AccentColors)
        {
            try { d[key] = FromArgb(ThemeColors.Map(original, palette)); }
            catch (Exception ex) { Log.Warn($"Theme: couldn't set {key}: {ex.Message}"); }
        }
        foreach (Window w in Application.Current.Windows) ApplyCaption(w);
        if (!animate) { _timer?.Stop(); Step(1); }
        else
        {
            _start = DateTime.UtcNow;
            _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
            _timer.Start();
            Tick();
        }
        Changed?.Invoke();
    }

    private static void Tick()
    {
        double t = Math.Clamp((DateTime.UtcNow - _start).TotalMilliseconds / Fade.TotalMilliseconds, 0, 1);
        Step(t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2); // cubic ease in-out
        if (t >= 1) _timer?.Stop();
    }

    private static void Step(double e)
    {
        foreach (var k in Keys) Shown[k.Name] = Lerp(_from.GetValueOrDefault(k.Name, k.Original), _to.GetValueOrDefault(k.Name, k.Original), e);
        foreach (var w in Windows)
        {
            var merged = w.Resources.MergedDictionaries;
            int i = -1;
            for (int j = 0; j < merged.Count; j++) if (merged[j].Contains(ThemeTag)) { i = j; break; }
            if (i >= 0) merged[i] = BuildDictionary(); else merged.Insert(0, BuildDictionary());
        }
        foreach (var g in Gradients)
            for (int i = 0; i < g.Originals.Length && i < g.Brush.GradientStops.Count; i++)
            {
                var to = Post(ThemeColors.Map(g.Originals[i], Current));
                var from = i < g.From.Length ? g.From[i] : to;
                g.Brush.GradientStops[i].Color = FromArgb(Lerp(from, to, e));
            }
    }

    private static Argb Darken(Argb c, double k) => new(c.A, (byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));

    private static Argb Lerp(Argb a, Argb b, double t)
    {
        static byte L(byte x, byte y, double t) => (byte)Math.Clamp(Math.Round(x + (y - x) * t), 0, 255);
        return new Argb(L(a.A, b.A, t), L(a.R, b.R, t), L(a.G, b.G, t), L(a.B, b.B, t));
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    /// <summary>Title bar of this app's own windows follows the theme (no effect on other windows).</summary>
    public static void ApplyCaption(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == 0) return;
        var c = Map(Color.FromRgb(0x0E, 0x10, 0x14));
        int caption = c.R | (c.G << 8) | (c.B << 16);
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR
    }

    private static Argb ToArgb(Color c) => new(c.A, c.R, c.G, c.B);
    private static Color FromArgb(Argb a) => Color.FromArgb(a.A, a.R, a.G, a.B);
}
