using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.53 My Artwork: a per-title gallery of kept pictures (VN Library and Game Shelf alike). Pictures come from the background
/// preview (Save to My Artwork: kept, not applied, no rotation) or from the title's current background (Save current background:
/// the exact file in use, or the rotation picture on screen, with its recorded source link). From the gallery a picture opens full
/// screen, becomes the background (the usual preview, framing and Apply), joins a wallpaper set, or becomes the poster (the poster
/// editor: the real card frame, pan, zoom, reset). Files live once in the shared picture pool; see <see cref="MyArtworkStore"/>.
/// </summary>
public partial class MainWindow
{
    private MyArtworkStore? _myArt;
    private MyArtworkStore MyArt => _myArt ??= new MyArtworkStore(S.Paths.Root);
    private static string ArtOwner(EntryViewModel vm) => MyArtworkStore.OwnerOf(vm.Id);
    private int MyArtCount(EntryViewModel vm) => MyArt.For(ArtOwner(vm)).Count;

    /// <summary>Keeps a picture in the title's gallery (one pool copy for identical bytes). Returns the item, or null when it failed.</summary>
    private MyArtworkItem? SaveToMyArtwork(EntryViewModel vm, string file, int w, int h, string? source, string? page, string how)
    {
        try
        {
            var rel = S.Rotations.Store(file);
            if ((w <= 0 || h <= 0) && Art.PixelSize(file) is { } px) (w, h) = (px.Width, px.Height);
            return AddPoolToMyArtwork(vm, rel, w, h, source, page, how);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _vm.SetStatus($"The picture couldn't be kept: {ex.Message}", error: true);
            Log.Warn($"My Artwork: '{vm.Title}' not saved ({ex.Message})");
            return null;
        }
    }

    /// <summary>v1.83.1 a picture already in the pool (art\rotations) kept in My Artwork; an existing item for the same file is reused (no duplicate).</summary>
    private MyArtworkItem AddPoolToMyArtwork(EntryViewModel vm, string rel, int w, int h, string? source, string? page, string how)
    {
        var (item, existed) = MyArt.Add(ArtOwner(vm), rel, w, h, source, page is { Length: > 0 } && !page.StartsWith("data:", StringComparison.Ordinal) ? page : null);
        if (!existed) MyArt.Save();
        _vm.SetStatus(existed ? $"Already in My Artwork for {vm.Title} ({item.SizeText})." : $"Saved to My Artwork for {vm.Title} ({item.SizeText}). Nothing was applied.");
        Log.Info($"My Artwork: '{vm.Title}' {(existed ? "already has" : "kept")} {rel} {item.SizeText} from {source ?? "?"} ({how}); {MyArtCount(vm)} item(s)");
        return item;
    }

    /// <summary>The background on screen for a title now: a wallpaper set's current picture, else the custom background, with what is known of its source.</summary>
    private (string Path, string What, string? Source, string? Page, int W, int H)? CurrentBackgroundOf(EntryViewModel vm)
    {
        if (RotationShown.TryGetValue(vm.Id, out var rot) && File.Exists(rot.Path) && S.Rotations.SetOf(vm.Id) is { } set)
        {
            var cur = S.Rotations.Doc.Current.TryGetValue(vm.Id, out var cid) ? set.Entries.FirstOrDefault(e => e.Id == cid) : null;
            int at = cur is null ? 0 : set.Entries.IndexOf(cur) + 1;
            return (rot.Path, $"picture {at} of {set.Entries.Count} in “{set.Name}” (on screen now)", cur?.Source, cur?.Page, cur?.Width ?? 0, cur?.Height ?? 0);
        }
        if (S.Paths.ResolveArt(vm.Model.BackgroundFile) is { } bg && File.Exists(bg))
        {
            string? source = null, page = null; int w = 0, h = 0;
            try
            {
                var p = Path.Combine(S.Paths.Root, "background-sources.json");
                if (File.Exists(p) && JsonNode.Parse(File.ReadAllText(p))?[vm.Id.ToString()] is JsonObject rec)
                {
                    source = rec["source"]?.ToString(); page = rec["page"]?.ToString();
                    w = rec["width"]?.GetValue<int>() ?? 0; h = rec["height"]?.GetValue<int>() ?? 0;
                }
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { Log.Warn($"My Artwork: background source record unreadable ({ex.Message})"); }
            return (bg, "the background in use", source ?? "current background", page, w, h);
        }
        return null;
    }

    private void SaveCurrentBackgroundToMyArtwork(EntryViewModel vm, Action then)
    {
        if (CurrentBackgroundOf(vm) is not { } cb) { _vm.SetStatus($"{vm.Title} has no custom background or wallpaper set picture to keep."); then(); return; }
        var item = SaveToMyArtwork(vm, cb.Path, cb.W, cb.H, cb.Source, cb.Page, $"current background: {cb.What}");
        if (item is not null) _vm.SetStatus($"{_vm.Status} Kept: {cb.What}.");
        then();
    }

    // ---------- the gallery ----------

    /// <summary>My Artwork for one title: what's kept, newest first, plus Save current background. A picture opens its actions.</summary>
    private void OpenMyArtwork(EntryViewModel vm, FrameworkElement anchor, Action back, string? focusKey = null)
    {
        void Again(string? k) => OpenMyArtwork(vm, anchor, back, k);
        var items = MyArt.For(ArtOwner(vm));
        var rows = new List<SheetRow>();
        var cb = CurrentBackgroundOf(vm);
        rows.Add(new(null, false, "Save current background", false, "Save current background to My Artwork", () => SaveCurrentBackgroundToMyArtwork(vm, () => Again("savecur")))
            { Glyph = MenuGlyphs.Save, Key = "savecur", Enabled = cb is not null, Note = cb is { } c ? $"Keeps {c.What}{(c.Source is { } s ? $" · {s}" : "")}" : "No custom background now" });
        if (items.Count == 0)
            rows.Add(new(null, false, "Nothing kept yet", false, "Nothing kept yet", () => { }) { Heading = true });
        foreach (var it in items)
        {
            var item = it;
            var path = S.Paths.ResolveArt(item.File);
            bool ok = path is not null && File.Exists(path);
            string used = MyArtUses(vm, item);
            rows.Add(new SheetRow(null, false, $"{item.SizeText}{(item.Width > 0 && item.Height > item.Width ? " · portrait" : "")}", false, $"My Artwork picture {item.SizeText} from {item.Source}", () => OpenMyArtworkItem(vm, item, anchor, () => Again("i" + item.Id.ToString("N"))))
            {
                Key = "i" + item.Id.ToString("N"), Opens = true, Sub = $"{item.Source ?? "kept"} · {item.AddedUtc.ToLocalTime():d MMM yyyy}{(used.Length > 0 ? " · " + used : "")}", Note = ok ? null : "Missing",
                ThumbShape = item.Height > item.Width ? SheetThumb.Poster : SheetThumb.Wide, Thumb = ok ? () => Task.FromResult<string?>(path) : null,
            });
        }
        OpenTvSheet("My Artwork", $"{vm.Title} · {items.Count} kept", rows, anchor, "my artwork", focusKey: focusKey, onCancel: back,
            width: Math.Clamp(TvLayoutWidth() - 240, 640, 1000), hintColumn: true);
        Log.Info($"My Artwork: '{vm.Title}' opened, {items.Count} item(s)");
    }

    /// <summary>What else uses the same stored file ("background", "poster", "in 2 sets").</summary>
    private string MyArtUses(EntryViewModel vm, MyArtworkItem item)
    {
        var parts = new List<string>();
        static bool Same(string? a, string b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (Same(vm.Model.BackgroundFile, item.File)) parts.Add("background");
        if (Same(vm.Model.CoverFile, item.File)) parts.Add("poster");
        int sets = S.Rotations.Doc.Sets.Count(s => s.Entries.Any(e => Same(e.File, item.File)));
        if (sets > 0) parts.Add(sets == 1 ? "in a wallpaper set" : $"in {sets} wallpaper sets");
        return string.Join(", ", parts);
    }

    private void OpenMyArtworkItem(EntryViewModel vm, MyArtworkItem item, FrameworkElement anchor, Action back)
    {
        var path = S.Paths.ResolveArt(item.File);
        bool ok = path is not null && File.Exists(path);
        var rows = new List<SheetRow>
        {
            // v1.58 the whole picture at its own brightness in the full-screen viewer (no dim, no crop); Apply / Show with interface stay previews
            new(null, false, "Open original", false, "Open original", () => OpenArtViewer(vm.Id, vm.Title, [new ViewerItem(null, null, path!, item.Source ?? "My Artwork", MyArtTurn(vm.Id, item.File))], 0,
                _ => OpenMyArtworkItem(vm, item, anchor, back), _ => { Log.Info($"My Artwork: original of {item.File} closed"); OpenMyArtworkItem(vm, item, anchor, back); }))
                { Glyph = MenuGlyphs.Open, Key = "open", Enabled = ok, Note = "The whole picture, full screen" },
            new(null, false, "Apply as background…", false, "Apply as background", () => PreviewMyArtwork(vm, item, path!, back, then: null)) { Glyph = MenuGlyphs.Picture, Key = "apply", Enabled = ok, Primary = true, Note = "Preview and frame it, then Apply" },
            new(null, false, "Add to rotation…", false, "Add to rotation", () => PreviewMyArtwork(vm, item, path!, back, then: f => OpenAddToRotation(f, null))) { Glyph = "", Key = "rotate", Enabled = ok, Note = "Into a wallpaper set (same stored file)" },
            new(null, false, "Use as poster…", false, "Use as poster", () => OpenPosterEditor(vm, item.File, item.Source, back)) { Glyph = "", Key = "poster", Enabled = ok, Note = "Frame it inside the card, then Save" },
        };
        if (item.Page is { } page) rows.Add(new(null, false, "Open source page", false, "Open source page", () => WantOpenUrl(page, new Uri(page).Host)) { Glyph = MenuGlyphs.Open, Key = "page", Note = new Uri(page).Host });
        rows.Add(new(null, false, "Remove from My Artwork", false, "Remove from My Artwork", () =>
        {
            MyArt.Remove(item.Id); MyArt.Save();
            int freed = CollectArtPool();
            Log.Info($"My Artwork: '{vm.Title}' removed {item.File} ({(freed > 0 ? "file freed" : "file kept: still used elsewhere or by another item")})");
            _vm.SetStatus($"Removed from My Artwork.{(MyArtUses(vm, item) is { Length: > 0 } u ? $" The picture stays as the {u}." : "")}");
            back();
        }) { Glyph = MenuGlyphs.Remove, Key = "remove", Note = "Backgrounds, posters and sets using it keep it" });
        OpenTvSheet(item.SizeText, $"{vm.Title} · {item.Source ?? "kept"}", rows, anchor, "my artwork item", back: back, onCancel: back,
            width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true,
            preview: ok ? new Image { Height = 170, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 14), Source = Art.LoadTurned(path, 600, MyArtTurn(vm.Id, item.File)), HorizontalAlignment = HorizontalAlignment.Center } : null);
    }

    /// <summary>The shared pool keeps only files something uses: wallpaper sets, backgrounds, covers and My Artwork.</summary>
    private int CollectArtPool() =>
        S.Rotations.CollectGarbage(AllCards().SelectMany(v => new[] { v.Model.BackgroundFile, v.Model.CoverFile }).Concat(MyArt.Files));

    /// <summary>A gallery picture in the full-screen background preview (Apply makes it the background; Back returns to the gallery).</summary>
    private void PreviewMyArtwork(EntryViewModel vm, MyArtworkItem item, string path, Action back, Action<BgFind>? then)
    {
        var anchor = PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot;
        if (TvSheetOpen) CloseTvSheet("my artwork preview", null);
        var f = new BgFind { Vm = vm, Anchor = anchor, Back = () => Dispatcher.BeginInvoke(back, DispatcherPriority.Loaded), Vn = !GamesActive, Query = vm.Title, DefaultQuery = vm.Title, Sources = [BgSource.Wallhaven], FromMyArt = item, StartFraming = MyArtSavedFraming(vm.Id, item.File) }; // v1.62 starts as saved (turn included)
        _bgFind = f;
        if (then is not null) _bgAfterReady = () => then(f);
        var hit = new BgHit(BgSource.File, item.Id.ToString("N")[..12], path, path, item.Page ?? "", item.Width, item.Height, null);
        f.SavedHits[HitKey(hit)] = item; // v1.83.1 opened from My Artwork: this image is saved
        StartBgPreview(f, hit, "rotation");
    }

    // ---------- the preview's Save to My Artwork ----------

    private Button? _bgPvKeep;

    private void BuildBgKeepButton(Func<string, string, string, Action, bool, Button> btn) =>
        _bgPvKeep = btn("Save to My Artwork", "bgpvkeep", MenuGlyphs.Save, () => { if (_bgFind is { } f) KeepPreview(f); }, false);

    /// <summary>v1.83.1 a result's stable identity: the provider and its own image id; files and links by their original path / URL (a
    /// local result's id is only its index in the grid).</summary>
    private static string HitKey(BgHit h) => h.Source is BgSource.File or BgSource.Link ? $"url|{h.OriginalUrl}" : $"{h.Source}|{h.Id}";

    /// <summary>v1.83.1 the My Artwork item of this image, if it is saved: saved from this viewer, or already kept from the same source page.</summary>
    private MyArtworkItem? SavedItemFor(BgFind f, BgHit h)
    {
        var mine = MyArt.For(ArtOwner(f.Vm));
        if (f.SavedHits.TryGetValue(HitKey(h), out var it) && mine.Contains(it)) return it;
        if (h.PageUrl is { Length: > 0 } pg && !pg.StartsWith("data:", StringComparison.Ordinal))
            return mine.FirstOrDefault(i => string.Equals(i.Page, pg, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    private bool MyArtSaving(BgFind f) => f.Previewing is { } h && f.Saving.Contains(HitKey(h));

    /// <summary>The preview files a running save still reads (closing or browsing the viewer leaves them until the save ends).</summary>
    private readonly HashSet<string> _myArtPinned = new(StringComparer.OrdinalIgnoreCase);
    private static int DebugMyArtDelay => int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_MYART_DELAY_MS"), out var ms) ? ms : 0;
    private static int _debugMyArtFails = int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_MYART_FAIL"), out var n) ? n : 0;

    /// <summary>Y Save: the image being shown goes to My Artwork. v1.83.1 the copy runs off the UI thread and its result applies to THAT image
    /// only (the viewer may show another result by then); its state shows "In My Artwork" only after the save succeeded, a failure leaves Y
    /// Save for a retry, and Y again while it saves (or once saved) adds nothing.</summary>
    private void KeepPreview(BgFind f)
    {
        if (f.PvState != "ready" || f.PreviewFile is not { } file || f.Previewing is not { } h) return;
        string key = HitKey(h);
        if (SavedItemFor(f, h) is { } have) { f.FromMyArt = have; Log.Info($"My Artwork: {key} is already saved ({have.File}); Y ignored"); UpdateBgPreviewChrome(f); return; }
        if (!f.Saving.Add(key)) { Log.Info($"My Artwork: {key} is still being saved; Y ignored"); return; }
        _myArtPinned.Add(file);
        var vm = f.Vm; int w = f.PvSize?.W ?? 0, hh = f.PvSize?.H ?? 0;
        string source = h.Source == BgSource.File ? f.ShotSource ?? "local file" : h.SourceName; string page = h.PageUrl;
        int delay = DebugMyArtDelay; bool fail = _debugMyArtFails > 0 && _debugMyArtFails-- > 0;
        Log.Info($"My Artwork: saving {key} for '{vm.Title}'{(delay > 0 ? $" (debug delay {delay} ms)" : "")}{(fail ? " (debug failure)" : "")}");
        UpdateBgPreviewChrome(f);
        Task.Run(async () =>
        {
            if (delay > 0) await Task.Delay(delay);
            if (fail) throw new IOException("debug: the save failed");
            var rel = S.Rotations.Store(file);
            if ((w <= 0 || hh <= 0) && Art.PixelSize(file) is { } px) (w, hh) = (px.Width, px.Height);
            return rel;
        }).ContinueWith(t =>
        {
            f.Saving.Remove(key);
            _myArtPinned.Remove(file);
            if (!string.Equals(f.PreviewFile, file, StringComparison.OrdinalIgnoreCase)) TryDelete(file); // the viewer moved on: its temp copy can go now
            MyArtworkItem? item = null;
            if (t.IsCompletedSuccessfully) item = AddPoolToMyArtwork(vm, t.Result, w, hh, source, page, "background preview");
            else
            {
                var msg = t.Exception?.GetBaseException().Message ?? "cancelled";
                _vm.SetStatus($"The picture couldn't be kept: {msg}", error: true);
                if (_tv) ShowTvToast("Not saved", ok: false, sub: $"{msg} · Y tries again");
                Log.Warn($"My Artwork: '{vm.Title}' {key} not saved ({msg}); Y can try again");
            }
            if (item is not null) f.SavedHits[key] = item;
            bool current = _bgFind == f && f.Previewing is { } now && HitKey(now) == key;
            Log.Info($"My Artwork: save of {key} {(item is null ? "failed" : "done")}; {(current ? "the viewer shows it: state updated" : "the viewer shows another image: only this image's state changed")}");
            if (_bgFind == f && BgPreviewOpen && f.Previewing is { } cur) { f.FromMyArt = SavedItemFor(f, cur); UpdateBgPreviewChrome(f); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void UpdateBgKeepButton(BgFind f, bool ready)
    {
        if (_bgPvKeep is null) return;
        bool saving = MyArtSaving(f);
        _bgPvKeep.IsEnabled = ready && f.FromMyArt is null && !saving;
        _bgPvKeep.Visibility = f.RotationEntry is null ? Visibility.Visible : Visibility.Collapsed;
        SetBgButtonText(_bgPvKeep, saving ? "Saving…" : f.FromMyArt is null ? "Save to My Artwork" : "In My Artwork");
    }

    // ---------- the poster editor ----------

    private Grid? _pe;
    private FramedImage? _peImg;
    private TextBlock? _peInfo;
    private (EntryViewModel Vm, string File, string? Source, Action Back, (int W, int H) Size)? _peFor;
    /// <summary>v1.54 the poster belongs to a saved Want to read work (Wishlist.SetArt), not to a library card.</summary>
    private WantToReadItem? _peWant;
    private string? _peSourceUrl;
    private bool PosterEditOpen => _pe is { Visibility: Visibility.Visible };
    private const double PeW = 520, PeH = 780;

    private Button? _peFrame;
    private StackPanel? _peBar;
    private TextBlock? _peError;
    private Action? _peSaved;
    /// <summary>v1.55 the editor's framing: Fill (the crop: focus and zoom) or Fit (the whole picture; the Fill crop is kept in it, so
    /// switching back restores it). The picture shows the full image in Fill and <see cref="Art.LoadPosterFit"/>'s bitmap in Fit — the
    /// same bitmap the card shows after saving.</summary>
    private ArtFraming _peFr = ArtFraming.Default;
    private ImageSource? _peFull, _peFitBmp;
    private string? _pePath;
    private bool _peSyncing;
    /// <summary>v1.55 the rest of a D-pad step still to glide (shares of the card).</summary>
    private double _pePendX, _pePendY;
    private bool _peTweenOn;
    private Button? _peFillBtn, _peFitBtn;
    /// <summary>v1.55 one D-pad step: 4 % of the card (zoom-independent on screen), glided over about 150 ms.</summary>
    private const double PeStep = 0.04;
    /// <summary>v1.55 a full stick push moves 90 % of the card per second (less when zoomed in, so the picture moves at one pace).</summary>
    private const double PeStickSpeed = 0.9;
    private static readonly bool PeTrace = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_FRAMING_TRACE") == "1";

    /// <summary>
    /// v1.54 two focus places: the picture (D-pad and the left stick move it; A goes to the buttons) and the button row (Left / Right
    /// choose, A presses, Up goes back to the picture). LB / RB zoom, X resets, Y switches Fill / Fit and B cancels from either.
    /// v1.55: the pan works in shares of the card (v1.54 multiplied them by the card's width, so a light push or one D-pad press
    /// jumped to the picture's edge), the D-pad glides one small step, and Fill / Fit is a visible switch.
    /// </summary>
    private void EnsurePosterEditor()
    {
        if (_pe is not null) return;
        _pe = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0B, 0x08, 0x09)) };
        AutomationProperties.SetName(_pe, "Poster editor");
        _peImg = new FramedImage { ForceFit = ArtFit.Fill, MaxUpscale = 0, AllowPan = true, Width = PeW, Height = PeH };
        AutomationProperties.SetName(_peImg, "Poster frame");
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(FramedImage.FramingProperty, typeof(FramedImage)).AddValueChanged(_peImg, (_, _) =>
        {
            // a mouse drag moves the Fill crop itself: keep the editor's framing in step
            if (!PosterEditOpen || _peSyncing || _peFr.Fit == ArtFit.Fit || _peImg.Framing is not { } fr) return;
            _peFr = fr.Normalize() with { Fit = ArtFit.Fill };
            PeInfo();
        });
        var card = new Border { Width = PeW, Height = PeH, CornerRadius = new CornerRadius(16), ClipToBounds = true, Child = _peImg, BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)) };
        RoundClip.SetRadius(card, 16);
        // the picture is a focus place of its own (white ring when the controller moves it)
        _peFrame = new Button { Style = (Style)FindResource("TvShotFrame"), Content = card, Tag = "peframe", Focusable = true, Cursor = Cursors.SizeAll, HorizontalAlignment = HorizontalAlignment.Center }; // the ring hugs the 2:3 card
        AutomationProperties.SetName(_peFrame, "Poster picture: move it");
        _peFrame.PreviewMouseLeftButtonDown += (_, _) => PadNavigator.SetFocus(_peFrame); // a click (or drag) on the picture only moves it
        _peFrame.MouseWheel += (_, e) => { e.Handled = true; PeZoom(e.Delta > 0 ? ProfileFraming.ZoomStep : 1 / ProfileFraming.ZoomStep, "wheel"); };
        var title = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Text = "Poster", Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Center };
        _peInfo = new TextBlock { FontSize = 19, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xDF, 0xD9)), Margin = new Thickness(0, 0, 0, 18), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(_peInfo, "Poster editor info");
        _peError = new TextBlock { FontSize = 21, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80)), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 900, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_peError, "Poster editor error");
        Button B(string text, string tag, Action run, bool accent = false)
        {
            var b = new Button { Style = (Style)FindResource(accent ? "TvAccentButton" : "TvButton"), Tag = tag, Height = 56, FontSize = 20, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(8, 0, 8, 0), Content = text };
            AutomationProperties.SetName(b, text); b.Click += (_, _) => run(); return b;
        }
        _peFillBtn = B("Fill", "pefill", () => PeSetFit(ArtFit.Fill, "button"));
        _peFitBtn = B("Fit", "pefit", () => PeSetFit(ArtFit.Fit, "button"));
        _peFillBtn.Margin = new Thickness(8, 0, 0, 0); _peFitBtn.Margin = new Thickness(0, 0, 22, 0);
        _peBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0), Children =
        {
            _peFillBtn, _peFitBtn,
            B("Zoom out", "pezoomout", () => PeZoom(1 / ProfileFraming.ZoomStep, "button")), B("Zoom in", "pezoomin", () => PeZoom(ProfileFraming.ZoomStep, "button")),
            B("Reset", "pereset", () => PeReset("button")), B("Save poster", "pesave", () => SavePoster("button"), accent: true), B("Cancel", "pecancel", () => ClosePosterEditor("Cancel", saved: false)),
        } };
        var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, _peInfo, _peFrame, _peBar, _peError }, LayoutTransform = TvScale };
        _pe.Children.Add(col);
        Panel.SetZIndex(_pe, 905);
        Grid.SetRowSpan(_pe, 2);
        TvRoot.Children.Add(_pe);
        // the left stick moves the picture wherever focus is: analog, eased near the centre (PadNavigator), stops on release
        _pad.LeftStickMoved += (x, y, dt) =>
        {
            if (!PosterEditOpen || _peFr.Fit == ArtFit.Fit) return;
            double k = PeStickSpeed * dt / Math.Sqrt(_peFr.Zoom);
            PePan(x * k, y * k, "LS");
        };
    }

    private Button PeButton(string tag) => _peBar!.Children.OfType<Button>().First(b => b.Tag as string == tag);
    private bool PeOnFrame => ReferenceEquals(PadNavigator.FocusOf(this), _peFrame);

    /// <summary>The poster editor on a picture: the card's own 2:3 frame, Fill or Fit, pan (drag, D-pad, stick), zoom, reset; Save keeps
    /// the framing. <paramref name="back"/> runs on Cancel; <paramref name="saved"/> (else <paramref name="back"/>) after a successful save.</summary>
    private void OpenPosterEditor(EntryViewModel vm, string poolFile, string? source, Action back, ArtFraming? start = null, Action? saved = null, WantToReadItem? want = null, string? sourceUrl = null)
    {
        _peWant = want; _peSourceUrl = sourceUrl;
        var path = S.Paths.ResolveArt(poolFile);
        if (path is null || !File.Exists(path) || Art.PixelSize(path) is not { } px) { _vm.SetStatus("That picture isn't available."); ShowTvToast("That picture isn't available", ok: false); back(); return; }
        if (TvSheetOpen) CloseTvSheet("poster editor", null);
        EnsurePosterEditor();
        _peFor = (vm, poolFile, source, back, (px.Width, px.Height));
        _peSaved = saved;
        _pePath = path; _peFull = Art.Load(path, 1600); _peFitBmp = null;
        var fr = (start ?? (want is null && string.Equals(vm.Model.CoverFile, poolFile, StringComparison.OrdinalIgnoreCase) ? vm.Model.CoverFraming : null) ?? ArtFraming.Default).Normalize();
        _peFr = fr.Fit == ArtFit.Extend ? fr with { Fit = ArtFit.Fill } : fr;
        _pePendX = _pePendY = 0;
        _peError!.Visibility = Visibility.Collapsed;
        _pe!.Visibility = Visibility.Visible;
        _pad.LeftStickCaptured = true;
        PeShow();
        PadNavigator.SetFocus(_peFrame!);
        Log.Info($"Poster editor: '{vm.Title}' {poolFile} {px.Width}x{px.Height} ({PeDescribe(_peFr)})");
        QueueTvHints();
    }

    private static string PeDescribe(ArtFraming f) => f.Fit == ArtFit.Fit ? FormattableString.Invariant($"Fit, whole picture (Fill crop kept: {f.Zoom * 100:0}% at {f.FocusX:0.###},{f.FocusY:0.###})")
        : FormattableString.Invariant($"Fill {f.Zoom * 100:0}% at {f.FocusX:0.###},{f.FocusY:0.###}");

    /// <summary>v1.55 the picture as the card will show it: Fill = the full image framed by the crop; Fit = the card bitmap itself.</summary>
    private void PeShow()
    {
        if (_peImg is null) return;
        bool fit = _peFr.Fit == ArtFit.Fit;
        _peSyncing = true;
        try
        {
            if (fit)
            {
                _peFitBmp ??= Art.LoadPosterFit(_pePath, 900);
                _peImg.Source = _peFitBmp; _peImg.Framing = ArtFraming.Default; _peImg.AllowPan = false;
            }
            else
            {
                if (!ReferenceEquals(_peImg.Source, _peFull)) _peImg.Source = _peFull;
                _peImg.Framing = _peFr with { Fit = ArtFit.Fill }; _peImg.AllowPan = true;
            }
        }
        finally { _peSyncing = false; }
        if (_peFillBtn is not null)
        {
            _peFillBtn.Style = (Style)FindResource(fit ? "TvButton" : "TvAccentButton");
            _peFitBtn!.Style = (Style)FindResource(fit ? "TvAccentButton" : "TvButton");
            AutomationProperties.SetItemStatus(_peFillBtn, fit ? "" : "selected");
            AutomationProperties.SetItemStatus(_peFitBtn, fit ? "selected" : "");
        }
        PeInfo();
    }

    private void PeInfo()
    {
        if (_peFor is not { } p || _peImg is null) return;
        if (_peFr.Fit == ArtFit.Fit)
        {
            _peInfo!.Text = $"{p.Vm.Title} · picture {p.Size.W}×{p.Size.H} · Fit: the whole picture shows in the card\nChoose Fill to crop, move or zoom it.";
            return;
        }
        var (x, y, w, h) = PosterCrop.SourceRect(p.Size.W, p.Size.H, _peFr);
        bool room = w < p.Size.W || h < p.Size.H;
        _peInfo!.Text = $"{p.Vm.Title} · picture {p.Size.W}×{p.Size.H} · Fill: the card shows {w}×{h} · zoom {_peFr.Zoom * 100:0}%"
            + (room ? "" : "\nThe whole picture fits the card: zoom in to move it.");
    }

    private void PeSetFit(ArtFit fit, string how)
    {
        if (_peFor is null || fit == _peFr.Fit) return;
        _pePendX = _pePendY = 0;
        _peFr = _peFr with { Fit = fit };
        if (fit == ArtFit.Fill && _peFor is { } p) _peFr = ProfileFraming.Settle(_peFr, p.Size.W, p.Size.H, PeW, PeH);
        PeShow();
        Log.Info($"Poster editor: {(fit == ArtFit.Fit ? "Fit" : "Fill")} ({how}) → {PeDescribe(_peFr)}");
        QueueTvHints();
    }

    private void PeZoom(double factor, string how)
    {
        if (_peFor is not { } p) return;
        if (_peFr.Fit == ArtFit.Fit) { _peInfo!.Text = "Fit shows the whole picture, so it doesn't zoom. Choose Fill to zoom or crop it."; Log.Info($"Poster editor: zoom ignored in Fit ({how})"); return; }
        _pePendX = _pePendY = 0;
        _peFr = ProfileFraming.Zoom(_peFr with { Fit = ArtFit.Fill }, factor, p.Size.W, p.Size.H, PeW, PeH) with { Fit = ArtFit.Fill };
        PeShow(); Log.Info($"Poster editor: zoom {_peFr.Zoom * 100:0}% ({how})");
    }

    /// <summary>Moves the crop by shares of the card (+x shows more of the right side). Fit doesn't move.</summary>
    private void PePan(double dx, double dy, string how)
    {
        if (_peFor is not { } p || _peFr.Fit == ArtFit.Fit) return;
        var before = _peFr;
        _peFr = ProfileFraming.Pan(_peFr with { Fit = ArtFit.Fill }, p.Size.W, p.Size.H, PeW, PeH, dx, dy) with { Fit = ArtFit.Fill };
        PeShow();
        if (PeTrace) Log.Info(FormattableString.Invariant($"Poster editor: trace {how} d=({dx:0.#####},{dy:0.#####}) focus {before.FocusX:0.####},{before.FocusY:0.####} → {_peFr.FocusX:0.####},{_peFr.FocusY:0.####}"));
    }

    /// <summary>v1.55 one D-pad step, glided: the step is fixed (predictable), the picture eases there over a few frames.</summary>
    private void PeNudge(double dx, double dy, string how)
    {
        if (_peFor is not { } p) return;
        if (_peFr.Fit == ArtFit.Fit) { _peInfo!.Text = "Fit shows the whole picture, so it doesn't move. Choose Fill to crop and move it."; return; }
        double z = Math.Sqrt(_peFr.Zoom);
        _pePendX += dx / z; _pePendY += dy / z;
        Log.Info(FormattableString.Invariant($"Poster editor: step ({how}) {dx:+0.00;-0.00;0},{dy:+0.00;-0.00;0} from {_peFr.FocusX:0.####},{_peFr.FocusY:0.####}"));
        if (_peTweenOn) return;
        _peTweenOn = true;
        var clock = System.Diagnostics.Stopwatch.StartNew(); double last = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            double now = clock.Elapsed.TotalSeconds, dt = Math.Clamp(now - last, 0, 0.05); last = now;
            if (!PosterEditOpen || _peFr.Fit == ArtFit.Fit) { _pePendX = _pePendY = 0; }
            double share = Math.Abs(_pePendX) + Math.Abs(_pePendY) < 0.0008 ? 1 : 1 - Math.Exp(-dt / 0.045);
            double mx = _pePendX * share, my = _pePendY * share;
            _pePendX -= mx; _pePendY -= my;
            if (Math.Abs(mx) + Math.Abs(my) > 0) PePan(mx, my, "D-pad glide");
            if (Math.Abs(_pePendX) + Math.Abs(_pePendY) < 1e-9)
            {
                CompositionTarget.Rendering -= tick;
                _peTweenOn = false;
                if (PosterEditOpen) Log.Info($"Poster editor: step done → {PeDescribe(_peFr)}");
            }
        };
        CompositionTarget.Rendering += tick;
    }

    private void PeReset(string how)
    {
        _pePendX = _pePendY = 0;
        _peFr = ArtFraming.Default with { Fit = _peFr.Fit == ArtFit.Fit ? ArtFit.Fit : ArtFit.Fill };
        PeShow(); Log.Info($"Poster editor: reset ({how})");
    }

    /// <summary>Saves the framing (Fill crop or Fit). On success the card's poster changes at once, the editor closes, the invoking
    /// screen comes back with "Poster saved"; on failure the editor stays open with the reason.</summary>
    private void SavePoster(string how)
    {
        if (_peFor is not { } p) return;
        _pePendX = _pePendY = 0;
        var vm = p.Vm; var fr = _peFr.Normalize();
        if (fr.Fit == ArtFit.Extend) fr = fr with { Fit = ArtFit.Fill };
        if (_peWant is { } want) { SaveWantPoster(want, p, fr, how); return; }
        var (oldFile, oldFraming) = (vm.Model.CoverFile, vm.Model.CoverFraming);
        vm.Model.CoverFile = p.File; // the pool file itself: no second copy
        vm.Model.CoverFraming = fr.IsDefault ? ArtFraming.Default : fr;
        bool ok;
        try { ok = DebugEnv("VNLIBRARY_DEBUG_POSTER_SAVE_FAIL") != "1" && SaveLibrary(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Poster editor: save failed ({ex.Message})"); ok = false; }
        if (!ok)
        {
            vm.Model.CoverFile = oldFile; vm.Model.CoverFraming = oldFraming;
            _peError!.Text = "The poster couldn't be saved (the library file could not be written). Nothing changed; try Save poster again.";
            _peError.Visibility = Visibility.Visible;
            Log.Warn($"Poster editor: '{vm.Title}' save failed ({how}); editor kept open");
            PadNavigator.SetFocus(PeButton("pesave"));
            return;
        }
        if (GamesActive) MarkGsCustomCover(vm);
        vm.RefreshArtwork();
        RefreshPosterEverywhere(vm);
        if (fr.Fit == ArtFit.Fit) Log.Info($"Poster editor: '{vm.Title}' poster saved from {p.File} Fit whole {p.Size.W}x{p.Size.H} ({PeDescribe(fr)}, {how})");
        else
        {
            var (x, y, w, h) = PosterCrop.SourceRect(p.Size.W, p.Size.H, fr);
            Log.Info($"Poster editor: '{vm.Title}' poster saved from {p.File} crop {x},{y} {w}x{h} (focus {fr.FocusX:0.000},{fr.FocusY:0.000}, zoom {fr.Zoom:0.00}, {how})");
        }
        _vm.SetStatus($"Poster saved for {vm.Title}.");
        ClosePosterEditor("saved", saved: true);
        ShowTvToast("Poster saved", ok: true, sub: vm.Title);
    }

    /// <summary>v1.54 a saved poster shows at once wherever the card is drawn (Cover is bound everywhere; Game Shelf Details and the
    /// Steam-view pages draw their own copies).</summary>
    private void RefreshPosterEverywhere(EntryViewModel vm)
    {
        foreach (var other in AllCards().Where(v => v.Id == vm.Id && !ReferenceEquals(v, vm))) other.RefreshArtwork();
        if (GsDetailsOpen && GdEntry()?.Id == vm.Id) RenderGsDetails();
    }

    /// <summary>v1.54 a saved-only Want to read work: the framed picture becomes its own poster (kept by Update from VNDB); no library entry.</summary>
    private void SaveWantPoster(WantToReadItem want, (EntryViewModel Vm, string File, string? Source, Action Back, (int W, int H) Size) p, ArtFraming fr, string how)
    {
        var path = S.Paths.ResolveArt(p.File);
        bool ok = path is not null && File.Exists(path) && DebugEnv("VNLIBRARY_DEBUG_POSTER_SAVE_FAIL") != "1"
            && Wishlist.SetArt(want.VnId, WantArtSlot.Poster, path, _peSourceUrl ?? want.PosterArt?.SourceUrl ?? p.Source, fr.IsDefault ? ArtFraming.Default : fr);
        if (!ok)
        {
            _peError!.Text = "The poster couldn't be saved (the file could not be written). Nothing changed; try Save poster again.";
            _peError.Visibility = Visibility.Visible;
            Log.Warn($"Poster editor: Want to read {want.VnId} save failed ({how}); editor kept open");
            PadNavigator.SetFocus(PeButton("pesave"));
            return;
        }
        var (x, y, w, h) = PosterCrop.SourceRect(p.Size.W, p.Size.H, fr);
        Log.Info($"Poster editor: Want to read {want.VnId} '{want.Title}' poster saved from {p.File} crop {x},{y} {w}x{h} (zoom {fr.Zoom:0.00}, {how}); not added to the library");
        if (_tv && _tvPage == LibraryPage.WantToRead) ReloadWant(want.VnId, keepScroll: true);
        _vm.SetStatus($"Poster saved for {want.Title}.");
        ClosePosterEditor("saved", saved: true);
        ShowTvToast("Poster saved", ok: true, sub: want.Title);
    }

    private void ClosePosterEditor(string how, bool saved)
    {
        if (_pe is null || _peFor is not { } p) return;
        _peWant = null; _peSourceUrl = null;
        _pePendX = _pePendY = 0;
        _pe.Visibility = Visibility.Collapsed; _peImg!.Source = null; _peFor = null; _peFull = _peFitBmp = null;
        _pad.LeftStickCaptured = false;
        var after = saved ? _peSaved ?? p.Back : p.Back;
        _peSaved = null;
        if (!saved) Log.Info($"Poster editor: closed ({how}); poster unchanged");
        if (GsDetailsOpen && GdEntry() == p.Vm) RenderGsDetails();
        after();
        QueueTvHints();
    }

    private bool HandlePosterEditPad(NavCommand cmd)
    {
        if (!PosterEditOpen) return false;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool onFrame = ReferenceEquals(f, _peFrame) || f is null || !_pe!.IsAncestorOf(f);
        switch (cmd)
        {
            case NavCommand.PrevTab: PeZoom(1 / ProfileFraming.ZoomStep, "LB"); break;
            case NavCommand.NextTab: PeZoom(ProfileFraming.ZoomStep, "RB"); break;
            case NavCommand.Menu: PeReset("X"); break;
            case NavCommand.Details: PeSetFit(_peFr.Fit == ArtFit.Fit ? ArtFit.Fill : ArtFit.Fit, "Y"); break;
            case NavCommand.Back: ClosePosterEditor("B", saved: false); break;
            case NavCommand.StickLeft or NavCommand.StickLeftRepeat: PeNudge(-PeStep, 0, "stick"); break;   // stick marks (when not captured as analog)
            case NavCommand.StickRight or NavCommand.StickRightRepeat: PeNudge(PeStep, 0, "stick"); break;
            case NavCommand.Left when onFrame: PeNudge(-PeStep, 0, "D-pad"); break;
            case NavCommand.Right when onFrame: PeNudge(PeStep, 0, "D-pad"); break;
            case NavCommand.Up when onFrame: PeNudge(0, -PeStep, "D-pad"); break;
            case NavCommand.Down when onFrame: PeNudge(0, PeStep, "D-pad"); break;
            case NavCommand.Accept when onFrame:
                PadNavigator.SetFocus(PeButton("pesave"));
                Log.Info("Poster editor: A on the picture → the buttons (Save poster)");
                break;
            case NavCommand.Up: PadNavigator.SetFocus(_peFrame!); break;
            case NavCommand.Left or NavCommand.Right:
            {
                var bar = _peBar!.Children.OfType<Button>().ToList();
                int at = bar.IndexOf(f as Button ?? bar[0]), to = Math.Clamp(at + (cmd == NavCommand.Right ? 1 : -1), 0, bar.Count - 1);
                PadNavigator.SetFocus(bar[to]);
                break;
            }
            case NavCommand.Accept when f is Button b: PadNavigator.Activate(b); break;
        }
        QueueTvHints();
        return true;
    }

    private bool PosterEditKey(Key key)
    {
        if (!PosterEditOpen) return false;
        switch (key)
        {
            case Key.Left: return HandlePosterEditPad(NavCommand.Left);
            case Key.Right: return HandlePosterEditPad(NavCommand.Right);
            case Key.Up: return HandlePosterEditPad(NavCommand.Up);
            case Key.Down: return HandlePosterEditPad(NavCommand.Down);
            case Key.OemPlus or Key.Add: return HandlePosterEditPad(NavCommand.NextTab);
            case Key.OemMinus or Key.Subtract: return HandlePosterEditPad(NavCommand.PrevTab);
            case Key.R: return HandlePosterEditPad(NavCommand.Menu);
            case Key.F: return HandlePosterEditPad(NavCommand.Details);
            case Key.Enter or Key.Space: return HandlePosterEditPad(NavCommand.Accept);
            case Key.Tab: PadNavigator.SetFocus(PeOnFrame ? PeButton("pesave") : _peFrame!); QueueTvHints(); return true;
            case Key.Escape or Key.Back: return HandlePosterEditPad(NavCommand.Back);
        }
        return true;
    }

    private IEnumerable<(string Pad, string Key, string Text, Action Run)> PosterEditHints()
    {
        bool fit = _peFr.Fit == ArtFit.Fit;
        if (PeOnFrame)
        {
            if (!fit) yield return (_tvPadPrompts ? "LS" : "", "Arrows", "Move picture", () => { });
            yield return ("A", "Enter", "Buttons", () => HandlePosterEditPad(NavCommand.Accept));
        }
        else
        {
            yield return ("A", "Enter", PadNavigator.FocusOf(this) is Button fb ? AutomationProperties.GetName(fb) : "Select", () => HandlePosterEditPad(NavCommand.Accept));
            yield return ("", "↑", fit ? "Picture" : "Move picture", () => HandlePosterEditPad(NavCommand.Up));
        }
        yield return ("Y", "F", fit ? "Fill" : "Fit", () => HandlePosterEditPad(NavCommand.Details));
        if (!fit)
        {
            yield return ("LB", "−", "Zoom out", () => HandlePosterEditPad(NavCommand.PrevTab));
            yield return ("RB", "+", "Zoom in", () => HandlePosterEditPad(NavCommand.NextTab));
        }
        yield return ("X", "R", "Reset", () => HandlePosterEditPad(NavCommand.Menu));
        yield return ("B", "Esc", "Cancel", () => HandlePosterEditPad(NavCommand.Back));
    }

    /// <summary>Game Shelf: a poster the user framed is theirs (never replaced by a catalog cover or Steam's capsule).</summary>
    private void MarkGsCustomCover(EntryViewModel vm)
    {
        foreach (var m in AllGameMeta.Where(m => m.EntryId == vm.Id && m.CatalogId is not null))
            try { var d = S.Games.CacheDir(m.CatalogId!); Directory.CreateDirectory(d); File.WriteAllText(Path.Combine(d, GsCustomCoverMarker), "my artwork poster"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Poster editor: custom marker not written ({ex.Message})"); }
        try { File.Delete(Path.Combine(S.Paths.Root, "art", vm.Id.ToString("N"), AutoCoverMarker)); } catch (IOException) { }
    }

    // ---------- Details entry points ----------

    private void TvMyArtTab_Click(object sender, RoutedEventArgs e)
    {
        if (TvDetails.DataContext is not EntryViewModel vm) return;
        OpenMyArtwork(vm, TvMyArtTab, () => Dispatcher.BeginInvoke(() => { UpdateMyArtCounts(vm); if (TvMyArtTab.IsVisible) PadNavigator.SetFocus(TvMyArtTab); }, DispatcherPriority.Loaded));
    }

    /// <summary>The count beside My Artwork in Details (VN and Game Shelf).</summary>
    private void UpdateMyArtCounts(EntryViewModel? vm)
    {
        if (vm is null) return;
        int n = MyArtCount(vm);
        TvMyArtCount.Text = n > 0 ? n.ToString() : "";
        if (_gdMyArt?.Content is StackPanel sp && sp.Children.OfType<TextBlock>().LastOrDefault() is { } t) t.Text = n > 0 ? $"My Artwork  {n}" : "My Artwork";
    }

    private Button? _gdMyArt;

    // ---------- Find a poster ----------

    /// <summary>Minimum size for posters: the presets, or a custom width × height.</summary>
    private void OpenPosterMinSheet(BgFind f)
    {
        var rows = ShapeRules.PosterMins.Select(m => new SheetRow(null, false, ShapeRules.MinName(m), f.Min == m, ShapeRules.MinName(m), () => { f.Min = m; Log.Info($"Find a poster: minimum size → {ShapeRules.MinName(m)}"); RenderBgFind("size"); })
            { Key = $"m{m.W}", SavedText = "Chosen", Glyph = "" }).ToList();
        rows.Add(new(null, false, "Custom…", false, "Custom minimum size", () => AskName("Minimum width × height", f.Min.W > 0 ? $"{f.Min.W}×{f.Min.H}" : "600×900", "Done", t =>
        {
            if (ShapeRules.ParseMin(t) is { } m) { f.Min = m; Log.Info($"Find a poster: minimum size → {ShapeRules.MinName(m)} (custom)"); }
            else _vm.SetStatus("Type two numbers, width and height, like 900×1350.");
            RenderBgFind("size");
        }, () => OpenPosterMinSheet(f), maxLength: 20, freeText: true)) { Key = "custom", Glyph = MenuGlyphs.Edit, Note = "Width × height, e.g. 900×1350" });
        OpenTvSheet("Minimum size", "Posters: both sides at least this, in the picture's own shape", rows, f.Anchor, "poster min size", back: () => RenderBgFind("size"), onCancel: () => RenderBgFind("size"),
            width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true);
    }

    /// <summary>The edition's own covers ahead of the search results: Steam's capsule (by AppID), the catalog cover (IGDB) and VNDB's cover.</summary>
    private async Task AddOfficialPosters(BgFind f)
    {
        var vm = f.Vm; var list = new List<BgHit>();
        if (vm.Model.SteamAppId is int app && await S.Catalog.SteamAssetsAsync(app) is { Capsule: { } cap })
            list.Add(new BgHit(BgSource.Official, "steam" + app, cap, cap, $"https://store.steampowered.com/app/{app}", 0, 0, null));
        if (AllGameMeta.FirstOrDefault(m => m.EntryId == vm.Id)?.CatalogId is { } cid && S.Games.ReadInfo(cid) is { CoverUrl: { } cu } info && cu.StartsWith("https://", StringComparison.Ordinal))
            list.Add(new BgHit(BgSource.Official, "catalog" + cid, cu, cu.Replace("/t_cover_big/", "/t_1080p/"), info.SourceUrl ?? cu, 0, 0, null));
        if (f.Want is { ImageUrl: { } wu, CoverHidden: false } wi && wu.StartsWith("https://", StringComparison.Ordinal)) // v1.54 a saved work's VNDB cover
            list.Add(new BgHit(BgSource.Official, "vndb" + wi.VnId, wu, wu, wi.VndbUrl, 0, 0, null));
        if (vm.Model.Vndb?.CoverUrl is { } vu && vu.StartsWith("https://", StringComparison.Ordinal) && !(vm.Model.Vndb.CoverSensitive && S.Settings.HideNsfwArtwork))
            list.Add(new BgHit(BgSource.Official, "vndb" + vm.Model.VndbId, vu, vu, $"https://vndb.org/{vm.Model.VndbId}", 0, 0, null));
        if (_bgFind != f || list.Count == 0) return;
        f.Hits.InsertRange(0, list.Where(h => !f.Hits.Any(x => x.Id == h.Id)));
        Log.Info($"Find a poster: {list.Count} official cover(s) for '{vm.Title}' ({string.Join(", ", list.Select(h => h.SourceName))})");
        if (BgResultsOpen) ShowBgResults(rebuild: true, focusIndex: 0);
    }

    /// <summary>A poster result (or a local file / pasted link): downloaded, checked to be a real picture, stored once, then framed in the card.</summary>
    private async Task PosterFromHitAsync(BgFind f, BgHit h, string from)
    {
        _vm.SetStatus($"Loading the poster from {h.SourceName}…");
        var client = BgClient; var cache = BgCacheDir;
        var (file, error) = await Task.Run(async () =>
        {
            try
            {
                byte[]? bytes; string? err = null;
                if (h.Source == BgSource.File) bytes = await File.ReadAllBytesAsync(h.OriginalUrl).ConfigureAwait(false);
                else { var r = await client.FetchAsync(h.OriginalUrl, 60_000_000, h.PageUrl.Length > 0 ? h.PageUrl : null, CancellationToken.None).ConfigureAwait(false); bytes = r.Bytes; err = r.Error; }
                if (bytes is null || ImageExtension(bytes) is not { } ext) return ((string?)null, err ?? "not an image");
                Directory.CreateDirectory(cache);
                var p = Path.Combine(cache, $"poster-{Guid.NewGuid():N}{ext}");
                await File.WriteAllBytesAsync(p, bytes).ConfigureAwait(false);
                if (Art.PixelSize(p) is null) { TryDelete(p); return (null, "the file isn't a picture this app can read"); }
                return (p, (string?)null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
        });
        if (_bgFind != f) { if (file is not null) TryDelete(file); return; }
        if (file is null) { _vm.SetStatus($"The poster couldn't be loaded: {error}.", error: true); return; }
        string rel;
        try { rel = S.Rotations.Store(file); } finally { TryDelete(file); }
        var px = Art.PixelSize(S.Paths.ResolveArt(rel));
        Log.Info($"Find a poster: {h.Source} {h.Id} → {rel} ({px?.Width}x{px?.Height} decoded) from {from}");
        _vm.SetStatus("");
        if (BgResultsOpen) { f.ResultsOffset = _bgScroll!.VerticalOffset; f.ResultsFocus = PadNavigator.FocusOf(this) as Button; _bgRoot!.Visibility = Visibility.Collapsed; }
        if (TvSheetOpen) CloseTvSheet("poster editor", null);
        OpenPosterEditor(f.Vm, rel, h.Source == BgSource.File ? "local file" : h.SourceName, () =>
        {
            if (_bgFind != f) return;
            if (from == "results" && f.Hits.Count > 0) ResumeBgResults(f); else RenderBgFind("go");
        }, saved: () => { if (_bgFind == f) CloseBgFind(f); f.Back(); }, want: f.Want, sourceUrl: h.PageUrl.Length > 0 ? h.PageUrl : h.OriginalUrl); // v1.54 saved: the search closes, back to where it was opened
    }
}
