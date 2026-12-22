using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.54 wallpaper rotation from the background preview:
/// <list type="bullet">
/// <item><b>Add to current rotation</b> (shown when the title plays a set): one press puts the picture, with the framing chosen in the
/// preview, into that set and makes it the picture shown now. Already in the set: nothing is added, the existing picture becomes the
/// one shown, and "Already in this rotation" says so. Every add goes through <see cref="WallpaperSetStore.AddUnique"/>, so repeated or
/// rapid presses never make copies.</item>
/// <item><b>Apply background</b> stays the single-picture action. With a set playing, a single background would be hidden by the set at
/// once (and v1.53 still reported "Background set"), so Apply first asks: add it to the set instead, or switch this title to the
/// single background (the set stops for this title and is kept).</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private Button? _bgPvAddCur;

    private void UpdateBgAddCurButton(BgFind f, bool ready, bool err, bool rotationPicture)
    {
        if (_bgPvAddCur is null) return;
        var set = f.Poster || f.Want is not null || rotationPicture ? null : Rot.SetOf(f.Vm.Id);
        _bgPvAddCur.Visibility = set is null || err ? Visibility.Collapsed : Visibility.Visible;
        _bgPvAddCur.IsEnabled = ready;
        var existing = set is not null && f.PreviewFile is { } pf ? SetHasPicture(set, pf) : null;
        bool inIt = existing is not null;
        bool reframe = inIt && !SameFraming(existing!.Framing, f.Framing); // v1.55 already in the set, framed differently here
        if (set is not null) System.Windows.Automation.AutomationProperties.SetHelpText(_bgPvAddCur, reframe ? $"Gives picture {set.Entries.IndexOf(existing!) + 1} of “{set.Name}” the framing set here (the set keeps {set.Entries.Count} pictures)" : $"Adds it to “{set.Name}” ({set.Entries.Count} pictures) and shows it now");
        SetBgButtonText(_bgPvAddCur, reframe ? "Update framing in rotation" : inIt ? "In current rotation" : "Add to current rotation");
        // the main action is the rotation's when one plays; Apply background stays beside it
        _bgPvApply!.Style = (Style)FindResource(set is null ? "TvAccentButton" : "TvButton");
    }

    /// <summary>v1.55 two framings that draw the same (null = centred Fill 100 %).</summary>
    internal static bool SameFraming(ArtFraming? a, ArtFraming? b)
    {
        var x = (a ?? ArtFraming.Default).Normalize(); var y = (b ?? ArtFraming.Default).Normalize();
        return x.Fit == y.Fit && Math.Abs(x.Zoom - y.Zoom) < 1e-3 && x.Rotate == y.Rotate // v1.62 a turn or a crop alone differs
            && Math.Abs(x.CropLeft - y.CropLeft) < 1e-3 && Math.Abs(x.CropTop - y.CropTop) < 1e-3 && Math.Abs(x.CropRight - y.CropRight) < 1e-3 && Math.Abs(x.CropBottom - y.CropBottom) < 1e-3 && x.Blur == y.Blur && (x.Fit == ArtFit.Fit || (Math.Abs(x.FocusX - y.FocusX) < 1e-3 && Math.Abs(x.FocusY - y.FocusY) < 1e-3));
    }

    /// <summary>v1.55 Update framing: the existing entry takes the framing chosen in the preview (the set's count is unchanged).</summary>
    private void UpdateRotationEntryFraming(BgFind f, WallpaperSet set, WallpaperSetEntry entry, string how)
    {
        var old = entry.Framing;
        entry.Framing = f.Framing.IsDefault ? null : f.Framing.Normalize();
        Rot.Doc.Current[f.Vm.Id] = entry.Id;
        Rot.Save();
        foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
        int at = set.Entries.IndexOf(entry) + 1;
        Log.Info($"Wallpaper rotation: picture {at} of “{set.Name}” framing updated ({how}): {(old is null ? "centred Fill" : DescribeBgFraming(old))} → {DescribeBgFraming(f.Framing)}; {set.Entries.Count} pictures");
        ShowTvToast("Framing updated", ok: true, sub: $"Picture {at} of {set.Entries.Count} in “{set.Name}” · shown now");
        _vm.SetStatus($"Picture {at} of “{set.Name}” now uses this framing ({set.Entries.Count} pictures, nothing added).");
    }

    /// <summary>The set's entry for this picture (same content → same pool file), without storing anything.</summary>
    private WallpaperSetEntry? SetHasPicture(WallpaperSet set, string file)
    {
        try
        {
            using var s = System.IO.File.OpenRead(file);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(s)).ToLowerInvariant()[..20];
            return set.Entries.FirstOrDefault(e => System.IO.Path.GetFileNameWithoutExtension(e.File).Equals(hash, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>One press: into the title's set (with this framing) and shown now; already there: that picture is shown, nothing added.</summary>
    private void AddPreviewToCurrentRotation(BgFind f)
    {
        if (f.PvState != "ready" || f.PreviewFile is not { } file || f.Previewing is not { } h || Rot.SetOf(f.Vm.Id) is not { } set) return;
        try
        {
            var rel = Rot.Store(file);
            var entry = new WallpaperSetEntry { File = rel, Framing = f.Framing.IsDefault ? null : f.Framing.Normalize(), Width = f.PvSize?.W ?? 0, Height = f.PvSize?.H ?? 0, Source = h.SourceName,
                Page = h.PageUrl.Length > 0 && !h.PageUrl.StartsWith("data:", StringComparison.Ordinal) ? h.PageUrl : null };
            var (inSet, added) = WallpaperSetStore.AddUnique(set, entry);
            if (!added && !SameFraming(inSet.Framing, f.Framing)) { UpdateRotationEntryFraming(f, set, inSet, "Update framing in rotation"); UpdateBgPreviewChrome(f); QueueTvHints(); return; } // v1.55 the button said so
            Rot.Doc.Current[f.Vm.Id] = inSet.Id; // shown now (the existing picture when it was already there)
            Rot.Save();
            foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
            int at = set.Entries.IndexOf(inSet) + 1;
            if (added)
            {
                Log.Info($"Wallpaper rotation: {h.Source} {h.Id} ({entry.Width}x{entry.Height}, {DescribeBgFraming(f.Framing)}) added to “{set.Name}” as picture {at} of {set.Entries.Count} and shown now for '{f.Vm.Title}' (Add to current rotation)");
                ShowTvToast($"Added to “{set.Name}”", ok: true, sub: $"Picture {at} of {set.Entries.Count} · shown now");
            }
            else
            {
                Log.Info($"Wallpaper rotation: {h.Source} {h.Id} is already picture {at} of “{set.Name}” → nothing added; it is shown now for '{f.Vm.Title}' ({set.Entries.Count} pictures)");
                ShowTvToast("Already in this rotation", ok: true, sub: $"Picture {at} of {set.Entries.Count} in “{set.Name}” · shown now");
            }
            _vm.SetStatus(added ? $"Added to “{set.Name}” (picture {at} of {set.Entries.Count}); it is shown now." : $"Already in “{set.Name}” (picture {at}); nothing added.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Wallpaper rotation: picture not stored", ex);
            ShowTvToast("The picture couldn't be stored", ok: false, sub: ex.Message);
        }
        UpdateBgPreviewChrome(f);
        QueueTvHints();
    }

    /// <summary>Apply background while a set plays for the title: say what would happen and let the user choose.</summary>
    private void OpenApplyOverRotation(BgFind f, WallpaperSet set)
    {
        _bgPv!.Visibility = Visibility.Hidden; // the sheet sits where the page was; the page comes back as it was
        void Back(string? key = null) { _bgPv.Visibility = Visibility.Visible; UpdateBgPreviewChrome(f); PadNavigator.SetFocus(_bgPvApply!); QueueTvHints(); }
        var rows = new List<SheetRow>
        {
            new(null, false, $"Add to “{set.Name}” instead", false, "Add to the current rotation instead", () => { Back(); AddPreviewToCurrentRotation(f); })
                { Glyph = "", Key = "add", Primary = true, Note = "It joins the set and is shown now" },
            new(null, false, "Use as a single background", false, "Use as a single background", () =>
            {
                Assign(f.Vm.Id, null, "Apply background (single background chosen)");
                _bgPv.Visibility = Visibility.Visible;
                f.ApplyOverRotation = true;
                ApplyBg(f);
            }) { Glyph = MenuGlyphs.Picture, Key = "single", Note = $"“{set.Name}” stops for {f.Vm.Title} (the set is kept)" },
            new(null, false, "Back to the preview", false, "Back to the preview", () => Back()) { Glyph = MenuGlyphs.Back, Key = "back" },
        };
        Log.Info($"Find a background: Apply while “{set.Name}” plays for '{f.Vm.Title}' → choice offered");
        OpenTvSheet($"“{set.Name}” plays for this title", $"A single background would not be seen while the set plays. Add this picture to the set, or switch {f.Vm.Title} to this one picture.",
            rows, _bgPvApply!, "apply over rotation", focusKey: "add", onCancel: () => Back(), width: Math.Clamp(TvLayoutWidth() - 300, 640, 1000), hintColumn: true);
    }
}
