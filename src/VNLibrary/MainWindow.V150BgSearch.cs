using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.50 Artwork › "Find a background…" (VN Library and Game Shelf, TV Mode), v1.51 expanded, v1.52 simplified: one editable search
/// text (prefilled with the title) and one Search for every native source chosen under Sources (Wallhaven SFW, Danbooru rating General,
/// SteamGridDB heroes with the user's key from Settings › Integrations; one, two or all three). The chosen sources are asked in parallel
/// and their results merge into one grid as each answers (a slow, failing, rate-limited, keyless or empty source never hides or delays
/// the others); every card shows its source and the original's size. Sizes: Any, 1440p+ (≥ 2560×1440) or 4K+ (≥ 3840×2160), checked on
/// both dimensions for every source and again on the decoded original. SteamGridDB games that share a name (Silent Hill 2 2001 / 2024,
/// Restless Dreams…) are chosen on a poster page (strongest matches first, by year); B steps back preview → results → chooser → search,
/// and Change game reopens the chooser without retyping while the other sources' results stay. Google Images opens in the embedded web
/// panel with a generated query ("Silent Hill 2 4K wallpaper", editable). Import image… holds Paste image link and Choose file.
/// </summary>
public partial class MainWindow
{
    /// <summary>Entry id → the background file being previewed (read by the art resolvers instead of the saved background).</summary>
    internal static readonly ConcurrentDictionary<Guid, string> BgPreview = new();
    /// <summary>v1.52 entry id → the framing being tried in the preview (Fill/Fit, zoom, focus), used with <see cref="BgPreview"/>.</summary>
    internal static readonly ConcurrentDictionary<Guid, ArtFraming> BgPreviewFraming = new();

    /// <summary>v1.52 one native source's part of a search.</summary>
    private sealed class BgProv
    {
        public required BgSource Src;
        public string State = "";
        public int Page = 1;
        public bool More;
        public string? Tag;
        public int Found, SizeFiltered, Weak;
        public long Ms;
        public CancellationTokenSource? Cts;
    }

    private sealed class BgFind
    {
        public required EntryViewModel Vm;
        /// <summary>v1.53 the preview shows a My Artwork picture (or was just kept there): Apply uses its stored file, no second copy.</summary>
        public MyArtworkItem? FromMyArt;
        /// <summary>v1.83.1 My Artwork state per image (stable identity: provider + source id, or the original URL / path), never viewer-wide:
        /// saved items, and the images whose save is still running (a repeated Y on them is ignored).</summary>
        public readonly Dictionary<string, MyArtworkItem> SavedHits = new();
        public readonly HashSet<string> Saving = new();
        /// <summary>v1.53 Find a poster: portrait results by default, poster sizes, the edition's own covers first, results open the poster editor.</summary>
        public bool Poster;
        /// <summary>v1.54 Find a poster for a saved-only Want to read work: the poster is saved as the work's own poster (never a library entry).</summary>
        public WantToReadItem? Want;
        /// <summary>v1.54 the user chose "Use as single background" over the title's wallpaper set (the set stops for this title).</summary>
        public bool ApplyOverRotation;
        /// <summary>v1.59 a screenshot from the viewer: where it came from ("VNDB screenshot"…), kept with My Artwork; Apply also returns (Back).</summary>
        public string? ShotSource;
        public bool BackAfterApply;
        /// <summary>v1.55 Broader search: weak matches (Wallpaper Abyss hits that don't name the title) are kept.</summary>
        public bool Broader;
        /// <summary>v1.55 More results: the first newly added card takes focus when it arrives.</summary>
        public int? FocusNewFrom;
        public BgShape Shape = BgShape.Landscape;
        public (int W, int H) Min = (0, 0);
        public required FrameworkElement Anchor;
        public required Action Back;
        public required bool Vn;
        public string Query = "";
        public string DefaultQuery = "";
        public BgSize Size = BgSize.P1440;
        public HashSet<BgSource> Sources = new();
        public Dictionary<BgSource, BgProv> Prov = new();
        public List<BgHit> Hits = new();
        public int SearchVer;
        public CancellationTokenSource? Cts;
        // SteamGridDB game (v1.52 chooser)
        public IReadOnlyList<SgdbGame>? Choices;
        public int? SgdbGameId;
        public string? SgdbGameName;
        public int? SgdbGameYear;
        public bool SgdbPickedByUser;
        public string View = "results";
        public int? ChooserFocus;
        public double ChooserOffset;
        // results page
        public double ResultsOffset;
        public Button? ResultsFocus;
        public bool ResultsShown;
        // preview (V151BgPreview)
        public BgHit? Previewing;
        public string? PreviewFile;
        public int PvVersion;
        public CancellationTokenSource? PvCts;
        public string PvState = "";
        public string? PvError;
        public (int W, int H)? PvSize;
        public bool WithUi;
        public string ReturnTo = "results";
        public bool HidDetails;
        // v1.52 framing being tried (saved with Apply); Adjust framing edits a copy (Done keeps it, Cancel / B goes back)
        public ArtFraming Framing = ArtFraming.Default;
        public ArtFraming? FramingBefore;
        public bool FramingMode => FramingBefore is not null;
        /// <summary>v1.58 Crop (inside Adjust framing): the framing before Crop opened (Cancel restores it) and the edge being moved.</summary>
        public ArtFraming? CropBefore;
        public bool CropMode => CropBefore is not null;
        public string CropEdge = "right";
        // v1.52 framing a wallpaper set's picture (Save framing instead of Apply background)
        public WallpaperSet? RotationSet;
        public WallpaperSetEntry? RotationEntry;
        public ArtFraming? StartFraming;
        // web panel (V151BgWeb)
        public string WebSite = "google";
        public BgHit? WebPick;
        public string? WebQuery;
        public string WebFrom = "sheet";
        // v1.83
        /// <summary>What the flow is for: the title's background (A Set as background) or its wallpaper rotation (A Add to rotation).</summary>
        public ArtPurpose Purpose = ArtPurpose.Background;
        /// <summary>A local set of pictures (Details screenshots, my screenshots) shown in the results grid: its title, and where B goes.</summary>
        public string? LocalTitle;
        public Action? LocalBack;
        /// <summary>Use your own image opened from the source picker: B goes back there.</summary>
        public Action? ImportBack;
        /// <summary>Related anime / franchise artwork: the related title searched (never the game's VNDB match, AppID or launch target).</summary>
        public string? Related;
        /// <summary>Words that tell a qualified Danbooru tag apart (the developer: "flowers_(innocent_grey)").</summary>
        public List<string> TagHints = new();
        /// <summary>Edit background: the applied picture is framed; Done saves to this target, Cancel restores it.</summary>
        public BgEditTarget? Edit;
    }

    private BgFind? _bgFind;
    private BackgroundSearchClient? _bgClient;
    private Grid? _bgRoot, _bgResultsPage, _bgChooserPage;
    private WrapPanel? _bgGrid, _bgChooserGrid;
    private ScrollViewer? _bgScroll, _bgChooserScroll;
    private TextBlock? _bgTitle, _bgNote, _bgChooserTitle, _bgChooserNote;
    private StackPanel? _bgFooter, _bgChooserFooter;
    private Button? _bgFootBack, _bgFootChange, _bgFootMore, _bgFootGoogle, _bgChooserBack, _bgFootSize1440, _bgFootSizeAny;
    /// <summary>v1.55 the persistent toolbar above the results grid (Back, Resolution, Sources, Change game, More results, Broader search)
    /// and the page's own footer (hints for this screen and its feedback line).</summary>
    private WrapPanel? _bgToolbar;
    private Button? _bgTbSize, _bgTbSources, _bgTbBroad;
    private StackPanel? _bgHints;
    private TextBlock? _bgStatusText;
    private Border? _bgBackdrop;
    private FrameworkElement? _bgLastToolbarFocus;

    /// <summary>v1.53 an empty result at 4K (or 1440p): the same text and sources again at a smaller size.</summary>
    private void RetryBgSize(BgFind f, BgSize size)
    {
        Log.Info($"Find a background: no results at {BackgroundSearchRules.SizeName(f.Size)} → {BackgroundSearchRules.SizeName(size)} ('{f.Query}', {BgSourcesText(f)})");
        f.Size = size;
        _ = RunBgSearch(append: false);
    }
    private int _bgCardsShown;
    private FrameworkElement? _bgLastGridFocus;
    private readonly SemaphoreSlim _bgThumbGate = new(4);
    private readonly Dictionary<FrameworkElement, Action> _bgThumbPending = new();
    /// <summary>v1.52 the chosen sources per shelf (VN Library / Game Shelf), kept for the session.</summary>
    private static readonly Dictionary<bool, HashSet<BgSource>> _bgLastSources = new();
    private static readonly ConcurrentDictionary<int, ImageSource?> _sgdbPosters = new();

    private bool BgResultsOpen => _bgRoot is { Visibility: Visibility.Visible };
    private bool BgChooserShown => BgResultsOpen && _bgChooserPage is { Visibility: Visibility.Visible };
    private SteamGridDbKeyStore SgdbKeys => new(S.Paths.Root);
    private BackgroundSearchClient BgClient => _bgClient ??= new BackgroundSearchClient(
        DebugEnv("VNLIBRARY_DEBUG_WALLHAVEN_API") is { Length: > 0 } w ? w : null, DebugEnv("VNLIBRARY_DEBUG_DANBOORU_API") is { Length: > 0 } d ? d : null,
        steamGridDbApi: DebugEnv("VNLIBRARY_DEBUG_STEAMGRIDDB_API") is { Length: > 0 } g ? g : null)
    {
        SteamGridDbKey = () => DebugEnv("VNLIBRARY_DEBUG_STEAMGRIDDB_KEY") is { Length: > 0 } k ? k : SgdbKeys.Read(),
        AlphaCodersKey = () => DebugEnv("VNLIBRARY_DEBUG_ALPHACODERS_KEY") is { Length: > 0 } k ? k : AcKeys.Read(), // v1.53
        AlphaCodersApi = DebugEnv("VNLIBRARY_DEBUG_ALPHACODERS_API") is { Length: > 0 } ac ? ac : "https://api.alphacoders.com/4.0",
    };
    private AlphaCodersKeyStore AcKeys => new(S.Paths.Root);
    private bool AcKeyAvailable => DebugEnv("VNLIBRARY_DEBUG_ALPHACODERS_KEY") is { Length: > 0 } || AcKeys.HasKey;
    /// <summary>v1.53 Google Images is hidden from the picker and the results for now (existing pictures and their source links stay
    /// usable). Set to true to bring the row, the results button and the web panel back; nothing else changed.</summary>
    internal const bool GoogleImagesEnabled = false;
    private string BgCacheDir => Path.Combine(S.Paths.Root, "cache", "bgsearch");
    private static readonly BgSource[] BgNativeSources = [BgSource.Wallhaven, BgSource.Danbooru, BgSource.SteamGridDb, BgSource.AlphaCoders]; // v1.53 + Wallpaper Abyss

    /// <summary>Opens Find a background… for a library title (VN edition or Game Shelf card).</summary>
    private void OpenBgFind(EntryViewModel vm, FrameworkElement anchor, Action back) => OpenBgFind(vm, anchor, back, poster: false);

    /// <summary>v1.53 Find a poster…: the same picker, for the card's poster.</summary>
    private void OpenPosterFind(EntryViewModel vm, FrameworkElement anchor, Action back) => OpenBgFind(vm, anchor, back, poster: true);

    private void OpenBgFind(EntryViewModel vm, FrameworkElement anchor, Action back, bool poster)
    {
        CleanBgPreviews(null);
        bool vn = !GamesActive;
        var q = ImageSearch.SearchTitle(vm.Title, vn) is { Length: > 0 } st ? st : vm.Title; // v1.53 the full title ("Alien: Isolation", not "Alien")
        var srcs = _bgLastSources.TryGetValue(vn, out var last) ? new HashSet<BgSource>(last)
            : vn ? [BgSource.Wallhaven, BgSource.Danbooru] : SgdbKeyAvailable ? [BgSource.Wallhaven, BgSource.SteamGridDb] : [BgSource.Wallhaven];
        if (poster) srcs = vn ? [BgSource.Danbooru, BgSource.Wallhaven] : SgdbKeyAvailable ? [BgSource.SteamGridDb, BgSource.Wallhaven] : [BgSource.Wallhaven];
        _bgFind = new BgFind { Vm = vm, Anchor = anchor, Back = back, Vn = vn, Query = q, DefaultQuery = q, Sources = srcs, Poster = poster, Shape = poster ? BgShape.Portrait : BgShape.Landscape, Min = poster ? (600, 900) : (0, 0),
            Purpose = _artCtx is { } ac && ac.Id == vm.Id ? ac.Purpose : ArtPurpose.Background };
        StartBgTagHints(_bgFind); // v1.83 the developer (VNDB) tells a qualified Danbooru tag apart
        Log.Info($"Find a background: opened for '{vm}' ({vm.Id}), query '{_bgFind.Query}', sources {BgSourcesText(_bgFind)}{(SteamAppOf(vm) is int a ? $", Steam AppID {a}" : "")}");
        RenderBgFind("go");
    }

    /// <summary>The title's confirmed Steam AppID (a Steam-linked card or edition), used for SteamGridDB instead of a text match.</summary>
    private static int? SteamAppOf(EntryViewModel vm) => vm.Model.SteamAppId is int a && a > 0 ? a : null;

    private static string BgSourceLabel(BgSource s) => s switch { BgSource.Wallhaven => "Wallhaven", BgSource.Danbooru => "Danbooru", BgSource.SteamGridDb => "SteamGridDB", BgSource.AlphaCoders => "Wallpaper Abyss", BgSource.Web => "Web", BgSource.Link => "Link", BgSource.File => "File", _ => s.ToString() };

    private static string BgSourcesText(BgFind f) => string.Join(", ", BgNativeSources.Where(f.Sources.Contains).Select(BgSourceLabel));

    private bool SgdbKeyAvailable => DebugEnv("VNLIBRARY_DEBUG_STEAMGRIDDB_KEY") is { Length: > 0 } || SgdbKeys.HasKey;

    /// <summary>The AppID is used while the search text is still the title (a typed search means the user wants something else).</summary>
    private static int? SgdbByApp(BgFind f) => f.SgdbGameId is null && f.Query == f.DefaultQuery && f.Related is null ? SteamAppOf(f.Vm) : null; // v1.83 related artwork: never the game's AppID

    /// <summary>v1.52 the Google Images text: the user's own when edited in the web panel, else made from the search text and size.</summary>
    private static string BgGoogleQuery(BgFind f) => f.WebQuery ?? BackgroundSearchRules.GoogleQuery(f.Query, f.Size);

    private static string BgSizeNote(BgSize s) => s switch { BgSize.P1440 => "At least 2560×1440", BgSize.P2160 => "At least 3840×2160", _ => "Every size, banners and fan art too" };

    /// <summary>v1.83 the summary under Search: sources, the words, shape and size (and the Danbooru tag once known).</summary>
    private string BgSummary(BgFind f)
    {
        string tag = f.Prov.TryGetValue(BgSource.Danbooru, out var dp) && dp.Tag is { } t ? $" · tag {t}" : "";
        string size = f.Poster ? ShapeRules.MinName(f.Min) : BackgroundSearchRules.SizeName(f.Size);
        return $"{string.Join(" + ", BgNativeSources.Where(f.Sources.Contains).Select(BgSourceLabel))} · “{f.Query}” · {ShapeRules.Name(f.Shape)} · {char.ToUpper(size[0])}{size[1..]}{tag}";
    }

    /// <summary>v1.83 the shapes Left / Right step through (Landscape first for a background, Portrait first for a poster).</summary>
    private static BgShape StepShape(BgShape s, int d)
    {
        BgShape[] order = [BgShape.Landscape, BgShape.Portrait, BgShape.Square, BgShape.Any];
        return order[(Array.IndexOf(order, s) + d + order.Length * 4) % order.Length];
    }

    /// <summary>
    /// v1.83 Find a background (the reference): Search first and focused, with a summary of the words, sources, shape and size; then
    /// Search words, Sources, Shape and Size (Left / Right show the selected value), and Use your own image. Related artwork uses the
    /// same page with its own title and words.
    /// </summary>
    private void RenderBgFind(string? focusKey)
    {
        if (_bgFind is not { } f) return;
        void Again(string k) => RenderBgFind(k);
        bool sgdbNeedsKey = f.Sources.Contains(BgSource.SteamGridDb) && !SgdbKeyAvailable;
        var rows = new List<SheetRow>
        {
            new(null, false, "Search", false, f.Poster ? "Search for posters" : "Search for backgrounds", () => { f.Broader = false; _ = RunBgSearch(append: false); })
                { Glyph = MenuGlyphs.Search, Primary = true, Key = "go", Sub = BgSummary(f) },
        };
        if (f.Hits.Count > 0 || f.Prov.Count > 0)
            rows.Add(new(null, false, "Back to results", false, "Back to results", () => ShowBgResultsPage(f)) { Glyph = MenuGlyphs.Back, Key = "results", Note = $"{f.Hits.Count} result{(f.Hits.Count == 1 ? "" : "s")} kept" });
        rows.Add(new(null, false, "Search settings", false, "", () => { }) { Heading = true });
        rows.Add(new(null, false, "Search words", false, "Search words", () => EditBgQuery(f, () => Again("q"), () => Again("q")))
            { Glyph = MenuGlyphs.Edit, Key = "q", Opens = true, Note = $"“{f.Query}”" });
        rows.Add(new(null, false, "Sources", false, "Sources", () => RenderBgSources(f, null))
            { Glyph = "\uE8FD", Key = "src", Opens = true, Note = sgdbNeedsKey ? "SteamGridDB needs setup" : BgSourcesText(f) });
        rows.Add(new(null, false, "Shape", false, $"Shape: {ShapeRules.Name(f.Shape)}", () => { f.Shape = StepShape(f.Shape, 1); Again("shape"); })
            { Glyph = "\uE7F4", Key = "shape", Stay = true, Value = ShapeRules.Name(f.Shape), Step = d => { f.Shape = StepShape(f.Shape, d); Log.Info($"Find a background: shape → {ShapeRules.Name(f.Shape)}"); Again("shape"); } });
        if (f.Poster)
            rows.Add(new(null, false, "Minimum size", false, "Minimum size", () => OpenPosterMinSheet(f))
                { Glyph = "\uE740", Key = "size", Opens = true, Note = ShapeRules.MinName(f.Min) });
        else
        {
            string SizeLabel() { var n = BackgroundSearchRules.SizeName(f.Size); return char.ToUpper(n[0]) + n[1..]; }
            rows.Add(new(null, false, "Size", false, $"Size: {SizeLabel()}", () => { f.Size = BackgroundSearchRules.StepSize(f.Size, 1); Again("size"); })
                { Glyph = "\uE740", Key = "size", Stay = true, Value = SizeLabel(), Step = d => { f.Size = BackgroundSearchRules.StepSize(f.Size, d); Log.Info($"Find a background: size → {BackgroundSearchRules.SizeName(f.Size)}"); Again("size"); } });
        }
        // v1.53 a broader search only when asked for ("Alien: Isolation" → "Alien"), never instead of the full title
        if (BroaderOffer(f) is { } offer)
            rows.Add(new(null, false, offer.Label, false, "Broader search", () => RunBroaderSearch(f, "search sheet")) { Glyph = MenuGlyphs.Search, Key = "broad", Note = offer.Note });
        if (GoogleImagesEnabled)
#pragma warning disable CS0162 // kept for re-enabling Google Images
            rows.Add(new(null, false, "Search Google Images", false, "Search Google Images", () => { f.WebFrom = "sheet"; OpenBgWeb(f, "google"); }) { Glyph = MenuGlyphs.Open, Key = "google", Note = $"“{BgGoogleQuery(f)}” · in the launcher" });
#pragma warning restore CS0162
        rows.Add(new(null, false, "Or", false, "", () => { }) { Heading = true });
        rows.Add(new(null, false, "Use your own image", false, "Use your own image", () => RenderBgImport(f, null)) { Glyph = MenuGlyphs.Picture, Key = "import", Opens = true, Note = "A link or a file" });
        string title = f.Related is not null ? "Related artwork" : f.Poster ? "Find a poster" : "Find a background";
        string sub = f.Related is not null ? $"{f.Vm.Title} · “{f.Related}” (search only: the game's VNDB link and launch stay)" : f.Vm.Title;
        OpenTvSheet(title, sub, rows, f.Anchor, "find background", focusKey: focusKey, onCancel: () => { _bgFind = null; f.Cts?.Cancel(); CancelBgProviders(f); f.Back(); },
            width: Math.Clamp(TvLayoutWidth() - 440, 760, 1100), hintColumn: true);
    }

    /// <summary>v1.52 Sources: one, two or all three native sources (A ticks; at least one stays). SteamGridDB without a key links to Settings.</summary>
    private void RenderBgSources(BgFind f, string? focusKey)
    {
        string Note(BgSource s) => s switch
        {
            BgSource.Wallhaven => "Wallpapers, safe for work",
            BgSource.Danbooru => "Fan art, rating General",
            BgSource.AlphaCoders => AcKeyAvailable ? "Wallpapers (Alpha Coders), best rated first" : "Wallpapers (Alpha Coders) · needs your API key",
            _ => SgdbKeyAvailable ? (SteamAppOf(f.Vm) is int a ? $"Game banners · Steam AppID {a}" : "Game banners · by title") : "Game banners · needs your API key",
        };
        var rows = new List<SheetRow>();
        foreach (var src in BgNativeSources)
        {
            var s = src;
            rows.Add(new SheetRow(null, false, BgSourceLabel(s), f.Sources.Contains(s), $"{BgSourceLabel(s)} source", () =>
            {
                if (f.Sources.Contains(s) && f.Sources.Count == 1) { _vm.SetStatus("Keep at least one source."); RenderBgSources(f, s.ToString()); return; }
                if (!f.Sources.Remove(s)) f.Sources.Add(s);
                _bgLastSources[f.Vn] = new HashSet<BgSource>(f.Sources);
                Log.Info($"Find a background: sources → {BgSourcesText(f)}");
                RenderBgSources(f, s.ToString());
            }) { Key = s.ToString(), Stay = true, SavedText = "On", Glyph = s switch { BgSource.Wallhaven => "", BgSource.Danbooru => "", _ => "" }, Note = Note(s) });
        }
        if (f.Sources.Contains(BgSource.AlphaCoders) && !AcKeyAvailable)
            rows.Add(new(null, false, "Set up Wallpaper Abyss…", false, "Set up Wallpaper Abyss in Settings", () =>
                OpenTvSettingsAt("integrations", "ackey", f.Anchor, "Find a background › Set up Wallpaper Abyss", () => { if (_bgFind == f) RenderBgSources(f, "AlphaCoders"); }))
                { Glyph = "", Key = "acsetup", Note = "Settings › Integrations" });
        if (f.Sources.Contains(BgSource.SteamGridDb) && !SgdbKeyAvailable)
            rows.Add(new(null, false, "Set up SteamGridDB…", false, "Set up SteamGridDB in Settings", () =>
                OpenTvSettingsAt("integrations", "sgdbkey", f.Anchor, "Find a background › Set up SteamGridDB", () => { if (_bgFind == f) RenderBgSources(f, "SteamGridDb"); }))
                { Glyph = "", Key = "setup", Note = "Settings › Integrations" });
        rows.Add(new(null, false, "Done", false, "Done", () => RenderBgFind("go")) { Glyph = "", Primary = true, Key = "done", Stay = true, Note = BgSourcesText(f) });
        OpenTvSheet("Sources", "Search one or several together", rows, f.Anchor, "find background sources", back: () => RenderBgFind("src"), focusKey: focusKey,
            onCancel: () => RenderBgFind("src"), width: Math.Clamp(TvLayoutWidth() - 240, 640, 1000), hintColumn: true);
    }

    /// <summary>v1.52 Import image…: a pasted link or a local file, into the same preview and Apply.</summary>
    private void RenderBgImport(BgFind f, string? focusKey)
    {
        OpenTvSheet("Use your own image", f.Vm.Title,
        [
            new(null, false, "Paste image link…", false, "Paste image link", () => PasteBgLink(f)) { Glyph = "", Key = "paste", Note = "From the clipboard, or type it" },
            new(null, false, "Choose image file…", false, "Choose image file", () => ChooseBgFile(f)) { Glyph = MenuGlyphs.Picture, Key = "file", Note = "PNG, JPEG, WebP…" },
        ], f.Anchor, "find background import", back: f.ImportBack is { } ib0 ? () => { _bgFind = null; ib0(); } : () => RenderBgFind("import"), focusKey: focusKey,
            onCancel: f.ImportBack is { } ib1 ? () => { _bgFind = null; ib1(); } : () => RenderBgFind("import"), // v1.83 opened from the source picker: back there
            width: Math.Clamp(TvLayoutWidth() - 240, 640, 1000), hintColumn: true);
    }

    /// <summary>The one search text: prefilled with the current text (select-all on entry, so typing replaces it).</summary>
    private void EditBgQuery(BgFind f, Action done, Action cancelled) =>
        AskName("Search for a background", f.Query, "Done", t =>
        {
            var q = t.Trim();
            if (q.Length == 0) q = f.DefaultQuery;
            if (q != f.Query) { f.Query = q; ResetBgSgdbGame(f); f.WebQuery = null; foreach (var p in f.Prov.Values) p.Tag = null; }
            Log.Info($"Find a background: search text '{f.Query}'");
            done();
        }, cancelled, maxLength: 120, freeText: true);

    /// <summary>A new text means a new SteamGridDB match (the previous choice and its list are forgotten).</summary>
    private static void ResetBgSgdbGame(BgFind f)
    {
        f.SgdbGameId = null; f.SgdbGameName = null; f.SgdbGameYear = null; f.SgdbPickedByUser = false; f.Choices = null; f.ChooserFocus = null; f.ChooserOffset = 0;
    }

    private static void CancelBgProviders(BgFind f) { foreach (var p in f.Prov.Values) p.Cts?.Cancel(); }

    /// <summary>
    /// v1.52 asks every chosen source at once (off the UI thread). Each answer is merged into the grid as it arrives; the others keep going.
    /// <paramref name="only"/>: just that source again (a SteamGridDB game chosen; the other sources' results stay).
    /// </summary>
    private async Task RunBgSearch(bool append, BgSource? only = null)
    {
        if (_bgFind is not { } f) return;
        var srcs = only is BgSource o ? [o] : append ? f.Prov.Values.Where(p => p.More && p.State is "ok").Select(p => p.Src).ToArray() : BgNativeSources.Where(f.Sources.Contains).ToArray();
        bool rebuild = false;
        if (!append && only is null)
        {
            f.Cts?.Cancel(); f.Cts = new CancellationTokenSource();
            CancelBgProviders(f); f.Prov.Clear(); f.Hits.Clear(); f.SearchVer++;
            if (!f.SgdbPickedByUser) { f.Choices = null; f.SgdbGameName = null; f.SgdbGameYear = null; }
            rebuild = true;
            Log.Info($"Find a {(f.Poster ? "poster" : "background")}: search '{f.Query}' {(f.Poster ? ShapeRules.MinName(f.Min) : BackgroundSearchRules.SizeName(f.Size))}, {ShapeRules.Name(f.Shape)} on {BgSourcesText(f)}");
            if (f.Poster) _ = AddOfficialPosters(f); // v1.53 the edition's own covers first
            _vm.SetStatus($"Searching {BgSourcesText(f)} for “{f.Query}”…");
        }
        else if (!append && only is BgSource os)
        {
            if (f.Prov.Remove(os, out var old)) old.Cts?.Cancel();
            if (f.Hits.RemoveAll(h => h.Source == os) > 0) rebuild = true;
        }
        f.Cts ??= new CancellationTokenSource();
        f.View = "results";
        if (append) { f.FocusNewFrom = f.Hits.Count; _vm.SetStatus($"Loading more from {string.Join(", ", srcs.Select(BgSourceLabel))}…"); }
        bool keepFocus = append || only is not null; // v1.55 focus stays where it is until the new cards arrive (More results) or on the toolbar
        ShowBgResults(rebuild || !BgResultsOpen, focusIndex: append ? Math.Max(0, f.Hits.Count - 1) : 0, keepFocus: keepFocus && BgResultsOpen);
        int had = f.Hits.Count;
        await Task.WhenAll(srcs.Select(src => RunBgProvider(f, src, append)));
        if (append && _bgFind == f && f.Hits.Count == had)
        {
            f.FocusNewFrom = null; // v1.55 nothing new arrived: say so, focus stays where it is
            _vm.SetStatus($"No more results from {string.Join(", ", srcs.Select(BgSourceLabel))}.");
            Log.Info($"Find a background: More results found nothing new ({string.Join(", ", srcs.Select(BgSourceLabel))})");
            if (BgResultsOpen && PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) BgToGrid(_bgGrid!);
        }
    }

    private async Task RunBgProvider(BgFind f, BgSource src, bool append)
    {
        if (!f.Prov.TryGetValue(src, out var p)) f.Prov[src] = p = new BgProv { Src = src };
        if (append) p.Page++; else { p.Page = 1; p.Found = 0; p.SizeFiltered = 0; }
        p.Cts?.Cancel();
        var cts = p.Cts = CancellationTokenSource.CreateLinkedTokenSource(f.Cts!.Token);
        p.State = "searching";
        UpdateBgResultsChrome(f);
        var client = BgClient; var q = f.Query; var size = f.Poster ? BgSize.Any : f.Size; var page = p.Page; var tag = p.Tag; var shape = f.Shape; bool poster = f.Poster, broader = f.Broader;
        var hints = f.TagHints.ToList(); bool anime = f.Vn; // v1.83 a visual novel: Wallhaven's Anime category, Danbooru tags told apart by the developer
        if (!append) p.Weak = 0;
        int? app = SgdbByApp(f), game = f.SgdbGameId;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        BgSearchResult r;
        try
        {
            var delay = DebugEnv($"VNLIBRARY_DEBUG_BG_DELAY_{src.ToString().ToUpperInvariant()}") is { } dl && int.TryParse(dl, out var dms) ? dms : 0; // test: a slow source
            r = await Task.Run(async () =>
            {
                if (delay > 0) await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                return src == BgSource.SteamGridDb ? (poster ? await client.SearchSteamGridDbGridsAsync(q, app, game, page, cts.Token).ConfigureAwait(false) : await client.SearchSteamGridDbAsync(q, app, game, size, page, cts.Token).ConfigureAwait(false))
                    : src == BgSource.AlphaCoders ? await client.SearchAlphaCodersAsync(q, size, page, cts.Token, broader).ConfigureAwait(false) // v1.53 (v1.55 relevance)
                    : await client.SearchAsync(src, q, size, page, tag, cts.Token, shape, hints, anime).ConfigureAwait(false);
            });
        }
        catch (OperationCanceledException) { return; }
        if (_bgFind != f || cts.IsCancellationRequested || p.Cts != cts) { Log.Info($"Find a background: late {src} answer dropped"); return; }
        p.Ms = sw.ElapsedMilliseconds;
        p.State = append && r.State == "none" ? "ok" : r.State; p.More = r.More; p.Tag = r.Tag ?? p.Tag; p.SizeFiltered += r.SizeFiltered; p.Weak += r.Weak;
        if (src == BgSource.SteamGridDb)
        {
            if (r.Choices is { Count: > 0 } ch) f.Choices = ch;
            if (r.Game is { } g && !f.SgdbPickedByUser) { f.SgdbGameName = g.Name; f.SgdbGameYear = g.Year; }
        }
        int before = f.Hits.Count;
        // v1.53 the shape and (for posters) the minimum size, on the sizes the source states; the preview checks the real file again
        var kept = r.Hits.Where(h => h.Width <= 0 || (ShapeRules.Is(h.Width, h.Height, f.Shape) && (!f.Poster || ShapeRules.MeetsMin(h.Width, h.Height, f.Min)))).ToList();
        p.SizeFiltered += r.Hits.Count - kept.Count;
        if (kept.Count == 0 && r.Hits.Count > 0 && p.State == "ok" && !append) p.State = "none";
        foreach (var h in kept) if (!f.Hits.Any(x => x.Source == h.Source && x.Id == h.Id)) f.Hits.Add(h);
        p.Found += f.Hits.Count - before;
        Log.Info($"Find a background: {src} '{q}'{(src != BgSource.SteamGridDb ? "" : app is int a ? $" (Steam AppID {a})" : game is int gi ? $" (SteamGridDB game {gi})" : "")} {BackgroundSearchRules.SizeName(size)} page {page}{(p.Tag is null || src == BgSource.SteamGridDb ? "" : $" (tag {p.Tag})")}: {r.State}, {f.Hits.Count - before} new result(s){(r.SizeFiltered > 0 ? $", {r.SizeFiltered} smaller than the size" : "")}{(r.Weak > 0 ? $", {r.Weak} weak match(es) hidden (not naming the title)" : "")}{(r.Choices is { } chs ? $", {chs.Count} game(s){(r.State == "choose" ? " to choose from" : "")}" : "")}, more {r.More}, {p.Ms} ms");
        if (src == BgSource.SteamGridDb && r.State == "choose" && f.Sources.Count == 1 && !append && f.View == "results" && BgResultsOpen && !BgPreviewOpen)
        {
            ShowBgChooser(f, "only SteamGridDB, several games");
            return;
        }
        if (BgResultsOpen && !BgChooserShown) AppendBgCards(f);
        UpdateBgResultsChrome(f);
        if (f.Prov.Values.All(x => x.State != "searching") && BgResultsOpen && !BgPreviewOpen)
            _vm.SetStatus(f.Hits.Count == 0 ? $"No results for “{f.Query}” at {BackgroundSearchRules.SizeName(f.Size)}." : $"{f.Hits.Count} result{(f.Hits.Count == 1 ? "" : "s")} for “{f.Query}”.");
    }

    // ---------- the results page and the SteamGridDB chooser ----------

    private (Grid Page, TextBlock Title, TextBlock Note, ScrollViewer Scroll, WrapPanel Grid, StackPanel Footer) BgPageShell(string name, WrapPanel? toolbar = null)
    {
        var title = new TextBlock { FontSize = 40, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var note = new TextBlock { FontSize = 21, Margin = new Thickness(2, 6, 0, 10), TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        var grid = new WrapPanel { Margin = new Thickness(40, 14, 40, 30) };
        var scroll = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Margin = new Thickness(-40, 0, -40, 0) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var page = new Grid { Margin = new Thickness(72, 40, 72, 12) }; // v1.55 the page's own footer bar sits below (not the TV footer)
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.Children.Add(title);
        Grid.SetRow(note, 1); page.Children.Add(note);
        if (toolbar is not null) { Grid.SetRow(toolbar, 2); page.Children.Add(toolbar); }
        Grid.SetRow(scroll, 3); page.Children.Add(scroll);
        Grid.SetRow(footer, 4); page.Children.Add(footer);
        AutomationProperties.SetName(page, name);
        return (page, title, note, scroll, grid, footer);
    }

    private Button BgFooterButton(string text, string tag, string glyph, Action run)
    {
        var b = new Button
        {
            Style = (Style)FindResource("TvButton"), Tag = tag, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 24, 0), Margin = new Thickness(0, 0, 14, 0),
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

    private static void SetBgButtonText(Button b, string text)
    {
        if (b.Content is StackPanel sp && sp.Children.OfType<TextBlock>().LastOrDefault() is { } t) t.Text = text;
        AutomationProperties.SetName(b, text);
    }

    private void EnsureBgResults()
    {
        if (_bgRoot is not null) return;
        _bgToolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        AutomationProperties.SetName(_bgToolbar, "Background results toolbar");
        var r = BgPageShell("Background search results", _bgToolbar);
        _bgResultsPage = r.Page; _bgTitle = r.Title; _bgNote = r.Note; _bgScroll = r.Scroll; _bgGrid = r.Grid; _bgFooter = r.Footer;
        _bgScroll.ScrollChanged += (_, _) => LoadVisibleBgThumbs(); // v1.51 thumbnails on demand
        // v1.52 the page's actions sit in one footer, Back to search always first (the same place on the chooser page)
        _bgFootBack = BgFooterButton("Back to search", "bgback", MenuGlyphs.Back, () => { if (_bgFind is { } f) BgResultsBack(f, "Back button"); });
        _bgFootChange = BgFooterButton("Change game", "bgchange", "", () => { if (_bgFind is { } f) _ = OpenBgChooserAsync(f, "Change game"); });
        _bgFootMore = BgFooterButton("More results", "bgmore", "", () => _ = RunBgSearch(append: true));
        _bgFootGoogle = BgFooterButton("Google Images", "bggoogle", MenuGlyphs.Open, () => { if (_bgFind is { } f) OpenBgWebFromResults(f); });
        _bgFootGoogle.Visibility = GoogleImagesEnabled ? Visibility.Visible : Visibility.Collapsed; // v1.53 hidden for now
        // v1.53 nothing at this size: one press searches again at a smaller size, same text and sources
        _bgFootSize1440 = BgFooterButton("Lower to 1080p", "bgsize1440", "", () => { if (_bgFind is { } f && BackgroundSearchRules.Lower(f.Size) is { } lw) RetryBgSize(f, lw); }); // v1.83
        _bgFootSizeAny = BgFooterButton("Try any size", "bgsizeany", "", () => { if (_bgFind is { } f) RetryBgSize(f, BgSize.Any); });
        // v1.55 one persistent toolbar above the grid (reachable from any card with ≡ / Tab or Up from the top row)
        _bgTbSize = BgFooterButton("Resolution", "bgtbsize", MenuGlyphs.Picture, () => { if (_bgFind is { } f) OpenBgResolutionSheet(f); });
        _bgTbSources = BgFooterButton("Sources", "bgtbsources", MenuGlyphs.Open, () => { if (_bgFind is { } f) OpenBgResultsSources(f, null, null); });
        _bgTbBroad = BgFooterButton("Broader search", "bgtbbroad", MenuGlyphs.Search, () => { if (_bgFind is { } f) RunBroaderSearch(f, "results toolbar"); });
        foreach (var tb in new[] { _bgFootBack, _bgTbSize, _bgTbSources, _bgFootChange, _bgFootMore, _bgTbBroad, _bgFootSize1440, _bgFootSizeAny, _bgFootGoogle }) { tb.Margin = new Thickness(0, 0, 14, 10); _bgToolbar.Children.Add(tb); }
        _bgFooter.Visibility = Visibility.Collapsed;
        var c = BgPageShell("SteamGridDB game chooser");
        _bgChooserPage = c.Page; _bgChooserTitle = c.Title; _bgChooserNote = c.Note; _bgChooserScroll = c.Scroll; _bgChooserGrid = c.Grid; _bgChooserFooter = c.Footer;
        _bgChooserPage.Visibility = Visibility.Collapsed;
        _bgChooserGrid.SizeChanged += (_, _) => SizeBgChooserHeadings();
        _bgChooserBack = BgFooterButton("Back to search", "bgchooserback", MenuGlyphs.Back, () => { if (_bgFind is { } f) BgChooserBack(f, "Back button"); });
        _bgChooserFooter.Children.Add(_bgChooserBack);
        _bgRoot = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09)) };
        AutomationProperties.SetName(_bgRoot, "Background search");
        _bgRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _bgRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _bgRoot.Children.Add(_bgResultsPage);
        _bgRoot.Children.Add(_bgChooserPage);
        // v1.55 the page's own footer: this screen's hints and its feedback (the TV footer, with the Library's last status, stays hidden)
        _bgHints = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_bgHints, "Background results hints");
        _bgStatusText = new TextBlock { FontSize = 17, Margin = new Thickness(36, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
        _bgStatusText.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        _bgStatusText.SetBinding(TextBlock.TextProperty, new Binding("Status") { Source = _vm });
        AutomationProperties.SetName(_bgStatusText, "Background results status");
        var footGrid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        Grid.SetColumn(_bgStatusText, 1);
        footGrid.Children.Add(_bgHints); footGrid.Children.Add(_bgStatusText);
        var foot = new Border { Margin = new Thickness(72, 6, 72, 30), Padding = new Thickness(22, 0, 22, 0), Height = 58, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Child = footGrid };
        foot.SetResourceReference(Border.BackgroundProperty, "T_E6150F11"); foot.SetResourceReference(Border.BorderBrushProperty, "T_1FF2A488");
        Grid.SetRow(foot, 1); Grid.SetRow(_bgResultsPage, 0); Grid.SetRow(_bgChooserPage, 0);
        _bgRoot.Children.Add(foot);
        Panel.SetZIndex(_bgRoot, 165); // above the TV footer (160): nothing of the page under it shows through
        var host = (Grid)TvDdPage.Parent;
        Grid.SetRowSpan(_bgRoot, 3);
        host.Children.Add(_bgRoot);
        // the window outside the scaled layout (a centred 4K content area) is covered too
        _bgBackdrop = new Border { Background = _bgRoot.Background, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        Grid.SetRowSpan(_bgBackdrop, 2);
        TvRoot.Children.Insert(Math.Max(0, TvRoot.Children.IndexOf(TvScaled)), _bgBackdrop);
        _bgRoot.IsVisibleChanged += (_, _) => { _bgBackdrop.Visibility = _bgRoot.IsVisible ? Visibility.Visible : Visibility.Collapsed; QueueTvHints(); };
        // a sheet opened from the results (Resolution, Sources, the search sheet) shows above them
        TvSheet.IsVisibleChanged += (_, _) => Panel.SetZIndex(TvSheet, TvSheet.IsVisible && BgResultsOpen ? 170 : 0);
    }

    /// <summary>Group headings take a whole row of the chooser (a line break in the wrap panel).</summary>
    private void SizeBgChooserHeadings()
    {
        if (_bgChooserGrid is null) return;
        double w = Math.Max(100, _bgChooserGrid.ActualWidth - 4);
        foreach (var t in _bgChooserGrid.Children.OfType<TextBlock>()) t.Width = w;
    }

    private string BgProvText(BgFind f, BgProv p)
    {
        string n = BgSourceLabel(p.Src);
        string small = p.SizeFiltered > 0 ? $" ({p.SizeFiltered} smaller than {BackgroundSearchRules.SizeName(f.Size)}{(p.Src == BgSource.SteamGridDb ? ": banners, try Any size" : "")})" : "";
        return p.State switch
        {
            "searching" => $"{n}: searching…",
            "ok" => $"{n}: {p.Found}{small}{(p.Weak > 0 ? $" ({p.Weak} unrelated hidden)" : "")}",
            "none" => $"{n}: none{small}{(p.Weak > 0 ? $" ({p.Weak} unrelated hidden · Broader search shows them)" : "")}",
            "offline" => $"{n}: couldn't be reached",
            "rate_limited" => $"{n}: asked to slow down, try again in a minute",
            "nokey" => $"{n}: needs your API key (Settings › Integrations)",
            "badkey" => $"{n}: the key was refused (Settings › Integrations)",
            "choose" => $"{n}: {f.Choices?.Count ?? 0} games match, choose one",
            "error" => $"{n}: the answer couldn't be read (a problem on their side)", // v1.53 told apart from no matches and size-filtered
            "empty" => $"{n}: sent an empty answer twice (a problem on their side), try again",
            _ => n,
        };
    }

    private void UpdateBgResultsChrome(BgFind f)
    {
        if (_bgRoot is null || _bgFind != f) return;
        string game = f.Sources.Contains(BgSource.SteamGridDb) && f.SgdbGameName is { } gn ? $" · SteamGridDB game: {gn}{(f.SgdbGameYear is int y ? $" ({y})" : "")}" : "";
        if (f.LocalTitle is { } lt)
        {
            // v1.83 a local set (Details screenshots, my screenshots): no providers, no search toolbar
            _bgTitle!.Text = lt;
            _bgNote!.Text = f.Hits.Count == 0 ? "Nothing here yet." : $"{f.Hits.Count} picture{(f.Hits.Count == 1 ? "" : "s")} · A opens it full screen · {(f.Purpose == ArtPurpose.Rotation ? "Add to rotation" : "Set as background")} from there";
            foreach (var tb in _bgToolbar!.Children.OfType<FrameworkElement>()) tb.Visibility = ReferenceEquals(tb, _bgFootBack) ? Visibility.Visible : Visibility.Collapsed;
            SetBgButtonText(_bgFootBack!, "Back");
            return;
        }
        SetBgButtonText(_bgFootBack!, "Back to search");
        _bgTbSize!.Visibility = Visibility.Visible; _bgTbSources!.Visibility = Visibility.Visible;
        _bgTitle!.Text = f.Related is not null ? $"Related artwork: “{f.Query}”" : $"Backgrounds for “{f.Query}”";
        var parts = BgNativeSources.Where(f.Prov.ContainsKey).Select(s => BgProvText(f, f.Prov[s]));
        _bgNote!.Text = $"{BackgroundSearchRules.SizeName(f.Size)} · {string.Join(" · ", parts)}{game}"
            + (f.Hits.Count > 0 ? ". Sizes are the originals'; A previews full screen." : f.Prov.Values.All(p => p.State != "searching") ? ". Try other words, another size or source. Your background is unchanged." : "");
        // v1.83 few or no results at this size: one press lowers it (1440p / 4K → 1080p, 1080p → any size); results, focus and filters stay
        bool settled = f.Prov.Count > 0 && f.Prov.Values.All(p => p.State != "searching");
        bool few = !f.Poster && settled && f.Hits.Count < 8;
        var lower = BackgroundSearchRules.Lower(f.Size);
        _bgFootSize1440!.Visibility = few && lower is not null ? Visibility.Visible : Visibility.Collapsed;
        if (lower is { } lw) SetBgButtonText(_bgFootSize1440, $"Lower to {BackgroundSearchRules.SizeName(lw)}");
        _bgFootSizeAny!.Visibility = few && f.Hits.Count == 0 && f.Size is BgSize.P1440 or BgSize.P2160 ? Visibility.Visible : Visibility.Collapsed;
        var sg = f.Prov.GetValueOrDefault(BgSource.SteamGridDb);
        bool canChange = f.Sources.Contains(BgSource.SteamGridDb) && SgdbKeyAvailable && (f.Choices is { Count: > 1 } || sg?.State is "ok" or "none");
        _bgFootChange!.Visibility = canChange ? Visibility.Visible : Visibility.Collapsed;
        SetBgButtonText(_bgFootChange, sg?.State == "choose" ? "Choose SteamGridDB game" : "Change game");
        _bgFootMore!.Visibility = f.Prov.Values.Any(p => p.More && p.State == "ok") ? Visibility.Visible : Visibility.Collapsed;
        SetBgButtonText(_bgTbSize!, f.Poster ? $"Minimum size: {ShapeRules.MinName(f.Min)}" : $"Resolution: {BackgroundSearchRules.SizeName(f.Size)}");
        SetBgButtonText(_bgTbSources!, $"Sources: {BgSourcesText(f)}");
        if (BroaderOffer(f) is { } offer) { _bgTbBroad!.Visibility = Visibility.Visible; SetBgButtonText(_bgTbBroad, offer.Label); }
        else _bgTbBroad!.Visibility = Visibility.Collapsed;
        // the toolbar control that had focus may have been hidden (More results at the end): focus moves to a visible neighbour
        if (PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: false } gone && _bgToolbar!.IsAncestorOf(gone)) PadNavigator.SetFocus(_bgFootBack!);
    }

    /// <summary>The results page from scratch (<paramref name="rebuild"/>) or as it is; searching / empty / failed states are in its note line.</summary>
    private void ShowBgResults(bool rebuild, int focusIndex, bool keepFocus = false)
    {
        if (_bgFind is not { } f) return;
        EnsureBgResults();
        if (!BgResultsOpen && !keepFocus && !f.ResultsShown) _vm.SetStatus(""); // v1.55 no status from an earlier screen
        if (TvSheetOpen) CloseTvSheet("results", null);
        _bgRoot!.Visibility = Visibility.Visible;
        _bgResultsPage!.Visibility = Visibility.Visible; _bgChooserPage!.Visibility = Visibility.Collapsed;
        f.ResultsShown = true; f.View = "results";
        if (rebuild)
        {
            _bgThumbPending.Clear();
            _bgGrid!.Children.Clear();
            _bgCardsShown = 0;
            _bgScroll!.ScrollToTop();
        }
        AppendBgCards(f);
        UpdateBgResultsChrome(f);
        var cards = BgHitButtons();
        Button? target = cards.ElementAtOrDefault(Math.Clamp(focusIndex, 0, Math.Max(0, cards.Count - 1))) ?? _bgFootBack;
        var had = PadNavigator.FocusOf(this) as FrameworkElement;
        Dispatcher.BeginInvoke(() =>
        {
            if (keepFocus && had is { IsVisible: true } && _bgResultsPage!.IsAncestorOf(had)) { LoadVisibleBgThumbs(); QueueTvHints(); return; }
            if (BgResultsOpen && !BgChooserShown && target is { IsVisible: true }) { PadNavigator.SetFocus(target); RevealBgCard(target); }
            LoadVisibleBgThumbs(); QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Back to the results as they were (from the search sheet's Back to results).</summary>
    private void ShowBgResultsPage(BgFind f)
    {
        EnsureBgResults();
        if (TvSheetOpen) CloseTvSheet("results", null);
        if (_bgCardsShown > f.Hits.Count || _bgGrid!.Children.Count != _bgCardsShown) { _bgGrid!.Children.Clear(); _bgThumbPending.Clear(); _bgCardsShown = 0; }
        ResumeBgResults(f);
    }

    private List<Button> BgHitButtons() => _bgGrid?.Children.OfType<StackPanel>().Select(sp => sp.Children.OfType<Button>().FirstOrDefault()).OfType<Button>().ToList() ?? [];

    /// <summary>v1.52 cards for the results not drawn yet (results arrive per source; nothing already shown moves, so focus stays put).</summary>
    private void AppendBgCards(BgFind f)
    {
        if (_bgGrid is null) return;
        bool wasEmpty = _bgCardsShown == 0;
        for (int i = _bgCardsShown; i < f.Hits.Count; i++) _bgGrid.Children.Add(BgCard(f, f.Hits[i], i));
        int added = f.Hits.Count - _bgCardsShown;
        _bgCardsShown = f.Hits.Count;
        if (added <= 0) return;
        var buttons = BgHitButtons();
        for (int i = 0; i < buttons.Count; i++) AutomationProperties.SetName(buttons[i], BgCardName(f, i));
        Dispatcher.BeginInvoke(() =>
        {
            LoadVisibleBgThumbs();
            // the first results of a search take focus from the footer (where it waits while every source is still searching)
            if (f.FocusNewFrom is int from && BgResultsOpen && !BgChooserShown && BgHitButtons().ElementAtOrDefault(from) is { } fresh)
            {
                f.FocusNewFrom = null; // v1.55 More results: the first newly added image
                PadNavigator.SetFocus(fresh); RevealBgCard(fresh); QueueTvHints();
                Log.Info($"Find a background: More results → focus on the first new result ({from + 1} of {f.Hits.Count})");
            }
            else if (wasEmpty && BgResultsOpen && !BgChooserShown && (ReferenceEquals(PadNavigator.FocusOf(this), _bgFootBack) || PadNavigator.FocusOf(this) is null) && BgHitButtons().FirstOrDefault() is { } first)
            { PadNavigator.SetFocus(first); RevealBgCard(first); QueueTvHints(); }
        }, DispatcherPriority.Loaded);
    }

    private static string BgCardName(BgFind f, int i) => i < f.Hits.Count ? $"Background {i + 1} of {f.Hits.Count}, {f.Hits[i].Dimensions}, from {BgSourceLabel(f.Hits[i].Source)}" : "Background";

    private FrameworkElement BgCard(BgFind f, BgHit h, int i)
    {
        const double W = 336, H = 189;
        var img = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var face = new Grid { Background = DiscoverFaceBrush, ClipToBounds = true, Children = { img } };
        var b = new Button { Style = (Style)FindResource("TvRailCard"), Width = W, Height = H, Tag = "bghit", Content = face };
        AutomationProperties.SetName(b, BgCardName(f, i));
        b.Click += (_, _) => StartBgPreview(f, h, "results");
        // v1.52 the source and the original's size on every card (merged results)
        var cap = new TextBlock { FontSize = 17, Margin = new Thickness(2, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        cap.Inlines.Add(new System.Windows.Documents.Run(h.Dimensions) { FontWeight = FontWeights.SemiBold });
        cap.Inlines.Add(new System.Windows.Documents.Run($"  ·  {(h.Source == BgSource.File && f.LocalTitle is not null ? h.ProvenanceText : $"{BgSourceLabel(h.Source)} · {h.ProvenanceText}")}")); // v1.83 provenance
        cap.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        var card = new StackPanel { Width = W, Margin = new Thickness(0, 0, 28, 26), Children = { b, cap } };
        var client = BgClient; var cts = f.Cts;
        double dpi = VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1);
        // v1.51 on demand: the thumbnail is requested when the card comes near the visible part of the grid (LoadVisibleBgThumbs)
        _bgThumbPending[card] = () => _ = Task.Run(async () =>
        {
            await _bgThumbGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (cts?.IsCancellationRequested == true) return null;
                if (h.Source == BgSource.File || File.Exists(h.ThumbUrl)) return (ImageSource?)Art.LoadUpTo(h.ThumbUrl, (int)(W * dpi)); // v1.83 a local picture
                var r = await client.FetchAsync(h.ThumbUrl, 3_000_000, h.PageUrl, cts?.Token ?? default).ConfigureAwait(false);
                if (r.Bytes is null) return null;
                var bi = new BitmapImage();
                bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = (int)(W * dpi); bi.StreamSource = new MemoryStream(r.Bytes); bi.EndInit();
                bi.Freeze();
                return (ImageSource?)bi;
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or OperationCanceledException or FileFormatException or ArgumentException) { return null; }
            finally { _bgThumbGate.Release(); }
        }).ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result is { } s) img.Source = s; }, TaskScheduler.FromCurrentSynchronizationContext());
        return card;
    }

    /// <summary>v1.51 starts the thumbnails of cards within the visible rows and one screen below (scrolling brings the rest).</summary>
    private void LoadVisibleBgThumbs()
    {
        if (_bgScroll is null || _bgThumbPending.Count == 0 || !BgResultsOpen) return;
        double vh = _bgScroll.ViewportHeight > 0 ? _bgScroll.ViewportHeight : 900;
        int started = 0;
        foreach (var (card, load) in _bgThumbPending.ToList())
        {
            if (!card.IsLoaded || !_bgScroll.IsAncestorOf(card)) continue;
            double y = card.TransformToAncestor(_bgScroll).Transform(new Point()).Y;
            if (y < -card.ActualHeight - vh * 0.5 || y > vh * 2) continue;
            _bgThumbPending.Remove(card);
            load();
            started++;
        }
        if (started > 0) Log.Info($"Find a background: {started} thumbnail(s) requested ({_bgThumbPending.Count} waiting below)");
    }

    /// <summary>v1.52 B / Back on the results: to the SteamGridDB chooser when these are a chosen game's results, else to the search.</summary>
    private void BgResultsBack(BgFind f, string how)
    {
        if (f.SgdbPickedByUser && f.Choices is { Count: > 1 } && f.Sources.Contains(BgSource.SteamGridDb))
        {
            f.ResultsOffset = _bgScroll!.VerticalOffset;
            f.ResultsFocus = PadNavigator.FocusOf(this) as Button;
            ShowBgChooser(f, $"{how} from a chosen game's results");
            return;
        }
        CloseBgResults(how);
    }

    private void BgChooserBack(BgFind f, string how)
    {
        f.ChooserOffset = _bgChooserScroll!.VerticalOffset;
        Log.Info($"Find a background: chooser closed ({how}); back to search");
        CloseBgResults(how);
    }

    private void CloseBgResults(string how, bool reopenSheet = true)
    {
        if (_bgRoot is null || _bgRoot.Visibility != Visibility.Visible) return;
        if (_bgFind is { } f0 && !BgChooserShown) { f0.ResultsOffset = _bgScroll!.VerticalOffset; f0.ResultsFocus = PadNavigator.FocusOf(this) as Button; }
        _bgRoot.Visibility = Visibility.Collapsed;
        if (reopenSheet && _bgFind is { } f) f.ResultsShown = false; // the results stay (Back to results); sources still answering keep filling them
        Log.Info($"Find a background: results closed ({how})");
        if (reopenSheet && _bgFind is { LocalBack: { } lb }) { _bgFind = null; lb(); return; } // v1.83 a local set: back to the source picker
        if (reopenSheet && _bgFind is not null) RenderBgFind("go");
    }

    /// <summary>v1.52 Change game: the chooser from the list already known, else SteamGridDB is asked for the games of the text first.</summary>
    private async Task OpenBgChooserAsync(BgFind f, string how)
    {
        if (f.Choices is not { Count: > 1 })
        {
            var client = BgClient; var q = f.Query;
            BgSearchResult r;
            try { r = await Task.Run(() => client.SteamGridDbGamesAsync(q, f.Cts?.Token ?? default)); } catch (OperationCanceledException) { return; }
            if (_bgFind != f) return;
            if (r.Choices is { Count: > 0 } ch) f.Choices = ch;
            else { _vm.SetStatus(r.State switch { "nokey" or "badkey" => "SteamGridDB needs your API key (Settings › Integrations).", "offline" => "SteamGridDB couldn't be reached.", _ => $"SteamGridDB has no other games for “{q}”." }, error: r.State != "none"); return; }
        }
        f.ResultsOffset = _bgScroll!.VerticalOffset;
        f.ResultsFocus = PadNavigator.FocusOf(this) as Button;
        f.ChooserFocus ??= f.SgdbGameId;
        ShowBgChooser(f, how);
    }

    /// <summary>
    /// v1.52 the SteamGridDB game chooser: same-size poster cards (title and year under each, long names wrap; a text card of the same size
    /// when there is no cover), grouped strongest first and by year. A searches that game; B goes back to the search.
    /// </summary>
    private void ShowBgChooser(BgFind f, string how)
    {
        if (f.Choices is not { Count: > 0 } games) return;
        EnsureBgResults();
        if (TvSheetOpen) CloseTvSheet("chooser", null);
        _bgRoot!.Visibility = Visibility.Visible;
        _bgResultsPage!.Visibility = Visibility.Collapsed; _bgChooserPage!.Visibility = Visibility.Visible;
        f.View = "chooser";
        _bgChooserTitle!.Text = $"Which “{f.Query}”?";
        _bgChooserNote!.Text = $"SteamGridDB has {games.Count} games for this text. Choose the one whose artwork you want: best matches first, then by year.{(f.Sources.Count > 1 ? " Your other sources' results stay." : "")}";
        _bgChooserGrid!.Children.Clear();
        var ranked = BackgroundSearchRules.RankSgdbGames(games, f.Query);
        int lastBand = -1;
        Button? focus = null, first = null;
        var token = f.Cts?.Token ?? default;
        for (int i = 0; i < ranked.Count && i < 40; i++)
        {
            var (g, grp) = ranked[i];
            int band = grp == 0 ? 0 : grp <= 2 ? 1 : 2;
            if (band != lastBand)
            {
                var head = new TextBlock { Text = band switch { 0 => "Best matches", 1 => "Other editions", _ => "Other games" }, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, lastBand < 0 ? 0 : 6, 0, 14) };
                head.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                _bgChooserGrid.Children.Add(head);
                lastBand = band;
            }
            var card = BgChooserCard(f, g, i, ranked.Count, token);
            _bgChooserGrid.Children.Add(card);
            var b = (Button)((StackPanel)card).Children[0];
            first ??= b;
            if (f.ChooserFocus == g.Id) focus = b;
        }
        SizeBgChooserHeadings();
        Log.Info($"Find a background: SteamGridDB chooser ({how}): {string.Join(", ", ranked.Take(12).Select(x => $"{x.Game.Name} ({x.Game.Year?.ToString() ?? "?"}) g{x.Group}"))}{(ranked.Count > 12 ? ", …" : "")}");
        var target = focus ?? first;
        Dispatcher.BeginInvoke(() =>
        {
            if (!BgChooserShown) return;
            SizeBgChooserHeadings();
            _bgChooserScroll!.ScrollToVerticalOffset(f.ChooserOffset);
            if (target is not null) { PadNavigator.SetFocus(target); RevealBgCard(target); }
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private FrameworkElement BgChooserCard(BgFind f, SgdbGame g, int i, int n, CancellationToken token)
    {
        const double W = 180, H = 270;
        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var placeholder = new TextBlock { Text = g.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        var face = new Grid { Background = DiscoverFaceBrush, ClipToBounds = true, Children = { placeholder, img } };
        var b = new Button { Style = (Style)FindResource("TvRailCard"), Width = W, Height = H, Tag = "bgchoice", Content = face };
        AutomationProperties.SetName(b, $"{g.Name}{(g.Year is int y0 ? $" ({y0})" : "")}, SteamGridDB game {i + 1} of {n}");
        b.Click += (_, _) => ChooseBgSgdbGame(f, g);
        var name = new TextBlock { Text = g.Name, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 3 * 25,
            LineHeight = 25, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(2, 10, 2, 0), IsHitTestVisible = false };
        name.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var year = new TextBlock { Text = g.Year is int y ? y.ToString() : "Year unknown", FontSize = 17, Margin = new Thickness(2, 2, 2, 0), IsHitTestVisible = false };
        year.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        // the caption has a fixed height, so every row of posters lines up whatever the name's length
        var caption = new StackPanel { Height = 3 * 25 + 10 + 26, Children = { name, year }, IsHitTestVisible = false };
        var card = new StackPanel { Width = W, Margin = new Thickness(0, 0, 30, 22), Children = { b, caption } };
        if (_sgdbPosters.TryGetValue(g.Id, out var cached)) { if (cached is not null) { img.Source = cached; placeholder.Visibility = Visibility.Hidden; } }
        else
        {
            var client = BgClient;
            double dpi = VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1);
            _ = Task.Run(async () =>
            {
                await _bgThumbGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var url = await client.SteamGridDbPosterAsync(g.Id, token).ConfigureAwait(false);
                    if (url is null) return null;
                    var r = await client.FetchAsync(url, 4_000_000, null, token).ConfigureAwait(false);
                    if (r.Bytes is null) return null;
                    var bi = new BitmapImage();
                    bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.DecodePixelWidth = (int)(W * dpi); bi.StreamSource = new MemoryStream(r.Bytes); bi.EndInit();
                    bi.Freeze();
                    return (ImageSource?)bi;
                }
                catch (Exception ex) when (ex is NotSupportedException or IOException or OperationCanceledException or FileFormatException or ArgumentException) { return null; }
                finally { _bgThumbGate.Release(); }
            }, token).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                _sgdbPosters[g.Id] = t.Result;
                if (t.Result is { } src) { img.Source = src; placeholder.Visibility = Visibility.Hidden; }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        return card;
    }

    /// <summary>A game chosen in the chooser: only SteamGridDB is asked again; the other sources' results stay where they are.</summary>
    private void ChooseBgSgdbGame(BgFind f, SgdbGame g)
    {
        f.ChooserOffset = _bgChooserScroll!.VerticalOffset;
        f.ChooserFocus = g.Id;
        f.SgdbGameId = g.Id; f.SgdbGameName = g.Name; f.SgdbGameYear = g.Year; f.SgdbPickedByUser = true;
        Log.Info($"Find a background: SteamGridDB game chosen: {g.Name} ({g.Year?.ToString() ?? "year unknown"}, id {g.Id})");
        _ = RunBgSearch(append: false, only: BgSource.SteamGridDb);
    }

    /// <summary>B / Esc go back one step (results → chooser or search; chooser → search); A opens the focused card; the D-pad moves over the
    /// page. v1.55 results: the toolbar sits above the grid — Up from the top row, ≡ (Menu) or Tab reach it from any card; Down (or ≡ / Tab
    /// again) returns to the card it came from.</summary>
    private bool HandleBgResultsPad(NavCommand cmd)
    {
        if (!BgResultsOpen || _bgFind is not { } f) return false;
        var page = BgChooserShown ? _bgChooserPage! : _bgResultsPage!;
        var grid = BgChooserShown ? _bgChooserGrid! : _bgGrid!;
        var bar = BgChooserShown ? (Panel)_bgChooserFooter! : _bgToolbar!;
        var cur = PadNavigator.FocusOf(this) as FrameworkElement;
        switch (cmd)
        {
            case NavCommand.Back: if (BgChooserShown) BgChooserBack(f, "B"); else BgResultsBack(f, "B"); break;
            case NavCommand.Accept: if (cur is Button fb && page.IsAncestorOf(fb)) PadNavigator.Activate(fb); break;
            case NavCommand.Window:
                if (cur is not null && bar.IsAncestorOf(cur)) BgToGrid(grid);
                else BgToToolbar(bar, cur, grid, "≡");
                break;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                if (cur is null || !page.IsAncestorOf(cur))
                {
                    if ((PadNavigator.Collect(grid, null).FirstOrDefault() ?? PadNavigator.Collect(bar, null).FirstOrDefault()) is FrameworkElement first) PadNavigator.SetFocus(first);
                    break;
                }
                if (grid.IsAncestorOf(cur))
                {
                    if (PadNavigator.Move(grid, cmd, null, (_, _) => { }) is FrameworkElement moved) { _bgLastGridFocus = moved; RevealBgCard(moved); }
                    else if (cmd == NavCommand.Up && !BgChooserShown) BgToToolbar(bar, cur, grid, "Up");
                    else if (cmd == NavCommand.Down && BgChooserShown && PadNavigator.Collect(bar, null).FirstOrDefault() is FrameworkElement footFirst) { _bgLastGridFocus = cur; PadNavigator.SetFocus(footFirst); }
                }
                else if (bar.IsAncestorOf(cur))
                {
                    var row = PadNavigator.Collect(bar, null);
                    if (cmd is NavCommand.Left or NavCommand.Right) { if (WrapLineStep(row, cur, cmd == NavCommand.Right ? 1 : -1) is { } step) PadNavigator.SetFocus(step); }
                    else if (WrapLineMove(row, cur, cmd == NavCommand.Up ? -1 : 1) is { } line) PadNavigator.SetFocus(line);
                    else if (cmd == NavCommand.Down && !BgChooserShown) BgToGrid(grid);
                    else if (cmd == NavCommand.Up && BgChooserShown) BgToGrid(grid);
                    if (PadNavigator.FocusOf(this) is FrameworkElement now && bar.IsAncestorOf(now)) _bgLastToolbarFocus = now;
                }
                else if (PadNavigator.Move(page, cmd, null) is FrameworkElement moved2) RevealBgCard(moved2);
                break;
        }
        QueueTvHints();
        return true;
    }

    private void BgToToolbar(Panel bar, FrameworkElement? from, Panel grid, string how)
    {
        if (from is not null && grid.IsAncestorOf(from)) _bgLastGridFocus = from;
        var row = PadNavigator.Collect(bar, null);
        var to = _bgLastToolbarFocus is { IsVisible: true } last && row.Contains(last) ? last : row.FirstOrDefault();
        if (to is null) return;
        PadNavigator.SetFocus(to);
        Log.Info($"Find a background: toolbar ({how}) → {PadNavigator.DescribeFocus(this)}");
    }

    private void BgToGrid(Panel grid)
    {
        var to = _bgLastGridFocus is { IsVisible: true } last && grid.IsAncestorOf(last) ? last : PadNavigator.Collect(grid, null).FirstOrDefault();
        if (to is null) return;
        PadNavigator.SetFocus(to); RevealBgCard(to);
    }

    /// <summary>v1.55 Tab on the results: toolbar ⇄ grid (the keyboard path to the toolbar).</summary>
    private bool BgResultsKey(System.Windows.Input.Key key)
    {
        if (!BgResultsOpen || TvSheetOpen || OskOpen || BgPreviewOpen) return false;
        if (key != System.Windows.Input.Key.Tab) return false;
        HandleBgResultsPad(NavCommand.Window);
        return true;
    }

    /// <summary>v1.55 what Broader search offers: fewer words when the title has a shorter form, and the weak matches a source hid.</summary>
    private (string Label, string Note)? BroaderOffer(BgFind f)
    {
        if (f.Poster) return null;
        var broad = ImageSearch.BroaderTitle(f.DefaultQuery, f.Vn);
        bool fewer = broad is not null && !string.Equals(broad, f.Query, StringComparison.OrdinalIgnoreCase);
        int weak = f.Broader ? 0 : f.Prov.Values.Sum(p => p.Weak);
        if (!fewer && weak == 0) return null;
        return (fewer ? $"Broader search: “{broad}”" : $"Broader search: {weak} weak match{(weak == 1 ? "" : "es")}",
            fewer ? "Fewer words: more results, some of other titles" : "Wallpaper Abyss results that don't name the title (often other works)");
    }

    private void RunBroaderSearch(BgFind f, string how)
    {
        var broad = ImageSearch.BroaderTitle(f.DefaultQuery, f.Vn);
        if (broad is not null && !string.Equals(broad, f.Query, StringComparison.OrdinalIgnoreCase)) { f.Query = broad; ResetBgSgdbGame(f); f.WebQuery = null; foreach (var p in f.Prov.Values) p.Tag = null; }
        f.Broader = true;
        Log.Info($"Find a background: broader search '{f.Query}' ({how}; weak matches kept)");
        _ = RunBgSearch(append: false);
    }

    /// <summary>v1.55 Resolution straight from the results: the same text, sources and shape, searched again at the chosen size.</summary>
    private void OpenBgResolutionSheet(BgFind f)
    {
        var anchor = _bgTbSize!;
        if (f.Poster)
        {
            var mrows = ShapeRules.PosterMins.Select(m => new SheetRow(null, false, ShapeRules.MinName(m), f.Min == m, ShapeRules.MinName(m), () =>
            { if (f.Min == m) { BgBackToToolbar(anchor); return; } f.Min = m; Log.Info($"Find a poster: minimum size → {ShapeRules.MinName(m)} (results)"); _ = RunBgSearch(append: false); BgBackToToolbar(anchor); })
            { Key = $"m{m.W}", SavedText = "Chosen" }).ToList();
            OpenTvSheet("Minimum size", "Searched again with the same text and sources", mrows, anchor, "results min size", focusKey: $"m{f.Min.W}", onCancel: () => BgBackToToolbar(anchor), width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true);
            return;
        }
        var rows = new[] { BgSize.Any, BgSize.P1440, BgSize.P2160 }.Select(z => new SheetRow(null, false, BackgroundSearchRules.SizeName(z), f.Size == z, BackgroundSearchRules.SizeName(z), () =>
        {
            if (f.Size == z) { BgBackToToolbar(anchor); return; }
            Log.Info($"Find a background: resolution → {BackgroundSearchRules.SizeName(z)} from the results ('{f.Query}', {BgSourcesText(f)})");
            f.Size = z;
            _ = RunBgSearch(append: false);
            BgBackToToolbar(anchor);
        }) { Key = z.ToString(), SavedText = "Chosen", Note = BgSizeNote(z) }).ToList();
        OpenTvSheet("Resolution", "Searched again with the same text and sources", rows, anchor, "results resolution", focusKey: f.Size.ToString(), onCancel: () => BgBackToToolbar(anchor),
            width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true);
    }

    /// <summary>v1.55 Sources straight from the results: tick sources, then Apply. A source turned off loses only its own results; one
    /// turned on is searched alone; the other sources' results stay. B leaves the sources as they were.</summary>
    private void OpenBgResultsSources(BgFind f, HashSet<BgSource>? pending, string? focusKey)
    {
        var anchor = _bgTbSources!;
        var picked = pending ?? new HashSet<BgSource>(f.Sources);
        var rows = new List<SheetRow>();
        foreach (var src in BgNativeSources)
        {
            var s0 = src;
            bool needsKey = (s0 == BgSource.SteamGridDb && !SgdbKeyAvailable) || (s0 == BgSource.AlphaCoders && !AcKeyAvailable);
            rows.Add(new SheetRow(null, false, BgSourceLabel(s0), picked.Contains(s0), $"{BgSourceLabel(s0)} source", () =>
            {
                if (picked.Contains(s0) && picked.Count == 1) { _vm.SetStatus("Keep at least one source."); OpenBgResultsSources(f, picked, s0.ToString()); return; }
                if (!picked.Remove(s0)) picked.Add(s0);
                OpenBgResultsSources(f, picked, s0.ToString());
            }) { Key = s0.ToString(), Stay = true, SavedText = "On", Note = needsKey ? "Needs your API key (Settings › Integrations)" : null });
        }
        rows.Add(new(null, false, "Apply", false, "Apply sources", () => ApplyBgResultsSources(f, picked)) { Primary = true, Key = "apply", Glyph = MenuGlyphs.Search, Note = string.Join(", ", BgNativeSources.Where(picked.Contains).Select(BgSourceLabel)) });
        OpenTvSheet("Sources", "Results from sources you keep stay", rows, anchor, "results sources", focusKey: focusKey ?? "apply", onCancel: () => BgBackToToolbar(anchor),
            width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true);
    }

    private void ApplyBgResultsSources(BgFind f, HashSet<BgSource> picked)
    {
        var removed = f.Sources.Where(x => !picked.Contains(x)).ToList();
        var added = picked.Where(x => !f.Sources.Contains(x)).ToList();
        f.Sources = new HashSet<BgSource>(picked);
        _bgLastSources[f.Vn] = new HashSet<BgSource>(f.Sources);
        Log.Info($"Find a background: sources → {BgSourcesText(f)} from the results (off: {string.Join(", ", removed.Select(BgSourceLabel))}; on: {string.Join(", ", added.Select(BgSourceLabel))}); '{f.Query}' kept");
        bool rebuild = false;
        foreach (var r in removed)
        {
            if (f.Prov.Remove(r, out var old)) old.Cts?.Cancel();
            if (f.Hits.RemoveAll(h => h.Source == r) > 0) rebuild = true;
        }
        if (rebuild) ShowBgResults(rebuild: true, focusIndex: 0, keepFocus: false);
        foreach (var a in added) _ = RunBgSearch(append: false, only: a);
        if (added.Count == 0) UpdateBgResultsChrome(f);
        BgBackToToolbar(_bgTbSources!);
    }

    private void BgBackToToolbar(Button anchor)
    {
        if (TvSheetOpen) CloseTvSheet("results toolbar", null);
        Dispatcher.BeginInvoke(() =>
        {
            if (!BgResultsOpen || BgChooserShown) return;
            if (anchor.IsVisible) { PadNavigator.SetFocus(anchor); _bgLastToolbarFocus = anchor; }
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private static void RevealBgCard(FrameworkElement button)
    {
        if (button.Parent is FrameworkElement card && card is StackPanel)
            card.BringIntoView(new Rect(-8, -8, card.ActualWidth + 16, card.ActualHeight + 16));
        else button.BringIntoView();
    }

    /// <summary>Back from a preview (or the web panel): the same grid (query, sources, size, loaded thumbnails), scroll position and focused card.</summary>
    private void ResumeBgResults(BgFind f)
    {
        EnsureBgResults();
        _bgRoot!.Visibility = Visibility.Visible;
        _bgResultsPage!.Visibility = Visibility.Visible; _bgChooserPage!.Visibility = Visibility.Collapsed;
        f.View = "results"; f.ResultsShown = true;
        AppendBgCards(f); // results that arrived meanwhile
        UpdateBgResultsChrome(f);
        Dispatcher.BeginInvoke(() =>
        {
            if (_bgFind != f || !BgResultsOpen) return;
            _bgScroll!.ScrollToVerticalOffset(f.ResultsOffset);
            if (f.ResultsFocus is { IsVisible: true } button && _bgResultsPage.IsAncestorOf(button)) PadNavigator.SetFocus(button);
            else if ((BgHitButtons().FirstOrDefault() ?? _bgFootBack) is { } fb) PadNavigator.SetFocus(fb);
            LoadVisibleBgThumbs();
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void ResetBgToAutomatic(EntryViewModel vm)
    {
        if (string.IsNullOrEmpty(vm.Model.BackgroundFile)) return;
        S.Store.RemoveArt(vm.Id, ArtKind.Background);
        vm.Model.BackgroundFile = null; vm.Model.BackgroundFraming = null;
        SaveBgSource(vm.Id, null);
        vm.Refresh();
        SaveLibrary();
        _heroKey = null; UpdateTvArt();
        if (GsDetailsOpen) { _gdBackFor = null; ShowGdBackdrop(); }
        Log.Info($"Find a background: '{vm}' back to the automatic background");
        _vm.SetStatus($"\"{vm.Title}\" uses its automatic background again.");
        if (_bgFind is { } f) { var back = f.Back; _bgFind = null; back(); }
    }

    /// <summary>Where each applied background came from (attribution), next to the library; removed with the background.</summary>
    private void SaveBgSource(Guid id, BgHit? h, (int W, int H)? actual = null)
    {
        var path = Path.Combine(S.Paths.Root, "background-sources.json");
        try
        {
            var d = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path)) ?? new() : new();
            if (h is null) d.Remove(id.ToString());
            else d[id.ToString()] = JsonSerializer.SerializeToElement(new
            {
                source = h.SourceName, page = h.PageUrl, original = h.Source == BgSource.File ? Path.GetFileName(h.OriginalUrl) : h.OriginalUrl.StartsWith("data:", StringComparison.Ordinal) ? "data link" : h.OriginalUrl,
                credit = h.Credit, width = actual?.W ?? h.Width, height = actual?.H ?? h.Height, appliedUtc = DateTime.UtcNow,
            });
            File.WriteAllText(path, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Warn($"Find a background: source not recorded ({ex.Message})"); }
    }

    /// <summary>Previews never pile up: everything in cache\bgsearch except the one being shown is removed.</summary>
    private void CleanBgPreviews(string? keep)
    {
        try
        {
            if (!Directory.Exists(BgCacheDir)) return;
            foreach (var p in Directory.EnumerateFiles(BgCacheDir))
                if (!string.Equals(p, keep, StringComparison.OrdinalIgnoreCase) && !BgPreview.Values.Contains(p, StringComparer.OrdinalIgnoreCase)) TryDelete(p);
        }
        catch (IOException) { }
    }

    private static void TryDelete(string p) { try { File.Delete(p); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    private static string Sanitize(string s) => new(s.Where(char.IsLetterOrDigit).Take(40).ToArray());
}
