using System.IO;
using System.Windows;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.83.1 Game menu › Game settings › More › <b>Move to Want to read</b>. The game leaves Library but stays the SAME record: it is marked
/// <see cref="LibraryEntry.ParkedInWantUtc"/>, taken out of every Library list (Library, Continue, collections' views, Play Next, search)
/// and kept in library.json with its id, edition, Steam AppID or local executable, settings executable, VNDB link, artwork, wallpaper set,
/// notes, bookmarks, play history and controller profile (all keyed by its id, none deleted). Its work is saved in Want to read (an existing
/// saved item gets the edition linked: no duplicate) and Want to read › Add to Library puts that record back (<see cref="UnparkFromWant"/>),
/// so a local game plays again without choosing its executable. Separate editions stay separate records. Game files and saves are
/// never touched. The move is committed Want to read first, then library.json; if either write fails, both are put back as they were.
/// A record whose work is no longer in Want to read (removed there, or a failed write) returns to Library rather than staying hidden.
/// </summary>
public partial class MainWindow
{
    private readonly List<EntryViewModel> _wantParked = new();
    private readonly HashSet<Guid> _moveToWantBusy = new();
    private bool _wantParkHooked;

    /// <summary>Why <paramref name="vm"/> can't move to Want to read now (null: it can).</summary>
    private string? MoveToWantBlocked(EntryViewModel vm)
    {
        if (GamesActive) return "Want to read is part of VN Library.";
        if (!_vm.Entries.Contains(vm)) return "It isn't in Library any more.";
        if (S.ActiveSession?.Entry.Id == vm.Id) return "It's running. Close the game first.";
        if (_steamView.ContainsKey(vm.Id)) return "This Steam game isn't saved to the library yet.";
        return null;
    }

    private void ConfirmMoveToWant(EntryViewModel vm, FrameworkElement anchor, Action back)
    {
        void Back() { Log.Info($"Move to Want to read: kept '{vm.Title}' in Library"); back(); }
        if (MoveToWantBlocked(vm) is { } why)
        {
            ShowTvToast($"“{vm.Title}” wasn't moved", ok: false, sub: why);
            Log.Info($"Move to Want to read: '{vm.Title}' {vm.Id} not offered: {why}");
            back();
            return;
        }
        // Want to read keeps works by their VNDB id: without a link the game can't be represented there. Say so, keep the card, offer the match.
        if (WantToRead.NormalizeId(vm.Model.VndbId) is null)
        {
            Log.Info($"Move to Want to read: '{vm.Title}' {vm.Id} has no VNDB link; offered Link to VNDB, the card stays in Library");
            OpenTvSheet("Link it to VNDB first", $"Want to read keeps a game by its VNDB entry, and “{vm.Title}” has none yet. It stays in Library as it is.",
            [
                new(null, false, "Link to VNDB…", false, "Link to VNDB", () => LinkVndb(vm, () => Dispatcher.BeginInvoke(() =>
                {
                    if (WantToRead.NormalizeId(vm.Model.VndbId) is not null && _vm.Entries.Contains(vm)) ConfirmMoveToWant(vm, anchor, back); else back();
                }, DispatcherPriority.Loaded))) { Glyph = MenuGlyphs.Search, Key = "link", Primary = true, Note = "Then move it" },
                new(null, false, "Keep in Library", false, "Keep in Library", Back) { Glyph = MenuGlyphs.Back, Key = "keep" },
            ], anchor, "move to want link", back: Back, onCancel: Back, focusKey: "link", width: Math.Clamp(TvLayoutWidth() - 240, 640, 900));
            return;
        }
        var vid = WantToRead.NormalizeId(vm.Model.VndbId)!;
        var saved = Wishlist.Get(vid);
        string launch = vm.Model.Source == EntrySource.Steam && vm.Model.SteamAppId is { } app ? $"Steam app {app}"
            : vm.Model.ExePath is { Length: > 0 } exe ? Path.GetFileName(exe) : "no copy linked";
        string sub = saved is null
            ? $"It leaves Library and waits in Want to read with its edition ({launch}), settings, artwork and play time. Add to Library brings it back as it is. Game files and saves stay."
            : $"Want to read already has “{saved.Title}”: this edition ({launch}) is kept with it, nothing is added twice. Add to Library brings it back as it is. Game files and saves stay.";
        OpenTvSheet($"Move “{vm.Title}” to Want to read?", sub,
        [
            new(null, false, "Move to Want to read", false, $"Move {vm.Title} to Want to read", () => MoveToWant(vm, "game menu")) { Glyph = MenuGlyphs.Save, Key = "move", Primary = true },
            new(null, false, "Keep in Library", false, "Keep in Library (cancel)", Back) { Glyph = MenuGlyphs.Back, Key = "keep" },
        ], anchor, "move to want", back: Back, onCancel: Back, focusKey: "move", width: Math.Clamp(TvLayoutWidth() - 240, 640, 900));
        Log.Info($"Move to Want to read: confirmation for '{vm.Title}' {vm.Id} ({vid}, {launch}; Want to read {(saved is null ? "doesn't have it" : "has it: link only")})");
    }

    /// <summary>A saved work made from the card's own VNDB data (offline; the cover copied into Want to read's own cover cache).</summary>
    private WantToReadItem WantItemFromEntry(LibraryEntry e, string vid)
    {
        var d = e.Vndb;
        string? cover = null;
        if (S.Paths.ResolveArt(d?.CoverFile ?? e.CoverFile) is { } src && File.Exists(src))
            try { var (rel, full) = S.Store.WantCoverPath(vid); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.Copy(src, full, overwrite: true); cover = rel; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Move to Want to read: cover not copied for {vid} ({ex.Message})"); }
        return new WantToReadItem
        {
            VnId = vid, Title = d?.Title is { Length: > 0 } t ? t : e.Title, AltTitle = d?.OriginalTitle, Released = d?.Released, Description = d?.Description,
            Languages = d?.Languages.Select(l => l.Code).ToList() ?? e.VndbExtra?.WorkLanguages.ToList() ?? [],
            LengthCategory = e.VndbExtra?.LengthCategory, LengthMinutes = e.VndbExtra?.LengthMinutes,
            ImageUrl = d?.CoverUrl, ImageSexual = d?.CoverSensitive == true ? 2 : 0, CoverFile = cover,
            Screenshots = d?.Screenshots.ToList() ?? [], Reason = "Moved from Library", AddedUtc = DateTime.UtcNow, DetailsUtc = d?.FetchedUtc,
            LinkedEntries = [e.Id],
        };
    }

    /// <summary>The move itself: Want to read first, then library.json; any failure puts both back. Safe to press again (once per card).</summary>
    private void MoveToWant(EntryViewModel vm, string how)
    {
        if (!_moveToWantBusy.Add(vm.Id)) { Log.Info($"Move to Want to read: '{vm.Title}' is already moving; ignored ({how})"); return; }
        try
        {
            if (MoveToWantBlocked(vm) is { } why || WantToRead.NormalizeId(vm.Model.VndbId) is not { } vid)
            {
                var msg = MoveToWantBlocked(vm) ?? "It has no VNDB link.";
                ShowTvToast($"“{vm.Title}” wasn't moved", ok: false, sub: msg);
                Log.Info($"Move to Want to read: '{vm.Title}' not moved ({how}): {msg}");
                return;
            }
            HookWantParking();
            var before = Wishlist.Items();
            bool created = !WantToRead.Contains(before, vid);
            // 1. Want to read: a new saved work, or the existing one with this edition linked (never a second item)
            try
            {
                if (created) Wishlist.Save(WantItemFromEntry(vm.Model, vid));
                else Wishlist.Link(vid, vm.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Log.Warn($"Move to Want to read: '{vm.Title}' not moved: Want to read couldn't be saved ({ex.Message}); Library unchanged");
                Wishlist.PutBack(before, "Move to Want to read failed");
                ShowTvToast($"“{vm.Title}” wasn't moved", ok: false, sub: "Want to read couldn't be saved · it stays in Library");
                return;
            }
            if (Wishlist.Get(vid) is not { } item || !item.LinkedEntries.Contains(vm.Id))
            {
                Log.Warn($"Move to Want to read: '{vm.Title}' not moved: {vid} isn't linked in Want to read after the save; Library unchanged");
                Wishlist.PutBack(before, "Move to Want to read check failed");
                ShowTvToast($"“{vm.Title}” wasn't moved", ok: false, sub: "Want to read didn't keep it · it stays in Library");
                return;
            }
            // 2. Library: the same record leaves the lists and is saved as parked
            var order = _vm.View.Cast<EntryViewModel>().ToList();
            int at = order.IndexOf(vm), listAt = _vm.Entries.IndexOf(vm);
            var next = at < 0 ? null : order.Skip(at + 1).FirstOrDefault() ?? order.Take(at).LastOrDefault();
            if (GameMenuOpen) CloseGameMenu("moved to Want to read");
            if (TvDetailsOpen) CloseTvDetails("moved to Want to read", refocus: false, animate: false);
            vm.Model.ParkedInWantUtc = DateTime.UtcNow;
            _vm.Entries.Remove(vm);
            _wantParked.Add(vm);
            if (!SaveLibrary())
            {
                vm.Model.ParkedInWantUtc = null;
                _wantParked.Remove(vm);
                _vm.Entries.Insert(Math.Clamp(listAt, 0, _vm.Entries.Count), vm);
                Wishlist.PutBack(before, "Move to Want to read: library not saved");
                Log.Warn($"Move to Want to read: '{vm.Title}' not moved: library.json couldn't be saved; the card and Want to read were put back");
                ShowTvToast($"“{vm.Title}” wasn't moved", ok: false, sub: "The library couldn't be saved · it stays in Library");
                RefreshTvLists("move to Want to read rolled back");
                return;
            }
            int queued = _queue.Items.Count(q => q.Id == vm.Id);
            _queue.Remove(vm.Id); // a game waiting in Want to read isn't queued to play
            if (ReferenceEquals(_vm.Selected, vm) || _vm.Selected is null) _vm.Selected = next;
            if (created) _ = Wishlist.FetchAfterSaveAsync(vid); // its releases and media, as after any save (quiet on failure)
            Log.Info($"Move to Want to read ({how}): '{vm.Title}' {vm.Id} ({vm.Model.Source}{(vm.Model.SteamAppId is { } a ? $" app {a}" : "")}{(vm.Model.ExePath is { Length: > 0 } x ? $" exe {x}" : "")}{(vm.Model.SettingsExePath is { Length: > 0 } se ? $" settings {se}" : "")}, " +
                     $"VNDB {vid}, play {vm.Model.PlayTimeSeconds ?? 0} s) parked; Want to read {(created ? "item created" : "existing item linked")}; Play Next {(queued > 0 ? "left" : "not queued")}; {_vm.Entries.Count} in Library, {_wantParked.Count} parked");
            _vm.SetStatus($"Moved \"{vm.Title}\" to Want to read. Add to Library there brings it back with its settings.");
            ShowTvToast("Moved to Want to read", ok: true, sub: $"{vm.Title} · Add to Library brings it back as it is");
            Cue(UiCue.Confirm, "moved to Want to read");
            RefreshTvLists("moved to Want to read");
            UpdateTvEmptyStates();
            Dispatcher.BeginInvoke(() =>
            {
                if (next is not null && _vm.Entries.Contains(next)) { _vm.Selected = next; if (!FocusWall(next, "moved to Want to read")) FocusTvGame(next, "cover"); }
                else if (TvAddButton.IsVisible) PadNavigator.SetFocus(TvAddButton);
                else EnsureTvFocus();
                Log.Info($"Move to Want to read: focus {PadNavigator.DescribeFocus(this)}");
                QueueTvHints();
            }, DispatcherPriority.Loaded);
        }
        finally { _moveToWantBusy.Remove(vm.Id); }
    }

    /// <summary>The parked records of a saved work (linked to it, or of the same VNDB work, and not unlinked from it).</summary>
    private List<EntryViewModel> ParkedFor(WantToReadItem item)
    {
        var vid = WantToRead.NormalizeId(item.VnId);
        return _wantParked.Where(p => !item.UnlinkedEntries.Contains(p.Id) && (item.LinkedEntries.Contains(p.Id) || vid is not null && WantToRead.NormalizeId(p.Model.VndbId) == vid)).ToList();
    }

    /// <summary>Want to read › Add to Library for a work whose game was moved here: the same records return to Library (launch, settings and
    /// everything else as they were). Null when there is none (the normal Add to Library follows).</summary>
    private EntryViewModel? UnparkFromWant(WantToReadItem item, string how)
    {
        var back = ParkedFor(item);
        if (back.Count == 0) return null;
        foreach (var p in back) { p.Model.ParkedInWantUtc = null; _wantParked.Remove(p); _vm.Entries.Add(p); }
        if (!SaveLibrary())
        {
            foreach (var p in back) { _vm.Entries.Remove(p); _wantParked.Add(p); p.Model.ParkedInWantUtc ??= DateTime.UtcNow; }
            Log.Warn($"Want to read: {item.VnId} Add to Library: library.json couldn't be saved; {back.Count} edition(s) stay in Want to read");
            return null;
        }
        foreach (var p in back) Wishlist.Link(item.VnId, p.Id);
        Log.Info($"Want to read: {item.VnId} Add to Library ({how}): {back.Count} edition(s) moved back as they were [{string.Join(", ", back.Select(p => $"'{p.Title}' {p.Id} {(p.Model.Source == EntrySource.Steam ? $"Steam {p.Model.SteamAppId}" : p.Model.ExePath ?? "no copy")}"))}]; Want to read item kept");
        _vm.SetStatus($"\"{back[0].Title}\" is back in Library with its settings.");
        RefreshTvLists("moved back from Want to read");
        return back[0];
    }

    /// <summary>Records parked for a work that is no longer in Want to read come back to Library (never left hidden).</summary>
    private void RestoreOrphanParked(string why)
    {
        if (_wantParked.Count == 0) return;
        var saved = Wishlist.Items();
        var orphans = _wantParked.Where(p => !saved.Any(w => ParkedForOne(w, p))).ToList();
        if (orphans.Count == 0) return;
        foreach (var p in orphans) { p.Model.ParkedInWantUtc = null; _wantParked.Remove(p); if (!_vm.Entries.Contains(p)) _vm.Entries.Add(p); }
        bool ok = SaveLibrary();
        Log.Info($"Move to Want to read: {orphans.Count} parked edition(s) whose work isn't in Want to read any more returned to Library ({why}): [{string.Join(", ", orphans.Select(o => $"'{o.Title}' {o.Id}"))}]; saved {ok}");
        if (_tv) RefreshTvLists("parked editions returned");
    }

    private static bool ParkedForOne(WantToReadItem w, EntryViewModel p) =>
        !w.UnlinkedEntries.Contains(p.Id) && (w.LinkedEntries.Contains(p.Id) || WantToRead.NormalizeId(w.VnId) is { } v && WantToRead.NormalizeId(p.Model.VndbId) == v);

    private void HookWantParking()
    {
        if (_wantParkHooked) return;
        _wantParkHooked = true;
        Wishlist.Changed += () => Dispatcher.BeginInvoke(() => RestoreOrphanParked("Want to read changed"), DispatcherPriority.Background);
    }

    /// <summary>Startup: orphans return, and later changes to Want to read are watched.</summary>
    private void InitWantParking()
    {
        HookWantParking();
        RestoreOrphanParked("startup");
        if (_wantParked.Count > 0) Log.Info($"Move to Want to read: {_wantParked.Count} edition(s) waiting in Want to read [{string.Join(", ", _wantParked.Select(p => $"'{p.Title}' {p.Id}"))}]");
    }

    private bool DebugV1831(string verb, string name)
    {
        switch (verb)
        {
            case "parked":
                Log.Info($"Debug parked ({name}): {_wantParked.Count} [{string.Join(" | ", _wantParked.Select(p => $"'{p.Title}' {p.Id} vndb {p.Model.VndbId} exe {p.Model.ExePath} settings {p.Model.SettingsExePath} app {p.Model.SteamAppId}"))}]; library {_vm.Entries.Count}; " +
                         $"want [{string.Join(" | ", Wishlist.Items().Where(w => w.LinkedEntries.Count > 0).Select(w => $"{w.VnId} links {string.Join(",", w.LinkedEntries)}"))}]");
                return true;
            case "sheetrows":
            {
                // verification: each sheet row's value (hint) right edge, the chevron slot's left edge and the gap; whether the value is cut (…)
                var parts = new List<string>(); int bad = 0;
                foreach (var row in TvSheetRows.Children.OfType<System.Windows.Controls.Button>())
                {
                    var grid = row.Content as System.Windows.Controls.Grid; if (grid is null) continue;
                    var value = grid.Children.OfType<FrameworkElement>().SelectMany(c => c is System.Windows.Controls.Panel pn ? pn.Children.OfType<FrameworkElement>().Prepend(c) : [c])
                        .OfType<System.Windows.Controls.TextBlock>().FirstOrDefault(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Row value" || t.Name == "RowValue");
                    var chev = grid.Children.OfType<FrameworkElement>().FirstOrDefault(c => System.Windows.Automation.AutomationProperties.GetName(c) == "Row chevron");
                    if (value is null || !value.IsVisible) continue;
                    double vr = value.TranslatePoint(new Point(value.ActualWidth, 0), row).X, cl = chev is { IsVisible: true } ? chev.TranslatePoint(new Point(), row).X : row.ActualWidth;
                    var ft = new System.Windows.Media.FormattedText(value.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new System.Windows.Media.Typeface(value.FontFamily, value.FontStyle, value.FontWeight, value.FontStretch), value.FontSize, System.Windows.Media.Brushes.White, 1.0);
                    bool cut = ft.Width > value.ActualWidth * (value.TextWrapping == TextWrapping.NoWrap ? 1 : 2) + 1;
                    double gap = cl - vr; if (gap < 8) bad++;
                    parts.Add(FormattableString.Invariant($"'{System.Windows.Automation.AutomationProperties.GetName(row)}' value '{value.Text}' right {vr:0} chevron {(chev is null ? "none" : $"{cl:0}")} gap {gap:0}{(cut ? " cut…" : "")}"));
                }
                Log.Info($"Debug sheetrows ({name}): sheet '{_tvSheetName}' {(bad == 0 ? "no overlap" : $"{bad} OVERLAP")} [{string.Join(" | ", parts)}]");
                return true;
            }
            case "artstate":
            {
                string L(Controls.FramedImage im) { var o = im.TranslatePoint(new Point(), this); return FormattableString.Invariant($"{im.Name} op {im.Opacity:0.00} at {o.X:0},{o.Y:0} {im.ActualWidth:0}x{im.ActualHeight:0} margin {im.Margin} rt {im.RenderTransform?.Value} src {(im.Source as System.Windows.Media.Imaging.BitmapSource)?.PixelWidth}x{(im.Source as System.Windows.Media.Imaging.BitmapSource)?.PixelHeight} fr [{im.Framing?.Describe()}] force {im.ForceFit} z {System.Windows.Controls.Panel.GetZIndex(im)}"); }
                var ho = TvArtHost.TranslatePoint(new Point(), this);
                var ro = TvRoot.TranslatePoint(new Point(), this); var so = TvScaled.TranslatePoint(new Point(), this);
                Log.Info(FormattableString.Invariant($"Debug artstate ({name}): root at {ro.X:0},{ro.Y:0} rt {TvRoot.RenderTransform?.Value} scaled at {so.X:0},{so.Y:0} rt {TvScaled.RenderTransform?.Value} margin {TvScaled.Margin} win {Left:0},{Top:0} {ActualWidth:0}x{ActualHeight:0}; host at {ho.X:0},{ho.Y:0} {TvArtHost.ActualWidth:0}x{TvArtHost.ActualHeight:0} rt {TvArtHost.RenderTransform?.Value} margin {TvArtHost.Margin}; {L(TvArtA)} | {L(TvArtB)}"));
                return true;
            }
            case "wantadd":
            {
                // verification: Want to read › Add to Library for a saved work by its VNDB id (the same call the Want page's action makes)
                if (Wishlist.Get(name) is not { } w) { Log.Info($"Debug wantadd ({name}): not saved"); return true; }
                var vm = AddWantItemToLibrary(w, "debug wantadd");
                Log.Info($"Debug wantadd ({name}): {(vm is null ? "nothing" : $"'{vm.Title}' {vm.Id} exe {vm.Model.ExePath} settings {vm.Model.SettingsExePath} play {vm.Model.PlayTimeSeconds}")}; library {_vm.Entries.Count}; parked {_wantParked.Count}");
                return true;
            }
        }
        return false;
    }
}
