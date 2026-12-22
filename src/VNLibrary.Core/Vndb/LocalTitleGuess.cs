using System.Text.RegularExpressions;

namespace VNLibrary.Core.Vndb;

/// <summary>
/// v1.67 the title (and VNDB search) suggested for a local executable. The install folder usually names the game
/// (<c>D:\VN\Tsui no Sora\bin\game.exe</c> → "Tsui no Sora"), while executable names are often generic (game.exe, BGI.exe,
/// SiglusEngine.exe), so the folder comes first: technical subfolders (bin, x64, Win64, …) are skipped on the way up, and a
/// generic root (Games, VN, Program Files, a drive) is never a title. Then the version info's product name unless it names an
/// engine, then the executable's own name unless it is generic. Null when nothing meaningful is left.
/// </summary>
public static partial class LocalTitleGuess
{
    /// <summary>Folders inside a game's install that never name it.</summary>
    private static readonly HashSet<string> Technical = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "x64", "x86", "x86_64", "amd64", "win", "win32", "win64", "windows", "windows64", "windowsnoeditor",
        "binaries", "release", "debug", "build", "builds", "exe", "app", "program", "system", "data", "game", "files", "client",
        "launcher", "english", "eng", "en", "jp", "japanese", "patch", "patched", "translated", "localized",
    };

    /// <summary>Folders that hold many games (or no game at all): never a title, and the search stops there.</summary>
    private static readonly HashSet<string> Roots = new(StringComparer.OrdinalIgnoreCase)
    {
        "games", "my games", "vn", "vns", "visual novels", "visual novel", "visualnovels", "novels", "eroge", "galge",
        "program files", "program files (x86)", "programs", "apps", "applications", "steam", "steamapps", "common", "steamlibrary",
        "gog", "gog games", "gog galaxy", "desktop", "downloads", "download", "documents", "users", "public", "temp", "tmp",
        "installed", "install", "installs", "portable", "dlsite", "fanza", "dmm", "dmmgames", "mangagamer", "jast", "jast usa",
    };

    /// <summary>Executable and product names that name an engine, a launcher or nothing at all.</summary>
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "launcher", "start", "play", "run", "main", "setup", "config", "bgi", "nw", "siglusengine", "reallive", "artemis",
        "kirikiri", "kirikiri z", "kirikiriz", "krkr", "krkrz", "tvp", "tvpx64", "data", "app", "application", "player", "ren'py", "renpy",
        "unity", "unityplayer", "unity player", "rpg_rt", "rpgmaker", "rpg maker", "nscripter", "onscripter", "majiro", "advhd",
        "cs2", "catsystem2", "yuris", "yu-ris", "tyranoscript", "electron", "godot", "livemaker", "malie", "qlie", "softpal",
        "unreal", "ue4", "game.exe", "exe", "x64", "x86", "win64", "bin",
    };

    /// <summary>The install folder's name as a search query, or null (only technical / generic folders above the executable).</summary>
    public static string? FolderQuery(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        string? dir;
        try { dir = Path.GetDirectoryName(exePath.Trim().Trim('"')); } catch (ArgumentException) { return null; }
        for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(dir); depth++)
        {
            string name = Path.GetFileName(dir.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) return null;                  // a drive root
            if (Roots.Contains(name.Trim())) return null;                 // D:\Games\game.exe: no title above this
            if (!Technical.Contains(name.Trim()) && Clean(name) is { } q) return q;
            dir = Path.GetDirectoryName(dir.TrimEnd('\\', '/'));
        }
        return null;
    }

    /// <summary>The suggested title: folder, then a non-engine product name, then a non-generic executable name; null if none.</summary>
    public static string? Guess(string? exePath, string? productName = null, string? fileDescription = null)
    {
        if (FolderQuery(exePath) is { } folder) return folder;
        foreach (var s in new[] { productName, fileDescription })
            if (Clean(s) is { } p && !GenericNames.Contains(p)) return p;
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        string exe;
        try { exe = Path.GetFileNameWithoutExtension(exePath.Trim().Trim('"')); } catch (ArgumentException) { return null; }
        return Clean(exe) is { } e && !GenericNames.Contains(e) ? e : null;
    }

    /// <summary>v1.82 a folder inside a game's install that never names it (bin, x64, data…).</summary>
    public static bool IsTechnicalFolder(string? name) => !string.IsNullOrWhiteSpace(name) && Technical.Contains(name.Trim());

    /// <summary>A title that only names an engine or a launcher ("game", "SiglusEngine"): a poor VNDB query.</summary>
    public static bool IsGeneric(string? title) => string.IsNullOrWhiteSpace(title) || GenericNames.Contains(title.Trim()) || Clean(title) is null;

    /// <summary>A folder or file name as a title: separators to spaces, bracketed tags ([English], (v1.02)) and version suffixes
    /// removed. Null when what is left is too short or only digits.</summary>
    public static string? Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        s = Brackets().Replace(s, " ");
        if (!s.Contains(' ')) s = s.Replace('_', ' ').Replace('.', ' ');   // Tsui_no_Sora, Tsui.no.Sora (spaced names keep their dots)
        else s = s.Replace('_', ' ');
        s = Version().Replace(s, "");
        s = Spaces().Replace(s, " ").Trim(' ', '-', '–', '·');
        if (s.Length < 2 || s.All(c => char.IsDigit(c) || c == ' ')) return null;
        return s;
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|【[^】]*】")] private static partial Regex Brackets();
    [GeneratedRegex(@"(?i)[\s\-]+v(er)?\.?\s?\d+(\.\d+)*[a-z]?\s*$")] private static partial Regex Version();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
