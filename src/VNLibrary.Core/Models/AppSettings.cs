namespace VNLibrary.Core.Models;

/// <summary>v1.13 Library shelf order. Pinned editions come first in both.</summary>
public enum LibrarySort { Title = 0, LastPlayed = 1 }

public sealed class AppSettings
{
    public bool TiltEnabled { get; set; } = true;
    /// <summary>Fade a background image (user-chosen, or a large landscape banner) behind the library for the selected edition.</summary>
    public bool BackgroundEnabled { get; set; } = true;
    /// <summary>Blur what shows through a transparent window (Windows 11 acrylic). Only applies when transparency is above 0%.</summary>
    public bool AcrylicEnabled { get; set; }
    /// <summary>
    /// v1.10 frosted glass: the selected novel's artwork, blurred and tinted, behind the library and details, with light glass
    /// highlights on the bars and a few controls. Drawn inside VN Library only; independent of <see cref="WindowTransparency"/>.
    /// </summary>
    public bool GlassEnabled { get; set; }
    /// <summary>Colours: the fixed warm theme, or a palette that follows the selected novel's artwork (v1.6).</summary>
    public AppThemeMode Theme { get; set; } = AppThemeMode.Warm;
    /// <summary>Show the slim Continue Playing banner under the featured artwork. Off reclaims its space.</summary>
    public bool ShowContinueBanner { get; set; } = true;
    /// <summary>Virtual-key code of the screenshot shortcut (F12 by default); 0 = disabled. Applies while a capture-enabled game is in front.</summary>
    public int ScreenshotKey { get; set; } = 0x7B;
    /// <summary>Short, quiet shutter sound after a successful VN Library screenshot (v1.7).</summary>
    public bool ShutterSound { get; set; } = true;
    /// <summary>Window transparency in percent (0 = solid). Null in settings saved before 1.2.</summary>
    public int? WindowTransparency { get; set; }
    /// <summary>Poster width in the library grid, in device-independent pixels.</summary>
    public double PosterWidth { get; set; } = DefaultPosterWidth;
    /// <summary>v1.13 Library shelf order (pinned first, then by title or by most recent launch).</summary>
    public LibrarySort LibrarySort { get; set; } = LibrarySort.Title;

    /// <summary>
    /// v1.11 Text size (Settings → Appearance), relative to the default size: 1.0 = default. Applied live, saved here.
    /// </summary>
    public double TextScale { get; set; } = 1.0;
    public const double MinTextScale = 0.9, MaxTextScale = 1.5;

    public const int MaxTransparency = 80;
    public const double MinPosterWidth = 110, MaxPosterWidth = 240, DefaultPosterWidth = 160;

    /// <summary>
    /// Transparency to apply. Settings from 1.1 had only the acrylic switch, which showed the desktop faintly (about 18%);
    /// that look is kept until the user moves the new slider.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveTransparency => Math.Clamp(WindowTransparency ?? (AcrylicEnabled ? 18 : 0), 0, MaxTransparency);

    [System.Text.Json.Serialization.JsonIgnore]
    public double EffectivePosterWidth => double.IsFinite(PosterWidth) ? Math.Clamp(PosterWidth, MinPosterWidth, MaxPosterWidth) : DefaultPosterWidth;
    /// <summary>
    /// v1.14: navigate VN Library with a controller (D-pad / left stick, A, B, X, LB/RB) while one of its windows is in front.
    /// The controller is read only then; once a game is in front VN Library lets go of it.
    /// </summary>
    public bool ControllerNavigation { get; set; } = true;
    /// <summary>
    /// v1.14 "Return to launcher when the game closes": after a confirmed game exit, bring VN Library back to the front with the
    /// same page, scroll position, selected game and focus (unless you're using another app).
    /// </summary>
    public bool ReturnToLauncherOnExit { get; set; } = true;
    /// <summary>
    /// v1.38 "Keep game windows in order": while a game started here runs, a game window that is drawn over VN Library (when
    /// VN Library is the active window) or stays always-on-top over the app you switched to is placed behind it. The game is
    /// never closed, resized or minimized. Off = VN Library never touches a game's window (preview sidecar only).
    /// </summary>
    public bool KeepGameWindowsInOrder { get; set; } = true;
    /// <summary>v1.24 TV Mode size of menus, panels and buttons: Compact, Default (the size TV Mode always had) or Large.</summary>
    public string TvUiSize { get; set; } = "Default";
    /// <summary>v1.24 TV Mode: A on a Library cover opens a small launch menu (Play, Newest save, Controller settings); off = A plays at once.</summary>
    public bool TvLaunchSheet { get; set; } = true;
    /// <summary>v1.25 TV Mode motion: Off, Subtle (default) or Full. Windows' reduced-motion setting takes precedence.</summary>
    public string TvMotion { get; set; } = Motion.Default;
    /// <summary>v1.28 TV Mode interface sounds (navigation, confirm, back, launch). Off by default, also for existing profiles.</summary>
    public bool TvSounds { get; set; }
    /// <summary>v1.28 volume of the TV interface sounds only (0–100); games and Windows are never changed.</summary>
    public int TvSoundVolume { get; set; } = DefaultTvSoundVolume;
    public const int DefaultTvSoundVolume = 50;
    /// <summary>v1.26 TV Mode accent (<see cref="TvAppearance.Accents"/>); "Theme" = the app's own accent.</summary>
    public string TvAccent { get; set; } = TvAppearance.ThemeAccent;
    /// <summary>v1.26 what fills TV Mode's background: Artwork (the selected game's, default), Image (<see cref="TvBackgroundImage"/>) or Theme.</summary>
    public string TvBackground { get; set; } = TvAppearance.BackgroundArtwork;
    public string? TvBackgroundImage { get; set; }
    /// <summary>
    /// v1.38 TV Mode "OLED Black": a true #000000 base with no wallpaper or full-screen gradient, white titles and focus
    /// outlines, neutral grey metadata; posters and screenshots keep their colours. Takes the place of <see cref="TvBackground"/>
    /// while on (that choice is kept for when it is switched off). Preview sidecar only.
    /// </summary>
    public bool TvOledBlack { get; set; }
    /// <summary>
    /// v1.61 TV Mode's theme beside <see cref="TvOledBlack"/>: "" = the Default look (or OLED Black when that is on), "Muted" = the
    /// dusk look (cool slate surfaces, underline tabs, local gradients behind text instead of a full-screen dim; wallpapers keep
    /// their colours). OLED Black wins when both are set. Preview sidecar only.
    /// </summary>
    /// <remarks>v1.63 Muted is the default: "" (fresh profiles, the old Default) shows Muted too, see <see cref="TvAppearance.EffectiveTheme"/>.</remarks>
    public string TvTheme { get; set; } = TvAppearance.ThemeMuted;
    /// <summary>
    /// v1.80 Menu › Theme: "Dark" (every existing look: Muted, OLED Black, muted TEST) or "Light" (the day look: pale surfaces, navy text,
    /// light shading over wallpapers; the Muted layouts). Applies to TV Mode and to the desktop windows that use the app theme.
    /// "" (a profile from before 1.80) = Dark. Preview sidecar only.
    /// </summary>
    public string ColorMode { get; set; } = TvAppearance.ModeDark;
    /// <summary>
    /// v1.61.2 TV Mode › Controller hints ("Show control guide"): the bottom A / X / B hint bar and the ≡ glyph beside the power button.
    /// Off by default (the bindings work the same either way); modes that need instructions (framing) keep their own. Preview sidecar only.
    /// </summary>
    public bool TvControlGuide { get; set; }
    /// <summary>v1.61.2 Wallpaper view: the neighbouring posters beside the selected one (off = the selected poster alone; Left / Right still move).</summary>
    public bool TvWallNeighbors { get; set; } = true;
    /// <summary>v1.61.3 the Wallpaper view pages shown as a single poster ("vn:Library", "games:Collections"…): each tab of each library keeps
    /// its own Carousel / Single poster choice (1.61.2's <see cref="TvWallNeighbors"/> was one switch for every tab). Preview sidecar only.</summary>
    public List<string> TvWallSingle { get; set; } = new();
    /// <summary>v1.61.2 Wallpaper Only: "Still" (the current picture, default) or "Slideshow" (the current title's wallpaper set).</summary>
    public string TvWallOnlyMode { get; set; } = "Still";
    /// <summary>v1.61.2 Wallpaper Only slideshow interval in seconds.</summary>
    public int TvWallOnlyInterval { get; set; } = 30;
    /// <summary>v1.61.2 Wallpaper Only after one minute without input while browsing the Wallpaper view (off by default).</summary>
    public bool TvWallOnlyIdle { get; set; }
    /// <summary>v1.61.2 What's New: the last app version whose notes were acknowledged on this profile ("" = none yet).</summary>
    public string WhatsNewSeen { get; set; } = "";
    /// <summary>
    /// v1.38 TV Mode "Cinematic Lighting": a soft glow in the colours of the focused poster (carousels, Series) or of the large
    /// screenshot (Details, gallery), close to the picture and fading into the background. Preview sidecar only.
    /// </summary>
    public bool TvCinematicLighting { get; set; }
    /// <summary>
    /// v1.53 TV Mode › Dim wallpapers: one uniform dimming layer over the whole background (on, the default, as before) or the
    /// wallpaper at its own brightness (off; tabs, the clock and captions keep their own compact backings). Preview sidecar only.
    /// </summary>
    public bool TvWallpaperDim { get; set; } = true;
    /// <summary>v1.57 updates: "Stable" (default: full releases only) or "Preview" (opt-in: prereleases too).</summary>
    public string UpdateChannel { get; set; } = "Stable";
    /// <summary>v1.57 the GitHub repository ("owner/name") whose Releases are the update feed; null = VNLibrary.defaults.json's updateRepo.</summary>
    public string? UpdateRepo { get; set; }
    /// <summary>
    /// v1.39 Settings → Appearance "Hide NSFW artwork": off by default (covers and screenshots VNDB flags are shown like any other
    /// artwork); on, they are hidden everywhere (the pre-v1.39 rule). A saved choice is always kept. Preview sidecar only.
    /// </summary>
    public bool HideNsfwArtwork { get; set; }
    /// <summary>v1.40 "Start in": "Tv", "Desktop", or null (not chosen: TV Mode). --tv / --desktop override it. Preview sidecar only.</summary>
    public string? StartupMode { get; set; }
    /// <summary>v1.38 TV Mode idle screen (see <see cref="IdleScreen"/>): off by default. Preview sidecar only.</summary>
    public bool TvIdleScreen { get; set; }
    /// <summary>v1.38 minutes without input before the idle screen comes up (1 when first switched on).</summary>
    public double TvIdleMinutes { get; set; } = IdleScreen.DefaultMinutes;
    /// <summary>v1.38 show the last opened title as a quiet line under the idle screen's clock.</summary>
    public bool TvIdleShowTitle { get; set; } = true;
    /// <summary>v1.26 optional welcome screen when TV Mode starts; A / Start goes to <see cref="TvWelcomeStart"/>.</summary>
    public bool TvWelcome { get; set; }
    public string? TvWelcomeImage { get; set; }
    public string TvWelcomeStart { get; set; } = TvAppearance.StartLast;
    /// <summary>v1.26 the TV page last shown (Library, Continue, WantToRead), for the welcome screen's "Where I left off".</summary>
    public string? TvLastPage { get; set; }
    /// <summary>v1.31 TV Library view: "Grid" (default) or "Carousel" (preview-only: kept in the preview sidecar).</summary>
    public string TvLibraryView { get; set; } = "Grid";
    /// <summary>v1.56 the view chosen per TV page and shelf ("vn:Library" → "Wallpaper", "games:Want" → "Grid"…); a missing Library key
    /// falls back to <see cref="TvLibraryView"/> (preview sidecar only).</summary>
    public Dictionary<string, string> TvPageViews { get; set; } = new();
    /// <summary>v1.32 TV Details layout: "Legacy" (default; the layout existing profiles have) or "Gallery" (preview sidecar only).</summary>
    public string TvDetailsLayout { get; set; } = "Legacy";
    /// <summary>v1.34 Discover's saved "Start from" (see <see cref="Vndb.DiscoverBasis"/>): "none", "favorites" or "vn:v24"; null =
    /// never chosen (No starting game). Saved when Find suggestions succeeds (preview sidecar only).</summary>
    public string? DiscoverSource { get; set; }
    /// <summary>v1.35 Want to read Details: "Rail" (default: the title rail along the bottom) or "Single" (one title, Previous / Next);
    /// independent of <see cref="TvDetailsLayout"/> (preview sidecar only).</summary>
    public string TvWantDetailsLayout { get; set; } = "Rail";
    /// <summary>v1.67 A/B experiment: a Series part's Details (opened from the Series shelf) in the artwork-first layout — wallpaper across
    /// the right, a compact screenshot strip, a medium preview only while the strip is hovered or has controller focus. Off by default;
    /// toggled in that page's ⋯ menu. Other Details pages never change.</summary>
    public bool TvSeriesPartExperiment { get; set; }
    /// <summary>v1.73 Settings › Appearance › Show original titles: the secondary original-language line ("終ノ空 remake" above
    /// "Tsui no Sora Remake") on Library home, Details, Discover, Want to read and Series. On by default (existing profiles keep the
    /// line); the primary title always shows and original names stay searchable either way.</summary>
    public bool ShowOriginalTitles { get; set; } = true;
    /// <summary>v1.74 Want to read (TV) › Filters › Show card metadata: a second caption line under each cover ("In library · Steam · ~55 h").
    /// Off by default: the grid shows only the titles; the selected title's panel keeps every fact either way.</summary>
    public bool TvWantCardMeta { get; set; }
    /// <summary>v1.43 what A / a left click on a Want to read poster does in TV Mode: "Details" (default: the title's Details page)
    /// or "Actions" (focus the actions panel beside the posters, as before v1.43). Preview sidecar only.</summary>
    public string TvWantPosterAction { get; set; } = WantPosterAction.Details;
    /// <summary>v1.43 My Profile (local only): the display name in TV Mode; null = not set ("Me"). Preview sidecar only.</summary>
    public string? ProfileName { get; set; }
    /// <summary>v1.43 My Profile: the avatar picture, a copy kept in the profile folder (relative path, e.g. "profile\avatar-1a2b.png");
    /// null = the initial on a coloured circle. Preview sidecar only.</summary>
    public string? ProfileAvatar { get; set; }
    /// <summary>v1.61.2 when the avatar (or its removal) was last chosen, Unix ms; synced with the account's avatar (newest wins).
    /// 0 = never recorded (an avatar from before 1.61.2 counts from its file's time).</summary>
    public long ProfileAvatarUpdatedMs { get; set; }
    /// <summary>v1.61.2 the account's @username as the VN Inbox last said (shown under the name in My Profile; null = none set).</summary>
    public string? ProfileHandle { get; set; }
    /// <summary>v1.44 My Profile's Favorite VN: a work key (VNDB id, or "entry:&lt;id&gt;" for an unlinked edition); null = none.</summary>
    public string? ProfileFavorite { get; set; }
    /// <summary>v1.44 My Profile's background: a picture copied into the profile folder (relative path); null = automatic (the
    /// Favorite VN's artwork, or the built-in backdrop without one). <see cref="ProfileBackgroundLabel"/> says where it came from.</summary>
    public string? ProfileBackground { get; set; }
    public string? ProfileBackgroundLabel { get; set; }
    /// <summary>v1.44.2 the chosen background's framing (<see cref="ProfileFraming"/>: Fill / Fit, zoom, position); null = Fill, centred.</summary>
    public string? ProfileBackgroundFraming { get; set; }
    /// <summary>v1.44.2 the avatar's original picture (a copy in the profile folder), so framing it again never crops the cropped copy;
    /// null = only the round copy (<see cref="ProfileAvatar"/>) exists (avatars chosen before v1.44.2).</summary>
    public string? ProfileAvatarSource { get; set; }
    /// <summary>v1.44.2 the avatar's framing of <see cref="ProfileAvatarSource"/>; null = Fill, centred.</summary>
    public string? ProfileAvatarFraming { get; set; }
    /// <summary>v1.45 which shelf TV Mode shows: "vn" (VN Library, default) or "games" (Game Shelf). Preview sidecar only.</summary>
    public string? ActiveShelf { get; set; }
    /// <summary>v1.45 Game Shelf's TV page last shown (Library, Collections, Continue, WantToRead = Want to play, Discover). Preview sidecar only.</summary>
    public string? GameTvLastPage { get; set; }
    /// <summary>v1.45 the Game Shelf game selected last. Preview sidecar only.</summary>
    public Guid? GameLastSelectedEntry { get; set; }
    /// <summary>v1.45 My Profile's Favorite Game (a work key like <see cref="ProfileFavorite"/>, among Game Shelf games). Preview sidecar only.</summary>
    public string? ProfileFavoriteGame { get; set; }
    /// <summary>v1.48 Game Shelf › Library › Steam games: "Off" (default), "Installed" or "Owned" (All owned). Preview sidecar only.</summary>
    public string? GameSteamView { get; set; }
    /// <summary>v1.36 TV Library sort (<see cref="TvSort.LibraryModes"/>); null = never chosen: the Library's own order (preview sidecar only).</summary>
    public string? TvLibrarySort { get; set; }
    /// <summary>v1.36 TV Want to read sort (<see cref="TvSort.WantModes"/>); null = Recently saved (preview sidecar only).</summary>
    public string? TvWantSort { get; set; }
    /// <summary>v1.75 Search VNDB's recent searches, newest first (at most 8; preview sidecar only).</summary>
    public List<string> TvVnRecentSearches { get; set; } = new();
    /// <summary>v1.29 My Collections: the user's collections sorted by Name or Created (newest first); pinned ones stay first.</summary>
    public string CollectionSort { get; set; } = CollectionOrder.ByName;
    /// <summary>v1.29 pinned collections (manual and smart ones of the user's), shown right after All games and Favorites.</summary>
    public List<Guid> PinnedCollections { get; set; } = new();
    /// <summary>v1.24 TV UI size as a scale factor of the 1920×1080 design.</summary>
    public double TvUiScale => TvUiSize switch { "Compact" => 0.88, "Large" => 1.14, _ => 1.0 };

    /// <summary>v1.60 the in-game Friends overlay: on (default) = its shortcut works while a tracked game runs; it is always closed until
    /// the shortcut is pressed. Preview sidecar only.</summary>
    public bool FriendsOverlay { get; set; } = true;
    /// <summary>v1.60 the overlay's shortcut ("Ctrl+Shift+F" by default: not Steam's Shift+Tab, Game Bar's Win+G or GeForce's Alt+Z).
    /// Preview sidecar only.</summary>
    public string FriendsOverlayKey { get; set; } = "Ctrl+Shift+F";
    /// <summary>v1.60.1 an optional controller shortcut for the overlay (opt-in; "" = none): a chord of buttons the launcher already
    /// reads reliably ("Back+Start" = View + Menu, "LeftShoulder+RightShoulder+Back"), or "Guide" (the Xbox button; Steam and Game
    /// Bar may also react to it). See <see cref="Input.OverlayChord"/>.</summary>
    public string FriendsOverlayPad { get; set; } = "";
    /// <summary>v1.60.2 where the in-game overlay's Friends panel was last dragged, relative to the game area: "x;y" (invariant), x = 0–1
    /// across the free width (1 = the right side), y = the panel's top as a fraction of the game's height. "" = the default place
    /// (right side, top at 12 %). Clamped to the game area on every open. Preview sidecar only.</summary>
    public string FriendsOverlayPos { get; set; } = "";
    /// <summary>v1.60 the trailer player's own volume (0–1) and mute, independent of Windows volume. Preview sidecar only.</summary>
    public double TrailerVolume { get; set; } = 0.8;
    public bool TrailerMuted { get; set; }

    /// <summary>User-chosen Steam folder, used when automatic detection fails or is wrong.</summary>
    public string? SteamPathOverride { get; set; }
    public Guid? LastSelectedEntry { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
}
