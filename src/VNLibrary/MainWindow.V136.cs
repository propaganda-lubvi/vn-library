using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.36:
/// <list type="bullet">
/// <item>Want to read › Single title: the title's upright poster beside the title and facts (the synopsis below at full width).</item>
/// <item>Discover: a low-resolution preview sits lower and inset from the right, clear of the header, the text and the selector.</item>
/// <item>Sort in TV Library (Recently played, Recently added, Title A–Z / Z–A) and Want to read (Recently / Oldest saved, Title
/// A–Z / Z–A), each saved on its own; the selected title is kept by identity.</item>
/// </list>
/// The Details gallery (fixed viewport, centred strip) is in MainWindow.V130DiscoverDetails.cs; Play Next in the launch menu in
/// MainWindow.V124.cs.
/// </summary>
public partial class MainWindow
{
    // ---------- Single title: the poster ----------

    /// <summary>
    /// The poster beside the title (Single title only): the row's cover from the existing resolver (the user's own poster, else the
    /// VNDB cover the content filter allows), whole and upright over a soft copy of itself; without one, the title (and the content
    /// filter note). Its box has a fixed size, so the header never moves while it loads.
    /// </summary>
    private void ShowDdSinglePoster(Views.DiscoverRow? r)
    {
        bool on = r is not null && (DdSingle || MtDdOn); // v1.69 muted TEST: the cover beside the title
        TvDdPosterHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { TvDdPosterImg.Source = TvDdPosterSoft.Source = null; return; }
        double layoutH = 1080 / Math.Max(0.5, S.Settings.TvUiScale);
        var (pw, h) = DetailsPoster.Want(layoutH); // v1.49 a little larger (was 150×225 / 124×186)
        TvDdPosterHost.Height = h;
        TvDdPosterHost.Width = pw;
        TvDdPosterHost.Margin = new Thickness(0, 6, layoutH >= 1000 ? 28 : 22, 0);
        var item = Wishlist.Get(r!.Result.Vn.Id);
        var cover = r.Cover ?? (item is not null ? Wishlist.Cover(item, 460) : null) ?? LibraryEditionsOf(r.Result.Vn.Id).Select(e => e.Cover).FirstOrDefault(c => c is not null); // v1.75 a standalone Details of a saved title: its saved poster
        bool hidden = item is { PosterArt: null, CoverHidden: true };
        TvDdPosterImg.Source = cover;
        TvDdPosterSoft.Source = TinyCover.Of(cover);
        TvDdPosterTitle.Text = r.Title;
        TvDdPosterTitle.Visibility = cover is null ? Visibility.Visible : Visibility.Collapsed;
        TvDdPosterNote.Text = hidden ? "Cover hidden (content filter)" : "";
        TvDdPosterNote.Visibility = cover is null && hidden ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(TvDdPosterHost, cover is null ? $"Poster: {(hidden ? "hidden by the content filter" : "none")}" : $"Poster of {r.Title}");
        string what = cover is null ? (hidden ? "placeholder (content filter)" : "placeholder (no cover)") : item?.PosterArt is not null ? "own poster" : "VNDB cover";
        Log.Info($"TV Want to read details: single title poster {TvDdPosterHost.Width:0}x{h:0} ({what}{(cover is System.Windows.Media.Imaging.BitmapSource b ? $" {b.PixelWidth}x{b.PixelHeight}" : "")})");
    }

    // ---------- Discover: where a low-resolution preview goes ----------

    private (System.Windows.Media.Imaging.BitmapSource Bmp, System.Windows.Media.Imaging.BitmapSource Soft)? _heroBounded;
    private bool _heroHooked;

    /// <summary>
    /// The room for a bounded (low-resolution) preview, in the hero's own units: below the page's top controls, above the screenshot
    /// selector and the Suggestions rail, inset from the right edge, and beside the title and synopsis (or above them when that
    /// leaves more room). The picture is then centred vertically in it and set against its right side.
    /// </summary>
    private Rect BoundedHeroRoom()
    {
        double W = TvDiscoverHero.ActualWidth, H = TvDiscoverHero.ActualHeight;
        double k = TvScale.ScaleX > 0 ? TvScale.ScaleX : 1;
        Rect Of(FrameworkElement e) => e.IsVisible || e.Visibility == Visibility.Hidden
            ? e.TransformToVisual(TvDiscoverHero).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)) : Rect.Empty;
        var head = Of(TvDiscoverHeadBlock);
        var tabs = Of(TvHeader);
        double top = Math.Max(head.IsEmpty ? 0 : head.Bottom, tabs.IsEmpty ? 0 : tabs.Bottom) + 30 * k;
        var pager = Of(TvDiscoverPager);
        var rail = Of(TvDiscoverRailBlock);
        double bottom = !pager.IsEmpty && pager.Height > 0 ? pager.Top - 22 * k : !rail.IsEmpty ? rail.Top - 22 * k : H * 0.75;
        double right = W - 72 * k;                     // the page's own side margin: a safe inset from the screen edge
        double left = 92 * k;
        var info = Of(TvDiscoverInfo);
        var beside = new Rect(new Point(Math.Max(left, info.IsEmpty ? left : info.Right + 48 * k), top), new Point(right, Math.Max(top + 1, bottom)));
        var above = new Rect(new Point(left, top), new Point(right, Math.Max(top + 1, info.IsEmpty ? bottom : Math.Min(bottom, info.Top - 22 * k))));
        if (info.IsEmpty) return beside;
        // the option that gives a 16:9 picture more room
        double Fit(Rect r) => Math.Min(r.Width, r.Height * 16 / 9);
        return Fit(beside) >= Fit(above) ? beside : above;
    }

    /// <summary>Places the bounded picture in <see cref="BoundedHeroRoom"/> (aspect ratio and the enlargement cap kept). Returns the log text.</summary>
    private string PlaceBoundedHero(System.Windows.Media.Imaging.BitmapSource bmp, System.Windows.Media.Imaging.BitmapSource soft)
    {
        _heroBounded = (bmp, soft);
        if (!_heroHooked)
        {
            _heroHooked = true;
            void Again(object? s, SizeChangedEventArgs e) { if (_heroBounded is { } hb && ReferenceEquals(TvDiscoverHeroImg.Source, hb.Bmp)) PlaceBoundedHero(hb.Bmp, hb.Soft); }
            TvDiscoverInfo.SizeChanged += Again;
            TvDiscoverHero.SizeChanged += Again;
        }
        double dpi = VisualTreeHelperDpi();
        double W = TvDiscoverHero.ActualWidth, H = TvDiscoverHero.ActualHeight;
        var room = BoundedHeroRoom();
        var (dw, dh) = HeroLayout.LimitedSize(bmp.PixelWidth, bmp.PixelHeight, room.Width * dpi, room.Height * dpi);
        double w = dw / dpi, h = dh / dpi;
        double x = room.Right - w, y = room.Top + Math.Max(0, (room.Height - h) / 2);
        var img = TvDiscoverHeroImg;
        img.Stretch = Stretch.Fill; img.Width = w; img.Height = h;
        img.HorizontalAlignment = HorizontalAlignment.Left; img.VerticalAlignment = VerticalAlignment.Top;
        img.Margin = new Thickness(x, y, 0, 0);
        // sharp in the middle; the left edge fades into the soft copy, the other edges only slightly
        img.OpacityMask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Colors.Black, 0.16), new(Colors.Black, 0.97), new(Colors.Transparent, 1) }, new Point(0, 0), new Point(1, 0));
        // absolute (the layer's own units): a relative mask maps to the picture's bounds, not the screen's, and hid most of it
        TvDiscoverHeroFeather.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, 0), new(Colors.Black, 0.05), new(Colors.Black, 0.93), new(Colors.Transparent, 1),
        }, new Point(0, y), new Point(0, y + h)) { MappingMode = BrushMappingMode.Absolute };
        Panel.SetZIndex(TvDiscoverHeroFeather, 5); // above the page shading: it is clear of the text, so it needs none
        TvDiscoverHeroSoft.Source = soft; TvDiscoverHeroSoft.Visibility = Visibility.Visible;
        return $"low resolution: shown {dw:0}x{dh:0} at {x * dpi:0},{y * dpi:0} of {W * dpi:0}x{H * dpi:0} in room {room.Left * dpi:0},{room.Top * dpi:0} {room.Width * dpi:0}x{room.Height * dpi:0} " +
               $"(enlarged {dw / bmp.PixelWidth:0.00}x; filling would be {Math.Max(W * dpi / bmp.PixelWidth, H * dpi / bmp.PixelHeight):0.00}x), soft copy behind";
    }

    /// <summary>A full-size picture fills the screen as before (under the page shading).</summary>
    private void ResetHeroPlacement()
    {
        _heroBounded = null;
        TvDiscoverHeroImg.Margin = new Thickness(0);
        Panel.SetZIndex(TvDiscoverHeroFeather, 0);
    }

    // ---------- Sort: TV Library ----------

    private string TvLibSortMode => TvSort.LibraryMode(S.Settings.TvLibrarySort, _vm.Sort);

    /// <summary>The TV Library's order (Grid and Carousel share it): the shelf's search, status and collection, then this order.</summary>
    private List<EntryViewModel> TvLibraryOrder(IEnumerable<EntryViewModel> shown) =>
        TvSort.Library(shown, TvLibSortMode, e => e.Title ?? "", e => e.Edition, e => e.IsPinned, e => e.Model.LastPlayedUtc, e => e.Model.AddedUtc, e => e.Id);

    private void UpdateTvSortLabels()
    {
        string lib = TvSort.Label(TvLibSortMode), want = TvSort.Label(TvSort.WantMode(S.Settings.TvWantSort));
        TvLibSortText.Text = $"Sort: {lib}";
        AutomationProperties.SetName(TvLibSortButton, $"Sort library: {lib}");
        AutomationProperties.SetHelpText(TvLibSortButton, "Choose sort");
        TvWantSortText.Text = $"Sort: {want}";
        AutomationProperties.SetName(TvWantSortButton, $"Sort saved titles: {want}");
        AutomationProperties.SetHelpText(TvWantSortButton, "Choose sort");
        UpdateWantCount(); // v1.72 the heading's count
        TvWantSortCount.Text = WantFiltering ? $"{_wantCards.Count} of {Wishlist.Items().Count} saved" // v1.40 Search saved
            : _wantCards.Count == 1 ? "1 saved title" : $"{_wantCards.Count} saved titles";
        Dispatcher.BeginInvoke(FitWantToolbar, System.Windows.Threading.DispatcherPriority.Loaded); // v1.40
    }

    private void TvLibSort_Click(object sender, RoutedEventArgs e) => OpenTvSortSheet(library: true);
    private void TvWantSort_Click(object sender, RoutedEventArgs e) => OpenTvSortSheet(library: false);

    /// <summary>The choices as a sheet (the current one marked and focused); A chooses, B leaves it as it was. Focus returns to the button.</summary>
    private void OpenTvSortSheet(bool library, FrameworkElement? anchor = null, string? focusKey = null)
    {
        string current = library ? TvLibSortMode : TvSort.WantMode(S.Settings.TvWantSort);
        var modes = library ? TvSort.LibraryModes : TvSort.WantModes;
        string Glyph(string m) => m switch
        {
            TvSort.RecentlyPlayed => "", TvSort.RecentlyAdded => "", TvSort.RecentlySaved => "", TvSort.OldestSaved => "",
            TvSort.TitleDesc => "", _ => "",
        };
        var rows = modes.Select(m => new SheetRow(null, false, TvSort.Label(m), m == current, $"Sort by {TvSort.Label(m)}",
            () => { if (library) SetTvLibSort(m, "sheet"); else SetTvWantSort(m, "sheet"); }) { Glyph = Glyph(m), SavedText = "Current", Key = m }).ToList();
        anchor ??= library ? (FrameworkElement)TvLibSortButton : TvWantSortButton; // v1.61.1 Muted Wallpaper: the Filters button
        if (!library) { var an = anchor; rows.Add(WantCardMetaRow(() => OpenTvSortSheet(false, an, "cardmeta"))); } // v1.74 the page's one menu outside Muted
        string sub = library ? "Grid and Carousel. Pinned games stay first." : "Details' title rail and Previous / Next follow this order.";
        OpenTvSheet(library ? "Sort Library" : "Sort Want to read", sub, rows, anchor, library ? "library sort" : "want sort", focusKey: focusKey ?? current, width: TvMenuWidth);
    }

    private void SetTvLibSort(string mode, string how)
    {
        var sel = (LibCarousel ? LibCar.Items.ElementAtOrDefault(LibCar.Index)?.DataContext as EntryViewModel : null) ?? _vm.Selected;
        bool same = mode == TvLibSortMode && S.Settings.TvLibrarySort is not null;
        S.Settings.TvLibrarySort = mode;
        S.SaveSettings();
        UpdateTvSortLabels();
        if (same) { Log.Info($"TV Library sort: {mode} kept ({how})"); return; }
        RefreshTvLists("sort");
        if (sel is not null && _vm.Selected != sel && _tvLibrary.Contains(sel)) _vm.Selected = sel; // the same title stays selected
        if (LibCarousel)
        {
            if (sel is not null) LibCarouselFocusTarget(sel);
        }
        else if (sel is not null) Dispatcher.BeginInvoke(() => { if (TvPart(TvLibraryList, sel, "cover") is { } g) TvReveal(g); }, DispatcherPriority.Loaded);
        Cue(UiCue.Confirm, "library sort");
        Log.Info($"TV Library sort → {mode} ({how}, saved); selected '{sel?.Title}' now {(sel is null ? "-" : $"{_tvLibrary.IndexOf(sel) + 1} / {_tvLibrary.Count}")}; order: " +
                 string.Join(" | ", _tvLibrary.Select(e => e.Title)));
    }

    // ---------- Sort: Want to read ----------

    private void SetTvWantSort(string mode, string how)
    {
        S.Settings.TvWantSort = mode;
        S.SaveSettings();
        ReloadWant(_want?.VnId ?? _wantSelectedId, keepScroll: true); // the shown (focused) saved title stays selected, by id
        UpdateTvSortLabels();
        if (_want is { } c) Dispatcher.BeginInvoke(() => { if (TvWantPart(c, "wcover") is { IsVisible: true } cover) TvReveal(cover); }, DispatcherPriority.Loaded);
        Cue(UiCue.Confirm, "want sort");
        Log.Info($"TV Want to read sort → {mode} ({how}, saved); selected '{_want?.Title}' now {(_want is null ? "-" : $"{_wantCards.IndexOf(_want) + 1} / {_wantCards.Count}")}; order: " +
                 string.Join(" | ", _wantCards.Select(w => w.Title)));
    }

    /// <summary>The saved titles in the chosen order (Desktop's Want to read page shows the same list).</summary>
    private IReadOnlyList<WantToReadItem> SortedWishlist()
    {
        var all = TvSort.Want(Wishlist.Items(), TvSort.WantMode(S.Settings.TvWantSort));
        return WantFiltering ? WantSearch.Filter(all, _wantQuery, WantLinkedNames) : all; // v1.40 Search saved (TV)
    }

    /// <summary>Pad moves for the Want to read Sort button: Down to the shown poster, Up to the tab row.</summary>
    private bool WantSortMove(FrameworkElement f, NavCommand cmd)
    {
        if (!ReferenceEquals(f, TvWantSortButton)) return false;
        switch (cmd)
        {
            case NavCommand.Down: FocusWantCard(null); return true;
            case NavCommand.Up: var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); return true;
            case NavCommand.Left: return true;
            case NavCommand.Right: if (TvWantPrimary.IsVisible) { PadNavigator.SetFocus(TvWantPrimary); OnTvFocus(TvWantPrimary); TvReveal(TvWantPrimary); } return true;
        }
        return false;
    }
}
