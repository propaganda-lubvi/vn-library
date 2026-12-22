using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Controls;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.83 the shared artwork flow of the TV Game menu. Artwork › Change background and Wallpaper rotation › Add wallpaper open one source
/// picker (Details screenshots, my screenshots, My Artwork, Find wallpapers, related anime / franchise artwork, Use your own image) and
/// carry their purpose through the results, the full-screen result and framing: from Change background A is Set as background and X
/// Add to rotation; from Add wallpaper the other way round. The full-screen result follows the reference (Result N of M with LB / RB, the
/// source and real size, A / X / Y Save / ≡ More). Framing follows the two rules: Try with the interface is a temporary preview that
/// writes nothing; A Done keeps a candidate's framing as a draft (the background changes only with Set as background / Add to rotation),
/// while Edit background saves the applied background's framing and blur directly (B Cancel restores it).
/// </summary>
public partial class MainWindow
{
    private enum ArtPurpose { Background, Rotation }

    /// <summary>The picture Edit background frames and where Done saves it.</summary>
    private sealed record BgEditTarget(WeTarget Kind, WallpaperSet? Set, WallpaperSetEntry? Entry, string? AutoKey, ArtFraming Start);

    /// <summary>The source picker's context: the title, what the pictures are for, and the way back to the Game menu once one is used.</summary>
    private (Guid Id, ArtPurpose Purpose, Action Exit)? _artCtx;

    /// <summary>The Library scene's sharp default: Default blur draws sharp here; Soft / Strong are the user's presets.</summary>
    private static ArtBlur SceneBlur(ArtFraming? f) => f?.Blur is ArtBlur.Soft or ArtBlur.Strong ? f.Blur : ArtBlur.Off;

    // ===================================================================================================================== source picker

    private void OpenArtSourcePicker(EntryViewModel vm, FrameworkElement anchor, ArtPurpose purpose, Action back, string? focusKey = null)
    {
        _artCtx = (vm.Id, purpose, back);
        void Again(string k) => OpenArtSourcePicker(vm, anchor, purpose, back, k);
        void Exit() { _artCtx = null; back(); }
        int gallery = vm.Gallery.Count(g => !g.IsHidden), mine = vm.Personal.Count, kept = MyArtCount(vm);
        var set = Rot.SetOf(vm.Id);
        bool vn = !GamesActive;
        var rows = new List<SheetRow>
        {
            new(null, false, "This game's pictures", false, "", () => { }) { Heading = true },
            new(null, false, "Screenshots from Details", false, "Screenshots from Details", () => OpenLocalArt(vm, anchor, purpose, "details", () => Again("details")))
                { Glyph = MenuGlyphs.Picture, Key = "details", Opens = gallery > 0, Enabled = gallery > 0, Note = gallery > 0 ? $"{gallery} from {(vn ? "VNDB" : "the catalog")}" : "None in Details" },
            new(null, false, "My screenshots", false, "My screenshots", () => OpenLocalArt(vm, anchor, purpose, "mine", () => Again("mine")))
                { Glyph = "", Key = "mine", Opens = mine > 0, Enabled = mine > 0, Note = mine > 0 ? $"{mine} of yours" : "None captured yet" },
            new(null, false, "My Artwork", false, "My Artwork", () => OpenMyArtwork(vm, anchor, () => Again("myart")))
                { Glyph = "", Key = "myart", Opens = kept > 0, Enabled = kept > 0, Note = kept > 0 ? $"{kept} kept" : "Nothing kept yet" },
            new(null, false, "Find more", false, "", () => { }) { Heading = true },
            new(null, false, "Find wallpapers", false, "Find wallpapers", () => OpenBgFind(vm, anchor, () => Again("search")))
                { Glyph = MenuGlyphs.Search, Key = "search", Opens = true, Note = "Online search · Wallhaven, Danbooru…" },
        };
        if (vn)
            rows.Add(new(null, false, "Related anime or franchise", false, "Related anime or franchise artwork", () => OpenRelatedArt(vm, anchor, () => Again("related")))
                { Glyph = "", Key = "related", Opens = true, Note = RelatedCandidates(vm).FirstOrDefault() is { } rc ? $"“{rc}” and more" : "Type the related title" });
        rows.Add(new(null, false, "Use your own image", false, "Use your own image", () => OpenOwnImage(vm, anchor, purpose, () => Again("own")))
            { Glyph = MenuGlyphs.Edit, Key = "own", Opens = true, Note = "A link or a file" });
        string sub = purpose == ArtPurpose.Rotation
            ? $"{vm.Title} · {(set is null ? "starts a rotation" : $"to “{set.Name}” · {set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}")}"
            : $"{vm.Title} · the picture shown behind the Library";
        Log.Info($"Art source picker for '{vm.Title}' ({purpose}): details {gallery}, mine {mine}, My Artwork {kept}");
        OpenTvSheet(purpose == ArtPurpose.Rotation ? "Add wallpaper" : "Change background", sub, rows, anchor, "art source", back: Exit, focusKey: focusKey, onCancel: Exit,
            width: Math.Clamp(TvLayoutWidth() - 440, 760, 1100), hintColumn: true);
    }

    /// <summary>Details screenshots or my screenshots in the results grid; A opens one full screen with the caller's purpose.</summary>
    private void OpenLocalArt(EntryViewModel vm, FrameworkElement anchor, ArtPurpose purpose, string kind, Action back)
    {
        CleanBgPreviews(null);
        var f = new BgFind
        {
            Vm = vm, Anchor = anchor, Back = back, Vn = !GamesActive, Query = vm.Title, DefaultQuery = vm.Title, Sources = [BgSource.Wallhaven], Size = BgSize.Any,
            Purpose = purpose, LocalBack = back, LocalTitle = kind == "details" ? $"Screenshots from Details · {vm.Title}" : $"My screenshots · {vm.Title}",
        };
        if (kind == "details")
        {
            int i = 0;
            foreach (var g in vm.Gallery.Where(g => !g.IsHidden))
            {
                i++;
                var cached = S.Screenshots.TryGet(g.Url);
                f.Hits.Add(cached is not null && File.Exists(cached)
                    ? new BgHit(BgSource.File, $"shot{i}", cached, cached, g.Url, g.Width, g.Height, null) { Provenance = "Official screenshot" }
                    : new BgHit(BgSource.Link, $"shot{i}", g.Thumbnail ?? g.Url, g.Url, "", g.Width, g.Height, null) { Provenance = "Official screenshot" });
            }
        }
        else
        {
            int i = 0;
            foreach (var p in vm.Personal.Where(p => File.Exists(p.Path)).Take(120))
            {
                i++;
                var px = Art.PixelSize(p.Path);
                f.Hits.Add(new BgHit(BgSource.File, $"mine{i}", p.Path, p.Path, "", px?.Width ?? 0, px?.Height ?? 0, null) { Provenance = p.FromSteam ? "Your Steam screenshot" : "Your screenshot" });
            }
        }
        _bgFind = f;
        _tvSheetOnCancel = null; _tvSheetBack = null; // the picker hands over: closing it for the results must not run its own way back
        Log.Info($"Art source: {f.LocalTitle} ({f.Hits.Count} picture(s), {purpose})");
        ShowBgResults(rebuild: true, focusIndex: 0);
        // the cards exist at once (no provider to wait for): the first takes focus as soon as it is laid out (focus was on the hidden menu row)
        Dispatcher.BeginInvoke(() =>
        {
            if (_bgFind != f || !BgResultsOpen) return;
            _bgRoot!.UpdateLayout();
            if (PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: true } cur && _bgRoot.IsAncestorOf(cur)) return;
            if (BgHitButtons().FirstOrDefault() is { } first) { PadNavigator.SetFocus(first); RevealBgCard(first); } else PadNavigator.SetFocus(_bgFootBack!);
            QueueTvHints();
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Use your own image from the picker: Paste a link or Choose a file, into the same full-screen result; B returns to the picker.</summary>
    private void OpenOwnImage(EntryViewModel vm, FrameworkElement anchor, ArtPurpose purpose, Action back)
    {
        CleanBgPreviews(null);
        var f = new BgFind { Vm = vm, Anchor = anchor, Back = back, Vn = !GamesActive, Query = vm.Title, DefaultQuery = vm.Title, Sources = [BgSource.Wallhaven], Purpose = purpose, ImportBack = back };
        _bgFind = f;
        RenderBgImport(f, null);
    }

    // ===================================================================================================================== related artwork

    /// <summary>Related titles to search, best first: the series name before a subtitle ("FLOWERS"), the work's original title, and the
    /// full title. General rules; no title is special-cased. Only the artwork search uses them.</summary>
    private static List<string> RelatedCandidates(EntryViewModel vm)
    {
        var list = new List<string>();
        void Add(string? t) { t = t?.Trim(); if (t is { Length: >= 2 } && !list.Any(x => string.Equals(x, t, StringComparison.CurrentCultureIgnoreCase))) list.Add(t); }
        var title = vm.Model.Vndb?.Title is { Length: > 0 } vt ? vt : vm.Title;
        Add(ImageSearch.BroaderTitle(title, vn: true) ?? ImageSearch.SearchTitle(title, vn: true));
        Add(ImageSearch.SearchTitle(title, vn: true));
        if (vm.Model.Vndb?.OriginalTitle is { Length: > 0 } ot && ot.Any(c => c < 128)) Add(ot);
        Add(title);
        return list;
    }

    /// <summary>Related anime or franchise artwork: a related title (the series name, or one typed by the user) searched with its own
    /// context: Danbooru's franchise (copyright) tag covers the anime's art too. It never touches the VNDB match, AppID or launch target.</summary>
    private void OpenRelatedArt(EntryViewModel vm, FrameworkElement anchor, Action back, string? focusKey = null)
    {
        var rows = new List<SheetRow>();
        int i = 0;
        foreach (var c in RelatedCandidates(vm))
        {
            var name = c; int n = ++i;
            rows.Add(new(null, false, name, false, $"Search related artwork for {name}", () => StartRelatedSearch(vm, anchor, name, () => OpenRelatedArt(vm, anchor, back, $"r{n}")))
                { Glyph = MenuGlyphs.Search, Key = $"r{n}", Opens = true, Note = n == 1 ? "Series / franchise name" : "Other name" });
        }
        rows.Add(new(null, false, "Type a related title…", false, "Type a related title", () => AskName("Related title (anime, franchise)", RelatedCandidates(vm).FirstOrDefault() ?? vm.Title, "Search",
            t => { if (t.Trim().Length > 0) StartRelatedSearch(vm, anchor, t.Trim(), () => OpenRelatedArt(vm, anchor, back, "type")); else OpenRelatedArt(vm, anchor, back, "type"); },
            () => OpenRelatedArt(vm, anchor, back, "type"), maxLength: 80, freeText: true)) { Glyph = MenuGlyphs.Edit, Key = "type", Note = "CLANNAD, AIR, an anime's name…" });
        OpenTvSheet("Related anime or franchise", $"{vm.Title} · search only: the game's VNDB link, Steam AppID and launch stay as they are", rows, anchor, "related art",
            back: back, onCancel: back, focusKey: focusKey, width: Math.Clamp(TvLayoutWidth() - 440, 760, 1100), hintColumn: true);
    }

    private void StartRelatedSearch(EntryViewModel vm, FrameworkElement anchor, string related, Action back)
    {
        OpenBgFind(vm, anchor, back);
        if (_bgFind is not { } f) return;
        f.Related = related; f.Query = related; f.DefaultQuery = related;
        f.Sources = [BgSource.Danbooru, BgSource.Wallhaven];
        Log.Info($"Related artwork for '{vm.Title}': “{related}” (its own search context; VNDB {vm.Model.VndbId ?? "unlinked"} and AppID {vm.Model.SteamAppId?.ToString() ?? "none"} untouched)");
        RenderBgFind("go");
    }

    /// <summary>v1.83 the developer's name (VNDB) tells a qualified Danbooru tag apart ("flowers_(innocent_grey)"); asked once, off the UI thread.</summary>
    private void StartBgTagHints(BgFind f)
    {
        if (!f.Vn || f.Vm.Model.VndbId is not { Length: > 0 } id) return;
        if (_devHints.TryGetValue(id, out var known)) { f.TagHints = known; return; }
        _ = Task.Run(async () =>
        {
            try { var vn = await S.Vndb.GetVnAsync(id); return vn?.Developers.Where(n => n.Length > 0).ToList() ?? []; }
            catch (Exception ex) { Log.Info($"Find a background: developer for {id} not available ({ex.GetType().Name})"); return new List<string>(); }
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            _devHints[id] = t.Result;
            if (_bgFind == f) f.TagHints = t.Result;
            if (t.Result.Count > 0) Log.Info($"Find a background: tag hints for {id}: {string.Join(", ", t.Result)}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
    private readonly Dictionary<string, List<string>> _devHints = new();
    private int _hoverN;

    // ===================================================================================================================== replace the whole set

    /// <summary>Replace the whole set: another game's set or this game's My Artwork. The game then plays that set; its current set and every
    /// picture file are kept. Confirmed first, with the real counts.</summary>
    private void OpenReplaceSet(EntryViewModel vm, FrameworkElement anchor, Action back, string? focusKey = null)
    {
        var cur = Rot.SetOf(vm.Id);
        var rows = new List<SheetRow>();
        var kept = MyArt.For(ArtOwner(vm)).Where(i => S.Paths.ResolveArt(i.File) is { } p && File.Exists(p)).ToList();
        if (kept.Count > 0)
            rows.Add(new(null, false, "My Artwork", false, "My Artwork", () => ConfirmReplaceSet(vm, anchor, null, kept, back))
                { Glyph = "", Key = "myart", Note = $"{kept.Count} picture{(kept.Count == 1 ? "" : "s")} you kept for this game" });
        var others = Rot.Doc.Sets.Where(s => s != cur && s.Entries.Count > 0).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (others.Count > 0) rows.Add(new(null, false, "Other sets", false, "", () => { }) { Heading = true });
        foreach (var s in others)
        {
            var set = s;
            var users = Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => CardTitle(kv.Key)).Take(2).ToList();
            rows.Add(new(null, false, set.Name, false, $"Use {set.Name}", () => ConfirmReplaceSet(vm, anchor, set, null, back))
                { Glyph = "", Key = set.Id.ToString("N"), Note = $"{set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}{(users.Count > 0 ? $" · {string.Join(", ", users)}" : "")}" });
        }
        if (rows.Count == 0) rows.Add(new(null, false, "No other sets yet", false, "No other sets yet", () => { }) { Enabled = false, Note = "Add wallpapers or keep pictures in My Artwork first" });
        OpenTvSheet(cur is null ? "Use a whole set" : "Replace the whole set", cur is null ? $"{vm.Title} · no rotation now" : $"{vm.Title} · now “{cur.Name}”, {cur.Entries.Count} picture{(cur.Entries.Count == 1 ? "" : "s")}",
            rows, anchor, "replace set", back: back, onCancel: back, focusKey: focusKey, width: Math.Clamp(TvLayoutWidth() - 440, 760, 1100), hintColumn: true);
    }

    private void ConfirmReplaceSet(EntryViewModel vm, FrameworkElement anchor, WallpaperSet? set, List<MyArtworkItem>? kept, Action back)
    {
        var cur = Rot.SetOf(vm.Id);
        int n = set?.Entries.Count ?? kept!.Count;
        string what = set is not null ? $"“{set.Name}”" : "your My Artwork";
        string sub = cur is null ? $"{vm.Title} will rotate the {n} picture{(n == 1 ? "" : "s")} of {what}." : $"{vm.Title} will show the {n} picture{(n == 1 ? "" : "s")} of {what} instead of the {cur.Entries.Count} in “{cur.Name}”. That set and every file are kept.";
        OpenTvSheet("Replace the whole set?", sub,
        [
            new(null, false, $"Replace with {n} picture{(n == 1 ? "" : "s")}", false, "Replace", () =>
            {
                var use = set;
                if (use is null)
                {
                    // My Artwork: a set of its own made from the kept pictures (the pool files are reused; nothing is copied)
                    use = new WallpaperSet { Name = UniqueSetName($"{vm.Title} · My Artwork") };
                    foreach (var k in kept!) WallpaperSetStore.AddUnique(use, new WallpaperSetEntry { File = k.File, Width = k.Width, Height = k.Height, Source = k.Source ?? "My Artwork", Page = k.Page });
                    use.Effect = cur?.Effect ?? use.Effect; use.IntervalSeconds = cur?.IntervalSeconds ?? use.IntervalSeconds; use.Order = cur?.Order ?? use.Order; use.ChangeOnOpen = cur?.ChangeOnOpen ?? use.ChangeOnOpen;
                    Rot.Doc.Sets.Add(use);
                }
                Assign(vm.Id, use, "Replace the whole set");
                Rot.Doc.Current.Remove(vm.Id);
                Rot.Save();
                RefreshRotationShown(vm.Id);
                Log.Info($"Wallpaper rotation: '{vm.Title}' set replaced: {(cur is null ? "none" : $"“{cur.Name}” ({cur.Entries.Count})")} → “{use.Name}” ({use.Entries.Count}); old set and files kept");
                ShowTvToast($"Now rotating “{use.Name}”", ok: true, sub: $"{use.Entries.Count} picture{(use.Entries.Count == 1 ? "" : "s")}{(cur is null ? "" : $" · “{cur.Name}” kept")}");
                if (_vm.Selected?.Id == vm.Id) { _heroKey = null; UpdateTvArt(); }
                back();
            }) { Glyph = "", Primary = true, Key = "yes", Note = cur is null ? "" : $"was {cur.Entries.Count}" },
            new(null, false, "Cancel", false, "Cancel", () => OpenReplaceSet(vm, anchor, back, set?.Id.ToString("N") ?? "myart")) { Glyph = MenuGlyphs.Back, Key = "no", Stay = true },
        ], anchor, "replace set confirm", back: () => OpenReplaceSet(vm, anchor, back, set?.Id.ToString("N") ?? "myart"), focusKey: "no",
            onCancel: () => OpenReplaceSet(vm, anchor, back, set?.Id.ToString("N") ?? "myart"), width: Math.Clamp(TvLayoutWidth() - 500, 700, 1000), hintColumn: true);
    }

    // ===================================================================================================================== Edit background

    /// <summary>Artwork › Edit background: the picture the Library shows now (its wallpaper set's current picture, its own background or the
    /// automatic background) in the shared framing editor. Done saves its framing and blur to that picture (never the file); Cancel
    /// leaves everything as it was.</summary>
    private void OpenEditBackground(EntryViewModel vm, Action back)
    {
        RefreshRotationShown(vm.Id);
        var choice = ResolveHeroArt(vm.Model, S.Paths, S.Screenshots, allowDownload: false, screenshotFallback: true);
        if (choice.Path is null || choice.Display != HeroDisplay.Wide || !File.Exists(choice.Path))
        {
            ShowTvToast("No background to edit", ok: false, sub: $"{vm.Title} has no background picture yet · Change background finds one");
            Log.Info($"Edit background: '{vm.Title}' has no wide background ({choice.Kind}); not opened");
            back();
            return;
        }
        var set = Rot.SetOf(vm.Id);
        var cur = set is not null && Rot.Doc.Current.TryGetValue(vm.Id, out var cid) ? set.Entries.FirstOrDefault(e => e.Id == cid) : null;
        WeTarget kind; string? autoKey = null;
        if (cur is not null && RotationShown.TryGetValue(vm.Id, out var shown) && string.Equals(shown.Path, choice.Path, StringComparison.OrdinalIgnoreCase)) kind = WeTarget.Rotation;
        else if (choice.Kind == HeroArtKind.Background) { kind = WeTarget.Background; cur = null; set = null; }
        else { kind = WeTarget.Auto; autoKey = AutoArtKey(choice); cur = null; set = null; }
        bool custom = choice.Kind == HeroArtKind.Background || IsAutoFramed(vm.Model, choice) || kind == WeTarget.Rotation;
        var start = custom ? (choice.Framing ?? ArtFraming.Default).Normalize() : ArtFraming.Default;
        CleanBgPreviews(null);
        var f = new BgFind { Vm = vm, Anchor = TvDetailsOpen ? TvDetailsPlay : TvRoot, Back = back, Vn = !GamesActive, Query = vm.Title, DefaultQuery = vm.Title, Sources = [BgSource.Wallhaven], StartFraming = start };
        f.Edit = new BgEditTarget(kind, set, cur, autoKey, start);
        _bgFind = f;
        Log.Info($"Edit background: '{vm.Title}' {choice.Path} → saves to {kind}{(kind == WeTarget.Rotation ? $" (picture {set!.Entries.IndexOf(cur!) + 1} of “{set.Name}”)" : kind == WeTarget.Auto ? $" (automatic, key {autoKey})" : "")}; start {DescribeBgFraming(start)} blur {start.Blur}");
        var px = Art.PixelSize(choice.Path);
        StartBgPreview(f, new BgHit(BgSource.File, "current", choice.Path, choice.Path, "", px?.Width ?? 0, px?.Height ?? 0, null) { Provenance = "Your current background" }, "edit");
        _bgAfterReady = () => EnterBgFraming(f);
    }

    /// <summary>Edit background › A Done: the framing and blur go to the picture that was open (the image file is unchanged); restart-safe.</summary>
    private void SaveEditBackground(BgFind f, string how)
    {
        if (f.Edit is not { } t) return;
        var vm = f.Vm; var e = vm.Model;
        var saved = f.Framing.Normalize();
        ArtFraming? store = saved.IsDefault ? null : saved;
        string where;
        switch (t.Kind)
        {
            case WeTarget.Rotation when t.Entry is { } en && t.Set is { } set:
                en.Framing = store; Rot.Doc.Current[vm.Id] = en.Id; Rot.Save();
                foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
                where = $"picture {set.Entries.IndexOf(en) + 1} of “{set.Name}”";
                break;
            case WeTarget.Background:
                e.BackgroundFraming = store; SaveLibrary(); where = "the game's background"; break;
            default:
                e.AutoBackgroundFraming = store is null || t.AutoKey is null ? null : new AutoArtFraming(t.AutoKey, store); SaveLibrary(); where = $"the automatic background ({t.AutoKey})"; break;
        }
        Log.Info($"Edit background: saved for '{vm.Title}' to {where}: {(store is null ? "default (centred Fill, Default blur)" : store.Describe())} ({how}); the image file is unchanged");
        ShowTvToast("Background saved", ok: true, sub: $"{vm.Title} · {DescribeBgFraming(saved)} · blur {ArtFraming.BlurName(saved.Blur)}");
        f.FramingBefore = null;
        EndBgPreview(f, "Edit background saved", resume: false);
        f.Back();
    }

    private void CancelEditBackground(BgFind f, string how)
    {
        Log.Info($"Edit background: cancelled ({how}); '{f.Vm.Title}' keeps {(f.Edit?.Start is { } s ? s.Describe() : "its framing")}");
        f.FramingBefore = null;
        EndBgPreview(f, "Edit background cancelled", resume: false);
        f.Back();
    }

    // ===================================================================================================================== full-screen result

    private Border? _v83Counter, _v83Bar, _v83FrameBar, _v83TryPill;
    private TextBlock? _v83CounterText, _v83Title, _v83Info, _v83FrameZoom, _v83FrameBlur, _v83FrameMove, _v83TryText;
    private StackPanel? _v83Pills;
    private PriorityFooterPanel? _v83FramePills;

    private FrameworkElement V83Pill(string pad, string key, string text, Action run, bool primary = false, string? name = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(_tvPadPrompts ? PadGlyph(pad, 0.86) : new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 1, 9, 3), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = primary ? new SolidColorBrush(Color.FromRgb(0x30, 0x38, 0x48)) : new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)),
            Child = new TextBlock { Text = key, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = primary ? new SolidColorBrush(Color.FromRgb(0x1A, 0x20, 0x2C)) : Brushes.White },
        });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 27, FontWeight = FontWeights.SemiBold, Margin = new Thickness(14, 0, 4, 2), VerticalAlignment = VerticalAlignment.Center,
            Foreground = primary ? new SolidColorBrush(Color.FromRgb(0x14, 0x19, 0x24)) : Brushes.White });
        var b = new Border
        {
            CornerRadius = new CornerRadius(30), Padding = new Thickness(18, 12, 24, 12), Margin = new Thickness(18, 0, 0, 0), Cursor = Cursors.Hand, Child = sp,
            Background = primary ? new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFC)) : new SolidColorBrush(Color.FromArgb(0xE0, 0x10, 0x16, 0x22)),
        };
        AutomationProperties.SetName(b, name ?? text);
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; run(); };
        return b;
    }

    private static TextBlock V83Hint(string text) => new() { Text = text, FontSize = 25, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 34, 2) };

    private void EnsureV83Preview()
    {
        if (_v83Bar is not null || _bgPv is null) return;
        // the result counter (top left): LB  Result 4 of 36  RB
        _v83CounterText = new TextBlock { FontSize = 27, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 2) };
        var counter = new StackPanel { Orientation = Orientation.Horizontal, Children = { PadGlyph("LB", 0.9), _v83CounterText, PadGlyph("RB", 0.9) } };
        _v83Counter = new Border { CornerRadius = new CornerRadius(30), Padding = new Thickness(18, 12, 18, 12), Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x16, 0x22)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(44, 36, 0, 0), Child = counter, LayoutTransform = TvScale, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(_v83Counter, "Result counter");
        _v83Counter.MouseLeftButtonUp += (_, e) => { if (_bgFind is { } f) BrowseBg(f, e.GetPosition(_v83Counter).X < _v83Counter.ActualWidth / 2 ? -1 : 1, "click"); };
        // the bottom bar: title and source line on the left, A / X / Y / ≡ on the right
        _v83Title = new TextBlock { FontSize = 36, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900 };
        _v83Info = new TextBlock { FontSize = 25, Foreground = new SolidColorBrush(Color.FromRgb(0xDA, 0xE0, 0xEA)), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 900 };
        AutomationProperties.SetName(_v83Title, "Result title"); AutomationProperties.SetName(_v83Info, "Result information");
        _v83Pills = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(_v83Pills, "Result actions");
        var barGrid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { _v83Title, _v83Info } };
        barGrid.Children.Add(left); Grid.SetColumn(_v83Pills, 1); barGrid.Children.Add(_v83Pills);
        _v83Bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(56, 90, 56, 40), Child = barGrid, LayoutTransform = TvScale,
            Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0x00, 0x08, 0x0B, 0x12), 0), new(Color.FromArgb(0xB8, 0x08, 0x0B, 0x12), 1) }, new Point(0, 0), new Point(0, 1)) };
        AutomationProperties.SetName(_v83Bar, "Result bar");
        // the framing footer: LS Move · LB RB Zoom 100 % · LT RT Blur on the left; A Done, B Cancel, X Mode, Y Reset, ≡ Try on the right
        _v83FrameMove = V83Hint("Move"); _v83FrameZoom = V83Hint("Zoom 100 %"); _v83FrameBlur = V83Hint("Blur: Default");
        // v1.83.1 one footer panel: the three hints lead, the action pills trail; it wraps (hints above, actions below, A / B first) instead
        // of clipping. 1.83 put the hints in an Auto column and the pills right-aligned in a Star column: a wide footer (Mode: Fit whole image,
        // a long blur value, Try with the interface) pushed the pills out to the left, under the hints, and clipped A Done to a sliver.
        StackPanel Hint(params UIElement[] parts) { var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; foreach (var p in parts) sp.Children.Add(p); PriorityFooterPanel.SetIsLeading(sp, true); return sp; }
        var foot = new PriorityFooterPanel { VerticalAlignment = VerticalAlignment.Bottom, LineGap = 12 };
        foot.Children.Add(Hint(PadGlyph("LS", 0.9), _v83FrameMove));
        foot.Children.Add(Hint(PadGlyph("LB", 0.9), new Border { Width = 8 }, PadGlyph("RB", 0.9), _v83FrameZoom));
        foot.Children.Add(Hint(PadGlyph("LT", 0.9), new Border { Width = 8 }, PadGlyph("RT", 0.9), _v83FrameBlur));
        _v83FramePills = foot;
        _v83FrameBar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(40, 14, 40, 26), Child = foot, LayoutTransform = TvScale, Visibility = Visibility.Collapsed };
        _v83FrameBar.SizeChanged += (_, _) => { if (_bgFind is { } bf) SyncBgFrameMask(bf); }; // the frame keeps above the footer's real height
        AutomationProperties.SetName(_v83FrameBar, "Framing controls");
        AutomationProperties.SetName(_v83FramePills, "Framing actions");
        // Try with the interface: one small way back
        _v83TryText = new TextBlock { FontSize = 25, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 2) };
        _v83TryPill = new Border { CornerRadius = new CornerRadius(30), Padding = new Thickness(18, 10, 22, 10), Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x16, 0x22)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 26, 0, 0), LayoutTransform = TvScale, Visibility = Visibility.Collapsed, Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { PadGlyph("B", 0.86), _v83TryText } } };
        AutomationProperties.SetName(_v83TryPill, "Try with the interface");
        _v83TryPill.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (_bgFind is { } f) SetBgPreviewUi(f, false); };
        foreach (var el in new FrameworkElement[] { _v83Counter, _v83Bar, _v83FrameBar, _v83TryPill }) _bgPv.Children.Add(el);
    }

    /// <summary>Called at the end of UpdateBgPreviewChrome: the reference chrome over the picture (the v1.51 bar stays for its logic, hidden).</summary>
    private void SyncV83Preview(BgFind f)
    {
        EnsureV83Preview();
        if (_v83Bar is null || f.Previewing is not { } h) return;
        _bgPvBarBox!.Visibility = Visibility.Collapsed;
        bool ready = f.PvState == "ready", err = f.PvState == "error", framing = f.FramingMode && !f.CropMode;
        _bgPvImg!.Blur = SceneBlur(f.Framing);
        // Try with the interface: only the way back over the real Library
        Vis(_v83TryPill!, f.WithUi);
        _v83TryText!.Text = framing ? "Back to framing · Try with the interface (nothing is saved)" : "Back to the picture · Try with the interface (nothing is saved)";
        if (f.WithUi) { Vis(_v83Counter!, false); Vis(_v83Bar, false); Vis(_v83FrameBar!, false); return; }
        if (f.CropMode) { Vis(_v83Counter!, false); Vis(_v83Bar, false); Vis(_v83FrameBar!, false); _bgPvBarBox.Visibility = Visibility.Visible; return; } // v1.58 Crop keeps its own bar
        Vis(_v83FrameBar!, framing);
        Vis(_v83Bar, !framing);
        int at = f.Hits.IndexOf(h);
        bool browse = f.ReturnTo == "results" && at >= 0 && f.Hits.Count > 1;
        Vis(_v83Counter!, browse && !framing);
        if (browse) _v83CounterText!.Text = $"Result  {at + 1}  of {f.Hits.Count}";
        if (framing)
        {
            var fr = f.Framing;
            _v83FrameMove!.Text = fr.Fit == ArtFit.Fit ? "Move (Fit shows it whole)" : "Move";
            _v83FrameZoom!.Text = FormattableString.Invariant($"Zoom  {(fr.Fit == ArtFit.Fit ? 100 : fr.Zoom * 100):0} %");
            _v83FrameBlur!.Text = $"Blur: {ArtFraming.BlurName(fr.Blur)}{(fr.Blur == ArtBlur.Default ? " (sharp here)" : "")}";
            foreach (var old in _v83FramePills!.Children.OfType<UIElement>().Where(c => !PriorityFooterPanel.GetIsLeading(c)).ToList()) _v83FramePills.Children.Remove(old);
            string mode = fr.Fit switch { ArtFit.Fit => "Fit whole image", ArtFit.Extend => "Soft extend", _ => "Fill" };
            _v83FramePills.Children.Add(V83Pill("A", "Enter", "Done", () => HandleBgPreviewPad(NavCommand.Accept), primary: true, name: f.Edit is not null ? "Done (saves)" : "Done"));
            _v83FramePills.Children.Add(V83Pill("B", "Esc", "Cancel", () => HandleBgPreviewPad(NavCommand.Back)));
            _v83FramePills.Children.Add(V83Pill("X", "M", $"Mode: {mode}", () => HandleBgPreviewPad(NavCommand.Menu), name: $"Mode: {mode}"));
            _v83FramePills.Children.Add(V83Pill("Y", "R", "Reset", () => HandleBgPreviewPad(NavCommand.Details)));
            _v83FramePills.Children.Add(V83Pill("≡", "T", "Try with the interface", () => HandleBgPreviewPad(NavCommand.Window)));
            return;
        }
        // the result: what A and X do depends on where it was opened from (and they say so)
        _v83Title!.Text = f.Edit is not null ? $"{f.Vm.Title} · current background" : f.Related is not null ? $"Related: {f.Related}" : $"For {f.Vm.Title}";
        string size = BgShownSize(f) is { } px ? $"{px.W} × {px.H}" : h.Width > 0 ? $"{h.Width} × {h.Height} (stated)" : "size after loading";
        string fits = BgShownSize(f) is { } p2 ? BackgroundSearchRules.FitsLabel(p2.W, p2.H) : "";
        _v83Info!.Text = f.PvState switch
        {
            "loading" => $"{h.SourceName} · {size} · loading the full image…",
            "error" => $"{h.SourceName} · couldn't be loaded: {f.PvError}",
            _ => $"{h.SourceName} · {size}{(fits.Length > 0 ? $" · {fits}" : "")} · {h.ProvenanceText}{(f.Framing.IsDefault ? "" : $" · {DescribeBgFraming(f.Framing)}")}",
        };
        _v83Pills!.Children.Clear();
        if (err) { _v83Pills.Children.Add(V83Pill("A", "Enter", "Retry", () => HandleBgPreviewPad(NavCommand.Accept), primary: true)); }
        else
        {
            var (a, x) = V83Labels(f);
            _v83Pills.Children.Add(V83Pill("A", "Enter", a, () => HandleBgPreviewPad(NavCommand.Accept), primary: true));
            if (x is not null) _v83Pills.Children.Add(V83Pill("X", "X", x, () => HandleBgPreviewPad(NavCommand.Menu)));
            if (f.RotationEntry is null) _v83Pills.Children.Add(V83Pill("Y", "S", MyArtSaving(f) ? "Saving…" : f.FromMyArt is not null ? "In My Artwork" : "Save", () => HandleBgPreviewPad(NavCommand.Details), name: MyArtSaving(f) ? "Saving to My Artwork" : f.FromMyArt is not null ? "In My Artwork" : "Save to My Artwork"));
        }
        _v83Pills.Children.Add(V83Pill("≡", "M", "More", () => HandleBgPreviewPad(NavCommand.Window)));
        foreach (var p in _v83Pills.Children.OfType<FrameworkElement>()) p.Opacity = ready || err || ReferenceEquals(p, _v83Pills.Children[^1]) ? 1 : 0.5;
    }

    /// <summary>A and X for this entry point: Change background → Set as background / Add to rotation; Add wallpaper → the other way round.</summary>
    private (string A, string? X) V83Labels(BgFind f) =>
        f.RotationEntry is not null ? ("Save framing", null)
        : f.Purpose == ArtPurpose.Rotation ? ("Add to rotation", "Set as background")
        : ("Set as background", "Add to rotation");

    private void V83Primary(BgFind f)
    {
        if (f.PvState == "error" && f.Previewing is { } h) { LoadBgPreview(f, h); return; }
        if (f.PvState != "ready") { Log.Info("Background result: A while the full image is still loading (ignored)"); return; }
        if (f.RotationEntry is not null) { SaveRotationFraming(f); return; }
        if (f.Purpose == ArtPurpose.Rotation) V83AddToRotation(f); else V83SetBackground(f);
    }

    private void V83Secondary(BgFind f)
    {
        if (f.PvState != "ready" || f.RotationEntry is not null) return;
        if (f.Purpose == ArtPurpose.Rotation) V83SetBackground(f); else V83AddToRotation(f);
    }

    private void V83SetBackground(BgFind f)
    {
        Log.Info($"Background result: Set as background ({f.Purpose} flow) for '{f.Vm.Title}'");
        ApplyBg(f); // applied: back to the Game menu that opened the picker (ApplyBg); a set playing asks first
    }

    private void V83AddToRotation(BgFind f)
    {
        Log.Info($"Background result: Add to rotation ({f.Purpose} flow) for '{f.Vm.Title}'");
        if (Rot.SetOf(f.Vm.Id) is not null) AddPreviewToCurrentRotation(f); else OpenAddToRotation(f, null);
    }

    /// <summary>LB / RB on a result: the previous / next result in the same grid (its full image loads; a late download is dropped).</summary>
    private void BrowseBg(BgFind f, int d, string how)
    {
        if (f.ReturnTo != "results" || f.Previewing is not { } h || f.FramingMode || f.WithUi) return;
        int i = f.Hits.IndexOf(h), j = i + d;
        if (i < 0 || j < 0 || j >= f.Hits.Count) { Log.Info($"Background result: {how} at the {(j < 0 ? "first" : "last")} result"); return; }
        if (BgHitButtons().ElementAtOrDefault(j) is { } card) f.ResultsFocus = card; // B returns to this card in the grid
        Cue(UiCue.Navigate, "background result browse");
        Log.Info($"Background result: {how} → result {j + 1} of {f.Hits.Count} ({f.Hits[j].Source} {f.Hits[j].Id})");
        LoadBgPreview(f, f.Hits[j]);
    }

    /// <summary>≡ More on a result: framing, Try with the interface, the rotation and cross-game actions, turn, crop, the source page.</summary>
    private void V83More(BgFind f)
    {
        if (_bgPv is null || f.Previewing is not { } h) return;
        bool ready = f.PvState == "ready";
        void Run(Action a) { _bgPv.Visibility = Visibility.Visible; a(); }
        var rows = new List<SheetRow>
        {
            new(null, false, "Edit framing and blur", false, "Edit framing and blur", () => Run(() => EnterBgFraming(f))) { Glyph = "", Key = "frame", Enabled = ready, Note = DescribeBgFraming(f.Framing) },
            new(null, false, "Try with the interface", false, "Try with the interface", () => Run(() => SetBgPreviewUi(f, true))) { Glyph = "", Key = "try", Enabled = ready, Note = "The real Library over it · nothing is saved" },
        };
        if (f.RotationEntry is null)
            rows.Add(new(null, false, "Add to a rotation…", false, "Add to a rotation", () => Run(() => OpenAddToRotation(f, null))) { Glyph = "", Key = "rotation", Enabled = ready, Note = "This game's set, another game's set or a new one" });
        if (!f.Poster)
        {
            rows.Add(new(null, false, "Turn left", false, "Turn left", () => Run(() => TurnBg(f, -90, "More"))) { Glyph = "", Key = "turnl", Enabled = ready });
            rows.Add(new(null, false, "Turn right", false, "Turn right", () => Run(() => TurnBg(f, 90, "More"))) { Glyph = "", Key = "turnr", Enabled = ready });
            rows.Add(new(null, false, "Crop", false, "Crop", () => Run(() => { EnterBgFraming(f); EnterBgCrop(f, "More"); })) { Glyph = "", Key = "crop", Enabled = ready });
        }
        if (h.Source != BgSource.File && (h.PageUrl.Length > 0 || h.OriginalUrl.StartsWith("http", StringComparison.Ordinal)))
            rows.Add(new(null, false, "Open source page", false, "Open source page", () => Run(() => OpenBgSourcePage(h))) { Glyph = MenuGlyphs.Open, Key = "source", Note = h.SourceName });
        rows.Add(new(null, false, f.ReturnTo == "results" ? "Back to results" : "Back", false, "Back", () => Run(() => EndBgPreview(f, "More › Back", resume: true))) { Glyph = MenuGlyphs.Back, Key = "back" });
        _bgPv.Visibility = Visibility.Hidden; // the sheet sits under the full-screen page; the page comes back as it was
        OpenTvSheet("More", $"{h.SourceName} · {(BgShownSize(f) is { } px ? $"{px.W}×{px.H}" : h.Dimensions)}", rows, TvRoot, "background result more", focusKey: "frame",
            onCancel: () => BackToBgPreview(f), width: Math.Clamp(TvLayoutWidth() - 440, 700, 1000), hintColumn: true);
    }

    // ===================================================================================================================== framing

    /// <summary>The pad on the full-screen result and while framing (the reference): returns true when handled.</summary>
    private bool V83PreviewPad(BgFind f, NavCommand cmd)
    {
        if (cmd == NavCommand.MenuRepeat) return true;
        if (f.WithUi)
        {
            // Try with the interface: B (or ≡ again) goes back with the draft untouched; nothing else acts
            if (cmd is NavCommand.Back or NavCommand.Window) SetBgPreviewUi(f, false);
            return true;
        }
        if (f.CropMode) return false; // v1.58 Crop keeps its own controls
        if (f.FramingMode)
        {
            const double step = ProfileFraming.Nudge * 2;
            switch (cmd)
            {
                case NavCommand.Left: PanBgFraming(f, -step, 0, "D-pad"); break;
                case NavCommand.Right: PanBgFraming(f, step, 0, "D-pad"); break;
                case NavCommand.Up: PanBgFraming(f, 0, -step, "D-pad"); break;
                case NavCommand.Down: PanBgFraming(f, 0, step, "D-pad"); break;
                case NavCommand.PrevTab: ZoomBgFraming(f, 1 / ProfileFraming.ZoomStep, "LB"); break;
                case NavCommand.NextTab: ZoomBgFraming(f, ProfileFraming.ZoomStep, "RB"); break;
                case NavCommand.Menu: SetBgFit(f, ProfileFraming.NextFit(f.Framing.Fit), "X"); break;
                case NavCommand.Details: V83ResetDraft(f, "Y"); break;
                case NavCommand.TriggerPrev: V83Blur(f, -1, "LT"); break;
                case NavCommand.TriggerNext: V83Blur(f, 1, "RT"); break;
                case NavCommand.Window: SetBgPreviewUi(f, true); break; // Rule 1: a temporary preview, nothing written
                case NavCommand.Accept: if (f.Edit is not null) SaveEditBackground(f, "A"); else EndBgFraming(f, keep: true, "A"); break;
                case NavCommand.Back: if (f.Edit is not null) CancelEditBackground(f, "B"); else EndBgFraming(f, keep: false, "B"); break;
                default: return true;
            }
            UpdateBgPreviewChrome(f);
            return true;
        }
        switch (cmd)
        {
            case NavCommand.Back: if (f.Edit is not null) CancelEditBackground(f, "B"); else EndBgPreview(f, "B", resume: true); break;
            case NavCommand.Accept: V83Primary(f); break;
            case NavCommand.Menu: V83Secondary(f); break;
            case NavCommand.Details: if (f.PvState == "ready" && f.RotationEntry is null) KeepPreview(f); break;
            case NavCommand.Window: V83More(f); break;
            case NavCommand.PrevTab or NavCommand.Left: BrowseBg(f, -1, cmd == NavCommand.Left ? "Left" : "LB"); break;
            case NavCommand.NextTab or NavCommand.Right: BrowseBg(f, 1, cmd == NavCommand.Right ? "Right" : "RB"); break;
            default: return true;
        }
        return true;
    }

    /// <summary>Y Reset: the framing defaults in the draft (Fill, centred, 100 %, Default blur; the turn and crop stay); nothing is saved.</summary>
    private void V83ResetDraft(BgFind f, string how)
    {
        f.Framing = ArtFraming.Default with { Rotate = f.Framing.Rotate, CropLeft = f.Framing.CropLeft, CropTop = f.Framing.CropTop, CropRight = f.Framing.CropRight, CropBottom = f.Framing.CropBottom };
        PublishBgFraming(f, $"reset ({how})");
        UpdateBgFramingButtons(f);
    }

    /// <summary>LT / RT: Default → Off → Soft → Strong (the picture's own blur; Soft extend's edge fill is separate).</summary>
    private void V83Blur(BgFind f, int d, string how)
    {
        f.Framing = f.Framing with { Blur = ArtFraming.StepBlur(f.Framing.Blur, d) };
        _bgPvImg!.Blur = SceneBlur(f.Framing);
        PublishBgFraming(f, $"blur {ArtFraming.BlurName(f.Framing.Blur)} ({how})");
        Log.Info($"Framing: blur → {ArtFraming.BlurName(f.Framing.Blur)} ({how}){(f.Edit is not null ? " (Edit background, saved on Done)" : " (draft)")}");
    }

    /// <summary>Keyboard on the result and while framing: X / M / Y / S / T / B and Page Up / Down (Enter, Esc and arrows arrive as pad commands).</summary>
    private bool V83PreviewKey(Key key)
    {
        if (!BgPreviewOpen || _bgFind is not { } f || f.CropMode) return false;
        if (f.FramingMode && !f.WithUi)
            switch (key)
            {
                case Key.M or Key.X: return V83PreviewPad(f, NavCommand.Menu);
                case Key.R or Key.Y: return V83PreviewPad(f, NavCommand.Details);
                case Key.T: return V83PreviewPad(f, NavCommand.Window);
                case Key.B: return V83PreviewPad(f, NavCommand.TriggerNext);
                case Key.PageUp: return V83PreviewPad(f, NavCommand.PrevTab);
                case Key.PageDown: return V83PreviewPad(f, NavCommand.NextTab);
                default: return false;
            }
        if (f.WithUi) return key is Key.T && V83PreviewPad(f, NavCommand.Window);
        switch (key)
        {
            case Key.X: return V83PreviewPad(f, NavCommand.Menu);
            case Key.S or Key.Y: return V83PreviewPad(f, NavCommand.Details);
            case Key.M: return V83PreviewPad(f, NavCommand.Window);
            case Key.PageUp: return V83PreviewPad(f, NavCommand.PrevTab);
            case Key.PageDown: return V83PreviewPad(f, NavCommand.NextTab);
        }
        return false;
    }

    /// <summary>v1.83.1 verification: the framing footer's lines and whether every action pill (glyph, label and outline) is inside the window,
    /// and whether the frame ends above the footer.</summary>
    private string V831FootState()
    {
        if (_v83FrameBar is not { IsVisible: true } || _v83FramePills is null || _bgPv is null) return "foot hidden";
        double W = _bgPv.ActualWidth, H = _bgPv.ActualHeight;
        var top = _v83FrameBar.TranslatePoint(new Point(), _bgPv).Y;
        var parts = new List<string>(); bool allIn = true;
        foreach (var p in _v83FramePills.Children.OfType<FrameworkElement>().Where(c => !PriorityFooterPanel.GetIsLeading(c) && c.IsVisible))
        {
            var a = p.TranslatePoint(new Point(), _bgPv); var b = p.TranslatePoint(new Point(p.ActualWidth, p.ActualHeight), _bgPv);
            bool inside = a.X >= -0.5 && a.Y >= -0.5 && b.X <= W + 0.5 && b.Y <= H + 0.5;
            allIn &= inside;
            parts.Add(FormattableString.Invariant($"{AutomationProperties.GetName(p)} {a.X:0},{a.Y:0}-{b.X:0},{b.Y:0}{(inside ? "" : " CLIPPED")}"));
        }
        double frameBottom = _bgPvImg is { } im ? H - im.Margin.Bottom : 0;
        return FormattableString.Invariant($"foot lines {_v83FramePills.Lines} top {top:0} frame bottom {frameBottom:0} {(frameBottom <= top + 0.5 ? "above" : "OVERLAPS")} pills {(allIn ? "all inside" : "SOME CLIPPED")} [{string.Join(" | ", parts)}]");
    }

    /// <summary>v1.83.1 verification: the sheet card's rectangle in window pixels, its centre offset from the TV viewport's and whether it fits.</summary>
    private string V831CardFit()
    {
        var host = TvSheet; double W = host.ActualWidth, H = host.ActualHeight;
        var a = TvSheetCard.TranslatePoint(new Point(), host); var b = TvSheetCard.TranslatePoint(new Point(TvSheetCard.ActualWidth, TvSheetCard.ActualHeight), host);
        double dx = (a.X + b.X) / 2 - W / 2, dy = (a.Y + b.Y) / 2 - H / 2;
        bool fits = a.X >= -0.5 && a.Y >= -0.5 && b.X <= W + 0.5 && b.Y <= H + 0.5;
        string focus = PadNavigator.FocusOf(this) is FrameworkElement fe && TvSheetCard.IsAncestorOf(fe) ? (fe.TranslatePoint(new Point(), host).Y >= a.Y - 0.5 && fe.TranslatePoint(new Point(0, fe.ActualHeight), host).Y <= b.Y + 0.5 ? "focus inside" : "FOCUS OUTSIDE") : "focus elsewhere";
        return FormattableString.Invariant($"rect {a.X:0},{a.Y:0}-{b.X:0},{b.Y:0} in {W:0}x{H:0} centre offset {dx:0},{dy:0} {(fits ? "fits" : "OFF SCREEN")} {focus}");
    }

    // ===================================================================================================================== verification

    private bool DebugV183(string verb, string name)
    {
        switch (verb)
        {
            case "gmstate": Log.Info($"Debug gmstate ({name}): {DescribeGameMenu()}"); return true;
            case "qmstate":
                Log.Info($"Debug qmstate ({name}): sheet {(TvSheetOpen ? $"'{_tvSheetName}' left {_sheetLeftPanel} title '{TvSheetTitle.Text}' sub '{TvSheetSubtitle.Text}' card {TvSheetCard.ActualWidth:0}x{TvSheetCard.ActualHeight:0} at x {TvSheetCard.TranslatePoint(new Point(), TvRoot).X:0} {V831CardFit()}" : "closed")}; " +
                         $"rows [{string.Join(", ", TvSheetRows.Children.OfType<Button>().Select(b => $"{(b.IsFocused ? "[F]" : "")}{AutomationProperties.GetName(b)}"))}]; shortcuts [{string.Join(",", _tvSheetShortcuts.Keys)}]; focus {PadNavigator.DescribeFocus(this)}");
                return true;
            case "bgstate":
                if (_bgFind is not { } f) { Log.Info($"Debug bgstate ({name}): none"); return true; }
                Log.Info($"Debug bgstate ({name}): '{f.Vm.Title}' purpose {f.Purpose}{(f.Edit is not null ? $" edit {f.Edit.Kind}" : "")}{(f.Related is not null ? $" related '{f.Related}'" : "")}{(f.LocalTitle is not null ? $" local '{f.LocalTitle}'" : "")}; query '{f.Query}' size {f.Size} shape {f.Shape}; hints [{string.Join(",", f.TagHints)}]; " +
                         $"hits {f.Hits.Count}; prov [{string.Join("; ", f.Prov.Values.Select(p => $"{p.Src} {p.State} {p.Found} tag {p.Tag}"))}]; results {(BgResultsOpen ? "open" : "closed")} focus {PadNavigator.DescribeFocus(this)}; " +
                         $"preview {(BgPreviewOpen ? $"{f.PvState} {f.Previewing?.Id} {(f.Previewing is { } ph ? $"#{f.Hits.IndexOf(ph) + 1}" : "")} framing {f.FramingMode} ui {f.WithUi} [{f.Framing.Describe()}] img blur {_bgPvImg?.Blur} soft {_bgPvImg?.LastSoftFilled}" : "closed")}; " +
                         $"pills [{string.Join(" | ", (_v83Pills?.Children.OfType<FrameworkElement>() ?? []).Concat(_v83FramePills?.Children.OfType<FrameworkElement>().Where(c => !PriorityFooterPanel.GetIsLeading(c)) ?? []).Where(e => e.IsVisible).Select(AutomationProperties.GetName))}]; counter '{(_v83Counter?.IsVisible == true ? _v83CounterText!.Text : "")}'; {V831FootState()}; info '{(_v83Info?.IsVisible == true ? _v83Info.Text : "")}'");
                return true;
            case "gmopen" or "qmopen" or "tvselect":
            {
                // verification: focus a title's poster by its name (prefix), then open its Game menu or Quick menu from that poster
                var who = name.Split('|')[0];
                var vm = _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(who, StringComparison.OrdinalIgnoreCase)) ?? _vm.Entries.FirstOrDefault(e => e.Title.Contains(who, StringComparison.OrdinalIgnoreCase));
                if (vm is null) { Log.Info($"Debug {verb} ({name}): no title like '{who}'"); return true; }
                FocusTvGame(vm, "cover");
                Dispatcher.BeginInvoke(() =>
                {
                    var at = PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot;
                    if (verb == "gmopen") OpenTvGameSheet(vm, at, at.Tag as string ?? "cover", null);
                    else if (verb == "qmopen") OpenTvLaunchSheet(vm, at, null);
                    Log.Info($"Debug {verb} ({name}): '{vm.Title}' from {PadNavigator.DescribeFocus(this)}");
                }, DispatcherPriority.Loaded);
                return true;
            }
            case "gmfocus":
                if (GameMenuOpen && GmSectionOf(name) is { } gsec && gsec != _gmSec) GmSelect(gsec, focusSide: false, "debug");
                Log.Info($"Debug gmfocus ({name}): {(GameMenuOpen && GmFocusControl(name) ? PadNavigator.DescribeFocus(this) : "not found")}");
                return true;
            case "sheetkey":
            {
                var row = _sheetRowKeys.FirstOrDefault(kv => kv.Value == name).Key;
                if (row is not null && row.IsEnabled) PadNavigator.SetFocus(row);
                Log.Info($"Debug sheetkey ({name}): {(row is null ? "no such row" : !row.IsEnabled ? "disabled" : PadNavigator.DescribeFocus(this))}");
                return true;
            }
            case "wantdd":
            {
                var card = _wantCards.FirstOrDefault(c => c.Item.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
                if (card is null) { Log.Info($"Debug wantdd ({name}): no saved title like that ({_wantCards.Count} cards)"); return true; }
                OpenWantDetails(card, "debug");
                Log.Info($"Debug wantdd ({name}): '{card.Item.Title}' {card.Item.VnId}");
                return true;
            }
            case "ddlayout":
            {
                double Y(FrameworkElement e) => e.IsVisible ? e.TranslatePoint(new Point(), TvRoot).Y : -1;
                Log.Info($"Debug ddlayout ({name}): open {TvDdOpen} '{DdRow?.Title}' opacity {TvDdInfo.Opacity:0.00} synopsis y {Y(TvDdSynScroll):0} actions y {Y(TvDdActions):0} links {TvDdLinks.Visibility}/{TvDdLinks.Children.Count} " +
                         $"tags {_mtDdTags?.Children.Count ?? -1} h {_mtDdTags?.ActualHeight ?? 0:0} cover {(DdRow?.Cover is null ? "none" : "shown")} focus {PadNavigator.DescribeFocus(this)}");
                return true;
            }
            case "efseries":
            {
                var vm = _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                if (vm is null) { Log.Info($"Debug efseries ({name}): none"); return true; }
                OpenTvDetails(vm, "cover", "debug efseries");
                var t = new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Normal, (s2, _) =>
                {
                    ((DispatcherTimer)s2!).Stop();
                    var b = TvDetailsActions.Children.OfType<Button>().Concat(TvDetailsInfo.Children.OfType<Button>()).FirstOrDefault(x => x.Tag is "ddseries");
                    if (b is null) { Log.Info($"Debug efseries ({name}): no Series button on '{vm.Title}' Details"); return; }
                    PadNavigator.SetFocus(b); PadNavigator.Activate(b);
                    Log.Info($"Debug efseries ({name}): Series opened from '{vm.Title}' (AppID {vm.Model.SteamAppId}, VNDB {vm.Model.VndbId})");
                }, Dispatcher);
                return true;
            }
            case "seriesstate":
                Log.Info($"Debug seriesstate ({name}): open {SeriesOpen} heading '{_seriesTitle?.Text}' focus {PadNavigator.DescribeFocus(this)} cards [{string.Join(", ", _seriesCards.Select(kv => $"{kv.Key}:{(kv.Value.Cover is null ? "no cover" : "cover")}"))}]");
                return true;
            case "hovermove":
            {
                // verification: a mouse move through the same rule as a real one (posted moves never reach WPF hover on the isolated desktop):
                // onto a labelled header button by name, or "none" (somewhere without a label)
                var hc = name.StartsWith("none", StringComparison.Ordinal) ? null : Controls.HoverLabel.Find(name.Split('|')[0]);
                var at = hc is not null ? hc.PointToScreen(new Point(hc.ActualWidth / 2, hc.ActualHeight / 2)) : new Point(5 + (_hoverN++ % 50), 5);
                Controls.HoverLabel.OnMouseAt(at, hc);
                Log.Info($"Debug hovermove ({name}): {(hc is null ? "no labelled button" : System.Windows.Automation.AutomationProperties.GetName(hc))} → label {Controls.HoverLabel.Describe()}");
                return true;
            }
            case "hoverstate": Log.Info($"Debug hoverstate ({name}): label {Controls.HoverLabel.Describe()}; focus {PadNavigator.DescribeFocus(this)}; header pick {TvHeadPick.Visibility} / {TvHeadPickLib.Visibility}"); return true;
            case "artctx": Log.Info($"Debug artctx ({name}): {(_artCtx is { } c ? $"{c.Id} {c.Purpose}" : "none")}"); return true;
        }
        return false;
    }
}
