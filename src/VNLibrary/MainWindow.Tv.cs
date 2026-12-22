using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.16 TV Mode: VN Library fills the display it is on with a couch-readable layout (large covers and text, one strong focus
/// outline, a footer of the buttons that apply). It reuses the controller navigation, launch and return-from-game paths; the
/// desktop window's size, position and state come back when leaving. "--tv" on the command line starts in it.
/// </summary>
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct TvRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX { public int cbSize; public TvRect rcMonitor, rcWork; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice; }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    private const uint MONITOR_DEFAULTTONEAREST = 2, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
    private const int WM_DISPLAYCHANGE = 0x007E, DWMWCP_DONOTROUND = 1;

    /// <summary>v1.40 TV Mode unless --desktop or Start in: Desktop Mode ("--tv", the TV Mode shortcut, always opens TV Mode).</summary>
    private static (bool Tv, string Origin) StartMode => Core.Models.StartupMode.Resolve(Environment.GetCommandLineArgs().Skip(1), App.Services.Settings.StartupMode);

    private bool _tv, _tvStarting;
    public bool IsTvMode => _tv;
    private LibraryPage _tvPage = LibraryPage.Continue;
    /// <summary>The desktop window to restore: normal bounds (DIPs) and state.</summary>
    private (Rect Bounds, WindowState State)? _tvDesktop;
    private double _tvDesktopScroll;
    /// <summary>Centre of the display TV Mode fills (physical pixels), so a display change re-fits the same display.</summary>
    private POINT _tvMonitorPoint;
    private string _tvMonitorName = "";
    private ItemsPanelTemplate? _normalTvLibraryPanel;
    private System.Windows.Data.BindingBase? _desktopSelectionBinding;
    private readonly EntryCollection _tvRecent = new(), _tvLibrary = new();
    /// <summary>The TV control that last had focus (game id + Tag), kept across list rebuilds and game launches.</summary>
    private (Guid? Id, string Part)? _tvFocus;
    private DispatcherTimer? _tvClockTimer;
    private bool _tvTransition;
    private int _tvArtVersion;
    private bool _tvArtFrontA;

    private void InitTv()
    {
        // TV Mode is sized for the couch at every resolution; the desktop Text size setting would push it off screen.
        TextScale.SetExclude(TvRoot, true);
        TvLibraryList.ItemsSource = _tvLibrary;
        PadNavigator.OwnsFocusVisual = fe => _tv && (TvRoot.IsAncestorOf(fe) || ReferenceEquals(fe, TvRoot)) && !TvControllerHost.IsAncestorOf(fe) && !TvDiscoverHost.IsAncestorOf(fe)
            || _tv && _osk?.IsAncestorOf(fe) == true; // v1.46 the keyboard's keys draw their own ring (the halo doubled it, offset by the entrance); v1.24 (Pick something is outside TvRoot and uses the shared halo): the desktop form on the controller page uses the shared halo
        InitTvPolish();
        InitLighting(); // v1.38
        InitTvPointer();
        InitSounds(); // v1.28 interface sounds
        _vm.RecentChanged += () => { if (_tv) RefreshTvLists("Continue changed"); };
        _vm.EntryDataChanged += () => { if (_tv) RefreshTvLists("library changed"); };
        _vm.Entries.CollectionChanged += (_, _) => { if (_tv) RefreshTvLists("library changed"); };
        TvRoot.GotKeyboardFocus += (_, e) => OnTvFocus(e.NewFocus as FrameworkElement);
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => { if (_tv) QueueTvHints(); }), true);
        TvRoot.SizeChanged += (_, _) => UpdateTvScale();
        // Back in front (a game closed, or the user switched back by hand while it may still run): focus ready for the controller.
        Activated += (_, _) => { if (_tv && !_tvTransition) Dispatcher.BeginInvoke(EnsureTvFocus, DispatcherPriority.Loaded); };
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(TvHook);
        StateChanged += (_, _) => { if (_tv && _tvFitPending && WindowState == WindowState.Normal) FitTvToMonitor("restored from minimized", fromWindow: true); }; // v1.38
        var start = StartMode;
        Log.Info($"Start mode: {(start.Tv ? "TV Mode" : "Desktop Mode")} ({start.Origin})");
        if (start.Tv)
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => EnterTvMode(start.Origin), DispatcherPriority.Loaded);
    }

    private nint TvHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // A game may change the display mode (or the user its scaling): keep filling the same display.
        if (msg == WM_DISPLAYCHANGE) OnDisplayChanged(); // v1.38: also in Desktop Mode (focus after a monitor goes away)
        return 0;
    }

    private void TvMode_Click(object sender, RoutedEventArgs e) => EnterTvMode("TV Mode button");
    private void TvDesktop_Click(object sender, RoutedEventArgs e) => ExitTvMode("Desktop Mode button");

    // ---------- Enter / leave ----------

    /// <summary>
    /// Whether transitions play: in TV Mode the Motion setting (v1.25; Windows "Animation effects" off still wins), on the
    /// desktop Windows "Animation effects".
    /// </summary>
    private bool Animate => _tv ? TvMotion != MotionLevel.Off : SystemParameters.ClientAreaAnimation;
    private static MotionLevel TvMotion => Motion.Effective(Motion.Parse(App.Services.Settings.TvMotion), SystemParameters.ClientAreaAnimation);
    /// <summary>v1.25 a TV transition's duration (designed for Subtle; Full is a little longer, Off is 0).</summary>
    private static TimeSpan Ms(int subtleMs) => TimeSpan.FromMilliseconds(Motion.Duration(TvMotion, subtleMs));

    public void EnterTvMode(string origin, Action? afterEnter = null)
    {
        if (_tv || _tvTransition) return;
        _tvStarting = true; // v1.29 until the start page (or the welcome screen's choice) is shown
        SetSoundsHalted(false, "TV Mode on"); // v1.28
        CloseDeskCollectionsPage(refocus: false); // v1.25
        CloseOverlays();
        ClosePicker("entering TV Mode", refocus: false);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        _tvDesktop = (WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds,
                      WindowState == WindowState.Minimized ? WindowState.Normal : WindowState);
        _tvDesktopScroll = PageScroll.VerticalOffset;
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(mon, ref info)) { Log.Warn("TV Mode: couldn't read the display"); return; }
        _tvMonitorPoint = new POINT { X = (info.rcMonitor.Left + info.rcMonitor.Right) / 2, Y = (info.rcMonitor.Top + info.rcMonitor.Bottom) / 2 };
        _tv = true;
        if (WindowChrome.GetWindowChrome(this) is { } chrome) { chrome.CaptionHeight = 0; chrome.ResizeBorderThickness = new Thickness(0); }
        int square = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        FitTvToMonitor(null);
        RootGrid.Margin = new Thickness(0);
        TopBar.Visibility = Visibility.Collapsed;
        ContentGrid.Visibility = Visibility.Collapsed;
        // The desktop WrapPanel otherwise recreates its entire hidden visual tree on a shelf reset.
        _desktopSelectionBinding = System.Windows.Data.BindingOperations.GetBindingBase(Library, ListBox.SelectedItemProperty);
        System.Windows.Data.BindingOperations.ClearBinding(Library, ListBox.SelectedItemProperty);
        Library.ItemsSource = null;
        TvRoot.Visibility = Visibility.Visible;
        ApplyTvOverlayScale();
        InitTvPrompts();
        if (_gameShelfLoaded) ApplyStartShelf(); // v1.45 the shelf TV Mode was left on
        RefreshTvLists(null);
        UpdateTvFilterBar();
        _tvClockTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, (_, _) => TvClock.Text = DateTime.Now.ToString("t"), Dispatcher);
        TvClock.Text = DateTime.Now.ToString("t");
        _tvClockTimer.Start();
        ApplyTvAccent(); // v1.26
        ApplyTvOled();   // v1.38
        ApplyTvMuted();  // v1.61
        EnableDragScrollEverywhere(); // v1.53
        UpdateTvArt();
        UpdateTvScale();
        Log.Info($"TV Mode on ({origin}) on {info.szDevice} {info.rcMonitor.Right - info.rcMonitor.Left}x{info.rcMonitor.Bottom - info.rcMonitor.Top} at {info.rcMonitor.Left},{info.rcMonitor.Top}, scale {VisualTreeHelperDpi():0.##}; desktop window {_tvDesktop.Value.Bounds} {_tvDesktop.Value.State}; motion {TvMotion} (setting {S.Settings.TvMotion}, Windows animations {(SystemParameters.ClientAreaAnimation ? "on" : "off")})");
        _tvMonitorName = info.szDevice;
        Dispatcher.BeginInvoke(() =>
        {
            if (afterEnter is not null) { _tvStarting = false; afterEnter(); }
            else OpenTvStart();
        }, DispatcherPriority.Loaded);
        Fade(TvRoot, 0, 1, 220, zoom: true, done: null, after: () => CoverDeskUnderTv(true)); // v1.38.3
        // v1.20: once TV Mode has settled, prepare the Details panel so its first opening is as smooth as later ones.
        var warm = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.ApplicationIdle, (s, _) => { ((DispatcherTimer)s!).Stop(); WarmTvDetails(); Dispatcher.BeginInvoke(WarmDdPage, DispatcherPriority.ApplicationIdle); }, Dispatcher); // v1.44 + Want to read / Discover Details
        warm.Start();
    }

    /// <summary>Continue with the first row's Play; no recent games: Library with a cover; empty library: Add.</summary>
    private void OpenTvStart(bool skipWelcome = false)
    {
        if (!skipWelcome && S.Settings.TvWelcome) { ShowTvWelcome(); return; } // v1.26
        _tvStarting = false;
        if (GamesActive && S.Settings.GameTvLastPage is { } gp) // v1.45 Game Shelf opens where it was left
        {
            GoTvTab(TabFromSetting(gp), "TV Mode start (Game Shelf)");
            Dispatcher.BeginInvoke(() => { if (!GsPageShown && PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) FocusTvGame(null, "cover"); }, DispatcherPriority.Loaded);
            Log.Info($"TV Mode opened on Game Shelf ({gp})");
            return;
        }
        if (_tvRecent.Count > 0) { ShowTvPage(LibraryPage.Continue); FocusTvGame(_tvRecent[0], "rcover"); }
        else if (_vm.PlayNext.Count > 0) { ShowTvPage(LibraryPage.Continue); FocusTvGame(null, "qposter"); } // v1.18: nothing played yet, but games are queued
        else { ShowTvPage(LibraryPage.Library); FocusTvGame(null, "cover"); }
        Log.Info($"TV Mode opened on {_tvPage}: focus {PadNavigator.DescribeFocus(this)}");
    }

    public void ExitTvMode(string origin)
    {
        if (!_tv || _tvTransition) return;
        Log.Info($"TV Mode off ({origin})");
        if (GsDetailsOpen) CloseGsDetails("leaving TV Mode", refocus: false); // v1.45
        HideGsPage();
        LeaveShelfForDesktop(); // v1.45 Desktop Mode shows VN Library
        SetSoundsHalted(true, "TV Mode off"); // v1.28 interface sounds stop with TV Mode
        ShowTvPointer("leaving TV Mode");
        ClosePicker("leaving TV Mode", refocus: false);
        CloseProfile("leaving TV Mode", refocus: false); // v1.43
        if (TvVsOpen) { if (OskOpen) CloseOsk(keep: true, "leaving TV Mode"); TvVsPage.Visibility = Visibility.Collapsed; } // v1.40
        ClearWantSearch("leaving TV Mode"); // v1.40 Desktop's Want to read page always shows every saved title
        CoverDeskUnderTv(false); // v1.38.3 the desktop's backdrop shows through the fading TV screen again
        Fade(TvRoot, 1, 0, 160, zoom: true, done: () =>
        {
            _tv = false;
            _vm.Selected?.EnsureShotsLoaded(); // v1.67 the Desktop gallery tiles skipped while TV Mode was on
            if (_deskDeferred) { _deskDeferred = false; _vm.Selected?.RefreshPersonal(); UpdateHeroText(); UpdateGallery(selectionChanged: true); } // v1.80
            ApplyTvOled(); // v1.38 OLED Black belongs to TV Mode only
            ApplyTvMuted(); // v1.61 so does Muted
            _tvClockTimer?.Stop();
            TvRoot.Visibility = Visibility.Collapsed;
            TopBar.Visibility = Visibility.Visible;
            Library.ItemsSource = _vm.View;
            if (_desktopSelectionBinding is { } binding) Library.SetBinding(ListBox.SelectedItemProperty, binding);
            _desktopSelectionBinding = null;
            ContentGrid.Visibility = Visibility.Visible;
            ApplyTvOverlayScale();
            var hwnd = new WindowInteropHelper(this).Handle;
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            if (WindowChrome.GetWindowChrome(this) is { } chrome) { chrome.CaptionHeight = 52; chrome.ResizeBorderThickness = new Thickness(6); }
            if (_tvDesktop is { } d)
            {
                Left = d.Bounds.Left; Top = d.Bounds.Top; Width = d.Bounds.Width; Height = d.Bounds.Height;
                if (d.State == WindowState.Maximized) WindowState = WindowState.Maximized;
                Log.Info($"TV Mode: desktop window restored to {d.Bounds} {d.State}");
            }
            _tvDesktop = null;
            UpdateChromeState();
            UpdateHero();
            Dispatcher.BeginInvoke(() =>
            {
                UpdateMainLayout();
                _smooth.JumpTo(_tvDesktopScroll);
                if (_vm.Page == LibraryPage.Library && _vm.Selected is { } sel && _vm.View.Contains(sel)) FocusCover(sel);
                else FocusCover(null);
                Log.Info($"Desktop Mode: focus {PadNavigator.DescribeFocus(this)}");
            }, DispatcherPriority.Loaded);
            ContentGrid.Opacity = 0; TopBar.Opacity = 0;
            Fade(ContentGrid, 0, 1, 180, zoom: false, done: null);
            Fade(TopBar, 0, 1, 180, zoom: false, done: null);
        });
    }

    /// <summary>A short fade (and a slight zoom for the TV layer); instant when Windows animation effects are off.</summary>
    /// <summary>
    /// v1.38.3 the desktop window's backdrop (artwork, glass, gradients) under TV Mode. TV Mode's root is opaque, so once its
    /// entrance has finished nothing of the desktop backdrop can be seen, but WPF still drew it under every TV frame that
    /// changed (it doesn't skip what an opaque layer covers): several full-screen picture layers per frame at 4K during each
    /// Details slide and title switch. It is hidden (kept in layout and up to date) while TV Mode fully covers it.
    /// </summary>
    private void CoverDeskUnderTv(bool covered)
    {
        if (covered && (!_tv || TvRoot.Visibility != Visibility.Visible || TvRoot.Opacity < 1)) return;
        var want = covered ? Visibility.Hidden : Visibility.Visible;
        if (BackdropHost.Visibility == want) return;
        BackdropHost.Visibility = want;
        Log.Info($"TV Mode: desktop backdrop {(covered ? "hidden under the TV screen" : "shown again")}");
    }

    private void Fade(UIElement el, double from, double to, int ms, bool zoom, Action? done, Action? after = null)
    {
        if (!Animate)
        {
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = to;
            done?.Invoke();
            after?.Invoke();
            return;
        }
        _tvTransition = done is not null || _tvTransition;
        var dur = TimeSpan.FromMilliseconds(ms);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var a = new DoubleAnimation(from, to, dur) { EasingFunction = ease };
        a.Completed += (_, _) =>
        {
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = to;
            if (done is not null) { _tvTransition = false; done(); }
            after?.Invoke();
        };
        if (zoom)
        {
            double s0 = to > from ? 0.965 : 1, s1 = to > from ? 1 : 0.975;
            var z = new DoubleAnimation(s0, s1, dur) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            TvZoom.BeginAnimation(ScaleTransform.ScaleXProperty, z);
            TvZoom.BeginAnimation(ScaleTransform.ScaleYProperty, z);
        }
        el.BeginAnimation(OpacityProperty, a);
    }

    /// <summary>Cover the whole display TV Mode was opened on (over the taskbar), in physical pixels.</summary>
    /// <param name="fromWindow">v1.38 after a display change: fill the display the window is on now. Windows has already moved
    /// it off a monitor that went away (and moves it back when that monitor returns); the remembered point would fight that.</param>
    private void FitTvToMonitor(string? why, bool fromWindow = false)
    {
        if (!_tv) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        // v1.38: a minimized launcher stays minimized. Restoring it here (a display change while a game is played) activated
        // it over the game; it is fitted when the user restores it (StateChanged).
        if (WindowState == WindowState.Minimized) { if (why is not null) Log.Info($"TV Mode: not re-fitted while minimized ({why})"); _tvFitPending = true; return; }
        _tvFitPending = false;
        var mon = fromWindow && hwnd != 0 ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : MonitorFromPoint(_tvMonitorPoint, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (hwnd == 0 || !GetMonitorInfo(mon, ref info)) return;
        var r = info.rcMonitor;
        // v1.35 verification only (debug-window launches): VNLIBRARY_DEBUG_TV_RECT="x,y,w,h" stands in for the display (a 1080p TV
        // when this PC has only 4K screens)
        if (DebugEnv("VNLIBRARY_DEBUG_TV_RECT")?.Split(',') is [var rx, var ry, var rw, var rh] && int.TryParse(rx, out int dx) && int.TryParse(ry, out int dy)
            && int.TryParse(rw, out int dw) && int.TryParse(rh, out int dh) && dw > 0 && dh > 0)
        {
            r = new TvRect { Left = dx, Top = dy, Right = dx + dw, Bottom = dy + dh };
            if (why is null) Log.Info($"TV Mode: debug display {dw}x{dh} at {dx},{dy} (VNLIBRARY_DEBUG_TV_RECT)");
        }
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        SetWindowPos(hwnd, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        _tvMonitorPoint = new POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        if (why is not null) Log.Info($"TV Mode: re-fitted to {info.szDevice} {r.Right - r.Left}x{r.Bottom - r.Top} ({why})");
    }

    private bool _tvFitPending;

    /// <summary>The layout is designed at 1920×1080 and scaled to the window (so 1080p and 4K look the same, only sharper).</summary>
    private void UpdateTvScale()
    {
        if (TvRoot.ActualWidth <= 0 || TvRoot.ActualHeight <= 0) return;
        // v1.24: times the TV UI size (Compact / Default / Large); never below a readable minimum.
        double s = Math.Max(0.6, Math.Min(TvRoot.ActualWidth / 1920, TvRoot.ActualHeight / 1080) * S.Settings.TvUiScale);
        if (Math.Abs(TvScale.ScaleX - s) < 0.001) return;
        Log.Info($"TV Mode: scale {s:0.###} (TV UI size {S.Settings.TvUiSize}; layout {TvRoot.ActualWidth / s:0}x{TvRoot.ActualHeight / s:0})");
        TvScale.ScaleX = TvScale.ScaleY = s;
        // v1.60 the layout is rounded in 1920×1080 units before it is scaled, so the scaled pages could end up to half a unit short of the
        // window (at 3840×2160 Compact: 1227 × 1.76 = 2159.5 px) and the last pixel row showed the bright wallpaper under every full-screen
        // dim / matte in here (Settings, Details, Wallpaper and Minimal shades). The scaled layer now bleeds past the right and bottom edges
        // by one unit; the window edge clips it, so nothing visible moves by more than a pixel.
        TvScaled.Margin = new Thickness(0, 0, -Math.Ceiling(s), -Math.Ceiling(s));
        ApplyTvOverlayScale();
        ApplyRailCardSize(); // v1.35
    }

    /// <summary>Editors, panels and menus opened from TV Mode are enlarged to match it.</summary>
    private void ApplyTvOverlayScale()
    {
        double s = _tv ? Math.Max(1, TvScale.ScaleX * 1.35) : 1;
        Transform t = s == 1 ? Transform.Identity : new ScaleTransform(s, s);
        foreach (var o in new FrameworkElement[] { NoteOverlay, DetailsOverlay, DescriptionOverlay, PickerOverlay })
        {
            o.LayoutTransform = t;
            // The (hidden) top bar's row keeps its minimum height: in TV Mode the panels cover the whole screen.
            Grid.SetRow(o, _tv ? 0 : 1);
            Grid.SetRowSpan(o, _tv ? 2 : 1);
        }
        // v1.18: the picker leaves TV Mode's footer visible, so its button hints stay readable.
        PickerOverlay.Margin = _tv ? new Thickness(0, 0, 0, 96 * TvScale.ScaleY) : new Thickness(0);
        foreach (var key in new[] { "PosterMenu", "AddMenu" })
            if (TryFindResource(key) is ContextMenu m) m.LayoutTransform = t;
    }

    // ---------- Lists and pages ----------

    /// <summary>TV lists ignore the desktop search and filter: Continue = the five most recent games, Library = every edition.</summary>
    private void RefreshTvLists(string? why)
    {
        // v1.29 the rail. v1.77 a Finished title leaves the regular Continue list (its status and history stay; it can still be queued)
        // v1.81.1 "played" is the last-played date the app shows (EffectiveLastPlayedUtc: VN Library's own confirmed launch, or the Steam
        // client's when it is later). Until 1.81.0 only VN Library's own launches counted, so a game started from Steam (CLANNAD,
        // FLOWERS on the owner's profile) never reached Continue while its card said "Last played 30 Nov".
        var recent = TvContinuePick();
        long sortStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var all = TvLibraryOrder(_vm.View.Cast<EntryViewModel>()); // v1.17: the shelf's search, status filter; v1.36 the TV Library's own sort
        if (_steamViewBusy && DebugEnv("VNLIBRARY_DEBUG_STEAM_TIMING") == "1")
            Log.Info($"Steam timing detail: sorted {all.Count} TV Library cards in {System.Diagnostics.Stopwatch.GetElapsedTime(sortStart).TotalMilliseconds:0.0} ms");
        if (TvDetails.DataContext is EntryViewModel shown && !all.Contains(shown) && _tvPage == LibraryPage.Library)
            CloseTvDetails("game filtered out", refocus: false, animate: false);
        bool changed = !recent.SequenceEqual(_tvRecent) || !all.SequenceEqual(_tvLibrary);
        if (!changed) { UpdateTvEmptyStates(); RefreshTvRecentInfo(); return; }
        var keep = TvFocusKey();
        // Only focus that sat on a list item moves (typing in the search box keeps its focus).
        var now = PadNavigator.FocusOf(this) as DependencyObject;
        bool hadFocus = (now is not null && (TvRecentList.IsAncestorOf(now) || TvLibraryList.IsAncestorOf(now)))
            || (keep is { Id: not null } && now is null or Window);
        bool recentChanged = !recent.SequenceEqual(_tvRecent);
        if (recentChanged) _tvRecent.ReplaceAll(recent);
        if (!all.SequenceEqual(_tvLibrary))
        {
            _normalTvLibraryPanel ??= TvLibraryList.ItemsPanel;
            TvLibraryList.ItemsPanel = all.Count > 60
                ? (ItemsPanelTemplate)TvLibraryList.FindResource("LargeLibraryPanel")
                : _normalTvLibraryPanel;
            _tvLibrary.ReplaceAll(all);
        }
        if (recentChanged) RebuildTvRail(); // v1.29
        else RefreshTvRecentInfo();
        UpdateTvEmptyStates();
        if (why is not null) Log.Info($"TV Mode: lists updated ({why}): {_tvRecent.Count} recent, {_tvLibrary.Count} in library");
        if (hadFocus && keep is { } k)
            Dispatcher.BeginInvoke(() => { if (_tv && !OverlayOpen && !TvDetailsOpen) FocusTvGame(_vm.Entries.FirstOrDefault(x => x.Id == k.Id), k.Part); }, DispatcherPriority.Loaded);

    }

    /// <summary>TV Continue's recently played titles: any status but Finished, with a last-played date, newest first (one per entry).</summary>
    private List<EntryViewModel> TvContinuePick() =>
        _vm.Entries.Where(e => e.Status != ReadingStatus.Finished && e.EffectiveLastPlayedUtc is not null)
            .GroupBy(e => e.Id).Select(g => g.First())
            .OrderByDescending(e => e.EffectiveLastPlayedUtc)
            .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(TvRecentMax)
            .ToList();

    private void UpdateTvEmptyStates()
    {
        bool cont = _tvPage == LibraryPage.Continue, lib = _tvPage == LibraryPage.Library, want = _tvPage == LibraryPage.WantToRead;
        // v1.18: Continue shows the recent games and Play Next; the big empty state only when both are empty.
        bool anyContinue = _tvRecent.Count > 0 || _vm.PlayNext.Count > 0;
        TvContinueScroll.Visibility = cont && anyContinue ? Visibility.Visible : Visibility.Collapsed;
        TvContinueEmpty.Visibility = cont && !anyContinue ? Visibility.Visible : Visibility.Collapsed;
        // v1.29: the rail and its title area only when something was played; then Play Next is shown opened (it is all there is).
        bool anyRecent = _tvRecent.Count > 0;
        TvRecentInfo.Visibility = TvRecentClip.Visibility = anyRecent && !_tvQueueOpen ? Visibility.Visible : Visibility.Collapsed; // open Play Next takes the rail's place
        if (cont && !anyRecent && _vm.PlayNext.Count > 0 && !_tvQueueOpen) SetTvQueueOpen(true, "nothing played yet", focus: false);
        bool any = _vm.Entries.Count > 0;
        TvLibraryScroll.Visibility = lib && _tvLibrary.Count > 0 && !LibCarousel ? Visibility.Visible : Visibility.Collapsed;
        TvLibCarousel.Visibility = lib && _tvLibrary.Count > 0 && LibCarousel ? Visibility.Visible : Visibility.Collapsed; // v1.31
        UpdateLibViewButton();
        UpdateTvSortLabels(); // v1.36
        if (lib && LibCarousel && _tvLibrary.Count > 0 && LibCarouselNeedsRebuild) RebuildLibCarousel();
        TvLibraryEmpty.Visibility = lib && !any && !AlTileWanted ? Visibility.Visible : Visibility.Collapsed; // v1.82 the Add game tile is the empty library's way in
        TvNoResults.Visibility = lib && any && _tvLibrary.Count == 0 && !ColAddWanted ? Visibility.Visible : Visibility.Collapsed; // v1.76 an empty manual collection offers + Add games instead
        TvFilterBar.Visibility = lib && (any || GamesActive) && !MutedBarHidden ? Visibility.Visible : Visibility.Collapsed; // v1.61.2 Muted: only the search row, after Search
        if (TvCollectionsOpen) TvLibraryScroll.Visibility = TvLibCarousel.Visibility = TvLibraryEmpty.Visibility = TvNoResults.Visibility = TvFilterBar.Visibility = Visibility.Collapsed; // v1.24 My Collections covers them
        UpdateTvCollectionHead(); // v1.25
        // v1.23: Want to read is a page here too (posters + the focused work's panel).
        // v1.40 a Search saved query with no matches keeps the page (toolbar and a short message), not "Nothing saved yet"
        TvWantPage.Visibility = want ? Visibility.Visible : Visibility.Collapsed; // v1.75 the toolbar (Search VNDB, Add from phone) also with nothing saved
        TvWantEmpty.Visibility = want && _wantCards.Count == 0 && !WantFiltering ? Visibility.Visible : Visibility.Collapsed;
        TvWantNoMatch.Visibility = WantFiltering && _wantCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantPanel.Visibility = TvWantScroll.Visibility = _wantCards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // v1.27 the Discover tab is a page of its own: nothing of the other pages shows behind it.
        // v1.35 every other page in TvPages, not a fixed list: v1.31 added the Library carousel (TvLibCarousel) without adding it
        // to the v1.27 list, so Library (Carousel view) → Discover tab drew the carousel and its caption over Discover (the welcome
        // screen opens Library, which is why it showed after re-entering TV Mode). TvNoResults / TvLibraryEmpty live deeper.
        if (DiscoverOpen && _tv)
        {
            foreach (UIElement el in TvPages.Children)
                if (el is FrameworkElement { Name.Length: > 0 } && !ReferenceEquals(el, TvDiscoverPage) && !ReferenceEquals(el, TvDetails) && el.Visibility != Visibility.Collapsed) el.Visibility = Visibility.Collapsed; // the unnamed header row stays (each page sets its own visibility again)
            foreach (var el in new UIElement[] { TvLibraryEmpty, TvNoResults, TvFilterBar, TvCollectionHead })
                el.Visibility = Visibility.Collapsed;
        }
        if (GsPageShown && _tv) // v1.45 Want to play / Discover games: a page of its own
        {
            foreach (UIElement el in TvPages.Children)
                if (el is FrameworkElement { Name.Length: > 0 } && !ReferenceEquals(el, TvDetails) && el.Visibility != Visibility.Collapsed) el.Visibility = Visibility.Collapsed;
            foreach (var el in new UIElement[] { TvLibraryEmpty, TvNoResults, TvFilterBar, TvCollectionHead, TvWantPage, TvWantEmpty, TvContinueScroll, TvContinueEmpty, TvLibraryScroll, TvLibCarousel })
                el.Visibility = Visibility.Collapsed;
        }
        RefreshWall(); // v1.56 the Wallpaper view (it hides the page's own grid while it shows)
        LayoutTvQueue(); // v1.27 Play Next poster row
        UpdateTvTabs();  // v1.27 five tabs
        // v1.29: while Details rests on top, the page under it stays hidden from focus (it rises again when Details closes).
        if (TvDetailsOpen && _tvDetailsSettled && !_tvDetailsClosing)
            foreach (var u in TvDetailsUnderlay(_tvPage)) if (u.Visibility == Visibility.Visible) u.Visibility = Visibility.Hidden;
    }

    private void ShowTvPage(LibraryPage page)
    {
        if (page != _tvPage && TvDetailsOpen) CloseTvDetails("page changed", refocus: false, animate: false);
        if (page != LibraryPage.Library && TvCollectionsOpen) CloseTvCollectionsPage(refocus: false); // v1.24
        if (DiscoverOpen) HideDiscoverPage(); // v1.27 Discover is a tab: another page replaces it (its state is kept)
        bool changed = page != _tvPage;
        var from = _tvPage;
        _tvPage = page;
        if (!TvWelcomeOpen) RememberTvPage(page); // v1.26 "Where I left off" for the welcome screen
        if (changed) UpdateTvGlyphs(); // v1.22: the bumper glyphs follow the page
        OnTvPageShown(from, page);   // v1.23: Want to read list, scroll position and backdrop
        UpdateTvEmptyStates();
        TvRoot.UpdateLayout();
        QueueTvHints();
    }

    private void TvSwitch(LibraryPage page, string how)
    {
        var fromTab = CurrentTvTab;
        if (page != LibraryPage.Library) _tvColSub = false;
        if (page != _tvPage || DiscoverOpen || TvCollectionsOpen || GsPageShown) MarkTvPageCut($"{TvTabName(fromTab)} → {page}"); // v1.74.1
        ShowTvPage(page);
        var toTab = CurrentTvTab;
        if (fromTab != toTab)
        {
            Log.Info($"TV Mode: {page} ({how})");
            // v1.19: a short fade-in of the new page (navigation itself is immediate; repeated presses never wait for it).
            // v1.74.1 an immediate switch (1.19–1.74 faded the page layer in from 40 %: the scene behind it showed through, undimmed in Muted)
        }
        Dispatcher.BeginInvoke(() =>
        {
            var sel = _vm.Selected;
            FocusTvGame(sel, page switch { LibraryPage.Continue => "play", LibraryPage.WantToRead => "wcover", _ => "cover" });
        }, DispatcherPriority.Loaded);
    }

    private void TvTab_Click(object sender, RoutedEventArgs e)
    {
        // v1.27 five tabs
        var tab = TvTabOrder.FirstOrDefault(t => ReferenceEquals(TvTabButton(t), sender));
        GoTvTab(tab, "tab");
    }

    private void TvBrowse_Click(object sender, RoutedEventArgs e) => TvSwitch(LibraryPage.Library, "Browse Library");
    private void TvAdd_Click(object sender, RoutedEventArgs e) { if (GamesActive) OpenGsAddSheet((FrameworkElement)sender); else if (_tv) OpenAddLocalMenu((FrameworkElement)sender); else OpenAddMenu((FrameworkElement)sender); } // v1.45; v1.82 TV: Add local game / Add from Steam

    private void TvPlay_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm) Launch(vm, "TV Mode Continue"); }
    private void TvCover_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm) TvCoverAccept(vm, (FrameworkElement)sender); } // v1.24: launch menu (Settings)
    private void TvNote_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm) OpenNoteEditor(vm, sender as FrameworkElement); }
    private void TvStatus_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm && sender is FrameworkElement fe) OpenStatusMenu(vm, fe); }

    // ---------- Focus ----------

    /// <summary>v1.26 which overlays are open (bit per overlay), to tell "a choice opened something new" from "a page was already open".</summary>
    private int OverlaySignature()
    {
        bool[] open = [NoteOverlay.Visibility == Visibility.Visible, DetailsOverlay.Visibility == Visibility.Visible, DescriptionOverlay.Visibility == Visibility.Visible,
            ViewerOverlay.Visibility == Visibility.Visible, PickerShown, TvControllerOpen, TvCollectionsOpen, DiscoverOpen, ShuffleOpen,
            OwnedWindows.OfType<Window>().Any(w => w.IsVisible)];
        int sig = 0;
        for (int i = 0; i < open.Length; i++) if (open[i]) sig |= 1 << i;
        return sig;
    }

    private bool OverlayOpen => NoteOverlay.Visibility == Visibility.Visible || DetailsOverlay.Visibility == Visibility.Visible
        || DescriptionOverlay.Visibility == Visibility.Visible || ViewerOverlay.Visibility == Visibility.Visible
        || PickerShown || TvSheetOpen || GameMenuOpen || SeriesOpen || GsDetailsOpen || ProfileOpen || TvControllerOpen || TvSettingsOpen || TvCollectionsOpen || DiscoverOpen || ShuffleOpen
        || OwnedWindows.OfType<Window>().Any(w => w.IsVisible);

    private (Guid? Id, string Part)? TvFocusKey()
    {
        if (PadNavigator.FocusOf(this) is FrameworkElement f && TvRoot.IsAncestorOf(f) && f.Tag is string part && part.Length > 0 && part != "active")
            return ((f.DataContext as EntryViewModel)?.Id ?? (f.DataContext as PlayNextRowViewModel)?.Id, part);
        return _tvFocus;
    }

    private void OnTvFocus(FrameworkElement? f)
    {
        if (f is null || !_tv) return;
        if (InWall(f)) { WallFocused(f, "focus"); QueueTvHints(); return; } // v1.56 the Wallpaper view's strip
        if (f.DataContext is EntryViewModel vm && f.Tag is string part && (TvRecentList.IsAncestorOf(f) || TvLibraryList.IsAncestorOf(f)))
        {
            _tvFocus = (vm.Id, part);
            RequestSteamCover(vm);
            if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm; // the background and the game menu follow the focus
            QueueDetailsPrefetch(vm); // v1.38.1 its Details pictures decoded ahead (after a pause on it)
            if (part == "rcover" && _railPosters.IndexOf(f as Button ?? new Button()) is var ri and >= 0 && ri != _railIndex) SelectTvRail(ri, "focus"); // v1.29 (a click or a restore)
        }
        else if (f.DataContext is PlayNextRowViewModel row && f.Tag is string qpart && (TvPlayNextList.IsAncestorOf(f) || TvQueueBar.IsAncestorOf(f)))
        {
            // v1.18 Play Next row: keyed by the row id (the game may have been deleted); a live game becomes the selection.
            _tvFocus = (row.Id, qpart);
            if (row.Entry is { } qvm && !ReferenceEquals(_vm.Selected, qvm)) _vm.Selected = qvm;
            // v1.27 the row glides to keep the focused poster in view (v1.29: its actions are in X)
            if (qpart == "qposter") { _tvQueueLast = row.Id; if (!ReferenceEquals(TvQueueBar.DataContext, row)) TvQueueBar.DataContext = row; FollowTvQueue(_vm.PlayNext.IndexOf(row)); }
        }
        else if (f.DataContext is WantCard wc && f.Tag is "wcover" && TvWantList.IsAncestorOf(f))
        {
            // v1.23 Want to read: the focused poster is the shown work (panel and backdrop follow).
            _tvFocus = (null, "wcover");
            if (!ReferenceEquals(_want, wc)) ShowWant(wc, keepScroll: true);
        }
        else if (f.Tag is string other && other.Length > 0 && other is not ("active" or "window" or "settings")) _tvFocus = (null, other); // v1.20: header buttons aren't a place to come back to
        QueueTvHints();
    }

    /// <summary>A Continue row's button or a Library cover (default: the selected game, else the first); else the page's own button.</summary>
    private bool FocusTvGame(EntryViewModel? vm, string part)
    {
        FrameworkElement? target = null;
        // v1.35 a focus request queued for a page that Discover has since replaced (welcome → Library, then the Discover tab at once)
        // would put focus on a hidden cover under Discover: dropped.
        if (_tv && DiscoverOpen) { Log.Info($"TV Mode: focus on {_tvPage} ({part}) dropped: Discover is open"); return false; }
        if (_tv && WallOn && WallFocusFor(vm, part)) return true; // v1.56 the Wallpaper view: the strip's poster
        if (_tvPage == LibraryPage.WantToRead) return FocusWantCard(null); // v1.23: the selected saved work (or Discover when empty)
        if (_tvPage == LibraryPage.Continue && part.StartsWith('q') && _vm.PlayNext.Count > 0)
            return FocusQueue(vm?.Id, part); // v1.18 a Play Next row
        if (_tvPage == LibraryPage.Continue && part == "pick") return FocusPickButton();
        if (_tvPage == LibraryPage.Continue)
        {
            if (_tvRecent.Count == 0 && _vm.PlayNext.Count > 0) return FocusQueue(null, "qposter"); // v1.27 the first poster
            if (part == "qentry" && TvQueueEntry.IsVisible) { FocusTvQueueEntry(); return true; }
            if (_tvQueueOpen && _vm.PlayNext.Count > 0) return FocusQueue(vm?.Id, "qposter"); // v1.54 the open queue hides the rail: never focus its hidden covers
            if (_tvQueueOpen && _tvRecent.Count > 0) SetTvQueueOpenQuiet(false); // an empty open queue: the rail comes back
            if (_tvRecent.Count == 0) target = TvBrowseButton;
            else
            {
                // v1.29: every Continue part of a game (Play, Note, Status, Details of the old rows) is now its rail cover
                vm = vm is not null && _tvRecent.Contains(vm) ? vm : _vm.Selected is { } s && _tvRecent.Contains(s) ? s : _tvRecent[0];
                return FocusTvRail(vm);
            }
        }
        else
        {
            if (_tvLibrary.Count == 0) target = _vm.Entries.Count == 0 ? (GamesActive && _gsAddButton is { IsVisible: true } ? _gsAddButton : TvAddButton) : TvNoResultsClear.Visibility == Visibility.Visible ? TvNoResultsClear : TvNoResultsAll; // v1.22: empty collection
            else
            {
                vm = vm is not null && _tvLibrary.Contains(vm) ? vm : _vm.Selected is { } s && _tvLibrary.Contains(s) ? s : _tvLibrary[0];
                RequestSteamCover(vm);
                target = LibCarousel ? LibCarouselFocusTarget(vm) : TvPart(TvLibraryList, vm, "cover"); // v1.31 Carousel view
            }
        }
        if (target is null) { Log.Warn($"TV Mode: no control to focus on {_tvPage}"); return false; }
        if (!target.IsVisible) { TvRoot.UpdateLayout(); if (!target.IsVisible) { Log.Warn($"TV Mode: focus target on {_tvPage} ({part}) is hidden"); return false; } } // v1.54
        PadNavigator.SetFocus(target);
        OnTvFocus(target); // also when the window isn't active (logical focus raises no event)
        TvReveal(target);
        return true;
    }

    /// <summary>Scroll just enough to show the whole Continue row (or the cover with its caption) plus room for the outline.</summary>
    private void TvReveal(FrameworkElement el)
    {
        if (InWall(el) || InWallActions(el)) return; // v1.56 the strip keeps its own poster in view
        if (TvWantPanelScroll.IsAncestorOf(el)) { TvPanelReveal(TvWantPanelScroll, TvWantPanelContent, el, ReferenceEquals(el, TvWantPrimary)); return; }
        Dispatcher.BeginInvoke(() =>
        {
            FrameworkElement show = el;
            if (TvRecentList.IsAncestorOf(el)) { TvContinueScroll.ScrollToVerticalOffset(0); return; } // v1.29 the rail with its title area
            if (TvLibCarouselCanvas.IsAncestorOf(el)) return; // v1.31 the carousel is always in view (a BringIntoView scrolled the page under the filters)
            else if (TvPlayNextList.IsAncestorOf(el) || TvQueueBar.IsAncestorOf(el)) show = TvQueueArea; // v1.27 posters and their bar together
            else if (TvWantList.IsAncestorOf(el) && V7WantReveal(el)) return; // v1.77 whole rows (cover, caption and ring complete)
            else if ((TvLibraryList.IsAncestorOf(el) || TvWantList.IsAncestorOf(el)) && VisualTreeHelper.GetParent(el) is FrameworkElement caption) show = caption;
            if (!show.IsVisible) return;
            show.BringIntoView(new Rect(-24, -28, show.ActualWidth + 48, show.ActualHeight + 56));
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// v1.25 TV Want to read: posters and the details panel are two columns. Right from the last poster in a row goes to the
    /// panel's main action (not to a header tab that happens to be nearer); Left from the panel goes back to the shown poster;
    /// Up / Down inside the panel stay in the panel (the header is reached from the first action only).
    /// </summary>
    private bool WantPanelMove(FrameworkElement f, NavCommand cmd)
    {
        if (WantToolbarMove(f, cmd)) return true; // v1.36 the Sort button above the posters (v1.40 and the two searches)
        bool inPanel = TvWantPanel.IsAncestorOf(f);
        if (f.Tag is "wcover" && cmd is NavCommand.Up or NavCommand.Down && TvWantList.IsAncestorOf(f) && WantGridMove(f, cmd)) return true; // v1.33
        if (f.Tag is "wcover" && cmd == NavCommand.Right)
        {
            var next = PadNavigator.Move(TvWantList, cmd, null);
            if (next is not null) { OnTvFocus(next); TvReveal(next); return true; }
            if (!TvWantPrimary.IsVisible) return false;
            PadNavigator.SetFocus(TvWantPrimary); OnTvFocus(TvWantPrimary); TvReveal(TvWantPrimary);
            return true;
        }
        if (inPanel && cmd is NavCommand.Left or NavCommand.Right)
        {
            // v1.72 Left / Right stay on the action's own row (Screenshots · Open on VNDB · ⋯); Left from a row's first action goes back to
            // the shown cover (1.71's spatial pick took Left from the full-width main action down to Screenshots)
            if (f is Button fb && TvWantActions.Children.Contains(fb))
            {
                int row = Grid.GetRow(fb), col = Grid.GetColumn(fb);
                var same = TvWantActions.Children.OfType<Button>().Where(b => b.IsVisible && Grid.GetRow(b) == row).OrderBy(Grid.GetColumn).ToList();
                var next = cmd == NavCommand.Left ? same.LastOrDefault(b => Grid.GetColumn(b) < col) : same.FirstOrDefault(b => Grid.GetColumn(b) > col);
                if (next is not null) { PadNavigator.SetFocus(next); OnTvFocus(next); return true; }
            }
            if (cmd == NavCommand.Left) FocusWantCard(null);
            return true;
        }
        if (inPanel && cmd is NavCommand.Down or NavCommand.Up)
        {
            var moved = PadNavigator.Move(TvWantActions, cmd, null, (_, _) => { });
            if (moved is not null) { OnTvFocus(moved); TvReveal(moved); return true; }
            if (cmd == NavCommand.Down) { TvReveal(f); return true; } // the last action: stay, shown whole
            TvWantPanelScroll.ScrollToVerticalOffset(0); // above the first action: the title, then the header as before
            return false;
        }
        return false;
    }

    /// <summary>
    /// v1.25 a side panel that scrolls (TV Want to read): show the focused control whole, with <see cref="TvRevealPad"/> above and
    /// below for the white ring and glow. <paramref name="preferTop"/> (the first action) shows the panel from its top when the
    /// control still fits that way, so the title stays in view.
    /// </summary>
    private void TvPanelReveal(ScrollViewer sv, FrameworkElement content, FrameworkElement el, bool preferTop)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!el.IsVisible || !sv.IsAncestorOf(el)) return;
            double top, bottom;
            try
            {
                top = el.TransformToAncestor(content).Transform(new Point()).Y + content.Margin.Top;
                bottom = top + el.ActualHeight;
            }
            catch (InvalidOperationException) { return; }
            double target = ScrollLogic.RevealOffset(sv.VerticalOffset, sv.ViewportHeight, sv.ScrollableHeight, top, bottom, TvRevealPad, preferTop);
            if (Math.Abs(target - sv.VerticalOffset) > 0.5) sv.ScrollToVerticalOffset(target);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Room kept above and below a focused TV control when scrolling it into view: the ring and glow reach ~23 px out.</summary>
    internal const double TvRevealPad = 30;

    /// <summary>Nothing further up or down: scroll the page a little (long lists), never past its ends.</summary>
    private static void TvEdgeScroll(ScrollViewer sv, NavCommand dir) => sv.ScrollToVerticalOffset(sv.VerticalOffset + (dir == NavCommand.Up ? -160 : 160));

    private FrameworkElement? TvPart(ItemsControl list, EntryViewModel vm, string part)
    {
        if (list.ItemContainerGenerator.ContainerFromItem(vm) is not DependencyObject c)
        {
            list.UpdateLayout();
            if (list == TvLibraryList && list.ItemContainerGenerator.ContainerFromItem(vm) is null && _tvLibrary.Count > 60)
            {
                double width = TvLibraryScroll.ViewportWidth - list.Margin.Left;
                int columns = Math.Max(1, (int)(width / Controls.LibraryGridPanel.ColumnWidth));
                int index = _tvLibrary.IndexOf(vm);
                if (index >= 0)
                {
                    TvLibraryScroll.ScrollToVerticalOffset(index / columns * Controls.LibraryGridPanel.RowHeight + list.Margin.Top);
                    list.UpdateLayout();
                }
            }
            if (list.ItemContainerGenerator.ContainerFromItem(vm) is not DependencyObject again) return null;
            c = again;
        }
        return PadNavigator.Collect(c, null).FirstOrDefault(b => b.Tag as string == part);
    }

    /// <summary>Focus is somewhere outside TV Mode's controls (start, return from a game, a closed dialog): put it back.</summary>
    private void EnsureTvFocus()
    {
        if (!_tv || OverlayOpen) return;
        if (PadNavigator.FocusOf(this) is FrameworkElement f && TvRoot.IsAncestorOf(f) && f.IsVisible) return;
        if (Keyboard.FocusedElement is MenuItem) return;
        RestoreTvFocus(_tvFocus);
    }

    private void RestoreTvFocus((Guid? Id, string Part)? key)
    {
        if (GsDetailsOpen) { FocusGdAction(null); return; } // v1.45 Game Shelf
        if (GsPageShown) { GsRestoreFocus(null); return; }
        if (TvDetailsOpen && (DiscoverOpen || TvCollectionsOpen)) { PadNavigator.SetFocus(_tvReadMore ? TvDetailsAbout : TvDetailsPlay); return; } // v1.44.1 Details from My Profile
        if (DiscoverOpen) { FocusTvDiscover(); return; } // v1.27 Discover tab: where it was left
        if (TvCollectionsOpen) { FocusTvCollectionTile(_tvColLast); return; } // v1.27 My Collections tab: the last tile
        if (key is { Part: var qp } && qp.StartsWith('q') && _tvPage == LibraryPage.Continue && _vm.PlayNext.Count > 0)
        {
            FocusQueue(key.Value.Id, qp); // v1.18: by row id, so a deleted game's row is found too
            return;
        }
        if (_tvPage == LibraryPage.WantToRead && key is not { Part: "desktop" or "settings" or "window" or "phonesync" })
        {
            // v1.23: back to the shown work's poster (or its panel button it was on).
            if (key is { Part: "wsort" } && TvWantSortButton.IsVisible) { PadNavigator.SetFocus(TvWantSortButton); OnTvFocus(TvWantSortButton); return; } // v1.36
            if (key is { Part: "wprimary" or "wrefresh" or "wvndb" or "wmore" or "wshots" } k2 && FindName(k2.Part switch { "wprimary" => "TvWantPrimary", "wrefresh" => "TvWantRefresh", "wvndb" => "TvWantVndb", "wshots" => "TvWantShots", _ => "TvWantMore" }) is FrameworkElement { IsVisible: true } b)
            { PadNavigator.SetFocus(b); OnTvFocus(b); TvReveal(b); return; } // v1.25: shown whole again (B from its menu)
            FocusWantCard(null);
            return;
        }
        if (key is { Id: null, Part: var p })
        {
            if (p == "pick" && _tvPage == LibraryPage.Continue && FocusPickButton()) return;
            FrameworkElement? el = p switch
            {
                "browse" => TvBrowseButton, "add" => TvAddButton, "search" => TvSearchBox, "statusfilter" => TvStatusButton, "collections" => TvCollectionButton,
                "libsort" => TvLibSortButton, // v1.36
                "clearfilter" => TvClearFilterButton.IsVisible ? TvClearFilterButton : TvNoResultsClear, "window" => TvWindowButton, "settings" => TvSettingsButton, "wishlist" => TvWishlistButton, _ => null,
            };
            if (el is { IsVisible: true }) { PadNavigator.SetFocus(el); OnTvFocus(el); return; }
            if (ReferenceEquals(PadNavigator.FocusOf(this), TvDesktopButton) || p == "desktop") { PadNavigator.SetFocus(TvDesktopButton); return; }
        }
        FocusTvGame(key?.Id is Guid id ? _vm.Entries.FirstOrDefault(x => x.Id == id) : null, key?.Part ?? "play");
    }

    // ---------- Controller and keyboard ----------

    /// <summary>Controller commands in TV Mode (menus, message boxes, dialogs and the note editor are handled before this).</summary>
    private bool HandleTvPad(NavCommand cmd)
    {
        if (MinRepeatGuard(cmd)) return true; // v1.58 repeated A / Enter from a Minimal poster never reaches Play
        if (!OskOpen && !TvSheetOpen && HandleMediaPad(cmd)) return true; // v1.59 trailer player / news reader
        if (!OskOpen && !TvSheetOpen && HandleWallpaperViewerPad(cmd)) return true; // v1.55 View current wallpaper
        if (!OskOpen && !TvSheetOpen && HandleWallEditPad(cmd)) return true; // v1.71 Edit current wallpaper
        if (!OskOpen && !TvSheetOpen && HandlePosterEditPad(cmd)) return true; // v1.53 poster editor
        if (!OskOpen && !TvSheetOpen && (HandleBgPreviewPad(cmd) || HandleBgWebPad(cmd))) return true; // v1.51 background preview / web search
        if (!OskOpen && !TvSheetOpen && HandleBgResultsPad(cmd)) return true; // v1.50 background search results (keyboard too)
        if (!OskOpen && !TvSheetOpen && HandleGameMenuPad(cmd)) return true; // v1.54 the Game menu
        if (cmd is NavCommand.TriggerPrev or NavCommand.TriggerNext && !V5TriggersWanted) return true; // v1.75 LT / RT: only where they browse screenshots
        if (_tvTransition) return true;
        if (cmd is NavCommand.TriggerPrev or NavCommand.TriggerNext && V8DiscoverTriggers && !TvDdOpen) { V8StepMode(cmd == NavCommand.TriggerNext ? 1 : -1, cmd == NavCommand.TriggerNext ? "RT" : "LT"); QueueTvHints(); return true; } // v1.78 Discover modes
        if (HandleWelcomePad(cmd)) return true; // v1.26 welcome screen
        _tvDetailsFinishClose?.Invoke(); // v1.25: transitions never swallow a press
        SkipTvReveal();                  // v1.25: a press shows an opening collection at once
        if (TvControllerOpen) { HandleTvControllerPad(cmd); return true; } // v1.24 controller settings page
        if (TvSettingsOpen) { HandleTvSettingsPad(cmd); return true; }     // v1.29 Settings page
        if (TvRefineOpen) { HandleTvRefinePad(cmd); return true; }         // v1.30 Discover Refine
        if (TvSheetOpen) { HandleTvSheetPad(cmd); return true; } // v1.21 status sheet
        if (SeriesOpen) { HandleSeriesPad(cmd); return true; }           // v1.38 Series shelf
        if (GsDetailsOpen) { HandleGsDetailsPad(cmd); return true; }     // v1.45 Game Shelf Details
        if (ProfileOpen) { HandleProfilePad(cmd); return true; }         // v1.43 My Profile
        if (TvDdOpen) { HandleTvDdPad(cmd); return true; }               // v1.30 Discover details
        if (TvVsOpen) { HandleTvVsPad(cmd); return true; }               // v1.40 Want to read › Search VNDB
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inHeader = f is not null && TvHeader.IsAncestorOf(f) && f.IsVisible; // v1.27: the header is the same on every tab
        // v1.44.1 Details over these tabs (opened from My Profile) gets the input, not the tab page under it
        if (inHeader && cmd == NavCommand.Down && !TvDetailsOpen && WallHeaderDown(f!)) { QueueTvHints(); return true; } // v1.61.3 back to the selected poster
        if (inHeader && cmd == NavCommand.Down && !TvDetailsOpen && DiscoverOpen && V80DiscoverHeaderDown(f!)) { QueueTvHints(); return true; } // v1.80 the toolbar (or the landing cards), not the rail
        if (!inHeader && !TvDetailsOpen && WallPad(f, cmd)) { QueueTvHints(); return true; } // v1.56 the Wallpaper view (strip, Continue actions, Down from the toolbar)
        if (TvCollectionsOpen && !inHeader && !TvDetailsOpen) { HandleTvCollectionsPad(cmd); return true; } // v1.24 My Collections
        if (DiscoverOpen && !inHeader && !TvDetailsOpen) { HandleTvDiscoverPad(cmd); return true; }       // v1.27 Discover tab
        if (GsPageShown && !inHeader && !TvDetailsOpen) { HandleGsPagePad(cmd); return true; }           // v1.45 Want to play / Discover games
        bool inTv = f is not null && TvRoot.IsAncestorOf(f) && f.IsVisible;
        if (TvDetailsOpen)
        {
            bool inPanel = f is not null && TvDetails.IsAncestorOf(f);
            if (V5LibPad(inPanel ? f : null, cmd)) { QueueTvHints(); return true; } // v1.75 LB / RB titles, LT / RT screenshots, Read more link
            switch (cmd)
            {
                case NavCommand.Back when _tvReadMore: SetTvReadMore(false, "B"); break; // v1.29: Read more closes first
                case NavCommand.Back when inPanel && TvGalleryBack(f): break; // v1.71 the gallery returns to the actions first
                case NavCommand.Back: CloseTvDetails("B"); break;
                // v1.32 inside Details, Y opens the full Synopsis when there is more to read (and closes it again)
                case NavCommand.Details when _tvReadMore: SetTvReadMore(false, "Y"); break;
                case NavCommand.Details when TvSynopsisAvailable: _tvReadOpener = inPanel ? f : null; SetTvReadMore(true, "Y"); break;
                case NavCommand.Details: break;
                case NavCommand.Menu when inPanel && f!.Tag is "dshot" && f.DataContext is TvShot { ArtPath: not null } artShot && TvDetails.DataContext is EntryViewModel artVm: OpenTvArtFrame(artVm, artShot); break; // v1.56 My Artwork: its picture actions
                case NavCommand.Menu when inPanel && f!.Tag is "dshot": OpenTvShotSheet(f); break; // v1.25 picture actions on its thumbnail
                case NavCommand.Menu when _tvReadMore: break;
                case NavCommand.Menu: OpenTvGameMenu(inPanel && f!.Tag is "dplay" or "dmore" or "dnote" or "dstatus" or "dclose" or "dmtmenu" ? f : TvDetailsPlay); break;
                case NavCommand.PrevTab or NavCommand.NextTab when TvGallerySourceKey(cmd): break; // v1.33 Gallery View: LB My screenshots, RB VNDB
                case NavCommand.PrevTab or NavCommand.NextTab:
                    CloseTvDetails("page changed", refocus: false, animate: false);
                    StepTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB");
                    break;
                case NavCommand.Accept:
                    if (inPanel) PadNavigator.Activate(f!); else PadNavigator.SetFocus(_tvReadMore ? TvDetailsAbout : TvDetailsPlay);
                    break;
                default:
                    if (!inPanel) { PadNavigator.SetFocus(_tvReadMore ? TvDetailsAbout : TvDetailsPlay); break; }
                    TvDetailsNavMove(f!, cmd); // v1.24: reading order, one clear header/body boundary
                    break;
            }
            QueueTvHints();
            return true;
        }
        if (_tvPage == LibraryPage.WantToRead && cmd == NavCommand.Up && f?.Tag is "wdiscover" && TvWantVndbSearch.IsVisible) { PadNavigator.SetFocus(TvWantVndbSearch); OnTvFocus(TvWantVndbSearch); QueueTvHints(); return true; } // v1.75 nothing saved: Up reaches the toolbar
        if (_tvPage == LibraryPage.WantToRead && cmd is NavCommand.Details or NavCommand.Menu)
        {
            // v1.23: Y goes to the shown work's main action; X opens its actions sheet (link, import, update, remove).
            if (_want is null) return true;
            if (cmd == NavCommand.Menu) OpenWantMenu(inTv ? f : TvWantMore, "X");
            else OpenWantDetails(_want, "Y"); // v1.31 the richer Details (its main action is the first button there)
            return true;
        }
        switch (cmd)
        {
            case NavCommand.Details: ToggleTvDetails(f, "Y"); return true;
            case NavCommand.PrevTab: StepTab(-1, "LB"); return true; // v1.22: one tab left / right (Want to read is the third)
            case NavCommand.NextTab: StepTab(1, "RB"); return true;
            case NavCommand.Menu: OpenTvGameMenu(f); return true;
            case NavCommand.Accept:
                if (inTv && f is TextBox tvBox) OpenOsk(tvBox, "A on the search box"); // v1.25
                else if (inTv) PadNavigator.Activate(f!);
                else EnsureTvFocus();
                return true;
            case NavCommand.Back:
                TvBack(f, inTv);
                return true;
            default:
                if (!inTv) { EnsureTvFocus(); return true; }
                if (TvRailMove(f!, cmd)) return true;  // v1.29 the Continue rail
                if (LibCarouselMove(f!, cmd)) return true; // v1.31 the Library carousel
                if (TvQueueNav(f!, cmd)) return true;  // v1.29 Play Next entry, posters and buttons
                if (_tvPage == LibraryPage.WantToRead && WantPanelMove(f!, cmd)) return true; // v1.25
                if (f!.Tag is "cover" && cmd is NavCommand.Left or NavCommand.Right && TvLibraryList.IsAncestorOf(f))
                {
                    // v1.25: Left / Right on a Library cover stay in the grid: the end of a row stops (was: a header button).
                    var side = PadNavigator.Move(TvLibraryList, cmd, null, (_, _) => { });
                    if (side is not null) { OnTvFocus(side); TvReveal(side); }
                    return true;
                }
                if (f.Tag is "cover" && cmd is NavCommand.Up or NavCommand.Down && TvLibraryList.IsAncestorOf(f))
                {
                    // v1.37: Up / Down between Grid rows are chosen in the grid's own coordinates. On the page, a row scrolled up under
                    // the fixed filter bar ended up "further away" than the bar, so Up from row 2 skipped row 1 (seen at Large and
                    // from the 2nd column). Only when there is no row that way does focus leave the grid (Up: the bar, as before).
                    var row = PadNavigator.Move(TvLibraryList, cmd, null, (_, _) => { });
                    if (row is not null) { OnTvFocus(row); TvReveal(row); return true; }
                }
                if (cmd is NavCommand.Left or NavCommand.Right && TvFilterBar.IsAncestorOf(f))
                {
                    // v1.52 Left / Right along the filter bar follow its reading order (a wrapped second line too) and stop at its
                    // ends: a header button slightly above (Sync from phone) used to win over Add a game beside Sort.
                    var bar = PadNavigator.Collect(TvFilterBar, null);
                    int at = bar.IndexOf(f), to = at + (cmd == NavCommand.Right ? 1 : -1);
                    if (at >= 0)
                    {
                        if (to >= 0 && to < bar.Count) { PadNavigator.SetFocus(bar[to]); OnTvFocus(bar[to]); TvReveal(bar[to]); }
                        return true;
                    }
                }
                if (cmd == NavCommand.Down && TvFilterBar.IsAncestorOf(f) && _tvPage == LibraryPage.Library)
                {
                    // v1.54 Down from the toolbar: its wrapped second line, else the selected cover (Grid and Carousel alike; a
                    // spatial search could pick a side cover in the carousel, so the ring and the scene disagreed)
                    var line = PadNavigator.Move(TvFilterBar, cmd, null, (_, _) => { });
                    if (line is not null) { OnTvFocus(line); return true; }
                    if (FocusTvGame(_vm.Selected, "cover")) { Log.Info($"TV toolbar: Down → {PadNavigator.DescribeFocus(this)}"); return true; }
                }
                var moved = PadNavigator.Move(TvRoot, cmd, null, TvEdgeScroll);
                if (moved is not null) { OnTvFocus(moved); TvReveal(moved); }
                return true;
        }
    }

    /// <summary>
    /// B: from a row's Note or Status back to its Play; from the header back to the games; from a game to Desktop Mode
    /// (focus only — A then leaves, so a stray B never drops out of TV Mode).
    /// </summary>
    private void TvBack(FrameworkElement? f, bool inTv)
    {
        if (!inTv) { EnsureTvFocus(); return; }
        if (f!.Tag is "wprimary" or "wrefresh" or "wvndb" or "wmore" or "wshots") { FocusWantCard(null); return; } // v1.23: panel → the work's poster
        if (f.Tag is "wcover" && WantFiltering) { FocusWantSearch("B on a found title"); return; } // v1.40 Search saved: back to the query
        if (f.Tag is "wsearch") { WantSearchBack(); return; } // v1.40
        if (f.Tag is "wsearchclear" or "wvsearch" or "wphone") { FocusWantCard(null); return; } // v1.40
        if (TryProfTripBack(f, fallthrough: false, "B")) return; // v1.44.2 Favorites / Play Next / Want to read opened from My Profile: back to it
        if (f.Tag is "wcover" && ResumeParkedDiscover("B on Want to read")) return; // v1.24: came from Discover → back to it
        if (f.Tag is "note" or "status" or "details" && f.DataContext is EntryViewModel vm) { FocusTvGame(vm, "rcover"); return; }
        if (ReferenceEquals(f, TvQueueEntry) && _tvRecent.Count > 0) { FocusTvRail(null); return; } // v1.29 back up to the rail
        // v1.24: B on a game inside a collection goes back one level, to My Collections on that collection's card.
        if (f.Tag is "cover" or "allgames" or "noresultsclear" && _tvPage == LibraryPage.Library && (_vm.ActiveCollectionId is not null || _tvColSub)) { OpenTvCollectionsPage(_vm.ActiveCollectionId, "B in a collection"); return; }
        // v1.29: B in opened Play Next closes it (focus on its entry); with nothing played yet the entry is all there is
        if (TvQueueSection.IsAncestorOf(f) && _tvPage == LibraryPage.Continue) { SetTvQueueOpen(false, "B", focus: true); return; }
        if (ReferenceEquals(f, TvQueueViewButton)) { FocusTvQueueEntry(); return; } // v1.57 the View button beside the entry
        if (f.Tag is "pick" or "discover" or "wishlist" or "shuffle" or "qview") { FocusTvGame(null, _tvRecent.Count > 0 ? "rcover" : "qposter"); return; }
        if (f.Tag is "search" or "statusfilter" or "clearfilter" or "collections" or "allgames" or "libsort" or "libview" or "gsadd" or "gssteam") { FocusTvGame(null, "cover"); return; }
        if (f.Tag is "wsort" or "wview") { FocusWantCard(null); return; } // v1.36 (v1.56 View)
        if (ReferenceEquals(f, TvShelfSwitch) || ReferenceEquals(f, TvDesktopButton) || ReferenceEquals(f, TvWindowButton) || ReferenceEquals(f, TvSettingsButton) || ReferenceEquals(f, TvProfileButton) || IsTvTabButton(f))
        {
            LeaveTvHeader("B"); // v1.30: never back onto a header button
            return;
        }
        if (TryProfTripBack(f, fallthrough: true, "B")) return; // v1.44.2 B would leave the page: back to My Profile instead
        PadNavigator.SetFocus(TvDesktopButton.IsVisible ? TvDesktopButton : TvWindowButton.IsVisible ? TvWindowButton : TvSettingsButton); // v1.61.1 Muted Wallpaper: Desktop Mode is in the ≡ menu
        QueueTvHints();
    }

    /// <summary>X: the focused game's menu. v1.22: a couch-sized sheet (MainWindow.TvMenu.cs) instead of the desktop context
    /// menu, whose TV scaling never applied (the menu resource is unshared, so the scale was set on a copy).</summary>
    private void OpenTvGameMenu(FrameworkElement? f)
    {
        if (f is { DataContext: PlayNextRowViewModel { Entry: null } gone, Tag: "qposter" }) { OpenTvQueueRowSheet(gone, f); return; } // v1.29 a deleted game's poster
        var vm = f is not null && TvRoot.IsAncestorOf(f) ? f.DataContext as EntryViewModel ?? (f.DataContext as PlayNextRowViewModel)?.Entry : null;
        if (vm is null) return;
        var rowId = (f!.DataContext as PlayNextRowViewModel)?.Id;
        var part = f.Tag as string ?? "play";
        Log.Info($"TV Mode: game menu for '{vm}' (from {part})");
        _tvGameMenuParent = null; // v1.25: X opens the menu on its own (B closes it)
        OpenTvGameSheet(vm, f, part, rowId);
    }

    /// <summary>Keyboard in TV Mode: arrows move like the D-pad, Enter activates, Esc / F11 leave, Ctrl+Tab switches pages.</summary>
    private bool TvKey(KeyEventArgs e)
    {
        if (!_tv) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.FocusedElement is TextBox wtb && WantSearchKey(wtb, key)) return true; // v1.40 Search saved / Search VNDB fields
        if (Keyboard.FocusedElement is TextBox gtb && GsSearchKey(gtb, key)) return true; // v1.45 game catalog search
        if (key == Key.F5 && GamesActive && !OskOpen) { _ = GameShelfSyncNowAsync("F5"); return true; } // v1.46 Sync from phone
        if (key == Key.F2 && !OskOpen && !TvSheetOpen) { SwitchShelf(GamesActive ? Core.Games.Shelf.Vn : Core.Games.Shelf.Games, "F2"); return true; } // v1.45
        if (!OskOpen && !TvSheetOpen && WallpaperViewerKey(key)) return true; // v1.55 View current wallpaper
        if (!OskOpen && !TvSheetOpen && WallEditKey(key)) return true; // v1.71 Edit current wallpaper
        if (!OskOpen && !TvSheetOpen && PosterEditKey(key)) return true; // v1.53 poster editor
        if (!OskOpen && !TvSheetOpen && !PosterEditOpen && !BgPreviewOpen && GameMenuKey(e)) return true; // v1.54 the Game menu
        if (BgResultsKey(key)) return true; // v1.55 Tab: results toolbar ⇄ grid
        if (!OskOpen && !TvSheetOpen && HandleBgCropKey(key)) return true; // v1.58 Crop
        if (!OskOpen && !TvSheetOpen && HandleBgFramingKey(key)) return true; // v1.52 + / − / F / R while framing a background
        if (GsDetailsOpen && !TvSheetOpen && GsDetailsKey(e)) return true; // v1.45
        if (Keyboard.FocusedElement is TextBox tb && ReferenceEquals(tb, TvSearchBox))
        {
            // Typing searches; Enter or Down goes to the covers, Esc leaves the box, Up reaches the header.
            switch (key)
            {
                case Key.Enter or Key.Down or Key.Escape: FocusTvGame(null, "cover"); return true;
                case Key.Up: HandleTvPad(NavCommand.Up); return true;
                case Key.F11: ExitTvMode("F11"); return true;
                default: return false;
            }
        }
        if (TvCollectionsOpen && key is Key.Escape or Key.Back) { TvEscBack(); return true; } // v1.24: Esc goes back, never leaves TV Mode here
        if (TvSettingsOpen && TvSettingsKey(e)) return true; // v1.29
        if (TvRefineOpen && TvRefineKey(e)) return true;     // v1.30
        if (SeriesOpen && !TvSheetOpen && SeriesKey(e)) return true; // v1.38
        if (ProfileOpen && !TvSheetOpen && ProfileKey(e)) return true; // v1.43
        if (TvDdOpen && !TvSheetOpen && TvDdKey(e)) return true; // v1.30
        if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { FocusTvSearch(); return true; }
        if (!TvDetailsOpen && QueueKey(e)) return true; // v1.18 Ctrl+Up / Ctrl+Down / Delete on a Play Next row
        if (TvDetailsOpen && key is Key.Escape or Key.Back) { HandleTvPad(NavCommand.Back); return true; } // v1.29: Read more closes first
        if (TvDetailsOpen && key == Key.I) { HandleTvPad(NavCommand.Details); return true; } // v1.32 I = Y: Read more
        if (V5LibKey(key)) return true; // v1.75 Page Up / Down titles, comma / period screenshots
        if (TvDetailsOpen && PageKeyScroll(key)) return true; // v1.21: Page Up / Down scroll About and Screenshots
        switch (key)
        {
            case Key.I when Keyboard.Modifiers == ModifierKeys.None: HandleTvPad(NavCommand.Details); return true;
            case Key.F11: ExitTvMode("F11"); return true;
            // v1.43 Esc = B everywhere in TV Mode: back one level, and at the top level it stays in TV Mode (B there only moves
            // focus to Desktop Mode). Desktop Mode stays an explicit choice: its header button, the Window menu, or F11.
            case Key.Escape: TvEscBack(); return true;
            case Key.Up: HandleTvPad(NavCommand.Up); return true;
            case Key.Down: HandleTvPad(NavCommand.Down); return true;
            case Key.Left: HandleTvPad(NavCommand.Left); return true;
            case Key.Right: HandleTvPad(NavCommand.Right); return true;
            case Key.Enter or Key.Space: HandleTvPad(NavCommand.Accept); return true;
            case Key.Apps: HandleTvPad(NavCommand.Menu); return true;
            case Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                // v1.22: Ctrl+Tab steps right through Library, Continue, Want to read; Ctrl+Shift+Tab steps left.
                StepTab(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "Ctrl+Shift+Tab" : "Ctrl+Tab"); return true;
        }
        return false;
    }

    // ---------- Footer hints ----------

    private bool _tvHintsQueued;

    private void QueueTvHints()
    {
        if (_tvHintsQueued || !_tv) return;
        _tvHintsQueued = true;
        Dispatcher.BeginInvoke(() => { _tvHintsQueued = false; UpdateTvHints(); UpdateFocusGlow(PadNavigator.FocusOf(this) as FrameworkElement); QueueShotGlow(); }, DispatcherPriority.Loaded); // v1.38 lighting follows focus
    }

    // ---------- Artwork ----------

    /// <summary>The focused game's artwork behind TV Mode: wide art fills the screen; a cover or no art gives its colours as a gradient.</summary>
    private Brush? _tvArtLastGradient;

    private void UpdateTvArt()
    {
        if (!_tv) return;
        int v = ++_tvArtVersion;
        // v1.72 Want to read is a flat page in the theme's colour: no title wallpaper or screenshot is looked up or decoded for it
        SyncWantSurface();
        if (WantFlatPage) { Log.Info("TV scene: Want to read uses the flat page surface (no title art)"); return; }
        if (ApplyTvBackgroundOverride(v)) return; // v1.26 fixed image or theme background
        if (ShowTvDiscoverArt(v)) return; // v1.33 Discover: the focused suggestion's own backdrop
        if (ShowTvFocusArt(v)) return; // v1.50 Game Shelf Want to play / Discover: the focused poster's art
        var wantArt = WantArtSubject(); // v1.23: on Want to read, the focused saved work's cached wide art (or the theme)
        var entry = WallPage == "Collections" ? _wallArtEntry?.Model : _tvPage == LibraryPage.WantToRead ? null
            : WallOn && _vm.Selected is { } cur && !WallShows(cur) && WallSelectedData is EntryViewModel wsel ? wsel.Model // v1.74.1 the selection isn't
            : WallOn && _vm.Selected is { } cur2 && !WallShows(cur2) && WallSelectedData is PlayNextRowViewModel { Entry: { } wq } ? wq.Model // on this page's strip:
            : _vm.Selected?.Model; // the strip's own (focus moves there next); v1.56 a collection tile: its member's wallpaper
        if (entry is null && wantArt is null) { RestoreLastTitleArt($"{CurrentTvTab} has no title selected"); return; } // v1.56 keep the last title's wallpaper
        string artKey = entry is not null ? $"vn:{entry.Id:N}" : $"want:{wantArt!.Value.Item.VnId}";
        NoteRotationSubject(entry?.Id); // v1.52 wallpaper rotation: a new title may change picture on open, and gets its own timer
        var effect = _tvArtEffect is { } te && te.Id == entry?.Id ? te.Effect : (RotationEffect?)null; _tvArtEffect = null;
        var paths = S.Paths; var shots = S.Screenshots;
        double w = Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi());
        double frameW = TvArtHost.ActualWidth * VisualTreeHelperDpi(), frameH = TvArtHost.ActualHeight * VisualTreeHelperDpi(); // v1.67 the band it shows
        // v1.74.1 Compute(peek: true) answers only from memory (decoded picture, colours and game-UI check all cached) and returns null otherwise
        (HeroArtChoice? Choice, BitmapSource? Bmp, (Color, Color, Color) Colors, bool Ui, bool Band)? Compute(bool peek)
        {
            if (entry is null && wantArt is null) return (Choice: (HeroArtChoice?)null, Bmp: (BitmapSource?)null, Colors: Palette(null), Ui: false, Band: false);
            var choice = wantArt is { } wa ? ResolveWantArt(wa.Item, wa.Linked, paths, shots) : ResolveHeroArt(entry!, paths, shots, allowDownload: false, screenshotFallback: true);
            if (wantArt is { } wf && choice.Path is null) choice = ResolveWantFallbackShot(wf.Item, shots); // v1.58 a smaller screenshot before the theme
            // v1.58 no picture at all: the poster's colours as a soft gradient (never the cover itself across the screen)
            string? paletteFrom = choice.Path ?? (wantArt is { } wc && wc.Item.CoverFile is { Length: > 0 } cf ? System.IO.Path.Combine(paths.Root, cf) : entry is not null ? paths.ResolveArt(entry.EffectiveCoverFile) : null);
            // v1.19: never decode above the file's own width (DecodePixelWidth would upscale it, hiding how small it is).
            int native = choice.Path is not null && Art.PixelSize(choice.Path) is { } px ? px.Width : 0;
            int decode = (int)Math.Min(3840, w);
            if (native > 0) decode = Math.Min(decode, native);
            // v1.67 a wallpaper much taller / wider than the screen: only the band the screen shows is decoded and cached (drawn with
            // neutral framing, so the picture on screen is the same); anything else (Fit / Extend, a crop or a turn) as before
            bool custom0 = choice.Kind == HeroArtKind.Background || IsAutoFramed(entry, choice); // v1.71 a framed automatic background too
            var fr0 = choice.Framing;
            bool fill = !(custom0 && fr0?.Fit is ArtFit.Fit or ArtFit.Extend) && (fr0 is null || (!fr0.HasCrop && fr0.Rotate == 0));
            BitmapSource? bmp = null; bool band = false;
            if (choice.Display == HeroDisplay.Wide && choice.Path is not null && fill && native > 0 && Art.PixelSize(choice.Path) is { } nsz)
            {
                bmp = LoadBandCached(choice.Path, decode, new ImageSize(nsz.Width, nsz.Height), (fr0 ?? ArtFraming.Default) with { Fit = ArtFit.Fill }, frameW, frameH, peek);
                band = bmp is not null;
            }
            bmp ??= choice.Display == HeroDisplay.Wide && choice.Path is not null ? LoadCached(choice.Path, decode, peek) : null;
            if (peek && bmp is null && choice.Display == HeroDisplay.Wide && choice.Path is not null) return null; // not decoded yet
            // v1.21: game UI in the backdrop (a screenshot, or a background the user chose): the artwork is kept as it is, and the
            // backing under the footer gets stronger so the game's own buttons don't read as launcher controls.
            bool checkUi = bmp is not null && choice.Kind is HeroArtKind.Screenshot or HeroArtKind.Background;
            if (peek && checkUi && !Art.GameUiKnown(choice.Path)) return null;
            bool ui = checkUi && Art.GameUi(choice.Path)?.HasUi == true;
            var colors = peek ? PalettePeek(paletteFrom) : Palette(paletteFrom);
            if (colors is null) return null;
            return (Choice: (HeroArtChoice?)choice, Bmp: bmp, Colors: colors.Value, Ui: ui, Band: band);
        }
        // v1.74.1 a page switch whose picture is already in memory shows it in the same frame as the new page (no theme frame, no wait)
        if (TvPageCutActive)
        {
            (HeroArtChoice? Choice, BitmapSource? Bmp, (Color, Color, Color) Colors, bool Ui, bool Band)? now = null;
            try { now = Compute(peek: true); } catch (Exception ex) { Log.Warn($"TV scene: in-memory check failed: {ex.Message}"); }
            if (now is { } ready) { Apply(ready, inMemory: true); return; }
        }
        CutStaleTvArt(artKey, entry?.Title ?? wantArt?.Item.Title ?? ""); // v1.74.1 a page switch never shows the new page over another title's picture
        Task.Run(() => Compute(peek: false)!.Value).ContinueWith(t =>
        {
            if (t.IsFaulted || v != _tvArtVersion || !_tv) return;
            Apply(t.Result, inMemory: false);
        }, TaskScheduler.FromCurrentSynchronizationContext());

        void Apply((HeroArtChoice? Choice, BitmapSource? Bmp, (Color, Color, Color) Colors, bool Ui, bool Band) res, bool inMemory)
        {
            var (choice, bmp, (l, m, r), ui, band) = res;
            if (inMemory) Log.Info($"TV scene: '{entry?.Title ?? wantArt?.Item.Title}' ready in memory: shown with the new page");
            // v1.53 Want to read: a saved work with no cached picture yet gets its first suitable VNDB screenshot now (it used to wait
            // for Update from VNDB or Details, so the page stayed blank behind the cards); the answer applies only if it is still focused
            if (wantArt is { } wa2 && bmp is null && wa2.Item.BackgroundArt is null && _wantArtAsked.Add(wa2.Item.VnId)) _ = CacheWantArtAsync(wa2.Item);
            if (entry is not null && bmp is null) _ = CacheTvFallbackShotAsync(entry); // v1.58 the library title's smaller screenshot, once
            if (bmp is null) Log.Info($"TV scene: '{entry?.Title ?? wantArt?.Item.Title}' has no wallpaper or usable screenshot on this PC: {(entry is not null || wantArt?.Item.CoverFile is not null ? "soft gradient from its poster's colours" : "theme background")}");
            else if (choice is { Kind: HeroArtKind.Screenshot } sc && !HeroArt.IsWide(sc.Size)) Log.Info($"TV scene: '{entry?.Title ?? wantArt?.Item.Title}' shows a smaller screenshot ({sc.Size.Width}x{sc.Size.Height}) as its backdrop (no wallpaper or wide screenshot)");
            SetTvArtSoft(null); // v1.50 the blurred-cover layer is only for Game Shelf posters
            ApplyTvDim(); // v1.53 one dimming layer (the v1.21 footer backing is gone; the footer has its own)
            SetTvContrastTint(bmp is null && choice is null ? null : m);
            if (ui) Log.Info($"TV Mode: backdrop for '{entry?.Title}' shows game UI at the bottom (artwork unchanged; dimming {(WallpaperDimOn ? "on" : "off")})");
            // v1.58 no picture: the poster's own colours, kept light enough to read as a soft colour field (×0.55 was near-black)
            double tone = bmp is null ? 0.85 : 0.55;
            TvArtGradient.Background = _tvArtLastGradient = new LinearGradientBrush(new GradientStopCollection
            {
                new(ThemeService.Map(Tone(l, tone)), 0), new(ThemeService.Map(Tone(m, tone)), 0.55), new(ThemeService.Map(Tone(r, tone)), 1),
            }, 0);
            FinishTvArtTransition(); // v1.54 a running change completes first (the layer under it is about to get the new picture)
            var front = _tvArtFrontA ? TvArtA : TvArtB;
            var back = _tvArtFrontA ? TvArtB : TvArtA;
            // v1.51 the scene wallpaper always covers the whole window (proportions kept, cropped around its framing / focus point):
            // no centred band over a colour gradient, no feathered image edges (the user's preference over "fit the whole image").
            back.BlendExposedEdges = false;
            // v1.52 a background the user framed keeps its own Fill/Fit, zoom and position; uncovered edges get the soft edge fill
            bool custom = choice?.Kind == HeroArtKind.Background || IsAutoFramed(entry, choice); // v1.71 Edit current wallpaper on automatic art
            back.ForceFit = custom && choice!.Framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill;
            back.SoftEdges = custom;
            back.Source = bmp;
            back.Framing = band ? null : choice?.Framing; // v1.67 a band is already the framed part
            back.Blur = choice?.Framing?.Blur is ArtBlur.Soft or ArtBlur.Strong ? choice.Framing.Blur : ArtBlur.Off; // v1.83 the Library scene stays sharp unless a preset was chosen
            if (choice?.Framing is { IsDefault: false } sfr) Log.Info($"TV Mode: scene framing for '{entry?.Title}' [{sfr.Describe()}]{(band ? " (band)" : "")}"); // v1.70 verification (same text as the Series backdrop)
            MtSceneFit(back, bmp, choice, band); // v1.69 muted TEST: narrow art whole at the right (a saved Fill crop is kept)
            // v1.54 the set's effect only when the same title's set advanced (timer); a title change is the shared Crossfade
            bool sameTitle = entry is not null && _tvArtShownFor == entry.Id;
            var setEffect = effect is RotationEffect eff && sameTitle && bmp is not null && front.Source is not null && front.Opacity > 0.5 ? eff : (RotationEffect?)null;
            RunTvArtTransition(back, front, bmp is not null, setEffect, entry?.Title ?? wantArt?.Item.Title ?? "(none)");
            if (setEffect is { } ran) Log.Info($"Wallpaper rotation: scene for '{entry?.Title}' changed with {Core.Models.WallpaperSetStore.EffectName(ran)}"); // v1.53 the effect that actually ran
            else if (effect is not null && entry is not null) Log.Info($"Wallpaper rotation: scene for '{entry.Title}' changed with the title Crossfade (a return to the title)");
            _tvArtShownFor = entry?.Id;
            NoteTvArtShown(artKey); // v1.74.1
            if (bmp is not null && entry is not null) _lastUsableArt[WallShelfKey] = entry.Id; // v1.58 the empty Discover page prefers it
            _tvArtFrontA = !_tvArtFrontA;
            if (bmp is not null)
                Dispatcher.BeginInvoke(() => Log.Info($"TV Mode: backdrop {bmp.PixelWidth}x{bmp.PixelHeight} on {TvArtHost.ActualWidth * VisualTreeHelperDpi():0}px: {(back.LastLimited ? "kept sharp (limited enlargement, colour gradient around it)" : "fills the screen")}"), DispatcherPriority.Background);
        }

        static Color Tone(Color c, double k) => Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
    }
}
