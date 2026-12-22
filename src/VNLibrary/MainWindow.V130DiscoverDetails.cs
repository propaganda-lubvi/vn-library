using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.30 Details for a Discover suggestion (reference: _work\v1.30\refs\discover-details-lantern-beyond.jpeg). Upper part: the
/// title, a short synopsis, actions and its own screenshots over its artwork; lower part: the suggestions rail, where Left /
/// Right switch titles. Up goes to the actions, Right from the actions to the screenshots (Left / Right browse them, A opens
/// the shared viewer). B from a child view returns to its opener; B from Details returns to the same title in the normal rail.
/// Every load is tagged with the title it was for, so a late answer never shows another title's synopsis, art or screenshots.
/// </summary>
public partial class MainWindow
{
    // v1.34 the title rail uses the browse screen's compact cards (one look, one size)
    private double DdW => DItemW;
    private double DdH => DItemH;
    private const double DdGap = DGap;
    private double DdPitch => DdW + DdGap;
    private bool TvDdOpen => TvDdPage.Visibility == Visibility.Visible;
    private List<int> _ddOrder = [];
    private int _ddIndex, _ddVersion;
    private readonly Dictionary<string, Task<VndbVn?>> _ddVn = new(StringComparer.OrdinalIgnoreCase);
    private List<VndbImage> _ddShots = [];
    private bool _ddReadMore;
    /// <summary>v1.31 the whole synopsis, and whether the preview had to be cut (Read more then shows it all).</summary>
    private string _ddSynFull = "";
    private bool _ddSynCut;
    /// <summary>v1.31 the titles Details steps through: Discover's results (in rail order) or the Want to read shelf.</summary>
    private List<Views.DiscoverRow> _ddList = [];
    /// <summary>v1.31 Details for saved titles (Want to read): cached data first, Manage saved title, back to the shelf.</summary>
    private bool _ddWant;
    private DateTime _ddOpenedUtc;
    private Views.DiscoverRow? DdRow => _ddIndex >= 0 && _ddIndex < _ddList.Count ? _ddList[_ddIndex] : null;

    private void OpenTvDiscoverDetails(Views.DiscoverRow r, string how)
    {
        if (TvDdOpen || _dPool.Count == 0) return;
        int pool = _dPool.IndexOf(r);
        if (pool < 0) return;
        _ddOrder = _dOrder.Count == _dPool.Count ? _dOrder.ToList() : Enumerable.Range(0, _dPool.Count).ToList();
        _ddIndex = Math.Max(0, _ddOrder.IndexOf(pool));
        _ddList = _ddOrder.Select(i => _dPool[i]).ToList();
        _ddWant = false;
        OpenDdPage();
        Log.Info($"TV Discover: Details for {r.Result.Vn.Id} '{r.Title}' ({how}); {_ddOrder.Count} suggestion(s)");
    }

    /// <summary>v1.31 Want to read: the same Details screen for a saved title, stepping through the shelf.</summary>
    private void OpenWantDetails(WantCard? c, string how)
    {
        if (TvDdOpen || c is null || _wantCards.Count == 0) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        PerfMarks.Start();
        _ddList = _wantCards.Select(w => WantDdRow(w.Item, w.DdCover)).ToList(); // v1.37 posters decoded once per card
        long rows = sw.ElapsedMilliseconds;
        PerfMarks.Mark("rows");
        _ddIndex = Math.Max(0, _wantCards.IndexOf(c));
        _ddWant = true;
        OpenDdPage();
        Log.Info($"TV Want to read: Details for {c.VnId} '{c.Title}' ({how}); {_ddList.Count} saved; UI work {sw.ElapsedMilliseconds} ms (rows {rows} ms); sections: {PerfMarks.Stop()}");
        MeasureOpen($"Want to read Details ({_ddList.Count} saved, {(DdSingle ? "Single title" : "title rail")})", sw); // v1.38
    }

    /// <summary>A saved title as a Details row (its poster — the user's own when set — and what was saved; nothing fetched).</summary>
    private Views.DiscoverRow WantDdRow(WantToReadItem i, ImageSource? cover = null)
    {
        var vn = new Core.Vndb.DiscoverVn(i.VnId, i.Title) { AltTitle = i.AltTitle, Released = i.Released, Languages = i.Languages, ImageUrl = i.ImageUrl, Rating = i.Rating, VoteCount = i.VoteCount, LengthCategory = i.LengthCategory, LengthMinutes = i.LengthMinutes };
        return new Views.DiscoverRow { Result = new Core.Vndb.DiscoverResult(vn, 0, i.Reason ?? "", WantLinks(i).Matches.Count > 0), Cover = cover ?? Wishlist.Cover(i, 460), IsSaved = true };
    }

    private void OpenDdPage()
    {
        BuildDdRail();
        PerfMarks.Mark("rail");
        if (!_ddHooked)
        {
            _ddHooked = true;
            TvDdPage.SizeChanged += (_, _) => { if (TvDdOpen) { FitDdSynopsis(); PlaceDdRail(); } };
            // v1.65 the synopsis room changes after the first fit (the title wraps, the links row or a late action appears): fit again at a
            // whole line, and offer Read more when the text is now cut (or drop it when everything fits)
            TvDdSynHost.SizeChanged += (_, e) =>
            {
                if (!TvDdOpen || _ddReadMore || _ddSynFull.Length == 0 || !e.HeightChanged || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 1) return;
                bool wasCut = _ddSynCut;
                FitDdSynopsis();
                if (wasCut != _ddSynCut && DdRow is { } row) BuildDdActions(row, _ddSynFull);
            };
            TvDdPreviewHost.SizeChanged += (_, _) => SizeDdGallery();
            TvDdShotsCol.SizeChanged += (_, _) => SizeDdGallery();
        }
        TvDdPage.Visibility = Visibility.Visible;
        _ddOpenedUtc = DateTime.UtcNow; // v1.43
        PerfMarks.Mark("visible");
        ShowDd();
        PerfMarks.Mark("show");
        Cue(UiCue.Confirm, "Discover details opened");
        PerfMarks.Mark("cue");
        if (Animate) PanelEntrance(TvDdCard, 170, 12);
        PerfMarks.Mark("entrance");
        Dispatcher.BeginInvoke(() => { FocusDdRail(); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    /// <summary>B: back on the same title in the normal rail (brought into view if it was off screen); filters and results kept.</summary>
    private void CloseTvDiscoverDetails(string how)
    {
        if (!TvDdOpen) return;
        _ddVersion++;
        if (_ddTrail.Count > 0) { var root = _ddTrail.Last(); _ddTrail.Clear(); _ddList = root.List; _ddIndex = root.Index; _ddOrder = root.Order; _ddWant = root.Want; } // v1.32
        ResetDdSynopsisView();
        var shown = DdRow;
        TvDdPage.Visibility = Visibility.Collapsed;
        TvDdRail.Children.Clear(); TvDdShots.Children.Clear(); TvDdPreview.Source = null; _ddGalVer++;
        _ddArtVer++; TvDdSingleImg.Source = TvDdSingleSoft.Source = null; _ddArtPosterOnly = false; // v1.48 every view has a backdrop now
        Cue(UiCue.Back, "Discover details closed");
        if (_ddFromVs) { CloseVsDetails(shown, how); return; } // v1.40 Details opened from Search VNDB: back on that result
        if (_ddStandalone)
        {
            // v1.38 Details of a series part opened over the library's Details: back to the Series shelf on that part
            _ddStandalone = false;
            _ddArtVer++; TvDdSingleImg.Source = TvDdSingleSoft.Source = null;
            if (_ddReturn is { } ret) { _ddReturn = null; ret(); return; } // v1.61 opened from a friend's profile: back there
            if (!ReturnToSeries(how)) Dispatcher.BeginInvoke(EnsureTvFocus, DispatcherPriority.Loaded);
            return;
        }
        if (_ddWant)
        {
            // v1.31 back on the shelf, on the title that was shown (v1.35: removed meanwhile → the one now in its place, else the last)
            var card = _wantCards.FirstOrDefault(c => c.VnId == shown?.Result.Vn.Id)
                ?? (_wantCards.Count > 0 ? _wantCards[Math.Clamp(_ddIndex, 0, _wantCards.Count - 1)] : null) ?? _want;
            _ddArtVer++; TvDdSingleImg.Source = TvDdSingleSoft.Source = null;
            Dispatcher.BeginInvoke(() => { FocusWantCard(card); QueueTvHints(); }, DispatcherPriority.Loaded);
            Log.Info($"TV Want to read: Details closed ({how}) → '{card?.Title}' on the shelf");
            return;
        }
        if (ApplyDiscoverHidden(shown, "Details closed")) return; // v1.32 a title saved in Details left the rail: a nearby one has focus
        int pool = shown is null ? -1 : _dPool.IndexOf(shown);
        if (pool < 0) pool = _ddOrder.ElementAtOrDefault(_ddIndex);
        int v = TvDiscoverVisible;
        int seq = -1;
        for (int k = _dStart; k < Math.Min(_dSeq.Count, _dStart + v); k++) if (_dSeq[k] == pool) { seq = k; break; }
        if (seq < 0)
        {
            // Not in view: the rail moves so that title is first (no new posters are built for it if it's already in the strip).
            seq = _dSeq.FindIndex(_dStart, x => x == pool);
            if (seq < 0) { _dSeq.Add(pool); TvDiscoverStrip.Children.Add(BuildTvDiscoverPoster(_dPool[pool])); RefreshTvDiscoverBadges(); seq = _dSeq.Count - 1; }
            if (_dSeq.Count < seq + v) AppendTvDiscover(seq + v - _dSeq.Count);
            _dStart = seq;
            GlideTvDiscover();
        }
        _dFocus = seq;
        UpdateTvDiscoverFocusable();
        // v1.34 back on that title in the browse rail, its preview on the screenshot Details showed last
        Dispatcher.BeginInvoke(() => { FocusTvDiscoverPoster(_dFocus); SyncDiscoverPreviewFrame("back from Details"); QueueTvHints(); }, DispatcherPriority.Loaded);
        Log.Info($"TV Discover: Details closed ({how}) → '{_dPool[pool].Title}' in the rail (poster {seq - _dStart + 1} of the view)");
    }

    // ---------- The lower rail ----------

    /// <summary>v1.44 the rail's cards wait until the rail is shown: Single title (the user's Want to read layout) never shows it, and
    /// building 25 poster cards there was most of the time a Details open took (254 ms on the first open, 58 ms on later ones).</summary>
    private bool _ddRailStale;

    private void BuildDdRail()
    {
        TvDdRail.Children.Clear();
        _ddRailStale = _ddWant && _ddTrail.Count == 0 && WantSingleLayout; // DdSingle once the page is open
        if (_ddRailStale) return;
        BuildDdRailCards();
    }

    /// <summary>v1.44 the rail is about to be shown or asked for (layout changed, Menu on a card): its cards, built now if they waited.</summary>
    private void EnsureDdRail()
    {
        if (!_ddRailStale) return;
        _ddRailStale = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        BuildDdRailCards();
        Log.Info($"TV Details: rail cards built when first shown ({_ddList.Count} in {sw.ElapsedMilliseconds} ms)");
    }

    private void BuildDdRailCards()
    {
        for (int i = 0; i < _ddList.Count; i++)
        {
            var r = _ddList[i];
            int idx = i;
            var item = BuildRailCard(r, "ddrail", DdW, DdH, DdGap);
            var b = (Button)((Panel)item).Children[0];
            AutomationProperties.SetName(b, $"{(_ddWant ? "Saved title" : "Suggestion")}: {r.Title}");
            b.Click += (_, _) => { if (idx != _ddIndex) { _ddIndex = idx; ShowDd(); FocusDdRail(); } else FocusDdActions(); };
            TvDdRail.Children.Add(item); // v1.35 its poster (no screenshot is loaded for the rail)
        }
        if (!_ddWant) SetRailBadges(TvDdRail); // v1.35 Saved (every Want to read title is saved: no badge there)
    }

    private Button? DdRailButton(int i)
    {
        EnsureDdRail(); // v1.44
        return (TvDdRail.Children.Cast<UIElement>().ElementAtOrDefault(i) as StackPanel)?.Children[0] as Button;
    }

    private void FocusDdRail()
    {
        if (DdBar) { FocusDdActions(); return; } // v1.69 also muted TEST's suggestion bar; v1.35 Single title has no rail: its first action is home
        if (DdRailButton(_ddIndex) is { } b) PadNavigator.SetFocus(b);
        QueueTvHints();
    }

    /// <summary>
    /// v1.34 the current title second from the left while there are titles before it; the rail never scrolls past its last card (the
    /// last one rests at the right edge), so both ends are clear and nothing wraps around.
    /// </summary>
    private void PlaceDdRail()
    {
        MarkRailCards(TvDdRail, _ddIndex);
        int n = TvDdRail.Children.Count;
        double room = TvDdRailClip.ActualWidth - 28;
        int visible = Math.Max(1, (int)Math.Floor((room + DdGap) / DdPitch));
        int start = Math.Clamp(_ddIndex - 1, 0, Math.Max(0, n - visible));
        double to = -start * DdPitch;
        int ms = Motion.StripGlide(TvMotion);
        if (ms == 0 || !TvDdRail.IsVisible) { TvDdRail.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(TvDdRail, to); return; }
        TvDdRail.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = MotionEase });
    }

    // ---------- The upper part: one title ----------

    private void ShowDd()
    {
        if (DdRow is not { } r) return;
        int version = ++_ddVersion;
        _ddKeepPending = null; // v1.65 another title: no refocus left over from the previous one's actions
        string id = r.Result.Vn.Id;
        ResetDdSynopsisView(); // v1.32 every title starts in its normal state: gallery, labels, scroll, focus hints and actions agree
        if (_mtDdTags is { } tg83) tg83.MinHeight = 0; // v1.83 no room kept from the previous title's wait
        TvDdInfo.BeginAnimation(OpacityProperty, null); TvDdInfo.Opacity = 1;
        PerfMarks.Mark("show:reset");
        ApplyDdLayout();       // v1.35 With title rail / Single title
        MtFillDdMeta(r);       // v1.69 muted TEST: facts and tags from what is known now
        PerfMarks.Mark("show:layout");
        UpdateDdSingleBar();
        PerfMarks.Mark("show:bar");
        ShowDdSingleArt(r);
        PerfMarks.Mark("show:art");
        ClearDdLinks();
        _ddSynFull = ""; _ddSynCut = false; _ddFailed = false;
        TvDdSynScroll.ScrollToTop();
        // v1.34 the rail's own position ("7 / 12"), at the right of its heading; a linked work says what it is instead
        TvDdCount.Text = _ddTrail.Count > 0 ? $"{DdTrailLabel} of {_ddTrail.Peek().Title}" : $"{_ddIndex + 1} / {_ddList.Count}";
        AutomationProperties.SetName(TvDdCount, _ddTrail.Count > 0 ? TvDdCount.Text : $"{(_ddWant ? "Saved title" : "Suggestion")} {_ddIndex + 1} of {_ddList.Count}");
        TvDdCrumb.Text = (_ddWant ? "WANT TO READ  /  DETAILS" : _seriesReturnId is not null && _ddTrail.Count == 0 ? "SERIES  /  DETAILS" : "DISCOVER  /  DETAILS") /* v1.58 the route that opened it */ + (_ddTrail.Count > 0 ? $"  /  {DdTrailLabel.ToUpperInvariant()}" : "");
        TvDdRailHead.Text = _ddTrail.Count > 0 ? DdTrailLabel : _ddWant ? "Want to read" : _seriesReturnId is not null ? "Series part" : _ddStandalone ? "Title" : "Suggestions"; // v1.58 a part opened from Series is not a suggestion
        TvDdTitle.Text = r.Title;
        TvDdTags.Text = r.Reason;
        TvDdSynopsis.Text = "Getting the synopsis from VNDB…";
        TvDdSynScroll.MaxHeight = 160;
        _ddShots = [];
        PerfMarks.Mark("show:text");
        ShowDdShotsLoading(id, version);
        PerfMarks.Mark("show:shotsloading");
        BuildDdActions(r, null);
        PerfMarks.Mark("show:actions");
        PlaceDdRail();
        PerfMarks.Mark("show:placerail");
        if (DdSteamApp is int sapp) { V7ClearPendingSynopsis(); ShowDdSteam(r, sapp, version); QueueTvHints(); return; } // v1.64 a Steam game previewed (no VNDB id)
        if (_ddWant && Wishlist.Get(id) is { DetailsUtc: not null } saved) { V7ClearPendingSynopsis(); ShowDdSaved(r, saved, version); QueueTvHints(); return; } // v1.31 offline first
        if (!_ddVn.TryGetValue(id, out var task) || task.IsFaulted) _ddVn[id] = task = FetchDdVn(id);
        V7QueuePendingSynopsis(version); // v1.77: while the work loads the synopsis holds the column's room (the action row stays in place)
        if (task.IsCompleted)
        {
            // v1.77 a work already in memory (B from a linked work / revisiting): the loaded state in the same dispatcher turn, no loading frame
            V7ApplyDdWork(r, id, version, task);
            QueueTvHints();
            return;
        }
        task.ContinueWith(t => V7ApplyDdWork(r, id, version, t), TaskScheduler.FromCurrentSynchronizationContext());
        QueueTvHints();
    }

    /// <summary>The work's answer for ShowDd (v1.77): applied in one pass so nothing flashes in between, and dropped when the title
    /// was left meanwhile.</summary>
    private void V7ApplyDdWork(Views.DiscoverRow r, string id, int version, Task<VndbVn?> task)
    {
        if (version != _ddVersion || !TvDdOpen || !ReferenceEquals(DdRow, r)) return; // another title is shown now: drop this answer
        V7ClearPendingSynopsis();
        var vn = task.IsCompletedSuccessfully ? task.Result : null;
        if (vn is null)
        {
            bool failed = task.IsFaulted;
            TvDdSynopsis.Text = failed ? "VNDB can't be reached right now. The title, its cover and the actions still work." : "No synopsis on VNDB.";
            ShowDdShots(id, [], version, vndbNote: failed ? "Couldn't load screenshots: VNDB can't be reached. Retry is with the actions." : "VNDB has no entry details for this title.");
            if (failed) _ddVn.Remove(id); // the next visit (or Retry) asks again
            _ddFailed = failed;
            BuildDdActions(r, null);
            Log.Info($"TV Discover details: {id} {(failed ? "failed to load" : "has no details")}");
            return;
        }
        _ddFailed = false;
        var tags = vn.Tags.Where(x => x.Spoiler == 0 && x.Category == "cont").OrderByDescending(x => x.Rating).Take(3).Select(x => x.Name).ToList();
        TvDdTags.Text = tags.Count > 0 ? string.Join("  ·  ", tags) : r.Reason;
        string syn = Core.Vndb.VndbText.Clean(vn.Description);
        _ddSynFull = syn.Length > 0 ? syn : "No synopsis on VNDB."; // only what VNDB gives: a short description stays short
        TvDdSynopsis.Text = _ddSynFull;
        // v1.77 the final page in one pass: links, meta, action row (fitted before the frame), then the preview at the row that is really there
        ShowDdLinks(vn); // v1.32 verified Previous work / Sequel only
        MtFillDdMeta(r, vn); // v1.69
        BuildDdActions(r, _ddSynFull);
        if (TvDdInfo.ActualWidth > 1)
        {
            TvDdInfo.UpdateLayout();
            FitDdSynopsis(); // the preview is measured once the title, tags and actions have their real size at this width and UI size
            V6QueueDdFit();  // the read link / preview height changed: the row is fitted again in this turn
            TvDdInfo.UpdateLayout();
            V6QueueDdFit();
            ShowDdShots(vn.Id, vn.Screenshots, version);
        }
        else
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (version != _ddVersion || !TvDdOpen || !ReferenceEquals(DdRow, r)) return;
                FitDdSynopsis(); BuildDdActions(r, _ddSynFull); TvDdInfo.UpdateLayout(); V6QueueDdFit();
            }, DispatcherPriority.Loaded);
            ShowDdShots(vn.Id, vn.Screenshots, version);
        }
        QueueTvHints();
    }

    /// <summary>
    /// v1.31 a saved title from what Want to read keeps (works offline): facts, synopsis, its screenshots (thumbnails from the cache,
    /// fetched as needed), and its background — the user's own, framed, when set.
    /// </summary>
    private void ShowDdSaved(Views.DiscoverRow r, WantToReadItem i, int version)
    {
        ShowDdSeriesLink(i.VnId, i.Title, version); // v1.38
        PerfMarks.Mark("saved:series");
        var facts = new List<string>();
        if (i.Developers.Count > 0) facts.Add(string.Join(", ", i.Developers.Take(2)));
        if (i.LengthCategory is int lc) facts.Add(VndbDiscovery.LengthName(lc));
        if (i.Rating is double rt) facts.Add($"Rated {rt / 10:0.0}");
        TvDdTags.Text = facts.Count > 0 ? string.Join("  ·  ", facts) : r.Reason;
        _ddSynFull = i.Description is { Length: > 0 } d ? d : "VNDB has no synopsis for this work.";
        TvDdSynopsis.Text = _ddSynFull;
        PerfMarks.Mark("saved:text");
        BuildDdActions(r, i.Description);
        PerfMarks.Mark("saved:actions");
        Dispatcher.BeginInvoke(() => { if (version != _ddVersion) return; FitDdSynopsis(); BuildDdActions(r, i.Description); }, DispatcherPriority.Loaded);
        // v1.34 its screenshots in the gallery (saved data; thumbnails and pictures from the cache, fetched as needed); the user's own
        // background art stays managed from Manage saved title › Artwork
        ShowDdShots(i.VnId, i.Screenshots, version);
        PerfMarks.Mark("saved:shots");
        Log.Info($"TV Want to read details: {i.VnId} from the saved data ({i.Screenshots.Count} screenshot(s) known)");
        V83SavedMeta(r, version); // v1.75 tags, rating and links from VNDB's work (the same as Discover); v1.83 applied together, never after the page shows
    }

    /// <summary>v1.31 Manage saved title from Details (the same sheet as the shelf's X); focus comes back to Details.</summary>
    private void OpenDdWantMenu(FrameworkElement anchor)
    {
        if (DdRow is not { } r || _wantCards.FirstOrDefault(c => c.VnId == r.Result.Vn.Id) is not { } card) return;
        if (!ReferenceEquals(_want, card)) ShowWant(card, keepScroll: true);
        OpenWantMenu(anchor, "Details");
    }

    private static async Task<VndbVn?> FetchDdVn(string id)
    {
        // Verification only (debug-window launches): VNLIBRARY_DEBUG_DD_FAIL=1 fails like an unreachable VNDB.
        if (Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_WINDOW") is { Length: > 0 } && Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_DD_FAIL") == "1")
        {
            await Task.Delay(300);
            throw new VndbException(VndbErrorKind.Offline, "VNDB couldn't be reached (simulated for testing)");
        }
        return await App.Services.Vndb.GetVnAsync(id);
    }

    // ---------- v1.34 the gallery: one large screenshot of this title, a compact strip, My screenshots / VNDB ----------

    private enum DdSource { Vndb, Mine }
    private DdSource _ddSrc = DdSource.Vndb;
    private List<PersonalShot> _ddMine = [];
    private readonly Dictionary<DdSource, int> _ddSrcPos = new();
    private int _ddShot = -1, _ddGalVer;
    private string _ddVndbNote = "";
    private bool _ddVndbDone;
    /// <summary>v1.36 how many thumbnails the strip shows (fits the gallery's width and UI size: <see cref="GalleryStrip.Fit"/>).</summary>
    private int _ddThumbs = 3;
    private int _ddStripStart;
    private const double DdThumbGap = 18;
    private int DdShotCount => _ddSrc == DdSource.Mine ? _ddMine.Count : _ddShots.Count;
    private bool DdBothSources => _ddShots.Count > 0 && _ddMine.Count > 0;

    /// <summary>While the title's data loads: an empty frame and a quiet note (the previous title's pictures are gone at once).</summary>
    private void ShowDdShotsLoading(string vnId, int version)
    {
        _ddShots = []; _ddMine = []; _ddShot = -1; _ddGalVer++; _ddVndbDone = false; _ddSrc = DdSource.Vndb;
        _ddSrcPos.Clear();
        TvDdShots.Children.Clear();
        TvDdPreview.Source = null;
        TvDdPreviewFrame.Visibility = Visibility.Visible; // v1.36 the empty viewport keeps its place while the title loads
        TvDdShotsClip.Visibility = Visibility.Hidden;
        UpdateDdStripChevrons(0, 0);
        TvDdShotsNote.Text = "Loading screenshots…";
        TvDdShotCount.Text = "";
        BuildDdSrcTabs();
        LoadDdMine(vnId, version);
        V81DdBgFor(vnId, version, loading: true); // v1.81 the previous title's background goes
    }

    /// <summary>My screenshots of this work: every library edition linked to it (VN Library captures and Steam's own), newest first.</summary>
    private void LoadDdMine(string vnId, int version)
    {
        var eds = LibraryEditionsOf(vnId).Select(e => (Dir: S.Paths.ScreenshotsDir(e.Id), App: e.IsSteam ? e.Model.SteamAppId : null)).ToList();
        if (eds.Count == 0) return;
        Task.Run(() =>
        {
            string? root = null;
            var all = new List<PersonalShot>();
            foreach (var (dir, app) in eds)
            {
                string? steam = null;
                if (app is int a) { root ??= App.Services.DetectSteamRoot(); steam = SteamScreenshots.FindFolder(root, a); }
                all.AddRange(PersonalScreenshots.List(dir, steam));
            }
            return all.DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.TakenUtc).ToList();
        }).ContinueWith(t =>
        {
            if (version != _ddVersion || !TvDdOpen || !t.IsCompletedSuccessfully) return;
            _ddMine = t.Result;
            Log.Info($"TV Discover details: {vnId} my screenshots {_ddMine.Count} (from {eds.Count} edition(s))");
            if (_ddMine.Count == 0) return;
            // VNDB stays chosen when it has pictures (it was chosen first); with none, mine are shown
            if (_ddShots.Count == 0 && _ddVndbDone) _ddSrc = DdSource.Mine;
            BuildDdSrcTabs();
            if (_ddSrc == DdSource.Mine) { BuildDdThumbs(); SelectDdShot(_ddSrcPos.GetValueOrDefault(DdSource.Mine), focus: false); }
            QueueTvHints();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The title's VNDB screenshots arrived (or there are none): the gallery opens on the carried-over or the best picture.</summary>
    private void ShowDdShots(string vnId, IReadOnlyList<VndbImage> all, int version, string? vndbNote = null)
    {
        if (version != _ddVersion) return;
        _ddShots = ScreenshotPicker.Gallery(all).ToList();
        _ddVndbDone = true;
        // three different states: none on VNDB, none that the artwork filters allow, or pictures
        _ddVndbNote = vndbNote ?? (all.Count == 0 ? "VNDB has no screenshots for this title."
            : _ddShots.Count == 0 ? $"None of its {all.Count} screenshots pass your artwork filters." : "");
        Log.Info($"TV Discover details: {vnId} screenshots {_ddShots.Count} shown of {all.Count}");
        // Discover: the screenshot the browse preview showed (Details opens on it); else the best wide one
        int start = !_ddWant && _ddTrail.Count == 0 && _dpPos.TryGetValue(vnId, out int p) ? p
            : Math.Max(0, ScreenshotPicker.HeroCandidate(all) is { } h ? _ddShots.FindIndex(x => x.Url == h.Url) : 0);
        _ddSrcPos[DdSource.Vndb] = Math.Clamp(start, 0, Math.Max(0, _ddShots.Count - 1));
        _ddSrc = _ddShots.Count > 0 || _ddMine.Count == 0 ? DdSource.Vndb : DdSource.Mine;
        BuildDdSrcTabs();
        BuildDdThumbs();
        SelectDdShot(_ddSrcPos.GetValueOrDefault(_ddSrc), focus: false);
        if (_ddArtPosterOnly) UpgradeDdArtFromShots(vnId); // v1.48 only a poster behind the page so far: the title's own screenshot
        V81DdBgFor(vnId, version, loading: false); // v1.81 its first screenshot, blurred, behind the page
    }

    /// <summary>"VNDB screenshots" (one source) or the two sources as tabs with their LB / RB prompts (both have pictures).</summary>
    private void BuildDdSrcTabs()
    {
        TvDdSrcTabs.Children.Clear();
        bool both = DdBothSources;
        if (!both)
        {
            string label = _ddMine.Count > 0 && _ddShots.Count == 0 ? "My screenshots" : DdSteamApp is not null ? "Steam screenshots" : "VNDB screenshots";
            if (MtDdOn) label = _ddMine.Count > 0 && _ddShots.Count == 0 ? V5SrcLabel(true, _ddMine.Count) : _ddShots.Count > 0 ? V5SrcLabel(false, _ddShots.Count) : "Screenshots"; // v1.75 real counts
            TvDdSrcTabs.Children.Add(new TextBlock { Text = label, FontSize = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("T_FFF8F1EC") });
        }
        else
            foreach (var src in new[] { DdSource.Mine, DdSource.Vndb })
            {
                bool on = src == _ddSrc;
                int count = src == DdSource.Mine ? _ddMine.Count : _ddShots.Count;
                var text = new TextBlock { Text = MtDdOn ? V5SrcLabel(src == DdSource.Mine, count) : $"{(src == DdSource.Mine ? "My screenshots" : "VNDB")}  {count}", FontSize = 24, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
                if (on) text.SetResourceReference(TextBlock.ForegroundProperty, "AccentHoverBrush"); else text.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
                var b = new Button { Style = (Style)FindResource("TvQuietButton"), BorderBrush = Brushes.Transparent, Tag = "ddsrc", DataContext = src, Height = 50, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), Content = text };
                AutomationProperties.SetName(b, $"{(src == DdSource.Mine ? "My screenshots" : "VNDB screenshots")}, {count}{(on ? ", shown" : "")}");
                b.Click += (_, _) => SetDdSource(src, "tab");
                TvDdSrcTabs.Children.Add(b);
            }
        bool glyphs = both && _tvPadPrompts && !MtDdOn; // v1.75 LB / RB browse titles in the shared layout (the tabs: Up from the strip, or a click)
        TvDdSrcLb.Content = glyphs ? PadGlyph("LB", 0.8) : null;
        TvDdSrcRb.Content = glyphs ? PadGlyph("RB", 0.8) : null;
        TvDdSrcLb.Visibility = TvDdSrcRb.Visibility = glyphs ? Visibility.Visible : Visibility.Collapsed;
        V81DdTabs(); // v1.81 active semibold + underline, inactive quieter
    }

    /// <summary>LB: My screenshots, RB: VNDB (each at its own last picture); with one source nothing changes.</summary>
    private bool SetDdSource(DdSource src, string how)
    {
        if (!DdBothSources) { Log.Info($"TV Discover details: {how} ignored (one screenshot source: {(_ddSrc == DdSource.Mine ? "My screenshots" : "VNDB")} stays)"); return false; }
        if (src == _ddSrc) return false;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inStrip = f?.Tag is "ddshot", onTab = f?.Tag is "ddsrc";
        _ddSrc = src;
        BuildDdSrcTabs();
        BuildDdThumbs();
        SelectDdShot(_ddSrcPos.GetValueOrDefault(src), focus: inStrip);
        if (onTab && TvDdSrcTabs.Children.OfType<Button>().FirstOrDefault(b => (DdSource)b.DataContext == src) is { } tab) PadNavigator.SetFocus(tab);
        Cue(UiCue.Navigate, "screenshot source");
        Log.Info($"TV Discover details: {how} → {(src == DdSource.Mine ? "My screenshots" : "VNDB")} at {_ddShot + 1} / {DdShotCount}");
        QueueTvHints();
        return true;
    }

    /// <summary>The strip for the chosen source: equal cards (the current one outlined as a whole, no underline), as many in view as fit.</summary>
    private void BuildDdThumbs()
    {
        TvDdShots.Children.Clear();
        _ddStripStart = 0;
        int n = DdShotCount;
        var (w, h) = DdThumbSize();
        for (int i = 0; i < n; i++)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var tile = new Grid { Background = DiscoverFaceBrush };
            tile.Children.Add(new TextBlock { FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Foreground = (Brush)FindResource("T_FFEADFD9") });
            tile.Children.Add(img);
            var b = new Button { Style = (Style)FindResource("TvRailCard"), Tag = "ddshot", Width = w, Height = h, Content = tile, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(b, $"{(_ddSrc == DdSource.Mine ? "My screenshot" : "VNDB screenshot")} {i + 1} of {n}");
            int at = i;
            b.Click += (_, _) => { if (at != _ddShot) { SelectDdShot(at, focus: true); return; } OpenDdViewer(at, b); };
            b.MouseEnter += (_, _) => DdExpThumbHover(at); // v1.67 the experiment previews on hover (no click)
            TvDdShots.Children.Add(b);
        }
        TvDdShotsClip.Visibility = n > 0 ? Visibility.Visible : Visibility.Hidden; // v1.36 the row keeps its height (the viewport above never moves)
    }

    /// <summary>
    /// v1.36 the strip's cells (16:9): as many whole cells as fit the gallery's width at a useful size (no fixed three), each at most
    /// about a quarter of the gallery's height wide (v1.35: the large screenshot keeps most of the height). Depends only on the
    /// window and UI size, never on the title.
    /// </summary>
    private (double W, double H) DdThumbSize()
    {
        double col = TvDdShotsCol.ActualWidth > 100 ? TvDdShotsCol.ActualWidth : 860;
        double room = col - 2 * 34; // the chevron columns
        double cap = TvDdShotsCol.ActualHeight > 200 ? Math.Max(150, Math.Floor((TvDdShotsCol.ActualHeight - 60) * 0.27 * 16 / 9)) : 300;
        var (k, w) = GalleryStrip.Fit(room, DdThumbGap, minUseful: 160, maxWidth: Math.Min(DdExpActive ? 232 : 300, cap)); // v1.67 compact in the experiment
        _ddThumbs = k;
        return (w, Math.Round(w * 9 / 16));
    }

    private double _ddViewW, _ddViewH;

    private void SizeDdGallery()
    {
        if (!TvDdOpen) return;
        var (w, h) = DdThumbSize();
        foreach (var b in TvDdShots.Children.OfType<Button>()) { b.Width = w; b.Height = h; }
        TvDdShotsClip.Height = h + 20; // the cells' row: also while a title loads or has none
        // v1.36 the viewport: the widest 16:9 box the host allows, centred; the picture is centred in it at its own aspect ratio
        var (vw, vh) = GalleryStrip.Viewport(TvDdPreviewHost.ActualWidth - 2, TvDdPreviewHost.ActualHeight - 2);
        if (vw > 0)
        {
            TvDdPreviewFrame.Width = vw; TvDdPreviewFrame.Height = vh;
            TvDdPreview.MaxWidth = Math.Max(1, vw - 2); TvDdPreview.MaxHeight = Math.Max(1, vh - 2);
        }
        if (MtDdOn && vw > 0) V5FitFrame(TvDdPreviewFrame, TvDdPreview, vw, vh); // v1.75 the picture's own frame inside the viewport
        SizeDdExpPreview(); // v1.67 the experiment's medium preview box
        if (Math.Abs(vw - _ddViewW) > 0.5 || Math.Abs(vh - _ddViewH) > 0.5)
        {
            _ddViewW = vw; _ddViewH = vh;
            Log.Info($"TV Discover details: gallery viewport {vw:0}x{vh:0}, strip {_ddThumbs} cell(s) of {w:0}x{h:0} (column {TvDdShotsCol.ActualWidth:0}x{TvDdShotsCol.ActualHeight:0}, UI {S.Settings.TvUiSize})");
        }
        if (_ddShot >= 0) PlaceDdStrip(_ddShot);
    }

    /// <summary>
    /// v1.36 the visible cells around <paramref name="index"/>: equal gaps, centred on the viewport's axis (the row is centred and its
    /// chevron columns are symmetric), the selected one always in view; the chevrons say where more screenshots are.
    /// </summary>
    private void PlaceDdStrip(int index)
    {
        var tiles = TvDdShots.Children.OfType<Button>().ToList();
        int n = tiles.Count;
        int k = Math.Max(1, _ddThumbs);
        _ddStripStart = GalleryStrip.Window(n, k, index, _ddStripStart);
        int first = _ddStripStart, last = Math.Min(n, first + k) - 1;
        for (int i = 0; i < n; i++)
        {
            bool show = i >= first && i <= last;
            tiles[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            tiles[i].Margin = new Thickness(show && i > first ? DdThumbGap : 0, 0, 0, 0);
            AutomationProperties.SetItemStatus(tiles[i], i == index ? "selected" : "");
            if (show && tiles[i].Content is Grid { Children: [_, Image img] } && img.Tag as string != DdThumbKey(i)) LoadDdThumb(i, img);
        }
        UpdateDdStripChevrons(first, n - 1 - last);
        if (DebugHooks) Dispatcher.BeginInvoke(() => LogDdGalleryGeometry(index), DispatcherPriority.Loaded);
    }

    /// <summary>Verification log (debug-window launches): the viewport's and the strip's centre lines, the cells and the gaps.</summary>
    private void LogDdGalleryGeometry(int index)
    {
        try
        {
            if (!TvDdOpen || !TvDdShotsCol.IsVisible || !TvDdPreviewFrame.IsVisible) return;
            var cells = TvDdShots.Children.OfType<Button>().Where(b => b.IsVisible).Select(b => b.TransformToAncestor(TvDdShotsCol).TransformBounds(new Rect(b.RenderSize))).ToList();
            if (cells.Count == 0) return;
            var fr = TvDdPreviewFrame.TransformToAncestor(TvDdShotsCol).TransformBounds(new Rect(TvDdPreviewFrame.RenderSize));
            var pic = TvDdPreview.Source is null ? Rect.Empty : TvDdPreview.TransformToAncestor(TvDdShotsCol).TransformBounds(new Rect(TvDdPreview.RenderSize));
            double stripMid = (cells[0].Left + cells[^1].Right) / 2, viewMid = (fr.Left + fr.Right) / 2;
            var gaps = cells.Zip(cells.Skip(1), (a, b) => b.Left - a.Right).Select(g => g.ToString("0.#"));
            Log.Info($"TV Discover details: gallery geometry at {index + 1} / {DdShotCount}: viewport {fr.Left:0.#},{fr.Top:0.#} {fr.Width:0.#}x{fr.Height:0.#} centre {viewMid:0.#}; " +
                     $"picture {(pic.IsEmpty ? "none" : $"{pic.Left:0.#},{pic.Top:0.#} {pic.Width:0.#}x{pic.Height:0.#} centre {(pic.Left + pic.Right) / 2:0.#},{(pic.Top + pic.Bottom) / 2:0.#}")}; " +
                     $"strip {cells.Count} cells {string.Join("/", cells.Select(c => c.Width.ToString("0.#")).Distinct())} wide at y {cells[0].Top:0.#}, gaps {string.Join("/", gaps.DefaultIfEmpty("-"))}, centre {stripMid:0.#} (off by {stripMid - viewMid:0.#}); " +
                     $"chevrons {(TvDdShotsMoreLeft.IsVisible ? "<" : "-")}{(TvDdShotsMoreRight.IsVisible ? ">" : "-")}; column {TvDdShotsCol.ActualWidth:0}");
        }
        catch (InvalidOperationException) { }
    }

    private void UpdateDdStripChevrons(int before, int after)
    {
        // v1.69 the arrows step the selected screenshot (a click shows the previous / next one), so they show whenever there is one that way
        // (before: only while more cells were off the strip, and they could not be clicked at all)
        int n = DdShotCount;
        bool prev = n > 1 && _ddShot > 0, next = n > 1 && _ddShot >= 0 && _ddShot < n - 1;
        TvDdShotsMoreLeft.Visibility = prev ? Visibility.Visible : Visibility.Hidden;
        TvDdShotsMoreRight.Visibility = next ? Visibility.Visible : Visibility.Hidden;
        AutomationProperties.SetName(TvDdShotsMoreLeft, prev ? $"Previous screenshot ({_ddShot} of {n}){(before > 0 ? $", {before} more before the strip" : "")}" : "No previous screenshot");
        AutomationProperties.SetName(TvDdShotsMoreRight, next ? $"Next screenshot ({_ddShot + 2} of {n}){(after > 0 ? $", {after} more after the strip" : "")}" : "No next screenshot");
    }

    /// <summary>v1.69 a click on an arrow beside the strip: the previous / next screenshot is selected and shown (preview, count, backdrop in the
    /// Experimental Series layout). Focus stays on the thumbnail strip when it was there, else where it was.</summary>
    private void TvDdShotArrow_Click(object sender, RoutedEventArgs e)
    {
        if (!TvDdOpen || DdShotCount < 2) return;
        int d = ReferenceEquals(sender, TvDdShotsMoreLeft) ? -1 : 1;
        int to = Math.Clamp(_ddShot + d, 0, DdShotCount - 1);
        if (to == _ddShot) return;
        bool inStrip = PadNavigator.FocusOf(this) is FrameworkElement { Tag: "ddshot" };
        if (DdExpActive) { _ddExpHover = true; _ddExpLeave?.Stop(); }
        SelectDdShot(to, focus: inStrip);
        if (DdExpActive) UpdateDdExpPreview("arrow click");
        Cue(UiCue.Navigate, "screenshot arrow");
        Log.Info($"TV Discover details: {(d < 0 ? "previous" : "next")} screenshot arrow → {_ddShot + 1} / {DdShotCount}");
    }

    /// <summary>
    /// Picture <paramref name="index"/> of the chosen source: the strip shows it (outlined), the count says its place, the large view
    /// shows its thumbnail at once and then the full picture. Every load is tagged with the title, source and picture it was for.
    /// </summary>
    private void SelectDdShot(int index, bool focus)
    {
        int n = DdShotCount;
        int gv = ++_ddGalVer;
        if (n == 0)
        {
            _ddShot = -1;
            TvDdPreview.Source = null;
            TvDdPreviewFrame.Visibility = Visibility.Collapsed;
            UpdateDdStripChevrons(0, 0);
            TvDdShotsNote.Text = _ddSrc == DdSource.Mine ? "No screenshots of your own yet." : _ddVndbNote.Length > 0 ? _ddVndbNote : "No screenshots.";
            TvDdShotCount.Text = "";
            return;
        }
        index = Math.Clamp(index, 0, n - 1);
        _ddShot = index;
        _ddSrcPos[_ddSrc] = index;
        if (_ddSrc == DdSource.Vndb && !_ddWant && _ddTrail.Count == 0 && DdRow is { } row) _dpPos[row.Result.Vn.Id] = index; // the browse preview follows
        TvDdShotCount.Text = $"{index + 1} / {n}";
        AutomationProperties.SetName(TvDdShotCount, $"Screenshot {index + 1} of {n}");
        TvDdShotsNote.Text = "";
        var tiles = TvDdShots.Children.OfType<Button>().ToList();
        PlaceDdStrip(index); // v1.36 as many as fit, the selected one in view
        if (focus && index < tiles.Count) PadNavigator.SetFocus(tiles[index]);
        TvDdExpCount.Text = $"{index + 1} / {n}";
        V5SyncShotGlyphs(); // v1.75 LT / RT beside the count
        if (DdExpActive) DdExpBackdropFollow(index); // v1.69 a screenshot backdrop follows the selected screenshot
        // v1.67 the experiment's preview is hidden: no full-size picture until it shows (the strip's own cells load as before)
        if (DdExpActive && !_ddExpShown) { _ddExpPendingLoad = true; TvDdPreview.Source = null; Log.Info($"Series layout (experimental): picture {index + 1} / {n} selected; full size loads when the preview shows"); return; }
        _ddExpPendingLoad = false;
        // v1.35 the large picture is only ever the full-size file. v1.34 put the strip's thumbnail (VNDB's 136-pixel-wide copy) in
        // first, so a cold entry opened on a picture enlarged about 13× until the full one arrived (and kept it if that failed).
        // Until it has loaded: the previous picture of this title stays, or (none yet) the quiet loading note.
        TvDdPreviewFrame.Visibility = Visibility.Visible; // v1.36 the viewport stays; empty until the first picture of this title arrives
        if (TvDdPreview.Source is null) TvDdShotsNote.Text = "Loading screenshot…";
        var src = _ddSrc;
        string? path = src == DdSource.Mine ? _ddMine[index].Path : null;
        string? url = src == DdSource.Vndb ? _ddShots[index].Url : null;
        var cache = S.Screenshots;
        double scale = VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1); // the TV layout is scaled: its pixels are bigger
        double shownW = (DdExpActive && double.IsFinite(TvDdPreview.MaxWidth) ? TvDdPreview.MaxWidth : TvDdPreviewHost.ActualWidth) * scale; // v1.67 the experiment's preview is medium-sized
        int decode = (int)Math.Min(3840, Math.Max(1280, shownW));
        string who = DdRow?.Result.Vn.Id ?? "?";
        int delay = int.TryParse(DebugEnv("VNLIBRARY_DEBUG_SHOT_DELAY"), out int dl) ? dl : 0;
        Task.Run(async () =>
        {
            if (delay > 0) await Task.Delay(delay);
            string? p = path ?? (url is null ? null : cache.TryGet(url) ?? await cache.GetAsync(url));
            return p is not null && System.IO.File.Exists(p) ? Art.LoadUpTo(p, decode) : null;
        }).ContinueWith(t =>
        {
            if (gv != _ddGalVer || !TvDdOpen || (DdRow?.Result.Vn.Id ?? "?") != who) { Log.Info($"TV Discover details: {who} picture {index + 1} ({src}) arrived late; dropped"); return; }
            if (t.IsCompletedSuccessfully && t.Result is BitmapSource bmp)
            {
                TvDdPreview.Source = bmp; TvDdPreviewFrame.Visibility = Visibility.Visible; TvDdShotsNote.Text = "";
                if (MtDdOn) V5FitFrame(TvDdPreviewFrame, TvDdPreview, _ddViewW, _ddViewH); // v1.75 a 4:3 picture gets a 4:3 frame
                Dispatcher.BeginInvoke(() =>
                {
                    if (!ReferenceEquals(TvDdPreview.Source, bmp)) return;
                    double w = TvDdPreview.ActualWidth * scale, h = TvDdPreview.ActualHeight * scale;
                    Log.Info($"TV Discover details: {who} picture {index + 1} / {n} ({src}) shown: decoded {bmp.PixelWidth}x{bmp.PixelHeight}, drawn {w:0}x{h:0} (enlarged {w / Math.Max(1, bmp.PixelWidth):0.00}x)");
                }, DispatcherPriority.Loaded);
                return;
            }
            if (TvDdPreview.Source is null) TvDdShotsNote.Text = "Couldn't load this screenshot. It may be offline or missing; the others can still be browsed.";
            Log.Info($"TV Discover details: {who} picture {index + 1} ({src}) couldn't load; {(TvDdPreview.Source is null ? "note shown" : "thumbnail kept")}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>What a cell's picture was loaded for (source, picture and decode width): a resize to a larger cell loads it again.</summary>
    private string DdThumbKey(int i) => $"{_ddSrc}:{i}:{DdThumbPixels()}";

    /// <summary>v1.36 the cell's width in screen pixels (the TV layout is scaled, and the display may be): what a thumbnail is decoded to.</summary>
    private int DdThumbPixels()
    {
        double cell = TvDdShots.Children.OfType<Button>().FirstOrDefault()?.Width is double cw && cw > 0 ? cw : DdThumbSize().W;
        return (int)Math.Ceiling(cell * VisualTreeHelperDpi() * (_tv ? TvScale.ScaleX : 1));
    }

    /// <summary>
    /// v1.36 a cell's picture with enough pixels for its size on screen (4K included). VNDB's own thumbnail is only about 136 pixels
    /// wide (v1.35 drew it about 3× larger at 4K: the soft strip), so it is only a stand-in while the full screenshot (usually
    /// already cached for the large view) is read, then decoded at the cell's width. Never another title's or source's picture.
    /// </summary>
    private void LoadDdThumb(int i, Image img)
    {
        int version = _ddVersion;
        var src = _ddSrc;
        string key = DdThumbKey(i);
        img.Tag = key;
        string? path = src == DdSource.Mine && i < _ddMine.Count ? _ddMine[i].Path : null;
        string? full = src == DdSource.Vndb && i < _ddShots.Count ? _ddShots[i].Url : null;
        string? small = src == DdSource.Vndb && i < _ddShots.Count ? _ddShots[i].Thumbnail : null;
        if (path is null && full is null) return;
        var cache = S.Screenshots;
        int px = Math.Clamp(DdThumbPixels(), 160, 1280);
        bool Current() => version == _ddVersion && src == _ddSrc && img.Tag as string == key;
        void Show(BitmapSource? bmp, string what)
        {
            if (!Current()) { Log.Info($"TV Discover details: thumb {i + 1} dropped (title, source or size changed)"); return; } // never another title's picture
            if (bmp is null) return;
            img.Source = bmp; // the strip only (never the large picture)
            if (img.Parent is Grid g && g.Children[0] is TextBlock note) note.Visibility = Visibility.Collapsed;
            if (DebugHooks) Log.Info($"TV Discover details: thumb {i + 1} {what} {bmp.PixelWidth}x{bmp.PixelHeight} for a {px}-pixel cell");
        }
        void Failed()
        {
            if (Current() && img.Source is null && img.Parent is Grid g && g.Children[0] is TextBlock note) { note.Text = "Couldn't load"; note.Visibility = Visibility.Visible; }
        }
        // the full picture when it is on this PC already: one sharp decode, no stand-in
        string? have = path ?? (full is not null ? cache.TryGet(full) : null);
        if (have is null && small is not null && img.Source is null)
            Task.Run(async () =>
            {
                string? p = cache.TryGet(small) ?? await cache.GetAsync(small);
                return p is not null && System.IO.File.Exists(p) ? Art.LoadUpTo(p, px) : null;
            }).ContinueWith(t => { if (img.Source is null && t.IsCompletedSuccessfully) Show(t.Result, "stand-in (VNDB thumbnail)"); }, TaskScheduler.FromCurrentSynchronizationContext());
        Task.Run(async () =>
        {
            string? p = have ?? (full is null ? null : await cache.GetAsync(full));
            return p is not null && System.IO.File.Exists(p) ? Art.LoadUpTo(p, px) : null;
        }).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result is { } bmp) Show(bmp, "decoded");
            else Failed();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private bool _ddFailed, _ddHooked;

    /// <summary>
    /// v1.34 as many synopsis lines as the text column has room for (the title, tags, links and actions keep theirs), cut at a word
    /// with "…" by measuring at the real width and UI size; Read more / Y shows all of it.
    /// </summary>
    private void FitDdSynopsis()
    {
        if (_ddSynFull.Length == 0) return;
        if (_ddReadMore) { LayoutDdSynopsisView(); return; } // v1.32 the full Synopsis has its own room
        const double lh = 35;
        double room = _v5Order ? V5DdSynRoom() : TvDdSynHost.ActualHeight - 4; // v1.75 docked under the facts: what the column leaves
        int lines = DdExpActive ? 4 : Math.Clamp((int)Math.Floor(room / lh), 2, 40); // v1.67 the experiment: a short excerpt
        // v1.76 the preview takes the room the column leaves (1.75 capped it at four lines, which left STEINS;GATE three short lines)
        TvDdSynScroll.OpacityMask = null;
        double width = TvDdSynHost.ActualWidth > 50 ? TvDdSynHost.ActualWidth - 6 : 600;
        var (preview, cut) = Controls.SynopsisFit.Fit(_ddSynFull, TvDdSynopsis, width, lines);
        TvDdSynopsis.Text = preview;
        _ddSynCut = cut;
        TvDdSynScroll.MaxHeight = lines * lh + 4;
        Log.Info($"TV Discover details: synopsis {(cut ? $"cut to {lines} line(s)" : "complete")} at width {width:0} (room {room:0})");
        if (MtDdOn) V5SyncReadRow(); // v1.76 the Read more link follows the measured cut (also right after the reader closes)
        QueueTvHints(); // v1.32 Y (Read more) is offered once the preview is known to be cut
    }

    /// <summary>v1.31 kept for the old call sites (v1.34 has no art backing behind the text).</summary>
    private void LayoutDdBacking() { }

    private void OpenDdViewer(int index, Button from)
    {
        if (DdShotCount == 0) return;
        _focusBeforeOverlay = from;
        _viewerEntryId = Guid.Empty; // not a library edition
        _viewerWantId = DdRow?.Result.Vn.Id; // v1.31 artwork actions when this title is saved
        UpdateViewerArtActions();
        _viewerItems = _ddSrc == DdSource.Mine ? _ddMine.Select(p => new ViewerItem(null, p)).ToList() : _ddShots.Select(g => new ViewerItem(g, null)).ToList(); // v1.34 the chosen source
        _viewerIndex = Math.Clamp(index, 0, _viewerItems.Count - 1);
        ViewerOverlay.Visibility = Visibility.Visible;
        if (Animate) PanelEntrance(ViewerOverlay, 150, 0);
        ResetViewerChrome();
        ViewerSetBanner.Visibility = Visibility.Collapsed;
        PadNavigator.SetFocus(ViewerClose);
        ShowViewerImage();
        QueueTvHints();
        Log.Info($"Viewer: Discover screenshots {_viewerIndex + 1}/{_viewerItems.Count} for {DdRow?.Result.Vn.Id}");
    }

    private void BuildDdActions(Views.DiscoverRow r, string? synopsis)
    {
        // v1.75 a saved edition's Steam AppID is the one Trailer & news uses (verified when it was saved; never guessed)
        if (Wishlist.Get(r.Result.Vn.Id)?.Edition?.SteamAppId is int ea && !_wantSteamEdition.ContainsKey(r.Result.Vn.Id)) _wantSteamEdition[r.Result.Vn.Id] = ea;
        BuildDdActionsCore(r, synopsis); V5AfterDdActions(r);
    }

    private void BuildDdActionsCore(Views.DiscoverRow r, string? synopsis)
    {
        // v1.65 a rebuild that comes before the previous one's refocus ran keeps that pending target (focus is on a removed button then)
        var keep = (PadNavigator.FocusOf(this) is FrameworkElement { Tag: string k } f && TvDdActions.IsAncestorOf(f) ? k : null) ?? _ddKeepPending;
        TvDdActions.Children.Clear();
        // v1.65 Want to read: the action area always has room for two rows and its first row starts at the same place, so stepping
        // Previous / Next never moves the buttons (a title with Trailer / Add to Library wraps into the second row; before, that row
        // grew upward over the synopsis, which was already fitted to the taller room and showed a half-cut line)
        TvDdActions.MinHeight = _ddWant ? 2 * (58 + 12) : 0;
        TvDdActions.VerticalAlignment = VerticalAlignment.Top;
        string id = r.Result.Vn.Id;
        if (DdSteamApp is int sapp && id == $"steam:{sapp}") { BuildDdSteamActions(r, sapp, synopsis, keep); return; } // v1.64
        bool saved = Wishlist.Contains(id);
        var mine = LibraryEditionsOf(id);
        void Add(string key, object text, string name, bool primary, Action run)
        {
            var b = new Button { Style = (Style)FindResource(primary ? "TvAccentButton" : "TvButton"), Tag = "dd" + key, Content = text, Height = 58, FontSize = 21, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(0, 0, 14, 12),
                VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(b, name);
            System.Windows.Automation.AutomationProperties.SetHelpText(b, text as string ?? name); // v1.32 the footer says what the button says
            if (key == "save") b.Width = 262; // v1.31 one width for both labels (the two styles differ slightly in size)
            b.Click += (_, _) => run();
            TvDdActions.Children.Add(b);
        }
        if (_ddWant)
        {
            // v1.31 a saved title: its main action (as on the shelf's panel), Read more, Manage saved title (link, import, artwork,
            // remove), Open on VNDB.
            var card = _wantCards.FirstOrDefault(c => c.VnId == id);
            if (card is not null)
            {
                var (matches, importable) = WantLinks(card.Item);
                var primary = WantPrimaryFor(card.Item, matches, importable); // v1.39 demos aside; the full game's store page
                // v1.43 Play when a full edition in the library can start (installed, or Steam's own), Play demo when the library has
                // only a demo that can start; otherwise the shelf's action (Open in Library, Import, View on Steam, VNDB) as before.
                var linked = matches.Select(m => _vm.Entries.FirstOrDefault(x => x.Id == m.EntryId)).OfType<EntryViewModel>().ToList();
                var playModel = WantPlay.Pick(linked.Select(x => x.Model), InstallCheck.Of);
                var wplay = playModel is null ? null : linked.First(x => ReferenceEquals(x.Model, playModel));
                if (wplay is not null)
                {
                    string pl = wplay.Model.IsDemo ? "Play demo" : "Play";
                    Add("wplay", pl, $"{pl} {wplay.Title}", true, () => { Log.Info($"TV Want to read Details: {pl} {wplay.Title} ({id})"); Launch(wplay, "Want to read Details"); });
                }
                else
                {
                    string ptext = primary switch { WantPrimary.OpenInLibrary => "Open in Library", WantPrimary.ImportFromSteam => "Import from Steam…", WantPrimary.ViewOnSteam => "View on Steam", _ => "Open on VNDB" };
                    Add("wprimary", ptext, ptext, true, () => { if (!ReferenceEquals(_want, card)) ShowWant(card, keepScroll: true); if (primary == WantPrimary.OpenInLibrary) CloseTvDiscoverDetails("Open in Library"); WantPrimary_Click(this, new RoutedEventArgs()); });
                }
                Log.Info($"TV Want to read Details: {id} primary {(wplay is not null ? (wplay.Model.IsDemo ? "Play demo" : "Play") + $" ({wplay.Title}, {InstallCheck.Of(wplay.Model)})" : primary.ToString())}; {matches.Count} linked edition(s) [{string.Join(", ", linked.Select(x => $"{x.Title}{(x.Model.IsDemo ? " demo" : "")}: {InstallCheck.Of(x.Model)}"))}]");
                // v1.59 not in Library yet: Add to Library (a card without installing); in Library: the primary opens it
                if (matches.Count == 0 && wplay is null)
                    Add("addlib", "Add to Library", $"Add {card.Title} to Library", false, () => { Log.Info($"TV Want to read Details: Add to Library {id}"); WantAddToLibrary(card, "Details"); BuildDdActions(r, synopsis); });
                if (synopsis is { Length: > 0 } && _ddSynCut)
                    Add("more", "Read more", "Read more of the synopsis", false, () => SetDdSynopsis(true, "Read more"));
                Add("manage", "Manage saved title", "Manage saved title", false, () => { if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmanage") is { } mb) OpenDdWantMenu(mb); });
                // Open on VNDB / View on Steam stay one press away in Manage saved title (four buttons would wrap at Large UI)
            }
            SyncDdSteamMedia(r); // v1.62
            if (keep == "ddaddlib") keep = "ddwprimary"; // v1.59 added: focus the main action, now Open in Library
            RefocusDdAction(keep);
            return;
        }
        if (MtDdOn)
        {
            // v1.69 muted TEST: one primary in one place: Want to read → (saved) Add to Library → In Library. The tag stays "ddsave", so focus
            // stays on it when its label changes; removing a saved title is in ⋯.
            var p = MtPrimaryOf(id);
            var (pl, pg) = MtPrimaryLabel(p);
            var lay = new Grid();
            foreach (var (t, g) in new[] { ("Want to read", ""), ("Add to Library", ""), ("In Library", "") })
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Visibility = t == pl ? Visibility.Visible : Visibility.Hidden };
                var ic = new TextBlock { Text = g, FontSize = 19, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                ic.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
                row.Children.Add(ic); row.Children.Add(new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center });
                lay.Children.Add(row);
            }
            Add("save", lay, p switch { MtPrimary.Save => $"Save {r.Title} to Want to read", MtPrimary.AddToLibrary => $"Add {r.Title} to Library", _ => $"{r.Title} is in your Library" }, p != MtPrimary.InLibrary, () =>
            {
                var before = MtPrimaryOf(id);
                string what = MtRunPrimary(r, "Details");
                RefreshTvDiscoverBadges(); UpdateWishlistCount(); _ddHiddenDirty = true;
                Log.Info($"muted TEST Details: primary {before} → {MtPrimaryOf(id)}: {what}");
                BuildDdActions(r, synopsis);
                RefocusDdAction("ddsave");
            });
            if (TvDdActions.Children.OfType<Button>().LastOrDefault() is { } pb) { pb.Width = double.NaN; pb.MinWidth = 300; System.Windows.Automation.AutomationProperties.SetHelpText(pb, pl); }
            if (synopsis is { Length: > 0 } && _ddSynCut)
                Add("more", "Read more", "Read more of the synopsis", false, () => SetDdSynopsis(true, "Read more"));
            var mfull = mine.Where(e => !e.Model.IsDemo).ToList();
            if ((mfull.FirstOrDefault() ?? mine.FirstOrDefault()) is { } mplay)
                Add("play", mplay.Model.IsDemo ? "Play demo" : "Play", $"{(mplay.Model.IsDemo ? "Play demo" : "Play")} {mplay.Title}", false, () => Launch(mplay, "Discover details (TV)"));
            var mdots = new TextBlock { Text = "", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
            mdots.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            Add("mtmore", mdots, Wishlist.Contains(id) ? "More: Remove from Want to read, Open on VNDB" : "More: Open on VNDB", false, () => { if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddmtmore") is { } xb) MtOpenDdMore(xb); });
            System.Windows.Automation.AutomationProperties.SetHelpText(TvDdActions.Children.OfType<Button>().Last(), "More");
            Add("vndb", "Open on VNDB", "Open on VNDB in the browser", false, () => _discover?.OpenOnVndb(r));
            if (_ddFailed) Add("retry", "Retry", "Retry loading from VNDB", false, () => { Log.Info("TV Discover details: Retry"); ShowDd(); Dispatcher.BeginInvoke(FocusDdActions, DispatcherPriority.Loaded); });
            SyncDdSteamMedia(r);
            Log.Info($"muted TEST Details: {id} primary '{pl}'; actions {string.Join(" | ", TvDdActions.Children.OfType<Button>().Select(x => x.Tag))}");
            RefocusDdAction(keep);
            return;
        }
        // v1.31 both labels are laid out (one hidden), so the button keeps one width and the actions never move when it toggles
        var both = new Grid();
        both.Children.Add(new TextBlock { Text = "Save to Want to read", Visibility = saved ? Visibility.Hidden : Visibility.Visible, HorizontalAlignment = HorizontalAlignment.Center });
        both.Children.Add(new TextBlock { Text = "Saved · Remove", Visibility = saved ? Visibility.Visible : Visibility.Hidden, HorizontalAlignment = HorizontalAlignment.Center });
        Add("save", new Viewbox { Child = both, Stretch = Stretch.None }, saved ? $"Remove {r.Title} from Want to read" : $"Save {r.Title} to Want to read", !saved, () =>
        {
            ToggleDdSaved(r); RefreshTvDiscoverBadges(); UpdateWishlistCount();
            Log.Info($"TV Discover details: {(Wishlist.Contains(id) ? "saved" : "removed")} {id}");
            _ddHiddenDirty = true; // v1.32 the rail behind follows Hide titles in Want to read when Details closes
            BuildDdActions(r, synopsis);
        });
        if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddsave") is { } sb)
            System.Windows.Automation.AutomationProperties.SetHelpText(sb, saved ? "Remove from Want to read" : "Save to Want to read");
        if (synopsis is { Length: > 0 } && _ddSynCut)
            Add("more", "Read more", "Read more of the synopsis", false, () => SetDdSynopsis(true, "Read more"));
        // an edition in the library (Launch reports a missing game itself); v1.39 a demo only: "Play demo", the full game isn't owned
        var fullMine = mine.Where(e => !e.Model.IsDemo).ToList();
        if ((fullMine.FirstOrDefault() ?? mine.FirstOrDefault()) is { } play)
            Add("play", play.Model.IsDemo ? "Play demo" : "Play", $"{(play.Model.IsDemo ? "Play demo" : "Play")} {play.Title}", false, () => Launch(play, "Discover details (TV)"));
        if (mine.Count > 0)
        {
            var e = mine.FirstOrDefault(x => _queue.Contains(x.Id)) ?? mine[0];
            if (!_queue.Contains(e.Id)) Add("queue", "Add to Play Next", "Add to Play Next", false, () => { AddToPlayNext(e, "Discover details (TV)"); BuildDdActions(r, synopsis); });
        }
        if (DdIsSeriesPart) // v1.67 a Series part: ⋯ before Open on VNDB so it keeps its place on the row. v1.68 the layout switch moved to
        {                   // Settings › Appearance; ⋯ keeps Open on VNDB, which has no room on this row at 4K Compact and no rail (X Actions) here
            var dots = new TextBlock { Text = "", FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
            dots.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            Add("xmore", dots, "More: Open on VNDB", false, () => { if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == "ddxmore") is { } xb) OpenDdSeriesMore(xb); });
            System.Windows.Automation.AutomationProperties.SetHelpText(TvDdActions.Children.OfType<Button>().Last(), "More");
        }
        Add("vndb", "Open on VNDB", "Open on VNDB in the browser", false, () => _discover?.OpenOnVndb(r));
        // v1.31 last, so it never moves the other actions
        SyncDdSteamMedia(r); // v1.62
        if (_ddFailed) Add("retry", "Retry", "Retry loading from VNDB", false, () => { Log.Info("TV Discover details: Retry"); ShowDd(); Dispatcher.BeginInvoke(FocusDdActions, DispatcherPriority.Loaded); });

        if (fullMine.FirstOrDefault(e => e.Model.SteamAppId is int) is { Model.SteamAppId: int app }) // v1.39 never a demo's page
            Add("steam", "View on Steam", "View on Steam in the browser", false, () =>
            {
                Log.Info($"TV Discover details: opening the Steam store page of app {app}");
                try { Process.Start(new ProcessStartInfo($"https://store.steampowered.com/app/{app}/") { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Warn(ex.Message); }
            });
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                // v1.31 one row only (Large UI / 4K: the text column is narrow): a secondary action that wrapped is hidden here — it
                // stays in X Actions on the rail — so nothing sits clipped under the separator where focus could land unseen.
                foreach (var b in TvDdActions.Children.OfType<Button>().Where(b => b.Tag is "ddvndb" or "ddsteam" or "ddqueue" or "ddmanage").ToList())
                    if (b.IsVisible && b.TranslatePoint(new Point(), TvDdActions).Y > 4) { b.Visibility = Visibility.Collapsed; Log.Info($"TV Discover details: {b.Tag} moved to X Actions (no room on the row)"); }
                Log.Info("TV Discover details: actions " + string.Join(" | ", TvDdActions.Children.OfType<Button>().Where(b => b.IsVisible).Select(b => $"{b.Tag} x{b.TranslatePoint(new Point(), TvDdActions).X:0} w{b.ActualWidth:0} h{b.ActualHeight:0}")));
            }
            catch (InvalidOperationException) { }
        }, DispatcherPriority.Loaded);
        RefocusDdAction(keep);
    }

    private string? _ddKeepPending;

    /// <summary>
    /// v1.65 focus back on the rebuilt action with this tag, looked up when the refocus runs (not when it was queued): the Steam preview
    /// rebuilds its row two or three times in a few hundred ms (store page, its fitted synopsis, VNDB's answer), and a button captured
    /// by reference was already removed by then, leaving focus on nothing usable. A tag that is gone (Read more appeared or left)
    /// falls back to the first usable action.
    /// </summary>
    private void RefocusDdAction(string? keep)
    {
        if (keep is null) return;
        _ddKeepPending = keep;
        Dispatcher.BeginInvoke(() =>
        {
            if (_ddKeepPending is not { } k) return;
            _ddKeepPending = null;
            if (!TvDdOpen) return;
            var all = TvDdActions.Children.OfType<Button>().Where(b => b.IsEnabled && b.Visibility == Visibility.Visible).ToList();
            if ((all.FirstOrDefault(b => b.Tag as string == k) ?? all.FirstOrDefault()) is { } b) PadNavigator.SetFocus(b);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// v1.38.2 Save / Remove in Details. Before, this went only through the Discover tab (<c>_discover?.ToggleSave</c>), so
    /// Details opened from anywhere else — a Series part, a relation link — while Discover had never been opened did nothing.
    /// A row from Discover's results keeps Discover's path (its status line and saved toast); every other row saves here, by
    /// the row's own VNDB ID. Wishlist.Save upserts by ID, so repeated presses never add a second entry.
    /// </summary>
    private void ToggleDdSaved(Views.DiscoverRow r)
    {
        var vn = r.Result.Vn;
        if (_discover is { } d && _dPool.Contains(r)) { d.ToggleSave(r); Log.Info($"Details save: {vn.Id} via Discover"); return; }
        if (Wishlist.Contains(vn.Id))
        {
            Wishlist.Remove(vn.Id, "Details");
            r.IsSaved = false;
            _vm.SetStatus($"“{vn.Title}” removed from Want to read.");
        }
        else
        {
            Wishlist.SaveFound(vn, r.Reason); // v1.40 the shared save path (synopsis, releases and media fetched after it)
            r.IsSaved = true;
            _vm.SetStatus($"“{vn.Title}” saved to Want to read.");
        }
        _seriesCards.Remove(vn.Id); // the shelf's card caption ("In Want to read") is rebuilt on Back
        Log.Info($"Details save: {vn.Id} '{vn.Title}' {(r.IsSaved ? "saved" : "removed")} (not from Discover; {Wishlist.Items().Count} in Want to read)");
    }

    private static async Task FetchDdSavedAsync(string id)
    {
        try { if (await Wishlist.RefreshDetailsAsync(id) is { } item) _ = Wishlist.PrefetchMediaAsync(item); }
        catch (Exception ex) { Log.Warn($"Details save: details of {id} not fetched ({ex.Message})"); }
    }

    private void FocusDdActions()
    {
        // v1.65 the first action that can take focus (a disabled or hidden one can't: focus stayed where it was)
        if (TvDdActions.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled && b.Visibility == Visibility.Visible) is { } b) PadNavigator.SetFocus(b);
        QueueTvHints();
    }

    // ---------- Input ----------

    private void HandleTvDdPad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string tag = f?.Tag as string ?? "";
        var actions = TvDdActions.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).ToList(); // v1.31 hidden (no room) skipped
        var shots = TvDdShots.Children.OfType<Button>().ToList();
        NoteDdExpPadInput(); // v1.67 the experiment's preview follows controller focus
        if (!_ddReadMore && DdRowStep(f, cmd)) return; // v1.70 Up / Down between the link rows and the actions as they are laid out (a wrapped Sequel too)
        if (DdExpActive && !_ddReadMore && HandleDdExpPad(cmd, f, tag, actions, shots)) { QueueTvHints(); return; }
        if (_ddReadMore)
        {
            // v1.32 the full Synopsis: B or Y back to Details as it was; Up / Down (and the right stick, Page Up / Down) scroll
            switch (cmd)
            {
                case NavCommand.Back or NavCommand.Details: SetDdSynopsis(false, cmd == NavCommand.Back ? "B" : "Y"); break;
                case NavCommand.Up or NavCommand.Down: ScrollDdSynopsis(cmd == NavCommand.Down ? 120 : -120); break;
                default: if (!ReferenceEquals(f, TvDdSynStop)) PadNavigator.SetFocus(TvDdSynStop); break;
            }
            QueueTvHints();
            return;
        }
        if (V5DdPad(f, cmd, actions)) return; // v1.75 the shared layout: LB / RB titles, LT / RT screenshots, X More, Read more row
        if (cmd == NavCommand.Back)
        {
            if (_ddTrail.Count > 0) { CloseDdLink("B"); return; } // v1.32 back from a linked work to the work it was opened from
            CloseTvDiscoverDetails("B");
            return;
        }
        if (cmd == NavCommand.Details) { if (DdSynopsisAvailable) SetDdSynopsis(true, "Y"); return; } // v1.32 Y: the full Synopsis
        // v1.43 a second A right after the press that opened Details (a double tap from habit) never runs the first action
        if (cmd == NavCommand.Accept && DateTime.UtcNow - _ddOpenedUtc < TimeSpan.FromMilliseconds(450)) { Log.Info("TV Details: A right after opening ignored"); return; }
        // v1.34 LB / RB: My screenshots / VNDB when both have pictures (the TV tabs stay where they are)
        if (cmd is NavCommand.PrevTab or NavCommand.NextTab) { SetDdSource(cmd == NavCommand.PrevTab ? DdSource.Mine : DdSource.Vndb, cmd == NavCommand.PrevTab ? "LB" : "RB"); return; }
        if (HandleDdSinglePad(f, cmd)) return; // v1.35 Single title: Previous / Next and Down to them
        var current = shots.ElementAtOrDefault(_ddShot);
        if (MtDdPad(f, cmd, actions, current)) return; // v1.69 muted TEST: "+N tags"
        var tabs = TvDdSrcTabs.Children.OfType<Button>().ToList();
        if (tag == "ddrail")
        {
            switch (cmd)
            {
                case NavCommand.Left or NavCommand.Right:
                    int to = _ddIndex + (cmd == NavCommand.Right ? 1 : -1);
                    if (to < 0 || to >= _ddList.Count) { Log.Info($"TV Discover details: {cmd} at the {(to < 0 ? "first" : "last")} title (no wraparound)"); return; }
                    _ddIndex = to; ShowDd(); FocusDdRail(); Cue(UiCue.Navigate, "details title");
                    return;
                case NavCommand.Up: if (current is { IsVisible: true }) PadNavigator.SetFocus(current); else FocusDdActions(); QueueTvHints(); return;
                case NavCommand.Accept: FocusDdActions(); return;
                case NavCommand.Menu when _ddTrail.Count > 0: return; // a linked work: its actions are above
                case NavCommand.Menu:
                    if (_ddWant) { if (DdRailButton(_ddIndex) is { } wb) OpenDdWantMenu(wb); return; } // v1.31 Manage saved title
                    if (DdRow is { } r && DdRailButton(_ddIndex) is { } b) OpenTvDiscoverSheet(r, b);
                    return;
            }
            return;
        }
        if (tag == "ddshot")
        {
            int i = shots.IndexOf((Button)f!);
            switch (cmd)
            {
                case NavCommand.Left when i == 0: if (actions.Count > 0) PadNavigator.SetFocus(actions[^1]); break;
                case NavCommand.Left or NavCommand.Right:
                    int to = i + (cmd == NavCommand.Right ? 1 : -1);
                    if (to >= 0 && to < shots.Count) { SelectDdShot(to, focus: true); Cue(UiCue.Navigate, "screenshot"); }
                    break;
                case NavCommand.Up: if (tabs.Count > 0) PadNavigator.SetFocus(tabs.FirstOrDefault(t => (DdSource)t.DataContext == _ddSrc) ?? tabs[0]); else if (actions.Count > 0) PadNavigator.SetFocus(actions[^1]); break;
                case NavCommand.Down: FocusDdRail(); break;
                case NavCommand.Accept: OpenDdViewer(i, (Button)f!); break;
            }
            QueueTvHints();
            return;
        }
        if (tag == "ddsrc")
        {
            int k = tabs.IndexOf((Button)f!);
            switch (cmd)
            {
                case NavCommand.Left when k > 0: PadNavigator.SetFocus(tabs[k - 1]); break;
                case NavCommand.Left: if (actions.Count > 0) PadNavigator.SetFocus(actions[^1]); break;
                case NavCommand.Right when k < tabs.Count - 1: PadNavigator.SetFocus(tabs[k + 1]); break;
                case NavCommand.Down: if (current is { IsVisible: true }) PadNavigator.SetFocus(current); else FocusDdRail(); break;
                case NavCommand.Accept: SetDdSource((DdSource)f!.DataContext, "A on the tab"); break;
            }
            QueueTvHints();
            return;
        }
        if (tag is "ddlink" or "ddseries" && f is Button lb) // v1.38 the Series button is first in this row
        {
            var links = TvDdLinks.Children.OfType<Button>().ToList();
            int li = links.IndexOf(lb);
            switch (cmd)
            {
                case NavCommand.Left when li > 0: PadNavigator.SetFocus(links[li - 1]); break;
                case NavCommand.Right when li < links.Count - 1: PadNavigator.SetFocus(links[li + 1]); break;
                case NavCommand.Right when current is { IsVisible: true }: PadNavigator.SetFocus(current); break;
                case NavCommand.Down: if (actions.Count > 0) PadNavigator.SetFocus(actions[0]); else FocusDdRail(); break;
                case NavCommand.Accept: PadNavigator.Activate(lb); break;
            }
            QueueTvHints();
            return;
        }
        if (TvDdActions.IsAncestorOf(f ?? (DependencyObject)TvDdPage))
        {
            int i = actions.IndexOf((Button)f!);
            switch (cmd)
            {
                case NavCommand.Left when i > 0: PadNavigator.SetFocus(actions[i - 1]); break;
                case NavCommand.Right when i < actions.Count - 1: PadNavigator.SetFocus(actions[i + 1]); break;
                case NavCommand.Right when current is { IsVisible: true }: PadNavigator.SetFocus(current); break;
                case NavCommand.Right when tabs.Count > 0: PadNavigator.SetFocus(tabs[0]); break;
                case NavCommand.Up when TvDdLinks.IsVisible && TvDdLinks.Children.OfType<Button>().FirstOrDefault() is { } l0: PadNavigator.SetFocus(l0); break;
                case NavCommand.Down: FocusDdRail(); break;
                case NavCommand.Accept: PadNavigator.Activate(f!); break;
            }
            QueueTvHints();
            return;
        }
        FocusDdRail();
    }

    /// <summary>v1.32 the footer: what each button really does on the focused control, in the current state.</summary>
    private IEnumerable<(string Pad, string Key, string Text, Action Run)> TvDdHints()
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        string tag = f?.Tag as string ?? "";
        if (_ddReadMore)
        {
            if (TvDdSynScroll.ScrollableHeight > 1) yield return ("RS", "PgUp/PgDn", "Scroll", () => { });
            yield return ("B", "Esc", "Close synopsis", () => HandleTvDdPad(NavCommand.Back));
            yield break;
        }
        if (MtDdOn) { foreach (var h in V5DdHints(f)) yield return h; yield break; } // v1.75
        if (tag == "ddrail")
        {
            yield return ("A", "Enter", "Actions", () => HandleTvDdPad(NavCommand.Accept));
            if (_ddList.Count > 1) yield return ("", "←/→", "Browse", () => { });
            if (_ddTrail.Count == 0) yield return ("X", "", _ddWant ? "Manage saved title" : "More actions", () => HandleTvDdPad(NavCommand.Menu));
        }
        else if (tag == "ddshot")
        {
            yield return ("A", "Enter", "View screenshot", () => HandleTvDdPad(NavCommand.Accept));
            if (DdShotCount > 1) yield return ("", "←/→", "Screenshots", () => { });
        }
        else if (tag == "ddsrc") yield return ("A", "Enter", "Show these screenshots", () => HandleTvDdPad(NavCommand.Accept));
        else if (tag is "ddprev" && DdHasPrev || tag is "ddnext" && DdHasNext) yield return ("A", "Enter", tag == "ddprev" ? "Previous title" : "Next title", () => HandleTvDdPad(NavCommand.Accept));
        if (_tvPadPrompts && DdShotCount > 1 && tag != "ddshot") yield return ("LS", "", "Screenshots", () => { }); // v1.35 the left stick changes the screenshot
        if (DdBothSources && !_ddReadMore) { yield return ("LB", "", "", () => SetDdSource(DdSource.Mine, "footer")); yield return ("RB", "", "Screenshot source", () => SetDdSource(DdSource.Vndb, "footer")); }
        else if (f is Button b && (TvDdActions.IsAncestorOf(b) || TvDdLinks.IsAncestorOf(b)))
            yield return ("A", "Enter", System.Windows.Automation.AutomationProperties.GetHelpText(b) is { Length: > 0 } h ? h : System.Windows.Automation.AutomationProperties.GetName(b), () => HandleTvDdPad(NavCommand.Accept));
        if (DdSynopsisAvailable && tag != "ddmore") yield return ("Y", "I", "Read more", () => HandleTvDdPad(NavCommand.Details));
        yield return ("B", "Esc", DdBackText, () => HandleTvDdPad(NavCommand.Back));
    }

    private bool TvDdKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (V5DdKey(key) is { } vk) { HandleTvDdPad(vk); return true; } // v1.75
        NavCommand? c = key switch
        {
            Key.Escape or Key.Back => NavCommand.Back, Key.Up => NavCommand.Up, Key.Down => NavCommand.Down, Key.Left => NavCommand.Left, Key.Right => NavCommand.Right,
            Key.Enter or Key.Space => NavCommand.Accept, Key.I => NavCommand.Details, _ => null, // v1.32 I = Y (Read more)
        };
        if (c is null) return key is Key.PageUp or Key.PageDown && PageKeyScroll(key);
        HandleTvDdPad(c.Value);
        return true;
    }
}
