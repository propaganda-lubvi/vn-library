using VNLibrary.Core.Models;

namespace VNLibrary.Core.Input;

/// <summary>What a controller press means inside VN Library's own windows (v1.14 controller navigation). Launcher commands. v1.17: Details (Y). v1.20: Window (Start / ≡: minimize, maximize, exit). Values are fixed (the debug hook sends them as numbers).
/// v1.35: FramePrev / FrameNext (the left stick's horizontal tilt where it browses screenshots) and the raw left-stick marks below,
/// which <see cref="PadNavInput"/> emits only with <see cref="PadNavInput.MarkHorizontalStick"/> and the navigator always turns into
/// Left / Right or a frame step before anything else sees them.</summary>
public enum NavCommand { Up, Down, Left, Right, Accept, Back, Menu, PrevTab, NextTab, Details, Window, FramePrev, FrameNext, StickLeft, StickRight, StickLeftRepeat, StickRightRepeat,
    /// <summary>v1.61.2 View held alone for <see cref="PadNavInput.ViewHoldSeconds"/> (Wallpaper Only).</summary>
    ViewHold,
    /// <summary>v1.61.2 a fresh press of a button with no command of its own (View, a stick click, a trigger): wakes Wallpaper Only.</summary>
    AnyPress,
    /// <summary>v1.61.3 View pressed and released alone before the hold time (Quick actions in the Wallpaper view).</summary>
    ViewTap,
    /// <summary>v1.75 LT / RT pulled (a fresh pull past 60 %, released below 30 %): previous / next screenshot where a page browses them.</summary>
    TriggerPrev, TriggerNext,
    /// <summary>v1.82.1 X (West) held: emitted after <see cref="PadNavInput.RepeatDelay"/> and then every <see cref="PadNavInput.RepeatInterval"/>
    /// while X stays down (the first press is the usual <see cref="Menu"/>). Only the on-screen keyboard uses it (held Delete); everything
    /// else drops it, so a held X never acts on the next screen.</summary>
    MenuRepeat }

/// <summary>v1.35 the raw left-stick marks.</summary>
public static class NavCommands
{
    /// <summary>A left-stick horizontal mark (a fresh tilt or its hold-to-repeat).</summary>
    public static bool IsStickMark(this NavCommand c) => c is NavCommand.StickLeft or NavCommand.StickRight or NavCommand.StickLeftRepeat or NavCommand.StickRightRepeat;

    /// <summary>The plain direction of a stick mark (other commands unchanged).</summary>
    public static NavCommand Plain(this NavCommand c) => c switch
    {
        NavCommand.StickLeft or NavCommand.StickLeftRepeat or NavCommand.FramePrev => NavCommand.Left,
        NavCommand.StickRight or NavCommand.StickRightRepeat or NavCommand.FrameNext => NavCommand.Right,
        _ => c,
    };

    /// <summary>
    /// What a stick mark means where screenshots can be browsed (<paramref name="frames"/>): a fresh tilt is one frame, its repeats
    /// nothing (the stick must return to neutral first); elsewhere it is plain Left / Right with the usual repeat. Null = dropped.
    /// </summary>
    public static NavCommand? Resolve(this NavCommand c, bool frames) => !c.IsStickMark() ? c : !frames ? c.Plain()
        : c switch { NavCommand.StickLeft => NavCommand.FramePrev, NavCommand.StickRight => NavCommand.FrameNext, _ => null };
}

/// <summary>
/// Turns controller snapshots into launcher navigation commands: D-pad and left stick move (with hold-to-repeat), A accepts,
/// B goes back, X opens the menu, LB/RB switch pages. Runs on the input thread only.
/// <list type="bullet">
/// <item>The stick needs a clear push (<see cref="StickPress"/>) and is released below <see cref="StickRelease"/>, so a resting
/// or slightly drifting stick never moves focus; the dominant axis wins.</item>
/// <item>After <see cref="Disarm"/> (start, focus regained, a game handed back, a disconnect) every button and direction must
/// be released before anything acts, so a press made in a game (or the A that launched it) never spills into the launcher.</item>
/// </list>
/// </summary>
public sealed class PadNavInput
{
    public const double RepeatDelay = 0.40, RepeatInterval = 0.12;
    public const float StickPress = 0.55f, StickRelease = 0.35f;

    private static readonly ulong DpadMask = GamepadSnapshot.Bit(PadButton.DpadUp) | GamepadSnapshot.Bit(PadButton.DpadDown)
                                            | GamepadSnapshot.Bit(PadButton.DpadLeft) | GamepadSnapshot.Bit(PadButton.DpadRight);

    private bool _armed;
    private ulong _prev;
    private NavCommand? _stick;
    private NavCommand? _dir;
    private double _repeatIn;
    private bool _dirFromStick;
    private bool _viewDown, _viewFired, _viewSpoiled, _trig, _lt, _rt;
    private bool _xDown;          // v1.82.1 X held since a press this input saw
    private double _xRepeatIn;
    private double _viewFor;
    /// <summary>v1.61.2 how long View must be held alone for <see cref="NavCommand.ViewHold"/>.</summary>
    public const double ViewHoldSeconds = 0.7;
    private static readonly ulong Mapped = GamepadSnapshot.Bit(PadButton.South) | GamepadSnapshot.Bit(PadButton.East) | GamepadSnapshot.Bit(PadButton.West)
        | GamepadSnapshot.Bit(PadButton.North) | GamepadSnapshot.Bit(PadButton.LeftShoulder) | GamepadSnapshot.Bit(PadButton.RightShoulder) | GamepadSnapshot.Bit(PadButton.Start);

    public bool Armed => _armed;

    /// <summary>
    /// v1.35 horizontal left-stick input is marked (<see cref="NavCommand.StickLeft"/> for a fresh tilt, <see cref="NavCommand.StickLeftRepeat"/>
    /// while held) so the UI can let the stick browse screenshots while the D-pad keeps moving focus. Off: plain Left / Right.
    /// </summary>
    public bool MarkHorizontalStick { get; set; }

    /// <summary>Require everything to be released before the next command.</summary>
    public void Disarm()
    {
        _armed = false;
        _dir = null;
        _stick = null;
        _viewDown = false; // v1.61.3 a release seen after re-arming is never a tap
        _xDown = false;    // v1.82.1 a held X stops repeating (focus lost, a game started, a disconnect)
    }

    /// <summary>v1.53 the last <see cref="Update"/> produced a hold-to-repeat move (not a fresh press): the UI may drop it when a
    /// previous move is still waiting, so a stalled frame never builds a backlog that keeps moving after release or reversal.</summary>
    public bool LastWasRepeat { get; private set; }

    public void Update(in GamepadSnapshot s, double dt, List<NavCommand> output)
    {
        LastWasRepeat = false;
        if (!s.Connected) { Disarm(); return; }
        ulong buttons = s.Buttons;
        var stick = StickDirection(s);
        var dpad = DpadDirection(buttons);
        var dir = dpad ?? stick;
        bool fromStick = dpad is null && stick is not null;

        if (!_armed)
        {
            if (buttons == 0 && dir is null && s.LeftTrigger < 0.3f && s.RightTrigger < 0.3f)
            {
                _armed = true;
                _prev = 0;
                _dir = null;
            }
            return;
        }

        ulong pressed = buttons & ~_prev & ~DpadMask;
        _prev = buttons;
        if (pressed != 0)
        {
            if ((pressed & GamepadSnapshot.Bit(PadButton.South)) != 0) output.Add(NavCommand.Accept);
            if ((pressed & GamepadSnapshot.Bit(PadButton.East)) != 0) output.Add(NavCommand.Back);
            if ((pressed & GamepadSnapshot.Bit(PadButton.West)) != 0) output.Add(NavCommand.Menu);
            if ((pressed & GamepadSnapshot.Bit(PadButton.North)) != 0) output.Add(NavCommand.Details);
            if ((pressed & GamepadSnapshot.Bit(PadButton.LeftShoulder)) != 0) output.Add(NavCommand.PrevTab);
            if ((pressed & GamepadSnapshot.Bit(PadButton.RightShoulder)) != 0) output.Add(NavCommand.NextTab);
            if ((pressed & GamepadSnapshot.Bit(PadButton.Start)) != 0) output.Add(NavCommand.Window); // v1.20: free in the launcher
            if ((pressed & ~Mapped & ~DpadMask) != 0) output.Add(NavCommand.AnyPress); // v1.61.2
        }
        // v1.82.1 X held: MenuRepeat like a held direction (the press itself was Menu above); stops the moment X is released
        ulong west = GamepadSnapshot.Bit(PadButton.West);
        if ((buttons & west) == 0) _xDown = false;
        else if ((pressed & west) != 0) { _xDown = true; _xRepeatIn = RepeatDelay; }
        else if (_xDown)
        {
            _xRepeatIn -= dt;
            if (_xRepeatIn <= 0)
            {
                output.Add(NavCommand.MenuRepeat);
                _xRepeatIn += RepeatInterval;
                if (_xRepeatIn <= 0) _xRepeatIn = RepeatInterval; // a long stall repeats once, never in a burst
            }
        }
        // v1.61.2 a trigger pulled is a deliberate press too (it has no command of its own)
        bool trig = s.LeftTrigger > 0.6f || s.RightTrigger > 0.6f;
        if (trig && !_trig) output.Add(NavCommand.AnyPress);
        _trig = trig;
        // v1.75 each trigger on its own: LT = TriggerPrev, RT = TriggerNext (pages that browse screenshots use them; others drop them)
        bool lt = s.LeftTrigger > 0.6f || (_lt && s.LeftTrigger > 0.3f), rt = s.RightTrigger > 0.6f || (_rt && s.RightTrigger > 0.3f);
        if (lt && !_lt) output.Add(NavCommand.TriggerPrev);
        if (rt && !_rt) output.Add(NavCommand.TriggerNext);
        _lt = lt; _rt = rt;
        // v1.61.2 View held alone (no other button or direction while it is down) for ViewHoldSeconds: ViewHold, once per hold.
        // View + Menu and LB + RB + View stay the overlay's chords (another button spoils the hold).
        ulong view = GamepadSnapshot.Bit(PadButton.Back);
        if ((buttons & view) != 0)
        {
            if ((pressed & view) != 0) { _viewDown = true; _viewFor = 0; _viewFired = false; _viewSpoiled = (buttons & ~view) != 0 || dir is not null; }
            else if (_viewDown)
            {
                if ((buttons & ~view) != 0 || dir is not null) _viewSpoiled = true;
                _viewFor += dt;
                if (!_viewFired && !_viewSpoiled && _viewFor >= ViewHoldSeconds) { _viewFired = true; output.Add(NavCommand.ViewHold); }
            }
        }
        else
        {
            // v1.61.3 a short press of View alone (released before the hold time, nothing else pressed meanwhile): ViewTap
            if (_viewDown && !_viewFired && !_viewSpoiled && _viewFor < ViewHoldSeconds) output.Add(NavCommand.ViewTap);
            _viewDown = false;
        }

        if (dir != _dir || (dir is not null && fromStick != _dirFromStick))
        {
            _dir = dir;
            _dirFromStick = fromStick;
            if (dir is { } d) { output.Add(Mark(d, fromStick, repeat: false)); _repeatIn = RepeatDelay; }
        }
        else if (dir is { } held)
        {
            _repeatIn -= dt;
            if (_repeatIn <= 0)
            {
                output.Add(Mark(held, fromStick, repeat: true));
                LastWasRepeat = true;
                _repeatIn += RepeatInterval;
                if (_repeatIn <= 0) _repeatIn = RepeatInterval; // a long stall repeats once, never in a burst
            }
        }
    }

    private NavCommand Mark(NavCommand d, bool fromStick, bool repeat) => !MarkHorizontalStick || !fromStick ? d : d switch
    {
        NavCommand.Left => repeat ? NavCommand.StickLeftRepeat : NavCommand.StickLeft,
        NavCommand.Right => repeat ? NavCommand.StickRightRepeat : NavCommand.StickRight,
        _ => d,
    };

    private static NavCommand? DpadDirection(ulong b)
    {
        if ((b & GamepadSnapshot.Bit(PadButton.DpadUp)) != 0) return NavCommand.Up;
        if ((b & GamepadSnapshot.Bit(PadButton.DpadDown)) != 0) return NavCommand.Down;
        if ((b & GamepadSnapshot.Bit(PadButton.DpadLeft)) != 0) return NavCommand.Left;
        if ((b & GamepadSnapshot.Bit(PadButton.DpadRight)) != 0) return NavCommand.Right;
        return null;
    }

    /// <summary>Left stick with a dead zone and hysteresis. SDL's Y axis is positive downward.</summary>
    private NavCommand? StickDirection(in GamepadSnapshot s)
    {
        float x = s.LeftX, y = s.LeftY;
        if (_stick is { } cur)
        {
            float along = cur switch { NavCommand.Up => -y, NavCommand.Down => y, NavCommand.Left => -x, _ => x };
            bool stillDominant = cur is NavCommand.Up or NavCommand.Down ? Math.Abs(y) >= Math.Abs(x) * 0.8f : Math.Abs(x) >= Math.Abs(y) * 0.8f;
            if (along >= StickRelease && stillDominant) return cur;
            _stick = null;
        }
        float ax = Math.Abs(x), ay = Math.Abs(y);
        if (Math.Max(ax, ay) < StickPress) return null;
        _stick = ay >= ax ? (y < 0 ? NavCommand.Up : NavCommand.Down) : (x < 0 ? NavCommand.Left : NavCommand.Right);
        return _stick;
    }
}

/// <summary>A rectangle in one window's coordinates (no WPF dependency, so the rules are unit-tested).</summary>
public readonly record struct NavRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
    public double CX => X + W / 2;
    public double CY => Y + H / 2;
}

/// <summary>
/// Geometric focus movement for controller navigation: the nearest control in the pushed direction, preferring controls
/// that line up with the current one (same row for Left/Right, same column for Up/Down), as on a TV launcher.
/// </summary>
public static class SpatialNav
{
    /// <summary>Index of the best candidate, or -1 when nothing lies in that direction.</summary>
    public static int Pick(NavRect from, NavCommand dir, IReadOnlyList<NavRect> candidates)
    {
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.W <= 0 || c.H <= 0) continue;
            double primary, ortho, offAxis;
            switch (dir)
            {
                case NavCommand.Right:
                    if (c.CX <= from.CX + 1 || c.X <= from.X + 1) continue;
                    primary = Math.Max(0, c.X - from.Right);
                    ortho = Gap(from.Y, from.Bottom, c.Y, c.Bottom);
                    offAxis = Math.Abs(c.CY - from.CY);
                    break;
                case NavCommand.Left:
                    if (c.CX >= from.CX - 1 || c.Right >= from.Right - 1) continue;
                    primary = Math.Max(0, from.X - c.Right);
                    ortho = Gap(from.Y, from.Bottom, c.Y, c.Bottom);
                    offAxis = Math.Abs(c.CY - from.CY);
                    break;
                case NavCommand.Down:
                    if (c.CY <= from.CY + 1 || c.Y <= from.Y + 1) continue;
                    primary = Math.Max(0, c.Y - from.Bottom);
                    ortho = Gap(from.X, from.Right, c.X, c.Right);
                    offAxis = Math.Abs(c.CX - from.CX);
                    break;
                case NavCommand.Up:
                    if (c.CY >= from.CY - 1 || c.Bottom >= from.Bottom - 1) continue;
                    primary = Math.Max(0, from.Y - c.Bottom);
                    ortho = Gap(from.X, from.Right, c.X, c.Right);
                    offAxis = Math.Abs(c.CX - from.CX);
                    break;
                default:
                    return -1;
            }
            // Left/Right stay on (roughly) the same row: a control far above or below isn't "to the right".
            if (dir is NavCommand.Left or NavCommand.Right && ortho > Math.Max(Math.Max(from.H, c.H) * 1.5, 48)) continue;
            // Lined-up controls win clearly; among them the nearest, then the most centred.
            double score = primary + ortho * 3 + offAxis * 0.01;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    /// <summary>
    /// v1.20 forms (Settings, Discover): Up / Down go to the nearest row first, then to the control in it lined up with where
    /// focus came from (its left edge when coming from a much wider control such as a slider), so a short control just below
    /// is never skipped for a wider one further down. Left / Right are the same as <see cref="Pick"/>.
    /// </summary>
    public static int PickRowFirst(NavRect from, NavCommand dir, IReadOnlyList<NavRect> candidates)
    {
        if (dir is not (NavCommand.Up or NavCommand.Down)) return Pick(from, dir, candidates);
        bool down = dir == NavCommand.Down;
        int nearest = -1;
        double nearestGap = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.W <= 0 || c.H <= 0) continue;
            if (down ? c.CY <= from.CY + 1 || c.Y <= from.Y + 1 : c.CY >= from.CY - 1 || c.Bottom >= from.Bottom - 1) continue;
            double gap = down ? Math.Max(0, c.Y - from.Bottom) : Math.Max(0, from.Y - c.Bottom);
            if (gap < nearestGap - 0.5 || (Math.Abs(gap - nearestGap) <= 0.5 && Math.Abs(c.CX - from.CX) < Math.Abs(candidates[nearest].CX - from.CX))) { nearestGap = gap; nearest = i; }
        }
        if (nearest < 0) return -1;
        var row = candidates[nearest];
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.W <= 0 || c.H <= 0) continue;
            if (down ? c.CY <= from.CY + 1 || c.Y <= from.Y + 1 : c.CY >= from.CY - 1 || c.Bottom >= from.Bottom - 1) continue;
            if (Gap(row.Y, row.Bottom, c.Y, c.Bottom) > 0 || Math.Abs(c.CY - row.CY) > Math.Max(row.H, c.H)) continue; // not on that row
            double score = from.W > c.W * 2 ? Math.Abs(c.X - from.X) : Math.Abs(c.CX - from.CX);
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    private static double Gap(double a0, double a1, double b0, double b1) =>
        b1 < a0 ? a0 - b1 : b0 > a1 ? b0 - a1 : 0;
}

/// <summary>
/// v1.33 Up / Down in a wrapping grid of equal cells (TV Want to read), by each cell's place in the whole grid rather than by
/// what is on screen: an offscreen row above is still the row above, so Up never skips it for a header that happens to be
/// nearer on screen.
/// </summary>
public static class GridNav
{
    /// <summary>Above the first row (the caller goes to the header).</summary>
    public const int AboveFirst = -1;
    /// <summary>Below the last row (the caller stays).</summary>
    public const int BelowLast = -2;

    /// <summary>
    /// The cell Up / Down lands on from <paramref name="from"/>: the row above / below, the cell nearest the same column (a shorter
    /// row gives its nearest cell). Rows are cells whose tops line up (within 2 units). <see cref="AboveFirst"/> /
    /// <see cref="BelowLast"/> at the edges.
    /// </summary>
    public static int Step(IReadOnlyList<NavRect> cells, int from, bool up)
    {
        if (from < 0 || from >= cells.Count) throw new ArgumentOutOfRangeException(nameof(from));
        var tops = new List<double>();
        foreach (var c in cells.OrderBy(c => c.Y)) if (tops.Count == 0 || Math.Abs(c.Y - tops[^1]) >= 2) tops.Add(c.Y);
        int RowOf(NavRect r) => tops.FindIndex(t => Math.Abs(t - r.Y) < 2);
        int to = RowOf(cells[from]) + (up ? -1 : 1);
        if (to < 0) return AboveFirst;
        if (to >= tops.Count) return BelowLast;
        double cx = cells[from].CX;
        int best = -1;
        for (int i = 0; i < cells.Count; i++)
            if (RowOf(cells[i]) == to && (best < 0 || Math.Abs(cells[i].CX - cx) < Math.Abs(cells[best].CX - cx))) best = i;
        return best;
    }

    /// <summary>The 1-based row of <paramref name="index"/> and the number of rows (for logs).</summary>
    public static (int Row, int Rows) RowInfo(IReadOnlyList<NavRect> cells, int index)
    {
        var tops = new List<double>();
        foreach (var c in cells.OrderBy(c => c.Y)) if (tops.Count == 0 || Math.Abs(c.Y - tops[^1]) >= 2) tops.Add(c.Y);
        return (tops.FindIndex(t => Math.Abs(t - cells[index].Y) < 2) + 1, tops.Count);
    }
}
