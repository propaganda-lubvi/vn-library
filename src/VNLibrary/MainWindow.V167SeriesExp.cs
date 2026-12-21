using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.67 A/B experiment: the artwork-first layout for a Series part's Details (the Discover Details page opened from the Series shelf).
/// Off by default (<see cref="Core.Models.AppSettings.TvSeriesPartExperiment"/>); switched in Settings › Appearance ("Experimental Series
/// layout"; v1.67 had it in the page's ⋯ menu), applied at once on the title shown, the selected screenshot kept. It changes only how the existing parts are arranged — the
/// same backdrop (the user's wallpaper and framing, or the usual fallback), actions, Series links, strip, preview element and viewer:
/// <list type="bullet">
/// <item>Left: title, facts, a short synopsis excerpt (Read more / Y as before), the Series links and the actions; no divider, no rail.</item>
/// <item>Right: the wallpaper; a compact thumbnail strip at the bottom. A medium preview of the selected screenshot appears right above the
/// strip only while the mouse is over the strip or a thumbnail has controller / keyboard focus (a thumbnail focused by a mouse click lets
/// the preview go when the mouse leaves). It never takes the mouse and never moves the strip, the buttons or the wallpaper.</item>
/// <item>The full-size picture is loaded only when the preview is shown. A / a click on a thumbnail opens the viewer; B there returns to the
/// same thumbnail. B from the page follows the Series route as before.</item>
/// </list>
/// <see cref="ApplyDdExperiment"/> puts the stock layout back exactly (it runs on every <see cref="ApplyDdLayout"/>).
/// </summary>
public partial class MainWindow
{
    /// <summary>Discover Details showing a Series part: opened from the Series shelf (from the library's Details, or from Details).</summary>
    private bool DdIsSeriesPart => TvDdOpen && _seriesReturnId is not null && (_ddTrail.Count == 0 ? _ddStandalone : DdTrailLabel == "Series part");
    private bool DdExpActive => S.Settings.TvSeriesPartExperiment && DdIsSeriesPart && !_ddReadMore && !DdSingle && !MtLay; // v1.75 Muted: the shared layout

    private bool _ddExpApplied, _ddExpShown, _ddExpHover, _ddExpPad, _ddExpPendingLoad, _ddExpHooked;
    private Point? _ddExpLastMouse;
    private DispatcherTimer? _ddExpLeave;

    /// <summary>The experiment's arrangement, or the stock one (exactly as the XAML and <see cref="ApplyDdLayout"/> set it).</summary>
    private void ApplyDdExperiment()
    {
        bool on = DdExpActive;
        HookDdExperiment();
        if (!on && !_ddExpApplied) return;
        _ddExpApplied = on;
        TvDdBody.ColumnDefinitions[0].Width = new GridLength(on ? 40 : 45, GridUnitType.Star);
        TvDdBody.ColumnDefinitions[2].Width = new GridLength(on ? 60 : 55, GridUnitType.Star);
        if (on) { TvDdRailBlock.Visibility = Visibility.Collapsed; TvDdDivider.Visibility = Visibility.Collapsed; }
        TvDdSrcRow.Visibility = TvDdShotCount.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        // v1.69 the info and actions sit at the bottom, level with the thumbnail strip (1.67 had them at the top: the strip felt stranded far below)
        TvDdInfo.VerticalAlignment = on ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        TvDdInfo.Margin = new Thickness(0, 0, 0, on ? 6 : 0);
        TvDdPreviewFrame.VerticalAlignment = on ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        TvDdPreviewFrame.Margin = on ? new Thickness(0, 0, 0, 14) : new Thickness(0);
        TvDdPreviewFrame.Background = on ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0x15, 0x11, 0x0F));
        TvDdPreviewFrame.Effect = on ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.55, Color = Colors.Black } : null;
        TvDdExpCountChip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TvDdPreviewHost.IsHitTestVisible = !on; // the preview never takes the pointer (no hover flicker over the strip)
        _ddExpShown = false;
        TvDdPreviewHost.BeginAnimation(OpacityProperty, null);
        TvDdPreviewHost.Opacity = on ? 0 : 1;
        if (!on)
        {
            TvDdPreview.ClearValue(MaxWidthProperty); TvDdPreview.ClearValue(MaxHeightProperty);
            if (_ddExpPendingLoad && _ddShot >= 0) { _ddExpPendingLoad = false; SelectDdShot(_ddShot, focus: false); } // the stock layout always shows it
        }
        Log.Info($"Series layout: {(on ? "experimental (artwork first)" : "standard")} for {DdRow?.Result.Vn.Id}");
    }

    private void HookDdExperiment()
    {
        if (_ddExpHooked) return;
        _ddExpHooked = true;
        // controller / keyboard focus entering or leaving the strip; a real mouse move (not a made-up one from layout under a parked pointer)
        TvDdPage.GotKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => UpdateDdExpPreview("focus"), DispatcherPriority.Input);
        TvDdPage.PreviewMouseMove += (_, e) =>
        {
            if (!DdExpActive) return;
            var p = e.GetPosition(TvDdPage);
            if (_ddExpLastMouse is { } last && (last - p).LengthSquared < 0.25) return;
            _ddExpLastMouse = p;
            if (TvPointerHidden || !_ddExpPad) return;
            _ddExpPad = false;
            UpdateDdExpPreview("mouse moved");
        };
        // the strip as a whole (cells and the gaps between them): leaving it lets the preview go after a short grace (no flicker crossing a gap)
        TvDdShotsClip.MouseEnter += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!DdExpActive || TvPointerHidden || !TvDdShotsClip.IsMouseOver) return;
            _ddExpLeave?.Stop();
            if (!_ddExpHover) { _ddExpHover = true; UpdateDdExpPreview("mouse over the strip"); }
        }, DispatcherPriority.Input);
        TvDdShotsClip.MouseLeave += (_, _) =>
        {
            if (!_ddExpHover) return;
            _ddExpLeave ??= new DispatcherTimer(TimeSpan.FromMilliseconds(140), DispatcherPriority.Input, (_, _) =>
            {
                _ddExpLeave!.Stop();
                if (TvDdShotsClip.IsMouseOver) return;
                _ddExpHover = false; UpdateDdExpPreview("mouse left the strip");
            }, Dispatcher);
            _ddExpLeave.Stop(); _ddExpLeave.Start();
        };
    }

    /// <summary>A thumbnail under the mouse (experiment only): it becomes the selected screenshot, shown in the preview without a click.</summary>
    private void DdExpThumbHover(int index)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!DdExpActive || TvPointerHidden) return;
            var tiles = TvDdShots.Children.OfType<Button>().ToList();
            if (index >= tiles.Count || !tiles[index].IsMouseOver) return;
            _ddExpLeave?.Stop();
            _ddExpHover = true;
            if (index != _ddShot) SelectDdShot(index, focus: false);
            UpdateDdExpPreview("mouse on a thumbnail");
        }, DispatcherPriority.Input);
    }

    /// <summary>Controller input on the page (the preview follows focus in the strip until the mouse really moves).</summary>
    private void NoteDdExpPadInput() { if (DdExpActive) _ddExpPad = true; }

    /// <summary>Show the preview while the strip is hovered or a thumbnail has controller focus; hide it otherwise.</summary>
    private void UpdateDdExpPreview(string why)
    {
        if (!DdExpActive) return;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool focusShot = f?.Tag is "ddshot" && TvDdShots.IsAncestorOf(f);
        // v1.69 any thumbnail focus shows it (controller, keyboard, or a click: 1.67 needed controller input, so a clicked or keyboard-selected
        // thumbnail changed the selection while the preview stayed hidden)
        bool show = DdShotCount > 0 && (_ddExpHover || focusShot);
        if (show == _ddExpShown) return;
        _ddExpShown = show;
        if (show && _ddExpPendingLoad && _ddShot >= 0) { _ddExpPendingLoad = false; SelectDdShot(_ddShot, focus: false); }
        TvDdPreviewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(Motion.Duration(TvMotion, show ? 140 : 110))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        Log.Info($"Series layout (experimental): preview {(show ? "shown" : "hidden")} ({why}; {(_ddExpHover ? "mouse over the strip" : focusShot ? "focus on a thumbnail" : "strip not in use")}) at {_ddShot + 1} / {DdShotCount}");
    }

    /// <summary>The medium preview box (16:9 at most, 4:3 and others narrower at their own ratio) above the strip; the stock viewport
    /// sizes stay with <see cref="SizeDdGallery"/>.</summary>
    private void SizeDdExpPreview()
    {
        if (!DdExpActive) return;
        double colW = TvDdShotsCol.ActualWidth, hostH = TvDdPreviewHost.ActualHeight;
        if (colW < 50 || hostH < 50) return;
        double boxW = Math.Min(colW * 0.6, Math.Max(60, hostH - 30) * 16 / 9), boxH = Math.Round(boxW * 9 / 16);
        TvDdPreviewFrame.Width = double.NaN; TvDdPreviewFrame.Height = double.NaN; // the frame hugs the picture: no bars, own aspect ratio
        TvDdPreview.MaxWidth = boxW; TvDdPreview.MaxHeight = boxH; // Uniform: as large as the box allows at the picture's own ratio
    }

    /// <summary>Controller moves that differ in the experiment (no rail, no source tabs): Down from the actions or links enters the strip on
    /// the selected screenshot, Up from the strip goes back to the actions, Down in the strip stays. True when handled.</summary>
    private bool HandleDdExpPad(NavCommand cmd, FrameworkElement? f, string tag, List<Button> actions, List<Button> shots)
    {
        var current = shots.ElementAtOrDefault(_ddShot) ?? shots.FirstOrDefault();
        bool inActions = f is not null && (TvDdActions.IsAncestorOf(f) || TvDdLinks.IsAncestorOf(f));
        switch (cmd)
        {
            case NavCommand.Down when inActions && current is not null:
                if (!current.IsVisible) PlaceDdStrip(_ddShot);
                PadNavigator.SetFocus(current); Cue(UiCue.Navigate, "screenshot strip");
                return true;
            case NavCommand.Up when tag == "ddshot":
                if (actions.FirstOrDefault(b => b.IsEnabled) is { } a) PadNavigator.SetFocus(a);
                return true;
            case NavCommand.Down when tag == "ddshot":
                return true; // nothing below the strip in this layout
        }
        return false;
    }

    /// <summary>What the page's backdrop is (ShowDdSingleArt): only a screenshot backdrop follows the selected screenshot.</summary>
    private HeroArtKind? _ddArtKind;
    private int _ddExpBgVer;

    /// <summary>
    /// v1.69 Experimental Series layout: the full-screen backdrop shows the selected screenshot when the backdrop is a screenshot (the title has no
    /// wallpaper of the user's own, as for Tsui no Sora opened through Series); 1.67/1.68 kept the first screenshot behind the page whatever was
    /// selected. A wallpaper the user chose (with its framing) stays; the preview above the strip shows the selection then.
    /// </summary>
    private void DdExpBackdropFollow(int index)
    {
        if (_ddArtKind is HeroArtKind.Background || _ddSrc != DdSource.Vndb || index < 0 || index >= _ddShots.Count) return;
        string url = _ddShots[index].Url; string id = DdRow?.Result.Vn.Id ?? "?";
        int v = ++_ddExpBgVer, artVer = _ddArtVer;
        int width = (int)Math.Min(2560, Math.Max(1280, TvRoot.ActualWidth * VisualTreeHelperDpi()));
        var cache = S.Screenshots;
        Task.Run(async () =>
        {
            var p = cache.TryGet(url) ?? await cache.GetAsync(url);
            return p is null ? default : (Big: Art.LoadUpTo(p, width), Soft: Art.LoadSoft(p, 320, 4));
        }).ContinueWith(t =>
        {
            if (v != _ddExpBgVer || artVer != _ddArtVer || !DdExpActive || (DdRow?.Result.Vn.Id ?? "?") != id || !t.IsCompletedSuccessfully || t.Result.Big is null) return;
            TvDdSingleImg.Source = t.Result.Big; TvDdSingleSoft.Source = t.Result.Soft;
            if (Animate) TvDdSingleImg.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(Motion.Duration(TvMotion, 180))));
            Log.Info($"Series layout (experimental): backdrop follows screenshot {index + 1} / {_ddShots.Count} ({t.Result.Big.PixelWidth}x{t.Result.Big.PixelHeight})");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The ⋯ on a Series part's actions row: Open on VNDB (it has no room on the row at 4K Compact, and this page has no rail for
    /// X Actions). v1.68 the Experimental Series layout switch moved to Settings › Appearance.</summary>
    private void OpenDdSeriesMore(Button anchor)
    {
        if (DdRow is not { } r) return;
        var rows = new List<SheetRow>
        {
            new(null, false, "Open on VNDB", false, "Open on VNDB in the browser", () => { _discover?.OpenOnVndb(r); RefocusDdAction("ddxmore"); }) { Glyph = "", Key = "vndb" },
        };
        Log.Info($"Series part: ⋯ menu for {r.Result.Vn.Id}: {string.Join(", ", rows.Select(x => x.Key))}");
        OpenTvSheet(r.Title, "Series part", rows, anchor, "series part more", focusKey: "vndb", onCancel: () => RefocusDdAction("ddxmore"), width: TvMenuWidth);
    }

    /// <summary>A Series part's layout must be redone when TV Settings closes (the page sits behind Settings while it is open).</summary>
    private bool _ddExpRelayoutPending;

    /// <summary>
    /// v1.68 Settings › Appearance › Experimental Series layout (TV Settings page and the Desktop Settings window; it was the Series part's
    /// ⋯ menu in 1.67). Same saved value (<c>tvSeriesPartExperiment</c>), saved at once. A Series part open behind TV Settings switches when
    /// Settings closes (<see cref="ApplyPendingDdExperiment"/>), on the same title and screenshot; otherwise the next Series part opened
    /// uses it. Never restarts anything.
    /// </summary>
    internal void SetSeriesExperiment(bool on, string how)
    {
        if (S.Settings.TvSeriesPartExperiment == on) return;
        S.Settings.TvSeriesPartExperiment = on;
        S.SaveSettings();
        Log.Info($"Series layout: experimental layout turned {(on ? "on" : "off")} ({how}){(TvDdOpen ? $"; Series part open: {DdIsSeriesPart}, screenshot {_ddShot + 1} / {DdShotCount}" : "")}");
        if (!TvDdOpen) return;
        if (TvSettingsOpen) { _ddExpRelayoutPending = true; return; }
        RelayoutDdExperiment();
    }

    /// <summary>Settings closed: redo the Series part's layout if the setting changed, and return the control that should get focus back
    /// (<paramref name="focus"/> itself, or its equivalent when the rebuild replaced it: the same action, or the selected thumbnail).</summary>
    private FrameworkElement? ApplyPendingDdExperiment(FrameworkElement? focus)
    {
        if (!_ddExpRelayoutPending) return focus;
        _ddExpRelayoutPending = false;
        if (!TvDdOpen) return focus;
        string? tag = focus?.Tag as string;
        RelayoutDdExperiment();
        if (focus is not null && IsAncestorOf(focus) && focus.Visibility == Visibility.Visible) return focus;
        FrameworkElement? eq = null;
        if (tag == "ddshot") eq = TvDdShots.Children.OfType<Button>().ElementAtOrDefault(Math.Max(0, _ddShot));
        else if (tag is { Length: > 0 }) eq = TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == tag && b.Visibility == Visibility.Visible);
        eq ??= TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled && b.Visibility == Visibility.Visible);
        Log.Info($"Series layout: focus after Settings → {(eq is null ? "none" : eq.Tag)} (was {tag ?? "none"})");
        return eq ?? focus;
    }

    /// <summary>Re-lay out the open Details on the title shown: same screenshot selected; the actions are rebuilt (Read more follows the
    /// excerpt's new length).</summary>
    private void RelayoutDdExperiment()
    {
        if (!TvDdOpen || DdRow is not { } r) return;
        _ddExpHover = _ddExpPad = false;
        ApplyDdLayout();
        TvDdCard.UpdateLayout();
        SizeDdGallery();
        if (_ddShot >= 0) PlaceDdStrip(_ddShot);
        FitDdSynopsis();
        BuildDdActions(r, _ddSynFull.Length > 0 ? _ddSynFull : null);
        QueueTvHints();
        Log.Info($"Series layout: re-laid out {r.Result.Vn.Id} ({(DdExpActive ? "experimental" : "standard")}) at screenshot {_ddShot + 1} / {DdShotCount}");
    }
}
