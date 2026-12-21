using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VNLibrary.Core;
using VNLibrary.Core.Models;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.77 play history and Continue:
/// <list type="bullet">
/// <item>Last session: cause of "1 hour ago" right after closing Tsui (Dec 19 live log: session 13:48–13:56 local, library.json kept
/// 11:48Z): <see cref="LibraryEntry.LastPlayedUtc"/> was written when the launch was confirmed (MarkPlayed) and never moved when the
/// session ended, so every summary showed the session's start. StopClock now moves it to the end of every counted session (both the
/// process-tracked and the Steam RunningAppID paths end there), and the visible summaries are rebuilt at once.</item>
/// <item>Continue: two labelled sections in the Wallpaper strip. Continue = recently played, not Finished, not queued; Play Next =
/// the queue only, in its saved order (a Finished title appears there only when it is queued again).</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    /// <summary>"Just now", "8 minutes ago", "Yesterday" for the Last session fact (a value of its own, so it starts with a capital).</summary>
    internal static string V7LastSessionText(DateTime utc, DateTime nowUtc)
    {
        string s = RelativeTime.FormatLong(utc, nowUtc);
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    /// <summary>After a session ended: the caption, the opened collection's summary and an open Library Details show the new figures
    /// without leaving the page.</summary>
    private void V7RefreshPlayFacts(EntryViewModel vm, string why)
    {
        if (!_tv) return;
        var parts = new List<string>();
        if (_wallTitle is not null && WallOn) { UpdateWallCaption(); parts.Add("wallpaper caption"); }
        if (V6CapSubject() is { } cap && cap.Id == vm.Id) { MtUpdateWallCap(); parts.Add(_mtWallApplied ? "home caption" : "home caption (hidden)"); }
        if (TvDetailsOpen && TvDetails.DataContext is EntryViewModel shown && shown.Id == vm.Id && V5LibOn) { V5FillLibMeta(vm); parts.Add("Library Details"); }
        Log.Info($"v1.77 play facts refreshed ({why}) for '{vm.Title}': last session {vm.EffectiveLastPlayedUtc:O}; {(parts.Count > 0 ? string.Join(", ", parts) : "nothing visible")}");
    }

    // ===================================================================================================================== Continue sections

    private Canvas? _v7Sections;
    private bool _v7SectionsHooked;

    /// <summary>"CONTINUE" over the first recent poster and "PLAY NEXT" over the first queued poster in Continue's Wallpaper strip
    /// (at the first poster of the section that is in view, so a label never points at a poster scrolled away).</summary>
    private void V7PlaceSections()
    {
        bool on = WallPage == "Continue" && _wallHost is { Visibility: Visibility.Visible } && _wallScroll is not null && !TvDetailsOpen && !V81SceneOn; // v1.81 the Continue scene has its own headings
        if (_v7Sections is null)
        {
            if (!on || _wallHost is null) return;
            _v7Sections = new Canvas { IsHitTestVisible = false, ClipToBounds = false };
            AutomationProperties.SetName(_v7Sections, "Continue sections");
            Grid.SetRowSpan(_v7Sections, 9); Grid.SetColumnSpan(_v7Sections, 9);
            _wallHost.Children.Add(_v7Sections);
        }
        if (!_v7SectionsHooked && _wallScroll is not null)
        {
            _v7SectionsHooked = true;
            _wallScroll.ScrollChanged += (_, _) => { if (WallPage == "Continue") V7PlaceSections(); };
            if (_wallRing is not null) _wallRing.Moved += () => { if (WallPage == "Continue") V7PlaceSections(); };
        }
        _v7Sections.Children.Clear();
        _v7Sections.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        Rect view;
        try { view = _wallScroll!.TransformToVisual(_wallHost!).TransformBounds(new Rect(_wallScroll.RenderSize)); } catch (InvalidOperationException) { return; }
        bool hasQueue = _wallItems.Any(b => b.DataContext is PlayNextRowViewModel);
        bool hasRecent = _wallItems.Any(b => b.DataContext is EntryViewModel);
        var placed = new List<string>();
        void Label(bool queue)
        {
            // the first poster of this section that is in view (in strip order)
            for (int i = 0; i < _wallItems.Count; i++)
            {
                var b = _wallItems[i];
                if ((b.DataContext is PlayNextRowViewModel) != queue || !b.IsVisible) continue;
                Rect r;
                try { r = b.TransformToVisual(_wallHost!).TransformBounds(new Rect(b.RenderSize)); } catch (InvalidOperationException) { continue; }
                if (r.Right < view.Left + 8 || r.Left > view.Right - 8) continue;
                int n = _wallItems.Count(x => (x.DataContext is PlayNextRowViewModel) == queue);
                string text = queue ? (n > 1 ? $"PLAY NEXT  ·  {n}" : "PLAY NEXT") : "CONTINUE";
                var t = MtText(text, 20, "T_FFF8F1EC", FontWeights.SemiBold);
                t.TextWrapping = TextWrapping.NoWrap;
                t.Opacity = 0.92;
                t.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9, Color = Colors.Black };
                // a short accent bar before the name marks the section start
                var bar = new Border { Width = 4, Height = 22, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 2, 10, 0) };
                bar.SetResourceReference(Border.BackgroundProperty, queue ? "AccentBrush" : "MtBorderBrush");
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { bar, t } };
                AutomationProperties.SetName(sp, queue ? $"Play Next section, {n} queued" : "Continue section");
                Canvas.SetLeft(sp, Math.Max(view.Left, r.Left));
                Canvas.SetTop(sp, r.Top - 46);
                _v7Sections!.Children.Add(sp);
                placed.Add($"{text} @{r.Left:0},{r.Top - 46:0}");
                return;
            }
        }
        if (hasRecent && hasQueue) Label(false); // a single section needs no Continue label (the page is Continue)
        if (hasQueue) Label(true);
        _v7SectionsLast = string.Join("; ", placed);
    }

    private string _v7SectionsLast = "";

    private bool DebugV177Play(string verb, string name)
    {
        switch (verb)
        {
            case "colrail": Log.Info($"Debug colrail ({name}): {DescribeColRail()}"); return true;
            case "wantrows": Log.Info($"Debug wantrows ({name}): {DescribeWantRows()}"); return true;
            case "contsec":
                Log.Info($"Debug contsec ({name}): {DescribeWallItems()}; labels [{_v7SectionsLast}]; queue [{string.Join(" → ", _vm.PlayNext.Select(r => r.Title))}]; recent [{string.Join(", ", _tvRecent.Select(v => $"{v.Title} {v.Status}"))}]");
                return true;
            case "lastsess":
            {
                var vm = WallSelectedData as EntryViewModel ?? V6CapSubject() ?? _vm.Selected;
                string facts = _mtWallFacts is null ? "" : string.Join(" | ", _mtWallFacts.Children.OfType<StackPanel>().Select(c => string.Join(" ", c.Children.OfType<TextBlock>().Select(t => t.Text))));
                Log.Info($"Debug lastsess ({name}): '{vm?.Title}' last {vm?.Model.LastPlayedUtc:O} session {vm?.Model.LastSessionSeconds} s total {vm?.Model.PlayTimeSeconds} s; caption facts [{facts}]; line '{_wallLine?.Text}'");
                return true;
            }
            // test hooks: the same commands the game menu (X › Play Next) and the status sheet run
            case "pnadd" when DebugHooks && V7Find(name) is { } a: AddToPlayNext(a, "debug hook"); return true;
            case "pnrem" when DebugHooks && V7Find(name) is { } r: RemoveFromPlayNext(r.Id, "debug hook", refocus: false); return true;
            case "status" when DebugHooks && name.IndexOf('=') is int eq and > 0 && V7Find(name[..eq]) is { } sv:
                SetReadingStatus(sv, Enum.TryParse<ReadingStatus>(name[(eq + 1)..], out var st) ? st : null); return true;
            default: return DebugV178(verb, name);
        }
    }

    private EntryViewModel? V7Find(string title) => _vm.Entries.FirstOrDefault(e => e.Title.StartsWith(title, StringComparison.OrdinalIgnoreCase));
}
