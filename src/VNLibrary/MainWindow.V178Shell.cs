using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Games;
using VNLibrary.Core.Models;
using VNLibrary.ViewModels;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.78 the shared TV shell of the redesigned pages (Muted layouts, both shelves):
/// <list type="bullet">
/// <item>Header: the active shelf's icon and name at the top right (VN Library / Game Shelf) instead of the two-button switcher at the
/// left and the phone, avatar, gear and power icons; the tabs and LB / RB are unchanged. The label (pointer) and ≡ (controller)
/// open the Menu drawer.</item>
/// <item>A right-side drawer (Refine on Discover, Menu everywhere): a dimmed page that does not move, a title, an optional line, rows
/// that either change a value (‹ value ›: Left / Right or A) or run an action (A), an optional bottom group, and its own A / B
/// footer. Input stays in the drawer while it is open; B closes it and focus goes back to where it was opened.</item>
/// <item>Menu: Profile (avatar), Library ‹ shelf ›, Add from phone, Settings, and Exit launcher at the bottom (the normal confirmed exit).
/// The current actions are reused (My Profile, the shelf switch, the phone inbox, TV Settings, Exit VN Library).</item>
/// <item>A page footer on Discover and Want to read: the hints for the bindings that apply there and the position on the right.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>The redesigned TV shell is on (TV Mode, Muted / muted TEST layouts).</summary>
    private bool V8On => _tv && MtLay;

    // ===================================================================================================================== glyphs

    /// <summary>A monochrome button prompt (the references' outlined circles; bumpers / triggers as outlined caps); keyboard: a keycap.</summary>
    private FrameworkElement V8Glyph(string pad, string key, double scale = 1, Brush? color = null)
    {
        if (!_tvPadPrompts) return KeyGlyph(key.Length > 0 ? key : pad, scale * 0.9);
        var line = color ?? new SolidColorBrush(Color.FromArgb(0xD9, 0xEE, 0xF1, 0xF6));
        if (pad is "LB" or "RB" or "LT" or "RT")
            return new Border
            {
                MinWidth = 44 * scale, Height = 34 * scale, CornerRadius = new CornerRadius(8 * scale), BorderThickness = new Thickness(1.6), BorderBrush = line, Padding = new Thickness(7 * scale, 0, 7 * scale, 1),
                Child = new TextBlock { Text = pad, FontSize = 15 * scale, FontWeight = FontWeights.SemiBold, Foreground = line, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
        var text = new TextBlock
        {
            Text = pad == "≡" ? "" : pad, FontSize = (pad == "≡" ? 15 : 18) * scale, FontWeight = FontWeights.SemiBold, Foreground = line,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1),
        };
        if (pad == "≡") text.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return new Border { Width = 36 * scale, Height = 36 * scale, CornerRadius = new CornerRadius(18 * scale), BorderThickness = new Thickness(1.6), BorderBrush = line, Child = text };
    }

    /// <summary>A clickable hint: the prompt and its label; a click does what the button does.</summary>
    private FrameworkElement V8Hint(string pad, string key, string text, Action run, double size = 22)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(V8Glyph(pad, key));
        var t = new TextBlock { Text = text, FontSize = size, Margin = new Thickness(12, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MtTextBrush");
        row.Children.Add(t);
        var b = new Border { Child = row, Margin = new Thickness(0, 0, 44, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        b.MouseLeftButtonDown += (_, e) => { e.Handled = true; Dispatcher.BeginInvoke(run, DispatcherPriority.Input); };
        AutomationProperties.SetName(b, $"{(_tvPadPrompts ? pad : key)}: {text}");
        return b;
    }

    // ===================================================================================================================== drawer

    internal sealed class V8Drawer
    {
        public required string Name { get; init; }
        public required Grid Root { get; init; }
        public required Border Panel { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Sub { get; init; }
        public required StackPanel Top { get; init; }
        public required StackPanel Bottom { get; init; }
        public required StackPanel Foot { get; init; }
        public readonly List<Button> Rows = new();
        public readonly Dictionary<Button, V8RowSpec> Specs = new();
        /// <summary>Where focus goes back when the drawer closes (B / ≡ / a click outside).</summary>
        public FrameworkElement? Opener { get; set; }
        /// <summary>Instead of the usual focus return (Refine: the selected suggestion, or the nearest valid one).</summary>
        public Action<string>? OnClosed { get; set; }
        /// <summary>The row focused last (a page update under the drawer gives focus back to it).</summary>
        public Button? LastRow { get; set; }
    }

    internal sealed class V8RowSpec
    {
        public required string Key { get; init; }
        public Func<string>? Value { get; init; }
        public Action<int>? Step { get; init; }
        public Action? Run { get; init; }
        public string ALabel { get; init; } = "Select";
        public TextBlock? ValueText { get; set; }
        public bool IsValue => Step is not null;
    }

    private readonly Dictionary<string, V8Drawer> _v8Drawers = new();
    private V8Drawer? _v8Open;
    private bool V8DrawerOpen => _v8Open is { Root.Visibility: Visibility.Visible };
    private static readonly Brush V8RowBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x23, 0x2C, 0x42)));
    private static readonly Brush V8PanelBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x1A, 0x22, 0x33)));
    private static readonly Brush V8Scrim = Frozen(new SolidColorBrush(Color.FromArgb(0xA6, 0x07, 0x0A, 0x12)));

    private V8Drawer V8BuildDrawer(string name, string title)
    {
        if (_v8Drawers.TryGetValue(name, out var have)) return have;
        var root = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(root, 3);
        Panel.SetZIndex(root, 175);
        AutomationProperties.SetName(root, $"{title} drawer");
        var scrim = new Border { Background = V8Scrim };
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; V8CloseDrawer("click outside"); };
        root.Children.Add(scrim);
        var panel = new Border { HorizontalAlignment = HorizontalAlignment.Right, Background = V8PanelBrush, Padding = new Thickness(64, 60, 64, 34), RenderTransform = new TranslateTransform() };
        panel.MouseLeftButtonDown += (_, e) => e.Handled = true; // clicks inside never reach the scrim
        var dock = new DockPanel { LastChildFill = true };
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 30) };
        var t = new TextBlock { Text = title, FontSize = 62, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, "MtTextBrush");
        var sub = new TextBlock { FontSize = 28, Margin = new Thickness(2, 8, 0, 0), Visibility = Visibility.Collapsed };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
        head.Children.Add(t); head.Children.Add(sub);
        DockPanel.SetDock(head, Dock.Top);
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 34, 0, 0) };
        DockPanel.SetDock(foot, Dock.Bottom);
        var bottom = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var top = new StackPanel();
        dock.Children.Add(head); dock.Children.Add(foot); dock.Children.Add(bottom); dock.Children.Add(top);
        panel.Child = dock;
        root.Children.Add(panel);
        TvScaled.Children.Add(root);
        var d = new V8Drawer { Name = name, Root = root, Panel = panel, Title = t, Sub = sub, Top = top, Bottom = bottom, Foot = foot };
        _v8Drawers[name] = d;
        if (LightChosen) V80StyleDrawer(d); // v1.80
        return d;
    }

    /// <summary>A drawer row: a value row (‹ value ›, Left / Right or A change it) when <paramref name="step"/> is given, else an action.</summary>
    private Button V8AddRow(V8Drawer d, bool bottom, string key, string? glyph, string label, Func<string>? value = null, Action<int>? step = null, Action? run = null,
        string aLabel = "Select", FrameworkElement? leading = null)
    {
        var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = "v8row", Margin = new Thickness(0, 0, 0, 18), Background = V8RowBrush };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement? lead = leading;
        if (lead is null && glyph is not null)
        {
            var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 24, Width = 30, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 22, 0) };
            ic.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
            lead = ic;
        }
        if (lead is not null) grid.Children.Add(lead);
        var lt = new TextBlock { Text = label, FontSize = 25, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        lt.SetResourceReference(TextBlock.ForegroundProperty, "MtTextBrush");
        Grid.SetColumn(lt, 1); grid.Children.Add(lt);
        var spec = new V8RowSpec { Key = key, Value = value, Step = step, Run = run, ALabel = step is not null ? "Change" : aLabel };
        if (step is not null)
        {
            var vp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            TextBlock Chev(string s, int dir)
            {
                var c = new TextBlock { Text = s, FontSize = 30, Padding = new Thickness(10, 0, 10, 4), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand };
                c.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
                c.MouseLeftButtonDown += (_, e) => { e.Handled = true; PadNavigator.SetFocus(b); V8Step(d, b, dir, "click"); };
                return c;
            }
            var vt = new TextBlock { FontSize = 25, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 1), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340 };
            vt.SetResourceReference(TextBlock.ForegroundProperty, "MtTextBrush");
            spec.ValueText = vt;
            vp.Children.Add(Chev("‹", -1)); vp.Children.Add(vt); vp.Children.Add(Chev("›", 1));
            Grid.SetColumn(vp, 2); grid.Children.Add(vp);
        }
        b.Content = grid;
        b.Click += (_, _) => V8Activate(d, b, "click");
        b.GotKeyboardFocus += (_, _) => { d.LastRow = b; V8DrawerFoot(d); };
        (bottom ? d.Bottom : d.Top).Children.Add(b);
        d.Rows.Add(b);
        d.Specs[b] = spec;
        if (LightChosen) b.Background = V80Fz(Hex(TvAppearance.Day.Page)); // v1.80
        V8RefreshRow(d, b);
        return b;
    }

    private void V8RefreshRow(V8Drawer d, Button b)
    {
        if (!d.Specs.TryGetValue(b, out var s)) return;
        string label = (b.Content as Grid)?.Children.OfType<TextBlock>().FirstOrDefault(x => Grid.GetColumn(x) == 1)?.Text ?? s.Key;
        if (s.ValueText is { } vt && s.Value is { } v) vt.Text = v();
        AutomationProperties.SetName(b, s.IsValue ? $"{label}: {s.ValueText?.Text}. Left and Right change it" : label);
    }

    private void V8RefreshRows(V8Drawer d) { foreach (var b in d.Rows) V8RefreshRow(d, b); V8DrawerFoot(d); }

    private void V8Step(V8Drawer d, Button b, int dir, string how)
    {
        if (!d.Specs.TryGetValue(b, out var s) || s.Step is null || !b.IsEnabled) return;
        s.Step(dir);
        if (_v8Open == d) { V8RefreshRows(d); Cue(UiCue.Navigate, $"{d.Name} {s.Key}"); }
        Log.Info($"v1.78 {d.Name}: {s.Key} {(dir > 0 ? "→" : "←")} {s.ValueText?.Text} ({how})");
    }

    private void V8Activate(V8Drawer d, Button b, string how)
    {
        if (!d.Specs.TryGetValue(b, out var s) || !b.IsEnabled) return;
        if (s.IsValue) { V8Step(d, b, 1, how); return; }
        Log.Info($"v1.78 {d.Name}: {s.Key} ({how})");
        Cue(UiCue.Confirm, $"{d.Name} {s.Key}");
        s.Run?.Invoke();
        if (_v8Open == d) V8RefreshRows(d);
    }

    private void V8DrawerFoot(V8Drawer d)
    {
        d.Foot.Children.Clear();
        var f = PadNavigator.FocusOf(this) as Button;
        string a = f is not null && d.Specs.TryGetValue(f, out var s) ? s.ALabel : "Select";
        d.Foot.Children.Add(V8Hint("A", "Enter", a, () => { if (PadNavigator.FocusOf(this) is Button fb && d.Specs.ContainsKey(fb)) V8Activate(d, fb, "footer"); }, 23));
        d.Foot.Children.Add(V8Hint("B", "Esc", d.Name == "Exit" ? "Back" : "Close", () => V8CloseDrawer("footer"), 23)); // v1.79 the exit confirmation goes back to the Menu
    }

    private void V8ShowDrawer(V8Drawer d, FrameworkElement? opener, Button? focus, string how, bool animate = true)
    {
        if (_v8Open is { } other && other != d) V8CloseDrawer("another drawer", restore: false);
        d.Opener = opener;
        double w = Math.Max(600, Math.Round((TvScaled.ActualWidth > 0 ? TvScaled.ActualWidth : 1920) * 0.375));
        d.Panel.Width = w;
        d.Root.Visibility = Visibility.Visible;
        _v8Open = d;
        V8RefreshRows(d);
        if (Animate && animate) // v1.79 not when one drawer replaces another in place (Menu ↔ its exit confirmation)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ((TranslateTransform)d.Panel.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(56, 0, Ms(170)) { EasingFunction = ease });
            d.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(140)));
        }
        else { ((TranslateTransform)d.Panel.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null); d.Root.BeginAnimation(OpacityProperty, null); d.Root.Opacity = 1; }
        var first = focus ?? d.Rows.FirstOrDefault(r => r.IsVisible && r.IsEnabled);
        if (first is not null) PadNavigator.SetFocus(first);
        Dispatcher.BeginInvoke(() =>
        {
            if (_v8Open != d) return;
            if (PadNavigator.FocusOf(this) is not Button fb || !d.Rows.Contains(fb)) { if (first is not null) PadNavigator.SetFocus(first); }
            V8DrawerFoot(d);
        }, DispatcherPriority.Loaded);
        if (animate) Cue(UiCue.Confirm, $"{d.Name} opened");
        Log.Info($"v1.78 {d.Name} drawer opened ({how}); opener {(opener is null ? "none" : AutomationProperties.GetName(opener))}; width {w:0}");
        QueueTvHints();
    }

    /// <summary>Closes the open drawer; focus goes back to its opener (or its own rule) unless <paramref name="restore"/> is false.</summary>
    private void V8CloseDrawer(string how, bool restore = true)
    {
        if (_v8Open is not { } d) return;
        _v8Open = null;
        d.Root.BeginAnimation(OpacityProperty, null);
        d.Root.Visibility = Visibility.Collapsed;
        Log.Info($"v1.78 {d.Name} drawer closed ({how}){(restore ? "" : " (focus handled by the action)")}");
        if (restore)
        {
            if (d.OnClosed is { } oc) oc(how);
            else if (d.Opener is { IsVisible: true } o && IsAncestorOf(o)) { PadNavigator.SetFocus(o); OnTvFocus(o); }
            else EnsureTvFocus();
            Log.Info($"v1.78 {d.Name}: focus back on {PadNavigator.DescribeFocus(this)}");
            Cue(UiCue.Back, $"{d.Name} closed");
        }
        QueueTvHints();
    }

    /// <summary>The controller while a drawer is open: nothing reaches the page under it.</summary>
    private bool V8DrawerPad(NavCommand cmd)
    {
        if (!V8DrawerOpen) return false;
        var d = _v8Open!;
        var rows = d.Rows.Where(r => r.IsVisible && r.IsEnabled).ToList();
        var f = PadNavigator.FocusOf(this) as Button;
        int i = f is null ? -1 : rows.IndexOf(f);
        if (i < 0 && cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Accept)
        {
            if (rows.Count > 0) PadNavigator.SetFocus(rows[0]);
            V8DrawerFoot(d);
            return true;
        }
        switch (cmd.Plain())
        {
            case NavCommand.Up when i > 0: PadNavigator.SetFocus(rows[i - 1]); Cue(UiCue.Navigate, d.Name); break;
            case NavCommand.Down when i < rows.Count - 1: PadNavigator.SetFocus(rows[i + 1]); Cue(UiCue.Navigate, d.Name); break;
            case NavCommand.Left or NavCommand.Right when f is not null && d.Specs.TryGetValue(f, out var s) && s.IsValue: V8Step(d, f, cmd.Plain() == NavCommand.Right ? 1 : -1, cmd.ToString()); break;
            case NavCommand.Accept when f is not null: V8Activate(d, f, "A"); break;
            case NavCommand.Back: V8CloseDrawer("B"); break;
            case NavCommand.Window when d.Name is "Menu" or "Exit": V8CloseDrawer("≡"); break;
            case NavCommand.Details when d.Name == "Refine": V8CloseDrawer("Y"); break;
        }
        if (_v8Open == d) V8DrawerFoot(d);
        return true;
    }

    /// <summary>The keyboard while a drawer is open: Esc closes, arrows move / change, Enter or Space activates (nothing reaches the page).</summary>
    private bool V8DrawerKey(KeyEventArgs e)
    {
        if (!V8DrawerOpen || OskOpen || TvSheetOpen) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        NavCommand? nav = key switch
        {
            Key.Escape or Key.Back => NavCommand.Back, Key.Up => NavCommand.Up, Key.Down => NavCommand.Down, Key.Left => NavCommand.Left, Key.Right => NavCommand.Right,
            Key.Enter or Key.Space => NavCommand.Accept, Key.I when _v8Open!.Name == "Refine" => NavCommand.Details, Key.Tab => null,
            _ => null,
        };
        if (nav is not { } n) { if (key is Key.Tab or Key.PageUp or Key.PageDown) e.Handled = true; return e.Handled; }
        e.Handled = true;
        V8DrawerPad(n);
        return true;
    }

    // ===================================================================================================================== header

    private Button? _v8ShelfBtn;
    private TextBlock? _v8ShelfIcon, _v8ShelfName;
    private bool _v8HeaderApplied;
    private readonly Dictionary<UIElement, Visibility> _v8HeaderSaved = new();

    private UIElement[] V8HeaderHidden => [TvShelfSwitch, TvBrandRule, TvProfileButton, TvSettingsButton, TvWindowButton, TvPhoneSyncButton];

    private void V8EnsureShelfButton()
    {
        if (_v8ShelfBtn is not null) return;
        _v8ShelfIcon = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 24, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        _v8ShelfName = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        _v8ShelfBtn = new Button
        {
            Style = (Style)FindResource("TvTabMuted"), Tag = "v8shelf", Height = 56, FontSize = 22, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(6, 0, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _v8ShelfIcon, _v8ShelfName } }, Visibility = Visibility.Collapsed,
        };
        _v8ShelfBtn.Click += (_, _) => OpenLauncherMenu(_v8ShelfBtn, InputManager.Current.MostRecentInputDevice is MouseDevice ? "shelf label click" : "shelf label A");
        TvHeaderRight.Children.Add(_v8ShelfBtn);
    }

    /// <summary>The end of every Muted header pass (SyncMutedHeader) and of shelf changes: the shelf label instead of the old controls.</summary>
    private void V8SyncHeader(string? page, bool covered)
    {
        bool on = V8On && page is not null;
        if (on)
        {
            V8EnsureShelfButton();
            if (!_v8HeaderApplied)
            {
                _v8HeaderApplied = true;
                _v8HeaderSaved.Clear();
                foreach (var e in V8HeaderHidden) _v8HeaderSaved[e] = e.Visibility;
                Log.Info("v1.78 header: shelf label at the right (the switcher, phone, avatar, gear and power icons are in the Menu drawer)");
            }
            if (PadNavigator.FocusOf(this) is UIElement fo && V8HeaderHidden.Contains(fo)) { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); }
            bool changed = false;
            foreach (var e in V8HeaderHidden) if (e.Visibility != Visibility.Collapsed) { e.Visibility = Visibility.Collapsed; changed = true; }
            bool g = GamesActive;
            _v8ShelfIcon!.Text = g ? "" : "";
            _v8ShelfName!.Text = ShelfNames.Name(_shelf);
            AutomationProperties.SetName(_v8ShelfBtn!, $"{ShelfNames.Name(_shelf)}: open the Menu");
            var v = covered ? Visibility.Collapsed : Visibility.Visible;
            if (_v8ShelfBtn!.Visibility != v) { _v8ShelfBtn.Visibility = v; changed = true; }
            if (changed) { _tvHeaderRoom = -1; FitTvHeader(); }
            return;
        }
        if (_v8ShelfBtn is not null && _v8ShelfBtn.Visibility != Visibility.Collapsed) _v8ShelfBtn.Visibility = Visibility.Collapsed;
        if (!_v8HeaderApplied) return;
        _v8HeaderApplied = false;
        foreach (var (e, vis) in _v8HeaderSaved) e.Visibility = vis;
        TvPhoneSyncButton.Visibility = Visibility.Visible; SyncWantPhoneEntry();
        _tvHeaderRoom = -1; FitTvHeader();
        Log.Info("v1.78 header: regular controls back");
    }

    // ===================================================================================================================== Menu

    /// <summary>≡ opens the Menu drawer on the main pages (anything covering them keeps its own ≡: the Window menu, an editor's action).</summary>
    private bool V8MenuWanted => V8On && !TvPageCovered && !OskOpen && !TvWelcomeOpen && NoteOverlay.Visibility != Visibility.Visible && !MinChrome;

    private Button? _v8MenuLibrary;

    private void OpenLauncherMenu(FrameworkElement? opener, string how)
    {
        if (V8DrawerOpen && _v8Open!.Name == "Menu") { V8CloseDrawer(how); return; }
        opener ??= PadNavigator.FocusOf(this) as FrameworkElement;
        if (opener is not null && (!IsAncestorOf(opener) || _v8Open?.Root.IsAncestorOf(opener) == true)) opener = null;
        var d = V8BuildDrawer("Menu", "Menu");
        if (d.Rows.Count == 0)
        {
            V8AddRow(d, false, "profile", null, "Profile", run: () => V8MenuRun(d, "profile", o => OpenProfile(o, "Menu › Profile")), aLabel: "Open", leading: V8Avatar());
            _v8MenuLibrary = V8AddRow(d, false, "library", "", "Library", value: () => ShelfNames.Name(_shelf), step: dir => V8MenuShelf(d, dir));
            V80AddThemeRow(d); // v1.80 Theme ‹ Dark | Light ›
            V8AddRow(d, false, "phone", "", "Add from phone", run: () => V8MenuRun(d, "phone", V8MenuPhone), aLabel: "Open");
            V8AddRow(d, false, "settings", "", "Settings", run: () => V8MenuRun(d, "settings", o => OpenTvSettings(o, "Menu › Settings")), aLabel: "Open");
            V8AddRow(d, true, "exit", "", "Exit launcher", run: () => V9MenuExitConfirm(d), aLabel: "Exit"); // v1.79 the confirmation in this drawer (1.78: the old floating popup)
        }
        // the avatar follows My Profile
        if (d.Rows.FirstOrDefault(r => d.Specs[r].Key == "profile")?.Content is Grid pg && pg.Children.Count > 0 && pg.Children[0] is FrameworkElement oldLead)
        { pg.Children.Remove(oldLead); pg.Children.Insert(0, V8Avatar()); }
        if (_v8MenuLibrary?.Content is Grid lg && lg.Children.OfType<TextBlock>().FirstOrDefault(x => Grid.GetColumn(x) == 0) is { } li) li.Text = GamesActive ? "" : "";
        V8ShowDrawer(d, opener, null, how);
    }

    private FrameworkElement V8Avatar()
    {
        var g = new Grid { Width = 58, Height = 58, Margin = new Thickness(-8, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
        if (TvAvatarImage.Fill is Brush img && TvAvatarImage.Visibility == Visibility.Visible)
            g.Children.Add(new Ellipse { Fill = img, Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1.5 });
        else
        {
            var e = new Ellipse(); e.SetResourceReference(Shape.FillProperty, "AccentBrush");
            g.Children.Add(e);
            var t = new TextBlock { Text = TvAvatarInitial.Text, FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            g.Children.Add(t);
        }
        return g;
    }

    /// <summary>An action row: the drawer closes (no focus return), then the action runs with the opener as its return point.</summary>
    private void V8MenuRun(V8Drawer d, string what, Action<FrameworkElement?> run)
    {
        var o = d.Opener is { IsVisible: true } op ? op : null;
        V8CloseDrawer($"Menu › {what}", restore: false);
        if (o is not null) { PadNavigator.SetFocus(o); }
        Dispatcher.BeginInvoke(() => run(o), DispatcherPriority.Loaded);
    }

    /// <summary>Library ‹ shelf ›: the other shelf is shown under the drawer (its page and focus as it was left); the drawer stays open on
    /// this row, and closing it goes to that shelf's page.</summary>
    private void V8MenuShelf(V8Drawer d, int dir)
    {
        var to = GamesActive ? Shelf.Vn : Shelf.Games;
        d.Opener = null;
        SwitchShelf(to, $"Menu › Library {(dir > 0 ? "›" : "‹")}");
        // SwitchShelf puts focus on the new shelf's page after layout: that is where the drawer returns; the drawer keeps focus now
        Dispatcher.BeginInvoke(() =>
        {
            if (_v8Open != d) return;
            if (PadNavigator.FocusOf(this) is FrameworkElement now && !d.Root.IsAncestorOf(now) && now.IsVisible) d.Opener = now;
            if (_v8MenuLibrary is not null) PadNavigator.SetFocus(_v8MenuLibrary);
            V8RefreshRows(d);
            if (_v8MenuLibrary?.Content is Grid lg && lg.Children.OfType<TextBlock>().FirstOrDefault(x => Grid.GetColumn(x) == 0) is { } li) li.Text = GamesActive ? "" : "";
            Log.Info($"v1.78 Menu: shelf now {ShelfNames.Name(_shelf)}; closing returns to {(d.Opener is null ? "the page's default" : AutomationProperties.GetName(d.Opener))}");
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>Add from phone: VN Library's inbox sheet (Sync now inside) or Game Shelf's sync; not connected: TV Settings › Add from phone.</summary>
    private void V8MenuPhone(FrameworkElement? o)
    {
        if (!PhoneInbox.Connected) { OpenTvSettingsAt("phone", null, o ?? TvTabButton(CurrentTvTab), "Menu › Add from phone (not connected)", () => { if (o is { IsVisible: true }) PadNavigator.SetFocus(o); else EnsureTvFocus(); QueueTvHints(); }); return; }
        if (GamesActive) { _ = GameShelfSyncNowAsync("Menu › Add from phone"); return; }
        OpenPhoneSheet(focusKey: null, anchor: o);
    }

    /// <summary>Exit launcher: the normal exit flow (Cancel / Exit VN Library, Cancel first); Cancel returns to where the Menu was opened.</summary>
    private void V8MenuExit(V8Drawer d)
    {
        var o = d.Opener is { IsVisible: true } op ? op : null;
        V8CloseDrawer("Menu › Exit launcher", restore: false);
        if (o is not null) PadNavigator.SetFocus(o);
        var anchor = _v8ShelfBtn is { IsVisible: true } sb ? sb : o ?? (FrameworkElement)TvTabButton(CurrentTvTab);
        Dispatcher.BeginInvoke(() => ConfirmExit(anchor, o, "Menu › Exit launcher"), DispatcherPriority.Loaded);
    }

    // ===================================================================================================================== page footer

    private Grid? _v8Foot;
    private StackPanel? _v8FootHints;
    private TextBlock? _v8FootCount;
    private string _v8FootSaid = "";

    /// <summary>The redesigned page under the footer, or null.</summary>
    private string? V8FootPage()
    {
        if (!V8On || TvPageCovered || V8DrawerOpen || MinChrome) return null;
        if (DiscoverOpen && TvDiscoverPage.IsVisible && V8DiscoverResults) return "Discover";
        if (!GsPageShown && !DiscoverOpen && !TvCollectionsOpen && _tvPage == LibraryPage.WantToRead && TvWantPage.IsVisible && V8WantOn) return "Want";
        return null;
    }

    /// <summary>The end of every hints pass: the page footer replaces the general hints bar on Discover and Want to read.</summary>
    private void V8SyncFoot()
    {
        string? page = _tv ? V8FootPage() : null;
        if (page is null) { if (_v8Foot is { Visibility: Visibility.Visible }) _v8Foot.Visibility = Visibility.Collapsed; return; }
        if (_v8Foot is null)
        {
            _v8Foot = new Grid { Height = 58, Margin = new Thickness(92, 6, 92, 30), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(_v8Foot, 2);
            Panel.SetZIndex(_v8Foot, 161);
            AutomationProperties.SetName(_v8Foot, "Page hints");
            _v8FootHints = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _v8FootCount = new TextBlock { FontSize = 26, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _v8FootCount.SetResourceReference(TextBlock.ForegroundProperty, "MtTextBrush");
            AutomationProperties.SetName(_v8FootCount, "Position");
            _v8Foot.Children.Add(_v8FootHints); _v8Foot.Children.Add(_v8FootCount);
            TvScaled.Children.Add(_v8Foot);
        }
        TvFooter.Visibility = Visibility.Hidden; // its row keeps its height (nothing moves)
        _v8Foot.Visibility = Visibility.Visible;
        var hints = page == "Discover" ? V8DiscoverHints() : V8WantHints();
        _v8FootHints!.Children.Clear();
        foreach (var h in hints)
        {
            if (!_tvPadPrompts && h.Key.Length == 0) continue; // no keyboard key for it
            _v8FootHints.Children.Add(V8Hint(h.Pad, h.Key, h.Text, h.Run));
        }
        _v8FootCount!.Text = page == "Discover" ? V8DiscoverCountText() : V8WantCountText();
        string said = $"{page}: {string.Join("; ", hints.Select(h => $"{(_tvPadPrompts ? h.Pad : h.Key)}: {h.Text}"))} | {_v8FootCount.Text}";
        AutomationProperties.SetHelpText(_v8Foot, said);
        if (said != _v8FootSaid) { _v8FootSaid = said; Log.Info($"v1.78 footer: {said}"); }
    }

    private void V8MenuHint(List<(string Pad, string Key, string Text, Action Run)> h) => h.Add(("≡", "", "Menu", () => OpenLauncherMenu(null, "footer")));
}
