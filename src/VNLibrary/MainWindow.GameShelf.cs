using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.45 Game Shelf: a second shelf beside VN Library in the same TV Mode. Its games are ordinary library entries (so launch, play
/// time, Continue, Favorites, Play Next, collections, artwork and controller settings are the VN Library ones), kept in games.json.
/// Switching shelves swaps the shown entries, Play Next queue and collections in one step (one Reset, no per-item events); the
/// hidden shelf's view models and decoded covers stay in memory, untouched, so nothing hidden is rebuilt and no artwork is decoded
/// on the UI thread (EntryViewModel decodes off-thread). Want to play and Discover are Game Shelf's own pages
/// (MainWindow.GameShelfPages.cs); Details for every game subject is MainWindow.GameShelfDetails.cs.
/// Desktop Mode always shows VN Library: leaving TV Mode on Game Shelf swaps back (the choice is kept for TV Mode).
/// </summary>
public partial class MainWindow
{
    private Shelf _shelf = Shelf.Vn;
    private bool GamesActive => _shelf == Shelf.Games;
    private GameShelfDocument _gdoc = new();
    private List<EntryViewModel> _shelfVn = new(), _shelfGames = new();
    private PlayNextQueue _queueVn = new(), _queueGames = new();
    private CollectionSet? _colVn, _colGames;
    private Guid? _colVnActive, _colGamesActive;

    private sealed class ShelfMemory
    {
        public TvTab Tab = TvTab.Library;
        public (Guid? Id, string Part)? Focus;
        public Guid? Selected;
        public LibraryFilter Filter = LibraryFilter.None;
        public string Search = "";
        public bool Known;
        /// <summary>v1.54 Continue's Play Next opened on this shelf. One shared flag let Game Shelf's open queue (it opens itself when
        /// nothing was played) hide VN Library's rail: focus then went to the hidden rail covers and Down never left the header.</summary>
        public bool QueueOpen;
    }
    private readonly Dictionary<Shelf, ShelfMemory> _shelfMem = new() { [Shelf.Vn] = new(), [Shelf.Games] = new() };

    /// <summary>Loads games.json (once, at startup). Game view models are made now (cheap: covers decode off the UI thread).</summary>
    private void InitGameShelf()
    {
        try { _gdoc = S.Games.Load(); }
        catch (Exception ex) { Log.Error("Game Shelf: could not read games.json", ex); _gdoc = new GameShelfDocument(); }
        _shelfGames = _gdoc.Entries.Select(e => new EntryViewModel(e)).ToList();
        _queueGames = new PlayNextQueue(_gdoc.PlayNext);
        _colGames = new CollectionSet(_gdoc.Collections);
        _colGames.Changed += SaveCollections;
        _colGamesActive = _gdoc.ActiveCollection;
        var m = _shelfMem[Shelf.Games];
        if (S.Settings.GameLastSelectedEntry is Guid sel) m.Selected = sel;
        m.Tab = TabFromSetting(S.Settings.GameTvLastPage);
        Log.Info($"Game Shelf: {_shelfGames.Count} game(s), {_gdoc.Want.Count} on Want to play, {_queueGames.Count} in Play Next, {_gdoc.Collections.Count} collection(s); start shelf {ShelfNames.Name(ShelfNames.Parse(S.Settings.ActiveShelf))}");
        TvShelfSwitch.Click += TvShelfSwitch_Click;
        // Game Shelf's Library: Add is always in the filter bar (VN Library's is only on the empty page)
        _gsAddButton = GsBarButton("Add a game", "", "gsadd", () => OpenGsAddSheet(_gsAddButton!));
        _gsAddButton.Height = 58; _gsAddButton.Margin = new Thickness(16, 0, 0, 0);
        TvFilterBar.Children.Add(_gsAddButton);
        _gameShelfLoaded = true;
        Dispatcher.BeginInvoke(QueueGameAutoArt, DispatcherPriority.ApplicationIdle); // v1.53 automatic backgrounds
        InitSteamView(); // v1.48 Steam games: Off / Installed / All owned
        InitGamePhone(); // v1.45 Want to play from the phone
        UpdateShelfChrome();
        QueueAutoLinkExisting(); // v1.64 Steam editions without a VNDB link (Series, Details)
    }

    private static TvTab TabFromSetting(string? v) => v switch
    {
        "Collections" => TvTab.Collections, "Continue" => TvTab.Continue, "WantToRead" => TvTab.Want, "Discover" => TvTab.Discover, _ => TvTab.Library,
    };

    // ---------- persistence ----------

    /// <summary>The game list as saved: the shown list when Game Shelf is active, else the hidden one.</summary>
    private IEnumerable<LibraryEntry> GameModels => (GamesActive ? _vm.Entries.ToList() : _shelfGames).Where(e => !_steamView.ContainsKey(e.Id)).Select(e => e.Model); // v1.48 Steam view cards aren't saved
    private IEnumerable<LibraryEntry> VnModels => (GamesActive ? _shelfVn : _vm.Entries.ToList()).Concat(_wantParked).Select(e => e.Model); // v1.83.1 parked records are saved too
    private IReadOnlyList<EntryViewModel> GameVms => GamesActive ? _vm.Entries.ToList() : _shelfGames;

    private bool SaveGameShelf(string why)
    {
        try
        {
            _gdoc.Entries = GameModels.ToList();
            var ids = _gdoc.Entries.Select(e => e.Id).ToHashSet();
            _gdoc.Meta.RemoveAll(x => !ids.Contains(x.EntryId));
            foreach (var w in _gdoc.Want) if (w.EntryId is Guid g && !ids.Contains(g)) w.EntryId = null;
            _gdoc.PlayNext = (GamesActive ? _queue : _queueGames).Items.ToList();
            var col = GamesActive ? _vm.Collections : _colGames!;
            _gdoc.Collections = col.Items.ToList();
            _gdoc.ActiveCollection = GamesActive ? _vm.ActiveCollectionId : _colGamesActive;
            S.Games.Save(_gdoc);
            Log.Info($"Game Shelf saved ({why}): {_gdoc.Entries.Count} game(s), {_gdoc.Want.Count} wanted");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Game Shelf: saving games.json failed", ex);
            _vm.SetStatus($"Couldn't save Game Shelf: {ex.Message}", error: true);
            return false;
        }
    }

    // ---------- switching ----------

    private void TvShelfSwitch_Click(object sender, RoutedEventArgs e)
    {
        // a click on one half picks that shelf; A / Enter (or a click on the frame) switches to the other one
        var to = TvShelfGamesPart.IsMouseOver ? Shelf.Games : TvShelfVnPart.IsMouseOver ? Shelf.Vn : GamesActive ? Shelf.Vn : Shelf.Games;
        SwitchShelf(to, Mouse.LeftButton == MouseButtonState.Released && (TvShelfGamesPart.IsMouseOver || TvShelfVnPart.IsMouseOver) ? "header switch (click)" : "header switch");
    }

    /// <summary>
    /// Shows the other shelf. The shown shelf's page, focus, selection and filter are remembered; the other shelf comes back as it
    /// was left (or on its saved page after a restart).
    /// </summary>
    private void SwitchShelf(Shelf to, string how, bool restoreUi = true)
    {
        if (to == _shelf) { if (restoreUi && _tv) Log.Info($"Shelf: {ShelfNames.Name(to)} already shown ({how})"); return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var from = _shelf;
        if (_tv && restoreUi) MarkTvPageCut($"shelf {ShelfNames.Name(from)} → {ShelfNames.Name(to)}"); // v1.74.1 the other shelf's page and scene at once
        if (_tv) _vm.SetStatus(""); // v1.55 the other shelf's last status doesn't follow
        // 1. remember where this shelf was
        var mem = _shelfMem[from];
        var focusNow = PadNavigator.FocusOf(this) as FrameworkElement;
        bool fromSwitch = ReferenceEquals(focusNow, TvShelfSwitch); // A on the switch: focus stays on it (A again switches back)
        if (_tv)
        {
            mem.Tab = CurrentTvTab; mem.Known = true;
            // the page's focus, never a header button (Down from the header comes back to it)
            mem.Focus = GsPageShown ? (null, "gspage") : TvFocusKey() is { } k && !InTvHeader(focusNow) && k.Part is not ("shelf" or "settings" or "desktop" or "window" or "profile" or "phonesync") ? k : _tvFocus;
        }
        var next = _shelfMem[to];
        // decided before anything is swapped: the pages refreshed below would otherwise remember this shelf's tab as the other's
        var tab = next.Known ? next.Tab : TabFromSetting(to == Shelf.Games ? S.Settings.GameTvLastPage : S.Settings.TvLastPage);
        _shelfSwitching = true;
        // v1.61.3 the view of the page shown now (before the swap: PageView reads the current shelf's key)
        string? srcPage = _tv ? WallPageName() : null;
        string? srcView = srcPage is null ? null : PageView(srcPage);
        mem.Selected = _vm.Selected?.Id;
        mem.Filter = _vm.Filter; mem.Search = _vm.SearchText;
        mem.QueueOpen = _tvQueueOpen;
        // 2. close what belongs to this shelf's pages
        if (_tv) CloseShelfLayers();
        // 3. swap the data (one Reset each)
        var shown = _vm.Entries.ToList();
        if (from == Shelf.Vn) _shelfVn = shown; else _shelfGames = shown;
        var queueShown = _queue;
        if (from == Shelf.Vn) _queueVn = queueShown; else _queueGames = queueShown;
        if (from == Shelf.Vn) { _colVn = _vm.Collections; _colVnActive = _vm.ActiveCollectionId; }
        else { _colGames = _vm.Collections; _colGamesActive = _vm.ActiveCollectionId; }
        _shelf = to;
        _vm.Filter = next.Filter;
        _vm.SearchText = next.Search;
        _vm.Entries.ReplaceAll(to == Shelf.Vn ? _shelfVn : _shelfGames);
        _queue = to == Shelf.Vn ? _queueVn : _queueGames;
        // (LoadCollections raises CollectionLabel: _shelf is already the new shelf, so the built-ins' wording follows it)
        if (to == Shelf.Vn) _vm.LoadCollections(_colVn ?? new CollectionSet(Array.Empty<LibraryCollection>()), _colVnActive);
        else _vm.LoadCollections(_colGames ?? new CollectionSet(Array.Empty<LibraryCollection>()), _colGamesActive);
        _vm.Selected = (next.Selected is Guid sid ? _vm.Entries.FirstOrDefault(x => x.Id == sid) : null) ?? _vm.View.Cast<EntryViewModel>().FirstOrDefault();
        SyncPlayNext();
        SetTvQueueOpenQuiet(next.QueueOpen && _vm.PlayNext.Count > 0); // v1.54 each shelf's own Play Next state
        if (_tv && !_shelfPeek) CarryPageView(tab, srcView, how); // v1.61.3
        // 4. remember the choice
        if (!_shelfPeek) { S.Settings.ActiveShelf = ShelfNames.ToSetting(to); _settingsSave?.Stop(); _settingsSave?.Start(); }
        UpdateShelfChrome();
        Log.Info($"Shelf: {ShelfNames.Name(from)} → {ShelfNames.Name(to)} ({how}); {_vm.Entries.Count} entries shown, {(to == Shelf.Vn ? _shelfGames.Count : _shelfVn.Count)} kept hidden (not rebuilt); swap {sw.ElapsedMilliseconds} ms");
        if (!_tv || !restoreUi) { _shelfSwitching = false; return; }
        // 5. the shelf's page and focus
        RefreshTvLists("shelf switched");
        UpdateTvFilterBar();
        _shelfSwitching = false;
        GoTvTab(tab, $"shelf switched ({how})");
        if (!GsPageShown) UpdateTvArt(); // v1.74.1 the other shelf's scene with its page (also when the tab stays the same)
        var focus = next.Focus;
        _tvFocus = focus is { Part: not "gspage" } ? focus : null;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_tv || _shelf != to) return;
            if (fromSwitch) PadNavigator.SetFocus(TvShelfSwitch);
            else if (GsPageShown) GsRestoreFocus(null);
            else if (focus is { } f2) RestoreTvFocus(f2);
            if (PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) EnsureTvFocus();
            if (PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) FocusTvGame(null, CurrentTvTab == TvTab.Continue ? "rcover" : "cover");
            Log.Info($"Shelf: {ShelfNames.Name(to)} shown on {TvTabTitle(CurrentTvTab)} → {PadNavigator.DescribeFocus(this)} ({sw.ElapsedMilliseconds} ms in all)");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
        WatchTvFrames($"shelf {ShelfNames.Name(from)} → {ShelfNames.Name(to)}", sw);
        CueAction(UiCue.Confirm, "shelf switched", () => { });
    }

    /// <summary>v1.64 the other shelf's data for a moment (a news card's entry on the other shelf opens its own Details there): no page is
    /// rebuilt, no view carried, the remembered shelf unchanged; <see cref="PeekShelf"/> again with the first shelf goes back.</summary>
    private bool _shelfPeek;
    private void PeekShelf(Shelf to, string how) { _shelfPeek = true; try { SwitchShelf(to, how, restoreUi: false); } finally { _shelfPeek = false; } }

    /// <summary>Layers that show one shelf's things: closed before the other shelf is shown (their state is not needed).</summary>
    private void CloseShelfLayers()
    {
        if (TvSheetOpen) CloseTvSheet("shelf switched", null);
        if (OskOpen) CloseOsk(keep: false, "shelf switched");
        if (SeriesOpen) CloseSeries("shelf switched", refocus: false);
        if (TvDetailsOpen) CloseTvDetails("shelf switched", refocus: false, animate: false);
        if (TvCollectionsOpen) CloseTvCollectionsPage(refocus: false);
        if (DiscoverOpen) HideDiscoverPage();
        if (GsDetailsOpen) CloseGsDetails("shelf switched", refocus: false);
        HideGsPage();
        _tvColSub = false;
    }

    /// <summary>The header switch and the names that follow the shelf (brand, Want tab, Add button).</summary>
    private void UpdateShelfChrome()
    {
        bool g = GamesActive;
        TvBrandName.Text = ShelfNames.Name(_shelf);
        if (_gsAddButton is not null) _gsAddButton.Visibility = g ? Visibility.Visible : Visibility.Collapsed;
        UpdateSteamButton(); // v1.48
        SetShelfPart(TvShelfVnPart, !g);
        SetShelfPart(TvShelfGamesPart, g);
        AutomationProperties.SetName(TvShelfSwitch, $"Shelf: {ShelfNames.Name(_shelf)}. Switch to {ShelfNames.Name(g ? Shelf.Vn : Shelf.Games)}");
        TvShelfSwitch.ToolTip = $"Showing {ShelfNames.Name(_shelf)}. A / Enter / F2 switches to {ShelfNames.Name(g ? Shelf.Vn : Shelf.Games)}; click either name to pick it.";
        TvTabWishlistText.Text = g ? "Want to play" : "Want to read";
        AutomationProperties.SetName(TvTabWishlist, g ? "TV Want to play" : "TV Want to read");
        AutomationProperties.SetName(TvAddButton, g ? "Add a game" : "Add a novel");
        // v1.46 Game Shelf only; v1.69 both shelves: the action syncs VN Library's phone adds first (PhoneInbox.SyncAsync), then Game Shelf's,
        // so it was never Game Shelf specific (VN Library only had the Want to read toolbar's "Added from phone" sheet)
        TvPhoneSyncButton.Visibility = Visibility.Visible;
        if (_tv) { string? mp = MutedUnderPage(); V8SyncHeader(mp, mp is null || MutedCovered || MinChrome); } // v1.78
        if (_tv) FitTvHeader();

        static void SetShelfPart(Border part, bool on)
        {
            if (on) part.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); else part.Background = Brushes.Transparent;
            if (part.Child is StackPanel sp)
                foreach (var t in sp.Children.OfType<TextBlock>()) t.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnAccentBrush" : "T_FFEADFD9");
        }
    }

    /// <summary>TV Mode starts on the shelf it was left on.</summary>
    private void ApplyStartShelf()
    {
        var want = ShelfNames.Parse(S.Settings.ActiveShelf);
        if (want != _shelf) SwitchShelf(want, "TV Mode start (remembered)", restoreUi: false);
    }

    /// <summary>Desktop Mode is VN Library's: Game Shelf's data goes back out of view (the shelf choice stays for TV Mode).</summary>
    private void LeaveShelfForDesktop()
    {
        if (!GamesActive) return;
        var keep = S.Settings.ActiveShelf;
        SwitchShelf(Shelf.Vn, "Desktop Mode shows VN Library", restoreUi: false);
        S.Settings.ActiveShelf = keep;
    }

    // ---------- game metadata ----------

    private GameEntryMeta MetaOf(Guid entryId)
    {
        var m = _gdoc.Meta.FirstOrDefault(x => x.EntryId == entryId);
        if (m is null) { m = new GameEntryMeta { EntryId = entryId }; _gdoc.Meta.Add(m); }
        return m;
    }

    private GameEntryMeta? FindMeta(Guid entryId) => _gdoc.Meta.FirstOrDefault(x => x.EntryId == entryId) ?? _steamViewMeta.GetValueOrDefault(entryId); // v1.48 + Steam view cards

    /// <summary>v1.48 saved games' metadata and the Steam view cards' (in memory only).</summary>
    private IEnumerable<GameEntryMeta> AllGameMeta => _steamViewMeta.Count == 0 ? _gdoc.Meta : _gdoc.Meta.Concat(_steamViewMeta.Values);

    /// <summary>A library game's year: its own (manual or matched).</summary>
    private int? GameYear(Guid entryId) => FindMeta(entryId)?.Year;

    private EntryViewModel? GameEntryFor(string catalogId)
    {
        var id = GameIds.Normalize(catalogId);
        // v1.47 a library game is also found by its other ids (an earlier Wikidata / Steam match, the store ids IGDB lists)
        var m = AllGameMeta.FirstOrDefault(x => GameIds.Normalize(x.CatalogId) == id) ?? AllGameMeta.FirstOrDefault(x => id is not null && x.AlsoIds.Contains(id));
        return m is null ? null : GameVms.FirstOrDefault(v => v.Id == m.EntryId);
    }

    /// <summary>v1.47 the library game a catalog result already is: by any id, else by catalog title and year (never the remake for the original).</summary>
    private EntryViewModel? GameEntryForHit(string id, GameHit? hit)
    {
        if (GameEntryFor(id) is { } byId) return byId;
        var vmIds = GameVms.Select(v => v.Id).ToHashSet();
        var m = GameShelfRules.LibraryGameFor(id, hit?.AlsoIds ?? [], hit?.Title, hit?.Year, AllGameMeta.Where(x => vmIds.Contains(x.EntryId)));
        return m is null ? null : GameVms.FirstOrDefault(v => v.Id == m.EntryId);
    }

    private GameWantItem? GameWant(string? id) => GameIds.Normalize(id) is { } n ? _gdoc.Want.FirstOrDefault(w => w.Id == n) : null;

    /// <summary>Metadata from the cache, or fetched (and cached with its pictures) off the UI thread.</summary>
    private async Task<GameInfo?> GameInfoAsync(string id, bool refresh = false)
    {
        var norm = GameIds.Normalize(id);
        if (norm is null) return null;
        if (GameIds.IsManual(norm)) return S.Games.ReadInfo(norm);
        var store = S.Games; var catalog = S.Catalog; var root = S.Paths.Root;
        var cached = store.ReadInfo(norm);
        if (cached is not null && !refresh) return cached;
        return await Task.Run(async () =>
        {
            var info = await catalog.FetchAsync(norm).ConfigureAwait(false);
            if (info is null) { Log.Info($"Game Shelf: {norm} not available from the catalog{(cached is not null ? " (cached copy kept)" : "")}"); return cached; }
            info.Id = norm;
            int n = await catalog.DownloadPicturesAsync(info, root, store.CacheDir(norm)).ConfigureAwait(false);
            store.WriteInfo(info);
            Log.Info($"Game Shelf: {norm} '{info.Title}' ({info.Year}) cached from {GameIds.SourceName(norm)}{(info.SteamAppId is int app && !norm.StartsWith("steam:") ? $" (Steam {app})" : "")}: {n} picture(s), {info.Description?.Length ?? 0} characters");
            return info;
        }).ConfigureAwait(true);
    }

    /// <summary>Copies a cached catalog cover into the entry's own art (so it survives cache clean-up).</summary>
    private string? ImportGameCover(Guid entryId, GameInfo info)
    {
        var src = S.Paths.ResolveArt(info.CoverFile);
        if (src is null || !File.Exists(src)) return null;
        try { return S.Store.ImportArt(entryId, src, Core.Storage.ArtKind.Cover); }
        catch (Exception ex) { Log.Warn($"Game Shelf: cover copy for {entryId} failed ({ex.Message})"); return null; }
    }

    /// <summary>
    /// Match a library game to catalog metadata. Never touches the executable, arguments or working directory; the edition label is
    /// kept (an edition in the title moves to the edition field); a title, description or cover the user set stays.
    /// </summary>
    private void ApplyGameMatch(EntryViewModel vm, GameInfo info, string how)
    {
        var e = vm.Model;
        var m = MetaOf(e.Id);
        var (_, editionInTitle) = GameTitles.SplitEdition(e.Title);
        if (editionInTitle is not null && EditionLabels.IsGeneric(e.Edition)) e.Edition = editionInTitle;
        // v1.47 launch, controller, play history and the user's own artwork / text: compared before and after (never changed by a match)
        var kept = GameShelfRules.Kept(e, m);
        var undo = (e.Title, e.Description, e.CoverFile, m.CatalogId, m.Year, m.MatchedUtc, m.CatalogTitle, Also: m.AlsoIds.ToList());
        var cover = m.CoverManual ? null : ImportGameCover(e.Id, info);
        GameShelfRules.ApplyMatch(e, m, info, cover, keepTitle: false);
        if (GameShelfRules.Kept(e, m) != kept)
        {
            (e.Title, e.Description, e.CoverFile, m.CatalogId, m.Year, m.MatchedUtc, m.CatalogTitle, m.AlsoIds) = undo;
            throw new InvalidOperationException("a catalog match changed launch settings, play history or your own artwork"); // never: ApplyMatch doesn't touch them
        }
        foreach (var w in _gdoc.Want.Where(w => w.Id == m.CatalogId || m.AlsoIds.Contains(w.Id))) w.EntryId ??= e.Id;
        _gameWantDirty = true; // v1.47 the phone's list of matched library games changed
        vm.Refresh();
        SaveLibrary();
        Log.Info($"Game Shelf: '{e.Title}' [{e.Edition}] matched to {m.CatalogId} '{info.Title}' ({info.Year}) ({how}); launch kept: {e.Source} {e.ExePath ?? e.SteamAppId?.ToString()}");
        _vm.SetStatus($"\"{e.Title}\" now uses {GameIds.SourceName(m.CatalogId)} details{(EditionLabels.IsGeneric(e.Edition) ? "" : $" ({e.Edition} kept)")}.");
    }

    /// <summary>Add a local game: the normal edition dialog in its game form. Returns the new (or same-file) entry.</summary>
    private EntryViewModel? AddLocalGame(string? title, string? catalogId, string how)
    {
        var entry = new LibraryEntry { Source = EntrySource.Local, Edition = "", Title = title ?? "", RemapperEnabled = false };
        var dlg = new EditEntryWindow(entry, isNew: true, game: true) { Owner = this };
        ScaleForTv(dlg);
        if (dlg.ShowDialog() != true || dlg.Result is null) { Log.Info($"Game Shelf: add local game cancelled ({how})"); return null; }
        if (GameShelfRules.SameExecutable(GameVms.Select(v => v.Model), dlg.Result.ExePath) is { } same)
        {
            Log.Info($"Game Shelf: '{dlg.Result.ExePath}' is already '{same.Title}'; linked instead of adding a duplicate ({how})");
            _vm.SetStatus($"That executable is already in Game Shelf as \"{same.Title}\".");
            return GameVms.FirstOrDefault(v => v.Id == same.Id);
        }
        var vm = new EntryViewModel(dlg.Result);
        _vm.Entries.Add(vm);
        var m = MetaOf(vm.Id);
        if (catalogId is not null) m.CatalogId = GameIds.Normalize(catalogId);
        SaveLibrary();
        Log.Info($"Game Shelf: local game '{vm}' added ({how}): {vm.Model.ExePath} args '{vm.Model.Arguments}' dir '{vm.Model.WorkingDirectory}'{(catalogId is null ? "" : $", for {catalogId}")}");
        _vm.SetStatus($"Added \"{vm.Title}\" to Game Shelf.");
        return vm;
    }

    /// <summary>Game settings (title, edition, description, artwork, executable, arguments, working directory, controller).</summary>
    private void EditGame(EntryViewModel vm, EditSection section, Action? after = null)
    {
        var m = MetaOf(vm.Id);
        var before = (vm.Model.CoverFile, vm.Model.Description, vm.Model.Title);
        var dlg = new EditEntryWindow(vm.Model.Clone(), isNew: false, section, game: true, year: m.Year) { Owner = this };
        ScaleForTv(dlg);
        bool ok = dlg.ShowDialog() == true;
        if (dlg.Deleted)
        {
            RemoveGame(vm, "Game settings");
            after?.Invoke();
            return;
        }
        if (!ok || dlg.Result is null) { after?.Invoke(); return; }
        var r = dlg.Result;
        if (r.CoverFile != before.CoverFile) m.CoverManual = r.CoverFile is not null;
        if (r.Description != before.Description) m.DescriptionManual = !string.IsNullOrWhiteSpace(r.Description);
        if (r.Title != before.Title) m.TitleManual = true;
        if (dlg.GameYear is int y) m.Year = y; else if (dlg.GameYearCleared) m.Year = null;
        CopyEditable(vm.Model, r);
        vm.Refresh();
        SaveLibrary();
        Log.Info($"Game Shelf: '{vm}' edited ({section}); exe {vm.Model.ExePath} args '{vm.Model.Arguments}' dir '{vm.Model.WorkingDirectory}', year {m.Year}");
        after?.Invoke();
    }

    /// <summary>The edit dialog's result onto the live entry (play history stays the library's).</summary>
    private static void CopyEditable(LibraryEntry to, LibraryEntry from)
    {
        to.Title = from.Title; to.Edition = from.Edition; to.Description = from.Description; to.Aliases = from.Aliases;
        to.ExePath = from.ExePath; to.WorkingDirectory = from.WorkingDirectory; to.Arguments = from.Arguments; to.TrackedExeOverride = from.TrackedExeOverride;
        to.RemapperEnabled = from.RemapperEnabled; to.CoverFile = from.CoverFile; to.BannerFile = from.BannerFile; to.BannerOrigin = from.BannerOrigin;
        to.BackgroundFile = from.BackgroundFile; to.BannerFraming = from.BannerFraming; to.BackgroundFraming = from.BackgroundFraming;
        to.SteamControllerMode = from.SteamControllerMode; to.CaptureWithVnLibrary = from.CaptureWithVnLibrary;
    }

    private void RemoveGame(EntryViewModel vm, string how)
    {
        if (S.ActiveSession?.Entry.Id == vm.Id) S.SetSession(null);
        _playClock.Abandon(vm.Id);
        _vm.Entries.Remove(vm);
        _queue.Remove(vm.Id);
        S.Store.DeleteEntryData(vm.Id);
        if (ReferenceEquals(_vm.Selected, vm)) _vm.Selected = _vm.View.Cast<EntryViewModel>().FirstOrDefault();
        SaveLibrary();
        Log.Info($"Game Shelf: '{vm}' removed ({how}); game files untouched");
        _vm.SetStatus($"Removed \"{vm.Title}\" from Game Shelf. Game files were not touched.");
    }

    // ---------- Want to play ----------

    private bool SaveWantGame(GameHit? hit, GameInfo? info, string how, string origin = "pc")
    {
        var id = info?.Id ?? hit?.Id;
        if (GameIds.Normalize(id) is not { } nid) return false;
        var item = new GameWantItem
        {
            Id = nid, Title = info?.Title ?? hit!.Title, Year = info?.Year ?? hit?.Year, Note = info?.Kind ?? hit?.Note, CoverUrl = info?.CoverUrl ?? hit?.CoverUrl,
            CoverFile = info?.CoverFile ?? CachedCoverFile(nid), Origin = origin, EntryId = GameEntryFor(nid)?.Id,
        };
        if (!GameShelfRules.AddWant(_gdoc.Want, item)) { Log.Info($"Game Shelf: {nid} already on Want to play ({how})"); return false; }
        SaveGameShelf($"saved {nid}");
        Log.Info($"Game Shelf: '{item.Title}' ({item.Year}) {nid} saved to Want to play ({how}){(item.EntryId is Guid g ? $", already in the library as {g}" : "")}");
        _vm.SetStatus($"Saved \"{item.Title}\" to Want to play.");
        GameWantChanged?.Invoke();
        return true;
    }

    private void RemoveWantGame(string id, string how)
    {
        var n = GameIds.Normalize(id);
        int removed = _gdoc.Want.RemoveAll(w => w.Id == n);
        if (removed == 0) return;
        SaveGameShelf($"removed {n}");
        Log.Info($"Game Shelf: {n} removed from Want to play ({how}); any linked library game stays");
        GameWantChanged?.Invoke();
    }

    /// <summary>v1.45 raised after a Want to play change (the phone snapshot follows it).</summary>
    private event Action? GameWantChanged;

    private string? CachedCoverFile(string id)
    {
        var dir = S.Games.CacheDir(id);
        if (!Directory.Exists(dir)) return null;
        var f = Directory.EnumerateFiles(dir, "cover.*").FirstOrDefault();
        return f is null ? null : Path.GetRelativePath(S.Paths.Root, f);
    }

    /// <summary>Link a Want to play game to a new local executable: one library entry, matched to the same metadata.</summary>
    private async Task<EntryViewModel?> LinkWantToExecutable(string id, string how)
    {
        var existing = GameEntryFor(id);
        if (existing is not null) { _vm.SetStatus($"\"{existing.Title}\" is already in Game Shelf."); return existing; }
        var info = await GameInfoAsync(id);
        var w = GameWant(id);
        var vm = AddLocalGame(info?.Title ?? w?.Title, id, how);
        if (vm is null) return null;
        if (info is not null) ApplyGameMatch(vm, info, how);
        if (GameWant(id) is { } item) { item.EntryId = vm.Id; SaveGameShelf("linked"); }
        return vm;
    }

    /// <summary>Link a Want to play game to a game already in the library (no new entry).</summary>
    private async Task LinkWantToEntry(string id, EntryViewModel vm, string how)
    {
        var info = await GameInfoAsync(id);
        if (info is not null && FindMeta(vm.Id)?.CatalogId is null) ApplyGameMatch(vm, info, how);
        else { MetaOf(vm.Id).CatalogId ??= GameIds.Normalize(id); }
        if (GameWant(id) is { } item) item.EntryId = vm.Id;
        SaveGameShelf("linked to an existing game");
        Log.Info($"Game Shelf: {id} linked to the existing game '{vm}' ({how}); no new entry");
        _vm.SetStatus($"Linked to \"{vm.Title}\" (no duplicate added).");
        GameWantChanged?.Invoke();
    }
}

public partial class MainWindow
{
    private bool _gameShelfLoaded;
    private Button? _gsAddButton;
    /// <summary>A shelf switch is under way: nothing is remembered as "last page" until it is done.</summary>
    private bool _shelfSwitching;

    /// <summary>+ Add on Game Shelf: a local game (then match it), a catalog search, or Steam's installed games.</summary>
    private void OpenGsAddSheet(FrameworkElement anchor)
    {
        var rows = new List<SheetRow>
        {
            new(null, false, "Add a local game…", false, "Add a local game", () =>
            {
                var vm = AddLocalGame(null, null, "Add");
                if (vm is null) return;
                _vm.Selected = vm;
                RefreshTvLists("game added");
                Dispatcher.BeginInvoke(() => OpenGsDetailsForEntry(vm, anchor, "just added"), DispatcherPriority.Loaded);
            }) { Glyph = MenuGlyphs.LinkLocal, Primary = true, Note = "Choose its executable; match it afterwards", Key = "local" },
            new(null, false, "Add from Want to play…", false, "Add from Want to play", () => OpenGsAddFromWant(anchor)) { Glyph = "", Note = "A Library card now, the executable later", Key = "fromwant", Opens = true }, // v1.50
            new(null, false, "Search the game catalog", false, "Search the game catalog", () => { GoTvTab(TvTab.Discover, "Add › Search"); FocusGsSearch(); })
                { Glyph = MenuGlyphs.Search, Note = "Save to Want to play, link later", Key = "search" },
            new(null, false, "Import from Steam…", false, "Import Steam games", () => ImportSteamGames(anchor)) { Glyph = "", Note = "Installed or owned games as saved cards", Key = "steam" },
            new(null, false, "Show Steam games…", false, "Show Steam games", () => OpenSteamViewSheet(_gsSteamButton ?? anchor, null)) { Glyph = "", Note = $"Installed or all owned · now {SteamShelfModeName}", Key = "steamview", Opens = true }, // v1.48
        };
        // v1.48 wide enough for each title on one line beside its hint where the screen allows (the hints wrap under the titles when not)
        double w = Math.Clamp(TvLayoutWidth() - 160, 640, 1120);
        OpenTvSheet("Add to Game Shelf", "Games keep their own executable and launch settings", rows, anchor, "game add", width: w, hintColumn: true);
    }

    /// <summary>The usual Steam import, into Game Shelf; each imported game is matched to its Steam store page at once.</summary>
    private void ImportSteamGames(FrameworkElement? anchor = null)
    {
        if (_tv) { OpenAddFromSteam(anchor ?? TvRoot, "Game Shelf Add", null, null); return; } // v1.62 Add from Steam (v1.50 the in-app picker)
        var before = _vm.Entries.Select(e => e.Id).ToHashSet();
        ImportSteam_Click(this, new RoutedEventArgs());
        GsSteamImported(_vm.Entries.Where(e => !before.Contains(e.Id) && e.Model.SteamAppId is int).ToList());
    }

    /// <summary>Imported (or kept) Steam games on Game Shelf: each matched to its Steam store page, details cached for offline Details.</summary>
    private void GsSteamImported(List<EntryViewModel> imported)
    {
        var added = imported.Where(e => e.Model.SteamAppId is int && string.IsNullOrEmpty(MetaOf(e.Id).CatalogId)).ToList();
        foreach (var vm in added) MetaOf(vm.Id).CatalogId = GameIds.Of(GameIds.Steam, vm.Model.SteamAppId!.Value.ToString());
        if (added.Count > 0) { SaveGameShelf("Steam import"); Log.Info($"Game Shelf: {added.Count} Steam game(s) imported and matched to their store pages"); }
        foreach (var vm in added) _ = GameInfoAsync(GameIds.Of(GameIds.Steam, vm.Model.SteamAppId!.Value.ToString())); // details cached for offline Details
    }

    /// <summary>Rows of the VN game menu that mean nothing for a game (reading status, VNDB, bookmarks, demo).</summary>
    private static readonly HashSet<string> VnOnlyMenuKeys = ["status", "bookmarks", "morelike", "vndb", "demo"];

    private void TrimGameMenuRows(List<SheetRow> rows)
    {
        if (!GamesActive) return;
        rows.RemoveAll(r => r.Key is { } k && VnOnlyMenuKeys.Contains(k));
        // headings left with nothing under them go too
        for (int i = rows.Count - 1; i >= 0; i--)
            if (rows[i].Heading && (i == rows.Count - 1 || rows[i + 1].Heading)) rows.RemoveAt(i);
    }
}

public partial class MainWindow
{
    /// <summary>Want to play opened from My Profile: B at its top level goes back to that tile.</summary>
    private void GsBackToProfile(string how)
    {
        _gsFromProfile = false;
        Log.Info($"Game Shelf: Want to play → My Profile ({how})");
        OpenProfile(null, $"back from Want to play ({how})", "gwant");
    }
}

public partial class MainWindow
{
    // ---------- v1.45 My Profile per shelf: one name, avatar, background and framing; each shelf its favorite, numbers and tiles ----------

    /// <summary>The shown shelf's favorite (a work key): Favorite VN on VN Library, Favorite Game on Game Shelf.</summary>
    private string? ProfileFavoriteKey
    {
        get => GamesActive ? S.Settings.ProfileFavoriteGame : S.Settings.ProfileFavorite;
        set { if (GamesActive) S.Settings.ProfileFavoriteGame = value; else S.Settings.ProfileFavorite = value; }
    }

    private string FavoriteLabel => GamesActive ? "Favorite Game" : "Favorite VN";

    /// <summary>Game Shelf's numbers in ProfileStats' shape: Editions = games, Completed = played, WantToRead = Want to play.</summary>
    private ProfileStats GameProfileStats(List<LibraryEntry> models, Func<LibraryEntry, long?> play)
    {
        var s = GameShelfRules.Compute(models, _gdoc.Want, play);
        return new ProfileStats(s.Played, 0, s.Want, s.Seconds, s.Games, s.Games, 0);
    }
}
