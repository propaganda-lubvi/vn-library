using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.78 TV Want to read (the redesign reference): a large cover grid on the left (five columns at the wide layout, fewer when the
/// column is narrow; no captions unless Filters › Show card metadata is on), the selected title on the right without a card (title,
/// store / availability state, synopsis, Length · Released · Languages · Platforms from the saved item, then the existing buttons:
/// View on Steam or the main action, Screenshots, Open on VNDB, ⋯), Search VNDB and Add from phone in the toolbar above the grid
/// (also with an empty list or a search that finds nothing), and the hints with "1 / 32" in the page footer.
/// <para>Row-scroll hitch (1.77), confirmed with framerec on the packaged EXE: one Down across the visible rows drew two different scroll
/// offsets on consecutive frames. Moving focus raised WPF's RequestBringIntoView, so the ScrollViewer first scrolled just far enough
/// to show the focused cover (a partial row), and the 1.77 whole-row reveal (run after layout) then jumped again to the row boundary:
/// old and new covers appeared in two places within ~100 ms. Now only the whole-row reveal scrolls (focus bring-into-view requests on
/// the grid are ignored) and it moves there with one short eased glide on the render clock; a new target (held D-pad, a reversed
/// direction) continues from where the grid is, so nothing queues.</para>
/// </summary>
public partial class MainWindow
{
    private bool V8WantOn => V8On && WantFlatPage;

    private bool _v8WantApplied, _v8WantHooked;
    private int _v8BivLogged;

    /// <summary>The end of SyncWantSurface (every Want to read pass): the redesigned panel and grid look (idempotent).</summary>
    private void V8SyncWant()
    {
        bool on = V8WantOn;
        if (!_v8WantHooked)
        {
            _v8WantHooked = true;
            TvWantList.RequestBringIntoView += (_, e) =>
            {
                if (!V8WantOn) return;
                e.Handled = true; // only the whole-row reveal scrolls the grid (1.77: this scrolled part-way first, then the reveal jumped again)
                if (_v8BivLogged++ < 3) Log.Info($"v1.78 Want to read: a focus bring-into-view on the grid ignored (offset {TvWantScroll.VerticalOffset:0}); the row reveal scrolls");
            };
        }
        if (on != _v8WantApplied)
        {
            _v8WantApplied = on;
            V8ApplyWant(on);
        }
        if (!on) return;
        if (TvWantHead.Visibility != Visibility.Collapsed) TvWantHead.Visibility = Visibility.Collapsed;
        V8WantCaptions();
        V8SyncWantFade();
    }

    private (Brush? Bg, Brush? Line, Thickness Pad, Thickness Rule, Thickness RulePad)? _v8WantOrig;

    private void V8ApplyWant(bool on)
    {
        _v8WantOrig ??= (TvWantPanel.Background, TvWantPanel.BorderBrush, TvWantPanel.Padding, TvWantSynopsisRule.BorderThickness, TvWantSynopsisRule.Padding);
        var o = _v8WantOrig.Value;
        TvWantPanel.Background = on ? Brushes.Transparent : o.Bg;
        TvWantPanel.BorderBrush = on ? Brushes.Transparent : o.Line;
        TvWantPanelFade.Visibility = on ? Visibility.Collapsed : TvWantPanelFade.Visibility;
        TvWantSynopsisRule.BorderThickness = on ? new Thickness(0) : o.Rule;
        TvWantSynopsisRule.Padding = on ? new Thickness(0) : o.RulePad;
        TvWantSynopsisRule.Margin = new Thickness(0, on ? 26 : 22, 0, 0);
        TvWantTitle.FontSize = on ? 50 : 40; TvWantTitle.LineHeight = on ? 58 : 46; TvWantTitle.MaxHeight = on ? 174 : 138;
        Controls.TitleFit.SetMinFontSize(TvWantTitle, on ? 34 : 30);
        TvWantSynopsis.FontSize = on ? 23 : 21; TvWantSynopsis.LineHeight = on ? 35 : 31; TvWantSynopsis.MaxHeight = on ? 175 : 190;
        if (on) TvWantState.SetResourceReference(TextBlock.ForegroundProperty, "AccentHoverBrush"); else TvWantState.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        TvWantState.FontSize = on ? 23 : 19; TvWantState.Margin = new Thickness(0, on ? 14 : 10, 0, 0);
        // the hairlines between the blocks: none in the redesign
        foreach (var rule in TvWantPanelContent.Children.OfType<Border>().Where(b => b.Height == 1).Concat(TvWantActions.Children.OfType<Border>().Where(b => b.Height == 1)))
            rule.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on) TvWantHead.Visibility = Visibility.Visible;
        if (!on) TvWantScroll.OpacityMask = null;
        V8WantCaptions();
        Log.Info($"v1.78 Want to read: {(on ? "redesigned (no heading, open panel, clean grid, page footer)" : "previous layout")}");
    }

    /// <summary>The caption under each cover only with Show card metadata (title and meta line); the default grid is covers only.</summary>
    private void V8WantCaptions()
    {
        bool caps = !V8WantOn || S.Settings.TvWantCardMeta;
        foreach (var c in _wantCards)
            if (TvWantPart(c, "wcover") is FrameworkElement cover && VisualTreeHelper.GetParent(cover) is StackPanel card)
            {
                card.Margin = V8WantOn ? new Thickness(18, 14, 18, caps ? 22 : 18) : new Thickness(20, 16, 20, 26);
                foreach (var t in card.Children.OfType<TextBlock>().Where(t => t.Name == "CapTitle"))
                {
                    var v = caps ? Visibility.Visible : Visibility.Collapsed;
                    if (t.Visibility != v) t.Visibility = v;
                }
            }
    }

    /// <summary>The next row peeks under a soft fade while more rows are below (the continuation mark stays); none at the end.</summary>
    private void V8SyncWantFade()
    {
        bool more = V8WantOn && _v7WantMore is { Visibility: Visibility.Visible } && !double.IsNaN(TvWantScroll.Height) && TvWantScroll.Height > 1;
        if (!more) { if (TvWantScroll.OpacityMask is not null) TvWantScroll.OpacityMask = null; return; }
        double whole = TvWantList.Margin.Top + _v7WantRows * _v7WantRowH; // the whole rows end here (the viewport rests on a row boundary)
        double f = Math.Clamp(whole / TvWantScroll.Height, 0.5, 0.98);
        if (TvWantScroll.OpacityMask is LinearGradientBrush old && old.GradientStops.Count == 3 && Math.Abs(old.GradientStops[1].Offset - f) < 0.002) return;
        var mask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Black, 0), new(Colors.Black, f - 0.02), new(Color.FromArgb(0x10, 0, 0, 0), 1) }, 90);
        mask.Freeze();
        TvWantScroll.OpacityMask = mask;
    }

    // ===================================================================================================================== smooth rows

    private double _v8WantFrom, _v8WantTo;
    private long _v8WantT0;
    private bool _v8WantAnim;
    private const double V8WantGlideMs = 170;

    /// <summary>Where the grid is going (the glide's target while it runs).</summary>
    private double V8WantOffset => _v8WantAnim ? _v8WantTo : TvWantScroll.VerticalOffset;

    /// <summary>Scroll the grid to <paramref name="to"/>: one short eased glide (retargeted from where it is), or at once.</summary>
    private void V8WantScrollTo(double to, bool animate)
    {
        to = Math.Clamp(to, 0, Math.Max(0, TvWantScroll.ScrollableHeight));
        if (!animate || !V8WantOn || !Animate || !TvWantScroll.IsVisible)
        {
            V8WantStop();
            if (Math.Abs(TvWantScroll.VerticalOffset - to) > 0.5) TvWantScroll.ScrollToVerticalOffset(to);
            return;
        }
        if (Math.Abs(V8WantOffset - to) < 0.5) return;
        _v8WantFrom = TvWantScroll.VerticalOffset;
        _v8WantTo = to;
        _v8WantT0 = Stopwatch.GetTimestamp();
        if (!_v8WantAnim) { _v8WantAnim = true; CompositionTarget.Rendering += V8WantTick; }
    }

    private void V8WantStop()
    {
        if (!_v8WantAnim) return;
        _v8WantAnim = false;
        CompositionTarget.Rendering -= V8WantTick;
    }

    private void V8WantTick(object? s, EventArgs e)
    {
        if (!TvWantScroll.IsVisible) { TvWantScroll.ScrollToVerticalOffset(_v8WantTo); V8WantStop(); return; }
        double t = Stopwatch.GetElapsedTime(_v8WantT0).TotalMilliseconds / V8WantGlideMs;
        if (t >= 1) { TvWantScroll.ScrollToVerticalOffset(_v8WantTo); V8WantStop(); return; }
        double k = 1 - Math.Pow(1 - t, 3);
        TvWantScroll.ScrollToVerticalOffset(_v8WantFrom + (_v8WantTo - _v8WantFrom) * k);
    }

    // ===================================================================================================================== footer

    private List<(string Pad, string Key, string Text, Action Run)> V8WantHints()
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool onCover = f?.Tag is "wcover";
        bool aDetails = WantPosterAction.OpensDetails(S.Settings.TvWantPosterAction);
        var h = new List<(string Pad, string Key, string Text, Action Run)>();
        if (_want is not null)
        {
            string a = onCover ? (aDetails ? "Details" : "Actions") : f is Button { IsVisible: true } fb && TvRoot.IsAncestorOf(fb) ? "Select" : "Details";
            h.Add(("A", "Enter", a, () => HandleTvPad(NavCommand.Accept)));
        }
        h.Add(("B", "Esc", "Back", () => HandleTvPad(NavCommand.Back)));
        if (_want is not null && (!aDetails || !onCover)) h.Add(("Y", "I", "Details", () => HandleTvPad(NavCommand.Details)));
        if (_want is not null) h.Add(("X", "Menu", "Manage", () => HandleTvPad(NavCommand.Menu)));
        V8MenuHint(h);
        return h;
    }

    private string V8WantCountText()
    {
        var shown = _wantCards.Where(c => TvWantPart(c, "wcover") is { IsVisible: true }).ToList();
        int at = _want is null ? -1 : shown.IndexOf(_want);
        return shown.Count == 0 ? "" : at < 0 ? $"{shown.Count} titles" : $"{at + 1} / {shown.Count}";
    }

    /// <summary>Verification: the glide's state and the last bring-into-view count.</summary>
    private string DescribeV8Want() => $"on {V8WantOn}, glide {(_v8WantAnim ? $"{_v8WantFrom:0}→{_v8WantTo:0}" : "idle")}, offset {TvWantScroll.VerticalOffset:0}, bring-into-view ignored {_v8BivLogged}, count '{V8WantCountText()}', panel {TvWantPanel.ActualWidth:0}x{TvWantPanel.ActualHeight:0}";
}
