using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.61.1 the background preview turns a picture by quarter turns before it is applied (a 2896×5794 Danbooru original that is really a
/// sideways landscape): Rotate left 90° / Rotate right 90° (also LB / RB while the bar has focus), Reset (orientation and framing), and the
/// existing Apply. The turn is part of the pending <see cref="ArtFraming"/> (<see cref="ArtFraming.Rotate"/>): the file is never changed,
/// <see cref="FramedImage"/> turns the picture when it draws it, and Apply saves it with the title's background (library.json), so the
/// scene, Details and a restart all show the same orientation. Back / Cancel discard it with the rest of the unsaved framing.
/// <para>Adjust framing now shows the frame the TV background will fill as an inset frame (the screen's proportions) with the rest of the
/// picture still visible but dimmed around it (the Telegram crop look), and a banner at the top that says framing is on and how to leave.</para>
/// </summary>
public partial class MainWindow
{
    private Button? _bgPvTurnL, _bgPvTurnR, _bgPvReset;
    private Path? _bgPvFrameMask;
    private Canvas? _bgPvFrameLayer; // a zero-size host: the mask and edge never take part in layout (a full-window Path grew the grid)
    private Border? _bgPvFrameEdge, _bgPvFrameBanner;
    private TextBlock? _bgPvFrameBannerText;

    private void BuildBgTurnButtons(Func<string, string, string, Action, bool, Button> btn)
    {
        _bgPvTurnL = btn("Rotate left 90°", "bgpvturnl", "", () => { if (_bgFind is { } f) TurnBg(f, -90, "button"); }, false);
        _bgPvTurnR = btn("Rotate right 90°", "bgpvturnr", "", () => { if (_bgFind is { } f) TurnBg(f, 90, "button"); }, false);
        _bgPvReset = btn("Reset", "bgpvresetall", "", () => { if (_bgFind is { } f) ResetBgTurn(f, "button"); }, false);
        AutomationProperties.SetHelpText(_bgPvReset, "The original orientation and framing");
    }

    /// <summary>A quarter turn of the picture being previewed (nothing is saved before Apply). The turned picture starts centred.</summary>
    private void TurnBg(BgFind f, int delta, string how)
    {
        if (f.PvState != "ready" || f.FramingMode) return;
        var before = f.Framing.Rotate;
        f.Framing = f.Framing.Turned(delta);
        PublishBgFraming(f, $"turn {how}");
        UpdateBgPreviewChrome(f);
        Log.Info($"Find a background: rotated {(delta > 0 ? "right" : "left")} 90° ({how}): {before}° → {f.Framing.Rotate}°, shown as {BgShownSizeText(f)}");
        QueueTvHints();
    }

    /// <summary>Reset: the original orientation and the default framing (centred Fill, no zoom, no crop).</summary>
    private void ResetBgTurn(BgFind f, string how)
    {
        if (f.PvState != "ready") return;
        f.Framing = ArtFraming.Default;
        PublishBgFraming(f, $"reset all ({how})");
        UpdateBgPreviewChrome(f);
        Log.Info($"Find a background: orientation and framing reset ({how}); shown as {BgShownSizeText(f)}");
        if (_bgPvReset is { IsVisible: false }) PadNavigator.SetFocus(_bgPvTurnR!.IsEnabled ? _bgPvTurnR : _bgPvBack!);
        QueueTvHints();
    }

    /// <summary>The picture's size as shown now (a quarter turn swaps width and height).</summary>
    private (int W, int H)? BgShownSize(BgFind f) => f.PvSize is { } px ? (f.Framing.Sideways ? (px.H, px.W) : (px.W, px.H)) : null;
    private string BgShownSizeText(BgFind f) => BgShownSize(f) is { } s ? $"{s.W}×{s.H}" : "unknown size";

    /// <summary>Called from UpdateBgPreviewChrome: the turn buttons and Reset, and the framing frame.</summary>
    private void SyncBgTurnChrome(BgFind f, bool ready)
    {
        if (_bgPvTurnL is null) return;
        bool poster = f.Poster;
        foreach (var b in new[] { _bgPvTurnL, _bgPvTurnR! })
        {
            b.Visibility = poster ? Visibility.Collapsed : Visibility.Visible;
            b.IsEnabled = ready;
        }
        _bgPvReset!.Visibility = ready && !f.Framing.IsDefault ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(_bgPvTurnR!, f.Framing.Rotate == 0 ? "" : $"turned {f.Framing.Rotate}°");
        SyncBgFrameMask(f);
    }

    // ---------- the framing frame ----------

    private void EnsureBgFrameMask()
    {
        if (_bgPvFrameMask is not null || _bgPv is null) return;
        _bgPvFrameMask = new Path { Fill = new SolidColorBrush(Color.FromArgb(0xA6, 0x05, 0x07, 0x0C)), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _bgPvFrameEdge = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_bgPvFrameEdge, "Background frame");
        _bgPvFrameBannerText = new TextBlock { FontSize = 21, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 1300 };
        _bgPvFrameBanner = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(26, 10, 26, 12),
            CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x1D, 0x2C)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1), Child = _bgPvFrameBannerText, LayoutTransform = TvScale, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        AutomationProperties.SetName(_bgPvFrameBanner, "Framing mode");
        _bgPvFrameLayer = new Canvas { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 0, Height = 0, ClipToBounds = false };
        _bgPvFrameLayer.Children.Add(_bgPvFrameMask);
        _bgPvFrameLayer.Children.Add(_bgPvFrameEdge);
        int at = _bgPv.Children.IndexOf(_bgPvImg!) + 1;
        _bgPv.Children.Insert(at, _bgPvFrameLayer);
        _bgPv.Children.Add(_bgPvFrameBanner);
        _bgPv.SizeChanged += (_, _) => { if (_bgFind is { } f) SyncBgFrameMask(f); };
    }

    /// <summary>Framing (not Crop): the picture is placed in an inset frame with the screen's proportions — exactly what the TV background
    /// will show — and the overflow stays visible, dimmed, around it. Otherwise the picture fills the window as before.</summary>
    private void SyncBgFrameMask(BgFind f)
    {
        if (_bgPv is null || _bgPvImg is null) return;
        EnsureBgFrameMask();
        bool on = f.FramingMode && !f.CropMode && !f.WithUi;
        double W = _bgPv.ActualWidth, H = _bgPv.ActualHeight;
        if (!on || W <= 0 || H <= 0)
        {
            if (_bgPvImg.Margin != default) _bgPvImg.Margin = default;
            _bgPvImg.ShowOverflow = false;
            _bgPvFrameMask!.Visibility = _bgPvFrameEdge!.Visibility = _bgPvFrameBanner!.Visibility = Visibility.Collapsed;
            return;
        }
        // the frame sits between the banner and the bar (both scaled like the rest of the TV layout)
        // v1.83.1 the framing footer's REAL height (it wraps to two lines when tight) plus a gap; before it is measured, the one-line estimate
        double s = TvScale.ScaleX, top = 40 * s, foot = _v83FrameBar is { IsVisible: true, ActualHeight: > 0 } fb ? fb.ActualHeight * s : (26 + 92) * s, bottom = foot + 18 * s; // v1.83 the label sits inside the frame
        double k = Math.Clamp(Math.Min(0.84, (H - top - bottom) / H), 0.5, 0.84);
        double fw = Math.Round(W * k), fh = Math.Round(H * k);
        double x = Math.Round((W - fw) / 2), y = Math.Round(top + Math.Max(0, (H - top - bottom - fh) / 2));
        var m = new Thickness(x, y, W - x - fw, H - y - fh);
        if (_bgPvImg.Margin != m) _bgPvImg.Margin = m;
        _bgPvImg.ShowOverflow = true;
        _bgPvFrameMask!.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), new RectangleGeometry(new Rect(x, y, fw, fh)));
        Canvas.SetLeft(_bgPvFrameEdge!, x - 2); Canvas.SetTop(_bgPvFrameEdge!, y - 2); _bgPvFrameEdge!.Width = fw + 4; _bgPvFrameEdge.Height = fh + 4;
        // v1.83 the reference: a small label inside the frame's top-left corner
        _bgPvFrameBannerText!.Text = f.Edit is not null ? "Your TV background · editing the saved one" : "Your TV background";
        _bgPvFrameBanner!.HorizontalAlignment = HorizontalAlignment.Left;
        _bgPvFrameBanner.Margin = new Thickness(x + 28 * s, y + 26 * s, 0, 0);
        _bgPvFrameBanner.Padding = new Thickness(20, 8, 20, 10);
        _bgPvFrameMask.Visibility = _bgPvFrameEdge.Visibility = _bgPvFrameBanner!.Visibility = Visibility.Visible;
        if (DebugHooks) Log.Info(FormattableString.Invariant($"Debug framing frame: host {W:0}x{H:0}, frame {fw:0}x{fh:0} at {x:0},{y:0}; TvRoot {TvRoot.ActualWidth:0}x{TvRoot.ActualHeight:0}; layer at {_bgPvFrameLayer!.TranslatePoint(new Point(), _bgPv).X:0}; img {_bgPvImg.ActualWidth:0}x{_bgPvImg.ActualHeight:0} at {_bgPvImg.TranslatePoint(new Point(), _bgPv).X:0}"));
    }
}
