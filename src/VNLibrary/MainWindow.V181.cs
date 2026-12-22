using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.81 shared TV Details and the Menu drawer:
/// <list type="bullet">
/// <item>Back from Details: the "LB · Title N of M · RB" bar sat directly on the Details grid, outside the text column and gallery that the
/// close animation fades, so it stayed fully drawn over the returning Library until the backdrop's fade ended and Details collapsed.
/// It is collapsed when the close starts (every route: B, a click on the crumb, a page switch), and shown again on the next open.</item>
/// <item>Platform line: one plain line under the title ("Steam · Last played today", "On this PC · Last played yesterday", the source
/// alone without a recorded session) in place of the "on Steam" pill (Library Details) and the state pill (Discover, Want to read,
/// Search VNDB, Series and related titles: "Steam · In Library · Saved").</item>
/// <item>Gallery header: quieter inactive tabs, the active one semibold and underlined; "[LT] 1 / 10 [RT]" with outlined trigger glyphs
/// (dimmed at the ends) in every input mode.</item>
/// <item>Background: the first picture of the title's main Screenshots tab, strongly blurred and dimmed behind the whole page (the
/// v1.79 soft-picture cache); fixed while browsing pictures or tabs, replaced when the title changes, the theme's surface when the
/// title has none. A late load for a title already left is dropped (version token).</item>
/// <item>Menu: Theme (the appearance presets of Settings › Appearance) and Mode (Dark / Light, the 1.80 "Theme" row) as two rows.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== 1. Back

    /// <summary>CloseTvDetails' first step: the Details-only chrome that is not part of the faded column / gallery is gone at once.</summary>
    private void V81DetailsClosing(string how)
    {
        if (_v5LPosBar is { Visibility: Visibility.Visible } bar)
        {
            bar.Visibility = Visibility.Collapsed;
            Log.Info($"v1.81 Details closing ({how}): title position bar hidden with the first frame");
        }
    }

    // ===================================================================================================================== 3a. platform line

    /// <summary>The pill becomes a plain text line: no surface, the title's text colour, normal weight.</summary>
    private static void V81PlainLine(Border? pill, TextBlock? text)
    {
        if (pill is null || text is null || pill.Tag is "v81line") return;
        pill.Tag = "v81line";
        pill.ClearValue(Border.BackgroundProperty);
        pill.Background = null;
        pill.Padding = new Thickness(0);
        pill.CornerRadius = new CornerRadius(0);
        text.FontWeight = FontWeights.Normal;
        text.FontSize = 22;
        text.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        text.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    /// <summary>"Last played today", "Last played 3 days ago", "Last played on 5 Dec" (null when no session was recorded).</summary>
    private static string? V81LastPlayed(DateTime? utc) => utc is DateTime lp ? $"Last played {PlayTimeText.DayPhrase(lp, DateTime.UtcNow)}" : null;

    /// <summary>Library Details: source, installation state, demo, last session.</summary>
    internal static List<string> V81LibSourceParts(EntryViewModel vm)
    {
        var parts = new List<string>();
        if (vm.IsSteam) parts.Add("Steam");
        else if (!vm.NoCopy) parts.Add("On this PC");
        if (vm.NoCopy) parts.Add("Not installed");
        if (vm.Model.IsDemo) parts.Add("Demo");
        if (V81LastPlayed(vm.EffectiveLastPlayedUtc) is { } lp) parts.Add(lp);
        return parts;
    }

    /// <summary>V5FillLibMeta's last step: the line under the title.</summary>
    private void V81LibLine(EntryViewModel vm)
    {
        V81PlainLine(_v5LPill, _v5LPillText);
        var parts = V81LibSourceParts(vm);
        _v5LPillText!.Text = string.Join(" · ", parts);
        _v5LPill!.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_v5LPill, $"Source: {_v5LPillText.Text}");
    }

    /// <summary>The shared Details page (Discover, Want to read, Search VNDB, Series parts, related titles): platform first, then the
    /// saved edition and the library / Want to read state, then the last session of a library edition.</summary>
    private void V81DdLine(string vnId, List<string> stateParts)
    {
        V81PlainLine(_v5Pill, _v5PillText);
        var mine = LibraryEditionsOf(vnId);
        var parts = new List<string>();
        bool steam = mine.Any(e => e.IsSteam || e.Model.SteamAppId is int) || VnSteamEditions(vnId).Count > 0;
        if (steam) parts.Add("Steam");
        else if (mine.Any(e => !e.NoCopy)) parts.Add("On this PC");
        parts.AddRange(stateParts.Where(p => p != "on Steam"));
        var last = mine.Select(e => e.EffectiveLastPlayedUtc).Where(d => d is not null).DefaultIfEmpty(null).Max();
        if (V81LastPlayed(last) is { } lp) parts.Add(lp);
        _v5PillText!.Text = string.Join(" · ", parts);
        _v5Pill!.Visibility = MtDdOn && parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_v5Pill, $"Source and state: {_v5PillText.Text}");
    }

    // ===================================================================================================================== 3b. gallery header

    /// <summary>A compact outlined trigger glyph ("LT" / "RT") in the title text colour.</summary>
    private FrameworkElement V81Trigger(string pad)
    {
        var t = new TextBlock { Text = pad, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var b = new Border { CornerRadius = new CornerRadius(7, 7, 9, 9), BorderThickness = new Thickness(1.6), Padding = new Thickness(7, 1, 7, 2), MinWidth = 34, Height = 24, Child = t, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BorderBrushProperty, "T_FFF8F1EC");
        AutomationProperties.SetName(b, pad);
        return b;
    }

    /// <summary>Library Details tabs: the active one at full strength (semibold + underline from TvTextTab), the others quieter.</summary>
    private void V81LibTabs()
    {
        if (!V5LibOn) return;
        foreach (var tab in new[] { TvShotTabVndb, TvShotTabMine, TvMyArtTab })
            tab.Opacity = tab.IsChecked == true ? 1 : 0.6;
    }

    /// <summary>Shared Details page tabs: plain labels with the same treatment (active semibold in the title colour with a clear
    /// underline, inactive normal and quieter); one source is one active tab.</summary>
    private void V81DdTabs()
    {
        if (!MtDdOn) return;
        foreach (var child in TvDdSrcTabs.Children.OfType<FrameworkElement>().ToList())
        {
            bool on;
            TextBlock? text;
            if (child is TextBlock single) { on = true; text = single; }
            else if (child is Button b && b.Content is TextBlock bt) { on = b.DataContext is DdSource s && s == _ddSrc; text = bt; }
            else continue;
            text.FontSize = 24;
            text.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            text.SetResourceReference(TextBlock.ForegroundProperty, on ? "T_FFF8F1EC" : "T_FFEADFD9");
            var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 6, 0, 0), Opacity = on ? 1 : 0 };
            bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var stack = new StackPanel { Opacity = on ? 1 : 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
            if (child is TextBlock)
            {
                int at = TvDdSrcTabs.Children.IndexOf(child);
                TvDdSrcTabs.Children.RemoveAt(at);
                stack.Children.Add(text); stack.Children.Add(bar);
                AutomationProperties.SetName(stack, $"{text.Text}, shown");
                TvDdSrcTabs.Children.Insert(at, stack);
            }
            else if (child is Button btn)
            {
                btn.Content = null;
                stack.Children.Add(text); stack.Children.Add(bar);
                btn.Content = stack;
            }
        }
    }

    // ===================================================================================================================== 3c. blurred background

    private sealed class V81Bg
    {
        public required Grid Root;
        public required Image Img;
        public required Border Dim;
        public string? Key;   // the picture asked for last
        public string? Shown; // the picture on screen
        public int Ver;
        public string? For;   // the title it belongs to
    }

    private V81Bg? _v81Det, _v81Dd;

    private V81Bg V81MakeBg(string name)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
        var dim = new Border { Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0E, 0x17)), Opacity = 0.7 };
        // a little more shade under the text column (left) and the strip (bottom): text and rings stay readable on any picture
        var side = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x7A, 0x0A, 0x0E, 0x17), 0), new(Color.FromArgb(0x40, 0x0A, 0x0E, 0x17), 0.42), new(Color.FromArgb(0x00, 0x0A, 0x0E, 0x17), 0.7),
        }, new Point(0, 0), new Point(1, 0));
        var foot = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x00, 0x0A, 0x0E, 0x17), 0.6), new(Color.FromArgb(0x59, 0x0A, 0x0E, 0x17), 1),
        }, new Point(0, 0), new Point(0, 1));
        var root = new Grid { IsHitTestVisible = false, ClipToBounds = true, Visibility = Visibility.Collapsed, Children = { img, dim, new Border { Background = side }, new Border { Background = foot } } };
        AutomationProperties.SetName(root, name);
        return new V81Bg { Root = root, Img = img, Dim = dim };
    }

    /// <summary>The layers: Library Details' over its theme surface (in the backdrop), the shared page's over its own surfaces (under the card).</summary>
    private void V81EnsureBgs()
    {
        if (_v81Det is not null) return;
        _v81Det = V81MakeBg("Details background (blurred screenshot)");
        TvDetailsBackdrop.Children.Add(_v81Det.Root); // after the Muted page surface (_mtDetBg), so it is drawn over it
        _v81Dd = V81MakeBg("Shared Details background (blurred screenshot)");
        TvDdPage.Children.Insert(TvDdPage.Children.IndexOf(TvDdCard), _v81Dd.Root);
    }

    /// <summary>OpenTvDetails (every open, LB / RB included): the title's first VNDB screenshot, blurred, or the theme surface.</summary>
    private void V81DetBgFor(EntryViewModel vm)
    {
        V81EnsureBgs();
        var bg = _v81Det!;
        int v = ++bg.Ver;
        bool sameTitle = bg.For == vm.Id.ToString();
        bg.For = vm.Id.ToString();
        var first = V5LibOn ? vm.Gallery.FirstOrDefault() : null;
        if (first is null) { V81BgOff(bg, V5LibOn ? $"'{vm.Title}' has no screenshots" : "layout without it"); return; }
        if (S.Screenshots.TryGet(first.Url) is { } path) { V81BgPath(bg, path, v, vm.Title); return; }
        if (!sameTitle) V81BgOff(bg, $"'{vm.Title}': screenshot not cached yet");
        S.Screenshots.GetAsync(first.Url).ContinueWith(t =>
        {
            if (v != bg.Ver || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) { Log.Info($"v1.81 Details background: '{vm.Title}' screenshot arrived after leaving it; dropped"); return; }
            if (!t.IsCompletedSuccessfully || t.Result is not { } p) { Log.Info($"v1.81 Details background: '{vm.Title}' screenshot not available; theme surface"); return; }
            V81BgPath(bg, p, v, vm.Title);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The shared page: called when a title starts loading (the previous title's picture goes) and when its screenshots arrive.</summary>
    private void V81DdBgFor(string vnId, int ddVersion, bool loading)
    {
        V81EnsureBgs();
        var bg = _v81Dd!;
        int v = ++bg.Ver;
        bool sameTitle = bg.For == vnId;
        bg.For = vnId;
        if (!MtDdOn) { V81BgOff(bg, "layout without it"); return; }
        if (loading) { if (!sameTitle) V81BgOff(bg, $"{vnId} loading"); return; }
        var first = _ddShots.FirstOrDefault();
        if (first is null) { V81BgOff(bg, $"{vnId} has no screenshots"); return; }
        if (S.Screenshots.TryGet(first.Url) is { } path) { V81BgPath(bg, path, v, vnId); return; }
        S.Screenshots.GetAsync(first.Url).ContinueWith(t =>
        {
            if (v != bg.Ver || ddVersion != _ddVersion || !TvDdOpen) { Log.Info($"v1.81 Details background: {vnId} screenshot arrived after leaving it; dropped"); return; }
            if (!t.IsCompletedSuccessfully || t.Result is not { } p) { Log.Info($"v1.81 Details background: {vnId} screenshot not available; theme surface"); return; }
            V81BgPath(bg, p, v, vnId);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void V81BgOff(V81Bg bg, string why)
    {
        bg.Key = null;
        if (bg.Root.Visibility == Visibility.Collapsed && bg.Img.Source is null) return;
        bg.Img.BeginAnimation(OpacityProperty, null); bg.Img.Opacity = 1;
        bg.Root.Visibility = Visibility.Collapsed; bg.Img.Source = null; bg.Shown = null;
        AutomationProperties.SetHelpText(bg.Root, "");
        Log.Info($"v1.81 Details background: theme surface ({why})");
    }

    /// <summary>A soft copy of <paramref name="path"/> (the v1.79 cache, decoded off the UI thread when new); a late copy is dropped.</summary>
    private void V81BgPath(V81Bg bg, string path, int v, string title)
    {
        if (string.Equals(path, bg.Shown, StringComparison.OrdinalIgnoreCase) && bg.Root.Visibility == Visibility.Visible) { bg.Key = path; return; }
        bg.Key = path;
        if (_v9Soft.TryGetValue(path, out var have)) { V9KeepSoft(path, have.Bmp, have.Lum); V81BgShow(bg, path, have.Bmp, have.Lum, title, "kept"); return; }
        Task.Run(() =>
        {
            var soft = Art.LoadSoft(path, 240, 5); // v1.83 a little softer than 1.81 (160 px, 7): shapes stay visible; Strong keeps the old look
            return soft is null ? default((BitmapSource, double)?) : (soft, V9Luminance(soft));
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || t.Result is not ({ } bmp, var lum)) { Log.Info($"v1.81 Details background: {System.IO.Path.GetFileName(path)} couldn't be softened"); return; }
            V9KeepSoft(path, bmp, lum);
            if (v != bg.Ver || !string.Equals(bg.Key, path, StringComparison.OrdinalIgnoreCase)) { Log.Info($"v1.81 Details background: {System.IO.Path.GetFileName(path)} for '{title}' arrived late; dropped"); return; }
            V81BgShow(bg, path, bmp, lum, title, "decoded");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void V81BgShow(V81Bg bg, string path, BitmapSource bmp, double lum, string title, string how)
    {
        // subdued: brighter pictures get more shade; Light (a pale veil from the recolouring) a fixed strong veil
        double dim = LightChosen ? 0.7 : Math.Clamp(0.46 + 0.26 * lum, 0.46, 0.72);
        bg.Dim.Opacity = dim;
        bool first = bg.Root.Visibility != Visibility.Visible || bg.Img.Source is null;
        bg.Img.Source = bmp;
        bg.Root.Visibility = Visibility.Visible;
        if (first && Animate && !DebugNoFx("art"))
        {
            bg.Img.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
        else { bg.Img.BeginAnimation(OpacityProperty, null); bg.Img.Opacity = 1; }
        bg.Shown = path;
        AutomationProperties.SetHelpText(bg.Root, $"{System.IO.Path.GetFileName(path)}; dim {dim:0.00}");
        if (LightChosen) V80QueueLightWalk();
        Log.Info($"v1.81 Details background: '{title}' {System.IO.Path.GetFileName(path)} (luminance {lum:0.00}, dim {dim:0.00}; {how})");
    }

    private string DescribeV81Bg(V81Bg? bg) => bg is null ? "none" : bg.Root.IsVisible && bg.Img.Source is not null ? $"shown {System.IO.Path.GetFileName(bg.Shown)} for {bg.For} ({AutomationProperties.GetHelpText(bg.Root)})" : $"theme surface (for {bg.For})";

    // ===================================================================================================================== 4. Menu › Theme / Mode

    private Button? _v81MenuPreset;

    /// <summary>The presets valid with the current mode (Light is built on Muted's layouts and has its own palette, so only Muted).</summary>
    private int[] V81ValidThemes => LightChosen ? [0] : [0, 1, 2];

    /// <summary>The preset in effect (what the screen shows): Light always shows Muted, whatever Dark's saved preset is.</summary>
    private int V81ThemeShown => LightChosen ? 0 : TvThemeIndex;

    private static string V81ThemeLabel(int i) => i switch { 1 => "OLED Black", 2 => "muted TEST", _ => "Muted" };

    private void V81StepTheme(int dir, string how)
    {
        var valid = V81ValidThemes;
        if (valid.Length <= 1) { Log.Info($"v1.81 {how}: only {V81ThemeLabel(valid[0])} works with {(LightChosen ? "Light" : "Dark")} (nothing to change)"); return; }
        int at = Array.IndexOf(valid, V81ThemeShown);
        int to = valid[((at < 0 ? 0 : at) + (dir < 0 ? -1 : 1) + valid.Length) % valid.Length];
        ChooseTvTheme(to, how);
    }

    /// <summary>V80AddThemeRow's v1.81 part: the 1.80 row is "Mode" now, with "Theme" (the presets) above it.</summary>
    private void V81AddPresetRow(V8Drawer d)
    {
        if (_v80MenuTheme is null) return;
        _v81MenuPreset = V8AddRow(d, false, "theme", "", "Theme", value: () => V81ThemeLabel(V81ThemeShown), step: dir => V81StepTheme(dir, "Menu › Theme"));
        d.Top.Children.Remove(_v81MenuPreset); d.Rows.Remove(_v81MenuPreset);
        d.Top.Children.Insert(d.Top.Children.IndexOf(_v80MenuTheme), _v81MenuPreset);
        d.Rows.Insert(d.Rows.IndexOf(_v80MenuTheme), _v81MenuPreset);
        V8RefreshRow(d, _v81MenuPreset);
    }

    // ===================================================================================================================== verification

    private bool DebugV181(string verb, string name)
    {
        switch (verb)
        {
            case "v81det":
            {
                var vm = TvDetails.DataContext as EntryViewModel;
                string R(FrameworkElement? e) { if (e is null || !e.IsVisible) return "hidden"; try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}"; } catch (InvalidOperationException) { return "?"; } }
                string tabs = string.Join(" | ", new[] { TvShotTabVndb, TvShotTabMine, TvMyArtTab }.Where(t => t.IsVisible).Select(t => $"{string.Join(" ", V5Texts(t).Select(x => x.Text).Where(x => x.Length > 0))}{(t.IsChecked == true ? "*" : "")} op {t.Opacity:0.00}"));
                Log.Info($"Debug v81det ({name}): open {TvDetailsOpen} '{vm?.Title}'; line '{(_v5LPill is { IsVisible: true } ? _v5LPillText?.Text : "")}' {R(_v5LPill)} fg {(_v5LPillText?.Foreground as SolidColorBrush)?.Color}; posbar {R(_v5LPosBar)} '{_v5LPos?.Text}'; " +
                    $"tabs [{tabs}]; count '{TvGalleryCount.Text}' lt {(_v5LLtG?.Content is null ? "none" : $"{_v5LLtG.Opacity:0.00}")} rt {(_v5LRtG?.Content is null ? "none" : $"{_v5LRtG.Opacity:0.00}")}; source {_tvShotSource} {_galIndex + 1}/{_tvFrames.Count}; bg {DescribeV81Bg(_v81Det)}; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "v81dd":
            {
                string tabs = string.Join(" | ", TvDdSrcTabs.Children.OfType<FrameworkElement>().Select(c => $"{string.Join(" ", V5Texts(c).Select(x => x.Text))} op {((c as Button)?.Content as FrameworkElement ?? c).Opacity:0.00}"));
                Log.Info($"Debug v81dd ({name}): open {TvDdOpen} '{DdRow?.Title}'; line '{(_v5Pill is { IsVisible: true } ? _v5PillText?.Text : "")}'; tabs [{tabs}]; count '{TvDdShotCount.Text}' lt {(_v5LtGlyph?.Content is null ? "none" : $"{_v5LtGlyph.Opacity:0.00}")} rt {(_v5RtGlyph?.Content is null ? "none" : $"{_v5RtGlyph.Opacity:0.00}")}; bg {DescribeV81Bg(_v81Dd)}; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "v81menu":
            {
                Log.Info($"Debug v81menu ({name}): theme '{V81ThemeLabel(V81ThemeShown)}' (saved {S.Settings.TvTheme}, oled {S.Settings.TvOledBlack}, valid {string.Join("/", V81ValidThemes.Select(V81ThemeLabel))}), mode {(LightChosen ? "Light" : "Dark")}; rows [{(_v81MenuPreset is null ? "-" : AutomationProperties.GetName(_v81MenuPreset))} | {(_v80MenuTheme is null ? "-" : AutomationProperties.GetName(_v80MenuTheme))}]; drawer {DescribeV8Drawer()}");
                return true;
            }
            case "v81cont": Log.Info($"Debug v81cont ({name}): {DescribeV81Continue()}"); return true;
            case "v812land": // v1.81.2 the Discover landing background
                Log.Info($"Debug v812land ({name}): landing {V80DiscoverLanding}; page {V9BgPage() ?? "none"}; bg {(_v9Bg is { IsVisible: true } ? $"shown {System.IO.Path.GetFileName(_v9BgShown)} ({AutomationProperties.GetHelpText(_v9Bg)})" : "theme surface")}; pick {System.IO.Path.GetFileName(_v812Landing) ?? "none"}; mode {(LightChosen ? "Light" : "Dark")}; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            case "v811step": // v1.81.1 RB (next) / LB (prev) inside Details, then every rendered frame's state for ~0.5 s
            {
                int dir = name.StartsWith("prev", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
                string State()
                {
                    bool lib = TvLibraryScroll.IsVisible || TvLibCarousel.IsVisible || _wallHost is { IsVisible: true } w && w.Opacity > 0.01;
                    return $"details {TvDetails.IsVisible} '{(TvDetails.DataContext as EntryViewModel)?.Title}' backdrop {TvDetailsBackdrop.Opacity:0.00} col {TvDetailsColumn.Opacity:0.00}; counter '{_v5LPos?.Text}'; tabs {(TvTabs.IsVisible ? "SHOWN" : "hidden")}; " +
                           $"library {(lib ? "SHOWN" : "hidden")} (wall {_wallHost?.Visibility}/{_wallHost?.Opacity:0.00}, carousel {TvLibCarousel.Visibility}); selected '{_vm.Selected?.Title}'";
                }
                Log.Info($"Debug v811step ({name}) before: {State()}");
                HandleTvPad(dir > 0 ? Core.Input.NavCommand.NextTab : Core.Input.NavCommand.PrevTab);
                Log.Info($"Debug v811step ({name}) after the press: {State()}");
                int frames = 0, bad = 0; var t0 = System.Diagnostics.Stopwatch.StartNew();
                EventHandler? h = null;
                h = (_, _) =>
                {
                    frames++;
                    string st = State();
                    bool wrong = st.Contains("SHOWN") || !TvDetails.IsVisible || TvDetailsBackdrop.Opacity < 0.99;
                    if (wrong) bad++;
                    if (frames <= 6 || wrong) Log.Info($"Debug v811step ({name}) frame {frames} +{t0.ElapsedMilliseconds} ms: {st}{(wrong ? "  <-- LIBRARY/GAP" : "")}");
                    if (t0.ElapsedMilliseconds < 500) return;
                    CompositionTarget.Rendering -= h;
                    Log.Info($"Debug v811step ({name}) done: {frames} frames in {t0.ElapsedMilliseconds} ms, {bad} with the Library or a gap; end {State()}");
                };
                CompositionTarget.Rendering += h;
                return true;
            }
            case "v81back": // Details → B, then the first rendered frame's state (the bar must be gone already)
            {
                HandleTvPad(Core.Input.NavCommand.Back);
                bool barNow = _v5LPosBar is { IsVisible: true };
                EventHandler? h = null;
                h = (_, _) =>
                {
                    CompositionTarget.Rendering -= h;
                    Log.Info($"Debug v81back ({name}): right after B: details {TvDetailsOpen} closing {_tvDetailsClosing}, posbar visible {barNow}; first rendered frame: posbar visible {_v5LPosBar is { IsVisible: true }}, tabs {TvTabs.Visibility}");
                };
                CompositionTarget.Rendering += h;
                return true;
            }
            default: return false;
        }
    }
}
