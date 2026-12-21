using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Launch;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.38 the TV Mode idle screen (TV Settings › Appearance › Idle screen; off by default). See <see cref="IdleScreen"/> for the
/// rules. Here: the black overlay with the clock, date and (optionally) the last opened title; the inputs that count as
/// activity (keys, mouse buttons / wheel / real movement, every controller command and the right stick); swallowing the
/// input that wakes it; and the display keep-awake request, which is held only while the fullscreen launcher is in front with
/// no game running and is logged whenever it changes.
/// </summary>
public partial class MainWindow
{
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    private const uint ES_CONTINUOUS = 0x80000000, ES_DISPLAY_REQUIRED = 0x00000002;

    private IdleScreen? _idle;
    private DispatcherTimer? _idleTimer;
    private Grid? _idleRoot;
    private StackPanel? _idleBlock;
    private TextBlock? _idleTime, _idleDate, _idleTitle, _idleTitleName;
    private StackPanel? _idleTitleRow;
    private bool _displayHeld;
    private int _idleSeed;
    private POINT _idleCursor;
    private int _idleSwallowed;

    private bool IdleShowing => _idle is { Showing: true };

    /// <summary>Verification only (debug-window launches): VNLIBRARY_DEBUG_IDLE_SECONDS stands in for the delay.</summary>
    private double IdleDelayMinutes => double.TryParse(DebugEnv("VNLIBRARY_DEBUG_IDLE_SECONDS"), out var s) && s > 0 ? s / 60 : WallpaperViewerOpen ? 1 : S.Settings.TvIdleMinutes; // v1.55 the wallpaper viewer: 60 s

    private void InitIdle()
    {
        _idle = new IdleScreen(NowSeconds);
        _idleTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => IdleTick(), Dispatcher);
        _idleTimer.Start();
        // Activity: keys and mouse (a mouse move only when the pointer really moved: layout changes under a still pointer also
        // raise moves). Controller commands arrive through PadHeld / CommandReceived, the right stick through StickScrolled.
        // (keys: first thing in OnPreviewKeyDown, before anything acts on them)
        PreviewMouseDown += (_, e) => { if (IdleActivity("mouse button")) e.Handled = true; };
        PreviewMouseWheel += (_, e) => { if (IdleActivity("mouse wheel")) e.Handled = true; };
        PreviewMouseMove += (_, _) =>
        {
            if (!GetCursorPos(out var p) || (Math.Abs(p.X - _idleCursor.X) <= 3 && Math.Abs(p.Y - _idleCursor.Y) <= 3)) return;
            _idleCursor = p;
            IdleActivity("mouse");
        };
        _pad.CommandReceived += (_, _) => _idle?.Input(NowSeconds); // a command that was let through: activity
        _pad.StickScrolled += _ => _idle?.Input(NowSeconds);
        Deactivated += (_, _) => IdleTick();
        Activated += (_, _) => IdleTick();
        Closing += (_, _) => HoldDisplay(false, "VN Library is closing");
    }

    /// <summary>Input happened. True when it only woke the idle screen (the caller must drop it).</summary>
    private bool IdleActivity(string what)
    {
        if (_idle is null || !_idle.Input(NowSeconds)) return false;
        _idleSwallowed++;
        HideIdle($"woken by {what}; that input was not passed on");
        if (_wallOnly) ExitWallOnly($"{what} (woke the idle screen)"); // v1.61.2 one press brings everything back
        return true;
    }

    /// <summary>A controller command is about to be handled: wakes the idle screen instead when it is up.</summary>
    private bool IdleSwallowsPad() => IdleActivity("the controller");

    /// <summary>v1.55 the idle screen came from the wallpaper viewer: it stays (whatever the idle setting) until woken.</summary>
    private bool _idleFromViewer;
    private IdleContext IdleNow() => new(S.Settings.TvIdleScreen || WallpaperViewerOpen || _idleFromViewer, _tv && !_tvTransition && WindowState != WindowState.Minimized, WindowActivation.OwnsForeground(), _arbiter is not null || _awaiting is not null);

    private void IdleTick()
    {
        if (_idle is null) return;
        var ctx = IdleNow();
        var change = _idle.Tick(NowSeconds, ctx, IdleDelayMinutes);
        HoldDisplay(_idle.KeepDisplayAwake, !ctx.Enabled ? "idle screen off" : !ctx.Fullscreen ? "not in TV Mode" : ctx.GameRunning ? "a game is running" : !ctx.Foreground ? "VN Library is not in front" : "fullscreen launcher in front");
        switch (change)
        {
            case IdleChange.Show: if (WallpaperViewerOpen) { _idleFromViewer = true; CloseWallpaperViewer("idle", toIdle: true); } ShowIdle(); break; // v1.55 waking lands on the same card
            case IdleChange.Move: MoveIdle(animate: true); break;
            case IdleChange.Hide: HideIdle("the launcher is no longer the fullscreen app in front"); break;
        }
        if (IdleShowing) UpdateIdleClock();
    }

    private void HoldDisplay(bool hold, string why)
    {
        if (hold == _displayHeld) return;
        _displayHeld = hold;
        // A verification launch with a stand-in foreground never touches the real display's power state.
        bool real = ForegroundDebug.Override is null;
        if (real) SetThreadExecutionState(hold ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
        Log.Info($"Idle screen: display keep-awake {(hold ? "requested" : "released")} ({why}){(real ? "" : " [test launch: not sent to Windows]")}");
    }

    private void EnsureIdle()
    {
        if (_idleRoot is not null) return;
        _idleRoot = new Grid { Background = Brushes.Black, Visibility = Visibility.Collapsed, Opacity = 0, Cursor = Cursors.None };
        Grid.SetRowSpan(_idleRoot, 9); Grid.SetColumnSpan(_idleRoot, 9);
        Panel.SetZIndex(_idleRoot, 9000);
        System.Windows.Automation.AutomationProperties.SetName(_idleRoot, "Idle screen");
        var canvas = new Canvas();
        _idleBlock = new StackPanel();
        _idleTime = new TextBlock { FontSize = 132, FontWeight = FontWeights.Light, Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)) };
        _idleDate = new TextBlock { FontSize = 38, Margin = new Thickness(6, 2, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x8C, 0x8C, 0x8C)) };
        // v1.81.1 "Last opened · " never trims; the title alone gets a one-line ellipsis, sized to the room right of the block's position
        var grey = new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x6E));
        _idleTitle = new TextBlock { FontSize = 28, Text = "Last opened  ·  ", TextWrapping = TextWrapping.NoWrap, Foreground = grey };
        _idleTitleName = new TextBlock { FontSize = 28, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = grey };
        _idleTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 22, 0, 0), Children = { _idleTitle, _idleTitleName } };
        System.Windows.Automation.AutomationProperties.SetName(_idleTitleName, "Idle last opened title");
        _idleBlock.Children.Add(_idleTime); _idleBlock.Children.Add(_idleDate); _idleBlock.Children.Add(_idleTitleRow);
        canvas.Children.Add(_idleBlock);
        _idleRoot.Children.Add(canvas);
        RootGrid.Children.Add(_idleRoot);
    }

    private void UpdateIdleClock()
    {
        var now = DateTime.Now;
        _idleTime!.Text = now.ToString("t");
        _idleDate!.Text = now.ToString("dddd, d MMMM");
    }

    private void ShowIdle()
    {
        EnsureIdle();
        _idleSeed = Environment.TickCount;
        // the size follows TV Mode's scale, so it reads the same on a 1080p and a 4K screen
        _idleBlock!.LayoutTransform = new ScaleTransform(TvScale.ScaleX, TvScale.ScaleY);
        var last = S.Settings.TvIdleShowTitle ? _vm.Entries.Where(e => e.Model.LastPlayedUtc is not null).OrderByDescending(e => e.Model.LastPlayedUtc).FirstOrDefault() : null;
        _idleTitleName!.Text = last?.Title ?? "";
        _idleTitleRow!.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateIdleClock();
        _idleRoot!.Visibility = Visibility.Visible;
        GetCursorPos(out _idleCursor);
        _idleRoot.UpdateLayout();
        MoveIdle(animate: false);
        int ms = Animate ? 900 : 0;
        if (ms == 0) { _idleRoot.BeginAnimation(OpacityProperty, null); _idleRoot.Opacity = 1; }
        else _idleRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
        StopSounds("idle screen");
        Log.Info($"Idle screen: shown after {IdleScreen.Label(IdleDelayMinutes)} without input (focus stays on {PadNavigator.DescribeFocus(this)}{(last is null ? "" : $"; last opened '{last.Title}'")})");
    }

    /// <summary>The whole block to another safe place (faded out, moved, faded in).</summary>
    private void MoveIdle(bool animate)
    {
        if (_idleRoot is null || _idleBlock is null || _idle is null) return;
        void Place()
        {
            // v1.81.1 the block is drawn through TV Mode's scale (a LayoutTransform: ActualWidth is the unscaled size), so it is placed
            // by its drawn size; 1.38–1.81 placed it by the unscaled one and a long title ran past the right edge at 4K.
            double sx = TvScale.ScaleX, sy = TvScale.ScaleY, areaW = _idleRoot.ActualWidth, areaH = _idleRoot.ActualHeight;
            double margin = 96 * sx;
            FitIdleTitle(Math.Min(areaW * 0.62, areaW - 2 * margin) / sx); // a long title first gets a share of the width (the clock keeps room to move)
            _idleBlock.UpdateLayout();
            var (x, y) = IdleScreen.Place(_idle.Moves, _idleSeed, areaW, areaH, _idleBlock.ActualWidth * sx, _idleBlock.ActualHeight * sy, margin);
            // then the title is measured against what remains from the block's actual position, less the same safe inset on the right
            FitIdleTitle(Math.Min(areaW * 0.62, areaW - margin - x) / sx);
            _idleBlock.UpdateLayout();
            Canvas.SetLeft(_idleBlock, x); Canvas.SetTop(_idleBlock, y);
            double right = x + _idleBlock.ActualWidth * sx;
            Log.Info($"Idle screen: clock at {x:0},{y:0} (place {IdleScreen.Cell(_idle.Moves, _idleSeed) + 1} of 9, move {_idle.Moves}); block {_idleBlock.ActualWidth * sx:0}x{_idleBlock.ActualHeight * sy:0} right edge {right:0} of {areaW:0} (inset {areaW - right:0})" +
                (_idleTitleRow is { Visibility: Visibility.Visible } ? $"; title '{_idleTitleName!.Text}' {(IdleTitleTrimmed ? "trimmed" : "whole")} in {_idleTitleName.MaxWidth * sx:0}" : ""));
        }
        if (!animate || !Animate) { Place(); _idleBlock.BeginAnimation(OpacityProperty, null); _idleBlock.Opacity = 1; return; }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(600));
        fade.Completed += (_, _) =>
        {
            if (!IdleShowing) return;
            Place();
            _idleBlock.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(900)));
        };
        _idleBlock.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The title's room: <paramref name="blockRoom"/> (unscaled units) less the row's margin and the "Last opened" prefix.</summary>
    private void FitIdleTitle(double blockRoom)
    {
        if (_idleTitleRow is null || _idleTitle is null || _idleTitleName is null) return;
        _idleTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double room = blockRoom - _idleTitleRow.Margin.Left - _idleTitle.DesiredSize.Width - 2;
        _idleTitleName.MaxWidth = Math.Max(120, room);
    }

    private bool IdleTitleTrimmed
    {
        get
        {
            if (_idleTitleName is null) return false;
            var ft = new FormattedText(_idleTitleName.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(_idleTitleName.FontFamily, _idleTitleName.FontStyle, _idleTitleName.FontWeight, _idleTitleName.FontStretch), _idleTitleName.FontSize, Brushes.White, 1.0);
            return ft.WidthIncludingTrailingWhitespace > _idleTitleName.MaxWidth;
        }
    }

    private void HideIdle(string why)
    {
        _idleFromViewer = false;
        if (_idleRoot is null || _idleRoot.Visibility != Visibility.Visible) return;
        void Done() { _idleRoot.BeginAnimation(OpacityProperty, null); _idleRoot.Opacity = 0; _idleRoot.Visibility = Visibility.Collapsed; }
        if (!Animate) Done();
        else
        {
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            a.Completed += (_, _) => { if (!IdleShowing) Done(); };
            _idleRoot.BeginAnimation(OpacityProperty, a);
        }
        _pad.Disarm(); // a button still held from the wake press does nothing when released and pressed again counts afresh
        Log.Info($"Idle screen: hidden ({why}); page and focus unchanged: {PadNavigator.DescribeFocus(this)}");
    }
}
