using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.34 Discover browse (reference: _work\v1.34\refs\discover-browse.png). The selected suggestion fills the screen with one of its
/// own permitted VNDB screenshots (<c>TvDiscoverHero</c>, a layer of its own: the passive backdrop under it keeps the Artwork / Theme
/// / fixed-image setting and is what shows while a picture loads or when a title has none). Its title, a few VNDB tags, a short
/// synopsis, Save to Want to read and Info sit lower left; the dots and chevrons under them change the screenshot ("Screenshot 2 /
/// 6", separate from the rail's "12 / 30"); the compact Suggestions rail at the bottom changes the title.
/// Controller: Left / Right in the rail change the title; Up goes to the screenshot selector (Left / Right change the frame, Down
/// back to the rail), Up again to Save / Info, Up again to Refine, Shuffle and Next. Info, Y and I open Details on this title and
/// screenshot. Every picture belongs to the title and frame it was asked for (versions): a late image is dropped, never shown on
/// another title. One VNDB request per result set fetches every suggestion's synopsis and screenshots (the rail's wide art).
/// </summary>
public partial class MainWindow
{
    // ---------- Compact title cards (Discover rail, Details title rail) ----------

    /// <summary>
    /// v1.35 a compact upright poster card: the title's actual cover from the shared cover resolver and cache (the content filter
    /// applied; a saved title's own poster when the user set one), whole (Uniform) over a soft, enlarged copy of itself, so
    /// any cover shape keeps its proportions. No permitted cover: the title placeholder. v1.34 showed a gameplay screenshot here,
    /// which could be a configuration screen or a text box. A dark layer over the picture (never the card's opacity) softens the
    /// neighbours; the current card keeps an accent outline.
    /// </summary>
    private FrameworkElement BuildRailCard(Views.DiscoverRow r, string tag, double w, double h, double gap)
    {
        var face = new Grid { Background = DiscoverFaceBrush };
        face.Children.Add(new TextBlock
        {
            Text = r.Title, FontSize = 17, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10), MaxHeight = h - 40, Foreground = (Brush)FindResource("T_FFEADFD9"),
        });
        // the note ("Cover hidden (content filter)") sits under the pictures: it shows only while there is no picture at all
        if (!r.HasCover && r.CoverNote.Length > 0)
            face.Children.Add(new TextBlock { Text = r.CoverNote, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 6, 8), Foreground = (Brush)FindResource("MutedBrush") });
        // v1.50 the gaps around art of another shape are a blurred continuation of the picture itself (full strength, centred), and the
        // picture's edges fade into it, so no flat bars; art close to the tile's shape fills it with a modest centred crop
        var soft = new Image { Stretch = Stretch.UniformToFill, Opacity = 0.92, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(soft, BitmapScalingMode.Linear);
        var cover = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);
        face.ClipToBounds = true;
        void Blend() => RailBlend(cover, w, h);
        cover.SourceUpdated += (_, _) => Blend();
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image)).AddValueChanged(cover, (_, _) => Blend());
        if (RailCustomCover(r) is { } own) { cover.Source = own; soft.Source = TinyCover.Of(own); }
        else
        {
            cover.SetBinding(Image.SourceProperty, new Binding(nameof(Views.DiscoverRow.Cover)) { Source = r });
            soft.SetBinding(Image.SourceProperty, new Binding(nameof(Views.DiscoverRow.Cover)) { Source = r, Converter = TinyCover.Converter });
        }
        face.Children.Add(soft);
        face.Children.Add(cover);
        face.Children.Add(new Border { Tag = "dim", Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false });
        var badgeText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        face.Children.Add(new Border
        {
            Tag = "badge", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6), Padding = new Thickness(7, 2, 8, 3),
            CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x12, 0x0D, 0x0F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1), Child = badgeText, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        });
        var b = new Button { Style = (Style)FindResource("TvRailCard"), Width = w, Height = h, Tag = tag, DataContext = r, Content = face };
        AutomationProperties.SetName(b, tag == "dposter" ? r.AccessibleName : r.Title);
        var title = new TextBlock
        {
            Text = r.Title, FontSize = 18, Margin = new Thickness(-gap / 2 + 3, 10, -gap / 2 + 3, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
            Foreground = (Brush)FindResource("T_FFEADFD9"), IsHitTestVisible = false, ToolTip = r.Title,
        };
        // the label may use most of the gap on each side (one line, trimmed; 6 px stay between labels)
        return new StackPanel { Width = w, Margin = new Thickness(0, 0, gap, 0), Children = { b, title } };
    }

    /// <summary>
    /// v1.50 a rail / Series tile's picture: close to the tile's shape (≤ 12 % would be cut) it fills the tile, centred; otherwise it is
    /// shown whole and its edges toward the gaps fade into the blurred continuation under it.
    /// </summary>
    private static void RailBlend(Image cover, double w, double h)
    {
        if (cover.Source is not BitmapSource bmp || bmp.PixelWidth <= 0 || bmp.PixelHeight <= 0) { cover.OpacityMask = null; return; }
        double a = (double)bmp.PixelWidth / bmp.PixelHeight, t = w / h;
        double lost = a > t ? 1 - t / a : 1 - a / t;
        if (lost <= 0.12) { cover.Stretch = Stretch.UniformToFill; cover.OpacityMask = null; return; }
        cover.Stretch = Stretch.Uniform;
        const double f = 0.07;
        var stops = new GradientStopCollection { new(Color.FromArgb(0, 0, 0, 0), 0), new(Colors.Black, f), new(Colors.Black, 1 - f), new(Color.FromArgb(0, 0, 0, 0), 1) };
        var mask = a < t ? new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 0)) : new LinearGradientBrush(stops, new Point(0, 0), new Point(0, 1));
        mask.Freeze();
        cover.OpacityMask = mask;
    }

    /// <summary>v1.35 a Discover suggestion that is saved with the user's own poster shows that poster (Want to read rows already do).</summary>
    private static ImageSource? RailCustomCover(Views.DiscoverRow r) =>
        Wishlist.Get(r.Result.Vn.Id) is { PosterArt: not null } saved ? Wishlist.Cover(saved, 300) : null;

    /// <summary>The current card: its accent outline, a clear picture and an accent title; the others darker (over the picture only).</summary>
    private void MarkRailCards(Panel rail, int selected)
    {
        for (int i = 0; i < rail.Children.Count; i++)
        {
            if (rail.Children[i] is not StackPanel { Children: [Button b, TextBlock title, ..] }) continue;
            bool on = i == selected;
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            b.BeginAnimation(OpacityProperty, null); b.Opacity = 1;
            b.RenderTransform = Transform.Identity;
            if (b.Content is Grid face && face.Children.OfType<Border>().FirstOrDefault(x => x.Tag is "dim") is { } dim) { dim.BeginAnimation(OpacityProperty, null); dim.Opacity = on ? 0 : 0.26; }
            if (on) title.SetResourceReference(TextBlock.ForegroundProperty, "AccentHoverBrush"); else title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            title.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    // ---------- One VNDB request per result set: synopsis, screenshots (the rail's wide art and the preview) ----------

    private static async Task<List<VndbVn>> FetchDdVns(List<string> ids)
    {
        if (DebugEnv("VNLIBRARY_DEBUG_DD_FAIL") == "1") { await Task.Delay(300); throw new VndbException(VndbErrorKind.Offline, "VNDB couldn't be reached (simulated for testing)"); }
        if (int.TryParse(DebugEnv("VNLIBRARY_DEBUG_DD_DELAY"), out int ms) && ms > 0) await Task.Delay(ms);
        return await App.Services.Vndb.GetVnsAsync(ids);
    }

    /// <summary>Verification only (debug-window launches): an environment variable, else null.</summary>
    private static string? DebugEnv(string name) => Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_WINDOW") is { Length: > 0 } ? Environment.GetEnvironmentVariable(name) : null;

    /// <summary>Every suggestion not known yet in one request; each title's own task in the shared cache (a failure is retried per title).</summary>
    private void PrefetchDiscoverMedia(IReadOnlyList<Views.DiscoverRow> rows)
    {
        var need = rows.Select(r => r.Result.Vn.Id).Where(id => !_ddVn.TryGetValue(id, out var t) || t.IsFaulted).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (need.Count > 0)
        {
            var batch = FetchDdVns(need);
            foreach (var id in need)
            {
                string want = id;
                _ddVn[id] = batch.ContinueWith(t => t.Result.FirstOrDefault(v => string.Equals(v.Id, want, StringComparison.OrdinalIgnoreCase)), TaskScheduler.Default);
            }
            batch.ContinueWith(t => Log.Info(t.IsCompletedSuccessfully ? $"TV Discover: details of {t.Result.Count} of {need.Count} suggestion(s) in one request" : $"TV Discover: details request failed ({t.Exception?.GetBaseException().Message}); titles are retried one by one when shown"),
                TaskScheduler.Default);
        }
    }

    /// <summary>
    /// v1.35 the cards show posters now; instead, the first preview frame of the titles beside the selection is downloaded ahead
    /// (file only, nothing decoded or shown), so moving along the rail rarely waits for the network.
    /// </summary>
    private void WarmDiscoverNeighbours()
    {
        if (_dSeq.Count == 0) return;
        var cache = S.Screenshots;
        foreach (int k in new[] { _dFocus + 1, _dFocus - 1, _dFocus + 2 })
        {
            if (k < 0 || k >= _dSeq.Count || _dSeq[k] >= _dPool.Count) continue;
            if (!_ddVn.TryGetValue(_dPool[_dSeq[k]].Result.Vn.Id, out var task) || !task.IsCompletedSuccessfully || task.Result is not { } vn) continue;
            var shots = ScreenshotPicker.Gallery(vn.Screenshots);
            if ((ScreenshotPicker.HeroCandidate(vn.Screenshots) ?? shots.FirstOrDefault()) is { } pick && cache.TryGet(pick.Url) is null) _ = cache.GetAsync(pick.Url);
        }
    }

    // ---------- The preview: the selected suggestion ----------

    private string? _dpId;
    private List<VndbImage> _dpShots = [];
    private int _dpIndex = -1, _dpVer, _dpFrameVer;
    private bool _dpHooked;
    /// <summary>Each title's screenshot while Discover is open (the browse preview and Details' VNDB gallery share it).</summary>
    private readonly Dictionary<string, int> _dpPos = new(StringComparer.OrdinalIgnoreCase);

    private void HookDiscoverPreview()
    {
        if (_dpHooked) return;
        _dpHooked = true;
        TvDiscoverPage.IsVisibleChanged += (_, _) =>
        {
            TvDiscoverHero.Visibility = TvDiscoverPage.IsVisible ? Visibility.Visible : Visibility.Collapsed;
            if (TvDiscoverPage.IsVisible) Dispatcher.BeginInvoke(() => ShowDiscoverPreview(), DispatcherPriority.Loaded);
        };
        TvDiscoverHero.Visibility = TvDiscoverPage.IsVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The selection changed (or may have): the new title's text at once, its pictures as they come; the same title: its save state.</summary>
    private void ShowDiscoverPreview(bool force = false)
    {
        HookDiscoverPreview();
        var r = _tv && _dPool.Count > 0 ? DiscoverArtRow : null;
        string? id = r?.Result.Vn.Id;
        if (!force && id is not null && id == _dpId) { UpdateTvDiscoverSave(); return; }
        int v = ++_dpVer;
        _dpFrameVer++;
        _dpId = id;
        _dpShots = []; _dpIndex = -1;
        if (V8PreviewOn) { V8ShowPreview(r, id, v); V9SyncBg("selection", keepWhileLoading: true); return; } // v1.78 one pass when VNDB's answer is in memory; the frame keeps its size
        // Nothing of the previous title stays: its picture goes at once (the passive backdrop shows until this one's arrives).
        TvDiscoverHeroArt.BeginAnimation(OpacityProperty, null); TvDiscoverHeroArt.Opacity = 0; TvDiscoverHeroImg.Source = null;
        UpdateDiscoverPager();
        if (r is null) { TvDiscoverInfo.Visibility = Visibility.Collapsed; UpdateTvDiscoverSave(); return; }
        TvDiscoverInfo.Visibility = Visibility.Visible;
        TvDiscoverTitle.Text = r.Title;
        TvDiscoverTags.Text = DiscoverTagLine(r.Result.Vn.Tags.Where(t => t.Spoiler == 0 && !t.Lie && t.Category == "cont").OrderByDescending(t => t.Rating).Select(t => t.Name), "");
        ShowDiscoverReason(r); // v1.61
        TvDiscoverSyn.Text = "";
        TvDiscoverSyn.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(TvDiscoverInfo, $"Selected suggestion: {r.Title}");
        UpdateTvDiscoverSave();
        if (_ddVn.TryGetValue(id!, out var task) && !task.IsFaulted) { AttachDiscoverPreview(task, v, r); return; }
        // Not fetched with the set (or that failed): ask for this title alone once the selection rests (fast browsing sends nothing).
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(280), DispatcherPriority.Background, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            if (v != _dpVer) return;
            if (!_ddVn.TryGetValue(id!, out var t2) || t2.IsFaulted) _ddVn[id!] = t2 = FetchDdVn(id!);
            AttachDiscoverPreview(t2, v, r);
        }, Dispatcher);
        timer.Start();
    }

    private static string DiscoverTagLine(IEnumerable<string> names, string fallback)
    {
        var top = names.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList(); // v1.61 two (the reason line says why)
        return top.Count > 0 ? string.Join("  ·  ", top) : fallback;
    }

    private void AttachDiscoverPreview(Task<VndbVn?> task, int v, Views.DiscoverRow r)
    {
        string id = r.Result.Vn.Id;
        task.ContinueWith(t =>
        {
            if (v != _dpVer) return; // another title is selected now: this answer is dropped
            var vn = t.IsCompletedSuccessfully ? t.Result : null;
            if (vn is null)
            {
                TvDiscoverSyn.Text = t.IsFaulted ? "VNDB can't be reached right now: no synopsis or screenshots. Save and Details still work." : "";
                TvDiscoverSyn.Visibility = TvDiscoverSyn.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (t.IsFaulted) _ddVn.Remove(id); // asked again on the next visit
                Log.Info($"TV Discover preview: {id} {(t.IsFaulted ? "details failed" : "no details")} → backdrop only");
                return;
            }
            if (V8PreviewOn) { V8FillFromVn(vn, r, "arrived"); return; } // v1.78
            var tags = vn.Tags.Where(x => x.Spoiler == 0 && !x.Lie && x.Category == "cont").OrderByDescending(x => x.Rating).Select(x => x.Name);
            TvDiscoverTags.Text = DiscoverTagLine(tags, TvDiscoverTags.Text);
            string syn = Core.Vndb.VndbText.Clean(vn.Description);
            int para = syn.IndexOf("\n", StringComparison.Ordinal);
            TvDiscoverSyn.Text = para > 0 ? syn[..para].Trim() : syn;
            TvDiscoverSyn.Visibility = TvDiscoverSyn.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _dpShots = ScreenshotPicker.Gallery(vn.Screenshots);
            WarmDiscoverNeighbours();
            if (_dpShots.Count == 0)
            {
                UpdateDiscoverPager();
                Log.Info($"TV Discover preview: {id} has no permitted screenshot ({vn.Screenshots.Count} on VNDB) → backdrop only");
                return;
            }
            int start = _dpPos.TryGetValue(id, out int p) ? p : Math.Max(0, ScreenshotPicker.HeroCandidate(vn.Screenshots) is { } h ? _dpShots.FindIndex(s => s.Url == h.Url) : 0);
            ShowDiscoverFrame(start, "initial");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Frame <paramref name="i"/> of this title (the dots follow at once; the picture when it has loaded, for this title and frame only).</summary>
    private void ShowDiscoverFrame(int i, string how)
    {
        if (_dpShots.Count == 0 || _dpId is not { } id) return;
        i = Math.Clamp(i, 0, _dpShots.Count - 1);
        bool changed = i != _dpIndex;
        _dpIndex = i;
        _dpPos[id] = i;
        int fv = ++_dpFrameVer;
        UpdateDiscoverPager();
        var shot = _dpShots[i];
        var cache = S.Screenshots;
        if (V8PreviewOn && V8ShowCachedFrame(id, i, shot, how)) { V9SyncBg("screenshot (kept)"); if (changed && how != "initial") Cue(UiCue.Navigate, "screenshot"); return; } // v1.78 a visited picture at once
        // v1.35 the full-size VNDB picture (never its thumbnail), decoded at most at the screen's width and never above its own
        double dpi = VisualTreeHelperDpi();
        double screenW = Math.Max(1, TvDiscoverHero.ActualWidth > 0 ? TvDiscoverHero.ActualWidth * dpi : TvRoot.ActualWidth * dpi);
        double screenH = Math.Max(1, TvDiscoverHero.ActualHeight > 0 ? TvDiscoverHero.ActualHeight * dpi : TvRoot.ActualHeight * dpi);
        bool v8 = V8PreviewOn;
        int decode = v8 ? V8DecodeWidth() : (int)Math.Min(3840, Math.Max(1280, screenW)); // v1.78 about the drawn size (kept in memory)
        int delay = int.TryParse(DebugEnv("VNLIBRARY_DEBUG_SHOT_DELAY"), out int d) ? d : 0;
        Task.Run(async () =>
        {
            if (delay > 0) await Task.Delay(delay);
            var path = cache.TryGet(shot.Url) ?? await cache.GetAsync(shot.Url);
            if (fv != System.Threading.Volatile.Read(ref _dpFrameVer)) return default((BitmapSource Big, BitmapSource? Soft)?); // v1.78 left already: no decode
            if (path is null || Art.LoadUpTo(path, decode) is not { } big) return default((BitmapSource Big, BitmapSource? Soft)?);
            if (v8) return (big, null);
            // a low-resolution picture gets its own soft copy for the backdrop layer behind it
            bool limited = HeroLayout.Limited(big.PixelWidth, big.PixelHeight, screenW, screenH);
            return (big, limited ? Art.LoadSoft(path, 240, 5) : null);
        }).ContinueWith(t =>
        {
            if (fv != _dpFrameVer || id != _dpId) { Log.Info($"TV Discover preview: {id} frame {i + 1} arrived late (now {_dpId} frame {_dpIndex + 1}); dropped"); return; }
            if (!t.IsCompletedSuccessfully || t.Result is not ({ } bmp, var softCopy))
            {
                Log.Info($"TV Discover preview: {id} frame {i + 1} couldn't load ({(t.IsFaulted ? t.Exception?.GetBaseException().Message : "offline or missing")}); {(TvDiscoverHeroImg.Source is null ? "backdrop shows" : "previous frame kept")}");
                return;
            }
            string how2 = PlaceDiscoverHero(bmp, softCopy);
            if (v8 && V8PreviewOn)
            {
                V8ShowLoadedFrame(bmp, shot, decode); // v1.78 kept for the next visit; fades in only over an empty frame
                V9SyncBg("screenshot loaded"); // v1.79
                Log.Info($"TV Discover preview: {id} frame {i + 1} / {_dpShots.Count} shown ({how}; decoded {bmp.PixelWidth}x{bmp.PixelHeight} for the redesigned hero; {how2})");
                return;
            }
            TvDiscoverHeroImg.Source = bmp;
            if (!Animate || DebugNoFx("art")) { TvDiscoverHeroArt.BeginAnimation(OpacityProperty, null); TvDiscoverHeroArt.Opacity = 1; }
            else if (TvDiscoverHeroArt.Opacity < 1) TvDiscoverHeroArt.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(220)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            Log.Info($"TV Discover preview: {id} frame {i + 1} / {_dpShots.Count} shown ({how}; full picture {shot.Width}x{shot.Height} on VNDB, decoded {bmp.PixelWidth}x{bmp.PixelHeight}; {how2})");
        }, TaskScheduler.FromCurrentSynchronizationContext());
        if (changed && how != "initial") Cue(UiCue.Navigate, "screenshot");
    }

    /// <summary>
    /// v1.35 fill the screen, or (a picture that would be enlarged more than <see cref="HeroLayout.MaxEnlargement"/>×) show it at that
    /// size, its edges fading into its own soft copy, which fills the screen behind it as a separate layer (v1.36 placed by
    /// <see cref="PlaceBoundedHero"/>: lower and inset from the right).
    /// </summary>
    private string PlaceDiscoverHero(BitmapSource bmp, BitmapSource? soft)
    {
        if (MtLay && _mtResApplied) return MtPlaceHero(bmp); // v1.69 muted TEST: framed on the right, whole
        double dpi = VisualTreeHelperDpi();
        double w = TvDiscoverHero.ActualWidth * dpi, h = TvDiscoverHero.ActualHeight * dpi;
        var img = TvDiscoverHeroImg;
        if (soft is null || w <= 0 || h <= 0)
        {
            ResetHeroPlacement(); // v1.36 a full-size picture keeps the full-screen presentation
            img.Stretch = Stretch.UniformToFill; img.Width = img.Height = double.NaN;
            img.HorizontalAlignment = HorizontalAlignment.Stretch; img.VerticalAlignment = VerticalAlignment.Stretch;
            img.OpacityMask = null; TvDiscoverHeroFeather.OpacityMask = null;
            TvDiscoverHeroSoft.Source = null; TvDiscoverHeroSoft.Visibility = Visibility.Collapsed;
            double fill = Math.Max(w / Math.Max(1, bmp.PixelWidth), h / Math.Max(1, bmp.PixelHeight));
            return $"fills {w:0}x{h:0} (enlarged {fill:0.00}x)";
        }
        return PlaceBoundedHero(bmp, soft); // v1.36 lower and inset from the right, clear of the header, the text and the selector
    }

    private void StepDiscoverFrame(int dir, string how)
    {
        if (_dpShots.Count < 2) return;
        int to = _dpIndex + dir;
        if (to < 0 || to >= _dpShots.Count) return; // the ends stay put
        ShowDiscoverFrame(to, how);
    }

    /// <summary>The dots, chevrons and "Screenshot 2 / 6": hidden when this title has fewer than two permitted screenshots.</summary>
    private void UpdateDiscoverPager()
    {
        int n = _dpShots.Count;
        bool show = n >= 2;
        if (!show && ReferenceEquals(PadNavigator.FocusOf(this), TvDiscoverShotSel)) Dispatcher.BeginInvoke(() => { if (_dSeq.Count > 0) FocusTvDiscoverPoster(_dFocus); }, DispatcherPriority.Loaded);
        TvDiscoverPager.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        if (TvDiscoverDots.Children.Count != n)
        {
            TvDiscoverDots.Children.Clear();
            for (int k = 0; k < n; k++)
            {
                int at = k;
                var dot = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0) };
                var b = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, Content = new Border { Background = Brushes.Transparent, Padding = new Thickness(6, 8, 6, 8), Child = dot } };
                AutomationProperties.SetName(b, $"Screenshot {k + 1} of {n}");
                b.Click += (_, _) => ShowDiscoverFrame(at, "dot click");
                TvDiscoverDots.Children.Add(b);
            }
        }
        for (int k = 0; k < TvDiscoverDots.Children.Count; k++)
        {
            if (TvDiscoverDots.Children[k] is not Button { Content: Border { Child: Border dot } }) continue;
            bool on = k == _dpIndex;
            dot.Width = dot.Height = on ? 26 : 15;
            dot.CornerRadius = new CornerRadius(on ? 13 : 7.5);
            if (on) { dot.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); dot.BorderBrush = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)); dot.BorderThickness = new Thickness(3); }
            else { dot.Background = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)); dot.BorderThickness = new Thickness(0); }
        }
        TvDiscoverShotPrev.Opacity = _dpIndex > 0 ? 1 : 0.3;
        TvDiscoverShotNext.Opacity = _dpIndex < n - 1 ? 1 : 0.3;
        TvDiscoverShotCount.Text = show && _dpIndex >= 0 ? $"Screenshot {_dpIndex + 1} / {n}" : "";
        AutomationProperties.SetName(TvDiscoverShotSel, show ? $"Screenshot {_dpIndex + 1} of {n}. Left and Right change it" : "Screenshot selector");
        V8SyncShotPill(); // v1.78
    }

    private void TvDiscoverShotPrev_Click(object sender, RoutedEventArgs e) { e.Handled = true; StepDiscoverFrame(-1, "chevron click"); }
    private void TvDiscoverShotNext_Click(object sender, RoutedEventArgs e) { e.Handled = true; StepDiscoverFrame(1, "chevron click"); }
    private void TvDiscoverShotSel_Click(object sender, RoutedEventArgs e) { if (DiscoverArtRow is { } r) OpenTvDiscoverDetails(r, "screenshot selector"); }
    private void TvDiscoverInfo_Click(object sender, RoutedEventArgs e) { if (DiscoverArtRow is { } r) OpenTvDiscoverDetails(r, "Info"); }

    private void TvDiscoverSave_Click(object sender, RoutedEventArgs e)
    {
        if (MtDiscoverSaveClick()) return; // v1.69 muted TEST: Want to read → Add to Library → In Library
        if (_discover is not { } d || DiscoverArtRow is not { } r) return;
        d.ToggleSave(r);
        bool saved = Wishlist.Contains(r.Result.Vn.Id);
        Cue(saved ? UiCue.Confirm : UiCue.Back, "Discover save");
        Log.Info($"TV Discover: {(saved ? "saved" : "removed")} {r.Result.Vn.Id} '{r.Title}' (preview button)");
        RefreshTvDiscoverBadges();
        UpdateWishlistCount();
        // Hide titles in Want to read (applied): the saved title leaves the rail; the next one is selected and Save keeps focus.
        if (saved && ApplyDiscoverHidden(r, "saved from the preview"))
            Dispatcher.BeginInvoke(() => { if (TvDiscoverSave.IsVisible) PadNavigator.SetFocus(TvDiscoverSave); QueueTvHints(); }, DispatcherPriority.Loaded);
        QueueTvHints();
    }

    /// <summary>Save to Want to read / Saved: both labels laid out (one width), the accent only while it can still be saved.</summary>
    private void UpdateTvDiscoverSave()
    {
        var r = DiscoverArtRow;
        bool saved = r is not null && Wishlist.Contains(r.Result.Vn.Id);
        if (!MtUpdateDiscoverSave()) { // v1.69 muted TEST has its own three states
        TvDiscoverSaveOff.Visibility = saved ? Visibility.Hidden : Visibility.Visible;
        TvDiscoverSaveOn.Visibility = saved ? Visibility.Visible : Visibility.Hidden;
        var style = (Style)FindResource(saved ? "TvButton" : "TvAccentButton");
        if (!ReferenceEquals(TvDiscoverSave.Style, style)) TvDiscoverSave.Style = style;
        AutomationProperties.SetName(TvDiscoverSave, r is null ? "Save to Want to read" : saved ? $"{r.Title} is saved in Want to read. Press to remove it" : $"Save {r.Title} to Want to read");
        AutomationProperties.SetHelpText(TvDiscoverSave, saved ? "Remove from Want to read" : "Save to Want to read");
        } // v1.69
        TvDiscoverYGlyph.Content = _tvPadPrompts ? PadGlyph("Y", 0.8) : new Border
        {
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)), Padding = new Thickness(9, 1, 9, 2),
            Child = new TextBlock { Text = "I", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
    }

    /// <summary>Back on browse from Details: the preview shows the screenshot Details showed last (same title only).</summary>
    private void SyncDiscoverPreviewFrame(string how)
    {
        if (_dpId is { } id && _dpShots.Count > 0 && _dpPos.TryGetValue(id, out int p) && p != _dpIndex) ShowDiscoverFrame(p, how);
    }

    // ---------- The saved "Start from" ----------

    /// <summary>A search succeeded: its source is the saved choice (No starting game included), so Refine shows it next time.</summary>
    private void SaveDiscoverSource()
    {
        if (_discover?.Applied is not { } a) return;
        string? saved = _discover.SavedSourceOf(a.State);
        if (saved is null || saved == S.Settings.DiscoverSource) return;
        S.Settings.DiscoverSource = saved;
        S.SaveSettings();
        Log.Info($"Discover: start from saved → {saved}");
    }

    // ---------- Input and hints ----------

    /// <summary>
    /// v1.34 the browse screen's controller rules (Refine, Shuffle, Next and Retry at the top, then Save and Info, then the screenshot
    /// selector, then the rail). Returns false for controls it doesn't own.
    /// </summary>
    private bool HandleTvDiscoverBrowse(FrameworkElement f, NavCommand cmd)
    {
        string tag = f.Tag as string ?? "";
        var actions = new FrameworkElement[] { TvDiscoverSave, TvDiscoverInfoButton }.Where(b => b.IsVisible).ToList();
        bool pager = TvDiscoverPager.Visibility == Visibility.Visible && _dpShots.Count >= 2;
        if (cmd == NavCommand.Details && DiscoverArtRow is { } yr && tag != "dposter") { OpenTvDiscoverDetails(yr, "Y"); return true; }
        if (tag == "dshots")
        {
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right: StepDiscoverFrame(cmd == NavCommand.Right ? 1 : -1, cmd.ToString()); break;
                case NavCommand.Up: if (actions.Count > 0) PadNavigator.SetFocus(actions[0]); break;
                case NavCommand.Down or NavCommand.Back: FocusTvDiscoverPoster(_dFocus); break;
                case NavCommand.Accept: if (DiscoverArtRow is { } r) OpenTvDiscoverDetails(r, "A on the screenshot selector"); break;
            }
            QueueTvHints();
            return true;
        }
        if (actions.Contains(f))
        {
            int k = actions.IndexOf(f);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: PadNavigator.SetFocus(actions[k - 1]); break;
                case NavCommand.Right when k < actions.Count - 1: PadNavigator.SetFocus(actions[k + 1]); break;
                case NavCommand.Up: PadNavigator.SetFocus(TvDiscoverRefine); break;
                case NavCommand.Down: if (pager) PadNavigator.SetFocus(TvDiscoverShotSel); else FocusTvDiscoverPoster(_dFocus); break;
                case NavCommand.Back: FocusTvDiscoverPoster(_dFocus); break;
                case NavCommand.Accept: PadNavigator.Activate(f); break;
            }
            QueueTvHints();
            return true;
        }
        if (tag == "dposter" && cmd == NavCommand.Up)
        {
            if (pager) PadNavigator.SetFocus(TvDiscoverShotSel);
            else if (actions.Count > 0) PadNavigator.SetFocus(actions[0]);
            else PadNavigator.SetFocus(TvDiscoverRefine);
            QueueTvHints();
            return true;
        }
        return false;
    }

    /// <summary>The footer on the browse screen: what each button does on the focused control.</summary>
    private IEnumerable<(string Pad, string Key, string Text, Action Run)> TvDiscoverBrowseHints(FrameworkElement? f)
    {
        string tag = f?.Tag as string ?? "";
        UpdateTvDiscoverSave(); // the Y / I prompt beside Info follows the input in use
        switch (tag)
        {
            case "dposter":
                yield return ("A", "Enter", "Actions", () => HandleTvPad(NavCommand.Accept));
                if (_dPool.Count > 1) yield return ("", "←/→", "Browse", () => { });
                break;
            case "dshots":
                yield return ("", "←/→", "Screenshots", () => { });
                yield return ("A", "Enter", "Details", () => HandleTvPad(NavCommand.Accept));
                break;
            default:
                string a = tag switch
                {
                    "dsave" => AutomationProperties.GetHelpText(TvDiscoverSave), "dinfo" => "Details", "dshuffle" => "Shuffle", "dnext" => "Next suggestions",
                    "dfind" => "Find suggestions", "drefine" => "Refine", "dretry" => "Retry", _ => f is TextBox ? "Type (on-screen keyboard)" : "Select",
                };
                yield return ("A", "Enter", a, () => HandleTvPad(NavCommand.Accept));
                break;
        }
        if (DiscoverArtRow is not null && tag is not ("dinfo" or "dshots")) yield return ("Y", "I", "Details", () => HandleTvPad(NavCommand.Details));
        if (_tvPadPrompts && tag != "dshots" && _dpShots.Count >= 2 && TvDiscoverPager.Visibility == Visibility.Visible) yield return ("LS", "", "Screenshots", () => { }); // v1.35
    }
}
