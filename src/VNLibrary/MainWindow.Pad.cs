using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Launch;
using VNLibrary.Core.Models;
using VNLibrary.Core.Steam;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.14 controller navigation in the main window and the return from a game: where focus goes for each controller command,
/// keeping focus on the same game when the shelf re-sorts, and restoring the page, scroll position, selection and focus after
/// a launch fails or a game closes.
/// </summary>
public partial class MainWindow : IPadHost
{
    private PadNavigator _pad = null!;
    /// <summary>The cover that last had keyboard focus, and whether focus should stay on covers (not moved to another control).</summary>
    private Guid? _focusedCoverId;
    private bool _coverFocusWanted;

    /// <summary>Verification hook (VNLIBRARY_DEBUG_WINDOW only): WM_APP+0x54 with wParam = <see cref="NavCommand"/> acts like a controller press.</summary>
    private const int WM_APP_DEBUG_NAV = 0x8000 + 0x54;

    private void InitPad()
    {
        _pad = new PadNavigator(this, this);
        _pad.PadModeChanged += () => Application.Current.Resources["MenuFocusRing"] = _pad.PadMode ? Brushes.White : Brushes.Transparent;
        Loaded += (_, _) => _pad.Enabled = S.Settings.ControllerNavigation;
        Library.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is ListBoxItem { DataContext: EntryViewModel vm }) { _focusedCoverId = vm.Id; _coverFocusWanted = true; }
        };
        Library.LostKeyboardFocus += (_, e) =>
        {
            // Focus moved to another control in this window: stop following covers. Focus lost because a cover was
            // re-created (sort, filter), or moved into a menu or dialog, keeps it.
            if (e.NewFocus is Visual v && !ReferenceEquals(v, this) && IsAncestorOf(v) && !Library.IsAncestorOf(v) && !ReferenceEquals(v, Library))
                _coverFocusWanted = false;
        };
        ((System.Collections.Specialized.INotifyCollectionChanged)Library.Items).CollectionChanged += (_, _) => QueueRefocusCover();
        // v1.15 Continue rows: remember which game's button has focus, and keep it there when a launch reorders the list.
        RecentList.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is FrameworkElement { DataContext: EntryViewModel vm, Tag: string part }) _recentFocus = (vm.Id, part);
        };
        RecentList.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is Visual v && !ReferenceEquals(v, this) && IsAncestorOf(v) && !RecentList.IsAncestorOf(v)) _recentFocus = null;
        };
        _vm.RecentChanging += () => _recentRefocus = RecentList.IsKeyboardFocusWithin || (_recentFocus is not null && PadNavigator.FocusOf(this) is null or Window) ? _recentFocus : null;
        _vm.RecentChanged += () =>
        {
            if (_recentRefocus is not { } want) return;
            _recentRefocus = null;
            Dispatcher.BeginInvoke(() =>
            {
                if (NoteOverlay.Visibility == Visibility.Visible || OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return;
                var vm = _vm.Recent.FirstOrDefault(x => x.Id == want.Id);
                if (FocusRecent(vm ?? _vm.Recent.FirstOrDefault(), vm is null ? "play" : want.Part))
                    Log.Info($"Continue: focus kept on {(vm is null ? "the first row" : $"'{vm}'")} after the list changed");
            }, DispatcherPriority.Loaded);
        };
        if (DebugHooks)
            SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(DebugNavHook);
    }

    /// <summary>Verification hook (VNLIBRARY_DEBUG_WINDOW only): WM_APP+0x55 with wParam = signed wheel delta scrolls the page like the wheel.</summary>
    private const int WM_APP_DEBUG_WHEEL = 0x8000 + 0x55, WM_COPYDATA = 0x004A;
    private struct CopyData { public nint dwData; public int cbData; public nint lpData; }

    private IntPtr DebugNavHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_DEBUG_WHEEL)
        {
            handled = true;
            int delta = (int)(long)wParam;
            Dispatcher.BeginInvoke(() => _smooth.Wheel(delta), DispatcherPriority.Input);
            return IntPtr.Zero;
        }
        if (msg == WM_COPYDATA && System.Runtime.InteropServices.Marshal.PtrToStructure<CopyData>(lParam) is { dwData: 2 } shot)
        {
            // v1.19 verification hook: render the window (and open popups) offscreen to the given PNG path.
            string path = System.Runtime.InteropServices.Marshal.PtrToStringUni(shot.lpData, shot.cbData / 2);
            Dispatcher.BeginInvoke(() => DebugCapture.Capture(this, path), DispatcherPriority.ApplicationIdle);
            handled = true;
            return 1;
        }
        if (msg == WM_COPYDATA && System.Runtime.InteropServices.Marshal.PtrToStructure<CopyData>(lParam) is { dwData: 3 } seq)
        {
            // v1.25 verification hook: "path|count|intervalMs|navCommand" = optionally press a command, then capture count frames
            // (path-00.png …) every intervalMs, to see a transition while it plays (the normal capture waits for idle).
            var parts = System.Runtime.InteropServices.Marshal.PtrToStringUni(seq.lpData, seq.cbData / 2).Split('|');
            string basePath = parts[0];
            int count = parts.Length > 1 && int.TryParse(parts[1], out var c) ? Math.Clamp(c, 1, 30) : 6;
            int every = parts.Length > 2 && int.TryParse(parts[2], out var ms) ? Math.Clamp(ms, 16, 1000) : 50;
            NavCommand? press = parts.Length > 3 && Enum.TryParse<NavCommand>(parts[3], out var nc) ? nc : null;
            int i = 0;
            var t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(every) };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var frames = new List<(long Ms, System.Windows.Media.Imaging.RenderTargetBitmap Bmp)>();
            var root = (FrameworkElement)Content;
            t.Tick += (_, _) =>
            {
                // Half size, kept in memory; encoded after the last frame so the capture barely disturbs the animation.
                root.UpdateLayout(); // v1.26: what the next real frame shows (children added this tick are laid out)
                int w = (int)(root.ActualWidth / 2), h = (int)(root.ActualHeight / 2);
                var dv = new System.Windows.Media.DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(0, 0, w, h));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(dv);
                frames.Add((sw.ElapsedMilliseconds, bmp));
                if (++i < count) return;
                t.Stop();
                for (int k = 0; k < frames.Count; k++)
                {
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frames[k].Bmp));
                    using var fs = System.IO.File.Create(basePath.Replace(".png", $"-{k:00}.png"));
                    enc.Save(fs);
                    Log.Info($"Debug: frame {k} at {frames[k].Ms} ms");
                }
            };
            if (press is { } cmd0) _pad.Handle(cmd0, "debug");
            sw.Restart();
            t.Start();
            handled = true;
            return 1;
        }
        if (msg == WM_COPYDATA && System.Runtime.InteropServices.Marshal.PtrToStructure<CopyData>(lParam) is { dwData: 4 } byName)
        {
            // v1.26 verification hook: "focus:Name" focuses, "click:Name" clicks the first visible control whose automation name
            // (or x:Name) is Name, in the main window (stable targets instead of long D-pad walks).
            var text = System.Runtime.InteropServices.Marshal.PtrToStringUni(byName.lpData, byName.cbData / 2);
            Dispatcher.BeginInvoke(() => DebugByName(text), DispatcherPriority.Input);
            handled = true;
            return 1;
        }
        if (msg == WM_COPYDATA && System.Runtime.InteropServices.Marshal.PtrToStructure<CopyData>(lParam) is { dwData: 1 } search)
        {
            // v1.17 verification hook: the search text (Desktop and TV share it), as if typed.
            string q = search.cbData > 0 ? System.Runtime.InteropServices.Marshal.PtrToStringUni(search.lpData, search.cbData / 2) : "";
            if (TvRefineOpen) { TvRefSearch.Text = q; Log.Info($"Debug: Refine tag search set to '{q}'"); } // v1.31
            else if (TvVsOpen) { TvVsBox.Text = q; TvVsBox.CaretIndex = q.Length; Log.Info($"Debug: Search VNDB text set to '{q}'"); } // v1.40
            else if (_tv && _tvPage == LibraryPage.WantToRead) { TvWantSearchBox.Text = q; TvWantSearchBox.CaretIndex = q.Length; Log.Info($"Debug: Search saved text set to '{q}'"); } // v1.40
            else { _vm.SearchText = q; Log.Info($"Debug: search set to '{q}'"); }
            handled = true;
            return 1;
        }
        if (msg == WM_COPYDATA && NoteOverlay.Visibility == Visibility.Visible)
        {
            // v1.16 verification hook: text for the open note editor (typing would need the window in front).
            var cds = System.Runtime.InteropServices.Marshal.PtrToStructure<CopyData>(lParam);
            string text = cds.cbData > 0 ? System.Runtime.InteropServices.Marshal.PtrToStringUni(cds.lpData, cds.cbData / 2) : "";
            NoteBox.Text = text;
            Log.Info($"Debug: note editor text set ({text.Length} characters)");
            handled = true;
            return 1;
        }
        if (msg != WM_APP_DEBUG_NAV) return IntPtr.Zero;
        handled = true;
        var cmd = (NavCommand)(int)wParam;
        Dispatcher.BeginInvoke(() => _pad.Handle(cmd, "debug"), DispatcherPriority.Input);
        return IntPtr.Zero;
    }

    /// <summary>v1.54 verification: the visible element with this x:Name or code-set Name (the Game menu's controls).</summary>
    private FrameworkElement? DebugFindNamed(string name)
    {
        FrameworkElement? found = null;
        void Walk(DependencyObject d)
        {
            if (found is not null) return;
            if (d is FrameworkElement fe && fe.IsVisible && fe.Name == name) { found = fe; return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(this);
        return found;
    }

    /// <summary>v1.50 verification: the visible element whose Tag is <paramref name="tag"/> (the rect hook's fallback).</summary>
    private FrameworkElement? DebugFindTag(string tag)
    {
        FrameworkElement? found = null;
        void Walk(DependencyObject d)
        {
            if (found is not null) return;
            if (d is FrameworkElement fe && fe.IsVisible && fe.Tag is string t && t == tag) { found = fe; return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(this);
        return found;
    }

    /// <summary>v1.67 verification: every visible window of the app except this one, the newest first (a dialog opened from a dialog too).</summary>
    private IEnumerable<Window> DebugDialogs() => Application.Current.Windows.OfType<Window>().Where(w => !ReferenceEquals(w, this) && w.IsVisible).Reverse().ToList();

    /// <summary>v1.45 verification: sets the text of a TextBox found by x:Name or automation name (owned dialogs first).</summary>
    private void DebugSetText(string name, string value)
    {
        if (OskOpen && _oskTarget is TextBox ot && System.Windows.Automation.AutomationProperties.GetName(ot) == name) // v1.51 the on-screen keyboard's field
        { ot.Text = value; UpdateOskText(); Log.Info($"Debug settext (keyboard): '{name}' = '{value}'"); return; }
        TextBox? found = null;
        void Walk(DependencyObject d)
        {
            if (found is not null) return;
            if (d is TextBox tb && (tb.Name == name || System.Windows.Automation.AutomationProperties.GetName(tb) == name)) { found = tb; return; }
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
        foreach (var w in DebugDialogs()) Walk(w); // v1.67 nested dialogs too (the VNDB picker opened from Add / Edit)
        Walk(this);
        if (found is null) { Log.Warn($"Debug settext: '{name}' not found"); return; }
        found.Text = value;
        Log.Info($"Debug settext: '{name}' = '{value}'");
    }

    private void DebugByName(string text)
    {
        int colon = text.IndexOf(':');
        if (colon < 0) return;
        string verb = text[..colon], name = text[(colon + 1)..];
        if (DebugV174(verb, name)) return; // v1.74
        if (DebugV182(verb, name)) return; // v1.82
        if (DebugV1821(verb, name)) return; // v1.82.1
        if (DebugV183(verb, name)) return; // v1.83
        if (DebugV1831(verb, name)) return; // v1.83.1
        if (DebugV176(verb, name)) return; // v1.76
        if (verb == "refbounds") { LogRefBounds(); return; } // v1.38
        if (verb == "padhold") { _pad.SimulateHold(name); return; }
        if (verb == "carlag") { CarouselLag.Report(name); return; } // v1.53
        if (verb == "xf" && FindName(name) is FrameworkElement xe) // v1.53 verification: transforms and offsets of an element and its ancestors
        {
            var parts = new List<string>();
            for (DependencyObject? d = xe; d is not null && !ReferenceEquals(d, TvRoot); d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is FrameworkElement fe && (fe.RenderTransform is { } rt && !rt.Value.IsIdentity || fe.Opacity < 1 || fe.Name.Length > 0))
                    parts.Add($"{(fe.Name.Length > 0 ? fe.Name : fe.GetType().Name)}[rt {fe.RenderTransform?.Value.OffsetX:0},{fe.RenderTransform?.Value.OffsetY:0} o{fe.Opacity:0.00} at {fe.TranslatePoint(new Point(), TvRoot).Y:0}]");
            Log.Info($"Debug xf ({name}): {string.Join(" < ", parts)}");
            return;
        } // v1.53 latency: a held direction through the real input path
        if (verb == "friends") { if (!ProfileOpen) OpenProfile(null, "debug", "friends"); OpenFriendsTab("debug"); return; } // v1.60.1 verification: My Profile › Friends
        if (verb == "overlay") { ToggleOverlay("debug"); return; } // the in-game overlay (same checks as the shortcuts)
        if (verb == "overlayshot" && _overlay is { } osh) { DebugCapture.Capture(osh, name); return; } // v1.60.1 verification: the overlay's own render
        if (verb == "ctlpage" && _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } cv) { OpenTvController(cv, null); return; } // v1.60.1 verification
        if (verb == "ctlinfo" && _tvCtl is { } ci) { Log.Info($"Debug controller page: {ci.DescribeView(PadNavigator.FocusOf(this) as FrameworkElement)}"); return; }
        if (verb == "friendsink") { Log.Info($"Debug friends ink: {FriendsInk()}"); return; }
        if (verb == "overlaylayout") { Log.Info($"Debug overlay layout: {(_overlay is { } ol ? ol.DescribeLayout() : "closed")}"); return; } // v1.60.2 area / dim / card / place
        if (verb == "overlaydrag" && _overlay is { } odr) { var n = name.Split(','); Log.Info($"Debug overlay drag: {(n.Length >= 4 ? odr.DebugDrag(int.Parse(n[0]), int.Parse(n[1]), int.Parse(n[2]), int.Parse(n[3])) : "needs x,y,dx,dy")}"); return; } // v1.60.2
        if (verb == "overlayclick" && _overlay is { } ocl) { var n = name.Split(','); Log.Info($"Debug overlay click: {(n.Length >= 2 ? ocl.DebugClick(int.Parse(n[0]), int.Parse(n[1])) : "needs x,y")}"); return; } // v1.60.2
        if (verb == "overlayfocus") { Log.Info($"Debug overlay focus: {(_overlay is { } of ? of.DescribeFocusBounds() : "closed")}"); return; } // v1.60.2 is the whole ring inside the viewport
        if (verb == "layers") { Log.Info($"Debug layers: {DebugLayers()}"); return; } // v1.64 verification: which in-app layers are up, in z-order
        if (verb == "wedit") { Log.Info($"Debug wallpaper editor: {DescribeWallEdit()}"); return; } // v1.71 verification: Edit current wallpaper
        if (verb == "galinfo") { Log.Info($"Debug gallery: {DescribeGalleryPixels()}"); return; } // v1.71 verification: loaded pixel sizes
        if (verb == "wallitems") { Log.Info($"Debug wallitems ({name}): {DescribeWallItems()}"); return; } // v1.73 verification: the strip's items in order
        if (verb == "colinfo") { Log.Info($"Debug colinfo ({name}): {DescribeColPage()}"); return; } // v1.73 verification: My Collections
        if (verb == "wallstyle") { Log.Info($"Debug wallstyle ({name}): {DescribeWallStyle()}"); return; } // v1.73 verification: carousel scale / opacity / veil
        if (verb == "wantinfo") { Log.Info($"Debug wantinfo ({name}): {DescribeWantPage()}"); return; } // v1.72 verification: Want to read layout
        if (verb == "wantpanel") { Log.Info($"Debug wantpanel ({name}): {DescribeWantPanel()}"); return; } // v1.72 verification: the title panel
        if (verb == "ringfit") { Log.Info($"Debug ringfit ({name}): {DescribeRingFit(name.Contains("in=") ? name[(name.IndexOf("in=") + 3)..] : null)}"); return; } // v1.72 verification: the focus outline against every clip
        if (verb == "dactions") { LogDetailsActionsFit(); return; } // v1.71 verification: the Details action row against the page
        if (verb == "ddinfo") { Log.Info($"Debug dd: {DebugDdInfo()}"); return; } // v1.64 verification: Discover / Details title card
        if (verb == "zorder") { Log.Info($"Debug z-order: {ZOrderReport()}"); return; }
        if (verb == "mediawatch" && int.TryParse(name, out var mws)) { DebugMediaWatch(mws); return; } // v1.62 Trailer & news layers per rendered frame
        if (verb == "framerec") { DebugFrameRecord(name); return; } // v1.62 "path|frames": every rendered frame, small, to PNGs
        if (verb == "addsteam") { OpenAddFromSteam(TvHeadSteam.IsVisible ? TvHeadSteam : PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot, "debug", int.TryParse(name, out var asp) ? asp : null); return; } // v1.62
        if (verb == "artframes") { Log.Info($"Debug art frames: {string.Join("; ", _tvFrames.Select(f => $"{f.Index + 1}:{System.IO.Path.GetFileName(f.ArtPath ?? "-")} turn {f.ArtTurn} thumb {(f.Image is System.Windows.Media.Imaging.BitmapSource tb ? $"{tb.PixelWidth}x{tb.PixelHeight}" : "none")}"))}"); return; } // v1.62
        if (verb == "panelinfo") { Log.Info($"Debug panel: {DescribePanel()}"); return; } // v1.62 the open overlay's rows, chips and focus
        if (verb == "paneltype") { if (_panel is { } tp) { tp.Box.Text = name; tp.Box.CaretIndex = name.Length; Log.Info($"Debug panel: field set to '{name}'"); } return; } // v1.62 as if typed (each call = one change)
        if (verb == "mediainfo") { Log.Info($"Debug media: {DescribeMedia()}"); return; } // v1.62
        if (verb == "discoverinfo") // v1.61 the start panel / results state
        {
            string V(UIElement e) => e.IsVisible ? "shown" : "hidden";
            Log.Info($"Debug discover: panel {V(TvDiscoverStripEmpty)} '{TvDiscoverStripEmptyTitle.Text}' / '{(TvDiscoverStripEmptyText.IsVisible ? TvDiscoverStripEmptyText.Text : "")}' find '{TvDiscoverFindText.Text}' mood {V(TvDiscoverByMood)} game {V(TvDiscoverLikeGame)} favs {V(TvDiscoverLikeFavs)}; " +
                     $"posters {_dSeq.Count} focus#{_dFocus} title '{(TvDiscoverInfo.IsVisible ? TvDiscoverTitle.Text : "")}' tags '{TvDiscoverTags.Text}' reason '{(TvDiscoverReason.IsVisible ? TvDiscoverReason.Text : "")}'; status {V(TvDiscoverStatus)} '{TvDiscoverStatusText.Text}'; " +
                     $"dim {(TvArtDim.Background is SolidColorBrush { Color.A: > 0 } ? "on" : "off")}; focus {PadNavigator.DescribeFocus(this)}");
            return;
        }
        if (verb == "friendsinfo") { Log.Info($"Debug friends: {(FriendsTabOpen ? _profFriends!.DescribeAll() : "closed")}"); return; } // v1.61
        if (verb == "sethelp") { Log.Info($"Debug settings help: '{TvSetHelpTitle.Text}' = '{TvSetHelpText.Text.Replace('\n', ' ')}'; focus {PadNavigator.DescribeFocus(this)}; check row '{_setRows.FirstOrDefault(r => r.Key == "updcheck")?.ValueText?.Text}'"); return; } // v1.61
        if (verb == "overlayinfo") { Log.Info($"Debug overlay: {(_overlay is { } o ? $"open, focus {o.DescribeFocus()}, {WindowActivation.DescribeWindow(o.Handle)}" : "closed")}; launcher {WindowActivation.DescribeWindow(MainHandle)}; foreground {WindowActivation.Describe(Core.Native.Win32.GetForegroundWindow())}; friends tab {(FriendsTabOpen ? _profFriends!.DescribeFocus() : "closed")}"); return; }
        if (verb == "play" && DebugHooks && _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } pv) { Launch(pv, "debug hook"); return; } // v1.60 verification
        if (verb == "frames") { WatchTvFrames($"idle ({name})", System.Diagnostics.Stopwatch.StartNew()); return; } // v1.30
        if (verb == "morelike" && DebugHooks) { OpenDiscover(name, "More like this (debug)"); return; } // v1.70 verification: Discover results like one VNDB work (the game menu's More like this)
        if (verb == "dd" && DebugHooks) { _ = DebugOpenDiscoverDetails(name); return; } // v1.39 verification: Discover Details of one VNDB work
        if (verb == "steamimport" && DebugHooks && name == "menu") { Log.Info("Debug: Add › Import from Steam (the menu item's handler)"); ImportSteam_Click(this, new RoutedEventArgs()); return; } // v1.50 verification
        if (verb == "steamimport" && DebugHooks && int.TryParse(name, out int importApp)) { var ids = ImportFromSteam(importApp, this); Log.Info($"Debug: Steam import of {importApp}: {ids.Count} edition(s)"); return; } // v1.39 verification: the import dialog with the AppID ticked
        if (verb == "inboxcode" && DebugHooks) { ConnectPhone(name, "debug hook"); return; } // v1.40 verification: connect without the clipboard
        if (verb == "inboxsync" && DebugHooks) { _ = SyncPhoneAsync("debug hook"); return; } // v1.40
        if (verb == "lstick" && DebugHooks && name.Split(',') is [var lx, var ly, var lms] && float.TryParse(lx, System.Globalization.CultureInfo.InvariantCulture, out var fx)
            && float.TryParse(ly, System.Globalization.CultureInfo.InvariantCulture, out var fy) && int.TryParse(lms, out var ims)) { _pad.SimulateLeftAnalog(fx, fy, ims); return; } // v1.44.2 verification: the analog left stick
        if (verb == "type" && DebugHooks) { DebugType(name); return; } // v1.48 verification: characters through KeyDown → TextInput, as a keyboard types them
        if (verb == "ctrlkey" && DebugHooks && Enum.TryParse<Key>(name, out var ck)) { _debugCtrl = true; try { DebugKey(ck); } finally { _debugCtrl = false; } return; } // v1.50 verification: Ctrl+<key> (Ctrl+V)
        if (verb == "key" && DebugHooks && Enum.TryParse<Key>(name, out var dk)) { DebugKey(dk); return; } // v1.43 verification: a key through WPF's keyboard input
        if (verb == "settext" && DebugHooks && name.IndexOf('=') is int eq and > 0) { DebugSetText(name[..eq], name[(eq + 1)..]); return; } // v1.45 verification: a text field's text (dialogs included)
        if (verb == "bgwebclick" && DebugHooks) { DebugBgWebClick(name); return; } // v1.51 verification
        if (verb == "mouseheld" && DebugHooks) { DebugMouseHeld = name == "1"; Log.Info($"Debug: left button held = {DebugMouseHeld}"); return; } // v1.52 verification (posted mouse drags)
        if (verb == "pickimage" && DebugHooks) { DebugPickImage = name.Length == 0 ? null : name; Log.Info($"Debug: next image pick = {name}"); return; } // v1.51 verification
        if (verb == "addlocal" && DebugHooks) { Dispatcher.BeginInvoke(() => AddLocal_Click(this, new RoutedEventArgs())); return; } // v1.67 verification: Add local novel
        if (verb == "vndblink" && DebugHooks && _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } lv) { Dispatcher.BeginInvoke(() => LinkVndb(lv)); return; } // v1.67 Link to VNDB / Change VNDB link
        if (verb == "pickexe" && DebugHooks) { Views.EditEntryWindow.DebugPickExe = name.Length == 0 ? null : name; Log.Info($"Debug: next executable pick = {name}"); return; } // v1.45 verification
        if (verb == "gdentry" && DebugHooks && GamesActive && GameVms.FirstOrDefault(v => v.Title == name) is { } gdvm) { OpenGsDetailsForEntry(gdvm, null, "debug hook"); return; } // v1.47 verification: a library game's Details
        if (verb == "rect" && ((name == "focus" && DebugHooks ? PadNavigator.FocusOf(this) as FrameworkElement : null) ?? FindName(name) as FrameworkElement ?? DebugFindTag(name) ?? DebugFindNamed(name)) is FrameworkElement rel && rel.IsVisible) // v1.52 rect:focus = the focused element // v1.50 or a Tag // v1.49 measurement: an element's bounds in the window's device pixels
        {
            var dpiR = VisualTreeHelper.GetDpi(this);
            var r = rel.TransformToAncestor(this).TransformBounds(new Rect(0, 0, rel.ActualWidth, rel.ActualHeight));
            Log.Info($"Debug rect ({name}): {r.X * dpiR.DpiScaleX:0},{r.Y * dpiR.DpiScaleY:0},{r.Width * dpiR.DpiScaleX:0},{r.Height * dpiR.DpiScaleY:0}{(rel is System.Windows.Controls.Image { Source: System.Windows.Media.Imaging.BitmapSource rbs } ? $" source {rbs.PixelWidth}x{rbs.PixelHeight}" : "")}");
            return;
        }
        if (verb == "rect") { Log.Warn($"Debug rect ({name}): not found"); return; } // v1.54 never falls through to focusing it
        if (verb == "captions") // v1.54 verification: every shown card caption box (title, top, height, bottom) in device pixels
        {
            var dpiC = VisualTreeHelper.GetDpi(this);
            var list = new List<string>();
            void WalkC(DependencyObject d)
            {
                if (d is Border { IsVisible: true } bd && System.Windows.Automation.AutomationProperties.GetName(bd) is "Cover caption" or "Want caption")
                {
                    var r = bd.TransformToAncestor(this).TransformBounds(new Rect(0, 0, bd.ActualWidth, bd.ActualHeight));
                    string t = (bd.DataContext as EntryViewModel)?.Title ?? (bd.DataContext as WantCard)?.Title ?? "?";
                    list.Add($"{t}|{r.X * dpiC.DpiScaleX:0}|{r.Y * dpiC.DpiScaleY:0}|{r.Height * dpiC.DpiScaleY:0}|{(r.Y + r.Height) * dpiC.DpiScaleY:0}");
                    return;
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) WalkC(VisualTreeHelper.GetChild(d, i));
            }
            WalkC(this);
            Log.Info($"Debug captions ({name}): {string.Join(" ;; ", list)}");
            return;
        }
        if (verb == "mem") // v1.57 measurement: bytes held by the image caches and the view models' covers
        {
            static long B(System.Windows.Media.ImageSource? i) => i is System.Windows.Media.Imaging.BitmapSource b ? (long)b.PixelWidth * b.PixelHeight * 4 : 0;
            long covers = 0; int nc = 0;
            foreach (var e in _shelfVn.Concat(_shelfGames).Concat(_vm.Entries).Distinct()) { var c = e.CoverIfLoaded; if (c is not null) { covers += B(c); nc++; } }
            long bg; lock (_bgCache) bg = _bgCache.Values.Sum(x => B(x));
            long dt = _detailsThumbs.Values.Sum(x => B(x)) + _detailsLarge.Values.Sum(x => B(x));
            long sheet; lock (_sheetThumbs) sheet = _sheetThumbs.Values.Sum(x => B(x));
            Log.Info($"Debug mem ({name}): covers {nc} = {covers >> 20} MB, bg cache {_bgCache.Count} = {bg >> 20} MB, details pics {dt >> 20} MB, sheet thumbs {sheet >> 20} MB, focus backdrops {Controls.FocusBackdrop.CachedBytes() >> 20} MB, wall faces {_wallRealized.Count}/{_wallItems.Count}, render tier {System.Windows.Media.RenderCapability.Tier >> 16}, mode {(PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.CompositionTarget?.RenderMode}");
            return;
        }
        if (verb == "gc") // v1.57 measurement: what stays after a full collection (retained) versus garbage not collected yet
        {
            using var pr = System.Diagnostics.Process.GetCurrentProcess();
            long before = pr.PrivateMemorySize64;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            pr.Refresh();
            Log.Info($"Debug gc ({name}): private {before / 1048576} → {pr.PrivateMemorySize64 / 1048576} MB, working set {pr.WorkingSet64 / 1048576} MB, managed heap {GC.GetTotalMemory(false) / 1048576} MB");
            return;
        }
        if (verb == "hit" && DebugHooks && name.Split(',') is [var hx, var hy]) // v1.58 verification: every visual under a window point (device px)
        {
            var dpiH = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var hits = new List<string>();
            System.Windows.Media.VisualTreeHelper.HitTest(this, null, r => { if (r.VisualHit is FrameworkElement hf) hits.Add($"{hf.GetType().Name}:{hf.Name}:{System.Windows.Automation.AutomationProperties.GetName(hf)}"); return System.Windows.Media.HitTestResultBehavior.Continue; },
                new System.Windows.Media.PointHitTestParameters(new Point(double.Parse(hx) / dpiH.DpiScaleX, double.Parse(hy) / dpiH.DpiScaleY)));
            Log.Info($"Debug hit ({name}): {string.Join(" | ", hits.Take(12))}");
            return;
        }
        if (verb == "artclear" && DebugHooks) { TvArtA.Source = TvArtB.Source = null; TvArtA.Opacity = TvArtB.Opacity = 0; _tvArtShownFor = null; _lastUsableArt.Clear(); Log.Info("Debug artclear: no scene picture shown (as at a start on a page without a title)"); return; } // v1.58 verification
        if (verb == "pointer" && DebugHooks && name.Split(',') is [var px, var py] && double.TryParse(px, out var ptx) && double.TryParse(py, out var pty)) { if (MinChrome && !TvSheetOpen) MinPointer(new Point(ptx, pty), "debug pointer"); Log.Info($"Debug pointer: {ptx},{pty} (TV layout units)"); return; } // v1.58 verification: the pointer path of Minimal
        if (verb == "chromewatch" && DebugHooks && int.TryParse(name, out var cwms)) { DebugChromeWatch(cwms); return; } // v1.58.1 verification: Library chrome per frame over Minimal
        if (verb is "status" or "statuserr" && DebugHooks) { _vm.SetStatus(name, verb == "statuserr"); Log.Info($"Debug status: {name}"); return; } // v1.58.1 verification
        if (verb == "mediaaudio" && DebugHooks && _mView?.CoreWebView2 is { } mcw) { _ = DebugMediaAudio(mcw); return; } // v1.60 verification: the player's volume / mute / idle pointer
        if (verb == "mediamouse" && DebugHooks) { _ = _mView?.CoreWebView2?.ExecuteScriptAsync("document.dispatchEvent(new MouseEvent('mousemove'))"); Log.Info("Debug mediamouse: a mouse move in the player page"); return; }
        if (verb == "mediawpfmove" && DebugHooks) { _mLastMouse = new Point(double.NaN, double.NaN); MediaPointerMoved(); return; } // the launcher part's own move handler
        if (verb == "mediashot" && DebugHooks) { _ = DebugMediaShotAsync(name); return; } // v1.59 verification: the trailer's own picture (WebView2 preview capture)
        if (verb == "trim" && (FindName(name) as TextBlock ?? DebugFindNamed(name) as TextBlock ?? (name == "WallCaptionTitle" ? _wallTitle : name == "FavTitle" ? _fpTitle : null)) is TextBlock ttb) { Log.Info($"Debug trim ({name}): {Controls.TitleFit.Describe(ttb)}"); return; } // v1.61.2 verification: is a heading complete
        if (verb == "ringsim" && DebugHooks && _wallRing is { } rsim && _wallScroll is { } ssv && name.Split(',') is [var sdx, var smv, var sms]) // v1.61.3 verification: a drag replayed through the strip's pointer code at a mouse's rate (posted mouse input never reaches a visible window), then released
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double dx = double.Parse(sdx, inv), every = double.Parse(sms, inv); int moves = int.Parse(smv, inv);
            double y = ssv.ActualHeight / 2, x0 = dx < 0 ? ssv.ActualWidth * 0.8 : ssv.ActualWidth * 0.2;
            rsim.SimDown(new Point(x0, y));
            var th = new System.Threading.Thread(() =>
            {
                DebugTimePeriod(true);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int k = 1; k <= moves; k++)
                {
                    double due = k * every;
                    while (sw.Elapsed.TotalMilliseconds < due) { if (due - sw.Elapsed.TotalMilliseconds > 1.5) System.Threading.Thread.Sleep(1); else System.Threading.Thread.SpinWait(50); } // v1.64 sleeps (1 ms timer resolution) instead of spinning a core for the whole drag
                    // like the system's WM_MOUSEMOVE: only the newest position is ever waiting (moves are coalesced, never queued up). v1.64 posted
                    // at Normal priority: a real move is a window message handled as it arrives; an Input-priority dispatcher item is held back
                    // by WPF while input is pending, which the real pointer path never is
                    System.Threading.Interlocked.Exchange(ref _simX, x0 + dx * k);
                    if (System.Threading.Interlocked.Exchange(ref _simPending, 1) == 0)
                        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, () => { System.Threading.Interlocked.Exchange(ref _simPending, 0); rsim.SimMove(new Point(System.Threading.Interlocked.CompareExchange(ref _simX, 0, 0), y)); });
                }
                while (System.Threading.Volatile.Read(ref _simPending) == 1) System.Threading.Thread.Sleep(1);
                DebugTimePeriod(false);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { rsim.SimUp(); Log.Info($"Debug ringsim: released at {rsim.Pos:0}"); });
            }) { IsBackground = true };
            th.Start();
            Log.Info($"Debug ringsim: {moves} moves of {dx} every {every} ms from {x0:0}");
            return;
        }
        if (verb == "dragsim" && DebugHooks && name.Split('|') is { Length: 5 } dsp && _dragScrollers.TryGetValue(dsp[0], out var dsc)) // v1.65 verification: a vertical / horizontal drag replayed through DragScroller at a mouse's rate (posted input never reaches a visible window): name|dy per move (negative = pointer up)|moves|ms between|moves back the other way before release
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double ddy = double.Parse(dsp[1], inv), devery = double.Parse(dsp[3], inv); int dmoves = int.Parse(dsp[2], inv), dback = int.Parse(dsp[4], inv);
            var dsv = dsp[0] switch { "Want to read" => TvWantScroll, "Library grid" => TvLibraryScroll, _ => (System.Windows.Controls.ScrollViewer?)null };
            double cx = (dsv?.ActualWidth ?? 800) / 2, y0 = (dsv?.ActualHeight ?? 800) * (ddy < 0 ? 0.85 : 0.15);
            dsc.Trace = true;
            dsc.SimDown(new Point(cx, y0));
            var dth = new System.Threading.Thread(() =>
            {
                DebugTimePeriod(true);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int k = 1; k <= dmoves + dback; k++)
                {
                    double due = k * devery;
                    while (sw.Elapsed.TotalMilliseconds < due) { if (due - sw.Elapsed.TotalMilliseconds > 1.5) System.Threading.Thread.Sleep(1); else System.Threading.Thread.SpinWait(50); }
                    System.Threading.Interlocked.Exchange(ref _simX, y0 + ddy * (k <= dmoves ? k : 2 * dmoves - k)); // only the newest position waits (like WM_MOUSEMOVE)
                    if (System.Threading.Interlocked.Exchange(ref _simPending, 1) == 0)
                        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, () => { System.Threading.Interlocked.Exchange(ref _simPending, 0); dsc.SimMove(new Point(cx, System.Threading.Interlocked.CompareExchange(ref _simX, 0, 0))); });
                }
                while (System.Threading.Volatile.Read(ref _simPending) == 1) System.Threading.Thread.Sleep(1);
                DebugTimePeriod(false);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { dsc.SimUp(); Log.Info($"Debug dragsim: released"); });
            }) { IsBackground = true };
            dth.Start();
            Log.Info($"Debug dragsim: {dmoves} moves of {ddy} every {devery} ms from y {y0:0}, then {dback} back");
            return;
        }
        if (verb == "lbutton" && DebugHooks) { DebugLeftButtonState(name == "1"); return; } // v1.65 verification
        if (verb == "dragtrace" && DebugHooks && name.Split('|') is { Length: 2 } dtp && _dragScrollers.TryGetValue(dtp[0], out var dts)) { dts.Trace = dtp[1] == "1"; Log.Info($"Debug dragtrace: {dtp[0]} {dts.Trace}"); return; } // v1.66 verification: each press's capture / focus / scroll events
        if (verb == "cursorfake" && DebugHooks) { DebugFakeCursorMoved = name == "moved"; DebugFakeCursor = 3; Log.Info($"Debug cursorfake: the next 3 trailer cursor checks read a visible arrow{(DebugFakeCursorMoved ? " 40 px from the parked position" : " at the parked position")}"); return; } // v1.66 verification
        if (verb == "dragrule" && DebugHooks) { Controls.DragScroller.LegacyCaptureRule = name == "1.65"; Log.Info($"Debug dragrule: {(Controls.DragScroller.LegacyCaptureRule ? "1.65 (any capture loss ends the drag)" : "1.66")}"); return; } // v1.66 verification: revert only the capture rule
        if (verb == "animmode") { Log.Info($"Debug animmode ({name}): {DescribeAnimationMode()}"); return; } // v1.65 verification
        if (verb == "dispwatch" && int.TryParse(name.Trim(' ', ' '), out var dwMs)) { DebugDispatcherWatch(dwMs); return; } // v1.64 verification: dispatcher operations longer than N ms for 15 s
        if (verb == "ringtrace" && _wallRing is { } rtr) { rtr.Trace = name.Trim('\0', ' ') == "1"; Log.Info($"Debug ringtrace: {rtr.Trace}"); return; } // v1.64 verification: one gesture's first frames
        if (verb == "ringstats") { if (_wallRing is { } rs) { if (name == "reset") rs.Stats.Reset(); else Log.Info($"Debug ringstats ({name}): {rs.Stats}; faces {_wallRealized.Count}/{_wallItems.Count}"); } return; } // v1.61.3 verification: frame pacing while the strip moves
        if (verb == "playerjs" && DebugHooks) // v1.63 verification: events inside the trailer page, and what the page says back
        {
            if (_mView?.CoreWebView2 is not { } pcore) { Log.Info("Debug playerjs: no player"); return; }
            _ = pcore.ExecuteScriptAsync(name).ContinueWith(t => Log.Info($"Debug playerjs: {(t.IsCompletedSuccessfully ? t.Result : t.Exception?.GetBaseException().Message)}"), TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        if (verb == "newsscroll" && double.TryParse(name, out var nsy) && _mNewsScroll is { } nsv) { nsv.ScrollToVerticalOffset(nsy); Log.Info($"Debug newsscroll: {nsv.VerticalOffset:0} of {nsv.ScrollableHeight:0}"); return; } // v1.63 verification
        if (verb == "tvsettingsat" && DebugHooks && name.Split('/') is [var sec, var row]) { OpenTvSettingsAt(sec, row, TvSettingsButton, "debug hook", EnsureTvFocus); return; } // v1.63 verification: TV Settings on a section's row
        if (verb == "newsinfo") { Log.Info($"Debug news: {DescribeNewsArticle()}"); return; } // v1.63 verification: the open article's byline and cards
        if (verb == "cursorinfo") { Log.Info($"Debug cursor: {DescribeCursor()}"); return; } // v1.63 verification: the real (Win32) cursor
        if (verb == "wallrow") { Log.Info($"Debug wallrow: {DescribeWallRow()}"); return; } // v1.63 verification: every poster's drawn box in the strip's view
        if (verb == "ring") { Log.Info($"Debug ring: {(_wallRing is { } wr ? wr.Describe() : "none")}; selected #{_wallIndex + 1} focus {PadNavigator.DescribeFocus(this)}"); return; } // v1.61.2 verification
        if (verb == "mutedwatch" && int.TryParse(name, out var mwms)) { DebugMutedWatch(mwms); return; } // v1.61.2 verification: old chrome on any frame
        if (verb == "framedthumbs") // v1.61.2 verification: every wallpaper thumbnail on screen and the turn / crop it is drawn with
        {
            var ftList = new List<string>();
            void Walk2(DependencyObject d2)
            {
                if (d2 is Controls.FramedImage fi && fi.IsVisible && !ReferenceEquals(fi, TvArtA) && !ReferenceEquals(fi, TvArtB) && fi.Source is System.Windows.Media.Imaging.BitmapSource bs)
                    ftList.Add($"{fi.ActualWidth:0}x{fi.ActualHeight:0} src {bs.PixelWidth}x{bs.PixelHeight} rot {fi.Framing?.Rotate ?? 0}{(fi.Framing?.HasCrop == true ? " crop" : "")}");
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d2); i++) Walk2(System.Windows.Media.VisualTreeHelper.GetChild(d2, i));
            }
            Walk2(this);
            Log.Info($"Debug framed thumbs ({name}): {ftList.Count}: {string.Join("; ", ftList)}"); return;
        }
        if (verb == "where") { var wf = PadNavigator.FocusOf(this) as DependencyObject; var ws = wf is null ? "" : System.Windows.Automation.AutomationProperties.GetItemStatus(wf); Log.Info($"Debug where ({name}): focus {PadNavigator.DescribeFocus(this)}{(ws is { Length: > 0 } ? $" [{ws}]" : "")}"); return; } // v1.45 verification: where focus is now
        if (verb == "focusx") // v1.65 verification: keyboard and logical focus apart, whether each is in the tree, enabled and visible
        {
            static string D(IInputElement? e) => e is FrameworkElement fe
                ? $"{fe.GetType().Name} tag={fe.Tag as string ?? "-"} name='{System.Windows.Automation.AutomationProperties.GetName(fe)}' enabled={fe.IsEnabled} visible={fe.IsVisible} inTree={PresentationSource.FromVisual(fe) is not null}"
                : e?.GetType().Name ?? "none";
            Log.Info($"Debug focusx ({name}): active={IsActive} kbd[{D(Keyboard.FocusedElement)}] logical[{D(FocusManager.GetFocusedElement(this))}] nav[{D(PadNavigator.FocusOf(this))}]");
            return;
        }
        if (verb == "demo" && DebugHooks) { _ = ClassifyDemosAsync("debug hook", force: true); return; } // v1.39 verification: check every edition again
#if DEBUG
        if (verb == "fx") { DebugFx(name); return; } // v1.38.2 measurement only: render tier, effects off by kind
        if (verb == "hide" && FindName(name) is UIElement hu) { hu.Visibility = Visibility.Hidden; Log.Info($"Debug hide: {name}"); return; } // v1.38.3 measurement only
#endif
        FrameworkElement? found = null;
        bool Match(string an) => name.EndsWith('*') ? an.StartsWith(name[..^1], StringComparison.Ordinal) : an == name;
        void Walk(DependencyObject d)
        {
            if (found is not null) return;
            if (d is FrameworkElement fe && fe.IsVisible && (Match(System.Windows.Automation.AutomationProperties.GetName(fe)) || fe.Name == name || (fe.Tag is string tg && tg.Length > 3 && tg == name))) { found = fe; return; } // v1.45 or a unique Tag
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
        foreach (var w in DebugDialogs()) Walk(w); // dialogs first (Settings, import preview); v1.67 nested ones first of all
        Walk(this);
        if (found is null) { Log.Warn($"Debug by name: '{name}' not found"); return; }
        if (verb == "click" && found is System.Windows.Controls.RadioButton rb) { rb.IsChecked = true; PadNavigator.SetFocus(rb); }
        else if (verb == "click" && found is System.Windows.Controls.CheckBox cb) { cb.IsChecked = cb.IsChecked != true; PadNavigator.SetFocus(cb); }
        else if (verb == "click" && found is System.Windows.Controls.Primitives.ButtonBase bb) { PadNavigator.SetFocus(bb); bb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, bb)); }
        else { PadNavigator.SetFocus(found); if (InWall(found)) OnTvFocus(found); } // v1.56 a strip poster becomes the selection
        Log.Info($"Debug {verb}: '{name}' → focus {PadNavigator.DescribeFocus(this)}");
    }

    /// <summary>
    /// v1.43 verification hook: a key press (PreviewKeyDown, promoted to KeyDown when nobody handles it) processed by WPF's input
    /// manager on the focused control, as a real keyboard press would be. Posted WM_KEYDOWN reaches nothing while the inactive
    /// test window has no keyboard focus.
    /// </summary>
    private void DebugKey(Key key)
    {
        if (PresentationSource.FromVisual(this) is not { } src) return;
        var target = Keyboard.FocusedElement ?? PadNavigator.FocusOf(this) as IInputElement ?? this;
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = target };
        InputManager.Current.ProcessInput(down);
        Log.Info($"Debug key: {key} on {(target as FrameworkElement)?.GetType().Name} '{System.Windows.Automation.AutomationProperties.GetName(target as DependencyObject ?? this)}' → {(down.Handled ? "handled" : "not handled")}; focus {PadNavigator.DescribeFocus(this)}");
    }

#if DEBUG
    /// <summary>v1.38.2 measurement only: "fx:tier" logs the render tier; "fx:off:Blur|Shadow|All" removes those effects in the
    /// main window (logged with their sizes); "fx:list" lists visible effects with their element's size in device pixels.</summary>
    private void DebugFx(string arg)
    {
        Log.Info($"Debug fx: render tier {System.Windows.Media.RenderCapability.Tier >> 16}, max texture {System.Windows.Media.RenderCapability.MaxHardwareTextureSize}, " +
                 $"process render mode {System.Windows.Media.RenderOptions.ProcessRenderMode}, PS3 {System.Windows.Media.RenderCapability.IsPixelShaderVersionSupported(3, 0)}");
        if (arg == "tier") return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        int n = 0;
        void Walk(DependencyObject d)
        {
            if (d is UIElement u && u.Effect is { } fx && u.IsVisible)
            {
                var sz = u is FrameworkElement fe ? fe.TransformToAncestor(this).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight)) : Rect.Empty;
                string kind = fx is System.Windows.Media.Effects.BlurEffect b ? $"Blur r{b.Radius}" : fx is System.Windows.Media.Effects.DropShadowEffect s ? $"Shadow r{s.BlurRadius}" : fx.GetType().Name;
                bool off = arg.StartsWith("off:") && (arg == "off:All" || kind.StartsWith(arg[4..]));
                if (arg == "list" || off) Log.Info($"Debug fx: {kind} on {(u as FrameworkElement)?.Name}{u.GetType().Name} {sz.Width * dpi.DpiScaleX:0}x{sz.Height * dpi.DpiScaleY:0}{(off ? " → off" : "")}");
                if (off) { u.Effect = null; n++; }
            }
            else if (d is System.Windows.Media.ContainerVisual cv && cv.Effect is { } vfx)
            {
                bool off = arg.StartsWith("off:") && (arg == "off:All" || (vfx is System.Windows.Media.Effects.BlurEffect ? "Blur" : "Shadow").StartsWith(arg[4..]));
                if (arg == "list" || off) Log.Info($"Debug fx: visual {vfx.GetType().Name} in {cv.GetType().Name}{(off ? " → off" : "")}");
                if (off) { cv.Effect = null; n++; }
            }
            if (d is Visual or System.Windows.Media.Media3D.Visual3D)
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
        Walk(this);
        Log.Info($"Debug fx: {arg}: {n} removed");
    }
#endif

    public void ApplyControllerSettings() => _pad.Enabled = S.Settings.ControllerNavigation;

    // ---------- Commands ----------

    /// <summary>v1.15: the Continue row button that has focus (game id and the button's Tag: show / play / note / status).</summary>
    private (Guid Id, string Part)? _recentFocus, _recentRefocus;

    private double _simX; private int _simPending; // v1.61.3 ringsim (verification)

    public bool HandlePad(NavCommand cmd)
    {
        if (cmd == NavCommand.MenuRepeat) { OskHeldDelete(); return true; } // v1.82.1 held X: the on-screen keyboard's Delete only, dropped elsewhere
        if (WhatsNewPad(cmd)) return true; // v1.61.2 What's New is modal
        if (WallOnlyPad(cmd)) return true; // v1.61.2
        if (V7GalleryTabPad(cmd)) return true; // v1.77 View in Details: the next gallery tab
        if (_tv && QuickActionsPad(cmd)) return true; // v1.61.3 a tap of View: Quick actions (Wallpaper view)
        if (cmd == NavCommand.ViewTap) return true; // no command of its own elsewhere
        if (FavPickerPad(cmd)) return true; // v1.61.2 the Favorite picker owns the controller while open Wallpaper Only: View held enters; anything while it shows only wakes
        if (V8DrawerPad(cmd)) return true; // v1.78 Refine / Menu drawer: input stays in it
        if (cmd is NavCommand.FramePrev or NavCommand.FrameNext) { HandleStickFrame(cmd); return true; } // v1.35 left stick: screenshots (see StickBrowsesFrames)
        if (OskOpen) { HandleOskPad(cmd); return true; } // v1.25 on-screen keyboard
        if (PanelPad(cmd)) return true; // v1.62 Add from Steam / Quick Search
        if (AlPad(cmd)) return true; // v1.82 Add local game
        if (TvPickPad(cmd)) return true; // v1.82.1 TV Mode "What should I play?"
        if (AgPad(cmd)) return true; // v1.76 Add games drawer
        if (CnPad(cmd)) return true; // v1.75 New collection panel
        if (!TvSheetOpen && HandleMediaPad(cmd)) return true; // v1.59 trailer player / news reader
        if (!TvSheetOpen && HandleWallpaperViewerPad(cmd)) return true; // v1.55 View current wallpaper
        if (!TvSheetOpen && HandleWallEditPad(cmd)) return true; // v1.71 Edit current wallpaper
        if (!TvSheetOpen && HandlePosterEditPad(cmd)) return true; // v1.53 poster editor
        if (!TvSheetOpen && (HandleBgPreviewPad(cmd) || HandleBgWebPad(cmd))) return true; // v1.51 background preview / web search
        if (!TvSheetOpen && HandleBgResultsPad(cmd)) return true; // v1.50 background search results
        if (FrameEditorOpen) { HandleFramePad(cmd); return true; } // v1.31 artwork framing (above the viewer it came from)
        if (_tv && HandleWelcomePad(cmd)) return true;    // v1.26 welcome screen: Start (≡) starts, it doesn't open the Window menu
        if (cmd == NavCommand.Window && TvSheetOpen && SteamPickMenuImport("Menu button")) return true; // v1.53 ≡ = Import in the Steam picker
        if (cmd == NavCommand.Window && TvSheetOpen && _tvSheetShortcuts.ContainsKey("≡")) { HandleTvSheetPad(cmd); return true; } // v1.83 the Quick menu: ≡ opens More actions
        if (cmd == NavCommand.Window && GameMenuOpen && !TvSheetOpen) return true; // v1.83 the Game menu owns the input: no Window menu over it
        if (cmd == NavCommand.Window && !TvSheetOpen && ViewerOverlay.Visibility == Visibility.Visible && _viewerArtActions is not null) { OpenViewerArtActions("≡"); return true; } // v1.56 My Artwork viewer: Picture actions
        if (cmd == NavCommand.Window && !TvSheetOpen && ViewerOverlay.Visibility == Visibility.Visible && ViewerArtwork.Visibility == Visibility.Visible) { _ = OpenShotArtworkActions("≡"); return true; } // v1.59 screenshot viewer: Artwork actions
        if (cmd == NavCommand.Window)
        {
            // v1.20 Menu ≡: the Window menu (minimize / maximize / exit), from anywhere but the note editor (it is typing).
            if (V8MenuWanted) { OpenLauncherMenu(null, "Menu button"); return true; } // v1.78 the Menu drawer on the main TV pages
            if (NoteOverlay.Visibility != Visibility.Visible) OpenWindowMenu(null, "Menu button");
            return true;
        }
        if (NoteOverlay.Visibility == Visibility.Visible)
        {
            // The note editor: B cancels; the D-pad moves between the text, Cancel and Save; A types (focuses the text) or presses.
            if (cmd == NavCommand.Back) CloseNoteEditor(save: false);
            else if (cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Accept)
            {
                var f = PadNavigator.FocusOf(this) as FrameworkElement;
                if (f is null || !NoteOverlay.IsAncestorOf(f)) PadNavigator.SetFocus(NoteBox);
                else if (cmd == NavCommand.Accept && f is TextBox) { /* already typing */ }
                else PadNavigator.Generic(NoteOverlay, cmd, null);
            }
            return true;
        }
        if (ShuffleOpen) { HandleShufflePad(cmd); return true; } // v1.24 Pick something
        if (DiscoverOpen && !_tv) { HandleDiscoverPad(cmd); return true; } // v1.24 Discover page (v1.27 TV: a tab, handled with the TV pages)
        if (PickerOverlay.Visibility == Visibility.Visible) { HandlePickerPad(cmd); return true; } // v1.18
        if (ViewerOverlay.Visibility == Visibility.Visible) { HandleViewerPad(cmd); return true; } // v1.25 toolbar, Y clean view
        if (DescriptionOverlay.Visibility == Visibility.Visible)
        {
            // v1.20: a few lines per press, so the full synopsis reads comfortably from the couch.
            if (cmd is NavCommand.Up or NavCommand.Down)
                DescriptionScroll.ScrollToVerticalOffset(DescriptionScroll.VerticalOffset + (cmd == NavCommand.Down ? 1 : -1) * Math.Max(84, DescriptionScroll.ViewportHeight * 0.4));
            else if (cmd is NavCommand.Back or NavCommand.Accept or NavCommand.Menu) CloseOverlays();
            return true;
        }
        if (DetailsOverlay.Visibility == Visibility.Visible)
        {
            if (cmd is NavCommand.Back or NavCommand.Menu) CloseOverlays();
            else PadNavigator.Generic(DetailsOverlay, cmd, null);
            return true;
        }

        if (_tv) return HandleTvPadRouted(cmd); // v1.30 header row first
        if (HandleDeskCollectionsPad(cmd)) return true; // v1.25 Desktop My Collections page
        switch (cmd)
        {
            case NavCommand.PrevTab or NavCommand.NextTab:
                StepTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB"); // v1.22: Library ↔ Continue ↔ Want to read
                return true;
            case NavCommand.Menu:
                OpenCoverMenuByPad();
                return true;
            case NavCommand.Details: // v1.17 Y: TV Mode only
                return true;
            case NavCommand.Back:
                PadBack();
                return true;
            case NavCommand.Accept:
                PadAccept();
                return true;
            default:
                PadMove(cmd);
                return true;
        }
    }

    private bool IsCaptionButton(FrameworkElement e) => ReferenceEquals(e, MinButton) || ReferenceEquals(e, MaxButton) || ReferenceEquals(e, CloseButton);

    private bool FocusIsOnCoverOrNowhere(out ListBoxItem? cover)
    {
        var f = PadNavigator.FocusOf(this);
        cover = f as ListBoxItem;
        return cover is not null || f is null or Window or ListBox or ScrollViewer;
    }

    private void PadMove(NavCommand dir)
    {
        if (FocusIsOnCoverOrNowhere(out var cover) && cover is null) { FocusCover(null); return; }
        if (QueueVerticalMove(dir)) return; // v1.18 Play Next: row by row
        var moved = PadNavigator.Move(this, dir, IsCaptionButton, PadEdgeScroll);
        if (moved is null) return;
        if (moved is ListBoxItem { DataContext: WantCard wc })
        {
            // v1.23 Want to read: the poster the controller is on is the shown work.
            if (!ReferenceEquals(_want, wc)) ShowWant(wc, keepScroll: true);
            _coverFocusWanted = false;
        }
        else if (moved is ListBoxItem { DataContext: EntryViewModel vm })
        {
            if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm; // selection follows the controller, like arrow keys
            _focusedCoverId = vm.Id;
            _coverFocusWanted = true;
        }
        else
        {
            _coverFocusWanted = false;
            // v1.15: moving onto a Continue row selects its game, like moving onto a cover.
            if (RecentList.IsAncestorOf(moved) && moved.DataContext is EntryViewModel rvm && !ReferenceEquals(_vm.Selected, rvm)) _vm.Selected = rvm;
            // v1.18: so does moving onto a Play Next row (a deleted entry has no game to show).
            if (PlayNextList.IsAncestorOf(moved) && moved.DataContext is PlayNextRowViewModel { Entry: { } qvm } && !ReferenceEquals(_vm.Selected, qvm)) _vm.Selected = qvm;
        }
        EnsureVisibleInPage(moved);
    }

    /// <summary>Nothing further up or down: the page glides a little instead (smooth, like the wheel).</summary>
    private void PadEdgeScroll(ScrollViewer sv, NavCommand dir)
    {
        if (!ReferenceEquals(sv, PageScroll)) { if (dir == NavCommand.Up) sv.LineUp(); else sv.LineDown(); return; }
        _smooth.ScrollTo(_smooth.Target + (dir == NavCommand.Up ? -160 : 160));
    }

    private void PadAccept()
    {
        if (FocusIsOnCoverOrNowhere(out var cover))
        {
            // v1.23: A on a Want to read poster goes to its main action (a second A runs it); nothing opens by itself.
            if (cover is { DataContext: WantCard wc }) { ShowWant(wc, keepScroll: true); PadNavigator.SetFocus(WantPrimaryButton); EnsureVisibleInPage(WantPrimaryButton); }
            else if (cover is { DataContext: EntryViewModel vm }) Launch(vm, "controller (A)");
            else FocusCover(null);
            return;
        }
        if (PadNavigator.FocusOf(this) is FrameworkElement f) PadNavigator.Activate(f);
    }

    /// <summary>B: close the hidden-selection notice, else return focus to the selected cover.</summary>
    private void PadBack()
    {
        if (_vm.Page == LibraryPage.WantToRead && ResumeParkedDiscover("B on Want to read")) return; // v1.24
        if (HiddenNotice.Visibility == Visibility.Visible) { HiddenKeep_Click(this, new RoutedEventArgs()); return; }
        if (PadNavigator.FocusOf(this) is ListBoxItem) return;
        if (PadNavigator.FocusOf(this) is FrameworkElement r && RecentList.IsAncestorOf(r))
        {
            if (r.Tag is not "play") FocusRecent(r.DataContext as EntryViewModel, "play"); // back to the row's Play
            return;
        }
        if (PadNavigator.FocusOf(this) is FrameworkElement { DataContext: PlayNextRowViewModel qrow, Tag: string qpart } && qpart != "qplay")
        {
            FocusQueue(qrow.Id, qrow.CanPlay ? "qplay" : "qshow"); // v1.18: back to the queue row's Play
            return;
        }
        FocusCover(null);
    }

    private void SwitchPageByPad(LibraryPage page)
    {
        if (_vm.Page != page)
        {
            _vm.Page = page;
            Log.Info($"Navigate to {page} (controller)");
        }
        Dispatcher.BeginInvoke(() =>
        {
            bool ok = FocusCover(null);
            Log.Info($"Page {page}: controller focus {(ok ? "" : "not ")}placed → {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    /// <summary>X: the focused cover's menu (or the selected game's), beside the cover like the Menu key.</summary>
    private void OpenCoverMenuByPad()
    {
        if (_vm.Page == LibraryPage.WantToRead) { OpenWantMenu(PadNavigator.FocusOf(this) as ListBoxItem ?? (FrameworkElement)WantMoreButton, "X"); return; } // v1.23
        if (_vm.Page == LibraryPage.Continue) { OpenRowMenuByPad(); return; }
        var item = PadNavigator.FocusOf(this) as ListBoxItem;
        if (item is null && _vm.Selected is { } sel && _vm.View.Contains(sel))
            item = Library.ItemContainerGenerator.ContainerFromItem(sel) as ListBoxItem;
        if (item is not { DataContext: EntryViewModel vm } || item.ContextMenu is not { } menu) return;
        PadNavigator.SetFocus(item);
        EnsureVisibleInPage(item);
        menu.PlacementTarget = item;
        menu.Placement = PlacementMode.Right;
        menu.HorizontalOffset = 8;
        menu.DataContext = vm;
        item.Tag = "menu";
        void Closed(object? s, RoutedEventArgs e) { menu.Closed -= Closed; item.Tag = null; }
        menu.Closed += Closed;
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(() =>
        {
            var first = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsVisible && m.IsEnabled);
            first?.Focus();
        }, DispatcherPriority.Loaded);
        Log.Info($"Poster menu for '{vm}' opened with the controller");
    }

    /// <summary>X on the Continue tab: the focused row's game menu (the same menu as its cover), beside the row.</summary>
    private void OpenRowMenuByPad()
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (f is { DataContext: PlayNextRowViewModel qrow } && PlayNextList.IsAncestorOf(f)) { OpenQueueMenuByPad(qrow, f.Tag as string ?? "qshow"); return; }
        var vm = f is not null && RecentList.IsAncestorOf(f) ? f.DataContext as EntryViewModel : null;
        vm ??= _vm.Selected is { } s && _vm.Recent.Contains(s) ? s : _vm.Recent.FirstOrDefault();
        if (vm is null || RecentPart(vm, "show") is not { } anchor) return;
        var part = f is { Tag: string t } && RecentList.IsAncestorOf(f) ? t : "play";
        var menu = (ContextMenu)FindResource("PosterMenu");
        menu.DataContext = vm;
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = 80;
        void Closed(object? s, RoutedEventArgs e)
        {
            menu.Closed -= Closed;
            // Back to the same row unless the menu opened something (an editor, a dialog) that took focus.
            Dispatcher.BeginInvoke(() =>
            {
                if (NoteOverlay.Visibility != Visibility.Visible && !OwnedWindows.OfType<Window>().Any(w => w.IsVisible) && PadNavigator.FocusOf(this) is not TextBox)
                    FocusRecent(_vm.Recent.FirstOrDefault(x => x.Id == vm.Id), part);
            }, DispatcherPriority.Loaded);
        }
        menu.Closed += Closed;
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(() => menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsVisible && m.IsEnabled)?.Focus(), DispatcherPriority.Loaded);
        Log.Info($"Game menu for '{vm}' opened from the Continue list with the controller");
    }

    /// <summary>v1.18 X on a Play Next row (Desktop): the game's menu beside the row; focus returns to the same row button.</summary>
    private void OpenQueueMenuByPad(PlayNextRowViewModel row, string part)
    {
        if (row.Entry is not { } vm) { _vm.SetStatus($"\"{row.Title}\" is no longer in your library; only Remove applies."); return; }
        if (QueuePart(row.Id, "qshow") is not { } anchor) return;
        var menu = (ContextMenu)FindResource("PosterMenu");
        menu.DataContext = vm;
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = 60;
        void Closed(object? s, RoutedEventArgs e)
        {
            menu.Closed -= Closed;
            Dispatcher.BeginInvoke(() =>
            {
                if (NoteOverlay.Visibility != Visibility.Visible && !PickerShown && !OwnedWindows.OfType<Window>().Any(w => w.IsVisible)
                    && PadNavigator.FocusOf(this) is not TextBox)
                    FocusQueue(_queue.Contains(row.Id) ? row.Id : _queue.Items.FirstOrDefault()?.Id, part);
            }, DispatcherPriority.Loaded);
        }
        menu.Closed += Closed;
        menu.IsOpen = true;
        Dispatcher.BeginInvoke(() => menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.IsVisible && m.IsEnabled)?.Focus(), DispatcherPriority.Loaded);
        Log.Info($"Game menu for '{vm}' opened from Play Next with the controller");
    }

    /// <summary>A button of a Continue row (Tag show / play / note / status).</summary>
    private FrameworkElement? RecentPart(EntryViewModel vm, string part)
    {
        if (RecentList.ItemContainerGenerator.ContainerFromItem(vm) is not DependencyObject row)
        {
            RecentList.UpdateLayout();
            if (RecentList.ItemContainerGenerator.ContainerFromItem(vm) is not DependencyObject again) return null;
            row = again;
        }
        return PadNavigator.Collect(row, null).FirstOrDefault(b => b.Tag as string == part);
    }

    /// <summary>Focus a Continue row's button (default: the selected game's row if listed, else the first row).</summary>
    private bool FocusRecent(EntryViewModel? vm, string? part = "play")
    {
        if (_vm.Recent.Count == 0) return false;
        vm = vm is not null && _vm.Recent.Contains(vm) ? vm : _vm.Selected is { } s && _vm.Recent.Contains(s) ? s : _vm.Recent[0];
        var target = RecentPart(vm, part ?? "play") ?? RecentPart(vm, "play");
        if (target is null) { Log.Warn($"Continue: no row button found for '{vm}' (list visible {RecentList.IsVisible})"); return false; }
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        PadNavigator.SetFocus(target);
        _recentFocus = (vm.Id, target.Tag as string ?? "play");
        _coverFocusWanted = false;
        if (_pad.PadMode) EnsureVisibleInPage(target);
        return true;
    }

    /// <summary>Focus a cover (default: the selected game if it's on the shelf, else the first) and scroll it into view.</summary>
    private bool FocusCover(EntryViewModel? vm)
    {
        if (_vm.Page == LibraryPage.WantToRead) return FocusWantCard(null); // v1.23: the selected saved work's poster
        if (_vm.Page == LibraryPage.Continue)
        {
            if (FocusRecent(vm)) return true;
            if (_vm.PlayNext.Count > 0 && FocusQueue(null, "qplay")) return true; // v1.18: nothing played yet, but games are queued
            PadNavigator.Move(this, NavCommand.Down, IsCaptionButton); // empty Continue tab: the first control
            return false;
        }
        var shown = _vm.View.Cast<EntryViewModel>().ToList();
        if (shown.Count == 0)
        {
            // Empty shelf (search, filter, nothing played): land on the first control instead.
            PadNavigator.Move(this, NavCommand.Down, IsCaptionButton);
            return false;
        }
        vm = vm is not null && shown.Contains(vm) ? vm : _vm.Selected is { } s && shown.Contains(s) ? s : shown[0];
        if (Library.ItemContainerGenerator.ContainerFromItem(vm) is not ListBoxItem item)
        {
            Library.UpdateLayout();
            if (Library.ItemContainerGenerator.ContainerFromItem(vm) is not ListBoxItem again) return false;
            item = again;
        }
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        PadNavigator.SetFocus(item);
        _focusedCoverId = vm.Id;
        _coverFocusWanted = true;
        if (_pad.PadMode) EnsureVisibleInPage(item);
        return true;
    }

    /// <summary>Scroll the page so a control is in view with some room around it (the banner's controls bring the banner back).</summary>
    /// <remarks>
    /// v1.15: the page glides there (<see cref="SmoothScroller"/>) and moves only as far as needed. Positions are worked out from
    /// where the page is heading, so quick presses during a motion add up instead of fighting it.
    /// </remarks>
    private void EnsureVisibleInPage(FrameworkElement el)
    {
        if (!PageScroll.IsAncestorOf(el) || PageScroll.ViewportHeight <= 0) return;
        if (HeroHost.IsAncestorOf(el)) { _smooth.ScrollTo(0); return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (!PageScroll.IsAncestorOf(el)) return;
            double top;
            try { top = el.TransformToAncestor(PageScroll).Transform(new Point()).Y; }
            catch (InvalidOperationException) { return; }
            double heading = _smooth.Target;
            double topThere = top - (heading - PageScroll.VerticalOffset); // where it will be once the page arrives
            double target = ShelfRevealMath.TargetOffset(heading, topThere, el.ActualHeight, PageScroll.ViewportHeight, margin: 36);
            if (Math.Abs(target - heading) > 0.5) _smooth.ScrollTo(target);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The shelf re-sorted or re-filtered (a launch moved a game under Last played, a filter changed): its covers are re-created,
    /// so put focus back on the same game (or the selected one) if focus was on a cover.
    /// </summary>
    private void QueueRefocusCover()
    {
        if (!_coverFocusWanted) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_coverFocusWanted || _focusedCoverId is not Guid id) return;
            var now = PadNavigator.FocusOf(this);
            if (now is ListBoxItem { DataContext: EntryViewModel f } && f.Id == id) return;
            if (now is FrameworkElement other && IsAncestorOf(other) && other is not ListBox && other is not ListBoxItem) return;
            if (OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return; // never take focus from an open dialog
            if (NoteOverlay.Visibility == Visibility.Visible) return;
            if (_vm.Page != LibraryPage.Library) return;
            var vm = _vm.Entries.FirstOrDefault(x => x.Id == id);
            if (vm is null || !_vm.View.Contains(vm))
            {
                // v1.15: the focused game was filtered away. With the controller, focus moves to a cover that is still shown
                // (the selected one, else the first) instead of staying on a cover that no longer exists.
                if (_pad.PadMode && FocusCover(null)) Log.Info($"Focused cover was filtered out; focus moved to '{_vm.Selected}'");
                return;
            }
            if (FocusCover(vm)) Log.Info($"Focus kept on '{vm}' after the shelf changed");
        }, DispatcherPriority.Loaded);
    }

    // ---------- Returning from a game ----------

    /// <summary>Where the user was when they launched a game: restored after a failed launch or a confirmed exit.</summary>
    private sealed record ReturnContext(Guid EntryId, string Title, LibraryPage Page, Guid? SelectedId, double ScrollOffset,
        Guid? FocusedCoverId, string? FocusedName, string Origin, int? SteamAppId)
    {
        /// <summary>v1.15: the focused Continue row button (Tag), when focus was on the Continue list.</summary>
        public string? RecentPart { get; init; }
        /// <summary>v1.18: the focused Play Next row button (Tag), when focus was on the queue (row id in FocusedCoverId).</summary>
        public string? QueuePart { get; init; }
        /// <summary>v1.16: launched from TV Mode: its page and the focused control (game id + Tag) come back.</summary>
        public bool Tv { get; init; }
        public LibraryPage TvPage { get; init; }
        public (Guid? Id, string Part)? TvFocus { get; init; }
        public ReturnWatch Watch { get; } = new();
        public bool Tracked { get; set; }
        /// <summary>Tick count when the game's processes were first seen gone (null while it runs).</summary>
        public uint? GoneTick { get; set; }
        /// <summary>v1.60.1: the page and focus were already restored when the game was seen gone with the launcher in front.</summary>
        public bool Resumed { get; set; }
    }

    private ReturnContext? _awaiting;
    private DispatcherTimer? _returnTimer;

    private ReturnContext CaptureReturnContext(EntryViewModel vm, string origin)
    {
        if (_tv)
            return new ReturnContext(vm.Id, vm.Title, _vm.Page, _vm.Selected?.Id, PageScroll.VerticalOffset, null, null, origin, vm.IsSteam ? vm.Model.SteamAppId : null)
            {
                Tv = true, TvPage = _tvPage,
                TvFocus = TvFocusKey() is { Id: not null } k ? k : (vm.Id, _tvPage == LibraryPage.Continue ? "play" : "cover"),
            };
        var focus = PadNavigator.FocusOf(this);
        if (focus is FrameworkElement { DataContext: EntryViewModel rf, Tag: string rp } re && RecentList.IsAncestorOf(re))
            return new ReturnContext(vm.Id, vm.Title, _vm.Page, _vm.Selected?.Id, PageScroll.VerticalOffset, rf.Id, null, origin,
                vm.IsSteam ? vm.Model.SteamAppId : null) { RecentPart = rp };
        if (focus is FrameworkElement { DataContext: PlayNextRowViewModel qr, Tag: string qp } qe && PlayNextList.IsAncestorOf(qe))
            return new ReturnContext(vm.Id, vm.Title, _vm.Page, _vm.Selected?.Id, PageScroll.VerticalOffset, qr.Id, null, origin,
                vm.IsSteam ? vm.Model.SteamAppId : null) { QueuePart = qp };
        Guid? cover = focus is ListBoxItem { DataContext: EntryViewModel f } ? f.Id
            : _coverFocusWanted ? _focusedCoverId : null;
        string? name = cover is null && focus is FrameworkElement { Name.Length: > 0 } fe && IsAncestorOf(fe) ? fe.Name : null;
        if (cover is null && name is null && origin.Contains("menu")) cover = vm.Id; // launched from a cover's menu
        return new ReturnContext(vm.Id, vm.Title, _vm.Page, _vm.Selected?.Id, PageScroll.VerticalOffset, cover, name, origin,
            vm.IsSteam ? vm.Model.SteamAppId : null);
    }

    /// <summary>The launch was handed off: watch the foreground until the game ends, and make held buttons inert.</summary>
    private void BeginAwaitReturn(ReturnContext ctx, bool tracked)
    {
        ctx.Tracked = tracked;
        _awaiting = ctx;
        BeginFocusWatch(); // v1.38
        _pad.Disarm();
        _returnTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => WatchForeground(), Dispatcher);
        _returnTimer.Start();
        Log.Info($"Return: waiting for '{ctx.Title}' to close ({(tracked ? "process tracking" : "Steam RunningAppID only")}; return to launcher {(S.Settings.ReturnToLauncherOnExit ? "on" : "off")}; from {ctx.Origin}, page {ctx.Page}, scroll {ctx.ScrollOffset:0})");
    }

    private void WatchForeground()
    {
        if (_awaiting is not { } ctx) { _returnTimer?.Stop(); return; }
        var session = AwaitedSession(ctx);
        bool alive = session is not null ? !session.HasEnded && session.Tracker.TrackedPids.Count > 0
            : ctx.SteamAppId is int app && SteamLauncher.GetRunningAppId() == app;
        SampleFocus("watch"); // v1.38: judge focus and stacking, act, log changes
        WatchOverlay(); // v1.60.1
        // v1.38: a game whose window has closed is no longer "running" for the return decision, even while its processes take
        // a few more seconds to go: the window that comes to the front then was put there by the game closing, not chosen by
        // the user, and the launcher wasn't "used during the game".
        bool playing = alive && _arbiter?.WindowGoneAt is null;
        ctx.Watch.Tick(WindowActivation.Classify(session?.Tracker.TrackedPids), playing, 0.25);
        if (alive) ctx.GoneTick = null; // (unchanged: keyboard/mouse input counts from when the processes are gone)
        else if (ctx.GoneTick is null && (session is null || session.Tracker.IsConfirmed)) ctx.GoneTick = (uint)Environment.TickCount;
    }

    /// <summary>A launch failed before handing off: stay on the same page and game with focus where it was.</summary>
    private void RestoreAfterFailedLaunch(ReturnContext ctx)
    {
        Log.Info($"Return: launch of '{ctx.Title}' failed; restoring the selection and focus");
        RestoreContext(ctx);
        _pad.Disarm();
    }

    /// <summary>A tracked session ended (UI thread). Only a confirmed exit brings VN Library back.</summary>
    private void OnGameEnded(Guid entryId, GameExitKind kind, string how)
    {
        // v1.23 Phase 5A: a confirmed exit may have written a save; the save section re-reads (off the UI thread).
        if (kind == GameExitKind.Confirmed) OnConfirmedExitForSaves(entryId, how);
        ActivityEnded(entryId, $"{kind}, {how}"); // v1.60
        if (_awaiting is not { } ctx || ctx.EntryId != entryId) return;
        _awaiting = null;
        _returnTimer?.Stop();
        EndFocusWatch($"{kind}, {how}"); // v1.38
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == entryId);
        string title = vm?.Title ?? ctx.Title;
        var owner = WindowActivation.Classify(null);
        WindowActivation.LogForeground($"Return: '{title}' ended ({kind}, {how})");
        switch (kind)
        {
            case GameExitKind.NeverStarted:
                Log.Info("Return: the game never started; nothing to return from");
                return;
            case GameExitKind.Unconfirmed:
                _vm.SetStatus($"\"{title}\" exited after a few seconds without showing a window. If it starts the game through another program, set Tracked executable in Edit so VN Library can follow it.", error: true);
                RestoreContext(ctx);
                return;
        }

        uint gone = ctx.GoneTick ?? (uint)Environment.TickCount;
        bool typedElsewhere = ReturnPolicy.TickAfter(WindowActivation.LastInputTick(), gone + 300);
        var action = ReturnPolicy.Decide(S.Settings.ReturnToLauncherOnExit, kind, ctx.Watch.UserBusyElsewhere, owner, typedElsewhere);
        Log.Info($"Return: decision {action} (setting {(S.Settings.ReturnToLauncherOnExit ? "on" : "off")}, front {owner}, busy elsewhere during the game {ctx.Watch.UserBusyElsewhere}, keyboard/mouse input since the game closed {typedElsewhere})");
        bool userMoved = _vm.Page != ctx.Page || _vm.Selected?.Id != ctx.SelectedId;
        if (ctx.Resumed)
            Log.Info("Return: page and focus were restored when the game was seen gone; the controller has been working since (not restored again)");
        else if (ctx.Watch.LauncherUsedDuringGame && userMoved)
            Log.Info("Return: VN Library was used while the game ran and the page or selection changed; keeping the current view");
        else
            RestoreContext(ctx);
        if (!ctx.Resumed) _pad.Disarm();
        switch (action)
        {
            case ReturnAction.Activate:
                bool ok = WindowActivation.Activate(this);
                Log.Info($"Return: brought VN Library to the front: {(ok ? "yes" : "no (taskbar button flashes instead)")}");
                _vm.SetStatus($"\"{title}\" closed. Welcome back.");
                break;
            case ReturnAction.StayBehind:
                WindowActivation.Flash(this);
                Log.Info("Return: another app is in use; VN Library stays behind it (taskbar button flashes)");
                _vm.SetStatus($"\"{title}\" closed. VN Library stayed in the background because you were using another app.");
                break;
            default:
                _vm.SetStatus($"\"{title}\" closed.");
                Log.Info(S.Settings.ReturnToLauncherOnExit ? "Return: VN Library is already in front" : "Return: Return to launcher is off; VN Library stays where it is");
                break;
        }
    }

    private void RestoreContext(ReturnContext ctx)
    {
        if (ctx.Tv) { RestoreTvContext(ctx); return; }
        if (_tv) { Dispatcher.BeginInvoke(EnsureTvFocus, DispatcherPriority.Loaded); return; } // TV Mode was turned on meanwhile
        if (_vm.Page != ctx.Page) _vm.Page = ctx.Page;
        if (ctx.SelectedId is Guid sid && _vm.Entries.FirstOrDefault(x => x.Id == sid) is { } sel && !ReferenceEquals(_vm.Selected, sel)) _vm.Selected = sel;
        Dispatcher.BeginInvoke(() =>
        {
            _smooth.JumpTo(ctx.ScrollOffset);
            Dispatcher.BeginInvoke(() =>
            {
                // The note editor is open (the user opened it while the game ran): leave its focus alone.
                if (NoteOverlay.Visibility == Visibility.Visible) { Log.Info("Return: the note editor is open; focus left in it"); return; }
                bool focused = false;
                if (ctx.RecentPart is { } part && _vm.Page == LibraryPage.Continue)
                    focused = FocusRecent(_vm.Entries.FirstOrDefault(x => x.Id == ctx.FocusedCoverId), part);
                else if (ctx.QueuePart is { } qpart && _vm.Page == LibraryPage.Continue)
                    focused = FocusQueue(ctx.FocusedCoverId, qpart); // v1.18: the same Play Next row (the queue is unchanged by the launch)
                else if (ctx.FocusedCoverId is Guid id && _vm.Entries.FirstOrDefault(x => x.Id == id) is { } cover && _vm.View.Contains(cover))
                {
                    focused = FocusCover(cover);
                    if (focused && Library.ItemContainerGenerator.ContainerFromItem(cover) is ListBoxItem li) EnsureVisibleInPage(li); // it may have moved
                }
                else if (ctx.FocusedName is { } name && FindName(name) is FrameworkElement { IsVisible: true } el)
                {
                    PadNavigator.SetFocus(el);
                    focused = true;
                }
                if (!focused) FocusCover(null);
                Log.Info($"Return: restored page {_vm.Page}, scroll {PageScroll.VerticalOffset:0}, selection '{_vm.Selected}', focus {PadNavigator.DescribeFocus(this)}");
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// v1.16: back from a game launched in TV Mode: TV Mode on the same display (re-fitted, in case the game changed the display
    /// mode), the same page and the same game's control focused. If the user left TV Mode while the game ran, that choice stands.
    /// </summary>
    private void RestoreTvContext(ReturnContext ctx)
    {
        if (ctx.SelectedId is Guid sid && _vm.Entries.FirstOrDefault(x => x.Id == sid) is { } sel && !ReferenceEquals(_vm.Selected, sel)) _vm.Selected = sel;
        if (!_tv)
        {
            if (ctx.Watch.LauncherUsedDuringGame)
            {
                Log.Info("Return: TV Mode was left while the game ran; staying in Desktop Mode");
                Dispatcher.BeginInvoke(() => FocusCover(null), DispatcherPriority.Loaded);
                return;
            }
            EnterTvMode("return from game", () => ApplyTvContext(ctx));
            return;
        }
        FitTvToMonitor("restoring after the launch");
        RefreshTvLists(null);
        Dispatcher.BeginInvoke(() => ApplyTvContext(ctx), DispatcherPriority.Loaded);
    }

    private void ApplyTvContext(ReturnContext ctx)
    {
        if (!_tv) return;
        if (NoteOverlay.Visibility == Visibility.Visible) { Log.Info("Return: the note editor is open; focus left in it"); return; }
        // v1.45 Game Shelf: back where Play was pressed (Game Details, or the Want to play / Discover page)
        if (GsDetailsOpen) { FocusGdAction("gda-play"); Log.Info($"Return: Game Details still open; focus {PadNavigator.DescribeFocus(this)}"); return; }
        if (GsPageShown) { GsRestoreFocus(null); Log.Info($"Return: Game Shelf page; focus {PadNavigator.DescribeFocus(this)}"); return; }
        ShowTvPage(ctx.TvPage);
        var k = ctx.TvFocus;
        if (k is { Id: Guid id, Part: var p } && !p.StartsWith('q')) FocusTvGame(_vm.Entries.FirstOrDefault(x => x.Id == id), p);
        else RestoreTvFocus(k);
        Log.Info($"Return: TV Mode restored on {_tvPage}, selection '{_vm.Selected}', focus {PadNavigator.DescribeFocus(this)}");
    }
}
