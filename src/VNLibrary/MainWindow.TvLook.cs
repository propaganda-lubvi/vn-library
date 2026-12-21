using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.26 TV Mode personalization (Settings › Controller &amp; games › TV Mode): an accent colour for TV Mode, the background
/// (the selected game's artwork, a fixed local image, or a subdued theme background; a missing image falls back to the theme),
/// and an optional welcome screen (a local image or the built-in one) where A or Start opens the chosen page.
/// Text and focus stay readable over any picture: the same dim, side and bottom shades as the artwork always had.
/// </summary>
public partial class MainWindow
{
    // ---------- Accent ----------

    /// <summary>Accent-coloured keys of the theme (and their tints) that TV Mode overrides with the chosen accent.</summary>
    private static readonly string[] AccentTintKeys = ["T_1FF2A488", "T_26F2A488", "T_2EF2A488", "T_33F2A488", "T_40F2A488", "T_99F2A488"];

    public void ApplyTvAccent()
    {
        var accent = TvAppearance.AccentOf(S.Settings.TvAccent);
        var res = TvRoot.Resources;
        string[] keys = ["AccentBrush", "AccentHoverBrush", "AccentPressedBrush", "OnAccentBrush", "AccentSoftBrush", "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", .. AccentTintKeys];
        foreach (var k in keys) res.Remove(k);
        _osk?.Resources.Clear();
        // v1.38 OLED Black: while the accent follows the theme it is near-white (white focus and primary actions)
        string? hex = accent.Hex ?? (LightChosen && _tv ? TvAppearance.LightAccentHex : S.Settings.TvOledBlack && _tv ? TvAppearance.OledAccentHex : MtChosen && _tv ? TvAppearance.Plum.Accent : MutedChosen && _tv ? TvAppearance.MutedAccentHex : null); // v1.80 Light: navy // v1.61 Muted: dusk blue; v1.69 muted TEST: dusty rose
        if (hex is null) { Log.Info("TV accent: follows the theme"); return; }
        var c = TvAppearance.Parse(hex);
        Color C((byte R, byte G, byte B) x, byte a = 0xFF) => Color.FromArgb(a, x.R, x.G, x.B);
        var on = TvAppearance.ReadableOnAccent(c);
        void Put(ResourceDictionary d)
        {
            d["AccentBrush"] = new SolidColorBrush(C(c));
            d["AccentHoverBrush"] = new SolidColorBrush(C(TvAppearance.Shade(c, 1.25)));
            d["AccentPressedBrush"] = new SolidColorBrush(C(TvAppearance.Shade(c, 0.85)));
            d["OnAccentBrush"] = new SolidColorBrush(C(on));
            d["AccentSoftBrush"] = new SolidColorBrush(C(c, 0x26));
            d["AccentFillColorDefaultBrush"] = new SolidColorBrush(C(c));
            d["AccentFillColorSecondaryBrush"] = new SolidColorBrush(C(c, 0xE6));
            d["AccentFillColorTertiaryBrush"] = new SolidColorBrush(C(c, 0xCC));
            foreach (var k in AccentTintKeys) d[k] = new SolidColorBrush(C(c, Convert.ToByte(k.Substring(2, 2), 16)));
        }
        Put(res);
        if (_osk is not null) Put(_osk.Resources);
        Log.Info($"TV accent: {accent.Name} {hex} (text on it {(on.R < 128 ? "dark" : "white")}, contrast {TvAppearance.Contrast(c, on):0.0}:1)");
    }

    // ---------- Background ----------

    /// <summary>What fills TV Mode's background right now (a missing fixed image falls back to the theme background).</summary>
    private string TvBackgroundMode => TvAppearance.EffectiveBackground(S.Settings.TvBackground, S.Settings.TvBackgroundImage, File.Exists);

    private string? _tvFixedPath;
    private BitmapSource? _tvFixedBmp;
    private (Color, Color, Color) _tvFixedColors;

    /// <summary>
    /// Fixed image or theme background instead of the game's artwork. Returns false when the artwork should be shown as usual.
    /// </summary>
    private bool ApplyTvBackgroundOverride(int version)
    {
        if (S.Settings.TvOledBlack)
        {
            // v1.38 OLED Black: true black, no artwork, no gradient, no scrim
            TvArtGradient.Background = Brushes.Black;
            _tvArtShownKey = null; // v1.74.1
            TvArtA.Source = TvArtB.Source = null;
            TvArtA.Opacity = TvArtB.Opacity = 0;
            ApplyTvDim(); // v1.53 OLED Black: never dimmed (nothing to dim)
            SetTvContrastTint(null);
            return true;
        }
        string mode = TvBackgroundMode;
        ApplyTvDim(); // v1.53 the same single layer for every background mode
        if (mode == TvAppearance.BackgroundArtwork) return false;
        _tvArtShownKey = null; // v1.74.1 a fixed image or the theme (no title picture)
        if (S.Settings.TvBackground == TvAppearance.BackgroundImage && mode == TvAppearance.BackgroundTheme && _tvMissingLogged != S.Settings.TvBackgroundImage)
        {
            _tvMissingLogged = S.Settings.TvBackgroundImage;
            Log.Warn($"TV background image not found ({S.Settings.TvBackgroundImage}); using the theme background");
        }
        if (mode == TvAppearance.BackgroundTheme)
        {
            // Subdued: the theme's own dark colours, a faint lift on the left where the titles are.
            TvArtGradient.Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(ThemeService.Map(Color.FromRgb(0x2A, 0x1D, 0x21)), 0), new(ThemeService.Map(Color.FromRgb(0x17, 0x11, 0x13)), 0.55), new(ThemeService.Map(Color.FromRgb(0x10, 0x0C, 0x0E)), 1),
            }, 20);
            TvArtA.Source = TvArtB.Source = null;
            TvArtA.Opacity = TvArtB.Opacity = 0;
            SetTvContrastTint(null);
            return true;
        }
        var path = S.Settings.TvBackgroundImage!;
        if (_tvFixedPath == path && _tvFixedBmp is not null) { ShowFixed(); return true; }
        double w = Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi());
        Task.Run(() => (Bmp: Art.Load(path, (int)Math.Min(3840, w)), Colors: Palette(path), Lum: AverageLuminance(path))).ContinueWith(t =>
        {
            if (t.IsFaulted || version != _tvArtVersion || !_tv) return;
            if (t.Result.Bmp is null) { Log.Warn($"TV background image unreadable: {path}; using the theme background"); S.Settings.TvBackground = TvAppearance.BackgroundTheme; UpdateTvArt(); return; }
            _tvFixedPath = path; _tvFixedBmp = t.Result.Bmp; _tvFixedColors = t.Result.Colors; _tvFixedLum = t.Result.Lum;
            ShowFixed();
            Log.Info($"TV background: fixed image {Path.GetFileName(path)} {_tvFixedBmp.PixelWidth}x{_tvFixedBmp.PixelHeight}, brightness {_tvFixedLum:0.00}{(_tvFixedLum > 0.35 ? " (stronger dim)" : "")}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;

        void ShowFixed()
        {
            var (l, m, r) = _tvFixedColors;
            // A bright picture gets a stronger dim, so muted text and focus rings keep their contrast (game artwork is unchanged).
            ApplyTvDim(); // v1.53 a bright fixed image no longer gets its own stronger dim (Dim wallpapers decides)
            SetTvContrastTint(m);
            static Color D(Color c) => Color.FromRgb((byte)(c.R * 0.55), (byte)(c.G * 0.55), (byte)(c.B * 0.55));
            TvArtGradient.Background = new LinearGradientBrush(new GradientStopCollection { new(D(l), 0), new(D(m), 0.55), new(D(r), 1) }, 0);
            MtSceneFit(TvArtA, null, null, false); // v1.69
            TvArtA.Source = _tvFixedBmp; TvArtA.Framing = null; TvArtA.Opacity = 1;
            TvArtB.Source = null; TvArtB.Opacity = 0;
            _tvArtFrontA = true;
        }
    }
    private string? _tvMissingLogged;
    private double _tvFixedLum;

    /// <summary>Average relative luminance (0 dark … 1 white) of a picture, sampled small.</summary>
    private static double AverageLuminance(string path)
    {
        if (Art.Load(path, 32) is not { } small) return 0;
        var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        double sum = 0;
        for (int i = 0; i < px.Length; i += 4) sum += TvAppearance.Luminance((px[i + 2], px[i + 1], px[i]));
        return sum / (w * h);
    }

    /// <summary>Settings changed the TV look: accent, background (and the welcome screen applies next time TV Mode starts).</summary>
    public void ApplyTvLook()
    {
        ApplyTvAccent();
        ApplyTvOled(); // v1.38
        ApplyTvMuted(); // v1.61
        _tvFixedPath = null; _tvFixedBmp = null;
        if (_tv) UpdateTvArt();
    }

    // ---------- Last page ----------

    private void RememberTvPage(LibraryPage page) => RememberTvPage(page.ToString());

    /// <summary>v1.27 also "Collections" and "Discover" (older builds read those as unknown and start as usual).</summary>
    private void RememberTvPage(string v)
    {
        // v1.29: nothing is remembered while TV Mode is still starting (its default page would overwrite "Where I left off"
        // before the welcome screen had read it).
        if (_tvStarting || _shelfSwitching) return;
        if (GamesActive) { if (S.Settings.GameTvLastPage == v) return; S.Settings.GameTvLastPage = v; } // v1.45 each shelf its own
        else { if (S.Settings.TvLastPage == v) return; S.Settings.TvLastPage = v; }
        _tvPageSave ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); S.SaveSettings(); }, Dispatcher);
        _tvPageSave.Stop(); _tvPageSave.Start(); // saved shortly after, not on every quick tab change
    }
    private DispatcherTimer? _tvPageSave;

    // ---------- Welcome screen ----------

    private Grid? _welcome;
    private bool TvWelcomeOpen => _welcome is { Visibility: Visibility.Visible };

    /// <summary>Shown when TV Mode starts (if turned on). Nothing behind it has focus until A / Start.</summary>
    private void ShowTvWelcome()
    {
        _welcome ??= BuildWelcome();
        var (bg, imageOk) = WelcomeBackground();
        ((Border)_welcome.Children[0]).Background = bg;
        if (_welcome.Children[2] is FrameworkElement content) content.LayoutTransform = new ScaleTransform(TvScale.ScaleX, TvScale.ScaleY);
        _welcomeTarget!.Text = $"Opens {TvAppearance.StartPages.First(p => p.Value == TvAppearance.StartPage(S.Settings.TvWelcomeStart)).Label}";
        _welcomeGreeting!.Text = DateTime.Now.Hour switch { < 5 => "Good night", < 12 => "Good morning", < 18 => "Good afternoon", _ => "Good evening" };
        _welcome.Visibility = Visibility.Visible;
        _welcome.Opacity = 1;
        if (Animate) PanelEntrance((FrameworkElement)_welcome.Children[2], 260, 18);
        PadNavigator.SetFocus(_welcomeStart!);
        QueueTvHints();
        Log.Info($"TV welcome screen shown ({(imageOk ? "local image" : S.Settings.TvWelcomeImage is { Length: > 0 } ? "image missing: built-in" : "built-in")}); A / Start opens {TvAppearance.StartPage(S.Settings.TvWelcomeStart)}");
    }

    private TextBlock? _welcomeTarget, _welcomeGreeting;
    private Button? _welcomeStart;

    private Grid BuildWelcome()
    {
        var g = new Grid { Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(g, "TV welcome screen");
        g.Children.Add(new Border());
        g.Children.Add(new Border
        {
            Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0x20, 0x08, 0x05, 0x06), 0), new(Color.FromArgb(0x90, 0x08, 0x05, 0x06), 0.6), new(Color.FromArgb(0xE0, 0x08, 0x05, 0x06), 1),
            }, 90),
        });
        _welcomeGreeting = new TextBlock { FontSize = 30, Foreground = (Brush)FindResource("T_FFEADFD9"), HorizontalAlignment = HorizontalAlignment.Center };
        _welcomeTarget = new TextBlock { FontSize = 22, Foreground = (Brush)FindResource("T_FFEADFD9"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        _welcomeStart = new Button
        {
            Style = (Style)FindResource("TvAccentButton"), Height = 72, Padding = new Thickness(40, 0, 40, 0), Margin = new Thickness(0, 46, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 28,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { PadGlyph("A", 1.1), new TextBlock { Text = "  Start", VerticalAlignment = VerticalAlignment.Center } } },
        };
        System.Windows.Automation.AutomationProperties.SetName(_welcomeStart, "Start");
        _welcomeStart.Click += (_, _) => LeaveTvWelcome("A");
        var content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Image { Source = LargestIconFrame(), Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 22) },
                new TextBlock { Text = "VN Library", FontFamily = (FontFamily)FindResource("SerifDisplayFont"), FontStyle = FontStyles.Italic, FontWeight = FontWeights.SemiBold, FontSize = 96,
                    Foreground = (Brush)FindResource("T_FFF8F1EC"), HorizontalAlignment = HorizontalAlignment.Center, Effect = (System.Windows.Media.Effects.Effect)FindResource("TitleShadow") },
                _welcomeGreeting, _welcomeStart, _welcomeTarget,
            },
        };
        g.Children.Add(content);
        g.MouseLeftButtonUp += (_, _) => LeaveTvWelcome("click");
        Panel.SetZIndex(g, 150);
        Grid.SetRowSpan(g, 3);
        TvRoot.Children.Add(g);
        return g;
    }

    /// <summary>The app icon's largest frame (the .ico also holds small ones, which would look blurry at couch size).</summary>
    private static BitmapSource LargestIconFrame()
    {
        var dec = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return dec.Frames.OrderByDescending(f => f.PixelWidth).First();
    }

    /// <summary>The welcome background: the chosen local image, or the built-in one (theme colours with a soft accent glow).</summary>
    private (Brush Brush, bool ImageOk) WelcomeBackground()
    {
        if (S.Settings.TvWelcomeImage is { Length: > 0 } p && File.Exists(p) && Art.Load(p, 2560) is { } bmp)
            return (new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }, true);
        var accent = (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0xF2, 0xA4, 0x88);
        var glow = new RadialGradientBrush(Color.FromArgb(0x55, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B)) { Center = new Point(0.5, 0.42), GradientOrigin = new Point(0.5, 0.42), RadiusX = 0.55, RadiusY = 0.7 };
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(new LinearGradientBrush(ThemeService.Map(Color.FromRgb(0x24, 0x19, 0x1D)), ThemeService.Map(Color.FromRgb(0x0E, 0x0A, 0x0C)), 90), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        dg.Children.Add(new GeometryDrawing(glow, null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        return (new DrawingBrush(dg) { Stretch = Stretch.Fill }, false);
    }

    private void LeaveTvWelcome(string how)
    {
        if (!TvWelcomeOpen) return;
        _welcome!.Visibility = Visibility.Collapsed;
        _tvStarting = false;
        Cue(UiCue.Confirm, $"welcome: {how}"); // v1.28
        string start = TvAppearance.StartPage(S.Settings.TvWelcomeStart);
        Log.Info($"TV welcome: {how} → {start}");
        switch (start)
        {
            case TvAppearance.StartLibrary: ShowTvPage(LibraryPage.Library); FocusTvGame(null, "cover"); break;
            case TvAppearance.StartContinue: ShowTvPage(LibraryPage.Continue); FocusTvGame(null, _tvRecent.Count > 0 ? "play" : "qposter"); break;
            case TvAppearance.StartCollections: ShowTvPage(LibraryPage.Library); OpenTvCollectionsPage(_vm.ActiveCollectionId, "welcome screen"); break;
            default:
                if (S.Settings.TvLastPage == "Discover") { GoTvTab(TvTab.Discover, "welcome: where I left off"); break; }      // v1.27 tabs
                if (S.Settings.TvLastPage == "Collections") { GoTvTab(TvTab.Collections, "welcome: where I left off"); break; }
                if (Enum.TryParse<LibraryPage>(S.Settings.TvLastPage, out var last))
                {
                    ShowTvPage(last);
                    FocusTvGame(_vm.Selected, last switch { LibraryPage.Continue => "play", LibraryPage.WantToRead => "wcover", _ => "cover" });
                }
                else OpenTvStart(skipWelcome: true);
                break;
        }
        QueueTvHints();
    }

    /// <summary>The welcome screen takes every press: A / Start (≡) / B open the chosen page; the rest do nothing.</summary>
    private bool HandleWelcomePad(NavCommand cmd)
    {
        if (!TvWelcomeOpen) return false;
        if (cmd is NavCommand.Accept or NavCommand.Window or NavCommand.Back) LeaveTvWelcome(cmd switch { NavCommand.Accept => "A", NavCommand.Window => "Start", _ => "B" });
        return true;
    }

    private bool WelcomeKey(KeyEventArgs e)
    {
        if (!TvWelcomeOpen) return false;
        if (e.Key is Key.Enter or Key.Space or Key.Escape) LeaveTvWelcome(e.Key.ToString());
        e.Handled = true;
        return true;
    }
}
