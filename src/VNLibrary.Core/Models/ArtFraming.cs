namespace VNLibrary.Core.Models;

/// <summary>How an image fills its frame.</summary>
public enum ArtFit
{
    /// <summary>Cover the whole frame, cropping the overflow (aspect ratio kept).</summary>
    Fill = 0,
    /// <summary>Show the entire image inside the frame (aspect ratio kept); the rest is letterboxed.</summary>
    Fit = 1,
    /// <summary>
    /// v1.53 Soft extension: drawn like Fill, but it may be moved past its own edges (up to <see cref="ArtFramingMath.MaxExposed"/> of
    /// the frame left open); the open side is a soft, blurred continuation of the same picture with a short blend at the seam.
    /// </summary>
    Extend = 2,
}

/// <summary>
/// Per-edition framing of a banner or background. <see cref="FocusX"/>/<see cref="FocusY"/> are the point of the image
/// (0..1 of its width/height) kept at the centre of the frame when it is cropped. The point is clamped so the frame is
/// never left partly empty, which keeps the framing stable when the window, and with it the frame's aspect ratio,
/// changes. Immutable, so entries can share it safely after <see cref="LibraryEntry.Clone"/>.
/// </summary>
/// <summary>v1.83 blur of a background picture, separate from its framing: Default follows the surface's automatic blur (the Library
/// scene is sharp by default; blurred surfaces such as Details use their own soft copy), Off keeps it sharp, Soft keeps shapes readable,
/// Strong is close to the 1.81 Details blur. Only the artwork is blurred; the interface over it stays sharp.</summary>
public enum ArtBlur { Default = 0, Off = 1, Soft = 2, Strong = 3 }

public sealed record ArtFraming(double FocusX = 0.5, double FocusY = 0.5, ArtFit Fit = ArtFit.Fill, double Zoom = 1)
{
    public static readonly ArtFraming Default = new();
    /// <summary>v1.70 one line for logs (verification compares the Library scene with the Series backdrop): fit, zoom, focus, turn, crop.</summary>
    public string Describe() => System.FormattableString.Invariant($"{Fit} zoom {Zoom:0.##} at {FocusX:0.##},{FocusY:0.##} turn {Rotate} crop {CropLeft:0.##}/{CropTop:0.##}/{CropRight:0.##}/{CropBottom:0.##} blur {Blur}");
    /// <summary>v1.31 the most a Fill picture can be enlarged beyond covering its frame.</summary>
    public const double MaxZoom = 3;
    /// <summary>v1.71 Soft extend may be zoomed out below covering the frame (Edit current wallpaper): down to this share of the cover size;
    /// the uncovered space is the picture's own soft extension. Fill and Fit keep 1.</summary>
    public const double MinExtendZoom = 0.4;

    [System.Text.Json.Serialization.JsonIgnore] public bool IsCentered => Math.Abs(FocusX - 0.5) < 1e-4 && Math.Abs(FocusY - 0.5) < 1e-4;
    [System.Text.Json.Serialization.JsonIgnore] public bool IsDefault => IsCentered && Fit == ArtFit.Fill && Math.Abs(Zoom - 1) < 1e-4 && !HasCrop && Rotate == 0 && Blur == ArtBlur.Default;

    /// <summary>v1.61.1 quarter turns, clockwise, in degrees (0, 90, 180 or 270). Like Crop, the stored file is never changed: the picture
    /// is turned when it is drawn, before the crop; Crop, Fill / Fit / Soft extend and the focus point then apply to the turned picture.</summary>
    public int Rotate { get; init; }
    /// <summary>v1.83 the picture's own blur preset (Default = the surface's automatic blur).</summary>
    public ArtBlur Blur { get; init; }
    /// <summary>v1.83 the next / previous blur preset (Default → Off → Soft → Strong → Default).</summary>
    public static ArtBlur StepBlur(ArtBlur b, int d) => (ArtBlur)((((int)(Enum.IsDefined(b) ? b : ArtBlur.Default) + d) % 4 + 4) % 4);
    public static string BlurName(ArtBlur b) => b switch { ArtBlur.Off => "Off", ArtBlur.Soft => "Soft", ArtBlur.Strong => "Strong", _ => "Default" };
    /// <summary>The picture is drawn on its side (90° or 270°): its width and height swap.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Sideways => Rotate is 90 or 270;
    /// <summary>A valid turn (any multiple of 90° folded into 0..270; anything else is 0).</summary>
    public static int CleanRotate(int deg) => deg % 90 != 0 ? 0 : ((deg % 360) + 360) % 360;
    /// <summary>v1.61.1 a quarter turn (+90 right, −90 left). The turned picture starts afresh: centred, its fit kept, zoom 1, no crop
    /// (a focus point or crop insets of the old orientation would land on a different part of the picture).</summary>
    public ArtFraming Turned(int deltaDeg) => new(0.5, 0.5, Fit == ArtFit.Extend ? ArtFit.Fill : Fit) { Rotate = CleanRotate(Rotate + deltaDeg), Blur = Blur };
    /// <summary>The size a w×h picture has once turned.</summary>
    public (double W, double H) TurnedSize(double w, double h) => Sideways ? (h, w) : (w, h);

    /// <summary>v1.58 Crop: shares of the original image trimmed from each edge (0 = none). The stored file is never changed: the
    /// picture is cropped when it is drawn, and Fill / Fit / Soft extend then apply to the cropped picture.</summary>
    public double CropLeft { get; init; }
    public double CropTop { get; init; }
    public double CropRight { get; init; }
    public double CropBottom { get; init; }
    /// <summary>The most that may be trimmed in total across one axis (at least 20 % of the picture stays).</summary>
    public const double MaxCropAxis = 0.8;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasCrop => CropLeft > 1e-4 || CropTop > 1e-4 || CropRight > 1e-4 || CropBottom > 1e-4;
    /// <summary>The same framing with these crop insets, made valid (each 0..0.8, each axis keeps at least 20 %).</summary>
    public ArtFraming WithCrop(double l, double t, double r, double b)
    {
        static double C(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, MaxCropAxis) : 0;
        l = C(l); t = C(t); r = C(r); b = C(b);
        if (l + r > MaxCropAxis) { double k = MaxCropAxis / (l + r); l *= k; r *= k; }
        if (t + b > MaxCropAxis) { double k = MaxCropAxis / (t + b); t *= k; b *= k; }
        return this with { CropLeft = Math.Round(l, 4), CropTop = Math.Round(t, 4), CropRight = Math.Round(r, 4), CropBottom = Math.Round(b, 4) };
    }
    /// <summary>The kept part in pixels of a w×h image (whole pixels, never empty).</summary>
    public (int X, int Y, int W, int H) CropPixels(int w, int h)
    {
        int x = (int)Math.Round(CropLeft * w), y = (int)Math.Round(CropTop * h);
        int cw = Math.Max(1, (int)Math.Round(w * (1 - CropLeft - CropRight))), ch = Math.Max(1, (int)Math.Round(h * (1 - CropTop - CropBottom)));
        return (Math.Clamp(x, 0, w - 1), Math.Clamp(y, 0, h - 1), Math.Min(cw, w - Math.Clamp(x, 0, w - 1)), Math.Min(ch, h - Math.Clamp(y, 0, h - 1)));
    }

    /// <summary>Same fit, focus back at the centre.</summary>
    public ArtFraming Centered() => this with { FocusX = 0.5, FocusY = 0.5 };

    /// <summary>Finite values in range (hand-edited or corrupt JSON can't break rendering).</summary>
    public ArtFraming Normalize() => new ArtFraming(Clean(FocusX, Fit), Clean(FocusY, Fit), Enum.IsDefined(Fit) ? Fit : ArtFit.Fill,
        double.IsFinite(Zoom) && Zoom > 0 ? Math.Clamp(Zoom, Fit == ArtFit.Extend ? MinExtendZoom : 1, MaxZoom) : 1).WithCrop(CropLeft, CropTop, CropRight, CropBottom) with { Rotate = CleanRotate(Rotate), Blur = Enum.IsDefined(Blur) ? Blur : ArtBlur.Default }; // v1.83 blur kept; files saved before v1.31 have no zoom (0 → 1); v1.58 crop kept; v1.61.1 turn kept

    // v1.53 Extend may put a point of the picture outside [0, 1] at the frame's centre (the picture moved past its edge)
    private static double Clean(double v, ArtFit fit) => double.IsFinite(v) ? Math.Clamp(v, fit == ArtFit.Extend ? -1.0 : 0, fit == ArtFit.Extend ? 2.0 : 1) : 0.5;
}

public readonly record struct FrameRect(double X, double Y, double Width, double Height);

/// <summary>v1.83.1 a band of a picture in the file's pixels and the size it is decoded at (see <see cref="ArtFramingMath.ShownBand"/>).</summary>
public readonly record struct ImageBand(int X, int Y, int Width, int Height, int DecodeWidth, int DecodeHeight);

/// <summary>Pure geometry for <see cref="ArtFraming"/>, shared by the library, the detail banner and the crop preview.</summary>
public static class ArtFramingMath
{
    /// <summary>Aspect ratio (width / height) of the detail-panel banner. The crop preview uses the same ratio.</summary>
    public const double BannerAspect = 440.0 / 214.0;

    /// <summary>Where the image is drawn inside a frame of the given size (may extend past the frame when filling).</summary>
    public static FrameRect Layout(double imageW, double imageH, double frameW, double frameH, ArtFraming? framing)
    {
        if (!Valid(imageW, imageH, frameW, frameH)) return new FrameRect(0, 0, 0, 0);
        var f = (framing ?? ArtFraming.Default).Normalize();
        double s = f.Fit == ArtFit.Fit ? Math.Min(frameW / imageW, frameH / imageH) : Math.Max(frameW / imageW, frameH / imageH) * f.Zoom;
        double w = imageW * s, h = imageH * s;
        if (f.Fit == ArtFit.Fit) return new FrameRect((frameW - w) / 2, (frameH - h) / 2, w, h);
        if (f.Fit == ArtFit.Extend) return new FrameRect(ExtendOffset(frameW, w, f.FocusX), ExtendOffset(frameH, h, f.FocusY), w, h);
        return new FrameRect(Offset(frameW, w, f.FocusX), Offset(frameH, h, f.FocusY), w, h);
    }

    /// <summary>
    /// v1.83.1 the part of a picture a Fill-framed frame shows, in the FILE's own pixels (what <c>BitmapImage.SourceRect</c> reads), and the
    /// width to decode that part at so it keeps the scale of the whole picture decoded at <paramref name="decodeWidth"/>. A margin of about
    /// two decoded pixels is added evenly on both sides of each axis (less where the picture ends), so the band stays centred on what the
    /// frame shows and neutral Fill framing draws it exactly where the whole picture's framing put it. Null when the frame shows most of
    /// the picture anyway (more than <paramref name="maxShare"/> of it) or the sizes are unusable.
    /// <para>1.67–1.83 computed the band in decoded pixels but WPF applies SourceRect to the file's pixels and then scales that crop to
    /// DecodePixelWidth: a picture wider than the decode width (a 6552×2880 wallpaper at 1080p / 4K) showed a zoomed top-left piece.</para>
    /// </summary>
    public static ImageBand? ShownBand(int nativeW, int nativeH, int decodeWidth, double frameW, double frameH, ArtFraming? framing, double maxShare = 0.8)
    {
        if (nativeW < 2 || nativeH < 2 || decodeWidth < 2 || !Valid(nativeW, nativeH, frameW, frameH)) return null;
        var f = (framing ?? ArtFraming.Default).Normalize() with { Fit = ArtFit.Fill };
        var r = Layout(nativeW, nativeH, frameW, frameH, f);
        if (r.Width <= 0 || r.Height <= 0) return null;
        double s = r.Width / nativeW;                       // frame units per file pixel
        double k = Math.Min(1.0, (double)decodeWidth / nativeW); // decoded pixels per file pixel
        double vx0 = Math.Max(0, -r.X / s), vx1 = Math.Min(nativeW, (frameW - r.X) / s);
        double vy0 = Math.Max(0, -r.Y / s), vy1 = Math.Min(nativeH, (frameH - r.Y) / s);
        double m = 2 / k;                                   // about two decoded pixels
        double mx = Math.Max(0, Math.Min(m, Math.Min(vx0, nativeW - vx1))), my = Math.Max(0, Math.Min(m, Math.Min(vy0, nativeH - vy1)));
        int x0 = (int)Math.Max(0, Math.Floor(vx0 - mx)), x1 = (int)Math.Min(nativeW, Math.Ceiling(vx1 + mx));
        int y0 = (int)Math.Max(0, Math.Floor(vy0 - my)), y1 = (int)Math.Min(nativeH, Math.Ceiling(vy1 + my));
        int bw = x1 - x0, bh = y1 - y0;
        if (bw < 2 || bh < 2 || (double)bw * bh > maxShare * nativeW * nativeH) return null;
        int dw = Math.Max(1, (int)Math.Round(bw * k)), dh = Math.Max(1, (int)Math.Round(bh * k));
        return new ImageBand(x0, y0, bw, bh, dw, dh);
    }

    /// <summary>v1.53 Soft extension: at most this share of the frame may be left open on one side.</summary>
    public const double MaxExposed = 0.6;

    /// <summary>v1.53 the Fill offset without its cover clamp, limited so the picture still covers at least 40 % of the frame.</summary>
    public static double ExtendOffset(double frame, double drawn, double focus)
    {
        double desired = frame / 2 - focus * drawn;
        double min = frame - drawn - MaxExposed * frame, max = MaxExposed * frame;
        return double.IsFinite(desired) ? Math.Clamp(desired, Math.Min(min, max), max) : (frame - drawn) / 2;
    }

    /// <summary>
    /// v1.7 banner placement in the artwork column (shared by the library and the Edit preview, so the preview is exact).
    /// The subject point (the saved focus, or <paramref name="autoSubjectX"/> while the focus is still centred) is placed at
    /// <paramref name="targetFraction"/> of the frame width, clamped so the image always covers the frame.
    /// Fill covers the frame. Fit keeps the artwork's full height (no vertical crop); only when even that leaves the frame
    /// partly empty is the whole image shown, leaning toward the target (<c>Pillar</c> = true; the caller feathers the sides).
    /// Nothing is ever stretched.
    /// </summary>
    public static (FrameRect Rect, bool Pillar) BannerLayout(double imageW, double imageH, double frameW, double frameH, ArtFraming? framing,
        double? autoSubjectX = null, double targetFraction = 0.5)
    {
        if (!Valid(imageW, imageH, frameW, frameH)) return (new FrameRect(0, 0, 0, 0), false);
        var f = (framing ?? ArtFraming.Default).Normalize();
        double fx = SubjectX(f, autoSubjectX);
        double tx = (double.IsFinite(targetFraction) ? Math.Clamp(targetFraction, 0, 1) : 0.5) * frameW;
        double s = f.Fit == ArtFit.Fit ? frameH / imageH : Math.Max(frameW / imageW, frameH / imageH);
        double w = imageW * s, h = imageH * s;
        if (w < frameW - 0.5)
        {
            // Fit and too narrow at full height: show it whole, as large as fits, near the target.
            s = Math.Min(frameW / imageW, frameH / imageH);
            w = imageW * s; h = imageH * s;
            return (new FrameRect(Math.Clamp(tx - w / 2, 0, Math.Max(0, frameW - w)), (frameH - h) / 2, w, h), w < frameW - 0.5);
        }
        if (w < frameW)
        {
            // Within half a pixel of the frame width (the banner height is rounded to whole pixels, and frameH / imageH *
            // imageW is rarely exact): scale up the hair needed to cover instead of leaving a sub-pixel sliver.
            s = frameW / imageW;
            w = imageW * s; h = imageH * s;
        }
        double x = CoverOffset(tx - fx * w, frameW, w);
        double y = h <= frameH ? (frameH - h) / 2 : CoverOffset(frameH / 2 - f.FocusY * h, frameH, h);
        return (new FrameRect(x, y, w, h), false);
    }

    /// <summary>
    /// v1.44.1 the part of a picture (0..1 of its width and height) a frame shows when it is cropped to fill: the frame's proportions
    /// (nothing stretched), centred on the subject point (<paramref name="fx"/>, <paramref name="fy"/>) but never past the picture's edges.
    /// </summary>
    public static FrameRect CropBox(double imageW, double imageH, double frameW, double frameH, double fx, double fy)
    {
        if (!Valid(imageW, imageH, frameW, frameH)) return new FrameRect(0, 0, 1, 1);
        fx = double.IsFinite(fx) ? fx : 0.5; fy = double.IsFinite(fy) ? fy : 0.5;
        double ia = imageW / imageH, fa = frameW / frameH;
        if (ia > fa) { double vw = fa / ia; return new FrameRect(Math.Clamp(fx - vw / 2, 0, 1 - vw), 0, vw, 1); }
        double vh = ia / fa;
        return new FrameRect(0, Math.Clamp(fy - vh / 2, 0, 1 - vh), 1, vh);
    }

    /// <summary>The horizontal subject point used for placement: the saved focus, or the automatic estimate while centred.</summary>
    public static double SubjectX(ArtFraming f, double? autoSubjectX) =>
        f.IsCentered && autoSubjectX is double a && double.IsFinite(a) ? Math.Clamp(a, 0, 1) : f.FocusX;

    /// <summary>Drag in <see cref="BannerLayout"/> terms: returns framing whose focus is the subject point now shown.</summary>
    public static ArtFraming BannerPan(ArtFraming framing, double imageW, double imageH, double frameW, double frameH, double dx, double dy,
        double? autoSubjectX, double targetFraction)
    {
        var f = framing.Normalize();
        var (r, pillar) = BannerLayout(imageW, imageH, frameW, frameH, f, autoSubjectX, targetFraction);
        if (pillar || r.Width <= 0) return f;
        double tx = Math.Clamp(targetFraction, 0, 1) * frameW;
        double cx = (tx - r.X) / r.Width;
        double x0 = tx / r.Width, x1 = (tx - frameW + r.Width) / r.Width;
        double nx = r.Width > frameW + 0.5 ? Math.Clamp(cx - dx / r.Width, Math.Min(x0, x1), Math.Max(x0, x1)) : cx;
        double cy = (frameH / 2 - r.Y) / r.Height;
        var (y0, y1) = FocusRange(frameH, r.Height);
        double ny = r.Height > frameH + 0.5 ? Math.Clamp(cy - dy / r.Height, y0, y1) : f.FocusY;
        // Never store exactly the centre after a drag (that would mean "automatic" again).
        if (Math.Abs(nx - 0.5) < 1e-4 && Math.Abs(ny - 0.5) < 1e-4) nx += 0.0002;
        return f with { FocusX = Math.Round(nx, 4), FocusY = Math.Round(ny, 4) };
    }

    /// <summary>True when the banner can be reframed by dragging in this frame.</summary>
    public static bool BannerCanPan(double imageW, double imageH, double frameW, double frameH, ArtFraming? framing, double? autoSubjectX, double targetFraction)
    {
        var (r, pillar) = BannerLayout(imageW, imageH, frameW, frameH, framing, autoSubjectX, targetFraction);
        return !pillar && (r.Width > frameW + 0.5 || r.Height > frameH + 0.5);
    }

    /// <summary>
    /// v1.19 TV backdrop: the normal placement (<see cref="Layout"/>, focus point respected), unless covering the frame would
    /// enlarge the picture by more than <paramref name="maxUpscale"/> in device pixels. Then it is drawn at that enlargement
    /// (sharp, aspect ratio kept) with its focus point where the full-size placement would put it, kept inside the frame
    /// where it fits; <c>Limited</c> tells the caller to feather its edges into a colour-matched gradient.
    /// </summary>
    public static (FrameRect Rect, bool Limited) BackdropLayout(double imageW, double imageH, double imagePixelW, double frameW, double frameH,
        double devicePixelsPerUnit, ArtFraming? framing, double maxUpscale, double maxOverflow = double.PositiveInfinity)
    {
        var full = Layout(imageW, imageH, frameW, frameH, framing);
        if (full.Width <= 0 || imagePixelW <= 0 || !double.IsFinite(imagePixelW) || !(maxUpscale > 0) || !(devicePixelsPerUnit > 0)) return (full, false);
        double up = full.Width * devicePixelsPerUnit / imagePixelW;
        // maxOverflow: a very wide banner isn't cropped to a sliver either (at most this multiple of the frame is drawn).
        double k = Math.Min(1, Math.Min(maxUpscale / up, maxOverflow > 0 ? Math.Min(maxOverflow * frameW / full.Width, maxOverflow * frameH / full.Height) : 1));
        if (k >= 1 - 1e-6) return (full, false);
        var f = (framing ?? ArtFraming.Default).Normalize();
        double w = full.Width * k, h = full.Height * k;
        double fx = full.X + f.FocusX * full.Width, fy = full.Y + f.FocusY * full.Height;
        double x = Keep(fx - f.FocusX * w, w, frameW), y = Keep(fy - f.FocusY * h, h, frameH);
        return (new FrameRect(x, y, w, h), true);

        static double Keep(double v, double size, double frame) => size <= frame ? Math.Clamp(v, 0, frame - size) : Math.Clamp(v, frame - size, 0);
    }

    /// <summary>Largest extra zoom <see cref="LayoutAt"/> uses to move the focus point toward its target.</summary>
    public const double MaxFocusZoom = 1.12;

    /// <summary>
    /// Fill placement with the focus point moved toward <paramref name="targetX"/> (v1.6: the open middle between the hero's
    /// text columns) instead of the frame centre. Zooms in only as much as needed, at most <see cref="MaxFocusZoom"/>, so the
    /// image still covers the whole frame; the vertical focus works as in <see cref="Layout"/>.
    /// </summary>
    public static FrameRect LayoutAt(double imageW, double imageH, double frameW, double frameH, ArtFraming? framing, double targetX)
    {
        if (!Valid(imageW, imageH, frameW, frameH) || !double.IsFinite(targetX)) return new FrameRect(0, 0, 0, 0);
        var f = (framing ?? ArtFraming.Default).Normalize();
        double s0 = Math.Max(frameW / imageW, frameH / imageH);
        double fx = f.FocusX;
        double need = Math.Max(fx > 0.001 ? targetX / fx : frameW, fx < 0.999 ? (frameW - targetX) / (1 - fx) : frameW);
        double s = Math.Clamp(need / imageW, s0, s0 * MaxFocusZoom);
        double w = imageW * s, h = imageH * s;
        double x = CoverOffset(targetX - fx * w, frameW, w);
        return new FrameRect(x, Offset(frameH, h, f.FocusY), w, h);
    }

    /// <summary>Put the focus point at the frame centre, clamped so the image always covers the frame.</summary>
    private static double Offset(double frame, double drawn, double focus)
    {
        if (drawn <= frame) return (frame - drawn) / 2;
        return CoverOffset(frame / 2 - focus * drawn, frame, drawn);
    }

    /// <summary>Relative tolerance for "the drawn size equals the frame" (floating-point roundoff, not real pixels).</summary>
    public const double CoverEpsilon = 1e-9;

    /// <summary>
    /// Clamps <paramref name="desired"/> to [frame - drawn, 0], the offsets at which an image of size <paramref name="drawn"/>
    /// covers the frame. Scaling by frame / image and back is rarely exact, so a drawn size that should equal the frame can
    /// come out an ulp short, which made Math.Clamp throw ("2.27E-13 cannot be greater than 0", v1.9 resize). A near-zero
    /// gap is normalised to an exact fit; a real gap (image smaller than the frame) centres the image instead of throwing.
    /// </summary>
    public static double CoverOffset(double desired, double frame, double drawn)
    {
        double min = frame - drawn;
        if (min > 0)
        {
            if (min > CoverEpsilon * Math.Max(1, Math.Abs(frame))) return min / 2;
            min = 0;
        }
        return double.IsFinite(desired) ? Math.Clamp(desired, min, 0) : min / 2;
    }

    private static bool Valid(double imageW, double imageH, double frameW, double frameH) =>
        imageW > 0 && imageH > 0 && frameW > 0 && frameH > 0 &&
        double.IsFinite(imageW) && double.IsFinite(imageH) && double.IsFinite(frameW) && double.IsFinite(frameH);

    /// <summary>The focus range that actually changes the picture in this frame (outside it the clamp takes over).</summary>
    public static (double Min, double Max) FocusRange(double frame, double drawn) =>
        drawn <= frame ? (0.5, 0.5) : (frame / (2 * drawn), 1 - frame / (2 * drawn));

    /// <summary>
    /// Drag the image by (dx, dy) frame units. Returns framing whose focus stays within the range visible in this frame,
    /// so dragging past an edge doesn't build up invisible offset.
    /// </summary>
    public static ArtFraming Pan(ArtFraming framing, double imageW, double imageH, double frameW, double frameH, double dx, double dy)
    {
        var f = framing.Normalize();
        if (f.Fit == ArtFit.Fit) return f;
        var r = Layout(imageW, imageH, frameW, frameH, f);
        if (r.Width <= 0 || r.Height <= 0) return f;
        // Start from the focus actually shown (the stored one may be clamped in this frame).
        double cx = (frameW / 2 - r.X) / r.Width, cy = (frameH / 2 - r.Y) / r.Height;
        var (x0, x1) = FocusRange(frameW, r.Width);
        var (y0, y1) = FocusRange(frameH, r.Height);
        return f with { FocusX = Math.Clamp(cx - dx / r.Width, x0, x1), FocusY = Math.Clamp(cy - dy / r.Height, y0, y1) };
    }

    /// <summary>True when filling this frame crops the image (so dragging can reframe it).</summary>
    public static bool CanPan(double imageW, double imageH, double frameW, double frameH, ArtFraming? framing)
    {
        if ((framing?.Fit ?? ArtFit.Fill) == ArtFit.Fit) return false;
        if (framing?.Fit == ArtFit.Extend) return imageW > 0 && imageH > 0 && frameW > 0 && frameH > 0; // v1.53 always movable
        var r = Layout(imageW, imageH, frameW, frameH, framing);
        return r.Width > frameW + 0.5 || r.Height > frameH + 0.5;
    }
}
