using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.80 fixes on top of 1.79 (each one a shared rule, never a title exception):
/// <list type="bullet">
/// <item>Discover: Down from the header reaches the results toolbar (Refine first) or, on the landing screen, its mode cards; along the
/// toolbar Left / Right follow its reading order; Down from the toolbar goes to the selected suggestion. 1.79 had no Discover branch for
/// Down in the header, so the generic spatial search picked the nearer rail card.</item>
/// <item>Discover: the screenshot counter is placed after its text is set (1.79 measured the empty pill, so "1 / 10" grew past the
/// picture's right edge), inside the top-right corner of the fitted picture.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== Discover: header ↔ toolbar

    /// <summary>Focusable toolbar controls in reading order (modes, Hide saved, Refine, Shuffle, Next); unavailable ones are skipped.</summary>
    private List<FrameworkElement> V80DiscoverToolbar() =>
        TvDiscoverStripHead.IsVisible
            ? PadNavigator.Collect(TvDiscoverStripHead, null).Where(x => x.IsVisible && x.IsEnabled).ToList()
            : [];

    /// <summary>The landing screen ("Find something new": For you, By mood, Like a game, Like my favorites, quick moods) is shown.</summary>
    private bool V80DiscoverLanding => TvDiscoverStartRow.IsVisible || _mtStartApplied && TvDiscoverStripEmpty.IsVisible;

    /// <summary>Down from the header on the Discover tab: Refine (else the first available toolbar control) on the results; the first
    /// mode card on the landing screen. False when neither shows (the old route then applies).</summary>
    private bool V80DiscoverHeaderDown(FrameworkElement from)
    {
        if (V80DiscoverLanding)
        {
            var card = TvDiscoverFind is { IsVisible: true, IsEnabled: true } ? TvDiscoverFind
                : PadNavigator.Collect(TvDiscoverStartRow.IsVisible ? TvDiscoverStartRow : TvDiscoverStripEmpty, null).FirstOrDefault(x => x.IsVisible && x.IsEnabled);
            if (card is null) return false;
            PadNavigator.SetFocus(card);
            Log.Info($"v1.80 Discover: Down from the header ({AutomationProperties.GetName(from)}) → landing {PadNavigator.DescribeFocus(this)}");
            return true;
        }
        var bar = V80DiscoverToolbar();
        if (bar.Count == 0) return false;
        var to = bar.FirstOrDefault(x => ReferenceEquals(x, TvDiscoverRefine)) ?? bar[0];
        PadNavigator.SetFocus(to);
        Log.Info($"v1.80 Discover: Down from the header ({AutomationProperties.GetName(from)}) → toolbar {PadNavigator.DescribeFocus(this)}");
        return true;
    }

    /// <summary>Inside the results toolbar: Left / Right along it (stops at its ends), Down to the selected suggestion (Retry first when
    /// it shows). Up keeps the old route (the Discover tab).</summary>
    private bool V80DiscoverToolbarPad(FrameworkElement f, NavCommand cmd)
    {
        if (!TvDiscoverStripHead.IsAncestorOf(f) || V80DiscoverLanding) return false;
        switch (cmd)
        {
            case NavCommand.Left or NavCommand.Right:
            {
                var bar = V80DiscoverToolbar();
                int at = bar.IndexOf(f), to = at + (cmd == NavCommand.Right ? 1 : -1);
                if (at < 0) return false;
                if (to >= 0 && to < bar.Count) { PadNavigator.SetFocus(bar[to]); Cue(UiCue.Navigate, "discover toolbar"); }
                QueueTvHints();
                return true;
            }
            case NavCommand.Down:
                if (TvDiscoverRetry.IsVisible) PadNavigator.SetFocus(TvDiscoverRetry);
                else if (_dSeq.Count > 0) FocusTvDiscoverPoster(Math.Clamp(_dFocus, 0, _dSeq.Count - 1));
                else if (TvDiscoverFind.IsVisible) PadNavigator.SetFocus(TvDiscoverFind);
                Log.Info($"v1.80 Discover: Down from the toolbar → {PadNavigator.DescribeFocus(this)}");
                QueueTvHints();
                return true;
        }
        return false;
    }

    // ===================================================================================================================== Discover: screenshot counter

    private (double X, double Y, double W, double H)? _v80Pic;
    /// <summary>The Desktop gallery / hero text skipped while TV Mode was on (refreshed when it ends).</summary>
    private bool _deskDeferred;

    /// <summary>The counter inside the fitted picture's top-right corner (hero units), measured with its current text.</summary>
    private void V80PlaceShotPill()
    {
        if (_v8ShotPill is null || _v80Pic is not { } p) return;
        double k = TvScale.ScaleX > 0 ? TvScale.ScaleX : 1;
        double inset = 18 * k;
        _v8ShotPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // DesiredSize includes the Margin (the previous placement): without it the pill was measured as wide as its old offset
        double pw = Math.Max(0, _v8ShotPill.DesiredSize.Width - _v8ShotPill.Margin.Left - _v8ShotPill.Margin.Right);
        double ph = Math.Max(0, _v8ShotPill.DesiredSize.Height - _v8ShotPill.Margin.Top - _v8ShotPill.Margin.Bottom);
        // a picture too small for the inset keeps the pill inside it (never past its left or right edge)
        double x = Math.Max(p.X, p.X + p.W - pw - Math.Min(inset, Math.Max(0, (p.W - pw) / 2)));
        double y = p.Y + Math.Min(inset, Math.Max(0, (p.H - ph) / 2));
        var m = new Thickness(Math.Round(x), Math.Round(y), 0, 0);
        if (m != _v8ShotPill.Margin) _v8ShotPill.Margin = m;
    }

    /// <summary>Debug: the counter's and the picture's rectangles (hero units ×DPI) and whether the counter is inside the picture.</summary>
    private string DescribeV80Pill()
    {
        if (_v8ShotPill is null || _v80Pic is not { } p) return "no pill";
        double dpi = VisualTreeHelperDpi();
        var m = _v8ShotPill.Margin;
        _v8ShotPill.UpdateLayout();
        double w = _v8ShotPill.RenderSize.Width * (TvScale.ScaleX > 0 ? TvScale.ScaleX : 1), h = _v8ShotPill.RenderSize.Height * (TvScale.ScaleX > 0 ? TvScale.ScaleX : 1);
        bool inside = m.Left >= p.X - 0.5 && m.Left + w <= p.X + p.W + 0.5 && m.Top >= p.Y - 0.5 && m.Top + h <= p.Y + p.H + 0.5;
        return $"pill '{_v8ShotPillText?.Text}' {(_v8ShotPill.Visibility == Visibility.Visible ? "shown" : "hidden")} {m.Left * dpi:0},{m.Top * dpi:0} {w * dpi:0}x{h * dpi:0}; picture {p.X * dpi:0},{p.Y * dpi:0} {p.W * dpi:0}x{p.H * dpi:0}; right gap {(p.X + p.W - m.Left - w) * dpi:0}; inside {inside}";
    }

    // ===================================================================================================================== verification

    /// <summary>v1.80 debug verbs (verification only).</summary>
    private bool DebugV180(string verb, string name)
    {
        switch (verb)
        {
            case "v80pill": Log.Info($"Debug v80pill ({name}): {DescribeV80Pill()}; shot {_dpIndex + 1}/{_dpShots.Count}; '{DiscoverArtRow?.Title}'"); return true;
            case "v80dd":
            {
                var btns = TvDdActions.Children.OfType<Button>().ToList();
                Log.Info($"Debug v80dd ({name}): '{DdRow?.Title}' row [{string.Join(" | ", btns.Where(b => b.Visibility == Visibility.Visible).Select(b => $"{b.Tag}:{V6ActionText(b)}"))}]; in More [{string.Join(" | ", _v6DdHidden.Where(b => TvDdActions.Children.Contains(b)).Select(V6ActionText))}]; " +
                    $"links [{string.Join(" | ", TvDdLinks.Children.OfType<Button>().Select(b => b.DataContext is VndbRelations.Link l ? $"{l.Label}:{l.Title}" : b.Tag as string))}]; row width {btns.Where(b => b.IsVisible).Sum(b => b.ActualWidth + b.Margin.Left + b.Margin.Right):0} of {TvDdInfo.ActualWidth:0}; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "v80det": // open Library Details of the first entry whose title starts with the argument
                if (_vm.Entries.FirstOrDefault(e => e.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } dvm) OpenTvDetails(dvm, "play", "debug hook");
                Log.Info($"Debug v80det ({name}): {DescribeV80DetHead()}");
                return true;
            case "v80head": Log.Info($"Debug v80head ({name}): {DescribeV80DetHead()}"); return true;
            case "v80home": Log.Info($"Debug v80home ({name}): {DescribeV801Home()}"); return true;
            case "v80single": SetWallSingle(name == "on", "debug hook"); Log.Info($"Debug v80single ({name}): {DescribeV801Home()}"); return true;
            case "v80only": if (name == "on") EnterWallOnly("debug hook"); else if (name == "off") ExitWallOnly("debug hook"); Log.Info($"Debug v80only ({name}): wall only {_wallOnly}, scaled {TvScaled.Opacity:0.00}"); return true;
            case "v80desk": // leave TV Mode, then report the Desktop gallery tiles of the selected title (deferred work done on leaving)
                if (_tv) ExitTvMode("debug hook");
                Dispatcher.BeginInvoke(() =>
                {
                    var sv = _vm.Selected;
                    Log.Info($"Debug v80desk ({name}): tv {_tv}, '{sv?.Title}' personal {sv?.Personal.Count} tiles [{string.Join(", ", sv?.PersonalThumbs.Select(t => t.Thumb is null ? "none" : $"{t.Thumb.Width:0}x{t.Thumb.Height:0}") ?? [])}], strip {ShotStrip.Visibility}, deferred {_deskDeferred}");
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                return true;
            case "v80light": Log.Info($"Debug v80light ({name}): {DescribeV80Light()}"); return true;
            case "v80mode": ChooseColorMode(name.Equals("light", StringComparison.OrdinalIgnoreCase), "debug hook"); Log.Info($"Debug v80mode ({name}): {DescribeV80Light()}"); return true;
            default: return DebugV181(verb, name); // v1.81
        }
    }

    private string DescribeV80DetHead()
    {
        string R(FrameworkElement? e) { if (e is null || !e.IsVisible) return "hidden"; try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}"; } catch (InvalidOperationException) { return "?"; } }
        var vm = TvDetails.DataContext as ViewModels.EntryViewModel;
        return $"open {TvDetailsOpen} '{vm?.Title}' steam {vm?.Model.SteamAppId}; edition '{(TvDetailsEdition.IsVisible ? TvDetailsEdition.Text : "")}' {R(TvDetailsEdition)}; pill '{(_v5LPill is { IsVisible: true } ? _v5LPillText?.Text : "")}' {R(_v5LPill)}; title {R(TvDetailsTitle)}";
    }
}
