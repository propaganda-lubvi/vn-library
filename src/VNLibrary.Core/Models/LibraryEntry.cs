using VNLibrary.Core.Vndb;

namespace VNLibrary.Core.Models;

public enum EntrySource { Local, Steam }

/// <summary>
/// Optional, manual reading status (v1.5; v1.15 set: Reading, On hold, Finished, Plan to read). Independent of launch history,
/// pinning and sorting: launching or closing a game never changes it. Stored with the v1.5 names (Plan to read = "NotStarted",
/// Finished = "Completed") so files stay readable by older versions; see <see cref="ReadingStatusJson"/>.
/// </summary>
public enum ReadingStatus { PlanToRead = 0, Reading = 1, OnHold = 2, Finished = 3 }

/// <summary>Where an edition's banner came from (v1.10). Explicit choices are shown even when small or 4:3.</summary>
public enum BannerOrigin
{
    /// <summary>Imported automatically from Steam's library artwork.</summary>
    Steam = 0,
    /// <summary>An image the user chose in the artwork editor.</summary>
    Custom = 1,
    /// <summary>A screenshot the user set as the banner from the screenshot viewer.</summary>
    Screenshot = 2,
}

/// <summary>Who handles the controller for a Steam edition. Stored per edition; changes apply on the next launch.</summary>
public enum SteamControllerMode
{
    /// <summary>Steam Input manages the controller; VN Library never opens it for the session (v1 behavior, default).</summary>
    SteamInput = 0,
    /// <summary>VN Library's remapper runs for the session. The user disables Steam Input for this game in Steam.</summary>
    VnLibrary = 1,
}

/// <summary>
/// One edition of a novel. Entries are keyed by <see cref="Id"/>, never by title, so two
/// entries may share a title while keeping independent editions, launch settings, art and profiles.
/// </summary>
public sealed class LibraryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Edition { get; set; } = "";
    public string Description { get; set; } = "";
    public EntrySource Source { get; set; }

    // Steam editions
    public int? SteamAppId { get; set; }
    public string? SteamInstallDir { get; set; }
    public bool SteamOwnershipLinked { get; set; }
    public string? SteamLibraryPath { get; set; }
    public SteamControllerMode SteamControllerMode { get; set; } = SteamControllerMode.SteamInput;
    /// <summary>The user confirmed Steam Input is disabled for this game in Steam (asked before the first VN Library-mode launch).</summary>
    public bool SteamInputDisabledConfirmed { get; set; }

    // Local editions
    public string? ExePath { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? Arguments { get; set; }
    /// <summary>
    /// Local editions: optional executable (file name or full path) to track in addition to the launched process tree.
    /// Steam editions (VN Library mode): optional exact path of the game executable, for titles with a separate launcher.
    /// </summary>
    public string? TrackedExeOverride { get; set; }
    public bool RemapperEnabled { get; set; } = true;
    /// <summary>v1.82 local editions: an optional separate settings / configuration program (config.exe…) offered as Settings on Details.
    /// Play always starts <see cref="ExePath"/>; null = none.</summary>
    public string? SettingsExePath { get; set; }

    // Artwork, stored relative to the data folder. User-chosen art always wins over VNDB art.
    public string? CoverFile { get; set; }
    public string? BannerFile { get; set; }
    /// <summary>
    /// Where <see cref="BannerFile"/> came from. Null in files saved before v1.10: a local edition's banner can only have been
    /// chosen by the user, a Steam edition's is treated as Steam artwork (see <see cref="BannerIsExplicit"/>).
    /// </summary>
    public BannerOrigin? BannerOrigin { get; set; }
    /// <summary>User-selected full-window background (local image or a chosen VNDB screenshot).</summary>
    public string? BackgroundFile { get; set; }
    /// <summary>Fit/Fill and focus point for the detail-panel banner. Null = fill, centred.</summary>
    public ArtFraming? BannerFraming { get; set; }
    /// <summary>Focus point for the full-window background (always fills). Null = centred.</summary>
    public ArtFraming? BackgroundFraming { get; set; }
    /// <summary>v1.71 the framing of the automatic background (a banner or VNDB / Steam screenshot the scene picks itself), saved by Edit
    /// current wallpaper. It applies only while the same picture (<see cref="AutoArtFraming.Key"/>) is the automatic choice; no file changes.</summary>
    public AutoArtFraming? AutoBackgroundFraming { get; set; }
    /// <summary>v1.53 the poster's crop (2:3, from the poster editor) of <see cref="CoverFile"/>; null = the whole cover as before.</summary>
    public ArtFraming? CoverFraming { get; set; }

    // VNDB link. Work and release are stored separately; the release is optional.
    public string? VndbId { get; set; }
    public string? VndbReleaseId { get; set; }
    /// <summary>Cached VNDB metadata so details show offline. Refreshing replaces only this.</summary>
    public VndbDetails? Vndb { get; set; }
    /// <summary>v1.18 picker cache from VNDB (length, tags, all-release languages); see <see cref="VndbExtras"/>. Null = not fetched yet.</summary>
    public VndbExtras? VndbExtra { get; set; }
    /// <summary>Per-edition text languages (VNDB codes) replacing VNDB's, e.g. after a fan patch. Null = use VNDB.</summary>
    public List<string>? LanguageOverride { get; set; }
    /// <summary>Free-text note shown with the languages, e.g. "Russian fan patch".</summary>
    public string? LanguageNote { get; set; }

    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastPlayedUtc { get; set; }
    /// <summary>
    /// Total confirmed play time in seconds (v1.4+). Null = never measured (older launches weren't timed), so the UI omits it.
    /// Only sessions confirmed by process tracking or Steam's RunningAppID are added; see <see cref="PlaySessionClock"/>.
    /// </summary>
    public long? PlayTimeSeconds { get; set; }

    // v1.5 library organisation. All optional, so older files load unchanged.
    public bool Favorite { get; set; }
    /// <summary>v1.13: pinned editions stay first on the Library shelf, whatever the sort.</summary>
    public bool Pinned { get; set; }
    /// <summary>v1.83 Hide from Library: left out of the All games shelf; still shown inside collections, in search results and on Continue,
    /// where its Game menu (Organization) turns it back on.</summary>
    public bool HiddenInLibrary { get; set; }
    /// <summary>v1.83.1 Move to Want to read: the same record (same id, launch, settings, artwork, notes, play history) kept in library.json
    /// but out of every Library list while its work waits in Want to read; Add to Library there puts this record back. Null = in Library.</summary>
    public DateTime? ParkedInWantUtc { get; set; }
    /// <summary>Manual reading status; null = not set.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(ReadingStatusJson))]
    public ReadingStatus? ReadingStatus { get; set; }
    /// <summary>v1.15 "Where I left off": one short, optional, multiline note (chapter, route, save slot). Null = none.</summary>
    public string? ReadingNote { get; set; }
    /// <summary>
    /// v1.15: length in seconds of the session that started at <see cref="LastPlayedUtc"/>, once it was timed and counted.
    /// Null while that session runs, when it was too short to count, and for launches recorded before v1.15 (the UI then shows
    /// the time of the launch only, never an invented duration).
    /// </summary>
    public long? LastSessionSeconds { get; set; }
    /// <summary>The user's own alternative names ("Also known as"), searched like the title.</summary>
    public List<string>? Aliases { get; set; }
    /// <summary>The title the edition was first added with (Steam name, or the first saved title), so search still finds it after a rename.</summary>
    public string? ImportedTitle { get; set; }
    /// <summary>
    /// Capture screenshots with VN Library (hotkey / controller binding) for this edition. Null = default: on for standalone
    /// editions, off for Steam editions (which use Steam's own screenshot key).
    /// </summary>
    public bool? CaptureWithVnLibrary { get; set; }
    /// <summary>v1.39 demo or full game (see <see cref="DemoInfo"/>); null = not checked yet (treated as the full game).</summary>
    public DemoInfo? Demo { get; set; }

    /// <summary>v1.39 this edition is a demo: it keeps its own launch and play time but never counts as owning the full work.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDemo => Demo?.IsDemo ?? false;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectiveCapture => CaptureWithVnLibrary ?? Source == EntrySource.Local;

    public LibraryEntry Clone()
    {
        var c = (LibraryEntry)MemberwiseClone();
        c.LanguageOverride = LanguageOverride?.ToList(); // VndbDetails is immutable and may be shared
        c.Aliases = Aliases?.ToList();
        return c;
    }

    /// <summary>The user's description when set, otherwise VNDB's.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveDescription => !string.IsNullOrWhiteSpace(Description) ? Description : Vndb?.Description ?? "";

    /// <summary>The user's cover when set, otherwise the cached VNDB cover (data-relative path).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? EffectiveCoverFile => CoverFile ?? Vndb?.CoverFile;

    /// <summary>The banner was chosen by the user (not imported automatically), so the featured area shows it whatever its size or shape.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BannerIsExplicit => BannerFile is not null &&
        (BannerOrigin is Models.BannerOrigin.Custom or Models.BannerOrigin.Screenshot || (BannerOrigin is null && Source == EntrySource.Local));

    /// <summary>True when a launch of this edition starts VN Library's remapper.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesRemapper => Source == EntrySource.Steam ? SteamControllerMode == SteamControllerMode.VnLibrary : RemapperEnabled;

    public string EffectiveWorkingDirectory =>
        !string.IsNullOrWhiteSpace(WorkingDirectory) ? WorkingDirectory!
        : (Path.GetDirectoryName(ExePath ?? "") ?? "");
}

/// <summary>v1.19 edition wording.</summary>
public static class EditionLabels
{
    private static readonly string[] Generic = ["Steam", "Standalone", "Local", "Local copy", "Default", "PC"];

    /// <summary>True when the edition name only repeats the platform (or is empty), so it isn't worth a label under the cover.</summary>
    public static bool IsGeneric(string? edition) =>
        string.IsNullOrWhiteSpace(edition) || Generic.Any(g => string.Equals(g, edition.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>v1.71 a saved framing for one automatic background picture (Key: its VNDB screenshot URL, else its file name).</summary>
public sealed record AutoArtFraming(string Key, ArtFraming Framing);
