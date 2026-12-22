using System.Windows;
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
/// v1.21 TV choice sheet: the reading-status picker (and the status filter) in TV Mode as part of the scaled TV layout instead
/// of a context menu, so rows, labels and icons are as large as the other TV controls whatever the screen and its scaling. The
/// saved choice is marked (accent fill, bar and a "Saved" check); the row the controller is on has the white focus ring. Focus
/// starts on the saved choice; A chooses, B / Esc / a click outside cancel, and focus returns to the button that opened it.
/// </summary>
public partial class MainWindow
{
    private sealed record SheetRow(ReadingStatus? Icon, bool ShowIcon, string Label, bool Saved, string AutomationName, Action Choose)
    {
        /// <summary>v1.22: an icon-font glyph instead of a status icon.</summary>
        public string? Glyph { get; init; }
        /// <summary>v1.22: muted text on the right (the current status, how many collections…).</summary>
        public string? Note { get; init; }
        /// <summary>v1.22: the pill text of the saved / current choice ("Saved", "Showing", "Added").</summary>
        public string SavedText { get; init; } = "Saved";
        /// <summary>v1.22: a group heading (not a choice; focus skips it).</summary>
        public bool Heading { get; init; }
        /// <summary>v1.22: opens another page of the sheet (a chevron on the right); the sheet stays open.</summary>
        public bool Opens { get; init; }
        /// <summary>v1.22: the most important choice (accent icon, semibold).</summary>
        public bool Primary { get; init; }
        public bool Enabled { get; init; } = true;
        /// <summary>v1.22: a toggle that keeps the sheet open (the page redraws itself).</summary>
        public bool Stay { get; init; }
        /// <summary>v1.22: the row's id, so a page can come back to it (B from a sub-page).</summary>
        public string? Key { get; init; }
        /// <summary>v1.24: the shortcut for this row (a pad button: drawn as its Xbox glyph; keyboard: a key cap), never a bare letter.</summary>
        public (string Pad, string Key)? Shortcut { get; init; }
        /// <summary>v1.44.1 a second, muted line under the label (the label itself is never cut short for it).</summary>
        public string? Sub { get; init; }
        /// <summary>v1.44.1 a picture instead of the icon: its file (found or downloaded off the UI thread), decoded small and cached.</summary>
        public Func<Task<string?>>? Thumb { get; init; }
        /// <summary>v1.44.1 an already decoded picture (a library cover in memory) instead of <see cref="Thumb"/>.</summary>
        public ImageSource? ThumbImage { get; init; }
        public SheetThumb ThumbShape { get; init; } = SheetThumb.Wide;
        /// <summary>v1.61.2 a wallpaper's saved turn, crop and framing: the thumbnail is drawn as the wallpaper shows (16:9 box).</summary>
        public ArtFraming? ThumbFraming { get; init; }
        /// <summary>v1.56 a second action on the row: Right on the controller / keyboard, or a click on its chevron (A keeps <see cref="Choose"/>).</summary>
        public Action? Side { get; init; }
        public string SideName { get; init; } = "Actions";
        /// <summary>v1.61 a two-part switch drawn in place of the label (Browse's VN Library | Game Shelf); the current part is filled.</summary>
        public (string A, string B, int Current)? Segments { get; init; }
        /// <summary>v1.83 a ‹ value › row: the selected value is shown; Left / Right (and the ‹ › halves) step it, A steps forward.</summary>
        public string? Value { get; init; }
        public Action<int>? Step { get; init; }
    }

    /// <summary>v1.83 the rows' ‹ value › steppers.</summary>
    private readonly Dictionary<Button, Action<int>> _sheetSteps = new();
    /// <summary>v1.83 the hints drawn inside the card (the Quick menu's "A Select · B Close"); null = none.</summary>
    private StackPanel? _sheetCardHints;
    private bool _sheetLeftPanel;

    /// <summary>v1.61 the two-part switch in a compact row: both names, the current one on an accent pill (the row's A switches).</summary>
    private FrameworkElement SheetSegments((string A, string B, int Current) s, TextBlock label)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = label.Margin, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (text, i) in new[] { (s.A, 0), (s.B, 1) })
        {
            bool on = i == s.Current;
            var t = new TextBlock { Text = text, FontSize = 21, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, on ? "OnAccentBrush" : "T_FFEADFD9");
            var pill = new Border { CornerRadius = new CornerRadius(15), Padding = new Thickness(14, 3, 14, 5), Margin = new Thickness(0, 0, 6, 0), Child = t };
            if (on) pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            sp.Children.Add(pill);
        }
        Grid.SetColumn(sp, 1);
        return sp;
    }

    /// <summary>v1.56 the rows' side actions (Right / the chevron).</summary>
    private readonly Dictionary<Button, (Action Run, string Name)> _sheetSide = new();

    private enum SheetThumb { Wide, Poster, Round }

    private bool TvSheetOpen => TvSheet.Visibility == Visibility.Visible;
    private FrameworkElement? _tvSheetAnchor;
    private string _tvSheetName = "";
    /// <summary>v1.22: B on a sub-page goes back to its parent page instead of closing.</summary>
    private Action? _tvSheetBack;
    /// <summary>v1.22: run when the sheet closes without a choice (B / Esc / click outside) instead of refocusing the anchor.</summary>
    private Action? _tvSheetOnCancel;

    private void OpenTvSheet(string title, string subtitle, IReadOnlyList<SheetRow> rows, FrameworkElement anchor, string name, Action? back = null, string? focusKey = null, Action? onCancel = null, double width = 660,
        FrameworkElement? preview = null, bool previewPage = false, bool quiet = false, bool hintColumn = false, bool compact = false,
        bool leftPanel = false, IReadOnlyList<(string Pad, string Key, string Text, NavCommand Cmd)>? cardHints = null)
    {
        // v1.83 the Quick menu: a compact panel on the left with the artwork visible to the right (a scrim that fades out to the right)
        _sheetLeftPanel = leftPanel;
        TvSheetCard.HorizontalAlignment = HorizontalAlignment.Center; // v1.83.1 the Quick menu is centred too (1.83 anchored it near the top left)
        SyncSheetCardHints(cardHints);
        // v1.61 compact (Muted Browse): a small panel of icon + label rows; every open sets these back, so other sheets are unchanged
        TvSheetCard.Padding = compact ? new Thickness(26, 22, 26, 14) : new Thickness(36, 32, 36, 24);
        TvSheetCard.CornerRadius = new CornerRadius(compact ? 22 : 28);
        TvSheetTitle.FontSize = leftPanel ? 46 : compact ? 30 : 36; // v1.83 the Quick menu's title is large (two lines at most)
        // v1.61.3 compact: the title keeps its own line and a fixed gap above the rows (the rows scroll under it; 1.61.2's -12 overlap made
        // the first row's focus glow reach into the title), on every TV UI size
        TvSheetTitle.LineHeight = leftPanel ? 54 : compact ? 38 : 44;
        TvSheetSubtitle.FontSize = leftPanel ? 24 : 21;
        TvSheetScroll.Margin = compact ? new Thickness(-26, 4, -26, -16) : new Thickness(-26, -12, -26, -16);
        if (!quiet) Cue(UiCue.Confirm, $"sheet '{name}' opened"); // v1.28 (inside a B input this is dropped: B plays Back)
        int sheetVer = ++_tvSheetVersion;
        TvSheetCard.Width = width;
        // v1.44.1 a picture above the rows (the avatar's round crop), and the page preview: the card sits low over a light scrim so
        // the page behind it (the background being tried, with its colours) is what you judge
        TvSheetPreview.Content = preview;
        TvSheetPreview.Visibility = preview is null ? Visibility.Collapsed : Visibility.Visible;
        _tvSheetPreviewPage = previewPage;
        // v1.83.1 the Quick menu: centred on both axes in the TV viewport by its final measured size (equal margins; its rows scroll inside)
        TvSheetCard.VerticalAlignment = previewPage ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        TvSheetCard.Margin = leftPanel ? new Thickness(40) : new Thickness(0, 0, 0, previewPage ? 190 : 94);
        TvSheetScrim.Background = previewPage ? PreviewScrim : MutedOn ? MutedSheetScrim : SheetScrim; // v1.61 (v1.83.1 the centred Quick menu: the even scrim)
        TvSheetScroll.MaxHeight = Math.Clamp(TvOverlayRoom() - 170, 300, 760); // v1.24: the card stays on screen at every TV UI size (v1.25: FitTvSheet ends it on a whole row)
        TvSheetScrimGhost.BeginAnimation(OpacityProperty, null); TvSheetScrimGhost.Visibility = Visibility.Collapsed; // v1.24: back to a menu: no double dimming
        _pad.LeftStickCaptured = false; // v1.44.2 only a framing sheet takes the left stick (it sets it again after opening)
        _tvSheetAnchor = anchor;
        _tvSheetName = name;
        _tvSheetBack = back;
        _tvSheetOnCancel = onCancel;
        TvSheetTitle.Text = title;
        TvSheetTitle.ToolTip = title;
        TvSheetFullName.Visibility = Visibility.Collapsed;
        TvSheetSubtitle.Text = subtitle;
        TvSheetSubtitle.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvSheetSubtitle.Margin = new Thickness(0, 6, 0, compact ? 14 : 28);
        TvSheetRows.Children.Clear();
        _tvSheetShortcuts.Clear();
        _sheetSide.Clear();
        _sheetSteps.Clear();
        _sheetLabels.Clear();
        _sheetRowKeys.Clear();
        TvSheetScroll.ScrollToTop();
        Button? focus = null, keyed = null;
        bool firstHeading = true;
        // v1.48 hint column (Add to Game Shelf): icons, titles and hints in three aligned columns, rows spaced so the focus ring has
        // room; when the card is too narrow for a title and its hint side by side, every hint goes under its title instead
        var cols = hintColumn ? SheetHintLayout(rows, width) : (Stacked: false, TitleW: 0.0);
        // v1.50 hint-column sheets with a current choice keep a column of their own for its check mark, so the pill can't cover a hint
        bool markColumn = hintColumn && rows.Any(x => x.Saved && !x.Heading);
        TvSheetRows.SetValue(Grid.IsSharedSizeScopeProperty, hintColumn);
        foreach (var r in rows)
        {
            if (r.Heading)
            {
                TvSheetRows.Children.Add(new TextBlock
                {
                    Text = r.Label.ToUpperInvariant(), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentBrush"),
                    Margin = new Thickness(6, firstHeading ? 0 : 14, 0, 10),
                });
                firstHeading = false;
                continue;
            }
            var row = new Button { Style = (Style)FindResource("TvSheetRow"), Tag = r.Saved ? "saved" : null, IsEnabled = r.Enabled };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (hintColumn && !cols.Stacked)
            {
                grid.ColumnDefinitions[1].Width = new GridLength(cols.TitleW);
                grid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            }
            // v1.83.1 the chevron has a trailing slot of its own (column 3): a long hint or value ends (…) before it with a gap, never under it
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var trail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(trail, 3);
            if (markColumn) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SheetMarkW) });
            FrameworkElement icon = r.Thumb is not null || r.ThumbImage is not null ? SheetThumbBox(r.ThumbShape, r.Thumb, r.ThumbImage, sheetVer, r.ThumbFraming)
                : r.Glyph is { } g
                ? new TextBlock { Text = g, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 30, Width = 40, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource(r.Primary ? "AccentBrush" : "T_FFF8F1EC") }
                : r.ShowIcon ? new StatusIcon { Status = r.Icon, Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center }
                : new Border { Width = 40, Height = 40 };
            grid.Children.Add(icon);
            if (compact && icon is TextBlock ct) { ct.FontSize = 24; ct.Width = 32; }
            // v1.46 a long name wraps to a second line (the row grows); past two lines it ends in … and the full name shows under the list
            var label = new TextBlock { Text = r.Label, FontSize = 28, FontWeight = r.Saved || r.Primary ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(22, 0, 12, 2),
                VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC"), TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap, LineHeight = 35, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 72 };
            string? sub = r.Sub;
            if (hintColumn && cols.Stacked && r.Note is { Length: > 0 }) { sub = r.Note; label.TextWrapping = TextWrapping.NoWrap; } // v1.48 narrow: the hint under its title
            if (hintColumn) row.Margin = new Thickness(0, 0, 0, 20); // v1.48 room for the ring (6 px) and its glow between rows
            if (sub is { Length: > 0 } subText)
            {
                // v1.44.1 two lines: the label keeps its full width, the detail (an artwork's title, a date) goes under it
                label.Margin = new Thickness(0);
                var lines = new StackPanel { Margin = new Thickness(22, 0, 12, 2), VerticalAlignment = VerticalAlignment.Center };
                lines.Children.Add(label);
                lines.Children.Add(new TextBlock { Text = subText, FontSize = 21, Margin = new Thickness(0, 2, 0, 0), Foreground = (Brush)FindResource("T_FFEADFD9"), TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = hintColumn ? TextWrapping.Wrap : TextWrapping.NoWrap });
                Grid.SetColumn(lines, 1);
                grid.Children.Add(lines);
                row.Height = double.NaN; row.MinHeight = 100; row.Padding = new Thickness(0, 10, 0, 10);
            }
            else
            {
                Grid.SetColumn(label, 1);
                grid.Children.Add(label);
            }
            if (compact)
            {
                label.FontSize = 24; label.Margin = new Thickness(16, 0, 8, 1);
                row.Height = double.NaN; row.MinHeight = 56; row.Padding = new Thickness(0, 2, 0, 2); row.Margin = new Thickness(0, 0, 0, 6);
                // no box around every row: only the focused one is outlined (the row's ring), the saved one keeps its fill
                row.Resources["T_66150F11"] = Brushes.Transparent; row.Resources["T_4DF4ECE7"] = Brushes.Transparent;
                if (r.Segments is { } seg) { grid.Children.Remove(label); grid.Children.Add(SheetSegments(seg, label)); }
            }
            else if (r.Thumb is not null || r.ThumbImage is not null) { row.Height = double.NaN; row.MinHeight = r.ThumbShape == SheetThumb.Wide ? 100 : 104; }
            else if (sub is not { Length: > 0 }) { row.Height = double.NaN; row.MinHeight = 78; row.Padding = new Thickness(0, 8, 0, 8); } // v1.46 grows for a second line
            if (hintColumn && !cols.Stacked) { label.TextWrapping = TextWrapping.NoWrap; row.MinHeight = 86; }
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (hintColumn && r.Note is { Length: > 0 } hint && !cols.Stacked)
            {
                // v1.83.1 at most two lines, ending in … (the chevron's own slot follows; 1.83 drew a long hint under it)
                var ht = new TextBlock { Text = hint, FontSize = 22, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Right,
                    LineHeight = 28, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxHeight = 57,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 1), Foreground = (Brush)FindResource("T_FFEADFD9") };
                System.Windows.Automation.AutomationProperties.SetName(ht, "Row value");
                Grid.SetColumn(ht, 2);
                grid.Children.Add(ht);
                right.HorizontalAlignment = HorizontalAlignment.Right;
            }
            else if (hintColumn && cols.Stacked) { }
            else if (r.Note is { Length: > 0 } note)
                right.Children.Add(new TextBlock { Text = note, FontSize = 22, Margin = new Thickness(0, 0, r.Saved ? 14 : 0, 1), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFEADFD9"),
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(160, width * 0.42), Name = "RowValue" }); // v1.83.1 a long value ends in … before the chevron's slot
            if (r.Value is { } value)
            {
                // v1.83 ‹ value ›: the selected value itself (never the next one), the halves step it with the mouse
                var prev = new TextBlock { Text = "\uE76B", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 19, Padding = new Thickness(12, 6, 12, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") };
                var next = new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 19, Padding = new Thickness(12, 6, 12, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") };
                var vt = new TextBlock { Text = value, FontSize = 28, FontWeight = FontWeights.SemiBold, MinWidth = 230, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") };
                System.Windows.Automation.AutomationProperties.SetName(vt, "Value");
                var stepper = r.Step;
                prev.MouseLeftButtonDown += (_, e) => e.Handled = true; next.MouseLeftButtonDown += (_, e) => e.Handled = true;
                prev.MouseLeftButtonUp += (_, e) => { e.Handled = true; PadNavigator.SetFocus(row); stepper?.Invoke(-1); };
                next.MouseLeftButtonUp += (_, e) => { e.Handled = true; PadNavigator.SetFocus(row); stepper?.Invoke(1); };
                right.Children.Add(prev); right.Children.Add(vt); right.Children.Add(next);
                right.HorizontalAlignment = HorizontalAlignment.Right;
            }
            if (r.Shortcut is { } sc)
                right.Children.Add(_tvPadPrompts ? PadGlyph(sc.Pad, 0.8) : new Border
                {
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 1, 9, 3), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center,
                    BorderBrush = (Brush)FindResource("T_8CF4ECE7"),
                    Child = new TextBlock { Text = sc.Key, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("T_FFEADFD9") },
                });
            if (r.Saved && markColumn)
            {
                // v1.50 its own column: an accent check in a ring (the row's label is semibold too); the name says "selected"
                var mark = new Border
                {
                    Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = (Brush)FindResource("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center, ToolTip = r.SavedText,
                    Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("OnAccentBrush") },
                };
                Grid.SetColumn(mark, 4);
                grid.Children.Add(mark);
            }
            else if (r.Saved)
            {
                right.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 4, 16, 6), VerticalAlignment = VerticalAlignment.Center,
                    Background = (Brush)FindResource("AccentBrush"),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 18, Margin = new Thickness(0, 3, 9, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("OnAccentBrush") },
                            new TextBlock { Text = r.SavedText, FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("OnAccentBrush") },
                        },
                    },
                });
            }
            if (r.Side is { } side)
            {
                // v1.56 the chevron is its own target: a click there opens the row's actions (the row's own click is not raised)
                var chev = new Border { Background = Brushes.Transparent, Padding = new Thickness(14, 6, 6, 6), Margin = new Thickness(r.Saved ? 6 : 0, 0, -6, 0), Cursor = Cursors.Hand, ToolTip = r.SideName,
                    Child = new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") } };
                System.Windows.Automation.AutomationProperties.SetName(chev, $"{r.SideName}: {r.Label}");
                chev.PreviewMouseLeftButtonDown += (_, e) => { e.Handled = true; Log.Info($"TV sheet '{_tvSheetName}': chevron → {r.SideName} of '{r.Label}'"); side(); };
                trail.Children.Add(chev);
            }
            else if (r.Opens)
                trail.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 20, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("MutedBrush") });
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            if (trail.Children.Count > 0) { trail.Margin = new Thickness(16, 0, 0, 0); System.Windows.Automation.AutomationProperties.SetName(trail, "Row chevron"); grid.Children.Add(trail); }
            row.Content = grid;
            var choose = r.Choose;
            bool opens = r.Opens || r.Stay;
            row.Click += (_, _) => { if (opens) choose(); else CloseTvSheet("chosen", choose); };
            System.Windows.Automation.AutomationProperties.SetName(row, r.AutomationName + (r.Saved ? $" ({r.SavedText.ToLowerInvariant()})" : ""));
            row.GotKeyboardFocus += (_, _) => row.BringIntoView(new Rect(0, -26, row.ActualWidth, row.ActualHeight + 52)); // v1.24: with its glow
            var fullLabel = r.Label;
            _sheetLabels[row] = (label, fullLabel);
            if (r.Key is { } rowKey) _sheetRowKeys[row] = rowKey;
            if (r.Side is { } sideRun) _sheetSide[row] = (sideRun, r.SideName);
            if (r.Step is { } stepRun) _sheetSteps[row] = stepRun;
            row.GotFocus += (_, _) => ShowSheetFullName(label, fullLabel); // logical focus too (an inactive window)
            row.LostFocus += (_, _) => ShowSheetFullName(null, null);
            row.MouseEnter += (_, _) => ShowSheetFullName(label, fullLabel);
            TvSheetRows.Children.Add(row);
            if (r.Shortcut is { } shortcut && r.Enabled) _tvSheetShortcuts[shortcut.Pad] = row; // v1.25: the badge's button really works
            if (r.Saved && r.Enabled) focus ??= row;
            if (focusKey is not null && r.Key == focusKey && r.Enabled) keyed = row;
        }
        bool wasOpen = TvSheet.Visibility == Visibility.Visible;
        TvSheet.Visibility = Visibility.Visible;
        if (Animate && !quiet) PanelEntrance(TvSheetCard, wasOpen ? 120 : 150, wasOpen ? 6 : 14); // v1.25: same entrance as every TV panel (a sub-page: shorter)
        var first = keyed ?? focus ?? TvSheetRows.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled);
        Dispatcher.BeginInvoke(() => { FitTvSheet(); if (first is not null) PadNavigator.SetFocus(first); if (first is not null && _sheetLabels.TryGetValue(first, out var fl)) ShowSheetFullName(fl.Label, fl.Full); else ShowSheetFullName(null, null); QueueTvHints(); }, DispatcherPriority.Loaded);
        Log.Info($"TV sheet '{name}' opened: {rows.Count(x => !x.Heading)} rows, saved {rows.FirstOrDefault(r => r.Saved)?.Label ?? "none"}; focus on {(keyed is not null ? $"'{focusKey}'" : focus is null ? "the first row" : "the saved row")}");
    }

    /// <summary>
    /// v1.46 the full name under the list when the focused row's label (or else the sheet's title) is cut short: the predictable
    /// fallback for an exceptionally long title. Nothing shows while everything fits.
    /// </summary>
    private readonly Dictionary<Button, (TextBlock Label, string Full)> _sheetLabels = new();
    /// <summary>v1.52 each row's key, so a page redrawn in the background (a list that arrived) keeps the focused row.</summary>
    private readonly Dictionary<Button, string> _sheetRowKeys = new();

    private string? FocusedSheetKey() =>
        TvSheetOpen && PadNavigator.FocusOf(this) is Button b && _sheetRowKeys.TryGetValue(b, out var k) ? k : null;

    private void ShowSheetFullName(TextBlock? label, string? full)
    {
        string? text = label is not null && full is not null && IsCut(label) ? full : IsCut(TvSheetTitle) ? TvSheetTitle.Text : null;
        TvSheetFullName.Text = text ?? "";
        TvSheetFullName.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;

        static bool IsCut(TextBlock t)
        {
            if (t.ActualWidth <= 0 || string.IsNullOrEmpty(t.Text)) return false;
            var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight, FontFamily = t.FontFamily, TextWrapping = TextWrapping.Wrap,
                LineHeight = t.LineHeight, LineStackingStrategy = t.LineStackingStrategy };
            probe.Measure(new Size(t.ActualWidth, double.PositiveInfinity));
            return probe.DesiredSize.Height > t.ActualHeight + 1;
        }
    }

    /// <summary>
    /// v1.25 a sheet taller than the screen (8 rows at Large TV UI on 1080p) ends on a whole row instead of half a row, and its
    /// bottom edge fades while more rows are below (the fade goes once the last row is in view).
    /// </summary>
    private void FitTvSheet()
    {
        double limit = Math.Clamp(TvOverlayRoom() - 170, 300, 760);
        TvSheetScroll.MaxHeight = limit;
        TvSheetScroll.UpdateLayout();
        double top = TvSheetRows.Margin.Top, glow = TvSheetRows.Margin.Bottom + 10;
        if (TvSheetRows.ActualHeight + top + TvSheetRows.Margin.Bottom <= limit) { UpdateTvSheetFade(); return; }
        double fit = 0;
        foreach (var row in TvSheetRows.Children.OfType<FrameworkElement>().Where(r => r.IsVisible))
        {
            double bottom;
            try { bottom = row.TransformToAncestor(TvSheetRows).Transform(new Point(0, row.ActualHeight)).Y + top; } catch (InvalidOperationException) { continue; }
            if (bottom + glow <= limit) fit = bottom + glow; else break;
        }
        if (fit > 200) TvSheetScroll.MaxHeight = fit;
        UpdateTvSheetFade();
    }

    private bool _tvSheetFadeHooked;

    private void UpdateTvSheetFade()
    {
        if (!_tvSheetFadeHooked) { _tvSheetFadeHooked = true; TvSheetScroll.ScrollChanged += (_, _) => UpdateTvSheetFade(); }
        bool more = TvSheetScroll.ScrollableHeight - TvSheetScroll.VerticalOffset > 1;
        if (!more) { TvSheetScroll.OpacityMask = null; return; }
        if (TvSheetScroll.OpacityMask is not null) return;
        TvSheetScroll.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Black, 0), new(Colors.Black, 0.86), new(Color.FromArgb(0x30, 0, 0, 0), 1),
        }, new Point(0, 0), new Point(0, 1));
    }

    private void CloseTvSheet(string how, Action? choose)
    {
        if (!TvSheetOpen) return;
        _pad.LeftStickCaptured = false; // v1.44.2
        TvSheet.Visibility = Visibility.Collapsed;
        FadeTvSheetScrim();
        TvSheetRows.Children.Clear();
        TvSheetPreview.Content = null; // v1.44.1
        ++_tvSheetVersion;             // v1.44.1 thumbnails still loading are dropped
        Log.Info($"TV sheet '{_tvSheetName}' closed ({how})");
        var anchor = _tvSheetAnchor;
        // v1.22: "restore" puts focus back where the sheet was opened from (the game), also after a choice.
        var restore = _tvSheetOnCancel;
        bool detailsBefore = TvDetailsOpen;
        int overlayBefore = OverlaySignature(); // v1.26: a sheet over a page (My Collections) still restores focus on that page
        var focusBefore = PadNavigator.FocusOf(this);
        _tvSheetAnchor = null;
        _tvSheetBack = null;
        _tvSheetOnCancel = null;
        if (choose is not null) CueAction(UiCue.Confirm, $"sheet '{_tvSheetName}' choice", choose); // v1.28: one cue (Launch for Play)
        Dispatcher.BeginInvoke(() =>
        {
            // v1.22: a choice that opened another sheet, an overlay, Details or a screen keeps its own focus.
            if (TvSheetOpen || OskOpen || OverlaySignature() != overlayBefore || (TvDetailsOpen && !detailsBefore)) { QueueTvHints(); return; }
            // The choice already put focus somewhere on screen (e.g. Open collection → its first game): keep it.
            if (choose is not null && PadNavigator.FocusOf(this) is FrameworkElement now && !ReferenceEquals(now, focusBefore) && now.IsVisible
                && TvRoot.IsAncestorOf(now) && !TvSheet.IsAncestorOf(now)) { QueueTvHints(); return; }
            if (restore is not null) { restore(); QueueTvHints(); return; }
            // v1.45: a sheet opened from a Series poster goes back to that poster (the open shelf counts as an overlay, so before
            // this focus fell to the window and the next D-pad press had to find the poster again).
            bool anchorInSeries = SeriesOpen && anchor is not null && _seriesRoot!.IsAncestorOf(anchor);
            if (anchor is { IsVisible: true } && (!OverlayOpen || anchorInSeries)) { PadNavigator.SetFocus(anchor); if (TvDetails.IsAncestorOf(anchor)) TvDetailsReveal(anchor); }
            else if (anchor is not null && MutedOn && TvHeadFilters.IsVisible && (TvFilterBar.IsAncestorOf(anchor) || TvCollectionsToolbar.IsAncestorOf(anchor) || TvWantToolbar.IsAncestorOf(anchor) || ReferenceEquals(anchor, TvQueueViewButton) || _gsBar?.IsAncestorOf(anchor) == true)) PadNavigator.SetFocus(TvHeadFilters); // v1.61.2 every page's Sort / View // v1.61.1 a toolbar control that lives in Filters now
            else EnsureTvFocus();
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// v1.24: the dimmed backdrop fades out instead of vanishing in one frame, so a choice that opens something (Details slides
    /// in) looks the same as opening it directly. A plain brush, so it costs nothing while the panel slides.
    /// </summary>
    private void FadeTvSheetScrim()
    {
        if (!Animate || _tvSheetPreviewPage) return; // v1.44.1 the preview's scrim is nearly clear: nothing to fade
        var a = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() };
        a.Completed += (_, _) => { TvSheetScrimGhost.BeginAnimation(OpacityProperty, null); TvSheetScrimGhost.Opacity = 0; TvSheetScrimGhost.Visibility = Visibility.Collapsed; };
        TvSheetScrimGhost.Visibility = Visibility.Visible;
        TvSheetScrimGhost.BeginAnimation(OpacityProperty, a);
    }

    // ---------- v1.44.1 thumbnails and the preview placement ----------

    private int _tvSheetVersion;
    private bool _tvSheetPreviewPage;
    private static Brush SheetBrush(Brush b) { b.Freeze(); return b; }
    private static readonly Brush SheetScrim = SheetBrush(new SolidColorBrush(Color.FromArgb(0xB3, 0x08, 0x05, 0x06)));
    private static readonly Brush PreviewScrim = SheetBrush(new SolidColorBrush(Color.FromArgb(0x1A, 0x08, 0x05, 0x06)));
    /// <summary>v1.83 the Quick menu: dark under the panel, the artwork clear to the right.</summary>
    private static readonly Brush LeftPanelScrim = SheetBrush(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromArgb(0xB0, 0x06, 0x08, 0x0E), 0), new(Color.FromArgb(0x80, 0x06, 0x08, 0x0E), 0.45), new(Color.FromArgb(0x26, 0x06, 0x08, 0x0E), 1),
    }, new Point(0, 0), new Point(1, 0)));

    /// <summary>v1.83 hints inside the card (under the rows); each one works with a click too.</summary>
    private void SyncSheetCardHints(IReadOnlyList<(string Pad, string Key, string Text, NavCommand Cmd)>? hints)
    {
        if (_sheetCardHints is null)
        {
            if (hints is null) return;
            _sheetCardHints = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 4) };
            System.Windows.Automation.AutomationProperties.SetName(_sheetCardHints, "Sheet hints");
            ((Panel)TvSheetCard.Child).Children.Add(_sheetCardHints);
        }
        _sheetCardHints.Children.Clear();
        _sheetCardHints.Visibility = hints is null || !ControlGuide ? Visibility.Collapsed : Visibility.Visible;
        if (hints is null) return;
        foreach (var (pad, key, text, cmd) in hints)
        {
            var c = cmd;
            _sheetCardHints.Children.Add(HintView(_tvPadPrompts ? pad : key, text, _tvPadPrompts, () => HandleTvSheetPad(c)));
        }
    }

    /// <summary>Decoded sheet thumbnails (path|width), most recent first; shared by every sheet so reopening a list is instant.</summary>
    private readonly Dictionary<string, BitmapSource> _sheetThumbs = new();
    private readonly LinkedList<string> _sheetThumbOrder = new();

    private FrameworkElement SheetThumbBox(SheetThumb shape, Func<Task<string?>>? source, ImageSource? image, int sheetVer, ArtFraming? framing = null)
    {
        (double w, double h) = shape switch { SheetThumb.Poster => (58.0, 82.0), SheetThumb.Round => (76.0, 76.0), _ => (132.0, 74.0) };
        var box = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(shape == SheetThumb.Round ? h / 2 : 8), VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)FindResource("T_40F4ECE7"), Margin = new Thickness(0, 0, shape == SheetThumb.Wide ? 2 : 0, 0),
        };
        if (shape == SheetThumb.Round) box.Clip = new EllipseGeometry(new Point(w / 2, h / 2), w / 2, h / 2);
        if (image is not null || source is null)
        {
            if (image is not null) box.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = shape == SheetThumb.Wide ? AlignmentY.Center : AlignmentY.Top };
            return box;
        }
        int decode = shape == SheetThumb.Wide ? 264 : 160;
        Task.Run(async () =>
        {
            string? path = null;
            try { path = await source(); } catch (Exception ex) { Log.Warn($"TV sheet thumbnail not found: {ex.Message}"); }
            if (path is null || !System.IO.File.Exists(path)) return (Key: (string?)null, Bmp: (BitmapSource?)null);
            string key = $"{path}|{decode}";
            lock (_sheetThumbs) if (_sheetThumbs.TryGetValue(key, out var hit)) return (Key: key, Bmp: hit);
            var bmp = Art.Load(path, decode);
            if (bmp is { IsFrozen: false, CanFreeze: true }) bmp.Freeze();
            return (Key: key, Bmp: bmp);
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || t.Result.Bmp is not { } bmp || sheetVer != _tvSheetVersion) return;
            lock (_sheetThumbs)
            {
                if (!_sheetThumbs.ContainsKey(t.Result.Key!)) { _sheetThumbs[t.Result.Key!] = bmp; _sheetThumbOrder.AddFirst(t.Result.Key!); }
                while (_sheetThumbOrder.Count > 120) { _sheetThumbs.Remove(_sheetThumbOrder.Last!.Value); _sheetThumbOrder.RemoveLast(); }
            }
            if (framing is not null) // v1.61.2 a wallpaper as it is framed (turn, crop, focus, zoom)
            {
                var fi = WallThumbImage(framing); fi.Source = bmp;
                box.Child = fi; box.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 8, 8);
                return;
            }
            // a tall poster shows its upper part (faces), as the avatar crop does; everything else is centred
            var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill, AlignmentY = shape == SheetThumb.Wide ? AlignmentY.Center : AlignmentY.Top };
            brush.Freeze();
            box.Background = brush;
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    /// <summary>v1.25 rows that show a controller badge (Y Details, X More actions): that button runs the row.</summary>
    private readonly Dictionary<string, Button> _tvSheetShortcuts = new();

    private void HandleTvSheetPad(NavCommand cmd)
    {
        if (HandleFramerPad(cmd)) { QueueTvHints(); return; } // v1.44.2 framing a picture: D-pad nudges, never moves focus
        if (cmd == NavCommand.MenuRepeat) return; // v1.82.1 a held X never acts on a sheet
        if ((cmd == NavCommand.Details && _tvSheetShortcuts.TryGetValue("Y", out var sb)) || (cmd == NavCommand.Menu && _tvSheetShortcuts.TryGetValue("X", out sb))
            || (cmd == NavCommand.Window && _tvSheetShortcuts.TryGetValue("≡", out sb))) // v1.83 ≡ (the Menu button) on a row that shows it
        {
            Log.Info($"TV sheet '{_tvSheetName}': {(cmd == NavCommand.Details ? "Y" : cmd == NavCommand.Menu ? "X" : "≡")} → '{System.Windows.Automation.AutomationProperties.GetName(sb)}'");
            PadNavigator.SetFocus(sb);
            PadNavigator.Activate(sb);
            QueueTvHints();
            return;
        }
        if (cmd == NavCommand.Back && SteamPickConfirmExit("B")) { QueueTvHints(); return; } // v1.53 a pending selection isn't dropped silently
        var rows = TvSheetRows.Children.OfType<Button>().Where(b => b.IsEnabled && b.IsVisible).ToList();
        var f = PadNavigator.FocusOf(this) as Button;
        int i = f is null ? -1 : rows.IndexOf(f);
        switch (cmd)
        {
            case NavCommand.Up or NavCommand.Down:
                if (rows.Count == 0) break;
                // Stops at the ends (no wrap): from the couch, holding Down lands on the last row instead of cycling.
                int next = i < 0 ? 0 : Math.Clamp(i + (cmd == NavCommand.Down ? 1 : -1), 0, rows.Count - 1);
                PadNavigator.SetFocus(rows[next]);
                if (next == 0) TvSheetScroll.ScrollToTop(); // v1.22: a group heading above the first row comes back into view
                break;
            case NavCommand.Left or NavCommand.Right when i >= 0 && _sheetSteps.TryGetValue(rows[i], out var stepAct): // v1.83 ‹ value ›
                Cue(UiCue.Navigate, "sheet value");
                stepAct(cmd == NavCommand.Right ? 1 : -1);
                break;
            case NavCommand.Right when i >= 0 && _sheetSide.TryGetValue(rows[i], out var sideAct): // v1.56 the row's actions
                Log.Info($"TV sheet '{_tvSheetName}': Right → {sideAct.Name} of '{System.Windows.Automation.AutomationProperties.GetName(rows[i])}'");
                Cue(UiCue.Confirm, "sheet row actions");
                sideAct.Run();
                break;
            case NavCommand.Accept:
                if (i >= 0) PadNavigator.Activate(rows[i]);
                else if (rows.Count > 0) PadNavigator.SetFocus(rows[0]);
                break;
            case NavCommand.Back when _tvSheetBack is { } back:
                Log.Info($"TV sheet '{_tvSheetName}': B → previous page");
                Cue(UiCue.Back, "sheet: back to the previous page"); // v1.28
                int verBack = _tvSheetVersion;
                back(); // v1.22: a sub-page goes back to its parent page
                // v1.54 a way back that opens no other sheet (back to a Details frame, the Game menu's control): the sheet goes away
                // quietly (no restore; the way back already placed focus). Before, it stayed on screen over the place it returned to.
                Dispatcher.BeginInvoke(() =>
                {
                    if (!TvSheetOpen || _tvSheetVersion != verBack) return;
                    _pad.LeftStickCaptured = false;
                    TvSheet.Visibility = Visibility.Collapsed; FadeTvSheetScrim(); TvSheetRows.Children.Clear(); TvSheetPreview.Content = null; ++_tvSheetVersion;
                    _tvSheetAnchor = null; _tvSheetBack = null; _tvSheetOnCancel = null;
                    Log.Info($"TV sheet '{_tvSheetName}' closed (B: its way back opened no other sheet)");
                    QueueTvHints();
                }, DispatcherPriority.Background);
                break;
            case NavCommand.Back or NavCommand.Menu or NavCommand.Details:
                CloseTvSheet(cmd == NavCommand.Back ? "B" : cmd.ToString(), null);
                break;
        }
        QueueTvHints();
    }

    private bool TvSheetKey(KeyEventArgs e)
    {
        if (!TvSheetOpen) return false;
        if (FramerKey(e.Key)) return true; // v1.44.2 arrows nudge, PgUp / PgDn zoom, F Fill / Fit, C Reset framing
        switch (e.Key)
        {
            case Key.Up: HandleTvSheetPad(NavCommand.Up); return true;
            case Key.Down: HandleTvSheetPad(NavCommand.Down); return true;
            case Key.Enter or Key.Space: HandleTvSheetPad(NavCommand.Accept); return true;
            case Key.Escape or Key.Back: HandleTvSheetPad(NavCommand.Back); return true; // v1.22: Esc on a sub-page = back
            case Key.Right: HandleTvSheetPad(NavCommand.Right); return true; // v1.56 a row's actions
            case Key.Left: HandleTvSheetPad(NavCommand.Left); return true; // v1.83 a ‹ value › row steps back
            case Key.Tab: return true; // focus stays in the sheet
        }
        return false;
    }

    private void TvSheetScrim_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseTvSheet("click outside", null);
    }

    /// <summary>TV: set one edition's reading status (Reading, On hold, Finished, Plan to read, Clear status).</summary>
    private void OpenTvStatusSheet(EntryViewModel vm, FrameworkElement anchor, Action? back = null, Action? restore = null)
    {
        var rows = new List<SheetRow>();
        foreach (ReadingStatus? st in ReadingStatusText.All.Cast<ReadingStatus?>().Append(null))
        {
            var status = st;
            bool saved = status is not null && status == vm.Status;
            string label = status is null ? "Clear status" : ReadingStatusText.Name(status, GamesActive); // v1.65 Game Shelf: Playing
            rows.Add(new SheetRow(status, true, label, saved, $"Status: {label}", () => SetReadingStatus(vm, status)));
        }
        OpenTvSheet(GamesActive ? "Status" : "Reading status", $"{vm.Title} · set by you; launching never changes it", rows, anchor, "reading status", back: back, onCancel: restore,
            width: back is null ? 660 : TvMenuWidth); // v1.22: from the game menu, B goes back to it
        if (vm.Status is null && TvSheetRows.Children.OfType<Button>().LastOrDefault() is { } clear) clear.IsEnabled = false; // nothing to clear
    }

    /// <summary>TV: the Library status filter (All, each status, No status).</summary>
    private void OpenTvStatusFilterSheet(FrameworkElement anchor, string subtitle, StatusChoice? current, Action<StatusChoice> apply)
    {
        var rows = StatusChoice.Picker.Select(c => new SheetRow(c.Status, !c.IsAll && c.Status is not null, c.Label, current == c, $"Show: {c.Label}", () => apply(c))).ToList();
        OpenTvSheet("Show", subtitle, rows, anchor, "status filter");
    }
}
