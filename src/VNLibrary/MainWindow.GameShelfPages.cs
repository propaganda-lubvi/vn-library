using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Input;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.45 Game Shelf's Want to play and Discover tabs: one page in TvPages (the header and footer stay). Want to play shows the saved
/// games (installed or not); Discover searches the game catalog (no ranking yet) with Details and Save to Want to play. Posters use
/// the rail card style; covers load from the catalog cache off the UI thread. Controller, mouse and keyboard work the same way:
/// D-pad / arrows move, A / Enter / click opens Details, X (menu key) the poster's actions, B / Esc goes back up.
/// </summary>
public partial class MainWindow
{
    /// <summary>A poster on a Game Shelf page.</summary>
    private sealed class GsCard : ObservableObject
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public int? Year { get; init; }
        public string? Note { get; init; }
        public string? CoverUrl { get; set; }
        public GameHit? Hit { get; init; }
        private ImageSource? _cover;
        public ImageSource? Cover { get => _cover; set => Set(ref _cover, value); }
        /// <summary>v1.48 the cover's edge colours (top, bottom), for wide art drawn whole in a portrait tile.</summary>
        public (Color Top, Color Bottom)? Edges { get; set; }
        /// <summary>v1.52 a cover the user chose: it keeps the v1.48 fill (up to 16% cropped) and is never swapped for a portrait variant.</summary>
        public bool CustomCover { get; set; }
        /// <summary>v1.49 a Series card's own second line ("2024 · Remake"); else year · badge.</summary>
        public string? LineText { get; init; }
        public string Line => LineText ?? string.Join(" · ", new[] { Year?.ToString(), Badge }.Where(x => !string.IsNullOrEmpty(x)));
        /// <summary>v1.49 extra words for screen readers (a Series card's relation).</summary>
        public string? Spoken { get; init; }
        public string? Badge { get; set; }
        public string Label => Year is int y ? $"{Title} ({y})" : Title;
    }

    private const double GsCardW = 208, GsCardH = 312, GsGap = 30;
    private TvTab? _gsTab;
    private Grid? _gsRoot;
    private TextBlock? _gsTitle, _gsNote;
    private StackPanel? _gsBar;
    private TextBox? _gsSearch;
    private WrapPanel? _gsGrid;
    private ScrollViewer? _gsScroll;
    private List<GameHit> _gsResults = new();
    private string _gsQuery = "";
    private bool _gsBusy;
    private CancellationTokenSource? _gsCts;
    private readonly Dictionary<TvTab, string?> _gsFocusId = new();
    private readonly Dictionary<string, GsCard> _gsCards = new();
    /// <summary>The Want to play page was opened from My Profile's tile: B at its top level goes back there.</summary>
    private bool _gsFromProfile;

    private bool GsPageShown => _gsTab is not null && _gsRoot is { Visibility: Visibility.Visible };
    private string GsWantTabText() => _gdoc.Want.Count == 0 ? "Want to play" : $"Want to play ({_gdoc.Want.Count})";

    private void EnsureGsPage()
    {
        if (_gsRoot is not null) return;
        _gsRoot = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_gsRoot, "Game Shelf page");
        _gsRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _gsRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _gsRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var head = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        _gsTitle = new TextBlock { FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 46, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _gsTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gsNote = new TextBlock { FontSize = 21, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        _gsNote.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        head.Children.Add(_gsTitle); head.Children.Add(_gsNote);
        // v1.55 the heading and its explanation on one compact high-contrast surface (they faded into a bright wallpaper)
        var headBox = new Border { Child = head, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(18), Padding = new Thickness(26, 10, 30, 14), Margin = new Thickness(-26, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x0D, 0x0F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1) };
        AutomationProperties.SetName(headBox, "Game Shelf page heading");
        _gsRoot.Children.Add(headBox);
        _gsBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 6) };
        Grid.SetRow(_gsBar, 1); _gsRoot.Children.Add(_gsBar);
        _gsSearch = new TextBox { Style = (Style)FindResource("TvSearch"), Tag = "gssearch", Width = 620, FontSize = 23, Padding = new Thickness(56, 0, 16, 0) };
        AutomationProperties.SetName(_gsSearch, "Search the game catalog");
        _gsSearch.TextChanged += (_, _) => { if (_gsSearchClearX is { } cx) cx.Visibility = _gsSearch.Text.Length > 0 || _gsQuery.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }; // v1.52
        _gsSearch.Padding = new Thickness(56, 0, 60, 0); // v1.52 room for the clear ×
        _gsScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-24, 6, -24, 0) };
        _gsGrid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 16, 24, 40) };
        _gsScroll.Content = _gsGrid;
        EnableMouseDragScroll(_gsScroll, "Game Shelf page", vertical: true); // v1.53 Want to play / Discover grids
        Grid.SetRow(_gsScroll, 2); _gsRoot.Children.Add(_gsScroll);
        TvPages.Children.Add(_gsRoot);
        Grid.SetRowSpan(_gsRoot, Math.Max(1, TvPages.RowDefinitions.Count));
        Grid.SetColumnSpan(_gsRoot, Math.Max(1, TvPages.ColumnDefinitions.Count));
        Panel.SetZIndex(_gsRoot, Panel.GetZIndex(TvDiscoverPage));
    }

    /// <summary>Shows Want to play or Discover (Game Shelf).</summary>
    private void ShowGsPage(TvTab tab, string how)
    {
        EnsureGsPage();
        var from = CurrentTvTab;
        if (from != tab || !GsPageShown) MarkTvPageCut($"Game Shelf {TvTabName(from)} → {TvTabName(tab)}"); // v1.74.1
        if (TvDetailsOpen) CloseTvDetails("page changed", refocus: false, animate: false);
        if (TvCollectionsOpen) CloseTvCollectionsPage(refocus: false);
        if (DiscoverOpen) HideDiscoverPage();
        if (_tvPage != LibraryPage.Library) { _tvPage = LibraryPage.Library; } // the VN pages under it stay quiet (Want to read never loads)
        _tvColSub = false;
        if (_gsTab is { } prev && GsFocusedCard() is { } fc) _gsFocusId[prev] = fc.Id;
        _gsTab = tab;
        _gsRoot!.Visibility = Visibility.Visible;
        BuildGsPage();
        UpdateTvEmptyStates();
        UpdateTvTabs();
        if (from != CurrentTvTab)
        {
            Log.Info($"TV Mode: Game Shelf {TvTabName(CurrentTvTab)} ({how})");
            // v1.74.1 an immediate switch (no page-layer fade: see MarkTvPageCut)
        }
        Dispatcher.BeginInvoke(() => { if (GsPageShown && !GsDetailsOpen && !OverlayOpen) GsRestoreFocus(null); }, DispatcherPriority.Loaded);
    }

    private void HideGsPage()
    {
        if (_gsTab is { } t && GsFocusedCard() is { } fc) _gsFocusId[t] = fc.Id;
        _gsTab = null;
        _gsFromProfile = false;
        if (_gsRoot is not null) _gsRoot.Visibility = Visibility.Collapsed;
        GsArtRelease("page closed"); // v1.50
    }

    private GsCard? GsFocusedCard() => (PadNavigator.FocusOf(this) as FrameworkElement)?.DataContext as GsCard;

    private void BuildGsPage()
    {
        if (_gsRoot is null || _gsTab is null) return;
        // v1.52 a bar button that had focus (Search while a search runs, Clear search) keeps it across the rebuild: before, focus
        // dropped off the page while "Searching…" showed, and B offered Exit TV Mode
        string? barFocus = PadNavigator.FocusOf(this) is FrameworkElement ff && _gsBar!.IsAncestorOf(ff) && ff.Tag is string bt && bt != "gssearch" ? bt : null;
        _gsBar!.Children.Clear();
        _gsGrid!.Children.Clear();
        if (_gsTab == TvTab.Want)
        {
            _gsTitle!.Text = "Want to play";
            int linked = _gdoc.Want.Count(w => GameShelfRules.EntryFor(w, GameVms.Select(v => v.Model), AllGameMeta) is not null);
            _gsNote!.Text = _gdoc.Want.Count == 0
                ? "Nothing saved yet. Find games on Discover and save them here: no installation needed."
                : $"{_gdoc.Want.Count} saved · {linked} installed. A opens Details, where a saved game can be linked to its executable.";
            _gsBar.Children.Add(GsBarButton("Search the catalog", MenuGlyphs.Search, "gsfind", () => { GoTvTab(TvTab.Discover, "Want to play › Search"); FocusGsSearch(); }, primary: _gdoc.Want.Count == 0));
            _gsBar.Children.Add(GsBarButton("Add by hand…", MenuGlyphs.Edit, "gsmanual", () => AddManualWantGame("Want to play")));
            if (!MutedOn) // v1.61.2 Muted: Sync from phone is the header's phone icon, View is in Filters
            {
            _gsBar.Children.Add(GsBarButton(_gsSyncRunning ? "Syncing…" : "Sync from phone", MenuGlyphs.Phone, "gssync", () => _ = GameShelfSyncNowAsync("Want to play › Sync from phone"))); // v1.46
            Button? viewB = null; // v1.56 View: Grid / Wallpaper (Want to play, kept per shelf)
            viewB = GsBarButton($"View: {PageView("Want")}", "\uEB9F", "gsview", () => OpenPageViewSheet("Want", viewB!));
            AutomationProperties.SetName(viewB, $"Want to play view: {PageView("Want")}");
            _gsBar.Children.Add(viewB);
            } // v1.61.2
            foreach (var w in _gdoc.Want)
            {
                var entry = GameShelfRules.EntryFor(w, GameVms.Select(v => v.Model), AllGameMeta);
                var card = GsCardFor(w.Id, w.Title, w.Year, w.Note, w.CoverUrl, null, w.CoverFile);
                card.Badge = entry is Guid eg && SteamViewGame(eg) is { Installed: false } ? "On Steam" : entry is Guid ng && GameVms.FirstOrDefault(v => v.Id == ng) is { } nvm && HasNoLaunch(nvm.Model) ? "In Library" : entry is not null ? "Installed" : w.Origin == "phone" ? "From phone" : null; // v1.48
                _gsGrid.Children.Add(BuildGsCard(card));
            }
        }
        else
        {
            _gsTitle!.Text = "Discover games";
            _gsNote!.Text = _gsBusy ? $"Searching for “{_gsQuery}”…"
                : _gsQuery.Length == 0 ? (PhoneInbox.Connected ? "Search the IGDB game catalog (through your phone inbox service). Save what you find to Want to play."
                    : "Search the game catalog: Steam, GOG, and Wikidata for older PC games (IGDB needs Add from phone). Save what you find to Want to play.")
                : _gsResults.Count == 0 && S.Catalog.LastSearchUnreachable ? "The game catalog couldn't be reached (no connection?). Saved games and their details still work; you can add a game by hand."
                : _gsResults.Count == 0 ? $"Nothing found for “{_gsQuery}”. Try another spelling, or add the game by hand."
                : $"{_gsResults.Count} result{(_gsResults.Count == 1 ? "" : "s")} for “{_gsQuery}”{GsSourceNote()}. Games that share a title show their year.";
            var host = new Grid { Width = 620, Height = 62, Margin = new Thickness(0, 0, 14, 0) };
            bool hadFocus = _gsSearch!.IsKeyboardFocusWithin; // v1.46 moving the box to the new bar drops its focus: give it back
            if (_gsSearch.Parent is Panel old) old.Children.Remove(_gsSearch);
            _gsSearch.Text = _gsQuery;
            host.Children.Add(_gsSearch);
            if (hadFocus) FocusGsSearch();
            var icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = MenuGlyphs.Search, FontSize = 22, Margin = new Thickness(20, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            host.Children.Add(icon);
            // v1.52 a clear "×" inside a filled field (mouse), and Clear search in the bar (controller and keyboard)
            var x = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "gsclearx", Width = 46, Height = 46, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0), Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Clear search",
                Content = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 16 },
                Visibility = _gsSearch.Text.Length > 0 || _gsQuery.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
            AutomationProperties.SetName(x, "Clear search text");
            x.Click += (_, _) => ClearGsSearch("× in the field");
            host.Children.Add(x);
            _gsSearchClearX = x;
            _gsBar.Children.Add(host);
            _gsBar.Children.Add(GsBarButton("Search", MenuGlyphs.Search, "gsgo", () => RunGsSearch(_gsSearch.Text, "Search button"), primary: true));
            if (_gsQuery.Length > 0) _gsBar.Children.Add(GsBarButton("Clear search", "", "gsclear", () => ClearGsSearch("Clear search button")));
            _gsBar.Children.Add(GsBarButton("Add by hand…", MenuGlyphs.Edit, "gsmanual", () => AddManualWantGame("Discover")));
            if (_gsQuery.Length == 0 && _gdoc.RecentSearches.Count > 0)
                foreach (var r in _gdoc.RecentSearches.Take(4))
                {
                    var q = r;
                    _gsBar.Children.Add(GsBarButton(q, "", "gsrecent", () => RunGsSearch(q, "recent search"), quiet: true));
                }
            foreach (var h in _gsResults)
            {
                var card = GsCardFor(h.Id, h.Title, h.Year, h.Note, h.CoverUrl, h, CachedCoverFile(h.Id));
                card.Badge = GameEntryForHit(h.Id, h) is not null ? "In library" // v1.47 by any id, or title + year
                    : (GameWant(h.Id) ?? GameShelfRules.WantFor(h.Id, h.AlsoIds, h.Title, h.Year, _gdoc.Want)) is not null ? "Saved" : null;
                _gsGrid.Children.Add(BuildGsCard(card));
            }
        }
        if (MutedOn) // v1.61.2 a short status line on light shading instead of the heading card
        {
            int lk = _gsTab == TvTab.Want ? _gdoc.Want.Count(w => GameShelfRules.EntryFor(w, GameVms.Select(v => v.Model), AllGameMeta) is not null) : 0;
            _gsNote!.Text = GsMutedNote(lk);
        }
        StyleGsHead(MutedOn);
        if (barFocus is not null)
        {
            var again = _gsBar.Children.OfType<FrameworkElement>().FirstOrDefault(b => b.Tag as string == barFocus && b.Focusable);
            if (again is not null) PadNavigator.SetFocus(again); else if (_gsTab == TvTab.Discover) FocusGsSearch(); else GsRestoreFocus(null);
            Log.Info($"Game Shelf: bar rebuilt, focus kept on {(again is not null ? barFocus : "the search field")}");
        }
    }

    /// <summary>v1.47 which catalog answered: IGDB, or the keyless sources (and why).</summary>
    private string GsSourceNote() => S.Catalog.LastSource switch
    {
        "IGDB" => " from IGDB",
        _ => S.Catalog.LastIgdbState switch
        {
            "no_match" => " (IGDB has no match: Steam, GOG and Wikidata)",
            "not_configured" => " (IGDB isn't set up on the phone inbox service: Steam, GOG and Wikidata)",
            "invalid_credentials" => " (IGDB refused the service's credentials: Steam, GOG and Wikidata)",
            "unavailable" => " (IGDB couldn't be reached: Steam, GOG and Wikidata)",
            _ => " from Steam, GOG and Wikidata",
        },
    };

    private Button GsBarButton(string text, string glyph, string tag, Action run, bool primary = false, bool quiet = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 19, Margin = new Thickness(0, 1, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        ic.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        row.Children.Add(ic);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Style = (Style)FindResource(primary ? "TvAccentButton" : quiet ? "TvQuietButton" : "TvButton"), Tag = tag, Content = row, Height = 62, FontSize = 21, Padding = new Thickness(24, 0, 26, 0), Margin = new Thickness(0, 0, 14, 0) };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => run();
        return b;
    }

    private GsCard GsCardFor(string id, string title, int? year, string? note, string? coverUrl, GameHit? hit, string? coverFile)
    {
        var card = new GsCard { Id = id, Title = title, Year = year, Note = note, CoverUrl = coverUrl, Hit = hit };
        LoadGsCover(card, coverFile);
        return card;
    }

    /// <summary>The cached cover, else downloaded into the game's cache folder; decoded off the UI thread.</summary>
    private void LoadGsCover(GsCard card, string? coverFile)
    {
        var root = S.Paths.Root; var store = S.Games; var catalog = S.Catalog;
        var file = coverFile is not null ? S.Paths.ResolveArt(coverFile) : null;
        var hit = card.Hit; var id = card.Id; var url = card.CoverUrl;
        var alsoIds = hit?.AlsoIds;
        _ = Task.Run(async () => await LoadGsCoverFile().ConfigureAwait(false)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } r) { card.CustomCover = r.Custom; card.Edges = r.Edges; card.Cover = r.Bmp; }
        }, TaskScheduler.FromCurrentSynchronizationContext());

        async Task<(System.Windows.Media.Imaging.BitmapSource Bmp, (Color Top, Color Bottom) Edges, bool Custom)?> LoadGsCoverFile()
        {
            if (file is null || !File.Exists(file))
            {
                var dir = store.CacheDir(id);
                file = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "cover.*").FirstOrDefault() : null;
                if (file is null)
                {
                    url ??= hit is not null ? await catalog.CoverUrlAsync(hit).ConfigureAwait(false) : null;
                    if (url is null) return null;
                    var f = Path.Combine(dir, "cover" + GameCatalog.Ext(url));
                    if (!await catalog.DownloadFileAsync(url, f).ConfigureAwait(false)) return null;
                    file = f;
                }
            }
            var bmp = Art.LoadCover(file, 420) as System.Windows.Media.Imaging.BitmapSource;
            if (bmp is null) return null;
            bool custom = GsCoverIsCustom(store.CacheDir(id), file);
            // v1.52 a catalog cover that a 2:3 tile would crop (IGDB's 3:4 GTA V) gives way to the game's own portrait variant
            if (!custom && GameArtRules.WantsPortraitVariant(bmp.PixelWidth, bmp.PixelHeight, GsCardW, GsCardH)
                && await GsPortraitVariantAsync(store, catalog, id, alsoIds).ConfigureAwait(false) is { } pf
                && Art.LoadCover(pf, 420) is System.Windows.Media.Imaging.BitmapSource pb)
                bmp = pb;
            return (bmp, ArtEdges.TopBottom(bmp), custom);
        }
    }

    /// <summary>v1.52 marks a cover the user chose in the game's cache folder (the catalog cover there has the same name).</summary>
    private const string GsCustomCoverMarker = "custom-cover.txt";

    /// <summary>v1.52 a cover the user chose: marked when chosen, or a picture outside the game's own cache folder.</summary>
    private static bool GsCoverIsCustom(string cacheDir, string file)
    {
        try
        {
            if (File.Exists(Path.Combine(cacheDir, GsCustomCoverMarker))) return true;
            var dir = Path.GetFullPath(cacheDir).TrimEnd('\\') + "\\";
            return !Path.GetFullPath(file).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// v1.52 the game's portrait variant for a poster tile: Steam's 600×900 library capsule (a 2:3 composition made for exactly this shape),
    /// cached as cover-portrait.jpg next to the catalog cover. Null when the game has no Steam app, or Steam's picture isn't a 2:3 portrait
    /// (remembered in cover-portrait.none, so it's asked once).
    /// </summary>
    private static async Task<string?> GsPortraitVariantAsync(GameShelfStore store, GameCatalog catalog, string id, IReadOnlyList<string>? alsoIds)
    {
        var dir = store.CacheDir(id);
        var file = Path.Combine(dir, "cover-portrait.jpg");
        var none = Path.Combine(dir, "cover-portrait.none");
        try
        {
            if (File.Exists(file)) return file;
            if (File.Exists(none)) return null;
            int? app = GsSteamAppOf(id, alsoIds, store.ReadInfo(id));
            if (app is not int appId) return null;
            if (await DownloadSteamCapsuleAsync(catalog, appId, file).ConfigureAwait(false)) // v1.53 the real (hashed) path for new apps
            {
                var (w, h) = Art.PixelSize(file) ?? (0, 0);
                if (GameArtRules.IsPortraitVariant(w, h, GsCardW, GsCardH))
                {
                    Log.Info($"Game Shelf: portrait variant for {id} from Steam app {appId} ({w}x{h})");
                    return file;
                }
                Log.Info($"Game Shelf: Steam app {appId}'s capsule for {id} is {w}x{h}, not a 2:3 portrait; the cover is fitted whole");
                File.Delete(file);
            }
            else Log.Info($"Game Shelf: no Steam portrait for {id} (app {appId}); the cover is fitted whole");
            Directory.CreateDirectory(dir);
            File.WriteAllText(none, $"steam:{appId}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Game Shelf: portrait variant for {id} skipped ({ex.Message})"); }
        return null;
    }

    private static int? GsSteamAppOf(string id, IReadOnlyList<string>? alsoIds, GameInfo? info)
    {
        static int? Parse(string? s) => s is not null && s.StartsWith("steam:", StringComparison.OrdinalIgnoreCase) && int.TryParse(s.AsSpan(6), out var n) && n > 0 ? n : null;
        if (Parse(id) is int own) return own;
        if (info?.SteamAppId is int si && si > 0) return si;
        foreach (var a in (alsoIds ?? []).Concat(info?.AlsoIds ?? [])) if (Parse(a) is int n) return n;
        return null;
    }

    private FrameworkElement BuildGsCard(GsCard c, string tag = "gscard", Action<GsCard, Button>? open = null, Action<GsCard, Button>? focused = null)
    {
        var face = new Grid { Background = DiscoverFaceBrush };
        face.Children.Add(new TextBlock
        {
            Text = c.Title, FontSize = 19, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12), MaxHeight = GsCardH - 40, Foreground = (Brush)FindResource("T_FFEADFD9"),
        });
        // v1.48 a portrait cover fills the tile edge to edge (proportions kept: a sliver may be cropped); wide art shows whole, its top
        // and bottom colours carried up and down the tile, the picture's own edges fading into them (no seam, no dark strips)
        var fill = new Border { IsHitTestVisible = false };
        // v1.50 centred: a stretched Image with UniformToFill is cropped from its top-left (GTA V's logo lost its right end)
        var cover = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);
        face.ClipToBounds = true;
        void Place()
        {
            cover.Source = c.Cover;
            fill.Background = null; cover.OpacityMask = null;
            if (c.Cover is not BitmapSource bmp) return;
            var fit = GameArtRules.Poster(bmp.PixelWidth, bmp.PixelHeight, GsCardW, GsCardH, c.CustomCover ? GameArtRules.CustomCrop : GameArtRules.CatalogSliver);
            if (DebugHooks) Log.Info($"Debug: poster '{c.Title}' {bmp.PixelWidth}x{bmp.PixelHeight} {fit}{(c.CustomCover ? " (custom)" : "")}");
            if (fit == PosterFit.Fill) { cover.Stretch = Stretch.UniformToFill; return; }
            cover.Stretch = Stretch.Uniform;
            double shownH = Math.Min(GsCardH, GsCardW * bmp.PixelHeight / Math.Max(1.0, bmp.PixelWidth));
            double top = (GsCardH - shownH) / 2 / GsCardH, bottom = 1 - top;
            var (tc, bc) = c.Edges ?? (Color.FromRgb(0x1A, 0x15, 0x17), Color.FromRgb(0x1A, 0x15, 0x17));
            fill.Background = new LinearGradientBrush(new GradientStopCollection { new(tc, 0), new(tc, top + 0.02), new(bc, bottom - 0.02), new(bc, 1) }, new Point(0, 0), new Point(0, 1));
            // v1.52 Fit: the whole cover shows; only its outermost rows blend into the bands (Contain's 14% fade would hide its top and bottom)
            double fade = fit == PosterFit.Fit ? top + 0.012 : 0.14;
            cover.OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 0, 0, 0), fit == PosterFit.Fit ? top - 0.004 : 0), new(Colors.Black, fade), new(Colors.Black, 1 - fade), new(Color.FromArgb(0, 0, 0, 0), fit == PosterFit.Fit ? bottom + 0.004 : 1),
            }, new Point(0, 0), new Point(0, 1));
        }
        Place();
        c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GsCard.Cover)) Place(); };
        face.Children.Add(fill); face.Children.Add(cover);
        if (c.Badge is { } badge)
            face.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(7), Padding = new Thickness(8, 3, 9, 4), CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x12, 0x0D, 0x0F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = badge, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White }, IsHitTestVisible = false,
            });
        var b = new Button { Style = (Style)FindResource("TvRailCard"), Width = GsCardW, Height = GsCardH, Tag = tag, DataContext = c, Content = face };
        AutomationProperties.SetName(b, $"{c.Title}{(c.Year is int y ? $", {y}" : "")}{(c.Spoken is { } sp ? $", {sp}" : "")}{(c.Badge is { } bd ? $", {bd}" : "")}");
        if (open is not null) b.Click += (_, _) => open(c, b); else b.Click += (_, _) => OpenGsDetailsForCard(c, b, "poster");
        if (focused is not null) b.GotFocus += (_, _) => { focused(c, b); QueueTvHints(); };
        else b.GotFocus += (_, _) => { if (_gsTab is { } t) _gsFocusId[t] = c.Id; GsRevealCard(b); GsArtFollow(c); QueueTvHints(); }; // v1.50 the background follows
        var title = new TextBlock { Text = c.Title, FontSize = 19, Margin = new Thickness(0), TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, IsHitTestVisible = false, ToolTip = c.Title };
        title.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var line = new TextBlock { Text = c.Line, FontSize = 16, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, IsHitTestVisible = false };
        line.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        // v1.55 title and year on a backed caption (they faded into a bright wallpaper), like the Library's caption boxes
        var cap = new Border { Margin = new Thickness(-8, 8, -8, 0), Padding = new Thickness(8, 4, 8, 6), CornerRadius = new CornerRadius(10), IsHitTestVisible = false,
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x12, 0x0D, 0x0F)), Child = new StackPanel { Children = { title, line } } };
        AutomationProperties.SetName(cap, "Game caption");
        return new StackPanel { Width = GsCardW, Margin = new Thickness(0, 0, GsGap, GsGap), Children = { b, cap } };
    }

    private void GsRevealCard(FrameworkElement b)
    {
        if (_gsScroll is null) return;
        try
        {
            var top = b.TranslatePoint(new Point(0, 0), _gsGrid!).Y;
            double pad = 40, view = _gsScroll.ViewportHeight, at = _gsScroll.VerticalOffset;
            double bottom = top + b.ActualHeight + 70;
            if (top - pad < at) _gsScroll.ScrollToVerticalOffset(Math.Max(0, top - pad));
            else if (bottom + pad > at + view) _gsScroll.ScrollToVerticalOffset(bottom + pad - view);
        }
        catch (InvalidOperationException) { }
    }

    private List<Button> GsCardButtons() => _gsGrid?.Children.OfType<StackPanel>().Select(p => p.Children.OfType<Button>().FirstOrDefault()).OfType<Button>().ToList() ?? new();

    /// <summary>Back on the page: the card focused last (by id), else the first card, else the search box / first bar button.</summary>
    private void GsRestoreFocus(string? part)
    {
        if (!GsPageShown) return;
        if (WallPage == "Want" && part is not ("gssearch" or "gsgo") && FocusWall(null)) return; // v1.56 the Wallpaper view
        _gsRoot!.UpdateLayout();
        var cards = GsCardButtons();
        var id = _gsTab is { } t ? _gsFocusId.GetValueOrDefault(t) : null;
        FrameworkElement? target = cards.FirstOrDefault(b => (b.DataContext as GsCard)?.Id == id) ?? (part is "gssearch" or "gsgo" ? null : cards.FirstOrDefault());
        target ??= _gsTab == TvTab.Discover ? _gsSearch : _gsBar!.Children.OfType<Button>().FirstOrDefault();
        if (target is null) return;
        PadNavigator.SetFocus(target);
        if (target.Tag is "gscard") GsRevealCard(target);
        QueueTvHints();
    }

    private void FocusGsSearch()
    {
        Dispatcher.BeginInvoke(() => { if (GsPageShown && _gsSearch is { IsVisible: true }) { PadNavigator.SetFocus(_gsSearch); QueueTvHints(); } }, DispatcherPriority.Loaded);
    }

    // ---------- search ----------

    private Button? _gsSearchClearX;

    /// <summary>
    /// v1.52 Clear search: the text, the results and any search still on its way (its late answer is dropped), back to Discover's own
    /// page (recent searches); focus goes to the empty search field.
    /// </summary>
    private void ClearGsSearch(string how)
    {
        _gsCts?.Cancel();
        bool had = _gsQuery.Length > 0 || _gsSearch?.Text.Length > 0;
        _gsQuery = ""; _gsResults = new(); _gsBusy = false;
        if (_gsSearch is not null) _gsSearch.Text = "";
        _gsFocusId[TvTab.Discover] = null;
        Log.Info($"Game Shelf: search cleared ({how}){(had ? "" : ", nothing to clear")}");
        if (GsPageShown && _gsTab == TvTab.Discover) BuildGsPage();
        FocusGsSearch();
    }

    private async void RunGsSearch(string? text, string how)
    {
        var q = (text ?? "").Trim();
        if (q.Length < 2) { _vm.SetStatus("Type at least two letters to search."); FocusGsSearch(); return; }
        _gsCts?.Cancel();
        var cts = _gsCts = new CancellationTokenSource();
        _gsQuery = q; _gsBusy = true; _gsResults = new();
        _gdoc.RecentSearches.RemoveAll(r => string.Equals(r, q, StringComparison.OrdinalIgnoreCase));
        _gdoc.RecentSearches.Insert(0, q);
        if (_gdoc.RecentSearches.Count > 8) _gdoc.RecentSearches.RemoveRange(8, _gdoc.RecentSearches.Count - 8);
        if (GsPageShown && _gsTab == TvTab.Discover) BuildGsPage();
        Log.Info($"Game Shelf: search '{q}' ({how})");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<GameHit> hits;
        try { hits = await S.Catalog.SearchAsync(q, cts.Token); }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested) return;
        _gsBusy = false; _gsResults = hits;
        SaveGameShelf("recent searches");
        Log.Info($"Game Shelf: '{q}' → {hits.Count} result(s) in {sw.ElapsedMilliseconds} ms: {string.Join(" | ", hits.Take(6).Select(h => $"{h.Id} {h.Label}"))}");
        if (!GsPageShown || _gsTab != TvTab.Discover) return;
        _gsFocusId[TvTab.Discover] = null;
        BuildGsPage();
        Dispatcher.BeginInvoke(() =>
        {
            if (!GsPageShown || OverlayOpen || GsDetailsOpen || OskOpen) return;
            // v1.46 results take focus only from the search bar (or nowhere): not from a card or button the user has moved to.
            var now = PadNavigator.FocusOf(this) as FrameworkElement;
            if (now is not null && _gsRoot!.IsAncestorOf(now) && now.IsVisible && now.Tag is not ("gssearch" or "gsgo")) return;
            if (GsCardButtons().FirstOrDefault() is { } first) { PadNavigator.SetFocus(first); GsRevealCard(first); }
            else FocusGsSearch();
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>A game no catalog knows (or one to describe yourself): a title, kept on Want to play as entered.</summary>
    private void AddManualWantGame(string how)
    {
        AskName("Game title", _gsTab == TvTab.Discover ? _gsQuery : "", "Save", title =>
        {
            var id = GameIds.NewManual();
            var info = S.Games.ManualInfo(id, title, null, null);
            S.Games.WriteInfo(info);
            SaveWantGame(null, info, $"by hand ({how})");
            if (GsPageShown) { _gsFocusId[TvTab.Want] = id; if (_gsTab == TvTab.Want) BuildGsPage(); else GoTvTab(TvTab.Want, "added by hand"); }
            Dispatcher.BeginInvoke(() => GsRestoreFocus(null), DispatcherPriority.Loaded);
        }, () => FocusGsSearch(), maxLength: 120);
    }

    // ---------- input ----------

    private void HandleGsPagePad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inPage = f is not null && _gsRoot!.IsAncestorOf(f) && f.IsVisible;
        if (cmd is NavCommand.PrevTab or NavCommand.NextTab) { StepTvTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); return; }
        if (!inPage) { GsRestoreFocus(null); return; }
        switch (cmd)
        {
            case NavCommand.Accept when f is TextBox:
                AskName("Search games", _gsSearch!.Text, "Search", q => { _gsSearch.Text = q; FocusGsSearch(); RunGsSearch(q, "keyboard on screen"); }, FocusGsSearch, maxLength: 120, freeText: true);
                break;
            case NavCommand.Accept:
                PadNavigator.Activate(f!);
                break;
            case NavCommand.Menu when f is TextBox && _gsTab == TvTab.Discover && (_gsQuery.Length > 0 || _gsSearch!.Text.Length > 0): // v1.52
                ClearGsSearch("X on the search field");
                break;
            case NavCommand.Details when f!.DataContext is GsCard dc:
                OpenGsDetailsForCard(dc, f, "Y");
                break;
            case NavCommand.Menu when f!.DataContext is GsCard mc:
                OpenGsCardSheet(mc, f);
                break;
            case NavCommand.Back:
                GsPageBack(f!);
                break;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                var moved = PadNavigator.Move(_gsRoot!, cmd, null, (_, _) => { }, rowFirst: true);
                if (moved is null && cmd == NavCommand.Up) { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); }
                else if (moved is not null && moved.Tag is "gscard") GsRevealCard(moved);
                break;
        }
        QueueTvHints();
    }

    /// <summary>B: a poster → the search box (Discover) or the page's first button; the bar → the header tab (or My Profile).</summary>
    private void GsPageBack(FrameworkElement f)
    {
        if (f.Tag is "gscard" && _gsTab == TvTab.Discover) { PadNavigator.SetFocus(_gsSearch!); return; }
        if (_gsFromProfile && _gsTab == TvTab.Want) { GsBackToProfile("B"); return; }
        if (f.Tag is "gscard" && _gsBar!.Children.OfType<Button>().FirstOrDefault() is { } first && !InWall(f)) { PadNavigator.SetFocus(first); _gsScroll?.ScrollToVerticalOffset(0); return; }
        var tab = TvTabButton(CurrentTvTab);
        PadNavigator.SetFocus(tab); OnTvFocus(tab);
    }

    /// <summary>Keys inside the catalog search box: Enter searches, Down goes to the results, Esc / Up leave the box.</summary>
    private bool GsSearchKey(TextBox box, Key key)
    {
        if (!ReferenceEquals(box, _gsSearch) || !GsPageShown) return false;
        switch (key)
        {
            case Key.Enter: RunGsSearch(box.Text, "Enter"); return true;
            case Key.Down: if (GsCardButtons().FirstOrDefault() is { } c) { PadNavigator.SetFocus(c); GsRevealCard(c); } else if (_gsBar!.Children.OfType<Button>().FirstOrDefault() is { } b) PadNavigator.SetFocus(b); QueueTvHints(); return true;
            case Key.Escape: { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); QueueTvHints(); return true; }
            case Key.Up: HandleTvPad(NavCommand.Up); return true;
            case Key.Right when box.CaretIndex == box.Text.Length: HandleTvPad(NavCommand.Right); return true;
            default: return false;
        }
    }

    private IEnumerable<(string Pad, string Key, string Text, Action Run)> GsPageHints(FrameworkElement? f)
    {
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        if (f is TextBox)
        {
            yield return ("A", "Enter", "Search", Cmd(NavCommand.Accept)); if (_gsResults.Count > 0) yield return ("", "↓", "Results", () => GsSearchKey(_gsSearch!, Key.Down)); // v1.52 not offered once the search is cleared
            if (_gsTab == TvTab.Discover && (_gsQuery.Length > 0 || _gsSearch!.Text.Length > 0)) yield return ("X", "", "Clear search", () => ClearGsSearch("footer")); // v1.52
        }
        else if (f?.DataContext is GsCard) { yield return ("A", "Enter", "Details", Cmd(NavCommand.Accept)); yield return ("X", "Menu", "Actions", Cmd(NavCommand.Menu)); }
        else yield return ("A", "Enter", "Choose", Cmd(NavCommand.Accept));
        yield return ("LB", "Ctrl+Shift+Tab", "", Cmd(NavCommand.PrevTab));
        yield return ("RB", "Ctrl+Tab", "", Cmd(NavCommand.NextTab));
        yield return ("B", "Esc", _gsFromProfile && _gsTab == TvTab.Want ? "My Profile" : "Back", Cmd(NavCommand.Back));
    }

    /// <summary>X on a poster: its main actions without opening Details.</summary>
    private void OpenGsCardSheet(GsCard c, FrameworkElement anchor)
    {
        var saved = GameWant(c.Id) is not null;
        var entry = GameEntryFor(c.Id) ?? c.Hit?.AlsoIds.Select(GameEntryFor).FirstOrDefault(x => x is not null);
        var rows = new List<SheetRow>();
        if (entry is not null && HasNoLaunch(entry.Model)) rows.Add(new(null, false, "Link a copy…", false, $"Link a copy of {entry.Title}", () => OpenGsLinkCopy(entry, "poster menu", anchor)) { Glyph = MenuGlyphs.LinkLocal, Primary = true, Note = "In Library · no executable yet", Key = "link" }); // v1.50
        else if (entry is not null) rows.Add(new(null, false, "Play", false, $"Play {entry.Title}", () => Launch(entry, "Game Shelf poster menu")) { Glyph = MenuGlyphs.Play, Primary = true, Key = "play" });
        rows.Add(new(null, false, "Details", false, $"Details of {c.Title}", () => OpenGsDetailsForCard(c, anchor, "poster menu")) { Glyph = MenuGlyphs.Details, Primary = entry is null, Key = "details" });
        rows.Add(saved
            ? new SheetRow(null, false, "Remove from Want to play", false, $"Remove {c.Title} from Want to play", () => { RemoveWantGame(c.Id, "poster menu"); RebuildGsKeepFocus(); }) { Glyph = MenuGlyphs.Remove, Key = "save" }
            : new SheetRow(null, false, "Save to Want to play", false, $"Save {c.Title} to Want to play", () => { _ = SaveWantFromCard(c); }) { Glyph = MenuGlyphs.Save, Key = "save" });
        if (entry is null) rows.Add(new(null, false, "Link a local copy…", false, $"Link a local copy of {c.Title}", () => _ = GsLinkExecutable(c.Id, c.Hit, "poster menu")) { Glyph = MenuGlyphs.LinkLocal, Note = "Choose its executable", Key = "link" });
        if (entry is null && saved) rows.Add(new(null, false, "Add to Library", false, $"Add {c.Title} to Library", () => _ = AddWantToLibrary(c.Id, "poster menu").ContinueWith(_ => RebuildGsKeepFocus(), TaskScheduler.FromCurrentSynchronizationContext())) { Glyph = "", Note = "No executable needed", Key = "addlib" }); // v1.50
        OpenTvSheet(c.Label, c.Note ?? "", rows, anchor, "game poster");
    }

    private async Task SaveWantFromCard(GsCard c)
    {
        GameInfo? info = c.Hit is not null || GameIds.IsManual(c.Id) ? null : await GameInfoAsync(c.Id);
        SaveWantGame(c.Hit, info, "poster menu");
        RebuildGsKeepFocus();
    }

    /// <summary>After a change: the page again, on the same poster.</summary>
    private void RebuildGsKeepFocus()
    {
        if (!GsPageShown) return;
        if (GsFocusedCard() is { } fc && _gsTab is { } t) _gsFocusId[t] = fc.Id;
        // v1.46 a sync (or a cover filled in) rebuilds the page under the user: focus stays where it was. A header button
        // (Sync from phone) or the keyboard keeps it; a bar button gets the same button back; a card the same card.
        var before = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inPage = before is not null && _gsRoot!.IsAncestorOf(before);
        string? barTag = inPage && before!.Tag is string tg && tg != "gscard" ? tg : null;
        BuildGsPage();
        UpdateWishlistButtons();
        Dispatcher.BeginInvoke(() =>
        {
            if (!GsPageShown || OverlayOpen || GsDetailsOpen || OskOpen) return;
            if (!inPage && PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: true }) return; // focus was elsewhere: leave it
            if (barTag is "gssearch" && _gsSearch is { IsVisible: true }) { PadNavigator.SetFocus(_gsSearch); QueueTvHints(); return; }
            if (barTag is not null && _gsBar!.Children.OfType<Button>().FirstOrDefault(x => x.Tag as string == barTag) is { } same) { PadNavigator.SetFocus(same); QueueTvHints(); return; }
            GsRestoreFocus(null);
        }, DispatcherPriority.Loaded);
    }
}
