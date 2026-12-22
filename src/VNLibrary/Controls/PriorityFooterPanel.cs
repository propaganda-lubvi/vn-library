using System.Windows;
using System.Windows.Controls;

namespace VNLibrary.Controls;

/// <summary>
/// v1.83.1 a footer that never clips its actions: leading children (hints) sit at the left, trailing children (action pills) at the
/// right. When everything fits it is one line; otherwise the hints get their own line(s) and the actions wrap onto the line(s) below,
/// right-aligned, in their order — so the first actions (A Done, B Cancel) always share the first action line and are drawn whole.
/// The panel's desired height is its real height, so the layout above can reserve exactly that room.
/// </summary>
public sealed class PriorityFooterPanel : Panel
{
    public static readonly DependencyProperty IsLeadingProperty = DependencyProperty.RegisterAttached("IsLeading", typeof(bool), typeof(PriorityFooterPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static bool GetIsLeading(UIElement e) => (bool)e.GetValue(IsLeadingProperty);
    public static void SetIsLeading(UIElement e, bool v) => e.SetValue(IsLeadingProperty, v);

    /// <summary>Room between the lines.</summary>
    public double LineGap { get; set; } = 10;
    /// <summary>Room between the hints and the actions on a shared line.</summary>
    public double GroupGap { get; set; } = 24;

    /// <summary>The last arrangement (diagnostics): number of lines and whether the hints and actions shared one.</summary>
    public int Lines { get; private set; }

    private List<List<UIElement>> Plan(double width)
    {
        var kids = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        var lead = kids.Where(GetIsLeading).ToList();
        var trail = kids.Where(c => !GetIsLeading(c)).ToList();
        double W(IEnumerable<UIElement> l) => l.Sum(c => c.DesiredSize.Width);
        var lines = new List<List<UIElement>>();
        if (!double.IsFinite(width) || W(lead) + W(trail) + (lead.Count > 0 && trail.Count > 0 ? GroupGap : 0) <= width + 0.5)
        {
            lines.Add(kids);
            return lines;
        }
        void Flow(List<UIElement> items)
        {
            List<UIElement>? cur = null; double used = 0;
            foreach (var c in items)
            {
                double cw = c.DesiredSize.Width;
                if (cur is null || used + cw > width + 0.5) { cur = []; lines.Add(cur); used = 0; }
                cur.Add(c); used += cw;
            }
        }
        Flow(lead);
        Flow(trail);
        return lines;
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement c in InternalChildren) c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var lines = Plan(available.Width);
        double h = 0, w = 0;
        foreach (var l in lines)
        {
            h += l.Count == 0 ? 0 : l.Max(c => c.DesiredSize.Height);
            w = Math.Max(w, l.Sum(c => c.DesiredSize.Width));
        }
        h += Math.Max(0, lines.Count - 1) * LineGap;
        return new Size(double.IsFinite(available.Width) ? Math.Min(w, available.Width) : w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var lines = Plan(final.Width);
        Lines = lines.Count;
        var placed = new HashSet<UIElement>();
        double y = 0;
        foreach (var l in lines)
        {
            double lh = l.Count == 0 ? 0 : l.Max(c => c.DesiredSize.Height);
            double x = 0;
            foreach (var c in l.Where(GetIsLeading)) { c.Arrange(new Rect(x, y + (lh - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height)); x += c.DesiredSize.Width; placed.Add(c); }
            var tr = l.Where(c => !GetIsLeading(c)).ToList();
            double right = final.Width - tr.Sum(c => c.DesiredSize.Width);
            double tx = Math.Max(x, right); // never under the hints; a line too narrow for one action starts at its left edge
            foreach (var c in tr) { c.Arrange(new Rect(tx, y + (lh - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height)); tx += c.DesiredSize.Width; placed.Add(c); }
            y += lh + LineGap;
        }
        foreach (UIElement c in InternalChildren) if (!placed.Contains(c)) c.Arrange(new Rect(0, 0, 0, 0));
        return final;
    }
}
