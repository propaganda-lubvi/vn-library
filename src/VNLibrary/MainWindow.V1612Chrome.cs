using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.61.2 one Muted header on every main TV page, both shelves (Library's 1.61.1 header everywhere):
/// <list type="bullet">
/// <item>VN Library | Game Shelf, the plain-text tabs (underline = page, outline = controller focus), then on the right only what the page
/// needs: Search (Library, Want to read), + New collection (My Collections; label on hover / focus), Filters (the page's Sort, View and
/// filters), the avatar, the Settings gear and the power / ≡ menu (Minimize, Desktop Mode, Exit). No app icon, brand or clock; Desktop
/// Mode lives in the ≡ menu (F11 unchanged).</item>
/// <item>Pages drop their persistent Sort / View buttons, their page titles, repeated counts and "how to" lines: My Collections keeps the
/// tiles (the name and count under the carousel); Want to read shows its search row only after Search; Continue's View is in Filters;
/// Game Shelf's Want to play / Discover lose the near-black heading card (a short status line on light local shading where needed).</item>
/// <item>The page under a full-screen page (Details, My Profile, Settings) is never switched back to the old layout while covered.</item>
/// </list>
/// Default and OLED Black are unchanged.
/// </summary>
public partial class MainWindow
{
    private bool _mutedSlimApplied, _mutedPageApplied, _mutedWantSearch;

    /// <summary>The page under the Muted header, ignoring a full-screen page above it (null: Muted off, or the welcome screen).</summary>
    private string? MutedUnderPage()
    {
        if (!MutedOn || TvWelcomeOpen) return null;
        if (GsPageShown) return _gsTab == TvTab.Want ? "GsWant" : "GsDiscover";
        if (DiscoverOpen) return "Discover";
        if (TvCollectionsOpen) return "Collections";
        return _tvPage switch { LibraryPage.Continue => "Continue", LibraryPage.WantToRead => "Want", _ => "Library" };
    }

    /// <summary>A full-screen page covers the tabbed page (its header actions step aside; nothing under it changes).</summary>
    private bool MutedCovered => TvDetailsOpen || GsDetailsOpen || ProfileOpen || TvSettingsOpen || TvControllerOpen;

    private static void Vis(UIElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }

    private void HookMutedChrome()
    {
        TvHeadNew.Click += (_, _) => { Log.Info("Muted: + New collection (header)"); TvColNew_Click(TvHeadNew, new RoutedEventArgs()); };
        TvHeadSteam.Click += (_, _) => OpenAddFromSteam(TvHeadSteam, "header Steam button"); // v1.62
        // v1.65 the compact buttons' labels as a chip under the button (no layout width): Search and Filters stay put on hover / focus
        Controls.HoverLabel.Attach(TvHeadSteam, "Add from Steam");
        Controls.HoverLabel.Attach(TvHeadPick, "Pick something");
        Controls.HoverLabel.Attach(TvHeadPickLib, "Pick from my library");
        Controls.HoverLabel.Attach(TvHeadNew, "New collection");
        Controls.HoverLabel.Attach(TvHeadQuick, "Quick actions"); // v1.67 was an inline label: Filters moved under the pointer
        TvWantSearchBox.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_mutedWantSearch || TvWantSearchBox.IsKeyboardFocusWithin || OskOpen || WantFiltering) return;
            if (PadNavigator.FocusOf(this) is FrameworkElement f && TvWantToolbar.IsAncestorOf(f) && f.IsVisible) return; // moved to Search VNDB / Clear
            _mutedWantSearch = false; SyncMutedWall(); Log.Info("Muted: Want to read search row closed (empty)");
        }, DispatcherPriority.Background);
    }

    /// <summary>The header: slim on every Muted page; Search / + / Filters for the page under it (none while a full-screen page covers it).</summary>
    private void SyncMutedHeader(string? page, bool covered)
    {
        bool slim = page is not null;
        Vis(TvHeadSearch, !covered && page is "Library" or "Want");
        // v1.82.1 VN Library: Add from Steam is inside + Add game's menu (the separate Steam mark is gone); Game Shelf, which has no
        // + Add game, keeps it as its add action
        Vis(TvHeadSteam, !covered && page == "Library" && GamesActive);
        AlSyncHeader(page, covered); // v1.82 + Add game beside it (VN Library)
        Vis(TvHeadNew, !covered && page == "Collections" && WallPage != "Collections"); // v1.74 the Wallpaper view's + New tile is the create action
        Vis(TvHeadFilters, !covered && page is "Library" or "Collections" or "Continue" or "Want" or "GsWant");
        if (page != "Library" && TvHeadFiltersDot.Visibility != Visibility.Collapsed) TvHeadFiltersDot.Visibility = Visibility.Collapsed;
        // focus on a header action that just went away: the open page's tab
        if (!covered && PadNavigator.FocusOf(this) is FrameworkElement f && (ReferenceEquals(f, TvHeadSearch) || ReferenceEquals(f, TvHeadFilters) || ReferenceEquals(f, TvHeadNew) || ReferenceEquals(f, TvHeadSteam) || ReferenceEquals(f, _alHeadBtn)) && f.Visibility != Visibility.Visible)
        { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); }
        V8SyncHeader(page, covered); // v1.78 the shelf label at the right instead of the switcher and icons
        if (slim == _mutedSlimApplied) return;
        _mutedSlimApplied = slim;
        // Settings, the power / ≡ menu and Sync from phone as plain icons beside the avatar, the same focus outline as the tabs
        var st = (Style)FindResource(slim ? "TvTabMuted" : "TvButton");
        foreach (var (hb, pad) in new[] { (TvSettingsButton, 20.0), (TvWindowButton, 18.0), (TvPhoneSyncButton, 20.0) }) { hb.Style = st; hb.Padding = new Thickness(slim ? 12 : pad, 0, slim ? 12 : pad, 0); }
        TvPhoneSyncButton.Margin = new Thickness(0, 0, slim ? 6 : 26, 0);
        UpdateWindowGlyph();
        _tvHeaderRoom = -1; FitTvHeader();
        Log.Info(slim ? "Muted: one header on every page (no icon, brand or clock; Desktop Mode in the ≡ menu; page Sort / View in Filters)" : "Muted: regular header");
    }

    /// <summary>The pages' own controls under Muted (idempotent; restores them once when Muted goes off).</summary>
    private void MutedPageChrome(string? page)
    {
        bool m = page is not null;
        if (!m && !_mutedPageApplied) return;
        _mutedPageApplied = m;
        // My Collections: no title, no explanation (the empty state stays), Sort / View in Filters, New collection as the header's +
        bool colEmpty = _vm.Collections.Items.Count + _vm.SmartRules.Items.Count == 0;
        bool colWall = WallPage == "Collections";
        Vis(TvCollectionsToolbar, !m);
        Vis(TvCollectionsTitle, !m && !colWall);
        Vis(TvCollectionsSub, !m && !colWall); // v1.61.3 Muted: "No custom collections" sits beside + in the header
        _ = colEmpty;
        // Want to read: Sort / View in Filters; the search row after Search (or while it filters); no repeated count (the tab has it)
        Vis(TvWantSortButton, !m); Vis(TvWantViewButton, false); // v1.72 Want to read has one layout
        bool ws = !m || _mutedWantSearch || WantFiltering;
        Vis(TvWantSearchCell, ws); Vis(TvWantVndbSearch, true); // v1.75 Search VNDB is always in the toolbar (empty or filtered list, any card)
        if (!ws) Vis(TvWantSearchClear, false); else Vis(TvWantSearchClear, (TvWantSearchBox.Text ?? "").Trim().Length > 0);
        if (m) Vis(TvWantSortCount, false); else if (!m) Dispatcher.BeginInvoke(FitWantToolbar, DispatcherPriority.Loaded);
        // Continue: View in Filters
        Vis(TvQueueViewButton, !m);
        if (_wallBarView is not null) Vis(_wallBarView, !m);
        StyleGsHead(m);
    }

    // ---------- Game Shelf heading (Want to play, Discover) ----------

    private static readonly Brush GsHeadDark = Frozen(new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x0D, 0x0F)));
    private static readonly Brush GsHeadDarkLine = Frozen(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)));
    /// <summary>Muted: a light blue-grey shading behind the one status line (no card edge), so the backdrop stays visible.</summary>
    private static readonly Brush GsHeadMuted = Frozen(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromArgb(0x9C, 0x1B, 0x23, 0x35), 0), new(Color.FromArgb(0x70, 0x1B, 0x23, 0x35), 0.75), new(Color.FromArgb(0x00, 0x1B, 0x23, 0x35), 1),
    }, 0));

    /// <summary>v1.69 muted TEST: the same shading in plum.</summary>
    private static readonly Brush GsHeadPlum = Frozen(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromArgb(0x9C, 0x24, 0x20, 0x2B), 0), new(Color.FromArgb(0x70, 0x24, 0x20, 0x2B), 0.75), new(Color.FromArgb(0x00, 0x24, 0x20, 0x2B), 1),
    }, 0));

    private void StyleGsHead(bool muted)
    {
        if (GsHeadBox() is not { } hb || _gsTitle is null || _gsNote is null) return;
        _gsTitle.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
        hb.Background = muted ? (MtChosen ? GsHeadPlum : GsHeadMuted) : GsHeadDark;
        hb.BorderBrush = muted ? Brushes.Transparent : GsHeadDarkLine;
        hb.Padding = muted ? new Thickness(26, 8, 60, 10) : new Thickness(26, 10, 30, 14);
        _gsNote.FontSize = muted ? 22 : 21;
        _gsNote.Margin = new Thickness(0, muted ? 0 : 2, 0, 0);
        // nothing to say: no shading at all (the Wallpaper view hides the box itself)
        bool wall = WallPage == "Want" && GsPageShown;
        if (!wall) Vis(hb, !muted || _gsNote.Text.Length > 0);
    }

    /// <summary>Muted: the short status line of a Game Shelf page ("" = none). Explanations of what the buttons do are gone.</summary>
    private string GsMutedNote(int linked)
    {
        if (_gsTab == TvTab.Want) return _gdoc.Want.Count == 0 ? "Nothing saved yet. Find games on Discover and save them here." : $"{_gdoc.Want.Count} saved · {linked} installed";
        return _gsBusy ? $"Searching for “{_gsQuery}”…"
            : _gsQuery.Length == 0 ? ""
            : _gsResults.Count == 0 && S.Catalog.LastSearchUnreachable ? "The game catalog couldn't be reached (no connection?). You can still add a game by hand."
            : _gsResults.Count == 0 ? $"Nothing found for “{_gsQuery}”. Try another spelling, or add the game by hand."
            : $"{_gsResults.Count} result{(_gsResults.Count == 1 ? "" : "s")} for “{_gsQuery}”{GsSourceNote()}";
    }

    // ---------- Search and Filters on the other pages ----------

    /// <summary>Want to read: Search shows the search row (Search saved, Search VNDB) under the header and focuses the box.</summary>
    private void OpenMutedWantSearch(string how)
    {
        _mutedWantSearch = true;
        SyncMutedWall();
        TvWantToolbar.UpdateLayout();
        PadNavigator.SetFocus(TvWantSearchBox);
        Log.Info($"Muted: Want to read search row opened ({how}); focus {PadNavigator.DescribeFocus(this)}");
        QueueTvHints();
    }

    /// <summary>Filters on My Collections, Continue, Want to read and Want to play: the page's Sort and View (each returns to Filters).</summary>
    private void OpenMutedPageFilters(string page, string how, string? focusKey = null)
    {
        var a = (FrameworkElement)TvHeadFilters;
        var rows = new List<SheetRow>();
        string title = "Filters", sub = "";
        switch (page)
        {
            case "Collections":
                string cs = CollectionOrder.SortLabel(S.Settings.CollectionSort);
                rows.Add(new(null, false, "Sort", false, $"Sort collections: {cs}", () => OpenMutedColSort(a)) { Glyph = "\uE8CB", Note = cs, Opens = true, Key = "sort" });
                rows.Add(new(null, false, "View", false, $"Collections view: {PageView("Collections")}", () => OpenPageViewSheet("Collections", a)) { Glyph = "\uEB9F", Note = PageView("Collections"), Opens = true, Key = "view" });
                sub = "My Collections"; break;
            case "Continue":
                rows.Add(new(null, false, "View", false, $"Continue view: {PageView("Continue")}", () => OpenPageViewSheet("Continue", a)) { Glyph = "\uEB9F", Note = PageView("Continue"), Opens = true, Key = "view" });
                sub = "Continue"; break;
            case "Want":
                string wsort = TvSort.Label(TvSort.WantMode(S.Settings.TvWantSort));
                rows.Add(new(null, false, "Sort", false, $"Sort saved titles: {wsort}", () => OpenTvSortSheet(library: false, anchor: a)) { Glyph = "\uE8CB", Note = wsort, Opens = true, Key = "sort" });
                rows.Add(WantCardMetaRow(() => OpenMutedPageFilters("Want", "card metadata toggled", "cardmeta"))); // v1.74
                sub = "Want to read"; break; // v1.72 no View row: one layout (grid and title panel on a flat page)
            case "GsWant":
                rows.Add(new(null, false, "View", false, $"Want to play view: {PageView("Want")}", () => OpenPageViewSheet("Want", a)) { Glyph = "\uEB9F", Note = PageView("Want"), Opens = true, Key = "view" });
                sub = "Want to play"; break;
            default: return;
        }
        OpenTvSheet(title, sub, rows, a, "muted filters", focusKey: focusKey ?? rows[0].Key, width: TvMenuWidth);
        Log.Info($"Muted: Filters opened on {page} ({how}): {string.Join(", ", rows.Select(r => $"{r.Label} {r.Note}"))}");
    }

    /// <summary>My Collections' sort as a choice (the old toolbar button toggled it); focus returns to Filters.</summary>
    private void OpenMutedColSort(FrameworkElement anchor)
    {
        var cur = CollectionOrder.Parse(S.Settings.CollectionSort);
        var rows = new[] { CollectionOrder.ByName, CollectionOrder.ByCreated }.Select(o => new SheetRow(null, false, CollectionOrder.SortLabel(o), o == cur, $"Sort by {CollectionOrder.SortLabel(o)}", () =>
        {
            if (o == CollectionOrder.Parse(S.Settings.CollectionSort)) return;
            S.Settings.CollectionSort = o; S.SaveSettings();
            Log.Info($"TV My Collections: sort by {o} (Filters, saved)");
            OpenTvCollectionsPage(null, "sort changed", focusSort: true);
        }) { SavedText = "Current", Key = o.ToString() }).ToList();
        OpenTvSheet("Sort collections", "Pinned collections stay first.", rows, anchor, "collections sort", focusKey: cur.ToString(), width: TvMenuWidth);
    }
}
