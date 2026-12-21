using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.77 Details gallery controls:
/// <list type="bullet">
/// <item>View (a tap) switches the gallery tab: Screenshots → My screenshots → My Artwork → Screenshots, only tabs that have pictures.
/// LB / RB stay title navigation, LT / RT previous / next picture, Y Read more, X More / picture actions, B Back. The footer shows
/// "⧉ Gallery tab" when there is more than one tab.</item>
/// <item>Delete for one of my own screenshots (X on its thumbnail › Delete screenshot… › confirm): the file goes to the Windows
/// Recycle Bin (undoable there). Only VN Library's own captures: a Steam screenshot is listed by Steam's screenshot manager and is
/// deleted there. The gallery and count change only after the file is gone; the nearest remaining picture is selected, or another
/// tab when it was the last one. Cancel or a failure keeps the picture and its focus.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== View: gallery tab

    private static readonly ShotSource[] V7TabOrder = [ShotSource.Vndb, ShotSource.Mine, ShotSource.Art];

    /// <summary>The Library Details gallery tabs that can be shown (pictures, or the one shown now).</summary>
    private List<ShotSource> V7UsableTabs(EntryViewModel vm) => V7TabOrder.Where(s => s == _tvShotSource || ShotSourceCount(vm, s) > 0).ToList();

    private bool V7GalleryTabsAvailable => TvDetailsOpen && _tvGallery && !_tvReadMore && TvDetails.DataContext is EntryViewModel vm && V7UsableTabs(vm).Count > 1;

    /// <summary>View tapped: the next gallery tab in Library Details, or the other source in VNDB Details. False elsewhere.</summary>
    private bool V7GalleryTabPad(NavCommand cmd)
    {
        if (cmd != NavCommand.ViewTap || !_tv || TvSheetOpen || GameMenuOpen || OskOpen) return false;
        if (TvDetailsOpen && _tvGallery) { V7CycleGalleryTab("View"); return true; }
        if (TvDdOpen && !_ddReadMore && DdBothSources) { SetDdSource(_ddSrc == DdSource.Mine ? DdSource.Vndb : DdSource.Mine, "View"); return true; }
        return false;
    }

    private void V7CycleGalleryTab(string how)
    {
        if (!TvDetailsOpen || !_tvGallery || TvDetails.DataContext is not EntryViewModel vm) return;
        if (_tvReadMore) { Log.Info($"v1.77 gallery tab: {how} ignored (full synopsis open)"); return; }
        var usable = V7UsableTabs(vm);
        if (usable.Count <= 1) { Log.Info($"v1.77 gallery tab: {how} ignored (only {ShotSourceName(_tvShotSource)} has pictures)"); return; }
        int at = usable.IndexOf(_tvShotSource);
        var src = usable[(at + 1) % usable.Count];
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inStrip = f is { DataContext: TvShot } && TvDetailsShots.IsAncestorOf(f);
        bool onTab = f is not null && TvShotTabs().Contains(f);
        var tab = src == ShotSource.Mine ? TvShotTabMine : src == ShotSource.Art ? (System.Windows.Controls.Primitives.ToggleButton)TvMyArtTab : TvShotTabVndb;
        tab.IsChecked = true; // TvShotTab_Checked loads the source at its remembered picture
        Cue(UiCue.Navigate, "gallery tab");
        Dispatcher.BeginInvoke(() =>
        {
            if (!TvDetailsOpen) return;
            // focus stays on the same kind of control; anywhere else (Play, the actions, tags) it stays where it is
            if (inStrip && !FocusTvFrame(_galIndex < 0 ? 0 : _galIndex)) PadNavigator.SetFocus(tab);
            else if (onTab) PadNavigator.SetFocus(tab);
            Log.Info($"v1.77 gallery tab: {how} → {ShotSourceName(src)} at {(_galIndex < 0 ? "none" : $"{_galIndex + 1} / {_tvFrames.Count}")}; tabs [{string.Join(", ", usable.Select(ShotSourceName))}]; focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    // ===================================================================================================================== Delete a screenshot of mine

    /// <summary>Adds "Delete screenshot…" to a Library Details thumbnail's actions (my own screenshots only).</summary>
    private void V7AddDeleteRow(List<SheetRow> rows, FrameworkElement thumb, ViewerItem item)
    {
        if (item.Personal is not { } p || thumb.DataContext is not TvShot { Personal: true } ts || TvDetails.DataContext is not EntryViewModel vm) return;
        if (p.FromSteam || !V7IsOwnCapture(vm, p.Path))
        {
            V8AddSteamManageRow(rows, vm, p, ts.Index); // v1.78 Steam deletes its own capture (its screenshot manager for this game)
            return;
        }
        rows.Add(new SheetRow(null, false, "Delete screenshot…", false, "Delete screenshot (asks first)", () => V7ConfirmDeleteShot(vm, p, ts.Index, thumb)) { Glyph = "", Key = "delete" });
    }

    private bool V7IsOwnCapture(EntryViewModel vm, string path)
    {
        try
        {
            string dir = Path.GetFullPath(S.Paths.ScreenshotsDir(vm.Id)).TrimEnd('\\') + "\\";
            return Path.GetFullPath(path).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    private void V7ConfirmDeleteShot(EntryViewModel vm, PersonalShot p, int index, FrameworkElement thumb)
    {
        int total = vm.Personal.Count;
        var rows = new List<SheetRow>
        {
            new(null, false, "Keep it", false, "Keep the screenshot", () => Log.Info($"v1.77 delete screenshot: kept '{Path.GetFileName(p.Path)}' (cancel)")) { Glyph = "", Primary = true, Key = "keep" },
            new(null, false, "Delete screenshot", false, "Delete screenshot: move it to the Recycle Bin", () => V7DeleteShot(vm, p, index)) { Glyph = "", Key = "confirm", Note = "Recycle Bin" },
        };
        OpenTvSheet("Delete this screenshot?", $"{vm.Title} · {index + 1} of {total} · moves to the Recycle Bin", rows, thumb, "delete screenshot", focusKey: "keep", width: 620);
        Log.Info($"v1.77 delete screenshot: asking about '{p.Path}' ({index + 1} of {total})");
    }

    private async void V7DeleteShot(EntryViewModel vm, PersonalShot p, int index)
    {
        string path = p.Path;
        string? error = null;
        bool ok = await Task.Run(() =>
        {
            try { return V7Recycle(path, out error) && !File.Exists(path); }
            catch (Exception ex) { error = ex.Message; return false; }
        });
        bool here = TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, vm);
        if (!ok)
        {
            Log.Warn($"v1.77 delete screenshot: '{path}' not deleted ({error ?? "the file is still there"}); the picture stays");
            _vm.SetStatus($"Couldn't delete the screenshot: {error ?? "the file is still there"}.", error: true);
            if (here) Dispatcher.BeginInvoke(() => { if (_tvShotSource == ShotSource.Mine) FocusTvFrame(index); QueueTvHints(); }, DispatcherPriority.Loaded);
            return;
        }
        vm.RemovePersonal(path);
        V7ForgetMinePics(vm.Id);
        int left = vm.Personal.Count;
        Log.Info($"v1.77 delete screenshot: '{path}' moved to the Recycle Bin; {left} of mine left for '{vm.Title}'");
        _vm.SetStatus($"Screenshot moved to the Recycle Bin. {(left == 1 ? "1 screenshot" : $"{left} screenshots")} left.");
        if (!here) return;
        ShotSource target = ShotSource.Mine;
        if (left == 0) target = vm.Gallery.Count > 0 ? ShotSource.Vndb : MyArtCount(vm) > 0 ? ShotSource.Art : ShotSource.Mine;
        int at = Math.Clamp(index, 0, Math.Max(0, left - 1)); // the next one takes its place; the previous one when it was the last
        if (target == ShotSource.Mine) _galPos[ShotSource.Mine] = at; else _galPos.Remove(ShotSource.Mine);
        _tvShotSource = target;
        PrepareTvShots(vm, keepSource: true); // counts and tabs (an empty My screenshots tab is hidden)
        LoadTvShots(vm, target);
        Dispatcher.BeginInvoke(() =>
        {
            if (!TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
            bool focused = _tvFrames.Count > 0 && FocusTvFrame(target == ShotSource.Mine ? at : Math.Max(0, _galIndex));
            if (!focused)
            {
                var tab = CheckedShotTab();
                PadNavigator.SetFocus(tab.IsVisible ? tab : TvDetailsPlay);
            }
            Log.Info($"v1.77 delete screenshot: gallery on {ShotSourceName(target)} at {(_galIndex < 0 ? "none" : $"{_galIndex + 1} / {_tvFrames.Count}")}; focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The decoded thumbnails / large pictures of my screenshots for a game are cached by index: an index means another file
    /// after a delete, so they are dropped (they decode again from disk).</summary>
    private void V7ForgetMinePics(Guid game)
    {
        string prefix = $"{game:N}|m|";
        foreach (var k in _detailsThumbs.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _detailsThumbs.Remove(k);
        foreach (var k in _detailsLarge.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) _detailsLarge.Remove(k);
    }

    // Windows Recycle Bin (silent: no confirmation, progress or error UI; the app asked already)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct V7ShFileOp
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int V7SHFileOperation(ref V7ShFileOp op);

    private static bool V7Recycle(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path)) { error = "the file is no longer there"; return false; }
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new V7ShFileOp { wFunc = FO_DELETE, pFrom = Path.GetFullPath(path) + "\0\0", fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI };
        int r = V7SHFileOperation(ref op);
        if (r != 0) { error = $"Windows refused (code 0x{r:X})"; return false; }
        if (op.fAnyOperationsAborted) { error = "the delete was cancelled"; return false; }
        return true;
    }
}
