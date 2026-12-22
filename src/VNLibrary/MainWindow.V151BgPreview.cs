using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.51 the background preview, a full-screen page of its own (it replaces v1.50's "Use this background?" sheet over the Details page,
/// where the gallery and the dialog covered the picture and a 4500×3500 original counted as a portrait cover and wasn't drawn at all).
/// The selected original fills the window with exactly the framing the launcher uses after Apply (Fill, the scene's focus point, no
/// extra dimming). A compact translucent bar at the bottom: Apply background (only once a verified image is ready), Show with interface
/// (the real Library page with this wallpaper behind it, same framing), Back to results, Open source, and the source and real pixel size.
/// Loading and failure are explicit (Retry / Back); nothing else stands in while it loads. Every download has a version and its own
/// cancellation, so a late answer for an earlier candidate (or after Back) is dropped and its file deleted.
/// </summary>
public partial class MainWindow
{
    private Grid? _bgPv, _bgPvBar;
    private Border? _bgPvShade, _bgPvBarBox;
    private FramedImage? _bgPvImg;
    private Border? _bgPvStateBox;
    private TextBlock? _bgPvStateText, _bgPvTitle, _bgPvInfo;
    private Button? _bgPvApply, _bgPvUi, _bgPvBack, _bgPvSource, _bgPvRetry;

    private List<FrameworkElement> _bgPvUnhidden = new();
    private Action? _bgAfterReady;
    private bool BgPreviewOpen => _bgPv is { Visibility: Visibility.Visible };

    private void EnsureBgPreview()
    {
        if (_bgPv is not null) return;
        _bgPv = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_bgPv, "Background preview");
        _bgPvShade = new Border { Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09)) };
        _bgPvImg = new FramedImage { MaxUpscale = 0, IsHitTestVisible = false, SoftEdges = true }; // v1.52 the framing being tried (Fill or Fit), soft edges
        AutomationProperties.SetName(_bgPvImg, "Background preview image");
        _bgPvStateText = new TextBlock { FontSize = 26, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 900 };
        _bgPvStateBox = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(34, 22, 34, 22), CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x15, 0x0F, 0x11)), Child = _bgPvStateText, LayoutTransform = TvScale,
        };
        Button Btn(string text, string tag, string glyph, Action run, bool accent = false)
        {
            var b = new Button
            {
                Style = (Style)FindResource(accent ? "TvAccentButton" : "TvButton"), Tag = tag, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(14, 4, 0, 4),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
                } },
            };
            AutomationProperties.SetName(b, text);
            b.Click += (_, _) => run();
            return b;
        }
        _bgPvApply = Btn("Apply as background", "bgpvapply", MenuGlyphs.Save, () => { if (_bgFind is { } f) ApplyBg(f); }, accent: true);
        _bgPvRetry = Btn("Retry", "bgpvretry", "", () => { if (_bgFind is { Previewing: { } h } f) LoadBgPreview(f, h); });
        _bgPvUi = Btn("Show with interface", "bgpvui", "", () => { if (_bgFind is { } f) SetBgPreviewUi(f, !f.WithUi); });
        _bgPvBack = Btn("Back to results", "bgpvback", MenuGlyphs.Back, () => { if (_bgFind is { } f) EndBgPreview(f, "Back", resume: true); });
        _bgPvSource = Btn("Open source", "bgpvsource", MenuGlyphs.Open, () => { if (_bgFind is { Previewing: { } h }) OpenBgSourcePage(h); });
        _bgPvTitle = new TextBlock { FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 };
        _bgPvInfo = new TextBlock { FontSize = 17, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xDF, 0xD9)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560, Margin = new Thickness(0, 3, 0, 0) };
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0), Children = { _bgPvTitle, _bgPvInfo } };
        BuildBgFramingBar((t, tg, g, r, a) => Btn(t, tg, g, r, a)); // v1.52
        BuildBgRotationButton((t, tg, g, r, a) => Btn(t, tg, g, r, a)); // v1.52
        BuildBgKeepButton((t, tg, g, r, a) => Btn(t, tg, g, r, a)); // v1.53 Save to My Artwork
        BuildBgTurnButtons((t, tg, g, r, a) => Btn(t, tg, g, r, a)); // v1.61.1 quarter turns and Reset
        _bgPvAddCur = Btn("Add to current rotation", "bgpvaddcur", "", () => { if (_bgFind is { } f) AddPreviewToCurrentRotation(f); }, accent: true); // v1.54
        // v1.54 the buttons wrap onto a second line when they don't fit the screen (Add to current rotation made the row too wide at 1080p)
        var buttons = _bgPvButtons = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _bgPvAddCur, _bgPvApply, _bgPvRetry, _bgPvTurnL!, _bgPvTurnR!, _bgPvFrame!, _bgPvReset!, _bgPvUi, _bgPvRotate!, _bgPvKeep!, _bgPvBack, _bgPvSource } };
        _bgPvBar = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        Grid.SetColumn(buttons, 1);
        Grid.SetColumn(_bgPvFrameButtons!, 1);
        _bgPvBar.Children.Add(info); _bgPvBar.Children.Add(buttons); _bgPvBar.Children.Add(_bgPvFrameButtons!);
        var bar = _bgPvBarBox = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 28), Padding = new Thickness(18, 12, 14, 12), CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x12, 0x0D, 0x0F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Child = _bgPvBar, LayoutTransform = TvScale,
        };
        AutomationProperties.SetName(bar, "Background preview controls");
        _bgPvDim = new Border { IsHitTestVisible = false }; // v1.53 the same single dimming layer as the scene (Dim wallpapers)
        _bgPv.Children.Add(_bgPvShade); _bgPv.Children.Add(_bgPvImg); _bgPv.Children.Add(_bgPvDim); _bgPv.Children.Add(_bgPvStateBox); _bgPv.Children.Add(bar);
        ApplyTvDim();
        Panel.SetZIndex(_bgPv, 900);
        Grid.SetRowSpan(_bgPv, 2);
        TvRoot.Children.Add(_bgPv); // unscaled: the picture covers the real window pixels, as TvArt does
    }

    /// <summary>A result (grid, web panel, pasted link or file) was chosen: the preview page opens at once, then the original loads.</summary>
    private void StartBgPreview(BgFind f, BgHit h, string from)
    {
        if (_bgFind != f) return;
        if (f.Poster) { _ = PosterFromHitAsync(f, h, from); return; } // v1.53 Find a poster: straight into the poster editor
        EnsureBgPreview();
        if (from == "results" && BgResultsOpen)
        {
            f.ResultsOffset = _bgScroll!.VerticalOffset;
            f.ResultsFocus = PadNavigator.FocusOf(this) as Button;
            _bgRoot!.Visibility = Visibility.Collapsed; // kept as it is (thumbnails, scroll) for Back
        }
        if (TvSheetOpen) CloseTvSheet("background preview", null);
        HideBgWeb();
        f.ReturnTo = from;
        f.WithUi = false;
        HideDetailsForBgPreview(f);
        _bgPv!.Visibility = Visibility.Visible;
        Log.Info($"Find a background: preview page for {h.Source} {h.Id} ({h.Dimensions} claimed) from {from}");
        LoadBgPreview(f, h);
    }

    private void LoadBgPreview(BgFind f, BgHit h)
    {
        int ver = ++f.PvVersion;
        f.PvCts?.Cancel();
        var cts = f.PvCts = new CancellationTokenSource();
        ClearBgPreviewFile(f);
        f.Previewing = h; f.PvState = "loading"; f.PvError = null; f.PvSize = null;
        f.FromMyArt = SavedItemFor(f, h); // v1.83.1 the saved state follows this image (1.83 kept the previous result's)
        f.Framing = (f.StartFraming ?? ArtFraming.Default).Normalize(); f.FramingBefore = null; _pad.LeftStickCaptured = false; // v1.52 each candidate starts centred, Fill
        _bgPvImg!.Source = null;
        _bgPvImg.Framing = f.Framing;
        UpdateBgPreviewChrome(f);
        PadNavigator.SetFocus(_bgPvBack!);
        QueueTvHints();
        var dir = BgCacheDir; var client = BgClient;
        int decodeW = (int)Math.Min(3840, Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi()));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ = Task.Run(async () =>
        {
            byte[]? bytes; string? error = null;
            if (h.Source == BgSource.File)
            {
                try { bytes = new FileInfo(h.OriginalUrl).Length > 80_000_000 ? null : await File.ReadAllBytesAsync(h.OriginalUrl, cts.Token).ConfigureAwait(false); error = bytes is null ? "too large" : null; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bytes = null; error = "the file couldn't be read"; }
            }
            else
            {
                var r = await client.FetchAsync(h.OriginalUrl, 80_000_000, h.PageUrl.Length > 0 ? h.PageUrl : null, cts.Token).ConfigureAwait(false);
                bytes = r.Bytes; error = r.Error;
            }
            if (bytes is null) return (Path: (string?)null, Bmp: (BitmapSource?)null, Size: ((int, int)?)null, Error: error ?? "no data");
            Directory.CreateDirectory(dir);
            if (ImageExtension(bytes) is not { } ext) return (null, null, null, "the download isn't an image (it may be a web page)");
            var path = Path.Combine(dir, $"preview-{ver}-{h.Source.ToString().ToLowerInvariant()}-{Sanitize(h.Id)}{ext}");
            await File.WriteAllBytesAsync(path, bytes, cts.Token).ConfigureAwait(false);
            // the bytes decide: a real image with a real size, or nothing (a page, a broken file)
            if (Art.PixelSize(path) is not { } px || Art.LoadUpTo(path, decodeW) is not { } bmp) { TryDelete(path); return (null, null, null, "the download isn't an image this app can read (it may be a web page)"); }
            bmp.Freeze();
            return (Path: path, Bmp: bmp, Size: ((int, int)?)px, Error: (string?)null);
        }, cts.Token).ContinueWith(t =>
        {
            var stale = ver != f.PvVersion || _bgFind != f || !BgPreviewOpen;
            if (t.IsCanceled || (t.IsFaulted && t.Exception?.GetBaseException() is OperationCanceledException)) { Log.Info($"Find a background: download of {h.Source} {h.Id} cancelled"); return; }
            if (t.IsFaulted)
            {
                if (stale) return;
                f.PvState = "error"; f.PvError = t.Exception?.GetBaseException() is IOException io ? $"it couldn't be cached ({io.Message})" : "it couldn't be loaded";
                UpdateBgPreviewChrome(f);
                return;
            }
            var (path, bmp, size, error) = t.Result;
            if (stale)
            {
                if (path is not null) TryDelete(path);
                Log.Info($"Find a background: late answer for {h.Source} {h.Id} ignored (version {ver}, now {f.PvVersion}{(_bgFind != f ? ", picker closed" : "")})");
                return;
            }
            if (path is null || bmp is null || size is not { } px)
            {
                f.PvState = "error"; f.PvError = error;
                Log.Info($"Find a background: original of {h.Source} {h.Id} not available: {error} ({sw.ElapsedMilliseconds} ms)");
                UpdateBgPreviewChrome(f);
                PadNavigator.SetFocus(_bgPvRetry!);
                QueueTvHints();
                return;
            }
            f.PreviewFile = path; f.PvSize = px; f.PvState = "ready";
            BgPreview[f.Vm.Id] = path;
            BgPreviewFraming[f.Vm.Id] = f.Framing;
            CleanBgPreviews(path);
            _bgPvImg!.Source = bmp;
            Log.Info($"Find a background: previewing {h.Source} {h.Id}: verified {px.Item1}x{px.Item2} ({new FileInfo(path).Length / 1024} KB, {sw.ElapsedMilliseconds} ms){(h.Width > 0 && (h.Width != px.Item1 || h.Height != px.Item2) ? $", source claimed {h.Width}x{h.Height}" : "")}");
            UpdateBgPreviewChrome(f);
            if (f.WithUi) ShowBgSceneBehind(f);
            PadNavigator.SetFocus(_bgPvAddCur is { Visibility: Visibility.Visible } ac ? ac : _bgPvApply!); // v1.54 with a set playing: Add to current rotation first
            QueueTvHints();
            if (_bgAfterReady is { } after) { _bgAfterReady = null; after(); } // v1.53 Add to rotation straight from a screenshot
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The file type from the bytes themselves (never from the URL): PNG, JPEG, WebP, GIF, BMP, TIFF; null = not an image we keep.</summary>
    private static string? ImageExtension(byte[] b)
    {
        if (b.Length < 12) return null;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return ".png";
        if (b[0] == 0xFF && b[1] == 0xD8) return ".jpg";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return ".webp";
        if (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return ".gif";
        if (b[0] == 'B' && b[1] == 'M') return ".bmp";
        if ((b[0] == 'I' && b[1] == 'I' && b[2] == 42) || (b[0] == 'M' && b[1] == 'M' && b[3] == 42)) return ".tif";
        return null;
    }

    private void UpdateBgPreviewChrome(BgFind f)
    {
        if (_bgPv is null || f.Previewing is not { } h) return;
        bool ready = f.PvState == "ready", err = f.PvState == "error";
        _bgPvApply!.Visibility = err ? Visibility.Collapsed : Visibility.Visible;
        _bgPvApply.IsEnabled = ready;
        _bgPvRetry!.Visibility = err ? Visibility.Visible : Visibility.Collapsed;
        _bgPvUi!.IsEnabled = ready;
        _bgPvSource!.Visibility = h.Source == BgSource.File ? Visibility.Collapsed : Visibility.Visible;
        ((TextBlock)((StackPanel)_bgPvUi.Content).Children[1]).Text = f.WithUi ? "Hide interface" : "Show with interface";
        AutomationProperties.SetName(_bgPvUi, f.WithUi ? "Hide interface" : "Show with interface");
        ((TextBlock)((StackPanel)_bgPvBack!.Content).Children[1]).Text = f.ReturnTo switch { "web" => "Back to web search", "sheet" or "rotation" => "Back", _ => "Back to results" };
        AutomationProperties.SetName(_bgPvBack, ((TextBlock)((StackPanel)_bgPvBack.Content).Children[1]).Text);
        _bgPvTitle!.Text = $"Background for {f.Vm.Title}";
        // v1.52 framing mode: its own controls in the same bar; the picture can be dragged
        bool framing = f.FramingMode;
        _bgPvButtons!.Visibility = framing ? Visibility.Collapsed : Visibility.Visible;
        _bgPvFrameButtons!.Visibility = framing && !f.CropMode ? Visibility.Visible : Visibility.Collapsed;
        SyncBgCropChrome(f); // v1.58
        _bgPvFrame!.IsEnabled = ready;
        _bgPvRotate!.IsEnabled = ready;
        bool rotationPicture = f.RotationEntry is not null;
        _bgPvRotate.Visibility = rotationPicture ? Visibility.Collapsed : Visibility.Visible;
        SetBgButtonText(_bgPvApply!, rotationPicture ? "Save framing" : "Apply as background"); // v1.61.1 "Apply as background"
        UpdateBgAddCurButton(f, ready, err, rotationPicture); // v1.54
        _bgPvImg!.AllowPan = framing; _bgPvImg.IsHitTestVisible = framing;
        UpdateBgKeepButton(f, ready); // v1.53
        UpdateBgFramingButtons(f);
        // v1.61.1 the size as shown: a quarter turn swaps width and height (size checks use the turned picture too)
        string size = BgShownSize(f) is { } px ? $"{px.W}×{px.H}{(f.Framing.Rotate != 0 ? $" (turned {f.Framing.Rotate}°)" : "")}" : h.Width > 0 ? $"{h.Dimensions} (source)" : "size after download";
        string? warn = f.PvSize is { } p2 ? BackgroundSearchRules.ThumbnailWarning(p2.W, p2.H, h.Width, h.Height) : null;
        // v1.52 the decoded original decides whether it meets the chosen size (a source's claim never does)
        bool below = BgShownSize(f) is { } p3 && f.Size != BgSize.Any && !(h.Source == BgSource.SteamGridDb ? BackgroundSearchRules.FitsHero(p3.W, p3.H, f.Size) : BackgroundSearchRules.Fits(p3.W, p3.H, f.Size)); // v1.58 a wide hero by its width
        if (below && warn is null && BgShownSize(f) is { } p4)
        {
            var (mw, mh) = BackgroundSearchRules.Min(f.Size);
            warn = $"This original is {p4.W}×{p4.H}, below {BackgroundSearchRules.SizeName(f.Size)} ({mw}×{mh}). It can still be applied.";
        }
        _bgPvInfo!.Text = framing ? BgFramingInfo(f) : $"{h.SourceName} · {size}{(below ? $" · below {BackgroundSearchRules.SizeName(f.Size)}" : ready && f.Size != BgSize.Any ? $" · meets {BackgroundSearchRules.SizeName(f.Size)}" : "")}{(ready ? " · nothing is saved until Apply" : "")}";
        _bgPvStateBox!.Visibility = ready && warn is null || f.WithUi && ready || framing ? Visibility.Collapsed : Visibility.Visible;
        _bgPvStateText!.Text = f.PvState switch
        {
            "loading" => $"Loading the original from {h.SourceName}…",
            "error" => $"The original couldn't be loaded: {f.PvError}.\nRetry, go back, or open the source page and use Paste image link or Choose image file.",
            _ => warn ?? "",
        };
        // ready without a warning: only the picture and the bar; a warning stays readable at the top instead of the centre
        _bgPvStateBox.VerticalAlignment = ready ? VerticalAlignment.Top : VerticalAlignment.Center;
        _bgPvStateBox.Margin = ready ? new Thickness(0, 40, 0, 0) : new Thickness(0);
        bool showPicture = !f.WithUi;
        _bgPvBarBox!.MaxWidth = Math.Max(900, TvRoot.ActualWidth / Math.Max(0.1, TvScale.ScaleX) - 48); // v1.54 wraps instead of running off the screen
        _bgPvBarBox!.Margin = new Thickness(0, 0, 0, 28); // v1.53 one toolbar: the launcher's footer is hidden while the preview is open
        _bgPvShade!.Visibility = showPicture ? Visibility.Visible : Visibility.Collapsed;
        _bgPvImg!.Visibility = showPicture ? Visibility.Visible : Visibility.Collapsed;
        _bgPvDim!.Visibility = showPicture && !f.CropMode ? Visibility.Visible : Visibility.Collapsed;
        SyncBgTurnChrome(f, ready); // v1.61.1
        SyncV83Preview(f); // v1.83 the reference chrome (result bar, counter, framing footer)
    }

    /// <summary>Show with interface: the real Library page (the title selected) with this wallpaper as the scene, same Fill framing.</summary>
    private void SetBgPreviewUi(BgFind f, bool on)
    {
        if (f.PvState != "ready" && on) return;
        f.WithUi = on;
        Log.Info($"Find a background: preview {(on ? "with" : "without")} the interface");
        if (on) ShowBgSceneBehind(f);
        UpdateBgPreviewChrome(f);
        PadNavigator.SetFocus(_bgPvUi!);
        QueueTvHints();
    }

    private void ShowBgSceneBehind(BgFind f)
    {
        if (!GamesActive || GameVms.Contains(f.Vm)) _vm.Selected = f.Vm;
        // v1.53 toggling Show / Hide interface again on the same picture keeps the scene as drawn: redrawing it cross-faded two
        // copies of the same wallpaper (both half transparent for 300 ms), so every toggle flashed darker
        var key = $"{f.Vm.Id}|{f.PreviewFile}|{f.Framing}|{_tvArtVersion}";
        if (key == _bgSceneKey && (TvArtA.Opacity > 0.99 || TvArtB.Opacity > 0.99)) { Log.Info("Find a background: scene already shows this picture (not redrawn)"); return; }
        _heroKey = null;
        UpdateTvArt();
        _bgSceneKey = $"{f.Vm.Id}|{f.PreviewFile}|{f.Framing}|{_tvArtVersion}";
    }
    private string? _bgSceneKey;

    /// <summary>The Details page the picker came from is kept (state, focus) but hidden while the preview is open.</summary>
    private void HideDetailsForBgPreview(BgFind f)
    {
        if (f.HidDetails) return;
        if (!GamesActive && TvDetailsOpen)
        {
            TvDetails.Visibility = Visibility.Hidden; TvDetailsBackdrop.Visibility = Visibility.Hidden; f.HidDetails = true;
            // the page under Details (hidden while Details is open) is the "interface" the wallpaper is judged with
            _bgPvUnhidden = TvDetailsUnderlay(_tvPage).Where(u => u.Visibility == Visibility.Hidden).ToList();
            foreach (var u in _bgPvUnhidden) u.Visibility = Visibility.Visible;
        }
        else if (GamesActive && GsDetailsOpen) { _gdRoot!.Visibility = Visibility.Hidden; f.HidDetails = true; }
    }

    private void RestoreDetailsAfterBgPreview(BgFind f, bool refresh)
    {
        if (!f.HidDetails) return;
        f.HidDetails = false;
        foreach (var u in _bgPvUnhidden) if (u.Visibility == Visibility.Visible) u.Visibility = Visibility.Hidden;
        _bgPvUnhidden.Clear();
        if (!GamesActive && TvDetails.Visibility == Visibility.Hidden)
        {
            TvDetails.Visibility = Visibility.Visible; TvDetailsBackdrop.Visibility = Visibility.Visible;
            if (refresh) { _vm.Selected = f.Vm; OpenTvDetails(f.Vm, "cover", "background applied"); }
        }
        else if (GamesActive && _gdRoot is { Visibility: Visibility.Hidden })
        {
            _gdRoot.Visibility = Visibility.Visible;
            if (refresh) { _gdBackFor = null; ShowGdBackdrop(); }
        }
    }

    private void ClearBgPreviewFile(BgFind f)
    {
        BgPreview.TryRemove(f.Vm.Id, out _);
        BgPreviewFraming.TryRemove(f.Vm.Id, out _);
        if (f.PreviewFile is { } pf && !_myArtPinned.Contains(pf)) TryDelete(pf); // v1.83.1 a save still copying it deletes it when done
        f.PreviewFile = null;
    }

    /// <summary>Back / B / Esc: the saved wallpaper stays; back where the candidate was chosen (results, web panel or the sheet).</summary>
    private void EndBgPreview(BgFind f, string how, bool resume)
    {
        if (_bgFind != f || _bgPv is null) return;
        bool fromFile = f.Previewing?.Source == BgSource.File; // v1.61.1 Back returns to the row the picture came from
        f.PvVersion++;
        f.PvCts?.Cancel();
        ClearBgPreviewFile(f);
        f.Previewing = null; f.PvState = ""; f.WithUi = false;
        f.FramingBefore = null; f.Framing = ArtFraming.Default; _pad.LeftStickCaptured = false; // v1.52 unsaved framing is discarded
        _bgPvImg!.Source = null;
        _bgPv.Visibility = Visibility.Collapsed;
        RestoreDetailsAfterBgPreview(f, refresh: false);
        _heroKey = null; UpdateTvArt();
        Log.Info($"Find a background: preview ended ({how}); background unchanged");
        if (!resume) { CloseBgFind(f); return; }
        switch (f.ReturnTo)
        {
            case "rotation": CloseBgFind(f); f.Back(); break; // v1.52 back to the set picture's menu
            case "web": ShowBgWebAgain(f); break;
            case "sheet": RenderBgImport(f, fromFile ? "file" : "paste"); break;
            default: ResumeBgResults(f); break;
        }
    }

    private void CloseBgFind(BgFind f)
    {
        f.Cts?.Cancel(); f.PvCts?.Cancel();
        _bgFind = null;
        if (_bgRoot is not null) _bgRoot.Visibility = Visibility.Collapsed;
        CloseBgWeb();
        if (f.Anchor.IsVisible) PadNavigator.SetFocus(f.Anchor); else EnsureTvFocus();
    }

    /// <summary>Apply: the verified file becomes the custom background of the title that opened the picker, shown at once.</summary>
    private void ApplyBg(BgFind f)
    {
        if (f.PvState != "ready" || f.Previewing is not { } h || f.PreviewFile is not { } file || !File.Exists(file)) return;
        if (f.RotationEntry is not null) { SaveRotationFraming(f); return; } // v1.52
        if (!f.ApplyOverRotation && f.Want is null && Rot.SetOf(f.Vm.Id) is { } playing) { OpenApplyOverRotation(f, playing); return; } // v1.54 the set would hide it at once
        var e = f.Vm.Model;
        try
        {
            if (!string.IsNullOrEmpty(e.BackgroundFile)) S.Store.RemoveArt(e.Id, ArtKind.Background);
            // v1.53 a My Artwork picture is used where it is stored (the shared pool): no second copy of the same bytes
            e.BackgroundFile = f.FromMyArt is { } mi && S.Paths.ResolveArt(mi.File) is { } mp && File.Exists(mp) ? mi.File : S.Store.ImportArt(e.Id, file, ArtKind.Background);
            e.BackgroundFraming = f.Framing.IsDefault ? null : f.Framing.Normalize(); // v1.52 the framing chosen in the preview
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Find a background: apply failed", ex);
            _vm.SetStatus($"The background couldn't be saved: {ex.Message}", error: true);
            return;
        }
        var size = f.PvSize;
        BgPreview.TryRemove(e.Id, out _);
        BgPreviewFraming.TryRemove(e.Id, out _);
        f.FramingBefore = null; _pad.LeftStickCaptured = false;
        TryDelete(file);
        f.PreviewFile = null; f.Previewing = null; f.PvState = "";
        SaveBgSource(e.Id, h, size);
        f.Vm.Refresh();
        SaveLibrary();
        Log.Info($"Find a background: '{f.Vm}' ({f.Vm.Id}) background set from {h.Source} {h.Id} ({(size is { } s ? $"{s.W}x{s.H}" : h.Dimensions)}) → {e.BackgroundFile}, framing {(e.BackgroundFraming is { } bf ? DescribeBgFraming(bf) : "default")}; cover, screenshots and other artwork unchanged");
        _vm.SetStatus($"Background set from {h.SourceName}{(size is { } s2 ? $" ({s2.W}×{s2.H})" : "")}.");
        _bgPv!.Visibility = Visibility.Collapsed;
        _bgPvImg!.Source = null;
        f.Cts?.Cancel();
        _bgFind = null;
        if (_bgRoot is not null) _bgRoot.Visibility = Visibility.Collapsed;
        CloseBgWeb();
        _heroKey = null;
        RestoreDetailsAfterBgPreview(f, refresh: true);
        UpdateTvArt();
        if (f.BackAfterApply) { f.Back(); return; } // v1.59 from the screenshot viewer: back on the same screenshot
        if (_artCtx is { } ac && ac.Id == f.Vm.Id) { _artCtx = null; Log.Info("Find a background: applied from the source picker; back to the Game menu"); ac.Exit(); return; } // v1.83 back to the opener
        if (f.Anchor.IsVisible) PadNavigator.SetFocus(f.Anchor); else EnsureTvFocus();
    }

    private void OpenBgSourcePage(BgHit h)
    {
        var url = h.PageUrl is { Length: > 0 } p ? p : h.OriginalUrl;
        if (url.StartsWith("data:", StringComparison.Ordinal)) return;
        OpenExternal(url, "source page");
    }

    /// <summary>A web page in the default browser (http/https only; never in a test run).</summary>
    private static void OpenExternal(string url, string what)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return;
        Log.Info($"Find a background: opening the {what} in the browser ({u.Host})");
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_NO_LAUNCH") == "1") { Log.Info("Debug: page not opened (VNLIBRARY_DEBUG_NO_LAUNCH)"); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Warn(ex.Message); }
    }

    /// <summary>Controller and keyboard on the preview: B = back, Left/Right over the bar, A = the focused button, Y = interface on/off.</summary>
    private bool HandleBgPreviewPad(NavCommand cmd)
    {
        if (!BgPreviewOpen || _bgFind is not { } f) return false;
        if (cmd == NavCommand.Back && f.Edit is not null && !f.FramingMode && !f.WithUi) { CancelEditBackground(f, "B while loading"); QueueTvHints(); return true; }
        if (V83PreviewPad(f, cmd)) { QueueTvHints(); return true; } // v1.83 the reference controls (Crop keeps the ones below)
        if (HandleBgFramingPad(f, cmd)) return true; // v1.52
        switch (cmd)
        {
            case NavCommand.Back: EndBgPreview(f, "B", resume: true); break;
            case NavCommand.Details: if (f.PvState == "ready") SetBgPreviewUi(f, !f.WithUi); break;
            case NavCommand.PrevTab: if (!f.Poster) TurnBg(f, -90, "LB"); break; // v1.61.1
            case NavCommand.NextTab: if (!f.Poster) TurnBg(f, 90, "RB"); break;
            case NavCommand.Accept: if (PadNavigator.FocusOf(this) is Button b && _bgPvBar!.IsAncestorOf(b)) PadNavigator.Activate(b); else PadNavigator.SetFocus(_bgPvBack!); break;
            case NavCommand.Left or NavCommand.Right:
                if (PadNavigator.FocusOf(this) is not FrameworkElement cur || !_bgPvBar!.IsAncestorOf(cur)) PadNavigator.SetFocus(_bgPvBack!);
                else if (WrapLineStep(PadNavigator.Collect(_bgPvBar, null), cur, cmd == NavCommand.Right ? 1 : -1) is { } next) PadNavigator.SetFocus(next); // v1.55 within the rendered line
                break;
            case NavCommand.Up or NavCommand.Down: // v1.55 the bar wraps onto two lines: Up / Down move between the rendered lines
                if (PadNavigator.FocusOf(this) is not FrameworkElement at || !_bgPvBar!.IsAncestorOf(at)) { PadNavigator.SetFocus(_bgPvBack!); break; }
                var row = PadNavigator.Collect(_bgPvBar, null);
                if (WrapLineMove(row, at, cmd == NavCommand.Up ? -1 : 1) is { } other) { PadNavigator.SetFocus(other); Log.Info($"Find a background: preview bar {cmd} → {PadNavigator.DescribeFocus(this)}"); }
                break;
        }
        QueueTvHints();
        return true;
    }

    // ---------- the import fallback: a pasted link or a local file, into the same preview ----------

    private void PasteBgLink(BgFind f)
    {
        var clip = ClipboardSink.GetText(S.Paths.Root);
        if (BackgroundSearchRules.ImageLink(clip) is { } direct)
        {
            Log.Info("Find a background: image link pasted from the clipboard");
            StartBgPreview(f, LinkHit(direct), "sheet");
            return;
        }
        AskName("Paste image link", "", "Preview", t =>
        {
            if (BackgroundSearchRules.ImageLink(t) is { } link) StartBgPreview(f, LinkHit(link), "sheet");
            else { _vm.SetStatus("That isn't a web link to an image (https://…).", error: true); RenderBgImport(f, "paste"); }
        }, () => RenderBgImport(f, "paste"), maxLength: 4000, freeText: true, note: "Right-click the image in a browser → Copy image address, then paste it here.");
    }

    private static BgHit LinkHit(string url) =>
        new(BgSource.Link, Math.Abs(url.GetHashCode()).ToString(), url, url, url.StartsWith("data:", StringComparison.Ordinal) ? "" : url, 0, 0, url.StartsWith("data:", StringComparison.Ordinal) ? null : url);

    internal static string? DebugPickImage;

    private void ChooseBgFile(BgFind f)
    {
        string? file;
        if (DebugPickImage is { Length: > 0 } dbg) { file = dbg == "cancel" ? null : dbg; DebugPickImage = null; Log.Info($"Debug: image file picker → {file ?? "cancelled"}"); }
        else if (DebugHooks) { Log.Info("Debug: image file picker cancelled (no real dialog in a test window)"); file = null; }
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = $"Choose a background for {f.Vm.Title}", Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.jxr|All files|*.*", CheckFileExists = true };
            file = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (file is null) { RenderBgImport(f, "file"); return; }
        StartBgPreview(f, new BgHit(BgSource.File, Sanitize(Path.GetFileNameWithoutExtension(file)), file, file, "", 0, 0, null), "sheet");
    }
}

/// <summary>
/// v1.52 Adjust framing on the full-screen background preview (the v1.51 page and its compact bar are kept). Fill keeps the proportions
/// and can be moved within the picture and enlarged up to 3× (v1.55: moving never zooms; an axis with no extra picture stays put). Fit whole image keeps the full composition; uncovered space gets the soft edge fill (blurred extension
/// of the neighbouring edge, soft seam, sharp undimmed art). Mouse: drag, wheel zooms. Pad: D-pad / left stick move, LB / RB zoom,
/// Y Fill ⇄ Fit, X reset to centre, A Done, B Cancel. Keyboard: arrows move, + / − zoom, F Fill/Fit, R reset, Enter Done, Esc Cancel.
/// The same framing is used by the plain preview, Show with interface and, after Apply, the Library scene and Details (saved as the
/// title's BackgroundFraming); Back or Cancel discards edits.
/// </summary>
public partial class MainWindow
{
    private Panel? _bgPvButtons; private StackPanel? _bgPvFrameButtons;
    private Button? _bgPvFrame, _bgPvFrameFill, _bgPvFrameFit, _bgPvFrameDone, _bgPvFrameExtend;
    private bool _bgPvFrameHooked;

    private void BuildBgFramingBar(Func<string, string, string, Action, bool, Button> btn)
    {
        _bgPvFrame = btn("Adjust framing", "bgpvframe", "", () => { if (_bgFind is { } f) EnterBgFraming(f); }, false);
        _bgPvFrameFill = btn("Fill", "bgpvfill", "", () => { if (_bgFind is { } f) SetBgFit(f, ArtFit.Fill, "Fill button"); }, false);
        _bgPvFrameFit = btn("Fit whole image", "bgpvfit", "", () => { if (_bgFind is { } f) SetBgFit(f, ArtFit.Fit, "Fit button"); }, false);
        _bgPvFrameExtend = btn("Soft extend", "bgpvextend", "", () => { if (_bgFind is { } f) SetBgFit(f, ArtFit.Extend, "Soft extend button"); }, false); // v1.53
        var zoomOut = btn("Zoom out", "bgpvzoomout", "", () => { if (_bgFind is { } f) ZoomBgFraming(f, 1 / ProfileFraming.ZoomStep, "button"); }, false);
        var zoomIn = btn("Zoom in", "bgpvzoomin", "", () => { if (_bgFind is { } f) ZoomBgFraming(f, ProfileFraming.ZoomStep, "button"); }, false);
        var reset = btn("Reset", "bgpvreset", "", () => { if (_bgFind is { } f) ResetBgFraming(f, "button"); }, false);
        _bgPvFrameDone = btn("Done", "bgpvframedone", "", () => { if (_bgFind is { } f) EndBgFraming(f, keep: true, "Done"); }, true);
        var cancel = btn("Cancel", "bgpvframecancel", MenuGlyphs.Back, () => { if (_bgFind is { } f) EndBgFraming(f, keep: false, "Cancel"); }, false);
        var crop = btn("Crop", "bgpvcrop", "", () => { if (_bgFind is { } f) EnterBgCrop(f, "Crop button"); }, false); // v1.58
        _bgPvFrameButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Children = { _bgPvFrameFill, _bgPvFrameFit, _bgPvFrameExtend, zoomOut, zoomIn, crop, reset, _bgPvFrameDone, cancel } };
        BuildBgCropBar(btn);
        if (_bgPvFrameHooked) return;
        _bgPvFrameHooked = true;
        _pad.LeftStickMoved += (x, y, dt) =>
        {
            if (_bgFind is not { FramingMode: true } f || !BgPreviewOpen) return;
            if (f.WithUi) return; // v1.83 Try with the interface: the draft stays as it is
            if (f.CropMode) { StickBgCrop(f, x, y, dt); return; } // v1.58 the stick moves the selected crop edge
            double k = 0.65 * dt / Math.Sqrt(f.Framing.Zoom); // a full push moves 65 % of the screen per second
            PanBgFraming(f, x * k, y * k, "LS", quiet: true);
        };
        _bgPv!.PreviewMouseWheel += (_, e) =>
        {
            if (_bgFind is not { FramingMode: true } f) return;
            e.Handled = true;
            ZoomBgFraming(f, e.Delta > 0 ? ProfileFraming.ZoomStep : 1 / ProfileFraming.ZoomStep, "wheel");
        };
        // a mouse drag changes the picture's framing itself (FramedImage): keep the pending framing in step
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(FramedImage.FramingProperty, typeof(FramedImage)).AddValueChanged(_bgPvImg!, (_, _) =>
        {
            if (_bgFind is not { FramingMode: true } f || f.CropMode || _bgPvImg!.Framing is not { } fr || fr == f.Framing) return; // v1.58 Crop shows the whole picture (not the framing)
            f.Framing = fr.Normalize();
            PublishBgFraming(f, "drag");
        });
    }

    private (double W, double H) BgFrameSize() => _bgPvImg is { ActualWidth: > 0, ActualHeight: > 0 } i ? (i.ActualWidth, i.ActualHeight) : (TvRoot.ActualWidth, TvRoot.ActualHeight);
    private (double W, double H)? BgImageSize() => _bgPvImg?.Drawn is { Width: > 0, Height: > 0 } s ? (s.Width, s.Height) : null; // v1.58 the cropped picture (framing works on what is kept)

    private void EnterBgFraming(BgFind f)
    {
        if (f.PvState != "ready" || f.FramingMode) return;
        f.FramingBefore = f.Framing;
        if (f.WithUi) { f.WithUi = false; } // framing is judged on the plain picture; Show with interface comes back after Done
        _pad.LeftStickCaptured = true;
        Log.Info($"Find a background: Adjust framing ({DescribeBgFraming(f.Framing)})");
        UpdateBgPreviewChrome(f);
        PadNavigator.SetFocus(_bgPvFrameDone!);
        QueueTvHints();
    }

    private void EndBgFraming(BgFind f, bool keep, string how)
    {
        if (!f.FramingMode) return;
        if (!keep) f.Framing = f.FramingBefore!;
        f.FramingBefore = null;
        _pad.LeftStickCaptured = false;
        PublishBgFraming(f, keep ? "kept" : "cancelled");
        Log.Info($"Find a background: framing {(keep ? "kept" : "cancelled")} ({how}): {DescribeBgFraming(f.Framing)}");
        UpdateBgPreviewChrome(f);
        PadNavigator.SetFocus(_bgPvFrame!);
        QueueTvHints();
    }

    private static string DescribeBgFraming(ArtFraming fr) =>
        (fr.Fit == ArtFit.Fit ? "Fit whole image" : FormattableString.Invariant($"{(fr.Fit == ArtFit.Extend ? "Soft extend" : "Fill")} {fr.Zoom * 100:0}% at {fr.FocusX:0.###},{fr.FocusY:0.###}"))
        + (fr.HasCrop ? " · cropped" : "") + (ArtFraming.CleanRotate(fr.Rotate) is var rt and not 0 ? $" · turned {rt}°" : ""); // v1.58 // v1.61.2 the turn

    /// <summary>The pending framing goes to the picture and, for Show with interface, to the scene (nothing is saved before Apply).</summary>
    private void PublishBgFraming(BgFind f, string why)
    {
        if (_bgPvImg is not null && _bgPvImg.Framing != f.Framing) _bgPvImg.Framing = f.Framing;
        BgPreviewFraming[f.Vm.Id] = f.Framing;
        if (f.FramingMode && _bgPvInfo is not null) _bgPvInfo.Text = BgFramingInfo(f);
        if (f.WithUi) { _heroKey = null; UpdateTvArt(); }
        bool exposed = BgImageSize() is { } img && BgFrameSize() is var (fw, fh) && ArtFramingMath.Layout(img.W, img.H, fw, fh, f.Framing) is var r
            && (r.X > 0.5 || r.Y > 0.5 || r.X + r.Width < fw - 0.5 || r.Y + r.Height < fh - 0.5);
        if (why is not ("LS" or "drag")) Log.Info($"Find a background: framing → {DescribeBgFraming(f.Framing)} ({why}){(exposed ? ", soft edges fill the uncovered space" : "")}");
    }

    private string BgFramingInfo(BgFind f)
    {
        var fr = f.Framing;
        string what = fr.Fit == ArtFit.Fit ? "Fit whole image · soft edges fill the rest" : fr.Fit == ArtFit.Extend ? FormattableString.Invariant($"Soft extend · {fr.Zoom * 100:0} % · move past the edge; the open side is a soft continuation")
            : FormattableString.Invariant($"Fill · {fr.Zoom * 100:0} %");
        string move = fr.Fit == ArtFit.Fit ? "" : _tvPadPrompts ? "Left stick moves · " : "Drag or arrows move · ";
        return $"{what}{(fr.HasCrop ? " · cropped" : "")} · {move}{(_tvPadPrompts ? "D-pad chooses a button · LB / RB zoom · Y Fill / Fit / Soft extend · X reset · A press · B Cancel" : "wheel or + / − zoom · F Fill / Fit / Soft extend · R reset · Enter Done · Esc Cancel")}";
    }

    /// <summary>Moves the view by shares of the screen (+x shows more of the right side). v1.55: movement only pans — an axis the chosen
    /// fit leaves no room on keeps its position and zoom (v1.52–v1.54 enlarged Fill by 12 % on the first push, so Up at Fill 100 %
    /// jumped to 112 %). Fit doesn't move; Soft extend moves within its own bounds.</summary>
    private void PanBgFraming(BgFind f, double dx, double dy, string how, bool quiet = false)
    {
        if (BgImageSize() is not { } img) return;
        var (fw, fh) = BgFrameSize();
        var fr = f.Framing;
        if (fr.Fit == ArtFit.Fit)
        {
            if (!quiet && _bgPvInfo is not null) _bgPvInfo.Text = "Fit whole image shows the whole picture, so it doesn't move · Y: Fill or Soft extend to move it";
            if (!quiet) Log.Info($"Find a background: {how} ignored in Fit whole image (nothing to move)");
            return;
        }
        var next = ProfileFraming.Pan(fr, img.W, img.H, fw, fh, dx, dy);
        if (!quiet && next == fr)
        {
            var r = ArtFramingMath.Layout(img.W, img.H, fw, fh, fr);
            bool noRoom = (Math.Abs(dx) > 1e-9 && r.Width <= fw + 0.5) || (Math.Abs(dy) > 1e-9 && r.Height <= fh + 0.5);
            Log.Info($"Find a background: {how} at the edge{(noRoom ? $" (no extra picture {(Math.Abs(dy) > 1e-9 ? "above or below" : "at the sides")} in {DescribeBgFraming(fr)})" : "")}; position and zoom kept");
            if (noRoom && _bgPvInfo is not null) _bgPvInfo.Text = $"No more picture {(Math.Abs(dy) > 1e-9 ? "above or below" : "at the sides")} · RB zooms in · Y Soft extend moves past the edge";
            return;
        }
        f.Framing = next;
        PublishBgFraming(f, quiet ? "LS" : how);
        if (PeTrace && quiet) Log.Info(FormattableString.Invariant($"Find a background: trace LS d=({dx:0.#####},{dy:0.#####}) → {DescribeBgFraming(next)}"));
    }

    private void ZoomBgFraming(BgFind f, double factor, string how)
    {
        if (BgImageSize() is not { } img) return;
        var (fw, fh) = BgFrameSize();
        f.Framing = ProfileFraming.Zoom(f.Framing, factor, img.W, img.H, fw, fh);
        PublishBgFraming(f, $"zoom {how}");
        UpdateBgFramingButtons(f);
    }

    private void SetBgFit(BgFind f, ArtFit fit, string how)
    {
        if (BgImageSize() is not { } img || f.Framing.Fit == fit) return;
        var (fw, fh) = BgFrameSize();
        f.Framing = ProfileFraming.SetFit(f.Framing, fit, img.W, img.H, fw, fh); // v1.53 three fits
        PublishBgFraming(f, how);
        Log.Info($"Find a background: framing → {DescribeBgFraming(f.Framing)} ({how})");
        UpdateBgFramingButtons(f);
    }

    private void ResetBgFraming(BgFind f, string how)
    {
        f.Framing = ArtFraming.Default;
        PublishBgFraming(f, $"reset ({how})");
        UpdateBgFramingButtons(f);
    }

    private void UpdateBgFramingButtons(BgFind f)
    {
        if (_bgPvFrameFill is null) return;
        _bgPvFrameFill.Tag = f.Framing.Fit == ArtFit.Fill ? "bgpvfill-on" : "bgpvfill";
        _bgPvFrameFill.FontWeight = f.Framing.Fit == ArtFit.Fill ? FontWeights.SemiBold : FontWeights.Normal;
        _bgPvFrameFit!.FontWeight = f.Framing.Fit == ArtFit.Fit ? FontWeights.SemiBold : FontWeights.Normal;
        _bgPvFrameExtend!.FontWeight = f.Framing.Fit == ArtFit.Extend ? FontWeights.SemiBold : FontWeights.Normal; // v1.53
        AutomationProperties.SetItemStatus(_bgPvFrameExtend, f.Framing.Fit == ArtFit.Extend ? "selected" : "");
        AutomationProperties.SetItemStatus(_bgPvFrameFill, f.Framing.Fit == ArtFit.Fill ? "selected" : "");
        AutomationProperties.SetItemStatus(_bgPvFrameFit, f.Framing.Fit == ArtFit.Fit ? "selected" : "");
    }

    /// <summary>The pad while framing: D-pad moves the picture, LB / RB zoom, Y Fill ⇄ Fit, X resets, A keeps, B cancels.</summary>
    private bool HandleBgFramingPad(BgFind f, NavCommand cmd)
    {
        if (!f.FramingMode) return false;
        if (f.CropMode) return HandleBgCropPad(f, cmd); // v1.58
        const double step = ProfileFraming.Nudge * 2;
        switch (cmd)
        {
            // v1.58 controller: the D-pad moves between the framing buttons (the left stick pans the picture); keyboard arrows still pan
            case NavCommand.Left or NavCommand.Right when _tvPadPrompts: StepBarFocus(_bgPvFrameButtons!, cmd == NavCommand.Right ? 1 : -1, "framing"); break;
            case NavCommand.Up or NavCommand.Down when _tvPadPrompts: break;
            case NavCommand.Left: PanBgFraming(f, -step, 0, "arrow"); break;
            case NavCommand.Right: PanBgFraming(f, step, 0, "arrow"); break;
            case NavCommand.Up: PanBgFraming(f, 0, -step, "arrow"); break;
            case NavCommand.Down: PanBgFraming(f, 0, step, "arrow"); break;
            case NavCommand.PrevTab: ZoomBgFraming(f, 1 / ProfileFraming.ZoomStep, "LB"); break;
            case NavCommand.NextTab: ZoomBgFraming(f, ProfileFraming.ZoomStep, "RB"); break;
            case NavCommand.Details: SetBgFit(f, ProfileFraming.NextFit(f.Framing.Fit), "Y"); break;
            case NavCommand.Menu: ResetBgFraming(f, "X"); break;
            case NavCommand.Accept:
                if (PadNavigator.FocusOf(this) is Button b && _bgPvFrameButtons!.IsAncestorOf(b) && !ReferenceEquals(b, _bgPvFrameDone)) PadNavigator.Activate(b);
                else EndBgFraming(f, keep: true, "A");
                break;
            case NavCommand.Back: EndBgFraming(f, keep: false, "B"); break;
        }
        QueueTvHints();
        return true;
    }

    /// <summary>Keyboard extras while framing (arrows, Enter and Esc arrive as pad commands).</summary>
    private bool HandleBgFramingKey(System.Windows.Input.Key key)
    {
        if (V83PreviewKey(key)) return true; // v1.83
        if (_bgFind is not { FramingMode: true } f || !BgPreviewOpen) return false;
        switch (key)
        {
            case System.Windows.Input.Key.OemPlus or System.Windows.Input.Key.Add: ZoomBgFraming(f, ProfileFraming.ZoomStep, "+"); return true;
            case System.Windows.Input.Key.OemMinus or System.Windows.Input.Key.Subtract: ZoomBgFraming(f, 1 / ProfileFraming.ZoomStep, "−"); return true;
            case System.Windows.Input.Key.F: SetBgFit(f, ProfileFraming.NextFit(f.Framing.Fit), "F"); return true;
            case System.Windows.Input.Key.R: ResetBgFraming(f, "R"); return true;
        }
        return false;
    }
}
