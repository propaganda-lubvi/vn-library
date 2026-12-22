using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Core.Models;
using VNLibrary.Services;
using VNLibrary.ViewModels;

namespace VNLibrary;

/// <summary>
/// v1.28 optional TV Mode interface sounds (Settings → Controller &amp; games → TV Mode → Interface sounds, off by default).
/// <list type="bullet">
/// <item>Every controller command and TV key opens a cue scope. Actions ask for their own cue while it runs (Details or a sheet
/// opening, a sheet choice, a launch); when the input has settled (Background priority: after its posted clicks), the highest cue it
/// asked for plays once. Without one, <see cref="UiCueRules"/> compares what was selected before and after: a move that changed
/// the selection ticks, B that closed something plays Back, A that pressed something confirms, and a press that changed nothing
/// is silent. Focus that moves without input (restores, refreshes) never makes a sound.</item>
/// <item>Launch: <see cref="Launch"/> claims the input (no Confirm), and the cue plays right when the game was handed off.</item>
/// <item>Only in TV Mode, only while VN Library is the active app; leaving TV Mode or losing focus stops what is playing (a launch
/// cue that just started is let finish while the game opens). Desktop Mode and games are never affected.</item>
/// </list>
/// </summary>
public partial class MainWindow
{
    private readonly UiSoundPlayer _soundPlayer = new();
    private readonly UiSoundGate _soundGate = new();
    private UiCueScope? _cueScope;
    private UiSoundState _cueBefore;
    private int _cueActivations;
    private string? _cueWhy;
    private bool _appActive, _soundsHalted = true;
    private long _launchCueAt = long.MinValue / 2;
    private DispatcherTimer? _previewTimer;

    private void InitSounds()
    {
        _appActive = IsActive;
        if (Application.Current is { } app)
        {
            app.Activated += (_, _) => _appActive = true;
            app.Deactivated += (_, _) =>
            {
                _appActive = false;
                // A launch cue that just started plays out while the game takes the screen; anything else stops now.
                if (Environment.TickCount64 - _launchCueAt > UiSoundSynth.DurationMs(UiCue.Launch)) StopSounds("VN Library lost focus");
            };
        }
        _pad.CommandReceived += (cmd, _) => { if (_tv) BeginCueInput(cmd switch
        {
            NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right or NavCommand.FramePrev or NavCommand.FrameNext => UiInputKind.Move,
            NavCommand.PrevTab or NavCommand.NextTab => UiInputKind.Tab,
            NavCommand.Accept => UiInputKind.Accept,
            NavCommand.Back => UiInputKind.Back,
            NavCommand.Menu or NavCommand.Window => UiInputKind.Menu,
            NavCommand.Details => UiInputKind.Details,
            _ => UiInputKind.Other,
        }, $"pad {cmd}"); };
        Closing += (_, _) => _soundPlayer.Dispose();
        if (UiSoundPlayer.DebugMode is { } m) Log.Info($"Interface sounds: debug mode '{m}' ({m switch { "log" => "cues are logged, nothing is played; the window counts as active", "gate" => "cues are logged, nothing is played; only an active launcher makes sounds", _ => "cues are logged and played; the window counts as active" }})");
    }

    private bool SoundsLive => _tv && !_soundsHalted && S.Settings.TvSounds && S.Settings.TvSoundVolume > 0 && (_appActive || UiSoundPlayer.DebugMode is "log" or "play");

    /// <summary>The keys TV Mode reacts to, as cue inputs (typing in a text box changes no selection, so it stays silent).</summary>
    private void BeginCueKey(KeyEventArgs e)
    {
        if (!_tv) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        UiInputKind? kind = key switch
        {
            Key.Up or Key.Down or Key.Left or Key.Right => UiInputKind.Move,
            Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Control) => UiInputKind.Tab,
            Key.Enter or Key.Space => UiInputKind.Accept,
            Key.Escape or Key.Back => UiInputKind.Back,
            Key.Apps => UiInputKind.Menu,
            Key.I when Keyboard.Modifiers == ModifierKeys.None => UiInputKind.Details,
            _ => null,
        };
        if (kind is { } k) BeginCueInput(k, $"key {key}");
    }

    private void BeginCueInput(UiInputKind kind, string source)
    {
        if (_cueScope is { } open) EndCueInput(open); // a second input before the first settled: settle the first now
        var scope = new UiCueScope(kind);
        _cueScope = scope;
        _cueWhy = null;
        _cueBefore = SoundState();
        _cueActivations = PadNavigator.Activations;
        // Background: after the input's deferred work, including button clicks that automation Invoke posts at Input priority.
        Dispatcher.BeginInvoke(() => EndCueInput(scope), DispatcherPriority.Background);
    }

    private void EndCueInput(UiCueScope scope)
    {
        if (!ReferenceEquals(_cueScope, scope)) return;
        _cueScope = null;
        if (!_tv) return;
        var after = SoundState();
        var classified = UiCueRules.Classify(scope.Kind, _cueBefore, after, PadNavigator.Activations != _cueActivations);
        if (scope.Result(classified) is { } cue)
            EmitCue(cue, _cueWhy ?? (scope.Requested is null ? $"{scope.Kind}: {Describe(_cueBefore, after)}" : scope.Kind.ToString()));
    }

    private static string Describe(UiSoundState a, UiSoundState b) =>
        a.Depth != b.Depth ? $"layers {a.Depth}→{b.Depth}" : a.Tab != b.Tab ? "tab changed" : a.Focus != b.Focus || a.Item != b.Item ? "selection moved" : a.Strip != b.Strip ? "strip moved" : "pressed";

    /// <summary>An action asks for its cue: inside an input it joins that input's one cue; otherwise (mouse, a deferred result) it plays now.</summary>
    private void Cue(UiCue cue, string why)
    {
        if (cue == UiCue.Launch)
        {
            // The game is taking over: play at once (the launcher may lose focus before this input settles) and end the input's cue.
            if (_cueScope is { } s) { s.Claim(); _cueScope = null; }
            EmitCue(cue, why);
            return;
        }
        if (_cueScope is { } scope)
        {
            var before = scope.Requested;
            scope.Request(cue);
            if (scope.Requested != before) _cueWhy = why;
            return;
        }
        EmitCue(cue, why);
    }

    /// <summary>
    /// Run an action that earns <paramref name="cue"/> as one cue, also outside an input (a click on a sheet row): a launch inside
    /// it replaces the Confirm, so clicking Play in a launch menu gives only the launch cue.
    /// </summary>
    private void CueAction(UiCue cue, string why, Action action)
    {
        if (_cueScope is not null || !_tv) { Cue(cue, why); action(); return; }
        var mini = new UiCueScope(UiInputKind.Other);
        _cueScope = mini;
        _cueWhy = null;
        try { Cue(cue, why); action(); }
        finally
        {
            if (ReferenceEquals(_cueScope, mini))
            {
                _cueScope = null;
                if (mini.Result(null) is { } c) EmitCue(c, _cueWhy ?? why);
            }
        }
    }

    /// <summary>A launch is starting: this input gives the launch cue when the game is handed off, or nothing (never Confirm).</summary>
    private void ClaimCue() => _cueScope?.Claim();

    private void EmitCue(UiCue cue, string why)
    {
        if (!SoundsLive)
        {
            if (UiSoundPlayer.DebugMode is not null && _tv) Log.Info($"TV sound: {cue} not played ({why}; sounds {(S.Settings.TvSounds ? "on" : "off")}, volume {S.Settings.TvSoundVolume}, launcher {(_appActive ? "active" : "not active")})");
            return;
        }
        long now = Environment.TickCount64;
        if (!_soundGate.Decide(cue, now))
        {
            if (UiSoundPlayer.DebugMode is not null) Log.Info($"TV sound: {cue} rate-limited ({why})");
            return;
        }
        if (cue == UiCue.Launch) _launchCueAt = now;
        _soundPlayer.Play(cue, S.Settings.TvSoundVolume);
        if (UiSoundPlayer.DebugMode is not null || cue != UiCue.Navigate) Log.Info($"TV sound: {cue} ({why}) at volume {S.Settings.TvSoundVolume}");
    }

    private void StopSounds(string why)
    {
        _cueScope = null;
        _soundGate.Reset();
        _previewTimer?.Stop();
        _soundPlayer.Stop();
        if (UiSoundPlayer.DebugMode is not null) Log.Info($"TV sound: stopped ({why})");
    }

    /// <summary>TV Mode on / off: sounds only exist inside it.</summary>
    private void SetSoundsHalted(bool halted, string why)
    {
        _soundsHalted = halted;
        if (halted) StopSounds(why);
        else Log.Info($"Interface sounds: {(S.Settings.TvSounds ? "on" : "off")}, volume {S.Settings.TvSoundVolume} ({why})");
    }

    /// <summary>
    /// Settings → Preview: the four cues in order (Navigate, Confirm, Back, Launch) at <paramref name="volume"/>, whether or not
    /// sounds are switched on, so they can be heard before choosing. Settings → volume slider: one Confirm at the new level.
    /// </summary>
    public void PreviewTvSounds(int volume, bool all)
    {
        _previewTimer?.Stop();
        if (UiSoundPlayer.Step(volume) <= 0) { Log.Info("Interface sounds preview: volume is 0"); return; }
        UiCue[] seq = all ? [UiCue.Navigate, UiCue.Navigate, UiCue.Confirm, UiCue.Back, UiCue.Launch] : [UiCue.Confirm];
        int[] gaps = [0, 220, 420, 520, 560];
        int i = 0;
        void Next()
        {
            if (i >= seq.Length) { _previewTimer?.Stop(); return; }
            _soundPlayer.Play(seq[i], volume);
            if (UiSoundPlayer.DebugMode is not null) Log.Info($"Interface sounds preview: {seq[i]} at volume {volume}");
            i++;
            if (i < seq.Length) { _previewTimer!.Interval = TimeSpan.FromMilliseconds(gaps[i]); _previewTimer.Start(); }
        }
        _previewTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _previewTimer.Tick += (_, _) => { _previewTimer!.Stop(); Next(); };
        Log.Info($"Interface sounds preview ({(all ? "all cues" : "Confirm")}) at volume {volume}");
        Next();
    }

    /// <summary>What is selected right now (identities only), for <see cref="UiCueRules.Classify"/>.</summary>
    private UiSoundState SoundState()
    {
        object? f = PadNavigator.MenuFocus ?? PadNavigator.FocusOf(this);
        object? item = (f as FrameworkElement)?.DataContext;
        int depth = 0;
        if (TvSheetOpen) depth++;
        if (TvDetailsOpen && _tvDetailsFinishClose is null) depth++; // a panel sliding away is already closed
        if (NoteOverlay.Visibility == Visibility.Visible) depth++;
        if (DescriptionOverlay.Visibility == Visibility.Visible) depth++;
        if (ViewerOverlay.Visibility == Visibility.Visible) depth++;
        if (PickerShown) depth++;
        if (TvControllerOpen) depth++;
        if (ShuffleOpen) depth++;
        if (OskOpen) depth++;
        if (TvWelcomeOpen) depth++;
        if (PadNavigator.MenuOpen) depth++;
        if (OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) depth++;
        if (_tvPage == LibraryPage.Library && !TvCollectionsOpen && !DiscoverOpen && (_tvColSub || _vm.HasActiveCollection)) depth++; // a collection opened from its tile
        return new UiSoundState(Id(f), Id(item), (int)CurrentTvTab, depth, _dStart);

        static int Id(object? o) => o is null ? 0 : RuntimeHelpers.GetHashCode(o);
    }
}
