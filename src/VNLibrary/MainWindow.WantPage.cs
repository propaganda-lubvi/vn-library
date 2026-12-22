using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Steam;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>v1.23: one saved work on the Want to read page (Desktop poster and TV poster share it).</summary>
public sealed class WantCard : ObservableObject
{
    public required WantToReadItem Item { get; set; }
    private ImageSource? _cover;
    public ImageSource? Cover { get => _cover; set { if (Set(ref _cover, value)) { _ddCover = null; _ddCoverDone = false; Raise(nameof(ShowTitleTile)); } } }
    private ImageSource? _ddCover;
    private bool _ddCoverDone;
    /// <summary>v1.37 the Details rail's poster (460 px), decoded once per card. A card is rebuilt whenever its cover or poster changes
    /// (ReloadWant), so this never goes stale; before, every Details open decoded every saved poster again (~150 ms for 20 at 4K).</summary>
    public ImageSource? DdCover { get { if (!_ddCoverDone) { _ddCover = Services.Wishlist.Cover(Item, 460); _ddCoverDone = true; } return _ddCover; } }
    /// <summary>v1.38 the Details poster decoded ahead of time off the UI thread (frozen); ignored once the card has one.</summary>
    public void SetDdCover(ImageSource? cover) { if (!_ddCoverDone) { _ddCover = cover; _ddCoverDone = true; } }
    public bool DdCoverReady => _ddCoverDone;
    public string Title => Item.Title;
    public string VnId => Item.VnId;
    /// <summary>No cover to show (hidden by the content filter, not cached yet, or none on VNDB): a quiet title tile instead.</summary>
    public bool ShowTitleTile => _cover is null;
    public string TileNote => Item.CoverHidden ? "Cover hidden (content filter)" : Item.DetailsUtc is null ? "Cover not downloaded yet" : "No cover";
    private bool _isCurrent;
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    private string _stateText = "";
    public string StateText { get => _stateText; set { if (Set(ref _stateText, value)) Raise(nameof(AccessibleName)); } }
    private bool _inLibrary;
    public bool InLibrary { get => _inLibrary; set => Set(ref _inLibrary, value); }
    private string _metaText = "";
    /// <summary>v1.72 the TV caption's second line: "Steam · ~15 h", "In library" (never "Saved"; "" when nothing applies).</summary>
    public string MetaText { get => _metaText; set => Set(ref _metaText, value); }
    private bool _showMeta;
    /// <summary>v1.74 the second caption line is shown (Want to read › Filters › Show card metadata); hidden, it takes no height.</summary>
    public bool ShowMeta { get => _showMeta; set => Set(ref _showMeta, value); }
    public string AccessibleName => $"{Title}. {StateText}";
    public override string ToString() => Title;
}

/// <summary>
/// v1.23 Want to read as a page of the main window (Desktop and TV Mode), replacing the separate Want to read window.
/// Saved works show as posters with the Library's card look; selecting one updates the banner (a cached wide screenshot the
/// content filter allows, else the quiet theme background) and the details beside the posters. The main action comes first
/// (Open in Library, Import from Steam, View on Steam or Open on VNDB); reasons, release facts, Update from VNDB (spinner and
/// retry), linking and Remove are in the details column and the … menu (X). Everything shown works offline from saved data;
/// opening a page, importing or choosing an executable is always an explicit action. The last selection and scroll position
/// are restored when the page is shown again.
/// </summary>
public partial class MainWindow
{
    private readonly ObservableCollection<WantCard> _wantCards = new();
    private WantCard? _want;
    /// <summary>The work shown last (kept across page switches, reloads and TV / Desktop).</summary>
    private string? _wantSelectedId;
    private double _wantScrollDesktop = -1, _wantScrollTv, _scrollBeforeWant;
    private IReadOnlyCollection<int>? _wantInstalled;
    private bool _wantReloading;

    private void InitWantPage()
    {
        WantShelf.ItemsSource = _wantCards;
        TvWantList.ItemsSource = _wantCards;
        Wishlist.Changed += OnWishlistChangedForPage;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Page)) OnDesktopPageChanged();
            // v1.23: a longer or shorter collection name re-fits the Library toolbar.
            else if (e.PropertyName is "CollectionButtonLabel" or nameof(MainViewModel.FilterLabel) or nameof(MainViewModel.ShowClearFilter))
                Dispatcher.BeginInvoke(UpdateMainLayout, DispatcherPriority.Loaded);
        };
        _vm.Entries.CollectionChanged += (_, _) => { _wantInstalled = null; if (WantPageShown) Dispatcher.BeginInvoke(() => ReloadWant(_wantSelectedId, keepScroll: true)); };
    }

    /// <summary>The Want to read page is what the user sees (Desktop page or TV page).</summary>
    private bool WantPageShown => _tv ? _tvPage == LibraryPage.WantToRead : _vm.Page == LibraryPage.WantToRead;

    private LibraryPage _lastDesktopPage = LibraryPage.Library;

    private void OnDesktopPageChanged()
    {
        bool want = _vm.Page == LibraryPage.WantToRead;
        bool was = _lastDesktopPage == LibraryPage.WantToRead;
        if (was && !want)
        {
            // Leaving: remember where Want to read was, and put the other page back where it was before.
            _wantScrollDesktop = PageScroll.VerticalOffset;
            double other = _scrollBeforeWant;
            Dispatcher.BeginInvoke(() => { if (_vm.Page != LibraryPage.WantToRead) _smooth.JumpTo(other); }, DispatcherPriority.Loaded);
        }
        if (want && !was) _scrollBeforeWant = PageScroll.VerticalOffset;
        _lastDesktopPage = _vm.Page;
        NavWishlist.Tag = want ? "active" : null;
        WantShelf.Visibility = WantEmpty.Visibility = WantDetailsPanel.Visibility = Visibility.Collapsed;
        if (want)
        {
            ReloadWant(_wantSelectedId, keepScroll: false);
            // The first visit starts at the top (banner first); later visits come back to the same place.
            double back = Math.Max(0, _wantScrollDesktop);
            Dispatcher.BeginInvoke(() => { if (_vm.Page == LibraryPage.WantToRead) _smooth.JumpTo(back); }, DispatcherPriority.Loaded);
            Log.Info($"Want to read page shown (Desktop): {_wantCards.Count} saved, selection {_wantSelectedId ?? "none"}");
        }
        if (want != was && !_tv) { _heroKey = null; UpdateHero(); if (!want) UpdateHeroText(); }
    }

    private void OnWishlistChangedForPage()
    {
        if (_wantReloading) return;
        _wantInstalled = null;
        // v1.44 off screen, nothing is rebuilt now: showing the page reloads it (a phone import or refresh used to rebuild every card
        // and the shown title's panel under the page the user was on)
        if (!WantPageShown) { Log.Info("Want to read changed while its page is hidden: rebuilt when it is shown"); return; }
        void Reload() { ReloadWant(_wantSelectedId, keepScroll: true); RefreshWantDetails(); }
        // v1.44 a change nobody pressed for (a background refresh finishing) rebuilds the page once the controller / keyboard has
        // rested: it used to land 300–400 ms after a press, in the middle of the next move (a 50–60 ms hitch). The user's own
        // changes still show at once.
        if (Wishlist.BackgroundChange) WhenInputRests(Reload, "Want to read changed in the background");
        else Dispatcher.BeginInvoke(Reload);
    }

    private DispatcherTimer? _restTimer;
    private readonly List<(Action Run, string What)> _afterRest = [];

    /// <summary>v1.44 run <paramref name="run"/> when no controller command or key / mouse input came for 450 ms (at most 3 s later).</summary>
    private void WhenInputRests(Action run, string what)
    {
        _afterRest.Add((run, what));
        long queued = Environment.TickCount64;
        if (_restTimer is not null) return;
        _restTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _restTimer.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            long lastPad = Services.PadNavigator.LastCommandTick;
            uint lastOs = Services.WindowActivation.LastInputTick();
            long osAgo = unchecked((uint)Environment.TickCount - lastOs);
            bool quiet = now - lastPad >= 450 && osAgo >= 450;
            if (!quiet && now - queued < 3000) return;
            _restTimer!.Stop(); _restTimer = null;
            var todo = _afterRest.ToList(); _afterRest.Clear();
            foreach (var (r, w) in todo.DistinctBy(x => x.What)) r();
        };
        _restTimer.Start();
    }

    /// <summary>v1.31 Details open on a saved title: the shown row follows the saved data (new poster or background, removed).</summary>
    private void RefreshWantDetails()
    {
        if (!TvDdOpen || !_ddWant || DdRow is not { } r) return;
        var id = r.Result.Vn.Id;
        if (Wishlist.Get(id) is not { } item) { CloseTvDiscoverDetails("title removed"); return; }
        _ddList = _wantCards.Select(w => WantDdRow(w.Item, w.DdCover)).ToList();
        _ddIndex = Math.Max(0, _ddList.FindIndex(x => x.Result.Vn.Id == id));
        var keep = PadNavigator.FocusOf(this) as FrameworkElement;
        string? keepTag = keep?.Tag as string;
        BuildDdRail();
        ShowDd();
        if (ViewerOverlay.Visibility == Visibility.Visible || FrameEditorOpen)
        {
            // Focus stays in the viewer; when it closes, it returns to the rebuilt Manage saved title button (not the old one).
            bool toManage = _focusBeforeOverlay is FrameworkElement { Tag: "ddmanage" };
            Dispatcher.BeginInvoke(() =>
            {
                if (toManage && TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmanage") is { } m) _focusBeforeOverlay = m;
            }, DispatcherPriority.ContextIdle);
            Log.Info($"TV Want to read details: refreshed {id} under the viewer (focus kept there)");
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (keepTag is not null && TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == keepTag) is { } again) PadNavigator.SetFocus(again);
            else if (keep is not { IsVisible: true }) FocusDdRail();
        }, DispatcherPriority.Loaded);
        Log.Info($"TV Want to read details: refreshed {id} after a change");
    }

    /// <summary>Rebuild the posters from the saved list; the same work stays selected when it is still there.</summary>
    private void ReloadWant(string? select, bool keepScroll)
    {
        _wantReloading = true;
        try
        {
            var focusId = (PadNavigator.FocusOf(this) as FrameworkElement)?.DataContext is WantCard fc ? fc.VnId : null;
            var items = SortedWishlist(); // v1.36 the chosen order (Details' rail and Previous / Next follow it)
            var old = _wantCoversStale ? new Dictionary<string, WantCard>() : _wantCards.ToDictionary(c => c.VnId); // v1.39 the artwork filter changed
            _wantCoversStale = false;
            _wantCards.Clear();
            foreach (var i in items)
            {
                // Keep the decoded cover of an unchanged work (a reload after a details update doesn't flash the posters).
                var card = old.TryGetValue(i.VnId, out var o) && o.Item.CoverFile == i.CoverFile && o.Item.CoverHidden == i.CoverHidden && Equals(o.Item.PosterArt, i.PosterArt) ? o : new WantCard { Item = i, Cover = Wishlist.Cover(i, 300) };
                card.Item = i;
                card.IsCurrent = false;
                UpdateWantState(card);
                _wantCards.Add(card);
            }
            _vm.WantCountText = items.Count == 0 ? "" : $"{items.Count} saved";
            UpdateTvSortLabels();
            UpdateWantVisibility();
            var pick = _wantCards.FirstOrDefault(c => c.VnId == WantToRead.NormalizeId(select)) ?? _wantCards.FirstOrDefault();
            ShowWant(pick, keepScroll);
            if (focusId is not null && pick is not null)
                Dispatcher.BeginInvoke(() => { if (WantPageShown && PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) FocusWantCard(pick); }, DispatcherPriority.Loaded);
        }
        finally { _wantReloading = false; }
        PrewarmWantPosters();
    }

    private int _wantPrewarmVer;

    /// <summary>
    /// v1.38: the 460 px Details posters are decoded in the background as soon as the shelf is loaded, so the first Details
    /// open doesn't decode them on the UI thread (measured: 136–141 ms of a 260–275 ms first open with 20 saved titles).
    /// Only plain VNDB covers (a frozen bitmap straight from the file); a user's own framed poster is still made on first
    /// use on the UI thread. A card rebuilt meanwhile simply doesn't get the stale picture.
    /// </summary>
    private void PrewarmWantPosters()
    {
        int ver = ++_wantPrewarmVer;
        var todo = _wantCards.Where(c => !c.DdCoverReady && c.Item.PosterArt is null && !c.Item.CoverHidden && c.Item.CoverFile is not null)
            .Select(c => (Card: c, File: System.IO.Path.Combine(S.Paths.Root, c.Item.CoverFile!))).ToList();
        if (todo.Count == 0) return;
        Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int done = 0;
            foreach (var (card, file) in todo)
            {
                if (ver != _wantPrewarmVer) return;
                System.Windows.Media.Imaging.BitmapSource? bmp;
                try { bmp = Art.LoadCover(file, 460); } catch { continue; }
                if (bmp is null || !bmp.IsFrozen) continue;
                done++;
                Dispatcher.BeginInvoke(() => { if (_wantCards.Contains(card)) card.SetDdCover(bmp); }, DispatcherPriority.Background);
            }
            Log.Info($"Want to read: {done} Details poster(s) decoded ahead in the background in {sw.ElapsedMilliseconds} ms");
        });
    }

    private void UpdateWantVisibility()
    {
        bool any = _wantCards.Count > 0;
        bool desk = !_tv && _vm.Page == LibraryPage.WantToRead;
        WantShelf.Visibility = desk && any ? Visibility.Visible : Visibility.Collapsed;
        WantEmpty.Visibility = desk && !any ? Visibility.Visible : Visibility.Collapsed;
        WantDetailsPanel.Visibility = desk && any ? Visibility.Visible : Visibility.Collapsed;
        WantHero.Opacity = any ? 1 : 0;
        if (_tv) UpdateTvEmptyStates();
    }

    private IReadOnlyCollection<int> WantInstalled() => _wantInstalled ??= InstalledSteamAppIds();

    private (List<WantLibraryMatch> Matches, List<int> Importable) WantLinks(WantToReadItem i)
    {
        var lib = _vm.Entries.Select(x => x.Model).ToList();
        var matches = WantToRead.Match(i, lib);
        var importable = i.FullSteamAppIds.Count > 0 ? WantToRead.InstalledNotImported(i, WantInstalled(), lib.Concat(_wantParked.Select(p => p.Model)).ToList()) : new List<int>(); // v1.83.1 a parked edition is not "installed, not imported"
        return (matches, importable);
    }

    /// <summary>v1.39 the full editions among the matches (a demo never counts as owning the work).</summary>
    private static List<WantLibraryMatch> WantFull(List<WantLibraryMatch> matches) => matches.Where(m => !m.Demo).ToList();

    private void UpdateWantState(WantCard c)
    {
        var (matches, importable) = WantLinks(c.Item);
        var full = WantFull(matches);
        int demos = matches.Count - full.Count;
        c.InLibrary = full.Count > 0;
        c.StateText = full.Count > 0 ? (full.Count == 1 ? "In your library" : $"In your library ({full.Count} editions)")
            : importable.Count > 0 ? "Installed on Steam · not imported"
            : demos > 0 ? "Demo in library"
            : WantStoreApp(c.Item, matches) is not null ? "On Steam"
            : c.Item.DetailsUtc is null ? "Details not fetched yet" : "Saved";
        c.MetaText = WantFacts.CardMeta(full.Count > 0, WantStoreApp(c.Item, matches) is not null || c.Item.FullSteamAppIds.Count > 0, c.Item.LengthMinutes, c.Item.LengthCategory); // v1.72; v1.74 the panel's length
        c.ShowMeta = S.Settings.TvWantCardMeta; // v1.74
    }

    /// <summary>v1.39 the page's main action for a saved work (demos don't count as the work; the store page is the full game's).</summary>
    private WantPrimary WantPrimaryFor(WantToReadItem i, List<WantLibraryMatch> matches, List<int> importable) =>
        WantPage.Primary(WantFull(matches).Count, importable.Count, WantStoreApp(i, matches) is null ? 0 : 1);

    // ---------- Selection ----------

    private bool _wantSyncing;

    private void WantShelf_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wantSyncing || _wantReloading) return;
        if (WantShelf.SelectedItem is WantCard c && !ReferenceEquals(c, _want)) ShowWant(c, keepScroll: true);
    }

    /// <summary>Show one saved work: banner text, details column, TV panel, artwork.</summary>
    private void ShowWant(WantCard? c, bool keepScroll)
    {
        if (_want is not null && !ReferenceEquals(_want, c)) _want.IsCurrent = false;
        _want = c;
        _wantSyncing = true;
        try { WantShelf.SelectedItem = c; } finally { _wantSyncing = false; }
        if (c is null) { if (WantPageShown) { _heroKey = null; if (_tv) UpdateTvArt(); else UpdateHero(); } return; }
        c.IsCurrent = true;
        _wantSelectedId = c.VnId;
        V9WantSelected(c); // v1.79 the blurred background follows the selection
        var i = c.Item;
        var (matches, importable) = WantLinks(i);
        PrimeWantSteamKinds(i, () => { if (ReferenceEquals(_want, c)) ShowWant(c, keepScroll: true); }); // v1.39 a demo's full game (Steam's cache)
        UpdateWantState(c);
        var primary = WantPrimaryFor(i, matches, importable);
        int fullCount = WantFull(matches).Count;
        var store = WantStoreApp(i, matches);
        var (ptext, pglyph) = primary switch
        {
            WantPrimary.OpenInLibrary => (fullCount == 1 ? "Open in Library" : "Open in Library (first edition)", ""),
            WantPrimary.ImportFromSteam => ("Import from Steam…", ""),
            WantPrimary.ViewOnSteam => ("View on Steam", ""),
            _ => ("Open on VNDB", ""),
        };
        string alt = AltLine(i.AltTitle, i.Title); // v1.73 Show original titles
        string synopsis = WantPage.ShortSynopsis(i.Description);
        if (synopsis.Length == 0) synopsis = i.DetailsUtc is null ? "The synopsis hasn't been fetched yet. Update from VNDB when you're online." : "VNDB has no synopsis for this work.";

        // Banner (Desktop)
        WantHeroTitle.Text = i.Title;
        WantHeroAlt.Text = alt;
        WantHeroAlt.Visibility = alt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WantHeroSynopsis.Text = synopsis;
        WantPrimaryText.Text = ptext;
        WantPrimaryIcon.Text = pglyph;
        System.Windows.Automation.AutomationProperties.SetName(WantPrimaryButton, ptext);
        WantHeroState.Text = c.StateText;
        WantPrimaryButton.Tag = "wprimary";

        // Details column (Desktop)
        WantReasonText.Text = i.Reason is { Length: > 0 } reason ? $"Suggested because: {reason}" : "";
        WantReasonText.Visibility = WantReasonText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WantFactsText.Text = Facts(i);
        var chips = WantChipsFor(i, matches); // v1.24
        FillFactChips(WantChips, chips, tv: false);
        FillFactChips(TvWantChips, chips, tv: true);
        ShowWantShots(i);
        WantFactsText.Visibility = WantFactsText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BuildWantLibrarySection(c, matches, importable);
        WantVndbButton.Visibility = primary == WantPrimary.OpenOnVndb ? Visibility.Collapsed : Visibility.Visible;
        WantSteamNote.Text = store is int sa
            ? $"Steam store page of the full game (AppID {sa}{(i.FullSteamAppIds.Contains(sa) ? ", from VNDB's release data" : ", Steam's full game for the demo")}).{(i.TrialSteamAppIds.Count > 0 ? $" The demo (AppID {string.Join(", ", i.TrialSteamAppIds)}) isn't used as the work's page." : "")} VN Library doesn't check price or availability."
            : i.TrialSteamAppIds.Count > 0 ? $"VNDB lists only a demo on Steam (AppID {string.Join(", ", i.TrialSteamAppIds)})."
            : i.DetailsUtc is null ? "" : "VNDB lists no Steam release for this work.";
        WantSteamNote.Visibility = WantSteamNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WantDescriptionText.Text = i.Description is { Length: > 0 } d ? d : synopsis;
        WantReleasesText.Text = i.Releases.Count == 0 ? (i.DetailsUtc is null ? "Not fetched yet." : "No releases listed on VNDB.")
            : string.Join("\n", i.Releases.Where(x => !x.Patch).OrderBy(x => x.Released ?? "9999").Take(12).Select(x =>
                $"{(x.Released is { Length: > 0 } rd ? rd : "TBA")}  ·  {x.Title}  ·  {string.Join(", ", x.Languages.Select(LanguageNames.Display).Take(4))}{(x.SteamAppIds.Count > 0 ? "  ·  Steam" : "")}{(x.Official ? "" : "  ·  unofficial")}"));

        // TV panel (v1.25: a different work starts at the panel's top)
        if (!keepScroll || TvWantTitle.Tag as string != i.VnId) TvWantPanelScroll.ScrollToVerticalOffset(0);
        TvWantTitle.Tag = i.VnId;
        TvWantTitle.Text = i.Title;
        TvWantAlt.Text = alt;
        TvWantAlt.Visibility = alt.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // v1.72 a state that isn't a button, as quiet text; "Saved" says nothing on this page (everything here is saved)
        TvWantState.Text = c.StateText == "Saved" ? "" : c.StateText;
        TvWantState.Visibility = TvWantState.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantSynopsis.Text = synopsis;
        FillWantFacts(i); // v1.72 Length · Released · Languages · Platforms (real values only)
        TvWantFacts.Text = WantToRead.ReleaseSummary(i); // v1.24: kept for accessibility tools; shown as chips (TvWantChips)
        TvWantPrimaryText.Text = ptext;
        TvWantPrimaryIcon.Text = pglyph;
        System.Windows.Automation.AutomationProperties.SetName(TvWantPrimary, $"TV {ptext}");
        TvWantVndb.Visibility = primary == WantPrimary.OpenOnVndb ? Visibility.Collapsed : Visibility.Visible;
        LayoutTvWantActions(); // v1.27 one full-width action, the others in two columns

        PaintWantRefresh();
        if (WantPageShown)
        {
            _heroKey = null;
            if (_tv) UpdateTvArt(); else UpdateHero();
        }
        Log.Info($"Want to read: showing {i.VnId} '{i.Title}' ({c.StateText}; primary {primary})");
        // v1.39 also: a cover the artwork filter used to hide (never downloaded) is fetched once now that it may be shown
        bool coverMissing = i.CoverFile is null && i.ImageUrl is not null && !i.CoverHidden && i.PosterArt is null;
        if ((i.DetailsUtc is null || i.NeedsReleaseTypes || coverMissing) && WantPageShown && !_wantTypesAsked.Contains(i.VnId))
        {
            if (i.DetailsUtc is not null) _wantTypesAsked.Add(i.VnId); // v1.39 once per session: release types (demo or full) for saved data
            _ = WantFetch(c, auto: true);
        }
    }

    private readonly HashSet<string> _wantTypesAsked = new();
    private bool _wantCoversStale;

    /// <summary>
    /// v1.39 Settings → Appearance → Hide NSFW artwork changed: posters, screenshot galleries and backdrops follow at once
    /// (Discover searches again the next time it opens, so its covers follow too).
    /// </summary>
    public void OnArtFilterChanged()
    {
        foreach (var vm in _vm.Entries) vm.ResetGallery();
        _wantCoversStale = true;
        _wantTypesAsked.Clear();
        _discoverKey = "";
        _seriesCards.Clear();
        ReloadWant(_wantSelectedId, keepScroll: true);
        _heroKey = null;
        if (_tv) UpdateTvArt(); else UpdateHero();
        Log.Info($"Artwork filter: Hide NSFW artwork {(ArtFilter.HideNsfw ? "on" : "off")}; galleries, Want to read posters and backdrops refreshed");
    }

    private static string Facts(WantToReadItem i)
    {
        var facts = ""; // v1.24: languages, release, platforms and length are chips now
        if (i.Rating is double rating) facts += $"Rated {rating / 10:0.0} on VNDB ({i.VoteCount} votes)";
        if (i.Developers.Count > 0) facts += $"{(facts.Length > 0 ? "\n" : "")}{string.Join(", ", i.Developers.Take(3))}";
        return facts;
    }

    private void BuildWantLibrarySection(WantCard c, List<WantLibraryMatch> matches, List<int> importable)
    {
        var i = c.Item;
        WantLibraryActions.Children.Clear();
        var lines = new List<string>();
        foreach (var m in matches)
        {
            string how = m.Kind switch { WantLinkKind.VndbLink => "linked to this VNDB work", WantLinkKind.SteamAppId => "the Steam release VNDB lists", _ => "you connected it" };
            lines.Add($"{m.Title}{(m.Edition is { Length: > 0 } ed ? $" ({ed})" : "")}: {(m.Demo ? "a demo of this work (not the full game), " : "")}{how}.");
            var id = m.EntryId;
            WantLibraryActions.Children.Add(WantActionButton($"Open {(m.Demo ? "demo " : "")}{m.Title}{(m.Edition is { Length: > 0 } e2 ? $" ({e2})" : "")}", "", "wopen", () => OpenLibraryEntry(id, "Want to read")));
            WantLibraryActions.Children.Add(WantActionButton($"Unlink {m.Title}", "", "wunlink", () => WantUnlink(i.VnId, id),
                tip: "Detach this library entry from the saved title. Both stay, with their artwork and play time."));
        }
        foreach (var u in WantUnlinked(i))
        {
            var uid = u.Id;
            lines.Add($"{u.Title}: unlinked by you.");
            WantLibraryActions.Children.Add(WantActionButton($"Relink {u.Title}", "", "wrelink", () => WantRelink(i.VnId, uid)));
        }
        foreach (var app in importable)
        {
            lines.Add($"Installed on Steam (AppID {app}) but not in VN Library yet.");
            WantLibraryActions.Children.Add(WantActionButton($"Import from Steam (AppID {app})…", "", "wimport", () => WantImportSteam(app)));
        }
        if (WantFull(matches).Count == 0 && importable.Count == 0)
            lines.Add(matches.Count > 0 ? "Only a demo is in your library; the full game isn't." : i.FullSteamAppIds.Count > 0 ? "Not in your library, and no installed Steam copy was found." : "Not in your library.");
        WantLibraryActions.Children.Add(WantActionButton("Choose game executable…", "", "wlocal", WantAddLocal,
            tip: "For a copy you have outside Steam: the normal Add local edition flow, with this title and VNDB link filled in"));
        WantLibraryText.Text = string.Join("\n", lines);
    }

    private Button WantActionButton(string text, string glyph, string tag, Action run, string? tip = null)
    {
        var b = new Button
        {
            Style = (Style)FindResource("OutlineButton"), Tag = tag, Margin = new Thickness(0, 0, 8, 8), ToolTip = tip, Height = 34, Padding = new Thickness(12, 0, 12, 0), FontSize = 13.5,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        b.Click += (_, _) => run();
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    // ---------- Focus (Desktop and TV) ----------

    /// <summary>Focus a poster (default: the selected work, else the first); the empty page focuses Discover.</summary>
    private bool FocusWantCard(WantCard? c)
    {
        c = c is not null && _wantCards.Contains(c) ? c : _want is { } w && _wantCards.Contains(w) ? w : _wantCards.FirstOrDefault();
        if (_tv && c is not null && WallPage == "Want" && !GsPageShown && FocusWall(c)) return true; // v1.56 the Wallpaper view
        if (c is null)
        {
            var empty = _tv ? WantFiltering ? TvWantSearchBox : (FrameworkElement)TvWantDiscoverButton : WantDiscoverButton; // v1.40 no matches: the query
            PadNavigator.SetFocus(empty);
            if (_tv) OnTvFocus(empty);
            return false;
        }
        if (!ReferenceEquals(_want, c)) ShowWant(c, keepScroll: true);
        if (_tv)
        {
            if (TvWantPart(c, "wcover") is not { } cover) return false;
            PadNavigator.SetFocus(cover);
            OnTvFocus(cover);
            TvReveal(cover);
            return true;
        }
        if (WantShelf.ItemContainerGenerator.ContainerFromItem(c) is not ListBoxItem item)
        {
            WantShelf.UpdateLayout();
            if (WantShelf.ItemContainerGenerator.ContainerFromItem(c) is not ListBoxItem again) return false;
            item = again;
        }
        PadNavigator.SetFocus(item);
        _coverFocusWanted = false;
        if (_pad.PadMode) EnsureVisibleInPage(item);
        return true;
    }

    private FrameworkElement? TvWantPart(WantCard c, string part)
    {
        if (TvWantList.ItemContainerGenerator.ContainerFromItem(c) is not DependencyObject box)
        {
            TvWantList.UpdateLayout();
            if (TvWantList.ItemContainerGenerator.ContainerFromItem(c) is not DependencyObject again) return null;
            box = again;
        }
        return PadNavigator.Collect(box, null).FirstOrDefault(b => b.Tag as string == part);
    }

    private void WantCard_PreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: WantCard c } item)
        {
            ShowWant(c, keepScroll: true);
            OpenWantMenu(item, "right click");
            e.Handled = true;
        }
    }

    private void TvWantCover_Click(object sender, RoutedEventArgs e)
    {
        // A on a TV poster: to the work's main action (a second A runs it), so a press never opens a browser by itself.
        // v1.43 Settings › TV Mode › Want to read poster action: "Open Details" (default) opens the title's Details page instead;
        // "Focus actions panel" keeps the behaviour above. Both only show things: nothing launches or opens a browser on this press.
        if ((sender as FrameworkElement)?.DataContext is not WantCard c) return;
        string how = InputManager.Current.MostRecentInputDevice is MouseDevice ? "left click" : "A";
        ShowWant(c, keepScroll: true);
        if (WantPosterAction.OpensDetails(S.Settings.TvWantPosterAction) && _tv)
        {
            Log.Info($"TV Want to read: poster {c.VnId} '{c.Title}' ({how}) → Details (poster action: Open Details)");
            OpenWantDetails(c, $"poster, {how}");
            return;
        }
        Log.Info($"TV Want to read: poster {c.VnId} '{c.Title}' ({how}) → actions panel (poster action: Focus actions panel)");
        PadNavigator.SetFocus(TvWantPrimary); TvReveal(TvWantPrimary); QueueTvHints();
    }

    // ---------- Actions ----------

    private async void WantPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_want is not { } c) return;
        var i = c.Item;
        var (matches, importable) = WantLinks(i);
        switch (WantPrimaryFor(i, matches, importable))
        {
            case WantPrimary.OpenInLibrary: OpenLibraryEntry(WantFull(matches)[0].EntryId, "Want to read: primary"); break;
            case WantPrimary.ImportFromSteam: WantImportSteam(importable[0]); break;
            case WantPrimary.ViewOnSteam: await WantViewOnSteam(c, "primary"); break;
            default: WantOpenUrl(i.VndbUrl, "vndb.org"); break;
        }
    }

    /// <summary>
    /// v1.39 View on Steam opens the full game's store page. Saved data without release types gets them first (one quick update,
    /// so a demo listed first isn't opened by mistake); offline, the best guess from what is saved is used.
    /// </summary>
    private async Task WantViewOnSteam(WantCard c, string how)
    {
        var i = c.Item;
        if (i.NeedsReleaseTypes && !Wishlist.IsFetching(i.VnId))
        {
            Log.Info($"Want to read: release types for {i.VnId} fetched before View on Steam");
            var (outcome, item, _) = await Wishlist.RefreshAsync(i.VnId);
            if (item is not null) i = item;
            Log.Info($"Want to read: release types for {i.VnId}: {outcome}");
        }
        var store = WantStoreApp(i);
        Log.Info($"Want to read: View on Steam for {i.VnId} ({how}) → {(store is int s ? $"AppID {s}" : "no full-game page known")}; VNDB AppIDs full [{string.Join(",", i.FullSteamAppIds)}], demo [{string.Join(",", i.TrialSteamAppIds)}]");
        if (store is int app) WantOpenUrl(WantToRead.SteamStoreUrl(app), "store.steampowered.com");
        else _vm.SetStatus($"No Steam store page of the full “{i.Title}” is known; VNDB lists only a demo there.");
    }

    /// <summary>v1.39 library entries the user unlinked from this work that still exist (for Relink).</summary>
    private List<EntryViewModel> WantUnlinked(WantToReadItem i) =>
        i.UnlinkedEntries.Select(id => _vm.Entries.FirstOrDefault(x => x.Id == id)).OfType<EntryViewModel>().ToList();

    /// <summary>v1.39 Unlink from library: the saved title and the entry both stay (artwork, play time); remembered through updates and restarts.</summary>
    private void WantUnlink(string vnId, Guid entryId)
    {
        var title = _vm.Entries.FirstOrDefault(x => x.Id == entryId)?.Title ?? entryId.ToString();
        Wishlist.Unlink(vnId, entryId);
        ReloadWant(vnId, keepScroll: true);
        _vm.SetStatus($"“{title}” is no longer linked to this saved title. Both are kept; Relink it from Manage saved title.");
    }

    private void WantRelink(string vnId, Guid entryId)
    {
        var title = _vm.Entries.FirstOrDefault(x => x.Id == entryId)?.Title ?? entryId.ToString();
        Wishlist.Relink(vnId, entryId);
        ReloadWant(vnId, keepScroll: true);
        _vm.SetStatus($"“{title}” is linked to this saved title again.");
    }

    private void WantVndb_Click(object sender, RoutedEventArgs e) { if (_want is { } c) WantOpenUrl(c.Item.VndbUrl, "vndb.org"); }

    private void WantDiscover_Click(object sender, RoutedEventArgs e) => OpenDiscover(null, "Want to read (empty)");

    private async void WantRefresh_Click(object sender, RoutedEventArgs e) { if (_want is { } c) await WantFetch(c, auto: false); }

    private void WantRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_want is not { } c) return;
        int index = _wantCards.IndexOf(c);
        var next = _wantCards.Where(x => x != c).ElementAtOrDefault(Math.Max(0, Math.Min(index, _wantCards.Count - 2)));
        _wantSelectedId = next?.VnId;
        Wishlist.Remove(c.VnId, "Want to read page");
        ReloadWant(next?.VnId, keepScroll: true);
        _vm.SetStatus($"Removed “{c.Title}” from Want to read.");
        Dispatcher.BeginInvoke(() => FocusWantCard(_want), DispatcherPriority.Loaded);
    }

    private void WantMore_Click(object sender, RoutedEventArgs e) => OpenWantMenu(sender as FrameworkElement, "… button");

    /// <summary>The work's actions: Desktop context menu, or the couch-sized sheet in TV Mode (X on a poster, or the button).</summary>
    private void OpenWantMenu(FrameworkElement? anchor, string how, string? focusKey = null)
    {
        if (_want is not { } c) return;
        var i = c.Item;
        var (matches, importable) = WantLinks(i);
        var full = WantFull(matches);
        var actions = new List<(string Label, string Glyph, Action Run, bool Primary)>();
        foreach (var m in matches) { var id = m.EntryId; actions.Add(($"Open {(m.Demo ? "demo " : "")}{m.Title}{(m.Edition is { Length: > 0 } ed ? $" ({ed})" : "")} in Library", "", () => OpenLibraryEntry(id, "Want to read menu"), !m.Demo)); }
        // v1.59 a library card now, without installing anything (a copy can be linked to it later)
        if (matches.Count == 0) actions.Add(("Add to Library", "", () => WantAddToLibrary(c, how), importable.Count == 0));
        foreach (var app in importable) actions.Add(($"Import from Steam (AppID {app})…", "", () => WantImportSteam(app), full.Count == 0));
        if (i.FullSteamAppIds.Count > 0 || i.TrialSteamAppIds.Count > 0 || WantStoreApp(i, matches) is not null) actions.Add(("View on Steam", "", () => _ = WantViewOnSteam(c, "menu"), false));
        // v1.39 detach a linked library entry (both are kept), or link one again that was unlinked
        foreach (var m in matches) { var id = m.EntryId; actions.Add(($"Unlink {m.Title} from library", "", () => WantUnlink(i.VnId, id), false)); }
        foreach (var u in WantUnlinked(i)) { var uid = u.Id; actions.Add(($"Relink {u.Title}", "", () => WantRelink(i.VnId, uid), false)); }
        actions.Add(("Open on VNDB", "", () => WantOpenUrl(i.VndbUrl, "vndb.org"), false));
        actions.Add((WantRefresh.ButtonText(WantRefreshState(i.VnId)) is var rt && rt == "Update from VNDB" ? "Update from VNDB" : rt, "", () => _ = WantFetch(c, auto: false), false));
        actions.Add(("Link a copy on this PC…", "", WantAddLocal, false));
        // v1.31 artwork: choose from the title's screenshots (framed next), or back to automatic
        actions.Add((i.BackgroundArt is null ? "Choose background…" : "Change background…", "", () => ChooseWantArt(i, WantArtSlot.Background), false));
        if (i.BackgroundArt is not null) actions.Add(("Reset background to automatic", "", () => { Wishlist.ResetArt(i.VnId, WantArtSlot.Background); _vm.SetStatus($"“{i.Title}” uses automatic background art again."); }, false));
        actions.Add((i.PosterArt is null ? "Choose poster…" : "Change poster…", "", () => ChooseWantArt(i, WantArtSlot.Poster), false));
        if (i.PosterArt is not null) actions.Add(("Reset poster to automatic", "", () => { Wishlist.ResetArt(i.VnId, WantArtSlot.Poster); _vm.SetStatus($"“{i.Title}” uses its VNDB cover again."); }, false));
        actions.Add(("Remove from Want to read", "", () => WantRemove_Click(this, new RoutedEventArgs()), false));
        Log.Info($"Want to read: actions for {i.VnId} opened ({how}{(_tv ? ", TV sheet" : "")})");
        if (_tv)
        {
            // v1.25 "Manage saved title" (the panel's last button, or X anywhere on the page): what links, imports or removes this
            // work. View on Steam, Open on VNDB and Update are buttons in the same panel, so the sheet doesn't repeat them.
            // v1.31 from Details (which has no Open on VNDB / View on Steam / Update buttons) the sheet lists them too
            bool fromDetails = how == "Details";
            // v1.72 Update from VNDB is in this sheet now (no panel button); Open on VNDB is always a panel button (main or secondary), View on
            // Steam only when it is the main action
            bool steamMain = WantPrimaryFor(i, matches, importable) == WantPrimary.ViewOnSteam;
            var rows = actions.Where(a => fromDetails || !(a.Label == "Open on VNDB" || a.Label == "View on Steam" && steamMain))
                .Select(a => new SheetRow(null, false, a.Label, false, a.Label, a.Run) { Glyph = a.Glyph, Primary = a.Primary, Key = a.Label }).ToList();
            // v1.54 Artwork: the poster can be framed (Edit poster) or replaced (Find a poster) with the library's poster tools, for a
            // saved-only work too; it stays a Want to read poster (never a library entry) and Update from VNDB keeps it
            var sheetAnchor = anchor ?? TvWantMore;
            void Back(string key) => Dispatcher.BeginInvoke(() => { if (_want?.VnId == i.VnId) OpenWantMenu(sheetAnchor, "back from the poster tools", key); }, DispatcherPriority.Loaded);
            int art = rows.FindIndex(r => r.Label.EndsWith("background…", StringComparison.Ordinal));
            if (art < 0) art = rows.Count;
            string? cur = i.PosterArt?.File ?? (i.CoverHidden ? null : i.CoverFile);
            rows.InsertRange(art,
            [
                new(null, false, "Artwork", false, "", () => { }) { Heading = true },
                new(null, false, "Edit poster", false, "Edit poster", () => EditWantPoster(i, sheetAnchor, () => Back("editposter")))
                    { Glyph = "", Key = "editposter", Enabled = cur is not null && File.Exists(Path.Combine(S.Paths.Root, cur)), Note = cur is null ? "No cover yet" : i.PosterArt is null ? "The VNDB cover" : "Your poster" },
                new(null, false, "Find a poster", false, "Find a poster", () => FindWantPoster(i, sheetAnchor, () => Back("findposter"))) { Glyph = "", Key = "findposter", Opens = true, Note = "VNDB cover, fan art, a file" },
            ]);
            int rm = rows.FindIndex(r => r.Label == "Remove from Want to read");
            if (rm > 0) rows.Insert(rm, new(null, false, "Saved title", false, "", () => { }) { Heading = true });
            Log.Info($"TV Want to read: ⋯ for {i.VnId}: {string.Join(", ", rows.Where(r => !r.Heading).Select(r => r.Label))}"); // v1.72 verification
            OpenTvSheet(i.Title, "Manage saved title", rows, sheetAnchor, "want-actions", focusKey: focusKey);
            return;
        }
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu") };
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = i.Title, Tag = "Want to read" });
        menu.Items.Add(new Separator());
        foreach (var (label, glyph, run, primary) in actions)
        {
            if (label.StartsWith("Remove", StringComparison.Ordinal)) menu.Items.Add(new Separator());
            var mi = new MenuItem { Header = label, Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 14 }, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal };
            mi.Click += (_, _) => { menu.IsOpen = false; run(); };
            System.Windows.Automation.AutomationProperties.SetName(mi, label);
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = anchor ?? WantMoreButton;
        menu.Placement = anchor is ListBoxItem ? PlacementMode.Right : PlacementMode.Bottom;
        var back = PadNavigator.FocusOf(this) as FrameworkElement;
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!OwnedWindows.OfType<Window>().Any(w => w.IsVisible) && _vm.Page == LibraryPage.WantToRead && back is { IsVisible: true } && PadNavigator.FocusOf(this) is not TextBox)
                PadNavigator.SetFocus(back);
        }, DispatcherPriority.Loaded);
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(() => menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsEnabled && m.Header is string)?.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>v1.54 a stand-in card for a saved-only work (the poster tools take a card); it is never added to the library.</summary>
    private static EntryViewModel WantProxy(WantToReadItem i) =>
        new(new LibraryEntry { Id = new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("want:" + i.VnId))), Title = i.Title, VndbId = i.VnId }, deferArtwork: true);

    /// <summary>v1.54 Edit poster: the current poster (yours, else the cached VNDB cover) in the poster editor.</summary>
    private void EditWantPoster(WantToReadItem i, FrameworkElement anchor, Action back)
    {
        string? rel = i.PosterArt?.File ?? (i.CoverHidden ? null : i.CoverFile);
        if (rel is null || !File.Exists(Path.Combine(S.Paths.Root, rel))) { ShowTvToast("No poster to edit yet", ok: false, sub: "Find a poster first"); back(); return; }
        Log.Info($"Want to read: Edit poster for {i.VnId} ({(i.PosterArt is null ? "VNDB cover" : "own poster")})");
        OpenPosterEditor(WantProxy(i), rel, i.PosterArt is null ? "VNDB cover" : "your poster", back, start: i.PosterArt?.Framing, saved: back, want: i, sourceUrl: i.PosterArt?.SourceUrl ?? i.ImageUrl);
    }

    /// <summary>v1.54 Find a poster for a saved work: the library's poster search (VNDB's cover first); the chosen one opens in the editor.</summary>
    private void FindWantPoster(WantToReadItem i, FrameworkElement anchor, Action back)
    {
        Log.Info($"Want to read: Find a poster for {i.VnId}");
        if (TvSheetOpen) CloseTvSheet("find a poster", null);
        OpenBgFind(WantProxy(i), anchor, back, poster: true);
        if (_bgFind is { } f) f.Want = i;
    }

    private static readonly HashSet<string> WantPanelActions = ["View on Steam", "Open on VNDB"];

    private void WantImportSteam(int appId)
    {
        if (_want is not { } c) return;
        var vnId = c.VnId;
        Log.Info($"Want to read: import from Steam requested for {vnId} (AppID {appId})");
        if (_tv)
        {
            // v1.50 TV: the in-app picker with the AppID chosen (the user confirms with Import); the editions are linked as before
            var anchor = PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot;
            OpenAddFromSteam(anchor, "Want to read", appId, added => // v1.62 Add from Steam (was the Import from Steam sheet)
            {
                var tvIds = _vm.Entries.Where(x => x.Model.Source == EntrySource.Steam && x.Model.SteamAppId == appId).Select(x => x.Id).ToList();
                foreach (var id in tvIds) Wishlist.Link(vnId, id);
                _wantInstalled = null;
                ReloadWant(vnId, keepScroll: true);
                _vm.SetStatus(tvIds.Count > 0 ? $"“{c.Title}” is in your library. Keep it in Want to read or remove it." : "Nothing was imported.");
            });
            return;
        }
        var ids = ImportFromSteam(appId, this);
        foreach (var id in ids) Wishlist.Link(vnId, id);
        _wantInstalled = null;
        ReloadWant(vnId, keepScroll: true);
        _vm.SetStatus(ids.Count > 0 ? $"“{c.Title}” is in your library. Keep it in Want to read or remove it." : "Nothing was imported.");
    }

    /// <summary>v1.59 Add to Library from Want to read (menu, sheet, Details): the card, then the panel shows In Library · Open.</summary>
    private void WantAddToLibrary(WantCard c, string how)
    {
        var vnId = c.VnId;
        var vm = AddWantItemToLibrary(c.Item, $"Want to read ({how})");
        if (vm is null) return;
        _wantInstalled = null;
        ReloadWant(vnId, keepScroll: true);
    }

    private void WantAddLocal()
    {
        if (_want is not { } c) return;
        var vnId = c.VnId;
        var id = AddLocalEdition(c.Item, this);
        if (id is Guid g) Wishlist.Link(vnId, g);
        ReloadWant(vnId, keepScroll: true);
        _vm.SetStatus(id is null ? "No edition was added." : $"Added a local edition of “{c.Title}”. Keep it in Want to read or remove it.");
    }

    /// <summary>Opening a page is always an explicit action: only store.steampowered.com and vndb.org.</summary>
    private static void WantOpenUrl(string url, string host)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host != host) return;
        Log.Info($"Want to read: opening {u.AbsoluteUri}");
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_NO_LAUNCH") == "1") { Log.Info("Debug: page not opened (VNLIBRARY_DEBUG_NO_LAUNCH)"); return; }
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Warn(ex.Message); }
    }

    // ---------- Update from VNDB: spinner, result and retry (one request per work) ----------

    private readonly Dictionary<string, WantRefreshOutcome> _wantRefresh = new();
    private bool _wantSpinning;

    private WantRefreshOutcome? WantRefreshState(string vnId) => _wantRefresh.TryGetValue(vnId, out var o) ? o : null;

    private async Task WantFetch(WantCard c, bool auto)
    {
        string id = c.VnId, title = c.Title;
        if (WantRefreshState(id) == WantRefreshOutcome.Busy) { Log.Info($"Want to read: update for {id} already running; press ignored"); return; }
        if (Wishlist.IsFetching(id))
        {
            // Started elsewhere (Discover fetches details right after Save): show it as running here too, until it ends.
            _wantRefresh[id] = WantRefreshOutcome.Busy;
            PaintWantRefresh();
            _vm.SetStatus(WantRefresh.StatusText(WantRefreshOutcome.Busy, title, null));
            while (Wishlist.IsFetching(id)) await Task.Delay(250);
            _wantRefresh.Remove(id);
            _vm.SetStatus(Wishlist.Get(id)?.DetailsUtc is not null ? $"Details for “{title}” saved for offline browsing." : "Offline or VNDB unavailable: showing what was saved. Use Update from VNDB to try again.");
            PaintWantRefresh();
            return;
        }
        _wantRefresh[id] = WantRefreshOutcome.Busy;
        PaintWantRefresh();
        _vm.SetStatus(WantRefresh.StatusText(WantRefreshOutcome.Busy, title, null));
        Log.Info($"Want to read: update from VNDB for {id} started ({(auto ? "first view" : "button")})");
        var (outcome, item, error) = await Wishlist.RefreshAsync(id);
        if (outcome == WantRefreshOutcome.Busy) outcome = WantRefreshOutcome.Failed;
        if (outcome == WantRefreshOutcome.Updated && item is not null) await CacheWantArtAsync(item);
        _wantRefresh[id] = outcome;
        Log.Info($"Want to read: update for {id} finished: {outcome}{(error is null ? "" : $" ({error})")}");
        _vm.SetStatus(auto && outcome == WantRefreshOutcome.Failed ? "Offline or VNDB unavailable: showing what was saved. Use Update from VNDB to try again."
            : WantRefresh.StatusText(outcome, item?.Title ?? title, error), error: !auto && outcome == WantRefreshOutcome.Failed);
        if (auto && outcome == WantRefreshOutcome.Failed) _wantRefresh.Remove(id);
        PaintWantRefresh();
        if (outcome is WantRefreshOutcome.Updated or WantRefreshOutcome.AlreadyUpToDate)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            t.Tick += (_, _) => { t.Stop(); if (WantRefreshState(id) == outcome) { _wantRefresh.Remove(id); PaintWantRefresh(); } };
            t.Start();
        }
    }

    /// <summary>After an update: download the first screenshot the content filter allows as wide artwork (into the screenshot
    /// cache), so the page can show it offline later. Failures are quiet (the theme background stays).</summary>
    private async Task CacheWantArtAsync(WantToReadItem item)
    {
        var first = WantPage.ArtCandidates(item).FirstOrDefault() ?? (_tv ? WantPage.ArtFallbacks(item).FirstOrDefault() : null); // v1.58 a smaller screenshot for the TV scene
        if (first is null) return;
        try
        {
            var p = await S.Screenshots.GetAsync(first.Url);
            Log.Info($"Want to read: wide artwork for {item.VnId} {(p is null ? "not cached" : "cached")}");
            if (p is not null && _want?.VnId == item.VnId && WantPageShown) { _heroKey = null; if (_tv) UpdateTvArt(); else UpdateHero(); }
        }
        catch (Exception ex) { Log.Warn($"Want to read: wide artwork for {item.VnId} not cached: {ex.Message}"); }
    }

    /// <summary>The shown work's update state on the Desktop and TV buttons: spinner + "Updating…", then the result; a failure keeps "Retry update".</summary>
    private void PaintWantRefresh()
    {
        if (_tv) QueueTvHints(); // v1.25: the A hint names the button's current state (Retry update, Updating…)
        var o = _want is { } c ? WantRefreshState(c.VnId) : null;
        bool busy = o == WantRefreshOutcome.Busy;
        string text = WantRefresh.ButtonText(o);
        string glyph = o switch { WantRefreshOutcome.Updated or WantRefreshOutcome.AlreadyUpToDate => "", WantRefreshOutcome.Failed => "", _ => "" };
        Brush? brush = o switch
        {
            WantRefreshOutcome.Updated or WantRefreshOutcome.AlreadyUpToDate => (Brush)FindResource("OkBrush"),
            WantRefreshOutcome.Failed => (Brush)FindResource("WarnBrush"),
            _ => null,
        };
        WantRefreshText.Text = TvWantRefreshText.Text = text;
        WantRefreshIcon.Text = TvWantRefreshIcon.Text = glyph;
        if (brush is null) { WantRefreshIcon.ClearValue(TextBlock.ForegroundProperty); TvWantRefreshIcon.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) }); }
        else { WantRefreshIcon.Foreground = brush; TvWantRefreshIcon.Foreground = brush; }
        WantRefreshIcon.Visibility = TvWantRefreshIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        WantRefreshSpinner.Visibility = TvWantRefreshSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        string name = busy ? "Updating from VNDB" : o == WantRefreshOutcome.Failed ? "Retry update from VNDB" : "Update details from VNDB";
        System.Windows.Automation.AutomationProperties.SetName(WantRefreshButton, name);
        System.Windows.Automation.AutomationProperties.SetName(TvWantRefresh, $"TV {name}");
        WantRefreshButton.ToolTip = busy ? "Updating… (already running for this work)" : o == WantRefreshOutcome.Failed ? "The last update failed. Press to try again." : null;
        if (busy && !_wantSpinning)
        {
            _wantSpinning = true;
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever };
            WantRefreshSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
            TvWantRefreshSpin.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        else if (!busy && _wantSpinning)
        {
            _wantSpinning = false;
            WantRefreshSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            TvWantRefreshSpin.BeginAnimation(RotateTransform.AngleProperty, null);
        }
    }

    // ---------- Artwork ----------

    /// <summary>
    /// Wide artwork for a saved work, from what is already on this PC (never downloads): a library edition of the work with wide
    /// art, else the first VNDB screenshot that passes the library's backdrop filter and is in the screenshot cache (one without
    /// game UI preferred, as for games). Nothing suitable: <see cref="HeroArtChoice.None"/> (the quiet theme background).
    /// </summary>
    private static HeroArtChoice ResolveWantArt(WantToReadItem item, IReadOnlyList<LibraryEntry> linked, Core.Storage.AppPaths paths, ScreenshotCache screenshots)
    {
        // v1.31 the user's own background (a copy in the data folder, with its framing) comes first; Reset returns to the rest
        if (item.BackgroundArt is { } ba && Path.Combine(paths.Root, ba.File) is var bp && File.Exists(bp) && Art.PixelSize(bp) is { } bs)
            return new HeroArtChoice(HeroArtKind.Background, HeroDisplay.Wide, bp, ba.SourceUrl, new ImageSize(bs.Width, bs.Height), ba.Framing);
        foreach (var e in linked)
        {
            var c = ResolveHeroArt(e, paths, screenshots, allowDownload: false);
            if (c.Display == HeroDisplay.Wide && c.Path is not null) return c;
        }
        (string Path, VndbImage Shot, GameUiReport Ui)? withUi = null;
        foreach (var shot in WantPage.ArtCandidates(item).Take(6))
        {
            if (screenshots.TryGet(shot.Url) is not { } p) continue;
            var ui = Art.GameUi(p) ?? default;
            var choice = new HeroArtChoice(HeroArtKind.Screenshot, HeroDisplay.Wide, p, shot.Url, new ImageSize(shot.Width, shot.Height), null);
            if (!ui.HasUi) return choice;
            withUi ??= (p, shot, ui);
        }
        if (withUi is { } w)
            return new HeroArtChoice(HeroArtKind.Screenshot, HeroDisplay.Wide, w.Path, w.Shot.Url, new ImageSize(w.Shot.Width, w.Shot.Height), GameUiDetector.CropAway(w.Ui));
        return HeroArtChoice.None;
    }

    /// <summary>v1.58 TV only: a smaller landscape screenshot of the same work already in the cache (none wide enough for the rule above).</summary>
    private static HeroArtChoice ResolveWantFallbackShot(WantToReadItem item, ScreenshotCache screenshots)
    {
        foreach (var shot in WantPage.ArtFallbacks(item).Take(6))
            if (screenshots.TryGet(shot.Url) is { } p)
                return new HeroArtChoice(HeroArtKind.Screenshot, HeroDisplay.Wide, p, shot.Url, new ImageSize(shot.Width, shot.Height), Art.GameUi(p) is { HasUi: true } ui ? GameUiDetector.CropAway(ui) : null);
        return HeroArtChoice.None;
    }

    /// <summary>The saved work whose artwork the banner / TV backdrop shows now (null: a library game's).</summary>
    private (WantToReadItem Item, List<LibraryEntry> Linked)? WantArtSubject()
    {
        if (!WantPageShown || _want is not { } c) return null;
        var lib = _vm.Entries.Select(x => x.Model).ToList();
        var ids = WantToRead.Match(c.Item, lib).Select(m => m.EntryId).ToHashSet();
        return (c.Item, lib.Where(e => ids.Contains(e.Id)).ToList());
    }

    // ---------- Navigation (Desktop: top bar / LB RB; TV: header tab / LB RB; Discover → Save → Open list) ----------

    /// <summary>Show the Want to read page (Desktop or TV), optionally selecting a saved work, with focus on it.</summary>
    public void OpenWishlist(FrameworkElement? origin, string how, string? select = null, bool tab = false)
    {
        if (select is not null) _wantSelectedId = WantToRead.NormalizeId(select) ?? _wantSelectedId;
        Log.Info($"Want to read page ({how}){(_tv ? " in TV Mode" : "")}{(select is null ? "" : $", selecting {select}")}");
        if (_tv) TvSwitch(LibraryPage.WantToRead, how);
        else
        {
            if (_vm.Page != LibraryPage.WantToRead) _vm.Page = LibraryPage.WantToRead;
            else ReloadWant(_wantSelectedId, keepScroll: true);
            if (select is not null) ShowWant(_wantCards.FirstOrDefault(c => c.VnId == _wantSelectedId), keepScroll: true);
            Dispatcher.BeginInvoke(() => FocusWantCard(null), DispatcherPriority.Loaded);
        }
    }

    /// <summary>TV Mode: the page's visibility, a fresh list when it opens, and the scroll position back where it was.</summary>
    private void OnTvPageShown(LibraryPage from, LibraryPage to)
    {
        if (from == LibraryPage.WantToRead && to != LibraryPage.WantToRead) _wantScrollTv = TvWantScroll.VerticalOffset;
        if (to == LibraryPage.WantToRead && from != LibraryPage.WantToRead)
        {
            ReloadWant(_wantSelectedId, keepScroll: true);
            double back = _wantScrollTv;
            Dispatcher.BeginInvoke(() => { if (_tvPage == LibraryPage.WantToRead) { V8WantScrollTo(back, animate: false); V7SnapWantOffset("page shown"); } }, DispatcherPriority.Loaded); // v1.77 on a row boundary
        }
        if (from != to && !DebugNoFx("artskip")) { _heroKey = null; UpdateTvArt(); }
    }
}
