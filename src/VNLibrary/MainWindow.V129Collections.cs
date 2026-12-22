using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.Views;

namespace VNLibrary;

/// <summary>
/// v1.29 TV My Collections, cleaned up: All games and Favorites first, then the user's collections (pinned first, then by name
/// or creation date), and the built-in smart collections grouped under a collapsed "Smart collections" section. New collection
/// and the sort are toolbar actions; Y on a tile opens its menu (only the actions that tile supports). B from a menu comes back
/// to the same tile; after a delete, to the nearest remaining one.
/// </summary>
public partial class MainWindow
{
    /// <summary>The built-in smart collections section is open (kept while the app runs).</summary>
    private bool _tvSmartOpen;

    /// <summary>Whether a tile belongs in the collapsed section (built-in smart collections other than Favorites).</summary>
    private static bool InSmartSection(CollectionTile t) => t.BuiltIn && t.Id is Guid g && g != SmartCollections.Favorites.Id;

    /// <summary>The section header (A opens or closes it); a full row of the tile grid.</summary>
    private Button BuildSmartSectionHeader(int count)
    {
        var chevron = new TextBlock { Text = _tvSmartOpen ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 17, Margin = new Thickness(16, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        chevron.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1) });
        var b = new Button
        {
            Style = (Style)FindResource("TvQuietButton"), Tag = "colsmart", Height = 60, Padding = new Thickness(22, 0, 22, 0), Margin = new Thickness(-4, 6, 0, 30),
            Background = (Brush)FindResource("T_B3150F11"), // v1.51 its own backing: the page has none over the wallpaper
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 19, Margin = new Thickness(0, 1, 14, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("AccentHoverBrush") },
                    new TextBlock { Text = "Smart collections", FontSize = 24, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = $"  ·  {count} built in: Reading, On hold, Steam…", FontSize = 20, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center },
                    chevron,
                },
            },
        };
        AutomationProperties.SetName(b, $"Smart collections, {count} built in, {(_tvSmartOpen ? "open" : "closed")}");
        b.Click += (_, _) => ToggleTvSmartSection(b);
        return b;
    }

    private void ToggleTvSmartSection(Button header)
    {
        _tvSmartOpen = !_tvSmartOpen;
        Log.Info($"TV My Collections: Smart collections {(_tvSmartOpen ? "opened" : "closed")}");
        Cue(_tvSmartOpen ? UiCue.Confirm : UiCue.Back, "smart section");
        OpenTvCollectionsPage(null, "smart section", focusSection: true);
    }

    /// <summary>A line break in the tile grid (a WrapPanel): the next element starts a new row.</summary>
    /// <summary>A zero-height row break. v1.51: bound to the scroll viewer's width (it is 0 while the page is still collapsed on the first
    /// open, which left the Smart collections header beside the tiles instead of under them).</summary>
    private FrameworkElement GridBreak()
    {
        var b = new Border { Height = 0, Focusable = false, IsHitTestVisible = false };
        b.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth)) { Source = TvCollectionsScroll });
        return b;
    }

    // ---------- Toolbar ----------

    private void TvColNew_Click(object sender, RoutedEventArgs e)
    {
        if (_tv) { OpenCnPanel(sender as FrameworkElement, "+ New"); return; } // v1.75 the built-in New collection panel (no desktop dialog)
        var before = _vm.Collections.Items.Select(c => c.Id).ToHashSet();
        NewCollection(null);
        var made = _vm.Collections.Items.FirstOrDefault(c => !before.Contains(c.Id));
        if (made is not null && TvCollectionsOpen) OpenTvCollectionsPage(made.Id, "new collection");
        else if (TvCollectionsOpen) Dispatcher.BeginInvoke(() => { PadNavigator.SetFocus(TvHeadNew.IsVisible ? TvHeadNew : TvColNewButton); QueueTvHints(); }, DispatcherPriority.Loaded);
    }

    private void TvColSort_Click(object sender, RoutedEventArgs e)
    {
        S.Settings.CollectionSort = CollectionOrder.Parse(S.Settings.CollectionSort) == CollectionOrder.ByName ? CollectionOrder.ByCreated : CollectionOrder.ByName;
        S.SaveSettings();
        Log.Info($"TV My Collections: sort by {S.Settings.CollectionSort} (saved)");
        OpenTvCollectionsPage(null, "sort changed", focusSort: true);
    }

    private void UpdateTvColSortText()
    {
        TvColSortText.Text = $"Sort: {CollectionOrder.SortLabel(S.Settings.CollectionSort)}";
        AutomationProperties.SetName(TvColSortButton, $"Sort collections: {CollectionOrder.SortLabel(S.Settings.CollectionSort)}");
    }

    // ---------- Y: a tile's menu ----------

    /// <summary>
    /// Y (or X) on a tile: New collection, and what the tile supports — a collection of yours: Pin / Unpin, Rename, Delete (smart
    /// ones also Edit rule); All games and the built-in smart collections: Open and New collection only.
    /// </summary>
    private void OpenTvCollectionMenu(FrameworkElement tile, Action? onClose = null)
    {
        if (tile.DataContext is not CollectionTile t) { Log.Info($"TV collection menu: not a collection ({tile.DataContext?.GetType().Name})"); return; }
        var id = t.Id;
        Log.Info($"TV collection menu: '{t.Name}' (id {id?.ToString() ?? "none"}, built in {t.BuiltIn}, rule {t.Rule ?? "-"}, {t.Games.Count} game(s))");
        void Back() => OpenTvCollectionsPage(id, "back from collection menu");
        void FocusTile()
        {
            if (TvCollectionsGrid.Children.OfType<Button>().FirstOrDefault(b => b.DataContext is CollectionTile ct && ct.Id == id) is { } tb) { PadNavigator.SetFocus(tb); _tvColLast = id; QueueTvHints(); }
            else Back();
        }
        var rows = new List<SheetRow> { new(null, false, "Open", false, $"Open {t.Name}", () => EnterTvCollection(id)) { Glyph = "", Primary = true, Key = "open" } };
        if (id is Guid shareId && t.Games.Count > 0) // v1.59 a link (a snapshot of its titles, in order)
            rows.Add(new SheetRow(null, false, "Share…", false, $"Share {t.Name}", () => ShareCollection(shareId, tile, "TV collection menu")) { Glyph = "", Key = "share", Note = "A link for Telegram" });
        bool smart = id is Guid sid && _vm.SmartRules.Get(sid) is not null;
        bool manual = id is Guid mid && _vm.Collections.Get(mid) is not null;
        if (id is Guid gid && (smart || manual))
        {
            rows.Add(new SheetRow(null, false, t.Pinned ? "Unpin" : "Pin to the top", false, t.Pinned ? $"Unpin {t.Name}" : $"Pin {t.Name}", () => SetCollectionPinned(gid, !t.Pinned))
                { Glyph = t.Pinned ? "" : "", Note = t.Pinned ? "pinned" : "", Key = "pin" });
            if (smart) rows.Add(new SheetRow(null, false, "Edit rule…", false, "Edit rule", () => OpenTvRuleEditor(gid, tile, Back)) { Glyph = "", Opens = true, Key = "rule" });
            rows.Add(new SheetRow(null, false, "Rename…", false, $"Rename {t.Name}", () => { if (smart) RenameSmart(gid, Back); else { RenameCollection(gid); Back(); } }) { Glyph = "", Key = "rename" });
            rows.Add(new SheetRow(null, false, "Delete…", false, $"Delete {t.Name}", () => ConfirmDeleteTvCollection(gid, t.Name, smart, tile, FocusTile)) { Glyph = "", Note = "keeps the games", Key = "delete" });
        }
        rows.Add(new SheetRow(null, false, "New collection…", false, "New collection", () => TvColNew_Click(tile, new RoutedEventArgs())) { Glyph = "", Key = "new" });
        string sub = t.BuiltIn ? (t.Rule is { } rule ? $"Built in · {rule}" : $"Built in · {CollectionMosaic.CountText(t.Count)}")
            : $"{CollectionMosaic.CountText(t.Count)} · {(t.Rule is { } r2 ? $"smart: {r2} · " : "")}{CollectionOrder.CreatedText(t.Created ?? default)}";
        OpenTvSheet(t.Name, sub, rows, tile, "collection menu", onCancel: onClose ?? FocusTile, width: TvMenuWidth);
    }

    private void SetCollectionPinned(Guid id, bool pin)
    {
        var list = S.Settings.PinnedCollections;
        list.RemoveAll(x => x == id);
        if (pin) list.Add(id);
        S.SaveSettings();
        Log.Info($"Collection {id} {(pin ? "pinned" : "unpinned")} (saved; {list.Count} pinned)");
        _vm.SetStatus(pin ? "Pinned. It stays right after Favorites." : "Unpinned.");
        if (TvCollectionsOpen) OpenTvCollectionsPage(id, pin ? "pinned" : "unpinned");
        else if (DeskCollectionsOpen) OpenDeskCollectionsPage(pin ? "pinned" : "unpinned", id);
    }

    /// <summary>In-app confirmation: the collection goes away, its games stay. Focus then goes to the nearest remaining tile.</summary>
    private void ConfirmDeleteTvCollection(Guid id, string name, bool smart, FrameworkElement tile, Action keep)
    {
        var order = TvCollectionsGrid.Children.OfType<Button>().Where(b => b.DataContext is CollectionTile).Select(b => ((CollectionTile)b.DataContext).Id).ToList();
        int at = order.IndexOf(id);
        void Delete()
        {
            if (smart) DeleteSmart(id, null, confirmed: true);
            else
            {
                if (_vm.ActiveCollectionId == id) _vm.ActiveCollectionId = null;
                _vm.Collections.Delete(id);
                _vm.RaiseCollection();
                Log.Info($"Collection deleted: '{name}' (its games stay in the library)");
                _vm.SetStatus($"Deleted the collection {name}. Its games are still in your library.");
                RefreshTvLists("collection deleted");
            }
            S.Settings.PinnedCollections.RemoveAll(x => x == id);
            S.SaveSettings();
            var rest = order.Where(x => x != id).ToList();
            // The nearest remaining tile: the next one, unless that is already a built-in smart collection (then the previous one).
            int k = Math.Clamp(at, 0, Math.Max(0, rest.Count - 1));
            if (k > 0 && k < rest.Count && rest[k] is Guid nk && SmartCollections.IsSmart(nk) && nk != SmartCollections.Favorites.Id) k--;
            Guid? next = rest.Count == 0 ? null : rest[k];
            OpenTvCollectionsPage(next, "collection deleted");
            Log.Info($"TV My Collections: after deleting '{name}', focus the nearest tile ({PadNavigator.DescribeFocus(this)})");
        }
        OpenTvSheet($"Delete “{name}”?", "This removes the collection only. Its games stay in your library.", new List<SheetRow>
        {
            new(null, false, smart ? "Delete smart collection" : "Delete collection", false, $"Delete {name}", Delete) { Glyph = "", Key = "delete" },
            new(null, false, "Keep it", false, "Keep it", keep) { Glyph = "", Primary = true, Key = "keep" },
        }, tile, "delete collection", focusKey: "keep", onCancel: keep, width: TvMenuWidth);
    }
}
