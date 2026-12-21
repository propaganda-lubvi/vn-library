using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VNLibrary.Core;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>v1.78 verification verbs (the harness's CopyData 4 "verb:name"): state of the redesigned Discover, Want to read, drawers,
/// header and the Steam screenshot action. Read-only except v8steamback (the same refresh the window's activation runs).</summary>
public partial class MainWindow
{
    private bool DebugV178(string verb, string name)
    {
        switch (verb)
        {
            case "v8disc": Log.Info($"Debug v8disc ({name}): {DescribeV8Discover()}"); return true;
            case "v8want": Log.Info($"Debug v8want ({name}): {DescribeV8Want()}; rows {DescribeWantRows()}"); return true;
            case "v8drawer": Log.Info($"Debug v8drawer ({name}): {DescribeV8Drawer()}"); return true;
            case "v8hdr": Log.Info($"Debug v8hdr ({name}): {DescribeV8Header()}"); return true;
            case "v8menu": OpenLauncherMenu(null, "debug hook"); Log.Info($"Debug v8menu ({name}): {DescribeV8Drawer()}"); return true;
            case "v8foot": Log.Info($"Debug v8foot ({name}): {(_v8Foot is { IsVisible: true } ? _v8FootSaid : "hidden")}; general footer {TvFooter.Visibility}"); return true;
            case "v8title": TvDiscoverTitle.Text = name; Dispatcher.BeginInvoke(() => Log.Info($"Debug v8title: {DescribeV8Discover()}"), System.Windows.Threading.DispatcherPriority.ContextIdle); return true; // layout check with an extreme title
            case "v8dd": Log.Info($"Debug v8dd ({name}): open {TvDdOpen} want {_ddWant} title '{DdRow?.Title}'"); return true;
            case "v9": // v1.79 Discover (restored), backgrounds, drawers, collection overview
                Log.Info($"Debug v9 ({name}): discover start {TvDiscoverStripEmpty.Visibility} '{TvDiscoverStripEmptyTitle.Text}', info {TvDiscoverInfo.Visibility} '{TvDiscoverTitle.Text}', syn {TvDiscoverSyn.ActualHeight:0}, results {_dPool.Count}, refine btn {TvDiscoverRefine.Visibility}, preview {V8PreviewOn}/{V8DiscoverOn}, " +
                    $"shot {_dpIndex + 1}/{_dpShots.Count} pill '{(_v8ShotPill is { Visibility: Visibility.Visible } ? _v8ShotPillText?.Text : "-")}', pager {TvDiscoverPager.Visibility} {TvDiscoverPager.Margin.Left:0}; bg {DescribeV9Bg()}; " +
                    $"drawer {DescribeV8Drawer()}; overview {string.Join(" | ", OverviewTiles().Select(t => $"{t.Name}:{t.Count}{(ColAutomatic(t) ? "a" : "")}"))}");
                return true;
            case "v8steamback": V8RefreshAfterSteam("debug hook"); Log.Info($"Debug v8steamback ({name}): done"); return true;
            case "v8shots":
            {
                var vm = TvDetails.DataContext as EntryViewModel;
                Log.Info($"Debug v8shots ({name}): {(vm is null ? "no Details" : $"'{vm.Title}' app {vm.Model.SteamAppId}: {string.Join(" | ", vm.Personal.Select((p, i) => $"{i + 1} {(p.FromSteam ? "steam" : "own")} {System.IO.Path.GetFileName(p.Path)}"))}; source {_tvShotSource}, index {_galIndex}")}");
                return true;
            }
            default: return DebugV180(verb, name); // v1.80
        }
    }

    private string DescribeV8Discover()
    {
        string R(FrameworkElement e) { try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return e.IsVisible ? $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}" : "hidden"; } catch (InvalidOperationException) { return "?"; } }
        var row = DiscoverArtRow;
        int lines = TvDiscoverTitle.LineHeight > 0 ? (int)Math.Round(TvDiscoverTitle.ActualHeight / TvDiscoverTitle.LineHeight) : 0;
        string modes = _v8Modes is null ? "-" : string.Join(" ", _v8Modes.Children.OfType<Button>().Select(b => $"{b.DataContext}{(AutomationProperties.GetItemStatus(b) == "current" ? "*" : "")}{(b.IsEnabled ? "" : "(off)")}"));
        return $"on {V8DiscoverOn}, results {_dPool.Count}, mode {V8CurrentMode()} [{modes}] pending {_v8Pending?.Label ?? "-"} busy {_discover?.Busy}, mood {V8MoodName}, hide {DiscoverHideApplied}; " +
               $"selected {_dFocus + 1}/{_dSeq.Count} '{row?.Title}' id {row?.Result.Vn.Id}; title '{TvDiscoverTitle.Text}' {TvDiscoverTitle.FontSize:0}px {lines} line(s) {R(TvDiscoverTitle)}; tags '{TvDiscoverTags.Text}'; " +
               $"syn {TvDiscoverSyn.Text.Length} chars {R(TvDiscoverSyn)}; save '{AutomationProperties.GetHelpText(TvDiscoverSave)}' {R(TvDiscoverSave)}; info {R(TvDiscoverInfo)}; " +
               $"hero img {(TvDiscoverHeroImg.Source is null ? "none" : $"{R(TvDiscoverHeroImg)} op {TvDiscoverHeroImg.Opacity:0.00}")}; frame {(_mtHeroFrame is null ? "-" : R(_mtHeroFrame))}; shots {_dpIndex + 1}/{_dpShots.Count} pill '{(_v8ShotPill is { IsVisible: true } ? _v8ShotPillText?.Text : "hidden")}'; " +
               $"pager {R(TvDiscoverPager)} prev {TvDiscoverShotPrev.Opacity:0.0} next {TvDiscoverShotNext.Opacity:0.0}; rail card {DItemW:0}x{DItemH:0} clip {R(TvDiscoverStripClip)}; kept pictures {_v8Bmp.Count}; " +
               $"focus {PadNavigator.DescribeFocus(this)}; footer '{_v8FootCount?.Text}'";
    }

    private string DescribeV8Drawer()
    {
        if (_v8Open is not { } d) return "closed";
        string R(FrameworkElement e) { try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}"; } catch (InvalidOperationException) { return "?"; } }
        var f = PadNavigator.FocusOf(this) as Button;
        string rows = string.Join(" | ", d.Rows.Where(r => r.IsVisible).Select(r => $"{(ReferenceEquals(r, f) ? "*" : "")}{d.Specs[r].Key}{(d.Specs[r].ValueText is { } v ? $"=‹{v.Text}›" : "")}{(r.IsEnabled ? "" : "(off)")} {R(r)}"));
        return $"{d.Name} panel {R(d.Panel)} sub '{(d.Sub.IsVisible ? d.Sub.Text : "")}'; rows {rows}; foot [{string.Join(", ", d.Foot.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName))}]; focus {PadNavigator.DescribeFocus(this)}; opener {(d.Opener is null ? "none" : AutomationProperties.GetName(d.Opener))}";
    }

    private string DescribeV8Header()
    {
        string V(UIElement e) => e.Visibility.ToString()[0..1];
        return $"applied {_v8HeaderApplied}; shelf label {(_v8ShelfBtn is { } b ? $"{b.Visibility} '{_v8ShelfName?.Text}'" : "none")}; switcher {V(TvShelfSwitch)} profile {V(TvProfileButton)} settings {V(TvSettingsButton)} window {V(TvWindowButton)} phone {V(TvPhoneSyncButton)}; " +
               $"row [{string.Join(", ", TvHeaderRow().Select(AutomationProperties.GetName))}]";
    }
}
