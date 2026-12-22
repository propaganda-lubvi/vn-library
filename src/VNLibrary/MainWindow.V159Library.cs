using System.IO;
using System.Windows;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.59 Want to read › Add to Library: a saved title becomes a real VN Library card with no copy on this PC (no executable, no Steam
/// install): its VNDB link, title, description, release, languages, cover, screenshots and length come from the saved item, and your
/// own poster and background for it are copied to the card. It works like any card (Details, status, collections, notes, Play Next,
/// the phone) but shows "Not installed" and offers Link a copy… where Play would be (<see cref="Launch"/> never starts a card without
/// a copy). The copy is attached later to the SAME card: Link a copy… (a local executable or a Steam import), or any normal import of
/// the same work (Steam AppID listed for it on VNDB, or the same VNDB link) — <see cref="CatalogCardFor"/> — so status, collections,
/// play history, art and the card's id stay. Adding again opens the card that exists; the Want to read item stays until removed.
/// </summary>
public partial class MainWindow
{
    /// <summary>A VN Library card with no copy on this PC (added from Want to read, nothing linked yet).</summary>
    private bool IsCatalogCard(EntryViewModel? vm) => vm is not null && !GamesActive && HasNoLaunch(vm.Model);

    /// <summary>Add to Library: the card for this saved work (the existing one when the work is already in Library).</summary>
    private EntryViewModel? AddWantItemToLibrary(WantToReadItem item, string how)
    {
        if (GamesActive) return null;
        if (UnparkFromWant(item, how) is { } back) return back; // v1.83.1 a game moved here from Library: that same record comes back
        var (matches, _) = WantLinks(item);
        var existing = matches.Where(m => !m.Demo).Concat(matches).Select(m => _vm.Entries.FirstOrDefault(x => x.Id == m.EntryId)).OfType<EntryViewModel>().FirstOrDefault();
        if (existing is not null)
        {
            // v1.82 the saved installation goes to a card that has no copy yet (the same card keeps its status, collections and art)
            if (item.Local is { } li && IsCatalogCard(existing))
            {
                AttachCopy(existing, LocalCopyOf(item, li), "Want to read › Add to Library (saved installation)");
                existing.Model.SettingsExePath = li.SettingsExePath;
                if (SaveLibrary()) Log.Info($"Want to read: {item.VnId} saved installation {li.ExePath} linked to the existing card '{existing}' ({how})");
                RefreshTvLists("Want to read installation linked");
                return existing;
            }
            Log.Info($"Want to read: {item.VnId} is already in Library as '{existing}' ({existing.Id}); nothing added ({how})");
            _vm.SetStatus($"\"{existing.Title}\" is already in your Library.");
            return existing;
        }
        // v1.82 the same launch file is already a library edition (imported some other way): link it, never a second card
        if (item.Local is { } same && LocalImport.NormalizePath(same.ExePath) is { } sameExe
            && _vm.Entries.FirstOrDefault(x => x.Model.Source == EntrySource.Local && LocalImport.NormalizePath(x.Model.ExePath) == sameExe) is { } dup)
        {
            Wishlist.Link(item.VnId, dup.Id);
            Log.Info($"Want to read: {item.VnId} installation {same.ExePath} is already '{dup}' ({dup.Id}); linked, nothing added ({how})");
            _vm.SetStatus($"\"{dup.Title}\" is already in your Library.");
            return dup;
        }
        var entry = new LibraryEntry
        {
            Source = EntrySource.Local, Edition = "", Title = item.Title, VndbId = WantToRead.NormalizeId(item.VnId), ImportedTitle = item.Title,
            Description = "", RemapperEnabled = true, AddedUtc = DateTime.UtcNow,
        };
        if (item.Local is { } local) // v1.82 Add local game › Want to read kept the installation: Play works at once, no second import
        {
            entry.Edition = "Standalone";
            entry.ExePath = local.ExePath;
            entry.WorkingDirectory = local.WorkingDirectory ?? Path.GetDirectoryName(local.ExePath);
            entry.SettingsExePath = local.SettingsExePath;
        }
        var artDir = Path.Combine(S.Paths.ArtDir, entry.Id.ToString("N"));
        string? CopyArt(string? rel, string prefix)
        {
            if (S.Paths.ResolveArt(rel) is not { } src || !File.Exists(src)) return null;
            try
            {
                Directory.CreateDirectory(artDir);
                var name = $"{prefix}-{DateTime.UtcNow:yyyyMMddHHmmssfff}{Path.GetExtension(src)}";
                File.Copy(src, Path.Combine(artDir, name));
                return Path.Combine("art", entry.Id.ToString("N"), name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Want to read: artwork not copied for {item.VnId} ({ex.Message})"); return null; }
        }
        entry.Vndb = new VndbDetails
        {
            Title = item.Title, OriginalTitle = item.AltTitle, Description = item.Description, Released = item.Released,
            Languages = item.Languages.Select(l => new VndbLanguage(l)).ToList(), LanguagesFromRelease = false,
            CoverFile = CopyArt(item.CoverFile, "vndbcover"), CoverUrl = item.ImageUrl, CoverSensitive = item.CoverHidden,
            Screenshots = item.Screenshots.ToList(), FetchedUtc = item.DetailsUtc ?? item.AddedUtc,
        };
        if (item.LengthCategory is not null || item.LengthMinutes is not null)
            entry.VndbExtra = new VndbExtras { VnId = entry.VndbId ?? "", LengthCategory = item.LengthCategory, LengthMinutes = item.LengthMinutes, WorkLanguages = item.Languages.ToList(), FetchedUtc = DateTime.UtcNow };
        // your own artwork for the saved title stays yours on the card (copies: the saved item keeps its own)
        if (item.PosterArt is { } pa && CopyArt(pa.File, "cover") is { } pc) { entry.CoverFile = pc; entry.CoverFraming = pa.Framing; }
        if (item.BackgroundArt is { } ba && CopyArt(ba.File, "background") is { } bc) { entry.BackgroundFile = bc; entry.BackgroundFraming = ba.Framing; }
        var vm = new EntryViewModel(entry);
        _vm.Entries.Add(vm);
        Wishlist.Link(item.VnId, vm.Id);
        if (!SaveLibrary()) return vm;
        Log.Info($"Want to read: '{item.Title}' ({item.VnId}) added to Library {(entry.ExePath is null ? "with no copy" : $"with its saved installation {entry.ExePath} (cwd {entry.EffectiveWorkingDirectory}, settings {entry.SettingsExePath ?? "none"})")} ({how}); entry {vm.Id}; cover {(entry.CoverFile ?? entry.Vndb.CoverFile) is not null}, background {entry.BackgroundFile is not null}, {entry.Vndb.Screenshots.Count} screenshot(s); Want to read item kept");
        _vm.SetStatus(entry.ExePath is null ? $"Added \"{vm.Title}\" to Library (not installed). Link a copy when you have one." : $"Added \"{vm.Title}\" to Library. Play starts the installation saved with it.");
        RefreshTvLists("added to Library from Want to read");
        return vm;
    }

    /// <summary>v1.82 a Want to read title's saved installation as a local copy (for <see cref="AttachCopy"/>).</summary>
    private static LibraryEntry LocalCopyOf(WantToReadItem item, WantLocalInstall li) => new()
    {
        Source = EntrySource.Local, Edition = "Standalone", Title = item.Title, VndbId = WantToRead.NormalizeId(item.VnId), ExePath = li.ExePath,
        WorkingDirectory = li.WorkingDirectory ?? Path.GetDirectoryName(li.ExePath), SettingsExePath = li.SettingsExePath, RemapperEnabled = true,
    };

    /// <summary>
    /// The catalog card (no copy yet) that a new copy of a work belongs to: the same VNDB link, or a Steam AppID VNDB lists for that
    /// work's releases (from its Want to read item). Null = add the copy as its own edition, as before.
    /// </summary>
    private EntryViewModel? CatalogCardFor(LibraryEntry copy)
    {
        if (GamesActive) return null;
        var cards = _vm.Entries.Where(IsCatalogCard).Where(x => x.Id != copy.Id).ToList();
        if (cards.Count == 0) return null;
        if (WantToRead.NormalizeId(copy.VndbId) is { } vid && cards.FirstOrDefault(c => WantToRead.NormalizeId(c.Model.VndbId) == vid) is { } byVn) return byVn;
        if (copy.Source == EntrySource.Steam && copy.SteamAppId is int app)
            return cards.FirstOrDefault(c => Wishlist.Get(c.Model.VndbId ?? "") is { } w && w.SteamAppIds.Contains(app));
        return null;
    }

    /// <summary>
    /// Gives a catalog card the launch of a copy (a Steam import or a local executable): the card keeps its id, title, status,
    /// collections, notes, play history and artwork; empty artwork and VNDB data are filled from the copy.
    /// </summary>
    private void AttachCopy(EntryViewModel card, LibraryEntry copy, string how)
    {
        var m = card.Model;
        m.Source = copy.Source;
        m.SteamAppId = copy.SteamAppId; m.SteamInstallDir = copy.SteamInstallDir; m.SteamLibraryPath = copy.SteamLibraryPath;
        m.SteamOwnershipLinked = copy.SteamOwnershipLinked; m.SteamControllerMode = copy.SteamControllerMode;
        m.ExePath = copy.ExePath; m.WorkingDirectory = copy.WorkingDirectory; m.Arguments = copy.Arguments; m.TrackedExeOverride = copy.TrackedExeOverride;
        if (copy.Source == EntrySource.Local) m.RemapperEnabled = copy.RemapperEnabled;
        if (string.IsNullOrWhiteSpace(m.Edition)) m.Edition = copy.Edition is { Length: > 0 } ed ? ed : copy.Source == EntrySource.Steam ? "Steam" : "Standalone";
        m.ImportedTitle ??= copy.ImportedTitle ?? copy.Title;
        m.CoverFile ??= copy.CoverFile;
        m.BannerFile ??= copy.BannerFile; if (m.BannerOrigin is null && copy.BannerFile is not null) m.BannerOrigin = copy.BannerOrigin;
        m.BackgroundFile ??= copy.BackgroundFile;
        if (m.VndbId is null && copy.VndbId is not null) { m.VndbId = copy.VndbId; m.VndbReleaseId = copy.VndbReleaseId; m.Vndb = copy.Vndb; }
        else if (copy.VndbReleaseId is not null && WantToRead.NormalizeId(copy.VndbId) == WantToRead.NormalizeId(m.VndbId)) { m.VndbReleaseId = copy.VndbReleaseId; if (copy.Vndb is not null) m.Vndb = copy.Vndb; }
        m.Demo ??= copy.Demo;
        card.Refresh();
        card.RefreshTimes();
        Log.Info($"Library: {(copy.Source == EntrySource.Steam ? $"Steam AppID {copy.SteamAppId}" : $"local copy {copy.ExePath}")} linked to the existing card '{card}' ({card.Id}) ({how}); status {m.ReadingStatus?.ToString() ?? "none"} kept");
    }

    /// <summary>Play on a card without a copy: Link a copy… (Steam import or a local executable) instead.</summary>
    private void OpenVnLinkCopy(EntryViewModel vm, string how, FrameworkElement? from = null)
    {
        var anchor = from ?? PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot;
        var want = Wishlist.Get(vm.Model.VndbId ?? "");
        var apps = want?.FullSteamAppIds.ToList() ?? [];
        Log.Info($"Library: '{vm}' has no copy on this PC; Link a copy offered ({how}); VNDB Steam apps [{string.Join(", ", apps)}]");
        void Back() { if (anchor.IsVisible) PadNavigator.SetFocus(anchor); else if (_tv) EnsureTvFocus(); }
        if (!_tv)
        {
            var menu = new System.Windows.Controls.ContextMenu { Style = (Style)FindResource("VnContextMenu") };
            menu.Items.Add(new System.Windows.Controls.MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = $"{vm.Title} · not installed" });
            menu.Items.Add(new System.Windows.Controls.Separator());
            void Item(string label, Action run) { var mi = new System.Windows.Controls.MenuItem { Header = label }; mi.Click += (_, _) => run(); System.Windows.Automation.AutomationProperties.SetName(mi, label); menu.Items.Add(mi); }
            foreach (var app in apps.Take(3)) Item($"Import from Steam (AppID {app})…", () => VnLinkSteam(vm, app, anchor, how));
            if (apps.Count == 0) Item("Import from Steam…", () => VnLinkSteam(vm, null, anchor, how));
            Item("Link a local copy…", () => VnLinkLocal(vm, how));
            menu.PlacementTarget = anchor; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
            return;
        }
        var rows = new List<SheetRow>();
        foreach (var app in apps.Take(3))
            rows.Add(new(null, false, apps.Count > 1 ? $"Import from Steam (AppID {app})…" : "Import from Steam…", false, $"Import {vm.Title} from Steam", () => VnLinkSteam(vm, app, anchor, how))
                { Key = $"steam{app}", Glyph = "", Note = "Owned or installed on this PC", Primary = true });
        if (apps.Count == 0)
            rows.Add(new(null, false, "Import from Steam…", false, $"Import {vm.Title} from Steam", () => VnLinkSteam(vm, null, anchor, how)) { Key = "steam", Glyph = "", Note = "Choose the Steam game" });
        rows.Add(new(null, false, "Link a local copy…", false, "Link a local copy", () => { VnLinkLocal(vm, how); Back(); }) { Key = "local", Glyph = MenuGlyphs.LinkLocal, Note = "Choose its executable" });
        OpenTvSheet("Link a copy", $"{vm.Title} · not installed on this PC", rows, anchor, "vn link copy", onCancel: Back, hintColumn: true);
    }

    /// <summary>The card a Steam import should fill (set while Link a copy › Import from Steam is open).</summary>
    private EntryViewModel? _attachTarget;

    private void VnLinkSteam(EntryViewModel vm, int? app, FrameworkElement anchor, string how)
    {
        _attachTarget = vm;
        if (_tv)
        {
            OpenAddFromSteam(anchor, "Link a copy", app, _ => // v1.62 Add from Steam (was the Import from Steam sheet)
            {
                _attachTarget = null;
                Dispatcher.BeginInvoke(() => AfterLinked(vm, "Steam import"), DispatcherPriority.Loaded);
            });
            return;
        }
        try
        {
            var existing = Core.Steam.SteamImportRules.SteamAppIds(_vm.Entries.Select(x => x.Model));
            var dlg = new Views.SteamImportWindow(existing, preselect: app) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.Imported.Count > 0) CommitSteamImport(dlg.Imported, "Link a copy (dialog)");
        }
        finally { _attachTarget = null; }
        AfterLinked(vm, "Steam import");
    }

    private void VnLinkLocal(EntryViewModel vm, string how)
    {
        string? exe;
        var dbg = Views.EditEntryWindow.DebugPickExe ?? DebugEnv("VNLIBRARY_DEBUG_PICK_EXE");
        if (dbg is { Length: > 0 }) { exe = dbg == "cancel" ? null : dbg; Log.Info($"Debug: executable picker → {exe ?? "cancelled"}"); }
        else if (DebugHooks) { Log.Info("Debug: executable picker cancelled (no real dialog in a test window)"); exe = null; }
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = $"Choose the executable of {vm.Title}", Filter = "Programs|*.exe;*.bat;*.cmd;*.lnk|All files|*.*" };
            exe = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (exe is null) { Log.Info($"Library: link a local copy of '{vm}' cancelled ({how})"); return; }
        if (_vm.Entries.FirstOrDefault(x => x.Id != vm.Id && x.Model.Source == EntrySource.Local && string.Equals(x.Model.ExePath, exe, StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            Log.Info($"Library: '{exe}' is already '{same}'; not linked to '{vm}' ({how})");
            _vm.SetStatus($"That executable is already in your library as \"{same.Title}\".", error: true);
            return;
        }
        AttachCopy(vm, new LibraryEntry { Source = EntrySource.Local, Edition = "Standalone", ExePath = exe, WorkingDirectory = Path.GetDirectoryName(exe), RemapperEnabled = true }, $"Link a local copy ({how})");
        SaveLibrary();
        AfterLinked(vm, "local copy");
    }

    private void AfterLinked(EntryViewModel vm, string what)
    {
        if (IsCatalogCard(vm)) { Log.Info($"Library: '{vm}' still has no copy after {what}"); return; }
        _vm.SetStatus($"\"{vm.Title}\" is ready to play.");
        RefreshTvLists("copy linked");
        if (TvDetailsOpen && _vm.Selected?.Id == vm.Id) Dispatcher.BeginInvoke(() => PadNavigator.SetFocus(TvDetailsPlay), DispatcherPriority.Loaded);
    }
}
