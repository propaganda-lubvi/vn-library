using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.81 Continue's Wallpaper view as a scene (the "Continue, new" reference): the full-screen wallpaper of the lead title; at the lower
/// left its kicker, title, real session line and the Continue / Play and Details actions; at the lower right the other in-progress
/// titles ("Also in progress") and then Play Next (its own labelled section, every queued row in its saved order) as compact rows with
/// small covers, bottom-aligned with the actions. The lists are the existing ones (<see cref="ContinueWallData"/>: recently played, not
/// Finished, not queued; then the queue), so membership and order are unchanged; a Finished title appears only when it is queued again.
/// <list type="bullet">
/// <item>Lead: the first in-progress title (the most recent), else the first Play Next row (then the Play Next section lists the rest).
/// The wallpaper shows the lead (the selection is the lead while the scene shows); a row is focused without changing the scene.</item>
/// <item>Controller (the strip's bindings): A Continue / Play (the launch menu when that setting is on), Y Details, X Game menu, B Back,
/// LB / RB tabs. D-pad: Left / Right between the actions and the rows, Up / Down along the rows, Up from the top to the header.</item>
/// <item>Session line: only recorded data ("Today · 12 min session · 18 h played"); no progress bar or time left (no reliable data).</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private Grid? _v81Scene;
    private StackPanel? _v81Hero, _v81HeroActs, _v81List;
    private TextBlock? _v81Kicker, _v81Title, _v81Line;
    private Button? _v81Play, _v81DetBtn;
    private ScrollViewer? _v81Scroll;
    private readonly List<Button> _v81Rows = new();
    private object? _v81Lead;
    private string? _v81Key;
    private Button? _v81LastRow, _v81LastHero;
    private System.Windows.Threading.DispatcherTimer? _v81ClickTimer;
    private Button? _v81ClickRow;


    // v1.81.2 shorter rows and gaps (92/14 → 80/10, covers 50×72 → 44×64): the list stays bottom-aligned with the actions, so its
    // heading and upper rows sit lower and more of the wallpaper shows above them
    private const double V81ListW = 560, V81RowH = 80, V81RowGap = 10, V81ListMaxH = 600, V81CoverW = 44, V81CoverH = 64;
    // v1.81.3 the whole right-hand block (headings, rows, Play Next) sits this much lower: the last row ends a little below the actions;
    // the list keeps its 12 px inner margin so the focus ring and glow (-11) still fit under the bottom row
    private const double V81ListDrop = 24;
    // v1.81.4 Continue / Details as tall as the Library home's buttons, and the pair this much lower (the list stays put)
    private const double V81BtnH = 64, V81HeroDrop = 10;

    /// <summary>The scene is what Continue shows now.</summary>
    private bool V81SceneOn => _v81Scene is { Visibility: Visibility.Visible } && WallPage == "Continue";
    private bool V81SceneBuilt => _v81Scene is not null && _v81Lead is not null && WallPage == "Continue";

    private bool InV81(FrameworkElement? f) => f is not null && _v81Scene is { Visibility: Visibility.Visible } && _v81Scene.IsAncestorOf(f);

    // ===================================================================================================================== build

    private void V81EnsureScene()
    {
        if (_v81Scene is not null || _wallHost is null) return;
        // left: kicker, title (two lines, smaller before it is ever cut), session line, actions
        // v1.81.4 the kicker uses the theme's accent (AccentBrush, a resource reference: Light / Dark and presets follow), the same blue
        // as the Library home's "IN YOUR LIBRARY" / "FAVORITE" (MtKicker); size and spacing unchanged
        _v81Kicker = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 10) };
        _v81Kicker.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _v81Title = new TextBlock { FontFamily = (FontFamily)FindResource("SerifDisplayFont"), FontWeight = FontWeights.SemiBold, FontSize = 70, LineHeight = 78, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.WordEllipsis, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6) };
        Controls.TitleFit.SetLines(_v81Title, 2);
        Controls.TitleFit.SetMinFontSize(_v81Title, 46);
        AutomationProperties.SetName(_v81Title, "Continue title");
        _v81Line = new TextBlock { FontSize = 25, Margin = new Thickness(2, 6, 0, 22), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xE8, 0xE6)) };
        AutomationProperties.SetName(_v81Line, "Continue session");
        _v81Play = WallBarButton("Continue", "", "v81play", b => V81Act(b, "button"), "Continue");
        _v81DetBtn = WallBarButton("Details", "", "v81det", b => V81Details(b, "button"), "Details");
        _v81Play.Style = (Style)FindResource("TvAccentButton");
        // v1.81.4 the Library home's buttons exactly (MtApplyWall: 64 tall, 24 px text, 30 px padding; WallBarButton's 16 px gap; the same
        // TvAccentButton / TvButton styles, so the same ring and accent glow)
        foreach (var b in new[] { _v81Play, _v81DetBtn }) { b.Height = V81BtnH; b.FontSize = 24; b.Padding = new Thickness(30, 0, 30, 0); b.Margin = new Thickness(0, 0, 16, 0); b.GotFocus += (_, _) => V81Focused(b); }
        _v81HeroActs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 0), Children = { _v81Play, _v81DetBtn } };
        AutomationProperties.SetName(_v81HeroActs, "Continue actions");
        // v1.81.4 the hero block sits V81HeroDrop lower (the list is not moved: it has its own margins); the scene's 34 px bottom margin
        // less the drop still leaves the focus glow (ring -7, glow -11 + blur 12) inside the page
        _v81Hero = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 0, 0, -V81HeroDrop), Children = { _v81Kicker, _v81Title, _v81Line, _v81HeroActs } };
        // a soft shadow keeps the text readable on a bright wallpaper (Light: a pale glow from the recolouring)
        foreach (var t in new[] { _v81Kicker, _v81Title, _v81Line })
            t.Effect = new DropShadowEffect { BlurRadius = t == _v81Title ? 16 : 10, ShadowDepth = 0, Opacity = t == _v81Title ? 0.8 : 1, Color = Color.FromRgb(0x06, 0x08, 0x0E) };
        AutomationProperties.SetName(_v81Hero, "Continue reading");
        // right: the rows (headings inside the list), bottom-aligned with the actions; a long list scrolls
        _v81List = new StackPanel { Margin = new Thickness(12, 12, 12, 12) };
        _v81Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, CanContentScroll = false,
            Content = _v81List, Width = V81ListW + 24, MaxHeight = V81ListMaxH + 24, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -12, -12 - V81ListDrop) };
        AutomationProperties.SetName(_v81Scroll, "Also in progress and Play Next");
        _v81Scroll.PreviewMouseWheel += (_, e) => { _v81Scroll.ScrollToVerticalOffset(_v81Scroll.VerticalOffset - e.Delta * 0.6); e.Handled = true; };
        _v81Scene = new Grid { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 34) };
        _v81Scene.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _v81Scene.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_v81Scroll, 1);
        // v1.81.3 no shade layer behind the rows: the old radial-gradient Border (v1.81) still had ~0x30 alpha where its box ended, so
        // it drew a hard horizontal seam under the cards and a vertical one near the right edge. The cards keep their own translucent
        // background and the headings their drop shadow.
        _v81Scene.Children.Add(_v81Hero);
        _v81Scene.Children.Add(_v81Scroll);
        AutomationProperties.SetName(_v81Scene, "Continue scene");
        _wallHost.Children.Add(_v81Scene);
        _wallHost.SizeChanged += (_, _) => V81FitHero();
    }

    /// <summary>The lead's title column: the page width less the rows and a gap (never under the rows).</summary>
    private void V81FitHero()
    {
        if (_v81Hero is null || _wallHost is null) return;
        double w = _wallHost.ActualWidth;
        if (w <= 0) return;
        double rows = _v81Scroll!.Visibility == Visibility.Visible ? V81ListW + 90 : 0;
        double max = Math.Max(600, Math.Min(1180, w - rows));
        if (Math.Abs(_v81Title!.MaxWidth - max) > 0.5) { _v81Title.MaxWidth = max; _v81Line!.MaxWidth = max; }
    }

    /// <summary>RefreshWall's last step: show (and build when the lists or their facts changed) or hide the scene.</summary>
    private void V81SyncContinue(string why)
    {
        bool on = _tv && WallPage == "Continue" && _wallHost is { Visibility: Visibility.Visible } && !MinChrome && ContinueWallData().Count > 0;
        if (!on)
        {
            if (_v81Scene is { Visibility: Visibility.Visible })
            {
                bool had = _v81Scene.IsKeyboardFocusWithin;
                _v81Scene.Visibility = Visibility.Collapsed;
                _v81Key = null;
                Log.Info($"v1.81 Continue scene: hidden ({why})");
                if (had && WallPage == "Continue" && _wallHost is { Visibility: Visibility.Visible }) Dispatcher.BeginInvoke(() => { if (!TvSheetOpen && !TvDetailsOpen) WallFocusFor(null, "pick"); }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            return;
        }
        V81EnsureScene();
        _wallBody!.Visibility = Visibility.Collapsed; // the strip and its caption give way (their selection logic stays unused)
        if (_v7Sections is not null) _v7Sections.Visibility = Visibility.Collapsed;
        var data = ContinueWallData();
        string key = V81Signature(data);
        bool show = _v81Scene!.Visibility != Visibility.Visible;
        if (key != _v81Key) V81Build(data, key);
        if (show)
        {
            _v81Scene.Visibility = Visibility.Visible;
            Log.Info($"v1.81 Continue scene: shown ({why}): {DescribeV81Continue()}");
        }
        V81Lead(); // the wallpaper is the lead's
    }

    private string V81Signature(List<object> data)
    {
        var now = DateTime.UtcNow;
        var parts = data.Select(o => o switch
        {
            EntryViewModel v => $"e{v.Id:N}|{v.Title}|{V81RowLine(v, now)}|{V81HeroLine(v, now)}",
            PlayNextRowViewModel r => $"q{r.Id:N}|{r.Title}|{r.Entry is null}|{r.CanPlay}|{r.Position}",
            _ => "",
        });
        return string.Join(";", parts) + $"|{GamesActive}|{S.Settings.TvLaunchSheet}";
    }

    private static EntryViewModel? V81Vm(object? o) => o as EntryViewModel ?? (o as PlayNextRowViewModel)?.Entry;

    private void V81Build(List<object> data, string key)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // keep focus on the same thing across a rebuild (a row by its game / queue row, else the same action)
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        object? keepRow = InV81(f) && _v81Rows.Contains(f!) ? f!.DataContext : null;
        string? keepHero = InV81(f) && f!.Tag is "v81play" or "v81det" ? f.Tag as string : null;
        _v81Key = key;
        var now = DateTime.UtcNow;
        var lead = data[0];
        _v81Lead = lead;
        var recent = data.OfType<EntryViewModel>().ToList();
        var queue = data.OfType<PlayNextRowViewModel>().ToList();
        bool leadQueued = lead is PlayNextRowViewModel;
        // the lead
        var lvm = V81Vm(lead);
        string title = lead is PlayNextRowViewModel lr ? lr.Title : ((EntryViewModel)lead).Title;
        _v81Kicker!.Text = string.Join(" ", (leadQueued ? (queue.Count > 1 ? $"PLAY NEXT · 1 OF {queue.Count}" : "PLAY NEXT") : GamesActive ? "CONTINUE PLAYING" : "CONTINUE READING").ToCharArray());
        _v81Title!.Text = title;
        _v81Line!.Text = lvm is null ? (lead as PlayNextRowViewModel)?.StateLabel ?? "" : leadQueued ? WallEntryLine(lvm) : V81HeroLine(lvm, now);
        _v81Line.Visibility = _v81Line.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        bool canPlay = lead is EntryViewModel || lead is PlayNextRowViewModel { CanPlay: true };
        string play = !canPlay ? "Actions" : leadQueued || lvm?.EffectiveLastPlayedUtc is null ? "Play" : "Continue";
        V81SetText(_v81Play!, play);
        foreach (var b in new[] { _v81Play!, _v81DetBtn! }) b.DataContext = lead;
        _v81DetBtn!.IsEnabled = lvm is not null;
        AutomationProperties.SetName(_v81Play, $"{play} {title}");
        AutomationProperties.SetName(_v81DetBtn, $"Details of {title}");
        // the rows: Also in progress (the other recent titles), then Play Next (every queued row; the rest when the lead is queued)
        _v81List!.Children.Clear();
        _v81Rows.Clear();
        var also = recent.Where(v => !ReferenceEquals(v, lead)).ToList();
        var queued = queue.Where(r => !ReferenceEquals(r, lead)).ToList();
        if (also.Count > 0)
        {
            V81Heading(GamesActive ? "ALSO IN PROGRESS" : "ALSO IN PROGRESS", first: true);
            foreach (var v in also) V81AddRow(v, v.Title, V81RowLine(v, now), $"Also in progress: {v.Title}");
        }
        if (queued.Count > 0)
        {
            V81Heading(queue.Count > 1 ? $"PLAY NEXT · {queue.Count}" : "PLAY NEXT", first: also.Count == 0);
            foreach (var r in queued)
                V81AddRow(r, r.Title, r.Entry is { } e ? WallEntryLine(e) : r.StateLabel, $"Play Next {r.Position}: {r.Title}");
        }
        if (_v81Rows.Count > 0) _v81Rows[^1].Margin = new Thickness(0); // the last row ends just below the actions (V81ListDrop)
        _v81Scroll!.Visibility = _v81Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed; // nothing else to show: no section
        _v81Scroll.ScrollToEnd();
        V81FitHero();
        if (LightChosen) V80QueueLightWalk();
        // focus back where it was
        if (keepRow is not null || keepHero is not null)
            Dispatcher.BeginInvoke(() =>
            {
                if (!V81SceneOn || TvSheetOpen || TvDetailsOpen) return;
                Button? t = keepRow is not null ? _v81Rows.FirstOrDefault(b => SameWallItem(b.DataContext, keepRow) || V81Vm(b.DataContext) is { } a && V81Vm(keepRow) is { } k && a.Id == k.Id) : null;
                t ??= keepHero == "v81det" && _v81DetBtn.IsEnabled ? _v81DetBtn : _v81Play;
                PadNavigator.SetFocus(t);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        Log.Info($"v1.81 Continue scene: built in {sw.ElapsedMilliseconds} ms: {DescribeV81Continue()}");
    }

    private static void V81SetText(Button b, string text)
    {
        if (b.Content is StackPanel sp && sp.Children.OfType<TextBlock>().ElementAtOrDefault(1) is { } t) t.Text = text;
    }

    private void V81Heading(string text, bool first)
    {
        var t = new TextBlock { Text = string.Join(" ", text.ToCharArray()), FontSize = 18, FontWeight = FontWeights.SemiBold, Opacity = 0.97, Margin = new Thickness(6, first ? 0 : 10, 0, 8),
            Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xEE, 0xF0)), TextWrapping = TextWrapping.NoWrap,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 1, Color = Color.FromRgb(0x06, 0x08, 0x0E) } };
        AutomationProperties.SetName(t, text);
        _v81List!.Children.Add(t);
    }

    private void V81AddRow(object data, string title, string line, string name)
    {
        var img = new Controls.TileImage { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Controls.TileImage.PictureProperty, new Binding("Cover"));
        var cover = new Border { Width = V81CoverW, Height = V81CoverH, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Child = img, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
        cover.Clip = new RectangleGeometry(new Rect(0, 0, V81CoverW, V81CoverH), 6, 6);
        var tt = new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Foreground = Brushes.White };
        var tl = new TextBlock { Text = line, FontSize = 19, Margin = new Thickness(0, 2, 0, 0), Opacity = 0.82, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xE8, 0xE6)) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { tt, tl } };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(cover); grid.Children.Add(text);
        var b = new Button { Style = (Style)FindResource("TvDrawerRow"), Tag = "v81row", DataContext = data, Height = V81RowH, Padding = new Thickness(12, 0, 22, 0), Margin = new Thickness(0, 0, 0, V81RowGap),
            Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x10, 0x16, 0x24)), Foreground = Brushes.White, Content = grid };
        AutomationProperties.SetName(b, name);
        AutomationProperties.SetHelpText(b, line);
        b.GotFocus += (_, _) => V81Focused(b);
        // v1.81.4 mouse: one left click opens the row's action menu, a double click launches it (V81RowMouse); the press is handled here,
        // so the Button never clicks from the mouse. Click still comes from Enter / UI Automation Invoke: that is A.
        b.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; V81RowMouse(b, e.ClickCount); };
        b.Click += (_, _) => V81Act(b, "click");
        _v81List!.Children.Add(b);
        _v81Rows.Add(b);
    }

    /// <summary>"Today · 12 min session · 18 h played" (On hold first when it is not being read); only recorded values.</summary>
    private static string V81HeroLine(EntryViewModel v, DateTime now)
    {
        var parts = new List<string>();
        if (v.Status is { } st && st != ReadingStatus.Reading) parts.Add(v.StatusText);
        if (v.EffectiveLastPlayedUtc is DateTime lp)
        {
            parts.Add(PlayTimeText.Day(lp, now));
            if (v.Model.LastSessionSeconds is long s && s > 0) parts.Add($"{PlayTimeText.Duration(TimeSpan.FromSeconds(s))} session");
        }
        if (v.EffectivePlaySeconds is long p && p >= 60) parts.Add($"{PlayTimeText.Duration(TimeSpan.FromSeconds(p))} played");
        return string.Join(" · ", parts);
    }

    /// <summary>A row's line: "Yesterday · 1 h 5 min" while reading, "On hold · 12 Dec" for another status.</summary>
    private static string V81RowLine(EntryViewModel v, DateTime now)
    {
        var parts = new List<string>();
        bool reading = v.Status is null or ReadingStatus.Reading;
        if (!reading) parts.Add(v.StatusText);
        if (v.EffectiveLastPlayedUtc is DateTime lp) parts.Add(PlayTimeText.Day(lp, now));
        if (reading && v.Model.LastSessionSeconds is long s && s > 0) parts.Add(PlayTimeText.Duration(TimeSpan.FromSeconds(s)));
        return string.Join(" · ", parts);
    }

    /// <summary>The scene shows the lead's wallpaper: the selection is the lead while Continue shows (rows never change it).</summary>
    private void V81Lead()
    {
        if (TvDetailsOpen || TvSheetOpen || V81Vm(_v81Lead) is not { } vm) return;
        if (_v81Lead is PlayNextRowViewModel r) _tvQueueLast = r.Id;
        if (!ReferenceEquals(_vm.Selected, vm)) { _vm.Selected = vm; Log.Info($"v1.81 Continue scene: selection → lead '{vm.Title}'"); }
    }

    /// <summary>The Continue titles in the scene's order (Details' LB / RB).</summary>
    private List<EntryViewModel> V81Order()
    {
        var list = new List<EntryViewModel>();
        if (V81Vm(_v81Lead) is { } l) list.Add(l);
        foreach (var b in _v81Rows) if (V81Vm(b.DataContext) is { } v && !list.Contains(v)) list.Add(v);
        return list;
    }

    // ===================================================================================================================== focus

    private void V81Focused(Button b)
    {
        if (_v81Rows.Contains(b)) { _v81LastRow = b; V81Reveal(b); if (V81Vm(b.DataContext) is { } v) { RequestSteamCover(v); QueueDetailsPrefetch(v); } }
        else _v81LastHero = b;
        _tvFocus = (V81Vm(b.DataContext)?.Id, b.Tag as string ?? "v81play");
        QueueTvHints();
    }

    private void V81Reveal(Button b)
    {
        if (_v81Scroll is null) return;
        try
        {
            var r = b.TransformToAncestor(_v81List!).TransformBounds(new Rect(b.RenderSize));
            double view = _v81Scroll.ViewportHeight, off = _v81Scroll.VerticalOffset, pad = 18;
            // a section's heading comes into view with its first row
            int i = _v81List!.Children.IndexOf(b);
            if (i > 0 && _v81List.Children[i - 1] is TextBlock h) r.Union(h.TransformToAncestor(_v81List).TransformBounds(new Rect(h.RenderSize)));
            if (r.Top - pad < off) _v81Scroll.ScrollToVerticalOffset(Math.Max(0, r.Top - pad));
            else if (r.Bottom + pad > off + view) _v81Scroll.ScrollToVerticalOffset(r.Bottom + pad - view);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>FocusWall in the scene: a row for <paramref name="data"/>'s game or queue row, else the lead's primary action.</summary>
    private bool V81Focus(object? data, string? part, string how)
    {
        if (_v81Scene is null || _v81Lead is null) return false;
        TvRoot.UpdateLayout();
        Button? t = null;
        if (part is "v81det" && _v81DetBtn!.IsEnabled) t = _v81DetBtn;
        else if (part is "v81play") t = _v81Play;
        else if (data is not null)
        {
            bool isLead = SameWallItem(_v81Lead, data) || V81Vm(_v81Lead) is { } l && V81Vm(data) is { } d && l.Id == d.Id && (data is EntryViewModel) == (_v81Lead is EntryViewModel);
            t = isLead ? (part == "v81det" ? _v81DetBtn : _v81Play)
                : _v81Rows.FirstOrDefault(b => SameWallItem(b.DataContext, data)) ?? _v81Rows.FirstOrDefault(b => V81Vm(b.DataContext) is { } a && V81Vm(data) is { } k && a.Id == k.Id);
        }
        t ??= _v81Play;
        V81Lead();
        PadNavigator.SetFocus(t);
        OnTvFocus(t);
        if (how != "restore") Log.Info($"v1.81 Continue scene: focus {AutomationProperties.GetName(t)} ({how})");
        return true;
    }

    /// <summary>WallFocusFor (back from Details, the game menu, the launch menu, a tab switch): the same row or action.</summary>
    private bool V81FocusFor(EntryViewModel? vm, string part, Guid? rowId)
    {
        RefreshWall();
        if (!V81SceneOn) return false;
        object? data = rowId is Guid g ? _vm.PlayNext.FirstOrDefault(r => r.Id == g) : null;
        if (data is null && vm is not null)
        {
            // the row that opened it (its tag), else the lead, else any row of that game
            if (part is "v81row") data = _v81Rows.Select(b => b.DataContext).FirstOrDefault(o => V81Vm(o)?.Id == vm.Id);
            data ??= V81Vm(_v81Lead)?.Id == vm.Id ? _v81Lead : _v81Rows.Select(b => b.DataContext).FirstOrDefault(o => V81Vm(o)?.Id == vm.Id);
        }
        return V81Focus(data, part is "v81play" or "v81det" ? part : null, $"restore ({part})");
    }

    // ===================================================================================================================== input

    /// <summary>The scene's rules (true when handled); A on the actions presses them.</summary>
    private bool V81Pad(FrameworkElement? f, NavCommand cmd)
    {
        if (!InV81(f) || f is not Button b) return false;
        bool row = _v81Rows.Contains(b);
        switch (cmd)
        {
            case NavCommand.Accept: if (row) { V81Act(b, "A"); return true; } return false; // the actions press themselves
            case NavCommand.Details: V81Details(b, "Y"); return true;
            case NavCommand.Menu: if (V81Vm(b.DataContext) is not null || b.DataContext is PlayNextRowViewModel) OpenTvGameMenu(b); return true;
            case NavCommand.Back: WallBack(b, "Continue"); return true;
            case NavCommand.Left:
                if (row) { V81Go(_v81LastHero is { IsEnabled: true } h ? h : _v81DetBtn!.IsEnabled ? _v81DetBtn : _v81Play!, "Left"); return true; }
                if (ReferenceEquals(b, _v81DetBtn)) V81Go(_v81Play!, "Left");
                return true;
            case NavCommand.Right:
                if (row) return true;
                if (ReferenceEquals(b, _v81Play) && _v81DetBtn!.IsEnabled) { V81Go(_v81DetBtn, "Right"); return true; }
                if (_v81Rows.Count > 0) V81Go(_v81LastRow is { } lr && _v81Rows.Contains(lr) ? lr : _v81Rows[0], "Right");
                return true;
            case NavCommand.Up:
                if (row && _v81Rows.IndexOf(b) is var i and > 0) { V81Go(_v81Rows[i - 1], "Up"); return true; }
                WallUpToHeader("Continue");
                return true;
            case NavCommand.Down:
                if (row && _v81Rows.IndexOf(b) is var j && j < _v81Rows.Count - 1) V81Go(_v81Rows[j + 1], "Down");
                return true; // the actions and the last row are the bottom
        }
        return false;
    }

    private void V81Go(Button to, string how)
    {
        PadNavigator.SetFocus(to);
        OnTvFocus(to);
        Cue(UiCue.Navigate, "continue scene");
        Log.Info($"v1.81 Continue scene: {how} → {AutomationProperties.GetName(to)}");
    }

    /// <summary>A / the primary action: the page's own action for that item (Continue / Play, the launch menu when that setting is on,
    /// the queue row's actions when it cannot be played).</summary>
    private void V81Act(Button b, string how)
    {
        switch (b.DataContext)
        {
            case EntryViewModel vm: TvCoverAccept(vm, b); break;
            case PlayNextRowViewModel { Entry: { } e, CanPlay: true }: Launch(e, $"TV Mode Continue ({how})"); break;
            case PlayNextRowViewModel: OpenTvGameMenu(b); break;
        }
        Log.Info($"v1.81 Continue scene: {how} on {AutomationProperties.GetName(b)}");
    }

    /// <summary>v1.81.4 a left press on a row: the first press focuses it and waits the system double-click time; no second press → its
    /// action menu (V81ClickMenu); a second press within it (WPF's ClickCount 2) → launch at once, and the menu never opens. A third press or a
    /// late second one does nothing more, so a double click launches exactly once.</summary>
    private void V81RowMouse(Button b, int count)
    {
        if (!V81SceneOn || TvSheetOpen || TvDetailsOpen) return;
        if (count == 1)
        {
            _v81ClickTimer?.Stop();
            _v81ClickRow = b;
            if (!b.IsKeyboardFocused) { PadNavigator.SetFocus(b); OnTvFocus(b); }
            if (_v81ClickTimer is null)
            {
                _v81ClickTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input);
                _v81ClickTimer.Tick += (_, _) =>
                {
                    _v81ClickTimer!.Stop();
                    var row = _v81ClickRow; _v81ClickRow = null;
                    if (row is null || !_v81Rows.Contains(row) || !V81SceneOn || TvSheetOpen || TvDetailsOpen) return;
                    V81ClickMenu(row);
                };
            }
            _v81ClickTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(GetDoubleClickTime(), 100u, 5000u));
            _v81ClickTimer.Start();
            Log.Info($"v1.81.4 Continue scene: click on {AutomationProperties.GetName(b)} (waiting {_v81ClickTimer.Interval.TotalMilliseconds:0} ms for a second click)");
            return;
        }
        if (count == 2 && ReferenceEquals(_v81ClickRow, b) && _v81ClickTimer is { IsEnabled: true })
        {
            _v81ClickTimer.Stop();
            _v81ClickRow = null;
            Log.Info($"v1.81.4 Continue scene: double click → launch {AutomationProperties.GetName(b)}");
            V81Launch(b);
            return;
        }
        Log.Info($"v1.81.4 Continue scene: press {count} on {AutomationProperties.GetName(b)} ignored");
    }

    /// <summary>v1.81.4 single click: the row's action menu, the same per-game menu A opens when "Launch menu" is on (Play, Details,
    /// favorites, Play Next, Controller settings, More actions), always (a click never launches). A queue row whose game is gone or can't be
    /// played gets its own actions, as A does.</summary>
    private void V81ClickMenu(Button row)
    {
        var vm = row.DataContext switch { EntryViewModel v => v, PlayNextRowViewModel { Entry: { } e, CanPlay: true } => e, _ => null };
        Log.Info($"v1.81.4 Continue scene: single click → action menu for {AutomationProperties.GetName(row)} ('{vm?.Title ?? "queue row actions"}')");
        if (vm is not null) OpenTvLaunchSheet(vm, row, null); else OpenTvGameMenu(row);
    }

    /// <summary>v1.81.4 double click: the row's game started directly (the usual Launch and its checks; no launch menu). A queue row that
    /// cannot be played gets its actions instead, as A does.</summary>
    private void V81Launch(Button b)
    {
        switch (b.DataContext)
        {
            case EntryViewModel vm: Launch(vm, "TV Mode Continue (double click)"); break;
            case PlayNextRowViewModel { Entry: { } e, CanPlay: true }: Launch(e, "TV Mode Continue (double click)"); break;
            case PlayNextRowViewModel: OpenTvGameMenu(b); break;
        }
    }

    private void V81Details(Button b, string how)
    {
        if (V81Vm(b.DataContext) is not { } vm) return;
        OpenTvDetails(vm, b.Tag as string ?? "v81play", $"Continue scene {how}");
        Log.Info($"v1.81 Continue scene: Details ({how}) of '{vm.Title}' from {b.Tag}");
    }

    /// <summary>Footer hints for the scene (only what works).</summary>
    private bool V81Hints(FrameworkElement? f, Action<string, string, string, Action> add)
    {
        if (!InV81(f) || f is not Button b) return false;
        Action Cmd(NavCommand c) => () => HandleTvPad(c);
        string a = ReferenceEquals(b, _v81DetBtn) ? "Details"
            : b.DataContext is PlayNextRowViewModel { CanPlay: false } ? "Actions"
            : S.Settings.TvLaunchSheet ? "Choose"
            : b.DataContext is EntryViewModel { EffectiveLastPlayedUtc: not null } && !(b.DataContext is PlayNextRowViewModel) ? "Continue" : "Play";
        add("A", "Enter", a, Cmd(NavCommand.Accept));
        if (V81Vm(b.DataContext) is not null) add("Y", "I", "Details", Cmd(NavCommand.Details));
        add("X", "Menu", "Game menu", Cmd(NavCommand.Menu));
        add("LB", "Ctrl+Shift+Tab", "", Cmd(NavCommand.PrevTab));
        add("RB", "Ctrl+Tab", "", Cmd(NavCommand.NextTab));
        add("B", "Esc", "Back", Cmd(NavCommand.Back));
        return true;
    }

    // ===================================================================================================================== verification

    /// <summary>v1.81.4 verification: a kicker's colour against the theme accent, and two buttons' metrics (Continue vs Library).</summary>
    private string V81Look(TextBlock? kicker, Button? a, Button? b)
    {
        static string C(object? x) => x is SolidColorBrush s ? s.Color.ToString() : x?.GetType().Name ?? "none";
        static string M(Button? x) => x is null ? "none" : $"{x.ActualHeight:0}h {x.FontSize:0}px {x.FontWeight} pad {x.Padding.Left:0},{x.Padding.Right:0} gap {x.Margin.Right:0}";
        return $"kicker fg {C(kicker?.Foreground)} accent {C(kicker?.TryFindResource("AccentBrush"))}; buttons [{M(a)} | {M(b)}]";
    }

    private string DescribeV81Continue()
    {
        if (_v81Scene is null) return "not built";
        string R(FrameworkElement? e) { if (e is null || !e.IsVisible) return "hidden"; try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}"; } catch (InvalidOperationException) { return "?"; } }
        string Row(Button b) => $"'{AutomationProperties.GetName(b)}' ({AutomationProperties.GetHelpText(b)}) {R(b)}";
        var heads = _v81List?.Children.OfType<TextBlock>().Select(t => $"{AutomationProperties.GetName(t)} {R(t)}") ?? [];
        int lines = _v81Title is { LineHeight: > 0 } tt ? (int)Math.Round(tt.ActualHeight / tt.LineHeight) : 0;
        return $"scene {(_v81Scene.IsVisible ? "shown" : "hidden")}; lead '{_v81Title?.Text}' {_v81Title?.FontSize:0}px {lines} line(s) {R(_v81Title)}; kicker '{_v81Kicker?.Text.Replace(" ", "")}'; line '{_v81Line?.Text}'; " +
               $"play '{(_v81Play?.Content as StackPanel)?.Children.OfType<TextBlock>().ElementAtOrDefault(1)?.Text}' {R(_v81Play)}; details {R(_v81DetBtn)}; list {R(_v81Scroll)}; " +
               $"headings [{string.Join(" | ", heads)}]; rows {_v81Rows.Count} [{string.Join(" | ", _v81Rows.Select(Row))}]; strip {_wallBody?.Visibility}; selected '{_vm.Selected?.Title}'; " +
               $"look {V81Look(_v81Kicker, _v81Play, _v81DetBtn)}; layers {_v81Scene.Children.Count}; page {R(_wallHost)}; focus {PadNavigator.DescribeFocus(this)}";
    }
}
