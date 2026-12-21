using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;

namespace VNLibrary.Controls;

/// <summary>
/// v1.61.2 a horizontal poster strip that scrolls with the mouse the way a carousel should, and wraps.
/// <list type="bullet">
/// <item><b>Ring</b>: when the posters are wider than the view (plus one), every poster is drawn once at its place on a ring
/// (a per-poster TranslateTransform; the ScrollViewer stays at 0): after the last comes the first and before the first the last,
/// with no copies, so focus, automation and the open action always belong to the one real poster. Fewer posters: a plain strip that
/// doesn't scroll for nothing.</item>
/// <item><b>Drag</b>: after 8 px of mostly sideways movement with the left button held the strip follows the pointer in either
/// direction; on release it keeps going in the pointer's recent direction (the last 90 ms) and slows down (distance ∝ speed); a slow
/// release settles on the nearest poster edge. A new press stops it where it is (and that press opens nothing). A click without a drag
/// reaches the poster; the release after a drag never does.</item>
/// </list>
/// The owner keeps the selection: dragging never changes it; <see cref="EnsureVisible"/> brings a poster into view the short way round.
/// </summary>
public sealed class RingStrip
{
    private readonly ScrollViewer _sv;
    private readonly StackPanel _row;
    private readonly Func<IReadOnlyList<FrameworkElement>> _items;
    private readonly Func<double> _step;
    private readonly string _name;
    // v1.61.3 motion ran on WPF's render clock (CompositionTarget.Rendering); 1.61.2 used a 15 ms DispatcherTimer that drifted against
    // the display. v1.64: the drag follows each pointer move (QueueDragApply) and the coast / glide step once per display frame (FrameClock),
    // both outside WPF's animation mode, which held frames back while the mouse was in use (the flick hitch).
    private bool _running;
    private double? _dragX;
    private double _vel, _target;
    private bool _gliding, _coasting;
    private Point? _down;
    private double _downPos;
    private bool _dragging, _swallow;
    private FrameworkElement? _pressed;
    private readonly List<(double T, double X)> _samples = new();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double NowMs => Clock.Elapsed.TotalMilliseconds; // TickCount64 moves in ~15 ms steps: too coarse for a flick
    /// <summary>A press and release on a poster without a drag (the poster never sees the press, so a press that turns into a drag
    /// neither focuses nor selects it).</summary>
    public event Action<FrameworkElement>? Clicked;

    /// <summary>The strip's position in layout units: the ScrollViewer offset (plain), or any real number (ring).</summary>
    public double Pos { get; private set; }
    public bool Ring { get; private set; }
    /// <summary>v1.61.3 Single poster: the owner shows one poster in the first slot; the strip stays a plain, unscrolled row.</summary>
    public bool Suspended { get; set; }
    public bool Moving => _running || _dragging; // v1.64 a drag no longer runs on the render clock
    /// <summary>Raised after every change of position (realize faces, place the caption).</summary>
    public event Action? Moved;
    /// <summary>Verification: posted mouse moves have no real button down.</summary>
    public Func<bool>? HeldOverride { get; set; }
    public Func<bool> Animate { get; set; } = () => true;

    public RingStrip(ScrollViewer sv, StackPanel row, Func<IReadOnlyList<FrameworkElement>> items, Func<double> step, string name)
    {
        _sv = sv; _row = row; _items = items; _step = step; _name = name;
        _sv.Background ??= Brushes.Transparent; // v1.62 a press between posters (a short ring's empty stretch) starts a drag too
        // the ScrollViewer must not scroll a focused poster's layout slot into view while the ring places it
        _row.RequestBringIntoView += (_, e) => { if (Ring) e.Handled = true; };
        _sv.PreviewMouseLeftButtonDown += OnDown;
        _sv.PreviewMouseMove += OnMove;
        _sv.PreviewMouseLeftButtonUp += OnUp;
        _sv.LostMouseCapture += (_, _) => { if (_dragging && HeldOverride?.Invoke() != true) EndDrag(0); };
        _sv.SizeChanged += (_, _) => Refresh();
    }

    private double Step => Math.Max(1, _step());
    private double View => _sv.ViewportWidth > 0 ? _sv.ViewportWidth : _sv.ActualWidth;
    /// <summary>v1.63 the view width (the owner re-anchors the selection when it changes).</summary>
    public double ViewWidth => View;
    private double Length => _items().Count * Step;
    /// <summary>v1.62 the ring's circumference: the posters, plus an empty stretch when they all fit in the view (a short library), so a
    /// poster leaving one edge comes back in from the other edge off screen and the strip still drags, coasts and wraps.</summary>
    /// <remarks>v1.63 a whole number of steps, so a poster that comes round the seam lands on the same card grid as the others (1.62's
    /// View + Step put it a fraction of a step off: a sliver of one poster and a gap beside it on the first opening). It is still at least
    /// View − margin + Step, so a poster wraps only while it is out of sight on both sides.</remarks>
    private double Period => Math.Max(Length, (Math.Ceiling(Math.Max(0, View - Margin) / Step - 1e-6) + 1) * Step);
    private double Margin => _row.Margin.Left;
    /// <summary>The empty space between two posters (step minus a poster's width).</summary>
    private double Gap => _items().FirstOrDefault() is { } f && (f.ActualWidth > 0 ? f.ActualWidth : f.Width) is var w and > 0 ? Math.Max(0, Step - w) : 0;
    /// <summary>v1.63 every poster fits in the view at once (a short library): the ring rests on a full row with the empty slot out of sight.</summary>
    public bool FullFit => Ring && _items().Count * Step - Gap <= View - 2 * Inset + 0.5;

    /// <summary>v1.74 room kept free at both ends of the view (layout units): the rest grid starts <see cref="Inset"/> in from the view's left
    /// edge and a selected poster is kept that far from either edge, so a focus outline drawn outside the card is never cut by the view's
    /// clip (1.63–1.73: cards flush with both edges, the outermost poster's ring was cut).</summary>
    public double Inset { get; set; }
    /// <summary>v1.74 a plain row that never wraps (My Collections' rail ends in its + New tile).</summary>
    public bool NoWrap { get; set; }
    /// <summary>v1.77 a plain strip rests on its card grid after a move to a card (My Collections): the leftmost card in view is whole,
    /// label and focus ring included, except at the strip's far end.</summary>
    public bool SnapPlain { get; set; }
    /// <summary>v1.77 how far a plain strip can scroll (0 when everything fits).</summary>
    public double PlainMax => LinearMax;
    private double Anchor => Margin - Inset;

    /// <summary>v1.63 the card grid: at these positions every poster's left edge is a whole number of steps from the view's left edge
    /// (the row margin is taken into account), so a view that is a whole number of cards wide shows only complete cards.</summary>
    private double SnapDown(double p) => Anchor + Math.Floor((p - Anchor) / Step + 1e-6) * Step;
    private double SnapUp(double p) => Anchor + Math.Ceiling((p - Anchor) / Step - 1e-6) * Step;
    private double SnapNear(double p) => Anchor + Math.Round((p - Anchor) / Step) * Step;

    /// <summary>v1.63 a short ring's rest position nearest <paramref name="p"/> where every poster shows. The ring's empty stretch always
    /// sits between the last poster and the first, so the full row is the one with the first poster in the first slot (once per turn).</summary>
    private double NearestFullRow(double p)
    {
        double period = Period;
        return p + (Mod(Anchor - p + period / 2, period) - period / 2); // the short way round to the anchor (mod period)
    }

    private double LinearMax => Math.Max(0, _sv.ExtentWidth - _sv.ViewportWidth);

    /// <summary>Ring or plain for the current posters and width; the position carries over. Call after the posters change.</summary>
    public void Refresh()
    {
        var items = _items();
        bool ring = !Suspended && !NoWrap && items.Count >= 2 && View > 0; // v1.62 a short library too (1.61.2–1.61.3: a plain strip that refused to drag)
        if (ring != Ring)
        {
            if (ring) { Pos = _sv.HorizontalOffset; _sv.ScrollToHorizontalOffset(0); }
            else { foreach (var b in items) MoveOf(b).X = 0; Pos = Math.Clamp(Mod(Pos, Math.Max(1, Period)), 0, LinearMax); _sv.ScrollToHorizontalOffset(Pos); }
            Ring = ring;
            Log.Info($"{_name}: {(ring ? $"ring ({items.Count} posters wrap{(Length < View + Step ? ", short: an empty stretch closes the ring" : "")})" : "plain strip")}");
        }
        if (Ring) { if (_sv.HorizontalOffset != 0) _sv.ScrollToHorizontalOffset(0); Place(); }
        else Pos = _sv.HorizontalOffset;
    }

    private static double Mod(double v, double m) => m <= 0 ? 0 : ((v % m) + m) % m;

    /// <summary>The ring offset of poster <paramref name="i"/> from the strip's left edge (layout units, before the row margin).</summary>
    public double XOf(int i)
    {
        double step = Step;
        if (!Ring) return i * step - _sv.HorizontalOffset;
        return Mod(i * step - Pos + step, Period) - step;
    }

    private void Place()
    {
        var items = _items();
        double step = Step;
        for (int i = 0; i < items.Count; i++)
        {
            var t = MoveOf(items[i]);
            double x = XOf(i) - i * step;
            if (Math.Abs(t.X - x) > 0.01) t.X = x;
        }
    }

    /// <summary>v1.61.3 each poster's render transform is one group: a scale (the owner's selection styling: Carousel, Minimal's Titles)
    /// then the ring's offset. Either side changes only its own part, so styling never undoes the ring's placement or the reverse.</summary>
    public static (ScaleTransform Scale, TranslateTransform Move) PartsOf(FrameworkElement b)
    {
        if (b.RenderTransform is TransformGroup { IsFrozen: false } g && g.Children.Count == 2 && g.Children[0] is ScaleTransform { IsFrozen: false } s && g.Children[1] is TranslateTransform { IsFrozen: false } m)
            return (s, m);
        double x = b.RenderTransform is TranslateTransform old ? old.X : 0;
        s = new ScaleTransform(1, 1); m = new TranslateTransform(x, 0);
        b.RenderTransformOrigin = new Point(0.5, 1);
        b.RenderTransform = new TransformGroup { Children = { s, m } };
        return (s, m);
    }

    private static TranslateTransform MoveOf(FrameworkElement b) => PartsOf(b).Move;

    private void SetPos(double p)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Ring) { Pos = p; Place(); }
        else { Pos = Math.Clamp(p, 0, LinearMax); _sv.ScrollToHorizontalOffset(Pos); }
        Moved?.Invoke();
        Stats.Updates++; Stats.UpdateMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (Trace) T($"s{(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0}");
    }

    /// <summary>Stops any coast or glide where the strip is.</summary>
    public void Stop() { StopFrames(); _gliding = _coasting = false; _vel = 0; }

    private void StartFrames()
    {
        if (_running) return;
        _running = true;
        (_clock ??= new FrameClock(_sv.Dispatcher, OnFrame)).Start();
    }

    private FrameClock? _clock;
    private double _lastApply;
    private bool _applyQueued;

    /// <summary>v1.64 the pointer's newest position is applied once per dispatcher pass at Render priority (several moves between two
    /// passes count once). 1.61.3–1.63 applied it on <see cref="CompositionTarget.Rendering"/>; that puts WPF in animation mode, where each
    /// next frame waits for an "input marker" queued at Input priority, and while the mouse keeps sending moves (a real drag) WPF defers
    /// Input-priority work to a Win32 timer: frames came 15–60 ms apart for the first ~100 ms of a fast flick (the hitch), and smoothly once
    /// the button was let go and input stopped. A transform change is an ordinary invalidation, rendered on the next frame.</summary>
    private void QueueDragApply()
    {
        if (_applyQueued) return;
        _applyQueued = true;
        _sv.Dispatcher.BeginInvoke(DispatcherPriority.Render, ApplyDrag);
    }

    private void ApplyDrag()
    {
        _applyQueued = false;
        if (!_dragging || _dragX is not double x || _down is not Point d) return;
        _dragX = null;
        double now = NowMs;
        if (_lastApply > 0) Stats.Frame('d', now - _lastApply);
        _lastApply = now;
        T("A");
        SetPos(_downPos - (x - d.X));
    }

    private void StopFrames()
    {
        if (!_running) return;
        _running = false;
        _clock?.Stop();
    }

    /// <summary>One step per display frame (<see cref="FrameClock"/>, v1.64; 1.61.3–1.63: CompositionTarget.Rendering): the coast or glide.
    /// <paramref name="dt"/> is the wall-clock time since the previous step (the first step: since the motion started).</summary>
    private void OnFrame(double dt)
    {
        if (!_running) return;
        if (!_dragging) Stats.Frame(_coasting ? 'c' : 'g', dt);
        T($"F{(_dragging ? 'd' : _down is not null ? 'p' : _coasting ? 'c' : 'g')}{dt:0.0}@{Pos:0}");
        dt = Math.Clamp(dt, 1, 50);
        if (_dragging || _down is not null) { StopFrames(); return; } // v1.64 a drag never runs on the render clock (QueueDragApply)
        Tick(dt);
    }

    /// <summary>v1.61.3 verification: frames and strip updates while it moves (reset by <see cref="FrameStats.Reset"/>).</summary>
    public FrameStats Stats { get; } = new();

    // ---------- v1.64 verification: what happens in the first frames of a drag (press, moves, frames, release, coast) ----------
    /// <summary>Records one gesture's timeline (wall clock from the press) and logs it once the strip rests.</summary>
    public bool Trace { get; set; }
    private readonly System.Text.StringBuilder _trace = new();
    private double _traceT0 = -1;
    private void T(string what) { if (Trace && _traceT0 >= 0 && _trace.Length < 6000) _trace.Append($"{NowMs - _traceT0:0.0}:{what} "); }
    private void TraceBegin() { if (!Trace) return; _trace.Clear(); _traceT0 = NowMs; }
    private void TraceEnd(string why)
    {
        if (!Trace || _traceT0 < 0) return;
        T(why); Log.Info($"{_name} trace: {_trace}"); _trace.Clear(); _traceT0 = -1;
    }

    public sealed class FrameStats
    {
        public int Updates; public double UpdateMs;
        public readonly List<double> Drag = new(), Coast = new(), Glide = new();
        public void Frame(char kind, double dt) => (kind == 'd' ? Drag : kind == 'c' ? Coast : Glide).Add(dt);
        public void Reset() { Updates = 0; UpdateMs = 0; Drag.Clear(); Coast.Clear(); Glide.Clear(); }
        private static string Line(string n, List<double> l)
        {
            if (l.Count < 2) return $"{n} {l.Count} frames";
            var x = l.Skip(1).OrderBy(v => v).ToList(); // the first interval spans the start
            double P(double q) => x[Math.Clamp((int)Math.Ceiling(q * x.Count) - 1, 0, x.Count - 1)];
            return $"{n} {l.Count} frames, interval median {P(0.5):0.0} ms p95 {P(0.95):0.0} max {x[^1]:0.0} (≈{1000 / Math.Max(1, x.Average()):0} fps)";
        }
        public override string ToString() => $"{Line("drag", Drag)}; {Line("coast", Coast)}; {Line("glide", Glide)}; {Updates} strip updates, {UpdateMs / Math.Max(1, Updates):0.00} ms each (UI)";
    }

    /// <summary>Brings poster <paramref name="i"/> into view with <paramref name="pad"/> on its sides, the short way round the ring.</summary>
    public void EnsureVisible(int i, double pad, bool animate)
    {
        Refresh();
        double step = Step, view = View, x = XOf(i), margin = _row.Margin.Left;
        double w = _items().ElementAtOrDefault(i) is { ActualWidth: > 0 } it ? it.ActualWidth : step;
        double left = margin + x, right = left + w;
        double rightMargin = Ring ? Inset : _row.Margin.Right; // v1.63 a ring's view ends at a card edge (the owner sizes it in whole cards); v1.74 plus the ring room
        double leftRoom = Ring ? Inset : 0;
        double delta = 0;
        if (left - pad < leftRoom) delta = left - pad - leftRoom;
        else if (right + pad + rightMargin > view) delta = right + pad + rightMargin - view;
        double from = _gliding ? _target : Pos;
        if (Ring)
        {
            // v1.63 rest on the card grid: complete cards only (1.62 could rest a fraction of a step off it). A short ring that fits
            // whole rests on a full row (the empty slot out of sight); otherwise the move rounds away from the edge it needs room at.
            double to = FullFit ? NearestFullRow(from) : delta < -0.5 ? SnapDown(from + delta) : delta > 0.5 ? SnapUp(from + delta) : SnapNear(from);
            if (!FullFit && Math.Abs(to - from) > 0.5 && Math.Abs(delta) < 0.5)
            {
                // only re-aligning: keep the selected poster inside its padding (else round the other way)
                double nx = XOf(i) - (to - Pos);
                if (margin + nx - pad < leftRoom - 0.5) to = SnapDown(from); else if (margin + nx + w + pad > view - Inset + 0.5) to = SnapUp(from);
            }
            if (Math.Abs(to - from) < 0.5) { if (!_coasting) Stop(); return; }
            GlideTo(to, animate);
            return;
        }
        if (Math.Abs(delta) < 0.5) { if (!_coasting) Stop(); return; }
        double toPlain = Math.Clamp(from + delta, 0, LinearMax);
        if (SnapPlain && step > 1)
        {
            // v1.77 on the card grid: card k starts at the row's margin when the offset is k steps (its ring has that margin's room)
            double snapped = delta < 0 ? Math.Floor((toPlain + 0.5) / step) * step : Math.Ceiling((toPlain - 0.5) / step) * step;
            toPlain = Math.Clamp(snapped, 0, LinearMax);
            if (Math.Abs(toPlain - from) < 0.5) { if (!_coasting) Stop(); return; }
        }
        GlideTo(toPlain, animate);
    }

    private void GlideTo(double to, bool animate)
    {
        _coasting = false; _vel = 0;
        if (!animate || !Animate()) { Stop(); SetPos(to); return; }
        _target = to; _gliding = true;
        StartFrames();
    }

    /// <summary>The wheel: a step of the strip (never past the ends of a plain strip).</summary>
    public void Wheel(int delta) { Stop(); Refresh(); SetPos(Pos - delta); }

    private void Tick(double dt)
    {
        if (_coasting)
        {
            double next = Pos + _vel * dt;
            _vel *= Math.Exp(-dt / 325.0); // exponential decay: the strip travels about speed × 325 ms
            if (!Ring && (next <= 0 || next >= LinearMax)) { SetPos(next); Stop(); return; }
            SetPos(next);
            if (Math.Abs(_vel) < 0.05) { _coasting = false; Settle(); }
            return;
        }
        if (_gliding)
        {
            double d = _target - Pos;
            if (Math.Abs(d) < 0.5) { Stop(); SetPos(_target); return; }
            SetPos(Pos + d * (1 - Math.Pow(1 - 0.28, dt / 15))); // the same easing per 15 ms as before, frame-rate independent
            return;
        }
        StopFrames();
        TraceEnd("rest");
    }

    /// <summary>A ring comes to rest on a poster edge (near where it is); a plain strip stays where it is.</summary>
    private void Settle()
    {
        if (!Ring) { Stop(); return; }
        double to = FullFit ? NearestFullRow(Pos) : SnapNear(Pos); // v1.63 the card grid (1.62: whole steps from 0, a margin off it)
        if (Math.Abs(to - Pos) < 0.5) { Stop(); return; }
        _target = to; _gliding = true; StartFrames();
    }

    // ---------- the mouse ----------

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (e.StylusDevice is not null) return; // pen and touch: the system's own handling
        _swallow = Moving && (_coasting || _gliding); // a press that stops a moving strip opens nothing
        TraceEnd("(pressed again)"); TraceBegin(); T("down");
        Stop();
        Refresh();
        _down = e.GetPosition(_sv); _downPos = Pos; _dragging = false; _samples.Clear();
        _pressed = ItemUnder(e.OriginalSource as DependencyObject);
        // the poster under it gets the click on release only if no drag happened (its own press would focus and select it now)
        if (_pressed is not null || _swallow) e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_down is null || (e.LeftButton != MouseButtonState.Pressed && HeldOverride?.Invoke() != true) || e.StylusDevice is not null) return;
        if (MoveTo(e.GetPosition(_sv), capture: true)) e.Handled = true;
    }

    /// <summary>The pointer at <paramref name="p"/> (the ScrollViewer's units) with the button held; true once it is a drag.</summary>
    private bool MoveTo(Point p, bool capture)
    {
        if (_down is not { } d) return false;
        double dx = p.X - d.X, dy = p.Y - d.Y;
        T($"m{dx:0}");
        if (!_dragging)
        {
            if (Math.Abs(dx) < 8 || Math.Abs(dx) < Math.Abs(dy) || (!Ring && LinearMax <= 0)) return false;
            _dragging = true; _lastApply = 0;
            StopFrames();
            long c0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (capture) _sv.CaptureMouse(); // the poster under the pointer loses its press: no click at release
            T($"cap{(System.Diagnostics.Stopwatch.GetTimestamp() - c0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0}ms");
            Log.Info($"{_name}: mouse drag started at {Pos:0}{(Ring ? " (ring)" : "")}");
            T("logged");
        }
        _dragX = p.X; // applied once per dispatcher pass (v1.64: not on the render clock)
        QueueDragApply();
        double now = NowMs;
        _samples.Add((now, p.X));
        _samples.RemoveAll(s => now - s.T > 100);
        return true;
    }

    // ---------- verification: a drag replayed through the same pointer code (posted mouse input never reaches a visible window) ----------

    /// <summary>Press at <paramref name="p"/> (no poster under it: a drag or nothing).</summary>
    public void SimDown(Point p) { TraceEnd("(pressed again)"); TraceBegin(); T("down"); _swallow = Moving && (_coasting || _gliding); Stop(); Refresh(); _down = p; _downPos = Pos; _dragging = false; _samples.Clear(); _pressed = null; }
    public void SimMove(Point p) => MoveTo(p, capture: false);
    /// <summary>Release at the last position: the same coast / settle decision as a real release.</summary>
    public void SimUp()
    {
        bool was = _dragging;
        if (was && _dragX is double ux && _down is Point ud) { _dragX = null; SetPos(_downPos - (ux - ud.X)); }
        _down = null; _swallow = false; _pressed = null;
        if (!was) return;
        EndDrag(ReleaseSpeed());
    }

    /// <summary>The pointer's movement over the last 100 ms (px per ms, strip direction); held still before letting go: 0.</summary>
    private double ReleaseSpeed()
    {
        double now = NowMs;
        if (_samples.Count >= 2 && _samples[^1].T > _samples[0].T && now - _samples[^1].T < 80)
            return Math.Clamp(-(_samples[^1].X - _samples[0].X) / (_samples[^1].T - _samples[0].T), -4.0, 4.0);
        return 0;
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        bool was = _dragging, pressed = _down is not null, swallow = _swallow;
        if (was && _dragX is double ux && _down is Point ud) { _dragX = null; SetPos(_downPos - (ux - ud.X)); } // v1.61.3 the last move counts
        var item = _pressed;
        _down = null; _swallow = false; _pressed = null;
        if (!was)
        {
            TraceEnd("(no drag)");
            if (pressed && swallow) { e.Handled = true; Log.Info($"{_name}: press stopped the strip (no click)"); }
            else if (pressed && item is not null && ReferenceEquals(ItemUnder(e.OriginalSource as DependencyObject) ?? item, item)) { e.Handled = true; Clicked?.Invoke(item); }
            return;
        }
        e.Handled = true; // never a click after a drag
        double v = ReleaseSpeed(); // the pointer's movement over the last 100 ms; held still before letting go: no coast
        _dragging = false; // before the capture goes (LostMouseCapture would end it a second time)
        _sv.ReleaseMouseCapture();
        EndDrag(v);
    }

    private void EndDrag(double v)
    {
        _dragging = false; _down = null; _dragX = null;
        T($"up{v:0.00}@{Pos:0}");
        Log.Info($"{_name}: mouse drag ended at {Pos:0}; release {v:0.00} px/ms{(Math.Abs(v) < SlowRelease ? " (settles)" : " (coasts)")}");
        if (!Animate()) { Stop(); return; }
        if (Math.Abs(v) < SlowRelease) { Settle(); return; }
        _vel = v; _coasting = true; _gliding = false;
        StartFrames();
    }

    /// <summary>Slower than this (px/ms) at release: the strip settles where it is instead of coasting.</summary>
    public const double SlowRelease = 0.45;

    private FrameworkElement? ItemUnder(DependencyObject? d)
    {
        var items = _items();
        while (d is not null && !ReferenceEquals(d, _row))
        {
            if (d is FrameworkElement fe && items.Contains(fe)) return fe;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>Verification: "ring|plain pos N, first visible i".</summary>
    public string Describe()
    {
        var items = _items();
        int first = -1; double best = double.MaxValue;
        for (int i = 0; i < items.Count; i++) { double x = XOf(i); if (x >= -1 && x < best) { best = x; first = i; } }
        return $"{(Ring ? "ring" : "plain")} pos {Pos:0.0}, step {Step:0}, view {View:0}, first visible #{first + 1} of {items.Count}, moving {Moving}";
    }
}
