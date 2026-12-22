using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.69 muted TEST: Library home (the second design reference) and Library › Details (the first). Only while the preset is on.
/// <list type="bullet">
/// <item>Home (the Library's Wallpaper view): the wallpaper full screen; the selected title at the lower left (status kicker, original
/// title, serif title, Status / Played / Last session, Resume or Play and Details); the existing poster strip at the lower right, its own
/// covers and focus ring with no shared container. The caption never runs under the strip (its width is what the strip leaves).</item>
/// <item>v1.71 every wallpaper covers the full viewport (Fill, or the saved framing; Fit / Soft extend with the shared soft-edge fill).
/// 1.69–1.70 showed narrow art whole at the right over the page, which read as an empty dark band on the left.</item>
/// <item>Details (Gallery View): the plum page instead of the blurred artwork, the original title over the title, Status / Played / Last
/// session rows under the synopsis, Resume (when reading) and ⋯ (the game menu) beside it. The gallery (Official · My screenshots · My
/// artwork with their counts, the preview, the strip and its count) is the existing one.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    // ===================================================================================================================== home

    private StackPanel? _mtWallCap, _mtWallActs;
    private TextBlock? _mtWallKicker, _mtWallAlt, _mtWallTitle;
    private Grid? _mtWallFacts;
    private bool _mtWallApplied;
    private (string Text, string Glyph)? _mtPlayOrig;

    private bool MtWallWanted(bool mutedCompact) => mutedCompact && MtLay && WallPage == "Library";

    /// <summary>Called from ApplyMutedStrip (off: before it rebuilds its caption; on: after). Idempotent.</summary>
    private void MtApplyWall(bool mutedCompact)
    {
        bool on = MtWallWanted(mutedCompact);
        if (on == _mtWallApplied) { if (on) { MtUpdateWallCap(); MtFitWallCap(); } return; }
        if (_wallHost is null || _wallActions is null || _wallClip is null || _wallCapLane is null || _wallBody is null) return;
        _mtWallApplied = on;
        if (_mtWallCap is null)
        {
            _mtWallKicker = MtKicker("");
            _mtWallAlt = MtText("", 30, "T_FFEADFD9", font: "SerifHeadingFont");
            _mtWallAlt.TextWrapping = TextWrapping.NoWrap; _mtWallAlt.TextTrimming = TextTrimming.CharacterEllipsis; _mtWallAlt.Margin = new Thickness(2, 14, 0, 0);
            _mtWallTitle = new TextBlock { FontSize = 76, LineHeight = 80, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.WordEllipsis, MaxHeight = 166, Margin = new Thickness(-2, 2, 0, 0) };
            _mtWallTitle.SetResourceReference(TextBlock.FontFamilyProperty, "SerifDisplayFont");
            _mtWallTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
            Controls.TitleFit.SetMinFontSize(_mtWallTitle, 48);
            AutomationProperties.SetName(_mtWallTitle, "Selected title");
            _mtWallTitle.Tag = "mtwalltitle"; // verification (rect:)
            _mtWallFacts = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            _mtWallActs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0), Tag = "mtwallacts" };
            Border Rule() => new() { Height = 1, Margin = new Thickness(0, 14, 0, 0), Background = new SolidColorBrush(Color.FromArgb(0x55, 0xF0, 0xEE, 0xEC)), Width = 560, HorizontalAlignment = HorizontalAlignment.Left };
            _mtWallCap = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(20, 0, 0, 4), // v1.70 a little lower (was 30)
                Children = { _mtWallKicker, _mtWallAlt, _mtWallTitle, Rule(), _mtWallFacts, Rule(), _mtWallActs } };
            // readability over any wallpaper without a box: a soft local shadow under the text only
            _mtWallCap.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.85, Color = Color.FromRgb(0x10, 0x0C, 0x14) };
            AutomationProperties.SetName(_mtWallCap, "Selected title (muted TEST)");
            _mtWallCap.Tag = "mtwallcap"; // verification (rect:)
            _mtWallCap.SizeChanged += (_, _) => MtAlignHomeBottom(); // v1.73
            // v1.70 no wash on the caption itself: its rectangle read as a grey block behind the title over bright wallpapers. Contrast comes
            // from the theme's soft gradient rising from the lower-left corner (TvMutedBottom, no top or right edge) and the text's own shadow.
            _wallHost.Children.Add(_mtWallCap);
        }
        if (on)
        {
            ((Panel?)_wallActions.Parent)?.Children.Remove(_wallActions);
            _mtWallActs!.Children.Add(_wallActions);
            _wallActions.Margin = new Thickness(0);
            _wallCapLane.Visibility = Visibility.Collapsed;
            _wallBody.RowDefinitions[1].Height = new GridLength(0);
            _wallClip.HorizontalAlignment = HorizontalAlignment.Right;
            _wallClip.Tag ??= "wallclip"; // verification (rect:)
            _wallBody.Margin = new Thickness(0, 0, 0, 14);
            _mtWallCap.Visibility = Visibility.Visible;
            foreach (var b in new[] { _wallPlay!, _wallDetails! }) { b.Height = 64; b.FontSize = 24; b.Padding = new Thickness(30, 0, 30, 0); }
        }
        else
        {
            _mtWallActs!.Children.Remove(_wallActions);
            if (_wallMeta is not null && _mutedWallApplied) _wallMeta.Children.Add(_wallActions);
            _wallActions.Margin = new Thickness(28, 0, 0, 0);
            _wallCapLane.Visibility = Visibility.Visible;
            _wallBody.RowDefinitions[1].Height = new GridLength(MutedCapH);
            _wallClip.HorizontalAlignment = HorizontalAlignment.Left;
            _wallBody.Margin = new Thickness(0, 0, 0, 4);
            _mtWallCap.Visibility = Visibility.Collapsed;
            foreach (var b in new[] { _wallPlay!, _wallDetails! }) { b.ClearValue(HeightProperty); b.ClearValue(FontSizeProperty); b.ClearValue(PaddingProperty); }
            MtSetPlayLabel(null);
        }
        Log.Info($"muted TEST: Library home {(on ? "caption at the lower left, poster strip at the lower right" : "back to the Muted strip")}");
        if (on) { MtUpdateWallCap(); Dispatcher.BeginInvoke(MtFitWallCap, System.Windows.Threading.DispatcherPriority.Loaded); }
    }

    /// <summary>The caption's width: what the strip leaves at the left (Compact layouts included), so title and rail never collide.</summary>
    private void MtFitWallCap()
    {
        if (!_mtWallApplied || _mtWallCap is null || _wallHost is null || _wallClip is null) return;
        double host = _wallHost.ActualWidth, strip = _wallClip.ActualWidth * MutedWallK;
        if (host <= 0) return;
        double w = Math.Max(420, Math.Min(980, host - strip - 90));
        if (Math.Abs(_mtWallCap.Width - w) > 0.5 || double.IsNaN(_mtWallCap.Width))
        {
            _mtWallCap.Width = w;
            Log.Info($"muted TEST: Library caption width {w:0} (page {host:0}, strip {strip:0})");
        }
        MtAlignHomeBottom(); // v1.73 the buttons end on the poster row's bottom line
    }

    /// <summary>The selected title's caption (actual data only; unknown rows are left out).</summary>
    private void MtUpdateWallCap()
    {
        if (!_mtWallApplied || _mtWallCap is null) return;
        if (AlTileMtCaption()) return; // v1.82 the Add game tile: a short prompt
        var vm = V6CapSubject(); // v1.76 the Add games tile keeps the last game's summary
        _mtWallCap.Visibility = vm is null ? Visibility.Collapsed : Visibility.Visible;
        if (vm is null) return;
        bool games = GamesActive;
        var st = vm.Status;
        string kick = st switch
        {
            ReadingStatus.Reading => games ? "CONTINUE PLAYING" : "CONTINUE READING",
            ReadingStatus.OnHold => "ON HOLD", ReadingStatus.Finished => "FINISHED",
            ReadingStatus.PlanToRead => games ? "PLAN TO PLAY" : "PLAN TO READ",
            _ => vm.IsFavorite ? "FAVORITE" : "IN YOUR LIBRARY",
        };
        if (V6ColKicker(vm) is { } ck) kick = ck; // v1.76 an opened collection: "1 OF 2" (the status is in the facts, once)
        _mtWallKicker!.Text = string.Join(" ", kick.ToCharArray());
        string? alt = vm.Model.Vndb?.OriginalTitle;
        _mtWallAlt!.Text = AltLine(alt, vm.Title); // v1.73 Show original titles
        _mtWallAlt.Visibility = _mtWallAlt.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _mtWallTitle!.Text = vm.Title;
        MtFacts(_mtWallFacts!, MtEntryFacts(vm), compact: true);
        bool resume = st == ReadingStatus.Reading && vm.EffectivePlaySeconds is > 0;
        MtSetPlayLabel(resume ? "Resume" : null);
        AutomationProperties.SetName(_mtWallCap, $"{vm.Title}: {kick.ToLowerInvariant()}");
        V6PlaceLabels(); // v1.76 the selected cover's label
    }

    /// <summary>Status · Played · Last session (only what is known; Status always, "Not set" when none).</summary>
    private List<(string Label, string Value, bool Accent)> MtEntryFacts(EntryViewModel vm)
    {
        var now = DateTime.UtcNow;
        var f = new List<(string, string, bool)> { ("Status", vm.Status is null ? "Not set" : ReadingStatusText.Name(vm.Status, GamesActive), vm.Status is not null) };
        f.Add(("Played", vm.EffectivePlaySeconds is long s && s > 0 ? PlayTimeText.Duration(TimeSpan.FromSeconds(s)) : vm.EffectiveLastPlayedUtc is not null ? "No time recorded" : "Not yet", false)); // v1.75 a dated session without a duration
        if (vm.EffectiveLastPlayedUtc is DateTime lp) f.Add(("Last session", V7LastSessionText(lp, now), false));
        return f;
    }

    private void MtFacts(Grid g, List<(string Label, string Value, bool Accent)> facts, bool compact)
    {
        g.Children.Clear(); g.ColumnDefinitions.Clear();
        for (int i = 0; i < facts.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = MtText(facts[i].Label, compact ? 20 : 22, "T_FFEADFD9");
            if (compact) lbl.Opacity = 0.7; // v1.73 Library home: quieter labels; the values keep full contrast
            var val = MtText(facts[i].Value, compact ? 27 : 26, facts[i].Accent ? "AccentBrush" : "T_FFF8F1EC", FontWeights.SemiBold);
            val.TextWrapping = TextWrapping.NoWrap; val.Margin = new Thickness(0, 4, 0, 0);
            var col = new StackPanel { Margin = new Thickness(0, 0, 44, 0), Children = { lbl, val } };
            Grid.SetColumn(col, i);
            g.Children.Add(col);
        }
    }

    /// <summary>The home's Play button says Resume for a title being read (null: its own label back).</summary>
    private void MtSetPlayLabel(string? label)
    {
        if (_wallPlay?.Content is not StackPanel sp || sp.Children.OfType<TextBlock>().ToList() is not { Count: >= 2 } tbs) return;
        _mtPlayOrig ??= (tbs[1].Text, tbs[0].Text);
        tbs[1].Text = label ?? _mtPlayOrig.Value.Text;
        AutomationProperties.SetName(_wallPlay, label is null ? "Play selected" : $"{label} selected");
    }

    // ===================================================================================================================== scene

    /// <summary>
    /// The Library scene's picture under muted TEST: narrow art (4:3, portrait) that Fill would crop hard is shown whole at the right over
    /// the plum page (a soft left edge), so the subject stays and the text keeps the left; a saved Fill framing is honoured as it is. Any other
    /// case (or another preset) puts the layer back to full screen.
    /// </summary>
    private void MtSceneFit(Controls.FramedImage layer, BitmapSource? bmp, HeroArtChoice? choice, bool band)
    {
        // v1.71 no longer shows narrow (4:3, portrait) art "whole at the right over the page": that left a broad, nearly empty dark band
        // on the left (Subarashiki Hibi 3840x2880, Doki Doki 4093x2894; CLANNAD 4136x2659 was above the 1.45 cut and filled). The layer
        // is always the full viewport; Fill covers it (aspect kept, saved focus / crop honoured), and an explicit Fit or Soft extend is
        // drawn by FramedImage's shared soft-edge fill (the picture's own colours in the uncovered space, the art itself sharp).
        if (layer.HorizontalAlignment != HorizontalAlignment.Stretch || !double.IsNaN(layer.Width) || layer.OpacityMask is not null)
        {
            layer.ClearValue(WidthProperty); layer.HorizontalAlignment = HorizontalAlignment.Stretch; layer.OpacityMask = null;
        }
        if (MtLay && bmp is not null && !DiscoverOpen && layer.Source == bmp)
        {
            var fr = band ? null : layer.Framing;
            string how = choice?.Kind == HeroArtKind.Background && fr?.Fit is ArtFit.Fit or ArtFit.Extend ? $"{fr!.Fit} with soft edges" : "Fill (full viewport)";
            Log.Info($"muted TEST scene: {bmp.PixelWidth}x{bmp.PixelHeight} (ratio {(double)bmp.PixelWidth / Math.Max(1, bmp.PixelHeight):0.00}) {how}{(fr is { IsDefault: false } f ? $" [{f.Describe()}]" : "")}");
        }
    }

    // ===================================================================================================================== details

    private Border? _mtDetBg;
    private TextBlock? _mtDetAlt;
    private Grid? _mtDetRows;
    private Button? _mtDetMenu;
    private bool _mtDetApplied;

    /// <summary>OpenTvDetails' muted TEST part (Gallery View); every change is undone when the preset is off.</summary>
    private void MtApplyDetails(EntryViewModel vm)
    {
        bool on = MtLay && _tvGallery;
        if (_mtDetBg is null)
        {
            _mtDetBg = new Border { IsHitTestVisible = false, Background = MtPageBrush(), Visibility = Visibility.Collapsed };
            TvDetailsBackdrop.Children.Add(_mtDetBg); // over the blurred artwork and its scrims
            _mtDetAlt = MtText("", 30, "T_FFEADFD9", font: "SerifHeadingFont");
            _mtDetAlt.TextWrapping = TextWrapping.NoWrap; _mtDetAlt.TextTrimming = TextTrimming.CharacterEllipsis; _mtDetAlt.Margin = new Thickness(2, 4, 0, 2);
            if (TvDetailsTitle.Parent is Panel tp) tp.Children.Insert(tp.Children.IndexOf(TvDetailsTitle), _mtDetAlt);
            _mtDetRows = new Grid { Margin = new Thickness(2, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            _mtDetRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            _mtDetRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            AutomationProperties.SetName(_mtDetRows, "Status, play time and last session");
            TvDetailsTop.Children.Insert(TvDetailsTop.Children.IndexOf(TvDetailsReadHost) + 1, _mtDetRows);
            var dots = new TextBlock { Text = "", FontSize = 28, VerticalAlignment = VerticalAlignment.Center };
            dots.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            _mtDetMenu = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "dmtmenu", Height = 72, Width = 76, Padding = new Thickness(0), Margin = new Thickness(0, 0, 22, 14), Content = dots, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(_mtDetMenu, "More actions (game menu)");
            AutomationProperties.SetHelpText(_mtDetMenu, "More actions");
            _mtDetMenu.Click += (_, _) => V6LibMore(_mtDetMenu); // v1.76 the actions that did not fit, then the game menu
            TvDetailsActions.Children.Insert(TvDetailsActions.Children.IndexOf(TvDetailsPlay) + 1, _mtDetMenu);
        }
        _mtDetApplied = on;
        _mtDetBg.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TvDetailsTitle.FontStyle = on ? FontStyles.Normal : FontStyles.Italic;
        string? alt = vm.Model.Vndb?.OriginalTitle;
        _mtDetAlt!.Text = on ? AltLine(alt, vm.Title) : ""; // v1.73 Show original titles
        _mtDetAlt.Visibility = _mtDetAlt.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvDetailsInfo.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) TvDetailsLastLine.Visibility = Visibility.Collapsed;
        TvDetailsEdition.Text = on && V5LibOn ? vm.DetailsEditionLineBesidePill : vm.DetailsEditionText; // v1.80 the state pill carries "on Steam" (see FillTvDetailsText)
        bool plainEdition = string.IsNullOrWhiteSpace(TvDetailsEdition.Text) || TvDetailsEdition.Text.Trim() == "Standalone";
        TvDetailsEdition.Visibility = on && plainEdition ? Visibility.Collapsed : Visibility.Visible;
        _mtDetMenu!.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _mtDetRows!.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _mtDetRows.Children.Clear(); _mtDetRows.RowDefinitions.Clear();
        if (on)
        {
            var rows = MtEntryFacts(vm);
            if (rows.Count == 2 && rows[1].Value == "Not yet") rows[1] = ("Played", "Not played yet", false);
            for (int i = 0; i < rows.Count; i++)
            {
                _mtDetRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                double rm = _mtRowsCompact ? 6 : 12;
                var l = MtText(rows[i].Label, 23, "T_FFEADFD9"); l.Margin = new Thickness(0, rm, 0, rm);
                var v = MtText(rows[i].Value, 24, rows[i].Accent ? "AccentBrush" : "T_FFF8F1EC", FontWeights.SemiBold); v.Margin = new Thickness(0, rm, 0, rm); v.TextWrapping = TextWrapping.NoWrap;
                var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = MtRuleBrush };
                Grid.SetRow(l, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1); Grid.SetRow(line, i); Grid.SetColumnSpan(line, 2);
                _mtDetRows.Children.Add(l); _mtDetRows.Children.Add(v); _mtDetRows.Children.Add(line);
            }
        }
        // Resume for a title being read (the button's own label otherwise)
        if (TvDetailsPlay.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } pt)
        {
            bool resume = on && vm.Status == ReadingStatus.Reading && vm.EffectivePlaySeconds is > 0 && vm.HasCopy;
            if (resume) pt.Text = "Resume"; else if (BindingOperations.GetBinding(pt, TextBlock.TextProperty) is null) pt.SetBinding(TextBlock.TextProperty, new Binding("PlayLabel"));
        }
        if (on) Log.Info($"muted TEST Details: '{vm.Title}' alt '{_mtDetAlt.Text}', rows {string.Join(" | ", MtEntryFacts(vm).Select(r => $"{r.Label} {r.Value}"))}");
        V5ApplyLib(vm); // v1.75 the shared Details layout
        V5LibActions();
    }

    private bool _mtRowsCompact;

    /// <summary>v1.71 Library Details: the fact rows a little tighter (6 px instead of 12) when the column is short of room.</summary>
    private void MtCompactDetailRows(bool compact)
    {
        if (_mtDetRows is null || _mtRowsCompact == compact) return;
        _mtRowsCompact = compact;
        _mtDetRows.Margin = new Thickness(2, compact ? 10 : 22, 0, 0);
        foreach (var tb in _mtDetRows.Children.OfType<TextBlock>()) tb.Margin = new Thickness(0, compact ? 6 : 12, 0, compact ? 6 : 12);
    }

    private void MtRelayoutLibrary()
    {
        if (_wallHost is not null) SyncMutedWall();
        if (TvDetailsOpen && TvDetails.DataContext is EntryViewModel vm) MtApplyDetails(vm);
        if (_tv) UpdateTvArt();
    }
}
