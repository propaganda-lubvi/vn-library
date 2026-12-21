using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.20 Window menu: Minimize, Maximize / Restore (Desktop Mode) and Exit VN Library, reachable with the controller alone
/// (the Menu ≡ button anywhere, or the window button in the top bar / TV header). The native caption buttons can't take
/// controller focus, so this is the controller's way out. Exit asks first, with Cancel focused. B closes the menu and puts
/// focus back where it was opened from. Desktop Mode stays its own action (leaving TV Mode keeps the app open).
/// </summary>
public partial class MainWindow
{
    private void WindowMenu_Click(object sender, RoutedEventArgs e) => OpenWindowMenu(sender as FrameworkElement, "button");

    private FrameworkElement WindowMenuAnchor => _tv ? TvWindowButton : WindowMenuButton;

    private ContextMenu NewMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        if (_tv && TvScale.ScaleX * 1.35 > 1) menu.LayoutTransform = new ScaleTransform(TvScale.ScaleX * 1.35, TvScale.ScaleX * 1.35);
        return menu;
    }

    private MenuItem MenuEntry(string glyph, string text, string name, Action run)
    {
        var mi = new MenuItem
        {
            Header = text, Style = (Style)FindResource("VnMenuItem"),
            Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 14 },
        };
        // Close explicitly (a menu opened without keyboard focus isn't in menu mode and wouldn't close on its own).
        mi.Click += (_, _) => { if (ItemsControl.ItemsControlFromItemContainer(mi) is ContextMenu cm) cm.IsOpen = false; run(); };
        System.Windows.Automation.AutomationProperties.SetName(mi, name);
        return mi;
    }

    /// <summary>Open the Window menu under its button; <paramref name="origin"/> (default: the focused control) gets focus back on close.</summary>
    public void OpenWindowMenu(FrameworkElement? anchor, string how, FrameworkElement? origin = null, string? focusName = null)
    {
        origin ??= PadNavigator.FocusOf(this) as FrameworkElement;
        anchor ??= WindowMenuAnchor;
        if (!anchor.IsVisible) anchor = _tv ? (TvDesktopButton.IsVisible ? TvDesktopButton : TvWindowButton.IsVisible ? TvWindowButton : TvSettingsButton) : (FrameworkElement)TopBar;
        var menu = NewMenu(anchor);
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "VN Library", Tag = _tv ? "TV Mode window" : "Window" });
        bool chose = false;
        menu.Items.Add(MenuEntry("", "Minimize", "Window: Minimize", () => { chose = true; MinimizeFromMenu(how); }));
        if (!_tv)
        {
            bool max = WindowState == WindowState.Maximized;
            menu.Items.Add(MenuEntry(max ? "" : "", max ? "Restore" : "Maximize", max ? "Window: Restore" : "Window: Maximize", () =>
            {
                ToggleMaximize();
                Log.Info($"Window menu: {(WindowState == WindowState.Maximized ? "maximized" : "restored")} ({how})");
            }));
        }
        // v1.21: Settings from the controller anywhere (TV Mode stays fullscreen; focus comes back to where the menu was opened).
        menu.Items.Add(MenuEntry("", "Settings…", "Window: Settings", () => { chose = true; Dispatcher.BeginInvoke(() => OpenSettings(origin, $"Window menu ({how})"), DispatcherPriority.Loaded); }));
        // v1.61.1 TV Mode: Desktop Mode here too (Muted Wallpaper's one-row header has no Desktop Mode button; F11 still works)
        if (_tv) menu.Items.Add(MenuEntry("", "Desktop Mode", "Window: Desktop Mode", () => { chose = true; Dispatcher.BeginInvoke(() => ExitTvMode($"Window menu ({how})"), DispatcherPriority.Loaded); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("", "Exit VN Library…", "Window: Exit VN Library", () => { chose = true; Dispatcher.BeginInvoke(() => ConfirmExit(anchor, origin, how), DispatcherPriority.Loaded); }));
        // WPF closes the menu before it raises the chosen item's Click: decide afterwards.
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(() => { if (!chose) RestoreMenuOrigin(origin, "Window menu closed"); }, DispatcherPriority.Background);
        menu.IsOpen = true;
        if (_tv || _pad.PadMode)
            Dispatcher.BeginInvoke(() => PadNavigator.FocusMenuItem(
                menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsEnabled && focusName is not null && System.Windows.Automation.AutomationProperties.GetName(m) == focusName)
                ?? menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsEnabled)), DispatcherPriority.Loaded); // v1.30 back from Settings: its own row
        Log.Info($"Window menu opened ({how}){(_tv ? " in TV Mode" : "")}; origin {PadNavigator.DescribeFocus(this)}");
        QueueTvHints();
    }

    /// <summary>A deliberate second step: Cancel has focus, so one stray A never closes VN Library.</summary>
    private void ConfirmExit(FrameworkElement anchor, FrameworkElement? origin, string how)
    {
        var menu = NewMenu(anchor.IsVisible ? anchor : WindowMenuAnchor);
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Exit VN Library?", Tag = "Closes the app. Your library is already saved." });
        bool exiting = false;
        var cancel = MenuEntry("", "Cancel", "Exit: Cancel", () => { });
        menu.Items.Add(cancel);
        menu.Items.Add(MenuEntry("", "Exit VN Library", "Exit: Exit VN Library", () =>
        {
            exiting = true;
            ExitConfirmed(how);
        }));
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (exiting) return;
            Log.Info("Window menu: exit cancelled");
            RestoreMenuOrigin(origin, "exit cancelled");
        }, DispatcherPriority.Background);
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(() => PadNavigator.FocusMenuItem(cancel), DispatcherPriority.Loaded); // Cancel first, also with the mouse
        Log.Info("Window menu: asking to confirm exit (Cancel focused)");
    }

    /// <summary>The confirmed exit (the Window menu's popup and v1.79 the Menu drawer's confirmation).</summary>
    private void ExitConfirmed(string how)
    {
        Log.Info($"Window menu: exit confirmed ({how})");
        Dispatcher.BeginInvoke(Close, DispatcherPriority.ApplicationIdle);
    }

    private void MinimizeFromMenu(string how)
    {
        Log.Info($"Window menu: minimized ({how}){(_tv ? " from TV Mode" : "")}");
        // After the menu has closed (its popup would otherwise come back with the window).
        Dispatcher.BeginInvoke(() => WindowState = WindowState.Minimized, DispatcherPriority.Background);
    }

    private void RestoreMenuOrigin(FrameworkElement? origin, string why)
    {
        if (OwnedWindows.OfType<Window>().Any(w => w.IsVisible) || NoteOverlay.Visibility == Visibility.Visible) return;
        if (origin is { IsVisible: true } && IsAncestorOf(origin)) PadNavigator.SetFocus(origin);
        else if (_tv) EnsureTvFocus();
        else FocusCover(null);
        Log.Info($"Window menu: focus back on {PadNavigator.DescribeFocus(this)} ({why})");
        QueueTvHints();
    }
}
