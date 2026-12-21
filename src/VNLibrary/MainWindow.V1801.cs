using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VNLibrary.Services;

namespace VNLibrary;

/// <summary>
/// v1.80.1 the TV Library home (Wallpaper view) is the 1.79 layout again under both Light and Dark: kicker, title, facts and Play / Details
/// at the lower left, the cover carousel at the lower right. 1.80's upper-left hero (larger title, vertical original title, meta line,
/// synopsis excerpt, left haze) is gone; Light / Dark only change colours, surfaces and shading (MainWindow.V180Light.cs).
/// </summary>
public partial class MainWindow
{
    /// <summary>Debug "v80home": the home's geometry and a few colours, so a theme switch can be checked to move nothing.</summary>
    private string DescribeV801Home()
    {
        string R(FrameworkElement? e) { if (e is null || !e.IsVisible) return "hidden"; try { var r = e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize)); return $"{r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}"; } catch (InvalidOperationException) { return "?"; } }
        static string C(Brush? b) => b is SolidColorBrush s ? s.Color.ToString() : b?.GetType().Name ?? "none";
        FrameworkElement? poster = _wallItems.ElementAtOrDefault(_wallIndex);
        return $"on {_mtWallApplied}; theme {(LightChosen ? "Light" : "Dark")}; kicker '{_mtWallKicker?.Text}' {R(_mtWallKicker)}; alt {R(_mtWallAlt)}; " +
               $"title '{_mtWallTitle?.Text}' {_mtWallTitle?.FontSize:0}px {R(_mtWallTitle)} fg {C(_mtWallTitle?.Foreground)}; facts {R(_mtWallFacts)}; actions {R(_mtWallActs)}; " +
               $"play {R(_wallPlay)} bg {C(_wallPlay?.Background)}; details {R(_wallDetails)}; caption {R(_mtWallCap)}; strip {R(_wallClip)}; poster {R(poster)}; " +
               $"look {V81Look(_mtWallKicker, _wallPlay, _wallDetails)}; selected {_wallIndex + 1}/{_wallItems.Count}; focus {PadNavigator.DescribeFocus(this)}";
    }
}
