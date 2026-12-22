using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Launch;
using VNLibrary.Core.Models;
using VNLibrary.Core.Steam;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly DispatcherTimer _sessionTimer;
    private readonly Dictionary<int, DispatcherTimer> _steamWatches = new();
    /// <summary>Times confirmed sessions; see <see cref="PlaySessionClock"/>.</summary>
    private readonly PlaySessionClock _playClock = new();
    /// <summary>v1.15 smooth wheel and controller scrolling of the page.</summary>
    private SmoothScroller _smooth = null!;
    private AppServices S => App.Services;

    public MainWindow()
    {
#if DEBUG
        // v1.38.2 measurement only: VNLIBRARY_DEBUG_SCALING=Linear|LowQuality replaces HighQuality image scaling as elements load
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_SCALING") is { Length: > 0 } dsm && Enum.TryParse<BitmapScalingMode>(dsm, out var dmode))
            EventManager.RegisterClassHandler(typeof(FrameworkElement), LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is DependencyObject d && RenderOptions.GetBitmapScalingMode(d) is BitmapScalingMode.HighQuality) RenderOptions.SetBitmapScalingMode(d, dmode);
                if (s is Visual v) for (int i = 0; i < VisualTreeHelper.GetChildrenCount(v); i++)
                    if (VisualTreeHelper.GetChild(v, i) is DrawingVisual dv && RenderOptions.GetBitmapScalingMode(dv) is BitmapScalingMode.HighQuality) RenderOptions.SetBitmapScalingMode(dv, dmode);
            }), true);
#endif
        InitializeComponent();
        _vm.GamesWording = () => GamesActive; // v1.65 Game Shelf: built-in collections say Playing
        EntryViewModel.GamesShown = () => GamesActive; // v1.65 and a game's status caption
        PlayedText.SizeChanged += (_, _) => UpdatePlayLineSeparator(_vm?.Selected, _playLineW); // v1.28
        LastPlayedText.SizeChanged += (_, _) => UpdatePlayLineSeparator(_vm?.Selected, _playLineW);
        DarkWindow.Apply(this);
        // Gradient stops bind to tint brushes; point them at this window's animatable copies.
        foreach (var key in new[] { "HeroLeftShade", "HeroBottomShade", "HeroBottomFade", "StatusScrim" }) ThemeService.TrackGradient(Resources[key] as GradientBrush);
        ThemeService.TrackGradient(BaseLayer.Background as GradientBrush);
        ThemeService.TrackGradient(BgShade.Background as GradientBrush);
        // v1.12 Library backdrop: continues the banner's title shade and darkens toward the theme's base colour.
        foreach (var b in new[] { AmbientA, AmbientB }) { b.LeftShade = (Brush)Resources["HeroLeftShade"]; b.BaseColor = ThemeService.Map(BackdropBase); }
        ThemeService.Changed += () => Dispatcher.BeginInvoke(() => { foreach (var b in new[] { AmbientA, AmbientB }) b.BaseColor = ThemeService.Map(BackdropBase); });
        StatusText.SizeChanged += (_, e) => { if (e.HeightChanged) UpdateMainLayout(); };
        DataContext = _vm;
        _vm.TiltEnabled = S.Settings.TiltEnabled;
        _vm.PosterWidth = S.Settings.EffectivePosterWidth;
        _vm.ShelfPosterWidth = _vm.PosterWidth;
        _vm.ShowContinueBanner = S.Settings.ShowContinueBanner;
        _vm.Sort = S.Settings.LibrarySort;

        foreach (var e in S.Store.Load()) { var ev = new EntryViewModel(e); if (e.ParkedInWantUtc is not null) _wantParked.Add(ev); else _vm.Entries.Add(ev); } // v1.83.1 parked in Want to read
        InitWantParking(); // v1.83.1 games moved to Want to read (an orphan returns to Library)
        ScheduleDemoScan(); // v1.39 demo or full game (Steam's app cache, VNDB release type), for editions not checked yet
        // v1.13: the shelf shows only the games (filtered, sorted); adding is the top bar's + Add.
        Library.ItemsSource = _vm.View;
        // Columns beside the details follow the number of covers (a filter or a new edition changes it).
        ((System.Collections.Specialized.INotifyCollectionChanged)Library.Items).CollectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdateMainLayout, DispatcherPriority.Loaded);
        // Back to selected follows scrolling (cheap: one transform of the selected cover).
        PageScroll.ScrollChanged += (_, _) => UpdateBackToSelected();
        _smooth = new SmoothScroller(PageScroll);
        // v1.15: controller moves reveal the focused control with the same smooth motion (EnsureVisibleInPage), so the page's
        // own instant bring-into-view is skipped while the controller is in use.
        PageStack.RequestBringIntoView += (_, e) => { if (_pad is { PadMode: true }) e.Handled = true; };
        SearchHost.SizeChanged += (_, _) => CtrlFHint.Opacity = SearchHost.ActualWidth >= 250 ? 1 : 0;
        ((FrameworkElement)SearchHost.Parent).SizeChanged += (_, _) => FitTitleSearch(); // v1.26 narrow window / large text
        // v1.20: About follows the room in the details column (it changes when screenshots load or the shelf grows).
        SizeChangedEventHandler refit = (_, e) => { if (Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 2) Dispatcher.BeginInvoke(UpdateHeroText, DispatcherPriority.Background); };
        DetailsPanel.SizeChanged += refit;
        Library.SizeChanged += refit;
        // v1.20: the data folder is in Settings → Data; the status line (and TV Mode's footer) keeps to useful messages.
        _vm.SetStatus(_vm.IsEmpty ? "Your library is empty. Import from Steam or add a novel." : $"Loaded {_vm.CountText}.");
        Log.Info($"Data folder: {S.Paths.Root}");
        if (S.Settings.LastSelectedEntry is Guid last)
            _vm.Selected = _vm.Entries.FirstOrDefault(x => x.Id == last);
        _vm.Selected ??= _vm.View.Cast<EntryViewModel>().FirstOrDefault();
        foreach (var en in _vm.Entries) en.IsCurrent = ReferenceEquals(en, _vm.Selected);

        if (S.Settings.WindowWidth is double w && S.Settings.WindowHeight is double h && w >= MinWidth && h >= MinHeight)
        { Width = w; Height = h; }
        if (S.Settings.WindowMaximized) WindowState = WindowState.Maximized;
        ApplyDebugPlacement();

        _sessionTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => UpdateSessionUi(), Dispatcher);
        S.SessionChanged += () => Dispatcher.BeginInvoke(UpdateSessionUi);

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewTextInput += OskTextInput; // v1.25 physical keys while the on-screen keyboard is open
        Closing += (_, _) => { CloseOpenClocks("VN Library closed"); SaveWindowState(); Interlocked.Exchange(ref _trackOnly, null)?.Dispose(); };
        Loaded += (_, _) =>
        {
            // The page opens at the top (banner first); focusing the shelf must not scroll it.
            // v1.18: logical focus only while the window isn't active (a Win32 focus call would pull it to the front).
            Services.PadNavigator.SetFocus(Library);
            V80ApplyColorMode(); // v1.80 Light / Dark (the saved choice; Dark when there is none)
            _glassApplied = Glass;
            if (Glass) { Log.Info("Glass appearance on"); ApplyGlassChrome(); }
            UpdateHero();
            UpdateMainLayout();
        };
        SourceInitialized += (_, _) => { ApplyTransparency(); InitChrome(); };
        // "Played 5 min ago" labels stay current.
        _clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => { foreach (var e in _vm.Entries) e.RefreshTimes(); }, Dispatcher);
        _clock.Start();
        if (DryRunLaunch) Log.Info("VNLIBRARY_DEBUG_NO_LAUNCH is set: Play logs and records the launch without starting Steam or the game (no play time is counted).");
        _settingsSave = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) => { _settingsSave!.Stop(); S.SaveSettings(); }, Dispatcher);
        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.Selected):
                    if (_shotsHeldBy is { } held && !ReferenceEquals(held, _vm.Selected)) held.ReleaseShots(); // v1.57 only the selected title keeps decoded gallery tiles
                    _shotsHeldBy = _vm.Selected;
                    if (!GamesActive) LoadStoreFor(_vm.Selected, "selected"); // v1.58.1 Steam store data for a title VNDB has nothing for
                    foreach (var en in _vm.Entries) en.IsCurrent = ReferenceEquals(en, _vm.Selected);
                    // A search or filter hid the selected edition: show the first one still on the shelf instead of a blank area.
                    if (_vm.Selected is null && !_vm.IsEmpty)
                        Dispatcher.BeginInvoke(() => { if (_vm.Selected is null) _vm.Selected = _vm.View.Cast<EntryViewModel>().FirstOrDefault(); }, DispatcherPriority.Background);
                    CloseOverlays();
                    _languagesExpanded = false;
                    WatchSelectedGallery();
                    UpdateHero();
                    if (!_tv) UpdateHeroText();
                    // v1.67 the Desktop gallery's two tiles only when the Desktop view is shown: in TV Mode every poster selected decoded
                    // (and fetched) two screenshots for that hidden strip; TV Details has its own pictures. Loaded on leaving TV Mode.
                    if (!_tv) _vm.Selected?.EnsureShotsLoaded();
                    // v1.80 in TV Mode the Desktop gallery strip, its two decoded tiles and the hero text are hidden: the list is still
                    // read (TV Details uses it), the tiles and the text layout wait until TV Mode ends (1.79 decoded 3840x2160 captures
                    // and refitted the About text for every poster the TV selection passed)
                    _vm.Selected?.RefreshPersonal(decodeTiles: !_tv);
                    if (!_tv) UpdateGallery(selectionChanged: true); else _deskDeferred = true;
                    HiddenNotice.Visibility = Visibility.Collapsed;
                    QueueBackToSelected();
                    UpdateTvArtForSelection();
                    break;
                case nameof(MainViewModel.Featured):
                            break;
                case nameof(MainViewModel.HasActiveFilter):
                case nameof(MainViewModel.SearchText):
                    QueueBackToSelected();
                    break;
                case nameof(MainViewModel.Page):
                    QueueBackToSelected();
                    Dispatcher.BeginInvoke(UpdateMainLayout, DispatcherPriority.Loaded);
                    break;
                case nameof(MainViewModel.PosterWidth):
                    S.Settings.PosterWidth = _vm.PosterWidth;
                    _settingsSave.Stop(); _settingsSave.Start(); // saved shortly after the slider stops moving
                    UpdateMainLayout();
                    break;
                case nameof(MainViewModel.ShowContinueBanner):
                    S.Settings.ShowContinueBanner = _vm.ShowContinueBanner;
                    S.SaveSettings();
                    Log.Info($"Continue Playing banner {(_vm.ShowContinueBanner ? "shown" : "hidden")}");
                    break;
                case nameof(MainViewModel.Sort):
                    S.Settings.LibrarySort = _vm.Sort;
                    S.SaveSettings();
                    Log.Info($"Library sort: {_vm.SortLabel}");
                    QueueBackToSelected();
                    break;
                case nameof(MainViewModel.ShowContinueStrip):
                    Dispatcher.BeginInvoke(UpdateMainLayout, DispatcherPriority.Loaded);
                    break;
            }
        };
        _vm.Selected?.EnsureShotsLoaded();
        WatchSelectedGallery();
        _vm.Selected?.RefreshPersonal();
        Loaded += (_, _) => UpdateGallery(selectionChanged: true);
        Loaded += (_, _) => Dispatcher.BeginInvoke(ShowImportOutcome, DispatcherPriority.ApplicationIdle); // v1.26
        Loaded += (_, _) => Dispatcher.BeginInvoke(QueueWhatsNew, DispatcherPriority.ApplicationIdle); // v1.61.2 once per installed version
        // Steam (or another tool) may have added screenshots while VN Library was in the background.
        Activated += (_, _) => _vm.Selected?.RefreshPersonal();
        InitCapture();
        InitPad();
        WatchSlowOperations(); // v1.44 verification only (VNLIBRARY_DEBUG_SLOWOPS=1 with the debug window)
        InitFocus(); // v1.38
        InitIdle();  // v1.38
        HookWallOnly(); // v1.61.2
        InitTv();
        InitStick(); // v1.21 right-stick scrolling
        InitV121();  // v1.21 TV status sheet, TV Settings, Want to read
        InitShotActions(); // v1.26 verification chord hook
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Page) && _vm.Page != LibraryPage.Library) CloseDeskCollectionsPage(refocus: false); }; // v1.25
        InitWantPage(); // v1.23 Want to read as a page of this window
        InitPhoneInbox(); // v1.40 Add from phone (sync at start-up once connected)
        InitV127();     // v1.27 TV tabs, poster strips
        InitV172();     // v1.72 Want to read: flat page, cover grid, title panel
        InitSaves();    // v1.23 Phase 5A read-only save detection
        InitPlayNext();
        InitPicker();
        InitPlayInfo();
        InitPersonal();   // v1.26 tags, saved filters, smart collections (before collections: the shown one may be a smart rule)
        InitBookmarks();  // v1.26
        InitCollections();
        InitGameShelf(); // v1.45 Game Shelf (games.json; shown in TV Mode with the header switch)
        _vm.UpdateSharedTitles();
        // Text size changes apply live: re-fit the banner title, the About excerpt and the languages line.
        TextScale.Changed += OnTextScaleChanged;
        Closed += (_, _) => TextScale.Changed -= OnTextScaleChanged;
    }

    private void OnTextScaleChanged()
    {
        _languagesKey = null;
        UpdateMainLayout();
        Dispatcher.BeginInvoke(FitTopBar, DispatcherPriority.Loaded);
        Log.Info($"Text size {TextScale.UserScale:P0} applied");
    }

    private readonly DispatcherTimer _settingsSave;

    // ---------- Screenshot gallery (VNDB / My screenshots) ----------

    private enum GalleryTab { Vndb, Mine }
    private GalleryTab _galleryTab = GalleryTab.Vndb;
    private bool _userPickedMine;
    private bool _syncingTabs;
    private EntryViewModel? _galleryWatched;

    private void WatchSelectedGallery()
    {
        if (_galleryWatched is not null) _galleryWatched.PropertyChanged -= OnSelectedGalleryChanged;
        _galleryWatched = _vm.Selected;
        if (_galleryWatched is not null) _galleryWatched.PropertyChanged += OnSelectedGalleryChanged;
    }

    private void OnSelectedGalleryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EntryViewModel.PersonalThumbs) or nameof(EntryViewModel.ShotThumbs) or nameof(EntryViewModel.HasScreenshots))
        {
            UpdateGallery(selectionChanged: false);
            UpdateHeroText();
        }
    }

    /// <summary>Show the selected edition's VNDB or personal screenshots; hidden when it has neither.</summary>
    private void UpdateGallery(bool selectionChanged)
    {
        var vm = _vm.Selected;
        bool any = vm is not null && (vm.HasScreenshots || vm.HasPersonal);
        ScreenshotsBlock.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (vm is null || !any) return;
        if (selectionChanged || (_galleryTab == GalleryTab.Vndb && !vm.HasScreenshots) || (_galleryTab == GalleryTab.Mine && !vm.HasPersonal && !_userPickedMine))
            _galleryTab = (_userPickedMine && vm.HasPersonal) || !vm.HasScreenshots ? GalleryTab.Mine : GalleryTab.Vndb;
        _syncingTabs = true;
        GalleryTabVndb.IsChecked = _galleryTab == GalleryTab.Vndb;
        GalleryTabMine.IsChecked = _galleryTab == GalleryTab.Mine;
        _syncingTabs = false;

        bool mine = _galleryTab == GalleryTab.Mine;
        var thumbs = mine ? vm.PersonalThumbs : vm.ShotThumbs;
        int count = mine ? vm.Personal.Count : vm.Gallery.Count;
        UpdateGalleryItems();
        ShotStrip.Visibility = thumbs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GalleryEmpty.Visibility = thumbs.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        GalleryEmpty.Text = mine
            ? vm.Model.EffectiveCapture
                ? S.Settings.ScreenshotKey != 0
                    ? $"No screenshots yet. Press {CaptureHotkey.KeyName(S.Settings.ScreenshotKey)} in the game (or your controller's Take screenshot button: View by default) to save one here."
                    : "No screenshots yet. Assign a screenshot key in Settings or a controller button under Controller."
                : vm.IsSteam ? "No screenshots yet. Steam's screenshot key (F12 by default) saves them; they show here, labelled Steam."
                : "No screenshots yet. VN Library capture is off for this edition (Controller → Screenshots)."
            : "No suitable VNDB screenshots for this edition.";
        ShotsFolderButton.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        ViewAllButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewAllText.Text = count > 1 ? $"View all ({count})" : "View all";
        FitGalleryHeader();
    }

    private object? _shotSourceKey;

    /// <summary>The first one or two thumbnails of the selected tab; clicking one opens the viewer at that picture.</summary>
    private void UpdateGalleryItems()
    {
        if (_vm.Selected is not { } vm) return;
        var thumbs = _galleryTab == GalleryTab.Mine ? vm.PersonalThumbs : vm.ShotThumbs;
        var key = (thumbs, _galleryTiles);
        if (Equals(_shotSourceKey, key)) return;
        _shotSourceKey = key;
        ShotStrip.ItemsSource = thumbs.Take(_galleryTiles).ToList();
    }

    private void GalleryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingTabs) return;
        _galleryTab = ReferenceEquals(sender, GalleryTabMine) ? GalleryTab.Mine : GalleryTab.Vndb;
        _userPickedMine = _galleryTab == GalleryTab.Mine;
        UpdateGallery(selectionChanged: false);
    }

    private void ShotsFolder_Click(object sender, RoutedEventArgs e) { if (_vm.Selected is { } vm) OpenShotsFolder(vm); }

    /// <summary>
    /// The edition's VN Library capture folder (created on first use). A Steam edition without VN Library captures opens
    /// Steam's own screenshot folder instead (read-only use: VN Library never changes Steam's files).
    /// </summary>
    private void OpenShotsFolder(EntryViewModel vm)
    {
        var dir = S.Paths.ScreenshotsDir(vm.Id);
        bool hasOwn = Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.png").Any();
        if (!hasOwn && vm.SteamShotsFolder is { } steam && Directory.Exists(steam)) dir = steam;
        else Directory.CreateDirectory(dir);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log.Warn(ex.Message); _vm.SetStatus($"Couldn't open {dir}: {ex.Message}", error: true); }
    }

    // ---------- Favorites, reading status, filters ----------

    private void PosterMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var vm = menu.DataContext as EntryViewModel ?? (menu.PlacementTarget as FrameworkElement)?.DataContext as EntryViewModel;
        if (vm is null) return;
        foreach (var item in menu.Items.OfType<MenuItem>().SelectMany(i => i.Tag is "statusmenu" ? i.Items.OfType<MenuItem>().Prepend(i) : [i]))
        {
            if (item.Tag is "statusmenu")
            {
                // v1.19: the submenu row shows the current status with its icon ("Reading status · On hold").
                item.Icon = new StatusIcon { Status = vm.Status, Width = 18, Height = 18 };
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = "Reading status" });
                if (vm.HasStatus) head.Children.Add(new TextBlock { Text = vm.StatusText, FontSize = 12, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = StatusIcon.BrushOf(vm.Status) });
                item.Header = head;
                System.Windows.Automation.AutomationProperties.SetName(item, vm.HasStatus ? $"Reading status: {vm.StatusText}" : "Reading status");
            }
            else if (item.Tag is "collections") FillCollectionsMenu(item, vm);
            else if (item.Tag is "tags") FillTagsMenu(item, vm); // v1.26
            else if (item.Tag is "bookmarks") FillBookmarksMenu(item, vm); // v1.26
            else if (item.Tag is "more" && item.Items.OfType<MenuItem>().FirstOrDefault(m => m.Tag is "morelike") is { } ml)
            {
                ml.IsEnabled = !string.IsNullOrWhiteSpace(vm.Model.VndbId);
                ml.ToolTip = ml.IsEnabled ? null : "Link this edition to VNDB first (Link to VNDB)";
                if (item.Items.OfType<MenuItem>().FirstOrDefault(m => m.Tag is "vndblink") is { } vl) // v1.67 Link to VNDB / Change VNDB link
                {
                    var (vlabel, vnote) = VndbMenuText(vm);
                    vl.Header = vlabel + "…"; vl.ToolTip = vnote;
                    System.Windows.Automation.AutomationProperties.SetName(vl, vlabel);
                }
                if (item.Items.OfType<MenuItem>().FirstOrDefault(m => m.Tag is "demo") is { } dm) // v1.39
                {
                    var (label, note) = DemoMenuText(vm);
                    dm.Header = label;
                    dm.ToolTip = $"Now: {note}";
                    System.Windows.Automation.AutomationProperties.SetName(dm, label);
                }
            }
            else if (item.Tag is "pin")
            {
                item.Header = vm.IsPinned ? "Unpin from top" : "Pin to top";
                System.Windows.Automation.AutomationProperties.SetName(item, vm.IsPinned ? "Unpin from top" : "Pin to top");
                if (item.Icon is TextBlock pin) pin.Text = vm.IsPinned ? "" : "";
            }
            else if (item.Tag is "fav")
            {
                item.Header = vm.IsFavorite ? "Remove from favorites" : "Add to favorites";
                if (item.Icon is TextBlock star) { star.Text = vm.IsFavorite ? "\uE735" : "\uE734"; star.Foreground = vm.IsFavorite ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("MutedBrush"); }
            }
            else if (item.Tag is "note")
                item.Header = vm.HasNote ? "Edit note: where I left off…" : "Add note: where I left off…";
            else if (item.Tag is "playnext")
                PaintPlayNextItem(item, vm); // v1.18
            else if (item.Tag is string t && t.StartsWith("status:"))
                PaintStatusItem(item, ParseStatus(t), vm.Status);
        }
    }

    private static ReadingStatus? ParseStatus(string tag) =>
        Enum.TryParse<ReadingStatus>(tag["status:".Length..], out var s) ? s : null;

    /// <summary>v1.15: a status menu item shows the status icon with its label; the current one is marked "Current".</summary>
    private void PaintStatusItem(MenuItem item, ReadingStatus? status, ReadingStatus? current, bool tv = false)
    {
        bool isCurrent = status is not null && status == current;
        double k = tv ? 1.45 : 1; // v1.20 TV: couch-sized rows, text and icons (the menu is also scaled with TV Mode)
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        // TV: the larger icon sits in the label with room beside it (the menu's icon column is sized for the desktop icon).
        if (tv) label.Children.Add(new StatusIcon { Status = status, Width = 26, Height = 26, Margin = new Thickness(-22, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        else item.Icon = new StatusIcon { Status = status, Width = 18, Height = 18 };
        label.Children.Add(new TextBlock { Text = status is null ? "Clear status" : ReadingStatusText.Name(status), VerticalAlignment = VerticalAlignment.Center });
        if (isCurrent)
        {
            // The saved status: a "Current" pill with a check (the focused row is shown by the highlight and ring instead).
            var pill = new Border
            {
                CornerRadius = new CornerRadius(9 * k), Padding = new Thickness(7 * k, 1, 8 * k, 2), Margin = new Thickness(12 * k, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)), BorderBrush = StatusIcon.BrushOf(status), BorderThickness = new Thickness(1.3),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10.5 * k, Margin = new Thickness(0, 1, 5 * k, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") },
                        new TextBlock { Text = "Current", FontSize = 11.5 * k, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") },
                    },
                },
            };
            label.Children.Add(pill);
        }
        item.Header = label;
        item.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
        if (tv) { item.FontSize = 13.5 * k; item.MinHeight = 34 * k; item.Padding = new Thickness(0, 3, 0, 3); }
        item.IsEnabled = status is not null || current is not null; // nothing to clear
    }

    /// <summary>The status menu for a Continue row's status button (same choices as the cover menu).</summary>
    private void OpenStatusMenu(EntryViewModel vm, FrameworkElement anchor)
    {
        // v1.21: TV Mode uses the couch-sized sheet (part of the scaled TV layout); the desktop keeps this compact menu.
        if (_tv && PickerOverlay.Visibility != Visibility.Visible && TvRoot.IsAncestorOf(anchor)) { OpenTvStatusSheet(vm, anchor); return; }
        bool tv = _tv;
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (tv && TvScale.ScaleX * 1.35 > 1) menu.LayoutTransform = new ScaleTransform(TvScale.ScaleX * 1.35, TvScale.ScaleX * 1.35);
        if (tv) menu.MinWidth = 330;
        var title = new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Reading status", Tag = "Manual; launching never changes it" };
        if (tv) title.LayoutTransform = new ScaleTransform(1.25, 1.25);
        menu.Items.Add(title);
        MenuItem? currentItem = null;
        foreach (ReadingStatus? st in ReadingStatusText.All.Cast<ReadingStatus?>().Append(null))
        {
            var status = st;
            var mi = new MenuItem { Style = (Style)FindResource("VnMenuItem") };
            PaintStatusItem(mi, status, vm.Status, tv);
            mi.Click += (_, _) => { menu.IsOpen = false; SetReadingStatus(vm, status); };
            System.Windows.Automation.AutomationProperties.SetName(mi, $"Status: {(status is null ? "Clear status" : ReadingStatusText.Name(status))}{(status is not null && status == vm.Status ? " (current)" : "")}");
            menu.Items.Add(mi);
            if (status is not null && status == vm.Status) currentItem = mi;
        }
        // Focus starts on the saved status (or the first choice); focus returns to the button that opened it.
        ShowChoiceMenu(menu, anchor, tv, currentItem);
        Log.Info($"Reading status picker for '{vm}'{(tv ? " (TV Mode)" : "")}: current {ReadingStatusText.Name(vm.Status)}");
    }

    /// <summary>v1.15: set or clear an edition's reading status (manual only; launches never change it). Saved at once.</summary>
    private void SetReadingStatus(EntryViewModel target, ReadingStatus? status)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return;
        if (vm.Model.ReadingStatus == status) return;
        vm.Model.ReadingStatus = status;
        vm.Refresh();
        _vm.OnEntryChanged();
        Log.Info($"{(GamesActive ? "Game" : "Reading")} status for '{vm}': {ReadingStatusText.Name(status, GamesActive)}"); // v1.69 Game Shelf labels
        if (SaveLibrary()) _vm.SetStatus(status is null ? $"Cleared the {(GamesActive ? "game" : "reading")} status of \"{vm.Title}\"." : $"\"{vm.Title}\": {ReadingStatusText.Name(status, GamesActive)}.");
    }

    private void MenuFavorite_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } target) ToggleFavorite(target); }

    /// <summary>v1.39 Mark as demo / Mark as full game (kept through restarts and metadata checks).</summary>
    private void MenuDemo_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } target && _vm.Entries.FirstOrDefault(x => x.Id == target.Id) is { } vm) ToggleDemo(vm, "Desktop menu"); }

    private void ToggleFavorite(EntryViewModel target)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return;
        vm.Model.Favorite = !vm.Model.Favorite;
        vm.Refresh();
        _vm.OnEntryChanged();
        if (SaveLibrary()) _vm.SetStatus(vm.Model.Favorite ? $"Added \"{vm.Title}\" to favorites." : $"Removed \"{vm.Title}\" from favorites.");
    }

    /// <summary>v1.13 Pin to top / Unpin (saved with the edition). Pinned editions stay first on the Library shelf.</summary>
    private void MenuPin_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } target) TogglePin(target); }

    private void TogglePin(EntryViewModel target)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return;
        vm.Model.Pinned = !vm.Model.Pinned;
        vm.Refresh();
        _vm.OnEntryChanged();
        if (SaveLibrary()) _vm.SetStatus(vm.Model.Pinned ? $"Pinned \"{vm.Title}\" to the top." : $"Unpinned \"{vm.Title}\".");
        QueueBackToSelected();
    }

    /// <summary>v1.13: Library order, Title or Last played (pinned first in both).</summary>
    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = SortButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Sort", Tag = "Pinned games stay first" });
        foreach (var (sort, header) in new[] { (LibrarySort.Title, "Title"), (LibrarySort.LastPlayed, "Last played") })
        {
            bool on = _vm.Sort == sort;
            var mi = new MenuItem { Header = header, Style = (Style)FindResource("VnMenuItem"), FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal };
            mi.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = on ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") };
            mi.Click += (_, _) => _vm.Sort = sort;
            System.Windows.Automation.AutomationProperties.SetName(mi, $"Sort: {header}");
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void MenuStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || MenuTarget(sender) is not { } target) return;
        SetReadingStatus(target, ParseStatus(tag));
    }

    private void MenuNote_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) OpenNoteEditor(vm, null); }

    private void MenuShotsFolder_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) OpenShotsFolder(vm); }

    /// <summary>One menu for every shelf filter: favorites, then reading statuses (any of the ticked ones).</summary>
    private void FilterButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = FilterButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string header, bool on, Action toggle, string? auto = null, bool statusRow = false, ReadingStatus? status = null)
        {
            object content = header;
            if (statusRow)
            {
                // v1.15: the status icon with its label (no icon for "No status")
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                if (status is not null) sp.Children.Add(new StatusIcon { Status = status, Width = 17, Height = 17, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center });
                content = sp;
            }
            var mi = new MenuItem { Header = content, Style = (Style)FindResource("VnMenuItem"), StaysOpenOnClick = true };
            void Paint(bool v)
            {
                mi.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = v ? "\uE73E" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") };
                mi.FontWeight = v ? FontWeights.SemiBold : FontWeights.Normal;
            }
            Paint(on);
            mi.Click += (_, _) => { toggle(); Paint(!on); on = !on; };
            System.Windows.Automation.AutomationProperties.SetName(mi, auto ?? header);
            return mi;
        }
        var f = _vm.Filter;
        menu.Items.Add(Item("Favorites only", f.FavoritesOnly, () => _vm.Filter = _vm.Filter with { FavoritesOnly = !_vm.Filter.FavoritesOnly }, "Filter: Favorites only"));
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Reading status", Tag = "Shows editions with any ticked status" });
        foreach (ReadingStatus? st in ReadingStatusText.All.Cast<ReadingStatus?>().Append(null))
        {
            var status = st;
            bool on = f.Statuses?.Contains(status) == true;
            menu.Items.Add(Item(ReadingStatusText.Name(status), on, () =>
            {
                var set = new HashSet<ReadingStatus?>(_vm.Filter.Statuses ?? new HashSet<ReadingStatus?>());
                if (!set.Remove(status)) set.Add(status);
                _vm.Filter = _vm.Filter with { Statuses = set.Count == 0 ? null : set };
            }, $"Filter: {ReadingStatusText.Name(status)}", statusRow: true, status: status));
        }
        AddFilterSections(menu, () => _vm.Filter, f => _vm.Filter = f); // v1.26 tags, source, played
        AddSavedFilterItems(menu); // v1.26 saved filters, save as smart collection
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear filters", Style = (Style)FindResource("VnMenuItem") };
        clear.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "\uE711", FontSize = 12 };
        clear.Click += (_, _) => ClearFilter_Click(clear, new RoutedEventArgs());
        System.Windows.Automation.AutomationProperties.SetName(clear, "Filter: Clear filters");
        menu.Items.Add(clear);
        menu.Closed += (_, _) => Log.Info($"Shelf filter: {_vm.Filter.Describe()}");
        menu.IsOpen = true;
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        _vm.Filter = LibraryFilter.None;
        Log.Info("Shelf filter cleared");
    }
    private readonly DispatcherTimer _clock;

    /// <summary>Verification hook (like VNLIBRARY_DEBUG_ART_DELAY_MS): Play records a successful launch without starting anything.</summary>
    private static readonly bool DryRunLaunch = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_NO_LAUNCH") == "1";

    /// <summary>
    /// Verification hook: VNLIBRARY_DEBUG_WINDOW="left,top,width,height" opens the window at that position (e.g. on a
    /// secondary monitor) without activating it, so UI checks don't take focus from other windows.
    /// </summary>
    private void ApplyDebugPlacement()
    {
        var spec = Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_WINDOW");
        if (string.IsNullOrWhiteSpace(spec)) return;
        var p = spec.Split(',').Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
        if (p.Length != 4 || p.Any(double.IsNaN)) return;
        WindowState = WindowState.Normal;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = p[0]; Top = p[1]; Width = Math.Max(MinWidth, p[2]); Height = Math.Max(MinHeight, p[3]);
        ShowActivated = false;
        Log.Info($"Debug window placement {Left},{Top} {Width}x{Height} (not activated)");
    }

    // ---------- Layout ----------

    private double? _heroAspect;
    private (double, double, double, bool, double, int) _lastLayout;
    private double _detailsWidth = 560;
    private LibraryLayoutResult _layout;
    private readonly ScaleTransform _contentScale = new(1, 1);

    private void ContentGrid_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMainLayout();

    /// <summary>
    /// v1.9 Library page (see <see cref="LibraryLayout"/>): a full-width banner, then the covers and the selected novel's
    /// details side by side (stacked in narrow windows), all in one vertical scroll area. Nothing shrinks to fit; it scrolls.
    /// </summary>
    private void UpdateMainLayout()
    {
        double width = ContentGrid.ActualWidth, height = ContentGrid.ActualHeight;
        if (width <= 0 || height <= 0) return;
        // v1.15: the Continue tab's rows take the widest Library column (as a full shelf would).
        int covers = _vm.Page == LibraryPage.Continue ? 99 : _vm.View.Cast<object>().Count();
        var r = LibraryLayout.Compute(width, height - StatusText.ActualHeight, _vm.PosterWidth, covers);
        _layout = r;
        // The page scrolls, so the Continue Playing banner always has room when it is switched on.
        _vm.ContinueStripFits = true;
        // v1.13: the cover-size setting is the minimum; a short row grows its covers (LibraryLayout).
        _vm.ShelfPosterWidth = r.CoverWidth;
        if (Math.Abs(HeroHost.Height - r.BannerHeight) > 0.5) HeroHost.Height = r.BannerHeight;
        AmbientA.HeroHeight = AmbientB.HeroHeight = HeroHost.Height;
        // v1.12: the page runs under the status line; the Library surface reaches at least the window's bottom edge.
        double statusH = StatusText.ActualHeight;
        if (Math.Abs(LibraryContent.Margin.Bottom - statusH) > 0.5) LibraryContent.Margin = new Thickness(0, 0, 0, statusH);
        LibrarySurface.MinHeight = Math.Max(0, height - HeroHost.Height);
        // v1.13: the content area (covers, captions, previews, text) is scaled as a whole on large screens.
        if (Math.Abs(_contentScale.ScaleX - r.Scale) > 0.001) { _contentScale.ScaleX = _contentScale.ScaleY = r.Scale; }
        if (!ReferenceEquals(LibraryContent.LayoutTransform, _contentScale)) LibraryContent.LayoutTransform = _contentScale;

        if (r.Stacked)
        {
            LibraryColumn.Width = new GridLength(1, GridUnitType.Star);
            BodyGapColumn.Width = new GridLength(0);
            DetailsColumn.Width = new GridLength(0);
            Grid.SetColumn(DetailsPanel, 0); Grid.SetRow(DetailsPanel, 1);
            DetailsPanel.Margin = new Thickness(0, 22, 0, 0);
            DetailsPanel.MaxWidth = r.DetailsWidth;
            DetailsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            _detailsWidth = r.DetailsWidth;
        }
        else
        {
            LibraryColumn.Width = new GridLength(r.LibraryWidth);
            BodyGapColumn.Width = new GridLength(r.Gap);
            DetailsColumn.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(DetailsPanel, 2); Grid.SetRow(DetailsPanel, 0);
            DetailsPanel.Margin = new Thickness(0);
            DetailsPanel.MaxWidth = double.PositiveInfinity;
            DetailsPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            _detailsWidth = r.DetailsWidth;
        }
        // v1.23: the Want to read details take the same place as a game's details.
        Grid.SetColumn(WantDetailsPanel, Grid.GetColumn(DetailsPanel)); Grid.SetRow(WantDetailsPanel, Grid.GetRow(DetailsPanel));
        WantDetailsPanel.Margin = DetailsPanel.Margin; WantDetailsPanel.MaxWidth = DetailsPanel.MaxWidth; WantDetailsPanel.HorizontalAlignment = DetailsPanel.HorizontalAlignment;
        WantHeroColumn.Width = new GridLength(Math.Round(Math.Clamp(width * 0.46, 460, 760)));
        LibraryContent.Width = Math.Max(0, Math.Floor(r.ContentWidth));
        // The poster-size slider and Continue banner switch share the Library heading row when they fit, else go below it.
        double libW = r.LibraryWidth;
        SectionTitleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FitShelfToolbar(libW);
        ((UIElement)FilterButton.Parent).Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        ShelfTools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool toolsBelow = SectionTitleText.DesiredSize.Width + ((UIElement)FilterButton.Parent).DesiredSize.Width + ShelfTools.DesiredSize.Width + 60 > libW;
        Grid.SetRow(ShelfTools, Grid.GetRow(ShelfToolbar) == 1 ? 2 : toolsBelow ? 1 : 0);
        Grid.SetColumn(ShelfTools, toolsBelow ? 0 : 3);
        Grid.SetColumnSpan(ShelfTools, toolsBelow ? 4 : 1);
        ShelfTools.HorizontalAlignment = toolsBelow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ShelfTools.Margin = toolsBelow ? new Thickness(0, 2, 0, 4) : new Thickness(0);

        var sig = (Math.Round(width), Math.Round(height), r.BannerHeight, r.Stacked, Math.Round(r.DetailsWidth), r.Columns);
        if (sig != _lastLayout)
        {
            _lastLayout = sig;
            Log.Info($"Layout {sig.Item1}x{sig.Item2}: banner {r.BannerHeight}, scale {r.Scale}, content {r.ContentWidth} ({Math.Round(r.ScreenWidth)} on screen), covers {r.CoverWidth} × {r.Columns} columns, {(r.Stacked ? "details below the covers" : $"library {r.LibraryWidth} | gap {r.Gap} | details {r.DetailsWidth}")}, gallery {r.Tiles}×{r.TileWidth}");
        }

        // The title column sits on the banner's left; the subject point goes near the window's centre, clear of the title.
        double leftW = Math.Round(Math.Clamp(width * 0.34, 380, 520));
        HeroLeftColumn.Width = new GridLength(leftW + HeroLeft.Margin.Left);
        double titleEnd = HeroLeft.Margin.Left + leftW;
        double target = Math.Clamp(Math.Max(0.5, (titleEnd + 120) / width), 0.5, 0.7);
        HeroA.ContentCenterX = HeroB.ContentCenterX = target * width;
        AmbientA.ContentCenterX = AmbientB.ContentCenterX = EdgeA.ContentCenterX = EdgeB.ContentCenterX = target * width;
        BannerTargetFraction = target;
        UpdateHeroShades(width, titleEnd);
        UpdateHeroText();
        FitTitleSearch();
        QueueBackToSelected();
    }

    /// <summary>
    /// v1.23 Library toolbar: the Collections button grows with the collection's name and, when the heading row runs out of room,
    /// its label is shortened (with an ellipsis) down to a minimum; if even that doesn't fit (narrow window, large text), the
    /// toolbar moves to its own row under the heading instead of being clipped.
    /// </summary>
    private (double Label, bool Below)? _toolbarFit;

    private void FitShelfToolbar(double libW)
    {
        const double maxLabel = 320, minLabel = 96;
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        // Everything but the label (measured as it is now), plus the label's natural width (a probe, so no stale clamp).
        ShelfToolbar.Measure(inf);
        bool collections = CollectionsButton.Visibility == Visibility.Visible;
        double current = collections ? CollectionLabelText.DesiredSize.Width : 0;
        double others = ShelfToolbar.DesiredSize.Width - current;
        var probe = new TextBlock { Text = CollectionLabelText.Text, FontSize = CollectionLabelText.FontSize, FontFamily = CollectionLabelText.FontFamily, FontWeight = CollectionLabelText.FontWeight };
        probe.Measure(inf);
        double label = collections ? Math.Min(maxLabel, Math.Ceiling(probe.DesiredSize.Width) + 1) : 0;
        double title = SectionTitleText.DesiredSize.Width + 14 + 24; // the heading, the toolbar's own left margin and air before the rule
        bool below = false;
        double labelMax = maxLabel;
        if (title + others + label > libW)
        {
            double fit = Math.Floor(libW - title - others);
            if (collections && fit >= minLabel) labelMax = fit;           // shortened in place, with an ellipsis
            else
            {
                below = true;                                             // the whole toolbar on its own row
                double rowFit = Math.Floor(libW - others - 4);
                labelMax = others + label <= libW ? maxLabel : Math.Max(minLabel, rowFit);
            }
        }
        if (Math.Abs(CollectionLabelText.MaxWidth - labelMax) > 0.5) CollectionLabelText.MaxWidth = labelMax;
        // After layout: the real widths (text scaling applies late) decide; trim the label by any overflow that is left.
        Dispatcher.BeginInvoke(() =>
        {
            if (!ShelfToolbar.IsVisible || ShelfHeader.ActualWidth <= 0) return;
            double right;
            try { right = ShelfToolbar.TransformToAncestor(ShelfHeader).Transform(new Point(ShelfToolbar.ActualWidth, 0)).X; }
            catch (InvalidOperationException) { return; }
            double limit = Grid.GetRow(ShelfToolbar) == 0 && ShelfTools.IsVisible && Grid.GetRow(ShelfTools) == 0 ? ShelfHeader.ActualWidth - ShelfTools.ActualWidth - 24 : ShelfHeader.ActualWidth;
            double over = right - limit;
            if (over > 0.5 && CollectionsButton.IsVisible && CollectionLabelText.MaxWidth > 48)
            {
                CollectionLabelText.MaxWidth = Math.Max(48, Math.Floor(Math.Min(CollectionLabelText.MaxWidth, CollectionLabelText.ActualWidth) - over - 2));
                Log.Info($"Library toolbar: {over:0} px over after layout; collection label now up to {CollectionLabelText.MaxWidth:0}");
            }
        }, DispatcherPriority.Loaded);
        if (Math.Abs((_toolbarFit?.Label ?? -1) - CollectionLabelText.MaxWidth) > 0.5 || _toolbarFit?.Below != below)
        {
            _toolbarFit = (CollectionLabelText.MaxWidth, below);
            Log.Info($"Library toolbar: {(below ? "own row" : "beside the heading")}, collection label up to {CollectionLabelText.MaxWidth:0} (needs {label:0}), column {libW:0}, text size {TextScale.UserScale:P0}");
        }
        Grid.SetRow(ShelfToolbar, below ? 1 : 0);
        Grid.SetColumn(ShelfToolbar, below ? 0 : 1);
        Grid.SetColumnSpan(ShelfToolbar, below ? 4 : 1);
        ShelfToolbar.HorizontalAlignment = HorizontalAlignment.Left;
        ShelfToolbar.Margin = below ? new Thickness(0, 2, 0, 6) : new Thickness(14, 4, 0, 4);
    }

    /// <summary>Where (0..1 of the banner width) the banner's subject point is placed; the Edit preview uses the same value.</summary>
    public double BannerTargetFraction { get; private set; } = 0.5;

    /// <summary>The title shade covers the title column only.</summary>
    private void UpdateHeroShades(double artW, double titleEnd)
    {
        if (artW <= 0) return;
        // v1.9: the banner is full width, so the shade fades out over a longer run past the title (no visible edge on bright art).
        double e = Math.Clamp((titleEnd + 10) / artW, 0.25, 0.6);
        if (FindResource("HeroLeftShade") is LinearGradientBrush l && !l.IsFrozen && l.GradientStops.Count == 4)
        { l.GradientStops[1].Offset = e * 0.45; l.GradientStops[2].Offset = e * 0.80; l.GradientStops[3].Offset = Math.Min(0.92, e * 1.35); }
    }

    private const double DescLineHeight = 27.5;
    /// <summary>About shows this many lines; longer descriptions get Read more.</summary>
    private const int DescLines = 5;
    private const double TileGap = LibraryLayout.TileGap;

    /// <summary>Fit the banner title into the banner height and size the details column (gallery previews, About excerpt).</summary>
    private void UpdateHeroText()
    {
        var vm = _vm.Selected;
        double heroH = HeroHost.Height, avail = heroH - 18;
        if (vm is null || !(avail > 0)) return;
        BuildLanguages(vm);

        // Banner: the largest title size whose wrapped height leaves room for the actions and the play-time line.
        double leftW = HeroLeftColumn.Width.Value - HeroLeft.Margin.Left;
        // The actions row may wrap with a larger Text size: use its real height (and scaled text lines) for the fit.
        HeroActions.Measure(new Size(Math.Max(10, leftW), double.PositiveInfinity));
        double f = TextScale.Factor;
        // v1.26: the play-time line wraps in a narrow column, so its real height counts too.
        UpdatePlayLineSeparator(vm, leftW); // v1.28: no dangling "·" when the line wraps
        PlayLine.Measure(new Size(Math.Max(10, leftW), double.PositiveInfinity));
        double playH = vm.HasPlayLine ? Math.Max(38 * f, PlayLine.DesiredSize.Height + 16) : 0;
        double fixedLeft = (vm.HasEditionSubtitle ? 40 * f : 0) + 24 + HeroActions.DesiredSize.Height + playH + (vm.IsRunning ? 30 * f : 0);
        double chosen = 34;
        bool fits = false;
        foreach (var size in new double[] { 62, 56, 50, 45, 40, 36, 34 })
        {
            int lines = TitleLines(vm.Title, size, leftW);
            int maxLines = size >= 50 ? 2 : 3;
            if (lines <= maxLines && lines * size * 0.97 + fixedLeft <= avail) { chosen = size; fits = true; break; }
        }
        if (!fits)
        {
            // v1.26: large text in a short banner: rather than clip the title or the play line, the banner grows to fit them
            // (the page scrolls; the artwork keeps its framing and simply shows more of itself).
            double need = Math.Ceiling(Math.Min(3, TitleLines(vm.Title, 34, leftW)) * 34 * 0.97 + fixedLeft + 18 + HeroLeft.Margin.Top + HeroLeft.Margin.Bottom);
            if (need > heroH + 0.5)
            {
                HeroHost.Height = need;
                AmbientA.HeroHeight = AmbientB.HeroHeight = need;
                LibrarySurface.MinHeight = Math.Max(0, ContentGrid.ActualHeight - need);
                Log.Info($"Banner grown to {need:0} (was {heroH:0}) so the title, actions and play line fit at text size {TextScale.UserScale:P0}");
            }
        }
        HeroTitle.FontSize = chosen;
        HeroTitle.LineHeight = Math.Round(chosen * 0.97);
        HeroTitle.MaxHeight = Math.Round(chosen * 0.97) * 3 + 4;

        // Details: two previews (one larger one in a narrow column), then a fixed-length About excerpt with Read more.
        double w = _detailsWidth;
        var (tileW, tiles) = LibraryLayout.Gallery(w);
        _galleryTiles = tiles;
        ShotStrip.Tag = tiles;
        ShotStrip.Width = Math.Round(tileW * tiles + TileGap * tiles);
        ShotStrip.Margin = new Thickness(0, 12, -TileGap, 0);
        GalleryHeader.Width = ShotStrip.Width - TileGap; // View all (N) lines up with the last preview
        GalleryEmpty.MaxWidth = w;
        // The tabs carry the meaning; in a very narrow column the serif heading steps aside so View all (N) is never clipped.
        double fullTextH = vm.HasDescription ? MeasureText(vm.Description, w) : 0;
        double lineH = DescriptionText.LineHeight is double l && l > 0 ? l : DescLineHeight; // follows Text size
        // v1.20: About uses the room the details column really has (one screen beside the covers, or the covers' height when
        // that is taller), not a fixed five lines; Read more appears only when text is really hidden.
        int total = (int)Math.Round(fullTextH / lineH);
        var (aboutLines, hidden) = AboutFit.Lines(DesktopAboutRoom(), lineH, total, minLines: DescLines);
        if (aboutLines != _aboutLines) { _aboutLines = aboutLines; Log.Info($"About: {aboutLines} of {total} lines ({(hidden ? "Read more" : "complete")}) at {w:0} wide, text size {TextScale.UserScale:P0}"); }
        DescriptionText.MaxHeight = Math.Max(1, aboutLines) * lineH + 0.5;
        ReadMoreButton.Visibility = vm.HasDescription && hidden ? Visibility.Visible : Visibility.Collapsed;
        UpdateGalleryItems();
        FitGalleryHeader();
    }

    private int _aboutLines;

    /// <summary>
    /// v1.26 title bar in a narrow window or with a larger Text size: the search box keeps room for what is typed. The status
    /// picker first drops its label (its icon and tooltip still say which status is shown), then the placeholder shortens.
    /// </summary>
    private void FitTitleSearch()
    {
        if (SearchHost.Parent is not FrameworkElement host || host.ActualWidth <= 0) return;
        double f = TextScale.Factor;
        StatusFilterText.Visibility = Visibility.Visible;
        StatusFilterHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool compact = host.ActualWidth - StatusFilterHost.DesiredSize.Width < 200 * f;
        StatusFilterText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        StatusFilterHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double searchW = host.ActualWidth - StatusFilterHost.DesiredSize.Width;
        SearchPlaceholder.Text = searchW < 190 * f ? "Search" : "Search library";
        var sig = (compact, SearchPlaceholder.Text);
        if (sig != _titleSearchFit) { _titleSearchFit = sig; Log.Info($"Title bar search: {Math.Round(searchW)} px{(compact ? ", status picker shows its icon only" : "")}"); }
    }
    private (bool, string)? _titleSearchFit;

    /// <summary>
    /// Height (content units) the About text may take: one screen of the page below its top margin, or the covers column when
    /// that is taller, minus everything else in the details column and a line for Read more. Infinite before the first layout.
    /// </summary>
    private double DesktopAboutRoom()
    {
        if (DetailsPanel.ActualHeight <= 0 || PageScroll.ViewportHeight <= 0) return double.NaN;
        double scale = _contentScale.ScaleX > 0 ? _contentScale.ScaleX : 1;
        double viewport = PageScroll.ViewportHeight / scale - 56;
        double column = _layout.Stacked ? 0 : (Library.IsVisible ? Library.ActualHeight : RecentList.ActualHeight);
        double readMore = ReadMoreButton.Visibility == Visibility.Visible ? ReadMoreButton.ActualHeight + ReadMoreButton.Margin.Top : 0;
        double others = DetailsPanel.ActualHeight - DescriptionText.ActualHeight - DescriptionText.Margin.Top - readMore;
        return Math.Max(viewport, column) - others - 36;
    }

    /// <summary>The Screenshots heading shows only when the tabs, folder button and View all (N) still fit beside it.</summary>
    private void FitGalleryHeader()
    {
        if (!(GalleryHeader.Width > 0)) return;
        // v1.13: measured, so a larger Text size steps the heading aside too (the tabs and View all (N) always fit).
        double need = 0;
        foreach (UIElement c in GalleryHeader.Children)
        {
            if (c == ScreenshotsHeading || c.Visibility == Visibility.Collapsed) continue;
            c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            need += c.DesiredSize.Width;
        }
        ScreenshotsHeading.Visibility = Visibility.Visible;
        ScreenshotsHeading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        ScreenshotsHeading.Visibility = need + ScreenshotsHeading.DesiredSize.Width + 16 <= GalleryHeader.Width ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>1 or 2 gallery previews (see <see cref="UpdateHeroText"/>).</summary>
    private int _galleryTiles = 2;
    private string? _languagesKey;
    private bool _languagesExpanded;

    /// <summary>
    /// The work's languages: English and Russian first (else the first available), then a "+N" button that reveals the
    /// rest inline. The button is a real, focusable button (Enter/Space toggles it) with an expanded/collapsed name.
    /// The installed edition's languages, when known, get their own line so the two are never confused.
    /// </summary>
    private void BuildLanguages(EntryViewModel vm)
    {
        var lead = vm.WorkLanguagesLead; var rest = vm.WorkLanguagesRest; var edition = vm.EditionLanguages;
        string key = $"{TextScale.Factor}|{vm.Id}|{vm.WorkLanguagesPrefix}|{string.Join(",", lead)}|{string.Join(",", rest)}|{string.Join(",", edition)}|{_languagesExpanded}";
        if (key == _languagesKey) return;
        bool hadFocus = LanguagesBlock.IsKeyboardFocusWithin;
        _languagesKey = key;
        var muted = (Brush)FindResource("T_B3EADFD9");

        EditionLanguagesBlock.Inlines.Clear();
        if (edition.Count > 0)
        {
            EditionLanguagesBlock.Inlines.Add(new System.Windows.Documents.Run("Installed edition:  ") { Foreground = muted, FontSize = TextScale.Scaled(14) });
            EditionLanguagesBlock.Inlines.Add(new System.Windows.Documents.Run(string.Join("  ·  ", edition)) { FontWeight = FontWeights.SemiBold });
        }

        LanguagesBlock.Inlines.Clear();
        if (lead.Count == 0 && rest.Count == 0) return;
        LanguagesBlock.Inlines.Add(new System.Windows.Documents.Run(vm.WorkLanguagesPrefix + "  ") { Foreground = muted, FontSize = TextScale.Scaled(14) });
        var shown = _languagesExpanded ? lead.Concat(rest) : lead;
        LanguagesBlock.Inlines.Add(new System.Windows.Documents.Run(string.Join("  ·  ", shown)));
        if (rest.Count > 0)
        {
            var more = new Button
            {
                Style = (Style)FindResource("LangMoreButton"),
                Content = _languagesExpanded ? "Show fewer" : $"+{rest.Count}",
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = _languagesExpanded ? "Show only the first languages" : string.Join(", ", rest),
            };
            System.Windows.Automation.AutomationProperties.SetName(more, _languagesExpanded
                ? "Show fewer languages" : $"Show {rest.Count} more {(rest.Count == 1 ? "language" : "languages")}: {string.Join(", ", rest)}");
            more.Click += (_, _) =>
            {
                _languagesExpanded = !_languagesExpanded;
                Log.Info($"Languages {(_languagesExpanded ? "expanded" : "collapsed")} for '{vm}'");
                _languagesKey = null;
                UpdateHeroText();
            };
            LanguagesBlock.Inlines.Add(new System.Windows.Documents.InlineUIContainer(more) { BaselineAlignment = BaselineAlignment.Center });
            if (hadFocus) Dispatcher.BeginInvoke(() => more.Focus(), DispatcherPriority.Input);
        }
    }

    private int TitleLines(string text, double size, double width)
    {
        var ft = MakeText(text, HeroTitle.FontFamily, FontStyles.Italic, FontWeights.SemiBold, size, width);
        ft.LineHeight = size * 0.97;
        return Math.Max(1, (int)Math.Round(ft.Height / (size * 0.97)));
    }

    private double MeasureText(string text, double width)
    {
        var ft = MakeText(text, DescriptionText.FontFamily, FontStyles.Normal, FontWeights.Normal, DescriptionText.FontSize, width);
        ft.LineHeight = DescriptionText.LineHeight is double l && l > 0 ? l : DescLineHeight;
        return ft.Height;
    }

    private double MeasureLine(string text, double width)
    {
        var ft = MakeText(text, DescriptionText.FontFamily, FontStyles.Normal, FontWeights.Normal, 15, width);
        ft.LineHeight = 22;
        return ft.Height;
    }

    private FormattedText MakeText(string text, FontFamily family, FontStyle style, FontWeight weight, double size, double width) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, style, weight, FontStretches.Normal), size, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(10, width), Trimming = TextTrimming.None };

    /// <summary>Size of the featured artwork area, so the Edit window's crop previews match what the library shows.</summary>
    public Size HeroViewport => HeroArtHost.ActualWidth > 0 ? new Size(HeroArtHost.ActualWidth, HeroArtHost.ActualHeight) : new Size(2, 1);
    /// <summary>Kept for the Edit window: the background is now shown in the featured artwork area.</summary>
    public Size BackgroundViewport => HeroViewport;

    // ---------- Visual effects (optional) ----------

    /// <summary>Re-apply background and transparency settings (called after Settings changes).</summary>
    public void ApplyVisualSettings()
    {
        bool glassChanged = _glassApplied != Glass;
        _glassApplied = Glass;
        if (glassChanged) { Log.Info($"Glass appearance {(Glass ? "on" : "off")}"); ApplyGlassChrome(); }
        else ApplyTransparency();
        if (!FollowArtwork) ThemeService.Apply(ThemePalette.Warm);
        _heroKey = null;
        UpdateHero();
    }

    private bool _glassApplied;

    private bool FollowArtwork => S.Settings.Theme == AppThemeMode.FollowArtwork;

    /// <summary>Palettes extracted per artwork file (the work is done once per picture, off the UI thread).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ThemePalette> PaletteCache = new(StringComparer.OrdinalIgnoreCase);

    private static ThemePalette ThemeFor(string? path)
    {
        if (path is null) return ThemePalette.Neutral;
        return PaletteCache.GetOrAdd(path, p =>
        {
            var sw = Stopwatch.StartNew();
            var pal = ThemePalette.Neutral;
            try
            {
                if (Art.Load(p, 64) is { } small)
                {
                    var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                    int w = bgra.PixelWidth, h = bgra.PixelHeight;
                    var px = new byte[w * h * 4];
                    bgra.CopyPixels(px, w * 4, 0);
                    pal = ThemeColors.Extract(px, w, h);
                }
            }
            catch (Exception ex) { Log.Warn($"Palette extraction failed for {Path.GetFileName(p)}: {ex.Message}"); }
            Log.Info($"Theme palette for {Path.GetFileName(p)}: {pal.Name} accent {pal.AccentHue:0}°/{pal.AccentSaturation:0.00}, base {pal.BaseHue:0}°×{pal.BaseSaturationScale:0.00}, lift {pal.SurfaceLift:0.00} ({sw.ElapsedMilliseconds} ms)");
            return pal;
        });
    }

    private (bool Transparent, bool Blur)? _backdropState;
    private static readonly System.Windows.Media.Effects.DropShadowEffect TextHalo = CreateHalo();

    private static System.Windows.Media.Effects.DropShadowEffect CreateHalo()
    {
        var e = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 7, Opacity = 0.85, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
        e.Freeze();
        return e;
    }
    public BackdropMode BackdropMode { get; private set; } = BackdropMode.Solid;

    /// <summary>
    /// Window transparency: the backdrop, the artwork and the bars become translucent so the desktop shows through;
    /// text, controls and covers stay opaque. Cheap to call repeatedly (live preview while dragging the slider).
    /// </summary>
    public void ApplyTransparency()
    {
        int percent = S.Settings.EffectiveTransparency;
        var state = (percent > 0, S.Settings.AcrylicEnabled);
        if (_backdropState != state)
        {
            _backdropState = state;
            BackdropMode = Backdrop.Apply(this, state.Item1, state.Item2);
            Log.Info($"Window transparency {percent}%: {BackdropMode}{(state.Item1 && BackdropMode == BackdropMode.Solid ? $" (solid fallback: {Backdrop.Unavailable ?? "DWM refused"})" : "")}");
        }
        double t = BackdropMode == BackdropMode.Solid ? 0 : percent / 100.0;
        BackdropHost.Opacity = 1 - t;
        HeroArtHost.Opacity = 1 - t * 0.6;
        // The bar takes the theme's base colour (BgBrush follows the theme) at the transparency's opacity.
        TopBarFill.Opacity = (Glass ? 0.62 : 0.95) * (1 - t * 0.6);
        // Text drawn straight on the backdrop gets a soft dark halo while the window is see-through.
        Resources["TextHalo"] = t > 0 ? TextHalo : null;
    }

    // ---------- Featured artwork ----------

    private EntryViewModel? _shotsHeldBy; // v1.57
    private int _heroVersion;
    private string? _heroKey;
    private bool _heroFrontIsA = true;
    private readonly Dictionary<string, BitmapSource> _bgCache = new();
    private readonly LinkedList<string> _bgOrder = new();

    /// <summary>
    /// Pick and fade in the selected edition's artwork (<see cref="HeroArt.Pick"/>): custom background, wide banner, an
    /// eligible VNDB screenshot (downloaded once into the screenshot cache), the cover at its own shape, or the neutral
    /// gradient. Decoding runs off the UI thread and a newer selection always wins, so rapid clicking never shows stale art.
    /// </summary>
    private void UpdateHero()
    {
        int v = ++_heroVersion;
        bool wantPage = !_tv && _vm.Page == LibraryPage.WantToRead;
        var wantArt = wantPage ? WantArtSubject() : null; // v1.23: the Want to read page shows the selected saved work's art (empty list: the theme)
        var entry = wantPage ? null : _vm.Selected?.Model;
        if (entry is null && wantArt is null)
        {
            if (FollowArtwork) ThemeService.Apply(ThemePalette.Neutral);
            ShowHero(ThemedNeutral(), null, null);
            ShowAmbient(null, null);
            return;
        }
        if (_tv && entry is not null)
        {
            // v1.57 TV Mode covers the Desktop featured area: v1.56 still decoded its banner, glass and backdrop for every title the TV
            // selection passed. Only the artwork theme (Follow novel artwork also colours TV Mode) is kept here; leaving TV Mode runs
            // the full path again for the selected title.
            _heroKey = null;
            if (!FollowArtwork) return;
            var tpaths = S.Paths; var tshots = S.Screenshots; var te = entry;
            Task.Run(() =>
            {
                if (v != Volatile.Read(ref _heroVersion)) return null;
                var c = ResolveHeroArt(te, tpaths, tshots, allowDownload: false);
                return ThemeFor(c.Path);
            }).ContinueWith(t =>
            {
                if (t.IsFaulted || t.Result is not { } th || v != _heroVersion || !FollowArtwork) return;
                // v1.80 at once in TV Mode: the 420 ms fade rebuilt the window's theme dictionary ~11 times per selection (every
                // resource lookup in the window, TV Mode included, re-resolved each time) while TV Mode shows none of it animating
                try { ThemeService.Apply(th, animate: !_tv); } catch (Exception ex) { Log.Error("Applying the artwork theme failed", ex); }
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        int decodeWidth = (int)Math.Clamp(Math.Max(ActualWidth, 1280) * dpi, 1280, 3840);
        bool glass = Glass;
        bool glow = false; // v1.11: the Library surface background replaces the window-wide glow
        bool ambient = S.Settings.BackgroundEnabled && !glass;
        bool follow = FollowArtwork;
        string title = wantArt?.Item.Title ?? entry!.Title;
        var paths = S.Paths;
        var screenshots = S.Screenshots;
        Task.Run(() =>
        {
            if (Art.DebugDelayMs > 0) Thread.Sleep(Art.DebugDelayMs);
            if (v != Volatile.Read(ref _heroVersion)) return null;
            var choice = wantArt is { } wa ? ResolveWantArt(wa.Item, wa.Linked, paths, screenshots) : ResolveHeroArt(entry!, paths, screenshots);
            string? path = choice.Path;
            if (v != Volatile.Read(ref _heroVersion)) return null;
            BitmapSource? bmp = path is null ? null : LoadCached(path, choice.Display == HeroDisplay.Portrait ? 1000 : decodeWidth);
            var (left, mid, right) = Palette(path);
            // The soft shelf glow is for wide art only: a portrait cover is never repeated as a blurred wallpaper.
            BitmapSource? soft = glow && path is not null && choice.Display == HeroDisplay.Wide ? LoadCached(path, 0) : null;
            var glassArt = glass ? GlassFor(bmp is null ? null : path, choice.Display, left, mid, right) : null;
            double? subject = choice.Display == HeroDisplay.Wide ? SubjectFor(path) : null;
            var ambientArt = ambient && bmp is not null ? BackdropFor(path!, choice.Display, choice.Framing, subject) : null;
            var theme = follow ? ThemeFor(bmp is null ? null : path) : null;
            return new HeroLoad(choice, bmp, left, mid, right, soft, theme, subject, glassArt, ambientArt);
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) { Log.Warn($"Artwork for '{title}' failed: {t.Exception?.GetBaseException().Message}"); return; }
            if (t.Result is not { } r || v != _heroVersion) return; // a newer selection is already loading: never apply its palette late
            var c = r.Choice;
            if (r.Theme is { } theme && FollowArtwork)
            {
                try { ThemeService.Apply(theme); } catch (Exception ex) { Log.Error("Applying the artwork theme failed", ex); }
            }
            var visual = r.Image is null
                ? ThemedNeutral()
                : new HeroVisual(c.Display, r.Image, c.Framing, r.Left, r.Mid, r.Right, $"{c.Path}|{c.Display}", r.Subject);
            Log.Info($"Artwork for '{title}': {c.Kind} {(c.Path is null ? "" : Path.GetFileName(c.Path))} ({c.Size.Width}x{c.Size.Height}, {c.Display}{(c.Framing?.Fit == ArtFit.Fit ? ", Fit" : "")})");
            ShowHero(visual, c.Aspect, r.Soft);
            ShowGlass(r.Glass);
            ShowAmbient(r.Ambient, r.Image is null ? null : visual);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private sealed record HeroLoad(HeroArtChoice Choice, BitmapSource? Image, Color Left, Color Mid, Color Right, BitmapSource? Soft, ThemePalette? Theme, double? Subject,
        GlassArt? Glass = null, BackdropArt? Ambient = null);

    /// <summary>
    /// The featured artwork of one edition (<see cref="HeroArt.Pick"/>, with the path of a VNDB screenshot resolved through the
    /// screenshot cache). Runs off the UI thread; shared by the banner and the Continue Playing strip.
    /// </summary>
    public static HeroArtChoice ResolveHeroArt(LibraryEntry entry, Core.Storage.AppPaths paths, ScreenshotCache screenshots, bool allowDownload = true, bool screenshotFallback = false)
    {
        var c0 = ResolveHeroArtCore(entry, paths, screenshots, allowDownload);
        // v1.58 TV scene: no wallpaper and no wide screenshot → a smaller landscape screenshot of the same title (cached only here),
        // never the portrait cover stretched across the screen (the cover's colours remain the gradient when there is none)
        if (!screenshotFallback || c0.Display == HeroDisplay.Wide) return WithAutoFraming(entry, c0);
        foreach (var shot in ScreenshotPicker.FallbackCandidates(entry.Vndb?.Screenshots).Take(4))
            if (screenshots.TryGet(shot.Url) is { } p)
                return WithAutoFraming(entry, new HeroArtChoice(HeroArtKind.Screenshot, HeroDisplay.Wide, p, shot.Url, new ImageSize(shot.Width, shot.Height), Art.GameUi(p) is { HasUi: true } ui ? GameUiDetector.CropAway(ui) : null));
        return WithAutoFraming(entry, c0);
    }

    /// <summary>v1.71 the identity of an automatic background picture: its VNDB screenshot URL, else its file name.</summary>
    internal static string? AutoArtKey(HeroArtChoice c) => c.Kind is HeroArtKind.Banner or HeroArtKind.Screenshot && c.Path is not null ? c.ScreenshotUrl ?? Path.GetFileName(c.Path) : null;

    /// <summary>v1.71 Edit current wallpaper's saved framing of the automatic background, while that picture is still the automatic choice.</summary>
    internal static bool IsAutoFramed(LibraryEntry? entry, HeroArtChoice? c) => entry?.AutoBackgroundFraming is { } a && c is not null && AutoArtKey(c) == a.Key;

    private static HeroArtChoice WithAutoFraming(LibraryEntry entry, HeroArtChoice c) => IsAutoFramed(entry, c) ? c with { Framing = entry.AutoBackgroundFraming!.Framing } : c;

    private static HeroArtChoice ResolveHeroArtCore(LibraryEntry entry, Core.Storage.AppPaths paths, ScreenshotCache screenshots, bool allowDownload)
    {
        // v1.50 a background being previewed (Find a background…) stands in for the saved one until Apply or Cancel
        bool preview = BgPreview.TryGetValue(entry.Id, out var previewFile);
        // v1.52 a wallpaper set's current picture stands in for the single background (an empty or unavailable set: the background)
        (string Path, ArtFraming? Framing) rot = default;
        bool rotation = !preview && RotationShown.TryGetValue(entry.Id, out rot) && File.Exists(rot.Path);
        string? background = preview ? previewFile : rotation ? rot.Path : paths.ResolveArt(entry.BackgroundFile), banner = paths.ResolveArt(entry.BannerFile), cover = paths.ResolveArt(entry.EffectiveCoverFile);
        static ImageSize? Size(string? p) => Art.PixelSize(p) is { } s ? new ImageSize(s.Width, s.Height) : null;
        bool explicitBanner = entry.BannerIsExplicit;
        var shots = entry.Vndb?.Screenshots?.ToList();
        var bgFraming = preview ? BgPreviewFraming.GetValueOrDefault(entry.Id) : rotation ? rot.Framing : entry.BackgroundFraming; // v1.52 the framing being tried / the set picture's
        // v1.61.1 a background turned a quarter turn is used at its turned size (Details sizes its art frame by the aspect)
        static ImageSize? Turned(ImageSize? sz, ArtFraming? fr) => sz is { } z && fr is { Sideways: true } ? new ImageSize(z.Height, z.Width) : sz;
        var choice = HeroArt.Pick(background, Turned(Size(background), bgFraming), bgFraming, banner, Size(banner), entry.BannerFraming, shots, cover, Size(cover), explicitBanner);
        // v1.53 a Game Shelf card with no background, set or banner: its automatic background (a clean Steam screenshot first, then
        // Steam's hero, then the catalog's screenshots), instead of only its poster's colours
        if (choice.Display != HeroDisplay.Wide && GameAutoShots.TryGetValue(entry.Id, out var auto) && auto.Length > 0)
        {
            string? pick = null;
            foreach (var p in auto.Take(5)) { if (!File.Exists(p)) continue; pick ??= p; if (Art.GameUi(p) is not { HasUi: true }) { pick = p; break; } }
            if (pick is not null && Size(pick) is { } ps) return new HeroArtChoice(HeroArtKind.Screenshot, HeroDisplay.Wide, pick, null, ps, null);
        }
        if (choice.Kind == HeroArtKind.Screenshot)
        {
            // v1.21: an automatic screenshot backdrop should be clean. Prefer the first candidate without game UI (text box,
            // SAVE / LOAD bar); with none, use the best one cropped from the top so the UI band is what falls outside.
            string? firstPath = null;
            VndbImage? firstShot = null;
            GameUiReport firstUi = default;
            int tried = 0;
            foreach (var shot in ScreenshotPicker.HeroCandidates(shots!))
            {
                if (tried >= 4) break; // a few candidates at most (downloads are cached for the gallery anyway)
                var p = allowDownload ? screenshots.GetAsync(shot.Url).GetAwaiter().GetResult() : screenshots.TryGet(shot.Url);
                if (p is null) continue;
                tried++;
                var ui = Art.GameUi(p) ?? default;
                if (!ui.HasUi)
                    return choice with { Path = p, ScreenshotUrl = shot.Url, Size = new ImageSize(shot.Width, shot.Height) };
                if (firstPath is null) { firstPath = p; firstShot = shot; firstUi = ui; }
            }
            if (firstPath is not null)
            {
                Log.Info($"Artwork for '{entry.Title}': no clean screenshot among {tried}; using one cropped above its game UI ({firstUi.UiTop:P0})");
                return choice with { Path = firstPath, ScreenshotUrl = firstShot!.Url, Size = new ImageSize(firstShot.Width, firstShot.Height), Framing = GameUiDetector.CropAway(firstUi) };
            }
            // offline: fall back to the next choice
            return HeroArt.Pick(background, Turned(Size(background), bgFraming), bgFraming, banner, Size(banner), entry.BannerFraming, null, cover, Size(cover), explicitBanner);
        }
        return choice;
    }

    // ---------- Frosted glass (v1.10) ----------

    /// <summary>The blurred backdrop of one artwork (or a soft gradient) and the tint that keeps text readable on it.</summary>
    public sealed record GlassArt(string Key, BitmapSource? Image, Color A, Color B, Color C, double Tint);

    private static readonly Dictionary<string, GlassArt> GlassCache = new(StringComparer.OrdinalIgnoreCase);

    private bool Glass => S.Settings.GlassEnabled;

    /// <summary>
    /// Wide artwork: decoded small and box-blurred once (the window scales the result up; nothing blurs per frame), with
    /// the tint opacity measured on the blurred pixels (<see cref="GlassTint"/>). Covers and missing art: a soft gradient
    /// from the artwork's colours (a portrait cover is never enlarged into a blurred wallpaper).
    /// </summary>
    private static GlassArt GlassFor(string? path, HeroDisplay display, Color left, Color mid, Color right)
    {
        static Color Lift(Color c, double k) => Color.FromRgb((byte)Math.Min(255, c.R * k + 10), (byte)Math.Min(255, c.G * k + 6), (byte)Math.Min(255, c.B * k + 8));
        GlassArt Gradient() => new($"gradient|{left}|{mid}|{right}", null, Lift(left, 1.7), Lift(mid, 1.5), Lift(right, 1.7), GlassTint.MinOpacity);
        if (path is null || display != HeroDisplay.Wide) return Gradient();
        lock (GlassCache)
            if (GlassCache.TryGetValue(path, out var hit)) return hit;
        var sw = Stopwatch.StartNew();
        GlassArt result;
        var soft = Art.LoadSoft(path, 160, 6);
        if (soft is null) result = Gradient();
        else
        {
            int w = soft.PixelWidth, h = soft.PixelHeight;
            var px = new byte[w * h * 4];
            soft.CopyPixels(px, w * 4, 0);
            // A little more colour than the raw blur (pale art otherwise turns grey under the tint).
            for (int i = 0; i < px.Length; i += 4)
            {
                double l = 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
                for (int c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp(Math.Round(l + (px[i + c] - l) * 1.3), 0, 255);
            }
            var boosted = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            boosted.Freeze();
            double tint = GlassTint.RequiredOpacity(px, w, h, 0x15, 0x0F, 0x11);
            result = new GlassArt(path, boosted, left, mid, right, tint);
            Log.Info($"Glass backdrop for {Path.GetFileName(path)}: {w}x{h} blurred, tint {tint:0.00} ({sw.ElapsedMilliseconds} ms)");
        }
        lock (GlassCache)
        {
            if (GlassCache.Count > 24) GlassCache.Clear();
            GlassCache[path] = result;
        }
        return result;
    }

    private bool _glassFrontIsA;
    private string? _glassKey;

    /// <summary>Cross-fades the glass backdrop to the selected edition's (static images; one opacity animation per switch).</summary>
    private void ShowGlass(GlassArt? art)
    {
        if (!Glass || art is null) return;
        if (art.Key == _glassKey) return;
        _glassKey = art.Key;
        var fade = new Duration(TimeSpan.FromMilliseconds(380));
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        var front = _glassFrontIsA ? GlassA : GlassB;
        var back = _glassFrontIsA ? GlassB : GlassA;
        if (art.Image is { } img)
        {
            back.Source = img;
            back.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade) { EasingFunction = ease });
            front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade) { EasingFunction = ease });
            _glassFrontIsA = !_glassFrontIsA;
            GlassGradient.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
        }
        else
        {
            var g = new LinearGradientBrush(new GradientStopCollection { new(art.A, 0), new(art.B, 0.55), new(art.C, 1) }, new Point(0, 0), new Point(1, 1));
            g.Freeze();
            GlassGradient.Background = g;
            GlassGradient.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade));
            front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
            back.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
        }
        GlassTintLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(art.Tint, fade) { EasingFunction = ease });
        Log.Info($"Glass: {(art.Image is null ? "gradient" : Path.GetFileName(art.Key))}, tint {art.Tint:0.00}");
    }

    private static readonly Brush GlassFieldBrush = Frozen(new LinearGradientBrush(Color.FromArgb(0x2A, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90));
    private static readonly Brush GlassFieldHoverBrush = Frozen(new LinearGradientBrush(Color.FromArgb(0x38, 255, 255, 255), Color.FromArgb(0x18, 255, 255, 255), 90));
    private static readonly Brush GlassEdgeBrush = Frozen(new LinearGradientBrush(Color.FromArgb(0x52, 255, 255, 255), Color.FromArgb(0x1A, 255, 255, 255), 90));
    private static readonly Brush GlassButtonBrush = Frozen(new LinearGradientBrush(Color.FromArgb(0x24, 255, 255, 255), Color.FromArgb(0x0A, 255, 255, 255), 90));
    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    /// <summary>
    /// Glass on or off: the backdrop, the bar and strip highlights, and glass fills for the search field and outline buttons
    /// (window-level overrides of the shared brushes, so dialogs keep the standard look). The banner, covers, screenshots,
    /// text and Play stay as they are. Independent of window transparency (nothing outside the window shows through).
    /// </summary>
    private void ApplyGlassChrome()
    {
        bool on = Glass;
        var fade = new Duration(TimeSpan.FromMilliseconds(300));
        if (on)
        {
            GlassHost.Visibility = Visibility.Visible;
            GlassHost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade));
            Resources["GlassBrush"] = GlassFieldBrush;
            Resources["GlassHoverBrush"] = GlassFieldHoverBrush;
            Resources["GlassBorderBrush"] = GlassEdgeBrush;
            Resources["T_1A140F11"] = GlassButtonBrush; // outline buttons (Add, Filter, Controller, More, Artwork)
        }
        else
        {
            _glassKey = null;
            var a = new DoubleAnimation(0, fade);
            a.Completed += (_, _) => { if (!Glass) GlassHost.Visibility = Visibility.Collapsed; };
            GlassHost.BeginAnimation(OpacityProperty, a);
            foreach (var k in new[] { "GlassBrush", "GlassHoverBrush", "GlassBorderBrush", "T_1A140F11" }) Resources.Remove(k);
        }
        TopBarSheen.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        HeroBottomShadeLayer.Opacity = on ? 0.6 : 1;
        if (on) ShowAmbient(null, null); // glass replaces the Library backdrop
        ApplyHeroFade();
        if (on)
        {
            // Glass replaces the soft shelf glow.
            foreach (var g in new UIElement[] { BgA, BgB, BgShade }) { g.BeginAnimation(OpacityProperty, null); g.Opacity = 0; }
            _glowShown = null;
        }
        ApplyTransparency();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double?> SubjectCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Automatic subject position of a wide picture (0..1 of its width), used while its focus point is still centred.
    /// Computed once per file from a small decode; the Edit preview uses the same value.
    /// </summary>
    public static double? SubjectFor(string? path)
    {
        if (path is null) return null;
        return SubjectCache.GetOrAdd(path, p =>
        {
            try
            {
                if (Art.Load(p, 192) is not { } small) return null;
                var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                int w = bgra.PixelWidth, h = bgra.PixelHeight;
                var px = new byte[w * h * 4];
                bgra.CopyPixels(px, w * 4, 0);
                var x = ArtSubject.EstimateX(px, w, h);
                Log.Info($"Artwork subject for {Path.GetFileName(p)}: {(x is double v ? $"{v:0.00} of the width" : "unclear (centre)")}");
                return x;
            }
            catch (Exception ex) { Log.Warn($"Subject estimate failed for {Path.GetFileName(p)}: {ex.Message}"); return null; }
        });
    }

    /// <summary>The no-artwork gradient in the current theme (warm-dark, or neutral grey when following artwork).</summary>
    private static HeroVisual ThemedNeutral()
    {
        var n = HeroVisual.Neutral;
        var p = ThemeService.Current;
        return n with { Left = ThemeService.Map(n.Left), Mid = ThemeService.Map(n.Mid), Right = ThemeService.Map(n.Right), Key = $"neutral|{p.Name}|{p.AccentHue:0}|{p.BaseHue:0}" };
    }

    /// <summary>Gradient colours from the artwork itself (neutral when there is none).</summary>
    private static readonly Dictionary<string, (DateTime Stamp, (Color, Color, Color) Colors)> ScenePaletteCache = new(StringComparer.OrdinalIgnoreCase);

    private static (Color Left, Color Mid, Color Right) Palette(string? path)
    {
        var n = HeroVisual.Neutral;
        if (path is null) return (n.Left, n.Mid, n.Right);
        // v1.74.1 cached per file (and its write time): 1.74 decoded the whole file again on every scene change (a 3840×2880 PNG took
        // ~0.3 s after its shown band was already decoded), which is most of the wait before a page's wallpaper appears
        DateTime stamp = default;
        try { stamp = System.IO.File.GetLastWriteTimeUtc(path); } catch { }
        lock (ScenePaletteCache) if (ScenePaletteCache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Colors;
        var colors = PaletteUncached(path);
        lock (ScenePaletteCache) { if (ScenePaletteCache.Count > 512) ScenePaletteCache.Clear(); ScenePaletteCache[path] = (stamp, colors); }
        return colors;
    }

    /// <summary>v1.74.1 the cached colours only (null when they would need a decode).</summary>
    private static (Color Left, Color Mid, Color Right)? PalettePeek(string? path)
    {
        if (path is null) return Palette(null);
        DateTime stamp = default;
        try { stamp = System.IO.File.GetLastWriteTimeUtc(path); } catch { }
        lock (ScenePaletteCache) return ScenePaletteCache.TryGetValue(path, out var hit) && hit.Stamp == stamp ? hit.Colors : null;
    }

    private static (Color Left, Color Mid, Color Right) PaletteUncached(string path)
    {
        var n = HeroVisual.Neutral;
        if (Art.Load(path, 48) is not { } small) return (n.Left, n.Mid, n.Right);
        try
        {
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var px = new byte[w * h * 4];
            bgra.CopyPixels(px, w * 4, 0);
            var (l, m, r) = ArtPalette.Sample(px, w, h);
            static Color C(ArtPalette.Rgb x) => Color.FromRgb(x.R, x.G, x.B);
            return (C(l), C(m), C(r));
        }
        catch { return (n.Left, n.Mid, n.Right); }
    }

    /// <summary>Decoded artwork, most recent first. Width 0 = the small pre-blurred version used for the shelf glow.</summary>
    private BitmapSource? LoadCached(string path, int width, bool peek = false)
    {
        string key = $"{path}|{width}";
        lock (_bgCache)
            if (_bgCache.TryGetValue(key, out var hit)) { _bgOrder.Remove(key); _bgOrder.AddFirst(key); return hit; }
        if (peek) return null; // v1.74.1 memory only
        var bmp = width == 0 ? Art.LoadSoft(path) : Art.Load(path, width);
        if (bmp is null) return null;
        lock (_bgCache)
        {
            _bgCache[key] = bmp; _bgOrder.AddFirst(key);
            while (_bgOrder.Count > 8) { _bgCache.Remove(_bgOrder.Last!.Value); _bgOrder.RemoveLast(); }
        }
        return bmp;
    }

    /// <summary>
    /// v1.67 the part of a wallpaper that a Fill-framed screen of <paramref name="frameW"/>×<paramref name="frameH"/> pixels shows (plus two
    /// pixels around it), decoded alone and kept in the same cache under its own key; null when that part is most of the picture
    /// (nothing to save) or the sizes are unknown. Drawn with neutral Fill framing it covers the screen exactly as the whole picture did.
    /// </summary>
    private BitmapSource? LoadBandCached(string path, int decodeWidth, ImageSize native, ArtFraming framing, double frameW, double frameH, bool peek = false)
    {
        if (frameW < 16 || frameH < 16) return null;
        // v1.83.1 the band in the file's pixels (SourceRect's coordinates) and its own decode width: 1.67–1.83 passed decoded-pixel
        // coordinates and the whole decode width, so a picture wider than the decode width showed a zoomed top-left piece
        if (ArtFramingMath.ShownBand(native.Width, native.Height, decodeWidth, frameW, frameH, framing) is not { } b) return null; // most of it is shown anyway
        double dw = Math.Min(decodeWidth, native.Width), dh = Math.Max(1, Math.Round(native.Height * dw / native.Width));
        var band = new Int32Rect(b.X, b.Y, b.Width, b.Height);
        string key = $"{path}|{decodeWidth}|band {band} as {b.DecodeWidth}";
        lock (_bgCache)
            if (_bgCache.TryGetValue(key, out var hit)) { _bgOrder.Remove(key); _bgOrder.AddFirst(key); return hit; }
        if (peek) return null; // v1.74.1 memory only
        var bmp = Art.LoadBand(path, b.DecodeWidth, band);
        if (bmp is null) return null;
        Log.Info($"TV scene: {System.IO.Path.GetFileName(path)} {native.Width}x{native.Height} decoded as its shown band {bmp.PixelWidth}x{bmp.PixelHeight} (file pixels {band.X},{band.Y} {band.Width}x{band.Height}) " +
                 $"(whole picture at this width {dw:0}x{dh:0}: {dw * dh * 4 / 1048576:0} MB, band {bmp.PixelWidth * (double)bmp.PixelHeight * 4 / 1048576:0} MB)");
        lock (_bgCache)
        {
            _bgCache[key] = bmp; _bgOrder.AddFirst(key);
            while (_bgOrder.Count > 8) { _bgCache.Remove(_bgOrder.Last!.Value); _bgOrder.RemoveLast(); }
        }
        return bmp;
    }

    private void ShowHero(HeroVisual visual, double? aspect, BitmapSource? soft)
    {
        bool aspectChanged = !Nullable.Equals(_heroAspect, aspect);
        _heroAspect = aspect;
        if (aspectChanged) UpdateMainLayout();
        ShowGlow(soft);

        var front = _heroFrontIsA ? HeroA : HeroB;
        var back = _heroFrontIsA ? HeroB : HeroA;
        if (visual.Key == _heroKey) { front.Visual = visual; return; } // same picture: just reframe
        _heroKey = visual.Key;
        var fade = new Duration(TimeSpan.FromMilliseconds(360));
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        back.Visual = visual;
        back.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade) { EasingFunction = ease });
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade) { EasingFunction = ease });
        _heroFrontIsA = !_heroFrontIsA;
    }

    private bool _glowFrontIsA;
    private BitmapSource? _glowShown;

    /// <summary>Soft, pre-blurred glow of the artwork behind the shelf (Settings → background). Fades between editions.</summary>
    private void ShowGlow(BitmapSource? soft)
    {
        if (ReferenceEquals(soft, _glowShown)) return;
        _glowShown = soft;
        var front = _glowFrontIsA ? BgA : BgB;
        var back = _glowFrontIsA ? BgB : BgA;
        var fade = new Duration(TimeSpan.FromMilliseconds(380));
        if (soft is null)
        {
            front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
            back.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
        }
        else
        {
            back.Source = soft;
            back.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, fade));
            front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
            _glowFrontIsA = !_glowFrontIsA;
        }
        BgShade.BeginAnimation(OpacityProperty, new DoubleAnimation(soft is null ? 0 : 1, fade));
    }

    // ---------- Top bar fit (v1.11) ----------

    private void TopBar_SizeChanged(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) FitTopBar(); }

    private bool _topBarCompact;

    /// <summary>
    /// With a larger Text size or a narrow window, the bar's labels (title, Library/Continue, Add, Settings) collapse to their
    /// icons before anything is pushed off the edge; tooltips and accessible names stay. The caption buttons always fit.
    /// </summary>
    private void FitTopBar()
    {
        double width = TopBar.ActualWidth;
        if (width <= 0) return;
        var labels = new FrameworkElement[] { AppTitleText, NavLibraryText, NavContinueText, NavWishlistText, AddText, SettingsText }; // v1.22: Want to read too
        foreach (var l in labels) l.Visibility = Visibility.Visible;
        // Room the fixed parts need: everything except the search box, plus the search box's minimum.
        double need = 0;
        if (TopBar.Child is Grid g)
            foreach (UIElement c in g.Children)
            {
                if (c is System.Windows.Shapes.Rectangle { IsHitTestVisible: false } || ReferenceEquals(c, SearchHost)) continue;
                c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                need += c.DesiredSize.Width;
            }
        need += 170 + 24;
        bool compact = need > width;
        foreach (var l in labels) l.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (compact != _topBarCompact) { _topBarCompact = compact; Log.Info($"Top bar {(compact ? "compact (icons only)" : "full")} at {width:0} px, text {TextScale.UserScale:P0}"); }
        // The Ctrl+F hint only while the search box is wide enough for it.
        CtrlFHint.Opacity = SearchHost.ActualWidth >= 250 ? 1 : 0;
    }

    // ---------- Library backdrop (v1.12) ----------

    /// <summary>The warm theme's base colour (mapped to the current theme) that the backdrop darkens toward.</summary>
    private static readonly Color BackdropBase = Color.FromRgb(0x15, 0x0F, 0x11);

    private static readonly Dictionary<string, BackdropArt> BackdropCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// v1.12: the continuation of one artwork below the banner (see <see cref="ArtBackdrop"/>). Wide art: decoded at 480 px,
    /// mirrored below itself with the subject's column filled from the sky beside it, blurred twice (light / soft), and the
    /// tint that keeps About readable measured on the mirrored part. A portrait cover: no picture (its colours continue).
    /// </summary>
    private static BackdropArt? BackdropFor(string path, HeroDisplay display, ArtFraming? framing, double? autoSubject)
    {
        if (display == HeroDisplay.Portrait) return new BackdropArt($"portrait|{path}", null, null, 0.5);
        if (display != HeroDisplay.Wide) return null;
        double subject = ArtFramingMath.SubjectX((framing ?? ArtFraming.Default).Normalize(), autoSubject);
        string key = $"{path}|{subject:0.00}";
        lock (BackdropCache)
            if (BackdropCache.TryGetValue(key, out var hit)) return hit;
        var sw = Stopwatch.StartNew();
        if (Art.Load(path, 480) is not { } src) return null;
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        var ext = ArtBackdrop.Extend(px, w, h, subject);
        var light = (byte[])ext.Clone();
        Core.Models.BoxBlur.Apply(light, w, h * 2, Math.Max(2, w / 220));
        var strong = ext;
        Core.Models.BoxBlur.Apply(strong, w, h * 2, Math.Max(3, w / 90));
        // Readability is measured where text sits: the mirrored half, after the soft blur.
        var lower = new byte[w * h * 4];
        Buffer.BlockCopy(strong, w * h * 4, lower, 0, lower.Length);
        double tint = GlassTint.RequiredOpacity(lower, w, h, BackdropBase.R, BackdropBase.G, BackdropBase.B, maxLuminance: 0.1, percentile: 0.9);
        BitmapSource Bmp(byte[] b) { var x = BitmapSource.Create(w, h * 2, 96, 96, PixelFormats.Bgra32, null, b, w * 4); x.Freeze(); return x; }
        var result = new BackdropArt(key, Bmp(light), Bmp(strong), tint);
        Log.Info($"Library backdrop for {Path.GetFileName(path)}: {w}x{h * 2}, subject {subject:0.00}, tint {tint:0.00} ({sw.ElapsedMilliseconds} ms)");
        lock (BackdropCache)
        {
            if (BackdropCache.Count > 24) BackdropCache.Clear();
            BackdropCache[key] = result;
        }
        return result;
    }

    private bool _ambientFrontIsA;
    private string? _ambientKey = "";
    private double _heroFade = 1;

    /// <summary>The banner's lower fade where the backdrop continues it (alpha of the base colour at the banner's bottom edge).</summary>
    private static double Junction(BackdropArt art) => art.Strong is null ? 0.35 : Math.Clamp(art.Tint - 0.22, 0.3, 0.55);

    /// <summary>Cross-fades the Library backdrop (two static layers; one opacity animation per switch).</summary>
    private void ShowAmbient(BackdropArt? art, HeroVisual? visual)
    {
        bool enabled = S.Settings.BackgroundEnabled && !Glass;
        if (!enabled || visual is null) art = null;
        string key = art is null ? "" : $"{art.Key}|{visual!.Key}";
        var fade = new Duration(TimeSpan.FromMilliseconds(380));
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        var front = _ambientFrontIsA ? AmbientA : AmbientB;
        var back = _ambientFrontIsA ? AmbientB : AmbientA;
        var frontEdge = _ambientFrontIsA ? EdgeA : EdgeB;
        var backEdge = _ambientFrontIsA ? EdgeB : EdgeA;
        if (key == _ambientKey)
        {
            if (art is not null) { front.Show(visual!, art, Junction(art)); frontEdge.Show(visual!, art, 0); } // same picture: reframed
            return;
        }
        _ambientKey = key;
        if (art is null)
        {
            foreach (var l in new UIElement[] { front, back, frontEdge, backEdge }) l.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade));
            _heroFade = 1;
            ApplyHeroFade();
            Log.Info("Library surface: theme background (no artwork)");
            return;
        }
        back.Show(visual!, art, Junction(art));
        backEdge.Show(visual!, art, 0);
        foreach (var l in new UIElement[] { back, backEdge }) l.BeginAnimation(OpacityProperty, new DoubleAnimation(1, fade) { EasingFunction = ease });
        foreach (var l in new UIElement[] { front, frontEdge }) l.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fade) { EasingFunction = ease });
        _ambientFrontIsA = !_ambientFrontIsA;
        // HeroBottomFade ends at 0.9 alpha: its opacity sets the banner's bottom edge to the backdrop's first row.
        _heroFade = Junction(art) / 0.9;
        ApplyHeroFade();
        Log.Info($"Library surface: {(art.Strong is null ? "cover colours" : "artwork continued")}, tint {art.Tint:0.00}, edge {Junction(art):0.00}");
    }

    private static readonly LinearGradientBrush GlassHeroMask = MakeGlassHeroMask();
    private static LinearGradientBrush MakeGlassHeroMask()
    {
        var b = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Black, 0), new(Colors.Black, 0.5), new(Color.FromArgb(0xB0, 0, 0, 0), 0.72), new(Color.FromArgb(0x40, 0, 0, 0), 0.9), new(Colors.Transparent, 1),
        }, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    private void ApplyHeroFade()
    {
        // v1.19 glass: the banner's artwork itself fades out over its lower part (opacity mask), so the frosted surface, made
        // from the same artwork, shows through gradually; only a light darkening remains for the title. No seam, no dark band.
        HeroArtHost.OpacityMask = Glass ? GlassHeroMask : null;
        double target = _heroFade * (Glass ? 0.22 : 1);
        HeroBottomFadeLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(target, new Duration(TimeSpan.FromMilliseconds(380))));
    }

    // ---------- Back to selected (v1.10) ----------

    private ShelfReveal _reveal = ShelfReveal.Visible;

    /// <summary>The selected cover's poster element on the shelf, if it has one.</summary>
    private FrameworkElement? SelectedPoster()
    {
        if (_vm.Selected is not { } sel) return null;
        if (Library.ItemContainerGenerator.ContainerFromItem(sel) is not ListBoxItem item || !item.IsVisible) return null;
        return FindChild<TiltPoster>(item) ?? (FrameworkElement)item;
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Where the selected cover is now (diagnostics and the button).</summary>
    public ShelfReveal SelectedReveal()
    {
        if (_vm.Selected is not { } sel || _vm.IsEmpty || _vm.Page != LibraryPage.Library) return ShelfReveal.Visible;
        if (!_vm.View.Contains(sel)) return ShelfReveal.Hidden;
        if (SelectedPoster() is not { } poster || PageScroll.ViewportHeight <= 0) return ShelfReveal.Visible;
        double top;
        try { top = poster.TransformToAncestor(PageScroll).Transform(new Point()).Y; }
        catch (InvalidOperationException) { return ShelfReveal.Visible; }
        return ShelfRevealMath.Classify(top, poster.ActualHeight, PageScroll.ViewportHeight);
    }

    private void UpdateBackToSelected()
    {
        var r = SelectedReveal();
        if (r != _reveal) Log.Info($"Selected cover: {r}");
        _reveal = r;
        bool show = r != ShelfReveal.Visible;
        if (!show) HiddenNotice.Visibility = Visibility.Collapsed;
        BackToSelectedHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BackToSelectedGlyph.Text = r == ShelfReveal.Below ? "" : r == ShelfReveal.Hidden ? "" : "";
        BackToSelectedText.Text = r == ShelfReveal.Hidden ? "Selected edition is hidden" : "Back to selected";
        System.Windows.Automation.AutomationProperties.SetName(BackToSelectedButton, BackToSelectedText.Text);
    }

    private void QueueBackToSelected() => Dispatcher.BeginInvoke(UpdateBackToSelected, DispatcherPriority.Loaded);

    /// <summary>Scrolls the page so the selected cover is in view. Selection, filters, search and the gallery tab stay as they are.</summary>
    private void BackToSelected_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedReveal();
        if (r == ShelfReveal.Hidden) { ShowHiddenNotice(); return; }
        ScrollSelectedIntoView(focus: true);
    }

    private void ScrollSelectedIntoView(bool focus)
    {
        if (SelectedPoster() is not { } poster) return;
        double top = poster.TransformToAncestor(PageScroll).Transform(new Point()).Y;
        double target = ShelfRevealMath.TargetOffset(PageScroll.VerticalOffset, top, poster.ActualHeight, PageScroll.ViewportHeight, margin: 36);
        Log.Info($"Back to selected: '{_vm.Selected}' scroll {PageScroll.VerticalOffset:0} -> {target:0}");
        _smooth.ScrollTo(target);
        if (focus && Library.ItemContainerGenerator.ContainerFromItem(_vm.Selected!) is ListBoxItem item)
            Dispatcher.BeginInvoke(() => item.Focus(), DispatcherPriority.Input); // arrow keys continue from the selected cover
    }

    /// <summary>The selected edition is filtered or searched away: say why and offer (never perform) the fix.</summary>
    private void ShowHiddenNotice()
    {
        if (_vm.Selected is not { } sel) return;
        string name = $"“{sel.Title}”";
        if (!string.IsNullOrWhiteSpace(_vm.SearchText))
        {
            HiddenNoticeText.Text = $"{name} doesn't match the search “{_vm.SearchText.Trim()}”, so its cover isn't on the shelf.";
            HiddenShowButton.Content = "Clear search";
            HiddenKeepButton.Content = "Keep search";
        }
        else if (_vm.HasActiveFilter)
        {
            HiddenNoticeText.Text = $"{name} is hidden by the filter: {_vm.FilterLabel}. The filter stays on unless you clear it.";
            HiddenShowButton.Content = "Clear filter";
            HiddenKeepButton.Content = "Keep filter";
        }
        else
        {
            HiddenNoticeText.Text = $"{name} hasn't been played yet, so it isn't on Continue Playing.";
            HiddenShowButton.Content = "Show in Library";
            HiddenKeepButton.Content = "Stay here";
        }
        System.Windows.Automation.AutomationProperties.SetName(HiddenKeepButton, (string)HiddenKeepButton.Content);
        HiddenNotice.Visibility = Visibility.Visible;
        HiddenShowButton.Focus();
        Log.Info($"Back to selected: '{sel}' is hidden ({(string.IsNullOrWhiteSpace(_vm.SearchText) ? _vm.HasActiveFilter ? $"filter {_vm.Filter.Describe()}" : "Continue page" : "search")}); asked the user");
    }

    private void HiddenShow_Click(object sender, RoutedEventArgs e)
    {
        var sel = _vm.Selected;
        HiddenNotice.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(_vm.SearchText)) _vm.SearchText = "";
        else if (_vm.HasActiveFilter) { _vm.Filter = LibraryFilter.None; Log.Info("Shelf filter cleared (to show the selected edition)"); }
        else _vm.Page = LibraryPage.Library;
        if (sel is not null && !ReferenceEquals(_vm.Selected, sel)) _vm.Selected = sel; // the selection is kept
        Dispatcher.BeginInvoke(() => { ScrollSelectedIntoView(focus: true); UpdateBackToSelected(); }, DispatcherPriority.Loaded);
    }

    private void HiddenKeep_Click(object sender, RoutedEventArgs e)
    {
        HiddenNotice.Visibility = Visibility.Collapsed;
        BackToSelectedButton.Focus();
    }

    // ---------- Description and screenshot overlays ----------

    private void ReadMore_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is null) return;
        DescriptionScroll.ScrollToTop();
        DescriptionOverlay.Visibility = Visibility.Visible;
        DescriptionCloseButton.Focus();
        Log.Info($"Read more: '{_vm.Selected}'");
    }

    /// <summary>One picture in the viewer: a VNDB screenshot (via the screenshot cache) or a personal file.</summary>
    private sealed record ViewerItem(VndbImage? Vndb, PersonalShot? Personal, string? File = null, string? Label = null, int Turn = 0); // v1.56 File: a My Artwork picture (v1.62 Turn: its saved orientation)
    private List<ViewerItem> _viewerItems = new();
    private int _viewerIndex, _viewerVersion;
    private IInputElement? _focusBeforeOverlay;

    private void Shot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ViewModels.ShotItem item }) OpenViewer(item.Index, item.IsPersonal);
    }

    private void ViewAll_Click(object sender, RoutedEventArgs e) => OpenViewer(0, _galleryTab == GalleryTab.Mine);

    /// <summary>Open the large viewer at one picture of the selected edition's VNDB or personal screenshots.</summary>
    public void OpenViewer(int index, bool personal = false)
    {
        if (_vm.Selected is not { } sel) return;
        var items = personal
            ? sel.Personal.Select(p => new ViewerItem(null, p)).ToList()
            : sel.Gallery.Select(g => new ViewerItem(g, null)).ToList();
        if (items.Count == 0) return;
        _focusBeforeOverlay = Keyboard.FocusedElement;
        _viewerEntryId = sel.Id;
        _viewerWantId = null; UpdateViewerArtActions(); // v1.31 a library edition: Set as banner, not the saved-title actions
        ViewerSetBanner.Visibility = Visibility.Visible; // v1.24: hidden for Want to read screenshots
        _viewerItems = items;
        _viewerIndex = Math.Clamp(index, 0, items.Count - 1);
        ViewerOverlay.Visibility = Visibility.Visible;
        if (_tv && Animate) PanelEntrance(ViewerOverlay, 150, 0); // v1.25
        ResetViewerChrome(); // v1.25 toolbar shown, sized for TV
        ViewerClose.Focus();
        ShowViewerImage();
        Log.Info($"Viewer: {(personal ? "my screenshots" : "VNDB")} {_viewerIndex + 1}/{items.Count} for '{sel}'");
    }

    private void ShowViewerImage()
    {
        int v = ++_viewerVersion;
        var item = _viewerItems[_viewerIndex];
        ViewerPrev.IsEnabled = _viewerIndex > 0;
        ViewerNext.IsEnabled = _viewerIndex < _viewerItems.Count - 1;
        ViewerLoading.Visibility = Visibility.Visible;
        ViewerLoading.Text = "Loading…";
        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        int decode = (int)Math.Clamp(ActualWidth * dpi, 960, 3840);
        string counter = $"{_viewerIndex + 1} / {_viewerItems.Count}";
        if (item.Vndb is { } shot)
        {
            ViewerCaption.Text = $"{counter}   ·   {shot.Width}×{shot.Height}   ·   from VNDB";
            // The cached thumbnail shows at once; the full image replaces it when ready.
            var thumbPath = shot.Thumbnail is { } tu ? S.Screenshots.TryGet(tu) : null;
            ViewerImage.Source = thumbPath is null ? null : Art.Load(thumbPath, 480);
        }
        else if (item.File is { } artFile)
        {
            ViewerCaption.Text = $"{counter}   ·   My Artwork   ·   {item.Label}";
            ViewerImage.Source = null;
            _ = artFile;
        }
        else
        {
            var p = item.Personal!;
            ViewerCaption.Text = $"{counter}   ·   {(p.FromSteam ? "Steam screenshot" : "VN Library capture")}   ·   {p.TakenUtc.ToLocalTime():g}";
            ViewerImage.Source = null;
        }
        Task.Run(async () =>
        {
            if (item.Vndb is { } sh)
            {
                var path = await S.Screenshots.GetAsync(sh.Url);
                return path is null ? null : Art.Load(path, Math.Min(decode, sh.Width));
            }
            string local = item.File ?? item.Personal!.Path; // v1.56 My Artwork: the kept file itself
            if (item.File is not null && item.Turn % 360 != 0) return Art.LoadTurned(local, decode, item.Turn); // v1.62 as the wallpaper shows it
            var full = Art.Load(local, 0); // native size: the capture's own resolution
            return full is { PixelWidth: > 0 } && full.PixelWidth > decode ? Art.Load(local, decode) : full;
        }).ContinueWith(t =>
        {
            if (v != _viewerVersion || ViewerOverlay.Visibility != Visibility.Visible) return;
            if (t.IsFaulted || t.Result is null)
            {
                ViewerLoading.Text = item.Vndb is null ? "Couldn't open this screenshot file." : "Couldn't load this screenshot. You may be offline.";
                return;
            }
            ViewerImage.Source = t.Result;
            ViewerLoading.Visibility = Visibility.Collapsed;
            if (item.File is { } af && Art.PixelSize(af) is { } apx) ViewerCaption.Text = item.Turn is 90 or 270 ? $"{counter}   ·   {apx.Height}×{apx.Width} (turned {item.Turn}°)   ·   My Artwork   ·   {item.Label}" : $"{counter}   ·   {apx.Width}×{apx.Height}   ·   My Artwork   ·   {item.Label}";
            if (item.Personal is { } pp)
            {
                var (w, h) = Art.PixelSize(pp.Path) ?? (t.Result.PixelWidth, t.Result.PixelHeight);
                ViewerCaption.Text = $"{counter}   ·   {w}×{h}   ·   {(pp.FromSteam ? "Steam screenshot" : "VN Library capture")}   ·   {pp.TakenUtc.ToLocalTime():g}";
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The edition whose screenshots the viewer shows (Set as banner applies to this one only).</summary>
    private Guid _viewerEntryId;

    /// <summary>
    /// Set as banner (v1.10): the full image (VNDB: the cached full-size file, never the thumbnail; mine: the file itself)
    /// opens in the artwork editor's framing preview for the viewer's edition. Nothing changes until Save there; the
    /// source picture is copied into the edition's artwork folder and left untouched.
    /// </summary>
    private async void ViewerSetBanner_Click(object sender, RoutedEventArgs e)
    {
        if (_viewerItems.Count == 0 || _vm.Entries.FirstOrDefault(x => x.Id == _viewerEntryId) is not { } vm) return;
        var item = _viewerItems[_viewerIndex];
        int index = _viewerIndex + 1, count = _viewerItems.Count;
        string? path;
        string label;
        ViewerSetBanner.IsEnabled = false;
        try
        {
            if (item.Vndb is { } shot)
            {
                ViewerLoading.Visibility = Visibility.Visible;
                ViewerLoading.Text = "Getting the full-size screenshot…";
                path = await S.Screenshots.GetAsync(shot.Url);
                label = $"VNDB screenshot {index} of {count}";
            }
            else
            {
                path = item.Personal!.Path;
                label = $"{(item.Personal.FromSteam ? "Steam screenshot" : "VN Library capture")} {index} of {count}";
            }
        }
        finally { ViewerSetBanner.IsEnabled = true; }
        if (path is null || !File.Exists(path) || Art.PixelSize(path) is not { } size)
        {
            ViewerLoading.Visibility = Visibility.Visible;
            ViewerLoading.Text = "Couldn't get the full-size image. You may be offline.";
            return;
        }
        Log.Info($"Set as banner: {label} ({size.Width}x{size.Height}) for {vm.Id} ('{vm}')");
        CloseOverlays();
        EditEntry(vm, EditSection.Artwork, new BannerPreset(path, $"{label} · {size.Width}×{size.Height}"));
    }

    private void ViewerPrev_Click(object sender, RoutedEventArgs e) => StepViewer(-1);
    private void ViewerNext_Click(object sender, RoutedEventArgs e) => StepViewer(+1);

    private void StepViewer(int delta)
    {
        int next = Math.Clamp(_viewerIndex + delta, 0, _viewerItems.Count - 1);
        if (next == _viewerIndex) return;
        _viewerIndex = next;
        ShowViewerImage();
    }

    private void CloseOverlay_Click(object sender, RoutedEventArgs e) => CloseOverlays();
    private void Overlay_BackgroundClick(object sender, MouseButtonEventArgs e) { CloseOverlays(); e.Handled = true; }


    private void CloseOverlays()
    {
        bool wasDescription = DescriptionOverlay.Visibility == Visibility.Visible;
        bool wasViewer = ViewerOverlay.Visibility == Visibility.Visible;
        bool wasDetails = DetailsOverlay.Visibility == Visibility.Visible;
        if (!wasDescription && !wasViewer && !wasDetails) return;
        DetailsOverlay.Visibility = Visibility.Collapsed;
        DescriptionOverlay.Visibility = Visibility.Collapsed;
        ViewerOverlay.Visibility = Visibility.Collapsed;
        ++_viewerVersion;
        ViewerImage.Source = null;
        if (wasViewer && _viewerArtClose is { } artBack) { int at = _viewerIndex; EndArtViewer(); artBack(at); return; } // v1.56 My Artwork: back to its frame
        // v1.24: Technical details opened from the TV game menu: back to that menu row.
        if (wasDetails && _tvOverlayReturn is { } back && _tv) { _tvOverlayReturn = null; back(); return; }
        _tvOverlayReturn = null;
        // v1.19 TV Details: Read more and the screenshots return to the control that opened them.
        if (_tv && TvDetailsOpen && wasViewer && ReturnFromViewerToStrip(_viewerIndex)) { QueueTvHints(); } // v1.29: the exact frame it showed last
        else if (_tv && TvDetailsOpen && _focusBeforeOverlay is FrameworkElement { IsVisible: true } tvf && TvDetails.IsAncestorOf(tvf)) { PadNavigator.SetFocus(tvf); TvDetailsReveal(tvf); QueueTvHints(); }
        else if (wasDescription && ReadMoreButton.IsVisible) ReadMoreButton.Focus();
        else if ((wasViewer || wasDetails) && _focusBeforeOverlay is UIElement { IsVisible: true } f) f.Focus();
        else if (_tv) EnsureTvFocus();
        else Library.Focus();
    }

    // ---------- VNDB ----------

    private void OpenVndb_Click(object sender, RoutedEventArgs e) => OpenVndbPage(_vm.Selected?.VndbUrl);

    private static void OpenVndbPage(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && (u.Host == "vndb.org" || u.Host.EndsWith(".vndb.org")))
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Warn(ex.Message); }
    }

    // v1.67 LinkVndb (Link to VNDB / Change VNDB link) moved to MainWindow.V167Vndb.cs

    // ---------- Persistence ----------

    private bool SaveLibrary()
    {
        try
        {
            // v1.45 VN Library entries to library.json (whichever shelf is shown), Game Shelf's to games.json
            S.Store.Save(VnModels);
            if (_gameShelfLoaded && GamesActive) return SaveGameShelf("library");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving library failed", ex);
            _vm.SetStatus($"Couldn't save the library: {ex.Message}", error: true);
            return false;
        }
    }

    private void SaveWindowState()
    {
        S.Settings.LastSelectedEntry = GamesActive ? _shelfMem[Core.Games.Shelf.Vn].Selected : _vm.Selected?.Id; // v1.45
        if (GamesActive) S.Settings.GameLastSelectedEntry = _vm.Selected?.Id;
        S.Settings.WindowMaximized = WindowState == WindowState.Maximized;
        S.Settings.PosterWidth = _vm.PosterWidth;
        S.Settings.ShowContinueBanner = _vm.ShowContinueBanner;
        if (_tv && _tvDesktop is { } d)
        {
            // v1.16: closed in TV Mode: keep the desktop window's size, not the fullscreen one.
            S.Settings.WindowMaximized = d.State == WindowState.Maximized;
            S.Settings.WindowWidth = d.Bounds.Width; S.Settings.WindowHeight = d.Bounds.Height;
        }
        else if (WindowState == WindowState.Normal) { S.Settings.WindowWidth = Width; S.Settings.WindowHeight = Height; }
        S.SaveSettings();
    }

    // ---------- Commands ----------

    private double _playSepW, _playLineW = double.PositiveInfinity;

    /// <summary>
    /// v1.28 "6 min played · Last played 2 days ago": the "·" only shows when both parts fit on one row of the column. When the
    /// line wraps (a large Text size, a narrow window) each part starts its own row and no separator is left hanging at a row's
    /// end. Decided from the column width, never from the line's own size, so it can't flip back and forth.
    /// </summary>
    private void UpdatePlayLineSeparator(EntryViewModel? vm, double columnW)
    {
        _playLineW = columnW;
        if (vm is null || !vm.HasPlayLineSeparator) { PlayLineSep.Visibility = Visibility.Collapsed; return; }
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        PlayLineSep.Visibility = Visibility.Visible;
        PlayLineSep.Measure(inf); PlayedText.Measure(inf); LastPlayedText.Measure(inf);
        if (PlayLineSep.DesiredSize.Width > 0) _playSepW = PlayLineSep.DesiredSize.Width;
        double need = PlayedText.DesiredSize.Width + _playSepW + LastPlayedText.DesiredSize.Width;
        double room = columnW - PlayLine.Margin.Left - PlayLine.Margin.Right;
        PlayLineSep.Visibility = need <= room + 0.5 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IdleActivity($"key {e.Key}")) { e.Handled = true; return; } // v1.38 the key that wakes the idle screen does nothing else
        if (WhatsNewKey(e)) return; // v1.61.2 modal
        if (WallOnlyKey(e)) return; // v1.61.2
        if (FavPickerKey(e)) return; // v1.61.2 Wallpaper Only: F8; any key while it shows only wakes
        if (V8DrawerKey(e)) return; // v1.78 Refine / Menu drawer
        if (AlKey(e)) return; // v1.82 Add local game
        if (TvPickKey(e)) return; // v1.82.1 TV Mode "What should I play?"
        if (AgKey(e)) return; // v1.76 Add games drawer
        if (CnKey(e)) return; // v1.75 New collection panel
        if (PanelKey(e)) return; // v1.62 Add from Steam / Quick Search: arrows, Enter, Esc, Space; letters go to its field
        // v1.38: keys get the same hold as the controller while a launched game is opening, closing or drawn over the launcher
        // (a second Enter while the game starts, the Esc/Enter that just closed the game). System keys (Alt+Tab, Alt+F4) pass.
        if (_arbiter is not null && e.Key != Key.System && !IsModifierOnly(e) && PadHeld() is { } held) { NotePadHeld($"Key {e.Key}", held); e.Handled = true; return; }
        if (!OskOpen && TextFieldOwnsKey(e)) return; // v1.48 a focused text field gets its letters (I, Space, Backspace…) before any shortcut
        BeginCueKey(e); // v1.28 TV interface sounds: this key is one input
        if (OskKeyDown(e)) return; // v1.25
        if (!TvSheetOpen && HandleMediaKey(e.Key)) { e.Handled = true; return; } // v1.59 trailer player / news reader: Esc, Space, F
        if (_tv && WelcomeKey(e)) return; // v1.26
        if (!_tv && DeskCollectionsKey(e)) return; // v1.25
        if (NoteOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseNoteEditor(save: false); e.Handled = true; }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { CloseNoteEditor(save: true); e.Handled = true; }
            return; // typing goes to the note
        }
        if (FrameEditorOpen) { if (FrameKey(e)) e.Handled = true; return; } // v1.31 artwork framing
        if (ViewerOverlay.Visibility == Visibility.Visible)
        {
            if (ViewerKey(e)) { e.Handled = true; return; } // v1.25 H / Ctrl+C / Ctrl+S
            if (e.Key == Key.Escape) { CloseOverlays(); e.Handled = true; }
            else if (e.Key == Key.Left) { StepViewer(-1); e.Handled = true; }
            else if (e.Key == Key.Right) { StepViewer(+1); e.Handled = true; }
            return;
        }
        if (DescriptionOverlay.Visibility == Visibility.Visible || DetailsOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseOverlays(); e.Handled = true; }
            else if (PageKeyScroll(e.Key)) e.Handled = true; // v1.21
            return;
        }
        if (_tv && TvControllerKey(e)) return; // v1.24 in-app Controller settings
        if (ShuffleOpen) { if (e.Key == Key.Escape) { CloseShuffle("Esc"); e.Handled = true; } return; } // v1.24 Pick something
        if (DiscoverKey(e)) return; // v1.24 Discover page
        if (_tv && TvSheetKey(e)) { e.Handled = true; return; } // v1.21 TV status sheet
        if (PickerOverlay.Visibility == Visibility.Visible) { if (PickerKey(e)) e.Handled = true; return; } // v1.18
        if (_tv) { if (TvKey(e)) e.Handled = true; return; }
        if (QueueKey(e)) { e.Handled = true; return; } // v1.18 Ctrl+Up / Ctrl+Down / Delete on a Play Next row
        if (ShotThumbKey(e)) { e.Handled = true; return; } // v1.26 Menu key / Shift+F10 / Ctrl+C / Ctrl+S on a Details thumbnail
        if (e.Key == Key.F11) { EnterTvMode("F11"); e.Handled = true; return; }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused) { _vm.SearchText = ""; Library.Focus(); e.Handled = true; }
        else if (e.Key == Key.F2 && _vm.Selected is not null) { Edit_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.Enter && Library.IsKeyboardFocusWithin && _vm.Selected is not null) { Launch(_vm.Selected, "Enter key"); e.Handled = true; }
    }

    private void Library_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject d
            && ItemsControl.ContainerFromElement(Library, d) is FrameworkElement { DataContext: EntryViewModel vm })
            Launch(vm, "double-click");
    }

    /// <summary>
    /// Only keyboard navigation (arrow keys, Tab) scrolls the page to the focused cover. Clicking a cover that is partly out
    /// of view, selecting from the Continue bar, startup focus and focus returning after a dialog never move the page, so
    /// the cover stays under the pointer and the banner and details update in place.
    /// </summary>
    private void Library_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_revealing) return;
        if (ReferenceEquals(e.TargetObject, Library) || InputManager.Current.MostRecentInputDevice is not KeyboardDevice) e.Handled = true;
    }

    private bool _revealing;

    /// <summary>Scrolls the page just enough to show a cover that was added, or moved by an edit (e.g. a new title sorts elsewhere).</summary>
    private void RevealInShelf(EntryViewModel vm) => Dispatcher.BeginInvoke(() =>
    {
        _revealing = true;
        try { Library.ScrollIntoView(vm); Library.UpdateLayout(); }
        finally { _revealing = false; }
    }, DispatcherPriority.Loaded);

    // ---------- Navigation ----------

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        Log.Info($"Navigate to {_vm.Page}");
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => OpenAddMenu((FrameworkElement)sender);

    private void OpenAddMenu(FrameworkElement target)
    {
        var menu = (ContextMenu)FindResource("AddMenu");
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>The hero's ⋯ button: the poster menu for the selected edition.</summary>
    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } sel) return;
        var menu = (ContextMenu)FindResource("PosterMenu");
        menu.DataContext = sel;
        menu.PlacementTarget = MoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>New editions belong to the Library page; switch there so they're visible.</summary>
    private void ShowInLibrary(EntryViewModel vm)
    {
        if (_vm.Page != LibraryPage.Library) _vm.Page = LibraryPage.Library;
        _vm.Selected = vm;
        RevealInShelf(vm);
    }

    private void AddLocal_Click(object sender, RoutedEventArgs e)
    {
        var entry = new LibraryEntry { Source = EntrySource.Local, Edition = "Standalone" };
        var dlg = new EditEntryWindow(entry, isNew: true) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        if (CatalogCardFor(dlg.Result) is { } card) // v1.59 the work is already a card without a copy: that card gets the executable
        {
            AttachCopy(card, dlg.Result, "Add local");
            ShowInLibrary(card);
            if (SaveLibrary()) _vm.SetStatus($"\"{card.Title}\" was already in your Library; this copy is now linked to it.");
            return;
        }
        var vm = new EntryViewModel(dlg.Result);
        _vm.Entries.Add(vm);
        ShowInLibrary(vm);
        if (SaveLibrary()) _vm.SetStatus($"Added \"{vm.Title}\" ({vm.Edition}).");
    }

    private void ImportSteam_Click(object sender, RoutedEventArgs e)
    {
        if (_tv && !GamesActive) { OpenAddFromSteam(TvAddButton.IsVisible ? TvAddButton : PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot, "VN Library Add"); return; } // v1.62 Add from Steam (v1.50 TV: the in-app picker)
        var existing = SteamImportRules.SteamAppIds(_vm.Entries.Select(x => x.Model));
        var dlg = new SteamImportWindow(existing) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Imported.Count == 0) return;
        CommitSteamImport(dlg.Imported, "dialog");
    }

    /// <summary>The chosen Steam editions into the active library (Desktop dialog and v1.50 TV picker); returns the added ones.</summary>
    private List<EntryViewModel> CommitSteamImport(List<LibraryEntry> imported, string how)
    {
        // v1.19: enforced here too (the library may have changed while the window was open).
        var imports = SteamImportRules.WithoutDuplicates(_vm.Entries.Where(x => !_steamView.ContainsKey(x.Id)).Select(x => x.Model), imported, out var skipped);
        foreach (var d in skipped) Log.Info($"Steam import: AppID {d.SteamAppId} ('{d.Title}') is already in the library; skipped");
        var added = new List<EntryViewModel>();
        if (imports.Count == 0) { _vm.SetStatus("Those Steam titles are already in your library."); return added; }
        EntryViewModel? first = null;
        int linked = 0;
        foreach (var entry in imports)
        {
            entry.ImportedTitle ??= entry.Title; // the Steam name stays searchable after a rename
            // v1.60.1 a new VN Library title starts in VN Input mode (VN Library's controller profile; the Steam Input warning asks
            // before its first launch). Game Shelf games keep Steam Input. Existing titles keep their saved choice (never touched here).
            SteamImportRules.ApplyNewTitleControllerDefaults(entry, gameShelf: GamesActive);
            // v1.59 a card without a copy for the same work (Link a copy, or VNDB lists this AppID for it) gets the Steam launch
            if ((_attachTarget is { } t && IsCatalogCard(t) ? t : CatalogCardFor(entry)) is { } card)
            {
                AttachCopy(card, entry, $"Steam import ({how})");
                added.Add(card); first ??= card; linked++;
                continue;
            }
            var vm = new EntryViewModel(entry);
            _vm.Entries.Add(vm);
            added.Add(vm);
            first ??= vm;
        }
        _ = ClassifyDemosAsync("Steam import", added); // v1.39 a demo is marked at once (Steam's app type)
        if (first is not null) ShowInLibrary(first);
        if (SaveLibrary()) _vm.SetStatus($"Imported {imports.Count} Steam {(imports.Count == 1 ? "title" : "titles")}.{(linked > 0 ? $" {linked} linked to {(linked == 1 ? "a card" : "cards")} already in your Library." : "")}{(skipped.Count > 0 ? $" {skipped.Count} already in your library were skipped." : "")}");
        Log.Info($"Steam import ({how}): {added.Count} added [{string.Join(", ", added.Select(a => a.Model.SteamAppId))}], {skipped.Count} skipped, into {(GamesActive ? "Game Shelf" : "VN Library")}");
        return added;
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } sel) EditEntry(sel, EditSection.Details);
    }

    /// <summary>Open the editor for one edition (not necessarily the selected one) at the given section.</summary>
    private void EditEntry(EntryViewModel target, EditSection section, BannerPreset? preset = null)
    {
        // Resolve by id, never by title: two editions may share a title.
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == target.Id);
        if (vm is null) return;
        Log.Info($"Edit {vm.Id} ('{vm}') at {section}{(ReferenceEquals(vm, _vm.Selected) ? "" : " (not the selected edition)")}{(preset is null ? "" : $" with banner preset {Path.GetFileName(preset.Path)}")}");
        var dlg = new EditEntryWindow(vm.Model.Clone(), isNew: false, section, preset) { Owner = this };
        var ok = dlg.ShowDialog() == true;
        if (dlg.Deleted)
        {
            if (S.ActiveSession?.Entry.Id == vm.Id) S.SetSession(null);
            _playClock.Abandon(vm.Id);
            bool wasSelected = ReferenceEquals(vm, _vm.Selected);
            int idx = _vm.View.Cast<EntryViewModel>().ToList().IndexOf(vm);
            _vm.Entries.Remove(vm);
            S.Store.DeleteEntryData(vm.Id);
            if (wasSelected)
            {
                var remaining = _vm.View.Cast<EntryViewModel>().ToList();
                _vm.Selected = remaining.Count == 0 ? null : remaining[Math.Clamp(idx, 0, remaining.Count - 1)];
            }
            if (SaveLibrary()) _vm.SetStatus($"Removed \"{vm.Title}\" from the library. Game files were not touched.");
            return;
        }
        if (!ok || dlg.Result is null) return;
        // Play history is owned by the library (a session may have ended while the dialog was open).
        dlg.Result.LastPlayedUtc = vm.Model.LastPlayedUtc;
        dlg.Result.PlayTimeSeconds = vm.Model.PlayTimeSeconds;
        dlg.Result.LastSessionSeconds = vm.Model.LastSessionSeconds;
        string? vndbBefore = vm.Model.VndbId;
        vm.Update(dlg.Result);
        if (!string.Equals(vndbBefore, dlg.Result.VndbId, StringComparison.OrdinalIgnoreCase)) NoteManualVndb(vm, dlg.Result.VndbId); // v1.67 auto-link leaves it alone
        if (ReferenceEquals(vm, _vm.Selected))
        {
            _heroKey = null; // artwork or framing may have changed
            UpdateHero();
            UpdateHeroText();
            vm.EnsureShotsLoaded();
        }
        _vm.OnEntryChanged();
        RevealInShelf(vm);
        if (SaveLibrary()) _vm.SetStatus(preset is null ? $"Saved \"{vm.Title}\"." : $"Banner set for \"{vm.Title}\" from {preset.Description.Split(" · ")[0]}.");
        _ = ClassifyDemosAsync("edited", [vm]); // v1.39 only when its AppID or VNDB release changed
    }

    // ---------- Poster right-click menu ----------

    /// <summary>Right-click opens the menu without changing the selection: the menu targets the poster under the cursor.</summary>
    private void Card_PreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item) { item.Focus(); e.Handled = true; }
    }

    private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListBoxItem item) return;
        item.Tag = "menu";
        // Menu key / Shift+F10: open beside the poster instead of over it; mouse: at the cursor.
        bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        ContextMenuService.SetPlacement(item, keyboard
            ? System.Windows.Controls.Primitives.PlacementMode.Right : System.Windows.Controls.Primitives.PlacementMode.MousePoint);
        ContextMenuService.SetHorizontalOffset(item, keyboard ? 8 : 0);
    }

    private void Card_ContextMenuClosing(object sender, ContextMenuEventArgs e)
    {
        if (sender is ListBoxItem item) item.Tag = null;
    }

    /// <summary>The edition whose poster (or the hero's ⋯ button) the menu was opened on.</summary>
    private static EntryViewModel? MenuTarget(object sender)
    {
        // v1.19: items may sit in a submenu (Reading status, More, Collections): walk up to the context menu.
        DependencyObject? d = sender as MenuItem;
        while (d is MenuItem mi) d = mi.Parent;
        return d is ContextMenu menu
            ? (menu.DataContext as EntryViewModel ?? (menu.PlacementTarget as FrameworkElement)?.DataContext as EntryViewModel)
            : null;
    }

    private void MenuPlay_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) Launch(vm, "poster menu"); }
    private void MenuEdit_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) EditEntry(vm, EditSection.Details); }
    private void MenuVndb_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) LinkVndb(vm); }
    private void MenuArtwork_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) EditEntry(vm, EditSection.Artwork); }
    private void MenuController_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) OpenController(vm); }
    private void MenuDetails_Click(object sender, RoutedEventArgs e) { if (MenuTarget(sender) is { } vm) ShowDetails(vm); }

    /// <summary>AppID, install folder, executable, VNDB ids: shown for the exact edition the menu was opened on.</summary>
    private void ShowDetails(EntryViewModel vm)
    {
        _focusBeforeOverlay = Keyboard.FocusedElement;
        DetailsOverlay.DataContext = vm;
        DetailsOverlay.Visibility = Visibility.Visible;
        DetailsCloseButton.Focus();
    }

    private void DetailVndb_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } sel) LinkVndb(sel);
    }

    private void DetailArtwork_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } sel) EditEntry(sel, EditSection.Artwork);
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(PadNavigator.FocusOf(this) as FrameworkElement, "Settings button");

    /// <summary>
    /// Settings over the launcher. v1.21: also from TV Mode (header button or the ≡ Window menu): TV Mode stays fullscreen behind
    /// a couch-sized Settings, and on close focus returns to the same TV page and control. Includes the path to the focused
    /// game's controller profile editor.
    /// </summary>
    private void OpenSettings(FrameworkElement? focus, string how)
    {
        if (_tv) { OpenTvSettings(focus, how); return; } // v1.29: a page of TV Mode, not a separate window
        bool tv = _tv;
        var tvPage = _tvPage;
        var game = tv ? TvGameOf(focus) ?? _vm.Selected : _vm.Selected;
        Log.Info($"Settings opened ({how}){(tv ? $" in TV Mode on {tvPage}" : "")}; focus {PadNavigator.DescribeFocus(this)}; game {(game is null ? "none" : $"'{game}'")}");
        SettingsWindow.PadModeActive = () => _pad.PadMode;
        var dlg = new SettingsWindow(tv ? Math.Max(1, TvScale.ScaleX * 1.45) : 1, game?.Title,
            game is null ? null : owner => OpenController(game, owner)) { Owner = this };
        dlg.ShowDialog();
        if (dlg.ImportRequested is { } importFile) { Dispatcher.BeginInvoke(() => OpenImportPreview(importFile, focus), DispatcherPriority.Loaded); } // v1.26
        Dispatcher.BeginInvoke(() =>
        {
            if (_tv && _tvPage != tvPage) ShowTvPage(tvPage);
            if (focus is { IsVisible: true } && IsAncestorOf(focus)) PadNavigator.SetFocus(focus);
            else if (_tv) EnsureTvFocus();
            else FocusCover(null);
            if (_tv) QueueTvHints();
            Log.Info($"Settings closed; {(_tv ? $"TV Mode on {_tvPage}, " : "")}focus back on {PadNavigator.DescribeFocus(this)} (was {(focus is null ? "nothing" : System.Windows.Automation.AutomationProperties.GetName(focus) is { Length: > 0 } n ? n : focus.GetType().Name)})");
        }, DispatcherPriority.Loaded);
        ApplySettingsAfterClose();
    }

    /// <summary>What Settings changed that the main window applies when it closes (window or TV page).</summary>
    private void ApplySettingsAfterClose()
    {
        _vm.TiltEnabled = S.Settings.TiltEnabled;
        _vm.PosterWidth = S.Settings.EffectivePosterWidth;
        _vm.ShowContinueBanner = S.Settings.ShowContinueBanner;
        _vm.Sort = S.Settings.LibrarySort;
        ApplyVisualSettings();
        ApplyCaptureSettings();
        ApplyControllerSettings();
        Log.Info($"Settings applied: controller navigation {(S.Settings.ControllerNavigation ? "on" : "off")}");
    }

    private void TvSettings_Click(object sender, RoutedEventArgs e) => OpenSettings(sender as FrameworkElement, "TV header");

    private void Controller_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } sel) OpenController(sel);
    }

    /// <summary>Controller settings (and, for Steam editions, the mode selector) for one edition. v1.21: also over Settings.</summary>
    private bool OpenController(EntryViewModel target, Window? owner = null)
    {
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == target.Id);
        if (vm is null) return false;
        Log.Info($"Controller settings for {vm.Id} ('{vm}'){(ReferenceEquals(vm, _vm.Selected) ? "" : " (not the selected edition)")}{(owner is null ? "" : $" from {owner.GetType().Name}")}");
        var dlg = new ControllerWindow(vm.Model) { Owner = owner ?? this };
        if (_tv && dlg.Content is FrameworkElement croot)
        {
            // v1.21 from TV Mode: the same editor, couch-sized.
            double k = Math.Max(1, TvScale.ScaleX * 1.35);
            croot.LayoutTransform = new ScaleTransform(k, k);
            dlg.Width = Math.Min(SystemParameters.WorkArea.Width - 80, dlg.Width * k);
            dlg.Height = Math.Min(SystemParameters.WorkArea.Height - 60, dlg.Height * k);
        }
        if (dlg.ShowDialog() == true && dlg.EntryChanged)
        {
            vm.Refresh();
            SaveLibrary();
            UpdateCaptureHook();
            UpdateGallery(selectionChanged: false);
            return true;
        }
        return false;
    }

    private void StopRemapper_Click(object sender, RoutedEventArgs e)
    {
        S.ActiveSession?.StopRemapper();
        _vm.SetStatus("Remapper stopped. All injected input was released; the game keeps running.");
        UpdateSessionUi();
    }

    // ---------- Play ----------

    /// <summary>Featured Play (and Enter): the selected edition.</summary>
    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } sel) Launch(sel, "featured Play");
    }

    /// <summary>Continue Playing: the last launched edition, whatever is selected. Launches normally (no save loading).</summary>
    private void FeaturePlay_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Featured is { } f) Launch(f, "Continue Playing");
    }

    private void FeatureDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Featured is not { } f) return;
        _vm.Selected = f;
        _smooth.ScrollTo(0); // "Show this edition above": bring the banner into view
    }

    // ---------- v1.15 Continue tab rows ----------

    private static EntryViewModel? RowEntry(object sender) => (sender as FrameworkElement)?.DataContext as EntryViewModel;

    /// <summary>The cover and title of a row: select the game (the banner and details show it).</summary>
    private void RecentShow_Click(object sender, RoutedEventArgs e)
    {
        if (RowEntry(sender) is not { } vm) return;
        if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        Log.Info($"Continue: showing '{vm}'");
    }

    private void RecentPlay_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm) Launch(vm, "Continue list"); }
    private void RecentNote_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm) OpenNoteEditor(vm, sender as FrameworkElement); }
    private void RecentStatus_Click(object sender, RoutedEventArgs e) { if (RowEntry(sender) is { } vm && sender is FrameworkElement fe) OpenStatusMenu(vm, fe); }

    // ---------- v1.15 "Where I left off" note editor ----------

    private Guid? _noteEntryId;
    private FrameworkElement? _noteOpener;
    private (Guid Id, string? Part)? _noteReturn;
    /// <summary>v1.54 run when the note editor closes (TV game menu: back to its Notes section).</summary>
    private Action? _noteThen;

    /// <summary>Open the note editor for one edition. Only ever opened by the user (Continue row or the game's menu).</summary>
    private void OpenNoteEditor(EntryViewModel target, FrameworkElement? opener)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return;
        _noteEntryId = vm.Id;
        _noteOpener = opener;
        _noteReturn = opener is { Tag: string part } && RecentList.IsAncestorOf(opener) ? (vm.Id, part) : null;
        NoteTitle.Text = vm.Title;
        NoteBox.Text = vm.Model.ReadingNote ?? "";
        NoteBox.CaretIndex = NoteBox.Text.Length;
        UpdateNoteCount();
        NoteOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { PadNavigator.SetFocus(NoteBox); NoteBox.CaretIndex = NoteBox.Text.Length; }, DispatcherPriority.Loaded);
        Log.Info($"Note editor opened for '{vm}' ({(vm.HasNote ? "existing note" : "new note")})");
    }

    private void NoteBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateNoteCount();
    private void UpdateNoteCount() => NoteCount.Text = $"{NoteBox.Text.Length} / {ReadingNotes.MaxLength}";

    private void NoteSave_Click(object sender, RoutedEventArgs e) => CloseNoteEditor(save: true);
    private void NoteCancel_Click(object sender, RoutedEventArgs e) => CloseNoteEditor(save: false);

    private void CloseNoteEditor(bool save)
    {
        if (NoteOverlay.Visibility != Visibility.Visible) return;
        var vm = _noteEntryId is Guid id ? _vm.Entries.FirstOrDefault(x => x.Id == id) : null;
        NoteOverlay.Visibility = Visibility.Collapsed;
        if (save && vm is not null)
        {
            var note = ReadingNotes.Normalize(NoteBox.Text);
            if (note != vm.Model.ReadingNote)
            {
                vm.Model.ReadingNote = note;
                vm.Refresh();
                Log.Info($"Note for '{vm}' {(note is null ? "removed" : $"saved ({note.Length} characters)")}");
                if (SaveLibrary()) _vm.SetStatus(note is null ? $"Removed the note for \"{vm.Title}\"." : $"Saved your note for \"{vm.Title}\".");
            }
        }
        else Log.Info($"Note editor for '{vm}' closed without saving");
        _noteEntryId = null;
        // Focus goes back to where the editor was opened from (the same Continue row button, or the game's cover).
        var opener = _noteOpener; _noteOpener = null;
        var ret = _noteReturn; _noteReturn = null;
        if (_noteThen is { } then && _tv) { _noteThen = null; Dispatcher.BeginInvoke(then, DispatcherPriority.Loaded); return; } // v1.54 back to the game menu
        _noteThen = null;
        Dispatcher.BeginInvoke(() =>
        {
            if (ret is { } r && FocusRecent(_vm.Entries.FirstOrDefault(x => x.Id == r.Id), r.Part)) return;
            if (opener is { IsVisible: true }) { PadNavigator.SetFocus(opener); return; }
            if (!_pad.PadMode) return; // mouse and keyboard: leave the selection and focus as they are
            if (vm is not null && _vm.Page == LibraryPage.Library && _vm.View.Contains(vm)) FocusCover(vm);
            else FocusCover(null);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Start one edition, resolved by id (two editions may share a title).</summary>
    private void Launch(EntryViewModel target, string origin)
    {
        if (GamesActive && target.Model.SteamAppId is int ownedApp && SteamNeedsInstall(target)) { InstallInSteam(ownedApp, target.Title, origin); return; }
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == target.Id);
        if (vm is null) return;
        if (GamesActive && HasNoLaunch(vm.Model)) { Log.Info($"Play {vm.Id} ('{vm}') from {origin}: no executable linked; offering Link a local copy"); OpenGsLinkCopy(vm, $"Play from {origin}"); return; } // v1.50
        if (IsCatalogCard(vm)) { Log.Info($"Play {vm.Id} ('{vm}') from {origin}: not installed (no copy linked); offering Link a copy"); OpenVnLinkCopy(vm, $"Play from {origin}"); return; } // v1.59
        ClaimCue(); // v1.28: Play gives the launch cue (once the game is handed off) or nothing, never Confirm
        Log.Info($"Play {vm.Id} ('{vm}') from {origin}{(ReferenceEquals(vm, _vm.Selected) ? "" : " (not the selected edition)")}");
        var ctx = CaptureReturnContext(vm, origin);
        if (DryRunLaunch)
        {
            MarkPlayed(vm); // dry runs record the launch history only; no play time is ever counted
            _vm.SetStatus($"Dry run: \"{vm.Title}\" ({vm.Edition}) would start {(vm.IsSteam ? $"through Steam (steam://run/{vm.Model.SteamAppId})" : "directly")}.");
            _pad.Disarm();
            return;
        }
        // v1.14: a standalone game that is already running is brought forward instead of starting a second copy.
        if (!vm.IsSteam && S.ActiveSession is { HasEnded: false, IsSteam: false } running && running.Entry.Id == vm.Id)
        {
            var h = running.FindGameWindow();
            Log.Info($"'{vm}' is already running (pid {running.RootPid}); bringing its window forward instead of starting it again");
            if (h != 0) WindowActivation.BringForward(h);
            _vm.SetStatus($"\"{vm.Title}\" is already running.");
            return;
        }
        bool ok = vm.IsSteam ? PlaySteam(vm, out bool tracked) : PlayLocal(vm, out tracked);
        if (ok) Cue(UiCue.Launch, $"'{vm}' launched ({(vm.IsSteam ? "handed to Steam" : "started")})"); // v1.28
        if (ok) BeginAwaitReturn(ctx, tracked);
        else RestoreAfterFailedLaunch(ctx);
    }

    /// <summary>
    /// Hand a Steam edition to Steam. Returns false when it wasn't handed off. <paramref name="tracked"/>: the game's processes are
    /// tracked (install folder + Steam's RunningAppID), so its exit can be confirmed; otherwise only RunningAppID is watched.
    /// Launch history is written when Steam (or the tracker) confirms the game is running, not when Steam accepts the request.
    /// </summary>
    private bool PlaySteam(EntryViewModel vm, out bool tracked)
    {
        tracked = false;
        var entry = vm.Model;
        var appId = entry.SteamAppId ?? 0;
        bool remap = entry.SteamControllerMode == SteamControllerMode.VnLibrary;
        if (remap && !entry.SteamInputDisabledConfirmed && !ConfirmSteamInputDisabled(vm)) return false;

        var launched = DateTime.UtcNow;
        try
        {
            // Same official flow in both modes: Steam starts the game by AppID and owns playtime and presence.
            SteamLauncher.Launch(appId, S.DetectSteamRoot());
        }
        catch (SteamUnavailableException ex)
        {
            Log.Warn(ex.Message);
            _vm.SetStatus(ex.Message, error: true);
            MessageBox.Show(this, ex.Message, "Steam unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var played = new LaunchRecord();

        if (remap)
        {
            GameSession session;
            try
            {
                session = GameSession.AttachSteam(entry, S.Store.LoadProfile(entry.Id), launched, () => SteamLauncher.GetRunningAppId() == appId);
            }
            catch (LaunchException ex)
            {
                _vm.SetStatus(ex.Message, error: true);
                MessageBox.Show(this, ex.Message, "Controller mapping unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                WatchSteam(vm, appId, remap: false, tracked: false, played);
                return true;
            }
            CloseReplacedSessionClock(entry.Id);
            WireSession(session);
            WireSteamSession(session, vm, played);
            tracked = true;
            S.SetSession(session);
            _sessionTimer.Start();
            UpdateSessionUi();
            _vm.SetStatus($"Handed \"{vm.Title}\" to Steam (steam://run/{appId}). VN Library's remapper starts once the game window appears.");
        }
        else
        {
            bool running = SteamLauncher.IsClientRunning();
            _vm.SetStatus(running
                ? $"Handed \"{vm.Title}\" to Steam (steam://run/{appId}). Steam manages the session and controller input."
                : $"Starting Steam for \"{vm.Title}\" (steam://run/{appId})…");
            // v1.14: always track the game's processes (install folder + RunningAppID) so its exit can be confirmed; VN Library
            // screenshots use the same session. Steam Input keeps the controller: no remapper, VN Library never opens the pad.
            try
            {
                var tracking = GameSession.AttachSteam(entry, null, launched, () => SteamLauncher.GetRunningAppId() == appId);
                WireSteamSession(tracking, vm, played);
                tracked = true;
                if (entry.EffectiveCapture)
                {
                    // VN Library screenshots use this session: it becomes the active one (as before v1.14).
                    CloseReplacedSessionClock(entry.Id);
                    WireSession(tracking);
                    S.SetSession(tracking);
                    _sessionTimer.Start();
                    UpdateSessionUi();
                }
                else
                {
                    // Exit tracking only: kept aside, so a standalone game's remapper session that is still running isn't replaced.
                    Interlocked.Exchange(ref _trackOnly, tracking)?.Dispose();
                    tracking.Ended += s => Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_trackOnly, s)) _trackOnly = null; s.Dispose(); });
                }
            }
            catch (LaunchException ex) { Log.Warn($"Steam game processes can't be tracked for this launch (only Steam's RunningAppID is watched): {ex.Message}"); }
        }
        WatchSteam(vm, appId, remap, tracked, played);
        return true;
    }

    /// <summary>v1.14: a Steam Input edition's exit tracking (no remapper, no screenshots), separate from <see cref="AppServices.ActiveSession"/>.</summary>
    private GameSession? _trackOnly;

    /// <summary>One launch's history entry is written once, by whichever confirmation comes first.</summary>
    private sealed class LaunchRecord { public bool Played; }

    private void MarkPlayedOnce(EntryViewModel vm, LaunchRecord record, string why)
    {
        if (record.Played) return;
        record.Played = true;
        Log.Info($"Launch history: '{vm}' recorded as played ({why})");
        MarkPlayed(vm);
        ActivityStarted(vm, why); // v1.60 live activity: the confirmed session
    }

    /// <summary>A tracked Steam session: history on confirmation, the return to VN Library on a confirmed exit.</summary>
    private void WireSteamSession(GameSession session, EntryViewModel vm, LaunchRecord played)
    {
        var id = vm.Id;
        session.Confirmed += _ => Dispatcher.BeginInvoke(() => MarkPlayedOnce(vm, played, "game window or processes seen"));
        session.Ended += s => Dispatcher.BeginInvoke(() => OnGameEnded(id, s.ExitKind, "Steam game processes and RunningAppID gone"));
    }

    /// <summary>Asked once before the first launch in VN Library mode; the answer is saved per edition.</summary>
    private bool ConfirmSteamInputDisabled(EntryViewModel vm)
    {
        var r = MessageBox.Show(this,
            $"\"{vm.Title}\" is set to use VN Library's controller remapper.\n\n" +
            "So Steam Input and VN Library don't both translate your controller, disable Steam Input for this game only:\n\n" +
            "  1. In Steam, open your Library.\n" +
            $"  2. Right-click {vm.Title} and choose Properties…\n" +
            "  3. Open Controller and set the override to \"Disable Steam Input\".\n\n" +
            "VN Library doesn't change Steam settings. Steam still starts the game by AppID and tracks playtime and presence.\n\n" +
            "Have you disabled Steam Input for this game?\n\nYes: launch now (you won't be asked again for this edition).\nNo: don't launch yet.",
            "Disable Steam Input for this game", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No);
        if (r != MessageBoxResult.Yes)
        {
            _vm.SetStatus($"Not launched. Disable Steam Input for \"{vm.Title}\" in Steam, or switch it back to Steam Input under Controller.");
            return false;
        }
        vm.Model.SteamInputDisabledConfirmed = true;
        Log.Info($"User confirmed Steam Input is disabled for AppID {vm.Model.SteamAppId}");
        SaveLibrary();
        return true;
    }

    /// <summary>
    /// Report when the Steam client confirms the AppID is running (or doesn't). The play-time clock runs from Steam's
    /// confirmation to the moment Steam stops reporting the AppID; a launch Steam never confirms is not counted.
    /// </summary>
    private void WatchSteam(EntryViewModel vm, int appId, bool remap, bool tracked, LaunchRecord played)
    {
        if (_steamWatches.Remove(appId, out var old)) old.Stop();
        var started = DateTime.UtcNow;
        bool confirmed = false;
        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            int running = SteamLauncher.GetRunningAppId();
            var elapsed = DateTime.UtcNow - started;
            if (!confirmed && running == appId)
            {
                confirmed = true;
                StartClock(vm, "Steam confirmed RunningAppID");
                MarkPlayedOnce(vm, played, "Steam reports the AppID running");
                _vm.SetStatus(remap
                    ? $"Steam reports \"{vm.Title}\" (AppID {appId}) is running. Steam manages playtime and presence; VN Library maps the controller."
                    : $"Steam reports \"{vm.Title}\" (AppID {appId}) is running. Steam manages playtime, presence and Steam Input.");
                Log.Info($"Steam confirmed RunningAppID {appId}");
            }
            else if (confirmed && running != appId)
            {
                StopClock(vm.Id, $"Steam no longer reports AppID {appId}");
                _vm.SetStatus($"\"{vm.Title}\" closed.");
                timer!.Stop();
                _steamWatches.Remove(appId);
                // Without process tracking, Steam's own report is the only exit signal; with it, the tracker decides.
                if (!tracked) OnGameEnded(vm.Id, GameExitKind.Confirmed, "Steam no longer reports the AppID");
            }
            else if (!confirmed && elapsed > TimeSpan.FromSeconds(90))
            {
                _vm.SetStatus($"Steam hasn't reported AppID {appId} as running yet. Check the Steam window for prompts (updates, launch options, sign-in).", error: true);
                timer!.Stop();
                _steamWatches.Remove(appId);
                if (!tracked) OnGameEnded(vm.Id, GameExitKind.NeverStarted, "Steam never reported the AppID");
            }
        }, Dispatcher);
        _steamWatches[appId] = timer;
        timer.Start();
    }

    /// <summary>Start a standalone edition. Returns false when it couldn't be started (the error is shown).</summary>
    private bool PlayLocal(EntryViewModel vm, out bool tracked)
    {
        tracked = false;
        var entry = vm.Model;
        ControllerProfile? profile = entry.RemapperEnabled ? S.Store.LoadProfile(entry.Id) : null;
        GameSession session;
        try
        {
            session = GameSession.Start(entry, profile);
        }
        catch (LaunchException ex)
        {
            // Failed launches are never timed.
            _vm.SetStatus(ex.Message.Replace("\n", " "), error: true);
            MessageBox.Show(this, ex.Message, "Couldn't start the game", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        CloseReplacedSessionClock(entry.Id);
        WireSession(session);
        S.SetSession(session);
        tracked = true;
        // v1.14: launch history is written once the game is evidently running (a window, or 10 s alive), not at process start.
        var played = new LaunchRecord();
        session.Confirmed += _ => Dispatcher.BeginInvoke(() => MarkPlayedOnce(vm, played, "game window or processes seen"));
        if (session.IsConfirmed) MarkPlayedOnce(vm, played, "already confirmed");
        StartClock(vm, $"process {session.RootPid} started");
        var id = vm.Id;
        session.Ended += s => Dispatcher.BeginInvoke(() =>
        {
            StopClock(id, "game processes exited");
            OnGameEnded(id, s.ExitKind, "game processes exited");
        });
        if (session.Elevated && profile is not null && !DarkWindow.IsProcessElevated())
            _vm.SetStatus("This game runs as administrator. Windows blocks VN Library's controller input unless VN Library is also run as administrator.", error: true);
        else
            _vm.SetStatus(profile is null
                ? $"Started \"{vm.Title}\" directly (remapper off)."
                : $"Started \"{vm.Title}\" directly. Controller mapping applies while its window is in the foreground.");
        _sessionTimer.Start();
        UpdateSessionUi();
        return true;
    }

    /// <summary>Records a successful launch; this is the history Continue Playing reads.</summary>
    private void MarkPlayed(EntryViewModel vm)
    {
        vm.Model.LastPlayedUtc = DateTime.UtcNow;
        vm.Model.LastSessionSeconds = null; // v1.15: this launch's length is recorded when its session is counted
        vm.Refresh();
        _vm.OnEntryChanged();
        SaveLibrary();
        if (ReferenceEquals(vm, _vm.Selected)) UpdateHeroText();
    }

    // ---------- Play time ----------

    private void StartClock(EntryViewModel vm, string why)
    {
        if (DryRunLaunch) return;
        bool started = _playClock.Start(vm.Id, DateTime.UtcNow);
        Log.Info(started ? $"Play time: session started for '{vm}' ({why})" : $"Play time: '{vm}' already has an open session; keeping its start ({why})");
    }

    private void StopClock(Guid entryId, string why)
    {
        ActivityEnded(entryId, why); // v1.60
        bool wasOpen = _playClock.IsOpen(entryId);
        var counted = _playClock.Stop(entryId, DateTime.UtcNow);
        var vm = _vm.Entries.FirstOrDefault(x => x.Id == entryId);
        if (!wasOpen || vm is null) return;
        if (counted is not { } d)
        {
            Log.Info($"Play time: session for '{vm}' not counted (shorter than {PlaySessionClock.MinSession.TotalSeconds:0} s; {why})");
            return;
        }
        PlaySessionClock.Record(vm.Model, d);
        vm.Model.LastSessionSeconds = (long)Math.Round(d.TotalSeconds); // v1.15: shown in Continue
        // v1.77 "Last session" is when the latest recorded session ended. 1.14–1.76 kept the launch-confirmation time here, so a game
        // closed after an hour read "1 hour ago". Only a counted session moves it (a short, uncounted run keeps the earlier record).
        var endUtc = DateTime.UtcNow;
        var startedUtc = vm.Model.LastPlayedUtc;
        if (vm.Model.LastPlayedUtc is not DateTime lp || lp < endUtc) vm.Model.LastPlayedUtc = endUtc;
        Log.Info($"Play time: +{d.TotalMinutes:0.0} min for '{vm}' ({why}); total {vm.Model.PlayTimeSeconds} s; last session ended {endUtc:O} (was {startedUtc?.ToString("O") ?? "none"})");
        vm.Refresh();
        _vm.OnEntryChanged(); // v1.77 Continue order and the visible summaries follow at once
        SaveLibrary();
        if (ReferenceEquals(vm, _vm.Selected)) UpdateHeroText();
        V7RefreshPlayFacts(vm, "session ended");
    }

    /// <summary>A new standalone/remapper session replaces the old one, whose exit can then no longer be observed: count it up to now.</summary>
    private void CloseReplacedSessionClock(Guid newEntryId)
    {
        if (S.ActiveSession is { HasEnded: false } old && old.Entry.Id != newEntryId && !old.IsSteam)
            StopClock(old.Entry.Id, "replaced by another launch (time counted up to now)");
    }

    /// <summary>On exit, sessions still running are counted up to now (the time was observed; the rest can't be).</summary>
    private void CloseOpenClocks(string why)
    {
        foreach (var id in _playClock.OpenEntries.ToList()) StopClock(id, why);
    }

    private void UpdateSessionUi()
    {
        var session = S.ActiveSession;
        foreach (var e in _vm.Entries)
        {
            bool mine = session is not null && session.Entry.Id == e.Id && !session.HasEnded;
            e.IsRunning = mine;
            e.RemapperRunning = mine && session!.RemapperEnabled;
            if (!mine) continue;
            string text;
            if (!session!.RemapperEnabled)
                text = session.IsSteam
                    ? session.GameWindowFound ? "Running through Steam · Steam Input manages the controller" : "Starting through Steam · waiting for the game window"
                    : "Running · remapper off";
            else if (session.IsSteam && !session.GameWindowFound)
                text = "Waiting for the game window · the remapper stays idle until Steam has started the game";
            else if (session.IsSteam && session.PausedForOverlay)
                text = "Paused · Xbox button pressed (the Steam overlay may be open). Press it again to resume.";
            else if (!session.MappingActive && !session.ControllerConnected && GamepadServiceStatusRunning())
                text = "Running · no controller connected";
            else if (!session.ControllerConnected)
                text = "Running · waiting for a controller";
            else if (session.LastInjectionError == 5)
                text = "Running · Windows blocked input (game is elevated)";
            else if (session.GameInForeground)
                text = session.IsSteam ? "Running through Steam · VN Library controller mapping active" : "Running · controller mapping active";
            else
                text = "Running · mapping paused (game not in foreground)";
            if (e.Model.EffectiveCapture && S.Settings.ScreenshotKey != 0) text += $" · {CaptureHotkey.KeyName(S.Settings.ScreenshotKey)} saves a screenshot";
            e.SessionText = text;
        }
        if (session is null) _sessionTimer.Stop();
    }

    private static bool GamepadServiceStatusRunning() => Core.Input.GamepadService.Shared.Status.Running;
}
