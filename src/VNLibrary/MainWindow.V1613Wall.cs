using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.61.3 predictable navigation and poster presentation in the Wallpaper view (hands-on findings on 1.61.2).
/// <list type="bullet">
/// <item><b>Up goes to the header</b> (1.61.2 opened Browse): from a poster Up reaches the page's toolbar when it shows (Muted: the search
/// row while it is open), else the open page's tab; Left / Right then move along the shelf switch, tabs and page actions; Down from the
/// header comes back to the poster that was selected.</item>
/// <item><b>Quick actions</b> (the ⋯ header button, or a tap of View on a controller): Carousel / Single poster and Wallpaper Only. B closes
/// it on the control or poster it was opened from. Navigation, Search and Filters stay in the header.</item>
/// <item><b>Carousel / Single poster per page</b> (<c>tvWallSingle</c>, e.g. "vn:Library"): each tab of each library keeps its own choice.
/// Carousel: the selected cover full size and opaque, its neighbours a little smaller and slightly translucent (the face is scaled, the
/// focus ring is the button's own and never scaled). Single poster: only the selected cover, always in the strip's first slot at the
/// lower left (the other posters are collapsed and the ring strip rests), Left / Right still change the title.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ---------- presentation ----------

    private const double WallSideScale = 0.88; // v1.73 neighbours are dimmed by a veil (WallSideDim), not made translucent

    /// <summary>"vn:Library", "games:Collections"…: the page whose presentation applies now (null: no Wallpaper view).</summary>
    private string? WallPresKey => WallPage is { } p ? $"{WallShelfKey}:{p}" : null;

    /// <summary>The page shows a single poster (never in Minimal, which has its own artwork-only rules).</summary>
    private bool WallSingle => !MinOn && WallPresKey is { } k && S.Settings.TvWallSingle.Contains(k);

    private bool _wallSingleApplied, _wallSingleMigrated;
    private string? _wallSingleKey;

    private void SetWallSingle(bool single, string how)
    {
        if (WallPresKey is not { } key) return;
        var list = S.Settings.TvWallSingle;
        list.RemoveAll(x => x == key);
        if (single) list.Add(key);
        S.SaveSettings();
        ApplyWallPresentation(animate: true);
        Log.Info($"TV Wallpaper view: {key} → {(single ? "Single poster" : "Carousel")} ({how}); selected '{WallTitleOf(WallSelectedData)}'; single pages now [{string.Join(", ", list)}]");
    }

    /// <summary>1.61.2's one switch for every page: when it was off, only the current library's Library page keeps the single poster.</summary>
    private void MigrateWallNeighbors()
    {
        if (_wallSingleMigrated) return;
        _wallSingleMigrated = true;
        if (S.Settings.TvWallNeighbors) return;
        string key = $"{WallShelfKey}:Library";
        if (!S.Settings.TvWallSingle.Contains(key)) S.Settings.TvWallSingle.Add(key);
        S.Settings.TvWallNeighbors = true; S.SaveSettings();
        Log.Info($"TV Wallpaper view: 1.61.2 'neighbouring posters off' kept as Single poster for {key} only");
    }

    /// <summary>The strip as the page's presentation says: every poster (Carousel) or the selected one alone in the first slot. Called
    /// after every build, focus move and page change; cheap when nothing changed.</summary>
    private void ApplyWallPresentation(bool animate = false)
    {
        if (_wallItems.Count == 0 || _wallRing is null) return;
        MigrateWallNeighbors();
        bool single = WallSingle;
        string? key = WallPresKey;
        bool changed = single != _wallSingleApplied || key != _wallSingleKey;
        _wallSingleApplied = single; _wallSingleKey = key;
        for (int i = 0; i < _wallItems.Count; i++)
        {
            var b = _wallItems[i];
            var v = single && i != _wallIndex ? Visibility.Collapsed : Visibility.Visible;
            if (b.Visibility != v) b.Visibility = v;
            if (!b.IsHitTestVisible) b.IsHitTestVisible = true;
        }
        _wallRing.Suspended = single;
        if (changed)
        {
            _wallRow!.UpdateLayout();
            _wallRing.Refresh();
            FitWallStrip();
            WallRealize();
            WallScrollTo(_wallIndex, animate: false);
            WallPlaceCaption();
            Log.Info($"TV Wallpaper view: {key} shows {(single ? "a single poster (first slot)" : $"the carousel ({_wallItems.Count} posters)")}");
        }
        StyleWallCarousel(animate && !changed);
    }

    /// <summary>A poster about to take focus in Single poster mode must be laid out first (it was collapsed).</summary>
    private void WallReveal(Button b)
    {
        if (b.Visibility != Visibility.Visible) { b.Visibility = Visibility.Visible; _wallRow?.UpdateLayout(); }
    }

    /// <summary>Carousel: the selected poster full size and opaque, the others a step smaller and slightly translucent (their art stays
    /// easy to recognise). The scale is the poster's own part of its transform group (the ring strip owns the offset), so the dark tile,
    /// edge and cover shrink together; the focus ring belongs to the selected (unscaled) poster. Single poster: plain. Minimal keeps its
    /// own Titles styling.</summary>
    private void StyleWallCarousel(bool animate)
    {
        if (MinOn) return;
        bool plain = WallSingle;
        foreach (var b in _wallItems) StyleWallFace(b, plain, animate);
    }

    private void StyleWallFace(Button b, bool plain, bool animate)
    {
        if (MinOn) return;
        plain |= WallPage == "Collections"; // v1.74 My Collections' rail: every tile full size, none dimmed
        bool sel = _wallItems.IndexOf(b) == _wallIndex;
        double s = plain || sel ? 1 : WallSideScale, dim = plain || sel ? 0 : WallSideDim;
        var st = Controls.RingStrip.PartsOf(b).Scale;
        if (b.Opacity != 1) { b.BeginAnimation(OpacityProperty, null); b.Opacity = 1; } // v1.73 the cover stays opaque
        if (Math.Abs(st.ScaleX - s) < 0.001 && Math.Abs(WallDimOf(b) - dim) < 0.001 && !st.HasAnimatedProperties) return;
        if (animate && Animate && b.IsVisible)
        {
            var d = TimeSpan.FromMilliseconds(170);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s, d) { EasingFunction = ease });
            st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s, d) { EasingFunction = ease });
            SetWallDim(b, dim, animate: true);
        }
        else
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null); st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = st.ScaleY = s; SetWallDim(b, dim, animate: false);
        }
    }

    // ---------- Up / Down between the strip and the header ----------

    /// <summary>Down from the header in the Wallpaper view: the page toolbar when it shows (non-Muted, or Muted's open search row), else the
    /// poster that was selected (its selection and presentation unchanged).</summary>
    private bool WallHeaderDown(FrameworkElement f)
    {
        var page = WallPage;
        if (page is null || MinChrome || _wallHost is not { Visibility: Visibility.Visible } || _wallItems.Count == 0 || _wallBody is not { IsVisible: true }) return false;
        // Muted: the page toolbar only while a search row is open in it (as Up); other themes: their toolbar between header and strip
        if (WallToolbar(page) is { IsVisible: true } bar && PadNavigator.Collect(bar, null).Any(x => x.IsVisible && (!MutedOn || x is TextBox)))
        {
            FocusWallToolbar(page);
            Log.Info($"TV Wallpaper view: Down from the header ({AutomationProperties.GetName(f)}) → toolbar {PadNavigator.DescribeFocus(this)}");
            return true;
        }
        FocusWall(null, "Down from the header");
        Log.Info($"TV Wallpaper view: Down from the header ({AutomationProperties.GetName(f)}) → {PadNavigator.DescribeFocus(this)}");
        return true;
    }

    private bool _pickHooked;

    /// <summary>Up from the strip in Muted: the open page's tab (Left / Right then reach the switch, tabs and page actions).</summary>
    private void WallUpToHeader(string page)
    {
        var tab = TvTabButton(CurrentTvTab);
        // v1.63 the selected poster stays in the row while focus is in the header (after a drag it could be round the ring, out of
        // sight, with its title and wallpaper still shown)
        if (_wallRing is { Moving: false } && _wallIndex >= 0) WallScrollTo(_wallIndex, animate: true);
        PadNavigator.SetFocus(tab); OnTvFocus(tab);
        Log.Info($"TV Wallpaper view: Up → header ({AutomationProperties.GetName(tab)}; {WallShelfKey} {page}, '{WallTitleOf(WallSelectedData)}' stays selected)");
    }

    // ---------- Quick actions ----------

    private bool QuickActionsHere => _tv && WallPage is not null && !MinChrome && !MutedCovered && !TvDetailsOpen && _wallHost is { Visibility: Visibility.Visible } && _wallItems.Count > 0;

    /// <summary>The header opener: shown wherever Quick actions applies (it follows the page, theme and covering pages).</summary>
    private void UpdateQuickOpener()
    {
        bool on = QuickActionsHere;
        var st = (Style)FindResource(_mutedSlimApplied ? "TvTabMuted" : "TvButton");
        if (!ReferenceEquals(TvHeadQuick.Style, st)) TvHeadQuick.Style = st;
        if ((TvHeadQuick.Visibility == Visibility.Visible) != on)
        {
            if (!on && TvHeadQuick.IsKeyboardFocusWithin) { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); }
            TvHeadQuick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _tvHeaderRoom = -1; FitTvHeader();
        }
        // Muted Continue (Wallpaper view): Pick something / Pick from my library as header actions
        if (!_pickHooked)
        {
            _pickHooked = true;
            TvHeadPick.Click += (_, _) => Shuffle_Click(TvHeadPick, new RoutedEventArgs());
            TvHeadPickLib.Click += (_, _) => PickFromLibrary_Click(TvHeadPickLib, new RoutedEventArgs());
        }
        bool pick = _mutedSlimApplied && !MutedCovered && WallPage == "Continue" && PageView("Continue") == "Wallpaper" && !MinChrome;
        // v1.83.1 one header control: + Pick from my library (its picker has Surprise me, and Shuffle for the old Pick something). The shuffle
        // button opened another surprise pick beside it: two focus stops and two labels for one job.
        if (TvHeadPick.Visibility != Visibility.Collapsed) { if (TvHeadPick.IsKeyboardFocusWithin) PadNavigator.SetFocus(TvHeadPickLib.IsVisible ? TvHeadPickLib : TvTabButton(CurrentTvTab)); TvHeadPick.Visibility = Visibility.Collapsed; _tvHeaderRoom = -1; FitTvHeader(); }
        foreach (var pb in new[] { TvHeadPickLib })
        {
            if ((pb.Visibility == Visibility.Visible) == pick) continue;
            if (!pick && pb.IsKeyboardFocusWithin) PadNavigator.SetFocus(TvTabButton(CurrentTvTab));
            pb.Visibility = pick ? Visibility.Visible : Visibility.Collapsed;
            _tvHeaderRoom = -1; FitTvHeader();
        }
        // My Collections without collections of your own: the short note beside +
        bool none = _vm.Collections.Items.Count + _vm.SmartRules.Items.Count == 0;
        bool note = TvHeadNew.Visibility == Visibility.Visible && none;
        if (!note) { TvHeadNoCustom.Tag = null; Vis(TvHeadNoCustom, false); }
        else if (TvHeadNoCustom.Tag is not "fit" && TvHeadNoCustom.Visibility != Visibility.Visible) { Vis(TvHeadNoCustom, true); _tvHeaderRoom = -1; FitTvHeader(); } // the header fit may hide it again
    }

    private void TvHeadQuick_Click(object sender, RoutedEventArgs e) => OpenQuickActions(TvHeadQuick, "header button");

    /// <summary>A tap of View: Quick actions where it applies (again: closes it); elsewhere nothing.</summary>
    private bool QuickActionsPad(NavCommand cmd)
    {
        if (cmd != NavCommand.ViewTap) return false;
        if (TvSheetOpen && _tvSheetName == "quick actions") { CloseTvSheet("View", null); return true; }
        if (TvSheetOpen || GameMenuOpen || OskOpen) return true;
        if (QuickActionsHere) OpenQuickActions(PadNavigator.FocusOf(this) as FrameworkElement, "View");
        else Log.Info("Quick actions: View tap ignored (not in the Wallpaper view)");
        return true;
    }

    private void OpenQuickActions(FrameworkElement? from, string how)
    {
        if (!QuickActionsHere) return;
        var page = WallPage!;
        bool single = WallSingle;
        var anchor = from is { IsVisible: true } ? from : (FrameworkElement?)_wallItems.ElementAtOrDefault(_wallIndex) ?? TvHeadQuick;
        var rows = new List<SheetRow>
        {
            new(null, false, "Carousel", !single, "Quick actions: Carousel", () => { if (WallSingle) SetWallSingle(false, $"Quick actions ({how})"); }) { Glyph = "", SavedText = "On", Key = "carousel" },
            new(null, false, "Single poster", single, "Quick actions: Single poster", () => { if (!WallSingle) SetWallSingle(true, $"Quick actions ({how})"); }) { Glyph = "", SavedText = "On", Key = "single" },
            new(null, false, "Wallpaper Only", false, "Quick actions: Wallpaper Only", () => Dispatcher.BeginInvoke(() => EnterWallOnly("Quick actions"), DispatcherPriority.ContextIdle)) { Glyph = "", Key = "wallonly" },
        };
        string sub = $"{PageViewLabel(page)} · {(GamesActive ? "Game Shelf" : "VN Library")}";
        Log.Info($"Quick actions: opened ({how}, {WallPresKey}, {(single ? "Single poster" : "Carousel")}); opener {AutomationProperties.GetName(anchor)}");
        OpenTvSheet("Quick actions", sub, rows, anchor, "quick actions", focusKey: single ? "single" : "carousel", width: 470, compact: true);
    }
}

public partial class MainWindow
{
    /// <summary>The views a Wallpaper-capable page offers (OpenPageViewSheet's list).</summary>
    private static string[] PageViews(string page) => page switch { "Library" => ["Grid", "Carousel", "Wallpaper", MinimalView], "Continue" => ["Rail", "Wallpaper"], _ => ["Grid", "Wallpaper"] };

    private static string? PageOfTab(TvTab tab) => tab switch { TvTab.Library => "Library", TvTab.Collections => "Collections", TvTab.Continue => "Continue", TvTab.Want => "Want", _ => null };

    /// <summary>
    /// v1.61.3 the library switch is navigation: the destination keeps its own last chosen view for the page it opens on; only when it has
    /// none yet and that page offers the view shown now is that view carried across (saved for it). Nothing else is written, so a switch
    /// never turns Minimal on by itself (1.61.2's Browse switch saved Minimal for the other library) and never touches the destination's
    /// Carousel / Single poster choice. Runs after the swap (the current shelf is the destination).
    /// </summary>
    private void CarryPageView(TvTab tab, string? srcView, string how)
    {
        if (PageOfTab(tab) is not { } page) return;
        string key = $"{WallShelfKey}:{page}";
        if (S.Settings.TvPageViews.TryGetValue(key, out var own) && own.Length > 0) { Log.Info($"TV view: {key} keeps its own view {own} (shelf switch, {how})"); return; }
        if (srcView is null || !PageViews(page).Contains(srcView)) { Log.Info($"TV view: {key} has no saved view; {srcView ?? "none"} not offered there, default {PageView(page)} ({how})"); return; }
        S.Settings.TvPageViews[key] = srcView; S.SaveSettings();
        Log.Info($"TV view: {key} had no saved view → {srcView} carried across (shelf switch, {how})");
    }
}

public partial class MainWindow
{
    /// <summary>v1.61.3 the title last selected on the Library tab in the Wallpaper view (or Minimal), per library.</summary>
    private readonly Dictionary<string, Guid> _libWallSel = new();

    /// <summary>
    /// v1.61.3 back on the Library tab from another tab: its own last selection, not the title Continue or Want to read selected meanwhile
    /// (their posters move the app's selection so the wallpaper follows them). Wallpaper view and Minimal only; a title no longer shown
    /// (filters, removed) leaves the selection as it is.
    /// </summary>
    private void RestoreLibWallSelection(string how)
    {
        if (PageView("Library") is not ("Wallpaper" or MinimalView) || !_libWallSel.TryGetValue(WallShelfKey, out var id)) return;
        if (_vm.Selected?.Id == id || _tvLibrary.FirstOrDefault(v => v.Id == id) is not { } vm) return;
        Log.Info($"TV Wallpaper view: Library tab ({how}) → its own selection '{vm.Title}' (was '{_vm.Selected?.Title}' from another tab)");
        _vm.Selected = vm;
    }
}
