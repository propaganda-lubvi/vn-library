using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.17 TV Mode polish: prompts that follow the last deliberate input (Xbox glyphs or keys), a footer that names what each
/// button really does, the on-demand Details panel (Y), and the search + reading-status filter on the TV Library.
/// </summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

    // ---------- Last deliberate input → prompts ----------

    /// <summary>Show controller prompts (true) or keyboard and mouse prompts (false).</summary>
    private bool _tvPadPrompts = true;
    /// <summary>Cursor position when controller prompts were last chosen; the pointer must really move away to switch back.</summary>
    private POINT? _tvCursorAnchor;
    private const int PointerSwitchDistance = 40; // px: a nudged mouse or a layout change under the cursor doesn't count

    private void InitTvPolish()
    {
        // v1.29: the synopsis fades where text continues, and the thin indicator follows the scroll (Read more).
        TvDetailsScroll.ScrollChanged += (_, _) => { if (TvDetailsOpen) UpdateTvReadMask(); };
        // A new window or TV UI size: the backdrop, the synopsis fit and the filmstrip window follow.
        TvDetails.SizeChanged += (_, e) =>
        {
            if (!TvDetailsOpen || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) + Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1) return;
            Dispatcher.BeginInvoke(() => { if (!TvDetailsOpen) return; LayoutTvDetailsBackdrop(); FitTvAbout(); FollowTvStrip(_tvStripFocus, animate: false); }, DispatcherPriority.Loaded);
        };
        _pad.CommandReceived += (cmd, source) => { if (_tv) SetTvPrompts(true, $"controller {cmd} ({source})"); };
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => { if (_tv && !IsModifierOnly(e)) SetTvPrompts(false, $"key {e.Key}"); }), true);
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => { if (_tv) SetTvPrompts(false, "mouse button"); }), true);
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => { if (_tv) SetTvPrompts(false, "mouse wheel"); }), true);
        PreviewMouseMove += (_, _) =>
        {
            if (!_tv || !_tvPadPrompts || !GetCursorPos(out var p)) return;
            if (_tvCursorAnchor is not { } a) { _tvCursorAnchor = p; return; }
            if (Math.Abs(p.X - a.X) + Math.Abs(p.Y - a.Y) > PointerSwitchDistance) SetTvPrompts(false, "mouse moved");
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (!_tv) return;
            if (e.PropertyName is nameof(MainViewModel.SearchText) or nameof(MainViewModel.Filter)) UpdateTvFilterBar();
        };
        ((System.Collections.Specialized.INotifyCollectionChanged)_vm.View).CollectionChanged += (_, _) => { if (_tv) QueueTvListRefresh(); };
    }

    private static bool IsModifierOnly(KeyEventArgs e) =>
        (e.Key == Key.System ? e.SystemKey : e.Key) is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    /// <summary>Starting TV Mode: prompts for whatever was used last (the controller unless a key or the mouse started it).</summary>
    private void InitTvPrompts()
    {
        var dev = InputManager.Current.MostRecentInputDevice;
        _tvPadPrompts = _pad.PadMode || dev is not (KeyboardDevice or MouseDevice);
        _tvCursorAnchor = GetCursorPos(out var p) ? p : null;
        UpdateTvGlyphs();
        Log.Info($"TV prompts: {(_tvPadPrompts ? "controller" : "keyboard and mouse")} (on entry)");
    }

    private void SetTvPrompts(bool pad, string why)
    {
        if (pad) _tvCursorAnchor = GetCursorPos(out var p) ? p : null;
        if (_tvPadPrompts == pad) return;
        _tvPadPrompts = pad;
        Log.Info($"TV prompts: {(pad ? "controller" : "keyboard and mouse")} ({why})");
        UpdateTvGlyphs();
        if (AlOpen) AlFoot();          // v1.82.1 the Add local game page's own footer and prompts (Change match: Enter / F2 vs A)
        if (TvPickOpen) TpFoot();      // v1.82.1 the TV picker's footer
        QueueTvHints();
    }

    /// <summary>Header and footer switch together: bumpers on the tabs (controller) or the Esc key on Desktop Mode (keyboard).</summary>
    private void UpdateTvGlyphs()
    {
        // v1.22: the bumper glyphs sit on the tab each bumper goes to (Library ↔ Continue ↔ Want to read).
        bool onLibrary = _tvPage == LibraryPage.Library, onContinue = _tvPage == LibraryPage.Continue, onWant = _tvPage == LibraryPage.WantToRead;
        UpdateTvTabGlyphs(); // v1.27 five tabs: LB / RB on the neighbouring tabs
        UpdateTvShotTabGlyphs(); // v1.33 Gallery View: LB / RB on the screenshot sources
        TvEscGlyph.Content = _tvPadPrompts ? null : KeyGlyph("F11", 0.85); // v1.43 Esc is Back now; F11 still leaves TV Mode
        UpdateWindowGlyph(); // v1.61.2 only with Controller hints on
        TvWantMoreGlyph.Content = _tvPadPrompts ? PadGlyph("X", 0.8) : null;
        _ = (onLibrary, onContinue, onWant);
    }

    // ---------- Glyphs ----------

    private static readonly Color XboxA = Color.FromRgb(0x3F, 0xA3, 0x3A), XboxB = Color.FromRgb(0xD8, 0x3A, 0x34),
        XboxX = Color.FromRgb(0x2B, 0x7B, 0xD6), XboxY = Color.FromRgb(0xE8, 0xB4, 0x16);

    /// <summary>Xbox-style prompt: a round, coloured A/B/X/Y badge, or a compact bumper for LB/RB.</summary>
    private static FrameworkElement PadGlyph(string button, double scale = 1)
    {
        if (button is "LB" or "RB" or "LT" or "RT")
        {
            // A bumper: wide, flat, rounded more on the outer top corner (like the shoulder button itself). v1.75 a trigger: rounded on top.
            var r = button switch { "LB" => new CornerRadius(13, 6, 5, 5), "RB" => new CornerRadius(6, 13, 5, 5), _ => new CornerRadius(12, 12, 5, 5) };
            return new Border
            {
                Width = 46 * scale, Height = 28 * scale, CornerRadius = r, Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x34, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = button, FontSize = 14 * scale, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
        }
        if (button is "RS" or "LS")
        {
            // v1.21 a thumbstick: a dark round cap with a concave ring and the stick's name, with up / down notches.
            var cap = new Grid { Width = 40 * scale, Height = 40 * scale };
            cap.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(20 * scale), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x34, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
            });
            cap.Children.Add(new Border { Margin = new Thickness(6 * scale), CornerRadius = new CornerRadius(14 * scale), BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1) });
            cap.Children.Add(new TextBlock { Text = button, FontSize = 13 * scale, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var arrows = new System.Windows.Shapes.Path
            {
                // v1.35 LS (screenshots): left / right notches; RS (scrolling): up / down
                Data = Geometry.Parse(button == "LS" ? "M 4,0 L 0,4 L 4,8 Z M 30,0 L 34,4 L 30,8 Z" : "M 0,4 L 4,0 L 8,4 Z M 0,30 L 8,30 L 4,34 Z"), Fill = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2 * scale, 0, 0),
                RenderTransform = new ScaleTransform(scale * 1.05, scale * 1.05), RenderTransformOrigin = new Point(0.5, 0.5),
            };
            cap.Children.Add(arrows);
            return cap;
        }
        if (button == "⧉")
        {
            // v1.77 the View button: a small dark round button with two overlapping windows, like on the controller
            return new Border
            {
                Width = 36 * scale, Height = 36 * scale, CornerRadius = new CornerRadius(18 * scale), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x34, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = "⧉", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 16 * scale, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1 * scale, 0, 0) },
            };
        }
        if (button == "≡")
        {
            // v1.20 the Menu (Start) button: a small dark round button with three lines, like on the controller.
            return new Border
            {
                Width = 36 * scale, Height = 36 * scale, CornerRadius = new CornerRadius(18 * scale), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x34, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 * scale, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
        }
        if (button is "▲" or "▼" or "◀" or "▶" or "◀▶" or "✛")
        {
            // v1.58 a D-pad direction (Minimal's Up for Browse, Left / Right for titles, framing buttons): a neutral rounded cap with the arrow
            return new Border
            {
                MinWidth = 36 * scale, Height = 36 * scale, CornerRadius = new CornerRadius(9 * scale), Padding = new Thickness(6 * scale, 0, 6 * scale, 0), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x34, 0x36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = button, FontSize = 14 * scale, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
        }
        var c = button switch { "A" => XboxA, "B" => XboxB, "X" => XboxX, _ => XboxY };
        return new Border
        {
            Width = 36 * scale, Height = 36 * scale, CornerRadius = new CornerRadius(18 * scale), Background = new SolidColorBrush(c),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1.5),
            Child = new TextBlock
            {
                Text = button, FontSize = 19 * scale, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = button == "Y" ? new SolidColorBrush(Color.FromRgb(0x2A, 0x20, 0x00)) : Brushes.White, Margin = new Thickness(0, 0, 0, 1),
            },
        };
    }

    /// <summary>A keycap: one glyph per key ("Menu", "Ctrl+Tab" and "Esc" are each a single cap).</summary>
    private static FrameworkElement KeyGlyph(string key, double scale = 1) => new Border
    {
        MinWidth = 36 * scale, Height = 34 * scale, CornerRadius = new CornerRadius(7 * scale), Padding = new Thickness(10 * scale, 0, 10 * scale, 2 * scale),
        Background = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(1, 1, 1, 2.5),
        Child = key == "Menu"
            ? new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 * scale, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7 * scale, 0) },
                    new TextBlock { Text = "Menu", FontSize = 15 * scale, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                },
            }
            : new TextBlock { Text = key, FontSize = 15 * scale, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
    };

    // ---------- Footer ----------

    private sealed record TvHint(string Pad, string Key, string Text, Action Run);
    private string? _hintsLogged;

    /// <summary>The buttons that act on what has focus, each labelled with what it really does. Clicking a hint does the same.</summary>
    private void UpdateTvHints()
    {
        if (!_tv) return;
        bool pad = _tvPadPrompts;
        var f = Keyboard.FocusedElement as FrameworkElement ?? PadNavigator.FocusOf(this) as FrameworkElement;
        var hints = new List<TvHint>();
        void Add(string p, string k, string text, Action run) => hints.Add(new TvHint(p, k, text, run));
        Action Cmd(NavCommand c) => () => HandleTvPad(c);

        if (TvWelcomeOpen) // v1.26 welcome screen
        {
            Add("A", "Enter", "Start", () => LeaveTvWelcome("footer"));
            Add("≡", "", "Start", () => LeaveTvWelcome("footer"));
        }
        else if (FrameEditorOpen) // v1.31 artwork framing
        {
            foreach (var (hp, hk, ht, hr) in FrameHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (OskOpen) // v1.25 on-screen keyboard
        {
            Add("A", "", "Type", () => HandleOskPad(NavCommand.Accept));
            Add("X", "Backspace", "Delete", () => HandleOskPad(NavCommand.Menu));
            Add("Y", "Space", "Space", () => HandleOskPad(NavCommand.Details));
            Add("≡", "Enter", "Done", () => HandleOskPad(NavCommand.Window));
            Add("B", "Esc", OskKeepsOnBack ? "Close keyboard" : "Cancel", () => HandleOskPad(NavCommand.Back));
        }
        else if (PosterEditOpen && !TvSheetOpen) // v1.53 poster editor
        {
            foreach (var (hp, hk, ht, hr) in PosterEditHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (BgPreviewOpen && !TvSheetOpen && _bgFind is { CropMode: true } cropf) // v1.58 Crop
        {
            foreach (var (hp, hk, ht, hr) in BgCropHints(cropf)) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (BgPreviewOpen && !TvSheetOpen && _bgFind is { FramingMode: true } bgf) // v1.52 Adjust framing
        {
            if (bgf.Framing.Fit != ArtFit.Fit) Add(pad ? "LS" : "", "Arrows", pad ? "Move picture" : "Move", () => { }); // v1.55 Fit doesn't move (v1.58 the stick moves it; the D-pad picks buttons)
            if (pad) Add("✛", "", "Buttons", () => { });
            Add("LB", "−", "Zoom out", () => HandleBgPreviewPad(NavCommand.PrevTab));
            Add("RB", "+", "Zoom in", () => HandleBgPreviewPad(NavCommand.NextTab));
            Add("Y", "F", bgf.Framing.Fit switch { ArtFit.Fill => "Fit whole image", ArtFit.Fit => "Soft extend", _ => "Fill" }, () => HandleBgPreviewPad(NavCommand.Details)); // v1.53 three fits
            Add("X", "R", "Reset", () => HandleBgPreviewPad(NavCommand.Menu));
            // v1.55 A presses the toolbar button that has focus (a click put it there), else Done
            Add("A", "Enter", f is Button fb && _bgPvFrameButtons?.IsAncestorOf(fb) == true ? System.Windows.Automation.AutomationProperties.GetName(fb) : "Done", () => HandleBgPreviewPad(NavCommand.Accept));
            Add("B", "Esc", "Cancel", () => HandleBgPreviewPad(NavCommand.Back));
        }
        else if (AlOpen && !TvSheetOpen && !OskOpen) AlTvHints(Add); // v1.82 Add local game
        else if (TvPickOpen && !TvSheetOpen && !OskOpen) TpTvHints(Add); // v1.82.1 TV picker
        else if (AgOpen && !TvSheetOpen && !OskOpen) AgHints(Add); // v1.76 Add games drawer
        else if (CnOpen && !TvSheetOpen && !OskOpen) CnHints(Add); // v1.75 New collection panel
        else if (PanelOpen && !TvSheetOpen && !OskOpen && _panel is { } pnl) // v1.62 Add from Steam / Quick Search
        {
            Add("A", "Enter", PanelHintAccept(), () => PanelPad(NavCommand.Accept));
            if (pnl.OnToggle is not null) Add("Y", "Space", "Check", () => PanelPad(NavCommand.Details));
            if (pnl.ChipsCycle) Add("LB / RB", "", "Filter", () => { });
            if (pnl.OnMenu is not null) Add("≡", "Ctrl+Enter", "Add", () => PanelPad(NavCommand.Window)); // v1.63 Start (was X)
            Add("B", "Esc", "Close", () => PanelPad(NavCommand.Back));
        }
        else if (MediaOpen && !TvSheetOpen) // v1.59 trailer player / news reader
        {
            var mf = PadNavigator.FocusOf(this) as FrameworkElement;
            if (_mFullscreen) { Add("A", "Space", _mPaused ? "Play" : "Pause", () => HandleMediaPad(NavCommand.Accept)); Add("◀ ▶", "", "10 s", () => { }); Add("B", "Esc", "Show controls", () => HandleMediaPad(NavCommand.Back)); }
            else
            {
                Add("A", "Enter", mf is Button mb && _media!.IsAncestorOf(mb) ? System.Windows.Automation.AutomationProperties.GetName(mb) : "Select", () => HandleMediaPad(NavCommand.Accept));
                if (_mediaKind == "trailer" && !_mFailed) Add("LB / RB", "", "−10 s / +10 s", () => { });
                if (_mediaKind == "news") Add("▲ ▼", "", "Scroll", () => { });
                Add("B", "Esc", "Close", () => HandleMediaPad(NavCommand.Back));
            }
        }
        else if (BgPreviewOpen && !TvSheetOpen) // v1.51 background preview
        {
            Add("A", "Enter", "Select", () => HandleBgPreviewPad(NavCommand.Accept));
            if (_bgFind is { PvState: "ready", WithUi: var ui }) Add("Y", "", ui ? "Hide interface" : "Show with interface", () => HandleBgPreviewPad(NavCommand.Details));
            Add("B", "Esc", "Back", () => HandleBgPreviewPad(NavCommand.Back));
        }
        else if (BgWebOpen && !TvSheetOpen) // v1.51 web image search (the page itself: mouse)
        {
            Add("A", "", "Toolbar", () => HandleBgWebPad(NavCommand.Accept));
            if (_bgFind?.WebPick is not null) Add("Y", "", "Use selected image", () => HandleBgWebPad(NavCommand.Details));
            Add("B", "", "Back to picker", () => HandleBgWebPad(NavCommand.Back));
        }
        else if (BgResultsOpen && !TvSheetOpen) // v1.50 background search results
        {
            var bf = PadNavigator.FocusOf(this) as FrameworkElement;
            bool onHit = bf is { Tag: "bghit" }, onBar = bf is not null && _bgToolbar?.IsAncestorOf(bf) == true;
            Add("A", "Enter", onHit ? "Preview full screen" : bf is Button bb && !BgChooserShown ? System.Windows.Automation.AutomationProperties.GetName(bb) : "Choose", () => HandleBgResultsPad(NavCommand.Accept));
            if (!BgChooserShown) Add("≡", "Tab", onBar ? "Back to results" : "Toolbar", () => HandleBgResultsPad(NavCommand.Window)); // v1.55 the toolbar from any result
            Add("B", "Esc", BgChooserShown ? "Back to search" : _bgFind is { SgdbPickedByUser: true, Choices.Count: > 1 } ? "Back to games" : "Back to search", () => HandleBgResultsPad(NavCommand.Back));
        }
        else if (NoteOverlay.Visibility == Visibility.Visible)
        {
            Add("A", "", "Select", Cmd(NavCommand.Accept));
            if (!pad) Add("", "Ctrl+Enter", "Save note", () => CloseNoteEditor(save: true));
            Add("B", "Esc", "Cancel", () => CloseNoteEditor(save: false));
        }
        else if (ShuffleOpen)
        {
            // v1.24 Pick something
            Add("A", "Enter", "Choose", Cmd(NavCommand.Accept));
            Add("B", "Esc", "Close", () => CloseShuffle("footer"));
        }
        else if (!TvSheetOpen && !TvDetailsOpen && !GsDetailsOpen && !ProfileOpen && WallHints(f, (p, k, t, r) => { if (t.Length == 0) return; if (!pad && k.Length == 0) return; Add(pad ? p : "", pad && p.Length > 0 ? "" : k, t, r); })) { } // v1.56 the Wallpaper view
        else if (GsDetailsOpen && !TvSheetOpen && f is not (MenuItem or ComboBoxItem)) // v1.45 Game Details
        {
            foreach (var (hp, hk, ht, hr) in GsDetailsHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (GsPageShown && !TvSheetOpen && f is not null && _gsRoot!.IsAncestorOf(f)) // v1.45 Want to play / Discover games
        {
            foreach (var (hp, hk, ht, hr) in GsPageHints(f)) { if (!pad && hk.Length == 0) continue; if (ht.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (SeriesOpen && !TvSheetOpen && f is not (MenuItem or ComboBoxItem))
        {
            // v1.38 Series shelf
            Add("A", "Enter", "Choose", Cmd(NavCommand.Accept));
            Add("Y", "I", "Details", Cmd(NavCommand.Details));
            Add("B", "Esc", "Back", Cmd(NavCommand.Back));
        }
        else if (ProfileOpen && !TvSheetOpen && f is not (MenuItem or ComboBoxItem))
        {
            // v1.43 My Profile
            foreach (var (hp, hk, ht, hr) in ProfileHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (TvDdOpen && !TvSheetOpen && f is not (MenuItem or ComboBoxItem))
        {
            // v1.30 Discover details
            foreach (var (hp, hk, ht, hr) in TvDdHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (TvVsOpen && !TvSheetOpen) // v1.40 Search VNDB
        {
            foreach (var (hp, hk, ht, hr) in TvVsHints(f)) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (TvRefineOpen)
        {
            // v1.30 Discover Refine
            foreach (var (hp, hk, ht, hr) in TvRefineHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (DiscoverOpen && !TvDetailsOpen && f is not ComboBoxItem && !TvSheetOpen && !(f is not null && TvHeader.IsAncestorOf(f)))
        {
            // v1.24 Discover page (v1.27 a tab with a poster strip)
            foreach (var (hp, hk, ht, hr) in TvDiscoverBrowseHints(f)) Add(hp, hk, ht, hr); // v1.34 the browse screen
            bool top = f is not null && TvDiscoverInStrip(f);
            if (pad) Add("B", "", top ? "Tabs" : "Back", Cmd(NavCommand.Back));
            else Add("", "Esc", top ? "Desktop Mode" : "Back", Cmd(NavCommand.Back));
        }
        else if (TvCollectionsOpen && !TvDetailsOpen && !TvSheetOpen && !(f is not null && TvHeader.IsAncestorOf(f)))
        {
            // v1.24 My Collections
            Add("A", "Enter", f?.Tag switch
            {
                "colmanage" => "Manage collections", "colnew" => "New collection", "colsort" => $"Sort by {(CollectionOrder.Parse(S.Settings.CollectionSort) == CollectionOrder.ByName ? "newest first" : "name")}",
                "colsmart" => _tvSmartOpen ? "Hide smart collections" : "Show smart collections",
                "colmore" => "Collection menu", "colopen" => "Open", "colrename" => "Rename", // v1.83.1 the selected collection's header actions
                _ => "Show its games",
            }, Cmd(NavCommand.Accept));
            if (f?.DataContext is CollectionTile) Add("Y", "I", "Collection menu", Cmd(NavCommand.Details)); // v1.29
            if (pad) Add("B", "", "Exit TV Mode…", Cmd(NavCommand.Back)); // v1.27 a tab like the others
            else Add("", "Esc", "Desktop Mode", () => ExitTvMode("footer"));
        }
        else if (TvSettingsOpen && f is not (ComboBoxItem or MenuItem) && !TvControllerOpen)
        {
            // v1.30 native Settings page: only what works on the focused part (sections, a value row, an action, a picker)
            foreach (var (hp, hk, ht, hr) in TvSettingsHints()) Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr);
        }
        else if (TvControllerOpen && f is not ComboBoxItem)
        {
            // v1.24 controller settings page
            Add("A", "Enter", f is CheckBox or RadioButton ? "Select" : "Choose", Cmd(NavCommand.Accept));
            Add("B", "Esc", "Cancel", () => _tvCtl?.Cancel());
        }
        else if (f is MenuItem or ComboBoxItem)
        {
            Add("A", "Enter", "Choose", () => { if (f is MenuItem mi) PadNavigator.Activate(mi); });
            Add("B", "Esc", "Close menu", CloseOpenMenus);
        }
        else if (PickerOverlay.Visibility == Visibility.Visible)
        {
            // v1.18 picker: what A does on the focused control, Y for a result's details, B closes.
            string tag = f?.Tag as string ?? "";
            var row = f?.DataContext as PickRowViewModel;
            string? a = tag switch
            {
                "pshow" => "Details",
                "pplay" or "splay" => "Play",
                "pqueue" or "squeue" => row?.IsQueued == true ? "Remove from Play Next" : "Add to Play Next",
                "psurprise" => "Surprise me",
                "sagain" => "Pick again",
                "preset" => "Reset filters",
                "prelax" => "Loosen this filter",
                "pupdate" => "Update from VNDB",
                "pclose" => "Close",
                _ when tag.StartsWith("pf-") => "Choose",
                _ => null,
            };
            if (a is not null) Add("A", "Enter", a, Cmd(NavCommand.Accept));
            if (row is not null && PickList.IsAncestorOf(f!) && tag != "pshow") Add("Y", "", "Details", () => HandlePickerPad(NavCommand.Details));
            Add("B", "Esc", "Close picker", () => ClosePicker("footer"));
        }
        else if (FramingActive) // v1.44.2 framing a profile picture
        {
            foreach (var (hp, hk, ht, hr) in FramerHints()) { if (!pad && hk.Length == 0) continue; Add(pad ? hp : "", pad && hp.Length > 0 ? "" : hk, ht, hr); }
        }
        else if (TvSheetOpen)
        {
            string choose = (f as Button) is { } fb && TvSheetRows.IsAncestorOf(fb) ? System.Windows.Automation.AutomationProperties.GetName(fb) : "";
            Add("A", "Enter", choose.Length is > 0 and <= 28 ? choose : "Choose", Cmd(NavCommand.Accept)); // v1.25: the real action when it's short
            if ((f as Button) is { } sfb && _sheetSide.TryGetValue(sfb, out var sideHint)) Add("", "→", sideHint.Name, () => HandleTvSheetPad(NavCommand.Right)); // v1.56
            if (_tvSheetShortcuts.ContainsKey("Y")) Add("Y", "I", "Details", Cmd(NavCommand.Details));
            if (_tvSheetShortcuts.ContainsKey("X")) Add("X", "Menu", "More actions", Cmd(NavCommand.Menu));
            if (_tvSheetName == "steam import" && _steamPick is { Selected.Count: > 0 } sp) Add("≡", "", $"Import {sp.Selected.Count}", () => SteamPickMenuImport("hint")); // v1.53
            Add("B", "Esc", _tvSheetBack is null ? "Close" : "Back", () => HandleTvSheetPad(NavCommand.Back)); // v1.22: sub-pages go back
        }
        else if (DetailsOverlay.Visibility == Visibility.Visible || DescriptionOverlay.Visibility == Visibility.Visible || ViewerOverlay.Visibility == Visibility.Visible
                 || OwnedWindows.OfType<Window>().Any(w => w.IsVisible))
        {
            if (DescriptionOverlay.Visibility == Visibility.Visible && TvCanStickScroll()) Add("RS", "PgUp/PgDn", "Scroll", () => { });
            if (ViewerOverlay.Visibility == Visibility.Visible) // v1.25 the viewer's own actions
            {
                if (!_viewerClean && ViewerToolbar.IsAncestorOf(f ?? this)) Add("A", "Enter", f is null ? "Choose" : System.Windows.Automation.AutomationProperties.GetName(f), Cmd(NavCommand.Accept));
                else if (!_viewerClean) Add("", "↓", ViewerUseBg.IsVisible ? "Picture actions" : "Copy / save", () => HandleViewerPad(NavCommand.Down));
                Add("Y", "H", _viewerClean ? "Show controls" : "Hide controls", () => HandleViewerPad(NavCommand.Details));
                if (!_viewerClean && ViewerArtwork.Visibility == Visibility.Visible) Add("≡", "", "Artwork actions", () => _ = OpenShotArtworkActions("hint")); // v1.59
                if (_viewerArtActions is not null && !_viewerClean) Add("≡", "", "Picture actions", () => OpenViewerArtActions("footer")); // v1.56 My Artwork
            }
            Add("B", "Esc", ViewerOverlay.Visibility == Visibility.Visible && _viewerClean ? "Show controls" : "Close", ViewerOverlay.Visibility == Visibility.Visible ? () => HandleViewerPad(NavCommand.Back) : CloseOverlays);
        }
        else if (TvDetailsOpen)
            AddTvDetailsHints(f, pad, Add); // v1.29 Details / Read more
        else
        {
            string tag = f?.Tag as string ?? "";
            bool onGame = TvGameOf(f) is not null;
            var qrow = f?.DataContext as PlayNextRowViewModel;
            string? a = tag switch
            {
                "play" or "cover" or "qplay" or "rcover" => "Play",
                "qposter" => (f!.DataContext as PlayNextRowViewModel)?.CanPlay == true ? "Play" : "Actions", // v1.27
                "qentry" => _tvQueueOpen ? "Hide Play Next" : _vm.PlayNext.Count > 0 ? "Show Play Next" : "Open Play Next", // v1.29
                "qup" => "Move earlier",
                "qdown" => "Move later",
                "qremove" => "Remove from Play Next",
                "pick" => "Pick from my library",
                "discover" => "Discover on VNDB",
                "wishlist" => "Open Want to read",
                "settings" => "Open Settings",
                "note" => (f!.DataContext as EntryViewModel)?.NoteActionText ?? "Note",
                "status" => "Set status",
                "details" => "Details",
                "browse" => "Browse Library",
                "add" => "Add a novel",
                "statusfilter" => "Choose status",
                "collections" => "Choose collection",
                "clearfilter" => "Clear search and status",
                "libsort" or "wsort" => "Choose sort", // v1.36
                "libview" or "wview" or "colview" or "qview" or "gsview" => "Choose view", // v1.56
                "allgames" => "Show all games",
                // v1.23 Want to read page
                "wcover" => WantPosterAction.OpensDetails(S.Settings.TvWantPosterAction) ? "Details" : "Choose", // v1.43 poster action
                "wprimary" => (f as Button) is not null ? TvWantPrimaryText.Text : null,
                "wrefresh" => TvWantRefreshText.Text,
                "wvndb" => "Open on VNDB",
                "wmore" => "Manage saved title",
                "wshots" => TvWantShotsText.Text, // v1.25
                "wdiscover" => "Discover on VNDB",
                "search" or "wsearch" => pad ? "Type (on-screen keyboard)" : null,
                "wsearchclear" => "Clear search", // v1.40
                "wvsearch" => "Search VNDB",
                "wphone" => "Added from phone",
                _ when ReferenceEquals(f, TvDesktopButton) => "Desktop Mode",
                "headsearch" => "Search", // v1.61.1 Muted Wallpaper
                "headfilters" => "Filters",
                "v8shelf" => "Open Menu", // v1.78 the shelf label
                "window" => "Window menu",
                "profile" => "My Profile", // v1.43
                "phonesync" or "gssync" => _gsSyncRunning ? null : "Sync from phone", // v1.46
                _ when IsTvTabButton(f) => TvTabOrder.First(t => ReferenceEquals(TvTabButton(t), f)) is var ft && ft == CurrentTvTab ? null : $"Open {TvTabName(ft)}", // v1.27
                _ => null,
            };
            if (a is not null) Add("A", "Enter", a, Cmd(NavCommand.Accept));
            if (tag is "rcover" && _railPosters.Count > 1) Add("", "←/→", "Browse", () => { }); // v1.29 the rail
            if (onGame && tag != "details") Add("Y", "I", "Details", Cmd(NavCommand.Details));
            if (onGame) Add("X", "Menu", tag == "qposter" ? "Move or remove" : "Game menu", Cmd(NavCommand.Menu));
            else if (tag == "qposter") Add("X", "Menu", "Move or remove", Cmd(NavCommand.Menu));
            if (_tvPage == LibraryPage.WantToRead && _want is not null && tag is "wcover" && !WantPosterAction.OpensDetails(S.Settings.TvWantPosterAction)) Add("Y", "I", "Details", Cmd(NavCommand.Details)); // v1.31 (v1.43 A says Details already)
            if (_tvPage == LibraryPage.WantToRead && _want is not null && tag is "wcover" or "wprimary" or "wrefresh" or "wvndb" or "wshots") Add("X", "Menu", "Manage saved title", Cmd(NavCommand.Menu)); // v1.25: same sheet as the button
            if (!pad && CurrentTvTab != TvTab.Discover) Add("", "Ctrl+Tab", TvTabName(TvTabOrder[TvTabIndex(CurrentTvTab) + 1]), Cmd(NavCommand.NextTab)); // v1.27 the next tab
            // (Controller: the tabs show LB / RB on the tab each one goes to, so the footer doesn't repeat them.)
            if (!pad && qrow is not null && tag != "qremove") Add("", "Del", "Remove", () => RemoveFromPlayNext(qrow.Id, "footer", refocus: true, tag));
            string back = _profTrip is { } trip && ProfTripHere(trip) && ProfTripTop(trip, f) ? "My Profile" : tag switch // v1.44.2 opened from My Profile
            {
                // v1.26: B in an opened collection goes back to its My Collections tile (TvBack), so say so.
                "cover" or "allgames" or "noresultsclear" when _tvPage == LibraryPage.Library && (_vm.HasActiveCollection || _tvColSub) => "My Collections",
                "note" or "status" or "details" => "Back to Play",
                _ when f is not null && TvQueueSection.IsAncestorOf(f) && _tvPage == LibraryPage.Continue => "Close Play Next", // v1.29
                "qentry" when _tvRecent.Count > 0 => "Back to games",
                "pick" or "discover" or "wishlist" => "Back to games",
                "wprimary" or "wrefresh" or "wvndb" or "wmore" => "Back to posters",
                "search" or "statusfilter" or "clearfilter" or "collections" or "allgames" or "libsort" => "Back to games",
                "wsort" or "wsearchclear" or "wvsearch" or "wphone" => "Back to posters", // v1.36
                "wsearch" => WantFiltering ? "Clear search" : "Back to posters", // v1.40
                "wcover" when WantFiltering => "Back to search",
                _ when ReferenceEquals(f, TvDesktopButton) || ReferenceEquals(f, TvWindowButton) || ReferenceEquals(f, TvSettingsButton) || ReferenceEquals(f, TvProfileButton) || IsTvTabButton(f) => DiscoverOpen ? "Back to Discover" : TvCollectionsOpen ? "Back to collections" : "Back to games",
                _ when MinTripHere => "Back to Minimal", // v1.58 a page opened from Browse
                _ => "Exit TV Mode…",
            };
            if (pad) Add("B", "", back, Cmd(NavCommand.Back));
            else if (tag == "search") Add("", "Esc", "Back to games", () => TvBack(f, true));
            else Add("", "Esc", back, () => TvBack(f, f is not null && TvRoot.IsAncestorOf(f) && f.IsVisible)); // v1.43 Esc = B (never leaves TV Mode)
            if (!pad && onGame && tag == "cover") Add("", "Ctrl+F", "Search", FocusTvSearch);
            // v1.20: minimize or exit with the controller alone (Menu ≡ opens the Window menu from anywhere).
            if (pad && tag != "window") { if (V8MenuWanted) Add("≡", "", "Menu", () => OpenLauncherMenu(null, "footer")); else Add("≡", "", "Minimize / Exit", () => OpenWindowMenu(null, "footer")); } // v1.78 the Menu drawer
        }

        // v1.32 Settings shows its hints inside its own surface (the page covers the footer row)
        var host = TvSettingsOpen && !TvControllerOpen && !TvSheetOpen ? TvSetHints : BgResultsOpen && !TvSheetOpen && !BgPreviewOpen && _bgHints is not null ? _bgHints : TvHints; // v1.55 the results page's own footer
        // v1.53 the footer (90 % opaque, above the pages) covered Settings' own hint row, so A / B there were barely visible; and in the
        // background preview it added a second A / Y / B strip under the preview's toolbar. It steps aside in both cases.
        TvFooter.Visibility = ReferenceEquals(host, TvSetHints) || BgPreviewOpen || PosterEditOpen || GameMenuOpen || BgResultsOpen || WallpaperViewerOpen || WallEditOpen || (TvSheetOpen && _sheetCardHints is { Visibility: Visibility.Visible }) ? Visibility.Hidden : Visibility.Visible; // v1.83 a sheet with its own hints (Quick menu)
        WallFooter(WallOn && _wallHost is { Visibility: Visibility.Visible } && !TvDetailsOpen && !TvSheetOpen && !TvSettingsOpen); // v1.57 compact over the Wallpaper view
        SyncMutedWall(); // v1.61.1 Muted Wallpaper (idempotent)
        SyncMinimalChrome(); // v1.58 Minimal: no hints bar (a contextual hint by the title instead)
        if (_minChromeApplied || _minLeaving) TvFooter.Visibility = Visibility.Collapsed;
        else if (_wallFooterCompact && TvFooter.Visibility == Visibility.Visible && !ControlGuide) TvFooter.Visibility = Visibility.Hidden; // v1.58.1 Wallpaper view: no hints bar (shortcuts unchanged; strip and caption sit lower) // v1.61.2 unless the control guide is on
        ApplyControlGuide(); // v1.61.2 off by default
        V8SyncFoot(); // v1.78 Discover / Want to read: the page footer
        SyncWallStatus(); // v1.58.1 the latest status as a compact pill while the hints bar is hidden
        TvHints.Children.Clear(); TvSetHints.Children.Clear(); _bgHints?.Children.Clear();
        foreach (var h in hints)
        {
            string glyph = pad ? h.Pad : h.Key;
            if (glyph.Length == 0) glyph = pad ? h.Key : h.Pad; // e.g. Ctrl+Enter has no controller button
            if (glyph.Length == 0) continue;
            host.Children.Add(HintView(glyph, h.Text, pad && h.Pad.Length > 0, h.Run));
        }
        string said = string.Join("; ", hints.Select(h => $"{(pad ? h.Pad : h.Key)}: {h.Text}"));
        System.Windows.Automation.AutomationProperties.SetHelpText(host, said);
        if (DebugHooks && said != _hintsLogged) { _hintsLogged = said; Log.Info($"Hints{(ReferenceEquals(host, TvSetHints) ? " (Settings surface)" : ReferenceEquals(host, _bgHints) ? " (results footer)" : "")}: {said}"); } // v1.32 verification
    }

    private FrameworkElement HintView(string glyph, string text, bool padGlyph, Action run)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(padGlyph ? PadGlyph(glyph) : KeyGlyph(glyph));
        var hintText = new TextBlock { Text = text, FontSize = 20, Margin = new Thickness(12, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        hintText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); // v1.50 follows the footer's own look (My Profile)
        row.Children.Add(hintText);
        var b = new Border { Child = row, Margin = new Thickness(0, 0, 34, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = text };
        // Mouse: the hint does what the button does (on press: the prompts may switch to keyboard glyphs right after).
        b.MouseLeftButtonDown += (_, e) => { e.Handled = true; Dispatcher.BeginInvoke(run, DispatcherPriority.Input); };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{glyph}: {text}");
        return b;
    }

    private void CloseOpenMenus()
    {
        if (Keyboard.FocusedElement is DependencyObject d && PadNavigator.FindAncestor<ContextMenu>(d) is { } cm) cm.IsOpen = false;
    }

    // ---------- Details panel (Y) ----------

    private bool TvDetailsOpen => TvDetails.Visibility == Visibility.Visible;
    /// <summary>v1.25: set while Details plays its close animation; running it finishes the close at once.</summary>
    private Action? _tvDetailsFinishClose;
    /// <summary>The control that opened the panel (game id, Tag, page): focus goes back to it on close.</summary>
    private (Guid Id, string Part, LibraryPage Page)? _tvDetailsFrom;
    private int _tvDetailsVersion, _tvShotsVersion;

    private void TvDetails_Click(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is { } vm) OpenTvDetails(vm, (sender as FrameworkElement)?.Tag as string ?? "details", "Details button");
    }
    private void TvDetailsPlay_Click(object sender, RoutedEventArgs e) { if (TvDetails.DataContext is EntryViewModel vm) Launch(vm, "TV Mode details"); }
    private void TvDetailsClose_Click(object sender, RoutedEventArgs e) => CloseTvDetails("Close button");

    /// <summary>Y / I on a game: open its details (or close them when open).</summary>
    private void ToggleTvDetails(FrameworkElement? f, string how)
    {
        if (TvDetailsOpen) { CloseTvDetails(how); return; }
        var vm = TvGameOf(f); // v1.18: Play Next rows too (not a deleted game's row)
        if (vm is null) { Log.Info($"TV Mode: Details ({how}) ignored: no game has focus"); return; }
        OpenTvDetails(vm, f!.Tag as string ?? "play", how);
    }

    private EntryViewModel? _tvDetailsWatched;
    /// <summary>v1.20: the screenshot source shown in TV Details, and the one the user picked (kept while the app runs).</summary>
    private ShotSource _tvShotSource = ShotSource.Vndb;
    private ShotSource? _tvShotChoice;
    private bool _tvSyncingShotTabs;

    private bool _tvDetailsOpenedOnce, _tvDetailsWarm;
    /// <summary>When the opening slide ends (Environment.TickCount64): decoded pictures wait until then, so the slide never stalls.</summary>
    private long _tvDetailsSettleAt;

    /// <summary>Run <paramref name="apply"/> once the panel has finished sliding in (at once if it already has).</summary>
    private void AfterTvDetailsSettled(Action apply)
    {
        long wait = LegacyDetails ? 0 : _tvDetailsSettleAt - Environment.TickCount64;
        if (wait <= 0) { apply(); return; }
        var t = new DispatcherTimer(TimeSpan.FromMilliseconds(wait + 16), DispatcherPriority.Normal, (s, _) => { ((DispatcherTimer)s!).Stop(); apply(); }, Dispatcher);
        t.Start();
    }

    /// <summary>A picture that arrives after the panel is open fades in instead of popping.</summary>
    private void FadeInPicture(UIElement e)
    {
        if (!Animate) return;
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }
    /// <summary>Verification switch (VNLIBRARY_DEBUG_LEGACY_DETAILS=1): no pre-warm and no cached slide, for before/after timing.</summary>
    private static readonly bool LegacyDetails = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_LEGACY_DETAILS") == "1";

    private bool _ddWarm;

    /// <summary>
    /// v1.44 the same for the Want to read / Discover Details page (its templates, text and glow layers laid out once, invisibly, in
    /// one dispatcher operation while TV Mode is idle): the first Details open from a poster no longer pays for it.
    /// </summary>
    private void WarmDdPage()
    {
        if (_ddWarm || !_tv || TvDdOpen || TvRoot.ActualWidth <= 0 || LegacyDetails) return;
        _ddWarm = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TvDdPage.Opacity = 0;
        TvDdPage.Visibility = Visibility.Visible;
        TvDdPage.UpdateLayout();
        TvDdPage.Visibility = Visibility.Collapsed;
        TvDdPage.Opacity = 1;
        SeriesKnown(); // the saved series data (read on the first Details open otherwise: ~11 ms)
        RefreshProfileBackdrop(show: false, "TV Mode start"); // My Profile's processed background, ready before its first open
        Log.Info($"TV Mode: Want to read / Discover Details page prepared in {sw.Elapsed.TotalMilliseconds:0} ms");
    }

    /// <summary>
    /// v1.20: build the Details panel's visuals once, invisibly, shortly after TV Mode opens (templates, text layout, the glow
    /// shaders of its buttons), so the first real open costs the same as later ones. Done inside one dispatcher operation, so
    /// nothing is ever drawn and the page doesn't move.
    /// </summary>
    private void WarmTvDetails()
    {
        if (_tvDetailsWarm || !_tv || TvDetailsOpen || TvRoot.ActualWidth <= 0 || LegacyDetails) return;
        _tvDetailsWarm = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var vm = _vm.Selected ?? _vm.Entries.FirstOrDefault();
        TvDetails.DataContext = vm;
        _tvDescFull = TvDetailsDescription.Text = vm?.Description ?? "";
        TvDetails.Opacity = 0;
        TvDetails.Visibility = Visibility.Visible;
        TvDetails.UpdateLayout();
        TvDetails.Visibility = Visibility.Collapsed;
        TvDetails.DataContext = null;
        TvDetails.Opacity = 1;
        Log.Info($"TV Mode: details panel prepared in {sw.Elapsed.TotalMilliseconds:0} ms (first open stays smooth)");
    }

    /// <summary>
    /// v1.38 how long a page takes to open, from the action (<paramref name="sw"/> started there) to: the end of the
    /// synchronous work; the first frame WPF renders with the page in it ("visible": layout and render done, handed to the
    /// compositor); and the first moment the UI thread is free to take the next input after that frame ("ready"). Also the
    /// longest stretch the UI thread didn't answer in the first 700 ms and any single operation over 30 ms, named. One log
    /// line; no capture is involved.
    /// </summary>
    /// <summary>v1.44 named sections of one synchronous open (Want to read / Library Details): which part of the UI work took the time.
    /// Started by the open, read once by its log line; a section under 1 ms is folded into the next.</summary>
    internal static class PerfMarks
    {
        private static System.Diagnostics.Stopwatch? _sw;
        private static List<string>? _marks;
        private static double _last;
        private static (long, long, long, long) _pc;
        public static void Start() { _sw = System.Diagnostics.Stopwatch.StartNew(); _marks = []; _last = 0; _pc = VNLibrary.Core.Storage.PerfCounters.Snapshot(); }
        public static void Mark(string name)
        {
            if (_sw is null) return;
            double t = _sw.Elapsed.TotalMilliseconds;
            if (t - _last >= 1) _marks!.Add($"{name} {t - _last:0}");
            _last = t;
        }
        public static string Stop() { var r = (_marks is { Count: > 0 } m ? string.Join(", ", m) : "-") + PerfDelta(_pc); _sw = null; _marks = null; return r; }
    }

    /// <summary>v1.44 verification only: every UI-thread dispatcher operation that ran 25 ms or longer, logged with its method and
    /// priority (VNLIBRARY_DEBUG_SLOWOPS=1 and a debug window). Layout / render passes show as RenderMessageHandler.</summary>
    private void WatchSlowOperations()
    {
        if (!DebugHooks || Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_SLOWOPS") != "1") return;
        var started = new Dictionary<DispatcherOperation, long>();
        var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            double ms = VNLibrary.Core.Storage.PerfCounters.Ms(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            if (ms < 25) return;
            var d = method?.GetValue(e.Operation) as Delegate;
            Log.Info($"Slow UI operation: {d?.Method.DeclaringType?.Name}.{d?.Method.Name} @{e.Operation.Priority} {ms:0} ms");
        };
        Dispatcher.Hooks.OperationAborted += (_, e) => started.Remove(e.Operation);
        Log.Info("Debug: slow UI operations are logged (25 ms or more)");
    }

    /// <summary>v1.44 Want to read reads and preview-data.json saves since <paramref name="from"/> (empty when there were none).</summary>
    private static string PerfDelta((long WantReads, long WantTicks, long Saves, long SaveTicks) from)
    {
        var now = VNLibrary.Core.Storage.PerfCounters.Snapshot();
        long reads = now.WantReads - from.WantReads, saves = now.Saves - from.Saves;
        if (reads == 0 && saves == 0) return "";
        return $"; Want to read read {reads}× ({VNLibrary.Core.Storage.PerfCounters.Ms(now.WantTicks - from.WantTicks):0} ms)" +
               (saves > 0 ? $", preview data saved {saves}× ({VNLibrary.Core.Storage.PerfCounters.Ms(now.SaveTicks - from.SaveTicks):0} ms)" : "");
    }

    private void MeasureOpen(string what, System.Diagnostics.Stopwatch sw)
    {
        var pc0 = VNLibrary.Core.Storage.PerfCounters.Snapshot(); // v1.44 Want to read reads / preview-data saves during the open
        double sync = sw.Elapsed.TotalMilliseconds, ready = -1, worstGap = sync; // the synchronous work is itself a wait
        var slow = new List<string>();
        var started = new Dictionary<DispatcherOperation, double>();
        var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        DispatcherHookEventHandler onStart = (_, e) => started[e.Operation] = sw.Elapsed.TotalMilliseconds;
        DispatcherHookEventHandler onDone = (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            double ms = sw.Elapsed.TotalMilliseconds - t0;
            if (ms > PerfSlowMs) slow.Add($"{(method?.GetValue(e.Operation) as Delegate)?.Method.Name ?? "?"}@{e.Operation.Priority} {ms:0} ms at {t0:0}");
        };
        Dispatcher.Hooks.OperationStarted += onStart;
        Dispatcher.Hooks.OperationCompleted += onDone;
        // Responsiveness: a background thread asks the window to answer an empty message every 4 ms (answered whenever the UI
        // thread pumps messages, as it must for a key or controller press). The longest wait is the longest time the thread
        // could not have taken an input. The synchronous work before this point counts as the first such wait.
        nint hwnd = MainHandle;
        double worstAt = 0;
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        var pause0 = GC.GetTotalPauseDuration();
        var probe = Task.Run(() =>
        {
            while (sw.Elapsed.TotalMilliseconds < 780)
            {
                double t0 = sw.Elapsed.TotalMilliseconds;
                SendMessageTimeoutW(hwnd, 0 /* WM_NULL */, 0, 0, 0, 3000, out _);
                double waited = sw.Elapsed.TotalMilliseconds - t0;
                if (waited > worstGap) { worstGap = waited; worstAt = t0; }
                Thread.Sleep(4);
            }
        });
        // "Built": the first moment after WPF's layout + render pass for the page has run (an operation queued below Render
        // priority runs right after it). It doesn't need a display, so it also works with the screens asleep or on a test
        // desktop. "Presented" is the first frame the compositor asked for afterwards, when there is one.
        double built = -1;
        Dispatcher.BeginInvoke(() =>
        {
            built = sw.Elapsed.TotalMilliseconds;
            Dispatcher.BeginInvoke(() => ready = sw.Elapsed.TotalMilliseconds, DispatcherPriority.Input);
        }, DispatcherPriority.Loaded);
        // Finished from a thread timer at Normal priority (a dispatcher timer below Render priority can be starved while WPF
        // redraws continuously; no frame callback is used, because asking for one makes WPF render every frame).
        System.Threading.Timer? done = null;
        done = new System.Threading.Timer(_ => Dispatcher.BeginInvoke(() =>
        {
          try
          {
            done?.Dispose();
            _perfTimers.Remove(done!);
            Dispatcher.Hooks.OperationStarted -= onStart;
            Dispatcher.Hooks.OperationCompleted -= onDone;
            Log.Info($"Perf: {what}: synchronous work {sync:0} ms; page built at {built:0} ms; ready for input at {ready:0} ms; longest wait for the UI thread {worstGap:0} ms{(worstAt > 0 ? $" (from {worstAt:0} ms)" : " (the synchronous work)")}; GCs {GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}, paused {(GC.GetTotalPauseDuration() - pause0).TotalMilliseconds:0} ms{(slow.Count > 0 ? $"; slow: {string.Join(", ", slow)}" : "")}{PerfDelta(pc0)}");
          }
          catch (Exception ex) { Log.Error("Perf measurement failed", ex); }
        }, DispatcherPriority.Normal), null, 800, System.Threading.Timeout.Infinite);
        _perfTimers.Add(done); // rooted until it fires (a timer only its own callback refers to is collected)
    }

    private readonly HashSet<System.Threading.Timer> _perfTimers = new();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint timeoutMs, out nint result);
    /// <summary>Operations longer than this are named in the Perf line (VNLIBRARY_DEBUG_PERF_MS lowers it for profiling).</summary>
    private static readonly double PerfSlowMs = double.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_PERF_MS"), out var v) && v > 0 ? v : 30;

    /// <summary>
    /// Frame timing of a transition (logged): frames drawn during it, the longest gap between two frames, the first frame's
    /// delay, any UI-thread operation over 40 ms (named) and garbage collections meanwhile.
    /// </summary>
    private void MeasureTvTransition(string what, double uiMs, int durationMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double last = 0, worst = 0, firstFrame = -1;
        int frames = 0;
        var gaps = new List<int>();
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2); var pcw = VNLibrary.Core.Storage.PerfCounters.Snapshot(); // v1.44
        int bakes0 = ArtGlow.Bakes; double bakeMs0 = ArtGlow.BakeMs; // v1.38.3
        TimeSpan lastStamp = TimeSpan.Zero;
        // Any UI-thread operation over 40 ms meanwhile is named in the log (what blocked the slide).
        var slow = new List<string>();
        var started = new Dictionary<DispatcherOperation, double>();
        var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        DispatcherHookEventHandler onStart = (_, e) => started[e.Operation] = sw.Elapsed.TotalMilliseconds;
        // v1.38.2 per render pass: animation tick → Rendering event, Rendering → end of layout, end of layout → end of the pass
        // (drawing the changed visuals and handing them to the render thread). Passes over 25 ms are listed.
        double tTick = -1, tLayout = -1;
        var passes = new List<string>();
        EventHandler onLayout = (_, _) => { if (tTick >= 0) tLayout = sw.Elapsed.TotalMilliseconds; };
        LayoutUpdated += onLayout;
        DispatcherHookEventHandler onDone = (_, e) =>
        {
            if (!started.Remove(e.Operation, out var t0)) return;
            double end = sw.Elapsed.TotalMilliseconds, ms = end - t0;
            string name = (method?.GetValue(e.Operation) as Delegate)?.Method.Name ?? "?";
            if (ms > 40) slow.Add($"{name}@{e.Operation.Priority} {ms:0} ms at {t0:0}");
            if (name.Contains("RenderMessageHandler") && ms > 25 && tTick >= t0)
                passes.Add($"{t0:0}+{ms:0}(tick {tTick - t0:0}, layout {(tLayout >= tTick ? tLayout - tTick : 0):0}, draw/commit {end - (tLayout >= tTick ? tLayout : tTick):0})");
            if (name.Contains("RenderMessageHandler")) tTick = tLayout = -1;
        };
        Dispatcher.Hooks.OperationStarted += onStart;
        Dispatcher.Hooks.OperationCompleted += onDone;
        void OnRendering(object? s, EventArgs e)
        {
            if (e is RenderingEventArgs r) { if (r.RenderingTime == lastStamp) return; lastStamp = r.RenderingTime; }
            double now = sw.Elapsed.TotalMilliseconds;
            tTick = now;
            if (now > durationMs + 40)
            {
                // v1.38.2 the wait for this last tick counts too: a stall to past the slide's end used to read as a short gap
                if (firstFrame >= 0) { worst = Math.Max(worst, now - last); gaps.Add((int)Math.Round(now - last)); }
                CompositionTarget.Rendering -= OnRendering;
                Dispatcher.Hooks.OperationStarted -= onStart;
                Dispatcher.Hooks.OperationCompleted -= onDone;
                LayoutUpdated -= onLayout;
                Log.Info($"Timing: {what}{(LegacyDetails ? " [smoothing off]" : "")}: UI work {uiMs:0} ms, first frame after {firstFrame:0} ms, {frames} frames during the {durationMs} ms slide, longest frame gap {worst:0} ms, GCs {GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}; gaps {string.Join(" ", gaps)}{(slow.Count > 0 ? $"; slow: {string.Join(", ", slow)}" : "")}{(passes.Count > 0 ? $"; long passes: {string.Join(" ", passes)}" : "")}{(ArtGlow.Bakes > bakes0 ? $"; glow pictures made {ArtGlow.Bakes - bakes0} ({ArtGlow.BakeMs - bakeMs0:0.0} ms)" : "")}{PerfDelta(pcw)}");
                return;
            }
            if (firstFrame < 0) firstFrame = now;
            else { worst = Math.Max(worst, now - last); gaps.Add((int)Math.Round(now - last)); }
            last = now;
            frames++;
        }
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>Status, edition and play information (refreshed when they change while the panel is open).</summary>
    private void FillTvDetailsText(EntryViewModel vm)
    {
        AlSyncDetailsSettings(vm); // v1.82 Settings (the saved settings app) beside Play
        TvDetailsStatus.Text = vm.HasStatus ? vm.StatusText : "No status";
        TvDetailsEdition.Text = V5LibOn ? vm.DetailsEditionLineBesidePill : vm.DetailsEditionText; // v1.80 no "Steam" line over the "on Steam" pill
        if (V5LibOn) TvDetailsEdition.Visibility = TvDetailsEdition.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvDetailsPlayInfo.Text = vm.PlayInfoText ?? "Not played yet";
        if (_tvGallery) FillTvGalleryInfo(vm); // v1.32 Gallery View: total beside the status, last played on its own line
        System.Windows.Automation.AutomationProperties.SetName(TvDetailsPlayRow, $"Play information: {TvDetailsPlayInfo.Text}");
    }

    private void WatchTvDetails(EntryViewModel? vm)
    {
        if (_tvDetailsWatched is not null) _tvDetailsWatched.PropertyChanged -= OnTvDetailsVmChanged;
        _tvDetailsWatched = vm;
        if (vm is not null) vm.PropertyChanged += OnTvDetailsVmChanged;
    }

    private void OnTvDetailsVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not EntryViewModel vm || !TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
        FillTvDetailsText(vm);
        if (e.PropertyName == nameof(EntryViewModel.Store)) StoreArrivedInDetails(vm); // v1.58.1
        // A screenshot taken (or VNDB data arriving) while the panel is open: counts and tiles follow.
        if (e.PropertyName is nameof(EntryViewModel.PersonalThumbs) or nameof(EntryViewModel.ShotThumbs) or nameof(EntryViewModel.HasScreenshots))
        {
            PrepareTvShots(vm, keepSource: true);
            LoadTvShots(vm, _tvShotSource);
        }
    }

    // ---------- Screenshots: VNDB and My screenshots ----------

    /// <summary>Counts on both tabs (no file access) and the source that opens first.</summary>
    private void PrepareTvShots(EntryViewModel vm, bool keepSource = false)
    {
        int vndb = vm.Gallery.Count, mine = vm.Personal.Count, art = MyArtCount(vm);
        if (!keepSource) { _tvShotSource = ShotSourcePick.Default(vndb, mine, _tvShotChoice, art); _galPos.Clear(); } // v1.33 a new title starts at its first pictures
        TvShotCountVndb.Text = vndb.ToString();
        TvShotCountMine.Text = mine.ToString();
        System.Windows.Automation.AutomationProperties.SetName(TvShotTabVndb, $"Official screenshots, {vndb} (details)");
        TvMyArtCount.Text = art.ToString();
        System.Windows.Automation.AutomationProperties.SetName(TvMyArtTab, $"My Artwork, {art} (details)");
        System.Windows.Automation.AutomationProperties.SetName(TvShotTabMine, $"My screenshots, {mine} (details)");
        _tvSyncingShotTabs = true;
        TvShotTabVndb.IsChecked = _tvShotSource == ShotSource.Vndb;
        V5LibGallery(vndb, mine, art); // v1.75 empty sources have no tab
        TvShotTabMine.IsChecked = _tvShotSource == ShotSource.Mine;
        TvMyArtTab.IsChecked = _tvShotSource == ShotSource.Art;
        _tvSyncingShotTabs = false;
        UpdateTvShotTabGlyphs(); // v1.33
    }

    private void TvShotTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_tvSyncingShotTabs || TvDetails.DataContext is not EntryViewModel vm) return;
        var src = ReferenceEquals(sender, TvShotTabMine) ? ShotSource.Mine : ReferenceEquals(sender, TvMyArtTab) ? ShotSource.Art : ShotSource.Vndb;
        _tvShotChoice = src;
        if (src == _tvShotSource) return;
        _tvShotSource = src;
        Log.Info($"TV Mode: details gallery → {ShotSourceName(src)} for '{vm}'");
        LoadTvShots(vm, src);
        QueueTvHints();
    }

    /// <summary>The shared viewer on the chosen picture and source; closing it puts focus back on the tile or button.</summary>
    private void OpenTvViewer(EntryViewModel vm, int index, bool personal, IInputElement? from)
    {
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        OpenViewer(index, personal);
        if (ViewerOverlay.Visibility != Visibility.Visible) return;
        _focusBeforeOverlay = from;
        PadNavigator.SetFocus(ViewerClose);
        QueueTvHints();
    }

    // ---------- Search and status filter ----------

    private void StatusFilter_Click(object sender, RoutedEventArgs e) => OpenStatusFilterMenu(StatusFilterButton, tv: false);

    /// <summary>The Library status picker (v1.17): reads and sets the shelf filter.</summary>
    private void OpenStatusFilterMenu(FrameworkElement anchor, bool tv) =>
        OpenStatusChoiceMenu(anchor, tv, "Works together with the search", _vm.Filter.StatusPick, c =>
        {
            _vm.Filter = _vm.Filter.WithStatus(c);
            Log.Info($"Status filter: {c.Label}{(tv ? " (TV Mode)" : "")}; search '{_vm.SearchText}'");
        });
    private void StatusFilterClear_Click(object sender, RoutedEventArgs e)
    {
        _vm.Filter = _vm.Filter.WithStatus(StatusChoice.All);
        Log.Info("Status filter cleared");
    }
    private void TvStatusFilter_Click(object sender, RoutedEventArgs e) => OpenTvFilterSheet(TvStatusButton); // v1.26: status + more filters + saved filters

    private void TvClearFilter_Click(object sender, RoutedEventArgs e)
    {
        _vm.SearchText = "";
        _vm.Filter = LibraryFilter.None; // v1.26: every criterion (status, favorites, tags, source, played)
        Log.Info("TV Mode: search and filters cleared");
        Dispatcher.BeginInvoke(() => { RefreshTvLists(null); FocusTvGame(null, "cover"); }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// All, Reading, On hold, Finished, Plan to read, No status. Filtering never changes a status. v1.18: shared by the Library
    /// status picker and "Pick from my library" (each passes its own current choice and setter, so they stay independent).
    /// </summary>
    private void OpenStatusChoiceMenu(FrameworkElement anchor, bool tv, string subtitle, StatusChoice? current, Action<StatusChoice> apply)
    {
        if (tv && _tv && PickerOverlay.Visibility != Visibility.Visible && TvRoot.IsAncestorOf(anchor)) { OpenTvStatusFilterSheet(anchor, subtitle, current, apply); return; } // v1.21
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        if (tv && TvScale.ScaleX * 1.35 > 1) menu.LayoutTransform = new ScaleTransform(TvScale.ScaleX * 1.35, TvScale.ScaleX * 1.35);
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Show", Tag = subtitle });
        MenuItem? currentItem = null;
        foreach (var choice in StatusChoice.Picker)
        {
            var c = choice;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (!c.IsAll && c.Status is not null) sp.Children.Add(new StatusIcon { Status = c.Status, Width = 17, Height = 17, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = c.Label, VerticalAlignment = VerticalAlignment.Center });
            bool on = current == c;
            var mi = new MenuItem
            {
                Header = sp, Style = (Style)FindResource("VnMenuItem"), FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = on ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") },
            };
            mi.Click += (_, _) => apply(c);
            System.Windows.Automation.AutomationProperties.SetName(mi, $"Show: {c.Label}");
            menu.Items.Add(mi);
            if (on) currentItem = mi;
        }
        ShowChoiceMenu(menu, anchor, tv, currentItem);
    }

    /// <summary>Open a choice menu; with the controller (or in TV Mode) the current choice gets focus, and focus returns to the anchor.</summary>
    private void ShowChoiceMenu(ContextMenu menu, FrameworkElement anchor, bool tv, MenuItem? currentItem)
    {
        menu.Closed += (_, _) =>
        {
            if (!(tv && _tv) && !_pad.PadMode) return;
            Dispatcher.BeginInvoke(() =>
            {
                bool inPicker = PickerOverlay.IsAncestorOf(anchor);
                bool otherOverlay = inPicker ? NoteOverlay.Visibility == Visibility.Visible || OwnedWindows.OfType<Window>().Any(w => w.IsVisible) : OverlayOpen;
                if (anchor.IsVisible && !otherOverlay && PadNavigator.FocusOf(this) is not TextBox) PadNavigator.SetFocus(anchor);
                QueueTvHints();
            }, DispatcherPriority.Loaded);
        };
        menu.IsOpen = true;
        if (tv || _pad.PadMode)
            Dispatcher.BeginInvoke(() => PadNavigator.FocusMenuItem(currentItem ?? menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsEnabled && m.Tag is null)), DispatcherPriority.Loaded);
    }

    private void FocusTvSearch()
    {
        if (_tvPage != LibraryPage.Library) ShowTvPage(LibraryPage.Library);
        if (TvFilterBar.Visibility != Visibility.Visible) return;
        PadNavigator.SetFocus(TvSearchBox);
        TvSearchBox.CaretIndex = TvSearchBox.Text.Length;
        OnTvFocus(TvSearchBox);
    }

    private void UpdateTvFilterBar()
    {
        bool searching = !string.IsNullOrWhiteSpace(_vm.SearchText);
        TvSearchHint.Visibility = string.IsNullOrEmpty(TvSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        TvClearFilterButton.Visibility = searching || _vm.HasActiveFilter ? Visibility.Visible : Visibility.Collapsed;
        int shown = _vm.View.Cast<object>().Count(), all = _vm.Entries.Count;
        // v1.26: the criteria besides the status (which its own button shows): favorites, tags, source, played, saved filter name.
        var rest = _vm.Filter with { Statuses = null };
        string criteria = rest.IsActive ? " · " + rest.Describe(_vm.TagName) : "";
        if (_vm.SavedFilters.Get(_vm.ActiveSavedFilterId) is { } savedF) criteria = $" · {savedF.Name}" + criteria;
        // v1.32 inside a collection the count is the collection's (v1.31 said "1 of 5": one of the whole library's five), and when
        // nothing narrows it the collection header already says it, so it isn't repeated here.
        bool inCollection = _vm.ActiveCollectionId is Guid acg;
        if (inCollection) all = _vm.CollectionCount((Guid)_vm.ActiveCollectionId!);
        string noun = GamesActive ? (all == 1 ? "game" : "games") : (all == 1 ? "edition" : "editions"); // v1.52 Game Shelf counts games
        TvFilterCount.Text = shown == all && criteria.Length == 0 ? (inCollection ? "" : $"{all} {noun}") : $"{shown} of {all}{criteria}";
        TvFilterCountPill.Visibility = TvFilterCount.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_mutedLibApplied) SyncMutedWall(); // v1.61.1 the search row stays while there is a query; the Filters dot follows the filters
        TvNoResultsText.Text = searching && _vm.HasStatusFilter ? $"Nothing titled \"{_vm.SearchText.Trim()}\" with status {_vm.StatusFilterLabel}."
            : searching ? $"Nothing matches \"{_vm.SearchText.Trim()}\"."
            : _vm.HasStatusFilter ? $"No editions with status {_vm.StatusFilterLabel}." : "No editions match the current filter.";
        // v1.22: a collection with nothing in it says so, and how to add games (with the controller: X → Collections).
        bool emptyCollection = _vm.HasActiveCollection && !searching && !_vm.HasActiveFilter;
        if (_vm.HasActiveCollection && (searching || _vm.HasActiveFilter)) TvNoResultsText.Text += $" (in the collection “{_vm.CollectionLabel}”)";
        TvNoResultsTitle.Text = emptyCollection ? $"“{_vm.CollectionLabel}” is empty" : "No games match";
        // v1.26: a smart collection fills itself; say which rule nothing matches instead of how to add games.
        string? smartRule = SmartCollections.Get(_vm.ActiveCollectionId, GamesActive)?.Rule ?? _vm.SmartRules.Get(_vm.ActiveCollectionId)?.Filter.RuleText(_vm.TagName);
        if (emptyCollection && smartRule is not null)
            TvNoResultsText.Text = $"No games match its rule yet: {smartRule}. It fills itself as your games change.";
        else if (emptyCollection)
            TvNoResultsText.Text = _tvPadPrompts
                ? "To add a game: choose Show all games, focus a game, press X, choose Collections, then pick this collection."
                : "To add a game: choose Show all games, open a game's menu (Menu key), choose Collections, then pick this collection.";
        TvNoResultsClear.Visibility = emptyCollection ? Visibility.Collapsed : Visibility.Visible;
        TvNoResultsAll.Visibility = _vm.HasActiveCollection ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _tvListRefreshQueued;

    private void QueueTvListRefresh()
    {
        if (_tvListRefreshQueued) return;
        _tvListRefreshQueued = true;
        Dispatcher.BeginInvoke(() => { _tvListRefreshQueued = false; if (_tv) { RefreshTvLists(null); UpdateTvFilterBar(); } }, DispatcherPriority.Loaded);
    }
}
