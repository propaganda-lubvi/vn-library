using VNLibrary.Core.Models;

namespace VNLibrary.Tests;

/// <summary>v1.83.1 the Library scene's shown-band decode must predict the same picture region as the framing editor.</summary>
public class V1831Tests
{
    /// <summary>Where a file pixel lands on the frame when the whole picture is drawn with the framing (the editor and Fit / Extend paths).</summary>
    private static (double X, double Y) WholeAt(int nw, int nh, double fw, double fh, ArtFraming f, double px, double py)
    {
        var r = ArtFramingMath.Layout(nw, nh, fw, fh, f with { Fit = ArtFit.Fill });
        return (r.X + px / nw * r.Width, r.Y + py / nh * r.Height);
    }

    /// <summary>Where the same file pixel lands when only the band is decoded and drawn with neutral Fill (the Library scene).</summary>
    private static (double X, double Y) BandAt(ImageBand b, double fw, double fh, double px, double py)
    {
        var r = ArtFramingMath.Layout(b.DecodeWidth, b.DecodeHeight, fw, fh, null);
        return (r.X + (px - b.X) / b.Width * r.Width, r.Y + (py - b.Y) / b.Height * r.Height);
    }

    [Theory]
    [InlineData(6552, 2880, 1920, 1920, 1080, 0.5, 0.5, 1.0)]   // the Lucky Star wallpaper at 1080p (decode much smaller than the file)
    [InlineData(6552, 2880, 3840, 3840, 2160, 0.5, 0.48, 1.0)]  // the same at 4K, saved focus
    [InlineData(6552, 2880, 3840, 3840, 2160, 0.1, 0.5, 1.4)]   // zoomed and moved to the left edge
    [InlineData(3506, 6000, 3506, 3840, 2160, 0.5, 0.3, 1.0)]   // a tall portrait (the v1.67 case)
    [InlineData(3840, 1240, 3840, 3840, 2160, 0.9, 0.5, 1.0)]   // a wide banner moved right
    public void Band_draws_the_same_region_as_the_whole_picture(int nw, int nh, int decode, double fw, double fh, double fx, double fy, double zoom)
    {
        var f = new ArtFraming(fx, fy, ArtFit.Fill, zoom);
        var b = ArtFramingMath.ShownBand(nw, nh, decode, fw, fh, f);
        Assert.NotNull(b);
        var band = b!.Value;
        Assert.InRange(band.X, 0, nw); Assert.InRange(band.X + band.Width, 0, nw);
        Assert.InRange(band.Y, 0, nh); Assert.InRange(band.Y + band.Height, 0, nh);
        // the band keeps the whole picture's decode scale (not stretched to the full decode width, the 1.67–1.83 bug)
        double k = Math.Min(1.0, (double)decode / nw);
        Assert.InRange(band.DecodeWidth, band.Width * k - 1, band.Width * k + 1);
        // landmarks across the visible frame land on the same screen point (within a pixel)
        var vis = ProfileFraming.Visible(f, nw, nh, fw, fh);
        foreach (var (sx, sy) in new[] { (0.1, 0.1), (0.5, 0.5), (0.9, 0.2), (0.3, 0.9) })
        {
            double px = (vis.X + vis.Width * sx) * nw, py = (vis.Y + vis.Height * sy) * nh;
            var a = WholeAt(nw, nh, fw, fh, f, px, py);
            var c = BandAt(band, fw, fh, px, py);
            Assert.InRange(Math.Abs(a.X - c.X), 0, 1.5);
            Assert.InRange(Math.Abs(a.Y - c.Y), 0, 1.5);
        }
    }

    [Fact]
    public void Most_of_the_picture_shown_needs_no_band()
    {
        Assert.Null(ArtFramingMath.ShownBand(2560, 1600, 1920, 1920, 1080, ArtFraming.Default)); // 16:10 on 16:9: 90 % shown
        Assert.Null(ArtFramingMath.ShownBand(0, 100, 1920, 1920, 1080, ArtFraming.Default));
    }
}
