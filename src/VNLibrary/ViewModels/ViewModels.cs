using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VNLibrary.Core.Models;
using VNLibrary.Core.Steam;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed record DetailRow(string Label, string Value);

/// <summary>One screenshot in the gallery; the thumbnail loads asynchronously from the screenshot cache.</summary>
public sealed class ShotItem : ObservableObject
{
    /// <summary>A VNDB screenshot (null for personal screenshots).</summary>
    public VndbImage? Image { get; init; }
    /// <summary>A personal screenshot on disk (VN Library capture or Steam's).</summary>
    public PersonalShot? Personal { get; init; }
    public int Index { get; init; }
    /// <summary>Source label shown on the tile and in the viewer.</summary>
    public string Source => Personal?.SourceLabel ?? "VNDB";
    public bool IsPersonal => Personal is not null;
    /// <summary>Width / height, so thumbnails keep the screenshot's proportions.</summary>
    public double Aspect => Image is { Height: > 0 } i ? (double)i.Width / i.Height : 4.0 / 3;
    private ImageSource? _thumb;
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }
    public string Name => $"Screenshot {Index + 1}";
    /// <summary>Diagnostics: which file was decoded for the tile and at what size (e.g. "full 1280x720, decoded 960x540").</summary>
    public string? Decoded { get; set; }

    /// <summary>
    /// Tiles are decoded at up to this many pixels wide: enough for the widest tile (about 350-700 DIP) at 150 % scaling,
    /// and never above the source's own width, so small sources aren't blown up during decoding.
    /// </summary>
    public const int TileDecodeWidth = 960;
}

public sealed class EntryViewModel : ObservableObject
{
    public LibraryEntry Model { get; private set; }

    public EntryViewModel(LibraryEntry model, bool deferArtwork = false)
    {
        Model = model;
        _galleryFrom = model.Vndb;
        if (!deferArtwork) LoadArt();
    }

    public override string ToString() => HasEdition ? $"{Title} ({Edition})" : Title;
    public Guid Id => Model.Id;
    public string Title => string.IsNullOrWhiteSpace(Model.Title) ? "Untitled" : Model.Title;
    public string Edition => Model.Edition;
    public bool HasEdition => !string.IsNullOrWhiteSpace(Model.Edition);
    public string Description => Model.EffectiveDescription is { Length: > 0 } d ? d : _store?.Description ?? ""; // v1.58.1 Steam store text when VNDB has none
    /// <summary>v1.58.1 the description came from the Steam store (the full game's page for a demo).</summary>
    public bool DescriptionFromStore => string.IsNullOrWhiteSpace(Model.EffectiveDescription) && _store?.Description is { Length: > 0 };
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    /// <summary>Roughly more than six lines in the detail panel: shown collapsed with "Show more".</summary>
    public bool IsLongDescription => Description.Length > 330 || Description.Count(c => c == '\n') >= 4;
    public bool DescriptionFromVndb => string.IsNullOrWhiteSpace(Model.Description) && HasDescription;
    /// <summary>Shown under the featured title: the edition, unless it only repeats the source ("Steam" on a Steam edition).</summary>
    public string? EditionSubtitle => HasEdition && !string.Equals(Edition, SourceLabel, StringComparison.OrdinalIgnoreCase) ? Edition : null;
    public bool HasEditionSubtitle => EditionSubtitle is not null;

    // Play time line (plain text under Play). Unknown parts are omitted.
    // v1.19: Steam editions use Steam's own cumulative time when the local Steam client has it (it already includes the
    // sessions VN Library started, so it replaces VN Library's count instead of adding to it).
    public string? PlayedText => EffectivePlay.Seconds is long s && s > 0 ? $"{PlayTimeText.Duration(TimeSpan.FromSeconds(s))} played" : null;
    public bool HasPlayedText => PlayedText is not null;
    public string? LastPlayedLong => EffectivePlay.Last is DateTime lp ? $"Last played {RelativeTime.FormatLong(lp, DateTime.UtcNow)}" : null;
    public bool HasLastPlayed => EffectivePlay.Last is not null;

    /// <summary>v1.19: the Steam client's local play records (set by the window; null when unavailable).</summary>
    public static Func<int, SteamAppPlay?>? SteamPlay { get; set; }
    /// <summary>When the Steam figures were last written by the Steam client (for the source line).</summary>
    public static DateTime? SteamPlayWrittenUtc { get; set; }
    private (long? Seconds, DateTime? Last, bool FromSteam) EffectivePlay =>
        IsSteam && Model.SteamAppId is int app && SteamPlay?.Invoke(app) is { } sp
            ? SteamPlaytime.Effective(Model.PlayTimeSeconds, Model.LastPlayedUtc, sp)
            : (Model.PlayTimeSeconds, Model.LastPlayedUtc, false);
    public bool PlayFromSteam => EffectivePlay.FromSteam;
    /// <summary>v1.24: the play time shown for this edition (Steam's when it is larger), for "Time played" chips.</summary>
    public long? EffectivePlaySeconds => EffectivePlay.Seconds;
    /// <summary>v1.32 the last launch shown with that total (Steam's when it is later).</summary>
    public DateTime? EffectiveLastPlayedUtc => EffectivePlay.Last;
    /// <summary>Under a cover: "12 h 40 min · Yesterday".</summary>
    public string? CoverPlayText => PlayTimeText.Short(EffectivePlay.Seconds, EffectivePlay.Last, DateTime.UtcNow);
    public bool HasCoverPlayText => CoverPlayText is not null;
    public string? CoverPlayDisplayText
    {
        get
        {
            var text = CoverPlayText;
            if (text is null) return null;
            int separator = text.IndexOf(" · ", StringComparison.Ordinal);
            return separator < 0 ? text : text[..(separator + 3)] + text[(separator + 3)..].Replace(' ', '\u00A0');
        }
    }
    /// <summary>Where the play figures come from, and how fresh they are.</summary>
    public string PlaySourceText => PlayFromSteam
        ? $"Play time from Steam on this PC{(SteamPlayWrittenUtc is DateTime w ? $" (updated {RelativeTime.FormatLong(w, DateTime.UtcNow)})" : "")}"
        : HasPlayInfo ? "Play time tracked by VN Library" : "Not played yet";
    /// <summary>Tooltip for the play line: the exact last launch and the source.</summary>
    public string PlayInfoTooltip => EffectivePlay.Last is DateTime lp ? $"Last played {PlayTimeText.Exact(lp)}\n{PlaySourceText}" : PlaySourceText;
    public bool HasPlayLineSeparator => HasPlayedText && HasLastPlayed;
    public bool HasPlayLine => HasPlayedText || HasLastPlayed;
    /// <summary>Exact local date and time for the Last played tooltip.</summary>
    /// <summary>Continue Playing: play time and last launch as one quiet line ("12 h 40 min · Yesterday").</summary>
    public string? ContinueMeta => PlayTimeText.Compact(Model.PlayTimeSeconds, Model.LastPlayedUtc, DateTime.UtcNow);
    public string? LastPlayedExact => Model.LastPlayedUtc is DateTime lp ? PlayTimeText.Exact(lp) : null;

    /// <summary>Languages on one line, English and Russian first: "English · Russian · Japanese".</summary>
    public string LanguagesLine => string.Join("  ·  ", OrderedLanguages);
    private IReadOnlyList<string> OrderedLanguages
    {
        get
        {
            if (Model.LanguageOverride is { Count: > 0 } o) return LanguageOrder.DisplayNames(o);
            if (Model.Vndb is not { } d) return new List<string>();
            return LanguageOrder.Order(d.Languages.Select(l => l.Code))
                .Select(c => LanguageNames.Display(c) + (d.Languages.Where(l => l.Code.Equals(c, StringComparison.OrdinalIgnoreCase)).All(l => l.Mtl) ? " (MTL)" : ""))
                .Distinct().ToList();
        }
    }
    public bool HasLanguagesLine => OrderedLanguages.Count > 0;

    // ---- v1.6: compact language row. The work's VNDB availability and the installed edition's languages are kept apart. ----
    private string WorkLanguageName(string code) =>
        LanguageNames.Display(code) + (Model.Vndb!.Languages.Where(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).All(l => l.Mtl) ? " (MTL)" : "");
    private (List<string> Lead, List<string> Others) WorkSplit =>
        Model.Vndb is { Languages.Count: > 0 } d ? LanguageRow.Split(d.Languages.Select(l => l.Code)) : (new List<string>(), new List<string>());
    /// <summary>Work-level (or linked release) languages shown first: English and Russian, else the first available.</summary>
    public IReadOnlyList<string> WorkLanguagesLead => WorkSplit.Lead.Select(WorkLanguageName).Distinct().ToList();
    /// <summary>The remaining work languages, revealed by "+N".</summary>
    public IReadOnlyList<string> WorkLanguagesRest => WorkSplit.Others.Select(WorkLanguageName).Distinct().ToList();
    public bool HasWorkLanguages => Model.Vndb is { Languages.Count: > 0 };
    public string WorkLanguagesPrefix => Model.Vndb is { LanguagesFromRelease: true } ? "Linked release:" : "Available for this work:";
    /// <summary>The installed edition's languages (Edit → language override), when known.</summary>
    public IReadOnlyList<string> EditionLanguages => Model.LanguageOverride is { Count: > 0 } o ? LanguageOrder.DisplayNames(o) : [];
    public bool HasEditionLanguages => EditionLanguages.Count > 0;
    /// <summary>Inline label before the list.</summary>
    public string LanguagesPrefix =>
        Model.LanguageOverride is { Count: > 0 } ? "This edition:  "
        : Model.Vndb is { LanguagesFromRelease: true } ? "Linked release:  "
        : "Available for this work:  ";
    /// <summary>What the language list describes.</summary>
    public string LanguagesLabel =>
        Model.LanguageOverride is { Count: > 0 } ? "Languages for this edition"
        : Model.Vndb is { LanguagesFromRelease: true } ? "Languages of the linked release"
        : "Languages available for this work";

    /// <summary>Suitable screenshots (not flagged, landscape), safest first.</summary>
    public IReadOnlyList<VndbImage> Gallery => _gallery ??= ScreenshotPicker.Gallery(Model.Vndb?.Screenshots) is { Count: > 0 } g ? g : StoreGallery();
    /// <summary>v1.58.1 the Steam store's screenshots (as unflagged images) for an entry VNDB has none for.</summary>
    private List<VndbImage> StoreGallery() =>
        _store?.Shots.Where(s => ImageHosts.Allowed(s.Url)).Select(s => new VndbImage(s.Url, s.Width, s.Height, 0, 0, ImageHosts.Allowed(s.Thumb) ? s.Thumb : null)).ToList() ?? [];

    // ---- v1.58.1 Steam store information (an installed demo or Steam edition without VNDB data) ----
    private SteamStoreInfo? _store;
    public SteamStoreInfo? Store => _store;
    /// <summary>The Steam app whose store page can fill this entry's gaps (its own AppID; the reader adds the full game of a demo).</summary>
    public int? StoreAppId => Model.SteamAppId is int a && a > 0 ? a : null;
    /// <summary>VNDB leaves something empty that the store can fill (description, screenshots or a release date).</summary>
    public bool WantsStore => StoreAppId is not null && (string.IsNullOrWhiteSpace(Model.EffectiveDescription) || ScreenshotPicker.Gallery(Model.Vndb?.Screenshots).Count == 0 || Model.Vndb is null);
    public bool HasStoreExtras => _store is { } s && (s.Trailer is not null || s.News.Count > 0);
    /// <summary>"Demo out 14 Oct 2026 · full game coming 16 Dec 2026" (Steam), only for an entry without VNDB data.</summary>
    public string? StoreReleaseLine => Model.Vndb is null ? _store?.ReleaseLine() : null;

    public void SetStore(SteamStoreInfo? info)
    {
        if (info is null || ReferenceEquals(info, _store)) return;
        bool shots = Gallery.Count == 0 || _gallery is { Count: > 0 } g0 && g0[0].Url.Contains("steamstatic", StringComparison.OrdinalIgnoreCase);
        _store = info;
        if (shots) { _gallery = null; _shotThumbs = null; _shotsRequested = false; }
        foreach (var n in new[] { nameof(Store), nameof(Description), nameof(HasDescription), nameof(IsLongDescription), nameof(DescriptionFromStore), nameof(DetailsEditionText), nameof(HasStoreExtras), nameof(StoreReleaseLine) }) Raise(n);
        if (shots) { Raise(nameof(Gallery)); Raise(nameof(HasScreenshots)); Raise(nameof(ShotThumbs)); }
    }
    private List<VndbImage>? _gallery;
    public bool HasScreenshots => Gallery.Count > 0;
    /// <summary>The two thumbnails beside the description.</summary>
    public IReadOnlyList<ShotItem> ShotThumbs => _shotThumbs ??= Gallery.Take(2).Select((g, i) => new ShotItem { Image = g, Index = i }).ToList();

    // ---- v1.5: My screenshots (VN Library captures + Steam's own, read-only) ----
    private IReadOnlyList<PersonalShot> _personal = [];
    public IReadOnlyList<PersonalShot> Personal { get => _personal; private set { _personal = value; Raise(); Raise(nameof(HasPersonal)); } }
    public bool HasPersonal => _personal.Count > 0;
    private IReadOnlyList<ShotItem> _personalThumbs = [];
    public IReadOnlyList<ShotItem> PersonalThumbs { get => _personalThumbs; private set { _personalThumbs = value; Raise(); } }
    /// <summary>Steam's screenshot folder for this edition's AppID, when it can be identified reliably.</summary>
    public string? SteamShotsFolder { get; private set; }
    private int _personalVersion;

    /// <summary>v1.77 a screenshot of mine was deleted (its file is gone): the lists drop it at once, without re-reading the folders.</summary>
    public void RemovePersonal(string path)
    {
        ++_personalVersion; // a listing still running would bring the old list back
        var list = _personal.Where(p => !string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == _personal.Count) return;
        Personal = list;
        PersonalThumbs = list.Take(2).Select((p, i) => new ShotItem { Personal = p, Index = i }).ToList();
    }

    /// <summary>Re-list this edition's personal screenshots (after a capture, on selection, when the app is activated).</summary>
    /// <param name="decodeTiles">v1.80 false while the Desktop gallery is hidden (TV Mode): the list only.</param>
    public void RefreshPersonal(bool decodeTiles = true)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        int v = ++_personalVersion;
        var captureDir = App.Services.Paths.ScreenshotsDir(Id);
        int? appId = IsSteam ? Model.SteamAppId : null;
        Task.Run(() =>
        {
            string? steamDir = appId is int a ? SteamScreenshots.FindFolder(App.Services.DetectSteamRoot(), a) : null;
            var list = PersonalScreenshots.List(captureDir, steamDir);
            var thumbs = list.Take(2).Select((p, i) => new ShotItem { Personal = p, Index = i }).ToList();
            // v1.80 decide on the UI thread first: decode the two Desktop tiles only when they are wanted (not in TV Mode) and the list
            // changed or the shown tiles have no picture yet (1.79 decoded both again on every refresh, even when nothing changed)
            bool decode = dispatcher.Invoke(() =>
            {
                if (v != _personalVersion) return false;
                SteamShotsFolder = steamDir;
                bool changed = list.Count != _personal.Count || list.Zip(_personal).Any(t => t.First.Path != t.Second.Path);
                bool missing = decodeTiles && PersonalThumbs.Any(t => t.Thumb is null);
                if (changed) Personal = list;
                if (!changed && !missing) return false;
                PersonalThumbs = thumbs;
                return decodeTiles;
            });
            if (!decode) return;
            foreach (var t in thumbs)
            {
                var size = Art.PixelSize(t.Personal!.Path);
                var bmp = Art.Load(t.Personal.Path, Math.Min(ShotItem.TileDecodeWidth, size?.Width ?? ShotItem.TileDecodeWidth));
                if (bmp is null) continue;
                t.Decoded = $"{t.Personal.SourceLabel} {size?.Width}x{size?.Height}, decoded {bmp.PixelWidth}x{bmp.PixelHeight}";
                Core.Log.Info($"Gallery tile mine {t.Index + 1} for '{Title}': {t.Decoded}");
                dispatcher.BeginInvoke(() => t.Thumb = bmp);
            }
        });
    }

    /// <summary>
    /// v1.57 the selection moved on: the decoded gallery tiles (VNDB and personal, up to 960 px each) are let go. v1.56 kept them for
    /// every title ever selected (about 4 MB each: +1.3 GB browsing 400 titles). The lists stay; selecting the title again decodes
    /// them again (from the screenshot cache on disk, never the network for what is cached).
    /// </summary>
    public void ReleaseShots()
    {
        if (_shotThumbs is not null) foreach (var t in _shotThumbs) t.Thumb = null;
        _shotsRequested = false;
        foreach (var t in _personalThumbs) t.Thumb = null;
        if (_personal.Count > 0) { ++_personalVersion; _personal = []; _personalThumbs = []; Raise(nameof(Personal)); Raise(nameof(HasPersonal)); Raise(nameof(PersonalThumbs)); }
    }

    /// <summary>v1.39 the artwork filter changed: the permitted screenshots are chosen again.</summary>
    public void ResetGallery()
    {
        _gallery = null; _shotThumbs = null; _shotsRequested = false; _galleryFrom = Model.Vndb;
        Raise(nameof(Gallery)); Raise(nameof(HasScreenshots)); Raise(nameof(ShotThumbs));
    }

    // ---- v1.5: favorites and reading status ----
    public bool IsFavorite => Model.Favorite;
    /// <summary>v1.39 a demo edition (DEMO ribbon on its poster; never counts as owning the full work).</summary>
    public bool IsDemo => Model.IsDemo;

    private string _personalTags = "";
    /// <summary>v1.26 the edition's personal tags ("comfy, rainy day"); set by the window from the tag list.</summary>
    public string PersonalTags
    {
        get => _personalTags;
        set { if (Set(ref _personalTags, value ?? "")) { Raise(nameof(HasPersonalTags)); Raise(nameof(PersonalTagsText)); } }
    }
    public bool HasPersonalTags => _personalTags.Length > 0;

    private string _bookmarkSummary = "";
    /// <summary>v1.26 "Chapter 3 (+1 more)": the newest bookmark, for Details; empty when there are none.</summary>
    public string BookmarkSummary
    {
        get => _bookmarkSummary;
        set { if (Set(ref _bookmarkSummary, value ?? "")) Raise(nameof(HasBookmarks)); }
    }
    public bool HasBookmarks => _bookmarkSummary.Length > 0;
    public string PersonalTagsText => _personalTags.Length == 0 ? "" : string.Join("  ", _personalTags.Split(", ").Select(t => "#" + t));
    /// <summary>v1.13: pinned editions stay first on the Library shelf.</summary>
    public bool IsPinned => Model.Pinned;
    public ReadingStatus? Status => Model.ReadingStatus;
    public bool HasStatus => Model.ReadingStatus is not null;
    /// <summary>v1.65 Game Shelf is the shown shelf (its entries are the ones on screen): status names in game wording.</summary>
    public static Func<bool> GamesShown { get; set; } = () => false;
    public string StatusText => ReadingStatusText.Name(Model.ReadingStatus, GamesShown());
    /// <summary>v1.15 Continue row: the status with its label, or a prompt to set one.</summary>
    public string StatusLabel => HasStatus ? StatusText : "Set status";

    // ---- v1.15: "Where I left off" note (the text is shown only in the editor) ----
    public string? ReadingNote => Model.ReadingNote;
    public bool HasNote => ReadingNotes.Has(Model);
    public string NoteActionText => HasNote ? "Edit note" : "Add note";

    private bool _titleShared;
    /// <summary>v1.19: another edition in the library has the same title (set by the main view model).</summary>
    public bool TitleShared { get => _titleShared; set { if (_titleShared == value) return; _titleShared = value; Raise(nameof(EditionCue)); Raise(nameof(HasEditionCue)); } }
    /// <summary>
    /// v1.19 line under a cover: a real edition name ("Full Voice"), or, only when two copies share a title, the platform
    /// ("Steam" / "Standalone") so they can be told apart. Generic platform labels otherwise live in Details.
    /// </summary>
    public string? EditionCue => NoCopy ? "Not installed" : EditionIsGeneric ? (TitleShared ? PlatformText : null) : Edition; // v1.59 a card without a copy says so under its poster
    public bool HasEditionCue => EditionCue is not null;

    /// <summary>v1.19: "Steam" or "Standalone". Shown in Details (and as a cue under a cover only when two copies share a title).</summary>
    public string PlatformText => NoCopy ? "Not installed" : IsSteam ? "Steam" : "Standalone";
    /// <summary>v1.59 a card with no copy on this PC (added from Want to read; Local with no executable): Play becomes Link a copy….</summary>
    public bool NoCopy => Model.Source == EntrySource.Local && string.IsNullOrWhiteSpace(Model.ExePath);
    public bool HasCopy => !NoCopy;
    /// <summary>v1.59 the Play button's text: "Play", or "Link a copy…" for a card without a copy.</summary>
    public string PlayLabel => NoCopy ? "Link a copy…" : "Play";
    /// <summary>The edition name says nothing beyond the platform ("Steam", "Standalone", "Local", empty).</summary>
    public bool EditionIsGeneric => EditionLabels.IsGeneric(Model.Edition);
    /// <summary>Details line: "Steam", "Standalone", or "Full Voice · Steam".</summary>
    public string DetailsEditionText => (EditionIsGeneric ? PlatformText : $"{Edition} · {PlatformText}") + (StoreReleaseLine is { } rl ? $" · {rl}" : ""); // v1.58.1
    /// <summary>
    /// v1.80 the edition line beside the shared Details header's state pill: the pill already says "on Steam" (and nothing for a plain
    /// standalone copy), so the platform word is left out here; a named edition, "Not installed" and the store's release line stay.
    /// Empty when nothing else is left (the line then collapses with its spacing).
    /// </summary>
    public string DetailsEditionLineBesidePill => string.Join(" · ", new[] { EditionIsGeneric ? null : Edition, NoCopy ? PlatformText : null, StoreReleaseLine }.Where(x => !string.IsNullOrWhiteSpace(x)));
    /// <summary>v1.19 play information: cumulative time and last launch ("12 h 40 min · Last played yesterday").</summary>
    public string? PlayInfoText => PlayTimeText.Info(EffectivePlay.Seconds, EffectivePlay.Last, DateTime.UtcNow);
    public bool HasPlayInfo => PlayInfoText is not null;
    /// <summary>v1.15 Continue row: "Yesterday · 1 h 20 min session", or "Played 3 days ago" when the session wasn't timed.</summary>
    public string? RecentMeta => RecentPlays.Meta(Model, DateTime.UtcNow);
    /// <summary>Line under the poster title: edition (when meaningful) and reading status.</summary>
    public string ShelfMeta => string.Join(" · ", new[] { EditionSubtitle, HasStatus ? StatusText : null }.Where(x => x is not null));
    public bool HasShelfMeta => ShelfMeta.Length > 0;
    /// <summary>v1.19 poster tooltip: only what the cover doesn't already say (other names); none otherwise.</summary>
    public string? ShelfTooltip => Model.Aliases is { Count: > 0 } a ? $"Also known as: {string.Join(", ", a)}" : null;
    private List<ShotItem>? _shotThumbs;
    private bool _shotsRequested;

    /// <summary>Load the thumbnails (once) from the screenshot cache, downloading them in the background if needed.</summary>
    public void EnsureShotsLoaded()
    {
        if (_shotsRequested) return;
        _shotsRequested = true;
        var dispatcher = Application.Current?.Dispatcher;
        foreach (var item in ShotThumbs)
        {
            var img = item.Image!;
            _ = Task.Run(async () =>
            {
                // v1.7: VNDB's thumbnail (about 256 px wide) shows at once, then the full screenshot (same cache) replaces
                // it, decoded for the tile size. Offline: the thumbnail stays, never enlarged beyond its own pixels in decode.
                if (img.Thumbnail is { } tu && App.Services.Screenshots.TryGet(tu) is { } cachedThumb && item.Thumb is null)
                {
                    var quick = Art.Load(cachedThumb, 480);
                    if (quick is not null) dispatcher?.BeginInvoke(() => { if (item.Thumb is null) item.Thumb = quick; });
                }
                var full = await App.Services.Screenshots.GetAsync(img.Url);
                string? path = full ?? (img.Thumbnail is { } t ? await App.Services.Screenshots.GetAsync(t) : null);
                var size = Art.PixelSize(path);
                int decode = Math.Min(ShotItem.TileDecodeWidth, size?.Width ?? ShotItem.TileDecodeWidth);
                var bmp = Art.Load(path, decode);
                if (bmp is null) return;
                item.Decoded = $"{(full is null ? "thumbnail" : "full")} {size?.Width}x{size?.Height}, decoded {bmp.PixelWidth}x{bmp.PixelHeight}";
                Core.Log.Info($"Gallery tile VNDB {item.Index + 1} for '{Title}': {item.Decoded}");
                dispatcher?.BeginInvoke(() => item.Thumb = bmp);
            });
        }
    }

    public string? OriginalTitle => Model.Vndb?.OriginalTitle is { Length: > 0 } o && o != Title ? o : null;
    public bool HasOriginalTitle => OriginalTitle is not null;
    public string? Released => Model.Vndb?.Released;

    /// <summary>Language chips: the per-edition override when set, otherwise VNDB's (release or work level).</summary>
    public IReadOnlyList<string> Languages =>
        Model.LanguageOverride is { Count: > 0 } o ? o.Select(LanguageNames.Display).ToList()
        : Model.Vndb?.Languages.Select(l => LanguageNames.Display(l.Code) + (l.Mtl ? " (MTL)" : "")).ToList() ?? new List<string>();
    public bool HasLanguages => Languages.Count > 0 || HasLanguageNote;
    public string LanguagesCaption =>
        Model.LanguageOverride is { Count: > 0 } ? "Set for this edition"
        : Model.Vndb is { LanguagesFromRelease: true } ? $"From VNDB release {Model.VndbReleaseId}"
        : Model.Vndb is { Languages.Count: > 0 } ? "Work-level availability on VNDB (not specific to this edition)"
        : "";
    public bool HasLanguagesCaption => LanguagesCaption.Length > 0;
    public string? LanguageNote => Model.LanguageNote;
    public bool HasLanguageNote => !string.IsNullOrWhiteSpace(Model.LanguageNote);
    public string? VndbUrl => Model.VndbReleaseId is { } r ? VndbUrls.Page(r) : Model.VndbId is { } v ? VndbUrls.Page(v) : null;
    public string VndbLinkText => Model.VndbId is null ? "" : $"vndb.org/{Model.VndbId}{(Model.VndbReleaseId is null ? "" : $" · {Model.VndbReleaseId}")}";
    public bool HasVndb => Model.VndbId is not null;
    public DateTime? LastPlayedUtc => Model.LastPlayedUtc;
    /// <summary>Sort key for Continue Playing (most recent first); never-played sorts last.</summary>
    public DateTime LastPlayedSort => Model.LastPlayedUtc ?? DateTime.MinValue;
    public bool HasBeenPlayed => Model.LastPlayedUtc is not null;
    public string LastPlayedText => Model.LastPlayedUtc is DateTime lp ? $"Played {RelativeTime.Format(lp, DateTime.UtcNow)}" : "Not played yet";
    /// <summary>Edition and source, without repeating "Steam · Steam".</summary>
    public string EditionSourceText => HasEdition && !string.Equals(Edition, SourceLabel, StringComparison.OrdinalIgnoreCase) ? $"{Edition} · {SourceLabel}" : SourceLabel;
    /// <summary>Second line under a poster: edition, plus when it was last played.</summary>
    public string CardMeta
    {
        get
        {
            string ed = HasEdition ? Edition : SourceLabel;
            return Model.LastPlayedUtc is DateTime lp ? $"{ed} · {RelativeTime.Format(lp, DateTime.UtcNow)}" : ed;
        }
    }
    public string ControllerShort => IsSteam
        ? (Model.SteamControllerMode == SteamControllerMode.VnLibrary ? "VN Library mapping" : "Steam Input")
        : Model.RemapperEnabled ? "VN Library mapping" : "Remapper off";

    /// <summary>Called every minute so "5 min ago" labels stay current.</summary>
    public void RefreshTimes() { Raise(nameof(PlayInfoText)); Raise(nameof(CoverPlayText)); Raise(nameof(CoverPlayDisplayText)); Raise(nameof(HasCoverPlayText)); Raise(nameof(PlaySourceText)); Raise(nameof(PlayInfoTooltip));
        Raise(nameof(PlayedText)); Raise(nameof(HasPlayedText)); Raise(nameof(HasLastPlayed)); Raise(nameof(PlayFromSteam)); Raise(nameof(HasPlayInfo)); Raise(nameof(LastPlayedText)); Raise(nameof(CardMeta)); Raise(nameof(LastPlayedLong)); Raise(nameof(ContinueMeta)); Raise(nameof(RecentMeta)); }

    public bool IsSteam => Model.Source == EntrySource.Steam;
    public bool IsLocal => Model.Source == EntrySource.Local;
    public string SourceLabel => NoCopy ? "Not installed" : IsSteam ? "Steam" : "Local";
    public string? AppIdLabel => IsSteam && Model.SteamAppId is int id ? $"AppID {id}" : null;
    /// <summary>Controller mode shown on the detail card.</summary>
    public string RemapperLabel => IsSteam
        ? (Model.SteamControllerMode == SteamControllerMode.VnLibrary ? "Controller: VN Library" : "Controller: Steam Input")
        : Model.RemapperEnabled ? "Controller: VN Library" : "Controller: remapper off";

    /// <summary>VNDB card: the linked work's title (shown even when the library title differs).</summary>
    public string? VndbTitle => Model.Vndb?.Title is { Length: > 0 } t ? t : Model.VndbId;
    public string? VndbOriginalTitle => Model.Vndb?.OriginalTitle is { Length: > 0 } o && o != VndbTitle ? o : null;
    public IReadOnlyList<DetailRow> VndbFacts
    {
        get
        {
            var rows = new List<DetailRow>();
            if (Model.Vndb is not { } d) return rows;
            if (d.Released is { Length: > 0 } r) rows.Add(new("Released", r));
            rows.Add(new("Release", Model.VndbReleaseId is { } rid ? (d.ReleaseTitle is { Length: > 0 } rt && rt != d.Title ? $"{rt} ({rid})" : rid) : "Work only (no release chosen)"));
            rows.Add(new("Entry", Model.VndbId ?? ""));
            if (d.FetchedUtc != default) rows.Add(new("Cached", d.FetchedUtc.ToLocalTime().ToString("d")));
            return rows;
        }
    }

    /// <summary>Banner framing as shown: the edition's Fit/Fill and focus, or plain centred fill for a cover-derived banner.</summary>
    public ArtFraming? BannerDisplayFraming => BannerFromCover ? null : Model.BannerFraming;
    public bool BannerIsFit => !BannerFromCover && Model.BannerFraming?.Fit == ArtFit.Fit;

    private ImageSource? _cover;
    /// <summary>
    /// v1.57 v1.56 decoded every cover AND every banner (1600 px) and rendered two placeholder bitmaps per title (kept for good) up
    /// front: about 4 GB of private bytes with 400 titles. Now covers decode in the background as before (same size, crop and edge
    /// trim, so a shown cover looks exactly the same), banners only on demand and placeholders only for titles without a cover.
    /// </summary>
    public ImageSource? Cover { get { EnsureArt(cover: true); return _cover; } private set { if (Set(ref _cover, value)) Raise(nameof(HasRealCover)); } }
    /// <summary>v1.48 a cover of the game's own (not the placeholder): TV Details shows it beside the title.</summary>
    public bool HasRealCover { get { EnsureArt(cover: true); return _cover is not null && !ReferenceEquals(_cover, _coverPlaceholder); } }
    private ImageSource? _coverPlaceholder;
    /// <summary>v1.25: the cover is the generated title placeholder (no artwork file yet).</summary>
    public bool CoverIsPlaceholder { get { EnsureArt(cover: true); return _cover is not null && ReferenceEquals(_cover, _coverPlaceholder); } }
    private ImageSource? _banner;
    /// <summary>v1.57 decoded only when something asks for it (nothing in the current UI does: the featured art has its own path).</summary>
    public ImageSource? Banner { get { EnsureArt(cover: false); return _banner; } private set => Set(ref _banner, value); }
    // covers are still decoded for every title in the background (many views read Cover once and expect it to arrive); banners only on demand
    private bool _coverWanted = true, _bannerWanted;
    internal ImageSource? CoverIfLoaded => _cover; // v1.57 measurement (never starts a decode)

    /// <summary>v1.57 the first read of <see cref="Cover"/> / <see cref="Banner"/> starts that picture's decode (off the UI thread).</summary>
    private void EnsureArt(bool cover)
    {
        if (cover ? _coverWanted : _bannerWanted) return;
        if (cover) _coverWanted = true; else _bannerWanted = true;
        LoadArt();
    }
    /// <summary>True when the banner is derived from the cover (shown blurred).</summary>
    private bool _bannerFromCover;
    public bool BannerFromCover
    {
        get => _bannerFromCover;
        private set { if (Set(ref _bannerFromCover, value)) { Raise(nameof(BannerDisplayFraming)); Raise(nameof(BannerIsFit)); } }
    }

    private bool _isCurrent;
    /// <summary>This edition is the selected one (v1.10). Drives the poster outline, so the ring never stays on a different cover when the selection is hidden by a filter.</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    private bool _isRunning;
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }
    private bool _remapperRunning;
    public bool RemapperRunning { get => _remapperRunning; set => Set(ref _remapperRunning, value); }
    private string _sessionText = "";
    public string SessionText { get => _sessionText; set => Set(ref _sessionText, value); }

    public IReadOnlyList<DetailRow> Details
    {
        get
        {
            var rows = new List<DetailRow>();
            if (IsSteam)
            {
                if (Model.SteamAppId is int appId) rows.Add(new("AppID", appId.ToString()));
                rows.Add(new("Launch", Model.SteamAppId is int id ? $"Through Steam (steam://run/{id})" : "Through Steam"));
                if (!string.IsNullOrWhiteSpace(Model.SteamInstallDir)) rows.Add(new("Install folder", Model.SteamInstallDir!));
                rows.Add(new("Controller", Model.SteamControllerMode == SteamControllerMode.VnLibrary
                    ? $"VN Library remapper{(Model.SteamInputDisabledConfirmed ? " (Steam Input disabled for this game: confirmed)" : " (asks you to disable Steam Input on first launch)")}"
                    : "Steam Input"));
                if (!string.IsNullOrWhiteSpace(Model.TrackedExeOverride)) rows.Add(new("Game executable", Model.TrackedExeOverride!));
            }
            else
            {
                rows.Add(new("Executable", Model.ExePath ?? "—"));
                rows.Add(new("Working folder", string.IsNullOrWhiteSpace(Model.WorkingDirectory) ? $"{Model.EffectiveWorkingDirectory} (default)" : Model.WorkingDirectory!));
                if (!string.IsNullOrWhiteSpace(Model.Arguments)) rows.Add(new("Arguments", Model.Arguments!));
                if (!string.IsNullOrWhiteSpace(Model.TrackedExeOverride)) rows.Add(new("Also tracks", Model.TrackedExeOverride!));
            }
            if (Released is not null) rows.Add(new("Released", Released));
            if (Model.VndbId is not null) rows.Add(new("VNDB", $"{Model.VndbId}{(Model.VndbReleaseId is null ? " (work only)" : $" · release {Model.VndbReleaseId}")}{(Model.Vndb is { } d && d.FetchedUtc != default ? $" · cached {d.FetchedUtc.ToLocalTime():d}" : "")}"));
            rows.Add(new("Last played", Model.LastPlayedUtc is DateTime lp ? lp.ToLocalTime().ToString("g") : "Never"));
            rows.Add(new("Play time", Model.PlayTimeSeconds is long s && s > 0 ? $"{PlayTimeText.Duration(TimeSpan.FromSeconds(s))} (confirmed sessions since v1.4)" : "Not measured yet (timed from v1.4)"));
            rows.Add(new("Added", Model.AddedUtc.ToLocalTime().ToString("d")));
            return rows;
        }
    }

    public void Update(LibraryEntry model)
    {
        Model = model;
        Refresh();
    }

    public void Refresh()
    {
        Raise(nameof(Title)); Raise(nameof(Edition)); Raise(nameof(HasEdition)); Raise(nameof(Description)); Raise(nameof(HasDescription)); Raise(nameof(IsLongDescription));
        Raise(nameof(IsSteam)); Raise(nameof(IsLocal)); Raise(nameof(SourceLabel)); Raise(nameof(AppIdLabel)); Raise(nameof(RemapperLabel));
        Raise(nameof(Details));
        foreach (var n in new[] { nameof(DescriptionFromVndb), nameof(OriginalTitle), nameof(HasOriginalTitle), nameof(Released), nameof(Languages), nameof(HasLanguages),
                                  nameof(LanguagesCaption), nameof(HasLanguagesCaption), nameof(LanguageNote), nameof(HasLanguageNote), nameof(VndbUrl), nameof(VndbLinkText), nameof(HasVndb),
                                  nameof(VndbTitle), nameof(VndbOriginalTitle), nameof(VndbFacts), nameof(BannerDisplayFraming), nameof(BannerIsFit),
                                  nameof(LastPlayedUtc), nameof(LastPlayedSort), nameof(HasBeenPlayed), nameof(LastPlayedText), nameof(EditionSourceText), nameof(CardMeta), nameof(ControllerShort),
                                  nameof(EditionSubtitle), nameof(HasEditionSubtitle), nameof(PlayedText), nameof(HasPlayedText), nameof(LastPlayedLong), nameof(HasLastPlayed),
                                  nameof(HasPlayLineSeparator), nameof(HasPlayLine), nameof(LastPlayedExact), nameof(ContinueMeta), nameof(LanguagesLine), nameof(HasLanguagesLine), nameof(LanguagesLabel), nameof(LanguagesPrefix), nameof(WorkLanguagesLead), nameof(WorkLanguagesRest), nameof(HasWorkLanguages), nameof(WorkLanguagesPrefix), nameof(EditionLanguages), nameof(HasEditionLanguages),
                                  nameof(IsFavorite), nameof(IsDemo), nameof(IsPinned), nameof(Status), nameof(HasStatus), nameof(StatusText), nameof(ShelfMeta), nameof(HasShelfMeta), nameof(ShelfTooltip),
                                  nameof(StatusLabel), nameof(ReadingNote), nameof(HasNote), nameof(NoteActionText), nameof(RecentMeta),
                                  nameof(PlatformText), nameof(EditionIsGeneric), nameof(DetailsEditionText), nameof(DetailsEditionLineBesidePill), nameof(PlayInfoText), nameof(HasPlayInfo),
                                  nameof(CoverPlayText), nameof(CoverPlayDisplayText), nameof(HasCoverPlayText), nameof(PlaySourceText), nameof(PlayInfoTooltip), nameof(PlayFromSteam),
                                  nameof(EditionCue), nameof(HasEditionCue), nameof(NoCopy), nameof(HasCopy), nameof(PlayLabel), nameof(PlatformText) })
            Raise(n);
        if (!ReferenceEquals(_galleryFrom, Model.Vndb))
        {
            _galleryFrom = Model.Vndb;
            _gallery = null; _shotThumbs = null; _shotsRequested = false;
            Raise(nameof(Gallery)); Raise(nameof(HasScreenshots)); Raise(nameof(ShotThumbs));
        }
        LoadArt();
    }

    private int _artVersion;
    private VndbDetails? _galleryFrom;

    internal void RefreshArtwork() => LoadArt();

    private void LoadArt()
    {
        if (!_coverWanted && !_bannerWanted) return; // v1.57 nothing shown it yet: decoded on first use (EnsureArt)
        var paths = App.Services.Paths;
        var model = Model;
        var coverPath = paths.ResolveArt(model.EffectiveCoverFile);
        var bannerPath = _bannerWanted ? paths.ResolveArt(model.BannerFile) : null;
        var title = Title; var edition = Edition;
        bool wantCover = _coverWanted, wantBanner = _bannerWanted;
        int version = ++_artVersion;

        // v1.57 a placeholder only where it is shown: a title without a cover file (generated once, then cached), or while the first
        // decode of a cover is running (no placeholder: the card's own title shows for that moment instead of a rendered bitmap).
        if (wantCover && coverPath is null) { _coverPlaceholder = Art.CoverPlaceholder(title, edition); Cover = _coverPlaceholder; }
        if (wantBanner && bannerPath is null && coverPath is null) { Banner = Art.BannerPlaceholder(title, edition); BannerFromCover = false; }
        if (coverPath is null && bannerPath is null) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return; // shutting down
        Task.Run(() =>
        {
            var cover = coverPath is null ? null
                : model.CoverFraming is { } cf && model.CoverFile is not null ? Art.LoadPosterCrop(coverPath, cf, 600) ?? Art.LoadCover(coverPath, 600) : Art.LoadCover(coverPath, 600); // v1.53 the framed poster
            var banner = wantBanner ? Art.Load(bannerPath, 1600) : null;
            dispatcher.BeginInvoke(() =>
            {
                if (version != _artVersion) return;
                if (wantCover)
                {
                    if (cover is null) _coverPlaceholder = Art.CoverPlaceholder(title, edition);
                    Cover = cover ?? _coverPlaceholder;
                }
                if (!wantBanner) return;
                if (banner is not null) { Banner = banner; BannerFromCover = false; }
                else if (cover is not null) { Banner = cover; BannerFromCover = true; }
                else { Banner = Art.BannerPlaceholder(title, edition); BannerFromCover = false; }
            });
        });
    }
}

/// <summary>Rail destinations that change the center column. Settings opens its own window.</summary>
public enum LibraryPage { Library, Continue, WantToRead }

/// <summary>v1.45 the shown shelf's entries; <see cref="ReplaceAll"/> swaps shelves with one Reset instead of an event per item.</summary>
public sealed class EntryCollection : ObservableCollection<EntryViewModel>
{
    public void ReplaceAll(IEnumerable<EntryViewModel> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
    }
}

public sealed class MainViewModel : ObservableObject
{
    public EntryCollection Entries { get; } = new();
    public ICollectionView View { get; }
    /// <summary>v1.15 Continue tab: up to five recently played editions, newest first (see <see cref="RecentPlays"/>).</summary>
    public ObservableCollection<EntryViewModel> Recent { get; } = new();

    public MainViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Entries);
        View.Filter = o => o is EntryViewModel e && Matches(e);
        if (View is ICollectionViewLiveShaping live)
        {
            if (live.CanChangeLiveSorting)
            {
                live.LiveSortingProperties.Add(nameof(EntryViewModel.Title));
                live.LiveSortingProperties.Add(nameof(EntryViewModel.Edition));
                live.LiveSortingProperties.Add(nameof(EntryViewModel.LastPlayedSort));
                live.LiveSortingProperties.Add(nameof(EntryViewModel.IsPinned));
                live.IsLiveSorting = true;
            }
            if (live.CanChangeLiveFiltering)
            {
                live.LiveFilteringProperties.Add(nameof(EntryViewModel.HasBeenPlayed));
                live.LiveFilteringProperties.Add(nameof(EntryViewModel.IsFavorite));
                live.LiveFilteringProperties.Add(nameof(EntryViewModel.Status));
                live.IsLiveFiltering = true;
            }
        }
        ApplySort();
        Entries.CollectionChanged += (_, _) => { Raise(nameof(IsEmpty)); Raise(nameof(ShowEmptyHero)); UpdateFeatured(); UpdateSharedTitles(); };
    }

    /// <summary>v1.19: mark editions whose title another edition shares (their covers show a platform cue).</summary>
    public void UpdateSharedTitles()
    {
        var counts = Entries.GroupBy(e => e.Title.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries) e.TitleShared = counts.TryGetValue(e.Title.Trim(), out var n) && n > 1;
    }

    /// <summary>The Library shelf (v1.15: the Continue tab has its own recent list, so the shelf no longer depends on the page).</summary>
    private bool Matches(EntryViewModel e)
    {
        if (!_filter.Matches(e.Model, TagsOf)) return false; // v1.26: with personal tags
        if (_activeCollection is Guid c && !InCollection(c, e)) return false; // v1.19 (v1.25: or a smart collection's rule)
        if (e.Model.HiddenInLibrary && _activeCollection is null && string.IsNullOrWhiteSpace(SearchText)) return false; // v1.83 Hide from Library
        return LibrarySearch.Matches(e.Model, SearchText);
    }

    // ---------- v1.19 collections ----------

    public CollectionSet Collections { get; private set; } = new();
    private Guid? _activeCollection;

    /// <summary>v1.25: a manual collection's list, or a smart collection's rule (computed now, so it follows every change).
    /// v1.26: or a user smart collection's rule (the same filter the Library uses, personal tags included).</summary>
    public bool InCollection(Guid id, EntryViewModel e) =>
        SmartCollections.Get(id) is { } s ? s.Match(e.Model, DateTime.UtcNow)
        : SmartRules.Get(id) is { } r ? r.Filter.Matches(e.Model, TagsOf)
        : Collections.Contains(id, e.Id);

    /// <summary>v1.25: games shown by a collection (manual or smart), in library order.</summary>
    public int CollectionCount(Guid id) => Entries.Count(e => InCollection(id, e));

    private bool KnownCollection(Guid id) => Collections.Get(id) is not null || SmartCollections.IsSmart(id) || SmartRules.Get(id) is not null;

    public void LoadCollections(CollectionSet set, Guid? active)
    {
        Collections = set;
        _activeCollection = active is Guid a && KnownCollection(a) ? a : null;
        RaiseCollection();
    }

    // ---------- v1.26 personal tags, saved filters, user smart collections ----------

    public TagSet Tags { get; private set; } = new();
    public NamedFilterSet SavedFilters { get; private set; } = new("Saved filter");
    public NamedFilterSet SmartRules { get; private set; } = new("Smart collection");

    public IReadOnlySet<Guid> TagsOf(Guid entryId) => Tags.IdsOf(entryId);
    public string? TagName(Guid id) => Tags.Get(id)?.Name;

    public void LoadPersonal(TagSet tags, NamedFilterSet saved, NamedFilterSet smart, Guid? activeCollection)
    {
        Tags = tags; SavedFilters = saved; SmartRules = smart;
        if (activeCollection is Guid a && smart.Get(a) is not null) _activeCollection = a; // a user smart collection shown at exit
        RefreshPersonal();
    }

    /// <summary>After a tag, a rule or a game's tags changed: membership, counts and labels follow at once.</summary>
    public void RefreshPersonal()
    {
        foreach (var e in Entries) e.PersonalTags = Tags.Label(e.Id);
        if (_activeCollection is Guid g && !KnownCollection(g)) _activeCollection = null;
        RaiseCollection();
        Raise(nameof(FilterLabel)); Raise(nameof(HasActiveFilter)); Raise(nameof(ShowClearFilter));
    }

    /// <summary>The saved filter the shelf filter came from (kept while it still matches it exactly).</summary>
    public Guid? ActiveSavedFilterId
    {
        get => SavedFilters.Get(_savedFilterId) is { } f && f.Filter.SameAs(_filter) ? _savedFilterId : null;
        set { _savedFilterId = value; Raise(nameof(FilterLabel)); }
    }
    private Guid? _savedFilterId;

    /// <summary>The collection the shelf shows (null = all games). Works together with the search and the status filter.</summary>
    public Guid? ActiveCollectionId
    {
        get => _activeCollection;
        set
        {
            var v = value is Guid g && KnownCollection(g) ? value : null;
            if (_activeCollection == v) return;
            _activeCollection = v;
            RaiseCollection();
        }
    }

    public void RaiseCollection()
    {
        View.Refresh();
        RaiseCounts();
        Raise(nameof(ActiveCollectionId)); Raise(nameof(HasActiveCollection)); Raise(nameof(CollectionLabel)); Raise(nameof(CollectionButtonLabel));
    }

    public bool HasActiveCollection => _activeCollection is not null;
    /// <summary>v1.65 Game Shelf is shown: built-in smart collections use game wording (Playing).</summary>
    public Func<bool> GamesWording { get; set; } = () => false;
    public string CollectionLabel => _activeCollection is Guid g ? (SmartCollections.Get(g, GamesWording())?.Name ?? SmartRules.Get(g)?.Name ?? Collections.Get(g)?.Name ?? "All games") : "All games";
    /// <summary>v1.22: the toolbar button says what it is ("Collections: All games") and which collection is shown.</summary>
    public string CollectionButtonLabel => HasActiveCollection ? $"My Collections · {CollectionLabel}" : "My Collections"; // v1.24

    private LibraryFilter _filter = LibraryFilter.None;
    /// <summary>Favorites / reading-status filter for the shelf (not saved; cleared with one click).</summary>
    public LibraryFilter Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value ?? LibraryFilter.None)) return;
            View.Refresh();
            RaiseCounts();
            Raise(nameof(HasActiveFilter)); Raise(nameof(FilterLabel)); Raise(nameof(ShowClearFilter));
            Raise(nameof(HasStatusFilter)); Raise(nameof(StatusFilterLabel)); Raise(nameof(StatusFilterIcon));
            Raise(nameof(StatusFilterIconVisible)); Raise(nameof(StatusFilterIconHidden));
        }
    }

    // v1.17 status picker beside search (Desktop and TV): All, one status, or No status; works together with the search.
    public bool HasStatusFilter => _filter.HasStatusFilter;
    public string StatusFilterLabel => _filter.StatusLabel;
    /// <summary>The picked status's icon (null for All, No status, or several statuses).</summary>
    public ReadingStatus? StatusFilterIcon => _filter.StatusPick is { IsAll: false, Status: { } s } ? s : null;
    public bool StatusFilterIconVisible => StatusFilterIcon is not null;
    public bool StatusFilterIconHidden => StatusFilterIcon is null;
    public bool HasActiveFilter => _filter.IsActive;
    /// <summary>Filters belong to the Library shelf; the Continue tab doesn't show them.</summary>
    public bool ShowClearFilter => _filter.IsActive && Page == LibraryPage.Library;
    public string FilterLabel => !_filter.IsActive ? "Filter"
        : SavedFilters.Get(ActiveSavedFilterId) is { } saved ? $"{saved.Name}: {_filter.Describe(TagName)}" // v1.26: which saved filter is on
        : _filter.Describe(TagName);

    private void ApplySort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            // Library: pinned first (true sorts after false, hence descending), then the chosen order.
            View.SortDescriptions.Add(new SortDescription(nameof(EntryViewModel.IsPinned), ListSortDirection.Descending));
            if (_sort == LibrarySort.LastPlayed)
                View.SortDescriptions.Add(new SortDescription(nameof(EntryViewModel.LastPlayedSort), ListSortDirection.Descending));
            View.SortDescriptions.Add(new SortDescription(nameof(EntryViewModel.Title), ListSortDirection.Ascending));
            View.SortDescriptions.Add(new SortDescription(nameof(EntryViewModel.Edition), ListSortDirection.Ascending));
        }
    }

    private LibrarySort _sort = LibrarySort.Title;
    /// <summary>v1.13 Library order (saved): Title or Last played. Pinned editions always come first.</summary>
    public LibrarySort Sort
    {
        get => _sort;
        set { if (Set(ref _sort, value)) { ApplySort(); Raise(nameof(SortLabel)); } }
    }
    public string SortLabel => _sort == LibrarySort.LastPlayed ? "Last played" : "Title";

    private LibraryPage _page = LibraryPage.Library;
    public LibraryPage Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            ApplySort();
            Raise(nameof(IsLibraryPage)); Raise(nameof(IsContinuePage)); Raise(nameof(IsWantPage)); Raise(nameof(ShowEntryHero)); Raise(nameof(ShowEmptyHero)); Raise(nameof(ShowEntryDetails)); Raise(nameof(PageTitle)); Raise(nameof(SectionTitle)); Raise(nameof(ShowContinueStrip)); Raise(nameof(ShowClearFilter));
            RaiseCounts();
        }
    }
    /// <summary>Two-way targets for the rail's radio buttons.</summary>
    public bool IsLibraryPage { get => Page == LibraryPage.Library; set { if (value) Page = LibraryPage.Library; } }
    public bool IsContinuePage { get => Page == LibraryPage.Continue; set { if (value) Page = LibraryPage.Continue; } }
    /// <summary>v1.23: Want to read is a page of the main window (no longer a separate screen).</summary>
    public bool IsWantPage { get => Page == LibraryPage.WantToRead; set { if (value) Page = LibraryPage.WantToRead; } }
    public string PageTitle => Page switch { LibraryPage.Continue => "Continue Playing", LibraryPage.WantToRead => "Want to read", _ => "Library" };
    public string SectionTitle => Page switch { LibraryPage.Continue => "Continue playing", LibraryPage.WantToRead => "Want to read", _ => "Library" };
    /// <summary>v1.23: the library banner and details belong to the Library and Continue pages; Want to read has its own.</summary>
    public bool ShowEntryHero => HasSelection && Page != LibraryPage.WantToRead;
    public bool ShowEmptyHero => IsEmpty && Page != LibraryPage.WantToRead;
    public bool ShowEntryDetails => HasSelection && Page != LibraryPage.WantToRead;

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) { View.Refresh(); UpdateRecent(); RaiseCounts(); Raise(nameof(ShowFeature)); Raise(nameof(ShowContinueStrip)); } }
    }

    private EntryViewModel? _featured;
    /// <summary>The Continue Playing edition (last successful launch). Independent of the selection.</summary>
    public EntryViewModel? Featured
    {
        get => _featured;
        private set { if (Set(ref _featured, value)) { Raise(nameof(HasFeatured)); Raise(nameof(ShowFeature)); Raise(nameof(ShowContinueStrip)); } }
    }
    public bool HasFeatured => _featured is not null;
    /// <summary>The feature is hidden without launch history and while searching (results come first).</summary>
    public bool ShowFeature => _featured is not null && string.IsNullOrWhiteSpace(SearchText);

    private bool _showContinueBanner = true;
    /// <summary>Saved setting: the slim Continue Playing banner under the featured artwork.</summary>
    public bool ShowContinueBanner
    {
        get => _showContinueBanner;
        set { if (Set(ref _showContinueBanner, value)) Raise(nameof(ShowContinueStrip)); }
    }
    private bool _continueStripFits = true;
    /// <summary>False while the window is too short for the banner, the artwork and the shelf together (set by the layout).</summary>
    public bool ContinueStripFits
    {
        get => _continueStripFits;
        set { if (Set(ref _continueStripFits, value)) Raise(nameof(ShowContinueStrip)); }
    }
    /// <summary>The banner shows when enabled, something has been played, on the Library page, not while searching, and when it fits.</summary>
    public bool WantsContinueStrip => _showContinueBanner && ShowFeature && Page == LibraryPage.Library;
    public bool ShowContinueStrip => WantsContinueStrip && _continueStripFits;

    public void UpdateFeatured()
    {
        var pick = ContinuePlaying.Pick(Entries.Select(e => e.Model));
        Featured = pick is null ? null : Entries.FirstOrDefault(e => e.Id == pick.Id);
        UpdateRecent();
        RaiseCounts();
    }

    /// <summary>Rebuild the Continue list when its order or members changed (a confirmed launch moves an entry to the top).</summary>
    public void UpdateRecent()
    {
        var picks = RecentPlays.Pick(Entries.Where(e => LibrarySearch.Matches(e.Model, SearchText)).Select(e => e.Model))
            .Select(m => Entries.First(e => e.Id == m.Id)).ToList();
        if (picks.SequenceEqual(Recent)) return;
        RecentChanging?.Invoke();
        Recent.Clear();
        foreach (var e in picks) Recent.Add(e);
        Raise(nameof(HasRecent));
        RecentChanged?.Invoke();
    }
    /// <summary>v1.18 Play Next rows (Continue page, Desktop and TV), in queue order.</summary>
    public ObservableCollection<PlayNextRowViewModel> PlayNext { get; } = new();
    public bool HasPlayNext => PlayNext.Count > 0;
    public bool PlayNextEmpty => PlayNext.Count == 0;
    public string PlayNextCountText => PlayNext.Count switch
    {
        0 => "",
        1 => "1 game queued",
        var n => $"{n} games queued",
    };
    public void RaisePlayNext() { Raise(nameof(HasPlayNext)); Raise(nameof(PlayNextEmpty)); Raise(nameof(PlayNextCountText)); }

    /// <summary>Raised around a rebuild of the Continue list (the window keeps controller focus on the same game).</summary>
    public event Action? RecentChanging, RecentChanged;
    public bool HasRecent => Recent.Count > 0;

    /// <summary>Call after an edition's data changed (played, edited) so filters, sorting and counts follow.</summary>
    public void OnEntryChanged()
    {
        UpdateSharedTitles();
        View.Refresh();
        UpdateFeatured();
        EntryDataChanged?.Invoke();
    }

    /// <summary>v1.16: an edition's data changed (TV Mode rebuilds its own lists, which ignore the search and filter).</summary>
    public event Action? EntryDataChanged;

    private void RaiseCounts()
    {
        Raise(nameof(CountText)); Raise(nameof(NoResults)); Raise(nameof(NoResultsText)); Raise(nameof(PlayedCount)); Raise(nameof(ContinueEmpty));
        Raise(nameof(LibraryCountBadge)); Raise(nameof(ContinueCountBadge)); Raise(nameof(ContinueEmptyTitle)); Raise(nameof(ContinueEmptyText));
    }

    public bool IsEmpty => Entries.Count == 0;
    private string _wantCountText = "";
    /// <summary>v1.23: "3 saved" on the Want to read page (set by the window).</summary>
    public string WantCountText { get => _wantCountText; set { if (Set(ref _wantCountText, value)) Raise(nameof(CountText)); } }
    public bool NoResults => !IsEmpty && Page == LibraryPage.Library && View.IsEmpty;
    public string NoResultsText => HasActiveCollection && !HasActiveFilter && string.IsNullOrWhiteSpace(SearchText)
        ? $"“{CollectionLabel}” is empty. Add games from their menu (Collections)."
        : HasActiveFilter && string.IsNullOrWhiteSpace(SearchText) ? "No editions match the current filter."
        : HasActiveFilter ? "No editions match your search and filter." : "No editions match your search.";
    public int PlayedCount => Entries.Count(e => e.HasBeenPlayed);
    public string LibraryCountBadge => Entries.Count.ToString();
    public string ContinueCountBadge => PlayedCount.ToString();
    /// <summary>Continue tab with nothing to show: nothing launched yet, or nothing played matches the search.</summary>
    public bool ContinueEmpty => Page == LibraryPage.Continue && !IsEmpty && Recent.Count == 0;
    public string ContinueEmptyTitle => PlayedCount == 0 ? "Nothing played yet" : "No recent games match your search";
    public string ContinueEmptyText => PlayedCount == 0 ? "Launch a novel from the Library and it will wait for you here." : "Clear the search to see your five most recent games.";
    public string CountText
    {
        get
        {
            if (Page == LibraryPage.WantToRead) return WantCountText;
            if (Page == LibraryPage.Continue)
                return Recent.Count == 0 ? "" : PlayedCount > Recent.Count ? $"{Recent.Count} most recent of {PlayedCount} played" : $"{Recent.Count} recent";
            int shown = View.Cast<object>().Count();
            int total = Entries.Count;
            string noun = total == 1 ? "edition" : "editions";
            return shown == total ? $"{total} {noun}" : $"{shown} of {total}";
        }
    }

    private EntryViewModel? _selected;
    public EntryViewModel? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) { Raise(nameof(HasSelection)); Raise(nameof(ShowEntryHero)); Raise(nameof(ShowEntryDetails)); } }
    }
    public bool HasSelection => _selected is not null;

    private double _posterWidth = AppSettings.DefaultPosterWidth;
    /// <summary>Poster width in the grid (saved in settings).</summary>
    public double PosterWidth
    {
        get => _posterWidth;
        set => Set(ref _posterWidth, Math.Clamp(Math.Round(value), AppSettings.MinPosterWidth, AppSettings.MaxPosterWidth));
    }

    private double _shelfPosterWidth = AppSettings.DefaultPosterWidth;
    /// <summary>Poster width actually used on the shelf: the saved size, reduced only when the window is too short for it.</summary>
    public double ShelfPosterWidth { get => _shelfPosterWidth; set => Set(ref _shelfPosterWidth, value); }

    private bool _tiltEnabled = true;
    public bool TiltEnabled { get => _tiltEnabled; set => Set(ref _tiltEnabled, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }
    private bool _statusIsError;
    public bool StatusIsError { get => _statusIsError; set => Set(ref _statusIsError, value); }

    public void SetStatus(string text, bool error = false) { Status = text; StatusIsError = error; }
}
