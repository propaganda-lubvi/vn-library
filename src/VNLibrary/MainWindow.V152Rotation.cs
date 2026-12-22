using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.52 wallpaper rotations. "Add to rotation…" on the background preview keeps the verified original (a local copy in art\rotations,
/// with the framing chosen there) in a named set; Apply background stays the single-picture action. Sets are managed and assigned in the
/// title's artwork menu (Wallpaper rotation…): reorder, remove, add from search, a local file or the title's screenshots, framing per
/// picture, order (in order / shuffle), a timer, change on open, and the effect (crossfade, instant, gentle slide). One set can play on
/// several cards. Playback: the picture shown for a card (<see cref="RotationShown"/>) stands in for its single background everywhere
/// the background is drawn; the next one is decoded before the change and fades in above the current one (nothing goes to black, cards
/// and controls stay where they are). Rotation pauses while a background is previewed or framed; a timer or a late picture of one title
/// never changes another; an empty or unavailable set falls back to the title's own background.
/// </summary>
public partial class MainWindow
{
    /// <summary>Entry id → the rotation picture it shows now (path, framing); read off the UI thread by the art resolvers.</summary>
    internal static readonly ConcurrentDictionary<Guid, (string Path, ArtFraming? Framing)> RotationShown = new();
    private DispatcherTimer? _rotTimer;
    private Guid? _rotSubject;
    private (Guid Id, RotationEffect Effect)? _tvArtEffect;
    private Button? _bgPvRotate;
    private bool _rotPrimed;
    private Guid? _rotLastTitle;

    private WallpaperSetStore Rot => S.Rotations;

    private IEnumerable<EntryViewModel> AllCards() => VnEntriesAll().Concat(GameVmsAll());
    private IEnumerable<EntryViewModel> VnEntriesAll() => GamesActive ? _shelfVn : _vm.Entries;
    private IEnumerable<EntryViewModel> GameVmsAll() => GamesActive ? _vm.Entries : _shelfGames;

    /// <summary>Once: every assigned card gets its current picture (startup, so the first scene already shows it).</summary>
    private void PrimeRotations()
    {
        if (_rotPrimed) return;
        _rotPrimed = true;
        foreach (var (entry, _) in Rot.Doc.Assigned.ToList()) RefreshRotationShown(entry);
        if (Rot.Doc.Assigned.Count > 0) Log.Info($"Wallpaper rotation: {Rot.Doc.Sets.Count} set(s), {Rot.Doc.Assigned.Count} card(s) assigned, {RotationShown.Count} showing a set picture");
    }

    /// <summary>What a card shows from its set now (none: its own background is used).</summary>
    private void RefreshRotationShown(Guid entryId)
    {
        var set = Rot.SetOf(entryId);
        var cur = set is null ? null : WallpaperSetStore.CurrentOf(set, Rot.Doc.Current.TryGetValue(entryId, out var c) ? c : null, Rot.Playable);
        if (cur is not null && Rot.Resolve(cur) is { } p) RotationShown[entryId] = (p, cur.Framing);
        else RotationShown.TryRemove(entryId, out _);
    }

    /// <summary>Called whenever the scene follows a card: a new card may change picture on open and gets its own timer.</summary>
    private void NoteRotationSubject(Guid? entryId)
    {
        PrimeRotations();
        if (entryId == _rotSubject) return;
        _rotSubject = entryId;
        _rotTimer?.Stop();
        // v1.53 "On poster focus": the scene settling on a title after it showed another title is a return, and advances the set once.
        // A page without a title (Want to read, an empty filter) neither leaves nor returns; redraws of the same title, layout changes
        // and overlays don't reach here (same subject); titles only passed over while a direction is held never become the subject
        // (the scene waits until the selection rests, see UpdateTvArtForSelection).
        if (entryId is not Guid id) return;
        bool returned = _rotLastTitle is not null && _rotLastTitle != id; // v1.54 the first title after start is no return: its remembered picture stays
        _rotLastTitle = id;
        if (Rot.SetOf(id) is not { } set) return;
        if (set.ChangeOnOpen && returned && !RotationPaused)
        {
            Advance(id, set, "poster focus", transition: false); // the scene is about to load it
            _tvArtEffect = (id, set.Effect); // noted; v1.54 a return is a title change, so the scene uses the shared title Crossfade
        }
        if (set.IntervalSeconds > 0 && set.Entries.Count(Rot.Playable) > 1)
        {
            _rotTimer ??= new DispatcherTimer(DispatcherPriority.Background);
            _rotTimer.Tick -= RotationTick;
            _rotTimer.Tick += RotationTick;
            _rotTimer.Interval = TimeSpan.FromSeconds(DebugEnv("VNLIBRARY_DEBUG_ROTATION_SECONDS") is { } ds && int.TryParse(ds, out var dsec) && dsec > 0 ? dsec : set.IntervalSeconds);
            _rotTimer.Tag = id;
            _rotTimer.Start();
        }
    }

    /// <summary>Previewing or framing a background, or choosing one, holds the rotation where it is.</summary>
    private bool RotationPaused => _bgFind is not null || BgPreviewOpen || WallpaperViewerOpen || WallEditOpen; // v1.71 Edit current wallpaper too // v1.55 the wallpaper viewer holds it too

    private void RotationTick(object? sender, EventArgs e)
    {
        if (_rotTimer?.Tag is not Guid id) return;
        if (id != _rotSubject || !_tv) { _rotTimer.Stop(); return; } // another title by now: its own timer
        if (RotationPaused || TvSheetOpen && _tvSheetName.StartsWith("wallpaper", StringComparison.Ordinal)) { Log.Info("Wallpaper rotation: paused (preview, framing or the set is being edited)"); return; }
        if (Rot.SetOf(id) is not { } set) { _rotTimer.Stop(); return; }
        Advance(id, set, "timer", transition: true);
    }

    /// <summary>The next picture for a card: remembered, shown and (when it is the scene) faded in with the set's effect.</summary>
    private void Advance(Guid entryId, WallpaperSet set, string why, bool transition)
    {
        var cur = Rot.Doc.Current.TryGetValue(entryId, out var c) ? c : (Guid?)null;
        var next = WallpaperSetStore.Next(set, cur, Rot.Playable);
        if (next is null) { RotationShown.TryRemove(entryId, out _); return; }
        if (next.Id == cur && RotationShown.ContainsKey(entryId)) return;
        Rot.Doc.Current[entryId] = next.Id;
        Rot.Save();
        RefreshRotationShown(entryId);
        Log.Info($"Wallpaper rotation: '{CardTitle(entryId)}' → picture {set.Entries.IndexOf(next) + 1} of {set.Entries.Count} in “{set.Name}” ({why}, {WallpaperSetStore.EffectName(set.Effect)})");
        if (!transition) return;
        if (_vm.Selected?.Id == entryId && !GsDetailsOpen)
        {
            _tvArtEffect = (entryId, set.Effect);
            _heroKey = null;
            UpdateTvArt();
        }
        if (GsDetailsOpen && GdEntry()?.Id == entryId) { _gdBackFor = null; ShowGdBackdrop(); }
    }

    private string CardTitle(Guid id) => AllCards().FirstOrDefault(v => v.Id == id)?.Title ?? id.ToString("N")[..8];

    /// <summary>
    /// The scene's change to a rotation picture: the new one is already decoded; it fades in above the current one, which goes only
    /// after (no dip to the colour behind). Instant swaps at once; Gentle slide drifts the new picture in from the right while it fades.
    /// </summary>
    private void RotateTvArt(FrameworkElement back, FrameworkElement front, RotationEffect effect)
    {
        Panel.SetZIndex(back, 1); Panel.SetZIndex(front, 0);
        back.BeginAnimation(OpacityProperty, null); front.BeginAnimation(OpacityProperty, null);
        if (effect == RotationEffect.Instant || !Animate)
        {
            back.Opacity = 1; front.Opacity = 0;
            return;
        }
        back.Opacity = 0; front.Opacity = 1;
        var dur = Ms(effect == RotationEffect.Slide ? 1100 : 900);
        var fade = new DoubleAnimation(0, 1, dur) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } };
        fade.Completed += (_, _) => { if (back.Opacity > 0.99) { front.BeginAnimation(OpacityProperty, null); front.Opacity = 0; } };
        if (effect == RotationEffect.Slide)
        {
            var t = new TranslateTransform(Math.Max(24, back.ActualWidth * 0.035), 0);
            back.RenderTransform = t;
            var slide = new DoubleAnimation(0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            slide.Completed += (_, _) => back.RenderTransform = Transform.Identity;
            t.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        back.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- Add to rotation… (the background preview) ----------

    private void BuildBgRotationButton(Func<string, string, string, Action, bool, Button> btn) =>
        _bgPvRotate = btn("Add to rotation…", "bgpvrotate", "", () => { if (_bgFind is { } f) OpenAddToRotation(f, null); }, false);

    /// <summary>
    /// The verified original goes into a set (its own local copy, with this framing). The preview stays open afterwards.
    /// v1.56 the direct action comes first: with no rotation, <b>Create rotation for “title”</b> makes a set named after the title,
    /// adds this picture with its framing and assigns the set, in one action; with a rotation playing, <b>Add to current rotation</b>.
    /// Resume (a set this title had before), the other sets and New named set… stay available for alternate presets (adding there
    /// doesn't change what the title plays). The v1.52 "Use the set for this title" checkbox is gone.
    /// </summary>
    private void OpenAddToRotation(BgFind f, string? focusKey, bool? useForTitle = null)
    {
        if (f.PvState != "ready" || f.PreviewFile is not { } file || f.Previewing is not { } h) return;
        var cur = Rot.SetOf(f.Vm.Id);
        _bgPv!.Visibility = Visibility.Hidden; // the sheet sits under the full-screen page; the page comes back as it was
        var rows = new List<SheetRow>();
        bool InSet(WallpaperSet s) => s.Entries.Any(e => Rot.Resolve(e) is { } p && SameFile(p, file));
        string Count(WallpaperSet s) => $"{s.Entries.Count} picture{(s.Entries.Count == 1 ? "" : "s")}";
        if (cur is null)
        {
            rows.Add(new(null, false, $"Create rotation for {f.Vm.Title}", false, $"Create rotation for {f.Vm.Title}", () => CreateRotationFromPreview(f))
                { Key = "create", Primary = true, Glyph = "\uE710", Note = "New set with this picture, used now" });
            var (resume, inferred, _) = WallpaperSetStore.ResumeCandidate(Rot.Doc, f.Vm.Id, f.Vm.Title);
            if (resume is not null)
                rows.Add(new(null, false, $"Resume “{resume.Name}”", false, $"Resume {resume.Name}", () => AddPreviewToSet(f, resume, true))
                    { Key = "resume", Glyph = MenuGlyphs.Play, Note = $"{Count(resume)}{(InSet(resume) ? " · already in it" : "")} · {(inferred ? "named like this title" : "used before")}" });
        }
        else
            rows.Add(new(null, false, "Add to current rotation", false, $"Add to current rotation, {cur.Name}", () => AddPreviewToSet(f, cur, true))
                { Key = "current", Primary = true, Glyph = "\uE710", Note = $"“{cur.Name}” · {Count(cur)}{(InSet(cur) ? " · already in it" : "")}" });
        var others = Rot.Doc.Sets.Where(s => s != cur).ToList();
        if (others.Count > 0) rows.Add(new(null, false, "Other sets (alternate presets)", false, "", () => { }) { Heading = true });
        foreach (var set in others)
        {
            var s = set;
            rows.Add(new SheetRow(null, false, s.Name, false, $"Add to {s.Name}", () => AddPreviewToSet(f, s, false))
                { Key = s.Id.ToString("N"), Glyph = "\uE8B9", Note = $"{Count(s)}{(InSet(s) ? " · already in it" : "")} · used by {Rot.UsedBy(s.Id)}" });
        }
        rows.Add(new(null, false, "New named set…", false, "New named wallpaper set", () => AskName("New wallpaper set", UniqueSetName(f.Vm.Title), "Create", name =>
        {
            var s = new WallpaperSet { Name = name.Trim().Length > 0 ? name.Trim() : UniqueSetName(f.Vm.Title) };
            Rot.Doc.Sets.Add(s);
            Log.Info($"Wallpaper rotation: set “{s.Name}” created from the preview (named)");
            AddPreviewToSet(f, s, false);
        }, () => OpenAddToRotation(f, "new"), maxLength: 60)) { Key = "new", Glyph = "\uE710", Note = cur is null ? "A preset to use later" : "Kept beside the current one" });
        var thumb = new Image { Height = 150, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 14), Source = _bgPvImg?.Source, HorizontalAlignment = HorizontalAlignment.Center };
        OpenTvSheet("Add to rotation", $"{h.SourceName} · {(f.PvSize is { } px ? $"{px.W}×{px.H}" : h.Dimensions)} · {DescribeBgFraming(f.Framing)}", rows, _bgPvRotate!, "wallpaper add", focusKey: focusKey ?? (cur is null ? "create" : "current"),
            onCancel: () => BackToBgPreview(f), width: Math.Clamp(TvLayoutWidth() - 240, 640, 1000), hintColumn: true, preview: thumb);
    }

    private long _rotCreateAt;
    private Guid? _rotCreateFor;

    /// <summary>v1.56 one action: a set named after the title, this picture (with its framing) as its first, assigned to the title.
    /// A repeated press (double A, a second click before the sheet closed) never makes a second set: within 2 s, or once the title
    /// already plays a set, the picture goes to that set instead.</summary>
    private void CreateRotationFromPreview(BgFind f)
    {
        long now = Environment.TickCount64;
        if (Rot.SetOf(f.Vm.Id) is { } already)
        {
            Log.Info($"Wallpaper rotation: Create rotation for '{f.Vm.Title}' pressed again → it already plays “{already.Name}” (no second set)");
            AddPreviewToSet(f, already, true);
            return;
        }
        if (_rotCreateFor == f.Vm.Id && now - _rotCreateAt < 2000) { Log.Info("Wallpaper rotation: Create rotation ignored (repeated input)"); return; }
        _rotCreateFor = f.Vm.Id; _rotCreateAt = now;
        var s = new WallpaperSet { Name = UniqueSetName(f.Vm.Title) };
        Rot.Doc.Sets.Add(s);
        Log.Info($"Wallpaper rotation: Create rotation for '{f.Vm.Title}' → set “{s.Name}” (one action: picture + framing + assignment)");
        AddPreviewToSet(f, s, true);
    }

    /// <summary>The title as a set name; "Title (2)" when a set already has that name.</summary>
    private string UniqueSetName(string title)
    {
        string name = title.Trim().Length > 0 ? title.Trim() : "Wallpapers";
        if (!Rot.Doc.Sets.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
        for (int i = 2; ; i++) { var n = $"{name} ({i})"; if (!Rot.Doc.Sets.Any(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))) return n; }
    }

    private static bool SameFile(string a, string b)
    {
        try { var fa = new FileInfo(a); var fb = new FileInfo(b); return fa.Exists && fb.Exists && fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void BackToBgPreview(BgFind f)
    {
        if (_bgFind != f || _bgPv is null) return;
        _bgPv.Visibility = Visibility.Visible;
        UpdateBgPreviewChrome(f);
        PadNavigator.SetFocus(_bgPvRotate!);
        QueueTvHints();
    }

    private void AddPreviewToSet(BgFind f, WallpaperSet set, bool useForTitle)
    {
        if (f.PreviewFile is not { } file || f.Previewing is not { } h) { BackToBgPreview(f); return; }
        try
        {
            var rel = Rot.Store(file);
            var entry = new WallpaperSetEntry { File = rel, Framing = f.Framing.IsDefault ? null : f.Framing.Normalize(), Width = f.PvSize?.W ?? 0, Height = f.PvSize?.H ?? 0, Source = h.SourceName, Page = h.PageUrl.Length > 0 && !h.PageUrl.StartsWith("data:", StringComparison.Ordinal) ? h.PageUrl : null };
            var (inSet, added) = WallpaperSetStore.AddUnique(set, entry); // v1.54 never a second copy (rapid A, "already in it")
            if (useForTitle) Assign(f.Vm.Id, set, "Add to rotation");
            Rot.Save();
            if (!added && !SameFraming(inSet.Framing, f.Framing))
            {
                // v1.55 the same picture with another framing: an explicit choice, never a silent overwrite or a second copy
                int at = set.Entries.IndexOf(inSet) + 1;
                Log.Info($"Wallpaper rotation: {h.Source} {h.Id} is already picture {at} of “{set.Name}” with other framing ({(inSet.Framing is { } of ? DescribeBgFraming(of) : "centred Fill")} vs {DescribeBgFraming(f.Framing)}); asking");
                OpenTvSheet("Already in this set", $"Picture {at} of {set.Entries.Count} in “{set.Name}” is framed differently",
                [
                    new(null, false, "Update framing", false, "Update framing", () => { UpdateRotationEntryFraming(f, set, inSet, "Add to rotation"); BackToBgPreview(f); }) { Key = "update", Primary = true, Glyph = MenuGlyphs.Edit, Note = $"Use {DescribeBgFraming(f.Framing)} · still {set.Entries.Count} pictures" },
                    new(null, false, "Keep its framing", false, "Keep its framing", () => { ShowTvToast("Already in this rotation", ok: true, sub: $"“{set.Name}” · framing kept"); BackToBgPreview(f); }) { Key = "keep", Glyph = MenuGlyphs.Back, Note = inSet.Framing is { } kf ? DescribeBgFraming(kf) : "Centred, Fill" },
                ], _bgPvRotate!, "wallpaper reframe", onCancel: () => BackToBgPreview(f), width: Math.Clamp(TvLayoutWidth() - 300, 600, 900), hintColumn: true);
                return;
            }
            if (!added)
            {
                Log.Info($"Wallpaper rotation: {h.Source} {h.Id} is already picture {set.Entries.IndexOf(inSet) + 1} of “{set.Name}” → nothing added ({set.Entries.Count} pictures)");
                ShowTvToast("Already in this rotation", ok: true, sub: $"“{set.Name}” · {set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}");
                _vm.SetStatus($"Already in “{set.Name}” ({set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}); nothing added.");
                BackToBgPreview(f);
                return;
            }
            foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
            Log.Info($"Wallpaper rotation: {h.Source} {h.Id} ({entry.Width}x{entry.Height}, {DescribeBgFraming(f.Framing)}) added to “{set.Name}” as picture {set.Entries.Count} → {rel}{(useForTitle ? $"; used by '{f.Vm.Title}'" : "")}");
            ShowTvToast($"Added to “{set.Name}”", ok: true, sub: $"{set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}");
            _vm.SetStatus($"Added to “{set.Name}” ({set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")}). Apply background still sets a single picture.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Wallpaper rotation: picture not stored", ex);
            _vm.SetStatus($"The picture couldn't be stored: {ex.Message}", error: true);
        }
        BackToBgPreview(f);
    }

    private void Assign(Guid entryId, WallpaperSet? set, string how)
    {
        if (set is null) { Rot.Doc.Assigned.Remove(entryId); Rot.Doc.Current.Remove(entryId); }
        else { Rot.Doc.Assigned[entryId] = set.Id; Rot.Doc.LastAssigned[entryId] = set.Id; } // v1.55 remembered for Resume
        Rot.Save();
        RefreshRotationShown(entryId);
        Log.Info($"Wallpaper rotation: '{CardTitle(entryId)}' → {(set is null ? "no set (its own background)" : $"“{set.Name}”")} ({how})");
        if (_rotSubject == entryId) { _rotSubject = null; NoteRotationSubject(entryId); }
        if (_vm.Selected?.Id == entryId && !BgPreviewOpen) { _heroKey = null; UpdateTvArt(); }
    }

    // ---------- Wallpaper rotation… (the title's artwork menu) ----------

    /// <summary>
    /// Which set this title plays (or none), and new sets. v1.56 each set is listed once, with its picture count, how many titles use
    /// it and the active checkmark: A assigns it to this title; Right (or a click on its chevron) opens its actions (Edit, Rename,
    /// Save set to My Artwork, Delete) without changing the assignment, and B there comes back to the same row.
    /// </summary>
    private void OpenRotationSheet(EntryViewModel vm, FrameworkElement anchor, Action back, string? focusKey = null)
    {
        var mine = Rot.SetOf(vm.Id);
        var rows = new List<SheetRow>
        {
            new(null, false, "None (single background)", mine is null, "No wallpaper set", () => { Assign(vm.Id, null, "menu"); OpenRotationSheet(vm, anchor, back, "none"); })
                { Key = "none", Stay = true, SavedText = "Selected", Glyph = "\uE91B", Note = string.IsNullOrEmpty(vm.Model.BackgroundFile) ? "Automatic artwork" : "Its own background" },
        };
        foreach (var set in Rot.Doc.Sets)
        {
            var s = set;
            int avail = s.Entries.Count(Rot.Available), used = Rot.UsedBy(s.Id);
            string key = "use" + s.Id.ToString("N");
            rows.Add(new SheetRow(null, false, s.Name, mine == s, $"Use {s.Name}", () => { Assign(vm.Id, s, "Choose a set"); OpenRotationSheet(vm, anchor, back, key); })
            {
                Key = key, Stay = true, SavedText = "Selected", Glyph = "\uE8B9",
                Note = $"{s.Entries.Count} picture{(s.Entries.Count == 1 ? "" : "s")}{(avail < s.Entries.Count ? $" ({s.Entries.Count - avail} missing)" : "")} · used by {used} title{(used == 1 ? "" : "s")}",
                Side = () => OpenRotationSetActions(s, vm, anchor, back), SideName = "Set actions",
            });
        }
        rows.Add(new(null, false, "New set…", false, "New wallpaper set", () => AskName("New wallpaper set", UniqueSetName(vm.Title), "Create", name =>
        {
            var s = new WallpaperSet { Name = name.Trim().Length > 0 ? name.Trim() : UniqueSetName(vm.Title) };
            Rot.Doc.Sets.Add(s); Rot.Save();
            Log.Info($"Wallpaper rotation: set “{s.Name}” created");
            OpenRotationSetSheet(s, vm, anchor, back, "search");
        }, () => OpenRotationSheet(vm, anchor, back, "new"), maxLength: 60)) { Key = "new", Glyph = "\uE710", Note = "Then add pictures" });
        OpenTvSheet("Choose a set", $"{vm.Title} · A uses a set · → its actions", rows, anchor, "wallpaper rotation", back: back, focusKey: focusKey, onCancel: back,
            width: Math.Clamp(TvLayoutWidth() - 200, 640, 1060), hintColumn: true);
    }

    /// <summary>v1.56 a set's actions from Choose a set (the title's assignment is left as it is). B: the same row of Choose a set.</summary>
    private void OpenRotationSetActions(WallpaperSet set, EntryViewModel vm, FrameworkElement anchor, Action outerBack, string? focusKey = null)
    {
        string rowKey = "use" + set.Id.ToString("N");
        void BackToList() => OpenRotationSheet(vm, anchor, outerBack, Rot.Doc.Sets.Contains(set) ? rowKey : null);
        void Again(string k) => OpenRotationSetActions(set, vm, anchor, outerBack, k);
        int used = Rot.UsedBy(set.Id);
        int unsaved = SetPicturesNotInMyArt(set, vm);
        var rows = new List<SheetRow>
        {
            new(null, false, "Edit…", false, $"Edit {set.Name}", () => OpenRotationSetSheet(set, vm, anchor, outerBack, null, setBack: () => Again("edit")))
                { Key = "edit", Glyph = MenuGlyphs.Edit, Opens = true, Note = "Pictures, framing, playback" },
            new(null, false, "Rename…", false, $"Rename {set.Name}", () => AskName("Rename set", set.Name, "Rename", n =>
            {
                if (n.Trim().Length > 0) { Log.Info($"Wallpaper rotation: set “{set.Name}” renamed “{n.Trim()}”"); set.Name = n.Trim(); }
                Rot.Save(); Again("rename");
            }, () => Again("rename"), maxLength: 60)) { Key = "rename", Glyph = "\uE8AC" },
            new(null, false, "Save set to My Artwork", false, "Save set to My Artwork", () => { SaveSetToMyArtwork(set, vm, () => Again("saveset")); })
                { Key = "saveset", Stay = true, Glyph = MenuGlyphs.Save, Enabled = set.Entries.Count > 0,
                  Note = set.Entries.Count == 0 ? "No pictures yet" : unsaved == 0 ? "All already saved" : $"{unsaved} of {set.Entries.Count} not saved" },
            new(null, false, "Delete…", false, $"Delete {set.Name}", () => OpenTvSheet($"Delete “{set.Name}”?",
                used == 0 ? "No title uses this set. Pictures used elsewhere are kept."
                    : $"{used} title{(used == 1 ? " uses" : "s use")} this set; {(used == 1 ? "it goes" : "they go")} back to {(used == 1 ? "its" : "their")} own background. Pictures used elsewhere are kept.",
            [
                new(null, false, "Delete set", false, "Delete set", () => DeleteRotationSet(set, () => OpenRotationSheet(vm, anchor, outerBack, null))) { Glyph = MenuGlyphs.Remove, Key = "delete", Note = used == 0 ? "Unused" : $"Used by {used}" },
                new(null, false, "Keep it", false, "Keep the set", () => Again("delete")) { Glyph = MenuGlyphs.Back, Key = "keep" },
            ], anchor, "wallpaper delete", back: () => Again("delete"), focusKey: "keep", onCancel: () => Again("delete"), hintColumn: true))
                { Key = "delete", Glyph = MenuGlyphs.Remove, Note = $"Used by {used} title{(used == 1 ? "" : "s")}" },
        };
        Log.Info($"Wallpaper rotation: actions for “{set.Name}” (assignment of '{vm.Title}' unchanged: {Rot.SetOf(vm.Id)?.Name ?? "none"})");
        OpenTvSheet($"“{set.Name}”", $"{set.Entries.Count} picture{(set.Entries.Count == 1 ? "" : "s")} · used by {used} title{(used == 1 ? "" : "s")}{(Rot.SetOf(vm.Id) == set ? $" · {vm.Title} uses it" : "")}",
            rows, anchor, "wallpaper set actions", back: BackToList, focusKey: focusKey, onCancel: BackToList, hintColumn: true);
    }

    /// <summary>One set: its pictures (A: move, frame, remove), Add from search / a file / screenshots, playback, assignment, rename, delete.</summary>
    private void OpenRotationSetSheet(WallpaperSet set, EntryViewModel vm, FrameworkElement anchor, Action outerBack, string? focusKey, Action? setBack = null)
    {
        void Again(string k) => OpenRotationSetSheet(set, vm, anchor, outerBack, k, setBack);
        void Back() { if (setBack is not null) setBack(); else OpenRotationSheet(vm, anchor, outerBack, "edit" + set.Id.ToString("N")); } // v1.54 opened from the game menu: back to it
        var rows = new List<SheetRow> { new(null, false, $"Pictures · {set.Entries.Count}", false, "", () => { }) { Heading = true } };
        for (int i = 0; i < set.Entries.Count; i++)
        {
            var e = set.Entries[i];
            var path = Rot.Resolve(e);
            bool ok = path is not null && File.Exists(path);
            rows.Add(new SheetRow(null, false, $"{i + 1}. {(e.Width > 0 ? $"{e.Width}×{e.Height}" : "Picture")}", false, $"Picture {i + 1} of {set.Entries.Count}", () => OpenRotationEntrySheet(set, e, vm, anchor, outerBack, setBack is null ? null : k => Again(k)))
            {
                Key = "e" + e.Id.ToString("N"), Opens = true, Sub = $"{e.Source ?? "local"} · {(e.Framing is { } fr ? DescribeBgFraming(fr) : "centred, Fill")}", Note = ok ? null : "Missing",
                ThumbShape = SheetThumb.Wide, Thumb = ok ? () => Task.FromResult<string?>(path) : null, ThumbFraming = e.Framing, /* v1.61.2 as framed */ Glyph = ok ? null : "",
            });
        }
        rows.Add(new(null, false, "Add from search…", false, "Add from search", () => OpenBgFind(vm, anchor, () => Again("search"))) { Key = "search", Glyph = MenuGlyphs.Search, Opens = true, Note = "Preview, then Add to rotation" });
        rows.Add(new(null, false, "Add a local file…", false, "Add a local file", () => AddRotationFile(set, vm, () => Again("file"))) { Key = "file", Glyph = MenuGlyphs.Picture, Note = "PNG, JPEG, WebP…" });
        rows.Add(new(null, false, "Add from screenshots…", false, "Add from this title's screenshots", () => OpenRotationShots(set, vm, anchor, () => Again("shots"), null)) { Key = "shots", Glyph = "", Opens = true, Note = "This title's screenshots" });
        rows.Add(new(null, false, "Playback", false, "", () => { }) { Heading = true });
        rows.Add(new(null, false, $"Order: {(set.Order == RotationOrder.Shuffle ? "Shuffle" : "In order")}", false, "Order", () => { set.Order = set.Order == RotationOrder.Shuffle ? RotationOrder.Ordered : RotationOrder.Shuffle; Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” order → {set.Order}"); Again("order"); })
            { Key = "order", Stay = true, Glyph = "", Note = set.Order == RotationOrder.Shuffle ? "A: in order" : "A: shuffle" });
        rows.Add(new(null, false, $"Change every: {WallpaperSetStore.IntervalName(set.IntervalSeconds)}", false, "Change every", () =>
        {
            var iv = WallpaperSetStore.Intervals; int at = Array.IndexOf(iv, set.IntervalSeconds);
            set.IntervalSeconds = iv[(at + 1) % iv.Length]; Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” timer → {WallpaperSetStore.IntervalName(set.IntervalSeconds)}");
            if (_rotSubject is Guid sid && Rot.SetOf(sid) == set) { _rotSubject = null; NoteRotationSubject(sid); }
            Again("timer");
        }) { Key = "timer", Stay = true, Glyph = "", Note = "While the title is shown" });
        rows.Add(new(null, false, "Change on poster focus", set.ChangeOnOpen, "Change on poster focus", () => { set.ChangeOnOpen = !set.ChangeOnOpen; Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” change on poster focus → {(set.ChangeOnOpen ? "on" : "off")}"); Again("open"); })
            { Key = "open", Stay = true, SavedText = "On", Glyph = "", Note = "Next picture each time you come back to this title" });
        rows.Add(new(null, false, $"Effect: {WallpaperSetStore.EffectName(set.Effect)}", false, "Effect", () => { set.Effect = (RotationEffect)(((int)set.Effect + 1) % 3); Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” effect → {WallpaperSetStore.EffectName(set.Effect)}"); Again("effect"); })
            { Key = "effect", Stay = true, Glyph = "", Sub = WallpaperSetStore.EffectHelp(set.Effect), Note = $"A: {WallpaperSetStore.EffectName((RotationEffect)(((int)set.Effect + 1) % 3))}" });
        rows.Add(new(null, false, "Set", false, "", () => { }) { Heading = true });
        bool usedHere = Rot.SetOf(vm.Id) == set;
        rows.Add(new(null, false, usedHere ? $"Stop using for {vm.Title}" : $"Use for {vm.Title}", false, usedHere ? "Stop using for this title" : "Use for this title", () => { Assign(vm.Id, usedHere ? null : set, "set page"); Again("assign"); })
            { Key = "assign", Stay = true, Glyph = usedHere ? "" : "", Note = $"Used by {Rot.UsedBy(set.Id)} card{(Rot.UsedBy(set.Id) == 1 ? "" : "s")}" });
        rows.Add(new(null, false, "Rename…", false, "Rename set", () => AskName("Rename set", set.Name, "Rename", n => { if (n.Trim().Length > 0) set.Name = n.Trim(); Rot.Save(); Again("rename"); }, () => Again("rename"), maxLength: 60)) { Key = "rename", Glyph = MenuGlyphs.Edit });
        rows.Add(new(null, false, "Delete set…", false, "Delete set", () => OpenTvSheet($"Delete “{set.Name}”?", $"Used by {Rot.UsedBy(set.Id)} card(s); they go back to their own background. Pictures used elsewhere are kept.",
        [
            new(null, false, "Delete set", false, "Delete set", () => DeleteRotationSet(set, Back)) { Glyph = MenuGlyphs.Remove, Key = "delete" },
            new(null, false, "Keep it", false, "Keep the set", () => Again("delete")) { Glyph = MenuGlyphs.Back, Key = "keep" },
        ], anchor, "wallpaper delete", back: () => Again("delete"), focusKey: "keep", onCancel: () => Again("delete"), hintColumn: true)) { Key = "delete", Glyph = MenuGlyphs.Remove });
        OpenTvSheet($"“{set.Name}”", $"Wallpaper set · {vm.Title}", rows, anchor, "wallpaper set", back: Back, focusKey: focusKey ?? (set.Entries.Count > 0 ? "e" + set.Entries[0].Id.ToString("N") : "search"), onCancel: Back,
            width: Math.Clamp(TvLayoutWidth() - 200, 640, 1060), hintColumn: true);
    }

    private void OpenRotationEntrySheet(WallpaperSet set, WallpaperSetEntry e, EntryViewModel vm, FrameworkElement anchor, Action outerBack, Action<string>? toMenu = null)
    {
        void Back(string k) { if (toMenu is not null) toMenu(k); else OpenRotationSetSheet(set, vm, anchor, outerBack, k); } // v1.54 the game menu's thumbnails come back to themselves
        int i = set.Entries.IndexOf(e);
        var path = Rot.Resolve(e);
        // v1.58 this picture into My Artwork, directly under its preview (the set's pool file is reused: no copy, no duplicate); its
        // source and the set's framing stay as they are. Already there: says so.
        static string N(string f) => f.Replace('/', '\\').ToLowerInvariant();
        bool inMyArt = MyArt.For(ArtOwner(vm)).Any(a => N(a.File) == N(e.File));
        var rows = new List<SheetRow>
        {
            inMyArt
                ? new(null, false, "In My Artwork", true, "In My Artwork", () => OpenRotationEntrySheet(set, e, vm, anchor, outerBack, toMenu)) { Key = "keep", Glyph = MenuGlyphs.Save, SavedText = "Saved", Note = "Already kept for this title", Stay = true }
                : new(null, false, "Save to My Artwork", false, "Save to My Artwork", () =>
                {
                    if (!Rot.Available(e)) { ShowTvToast("This picture is missing", ok: false); return; }
                    var (_, existed) = MyArt.Add(ArtOwner(vm), e.File, e.Width, e.Height, e.Source ?? $"wallpaper set “{set.Name}”", e.Page);
                    if (!existed) MyArt.Save();
                    Log.Info($"My Artwork: '{vm.Title}' picture {i + 1} of “{set.Name}” {(existed ? "was already there" : "saved")} ({e.File}; {MyArtCount(vm)} item(s))");
                    ShowTvToast(existed ? "Already in My Artwork" : "Saved to My Artwork", ok: true, sub: $"Picture {i + 1} of “{set.Name}”");
                    OpenRotationEntrySheet(set, e, vm, anchor, outerBack, toMenu);
                }) { Key = "keep", Glyph = MenuGlyphs.Save, Primary = true, Enabled = path is not null && File.Exists(path), Note = "This picture only", Stay = true },
            new(null, false, "Move up", false, "Move up", () => { WallpaperSetStore.Move(set, e.Id, -1); Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” picture moved to {set.Entries.IndexOf(e) + 1}"); Back("e" + e.Id.ToString("N")); }) { Key = "up", Glyph = "", Enabled = i > 0 },
            new(null, false, "Move down", false, "Move down", () => { WallpaperSetStore.Move(set, e.Id, 1); Rot.Save(); Log.Info($"Wallpaper rotation: “{set.Name}” picture moved to {set.Entries.IndexOf(e) + 1}"); Back("e" + e.Id.ToString("N")); }) { Key = "down", Glyph = "", Enabled = i < set.Entries.Count - 1 },
            new(null, false, "Adjust framing…", false, "Adjust framing", () => FrameRotationEntry(set, e, vm, anchor, outerBack, toMenu)) { Key = "frame", Glyph = "", Enabled = path is not null && File.Exists(path), Note = e.Framing is { } fr ? DescribeBgFraming(fr) : "Centred, Fill" },
            new(null, false, e.Skipped ? "Include in rotation" : "Skip in rotation", false, e.Skipped ? "Include in rotation" : "Skip in rotation", () => // v1.83
            {
                e.Skipped = !e.Skipped;
                if (e.Skipped) foreach (var (card, curId) in Rot.Doc.Current.ToList()) if (curId == e.Id) Rot.Doc.Current.Remove(card);
                Rot.Save();
                foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
                Log.Info($"Wallpaper rotation: “{set.Name}” picture {set.Entries.IndexOf(e) + 1} {(e.Skipped ? "skipped" : "included again")}");
                if (_vm.Selected is { } sel && Rot.SetOf(sel.Id) == set) { _heroKey = null; UpdateTvArt(); }
                Back("e" + e.Id.ToString("N"));
            }) { Key = "skip", Glyph = "", Note = e.Skipped ? "Shown again when the set changes" : "Kept in the set, not shown" },
            new(null, false, "Remove from set", false, "Remove from set", () => RemoveRotationEntry(set, e, () => Back(i < set.Entries.Count ? "e" + set.Entries[Math.Min(i, set.Entries.Count - 1)].Id.ToString("N") : "search"))) { Key = "remove", Glyph = MenuGlyphs.Remove, Note = "The file stays while another set or card uses it" },
        };
        OpenTvSheet($"Picture {i + 1} of {set.Entries.Count}", $"{e.Source ?? "local"} · {e.Width}×{e.Height}", rows, anchor, "wallpaper entry", back: () => Back("e" + e.Id.ToString("N")), onCancel: () => Back("e" + e.Id.ToString("N")), hintColumn: true, focusKey: "keep",
            preview: path is not null && File.Exists(path) ? WallPreview(path, e.Framing) : null); // v1.61.2 the saved turn, crop and framing (1.61.1 showed the file as stored)
    }

    private void RemoveRotationEntry(WallpaperSet set, WallpaperSetEntry e, Action then)
    {
        set.Entries.Remove(e);
        foreach (var (card, cur) in Rot.Doc.Current.ToList()) if (cur == e.Id) Rot.Doc.Current.Remove(card);
        Rot.Save();
        CollectArtPool(); // v1.53 covers and My Artwork count as used too
        foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
        Log.Info($"Wallpaper rotation: picture removed from “{set.Name}” ({set.Entries.Count} left)");
        if (_vm.Selected is { } sel && Rot.SetOf(sel.Id) == set) { _heroKey = null; UpdateTvArt(); }
        then();
    }

    private void DeleteRotationSet(WallpaperSet set, Action then)
    {
        foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) { Rot.Doc.Assigned.Remove(card); Rot.Doc.Current.Remove(card); RotationShown.TryRemove(card, out _); }
        Rot.Doc.Sets.Remove(set);
        Rot.Save();
        CollectArtPool(); // v1.53 covers and My Artwork count as used too
        Log.Info($"Wallpaper rotation: set “{set.Name}” deleted");
        _heroKey = null; UpdateTvArt();
        then();
    }

    private void AddRotationFile(WallpaperSet set, EntryViewModel vm, Action then)
    {
        string? file;
        if (DebugPickImage is { Length: > 0 } dbg) { file = dbg == "cancel" ? null : dbg; DebugPickImage = null; Log.Info($"Debug: image file picker → {file ?? "cancelled"}"); }
        else if (DebugHooks) { file = null; Log.Info("Debug: image file picker cancelled (no real dialog in a test window)"); }
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = $"Add a picture to {set.Name}", Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff|All files|*.*", CheckFileExists = true };
            file = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (file is not null) AddRotationPicture(set, vm, file, "local file", null);
        then();
    }

    /// <summary>A picture already on this PC (a file or a screenshot) into a set, after checking it really is a picture.</summary>
    private bool AddRotationPicture(WallpaperSet set, EntryViewModel vm, string file, string source, string? page)
    {
        if (Art.PixelSize(file) is not { } px) { _vm.SetStatus("That file isn't a picture this app can read.", error: true); return false; }
        try
        {
            var rel = Rot.Store(file);
            var (inSet, added) = WallpaperSetStore.AddUnique(set, new WallpaperSetEntry { File = rel, Width = px.Width, Height = px.Height, Source = source, Page = page }); // v1.54
            if (!added)
            {
                Log.Info($"Wallpaper rotation: {source} {rel} is already picture {set.Entries.IndexOf(inSet) + 1} of “{set.Name}” → nothing added");
                ShowTvToast("Already in this rotation", ok: true, sub: $"“{set.Name}” · {set.Entries.Count} pictures");
                _vm.SetStatus($"Already in “{set.Name}”; nothing added.");
                return false;
            }
            Rot.Save();
            foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
            Log.Info($"Wallpaper rotation: {source} {px.Width}x{px.Height} added to “{set.Name}” as picture {set.Entries.Count} → {rel}");
            _vm.SetStatus($"Added to “{set.Name}” ({set.Entries.Count} pictures).");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.SetStatus($"The picture couldn't be stored: {ex.Message}", error: true); return false; }
    }

    /// <summary>This title's screenshots on this PC: its own captures, Steam's screenshot folder, and cached VNDB / catalog screenshots.</summary>
    private List<(string Path, string Source)> TitleShotFiles(EntryViewModel vm)
    {
        var list = new List<(string, string)>();
        static IEnumerable<string> Pics(string? dir) => dir is not null && Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp").OrderByDescending(File.GetLastWriteTimeUtc)
            : [];
        foreach (var p in Pics(S.Paths.ScreenshotsDir(vm.Id)).Take(30)) list.Add((p, "my screenshot"));
        foreach (var p in Pics(vm.SteamShotsFolder).Take(30)) list.Add((p, "Steam screenshot"));
        if (vm.Model.Vndb?.Screenshots is { } vs) foreach (var s in vs.Take(30)) if (S.Screenshots.TryGet(s.Url) is { } p && File.Exists(p)) list.Add((p, "VNDB screenshot"));
        if (GamesActive && FindMeta(vm.Id)?.CatalogId is { } cid && S.Games.ReadInfo(cid) is { } info)
            foreach (var s in info.Shots) if (S.Paths.ResolveArt(s.File) is { } p && File.Exists(p)) list.Add((p, "catalog screenshot"));
        return list.DistinctBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).Take(60).ToList();
    }

    private void OpenRotationShots(WallpaperSet set, EntryViewModel vm, FrameworkElement anchor, Action back, string? focusKey)
    {
        var shots = TitleShotFiles(vm);
        var rows = new List<SheetRow>();
        for (int i = 0; i < shots.Count; i++)
        {
            var (path, src) = shots[i];
            bool inSet = set.Entries.Any(e => Rot.Resolve(e) is { } p && SameFile(p, path));
            var px = Art.PixelSize(path);
            rows.Add(new SheetRow(null, false, px is { } s ? $"{s.Width}×{s.Height}" : "Screenshot", inSet, $"Screenshot {i + 1}, {src}", () =>
            {
                if (!inSet) AddRotationPicture(set, vm, path, src, null);
                OpenRotationShots(set, vm, anchor, back, "s" + i);
            }) { Key = "s" + i, Stay = true, SavedText = "In the set", Sub = src, ThumbShape = SheetThumb.Wide, Thumb = () => Task.FromResult<string?>(path) });
        }
        if (rows.Count == 0) rows.Add(new(null, false, "No screenshots on this PC yet", false, "No screenshots", () => { }) { Enabled = false, Glyph = "" });
        OpenTvSheet("Add from screenshots", $"{set.Name} · A adds a screenshot", rows, anchor, "wallpaper shots", back: back, focusKey: focusKey, onCancel: back,
            width: Math.Clamp(TvLayoutWidth() - 200, 640, 1060), hintColumn: true);
    }

    /// <summary>A set picture's own framing, on the same full-screen preview (Save framing instead of Apply background).</summary>
    private void FrameRotationEntry(WallpaperSet set, WallpaperSetEntry e, EntryViewModel vm, FrameworkElement anchor, Action outerBack, Action<string>? toMenu = null)
    {
        if (Rot.Resolve(e) is not { } path || !File.Exists(path)) return;
        void Back() => OpenRotationEntrySheet(set, e, vm, anchor, outerBack, toMenu);
        CleanBgPreviews(null);
        var q = ImageSearch.ShortTitle(vm.Title) is { Length: > 0 } st ? st : vm.Title;
        var f = _bgFind = new BgFind { Vm = vm, Anchor = anchor, Back = Back, Vn = !GamesActive, Query = q, DefaultQuery = q, RotationSet = set, RotationEntry = e, StartFraming = e.Framing };
        Log.Info($"Wallpaper rotation: framing picture {set.Entries.IndexOf(e) + 1} of “{set.Name}”");
        StartBgPreview(f, new BgHit(BgSource.File, e.Id.ToString("N"), path, path, "", e.Width, e.Height, null), "rotation");
    }

    /// <summary>Save framing (rotation picture): the framing goes to the set entry; the title's own background is untouched.</summary>
    private void SaveRotationFraming(BgFind f)
    {
        if (f.RotationEntry is not { } e || f.RotationSet is not { } set) return;
        if (f.FramingMode) { f.FramingBefore = null; _pad.LeftStickCaptured = false; }
        e.Framing = f.Framing.IsDefault ? null : f.Framing.Normalize();
        Rot.Save();
        foreach (var card in Rot.Doc.Assigned.Where(kv => kv.Value == set.Id).Select(kv => kv.Key).ToList()) RefreshRotationShown(card);
        Log.Info($"Wallpaper rotation: picture {set.Entries.IndexOf(e) + 1} of “{set.Name}” framing → {(e.Framing is { } fr ? DescribeBgFraming(fr) : "default")}");
        _vm.SetStatus("Framing saved for this picture.");
        EndBgPreview(f, "Save framing", resume: false);
        f.Back();
    }
}
