using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VNLibrary.Core;
using VNLibrary.Core.Input;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.25 on-screen keyboard for TV Mode (search titles, Discover's tag search): a key grid the D-pad moves over. A types the focused
/// key, X deletes, Y adds a space, B cancels (the text goes back to what it was), Menu / Start (or the Done key) keeps it. The
/// field updates as you type, so results follow. A physical keyboard works at the same time (letters, Backspace, Enter, Esc).
/// Focus returns to the field it was opened from.
/// </summary>
public partial class MainWindow
{
    private Grid? _osk;
    private Border? _oskCard;
    private TextBlock? _oskText;
    private TextBox? _oskTarget;
    private string _oskOriginal = "";
    private bool _oskShift;
    private readonly List<Button> _oskLetterKeys = new();
    /// <summary>v1.46 the key the keyboard is on (input goes here), kept even if something else briefly takes keyboard focus.</summary>
    private Button? _oskCursor;
    private bool OskOpen => _osk is { Visibility: Visibility.Visible };
    /// <summary>v1.26 naming (tags, collections, saved filters): a heading above the field, and who gets the result.</summary>
    private string? _oskTitle;
    private Action<bool, string>? _oskDone;
    private TextBlock? _oskHeading;
    private TextBlock? _oskLegend;
    /// <summary>v1.50 a secret (the Steam Web API key): shown as dots, never logged, focus starts on Paste.</summary>
    private bool _oskSecret;
    private string? _oskNote;
    private TextBlock? _oskNoteText;
    private Button? _oskPasteKey;
    /// <summary>v1.50 verification only: the next key counts as pressed with Ctrl (a posted key can't hold a real modifier).</summary>
    private bool _debugCtrl;

    /// <summary>v1.82.1 X was pressed while this keyboard was open: its hold may repeat Delete. Cleared on open and close, so an X held
    /// from the previous screen (or through a close and reopen) never deletes anything.</summary>
    private bool _oskXArmed;
    private int _oskXRepeats;

    private static readonly string[] OskRows = ["1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-"];

    /// <summary>Opens the keyboard for <paramref name="target"/> (TV Mode only).</summary>
    private void OpenOsk(TextBox target, string how)
    {
        if (!_tv) { target.Focus(); return; }
        BuildOsk();
        SyncOskTheme(); // v1.69 the keyboard wears the active TV theme (it lives outside TvRoot, so it never saw Muted's colours)
        _oskTarget = target;
        _oskXArmed = false; _oskXRepeats = 0;
        _oskOriginal = target.Text ?? "";
        _oskShift = false;
        UpdateOskKeys();
        UpdateOskText();
        _oskHeading!.Text = _oskTitle ?? "";
        if (_oskLegend is { } lg) lg.Text = $"A type   ·   X delete (hold to repeat)   ·   Y space   ·   B {(OskKeepsOnBack ? "close" : "cancel")}   ·   ≡ done   ·   a keyboard works too (Ctrl+V pastes)"; // v1.40
        _oskHeading.Visibility = _oskTitle is null ? Visibility.Collapsed : Visibility.Visible;
        _oskNoteText!.Text = _oskNote ?? "";
        _oskNoteText.Visibility = string.IsNullOrEmpty(_oskNote) ? Visibility.Collapsed : Visibility.Visible;
        double s = Math.Max(0.8, TvScale.ScaleX);
        _oskCard!.LayoutTransform = new ScaleTransform(s, s);
        _oskCard.Margin = new Thickness(0, 0, 0, 104 * TvScale.ScaleY); // above the footer, so its hints stay readable
        _osk!.Visibility = Visibility.Visible;
        if (Animate) PanelEntrance(_oskCard, 150, 18);
        var first = _oskLetterKeys.FirstOrDefault(k => (string)k.Tag == "q") ?? _oskLetterKeys[0];
        if (_oskSecret && _oskPasteKey is { } pk) first = pk; // v1.50 a key is pasted, not typed: start on Paste
        _oskCursor = first; // v1.46 every open (fresh or with a query) starts on q: one predictable place
        PadNavigator.SetFocus(first);
        QueueTvHints();
        Log.Info($"On-screen keyboard opened ({how}) for '{System.Windows.Automation.AutomationProperties.GetName(target)}'{(_oskSecret ? " (masked)" : "")}; starts on '{first.Tag}'");
    }

    private void CloseOsk(bool keep, string how)
    {
        if (!OskOpen || _oskTarget is not { } t) return;
        if (!keep) t.Text = _oskOriginal;
        if (_oskXRepeats > 0) Log.Info($"On-screen keyboard: held X deleted {_oskXRepeats} more character(s)");
        _oskXArmed = false; _oskXRepeats = 0;
        _osk!.Visibility = Visibility.Collapsed;
        _oskTarget = null;
        _oskCursor = null;
        bool secret = _oskSecret;
        string shown = secret ? $"[masked, {t.Text.Length} characters]" : $"'{t.Text}'"; // v1.50 a secret never reaches the log
        _oskSecret = false; _oskNote = null;
        if (_oskText is not null) _oskText.Text = "";
        if (_oskDone is { } done)
        {
            // v1.26 naming: the caller decides where focus goes next (back to the sheet row it came from).
            _oskDone = null; _oskTitle = null;
            Log.Info($"On-screen keyboard closed ({how}; {(keep ? "kept" : "cancelled")}): {shown}");
            string text = t.Text;
            if (secret) t.Text = ""; // the field doesn't keep the secret once its owner has it
            done(keep, text);
            if (_tv) QueueTvHints();
            return;
        }
        PadNavigator.SetFocus(t); // exact focus return: the field
        t.CaretIndex = t.Text.Length;
        if (_tv) QueueTvHints();
        Log.Info($"On-screen keyboard closed ({how}; {(keep ? "kept" : "cancelled")}): {shown}");
    }

    private Border? _oskScrim;

    /// <summary>
    /// v1.69 the keyboard is a child of the window root, not of TvRoot, so it resolved the app's warm (burgundy) brushes while the page
    /// behind it used the TV theme's (Muted's blue-grey, muted TEST's plum). Copy the TV theme's colour overrides (surfaces, text,
    /// accent, focus fill) into the keyboard's own resources each time it opens; its card, keys, field outline and Done follow them.
    /// </summary>
    private void SyncOskTheme()
    {
        if (_osk is null) return;
        _osk.Resources.Clear();
        int n = 0;
        foreach (System.Collections.DictionaryEntry e in TvRoot.Resources)
            if (e.Value is System.Windows.Media.Brush || e.Value is System.Windows.Media.Color) { _osk.Resources[e.Key] = e.Value; n++; }
        if (_oskScrim is not null) _oskScrim.Background = MutedOn ? MutedSheetScrim : new SolidColorBrush(Color.FromArgb(0x80, 0x08, 0x05, 0x06));
        Log.Info($"On-screen keyboard: {n} TV theme colours ({(MtOn ? "muted TEST" : MutedOn ? "Muted" : S.Settings.TvOledBlack ? "OLED Black" : "default")}); card {(_osk.Resources["T_F51D1518"] as SolidColorBrush)?.Color}, accent {(_osk.Resources["AccentBrush"] as SolidColorBrush)?.Color}");
    }

    private void BuildOsk()
    {
        if (_osk is not null) return;
        _oskText = new TextBlock { FontSize = 30, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _oskText.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC"); // v1.69 dynamic: follows the TV theme (SyncOskTheme)
        var keys = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (var row in OskRows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            foreach (char c in row) line.Children.Add(OskKey(c.ToString(), c.ToString(), 72, () => OskType(_oskShift ? char.ToUpperInvariant(c).ToString() : c.ToString())));
            keys.Children.Add(line);
        }
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        bottom.Children.Add(OskKey("shift", "⇧ Shift", 150, () => { _oskShift = !_oskShift; UpdateOskKeys(); }));
        bottom.Children.Add(OskKey("space", "Space", 220, () => OskType(" ")));
        bottom.Children.Add(OskKey("back", "⌫ Delete", 170, OskBackspace));
        bottom.Children.Add(OskKey("clear", "Clear", 130, () => { if (_oskTarget is { } t) t.Text = ""; UpdateOskText(); }));
        bottom.Children.Add(_oskPasteKey = OskKey("paste", "Paste", 150, () => OskPaste("Paste key"))); // v1.50 reachable with the D-pad
        bottom.Children.Add(OskKey("done", "Done", 150, () => CloseOsk(keep: true, "Done key"), accent: true));
        keys.Children.Add(bottom);
        var field = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 10, 20, 10), BorderThickness = new Thickness(2), Child = _oskText,
        };
        field.SetResourceReference(Border.BackgroundProperty, "T_B30E0A0B");
        field.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var hint = _oskLegend = new TextBlock
        {
            Text = "A type   ·   X delete   ·   Y space   ·   B cancel   ·   ≡ done   ·   a keyboard works too",
            FontSize = 18, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        _oskCard = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 40), Padding = new Thickness(30, 24, 30, 20),
            CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(1.5),
            Child = new StackPanel { Children = { (_oskHeading = new TextBlock { FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 12) }),
                (_oskNoteText = new TextBlock { FontSize = 19, Margin = new Thickness(4, -6, 0, 12), TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed }),
                field, keys, hint } },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.55, Color = Colors.Black },
        };
        _oskCard.SetResourceReference(Border.BackgroundProperty, "T_F51D1518");
        _oskCard.SetResourceReference(Border.BorderBrushProperty, "T_40F2A488");
        _oskHeading!.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _oskNoteText!.SetResourceReference(TextBlock.ForegroundProperty, "T_FFEADFD9");
        System.Windows.Automation.AutomationProperties.SetName(_oskCard, "On-screen keyboard");
        _osk = new Grid { Visibility = Visibility.Collapsed };
        _osk.Children.Add(_oskScrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0x80, 0x08, 0x05, 0x06)) });
        _osk.Children.Add(_oskCard);
        Panel.SetZIndex(_osk, 200);
        if (Content is Grid root) { Grid.SetRowSpan(_osk, Math.Max(1, root.RowDefinitions.Count)); root.Children.Add(_osk); }
        // v1.46 while the keyboard is open, nothing behind it takes focus: results refreshing as you type, a page rebuilt by a search
        // or a cover arriving used to move focus to a poster, and the next D-pad press then jumped back to "1".
        PadNavigator.FocusGate = el =>
        {
            if (!OskOpen || _osk.IsAncestorOf(el) || !ReferenceEquals(Window.GetWindow(el), this)) return true;
            Log.Info($"On-screen keyboard: kept focus on '{_oskCursor?.Tag}' (refused a move to {el.GetType().Name} '{el.Tag ?? System.Windows.Automation.AutomationProperties.GetName(el)}')");
            return false;
        };
        PreviewGotKeyboardFocus += (_, e) =>
        {
            if (!OskOpen || e.NewFocus is not DependencyObject d) return;
            if (_osk.IsAncestorOf(d)) { if (d is Button k) _oskCursor = k; return; }
            if (PresentationSource.FromDependencyObject(d)?.RootVisual is DependencyObject r && !ReferenceEquals(r, this)) return; // another window
            e.Handled = true;
            Log.Info($"On-screen keyboard: kept focus on '{_oskCursor?.Tag}' (something behind it asked for focus: {d.GetType().Name})");
        };
    }

    /// <summary>The key input goes to: the focused key, else the last key the keyboard was on.</summary>
    private Button OskCursor() =>
        PadNavigator.FocusOf(this) is Button f && _osk!.IsAncestorOf(f) ? f : _oskCursor ?? _oskLetterKeys[0];

    private Button OskKey(string tag, string label, double width, Action press, bool accent = false)
    {
        var b = new Button
        {
            Style = (Style)FindResource(accent ? "TvAccentButton" : "TvButton"), Tag = tag, Width = width, Height = 64, Padding = new Thickness(0), FontSize = 26, Margin = new Thickness(5, 0, 5, 0),
            Content = label,
        };
        b.Click += (_, _) => press();
        System.Windows.Automation.AutomationProperties.SetName(b, tag.Length == 1 ? $"Key {label}" : label);
        if (tag.Length == 1) _oskLetterKeys.Add(b);
        return b;
    }

    private void UpdateOskKeys()
    {
        foreach (var k in _oskLetterKeys) { var c = (string)k.Tag; k.Content = _oskShift ? c.ToUpperInvariant() : c; }
    }

    private void UpdateOskText()
    {
        if (_oskText is null) return;
        string t = _oskTarget?.Text ?? "";
        if (_oskSecret) t = new string('•', t.Length); // v1.50 masked
        _oskText.Text = t + "|";
        _oskText.Opacity = 1;
    }

    private void OskType(string s)
    {
        if (_oskTarget is not { } t) return;
        t.Text += s;
        if (_oskShift && s.Length == 1 && char.IsLetter(s[0])) { _oskShift = false; UpdateOskKeys(); } // one capital, like a phone keyboard
        UpdateOskText();
    }

    /// <summary>v1.50 Paste (Ctrl+V, Shift+Insert or the Paste key): the clipboard is read only here, on an explicit paste. Line breaks
    /// and control characters are dropped (a secret also loses spaces); the field's length limit holds. Never logs the text.</summary>
    private void OskPaste(string how)
    {
        if (_oskTarget is not { } t) return;
        var raw = ClipboardSink.GetText(S.Paths.Root);
        var clean = new string((raw ?? "").Where(c => !char.IsControl(c) && !(_oskSecret && char.IsWhiteSpace(c))).ToArray());
        if (!_oskSecret) clean = clean.Trim();
        if (clean.Length == 0) { _vm.SetStatus("There's no text to paste."); Log.Info($"On-screen keyboard: paste ({how}): no text"); return; }
        int room = t.MaxLength > 0 ? Math.Max(0, t.MaxLength - t.Text.Length) : clean.Length;
        if (clean.Length > room) clean = clean[..room];
        t.Text += clean;
        UpdateOskText();
        Log.Info($"On-screen keyboard: pasted {clean.Length} character(s) ({how}){(_oskSecret ? " into a masked field" : "")}");
    }

    private void OskBackspace()
    {
        if (_oskTarget is not { Text.Length: > 0 } t) return;
        t.Text = t.Text[..^1];
        UpdateOskText();
    }

    private void HandleOskPad(NavCommand cmd)
    {
        switch (cmd)
        {
            case NavCommand.Back: CloseOsk(keep: OskKeepsOnBack, "B"); return; // v1.40 the two Want to read searches keep what was typed
            case NavCommand.Window: CloseOsk(keep: true, "Menu"); return;
            case NavCommand.Menu: _oskXArmed = true; _oskXRepeats = 0; OskBackspace(); break; // X: one character now; held, it repeats (OskHeldDelete)
            case NavCommand.Details: OskType(" "); break;         // Y
            case NavCommand.Accept:
                {
                    var key = OskCursor();
                    if (!ReferenceEquals(PadNavigator.FocusOf(this), key)) PadNavigator.SetFocus(key);
                    PadNavigator.Activate(key);
                    break;
                }
            case NavCommand.Up or NavCommand.Down or NavCommand.Left or NavCommand.Right:
                {
                    var key = OskCursor();
                    if (!ReferenceEquals(PadNavigator.FocusOf(this), key)) PadNavigator.SetFocus(key); // put focus back on the same key, then move
                    if (PadNavigator.Move(_oskCard!, cmd, null, (_, _) => { }) is Button moved) _oskCursor = moved;
                    break;
                }
        }
        QueueTvHints();
    }

    /// <summary>v1.82.1 X held (<see cref="NavCommand.MenuRepeat"/>): Delete again, like a held Backspace. Only for an X pressed while this
    /// keyboard was open; anything else (no keyboard, an X held from the screen before) is dropped. Release stops it at once (no repeat
    /// arrives after the button is up, and a waiting one is never queued twice).</summary>
    private void OskHeldDelete()
    {
        if (!OskOpen || !_oskXArmed) return;
        if (_oskTarget is not { Text.Length: > 0 }) return;
        _oskXRepeats++;
        OskBackspace();
    }

    /// <summary>A physical keyboard while the on-screen one is open: Enter keeps, Esc cancels, Backspace deletes; letters via TextInput.</summary>
    private bool OskKeyDown(KeyEventArgs e)
    {
        if (!OskOpen) return false;
        switch (e.Key)
        {
            case Key.Enter: CloseOsk(keep: true, "Enter"); break;
            case Key.Escape: CloseOsk(keep: OskKeepsOnBack, "Esc"); break;
            case Key.Back: OskBackspace(); break;
            case Key.Left or Key.Right or Key.Up or Key.Down: HandleOskPad(e.Key switch { Key.Left => NavCommand.Left, Key.Right => NavCommand.Right, Key.Up => NavCommand.Up, _ => NavCommand.Down }); break;
            case Key.Space: OskType(" "); break;
            case Key.V when (Keyboard.Modifiers & ModifierKeys.Control) != 0 || _debugCtrl: OskPaste("Ctrl+V"); break; // v1.50
            case Key.Insert when (Keyboard.Modifiers & ModifierKeys.Shift) != 0: OskPaste("Shift+Insert"); break;
            default: return true; // letters arrive as TextInput
        }
        e.Handled = true;
        return true;
    }

    private void OskTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!OskOpen || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        OskType(e.Text);
        e.Handled = true;
    }
}
