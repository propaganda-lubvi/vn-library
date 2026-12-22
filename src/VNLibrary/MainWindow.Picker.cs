using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Core.Vndb;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.18 "Pick from my library": a panel over Continue (Desktop and TV) that filters the local library with cached data only.
/// Its filters are its own (<see cref="PickerFilter"/>): the Library search and shelf filter are never read or changed. Results
/// come in title order with a short reason each; Surprise me shows one random match before Play or Add to Play Next is offered.
/// </summary>
public partial class MainWindow
{
    private PickerFilter _pickFilter = PickerFilter.None;
    private readonly ObservableCollection<PickRowViewModel> _pickRows = new();
    private PickRowViewModel? _pickSpot;
    private Guid? _lastSurprise;
    private readonly Random _pickRng = new();
    private FrameworkElement? _pickOpener;
    private CancellationTokenSource? _pickUpdateCts;

    private void InitPicker()
    {
        PickList.ItemsSource = _pickRows;
    }

    private void PickFromLibrary_Click(object sender, RoutedEventArgs e) => OpenPicker(sender as FrameworkElement, "button");

    /// <summary>v1.82.1 the picker is open: the desktop card, or TV Mode's own page (<see cref="TvPickOpen"/>).</summary>
    private bool PickerShown => PickerOverlay.Visibility == Visibility.Visible || TvPickOpen;

    private void OpenPicker(FrameworkElement? opener, string how)
    {
        if (_tv) { OpenTvPick(opener, how); return; } // v1.82.1 a TV page of its own (the desktop card below is unchanged)
        if (PickerOverlay.Visibility == Visibility.Visible) return;
        _pickOpener = opener;
        if (_tv && TvDetailsOpen) CloseTvDetails("picker opened", refocus: false, animate: false);
        HidePickSpot();
        RunPicker("opened");
        PickerOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            // Surprise me first: pressing A shows a pick and never starts a game by itself.
            var first = PickSurpriseButton.IsEnabled ? PickSurpriseButton : (FrameworkElement)PickStatusButton;
            PadNavigator.SetFocus(first);
            QueueTvHints();
            Log.Info($"Picker opened ({how}{(_tv ? ", TV Mode" : "")}); filters {Describe(_pickFilter)}; Library search '{_vm.SearchText}' and filter '{_vm.Filter.Describe()}' untouched; focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void ClosePicker(string how, bool refocus = true)
    {
        if (TvPickOpen) { CloseTvPick(how, refocus); return; } // v1.82.1
        if (PickerOverlay.Visibility != Visibility.Visible) return;
        _pickUpdateCts?.Cancel();
        PickerOverlay.Visibility = Visibility.Collapsed;
        HidePickSpot();
        Log.Info($"Picker closed ({how})");
        if (!refocus) return;
        var opener = _pickOpener;
        Dispatcher.BeginInvoke(() =>
        {
            if (opener is { IsVisible: true }) { PadNavigator.SetFocus(opener); if (_tv) OnTvFocus(opener); }
            else if (_tv) EnsureTvFocus();
            else FocusPickButton();
            QueueTvHints();
        }, DispatcherPriority.Loaded);
    }

    private void PickerClose_Click(object sender, RoutedEventArgs e) => ClosePicker("Close button");
    private void PickerBackground_Click(object sender, MouseButtonEventArgs e) { ClosePicker("background click"); e.Handled = true; }

    private static string Describe(PickerFilter f) => f.AnyActive ? string.Join(", ", f.Active.Select(f.Label)) : "none";

    // ---------- Results ----------

    private PickResult? _pickResult;

    private void RunPicker(string why)
    {
        var models = _vm.Entries.Select(e => e.Model).ToList();
        var result = LibraryPicker.Run(models, _pickFilter);
        _pickResult = result;
        _pickRows.Clear();
        foreach (var m in result.Matches)
        {
            if (_vm.Entries.FirstOrDefault(x => x.Id == m.Entry.Id) is not { } vm) continue;
            var inst = InstallCheck.Of(m.Entry);
            _pickRows.Add(new PickRowViewModel(vm, m.Reason, InstallCheck.CanLaunch(inst), InstallCheck.Label(m.Entry, inst)) { IsQueued = _queue.Contains(vm.Id) });
        }
        int n = result.Matches.Count, total = result.LibraryCount;
        PickCount.Text = !_pickFilter.AnyActive ? $"All {total} {(total == 1 ? "game" : "games")} · title order"
            : n == 0 ? "No matches"
            : $"{(n == 1 ? "1 match" : $"{n} matches")} of {total} {(total == 1 ? "game" : "games")} · title order";
        PickMissingList.ItemsSource = result.Missing.Select(m => m.Hint).ToList();
        PickMissingList.Visibility = result.Missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PickRelaxList.ItemsSource = result.Relax;
        PickEmpty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        PickScroll.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
        PickSurpriseButton.IsEnabled = n > 0;
        PickResetButton.Visibility = _pickFilter.AnyActive ? Visibility.Visible : Visibility.Collapsed;
        PickEmptyReset.Visibility = _pickFilter.AnyActive ? Visibility.Visible : Visibility.Collapsed;
        UpdatePickFilterLabels();
        UpdatePickUpdateButton();
        if (_pickSpot is { } spot)
        {
            // Keep the shown game when it still matches (its queue state may have changed); otherwise hide it.
            var again = _pickRows.FirstOrDefault(r => r.Id == spot.Id);
            if (again is null) HidePickSpot(); else ShowPickSpot(again, PickSpotAgain.Visibility == Visibility.Visible, focus: false);
        }
        PickScroll.ScrollToTop();
        TvPickRender(why); // v1.82.1 the TV page shows the same result
        Log.Info($"Picker ({why}): filters {Describe(_pickFilter)} → {n} of {total}" +
                 (result.Missing.Count > 0 ? $"; left out for missing data: {string.Join(", ", result.Missing.Select(m => $"{PickerText.Kind(m.Kind)} {m.Count}"))}" : "") +
                 (n == 0 && result.Relax.Count > 0 ? $"; relax options: {string.Join(", ", result.Relax.Select(r => $"{r.Label} → {r.Matches}"))}" : "") +
                 (n > 0 ? $"; first: {string.Join(" | ", result.Matches.Take(4).Select(m => $"'{m.Entry.Title}' ({m.Reason})"))}" : ""));
    }

    private void UpdatePickFilterLabels()
    {
        var f = _pickFilter;
        PickStatusText.Text = f.StatusLabel;
        PickStatusIcon.Status = f.Status is { IsAll: false, Status: { } s } ? s : null;
        PickStatusIcon.Visibility = f.Status is { IsAll: false, Status: not null } ? Visibility.Visible : Visibility.Collapsed;
        PickPlayedText.Text = f.PlayedLabel;
        PickInstallText.Text = f.InstallLabel;
        PickLanguageText.Text = f.LanguageLabel;
        PickLengthText.Text = f.LengthLabel;
        PickTagText.Text = f.TagLabel;
        foreach (var (b, k) in new (Button, PickFilterKind)[] { (PickStatusButton, PickFilterKind.Status), (PickPlayedButton, PickFilterKind.NeverPlayed),
                     (PickInstallButton, PickFilterKind.Install), (PickLanguageButton, PickFilterKind.Language), (PickLengthButton, PickFilterKind.Length), (PickTagButton, PickFilterKind.Tag) })
        {
            bool on = f.IsActive(k);
            b.BorderBrush = on ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("T_40F4ECE7");
            System.Windows.Automation.AutomationProperties.SetHelpText(b, on ? $"Active: {f.Label(k)}" : "Not filtering");
        }
    }

    /// <summary>Linked games without cached length / tags: offer to download them (the only network action here, and only on request).</summary>
    private void UpdatePickUpdateButton()
    {
        int n = _vm.Entries.Count(e => e.Model.VndbId is not null && LibraryPicker.Extras(e.Model) is null);
        PickUpdateButton.Visibility = n > 0 && _pickUpdateCts is null ? Visibility.Visible : Visibility.Collapsed;
        PickUpdateText.Text = $"Update length and tags from VNDB ({n} {(n == 1 ? "game" : "games")})";
    }

    private void SetPickFilter(PickerFilter f, string why)
    {
        if (_pickFilter == f) return;
        _pickFilter = f;
        RunPicker(why);
    }

    // ---------- Filter menus ----------

    private void PickFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } b) return;
        var f = _pickFilter;
        switch (tag)
        {
            case "pf-status":
                OpenStatusChoiceMenu(b, _tv, "Picker only; the Library view is unchanged", f.Status, c => SetPickFilter(_pickFilter with { Status = c }, $"status {c.Label}"));
                return;
            case "pf-played":
                ChoiceMenu(b, "Played", "Never played ignores the reading status",
                    [("Played or not", !f.NeverPlayed, () => SetPickFilter(_pickFilter with { NeverPlayed = false }, "played: any")),
                     ("Never played", f.NeverPlayed, () => SetPickFilter(_pickFilter with { NeverPlayed = true }, "never played"))]);
                return;
            case "pf-install":
                ChoiceMenu(b, "Install", "Checked on this PC, offline",
                    [("Installed or not", f.Install == PickInstall.Any, () => SetPickFilter(_pickFilter with { Install = PickInstall.Any }, "install: any")),
                     ("Installed", f.Install == PickInstall.Installed, () => SetPickFilter(_pickFilter with { Install = PickInstall.Installed }, "installed")),
                     ("Not installed", f.Install == PickInstall.NotInstalled, () => SetPickFilter(_pickFilter with { Install = PickInstall.NotInstalled }, "not installed"))]);
                return;
            case "pf-length":
                ChoiceMenu(b, "Estimated length", "From cached VNDB data",
                    Enum.GetValues<PickLength>().Select(l => (PickerText.Length(l), f.Length == l, (Action)(() => SetPickFilter(_pickFilter with { Length = l }, $"length {PickerText.Length(l)}")))).ToList());
                return;
            case "pf-tag":
            {
                var tags = LibraryPicker.TagChoices(_vm.Entries.Select(x => x.Model));
                var items = new List<(string, bool, Action)> { ("Any tag", f.Tag is null, () => SetPickFilter(_pickFilter with { Tag = null }, "tag: any")) };
                items.AddRange(tags.Take(30).Select(t => ($"{t.Tag}  ({t.Count})", string.Equals(f.Tag, t.Tag, StringComparison.OrdinalIgnoreCase),
                    (Action)(() => SetPickFilter(_pickFilter with { Tag = t.Tag }, $"tag {t.Tag}")))));
                ChoiceMenu(b, "Tag", tags.Count == 0 ? "No tags cached yet: update from VNDB first" : "Cached VNDB tags (spoiler-free)", items);
                return;
            }
            case "pf-lang":
            {
                var langs = LibraryPicker.LanguageChoices(_vm.Entries.Select(x => x.Model));
                var items = new List<(string, bool, Action)> { ("Any language", f.Language is null, () => SetPickFilter(_pickFilter with { Language = null }, "language: any")) };
                items.AddRange(langs.Take(24).Select(l => (
                    $"{LanguageNames.Display(l.Code)}  ({l.Edition} {(l.Edition == 1 ? "edition" : "editions")}{(l.Other > 0 ? $" · {l.Other} other release{(l.Other == 1 ? "" : "s")}" : "")})",
                    string.Equals(f.Language, l.Code, StringComparison.OrdinalIgnoreCase),
                    (Action)(() => SetPickFilter(_pickFilter with { Language = l.Code }, $"language {l.Code}")))));
                items.Add(("—", false, () => { }));
                items.Add(("Must be in the installed edition", f.LanguageScope == PickLanguageScope.ThisEdition,
                    () => SetPickFilter(_pickFilter with { LanguageScope = PickLanguageScope.ThisEdition }, "language scope: this edition")));
                items.Add(("Any release of the work counts", f.LanguageScope == PickLanguageScope.AnyRelease,
                    () => SetPickFilter(_pickFilter with { LanguageScope = PickLanguageScope.AnyRelease }, "language scope: any release")));
                ChoiceMenu(b, "Language", "Installed edition vs. other releases", items);
                return;
            }
        }
    }

    /// <summary>A short single-choice menu in the app's style (an item titled "—" is a separator).</summary>
    private void ChoiceMenu(FrameworkElement anchor, string title, string subtitle, IReadOnlyList<(string Header, bool On, Action Apply)> items)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("VnContextMenu"), PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        if (_tv && TvScale.ScaleX * 1.35 > 1) menu.LayoutTransform = new ScaleTransform(TvScale.ScaleX * 1.35, TvScale.ScaleX * 1.35);
        menu.Items.Add(new MenuItem { Style = (Style)FindResource("VnMenuTitle"), Header = title, Tag = subtitle });
        MenuItem? current = null;
        foreach (var (header, on, apply) in items)
        {
            if (header == "—") { menu.Items.Add(new Separator()); continue; }
            var mi = new MenuItem
            {
                Header = header, Style = (Style)FindResource("VnMenuItem"), FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
                Icon = new TextBlock { Style = (Style)FindResource("Icon"), Text = on ? "" : "", FontSize = 13, Foreground = (Brush)FindResource("AccentBrush") },
            };
            var run = apply;
            mi.Click += (_, _) => run();
            System.Windows.Automation.AutomationProperties.SetName(mi, $"{title}: {header}");
            menu.Items.Add(mi);
            if (on) current ??= mi;
        }
        ShowChoiceMenu(menu, anchor, _tv, current);
    }

    private void PickReset_Click(object sender, RoutedEventArgs e)
    {
        SetPickFilter(PickerFilter.None, "reset");
        Dispatcher.BeginInvoke(() => PadNavigator.SetFocus(PickSurpriseButton.IsEnabled ? PickSurpriseButton : PickStatusButton), DispatcherPriority.Loaded);
    }

    private void PickRelax_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PickRelax r) return;
        SetPickFilter(_pickFilter.Without(r.Kind), $"relaxed {PickerText.Kind(r.Kind)}");
        Dispatcher.BeginInvoke(() => PadNavigator.SetFocus(PickSurpriseButton.IsEnabled ? PickSurpriseButton : PickStatusButton), DispatcherPriority.Loaded);
    }

    // ---------- Surprise me and the shown game ----------

    private void PickSurprise_Click(object sender, RoutedEventArgs e)
    {
        if (_pickResult is not { Matches.Count: > 0 } r) return;
        var m = LibraryPicker.Surprise(r.Matches, _pickRng, _lastSurprise);
        if (m is null || _pickRows.FirstOrDefault(x => x.Id == m.Entry.Id) is not { } row) return;
        _lastSurprise = row.Id;
        Log.Info($"Picker: Surprise me → '{row.Title}' ({row.Reason}) from {r.Matches.Count} match(es)");
        ShowPickSpot(row, fromSurprise: true, focus: true);
    }

    private void PickShow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickRowViewModel row) ShowPickSpot(row, fromSurprise: false, focus: true);
    }

    private void ShowPickSpot(PickRowViewModel row, bool fromSurprise, bool focus)
    {
        _pickSpot = row;
        PickSpot.DataContext = row;
        PickSpotEyebrow.Text = fromSurprise ? "SURPRISE PICK" : "DETAILS";
        PickSpotAgain.Visibility = fromSurprise && _pickRows.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PickSpotUnavailable.Visibility = row.CanPlay ? Visibility.Collapsed : Visibility.Visible;
        var about = row.Entry.Description;
        PickSpotAbout.Text = string.IsNullOrWhiteSpace(about) ? "" : about;
        PickSpotAbout.Visibility = string.IsNullOrWhiteSpace(about) ? Visibility.Collapsed : Visibility.Visible;
        PickSpot.Visibility = Visibility.Visible;
        PickSpotScroll.ScrollToTop();
        if (!focus) return;
        Dispatcher.BeginInvoke(() =>
        {
            // Shown first; Play is offered next to it, never pressed for you.
            var first = row.CanPlay ? PickSpotPlay : PickSpotQueue;
            PadNavigator.SetFocus(first);
            first.BringIntoView();
            QueueTvHints();
            Log.Info($"Picker: showing '{row.Title}' ({(fromSurprise ? "surprise" : "details")}); focus {PadNavigator.DescribeFocus(this)}");
        }, DispatcherPriority.Loaded);
    }

    private void HidePickSpot()
    {
        _pickSpot = null;
        PickSpot.Visibility = Visibility.Collapsed;
        PickSpot.DataContext = null;
    }

    private void PickPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickRowViewModel { CanPlay: true } row) PlayFromPicker(row);
    }
    private void PickSpotPlay_Click(object sender, RoutedEventArgs e) { if (_pickSpot is { CanPlay: true } row) PlayFromPicker(row); }

    private void PlayFromPicker(PickRowViewModel row)
    {
        var opener = _pickOpener;
        ClosePicker("Play", refocus: false);
        // Focus goes to the picker button first, so a return from the game lands back on Continue.
        // v1.82.1 TV: the header control that opened it (Muted Continue's Pick from my library), else Continue's Pick button
        if (_tv) { if (opener is { IsVisible: true, Focusable: true }) { PadNavigator.SetFocus(opener); OnTvFocus(opener); } else if (_tvPage == LibraryPage.Continue) FocusPickButton(); }
        else if (_vm.Page == LibraryPage.Continue) FocusPickButton();
        Launch(row.Entry, _tv ? "TV Mode picker" : "picker");
    }

    private void PickQueue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickRowViewModel row) TogglePickQueue(row);
    }
    private void PickSpotQueue_Click(object sender, RoutedEventArgs e) { if (_pickSpot is { } row) TogglePickQueue(row); }

    private void TogglePickQueue(PickRowViewModel row)
    {
        TogglePlayNext(row.Entry, "picker");
        row.IsQueued = _queue.Contains(row.Id);
        QueueTvHints();
    }

    // ---------- Optional VNDB update (network, on request only) ----------

    private async void PickUpdate_Click(object sender, RoutedEventArgs e)
    {
        var todo = _vm.Entries.Where(x => x.Model.VndbId is not null && LibraryPicker.Extras(x.Model) is null).ToList();
        if (todo.Count == 0 || _pickUpdateCts is not null) return;
        var cts = _pickUpdateCts = new CancellationTokenSource();
        PickUpdateButton.Visibility = Visibility.Collapsed;
        int done = 0;
        Log.Info($"Picker: updating length/tags from VNDB for {todo.Count} game(s)");
        try
        {
            foreach (var vm in todo)
            {
                PickCount.Text = $"Updating from VNDB… {done + 1} of {todo.Count}";
                var vn = await S.Vndb.GetVnAsync(vm.Model.VndbId!, cts.Token);
                if (vn is not null && vm.Model.VndbId == vn.Id)
                {
                    vm.Model.VndbExtra = VndbMatcher.BuildExtras(vn, DateTime.UtcNow);
                    done++;
                }
            }
            if (SaveLibrary()) _vm.SetStatus($"Updated length and tags for {done} {(done == 1 ? "game" : "games")} from VNDB.");
        }
        catch (OperationCanceledException) { if (done > 0) SaveLibrary(); Log.Info($"Picker: VNDB update cancelled after {done}"); }
        catch (VndbException ex)
        {
            if (done > 0) SaveLibrary();
            _vm.SetStatus($"{ex.Message} Updated {done} of {todo.Count}; the picker keeps working with what is cached.", error: true);
            Log.Warn($"Picker: VNDB update stopped after {done}: {ex.Message}");
        }
        finally
        {
            _pickUpdateCts = null;
            cts.Dispose();
            if (TvPickOpen) RunPicker("after VNDB update"); // v1.82.1 the TV page keeps its own focus (RunPicker restores it)
            else if (PickerOverlay.Visibility == Visibility.Visible)
            {
                RunPicker("after VNDB update");
                // The update link hides itself when done: keep the controller's focus inside the picker.
                if (PadNavigator.FocusOf(this) is not FrameworkElement { IsVisible: true } fe || !PickerOverlay.IsAncestorOf(fe))
                    PadNavigator.SetFocus(PickSurpriseButton.IsEnabled ? PickSurpriseButton : PickStatusButton);
            }
        }
    }

    // ---------- Controller and keyboard ----------

    /// <summary>Controller in the picker: D-pad moves, A presses, Y shows a result's details, B closes.</summary>
    private void HandlePickerPad(NavCommand cmd)
    {
        var f = PadNavigator.FocusOf(this) as FrameworkElement;
        bool inside = f is not null && PickerOverlay.IsAncestorOf(f) && f.IsVisible;
        switch (cmd)
        {
            case NavCommand.Back:
                ClosePicker("B");
                break;
            case NavCommand.Details:
                if (inside && f!.DataContext is PickRowViewModel row && PickList.IsAncestorOf(f))
                {
                    _pickReturnPart = f.Tag as string;
                    ShowPickSpot(row, fromSurprise: false, focus: true);
                }
                else if (inside && PickSpot.IsAncestorOf(f!) && _pickSpot is { } shown)
                {
                    // Y again: back to that game's row.
                    var id = shown.Id;
                    var part = _pickReturnPart ?? "pshow";
                    HidePickSpot();
                    Dispatcher.BeginInvoke(() => FocusPickRow(id, part), DispatcherPriority.Loaded);
                }
                break;
            case NavCommand.Accept:
                if (inside) PadNavigator.Activate(f!);
                else PadNavigator.SetFocus(PickSurpriseButton.IsEnabled ? PickSurpriseButton : PickStatusButton);
                break;
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                if (!inside) { PadNavigator.SetFocus(PickSurpriseButton.IsEnabled ? PickSurpriseButton : PickStatusButton); break; }
                PadNavigator.Move(PickerCard, cmd, null);
                break;
        }
        QueueTvHints();
    }

    private string? _pickReturnPart;

    private void FocusPickRow(Guid id, string part)
    {
        var row = _pickRows.FirstOrDefault(r => r.Id == id);
        if (row is null || PickList.ItemContainerGenerator.ContainerFromItem(row) is not DependencyObject c) return;
        var target = PadNavigator.Collect(c, null).FirstOrDefault(b => b.Tag as string == part) ?? PadNavigator.Collect(c, null).FirstOrDefault();
        if (target is null) return;
        PadNavigator.SetFocus(target);
        target.BringIntoView();
    }

    /// <summary>Keyboard in the picker: Esc closes, I shows the focused result's details; arrows, Tab and Enter work as usual.</summary>
    private bool PickerKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { ClosePicker("Esc"); return true; }
        if (key == Key.I && Keyboard.Modifiers == ModifierKeys.None) { HandlePickerPad(NavCommand.Details); return true; }
        if (_tv && key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            HandlePickerPad(key switch { Key.Up => NavCommand.Up, Key.Down => NavCommand.Down, Key.Left => NavCommand.Left, _ => NavCommand.Right });
            return true;
        }
        if (_tv && key == Key.F11) { ExitTvMode("F11"); return true; }
        return false;
    }
}
