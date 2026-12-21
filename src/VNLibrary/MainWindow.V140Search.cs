using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.40 TV Mode › Want to read: two searches beside Sort.
/// <list type="bullet">
/// <item><b>Search saved</b> filters the saved titles as you type (offline; title, original title, release titles and linked
/// editions' names), keeping the chosen sort. B on a found title → the field; B on the field clears the query, B again → posters.</item>
/// <item><b>Search VNDB</b> finds any work by title (or a pasted VNDB link) with VNDB's own title search. Each result shows what
/// tells similar titles apart; A opens Details (over the results), the second button adds it to Want to read through the shared
/// save path (<see cref="Wishlist.SaveFound"/>) or opens the saved entry. Typing is debounced and only the newest query's answer
/// is shown (<see cref="LatestOnly"/>). B: keyboard → field → the page closes, focus back on Search VNDB.</item>
/// </list>
/// Both fields use the on-screen keyboard (A on the field) and a physical keyboard; B in that keyboard keeps what was typed.
/// </summary>
public partial class MainWindow
{
    // ---------- Search saved ----------

    private string _wantQuery = "";
    /// <summary>A Search saved query is active (TV Mode only; Desktop's page always shows every saved title).</summary>
    private bool WantFiltering => _tv && WantSearch.Words(_wantQuery).Length > 0;

    /// <summary>The names of library editions linked to a saved title (their titles and aliases), for Search saved.</summary>
    private IEnumerable<string> WantLinkedNames(WantToReadItem i)
    {
        var lib = _vm.Entries.Select(x => x.Model).ToList();
        foreach (var m in WantToRead.Match(i, lib))
        {
            yield return m.Title;
            if (lib.FirstOrDefault(e => e.Id == m.EntryId)?.Aliases is { } al) foreach (var a in al) yield return a;
        }
    }

    private bool OskKeepsOnBack => _oskTarget is { } t && (ReferenceEquals(t, TvWantSearchBox) || ReferenceEquals(t, TvVsBox)
        || ReferenceEquals(t, _qsPanel?.Box) || ReferenceEquals(t, _addSteamPanel?.Box) || ReferenceEquals(t, _cnSearch)); // v1.75 the New collection search // v1.62 live searches: B closes the keyboard, the query and its results stay

    /// <summary>The saved-title count beside the toolbar's buttons only when it fits on the line (it never pushes a button out).</summary>
    private void FitWantToolbar()
    {
        if (!TvWantToolbar.IsLoaded) return;
        // v1.72 the count is in the page's heading (TvWantCount); the toolbar sits beside the heading when it fits, else under it
        TvWantSortCount.Visibility = Visibility.Collapsed;
        PlaceWantToolbar();
    }

    private void TvWantSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string text = TvWantSearchBox.Text ?? "";
        TvWantSearchHint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        TvWantSearchClear.Visibility = text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(FitWantToolbar, DispatcherPriority.Loaded);
        if (text == _wantQuery) return;
        bool was = WantFiltering;
        _wantQuery = text;
        if (!_tv) return;
        ReloadWant(_want?.VnId ?? _wantSelectedId, keepScroll: false);
        UpdateTvEmptyStates();
        if (WantFiltering || was)
            Log.Info($"TV Want to read: Search saved '{text}' → {_wantCards.Count} of {Wishlist.Items().Count}: {string.Join(" | ", _wantCards.Take(8).Select(c => c.Title))}");
    }

    private void TvWantSearchClear_Click(object sender, RoutedEventArgs e) { ClearWantSearch("Clear"); FocusWantSearch("Clear"); }

    private void ClearWantSearch(string how)
    {
        if (TvWantSearchBox.Text.Length == 0) return;
        TvWantSearchBox.Text = "";
        Log.Info($"TV Want to read: Search saved cleared ({how}); {_wantCards.Count} saved titles shown");
    }

    private void FocusWantSearch(string how)
    {
        PadNavigator.SetFocus(TvWantSearchBox);
        OnTvFocus(TvWantSearchBox);
        TvWantSearchBox.CaretIndex = TvWantSearchBox.Text.Length;
        QueueTvHints();
    }

    /// <summary>B on the Search saved field: clears the query first; with nothing typed, back to the shown poster.</summary>
    private void WantSearchBack()
    {
        if (TvWantSearchBox.Text.Length > 0) { ClearWantSearch("B"); FocusWantSearch("B"); Cue(UiCue.Back, "search cleared"); return; }
        FocusWantCard(null);
    }

    /// <summary>The toolbar above the posters (Sort, Search saved, Clear, Search VNDB): Left / Right along it, Down to the posters.</summary>
    private bool WantToolbarMove(FrameworkElement f, NavCommand cmd)
    {
        if (!TvWantToolbar.IsAncestorOf(f)) return false;
        var row = new FrameworkElement[] { TvWantSortButton, TvWantViewButton, TvWantSearchBox, TvWantSearchClear, TvWantVndbSearch, TvWantPhone }.Where(x => x.IsVisible).ToList();
        int at = row.IndexOf(f);
        switch (cmd)
        {
            case NavCommand.Down: if (_wantCards.Count > 0) FocusWantCard(null); else if (TvWantDiscoverButton.IsVisible) { PadNavigator.SetFocus(TvWantDiscoverButton); OnTvFocus(TvWantDiscoverButton); } return true; // v1.75 the empty state's button
            case NavCommand.Up: var tab = TvTabButton(CurrentTvTab); PadNavigator.SetFocus(tab); OnTvFocus(tab); return true;
            case NavCommand.Left: if (at > 0) { PadNavigator.SetFocus(row[at - 1]); OnTvFocus(row[at - 1]); } return true;
            case NavCommand.Right:
                if (at >= 0 && at < row.Count - 1) { PadNavigator.SetFocus(row[at + 1]); OnTvFocus(row[at + 1]); }
                else if (TvWantPrimary.IsVisible) { PadNavigator.SetFocus(TvWantPrimary); OnTvFocus(TvWantPrimary); TvReveal(TvWantPrimary); }
                return true;
        }
        return false;
    }

    /// <summary>A physical keyboard in the two search fields: typing filters / searches; Enter or Down → the results; Esc = B.</summary>
    private bool WantSearchKey(TextBox box, Key key)
    {
        if (ReferenceEquals(box, TvWantSearchBox))
        {
            switch (key)
            {
                case Key.Enter or Key.Down: if (_wantCards.Count > 0) FocusWantCard(null); return true;
                case Key.Escape: WantSearchBack(); return true;
                case Key.Up: HandleTvPad(NavCommand.Up); return true;
                default: return false;
            }
        }
        if (ReferenceEquals(box, TvVsBox))
        {
            switch (key)
            {
                case Key.Enter: RunVsSearchNow("Enter"); return true;
                case Key.Down: FocusVsRow(0, action: false); return true;
                case Key.Escape: CloseVs("Esc"); return true;
                default: return false;
            }
        }
        return false;
    }

    // v1.75 Search VNDB moved to MainWindow.V175Search.cs (grid + preview)
}
