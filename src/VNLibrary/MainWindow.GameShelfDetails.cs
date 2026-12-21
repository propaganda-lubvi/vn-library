using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Games;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.45 Game Shelf Details: one screen for a catalog result, a Want to play game and a library game. v1.48 layout (the Cyberpunk
/// mockup): on the left a compact poster, the title, year · developer · platforms, the game's status (on Want to play, installed,
/// Steam), a short description and the primary action (Play, Play through Steam, Install in Steam, Link a local copy…, Save to
/// Want to play), Read more and More actions; on the right the catalog's screenshots, one large (the whole frame, its own aspect
/// ratio, its edge colours filling the box) with thumbnails and a "1 / 10" counter. Behind the page the title's wide art or a
/// screenshot, moderately scaled with its edges blended into matching colours, dimmed for the text; a neutral page without one.
/// Everything shows at once with what is known and fills in from the cache or the catalog off the UI thread. B / Esc goes back.
/// </summary>
public partial class MainWindow
{
    private sealed class GdSubject
    {
        public string? Id;
        public GameHit? Hit;
        public Guid? EntryId;
        public GsCard? Card;
        /// <summary>v1.49 opened from Series: what it is ("Remake of Silent Hill 2 (2001)").</summary>
        public string? Relation;
    }

    private Grid? _gdRoot, _gdBigHost, _gdPage, _gdCols, _gdBackHost, _gdReadHost;
    private Border? _gdPosterFrame, _gdBackFill, _gdBoxFill, _gdBigFill, _gdBox;
    private Controls.FramedImage? _gdWallpaper;
    private Image? _gdCover, _gdGlow, _gdBig, _gdBackImg, _gdBoxImg;
    private TextBlock? _gdTitle, _gdSub, _gdSource, _gdText, _gdLaunch, _gdShotsHead, _gdShotCount, _gdShotsNote, _gdBigCount, _gdReadText;
    private Panel? _gdActions; private StackPanel? _gdShots; // v1.50 the actions wrap in one row
    private ScrollViewer? _gdShotScroll, _gdReadScroll;
    private Button? _gdIgdb, _gdBoxButton, _gdBigPrev, _gdBigNext;
    private ScrollViewer? _gdTextScroll;
    private GdSubject? _gd;
    private GameInfo? _gdInfo;
    private FrameworkElement? _gdAnchor;
    private Action? _gdBack;
    private int _gdVer, _gdShotIdx = -1, _gdBackVer;
    private string? _gdFocusKey;
    private List<string> _gdShotFiles = new();
    /// <summary>v1.54 the gallery tab shown (Vndb = the official screenshots) and its tab row; My Artwork items when that tab is shown.</summary>
    private ShotSource? _gdSrc;
    private bool _gdSrcChosen;
    private StackPanel? _gdTabs;
    private List<MyArtworkItem> _gdArtItems = new();
    private string? _gdBackFor;

    private bool GsDetailsOpen => _gdRoot is { Visibility: Visibility.Visible };
    private bool GdReadOpen => _gdReadHost is { Visibility: Visibility.Visible };
    private bool GdBigOpen => _gdBigHost is { Visibility: Visibility.Visible };
    private const double GdThumbGap = 16;

    private void EnsureGsDetails()
    {
        if (_gdRoot is not null) return;
        var host = (Grid)TvDdPage.Parent;
        _gdRoot = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_gdRoot, 3);
        AutomationProperties.SetName(_gdRoot, "Game Details");
        _gdRoot.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09)) });
        // the backdrop: neutral glow (no art), or wide art / a screenshot with its edge colours around it
        _gdGlow = new Image { Stretch = Stretch.UniformToFill, Opacity = 0.22, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(_gdGlow, BitmapScalingMode.Linear);
        _gdRoot.Children.Add(_gdGlow);
        _gdBackHost = new Grid { IsHitTestVisible = false, ClipToBounds = true, Opacity = 0 };
        _gdBackFill = new Border();
        _gdBackImg = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(_gdBackImg, BitmapScalingMode.HighQuality);
        _gdBackHost.Children.Add(_gdBackFill); _gdBackHost.Children.Add(_gdBackImg);
        _gdWallpaper = new Controls.FramedImage { ForceFit = ArtFit.Fill, MaxUpscale = 0, Visibility = Visibility.Collapsed }; // v1.51 fills, as the scene and the preview
        _gdBackHost.Children.Add(_gdWallpaper);
        _gdRoot.Children.Add(_gdBackHost);
        // shades: the left (text) side darkest, a lighter veil on the right, the top and the footer darkened
        _gdRoot.Children.Add(new Border { IsHitTestVisible = false, Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0xEE, 0x0B, 0x08, 0x09), 0), new(Color.FromArgb(0xD2, 0x0B, 0x08, 0x09), 0.36), new(Color.FromArgb(0x96, 0x0B, 0x08, 0x09), 0.62), new(Color.FromArgb(0x80, 0x0B, 0x08, 0x09), 1),
        }, new Point(0, 0), new Point(1, 0)) });
        _gdRoot.Children.Add(new Border { IsHitTestVisible = false, Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0x99, 0x0B, 0x08, 0x09), 0), new(Color.FromArgb(0x00, 0x0B, 0x08, 0x09), 0.18), new(Color.FromArgb(0x00, 0x0B, 0x08, 0x09), 0.72), new(Color.FromArgb(0xE6, 0x0B, 0x08, 0x09), 1),
        }, new Point(0, 0), new Point(0, 1)) });

        _gdPage = new Grid { Margin = new Thickness(64, 34, 64, 198) };
        _gdPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _gdPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var crumbRow = new Grid { Margin = new Thickness(0, 0, 0, 22) };
        var crumb = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var bar = new Border { Width = 5, Height = 30, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 18, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        crumb.Children.Add(bar);
        var crumbText = new TextBlock { Text = "GAME SHELF  /  DETAILS", FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        crumbText.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        crumb.Children.Add(crumbText);
        crumbRow.Children.Add(crumb);
        _gdIgdb = GsBarButton("Open on IGDB", MenuGlyphs.Open, "gda-igdb", () => { if (_gdInfo?.SourceUrl is { } u) WantOpenUrl(u, "www.igdb.com"); }, quiet: true);
        _gdIgdb.HorizontalAlignment = HorizontalAlignment.Right; _gdIgdb.Margin = new Thickness(0); _gdIgdb.Height = 52;
        crumbRow.Children.Add(_gdIgdb);
        _gdPage.Children.Add(crumbRow);

        _gdCols = new Grid();
        _gdCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42, GridUnitType.Star) });
        _gdCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        _gdCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });
        Grid.SetRow(_gdCols, 1); _gdPage.Children.Add(_gdCols);

        // ---- left: poster + facts, then the actions ----
        var left = new Grid();
        // v1.50 header (a larger poster beside the title and facts), the actions in one row under it, then the description across the
        // whole left column down to the source line: as many whole lines as fit, Read more only when that isn't all of it
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _gdCols.Children.Add(left);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        left.Children.Add(top);
        _gdPosterFrame = new Border { Width = 226, Height = 334, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = DiscoverFaceBrush, Margin = new Thickness(0, 4, 32, 0) };
        _gdCover = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_gdCover, BitmapScalingMode.HighQuality);
        _gdPosterFrame.Child = _gdCover;
        top.Children.Add(_gdPosterFrame);
        var head = new StackPanel();
        Grid.SetColumn(head, 1); top.Children.Add(head);
        _gdTitle = new TextBlock { FontFamily = (FontFamily)FindResource("SerifDisplayFont"), FontWeight = FontWeights.SemiBold, FontSize = 54, LineHeight = 60, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 180, TextTrimming = TextTrimming.WordEllipsis };
        Controls.TitleFit.SetMinFontSize(_gdTitle, 40); // v1.61.2 complete names
        _gdTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gdSub = new TextBlock { FontSize = 23, Margin = new Thickness(2, 8, 0, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.WordEllipsis };
        _gdSub.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        _gdLaunch = new TextBlock { FontSize = 21, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 56, TextTrimming = TextTrimming.CharacterEllipsis };
        _gdLaunch.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        _gdTextScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(2, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        _gdText = new TextBlock { FontSize = 23, TextWrapping = TextWrapping.Wrap, LineHeight = 33, LineStackingStrategy = LineStackingStrategy.BlockLineHeight }; // v1.74.1 the preview is fitted (SynopsisFit), not trimmed
        _gdText.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gdTextScroll.Content = _gdText;
        head.Children.Add(_gdTitle); head.Children.Add(_gdSub); head.Children.Add(_gdLaunch);
        _gdDescHost = new Border { Margin = new Thickness(0, 4, 0, 0) };
        _gdDescHost.Child = _gdTextScroll;
        _gdDescHost.SizeChanged += (_, _) => FitGdDescription();
        Grid.SetRow(_gdDescHost, 2); left.Children.Add(_gdDescHost);
        _gdSource = new TextBlock { FontSize = 17, Margin = new Thickness(2, 12, 0, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 48, TextTrimming = TextTrimming.WordEllipsis };
        _gdSource.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Grid.SetRow(_gdSource, 3); left.Children.Add(_gdSource);
        _gdActions = new WrapPanel { Margin = new Thickness(0, 22, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, Orientation = Orientation.Horizontal };
        Grid.SetRow(_gdActions, 1); left.Children.Add(_gdActions);

        // ---- right: the screenshots ----
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 2); _gdCols.Children.Add(right);
        var shotsHead = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        _gdShotsHead = new TextBlock { FontSize = 27, FontWeight = FontWeights.SemiBold };
        _gdShotsHead.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gdShotCount = new TextBlock { FontSize = 23, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _gdShotCount.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        // v1.54 three tabs (Official screenshots, My screenshots, My Artwork) instead of a heading and a separate My Artwork button
        _gdShotsHead.Visibility = Visibility.Collapsed;
        _gdTabs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-14, 0, 0, 0) };
        AutomationProperties.SetName(_gdTabs, "Game details gallery tabs");
        shotsHead.Children.Add(_gdShotsHead); shotsHead.Children.Add(_gdTabs); shotsHead.Children.Add(_gdShotCount);
        right.Children.Add(shotsHead);
        // the large screenshot: the whole frame (its own aspect ratio), the box around it filled with the frame's edge colours
        _gdBox = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true, BorderThickness = new Thickness(1.5), Background = new SolidColorBrush(Color.FromArgb(0x66, 0x0B, 0x08, 0x09)) };
        _gdBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        var boxGrid = new Grid();
        _gdBoxFill = new Border();
        _gdBoxImg = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_gdBoxImg, BitmapScalingMode.HighQuality);
        _gdShotsNote = new TextBlock { FontSize = 22, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(40) };
        _gdShotsNote.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        boxGrid.Children.Add(_gdBoxFill); boxGrid.Children.Add(_gdBoxImg); boxGrid.Children.Add(_gdShotsNote);
        _gdBox.Child = boxGrid;
        _gdBoxButton = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "gdbig", Content = _gdBox, HorizontalAlignment = HorizontalAlignment.Left, Focusable = false, IsTabStop = false };
        AutomationProperties.SetName(_gdBoxButton, "Open the screenshot");
        _gdBoxButton.Click += (_, _) => { if (_gdShotIdx >= 0) OpenGdBig(_gdShotIdx, "large screenshot"); };
        Grid.SetRow(_gdBoxButton, 1); right.Children.Add(_gdBoxButton);
        var strip = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        _gdShotScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-12, -12, -12, -12) };
        _gdShots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
        _gdShotScroll.Content = _gdShots;
        // the mouse wheel moves the strip sideways (it can't be reached otherwise without a controller)
        _gdShotScroll.PreviewMouseWheel += (_, e) => { _gdShotScroll.ScrollToHorizontalOffset(_gdShotScroll.HorizontalOffset - e.Delta); e.Handled = true; };
        strip.Children.Add(_gdShotScroll);
        Grid.SetRow(strip, 2); right.Children.Add(strip);
        _gdRoot.Children.Add(_gdPage);
        _gdPage.SizeChanged += (_, _) => SizeGdGallery();

        // ---- Read more: the whole description over the page ----
        _gdReadHost = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x0B, 0x08, 0x09)) };
        var readCol = new Grid { MaxWidth = 1180, Margin = new Thickness(64, 48, 64, 110) };
        readCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        readCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var readTitle = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 20), Text = "About" };
        readTitle.SetResourceReference(TextBlock.ForegroundProperty, "AccentHoverBrush");
        readCol.Children.Add(readTitle);
        _gdReadScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _gdReadText = new TextBlock { FontSize = 26, LineHeight = 40, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 24, 24) };
        _gdReadText.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gdReadScroll.Content = _gdReadText;
        Grid.SetRow(_gdReadScroll, 1); readCol.Children.Add(_gdReadScroll);
        _gdReadHost.Children.Add(readCol);
        _gdReadHost.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not TextBlock) CloseGdRead("click"); };
        _gdRoot.Children.Add(_gdReadHost);

        // ---- the screenshot viewer: the full frame, its counter, Previous / Next (also for the mouse) ----
        _gdBigHost = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0xF6, 0x05, 0x04, 0x04)) };
        _gdBigFill = new Border { Margin = new Thickness(110, 76, 110, 120), Opacity = 0.0 };
        _gdBigHost.Children.Add(_gdBigFill);
        _gdBig = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(110, 76, 110, 120) };
        RenderOptions.SetBitmapScalingMode(_gdBig, BitmapScalingMode.HighQuality);
        _gdBigHost.Children.Add(_gdBig);
        _gdBigCount = new TextBlock { FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 26, 112, 0) };
        _gdBigCount.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _gdBigHost.Children.Add(_gdBigCount);
        Button Arrow(string glyph, string tag, string name, int dir, HorizontalAlignment side)
        {
            var b = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = tag, Width = 76, Height = 120, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18, 0, 18, 40), Focusable = false, IsTabStop = false,
                Content = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = 40, Foreground = Brushes.White } };
            AutomationProperties.SetName(b, name);
            b.Click += (_, e) => { e.Handled = true; StepGdBig(dir, "mouse"); };
            return b;
        }
        _gdBigPrev = Arrow("", "gdbigprev", "Previous screenshot", -1, HorizontalAlignment.Left);
        _gdBigNext = Arrow("", "gdbignext", "Next screenshot", 1, HorizontalAlignment.Right);
        _gdBigHost.Children.Add(_gdBigPrev); _gdBigHost.Children.Add(_gdBigNext);
        _gdBigHost.MouseLeftButtonUp += (_, e) => { if (!ReferenceEquals(e.OriginalSource, _gdBig)) CloseGdBig("click"); };
        _gdRoot.Children.Add(_gdBigHost);
        host.Children.Insert(host.Children.IndexOf(TvDdPage) + 1, _gdRoot);
        Panel.SetZIndex(_gdRoot, Panel.GetZIndex(TvDdPage));
    }

    /// <summary>The layout's sizes for the current TV UI size: the poster, the large screenshot (16:9, as tall as the column allows) and
    /// five thumbnails across.</summary>
    private void SizeGdGallery()
    {
        if (_gdCols is null || _gdBox is null || _gdShots is null) return;
        double layoutH = _gdRoot!.ActualHeight > 0 ? _gdRoot.ActualHeight : 1080;
        bool compact = layoutH < 1000;
        _gdPosterFrame!.Width = compact ? 236 : 300; _gdPosterFrame.Height = compact ? 354 : 450; // v1.50 (was 176×260 / 226×334)
        _gdTitle!.FontSize = compact ? 44 : 54; _gdTitle.LineHeight = compact ? 50 : 60;
        _gdTextScroll!.MaxHeight = double.PositiveInfinity;
        FitGdDescription(); // v1.50 whole lines in the room below the header
        double colW = _gdCols.ColumnDefinitions[2].ActualWidth;
        if (colW <= 0) return;
        double thumbW = Math.Floor((colW - 4 * GdThumbGap) / 5), thumbH = Math.Round(thumbW * 9 / 16);
        double room = _gdCols.ActualHeight - 54 - 22 - thumbH - 8;
        double boxW = colW, boxH = Math.Round(boxW * 9 / 16);
        if (boxH > room && room > 160) { boxH = room; boxW = Math.Round(boxH * 16 / 9); }
        _gdBoxButton!.Width = boxW; _gdBoxButton.Height = boxH;
        foreach (var b in _gdShots.Children.OfType<Button>()) { b.Width = thumbW; b.Height = thumbH; b.Margin = new Thickness(0, 0, GdThumbGap, 0); }
        foreach (var b in _gdActions!.Children.OfType<Button>()) { b.Width = double.NaN; b.MinWidth = b.Tag is "gda-play" or "gda-link" or "gda-install" or "gda-save" ? 250 : 0; if (b.Content is FrameworkElement fe) fe.Width = double.NaN; }
    }

    // ---------- open / close ----------

    private void OpenGsDetailsForCard(GsCard c, FrameworkElement? from, string how) =>
        OpenGsDetails(new GdSubject { Id = c.Id, Hit = c.Hit, Card = c, EntryId = GameEntryForHit(c.Id, c.Hit)?.Id }, from, how); // v1.47 any id, or title + year

    private void OpenGsDetailsForEntry(EntryViewModel vm, FrameworkElement? from, string how, Action? back = null) =>
        OpenGsDetails(new GdSubject { EntryId = vm.Id, Id = FindMeta(vm.Id)?.CatalogId }, from, how, back);

    private void OpenGsDetails(GdSubject s, FrameworkElement? from, string how, Action? back = null)
    {
        EnsureGsDetails();
        bool wasOpen = GsDetailsOpen;
        _gd = s; _gdInfo = null; _gdBack = back;
        if (!wasOpen) _gdAnchor = from;
        _gdFocusKey = null;
        _gdShotIdx = -1;
        _gdSrc = null; _gdSrcChosen = false; // v1.54 a new title picks its first tab with pictures
        _gdRoot!.Visibility = Visibility.Visible;
        CloseGdBig(null); CloseGdRead(null);
        RenderGsDetails();
        if (!wasOpen && Animate) PageEntrance(_gdRoot, dir: 0);
        CueAction(UiCue.Confirm, "Game Details opened", () => { });
        Log.Info($"Game Details: {s.Id ?? "(no catalog id)"} {(s.EntryId is Guid g ? $"entry {g} " : "")}'{GdTitle()}' ({how})");
        _ = FillGsDetailsAsync(++_gdVer);
        if (GdEntry() is { } entry && entry.Model.SteamOwnershipLinked) _ = UpdateLinkedSteamInstallAsync(entry, s);
        _ = ResolveGdIgdbAsync(_gdVer); // v1.49 Series (v1.50 also for Steam cards: their IGDB game first)
    }

    private void CloseGsDetails(string how, bool refocus = true)
    {
        if (!GsDetailsOpen) return;
        EndGdSeries(); // v1.49 Series and the member opened from it close with the page
        MinCoverLeaving("Game Details"); // v1.58.1
        _gdRoot!.Visibility = Visibility.Collapsed;
        MinCoverClosed("Game Details"); // v1.58.1 Minimal is whole before the next frame
        _gdGlow!.Source = null; _gdCover!.Source = null; _gdShots!.Children.Clear(); _gdBackImg!.Source = null; _gdWallpaper!.Source = null; _gdBoxImg!.Source = null; _gdBackFor = null;
        _gdBackHost!.Opacity = 0;
        ++_gdVer; ++_gdBackVer;
        Log.Info($"Game Details closed ({how})");
        var back = _gdBack; var anchor = _gdAnchor;
        _gdBack = null; _gdAnchor = null; _gd = null;
        if (!refocus) return;
        CueAction(UiCue.Back, "Game Details closed", () => { });
        if (back is not null) { back(); QueueTvHints(); return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (MinRestoreDetailsFocus($"Game Details closed ({how})")) return; // v1.58.1
            if (GsPageShown) { RebuildGsKeepFocus(); return; }
            if (anchor is { IsVisible: true }) { PadNavigator.SetFocus(anchor); QueueTvHints(); return; }
            EnsureTvFocus();
        }, DispatcherPriority.Loaded);
    }

    // ---------- the page's data ----------

    private EntryViewModel? GdEntry() => _gd?.EntryId is Guid g ? GameVms.FirstOrDefault(v => v.Id == g) : null;
    private string? GdId() => GameIds.Normalize(_gd?.Id ?? (_gd?.EntryId is Guid g ? FindMeta(g)?.CatalogId : null));
    private string GdTitle() => GdEntry()?.Title ?? _gdInfo?.Title ?? GameWant(GdId())?.Title ?? _gd?.Hit?.Title ?? _gd?.Card?.Title ?? "Game";

    private async Task FillGsDetailsAsync(int ver)
    {
        var id = GdId();
        if (id is null) { ShowGdBackdrop(); return; }
        var info = await GameInfoAsync(id);
        if (ver != _gdVer || !GsDetailsOpen) return;
        _gdInfo = info;
        RenderGsDetails();
        if (info is null && !GameIds.IsManual(id)) _gdSource!.Text += " · The catalog couldn't be reached; showing what is saved on this PC.";
    }

    /// <summary>The game's state in one line: on Want to play, installed and how it starts, Steam (installed or not).</summary>
    private string GdStatusLine(EntryViewModel? entry, GameWantItem? want)
    {
        var parts = new List<string>();
        if (entry is not null)
        {
            if (entry.Model.Source == EntrySource.Steam)
                parts.Add(SteamNeedsInstall(entry) ? "Owned on Steam · not installed" : "Steam · installed");
            else if (HasNoLaunch(entry.Model)) parts.Add("In Library · no executable linked"); // v1.50
            else parts.Add("In Game Shelf · local copy");
            if (SteamViewGame(entry.Id) is not null) parts.Add($"shown by Steam games: {SteamShelfModeName}");
            if (entry.Model.PlayTimeSeconds is long sec and > 59) parts.Add(sec >= 3600 ? $"played {sec / 3600.0:0.#} h" : $"played {sec / 60} min");
        }
        if (want is not null) parts.Insert(0, entry is null ? "On Want to play" : "On Want to play");
        if (entry is null && want is null) parts.Add("Not saved yet");
        return string.Join("  ·  ", parts);
    }

    private void RenderGsDetails()
    {
        if (_gd is null) return;
        var keep = PadNavigator.FocusOf(this) is FrameworkElement { Tag: string t } f && _gdRoot!.IsAncestorOf(f) ? t : _gdFocusKey;
        var entry = GdEntry();
        var id = GdId();
        var info = _gdInfo;
        var want = GameWant(id);
        var meta = entry is not null ? FindMeta(entry.Id) : null;
        _gdTitle!.Text = GdTitle();
        int? year = meta?.Year ?? info?.Year ?? want?.Year ?? _gd.Hit?.Year ?? _gd.Card?.Year;
        var sub = new List<string>();
        if (year is int y) sub.Add(y.ToString());
        if (info?.Developer is { Length: > 0 } dev) sub.Add(dev);
        if (info?.Platforms is { Count: > 0 } plats) sub.Add(plats.Contains("PC") ? "PC" + (plats.Count > 1 ? $" + {plats.Count - 1} more" : "") : string.Join(", ", plats.Take(3)));
        if (sub.Count < 2 && (info?.Kind ?? want?.Note ?? _gd.Hit?.Note) is { Length: > 0 } kind && !(year is int yy && kind.StartsWith(yy.ToString()))) sub.Add(kind);
        if (entry is not null && !EditionLabels.IsGeneric(entry.Edition) && !(year is int ye && entry.Edition == ye.ToString())) sub.Insert(0, entry.Edition);
        if (_gd.Relation is { Length: > 0 } rel) sub.Insert(year is null ? 0 : 1, rel); // v1.49 from Series: "Remake of Silent Hill 2 (2001)"
        _gdSub!.Text = string.Join("  ·  ", sub);
        _gdLaunch!.Text = GdStatusLine(entry, want);
        _gdSource!.Text = id is null ? "Not matched to the catalog yet: More actions › Match to catalog finds its details."
            : GameIds.IsManual(id) ? "Details entered by you."
            : $"Details from {GameIds.SourceName(id)}{(info is not null ? $", saved on this PC {info.FetchedUtc.ToLocalTime():d MMM yyyy}" : "")}."
              + (meta is not null && (meta.CoverManual || meta.DescriptionManual || meta.TitleManual) ? " Your own " + string.Join(", ", new[] { meta.TitleManual ? "title" : null, meta.DescriptionManual ? "description" : null, meta.CoverManual ? "cover" : null }.OfType<string>()) + " stays." : "")
              + (entry is not null && entry.Model.Source == EntrySource.Local ? (HasNoLaunch(entry.Model) ? " Launch: no executable linked yet." : $" Launch: {entry.Model.ExePath}") : "");
        var desc = GdDescription(entry, info, id);
        _gdDescFull = desc; // v1.74.1 the preview is fitted from this (FitGdDescription)
        _gdText!.Text = desc;
        _gdReadText!.Text = desc;
        FitGdDescription();
        _gdTextScroll!.ScrollToVerticalOffset(0);
        _gdIgdb!.Visibility = info?.SourceUrl is not null ? Visibility.Visible : Visibility.Collapsed;
        // cover: the library game's own, else the cached catalog cover, else the poster's
        if (entry?.Model.CoverFraming is { } gcf && entry.Model.CoverFile is { } gcfile) // v1.53 the framed poster, as on the card
        {
            if (entry.Cover is { } ec0) SetGdCover(ec0);
            var gp = S.Paths.ResolveArt(gcfile);
            _ = Task.Run(() => Art.LoadPosterCrop(gp, gcf, 700)).ContinueWith(t => { if (t.Result is { } b && GdEntry() == entry) SetGdCover(b); }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        else if (entry?.Model.EffectiveCoverFile is { } ecf) { if (entry.Cover is { } ec) SetGdCover(ec); LoadGdPicture(ecf, 700, bmp => { if (bmp is not null) SetGdCover(bmp); }); } // the file itself: a new cover may still be decoding in the view model
        else if (_gd.Card?.Cover is { } cc && info?.CoverFile is null) SetGdCover(cc);
        else LoadGdPicture(info?.CoverFile ?? want?.CoverFile ?? (id is not null ? CachedCoverFile(id) : null), 700, bmp => SetGdCover(bmp));
        BuildGdActions(entry, id, want);
        BuildGdShots(info);
        ShowGdBackdrop();
        Dispatcher.BeginInvoke(() => { SizeGdGallery(); FocusGdAction(keep); }, DispatcherPriority.Loaded);
        QueueTvHints();
    }

    private string GdDescription(EntryViewModel? entry, GameInfo? info, string? id)
    {
        var desc = entry is not null && !string.IsNullOrWhiteSpace(entry.Model.Description) ? entry.Model.Description : info?.Description;
        return string.IsNullOrWhiteSpace(desc) ? (id is null ? "No description yet. Match the game to the catalog (More actions), or write one in Game settings." : "No description saved for this game.") : desc!.Trim();
    }

    /// <summary>Read more is offered when the description doesn't fit the short preview.</summary>
    private bool GdDescriptionCut()
    {
        if (_gdDescFitted) return _gdDescCut; // v1.74.1 the fitter's answer (a trailing source credit alone never counts)
        if (_gdText is null || _gdTextScroll is null || _gdText.ActualWidth <= 0) return (_gdText?.Text.Length ?? 0) > 260;
        var probe = new TextBlock { Text = _gdText.Text, FontSize = _gdText.FontSize, LineHeight = _gdText.LineHeight, LineStackingStrategy = _gdText.LineStackingStrategy, TextWrapping = TextWrapping.Wrap, FontFamily = _gdText.FontFamily };
        probe.Measure(new Size(_gdText.ActualWidth, double.PositiveInfinity));
        return probe.DesiredSize.Height > _gdText.MaxHeight + 1;
    }

    private Border? _gdDescHost;
    private string _gdDescFull = "";
    private bool _gdDescCut, _gdDescFitted;
    private FrameworkElement? _gdReadOpener;

    /// <summary>v1.50 the nearest action on the wrapped line above (-1) or below (+1), if the row wraps.</summary>
    private Button? GdActionLine(List<Button> actions, Button from, int dir)
    {
        if (_gdActions is null) return null;
        Point P(Button b) => b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), _gdActions);
        var p = P(from);
        return actions.Where(b => !ReferenceEquals(b, from) && Math.Sign(P(b).Y - p.Y) == dir && Math.Abs(P(b).Y - p.Y) > 10)
            .OrderBy(b => Math.Abs(P(b).Y - p.Y)).ThenBy(b => Math.Abs(P(b).X - p.X)).FirstOrDefault();
    }

    /// <summary>v1.50 the description gets every whole line that fits under the header and actions (at least two); Read more follows.</summary>
    private void FitGdDescription()
    {
        if (_gdDescHost is null || _gdText is null || _gdDescHost.ActualHeight <= 0) return;
        double lh = _gdText.LineHeight > 0 ? _gdText.LineHeight : 33;
        double room = _gdDescHost.ActualHeight - 6;
        int lines = (int)Math.Max(2, Math.Floor(room / lh));
        _gdText.MaxHeight = lines * lh;
        // v1.74.1 whole, fully opaque lines that end at a word with one "…" (or at a sentence's end when that is close), measured at the
        // real width; 1.50–1.74 used WPF's word ellipsis on the clipped block
        double width = _gdTextScroll is { ActualWidth: > 50 } ts ? ts.ActualWidth : _gdDescHost.ActualWidth - 2;
        if (_gdDescFull.Length > 0 && width > 50)
        {
            var (preview, cut) = Controls.SynopsisFit.Fit(_gdDescFull, _gdText, width, lines);
            if (_gdText.Text != preview) _gdText.Text = preview;
            _gdDescCut = cut; _gdDescFitted = true;
        }
        if (_gdActions?.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "gda-read") is { } rb)
        {
            var want = GdDescriptionCut() ? Visibility.Visible : Visibility.Collapsed;
            if (rb.Visibility != want) { if (want == Visibility.Collapsed && rb.IsKeyboardFocusWithin) FocusGdAction("gda-more"); rb.Visibility = want; }
        }
    }

    private void SetGdCover(ImageSource? bmp)
    {
        _gdCover!.Source = bmp;
        _gdPosterFrame!.Visibility = bmp is null ? Visibility.Collapsed : Visibility.Visible; // no cover: the title starts at the edge, no empty frame
        _gdGlow!.Source = bmp is BitmapSource b ? TinyCover.Of(b) : null;
    }

    private void LoadGdPicture(string? rel, int width, Action<ImageSource?> done)
    {
        var path = S.Paths.ResolveArt(rel);
        if (path is null || !File.Exists(path)) { done(null); return; }
        int ver = _gdVer;
        _ = Task.Run(() => (ImageSource?)Art.Load(path, width)).ContinueWith(t =>
        {
            if (ver == _gdVer && GsDetailsOpen) done(t.IsCompletedSuccessfully ? t.Result : null);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---------- actions: the primary one, Read more, More actions ----------

    /// <summary>What A does on this card: Play (local), Play through Steam / Install in Steam (Steam), Link a local copy… (saved, not
    /// installed), Save to Want to play (a catalog result).</summary>
    private (string Text, string Glyph, string Key, Action Run)? GdPrimary(EntryViewModel? entry, string? id, GameWantItem? want)
    {
        if (entry is not null)
        {
            if (entry.Model.Source == EntrySource.Steam && entry.Model.SteamAppId is int app)
                return SteamNeedsInstall(entry)
                    ? ("Install in Steam", MenuGlyphs.Open, "install", () => InstallInSteam(app, entry.Title, "Game Details"))
                    : ("Play through Steam", MenuGlyphs.Play, "play", () => Launch(entry, "Game Details"));
            if (HasNoLaunch(entry.Model)) return ("Link a copy…", MenuGlyphs.LinkLocal, "link", () => OpenGsLinkCopy(entry, "Game Details"));
            return ("Play", MenuGlyphs.Play, "play", () => Launch(entry, "Game Details"));
        }
        if (id is null) return null;
        if (want is null) return ("Save to Want to play", MenuGlyphs.Save, "save", () => { SaveWantGame(_gd?.Hit, _gdInfo, "Game Details"); RenderGsDetails(); });
        return ("Add to Library", MenuGlyphs.Save, "addlib", () => _ = AddGdToLibrary(id));
    }

    private async Task AddGdToLibrary(string id)
    {
        var subject = _gd;
        if (await AddWantToLibrary(id, "Game Details") is not { } entry || !GsDetailsOpen || _gd != subject) return;
        _gd!.EntryId = entry.Id;
        RenderGsDetails();
        FocusGdAction(HasNoLaunch(entry.Model) ? "gda-link" : "gda-play");
    }

    private void BuildGdActions(EntryViewModel? entry, string? id, GameWantItem? want)
    {
        _gdActions!.Children.Clear();
        Button Add(string text, string glyph, string key, Action run, bool primary = false)
        {
            var b = GsBarButton(text, glyph, "gda-" + key, run, primary);
            b.Margin = new Thickness(0, 0, 16, 14);
            b.Height = 66; b.FontSize = 23;
            b.HorizontalAlignment = HorizontalAlignment.Left;
            _gdActions.Children.Add(b);
            return b;
        }
        if (GdPrimary(entry, id, want) is { } p) Add(p.Text, p.Glyph, p.Key, p.Run, primary: true);
        if (GdSeriesOffered(GdSeriesId()) is { } series) Add($"Series  ·  {series.Games.Count} titles", MenuGlyphs.Series, "series", () => OpenGdSeries("Series button")); // v1.49
        Add("Read more", "", "read", () => OpenGdRead("Read more"));
        if (entry is not null || id is not null) Add("More actions", "", "more", () => OpenGdMoreSheet("More actions"));
        SyncGdSteamMedia(); // v1.62 Trailer & news (before More actions) for a confirmed Steam AppID
        Dispatcher.BeginInvoke(() =>
        {
            if (!GsDetailsOpen) return;
            SizeGdGallery();
            if (_gdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "gda-read") is { } rb)
                rb.Visibility = GdDescriptionCut() ? Visibility.Visible : Visibility.Collapsed;
        }, DispatcherPriority.Loaded);
    }

    /// <summary>More actions: everything that isn't the primary action, grouped. The removal rows say exactly what they remove.</summary>
    private void OpenGdMoreSheet(string how, string? focusKey = null)
    {
        var entry = GdEntry();
        if (entry is not null) RequestSteamCover(entry);
        var id = GdId();
        var want = GameWant(id);
        var anchor = _gdActions!.Children.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag is "gda-more") ?? (FrameworkElement)_gdActions;
        var primary = GdPrimary(entry, id, want)?.Key;
        // v1.54 a saved card: the same Game menu as X on its poster (plus this page's catalog actions)
        if (entry is not null && SteamViewGame(entry.Id) is null && _tv) { OpenGameMenu(entry, anchor, "gda-more", null, focusKey, fromGsDetails: true); return; }
        var rows = new List<SheetRow>();
        void Row(string label, string glyph, string key, Action run, string? note = null, bool opens = false) =>
            rows.Add(new SheetRow(null, false, label, false, label, run) { Glyph = glyph, Key = key, Note = note, Opens = opens });
        void Back() => Dispatcher.BeginInvoke(() => { if (GsDetailsOpen) FocusGdAction("gda-more"); }, DispatcherPriority.Loaded);
        Action Then(Action a) => () => { a(); if (GsDetailsOpen) RenderGsDetails(); };
        if (entry is not null)
        {
            var view = SteamViewGame(entry.Id);
            int q = _queue.IndexOf(entry.Id);
            if (view is null)
            {
                Row(q >= 0 ? $"Remove from Play Next (#{q + 1})" : "Add to Play Next", MenuGlyphs.Queue, "queue", Then(() => TogglePlayNext(entry, "Game Details")));
                Row(entry.IsFavorite ? "Remove from favorites" : "Add to favorites", entry.IsFavorite ? "" : "", "fav", Then(() => ToggleFavorite(entry)));
            }
            Row(id is null ? "Match to catalog…" : "Change catalog match…", MenuGlyphs.Search, "match", () => StartGsMatch(entry, "Game Details"), "Details, cover, screenshots");
            if (id is not null && !GameIds.IsManual(id)) Row("Refresh details", "", "refresh", () => _ = RefreshGd(id));
            if (view is null && entry.Model.SteamAppId is int) Row("Refresh artwork", "", "refreshart", () => { _ = RefreshGameArtwork(entry, "More actions"); Back(); }, "Steam cover, hero and screenshots again; your choices stay"); // v1.53
            if (view is null)
            {
                Row("Game settings…", "", "settings", () => EditGame(entry, EditSection.Details, () => { if (GsDetailsOpen) RenderGsDetails(); }), "Launch, title, description");
                Row("Artwork…", MenuGlyphs.Picture, "art", () => EditGame(entry, EditSection.Artwork, () => { if (GsDetailsOpen) RenderGsDetails(); }), "Cover, background, framing");
                Row("Find a background…", MenuGlyphs.Search, "findbg", () => OpenBgFind(entry, anchor, Back), "Wallhaven, SteamGridDB, Wallpaper Abyss", opens: true); // v1.50
                if (!string.IsNullOrEmpty(entry.Model.BackgroundFile))
                    Row("Use automatic background", "", "autobg", () => { ResetBgToAutomatic(entry); Back(); }, "Removes the custom background"); // v1.52
                Row("Wallpaper rotation…", "", "rotation", () => OpenRotationSheet(entry, anchor, () => OpenGdMoreSheet("back from Wallpaper rotation", "rotation")), S.Rotations.SetOf(entry.Id) is { } rs ? $"Plays “{rs.Name}”" : "Named sets of wallpapers", opens: true); // v1.52
                Row("Find a poster…", "", "findposter", () => OpenPosterFind(entry, anchor, Back), "Steam, IGDB, SteamGridDB, fan art, a file", opens: true); // v1.53
                Row("My Artwork…", "\uE8B9", "myart", () => OpenMyArtwork(entry, anchor, () => OpenGdMoreSheet("back from My Artwork", "myart")), MyArtCount(entry) is var mc && mc > 0 ? $"{mc} kept" : "Pictures you keep for this game", opens: true); // v1.53
                if (CurrentBackgroundOf(entry) is { } cbg) Row("Save current background to My Artwork", MenuGlyphs.Save, "savecur", () => SaveCurrentBackgroundToMyArtwork(entry, () => OpenGdMoreSheet("back from Save current background", "savecur")), $"Keeps {cbg.What}"); // v1.53
            }
            else
            {
                Row("Keep on Game Shelf", MenuGlyphs.Save, "keep", Then(() => KeepSteamViewGame(entry, "Game Details")), "A saved card: settings, artwork, favorites");
                if (view.Installed && entry.Model.SteamAppId is int sa) { }
                else if (entry.Model.SteamAppId is int ia) Row("Install in Steam", MenuGlyphs.Open, "install", () => InstallInSteam(ia, entry.Title, "More actions"));
            }
            if (want is not null) Row("Remove from Want to play", MenuGlyphs.Remove, "want", Then(() => RemoveWantGame(want.Id, "Game Details")), "The game stays in your library");
            else if (id is not null) Row("Save to Want to play", MenuGlyphs.Save, "want", Then(() => SaveWantGame(null, _gdInfo ?? S.Games.ReadInfo(id), "Game Details")));
            if (_gdInfo?.SourceUrl is { } eu) Row("Open on IGDB", MenuGlyphs.Open, "igdb", () => WantOpenUrl(eu, "www.igdb.com"));
            if (view is null) Row("Remove from Game Shelf…", "", "gsremove", () => ConfirmRemoveFromGameShelf(entry, anchor, "Game Details"), "Game files and saves stay");
        }
        else if (id is not null)
        {
            if (primary != "link") Row("Link a local copy…", MenuGlyphs.LinkLocal, "link", () => _ = GsLinkExecutable(id, _gd?.Hit, "Game Details"), "Choose its executable");
            if (primary != "addlib") Row("Add to Library", MenuGlyphs.Save, "addlib", () => _ = AddGdToLibrary(id), "No executable needed");
            if (GameVms.Count > 0) Row("Link a game in your library…", "", "linkentry", () => OpenGdLinkEntrySheet(id), "No new card");
            if (SteamAppFor(id) is int app && primary != "install") Row("Install in Steam", MenuGlyphs.Open, "install", () => InstallInSteam(app, GdTitle(), "More actions"), $"Steam app {app}");
            if (want is not null) Row("Remove from Want to play", MenuGlyphs.Remove, "want", Then(() => RemoveWantGame(want.Id, "Game Details")));
            else if (primary != "save") Row("Save to Want to play", MenuGlyphs.Save, "want", Then(() => SaveWantGame(_gd?.Hit, _gdInfo, "Game Details")));
            Row("Choose a cover…", MenuGlyphs.Picture, "cover", () => ChooseWantCover(id), "Artwork");
            if (!GameIds.IsManual(id)) Row("Refresh details", "", "refresh", () => _ = RefreshGd(id));
            if (_gdInfo?.SourceUrl is { } u) Row("Open on IGDB", MenuGlyphs.Open, "igdb", () => WantOpenUrl(u, "www.igdb.com"));
        }
        if (rows.Count == 0) return;
        OpenTvSheet("More actions", GdTitle(), rows, anchor, "game details more", focusKey: focusKey, onCancel: Back, width: Math.Clamp(TvLayoutWidth() - 200, 640, 980), hintColumn: true);
        Log.Info($"Game Details: More actions ({how}): {string.Join(", ", rows.Select(r => r.Key))}");
    }

    // ---------- Remove from Game Shelf ----------

    /// <summary>
    /// v1.48 removes a saved Game Shelf card after a confirmation sheet. Only the launcher's entry goes (with its copied artwork and
    /// controller profile in VN Library): the executable, the game's files and its saves are never touched. Not the same as Remove
    /// from Want to play (a saved game stays saved) or uninstalling in Steam (the launcher never does that). Focus goes to the card
    /// that takes its place (the next one, else the previous one), else Add a game.
    /// </summary>
    private void ConfirmRemoveFromGameShelf(EntryViewModel vm, FrameworkElement anchor, string how)
    {
        if (!GamesActive || SteamViewGame(vm.Id) is not null) return;
        string where = vm.Model.Source == EntrySource.Steam ? $"Steam keeps the game (app {vm.Model.SteamAppId}); nothing is uninstalled."
            : string.IsNullOrWhiteSpace(vm.Model.ExePath) ? "No game files are touched." : $"{vm.Model.ExePath} and its folder stay; saves stay.";
        var rows = new List<SheetRow>
        {
            new(null, false, "Keep it", false, "Keep it (cancel)", () => { }) { Glyph = "", Key = "cancel" },
            new(null, false, "Remove from Game Shelf", false, $"Remove {vm.Title} from Game Shelf", () => RemoveFromGameShelf(vm, how)) { Glyph = "", Key = "remove", Primary = true },
        };
        OpenTvSheet($"Remove “{vm.Title}” from Game Shelf?", $"Only the launcher's card goes (its artwork copy and controller settings). {where}", rows, anchor, "game remove", focusKey: "cancel",
            onCancel: () => { if (anchor is { IsVisible: true }) PadNavigator.SetFocus(anchor); QueueTvHints(); }, width: Math.Clamp(TvLayoutWidth() - 240, 640, 900));
    }

    private void RemoveFromGameShelf(EntryViewModel vm, string how)
    {
        var order = _vm.View.Cast<EntryViewModel>().ToList();
        int at = order.IndexOf(vm);
        var next = at < 0 ? null : order.Skip(at + 1).FirstOrDefault() ?? order.Take(at).LastOrDefault();
        bool details = GsDetailsOpen;
        if (details) CloseGsDetails("removed", refocus: false);
        RemoveGame(vm, how);
        SaveGameShelf("removed from Game Shelf"); // a Want to play link to it is cleared there; the saved game stays saved
        GameWantChanged?.Invoke();
        RefreshTvLists("game removed");
        Dispatcher.BeginInvoke(() =>
        {
            if (GsPageShown) { RebuildGsKeepFocus(); return; }
            if (next is not null && _vm.Entries.Contains(next)) { _vm.Selected = next; FocusTvGame(next, "cover"); }
            else if (_gsAddButton is { IsVisible: true }) PadNavigator.SetFocus(_gsAddButton);
            else EnsureTvFocus();
            Log.Info($"Game Shelf: after removing '{vm}', focus {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    // ---------- Read more ----------

    private void OpenGdRead(string how)
    {
        if (_gdReadHost is null) return;
        _gdReadOpener = PadNavigator.FocusOf(this) as FrameworkElement; // v1.74.1 B returns here
        _gdReadScroll!.ScrollToTop();
        _gdReadHost.Visibility = Visibility.Visible;
        if (Animate) PanelEntrance(_gdReadHost, 150, 10);
        Log.Info($"Game Details: Read more ({how}), {_gdReadText!.Text.Length} chars");
        QueueTvHints();
    }

    private bool CloseGdRead(string? how)
    {
        if (!GdReadOpen) return false;
        _gdReadHost!.Visibility = Visibility.Collapsed;
        var opener = _gdReadOpener; _gdReadOpener = null;
        if (how is not null)
        {
            // v1.74.1 the control that opened it (Read more, or what had focus at Y); Read more when that is gone
            if (opener is { IsVisible: true, Focusable: true } && _gdRoot!.IsAncestorOf(opener) && !_gdReadHost.IsAncestorOf(opener)) PadNavigator.SetFocus(opener);
            else FocusGdAction("gda-read");
            QueueTvHints();
        }
        return true;
    }

    // ---------- screenshots ----------

    private void BuildGdShots(GameInfo? info)
    {
        _gdShots!.Children.Clear();
        var official = info?.Shots.Select(s => s.File).OfType<string>().Where(f => S.Paths.ResolveArt(f) is { } p && File.Exists(p)).ToList() ?? new();
        var ge = GdEntry();
        bool saved = ge is not null && SteamViewGame(ge.Id) is null;
        var mine = ge?.Personal.Select(p => p.Path).Where(File.Exists).ToList() ?? new();
        var artItems = saved ? MyArt.For(ArtOwner(ge!)).Where(a => S.Paths.ResolveArt(a.File) is { } ap && File.Exists(ap)).ToList() : new();
        // the first tab with pictures until the user picks one (the catalog's screenshots may still be loading on the first render)
        if (!_gdSrcChosen || _gdSrc is null) _gdSrc = official.Count > 0 || _gdInfo is null && GdId() is not null ? ShotSource.Vndb : mine.Count > 0 ? ShotSource.Mine : artItems.Count > 0 ? ShotSource.Art : ShotSource.Vndb;
        if (_gdSrc == ShotSource.Art && !saved) _gdSrc = ShotSource.Vndb;
        _gdArtItems = _gdSrc == ShotSource.Art ? artItems : new();
        _gdShotFiles = _gdSrc switch { ShotSource.Mine => mine, ShotSource.Art => artItems.Select(a => S.Paths.ResolveArt(a.File)!).ToList(), _ => official };
        _gdShotTurns = _gdSrc == ShotSource.Art && ge is not null ? artItems.Select(a => MyArtTurn(ge.Id, a.File)).ToList() : new(); // v1.62
        BuildGdTabs(official.Count, ge is null ? -1 : mine.Count, saved ? artItems.Count : -1, info is null ? "Official" : GameIds.SourceName(info.Id));
        int n = _gdShotFiles.Count;
        for (int i = 0; i < n; i++)
        {
            int idx = i;
            var fill = new Border();
            var img = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var face = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = DiscoverFaceBrush, Child = new Grid { Children = { fill, img } } };
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "gdshot", Width = 200, Height = 112, Margin = new Thickness(0, 0, GdThumbGap, 0), Content = face, DataContext = idx };
            AutomationProperties.SetName(b, _gdSrc == ShotSource.Art ? $"My Artwork {i + 1} of {n}" : _gdSrc == ShotSource.Mine ? $"My screenshot {i + 1} of {n}" : $"Screenshot {i + 1} of {n}");
            // the mouse: a click picks it, a second click opens it; the controller: focus picks it, A opens it (My Artwork: its actions)
            b.Click += (_, _) => { SelectGdShot(idx, focus: true); if (_gdSrc == ShotSource.Art) OpenGdArtViewer(idx); else OpenGdBig(idx, "thumbnail"); }; // v1.56 My Artwork: the full-screen viewer
            b.GotFocus += (_, _) => { if (_gdShotIdx != idx) SelectGdShot(idx, focus: false); RevealGdThumb(b); QueueTvHints(); };
            _gdShots.Children.Add(b);
            LoadGdShot(_gdShotFiles[i], 480, (bmp, edges) => { img.Source = bmp; fill.Background = EdgeFill(edges); }, _gdShotTurns.ElementAtOrDefault(i));
        }
        if (n > 0) Log.Info($"Game Details: {ShotSourceName(_gdSrc.Value)}: {n} picture(s){(info is null ? "" : $" for {info.Id} ({info.Shots.Count} listed)")}");
        SelectGdShot(n == 0 ? -1 : Math.Clamp(_gdShotIdx, 0, n - 1), focus: false);
    }

    private static Brush? EdgeFill((Color Top, Color Bottom, Color Left, Color Right)? e) => e is not { } c ? null
        : new LinearGradientBrush(new GradientStopCollection { new(c.Top, 0), new(Mid(c.Left, c.Right), 0.5), new(c.Bottom, 1) }, new Point(0, 0), new Point(0, 1));

    private static Color Mid(Color a, Color b) => Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    private List<int> _gdShotTurns = new();

    private void LoadGdShot(string rel, int width, Action<BitmapSource?, (Color, Color, Color, Color)?> done, int turn = 0)
    {
        var path = S.Paths.ResolveArt(rel);
        if (path is null || !File.Exists(path)) { done(null, null); return; }
        int ver = _gdVer;
        _ = Task.Run(() =>
        {
            var bmp = turn != 0 ? Art.LoadTurned(path, width, turn) : Art.LoadUpTo(path, width);
            return (bmp, bmp is null ? ((Color, Color, Color, Color)?)null : ArtEdges.All(bmp));
        }).ContinueWith(t =>
        {
            if (ver == _gdVer && GsDetailsOpen && t.IsCompletedSuccessfully) done(t.Result.bmp, t.Result.Item2);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The large screenshot and the counter follow the selected thumbnail.</summary>
    private void SelectGdShot(int index, bool focus)
    {
        int n = _gdShotFiles.Count;
        if (n == 0 || index < 0)
        {
            _gdShotIdx = -1;
            _gdBoxImg!.Source = null; _gdBoxFill!.Background = null;
            _gdShotCount!.Text = "";
            _gdShotsNote!.Text = _gdSrc switch
            {
                ShotSource.Mine => "No screenshots of your own yet. Screenshots you take in the game (Steam's F12 or VN Library's capture key) appear here.",
                ShotSource.Art => "No artwork kept for this game yet. Save a background or a picture you found to My Artwork (Game menu › Artwork) and it appears here.",
                _ => _gdInfo is null ? (GdId() is null ? "No screenshots yet: match the game to the catalog." : "Getting the details…") : "No screenshots saved for this game.",
            };
            _gdShotsNote.Visibility = Visibility.Visible;
            return;
        }
        _gdShotIdx = Math.Clamp(index, 0, n - 1);
        _gdShotCount!.Text = $"{_gdShotIdx + 1} / {n}";
        AutomationProperties.SetName(_gdShotCount, $"Screenshot {_gdShotIdx + 1} of {n}");
        _gdShotsNote!.Visibility = Visibility.Collapsed;
        var buttons = _gdShots!.Children.OfType<Button>().ToList();
        // v1.50 the selected thumbnail is marked by the card's own "selected" outline, which the white focus ring replaces while that
        // thumbnail has focus: one outline at a time (before, an accent border inside the content stacked with the ring)
        for (int i = 0; i < buttons.Count; i++) AutomationProperties.SetItemStatus(buttons[i], i == _gdShotIdx ? "selected" : "");
        if (focus && _gdShotIdx < buttons.Count) { PadNavigator.SetFocus(buttons[_gdShotIdx]); RevealGdThumb(buttons[_gdShotIdx]); }
        double scale = VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1);
        int decode = (int)Math.Clamp((_gdBoxButton!.ActualWidth > 0 ? _gdBoxButton.ActualWidth : 1000) * scale, 960, 2560);
        int pick = _gdShotIdx;
        LoadGdShot(_gdShotFiles[pick], decode, turn: _gdShotTurns.ElementAtOrDefault(pick), done: (bmp, edges) =>
        {
            if (pick != _gdShotIdx) return;
            _gdBoxImg!.Source = bmp; _gdBoxFill!.Background = EdgeFill(edges);
            if (bmp is not null && DebugHooks) Log.Info($"Game Details: screenshot {pick + 1} / {n} {bmp.PixelWidth}x{bmp.PixelHeight} shown whole (Uniform) in {_gdBoxButton.ActualWidth:0}x{_gdBoxButton.ActualHeight:0}");
        });
    }

    private void RevealGdThumb(FrameworkElement b)
    {
        if (_gdShotScroll is null) return;
        try
        {
            double x = b.TranslatePoint(new Point(0, 0), _gdShots!).X, view = _gdShotScroll.ViewportWidth, at = _gdShotScroll.HorizontalOffset;
            if (x < at) _gdShotScroll.ScrollToHorizontalOffset(Math.Max(0, x - 12));
            else if (x + b.ActualWidth + 24 > at + view) _gdShotScroll.ScrollToHorizontalOffset(x + b.ActualWidth + 24 - view);
        }
        catch (InvalidOperationException) { }
    }

    private void OpenGdBig(int index, string how)
    {
        if (_gdShotFiles.Count == 0) return;
        _gdShotIdx = Math.Clamp(index, 0, _gdShotFiles.Count - 1);
        _gdBigHost!.Visibility = Visibility.Visible;
        ShowGdBig();
        Log.Info($"Game Details: screenshot viewer {_gdShotIdx + 1} / {_gdShotFiles.Count} ({how})");
        QueueTvHints();
    }

    private void ShowGdBig()
    {
        int n = _gdShotFiles.Count, i = _gdShotIdx;
        _gdBigCount!.Text = $"{i + 1} / {n}";
        _gdBigPrev!.Opacity = i > 0 ? 1 : 0.25; _gdBigNext!.Opacity = i < n - 1 ? 1 : 0.25;
        AutomationProperties.SetItemStatus(_gdBigPrev, i > 0 ? "" : "disabled"); AutomationProperties.SetItemStatus(_gdBigNext, i < n - 1 ? "" : "disabled");
        LoadGdShot(_gdShotFiles[i], 3840, turn: _gdShotTurns.ElementAtOrDefault(i), done: (bmp, _) => { if (i == _gdShotIdx && GdBigOpen) { _gdBig!.Source = bmp; if (bmp is not null) Log.Info($"Game Details: viewer shows {i + 1} / {n} whole: {bmp.PixelWidth}x{bmp.PixelHeight} (aspect {bmp.PixelWidth / (double)bmp.PixelHeight:0.00}, Uniform)"); } });
    }

    private void StepGdBig(int dir, string how)
    {
        int to = _gdShotIdx + dir;
        if (!GdBigOpen || to < 0 || to >= _gdShotFiles.Count) { Log.Info($"Game Details: viewer {how} at the {(dir < 0 ? "first" : "last")} screenshot"); return; }
        _gdShotIdx = to;
        SelectGdShot(to, focus: true);
        ShowGdBig();
        Cue(UiCue.Navigate, "screenshot");
    }

    private bool CloseGdBig(string? how)
    {
        if (_gdBigHost is not { Visibility: Visibility.Visible }) return false;
        _gdBigHost.Visibility = Visibility.Collapsed;
        _gdBig!.Source = null;
        if (how is not null)
        {
            if (_gdShots!.Children.OfType<Button>().ElementAtOrDefault(_gdShotIdx) is { } b) { PadNavigator.SetFocus(b); RevealGdThumb(b); }
            QueueTvHints();
        }
        return true;
    }

    // ---------- the backdrop ----------

    /// <summary>
    /// The page's background: the library game's own background or banner, else the catalog's first screenshot. Covers the page when
    /// that enlarges it moderately (<see cref="GameArtRules.BackdropCovers"/>); otherwise drawn whole at a moderate size with its edges
    /// fading into its own edge colours. Nothing suitable: the neutral page with a faint glow of the cover's colours.
    /// </summary>
    private void ShowGdBackdrop()
    {
        if (_gdBackHost is null || _gd is null) return;
        var entry = GdEntry();
        bool rotation = entry is not null && !BgPreview.ContainsKey(entry.Id) && RotationShown.TryGetValue(entry.Id, out var rotPick) && File.Exists(rotPick.Path); // v1.52 a set picture
        string? file = (entry is not null && BgPreview.TryGetValue(entry.Id, out var pv) ? pv : null) ?? (rotation ? RotationShown[entry!.Id].Path : null) ?? entry?.Model.BackgroundFile ?? entry?.Model.BannerFile; // v1.50 a background being previewed first
        string what = file is not null ? "the game's own background" : "a screenshot";
        file ??= _gdShotFiles.FirstOrDefault();
        var path = S.Paths.ResolveArt(file);
        if (path is null || !File.Exists(path))
        {
            if (_gdBackFor is not null) Log.Info($"Game Details: neutral backdrop for '{GdTitle()}' (no wide artwork or screenshot)");
            _gdBackFor = null; _gdBackImg!.Source = null; _gdBackHost.Opacity = 0; _gdGlow!.Opacity = 0.22;
            return;
        }
        if (_gdBackFor == path) return;
        _gdBackFor = path;
        bool wholeWallpaper = entry is not null && (BgPreview.ContainsKey(entry.Id) || rotation || entry.Model.BackgroundFile is not null); // v1.52 framed ones and set pictures too
        var framing = entry is null ? null : BgPreview.ContainsKey(entry.Id) ? BgPreviewFraming.GetValueOrDefault(entry.Id) : rotation ? RotationShown[entry.Id].Framing : entry.Model.BackgroundFraming;
        int v = ++_gdBackVer;
        double dpi = VisualTreeHelperDpi();
        double pageW = Math.Max(1280, _gdRoot!.ActualWidth * dpi * (_tv ? TvScale.ScaleX : 1)), pageH = Math.Max(720, _gdRoot.ActualHeight * dpi * (_tv ? TvScale.ScaleY : 1));
        _ = Task.Run(() =>
        {
            // v1.50 a screenshot (game UI, text) is a background here: decoded smaller and mildly blurred; the gallery stays sharp
            var bmp = what == "a screenshot" ? Art.LoadSoft(path, (int)Math.Min(1280, Art.PixelSize(path)?.Width ?? 1280), 2) : Art.LoadUpTo(path, (int)Math.Min(2560, pageW));
            return (bmp, bmp is null ? ((Color, Color, Color, Color)?)null : ArtEdges.All(bmp), native: Art.PixelSize(path));
        }).ContinueWith(t =>
        {
            if (v != _gdBackVer || _gdBackFor != path || !GsDetailsOpen || !t.IsCompletedSuccessfully || t.Result.bmp is not { } bmp) return;
            var (nw, nh) = t.Result.native is { } px ? (px.Width, px.Height) : (bmp.PixelWidth, bmp.PixelHeight);
            bool covers = GameArtRules.BackdropCovers(nw, nh, pageW, pageH, maxEnlarge: 2.2);
            _gdWallpaper!.Visibility = wholeWallpaper ? Visibility.Visible : Visibility.Collapsed;
            _gdWallpaper.ForceFit = framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill; // v1.52 the saved framing, as in the scene
            _gdWallpaper.SoftEdges = true;
            _gdWallpaper.Framing = framing;
            _gdWallpaper.Source = wholeWallpaper ? bmp : null;
            _gdBackImg!.Visibility = wholeWallpaper ? Visibility.Collapsed : Visibility.Visible;
            _gdBackImg.Source = wholeWallpaper ? null : bmp;
            if (wholeWallpaper)
            {
                _gdBackFill!.Background = t.Result.Item2 is { } e ? new LinearGradientBrush(new GradientStopCollection
                    { new(e.Item3, 0), new(Mid(e.Item1, e.Item2), 0.5), new(e.Item4, 1) }, new Point(0, 0.5), new Point(1, 0.5)) : null;
            }
            else if (covers)
            {
                _gdBackImg.Stretch = Stretch.UniformToFill; _gdBackImg.Width = _gdBackImg.Height = double.NaN; _gdBackImg.OpacityMask = null; _gdBackFill!.Background = null;
            }
            else
            {
                // drawn whole, at most 2.2× its own pixels, edges fading into a gradient of its edge colours
                double s = Math.Min(Math.Min(pageW / nw, pageH / nh) * 0.92, 2.2) / (dpi * (_tv ? TvScale.ScaleX : 1));
                _gdBackImg.Stretch = Stretch.Uniform; _gdBackImg.Width = nw * s; _gdBackImg.Height = nh * s;
                _gdBackImg.OpacityMask = new RadialGradientBrush(new GradientStopCollection { new(Colors.Black, 0.55), new(Color.FromArgb(0, 0, 0, 0), 1) }) { RadiusX = 0.62, RadiusY = 0.62 };
                _gdBackFill!.Background = t.Result.Item2 is { } e ? new LinearGradientBrush(new GradientStopCollection { new(e.Item3, 0), new(Mid(e.Item1, e.Item2), 0.5), new(e.Item4, 1) }, new Point(0, 0.5), new Point(1, 0.5)) : null;
            }
            _gdGlow!.Opacity = 0;
            _gdBackHost.BeginAnimation(OpacityProperty, Animate ? new System.Windows.Media.Animation.DoubleAnimation(1, Ms(260)) : null);
            if (!Animate) _gdBackHost.Opacity = 1;
            Log.Info($"Game Details: backdrop for '{GdTitle()}' from {what} {nw}x{nh} on {pageW:0}x{pageH:0}: {(covers ? "covers the page" : "drawn whole, edges blended into its colours")}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async Task RefreshGd(string id)
    {
        _vm.SetStatus("Updating the game's details…");
        var entry = GdEntry();
        var info = await GameInfoAsync(id, refresh: true);
        _gdInfo = info ?? _gdInfo;
        if (info is not null && entry is not null)
        {
            // v1.47 a library game takes the fresh details the same way as a match: launch, controller, play history and your own art stay
            try { ApplyGameMatch(entry, info, "Refresh details"); }
            catch (InvalidOperationException ex) { Log.Error("Game Shelf: refresh refused", ex); }
        }
        else _vm.SetStatus(info is null ? "The catalog couldn't be reached. The saved details stay." : $"Updated \"{info.Title}\".");
        if (GsDetailsOpen) { RenderGsDetails(); _ = ResolveGdIgdbAsync(_gdVer, force: true); } // v1.50 the IGDB association is checked again too
    }

    private void ChooseWantCover(string id)
    {
        string? picked;
        if (DebugEnv("VNLIBRARY_DEBUG_PICK_IMAGE") is { Length: > 0 } dbg) picked = dbg == "cancel" ? null : dbg; // verification only
        else if (DebugHooks) { Log.Info("Debug: cover picker cancelled (no real dialog in a test window)"); picked = null; }
        else { var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a cover", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif" }; picked = dlg.ShowDialog(this) == true ? dlg.FileName : null; }
        if (picked is null) return;
        try
        {
            var dir = S.Games.CacheDir(id);
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.EnumerateFiles(dir, "cover.*")) File.Delete(old);
            var dest = Path.Combine(dir, "cover" + Path.GetExtension(picked).ToLowerInvariant());
            File.Copy(picked, dest, true);
            // v1.52 the user's own cover: marked, so a poster tile keeps it (never swapped for a portrait variant)
            File.WriteAllText(Path.Combine(dir, GsCustomCoverMarker), "chosen by hand");
            foreach (var pv in Directory.EnumerateFiles(dir, "cover-portrait.*")) File.Delete(pv);
            var rel = Path.GetRelativePath(S.Paths.Root, dest);
            if (GameWant(id) is { } w) w.CoverFile = rel;
            if (S.Games.ReadInfo(id) is { } info) { info.CoverFile = rel; S.Games.WriteInfo(info); _gdInfo = info; }
            SaveGameShelf("cover chosen");
            Log.Info($"Game Shelf: cover for {id} chosen by hand");
            if (GsDetailsOpen) RenderGsDetails();
        }
        catch (Exception ex) { Log.Error("Game Shelf: cover copy failed", ex); _vm.SetStatus($"Couldn't use that picture: {ex.Message}", error: true); }
    }

    // ---------- link / match ----------

    private async Task GsLinkExecutable(string id, GameHit? hit, string how)
    {
        if (GameWant(id) is null && !GameIds.IsManual(id))
        {
            // linking keeps the game on Want to play too, so it shows as installed there
            var info0 = await GameInfoAsync(id);
            SaveWantGame(hit, info0, $"{how}: link");
        }
        var vm = await LinkWantToExecutable(id, how);
        if (vm is null) return;
        if (GsDetailsOpen) { _gd = new GdSubject { Id = id, EntryId = vm.Id }; RenderGsDetails(); FocusGdAction("gda-play"); }
        else RebuildGsKeepFocus();
    }

    private void OpenGdLinkEntrySheet(string id)
    {
        var anchor = PadNavigator.FocusOf(this) as FrameworkElement ?? _gdActions!;
        var rows = new List<SheetRow>();
        foreach (var vm in GameVms.OrderBy(v => FindMeta(v.Id)?.CatalogId is null ? 0 : 1).ThenBy(v => v.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var target = vm;
            var cat = FindMeta(vm.Id)?.CatalogId;
            rows.Add(new SheetRow(null, false, vm.Title, false, $"Link to {vm.Title}", () => { _ = LinkWantToEntry(id, target, "Details › Link a game in your library").ContinueWith(_ => { if (GsDetailsOpen) { _gd = new GdSubject { Id = id, EntryId = target.Id }; RenderGsDetails(); } }, TaskScheduler.FromCurrentSynchronizationContext()); })
                { Glyph = "", Sub = cat is null ? (EditionLabels.IsGeneric(vm.Edition) ? "Not matched" : vm.Edition) : $"Has {GameIds.SourceName(cat)} details", Key = vm.Id.ToString() });
        }
        OpenTvSheet("Link a game in your library", "The saved game and the library game become one; nothing is added", rows, anchor, "game link entry", width: TvMenuWidth + 120); // v1.46 wider: long titles wrap less
    }

    /// <summary>Match a library game: search with its title (edition left out), pick a result, or enter details by hand.</summary>
    private void StartGsMatch(EntryViewModel vm, string how, string? query = null)
    {
        var q = query ?? GameTitles.SplitEdition(vm.Title).Base;
        AskName("Find in the game catalog", q, "Search", text => _ = ShowGsMatchResults(vm, text, how), () => { if (GsDetailsOpen) FocusGdAction("gda-match"); }, maxLength: 120, freeText: true);
    }

    private async Task ShowGsMatchResults(EntryViewModel vm, string query, string how)
    {
        _vm.SetStatus($"Searching the catalog for “{query}”…");
        var hits = await S.Catalog.SearchAsync(query);
        _vm.SetStatus(hits.Count == 0 ? $"Nothing found for “{query}”." : $"{hits.Count} result(s) for “{query}”.");
        Log.Info($"Game Shelf: match '{vm}' — '{query}' → {string.Join(" | ", hits.Take(8).Select(h => $"{h.Id} {h.Label}"))}");
        var anchor = (GsDetailsOpen ? _gdActions!.Children.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag is "gda-match") : null) ?? (PadNavigator.FocusOf(this) as FrameworkElement) ?? TvRoot;
        var rows = new List<SheetRow>();
        foreach (var h in hits.Take(12))
        {
            var hit = h;
            rows.Add(new SheetRow(null, false, h.Label, false, $"Use {h.Label}", () => _ = ApplyGsMatchFromHit(vm, hit, how))
                { Glyph = MenuGlyphs.Details, Note = Trim(h.Note, 46), Key = h.Id });
        }
        rows.Add(new SheetRow(null, false, "Search again…", false, "Search again", () => StartGsMatch(vm, how, query)) { Glyph = MenuGlyphs.Search, Key = "again" });
        rows.Add(new SheetRow(null, false, "Enter details by hand", false, "Enter details by hand", () => EditGame(vm, EditSection.Details, () => { if (GsDetailsOpen) RenderGsDetails(); })) { Glyph = MenuGlyphs.Edit, Key = "manual", Note = "Title, year, description, cover" });
        OpenTvSheet($"Match “{vm.Title}”", "The executable and launch settings stay as they are", rows, anchor, "game match", width: TvMenuWidth);

        static string Trim(string? s, int n) => s is null ? "" : s.Length <= n ? s : s[..(n - 1)] + "…";
    }

    private async Task ApplyGsMatchFromHit(EntryViewModel vm, GameHit hit, string how)
    {
        _vm.SetStatus($"Getting the details of {hit.Label}…");
        var info = await GameInfoAsync(hit.Id);
        if (info is null) { _vm.SetStatus($"The catalog didn't answer for {hit.Label}. Try again later, or enter the details by hand.", error: true); return; }
        try { ApplyGameMatch(vm, info, how); }
        catch (InvalidOperationException ex) { Log.Error("Game Shelf: match refused", ex); return; }
        if (GsDetailsOpen) { _gd = new GdSubject { Id = info.Id, EntryId = vm.Id }; _gdInfo = info; RenderGsDetails(); }
        else if (GsPageShown) RebuildGsKeepFocus();
    }

    // ---------- input ----------

    private void FocusGdAction(string? tag)
    {
        if (!GsDetailsOpen || GdSeriesOpen || TvSheetOpen || OskOpen || OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return;
        var all = PadNavigator.Collect(_gdRoot!, null).Where(x => x.IsVisible).ToList();
        var target = all.FirstOrDefault(x => x.Tag as string == tag) ?? _gdActions!.Children.OfType<Button>().FirstOrDefault(b => b.IsVisible);
        if (target is null) return;
        PadNavigator.SetFocus(target);
        QueueTvHints();
    }

    private void HandleGsDetailsPad(NavCommand cmd)
    {
        if (GdSeriesOpen) { HandleGdSeriesPad(cmd); return; } // v1.49
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inside = f is not null && _gdRoot!.IsAncestorOf(f) && f.IsVisible;
        if (GdBigOpen)
        {
            switch (cmd)
            {
                case NavCommand.Back or NavCommand.Accept: CloseGdBig(cmd.ToString()); break;
                case NavCommand.Menu: OpenGdShotActions("X"); break; // v1.53 Set as background / Add to rotation
                case NavCommand.Left: StepGdBig(-1, "Left"); break;
                case NavCommand.Right: StepGdBig(1, "Right"); break;
            }
            QueueTvHints();
            return;
        }
        if (GdReadOpen)
        {
            switch (cmd)
            {
                case NavCommand.Back or NavCommand.Accept or NavCommand.Details: CloseGdRead(cmd.ToString()); break;
                // v1.74.1 the shared frame-clock follower (1.45–1.74: an instant 120-unit jump per press and hold repeat)
                case NavCommand.Down: SynUse(_gdReadScroll!, () => GdReadOpen); SynNudgeView(120); break;
                case NavCommand.Up: SynUse(_gdReadScroll!, () => GdReadOpen); SynNudgeView(-120); break;
            }
            return;
        }
        switch (cmd)
        {
            case NavCommand.Back when GdInSeriesMember: ReturnToGdSeries("B"); return; // v1.49 a series title → Series, same card
            case NavCommand.Back: CloseGsDetails("B"); return;
            case NavCommand.PrevTab or NavCommand.NextTab:
                CloseGsDetails("page changed", refocus: false);
                StepTvTab(cmd == NavCommand.NextTab ? 1 : -1, cmd == NavCommand.NextTab ? "RB" : "LB");
                return;
            case NavCommand.Menu:
                OpenGdMoreSheet("X");
                return;
            case NavCommand.Details:
                if (GdDescriptionCut()) OpenGdRead("Y"); // v1.74.1 only when there is more text to read
                else Log.Info("Game Details: Y ignored (the whole description is shown)");
                return;
            case NavCommand.Accept:
                if (inside) PadNavigator.Activate(f!); else FocusGdAction(null);
                return;
        }
        if (!inside) { FocusGdAction(null); return; }
        string tag = f!.Tag as string ?? "";
        var thumbs = _gdShots!.Children.OfType<Button>().ToList();
        var actions = _gdActions!.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
        // the page's own map: actions down the left; Right from them to the selected thumbnail; the strip moves one by one; Up from the
        // strip and the actions' top to Open on IGDB (when there is one)
        if (tag == "gdshot")
        {
            int i = thumbs.IndexOf((Button)f);
            switch (cmd)
            {
                case NavCommand.Left when i > 0: PadNavigator.SetFocus(thumbs[i - 1]); break;
                case NavCommand.Left: if (actions.LastOrDefault() is { } a0) PadNavigator.SetFocus(a0); break; // v1.50 the actions are one row: its right end
                case NavCommand.Right when i < thumbs.Count - 1: PadNavigator.SetFocus(thumbs[i + 1]); break;
                case NavCommand.Up: FocusGdTab(); break; // v1.54 the gallery tabs
            }
        }
        else if (tag.StartsWith("gdtab-", StringComparison.Ordinal))
        {
            var tabs = GdTabButtons();
            int i = tabs.IndexOf((FrameworkElement)f);
            switch (cmd)
            {
                case NavCommand.Left when i > 0: PadNavigator.SetFocus(tabs[i - 1]); break;
                case NavCommand.Left: if (actions.LastOrDefault() is { } a1) PadNavigator.SetFocus(a1); break;
                case NavCommand.Right when i < tabs.Count - 1: PadNavigator.SetFocus(tabs[i + 1]); break;
                case NavCommand.Down: if (thumbs.ElementAtOrDefault(Math.Max(0, _gdShotIdx)) is { } t0) PadNavigator.SetFocus(t0); else FocusGdAction(null); break;
                case NavCommand.Up: if (_gdIgdb!.IsVisible) PadNavigator.SetFocus(_gdIgdb); break;
            }
        }
        else if (tag.StartsWith("gda-", StringComparison.Ordinal) && tag != "gda-igdb")
        {
            int i = actions.IndexOf((Button)f);
            switch (cmd)
            {
                // v1.50 the actions are a row (wrapping onto a second line when long): Left / Right along it, Up / Down between its lines
                case NavCommand.Left when i > 0: PadNavigator.SetFocus(actions[i - 1]); break;
                case NavCommand.Right when i >= 0 && i < actions.Count - 1: PadNavigator.SetFocus(actions[i + 1]); break;
                case NavCommand.Up or NavCommand.Down when GdActionLine(actions, (Button)f, cmd == NavCommand.Up ? -1 : 1) is { } other: PadNavigator.SetFocus(other); break;
                case NavCommand.Up: if (_gdIgdb!.IsVisible) PadNavigator.SetFocus(_gdIgdb); break;
                case NavCommand.Right: if (thumbs.ElementAtOrDefault(Math.Max(0, _gdShotIdx)) is { } t) PadNavigator.SetFocus(t); else if (!FocusGdTab() && _gdIgdb!.IsVisible) PadNavigator.SetFocus(_gdIgdb); break;
            }
        }
        else if (tag == "gda-igdb")
        {
            switch (cmd)
            {
                case NavCommand.Down: if (!FocusGdTab()) { if (thumbs.ElementAtOrDefault(Math.Max(0, _gdShotIdx)) is { } t) PadNavigator.SetFocus(t); else FocusGdAction(null); } break;
                case NavCommand.Left: FocusGdAction(null); break;
            }
        }
        else PadNavigator.Move(_gdRoot!, cmd, null, (_, _) => { }, rowFirst: true);
        if (PadNavigator.FocusOf(this) is FrameworkElement { Tag: "gdshot" } now) RevealGdThumb(now);
        QueueTvHints();
    }

    private bool GsDetailsKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape or Key.Back: HandleGsDetailsPad(NavCommand.Back); return true;
            case Key.PageDown when GdReadOpen: _gdReadScroll!.ScrollToVerticalOffset(_gdReadScroll.VerticalOffset + 300); return true;
            case Key.PageUp when GdReadOpen: _gdReadScroll!.ScrollToVerticalOffset(Math.Max(0, _gdReadScroll.VerticalOffset - 300)); return true;
            case Key.Left when GdBigOpen: StepGdBig(-1, "Left key"); return true;
            case Key.B when GdBigOpen: OpenGdShotActions("B key"); return true; // v1.53
            case Key.Right when GdBigOpen: StepGdBig(1, "Right key"); return true;
            case Key.Home when GdBigOpen: StepGdBig(-_gdShotIdx, "Home"); return true;
            case Key.End when GdBigOpen: StepGdBig(_gdShotFiles.Count - 1 - _gdShotIdx, "End"); return true;
            default: return false;
        }
    }

    private IEnumerable<(string Pad, string Key, string Text, Action Run)> GsDetailsHints()
    {
        Action Cmd(NavCommand c) => () => HandleGsDetailsPad(c);
        if (GdBigOpen)
        {
            yield return ("", "←", "Previous", () => StepGdBig(-1, "hint"));
            yield return ("", "→", "Next", () => StepGdBig(1, "hint"));
            if (GdEntry() is not null && SteamViewGame(GdEntry()!.Id) is null) yield return ("X", "B", "Use as background…", () => OpenGdShotActions("hint")); // v1.53
            yield return ("B", "Esc", "Close picture", Cmd(NavCommand.Back));
            yield break;
        }
        if (GdReadOpen) { yield return ("B", "Esc", "Close", Cmd(NavCommand.Back)); yield break; }
        if (GdSeriesOpen)
        {
            yield return ("A", "Enter", "Details", Cmd(NavCommand.Accept));
            yield return ("B", "Esc", "Back", Cmd(NavCommand.Back));
            yield break;
        }
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        yield return ("A", "Enter", f?.Tag is "gdshot" ? "View" : "Choose", Cmd(NavCommand.Accept));
        yield return ("X", "Menu", "More actions", Cmd(NavCommand.Menu));
        if (GdDescriptionCut()) yield return ("Y", "I", "Read more", Cmd(NavCommand.Details)); // v1.74.1
        yield return ("B", "Esc", GdInSeriesMember ? "Series" : _gdBack is not null ? "My Profile" : "Back", Cmd(NavCommand.Back));
    }
}
