using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.61.2 the Wallpaper view's quieter modes.
/// <list type="bullet">
/// <item>(1.61.2's Browse in Muted Wallpaper and the global neighbouring-posters switch were replaced in 1.61.3: see MainWindow.V1613Wall.)</item>
/// <item><b>Wallpaper Only</b>: F8 or View held (0.7 s) hides the header, strip, caption, buttons, hints and pointer; the wallpaper stays
/// with its rotation and framing. Any deliberate key, button or mouse input brings the screen back as it was (same view, title and
/// focus) and is used up by that (A never launches, a click never opens). Stick drift and the release of the buttons held to enter do
/// nothing (the pad is disarmed on the way in and out). Optional slideshow of the current title's set; optional entry after a minute
/// without input while browsing the Wallpaper view (not while typing, editing, in a menu or while a game runs). It never asks Windows to
/// keep the display awake, and a slideshow change is not input: display and system sleep, and the idle screen, work as before.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // v1.61.3 the neighbouring-posters switch and Muted Wallpaper's Browse moved to MainWindow.V1613Wall (Carousel / Single poster per
    // page, Quick actions; Up goes to the header).

    // ---------- Wallpaper Only ----------

    private static readonly int[] WallOnlyIntervals = [10, 20, 30, 60, 120, 300];
    private static string WallOnlyIntervalLabel(int s) => s < 60 ? $"{s} seconds" : s == 60 ? "1 minute" : $"{s / 60} minutes";
    private int WallOnlyInterval => WallOnlyIntervals.Contains(S.Settings.TvWallOnlyInterval) ? S.Settings.TvWallOnlyInterval : Math.Clamp(S.Settings.TvWallOnlyInterval, 5, 3600);
    private bool WallOnlySlideshow => string.Equals(S.Settings.TvWallOnlyMode, "Slideshow", StringComparison.OrdinalIgnoreCase);
    private string WallOnlyBindings => _tvPadPrompts ? "hold View, or F8" : "F8, or hold View on a controller";

    private bool _wallOnly;
    private FrameworkElement? _wallOnlyFocus;
    private long _wallOnlySwallowUntil;
    private Point _wallOnlyMouse;
    private bool _wallOnlyMouseSet;
    private DispatcherTimer? _wallOnlyShow, _wallOnlyIdle;
    private double _wallOnlyLastInput;
    private bool _wallOnlyHooked;
    private (UIElement El, double Opacity)[] _wallOnlyHidden = [];
    private Cursor? _wallOnlyCursor;

    /// <summary>Wallpaper Only can start here: TV Mode, a tabbed page, nothing modal, no typing, no game.</summary>
    private string? WallOnlyBlocked()
    {
        if (!_tv || _tvTransition) return "not in TV Mode";
        if (_arbiter is not null || _awaiting is not null) return "a game is running";
        if (TvSheetOpen || OskOpen || GameMenuOpen || FrameEditorOpen || BgPreviewOpen || PosterEditOpen || WallpaperViewerOpen || IdleShowing || TvWelcomeOpen) return "a menu or editor is open";
        if (OverlayOpen && !TvCollectionsOpen && !DiscoverOpen) return "a page or dialog is open";
        if (TvDetailsOpen || GsDetailsOpen || ProfileOpen || TvSettingsOpen) return "a full-screen page is open";
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return "typing";
        if (OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return "a dialog is open";
        return null;
    }

    private void HookWallOnly()
    {
        if (_wallOnlyHooked) return;
        _wallOnlyHooked = true;
        _wallOnlyLastInput = NowSeconds;
        // activity for the idle countdown (the same inputs the idle screen counts); a slideshow change is not one of them
        _pad.CommandReceived += (_, _) => _wallOnlyLastInput = NowSeconds;
        _pad.StickScrolled += _ => _wallOnlyLastInput = NowSeconds;
        PreviewMouseMove += WallOnlyMouseMove;
        PreviewMouseDown += (_, e) => { if (WallOnlyMouse("down")) e.Handled = true; };
        PreviewMouseUp += (_, e) => { if (WallOnlyMouse("up")) e.Handled = true; };
        PreviewMouseWheel += (_, e) => { if (WallOnlyMouse("wheel")) e.Handled = true; };
        _wallOnlyIdle = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => WallOnlyIdleTick(), Dispatcher);
        _wallOnlyIdle.Start();
    }

    private double WallOnlyIdleSeconds => double.TryParse(DebugEnv("VNLIBRARY_DEBUG_WALLONLY_IDLE_SECONDS"), out var s) && s > 0 ? s : 60;

    private void RestartWallOnlyIdle(string why) { _wallOnlyLastInput = NowSeconds; if (DebugHooks) Log.Info($"Wallpaper Only: idle countdown restarted ({why})"); }

    private void WallOnlyIdleTick()
    {
        if (_wallOnly || !S.Settings.TvWallOnlyIdle) return;
        // only while browsing the Wallpaper view (not Minimal, which is already wallpaper-first) with the window in front
        if (WallPage is null || MinChrome || PageView(WallPage) != "Wallpaper" || !WindowActivation.OwnsForeground() || WindowState == WindowState.Minimized) { _wallOnlyLastInput = NowSeconds; return; }
        if (WallOnlyBlocked() is not null) { _wallOnlyLastInput = NowSeconds; return; } // editing, typing, a modal, a game: the count starts again after it
        if (NowSeconds - _wallOnlyLastInput < WallOnlyIdleSeconds) return;
        EnterWallOnly($"{WallOnlyIdleSeconds:0} s without input");
    }

    private void WallOnlyMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!_wallOnly) { if (!_wallOnlyMouseSet || (p - _wallOnlyMouse).Length > 3) { _wallOnlyLastInput = NowSeconds; _wallOnlyMouse = p; _wallOnlyMouseSet = true; } return; }
        if (!_wallOnlyMouseSet) { _wallOnlyMouse = p; _wallOnlyMouseSet = true; return; }
        if ((p - _wallOnlyMouse).Length > 14) ExitWallOnly("mouse moved"); // a deliberate move, never a nudge of the desk
    }

    /// <summary>Hide everything but the wallpaper (F8, View held, Browse, idle).</summary>
    private void EnterWallOnly(string how)
    {
        if (_wallOnly) return;
        if (WallOnlyBlocked() is { } why) { Log.Info($"Wallpaper Only: not now ({how}: {why})"); return; }
        _wallOnly = true;
        _wallOnlyFocus = PadNavigator.FocusOf(this) as FrameworkElement;
        _wallOnlyMouseSet = false;
        _pad.Disarm(); // the held View / buttons must be released before any press counts (their release does nothing)
        // the interface, and every layer that dims the picture for text, go; the picture itself (rotation, framing) stays
        var hide = new List<UIElement> { TvScaled, TvArtDim, TvArtFootScrim, TvMutedTop, TvMutedBottom, TvMutedFoot };
        _wallOnlyHidden = hide.Select(u => (u, u.Opacity)).ToArray();
        int ms = Animate ? 280 : 0;
        foreach (var (u, _) in _wallOnlyHidden) { u.BeginAnimation(OpacityProperty, ms > 0 ? new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms)) : null); if (ms == 0) u.Opacity = 0; }
        TvScaled.IsHitTestVisible = false;
        _wallOnlyCursor = TvRoot.Cursor; TvRoot.Cursor = Cursors.None; Mouse.OverrideCursor = Cursors.None;
        if (WallOnlySlideshow) StartWallOnlyShow();
        AutomationProperties.SetItemStatus(TvRoot, "Wallpaper Only");
        Log.Info($"Wallpaper Only: on ({how}); '{WallTitleOf(WallSelectedData) ?? _vm.Selected?.Title}', {(WallOnlySlideshow ? $"slideshow every {WallOnlyIntervalLabel(WallOnlyInterval)}" : "current picture")}; focus kept on {PadNavigator.DescribeFocus(this)}; display keep-awake not requested");
    }

    /// <summary>Back to the screen as it was (same view, selection and focus). The input that did it goes no further.</summary>
    private void ExitWallOnly(string how)
    {
        if (!_wallOnly) return;
        _wallOnly = false;
        _wallOnlySwallowUntil = Environment.TickCount64 + 350; // the other half of the same press (e.g. AnyPress + Accept) is used up too
        _pad.Disarm(); // the waking button must be released before it can act
        StopWallOnlyShow();
        foreach (var (u, o) in _wallOnlyHidden) { u.BeginAnimation(OpacityProperty, null); u.Opacity = o <= 0 ? 1 : o; }
        _wallOnlyHidden = [];
        ApplyTvDim(); // the dim layers' real state (Muted gradients, Dim wallpapers)
        TvScaled.IsHitTestVisible = true;
        TvRoot.Cursor = _wallOnlyCursor; Mouse.OverrideCursor = null;
        AutomationProperties.SetItemStatus(TvRoot, "");
        if (_wallOnlyFocus is { IsVisible: true } f && !ReferenceEquals(PadNavigator.FocusOf(this), f)) PadNavigator.SetFocus(f);
        RestartWallOnlyIdle("back from Wallpaper Only");
        if (how.StartsWith("mouse", StringComparison.Ordinal)) ShowTvPointer("Wallpaper Only: mouse"); else HideTvPointer("Wallpaper Only: woken");
        UpdateTvHints();
        Log.Info($"Wallpaper Only: off ({how}; not passed on); focus {PadNavigator.DescribeFocus(this)}");
        V6QueueStripGuard("Wallpaper Only off"); // v1.76
    }

    /// <summary>Controller commands: F8's partner (View held) enters; anything while on wakes and is used up.</summary>
    private bool WallOnlyPad(NavCommand cmd)
    {
        if (_wallOnly) { ExitWallOnly($"controller {cmd}"); return true; }
        if (Environment.TickCount64 < _wallOnlySwallowUntil) { Log.Info($"Wallpaper Only: {cmd} used up by the wake"); return true; }
        if (cmd == NavCommand.ViewHold) { EnterWallOnly("View held"); return true; }
        return cmd == NavCommand.AnyPress; // no command of its own
    }

    /// <summary>Keys: F8 enters; any key while on wakes (and is used up). True: handled.</summary>
    private bool WallOnlyKey(KeyEventArgs e)
    {
        if (_wallOnly) { if (!IsModifierOnly(e)) ExitWallOnly($"key {e.Key}"); e.Handled = true; return true; }
        if (e.Key == Key.F8 && _tv && Keyboard.FocusedElement is not (TextBox or PasswordBox)) { e.Handled = true; EnterWallOnly("F8"); return true; }
        return false;
    }

    /// <summary>Mouse buttons and the wheel while on: wake, used up (a click never opens what is under it).</summary>
    private bool WallOnlyMouse(string what)
    {
        if (_wallOnly) { ExitWallOnly($"mouse {what}"); return true; }
        return Environment.TickCount64 < _wallOnlySwallowUntil && what.EndsWith("up", StringComparison.Ordinal);
    }

    private void StartWallOnlyShow()
    {
        var id = _rotSubject ?? _vm.Selected?.Id;
        if (id is not Guid eid || Rot.SetOf(eid) is not { } set || set.Entries.Count(Rot.Available) < 2) { Log.Info("Wallpaper Only: slideshow has one picture (or no set): it stays on the current one"); return; }
        _rotTimer?.Stop(); // the set's own timer would change pictures too
        _wallOnlyShow ??= new DispatcherTimer(DispatcherPriority.Background);
        _wallOnlyShow.Tick -= WallOnlyShowTick; _wallOnlyShow.Tick += WallOnlyShowTick;
        _wallOnlyShow.Interval = TimeSpan.FromSeconds(DebugEnv("VNLIBRARY_DEBUG_SLIDESHOW_SECONDS") is { } ds && int.TryParse(ds, out var dsec) && dsec > 0 ? dsec : WallOnlyInterval);
        _wallOnlyShow.Tag = eid;
        _wallOnlyShow.Start();
        Log.Info($"Wallpaper Only: slideshow of “{set.Name}” ({set.Entries.Count(Rot.Available)} pictures) every {_wallOnlyShow.Interval.TotalSeconds:0} s");
    }

    private void WallOnlyShowTick(object? sender, EventArgs e)
    {
        if (!_wallOnly || _wallOnlyShow?.Tag is not Guid id || Rot.SetOf(id) is not { } set) { _wallOnlyShow?.Stop(); return; }
        Advance(id, set, "Wallpaper Only slideshow", transition: true); // the picture only: selection, focus and idle timers untouched
    }

    private void StopWallOnlyShow()
    {
        if (_wallOnlyShow is not { IsEnabled: true }) return;
        _wallOnlyShow.Stop();
        if (_rotTimer is not null && _rotTimer.Tag is Guid rid && rid == _rotSubject && Rot.SetOf(rid) is { IntervalSeconds: > 0 }) _rotTimer.Start();
    }

    // ---------- v1.61.2 wallpaper previews as framed (section 6) ----------

    /// <summary>A wallpaper picture drawn the way the scene draws it: the saved quarter turn and crop first, then the focus point and
    /// zoom, Fill unless the framing chose Fit / Extend (the rule of UpdateTvArt). The file itself is never changed.</summary>
    private static Controls.FramedImage WallThumbImage(ArtFraming? framing)
    {
        var fi = new Controls.FramedImage { Framing = framing, ForceFit = framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill, MaxUpscale = 0, IsHitTestVisible = false };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(fi, System.Windows.Media.BitmapScalingMode.HighQuality);
        return fi;
    }

    /// <summary>The large preview of one set picture ("Picture 4 of 5"): a 16:9 frame, as on the TV.</summary>
    private Border WallPreview(string path, ArtFraming? framing)
    {
        var fi = WallThumbImage(framing);
        fi.Source = Art.LoadUpTo(path, 960);
        var box = new Border { Width = 320, Height = 180, Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Center, Child = fi, CornerRadius = new CornerRadius(10),
            Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 320, 180), 10, 10) };
        AutomationProperties.SetName(box, framing is { Rotate: not 0 } f ? $"Preview, turned {ArtFraming.CleanRotate(f.Rotate)}°" : "Preview");
        return box;
    }

    // ---------- v1.61.2 the ring strip's faces (section 7) ----------

    /// <summary>Faces for the posters the ring shows (plus a few each side); faces far round the ring are dropped.
    /// v1.61.3 a face is a synchronous cover copy (TileImage), so a fling that brought many posters into view made several per frame and
    /// dropped others behind it (they were made again on the next wrap): the strip stalled while it moved. Now: at most
    /// <see cref="WallFacesPerFrame"/> new faces per update (nearest first; the rest follow on the next frames), nothing is dropped while
    /// the strip moves, a strip of up to <see cref="WallKeepAll"/> posters keeps every face, and the rest are made at idle after a build.</summary>
    private void WallRealizeRing(Controls.RingStrip ring, double view)
    {
        double step = WallStep;
        int ahead = WallRealizeAhead, keep = WallKeepAhead;
        bool moving = ring.Moving, keepAll = _wallItems.Count <= WallKeepAll;
        int made = 0;
        List<(double D, Button B)>? want = null;
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            double x = ring.XOf(i);
            bool near = x > -(ahead + 1) * step && x < view + ahead * step;
            bool kept = keepAll || moving || (x > -(keep + 1) * step && x < view + keep * step);
            if (near || i == _wallIndex)
            {
                if (!_wallRealized.Contains(b) && _wallFaces.ContainsKey(b)) (want ??= new()).Add((i == _wallIndex ? -1 : x < 0 ? -x : x > view ? x - view : 0, b));
            }
            else if (!kept && !b.IsKeyboardFocusWithin && _wallRealized.Remove(b)) b.Content = null;
        }
        if (want is null) return;
        foreach (var (_, b) in want.OrderBy(w => w.D))
        {
            if (made >= WallFacesPerFrame && moving) { QueueWallRealize(); break; }
            if (_wallRealized.Add(b) && _wallFaces.TryGetValue(b, out var f)) { b.Content = f(); StyleWallFace(b, WallSingle || MinOn, false); made++; }
        }
    }

    private const int WallFacesPerFrame = 2, WallKeepAll = 64;
    private bool _wallRealizeQueued;

    /// <summary>Another realize pass on the next frame (faces still owed while the strip moves).</summary>
    private void QueueWallRealize()
    {
        if (_wallRealizeQueued) return;
        _wallRealizeQueued = true;
        Dispatcher.BeginInvoke(() => { _wallRealizeQueued = false; WallRealize(); }, DispatcherPriority.Background);
    }

    /// <summary>v1.61.3 after a build: the faces of a strip that keeps all of them are made at idle, a few at a time, so the first drag
    /// or wrap never has to make them.</summary>
    private void WarmWallFaces(string key)
    {
        if (_wallItems.Count > WallKeepAll) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_wallBuilt != key || _wallRing is { Moving: true }) { if (_wallBuilt == key) WarmWallFaces(key); return; }
            int n = 0;
            foreach (var b in _wallItems)
            {
                if (_wallRealized.Contains(b) || !_wallFaces.TryGetValue(b, out var f)) continue;
                _wallRealized.Add(b); b.Content = f(); StyleWallFace(b, WallSingle || MinOn, false);
                if (++n >= 3) { WarmWallFaces(key); return; }
            }
            if (n > 0) Log.Info($"TV Wallpaper view: all {_wallItems.Count} faces ready ({key})");
        }, DispatcherPriority.ApplicationIdle);
    }
}
