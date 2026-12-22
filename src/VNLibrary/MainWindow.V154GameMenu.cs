using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Games;
using VNLibrary.Core.Models;
using VNLibrary.Core.Saves;
using VNLibrary.Services;
using VNLibrary.ViewModels;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.54 the TV Game menu (X on a title, More actions in the Quick menu and in Game Shelf Details): one two-column panel. v1.83 redesign
/// (the five reference screens): the cover, title and one line of real information (platform or installation, play time, last played)
/// across the top; the five sections on the left, where the shown section keeps a blue marker and its readable label while focus is in
/// the right pane (one white outline only: on the element A will press); the right pane in reference order, grouped under small accent
/// labels (Poster / Background, How it changes, Visibility, Bookmarks, Start / VNDB), with less used actions below under More.
/// <para>Controller: Up / Down move in the active pane; Right or A enters the section; Left leaves ordinary rows (on a ‹ value › row Left /
/// Right change the value, so B is the way back to the sections everywhere); LB / RB switch sections from anywhere; B closes one layer
/// (controls → sections → menu). Keyboard: arrows, Enter, Esc, Ctrl+Tab / Ctrl+Shift+Tab, Page Up / Down. Mouse: click a section or a
/// row; the ‹ › halves of a value row step it; a click outside closes. The right pane scrolls the focused row (with its outline) fully
/// into view above a soft continuation cue, which shows only while more rows are below.</para>
/// </summary>
public partial class MainWindow
{
    private enum GmSec { Artwork, Rotation, Organization, Notes, Settings }
    private static readonly GmSec[] GmOrder = [GmSec.Artwork, GmSec.Rotation, GmSec.Organization, GmSec.Notes, GmSec.Settings];
    private string GmName(GmSec s) => s switch
    {
        GmSec.Artwork => "Artwork", GmSec.Rotation => "Wallpaper rotation", GmSec.Organization => "Organization",
        GmSec.Notes => GamesActive ? "Notes" : "Notes & bookmarks", _ => "Game settings",
    };

    private sealed class GmCtx
    {
        public required EntryViewModel Vm;
        public required FrameworkElement Anchor;
        public required string Part;
        public Guid? RowId;
        public required Action Restore;
        /// <summary>B on the sections goes here instead of closing (opened from the Quick menu's More actions).</summary>
        public Action? Parent;
        /// <summary>Opened from Game Shelf Details (More actions): its catalog actions are offered too.</summary>
        public bool FromGsDetails;
    }

    private Grid? _gm;
    private Border? _gmCard;
    private Image? _gmPoster;
    private TextBlock? _gmTitle, _gmSub;
    private StackPanel? _gmSide, _gmBody, _gmHints;
    private ScrollViewer? _gmScroll;
    private GmCtx? _gmCtx;
    private GmSec _gmSec = GmSec.Artwork;
    private readonly Dictionary<string, Button> _gmControls = new();
    private readonly Dictionary<Button, Action<int>> _gmValues = new();
    /// <summary>v1.83 what each control is ("open", "action", "toggle", "value", "thumb"): the footer names what A does on it.</summary>
    private readonly Dictionary<Button, string> _gmKinds = new();
    private readonly Dictionary<GmSec, string> _gmLastKey = new();
    private ScrollViewer? _gmStrip;
    private bool GameMenuOpen => _gm is { Visibility: Visibility.Visible };
    private static Style? _gmSideStyle, _gmRowStyle;
    /// <summary>v1.83 a layer change (a sub-flow opened or closed) drops controller presses for a moment, so a held or repeated A / B
    /// never acts on the screen that just appeared.</summary>
    private long _gmInputAfter;

    private static readonly Dictionary<string, GmSec> GmKeySection = new()
    {
        ["artwork"] = GmSec.Artwork, ["findbg"] = GmSec.Artwork, ["changebg"] = GmSec.Artwork, ["autobg"] = GmSec.Artwork, ["findposter"] = GmSec.Artwork, ["editposter"] = GmSec.Artwork,
        ["editwp"] = GmSec.Artwork, ["viewwp"] = GmSec.Artwork, ["myart"] = GmSec.Artwork, ["savecur"] = GmSec.Artwork, ["more"] = GmSec.Artwork, ["refreshart"] = GmSec.Artwork,
        ["rotation"] = GmSec.Rotation, ["changeset"] = GmSec.Rotation, ["addwp"] = GmSec.Rotation, ["replaceset"] = GmSec.Rotation, ["effect"] = GmSec.Rotation, ["timer"] = GmSec.Rotation,
        ["open"] = GmSec.Rotation, ["order"] = GmSec.Rotation, ["editset"] = GmSec.Rotation, ["unassign"] = GmSec.Rotation, ["newset"] = GmSec.Rotation, ["resume"] = GmSec.Rotation,
        ["choose"] = GmSec.Rotation, ["saveset"] = GmSec.Rotation,
        ["status"] = GmSec.Organization, ["collections"] = GmSec.Organization, ["tags"] = GmSec.Organization, ["playnext"] = GmSec.Organization, ["hide"] = GmSec.Organization,
        ["pin"] = GmSec.Organization, ["fav"] = GmSec.Organization, ["newcol"] = GmSec.Organization, ["newtag"] = GmSec.Organization, ["managetags"] = GmSec.Organization,
        ["note"] = GmSec.Notes, ["bookmarks"] = GmSec.Notes, ["addmark"] = GmSec.Notes, ["quickmark"] = GmSec.Notes,
        ["play"] = GmSec.Settings, ["details"] = GmSec.Settings, ["edit"] = GmSec.Settings, ["save"] = GmSec.Settings, ["controller"] = GmSec.Settings,
        ["demo"] = GmSec.Settings, ["match"] = GmSec.Settings, ["gsremove"] = GmSec.Settings, ["morelike"] = GmSec.Settings, ["vndb"] = GmSec.Settings,
        ["share"] = GmSec.Settings, ["shots"] = GmSec.Settings, ["tech"] = GmSec.Settings, ["refresh"] = GmSec.Settings, ["want"] = GmSec.Settings, ["igdb"] = GmSec.Settings,
        ["moveshelf"] = GmSec.Settings, ["movewant"] = GmSec.Settings, ["vnremove"] = GmSec.Settings,
    };

    /// <summary>The section an old menu key (or a control key of this menu) belongs to.</summary>
    private static GmSec? GmSectionOf(string? key)
    {
        if (key is null) return null;
        if (GmKeySection.TryGetValue(key, out var s)) return s;
        if (key.StartsWith("col:") || key.StartsWith("tag:") || key.StartsWith('q')) return GmSec.Organization;
        if (key.StartsWith("mark:")) return GmSec.Notes;
        if (key.StartsWith("thumb:")) return GmSec.Rotation;
        return null;
    }

    // ---------- the information line (shared with the Quick menu) ----------

    /// <summary>v1.83 the installation, recorded play time and last played (or the status) in one short line, from the same resolved
    /// entry Details uses: "Local game · 2 h 38 min played · 3 days ago", "Steam · 9 h played · On hold".</summary>
    private string GmMetaLine(EntryViewModel vm, bool quick = false)
    {
        var parts = new List<string>();
        parts.Add(vm.NoCopy ? "Not installed" : vm.IsSteam ? "Steam" : GamesActive ? "PC game" : "Local game");
        if (vm.Model.IsDemo && !GamesActive) parts.Add("Demo");
        if (vm.PlayedText is { } played) parts.Add(played);
        if (quick && vm.HasStatus) parts.Add(vm.StatusText);
        else if (vm.EffectiveLastPlayedUtc is DateTime lp) parts.Add(RelativeTime.Format(lp, DateTime.UtcNow));
        else if (vm.HasStatus) parts.Add(vm.StatusText);
        else if (vm.PlayedText is null) parts.Add("Not played yet");
        return string.Join(" · ", parts);
    }

    /// <summary>v1.83 the menu's colours for the active theme: one readable outline (white on Dark, deep navy on Light) and quiet row fills.</summary>
    private void GmThemeTo(FrameworkElement root)
    {
        bool light = LightChosen;
        root.Resources["GmRingBrush"] = new SolidColorBrush(light ? Color.FromRgb(0x1B, 0x23, 0x30) : Colors.White);
        root.Resources["GmRowFill"] = new SolidColorBrush(light ? Color.FromArgb(0x12, 0x10, 0x18, 0x28) : Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        root.Resources["GmRowFocusFill"] = new SolidColorBrush(light ? Color.FromArgb(0x22, 0x10, 0x18, 0x28) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        root.Resources["GmLineBrush"] = new SolidColorBrush(light ? Color.FromArgb(0x26, 0x10, 0x18, 0x28) : Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
    }

    // ---------- open / close ----------

    /// <summary>Opens (or reopens, after a sub-flow) the Game menu for <paramref name="vm"/>.</summary>
    private void OpenGameMenu(EntryViewModel vm, FrameworkElement anchor, string part, Guid? rowId, string? focusKey = null, GmSec? section = null, bool? focusBody = null, bool fromGsDetails = false, bool resume = false)
    {
        bool reopen = resume && _gmCtx is { } old && old.Vm.Id == vm.Id; // only a sub-flow's way back keeps where B goes (a fresh X never reuses it)
        var parent = reopen ? _gmCtx!.Parent : _tvGameMenuParent;
        bool gsd = fromGsDetails || (reopen && _gmCtx!.FromGsDetails);
        _tvGameMenuParent = null;
        Action restore = gsd ? () => Dispatcher.BeginInvoke(() => { if (GsDetailsOpen) { _gdFocusKey = "gda-more"; RenderGsDetails(); FocusGdAction("gda-more"); } }, DispatcherPriority.Loaded) : TvGameRestore(vm, part, rowId);
        _gmCtx = new GmCtx { Vm = vm, Anchor = anchor, Part = part, RowId = rowId, Restore = restore, Parent = parent, FromGsDetails = gsd };
        if (TvSheetOpen) CloseTvSheet("game menu", null);
        EnsureGameMenu();
        GmThemeTo(_gm!);
        _gmSec = section ?? GmSectionOf(focusKey) ?? (reopen ? _gmSec : GmSec.Artwork);
        _gmPoster!.DataContext = vm;
        _gmTitle!.Text = vm.Title;
        _gmTitle.ToolTip = vm.Title;
        _gmTitle.FontSize = vm.Title.Length > 40 ? 38 : 48;
        _gmSub!.Text = GmMetaLine(vm);
        FitGameMenu();
        bool wasOpen = GameMenuOpen;
        _gm!.Visibility = Visibility.Visible;
        if (!wasOpen && !reopen) Cue(UiCue.Confirm, "game menu opened");
        if (!wasOpen && Animate && !reopen) PanelEntrance(_gmCard!, 150, 14);
        _gmInputAfter = Environment.TickCount64 + 160;
        GmRenderSide();
        GmRenderBody(focusKey);
        bool body = focusBody ?? focusKey is not null;
        _gm.UpdateLayout();
        if (body && GmFocusControl(focusKey)) { }
        else GmFocusSide();
        Log.Info($"Game menu: '{vm.Title}' ({part}{(gsd ? ", Game Shelf Details" : "")}{(parent is not null ? ", from the Quick menu" : "")}) on {GmName(_gmSec)} → {PadNavigator.DescribeFocus(this)}; line '{_gmSub.Text}'");
        QueueTvHints();
    }

    /// <summary>Hides the menu for a sub-flow (it is opened again on its way back); no restore.</summary>
    private void HideGameMenu(string why)
    {
        if (!GameMenuOpen) return;
        _gm!.Visibility = Visibility.Collapsed;
        Log.Info($"Game menu: hidden for {why}");
    }

    /// <summary>B on the sections, a click outside or Esc there: closed, focus back on the title (or the Quick menu row it came from).</summary>
    private void CloseGameMenu(string how)
    {
        if (_gm is null || _gmCtx is not { } ctx) return;
        _gm.Visibility = Visibility.Collapsed;
        _gmCtx = null;
        Log.Info($"Game menu: closed ({how})");
        Cue(UiCue.Back, "game menu closed");
        if (ctx.Parent is { } p) p(); else Dispatcher.BeginInvoke(ctx.Restore, DispatcherPriority.Loaded);
        QueueTvHints();
    }

    /// <summary>A sub-flow's way back: the menu again, on this section and control.</summary>
    private Action GmBack(string key)
    {
        var ctx = _gmCtx!;
        var sec = _gmSec;
        return () => Dispatcher.BeginInvoke(() =>
        {
            if (!_tv) return;
            _gmCtx = ctx;
            OpenGameMenu(ctx.Vm, ctx.Anchor, ctx.Part, ctx.RowId, key, sec, focusBody: true, fromGsDetails: ctx.FromGsDetails, resume: true);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Runs a sub-flow from a control: the menu steps aside first.</summary>
    private void GmGo(string key, Action run)
    {
        _gmLastKey[_gmSec] = key;
        HideGameMenu(key);
        run();
    }

    // ---------- building ----------

    private static Style GmParseStyle(string xaml)
    {
        var ctx = new ParserContext();
        ctx.XmlnsDictionary.Add("", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");
        ctx.XmlnsDictionary.Add("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        return (Style)XamlReader.Parse(xaml, ctx);
    }

    private static void GmEnsureStyles()
    {
        // the section rail: the shown section has the accent marker and a semibold label; the focused one alone has the outline and a fill
        _gmSideStyle ??= GmParseStyle("""
            <Style TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Setter Property="FocusVisualStyle" Value="{x:Null}" />
              <Setter Property="FontSize" Value="28" />
              <Setter Property="MinHeight" Value="74" />
              <Setter Property="Cursor" Value="Hand" />
              <Setter Property="HorizontalContentAlignment" Value="Left" />
              <Setter Property="Foreground" Value="{DynamicResource T_FFEADFD9}" />
              <Setter Property="Template"><Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Grid>
                    <Border x:Name="Bd" CornerRadius="14" Background="Transparent" Padding="40,8,18,8"><ContentPresenter VerticalAlignment="Center" /></Border>
                    <Border x:Name="Mark" Width="5" Height="30" CornerRadius="2.5" Background="{DynamicResource AccentBrush}" HorizontalAlignment="Left" VerticalAlignment="Center" Margin="12,0,0,0" Visibility="Collapsed" IsHitTestVisible="False" />
                    <Border x:Name="Ring" Margin="-5" CornerRadius="18" BorderThickness="3.5" BorderBrush="{DynamicResource GmRingBrush}" Opacity="0" IsHitTestVisible="False" />
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property="Tag" Value="active">
                      <Setter TargetName="Mark" Property="Visibility" Value="Visible" />
                      <Setter Property="Foreground" Value="{DynamicResource T_FFF8F1EC}" />
                      <Setter Property="FontWeight" Value="SemiBold" />
                    </Trigger>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Ring" Property="Opacity" Value="0.35" /></Trigger>
                    <Trigger Property="IsFocused" Value="True">
                      <Setter TargetName="Ring" Property="Opacity" Value="1" />
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource GmRowFocusFill}" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value></Setter>
            </Style>
            """);
        _gmRowStyle ??= GmParseStyle("""
            <Style TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Setter Property="FocusVisualStyle" Value="{x:Null}" />
              <Setter Property="FontSize" Value="27" />
              <Setter Property="MinHeight" Value="76" />
              <Setter Property="Margin" Value="0,0,0,9" />
              <Setter Property="Cursor" Value="Hand" />
              <Setter Property="HorizontalContentAlignment" Value="Stretch" />
              <Setter Property="Foreground" Value="{DynamicResource T_FFF8F1EC}" />
              <Setter Property="Template"><Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Grid>
                    <Border x:Name="Bd" CornerRadius="14" Background="{DynamicResource GmRowFill}" Padding="30,8,28,8"><ContentPresenter VerticalAlignment="Center" /></Border>
                    <Border x:Name="Ring" Margin="-5" CornerRadius="18" BorderThickness="3.5" BorderBrush="{DynamicResource GmRingBrush}" Opacity="0" IsHitTestVisible="False" />
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Ring" Property="Opacity" Value="0.35" /></Trigger>
                    <Trigger Property="IsFocused" Value="True">
                      <Setter TargetName="Ring" Property="Opacity" Value="1" />
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource GmRowFocusFill}" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value></Setter>
            </Style>
            """);
    }

    private void EnsureGameMenu()
    {
        if (_gm is not null) return;
        GmEnsureStyles();
        _gm = new Grid { Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_gm, "Game menu");
        GmThemeTo(_gm);
        var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x06, 0x08, 0x0E)) };
        scrim.MouseLeftButtonDown += (_, e) => { e.Handled = true; CloseGameMenu("click outside"); };
        _gm.Children.Add(scrim);

        _gmPoster = new Image { Width = 112, Height = 160, Stretch = Stretch.UniformToFill };
        _gmPoster.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(EntryViewModel.Cover)));
        RenderOptions.SetBitmapScalingMode(_gmPoster, BitmapScalingMode.HighQuality);
        var posterBox = new Border { Width = 112, Height = 160, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = _gmPoster, VerticalAlignment = VerticalAlignment.Center };
        Controls.RoundClip.SetRadius(posterBox, 8);
        AutomationProperties.SetName(posterBox, "Poster");
        _gmTitle = new TextBlock { FontSize = 48, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, MaxHeight = 112, LineHeight = 54, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
        _gmTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        AutomationProperties.SetName(_gmTitle, "Game menu title");
        _gmSub = new TextBlock { FontSize = 23, Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _gmSub.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        AutomationProperties.SetName(_gmSub, "Game menu information");
        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(36, 0, 0, 0), Children = { _gmTitle, _gmSub } };
        var divider = new Border { Width = 1.5, Margin = new Thickness(36, 30, 0, 30) };
        divider.SetResourceReference(Border.BackgroundProperty, "GmLineBrush");
        var head = new Grid { Margin = new Thickness(0, 0, 0, 52) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(posterBox);
        Grid.SetColumn(divider, 1); head.Children.Add(divider);
        Grid.SetColumn(titleCol, 2); head.Children.Add(titleCol);

        _gmSide = new StackPanel { Margin = new Thickness(6, 6, 6, 6) };
        AutomationProperties.SetName(_gmSide, "Game menu sections");
        _gmBody = new StackPanel { Margin = new Thickness(8, 6, 8, 28) };
        AutomationProperties.SetName(_gmBody, "Game menu controls");
        _gmScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = _gmBody, Margin = new Thickness(50, -6, -8, 0) };
        _gmScroll.ScrollChanged += (_, _) => GmFade();
        _gmScroll.SizeChanged += (_, _) => GmFade();
        var sideHost = new Border { Child = _gmSide, Width = 420, Padding = new Thickness(0, 0, 30, 0) };
        var colLine = new Border { Width = 1.5 };
        colLine.SetResourceReference(Border.BackgroundProperty, "GmLineBrush");
        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.Children.Add(sideHost);
        Grid.SetColumn(colLine, 1); cols.Children.Add(colLine);
        Grid.SetColumn(_gmScroll, 2); cols.Children.Add(_gmScroll);

        _gmHints = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 22, 0, 0) };
        var foot = new Border { Child = _gmHints };
        foot.Name = "GmFoot"; AutomationProperties.SetName(foot, "Game menu hints"); // v1.61.3 verification
        foot.Visibility = ControlGuide ? Visibility.Visible : Visibility.Collapsed; // v1.61.3 hidden from the first frame with Controller hints off

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(head);
        Grid.SetRow(cols, 1); layout.Children.Add(cols);
        Grid.SetRow(foot, 2); layout.Children.Add(foot);
        _gmCard = new Border { CornerRadius = new CornerRadius(30), Padding = new Thickness(64, 44, 64, 30), BorderThickness = new Thickness(1.5), Child = layout,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, LayoutTransform = TvScale };
        _gmCard.SetResourceReference(Border.BackgroundProperty, "T_F51D1518");
        _gmCard.SetResourceReference(Border.BorderBrushProperty, "GmLineBrush");
        _gmCard.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.5, Color = Colors.Black };
        _gmCard.MouseLeftButtonDown += (_, e) => e.Handled = true; // clicks inside never reach the scrim
        AutomationProperties.SetName(_gmCard, "Game menu panel");
        _gm.Children.Add(_gmCard);
        Panel.SetZIndex(_gm, 880);
        Grid.SetRowSpan(_gm, 2);
        TvRoot.Children.Add(_gm);
        TvRoot.SizeChanged += (_, _) => { if (GameMenuOpen) FitGameMenu(); };
    }

    /// <summary>The card fills most of the TV layout (in its own units, like the references: ~93 % × 92 %), the same at every TV UI size.</summary>
    private void FitGameMenu()
    {
        if (_gmCard is null) return;
        double s = Math.Max(0.1, TvScale.ScaleX);
        double w = TvRoot.ActualWidth > 0 ? TvRoot.ActualWidth / s : 1920, h = TvRoot.ActualHeight > 0 ? TvRoot.ActualHeight / s : 1080;
        _gmCard.Width = Math.Clamp(Math.Round(w * 0.933), 1000, 3600); // v1.83 the reference proportions at every TV UI size
        _gmCard.Height = Math.Clamp(Math.Round(h * 0.917), 640, 2000);
    }

    private void GmRenderSide()
    {
        _gmSide!.Children.Clear();
        foreach (var sec in GmOrder)
        {
            var s = sec;
            var label = new TextBlock { Text = GmName(s), TextWrapping = TextWrapping.Wrap };
            var b = new Button { Style = _gmSideStyle, Content = label, Tag = s == _gmSec ? "active" : null, Name = "gmsec_" + s };
            AutomationProperties.SetName(b, $"Section {GmName(s)}{(s == _gmSec ? " (shown)" : "")}");
            b.Click += (_, _) => GmSelect(s, focusSide: true, "click");
            b.GotFocus += (_, _) => GmRenderHints();
            _gmSide.Children.Add(b);
        }
    }

    private Button GmSideButton(GmSec s) => _gmSide!.Children.OfType<Button>().ElementAt(Array.IndexOf(GmOrder, s));

    private void GmSelect(GmSec s, bool focusSide, string how)
    {
        if (_gmCtx is null) return;
        bool changed = s != _gmSec;
        _gmSec = s;
        if (changed)
        {
            GmRenderSide();
            GmRenderBody(null);
            Cue(UiCue.Navigate, "game menu section");
            Log.Info($"Game menu: section {GmName(s)} ({how})");
        }
        _gm!.UpdateLayout();
        if (focusSide) GmFocusSide(); else GmFocusControl(null);
        QueueTvHints();
    }

    private void GmFocusSide()
    {
        var b = GmSideButton(_gmSec);
        PadNavigator.SetFocus(b);
        GmRenderHints();
    }

    /// <summary>The control with this key (else the one used last in this section, else the first).</summary>
    private bool GmFocusControl(string? key)
    {
        Button? target = null;
        if (key is not null) _gmControls.TryGetValue(key, out target);
        if (target is null && _gmLastKey.TryGetValue(_gmSec, out var last)) _gmControls.TryGetValue(last, out target);
        target ??= PadNavigator.Collect(_gmBody!, null).OfType<Button>().FirstOrDefault();
        if (target is null || !target.IsEnabled) target = PadNavigator.Collect(_gmBody!, null).OfType<Button>().FirstOrDefault(b => b.IsEnabled);
        if (target is null) return false;
        PadNavigator.SetFocus(target);
        GmReveal(target);
        GmRenderHints();
        return true;
    }

    /// <summary>v1.83 the cue's height (TV units) at the bottom of the right pane while more rows are below.</summary>
    private const double GmFadeH = 64;

    /// <summary>The focused row with its outline fully in view, above the continuation cue (the first row scrolls the pane to its top, so
    /// the section's title comes back; a strip picture also scrolls the strip sideways).</summary>
    private void GmReveal(FrameworkElement el) => Dispatcher.BeginInvoke(() =>
    {
        if (!el.IsVisible || _gmScroll is null || !_gmBody!.IsAncestorOf(el)) return;
        try
        {
            if (_gmStrip is { } strip && strip.IsAncestorOf(el))
            {
                var sx = el.TransformToAncestor((Visual)strip.Content).Transform(new Point()).X;
                if (sx - 10 < strip.HorizontalOffset) strip.ScrollToHorizontalOffset(Math.Max(0, sx - 10));
                else if (sx + el.ActualWidth + 10 > strip.HorizontalOffset + strip.ViewportWidth) strip.ScrollToHorizontalOffset(sx + el.ActualWidth + 10 - strip.ViewportWidth);
            }
            var first = PadNavigator.Collect(_gmBody, null).OfType<Button>().FirstOrDefault();
            double top = el.TransformToAncestor(_gmBody).Transform(new Point()).Y + _gmBody.Margin.Top - 12;
            double bottom = top + el.ActualHeight + 24;
            double target;
            if (ReferenceEquals(first, el) || (_gmStrip is { } st && st.IsAncestorOf(el) && ReferenceEquals(first?.Parent, el.Parent))) target = 0;
            else
            {
                double view = _gmScroll.ViewportHeight, off = _gmScroll.VerticalOffset, max = _gmScroll.ScrollableHeight;
                target = off;
                if (top < off) target = top;
                else
                {
                    // the cue covers the bottom while anything is below the row; the row ends above it
                    double cue = bottom + 1 < max + view ? GmFadeH : 0;
                    if (bottom > off + view - cue) target = bottom - view + cue;
                }
                target = Math.Clamp(target, 0, max);
            }
            if (Math.Abs(target - _gmScroll.VerticalOffset) > 0.5) _gmScroll.ScrollToVerticalOffset(target);
            GmFade();
        }
        catch (InvalidOperationException) { }
    }, DispatcherPriority.Loaded);

    /// <summary>v1.83 the subtle continuation cue: the pane's bottom fades only while more rows are below.</summary>
    private void GmFade()
    {
        if (_gmScroll is null) return;
        bool more = _gmScroll.ScrollableHeight - _gmScroll.VerticalOffset > 1;
        if (!more) { if (_gmScroll.OpacityMask is not null) _gmScroll.OpacityMask = null; AutomationProperties.SetHelpText(_gmScroll, "no more below"); return; }
        double h = Math.Max(1, _gmScroll.ActualHeight), k = Math.Clamp(1 - GmFadeH / h, 0.5, 0.97);
        _gmScroll.OpacityMask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Black, 0), new(Colors.Black, k), new(Color.FromArgb(0x1C, 0, 0, 0), 1) }, new Point(0, 0), new Point(0, 1));
        AutomationProperties.SetHelpText(_gmScroll, "more below");
    }

    private void GmRenderHints()
    {
        if (_gmHints is null) return;
        _gmHints.Children.Clear();
        // v1.61.3 the footer follows Controller hints (TV Settings › TV Mode): off = no A / B / LB / RB row (the bindings work the same)
        if (_gmHints.Parent is Border gmFoot) Vis(gmFoot, ControlGuide);
        if (!ControlGuide) return;
        bool pad = _tvPadPrompts;
        var focus = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inBody = focus is not null && _gmBody!.IsAncestorOf(focus);
        string kind = inBody && focus is Button fb && _gmKinds.TryGetValue(fb, out var k) ? k : "open";
        void H(string padGlyph, string key, string text, Action run) => _gmHints.Children.Add(HintView(pad && padGlyph.Length > 0 ? padGlyph : key, text, pad && padGlyph.Length > 0, run));
        if (!inBody) H("A", "Enter", "Open", () => HandleGameMenuPad(NavCommand.Accept));
        else switch (kind)
        {
            case "value": H("", "←/→", "Change", () => { }); break;
            case "toggle": H("A", "Enter", "Switch", () => HandleGameMenuPad(NavCommand.Accept)); break;
            case "thumb": H("A", "Enter", "Picture actions", () => HandleGameMenuPad(NavCommand.Accept)); H("", "←/→", "Browse", () => { }); break;
            case "action": H("A", "Enter", "Select", () => HandleGameMenuPad(NavCommand.Accept)); break;
            default: H("A", "Enter", "Open", () => HandleGameMenuPad(NavCommand.Accept)); break;
        }
        H("B", "Esc", inBody ? "Sections" : _gmCtx?.Parent is not null ? "Back" : "Close menu", () => HandleGameMenuPad(NavCommand.Back));
        H("LB", "Ctrl+Shift+Tab", "", () => HandleGameMenuPad(NavCommand.PrevTab));
        H("RB", "Ctrl+Tab", "Sections", () => HandleGameMenuPad(NavCommand.NextTab));
        AutomationProperties.SetHelpText(_gmHints, string.Join(" | ", _gmHints.Children.OfType<FrameworkElement>().Select(AutomationProperties.GetName)));
    }

    // ---------- controls ----------

    private void GmRenderBody(string? keepKey)
    {
        _gmBody!.Children.Clear();
        _gmControls.Clear();
        _gmValues.Clear();
        _gmKinds.Clear();
        _gmStrip = null;
        var ctx = _gmCtx!;
        var vm = ctx.Vm;
        switch (_gmSec)
        {
            case GmSec.Artwork: GmArtwork(vm); break;
            case GmSec.Rotation: GmRotation(vm); break;
            case GmSec.Organization: GmOrganization(vm); break;
            case GmSec.Notes: GmNotes(vm); break;
            default: GmSettings(vm); break;
        }
        _gmScroll!.ScrollToTop();
        Dispatcher.BeginInvoke(GmFade, DispatcherPriority.Loaded);
    }

    /// <summary>Redraws the controls after a change in place; focus stays on the same control.</summary>
    private void GmRefresh(string key)
    {
        if (!GameMenuOpen) return;
        _gmLastKey[_gmSec] = key;
        double offset = _gmScroll!.VerticalOffset;
        double stripOffset = _gmStrip?.HorizontalOffset ?? 0;
        _gmSub!.Text = GmMetaLine(_gmCtx!.Vm);
        GmRenderBody(key);
        _gm!.UpdateLayout();
        _gmScroll.ScrollToVerticalOffset(offset);
        _gmStrip?.ScrollToHorizontalOffset(stripOffset);
        GmFocusControl(key);
    }

    /// <summary>The section's own title and one short line under it.</summary>
    private void GmTitle(string text, string? sub = null)
    {
        var t = new TextBlock { Text = text, FontSize = 44, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        AutomationProperties.SetName(t, "Section title");
        _gmBody!.Children.Add(t);
        if (sub is { Length: > 0 })
        {
            var st = new TextBlock { Text = sub, FontSize = 24, Margin = new Thickness(0, 6, 0, 16), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, MaxHeight = 66 };
            st.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            AutomationProperties.SetName(st, "Section detail");
            _gmBody.Children.Add(st);
        }
    }

    /// <summary>A small, spaced, accent group label ("POSTER", "HOW IT CHANGES").</summary>
    private void GmGroup(string label)
    {
        var spaced = string.Join(" ", label.ToUpperInvariant().ToCharArray()).Replace("   ", " ");
        var t = new TextBlock { Text = spaced, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, _gmBody!.Children.Count <= 2 ? 6 : 20, 0, 12) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        AutomationProperties.SetName(t, "Group " + label);
        _gmBody.Children.Add(t);
    }

    private void GmText(string text, bool muted = true)
    {
        var t = new TextBlock { Text = text, FontSize = 24, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 16) };
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "T_FFEADFD9" : "T_FFF8F1EC");
        _gmBody!.Children.Add(t);
    }

    private Button GmRegister(string key, Button b, string automation, string kind)
    {
        b.Name = "gm_" + new string(key.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        AutomationProperties.SetName(b, automation);
        _gmControls[key] = b;
        _gmKinds[b] = kind;
        b.GotFocus += (_, _) => { _gmLastKey[_gmSec] = key; GmRenderHints(); };
        return b;
    }

    private TextBlock GmIcon(string glyph, bool accent = false)
    {
        var ic = new TextBlock { Text = glyph, FontSize = 27, Width = 38, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 26, 0) };
        ic.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        ic.SetResourceReference(TextBlock.ForegroundProperty, accent ? "AccentBrush" : "T_FFF8F1EC");
        return ic;
    }

    private TextBlock GmNote(string note)
    {
        var nt = new TextBlock { Text = note, FontSize = 22, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right };
        nt.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        return nt;
    }

    /// <summary>An action row: icon, label (with an optional second line), a short note on the right, a chevron when it opens a page.</summary>
    private Button GmAction(string key, string label, string? glyph, Action run, string? note = null, bool opens = false, bool enabled = true, bool primary = false, bool add = true, string? sub = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(glyph is { Length: > 0 } ? GmIcon(glyph, primary) : new Border { Width = 38, Margin = new Thickness(0, 0, 26, 0) });
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var lt = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 720, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal };
        lines.Children.Add(lt);
        if (sub is { Length: > 0 })
        {
            var st = new TextBlock { Text = sub, FontSize = 21, TextWrapping = TextWrapping.Wrap, MaxHeight = 58, TextTrimming = TextTrimming.WordEllipsis, Margin = new Thickness(0, 3, 0, 0) };
            st.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            lines.Children.Add(st);
        }
        Grid.SetColumn(lines, 1); g.Children.Add(lines);
        if (note is { Length: > 0 }) { var nt = GmNote(note); nt.Margin = new Thickness(28, 0, 0, 0); Grid.SetColumn(nt, 2); g.Children.Add(nt); }
        if (opens) { var ch = GmChevron("", 18); Grid.SetColumn(ch, 3); g.Children.Add(ch); }
        var b = new Button { Style = _gmRowStyle, Content = g, IsEnabled = enabled };
        b.Click += (_, _) => { if (!GmInputReady("click")) return; run(); };
        GmRegister(key, b, note is { Length: > 0 } ? $"{label}: {note}" : label, opens ? "open" : "action");
        if (add) _gmBody!.Children.Add(b);
        return b;
    }

    private TextBlock GmChevron(string glyph, double leftMargin)
    {
        var c = new TextBlock { Text = glyph, FontSize = 19, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(leftMargin, 2, 0, 0) };
        c.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        c.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        return c;
    }

    /// <summary>A ‹ value › row: Left / Right (and the ‹ › halves with the mouse) step it; A steps forward. The note sits left of the value.</summary>
    private Button GmValue(string key, string label, string value, Action<int> step, string? note = null, string? glyph = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(glyph is { Length: > 0 } ? GmIcon(glyph) : new Border { Width = 38, Margin = new Thickness(0, 0, 26, 0) });
        var lt = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lt, 1); g.Children.Add(lt);
        if (note is { Length: > 0 }) { var nt = GmNote(note); nt.Margin = new Thickness(28, 0, 6, 0); Grid.SetColumn(nt, 2); g.Children.Add(nt); }
        var prev = GmChevron("", 0); prev.Padding = new Thickness(12, 6, 12, 6); prev.Background = Brushes.Transparent; prev.Cursor = Cursors.Hand;
        var next = GmChevron("", 0); next.Padding = new Thickness(12, 6, 12, 6); next.Background = Brushes.Transparent; next.Cursor = Cursors.Hand;
        var vt = new TextBlock { Text = value, MinWidth = 210, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 28, Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetName(vt, "Value");
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { prev, vt, next } };
        Grid.SetColumn(right, 3); g.Children.Add(right);
        var b = new Button { Style = _gmRowStyle, Content = g };
        prev.MouseLeftButtonUp += (_, e) => { e.Handled = true; PadNavigator.SetFocus(b); step(-1); };
        next.MouseLeftButtonUp += (_, e) => { e.Handled = true; PadNavigator.SetFocus(b); step(1); };
        prev.MouseLeftButtonDown += (_, e) => e.Handled = true;
        next.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.Click += (_, _) => { if (!GmInputReady("click")) return; step(1); };
        GmRegister(key, b, $"{label}: {value}", "value");
        _gmValues[b] = step;
        _gmBody!.Children.Add(b);
        return b;
    }

    /// <summary>An Off / On row with a switch; A (or a click) flips it. The note sits left of the switch.</summary>
    private Button GmToggle(string key, string label, bool on, Action flip, string? note = null, string? glyph = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(glyph is { Length: > 0 } ? GmIcon(glyph) : new Border { Width = 38, Margin = new Thickness(0, 0, 26, 0) });
        var lt = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(lt, 1); g.Children.Add(lt);
        if (note is { Length: > 0 }) { var nt = GmNote(note); nt.Margin = new Thickness(28, 0, 6, 0); Grid.SetColumn(nt, 2); g.Children.Add(nt); }
        // v1.83 the switch keeps its own colours in Light (the Light recolouring would turn the white knob dark): white knob, accent or grey track
        var knob = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Brushes.White, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(5), Tag = "v80keep" };
        var track = new Border { Width = 76, Height = 40, CornerRadius = new CornerRadius(20), Child = knob, Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (on) track.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        else { track.Background = new SolidColorBrush(LightChosen ? Color.FromRgb(0xB4, 0xBC, 0xC8) : Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)); track.Tag = "v80keep"; }
        AutomationProperties.SetName(track, on ? "Switch on" : "Switch off");
        Grid.SetColumn(track, 3); g.Children.Add(track);
        var b = new Button { Style = _gmRowStyle, Content = g };
        b.Click += (_, _) => { if (!GmInputReady("click")) return; flip(); };
        GmRegister(key, b, $"{label}: {(on ? "On" : "Off")}", "toggle");
        _gmBody!.Children.Add(b);
        return b;
    }

    /// <summary>v1.83 a press right after a layer change (a held A from the screen before, a repeat) is dropped.</summary>
    private bool GmInputReady(string how)
    {
        if (Environment.TickCount64 >= _gmInputAfter) return true;
        Log.Info($"Game menu: {how} ignored (just after a layer change)");
        return false;
    }

    // ---------- Artwork ----------

    private void GmArtwork(EntryViewModel vm)
    {
        var ctx = _gmCtx!;
        GmTitle("Artwork", "Poster and background for this game");
        GmGroup("Poster");
        string? coverPath = S.Paths.ResolveArt(vm.Model.CoverFile);
        bool canEdit = coverPath is not null && File.Exists(coverPath);
        bool fallback = !canEdit && S.Paths.ResolveArt(vm.Model.EffectiveCoverFile) is { } fp && File.Exists(fp);
        GmAction("findposter", "Find a poster", "", () => GmGo("findposter", () => OpenPosterFind(vm, ctx.Anchor, GmBack("findposter"))),
            "Covers of this edition, fan art, a file", opens: true);
        GmAction("editposter", "Crop poster", "", () => GmGo("editposter", () => OpenPosterEditor(vm, vm.Model.CoverFile!, "current poster", GmBack("editposter"), saved: GmBack("editposter"))),
            canEdit ? "Frame the cover the library shows" : fallback ? "Automatic cover · find a poster to crop it" : "No poster file yet · find one first", opens: canEdit, enabled: canEdit);
        GmGroup("Background");
        // v1.83.1 view the current picture, then edit it, then replace it (the rows' order is the D-pad order)
        GmAction("viewwp", "View full screen", "", () => GmGo("viewwp", () => OpenWallpaperViewer(vm)), "Rotation pauses · Y hides the interface", opens: true); // v1.55
        GmAction("editwp", "Edit background", "", () => GmGo("editwp", () => OpenEditBackground(vm, GmBack("editwp"))), "Move, zoom, blur", opens: true); // v1.71 / v1.83 shared framing editor
        GmAction("changebg", "Change background", "", () => GmGo("changebg", () => OpenArtSourcePicker(vm, ctx.Anchor, ArtPurpose.Background, GmBack("changebg"))),
            "Screenshots, your files, wallpaper search", opens: true);
        GmGroup("More");
        var cbg = CurrentBackgroundOf(vm);
        GmAction("savecur", "Save to My Artwork", "", () => SaveCurrentBackgroundToMyArtwork(vm, () => GmRefresh("savecur")),
            cbg is not null ? "Keeps the background shown now" : "No custom background now", enabled: cbg is not null);
        GmAction("autobg", "Reset to automatic", "", () => { ResetBgToAutomatic(vm); ShowTvToast("Automatic background", ok: true); GmRefresh("autobg"); },
            string.IsNullOrEmpty(vm.Model.BackgroundFile) ? "Already automatic" : "Removes the custom background", enabled: !string.IsNullOrEmpty(vm.Model.BackgroundFile));
        int mc = MyArtCount(vm);
        GmAction("myart", "My Artwork", "", () => GmGo("myart", () => OpenMyArtwork(vm, ctx.Anchor, GmBack("myart"))), mc > 0 ? $"{mc} kept" : "Pictures you keep for this game", opens: true);
        if (GamesActive && SteamViewGame(vm.Id) is null && vm.Model.SteamAppId is int)
            GmAction("refreshart", "Refresh artwork", "", () => { _ = RefreshGameArtwork(vm, "game menu"); GmRefresh("refreshart"); }, "Steam art again; your choices stay");
        GmAction("artwork", "More artwork settings", "", () => GmGo("artwork", () =>
        {
            if (GamesActive) EditGame(vm, EditSection.Artwork, GmBack("artwork"));
            else { EditEntry(vm, EditSection.Artwork); ReturnToTvMenu(GmBack("artwork"), "Artwork"); }
        }), "Cover and background files", opens: true);
    }

    // ---------- Wallpaper rotation ----------

    private void GmRotation(EntryViewModel vm)
    {
        var ctx = _gmCtx!;
        var set = Rot.SetOf(vm.Id);
        if (set is null)
        {
            GmTitle("Wallpaper rotation", $"No rotation · it shows {(string.IsNullOrEmpty(vm.Model.BackgroundFile) ? "its automatic artwork" : "its own background")}");
            // v1.55 the set this title played last comes back with one action (a single background stops the set, it doesn't forget it)
            var (resume, inferred, removed) = WallpaperSetStore.ResumeCandidate(Rot.Doc, vm.Id, vm.Title);
            if (resume is not null)
            {
                GmAction("resume", $"Resume “{resume.Name}”", MenuGlyphs.Play, () =>
                {
                    Assign(vm.Id, resume, inferred ? "game menu: resume (set named like the title)" : "game menu: resume last set");
                    ShowTvToast($"Resumed “{resume.Name}”", ok: true, sub: $"{resume.Entries.Count} wallpaper{(resume.Entries.Count == 1 ? "" : "s")} · {vm.Title}");
                    GmRefresh("addwp");
                }, $"{resume.Entries.Count} wallpaper{(resume.Entries.Count == 1 ? "" : "s")} · {(inferred ? "named like this game" : "used before")}", primary: true);
            }
            else if (removed) GmText("The set this game used last was deleted.");
            GmAction("addwp", "Add wallpaper", "", () => GmGo("addwp", () => OpenArtSourcePicker(vm, ctx.Anchor, ArtPurpose.Rotation, GmBack("addwp"))),
                "Starts a rotation with one picture", opens: true);
            GmAction("replaceset", "Use a whole set", "", () => GmGo("replaceset", () => OpenReplaceSet(vm, ctx.Anchor, GmBack("replaceset"))),
                "Another game’s set or My Artwork", opens: true);
            GmGroup("More");
            GmAction("choose", "Choose a set", "", () => GmGo("choose", () => OpenRotationSheet(vm, ctx.Anchor, GmBack("choose"))), "Any of your wallpaper sets", opens: true);
            GmAction("newset", "New empty set", "", () => GmGo("newset", () => AskName("New wallpaper set", vm.Title, "Create", name =>
            {
                var s = new WallpaperSet { Name = name.Trim().Length > 0 ? name.Trim() : vm.Title };
                Rot.Doc.Sets.Add(s);
                Assign(vm.Id, s, "game menu: new set");
                Log.Info($"Wallpaper rotation: set “{s.Name}” created from the game menu");
                GmBack("addwp")();
            }, GmBack("newset"), maxLength: 60)), "Name it, then add pictures");
            return;
        }
        int n = set.Entries.Count, skipped = set.Entries.Count(e => e.Skipped);
        string named = string.Equals(set.Name, vm.Title, StringComparison.CurrentCultureIgnoreCase) ? "" : $"“{set.Name}” · ";
        GmTitle("Wallpaper rotation", $"{named}{n} wallpaper{(n == 1 ? "" : "s")}{(skipped > 0 ? $" · {skipped} skipped" : "")}{(Rot.UsedBy(set.Id) > 1 ? $" · used by {Rot.UsedBy(set.Id)} games" : "")}");
        GmThumbs(set, vm);
        GmAction("addwp", "Add wallpaper", "", () => GmGo("addwp", () => OpenArtSourcePicker(vm, ctx.Anchor, ArtPurpose.Rotation, GmBack("addwp"))),
            "Adds one picture: screenshots, files, search", opens: true);
        GmAction("replaceset", "Replace the whole set", "", () => GmGo("replaceset", () => OpenReplaceSet(vm, ctx.Anchor, GmBack("replaceset"))),
            $"Swaps all {n} for another game’s set or My Artwork", opens: true);
        GmGroup("How it changes");
        GmValue("effect", "Effect", WallpaperSetStore.EffectName(set.Effect), d =>
        {
            set.Effect = (RotationEffect)((((int)set.Effect + d) % 3 + 3) % 3);
            Rot.Save();
            Log.Info($"Wallpaper rotation: “{set.Name}” effect → {WallpaperSetStore.EffectName(set.Effect)} (game menu)");
            GmRefresh("effect");
        }, WallpaperSetStore.EffectHelp(set.Effect).Replace("Next picture d", "D").Replace("Next picture f", "F"), "");
        GmValue("timer", "Change every", WallpaperSetStore.IntervalName(set.IntervalSeconds), d =>
        {
            var iv = WallpaperSetStore.Intervals; int at = Math.Max(0, Array.IndexOf(iv, set.IntervalSeconds));
            set.IntervalSeconds = iv[Math.Clamp(at + d, 0, iv.Length - 1)];
            Rot.Save();
            Log.Info($"Wallpaper rotation: “{set.Name}” timer → {WallpaperSetStore.IntervalName(set.IntervalSeconds)} (game menu)");
            if (_rotSubject is Guid sid && Rot.SetOf(sid) == set) { _rotSubject = null; NoteRotationSubject(sid); }
            GmRefresh("timer");
        }, "While the game is selected", "");
        GmToggle("open", "Change on poster focus", set.ChangeOnOpen, () =>
        {
            set.ChangeOnOpen = !set.ChangeOnOpen; Rot.Save();
            Log.Info($"Wallpaper rotation: “{set.Name}” change on poster focus → {(set.ChangeOnOpen ? "on" : "off")} (game menu)");
            GmRefresh("open");
        }, "Next picture each time you come back", "");
        GmValue("order", "Order", set.Order == RotationOrder.Shuffle ? "Shuffle" : "In order", _ =>
        {
            set.Order = set.Order == RotationOrder.Shuffle ? RotationOrder.Ordered : RotationOrder.Shuffle; Rot.Save();
            Log.Info($"Wallpaper rotation: “{set.Name}” order → {set.Order} (game menu)");
            GmRefresh("order");
        }, null, "");
        GmGroup("More");
        int unsaved = SetPicturesNotInMyArt(set, vm);
        GmAction("saveset", "Save set to My Artwork", "", () => SaveSetToMyArtwork(set, vm), // v1.55
            set.Entries.Count == 0 ? "No pictures yet" : unsaved == 0 ? "All of them are in My Artwork" : $"{unsaved} of {set.Entries.Count} not saved yet", enabled: set.Entries.Count > 0);
        GmAction("editset", "Edit set", "", () => GmGo("editset", () => OpenRotationSetSheet(set, vm, ctx.Anchor, GmBack("editset"), null, setBack: GmBack("editset"))),
            "Rename, reorder, frame, remove, delete", opens: true);
        GmAction("changeset", "Choose another set", "", () => GmGo("changeset", () => OpenRotationSheet(vm, ctx.Anchor, GmBack("changeset"))), "Your other wallpaper sets", opens: true);
        GmAction("unassign", "Stop using this set", "", () => { Assign(vm.Id, null, "game menu"); ShowTvToast($"{vm.Title} uses its own background", ok: true); GmRefresh("addwp"); },
            "The set itself is kept");
    }

    /// <summary>The set's pictures as one horizontal strip (the picture on screen now is marked Now, a skipped one Skipped). Left / Right
    /// browse it; A opens the picture's actions (move, frame, skip, remove, save to My Artwork).</summary>
    private void GmThumbs(WallpaperSet set, EntryViewModel vm)
    {
        if (set.Entries.Count == 0) { GmText("No pictures yet. Add wallpaper finds or picks some."); return; }
        var cur = WallpaperSetStore.CurrentOf(set, Rot.Doc.Current.TryGetValue(vm.Id, out var c) ? c : null, Rot.Playable);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 6, 5, 8) };
        double bodyW = Math.Max(700, _gmCard!.Width - 128 - 420 - 2 - 50 - 16);
        const int per = 5; const double gap = 18;
        double tw = Math.Floor((bodyW - 10 - (per - 1) * gap) / per), th = Math.Round(tw * 0.57);
        int i = 0;
        foreach (var e in set.Entries)
        {
            var entry = e; int index = ++i;
            var path = Rot.Resolve(e);
            bool ok = path is not null && File.Exists(path);
            var img = WallThumbImage(e.Framing); // v1.61.2 drawn with the entry's saved turn, crop and framing (as the wallpaper)
            var grid = new Grid { Width = tw, Height = th, Children = { img } };
            if (e.Skipped) grid.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x80, 0x0A, 0x0E, 0x17)), IsHitTestVisible = false });
            if (!ok) grid.Children.Add(new TextBlock { Text = "Missing", Foreground = Brushes.White, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            bool now = cur?.Id == e.Id && !e.Skipped;
            if (now || e.Skipped)
            {
                var badgeText = new TextBlock { Text = now ? "Now" : "Skipped", FontSize = 18, FontWeight = FontWeights.SemiBold };
                var badge = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 2, 11, 4), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = badgeText };
                if (now) { badge.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); badgeText.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush"); }
                else { badge.Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x12, 0x16, 0x20)); badgeText.Foreground = Brushes.White; }
                grid.Children.Add(badge);
            }
            var b = new Button { Style = (Style)FindResource("TvShotFrame"), Content = grid, Margin = new Thickness(0, 0, index < set.Entries.Count ? gap : 0, 0) };
            b.Click += (_, _) => { if (!GmInputReady("click")) return; GmGo("thumb:" + entry.Id.ToString("N"), () => OpenRotationEntrySheet(set, entry, vm, _gmCtx!.Anchor, GmBack("thumb:" + entry.Id.ToString("N")),
                toMenu: k => GmBack(k.StartsWith('e') ? "thumb:" + k[1..] : "addwp")())); };
            GmRegister("thumb:" + e.Id.ToString("N"), b, $"Wallpaper {index} of {set.Entries.Count}{(now ? " (shown now)" : "")}{(e.Skipped ? " (skipped)" : "")}{(e.Width > 0 ? $", {e.Width}×{e.Height}" : "")}", "thumb");
            row.Children.Add(b);
            if (ok) _ = GmLoadThumb(img, path!, (int)(tw * 1.6));
        }
        _gmStrip = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = row, Margin = new Thickness(-5, 0, -5, 10) };
        AutomationProperties.SetName(_gmStrip, "Wallpaper strip");
        _gmBody!.Children.Add(_gmStrip);
    }

    private static async Task GmLoadThumb(Controls.FramedImage img, string path, int width)
    {
        var bmp = await Task.Run(() => Art.LoadUpTo(path, Math.Max(200, width)));
        if (bmp is not null) img.Source = bmp;
    }

    private static async Task GmLoadThumb(Image img, string path, int width)
    {
        var bmp = await Task.Run(() => Art.LoadUpTo(path, Math.Max(200, width)));
        if (bmp is not null) img.Source = bmp;
    }

    /// <summary>v1.55 how many of the set's pictures this title's My Artwork doesn't have yet (same pool file).</summary>
    private int SetPicturesNotInMyArt(WallpaperSet set, EntryViewModel vm)
    {
        static string N(string f) => f.Replace('/', '\\').ToLowerInvariant();
        var have = MyArt.For(ArtOwner(vm)).Select(i => N(i.File)).ToHashSet();
        return set.Entries.Count(e => !have.Contains(N(e.File)));
    }

    /// <summary>v1.55 every picture of the set into this title's My Artwork in one action: the pool files are reused (no copies), pictures
    /// already there are skipped, and the count added is reported. The set's own framing stays with the set entries.</summary>
    private void SaveSetToMyArtwork(WallpaperSet set, EntryViewModel vm, Action? after = null)
    {
        int added = 0, skipped = 0, missing = 0;
        foreach (var e in set.Entries)
        {
            if (!Rot.Available(e)) { missing++; continue; }
            var (_, existed) = MyArt.Add(ArtOwner(vm), e.File, e.Width, e.Height, e.Source ?? $"wallpaper set “{set.Name}”", e.Page);
            if (existed) skipped++; else added++;
        }
        if (added > 0) MyArt.Save();
        Log.Info($"My Artwork: '{vm.Title}' Save set to My Artwork from “{set.Name}”: {added} added, {skipped} already there, {missing} missing ({MyArtCount(vm)} item(s))");
        string msg = added == 0 ? $"All {skipped} picture{(skipped == 1 ? " is" : "s are")} already in My Artwork" : $"{added} picture{(added == 1 ? "" : "s")} added to My Artwork";
        ShowTvToast(msg, ok: missing == 0, sub: $"“{set.Name}”{(skipped > 0 && added > 0 ? $" · {skipped} already there" : "")}{(missing > 0 ? $" · {missing} missing" : "")}");
        _vm.SetStatus($"{msg} for {vm.Title}.");
        if (after is not null) after(); else GmRefresh("saveset"); // v1.56 also from Choose a set › its actions
    }

    // ---------- Organization ----------

    private void GmOrganization(EntryViewModel vm)
    {
        var ctx = _gmCtx!;
        GmTitle("Organization", "Status, collections and where this game shows up");
        {
            // v1.69 Game Shelf too: the same manual status (saved with the game in games.json) under game labels (Playing, Plan to play)
            bool games = GamesActive;
            var all = new List<ReadingStatus?> { null };
            all.AddRange(ReadingStatusText.All.Cast<ReadingStatus?>());
            GmValue("status", "Status", vm.Status is null ? "Not set" : ReadingStatusText.Name(vm.Status, games), d =>
            {
                int at = Math.Max(0, all.IndexOf(vm.Status));
                SetReadingStatus(vm, all[((at + d) % all.Count + all.Count) % all.Count]);
                GmRefresh("status");
            }, "Shown on the poster and in filters", "");
        }
        GmToggle("fav", "Favorite", vm.IsFavorite, () => { ToggleFavorite(vm); GmRefresh("fav"); }, "Star on the poster, top of Favorites", "");
        var mine = _vm.Collections.Items.Where(c => _vm.Collections.Contains(c.Id, vm.Id)).Select(c => c.Name).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        string colNote = mine.Count == 0 ? "Not in a collection" : mine.Count <= 2 ? string.Join(", ", mine) : $"{mine[0]}, {mine[1]} +{mine.Count - 2}";
        GmAction("collections", "Collections", "", () => GmGo("collections", () => OpenTvGameCollections(vm, ctx.Anchor, ctx.Part, ctx.RowId, back: GmBack("collections"))), colNote, opens: true);
        int queued = _queue.IndexOf(vm.Id);
        GmToggle("playnext", "Play Next", queued >= 0, () => { TogglePlayNext(vm, "TV game menu"); GmRefresh("playnext"); },
            queued >= 0 ? $"#{queued + 1} of {_queue.Count} · in the queue on Continue" : "Keep it in the queue on Continue", "");
        if (ctx.RowId is Guid qid && queued >= 0 && TvQueueRows(qid, vm.Title).ToList() is { Count: > 0 } qrows)
            foreach (var r in qrows) GmAction(r.Key ?? "q" + r.Label, r.Label, r.Glyph, () => GmGo(r.Key ?? "q", r.Choose), r.Note, enabled: r.Enabled);
        GmGroup("Visibility");
        GmToggle("hide", "Hide from Library", vm.Model.HiddenInLibrary, () => SetHiddenInLibrary(vm, !vm.Model.HiddenInLibrary, "game menu"),
            "Still in collections, search and Continue", "");
        GmGroup("More");
        GmToggle("pin", "Pinned to top", vm.IsPinned, () => { TogglePin(vm); GmRefresh("pin"); }, "First on the Library shelf", "");
        foreach (var t in _vm.Tags.Sorted)
        {
            var id = t.Id;
            GmToggle("tag:" + id.ToString("N"), "#" + t.Name, _vm.Tags.Has(id, vm.Id), () => { ToggleTag(id, vm); GmRefresh("tag:" + id.ToString("N")); }, "Your tag", "");
        }
        GmAction("newtag", "New tag", "", () => GmGo("newtag", () => NewTag(vm, GmBack("newtag"))), "Your own label, kept on this PC");
        if (_vm.Tags.Items.Count > 0) GmAction("managetags", "Rename or delete a tag", "", () => GmGo("managetags", () => OpenTvManageTags(GmBack("managetags"))), opens: true);
    }

    /// <summary>v1.83 Hide from Library: left out of All games (kept in collections, search and Continue). The menu stays on the switch.</summary>
    private void SetHiddenInLibrary(EntryViewModel target, bool hidden, string how)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return;
        vm.Model.HiddenInLibrary = hidden;
        vm.Refresh();
        _vm.OnEntryChanged();
        SaveLibrary();
        Log.Info($"Hide from Library: '{vm.Title}' {(hidden ? "hidden" : "shown again")} ({how})");
        ShowTvToast(hidden ? "Hidden from Library" : "Shown in Library again", ok: true, sub: hidden ? $"{vm.Title} · still in collections and search" : vm.Title);
        GmRefresh("hide");
    }

    // ---------- Notes & bookmarks ----------

    private void GmNotes(EntryViewModel vm)
    {
        var ctx = _gmCtx!;
        GmTitle(GmName(GmSec.Notes), "Where you left off, in your own words");
        if (vm.HasNote)
        {
            var text = (vm.Model.ReadingNote ?? "").Replace("\r\n", " ").Replace('\n', ' ');
            GmAction("note", text.Length > 220 ? text[..220].TrimEnd() + "…" : text, "", () => GmEditNote(vm), "Edit", opens: true);
        }
        else
            GmAction("note", "Add a note…", "", () => GmEditNote(vm), _tvPadPrompts ? "Type with the on-screen keyboard" : "Type with your keyboard");
        if (GamesActive) return;
        GmGroup("Bookmarks");
        GmAction("quickmark", "Quick bookmark", "", () => QuickBookmark(vm), "Saves a screenshot and the session time");
        var marks = _marks.Of(vm.Id);
        if (marks.Count == 0) GmText("No bookmarks yet. A quick bookmark needs one press, no typing.");
        var restore = ctx.Restore;
        foreach (var b in marks)
        {
            var id = b.Id;
            string when = (b.UpdatedUtc ?? b.CreatedUtc).ToLocalTime().ToString("d MMM");
            string note = b.Note is { } n ? (n.Length > 40 ? n[..40] + "…" : n).Replace('\n', ' ') : b.Shot is not null ? $"{when} · with screenshot" : when;
            GmAction("mark:" + id.ToString("N"), b.Title, "", () => GmGo("mark:" + id.ToString("N"), () => OpenTvBookmarkPage(vm, id, ctx.Anchor, GmBack("mark:" + id.ToString("N")), restore)), note, opens: true);
        }
        GmAction("addmark", "Bookmark with a title…", "", () => GmGo("addmark", () => AskName("New bookmark: title", "", "Next", title =>
        {
            SaveBookmark(vm, null, title, null);
            var added = _marks.Of(vm.Id).FirstOrDefault();
            if (added is null) { GmBack("addmark")(); return; }
            OpenTvBookmarkPage(vm, added.Id, ctx.Anchor, GmBack("mark:" + added.Id.ToString("N")), restore);
        }, GmBack("addmark"), maxLength: BookmarkSet.MaxTitleLength)), "Name the place yourself");
    }

    /// <summary>v1.83 the note: with the controller the shared TV keyboard; with a physical keyboard or the mouse the note editor (no
    /// on-screen keyboard nobody asked for). Either way the menu comes back on the note row.</summary>
    private void GmEditNote(EntryViewModel vm)
    {
        if (_tvPadPrompts)
        {
            GmGo("note", () => AskName(vm.HasNote ? "Edit note" : "Add a note", vm.Model.ReadingNote ?? "", "Save", text =>
            {
                var note = ReadingNotes.Normalize(text);
                if (_vm.Entries.FirstOrDefault(x => x.Id == vm.Id) is { } live && note != live.Model.ReadingNote)
                {
                    live.Model.ReadingNote = note;
                    live.Refresh();
                    SaveLibrary();
                    Log.Info($"Note for '{live}' {(note is null ? "removed" : $"saved ({note.Length} characters)")} (TV keyboard)");
                    ShowTvToast(note is null ? "Note removed" : "Note saved", ok: true, sub: live.Title);
                }
                GmBack("note")();
            }, GmBack("note"), maxLength: ReadingNotes.MaxLength, freeText: true));
            return;
        }
        GmGo("note", () => { _noteThen = GmBack("note"); OpenNoteEditor(vm, null); });
    }

    /// <summary>v1.83 Quick bookmark: one press, no typing. The title is the date and recorded play time; a screenshot of the game from its
    /// most recent session (your captures or Steam's) is attached when there is one. The launcher itself is never captured.</summary>
    private void QuickBookmark(EntryViewModel vm)
    {
        var now = DateTime.Now;
        long? played = vm.EffectivePlaySeconds is long s && s > 0 ? s : null;
        var last = vm.EffectiveLastPlayedUtc;
        // a screenshot of this game taken during (or right after) its latest session: within 12 h before the session ended
        var shot = last is DateTime lp ? vm.Personal.Where(p => p.TakenUtc <= lp.AddMinutes(10) && p.TakenUtc >= lp.AddHours(-12) && File.Exists(p.Path)).OrderByDescending(p => p.TakenUtc).FirstOrDefault() : null;
        string title = $"Bookmark {now:d MMM, HH:mm}{(played is long ps ? $" · {PlayTimeText.Duration(TimeSpan.FromSeconds(ps))} played" : "")}";
        var b = _marks.Add(vm.Id, title, null, shot?.Path, played, last);
        if (b is null) { ShowTvToast("Bookmark not saved", ok: false); return; }
        string what = shot is not null && played is not null ? "Screenshot and session time saved" : shot is not null ? "Screenshot saved (no session time recorded)" : played is not null ? "Session time saved · no screenshot from your last session" : "Saved · no screenshot or session time yet";
        Log.Info($"Quick bookmark for '{vm.Title}': '{b.Title}'; shot {(shot is null ? "none" : $"{Path.GetFileName(shot.Path)} ({shot.TakenUtc:u})")}; played {(played is null ? "none" : played + " s")}; last session {(last is null ? "none" : last.Value.ToString("u"))}");
        ShowTvToast("Bookmark added", ok: true, sub: what);
        _vm.SetStatus($"Bookmarked “{b.Title}”.");
        GmRefresh("quickmark");
    }

    // ---------- Game settings ----------

    private void GmSettings(EntryViewModel vm)
    {
        var ctx = _gmCtx!;
        GmTitle("Game settings", "How this game starts and how it is linked");
        string detailsPart = ctx.Part.StartsWith('d') ? "play" : ctx.Part;
        GmGroup("Start");
        string launch = vm.NoCopy ? "Not installed" : vm.IsSteam ? (vm.Model.SteamAppId is int app ? $"Steam AppID {app}" : "Steam") : vm.Model.ExePath is { Length: > 0 } exe ? Path.GetFileName(exe) : "No launch file";
        GmAction("edit", "Launch file and info", "", () => GmGo("edit", () =>
        {
            if (GamesActive) EditGame(vm, EditSection.Details, GmBack("edit"));
            else { EditEntry(vm, EditSection.Details); ReturnToTvMenu(GmBack("edit"), "Launch file and info"); }
        }), $"{launch} · title, description", opens: true);
        if (SteamViewGame(vm.Id) is null)
            GmAction("controller", "Controller", "", () => GmGo("controller", () => OpenTvController(vm, GmBack("controller"))), "Buttons and remapping", opens: true);
        if (!GamesActive)
        {
            GmToggle("demo", "Demo version", vm.Model.IsDemo, () => { ToggleDemo(vm, "TV game menu"); GmRefresh("demo"); },
                vm.Model.IsDemo ? "DEMO ribbon · not counted as owning the full game" : "Off: counted as the full game", "");
            GmGroup("VNDB");
            bool linked = !string.IsNullOrWhiteSpace(vm.Model.VndbId);
            var vback = GmBack("vndb");
            GmAction("vndb", "VNDB link", "", () => GmGo("vndb", () => LinkVndb(vm, () => ReturnToTvMenu(vback, "VNDB link"))),
                linked ? $"{vm.Model.VndbId}{(vm.Model.Vndb?.Title is { Length: > 0 } t ? $" · {t}" : "")}" : "Not linked · search VNDB", opens: true); // v1.67 the correction flow
            GmAction("morelike", "More like this", "", () => { HideGameMenu("morelike"); _gmCtx = null; OpenDiscover(vm.Model.VndbId, "More like this (TV game menu)"); },
                linked ? "Opens Discover with this game" : "Link to VNDB first", opens: linked, enabled: linked);
        }
        else
        {
            GmGroup("Catalog");
            var meta = FindMeta(vm.Id);
            GmAction("match", meta?.CatalogId is null ? "Match to catalog" : "Change catalog match", MenuGlyphs.Search, () => GmGo("match", () => StartGsMatch(vm, "game menu")), "Details, cover, screenshots", opens: true);
            if (ctx.FromGsDetails && GdId() is { } gid)
            {
                if (!GameIds.IsManual(gid)) GmAction("refresh", "Refresh details", "", () => { _ = RefreshGd(gid); GmRefresh("refresh"); });
                var want = GameWant(gid);
                if (want is not null) GmAction("want", "Remove from Want to play", MenuGlyphs.Remove, () => { RemoveWantGame(want.Id, "Game menu"); GmRefresh("want"); }, "The game stays in your library");
                else GmAction("want", "Save to Want to play", MenuGlyphs.Save, () => { SaveWantGame(null, _gdInfo ?? S.Games.ReadInfo(gid), "Game menu"); GmRefresh("want"); });
                if (_gdInfo?.SourceUrl is { } eu) GmAction("igdb", "Open on IGDB", MenuGlyphs.Open, () => WantOpenUrl(eu, "www.igdb.com"));
            }
        }
        GmGroup("More");
        GmAction("share", "Share…", "", () => { HideGameMenu("share"); _gmCtx = null; ShareTitle(vm, null, "TV game menu"); }, "A link for Telegram"); // v1.59
        if (SaveDetection.LocationFor(vm.Model, SteamInstallDirCached, DebugSaveDir) is not null && !GamesActive)
        {
            string note = _saves is { } known && known.Id == vm.Id && known.Summary.Newest is { } nw ? SaveDetection.WhenText(nw, DateTime.Now) : "Date, label, picture";
            GmAction("save", "Newest save", "", () => { HideGameMenu("save"); _gmCtx = null; _tvFocusSaveWhenReady = true; OpenTvDetails(vm, detailsPart, "game menu: Newest save"); FocusTvSaveSection(); }, note);
        }
        GmAction("shots", "Open screenshot folder", "", () => OpenShotsFolder(vm));
        if (!GamesActive) GmAction("tech", "Technical details", "", () => GmGo("tech", () => { ShowDetails(vm); _tvOverlayReturn = GmBack("tech"); }), opens: true);
        if (SteamViewGame(vm.Id) is null)
        {
            // v1.64 a game added to the wrong shelf moves with everything it has (same record: artwork, play time, settings, AppID)
            var other = GamesActive ? Shelf.Vn : Shelf.Games;
            GmAction("moveshelf", $"Move to {ShelfNames.Name(other)}", "", () =>
            {
                HideGameMenu("moveshelf"); _gmCtx = null;
                if (MoveBlocked(vm, other) is null)
                {
                    if (GsDetailsOpen) CloseGsDetails("moved to the other shelf", refocus: false);
                    if (TvDetailsOpen) CloseTvDetails("moved to the other shelf", refocus: false, animate: false);
                }
                MoveEntryToShelf(vm, other, "game menu");
                if (PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true }) EnsureTvFocus();
            }, "Artwork, play time and settings go with it");
        }
        if (!GamesActive && SteamViewGame(vm.Id) is null) // v1.83.1 beside Move to Game Shelf, before Remove from Library
            GmAction("movewant", "Move to Want to read", MenuGlyphs.Save, () => GmGo("movewant", () => ConfirmMoveToWant(vm, ctx.Anchor, GmBack("movewant"))),
                "Same game: install, settings and play time kept", opens: true);
        if (!GamesActive) // v1.70 VN Library's own removal (Game Shelf has Remove from Game Shelf below)
            GmAction("vnremove", "Remove from Library", MenuGlyphs.Remove, () => GmGo("vnremove", () => ConfirmRemoveFromLibrary(vm, ctx.Anchor, "game menu")), "Game files, Steam and saves stay", opens: true);
        if (GamesActive && SteamViewGame(vm.Id) is null)
            GmAction("gsremove", "Remove from Game Shelf", MenuGlyphs.Remove, () => GmGo("gsremove", () => ConfirmRemoveFromGameShelf(vm, ctx.Anchor, "game menu")), "Files and saves stay", opens: true);
    }

    // ---------- input ----------

    /// <summary>Controller (and the keyboard through it) while the menu is open.</summary>
    private bool HandleGameMenuPad(NavCommand cmd)
    {
        if (!GameMenuOpen || _gmCtx is null) return false;
        if (cmd == NavCommand.MenuRepeat) return true; // v1.82.1 a held X never acts here
        if (cmd is NavCommand.Accept or NavCommand.Back && !GmInputReady(cmd.ToString())) return true;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inSide = f is not null && _gmSide!.IsAncestorOf(f);
        bool inBody = f is not null && _gmBody!.IsAncestorOf(f);
        if (!inSide && !inBody) { GmFocusSide(); if (cmd is not NavCommand.Back) return true; inSide = true; }
        cmd = cmd.Plain();
        switch (cmd)
        {
            case NavCommand.PrevTab or NavCommand.NextTab:
            {
                int at = Array.IndexOf(GmOrder, _gmSec), to = Math.Clamp(at + (cmd == NavCommand.NextTab ? 1 : -1), 0, GmOrder.Length - 1);
                if (to != at) GmSelect(GmOrder[to], focusSide: inSide, cmd == NavCommand.NextTab ? "RB" : "LB");
                return true;
            }
            case NavCommand.Back:
                if (inBody) { Cue(UiCue.Back, "game menu: to the sections"); GmFocusSide(); }
                else CloseGameMenu("B");
                QueueTvHints();
                return true;
            case NavCommand.Menu or NavCommand.Details or NavCommand.Window:
                return true;
        }
        if (inSide)
        {
            int at = Array.IndexOf(GmOrder, _gmSec);
            switch (cmd)
            {
                case NavCommand.Up when at > 0: GmSelect(GmOrder[at - 1], focusSide: true, "Up"); break;
                case NavCommand.Down when at < GmOrder.Length - 1: GmSelect(GmOrder[at + 1], focusSide: true, "Down"); break;
                case NavCommand.Right or NavCommand.Accept:
                    if (!GmFocusControl(null)) Log.Info($"Game menu: {GmName(_gmSec)} has no controls");
                    else Cue(UiCue.Navigate, "game menu: into the controls");
                    break;
            }
            QueueTvHints();
            return true;
        }
        // in the controls
        var fb = f as Button;
        if (fb is not null && _gmValues.TryGetValue(fb, out var step) && cmd is NavCommand.Left or NavCommand.Right)
        {
            step(cmd == NavCommand.Right ? 1 : -1);
            return true;
        }
        bool inStrip = fb is not null && _gmStrip is { } strip && strip.IsAncestorOf(fb);
        switch (cmd)
        {
            case NavCommand.Accept:
                if (fb is not null) PadNavigator.Activate(fb);
                return true;
            case NavCommand.Left or NavCommand.Right when inStrip:
            {
                var row = (Panel)((ScrollViewer)_gmStrip!).Content;
                var items = row.Children.OfType<Button>().ToList();
                int i = items.IndexOf(fb!), j = i + (cmd == NavCommand.Right ? 1 : -1);
                if (j >= 0 && j < items.Count) { PadNavigator.SetFocus(items[j]); GmReveal(items[j]); Cue(UiCue.Navigate, "game menu strip"); }
                else if (cmd == NavCommand.Left) { Cue(UiCue.Back, "game menu: to the sections"); GmFocusSide(); }
                GmRenderHints();
                return true;
            }
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
            {
                if (cmd == NavCommand.Left) { Cue(UiCue.Back, "game menu: to the sections"); GmFocusSide(); QueueTvHints(); return true; }
                if (cmd == NavCommand.Right) return true;
                var list = PadNavigator.Collect(_gmBody!, null).OfType<Button>().Where(b => b.IsEnabled && b.IsVisible).ToList();
                // the strip counts as one stop: Up / Down from it go to the rows around it, and into it on the picture used last
                Button? Next()
                {
                    int i = fb is null ? -1 : list.IndexOf(fb);
                    int d = cmd == NavCommand.Down ? 1 : -1;
                    for (int j = i + d; j >= 0 && j < list.Count; j += d)
                    {
                        bool candStrip = _gmStrip is { } s2 && s2.IsAncestorOf(list[j]);
                        if (inStrip && candStrip) continue;
                        if (candStrip)
                        {
                            var key = _gmLastKey.TryGetValue(_gmSec, out var lk) && lk.StartsWith("thumb:") ? lk : null;
                            return key is not null && _gmControls.TryGetValue(key, out var kb) && kb.IsEnabled ? kb : list[j];
                        }
                        return list[j];
                    }
                    return null;
                }
                var moved = Next();
                if (moved is not null) { PadNavigator.SetFocus(moved); GmReveal(moved); Cue(UiCue.Navigate, "game menu move"); }
                else if (cmd == NavCommand.Up) _gmScroll!.ScrollToTop();
                GmRenderHints();
                return true;
            }
        }
        return true;
    }

    /// <summary>Keyboard extras: Ctrl+Tab / Ctrl+Shift+Tab switch sections, Page Up / Page Down scroll the controls.</summary>
    private bool GameMenuKey(KeyEventArgs e)
    {
        if (!GameMenuOpen) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                HandleGameMenuPad(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? NavCommand.PrevTab : NavCommand.NextTab); return true;
            case Key.PageUp: _gmScroll!.ScrollToVerticalOffset(_gmScroll.VerticalOffset - 300); return true;
            case Key.PageDown: _gmScroll!.ScrollToVerticalOffset(_gmScroll.VerticalOffset + 300); return true;
            case Key.Escape or Key.Back: HandleGameMenuPad(NavCommand.Back); return true;
            case Key.Up: HandleGameMenuPad(NavCommand.Up); return true;
            case Key.Down: HandleGameMenuPad(NavCommand.Down); return true;
            case Key.Left: HandleGameMenuPad(NavCommand.Left); return true;
            case Key.Right: HandleGameMenuPad(NavCommand.Right); return true;
            case Key.Enter or Key.Space: HandleGameMenuPad(NavCommand.Accept); return true;
        }
        return false;
    }

    /// <summary>v1.83 verification: the menu's section, the focused element, its outline's place in the pane (and the cue), and the hints.</summary>
    private string DescribeGameMenu()
    {
        if (!GameMenuOpen || _gmCtx is null) return "closed";
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string where = "";
        if (f is not null && _gmBody!.IsAncestorOf(f) && _gmScroll is not null)
        {
            var vr = _gmScroll.TransformToAncestor(this).TransformBounds(new Rect(_gmScroll.RenderSize));
            var br = f.TransformToAncestor(this).TransformBounds(new Rect(-5, -5, f.ActualWidth + 10, f.ActualHeight + 10));
            double cue = _gmScroll.OpacityMask is null ? 0 : GmFadeH * TvScale.ScaleY;
            where = $"; focus {br.Top:0}-{br.Bottom:0} in pane {vr.Top:0}-{vr.Bottom:0} (cue {cue:0}) → {(br.Top >= vr.Top - 0.5 && br.Bottom <= vr.Bottom - cue + 0.5 ? "inside" : "CLIPPED")}";
        }
        int rings = PadNavigator.Collect(_gm!, null).OfType<Button>().Count(b => b.IsFocused);
        var side = _gmSide!.Children.OfType<Button>().Select(b => $"{(b.Tag as string == "active" ? "*" : "")}{(b.IsFocused ? "[F]" : "")}{((TextBlock)b.Content).Text}");
        return $"open '{_gmCtx.Vm.Title}' section {GmName(_gmSec)}; line '{_gmSub!.Text}'; focus {PadNavigator.DescribeFocus(this)} ({(f is Button fb && _gmKinds.TryGetValue(fb, out var k) ? k : f is not null && _gmSide.IsAncestorOf(f) ? "section" : "-")}){where}; focused {rings}; " +
               $"sections [{string.Join(", ", side)}]; more below {_gmScroll!.OpacityMask is not null}; hints {AutomationProperties.GetHelpText(_gmHints!)}; card {_gmCard!.ActualWidth:0}x{_gmCard.ActualHeight:0}";
    }

    // ---------- toast ----------

    private Border? _toast;
    private TextBlock? _toastText, _toastSub, _toastIcon;
    private DispatcherTimer? _toastTimer;

    /// <summary>v1.54 a clear confirmation near the top of the TV screen ("Poster saved", "Already in this rotation"); fades after ~2.6 s.</summary>
    private void ShowTvToast(string text, bool ok = true, string? sub = null)
    {
        Log.Info($"Toast: {text}{(sub is null ? "" : $" ({sub})")}");
        if (!_tv) { _vm.SetStatus(sub is null ? text : $"{text} · {sub}", error: !ok); return; }
        if (_toast is null)
        {
            _toastIcon = new TextBlock { FontSize = 30, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
            _toastIcon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            _toastText = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            _toastSub = new TextBlock { FontSize = 22, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xDF, 0xD9)), Margin = new Thickness(0, 2, 0, 0) };
            _toast = new Border
            {
                CornerRadius = new CornerRadius(22), Padding = new Thickness(30, 16, 36, 18), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 14, 0, 0), BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1D, 0x15, 0x18)), IsHitTestVisible = false,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _toastIcon, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _toastText, _toastSub } } } },
                LayoutTransform = TvScale, Visibility = Visibility.Collapsed,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Direction = 270, Opacity = 0.5, Color = Colors.Black },
            };
            AutomationProperties.SetName(_toast, "Confirmation");
            Panel.SetZIndex(_toast, 990);
            Grid.SetRowSpan(_toast, 2);
            TvRoot.Children.Add(_toast);
        }
        _toastIcon!.Text = ok ? "" : "";
        if (ok) _toastIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); else _toastIcon.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
        if (ok) _toast.SetResourceReference(Border.BorderBrushProperty, "AccentBrush"); else _toast.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
        _toastText!.Text = text;
        _toastSub!.Text = sub ?? "";
        _toastSub.Visibility = sub is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(_toast, sub is null ? text : $"{text} · {sub}");
        _toast.Visibility = Visibility.Visible;
        _toast.BeginAnimation(OpacityProperty, Animate ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) : null);
        if (!Animate) _toast.Opacity = 1;
        _toastTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(2600), DispatcherPriority.Background, (_, _) =>
        {
            _toastTimer!.Stop();
            if (_toast is null) return;
            if (!Animate) { _toast.Visibility = Visibility.Collapsed; return; }
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(320));
            fade.Completed += (_, _) => { if (_toast.Opacity < 0.05) _toast.Visibility = Visibility.Collapsed; };
            _toast.BeginAnimation(OpacityProperty, fade);
        }, Dispatcher);
        _toastTimer.Stop(); _toastTimer.Start();
    }
}
