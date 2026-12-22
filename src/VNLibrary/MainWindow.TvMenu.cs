using System.Windows;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Saves;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.22 TV game menu (X) and TV collections, as couch-sized sheets in the scaled TV layout (the desktop keeps its compact
/// context menu). The first page has what is used most: Play, Details, Reading status, the note, Controller settings, Play Next
/// and Collections; artwork, game settings, VNDB and technical actions are one row away under "Artwork &amp; more". Every
/// action of the desktop menu is still there. B on a sub-page goes back a page; B on the first page closes the menu and puts
/// focus back on the game it was opened from.
/// </summary>
public partial class MainWindow
{
    private const double TvMenuWidth = 780;

    /// <summary>Puts focus back on the game the menu was opened from (its cover, Continue row, queue row or Details button).</summary>
    private Action TvGameRestore(EntryViewModel vm, string part, Guid? rowId) => () =>
    {
        // v1.73 a cover in My Collections' member row: the page itself counts as an overlay (TvCollectionsOpen), so it is restored here
        if (_tv && part == "colmember" && !GameMenuOpen && !TvSheetOpen && !TvSettingsOpen && ColMemberRestore(_vm.Entries.FirstOrDefault(x => x.Id == vm.Id) ?? vm))
        { Log.Info($"TV game menu: focus back on '{vm}' ({part}) → {PadNavigator.DescribeFocus(this)}"); return; }
        if (!_tv || OverlayOpen || PadNavigator.FocusOf(this) is System.Windows.Controls.TextBox) { Log.Info($"TV game menu: focus not restored (tv {_tv}, overlay {OverlayOpen}, focus {PadNavigator.DescribeFocus(this)})"); return; }
        if (part == "dmtmenu" && TvDetailsOpen && _mtDetMenu is { IsVisible: true } mtm) PadNavigator.SetFocus(mtm); // v1.69 muted TEST Details ⋯
        else if (part is "dplay" or "dclose" or "dnote" or "dstatus" && TvDetailsOpen)
            PadNavigator.SetFocus(part switch { "dclose" => TvDetailsClose, "dnote" => TvDetailsNote, "dstatus" => TvDetailsStatusButton, _ => TvDetailsPlay });
        else if (rowId is Guid q) FocusQueue(_queue.Contains(q) ? q : _queue.Items.FirstOrDefault()?.Id, part);
        else FocusTvGame(_vm.Entries.FirstOrDefault(x => x.Id == vm.Id), part);
        Log.Info($"TV game menu: focus back on '{vm}' ({part}) → {PadNavigator.DescribeFocus(this)}");
    };

    /// <summary>v1.25: the game menu was opened from the launch menu (More actions): B goes back there instead of closing.</summary>
    private Action? _tvGameMenuParent;

    /// <summary>X in TV Mode: the game menu sheet for the focused game.</summary>
    private void OpenTvGameSheet(EntryViewModel vm, FrameworkElement anchor, string part, Guid? rowId, string? focusKey = null)
    {
        if (GamesActive && SteamViewGame(vm.Id) is not null) { OpenSteamViewCardSheet(vm, anchor, part, rowId); return; } // v1.48 a Steam view card
        if (_tv) { OpenGameMenu(vm, anchor, part, rowId, focusKey); return; } // v1.54 the two-column Game menu (the sheets below stay for reference only)
        var restore = TvGameRestore(vm, part, rowId);
        int queued = _queue.IndexOf(vm.Id);
        int inCollections = _vm.Collections.Of(vm.Id).Count();
        bool hasStatus = vm.HasStatus;
        // v1.39 opened as the main game menu's More actions: Play, Details, Play Next and Controller settings are already there, so
        // they aren't repeated; Game settings is here, directly. Opened on its own (X on a poster) it keeps them all.
        bool asMore = _tvGameMenuParent is not null;
        string detailsPart = part.StartsWith('d') ? "play" : part; // from inside Details: back to the game's poster
        var rows = new List<SheetRow>();
        if (!asMore)
        {
            rows.Add(new(null, false, vm.PlayLabel, false, vm.PlayLabel, () => Launch(vm, "TV game menu")) { Glyph = "", Primary = true, Key = "play" });
            // v1.39 B in Details returns straight to the poster (the menu stays closed until it is opened again)
            rows.Add(new(null, false, "Details", false, "Details", () => OpenTvDetails(vm, detailsPart, "game menu")) { Glyph = "", Shortcut = ("Y", "I"), Key = "details" });
        }
        rows.Add(new(null, false, "Game settings…", false, "Game settings", () => { EditEntry(vm, EditSection.Details); ReturnToTvMenu(() => OpenTvGameSheet(vm, anchor, part, rowId, "edit"), "Game settings"); }) { Glyph = "", Key = "edit" });
        if (SaveDetection.LocationFor(vm.Model, SteamInstallDirCached, DebugSaveDir) is not null)
        {
            string note = _saves is { } known && known.Id == vm.Id && known.Summary.Newest is { } n ? SaveDetection.WhenText(n, DateTime.Now) : "Date, label, picture";
            rows.Add(new(null, false, "Newest save", false, $"Newest save: {note}", () =>
            {
                _tvFocusSaveWhenReady = true;
                OpenTvDetails(vm, detailsPart, "game menu: Newest save");
                FocusTvSaveSection();
            }) { Glyph = "", Note = note, Key = "save" });
        }
        rows.Add(new(vm.Status, true, GamesActive ? "Status" : "Reading status", false, hasStatus ? $"{(GamesActive ? "Status" : "Reading status")}: {vm.StatusText}" : $"{(GamesActive ? "Status" : "Reading status")}: not set",
            () => OpenTvStatusSheet(vm, anchor, back: () => OpenTvGameSheet(vm, anchor, part, rowId, "status"), restore: restore))
            { Note = hasStatus ? vm.StatusText : "Not set", Opens = true, Key = "status" });
        rows.Add(new(null, false, vm.HasNote ? "Edit note: where I left off" : "Add note: where I left off", false, vm.HasNote ? "Edit note" : "Add note",
            () => OpenNoteEditor(vm, null)) { Glyph = "", Key = "note" });
        if (!asMore)
        {
            rows.Add(new(null, false, "Controller settings", false, "Controller settings", () => OpenTvController(vm, () => OpenTvGameSheet(vm, anchor, part, rowId, "controller"))) { Glyph = "", Key = "controller" });
            rows.Add(new(null, false, queued >= 0 ? $"Remove from Play Next (#{queued + 1})" : "Add to Play Next", false, queued >= 0 ? "Remove from Play Next" : "Add to Play Next",
                () => { if (queued >= 0 && rowId is Guid q) RemoveFromPlayNext(q, "TV game menu", refocus: true, "qposter"); else TogglePlayNext(vm, "TV game menu"); }) { Glyph = queued >= 0 ? "" : "", Key = "playnext" });
        }
        rows.Add(new(null, false, "Collections", false, inCollections > 0 ? $"Collections: in {inCollections}" : "Collections",
            () => OpenTvGameCollections(vm, anchor, part, rowId)) { Glyph = "", Note = inCollections > 0 ? $"In {inCollections}" : "", Opens = true, Key = "collections" });
        rows.Add(new(null, false, "Bookmarks", false, vm.HasBookmarks ? $"Bookmarks: {vm.BookmarkSummary}" : "Bookmarks", // v1.26
            () => OpenTvBookmarks(vm, anchor, part, rowId)) { Glyph = "", Note = _marks.Count(vm.Id) is int bn and > 0 ? $"{bn}" : "", Opens = true, Key = "bookmarks" });
        rows.Add(new(null, false, "Tags", false, vm.HasPersonalTags ? $"Tags: {vm.PersonalTags}" : "Tags", // v1.26 personal tags
            () => OpenTvGameTags(vm, anchor, part, rowId)) { Glyph = "", Note = vm.HasPersonalTags ? vm.PersonalTagsText : "", Opens = true, Key = "tags" });
        rows.Add(new(null, false, "Artwork & more", false, "Artwork and more",
            () => OpenTvGameMore(vm, anchor, part, rowId)) { Glyph = "", Note = "Artwork, demo, VNDB", Opens = true, Key = "more" });
        // v1.29: opened from a Play Next poster, its queue actions (Earlier / Later / Remove) come right after Play and Details
        if (rowId is Guid qid && TvQueueRows(qid, vm.Title).ToList() is { Count: > 0 } qrows)
        {
            rows.RemoveAll(r => r.Key == "playnext");
            rows.InsertRange(asMore ? 1 : 2, qrows);
        }
        TrimGameMenuRows(rows); // v1.45 Game Shelf: no VN-only rows
        if (GamesActive) rows.Insert(Math.Min(rows.Count, asMore ? 1 : 2), new(null, false, FindMeta(vm.Id)?.CatalogId is null ? "Match to catalog…" : "Change catalog match…", false, "Match to catalog", () => StartGsMatch(vm, "game menu")) { Glyph = MenuGlyphs.Search, Key = "match" });
        // v1.48 removal is part of the card's own menu (it was only in Game settings' dialog); a confirmation sheet follows
        if (GamesActive) rows.Add(new(null, false, "Remove from Game Shelf…", false, "Remove from Game Shelf", () => ConfirmRemoveFromGameShelf(vm, anchor, "game menu")) { Glyph = "", Key = "gsremove", Note = "Files and saves stay" });
        string sub = vm.Edition is { Length: > 0 } ed ? ed : "";
        OpenTvSheet(vm.Title, sub, rows, anchor, "game menu", back: _tvGameMenuParent, focusKey: focusKey, onCancel: restore, width: TvMenuWidth);
    }

    /// <summary>Artwork &amp; more: the less-used actions, grouped.</summary>
    private void OpenTvGameMore(EntryViewModel vm, FrameworkElement anchor, string part, Guid? rowId, string? focusKey = null)
    {
        if (_tv) { OpenGameMenu(vm, anchor, part, rowId, focusKey, GmSectionOf(focusKey) ?? GmSec.Artwork); return; } // v1.54
        var restore = TvGameRestore(vm, part, rowId);
        bool linked = !string.IsNullOrWhiteSpace(vm.Model.VndbId);
        var rows = new List<SheetRow>
        {
            new(null, false, "Artwork", false, "", () => { }) { Heading = true },
            new(null, false, "Change artwork…", false, "Change artwork", () => { EditEntry(vm, EditSection.Artwork); ReturnToTvMenu(() => OpenTvGameMore(vm, anchor, part, rowId, "artwork"), "Artwork"); }) { Glyph = "", Key = "artwork" },
            new(null, false, "Find a background…", false, "Find a background", () => OpenBgFind(vm, anchor, () => OpenTvGameMore(vm, anchor, part, rowId, "findbg"))) { Glyph = MenuGlyphs.Search, Key = "findbg", Note = "Large wallpapers", Opens = true }, // v1.50
            new(null, false, "Use automatic background", false, "Use automatic background", () => { ResetBgToAutomatic(vm); OpenTvGameMore(vm, anchor, part, rowId, "findbg"); })
                { Glyph = "", Key = "autobg", Note = "Removes the custom background", Enabled = !string.IsNullOrEmpty(vm.Model.BackgroundFile) }, // v1.52 (was in Find a background)
            new(null, false, "Wallpaper rotation…", false, "Wallpaper rotation", () => OpenRotationSheet(vm, anchor, () => OpenTvGameMore(vm, anchor, part, rowId, "rotation")))
                { Glyph = "", Key = "rotation", Opens = true, Note = S.Rotations.SetOf(vm.Id) is { } rs ? $"Plays “{rs.Name}”" : "Named sets of wallpapers" }, // v1.52
            new(null, false, "Find a poster…", false, "Find a poster", () => OpenPosterFind(vm, anchor, () => OpenTvGameMore(vm, anchor, part, rowId, "findposter")))
                { Glyph = "", Key = "findposter", Opens = true, Note = "This edition's covers, fan art, a file" }, // v1.53
            // v1.53 My Artwork: kept pictures for this title, and the background in use kept with one press
            new(null, false, "My Artwork…", false, "My Artwork", () => OpenMyArtwork(vm, anchor, () => OpenTvGameMore(vm, anchor, part, rowId, "myart")))
                { Glyph = "\uE8B9", Key = "myart", Opens = true, Note = MyArtCount(vm) is var mc && mc > 0 ? $"{mc} kept" : "Pictures you keep for this title" },
            new(null, false, "Save current background to My Artwork", false, "Save current background to My Artwork", () => SaveCurrentBackgroundToMyArtwork(vm, () => OpenTvGameMore(vm, anchor, part, rowId, "savecur")))
                { Glyph = MenuGlyphs.Save, Key = "savecur", Enabled = CurrentBackgroundOf(vm) is not null, Note = CurrentBackgroundOf(vm) is { } cbg ? $"Keeps {cbg.What}" : "No custom background now" },
            new(null, false, vm.IsPinned ? "Unpin from top" : "Pin to top", false, vm.IsPinned ? "Unpin from top" : "Pin to top", () => TogglePin(vm)) { Glyph = vm.IsPinned ? "" : "", Key = "pin" },
            new(null, false, vm.IsFavorite ? "Remove from favorites" : "Add to favorites", false, vm.IsFavorite ? "Remove from favorites" : "Add to favorites", () => ToggleFavorite(vm))
                { Glyph = vm.IsFavorite ? "" : "", Key = "fav" },
            new(null, false, "Game", false, "", () => { }) { Heading = true },
            // v1.39 Game settings moved up to More actions; here: the demo / full-game correction (kept through restarts)
            new(null, false, DemoMenuText(vm).Label, false, DemoMenuText(vm).Label, () => { ToggleDemo(vm, "TV menu"); OpenTvGameMore(vm, anchor, part, rowId, "demo"); }) { Glyph = "", Note = DemoMenuText(vm).Note, Key = "demo" },
            new(null, false, "VNDB", false, "", () => { }) { Heading = true },
            new(null, false, "More like this on VNDB…", false, "More like this on VNDB", () => OpenDiscover(vm.Model.VndbId, "More like this (TV)"))
                { Glyph = "", Enabled = linked, Note = linked ? "" : "Link to VNDB first", Key = "morelike" },
            new(null, false, VndbMenuText(vm).Label + "…", false, VndbMenuText(vm).Label, () => LinkVndb(vm, () => ReturnToTvMenu(() => OpenTvGameMore(vm, anchor, part, rowId, "vndb"), VndbMenuText(vm).Label)))
                { Glyph = "", Key = "vndb", Note = VndbMenuText(vm).Note }, // v1.67 was Find on VNDB
            new(null, false, "Files and technical", false, "", () => { }) { Heading = true },
            new(null, false, "Open screenshot folder", false, "Open screenshot folder", () => OpenShotsFolder(vm)) { Glyph = "", Key = "shots" },
            new(null, false, "Technical details", false, "Technical details", () => { ShowDetails(vm); _tvOverlayReturn = () => OpenTvGameMore(vm, anchor, part, rowId, "tech"); }) { Glyph = "", Key = "tech" },
        };
        TrimGameMenuRows(rows); // v1.45
        OpenTvSheet("Artwork & more", vm.Title, rows, anchor, "game menu: more", back: () => OpenTvGameSheet(vm, anchor, part, rowId, "more"), focusKey: focusKey,
            onCancel: restore, width: TvMenuWidth);
    }

    /// <summary>Collections for one game: A adds or removes it (the page stays open, so several can be ticked); New collection.</summary>
    private void OpenTvGameCollections(EntryViewModel vm, FrameworkElement anchor, string part, Guid? rowId, string? focusKey = null, Action? back = null)
    {
        var restore = TvGameRestore(vm, part, rowId);
        var rows = new List<SheetRow>();
        foreach (var c in _vm.Collections.Items.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = c.Id;
            bool inIt = _vm.Collections.Contains(id, vm.Id);
            rows.Add(new SheetRow(null, false, c.Name, inIt, $"{(inIt ? "In" : "Add to")} collection {c.Name}", () =>
            {
                ToggleInCollection(id, vm);
                OpenTvGameCollections(vm, anchor, part, rowId, id.ToString(), back); // redraw, focus stays on this row
            }) { Glyph = inIt ? null : "", ShowIcon = false, SavedText = "Added", Stay = true, Key = id.ToString() });
        }
        rows.Add(new SheetRow(null, false, "New collection…", false, "New collection", () => NewCollection(vm)) { Glyph = "", Key = "new" });
        string sub = rows.Count == 1 ? $"No collections yet. Create one with {vm.Title} in it." : $"A adds or removes {vm.Title}";
        OpenTvSheet("Collections", sub, rows, anchor, "game menu: collections", back: back ?? (() => OpenTvGameSheet(vm, anchor, part, rowId, "collections")), focusKey: focusKey,
            onCancel: back ?? restore, width: TvMenuWidth); // v1.83 a caller's way back (the Quick menu's row, the Game menu's Collections)
    }

    // ---------- Library toolbar: Collections ----------

    /// <summary>TV: which games the Library shows (All games or one collection), with New / Rename / Delete.</summary>
    private void OpenTvCollectionsSheet(FrameworkElement anchor)
    {
        var ids = _vm.Entries.Select(x => x.Id).ToHashSet();
        var rows = new List<SheetRow>
        {
            new(null, false, "All games", !_vm.HasActiveCollection, "Show all games", () => ShowCollection(null, "TV sheet"))
                { Glyph = "", Note = $"{_vm.Entries.Count}", SavedText = "Showing", Key = "all" },
        };
        foreach (var c in _vm.Collections.Items.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = c.Id;
            int n = _vm.Collections.Count(id, ids);
            rows.Add(new SheetRow(null, false, c.Name, _vm.ActiveCollectionId == id, $"Show collection {c.Name}", () => ShowCollection(id, "TV sheet"))
                { Glyph = "", Note = n == 0 ? "Empty" : $"{n}", SavedText = "Showing", Key = id.ToString() });
        }
        rows.Add(new SheetRow(null, false, "New collection…", false, "New collection", () => NewCollection(null)) { Glyph = "", Key = "new" });
        rows.Add(new SheetRow(null, false, "New smart collection…", false, "New smart collection", () => NewEmptySmart(anchor)) { Glyph = "", Note = "fills itself by a rule", Key = "newsmart" }); // v1.26
        if (_vm.ActiveCollectionId is Guid active && _vm.Collections.Get(active) is { } cur)
        {
            rows.Add(new SheetRow(null, false, $"Rename “{cur.Name}”…", false, $"Rename {cur.Name}", () => RenameCollection(active)) { Glyph = "", Key = "rename" });
            rows.Add(new SheetRow(null, false, $"Delete “{cur.Name}”…", false, $"Delete {cur.Name}", () => DeleteCollection(active)) { Glyph = "", Key = "delete" });
        }
        OpenTvSheet("Collections", "Which games Library shows (search and status filter still apply)", rows, anchor, "collections", width: TvMenuWidth);
    }

    /// <summary>After creating a collection: offer to open it right away (TV sheet; Desktop asks in a small dialog).</summary>
    /// <summary>v1.74 Not now / B on "Created …" from My Collections' + New: focus goes to the rail's selected tile (the new collection);
    /// 1.73 returned it to the sheet's anchor, the page root, and focus was lost.</summary>
    private void BackToColRail()
    {
        if (WallPage != "Collections") return;
        Dispatcher.BeginInvoke(() => { if (WallPage == "Collections" && !TvSheetOpen) { FocusWall(null, "after create"); Log.Info($"My Collections: after create → {PadNavigator.DescribeFocus(this)}"); } }, DispatcherPriority.Loaded);
    }

    private void OfferOpenCollection(LibraryCollection c, EntryViewModel? added)
    {
        string how = _tvPadPrompts || _pad.PadMode ? "focus a game, press X, choose Collections, then pick it" : "open a game's menu, choose Collections, then pick it";
        string sub = added is not null ? $"“{added.Title}” is in it. Add more games from their menu: {how}."
            : $"It's empty for now. To add a game: {how}.";
        if (_tv)
        {
            var anchor = TvCollectionButton.IsVisible ? TvCollectionButton : (FrameworkElement)TvRoot;
            var rows = new List<SheetRow>
            {
                new(null, false, "Open collection", false, $"Open collection {c.Name}", () => OpenCollectionInLibrary(c.Id, "after create")) { Glyph = "", Primary = true, Key = "open" },
                new(null, false, "Not now", false, "Not now", BackToColRail) { Glyph = "", Key = "notnow" },
            };
            Dispatcher.BeginInvoke(() => OpenTvSheet($"Created “{c.Name}”", sub, rows, anchor, "collection created", onCancel: BackToColRail, width: TvMenuWidth), DispatcherPriority.Loaded);
            return;
        }
        var r = MessageBox.Show(this, $"Created the collection “{c.Name}”.\n\n{sub}\n\nOpen it in Library now?", "Collection created", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
        if (r == MessageBoxResult.Yes) OpenCollectionInLibrary(c.Id, "after create");
    }

    /// <summary>Show one collection on the Library page (TV: the Library tab with focus on its first game, or on its empty state).</summary>
    private void OpenCollectionInLibrary(Guid id, string how)
    {
        ShowCollection(id, how);
        if (_tv)
        {
            Cue(UiCue.Confirm, $"collection opened ({how})"); // v1.28
            if (_tvPage != LibraryPage.Library) TvSwitch(LibraryPage.Library, how);
            Dispatcher.BeginInvoke(() =>
            {
                RefreshTvLists("collection opened");
                UpdateTvFilterBar();
                UpdateTvEmptyStates();
                if (_tvLibrary.Count > 0) FocusTvGame(_tvLibrary[0], "cover");
                else PadNavigator.SetFocus(TvNoResultsAll.IsVisible ? TvNoResultsAll : TvCollectionButton);
                StartTvCollectionReveal(); // v1.25 (only when opened from a My Collections tile)
                Log.Info($"Collection '{_vm.CollectionLabel}' opened in TV Library ({_tvLibrary.Count} shown); focus {PadNavigator.DescribeFocus(this)}");
            }, DispatcherPriority.Loaded);
        }
        else
        {
            _vm.Page = LibraryPage.Library;
            Dispatcher.BeginInvoke(() => FocusCover(null), DispatcherPriority.Loaded);
        }
    }

    private void TvAllGames_Click(object sender, RoutedEventArgs e)
    {
        ShowCollection(null, "no-results button");
        Dispatcher.BeginInvoke(() => { RefreshTvLists(null); UpdateTvFilterBar(); FocusTvGame(null, "cover"); }, DispatcherPriority.Loaded);
    }
}
