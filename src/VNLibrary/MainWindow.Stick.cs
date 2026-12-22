using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.21 right-stick scrolling in the main window. The right stick scrolls what reads like a page, independently of the button
/// that has focus: TV Details (the part under the fixed actions), the full synopsis, the technical details and, in Desktop Mode,
/// the page with the selected game's details. D-pad and left stick still move focus; focus stays where it is while the stick
/// scrolls, and nothing snaps back to it. The next deliberate focus move brings its new target into view as before.
/// </summary>
public partial class MainWindow
{
    /// <summary>Verification hook (VNLIBRARY_DEBUG_WINDOW only): WM_APP+0x57, wParam = signed speed in px/s, lParam = duration in ms.</summary>
    private const int WM_APP_DEBUG_STICK = 0x8000 + 0x57, WM_APP_DEBUG_LSTICK = 0x8000 + 0x5C;

    private void InitStick()
    {
        _pad.StickScrolled += what =>
        {
            if (_tv) SetTvPrompts(true, $"right stick ({what})");
        };
        _pad.PadModeChanged += () => QueueScrollHint();
        PageScroll.ScrollChanged += (_, e) => { if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) QueueScrollHint(); };
        DescriptionOverlay.IsVisibleChanged += (_, _) => { QueueScrollHint(); QueueTvHints(); };
        DetailsOverlay.IsVisibleChanged += (_, _) => QueueScrollHint();
        TvDetailsScroll.ScrollChanged += (_, e) => { if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) QueueTvHints(); };
        if (DebugHooks)
            SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.AddHook(StickHook);
    }

    private IntPtr StickHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_DEBUG_LSTICK)
        {
            // v1.30 verification: the left stick held at x (thousandths, signed) for lParam ms, through the real repeat logic.
            handled = true;
            float x = (int)(long)wParam / 1000f;
            int lms = Math.Clamp((int)(long)lParam, 16, 10_000);
            Dispatcher.BeginInvoke(() => _pad.SimulateLeftStick(x, lms), DispatcherPriority.Input);
            return IntPtr.Zero;
        }
        if (msg != WM_APP_DEBUG_STICK) return IntPtr.Zero;
        handled = true;
        double v = (int)(long)wParam;
        int ms = Math.Clamp((int)(long)lParam, 16, 10_000);
        Dispatcher.BeginInvoke(() => _pad.SimulateStick(v, ms), DispatcherPriority.Input);
        return IntPtr.Zero;
    }

    /// <summary>What the right stick scrolls now (null: nothing scrollable is in front).</summary>
    private (ScrollViewer Sv, string Name)? StickTarget()
    {
        if (NoteOverlay.Visibility == Visibility.Visible || PickerShown || ViewerOverlay.Visibility == Visibility.Visible) return null;
        if (TvSheetOpen) return null; // v1.21 TV status sheet: rows are chosen with the D-pad
        if (TvControllerOpen && _tvCtl is { } ctl) return (ctl.FormScroll, "Controller settings"); // v1.60.1 the right stick scrolls the form
        if (TvSettingsOpen) return (TvSetScroll, "TV Settings"); // v1.30 the native page
        if (TvDdOpen) return _ddReadMore ? (TvDdSynScroll, "Discover details synopsis") : null; // v1.30
        if (DescriptionOverlay.Visibility == Visibility.Visible) return (DescriptionScroll, "full synopsis");
        if (DetailsOverlay.Visibility == Visibility.Visible) return ScrollIn(DetailsOverlay) is { } d ? (d, "technical details") : null;
        if (_tv) return TvDetailsOpen && _tvReadMore ? (TvDetailsScroll, "TV Details synopsis (Read more)") : null; // v1.29: the art and the rest stay still
        return (PageScroll, "Desktop page (details)");
    }

    public string? ScrollPad(double delta, out double applied)
    {
        applied = 0;
        if (StickTarget() is not var (sv, name) || sv.ScrollableHeight <= 0) return null;
        double from = ReferenceEquals(sv, PageScroll) ? _smooth.Target : sv.VerticalOffset;
        applied = Math.Clamp(from + delta, 0, sv.ScrollableHeight) - from;
        // Offsets are in the content's own units (TV is laid out at 1920×1080 and scaled), so the speed feels the same on every screen.
        if (ReferenceEquals(sv, PageScroll))
        {
            _smooth.JumpTo(Math.Clamp(PageScroll.VerticalOffset + delta, 0, PageScroll.ScrollableHeight));
            QueueBackToSelected();
        }
        else sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset + delta, 0, sv.ScrollableHeight));
        return name;
    }

    private static ScrollViewer? ScrollIn(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ScrollViewer { IsVisible: true } sv) return sv;
            if (ScrollIn(c) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Keyboard: Page Up / Page Down scroll the same content as the right stick (TV Details and the synopsis).</summary>
    private bool PageKeyScroll(Key key)
    {
        if (key is not (Key.PageUp or Key.PageDown) || Keyboard.FocusedElement is TextBox) return false;
        if (StickTarget() is not var (sv, name) || ReferenceEquals(sv, PageScroll)) return false; // the page itself scrolls natively
        sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset + (key == Key.PageDown ? 1 : -1) * Math.Max(80, sv.ViewportHeight * 0.8), 0, sv.ScrollableHeight));
        Log.Info($"{key}: {name} at {sv.VerticalOffset:0} of {sv.ScrollableHeight:0}");
        return true;
    }

    // ---------- "Right stick: Scroll" hint (Desktop; TV shows it in the footer) ----------

    private bool _scrollHintQueued;

    private void QueueScrollHint()
    {
        if (_scrollHintQueued) return;
        _scrollHintQueued = true;
        Dispatcher.BeginInvoke(() => { _scrollHintQueued = false; UpdateScrollHint(); }, DispatcherPriority.Loaded);
    }

    private void UpdateScrollHint()
    {
        bool show = !_tv && _pad.PadMode && StickTarget() is var (sv, _) && sv.ScrollableHeight > 1;
        PadScrollHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (PadScrollHintGlyph.Content is null) PadScrollHintGlyph.Content = PadGlyph("RS", 0.82);
    }

    /// <summary>TV footer: the scroll hint while Details (or the full synopsis) has more to read.</summary>
    private bool TvCanStickScroll() => StickTarget() is var (sv, _) && sv.ScrollableHeight > 1;
}
