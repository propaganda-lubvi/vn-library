using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Controls;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Storage;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.26 personal tags, saved filters and user smart collections.
/// - Tags are the user's own labels (kept on this PC only; never VNDB's tags). Assign from a game's menu (Desktop: right click →
///   Tags; TV: X → Tags). Create, rename and delete from the same places or from the filter.
/// - The Library filter knows favorites, reading status, tags, source and launch history. A filter can be saved with a name,
///   applied later, updated to the current criteria, renamed or deleted.
/// - A user smart collection is a named rule built from the very same criteria (the same editor), shown as a tile in My
///   Collections with its rule; membership is computed, so it follows every change to a game at once.
/// All three live in preview-data.json sections of their own, which older builds never rewrite.
/// </summary>
public partial class MainWindow
{
    private void InitPersonal()
    {
        try
        {
            var tags = new TagSet(S.Store.LoadTags());
            var saved = new NamedFilterSet("Saved filter", S.Store.LoadNamed(PreviewSidecar.SavedFiltersSection));
            var smart = new NamedFilterSet("Smart collection", S.Store.LoadNamed(PreviewSidecar.SmartCollectionsSection));
            var (_, active) = S.Store.LoadCollections();
            _vm.LoadPersonal(tags, saved, smart, active);
            Log.Info($"Personal: {tags.Items.Count} tag(s), {saved.Items.Count} saved filter(s), {smart.Items.Count} smart collection(s)");
        }
        catch (Exception ex) { Log.Error("Could not read tags, saved filters or smart collections", ex); }
        _vm.Tags.Changed += () => { SavePersonal("tags"); PersonalChanged(); };
        _vm.SavedFilters.Changed += () => { SavePersonal("saved filters"); _vm.RefreshPersonal(); };
        _vm.SmartRules.Changed += () => { SavePersonal("smart collections"); PersonalChanged(); };
        _vm.Entries.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove && _vm.Tags.Prune(_vm.Entries.Select(x => x.Id)) > 0)
                Log.Info("Tags: removed editions taken off their tags");
            else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add) _vm.RefreshPersonal();
        };
    }

    private void SavePersonal(string what)
    {
        try
        {
            S.Store.SaveTags(_vm.Tags.Items);
            S.Store.SaveNamed(PreviewSidecar.SavedFiltersSection, _vm.SavedFilters.Items);
            S.Store.SaveNamed(PreviewSidecar.SmartCollectionsSection, _vm.SmartRules.Items);
        }
        catch (Exception ex) { Log.Error($"Could not save {what}", ex); _vm.SetStatus($"Couldn't save your {what}. Details are in the log.", error: true); }
    }

    /// <summary>Membership, counts, labels and the TV lists follow a tag or rule change at once.</summary>
    private void PersonalChanged()
    {
        _vm.RefreshPersonal();
        if (_tv) { RefreshTvLists("tags or rules changed"); UpdateTvFilterBar(); UpdateTvCollectionHead(); }
    }

    // ---------- Names (Desktop: the small name dialog; TV: the on-screen keyboard) ----------

    /// <summary>Asks for a name. TV Mode uses the on-screen keyboard (B cancels, ≡ / Done keeps); the desktop a small dialog.</summary>
    /// <param name="maxLength">Longest text (names: 60); <paramref name="freeText"/> keeps the text as typed (a bookmark note), trimmed only.</param>
    private void AskName(string title, string initial, string ok, Action<string> done, Action? cancelled = null, int maxLength = CollectionSet.MaxNameLength, bool freeText = false,
        bool secret = false, string? note = null)
    {
        if (!_tv)
        {
            var name = secret ? Views.NameDialog.AskSecret(this, title, note ?? "", ok) : Views.NameDialog.Ask(this, title, freeText ? "Text" : "Name", initial, ok);
            if (name is null) cancelled?.Invoke(); else done(name);
            return;
        }
        _nameBox ??= new TextBox();
        _nameBox.MaxLength = maxLength;
        System.Windows.Automation.AutomationProperties.SetName(_nameBox, title);
        _nameBox.Text = initial;
        _oskTitle = title;
        _oskSecret = secret; _oskNote = note; // v1.50
        _oskDone = (keep, text) =>
        {
            var clean = freeText ? text.Trim() : CollectionSet.CleanName(text);
            if (keep && (clean.Length > 0 || freeText)) done(clean);
            else cancelled?.Invoke();
        };
        OpenOsk(_nameBox, title);
    }
    private TextBox? _nameBox;

    // ---------- Tags: create, rename, delete, assign ----------

    private void ToggleTag(Guid tagId, EntryViewModel vm)
    {
        if (_vm.Tags.Get(tagId) is not { } t) return;
        bool now = _vm.Tags.Toggle(tagId, vm.Id);
        Log.Info($"Tag '{t.Name}': {vm.Id} ('{vm}') {(now ? "added" : "removed")}");
        _vm.SetStatus(now ? $"Tagged \"{vm.Title}\" #{t.Name}." : $"Removed #{t.Name} from \"{vm.Title}\".");
    }

    /// <summary>New tag (optionally given to a game right away).</summary>
    private void NewTag(EntryViewModel? assignTo, Action? after = null)
    {
        AskName("New tag", "", "Create", name =>
        {
            bool existed = _vm.Tags.Find(name) is not null;
            var t = _vm.Tags.Create(name);
            if (t is null) { after?.Invoke(); return; }
            Log.Info($"Tag {(existed ? "reused" : "created")}: '{t.Name}'{(assignTo is null ? "" : $" for '{assignTo}'")}");
            if (assignTo is not null) { _vm.Tags.Assign(t.Id, assignTo.Id); _vm.SetStatus($"Tagged \"{assignTo.Title}\" #{t.Name}."); }
            else _vm.SetStatus(existed ? $"#{t.Name} already exists." : $"Created #{t.Name}. Tag games from their menu (Tags).");
            after?.Invoke();
        }, after);
    }

    private void RenameTag(Guid id, Action? after = null)
    {
        if (_vm.Tags.Get(id) is not { } t) return;
        string old = t.Name;
        AskName($"Rename #{old}", old, "Rename", name =>
        {
            if (_vm.Tags.Rename(id, name)) { Log.Info($"Tag renamed: '{old}' → '{t.Name}'"); _vm.SetStatus($"Renamed #{old} to #{t.Name}."); }
            else if (_vm.Tags.Find(name) is { } other && other.Id != id) _vm.SetStatus($"There is already a tag #{other.Name}.", error: true);
            after?.Invoke();
        }, after);
    }

    /// <summary>Deletes a tag after confirming; filters and smart collections stop asking for it (they're never deleted with it).</summary>
    private void DeleteTag(Guid id, Action? after = null, bool confirmed = false)
    {
        if (_vm.Tags.Get(id) is not { } t) return;
        int games = _vm.Tags.Count(id, _vm.Entries.Select(x => x.Id).ToHashSet());
        string what = $"Delete the tag #{t.Name}?";
        string detail = games == 0 ? "No games have it." : $"{games} game{(games == 1 ? "" : "s")} lose{(games == 1 ? "s" : "")} the tag; the games stay in your library.";
        // Rules that ask only for this tag keep asking for it (they show nothing until edited) rather than widening to every game.
        var stuck = _vm.SmartRules.UsingTag(id).Concat(_vm.SavedFilters.UsingTag(id)).Where(f => f.Filter.Tags!.Count == 1).Select(f => $"“{f.Name}”").ToList();
        if (stuck.Count > 0) detail += $" {string.Join(", ", stuck)} will show no games until you edit {(stuck.Count == 1 ? "its" : "their")} rule.";
        if (!confirmed && !_tv)
        {
            if (MessageBox.Show(this, $"{what}\n\n{detail}", "Delete tag", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { after?.Invoke(); return; }
        }
        else if (!confirmed)
        {
            var anchor = PadNavigator.FocusOf(this) as FrameworkElement ?? TvRoot;
            OpenTvSheet(what, detail, new List<SheetRow>
            {
                new(null, false, "Delete tag", false, $"Delete tag {t.Name}", () => DeleteTag(id, after, confirmed: true)) { Glyph = "", Key = "delete" },
                new(null, false, "Keep it", false, "Keep the tag", () => after?.Invoke()) { Glyph = "", Primary = true, Key = "keep" },
            }, anchor, "delete tag", back: after, focusKey: "keep", onCancel: after, width: TvMenuWidth);
            return;
        }
        string name = t.Name;
        int rules = _vm.SavedFilters.ForgetTag(id) + _vm.SmartRules.ForgetTag(id);
        if (_vm.Filter.Tags?.Contains(id) == true) _vm.Filter = _vm.Filter.WithoutTag(id);
        _vm.Tags.Delete(id);
        Log.Info($"Tag deleted: '{name}' ({games} game(s); {rules} saved filter(s) / smart collection(s) no longer ask for it)");
        _vm.SetStatus($"Deleted #{name}.{(rules > 0 ? $" {rules} filter{(rules == 1 ? "" : "s")} no longer use it." : "")}");
        after?.Invoke();
    }

    /// <summary>Desktop game menu: Tags submenu (tick to add or remove; New tag adds it to this game; Manage tags).</summary>
    private void FillTagsMenu(MenuItem item, EntryViewModel vm)
    {
        item.Items.Clear();
        foreach (var t in _vm.Tags.Sorted)
        {
            var id = t.Id;
            bool has = _vm.Tags.Has(id, vm.Id);
            var mi = Item("#" + t.Name, null, () => ToggleTag(id, vm), check: has);
            if (!has) mi.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = "", FontSize = 14, Foreground = (Brush)FindResource("MutedBrush") };
            System.Windows.Automation.AutomationProperties.SetName(mi, $"{(has ? "Tagged" : "Add tag")} {t.Name}");
            item.Items.Add(mi);
        }
        if (item.Items.Count > 0) item.Items.Add(new Separator());
        item.Items.Add(Item("New tag…", "", () => NewTag(vm)));
        if (_vm.Tags.Items.Count > 0)
        {
            var manage = Item("Rename or delete a tag", "", () => { });
            foreach (var t in _vm.Tags.Sorted)
            {
                var id = t.Id;
                var sub = new MenuItem { Header = "#" + t.Name, Style = (Style)FindResource("VnMenuItem") };
                sub.Items.Add(Item("Rename…", "", () => RenameTag(id)));
                sub.Items.Add(Item("Delete…", "", () => DeleteTag(id)));
                manage.Items.Add(sub);
            }
            item.Items.Add(manage);
        }
        int n = _vm.Tags.Of(vm.Id).Count();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = "Tags" });
        if (n > 0) head.Children.Add(new TextBlock { Text = _vm.Tags.Label(vm.Id), FontSize = 11.5, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("MutedBrush") });
        item.Header = head;
        System.Windows.Automation.AutomationProperties.SetName(item, n > 0 ? $"Tags: {_vm.Tags.Label(vm.Id)}" : "Tags");
    }

    /// <summary>TV game menu › Tags: A adds or removes (the page stays open), New tag (on-screen keyboard), rename or delete.</summary>
    private void OpenTvGameTags(EntryViewModel vm, FrameworkElement anchor, string part, Guid? rowId, string? focusKey = null)
    {
        var restore = TvGameRestore(vm, part, rowId);
        void Again(string key) => OpenTvGameTags(vm, anchor, part, rowId, key);
        var rows = new List<SheetRow>();
        foreach (var t in _vm.Tags.Sorted)
        {
            var id = t.Id;
            bool has = _vm.Tags.Has(id, vm.Id);
            rows.Add(new SheetRow(null, false, "#" + t.Name, has, $"{(has ? "Tagged" : "Add tag")} {t.Name}", () => { ToggleTag(id, vm); Again(id.ToString()); })
                { Glyph = has ? null : "", SavedText = "Tagged", Stay = true, Key = id.ToString() });
        }
        rows.Add(new SheetRow(null, false, "New tag…", false, "New tag", () => NewTag(vm, () => Again("new"))) { Glyph = "", Primary = _vm.Tags.Items.Count == 0, Key = "new" });
        if (_vm.Tags.Items.Count > 0)
            rows.Add(new SheetRow(null, false, "Rename or delete a tag…", false, "Rename or delete a tag", () => OpenTvManageTags(() => Again("manage"))) { Glyph = "", Opens = true, Key = "manage" });
        string sub = _vm.Tags.Items.Count == 0 ? $"{vm.Title} · your own labels, kept on this PC" : $"{vm.Title} · A adds or removes";
        OpenTvSheet("Tags", sub, rows, anchor, "game menu: tags", back: () => OpenTvGameSheet(vm, anchor, part, rowId, "tags"), focusKey: focusKey, onCancel: restore, width: TvMenuWidth);
    }

    /// <summary>TV: every tag (with its game count) → Rename… / Delete….</summary>
    private void OpenTvManageTags(Action back, string? focusKey = null)
    {
        var anchor = _tvSheetAnchor ?? TvRoot;
        var ids = _vm.Entries.Select(x => x.Id).ToHashSet();
        var rows = new List<SheetRow>();
        foreach (var t in _vm.Tags.Sorted)
        {
            var id = t.Id;
            int n = _vm.Tags.Count(id, ids);
            rows.Add(new SheetRow(null, false, "#" + t.Name, false, $"Tag {t.Name}", () => OpenTvTagPage(id, () => OpenTvManageTags(back, id.ToString())))
                { Glyph = "", Note = n == 0 ? "No games" : n == 1 ? "1 game" : $"{n} games", Opens = true, Key = id.ToString() });
        }
        if (rows.Count == 0) { back(); return; }
        OpenTvSheet("Tags", "Rename or delete (games keep everything else)", rows, anchor, "manage tags", back: back, focusKey: focusKey, onCancel: back, width: TvMenuWidth);
    }

    private void OpenTvTagPage(Guid id, Action back)
    {
        if (_vm.Tags.Get(id) is not { } t) { back(); return; }
        var anchor = _tvSheetAnchor ?? TvRoot;
        OpenTvSheet("#" + t.Name, "Personal tag", new List<SheetRow>
        {
            new(null, false, "Rename…", false, $"Rename tag {t.Name}", () => RenameTag(id, () => OpenTvTagPage(id, back))) { Glyph = "", Key = "rename" },
            new(null, false, "Delete…", false, $"Delete tag {t.Name}", () => DeleteTag(id, back)) { Glyph = "", Key = "delete" },
        }, anchor, "tag", back: back, onCancel: back, width: TvMenuWidth);
    }

    // ---------- The filter editor (Library filter and smart collection rules share it) ----------

    /// <summary>Desktop: the filter menu's extra sections (tags, source, played) for a filter held by <paramref name="get"/> / <paramref name="set"/>.</summary>
    private void AddFilterSections(ContextMenu menu, Func<LibraryFilter> get, Action<LibraryFilter> set)
    {
        MenuItem Toggle(string header, Func<LibraryFilter, bool> isOn, Func<LibraryFilter, LibraryFilter> flip, string auto)
        {
            var mi = new MenuItem { Header = header, Style = (Style)FindResource("VnMenuItem"), StaysOpenOnClick = true };
            void Paint() { bool v = isOn(get()); mi.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = v ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") }; mi.FontWeight = v ? FontWeights.SemiBold : FontWeights.Normal; }
            Paint();
            mi.Click += (_, _) => { set(flip(get())); foreach (var other in menu.Items.OfType<MenuItem>()) (other.Tag as Action)?.Invoke(); };
            mi.Tag = (Action)Paint; // every toggle repaints after any change (Source / Played behave like radio buttons)
            System.Windows.Automation.AutomationProperties.SetName(mi, auto);
            return mi;
        }
        if (_vm.Tags.Items.Count > 0)
        {
            menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Tags", Tag = "Games with any ticked tag" });
            foreach (var t in _vm.Tags.Sorted)
            {
                var id = t.Id;
                menu.Items.Add(Toggle("#" + t.Name, f => f.Tags?.Contains(id) == true, f => f.WithTag(id, f.Tags?.Contains(id) != true), $"Filter: tag {t.Name}"));
            }
        }
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Source", Tag = "Neither ticked: both" });
        menu.Items.Add(Toggle("Steam", f => f.Source == SourceFilter.Steam, f => f with { Source = f.Source == SourceFilter.Steam ? SourceFilter.Any : SourceFilter.Steam }, "Filter: Steam"));
        menu.Items.Add(Toggle("Local games (non-Steam)", f => f.Source == SourceFilter.Local, f => f with { Source = f.Source == SourceFilter.Local ? SourceFilter.Any : SourceFilter.Local }, "Filter: Local games (non-Steam)"));
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Played", Tag = "Neither ticked: both" });
        menu.Items.Add(Toggle("Played", f => f.Played == PlayedFilter.Played, f => f with { Played = f.Played == PlayedFilter.Played ? PlayedFilter.Any : PlayedFilter.Played }, "Filter: Played"));
        menu.Items.Add(Toggle("Never played", f => f.Played == PlayedFilter.NeverPlayed, f => f with { Played = f.Played == PlayedFilter.NeverPlayed ? PlayedFilter.Any : PlayedFilter.NeverPlayed }, "Filter: Never played"));
    }

    /// <summary>Desktop filter menu, bottom part: saved filters (apply, save, update, rename, delete) and Save as smart collection.</summary>
    private void AddSavedFilterItems(ContextMenu menu)
    {
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Saved filters", Tag = _vm.SavedFilters.Items.Count == 0 ? "Name the current filter to reuse it" : "Click one to apply it" });
        var active = _vm.ActiveSavedFilterId;
        foreach (var f in _vm.SavedFilters.Sorted)
        {
            var id = f.Id;
            menu.Items.Add(Item(f.Name, "", () => ApplySavedFilter(id, "filter menu"), check: id == active, note: f.Filter.Describe(_vm.TagName)));
        }
        if (_vm.HasActiveFilter)
            menu.Items.Add(Item("Save current filter…", "", () => SaveCurrentFilter()));
        if (_vm.SavedFilters.Get(_lastSavedFilter) is { } last)
        {
            var lid = last.Id;
            if (!last.Filter.SameAs(_vm.Filter) && _vm.HasActiveFilter)
                menu.Items.Add(Item($"Update “{last.Name}” to the current filter", "", () => UpdateSavedFilter(lid)));
            menu.Items.Add(Item($"Rename “{last.Name}”…", "", () => RenameSavedFilter(lid)));
            menu.Items.Add(Item($"Delete “{last.Name}”…", "", () => DeleteSavedFilter(lid)));
        }
        if (_vm.HasActiveFilter)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Save as smart collection…", "", () => NewSmartCollection(_vm.Filter, "filter menu"), note: "a tile in My Collections"));
        }
    }

    /// <summary>The saved filter last applied or saved (the menus offer to update, rename or delete it).</summary>
    private Guid? _lastSavedFilter;

    private void ApplySavedFilter(Guid id, string how)
    {
        if (_vm.SavedFilters.Get(id) is not { } f) return;
        _vm.Filter = f.Filter;
        _vm.ActiveSavedFilterId = id;
        _lastSavedFilter = id;
        Log.Info($"Saved filter applied ({how}): '{f.Name}' = {f.Filter.Describe(_vm.TagName)}");
        _vm.SetStatus($"Showing “{f.Name}”: {f.Filter.Describe(_vm.TagName)}.");
        if (_tv) { RefreshTvLists("saved filter"); UpdateTvFilterBar(); }
    }

    private void SaveCurrentFilter(Action? after = null)
    {
        var filter = _vm.Filter;
        AskName("Save filter", _vm.SavedFilters.UniqueName(filter.Describe(_vm.TagName)), "Save", name =>
        {
            var f = _vm.SavedFilters.Create(name, filter);
            if (f is not null)
            {
                _vm.ActiveSavedFilterId = f.Id; _lastSavedFilter = f.Id;
                Log.Info($"Saved filter created: '{f.Name}' = {filter.Describe(_vm.TagName)}");
                _vm.SetStatus($"Saved the filter “{f.Name}”. Open it from Filter any time.");
            }
            after?.Invoke();
        }, after);
    }

    private void UpdateSavedFilter(Guid id)
    {
        if (_vm.SavedFilters.Get(id) is not { } f) return;
        if (_vm.SavedFilters.Update(id, _vm.Filter))
        {
            _vm.ActiveSavedFilterId = id;
            Log.Info($"Saved filter updated: '{f.Name}' = {f.Filter.Describe(_vm.TagName)}");
            _vm.SetStatus($"Updated “{f.Name}”.");
        }
    }

    private void RenameSavedFilter(Guid id, Action? after = null)
    {
        if (_vm.SavedFilters.Get(id) is not { } f) return;
        string old = f.Name;
        AskName("Rename saved filter", old, "Rename", name => { if (_vm.SavedFilters.Rename(id, name)) Log.Info($"Saved filter renamed: '{old}' → '{f.Name}'"); after?.Invoke(); }, after);
    }

    private void DeleteSavedFilter(Guid id, Action? after = null, bool confirmed = false)
    {
        if (_vm.SavedFilters.Get(id) is not { } f) return;
        if (!confirmed && !_tv && MessageBox.Show(this, $"Delete the saved filter “{f.Name}”?\n\nThe current Library filter stays as it is.", "Delete saved filter", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { after?.Invoke(); return; }
        if (!confirmed && _tv)
        {
            OpenTvSheet($"Delete “{f.Name}”?", "The current Library filter stays as it is.", new List<SheetRow>
            {
                new(null, false, "Delete saved filter", false, $"Delete saved filter {f.Name}", () => DeleteSavedFilter(id, after, confirmed: true)) { Glyph = "", Key = "delete" },
                new(null, false, "Keep it", false, "Keep it", () => after?.Invoke()) { Glyph = "", Primary = true, Key = "keep" },
            }, _tvSheetAnchor ?? TvRoot, "delete saved filter", back: after, focusKey: "keep", onCancel: after, width: TvMenuWidth);
            return;
        }
        string name = f.Name;
        _vm.SavedFilters.Delete(id);
        if (_lastSavedFilter == id) _lastSavedFilter = null;
        Log.Info($"Saved filter deleted: '{name}'");
        _vm.SetStatus($"Deleted the saved filter “{name}”.");
        after?.Invoke();
    }

    // ---------- TV: the full filter as a sheet ----------

    /// <summary>
    /// TV filter: the status choices as before, then More filters (favorites, tags, source, played), Saved filters and Save as smart
    /// collection. Every page is a sheet page; B goes back one page, and to the filter button at the end.
    /// </summary>
    private void OpenTvFilterSheet(FrameworkElement anchor, string? focusKey = null)
    {
        var current = _vm.Filter.StatusPick;
        var rows = StatusChoice.Picker.Select(c => new SheetRow(c.Status, !c.IsAll && c.Status is not null, c.Label, current == c, $"Show: {c.Label}", () =>
        {
            _vm.Filter = _vm.Filter.WithStatus(c);
            Log.Info($"Status filter: {c.Label} (TV Mode); search '{_vm.SearchText}'");
        }) { Key = c.Label }).ToList();
        string more = _vm.Filter with { Statuses = null } is var rest && rest.IsActive ? rest.Describe(_vm.TagName) : "";
        rows.Add(new SheetRow(null, false, "More", false, "", () => { }) { Heading = true });
        rows.Add(new SheetRow(null, false, "More filters…", false, "More filters", () => OpenTvRuleEditor(null, anchor, () => OpenTvFilterSheet(anchor, "more")))
            { Glyph = "", Note = more.Length > 0 ? more : "Favorites, tags, source", Opens = true, Key = "more" });
        int saved = _vm.SavedFilters.Items.Count;
        rows.Add(new SheetRow(null, false, "Saved filters…", false, "Saved filters", () => OpenTvSavedFilters(anchor, () => OpenTvFilterSheet(anchor, "saved")))
            { Glyph = "", Note = _vm.SavedFilters.Get(_vm.ActiveSavedFilterId)?.Name ?? (saved == 0 ? "None yet" : $"{saved}"), Opens = true, Key = "saved" });
        if (_vm.HasActiveFilter)
            rows.Add(new SheetRow(null, false, "Save as smart collection…", false, "Save as smart collection", () => NewSmartCollection(_vm.Filter, "TV filter")) { Glyph = "", Key = "smart" });
        OpenTvSheet("Show", "Works together with the search", rows, anchor, "status filter", focusKey: focusKey ?? current?.Label);
    }

    private void OpenTvSavedFilters(FrameworkElement anchor, Action back, string? focusKey = null)
    {
        void Again(string key) => OpenTvSavedFilters(anchor, back, key);
        var active = _vm.ActiveSavedFilterId;
        var rows = new List<SheetRow>();
        foreach (var f in _vm.SavedFilters.Sorted)
        {
            var id = f.Id;
            rows.Add(new SheetRow(null, false, f.Name, id == active, $"Saved filter {f.Name}", () => OpenTvSavedFilterPage(id, anchor, () => Again(id.ToString())))
                { Glyph = "", Note = f.Filter.Describe(_vm.TagName), SavedText = "On", Opens = true, Key = id.ToString() });
        }
        if (_vm.HasActiveFilter)
            rows.Add(new SheetRow(null, false, "Save current filter…", false, "Save current filter", () => SaveCurrentFilter(() => Again("save"))) { Glyph = "", Primary = rows.Count == 0, Key = "save" });
        if (rows.Count == 0)
            rows.Add(new SheetRow(null, false, "Choose a filter first, then save it here", false, "No saved filters", () => back()) { Glyph = "", Enabled = false, Key = "none" });
        OpenTvSheet("Saved filters", _vm.HasActiveFilter ? $"Current: {_vm.Filter.Describe(_vm.TagName)}" : "No filter is on", rows, anchor, "saved filters", back: back, focusKey: focusKey, onCancel: back, width: TvMenuWidth);
    }

    private void OpenTvSavedFilterPage(Guid id, FrameworkElement anchor, Action back)
    {
        if (_vm.SavedFilters.Get(id) is not { } f) { back(); return; }
        var rows = new List<SheetRow>
        {
            new(null, false, "Apply", false, $"Apply {f.Name}", () => ApplySavedFilter(id, "TV")) { Glyph = "", Primary = true, Key = "apply" },
        };
        if (_vm.HasActiveFilter && !f.Filter.SameAs(_vm.Filter))
            rows.Add(new SheetRow(null, false, "Update to the current filter", false, $"Update {f.Name}", () => { _lastSavedFilter = id; UpdateSavedFilter(id); OpenTvSavedFilterPage(id, anchor, back); })
                { Glyph = "", Note = _vm.Filter.Describe(_vm.TagName), Key = "update" });
        rows.Add(new SheetRow(null, false, "Rename…", false, $"Rename {f.Name}", () => RenameSavedFilter(id, () => OpenTvSavedFilterPage(id, anchor, back))) { Glyph = "", Key = "rename" });
        rows.Add(new SheetRow(null, false, "Delete…", false, $"Delete {f.Name}", () => DeleteSavedFilter(id, back)) { Glyph = "", Key = "delete" });
        OpenTvSheet(f.Name, f.Filter.Describe(_vm.TagName), rows, anchor, "saved filter", back: back, onCancel: back, width: TvMenuWidth);
    }

    /// <summary>
    /// TV rule editor: favorites, every tag, source and played (toggles; the page stays open). <paramref name="smartId"/> null edits
    /// the Library filter live; otherwise a draft of that smart collection's rule, saved with Save rule (with its live game count).
    /// </summary>
    private void OpenTvRuleEditor(Guid? smartId, FrameworkElement anchor, Action back, string? focusKey = null, LibraryFilter? draft = null)
    {
        bool smart = smartId is not null;
        var rule = smart ? draft ?? _vm.SmartRules.Get(smartId)?.Filter ?? LibraryFilter.None : _vm.Filter;
        void Set(LibraryFilter f, string key)
        {
            if (smart) OpenTvRuleEditor(smartId, anchor, back, key, f);
            else { _vm.Filter = f; Log.Info($"TV filter: {f.Describe(_vm.TagName)}"); if (_tv) { RefreshTvLists("filter"); UpdateTvFilterBar(); } OpenTvRuleEditor(null, anchor, back, key); }
        }
        var rows = new List<SheetRow>();
        if (smart)
        {
            int n = _vm.Entries.Count(e => rule.Matches(e.Model, _vm.TagsOf));
            rows.Add(new SheetRow(null, false, "Save rule", false, "Save rule", () => SaveSmartRule(smartId!.Value, rule))
                { Glyph = "", Primary = true, Note = CollectionMosaic.CountText(n), Key = "save" });
            rows.Add(new SheetRow(null, false, "Reading status", false, "", () => { }) { Heading = true });
            foreach (ReadingStatus? st in ReadingStatusText.All.Cast<ReadingStatus?>().Append(null))
            {
                var s = st;
                bool on = rule.Statuses?.Contains(s) == true;
                rows.Add(new SheetRow(s, s is not null, ReadingStatusText.Name(s), on, $"Rule: status {ReadingStatusText.Name(s)}", () => Set(rule.WithStatusToggled(s), "st" + ReadingStatusText.Name(s)))
                    { SavedText = "On", Stay = true, Key = "st" + ReadingStatusText.Name(s) });
            }
        }
        rows.Add(new SheetRow(null, false, "Favorites", false, "", () => { }) { Heading = true });
        rows.Add(new SheetRow(null, false, "Favorites only", rule.FavoritesOnly, "Favorites only", () => Set(rule with { FavoritesOnly = !rule.FavoritesOnly }, "fav"))
            { Glyph = rule.FavoritesOnly ? null : "", SavedText = "On", Stay = true, Key = "fav" });
        rows.Add(new SheetRow(null, false, "Tags (any of)", false, "", () => { }) { Heading = true });
        foreach (var t in _vm.Tags.Sorted)
        {
            var id = t.Id;
            bool on = rule.Tags?.Contains(id) == true;
            rows.Add(new SheetRow(null, false, "#" + t.Name, on, $"Filter: tag {t.Name}", () => Set(rule.WithTag(id, !on), id.ToString()))
                { Glyph = on ? null : "", SavedText = "On", Stay = true, Key = id.ToString() });
        }
        rows.Add(new SheetRow(null, false, "New tag…", false, "New tag", () => NewTag(null, () => OpenTvRuleEditor(smartId, anchor, back, "newtag", draft))) { Glyph = "", Key = "newtag" });
        rows.Add(new SheetRow(null, false, "Source", false, "", () => { }) { Heading = true });
        foreach (var (src, label) in new[] { (SourceFilter.Any, "Any source"), (SourceFilter.Steam, "Steam"), (SourceFilter.Local, "Local games (non-Steam)") })
            rows.Add(new SheetRow(null, false, label, rule.Source == src, $"Source: {label}", () => Set(rule with { Source = src }, "src" + src))
                { Glyph = rule.Source == src ? null : "", SavedText = "On", Stay = true, Key = "src" + src });
        rows.Add(new SheetRow(null, false, "Played", false, "", () => { }) { Heading = true });
        foreach (var (pl, label) in new[] { (PlayedFilter.Any, "Played or not"), (PlayedFilter.Played, "Played"), (PlayedFilter.NeverPlayed, "Never played") })
            rows.Add(new SheetRow(null, false, label, rule.Played == pl, $"Played: {label}", () => Set(rule with { Played = pl }, "pl" + pl))
                { Glyph = rule.Played == pl ? null : "", SavedText = "On", Stay = true, Key = "pl" + pl });
        if (!smart && _vm.HasActiveFilter)
            rows.Add(new SheetRow(null, false, "Clear all filters", false, "Clear all filters", () => { _vm.Filter = LibraryFilter.None; if (_tv) { RefreshTvLists("filter cleared"); UpdateTvFilterBar(); } OpenTvRuleEditor(null, anchor, back, "clear"); })
                { Glyph = "", Key = "clear" });
        string title = smart ? $"Rule: {_vm.SmartRules.Get(smartId)?.Name}" : "More filters";
        string sub = smart ? rule.RuleText(_vm.TagName) : _vm.HasActiveFilter ? $"Now: {_vm.Filter.Describe(_vm.TagName)}" : "All games";
        OpenTvSheet(title, sub, rows, anchor, smart ? "smart rule" : "more filters", back: back, focusKey: focusKey ?? (smart ? "save" : "fav"), onCancel: back, width: TvMenuWidth);
    }

    // ---------- User smart collections ----------

    /// <summary>Names a new smart collection whose rule is <paramref name="rule"/>, then offers to open it.</summary>
    private void NewSmartCollection(LibraryFilter rule, string how)
    {
        AskName("New smart collection", _vm.SmartRules.UniqueName(rule.IsActive ? rule.Describe(_vm.TagName) : "Smart collection"), "Create", name =>
        {
            var c = _vm.SmartRules.Create(name, rule);
            if (c is null) return;
            Log.Info($"Smart collection created ({how}): '{c.Name}' = {rule.RuleText(_vm.TagName)}");
            int n = _vm.CollectionCount(c.Id);
            _vm.SetStatus($"Created the smart collection “{c.Name}” ({CollectionMosaic.CountText(n)}). It updates by itself.");
            if (_tv)
            {
                var anchor = TvCollectionButton.IsVisible ? TvCollectionButton : (FrameworkElement)TvRoot;
                Dispatcher.BeginInvoke(() => OpenTvSheet($"Created “{c.Name}”", $"{rule.RuleText(_vm.TagName)} · {CollectionMosaic.CountText(n)}. It follows every change to your games.", new List<SheetRow>
                {
                    new(null, false, "Open it", false, $"Open {c.Name}", () => { _vm.Filter = LibraryFilter.None; OpenCollectionInLibrary(c.Id, "after create"); }) { Glyph = "", Primary = true, Key = "open" },
                    new(null, false, "Not now", false, "Not now", () => { }) { Glyph = "", Key = "notnow" },
                }, anchor, "smart created", width: TvMenuWidth), DispatcherPriority.Loaded);
            }
            else if (MessageBox.Show(this, $"Created the smart collection “{c.Name}”.\n\nRule: {rule.RuleText(_vm.TagName)} ({CollectionMosaic.CountText(n)}). It follows every change to your games.\n\nOpen it now? (The Library filter is cleared so you see the whole collection.)",
                         "Smart collection created", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            { _vm.Filter = LibraryFilter.None; OpenCollectionInLibrary(c.Id, "after create"); }
        });
    }

    /// <summary>My Collections › New smart collection: a name first, then its rule in the editor (Save rule keeps it).</summary>
    private void NewEmptySmart(FrameworkElement anchor)
    {
        AskName("New smart collection", _vm.SmartRules.UniqueName("Smart collection"), "Next", name =>
        {
            var c = _vm.SmartRules.Create(name, LibraryFilter.None);
            if (c is null) return;
            Log.Info($"Smart collection created (My Collections): '{c.Name}'; choosing its rule");
            if (_tv)
            {
                if (TvCollectionsOpen) OpenTvCollectionsPage(c.Id, "new smart");
                var tile = TvCollectionsGrid.Children.OfType<Button>().FirstOrDefault(b => b.DataContext is CollectionTile { Id: Guid g } && g == c.Id) ?? anchor;
                Dispatcher.BeginInvoke(() => OpenTvRuleEditor(c.Id, tile, () => OpenTvCollectionsPage(c.Id, "rule editor closed")), DispatcherPriority.Loaded);
            }
            else
            {
                if (DeskCollectionsOpen) OpenDeskCollectionsPage("new smart", c.Id);
                Dispatcher.BeginInvoke(() =>
                {
                    var tile = DeskCollectionsGrid.Children.OfType<Button>().FirstOrDefault(b => b.DataContext is CollectionTile { Id: Guid g } && g == c.Id) ?? anchor;
                    OpenDeskRuleEditor(c.Id, tile);
                }, DispatcherPriority.Loaded);
            }
        });
    }

    private void SaveSmartRule(Guid id, LibraryFilter rule)
    {
        if (_vm.SmartRules.Get(id) is not { } c) return;
        bool changed = _vm.SmartRules.Update(id, rule);
        Log.Info($"Smart collection '{c.Name}' rule {(changed ? "saved" : "unchanged")}: {rule.RuleText(_vm.TagName)} → {CollectionMosaic.CountText(_vm.CollectionCount(id))}");
        _vm.SetStatus($"“{c.Name}”: {rule.RuleText(_vm.TagName)}.");
        if (TvCollectionsOpen) OpenTvCollectionsPage(id, "rule saved");
    }

    private void RenameSmart(Guid id, Action? after = null)
    {
        if (_vm.SmartRules.Get(id) is not { } c) return;
        string old = c.Name;
        AskName("Rename smart collection", old, "Rename", name =>
        {
            if (_vm.SmartRules.Rename(id, name)) Log.Info($"Smart collection renamed: '{old}' → '{c.Name}'");
            if (TvCollectionsOpen) OpenTvCollectionsPage(id, "renamed");
            after?.Invoke();
        }, after);
    }

    private void DeleteSmart(Guid id, Action? after = null, bool confirmed = false)
    {
        if (_vm.SmartRules.Get(id) is not { } c) return;
        if (!confirmed && !_tv && MessageBox.Show(this, $"Delete the smart collection “{c.Name}”?\n\nIts games stay in your library.", "Delete smart collection", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        { after?.Invoke(); return; }
        if (!confirmed && _tv)
        {
            OpenTvSheet($"Delete “{c.Name}”?", "Its games stay in your library.", new List<SheetRow>
            {
                new(null, false, "Delete smart collection", false, $"Delete {c.Name}", () => DeleteSmart(id, null, confirmed: true)) { Glyph = "", Key = "delete" },
                new(null, false, "Keep it", false, "Keep it", () => after?.Invoke()) { Glyph = "", Primary = true, Key = "keep" },
            }, _tvSheetAnchor ?? TvRoot, "delete smart", back: after, focusKey: "keep", onCancel: after, width: TvMenuWidth);
            return;
        }
        string name = c.Name;
        if (_vm.ActiveCollectionId == id) _vm.ActiveCollectionId = null;
        _vm.SmartRules.Delete(id);
        Log.Info($"Smart collection deleted: '{name}'");
        _vm.SetStatus($"Deleted the smart collection “{name}”. Its games are still in your library.");
        if (TvCollectionsOpen) OpenTvCollectionsPage(null, "smart deleted");
        else if (DeskCollectionsOpen) OpenDeskCollectionsPage("smart deleted");
        if (_tv) RefreshTvLists("smart deleted");
    }

    /// <summary>TV: X on a My Collections tile — what can be done with it (a user smart collection: edit rule, rename, delete).</summary>
    private bool OpenTvTileMenu(FrameworkElement tile)
    {
        if (tile.DataContext is not CollectionTile { Id: Guid id } t) return false;
        void Back() => OpenTvCollectionsPage(id, "back from tile menu");
        var rows = new List<SheetRow> { new(null, false, "Open", false, $"Open {t.Name}", () => EnterTvCollection(id)) { Glyph = "", Primary = true, Key = "open" } };
        if (_vm.SmartRules.Get(id) is not null)
        {
            rows.Add(new SheetRow(null, false, "Edit rule…", false, "Edit rule", () => OpenTvRuleEditor(id, tile, Back)) { Glyph = "", Opens = true, Key = "rule" });
            rows.Add(new SheetRow(null, false, "Rename…", false, $"Rename {t.Name}", () => RenameSmart(id, Back)) { Glyph = "", Key = "rename" });
            rows.Add(new SheetRow(null, false, "Delete…", false, $"Delete {t.Name}", () => DeleteSmart(id, Back)) { Glyph = "", Key = "delete" });
        }
        else if (_vm.Collections.Get(id) is not null)
        {
            rows.Add(new SheetRow(null, false, "Share…", false, $"Share {t.Name}", () => ShareCollection(id, tile, "TV collection menu")) { Glyph = "", Key = "share", Note = "A link (a snapshot) for Telegram" }); // v1.59
            rows.Add(new SheetRow(null, false, "Rename…", false, $"Rename {t.Name}", () => { RenameCollection(id); Back(); }) { Glyph = "", Key = "rename" });
            rows.Add(new SheetRow(null, false, "Delete…", false, $"Delete {t.Name}", () => { DeleteCollection(id); Back(); }) { Glyph = "", Key = "delete" });
        }
        else return false; // built-in smart collections have a fixed rule
        void FocusTile()
        {
            if (TvCollectionsGrid.Children.OfType<Button>().FirstOrDefault(b => b.DataContext is CollectionTile { Id: Guid g } && g == id) is { } tb) { PadNavigator.SetFocus(tb); OnTvFocus(tb); }
            else Back();
        }
        OpenTvSheet(t.Name, t.Rule ?? CollectionMosaic.CountText(t.Count), rows, tile, "collection tile", onCancel: FocusTile, width: TvMenuWidth);
        return true;
    }

    /// <summary>Desktop: right click on a My Collections tile (user smart: Edit rule / Rename / Delete; manual: Rename / Delete).</summary>
    private void DeskTile_RightClick(Button tile, CollectionTile t)
    {
        if (t.Id is not Guid id) return;
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = tile, Placement = PlacementMode.MousePoint };
        menu.Items.Add(Item("Open", "", () => EnterDeskCollection(id)));
        menu.Items.Add(Item("Share…", "", () => ShareCollection(id, tile, "Desktop collection menu"))); // v1.59
        if (_vm.SmartRules.Get(id) is not null)
        {
            menu.Items.Add(Item("Edit rule…", "", () => OpenDeskRuleEditor(id, tile)));
            menu.Items.Add(Item("Rename…", "", () => { RenameSmart(id); OpenDeskCollectionsPage("renamed", id); }));
            menu.Items.Add(Item("Delete…", "", () => DeleteSmart(id)));
        }
        else if (_vm.Collections.Get(id) is not null)
        {
            menu.Items.Add(Item("Rename…", "", () => { RenameCollection(id); OpenDeskCollectionsPage("renamed", id); }));
            menu.Items.Add(Item("Delete…", "", () => { DeleteCollection(id); OpenDeskCollectionsPage("deleted"); }));
        }
        else return;
        menu.Opened += (_, _) => AnimateMenuIn(menu);
        menu.IsOpen = true;
    }

    /// <summary>Desktop smart rule editor: the filter menu's sections on a draft rule, with the live count and Save rule.</summary>
    private void OpenDeskRuleEditor(Guid id, FrameworkElement anchor)
    {
        if (_vm.SmartRules.Get(id) is not { } c) return;
        var draft = c.Filter;
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = anchor, Placement = PlacementMode.Bottom, MinWidth = 280 };
        var title = new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = $"Rule: {c.Name}" };
        menu.Items.Add(title);
        void Count() => title.Tag = $"{draft.RuleText(_vm.TagName)} · {CollectionMosaic.CountText(_vm.Entries.Count(e => draft.Matches(e.Model, _vm.TagsOf)))}";
        Count();
        MenuItem StatusToggle(ReadingStatus? s)
        {
            var mi = new MenuItem { Header = ReadingStatusText.Name(s), Style = (Style)FindResource("VnMenuItem"), StaysOpenOnClick = true };
            void Paint() { bool v = draft.Statuses?.Contains(s) == true; mi.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = v ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") }; mi.FontWeight = v ? FontWeights.SemiBold : FontWeights.Normal; }
            Paint();
            mi.Click += (_, _) => { draft = draft.WithStatusToggled(s); Paint(); Count(); };
            System.Windows.Automation.AutomationProperties.SetName(mi, $"Rule: status {ReadingStatusText.Name(s)}");
            return mi;
        }
        var fav = new MenuItem { Header = "Favorites only", Style = (Style)FindResource("VnMenuItem"), StaysOpenOnClick = true };
        void PaintFav() => fav.Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = draft.FavoritesOnly ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") };
        PaintFav();
        fav.Click += (_, _) => { draft = draft with { FavoritesOnly = !draft.FavoritesOnly }; PaintFav(); Count(); };
        menu.Items.Add(fav);
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = "Reading status", Tag = "Any ticked status" });
        foreach (ReadingStatus? s in ReadingStatusText.All.Cast<ReadingStatus?>().Append(null)) menu.Items.Add(StatusToggle(s));
        AddFilterSections(menu, () => draft, f => { draft = f; Count(); });
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save rule", "", () => SaveSmartRule(id, draft)));
        menu.Items.Add(Item("Cancel", "", () => { }));
        menu.Closed += (_, _) => { if (DeskCollectionsOpen) OpenDeskCollectionsPage("rule editor closed", id); };
        menu.Opened += (_, _) => AnimateMenuIn(menu);
        menu.IsOpen = true;
    }
}
