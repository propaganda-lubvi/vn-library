using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.19 compact cover menu: a left click on a Library cover selects it and opens a small menu with Play and Game settings
/// (it never launches by itself). Right-click still opens the full game menu; the controller keeps A = Play, X = game menu.
/// A second click on the same cover within the double-click time still plays it, as before.
/// </summary>
public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    private EntryViewModel? _quickDown;
    private Point _quickDownAt;
    private ContextMenu? _quickMenu;
    private DateTime _quickOpenedUtc;

    private void Card_PreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        _quickDown = e.ClickCount == 1 && sender is ListBoxItem { DataContext: EntryViewModel vm } ? vm : null;
        _quickDownAt = e.GetPosition(this);
    }

    private void Card_PreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        var down = _quickDown;
        _quickDown = null;
        if (sender is not ListBoxItem item || item.DataContext is not EntryViewModel vm || !ReferenceEquals(down, vm)) return;
        if ((e.GetPosition(this) - _quickDownAt).Length > 6) return; // a drag, not a click
        Dispatcher.BeginInvoke(() => OpenQuickMenu(item, vm), DispatcherPriority.Input);
    }

    private void OpenQuickMenu(ListBoxItem item, EntryViewModel vm)
    {
        if (_tv || !item.IsVisible || OverlayOpen) return;
        _quickMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        var install = InstallCheck.Of(vm.Model);
        bool canPlay = InstallCheck.CanLaunch(install) || IsCatalogCard(vm); // v1.59 a card without a copy: Link a copy… (Launch offers it)
        var anchor = FindPoster(item) ?? (FrameworkElement)item;
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("VnContextMenu"),
            MinWidth = 196,
            PlacementTarget = anchor,
            Placement = PlacementMode.Custom,
            DataContext = vm,
        };
        menu.CustomPopupPlacementCallback = (popup, target, offset) =>
            [new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, target.Height - 26 * TextScale.UserScale), PopupPrimaryAxis.Horizontal)];
        System.Windows.Automation.AutomationProperties.SetName(menu, $"Quick menu for {vm.Title}");

        var play = new MenuItem
        {
            Tag = "qm-play",
            FontWeight = FontWeights.SemiBold,
            IsEnabled = canPlay,
            Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 13, Foreground = canPlay ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("MutedBrush") },
        };
        if (canPlay) play.Header = vm.PlayLabel;
        else
        {
            var h = new StackPanel();
            h.Children.Add(new TextBlock { Text = "Can't play" });
            h.Children.Add(new TextBlock { Text = InstallCheck.Label(vm.Model, install), FontSize = 11.5, FontWeight = FontWeights.Normal, Foreground = (Brush)FindResource("MutedBrush") });
            play.Header = h;
        }
        System.Windows.Automation.AutomationProperties.SetName(play, canPlay ? $"Play {vm.Title}" : $"Can't play {vm.Title}: {InstallCheck.Label(vm.Model, install)}");
        play.Click += (_, _) => Launch(vm, "cover quick menu");
        var settings = new MenuItem
        {
            Tag = "qm-settings",
            Header = "Game settings…",
            Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 14 },
        };
        System.Windows.Automation.AutomationProperties.SetName(settings, $"Game settings for {vm.Title}");
        settings.Click += (_, _) => EditEntry(vm, EditSection.Details);
        menu.Items.Add(play);
        menu.Items.Add(settings);
        var share = new MenuItem { Tag = "qm-share", Header = "Share…", Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 14 } }; // v1.59
        System.Windows.Automation.AutomationProperties.SetName(share, $"Share {vm.Title}");
        share.Click += (_, _) => ShareTitle(vm, item, "cover menu");
        menu.Items.Add(share);

        // A second click on the same cover right away is a double-click: play it, as before.
        menu.PreviewMouseDown += (_, me) =>
        {
            if (menu.IsMouseOver || me.ChangedButton != MouseButton.Left) return;
            var p = me.GetPosition(item);
            bool onCover = p.X >= 0 && p.Y >= 0 && p.X <= item.ActualWidth && p.Y <= item.ActualHeight;
            if (onCover && (DateTime.UtcNow - _quickOpenedUtc).TotalMilliseconds <= GetDoubleClickTime() && canPlay)
            {
                me.Handled = true;
                menu.IsOpen = false;
                Launch(vm, "double-click");
            }
        };
        menu.Opened += (_, _) => AnimateMenuIn(menu);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_quickMenu, menu)) _quickMenu = null;
            if (item.IsVisible && !OverlayOpen && PadNavigator.FocusOf(this) is not TextBox) PadNavigator.SetFocus(item);
        };
        _quickMenu = menu;
        _quickOpenedUtc = DateTime.UtcNow;
        menu.IsOpen = true;
        Log.Info($"Cover quick menu for '{vm}' ({(canPlay ? "playable" : InstallCheck.Label(vm.Model, install))})");
    }

    /// <summary>v1.19 Details (the banner's actions): the selected edition's "Where I left off" note.</summary>
    private void HeroNote_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } vm) OpenNoteEditor(vm, sender as FrameworkElement);
    }

    private static T? FindByName<T>(DependencyObject root, string automationName) where T : FrameworkElement
    {
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (c is T t && System.Windows.Automation.AutomationProperties.GetName(t) == automationName) return t;
            if (FindByName<T>(c, automationName) is { } f) return f;
        }
        return null;
    }

    private static FrameworkElement? FindPoster(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement { Name: "Poster" } fe) return fe;
            if (FindPoster(c) is { } found) return found;
        }
        return null;
    }

    /// <summary>A brief fade and slide for a menu as it opens (instant when Windows animation effects are off).</summary>
    private void AnimateMenuIn(ContextMenu menu)
    {
        if (!Animate) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(130);
        menu.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        if (menu.RenderTransform is not TranslateTransform t) menu.RenderTransform = t = new TranslateTransform();
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, dur) { EasingFunction = ease });
    }


    // ---------- v1.19 Steam play time ----------

    private DateTime _steamPlayReadUtc;
    private DateTime? _steamPlayFileUtc;
    private bool _steamPlayReading, _steamPlayKnown;

    /// <summary>
    /// Verification hook (VNLIBRARY_DEBUG_WINDOW only): WM_APP+0x56 opens, on the selected Library cover, wParam 1 = the quick
    /// menu, 2 = the full game menu, 3 = the full menu with its Reading status submenu open, 4 = Settings, 5 = artwork editor, 6 = banner picker, 7 = collection picker, 8 = full menu with Collections open, 10 = My Collections page (posted clicks don't reach an inactive window).
    /// </summary>
    private nint CoverMenuHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != 0x8056 || !DebugHooks) return 0;
        handled = true;
        int what = (int)wParam;
        if (what == 4) { Dispatcher.BeginInvoke(() => Settings_Click(this, new RoutedEventArgs()), DispatcherPriority.Input); return 0; }
        if (what == 9) { Dispatcher.BeginInvoke(() => OpenDiscover(_vm.Selected?.Model.VndbId, "debug hook"), DispatcherPriority.Input); return 0; }
        if (what == 10) { Dispatcher.BeginInvoke(() => OpenDeskCollectionsPage("debug hook"), DispatcherPriority.Input); return 0; } // v1.25
        if (what == 7) { Dispatcher.BeginInvoke(() => OpenCollectionsMenu(_tv ? TvCollectionButton : CollectionsButton, _tv), DispatcherPriority.Input); return 0; }
        if (what is 5 or 6 && _vm.Selected is { } sel)
        {
            // 5 = artwork editor of the selected edition; 6 = the same, then its banner picker.
            if (what == 6)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    var ed = OwnedWindows.OfType<EditEntryWindow>().FirstOrDefault();
                    var cb = ed is null ? null : FindByName<Button>(ed, "Choose banner");
                    Log.Info($"Cover menu hook 6: editor {(ed is null ? "not open" : "open")}, banner button {(cb is null ? "not found" : "found")}");
                    cb?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                t.Start();
            }
            Dispatcher.BeginInvoke(() => EditEntry(sel, EditSection.Artwork), DispatcherPriority.Input);
            return 0;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_vm.Selected is not { } vm || Library.ItemContainerGenerator.ContainerFromItem(vm) is not ListBoxItem item) { Log.Warn("Cover menu hook: no selected cover"); return; }
            Log.Info($"Cover menu hook {what} on '{vm}'");
            if (what == 1) { OpenQuickMenu(item, vm); return; }
            var menu = item.ContextMenu;
            if (menu is null) return;
            menu.PlacementTarget = item;
            menu.Placement = PlacementMode.Right;
            menu.DataContext = vm;
            menu.IsOpen = true;
            if (what is 3 or 8)
                Dispatcher.BeginInvoke(() => { if (menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Tag as string == (what == 3 ? "statusmenu" : "collections")) is { } sm) sm.IsSubmenuOpen = true; }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Input);
        return 0;
    }

    private void InitPlayInfo()
    {
        SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.AddHook(CoverMenuHook);
        RefreshSteamPlay("startup");
        Activated += (_, _) => RefreshSteamPlay("window activated");
    }

    /// <summary>Re-read the Steam client's local play records in the background (at most every 30 s; unchanged files are skipped).</summary>
    private void RefreshSteamPlay(string why)
    {
        if (_steamPlayReading || (_steamPlayKnown && (DateTime.UtcNow - _steamPlayReadUtc).TotalSeconds < 30)) return;
        if (!_vm.Entries.Any(e => e.IsSteam)) return;
        _steamPlayReading = true;
        _steamPlayReadUtc = DateTime.UtcNow;
        var root = S.DetectSteamRoot();
        Task.Run(() => Core.Steam.SteamPlaytime.Read(root)).ContinueWith(t =>
        {
            _steamPlayReading = false;
            var snap = t.IsFaulted ? null : t.Result;
            if (_steamPlayKnown && snap?.FileWrittenUtc == _steamPlayFileUtc) return;
            _steamPlayKnown = true;
            _steamPlayFileUtc = snap?.FileWrittenUtc;
            EntryViewModel.SteamPlay = snap is null ? null : snap.For;
            EntryViewModel.SteamPlayWrittenUtc = snap?.FileWrittenUtc;
            foreach (var e in _vm.Entries) e.RefreshTimes();
            if (_tv) { RefreshTvLists("Steam play time"); RefreshWall(); } // v1.81.1 Continue counts Steam's last-played dates too
            int known = snap is null ? 0 : _vm.Entries.Count(e => e.IsSteam && e.Model.SteamAppId is int a && snap.For(a) is not null);
            Log.Info(snap is null
                ? $"Steam play time: not available ({why}); VN Library's own tracked time is shown"
                : $"Steam play time ({why}): account {snap.AccountId}, {snap.Apps.Count} apps, {known} of {_vm.Entries.Count(e => e.IsSteam)} Steam editions; file written {snap.FileWrittenUtc:u}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
