using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNLibrary.Core;
using VNLibrary.Core.Models;

namespace VNLibrary.Services;

/// <summary>Image loading and generated placeholder artwork.</summary>
public static class Art
{
    /// <summary>Loads an image without locking the file. Returns null if it can't be decoded.</summary>
    /// <summary>
    /// v1.31 <paramref name="src"/> drawn into a frame of the given shape with <see cref="ArtFramingMath.Layout"/> (focus, Fit /
    /// Fill, zoom), as a frozen bitmap <paramref name="width"/> pixels wide (Fit leaves dark bars).
    /// </summary>
    public static BitmapSource Framed(BitmapSource src, double aspect, ArtFraming framing, int width)
    {
        int w = Math.Max(16, width), h = Math.Max(16, (int)Math.Round(w / aspect));
        var r = ArtFramingMath.Layout(src.PixelWidth, src.PixelHeight, w, h, framing);
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0B, 0x08, 0x09)), null, new System.Windows.Rect(0, 0, w, h));
            dc.PushClip(new System.Windows.Media.RectangleGeometry(new System.Windows.Rect(0, 0, w, h)));
            dc.DrawImage(src, new System.Windows.Rect(r.X, r.Y, r.Width, r.Height));
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    public static BitmapSource? Load(string? path, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bi = new BitmapImage();
            bi.BeginInit();
            // Stream sources are never cached by WPF (and IgnoreImageCache throws without a UriSource).
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = decodeWidth;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not load image {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// v1.67 only <paramref name="band"/> (in the coordinates of the picture decoded at <paramref name="decodeWidth"/>) of a picture: the
    /// decoder scales and clips in one pipeline (<see cref="BitmapImage.SourceRect"/>), so only the band's pixels are ever held. Used for a
    /// wallpaper much taller or wider than the screen it fills: v1.66 held a 3506×6000 portrait wallpaper (84 MB decoded, the same
    /// again in WPF's render copy) to show a 3506×1972 band of it.
    /// </summary>
    /// <para>v1.83.1 <paramref name="band"/> is in the FILE's pixels and <paramref name="outWidth"/> is the width of the decoded band: WPF crops
    /// the file's pixels with SourceRect first and then scales that crop to DecodePixelWidth (see <c>ArtFramingMath.ShownBand</c>).</para>
    public static BitmapSource? LoadBand(string? path, int outWidth, Int32Rect band)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || band.Width < 1 || band.Height < 1 || outWidth < 1) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = outWidth;
            bi.SourceRect = band;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not load a band of image {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// v1.35 a large picture at no more than <paramref name="maxWidth"/> pixels and never wider than the file itself. <see cref="Load"/>
    /// with a decode width above the original makes the decoder enlarge it (v1.34 decoded Virtue's Last Reward's 960×544 screenshot
    /// at 3840×2304): one smoothing pass there and another when it is drawn. Here the display does the only enlargement.
    /// </summary>
    /// <summary>v1.62 a My Artwork picture in its saved orientation (a quarter turn from the background's or rotation picture's framing):
    /// decoded so the TURNED picture is about <paramref name="maxWidth"/> wide (never wider than the file), then turned in memory. The
    /// file is never changed and nothing is cached by a turned key, so a later turn can't be applied twice.</summary>
    public static BitmapSource? LoadTurned(string? path, int maxWidth, int turn)
    {
        turn = ((turn % 360) + 360) % 360;
        if (turn == 0) return LoadUpTo(path, maxWidth);
        BitmapSource? b;
        if (turn is 90 or 270 && PixelSize(path) is { } px)
            b = Load(path, (int)Math.Max(1, Math.Min(px.Width, Math.Round(maxWidth * (double)px.Width / Math.Max(1, px.Height)))));
        else b = LoadUpTo(path, maxWidth);
        return Turned(b, turn);
    }

    /// <summary>v1.62 <paramref name="b"/> turned clockwise by a multiple of 90° (frozen).</summary>
    public static BitmapSource? Turned(BitmapSource? b, int turn)
    {
        turn = ((turn % 360) + 360) % 360;
        if (b is null || turn == 0) return b;
        var t = new TransformedBitmap(b, new System.Windows.Media.RotateTransform(turn));
        t.Freeze();
        return t;
    }

    public static BitmapSource? LoadUpTo(string? path, int maxWidth)
    {
        if (PixelSize(path) is not { } size) return Load(path, maxWidth);
        return Load(path, Math.Max(1, Math.Min(size.Width, maxWidth)));
    }

    /// <summary>
    /// v1.24 covers: like <see cref="Load"/>, but a thin light scan border on any edge (<see cref="Core.Models.EdgeTrim"/>) is left
    /// out, so a dark rounded poster has no light seam along its edges. Only the outer 1–2 decoded lines; the file is untouched.
    /// </summary>
    /// <summary>v1.53 the 2:3 part of a picture the poster editor framed (<see cref="PosterCrop"/>), decoded about <paramref name="width"/> wide.</summary>
    public static BitmapSource? LoadPosterCrop(string? path, ArtFraming framing, int width)
    {
        if (path is null || PixelSize(path) is not { } px) return null;
        if (framing.Normalize().Fit == ArtFit.Fit) return LoadPosterFit(path, width); // v1.55 Fit: the whole picture in the card
        try
        {
            var (x, y, w, h) = Core.Models.PosterCrop.SourceRect(px.Width, px.Height, framing);
            if (w <= 0 || h <= 0) return null;
            int decode = (int)Math.Min(px.Width, Math.Ceiling(px.Width * (double)width / Math.Max(1, w)));
            var src = Load(path, decode);
            if (src is null) return null;
            double k = src.PixelWidth / (double)px.Width;
            var rect = new Int32Rect((int)(x * k), (int)(y * k), Math.Max(1, Math.Min(src.PixelWidth - (int)(x * k), (int)(w * k))), Math.Max(1, Math.Min(src.PixelHeight - (int)(y * k), (int)(h * k))));
            var crop = new CroppedBitmap(src, rect);
            crop.Freeze();
            return crop;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException) { Log.Warn($"Poster crop of {Path.GetFileName(path)} failed ({ex.Message}); the whole cover is used"); return null; }
    }

    /// <summary>
    /// v1.55 a poster in Fit: the whole picture, proportions kept, centred in a 2:3 card <paramref name="width"/> pixels wide; the room
    /// it leaves is filled with its own edge colours (top / bottom, or left / right). Pixel work only, so any thread can build it, and
    /// the poster editor shows this same bitmap, so the saved card matches the preview exactly.
    /// </summary>
    public static BitmapSource? LoadPosterFit(string? path, int width)
    {
        if (path is null || PixelSize(path) is not { } px) return null;
        try
        {
            int cw = Math.Max(16, width), ch = (int)Math.Round(cw * 1.5);
            double s = Math.Min((double)cw / px.Width, (double)ch / px.Height);
            int iw = Math.Clamp((int)Math.Round(px.Width * s), 1, cw), ih = Math.Clamp((int)Math.Round(px.Height * s), 1, ch);
            var src = Load(path, Math.Max(1, Math.Min(px.Width, Math.Max(iw, 16))));
            if (src is null) return null;
            BitmapSource scaled = new TransformedBitmap(src, new ScaleTransform(iw / (double)src.PixelWidth, ih / (double)src.PixelHeight));
            scaled = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            int sw = Math.Min(cw, scaled.PixelWidth), sh = Math.Min(ch, scaled.PixelHeight);
            var img = new byte[scaled.PixelWidth * scaled.PixelHeight * 4];
            scaled.CopyPixels(img, scaled.PixelWidth * 4, 0);
            int stride = scaled.PixelWidth * 4;
            uint Avg(int x0, int x1, int y0, int y1)
            {
                long r = 0, g = 0, b = 0, n = 0;
                for (int y = Math.Max(0, y0); y < Math.Min(sh, y1); y++)
                    for (int x = Math.Max(0, x0); x < Math.Min(sw, x1); x++) { int i = y * stride + x * 4; b += img[i]; g += img[i + 1]; r += img[i + 2]; n++; }
                if (n == 0) return 0xFF1A1517;
                return 0xFF000000u | (uint)(r / n) << 16 | (uint)(g / n) << 8 | (uint)(b / n);
            }
            int bandY = Math.Max(1, sh / 33), bandX = Math.Max(1, sw / 33);
            uint top = Avg(0, sw, 0, bandY), bottom = Avg(0, sw, sh - bandY, sh), left = Avg(0, bandX, 0, sh), right = Avg(sw - bandX, sw, 0, sh);
            int ox = (cw - sw) / 2, oy = (ch - sh) / 2;
            var canvas = new byte[cw * ch * 4];
            for (int y = 0; y < ch; y++)
            {
                for (int x = 0; x < cw; x++)
                {
                    bool inside = x >= ox && x < ox + sw && y >= oy && y < oy + sh;
                    if (inside) continue;
                    uint c = y < oy ? top : y >= oy + sh ? bottom : x < ox ? left : right;
                    int i = (y * cw + x) * 4;
                    canvas[i] = (byte)c; canvas[i + 1] = (byte)(c >> 8); canvas[i + 2] = (byte)(c >> 16); canvas[i + 3] = 0xFF;
                }
                if (y >= oy && y < oy + sh) Buffer.BlockCopy(img, (y - oy) * stride, canvas, (y * cw + ox) * 4, sw * 4);
            }
            for (int i = 3; i < canvas.Length; i += 4) canvas[i] = 0xFF; // opaque (a transparent PNG shows over its band colour as on a card)
            var bmp = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, canvas, cw * 4);
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException or NotSupportedException) { Log.Warn($"Poster fit of {Path.GetFileName(path)} failed ({ex.Message}); the whole cover is used"); return null; }
    }

    public static BitmapSource? LoadCover(string? path, int decodeWidth)
    {
        var src = Load(path, decodeWidth);
        if (src is null || src.PixelWidth < 32 || src.PixelHeight < 32) return src;
        try
        {
            var bgra = src.Format == PixelFormats.Bgra32 || src.Format == PixelFormats.Bgr32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            double Lum(int x, int y, int cw, int ch)
            {
                var px = new byte[cw * ch * 4];
                bgra.CopyPixels(new Int32Rect(x, y, cw, ch), px, cw * 4, 0);
                double sum = 0;
                for (int i = 0; i < px.Length; i += 4) sum += 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2];
                return sum / (cw * ch);
            }
            int Edge(Func<int, double> line) => Core.Models.EdgeTrim.Lines(Enumerable.Range(0, 5).Select(line).ToArray());
            int top = Edge(k => Lum(0, k, w, 1)), bottom = Edge(k => Lum(0, h - 1 - k, w, 1));
            int left = Edge(k => Lum(k, 0, 1, h)), right = Edge(k => Lum(w - 1 - k, 0, 1, h));
            if (top + bottom + left + right == 0) return src;
            var crop = new CroppedBitmap(src, new Int32Rect(left, top, w - left - right, h - top - bottom));
            crop.Freeze();
            Log.Info($"Cover {Path.GetFileName(path)}: light edge lines left out (top {top}, right {right}, bottom {bottom}, left {left} px of {w}x{h})");
            return crop;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not check cover edges of {path}: {ex.Message}");
            return src;
        }
    }

    /// <summary>
    /// A small, heavily blurred copy for the ambient backdrop when no full-size background exists. Blurred once on the CPU,
    /// so the window doesn't run a full-screen blur effect every frame; upscaling an already-blurred image stays smooth.
    /// </summary>
    public static BitmapSource? LoadSoft(string? path, int width = 192, int radius = 7) => Soften(Load(path, width), radius, path);

    /// <summary>v1.50 a blurred copy of an already decoded picture (scaled to about <paramref name="width"/> px first); any thread.</summary>
    public static BitmapSource? SoftenImage(ImageSource? img, int width = 96, int radius = 5)
    {
        if (img is not BitmapSource bs || bs.PixelWidth < 2) return null;
        double k = Math.Min(1.0, (double)width / bs.PixelWidth);
        BitmapSource small = k < 1 ? new TransformedBitmap(bs, new ScaleTransform(k, k)) : bs;
        return Soften(small, radius, "(image)");
    }

    private static BitmapSource? Soften(BitmapSource? src, int radius, string? path)
    {
        if (src is null) return null;
        try
        {
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);
            Core.Models.BoxBlur.Apply(px, w, h, radius);
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            result.Freeze();
            return result;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not blur image {path}: {ex.Message}");
            return null;
        }
    }

    public static bool CanDecode(string path) => Load(path, 64) is not null;

    private static readonly Dictionary<string, Core.Models.GameUiReport> UiCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>v1.21: does this picture show game UI along its bottom (text box, SAVE / LOAD bar)? Cached per file; null if unreadable.</summary>
    /// <summary>v1.74.1 the game-UI check for this file is already known (no decode needed).</summary>
    public static bool GameUiKnown(string? path) { if (string.IsNullOrWhiteSpace(path)) return true; lock (UiCache) return UiCache.ContainsKey(path); }

    public static Core.Models.GameUiReport? GameUi(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (UiCache) if (UiCache.TryGetValue(path, out var hit)) return hit;
        var src = Load(path, 320);
        if (src is null) return null;
        try
        {
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);
            var r = Core.Models.GameUiDetector.Analyze(px, w, h);
            lock (UiCache) UiCache[path] = r;
            Log.Info($"Game UI check for {Path.GetFileName(path)}: {(r.HasUi ? $"UI from {r.UiTop:P0} of the height" : "clean")} (bottom detail ×{r.Score})");
            return r;
        }
        catch (Exception ex) { Log.Warn($"Game UI check failed for {path}: {ex.Message}"); return null; }
    }

    /// <summary>Pixel size from the image header (no full decode). Null if unreadable.</summary>
    public static (int Width, int Height)? PixelSize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var f = dec.Frames[0];
            return (f.PixelWidth, f.PixelHeight);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read image size of {path}: {ex.Message}");
            return null;
        }
    }

    public const int MinBackgroundWidth = 1280, MinBackgroundHeight = 720;
    public static bool IsBackgroundSize((int Width, int Height)? s) => s is { } v && v.Width >= MinBackgroundWidth && v.Height >= MinBackgroundHeight;

    /// <summary>Verification hook: VNLIBRARY_DEBUG_ART_DELAY_MS simulates slow disks/network for background loads.</summary>
    public static readonly int DebugDelayMs = int.TryParse(Environment.GetEnvironmentVariable("VNLIBRARY_DEBUG_ART_DELAY_MS"), out var d) ? Math.Clamp(d, 0, 20000) : 0;

    private static readonly Dictionary<string, ImageSource> PlaceholderCache = new();

    public static ImageSource CoverPlaceholder(string title, string edition) =>
        Placeholder(title, edition, 400, 600, banner: false);

    public static ImageSource BannerPlaceholder(string title, string edition) =>
        Placeholder(title, edition, 1280, 480, banner: true);

    private static ImageSource Placeholder(string title, string edition, int w, int h, bool banner)
    {
        var key = $"{banner}|{title}|{edition}";
        lock (PlaceholderCache)
            if (PlaceholderCache.TryGetValue(key, out var cached)) return cached;

        uint hash = 2166136261;
        foreach (var ch in (title + "\u0001" + edition).ToLowerInvariant()) hash = (hash ^ ch) * 16777619;
        // Finalize (murmur3 fmix) so similar strings spread out, then pick from distinct, pleasant hues.
        hash ^= hash >> 16; hash *= 0x85EBCA6B; hash ^= hash >> 13; hash *= 0xC2B2AE35; hash ^= hash >> 16;
        double[] hues = [214, 258, 286, 322, 348, 14, 32, 168, 192, 236, 300, 120];
        double hue = hues[hash % (uint)hues.Length];
        // Quiet: low saturation and dark, so a missing cover sits calmly between real artwork.
        var top = FromHsl(hue, 0.20, 0.19);
        var bottom = FromHsl((hue + 30) % 360, 0.22, 0.08);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var rect = new Rect(0, 0, w, h);
            dc.DrawRectangle(new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0.6, 1)), null, rect);
            // Soft highlight
            var glow = new RadialGradientBrush(Color.FromArgb(34, 255, 255, 255), Colors.Transparent)
            { Center = new Point(0.25, 0.15), GradientOrigin = new Point(0.25, 0.15), RadiusX = 0.9, RadiusY = 0.7 };
            dc.DrawRectangle(glow, null, rect);
            // Fine diagonal lines
            var linePen = new Pen(new SolidColorBrush(Color.FromArgb(7, 255, 255, 255)), 1.5);
            for (int x = -h; x < w; x += 22) dc.DrawLine(linePen, new Point(x, h), new Point(x + h, 0));

            var face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Light, FontStretches.Normal);
            var faceBold = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var white = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
            var dim = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));

            var initials = Initials(title);
            var big = new FormattedText(initials, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, banner ? 190 : 150, dim, 1.0);
            var titleText = new FormattedText(string.IsNullOrWhiteSpace(title) ? "Untitled" : title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, faceBold, banner ? 54 : 34, white, 1.0)
            {
                MaxTextWidth = banner ? w * 0.6 : w - 56,
                MaxLineCount = 3,
                Trimming = TextTrimming.WordEllipsis,
                TextAlignment = banner ? TextAlignment.Left : TextAlignment.Center,
            };
            if (banner)
            {
                dc.DrawText(big, new Point(w - big.Width - 70, (h - big.Height) / 2));
                dc.DrawText(titleText, new Point(70, h - titleText.Height - 80));
            }
            else
            {
                dc.DrawText(big, new Point((w - big.Width) / 2, h * 0.36 - big.Height / 2));
                dc.DrawText(titleText, new Point(28, h - titleText.Height - (string.IsNullOrWhiteSpace(edition) ? 44 : 78)));
                if (!string.IsNullOrWhiteSpace(edition))
                {
                    var ed = new FormattedText(edition.ToUpperInvariant(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, faceBold, 17, dim, 1.0)
                    { MaxTextWidth = w - 56, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
                    dc.DrawText(ed, new Point(28, h - 58));
                }
            }
            dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 2), new Rect(1, 1, w - 2, h - 2));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        lock (PlaceholderCache) PlaceholderCache[key] = rtb;
        return rtb;
    }

    private static string Initials(string title)
    {
        var words = (title ?? "").Split([' ', '-', '_', ':', '~', '!', '.'], StringSplitOptions.RemoveEmptyEntries);
        var letters = words.Where(wd => char.IsLetterOrDigit(wd[0])).Take(2).Select(wd => char.ToUpperInvariant(wd[0])).ToArray();
        if (letters.Length == 0 && title?.Length > 0) return title[..1].ToUpperInvariant();
        return letters.Length == 0 ? "VN" : new string(letters);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x),
            < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
