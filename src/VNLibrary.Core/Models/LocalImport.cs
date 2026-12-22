using System.Text.RegularExpressions;
using VNLibrary.Core.Vndb;

namespace VNLibrary.Core.Models;

/// <summary>v1.82 what an executable found in a game folder most likely is.</summary>
public enum ExeKind
{
    /// <summary>A plausible launch file (the game, or a launcher that starts it).</summary>
    Game = 0,
    /// <summary>A separate settings / configuration tool (config.exe, settings.exe, setup_config.exe).</summary>
    Settings = 1,
    /// <summary>Hidden by default: an uninstaller, installer, redistributable or crash reporter (see <see cref="ExeCandidate.HiddenReason"/>).</summary>
    Support = 2,
}

/// <summary>v1.82 one executable inside the chosen folder: its full path, the folder it sits in relative to the game folder ("" = the game
/// folder itself) and its size in bytes.</summary>
public sealed record ExeFile(string FullPath, string RelativeDir, long Size)
{
    public string FileName => Path.GetFileName(FullPath);
    /// <summary>"Game folder" or the relative folder ("data\tools").</summary>
    public string Where => RelativeDir.Length == 0 ? "Game folder" : RelativeDir;
    public int Depth => RelativeDir.Length == 0 ? 0 : RelativeDir.Count(c => c == '\\') + 1;
}

/// <summary>v1.82 a classified executable: its kind, why a support file is hidden, and its launch ranking.</summary>
public sealed record ExeCandidate(ExeFile File, ExeKind Kind, string? HiddenReason, int Score, string? Reason)
{
    public string FullPath => File.FullPath;
    public string FileName => File.FileName;
    /// <summary>The short badge a row shows ("Settings", "Uninstaller", "Redistributable"…; null for a plain game file).</summary>
    public string? Badge => Kind switch { ExeKind.Settings => "Settings", ExeKind.Support => HiddenReason, _ => null };
}

/// <summary>v1.82 a recursive scan of the chosen folder.</summary>
public sealed record ExeScan(string Folder, IReadOnlyList<ExeCandidate> Candidates, ExeCandidate? Recommended, int SkippedFolders, bool Truncated, string? Error)
{
    public IEnumerable<ExeCandidate> Games => Candidates.Where(c => c.Kind == ExeKind.Game);
    public IEnumerable<ExeCandidate> SettingsApps => Candidates.Where(c => c.Kind == ExeKind.Settings);
    public IEnumerable<ExeCandidate> Hidden => Candidates.Where(c => c.Kind == ExeKind.Support);
    /// <summary>Launch candidates shown by default: game files first (ranked), then settings tools (a user may still pick one).</summary>
    public IEnumerable<ExeCandidate> Visible => Candidates.Where(c => c.Kind != ExeKind.Support);
}

/// <summary>v1.82 the cheap preview of one folder in the browser (top level plus one level of subfolders, capped).</summary>
public sealed record FolderPeek(string Folder, int Items, IReadOnlyList<ExeCandidate> Exes, ExeCandidate? Recommended, bool Inaccessible, bool Partial)
{
    public bool LooksLikeGame => Recommended is not null;
}

/// <summary>
/// v1.82 Add local game: general rules (no per-title lists) for finding the launch file of an installed visual novel in any engine's
/// folder layout. Everything here only reads file names, sizes and folders; nothing is started.
/// <list type="bullet">
/// <item>Hidden by default, each with a reason: uninstallers, installers, redistributables (by name or because they sit in a common
/// redist folder such as _CommonRedist), crash reporters.</item>
/// <item>Settings tools (config.exe, settings.exe, setup_config.exe, game_config.exe, 設定.exe) are offered as the separate Settings app.
/// launcher.exe stays a launch candidate: in many games it is the real entry point.</item>
/// <item>Ranking among game files: a name close to the folder or the known title, then a file in the game folder's root, then size.
/// Files inside utility folders (tools, utils, extras…) rank below everything else. The ranking is only a recommendation.</item>
/// </list>
/// </summary>
public static partial class LocalImport
{
    public const int MaxDepth = 8, MaxFolders = 5000, MaxExes = 500;

    /// <summary>Folders that hold redistributables and installers, never the game.</summary>
    private static readonly HashSet<string> RedistDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "_commonredist", "commonredist", "redist", "redists", "redistributable", "redistributables", "_redist", "directx", "directx9", "dx9",
        "vcredist", "vc_redist", "vcredist_x86", "vcredist_x64", "dotnet", "dotnetfx", ".net", "net framework", "physx", "prerequisites", "prereqs",
        "prereq", "_prereq", "__installer", "_installer", "installer", "installers", "install", "support", "3rdparty redist", "openal",
        "xnafx", "xna", "ue4prereqs", "engine\\extras\\redist",
    };

    /// <summary>Folders whose programs are tools around the game rather than the game.</summary>
    private static readonly HashSet<string> UtilityDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "tool", "tools", "util", "utils", "utility", "utilities", "extra", "extras", "bonus", "manual", "manuals", "doc", "docs", "sdk",
        "editor", "editors", "dev", "debug", "test", "tests", "sample", "samples", "plugin", "plugins", "mod", "mods", "modding",
        "patch", "patches", "update", "updates", "crash", "crashreport", "crashreporter", "logs", "save", "savedata", "saves",
    };

    /// <summary>Executable names of common VN engines: an executable with one of these names is the game (a small bonus).</summary>
    private static readonly HashSet<string> EngineNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "siglusengine", "siglusengine_steam", "bgi", "reallive", "realliveen", "kirikiri", "krkr", "krkrz", "tvpwin32", "advhd", "cs2", "nw",
        "rpg_rt", "game", "malie", "majiro", "artemis", "yuris", "livemaker", "start", "play", "nscripter", "onscripter", "nscr",
    };

    [GeneratedRegex(@"^(unins\d*|uninst\w*|uninstall\w*|.*[_\- ]uninstall(er)?)$", RegexOptions.IgnoreCase)] private static partial Regex UninstallRx();
    [GeneratedRegex(@"^(setup|install|installer|instmsi\w*|autorun|.*[_\- ]?setup|setup[_\- ].*|.*[_\- ]install(er)?|install[_\- ].*)$", RegexOptions.IgnoreCase)] private static partial Regex InstallerRx();
    [GeneratedRegex(@"^(vc_?redist.*|vcredist.*|dxsetup|dxwebsetup|directx.*|dotnetfx.*|ndp\d.*|netfx.*|physx.*|oalinst|openal.*|xnafx.*|xna.*redist.*|ue4prereqsetup.*|ueprereqsetup.*|windowsdesktop-runtime.*|dotnet-runtime.*|vc_?runtime.*|msvc.*redist.*|d3dx.*|dxwsetup)$", RegexOptions.IgnoreCase)] private static partial Regex RedistRx();
    [GeneratedRegex(@"(crash|bugreport|bug_report|errorreport|error_report|dumpreport|crashpad|breakpad|crashhandler|crashreporter)", RegexOptions.IgnoreCase)] private static partial Regex CrashRx();
    /// <summary>v1.82.1 bundled runtimes (Ren'Py's python, Java, NW.js / Electron helpers): never the game itself.</summary>
    [GeneratedRegex(@"^(pythonw?\d*(\.\d+)*(-32|-64)?|javaw?|jjs|node|nwjc|notification_helper|crashpad_handler|cefsharp\.browsersubprocess|cefsubprocess|qtwebengineprocess|elevate|payload)$", RegexOptions.IgnoreCase)] private static partial Regex RuntimeRx();
    /// <summary>v1.82.1 update helpers (Ren'Py's zsync, Squirrel, a game's own updater).</summary>
    [GeneratedRegex(@"^(zsync|zsyncmake|squirrel|update|updater|autoupdate\w*|auto_update\w*|.+[_\- ]updater|updater[_\- ].+|.+[_\- ]update)$", RegexOptions.IgnoreCase)] private static partial Regex UpdaterRx();
    /// <summary>v1.82.1 a folder that holds an engine's runtime (lib\py3-windows-x86_64, lib\windows-i686, jrein, a python folder).</summary>
    [GeneratedRegex(@"^(py\d?-.+|python\d*|pythonw?\d*-.+|(windows|linux|darwin|mac)-(x86_64|i686|x86|amd64|arm64|universal)|jre\d*|jdk\d*|java|runtime|runtimes|nwjs|node_modules|swiftshader|locales|cef|cefsharp|electron)$", RegexOptions.IgnoreCase)] private static partial Regex RuntimeDirRx();
    [GeneratedRegex(@"^(config|configure|configuration|settings?|setup_?config|config_?setup|setupcfg|options?|option_?tool|envset|env_?setting|sysconfig|syscfg|gameconfig|config_?tool|configtool|setting_?tool|settingtool|launcher_?config|config_?launcher)$|^.+[_\- ](config|settings?|configure|configuration|options?|setup_?config)$|^(config|settings?)[_\- ].+$|設定|環境設定|コンフィグ", RegexOptions.IgnoreCase)] private static partial Regex SettingsRx();

    /// <summary>Classify one executable (name and folder only).</summary>
    public static (ExeKind Kind, string? HiddenReason) Classify(ExeFile f)
    {
        string name = Path.GetFileNameWithoutExtension(f.FileName).Trim();
        var dirs = f.RelativeDir.Length == 0 ? [] : f.RelativeDir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (UninstallRx().IsMatch(name)) return (ExeKind.Support, "Uninstaller");
        if (RedistRx().IsMatch(name)) return (ExeKind.Support, "Redistributable");
        if (dirs.Any(d => RedistDirs.Contains(d.Trim())))
            return (ExeKind.Support, dirs.Any(d => d.Contains("install", StringComparison.OrdinalIgnoreCase)) && !dirs.Any(d => d.Contains("redist", StringComparison.OrdinalIgnoreCase)) ? "Installer" : "Redistributable");
        if (CrashRx().IsMatch(name)) return (ExeKind.Support, "Crash reporter");
        if (RuntimeRx().IsMatch(name)) return (ExeKind.Support, "Runtime");   // v1.82.1 python.exe / pythonw.exe beside a Ren'Py game
        if (UpdaterRx().IsMatch(name)) return (ExeKind.Support, "Updater");   // v1.82.1 zsync / zsyncmake
        if (SettingsRx().IsMatch(name)) return (ExeKind.Settings, null);
        if (InstallerRx().IsMatch(name)) return (ExeKind.Support, "Installer");
        return (ExeKind.Game, null);
    }

    /// <summary>Lowercase letters and digits only ("Fata Morgana no Yakata" → "fatamorgananoyakata").</summary>
    public static string Squash(string? s) => s is null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>How closely a file name matches a title: 100 the same, 70 one contains the other, else shared words (0–50).</summary>
    public static int NameMatch(string exeName, string? title)
    {
        var t = LocalTitleGuess.Clean(title) ?? title;
        string a = Squash(Path.GetFileNameWithoutExtension(exeName)), b = Squash(t);
        if (a.Length < 3 || b.Length < 3) return 0;
        if (a == b) return 100;
        if (a.Length >= 4 && b.Contains(a, StringComparison.Ordinal)) return 70;
        if (b.Length >= 4 && a.Contains(b, StringComparison.Ordinal)) return 70;
        var words = Words(t).Where(w => w.Length >= 3).ToList();
        if (words.Count == 0) return 0;
        var exeWords = Words(Path.GetFileNameWithoutExtension(exeName).Replace('_', ' ').Replace('-', ' ')).ToHashSet();
        int hit = words.Count(w => a.Contains(w, StringComparison.Ordinal) || exeWords.Contains(w));
        // an initialism: "FMnY.exe" / "FMNY" for "Fata Morgana no Yakata"
        var initials = new string(Words(t).Select(w => w[0]).ToArray());
        if (initials.Length >= 3 && a == initials) return 60;
        return hit == 0 ? 0 : (int)Math.Round(50.0 * hit / words.Count);
    }

    private static IEnumerable<string> Words(string? s) =>
        (s ?? "").Split([' ', '_', '-', '.', '(', ')', '[', ']', '~', ':', '!', '?', ','], StringSplitOptions.RemoveEmptyEntries).Select(Squash).Where(w => w.Length > 0);

    /// <summary>Classify and rank everything found. <paramref name="folderName"/> is the game folder's own name; <paramref name="title"/>
    /// a known title (the VNDB match), when there is one.</summary>
    public static (List<ExeCandidate> Ordered, ExeCandidate? Recommended) Rank(IEnumerable<ExeFile> files, string folderName, string? title = null)
    {
        var list = new List<ExeCandidate>();
        foreach (var f in files)
        {
            var (kind, why) = Classify(f);
            if (kind != ExeKind.Game) { list.Add(new ExeCandidate(f, kind, why, 0, null)); continue; }
            string stem = Path.GetFileNameWithoutExtension(f.FileName);
            int byFolder = NameMatch(f.FileName, folderName), byTitle = NameMatch(f.FileName, title);
            int name = Math.Max(byFolder, byTitle);
            var dirs = f.RelativeDir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            // v1.82.1 a program inside an engine's runtime folder (lib\py3-windows-x86_64, jre\bin…) is a runtime helper, unless its own
            // name is the game's (Ren'Py 7 keeps a copy of the game's launcher in lib\windows-i686): hidden with its reason, still choosable
            if (name < 40 && InRuntimeDir(dirs)) { list.Add(new ExeCandidate(f, ExeKind.Support, "Runtime", 0, null)); continue; }
            int score = name;
            // v1.82.1 short reasons: a recommended row's second line ("Game folder · 412 MB · Matches folder name") fits one line
            string? reason = name >= 40 ? (byTitle > byFolder ? "Matches title" : "Matches folder name") : null;
            // the root first; technical folders (bin, x64, Win64…) cost little, other levels more
            if (f.Depth == 0) score += 30; else score -= dirs.Sum(d => LocalTitleGuess.IsTechnicalFolder(d) ? 2 : 8);
            bool utility = dirs.Any(d => UtilityDirs.Contains(d.Trim()));
            if (utility) score -= 60;
            if (EngineNames.Contains(stem)) { score += 15; reason ??= f.Depth == 0 ? "Engine file" : null; }
            list.Add(new ExeCandidate(f, ExeKind.Game, null, score, reason));
        }
        var games = list.Where(c => c.Kind == ExeKind.Game).OrderByDescending(c => c.Score).ThenByDescending(c => c.File.Size).ThenBy(c => c.File.Depth).ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        ExeCandidate? rec = null;
        if (games.Count > 0 && games[0].Score > -40) // a program only found in a utility folder (tools, extras…) is never recommended
        {
            var top = games[0];
            string why = top.Reason ?? (games.Count == 1 ? "Only game file" : "Largest file"); // v1.82.1 short: a recommended row fits two lines
            rec = top with { Reason = why };
            games[0] = rec;
        }
        var settings = list.Where(c => c.Kind == ExeKind.Settings).OrderBy(c => c.File.Depth).ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase);
        var hidden = list.Where(c => c.Kind == ExeKind.Support).OrderBy(c => c.HiddenReason).ThenBy(c => c.File.RelativeDir).ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase);
        return (games.Concat(settings).Concat(hidden).ToList(), rec);
    }

    /// <summary>v1.82.1 a folder on the way to the file is an engine runtime folder (see <see cref="RuntimeDirRx"/>).</summary>
    private static bool InRuntimeDir(string[] dirs) => dirs.Any(d => RuntimeDirRx().IsMatch(d.Trim()));

    /// <summary>The settings tool to suggest (never preselected): the shallowest, plainest settings candidate.</summary>
    public static ExeCandidate? SettingsSuggestion(IEnumerable<ExeCandidate> candidates) =>
        candidates.Where(c => c.Kind == ExeKind.Settings).OrderBy(c => c.File.Depth).ThenBy(c => c.FileName.Length).FirstOrDefault();

    /// <summary>The order of the Settings app list: None first (the caller adds it), settings tools, then the other launch files.</summary>
    public static IEnumerable<ExeCandidate> SettingsOrder(IEnumerable<ExeCandidate> candidates) =>
        candidates.Where(c => c.Kind == ExeKind.Settings).Concat(candidates.Where(c => c.Kind == ExeKind.Game));

    /// <summary>A path for comparing installations: full, no trailing separator, upper-case invariant. Null when it isn't a valid path.</summary>
    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            if (full.Length > 3) full = full.TrimEnd('\\', '/');
            return full.Replace('/', '\\').ToUpperInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it (both normalized).</summary>
    public static bool IsInside(string? normalizedPath, string? normalizedFolder) =>
        normalizedPath is not null && normalizedFolder is not null &&
        (normalizedPath == normalizedFolder || normalizedPath.StartsWith(normalizedFolder.EndsWith('\\') ? normalizedFolder : normalizedFolder + "\\", StringComparison.Ordinal));

    /// <summary>The title suggested for the folder: its cleaned name, or (a generic folder name) the recommended file's name; null when neither means anything.</summary>
    public static string? TitleFor(string folder, ExeCandidate? recommended)
    {
        var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (LocalTitleGuess.Clean(name) is { } c && !LocalTitleGuess.IsGeneric(c)) return c;
        if (recommended is not null && LocalTitleGuess.Guess(recommended.FullPath) is { } g) return g;
        return null;
    }

    // ---------- file system (no UI; cancellable; never follows junctions or symbolic links) ----------

    private static readonly EnumerationOptions Shallow = new()
    {
        RecurseSubdirectories = false, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline,
    };

    /// <summary>
    /// Every .exe under <paramref name="folder"/> (breadth first, at most <see cref="MaxDepth"/> levels, <see cref="MaxFolders"/> folders and
    /// <see cref="MaxExes"/> files). Junctions and symbolic links are skipped (they can loop or lead outside the folder); inaccessible
    /// folders are counted and skipped. Throws <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static ExeScan Scan(string folder, CancellationToken ct, string? title = null)
    {
        var root = folder.TrimEnd('\\', '/');
        if (root.Length == 2 && root[1] == ':') root += "\\";
        var files = new List<ExeFile>();
        int skipped = 0, visited = 0;
        bool truncated = false;
        string? error = null;
        try
        {
            if (!Directory.Exists(root)) return new ExeScan(folder, [], null, 0, false, "The folder isn't available any more. Is the drive connected?");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new ExeScan(folder, [], null, 0, false, ex.Message); }
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            if (++visited > MaxFolders) { truncated = true; break; }
            try
            {
                var di = new DirectoryInfo(dir);
                foreach (var fi in di.EnumerateFiles("*.exe", Shallow))
                {
                    if (files.Count >= MaxExes) { truncated = true; break; }
                    long size = 0;
                    try { size = fi.Length; } catch (IOException) { }
                    files.Add(new ExeFile(fi.FullName, Relative(root, dir), size));
                }
                if (depth < MaxDepth)
                    foreach (var sub in di.EnumerateDirectories("*", Shallow))
                    {
                        ct.ThrowIfCancellationRequested();
                        queue.Enqueue((sub.FullName, depth + 1));
                    }
                else if (di.EnumerateDirectories("*", Shallow).Any()) truncated = true;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                skipped++;
                if (depth == 0) error = ex is UnauthorizedAccessException ? "Windows doesn't allow reading this folder." : $"The folder couldn't be read: {ex.Message}";
            }
        }
        var (ordered, rec) = Rank(files, Path.GetFileName(root.TrimEnd('\\')), title);
        return new ExeScan(folder, ordered, rec, skipped, truncated, error);
    }

    /// <summary>A quick look at one folder for the browser: its item count (capped), its own .exe files and those one level down
    /// (at most <paramref name="subfolders"/> subfolders). Never throws for an unreadable folder (Inaccessible is set).</summary>
    public static FolderPeek Peek(string folder, CancellationToken ct, int subfolders = 16, int itemCap = 999)
    {
        var files = new List<ExeFile>();
        int items = 0;
        bool partial = false;
        try
        {
            var di = new DirectoryInfo(folder);
            var subs = new List<DirectoryInfo>();
            foreach (var fsi in di.EnumerateFileSystemInfos("*", Shallow))
            {
                ct.ThrowIfCancellationRequested();
                if (++items > itemCap) { partial = true; break; }
                if (fsi is FileInfo fi && fi.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) files.Add(new ExeFile(fi.FullName, "", SafeLength(fi)));
                else if (fsi is DirectoryInfo sd) subs.Add(sd);
            }
            foreach (var sd in subs.Take(subfolders))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    foreach (var fi in sd.EnumerateFiles("*.exe", Shallow).Take(40)) files.Add(new ExeFile(fi.FullName, sd.Name, SafeLength(fi)));
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
            }
            if (subs.Count > subfolders) partial = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return new FolderPeek(folder, 0, [], null, true, false);
        }
        var (ordered, rec) = Rank(files, Path.GetFileName(folder.TrimEnd('\\')));
        return new FolderPeek(folder, Math.Min(items, itemCap), ordered, rec, false, partial);
    }

    private static long SafeLength(FileInfo fi) { try { return fi.Length; } catch (IOException) { return 0; } }

    private static string Relative(string root, string dir)
    {
        var rel = Path.GetRelativePath(root, dir);
        return rel == "." ? "" : rel.Replace('/', '\\');
    }

    /// <summary>"412 MB", "2.1 MB", "640 KB".</summary>
    public static string SizeText(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 100L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}

/// <summary>v1.82 a local installation saved with a Want to read title (Add local game › Want to read): what Play needs once the title is
/// moved into Library, kept so no second import is needed.</summary>
public sealed record WantLocalInstall(string ExePath, string? WorkingDirectory, string? SettingsExePath, string Folder, DateTime AddedUtc);
