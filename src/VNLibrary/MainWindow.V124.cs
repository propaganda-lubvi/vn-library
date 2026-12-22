using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.ViewModels;
using VNLibrary.Views;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Saves;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.24 TV Details focus order. The panel is a fixed header (Play, Note, Status, Close) over a scrolling body (About, Newest
/// save, Screenshots). D-pad moves follow the reading order (<see cref="OrderedNav"/>) instead of plain geometry, which used to
/// jump from a screenshot straight to a header button: inside the screenshot grid first, then the source tabs, then Show
/// thumbnail, then About (its text is a reading target of its own when there is no Read more), and only from About up into
/// the header.
/// </summary>
public partial class MainWindow
{

    // ---------- Game menu children: B goes back to the menu row that opened them ----------

    /// <summary>Details opened from the game menu: reopens the menu on its Details row (null: Details was opened directly).</summary>
    private Action? _tvDetailsReturn;
    /// <summary>Technical details opened from the game menu: reopens Artwork &amp; more on that row.</summary>
    private Action? _tvOverlayReturn;

    /// <summary>After a dialog opened from the game menu closes (Artwork, Game settings): back to the same menu row.</summary>
    private void ReturnToTvMenu(Action reopen, string what)
    {
        if (!_tv) return;
        Log.Info($"TV game menu: {what} closed; back to its row");
        reopen();
    }

    // ---------- Controller settings as a TV page ----------

    private ControllerWindow? _tvCtl;
    private EntryViewModel? _tvCtlVm;
    private Action? _tvCtlReturn;
    private bool TvControllerOpen => TvControllerPage.Visibility == Visibility.Visible;

    /// <summary>TV: the game's controller settings inside TV Mode (Desktop keeps its window).</summary>
    private void OpenTvController(EntryViewModel target, Action? back)
    {
        if (!_tv) { OpenController(target); return; }
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == target.Id);
        if (vm is null) return;
        Log.Info($"Controller settings for {vm.Id} ('{vm}') as a TV page");
        var dlg = new ControllerWindow(vm.Model);
        var root = dlg.Detach();
        root.LayoutTransform = new ScaleTransform(1.3, 1.3); // desktop-sized form at couch size (TV scaling comes on top)
        _tvCtl = dlg; _tvCtlVm = vm; _tvCtlReturn = back;
        dlg.Finished += ok => CloseTvController(ok);
        // v1.25: the card is sized by layout (stretch with margins, at most 1500×960), so it always fits the screen at every TV UI
        // size and window size; a width computed at open time could be wider than the screen (owner photo: text cut on the right).
        TvControllerHost.Child = root;
        TvControllerPage.Visibility = Visibility.Visible;
        if (Animate) PanelEntrance(TvControllerCard, 180, 16); // v1.25
        Dispatcher.BeginInvoke(() =>
        {
            dlg.FocusFirst(); // v1.60.1 the top row of the form (v1.60 landed on Cancel in the footer)
            QueueTvHints();
            Log.Info($"TV controller page: focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void CloseTvController(bool saved)
    {
        if (_tvCtl is not { } dlg || _tvCtlVm is not { } vm) return;
        _tvCtl = null; _tvCtlVm = null;
        var back = _tvCtlReturn; _tvCtlReturn = null;
        TvControllerHost.Child = null;
        TvControllerPage.Visibility = Visibility.Collapsed;
        try { dlg.Close(); } catch (InvalidOperationException) { }
        if (saved && dlg.EntryChanged)
        {
            vm.Refresh();
            SaveLibrary();
            UpdateCaptureHook();
            UpdateGallery(selectionChanged: false);
        }
        Log.Info($"TV controller page closed ({(saved ? "saved" : "cancelled")})");
        if (back is not null && _tv) back();
        else Dispatcher.BeginInvoke(EnsureTvFocus, DispatcherPriority.Loaded);
        QueueTvHints();
    }

    /// <summary>Controller commands on the TV controller page: the D-pad moves row by row, A presses, B cancels, X / Y do nothing.</summary>
    private void HandleTvControllerPad(NavCommand cmd)
    {
        switch (cmd)
        {
            case NavCommand.Back: _tvCtl?.Cancel(); break;
            case NavCommand.Accept:
                if (PadNavigator.FocusOf(this) is FrameworkElement f && TvControllerHost.IsAncestorOf(f)) PadNavigator.Activate(f);
                break;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                // v1.60.1 row by row through the whole form (rows below the fold included), the focused row scrolled into view
                var moved = _tvCtl?.PadMove(cmd);
                if (moved is not null) Dispatcher.BeginInvoke(() => { if (_tvCtl is { } c) Log.Info($"TV controller page: {cmd} → {c.DescribeView(moved)}"); }, DispatcherPriority.Loaded);
                break;
        }
    }

    /// <summary>Keyboard on the TV controller page: Set key… captures the next key; Esc cancels; the rest is the form's own.</summary>
    private bool TvControllerKey(KeyEventArgs e)
    {
        if (!TvControllerOpen || _tvCtl is not { } dlg) return false;
        if (dlg.IsCapturingKey) { dlg.ForwardKey(e); return true; }
        if (e.Key == Key.Escape) { e.Handled = true; dlg.Cancel(); return true; }
        return false;
    }

    // ---------- TV UI size ----------

    /// <summary>Settings changed the TV UI size: re-scale now (the layout re-flows; focus stays where it is).</summary>
    public void ApplyTvUiSize()
    {
        if (!_tv) return;
        UpdateTvScale();
        Dispatcher.BeginInvoke(() =>
        {
            if (TvDetailsOpen) FitTvAbout();
            if (PadNavigator.FocusOf(this) is FrameworkElement f && TvRoot.IsAncestorOf(f)) TvReveal(f);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Height (layout units) the sheets and pages may use: the TV layout minus the footer and some air.</summary>
    /// <summary>
    /// Height (TV layout units) the TV pages and sheets may use: the header and content rows they cover. v1.25: without the
    /// footer row (it stays visible below them); counting it made the Controller card run off the top at Large TV UI.
    /// </summary>
    private double TvOverlayRoom()
    {
        if (TvSheet.Parent is not Grid host || host.ActualHeight <= 0) return 1080 - 94;
        double footer = host.RowDefinitions.Count > 2 ? host.RowDefinitions[2].ActualHeight : 0;
        return Math.Max(300, host.ActualHeight - footer);
    }

    // ---------- Section 3: TV launch menu (A on a Library cover) ----------

    /// <summary>Newest save chosen in the launch menu: once the save section has read the saves, focus goes to it.</summary>
    private bool _tvFocusSaveWhenReady;

    /// <summary>A on a TV Library cover: the launch menu when it's on in Settings, else the game starts at once (as before).</summary>
    private void TvCoverAccept(EntryViewModel vm, FrameworkElement cover)
    {
        if (!S.Settings.TvLaunchSheet) { Launch(vm, "TV Mode Library"); return; }
        OpenTvLaunchSheet(vm, cover, null);
    }

    /// <summary>
    /// v1.83 the Quick menu (the FLOWERS reference): a compact panel on the left with the artwork visible to the right. The title, one
    /// line of real information (installation · play time · status), then Play / Continue (the usual launch and its checks), Add to /
    /// Remove from favorites, Details, Add to / Remove from Play Next (the real queue), Add to collection (the manual collection picker)
    /// and More actions (the five-section Game menu). It opens on Play. A presses the focused row; while this menu has the input Y
    /// toggles Favorite, X opens Details and ≡ opens More actions. A child screen comes back to its row; B closes the menu and focus
    /// returns to the poster it was opened from. A repeated press (a held button, a double A) never toggles twice or queues twice.
    /// </summary>
    private void OpenTvLaunchSheet(EntryViewModel vm, FrameworkElement cover, string? focusKey)
    {
        // v1.29: back to where A was pressed (a rail cover, a Library cover or a Play Next poster)
        var restore = TvGameRestore(vm, cover.Tag as string is { Length: > 0 } ct ? ct : "cover", (cover.DataContext as PlayNextRowViewModel)?.Id);
        void Back(string key) => OpenTvLaunchSheet(vm, cover, key);
        string originPart = cover.Tag as string is { Length: > 0 } op ? op : "cover";
        Guid? originRow = (cover.DataContext as PlayNextRowViewModel)?.Id;
        bool Once(string what)
        {
            long now = Environment.TickCount64;
            if (_qmLast is { } l && l.What == what && l.Id == vm.Id && now - l.At < 450) { Log.Info($"Quick menu: repeated {what} ignored"); return false; }
            _qmLast = (vm.Id, what, now);
            return true;
        }
        string play = vm.NoCopy ? vm.PlayLabel : vm.HasBeenPlayed || vm.EffectiveLastPlayedUtc is not null ? "Continue" : "Play";
        int queued = _queue.IndexOf(vm.Id);
        var mine = _vm.Collections.Items.Where(c => _vm.Collections.Contains(c.Id, vm.Id)).Select(c => c.Name).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        var rows = new List<SheetRow>
        {
            new(null, false, play, false, play, () => Launch(vm, "TV Quick menu")) { Glyph = "", Primary = true, Key = "play", Shortcut = ("A", "Enter") },
            new(null, false, vm.IsFavorite ? "Remove from favorites" : "Add to favorites", false, vm.IsFavorite ? "Remove from favorites" : "Add to favorites",
                () => { if (Once("fav")) ToggleFavorite(vm); Back("fav"); }) { Glyph = vm.IsFavorite ? "" : "", Key = "fav", Stay = true, Shortcut = ("Y", "F") },
            new(null, false, "Details", false, "Details", () => OpenTvDetails(vm, originPart, "Quick menu")) { Glyph = "", Key = "details", Shortcut = ("X", "I") },
            new(null, false, queued >= 0 ? "Remove from Play Next" : "Add to Play Next", false, queued >= 0 ? $"Remove from Play Next (#{queued + 1})" : "Add to Play Next",
                () => { if (Once("queue")) TogglePlayNext(vm, "TV Quick menu"); Back("queue"); })
                { Glyph = queued >= 0 ? "" : "", Key = "queue", Stay = true, Note = queued >= 0 ? $"#{queued + 1} of {_queue.Count}" : _queue.Count > 0 ? $"{_queue.Count} in queue" : "" },
            new(null, false, "Add to collection", false, "Add to collection", () => OpenTvGameCollections(vm, cover, originPart, originRow, back: () => Back("collection")))
                { Glyph = "", Key = "collection", Opens = true, Note = mine.Count == 0 ? "" : mine.Count == 1 ? mine[0] : $"In {mine.Count}" },
            new(null, false, "More actions", false, "More actions: artwork, notes, controller, game settings", () =>
            {
                _tvGameMenuParent = () => { _tvGameMenuParent = null; Back("more"); }; // B in the Game menu: back to this row
                OpenTvGameSheet(vm, cover, originPart, originRow);
            }) { Glyph = "", Shortcut = ("≡", "M"), Stay = true, Key = "more", Sub = "Artwork, notes, controller, game settings" },
        };
        OpenTvSheet(vm.Title, GmMetaLine(vm, quick: true), rows, cover, "launch menu", focusKey: focusKey, onCancel: restore, width: 940, leftPanel: true,
            cardHints: [("A", "Enter", "Select", NavCommand.Accept), ("B", "Esc", "Close", NavCommand.Back)]);
    }

    private (Guid Id, string What, long At)? _qmLast;

    /// <summary>Newest save chosen: focus Show thumbnail (or the section's place) once the saves are read, with the section in view.</summary>
    private void FocusTvSaveSection()
    {
        if (!_tvFocusSaveWhenReady || !TvDetailsOpen) return;
        // v1.29: the newest save is part of Read more; it opens with the save in view once the saves have been read.
        if (TvSaveSection.Visibility == Visibility.Visible && TvSaveWhen.Text is { Length: > 0 } t && t != "Checking…")
        {
            _tvFocusSaveWhenReady = false;
            FitTvAbout();
            SetTvReadMore(true, "launch menu: Newest save", focusSave: true);
        }
    }

    // ---------- Section 3: My Collections page (TV Library) ----------

    private bool TvCollectionsOpen => TvCollectionsPage.Visibility == Visibility.Visible;

    /// <summary>My Collections: All games, every collection (cover mosaic, name, count) and Manage…; focus on <paramref name="focusId"/>'s card.</summary>
    private void OpenTvCollectionsPage(Guid? focusId, string how, bool focusSection = false, bool focusSort = false)
    {
        if (TvDetailsOpen) CloseTvDetails("My Collections", refocus: false, animate: false);
        if (DiscoverOpen) HideDiscoverPage(); // v1.27 tabs
        var fromTab = CurrentTvTab;
        _tvColSub = false;
        if (_tvPage != LibraryPage.Library) ShowTvPage(LibraryPage.Library);
        bool back = how == "B in a collection";
        // v1.25: remember the view it was opened from (the shown collection and the focused game), so B on the overview returns there.
        if (!back && !TvCollectionsOpen)
            _tvCollectionsPrev = (_vm.ActiveCollectionId, (TvGameOf(PadNavigator.FocusOf(this) as FrameworkElement) ?? _vm.Selected)?.Id);
        TvCollectionsGrid.Children.Clear();
        Button? focus = null;
        // v1.29: All games, Favorites, your collections; then the built-in smart collections in a collapsed section
        var tiles = CollectionTiles();
        if (focusId is Guid fg && tiles.FirstOrDefault(x => x.Id == fg) is { } ft0 && InSmartSection(ft0)) _tvSmartOpen = true; // B from one of them: its tile
        var main = tiles.Where(x => !InSmartSection(x)).ToList();
        var smartTiles = tiles.Where(InSmartSection).ToList();
        void AddTile(CollectionTile t)
        {
            var b = BuildCollectionTile(t, tv: true);
            b.Click += (_, _) => EnterTvCollection(t.Id);
            TvCollectionsGrid.Children.Add(b);
            if (t.Id == focusId && (focusId is not null || focus is null)) focus = b;
        }
        // v1.61.3 every card in one flow, the built-in smart collections as ordinary cards after yours (1.61.2 put them behind a wide
        // "Smart collections" row between the cards, which broke the grid and left a gap); the same order as the Wallpaper strip
        _ = main; _ = smartTiles;
        foreach (var t in tiles) AddTile(t);
        if (focusSection) focus = null;
        if (focusSort) focus = MutedOn ? TvHeadFilters : TvColSortButton; // v1.61.2 Muted: Sort is in Filters
        UpdateTvColSortText();
        var manage = new Button { Style = (Style)FindResource("TvButton"), Tag = "colmanage", Height = 60, Padding = new Thickness(26, 0, 26, 0), Margin = new Thickness(0, 88, 40, 40), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
            {
                new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 19, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "New, rename or delete…", VerticalAlignment = VerticalAlignment.Center },
            } } };
        System.Windows.Automation.AutomationProperties.SetName(manage, "Manage collections");
        manage.Click += (_, _) => OpenTvCollectionsSheet(manage);
        _ = manage; // v1.29: New collection and the sort are toolbar actions; rename / delete are in Y on a tile
        int n = _vm.Collections.Items.Count, smartN = _vm.SmartRules.Items.Count;
        string yours = $"{n} collection{(n == 1 ? "" : "s")}" + (smartN > 0 ? $" and {smartN} smart one{(smartN == 1 ? "" : "s")} of yours" : ""); // v1.26
        TvCollectionsSub.Text = n + smartN == 0
            ? "No custom collections. Choose New collection to make one; the built-in ones are below." // v1.61.3 short
            : $"{yours}. A opens one, Y shows its menu; B inside a collection comes back to its tile.";
        bool wasOpen = TvCollectionsOpen;
        TvCollectionsPage.Visibility = Visibility.Visible;
        // v1.27: from another tab it slides along the tabs (GoTvTab); back from a collection it rises as before
        if (!wasOpen && Animate && fromTab == TvTab.Collections) PageEntrance(TvCollectionsPage, dir: 0, subtleMs: 200);
        UpdateTvEmptyStates();
        double offset = back ? _tvCollectionsScroll : 0;
        TvCollectionsScroll.UpdateLayout();
        TvCollectionsScroll.ScrollToVerticalOffset(offset); // v1.25: back from a collection: where the overview was
        if (WallPage == "Collections" && (focus is null || focus.DataContext is CollectionTile))
        {
            // v1.56 the Wallpaper view: the same tile in the bottom strip
            var ft2 = (focus?.DataContext as CollectionTile) ?? tiles.FirstOrDefault(x => x.Id == focusId) ?? tiles.FirstOrDefault();
            if (ft2 is not null) _tvColLast = ft2.Id;
            _wallBuilt = null; RefreshWall();
            Dispatcher.BeginInvoke(() => { if (TvCollectionsOpen && !TvSheetOpen) { FocusWall(ft2); QueueTvHints(); } }, DispatcherPriority.Loaded);
            Log.Info($"TV My Collections opened ({how}, Wallpaper view): focus '{ft2?.Name}'");
            return;
        }
        var first = focus ?? TvCollectionsGrid.Children.OfType<Button>().First(b => b.IsVisible);
        if (first.DataContext is CollectionTile ft) _tvColLast = ft.Id;
        PadNavigator.SetFocus(first);
        Dispatcher.BeginInvoke(() => { PadNavigator.SetFocus(first); first.BringIntoView(new Rect(-30, -30, first.ActualWidth + 60, first.ActualHeight + 60)); QueueTvHints(); }, DispatcherPriority.Loaded);
        Log.Info($"TV My Collections opened ({how}): {n} collection(s), showing '{_vm.CollectionLabel}'; focus '{(first.DataContext as CollectionTile)?.Name ?? "Manage"}'{(back ? $", scroll {offset:0}" : "")}");
    }

    /// <summary>The view My Collections was opened from (B on the overview returns there), and the overview's scroll position.</summary>
    private (Guid? Collection, Guid? Game)? _tvCollectionsPrev;
    private double _tvCollectionsScroll;

    /// <summary>A on a card: the Library shows that collection (All games: everything) with focus on its first game.</summary>
    private void EnterTvCollection(Guid? id)
    {
        _tvCollectionsScroll = TvCollectionsScroll.VerticalOffset;
        Cue(UiCue.Confirm, "collection opened"); // v1.28
        CloseTvCollectionsPage(refocus: false);
        _tvColSub = true; _tvColLast = id; // v1.27 the My Collections tab stays lit; B comes back to this tile
        _tvRevealPending = true; // v1.25: the header settles, then the rows fade in
        if (Animate) { TvLibraryList.Opacity = 0; TvCollectionHead.Opacity = 0; } // no frame of the previous list before the reveal
        // v1.26: everything up to the first focused cover happens before the next frame, so the footer never shows the overview's
        // hints (or a removed tile's) while the collection opens: it names the destination's controls as soon as it takes input.
        ShowCollection(id, "My Collections");
        UpdateTvFilterBar();
        UpdateTvEmptyStates();
        TvRoot.UpdateLayout();
        if (_tvLibrary.Count > 0) FocusTvGame(_tvLibrary[0], "cover");
        else FocusTvGame(null, "cover");
        StartTvCollectionReveal();
        _tvHintsQueued = false;
        UpdateTvHints();
        Log.Info($"Collection '{_vm.CollectionLabel}' opened in TV Library ({_tvLibrary.Count} shown); focus {PadNavigator.DescribeFocus(this)}; hints: {System.Windows.Automation.AutomationProperties.GetHelpText(TvHints)}");
    }

    private void CloseTvCollectionsPage(bool refocus)
    {
        if (!TvCollectionsOpen) return;
        StopMotion(TvCollectionsPage);
        TvCollectionsPage.Visibility = Visibility.Collapsed;
        TvCollectionsGrid.Children.Clear();
        UpdateTvEmptyStates();
        if (refocus)
        {
            // v1.25: B on the overview: back to the view it was opened from (that collection or All games, on that game).
            var prev = _tvCollectionsPrev;
            _tvCollectionsPrev = null;
            if (prev is { } pv && pv.Collection != _vm.ActiveCollectionId) ShowCollection(pv.Collection, "back from My Collections");
            Dispatcher.BeginInvoke(() => FocusTvGame(prev?.Game is Guid gid ? _vm.Entries.FirstOrDefault(x => x.Id == gid) : null, "cover"), DispatcherPriority.Loaded);
            QueueTvHints();
        }
        // refocus: false — the caller moves focus and updates the footer itself (a queued update here would read the removed tile).
    }

    private void HandleTvCollectionsPad(NavCommand cmd)
    {
        switch (cmd)
        {
            case NavCommand.Back: // v1.27 a tab like the others: B goes to the header (Desktop Mode), B there comes back to the tile
                PadNavigator.SetFocus(TvDesktopButton); QueueTvHints(); Log.Info("TV My Collections: B → header"); break;
            case NavCommand.Accept:
                if (PadNavigator.FocusOf(this) is FrameworkElement f && TvCollectionsPage.IsAncestorOf(f)) PadNavigator.Activate(f);
                break;
            case NavCommand.Menu or NavCommand.Details: // v1.29 Y (and X, as before) on a tile: its collection menu
                if (PadNavigator.FocusOf(this) is FrameworkElement tf && TvCollectionsPage.IsAncestorOf(tf) && tf.DataContext is CollectionTile) OpenTvCollectionMenu(tf);
                break;
            case NavCommand.PrevTab or NavCommand.NextTab:
                _tvCollectionsPrev = null;
                StepTvTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); // v1.27 tabs
                break;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                var moved = PadNavigator.Move(TvCollectionsPage, cmd, null, (sv, d) => { if (d == NavCommand.Down) sv.ScrollToVerticalOffset(sv.VerticalOffset + 160); });
                if (moved is null && cmd == NavCommand.Up)
                {
                    // v1.27 above the first row: the header (the tabs), after showing the page from its top
                    TvCollectionsScroll.ScrollToVerticalOffset(0);
                    PadNavigator.SetFocus(TvTabCollections);
                    QueueTvHints();
                    break;
                }
                moved?.BringIntoView(new Rect(-30, -30, moved.ActualWidth + 60, moved.ActualHeight + 60));
                if (moved?.DataContext is CollectionTile mt) _tvColLast = mt.Id;
                QueueTvHints();
                break;
        }
    }

    // ---------- Section 4: Discover as a page of the main window ----------

    private Views.DiscoverWindow? _discover;
    private FrameworkElement? _discoverRoot, _discoverOrigin, _discoverFocus;
    private string _discoverKey = "";
    /// <summary>Discover was left for Want to read: B there comes back to it as it was.</summary>
    private bool _discoverParked;
    private bool DiscoverOpen => DiscoverPage.Visibility == Visibility.Visible || TvDiscoverPage.Visibility == Visibility.Visible;

    private void ShowDiscoverPage(List<Views.DiscoverGame> games, List<string> favorites, HashSet<string> owned, string? referenceVnId, FrameworkElement? origin)
    {
        string key = string.Join("|", games.Select(g => g.VnId)) + "#" + string.Join("|", favorites);
        bool reuse = _discover is not null && key == _discoverKey;
        if (!reuse)
        {
            _discover?.Cancel();
            _discover = new Views.DiscoverWindow(games, favorites, owned, referenceVnId: null);
            _discoverRoot = _discover.Detach();
            _discover.Finished += OnDiscoverFinished;
            _discover.ResultsChanged += OnDiscoverResultsChanged; // v1.27 TV poster strip
            _discover.SearchStateChanged += () => Dispatcher.BeginInvoke(UpdateTvDiscoverStatus, DispatcherPriority.Background); // v1.30
            _discover.TagMatchesChanged += BuildRefMatches;
            _discover.ApplySavedSource(S.Settings.DiscoverSource); // v1.34 the saved "Start from" (none saved: No starting game)
            _dSource = null;
            DebugFillDiscover(_discover);
            _discoverKey = key;
            _discoverFocus = null;
        }
        else _discover!.Resume();
        _discoverOrigin = origin;
        _discoverParked = false;
        HostDiscover();
        if (referenceVnId is not null) _discover!.StartMoreLike(referenceVnId);
        Log.Info($"Discover page shown ({(reuse ? "kept: same search, filters and results" : "new")}){(referenceVnId is null ? "" : $", more like {referenceVnId}")}");
    }

    /// <summary>Put the page into the Desktop or TV host (it moves with the mode) and focus where it was left.</summary>
    private void HostDiscover()
    {
        if (_discoverRoot is null) return;
        // v1.30: TV keeps the page attached between visits; re-hosting it re-templated and re-measured the whole
        // page (~110–180 ms stall right after entering the Discover tab).
        if (!(_tv && ReferenceEquals(TvDiscoverHost.Child, _discoverRoot)) || DebugNoFx("rehost")) { DiscoverHost.Child = null; TvDiscoverHost.Child = null; }
        if (_tv)
        {
            // v1.27 Discover is a tab: the strip on top, the form below it, the header and the other tabs stay.
            var fromTab = CurrentTvTab;
            if (TvDetailsOpen) CloseTvDetails("Discover", refocus: false, animate: false);
            if (TvCollectionsOpen) CloseTvCollectionsPage(refocus: false);
            if (_discoverRoot.LayoutTransform is not ScaleTransform { ScaleX: 1.3 }) _discoverRoot.LayoutTransform = new ScaleTransform(1.3, 1.3);
            _discover?.SetTabMode(true);
            if (!ReferenceEquals(TvDiscoverHost.Child, _discoverRoot)) TvDiscoverHost.Child = _discoverRoot;
            TvDiscoverPage.Visibility = Visibility.Visible;
            UpdateTvEmptyStates();
            SyncTvDiscoverStrip(arrive: false);
            UpdateTvDiscoverStatus();
            if (fromTab != TvTab.Discover) MarkTvPageCut($"{TvTabName(fromTab)} → Discover"); // v1.74.1 an immediate switch (was a page-layer fade)
            Dispatcher.BeginInvoke(() => { FocusTvDiscover(); QueueTvHints(); }, DispatcherPriority.Loaded);
            return;
        }
        else
        {
            _discoverRoot.LayoutTransform = Transform.Identity;
            _discover?.SetTabMode(false);
            DiscoverHost.Child = _discoverRoot;
            DiscoverPage.Visibility = Visibility.Visible;
        }
        Dispatcher.BeginInvoke(() =>
        {
            var target = _discoverFocus is { IsVisible: true } f && _discoverRoot.IsAncestorOf(f) ? f
                : _discover?.FindButton;
            if (target is not null) PadNavigator.SetFocus(target);
            target?.BringIntoView();
            if (_tv) QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void HideDiscoverPage()
    {
        _discoverFocus = PadNavigator.FocusOf(this) as FrameworkElement is { } f && (_discoverRoot?.IsAncestorOf(f) == true || (_tv && TvDiscoverInStrip(f))) ? f : _discoverFocus;
        DiscoverPage.Visibility = TvDiscoverPage.Visibility = Visibility.Collapsed;
        DiscoverHost.Child = null; // TV keeps it attached (collapsed): see HostDiscover
        if (DebugNoFx("rehost")) TvDiscoverHost.Child = null;
    }

    private void OnDiscoverFinished()
    {
        if (_discover is not { } d) return;
        HideDiscoverPage();
        if (d.WishlistRequested)
        {
            _discoverParked = true; // B on Want to read comes back here
            OpenWishlist(_discoverOrigin, d.WishlistSelect is null ? "Discover" : "Discover: Open list", d.WishlistSelect);
            return;
        }
        _discoverParked = false;
        Log.Info("Discover page closed");
        if (_tv) { GoTvTab(TvTab.Library, "Discover closed"); return; } // v1.27 (a tab has no Close; kept as a fallback)
        if (_discoverOrigin is { IsVisible: true } o) PadNavigator.SetFocus(o);
        else if (_tv) EnsureTvFocus();
        else FocusCover(null);
        if (_tv) QueueTvHints();
    }

    /// <summary>B on Want to read after arriving from Discover: back to Discover with its search, results and focus.</summary>
    private bool ResumeParkedDiscover(string how)
    {
        if (!_discoverParked || _discover is null) return false;
        _discoverParked = false;
        _discover.Resume();
        HostDiscover();
        Log.Info($"Discover page resumed ({how})");
        return true;
    }

    /// <summary>Controller on the Discover page: its own rules first (B: result → Save → Find suggestions), then B closes the page.</summary>
    private void HandleDiscoverPad(NavCommand cmd)
    {
        if (_discover is not { } d) return;
        if (_tv && cmd == NavCommand.Accept && PadNavigator.FocusOf(this) is TextBox dBox && _discoverRoot?.IsAncestorOf(dBox) == true) { OpenOsk(dBox, "A on Discover's tag search"); return; } // v1.25
        if (d.HandlePad(cmd)) return;
        switch (cmd)
        {
            case NavCommand.Back: d.Cancel(); OnDiscoverFinishedByBack(); break;
            case NavCommand.Accept:
                if (PadNavigator.FocusOf(this) is FrameworkElement f && _discoverRoot?.IsAncestorOf(f) == true) PadNavigator.Activate(f);
                break;
        }
    }

    private void OnDiscoverFinishedByBack()
    {
        Log.Info("Discover: B → back");
        HideDiscoverPage();
        _discoverParked = false;
        if (_discoverOrigin is { IsVisible: true } o) PadNavigator.SetFocus(o);
        else if (_tv) EnsureTvFocus();
        else FocusCover(null);
        if (_tv) QueueTvHints();
    }

    /// <summary>Keyboard on the Discover page: Esc goes back; everything else is the form's own (typing a tag, Enter, Tab).</summary>
    private bool DiscoverKey(KeyEventArgs e)
    {
        if (!DiscoverOpen) return false;
        if (_tv)
        {
            // v1.27 TV tab: sheets, the on-screen keyboard, the strip and the header use the TV keys; the form keeps its own typing.
            if (TvSheetOpen || OskOpen) return false;
            if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                e.Handled = true;
                StepTvTab(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "Ctrl+Shift+Tab" : "Ctrl+Tab");
                return true;
            }
            if (!(Keyboard.FocusedElement is DependencyObject kf && _discoverRoot?.IsAncestorOf(kf) == true)) return false;
            if (e.Key == Key.Escape) { e.Handled = true; HandleTvDiscoverPad(NavCommand.Back); }
            return true;
        }
        if (e.Key == Key.Escape) { e.Handled = true; HandleDiscoverPad(NavCommand.Back); }
        return true; // TV / shelf shortcuts never act behind the page
    }

    // ---------- Section 4: Want to read facts and screenshots ----------

    /// <summary>Chips for a saved work; "Time played" only when a library edition of it has play time (the largest one).</summary>
    private List<FactChip> WantChipsFor(WantToReadItem i, List<WantLibraryMatch> matches)
    {
        long? played = matches.Where(m => !m.Demo).Select(m => _vm.Entries.FirstOrDefault(x => x.Id == m.EntryId)?.EffectivePlaySeconds).Where(x => x is > 0).DefaultIfEmpty(null).Max(); // v1.39 a demo's play time isn't the work's
        return FactChips.For(i.Languages, i.Released, i.Releases.SelectMany(r => r.Platforms), i.LengthMinutes, i.LengthCategory, played, maxLanguages: _tv ? 3 : 4);
    }

    private void FillFactChips(Panel target, IReadOnlyList<FactChip> chips, bool tv)
    {
        target.Children.Clear();
        foreach (var c in chips)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(tv ? 12 : 9), Padding = tv ? new Thickness(12, 4, 14, 6) : new Thickness(8, 2, 10, 3), Margin = new Thickness(0, 0, tv ? 10 : 6, tv ? 10 : 6),
                Background = (Brush)FindResource(c.Kind == "played" ? "T_33F2A488" : "T_8C150F11"),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    new TextBlock { Text = c.Glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = tv ? 17 : 11.5, Margin = new Thickness(0, 1, tv ? 9 : 6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("AccentHoverBrush") },
                    new TextBlock { Text = c.Text, FontSize = tv ? 19 : 12.5, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") },
                } },
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, c.Name);
            target.Children.Add(chip);
        }
        target.Visibility = chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<VndbImage> _wantShots = new();

    /// <summary>
    /// Permitted VNDB screenshots of the shown work (the library's content filter). Tiles only for pictures already cached on
    /// this PC; nothing is downloaded while browsing. View opens the shared viewer, which fetches only the picture shown.
    /// </summary>
    private void ShowWantShots(WantToReadItem i)
    {
        _wantShots = ScreenshotPicker.Gallery(i.Screenshots).ToList();
        int n = _wantShots.Count;
        WantShotsSection.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantShots.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        WantShotTiles.Children.Clear();
        if (n == 0) return;
        WantShotsButton.Content = n == 1 ? "View screenshot" : $"View {n} screenshots";
        TvWantShotsText.Text = n == 1 ? "Screenshot" : $"Screenshots · {n}"; // v1.72 compact
        var cached = new List<(int Index, string Path)>();
        for (int k = 0; k < n && cached.Count < 3; k++)
        {
            var s = _wantShots[k];
            string? path = (s.Thumbnail is { } t ? S.Screenshots.TryGet(t) : null) ?? S.Screenshots.TryGet(s.Url);
            if (path is not null) cached.Add((k, path));
        }
        WantShotsNote.Text = cached.Count == 0 ? "Not downloaded yet; opening one fetches only that picture." : n > cached.Count ? $"{cached.Count} shown from this PC." : "";
        string vnId = i.VnId;
        foreach (var (index, path) in cached)
        {
            var tile = new Button { Style = (Style)FindResource("OutlineButton"), Tag = "wshot", Width = 150, Height = 88, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand };
            System.Windows.Automation.AutomationProperties.SetName(tile, $"Screenshot {index + 1} from VNDB");
            var img = new Image { Stretch = Stretch.UniformToFill };
            tile.Content = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = img };
            int at = index;
            tile.Click += (_, _) => OpenWantViewer(at, tile);
            WantShotTiles.Children.Add(tile);
            Task.Run(() => Art.Load(path, 300)).ContinueWith(t => { if (_want?.VnId == vnId) img.Source = t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        Log.Info($"Want to read: {n} permitted screenshot(s) for {vnId}, {cached.Count} shown from the cache (nothing downloaded)");
    }

    private void WantShots_Click(object sender, RoutedEventArgs e) => OpenWantViewer(0, sender as IInputElement);

    /// <summary>The shared screenshot viewer on a saved work's VNDB screenshots (explicit: fetches the picture shown).</summary>
    private void OpenWantViewer(int index, IInputElement? from)
    {
        if (_wantShots.Count == 0) return;
        _focusBeforeOverlay = from ?? Keyboard.FocusedElement;
        _viewerEntryId = Guid.Empty; // not a library edition: Set as banner doesn't apply
        _viewerWantId = _want?.VnId; // v1.31 Use as background / poster go to this saved title
        UpdateViewerArtActions();
        _viewerItems = _wantShots.Select(g => new ViewerItem(g, null)).ToList();
        _viewerIndex = Math.Clamp(index, 0, _viewerItems.Count - 1);
        ViewerOverlay.Visibility = Visibility.Visible;
        if (_tv && Animate) PanelEntrance(ViewerOverlay, 150, 0); // v1.25
        ResetViewerChrome();
        ViewerSetBanner.Visibility = Visibility.Collapsed; // not a library edition
        PadNavigator.SetFocus(ViewerClose);
        ShowViewerImage();
        if (_tv) QueueTvHints();
        Log.Info($"Viewer: Want to read screenshots {_viewerIndex + 1}/{_viewerItems.Count} for {_want?.VnId}");
    }
}
