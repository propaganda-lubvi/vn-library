using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.55 Game menu › Artwork › View current wallpaper (TV Mode, both shelves): the exact background the title shows now — the wallpaper
/// set's current picture with its own framing, else the title's background or automatic artwork, resolved by the same rule as the scene
/// (<see cref="ResolveHeroArt"/>) and drawn with the scene's fit rules — full screen with nothing over it but a small control bar.
/// The rotation is paused while it is open (no timer advance, no "return" advance afterwards). Y (or I / H, or the button) hides every
/// piece of interface and shows it again; B / Esc goes back to the same poster. After 60 seconds without input the usual dark idle
/// screen with the moving clock takes over (whatever the idle setting), and waking it lands on the same card.
/// </summary>
public partial class MainWindow
{
    private Grid? _wv;
    private FramedImage? _wvImg;
    private Border? _wvBar;
    private TextBlock? _wvTitle, _wvInfo;
    private Button? _wvHide, _wvBack;
    private EntryViewModel? _wvFor;
    private bool _wvUiHidden;
    private bool WallpaperViewerOpen => _wv is { Visibility: Visibility.Visible };

    private void EnsureWallpaperViewer()
    {
        if (_wv is not null) return;
        _wv = new Grid { Visibility = Visibility.Collapsed, Background = Brushes.Black, Name = "wvRoot" };
        AutomationProperties.SetName(_wv, "Wallpaper viewer");
        _wvImg = new FramedImage { MaxUpscale = 0, IsHitTestVisible = false, Name = "wvImg" };
        AutomationProperties.SetName(_wvImg, "Current wallpaper");
        _wvTitle = new TextBlock { FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900 };
        _wvInfo = new TextBlock { FontSize = 18, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xDF, 0xD9)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900, Margin = new Thickness(0, 3, 0, 0) };
        Button B(string text, string pad, string key, string tag, Action run)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(PadGlyph(pad, 0.8));
            row.Children.Add(new TextBlock { Text = $"  {text}", VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = $"   {key}", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6, FontSize = 17 });
            var b = new Button { Style = (Style)FindResource("TvButton"), Tag = tag, Height = 58, FontSize = 21, Padding = new Thickness(18, 0, 22, 0), Margin = new Thickness(14, 0, 0, 0), Content = row };
            AutomationProperties.SetName(b, text);
            b.Click += (_, _) => run();
            return b;
        }
        _wvHide = B("Hide interface", "Y", "I", "wvhide", () => SetWallpaperViewerUi(hidden: true, "button"));
        _wvBack = B("Back", "B", "Esc", "wvback", () => CloseWallpaperViewer("Back button"));
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 18, 0), Children = { _wvTitle, _wvInfo } };
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _wvHide, _wvBack } };
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(info); grid.Children.Add(buttons);
        _wvBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 48), Padding = new Thickness(20, 12, 14, 12), CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x12, 0x0D, 0x0F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
            Child = grid, LayoutTransform = TvScale, MinWidth = 900,
        };
        AutomationProperties.SetName(_wvBar, "Wallpaper viewer controls");
        _wv.Children.Add(_wvImg); _wv.Children.Add(_wvBar);
        _wv.MouseLeftButtonUp += (_, e) => { if (_wvUiHidden) { SetWallpaperViewerUi(hidden: false, "click"); e.Handled = true; } };
        Panel.SetZIndex(_wv, 896);
        Grid.SetRowSpan(_wv, 2);
        TvRoot.Children.Add(_wv); // unscaled: the picture covers the real window pixels, as the scene does
    }

    /// <summary>Opens the viewer on what the scene shows for <paramref name="vm"/> now (the Game menu stays behind it, hidden).</summary>
    private void OpenWallpaperViewer(EntryViewModel vm)
    {
        EnsureWallpaperViewer();
        RefreshRotationShown(vm.Id);
        var choice = ResolveHeroArt(vm.Model, S.Paths, S.Screenshots, allowDownload: false, screenshotFallback: true); // v1.71 the scene's own choice
        if (choice.Path is null || choice.Display != HeroDisplay.Wide || !System.IO.File.Exists(choice.Path))
        {
            ShowTvToast("No wallpaper to show", ok: false, sub: $"{vm.Title} has no background picture yet");
            Log.Info($"Wallpaper viewer: '{vm.Title}' has no wide background ({choice.Kind}); not opened");
            if (_gmCtx is not null) GmBack("viewwp")();
            return;
        }
        _wvFor = vm;
        bool custom = choice.Kind == HeroArtKind.Background || IsAutoFramed(vm.Model, choice); // v1.71
        _wvImg!.ForceFit = custom && choice.Framing?.Fit is ArtFit.Fit or ArtFit.Extend ? null : ArtFit.Fill; // the scene's rule (UpdateTvArt)
        _wvImg.SoftEdges = custom;
        _wvImg.Framing = choice.Framing;
        int decode = (int)Math.Min(3840, Math.Max(1920, TvRoot.ActualWidth * VisualTreeHelperDpi()));
        _wvImg.Source = Art.LoadUpTo(choice.Path, decode);
        var set = Rot.SetOf(vm.Id);
        var cur = set is not null && Rot.Doc.Current.TryGetValue(vm.Id, out var cid) ? set.Entries.FirstOrDefault(e => e.Id == cid) : null;
        string what = cur is not null ? $"Picture {set!.Entries.IndexOf(cur) + 1} of {set.Entries.Count} in “{set.Name}” · rotation paused"
            : choice.Kind == HeroArtKind.Background ? "This title's background" : "Automatic artwork";
        _wvTitle!.Text = vm.Title;
        _wvInfo!.Text = (Art.PixelSize(choice.Path) is { } px ? $"{px.Width}×{px.Height} · " : "") + what;
        _wvUiHidden = false;
        _wvBar!.Visibility = Visibility.Visible;
        _wv!.Cursor = null;
        _wv.Visibility = Visibility.Visible;
        _idle?.Input(NowSeconds); // the 60-second count starts now
        PadNavigator.SetFocus(_wvHide!);
        Log.Info($"Wallpaper viewer: opened for '{vm.Title}': {choice.Path} ({choice.Kind}, {(choice.Framing is { } fr ? DescribeBgFraming(fr) : "centred Fill")}){(cur is not null ? $"; {what}" : "")}");
        QueueTvHints();
    }

    private void SetWallpaperViewerUi(bool hidden, string how)
    {
        if (!WallpaperViewerOpen) return;
        _wvUiHidden = hidden;
        _wvBar!.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        _wv!.Cursor = hidden ? Cursors.None : null;
        if (!hidden) PadNavigator.SetFocus(_wvHide!);
        Log.Info($"Wallpaper viewer: interface {(hidden ? "hidden" : "shown")} ({how})");
        QueueTvHints();
    }

    /// <summary>B / Esc: back to the same poster (the Game menu it came from closes; the rotation picks up where it was).</summary>
    private void CloseWallpaperViewer(string how, bool toIdle = false)
    {
        if (!WallpaperViewerOpen) return;
        _wv!.Visibility = Visibility.Collapsed;
        _wvImg!.Source = null;
        var vm = _wvFor; _wvFor = null;
        Log.Info($"Wallpaper viewer: closed ({how}){(toIdle ? "; the idle screen takes over" : "")}; rotation resumes without advancing");
        // v1.83.1 B returns to its opener: Game menu › Artwork › View full screen (the idle screen still closes the menu)
        if (_gmCtx is not null) { if (toIdle) CloseGameMenu("wallpaper viewer"); else GmBack("viewwp")(); }
        else if (vm is not null) Dispatcher.BeginInvoke(() => FocusTvGame(vm, "cover"), DispatcherPriority.Loaded);
        QueueTvHints();
    }

    private bool HandleWallpaperViewerPad(NavCommand cmd)
    {
        if (!WallpaperViewerOpen) return false;
        if (_wvUiHidden)
        {
            if (cmd == NavCommand.Details) SetWallpaperViewerUi(hidden: false, "Y");
            else if (cmd == NavCommand.Back) CloseWallpaperViewer("B");
            return true; // nothing else shows or acts while the picture is shown alone
        }
        switch (cmd)
        {
            case NavCommand.Details: SetWallpaperViewerUi(hidden: true, "Y"); break;
            case NavCommand.Back: CloseWallpaperViewer("B"); break;
            case NavCommand.Accept: if (PadNavigator.FocusOf(this) is Button b && _wvBar!.IsAncestorOf(b)) PadNavigator.Activate(b); else PadNavigator.SetFocus(_wvHide!); break;
            case NavCommand.Left: PadNavigator.SetFocus(_wvHide!); break;
            case NavCommand.Right: PadNavigator.SetFocus(_wvBack!); break;
        }
        QueueTvHints();
        return true;
    }

    private bool WallpaperViewerKey(Key key)
    {
        if (!WallpaperViewerOpen) return false;
        switch (key)
        {
            case Key.I or Key.H: return HandleWallpaperViewerPad(NavCommand.Details);
            case Key.Escape or Key.Back: return HandleWallpaperViewerPad(NavCommand.Back);
            case Key.Enter or Key.Space: return HandleWallpaperViewerPad(NavCommand.Accept);
            case Key.Left: return HandleWallpaperViewerPad(NavCommand.Left);
            case Key.Right: return HandleWallpaperViewerPad(NavCommand.Right);
        }
        return true;
    }
}
