using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.78 Steam captures in My screenshots. A picture listed from Steam's own folder (<c>userdata\&lt;account&gt;\760\remote\&lt;appid&gt;\screenshots</c>)
/// is Steam's record: deleting the file behind Steam's back would leave its screenshots.vdf pointing at nothing, and Steam has no
/// supported way for another app to delete one exact capture. So X › "Manage in Steam" opens Steam's screenshot manager for that
/// game (steam://open/screenshots/&lt;appid&gt;), where Steam deletes it. When the launcher becomes active again the gallery is listed again
/// and keeps the same picture (or the nearest remaining one). VN Library's own captures keep the confirmed Recycle Bin delete.
/// </summary>
public partial class MainWindow
{
    private (EntryViewModel Vm, string Path, int Index, DateTime At)? _v8SteamPending;
    private bool _v8ActivatedHooked;

    /// <summary>The AppID a Steam screenshot belongs to: from its folder (exact), else the edition's own AppID.</summary>
    internal static int? V8SteamShotApp(string path, int? editionApp)
    {
        var m = Regex.Match(path.Replace('/', '\\'), @"\\760\\remote\\(\d+)\\screenshots\\", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int app) && app > 0) return app;
        return editionApp is > 0 ? editionApp : null;
    }

    internal static string V8SteamShotUri(int? app) => app is int a ? $"steam://open/screenshots/{a}" : "steam://open/screenshots";

    /// <summary>X on a Steam capture: Manage in Steam (opens the game's screenshot manager; Steam deletes it there).</summary>
    private void V8AddSteamManageRow(List<SheetRow> rows, EntryViewModel vm, PersonalShot p, int index)
    {
        int? app = V8SteamShotApp(p.Path, vm.Model.SteamAppId);
        rows.Add(new SheetRow(null, false, "Manage in Steam", false,
            $"Manage in Steam: opens Steam's screenshot manager{(app is int a ? $" for app {a}" : "")}; delete it there so Steam keeps its own records",
            () => V8OpenSteamShots(vm, p, index, app))
        { Glyph = "", Key = "steamshots", Opens = true, Note = "Steam deletes it" });
    }

    private void V8OpenSteamShots(EntryViewModel vm, PersonalShot p, int index, int? app)
    {
        string uri = V8SteamShotUri(app);
        HookV8Activated();
        _v8SteamPending = (vm, p.Path, index, DateTime.UtcNow);
        if (DryRunLaunch)
        {
            Log.Info($"v1.78 Manage in Steam: not opened (VNLIBRARY_DEBUG_NO_LAUNCH): {uri} for '{vm.Title}' screenshot '{Path.GetFileName(p.Path)}' ({index + 1} of {vm.Personal.Count})");
            _vm.SetStatus($"Manage in Steam: {vm.Title} (test run, Steam not opened).");
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            Log.Info($"v1.78 Manage in Steam: {uri} for '{vm.Title}' screenshot '{p.Path}' ({index + 1} of {vm.Personal.Count})");
            _vm.SetStatus(app is not null
                ? $"Steam's screenshot manager opened for {vm.Title}. Delete the picture there; this gallery updates when you come back."
                : $"Steam's screenshot manager opened. Choose {vm.Title} there; this gallery updates when you come back.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _v8SteamPending = null;
            Log.Error("Manage in Steam failed", ex);
            _vm.SetStatus("Steam couldn't be opened. Is it installed?", error: true);
        }
    }

    private void HookV8Activated()
    {
        if (_v8ActivatedHooked) return;
        _v8ActivatedHooked = true;
        Activated += (_, _) => { if (_v8SteamPending is not null) Dispatcher.BeginInvoke(() => V8RefreshAfterSteam("window activated"), DispatcherPriority.Background); };
    }

    /// <summary>Back from Steam: My screenshots listed again; the same picture when it still exists, else the nearest remaining one.</summary>
    internal void V8RefreshAfterSteam(string how)
    {
        if (_v8SteamPending is not { } pend) return;
        _v8SteamPending = null;
        var vm = pend.Vm;
        int before = vm.Personal.Count;
        vm.RefreshPersonal();
        V7ForgetMinePics(vm.Id);
        var list = vm.Personal;
        int same = list.ToList().FindIndex(x => string.Equals(x.Path, pend.Path, StringComparison.OrdinalIgnoreCase));
        int at = same >= 0 ? same : Math.Clamp(pend.Index, 0, Math.Max(0, list.Count - 1));
        Log.Info($"v1.78 Manage in Steam: back ({how}); '{vm.Title}' my screenshots {before} → {list.Count}; {(same >= 0 ? $"same picture kept at {at + 1}" : list.Count > 0 ? $"picture gone, nearest {at + 1}" : "none left")}");
        if (list.Count != before) _vm.SetStatus(list.Count < before ? $"Screenshot removed in Steam. {(list.Count == 1 ? "1 screenshot" : $"{list.Count} screenshots")} left." : "My screenshots updated.");
        if (!TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm)) return;
        ShotSource target = list.Count > 0 ? ShotSource.Mine : vm.Gallery.Count > 0 ? ShotSource.Vndb : MyArtCount(vm) > 0 ? ShotSource.Art : ShotSource.Mine;
        if (_tvShotSource != ShotSource.Mine && list.Count > 0) target = _tvShotSource; // the user is on another tab: stay there
        if (target == ShotSource.Mine) _galPos[ShotSource.Mine] = at; else if (list.Count == 0) _galPos.Remove(ShotSource.Mine);
        _tvShotSource = target;
        PrepareTvShots(vm, keepSource: true);
        LoadTvShots(vm, target);
        Dispatcher.BeginInvoke(() =>
        {
            if (!TvDetailsOpen || !ReferenceEquals(TvDetails.DataContext, vm) || TvSheetOpen) return;
            bool focused = _tvFrames.Count > 0 && FocusTvFrame(target == ShotSource.Mine ? at : Math.Max(0, _galIndex));
            if (!focused) { var tab = CheckedShotTab(); PadNavigator.SetFocus(tab.IsVisible ? tab : TvDetailsPlay); }
            Log.Info($"v1.78 Manage in Steam: gallery on {ShotSourceName(target)} at {(_galIndex < 0 ? "none" : $"{_galIndex + 1} / {_tvFrames.Count}")}; focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The picture actions sheet's title and line say whose picture it is.</summary>
    private static (string Title, string Sub) V8ShotSheetHead(ViewerItem item, string title, int index) => item.Personal is { } p
        ? (p.FromSteam ? "Steam screenshot" : "My screenshot", $"{title} · {index + 1} · {(p.FromSteam ? "saved by Steam" : "captured by VN Library")}")
        : ("VNDB screenshot", $"{title} · {index + 1}");
}
