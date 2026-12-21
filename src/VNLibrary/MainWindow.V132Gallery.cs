using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.32 Gallery View, a second layout for TV Details opened from Continue, Library and My Collections (TV Mode › Details layout;
/// Legacy View, the v1.29–1.31 layout, stays the default). Left: title, status and total time, last played, a synopsis preview,
/// Play and Read more over a matte fade (Status, Note and the rest are in the game menu, X). Right: My screenshots / VNDB, one
/// large screenshot in its own aspect ratio, its place ("2 / 8"), and a smaller thumbnail strip. The strip is Legacy View's
/// filmstrip moved into the gallery (smaller thumbnails), so lazy loading, Left / Right, A fullscreen, X picture actions and the
/// viewer's way back to the same source and picture are the same code in both layouts. Same data, viewer and actions.
/// </summary>
public partial class MainWindow
{
    /// <summary>The Details on screen uses Gallery View (decided when Details opens).</summary>
    private bool _tvGallery;
    private bool GalleryPreferred => string.Equals(S.Settings.TvDetailsLayout, "Gallery", StringComparison.OrdinalIgnoreCase);
    private DataTemplate? _legacyShotTemplate;
    private int _galVersion, _galIndex = -1;
    private bool _galHooked;

    /// <summary>The screenshots part that comes in with Details and leaves for Read more (the filmstrip or the gallery).</summary>
    private FrameworkElement TvShotsPanel => _tvGallery ? TvGallery : TvDetailsShotsSection;
    private TranslateTransform TvShotsShift => _tvGallery ? TvGalleryShift : TvDetailsStripShift;

    /// <summary>Put the filmstrip, the source tabs and the left column where the chosen layout has them.</summary>
    private void ApplyTvDetailsLayout()
    {
        _tvGallery = GalleryPreferred;
        _legacyShotTemplate ??= TvDetailsShots.ItemTemplate;
        Move(TvDetailsStripClip, _tvGallery ? TvGalleryStripHost : (Panel)TvDetailsStripClipHost, 1);
        Move(TvDetailsShotTabs, _tvGallery ? TvGalleryTabsHost : TvDetailsShotsHeader, _tvGallery ? 0 : 1);
        TvDetailsShots.ItemTemplate = _tvGallery ? (DataTemplate)FindResource("TvGalleryThumb") : _legacyShotTemplate;
        TvDetailsStripClip.Margin = _tvGallery ? new Thickness(-26, 0, -26, 0) : new Thickness(-72, 0, -72, 0);
        Canvas.SetTop(TvDetailsShots, _tvGallery ? 16 : 22);
        // v1.49 a larger cover beside the title. Only the title row takes the cover's extra width (into the gap before the screenshots),
        // so the title keeps its room and the synopsis, the actions and the screenshots stay exactly where they were
        double layoutH = 1080 / Math.Max(0.5, S.Settings.TvUiScale);
        var (pw, ph) = DetailsPoster.Library(layoutH);
        TvDetailsPoster.MaxWidth = pw;
        TvDetailsPoster.MaxHeight = ph * 1.08;
        TvDetailsHead.Margin = new Thickness(0, 0, -DetailsPoster.LibraryExtraWidth(layoutH), 0);
        // v1.77 the Library Details column is 780 (v1.75: room for one action row); the gallery is measured after the gutter
        bool sharedLib = _tvGallery && V5LibOn;
        TvDetailsTop.Width = _tvGallery ? (sharedLib ? V7LibColMax : 640) : 820;
        TvDetailsReadHost.Width = _tvGallery ? (sharedLib ? V7LibColMax - 40 : 600) : 760;
        TvDetailsTitle.FontSize = _tvGallery ? 60 : 64;
        TvDetailsLastLine.Visibility = _tvGallery ? Visibility.Visible : Visibility.Collapsed;
        TvDetailsArtFrame.Opacity = _tvGallery ? 0.5 : 1; // the gallery's pictures stand out from the backdrop
        if (_tvDetailsUnder is not null) _tvDetailsUnder.Opacity = _tvGallery ? 0.45 : 0.85; // v1.50 the blurred fill too
        _galIndex = -1;
        ShowTvDetailsLayoutParts();
        LayoutTvGallery();
        UpdateTvShotTabGlyphs(); // v1.33
        if (!_galHooked) { _galHooked = true; TvDetails.SizeChanged += (_, _) => { if (TvDetailsOpen && _tvGallery) V7LayoutLib("resize", refit: true); }; }

        static void Move(FrameworkElement el, Panel to, int index)
        {
            if (ReferenceEquals(el.Parent, to)) return;
            (el.Parent as Panel)?.Children.Remove(el);
            to.Children.Insert(Math.Min(index, to.Children.Count), el);
        }
    }

    /// <summary>Which screenshot part shows (Read more hides it separately).</summary>
    private void ShowTvDetailsLayoutParts()
    {
        TvDetailsShotsSection.Visibility = _tvGallery ? Visibility.Collapsed : Visibility.Visible;
        TvGallery.Visibility = _tvGallery ? Visibility.Visible : Visibility.Collapsed;
        if (_tvGallery) TvDetailsMinor.Visibility = Visibility.Collapsed;
    }

    /// <summary>The gallery takes the room right of the text column and the gutter (v1.77: a real gutter, measured from the column's
    /// actual right edge; at tight sizes the gallery is smaller rather than touching the text).</summary>
    private void LayoutTvGallery()
    {
        if (!_tvGallery) return;
        double w = TvDetails.ActualWidth;
        if (w <= 0) return;
        double left = !double.IsNaN(TvDetailsTop.Width) && TvDetailsTop.Width > 0 ? TvDetailsTop.Width : TvDetailsTop.ActualWidth;
        if (left <= 0) left = V5LibOn ? V7LibColMax : 640;
        double g = w - V7ColumnOffset - left - V7Gutter;
        TvGallery.Width = Math.Max(320, g);
        // the preview's border hugs the picture (natural aspect ratio; portrait pictures stay whole)
        TvGalleryPreview.MaxWidth = TvGallery.Width;
    }

    /// <summary>Read more in Gallery View: the reader has its own, wider text host; the Details column constraints are restored
    /// (and everything measured again) before the returning frame (v1.77).</summary>
    private void WidenTvReadColumn(bool open)
    {
        if (!_tvGallery) return;
        if (TvDetailsOpen) { V7LayoutLib(open ? "reader" : "reader closed", refit: !open); return; }
        TvDetailsTop.Width = open ? 1100 : V5LibOn ? V7LibColMax : 640;
        TvDetailsReadHost.Width = open ? 1040 : V5LibOn ? V7LibColMax - 40 : 600;
    }

    /// <summary>Status · "24 h 18 min total" in the info line and "Last played yesterday" under it.</summary>
    private void FillTvGalleryInfo(EntryViewModel vm)
    {
        TvDetailsPlayInfo.Text = PlayTimeText.Total(vm.EffectivePlaySeconds) ?? "Not played yet";
        TvDetailsLastLine.Text = PlayTimeText.LastPlayed(vm.EffectiveLastPlayedUtc, DateTime.UtcNow) ?? "";
        // v1.81 the shared layout says it once (the line under the title and Last session); this older line came back after a play-time update
        TvDetailsLastLine.Visibility = TvDetailsLastLine.Text.Length > 0 && !V5LibOn ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(TvDetailsPlayRow, $"Play information: {TvDetailsPlayInfo.Text}. {TvDetailsLastLine.Text}");
    }

    /// <summary>
    /// Show screenshot <paramref name="index"/> large (the thumbnail at once, then the full picture), mark its thumbnail and say its
    /// place; <paramref name="empty"/> is the sentence for a source without pictures. Late pictures of another selection are dropped.
    /// </summary>
    private void SelectTvGalleryShot(int index, string? empty = null)
    {
        int n = _tvFrames.Count;
        for (int i = 0; i < n; i++) _tvFrames[i].IsCurrent = i == index;
        if (n == 0)
        {
            ++_galVersion;
            _galIndex = -1;
            TvGalleryPreview.Source = null;
            TvGalleryFrame.Visibility = Visibility.Collapsed;
            TvGalleryNote.Text = empty ?? TvDetailsNoShots.Text;
            TvGalleryNote.Visibility = Visibility.Visible;
            TvGalleryCount.Text = "";
            TvGalleryStripHost.Visibility = Visibility.Collapsed;
            return;
        }
        index = Math.Clamp(index, 0, n - 1);
        _galPos[_tvShotSource] = index; // v1.33 this source's place, for LB / RB and the tabs
        TvGalleryStripHost.Visibility = Visibility.Visible;
        TvGalleryCount.Text = $"{index + 1} / {n}";
        Dispatcher.BeginInvoke(V5LibGalleryNow, System.Windows.Threading.DispatcherPriority.Loaded); // v1.75 LT / RT beside the count
        System.Windows.Automation.AutomationProperties.SetName(TvGalleryCount, $"Screenshot {index + 1} of {n}");
        // v1.71 only a full picture ends here: a stand-in (the strip's small thumbnail) left by a load that was superseded stays as the large
        // preview in 1.70 when the same frame was selected again
        if (index == _galIndex && TvGalleryPreview.Source is not null && _galFull) return;
        // v1.34 a new load only now: v1.33 counted the version before the check above, so re-selecting the same picture right
        // after LB / RB cancelled the load that was bringing it, and the other source's picture stayed in the large view.
        int v = ++_galVersion;
        _galIndex = index;
        var shot = _tvFrames[index];
        TvGalleryNote.Visibility = Visibility.Collapsed;
        TvGalleryFrame.Visibility = Visibility.Visible;
        _galFull = false;
        if (shot.Image is not null) TvGalleryPreview.Source = shot.Image; // the thumbnail first: no empty frame while the full one loads
        if (TvDetails.DataContext is not EntryViewModel vm) return;
        // v1.38.1 the full picture decoded before (earlier open / ahead): shown at once, nothing loads
        if (shot.ArtPath is null && CachedDetailsLarge(vm.Id, shot.Personal, shot.Index) is { } ready) { TvGalleryPreview.Source = ready; _galFull = true; TouchDetailsPics(vm.Id); return; }
        var gallery = vm.Gallery.ToList();
        var personal = vm.Personal.ToList();
        var shots = S.Screenshots;
        bool mine = shot.Personal;
        int at = shot.Index;
        // v1.49 decoded at the frame's own device pixels and never wider than the file. Before, a fixed 1920-pixel decode made the
        // decoder enlarge a smaller screenshot (Tsui no Sora Remake: 1600×1200 → 1920×1440) before the frame scaled it again.
        int frameW = TvDevicePixels(TvGalleryFrame.Parent is FrameworkElement fp && fp.ActualWidth > 0 ? fp.ActualWidth : 1060, 960, 3840);
        var standin = shot.Image as BitmapSource;
        bool upgradeCell = shot.Standin;
        int cell = TvDevicePixels(FrameW, 240, 1280);
        string? artPath = shot.ArtPath; // v1.54 My Artwork
        int artTurn = shot.ArtTurn; // v1.62 its saved orientation
        var src = artPath is null && !mine && at < gallery.Count ? gallery[at] : null;
        Task.Run(async () =>
        {
            string? path = null;
            if (artPath is not null) path = System.IO.File.Exists(artPath) ? artPath : null;
            else if (mine) path = at < personal.Count && System.IO.File.Exists(personal[at].Path) ? personal[at].Path : null;
            else if (at < gallery.Count) path = shots.TryGet(gallery[at].Url) ?? await shots.GetAsync(gallery[at].Url);
            var big = path is null ? null : artPath is not null ? Art.LoadTurned(path, frameW, artTurn) : Art.LoadUpTo(path, frameW);
            // the strip cell's stand-in (VNDB's thumbnail) gives way to the full screenshot now that it is on this PC
            var small = big is not null && upgradeCell ? Art.LoadUpTo(path, cell) : null;
            return (Big: big, Small: small, File: path is not null ? Art.PixelSize(path) : null);
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result.Big is BitmapSource kept && artPath is null) KeepDetailsLarge(vm.Id, mine, at, kept); // v1.38.1 for the next open
            if (t.IsCompletedSuccessfully && t.Result.Small is BitmapSource cellBmp && artPath is null) { shot.Image = cellBmp; shot.Standin = false; KeepDetailsThumb(vm.Id, mine, at, cellBmp); }
            if (t.IsCompletedSuccessfully && t.Result.Big is BitmapSource shown)
                Log.Info($"TV Gallery: {(mine ? "mine" : "VNDB")} {at + 1}/{(mine ? personal.Count : gallery.Count)}{(src is not null ? $" {src.Url} (VNDB {src.Width}x{src.Height})" : "")}: file {t.Result.File?.Width}x{t.Result.File?.Height},"
                    + $" decoded {shown.PixelWidth}x{shown.PixelHeight} for a {frameW}-pixel-wide frame{(standin is not null ? $"; stand-in first {standin.PixelWidth}x{standin.PixelHeight}" : "")}{(t.Result.Small is not null ? "; strip cell upgraded from the VNDB thumbnail" : "")}");
            if (v != _galVersion || !TvDetailsOpen || !_tvGallery) return; // another picture (or title) by now
            if (t.IsCompletedSuccessfully && t.Result.Big is BitmapSource bmp)
            {
                // v1.38.1 not in the middle of the opening slide (a 1920 px upload there was a visible hitch)
                AfterTvDetailsSettled(() => { if (v == _galVersion && TvDetailsOpen && _tvGallery) { TvGalleryPreview.Source = bmp; _galFull = true; } });
                return;
            }
            if (TvGalleryPreview.Source is null)
            {
                TvGalleryFrame.Visibility = Visibility.Collapsed;
                TvGalleryNote.Text = "Couldn't load this screenshot. It may be offline or missing; the others can still be browsed.";
                TvGalleryNote.Visibility = Visibility.Visible;
            }
            Log.Info($"TV Gallery: screenshot {at + 1} ({(mine ? "mine" : "VNDB")}) {(t.IsFaulted ? "failed: " + t.Exception?.GetBaseException().Message : "unavailable")}; {(TvGalleryPreview.Source is null ? "note shown" : "thumbnail kept")}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>v1.71 the large preview shows the selected frame's full picture (not its strip stand-in).</summary>
    private bool _galFull;

    /// <summary>v1.71 verification: what the selected frame loaded (strip cell, inline preview, viewer), in pixels.</summary>
    private string DescribeGalleryPixels()
    {
        static string Px(ImageSource? s) => s is BitmapSource b ? $"{b.PixelWidth}x{b.PixelHeight}" : s is null ? "none" : "?";
        var cur = _galIndex >= 0 && _galIndex < _tvFrames.Count ? _tvFrames[_galIndex] : null;
        string src = cur is null || TvDetails.DataContext is not EntryViewModel vm ? "" : cur.Personal ? "mine" : vm.Gallery.ElementAtOrDefault(cur.Index) is { } g ? $"VNDB {g.Width}x{g.Height} {g.Url}" : "";
        return $"frame {_galIndex + 1}/{_tvFrames.Count} ({src}); cell {Px(cur?.Image)}{(cur?.Standin == true ? " (VNDB thumbnail stand-in)" : "")}; preview {Px(TvGalleryPreview.Source)} {(_galFull ? "full" : "STAND-IN")}; "
            + $"viewer {(ViewerOverlay.Visibility == Visibility.Visible ? $"{_viewerIndex + 1}/{_viewerItems.Count} {Px(ViewerImage.Source)}{(ViewerLoading.Visibility == Visibility.Visible ? " (loading)" : "")}" : "closed")}";
    }

    /// <summary>v1.49 a layout width in device pixels (display DPI and the TV layout's scale), for decode sizes.</summary>
    private int TvDevicePixels(double layoutWidth, int min, int max)
    {
        double s = VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1);
        return (int)Math.Clamp(Math.Round(layoutWidth * s), min, max);
    }

    /// <summary>
    /// Gallery View focus: Play / Read more on the left; Right from the last of them goes to the selected thumbnail (or the source
    /// tabs when there are none). In the strip Left / Right change the selected screenshot (the preview follows), Left from the first
    /// goes back to the actions, Up to the source tabs; Down from the tabs returns to the strip.
    /// </summary>
    private FrameworkElement? TvGalleryNavMove(FrameworkElement f, NavCommand cmd)
    {
        var actions = PadNavigator.Collect(TvDetailsActions, null).Where(b => b.IsVisible).ToList();
        var tabs = TvShotTabs();
        bool inStrip = f.DataContext is TvShot && TvDetailsShots.IsAncestorOf(f);
        FrameworkElement? target = null;
        if (inStrip)
        {
            int i = ((TvShot)f.DataContext).Index;
            switch (cmd)
            {
                case NavCommand.Left when i == 0: target = _tvDetailsLastAction is { IsVisible: true } la && actions.Contains(la) ? la : actions.LastOrDefault(); break;
                case NavCommand.Left or NavCommand.Right:
                    int next = i + (cmd == NavCommand.Right ? 1 : -1);
                    if (next >= 0 && next < _tvFrames.Count) FocusTvFrame(next);
                    return null;
                case NavCommand.Up: target = CheckedTab(); break;
            }
        }
        else if (tabs.Contains(f))
        {
            int k = tabs.IndexOf(f);
            switch (cmd)
            {
                case NavCommand.Left when k == 0: target = _tvDetailsLastAction is { IsVisible: true } la2 && actions.Contains(la2) ? la2 : actions.LastOrDefault(); break;
                case NavCommand.Left: target = tabs[k - 1]; break;
                case NavCommand.Right when k < tabs.Count - 1: target = tabs[k + 1]; break;
                case NavCommand.Down: if (_tvFrames.Count > 0) { FocusTvFrame(Math.Max(0, _galIndex)); return null; } target = GalleryBackTarget(actions); break; // v1.71 an empty tab: back to the actions
            }
        }
        else
        {
            int k = actions.IndexOf(f);
            if (k < 0) { PadNavigator.SetFocus(TvDetailsPlay); return TvDetailsPlay; }
            switch (cmd)
            {
                // v1.71 Left / Right stay on the action's rendered line (1.70 followed the list order, so Right from Read more jumped down to
                // Series and the gallery was only reachable from the last action, Trailer and news): Right at the end of any line enters the gallery
                case NavCommand.Left: target = WrapLineStep(actions, f, -1); break;
                case NavCommand.Right when WrapLineStep(actions, f, 1) is { } nextOnLine: target = nextOnLine; break;
                // v1.55 the action row wraps (Series under Play in the narrow left column): Up / Down move between its rendered lines
                case NavCommand.Up or NavCommand.Down: target = WrapLineMove(actions, f, cmd == NavCommand.Up ? -1 : 1); break;
                case NavCommand.Right:
                    _tvDetailsLastAction = f;
                    Log.Info($"TV Gallery: Right from '{AutomationProperties.GetName(f)}' → {(_tvFrames.Count > 0 ? $"thumbnail {Math.Max(0, _galIndex) + 1} of {_tvFrames.Count}" : "the source tabs (no pictures)")}");
                    if (_tvFrames.Count > 0) { FocusTvFrame(Math.Max(0, _galIndex)); return null; }
                    target = CheckedTab();
                    break;
            }
        }
        if (target is null) return null;
        if (actions.Contains(target) is false && actions.Contains(f)) _tvDetailsLastAction = f;
        PadNavigator.SetFocus(target);
        QueueTvHints();
        return target;

        FrameworkElement? CheckedTab() => CheckedShotTab();
    }

    /// <summary>v1.71 the action to return to from the gallery: the one Right came from, else the last on the first line, else Play.</summary>
    private FrameworkElement GalleryBackTarget(List<FrameworkElement> actions) =>
        _tvDetailsLastAction is { IsVisible: true } la && actions.Contains(la) ? la : actions.FirstOrDefault(a => a.IsVisible) ?? TvDetailsPlay;

    /// <summary>v1.71 B in the inline gallery (thumbnails or source tabs): back to the Details actions (1.70 closed Details at once, so a
    /// controller "got out" only to the Library, where the next A opened the launch menu). Once on the actions, B is the page's Back.</summary>
    private bool TvGalleryBack(FrameworkElement? f)
    {
        if (!_tvGallery || _tvReadMore || f is null) return false;
        bool inStrip = f.DataContext is TvShot && TvDetailsShots.IsAncestorOf(f);
        bool onTab = TvShotTabs().Contains(f);
        if (!inStrip && !onTab && !TvGallery.IsAncestorOf(f)) return false;
        var actions = PadNavigator.Collect(TvDetailsActions, null).Where(b => b.IsVisible).ToList();
        var to = GalleryBackTarget(actions);
        PadNavigator.SetFocus(to);
        Log.Info($"TV Gallery: B from {(inStrip ? $"thumbnail {((TvShot)f.DataContext).Index + 1}" : onTab ? $"tab '{AutomationProperties.GetName(f)}'" : "the gallery")} → actions ({AutomationProperties.GetName(to)})");
        QueueTvHints();
        return true;
    }

    /// <summary>v1.55 the next control left (-1) or right (+1) on the same rendered line of a wrapping row; null at the line's end
    /// (no jump to another line).</summary>
    internal static FrameworkElement? WrapLineStep(IReadOnlyList<FrameworkElement> row, FrameworkElement from, int dir)
    {
        if (PresentationSource.FromVisual(from) is null) return null;
        Point P(FrameworkElement b)
        {
            try { var q = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), from); return new Point(q.X - from.ActualWidth / 2, q.Y - from.ActualHeight / 2); } // centre to centre
            catch (InvalidOperationException) { return new Point(double.NaN, double.NaN); }
        }
        return row.Where(b => !ReferenceEquals(b, from) && b.IsVisible).Select(b => (b, q: P(b)))
            .Where(t => !double.IsNaN(t.q.X) && Math.Abs(t.q.Y) <= 10 && Math.Sign(t.q.X) == dir)
            .OrderBy(t => Math.Abs(t.q.X)).Select(t => t.b).FirstOrDefault();
    }

    /// <summary>v1.55 the nearest control on the rendered line above (-1) or below (+1) in a wrapping row of controls; null when the row
    /// has no line there. Lines are told apart by their centres (more than 10 px apart).</summary>
    internal static FrameworkElement? WrapLineMove(IReadOnlyList<FrameworkElement> row, FrameworkElement from, int dir)
    {
        if (row.Count < 2 || PresentationSource.FromVisual(from) is null) return null;
        Point P(FrameworkElement b)
        {
            try { var q = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), from); return new Point(q.X - from.ActualWidth / 2, q.Y - from.ActualHeight / 2); } // centre to centre
            catch (InvalidOperationException) { return new Point(double.NaN, double.NaN); }
        }
        var p = new Point(0, 0);
        return row.Where(b => !ReferenceEquals(b, from) && b.IsVisible)
            .Select(b => (b, q: P(b)))
            .Where(t => !double.IsNaN(t.q.Y) && Math.Sign(t.q.Y - p.Y) == dir && Math.Abs(t.q.Y - p.Y) > 10)
            .OrderBy(t => Math.Abs(t.q.Y - p.Y)).ThenBy(t => Math.Abs(t.q.X - p.X)).Select(t => t.b).FirstOrDefault();
    }
}
