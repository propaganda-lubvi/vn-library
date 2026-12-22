using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Native;

namespace VNLibrary.Services;

/// <summary>A window that handles controller commands itself before the generic behaviour (the main window).</summary>
public interface IPadHost
{
    /// <summary>Return true when the command was handled.</summary>
    bool HandlePad(NavCommand command);

    /// <summary>
    /// v1.21 right stick: scroll the content that reads like a page (Details, the full synopsis) by <paramref name="delta"/>
    /// device-independent pixels, without moving focus. Returns a short name of what scrolled, or null when nothing can.
    /// </summary>
    string? ScrollPad(double delta, out double applied);

    /// <summary>
    /// v1.35 whether a horizontal left-stick tilt browses screenshots now (TV Discover browse and Details with two or more frames,
    /// nothing in front): then a fresh tilt is one frame and focus stays; otherwise the stick moves focus as before.
    /// </summary>
    bool StickBrowsesFrames();

    /// <summary>
    /// v1.38 why the window isn't taking controller presses right now (a game it started is opening, closing, or drawn over
    /// it), or null when it is. Asked for every command.
    /// </summary>
    string? PadHeld();

    /// <summary>v1.38 a press was dropped because of <see cref="PadHeld"/>.</summary>
    void NotePadHeld(string what, string why);
}

/// <summary>v1.20: a dialog with its own controller rules (Back to a predictable control, sidebar ↔ page). False = generic.</summary>
public interface IPadDialog
{
    bool HandlePad(NavCommand command);
}

/// <summary>v1.21: a dialog that chooses what the right stick scrolls (otherwise: the scroll area around focus, or the largest one).</summary>
public interface IPadScrollDialog
{
    ScrollViewer? PadScrollTarget();
}

/// <summary>
/// v1.14 controller navigation for VN Library's own windows. The controller is opened only while a VN Library window (the main
/// window, a dialog, a menu or a message box) is in front, so a game, Steam Input and other apps never see VN Library holding
/// it. D-pad / left stick move focus between visible controls, A activates, B goes back or closes, X opens the focused game's
/// menu, LB/RB switch Library and Continue. Mouse and keyboard keep working as before; the focus halo shows only after a
/// controller press and hides again on mouse or keyboard input.
/// </summary>
public sealed class PadNavigator
{
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Win32.POINT p);
    private const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_COMMAND = 0x0111, BM_CLICK = 0x00F5;

    private readonly Window _main;
    private readonly IPadHost _host;
    private readonly DispatcherTimer _timer;
    private readonly PadNavInput _input = new() { MarkHorizontalStick = true }; // v1.35 the stick can browse screenshots (see Handle)
    private readonly List<NavCommand> _buffer = new();
    private IDisposable? _lease;
    private volatile bool _disarm = true;
    private volatile bool _active;
    private bool _enabled;
    private FocusHalo? _halo;
    private Win32.POINT _cursorAtPad;
    // v1.21 right stick (written on the input thread, read on the UI thread)
    private double _stickVelocity;
    private bool _stickArmed;
    private int _stickLoopQueued;
    private DispatcherTimer? _stickTimer;
    private readonly System.Diagnostics.Stopwatch _stickClock = new();
    private double _stickLast, _stickTotal;
    private long _stickStartTick;
    private string? _stickWhat;
    private double _simVelocity;
    private long _simUntil;

    /// <summary>Last input came from the controller (the focus halo is shown).</summary>
    public bool PadMode { get; private set; }
    public event Action? PadModeChanged;
    /// <summary>v1.17: every controller command (source "pad" or "debug"), before it is handled.</summary>
    public event Action<NavCommand, string>? CommandReceived;

    /// <summary>v1.16: controls that draw their own focus outline (TV Mode); the halo is not added on top of them.</summary>
    public static Func<FrameworkElement, bool>? OwnsFocusVisual { get; set; }

    /// <summary>
    /// v1.60.2 an inherited flag: controls under an element with this set draw their own focus ring inside their bounds (the in-game
    /// Friends panel), so the shared halo (4 px outside the control) is not added. Outside rings were cut by scroll viewports there.
    /// </summary>
    public static readonly DependencyProperty DrawsOwnFocusRingProperty = DependencyProperty.RegisterAttached(
        "DrawsOwnFocusRing", typeof(bool), typeof(PadNavigator), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static void SetDrawsOwnFocusRing(DependencyObject d, bool v) => d.SetValue(DrawsOwnFocusRingProperty, v);
    public static bool GetDrawsOwnFocusRing(DependencyObject d) => (bool)d.GetValue(DrawsOwnFocusRingProperty);

    // ---------- v1.20 verification fallback for menus ----------
    // A test instance runs on a separate, never-active desktop, so a menu item can't take keyboard focus there. In verification
    // launches only (ActivationGuard.Enabled), the navigator then keeps its own "menu cursor": the item is highlighted exactly
    // as when focused (same ring), and A / B / arrows act on it. Normal launches always use real keyboard focus.
    private static ContextMenu? _openMenu;
    private static MenuItem? _menuCursor;
    private static readonly System.Reflection.PropertyInfo? Highlighted = typeof(MenuItem).GetProperty("IsHighlighted");

    /// <summary>Focus a menu item (or, in a verification launch that can't focus it, highlight it as the menu cursor).</summary>
    public static void FocusMenuItem(MenuItem? mi)
    {
        if (mi is null) return;
        // v1.26 verification launches: focusing a submenu item of an unfocused menu makes WPF close that submenu, so only the
        // cursor moves there (normal runs always focus).
        if (!(ActivationGuard.Enabled && mi.Parent is MenuItem)) mi.Focus();
        if (mi.IsKeyboardFocused || !ActivationGuard.Enabled) return;
        if (_menuCursor is not null && !ReferenceEquals(_menuCursor, mi)) Highlighted?.SetValue(_menuCursor, false);
        _menuCursor = mi;
        Highlighted?.SetValue(mi, true);
    }

    private static ComboBoxItem? _comboCursor;

    /// <summary>Focus a drop-down item (verification launches: the combo cursor, outlined by the halo, when focus can't move).</summary>
    private static void FocusComboItem(ComboBoxItem? item)
    {
        if (item is null) return;
        item.Focus();
        _comboCursor = item.IsKeyboardFocused || !ActivationGuard.Enabled ? null : item;
    }

    private static ComboBoxItem? ComboCursor =>
        _comboCursor is { IsVisible: true } c && ItemsControl.ItemsControlFromItemContainer(c) is ComboBox { IsDropDownOpen: true } ? c : null;

    /// <summary>v1.28 a context menu is open (a layer for the interface sounds).</summary>
    public static bool MenuOpen => _openMenu is { IsOpen: true };
    /// <summary>v1.28 the menu item a command is on (keyboard focus, or the verification cursor), else null.</summary>
    public static object? MenuFocus => MenuCursor ?? (Keyboard.FocusedElement as MenuItem);
    /// <summary>v1.28 how many times a control was pressed through <see cref="Activate"/> (an A press that did something).</summary>
    public static int Activations { get; private set; }

    private static MenuItem? MenuCursor => _menuCursor is { IsVisible: true } c && _openMenu is { IsOpen: true } ? c : null;

    public PadNavigator(Window main, IPadHost host)
    {
        _main = main;
        _host = host;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => UpdateLease(), main.Dispatcher);
        InputManager.Current.PreProcessInput += OnPreProcessInput;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => { _openMenu = s as ContextMenu; _menuCursor = null; }));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler((s, _) => { if (ReferenceEquals(_openMenu, s)) { _openMenu = null; _menuCursor = null; } }));
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, _) => { if (PadMode) QueueHalo(); }), true);
        main.Closed += (_, _) => { _timer.Stop(); ReleaseLease("window closed"); };
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (value) { _timer.Start(); UpdateLease(); }
            else { _timer.Stop(); ReleaseLease("controller navigation turned off"); SetPadMode(false); }
        }
    }

    /// <summary>Require every button to be released before the next command (launch hand-off, return from a game).</summary>
    public void Disarm() => _disarm = true;

    // ---------- Controller lease (input thread ↔ UI thread) ----------

    private void UpdateLease()
    {
        bool want = _enabled && WindowActivation.OwnsForeground();
        if (want && _lease is null)
        {
            _disarm = true;
            _active = true;
            _lease = GamepadService.Shared.Acquire(OnTick);
            Log.Info("Controller navigation: listening (VN Library is in front)");
        }
        else if (!want && _lease is not null) ReleaseLease("VN Library is no longer in front");
    }

    private void ReleaseLease(string why)
    {
        _active = false;
        var l = Interlocked.Exchange(ref _lease, null);
        if (l is null) return;
        // Stopping the input thread waits for SDL to shut down; never make the UI wait for it.
        Task.Run(l.Dispose);
        Log.Info($"Controller navigation: released the controller ({why})");
    }

    private void OnTick(in GamepadSnapshot snap, double dt)
    {
        LastButtons = snap.Connected ? snap.Buttons : 0; // v1.60.1 the overlay waits for B to be released before the game gets focus
        if (!_active) return;
        if (!WindowActivation.OwnsForeground()) { _disarm = true; return; } // a game or another app took over between UI checks
        if (_disarm) { _input.Disarm(); _disarm = false; _stickArmed = false; }
        _buffer.Clear();
        // v1.44.2 while a picture is framed the left stick moves it smoothly (analog) and never moves focus
        var navSnap = snap;
        if (Volatile.Read(ref _lsCapture) != 0)
        {
            Volatile.Write(ref _lsX, snap.Connected ? snap.LeftX : 0);
            Volatile.Write(ref _lsY, snap.Connected ? snap.LeftY : 0);
            navSnap = snap with { LeftX = 0, LeftY = 0 };
            if (snap.Connected && Math.Abs(snap.LeftX) + Math.Abs(snap.LeftY) > LsDeadZone && Interlocked.CompareExchange(ref _lsLoopQueued, 1, 0) == 0)
                _main.Dispatcher.BeginInvoke(StartLsLoop, DispatcherPriority.Input);
        }
        _input.Update(navSnap, dt, _buffer);
        // v1.21 right stick: after a disarm (start, a game handed back) it must rest once before it scrolls, like the buttons.
        double v = snap.Connected ? StickScroll.Velocity(snap.RightX, snap.RightY) : 0;
        if (!_stickArmed) { if (v == 0 && _input.Armed) _stickArmed = true; v = 0; }
        Volatile.Write(ref _stickVelocity, v);
        if (v != 0 && Interlocked.CompareExchange(ref _stickLoopQueued, 1, 0) == 0)
            _main.Dispatcher.BeginInvoke(StartStickLoop, DispatcherPriority.Input);
        bool repeat = _input.LastWasRepeat;
        foreach (var c in _buffer) Post(c, "pad", repeat && IsMove(c));
    }

    // ---------- v1.53 queued moves: no backlog, measured ----------

    private int _queuedMoves, _moveGen, _queuedX;
    /// <summary>Measurement only: VNLIBRARY_DEBUG_V152_PAD=1 queues every command as v1.52 did (the before/after comparison).</summary>
    internal static readonly bool V152Queue = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_V152_PAD") == "1";
    private NavCommand? _lastQueuedDir;
    private static readonly double TickMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    private static bool IsMove(NavCommand c) => c is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right
        or NavCommand.StickLeft or NavCommand.StickRight or NavCommand.StickLeftRepeat or NavCommand.StickRightRepeat;
    private static NavCommand Dir(NavCommand c) => c switch
    {
        NavCommand.StickLeft or NavCommand.StickLeftRepeat => NavCommand.Left,
        NavCommand.StickRight or NavCommand.StickRightRepeat => NavCommand.Right,
        _ => c,
    };

    /// <summary>
    /// v1.53 a controller command from the input thread to the UI thread. Before, every repeat of a held direction was queued even
    /// while the UI thread was busy (a layout, a decode upload, a save), so moves piled up and kept running after the stick was
    /// released or reversed. Now a hold-to-repeat move is dropped while another move is still waiting (the next repeat comes 120 ms
    /// later), and waiting repeats of the old direction are dropped once the direction changes. Fresh presses are always kept.
    /// Each handled command is timed (queue wait, handler, first frame after it) for <see cref="PadLatency"/>.
    /// </summary>
    private void Post(NavCommand cmd, string source, bool repeat)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        bool move = IsMove(cmd);
        int gen = 0;
        if (cmd == NavCommand.MenuRepeat)
        {
            // v1.82.1 a held X never builds a backlog (a busy UI thread would keep deleting after release): one waiting at most
            if (Interlocked.CompareExchange(ref _queuedX, 1, 0) != 0) { PadLatency.Dropped(cmd, "a repeat is still waiting"); return; }
            _main.Dispatcher.BeginInvoke(() => { Volatile.Write(ref _queuedX, 0); Handle(cmd, source); }, DispatcherPriority.Input);
            return;
        }
        if (move)
        {
            var dir = Dir(cmd);
            lock (this)
            {
                if (_lastQueuedDir != dir) { _moveGen++; _lastQueuedDir = dir; }
                gen = _moveGen;
                if (repeat && _queuedMoves > 0 && !V152Queue) { PadLatency.Dropped(cmd, "a move is still waiting"); return; }
                _queuedMoves++;
            }
        }
        _main.Dispatcher.BeginInvoke(() =>
        {
            if (move)
            {
                bool stale;
                lock (this) { _queuedMoves--; stale = repeat && gen != _moveGen && !V152Queue; }
                if (stale) { PadLatency.Dropped(cmd, "direction changed"); return; }
            }
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            Handle(cmd, source);
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            PadLatency.Handled(cmd, (t1 - t0) * TickMs, (t2 - t1) * TickMs, t0, move);
        }, DispatcherPriority.Input);
    }

    /// <summary>
    /// v1.53 verification: a direction held on a stand-in controller, driven exactly like a real one (a background thread at the real
    /// 250 Hz poll rate through <see cref="PadNavInput"/> and <see cref="Post"/>), e.g. "Right:3000,Left:1200" (D-pad) or with
    /// "stick" first (left stick). Each step is held for its time; the last one is released. Times are logged by <see cref="PadLatency"/>.
    /// </summary>
    public void SimulateHold(string plan)
    {
        var parts = plan.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool stick = parts.Count > 0 && parts[0] == "stick";
        if (stick) parts.RemoveAt(0);
        // v1.82.1 "Off" (the controller disconnected) and "Rest" (everything released) steps, e.g. "Menu:1500,Off:300"
        var steps = parts.Select(p => p.Split(':')).Select(a => (Dir: a[0] is "Off" or "Rest" ? (NavCommand)(-1 - (a[0] == "Off" ? 1 : 0)) : Enum.Parse<NavCommand>(a[0]), Ms: int.Parse(a[1]))).ToList();
        PadLatency.Begin(plan);
        Log.Info($"Pad hold (debug): {plan}");
        var th = new Thread(() =>
        {
            var input = new PadNavInput { MarkHorizontalStick = true };
            var buf = new List<NavCommand>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double last = 0;
            void Feed(GamepadSnapshot s)
            {
                double now = clock.Elapsed.TotalSeconds;
                buf.Clear(); input.Update(s, now - last, buf); last = now;
                bool rep = input.LastWasRepeat;
                foreach (var c in buf) Post(c, "debug", rep && IsMove(c));
            }
            var rest = GamepadSnapshot.Disconnected with { Connected = true };
            Feed(rest); Thread.Sleep(4);
            foreach (var (dir, ms) in steps)
            {
                var snap = (int)dir == -2 ? GamepadSnapshot.Disconnected : (int)dir == -1 ? rest : stick
                    ? rest with { LeftX = dir == NavCommand.Left ? -1 : dir == NavCommand.Right ? 1 : 0, LeftY = dir == NavCommand.Up ? -1 : dir == NavCommand.Down ? 1 : 0 }
                    : rest with { Buttons = GamepadSnapshot.Bit(dir switch { NavCommand.Left => VNLibrary.Core.Models.PadButton.DpadLeft, NavCommand.Right => VNLibrary.Core.Models.PadButton.DpadRight, NavCommand.Up => VNLibrary.Core.Models.PadButton.DpadUp,
                        // v1.62 held face buttons too (held B must close one layer only)
                        NavCommand.Back => VNLibrary.Core.Models.PadButton.East, NavCommand.Accept => VNLibrary.Core.Models.PadButton.South,
                        NavCommand.Menu => VNLibrary.Core.Models.PadButton.West, NavCommand.Window => VNLibrary.Core.Models.PadButton.Start, NavCommand.PrevTab => VNLibrary.Core.Models.PadButton.LeftShoulder,
                        NavCommand.NextTab => VNLibrary.Core.Models.PadButton.RightShoulder, NavCommand.Details => VNLibrary.Core.Models.PadButton.North,
                        _ => VNLibrary.Core.Models.PadButton.DpadDown }) };
                var until = clock.Elapsed.TotalMilliseconds + ms;
                while (clock.Elapsed.TotalMilliseconds < until) { Feed(snap); Thread.Sleep(4); }
            }
            PadLatency.Released();
            for (int i = 0; i < 10; i++) { Feed(rest); Thread.Sleep(4); }
            _main.Dispatcher.BeginInvoke(() => PadLatency.Report("released"), DispatcherPriority.ContextIdle);
        }) { IsBackground = true, Name = "pad hold (debug)" };
        th.Start();
    }

    /// <summary>v1.30 verification hook: the left stick held horizontally at <paramref name="x"/> for <paramref name="ms"/>, then released;
    /// fed through the same <see cref="PadNavInput"/> as a real controller (press threshold, hold delay, repeat rate).</summary>
    public void SimulateLeftStick(float x, int ms)
    {
        var input = new PadNavInput { MarkHorizontalStick = true };
        var buf = new List<NavCommand>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        int sent = 0;
        Log.Info($"Left stick (debug): held at {x:0.00} for {ms} ms");
        input.Update(GamepadSnapshot.Disconnected with { Connected = true }, 0.016, buf); // rest first (arms the input)
        buf.Clear();
        var t = new DispatcherTimer(DispatcherPriority.Input, _main.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        t.Tick += (_, _) =>
        {
            double now = clock.Elapsed.TotalSeconds;
            bool held = now * 1000 < ms;
            var snap = new GamepadSnapshot(true, 0, held ? x : 0, 0, 0, 0, 0, 0);
            buf.Clear();
            input.Update(snap, now - last, buf);
            last = now;
            foreach (var c in buf) { sent++; Handle(c, "pad"); }
            if (!held) { t.Stop(); Log.Info($"Left stick (debug): released after {ms} ms, {sent} command(s)"); }
        };
        t.Start();
    }

    // ---------- v1.44.2 left stick as an analog control (framing a picture) ----------

    private const double LsDeadZone = 0.2;
    private int _lsCapture, _lsLoopQueued;
    private float _lsX, _lsY;
    private float _lsSimX, _lsSimY;
    private long _lsSimUntil;
    private DispatcherTimer? _lsTimer;
    private readonly System.Diagnostics.Stopwatch _lsClock = new();
    private double _lsLast;

    /// <summary>While true the left stick is read as an analog control (<see cref="LeftStickMoved"/>), not as directions.</summary>
    public bool LeftStickCaptured
    {
        get => Volatile.Read(ref _lsCapture) != 0;
        set { Volatile.Write(ref _lsCapture, value ? 1 : 0); if (!value) { Volatile.Write(ref _lsX, 0); Volatile.Write(ref _lsY, 0); } }
    }

    /// <summary>The captured left stick, about every 12 ms while it is pushed: x, y (−1..1 after the dead zone, eased; SDL: +y is
    /// down) and the seconds since the last call.</summary>
    public event Action<double, double, double>? LeftStickMoved;

    /// <summary>Verification hook: the captured left stick held at (x, y) for <paramref name="ms"/>.</summary>
    public void SimulateLeftAnalog(float x, float y, int ms)
    {
        Volatile.Write(ref _lsSimX, x); Volatile.Write(ref _lsSimY, y);
        Volatile.Write(ref _lsSimUntil, Environment.TickCount64 + ms);
        Log.Info($"Left stick (debug): analog ({x:0.00}, {y:0.00}) for {ms} ms");
        if (Interlocked.CompareExchange(ref _lsLoopQueued, 1, 0) == 0) StartLsLoop();
    }

    private void StartLsLoop()
    {
        _lsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Input, (_, _) => LsFrame(), _main.Dispatcher);
        if (_lsTimer.IsEnabled) return;
        _lsClock.Restart();
        _lsLast = 0;
        _lsTimer.Start();
        LsFrame();
    }

    private void LsFrame()
    {
        bool sim = Environment.TickCount64 < Volatile.Read(ref _lsSimUntil);
        double x = sim ? Volatile.Read(ref _lsSimX) : Volatile.Read(ref _lsX), y = sim ? Volatile.Read(ref _lsSimY) : Volatile.Read(ref _lsY);
        double now = _lsClock.Elapsed.TotalSeconds, dt = _lsLast == 0 ? 1 / 60.0 : Math.Clamp(now - _lsLast, 0, 0.05);
        _lsLast = now;
        double mag = Math.Sqrt(x * x + y * y);
        if (!LeftStickCaptured || mag <= LsDeadZone || _host.PadHeld() is not null)
        {
            _lsTimer?.Stop();
            Interlocked.Exchange(ref _lsLoopQueued, 0);
            return;
        }
        // past the dead zone, eased (a light push moves slowly for fine placement, a full push quickly)
        double t = Math.Clamp((mag - LsDeadZone) / (1 - LsDeadZone), 0, 1), k = Math.Pow(t, 1.6) / mag;
        SetPadMode(true);
        LeftStickMoved?.Invoke(x * k, y * k, dt);
    }

    // ---------- v1.21 right-stick scrolling ----------

    /// <summary>Verification hook: act as if the right stick were held at <paramref name="velocity"/> (px/s) for <paramref name="ms"/>.</summary>
    public void SimulateStick(double velocity, int ms)
    {
        Volatile.Write(ref _simVelocity, velocity);
        Volatile.Write(ref _simUntil, Environment.TickCount64 + ms);
        Log.Info($"Stick scroll (debug): right stick held at {velocity:0} px/s for {ms} ms");
        if (Interlocked.CompareExchange(ref _stickLoopQueued, 1, 0) == 0) StartStickLoop();
    }

    private double CurrentStickVelocity() =>
        Environment.TickCount64 < Volatile.Read(ref _simUntil) ? Volatile.Read(ref _simVelocity) : Volatile.Read(ref _stickVelocity);

    /// <summary>Fired while the right stick scrolls (prompts switch to the controller, like any controller input).</summary>
    public event Action<string>? StickScrolled;

    private void StartStickLoop()
    {
        _stickTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(12), DispatcherPriority.Input, (_, _) => StickFrame(), _main.Dispatcher);
        if (_stickTimer.IsEnabled) return;
        _stickClock.Restart();
        _stickLast = 0;
        _stickTotal = 0;
        _stickWhat = null;
        _stickTimer.Start();
        StickFrame();
    }

    private void StickFrame()
    {
        double v = CurrentStickVelocity();
        if (v != 0 && _host.PadHeld() is not null) v = 0; // v1.38: nothing scrolls while a game is opening, closing or in the way
        double now = _stickClock.Elapsed.TotalSeconds;
        double dt = _stickLast == 0 ? 1 / 60.0 : now - _stickLast;
        _stickLast = now;
        if (v == 0 || (!_enabled && Environment.TickCount64 >= Volatile.Read(ref _simUntil)))
        {
            // Released: stop at once (no glide), and report what happened once per push.
            _stickTimer?.Stop();
            Interlocked.Exchange(ref _stickLoopQueued, 0);
            if (_stickWhat is not null) Log.Info($"Stick scroll: {_stickWhat} scrolled {_stickTotal:+0;-0} px over {Environment.TickCount64 - _stickStartTick} ms stopped on release; focus stays on {DescribeFocus(_main)}");
            _stickWhat = null;
            return;
        }
        double delta = StickScroll.Step(v, dt);
        string? what = ScrollTarget(delta, out double applied);
        if (what is null) return;
        if (_stickWhat is null) { _stickStartTick = Environment.TickCount64; SetPadMode(true); StickScrolled?.Invoke(what); }
        _stickWhat = what;
        _stickTotal += applied;
    }

    /// <summary>The topmost VN Library window scrolls: a dialog's scroll area, or the main window's reading content.</summary>
    private string? ScrollTarget(double delta, out double applied)
    {
        applied = 0;
        if (TryPopupOpen()) return null; // a menu or drop-down is open: the stick does nothing there
        var windows = Application.Current.Windows.OfType<Window>().ToList();
        var dialog = windows.LastOrDefault(w => w.IsVisible && w.Owner is not null && !ReferenceEquals(w, _main));
        // v1.60.1 an active window of its own (the in-game overlay) scrolls itself, never the launcher under it
        if (windows.FirstOrDefault(w => w.IsActive && w.Owner is null && !ReferenceEquals(w, _main) && w is IPadScrollDialog) is { } own) dialog = own;
        if (dialog is not null)
        {
            var sv = (dialog as IPadScrollDialog)?.PadScrollTarget() ?? DefaultScroll(dialog);
            if (sv is null || sv.ScrollableHeight <= 0) return null;
            double to = Math.Clamp(sv.VerticalOffset + delta, 0, sv.ScrollableHeight);
            applied = to - sv.VerticalOffset;
            sv.ScrollToVerticalOffset(to);
            return $"{dialog.GetType().Name} {(sv.Name is { Length: > 0 } n ? n : "scroll area")}";
        }
        return _host.ScrollPad(delta, out applied);
    }

    private static bool TryPopupOpen() => Keyboard.FocusedElement is MenuItem or ComboBoxItem || MenuCursor is not null || ComboCursor is not null;

    /// <summary>The scroll area around focus if it can scroll, else the largest scrollable one in the window.</summary>
    public static ScrollViewer? DefaultScroll(Window w)
    {
        if (FocusOf(w) is DependencyObject f)
            for (var sv = FindAncestor<ScrollViewer>(f); sv is not null; sv = FindAncestor<ScrollViewer>(VisualTreeHelper.GetParent(sv)))
                if (sv.ScrollableHeight > 0 && sv.IsVisible) return sv;
        ScrollViewer? best = null;
        Walk(w);
        return best;

        void Walk(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is UIElement { IsVisible: false }) continue;
                if (c is ScrollViewer sv && sv.ScrollableHeight > 0 && sv.ViewportHeight > (best?.ViewportHeight ?? 0) && sv is not { Parent: ComboBox }) best = sv;
                Walk(c);
            }
        }
    }

    // ---------- Dispatch ----------

    /// <summary>Handle one command on the UI thread. <paramref name="source"/> is "pad" or "debug" (verification hook).</summary>
    /// <summary>v1.44 when the last controller (or posted) command was handled (Environment.TickCount64).</summary>
    public static long LastCommandTick { get; private set; }
    private static ulong _lastButtons;
    /// <summary>v1.60.1 the buttons held in the last controller sample read for navigation (0 when none is connected).</summary>
    public static ulong LastButtons { get => Interlocked.Read(ref _lastButtons); private set => Interlocked.Exchange(ref _lastButtons, value); }

    public void Handle(NavCommand cmd, string source)
    {
        if (!_enabled && source == "pad") return;
        if (source is "pad" or "padsim")
        {
            // v1.38: the launcher navigates only while one of its windows is the foreground window at the moment the command
            // is handled (it was queued from the input thread), and never while a game it started is opening, closing or
            // drawn over it. "padsim" is the verification stand-in for a real controller and takes the same checks.
            if (!WindowActivation.OwnsForeground()) { _disarm = true; _host.NotePadHeld($"Pad {cmd}", "VN Library is not the foreground window"); return; }
            if (_host.PadHeld() is { } held) { _disarm = true; _host.NotePadHeld($"Pad {cmd}", held); return; }
        }
        LastCommandTick = Environment.TickCount64; // v1.44 background refreshes wait until the controller rests
        if (cmd == NavCommand.MenuRepeat)
        {
            // v1.82.1 held X: only the main window's on-screen keyboard uses it (held Delete); never menus, dialogs or the generic mover
            if (MenuOpen || Keyboard.FocusedElement is MenuItem or ComboBoxItem) return;
            try { _host.HandlePad(cmd); } catch (Exception ex) { Log.Error("Controller command MenuRepeat failed", ex); }
            return;
        }
        if (cmd.IsStickMark() || cmd is NavCommand.FramePrev or NavCommand.FrameNext)
        {
            // v1.35 the left stick's horizontal marks: a frame step where screenshots are browsed (repeats dropped: the stick returns
            // to neutral between frames), plain Left / Right everywhere else (menus, dialogs, Refine, the other tabs).
            bool frames;
            try { frames = MenuCursor is null && Keyboard.FocusedElement is not (MenuItem or ComboBoxItem) && _host.StickBrowsesFrames(); }
            catch (Exception ex) { Log.Warn($"Stick frames check failed: {ex.Message}"); frames = false; }
            if (cmd.Resolve(frames) is not { } resolved) return;
            cmd = resolved;
        }
        CommandReceived?.Invoke(cmd, source); // v1.17: a deliberate controller input (drift never produces a command)
        SetPadMode(true);
        string where;
        Window scope = _main;
        try
        {
            if (cmd == NavCommand.Window && (Keyboard.FocusedElement is MenuItem or ComboBoxItem || MenuCursor is not null || GetActiveWindow() is var aw && aw != 0 && WindowActivation.ClassName(aw) == "#32770"))
                where = "ignored (menu or message box open)";
            else if (TryWin32Dialog(cmd)) where = "message box";
            else if (TryPopup(cmd)) where = "menu";
            else
            {
                var windows = Application.Current.Windows.OfType<Window>().ToList();
                var active = windows.FirstOrDefault(w => w.IsActive);
                // v1.60.1 the in-game overlay is a window of its own (no owner): it takes the commands whenever it is the foreground window
                if (WindowActivation.OverlayWindow != 0 && Core.Native.Win32.GetForegroundWindow() == WindowActivation.OverlayWindow)
                    active = windows.FirstOrDefault(w => new System.Windows.Interop.WindowInteropHelper(w).Handle == WindowActivation.OverlayWindow) ?? active;
                // A modal dialog (Edit, Settings, Controller…) takes the commands even if Windows still reports its owner active.
                var dialog = windows.LastOrDefault(w => w.IsVisible && w.Owner is not null && !ReferenceEquals(w, _main));
                if (dialog is not null && (active is null || ReferenceEquals(active, _main)) && (ComponentDispatcher.IsThreadModal || source == "debug")) active = dialog;
                if (active is null && source == "debug") active = _main;
                if (active is null) return;
                if (ReferenceEquals(active, _main)) { if (!_host.HandlePad(cmd)) Generic(_main, cmd, null); where = "main"; }
                else { DialogCommand(active, cmd); where = active.GetType().Name; scope = active; }
            }
        }
        catch (Exception ex) { Log.Error($"Controller command {cmd} failed", ex); return; }
        Log.Info($"Pad {cmd} ({source}, {where}) → focus {DescribeFocus(scope)}");
        // v1.26 verification: where focus settles once deferred work (sheet close, page switch) has run.
        if (source == "debug")
            _main.Dispatcher.BeginInvoke(() => Log.Info($"Pad {cmd} settled → focus {DescribeFocus(scope)}"), System.Windows.Threading.DispatcherPriority.ContextIdle);
        QueueHalo();
    }

    /// <summary>
    /// The element a controller command starts from: keyboard focus while the window is active, otherwise the window's
    /// logical focus (verification runs, or a command racing a focus change).
    /// </summary>
    public static IInputElement? FocusOf(DependencyObject? inWindow)
    {
        var w = inWindow as Window ?? (inWindow is null ? null : Window.GetWindow(inWindow));
        if (Keyboard.FocusedElement is MenuItem or ComboBoxItem) return Keyboard.FocusedElement;
        if (w is null) return Keyboard.FocusedElement;
        // v1.20: an active window without keyboard focus anywhere (during activation, or a window that can't take it) still
        // has its logical focus; a controller command starts from there.
        if (w.IsActive && Keyboard.FocusedElement is { } kf) return kf;
        return FocusManager.GetFocusedElement(w);
    }

    /// <summary>Focus a control (logical focus when its window isn't active, so it gets keyboard focus on activation).</summary>
    /// <summary>v1.46 may refuse a focus move (the on-screen keyboard keeps focus on its keys while it is open).</summary>
    public static Func<FrameworkElement, bool>? FocusGate { get; set; }

    public static void SetFocus(FrameworkElement e)
    {
        if (FocusGate?.Invoke(e) == false) return;
        var w = Window.GetWindow(e);
        if (w is null || w.IsActive) { if (e.Focus() || w is null) return; } // v1.20: fall through when keyboard focus can't move
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(e) ?? w, e);
    }

    public static string DescribeFocus(DependencyObject? inWindow = null)
    {
        var f = FocusOf(inWindow ?? Application.Current?.MainWindow);
        if (f is not MenuItem && MenuCursor is { } cursor) f = cursor;
        else if (f is not ComboBoxItem && ComboCursor is { } ccursor) f = ccursor;
        return f switch
        {
            null => "(none)",
            ListBoxItem { DataContext: { } dc } => $"cover '{dc}'",
            MenuItem mi => $"menu item '{(System.Windows.Automation.AutomationProperties.GetName(mi) is { Length: > 0 } an ? an : mi.Header)}'",
            FrameworkElement fe when System.Windows.Automation.AutomationProperties.GetName(fe) is { Length: > 0 } n => $"{fe.GetType().Name} '{n}'",
            FrameworkElement { Name.Length: > 0 } fe => $"{fe.GetType().Name} '{fe.Name}'",
            ContentControl { Content: string s } cc => $"{cc.GetType().Name} '{s}'",
            _ => f.GetType().Name,
        };
    }

    /// <summary>A Win32 message box of ours is in front: arrows move between its buttons, A presses, B cancels.</summary>
    private static bool TryWin32Dialog(NavCommand cmd)
    {
        // The UI thread's active window: a message box shown by VN Library (it runs its own modal loop on this thread).
        var fg = GetActiveWindow();
        if (fg == 0 || WindowActivation.ClassName(fg) != "#32770") return false;
        var focus = GetFocus();
        var target = focus != 0 ? focus : fg;
        switch (cmd)
        {
            case NavCommand.Left or NavCommand.Up: Key(target, 0x25); break;   // VK_LEFT
            case NavCommand.Right or NavCommand.Down: Key(target, 0x27); break; // VK_RIGHT
            case NavCommand.Accept:
                if (focus != 0 && WindowActivation.ClassName(focus) == "Button") PostMessageW(focus, BM_CLICK, 0, 0);
                else Key(target, 0x0D);
                break;
            case NavCommand.Back: PostMessageW(fg, WM_COMMAND, 2 /* IDCANCEL */, 0); break;
        }
        return true;

        static void Key(nint h, int vk) { PostMessageW(h, WM_KEYDOWN, vk, 1); PostMessageW(h, WM_KEYUP, vk, unchecked((nint)0xC0000001)); }
    }

    /// <summary>A context menu or a combo box list is open: move through its items, A chooses, B / X close.</summary>
    private static bool TryPopup(NavCommand cmd)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is not (MenuItem or ContextMenu) && ActivationGuard.Enabled && _openMenu is { IsOpen: true } om)
            focused = (DependencyObject?)MenuCursor ?? om; // verification launch: the menu cursor stands in for keyboard focus
        else if (ActivationGuard.Enabled && MenuCursor is { IsVisible: true } mc && focused is MenuItem fm && !ReferenceEquals(fm, mc) && !mc.IsKeyboardFocused)
            focused = mc; // v1.26 verification: a submenu item the cursor is on (its parent may hold real focus)
        if (focused is MenuItem or ContextMenu)
        {
            var menu = focused as ContextMenu ?? ItemsControl.ItemsControlFromItemContainer(focused) as ItemsControl;
            var item = focused as MenuItem;
            if (menu is null) return false;
            var items = menu.Items.OfType<object>().Select(o => menu.ItemContainerGenerator.ContainerFromItem(o) as MenuItem ?? o as MenuItem)
                .Where(m => m is { IsVisible: true, IsEnabled: true }).Cast<MenuItem>().ToList();
            switch (cmd)
            {
                case NavCommand.Up or NavCommand.Down:
                    if (items.Count == 0) break;
                    int i = item is null ? -1 : items.IndexOf(item);
                    int next = i < 0 ? (cmd == NavCommand.Down ? 0 : items.Count - 1) : (i + (cmd == NavCommand.Down ? 1 : -1) + items.Count) % items.Count;
                    FocusMenuItem(items[next]);
                    break;
                case NavCommand.Right:
                    if (item is { HasItems: true }) { item.IsSubmenuOpen = true; item.Dispatcher.BeginInvoke(() => FocusMenuItem(FirstItem(item)), DispatcherPriority.Loaded); }
                    break;
                case NavCommand.Accept:
                    if (ActivationGuard.Enabled) Log.Info($"Menu accept: item '{(item is null ? "(none)" : System.Windows.Automation.AutomationProperties.GetName(item))}', cursor '{(MenuCursor is null ? "(none)" : System.Windows.Automation.AutomationProperties.GetName(MenuCursor))}', keyboard {Keyboard.FocusedElement?.GetType().Name}");
                    if (item is null) break;
                    if (item.HasItems) { item.IsSubmenuOpen = true; item.Dispatcher.BeginInvoke(() => FocusMenuItem(FirstItem(item)), DispatcherPriority.Loaded); }
                    else if (ActivationGuard.Enabled && !item.IsKeyboardFocusWithin)
                    {
                        // v1.26 verification launches only: the menu never has keyboard focus there, and automation Invoke doesn't
                        // raise Click for a submenu item in an unfocused popup. Click it the way the mouse would: close, then click.
                        Log.Info($"Menu item '{System.Windows.Automation.AutomationProperties.GetName(item)}' clicked (verification: no menu focus)");
                        for (DependencyObject? d = item; d is not null && !item.StaysOpenOnClick; d = ItemsControl.ItemsControlFromItemContainer(d))
                            if (d is ContextMenu cmenu) { cmenu.IsOpen = false; break; } else if (d is MenuItem { Parent: ContextMenu root }) { root.IsOpen = false; break; }
                        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                    }
                    else if (UIElementAutomationPeer.CreatePeerForElement(item)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider inv) inv.Invoke();
                    break;
                case NavCommand.Left or NavCommand.Back or NavCommand.Menu:
                    if (menu is MenuItem parent) { parent.IsSubmenuOpen = false; FocusMenuItem(parent); }
                    else if (menu is ContextMenu cm) cm.IsOpen = false;
                    break;
            }
            return true;
        }
        if (focused is not ComboBoxItem && ComboCursor is { } ccur) focused = ccur;
        if (focused is ComboBoxItem cbi && ItemsControl.ItemsControlFromItemContainer(cbi) is ComboBox combo)
        {
            switch (cmd)
            {
                case NavCommand.Up or NavCommand.Down:
                    int idx = combo.ItemContainerGenerator.IndexFromContainer(cbi) + (cmd == NavCommand.Down ? 1 : -1);
                    if (idx >= 0 && idx < combo.Items.Count && combo.ItemContainerGenerator.ContainerFromIndex(idx) is ComboBoxItem n) FocusComboItem(n);
                    break;
                case NavCommand.Accept:
                    combo.SelectedItem = combo.ItemContainerGenerator.ItemFromContainer(cbi);
                    combo.IsDropDownOpen = false;
                    _comboCursor = null;
                    SetFocus(combo);
                    break;
                case NavCommand.Back or NavCommand.Menu:
                    combo.IsDropDownOpen = false;
                    _comboCursor = null;
                    SetFocus(combo);
                    break;
            }
            return true;
        }
        return false;
    }

    private static MenuItem? FirstItem(MenuItem parent) =>
        parent.Items.OfType<object>().Select(o => parent.ItemContainerGenerator.ContainerFromItem(o) as MenuItem ?? o as MenuItem)
            .FirstOrDefault(m => m is { IsVisible: true, IsEnabled: true });

    /// <summary>A WPF dialog (Edit, Controller, Settings, VNDB, Steam import): spatial focus, A activates, B cancels, LB/RB change tabs.</summary>
    private static void DialogCommand(Window dialog, NavCommand cmd)
    {
        if (dialog is IPadDialog own && own.HandlePad(cmd)) return;
        switch (cmd)
        {
            case NavCommand.Back:
                var cancel = Collect(dialog, null).OfType<Button>().FirstOrDefault(b => b.IsCancel);
                if (cancel is not null) Activate(cancel);
                else dialog.Close();
                return;
            case NavCommand.PrevTab or NavCommand.NextTab:
                var tabs = FindAncestor<TabControl>(Keyboard.FocusedElement as DependencyObject) ?? FindDescendant<TabControl>(dialog);
                if (tabs is not null && tabs.Items.Count > 0)
                    tabs.SelectedIndex = Math.Clamp(tabs.SelectedIndex + (cmd == NavCommand.NextTab ? 1 : -1), 0, tabs.Items.Count - 1);
                return;
            default:
                Generic(dialog, cmd, null);
                return;
        }
    }

    /// <summary>Moves focus or activates within <paramref name="root"/>. Returns false when nothing happened.</summary>
    public static bool Generic(FrameworkElement root, NavCommand cmd, Func<FrameworkElement, bool>? exclude)
    {
        switch (cmd)
        {
            case NavCommand.Accept:
                return FocusOf(root) is FrameworkElement f && IsWithin(root, f) && Activate(f);
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                return Move(root, cmd, exclude) is not null;
            default:
                return false;
        }
    }

    /// <summary>Spatial move from the focused control to the nearest one in <paramref name="dir"/>; returns the new focus.</summary>
    /// <param name="edgeScroll">Called instead of a line scroll when nothing lies further up or down (v1.15: the main page glides).</param>
    /// <param name="rowFirst">v1.20 forms: Up / Down by rows (<see cref="SpatialNav.PickRowFirst"/>).</param>
    public static FrameworkElement? Move(FrameworkElement root, NavCommand dir, Func<FrameworkElement, bool>? exclude, Action<ScrollViewer, NavCommand>? edgeScroll = null, bool rowFirst = false)
    {
        var focused = FocusOf(root) as FrameworkElement;
        if (focused is Slider s && dir is NavCommand.Left or NavCommand.Right && IsWithin(root, s))
        {
            s.Value = Math.Clamp(s.Value + (dir == NavCommand.Right ? 1 : -1) * Math.Max(s.SmallChange, (s.Maximum - s.Minimum) / 40), s.Minimum, s.Maximum);
            return s;
        }
        var cands = Collect(root, exclude);
        if (cands.Count == 0) return null;
        var rects = cands.Select(c => RectIn(c, root)).ToList();
        FrameworkElement? target;
        if (focused is null || !IsTarget(focused) || !IsWithin(root, focused) || RectIn(focused, root) is not { W: > 0 } from)
        {
            // Nothing focused yet: start at the top-left control.
            int first = Enumerable.Range(0, cands.Count).Where(i => rects[i].W > 0).OrderBy(i => rects[i].Y).ThenBy(i => rects[i].X).FirstOrDefault(-1);
            target = first < 0 ? null : cands[first];
        }
        else
        {
            int i = rowFirst ? SpatialNav.PickRowFirst(from, dir, rects) : SpatialNav.Pick(from, dir, rects);
            target = i < 0 ? null : cands[i];
            if (target is null)
            {
                // Nothing further that way: scroll the surrounding list or page instead, so long text stays readable.
                if (FindAncestor<ScrollViewer>(focused) is { } sv && dir is NavCommand.Up or NavCommand.Down)
                {
                    if (edgeScroll is not null) edgeScroll(sv, dir);
                    else if (dir == NavCommand.Up) sv.LineUp(); else sv.LineDown();
                }
                return null;
            }
        }
        if (target is null) return null;
        SetFocus(target);
        if (edgeScroll is null) target.BringIntoView(); // the main window reveals it itself (smoothly)
        return target;
    }

    /// <summary>Focusable controls a controller can land on, in window order.</summary>
    public static List<FrameworkElement> Collect(DependencyObject root, Func<FrameworkElement, bool>? exclude)
    {
        var list = new List<FrameworkElement>();
        Walk(root);
        return list;

        void Walk(DependencyObject d)
        {
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is UIElement { IsVisible: false }) continue;
                if (c is FrameworkElement fe && IsTarget(fe))
                {
                    if (fe.IsEnabled && fe.Focusable && fe.Opacity > 0.05 && (exclude is null || !exclude(fe))) list.Add(fe);
                    continue; // never descend into a control
                }
                Walk(c);
            }
        }
    }

    private static bool IsTarget(FrameworkElement fe) => fe is ButtonBase or ListBoxItem or TextBoxBase or Slider or ComboBox or PasswordBox or TabItem;

    public static NavRect RectIn(FrameworkElement e, Visual root)
    {
        try
        {
            if (!root.IsAncestorOf(e)) return default;
            var r = e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
            return new NavRect(r.X, r.Y, r.Width, r.Height);
        }
        catch (InvalidOperationException) { return default; }
    }

    private static bool IsWithin(DependencyObject root, DependencyObject e) => root is Visual v && e is Visual ev && (ReferenceEquals(v, ev) || v.IsAncestorOf(ev));

    /// <summary>Press a control the way a click would: buttons are invoked, check boxes toggled, radio buttons and tabs selected.</summary>
    public static bool Activate(FrameworkElement e)
    {
        Activations++;
        switch (e)
        {
            case ComboBox cb:
                cb.IsDropDownOpen = true;
                cb.Dispatcher.BeginInvoke(() =>
                {
                    var c = cb.SelectedIndex >= 0 ? cb.ItemContainerGenerator.ContainerFromIndex(cb.SelectedIndex) : cb.ItemContainerGenerator.ContainerFromIndex(0);
                    FocusComboItem(c as ComboBoxItem);
                }, DispatcherPriority.Loaded);
                return true;
            case TextBoxBase tb:
                tb.Focus();
                if (tb is TextBox t) t.SelectAll();
                return true;
            case ListBoxItem li:
                li.IsSelected = true;
                return true;
            case TabItem ti:
                ti.IsSelected = true;
                return true;
        }
        var peer = UIElementAutomationPeer.CreatePeerForElement(e);
        if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider inv) { inv.Invoke(); return true; }
        if (peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider sel) { sel.Select(); return true; }
        if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider tog) { tog.Toggle(); return true; }
        return false;
    }

    public static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindDescendant<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    // ---------- Pad mode and the focus halo ----------

    private void SetPadMode(bool on)
    {
        if (on) GetCursorPos(out _cursorAtPad);
        if (PadMode == on) return;
        PadMode = on;
        PadFocus.Set(on); // v1.22: one focus indicator (the halo) while the controller is in use
        QueueHalo();
        PadModeChanged?.Invoke();
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (!PadMode) return;
        var ev = e.StagingItem.Input.RoutedEvent;
        if (ev == Keyboard.PreviewKeyDownEvent || ev == Mouse.PreviewMouseDownEvent || ev == Mouse.PreviewMouseWheelEvent)
            SetPadMode(false);
        else if (ev == Mouse.PreviewMouseMoveEvent && GetCursorPos(out var p) && (Math.Abs(p.X - _cursorAtPad.X) > 3 || Math.Abs(p.Y - _cursorAtPad.Y) > 3))
            SetPadMode(false); // a real move (layout changes under a still cursor also raise mouse moves)
    }

    private bool _haloQueued;

    private void QueueHalo()
    {
        if (_haloQueued) return;
        _haloQueued = true;
        _main.Dispatcher.BeginInvoke(() => { _haloQueued = false; UpdateHalo(); }, DispatcherPriority.Loaded);
    }

    /// <summary>v1.15: the cover whose own outline shows the controller focus (covers get no separate halo).</summary>
    private Controls.TiltPoster? _ringPoster;

    /// <summary>The cover that currently shows the controller focus ring (diagnostics).</summary>
    public Controls.TiltPoster? FocusRingPoster => _ringPoster;

    /// <summary>
    /// v1.20: the window whose focus the halo shows: an owned dialog (Settings, Discover…) when it is in front or modal,
    /// else the main window. Before, only the main window's focus was outlined, so dialogs showed no controller focus.
    /// </summary>
    private Window HaloScope()
    {
        var windows = Application.Current?.Windows.OfType<Window>().ToList() ?? new();
        var active = windows.FirstOrDefault(w => w.IsActive);
        if (active is not null && !ReferenceEquals(active, _main) && active.IsVisible) return active;
        var dialog = windows.LastOrDefault(w => w.IsVisible && w.Owner is not null && !ReferenceEquals(w, _main));
        return dialog is not null && (ComponentDispatcher.IsThreadModal || active is null) ? dialog : _main;
    }

    private void UpdateHalo()
    {
        var focused = PadMode ? (Keyboard.FocusedElement is ComboBoxItem cbi ? cbi : (FrameworkElement?)ComboCursor ?? FocusOf(HaloScope()) as FrameworkElement) : null;
        var poster = focused is ListBoxItem li && PresentationSource.FromVisual(li)?.RootVisual is Window ? FindDescendantPoster(li) as Controls.TiltPoster : null;
        if (!ReferenceEquals(_ringPoster, poster))
        {
            if (_ringPoster is not null) _ringPoster.FocusRing = false; // back to the normal selected / unselected look
            _ringPoster = poster;
            if (poster is not null) poster.FocusRing = true;
        }
        UIElement? target = poster is null ? HaloTarget(focused) : null;
        if (_halo is not null && ReferenceEquals(_halo.AdornedElement, target)) { _halo.InvalidateVisual(); return; }
        if (_halo is not null)
        {
            AdornerLayer.GetAdornerLayer(_halo.AdornedElement)?.Remove(_halo);
            _halo = null;
        }
        if (target is null) return;
        var layer = AdornerLayer.GetAdornerLayer(target);
        if (layer is null) return;
        var accent = (Application.Current?.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0xF2, 0xA4, 0x88);
        _halo = new FocusHalo(target, accent);
        layer.Add(_halo);
    }

    private static UIElement? HaloTarget(FrameworkElement? f)
    {
        if (f is null || f is MenuItem or ContextMenu or Window || f is ListBox) return null;
        // Menus draw their own highlight; v1.20: a combo box's open list gets the halo too (its own highlight is faint).
        if (f is not ComboBoxItem && PresentationSource.FromVisual(f)?.RootVisual is not Window) return null;
        if (OwnsFocusVisual?.Invoke(f) == true) return null;
        if (GetDrawsOwnFocusRing(f)) return null; // v1.60.2
        if (f is ListBoxItem li && FindDescendantPoster(li) is { } poster) return poster;
        return f;
    }

    private static UIElement? FindDescendantPoster(DependencyObject root) => FindDescendant<Controls.TiltPoster>(root);

    /// <summary>
    /// One clear ring around the control the controller is on (the TV focus style): a dark edge, a white core and a soft accent
    /// glow, so it reads on light and dark surfaces alike and differs from the selected, checked and hover looks (which never
    /// use white outlines). v1.20: combo box items get an inset ring that stays inside their list (a dialog explains what
    /// left / right do on a focused slider in its own footer).
    /// </summary>
    /// <summary>v1.69 the focus ring's colour and width (white 3 px unless a TV theme sets its own; muted TEST: warm white, 4 px).</summary>
    public static Color RingColor { get; set; } = Colors.White;
    public static double RingWidth { get; set; } = 3;

    private sealed class FocusHalo : Adorner
    {
        // v1.22: ONE outline: a white 3 px ring with only a faint soft shadow under it for light surfaces. Before, an accent glow, a
        // dark band and the white core were drawn as three rings, and with the button's own focus border and an accent "saved"
        // border it read as several stacked borders. The ring is concentric with the control's own corners.
        private readonly Pen _core, _shade;
        private readonly double _radius, _inflate;

        public FocusHalo(UIElement adorned, Color accent) : base(adorned)
        {
            IsHitTestVisible = false;
            _core = new Pen(new SolidColorBrush(RingColor), RingWidth); _core.Freeze(); // v1.69 a theme may tint and thicken the ring (muted TEST)
            _shade = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00)), 6); _shade.Freeze();
            _inflate = adorned is ComboBoxItem ? -2.5 : 4;
            double own = adorned is Controls.TiltPoster p ? p.CornerRadius : adorned is ComboBoxItem ? 4 : CornerOf(adorned) ?? 8;
            _radius = Math.Max(2, own + _inflate);
        }

        /// <summary>The control's own corner radius (its template's outer Border), so the ring follows the same curve.</summary>
        private static double? CornerOf(UIElement e)
        {
            if (e is Border b0) return b0.CornerRadius.TopLeft;
            if (e is Control c && c.Template?.FindName("Bd", c) is Border bd) return bd.CornerRadius.TopLeft;
            return VisualTreeHelper.GetChildrenCount(e) > 0 && VisualTreeHelper.GetChild(e, 0) is Border b ? b.CornerRadius.TopLeft : null;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var r = new Rect(AdornedElement.RenderSize);
            r.Inflate(_inflate, _inflate);
            if (r.Width <= 0 || r.Height <= 0) return;
            dc.DrawRoundedRectangle(null, _shade, r, _radius, _radius);
            dc.DrawRoundedRectangle(null, _core, r, _radius, _radius);
        }
    }
}
