using VNLibrary.Core;
using VNLibrary.Core.Vndb;

namespace VNLibrary;

/// <summary>
/// v1.81.2 Discover's landing screen ("Find something new") over a strongly blurred, subdued screenshot: the v1.79 blurred artwork
/// layer (<see cref="V9SyncBg"/>) with the page "Landing". The picture is any VNDB screenshot of a library title that is already cached
/// (nothing is downloaded for it), chosen once and kept, so moving between the mode cards never changes it. No cached screenshot: the
/// normal theme surface.
/// </summary>
public partial class MainWindow
{
    private string? _v812Landing;

    /// <summary>The landing's picture: the one chosen before while its file is still there, else the first cached near-safe screenshot of
    /// a library title (library order, each title's safest screenshot first).</summary>
    private string? V812LandingArt()
    {
        if (_v812Landing is not null && System.IO.File.Exists(_v812Landing)) return _v812Landing;
        _v812Landing = null;
        foreach (var vm in _vm.Entries)
        {
            foreach (var shot in ScreenshotPicker.Gallery(vm.Model.Vndb?.Screenshots).Where(x => x.Sexual < 0.5 && x.Violence < 1).Take(3))
            {
                if (S.Screenshots.TryGet(shot.Url) is { } p)
                {
                    _v812Landing = p;
                    Log.Info($"v1.81.2 Discover landing background: {System.IO.Path.GetFileName(p)} from '{vm.Title}'");
                    return p;
                }
            }
        }
        Log.Info("v1.81.2 Discover landing background: no cached screenshot; theme surface");
        return null;
    }

    /// <summary>More shade than the results page: the landing's text and cards sit straight on the picture.</summary>
    private double V812LandingDim(double lum) => LightChosen ? 0.74 : Math.Clamp(0.56 + 0.22 * lum, 0.56, 0.78);
}
