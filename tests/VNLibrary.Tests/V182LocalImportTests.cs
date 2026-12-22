using System.Text.Json;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;

namespace VNLibrary.Tests;

/// <summary>v1.82 Add local game: classification, ranking, scanning (temp folders, no junction traversal) and the saved installation.</summary>
public class V182LocalImportTests
{
    private static ExeFile F(string rel, long mb = 1) =>
        new(Path.Combine(@"D:\Games\Fata Morgana no Yakata", rel), Path.GetDirectoryName(rel) ?? "", mb * 1024 * 1024);

    [Theory]
    [InlineData("unins000.exe", ExeKind.Support, "Uninstaller")]
    [InlineData("uninstall.exe", ExeKind.Support, "Uninstaller")]
    [InlineData("setup.exe", ExeKind.Support, "Installer")]
    [InlineData("vcredist_x86.exe", ExeKind.Support, "Redistributable")]
    [InlineData("VC_redist.x64.exe", ExeKind.Support, "Redistributable")]
    [InlineData("DXSETUP.exe", ExeKind.Support, "Redistributable")]
    [InlineData("dotNetFx40_Full_setup.exe", ExeKind.Support, "Redistributable")]
    [InlineData("UnityCrashHandler64.exe", ExeKind.Support, "Crash reporter")]
    [InlineData("config.exe", ExeKind.Settings, null)]
    [InlineData("settings.exe", ExeKind.Settings, null)]
    [InlineData("setup_config.exe", ExeKind.Settings, null)]
    [InlineData("Fata_config.exe", ExeKind.Settings, null)]
    [InlineData("環境設定.exe", ExeKind.Settings, null)]
    [InlineData("launcher.exe", ExeKind.Game, null)]
    [InlineData("SiglusEngine.exe", ExeKind.Game, null)]
    [InlineData("Fata Morgana.exe", ExeKind.Game, null)]
    public void Classifies_by_name(string name, ExeKind kind, string? reason)
    {
        var (k, why) = LocalImport.Classify(F(name));
        Assert.Equal(kind, k);
        Assert.Equal(reason, why);
    }

    [Fact]
    public void Files_in_redist_folders_are_hidden()
    {
        Assert.Equal((ExeKind.Support, "Redistributable"), LocalImport.Classify(F(@"_CommonRedist\DirectX\Jun2010\whatever.exe")));
        Assert.Equal((ExeKind.Support, "Redistributable"), LocalImport.Classify(F(@"redist\game.exe")));
        Assert.Equal((ExeKind.Support, "Installer"), LocalImport.Classify(F(@"__Installer\setup_helper.exe")));
    }

    [Fact]
    public void Recommends_the_name_match_over_launcher_and_utility_files()
    {
        var files = new[]
        {
            F("launcher.exe", 2), F("config.exe", 1), F(@"data\tools\voice_player.exe", 3), F("unins000.exe", 3),
            F(@"_CommonRedist\vcredist_x86.exe", 13), F("Fata Morgana.exe", 412), F(@"_CommonRedist\DXSETUP.exe", 1),
        };
        var (ordered, rec) = LocalImport.Rank(files, "Fata Morgana no Yakata");
        Assert.Equal("Fata Morgana.exe", rec!.FileName);
        Assert.Equal("Matches folder name", rec.Reason);
        Assert.Equal(["Fata Morgana.exe", "launcher.exe", "voice_player.exe"], ordered.Where(c => c.Kind == ExeKind.Game).Select(c => c.FileName));
        Assert.Equal(["config.exe"], ordered.Where(c => c.Kind == ExeKind.Settings).Select(c => c.FileName));
        Assert.Equal(3, ordered.Count(c => c.Kind == ExeKind.Support));
        // order of the whole list: games, settings, hidden
        Assert.Equal(ExeKind.Support, ordered[^1].Kind);
        Assert.Equal("config.exe", LocalImport.SettingsSuggestion(ordered)!.FileName);
        Assert.Equal(["config.exe", "Fata Morgana.exe", "launcher.exe", "voice_player.exe"], LocalImport.SettingsOrder(ordered).Select(c => c.FileName));
    }

    [Fact]
    public void Root_beats_nested_then_size_breaks_ties()
    {
        var (_, rec) = LocalImport.Rank([F(@"bin\game.exe", 50), F("start.exe", 5)], "Some VN");
        Assert.Equal("start.exe", rec!.FileName); // root first
        var (_, rec2) = LocalImport.Rank([F("a.exe", 5), F("b.exe", 80)], "Some VN");
        Assert.Equal("b.exe", rec2!.FileName); // same place, no name match: the larger file
        Assert.Equal("Largest file", rec2.Reason);
        var (_, nested) = LocalImport.Rank([F(@"Game\Fata Morgana.exe", 300), F(@"Game\notes.exe", 1)], "Fata Morgana no Yakata");
        Assert.Equal("Fata Morgana.exe", nested!.FileName);
    }

    [Fact]
    public void A_title_match_counts_like_a_folder_match()
    {
        var (_, rec) = LocalImport.Rank([F("FM.exe", 5), F("Morgana.exe", 4), F("launcher.exe", 9)], "v1.0 English", "The House in Fata Morgana");
        Assert.Equal("Morgana.exe", rec!.FileName);
        Assert.Equal("Matches title", rec.Reason);
    }

    [Fact]
    public void No_recommendation_without_a_plausible_game_file()
    {
        var (_, none) = LocalImport.Rank([F("unins000.exe"), F("config.exe"), F(@"_CommonRedist\DXSETUP.exe")], "Game");
        Assert.Null(none);
        var (_, tools) = LocalImport.Rank([F(@"tools\editor.exe")], "Game");
        Assert.Null(tools); // only a utility folder's program
        var (_, only) = LocalImport.Rank([F(@"x64\renpy_game.exe")], "Some VN");
        Assert.Equal("Only game file", only!.Reason);
    }

    [Fact]
    public void RenPy_runtime_and_updater_helpers_are_hidden_with_a_reason()
    {
        // v1.82.1 the layout from the owner's screenshot: the game at the root, Ren'Py's bundled python and zsync under lib
        var files = new[]
        {
            F("RMAWH.exe", 1), F("RMAWH-32.exe", 1),
            F(@"lib\py3-windows-x86_64\python.exe", 1), F(@"lib\py3-windows-x86_64\pythonw.exe", 1),
            F(@"lib\py3-windows-x86_64\zsync.exe", 1), F(@"lib\py3-windows-x86_64\zsyncmake.exe", 1),
        };
        var (ordered, rec) = LocalImport.Rank(files, "RMAWH-r4.4.1-pc");
        Assert.Equal("RMAWH.exe", rec!.FileName);
        Assert.Equal(["RMAWH.exe", "RMAWH-32.exe"], ordered.Where(c => c.Kind == ExeKind.Game).Select(c => c.FileName));
        var hidden = ordered.Where(c => c.Kind == ExeKind.Support).ToDictionary(c => c.FileName, c => c.HiddenReason);
        Assert.Equal("Runtime", hidden["python.exe"]);
        Assert.Equal("Runtime", hidden["pythonw.exe"]);
        Assert.Equal("Updater", hidden["zsync.exe"]);
        Assert.Equal("Updater", hidden["zsyncmake.exe"]);
    }

    [Theory]
    [InlineData(@"lib\windows-i686\helper.exe", ExeKind.Support)]   // an unnamed program in a runtime folder
    [InlineData(@"jre\bin\javaw.exe", ExeKind.Support)]
    [InlineData(@"bin\x64\ever17.exe", ExeKind.Game)]               // a real game in technical subfolders stays a game
    [InlineData(@"Game\Fata Morgana.exe", ExeKind.Game)]
    [InlineData(@"lib\windows-i686\Fata Morgana.exe", ExeKind.Game)] // named like the game: kept even in a runtime folder
    [InlineData("update.exe", ExeKind.Support)]
    public void Runtime_folders_use_path_and_name(string rel, ExeKind kind)
    {
        var (ordered, _) = LocalImport.Rank([F(rel, 5), F("unrelated_tool.exe", 1)], "Fata Morgana no Yakata");
        Assert.Equal(kind, ordered.Single(c => c.FullPath.EndsWith("\\" + rel, StringComparison.OrdinalIgnoreCase)).Kind);
    }

    [Fact]
    public void A_game_in_a_subfolder_is_still_recommended()
    {
        var (_, rec) = LocalImport.Rank([F(@"bin\x64\ever17.exe", 40), F(@"lib\py3-windows-x86_64\python.exe", 90)], "Ever17");
        Assert.Equal("ever17.exe", rec!.FileName);
        Assert.Equal("Matches folder name", rec.Reason);
    }

    [Fact]
    public void Paths_normalize_for_duplicate_checks()
    {
        Assert.Equal(LocalImport.NormalizePath(@"d:\games\FM\Fata.exe"), LocalImport.NormalizePath(@"D:\Games\FM\.\Fata.exe"));
        Assert.True(LocalImport.IsInside(LocalImport.NormalizePath(@"D:\Games\FM\bin\x.exe"), LocalImport.NormalizePath(@"D:\Games\FM\")));
        Assert.False(LocalImport.IsInside(LocalImport.NormalizePath(@"D:\Games\FM2\x.exe"), LocalImport.NormalizePath(@"D:\Games\FM")));
        Assert.Null(LocalImport.NormalizePath("  "));
    }

    [Fact]
    public void Scan_finds_nested_files_and_skips_junctions()
    {
        var root = Path.Combine(Path.GetTempPath(), "vnl-v182-" + Guid.NewGuid().ToString("N")[..8]);
        var game = Path.Combine(root, "Yume Nikki Remake");
        var outside = Path.Combine(root, "Outside");
        try
        {
            Directory.CreateDirectory(Path.Combine(game, "data", "tools"));
            Directory.CreateDirectory(Path.Combine(game, "_CommonRedist"));
            Directory.CreateDirectory(outside);
            File.WriteAllBytes(Path.Combine(game, "YumeNikki.exe"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(game, "config.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(game, "unins000.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(game, "data", "tools", "viewer.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(game, "_CommonRedist", "vcredist_x64.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(outside, "evil.exe"), new byte[100]);
            bool linked = false;
            try { Directory.CreateSymbolicLink(Path.Combine(game, "loop"), root); linked = true; } catch (Exception) { /* no privilege: junction check skipped */ }
            var scan = LocalImport.Scan(game, CancellationToken.None);
            Assert.Null(scan.Error);
            Assert.Equal("YumeNikki.exe", scan.Recommended!.FileName);
            Assert.Contains(scan.Candidates, c => c.File.RelativeDir == @"data\tools" && c.FileName == "viewer.exe");
            Assert.Equal(2, scan.Hidden.Count());
            Assert.DoesNotContain(scan.Candidates, c => c.FileName == "evil.exe");
            if (linked) Assert.DoesNotContain(scan.Candidates, c => c.FullPath.Contains(@"\loop\", StringComparison.OrdinalIgnoreCase));
            var peek = LocalImport.Peek(game, CancellationToken.None);
            Assert.True(peek.LooksLikeGame);
            Assert.Equal("YumeNikki.exe", peek.Recommended!.FileName);
            Assert.Throws<OperationCanceledException>(() => LocalImport.Scan(game, new CancellationToken(true)));
            var gone = LocalImport.Scan(Path.Combine(root, "missing"), CancellationToken.None);
            Assert.NotNull(gone.Error);
            Assert.Empty(gone.Candidates);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    [Fact]
    public void Want_item_keeps_its_installation_through_updates_and_json()
    {
        var local = new WantLocalInstall(@"D:\Games\FM\Fata.exe", @"D:\Games\FM", @"D:\Games\FM\config.exe", @"D:\Games\FM", DateTime.UtcNow);
        var list = WantToRead.Upsert([], new WantToReadItem { VnId = "v123", Title = "FM", Local = local }, out _);
        // a details update (no Local in the fetched copy) keeps it
        list = WantToRead.Upsert(list, new WantToReadItem { VnId = "v123", Title = "FM (updated)" }, out bool added);
        Assert.False(added);
        Assert.Equal(local, list[0].Local);
        var json = JsonSerializer.Serialize(list[0], JsonFile.Options);
        var back = JsonSerializer.Deserialize<WantToReadItem>(json, JsonFile.Options)!;
        Assert.Equal(local.ExePath, back.Local!.ExePath);
        Assert.Equal(local.SettingsExePath, back.Local.SettingsExePath);
        // the phone's copy never carries local paths
        var snap = VNLibrary.Core.Inbox.WantSnapshot.Build(list, DateTime.UtcNow).ToJsonString();
        Assert.DoesNotContain("Games", snap);
    }

    [Fact]
    public void Settings_exe_is_a_sidecar_field()
    {
        Assert.Contains("settingsExePath", PreviewSidecar.EntryFields);
        var e = new LibraryEntry { ExePath = @"D:\G\bin\game.exe", SettingsExePath = @"D:\G\config.exe" };
        Assert.Equal(@"D:\G\bin", e.EffectiveWorkingDirectory); // a nested launch file starts in its own folder
        Assert.Equal(e.SettingsExePath, e.Clone().SettingsExePath);
    }
}
