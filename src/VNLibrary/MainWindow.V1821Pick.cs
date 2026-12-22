using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
/// v1.82.1 "What should I play?" in TV Mode: a full-screen TV page instead of the desktop card (small filter buttons, the desktop's warm
/// palette over the blue TV UI, no controller prompts). Same filters (<see cref="PickerFilter"/>), results, Surprise me, Play, Add to Play
/// Next and the optional VNDB length / tag update as the desktop picker (<see cref="RunPicker"/>, <see cref="TogglePickQueue"/>,
/// <see cref="PlayFromPicker"/>, <see cref="PickUpdate_Click"/>); only the presentation and the controller paths are new.
/// <list type="bullet">
/// <item>Couch-sized filter chips (each opens a TV sheet with the choices; B or a choice brings focus back to that chip), the count and
/// the missing-data notes, Update from VNDB and Surprise me (X).</item>
/// <item>Compact result rows (cover, title, why it matches) with two distinct actions: Play (filled accent) and Add to Play Next (outline).
/// Up / Down keep the column; the focused row is kept fully in view with room for the focus ring.</item>
/// <item>Y (or I) shows a result's details at the right (the Surprise pick shows there too) with Play / Add to Play Next / Pick again; Y again
/// goes back to the row. B / Esc closes the picker, focus back on the header control that opened it.</item>
/// </list>
/// The desktop picker is unchanged. It lives in the scaled TV layer under the TV sheets, so the filter sheets open above it.
/// </summary>
public partial class MainWindow
{
    private Grid? _tpRoot;
    private bool _tpOpen;
    private bool TvPickOpen => _tpOpen;
    private WrapPanel? _tpChips;
    private readonly List<Button> _tpChipBtns = new();
    private TextBlock? _tpCount;
    private StackPanel? _tpMissing, _tpList, _tpEmpty, _tpFoot, _tpSpotActs;
    private WrapPanel? _tpRelax;
    private Button? _tpUpdate, _tpSurprise, _tpShuffle, _tpReset, _tpEmptyReset, _tpSpotPlay, _tpSpotQueue, _tpSpotAgain;
    private ScrollViewer? _tpScroll;
    private Border? _tpSpot;
    private Image? _tpSpotCover;
    private TextBlock? _tpSpotKick, _tpSpotTitle, _tpSpotSub, _tpSpotReason, _tpSpotAbout, _tpSpotNote, _tpSpotCoverTitle;
    private ColumnDefinition? _tpSpotCol;
    private readonly List<(PickRowViewModel Row, Border Box, Button? Play, Button Queue)> _tpRows = new();
    private PickRowViewModel? _tpSpotRow;
    private Button? _tpLastChip;
    private long _tpClosedAt = -100000, _tpPlayedAt = -100000;
    /// <summary>A filter sheet is open or closing: its own close puts focus back on the chip (nothing else moves focus meanwhile).</summary>
    private bool _tpSheetPending;

    private static readonly Brush TpRowBg = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0x1E, 0x25, 0x38)));
    private static readonly Brush TpSpotBg = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0x1F, 0x2A, 0x40)));

    // ===================================================================================================================== building

    private void BuildTvPick()
    {
        if (_tpRoot is not null) return;
        _tpRoot = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_tpRoot, 3);
        AutomationProperties.SetName(_tpRoot, "What should I play (TV)");
        // the page surface (the Add local game page's: a deep blue gradient; Light maps it to its own pale surface)
        _tpRoot.Children.Add(new Border { Background = Frozen(new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0A, 0x0F, 0x1B), 0), new(Color.FromRgb(0x10, 0x17, 0x27), 0.55), new(Color.FromRgb(0x0B, 0x10, 0x1C), 1) }, 20)) });
        _tpRoot.Children.Add(new Border { IsHitTestVisible = false, Background = Frozen(new RadialGradientBrush(Color.FromArgb(0x2E, 0x3A, 0x5A, 0x8A), Color.FromArgb(0x00, 0x3A, 0x5A, 0x8A)) { Center = new Point(0.8, 0.4), GradientOrigin = new Point(0.8, 0.4), RadiusX = 0.45, RadiusY = 0.6 }) });
        _tpRoot.MouseLeftButtonDown += (_, e) => e.Handled = true;

        var page = new Grid { Margin = new Thickness(96, 0, 96, 0) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // head
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // chips
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // count / actions
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // results
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // footer
        // head
        var head = new StackPanel { Margin = new Thickness(0, 52, 0, 0) };
        head.Children.Add(AlKicker("Pick from my library"));
        var title = AlT("What should I play?", 56, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        title.Margin = new Thickness(-2, 4, 0, 0);
        head.Children.Add(title);
        page.Children.Add(head);
        var close = AlTopBack("Close", () => ClosePicker("Close (top right)"));
        close.Tag = "tpclose";
        page.Children.Add(close);
        // filter chips
        _tpChips = new WrapPanel { Margin = new Thickness(0, 26, 0, 0) };
        AutomationProperties.SetName(_tpChips, "Picker filters");
        foreach (var (tag, label) in new[] { ("pf-status", "Status"), ("pf-played", "Played"), ("pf-install", "Install"), ("pf-lang", "Language"), ("pf-length", "Length"), ("pf-tag", "Tag") })
        {
            var t1 = AlT(label, 20, "MtSecondaryBrush"); t1.Margin = new Thickness(0, 0, 10, 1);
            var t2 = AlT("", 22, "MtTextBrush", FontWeights.SemiBold); t2.Tag = "value";
            var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Tag = "dot" };
            dot.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var chev = AlT("▾", 18, "MtSecondaryBrush"); chev.Margin = new Thickness(10, 0, 0, 0);
            var b = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = tag, Height = 58, FontSize = 22, Padding = new Thickness(20, 0, 18, 0), Margin = new Thickness(0, 0, 14, 14),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { t1, t2, dot, chev } } };
            b.Click += (_, _) => TpOpenFilter(b, "click");
            b.GotKeyboardFocus += (_, _) => { _tpLastChip = b; TpFoot(); };
            _tpChips.Children.Add(b); _tpChipBtns.Add(b);
        }
        _tpReset = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "preset", Height = 58, FontSize = 22, Padding = new Thickness(20, 0, 22, 0), Margin = new Thickness(0, 0, 14, 14), Visibility = Visibility.Collapsed,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { TpIcon("", 16), new TextBlock { Text = "Reset filters", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_tpReset, "Reset picker filters");
        _tpReset.Click += (_, _) => TpReset("Reset filters");
        _tpReset.GotKeyboardFocus += (_, _) => { _tpLastChip = _tpReset; TpFoot(); };
        _tpChips.Children.Add(_tpReset);
        Grid.SetRow(_tpChips, 1);
        page.Children.Add(_tpChips);
        // count, missing notes, Update from VNDB, Surprise me
        var bar = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _tpCount = AlT("", 23, "MtTextBrush");
        _tpCount.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = PickCount }); // the shared count (and the update's progress)
        AutomationProperties.SetName(_tpCount, "Picker result count");
        _tpMissing = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        left.Children.Add(_tpCount); left.Children.Add(_tpMissing);
        bar.Children.Add(left);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var upText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        upText.SetBinding(TextBlock.TextProperty, new Binding("Text") { Source = PickUpdateText });
        _tpUpdate = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "pupdate", Height = 58, FontSize = 21, Padding = new Thickness(18, 0, 22, 0), Margin = new Thickness(0, 0, 14, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { TpIcon("", 18), upText } } };
        _tpUpdate.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = PickUpdateButton });
        AutomationProperties.SetName(_tpUpdate, "Update length and tags from VNDB");
        _tpUpdate.Click += (_, _) => { Log.Info("v1.82.1 TV picker: Update from VNDB"); PickUpdate_Click(_tpUpdate, new RoutedEventArgs()); };
        _tpUpdate.GotKeyboardFocus += (_, _) => TpFoot();
        _tpSurprise = new Button { Style = (Style)FindResource("TvAccentButton"), Tag = "psurprise", Height = 58, FontSize = 23, Padding = new Thickness(18, 0, 26, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { AlGlyphCc("X", new Thickness(0, 0, 12, 0), "", dark: true), TpIcon("", 18, onAccent: true), new TextBlock { Text = "Surprise me", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_tpSurprise, "Surprise me");
        _tpSurprise.Click += (_, _) => TpSurprise("Surprise me button");
        _tpSurprise.GotKeyboardFocus += (_, _) => TpFoot();
        // v1.83.1 Shuffle: the header's old Pick something (a poster shuffle over the library, VNDB or both) lives here now, beside Surprise me
        _tpShuffle = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "pshuffle", Height = 58, FontSize = 21, Padding = new Thickness(18, 0, 22, 0), Margin = new Thickness(0, 0, 14, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { TpIcon("", 18), new TextBlock { Text = "Shuffle", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_tpShuffle, "Shuffle (Pick something)");
        _tpShuffle.Click += (_, _) => { Log.Info("v1.83.1 TV picker: Shuffle (Pick something)"); OpenShuffle(_tpShuffle); };
        _tpShuffle.GotKeyboardFocus += (_, _) => TpFoot();
        acts.Children.Add(_tpUpdate); acts.Children.Add(_tpShuffle); acts.Children.Add(_tpSurprise);
        Grid.SetColumn(acts, 1);
        bar.Children.Add(acts);
        Grid.SetRow(bar, 2);
        page.Children.Add(bar);
        // results | the shown game
        var body = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _tpSpotCol = new ColumnDefinition { Width = new GridLength(0) };
        body.ColumnDefinitions.Add(_tpSpotCol);
        _tpList = new StackPanel { Margin = new Thickness(14, 14, 14, 14) };
        AutomationProperties.SetName(_tpList, "Picker results");
        _tpScroll = new ScrollViewer { Content = _tpList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(-14, -14, -14, 0), PanningMode = PanningMode.VerticalOnly };
        body.Children.Add(_tpScroll);
        // zero results: loosen one filter (with how many it would show) or reset
        _tpEmpty = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        _tpEmpty.Children.Add(AlT("No games match these filters.", 30, "MtTextBrush", FontWeights.SemiBold));
        var es = AlT("Loosen one filter, or reset them all. Your Library view isn't affected.", 22, "MtSecondaryBrush"); es.Margin = new Thickness(0, 8, 0, 18); es.TextWrapping = TextWrapping.Wrap;
        _tpEmpty.Children.Add(es);
        _tpRelax = new WrapPanel();
        _tpEmpty.Children.Add(_tpRelax);
        _tpEmptyReset = new Button { Style = (Style)FindResource("TvAccentButton"), Tag = "preset", Height = 58, FontSize = 22, Padding = new Thickness(24, 0, 24, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Content = "Reset all filters" };
        AutomationProperties.SetName(_tpEmptyReset, "Reset all picker filters");
        _tpEmptyReset.Click += (_, _) => TpReset("Reset all filters");
        _tpEmptyReset.GotKeyboardFocus += (_, _) => TpFoot();
        _tpEmpty.Children.Add(_tpEmptyReset);
        body.Children.Add(_tpEmpty);
        BuildTpSpot();
        Grid.SetColumn(_tpSpot!, 1);
        body.Children.Add(_tpSpot!);
        Grid.SetRow(body, 3);
        page.Children.Add(body);
        _tpFoot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 44) };
        AutomationProperties.SetName(_tpFoot, "Picker hints");
        Grid.SetRow(_tpFoot, 4);
        page.Children.Add(_tpFoot);
        _tpRoot.Children.Add(page);
        // under the TV sheets (the filter choices open above it), over the pages
        int at = TvScaled.Children.IndexOf(TvSheet);
        if (at < 0) TvScaled.Children.Add(_tpRoot); else TvScaled.Children.Insert(at, _tpRoot);
        Panel.SetZIndex(_tpRoot, Panel.GetZIndex(TvSheet));
    }

    private TextBlock TpIcon(string glyph, double size, bool onAccent = false)
    {
        var t = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph, FontSize = size, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        if (onAccent) t.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        return t;
    }

    private void BuildTpSpot()
    {
        _tpSpotKick = AlKicker("Surprise pick");
        _tpSpotCover = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_tpSpotCover, BitmapScalingMode.HighQuality);
        _tpSpotCoverTitle = AlT("", 20, "MtSecondaryBrush"); _tpSpotCoverTitle.TextWrapping = TextWrapping.Wrap; _tpSpotCoverTitle.TextAlignment = TextAlignment.Center; _tpSpotCoverTitle.Margin = new Thickness(10);
        var coverBox = new Border { Width = 150, Height = 225, CornerRadius = new CornerRadius(12), Background = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x1D, 0x25, 0x38))), VerticalAlignment = VerticalAlignment.Top, Child = new Grid { Children = { _tpSpotCoverTitle, _tpSpotCover } } };
        Controls.RoundClip.SetRadius(coverBox, 12);
        _tpSpotTitle = AlT("", 32, "MtTextBrush", FontWeights.SemiBold, "SerifDisplayFont");
        _tpSpotTitle.TextWrapping = TextWrapping.Wrap; _tpSpotTitle.TextTrimming = TextTrimming.WordEllipsis; _tpSpotTitle.MaxHeight = 130;
        AutomationProperties.SetName(_tpSpotTitle, "Picked title");
        _tpSpotSub = AlT("", 20, "MtSecondaryBrush"); _tpSpotSub.TextWrapping = TextWrapping.Wrap; _tpSpotSub.Margin = new Thickness(0, 6, 0, 0);
        var side = new StackPanel { Margin = new Thickness(20, 0, 0, 0), Children = { _tpSpotTitle, _tpSpotSub } };
        var top = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.Children.Add(coverBox); Grid.SetColumn(side, 1); top.Children.Add(side);
        _tpSpotReason = AlT("", 21, "AccentBrush"); _tpSpotReason.TextWrapping = TextWrapping.Wrap; _tpSpotReason.Margin = new Thickness(0, 16, 0, 0);
        AutomationProperties.SetName(_tpSpotReason, "Why it was picked");
        _tpSpotAbout = AlT("", 20, "MtSecondaryBrush"); _tpSpotAbout.TextWrapping = TextWrapping.Wrap; _tpSpotAbout.TextTrimming = TextTrimming.WordEllipsis; _tpSpotAbout.MaxHeight = 82; _tpSpotAbout.Margin = new Thickness(0, 10, 0, 0);
        _tpSpotPlay = TpPlayButton("splay");
        _tpSpotPlay.Click += (_, _) => { if (_tpSpotRow is { CanPlay: true } r) TpPlay(r, "details Play"); };
        _tpSpotQueue = TpQueueButton("squeue");
        _tpSpotQueue.Click += (_, _) => { if (_tpSpotRow is { } r) TpQueue(r, "details"); };
        _tpSpotAgain = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "sagain", Height = 56, FontSize = 21, Padding = new Thickness(18, 0, 22, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 12), Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { TpIcon("", 17), new TextBlock { Text = "Pick again", VerticalAlignment = VerticalAlignment.Center } } } };
        AutomationProperties.SetName(_tpSpotAgain, "Pick again");
        _tpSpotAgain.Click += (_, _) => TpSurprise("Pick again");
        foreach (var b in new[] { _tpSpotPlay, _tpSpotQueue, _tpSpotAgain }) { b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 0, 0, 12); b.GotKeyboardFocus += (_, _) => TpFoot(); }
        _tpSpotActs = new StackPanel { Margin = new Thickness(0, 20, 0, 0), Children = { _tpSpotPlay, _tpSpotQueue, _tpSpotAgain } };
        _tpSpotNote = AlT("", 19, "MtSecondaryBrush"); _tpSpotNote.TextWrapping = TextWrapping.Wrap; _tpSpotNote.Visibility = Visibility.Collapsed;
        var stack = new StackPanel { Children = { _tpSpotKick, top, _tpSpotReason, _tpSpotAbout, _tpSpotActs, _tpSpotNote } };
        _tpSpot = new Border { CornerRadius = new CornerRadius(22), Padding = new Thickness(30, 26, 30, 22), Margin = new Thickness(26, 0, 0, 0), Background = TpSpotBg, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            Child = stack }; // no scroll view: the about text is clamped, so it fits, and nothing clips the buttons' focus rings
        _tpSpot.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        _tpSpot.BorderThickness = new Thickness(1.5);
        AutomationProperties.SetName(_tpSpot, "Picked game");
    }

    /// <summary>Play: the row's main action (filled accent, a play mark).</summary>
    private Button TpPlayButton(string tag)
    {
        var mark = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L11,7 L0,14 Z"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        mark.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "OnAccentBrush");
        var b = new Button { Style = (Style)FindResource("TvAccentButton"), Tag = tag, Height = 56, FontSize = 22, Padding = new Thickness(22, 0, 26, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, new TextBlock { Text = "Play", VerticalAlignment = VerticalAlignment.Center } } } };
        return b;
    }

    /// <summary>Add to Play Next: the second action (outline, a queue mark; "In Play Next" once queued).</summary>
    private Button TpQueueButton(string tag)
    {
        var ic = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 17, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        ic.SetBinding(TextBlock.TextProperty, new Binding(nameof(PickRowViewModel.QueueIcon)));
        var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        t.SetBinding(TextBlock.TextProperty, new Binding(nameof(PickRowViewModel.QueueText)));
        var b = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = tag, Height = 56, FontSize = 21, Padding = new Thickness(18, 0, 22, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { ic, t } } };
        b.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(PickRowViewModel.QueueName)));
        return b;
    }

    // ===================================================================================================================== open / close

    private void OpenTvPick(FrameworkElement? opener, string how)
    {
        if (_tpOpen) return;
        BuildTvPick();
        _pickOpener = opener;
        if (TvDetailsOpen) CloseTvDetails("picker opened", refocus: false, animate: false);
        if (TvSheetOpen) CloseTvSheet("picker opened", null);
        _tpOpen = true;
        _tpSpotRow = null;
        HidePickSpot();
        RunPicker("opened");
        TpShowSpot(null, false, focus: false);
        _tpRoot!.Visibility = Visibility.Visible;
        if (Animate) _tpRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(140)));
        _tpRoot.UpdateLayout(); // focus set before the page's first layout is lost (the first press would only land it)
        // Surprise me first: A shows a pick and never starts a game by itself
        var first = _tpSurprise!.IsEnabled ? _tpSurprise : (FrameworkElement)_tpChipBtns[0];
        PadNavigator.SetFocus(first);
        OnTvFocus(first);
        _alGlyphPad = null; AlGlyphs(); // the page's own prompts (built after the last glyph pass) get their pad / key look
        TpFoot();
        Cue(UiCue.Confirm, "picker opened");
        Log.Info($"v1.82.1 TV picker opened ({how}); filters {Describe(_pickFilter)}; {_tpRows.Count} row(s); focus {PadNavigator.DescribeFocus(this)}; opener {(opener as FrameworkElement)?.Tag}");
    }

    private void CloseTvPick(string how, bool refocus)
    {
        if (!_tpOpen) return;
        _tpOpen = false;
        _tpSheetPending = false;
        _tpClosedAt = Environment.TickCount64;
        _pickUpdateCts?.Cancel();
        if (TvSheetOpen) CloseTvSheet("picker closed", null);
        _tpRoot!.BeginAnimation(OpacityProperty, null);
        _tpRoot.Visibility = Visibility.Collapsed;
        _tpSpotRow = null;
        Log.Info($"v1.82.1 TV picker closed ({how})");
        if (!refocus) { QueueTvHints(); return; }
        Cue(UiCue.Back, "picker closed");
        var opener = _pickOpener;
        Dispatcher.BeginInvoke(() =>
        {
            if (opener is { IsVisible: true, Focusable: true }) { PadNavigator.SetFocus(opener); OnTvFocus(opener); }
            else if (_tvPage == LibraryPage.Continue && FocusPickButton()) { }
            else EnsureTvFocus();
            Log.Info($"v1.82.1 TV picker: focus back on {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    // ===================================================================================================================== rendering

    /// <summary>RunPicker's part: the chips, the rows, the empty state and the notes from the shared result.</summary>
    private void TvPickRender(string why)
    {
        if (!_tpOpen || _tpRoot is null) return;
        var f = _pickFilter;
        foreach (var b in _tpChipBtns)
        {
            var kind = TpKind((string)b.Tag);
            string value = kind switch
            {
                PickFilterKind.Status => f.StatusLabel, PickFilterKind.NeverPlayed => f.PlayedLabel, PickFilterKind.Install => f.InstallLabel,
                PickFilterKind.Language => f.LanguageLabel, PickFilterKind.Length => f.LengthLabel, _ => f.TagLabel,
            };
            bool on = f.IsActive(kind);
            var sp = (StackPanel)b.Content;
            var vt = sp.Children.OfType<TextBlock>().First(t => t.Tag as string == "value");
            vt.Text = value;
            vt.SetResourceReference(TextBlock.ForegroundProperty, on ? "AccentBrush" : "MtTextBrush");
            sp.Children.OfType<Border>().First(x => x.Tag as string == "dot").Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(b, $"Filter {sp.Children.OfType<TextBlock>().First().Text}: {value}");
            AutomationProperties.SetItemStatus(b, on ? "active" : "");
        }
        Vis(_tpReset!, f.AnyActive);
        _tpSurprise!.IsEnabled = _pickRows.Count > 0;
        // missing-data notes
        _tpMissing!.Children.Clear();
        foreach (var m in _pickResult?.Missing ?? [])
        {
            var t = AlT(m.Hint, 19, "MtSecondaryBrush"); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0);
            _tpMissing.Children.Add(t);
        }
        // rows
        var focusedId = TpFocusedRow()?.Row.Id;
        string? focusedPart = (PadNavigator.FocusOf(this) as FrameworkElement)?.Tag as string;
        _tpList!.Children.Clear(); _tpRows.Clear();
        foreach (var row in _pickRows.Take(400)) TpAddRow(row);
        bool none = _pickRows.Count == 0;
        Vis(_tpScroll!, !none); Vis(_tpEmpty!, none);
        _tpRelax!.Children.Clear();
        foreach (var r in _pickResult?.Relax ?? [])
        {
            var relax = r;
            var b = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "prelax", Height = 58, FontSize = 22, Padding = new Thickness(20, 0, 22, 0), Margin = new Thickness(0, 0, 14, 14),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = relax.Label, VerticalAlignment = VerticalAlignment.Center }, AlT($"  → {relax.MatchesText}", 20, "MtSecondaryBrush") } } };
            AutomationProperties.SetName(b, $"{relax.Label} → {relax.MatchesText}");
            b.Click += (_, _) => { SetPickFilter(_pickFilter.Without(relax.Kind), $"relaxed {PickerText.Kind(relax.Kind)}"); TpAfterFilter("relax"); };
            b.GotKeyboardFocus += (_, _) => TpFoot();
            _tpRelax.Children.Add(b);
        }
        Vis(_tpEmptyReset!, f.AnyActive);
        // the shown game stays while it still matches
        if (_tpSpotRow is { } spot) TpShowSpot(_pickRows.FirstOrDefault(r => r.Id == spot.Id), _tpSpotSurprise, focus: false);
        _tpScroll!.ScrollToTop();
        // focus was on a row that was rebuilt: the same game's same action, else the first row
        if (focusedId is Guid fid)
        {
            var again = _tpRows.FirstOrDefault(x => x.Row.Id == fid);
            if (again.Box is not null) { _tpList.UpdateLayout(); TpFocusRow(again, focusedPart == "pplay" && again.Play is not null ? again.Play : again.Queue, "rebuilt"); }
            else if (_tpRows.Count > 0) { _tpList.UpdateLayout(); TpFocusRow(_tpRows[0], _tpRows[0].Play ?? _tpRows[0].Queue, "rebuilt"); }
            else PadNavigator.SetFocus(_tpSurprise.IsEnabled ? _tpSurprise : _tpChipBtns[0]);
        }
        else if (!TvSheetOpen && !OskOpen && !_tpSheetPending)
        {
            // the focused control went away (Update from VNDB hides itself when done, Reset when nothing is filtered): stay in the picker
            _tpRoot.UpdateLayout();
            if (PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true } now || !_tpRoot.IsAncestorOf(now))
            {
                var t = _tpSurprise.IsEnabled ? _tpSurprise : (FrameworkElement)_tpChipBtns[0];
                PadNavigator.SetFocus(t); OnTvFocus(t);
                Log.Info($"v1.82.1 TV picker: focus kept in the picker ({why}) → {PadNavigator.DescribeFocus(this)}");
            }
        }
        TpFoot();
        Log.Info($"v1.82.1 TV picker ({why}): {_tpRows.Count} row(s); chips [{string.Join(", ", _tpChipBtns.Select(b => AutomationProperties.GetName(b) + (AutomationProperties.GetItemStatus(b) == "active" ? "*" : "")))}]");
    }

    private static PickFilterKind TpKind(string tag) => tag switch
    {
        "pf-status" => PickFilterKind.Status, "pf-played" => PickFilterKind.NeverPlayed, "pf-install" => PickFilterKind.Install,
        "pf-lang" => PickFilterKind.Language, "pf-length" => PickFilterKind.Length, _ => PickFilterKind.Tag,
    };

    private void TpAddRow(PickRowViewModel row)
    {
        var g = new Grid { DataContext = row };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // cover (or the title on a plain card)
        var cover = new Border { Width = 54, Height = 80, CornerRadius = new CornerRadius(7), Background = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x14, 0x1A, 0x29))), VerticalAlignment = VerticalAlignment.Center };
        Controls.RoundClip.SetRadius(cover, 7);
        if (row.Cover is { } img) cover.Child = new Image { Source = img, Stretch = Stretch.UniformToFill };
        g.Children.Add(cover);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 18, 0) };
        var t = AlT(row.Title, 26, "MtTextBrush", FontWeights.SemiBold, "SerifHeadingFont");
        t.ToolTip = row.Title;
        texts.Children.Add(t);
        var line = new TextBlock { FontSize = 20, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
        if (row.HasSubtitle) { var r1 = new System.Windows.Documents.Run(row.Subtitle + "  ·  "); r1.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MtSecondaryBrush"); line.Inlines.Add(r1); }
        var r2 = new System.Windows.Documents.Run(row.Reason); r2.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush"); line.Inlines.Add(r2);
        if (!row.CanPlay) { var r3 = new System.Windows.Documents.Run($"  ·  {row.Availability}"); r3.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MtSecondaryBrush"); line.Inlines.Add(r3); }
        AutomationProperties.SetName(line, "Why it matches");
        texts.Children.Add(line);
        Grid.SetColumn(texts, 1); g.Children.Add(texts);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button? play = null;
        if (row.CanPlay)
        {
            play = TpPlayButton("pplay");
            play.Margin = new Thickness(0, 0, 14, 0);
            AutomationProperties.SetName(play, row.PlayName);
            play.Click += (_, _) => TpPlay(row, "row Play");
            play.GotKeyboardFocus += (_, _) => TpFoot();
            acts.Children.Add(play);
        }
        var queue = TpQueueButton("pqueue");
        queue.Click += (_, _) => TpQueue(row, "row");
        queue.GotKeyboardFocus += (_, _) => TpFoot();
        acts.Children.Add(queue);
        Grid.SetColumn(acts, 2); g.Children.Add(acts);
        var box = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12), Background = TpRowBg, Child = g, Cursor = Cursors.Hand, DataContext = row };
        AutomationProperties.SetName(box, row.Title);
        // a click on the row (not its buttons) shows its details
        box.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject d && (play?.IsAncestorOf(d) == true || queue.IsAncestorOf(d) || ReferenceEquals(d, play) || ReferenceEquals(d, queue))) return; e.Handled = true; TpShowSpot(row, false, focus: true); };
        _tpList!.Children.Add(box);
        _tpRows.Add((row, box, play, queue));
    }

    // ===================================================================================================================== the shown game (Details / Surprise)

    private bool _tpSpotSurprise;

    private void TpShowSpot(PickRowViewModel? row, bool surprise, bool focus)
    {
        _tpSpotRow = row;
        _tpSpotSurprise = surprise;
        if (row is null) { _tpSpot!.Visibility = Visibility.Collapsed; _tpSpotCol!.Width = new GridLength(0); TpFoot(); return; }
        _tpSpot!.DataContext = row;
        _tpSpotKick!.Text = string.Join(" ", (surprise ? "SURPRISE PICK" : "DETAILS").ToCharArray());
        _tpSpotTitle!.Text = row.Title;
        _tpSpotCoverTitle!.Text = row.Title;
        _tpSpotCover!.Source = row.Cover;
        _tpSpotSub!.Text = row.Subtitle; Vis(_tpSpotSub, row.HasSubtitle);
        _tpSpotReason!.Text = row.Reason;
        var about = row.Entry.Description;
        _tpSpotAbout!.Text = string.IsNullOrWhiteSpace(about) ? "" : about.Trim();
        Vis(_tpSpotAbout, !string.IsNullOrWhiteSpace(about));
        Vis(_tpSpotPlay!, row.CanPlay);
        AutomationProperties.SetName(_tpSpotPlay!, row.PlayName);
        Vis(_tpSpotAgain!, surprise && _pickRows.Count > 1);
        _tpSpotNote!.Text = row.CanPlay ? "" : row.Availability; Vis(_tpSpotNote, !row.CanPlay);
        _tpSpotCol!.Width = new GridLength(560);
        _tpSpot.Visibility = Visibility.Visible;
        if (focus)
        {
            _tpRoot!.UpdateLayout();
            var first = row.CanPlay ? _tpSpotPlay! : _tpSpotQueue!;
            PadNavigator.SetFocus(first);
            OnTvFocus(first);
            Log.Info($"v1.82.1 TV picker: showing '{row.Title}' ({(surprise ? "surprise" : "details")}); focus {PadNavigator.DescribeFocus(this)}");
        }
        // the row of the shown game stays in view beside it
        var r = _tpRows.FirstOrDefault(x => x.Row.Id == row.Id);
        if (r.Box is not null) Dispatcher.BeginInvoke(() => { if (r.Box.IsVisible) r.Box.BringIntoView(new Rect(-8, -14, r.Box.ActualWidth + 16, r.Box.ActualHeight + 28)); }, DispatcherPriority.Loaded);
        TpFoot();
    }

    private void TpSurprise(string how)
    {
        if (_pickResult is not { Matches.Count: > 0 } r) { Cue(UiCue.Back, "picker surprise: nothing"); return; }
        var m = LibraryPicker.Surprise(r.Matches, _pickRng, _lastSurprise);
        if (m is null || _pickRows.FirstOrDefault(x => x.Id == m.Entry.Id) is not { } row) return;
        _lastSurprise = row.Id;
        Log.Info($"v1.82.1 TV picker: Surprise me ({how}) → '{row.Title}' ({row.Reason}) from {r.Matches.Count} match(es)");
        Cue(UiCue.Confirm, "picker surprise");
        TpShowSpot(row, surprise: true, focus: true);
    }

    // ===================================================================================================================== actions

    private void TpPlay(PickRowViewModel row, string how)
    {
        if (!row.CanPlay) return;
        if (Environment.TickCount64 - _tpPlayedAt < 1500) { Log.Info($"v1.82.1 TV picker: Play ({how}) ignored (a game was just started from here)"); return; }
        _tpPlayedAt = Environment.TickCount64;
        Log.Info($"v1.82.1 TV picker: Play '{row.Title}' ({how})");
        PlayFromPicker(row);
    }

    private void TpQueue(PickRowViewModel row, string how)
    {
        bool was = _queue.Contains(row.Id);
        TogglePickQueue(row);
        Cue(UiCue.Confirm, "picker queue");
        Log.Info($"v1.82.1 TV picker: '{row.Title}' {(was ? "removed from" : "added to")} Play Next ({how}); Play Next now {_vm.PlayNext.Count}");
        TpFoot();
    }

    private void TpReset(string how)
    {
        SetPickFilter(PickerFilter.None, "reset");
        Log.Info($"v1.82.1 TV picker: {how}");
        TpAfterFilter(how);
    }

    /// <summary>After a filter changed from a control that may be gone now (Reset, a relax button): focus on Surprise me, else the first chip.</summary>
    private void TpAfterFilter(string why)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_tpOpen) return;
            if (PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: true } f && _tpRoot!.IsAncestorOf(f)) return;
            _tpRoot!.UpdateLayout();
            var t = _tpSurprise!.IsEnabled ? _tpSurprise : (FrameworkElement)_tpChipBtns[0];
            PadNavigator.SetFocus(t); OnTvFocus(t);
            TpFoot();
        }, DispatcherPriority.Loaded);
    }

    // ---------- filter sheets ----------

    /// <summary>A filter chip's choices as a TV sheet (the same choices as the desktop menus). A choice or B: focus back on the chip.</summary>
    private void TpOpenFilter(Button chip, string how)
    {
        var tag = (string)chip.Tag;
        var f = _pickFilter;
        var rows = new List<SheetRow>();
        string title, sub;
        string? focusKey = null;
        void Add(string label, bool on, Action apply, string? note = null)
        {
            string key = $"k{rows.Count}";
            // the sheet's own close puts focus back on the chip (onCancel below runs after a choice too)
            rows.Add(new SheetRow(null, false, label, on, label, apply) { Key = key, SavedText = "Current", Note = note });
            if (on) focusKey ??= key;
        }
        switch (tag)
        {
            case "pf-status":
                title = "Status"; sub = "Picker only; the Library view is unchanged";
                foreach (var c in StatusChoice.Picker)
                {
                    var ch = c; string key = $"k{rows.Count}"; bool on = f.Status == ch;
                    rows.Add(new SheetRow(ch.Status, !ch.IsAll && ch.Status is not null, ch.Label, on, $"Status: {ch.Label}", () => SetPickFilter(_pickFilter with { Status = ch }, $"status {ch.Label}")) { Key = key, SavedText = "Current" });
                    if (on) focusKey = key;
                }
                break;
            case "pf-played":
                title = "Played"; sub = "Never played ignores the reading status";
                Add("Played or not", !f.NeverPlayed, () => SetPickFilter(_pickFilter with { NeverPlayed = false }, "played: any"));
                Add("Never played", f.NeverPlayed, () => SetPickFilter(_pickFilter with { NeverPlayed = true }, "never played"));
                break;
            case "pf-install":
                title = "Install"; sub = "Checked on this PC, offline";
                Add("Installed or not", f.Install == PickInstall.Any, () => SetPickFilter(_pickFilter with { Install = PickInstall.Any }, "install: any"));
                Add("Installed", f.Install == PickInstall.Installed, () => SetPickFilter(_pickFilter with { Install = PickInstall.Installed }, "installed"));
                Add("Not installed", f.Install == PickInstall.NotInstalled, () => SetPickFilter(_pickFilter with { Install = PickInstall.NotInstalled }, "not installed"));
                break;
            case "pf-length":
                title = "Estimated length"; sub = "From cached VNDB data";
                foreach (var l in Enum.GetValues<PickLength>()) { var len = l; Add(PickerText.Length(len), f.Length == len, () => SetPickFilter(_pickFilter with { Length = len }, $"length {PickerText.Length(len)}")); }
                break;
            case "pf-tag":
            {
                var tags = LibraryPicker.TagChoices(_vm.Entries.Select(x => x.Model));
                title = "Tag"; sub = tags.Count == 0 ? "No tags cached yet: update from VNDB first" : "Cached VNDB tags (spoiler-free)";
                Add("Any tag", f.Tag is null, () => SetPickFilter(_pickFilter with { Tag = null }, "tag: any"));
                foreach (var tg in tags.Take(30)) { var tv = tg; Add(tv.Tag, string.Equals(f.Tag, tv.Tag, StringComparison.OrdinalIgnoreCase), () => SetPickFilter(_pickFilter with { Tag = tv.Tag }, $"tag {tv.Tag}"), $"{tv.Count}"); }
                break;
            }
            default: // pf-lang
            {
                var langs = LibraryPicker.LanguageChoices(_vm.Entries.Select(x => x.Model));
                title = "Language"; sub = "Installed edition vs. other releases";
                Add("Any language", f.Language is null, () => SetPickFilter(_pickFilter with { Language = null }, "language: any"));
                foreach (var l in langs.Take(24))
                {
                    var lc = l;
                    Add(LanguageNames.Display(lc.Code), string.Equals(f.Language, lc.Code, StringComparison.OrdinalIgnoreCase), () => SetPickFilter(_pickFilter with { Language = lc.Code }, $"language {lc.Code}"),
                        $"{lc.Edition} {(lc.Edition == 1 ? "edition" : "editions")}{(lc.Other > 0 ? $" · {lc.Other} other" : "")}");
                }
                rows.Add(new SheetRow(null, false, "What counts", false, "What counts", () => { }) { Heading = true });
                Add("Must be in the installed edition", f.LanguageScope == PickLanguageScope.ThisEdition, () => SetPickFilter(_pickFilter with { LanguageScope = PickLanguageScope.ThisEdition }, "language scope: this edition"));
                Add("Any release of the work counts", f.LanguageScope == PickLanguageScope.AnyRelease, () => SetPickFilter(_pickFilter with { LanguageScope = PickLanguageScope.AnyRelease }, "language scope: any release"));
                // the first "current" mark belongs to the language, not the scope
                focusKey = rows.FirstOrDefault(r => r.Saved && !r.Heading && r.Label != "Must be in the installed edition" && r.Label != "Any release of the work counts")?.Key ?? focusKey;
                break;
            }
        }
        _tpLastChip = chip;
        Log.Info($"v1.82.1 TV picker: {title} filter opened ({how}); {rows.Count(r => !r.Heading)} choice(s)");
        _tpSheetPending = true;
        OpenTvSheet(title, sub, rows, chip, "picker filter", focusKey: focusKey, onCancel: () =>
        {
            _tpSheetPending = false;
            if (_tpOpen && chip.IsVisible) { PadNavigator.SetFocus(chip); OnTvFocus(chip); TpFoot(); Log.Info($"v1.82.1 TV picker: focus back on {PadNavigator.DescribeFocus(this)}"); }
        }, width: TvMenuWidth);
    }

    // ===================================================================================================================== input

    private (PickRowViewModel Row, Border Box, Button? Play, Button Queue)? TpFocusedRow()
    {
        if (PadNavigator.FocusOf(this) is not Button b) return null;
        foreach (var r in _tpRows) if (ReferenceEquals(r.Play, b) || ReferenceEquals(r.Queue, b)) return r;
        return null;
    }

    private void TpFocusRow((PickRowViewModel Row, Border Box, Button? Play, Button Queue) r, Button target, string how)
    {
        PadNavigator.SetFocus(target);
        OnTvFocus(target);
        // the whole row (and its focus ring) in view
        var box = r.Box;
        if (box.IsVisible) box.BringIntoView(new Rect(-8, -14, box.ActualWidth + 16, box.ActualHeight + 28));
        Dispatcher.BeginInvoke(() => { if (box.IsVisible) box.BringIntoView(new Rect(-8, -14, box.ActualWidth + 16, box.ActualHeight + 28)); }, DispatcherPriority.Loaded);
    }

    /// <summary>The controller while the TV picker is open (the keyboard and the filter sheets go first).</summary>
    private bool TvPickPad(NavCommand cmd)
    {
        if (_tpOpen && ShuffleOpen) return false; // v1.83.1 Shuffle opened from the picker: its overlay takes the pad (B returns to Shuffle)
        if (!_tpOpen)
        {
            // an A (or its repeat) that arrives just after Play closed the picker must not act on Continue under it
            if (cmd == NavCommand.Accept && Environment.TickCount64 - _tpClosedAt < AlSwallowMs && Environment.TickCount64 - _tpPlayedAt < AlSwallowMs) { Log.Info("v1.82.1 TV picker: A right after Play ignored"); return true; }
            return false;
        }
        if (OskOpen || TvSheetOpen) return false;
        _tpSheetPending = false; // a sheet closed earlier has finished its focus return by the next press
        var c = cmd.Plain();
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inside = f is { IsVisible: true } && _tpRoot!.IsAncestorOf(f);
        switch (c)
        {
            case NavCommand.Back: ClosePicker("B"); return true;
            case NavCommand.Window: return false; // ≡ keeps the Window menu
            case NavCommand.Menu: TpSurprise("X"); return true;
            case NavCommand.Details:
            {
                if (TpFocusedRow() is { } fr) { TpShowSpot(fr.Row, false, focus: true); return true; }
                if (inside && _tpSpot!.IsAncestorOf(f!) && _tpSpotRow is { } shown)
                {
                    // Y again: back to that game's row
                    var r = _tpRows.FirstOrDefault(x => x.Row.Id == shown.Id);
                    TpShowSpot(null, false, focus: false);
                    if (r.Box is not null) { _tpRoot!.UpdateLayout(); TpFocusRow(r, r.Play ?? r.Queue, "Y back"); }
                    else PadNavigator.SetFocus(_tpSurprise!.IsEnabled ? _tpSurprise : _tpChipBtns[0]);
                    TpFoot();
                }
                return true;
            }
            case NavCommand.Accept:
                if (inside) { PadNavigator.Activate(f!); return true; }
                PadNavigator.SetFocus(_tpSurprise!.IsEnabled ? _tpSurprise : _tpChipBtns[0]);
                return true;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                if (!inside) { PadNavigator.SetFocus(_tpSurprise!.IsEnabled ? _tpSurprise : _tpChipBtns[0]); TpFoot(); return true; }
                TpMove(c, f!);
                TpFoot();
                return true;
            default: return true; // LB / RB, triggers: nothing behind the picker moves
        }
    }

    private List<Button> TpChipsShown() => _tpChipBtns.Concat(new[] { _tpReset! }).Where(b => b.IsVisible).ToList();
    private List<Button> TpBarShown() => new[] { _tpUpdate!, _tpSurprise! }.Where(b => b.IsVisible && b.IsEnabled).ToList();
    private List<Button> TpSpotShown() => new[] { _tpSpotPlay!, _tpSpotQueue!, _tpSpotAgain! }.Where(b => b.IsVisible && b.IsEnabled).ToList();
    private List<Button> TpEmptyShown() => _tpRelax!.Children.OfType<Button>().Concat(new[] { _tpEmptyReset! }).Where(b => b.IsVisible).ToList();

    private void TpFocus(FrameworkElement t)
    {
        PadNavigator.SetFocus(t); OnTvFocus(t);
        Cue(UiCue.Navigate, "picker");
    }

    /// <summary>D-pad in the picker: chips → the count bar → results (Up / Down keep the column) ↔ the shown game at the right.</summary>
    private void TpMove(NavCommand dir, FrameworkElement f)
    {
        var chips = TpChipsShown(); var bar = TpBarShown(); var spot = _tpSpot!.IsVisible ? TpSpotShown() : new List<Button>();
        FrameworkElement? FirstResult(bool right = false)
        {
            if (_tpRows.Count > 0) { var r = _tpRows[0]; return right ? r.Queue : r.Play ?? r.Queue; }
            return TpEmptyShown().FirstOrDefault();
        }
        // a result row
        if (TpFocusedRow() is { } fr)
        {
            int i = _tpRows.FindIndex(x => ReferenceEquals(x.Box, fr.Box));
            bool onQueue = ReferenceEquals(f, fr.Queue);
            switch (dir)
            {
                case NavCommand.Up when i == 0: if (bar.LastOrDefault() is { } sb) TpFocus(sb); else if (chips.FirstOrDefault() is { } ch) TpFocus(ch); return;
                case NavCommand.Up or NavCommand.Down:
                {
                    int j = i + (dir == NavCommand.Down ? 1 : -1);
                    if (j < 0 || j >= _tpRows.Count) return;
                    var to = _tpRows[j];
                    var target = onQueue ? to.Queue : to.Play ?? to.Queue;
                    TpFocusRow(to, target, dir.ToString());
                    Cue(UiCue.Navigate, "picker rows");
                    return;
                }
                case NavCommand.Left when onQueue && fr.Play is not null: TpFocus(fr.Play); return;
                case NavCommand.Right when !onQueue: TpFocus(fr.Queue); return;
                case NavCommand.Right when spot.Count > 0: TpFocus(spot[0]); return;
            }
            return;
        }
        // the shown game
        if (f is Button spb && spot.Contains(spb))
        {
            int k = spot.IndexOf(spb);
            switch (dir)
            {
                case NavCommand.Up when k > 0: TpFocus(spot[k - 1]); return;
                case NavCommand.Up: if (bar.LastOrDefault() is { } sb) TpFocus(sb); return;
                case NavCommand.Down when k < spot.Count - 1: TpFocus(spot[k + 1]); return;
                case NavCommand.Left:
                    var r = _tpSpotRow is { } sr ? _tpRows.FirstOrDefault(x => x.Row.Id == sr.Id) : default;
                    if (r.Box is not null) { TpFocusRow(r, r.Queue, "Left from details"); Cue(UiCue.Navigate, "picker"); }
                    else if (FirstResult(right: true) is { } fr2) TpFocus(fr2);
                    return;
            }
            return;
        }
        // chips
        if (f is Button cb && chips.Contains(cb))
        {
            int k = chips.IndexOf(cb);
            switch (dir)
            {
                case NavCommand.Left when k > 0: TpFocus(chips[k - 1]); return;
                case NavCommand.Right when k < chips.Count - 1: TpFocus(chips[k + 1]); return;
                case NavCommand.Down: if (bar.LastOrDefault() is { } sb) TpFocus(sb); else if (FirstResult() is { } r0) TpFocus(r0); return;
            }
            return;
        }
        // the count bar (Update from VNDB, Surprise me)
        if (f is Button bb && bar.Contains(bb))
        {
            int k = bar.IndexOf(bb);
            switch (dir)
            {
                case NavCommand.Left when k > 0: TpFocus(bar[k - 1]); return;
                case NavCommand.Right when k < bar.Count - 1: TpFocus(bar[k + 1]); return;
                case NavCommand.Up: TpFocus(_tpLastChip is { IsVisible: true } lc ? lc : chips[0]); return;
                case NavCommand.Down:
                    if (_tpRows.Count > 0) { var r = _tpRows[0]; TpFocusRow(r, ReferenceEquals(bb, _tpSurprise) ? r.Queue : r.Play ?? r.Queue, "Down from the bar"); Cue(UiCue.Navigate, "picker"); }
                    else if (FirstResult() is { } e0) TpFocus(e0);
                    return;
            }
            return;
        }
        // the empty state: relax buttons and Reset all
        var empty = TpEmptyShown();
        if (f is Button eb && empty.Contains(eb))
        {
            int k = empty.IndexOf(eb);
            switch (dir)
            {
                case NavCommand.Left when k > 0: TpFocus(empty[k - 1]); return;
                case NavCommand.Right when k < empty.Count - 1: TpFocus(empty[k + 1]); return;
                case NavCommand.Down when k < empty.Count - 1: TpFocus(empty[^1]); return;
                case NavCommand.Up: if (bar.LastOrDefault() is { } sb) TpFocus(sb); else TpFocus(_tpLastChip is { IsVisible: true } lc ? lc : chips[0]); return;
            }
            return;
        }
        PadNavigator.Move(_tpRoot!, dir, null);
    }

    /// <summary>Keyboard in the TV picker: arrows move, Enter / Space press, I (or F2) shows details, X-like S = Surprise me, Esc closes.</summary>
    private bool TvPickKey(KeyEventArgs e)
    {
        if (!_tpOpen || OskOpen || TvSheetOpen) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        NavCommand? nav = key switch
        {
            Key.Escape or Key.Back => NavCommand.Back,
            Key.Up => NavCommand.Up, Key.Down => NavCommand.Down, Key.Left => NavCommand.Left, Key.Right => NavCommand.Right,
            Key.Enter or Key.Space => NavCommand.Accept,
            Key.I or Key.F2 when Keyboard.Modifiers == ModifierKeys.None => NavCommand.Details,
            Key.S when Keyboard.Modifiers == ModifierKeys.None => NavCommand.Menu,
            _ => null,
        };
        if (key == Key.F11) return false;
        if (nav is not { } n) { if (key is Key.Tab or Key.PageUp or Key.PageDown) { e.Handled = true; return true; } return false; }
        if (e.IsRepeat && n is NavCommand.Accept or NavCommand.Back or NavCommand.Menu or NavCommand.Details) { e.Handled = true; return true; }
        e.Handled = true;
        TvPickPad(n);
        return true;
    }

    // ---------- hints ----------

    private List<(string Pad, string Key, string Text, Action Run)> TpHints()
    {
        var h = new List<(string, string, string, Action)>();
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string tag = f?.Tag as string ?? "";
        var row = TpFocusedRow()?.Row ?? (_tpSpot?.IsAncestorOf(f ?? _tpRoot!) == true ? _tpSpotRow : null);
        string? a = tag switch
        {
            "pplay" or "splay" => "Play",
            "pqueue" or "squeue" => row?.IsQueued == true ? "Remove from Play Next" : "Add to Play Next",
            "psurprise" => "Surprise me",
            "sagain" => "Pick again",
            "preset" => "Reset filters",
            "prelax" => "Loosen this filter",
            "pupdate" => "Update from VNDB",
            _ when tag.StartsWith("pf-") => "Change filter",
            _ => null,
        };
        if (a is not null) h.Add(("A", "Enter", a, () => TvPickPad(NavCommand.Accept)));
        if (TpFocusedRow() is not null) h.Add(("Y", "I", "Details", () => TvPickPad(NavCommand.Details)));
        else if (_tpSpotRow is not null && f is not null && _tpSpot!.IsAncestorOf(f)) h.Add(("Y", "I", "Back to the list", () => TvPickPad(NavCommand.Details)));
        if (_tpSurprise?.IsEnabled == true && tag != "psurprise") h.Add(("X", "S", "Surprise me", () => TvPickPad(NavCommand.Menu)));
        h.Add(("B", "Esc", "Close", () => ClosePicker("footer")));
        return h;
    }

    private void TpFoot()
    {
        if (!_tpOpen || _tpFoot is null) return;
        AlGlyphs();
        _tpFoot.Children.Clear();
        foreach (var (p, k, t, run) in TpHints()) _tpFoot.Children.Add(AlHint(p, k, t, run, 23));
        QueueTvHints();
    }

    private void TpTvHints(Action<string, string, string, Action> add)
    {
        foreach (var (p, k, t, r) in TpHints()) add(p, k, t, r);
    }

    // ===================================================================================================================== verification

    /// <summary>v1.82.1 debug verbs (verification only): the TV picker's state, the focused row's place in its scroll view.</summary>
    private bool DebugV1821(string verb, string name)
    {
        switch (verb)
        {
            case "tpstate":
            {
                var f = PadNavigator.FocusOf(this) as FrameworkElement;
                string clip = "";
                if (TpFocusedRow() is { } fr && _tpScroll is not null)
                {
                    var vr = _tpScroll.TransformToAncestor(this).TransformBounds(new Rect(_tpScroll.RenderSize));
                    var br = fr.Box.TransformToAncestor(this).TransformBounds(new Rect(-6, -6, fr.Box.ActualWidth + 12, fr.Box.ActualHeight + 12));
                    clip = $"; row {_tpRows.FindIndex(x => ReferenceEquals(x.Box, fr.Box))} '{fr.Row.Title}' {br.Top:0}-{br.Bottom:0} in view {vr.Top:0}-{vr.Bottom:0} → {(br.Top >= vr.Top - 0.5 && br.Bottom <= vr.Bottom + 0.5 ? "inside" : "CLIPPED")}";
                }
                Log.Info($"Debug tpstate ({name}): open {_tpOpen}; rows {_tpRows.Count}; count '{_tpCount?.Text}'; filters {Describe(_pickFilter)}; spot {(_tpSpotRow is null ? "none" : $"'{_tpSpotRow.Title}' ({(_tpSpotSurprise ? "surprise" : "details")})")}; update {_tpUpdate?.Visibility}; surprise {_tpSurprise?.IsEnabled}; empty {_tpEmpty?.Visibility}; focus {PadNavigator.DescribeFocus(this)} tag {f?.Tag}{clip}; queue [{string.Join(", ", _vm.PlayNext.Select(q => q.Title))}]; hints [{string.Join(" · ", TpHints().Select(h => $"{(_tvPadPrompts ? h.Pad : h.Key)}:{h.Text}"))}]");
                return true;
            }
            case "tpopen": OpenPicker(name == "head" ? TvHeadPickLib : PadNavigator.FocusOf(this) as FrameworkElement, "debug"); return true;
            case "tprow":
            {
                // focus a result row's action by index (verification: a deep row, then the D-pad from there)
                var parts = name.Split(',');
                if (int.TryParse(parts[0], out int i) && i >= 0 && i < _tpRows.Count) { var r = _tpRows[i]; TpFocusRow(r, parts.Length > 1 && parts[1] == "queue" || r.Play is null ? r.Queue : r.Play, "debug"); TpFoot(); }
                Log.Info($"Debug tprow ({name}): focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
        }
        return false;
    }
}
