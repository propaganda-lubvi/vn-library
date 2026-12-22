using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
/// v1.38 the Series shelf (TV Mode), opened from Details: the work's series in VNDB's order (see <see cref="SeriesBuilder"/>),
/// one row for the line, separate rows for branches, alternative versions, side stories and fan discs. Spoiler-free: covers,
/// titles and years only.
/// <list type="bullet">
/// <item>What is known is kept in <c>cache\series.json</c>, so the shelf opens at once and offline; VNDB is asked in the
/// background and the rows fill in. A failed request leaves what is shown and says so.</item>
/// <item>Covers: an edition in the library, then the saved title's poster (the user's own when set), then VNDB's cover through
/// the app's image cache, unless the content filter hides it (then a title tile).</item>
/// <item>Each part shows whether it is the current one, in the library or in Want to read. A opens its choices: Details, Play
/// (a linked library edition), Save to / Remove from Want to read, Link a local copy… (the existing add-edition flow, linked
/// by VNDB id, so nothing is duplicated). B goes back to where the shelf was opened, on the same control.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private Grid? _seriesRoot;
    private StackPanel? _seriesRows;
    private TextBlock? _seriesTitle, _seriesNote;
    private Image? _seriesGlowA, _seriesGlowB;
    private bool _seriesGlowFrontA;
    private Dictionary<string, SeriesNode>? _seriesKnown;
    private string _seriesId = "", _seriesWork = "";
    private FrameworkElement? _seriesOrigin;
    private int _seriesVer;
    private string? _seriesFocusId, _seriesReturnId;
    private bool _ddStandalone;
    private readonly Dictionary<string, Views.DiscoverRow> _seriesCards = new();

    private bool SeriesOpen => _seriesRoot is { Visibility: Visibility.Visible };

    private const double SeriesW = 232, SeriesH = 348, SeriesSmallW = 148, SeriesSmallH = 222, SeriesGap = 30;
    /// <summary>
    /// v1.39 the vertical gap under each Details link (Series, Previous work, Sequel): when they wrap onto a second line, the two
    /// rows' focus outlines (drawn a few px outside each button) keep clear of each other. The panel's bottom margin takes the
    /// last row's gap back, so a single row sits exactly where it did.
    /// </summary>
    private const double DdLinkRowGap = 18;

    /// <summary>v1.39 extra room between two sections (columns) beyond the cards' own gap, so their headings and labels stay apart.</summary>
    private const double SeriesColumnGap = 34;

    // ---------- What is known (cache) ----------

    private string SeriesCachePath => System.IO.Path.Combine(S.Paths.Root, "cache", "series.json");

    private sealed record CachedRelation(string Id, string Title, string Relation, bool Official, string? Released);
    private sealed record CachedNode(string Id, string Title, string? Released, List<CachedRelation> Relations, string? ImageUrl, bool ImageSensitive, DateTime FetchedUtc);

    private Dictionary<string, SeriesNode> SeriesKnown()
    {
        if (_seriesKnown is not null) return _seriesKnown;
        _seriesKnown = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (System.IO.File.Exists(SeriesCachePath))
                foreach (var n in JsonSerializer.Deserialize<List<CachedNode>>(System.IO.File.ReadAllText(SeriesCachePath)) ?? [])
                {
                    _seriesKnown[n.Id] = new SeriesNode(n.Id, n.Title, n.Released, n.Relations.Select(r => new VndbRelation(r.Id, r.Title, r.Relation, r.Official, r.Released)).ToList(), true, n.ImageUrl, n.ImageSensitive);
                    _seriesFetched[n.Id] = n.FetchedUtc;
                }
        }
        catch (Exception ex) { Log.Warn($"Series: the saved series data couldn't be read ({ex.Message}); it will be fetched again"); }
        return _seriesKnown;
    }

    private readonly Dictionary<string, DateTime> _seriesFetched = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _seriesSaveLock = new();
    private int _seriesSaveTicket;

    private void SaveSeriesKnown()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(SeriesCachePath)!);
            var list = SeriesKnown().Values.Where(n => n.Loaded).Select(n => new CachedNode(n.Id, n.Title, n.Released,
                n.Relations.Select(r => new CachedRelation(r.Id, r.Title, r.Relation, r.Official, r.Released)).ToList(), n.ImageUrl, n.ImageSensitive,
                _seriesFetched.TryGetValue(n.Id, out var t) ? t : DateTime.UtcNow)).ToList();
            // v1.44 written off the UI thread (it happens while Details slides in); one write at a time, the newest list last
            string json = JsonSerializer.Serialize(list), path = SeriesCachePath;
            int ticket = Interlocked.Increment(ref _seriesSaveTicket);
            _ = Task.Run(() =>
            {
                lock (_seriesSaveLock)
                {
                    if (ticket != Volatile.Read(ref _seriesSaveTicket)) return; // a newer list is on its way
                    try { System.IO.File.WriteAllText(path, json); }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Log.Warn($"Series: couldn't save the series data ({ex.Message})"); }
                }
            });
        }
        catch (Exception ex) { Log.Warn($"Series: couldn't save the series data ({ex.Message})"); }
    }

    private void RememberSeriesWork(VndbVn vn)
    {
        string? url = vn.Image is { } img ? new[] { img.Url, img.Thumbnail }.FirstOrDefault(u => u is { Length: > 0 } && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.EndsWith("vndb.org")) : null;
        string id = vn.Id.ToLowerInvariant();
        SeriesKnown()[id] = new SeriesNode(id, vn.Title, vn.Released, vn.Relations, true, url, vn.Image?.IsSensitive ?? false);
        _seriesFetched[id] = DateTime.UtcNow;
    }

    /// <summary>Whether a Series button makes sense for this work: unknown yet (true: it will look), or known to have parts.</summary>
    private bool SeriesWorthOffering(string? vnId)
    {
        if (WantToRead.NormalizeId(vnId) is not { } id) return false;
        return !SeriesKnown().TryGetValue(id, out var n) || !n.Loaded || SeriesBuilder.Build(id, SeriesKnown()).Any;
    }

    // ---------- Open / close ----------

    /// <summary>Open the shelf for a VNDB work. <paramref name="origin"/> gets focus back on B.</summary>
    private void OpenSeries(string vnId, string title, FrameworkElement? origin, string how)
    {
        if (!_tv || WantToRead.NormalizeId(vnId) is not { } id) return;
        if (_seriesReturnId is not null && SeriesKnownLine(id).Contains(_seriesId))
        {
            // Details of a part that was opened from this shelf: its Series button goes back to the shelf.
            Log.Info($"Series: back to the open shelf from {id} ({how})");
            HandleTvPad(NavCommand.Back);
            return;
        }
        EnsureSeriesPage();
        _seriesId = id; _seriesWork = title; _seriesOrigin = origin; _seriesFocusId = _seriesFromApp is int fa && HasSteamParts(id) ? $"steam:{fa}" : id;
        if (!_steamParts.ContainsKey(id) && !_steamPartsAsked.Contains(id)) // v1.64 a work split into Steam releases
            _ = SteamPartsAsync(id).ContinueWith(_ => { if (SeriesOpen && _seriesId == id && HasSteamParts(id)) BuildSeries(SeriesBuilder.Build(id, SeriesKnown()), "from VNDB"); }, TaskScheduler.FromCurrentSynchronizationContext());
        _seriesRoot!.Visibility = Visibility.Visible;
        Cue(UiCue.Confirm, "Series shelf opened");
        BuildSeries(SeriesBuilder.Build(id, SeriesKnown()), "saved on this PC");
        if (Animate) PanelEntrance(_seriesRoot, 170, 10);
        Log.Info($"Series: shelf opened for {id} '{title}' ({how})");
        _ = LoadSeries(id);
        QueueTvHints();
    }

    private HashSet<string> SeriesKnownLine(string id) =>
        SeriesBuilder.Build(id, SeriesKnown()).Rows.SelectMany(r => r.Parts).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void CloseSeries(string how, bool refocus = true)
    {
        if (!SeriesOpen) return;
        _seriesVer++;
        _seriesRoot!.Visibility = Visibility.Collapsed;
        MinCoverClosed("Series"); // v1.58.1
        _seriesRows!.Children.Clear();
        _seriesCards.Clear();
        _seriesCoverAsked.Clear();
        _seriesGlowA!.Source = _seriesGlowB!.Source = null;
        Cue(UiCue.Back, "Series shelf closed");
        Log.Info($"Series: shelf closed ({how})");
        if (!refocus) return;
        var origin = _seriesOrigin;
        Dispatcher.BeginInvoke(() =>
        {
            if (origin is { IsVisible: true }) PadNavigator.SetFocus(origin);
            else if (TvDdOpen) FocusDdActions();
            else EnsureTvFocus();
            Log.Info($"Series: focus back on {PadNavigator.DescribeFocus(this)}");
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Follow prequels and sequels on VNDB until the line is whole (a few small requests), refreshing the rows as they arrive.</summary>
    private async Task LoadSeries(string id)
    {
        int ver = ++_seriesVer;
        var known = SeriesKnown();
        bool asked = false;
        try
        {
            // The work itself is refreshed when it was last fetched a while ago (a new sequel may have been added).
            var first = SeriesBuilder.Frontier(id, known);
            if (first.Count == 0 && (!_seriesFetched.TryGetValue(id, out var when) || DateTime.UtcNow - when > TimeSpan.FromDays(7))) first = [id];
            for (int round = 0; round < 6 && first.Count > 0; round++)
            {
                asked = true;
                if (DebugEnv("VNLIBRARY_DEBUG_SERIES_FAIL") == "1") { await Task.Delay(400); throw new VndbException(VndbErrorKind.Offline, "VNDB couldn't be reached (simulated for testing)"); }
                if (int.TryParse(DebugEnv("VNLIBRARY_DEBUG_SERIES_DELAY"), out int ms) && ms > 0) await Task.Delay(ms);
                var got = await S.Vndb.GetVnsAsync(first.Take(25));
                foreach (var vn in got) RememberSeriesWork(vn);
                // A work VNDB no longer has: marked loaded with what a relation said, so it isn't asked for again.
                foreach (var miss in first.Take(25).Where(f => got.All(g => !string.Equals(g.Id, f, StringComparison.OrdinalIgnoreCase))))
                    if (!known.ContainsKey(miss)) known[miss] = new SeriesNode(miss, SeriesBuilder.Build(id, known).Rows.SelectMany(r => r.Parts).FirstOrDefault(p => p.Id == miss)?.Title ?? miss, null, [], true);
                Log.Info($"Series: {id} round {round + 1}: asked {string.Join(", ", first.Take(25))}; got {got.Count}");
                if (ver == _seriesVer && SeriesOpen && _seriesId == id) BuildSeries(SeriesBuilder.Build(id, known), "updating");
                first = SeriesBuilder.Frontier(id, known);
            }
            if (asked) SaveSeriesKnown();
            if (ver != _seriesVer || !SeriesOpen || _seriesId != id) return;
            var shelf = SeriesBuilder.Build(id, known);
            BuildSeries(shelf, asked ? "from VNDB" : "saved on this PC");
            Log.Info($"Series: {id} → {(shelf.Any ? string.Join(" | ", shelf.Rows.Select(r => $"{r.Label}: {string.Join(" → ", r.Parts.Select(p => p.Id + (p.Current ? "*" : "")))}")) : "no series on VNDB")}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Series: {id} couldn't be updated from VNDB ({ex.GetBaseException().Message}); showing what is saved on this PC");
            if (ver != _seriesVer || !SeriesOpen || _seriesId != id) return;
            BuildSeries(SeriesBuilder.Build(id, known), "offline");
        }
    }

    // ---------- The page ----------

    private void EnsureSeriesPage()
    {
        if (_seriesRoot is not null) return;
        var host = (Grid)TvDdPage.Parent;
        _seriesRoot = new Grid { Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_seriesRoot, 3);
        AutomationProperties.SetName(_seriesRoot, "Series shelf");
        var back = new Border { Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09)), Tag = "seriesback" };
        _seriesRoot.Children.Add(back);
        _seriesRoot.Children.Add(_vnSeriesBackdrop = NewSeriesBackdrop("VN Series")); // v1.50 the focused part's art (Lighting no longer hides it)
        // a soft wash of the focused cover behind the rows (two layers that cross-fade); never over the text column's contrast
        _seriesGlowA = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
        _seriesGlowB = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
        foreach (var g in new[] { _seriesGlowA, _seriesGlowB })
        {
            RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.Linear);
            g.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 60, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
            _seriesRoot.Children.Add(g);
        }
        var shade = SeriesShade(); shade.Tag = "seriesshade"; _seriesRoot.Children.Add(shade); // v1.50 lighter: the art shows on the right
        var card = new Grid { Margin = new Thickness(72, 26, 72, 204) }; // v1.38.1 (was 34; small cards 164×246 → 148×222): two rows fit at Default
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var crumb = new TextBlock { Text = "DETAILS  /  SERIES", FontSize = 20, FontWeight = FontWeights.SemiBold };
        crumb.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        card.Children.Add(crumb);
        var head = new StackPanel { Margin = new Thickness(0, 6, 0, 8) }; // v1.38.1 tighter (rows fit: see RevealSeriesPart)
        _seriesTitle = new TextBlock { FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 54, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _seriesTitle.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _seriesNote = new TextBlock { FontSize = 23, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _seriesNote.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        head.Children.Add(_seriesTitle); head.Children.Add(_seriesNote);
        Grid.SetRow(head, 1); card.Children.Add(head);
        // v1.39 the sections are side-by-side columns (heading above its cards) on one horizontal strip; it scrolls sideways
        // (and, only when a UI size leaves too little height, vertically) so the focused card is always whole in view.
        var scroll = _seriesScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Margin = new Thickness(-40, 0, -40, 0) };
        _seriesRows = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(48, 14, 40, 16) }; // v1.50 room for the first card's ring
        scroll.Content = _seriesRows;
        Grid.SetRow(scroll, 2); card.Children.Add(scroll);
        EnsureSeriesOverflow(card); // v1.52 "N more" markers, a position track and mouse drag
        _seriesRoot.Children.Add(card);
        // v1.38.1 directly above the Details page and BELOW everything declared after it (the choice sheet, viewer, keyboard…):
        // appended last, the shelf covered a part's choices sheet, which then took A/B unseen ("A Choose / B Close", no Details).
        host.Children.Insert(host.Children.IndexOf(TvDdPage) + 1, _seriesRoot);
        Panel.SetZIndex(_seriesRoot, Panel.GetZIndex(TvDdPage));
        ApplyTvOled(); // the new page's background and shade follow OLED Black (on or off)
    }

    private Views.DiscoverRow SeriesCard(SeriesPart p)
    {
        if (SteamPartApp(p.Id) is int sapp) return _seriesCards.TryGetValue(p.Id, out var sh) ? sh : _seriesCards[p.Id] = SteamPartCard(p, sapp); // v1.64
        if (_seriesCards.TryGetValue(p.Id, out var have))
        {
            // made before the work's data arrived (only its name was known then): its cover is asked for now
            if (have.Cover is null && SeriesKnown().GetValueOrDefault(p.Id) is { ImageUrl: { } late } lateNode && !(lateNode.ImageSensitive && ArtFilter.HideNsfw) && _seriesCoverAsked.Add(p.Id)) LoadSeriesCover(have, p.Id, late);
            return have;
        }
        var node = SeriesKnown().GetValueOrDefault(p.Id);
        var saved = Wishlist.Get(p.Id);
        var owned = LibraryEditionsOf(p.Id);
        bool hidden = node is { ImageSensitive: true } && ArtFilter.HideNsfw && saved is null && owned.Count == 0; // v1.39 only with Hide NSFW artwork on
        var vn = new DiscoverVn(p.Id, p.Title) { Released = p.Released, ImageUrl = hidden ? null : node?.ImageUrl };
        var row = new Views.DiscoverRow { Result = new DiscoverResult(vn, 0, "", owned.Count > 0), IsSaved = saved is not null, CoverUrl = hidden ? null : node?.ImageUrl };
        // library edition's cover, then the saved title's poster, then VNDB's cover through the image cache
        row.Cover = owned.Select(o => o.Cover).FirstOrDefault(c => c is not null) ?? (saved is not null ? Wishlist.Cover(saved, 460) : null);
        if (row.Cover is null && !hidden && node?.ImageUrl is { } url && _seriesCoverAsked.Add(p.Id)) LoadSeriesCover(row, p.Id, url);
        _seriesCards[p.Id] = row;
        return row;
    }

    private readonly HashSet<string> _seriesCoverAsked = new(StringComparer.OrdinalIgnoreCase);

    private void LoadSeriesCover(Views.DiscoverRow row, string id, string url) =>
        _ = RemoteImages.LoadAsync(url, 460).ContinueWith(c =>
        {
            if (c.IsCompletedSuccessfully && c.Result is { } bmp) { row.Cover = bmp; if (_seriesFocusId == id && SeriesOpen) SeriesGlow(bmp); }
            else { _seriesCoverAsked.Remove(id); Log.Info($"Series: cover of {id} not available (title tile shown)"); }
        }, TaskScheduler.FromCurrentSynchronizationContext());

    private static string SeriesYear(string? released) => released is { Length: >= 4 } d && char.IsDigit(d[0]) ? d[..4] : "";

    private void BuildSeries(SeriesShelf shelf, string source)
    {
        if (_seriesRows is null) return;
        shelf = WithSteamParts(shelf, _seriesId); // v1.64
        var keep = (PadNavigator.FocusOf(this) as FrameworkElement)?.DataContext is Views.DiscoverRow fr && _seriesCards.ContainsValue(fr) ? fr.Result.Vn.Id : _seriesFocusId;
        _seriesRows.Children.Clear();
        var main = shelf.Rows.FirstOrDefault(r => r.Kind == SeriesRowKind.Main);
        int at = main?.Parts.ToList().FindIndex(p => p.Current) ?? -1;
        // v1.83 "part N of M" only for a numbered member of the ordered main series; a parent work or an unnumbered entry has no counter
        // (1.64–1.82.1 showed "part 0 of 2" when the edition was linked to the parent work, as the ef Steam releases are)
        _seriesTitle!.Text = SeriesIdentity.PartLabel(main?.Parts, at) is { } partLabel && shelf.Any ? $"{_seriesWork}  ·  {partLabel}" : _seriesWork;
        Log.Info($"Series: heading '{_seriesTitle.Text}' (current {(at >= 0 ? main!.Parts[at].Id : "not a numbered part")}, from AppID {_seriesFromApp?.ToString() ?? "none"})");
        _seriesNote!.Text = !shelf.Any
            ? source switch { "updating" or "saved on this PC" => "Looking up the series on VNDB…", "offline" => "VNDB couldn't be reached, and nothing about this series is saved on this PC yet.", _ => "VNDB lists no other parts or versions of this work." }
            : source switch { "offline" => "VNDB couldn't be reached. Showing what is saved on this PC.", "updating" => "Checking VNDB for more parts…", _ => shelf.Complete ? "In VNDB's order. Covers and titles only." : "In VNDB's order. Some parts couldn't be checked." };
        for (int ri = 0; ri < shelf.Rows.Count; ri++)
        {
            var r = shelf.Rows[ri];
            // v1.39 one card size for every section: they share one strip, and a lone card per section has plenty of room
            double w = SeriesW, h = SeriesH;
            var column = new StackPanel { Tag = "seriescol", Margin = new Thickness(0, 0, ri < shelf.Rows.Count - 1 ? SeriesColumnGap : 0, 0), VerticalAlignment = VerticalAlignment.Top };
            var label = new TextBlock { Text = r.Kind == SeriesRowKind.Main && r.Parts.Count > 1 ? "Series" : r.Label, FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
            column.Children.Add(label);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Tag = "seriesrow" };
            AutomationProperties.SetName(line, r.Label);
            bool arrows = r.Kind is SeriesRowKind.Main && r.Parts.Count > 1;
            for (int i = 0; i < r.Parts.Count; i++)
            {
                var p = r.Parts[i];
                var row = SeriesCard(p);
                var item = (StackPanel)BuildRailCard(row, "seriespart", w, h, SeriesGap);
                if (i == r.Parts.Count - 1) item.Margin = new Thickness(0); // the column's own gap follows
                var b = (Button)item.Children[0];
                int? steamApp = SteamPartApp(p.Id); // v1.64 a Steam part: in the launcher by its AppID
                bool owned = steamApp is int sa ? SteamPartEntry(sa) is not null : OwnsFullEdition(p.Id), demoOnly = steamApp is null && !owned && LibraryEditionsOf(p.Id).Count > 0, saved = steamApp is null && Wishlist.Contains(p.Id);
                string state = string.Join(" · ", new[] { p.Current ? "Current" : null, owned ? "In your library" : demoOnly ? "Demo in library" : null, saved ? "Want to read" : null }.Where(x => x is not null));
                string year = SeriesYear(p.Released);
                AutomationProperties.SetName(b, $"{r.Label} part {i + 1} of {r.Parts.Count}: {p.Title}{(year.Length > 0 ? $", {year}" : "")}{(state.Length > 0 ? $", {state}" : ", not in your library")}");
                if (p.Current) b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
                string shortState = state.Replace("In your library", "In library"); // v1.38.1 fits under a small card
                var info = new TextBlock { Text = state.Length > 0 ? shortState : year, FontSize = 16, FontWeight = state.Length > 0 ? FontWeights.SemiBold : FontWeights.Normal, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                info.SetResourceReference(TextBlock.ForegroundProperty, p.Current ? "AccentHoverBrush" : "T_FFEADFD9");
                item.Children.Add(info);
                SetSeriesBadge(b, p.Current ? "Current" : owned ? "In library" : demoOnly ? "Demo" : saved ? "Saved" : null);
                b.Click += (_, _) => OpenSeriesPartSheet(p, b);
                b.GotFocus += (_, _) => { _seriesFocusId = p.Id; RevealSeriesPart(b, label, item); SeriesBackdropFollow(p.Id, row); QueueTvHints(); };
                line.Children.Add(item);
                if (arrows && i < r.Parts.Count - 1)
                {
                    var arrow = new TextBlock { Text = "→", FontSize = 30, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-6, h / 2 - 22, SeriesGap - 6, 0), IsHitTestVisible = false };
                    arrow.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
                    line.Children.Add(arrow);
                }
            }
            column.Children.Add(line);
            // the heading never makes a one-card column wider than its card (long labels trim)
            label.MaxWidth = Math.Max(w, r.Parts.Count * (w + SeriesGap) - SeriesGap);
            label.HorizontalAlignment = HorizontalAlignment.Left; // over the first card (a narrower MaxWidth would centre it)
            _seriesRows.Children.Add(column);
        }
        Dispatcher.BeginInvoke(() => { if (SeriesOpen && !TvSheetOpen) FocusSeriesPart(keep); }, DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(UpdateSeriesOverflow, DispatcherPriority.ContextIdle); // v1.52
    }

    private ScrollViewer? _seriesScroll;

    /// <summary>
    /// v1.39 scroll for a focused part on the column strip: the whole card (focus ring, its glow and caption) in view with the
    /// least movement, sideways and — only when the UI size leaves too little height — vertically, never past the column's
    /// heading. While everything up to that card fits, the strip stays at its start, so the first sections stay whole.
    /// </summary>
    private void RevealSeriesPart(Button b, FrameworkElement label, FrameworkElement item)
    {
        if (_seriesScroll is not { } sv || _seriesRows is null) return;
        void Place()
        {
            if (!b.IsVisible || sv.ViewportHeight <= 0 || sv.ViewportWidth <= 0) return;
            const double ring = 14; // focus ring + its glow outside the card
            var m = _seriesRows.Margin;
            // horizontal: the card itself (its caption may use part of the gap, so the ring margin covers it)
            double left = b.TranslatePoint(new Point(0, 0), _seriesRows).X + m.Left - ring;
            double right = b.TranslatePoint(new Point(b.ActualWidth, 0), _seriesRows).X + m.Left + ring;
            double vw = sv.ViewportWidth, ax = sv.HorizontalOffset, tx = ax;
            // v1.52 a peek of the next card (when there is one), so a long strip always shows that it goes on
            double peek = ReferenceEquals(SeriesButtons().LastOrDefault(), b) ? 0 : Math.Min(SeriesW * 0.35, Math.Max(0, vw - (right - left)) / 2);
            if (right + peek <= vw) tx = 0;
            else if (right + peek > ax + vw) tx = right + peek - vw;
            if (left < tx) tx = Math.Max(0, left);
            if (Math.Abs(tx - ax) > 0.5) sv.ScrollToHorizontalOffset(tx);
            // vertical: the column heading down to the caption
            double top = label.TranslatePoint(new Point(0, 0), _seriesRows).Y + m.Top - ring;
            double bottom = item.TranslatePoint(new Point(0, item.ActualHeight), _seriesRows).Y + m.Top + ring;
            double vh = sv.ViewportHeight, ay = sv.VerticalOffset, ty = ay;
            if (bottom <= vh) ty = 0;
            else if (bottom > ay + vh) ty = bottom - vh;
            if (top < ty) ty = Math.Max(0, top);
            if (Math.Abs(ty - ay) > 0.5) sv.ScrollToVerticalOffset(ty);
            if (DebugHooks) Log.Info($"Series: scroll x {ax:0} → {tx:0} (view {vw:0}, card {left:0}–{right:0}, extent {sv.ExtentWidth:0}); y {ay:0} → {ty:0} (view {vh:0}, part {top:0}–{bottom:0}, extent {sv.ExtentHeight:0})");
        }
        if (b.IsLoaded && b.ActualHeight > 0) Place(); else Dispatcher.BeginInvoke(Place, DispatcherPriority.Loaded);
    }

    private static void SetSeriesBadge(Button b, string? text)
    {
        if (b.Content is not Grid face) return;
        foreach (var bd in face.Children.OfType<Border>())
            if (bd.Tag is "badge") { bd.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible; if (bd.Child is TextBlock t) t.Text = text ?? ""; }
    }

    /// <summary>v1.39 every part's card in reading order: column by column, left to right within a column.</summary>
    private IEnumerable<Button> SeriesButtons() =>
        _seriesRows?.Children.OfType<StackPanel>().Where(c => c.Tag is "seriescol")
            .SelectMany(c => c.Children.OfType<StackPanel>().Where(s => s.Tag is "seriesrow"))
            .SelectMany(s => s.Children.OfType<StackPanel>()).Select(i => i.Children[0]).OfType<Button>() ?? [];

    private void FocusSeriesPart(string? id)
    {
        var all = SeriesButtons().ToList();
        var b = all.FirstOrDefault(x => (x.DataContext as Views.DiscoverRow)?.Result.Vn.Id == id) ?? all.FirstOrDefault();
        if (b is not null) PadNavigator.SetFocus(b);
        QueueTvHints();
    }

    /// <summary>The backdrop follows the focused cover (a blurred wash, cross-faded); none with OLED Black unless Cinematic Lighting is on.</summary>
    private void SeriesGlow(ImageSource? cover)
    {
        if (_seriesGlowA is null || _seriesGlowB is null) return;
        bool on = SeriesGlowAllowed;
        var soft = on && cover is not null ? TinyCover.Of(cover) : null;
        var front = _seriesGlowFrontA ? _seriesGlowA : _seriesGlowB;
        var backImg = _seriesGlowFrontA ? _seriesGlowB : _seriesGlowA;
        if (ReferenceEquals(front.Source, soft)) return;
        backImg.Source = soft;
        _seriesGlowFrontA = !_seriesGlowFrontA;
        double to = soft is null ? 0 : SeriesGlowOpacity;
        int ms = Animate ? (int)Ms(260).TotalMilliseconds : 0;
        if (ms == 0) { front.BeginAnimation(OpacityProperty, null); backImg.BeginAnimation(OpacityProperty, null); front.Opacity = 0; backImg.Opacity = to; return; }
        backImg.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
        front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
    }

    // ---------- The library's Details ----------

    /// <summary>The Series button among the library Details' secondary actions, for an edition linked to VNDB.</summary>
    private void UpdateTvDetailsSeries(EntryViewModel? vm)
    {
        foreach (var old in TvDetailsActions.Children.OfType<Button>().Concat(TvDetailsInfo.Children.OfType<Button>()).Where(b => b.Tag is "ddseries").ToList())
        {
            if (old.IsKeyboardFocusWithin) PadNavigator.SetFocus(TvDetailsPlay);
            ((Panel)old.Parent).Children.Remove(old);
        }
        if (vm is null) return;
        if (WantToRead.NormalizeId(vm.Model.VndbId) is not { } id)
        {
            if (AutoLinkCandidate(vm)) _ = AutoLinkVndbAsync(vm, "its Details opened"); // v1.64 a Steam edition: VNDB's Steam links name its work
            return;
        }
        // v1.64 the work's relations or, for a work split into Steam releases (ef), its Steam parts
        bool workKnown = SeriesKnown().TryGetValue(id, out var n) && n.Loaded;
        if (!workKnown) _ = PrefetchSeriesWork(id, vm);
        if (vm.Model.SteamAppId is int && !_steamParts.ContainsKey(id) && !_steamPartsAsked.Contains(id))
            _ = SteamPartsAsync(id).ContinueWith(_ => { if (TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, vm)) UpdateTvDetailsSeries(vm); }, TaskScheduler.FromCurrentSynchronizationContext());
        if (!(workKnown && SeriesBuilder.Build(id, SeriesKnown()).Any) && !HasSteamParts(id)) return;
        _seriesFromApp = vm.Model.SteamAppId; _seriesUnderVm = vm; // v1.64 its own Steam part is the current one
        var b = SeriesButton(id, vm.Title, "library Details", fromApp: vm.Model.SteamAppId, under: vm);
        // v1.38.2 back where v1.38.0 had it: beside Play and Read more below the synopsis (the main action row is shown in every
        // Details layout), the same size as Read more; it moves with the other actions. (v1.38.1 had it in the info row.)
        b.Height = 72; b.Padding = new Thickness(26, 0, 26, 0); b.Margin = new Thickness(0, 0, 22, 14);
        foreach (var t in ((StackPanel)b.Content).Children.OfType<TextBlock>()) t.FontSize = t.FontSize >= 21 ? 27 : 24;
        TvDetailsActions.Children.Add(b);
        V5LibActions(); // v1.75
    }

    /// <summary>One small request for the work's relations, so its Details can offer the shelf; silent when VNDB can't be reached.</summary>
    private async Task PrefetchSeriesWork(string id, EntryViewModel vm)
    {
        try
        {
            if (DebugEnv("VNLIBRARY_DEBUG_SERIES_FAIL") == "1") return;
            var got = await S.Vndb.GetVnsAsync([id]);
            foreach (var v in got) RememberSeriesWork(v);
            Log.Info($"Series: relations of {id} fetched for its Details: {(got.Count == 0 ? "not on VNDB" : string.Join(", ", got[0].Relations.Select(r => $"{r.Id}:{r.Relation}")) is { Length: > 0 } rel ? rel : "none")}");
            if (got.Count == 0) return;
            SaveSeriesKnown();
            if (TvDetailsOpen && ReferenceEquals(TvDetails.DataContext, vm)) UpdateTvDetailsSeries(vm);
        }
        catch (Exception ex) { Log.Info($"Series: relations of {id} not fetched ({ex.GetBaseException().Message}); no Series button for now"); }
    }

    /// <summary>A saved title's Details (shown from what is saved, without asking VNDB): the Series button from the saved
    /// series data, or after one small request for the work's relations.</summary>
    private void ShowDdSeriesLink(string vnId, string title, int version)
    {
        _seriesFromApp = null; _seriesUnderVm = null; // v1.64 a VNDB Details page: no Steam edition is current
        if (WantToRead.NormalizeId(vnId) is not { } id) return;
        void Add()
        {
            if (version != _ddVersion || !TvDdOpen || !SeriesBuilder.Build(id, SeriesKnown()).Any) { PerfMarks.Mark("series:none"); return; }
            PerfMarks.Mark("series:build");
            if (TvDdLinks.Children.OfType<Button>().Any(b => b.Tag is "ddseries")) return;
            TvDdLinks.Children.Insert(0, SeriesButton(id, title, "Details"));
            PerfMarks.Mark("series:button");
            if (!_ddReadMore) TvDdLinks.Visibility = Visibility.Visible;
            V5SyncDdSeries(); // v1.75
            QueueTvHints();
        }
        if (SeriesKnown().TryGetValue(id, out var n) && n.Loaded) { PerfMarks.Mark("series:known"); Add(); return; }
        PerfMarks.Mark("series:unknown");
        if (DebugEnv("VNLIBRARY_DEBUG_SERIES_FAIL") == "1") return;
        _ = Task.Run(() => S.Vndb.GetVnsAsync([id])).ContinueWith(t => // v1.44 the request is prepared off the UI thread (14 ms on a first open)
        {
            if (!t.IsCompletedSuccessfully) { Log.Info($"Series: relations of {id} not fetched ({t.Exception?.GetBaseException().Message}); no Series button for now"); return; }
            foreach (var v in t.Result) RememberSeriesWork(v);
            if (t.Result.Count > 0) { SaveSeriesKnown(); Add(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---------- A part's choices ----------

    private void OpenSeriesPartSheet(SeriesPart p, Button anchor)
    {
        if (SteamPartApp(p.Id) is int sapp) { OpenSteamSeriesPart(p, sapp); return; } // v1.64 its own Details, or its Steam preview
        var owned = LibraryEditionsOf(p.Id);
        int fullOwned = owned.Count(e => !e.Model.IsDemo); // v1.39 demos are playable but don't make the part owned
        bool saved = Wishlist.Contains(p.Id);
        var rows = new List<SheetRow>
        {
            new(null, false, p.Current ? "Back to its Details" : "Details", false, $"Series: Details of {p.Title}", () => OpenSeriesPartDetails(p)) { Glyph = MenuGlyphs.Details, Primary = owned.Count == 0, Key = "details" },
        };
        foreach (var e in owned.OrderBy(x => x.Model.IsDemo ? 0 : 1)) // inserted at the top: full editions end up first
            rows.Insert(0, new(null, false, (e.Model.IsDemo ? "Play demo" : "Play") + (owned.Count > 1 ? $"  ·  {e.Edition}" : ""), false, $"Series: Play {e.Title} ({e.Edition})", () => { CloseSeries("play", refocus: false); Launch(e, "Series shelf"); }) { Glyph = MenuGlyphs.Play, Primary = true, Key = "play" });
        if (saved)
            rows.Add(new(null, false, "Remove from Want to read", false, $"Series: Remove {p.Title} from Want to read", () => SeriesToggleSaved(p, false)) { Glyph = MenuGlyphs.Remove, Key = "save" });
        else
            rows.Add(new(null, false, "Save to Want to read", false, $"Series: Save {p.Title} to Want to read", () => SeriesToggleSaved(p, true)) { Glyph = MenuGlyphs.Save, Key = "save" });
        if (fullOwned == 0)
            rows.Add(new(null, false, "Link a local copy…", false, $"Series: Link a local copy of {p.Title}", () => SeriesLinkLocal(p)) { Glyph = MenuGlyphs.LinkLocal, Key = "link", Note = "Choose its executable" });
        string state = string.Join(" · ", new[] { p.Current ? "Current part" : null, fullOwned > 0 ? "In your library" : owned.Count > 0 ? "Demo in library" : null, saved ? "In Want to read" : null, fullOwned == 0 && !saved ? "Not in your library" : null }.Where(x => x is not null));
        OpenTvSheet(p.Title, state, rows, anchor, "series part");
    }

    private WantToReadItem SeriesItem(SeriesPart p)
    {
        var node = SeriesKnown().GetValueOrDefault(p.Id);
        return WantToRead.FromDiscover(new DiscoverVn(p.Id, p.Title) { Released = p.Released, ImageUrl = node is not null && !(node.ImageSensitive && ArtFilter.HideNsfw) ? node.ImageUrl : null }, $"Part of the {_seriesWork} series");
    }

    private void SeriesToggleSaved(SeriesPart p, bool save)
    {
        if (save && !Wishlist.Contains(p.Id)) { Wishlist.Save(SeriesItem(p)); _vm.SetStatus($"“{p.Title}” saved to Want to read."); Log.Info($"Series: {p.Id} '{p.Title}' saved to Want to read"); }
        else if (!save && Wishlist.Contains(p.Id)) { Wishlist.Remove(p.Id, "Series shelf"); _vm.SetStatus($"“{p.Title}” removed from Want to read."); Log.Info($"Series: {p.Id} removed from Want to read"); }
        RefreshSeriesAfterChange(p.Id);
    }

    private void SeriesLinkLocal(SeriesPart p)
    {
        if (OwnsFullEdition(p.Id)) { _vm.SetStatus($"“{p.Title}” is already in your library."); return; }
        var id = AddLocalEdition(SeriesItem(p), this);
        if (id is Guid g && Wishlist.Contains(p.Id)) Wishlist.Link(p.Id, g);
        _vm.SetStatus(id is null ? "No edition was added." : $"Added a local edition of “{p.Title}”.");
        Log.Info($"Series: link a local copy of {p.Id}: {(id is null ? "cancelled" : $"edition {id} added")}");
        RefreshSeriesAfterChange(p.Id);
    }

    private void RefreshSeriesAfterChange(string focusId)
    {
        _seriesCards.Remove(focusId);
        _seriesCoverAsked.Remove(focusId);
        _seriesFocusId = focusId;
        if (WantPageShown || _tvPage == LibraryPage.WantToRead) ReloadWant(_wantSelectedId, keepScroll: true);
        if (SeriesOpen) BuildSeries(SeriesBuilder.Build(_seriesId, SeriesKnown()), "from VNDB");
    }

    /// <summary>A part's Details: the same Details screen as a linked work. B there comes back to the shelf, on that part.</summary>
    private void OpenSeriesPartDetails(SeriesPart p)
    {
        if (p.Current && string.Equals(p.Id, _seriesId, StringComparison.OrdinalIgnoreCase)) { CloseSeries("current part's Details"); return; }
        var row = SeriesCard(p);
        _seriesReturnId = p.Id;
        _seriesReturnOffset = _seriesScroll?.HorizontalOffset; // v1.52 the strip comes back exactly where it was
        _seriesRoot!.Visibility = Visibility.Collapsed; // kept as it is: B returns here
        Log.Info($"Series: Details of {p.Id} '{p.Title}' ({(TvDdOpen ? "from Details" : "from the library's Details")})");
        var node = SeriesKnown().GetValueOrDefault(p.Id); // v1.38.2 the cover URL too, so Save in this Details stores it (as the sheet's Save does)
        var open = new Views.DiscoverRow { Result = new DiscoverResult(new DiscoverVn(p.Id, p.Title) { Released = p.Released, ImageUrl = node is not null && !(node.ImageSensitive && ArtFilter.HideNsfw) ? node.ImageUrl : null }, 0, $"Part of the {_seriesWork} series", LibraryEditionsOf(p.Id).Count > 0), IsSaved = Wishlist.Contains(p.Id), Cover = row.Cover };
        // v1.83 the part's cover in its Details: the card's (library edition, saved poster or VNDB), also when it arrives after Details opened
        if (open.Cover is null)
        {
            void Copy(object? s, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName != nameof(Views.DiscoverRow.Cover) || row.Cover is null) return;
                row.PropertyChanged -= Copy;
                if (!TvDdOpen || !ReferenceEquals(DdRow, open)) { Log.Info($"Series: cover of {p.Id} arrived after its Details closed (not applied)"); return; }
                open.Cover = row.Cover; ShowDdSingleArt(open);
                Log.Info($"Series: cover of {p.Id} applied to its Details (it arrived late)");
            }
            row.PropertyChanged += Copy;
            if (node?.ImageUrl is { } curl && !(node.ImageSensitive && ArtFilter.HideNsfw) && _seriesCoverAsked.Add(p.Id)) LoadSeriesCover(row, p.Id, curl);
        }
        if (TvDdOpen && DdRow is { } cur)
        {
            _ddTrail.Push((_ddList, _ddIndex, _ddOrder, _ddWant, cur.Title, p.Id, "Series part"));
            _ddList = [open]; _ddIndex = 0; _ddOrder = [0]; _ddWant = false;
            BuildDdRail();
            ShowDd();
        }
        else
        {
            _ddStandalone = true;
            _ddReturn = null; // v1.61 a friend's profile is not where this one returns
            _ddTrail.Clear();
            _ddList = [open]; _ddIndex = 0; _ddOrder = [0]; _ddWant = false;
            OpenDdPage();
        }
        Dispatcher.BeginInvoke(FocusDdActions, DispatcherPriority.Loaded);
    }

    /// <summary>B from a part's Details that the shelf opened: the shelf again, as it was, on that part. True when it did.</summary>
    private bool ReturnToSeries(string how)
    {
        if (_seriesReturnId is not { } id || _seriesRoot is null) return false;
        _seriesReturnId = null;
        _seriesFocusId = id;
        _seriesRoot.Visibility = Visibility.Visible;
        BuildSeries(SeriesBuilder.Build(_seriesId, SeriesKnown()), "from VNDB"); // states may have changed in Details (saved, linked)
        if (_seriesReturnOffset is double back)
            Dispatcher.BeginInvoke(() => { _seriesScroll?.ScrollToHorizontalOffset(back); UpdateSeriesOverflow(); if (DebugHooks) Log.Info($"Series: scroll restored to {back:0}"); }, DispatcherPriority.ContextIdle);
        _seriesReturnOffset = null;
        Log.Info($"Series: back on the shelf at {id} ({how})");
        QueueTvHints();
        return true;
    }

    // ---------- Input ----------

    private void HandleSeriesPad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as Button;
        // v1.39 one strip of columns: Left / Right walk every card in order and cross from one section into the next
        var all = SeriesButtons().ToList();
        int c = f is null ? -1 : all.IndexOf(f);
        if (c < 0)
        {
            if (cmd == NavCommand.Back) CloseSeries("B"); else FocusSeriesPart(_seriesFocusId);
            return;
        }
        switch (cmd)
        {
            case NavCommand.Left: if (c > 0) PadNavigator.SetFocus(all[c - 1]); break;
            case NavCommand.Right: if (c < all.Count - 1) PadNavigator.SetFocus(all[c + 1]); break;
            case NavCommand.Up or NavCommand.Down: break; // a single strip: nothing above or below
            case NavCommand.Accept or NavCommand.Menu: PadNavigator.Activate(f!); break;
            case NavCommand.Details: if (f!.DataContext is Views.DiscoverRow row && SeriesPartOf(row.Result.Vn.Id) is { } part) OpenSeriesPartDetails(part); break;
            case NavCommand.Back: CloseSeries("B"); break;
        }
        QueueTvHints();
    }

    private SeriesPart? SeriesPartOf(string id) =>
        SeriesBuilder.Build(_seriesId, SeriesKnown()).Rows.SelectMany(r => r.Parts).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private bool SeriesKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        NavCommand? cmd = key switch
        {
            Key.Left => NavCommand.Left, Key.Right => NavCommand.Right, Key.Up => NavCommand.Up, Key.Down => NavCommand.Down,
            Key.Enter or Key.Space => NavCommand.Accept, Key.Escape or Key.Back => NavCommand.Back, Key.I => NavCommand.Details, _ => null,
        };
        if (cmd is not { } c) return false;
        HandleSeriesPad(c);
        e.Handled = true;
        return true;
    }

    /// <summary>The Series button of a Details screen (same look as the Previous work / Sequel links).</summary>
    private Button SeriesButton(string vnId, string title, string how, int? fromApp = null, EntryViewModel? under = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Style = (Style)FindResource("Icon"), Text = MenuGlyphs.Series, FontSize = 19, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 12, 0) });
        row.Children.Add(new TextBlock { Text = "Series", FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = "→", FontSize = 20, Margin = new Thickness(12, -2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Style = (Style)FindResource("TvQuietButton"), Tag = "ddseries", Content = row, Height = 52, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 0, 14, DdLinkRowGap) };
        AutomationProperties.SetName(b, "Series");
        AutomationProperties.SetHelpText(b, "Open the series shelf");
        // v1.83 a library edition's own release (its AppID) is captured with the button: another Details page shown meanwhile no longer
        // clears which Steam part is current (the shelf then had no current part)
        b.Click += (_, _) => { if (fromApp is not null || under is not null) { _seriesFromApp = fromApp; _seriesUnderVm = under; } OpenSeries(vnId, title, b, how); };
        return b;
    }
}
