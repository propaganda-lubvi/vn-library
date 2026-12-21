using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.25 screenshot actions for My screenshots and VNDB screenshots: Copy image (the picture itself, for a chat or an editor) and
/// Save image as… (a copy of the original file: same format and resolution). VNDB pictures come from the screenshot cache; only
/// the chosen image is fetched, and only when an action needs it (they're already filtered by the content setting). Cached and
/// local pictures work offline. Details: right click (Desktop) or X on a focused thumbnail (TV); the viewer: a bottom toolbar
/// (Y / H hides it and the hints for a clean view). Share is not offered: this build has no reliable path to the Windows share UI.
/// </summary>
public partial class MainWindow
{
    /// <summary>The original file for a picture: a local screenshot's own file, or the full-size VNDB image (cached, else fetched now).</summary>
    private async Task<string?> ShotFile(ViewerItem item, Action<string>? progress)
    {
        if (item.File is { } af) return File.Exists(af) ? af : null; // v1.56 My Artwork: the original kept file
        if (item.Personal is { } p) return File.Exists(p.Path) ? p.Path : null;
        if (item.Vndb is not { } v) return null;
        if (S.Screenshots.TryGet(v.Url) is { } hit) return hit;
        progress?.Invoke("Getting the full-size image from VNDB…");
        return await S.Screenshots.GetAsync(v.Url);
    }

    /// <summary>Part of the suggested file name: local pictures by their time, VNDB ones by their number and file (unique per picture).</summary>
    private static string ShotLabel(ViewerItem item) => item.File is { } af ? $"My Artwork {Path.GetFileNameWithoutExtension(af)}" : item.Personal is { } p
        ? $"{(p.FromSteam ? "Steam screenshot" : "VN Library capture")} {p.TakenUtc.ToLocalTime():yyyy-MM-dd HH.mm.ss}"
        : $"VNDB screenshot {Path.GetFileNameWithoutExtension(new Uri(item.Vndb!.Url).AbsolutePath)}";

    private bool _shotBusy;

    /// <summary>Copy image: the full picture on the clipboard (plus the file, for apps that paste files).</summary>
    private async void CopyShot(ViewerItem item, string how)
    {
        if (_shotBusy) return;
        _shotBusy = true;
        try
        {
            var path = await ShotFile(item, msg => _vm.SetStatus(msg));
            if (path is null) { _vm.SetStatus("Couldn't get this picture. You may be offline: try again when you're connected.", error: true); Log.Warn($"Copy image ({how}): no file"); return; }
            var bmp = await Task.Run(() => Art.Load(path, 0));
            if (bmp is null) { _vm.SetStatus("Couldn't read this picture.", error: true); return; }
            var where = await ClipboardSink.SetImageAsync(bmp, path, S.Paths.Root); // v1.26: test runs never touch the real clipboard
            _vm.SetStatus("Image copied.");
            Log.Info($"Copy image ({how}): {bmp.PixelWidth}x{bmp.PixelHeight} from {Path.GetFileName(path)} ({where})");
        }
        catch (Exception ex) { Log.Warn($"Copy image failed: {ex.Message}"); _vm.SetStatus("Couldn't copy the picture. Try again.", error: true); }
        finally { _shotBusy = false; }
    }

    /// <summary>Save image as…: a copy of the original file where the user chooses (same format and resolution).</summary>
    private async void SaveShotAs(ViewerItem item, string how, string title)
    {
        if (_shotBusy) return;
        _shotBusy = true;
        try
        {
            var path = await ShotFile(item, msg => _vm.SetStatus(msg));
            if (path is null) { _vm.SetStatus("Couldn't get this picture. You may be offline: try again when you're connected.", error: true); Log.Warn($"Save image ({how}): no file"); return; }
            string ext = Path.GetExtension(path) is { Length: > 1 } e ? e : ".png";
            string name = SafeFileName($"{title} - {ShotLabel(item)}") + ext;
            string? dest;
            if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_SAVE_AS") is { Length: > 0 } debugDir)
                dest = Path.Combine(debugDir, name); // verification: no dialog
            else
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Save image as", FileName = name, DefaultExt = ext, AddExtension = true, OverwritePrompt = true,
                    Filter = $"{ext.TrimStart('.').ToUpperInvariant()} image|*{ext}|All files|*.*",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                };
                dest = dlg.ShowDialog(this) == true ? dlg.FileName : null;
            }
            if (dest is null) { Log.Info($"Save image ({how}): cancelled"); return; }
            await Task.Run(() => File.Copy(path, dest, overwrite: true));
            _vm.SetStatus($"Saved {Path.GetFileName(dest)}.");
            Log.Info($"Save image ({how}): {Path.GetFileName(path)} → {dest}");
        }
        catch (Exception ex) { Log.Warn($"Save image failed: {ex.Message}"); _vm.SetStatus("Couldn't save the picture there. Choose another folder.", error: true); }
        finally { _shotBusy = false; }
    }

    private static string SafeFileName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }

    // ---------- Viewer: toolbar and clean view ----------

    private bool _viewerClean;
    private ViewerItem? CurrentViewerItem => _viewerItems.Count > 0 ? _viewerItems[Math.Clamp(_viewerIndex, 0, _viewerItems.Count - 1)] : null;

    /// <summary>The viewer's title for file names: the edition, or the saved work.</summary>
    private string ViewerTitle => _viewerEntryId != Guid.Empty && _vm.Entries.FirstOrDefault(x => x.Id == _viewerEntryId) is { } vm ? vm.Title : _want?.Title ?? "Screenshot";

    private void ViewerCopy_Click(object sender, RoutedEventArgs e) { if (CurrentViewerItem is { } i) CopyShot(i, "viewer"); }
    private void ViewerSave_Click(object sender, RoutedEventArgs e) { if (CurrentViewerItem is { } i) SaveShotAs(i, "viewer", ViewerTitle); }
    private void ViewerHide_Click(object sender, RoutedEventArgs e) => SetViewerClean(!_viewerClean);

    /// <summary>Clean view: only the picture (previous / next / exit keep working); the toolbar comes back on the same picture.</summary>
    private void SetViewerClean(bool clean)
    {
        _viewerClean = clean;
        var v = clean ? Visibility.Hidden : Visibility.Visible;
        ViewerToolbar.Visibility = v;
        ViewerCaption.Visibility = v;
        ViewerPrev.Visibility = ViewerNext.Visibility = ViewerClose.Visibility = v;
        if (!clean && _viewerEntryId != Guid.Empty && _viewerArtActions is null) ViewerSetBanner.Visibility = Visibility.Visible;
        else if (clean) ViewerSetBanner.Visibility = Visibility.Hidden;
        if (_tv) { TvHints.Visibility = clean ? Visibility.Hidden : Visibility.Visible; QueueTvHints(); }
        FitViewerImage();
        if (!clean && !ViewerToolbar.IsKeyboardFocusWithin) ViewerClose.Focus();
        Log.Info($"Viewer: controls {(clean ? "hidden" : "shown")}");
    }

    /// <summary>Called when the viewer opens: controls shown, toolbar sized for TV.</summary>
    private void ResetViewerChrome()
    {
        if (_viewerClean) SetViewerClean(false);
        double s = _tv ? Math.Max(1, TvScale.ScaleX * 1.35) : 1;
        ViewerToolbar.LayoutTransform = s == 1 ? Transform.Identity : new ScaleTransform(s, s);
        ViewerToolbar.Margin = new Thickness(0, 0, 0, _tv ? 64 * s : 58);
        FitViewerImage();
    }

    /// <summary>The picture never sits under the toolbar: room is kept below it while controls show; clean view uses it all.</summary>
    private void FitViewerImage()
    {
        double s = _tv ? Math.Max(1, TvScale.ScaleX * 1.35) : 1;
        ViewerImageHost.Margin = _viewerClean ? new Thickness(24, 24, 24, 24) : new Thickness(96, 64, 96, ViewerToolbar.Margin.Bottom + 60 * s + 14);
    }

    /// <summary>Controller in the viewer: Left / Right step pictures (or move along the toolbar once it has focus), Down goes to the
    /// toolbar, Up back to the picture, A presses, Y hides / shows the controls, B / X close.</summary>
    private void HandleViewerPad(NavCommand cmd)
    {
        bool inBar = ViewerToolbar.IsKeyboardFocusWithin || (PadNavigator.FocusOf(this) is FrameworkElement f0 && ViewerToolbar.IsAncestorOf(f0));
        switch (cmd)
        {
            case NavCommand.Details: SetViewerClean(!_viewerClean); break;
            case NavCommand.Menu when _viewerArtActions is not null: OpenViewerArtActions("X"); break; // v1.56 My Artwork: picture actions
            case NavCommand.Menu when ViewerArtwork.Visibility == Visibility.Visible && !_viewerClean: _ = OpenShotArtworkActions("X"); break; // v1.59 screenshot: artwork actions
            case NavCommand.Back or NavCommand.Menu:
                if (_viewerClean) { SetViewerClean(false); break; } // B in clean view: controls first (exit stays one more B)
                CloseOverlays(); break;
            case NavCommand.Down when !_viewerClean:
                PadNavigator.SetFocus(ViewerCopy); break;
            case NavCommand.Up when inBar:
                PadNavigator.SetFocus(ViewerClose); break;
            case NavCommand.Left or NavCommand.Right when inBar:
                PadNavigator.Move(ViewerToolbar, cmd, null); break;
            case NavCommand.Left: StepViewer(-1); break;
            case NavCommand.Right: StepViewer(+1); break;
            case NavCommand.Accept when inBar && PadNavigator.FocusOf(this) is FrameworkElement fb: PadNavigator.Activate(fb); break;
        }
        if (_tv) QueueTvHints();
    }

    /// <summary>Viewer keys: H hides / shows the controls, Ctrl+C copies, Ctrl+S saves (F12 keeps its capture job).</summary>
    private bool ViewerKey(KeyEventArgs e)
    {
        if (e.Key == Key.H && Mods == ModifierKeys.None) { SetViewerClean(!_viewerClean); return true; }
        if (e.Key == Key.C && Mods == ModifierKeys.Control && CurrentViewerItem is { } c) { CopyShot(c, "Ctrl+C"); return true; }
        if (e.Key == Key.S && Mods == ModifierKeys.Control && CurrentViewerItem is { } s) { SaveShotAs(s, "Ctrl+S", ViewerTitle); return true; }
        if (e.Key == Key.Escape && _viewerClean) { SetViewerClean(false); return true; }
        return false;
    }

    // ---------- Details thumbnails: an in-app menu tied to the exact thumbnail ----------

    private ViewerItem? ShotItemOf(FrameworkElement? f) => f?.DataContext switch
    {
        ShotItem s => new ViewerItem(s.Image, s.Personal),
        TvShot t when TvDetails.DataContext is EntryViewModel vm => t.Personal
            ? vm.Personal.ElementAtOrDefault(t.Index) is { } ps ? new ViewerItem(null, ps) : null
            : vm.Gallery.ElementAtOrDefault(t.Index) is { } gs ? new ViewerItem(gs, null) : null,
        _ => null,
    };

    /// <summary>TV: X on a focused Details thumbnail. A still opens the picture.</summary>
    private void OpenTvShotSheet(FrameworkElement thumb)
    {
        if (ShotItemOf(thumb) is not { } item) return;
        int index = thumb.DataContext is TvShot ts ? ts.Index : (thumb.DataContext as ShotItem)?.Index ?? 0;
        string title = _vm.Selected?.Title ?? "Screenshot";
        bool offline = item.Vndb is { } v && S.Screenshots.TryGet(v.Url) is null;
        var rows = new List<SheetRow>
        {
            new(null, false, "Open", false, "Open picture", () => PadNavigator.Activate(thumb)) { Glyph = "", Primary = true, Key = "open" },
            new(null, false, "Copy image", false, "Copy image", () => CopyShot(item, "TV thumbnail")) { Glyph = "", Key = "copy", Note = offline ? "downloads it" : "" },
            new(null, false, "Save image as…", false, "Save image as", () => SaveShotAs(item, "TV thumbnail", title)) { Glyph = "", Key = "save" },
        };
        V7AddDeleteRow(rows, thumb, item); // v1.77 my own screenshots: Delete screenshot… (asks first)
        var (sheetTitle, sheetSub) = V8ShotSheetHead(item, title, index); // v1.78 Steam's or VN Library's picture
        OpenTvSheet(sheetTitle, sheetSub, rows, thumb, "screenshot actions", width: 620);
    }

    /// <summary>Desktop: right click on a Details thumbnail.</summary>
    private void Shot_PreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement thumb || ShotItemOf(thumb) is null) return;
        e.Handled = true;
        OpenShotMenu(thumb, atPointer: true, "right click");
    }

    /// <summary>The thumbnail's menu: Open, Copy image, Save image as… (right click at the pointer; the Menu key / Shift+F10 below it).</summary>
    private void OpenShotMenu(FrameworkElement thumb, bool atPointer, string how)
    {
        if (ShotItemOf(thumb) is not { } item) return;
        string title = _vm.Selected?.Title ?? "Screenshot";
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = thumb, Placement = atPointer ? PlacementMode.MousePoint : PlacementMode.Bottom };
        menu.Items.Add(Item("Open", "", () => (thumb as Button)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Copy image", "", () => CopyShot(item, how)));
        menu.Items.Add(Item("Save image as…", "", () => SaveShotAs(item, how, title)));
        menu.Opened += (_, _) => { AnimateMenuIn(menu); if (!atPointer && menu.Items.OfType<MenuItem>().FirstOrDefault() is { } first) first.Focus(); };
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(() => { if (thumb.IsVisible && !OverlayOpen && Keyboard.FocusedElement is not MenuItem) thumb.Focus(); }, DispatcherPriority.Loaded);
        menu.IsOpen = true;
        Log.Info($"Screenshot menu ({how}) on thumbnail {(thumb.DataContext as ShotItem)?.Index}");
    }

    /// <summary>v1.26 Desktop keys on a focused Details thumbnail: Menu key / Shift+F10 = its menu, Ctrl+C = Copy image, Ctrl+S = Save image as….</summary>
    private bool ShotThumbKey(KeyEventArgs e)
    {
        if (_tv || Keyboard.FocusedElement is not Button { DataContext: ShotItem } thumb || ShotItemOf(thumb) is not { } item) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Apps || (key == Key.F10 && Mods == ModifierKeys.Shift)) { OpenShotMenu(thumb, atPointer: false, key == Key.Apps ? "Menu key" : "Shift+F10"); return true; }
        if (key == Key.C && Mods == ModifierKeys.Control) { CopyShot(item, "Ctrl+C on thumbnail"); return true; }
        if (key == Key.S && Mods == ModifierKeys.Control) { SaveShotAs(item, "Ctrl+S on thumbnail", _vm.Selected?.Title ?? "Screenshot"); return true; }
        return false;
    }

    // ---------- v1.26 verification: key chords (posted keys can't carry Ctrl / Shift) ----------

    /// <summary>Modifiers for key handling: the keyboard's, or a verification hook's simulated chord.</summary>
    private ModifierKeys Mods => _debugMods ?? Keyboard.Modifiers;
    private ModifierKeys? _debugMods;

    /// <summary>Verification hook (VNLIBRARY_DEBUG_WINDOW only): WM_APP+0x5A, wParam = virtual key, lParam = modifiers
    /// (1 Ctrl, 2 Shift, 4 Alt) runs the window's key handling as if that chord were pressed. wParam 2 (VK_RBUTTON) = a right
    /// click on the focused Details thumbnail (the same handler as the mouse).</summary>
    private IntPtr ChordHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x8000 + 0x5A) return IntPtr.Zero;
        handled = true;
        int vk = (int)wParam, m = (int)lParam;
        Dispatcher.BeginInvoke(() =>
        {
            if (vk == 2)
            {
                if (Keyboard.FocusedElement is FrameworkElement { DataContext: ShotItem } t) OpenShotMenu(t, atPointer: false, "right click (debug)");
                else Log.Warn("Chord hook: right click needs a focused thumbnail");
                return;
            }
            var mods = ((m & 1) != 0 ? ModifierKeys.Control : 0) | ((m & 2) != 0 ? ModifierKeys.Shift : 0) | ((m & 4) != 0 ? ModifierKeys.Alt : 0);
            var key = KeyInterop.KeyFromVirtualKey(vk);
            if (PresentationSource.FromVisual(this) is not { } src) return;
            _debugMods = mods;
            try
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                OnPreviewKeyDown(this, args);
                Log.Info($"Debug chord {mods}+{key}: {(args.Handled ? "handled" : "not handled")}");
            }
            finally { _debugMods = null; }
        }, DispatcherPriority.Input);
        return IntPtr.Zero;
    }

    private void InitShotActions()
    {
        if (DebugHooks) SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource)?.AddHook(ChordHook);
    }
}
