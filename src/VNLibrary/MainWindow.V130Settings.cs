using System.IO;
﻿using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.30 Settings as a native TV page (reference: _work\v1.30\refs\tv-settings.jpeg). Categories on the left, one roomy row per
/// setting in the centre, help for the focused setting on the right (below the focused row when the page is narrow: Large UI).
/// The rows drive the controls of a <see cref="SettingsWindow"/> that is never shown, so every value, handler and save is the
/// desktop window's own. Pad: Up/Down move; Left/Right adjust a value row (never leave the section); A runs an action or opens a
/// picker; B closes a picker, then goes back to the categories, then closes Settings and returns to the exact opener (header
/// button, or the Window menu's Settings row). LB/RB switch sections. The right stick scrolls long sections.
/// </summary>
public partial class MainWindow
{
    private enum SetKind { Choice, Toggle, Slider, Action, Note }

    private sealed class SetRow
    {
        public required string Key, Label;
        public SetKind Kind;
        public Func<string> Help = () => "";
        public Func<bool> Visible = () => true, Enabled = () => true;
        // Choice
        public Func<IReadOnlyList<string>>? Options;
        public Func<int>? Index;
        public Action<int>? Choose;
        public Func<int, Brush?>? Swatch;
        // Toggle
        public Func<bool>? Get;
        public Action<bool>? Set;
        // Slider
        public RangeBase? Range;
        public string Unit = "%";
        // Action
        public Action? Run;
        public string Verb = "Select";
        public Func<string?>? Value;
        // Built UI
        public Button? Ui;
        public TextBlock? ValueText, Left, Right, InlineHelp;
        public Border? Fill, Track;
        public Ellipse? Thumb, Dot;
    }

    private sealed record SetSection(string Key, string Title, Func<List<SetRow>> Build);

    private SettingsWindow? _tvSettings;
    private (FrameworkElement? Focus, TvTab Tab, LibraryPage Page, bool FromMenu)? _tvSettingsFrom;
    private bool TvSettingsOpen => TvSettingsPage.Visibility == Visibility.Visible;
    private List<SetSection> _setSections = [];
    private readonly List<Button> _setCatButtons = [];
    private List<SetRow> _setRows = [];
    private int _setSection;
    private static string _setLastSection = "tv";
    private static readonly Dictionary<string, string> _setLastRow = [];
    private EntryViewModel? _setGame;
    /// <summary>An open picker (choices of a row, pictures, backups): the rows it shows and what B returns to.</summary>
    private (string Title, SetRow From, List<Button> Items)? _setPicker;

    private void OpenTvSettings(FrameworkElement? focus, string how)
    {
        if (TvSettingsOpen) return;
        _setGame = TvGameOf(focus) ?? _vm.Selected;
        bool fromMenu = how.StartsWith("Window menu", StringComparison.Ordinal);
        Log.Info($"Settings opened as a TV page ({how}) on {CurrentTvTab}; focus {PadNavigator.DescribeFocus(this)}; game {(_setGame is null ? "none" : $"'{_setGame}'")}");
        SettingsWindow.PadModeActive = () => _pad.PadMode;
        var dlg = new SettingsWindow(1.3, _setGame?.Title, _setGame is null ? null : _ => false);
        dlg.Detach(); // never shown: the TV rows below drive its controls
        _tvSettings = dlg;
        _tvSettingsFrom = (focus, CurrentTvTab, _tvPage, fromMenu);
        dlg.Finished += CloseTvSettings;
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .AddValueChanged(dlg.BackupStatus, (_, _) => Dispatcher.BeginInvoke(UpdateTvSetHelp, DispatcherPriority.Background));
        TvSetBody.SizeChanged -= TvSetBody_SizeChanged;
        TvSetBody.SizeChanged += TvSetBody_SizeChanged;
        _setSections = BuildSetSections(dlg);
        BuildSetCategories();
        _setSection = Math.Max(0, _setSections.FindIndex(s => s.Key == _setLastSection));
        ShowSetSection(_setSection);
        TvSettingsPage.Visibility = Visibility.Visible;
        if (MutedOn) TvSettingsBack.Background = MutedPage(); // v1.61 tinted by the artwork shown now
        if (!_vm.StatusIsError) _vm.SetStatus(""); // v1.53 a library notice ("Loaded 6 editions.") has nothing to do with Settings
        Cue(UiCue.Confirm, "Settings opened");
        if (Animate) PanelEntrance(TvSettingsCard, 180, 16);
        Dispatcher.BeginInvoke(() =>
        {
            LayoutTvSet();
            // From TV Mode: straight into the section, on the row used last (or the first one).
            FocusSetRow(_setLastRow.GetValueOrDefault(_setSections[_setSection].Key));
            Log.Info($"TV Settings page: focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    /// <summary>v1.52 run instead of the usual focus return when Settings closes (Find a background › Set up SteamGridDB comes back to its picker).</summary>
    private Action? _tvSettingsAfterClose;

    /// <summary>v1.52 Settings opened on one section by another page; <paramref name="after"/> takes over when it closes.</summary>
    private void OpenTvSettingsAt(string section, string? row, FrameworkElement focus, string how, Action after)
    {
        _setLastSection = section;
        if (row is not null) _setLastRow[section] = row;
        _tvSettingsAfterClose = after;
        OpenTvSettings(focus, how);
    }

    private List<SetRow> IntegrationRows() =>
    [
        new SetRow { Key = "sgdbkey", Label = "SteamGridDB API key", Kind = SetKind.Action, Verb = SgdbKeys.HasKey ? "Change key" : "Enter key",
            Run = () => AskName("SteamGridDB API key", "", "Save", k =>
            {
                try { SgdbKeys.Save(k); Log.Info("Settings: SteamGridDB key saved (DPAPI)"); _vm.SetStatus("SteamGridDB key saved on this PC."); }
                catch (ArgumentException ex) { _vm.SetStatus(ex.Message, error: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { _vm.SetStatus($"The key couldn't be saved: {ex.Message}", error: true); }
                if (TvSettingsOpen) { RebuildSetRows(); Dispatcher.BeginInvoke(() => FocusSetRow("sgdbkey"), DispatcherPriority.Loaded); }
            }, () => { if (TvSettingsOpen) FocusSetRow("sgdbkey"); }, maxLength: 80, freeText: true, secret: true,
               note: (SgdbKeys.HasKey ? "A key is saved on this PC; it isn't shown. Entering a new one replaces it. " : "") + "steamgriddb.com → Preferences → API. Paste (or Ctrl+V), then Done. Kept only on this PC."),
            Value = () => SgdbKeys.HasKey ? "Saved on this PC" : "Not set",
            Help = () => "Find a background uses it for SteamGridDB game artwork (heroes). The key is encrypted for your Windows account and stored only on this PC; it is never shown, logged or backed up. Wallhaven and Danbooru work without it." },
        // v1.53 Wallpaper Abyss (Alpha Coders) API key, like SteamGridDB's
        new SetRow { Key = "ackey", Label = "Wallpaper Abyss API key", Kind = SetKind.Action, Verb = AcKeys.HasKey ? "Change key" : "Enter key",
            Run = () => AskName("Wallpaper Abyss API key", "", "Save", k =>
            {
                try { AcKeys.Save(k); Log.Info("Settings: Wallpaper Abyss key saved (DPAPI)"); _vm.SetStatus("Wallpaper Abyss key saved on this PC."); }
                catch (ArgumentException ex) { _vm.SetStatus(ex.Message, error: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { _vm.SetStatus($"The key couldn't be saved: {ex.Message}", error: true); }
                if (TvSettingsOpen) { RebuildSetRows(); Dispatcher.BeginInvoke(() => FocusSetRow("ackey"), DispatcherPriority.Loaded); }
            }, () => { if (TvSettingsOpen) FocusSetRow("ackey"); }, maxLength: 80, freeText: true, secret: true,
               note: (AcKeys.HasKey ? "A key is saved on this PC; it isn't shown. Entering a new one replaces it. " : "") + "api.alphacoders.com → your account → API key. Paste (or Ctrl+V), then Done. Kept only on this PC."),
            Value = () => AcKeys.HasKey ? "Saved on this PC" : "Not set",
            Help = () => "Optional. Find a background can search Wallpaper Abyss (Alpha Coders) wallpapers with it. Encrypted for your Windows account, stored only on this PC, never shown, logged or backed up. Without it the other sources work as before." },
        new SetRow { Key = "acforget", Label = "Remove Wallpaper Abyss key", Kind = SetKind.Action, Verb = "Remove", Visible = () => AcKeys.HasKey,
            Run = () => { AcKeys.Forget(); Log.Info("Settings: Wallpaper Abyss key removed"); _vm.SetStatus("Wallpaper Abyss key removed from this PC."); RebuildSetRows(); Dispatcher.BeginInvoke(() => FocusSetRow("ackey"), DispatcherPriority.Loaded); },
            Help = () => "Wallpaper Abyss stays in the Sources list and asks for a key again when chosen." },
        new SetRow { Key = "sgdbforget", Label = "Remove SteamGridDB key", Kind = SetKind.Action, Verb = "Remove", Visible = () => SgdbKeys.HasKey,
            Run = () => { SgdbKeys.Forget(); Log.Info("Settings: SteamGridDB key removed"); _vm.SetStatus("SteamGridDB key removed from this PC."); RebuildSetRows(); Dispatcher.BeginInvoke(() => FocusSetRow("sgdbkey"), DispatcherPriority.Loaded); },
            Help = () => "SteamGridDB stays available in Find a background, and asks for a key again when chosen." },
    ];

    private void CloseTvSettings()
    {
        if (_tvSettings is not { } dlg) return;
        var after = _tvSettingsAfterClose; _tvSettingsAfterClose = null;
        var from = _tvSettingsFrom;
        _tvSettings = null; _tvSettingsFrom = null; _setPicker = null;
        dlg.StopScrollGlide();
        TvSettingsPage.Visibility = Visibility.Collapsed;
        TvSetRows.Children.Clear(); TvSetCats.Children.Clear(); _setRows = []; _setCatButtons.Clear();
        try { dlg.Close(); } catch (InvalidOperationException) { }
        Cue(UiCue.Back, "Settings closed");
        ApplySettingsAfterClose();
        if (from is { } fr && ApplyPendingDdExperiment(fr.Focus) is var ef && !ReferenceEquals(ef, fr.Focus)) from = fr with { Focus = ef }; // v1.68 Series layout changed in Settings
        if (dlg.ImportRequested is { } importFile) { Dispatcher.BeginInvoke(() => OpenImportPreview(importFile, from?.Focus), DispatcherPriority.Loaded); return; }
        if (after is not null) { Dispatcher.BeginInvoke(() => { if (_tv) after(); }, DispatcherPriority.Loaded); return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (!_tv) return;
            if (from is { } f && CurrentTvTab != f.Tab) GoTvTab(f.Tab, "back from Settings");
            if (from is { FromMenu: true })
            {
                // Opened from the Window menu: back on its Settings row (B again closes the menu and returns to the page).
                OpenWindowMenu(null, "back from Settings", from.Value.Focus is { IsVisible: true } o && IsAncestorOf(o) ? o : null, focusName: "Window: Settings");
                Log.Info($"TV Settings closed; back on the Window menu's Settings row ({CurrentTvTab})");
                return;
            }
            if (from?.Focus is { IsVisible: true } fe && IsAncestorOf(fe)) { PadNavigator.SetFocus(fe); OnTvFocus(fe); }
            else EnsureTvFocus();
            QueueTvHints();
            Log.Info($"TV Settings closed; {CurrentTvTab}, focus back on {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    // ---------- The sections and their rows ----------

    private List<SetSection> BuildSetSections(SettingsWindow d)
    {
        RadioButton[] size = [d.TvSizeCompact, d.TvSizeDefault, d.TvSizeLarge];
        RadioButton[] motion = [d.TvMotionOff, d.TvMotionSubtle, d.TvMotionFull];
        RadioButton[] bg = [d.TvBgArtwork, d.TvBgImage, d.TvBgTheme];
        RadioButton[] theme = [d.ThemeWarm, d.ThemeArtwork];
        List<RadioButton> Radios(Panel p) => p.Children.OfType<RadioButton>().ToList();
        string HintOf(TextBlock t) => t.Text;

        return
        [
            new("tv", "TV Mode", () =>
            [
                // v1.40 TV Mode is the default start; Desktop Mode can be chosen here (the --tv / --desktop arguments still win)
                new SetRow { Key = "startmode", Label = "Start in", Kind = SetKind.Choice, Options = () => ["TV Mode", "Desktop Mode"],
                    Index = () => Core.Models.StartupMode.Normalize(S.Settings.StartupMode) == Core.Models.StartupMode.Desktop ? 1 : 0,
                    Choose = i => { S.Settings.StartupMode = i == 1 ? Core.Models.StartupMode.Desktop : Core.Models.StartupMode.Tv; S.SaveSettings(); d.SyncStartMode(); Log.Info($"TV Settings: Start in → {S.Settings.StartupMode}"); },
                    Help = () => "The mode VN Library opens in. The TV Mode shortcut (--tv) always opens TV Mode." },
                Radio("size", "UI size", size, ["Compact", "Default", "Large"], () => "Menus, panels, buttons and text in TV Mode. Default is the size TV Mode always had. Applies at once."),
                Radio("motion", "Motion", motion, ["Off", "Subtle", "Full"], () => HintOf(d.TvMotionHint)),
                Toggle("sounds", "Interface sounds", d.TvSoundsCheck, () => "Soft cues in TV Mode only: a quiet tick when the selection moves, Confirm, Back, and a launch sound when a game starts."),
                new SetRow { Key = "volume", Label = "Sound volume", Kind = SetKind.Slider, Range = d.TvSoundVolumeSlider,
                    Help = () => "Changes TV Mode interface sounds only. Games and Windows keep their own volume.", Enabled = () => d.TvSoundsCheck.IsChecked == true },
                new SetRow { Key = "preview", Label = "Preview sounds", Kind = SetKind.Action, Verb = "Preview", Run = () => Click(d.TvSoundPreview),
                    Help = () => "Plays the move, Confirm, Back and launch sounds at the chosen volume.", Enabled = () => d.TvSoundsCheck.IsChecked == true && d.TvSoundVolumeSlider.Value > 0 },
                Toggle("welcome", "Welcome screen", d.TvWelcomeCheck, () => "A welcome picture when TV Mode starts. A or Start opens the page chosen below."),
                RadioList("welcomestart", "Welcome opens", () => Radios(d.TvWelcomeStartPanel), r => r.Content as string ?? "", () => "Where A or Start goes from the welcome screen.",
                    visible: () => d.TvWelcomeCheck.IsChecked == true),
                new SetRow { Key = "welcomepic", Label = "Welcome picture", Kind = SetKind.Action, Verb = "Choose picture", Run = () => PickSetPicture(d, d.TvWelcomeChoose, "Welcome picture"),
                    Value = () => string.IsNullOrWhiteSpace(S.Settings.TvWelcomeImage) ? "Built-in" : System.IO.Path.GetFileName(S.Settings.TvWelcomeImage),
                    Help = () => HintOf(d.TvWelcomeStatus) + " Pictures come from Pictures, Pictures › Screenshots and Pictures › VN Library.", Visible = () => d.TvWelcomeCheck.IsChecked == true },
                new SetRow { Key = "welcomebuiltin", Label = "Use the built-in welcome picture", Kind = SetKind.Action, Verb = "Use built-in", Run = () => Click(d.TvWelcomeBuiltIn),
                    Help = () => "The welcome screen in the theme's colours.", Visible = () => d.TvWelcomeCheck.IsChecked == true && !string.IsNullOrWhiteSpace(S.Settings.TvWelcomeImage) },
                RadioList("accent", "Accent", () => Radios(d.TvAccentPanel), r => TvAppearance.AccentOf(r.Tag as string).Label, () => HintOf(d.TvAccentHint),
                    swatch: r => TvAppearance.AccentOf(r.Tag as string).Hex is { } hex ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)) : null),
                Radio("background", "Background", bg, ["Game artwork", "My picture", "Theme colours"], () => "What fills the screen behind TV Mode. " + HintOf(d.TvBgStatus)),
                new SetRow { Key = "bgpic", Label = "Background picture", Kind = SetKind.Action, Verb = "Choose picture", Run = () => PickSetPicture(d, d.TvBgChoose, "Background picture"),
                    Value = () => string.IsNullOrWhiteSpace(S.Settings.TvBackgroundImage) ? "None" : System.IO.Path.GetFileName(S.Settings.TvBackgroundImage),
                    Help = () => HintOf(d.TvBgStatus), Visible = () => d.TvBgImage.IsChecked == true },
                // v1.53 one dimming layer for every wallpaper (artwork, My picture, rotations), the preview and after Apply
                new SetRow { Key = "wallpaperdim", Label = "Dim wallpapers", Kind = SetKind.Toggle, Get = () => S.Settings.TvWallpaperDim,
                    Set = v => SetWallpaperDim(v, "Settings"),
                    Help = () => "On: one even dimming layer over the whole wallpaper, the same on every page and in the background preview. Off: wallpapers keep their own brightness; tabs, the clock and captions keep their own small backings so they stay readable." },
                // v1.61.2 the hints bar and the ≡ glyph are off unless asked for; Wallpaper Only (v1.61.3 Carousel / Single poster is per page, in Quick actions)
                new SetRow { Key = "controlguide", Label = "Controller hints", Kind = SetKind.Toggle, Get = () => S.Settings.TvControlGuide,
                    Set = v => SetControlGuide(v, "Settings"),
                    Help = () => "Show the control guide: the A / X / B hints along the bottom and the ≡ Menu glyph beside the power button. Off: the same buttons and keys work, with a cleaner screen. Modes that need instructions (framing) always show theirs." },
                new SetRow { Key = "wallonly", Label = "Wallpaper Only", Kind = SetKind.Choice, Options = () => ["Current picture", "Slideshow"],
                    Index = () => WallOnlySlideshow ? 1 : 0,
                    Choose = i => { S.Settings.TvWallOnlyMode = i == 1 ? "Slideshow" : "Still"; S.SaveSettings(); Log.Info($"TV Settings: Wallpaper Only → {S.Settings.TvWallOnlyMode}"); },
                    Help = () => $"Hides everything but the wallpaper ({WallOnlyBindings}). Any button, key or mouse input brings the screen back as it was. Slideshow: the current title's wallpaper set, one picture after another (a set with one picture stays on it)." },
                new SetRow { Key = "wallonlyinterval", Label = "Slideshow interval", Kind = SetKind.Choice, Visible = () => WallOnlySlideshow,
                    Options = () => WallOnlyIntervals.Select(WallOnlyIntervalLabel).ToArray(),
                    Index = () => Math.Max(0, Array.IndexOf(WallOnlyIntervals, WallOnlyInterval)),
                    Choose = i => { S.Settings.TvWallOnlyInterval = WallOnlyIntervals[i]; S.SaveSettings(); Log.Info($"TV Settings: slideshow every {WallOnlyIntervalLabel(WallOnlyIntervals[i])}"); },
                    Help = () => "How long each picture stays. Changing pictures never keeps the display awake." },
                new SetRow { Key = "wallonlyidle", Label = "Wallpaper Only when idle", Kind = SetKind.Toggle, Get = () => S.Settings.TvWallOnlyIdle,
                    Set = v => { S.Settings.TvWallOnlyIdle = v; S.SaveSettings(); RestartWallOnlyIdle("setting"); Log.Info($"TV Settings: Wallpaper Only when idle → {(v ? "on" : "off")}"); },
                    Help = () => "After one minute without input while browsing the Wallpaper view. Not while typing, editing, in a menu or while a game runs. Display and system sleep work as usual." },
                // v1.38.1 OLED Black and Cinematic Lighting moved to Appearance (Theme + Cinematic Lighting); same saved settings
                // v1.38 idle screen
                new SetRow { Key = "idle", Label = "Idle screen", Kind = SetKind.Toggle, Get = () => S.Settings.TvIdleScreen,
                    Set = v => { S.Settings.TvIdleScreen = v; S.SaveSettings(); Log.Info($"TV Settings: Idle screen → {(v ? $"on, after {IdleScreen.Label(S.Settings.TvIdleMinutes)}" : "off")}"); },
                    Help = () => "After a while without input, TV Mode fades to black with a small clock that moves now and then. The first press only wakes it. While on, the display is kept awake in TV Mode (not during a game)." },
                new SetRow { Key = "idledelay", Label = "Idle screen after", Kind = SetKind.Choice, Visible = () => S.Settings.TvIdleScreen,
                    Options = () => ["1 minute", "2 minutes", IdleScreen.IsPreset(S.Settings.TvIdleMinutes) ? "Custom" : $"Custom: {IdleScreen.Label(S.Settings.TvIdleMinutes)}"],
                    Index = () => Math.Abs(S.Settings.TvIdleMinutes - 1) < 0.001 ? 0 : Math.Abs(S.Settings.TvIdleMinutes - 2) < 0.001 ? 1 : 2,
                    Choose = i => { S.Settings.TvIdleMinutes = i == 0 ? 1 : i == 1 ? 2 : IdleScreen.IsPreset(S.Settings.TvIdleMinutes) ? IdleScreen.CustomChoices[1] : S.Settings.TvIdleMinutes; S.SaveSettings(); Log.Info($"TV Settings: Idle screen after {IdleScreen.Label(S.Settings.TvIdleMinutes)}"); },
                    Help = () => "How long without mouse, keyboard or controller input." },
                new SetRow { Key = "idlecustom", Label = "Custom delay", Kind = SetKind.Choice, Visible = () => S.Settings.TvIdleScreen && !IdleScreen.IsPreset(S.Settings.TvIdleMinutes),
                    Options = () => IdleScreen.CustomChoices.Select(IdleScreen.Label).ToArray(),
                    Index = () => Math.Max(0, Array.FindIndex(IdleScreen.CustomChoices, c => Math.Abs(c - S.Settings.TvIdleMinutes) < 0.001)),
                    Choose = i => { S.Settings.TvIdleMinutes = IdleScreen.CustomChoices[i]; S.SaveSettings(); Log.Info($"TV Settings: Idle screen after {IdleScreen.Label(S.Settings.TvIdleMinutes)} (custom)"); },
                    Help = () => $"Now {IdleScreen.Label(S.Settings.TvIdleMinutes)}. Any other value can be set as tvIdleMinutes in the settings file." },
                new SetRow { Key = "idletitle", Label = "Show the last opened title", Kind = SetKind.Toggle, Visible = () => S.Settings.TvIdleScreen, Get = () => S.Settings.TvIdleShowTitle,
                    Set = v => { S.Settings.TvIdleShowTitle = v; S.SaveSettings(); }, Help = () => "A quiet line under the clock." },
                // v1.32 Gallery View beside the Legacy layout (Continue, Library and My Collections; Discover keeps its own Details)
                new SetRow { Key = "detailslayout", Label = "Details layout", Kind = SetKind.Choice, Options = () => ["Legacy View", "Gallery View"],
                    Index = () => GalleryPreferred ? 1 : 0,
                    Choose = i => { S.Settings.TvDetailsLayout = i == 1 ? "Gallery" : "Legacy"; S.SaveSettings(); Log.Info($"TV Settings: Details layout → {S.Settings.TvDetailsLayout}"); },
                    Help = () => "Details for games in Continue, Library and My Collections. Legacy View: the synopsis on the left and a filmstrip along the bottom. Gallery View: one large screenshot with thumbnails beside the synopsis. Discover keeps its own layout." },
                // v1.35 Want to read's own Details layout (independent of the one above)
                new SetRow { Key = "wantdetails", Label = "Want to read Details", Kind = SetKind.Choice, Options = () => ["With title rail", "Single title"],
                    Index = () => WantSingleLayout ? 1 : 0,
                    Choose = i => { S.Settings.TvWantDetailsLayout = i == 1 ? "Single" : "Rail"; S.SaveSettings(); Log.Info($"TV Settings: Want to read Details → {S.Settings.TvWantDetailsLayout}"); },
                    Help = () => "Details for saved titles. With title rail: your saved titles along the bottom. Single title: one title over its artwork, with Previous and Next in the saved order." },
                // v1.43 what A or a left click on a Want to read poster does
                new SetRow { Key = "wantposter", Label = "Want to read poster action", Kind = SetKind.Choice, Options = () => ["Open Details", "Focus actions panel"],
                    Index = () => WantPosterAction.OpensDetails(S.Settings.TvWantPosterAction) ? 0 : 1,
                    Choose = i => { S.Settings.TvWantPosterAction = i == 1 ? WantPosterAction.Actions : WantPosterAction.Details; S.SaveSettings(); Log.Info($"TV Settings: Want to read poster action → {S.Settings.TvWantPosterAction}"); },
                    Help = () => "What A or a left click on a Want to read poster does. Open Details: the title's Details page (B or Esc comes back to the same poster). Focus actions panel: the buttons beside the posters, as before. Y always opens Details and X Manage saved title." },
                Toggle("launchsheet", "Launch menu on A", d.TvLaunchSheetCheck, () => "A on a Library cover opens Play, Details, Favorites, Play Next, Controller settings and More actions. Off: A starts the game at once. Play buttons always start it directly."),
                new SetRow { Key = "tvreset", Label = "Reset TV appearance", Kind = SetKind.Action, Verb = "Reset", Run = () => Click(d.TvLookReset),
                    Help = () => "Theme accent, the game's artwork behind TV Mode and no welcome screen. Size, motion and sounds stay." },
            ]),
            new("appearance", "Appearance", () =>
            [
                // v1.38.1 one Theme choice (Default / OLED Black) with Cinematic Lighting beside it, first in Appearance (moved from
                // TV Mode; the saved values tvOledBlack / tvCinematicLighting are unchanged, so the active theme and lighting carry over)
                // v1.61 a third choice, Muted (tvTheme). v1.63 Muted is the default and the old Default entry is gone: Muted (default) · OLED Black (tvOledBlack kept)
                // v1.81 only the presets that work with the current Mode (Light: Muted), the one in effect selected (same as Menu › Theme)
                new SetRow { Key = "oled", Label = "Theme", Kind = SetKind.Choice, Options = () => [.. V81ValidThemes.Select(i => TvThemeNames[i])],
                    Index = () => Math.Max(0, Array.IndexOf(V81ValidThemes, V81ThemeShown)),
                    Choose = i => { var valid = V81ValidThemes; if (valid.Length > 1 && i >= 0 && i < valid.Length) ChooseTvTheme(valid[i], "TV Settings"); },
                    Help = () => "TV Mode. Muted (default): calm dusk-blue surfaces, underlined tabs and soft local shading behind text; wallpapers keep their own colours. " +
                                 "OLED Black: a true black screen, no wallpaper or gradient, white titles and focus, grey details; posters and screenshots keep their colours. " +
                                 "muted TEST: a dark plum palette with dusty rose, the redesigned Library home, Details and Discover; pictures keep their colours." },
                new SetRow { Key = "lighting", Label = "Cinematic Lighting", Kind = SetKind.Toggle, Get = () => S.Settings.TvCinematicLighting,
                    Set = v => { S.Settings.TvCinematicLighting = v; S.SaveSettings(); ApplyTvLook(); Log.Info($"TV Settings: Cinematic Lighting → {(v ? "on" : "off")}"); },
                    Help = () => "TV Mode, with either theme. A soft glow in the colours of the focused poster, and of the large screenshot in Details. It stays close to the picture and fades into the background." },
                // v1.68 moved here from the Series part's ⋯ menu (same saved value, tvSeriesPartExperiment; off unless turned on)
                new SetRow { Key = "seriesexp", Label = "Experimental Series layout", Kind = SetKind.Toggle, Get = () => S.Settings.TvSeriesPartExperiment,
                    Set = v => SetSeriesExperiment(v, "TV Settings"),
                    Help = () => "Show screenshot previews when browsing thumbnails on Series Part pages. Only Details opened from a Series shelf change; Library, Want to read, Discover and Game Shelf Details keep their layout." },
                // v1.73 the secondary original-language title line, everywhere it is drawn (showOriginalTitles; on unless turned off)
                new SetRow { Key = "origtitles", Label = "Show original titles", Kind = SetKind.Toggle, Get = () => S.Settings.ShowOriginalTitles,
                    Set = v => SetShowOriginalTitles(v, "TV Settings"),
                    Help = () => "The original-language title above the main title, such as 終ノ空 remake above Tsui no Sora Remake, on Library, Details, Discover, Want to read and Series. Off: only the main title shows; search still finds original names." },
                new SetRow { Key = "textsize", Label = "Text size", Kind = SetKind.Slider, Range = d.TextSizeSlider,
                    Help = () => "Applies at once to every VN Library window. TV Mode keeps its own size (TV Mode › UI size)." },
                Radio("theme", "Colours", theme, ["Warm sunset", "Follow artwork"], () => "A restrained palette from the selected novel's artwork for windows, menus and buttons. Text contrast and warning colours stay the same."),
                Toggle("glass", "Frosted glass", d.GlassCheck, () => "The selected novel's artwork, softly blurred, behind the library. Covers, screenshots and text stay sharp."),
                // v1.39 the artwork filter is opt-in (off: flagged covers and screenshots are shown)
                Toggle("nsfw", "Hide NSFW artwork", d.HideNsfwCheck, () => "Covers and screenshots VNDB flags as suggestive, explicit or brutal are hidden everywhere, with a title tile instead. Off: they are shown like any other artwork."),
                Toggle("tilt", "Tilt covers toward the cursor", d.TiltCheck, () => "Desktop Mode: covers lean a little toward the mouse pointer."),
                Toggle("artbg", "Artwork colours behind the Library", d.BackgroundCheck, () => "Desktop Mode: the Library surface takes a tint from the selected artwork."),
                Toggle("continuebanner", "Show Continue in Library", d.ContinueBannerCheck, () => "Desktop Mode: the Continue row at the top of the Library."),
                new SetRow { Key = "transparency", Label = "Window transparency", Kind = SetKind.Slider, Range = d.TransparencySlider, Help = () => HintOf(d.TransparencyHint) },
                Toggle("acrylic", "Blur what shows through", d.AcrylicCheck, () => HintOf(d.AcrylicHint), enabled: () => d.AcrylicCheck.IsEnabled),
            ]),
            new("controller", "Controller & games", () =>
            [
                Toggle("padnav", "Navigate with a controller", d.PadNavCheck, () => d.PadNavWarning.Visibility == Visibility.Visible
                    ? "When Settings closes, the controller will stop moving around VN Library (keyboard and mouse still work). You'll be asked first."
                    : "A plays, B goes back, X opens the game menu, Y shows details, LB / RB switch tabs, the right stick scrolls long text. Read only while VN Library is in front."),
                Toggle("return", "Return to launcher when a game closes", d.ReturnCheck, () => "Back on the same page and game. Stays behind if you're using another app."),
                Toggle("worder", "Keep game windows in order", d.WindowOrderCheck, () => "A game window left over VN Library or over the app you switched to is placed behind it."),
                new SetRow { Key = "overlaykey", Label = "Friends overlay: keyboard", Kind = SetKind.Choice, // v1.60.1
                    Options = () => d.OverlayKeyBox.Items.Cast<ComboBoxItem>().Select(i => i.Content as string ?? "").ToList(),
                    Index = () => d.OverlayKeyBox.SelectedIndex, Choose = i => d.OverlayKeyBox.SelectedIndex = i, Help = () => HintOf(d.OverlayHint) },
                new SetRow { Key = "overlaypad", Label = "Friends overlay: controller", Kind = SetKind.Choice,
                    Options = () => d.OverlayPadBox.Items.Cast<ComboBoxItem>().Select(i => i.Content as string ?? "").ToList(),
                    Index = () => d.OverlayPadBox.SelectedIndex, Choose = i => d.OverlayPadBox.SelectedIndex = i, Help = () => HintOf(d.OverlayHint) },
                new SetRow { Key = "profile", Label = _setGame is null ? "Controller profile" : $"Controller profile: {_setGame.Title}", Kind = SetKind.Action, Verb = "Open profile",
                    Run = () => { if (_setGame is { } g) OpenTvController(g, () => Dispatcher.BeginInvoke(() => { if (TvSettingsOpen) FocusSetRow("profile"); }, DispatcherPriority.Loaded)); },
                    Help = () => d.GameProfileText.Text, Visible = () => _setGame is not null },
            ]),
            new("screenshots", "Screenshots", () =>
            [
                new SetRow { Key = "shotkey", Label = "Screenshot shortcut", Kind = SetKind.Choice,
                    Options = () => d.ShotKeyBox.Items.Cast<ComboBoxItem>().Select(i => i.Content as string ?? "").ToList(),
                    Index = () => d.ShotKeyBox.SelectedIndex, Choose = i => d.ShotKeyBox.SelectedIndex = i, Help = () => HintOf(d.ShotKeyHint) },
                Toggle("shutter", "Shutter sound", d.ShutterCheck, () => "A short shutter sound when a screenshot is saved."),
            ]),
            new("steam", "Steam", () =>
            [
                new SetRow { Key = "steamfolder", Label = "Steam folder", Kind = SetKind.Action, Verb = "Choose folder", Run = () => Click(d.SteamChooseButton),
                    Value = () => S.Settings.SteamPathOverride is { Length: > 0 } o ? System.IO.Path.GetFileName(o.TrimEnd('\\')) : "Automatic", Help = () => d.SteamText.Text },
                new SetRow { Key = "steamauto", Label = "Use automatic detection", Kind = SetKind.Action, Verb = "Use automatic", Run = () => Click(d.ResetSteamButton),
                    Help = () => d.SteamText.Text, Visible = () => S.Settings.SteamPathOverride is { Length: > 0 } },
                new SetRow { Key = "steamplay", Label = "Play time", Kind = SetKind.Note, Help = () => d.SteamPlayText.Text, Value = () => d.SteamPlayText.Text },
            ]),
            new("phone", "Add from phone", PhoneSettingsRows), // v1.40 the Telegram inbox
            new("integrations", "Integrations", IntegrationRows), // v1.52 SteamGridDB key (moved out of Find a background)
            new("data", "Data", () =>
            [
                new SetRow { Key = "datafolder", Label = "Open data folder", Kind = SetKind.Action, Verb = "Open folder", Run = () => Click(d.OpenDataButton),
                    Help = () => $"{d.DataText.Text}\nLibrary, artwork, controller profiles, settings and logs." },
                new SetRow { Key = "log", Label = "Open log", Kind = SetKind.Action, Verb = "Open log", Run = () => Click(d.OpenLogButton), Help = () => "The log of this and earlier runs, in Notepad." },
                Toggle("exportart", "Include artwork in backups", d.ExportArtCheck, () => "Covers, banners and backgrounds go into the backup file too."),
                new SetRow { Key = "export", Label = "Export library", Kind = SetKind.Action, Verb = "Export", Run = () => Click(d.ExportButton), Enabled = () => d.ExportButton.IsEnabled,
                    Help = () => d.BackupStatus.Text is { Length: > 0 } st ? st : $"One file with your games' launcher data, saved to {SettingsWindow.BackupFolder}. Game installations and save files are not included." },
                new SetRow { Key = "import", Label = "Import library", Kind = SetKind.Action, Verb = "Choose backup", Run = () => PickSetBackup(d), Enabled = () => d.ImportButton.IsEnabled,
                    Help = () => d.BackupStatus.Text is { Length: > 0 } st ? st : "Choose a backup to preview. Nothing changes until you confirm." },
                new SetRow { Key = "about", Label = "About", Kind = SetKind.Note, Help = () => d.AboutText.Text, Value = () => d.AboutText.Text },
            ]),
            new("about", "About & updates", AboutRows), // v1.57 Check for updates (GitHub Releases)
        ];

        SetRow Toggle(string key, string label, CheckBox c, Func<string> help, Func<bool>? enabled = null) => new()
        {
            Key = key, Label = label, Kind = SetKind.Toggle, Get = () => c.IsChecked == true, Set = v => c.IsChecked = v, Help = help, Enabled = enabled ?? (() => true),
        };
        SetRow Radio(string key, string label, RadioButton[] group, string[] names, Func<string> help) => new()
        {
            Key = key, Label = label, Kind = SetKind.Choice, Options = () => names, Help = help,
            Index = () => Array.FindIndex(group, r => r.IsChecked == true),
            Choose = i => CheckOnly(group, i),
        };
        SetRow RadioList(string key, string label, Func<List<RadioButton>> group, Func<RadioButton, string> name, Func<string> help, Func<bool>? visible = null, Func<RadioButton, Brush?>? swatch = null) => new()
        {
            Key = key, Label = label, Kind = SetKind.Choice, Help = help, Visible = visible ?? (() => true),
            Options = () => group().Select(name).ToList(),
            Index = () => group().FindIndex(r => r.IsChecked == true),
            Choose = i => CheckOnly(group().ToArray(), i),
            Swatch = swatch is null ? null : i => group() is var g && i >= 0 && i < g.Count ? swatch(g[i]) : null,
        };
        static void CheckOnly(RadioButton[] group, int i)
        {
            if (i < 0 || i >= group.Length) return;
            group[i].IsChecked = true; // its Checked handler saves and applies
            for (int k = 0; k < group.Length; k++) if (k != i && group[k].IsChecked == true) group[k].IsChecked = false;
        }
    }

    private static void Click(ButtonBase b) { if (b.IsEnabled) b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)); }

    // ---------- Building the page ----------

    private void BuildSetCategories()
    {
        TvSetCats.Children.Clear(); _setCatButtons.Clear();
        for (int i = 0; i < _setSections.Count; i++)
        {
            int idx = i;
            var b = new Button { Style = (Style)FindResource("TvSetCat"), Content = new TextBlock { Text = _setSections[i].Title, TextTrimming = TextTrimming.CharacterEllipsis } };
            System.Windows.Automation.AutomationProperties.SetName(b, $"Settings section: {_setSections[i].Title}");
            b.Click += (_, _) => { ShowSetSection(idx); FocusSetRow(_setLastRow.GetValueOrDefault(_setSections[idx].Key)); };
            b.GotFocus += (_, _) => { if (_setSection != idx) ShowSetSection(idx); UpdateTvSetHelp(); };
            _setCatButtons.Add(b);
            TvSetCats.Children.Add(b);
        }
    }

    private void ShowSetSection(int idx)
    {
        _setSection = Math.Clamp(idx, 0, _setSections.Count - 1);
        _setPicker = null;
        var sec = _setSections[_setSection];
        _setLastSection = sec.Key;
        for (int i = 0; i < _setCatButtons.Count; i++) _setCatButtons[i].Tag = i == _setSection ? "open" : null;
        TvSetSectionTitle.Text = sec.Title;
        TvSetCrumb.Text = $"VN Library  /  Settings  /  {sec.Title}";
        _setRows = sec.Build();
        RebuildSetRows();
        TvSetScroll.ScrollToVerticalOffset(0);
    }

    private void RebuildSetRows()
    {
        TvSetRows.Children.Clear();
        foreach (var r in _setRows)
        {
            r.Ui = null;
            if (!r.Visible()) continue;
            TvSetRows.Children.Add(BuildSetRow(r));
        }
    }

    private bool InSetCats(DependencyObject? d) => d is not null && TvSetCats.IsAncestorOf(d);
    private SetRow? SetRowOf(DependencyObject? d) => d is null ? null : _setRows.FirstOrDefault(r => r.Ui is not null && (ReferenceEquals(r.Ui, d) || r.Ui.IsAncestorOf(d)));
    private List<SetRow> FocusableSetRows => _setRows.Where(r => r.Ui is { IsVisible: true } && r.Kind != SetKind.Note).ToList();

    private UIElement BuildSetRow(SetRow r, Action<SetRow>? onFocus = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = r.Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 24, 0) };
        grid.Children.Add(label);
        var value = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        TextBlock Arrow(string g, int dir)
        {
            var t = new TextBlock { Text = g, FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(dir < 0 ? 0 : 18, 0, dir < 0 ? 18 : 0, 0), Cursor = Cursors.Hand };
            t.MouseLeftButtonUp += (_, e) => { e.Handled = true; PadNavigator.SetFocus(r.Ui!); if (onFocus is null) AdjustSetRow(r, dir); else AdjustRefRow(r, dir); };
            return t;
        }
        switch (r.Kind)
        {
            case SetKind.Choice or SetKind.Toggle:
                r.Left = Arrow("◀", -1); r.Right = Arrow("▶", 1);
                r.ValueText = new TextBlock { MinWidth = 150, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                value.Children.Add(r.Left);
                if (r.Swatch is not null) { r.Dot = new Ellipse { Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }; value.Children.Add(r.Dot); }
                value.Children.Add(r.ValueText);
                value.Children.Add(r.Right);
                break;
            case SetKind.Slider:
                r.Left = Arrow("◀", -1); r.Right = Arrow("▶", 1);
                var track = new Grid { Width = 270, Height = 30, VerticalAlignment = VerticalAlignment.Center };
                r.Track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center };
                r.Fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                r.Fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                r.Thumb = new Ellipse { Width = 26, Height = 26, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                track.Children.Add(r.Track); track.Children.Add(r.Fill); track.Children.Add(r.Thumb);
                r.ValueText = new TextBlock { MinWidth = 96, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
                value.Children.Add(r.Left); value.Children.Add(track); value.Children.Add(r.ValueText); value.Children.Add(r.Right);
                break;
            case SetKind.Action:
                r.ValueText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("T_FFEADFD9"), Margin = new Thickness(0, 0, 18, 0) };
                r.Right = new TextBlock { Text = "▶", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
                value.Children.Add(r.ValueText); value.Children.Add(r.Right);
                break;
            case SetKind.Note:
                label.Foreground = (Brush)FindResource("T_FFEADFD9");
                label.FontSize = 22;
                label.Text = $"{r.Label}: {r.Value?.Invoke()}";
                label.Margin = new Thickness(0, 6, 0, 6);
                break;
        }
        var outer = new StackPanel();
        var b = new Button { Style = (Style)FindResource("TvSetRow"), Content = grid, Tag = "setrow" };
        if (r.Kind == SetKind.Note) { b.Focusable = false; b.Cursor = Cursors.Arrow; b.MinHeight = 0; }
        System.Windows.Automation.AutomationProperties.SetName(b, r.Label);
        b.Click += (_, _) => { if (r.Kind == SetKind.Note) return; if (onFocus is null) AcceptSetRow(r); else { PadNavigator.SetFocus(b); HandleTvRefinePad(NavCommand.Accept); } };
        b.GotFocus += (_, _) => { if (onFocus is not null) { b.BringIntoView(new Rect(0, -12, b.ActualWidth, b.ActualHeight + 24)); onFocus(r); return; } _setLastRow[_setSections[_setSection].Key] = r.Key; RevealSetRow(r); UpdateTvSetHelp(); };
        b.LostFocus += (_, _) => UpdateSetInlineHelp();
        r.Ui = b;
        outer.Children.Add(b);
        // Narrow page (Large UI): the help sits under the focused row instead of the right column.
        r.InlineHelp = new TextBlock { FontSize = 22, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(23, 8, 23, 14), Visibility = Visibility.Collapsed, Foreground = (Brush)FindResource("T_FFEADFD9") };
        outer.Children.Add(r.InlineHelp);
        UpdateSetRow(r);
        return outer;
    }

    private void UpdateSetRow(SetRow r)
    {
        if (r.Ui is null) return;
        r.Ui.IsEnabled = r.Enabled();
        switch (r.Kind)
        {
            case SetKind.Choice:
                var opts = r.Options!();
                int i = r.Index!();
                r.ValueText!.Text = i >= 0 && i < opts.Count ? opts[i] : "—";
                r.Left!.Opacity = i > 0 ? 1 : 0.3;
                r.Right!.Opacity = i < opts.Count - 1 ? 1 : 0.3;
                if (r.Dot is not null) { var sw = r.Swatch!(i); r.Dot.Fill = sw ?? (Brush)FindResource("AccentBrush"); }
                System.Windows.Automation.AutomationProperties.SetItemStatus(r.Ui, r.ValueText.Text);
                break;
            case SetKind.Toggle:
                r.ValueText!.Text = r.Get!() ? "On" : "Off";
                System.Windows.Automation.AutomationProperties.SetItemStatus(r.Ui, r.ValueText.Text);
                break;
            case SetKind.Slider:
                var rg = r.Range!;
                double k = rg.Maximum > rg.Minimum ? (rg.Value - rg.Minimum) / (rg.Maximum - rg.Minimum) : 0;
                double w = r.Track!.Parent is Grid g ? g.Width : 270;
                r.Fill!.Width = Math.Max(0, k * w);
                r.Thumb!.Margin = new Thickness(Math.Clamp(k * w - 13, -2, w - 24), 0, 0, 0);
                r.ValueText!.Text = $"{Math.Round(rg.Value)}{r.Unit}";
                r.Left!.Opacity = rg.Value > rg.Minimum ? 1 : 0.3;
                r.Right!.Opacity = rg.Value < rg.Maximum ? 1 : 0.3;
                System.Windows.Automation.AutomationProperties.SetItemStatus(r.Ui, r.ValueText.Text);
                break;
            case SetKind.Action:
                r.ValueText!.Text = r.Value?.Invoke() ?? "";
                break;
        }
    }

    /// <summary>After a change: rows may appear or go (Welcome opens, Background picture…); values elsewhere may follow.</summary>
    private void RefreshSetRows()
    {
        if (_setPicker is not null) return;
        var shown = _setRows.Where(r => r.Ui is not null).Select(r => r.Key).ToList();
        var want = _setRows.Where(r => r.Visible()).Select(r => r.Key).ToList();
        if (!shown.SequenceEqual(want))
        {
            var keep = SetRowOf(PadNavigator.FocusOf(this) as DependencyObject)?.Key;
            if (keep is not null) keep = UpdateRowFocus(keep, want); // v1.59 Update → Cancel → Restart now keep the controller on the flow
            RebuildSetRows();
            if (keep is not null) Dispatcher.BeginInvoke(() => FocusSetRow(keep), DispatcherPriority.Loaded);
        }
        else
        {
            var before = SetRowOf(PadNavigator.FocusOf(this) as DependencyObject);
            foreach (var r in _setRows) UpdateSetRow(r);
            // v1.61 a row that turned disabled under the controller (an action that is busy) drops WPF focus to the window: put it
            // on the nearest usable row, so the side panel and the next press still belong to this section
            if (before?.Ui is { IsEnabled: false }) Dispatcher.BeginInvoke(() => FocusSetRow(before.Key), DispatcherPriority.Loaded);
        }
        UpdateTvSetHelp();
    }

    private void FocusSetRow(string? key)
    {
        var rows = FocusableSetRows.Where(r => r.Ui!.IsEnabled).ToList();
        if (rows.Count == 0) rows = FocusableSetRows;
        var r = rows.FirstOrDefault(x => x.Key == key) ?? rows.FirstOrDefault();
        if (r?.Ui is null) { if (_setCatButtons.Count > 0) PadNavigator.SetFocus(_setCatButtons[_setSection]); QueueTvHints(); return; }
        PadNavigator.SetFocus(r.Ui);
        RevealSetRow(r);
        UpdateTvSetHelp();
        QueueTvHints();
    }

    /// <summary>Scrolls only as far as needed to show the whole focused row (and its outline, and its inline help when narrow).</summary>
    private void RevealSetRow(SetRow r)
    {
        if (r.Ui?.Parent is not FrameworkElement outer || !outer.IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!outer.IsVisible || !TvSetScroll.IsAncestorOf(outer)) return;
            var top = outer.TransformToAncestor(TvSetRows).Transform(new Point(0, 0)).Y + TvSetRows.Margin.Top;
            double pad = 10, h = outer.ActualHeight;
            double off = TvSetScroll.VerticalOffset, vh = TvSetScroll.ViewportHeight;
            if (top - pad < off) TvSetScroll.ScrollToVerticalOffset(Math.Max(0, top - pad));
            else if (top + h + pad > off + vh) TvSetScroll.ScrollToVerticalOffset(Math.Min(TvSetScroll.ScrollableHeight, top + h + pad - vh));
        }, DispatcherPriority.Loaded);
    }

    // ---------- Changing values ----------

    private void AdjustSetRow(SetRow r, int dir)
    {
        if (r.Ui is not { IsEnabled: true }) return;
        switch (r.Kind)
        {
            case SetKind.Choice:
                int n = r.Options!().Count, i = r.Index!();
                int to = Math.Clamp((i < 0 ? 0 : i) + dir, 0, n - 1);
                if (to == i) return;
                r.Choose!(to);
                Log.Info($"TV Settings: {r.Label} → {r.Options!()[to]}");
                break;
            case SetKind.Toggle:
                bool v = r.Get!();
                r.Set!(!v);
                Log.Info($"TV Settings: {r.Label} {(!v ? "on" : "off")}");
                break;
            case SetKind.Slider:
                var rg = r.Range!;
                double step = rg.SmallChange > 0 ? rg.SmallChange : 1;
                double nv = Math.Clamp(Math.Round((rg.Value + dir * step) / step) * step, rg.Minimum, rg.Maximum);
                if (nv == rg.Value) return;
                rg.Value = nv; // the slider's own handler applies and saves (the volume plays one Confirm when it rests)
                Log.Info($"TV Settings: {r.Label} {nv}{r.Unit}");
                break;
            default:
                return;
        }
        Cue(UiCue.Navigate, $"Settings value: {r.Label}");
        RefreshSetRows();
    }

    private void AcceptSetRow(SetRow r)
    {
        if (r.Ui is not { IsEnabled: true }) return;
        switch (r.Kind)
        {
            case SetKind.Toggle: AdjustSetRow(r, 1); break;
            case SetKind.Choice: OpenSetPicker(r.Label, r, r.Options!().Select((o, i) => (o, i == r.Index!(), (Action)(() => { r.Choose!(i); Log.Info($"TV Settings: {r.Label} → {o} (picker)"); }))).ToList()); break;
            case SetKind.Action:
                Log.Info($"TV Settings: {r.Label} ({r.Verb})");
                r.Run?.Invoke();
                Dispatcher.BeginInvoke(RefreshSetRows, DispatcherPriority.Background);
                break;
        }
    }

    // ---------- Pickers (choices, pictures, backups): a list in place of the rows; B returns to the row ----------

    private void OpenSetPicker(string title, SetRow from, List<(string Text, bool Current, Action Run)> items, string? message = null)
    {
        TvSetRows.Children.Clear();
        foreach (var r in _setRows) r.Ui = null;
        var buttons = new List<Button>();
        if (message is not null) TvSetRows.Children.Add(new TextBlock { Text = message, FontSize = 24, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(23, 6, 23, 18), Foreground = (Brush)FindResource("T_FFEADFD9") });
        foreach (var (text, current, run) in items)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (current)
            {
                var mark = new TextBlock { Text = "✓  Current", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
                mark.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                Grid.SetColumn(mark, 1); g.Children.Add(mark);
            }
            var b = new Button { Style = (Style)FindResource("TvSetRow"), Content = g, Tag = "setpick" };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{title}: {text}");
            b.Click += (_, _) => { run(); CloseSetPicker("chosen"); };
            b.GotFocus += (_, _) => UpdateTvSetHelp();
            buttons.Add(b);
            TvSetRows.Children.Add(b);
        }
        _setPicker = (title, from, buttons);
        TvSetSectionTitle.Text = title;
        TvSetScroll.ScrollToVerticalOffset(0);
        Cue(UiCue.Confirm, $"Settings picker: {title}");
        Log.Info($"TV Settings: picker '{title}' with {buttons.Count} choice(s)");
        Dispatcher.BeginInvoke(() =>
        {
            var first = buttons.FirstOrDefault(b => b.Content is Grid { Children.Count: > 1 }) ?? buttons.FirstOrDefault();
            if (first is not null) PadNavigator.SetFocus(first);
            UpdateTvSetHelp(); QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void CloseSetPicker(string why)
    {
        if (_setPicker is not { } p) return;
        _setPicker = null;
        TvSetSectionTitle.Text = _setSections[_setSection].Title;
        RebuildSetRows();
        Log.Info($"TV Settings: picker '{p.Title}' closed ({why})");
        if (why != "chosen") Cue(UiCue.Back, "Settings picker closed");
        Dispatcher.BeginInvoke(() => FocusSetRow(p.From.Key), DispatcherPriority.Loaded);
    }

    /// <summary>The form lists recent pictures as buttons in TV Mode (no file dialog from the couch); show them as a picker.</summary>
    private void PickSetPicture(SettingsWindow d, ButtonBase opener, string title)
    {
        var from = _setRows.First(r => r.Run is not null && r.Label == title);
        Click(opener);
        var picks = d.TvPicturePicks.Children;
        var buttons = picks.OfType<Button>().ToList();
        string? message = picks.OfType<TextBlock>().FirstOrDefault()?.Text;
        if (buttons.Count == 0 && message is null) { RefreshSetRows(); return; } // chosen at once (verification hook)
        OpenSetPicker(title, from, buttons.Select(b => ((b.Content as string) ?? "", false, (Action)(() => Click(b)))).ToList(), message ?? "Recent pictures, newest first:");
    }

    private void PickSetBackup(SettingsWindow d)
    {
        var from = _setRows.First(r => r.Key == "import");
        Click(d.ImportButton);
        if (_tvSettings is null) return; // chose at once (verification hook): Settings closed for the preview
        var buttons = d.BackupPicks.Children.OfType<Button>().ToList();
        OpenSetPicker("Import library", from, buttons.Select(b => ((b.Content as string) ?? "", false, (Action)(() => Click(b)))).ToList(), d.BackupStatus.Text);
    }

    // ---------- Help, hints, layout ----------

    private void TvSetBody_SizeChanged(object sender, SizeChangedEventArgs e) { if (TvSettingsOpen) LayoutTvSet(); }

    private bool SetNarrow => TvSetBody.ActualWidth is > 0 and < 1560 || S.Settings.TvUiSize == "Large";

    private void LayoutTvSet()
    {
        bool narrow = SetNarrow;
        TvSetHelpCol.Width = narrow ? new GridLength(0) : new GridLength(400);
        TvSetHelpDividerCol.Width = narrow ? new GridLength(0) : new GridLength(1.5);
        TvSetHelp.Visibility = TvSetHelpDivider.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        UpdateSetInlineHelp();
    }

    private void UpdateSetInlineHelp()
    {
        bool narrow = SetNarrow;
        var focus = PadNavigator.FocusOf(this) as DependencyObject;
        foreach (var r in _setRows)
        {
            if (r.InlineHelp is null) continue;
            bool on = narrow && r.Ui is not null && (ReferenceEquals(r.Ui, focus) || r.Ui.IsKeyboardFocused);
            r.InlineHelp.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) r.InlineHelp.Text = $"{r.Help()}   ({SetControlHint(r).Keys}  {SetControlHint(r).Action})";
        }
    }

    private (string Keys, string Action) SetControlHint(SetRow? r) => r?.Kind switch
    {
        SetKind.Slider => ("← →", r.Key == "volume" ? "Adjust volume" : "Adjust"),
        SetKind.Choice => ("← →", "Change  ·  A  All choices"),
        SetKind.Toggle => ("← →", "Turn on or off"),
        SetKind.Action => ("A", r.Verb),
        _ => ("", ""),
    };

    /// <summary>v1.61 the row the controller was last on in the open section (shown in the side panel when focus is nowhere).</summary>
    private SetRow? LastSetRow() =>
        _setSection >= 0 && _setSection < _setSections.Count && _setLastRow.GetValueOrDefault(_setSections[_setSection].Key) is { } k
            ? _setRows.FirstOrDefault(r => r.Key == k && r.Ui is not null) : null;

    private void UpdateTvSetHelp()
    {
        if (!TvSettingsOpen && _tvSettings is null) return;
        var f = PadNavigator.FocusOf(this) as DependencyObject;
        if (_setPicker is { } p)
        {
            TvSetHelpTitle.Text = p.Title;
            TvSetHelpText.Text = p.From.Help();
            TvSetHelpKeys.Text = "A"; TvSetHelpAction.Text = "Choose";
            TvSetHelpHint.Visibility = Visibility.Visible;
        }
        else if (InSetCats(f))
        {
            var sec = _setSections[_setSection];
            TvSetHelpTitle.Text = sec.Title;
            TvSetHelpText.Text = string.Join(" · ", _setRows.Where(r => r.Visible() && r.Kind != SetKind.Note).Select(r => r.Label).Take(8));
            TvSetHelpKeys.Text = "A"; TvSetHelpAction.Text = "Open section";
            TvSetHelpHint.Visibility = Visibility.Visible;
        }
        else if ((SetRowOf(f) ?? (f is null || ReferenceEquals(f, this) ? LastSetRow() : null)) is { } r)
        {
            // v1.61 also when focus has dropped to the window (a row that went busy): the section's last row keeps its panel current
            TvSetHelpTitle.Text = r.Label;
            TvSetHelpText.Text = r.Help();
            var (k, a) = SetControlHint(r);
            TvSetHelpKeys.Text = k; TvSetHelpAction.Text = a;
            TvSetHelpHint.Visibility = k.Length > 0 && r.Ui?.IsEnabled == true ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateSetInlineHelp();
    }

    /// <summary>Footer hints for the focused part of Settings (only what works there).</summary>
    private IEnumerable<(string Pad, string Key, string Text, Action Run)> TvSettingsHints()
    {
        var f = PadNavigator.FocusOf(this) as DependencyObject;
        if (_setPicker is not null)
        {
            yield return ("A", "Enter", "Choose", () => HandleTvSettingsPad(NavCommand.Accept));
            yield return ("", "↑/↓", "Move", () => { });
            yield return ("B", "Esc", "Close list", () => HandleTvSettingsPad(NavCommand.Back));
            yield break;
        }
        if (InSetCats(f))
        {
            yield return ("A", "Enter", "Open section", () => HandleTvSettingsPad(NavCommand.Accept));
            yield return ("", "↑/↓", "Move", () => { });
            yield return ("B", "Esc", "Close Settings", () => HandleTvSettingsPad(NavCommand.Back));
            yield break;
        }
        var r = SetRowOf(f);
        if (r?.Kind is SetKind.Slider or SetKind.Choice or SetKind.Toggle && r.Ui?.IsEnabled == true) yield return ("", "←/→", "Adjust", () => { });
        if (r?.Kind is SetKind.Choice && r.Ui?.IsEnabled == true) yield return ("A", "Enter", "All choices", () => HandleTvSettingsPad(NavCommand.Accept));
        if (r?.Kind is SetKind.Action && r.Ui?.IsEnabled == true) yield return ("A", "Enter", r.Verb, () => HandleTvSettingsPad(NavCommand.Accept));
        yield return ("", "↑/↓", "Move", () => { });
        if (TvSetScroll.ScrollableHeight > 1) yield return ("RS", "PgUp/PgDn", "Scroll", () => { });
        yield return ("B", "Esc", "Back", () => HandleTvSettingsPad(NavCommand.Back));
    }

    // ---------- Input ----------

    private void HandleTvSettingsPad(NavCommand cmd)
    {
        if (_tvSettings is not { } dlg) return;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (_setPicker is { } pk)
        {
            int at = pk.Items.FindIndex(b => ReferenceEquals(b, f));
            switch (cmd)
            {
                case NavCommand.Back or NavCommand.Left: CloseSetPicker("B"); break;
                case NavCommand.Accept: if (at >= 0) PadNavigator.Activate(pk.Items[at]); else if (pk.Items.Count > 0) PadNavigator.SetFocus(pk.Items[0]); break;
                case NavCommand.Up or NavCommand.Down:
                    if (pk.Items.Count == 0) break;
                    int to = Math.Clamp((at < 0 ? 0 : at) + (cmd == NavCommand.Down ? 1 : -1), 0, pk.Items.Count - 1);
                    PadNavigator.SetFocus(pk.Items[to]);
                    pk.Items[to].BringIntoView(new Rect(-10, -10, pk.Items[to].ActualWidth + 20, pk.Items[to].ActualHeight + 20));
                    break;
            }
            QueueTvHints();
            return;
        }
        if (InSetCats(f) || f is null || !TvSettingsPage.IsAncestorOf(f))
        {
            switch (cmd)
            {
                case NavCommand.Up or NavCommand.Down:
                    int to = Math.Clamp(_setSection + (cmd == NavCommand.Down ? 1 : -1), 0, _setCatButtons.Count - 1);
                    PadNavigator.SetFocus(_setCatButtons[to]);
                    break;
                case NavCommand.Accept or NavCommand.Right:
                    FocusSetRow(_setLastRow.GetValueOrDefault(_setSections[_setSection].Key));
                    break;
                case NavCommand.Back:
                    dlg.Finish(); // asks first when it would turn controller navigation off from the controller; saves; closes
                    return;
                case NavCommand.PrevTab or NavCommand.NextTab:
                    SwitchSetSection(cmd == NavCommand.NextTab ? 1 : -1, toRows: false);
                    break;
            }
            QueueTvHints();
            return;
        }
        var row = SetRowOf(f);
        switch (cmd)
        {
            case NavCommand.Up or NavCommand.Down:
            {
                var rows = FocusableSetRows;
                int at = row is null ? -1 : rows.IndexOf(row);
                int to = Math.Clamp(at + (cmd == NavCommand.Down ? 1 : -1), 0, rows.Count - 1);
                // skip disabled rows, but never past the ends
                int step = cmd == NavCommand.Down ? 1 : -1;
                while (to != at && to > 0 && to < rows.Count - 1 && !rows[to].Ui!.IsEnabled) to += step;
                if (to != at && rows[to].Ui is { } u) PadNavigator.SetFocus(u);
                else if (row is not null) RevealSetRow(row); // at the end: keep the whole row (and its outline) in view
                break;
            }
            case NavCommand.Left or NavCommand.Right:
                if (row?.Kind is SetKind.Choice or SetKind.Toggle or SetKind.Slider) AdjustSetRow(row, cmd == NavCommand.Right ? 1 : -1);
                else if (cmd == NavCommand.Left) PadNavigator.SetFocus(_setCatButtons[_setSection]); // an action row: Left goes to the sections
                break;
            case NavCommand.Accept:
                if (row is not null) AcceptSetRow(row);
                break;
            case NavCommand.Back:
                PadNavigator.SetFocus(_setCatButtons[_setSection]);
                break;
            case NavCommand.PrevTab or NavCommand.NextTab:
                SwitchSetSection(cmd == NavCommand.NextTab ? 1 : -1, toRows: true);
                break;
        }
        QueueTvHints();
    }

    private void SwitchSetSection(int dir, bool toRows)
    {
        int to = Math.Clamp(_setSection + dir, 0, _setSections.Count - 1);
        if (to == _setSection) return;
        ShowSetSection(to);
        Dispatcher.BeginInvoke(() =>
        {
            if (toRows) FocusSetRow(_setLastRow.GetValueOrDefault(_setSections[_setSection].Key));
            else PadNavigator.SetFocus(_setCatButtons[_setSection]);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Keys on the Settings page: Esc / Backspace go back one level like B; arrows move like the D-pad (values change).</summary>
    private bool TvSettingsKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.FocusedElement is TextBox) return key == Key.Escape && Do(NavCommand.Back);
        return key switch
        {
            Key.Escape or Key.Back => Do(NavCommand.Back),
            Key.Up => Do(NavCommand.Up), Key.Down => Do(NavCommand.Down), Key.Left => Do(NavCommand.Left), Key.Right => Do(NavCommand.Right),
            Key.Enter or Key.Space => Do(NavCommand.Accept),
            Key.PageUp or Key.PageDown => PageKeyScroll(key),
            _ => false,
        };
        bool Do(NavCommand c) { HandleTvSettingsPad(c); return true; }
    }
}
