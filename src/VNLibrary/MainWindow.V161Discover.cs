using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.61 Discover before suggestions arrive, and Refine's surfaces.
/// <list type="bullet">
/// <item>The start panel (lower left, on a local gradient that runs out into the wallpaper) replaces the near-black "No suggestions
/// yet" box. Find suggestions searches at once with the filters chosen so far; By mood, Like a game in my library and Like my
/// favorites open the matching part of Refine (the tag cards; the game list; the favorites start chosen). Leaving Refine with B
/// before any suggestions keeps what was chosen, so Find suggestions uses it.</item>
/// <item>States: start (heading + the buttons), searching (heading only; the buttons stay where they are and Find says
/// "Searching…" and does nothing), no matches (one line on what to loosen), couldn't search (the error; Find says "Try again").</item>
/// <item>The selected suggestion shows two tags and, when the search gave one, why it was suggested (shared tags, same developer,
/// a relation); the generic "Matches your filters" is not repeated as a reason.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>The start button the controller was on last (so a re-sync lands there, not on Find).</summary>
    private Button? _dStartFocus;

    private void UpdateDiscoverStart(Views.DiscoverWindow d)
    {
        bool busy = d.Busy, error = !busy && d.LastError is not null, empty = !busy && !error && d.LastWasEmpty;
        TvDiscoverStripEmptyTitle.Text = busy ? "Looking for suggestions…" : error ? "Couldn't reach VNDB" : empty ? "No matches" : "Find something new";
        string chosen = d.GetState().SameAs(d.DefaultState) ? "" : d.FilterSummary;
        TvDiscoverStripEmptyText.Text = busy ? ""
            : error ? $"{d.LastErrorTitle ?? "VNDB didn't answer"}. Check the connection and try again."
            : empty ? "Nothing on VNDB fits every filter. Try Match: any tag, fewer tags, or another language or length."
            : chosen.Length > 0 ? $"Ready: {chosen}"
            : "Start from a mood or a game you liked, or find suggestions now.";
        TvDiscoverStripEmptyText.Visibility = TvDiscoverStripEmptyText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // the buttons never collapse while searching (the controller stays on the one it was on); only labels change
        TvDiscoverFindText.Text = busy ? "Searching…" : error ? "Try again" : "Find suggestions";
        TvDiscoverFindIcon.Text = busy ? "" : error ? "" : "";
        AutomationProperties.SetName(TvDiscoverFind, busy ? "Searching VNDB" : error ? "Try the search again" : "Find suggestions");
        TvDiscoverLikeGame.Visibility = d.Games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TvDiscoverLikeFavs.Visibility = d.FavoriteCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        // the header's status line would repeat the same words under Refine: the panel says it
        if (!busy && !error) TvDiscoverStatus.Visibility = Visibility.Collapsed;
        if (busy || error) { TvDiscoverStatus.Visibility = Visibility.Collapsed; TvDiscoverRetry.Visibility = Visibility.Collapsed; }
        if (PadNavigator.FocusOf(this) is FrameworkElement { IsVisible: false } lost && TvDiscoverStartRow.IsAncestorOf(lost)) PadNavigator.SetFocus(TvDiscoverFind);
        StyleDiscoverStart();
        MtSyncStart(); // v1.69
    }

    /// <summary>The start panel's Find suggestions: the search with the filters chosen so far (Refine opens only when there is nothing to search with).</summary>
    private void DiscoverStartFind(string how)
    {
        if (_discover is not { } d) return;
        _dStartFocus = TvDiscoverFind;
        if (d.Busy) { Log.Info($"TV Discover: Find suggestions ({how}) while searching: ignored"); return; }
        if (d.FindBlocker is { } why)
        {
            Log.Info($"TV Discover: Find suggestions ({how}) needs Refine first: {why}");
            OpenTvRefine(TvDiscoverFind, how);
            TvRefSelected.Text = why;
            return;
        }
        Cue(UiCue.Confirm, "Find suggestions");
        Log.Info($"TV Discover: Find suggestions ({how}): {d.FilterSummary}");
        d.Find();
        UpdateTvDiscoverStatus();
        QueueTvHints();
    }

    private void TvDiscoverByMood_Click(object sender, RoutedEventArgs e)
    {
        _dStartFocus = TvDiscoverByMood;
        OpenTvRefine(TvDiscoverByMood, "By mood", section: 1);
    }

    private void TvDiscoverLikeGame_Click(object sender, RoutedEventArgs e)
    {
        _dStartFocus = TvDiscoverLikeGame;
        OpenTvRefine(TvDiscoverLikeGame, "Like a game in my library", section: 1);
        Dispatcher.BeginInvoke(() => { if (TvRefineOpen) OpenRefGamePicker(fromTags: true); }, DispatcherPriority.Loaded);
    }

    private void TvDiscoverLikeFavs_Click(object sender, RoutedEventArgs e)
    {
        _dStartFocus = TvDiscoverLikeFavs;
        OpenTvRefine(TvDiscoverLikeFavs, "Like my favorites", section: 1);
        Dispatcher.BeginInvoke(() =>
        {
            if (!TvRefineOpen) return;
            PadNavigator.SetFocus(TvRefSources.Children.OfType<Button>().FirstOrDefault() ?? (FrameworkElement)TvRefFind); // so ChooseRefSource keeps focus on the chips
            ChooseRefSource(DiscoverBasis.ModeFavorites, "start panel");
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The reason line: what the search said about this title, unless it is only "matches your filters".</summary>
    private void ShowDiscoverReason(Views.DiscoverRow r)
    {
        var why = r.Reason?.Trim() ?? "";
        bool generic = why.Length == 0 || why is "On VNDB" or "Matches your filters" || why.StartsWith("Well rated on VNDB", StringComparison.Ordinal);
        TvDiscoverReason.Text = generic ? "" : why;
        TvDiscoverReason.Visibility = generic ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The start panel's local gradient: the dusk slate under Muted, the warm near-black otherwise.</summary>
    private void StyleDiscoverStart()
    {
        if (_mtStartApplied) { TvDiscoverStripEmpty.Background = null; return; } // v1.69 muted TEST: no box
        var c = MutedOn ? Dusk(Color.FromRgb(0x0D, 0x12, 0x20)) : Color.FromRgb(0x0E, 0x0A, 0x0C);
        TvDiscoverStripEmpty.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0xD9, c.R, c.G, c.B), 0), new(Color.FromArgb(0xB3, c.R, c.G, c.B), 0.62), new(Color.FromArgb(0x00, c.R, c.G, c.B), 1),
        }, new Point(0, 0), new Point(1, 0));
    }

    /// <summary>
    /// Refine's page: matte near-black as before; under Muted a calm gradient: the dusk slate, tinted by the current artwork's own
    /// colour at the top (or neutral when there is none), a little see-through so the wallpaper is still felt behind it.
    /// </summary>
    private void StyleRefineSurface() => TvRefineBack.Background = MutedOn ? MutedPage() : MatteRefine;

    /// <summary>v1.61 Muted's full-screen page surface (Refine, Settings): opaque, calm, tinted by the artwork at the top.</summary>
    private Brush MutedPage()
    {
        var t = MtChosen ? Color.FromRgb(0x24, 0x20, 0x2B) : _tvTint ?? Color.FromRgb(0x2A, 0x33, 0x4A); // v1.69 muted TEST: a quiet plum, not the artwork tint
        double l = TvAppearance.Luminance((t.R, t.G, t.B));
        double k = l > 0.02 ? Math.Min(0.6, Math.Sqrt(0.02 / l)) : 0.6;
        var tint = Color.FromArgb(0xFF, (byte)(t.R * k), (byte)(t.G * k), (byte)(t.B * k));
        if (LightChosen) tint = LightC(Color.FromRgb(0x14, 0x18, 0x22)); // v1.80 Light: the pale page tone (an artwork tint would stay dark)
        var slate = Dusk(Color.FromArgb(0xFF, 0x0D, 0x12, 0x20));
        var deep = Dusk(Color.FromArgb(0xFF, 0x0A, 0x0E, 0x18));
        var g = new LinearGradientBrush(new GradientStopCollection { new(tint, 0), new(slate, 0.45), new(deep, 1) }, new Point(0.2, 0), new Point(0.8, 1));
        g.Freeze();
        return g;
    }

    private static readonly Brush MatteRefine = Frozen(new SolidColorBrush(Color.FromRgb(0x0B, 0x08, 0x09)));
    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
