using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.78 TV Discover (the redesign reference): the tabs, then the modes in one compact row (LT For you · By mood · Like a game ·
/// Like favorites RT); a two-column hero (the title wrapping inside the left column, a short tag line, a synopsis excerpt and Want to
/// read on the left; the screenshot whole on the right with its counter on the picture and the dots and arrows under it); the
/// suggestions as large covers across the bottom; the hints and "4 / 10" in the footer. Y opens Refine as a right-side drawer.
/// <para>Bindings on the page: A Details · B Back · X Want to read (its next step) · Y Refine · LT / RT the mode · LB / RB the tabs ·
/// ≡ Menu · the left stick (or the arrows with focus on them) the screenshots.</para>
/// <para>The transition glitch (1.77): every selection change hid the picture and the dots, emptied the synopsis and filled it a
/// dispatcher turn later (the text block was centred, so the title jumped up when the synopsis arrived: two title positions on
/// consecutive frames), then decoded the screenshot again from disk before a 220 ms fade. Now the text block is top-aligned with a
/// reserved synopsis height, the synopsis and shots fill in the same pass when VNDB's answer is already in memory, decoded
/// screenshots are kept (a visited title shows its picture at once), and while a new picture loads the frame keeps its size.</para>
/// </summary>
public partial class MainWindow
{
    /// <summary>The redesigned results layout is applied (Muted layouts in TV Mode).</summary>
    /// <para>v1.79: off. The 1.77 Discover workflow is back; the preview parts kept from 1.78 run under <see cref="V8PreviewOn"/>.</para>
    private bool V8DiscoverOn => false;
    /// <summary>Suggestions are on screen (the hero, rail and footer show).</summary>
    private bool V8DiscoverResults => V8DiscoverOn && _dPool.Count > 0;
    /// <summary>LT / RT switch the mode here (not under Details, Refine, a sheet or the drawer).</summary>
    private bool V8DiscoverTriggers => V8DiscoverOn && DiscoverOpen && TvDiscoverPage.IsVisible && !TvPageCovered && !OskOpen;

    private bool _v8DiscApplied;
    private StackPanel? _v8Modes;
    private Border? _v8ShotPill;
    private TextBlock? _v8ShotPillText;
    private ContentControl? _v8SaveGlyph;
    private object? _v8SaveOrigContent;
    private string? _v8Mode;          // the mode asked for last (shown while its search runs)
    private int _v8Mood;              // 0 Any, else 1 + index in MtMoodChips
    private int _v8LastMood = 1;
    private bool _v8AutoStarted;

    // ===================================================================================================================== layout

    /// <summary>MtApplyResults' v1.78 part (every pass; idempotent).</summary>
    private void V8SyncDiscover()
    {
        V9SyncPreviewLayout(); // v1.79
        bool on = V8DiscoverOn;
        if (on != _v8DiscApplied)
        {
            _v8DiscApplied = on;
            V8ApplyDiscover(on);
        }
        if (!on) return;
        foreach (var e in new UIElement[] { TvDiscoverRefine, TvDiscoverShuffle, TvDiscoverNext, TvDiscoverApplied, TvDiscoverRailHeading, TvDiscoverStripCountPill, TvDiscoverInfoButton, TvDiscoverYHint, TvDiscoverReason })
            if (e.Visibility != Visibility.Collapsed) e.Visibility = Visibility.Collapsed;
        if (_mtModes is not null && _mtModes.Visibility != Visibility.Collapsed) _mtModes.Visibility = Visibility.Collapsed;
        V8SyncModes();
        V8RailCaptions();
        if (_v8SaveGlyph is not null && (_v8SaveGlyph.Content is null || _v8SaveGlyph.Tag as bool? != _tvPadPrompts))
        {
            var g = V8Glyph("X", "Menu", 0.95);
            if (_tvPadPrompts && g is Border gb && gb.Child is TextBlock gt)
            {
                gb.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = TvDiscoverSave });
                gt.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = TvDiscoverSave });
            }
            _v8SaveGlyph.Content = g; _v8SaveGlyph.Tag = _tvPadPrompts; // the button X runs, in the button's own colour
        } // the button X runs (follows the input in use)
        V8RefineResultsChanged();
        V8AutoStart();
    }

    private void V8ApplyDiscover(bool on)
    {
        if (on)
        {
            _v8Modes ??= V8BuildModes();
            if (!TvDiscoverStripHead.Children.Contains(_v8Modes)) TvDiscoverStripHead.Children.Insert(0, _v8Modes);
            _v8Modes.Visibility = Visibility.Visible;
            TvDiscoverInfo.VerticalAlignment = VerticalAlignment.Top;
            TvDiscoverHeadBlock.Orientation = Orientation.Horizontal; // the searching / error line beside the modes: nothing below moves
            TvDiscoverStatus.VerticalAlignment = VerticalAlignment.Center; TvDiscoverStatus.Margin = new Thickness(18, 0, 0, 8);
            TvDiscoverTitle.FontSize = 60; TvDiscoverTitle.LineHeight = 68;
            Controls.TitleFit.SetMinFontSize(TvDiscoverTitle, 40);
            TvDiscoverTags.FontSize = 25; TvDiscoverTags.Margin = new Thickness(4, 14, 0, 0);
            TvDiscoverSyn.FontSize = 24; TvDiscoverSyn.LineHeight = 36; TvDiscoverSyn.MaxHeight = 108; TvDiscoverSyn.MinHeight = 108; TvDiscoverSyn.MaxWidth = double.PositiveInfinity;
            TvDiscoverSyn.Margin = new Thickness(4, 18, 0, 0);
            TvDiscoverActions.Margin = new Thickness(0, 28, 0, 0);
            // X glyph in the primary button (the button the X press runs)
            if (_v8SaveOrigContent is null)
            {
                _v8SaveOrigContent = TvDiscoverSave.Content;
                TvDiscoverSave.Content = null;
                _v8SaveGlyph = new ContentControl { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
                TvDiscoverSave.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _v8SaveGlyph, (UIElement)_v8SaveOrigContent } };
            }
            ((TextBlock)TvDiscoverSaveOff.Children[0]).Visibility = Visibility.Collapsed;
            ((TextBlock)TvDiscoverSaveOn.Children[0]).Visibility = Visibility.Collapsed;
            TvDiscoverSave.Height = 62; TvDiscoverSave.FontSize = 23;
            // the pager sits under the picture (placed with it), out of the rows
            Grid.SetRow(TvDiscoverPager, 0); Grid.SetRowSpan(TvDiscoverPager, 4);
            TvDiscoverPager.VerticalAlignment = VerticalAlignment.Top; TvDiscoverPager.HorizontalAlignment = HorizontalAlignment.Left;
            TvDiscoverShotCount.Visibility = Visibility.Collapsed;
            TvDiscoverStripClip.Margin = new Thickness(-14, 0, -14, 0);
            TvDiscoverPage.SizeChanged -= V8DiscoverSized; TvDiscoverPage.SizeChanged += V8DiscoverSized;
        }
        else
        {
            if (_v8Modes is not null) TvDiscoverStripHead.Children.Remove(_v8Modes);
            foreach (var e in new UIElement[] { TvDiscoverRefine, TvDiscoverApplied, TvDiscoverRailHeading, TvDiscoverStripCountPill, TvDiscoverInfoButton, TvDiscoverYHint }) e.Visibility = Visibility.Visible;
            TvDiscoverHeadBlock.Orientation = Orientation.Vertical; TvDiscoverStatus.VerticalAlignment = VerticalAlignment.Stretch; TvDiscoverStatus.Margin = new Thickness(0, 2, 0, 4);
            TvDiscoverTitle.FontSize = 64; TvDiscoverTitle.LineHeight = 72; Controls.TitleFit.SetMinFontSize(TvDiscoverTitle, 44);
            TvDiscoverTags.FontSize = 23; TvDiscoverTags.Margin = new Thickness(4, 6, 0, 0);
            TvDiscoverSyn.FontSize = 22; TvDiscoverSyn.LineHeight = 32; TvDiscoverSyn.MaxHeight = 64; TvDiscoverSyn.MinHeight = 0; TvDiscoverSyn.MaxWidth = 1000; TvDiscoverSyn.Margin = new Thickness(4, 8, 0, 0);
            TvDiscoverActions.Margin = new Thickness(0, 16, 0, 0);
            if (_v8SaveOrigContent is UIElement orig && TvDiscoverSave.Content is StackPanel sp) { sp.Children.Remove(orig); TvDiscoverSave.Content = orig; _v8SaveOrigContent = null; }
            ((TextBlock)TvDiscoverSaveOff.Children[0]).Visibility = Visibility.Visible;
            ((TextBlock)TvDiscoverSaveOn.Children[0]).Visibility = Visibility.Visible;
            TvDiscoverSave.Height = 56; TvDiscoverSave.FontSize = 21;
            Grid.SetRow(TvDiscoverPager, 2); Grid.SetRowSpan(TvDiscoverPager, 1);
            TvDiscoverPager.VerticalAlignment = VerticalAlignment.Stretch; TvDiscoverPager.HorizontalAlignment = HorizontalAlignment.Center; TvDiscoverPager.Margin = new Thickness(0, 8, 0, 0);
            TvDiscoverShotCount.Visibility = Visibility.Visible;
            TvDiscoverStripClip.Margin = new Thickness(-14, 34, -14, 0); TvDiscoverStripClip.Width = double.NaN; TvDiscoverStripClip.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (_v8ShotPill is not null) _v8ShotPill.Visibility = Visibility.Collapsed;
            TvDiscoverPage.SizeChanged -= V8DiscoverSized;
            foreach (var sp2 in TvDiscoverStrip.Children.OfType<StackPanel>()) if (sp2.Children.Count > 1) sp2.Children[1].Visibility = Visibility.Visible;
        }
        _railH = 0; ApplyRailCardSize();
        V8LayoutDiscover();
        Log.Info($"v1.78 Discover: {(on ? "redesigned results (modes row, two-column hero, large cover rail, page footer)" : "previous results layout")}");
    }

    private void V8DiscoverSized(object? s, SizeChangedEventArgs e)
    {
        if (!V8DiscoverOn) return;
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5 || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 0.5) { ApplyRailCardSize(); V8LayoutDiscover(); }
    }

    /// <summary>The left column's width (page units): the title, tags, synopsis and action stay inside it.</summary>
    private double V8LeftColumn => Math.Clamp(Math.Round(TvDiscoverPage.ActualWidth * 0.42), 560, 900);

    private void V8LayoutDiscover()
    {
        if (!V8DiscoverOn) return;
        TvDiscoverInfo.MaxWidth = V8LeftColumn;
        TvDiscoverInfo.Margin = new Thickness(20, 38, 0, 0);
        TvDiscoverTitle.MaxHeight = TvDiscoverTitle.LineHeight * 3;
        // the rail shows whole cards only (no cut card at the right edge); the ring's room stays on both sides
        double avail = TvDiscoverRailBlock.ActualWidth > 0 ? TvDiscoverRailBlock.ActualWidth + 28 : 0;
        if (avail > 0 && DItemW > 0)
        {
            int n = Math.Max(1, (int)Math.Floor((avail - 28 + DGap) / DPitch));
            double cw = Math.Ceiling(n * DPitch - DGap + 28);
            if (Math.Abs(TvDiscoverStripClip.Width - cw) > 0.5 || TvDiscoverStripClip.HorizontalAlignment != HorizontalAlignment.Left)
            {
                TvDiscoverStripClip.HorizontalAlignment = HorizontalAlignment.Left; TvDiscoverStripClip.Width = cw;
                Dispatcher.BeginInvoke(() => { UpdateTvDiscoverFocusable(); if (_dSeq.Count > 0 && PadNavigator.FocusOf(this) is FrameworkElement { Tag: "dposter" }) FocusTvDiscoverPoster(_dFocus); }, DispatcherPriority.Loaded);
            }
        }
        MtReplaceHero();
    }

    /// <summary>Under the redesign: rail posters as large as ten across the page allow (and the page height), no captions.</summary>
    private double V8RailH()
    {
        double pw = TvDiscoverPage.ActualWidth > 0 ? TvDiscoverPage.ActualWidth : 1776;
        double ph = TvDiscoverPage.ActualHeight > 0 ? TvDiscoverPage.ActualHeight : 900;
        double w = (pw - 20 - 9 * DGap) / 10 - 0.5; // the clip shows the cards plus the ring's room on each side
        return Math.Floor(Math.Clamp(Math.Min(w * 1.5, ph * 0.27), 150, 300));
    }

    /// <summary>The hero's room in page units: right of the left column and its gutter, under the modes, above the arrows and the rail.</summary>
    private Rect V8HeroRoomPage()
    {
        double pw = TvDiscoverPage.ActualWidth;
        Rect Of(FrameworkElement e) { try { return e.TransformToVisual(TvDiscoverPage).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)); } catch (InvalidOperationException) { return Rect.Empty; } }
        var head = Of(TvDiscoverHeadBlock); var rail = Of(TvDiscoverRailBlock);
        double top = (head.IsEmpty ? 60 : head.Bottom) + 38;
        double bottom = (rail.IsEmpty || rail.Height <= 0 ? TvDiscoverPage.ActualHeight * 0.68 : rail.Top) - 78; // the dots and arrows below it
        double left = 20 + V8LeftColumn + 72;
        return new Rect(new Point(left, top), new Point(Math.Max(left + 1, pw), Math.Max(top + 1, bottom)));
    }

    /// <summary>MtHeroRoom under the redesign (hero units).</summary>
    private Rect? V8HeroRoom()
    {
        if (!V8DiscoverOn || TvDiscoverPage.ActualWidth <= 0) return null;
        var r = V8HeroRoomPage();
        try { return TvDiscoverPage.TransformToVisual(TvDiscoverHero).TransformBounds(r); } catch (InvalidOperationException) { return null; }
    }

    /// <summary>After the picture is placed (hero units): the counter on its top-right corner, the dots and arrows centred under it.</summary>
    private void V8PlaceShotControls(double x, double y, double w, double h)
    {
        if (!V8PreviewOn) return; // v1.79 also in the restored 1.77 layout
        if (_v8ShotPill is null)
        {
            _v8ShotPillText = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            _v8ShotPill = new Border
            {
                CornerRadius = new CornerRadius(20), Padding = new Thickness(18, 6, 18, 8), Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x15, 0x22)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Child = _v8ShotPillText,
            };
            AutomationProperties.SetName(_v8ShotPill, "Screenshot position");
            Panel.SetZIndex(_v8ShotPill, 8);
            TvDiscoverHeroArt.Children.Add(_v8ShotPill);
        }
        double k = TvScale.ScaleX > 0 ? TvScale.ScaleX : 1;
        _v8ShotPill.LayoutTransform = new ScaleTransform(k, k);
        _v80Pic = (x, y, w, h); // v1.80 placed by V80PlaceShotPill once its text is set (V8SyncShotPill)
        V8SyncShotPill();
        _v8PicPage = (w / k, h / k); // the picture in page units (right- and top-aligned in its room)
        _v9PicHero = (x, w);
        V8CenterPager(); V9CenterPager();
    }

    private (double W, double H)? _v8PicPage;

    /// <summary>The dots and arrows centred under the picture (again whenever the number of dots changes).</summary>
    private void V8CenterPager()
    {
        if (!V8DiscoverOn || _v8PicPage is not { } pic) return;
        var room = V8HeroRoomPage();
        TvDiscoverPager.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double pwid = TvDiscoverPager.DesiredSize.Width - TvDiscoverPager.Margin.Left - TvDiscoverPager.Margin.Right; // DesiredSize includes the margin
        var m = new Thickness(Math.Max(0, Math.Round(room.Right - pic.W / 2 - pwid / 2)), Math.Round(room.Top + pic.H + 12), 0, 0);
        if (m != TvDiscoverPager.Margin) TvDiscoverPager.Margin = m;
    }

    private void V8SyncShotPill()
    {
        if (_v8ShotPill is null) return;
        int n = _dpShots.Count;
        bool show = V8PreviewOn && n >= 2 && _dpIndex >= 0 && TvDiscoverHeroImg.Source is not null;
        _v8ShotPill.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) _v8ShotPillText!.Text = $"{_dpIndex + 1} / {n}";
        if (show) V80PlaceShotPill(); // v1.80 measured with this text, inside the picture's top-right corner
        AutomationProperties.SetHelpText(_v8ShotPill, show ? _v8ShotPillText!.Text : "");
        V8CenterPager(); V9CenterPager();
    }

    /// <summary>Rail cards without captions; a saved title's badge is a check mark (other states keep their words).</summary>
    private void V8RailCaptions()
    {
        if (!V8DiscoverOn) return;
        foreach (var sp in TvDiscoverStrip.Children.OfType<StackPanel>())
            if (sp.Children.Count > 1 && sp.Children[1].Visibility != Visibility.Collapsed) sp.Children[1].Visibility = Visibility.Collapsed;
    }

    /// <summary>SetRailBadges' v1.78 part: "Saved" as a round check mark on the redesigned rail.</summary>
    private void V8RailBadges(Panel rail)
    {
        if (!V8DiscoverOn || !ReferenceEquals(rail, TvDiscoverStrip)) return;
        var icons = (FontFamily)FindResource("IconFont");
        foreach (var item in rail.Children.OfType<Panel>())
        {
            if (item.Children[0] is not Button { Content: Grid face } || face.Children.OfType<Border>().FirstOrDefault(x => x.Tag is "badge") is not Border badge || badge.Child is not TextBlock t) continue;
            bool check = t.Text == "Saved";
            if (check)
            {
                t.Text = ""; t.FontFamily = icons; t.FontSize = 17; t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
                badge.Width = badge.Height = 40; badge.CornerRadius = new CornerRadius(20); badge.Padding = new Thickness(0); badge.Margin = new Thickness(10);
                badge.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x1C, 0x2A)); badge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
                AutomationProperties.SetName(badge, "Saved");
            }
            else if (!double.IsNaN(badge.Width))
            {
                t.ClearValue(TextBlock.FontFamilyProperty); t.FontSize = 13; badge.Width = badge.Height = double.NaN; badge.CornerRadius = new CornerRadius(9);
                badge.Padding = new Thickness(7, 2, 8, 3); badge.Margin = new Thickness(6); badge.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x12, 0x0D, 0x0F));
            }
        }
    }

    // ===================================================================================================================== modes

    private static readonly (string Key, string Label)[] V8ModeList = [("general", "For you"), ("mood", "By mood"), ("game", "Like a game"), ("favs", "Like favorites")];

    private StackPanel V8BuildModes()
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 8) };
        AutomationProperties.SetName(p, "Discover modes");
        FrameworkElement Trig(string pad, int dir)
        {
            var host = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(dir < 0 ? 0 : 10, 0, dir < 0 ? 18 : 0, 0), Tag = pad };
            host.MouseLeftButtonDown += (_, e) => { e.Handled = true; V8StepMode(dir, $"{pad} click"); };
            AutomationProperties.SetName(host, dir < 0 ? "Previous mode (LT)" : "Next mode (RT)");
            return host;
        }
        p.Children.Add(Trig("LT", -1));
        foreach (var (key, label) in V8ModeList)
        {
            var t = new TextBlock { Text = label, FontSize = 24 };
            var pill = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(26, 9, 26, 11), Child = t };
            var b = new Button { Style = (Style)FindResource("TvTabMuted"), Tag = "v8mode", DataContext = key, Height = 58, Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 0), Content = pill };
            AutomationProperties.SetName(b, $"Mode: {label}");
            b.Click += (_, _) => V8RunMode(key, "mode click");
            p.Children.Add(b);
        }
        p.Children.Add(Trig("RT", 1));
        return p;
    }

    /// <summary>The mode shown as active: the one asked for last while its search runs, else the applied search's.</summary>
    private string V8CurrentMode()
    {
        if (_discover is not { } d) return "general";
        if (_v8Mode is { } m && (d.Busy || _v8Pending is not null)) return m;
        return d.AppliedKind switch
        {
            DiscoverBasisKind.LikeGame => "game", DiscoverBasisKind.LikeFavorites => "favs", DiscoverBasisKind.TagsOnly => "mood", _ => "general",
        };
    }

    private bool V8ModeAvailable(string key) => key switch { "game" => _discover?.Games.Count > 0, "favs" => _discover?.FavoriteCount > 0, _ => true };

    private void V8SyncModes()
    {
        if (_v8Modes is null) return;
        string cur = V8CurrentMode();
        foreach (var c in _v8Modes.Children)
        {
            if (c is Border { Tag: string pad } trig) trig.Child = V8Glyph(pad, pad == "LT" ? "PgUp" : "PgDn", 0.95);
            if (c is not Button { Tag: "v8mode", DataContext: string key, Content: Border pill } b || pill.Child is not TextBlock t) continue;
            bool on = key == cur;
            pill.Background = on ? V8RowBrush : Brushes.Transparent;
            t.SetResourceReference(TextBlock.ForegroundProperty, on ? "MtTextBrush" : "MtSecondaryBrush");
            t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            b.IsEnabled = V8ModeAvailable(key);
            AutomationProperties.SetItemStatus(b, on ? "current" : "");
        }
    }

    private void V8StepMode(int dir, string how)
    {
        var keys = V8ModeList.Select(m => m.Key).Where(V8ModeAvailable).ToList();
        if (keys.Count == 0) return;
        int at = Math.Max(0, keys.IndexOf(V8CurrentMode()));
        int to = at + dir;
        if (to < 0 || to >= keys.Count) { Cue(UiCue.Back, "mode end"); return; } // the row ends (like the tabs)
        V8RunMode(keys[to], how);
    }

    /// <summary>A mode: the existing searches (For you = general, By mood = the mood's tag or length, Like a game = the chosen library game,
    /// Like favorites = the starred titles), run once the input rests; a newer choice replaces an older one (the latest result set wins).</summary>
    private void V8RunMode(string key, string how)
    {
        if (_discover is not { } d || !V8ModeAvailable(key)) return;
        _v8Mode = key;
        switch (key)
        {
            case "mood":
                if (_v8Mood == 0) _v8Mood = _v8LastMood;
                V8Search($"By mood ({how})", V8ApplyMood);
                break;
            case "game":
                if (d.GameIndex < 0 || d.GameIndex >= d.Games.Count) d.GameIndex = 0;
                int gi = d.GameIndex;
                V8Search($"Like a game ({how})", () => { d.ClearTagsQuiet(); d.LengthIndex = 0; d.GameIndex = gi; });
                break;
            case "favs":
                V8Search($"Like favorites ({how})", () => { d.ClearTagsQuiet(); d.LengthIndex = 0; d.SetMode(DiscoverBasis.ModeFavorites); });
                break;
            default:
                _v8Mood = 0;
                V8Search($"For you ({how})", () => { d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = 0; });
                break;
        }
        V8SyncModes();
        Cue(UiCue.Navigate, "Discover mode");
        QueueTvHints();
    }

    private void V8ApplyMood()
    {
        if (_discover is not { } d) return;
        d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = 0;
        if (_v8Mood <= 0) return;
        var (label, tagId, length) = MtMoodChips[Math.Clamp(_v8Mood - 1, 0, MtMoodChips.Length - 1)];
        d.LengthIndex = length;
        if (tagId is not null && DiscoverTagCatalog.Suggested.FirstOrDefault(t => t.Id == tagId) is { } tag) d.ToggleTag(tag);
        Log.Info($"v1.78 Discover: mood '{label}'");
    }

    private string V8MoodName => _v8Mood <= 0 ? "Any" : MtMoodChips[Math.Clamp(_v8Mood - 1, 0, MtMoodChips.Length - 1)].Label;

    // ---------- the latest choice wins ----------

    private (string Label, Action Apply)? _v8Pending;
    private DispatcherTimer? _v8SearchTimer;

    private void V8Search(string label, Action apply)
    {
        _v8Pending = (label, apply);
        _v8SearchTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(260) };
        _v8SearchTimer.Tick -= V8SearchTick; _v8SearchTimer.Tick += V8SearchTick;
        _v8SearchTimer.Stop(); _v8SearchTimer.Interval = TimeSpan.FromMilliseconds(260); _v8SearchTimer.Start();
        V8RefineResultsChanged();
    }

    private void V8SearchTick(object? s, EventArgs e)
    {
        _v8SearchTimer!.Stop();
        if (_v8Pending is not { } p || _discover is not { } d) return;
        if (d.Busy)
        {
            d.Cancel(); // the older search gives way; this one runs once it has stopped
            Log.Info($"v1.78 Discover: '{p.Label}' waits for the running search to stop");
            _v8SearchTimer.Interval = TimeSpan.FromMilliseconds(120); _v8SearchTimer.Start();
            return;
        }
        _v8Pending = null;
        p.Apply();
        Log.Info($"v1.78 Discover: search {p.Label}");
        DiscoverStartFind(p.Label);
        V8SyncModes();
        V8RefineResultsChanged();
    }

    /// <summary>The first visit with nothing on screen: For you starts at once (the start panel stays for empty results and errors).</summary>
    private void V8AutoStart()
    {
        if (_v8AutoStarted || !TvDiscoverPage.IsVisible || _discover is not { } d || _dPool.Count > 0 || d.Busy || d.LastError is not null || _v8Pending is not null) return;
        _v8AutoStarted = true;
        Dispatcher.BeginInvoke(() => { if (TvDiscoverPage.IsVisible && _dPool.Count == 0 && !d.Busy) V8RunMode("general", "Discover opened"); }, DispatcherPriority.Background);
    }

    // ===================================================================================================================== preview

    private readonly Dictionary<string, BitmapSource> _v8Bmp = new();
    private readonly LinkedList<string> _v8BmpOrder = new();
    private const int V8BmpKeep = 10;

    private void V8KeepBmp(string key, BitmapSource b)
    {
        if (_v8Bmp.ContainsKey(key)) { _v8BmpOrder.Remove(key); _v8BmpOrder.AddFirst(key); return; }
        _v8Bmp[key] = b; _v8BmpOrder.AddFirst(key);
        while (_v8BmpOrder.Count > V8BmpKeep) { _v8Bmp.Remove(_v8BmpOrder.Last!.Value); _v8BmpOrder.RemoveLast(); }
    }

    /// <summary>The decode width for the redesigned hero: about the drawn width (device pixels), never more than the screen.</summary>
    private int V8DecodeWidth()
    {
        double dpi = VisualTreeHelperDpi();
        Rect? room = V8DiscoverOn ? V8HeroRoom() : TvDiscoverHero.ActualWidth > 0 ? MtHeroRoom() : null; // v1.79 the restored layout's room
        double w = room is { } r ? r.Width * dpi : (TvDiscoverHero.ActualWidth > 0 ? TvDiscoverHero.ActualWidth * dpi * 0.55 : 1280);
        return (int)Math.Clamp(Math.Ceiling(w / 64) * 64, 960, 3840);
    }

    /// <summary>ShowDiscoverPreview under the redesign, after the version bump: everything for the new title in one pass when VNDB's
    /// answer is in memory; else the text now and the rest when it arrives (the frame keeps its size; no previous picture).</summary>
    private void V8ShowPreview(Views.DiscoverRow? r, string? id, int v)
    {
        TvDiscoverHeroArt.BeginAnimation(OpacityProperty, null); TvDiscoverHeroArt.Opacity = 1;
        if (r is null)
        {
            TvDiscoverHeroImg.BeginAnimation(OpacityProperty, null); TvDiscoverHeroImg.Opacity = 0; TvDiscoverHeroImg.Source = null;
            if (_mtHeroFrame is not null) _mtHeroFrame.Visibility = Visibility.Collapsed;
            UpdateDiscoverPager(); V8SyncShotPill();
            TvDiscoverInfo.Visibility = Visibility.Collapsed; UpdateTvDiscoverSave();
            return;
        }
        TvDiscoverInfo.Visibility = Visibility.Visible;
        TvDiscoverTitle.Text = r.Title;
        TvDiscoverTags.Text = DiscoverTagLine(r.Result.Vn.Tags.Where(t => t.Spoiler == 0 && !t.Lie && t.Category == "cont").OrderByDescending(t => t.Rating).Select(t => t.Name), "");
        if (V8DiscoverOn) TvDiscoverReason.Visibility = Visibility.Collapsed; else ShowDiscoverReason(r); // v1.79 the 1.77 layout keeps its reason line
        AutomationProperties.SetName(TvDiscoverInfo, $"Selected suggestion: {r.Title}");
        UpdateTvDiscoverSave();
        if (_ddVn.TryGetValue(id!, out var task) && task.IsCompletedSuccessfully && task.Result is { } vn)
        {
            V8FillFromVn(vn, r, "in memory");
            return;
        }
        // not in memory yet: no synopsis or picture of another title meanwhile (the reserved height keeps everything in place)
        TvDiscoverSyn.Text = ""; TvDiscoverSyn.Visibility = Visibility.Visible;
        TvDiscoverHeroImg.BeginAnimation(OpacityProperty, null); TvDiscoverHeroImg.Opacity = 0;
        UpdateDiscoverPager(); V8SyncShotPill();
        if (_ddVn.TryGetValue(id!, out var t1) && !t1.IsFaulted) { AttachDiscoverPreview(t1, v, r); return; }
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            if (v != _dpVer) return;
            if (!_ddVn.TryGetValue(id!, out var t2) || t2.IsFaulted) _ddVn[id!] = t2 = FetchDdVn(id!);
            AttachDiscoverPreview(t2, v, r);
        }, Dispatcher);
        timer.Start();
    }

    /// <summary>The synopsis excerpt, tags and screenshots from VNDB's answer (AttachDiscoverPreview's body, synchronous).</summary>
    private void V8FillFromVn(VndbVn vn, Views.DiscoverRow r, string how)
    {
        string id = r.Result.Vn.Id;
        var tags = vn.Tags.Where(x => x.Spoiler == 0 && !x.Lie && x.Category == "cont").OrderByDescending(x => x.Rating).Select(x => x.Name);
        TvDiscoverTags.Text = DiscoverTagLine(tags, TvDiscoverTags.Text);
        string syn = Core.Vndb.VndbText.Clean(vn.Description);
        int para = syn.IndexOf('\n');
        TvDiscoverSyn.Text = para > 0 ? syn[..para].Trim() : syn;
        TvDiscoverSyn.Visibility = Visibility.Visible;
        _dpShots = ScreenshotPicker.Gallery(vn.Screenshots);
        WarmDiscoverNeighbours();
        if (_dpShots.Count == 0)
        {
            // no screenshot: the existing fallback (the title's own backdrop behind the page); no empty frame
            TvDiscoverHeroImg.BeginAnimation(OpacityProperty, null); TvDiscoverHeroImg.Opacity = 0; TvDiscoverHeroImg.Source = null;
            if (_mtHeroFrame is not null) _mtHeroFrame.Visibility = Visibility.Collapsed;
            if (_mtHeroGlow is not null) _mtHeroGlow.Visibility = Visibility.Collapsed;
            UpdateDiscoverPager(); V8SyncShotPill();
            V9SyncBg("no screenshot"); // v1.79 the normal dark surface
            Log.Info($"TV Discover preview: {id} has no permitted screenshot ({vn.Screenshots.Count} on VNDB) → backdrop only ({how})");
            return;
        }
        int start = _dpPos.TryGetValue(id, out int p) ? p : Math.Max(0, ScreenshotPicker.HeroCandidate(vn.Screenshots) is { } h ? _dpShots.FindIndex(s => s.Url == h.Url) : 0);
        ShowDiscoverFrame(start, "initial");
    }

    /// <summary>ShowDiscoverFrame's in-memory path: a decoded picture of this frame is shown in the same pass (no fade). True when it was.</summary>
    private bool V8ShowCachedFrame(string id, int i, VndbImage shot, string how)
    {
        if (!_v8Bmp.TryGetValue($"{shot.Url}|{V8DecodeWidth()}", out var bmp)) return false;
        V8KeepBmp($"{shot.Url}|{V8DecodeWidth()}", bmp);
        string placed = PlaceDiscoverHero(bmp, null);
        TvDiscoverHeroImg.Source = bmp;
        TvDiscoverHeroImg.BeginAnimation(OpacityProperty, null); TvDiscoverHeroImg.Opacity = 1;
        TvDiscoverHeroArt.BeginAnimation(OpacityProperty, null); TvDiscoverHeroArt.Opacity = 1;
        V8SyncShotPill();
        Log.Info($"TV Discover preview: {id} frame {i + 1} / {_dpShots.Count} shown at once ({how}; kept in memory {bmp.PixelWidth}x{bmp.PixelHeight}; {placed})");
        return true;
    }

    /// <summary>A newly decoded picture under the redesign: kept, placed, and faded in only when nothing of this title showed.</summary>
    private void V8ShowLoadedFrame(BitmapSource bmp, VndbImage shot, int decode)
    {
        V8KeepBmp($"{shot.Url}|{decode}", bmp);
        TvDiscoverHeroArt.BeginAnimation(OpacityProperty, null); TvDiscoverHeroArt.Opacity = 1;
        bool fade = TvDiscoverHeroImg.Opacity < 0.99 && Animate && !DebugNoFx("art");
        TvDiscoverHeroImg.Source = bmp;
        if (fade) TvDiscoverHeroImg.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(150)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        else { TvDiscoverHeroImg.BeginAnimation(OpacityProperty, null); TvDiscoverHeroImg.Opacity = 1; }
        V8SyncShotPill();
    }

    // ===================================================================================================================== controller

    /// <summary>The redesigned page's controller rules (before the existing ones). True when handled.</summary>
    private bool V8DiscoverPad(FrameworkElement? f, NavCommand cmd)
    {
        if (!V8DiscoverOn || f is null) return false;
        string tag = f.Tag as string ?? "";
        if (cmd is NavCommand.TriggerPrev or NavCommand.TriggerNext) { V8StepMode(cmd == NavCommand.TriggerNext ? 1 : -1, cmd == NavCommand.TriggerNext ? "RT" : "LT"); return true; }
        if (cmd == NavCommand.Details) { OpenV8Refine(f, "Y"); return true; }
        if (cmd == NavCommand.Menu && DiscoverArtRow is not null && _dPool.Count > 0) { TvDiscoverSave_Click(TvDiscoverSave, new RoutedEventArgs()); return true; }
        bool pager = TvDiscoverPager.Visibility == Visibility.Visible && _dpShots.Count >= 2;
        switch (tag)
        {
            case "dposter":
                if (cmd == NavCommand.Accept && f.DataContext is Views.DiscoverRow ar) { OpenTvDiscoverDetails(ar, "A"); return true; }
                if (cmd == NavCommand.Up)
                {
                    // the preview is above the right part of the rail: a card under it goes up to the arrows, the others to Want to read
                    bool under = false;
                    try { under = f.TransformToVisual(TvDiscoverPage).Transform(new Point(f.ActualWidth / 2, 0)).X > V8HeroRoomPage().Left; } catch (InvalidOperationException) { }
                    var to = under && pager ? TvDiscoverShotSel : TvDiscoverSave.IsVisible ? TvDiscoverSave : pager ? TvDiscoverShotSel : null;
                    if (to is not null) { PadNavigator.SetFocus(to); QueueTvHints(); }
                    return true;
                }
                return false;
            case "dsave":
                switch (cmd)
                {
                    case NavCommand.Right when pager: PadNavigator.SetFocus(TvDiscoverShotSel); break;
                    case NavCommand.Right or NavCommand.Left: break;
                    case NavCommand.Up: V8FocusModes(); break;
                    case NavCommand.Down or NavCommand.Back: FocusTvDiscoverPoster(_dFocus); break;
                    case NavCommand.Accept: PadNavigator.Activate(f); break;
                    default: return false;
                }
                QueueTvHints();
                return true;
            case "dshots":
                switch (cmd)
                {
                    case NavCommand.Left or NavCommand.Right: StepDiscoverFrame(cmd == NavCommand.Right ? 1 : -1, cmd.ToString()); V8SyncShotPill(); break;
                    case NavCommand.Up: if (TvDiscoverSave.IsVisible) PadNavigator.SetFocus(TvDiscoverSave); else V8FocusModes(); break;
                    case NavCommand.Down or NavCommand.Back: FocusTvDiscoverPoster(_dFocus); break;
                    case NavCommand.Accept: if (DiscoverArtRow is { } r) OpenTvDiscoverDetails(r, "A on the screenshot arrows"); break;
                    default: return false;
                }
                QueueTvHints();
                return true;
            case "v8mode":
                switch (cmd)
                {
                    case NavCommand.Left or NavCommand.Right:
                        var modes = _v8Modes!.Children.OfType<Button>().Where(b => b.IsEnabled).ToList();
                        int k = modes.IndexOf((Button)f) + (cmd == NavCommand.Right ? 1 : -1);
                        if (k >= 0 && k < modes.Count) PadNavigator.SetFocus(modes[k]);
                        break;
                    case NavCommand.Accept: if (f.DataContext is string key) V8RunMode(key, "A"); break;
                    case NavCommand.Down: if (TvDiscoverSave.IsVisible) PadNavigator.SetFocus(TvDiscoverSave); else FocusTvDiscoverStrip(); break;
                    case NavCommand.Up: PadNavigator.SetFocus(TvTabDiscover); break;
                    case NavCommand.Back: FocusTvDiscoverStrip(); break;
                    default: return false;
                }
                QueueTvHints();
                return true;
        }
        return false;
    }

    private void V8FocusModes()
    {
        var b = _v8Modes?.Children.OfType<Button>().FirstOrDefault(x => x.DataContext as string == V8CurrentMode() && x.IsEnabled) ?? _v8Modes?.Children.OfType<Button>().FirstOrDefault(x => x.IsEnabled);
        if (b is not null) PadNavigator.SetFocus(b); else PadNavigator.SetFocus(TvTabDiscover);
    }

    private List<(string Pad, string Key, string Text, Action Run)> V8DiscoverHints()
    {
        var h = new List<(string Pad, string Key, string Text, Action Run)>
        {
            ("A", "Enter", "Details", () => { if (DiscoverArtRow is { } r) OpenTvDiscoverDetails(r, "footer"); }),
            ("B", "Esc", "Back", () => HandleTvPad(NavCommand.Back)),
            ("Y", "I", "Refine", () => OpenV8Refine(PadNavigator.FocusOf(this) as FrameworkElement, "footer")),
        };
        V8MenuHint(h);
        return h;
    }

    private string V8DiscoverCountText() => _dSeq.Count > 0 ? $"{Math.Clamp(_dFocus, 0, _dSeq.Count - 1) + 1} / {_dSeq.Count}" : "";

    // ===================================================================================================================== Refine drawer

    private string? _v8RefineSel;
    private Button? _v8RefGame;

    private void OpenV8Refine(FrameworkElement? opener, string how)
    {
        if (_discover is not { } d) return;
        var dr = V8BuildDrawer("Refine", "Refine");
        if (dr.Rows.Count == 0)
        {
            V8AddRow(dr, false, "mood", null, "Mood", value: () => V8MoodName, step: dir =>
            {
                _v8Mood = (_v8Mood + dir + MtMoodChips.Length + 1) % (MtMoodChips.Length + 1);
                if (_v8Mood > 0) { _v8LastMood = _v8Mood; _v8Mode = "mood"; V8Search($"Refine › Mood {V8MoodName}", V8ApplyMood); }
                else { _v8Mode = "general"; V8Search("Refine › Mood Any", () => { d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = 0; }); }
                V8SyncModes();
            });
            _v8RefGame = V8AddRow(dr, false, "game", null, "Game", value: () => d.GameIndex >= 0 && d.GameIndex < d.Games.Count ? d.Games[d.GameIndex].Title : "Choose", step: dir =>
            {
                if (d.Games.Count == 0) return;
                int gi = ((d.GameIndex < 0 ? 0 : d.GameIndex) + dir + d.Games.Count) % d.Games.Count;
                d.GameIndex = gi;
                _v8Mode = "game";
                V8Search($"Refine › Game {d.Games[gi].Title}", () => { d.ClearTagsQuiet(); d.LengthIndex = 0; d.GameIndex = gi; });
                V8SyncModes();
            });
            V8AddRow(dr, false, "hide", null, "Hide saved", value: () => DiscoverHideApplied ? "On" : "Off", step: _ => V8RefineHideSaved(dr));
            V8AddRow(dr, false, "shuffle", null, "Shuffle", run: () => { TvDiscoverShuffle_Click(TvDiscoverShuffle, new RoutedEventArgs()); V8RefocusDrawer(dr, "shuffle"); }, aLabel: "Shuffle");
            V8AddRow(dr, false, "reset", null, "Reset filters", run: () =>
            {
                d.ResetFilters(); _v8Mood = 0; _v8Mode = "general";
                if (DiscoverHideApplied) { d.SetHideApplied(false); ApplyDiscoverHidden(DiscoverArtRow, "Refine › Reset filters"); V8RefocusDrawer(dr, "reset"); }
                V8Search("Refine › Reset filters", () => { d.ClearTagsQuiet(); d.SetMode(DiscoverBasis.ModeNone); d.LengthIndex = 0; });
                V8SyncModes();
            }, aLabel: "Reset");
            V8AddRow(dr, true, "more", "", "More filters", run: () =>
            {
                var from = TvDiscoverPoster(_dFocus) ?? (FrameworkElement)TvDiscoverSave;
                V8CloseDrawer("Refine › More filters", restore: false);
                OpenTvRefine(from, "Refine drawer › More filters");
            }, aLabel: "Open");
            dr.OnClosed = how2 => V8RefineClosed(dr);
        }
        _v8RefineSel = DiscoverArtRow?.Result.Vn.Id;
        if (_v8RefGame is not null) _v8RefGame.Visibility = V8CurrentMode() == "game" ? Visibility.Visible : Visibility.Collapsed;
        V8ShowDrawer(dr, opener, null, how);
        V8RefineCount(dr);
    }

    private void V8RefineCount(V8Drawer dr)
    {
        var d = _discover;
        int n = _dPool.Count;
        dr.Sub.Visibility = Visibility.Visible;
        dr.Sub.Text = d is not null && (d.Busy || _v8Pending is not null) ? "Searching…" : n == 0 ? "No matches" : n == 1 ? "1 title" : $"{n} titles";
        AutomationProperties.SetName(dr.Sub, $"Results: {dr.Sub.Text}");
        if (_v8RefGame is not null) _v8RefGame.Visibility = V8CurrentMode() == "game" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void V8RefineHideSaved(V8Drawer dr)
    {
        if (_discover is not { } d) return;
        bool to = !DiscoverHideApplied;
        d.SetHideApplied(to);
        ApplyDiscoverHidden(DiscoverArtRow, to ? "Refine › Hide saved on" : "Refine › Hide saved off");
        MtSyncModes();
        Log.Info($"v1.78 Refine: Hide saved → {(to ? "on" : "off")}; {_dPool.Count} suggestion(s) shown");
        V8RefocusDrawer(dr, "hide");
    }

    /// <summary>A page update under the drawer (a rebuilt rail) moves focus to a poster: the drawer row takes it back.</summary>
    private void V8RefocusDrawer(V8Drawer dr, string? key)
    {
        var row = key is null ? dr.LastRow ?? dr.Rows.FirstOrDefault() : dr.Rows.FirstOrDefault(r => dr.Specs[r].Key == key);
        if (row is not null && _v8Open == dr) PadNavigator.SetFocus(row);
        Dispatcher.BeginInvoke(() => { if (_v8Open == dr && row is not null && !ReferenceEquals(PadNavigator.FocusOf(this), row)) PadNavigator.SetFocus(row); V8RefineCount(dr); V8DrawerFoot(dr); }, DispatcherPriority.Loaded);
    }

    /// <summary>B: back to the title selected when Refine opened if it still passes the filters (on the control it was opened from), else
    /// the nearest valid result, else the empty state.</summary>
    private void V8RefineClosed(V8Drawer dr)
    {
        int at = _v8RefineSel is { } id ? _dSeq.FindIndex(i => i < _dPool.Count && string.Equals(_dPool[i].Result.Vn.Id, id, StringComparison.OrdinalIgnoreCase)) : -1;
        var o = dr.Opener;
        if (at >= 0 && at == _dFocus && o is { IsVisible: true } && (ReferenceEquals(o, TvDiscoverSave) || ReferenceEquals(o, TvDiscoverShotSel) || o.Tag is "v8mode"))
        { PadNavigator.SetFocus(o); }
        else if (at >= 0) FocusTvDiscoverPoster(at);
        else if (_dSeq.Count > 0) FocusTvDiscoverPoster(Math.Clamp(_dFocus, 0, _dSeq.Count - 1));
        else FocusTvDiscoverStrip();
        Log.Info($"v1.78 Refine closed: {(at >= 0 ? "the same title" : _dSeq.Count > 0 ? "its title is filtered out → the nearest result" : "no results → the empty state")}; focus {PadNavigator.DescribeFocus(this)}");
    }

    /// <summary>Results changed (or a search started) while the drawer is open: its count and rows follow.</summary>
    private void V8RefineResultsChanged()
    {
        if (_v8Open is { Name: "Refine" } dr) { V8RefineCount(dr); V8RefreshRows(dr); if (PadNavigator.FocusOf(this) is not Button fb || !dr.Rows.Contains(fb)) V8RefocusDrawer(dr, null); }
    }
}
