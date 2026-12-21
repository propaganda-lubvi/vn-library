using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.18 Play Next: a queue of library entries the user wants to play, shown after the recent games on Continue (Desktop and TV).
/// Only explicit actions change it: Add / Remove in the game menu, the row's Remove, and Move up / down. Launching, exiting and
/// status changes never consume an entry. Saved in preview-data.json, which the stable build never writes.
/// </summary>
public partial class MainWindow
{
    private PlayNextQueue _queue = new();
    /// <summary>The queue row button that had focus in Desktop Mode (row id + Tag), kept across rebuilds.</summary>
    private (Guid Id, string Part)? _queueFocus;
    private bool _queueSyncQueued;

    private void InitPlayNext()
    {
        try { _queue = new PlayNextQueue(S.Store.LoadPlayNext()); }
        catch (Exception ex) { Log.Error("Could not read the Play Next queue", ex); _queue = new PlayNextQueue(); }
        if (_queue.RefreshSnapshots(_vm.Entries.Select(e => e.Model))) SaveQueue("titles refreshed");
        Log.Info($"Play Next: {_queue.Count} queued ({string.Join(", ", _queue.Items.Select(i => $"'{i.Title}'"))})");
        SyncPlayNext();
        _vm.EntryDataChanged += QueueSyncPlayNext;
        _vm.Entries.CollectionChanged += (_, _) => QueueSyncPlayNext();
        // Install state can change while VN Library is in the background (a Steam install, a moved game folder).
        Activated += (_, _) => QueueSyncPlayNext();
        _vm.PlayNext.CollectionChanged += (_, _) => { _vm.RaisePlayNext(); if (_tv) UpdateTvEmptyStates(); };
        PlayNextList.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is FrameworkElement { DataContext: PlayNextRowViewModel row, Tag: string part }) _queueFocus = (row.Id, part);
        };
        PlayNextList.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is Visual v && !ReferenceEquals(v, this) && IsAncestorOf(v) && !PlayNextList.IsAncestorOf(v)) _queueFocus = null;
        };
    }

    private void QueueSyncPlayNext()
    {
        if (_queueSyncQueued) return;
        _queueSyncQueued = true;
        Dispatcher.BeginInvoke(() => { _queueSyncQueued = false; SyncPlayNext(); }, DispatcherPriority.Background);
    }

    /// <summary>Bring the rows in line with the queue and the library (order, labels, Up next, deleted entries). Row objects are reused by id.</summary>
    private void SyncPlayNext()
    {
        if (_queue.RefreshSnapshots(_vm.Entries.Select(e => e.Model))) SaveQueue("titles refreshed");
        var rows = PlayNextRows.Build(_queue, _vm.Entries.Select(e => e.Model));
        var list = _vm.PlayNext;
        // Focus on a queue row comes back to the same row if a rebuild (a move, a deleted game) re-creates its buttons.
        var had = PadNavigator.FocusOf(this) is FrameworkElement hf && IsQueueControl(hf) && hf is { DataContext: PlayNextRowViewModel hr, Tag: string hp }
            ? (hr.Id, hp) : ((Guid, string)?)null;
        if (had is null && !_tv && _queueFocus is { } qf && PadNavigator.FocusOf(this) is null or Window) had = qf;
        var existing = list.ToDictionary(r => r.Id);
        for (int i = list.Count - 1; i >= 0; i--)
            if (!_queue.Contains(list[i].Id)) list.RemoveAt(i);
        for (int i = 0; i < rows.Count; i++)
        {
            var id = rows[i].Item.Id;
            if (!existing.TryGetValue(id, out var vm)) { vm = new PlayNextRowViewModel(id); list.Insert(i, vm); }
            else if (list.IndexOf(vm) is int at && at != i) list.Move(at, i);
            vm.Update(rows[i], _vm.Entries.FirstOrDefault(e => e.Id == id), rows.Count);
        }
        if (_tv) LayoutTvQueue(); // v1.27 one large poster or a row
        if (_tv) UpdateTvEmptyStates(); // v1.77 the rows have their games now: Continue's strip is rebuilt with titles (Insert fired before Update)
        if (had is { } keep)
            Dispatcher.BeginInvoke(() =>
            {
                if (PadNavigator.FocusOf(this) is FrameworkElement now && IsQueueControl(now) && now.IsVisible) return; // still there
                if (OverlayOpen || NoteOverlay.Visibility == Visibility.Visible) return;
                if (_queue.Contains(keep.Item1)) FocusQueue(keep.Item1, keep.Item2);
            }, DispatcherPriority.Loaded);
    }

    private bool SaveQueue(string why)
    {
        try
        {
            if (GamesActive) { if (!SaveGameShelf($"Play Next {why}")) return false; } // v1.45 Game Shelf's own queue
            else S.Store.SavePlayNext(_queue.Items);
            Log.Info($"Play Next saved ({why}): {string.Join(" → ", _queue.Items.Select(i => $"'{i.Title}'"))}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving the Play Next queue failed", ex);
            _vm.SetStatus($"Couldn't save Play Next: {ex.Message}", error: true);
            return false;
        }
    }

    public bool IsQueued(Guid id) => _queue.Contains(id);

    // ---------- Commands ----------

    private bool AddToPlayNext(EntryViewModel target, string origin)
    {
        if (_vm.Entries.FirstOrDefault(x => x.Id == target.Id) is not { } vm) return false;
        if (!_queue.Add(vm.Model, DateTime.UtcNow))
        {
            _vm.SetStatus($"\"{vm.Title}\" is already in Play Next (#{_queue.IndexOf(vm.Id) + 1}).");
            Log.Info($"Play Next: '{vm}' not added again (already queued) from {origin}");
            return false;
        }
        SyncPlayNext();
        Log.Info($"Play Next: added '{vm}' ({vm.Id}) at #{_queue.Count} from {origin}");
        if (SaveQueue("added")) _vm.SetStatus($"Added \"{vm.Title}\" to Play Next (#{_queue.Count}).");
        return true;
    }

    /// <summary>Remove an entry (it may already be deleted from the library). With <paramref name="refocus"/>, focus the nearest remaining row.</summary>
    private void RemoveFromPlayNext(Guid id, string origin, bool refocus, string part = "qremove")
    {
        var title = _queue.Items.FirstOrDefault(i => i.Id == id)?.Title ?? "game";
        int at = _queue.Remove(id);
        if (at < 0) return;
        SyncPlayNext();
        Log.Info($"Play Next: removed '{title}' (was #{at + 1}) from {origin}");
        if (SaveQueue("removed")) _vm.SetStatus($"Removed \"{title}\" from Play Next. It's still in your library.");
        if (!refocus) return;
        var next = _queue.NearestTo(at);
        if (_tv) part = "qposter"; // v1.27: the nearest poster, never the next game's Remove
        Dispatcher.BeginInvoke(() =>
        {
            bool ok = next is Guid n ? FocusQueue(n, part) : FocusPickButton();
            Log.Info($"Play Next: focus after removal → {PadNavigator.DescribeFocus(this)}{(ok ? "" : " (not placed)")}");
        }, DispatcherPriority.Loaded);
    }

    private void MovePlayNext(Guid id, int delta, string part, string origin)
    {
        int from = _queue.IndexOf(id);
        int to = _queue.Move(id, delta);
        if (to < 0 || to == from) return;
        SyncPlayNext();
        AnimateTvQueueSwap(from, to); // v1.27 the posters trade places
        var title = _queue.Items[to].Title;
        Log.Info($"Play Next: moved '{title}' #{from + 1} → #{to + 1} ({origin})");
        if (SaveQueue("reordered")) _vm.SetStatus($"Moved \"{title}\" to #{to + 1} in Play Next.");
        // Same entry, same button; at the top or bottom that arrow is disabled, so the other one takes focus.
        string want = part == "qup" && to == 0 ? "qdown" : part == "qdown" && to == _queue.Count - 1 ? "qup" : part;
        Dispatcher.BeginInvoke(() =>
        {
            FocusQueue(id, want);
            Log.Info($"Play Next: focus after move → {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void TogglePlayNext(EntryViewModel vm, string origin)
    {
        if (_queue.Contains(vm.Id)) RemoveFromPlayNext(vm.Id, origin, refocus: false);
        else AddToPlayNext(vm, origin);
    }

    // ---------- Row events (Desktop and TV share them) ----------

    private static PlayNextRowViewModel? QueueRowOf(object sender) => (sender as FrameworkElement)?.DataContext as PlayNextRowViewModel;

    private void QueuePlay_Click(object sender, RoutedEventArgs e)
    {
        if (QueueRowOf(sender) is not { Entry: { } vm, CanPlay: true } row) return;
        Launch(vm, _tv ? "TV Mode Play Next" : "Play Next");
        Log.Info($"Play Next: '{row}' launched from the queue; it stays queued (#{row.Position})");
    }

    private void QueueUp_Click(object sender, RoutedEventArgs e) { if (QueueRowOf(sender) is { } r) MovePlayNext(r.Id, -1, "qup", "Move up"); }
    private void QueueDown_Click(object sender, RoutedEventArgs e) { if (QueueRowOf(sender) is { } r) MovePlayNext(r.Id, +1, "qdown", "Move down"); }
    private void QueueRemove_Click(object sender, RoutedEventArgs e) { if (QueueRowOf(sender) is { } r) RemoveFromPlayNext(r.Id, "row Remove", refocus: true); }

    private void QueueShow_Click(object sender, RoutedEventArgs e)
    {
        if (QueueRowOf(sender) is not { } row) return;
        if (row.Entry is { } vm) { if (!ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm; Log.Info($"Play Next: showing '{vm}'"); }
        else _vm.SetStatus($"\"{row.Title}\" was removed from your library. Remove it from Play Next when you like.");
    }

    /// <summary>Right-click / Menu key on a queue row: the same game menu as a cover (none for a deleted entry).</summary>
    private void QueueRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PlayNextRowViewModel row, ContextMenu: { } menu }) return;
        if (row.Entry is null) { e.Handled = true; return; }
        menu.DataContext = row.Entry;
    }

    private void MenuPlayNext_Click(object sender, RoutedEventArgs e)
    {
        if (MenuTarget(sender) is { } vm) TogglePlayNext(vm, "game menu");
    }

    /// <summary>Game menu: "Add to Play Next" or "Remove from Play Next (#n)" for the edition it was opened on.</summary>
    private void PaintPlayNextItem(MenuItem item, EntryViewModel vm)
    {
        int at = _queue.IndexOf(vm.Id);
        item.Header = at >= 0 ? $"Remove from Play Next (#{at + 1})" : "Add to Play Next";
        System.Windows.Automation.AutomationProperties.SetName(item, at >= 0 ? "Remove from Play Next" : "Add to Play Next");
        if (item.Icon is TextBlock icon) icon.Text = at >= 0 ? "" : "";
    }

    // ---------- Focus ----------

    private ItemsControl QueueList => _tv ? TvPlayNextList : PlayNextList;

    private FrameworkElement? QueuePart(Guid id, string part)
    {
        var list = QueueList;
        var row = _vm.PlayNext.FirstOrDefault(r => r.Id == id);
        if (row is null) return null;
        if (_tv && part != "qposter")
        {
            // v1.27 TV: Play / Earlier / Later / Remove live in one bar for the focused poster
            if (!ReferenceEquals(TvQueueBar.DataContext, row)) TvQueueBar.DataContext = row;
            TvQueueBar.UpdateLayout();
            return PadNavigator.Collect(TvQueueBar, null).FirstOrDefault(b => b.Tag as string == part);
        }
        if (list.ItemContainerGenerator.ContainerFromItem(row) is not DependencyObject c)
        {
            list.UpdateLayout();
            if (list.ItemContainerGenerator.ContainerFromItem(row) is not DependencyObject again) return null;
            c = again;
        }
        return PadNavigator.Collect(c, null).FirstOrDefault(b => b.Tag as string == part);
    }

    /// <summary>Focus a queue row's button (fallbacks: Play, then the row itself / Remove). Null id: the first row.</summary>
    private bool FocusQueue(Guid? id, string part)
    {
        if (_tv && WallPage == "Continue" && _tvPage == LibraryPage.Continue) return WallFocusFor(null, part, id); // v1.56 the Wallpaper view
        if (_vm.PlayNext.Count == 0) return FocusPickButton();
        var row = (id is Guid g ? _vm.PlayNext.FirstOrDefault(r => r.Id == g) : null) ?? _vm.PlayNext[0];
        FrameworkElement? target = null;
        if (_tv && !_tvQueueOpen && _tvPage == LibraryPage.Continue) { SetTvQueueOpen(true, "focus on a queued game", focus: false); TvRoot.UpdateLayout(); } // v1.29
        // Fallbacks never prefer Remove: Play, then the row itself (Desktop) or the arrows (TV), Remove last.
        int index = _vm.PlayNext.IndexOf(row);
        if (_tv) FollowTvQueue(index); // v1.27 in view first (only posters in view take focus)
        foreach (var p in _tv ? new[] { part, "qposter", "qplay", "qremove" } : new[] { part, "qplay", "qshow", "qremove" })
            if ((target = QueuePart(row.Id, p)) is not null) break;
        if (target is null) { Log.Warn($"Play Next: no button found for '{row}'"); return false; }
        PadNavigator.SetFocus(target);
        if (row.Entry is { } vm && !ReferenceEquals(_vm.Selected, vm)) _vm.Selected = vm;
        if (_tv) { OnTvFocus(target); TvReveal(target); }
        else
        {
            _queueFocus = (row.Id, target.Tag as string ?? part);
            _coverFocusWanted = false;
            if (_pad.PadMode) EnsureVisibleInPage(target);
        }
        return true;
    }

    private bool FocusPickButton()
    {
        if (_tv && !_tvQueueOpen && _tvPage == LibraryPage.Continue && !TvEmptyPickButton.IsVisible) { SetTvQueueOpen(true, "focus on Pick", focus: false); TvRoot.UpdateLayout(); } // v1.29
        FrameworkElement b = _tv ? (TvPickButton.IsVisible ? TvPickButton : TvEmptyPickButton) : PickButton;
        if (!b.IsVisible) return false;
        PadNavigator.SetFocus(b);
        if (_tv) { OnTvFocus(b); TvReveal(b); } else if (_pad.PadMode) EnsureVisibleInPage(b);
        return true;
    }

    /// <summary>The game behind a TV control: a Continue row, a Library cover, or a Play Next row (null for a deleted entry).</summary>
    private EntryViewModel? TvGameOf(FrameworkElement? f)
    {
        if (f is null) return null;
        if (TvRecentList.IsAncestorOf(f) || TvLibraryList.IsAncestorOf(f) || TvLibCarouselCanvas.IsAncestorOf(f)) return f.DataContext as EntryViewModel; // v1.31 carousel
        if (InWall(f)) return f.DataContext as EntryViewModel ?? (f.DataContext as PlayNextRowViewModel)?.Entry; // v1.56 the Wallpaper view
        if (TvPlayNextList.IsAncestorOf(f) || TvQueueBar.IsAncestorOf(f)) return (f.DataContext as PlayNextRowViewModel)?.Entry;
        return null;
    }

    /// <summary>
    /// D-pad Up / Down in Play Next go row by row, keeping the same button where the next row has it (an unavailable row has no
    /// Play, a deleted one only Remove), so no row is skipped. Down from "Pick from my library" enters the first row.
    /// Returns false when the move leaves the list (normal spatial navigation then applies).
    /// </summary>
    private bool QueueVerticalMove(NavCommand cmd)
    {
        if (cmd is not (NavCommand.Up or NavCommand.Down) || _vm.PlayNext.Count == 0) return false;
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        if (f is null) return false;
        if (cmd == NavCommand.Down && (ReferenceEquals(f, PickButton) || ReferenceEquals(f, TvPickButton)))
            return FocusQueueRow(_vm.PlayNext[0].Id, "qplay");
        if (f is not { DataContext: PlayNextRowViewModel row, Tag: string part } || !QueueList.IsAncestorOf(f)) return false;
        int i = _vm.PlayNext.IndexOf(row) + (cmd == NavCommand.Down ? 1 : -1);
        if (i < 0) { _queueWant = null; return FocusPickButton(); }
        if (i >= _vm.PlayNext.Count) { _queueWant = null; return false; }
        // A row without the wanted button (no Play on an unavailable row) lands on another one; the next row gets the wanted one again.
        string want = _queueWant is { } w && w.Id == row.Id && w.Landed == part ? w.Want : part;
        return FocusQueueRow(_vm.PlayNext[i].Id, want);
    }

    /// <summary>Last vertical move: the row and button it landed on, and the button that was wanted.</summary>
    private (Guid Id, string Landed, string Want)? _queueWant;

    private bool FocusQueueRow(Guid id, string want)
    {
        if (!FocusQueue(id, want)) return false;
        _queueWant = PadNavigator.FocusOf(this) is FrameworkElement { Tag: string landed } ? (id, landed, want) : null;
        return true;
    }

    /// <summary>Ctrl+Up / Ctrl+Down move the focused queue row; Delete removes it (Desktop and TV).</summary>
    private bool QueueKey(KeyEventArgs e)
    {
        if (PadNavigator.FocusOf(this) is not FrameworkElement { DataContext: PlayNextRowViewModel row, Tag: string part } f || !IsQueueControl(f)) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_tv && key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Control)
        {
            MovePlayNext(row.Id, key == Key.Left ? -1 : +1, part, key == Key.Left ? "Ctrl+Left" : "Ctrl+Right"); // v1.27 TV: the row is horizontal
            return true;
        }
        if (key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.Control)
        {
            MovePlayNext(row.Id, key == Key.Up ? -1 : +1, part, key == Key.Up ? "Ctrl+Up" : "Ctrl+Down");
            return true;
        }
        if (key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            RemoveFromPlayNext(row.Id, "Delete key", refocus: true, part);
            return true;
        }
        return false;
    }
}
