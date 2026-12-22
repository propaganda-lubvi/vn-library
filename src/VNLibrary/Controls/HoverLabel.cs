using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace VNLibrary.Controls;

/// <summary>
/// v1.65 a compact header button's label (Add from Steam, Pick something, New collection…) shown on mouse hover or controller focus as a
/// small chip under the button, drawn in the adorner layer. Before, the label was a Collapsed TextBlock inside the button: revealing it
/// widened the button, and because the header's right group is right-aligned, everything to its left (Search) slid left by the label's
/// width and back again when the pointer left — the pointer heading for Search ended up beside it. The chip takes no layout space and
/// never takes the mouse, so every header button keeps its place and hit area.
/// </summary>
public sealed class HoverLabel : Adorner
{
    private readonly Border _chip;

    private HoverLabel(FrameworkElement owner, string text) : base(owner)
    {
        IsHitTestVisible = false;
        var tb = new TextBlock { Text = text, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "T_FFF8F1EC");
        _chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 4, 12, 6), Child = tb, IsHitTestVisible = false };
        _chip.SetResourceReference(Border.BackgroundProperty, "T_E6150F11");
        AddVisualChild(_chip);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _chip;

    protected override Size MeasureOverride(Size constraint)
    {
        _chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return AdornedElement.RenderSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // under the button, centred on it, but never past the button's right edge (the header's right side is the screen edge)
        var own = AdornedElement.RenderSize;
        var s = _chip.DesiredSize;
        double x = Math.Min((own.Width - s.Width) / 2, own.Width - s.Width + 6);
        _chip.Arrange(new Rect(new Point(x, own.Height + 6), s));
        return finalSize;
    }

    // v1.83.1 one label at a time for every header button. 1.65–1.83 gave each button its own label, shown while the mouse was over it OR it
    // had focus: with the controller's focus on + and the mouse over the shuffle button both chips were drawn on top of each other.
    private static (Control Owner, HoverLabel Chip, bool ByMouse)? _cur;
    private static Point? _lastMouse;

    /// <summary>Verification: the label shown now ("none", or its text, owner and whether the mouse or the focus showed it).</summary>
    public static string Describe() => _cur is { } c ? $"'{((TextBlock)c.Chip._chip.Child).Text}' on {System.Windows.Automation.AutomationProperties.GetName(c.Owner)} by {(c.ByMouse ? "mouse" : "focus")}" : "none";

    private static void Show(Control b, string text, bool byMouse)
    {
        if (_cur is { } c && ReferenceEquals(c.Owner, b)) { _cur = (b, c.Chip, byMouse); return; }
        Hide();
        if (!b.IsVisible || AdornerLayer.GetAdornerLayer(b) is not { } layer) return;
        var chip = new HoverLabel(b, text);
        layer.Add(chip);
        _cur = (b, chip, byMouse);
    }

    /// <summary>Removes the label shown now (or only <paramref name="owner"/>'s).</summary>
    public static void Hide(Control? owner = null)
    {
        if (_cur is not { } c || (owner is not null && !ReferenceEquals(c.Owner, owner))) return;
        AdornerLayer.GetAdornerLayer(c.Owner)?.Remove(c.Chip);
        _cur = null;
    }

    private static readonly HashSet<Window> _hooked = new();
    private static readonly Dictionary<Control, string> _texts = new();

    /// <summary>The one mouse rule (real moves and the verification hook): a move to a new position over <paramref name="over"/> (a labelled
    /// button, or null for anything else). The focus label goes unless the pointer is on its own button; a labelled button under the pointer
    /// shows its label; a hover label of another button goes. A layout change under a resting pointer (same position) changes nothing.</summary>
    public static void OnMouseAt(Point screen, Control? over)
    {
        if (_lastMouse is { } lp && Math.Abs(lp.X - screen.X) < 1 && Math.Abs(lp.Y - screen.Y) < 1) return;
        _lastMouse = screen;
        if (over is not null && _texts.TryGetValue(over, out var text) && over.IsVisible) Show(over, text, byMouse: true);
        else if (_cur is { } c && (c.ByMouse || !ReferenceEquals(c.Owner, over))) Hide();
    }

    /// <summary>Verification: the labelled button with this automation name or x:Name.</summary>
    public static Control? Find(string name) => _texts.Keys.FirstOrDefault(c => c.IsVisible && (c.Name == name || System.Windows.Automation.AutomationProperties.GetName(c) == name));

    /// <summary>The window-wide rules: every real mouse move goes through <see cref="OnMouseAt"/>; a focus change to another element drops a
    /// hover label (the controller / keyboard is now the input; that element shows its own label if it has one).</summary>
    private static void HookWindow(Control b)
    {
        if (Window.GetWindow(b) is not { } w || !_hooked.Add(w)) return;
        w.PreviewMouseMove += (_, e) =>
        {
            Control? over = null;
            for (DependencyObject? d = e.OriginalSource as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is Control c && _texts.ContainsKey(c)) { over = c; break; }
            OnMouseAt(w.PointToScreen(e.GetPosition(w)), over);
        };
        w.MouseLeave += (_, _) => { if (_cur is { ByMouse: true }) Hide(); };
        w.AddHandler(UIElement.GotFocusEvent, new RoutedEventHandler((_, e) =>
        {
            if (_cur is { ByMouse: true } c && !ReferenceEquals(e.OriginalSource, c.Owner)) Hide();
        }), handledEventsToo: true);
    }

    /// <summary>Shows <paramref name="text"/> under <paramref name="b"/>: for the mouse when the pointer really moves onto it, for the controller /
    /// keyboard when it takes focus. Only one label is ever shown: the newer input replaces the other one, and a label goes with its own reason
    /// (the mouse moved elsewhere, focus moved, the button hidden).</summary>
    public static void Attach(Control b, string text)
    {
        _texts[b] = text;
        b.Loaded += (_, _) => HookWindow(b);
        HookWindow(b); // attached after the header loaded (the usual case): Loaded won't come again
        b.GotFocus += (_, e) => { if (ReferenceEquals(e.OriginalSource, b)) Show(b, text, byMouse: false); };
        b.LostFocus += (_, e) => { if (ReferenceEquals(e.OriginalSource, b) && _cur is { ByMouse: false } c && ReferenceEquals(c.Owner, b)) Hide(); };
        b.IsVisibleChanged += (_, _) => { if (!b.IsVisible) Hide(b); };
    }
}
