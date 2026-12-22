using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.82 Add local game (TV Mode, controller first): Add game → highlight the game's folder → X → A.
/// <list type="bullet">
/// <item>Step 1, Choose the game folder: real drives and Places (Downloads, Desktop), the path, the folders, and a summary of the
/// highlighted folder from a cheap background peek (its own .exe files and one level down). A opens, X uses the highlighted folder, B goes
/// up (focus back on the folder just left), Left / Right move between Places and the list. Hints: "Game" (a plausible launch file),
/// "In library" / "In Want to read" (an installation already linked).</item>
/// <item>X scans the chosen folder recursively in the background (no junctions; cancellable; superseded results ignored), then Step 2,
/// Check and add: cover and VNDB match (a suggestion; Y changes it; no match or offline never blocks), Launch file (recommended one
/// preselected, A opens the drawer), Settings app (None by default), Folder, Add to (Library / Want to read), Collection (Library only,
/// None by default). Add is focused when the recommendation is valid, so one A finishes.</item>
/// <item>Save goes through the existing paths: a Library card (or a catalog card of the same work gets the copy), a Want to read item that
/// keeps the installation (<see cref="WantLocalInstall"/>) and carries it into Library later. A repeated import of the same executable is
/// never added twice; another installation of the same title is never overwritten.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== state

    private sealed class LibAddTile { public static readonly LibAddTile Instance = new(); public override string ToString() => "Add game"; }

    private sealed record AlRow(Button Btn, string Path, bool Drive, string Label, TextBlock Hint);
    private sealed record AlPlace(string Path, string Label, string Glyph);

    private sealed class AlReview
    {
        public required string Folder { get; init; }
        public required ExeScan Scan { get; init; }
        public ExeCandidate? Launch;
        public bool LaunchManual;
        public ExeCandidate? SettingsApp;
        public bool ToWant;
        public Guid? Collection;
        public VndbVn? Match;
        public string MatchState = "searching"; // searching, matched, none, offline, cleared
        public string? MatchError;
        public string? CoverTemp;
        public string? Query;
        public List<VndbVn> Results = new();
        public string Title = "";
        public bool TitleEdited;
        public Task? Lookup;
        public int Gen;
    }

    private Grid? _alRoot, _alStep1, _alStep2, _alScrim;
    private bool _alOpen;
    private int _alStep;
    private FrameworkElement? _alAnchor;
    private string _alOpenHow = "";
    private string? _alPath; // null = This PC
    private readonly List<AlRow> _alRows = new();
    private readonly List<Button> _alPlaceBtns = new();
    private List<AlPlace> _alPlaces = new();
    private readonly Dictionary<string, string> _alLastChild = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _alScrollAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FolderPeek> _alPeeks = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _alPeekCts, _alScanCts, _alDirCts;
    private int _alDirGen, _alScanGen;
    private string? _alScanning;
    private Dictionary<string, string> _alLinkedLib = new(), _alLinkedWant = new();
    private Dictionary<string, string> _alExeLib = new(), _alExeWant = new();
    private AlReview? _alReview;
    private bool _alSaving;
    private string? _alLastFolder; // the session's last chosen folder's parent (where Add game opens next time)

    // step 1 elements
    private TextBlock? _alKick1, _alCrumb, _alCount, _alSumKick, _alSumTitle, _alSumL1, _alSumL2, _alMsg1;
    private StackPanel? _alPlacesPanel, _alList, _alFoot1;
    private ScrollViewer? _alListScroll;
    private Button? _alUse, _alUseCurrent, _alTopBack1;
    private Border? _alSum;
    // step 2 elements
    private Image? _alCover;
    private TextBlock? _alCoverTitle, _alMeta, _alTitle, _alNote;
    private Button? _alRowLaunch, _alRowSettings, _alRowDest, _alRowCol, _alAdd, _alChange, _alEdit, _alTopBack2;
    private Border? _alRowFolder;
    private TextBlock? _alAddText;
    private StackPanel? _alFoot2;
    private TextBox? _alTitleBox;

    private bool AlOpen => _alOpen;
    private Image? _alArt;
    private Border? _alArtShade, _alGlow;
    private string? _alArtPath;   // the picture picked for this session (kept while it exists)
    private int _alArtVer;
    private long _alClosedAt = -100000;
    private const int AlSwallowMs = 700;
    /// <summary>v1.83 the Library poster row no longer ends in a + Add game tile (nor its "Add a game from this PC / Choose folder" caption):
    /// + Add game in the header (Add local game, Add from Steam) is the one way in; an empty library shows its own Add button for the same menu.</summary>
    private bool AlTileWanted => false;

    private static readonly Brush AlRowBg = Frozen(new SolidColorBrush(Color.FromArgb(0xB8, 0x1E, 0x25, 0x38)));
    private static readonly Brush AlRowFocus = Frozen(new SolidColorBrush(Color.FromArgb(0xFF, 0x26, 0x2E, 0x45)));
    private static readonly Brush AlGold = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xC2, 0x6A)));
    private static readonly Brush AlOnAccent = Frozen(new SolidColorBrush(Color.FromRgb(0x14, 0x22, 0x3A)));
    private static readonly Brush AlHintBlue = Frozen(new SolidColorBrush(Color.FromRgb(0x8F, 0xC0, 0xEE)));

    // ===================================================================================================================== entry points

    /// <summary>The "+ Add game" tile's face at the end of the Library strip (the same dashed look as Add games).</summary>
    private UIElement AlTileFace()
    {
        var dash = new System.Windows.Shapes.Rectangle { RadiusX = 9, RadiusY = 9, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 3 }, Stroke = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            Fill = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)) };
        var plus = new TextBlock { Text = "+", FontSize = 46, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        var label = new TextBlock { Text = "Add game", FontSize = 22, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        return new Grid { Children = { dash, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { plus, label } } } };
    }

    /// <summary>BuildWall's Library part: the tile after the games (never a game: no count, sort, filter or saved selection).</summary>
    private void AlAddTile()
    {
        if (!AlTileWanted) return;
        AddWallItem(LibAddTile.Instance, "libadd", AlTileFace, "Add game from this PC", style: "TvColAddCard");
    }

    private Button? _alChoose;

    /// <summary>The caption while the tile is selected: a short prompt and Choose folder (Play / Details step aside).</summary>
    private bool AlTileCaption()
    {
        bool on = WallSelectedData is LibAddTile;
        if (_wallActions is null || _wallPlay is null || _wallDetails is null) return false;
        if (_alChoose is null)
        {
            var g = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 22, Margin = new Thickness(0, 1, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = "Choose folder", VerticalAlignment = VerticalAlignment.Center };
            _alChoose = new Button { Style = _wallPlay.Style, Tag = "alchoose", Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { g, t } }, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(_alChoose, "Choose folder (add a game from this PC)");
            _alChoose.Click += (_, _) => OpenAddLocal(_alChoose, "Choose folder");
        }
        if (!_wallActions.Children.Contains(_alChoose)) // the caption's actions are rebuilt by other layouts: put it back each time
        {
            (_alChoose.Parent as Panel)?.Children.Remove(_alChoose);
            _wallActions.Children.Insert(0, _alChoose);
        }
        _alChoose.Height = _wallPlay.Height; _alChoose.FontSize = _wallPlay.FontSize; _alChoose.Padding = _wallPlay.Padding; _alChoose.Margin = _wallPlay.Margin;
        Vis(_alChoose, on);
        if (on)
        {
            bool hadFocus = _wallPlay.IsKeyboardFocused || _wallDetails.IsKeyboardFocused;
            Vis(_wallPlay, false); Vis(_wallDetails, false);
            _wallActions.Visibility = Visibility.Visible;
            if (hadFocus) PadNavigator.SetFocus(_alChoose);
        }
        else { Vis(_wallPlay, true); Vis(_wallDetails, true); if (_alChoose.IsKeyboardFocused) PadNavigator.SetFocus(_wallPlay); }
        return on;
    }

    /// <summary>MtUpdateWallCap's part for the tile: the prompt in the caption's place.</summary>
    private bool AlTileMtCaption()
    {
        if (WallSelectedData is not LibAddTile || _mtWallCap is null) return false;
        _mtWallCap.Visibility = Visibility.Visible;
        _mtWallKicker!.Text = string.Join(" ", "ADD A GAME".ToCharArray());
        _mtWallAlt!.Visibility = Visibility.Collapsed;
        _mtWallTitle!.Text = "Add a game from this PC";
        _mtWallFacts!.Children.Clear(); _mtWallFacts.ColumnDefinitions.Clear();
        var line = MtText(_vm.Entries.Count == 0 ? "Your library is empty. Choose the folder a game is installed in." : "Choose the folder an installed visual novel is in.", 24, "T_FFEADFD9");
        line.TextWrapping = TextWrapping.Wrap;
        _mtWallFacts.Children.Add(line);
        AutomationProperties.SetName(_mtWallCap, "Add a game from this PC");
        Dispatcher.BeginInvoke(MtAlignHomeBottom, DispatcherPriority.Loaded); // the buttons' bottom line with Choose folder in Play's place
        return true;
    }

    /// <summary>The header's "+ Add game" (mouse): opens the same flow.</summary>
    private Button? _alHeadBtn;

    private void AlEnsureHeaderButton()
    {
        if (_alHeadBtn is not null || TvHeadSteam.Parent is not Panel p) return;
        var plus = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 18, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var txt = new TextBlock { Text = "Add game", VerticalAlignment = VerticalAlignment.Center };
        _alHeadBtn = new Button { Tag = "headaddlocal", Style = TvHeadSteam.Style, Height = TvHeadSteam.Height, FontSize = TvHeadSteam.FontSize, Padding = TvHeadSteam.Padding, Margin = TvHeadSteam.Margin,
            Visibility = Visibility.Collapsed, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { plus, txt } } };
        AutomationProperties.SetName(_alHeadBtn, "Add game");
        _alHeadBtn.Click += (_, _) => OpenAddLocalMenu(_alHeadBtn);
        p.Children.Insert(p.Children.IndexOf(TvHeadSteam), _alHeadBtn);
    }

    /// <summary>SyncMutedHeader's part: + Add game beside Add from Steam on the Library page (VN Library).</summary>
    private void AlSyncHeader(string? page, bool covered)
    {
        AlEnsureHeaderButton();
        if (_alHeadBtn is null) return;
        bool on = !covered && page == "Library" && !GamesActive;
        Vis(_alHeadBtn, on);
        if (!on && _alHeadBtn.IsKeyboardFocused) { var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); }
    }

    /// <summary>The header button: Add local game next to Add from Steam (the Steam route is unchanged).</summary>
    private void OpenAddLocalMenu(FrameworkElement anchor)
    {
        var rows = new List<SheetRow>
        {
            new(null, false, "Add local game", false, "Add a game installed on this PC", () => Dispatcher.BeginInvoke(() => OpenAddLocal(anchor, "header Add game › Add local game"), DispatcherPriority.Loaded)) { Glyph = "", Key = "local", Primary = true },
            new(null, false, "Add from Steam", false, "Add from Steam", () => Dispatcher.BeginInvoke(() => OpenAddFromSteam(anchor, "header Add game › Add from Steam"), DispatcherPriority.Loaded)) { Glyph = "", Key = "steam" },
        };
        Log.Info("v1.82 Add game: header menu (Add local game, Add from Steam)");
        OpenTvSheet("Add game", "Library", rows, anchor, "add game", focusKey: "local", width: TvMenuWidth);
    }

    // ===================================================================================================================== open / close

    private void OpenAddLocal(FrameworkElement? anchor, string how)
    {
        if (!_tv || _alOpen) return;
        if (GamesActive) { ShowTvToast("Add local game is for VN Library", ok: false); return; }
        if (TvSheetOpen) CloseTvSheet("Add local game", null);
        BuildAl();
        _alAnchor = anchor;
        _alOpenHow = how;
        _alOpen = true;
        _alSaving = false;
        _alReview = null;
        _alPeeks.Clear();
        LoadAlLinks();
        _alRoot!.Visibility = Visibility.Visible;
        AlShowArt();
        ShowAlStep(1);
        if (Animate) _alRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(140)));
        _ = LoadAlPlacesAsync();
        var start = _alLastFolder is { } lf && AlDirExists(lf) ? lf : null;
        AlNavigate(start, focusChild: null, how: "open");
        Cue(UiCue.Confirm, "add local game");
        Log.Info($"v1.82 Add local game: opened ({how}); start at {start ?? "This PC"}; {_alExeLib.Count} local launch file(s) in Library, {_alExeWant.Count} in Want to read");
    }

    private void CloseAddLocal(string how, bool restore = true)
    {
        if (!_alOpen) return;
        _alClosedAt = Environment.TickCount64;
        if (OskOpen) CloseOsk(keep: false, "add local closed");
        AlCloseDrawer("flow closed", restore: false);
        _alOpen = false;
        _alPeekCts?.Cancel(); _alScanCts?.Cancel(); _alDirCts?.Cancel();
        _alScanning = null;
        _alRoot!.Visibility = Visibility.Collapsed;
        CleanAlCover();
        _alReview = null;
        Log.Info($"v1.82 Add local game: closed ({how}); library and Want to read unchanged unless saved");
        if (restore)
        {
            Cue(UiCue.Back, "add local closed");
            var a = _alAnchor;
            Dispatcher.BeginInvoke(() =>
            {
                if (a is { IsVisible: true, Focusable: true } && IsAncestorOf(a)) { PadNavigator.SetFocus(a); OnTvFocus(a); }
                else if (WallOn && _wallItems.FirstOrDefault(x => x.DataContext is LibAddTile) is { } t) FocusWall(t.DataContext, "add local cancelled");
                else EnsureTvFocus();
                Log.Info($"v1.82 Add local game: focus back on {PadNavigator.DescribeFocus(this)}");
                QueueTvHints();
            }, DispatcherPriority.Loaded);
        }
        QueueTvHints();
    }

    /// <summary>v1.82.1 a library title's cached screenshot (the selected game first), never a download. Null: the theme surface.</summary>
    private string? AlPickArt()
    {
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_AL_NOART") == "1") return null; // verification: the no-art surface
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_AL_ART") is { Length: > 0 } forced && File.Exists(forced)) return forced; // verification: a chosen (bright) picture
        if (_alArtPath is not null && File.Exists(_alArtPath)) return _alArtPath;
        var first = WallSelectedData as EntryViewModel ?? _vm.Selected;
        foreach (var vm in (first is null ? _vm.Entries : _vm.Entries.Prepend(first)))
            foreach (var shot in ScreenshotPicker.Gallery(vm.Model.Vndb?.Screenshots).Where(x => x.Sexual < 0.5 && x.Violence < 1).Take(3))
                if (S.Screenshots.TryGet(shot.Url) is { } p) return _alArtPath = p;
        return null;
    }

    /// <summary>Shows the flow's blurred background (or the plain theme surface when nothing is cached). Softened off the UI thread once.</summary>
    private void AlShowArt()
    {
        var path = AlPickArt();
        int v = ++_alArtVer;
        bool light = LightChosen;
        if (path is null)
        {
            _alArt!.Visibility = Visibility.Collapsed; _alArtShade!.Visibility = Visibility.Collapsed; _alGlow!.Visibility = Visibility.Visible;
            AutomationProperties.SetHelpText(_alArt, "none");
            Log.Info("v1.82 Add local game: no cached artwork; theme background");
            return;
        }
        if (_alArt!.Source is System.Windows.Media.Imaging.BitmapSource have && _alArt.Tag as string == path) { AlPresentArt(path, have, _alArtLum, light, "kept"); return; }
        Task.Run(() => { var soft = Art.LoadSoft(path, 160, 8); return soft is null ? default((System.Windows.Media.Imaging.BitmapSource, double)?) : (soft, V9Luminance(soft)); })
            .ContinueWith(t =>
            {
                if (v != _alArtVer || !_alOpen) return;
                if (!t.IsCompletedSuccessfully || t.Result is not ({ } bmp, var lum)) { Log.Info($"v1.82 Add local game: {Path.GetFileName(path)} couldn't be softened; theme background"); return; }
                AlPresentArt(path, bmp, lum, light, "softened");
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private double _alArtLum;

    private void AlPresentArt(string path, System.Windows.Media.Imaging.BitmapSource bmp, double lum, bool light, string how)
    {
        _alArtLum = lum;
        _alArt!.Source = bmp; _alArt.Tag = path;
        // the shade follows the theme and the picture's brightness: Dark 0.60 (a dark picture) … 0.86 (a white one); Light a pale wash
        double dim = light ? Math.Clamp(0.72 + 0.10 * (1 - lum), 0.72, 0.82) : Math.Clamp(0.60 + 0.30 * lum, 0.60, 0.86);
        _alArtShade!.Background = light ? AlShadeLight : AlShadeDark;
        _alArtShade.Opacity = dim;
        _alArt.Visibility = Visibility.Visible; _alArtShade.Visibility = Visibility.Visible; _alGlow!.Visibility = Visibility.Collapsed;
        AutomationProperties.SetHelpText(_alArt, $"{Path.GetFileName(path)}; luminance {lum:0.00}; shade {(light ? "light" : "dark")} {dim:0.00}");
        Log.Info($"v1.82 Add local game: background {Path.GetFileName(path)} ({how}; luminance {lum:0.00}, {(light ? "light" : "dark")} shade {dim:0.00})");
    }

    private static readonly Brush AlShadeDark = Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0A, 0x0F, 0x1B), 0), new(Color.FromRgb(0x0E, 0x14, 0x22), 0.6), new(Color.FromRgb(0x0A, 0x0E, 0x18), 1) }, 20));
    private static readonly Brush AlShadeLight = Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0xF3, 0xF5, 0xF9), 0), new(Color.FromRgb(0xEC, 0xF0, 0xF6), 0.6), new(Color.FromRgb(0xF1, 0xF3, 0xF8), 1) }, 20));

    private void CleanAlCover()
    {
        if (_alReview?.CoverTemp is { } t) try { if (File.Exists(t)) File.Delete(t); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Normalized launch files already linked: Library local editions and Want to read installations (with their titles), and the
    /// installation folder each one belongs to (the executable's folder, technical subfolders such as bin / x64 walked up).</summary>
    private void LoadAlLinks()
    {
        _alExeLib = new(); _alExeWant = new(); _alLinkedLib = new(); _alLinkedWant = new();
        foreach (var e in _vm.Entries.Select(x => x.Model).Where(m => m.Source == EntrySource.Local))
            if (LocalImport.NormalizePath(e.ExePath) is { } n) { _alExeLib.TryAdd(n, e.Title); if (AlInstallRoot(e.ExePath!) is { } r) _alLinkedLib.TryAdd(r, e.Title); }
        try
        {
            foreach (var w in Wishlist.Items().Where(i => i.Local is not null))
            {
                if (LocalImport.NormalizePath(w.Local!.ExePath) is { } n) _alExeWant.TryAdd(n, w.Title);
                if (LocalImport.NormalizePath(w.Local.Folder) is { } f) _alLinkedWant.TryAdd(f, w.Title);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"v1.82 Add local game: Want to read not read ({ex.Message})"); }
    }

    private static string? AlInstallRoot(string exe)
    {
        string? dir;
        try { dir = Path.GetDirectoryName(exe); } catch (ArgumentException) { return null; }
        for (int i = 0; i < 3 && dir is not null; i++)
        {
            var name = Path.GetFileName(dir.TrimEnd('\\'));
            if (!LocalTitleGuess.IsTechnicalFolder(name)) break;
            var up = Path.GetDirectoryName(dir.TrimEnd('\\'));
            if (up is null || Path.GetFileName(up.TrimEnd('\\')).Length == 0) break;
            dir = up;
        }
        return LocalImport.NormalizePath(dir);
    }

    /// <summary>"In library" / "In Want to read" for a folder: an installation whose folder is this one, or a folder between it and the file.</summary>
    private (string? State, string? Title) AlLinkState(string folder)
    {
        var f = LocalImport.NormalizePath(folder);
        if (f is null) return (null, null);
        foreach (var (root, title) in _alLinkedLib) if (root == f) return ("In library", title);
        foreach (var (root, title) in _alLinkedWant) if (root == f) return ("In Want to read", title);
        foreach (var (exe, title) in _alExeLib) if (LocalImport.IsInside(exe, f) && AlInstallRoot(exe) is { } r && LocalImport.IsInside(f, r)) return ("In library", title);
        foreach (var (exe, title) in _alExeWant) if (LocalImport.IsInside(exe, f) && _alLinkedWant.Keys.Any(r => LocalImport.IsInside(f, r))) return ("In Want to read", title);
        return (null, null);
    }

    // ===================================================================================================================== building

    private static TextBlock AlT(string text, double size, string brushKey, FontWeight? weight = null, string? font = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        if (font is not null) t.SetResourceReference(TextBlock.FontFamilyProperty, font);
        return t;
    }

    private TextBlock AlKicker(string text)
    {
        var k = AlT(text, 21, "AccentBrush", FontWeights.SemiBold);
        k.Text = string.Join(" ", text.ToUpperInvariant().ToCharArray());
        return k;
    }

    private void BuildAl()
    {
        if (_alRoot is not null) return;
        _alRoot = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_alRoot, 3);
        Panel.SetZIndex(_alRoot, 170);
        AutomationProperties.SetName(_alRoot, "Add local game");
        _alScrim = new Grid();
        _alScrim.Children.Add(new Border { Background = Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0A, 0x0F, 0x1B), 0), new(Color.FromRgb(0x10, 0x17, 0x27), 0.55), new(Color.FromRgb(0x0B, 0x10, 0x1C), 1) }, 20)) });
        // a soft lighter area at the right, as in the references (no picture: the page never shows the Library through it)
        // v1.82.1 blurred artwork from the library (a cached screenshot; no download) under a theme shade, the same picture for the whole
        // flow (drawers open over it). Drawn a little larger than the page so the blur's soft edges never show as a seam at the border.
        _alArt = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Visibility = Visibility.Collapsed, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1.08, 1.08) };
        RenderOptions.SetBitmapScalingMode(_alArt, BitmapScalingMode.Linear);
        AutomationProperties.SetName(_alArt, "Blurred artwork");
        _alArtShade = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Tag = "v80keep" };
        _alGlow = new Border { IsHitTestVisible = false, Background = Frozen(new RadialGradientBrush(Color.FromArgb(0x2E, 0x3A, 0x5A, 0x8A), Color.FromArgb(0x00, 0x3A, 0x5A, 0x8A)) { Center = new Point(0.8, 0.45), GradientOrigin = new Point(0.8, 0.45), RadiusX = 0.45, RadiusY = 0.6 }) };
        _alScrim.Children.Add(_alArt);
        _alScrim.Children.Add(_alArtShade);
        _alScrim.Children.Add(_alGlow);
        _alScrim.ClipToBounds = true;
        _alRoot.Children.Add(_alScrim);
        _alRoot.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _alStep1 = BuildAlStep1();
        _alStep2 = BuildAlStep2();
        _alRoot.Children.Add(_alStep1);
        _alRoot.Children.Add(_alStep2);
        BuildAlDrawer();
        _alRoot.Children.Add(_alDrawer!);
        TvScaled.Children.Add(_alRoot);
    }

    private Button AlTopBack(string text, Action run)
    {
        var g = AlGlyphCc("B", new Thickness(0, 0, 12, 0), "Esc");
        var t = AlT(text, 26, "MtTextBrush");
        var b = new Button { Style = (Style)FindResource("TvPlainTarget"), Focusable = false, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 64, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { g, t } } };
        b.Click += (_, _) => run();
        b.Tag = text == "Cancel" ? "alcancel" : "alback";
        AutomationProperties.SetName(b, text);
        return b;
    }

    private Grid BuildAlStep1()
    {
        var page = new Grid { Margin = new Thickness(96, 0, 96, 0) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // head
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // path
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // body
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // footer
        var head = new StackPanel { Margin = new Thickness(0, 56, 0, 0) };
        _alKick1 = AlKicker("Step 1 of 2");
        var title = AlT("Choose the game folder", 60, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        title.Margin = new Thickness(-2, 6, 0, 0);
        head.Children.Add(_alKick1); head.Children.Add(title);
        page.Children.Add(head);
        _alTopBack1 = AlTopBack("Cancel", () => CloseAddLocal("Cancel (top right)"));
        page.Children.Add(_alTopBack1);
        // path bar
        var pc = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 22, Margin = new Thickness(0, 1, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        pc.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
        _alCrumb = AlT("This PC", 25, "MtTextBrush");
        AutomationProperties.SetName(_alCrumb, "Current folder");
        _alUseCurrent = new Button { Style = (Style)FindResource("TvQuietButton"), Focusable = false, Height = 44, FontSize = 20, Padding = new Thickness(18, 0, 18, 0), Content = "Use current folder", Visibility = Visibility.Collapsed, Tag = "alusecur" };
        AutomationProperties.SetName(_alUseCurrent, "Use current folder");
        _alUseCurrent.Click += (_, _) => { if (_alPath is { } p) AlChoose(p, "Use current folder"); };
        var pathDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_alUseCurrent, Dock.Right);
        pathDock.Children.Add(_alUseCurrent);
        pathDock.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { pc, _alCrumb } });
        var path = new Border { CornerRadius = new CornerRadius(32), Padding = new Thickness(30, 0, 12, 0), Height = 64, Margin = new Thickness(0, 34, 0, 0), Background = AlRowBg, Child = pathDock };
        Grid.SetRow(path, 1);
        page.Children.Add(path);
        // body: places | list | summary
        var body = new Grid { Margin = new Thickness(0, 34, 0, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560) });
        var placesCol = new StackPanel { Margin = new Thickness(0, 0, 36, 0) };
        var ph = AlT("PLACES", 20, "MtSecondaryBrush"); ph.Margin = new Thickness(18, 0, 0, 14);
        placesCol.Children.Add(ph);
        _alPlacesPanel = new StackPanel();
        AutomationProperties.SetName(_alPlacesPanel, "Places");
        placesCol.Children.Add(_alPlacesPanel);
        body.Children.Add(placesCol);
        var listCol = new DockPanel { LastChildFill = true };
        _alCount = AlT("", 20, "MtSecondaryBrush"); _alCount.Margin = new Thickness(26, 0, 0, 14);
        DockPanel.SetDock(_alCount, Dock.Top);
        listCol.Children.Add(_alCount);
        _alMsg1 = AlT("", 22, "MtSecondaryBrush"); _alMsg1.TextWrapping = TextWrapping.Wrap; _alMsg1.Margin = new Thickness(26, 10, 26, 0); _alMsg1.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_alMsg1, Dock.Bottom);
        listCol.Children.Add(_alMsg1);
        _alList = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
        AutomationProperties.SetName(_alList, "Folders");
        _alListScroll = new ScrollViewer { Content = _alList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-12, -12, -12, 0), PanningMode = PanningMode.VerticalOnly };
        listCol.Children.Add(_alListScroll);
        Grid.SetColumn(listCol, 1);
        body.Children.Add(listCol);
        // summary
        _alSumKick = AlKicker("");
        _alSumTitle = AlT("", 40, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        _alSumTitle.TextWrapping = TextWrapping.Wrap; _alSumTitle.TextTrimming = TextTrimming.WordEllipsis; _alSumTitle.MaxHeight = 110; _alSumTitle.Margin = new Thickness(0, 12, 0, 0);
        _alSumL1 = AlT("", 24, "MtSecondaryBrush"); _alSumL1.Margin = new Thickness(0, 16, 0, 0); _alSumL1.TextWrapping = TextWrapping.Wrap; _alSumL1.MaxHeight = 66;
        _alSumL2 = AlT("", 24, "MtSecondaryBrush"); _alSumL2.Margin = new Thickness(0, 8, 0, 0); _alSumL2.TextWrapping = TextWrapping.Wrap; _alSumL2.MaxHeight = 66;
        var xg = AlGlyphCc("X", new Thickness(0, 0, 14, 0), "Space", dark: true);
        _alUse = new Button { Style = (Style)FindResource("TvAccentButton"), Focusable = false, Tag = "aluse", Height = 66, FontSize = 25, Padding = new Thickness(20, 0, 30, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 28, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { xg, new TextBlock { Text = "Use this folder", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_alUse, "Use this folder");
        _alUse.Click += (_, _) => AlUseFocused("Use this folder button");
        var sumStack = new StackPanel { Children = { _alSumKick, _alSumTitle, _alSumL1, _alSumL2, _alUse } };
        _alSum = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(40, 36, 40, 40), Background = Frozen(new SolidColorBrush(Color.FromArgb(0x9E, 0x1F, 0x2A, 0x40))), VerticalAlignment = VerticalAlignment.Top, Child = sumStack, Margin = new Thickness(40, 0, 0, 0) };
        AutomationProperties.SetName(_alSum, "Folder summary");
        Grid.SetColumn(_alSum, 2);
        body.Children.Add(_alSum);
        Grid.SetRow(body, 2);
        page.Children.Add(body);
        _alFoot1 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 46) };
        AutomationProperties.SetName(_alFoot1, "Add local game hints");
        Grid.SetRow(_alFoot1, 3);
        page.Children.Add(_alFoot1);
        return page;
    }

    private Button AlField(string tag, string label, out TextBlock value, bool chevrons = false)
    {
        // v1.82.1 the reference's proportions (at the Compact TV size, 1200 units high): rows 6.5 % of the height with 1 % between
        // (1.82: 84 / 14 units), labels 1.9 % and values 2.1 % (1.82: 25 / 27)
        var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = tag, Height = AlFieldH, Margin = new Thickness(0, 0, 0, AlFieldGap), Background = AlRowBg, Padding = new Thickness(30, 0, 24, 0) };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = AlT(label, 23, "MtSecondaryBrush");
        g.Children.Add(l);
        var vp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        value = AlT("", 25, "MtTextBrush");
        value.Margin = new Thickness(6, 0, 6, 2);
        value.MaxWidth = 600; // a long file name ends in an ellipsis inside the row (its full name is in the drawer)
        if (chevrons)
        {
            TextBlock Chev(string s, int dir)
            {
                var c = AlT(s, 28, "MtSecondaryBrush"); c.Padding = new Thickness(10, 0, 10, 3); c.Background = Brushes.Transparent; c.Cursor = Cursors.Hand; c.Tag = "chev";
                c.MouseLeftButtonDown += (_, e) => { e.Handled = true; PadNavigator.SetFocus(b); AlStepRow(b, dir, "click"); };
                return c;
            }
            vp.Children.Add(Chev("‹", -1)); vp.Children.Add(value); vp.Children.Add(Chev("›", 1));
        }
        else vp.Children.Add(value);
        Grid.SetColumn(vp, 1);
        g.Children.Add(vp);
        b.Content = g;
        b.GotKeyboardFocus += (_, _) => AlFoot();
        return b;
    }

    private const double AlFieldH = 78, AlFieldGap = 12, AlBtnH = 64;

    private Grid BuildAlStep2()
    {
        var page = new Grid { Margin = new Thickness(96, 0, 96, 0), Visibility = Visibility.Collapsed };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var head = new StackPanel { Margin = new Thickness(0, 56, 0, 0) };
        var title = AlT("Check and add", 60, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        title.Margin = new Thickness(-2, 6, 0, 0);
        head.Children.Add(AlKicker("Step 2 of 2")); head.Children.Add(title);
        page.Children.Add(head);
        _alTopBack2 = AlTopBack("Back", () => AlPad(NavCommand.Back));
        page.Children.Add(_alTopBack2);
        var body = new Grid { Margin = new Thickness(0, 56, 0, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // cover
        _alCover = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(_alCover, BitmapScalingMode.HighQuality);
        _alCoverTitle = AlT("", 26, "MtSecondaryBrush", null, "SerifHeadingFont");
        _alCoverTitle.TextWrapping = TextWrapping.Wrap; _alCoverTitle.TextAlignment = TextAlignment.Center; _alCoverTitle.Margin = new Thickness(24); _alCoverTitle.FontStyle = FontStyles.Italic;
        var coverBox = new Border { Width = 330, Height = 495, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
            Background = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x1D, 0x25, 0x38))), Child = new Grid { Children = { _alCoverTitle, _alCover } } };
        Controls.RoundClip.SetRadius(coverBox, 14);
        AutomationProperties.SetName(coverBox, "Cover");
        body.Children.Add(coverBox);
        // right column
        var col = new StackPanel { MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -8, 0, 0) };
        _alMeta = AlT("", 23, "MtSecondaryBrush");
        AutomationProperties.SetName(_alMeta, "VNDB match");
        _alTitle = AlT("", 62, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        _alTitle.TextWrapping = TextWrapping.Wrap; _alTitle.TextTrimming = TextTrimming.WordEllipsis; _alTitle.MaxHeight = 156; _alTitle.Margin = new Thickness(-2, 4, 0, 24);
        _alTitle.Tag = "altitle";
        AutomationProperties.SetName(_alTitle, "Game title");
        col.Children.Add(_alMeta); col.Children.Add(_alTitle);
        _alRowLaunch = AlField("allaunch", "Launch file", out _, chevrons: true);
        _alRowSettings = AlField("alsettings", "Settings app", out _);
        var folderGrid = new Grid();
        folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        folderGrid.Children.Add(AlT("Folder", 23, "MtSecondaryBrush"));
        var fv = AlT("", 23, "MtTextBrush"); fv.HorizontalAlignment = HorizontalAlignment.Right; fv.TextTrimming = TextTrimming.CharacterEllipsis; fv.Tag = "folder"; fv.Margin = new Thickness(0, 0, 6, 2);
        Grid.SetColumn(fv, 1); folderGrid.Children.Add(fv);
        _alRowFolder = new Border { Height = AlFieldH, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 0, AlFieldGap), Padding = new Thickness(30, 0, 24, 0), Background = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0x1E, 0x25, 0x38))), Child = folderGrid };
        AutomationProperties.SetName(_alRowFolder, "Folder (read only)");
        _alRowDest = AlField("aldest", "Add to", out _, chevrons: true);
        _alRowCol = AlField("alcol", "Collection", out _, chevrons: true);
        foreach (var r in new FrameworkElement[] { _alRowLaunch, _alRowSettings, _alRowFolder, _alRowDest, _alRowCol }) col.Children.Add(r);
        _alRowLaunch.Click += (_, _) => AlOpenLaunchDrawer("click");
        _alRowSettings.Click += (_, _) => AlOpenSettingsDrawer("click");
        _alRowDest.Click += (_, _) => AlStepRow(_alRowDest, 1, "click");
        _alRowCol.Click += (_, _) => AlOpenCollectionDrawer("click");
        _alNote = AlT("", 21, "MtSecondaryBrush"); _alNote.TextWrapping = TextWrapping.Wrap; _alNote.Margin = new Thickness(4, 4, 0, 6); _alNote.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(_alNote, "Note");
        col.Children.Add(_alNote);
        // buttons
        var ag = AlGlyphCc("A", new Thickness(0, 0, 14, 0), "Enter", dark: true);
        _alAddText = new TextBlock { Text = "Add to Library", VerticalAlignment = VerticalAlignment.Center };
        _alAdd = new Button { Style = (Style)FindResource("TvMattePrimary"), Tag = "aladd", Height = AlBtnH, FontSize = 25, Padding = new Thickness(20, 0, 28, 0), Margin = new Thickness(0, 0, 16, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { ag, _alAddText } } };
        _alAdd.Click += (_, _) => _ = AlSaveAsync("Add button");
        var yg = AlGlyphCc("Y", new Thickness(0, 0, 14, 0), "F2");
        _alChange = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "alchange", Height = AlBtnH, FontSize = 25, Padding = new Thickness(20, 0, 26, 0), Margin = new Thickness(0, 0, 16, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { yg, new TextBlock { Text = "Change match", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_alChange, "Change match");
        _alChange.Click += (_, _) => AlOpenMatchDrawer("click");
        _alEdit = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "aledit", Height = AlBtnH, FontSize = 25, Padding = new Thickness(24, 0, 26, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 20, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "Edit title", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_alEdit, "Edit title");
        _alEdit.Click += (_, _) => AlEditTitle("click");
        foreach (var b in new[] { _alAdd, _alChange, _alEdit }) b.GotKeyboardFocus += (_, _) => AlFoot();
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0), Children = { _alAdd, _alChange, _alEdit } };
        col.Children.Add(btnRow);
        _alTitleBox = new TextBox { Visibility = Visibility.Collapsed, Width = 0, Height = 0 };
        AutomationProperties.SetName(_alTitleBox, "Title");
        col.Children.Add(_alTitleBox);
        Grid.SetColumn(col, 1);
        body.Children.Add(col);
        Grid.SetRow(body, 1);
        page.Children.Add(body);
        _alFoot2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 46) };
        AutomationProperties.SetName(_alFoot2, "Check and add hints");
        Grid.SetRow(_alFoot2, 2);
        page.Children.Add(_alFoot2);
        return page;
    }

    private void ShowAlStep(int step)
    {
        _alStep = step;
        _alStep1!.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        _alStep2!.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        AlGlyphs();
        AlFoot();
    }

    /// <summary>The page's own pad prompts follow the last input (pad glyphs, or nothing for the keyboard: the label says the key).</summary>
    private readonly List<ContentControl> _alGlyphCcs = new();
    private bool? _alGlyphPad, _alGlyphLight;

    private ContentControl AlGlyphCc(string pad, Thickness margin, string key = "", bool dark = false)
    {
        var cc = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = margin, Tag = $"{pad}|{key}|{(dark ? "d" : "")}" };
        _alGlyphCcs.Add(cc);
        return cc;
    }

    private void AlGlyphs()
    {
        if (_alGlyphPad == _tvPadPrompts && _alGlyphLight == LightChosen) return;
        _alGlyphPad = _tvPadPrompts; _alGlyphLight = LightChosen;
        foreach (var cc in _alGlyphCcs)
        {
            var t = ((string)cc.Tag).Split('|');
            cc.Content = _tvPadPrompts ? V8Glyph(t[0], t[1], 0.9, t[2] == "d" ? (LightChosen ? Brushes.White : AlOnAccent) : LightChosen ? V80Fz(Hex(TvAppearance.Day.Secondary)) : null) : t[1].Length > 0 ? KeyGlyph(t[1], 0.8) : null;
            cc.Visibility = cc.Content is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // ===================================================================================================================== step 1: places and folders

    private async Task LoadAlPlacesAsync()
    {
        var places = await Task.Run(() =>
        {
            var list = new List<AlPlace>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType is DriveType.NoRootDirectory or DriveType.Unknown) continue;
                    var ready = Task.Run(() => d.IsReady);
                    if (!ready.Wait(1500) || !ready.Result) continue; // a disconnected network drive never stalls the list
                    string letter = d.Name.TrimEnd('\\');
                    string label = d.VolumeLabel is { Length: > 0 } v ? v : d.DriveType switch { DriveType.Removable => "USB drive", DriveType.Network => "Network drive", DriveType.CDRom => "Disc", _ => "Local Disk" };
                    list.Add(new AlPlace(d.RootDirectory.FullName, $"{label} ({letter})", d.DriveType == DriveType.Network ? "" : d.DriveType == DriveType.Removable ? "" : ""));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AggregateException) { }
            }
            return list;
        });
        var down = AlKnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (AlDirExists(down)) places.Add(new AlPlace(down, "Downloads", ""));
        if (AlDirExists(desk)) places.Add(new AlPlace(desk, "Desktop", ""));
        _alPlaces = places;
        if (!_alOpen) return;
        RenderAlPlaces();
        if (_alPath is null) AlNavigate(null, focusChild: null, how: "drives listed");
        Log.Info($"v1.82 Add local game: places [{string.Join(", ", places.Select(p => p.Label))}]");
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);

    private static string? AlKnownFolder(Guid id) { try { return SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0 ? p : null; } catch (Exception) { return null; } }

    private static bool AlDirExists(string? p) { try { return !string.IsNullOrEmpty(p) && Directory.Exists(p); } catch (Exception) { return false; } }

    private void RenderAlPlaces()
    {
        _alPlacesPanel!.Children.Clear();
        _alPlaceBtns.Clear();
        foreach (var pl in _alPlaces)
        {
            var place = pl;
            var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = "alplace", Height = 72, Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent, Padding = new Thickness(24, 0, 18, 0), DataContext = place.Path };
            var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = place.Glyph, FontSize = 22, Width = 30, Margin = new Thickness(0, 1, 18, 0), VerticalAlignment = VerticalAlignment.Center };
            ic.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
            var t = AlT(place.Label, 26, "MtTextBrush");
            b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { ic, t } };
            AutomationProperties.SetName(b, $"Place: {place.Label}");
            b.Click += (_, _) => { AlNavigate(place.Path, null, "place click"); AlFocusList(); };
            b.GotKeyboardFocus += (_, _) => AlFoot();
            _alPlacesPanel.Children.Add(b);
            _alPlaceBtns.Add(b);
        }
        AlMarkPlace();
    }

    private void AlMarkPlace()
    {
        foreach (var b in _alPlaceBtns)
        {
            bool cur = _alPath is not null && b.DataContext is string p && LocalImport.IsInside(LocalImport.NormalizePath(_alPath), LocalImport.NormalizePath(p))
                && !_alPlaceBtns.Any(o => o != b && o.DataContext is string op && op.Length > p.Length && LocalImport.IsInside(LocalImport.NormalizePath(_alPath), LocalImport.NormalizePath(op)));
            b.Background = cur ? AlRowFocus : Brushes.Transparent;
            AutomationProperties.SetItemStatus(b, cur ? "current" : "");
        }
    }

    /// <summary>Shows <paramref name="path"/> (null: This PC, the drives). The folder list is read in the background; a newer navigation wins.</summary>
    private void AlNavigate(string? path, string? focusChild, string how)
    {
        if (_alPath is { } old && _alListScroll is not null) _alScrollAt[old] = _alListScroll.VerticalOffset;
        _alPath = path;
        _alScanCts?.Cancel(); _alScanning = null;
        _alDirCts?.Cancel();
        _alPeekCts?.Cancel();
        var cts = _alDirCts = new CancellationTokenSource();
        int gen = ++_alDirGen;
        _alCrumb!.Inlines.Clear();
        if (path is null) _alCrumb.Inlines.Add(new System.Windows.Documents.Run("This PC") { FontWeight = FontWeights.SemiBold });
        else
        {
            _alCrumb.Inlines.Add(new System.Windows.Documents.Run("This PC"));
            var parts = AlCrumbParts(path);
            for (int i = 0; i < parts.Count; i++)
                _alCrumb.Inlines.Add(new System.Windows.Documents.Run($"  ›  {parts[i]}") { FontWeight = i == parts.Count - 1 ? FontWeights.SemiBold : FontWeights.Normal });
        }
        AutomationProperties.SetItemStatus(_alCrumb, path ?? "This PC");
        Vis(_alUseCurrent!, path is not null && Path.GetPathRoot(path)?.TrimEnd('\\') != path.TrimEnd('\\'));
        if (_alTopBack1!.Content is StackPanel sp && sp.Children.OfType<ContentControl>().FirstOrDefault() is { } bg) bg.Opacity = path is null ? 1 : 0; // B cancels only at This PC (inside a folder it goes up)
        AlMarkPlace();
        _alList!.Children.Clear(); _alRows.Clear();
        _alCount!.Text = path is null ? $"{_alPlaces.Count(p => p.Path.Length <= 3)} DRIVES" : "READING…";
        AlMsg(null);
        if (path is null)
        {
            var drives = _alPlaces.Where(p => p.Path.Length <= 3).ToList();
            foreach (var d in drives) AlAddRow(d.Path, d.Label, drive: true);
            _alCount.Text = drives.Count == 0 ? "LOOKING FOR DRIVES…" : $"{drives.Count} DRIVE{(drives.Count == 1 ? "" : "S")}";
            AlAfterList(focusChild, how);
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                var di = new DirectoryInfo(path);
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false };
                // browsing is one level per press, so a junction is listed like any folder (the recursive scan never follows one)
                var dirs = di.EnumerateDirectories("*", opts).Select(d => d.FullName).Take(2000).ToList();
                dirs.Sort(StringComparer.CurrentCultureIgnoreCase);
                return (dirs, (string?)null);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return (new List<string>(), "Windows doesn't allow opening this folder."); }
            catch (Exception ex) when (ex is IOException or ArgumentException) { return (new List<string>(), AlDirExists(path) ? $"This folder couldn't be read: {ex.Message}" : "This folder isn't available any more. Is the drive connected?"); }
        }, cts.Token).ContinueWith(t =>
        {
            if (gen != _alDirGen || !_alOpen || t.IsCanceled) return; // a newer folder was opened meanwhile
            if (t.IsFaulted) { AlMsg("This folder couldn't be read."); return; }
            var (dirs, err) = t.Result;
            foreach (var d in dirs) AlAddRow(d, Path.GetFileName(d.TrimEnd('\\')), drive: false);
            _alCount!.Text = err is not null ? "" : dirs.Count == 0 ? "NO FOLDERS HERE" : $"{dirs.Count} FOLDER{(dirs.Count == 1 ? "" : "S")}";
            if (err is not null) AlMsg(err);
            else if (dirs.Count == 0) AlMsg("No folders inside. Press X to use this folder, or B to go up.");
            AlAfterList(focusChild, how);
            Log.Info($"v1.82 Add local game: {path} listed ({dirs.Count} folder(s){(err is null ? "" : $"; {err}")}) ({how})");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static List<string> AlCrumbParts(string path)
    {
        var parts = new List<string>();
        var root = Path.GetPathRoot(path) ?? "";
        parts.Add(root.TrimEnd('\\'));
        foreach (var s in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)) parts.Add(s);
        if (parts.Count > 5) parts = [parts[0], "…", .. parts.TakeLast(3)];
        return parts;
    }

    private void AlMsg(string? text)
    {
        _alMsg1!.Text = text ?? "";
        _alMsg1.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AlAddRow(string path, string label, bool drive)
    {
        var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = "alrow", Height = 78, Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent, Padding = new Thickness(26, 0, 26, 0), DataContext = path };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = drive ? "" : "", FontSize = 24, Width = 34, Margin = new Thickness(0, 1, 20, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = AlHintBlue };
        g.Children.Add(ic);
        var t = AlT(label, 27, "MtTextBrush"); Grid.SetColumn(t, 1); g.Children.Add(t);
        var hint = AlT("", 23, "MtSecondaryBrush"); hint.Margin = new Thickness(18, 0, 0, 1); Grid.SetColumn(hint, 2); g.Children.Add(hint);
        b.Content = g;
        AutomationProperties.SetName(b, label);
        var row = new AlRow(b, path, drive, label, hint);
        // a click selects; a click on the selected folder opens it (the button takes focus on mouse down, so the state is read there)
        bool wasSelected = false;
        b.PreviewMouseLeftButtonDown += (_, _) => wasSelected = ReferenceEquals(PadNavigator.FocusOf(this), b);
        b.Click += (_, _) =>
        {
            bool mouse = Mouse.LeftButton == MouseButtonState.Released && b.IsMouseOver;
            if (mouse && !wasSelected) { PadNavigator.SetFocus(b); AlRowFocused(row); AlFoot(); Log.Info($"v1.82 Add local game: '{row.Label}' selected (click)"); return; }
            AlOpenRow(row, mouse ? "click on the selected folder" : "click");
        };
        b.MouseDoubleClick += (_, e) => { e.Handled = true; };
        b.GotKeyboardFocus += (_, _) => { AlRowFocused(row); AlFoot(); };
        _alList!.Children.Add(b);
        _alRows.Add(row);
        if (!drive) AlApplyHint(row);
    }

    private void AlAfterList(string? focusChild, string how)
    {
        _alListScroll!.UpdateLayout();
        var target = focusChild is not null ? _alRows.FirstOrDefault(r => string.Equals(r.Path.TrimEnd('\\'), focusChild.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) : null;
        if (target is null && _alPath is not null && _alLastChild.TryGetValue(_alPath, out var lc)) target = _alRows.FirstOrDefault(r => string.Equals(r.Path, lc, StringComparison.OrdinalIgnoreCase));
        double? at = _alPath is not null && _alScrollAt.TryGetValue(_alPath, out var s) ? s : null;
        if (at is double off) _alListScroll.ScrollToVerticalOffset(off); else _alListScroll.ScrollToTop();
        bool placesHadFocus = PadNavigator.FocusOf(this) is FrameworkElement pf && _alPlacesPanel!.IsAncestorOf(pf);
        if (!placesHadFocus || how is "up" or "open" or "open folder")
        {
            var f = target?.Btn ?? _alRows.FirstOrDefault()?.Btn;
            if (f is not null) { _alStep1!.UpdateLayout(); PadNavigator.SetFocus(f); f.BringIntoView(); }
            else if (_alPlaceBtns.FirstOrDefault() is { } pb && !placesHadFocus) PadNavigator.SetFocus(pb);
        }
        if (_alRows.Count == 0) AlSummary(null);
        _ = AlPeekAllAsync();
        AlFoot();
    }

    private void AlFocusList()
    {
        var f = _alRows.FirstOrDefault(r => _alPath is not null && _alLastChild.TryGetValue(_alPath, out var lc) && string.Equals(r.Path, lc, StringComparison.OrdinalIgnoreCase))?.Btn ?? _alRows.FirstOrDefault()?.Btn;
        if (f is not null) { PadNavigator.SetFocus(f); f.BringIntoView(); }
    }

    private void AlRowFocused(AlRow row)
    {
        if (_alPath is not null) _alLastChild[_alPath] = row.Path;
        if (_alScanning is not null && !string.Equals(_alScanning, row.Path, StringComparison.OrdinalIgnoreCase)) { _alScanCts?.Cancel(); _alScanning = null; Log.Info("v1.82 Add local game: scan superseded (focus moved)"); }
        AlSummary(row);
        if (!row.Drive && !_alPeeks.ContainsKey(row.Path)) _ = AlPeekOneAsync(row);
    }

    private AlRow? AlFocusedRow() => PadNavigator.FocusOf(this) is Button b ? _alRows.FirstOrDefault(r => ReferenceEquals(r.Btn, b)) : null;

    private void AlApplyHint(AlRow row)
    {
        var (state, _) = AlLinkState(row.Path);
        string text = ""; Brush? brush = null;
        if (state is not null) { text = state; brush = AlGold; }
        else if (_alPeeks.TryGetValue(row.Path, out var p))
        {
            if (p.Inaccessible) text = "No access";
            else if (p.LooksLikeGame) { text = "Game"; brush = AlHintBlue; }
        }
        row.Hint.Text = text;
        if (brush is not null) row.Hint.Foreground = brush; else row.Hint.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush");
        AutomationProperties.SetItemStatus(row.Btn, text);
    }

    private async Task AlPeekOneAsync(AlRow row)
    {
        var ct = (_alPeekCts ??= new CancellationTokenSource()).Token;
        try
        {
            var p = await Task.Run(() => LocalImport.Peek(row.Path, ct), ct);
            _alPeeks[row.Path] = p;
            if (!_alOpen) return;
            AlApplyHint(row);
            if (AlFocusedRow() is { } fr && ReferenceEquals(fr, row)) AlSummary(row);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The hints of every row, one folder at a time in the background (the focused folder first); a new folder cancels it.</summary>
    private async Task AlPeekAllAsync()
    {
        _alPeekCts?.Cancel();
        var cts = _alPeekCts = new CancellationTokenSource();
        var ct = cts.Token;
        int gen = _alDirGen;
        var rows = _alRows.Where(r => !r.Drive).ToList();
        var first = AlFocusedRow();
        if (first is not null && rows.Remove(first)) rows.Insert(0, first);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int n = 0;
        foreach (var r in rows.Take(300))
        {
            if (ct.IsCancellationRequested || gen != _alDirGen || !_alOpen) return;
            if (_alPeeks.ContainsKey(r.Path)) { AlApplyHint(r); continue; }
            try
            {
                var p = await Task.Run(() => LocalImport.Peek(r.Path, ct), ct);
                if (gen != _alDirGen) return;
                _alPeeks[r.Path] = p; n++;
                AlApplyHint(r);
                if (AlFocusedRow() is { } fr && ReferenceEquals(fr, r)) AlSummary(r);
            }
            catch (OperationCanceledException) { return; }
        }
        if (n > 0) Log.Info($"v1.82 Add local game: {n} folder(s) previewed in {sw.ElapsedMilliseconds} ms ({_alPeeks.Values.Count(p => p.LooksLikeGame)} look like games)");
    }

    /// <summary>The right panel for the highlighted folder (or the current folder when the list is empty).</summary>
    private void AlSummary(AlRow? row)
    {
        string? path = row?.Path ?? _alPath;
        if (path is null) { _alSum!.Visibility = Visibility.Collapsed; return; }
        _alSum!.Visibility = Visibility.Visible;
        bool drive = row?.Drive ?? false;
        string name = row?.Label ?? Path.GetFileName(path.TrimEnd('\\'));
        var (state, linked) = AlLinkState(path);
        _alPeeks.TryGetValue(path, out var peek);
        bool scanning = _alScanning is not null && string.Equals(_alScanning, path, StringComparison.OrdinalIgnoreCase);
        string kick;
        if (scanning) kick = "Looking for game files";
        else if (drive) kick = "Drive";
        else if (state is not null) kick = state;
        else if (peek?.LooksLikeGame == true) kick = "Game found";
        else kick = "Folder";
        _alSumKick!.Text = string.Join(" ", kick.ToUpperInvariant().ToCharArray());
        _alSumTitle!.Text = linked ?? (peek?.LooksLikeGame == true ? LocalImport.TitleFor(path, peek.Recommended) ?? name : name);
        if (drive) { _alSumL1!.Text = "Open the drive (A) and highlight the game's folder."; _alSumL2!.Text = ""; }
        else if (scanning) { _alSumL1!.Text = "Scanning this folder and its subfolders…"; _alSumL2!.Text = "Press B to stop."; }
        else if (peek is null) { _alSumL1!.Text = "Reading…"; _alSumL2!.Text = ""; }
        else if (peek.Inaccessible) { _alSumL1!.Text = "Windows doesn't allow reading this folder."; _alSumL2!.Text = ""; }
        else
        {
            _alSumL1!.Text = peek.Recommended is { } rec ? $"Launch file: {rec.FileName}" : peek.Exes.Count > 0 ? $"{peek.Exes.Count} program{(peek.Exes.Count == 1 ? "" : "s")}, no clear game file yet" : "No programs at the top level";
            _alSumL2!.Text = $"{(peek.Partial ? "Over " : "")}{peek.Items} item{(peek.Items == 1 ? "" : "s")} in folder";
        }
        _alSumL2.Visibility = _alSumL2.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _alUse!.IsEnabled = !drive && !scanning;
        AutomationProperties.SetItemStatus(_alSum, $"{kick}|{_alSumTitle.Text}|{_alSumL1.Text}");
    }

    private void AlOpenRow(AlRow row, string how)
    {
        Cue(UiCue.Navigate, "add local open folder");
        if (!AlDirExists(row.Path)) { AlMsg("This folder isn't available any more. Is the drive connected?"); Log.Info($"v1.82 Add local game: {row.Path} gone ({how})"); return; }
        AlNavigate(row.Path, null, "open folder");
        Log.Info($"v1.82 Add local game: opened {row.Path} ({how})");
    }

    private void AlUp(string how)
    {
        if (_alPath is null) { CloseAddLocal($"B at This PC ({how})"); return; }
        var from = _alPath;
        var parent = Path.GetDirectoryName(from.TrimEnd('\\'));
        if (Path.GetPathRoot(from)?.TrimEnd('\\') == from.TrimEnd('\\')) parent = null; // a drive's root → This PC
        Cue(UiCue.Back, "add local up");
        AlNavigate(parent, focusChild: from, how: "up");
        Log.Info($"v1.82 Add local game: up from {from} to {parent ?? "This PC"} ({how})");
    }

    private void AlUseFocused(string how)
    {
        var row = AlFocusedRow();
        if (row is null)
        {
            if (_alPath is not null && _alRows.Count == 0) { AlChoose(_alPath, $"{how} (current folder)"); return; }
            if (_alPath is not null && PadNavigator.FocusOf(this) is FrameworkElement f && (_alPlacesPanel!.IsAncestorOf(f) || ReferenceEquals(f, _alUse)) && _alLastChild.TryGetValue(_alPath, out var lc) && _alRows.FirstOrDefault(r => r.Path == lc) is { } lr) row = lr;
            else return;
        }
        if (row.Drive) { AlMsg("Open the drive and choose the game's own folder."); Cue(UiCue.Back, "add local drive"); return; }
        AlChoose(row.Path, how);
    }

    /// <summary>X / Use this folder: scan it (background, cancellable), then Check and add.</summary>
    private void AlChoose(string folder, string how)
    {
        if (!AlDirExists(folder)) { AlMsg("This folder isn't available any more. Is the drive connected?"); return; }
        _alScanCts?.Cancel();
        var cts = _alScanCts = new CancellationTokenSource();
        int gen = ++_alScanGen;
        _alScanning = folder;
        AlSummary(AlFocusedRow());
        Cue(UiCue.Confirm, "add local scan");
        Log.Info($"v1.82 Add local game: scanning {folder} ({how})");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int delay = int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_SCAN_DELAY_MS"), out var dms) ? Math.Clamp(dms, 0, 20000) : 0;
        _ = Task.Run(async () =>
        {
            if (delay > 0) await Task.Delay(delay, cts.Token);
            return LocalImport.Scan(folder, cts.Token);
        }, cts.Token).ContinueWith(t =>
        {
            if (gen != _alScanGen || !_alOpen || t.IsCanceled || cts.IsCancellationRequested)
            {
                Log.Info($"v1.82 Add local game: scan of {folder} {(t.IsCanceled || cts.IsCancellationRequested ? "cancelled" : "superseded")}; result ignored");
                return;
            }
            _alScanning = null;
            if (t.IsFaulted) { AlMsg($"The folder couldn't be scanned: {t.Exception?.GetBaseException().Message}"); AlSummary(AlFocusedRow()); return; }
            var scan = t.Result;
            Log.Info($"v1.82 Add local game: scan of {folder}: {scan.Candidates.Count} .exe ({scan.Games.Count()} game, {scan.SettingsApps.Count()} settings, {scan.Hidden.Count()} hidden), recommended {scan.Recommended?.File.RelativeDir}\\{scan.Recommended?.FileName} ({scan.Recommended?.Reason}); {scan.SkippedFolders} folder(s) skipped{(scan.Truncated ? ", truncated" : "")} in {sw.ElapsedMilliseconds} ms");
            if (scan.Error is not null && scan.Candidates.Count == 0) { AlMsg(scan.Error); AlSummary(AlFocusedRow()); return; }
            _alLastFolder = Path.GetDirectoryName(folder.TrimEnd('\\')) ?? folder;
            AlStartReview(folder, scan);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ===================================================================================================================== step 2: review

    private void AlStartReview(string folder, ExeScan scan)
    {
        CleanAlCover();
        var r = new AlReview { Folder = folder, Scan = scan, Launch = scan.Recommended };
        _alShowHidden = false; // v1.82.1 each folder starts with its support files hidden (1.82 kept the last folder's choice)
        r.Title = LocalImport.TitleFor(folder, scan.Recommended) ?? Path.GetFileName(folder.TrimEnd('\\'));
        r.Query = r.Title;
        _alReview = r;
        ShowAlStep(2);
        AlFillReview();
        _alCover!.Source = null;
        if (Animate) PanelEntrance(_alStep2!, 150, 10);
        TvRoot.UpdateLayout();
        AlFocus(r.Launch is not null ? _alAdd : scan.Candidates.Count > 0 ? _alRowLaunch : _alAdd!.IsEnabled ? _alAdd : _alRowLaunch);
        Log.Info($"v1.82 Add local game: Check and add for {folder}: launch {r.Launch?.FileName ?? "none"}, settings candidates {scan.SettingsApps.Count()}, focus {PadNavigator.DescribeFocus(this)}");
        r.Lookup = AlLookupAsync(r, r.Query, auto: true);
    }

    private void AlFocus(FrameworkElement? f)
    {
        if (f is null) return;
        if (!f.IsEnabled || f.Visibility != Visibility.Visible) f = _alRowLaunch;
        if (!f!.IsVisible) _alRoot!.UpdateLayout();
        PadNavigator.SetFocus(f);
        var want = f;
        if (!ReferenceEquals(PadNavigator.FocusOf(this), f)) Dispatcher.BeginInvoke(() => { if (_alOpen && want.IsVisible) { PadNavigator.SetFocus(want); AlFoot(); } }, DispatcherPriority.Loaded);
        AlFoot();
    }

    private List<(string Text, Guid? Id)> AlCollections()
    {
        var list = new List<(string, Guid?)> { ("None", null) };
        foreach (var c in _vm.Collections.Items.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)) list.Add((c.Name, c.Id));
        return list;
    }

    /// <summary>Everything Check and add shows, from the review state.</summary>
    private void AlFillReview()
    {
        if (_alReview is not { } r) return;
        var scan = r.Scan;
        _alTitle!.Text = r.Title.Length > 0 ? r.Title : "Untitled game";
        _alCoverTitle!.Text = _alTitle.Text;
        _alMeta!.Text = r.MatchState switch
        {
            "searching" => "Looking up on VNDB…",
            "matched" when r.Match is { } m => string.Join(" · ", new[] { "Matched on VNDB", m.Developers.FirstOrDefault(), m.Released?.Length >= 4 ? m.Released[..4] : null }.Where(x => !string.IsNullOrEmpty(x))),
            "offline" => "VNDB couldn't be reached · you can add without a match",
            "cleared" => "No VNDB link · Change match to link one",
            _ => "No VNDB match found · Change match to search",
        };
        // launch file
        var lv = AlValue(_alRowLaunch!);
        lv.Text = r.Launch?.FileName ?? (scan.Candidates.Count == 0 ? "No programs found" : "Choose a launch file");
        lv.SetResourceReference(TextBlock.ForegroundProperty, r.Launch is null ? "MtSecondaryBrush" : "MtTextBrush");
        int alts = scan.Visible.Count();
        foreach (var c in AlChevrons(_alRowLaunch!)) c.Visibility = alts > 1 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_alRowLaunch!, $"Launch file: {lv.Text}{(r.Launch?.Reason is { } why && !r.LaunchManual ? $" ({why})" : "")}");
        _alRowLaunch!.IsEnabled = scan.Candidates.Count > 0;
        // settings
        bool settingsRow = scan.SettingsApps.Any() || r.SettingsApp is not null;
        Vis(_alRowSettings!, settingsRow);
        AlValue(_alRowSettings!).Text = r.SettingsApp?.FileName ?? "None";
        AutomationProperties.SetName(_alRowSettings!, $"Settings app: {r.SettingsApp?.FileName ?? "None"}");
        // folder
        if (_alRowFolder!.Child is Grid fg && fg.Children.OfType<TextBlock>().FirstOrDefault(t => t.Tag as string == "folder") is { } ft) { ft.Text = AlShortPath(r.Folder); ft.ToolTip = r.Folder; AutomationProperties.SetName(ft, r.Folder); }
        // destination and collection
        AlValue(_alRowDest!).Text = r.ToWant ? "Want to read" : "Library";
        AutomationProperties.SetName(_alRowDest!, $"Add to: {(r.ToWant ? "Want to read" : "Library")}. Left and Right change it");
        Vis(_alRowCol!, !r.ToWant);
        var cols = AlCollections();
        if (r.Collection is Guid cid && cols.All(c => c.Id != cid)) r.Collection = null;
        AlValue(_alRowCol!).Text = cols.First(c => c.Id == r.Collection).Text;
        foreach (var c in AlChevrons(_alRowCol!)) c.Visibility = cols.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_alRowCol!, $"Collection: {AlValue(_alRowCol!).Text}. Left and Right change it");
        if (_alRowCol!.IsKeyboardFocused && r.ToWant) PadNavigator.SetFocus(_alRowDest!);
        // the primary button and the note
        var (ok, note, label) = AlReadiness(r);
        _alAddText!.Text = label;
        AutomationProperties.SetName(_alAdd!, label);
        _alAdd!.IsEnabled = ok && !_alSaving;
        AlNote(note);
        AlFoot();
    }

    private (bool Ok, string? Note, string Label) AlReadiness(AlReview r)
    {
        string label = r.ToWant ? "Add to Want to read" : "Add to Library";
        if (_alSaving) return (false, null, "Adding…");
        if (r.Scan.Candidates.Count == 0)
            return (false, "This folder has no programs (.exe) in it or its subfolders. Press B and choose the folder the game is installed in.", label);
        if (r.Launch is null)
            return (false, r.Scan.Visible.Any() ? "Choose the file that starts the game (A on Launch file)." :
                $"No program that starts a game was found here: {r.Scan.Hidden.Count()} support file{(r.Scan.Hidden.Count() == 1 ? "" : "s")} (installers, redistributables). Press A on Launch file to look at them, or B to choose another folder.", label);
        var exe = LocalImport.NormalizePath(r.Launch.FullPath);
        if (exe is not null && _alExeLib.TryGetValue(exe, out var inLib)) return (true, $"This launch file is already in your Library as “{inLib}”. It won't be added twice.", "Show in Library");
        if (exe is not null && _alExeWant.TryGetValue(exe, out var inWant))
            return r.ToWant ? (true, $"This launch file is already in Want to read as “{inWant}”.", "Show in Want to read") : (true, $"In Want to read as “{inWant}”: it moves into Library with this launch file.", label);
        if (r.ToWant && r.Match is null)
            return (false, r.MatchState == "searching" ? "Looking up the title on VNDB…" : "Want to read keeps VNDB titles. Change match (Y) to pick one, or add it to Library.", label);
        if (r.ToWant && Wishlist.Get(r.Match!.Id) is { Local: { } other } && LocalImport.NormalizePath(other.ExePath) != exe)
            return (false, $"“{r.Match.Title}” is already in Want to read with another copy ({other.Folder}). Add this one to Library instead.", label);
        string? warn = r.LaunchManual && r.Launch.Kind == ExeKind.Support ? $"{r.Launch.FileName} is usually a {r.Launch.HiddenReason?.ToLowerInvariant()}; it was chosen by hand." : null;
        if (warn is null && r.Launch.Kind == ExeKind.Settings) warn = $"{r.Launch.FileName} looks like a settings tool. Play will start it.";
        if (warn is null && r.Scan.SkippedFolders > 0) warn = $"{r.Scan.SkippedFolders} subfolder{(r.Scan.SkippedFolders == 1 ? "" : "s")} couldn't be read.";
        return (true, warn, label);
    }

    /// <summary>A long path with its end kept (the folder's own name matters most): "C:\…\Games\Fata Morgana no Yakata".</summary>
    private static string AlShortPath(string path, int max = 58)
    {
        if (path.Length <= max) return path;
        var root = Path.GetPathRoot(path) ?? "";
        var parts = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        string tail = "";
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            var next = parts[i] + (tail.Length > 0 ? "\\" + tail : "");
            if (root.Length + 2 + next.Length > max && tail.Length > 0) break;
            tail = next;
        }
        var s = $"{root}…\\{tail}";
        return s.Length <= max + 12 ? s : "…" + path[^max..];
    }

    private void AlNote(string? text)
    {
        _alNote!.Text = text ?? "";
        _alNote.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock AlValue(Button row) =>
        ((row.Content as Grid)!.Children.OfType<StackPanel>().First()).Children.OfType<TextBlock>().First(t => t.Tag as string != "chev");

    private static IEnumerable<TextBlock> AlChevrons(Button row) =>
        ((row.Content as Grid)!.Children.OfType<StackPanel>().First()).Children.OfType<TextBlock>().Where(t => t.Tag as string == "chev");

    /// <summary>Left / Right on a value row (Launch file among the shown files, Add to, Collection).</summary>
    private void AlStepRow(Button row, int dir, string how)
    {
        if (_alReview is not { } r || _alSaving) return;
        switch (row.Tag as string)
        {
            case "allaunch":
            {
                var list = r.Scan.Visible.ToList();
                if (list.Count < 2) return;
                int i = r.Launch is null ? -1 : list.FindIndex(c => c.FullPath == r.Launch.FullPath);
                int j = i < 0 ? 0 : (i + dir + list.Count) % list.Count;
                r.Launch = list[j]; r.LaunchManual = !ReferenceEquals(list[j], r.Scan.Recommended);
                break;
            }
            case "aldest": r.ToWant = !r.ToWant; break;
            case "alcol":
            {
                var cols = AlCollections();
                if (cols.Count < 2) return;
                int i = cols.FindIndex(c => c.Id == r.Collection);
                r.Collection = cols[(i + dir + cols.Count) % cols.Count].Id;
                break;
            }
            default: return;
        }
        Cue(UiCue.Navigate, "add local value");
        AlFillReview();
        Log.Info($"v1.82 Add local game: {row.Tag} → {AlValue(row).Text} ({how})");
    }

    // ---------- VNDB ----------

    private async Task AlLookupAsync(AlReview r, string? query, bool auto)
    {
        int gen = ++r.Gen;
        r.MatchState = "searching"; r.Query = query;
        if (ReferenceEquals(_alReview, r)) AlFillReview();
        if (string.IsNullOrWhiteSpace(query) || LocalTitleGuess.IsGeneric(query) && auto)
        {
            r.MatchState = "none"; r.Results = new();
            if (ReferenceEquals(_alReview, r)) AlFillReview();
            Log.Info($"v1.82 Add local game: no VNDB query for {r.Folder} (generic or empty name)");
            return;
        }
        try
        {
            var api = S.Vndb;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var hits = await api.SearchVnsAsync(query!, cts.Token);
            if (gen != r.Gen || !ReferenceEquals(_alReview, r)) return; // a newer search, or the review closed
            r.Results = hits.ToList();
            if (!auto) { r.MatchState = r.Match is null ? "none" : "matched"; AlFillReview(); return; }
            if (hits.Count == 0) { r.MatchState = "none"; AlFillReview(); Log.Info($"v1.82 Add local game: VNDB has no result for '{query}'"); return; }
            await AlSetMatchAsync(r, hits[0], "suggested");
        }
        catch (Exception ex) when (ex is VndbException or System.Net.Http.HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            if (gen != r.Gen || !ReferenceEquals(_alReview, r)) return;
            r.MatchState = "offline"; r.MatchError = ex.Message;
            AlFillReview();
            Log.Info($"v1.82 Add local game: VNDB lookup for '{query}' failed ({ex.GetBaseException().Message}); the import goes on without a match");
        }
    }

    private async Task AlSetMatchAsync(AlReview r, VndbVn vn, string how)
    {
        int gen = ++r.Gen;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var full = await S.Vndb.GetVnAsync(vn.Id, cts.Token) ?? vn;
            if (gen != r.Gen || !ReferenceEquals(_alReview, r)) return;
            r.Match = full; r.MatchState = "matched";
            if (!r.TitleEdited) r.Title = full.Title;
            AlFillReview();
            Log.Info($"v1.82 Add local game: VNDB match {full.Id} '{full.Title}' ({how})");
            if (full.Image is { IsHidden: false } img)
            {
                var dl = Path.Combine(S.Store.DownloadsDir, $"vndbcover-{Guid.NewGuid():N}{Path.GetExtension(new Uri(img.Url).AbsolutePath)}");
                try
                {
                    await S.Vndb.DownloadAsync(img.Url, dl, cts.Token);
                    if (gen != r.Gen || !ReferenceEquals(_alReview, r)) { try { File.Delete(dl); } catch (IOException) { } return; }
                    var old = r.CoverTemp; r.CoverTemp = dl;
                    if (old is not null) try { File.Delete(old); } catch (IOException) { }
                    _alCover!.Source = Art.Load(dl, 600);
                }
                catch (Exception ex) when (ex is VndbException or System.Net.Http.HttpRequestException or IOException or TaskCanceledException) { Log.Info($"v1.82 Add local game: cover of {full.Id} not downloaded ({ex.GetBaseException().Message})"); }
            }
            else { _alCover!.Source = null; Log.Info($"v1.82 Add local game: {full.Id} has no cover that may be shown"); }
        }
        catch (Exception ex) when (ex is VndbException or System.Net.Http.HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            if (gen != r.Gen || !ReferenceEquals(_alReview, r)) return;
            r.Match = vn; r.MatchState = "matched";
            if (!r.TitleEdited) r.Title = vn.Title;
            AlFillReview();
            Log.Info($"v1.82 Add local game: details of {vn.Id} not fetched ({ex.GetBaseException().Message}); kept the search result");
        }
    }

    private void AlEditTitle(string how)
    {
        if (_alReview is not { } r || _alSaving) return;
        _alTitleBox!.Text = r.Title;
        _oskTitle = "Game title";
        _oskDone = (keep, text) =>
        {
            if (keep && !string.IsNullOrWhiteSpace(text) && text.Trim() != r.Title) { r.Title = text.Trim(); r.TitleEdited = true; Log.Info($"v1.82 Add local game: title edited to '{r.Title}'"); }
            AlFillReview();
            Dispatcher.BeginInvoke(() => AlFocus(_alEdit), DispatcherPriority.Loaded);
        };
        OpenOsk(_alTitleBox, $"Edit title ({how})");
    }

    // ===================================================================================================================== drawer (launch file, settings app, collection, change match)

    private Grid? _alDrawer;
    private Border? _alDrawerPanel;
    private TextBlock? _alDrawerTitle, _alDrawerSub;
    private StackPanel? _alDrawerRows, _alDrawerFoot;
    private ScrollViewer? _alDrawerScroll;
    private Grid? _alDrawerSearchCell;
    private TextBox? _alDrawerSearch;
    private TextBlock? _alDrawerSearchHint;
    private string? _alDrawerKind;
    private Button? _alDrawerOpener;
    private bool _alShowHidden;
    private readonly List<Button> _alDrawerBtns = new();

    private bool AlDrawerOpen => _alDrawer is { Visibility: Visibility.Visible };

    /// <summary>v1.82.1 the search field's left padding and the TextBox's own text inset (border + the text view's margin): the placeholder
    /// sits exactly where typed text starts.</summary>
    private const double AlSearchPad = 22, AlTextInset = 3.5;
    /// <summary>v1.82.1 the field is being edited with a physical keyboard or mouse (the caret shows); false while the controller only
    /// highlights it (focus outline, no blinking caret).</summary>
    private bool _alSearchTyping;

    private void AlSearchTyping(string how)
    {
        if (_alSearchTyping) return;
        _alSearchTyping = true;
        AlSearchCaret();
        Log.Info($"v1.82 Add local game: search field edited with the keyboard / mouse ({how})");
    }

    private void AlSearchCaret()
    {
        if (_alDrawerSearch is null) return;
        if (_alSearchTyping) _alDrawerSearch.ClearValue(TextBox.CaretBrushProperty);
        else _alDrawerSearch.CaretBrush = Brushes.Transparent;
    }

    private void BuildAlDrawer()
    {
        _alDrawer = new Grid { Visibility = Visibility.Collapsed };
        var scrim = new Border { Background = V8Scrim };
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; AlCloseDrawer("click outside"); };
        _alDrawer.Children.Add(scrim);
        // v1.82.1 the reference's proportions at the Compact TV size (1200 units high): 40 % of the width; a heading 3.9 % of the height (1.82:
        // 4.5 %), ordinary two-line rows about 8 % with 1 % between, a 1.5 % badge
        _alDrawerPanel = new Border { HorizontalAlignment = HorizontalAlignment.Right, Background = V8PanelBrush, Padding = new Thickness(54, 56, 50, 26), RenderTransform = new TranslateTransform() };
        _alDrawerPanel.MouseLeftButtonDown += (_, e) => e.Handled = true;
        var dock = new DockPanel { LastChildFill = true };
        var head = new StackPanel { Margin = new Thickness(20, 0, 16, 22) };
        _alDrawerTitle = AlT("", 47, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        _alDrawerSub = AlT("", 23, "MtSecondaryBrush"); _alDrawerSub.TextWrapping = TextWrapping.Wrap; _alDrawerSub.Margin = new Thickness(1, 8, 0, 0);
        head.Children.Add(_alDrawerTitle); head.Children.Add(_alDrawerSub);
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        // v1.82.1 the text and the placeholder start at the same x (1.82: TvSearch's 50 px padding put the caret inside "Search VNDB by
        // title"); the placeholder goes the moment there is text. A click places the caret and typing goes straight in; the on-screen
        // keyboard opens only on request (A with the controller, F2), never on a click, Tab, typing or Enter (see AlSearchKey)
        _alDrawerSearch = new TextBox { Style = (Style)FindResource("TvSearch"), Tag = "alsearch", FontSize = 24, Height = 64, Padding = new Thickness(AlSearchPad, 0, 16, 0) };
        AutomationProperties.SetName(_alDrawerSearch, "Search VNDB");
        _alDrawerSearchHint = AlT("Search VNDB by title", 24, "MtSecondaryBrush"); _alDrawerSearchHint.Margin = new Thickness(AlSearchPad + AlTextInset, 0, 0, 1); _alDrawerSearchHint.IsHitTestVisible = false;
        _alDrawerSearch.TextChanged += (_, _) => _alDrawerSearchHint.Visibility = _alDrawerSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _alDrawerSearch.GotKeyboardFocus += (_, _) => AlDrawerFoot();
        _alDrawerSearch.LostKeyboardFocus += (_, _) => AlDrawerFoot();
        // a mouse click or a key typed into the field: physical editing (the real caret shows); the controller only highlights it
        _alDrawerSearch.PreviewMouseLeftButtonDown += (_, _) => AlSearchTyping("click");
        _alDrawerSearch.PreviewTextInput += (_, _) => AlSearchTyping("typing");
        _alDrawerSearchCell = new Grid { Margin = new Thickness(0, 0, 16, 16), Children = { _alDrawerSearch, _alDrawerSearchHint }, Visibility = Visibility.Collapsed };
        DockPanel.SetDock(_alDrawerSearchCell, Dock.Top);
        dock.Children.Add(_alDrawerSearchCell);
        _alDrawerFoot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 20, 0, 0) };
        DockPanel.SetDock(_alDrawerFoot, Dock.Bottom);
        dock.Children.Add(_alDrawerFoot);
        _alDrawerRows = new StackPanel { Margin = new Thickness(14, 14, 18, 14) };
        _alDrawerScroll = new ScrollViewer { Content = _alDrawerRows, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-14, -14, 0, 0), PanningMode = PanningMode.VerticalOnly };
        dock.Children.Add(_alDrawerScroll);
        _alDrawerPanel.Child = dock;
        _alDrawer.Children.Add(_alDrawerPanel);
        AutomationProperties.SetName(_alDrawer, "Add local game drawer");
    }

    /// <summary>One drawer row: name (bold), a second line, an optional badge at the right and a check mark at the left.</summary>
    private Button AlDrawerRow(string key, string name, string? line, string? badge, bool check, bool dim, bool accentBadge, Action pick)
    {
        // v1.82.1 two-line rows (the name, then where · size · reason on ONE line that ends in …): 94 high (8 % at Compact), 12 apart; the
        // badge keeps its own column, so it never covers the name, and a long path never grows the row or widens the drawer
        var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = "aldrow", Height = double.NaN, MinHeight = 94, Margin = new Thickness(0, 0, 0, 12), Background = V8RowBrush, Padding = new Thickness(18, 10, 22, 10), DataContext = key };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mark = AlT(check ? "✓" : "", 26, "AccentBrush", FontWeights.SemiBold); mark.Margin = new Thickness(2, 0, 0, 2);
        g.Children.Add(mark);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var n = AlT(name, 28, "MtTextBrush", FontWeights.SemiBold); n.TextTrimming = TextTrimming.CharacterEllipsis;
        n.ToolTip = name;
        texts.Children.Add(n);
        if (!string.IsNullOrEmpty(line)) { var l = AlT(line, 22, "MtSecondaryBrush"); l.TextWrapping = TextWrapping.NoWrap; l.TextTrimming = TextTrimming.CharacterEllipsis; l.Margin = new Thickness(0, 2, 0, 0); l.ToolTip = line; texts.Children.Add(l); }
        Grid.SetColumn(texts, 1); g.Children.Add(texts);
        if (!string.IsNullOrEmpty(badge))
        {
            var bt = new TextBlock { Text = badge, FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var pill = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 5, 12, 7), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = bt };
            if (accentBadge) { pill.Background = AlHintBlue; bt.Foreground = Frozen(new SolidColorBrush(Color.FromRgb(0x10, 0x1A, 0x2C))); }
            else { pill.Background = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))); bt.SetResourceReference(TextBlock.ForegroundProperty, "MtSecondaryBrush"); }
            Grid.SetColumn(pill, 2); g.Children.Add(pill);
        }
        if (dim) texts.Opacity = 0.62;
        b.Content = g;
        AutomationProperties.SetName(b, $"{name}{(line is null ? "" : $", {line}")}{(badge is null ? "" : $", {badge}")}{(check ? ", selected" : "")}");
        AutomationProperties.SetItemStatus(b, check ? "selected" : "");
        b.Click += (_, _) => { Cue(UiCue.Confirm, "add local drawer pick"); pick(); };
        b.GotKeyboardFocus += (_, _) => AlDrawerFoot();
        _alDrawerRows!.Children.Add(b);
        _alDrawerBtns.Add(b);
        return b;
    }

    private void AlShowDrawer(string kind, string title, string sub, Button opener, bool search)
    {
        _alDrawerKind = kind;
        _alDrawerOpener = opener;
        _alDrawerTitle!.Text = title;
        _alDrawerSub!.Text = sub;
        _alDrawerSearchCell!.Visibility = search ? Visibility.Visible : Visibility.Collapsed;
        // v1.82.1 40 % of the page: TvScaled's ActualWidth is already in TV units (1.82 divided it by the scale again: 45 % at Compact)
        double w = Math.Max(700, Math.Round((TvScaled.ActualWidth > 0 ? TvScaled.ActualWidth : 1920) * 0.4));
        _alDrawerPanel!.Width = w;
        bool was = AlDrawerOpen;
        _alDrawer!.Visibility = Visibility.Visible;
        _alDrawer.UpdateLayout(); // rows must be laid out before they can take focus (else the first press only lands it)
        if (Animate && !was)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ((TranslateTransform)_alDrawerPanel.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(56, 0, Ms(170)) { EasingFunction = ease });
            _alDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(140)));
        }
        AlDrawerFoot();
        Log.Info($"v1.82 Add local game: {title} drawer ({kind}) with {_alDrawerBtns.Count} row(s); width {w:0}");
    }

    private void AlClearDrawerRows() { _alDrawerRows!.Children.Clear(); _alDrawerBtns.Clear(); }

    private void AlCloseDrawer(string how, bool restore = true)
    {
        if (!AlDrawerOpen) return;
        _alDrawer!.BeginAnimation(OpacityProperty, null);
        _alDrawer.Visibility = Visibility.Collapsed;
        var kind = _alDrawerKind; _alDrawerKind = null;
        Log.Info($"v1.82 Add local game: drawer {kind} closed ({how})");
        if (restore && _alDrawerOpener is { } o)
        {
            Dispatcher.BeginInvoke(() => { AlFocus(o.IsVisible && o.IsEnabled ? o : _alAdd); Log.Info($"v1.82 Add local game: focus back on {PadNavigator.DescribeFocus(this)}"); }, DispatcherPriority.Loaded);
            Cue(UiCue.Back, "add local drawer");
        }
        AlFoot();
    }

    private static string AlFileLine(ExeCandidate c, bool reason) =>
        string.Join(" · ", new[] { c.File.Where, LocalImport.SizeText(c.File.Size), reason ? c.Reason : null }.Where(x => !string.IsNullOrEmpty(x)));

    private void AlOpenLaunchDrawer(string how, string? keepFocusKey = null)
    {
        if (_alReview is not { } r || r.Scan.Candidates.Count == 0) return;
        AlClearDrawerRows();
        bool anyVisible = r.Scan.Visible.Any();
        bool showHidden = _alShowHidden || !anyVisible || r.Launch?.Kind == ExeKind.Support;
        Button? focus = null;
        foreach (var c in r.Scan.Visible.Concat(showHidden ? r.Scan.Hidden : []))
        {
            var cand = c;
            bool rec = ReferenceEquals(c, r.Scan.Recommended) || c.FullPath == r.Scan.Recommended?.FullPath;
            string? badge = rec ? "Recommended" : c.Badge;
            var b = AlDrawerRow(c.FullPath, c.FileName, AlFileLine(c, rec), badge, r.Launch?.FullPath == c.FullPath, c.Kind == ExeKind.Support, rec, () =>
            {
                r.Launch = cand; r.LaunchManual = !rec;
                if (r.SettingsApp?.FullPath == cand.FullPath) r.SettingsApp = null; // one file is never both
                Log.Info($"v1.82 Add local game: launch file {cand.File.RelativeDir}\\{cand.FileName} ({(rec ? "recommended" : cand.Kind == ExeKind.Support ? $"manual override of a hidden {cand.HiddenReason}" : "manual")})");
                AlCloseDrawer("picked");
                AlFillReview();
            });
            if (r.Launch?.FullPath == c.FullPath || keepFocusKey == c.FullPath) focus ??= b;
        }
        int hidden = r.Scan.Hidden.Count();
        Button? toggle = null;
        if (hidden > 0 && anyVisible && r.Launch?.Kind != ExeKind.Support)
            toggle = AlDrawerRow("toggle", showHidden ? $"Hide {hidden} hidden file{(hidden == 1 ? "" : "s")}" : $"Show {hidden} hidden file{(hidden == 1 ? "" : "s")}",
                string.Join(", ", r.Scan.Hidden.Select(h => h.HiddenReason!.ToLowerInvariant() + "s").Distinct()).Replace("crash reporters", "crash reporters") is { Length: > 0 } why ? char.ToUpper(why[0]) + why[1..] : null,
                null, false, false, false, () => { _alShowHidden = !_alShowHidden; Log.Info($"v1.82 Add local game: hidden files {(_alShowHidden ? "shown" : "hidden")}"); AlOpenLaunchDrawer("toggle", "toggle"); });
        if (toggle is not null) toggle.Background = Brushes.Transparent;
        if (keepFocusKey == "toggle") focus = toggle;
        AlShowDrawer("launch", "Launch file", "The file that starts the game when you press Play.", _alRowLaunch!, search: false);
        AlFocusDrawer(focus ?? _alDrawerBtns.FirstOrDefault());
        Log.Info($"v1.82 Add local game: launch drawer ({how}): [{string.Join(" | ", _alDrawerBtns.Select(b => AutomationProperties.GetName(b)))}]");
    }

    private void AlOpenSettingsDrawer(string how)
    {
        if (_alReview is not { } r) return;
        AlClearDrawerRows();
        var none = AlDrawerRow("none", "None", "No separate settings app", null, r.SettingsApp is null, false, false, () => { r.SettingsApp = null; Log.Info("v1.82 Add local game: settings app None"); AlCloseDrawer("picked"); AlFillReview(); });
        Button? focus = r.SettingsApp is null ? none : null;
        foreach (var c in LocalImport.SettingsOrder(r.Scan.Candidates))
        {
            if (c.FullPath == r.Launch?.FullPath) continue; // the launch file is never its own settings app
            var cand = c;
            var b = AlDrawerRow(c.FullPath, c.FileName, AlFileLine(c, false), c.Kind == ExeKind.Settings ? "Settings" : null, r.SettingsApp?.FullPath == c.FullPath, false, false, () =>
            {
                r.SettingsApp = cand; Log.Info($"v1.82 Add local game: settings app {cand.File.RelativeDir}\\{cand.FileName}"); AlCloseDrawer("picked"); AlFillReview();
            });
            if (r.SettingsApp?.FullPath == c.FullPath) focus = b;
        }
        AlShowDrawer("settings", "Settings app", "A separate program for the game's options. It gets its own Settings button on Details; Play keeps the launch file.", _alRowSettings!, search: false);
        AlFocusDrawer(focus ?? none);
    }

    private void AlOpenCollectionDrawer(string how)
    {
        if (_alReview is not { } r || r.ToWant) return;
        AlClearDrawerRows();
        Button? focus = null;
        foreach (var (text, id) in AlCollections())
        {
            var cid = id;
            int count = cid is Guid g ? _vm.Collections.Get(g)?.Entries.Count ?? 0 : 0;
            var b = AlDrawerRow(cid?.ToString() ?? "none", text, cid is null ? "Add it without a collection" : CollectionMosaic.CountText(count), null, r.Collection == cid, false, false, () =>
            {
                r.Collection = cid; Log.Info($"v1.82 Add local game: collection {text}"); AlCloseDrawer("picked"); AlFillReview();
            });
            if (r.Collection == cid) focus = b;
        }
        AlShowDrawer("collection", "Collection", "Optional. Your own collections only; nothing is created.", _alRowCol!, search: false);
        AlFocusDrawer(focus);
    }

    private void AlOpenMatchDrawer(string how)
    {
        if (_alReview is not { } r || _alSaving) return;
        _alDrawerSearch!.Text = r.Query ?? r.Title;
        AlRenderMatchRows(r);
        AlShowDrawer("match", "Change match", "Pick the visual novel on VNDB, or add it without a match. The launch file and destination stay.", _alChange!, search: true);
        AlFocusDrawer(_alDrawerBtns.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "selected") ?? _alDrawerBtns.FirstOrDefault());
        if (r.Results.Count == 0 && r.MatchState != "searching") AlRunMatchSearch("opened");
    }

    private void AlRenderMatchRows(AlReview r)
    {
        AlClearDrawerRows();
        if (r.MatchState == "searching") { var b = AlDrawerRow("busy", "Searching VNDB…", r.Query, null, false, true, false, () => { }); b.IsEnabled = true; }
        foreach (var vn in r.Results.Take(25))
        {
            var v = vn;
            string line = string.Join(" · ", new[] { v.AltTitle is { Length: > 0 } a && a != v.Title ? a : null, v.Released?.Length >= 4 ? v.Released[..4] : null, v.Developers.FirstOrDefault(), v.Id }.Where(x => !string.IsNullOrEmpty(x)));
            AlDrawerRow(v.Id, v.Title, line, null, r.Match?.Id == v.Id, false, false, () =>
            {
                Log.Info($"v1.82 Add local game: match changed to {v.Id} '{v.Title}' (launch {r.Launch?.FileName}, {(r.ToWant ? "Want to read" : "Library")} kept)");
                AlCloseDrawer("picked");
                r.Lookup = AlSetMatchAsync(r, v, "chosen");
            });
        }
        if (r.MatchState == "offline") AlDrawerRow("offline", "VNDB couldn't be reached", "Try again with the search above, or add without a match.", null, false, true, false, () => AlRunMatchSearch("retry"));
        else if (r.Results.Count == 0 && r.MatchState != "searching") AlDrawerRow("noresult", "No results", "Edit the search above (A on it opens the keyboard).", null, false, true, false, () => AlFocusDrawer(null, search: true));
        AlDrawerRow("nomatch", "No match", "Add it without a VNDB link (your title, no cover)", null, r.Match is null && r.MatchState is "cleared" or "none" or "offline", false, false, () =>
        {
            r.Gen++; r.Match = null; r.MatchState = "cleared"; _alCover!.Source = null;
            if (!r.TitleEdited) r.Title = LocalImport.TitleFor(r.Folder, r.Scan.Recommended) ?? r.Title;
            Log.Info("v1.82 Add local game: no match chosen");
            AlCloseDrawer("picked"); AlFillReview();
        });
    }

    private void AlRunMatchSearch(string how)
    {
        if (_alReview is not { } r) return;
        var q = _alDrawerSearch!.Text.Trim();
        if (q.Length == 0) return;
        var keep = r.Match; var keepState = r.MatchState;
        r.Query = q;
        r.MatchState = "searching";
        AlRenderMatchRows(r);
        Log.Info($"v1.82 Add local game: Change match search '{q}' ({how})");
        int gen = ++r.Gen;
        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await S.Vndb.SearchVnsAsync(q, cts.Token);
        }).ContinueWith(t =>
        {
            if (gen != r.Gen || !ReferenceEquals(_alReview, r)) return;
            if (t.IsFaulted || t.IsCanceled) { r.MatchState = "offline"; r.Results = new(); Log.Info($"v1.82 Add local game: search failed ({t.Exception?.GetBaseException().Message})"); }
            else { r.Results = t.Result.ToList(); r.MatchState = keep is null ? (keepState == "cleared" ? "cleared" : "none") : "matched"; r.Match = keep; }
            if (_alDrawerKind == "match")
            {
                bool inSearch = _alDrawerSearch.IsKeyboardFocused;
                AlRenderMatchRows(r);
                if (!inSearch) AlFocusDrawer(_alDrawerBtns.FirstOrDefault());
                AlDrawerFoot();
            }
            AlFillReview();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void AlFocusDrawer(Button? b, bool search = false)
    {
        if (search && _alDrawerSearchCell!.Visibility == Visibility.Visible) { PadNavigator.SetFocus(_alDrawerSearch!); _alDrawerSearch!.CaretIndex = _alDrawerSearch.Text.Length; AlDrawerFoot(); return; }
        b ??= _alDrawerBtns.FirstOrDefault();
        if (b is null) return;
        if (!b.IsVisible) _alDrawer!.UpdateLayout();
        PadNavigator.SetFocus(b);
        if (!ReferenceEquals(PadNavigator.FocusOf(this), b)) Dispatcher.BeginInvoke(() => { if (AlDrawerOpen && b.IsVisible) { PadNavigator.SetFocus(b); AlDrawerFoot(); } }, DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(() => { if (b.IsVisible) b.BringIntoView(new Rect(-8, -12, b.ActualWidth + 16, b.ActualHeight + 24)); }, DispatcherPriority.Loaded);
        AlDrawerFoot();
    }

    // ===================================================================================================================== save

    /// <summary>Add (A or a click): saved once, whatever repeats; a failure keeps the review open with its fields.</summary>
    private async Task AlSaveAsync(string how)
    {
        if (_alReview is not { } r || _alSaving || !_alOpen) { if (_alSaving) Log.Info($"v1.82 Add local game: {how} ignored (already saving)"); return; }
        var (ok, _, label) = AlReadiness(r);
        if (!ok) { Cue(UiCue.Back, "add local not ready"); Log.Info($"v1.82 Add local game: {how} ignored (not ready: {_alNote?.Text})"); return; }
        _alSaving = true;
        AlFillReview();
        try
        {
            if (r.MatchState == "searching" && r.Lookup is { } look)
            {
                Log.Info("v1.82 Add local game: Add waits for the VNDB lookup (at most 6 s)");
                await Task.WhenAny(look, Task.Delay(6000));
                if (!ReferenceEquals(_alReview, r) || !_alOpen) return;
            }
            var exe = LocalImport.NormalizePath(r.Launch!.FullPath)!;
            // the same launch file already in Library: never a second card
            if (_alVmByExe(exe) is { } same)
            {
                Log.Info($"v1.82 Add local game: {r.Launch.FullPath} is already '{same}' ({same.Id}); nothing added ({how})");
                CloseAddLocal("already in Library", restore: false);
                AlReturnToLibrary(same, "Already in Library");
                return;
            }
            var wantSame = Wishlist.Items().FirstOrDefault(w => w.Local is { } l && LocalImport.NormalizePath(l.ExePath) == exe);
            if (r.ToWant)
            {
                if (wantSame is not null) { CloseAddLocal("already in Want to read", restore: false); AlReturnToWant(wantSame.VnId, "Already in Want to read", wantSame.Title); return; }
                AlSaveWant(r);
                return;
            }
            AlSaveLibrary(r, wantSame, how);
        }
        catch (Exception ex)
        {
            Log.Error("v1.82 Add local game: save failed", ex);
            _alSaving = false;
            AlFillReview();
            AlNote($"Couldn't add it: {ex.Message} Nothing was changed; try again.");
            ShowTvToast("Couldn't add the game", ok: false, sub: ex.Message);
            return;
        }
        finally { if (_alOpen && ReferenceEquals(_alReview, r)) { _alSaving = false; AlFillReview(); } else _alSaving = false; }
    }

    private EntryViewModel? _alVmByExe(string normalizedExe) =>
        _vm.Entries.FirstOrDefault(x => x.Model.Source == EntrySource.Local && LocalImport.NormalizePath(x.Model.ExePath) == normalizedExe);

    private LocalImportLink AlLink(AlReview r) => new(r.Launch!.FullPath, Path.GetDirectoryName(r.Launch.FullPath), r.SettingsApp?.FullPath, r.Folder);

    private sealed record LocalImportLink(string Exe, string? WorkDir, string? Settings, string Folder);

    private void AlSaveLibrary(AlReview r, WantToReadItem? wantSame, string how)
    {
        var link = AlLink(r);
        EntryViewModel vm;
        bool attached = false, added = false;
        string? vnId = r.Match?.Id is { } mid ? WantToRead.NormalizeId(mid) : null;
        if (wantSame is not null)
        {
            // the Want to read title with this installation: into Library with its launch file (one logical game)
            var promoted = AddWantItemToLibrary(wantSame with { Local = new WantLocalInstall(link.Exe, link.WorkDir, link.Settings, link.Folder, wantSame.Local?.AddedUtc ?? DateTime.UtcNow) }, "Add local game (same installation)");
            vm = promoted ?? throw new IOException("The Want to read title couldn't be added to Library.");
            attached = true;
        }
        else
        {
            var entry = new LibraryEntry
            {
                Source = EntrySource.Local, Edition = "Standalone", Title = r.Title.Length > 0 ? r.Title : Path.GetFileName(r.Folder.TrimEnd('\\')),
                ExePath = link.Exe, WorkingDirectory = link.WorkDir, SettingsExePath = link.Settings, RemapperEnabled = true, AddedUtc = DateTime.UtcNow,
            };
            entry.ImportedTitle = entry.Title;
            if (r.Match is { } m)
            {
                var res = new VndbLinkResult(m.Id, null, VndbMatcher.BuildDetails(m, null, coverFile: null, DateTime.UtcNow), r.CoverTemp is { } ct && File.Exists(ct) ? ct : null,
                    ApplyTitle: !r.TitleEdited, ApplyCover: false, VndbMatcher.BuildExtras(m, DateTime.UtcNow));
                VndbLink.Apply(entry, entry.Clone(), res, S.Store);
                r.CoverTemp = null; // moved into the art folder by Apply
                if (r.TitleEdited) entry.Title = r.Title;
            }
            if (CatalogCardFor(entry) is { } card) // the work is already a card without a copy: the copy goes there (same card, status and collections)
            {
                var before = card.Model.Clone();
                AttachCopy(card, entry, "Add local game");
                card.Model.SettingsExePath = link.Settings;
                if (!SaveLibrary()) { card.Update(before); throw new IOException("The library couldn't be saved."); }
                vm = card; attached = true;
            }
            else
            {
                vm = new EntryViewModel(entry);
                _vm.Entries.Add(vm);
                if (!SaveLibrary()) { _vm.Entries.Remove(vm); throw new IOException("The library couldn't be saved."); }
                added = true;
            }
            if (vnId is not null && Wishlist.Get(vnId) is { } w && !w.LinkedEntries.Contains(vm.Id)) Wishlist.Link(vnId, vm.Id); // a metadata-only Want to read title now shows In Library
            if (added) _ = ClassifyDemosAsync("Add local game", [vm]);
        }
        if (r.Collection is Guid cid && _vm.Collections.Get(cid) is { } col)
        {
            if (_vm.Collections.Add(cid, vm.Id)) SaveCollections();
            Log.Info($"v1.82 Add local game: '{vm.Title}' in collection '{col.Name}'");
        }
        if (vm.Model.VndbId is not null) NoteManualVndb(vm, vm.Model.VndbId); // a chosen match is never replaced by automatic linking
        Log.Info($"v1.82 Add local game: '{vm.Title}' ({vm.Id}) {(added ? "added to" : "linked in")} Library ({how}): exe {link.Exe} (cwd {vm.Model.EffectiveWorkingDirectory}), settings {link.Settings ?? "none"}, VNDB {vm.Model.VndbId ?? "none"}, collection {(r.Collection is null ? "none" : _vm.Collections.Get(r.Collection.Value)?.Name)}{(attached ? " (existing card)" : "")}");
        Cue(UiCue.Confirm, "add local saved");
        CloseAddLocal("saved to Library", restore: false);
        RefreshTvLists("Add local game");
        AlReturnToLibrary(vm, "Added to Library");
    }

    private void AlSaveWant(AlReview r)
    {
        var m = r.Match!;
        var id = WantToRead.NormalizeId(m.Id)!;
        var link = AlLink(r);
        var local = new WantLocalInstall(link.Exe, link.WorkDir, link.Settings, link.Folder, DateTime.UtcNow);
        var existing = Wishlist.Get(id);
        if (existing is not null)
        {
            // a metadata-only saved title: the installation is attached to it (its own details, art and links stay)
            Wishlist.Save(existing with { Local = local });
            Log.Info($"v1.82 Add local game: installation attached to the saved title {id} '{existing.Title}'");
        }
        else
        {
            var item = new WantToReadItem
            {
                VnId = id, Title = r.TitleEdited ? r.Title : m.Title, AltTitle = m.AltTitle, Released = m.Released, Description = string.IsNullOrEmpty(m.Description) ? null : VNLibrary.Core.Vndb.VndbText.Clean(m.Description),
                Languages = m.Languages.ToList(), LengthCategory = m.LengthCategory, LengthMinutes = m.LengthVotes > 0 ? m.LengthMinutes : null, Rating = m.Rating, VoteCount = m.VoteCount,
                Developers = m.Developers.ToList(), ImageUrl = m.Image?.Url, ImageSexual = m.Image?.Sexual ?? 0, ImageViolence = m.Image?.Violence ?? 0, Screenshots = m.Screenshots.ToList(),
                Reason = "Installed on this PC", AddedUtc = DateTime.UtcNow, Local = local,
            };
            Wishlist.Save(item);
            _ = Wishlist.FetchAfterSaveAsync(id); // synopsis, releases, cover and media, as after any save
        }
        CleanAlCover();
        Log.Info($"v1.82 Add local game: '{r.Title}' saved to Want to read as {id}: exe {link.Exe}, settings {link.Settings ?? "none"}, folder {link.Folder}");
        Cue(UiCue.Confirm, "add local saved");
        CloseAddLocal("saved to Want to read", restore: false);
        AlReturnToWant(id, "Added to Want to read", existing?.Title ?? r.Title);
    }

    /// <summary>Library, the saved game focused (filters and search cleared if they would hide it).</summary>
    private void AlReturnToLibrary(EntryViewModel vm, string toast)
    {
        _vm.Selected = vm;
        if (CurrentTvTab != TvTab.Library || TvCollectionsOpen) GoTvTab(TvTab.Library, "Add local game");
        RefreshTvLists("Add local game");
        if (!_tvLibrary.Contains(vm))
        {
            if (_vm.ActiveCollectionId is not null) _vm.ActiveCollectionId = null;
            _vm.SearchText = "";
            _vm.Filter = LibraryFilter.None;
            RefreshTvLists("Add local game: filters cleared to show the new game");
            Log.Info($"v1.82 Add local game: search, filters and collection cleared so '{vm.Title}' shows");
        }
        ShowTvToast(toast, ok: true, sub: vm.Title);
        Dispatcher.BeginInvoke(() =>
        {
            bool done = FocusWall(vm, "added") || FocusTvGame(vm, "cover");
            Log.Info($"v1.82 Add local game: back in Library on '{vm.Title}' ({(done ? "focused" : "not focused")}): focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void AlReturnToWant(string vnId, string toast, string title)
    {
        if (CurrentTvTab != TvTab.Want) GoTvTab(TvTab.Want, "Add local game");
        if (WantFiltering) TvWantSearchBox.Text = "";
        ReloadWant(vnId, keepScroll: false);
        ShowTvToast(toast, ok: true, sub: title);
        Dispatcher.BeginInvoke(() =>
        {
            var card = _wantCards.FirstOrDefault(c => c.VnId == WantToRead.NormalizeId(vnId));
            bool done = card is not null && (FocusWall(card, "added") || FocusWantCardSafe(card));
            Log.Info($"v1.82 Add local game: back in Want to read on {vnId} ({(done ? "focused" : "not focused")}): focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private bool FocusWantCardSafe(WantCard c) { try { FocusWantCard(c); return true; } catch (InvalidOperationException) { return false; } }

    // ===================================================================================================================== Details: Settings

    private Button? _alDetSettings;
    private EntryViewModel? _alDetSettingsFor;

    /// <summary>Library Details: Settings (the saved settings app) beside Play, for an edition that has one.</summary>
    private void AlSyncDetailsSettings(EntryViewModel? vm)
    {
        bool on = vm is { Model: { Source: EntrySource.Local, SettingsExePath: { Length: > 0 } } } && !GamesActive;
        if (_alDetSettings is null)
        {
            if (!on) return;
            var ic = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 22, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            _alDetSettings = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "dalsettings", Height = 64, FontSize = 23, Padding = new Thickness(24, 0, 24, 0), Margin = new Thickness(0, 0, 16, 14),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { ic, new TextBlock { Text = "Settings", VerticalAlignment = VerticalAlignment.Center } } } };
            AutomationProperties.SetName(_alDetSettings, "Settings (the game's settings app)");
            AutomationProperties.SetHelpText(_alDetSettings, "Open the game's settings app");
            _alDetSettings.Click += (_, _) => { if ((_alDetSettingsFor ?? TvDetails.DataContext as EntryViewModel) is { } v) AlRunSettings(v, "Details Settings"); };
        }
        if (on && !TvDetailsActions.Children.Contains(_alDetSettings))
        {
            int at = TvDetailsActions.Children.IndexOf(TvDetailsPlay);
            TvDetailsActions.Children.Insert(at < 0 ? 0 : at + 1, _alDetSettings);
        }
        _alDetSettings.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _alDetSettingsFor = on ? vm : null;
    }

    /// <summary>Starts the saved settings app (an explicit action only), in its own folder. Play is never affected.</summary>
    private void AlRunSettings(EntryViewModel vm, string how)
    {
        var exe = vm.Model.SettingsExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) { ShowTvToast("The settings app wasn't found", ok: false, sub: exe); Log.Warn($"v1.82 Settings app for '{vm}' missing: {exe}"); return; }
        var dir = Path.GetDirectoryName(exe)!;
        Log.Info($"v1.82 Settings app for '{vm}' ({how}): \"{exe}\" (cwd {dir})");
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_NO_LAUNCH") == "1") { Log.Info("Debug: settings app not started (VNLIBRARY_DEBUG_NO_LAUNCH)"); ShowTvToast("Settings app", ok: true, sub: "(test run: not started)"); return; }
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true };
            System.Diagnostics.Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"v1.82 Settings app for '{vm}' not started: {ex.Message}");
            ShowTvToast("Couldn't open the settings app", ok: false, sub: ex.Message);
        }
    }

    // ===================================================================================================================== input

    private void AlFoot()
    {
        if (!_alOpen) return;
        AlGlyphs();
        if (AlDrawerOpen) { AlDrawerFoot(); return; }
        var foot = _alStep == 2 ? _alFoot2! : _alFoot1!;
        foot.Children.Clear();
        foreach (var (p, k, t, run) in AlHintList()) foot.Children.Add(AlHint(p, k, t, run, 24));
        QueueTvHints();
    }

    private List<(string Pad, string Key, string Text, Action Run)> AlHintList()
    {
        var h = new List<(string, string, string, Action)>();
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (_alStep == 1)
        {
            var row = AlFocusedRow();
            bool inPlaces = f is not null && _alPlacesPanel!.IsAncestorOf(f);
            if (row is not null || inPlaces) h.Add(("A", "Enter", "Open", () => AlPad(NavCommand.Accept)));
            h.Add(("B", "Esc", _alPath is null ? "Cancel" : "Up a level", () => AlPad(NavCommand.Back)));
            if ((row is { Drive: false }) || (_alPath is not null && _alRows.Count == 0)) h.Add(("X", "Space", row is null ? "Use this folder" : "Use this folder", () => AlPad(NavCommand.Menu)));
            if (inPlaces) h.Add(("▶", "→", "Folders", () => AlPad(NavCommand.Right)));
            else if (_alPlaceBtns.Count > 0) h.Add(("◀", "←", "Places", () => AlPad(NavCommand.Left)));
        }
        else
        {
            string a = f?.Tag as string switch
            {
                "aladd" => _alAddText?.Text ?? "Add", "alchange" => "Change match", "aledit" => "Edit title",
                "allaunch" => "Choose file", "alsettings" => "Choose app", "aldest" => "Change", "alcol" => "Choose",
                _ => "Select",
            };
            h.Add(("A", "Enter", a, () => AlPad(NavCommand.Accept)));
            h.Add(("B", "Esc", "Back to folders", () => AlPad(NavCommand.Back)));
            if (f?.Tag as string is "allaunch" or "aldest" or "alcol") h.Add(("◀▶", "← →", "Change value", () => { }));
            h.Add(("Y", "F2", "Change match", () => AlPad(NavCommand.Details)));
        }
        return h;
    }

    /// <summary>A clickable footer hint (V8Hint's look), its glyph outline in the page's text colour (Light: navy, Dark: near white).</summary>
    private FrameworkElement AlHint(string pad, string key, string text, Action run, double size)
    {
        var h = V8Hint(pad, key, text, run, size);
        if (LightChosen && _tvPadPrompts && h is Border { Child: StackPanel sp } && sp.Children.Count > 0)
        {
            sp.Children.RemoveAt(0);
            sp.Children.Insert(0, V8Glyph(pad, key, 1, V80Fz(Hex(TvAppearance.Day.Secondary))));
        }
        return h;
    }

    private void AlDrawerFoot()
    {
        _alDrawerFoot!.Children.Clear();
        AlSearchCaret();
        foreach (var (p, k, t, run) in AlDrawerHints()) _alDrawerFoot.Children.Add(AlHint(p, k, t, run, 22));
        QueueTvHints();
    }

    /// <summary>v1.82.1 what the drawer's keys do now, for the input in use and the focused control. Change match's search field: with
    /// the controller A opens the keyboard; with a keyboard Enter searches and F2 opens the on-screen keyboard. On a result: A / Enter
    /// chooses it; Y / F2 edits the search with the on-screen keyboard.</summary>
    private List<(string Pad, string Key, string Text, Action Run)> AlDrawerHints()
    {
        var h = new List<(string, string, string, Action)>();
        var f = PadNavigator.FocusOf(this);
        bool search = ReferenceEquals(f, _alDrawerSearch);
        bool match = _alDrawerKind == "match";
        bool pad = _tvPadPrompts;
        if (search && match)
        {
            if (pad) h.Add(("A", "", "Keyboard", () => AlPad(NavCommand.Accept)));
            else { h.Add(("", "Enter", "Search", () => AlRunMatchSearch("footer"))); h.Add(("", "F2", "Keyboard", () => AlPad(NavCommand.Details))); }
        }
        else
        {
            h.Add(("A", "Enter", f is Button { DataContext: "toggle" } ? "Show / hide" : "Choose", () => AlPad(NavCommand.Accept)));
            if (match) h.Add(("Y", "F2", "Edit search", () => AlPad(NavCommand.Details)));
        }
        h.Add(("B", "Esc", "Close", () => AlPad(NavCommand.Back)));
        return h;
    }

    /// <summary>The controller while Add local game is open (the keyboard and sheets go first). Nothing behind it takes focus.</summary>
    private bool AlPad(NavCommand cmd)
    {
        // an A (or a held repeat) that arrives just after Add closed the flow must not act on the Library under it (it launched the
        // new game in testing): swallowed for a moment
        if (!_alOpen && cmd == NavCommand.Accept && Environment.TickCount64 - _alClosedAt < AlSwallowMs) { Log.Info("v1.82 Add local game: A right after the flow closed ignored"); return true; }
        if (!_alOpen || OskOpen || TvSheetOpen) return false;
        if (cmd is NavCommand.ViewTap or NavCommand.AnyPress or NavCommand.ViewHold) return true;
        var c = cmd.Plain();
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (AlDrawerOpen) { if (_alSearchTyping) { _alSearchTyping = false; AlSearchCaret(); } AlDrawerPad(c, f); return true; }
        if (_alStep == 1) AlPad1(c, f); else AlPad2(c, f);
        AlFoot();
        return true;
    }

    private void AlPad1(NavCommand cmd, FrameworkElement? f)
    {
        bool inPlaces = f is not null && _alPlacesPanel!.IsAncestorOf(f);
        var row = AlFocusedRow();
        if (row is null && !inPlaces && cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Accept)
        {
            if (_alRows.Count > 0) AlFocusList(); else if (_alPlaceBtns.FirstOrDefault() is { } pb) PadNavigator.SetFocus(pb);
            if (cmd != NavCommand.Accept) return;
            row = AlFocusedRow();
        }
        switch (cmd)
        {
            case NavCommand.Back:
                if (_alScanning is not null) { _alScanCts?.Cancel(); _alScanning = null; AlSummary(AlFocusedRow()); Log.Info("v1.82 Add local game: scan cancelled (B)"); Cue(UiCue.Back, "scan cancelled"); return; }
                AlUp("B"); return;
            case NavCommand.Menu: AlUseFocused("X"); return;
            case NavCommand.Window: return;
            case NavCommand.Details: return;
            case NavCommand.PrevTab or NavCommand.NextTab: return;
        }
        if (inPlaces)
        {
            int i = _alPlaceBtns.IndexOf((Button)f!);
            switch (cmd)
            {
                case NavCommand.Up when i > 0: PadNavigator.SetFocus(_alPlaceBtns[i - 1]); Cue(UiCue.Navigate, "places"); break;
                case NavCommand.Down when i < _alPlaceBtns.Count - 1: PadNavigator.SetFocus(_alPlaceBtns[i + 1]); Cue(UiCue.Navigate, "places"); break;
                case NavCommand.Right: AlFocusList(); break;
                case NavCommand.Accept: AlNavigate((string)_alPlaceBtns[i].DataContext, null, "place"); Log.Info($"v1.82 Add local game: place {AutomationProperties.GetName(_alPlaceBtns[i])} (A)"); break;
            }
            return;
        }
        if (row is null) return;
        int k = _alRows.IndexOf(row);
        switch (cmd)
        {
            case NavCommand.Up when k > 0: AlFocusRow(_alRows[k - 1]); break;
            case NavCommand.Down when k < _alRows.Count - 1: AlFocusRow(_alRows[k + 1]); break;
            case NavCommand.Left:
                var cur = _alPlaceBtns.FirstOrDefault(b => AutomationProperties.GetItemStatus(b) == "current") ?? _alPlaceBtns.FirstOrDefault();
                if (cur is not null) { PadNavigator.SetFocus(cur); Cue(UiCue.Navigate, "places"); }
                break;
            case NavCommand.Accept: AlOpenRow(row, "A"); break;
        }
    }

    private void AlFocusRow(AlRow r)
    {
        PadNavigator.SetFocus(r.Btn);
        Dispatcher.BeginInvoke(() => { if (r.Btn.IsVisible) r.Btn.BringIntoView(new Rect(-8, -14, r.Btn.ActualWidth + 16, r.Btn.ActualHeight + 28)); }, DispatcherPriority.Loaded);
        Cue(UiCue.Navigate, "folders");
    }

    private List<FrameworkElement> AlReviewRows() =>
        new FrameworkElement?[] { _alRowLaunch, _alRowSettings, _alRowDest, _alRowCol }.Where(x => x is { Visibility: Visibility.Visible, IsEnabled: true }).Cast<FrameworkElement>().ToList();

    private List<Button> AlReviewButtons() => new[] { _alAdd!, _alChange!, _alEdit! }.Where(b => b.IsEnabled && b.Visibility == Visibility.Visible).ToList();

    private void AlPad2(NavCommand cmd, FrameworkElement? f)
    {
        var rows = AlReviewRows();
        var btns = AlReviewButtons();
        int ri = f is null ? -1 : rows.IndexOf(f);
        int bi = f is Button fb ? btns.IndexOf(fb) : -1;
        if (ri < 0 && bi < 0 && cmd is NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.Accept) { AlFocus(btns.FirstOrDefault() ?? (FrameworkElement?)rows.FirstOrDefault()); return; }
        switch (cmd)
        {
            case NavCommand.Back:
                Cue(UiCue.Back, "back to folders");
                var folder = _alReview?.Folder;
                CleanAlCover();
                _alReview = null; _alSaving = false;
                ShowAlStep(1);
                Log.Info($"v1.82 Add local game: back to folders ({folder})");
                // the same folder list and position, the chosen folder focused
                var row = _alRows.FirstOrDefault(r => string.Equals(r.Path, folder, StringComparison.OrdinalIgnoreCase));
                if (row is not null) { PadNavigator.SetFocus(row.Btn); AlSummary(row); }
                else if (folder is not null && string.Equals(folder, _alPath, StringComparison.OrdinalIgnoreCase)) { AlFocusList(); AlSummary(null); }
                else AlFocusList();
                return;
            case NavCommand.Details: AlOpenMatchDrawer("Y"); return;
            case NavCommand.Menu or NavCommand.Window or NavCommand.PrevTab or NavCommand.NextTab: return;
        }
        if (ri >= 0)
        {
            var b = (Button)rows[ri];
            switch (cmd)
            {
                case NavCommand.Up when ri > 0: PadNavigator.SetFocus(rows[ri - 1]); Cue(UiCue.Navigate, "review"); break;
                case NavCommand.Down: PadNavigator.SetFocus(ri < rows.Count - 1 ? rows[ri + 1] : btns.FirstOrDefault() ?? rows[ri]); Cue(UiCue.Navigate, "review"); break;
                case NavCommand.Left or NavCommand.Right when b.Tag as string is "allaunch" or "aldest" or "alcol": AlStepRow(b, cmd == NavCommand.Right ? 1 : -1, cmd.ToString()); break;
                case NavCommand.Accept: b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)); break;
            }
            return;
        }
        if (bi >= 0)
        {
            switch (cmd)
            {
                case NavCommand.Left when bi > 0: PadNavigator.SetFocus(btns[bi - 1]); Cue(UiCue.Navigate, "review"); break;
                case NavCommand.Right when bi < btns.Count - 1: PadNavigator.SetFocus(btns[bi + 1]); Cue(UiCue.Navigate, "review"); break;
                case NavCommand.Up when rows.Count > 0: PadNavigator.SetFocus(rows[^1]); Cue(UiCue.Navigate, "review"); break;
                case NavCommand.Accept: btns[bi].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btns[bi])); break;
            }
        }
    }

    private void AlDrawerPad(NavCommand cmd, FrameworkElement? f)
    {
        // v1.82.1 the press that closed the on-screen keyboard (or its held repeat) never chooses a result under it
        if (cmd == NavCommand.Accept && Environment.TickCount64 - _alOskClosedAt < 400) { Log.Info("v1.82 Add local game: A right after the keyboard closed ignored"); return; }
        var rows = _alDrawerBtns.Where(b => b.IsVisible && b.IsEnabled).ToList();
        bool search = ReferenceEquals(f, _alDrawerSearch);
        int i = f is Button fb ? rows.IndexOf(fb) : -1;
        switch (cmd)
        {
            case NavCommand.Back: AlCloseDrawer("B"); return;
            case NavCommand.Details when _alDrawerKind == "match": AlFocusDrawer(null, search: true); OpenAlSearchOsk("Y"); return;
            case NavCommand.Up when search: return;
            case NavCommand.Up when i == 0 && _alDrawerSearchCell!.Visibility == Visibility.Visible: AlFocusDrawer(null, search: true); return;
            case NavCommand.Up when i > 0: AlFocusDrawer(rows[i - 1]); Cue(UiCue.Navigate, "drawer"); return;
            case NavCommand.Down when search: AlFocusDrawer(rows.FirstOrDefault()); return;
            case NavCommand.Down when i >= 0 && i < rows.Count - 1: AlFocusDrawer(rows[i + 1]); Cue(UiCue.Navigate, "drawer"); return;
            case NavCommand.Accept when search: OpenAlSearchOsk("A"); return;
            case NavCommand.Accept when i >= 0: rows[i].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, rows[i])); return;
            case NavCommand.Up or NavCommand.Down or NavCommand.Accept when i < 0 && !search: AlFocusDrawer(rows.FirstOrDefault()); return;
        }
    }

    private void OpenAlSearchOsk(string how)
    {
        if (_alDrawerKind != "match" || OskOpen) return;
        _oskTitle = "Search VNDB";
        // v1.82.1 Done / Enter / ≡ keeps the edited query, closes the keyboard and searches once; B / Esc keeps the old query. Focus goes
        // back to the field (the opener) and the results follow; the key that closed the keyboard never reaches a result behind it
        _oskDone = (keep, text) =>
        {
            _alSearchTyping = !_tvPadPrompts; // the controller closed it: the field is highlighted (no caret); a keyboard Enter: editing
            AlFocusDrawer(null, search: true);
            _alOskClosedAt = Environment.TickCount64;
            if (keep && text.Trim().Length > 0) AlRunMatchSearch($"keyboard ({how})");
            AlDrawerFoot();
        };
        OpenOsk(_alDrawerSearch!, $"Change match search ({how})");
    }

    private long _alOskClosedAt = -100000;

    private bool AlKey(KeyEventArgs e)
    {
        if (!_alOpen && e.Key is Key.Enter or Key.Space && Environment.TickCount64 - _alClosedAt < AlSwallowMs) { e.Handled = true; Log.Info("v1.82 Add local game: Enter right after the flow closed ignored"); return true; }
        if (!_alOpen || OskOpen || TvSheetOpen) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool inBox = Keyboard.FocusedElement is TextBox;
        if (inBox && ReferenceEquals(Keyboard.FocusedElement, _alDrawerSearch) && AlDrawerOpen) return AlSearchKey(e, key);
        if (key == Key.Tab && AlDrawerOpen) { e.Handled = true; AlTab(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); return true; }
        NavCommand? nav = key switch
        {
            Key.Escape => NavCommand.Back,
            Key.Back when !inBox => NavCommand.Back,
            Key.Up => NavCommand.Up, Key.Down => NavCommand.Down,
            Key.Left or Key.Right when !inBox => key == Key.Left ? NavCommand.Left : NavCommand.Right,
            Key.Enter when inBox => null,
            Key.Enter => NavCommand.Accept,
            Key.Space when !inBox => _alStep == 1 && !AlDrawerOpen ? NavCommand.Menu : NavCommand.Accept,
            Key.F2 => NavCommand.Details,
            _ => null,
        };
        if (nav is not { } n) { if (!inBox && key is Key.Tab or Key.PageUp or Key.PageDown) { e.Handled = true; return true; } return false; }
        e.Handled = true;
        AlPad(n);
        return true;
    }

    /// <summary>v1.82.1 keys in Change match's search field (physical editing). Enter searches (once: a held Enter doesn't repeat it), F2 opens
    /// the on-screen keyboard with the query, Esc closes the drawer, Up / Down leave the field; every other key (letters, Space, Backspace,
    /// Left / Right, Home / End, Ctrl+V, Tab) belongs to the field. Nothing here opens the on-screen keyboard by itself, and no key falls
    /// through to the TV page's handler (1.82: Enter reached it as A and opened the keyboard).</summary>
    private bool AlSearchKey(KeyEventArgs e, Key key)
    {
        switch (key)
        {
            case Key.Enter:
                e.Handled = true;
                if (e.IsRepeat) return true;
                AlSearchTyping("Enter");
                AlRunMatchSearch("Enter");
                return true;
            case Key.F2:
                e.Handled = true;
                if (e.IsRepeat) return true;
                OpenAlSearchOsk("F2");
                return true;
            case Key.Escape: e.Handled = true; AlPad(NavCommand.Back); return true;
            case Key.V when (Keyboard.Modifiers & ModifierKeys.Control) != 0 || _debugCtrl:
                AlSearchTyping("paste");
                // verification runs paste from the test folder's paste.txt, never the owner's clipboard; otherwise the field pastes itself
                if (ClipboardSink.TestFolder(S.Paths.Root) is not null)
                {
                    e.Handled = true;
                    var text = new string((ClipboardSink.GetText(S.Paths.Root) ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
                    if (text.Length > 0) { var box = _alDrawerSearch!; int at = box.SelectionStart; box.SelectedText = text; box.CaretIndex = at + text.Length; }
                    Log.Info($"v1.82 Add local game: pasted {text.Length} character(s) into the search field (test clipboard)");
                }
                return true;
            case Key.Tab: e.Handled = true; AlTab(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); return true;
            case Key.Up: e.Handled = true; return true;
            case Key.Down: e.Handled = true; AlFocusDrawer(_alDrawerBtns.FirstOrDefault(b => b.IsVisible && b.IsEnabled)); return true;
            default:
                if (key is not (Key.Tab or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl)) AlSearchTyping("key");
                return true; // the TextBox gets it (letters arrive as text input)
        }
    }

    /// <summary>v1.82.1 Tab / Shift+Tab in the drawer: the search field (Change match) and the rows, in order, wrapping. Landing on the
    /// field with Tab is keyboard editing (the caret shows; the on-screen keyboard stays closed).</summary>
    private void AlTab(bool back)
    {
        var order = new List<FrameworkElement>();
        if (_alDrawerSearchCell!.Visibility == Visibility.Visible) order.Add(_alDrawerSearch!);
        order.AddRange(_alDrawerBtns.Where(b => b.IsVisible && b.IsEnabled));
        if (order.Count == 0) return;
        int i = PadNavigator.FocusOf(this) is FrameworkElement f ? order.IndexOf(f) : -1;
        var next = order[((i < 0 ? (back ? 0 : -1) : i) + (back ? -1 : 1) + order.Count) % order.Count];
        if (ReferenceEquals(next, _alDrawerSearch)) { _alSearchTyping = true; AlFocusDrawer(null, search: true); }
        else AlFocusDrawer((Button)next);
        Log.Info($"v1.82 Add local game: {(back ? "Shift+Tab" : "Tab")} → {PadNavigator.DescribeFocus(this)}");
    }

    private void AlTvHints(Action<string, string, string, Action> add)
    {
        if (AlDrawerOpen) { foreach (var (p, k, t, r) in AlDrawerHints()) add(p, k, t, r); return; }
        foreach (var (p, k, t, r) in AlHintList()) add(p, k, t, r);
    }

    // ===================================================================================================================== verification

    /// <summary>v1.82 debug verbs (verification only).</summary>
    private bool DebugV182(string verb, string name)
    {
        switch (verb)
        {
            case "algo": // navigate the folder browser to a path (a test folder outside the usual places)
                if (!_alOpen) OpenAddLocal(TvRoot, "debug");
                if (_alStep != 1) AlPad(NavCommand.Back);
                AlNavigate(name.Length == 0 || name == "pc" ? null : name, null, "open");
                Log.Info($"Debug algo ({name}): browser at {_alPath ?? "This PC"}");
                return true;
            case "alstate": Log.Info($"Debug alstate ({name}): {AlDescribe()}"); return true;
            case "alprop": // v1.82.1 proportions of the window (the reference comparison): sizes as % of the window's width / height
            {
                double W = ActualWidth, H = ActualHeight;
                Rect B(FrameworkElement e) { try { return e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); } catch (InvalidOperationException) { return Rect.Empty; } }
                string P(double v, double of) => $"{100 * v / of:0.0}%";
                var sb = new System.Text.StringBuilder($"window {W:0}x{H:0}");
                if (AlDrawerOpen)
                {
                    var pr = B(_alDrawerPanel!);
                    sb.Append($"; drawer width {P(pr.Width, W)}; heading font {P(_alDrawerTitle!.FontSize * TvScale.ScaleY, H)}");
                    var rows = _alDrawerBtns.Where(b => b.IsVisible && b.DataContext as string is not "toggle").Select(B).Where(r => !r.IsEmpty).ToList();
                    sb.Append($"; rows [{string.Join(", ", rows.Select(r => P(r.Height, H)))}]");
                    if (rows.Count > 1) sb.Append($"; gaps [{string.Join(", ", rows.Zip(rows.Skip(1), (a, c) => P(c.Top - a.Bottom, H)))}]");
                    var pills = _alDrawerBtns.Where(b => b.IsVisible).Select(b => (b.Content as Grid)?.Children.OfType<Border>().FirstOrDefault()).Where(x => x is not null).Select(x => B(x!)).ToList();
                    if (pills.Count > 0) sb.Append($"; badge height {P(pills[0].Height, H)}");
                    var lines = _alDrawerBtns.Where(b => b.IsVisible).Select(b => ((b.Content as Grid)?.Children.OfType<StackPanel>().FirstOrDefault()?.Children.Count ?? 0)).ToList();
                    sb.Append($"; text lines per row [{string.Join(",", lines)}]");
                }
                else if (_alStep == 2)
                {
                    var rows = AlReviewRows().Append(_alRowFolder!).Where(x => x.IsVisible).Select(B).OrderBy(r => r.Top).ToList();
                    sb.Append($"; field rows [{string.Join(", ", rows.Select(r => P(r.Height, H)))}]");
                    if (rows.Count > 1) sb.Append($"; gaps [{string.Join(", ", rows.Zip(rows.Skip(1), (a, c) => P(c.Top - a.Bottom, H)))}]");
                    sb.Append($"; buttons {P(B(_alAdd!).Height, H)} high; title font {P(_alTitle!.FontSize * TvScale.ScaleY, H)}");
                }
                Log.Info($"Debug alprop ({name}): {sb}");
                return true;
            }
            case "altile":
                Log.Info($"Debug altile ({name}): selected {WallSelectedData?.GetType().Name}; choose {(_alChoose is null ? "none" : $"{_alChoose.Visibility}/{_alChoose.IsVisible} {_alChoose.ActualWidth:0}x{_alChoose.ActualHeight:0} in actions {_wallActions?.Children.Contains(_alChoose)}")}; actions {_wallActions?.Visibility}/{_wallActions?.IsVisible} parent {(_wallActions?.Parent as FrameworkElement)?.Tag}; play {_wallPlay?.Visibility} details {_wallDetails?.Visibility}; cap {_mtWallCap?.Visibility} margin {_mtWallCap?.Margin}; mtacts {_mtWallActs?.Visibility} kids {_mtWallActs?.Children.Count}");
                return true;
            case "rectn": // the bounds (device pixels) of the visible element with this automation name (mouse checks: posted clicks there)
            {
                FrameworkElement? found = null;
                void Walk(DependencyObject d)
                {
                    if (found is not null) return;
                    if (d is FrameworkElement fe && fe.IsVisible && AutomationProperties.GetName(fe) == name) { found = fe; return; }
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
                }
                Walk(this);
                if (found is null) { Log.Warn($"Debug rect ({name}): not found"); return true; }
                var dpi = VisualTreeHelper.GetDpi(this);
                var r = found.TransformToAncestor(this).TransformBounds(new Rect(0, 0, found.ActualWidth, found.ActualHeight));
                Log.Info($"Debug rect ({name}): {r.X * dpi.DpiScaleX:0},{r.Y * dpi.DpiScaleY:0},{r.Width * dpi.DpiScaleX:0},{r.Height * dpi.DpiScaleY:0}");
                return true;
            }
            case "alrows":
            {
                var fr = AlFocusedRow();
                Log.Info($"Debug alrows ({name}): at {_alPath ?? "This PC"}; focus {(fr is null ? -1 : _alRows.IndexOf(fr))}; places focus {_alPlaceBtns.FindIndex(b => b.IsKeyboardFocused)}; rows [{string.Join("|", _alRows.Select(r => r.Label))}]");
                return true;
            }
            case "aldrawer": Log.Info($"Debug aldrawer ({name}): open {AlDrawerOpen}, kind {_alDrawerKind}, {AlSearchDescribe()}, rows [{string.Join(" | ", _alDrawerBtns.Select(b => $"{AutomationProperties.GetName(b)}{(ReferenceEquals(PadNavigator.FocusOf(this), b) ? " *" : "")}"))}]"); return true;
            case "alopen": OpenAddLocal(name == "header" && _alHeadBtn is not null ? _alHeadBtn : PadNavigator.FocusOf(this) as FrameworkElement, $"debug ({name})"); return true;
            case "alfocus":
            {
                FrameworkElement? t = name switch { "add" => _alAdd, "change" => _alChange, "edit" => _alEdit, "launch" => _alRowLaunch, "settings" => _alRowSettings, "dest" => _alRowDest, "col" => _alRowCol, "use" => _alUse, "usecur" => _alUseCurrent, "headadd" => _alHeadBtn, "choose" => _alChoose, _ => null };
                if (t is not null) { PadNavigator.SetFocus(t); AlFoot(); }
                Log.Info($"Debug alfocus ({name}): {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "aldetset": Log.Info($"Debug aldetset ({name}): {(_alDetSettings is null ? "none" : $"{_alDetSettings.Visibility}, in row {TvDetailsActions.Children.Contains(_alDetSettings)}")}; row [{string.Join(" | ", TvDetailsActions.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).Select(b => b.Tag))}]"); return true;
            case "alsetrun": if (TvDetails.DataContext is EntryViewModel dv) AlRunSettings(dv, "debug"); return true;
            case "alclip":
            {
                // every focusable control of the flow inside the window, and the focused one's ring inside its scroll view
                var f = PadNavigator.FocusOf(this) as FrameworkElement;
                string Box(FrameworkElement e) { try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0}-{r.Right:0},{r.Bottom:0}"; } catch (InvalidOperationException) { return "?"; } }
                string view = "";
                var sv = f is null ? null : _alDrawerScroll?.IsAncestorOf(f) == true ? _alDrawerScroll : _alListScroll?.IsAncestorOf(f) == true ? _alListScroll : null;
                if (sv is not null && f is not null)
                {
                    var vr = sv.TransformToAncestor(this).TransformBounds(new Rect(sv.RenderSize));
                    var fr = f.TransformToAncestor(this).TransformBounds(new Rect(-6, -6, f.ActualWidth + 12, f.ActualHeight + 12));
                    view = $"; ring {fr.Left:0},{fr.Top:0}-{fr.Right:0},{fr.Bottom:0} in view {vr.Left:0},{vr.Top:0}-{vr.Right:0},{vr.Bottom:0} → {(vr.Contains(fr.TopLeft) && vr.Contains(fr.BottomRight) ? "inside" : "CLIPPED")}";
                }
                string badge = "";
                if (f is Button { Tag: "aldrow", Content: Grid g })
                {
                    var name1 = g.Children.OfType<StackPanel>().FirstOrDefault()?.Children.OfType<TextBlock>().FirstOrDefault();
                    var pill = g.Children.OfType<Border>().FirstOrDefault();
                    if (name1 is not null && pill is not null)
                    {
                        var nr = name1.TransformToAncestor(this).TransformBounds(new Rect(name1.RenderSize));
                        var pr = pill.TransformToAncestor(this).TransformBounds(new Rect(pill.RenderSize));
                        badge = $"; name {nr.Left:0}-{nr.Right:0} badge {pr.Left:0}-{pr.Right:0} → {(nr.Right <= pr.Left ? "no overlap" : "OVERLAP")}";
                    }
                }
                Log.Info($"Debug alclip ({name}): window {ActualWidth:0}x{ActualHeight:0}; focus {PadNavigator.DescribeFocus(this)} {(f is null ? "" : Box(f))}{view}{badge}");
                return true;
            }
        }
        return false;
    }

    /// <summary>v1.82.1 the Change match field: its text, focus, the on-screen keyboard, the caret (shown while typing) and whether the
    /// placeholder starts where typed text does (the text view's first character vs the placeholder, in device-independent units).</summary>
    private string AlSearchDescribe()
    {
        if (_alDrawerSearch is null) return "search none";
        string origin = "?";
        try
        {
            if (_alDrawerSearch.IsVisible && _alDrawerSearchHint!.IsVisible || _alDrawerSearch.IsVisible)
            {
                var r0 = _alDrawerSearch.GetRectFromCharacterIndex(0);
                var textX = _alDrawerSearch.TranslatePoint(new Point(r0.X, 0), _alDrawerSearchCell!).X;
                var hintX = _alDrawerSearchHint!.TranslatePoint(new Point(0, 0), _alDrawerSearchCell).X;
                origin = $"text x {textX:0.0} placeholder x {hintX:0.0} → {(Math.Abs(textX - hintX) <= 1.5 ? "aligned" : "MISALIGNED")}";
            }
        }
        catch (InvalidOperationException) { }
        bool caret = _alDrawerSearch.ReadLocalValue(TextBox.CaretBrushProperty) is not SolidColorBrush { Color.A: 0 };
        return $"search '{_alDrawerSearch.Text}' focused {_alDrawerSearch.IsKeyboardFocused} caret {(caret ? "shown" : "hidden")} at {_alDrawerSearch.CaretIndex}; placeholder {_alDrawerSearchHint?.Visibility}; {origin}; osk {(OskOpen ? $"open '{_oskTarget?.Text}'" : "closed")}; hints [{string.Join(" · ", AlDrawerHints().Select(h => $"{(_tvPadPrompts ? h.Pad : h.Key)}:{h.Text}"))}]";
    }

    private string AlDescribe()
    {
        if (!_alOpen) return "closed";
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string foot = string.Join(" · ", AlHintList().Select(h => $"{h.Pad}:{h.Text}"));
        if (_alStep == 1)
            return $"step 1 at {_alPath ?? "This PC"}; crumb '{new System.Windows.Documents.TextRange(_alCrumb!.ContentStart, _alCrumb.ContentEnd).Text}'; places [{string.Join(", ", _alPlaceBtns.Select(b => AutomationProperties.GetName(b) + (AutomationProperties.GetItemStatus(b) == "current" ? "*" : "")))}]; "
                + $"rows {_alRows.Count} [{string.Join(", ", _alRows.Take(14).Select(r => $"{r.Label}{(r.Hint.Text.Length > 0 ? $"={r.Hint.Text}" : "")}"))}]; count '{_alCount!.Text}'; "
                + $"summary '{AutomationProperties.GetItemStatus(_alSum!)}' use {_alUse!.IsEnabled}; scanning {_alScanning ?? "no"}; msg '{_alMsg1!.Text}'; focus {PadNavigator.DescribeFocus(this)}; top '{(_alTopBack1!.Content as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text}'; hints [{foot}]";
        var r = _alReview;
        return $"step 2 for {r?.Folder}; title '{_alTitle!.Text}'; meta '{_alMeta!.Text}'; match {r?.Match?.Id ?? "none"} ({r?.MatchState}); launch '{AlValue(_alRowLaunch!).Text}' ({r?.Launch?.File.RelativeDir}\\{r?.Launch?.FileName}, reason {r?.Launch?.Reason}, manual {r?.LaunchManual}); "
            + $"settings row {_alRowSettings!.Visibility} '{AlValue(_alRowSettings).Text}'; dest '{AlValue(_alRowDest!).Text}'; col row {_alRowCol!.Visibility} '{AlValue(_alRowCol).Text}'; add '{_alAddText!.Text}' enabled {_alAdd!.IsEnabled}; note '{_alNote!.Text}'; cover {(_alCover!.Source is null ? "none" : "shown")}; "
            + $"art '{AutomationProperties.GetHelpText(_alArt!)}' {(_alArt!.IsVisible ? "shown" : "hidden")}; "
            + $"candidates [{string.Join(" | ", r?.Scan.Candidates.Select(c => $"{c.File.RelativeDir}\\{c.FileName}:{c.Kind}{(c.HiddenReason is null ? "" : $"/{c.HiddenReason}")}:{c.Score}") ?? [])}]; drawer {(AlDrawerOpen ? _alDrawerKind : "closed")}; focus {PadNavigator.DescribeFocus(this)}; hints [{foot}]";
    }
}
