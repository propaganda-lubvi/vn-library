using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNLibrary.Core.Models;

namespace VNLibrary.Controls;

/// <summary>
/// Draws an image with Fit or Fill and a focus point (<see cref="ArtFraming"/>), keeping its aspect ratio and centred by
/// default. Unlike <c>Image Stretch=UniformToFill</c>, which crops from the top-left, the crop follows the focus point,
/// so the same part of the picture stays in view at every size. With <see cref="AllowPan"/> the image can be dragged to
/// reframe it; <see cref="Framing"/> is updated two-way.
/// </summary>
public sealed class FramedImage : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(FramedImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => { var fi = (FramedImage)d; fi.DropDerived(); fi.UpdateCursor(); }));

    /// <summary>v1.61.1 a new picture (or none): the turned / cropped copies, edge strips and blur of the old one are let go at once, so a
    /// closed preview doesn't keep its last full-size bitmap (and its turned copy) alive until the next picture.</summary>
    private void DropDerived()
    {
        if (_turnKey is { } tk && ReferenceEquals(tk.Src, Source)) return;
        _cropped = null; _cropKey = null; _turned = null; _turnKey = null;
        _edgeFor = null; _edges = default; _blur = null; _paint = null; _paintKey = null;
    }

    /// <summary>v1.83 the picture's own blur preset (<see cref="ArtFraming.Blur"/>, resolved by the caller: Default means sharp here). Soft keeps
    /// shapes readable, Strong is close to the 1.81 Details blur. The layout is unchanged (the blurred copy is drawn in the sharp picture's
    /// rectangle), so the editor, Try with the interface and the Library scene draw the same thing. Blurred once on the CPU per picture.</summary>
    public ArtBlur Blur { get => _blurLevel; set { if (_blurLevel == value) return; _blurLevel = value; InvalidateVisual(); } }
    private ArtBlur _blurLevel;
    private ImageSource? _paint;
    private (ImageSource Src, ArtBlur Level)? _paintKey;

    /// <summary>What is painted for <paramref name="src"/>: itself, or its blurred copy for Soft / Strong.</summary>
    private ImageSource Paint(ImageSource src)
    {
        if (_blurLevel is not (ArtBlur.Soft or ArtBlur.Strong) || src is not BitmapSource bs) return src;
        if (_paintKey is { } k && ReferenceEquals(k.Src, src) && k.Level == _blurLevel && _paint is not null) return _paint;
        _paint = BlurredCopy(bs, _blurLevel) ?? src;
        _paintKey = (src, _blurLevel);
        return _paint;
    }

    /// <summary>v1.83 Soft: about 640 px wide with a light box blur; Strong: about 160 px wide, radius 6 (the 1.81 Details blur was 160 px, 7).</summary>
    public static BitmapSource? BlurredCopy(BitmapSource src, ArtBlur level)
    {
        try
        {
            int width = level == ArtBlur.Strong ? 160 : 640, radius = level == ArtBlur.Strong ? 6 : 2;
            double k = Math.Min(1.0, (double)width / Math.Max(1, src.PixelWidth));
            BitmapSource small = k < 1 ? new TransformedBitmap(src, new ScaleTransform(k, k)) : src;
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);
            BoxBlur.Apply(px, w, h, radius);
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            result.Freeze();
            return result;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OverflowException) { return null; }
    }
    public static readonly DependencyProperty FramingProperty = DependencyProperty.Register(nameof(Framing), typeof(ArtFraming), typeof(FramedImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, _) => ((FramedImage)d).UpdateCursor()));
    /// <summary>Overrides the framing's fit (e.g. a blurred Fill underlay behind a Fit banner).</summary>
    public static readonly DependencyProperty ForceFitProperty = DependencyProperty.Register(nameof(ForceFit), typeof(ArtFit?), typeof(FramedImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>v1.19: largest enlargement (device pixels per source pixel) before the picture stops covering the frame; 0 = off.</summary>
    public static readonly DependencyProperty MaxUpscaleProperty = DependencyProperty.Register(nameof(MaxUpscale), typeof(double), typeof(FramedImage),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public double MaxUpscale { get => (double)GetValue(MaxUpscaleProperty); set => SetValue(MaxUpscaleProperty, value); }
    /// <summary>v1.19: with <see cref="MaxUpscale"/>, at most this multiple of the frame's width or height is drawn (0 = no limit).</summary>
    public static readonly DependencyProperty MaxOverflowProperty = DependencyProperty.Register(nameof(MaxOverflow), typeof(double), typeof(FramedImage),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public double MaxOverflow { get => (double)GetValue(MaxOverflowProperty); set => SetValue(MaxOverflowProperty, value); }
    /// <summary>Whether the last render was limited by <see cref="MaxUpscale"/> (diagnostics).</summary>
    public bool LastLimited { get; private set; }
    public bool BlendExposedEdges { get; set; }

    /// <summary>
    /// v1.52 soft edge fill: where the framing leaves part of the frame uncovered (Fit, a banner on a 16:9 screen), that part — and only
    /// that part — is filled with a blurred extension of the picture's own neighbouring edge (its edge rows or columns, heavily softened),
    /// and the picture's edge fades into it over a short seam. The picture itself stays sharp, undimmed and unstretched.
    /// </summary>
    public bool SoftEdges { get => _softEdges; set { if (_softEdges == value) return; _softEdges = value; InvalidateVisual(); } }
    private bool _softEdges;
    /// <summary>Whether the last render filled uncovered edges (diagnostics).</summary>
    public bool LastSoftFilled { get; private set; }
    private ImageSource? _edgeFor;
    private (ImageSource? Top, ImageSource? Bottom, ImageSource? Left, ImageSource? Right) _edges;

    public static readonly DependencyProperty AllowPanProperty = DependencyProperty.Register(nameof(AllowPan), typeof(bool), typeof(FramedImage),
        new FrameworkPropertyMetadata(false, (d, _) => ((FramedImage)d).UpdateCursor()));

    /// <summary>
    /// v1.7 banner mode (the Edit preview): when set, the picture is placed exactly like the library's artwork column
    /// (<see cref="ArtFramingMath.BannerLayout"/>): the subject point goes to this fraction of the width.
    /// </summary>
    public double? BannerTarget { get; set; }
    /// <summary>Automatic subject position used while the focus point is centred (banner mode).</summary>
    public double? AutoSubjectX { get; set; }

    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    /// <summary>v1.58 what is drawn: the source, or the part of it the framing's Crop keeps (the file itself is never changed).
    /// v1.61.1 a quarter turn (<see cref="ArtFraming.Rotate"/>) comes first; the crop applies to the turned picture.</summary>
    public ImageSource? Drawn
    {
        get
        {
            var src = Source;
            if (src is not BitmapSource bs || Framing is not { } f || (!f.HasCrop && f.Rotate == 0) || bs.PixelWidth < 2 || bs.PixelHeight < 2) return src;
            int rot = ArtFraming.CleanRotate(f.Rotate);
            var key = (bs, rot, f.CropLeft, f.CropTop, f.CropRight, f.CropBottom);
            if (_cropKey == key && _cropped is not null) return _cropped;
            try
            {
                BitmapSource turned = bs;
                if (rot != 0)
                {
                    // the turned copy is kept for the same source and turn (a crop change reuses it); frozen so render threads can share it
                    if (_turnKey is { } tk && ReferenceEquals(tk.Src, bs) && tk.Rot == rot && _turned is not null) turned = _turned;
                    else { var t = new TransformedBitmap(bs, new RotateTransform(rot)); if (t.CanFreeze) t.Freeze(); _turned = t; _turnKey = (bs, rot); turned = t; }
                }
                if (f.HasCrop)
                {
                    var (x, y, w, h) = f.CropPixels(turned.PixelWidth, turned.PixelHeight);
                    var c = new CroppedBitmap(turned, new System.Windows.Int32Rect(x, y, w, h)); if (c.CanFreeze) c.Freeze();
                    _cropped = c;
                }
                else _cropped = turned;
                _cropKey = key;
            }
            catch (ArgumentException) { return src; }
            return _cropped;
        }
    }
    private ImageSource? _cropped;
    private (BitmapSource, int, double, double, double, double)? _cropKey;
    private BitmapSource? _turned;
    private (BitmapSource Src, int Rot)? _turnKey;
    public ArtFraming? Framing { get => (ArtFraming?)GetValue(FramingProperty); set => SetValue(FramingProperty, value); }
    public ArtFit? ForceFit { get => (ArtFit?)GetValue(ForceFitProperty); set => SetValue(ForceFitProperty, value); }
    public bool AllowPan { get => (bool)GetValue(AllowPanProperty); set => SetValue(AllowPanProperty, value); }

    /// <summary>v1.61.1 draw the picture past the frame's edges too (the background preview's framing mode: the frame is the TV screen,
    /// the rest of the picture shows dimmed around it). Layout is unchanged: framing still works on the frame's own size.</summary>
    public bool ShowOverflow { get => _showOverflow; set { if (_showOverflow == value) return; _showOverflow = value; InvalidateVisual(); } }
    private bool _showOverflow;

    /// <summary>True when the image is cropped here and can be dragged.</summary>
    public bool CanPan => AllowPan && Drawn is { Width: > 0, Height: > 0 } s
                          && (BannerTarget is double t
                              ? ArtFramingMath.BannerCanPan(s.Width, s.Height, ActualWidth, ActualHeight, EffectiveFraming, AutoSubjectX, t)
                              : ArtFramingMath.CanPan(s.Width, s.Height, ActualWidth, ActualHeight, EffectiveFraming));

    private ArtFraming EffectiveFraming
    {
        get
        {
            var f = Framing ?? ArtFraming.Default;
            return ForceFit is { } fit ? f with { Fit = fit } : f;
        }
    }

    private Point? _dragFrom;

    public FramedImage()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SizeChanged += (_, _) => UpdateCursor();
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0); // takes whatever space its parent gives

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new FramedImagePeer(this);

    private sealed class FramedImagePeer(FramedImage owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() =>
            System.Windows.Automation.Peers.AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(FramedImage);
        protected override bool IsContentElementCore() => ((FramedImage)Owner).AllowPan;
        protected override bool IsControlElementCore() => ((FramedImage)Owner).AllowPan;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (AllowPan) dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // whole frame is draggable
        if (Drawn is not { Width: > 0, Height: > 0 } src || w <= 0 || h <= 0) return;
        // v1.61.1 framing: the picture past the frame stays visible (the host dims it), but never past the host itself (the margin around
        // the frame): drawing beyond the window moved the content bounds, and with them a capture's origin
        if (ShowOverflow) dc.PushClip(new RectangleGeometry(new Rect(-Margin.Left, -Margin.Top, w + Margin.Left + Margin.Right, h + Margin.Top + Margin.Bottom)));
        else dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        if (BannerTarget is double t)
        {
            var (r, pillar) = ArtFramingMath.BannerLayout(src.Width, src.Height, w, h, EffectiveFraming, AutoSubjectX, t);
            if (pillar) dc.PushOpacityMask(new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Colors.Black, 0.12), new(Colors.Black, 0.88), new(Colors.Transparent, 1) }, new Point(0, 0), new Point(1, 0)));
            dc.DrawImage(src, new Rect(r.X, r.Y, r.Width, r.Height));
            if (pillar) dc.Pop();
            // Where the library puts the subject: a faint marker, so the preview explains itself.
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(pen, new Point(Math.Round(t * w) + 0.5, 0), new Point(Math.Round(t * w) + 0.5, h));
        }
        else if (MaxUpscale > 0 && src is BitmapSource bs)
        {
            double dpp = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var (r, limited) = ArtFramingMath.BackdropLayout(src.Width, src.Height, bs.PixelWidth, w, h, dpp, EffectiveFraming, MaxUpscale,
                MaxOverflow > 0 ? MaxOverflow : double.PositiveInfinity);
            LastLimited = limited;
            int masks = 0;
            if (limited || BlendExposedEdges)
            {
                // Feather only the sides that end inside the frame, so the picture melts into the gradient behind it.
                const double feather = 0.16;
                bool fl = r.X > 0.5, fr = r.X + r.Width < w - 0.5, ft = r.Y > 0.5, fb = r.Y + r.Height < h - 0.5;
                if (fl || fr) { dc.PushOpacityMask(Feather(new Point(r.X, 0), new Point(r.X + r.Width, 0), fl, fr, feather)); masks++; }
                if (ft || fb) { dc.PushOpacityMask(Feather(new Point(0, r.Y), new Point(0, r.Y + r.Height), ft, fb, feather)); masks++; }
            }
            dc.DrawImage(Paint(src), new Rect(r.X, r.Y, r.Width, r.Height));
            for (int i = 0; i < masks; i++) dc.Pop();
        }
        else
        {
            var r = ArtFramingMath.Layout(src.Width, src.Height, w, h, EffectiveFraming);
            bool fl = r.X > 0.5, fr = r.X + r.Width < w - 0.5, ft = r.Y > 0.5, fb = r.Y + r.Height < h - 0.5;
            LastSoftFilled = SoftEdges && src is BitmapSource && (fl || fr || ft || fb);
            if (!LastSoftFilled) dc.DrawImage(Paint(src), new Rect(r.X, r.Y, r.Width, r.Height));
            else DrawSoftEdges(dc, (BitmapSource)src, r, w, h, fl, fr, ft, fb);
        }
        dc.Pop();
    }

    /// <summary>The uncovered bands from the picture's own edges (blurred by a tiny decode drawn large), then the sharp picture with its
    /// exposed sides feathered into them over a short seam.</summary>
    private void DrawSoftEdges(DrawingContext dc, BitmapSource src, FrameRect r, double w, double h, bool fl, bool fr, bool ft, bool fb)
    {
        if (!ReferenceEquals(_edgeFor, src)) { _edges = EdgeStrips(src); _edgeFor = src; _blur = null; }
        double seam = Math.Clamp(Math.Min(w, h) * 0.035, 12, 64);
        double open = Math.Max(Math.Max(r.X, w - r.X - r.Width) / w, Math.Max(r.Y, h - r.Y - r.Height) / h);
        int masks = 0;
        // v1.71 much of the frame open (a 4:3 picture in Fit, Soft extend zoomed out or moved past an edge): a blurred copy of the whole
        // picture covers the frame and the sharp picture melts into it over a wide feather. 1.53–1.70 also stretched its edge rows across
        // the open space (streaks) and blended over a short seam, which read as a hard vertical boundary.
        if (open > 0.06)
        {
            _blur ??= Blurred(src);
            if (_blur is { } bl)
            {
                double k = Math.Max(w / bl.Width, h / bl.Height) * 1.08;
                dc.DrawImage(bl, new Rect((w - bl.Width * k) / 2, (h - bl.Height * k) / 2, bl.Width * k, bl.Height * k));
                dc.DrawRectangle(SoftVeil, null, new Rect(0, 0, w, h)); // a touch deeper, so the sharp picture stays the subject
                const double wide = 0.12;
                if (fl || fr) { dc.PushOpacityMask(Feather(new Point(r.X, 0), new Point(r.X + r.Width, 0), fl, fr, wide)); masks++; }
                if (ft || fb) { dc.PushOpacityMask(Feather(new Point(0, r.Y), new Point(0, r.Y + r.Height), ft, fb, wide)); masks++; }
                dc.DrawImage(Paint(src), new Rect(r.X, r.Y, r.Width, r.Height));
                for (int i = 0; i < masks; i++) dc.Pop();
                return;
            }
        }
        // a thin uncovered band: the picture's own neighbouring edge continues softly into it
        // the bands reach a little under the picture so the fade has colour behind it
        if (ft && _edges.Top is { } t) dc.DrawImage(t, new Rect(Math.Min(0, r.X), 0, Math.Max(w, r.Width), r.Y + seam));
        if (fb && _edges.Bottom is { } b) dc.DrawImage(b, new Rect(Math.Min(0, r.X), r.Y + r.Height - seam, Math.Max(w, r.Width), h - r.Y - r.Height + seam));
        if (fl && _edges.Left is { } l) dc.DrawImage(l, new Rect(0, Math.Min(0, r.Y), r.X + seam, Math.Max(h, r.Height)));
        if (fr && _edges.Right is { } rt) dc.DrawImage(rt, new Rect(r.X + r.Width - seam, Math.Min(0, r.Y), w - r.X - r.Width + seam, Math.Max(h, r.Height)));
        if (fl || fr) { dc.PushOpacityMask(Feather(new Point(r.X, 0), new Point(r.X + r.Width, 0), fl, fr, Math.Min(0.2, seam / Math.Max(1, r.Width)))); masks++; }
        if (ft || fb) { dc.PushOpacityMask(Feather(new Point(0, r.Y), new Point(0, r.Y + r.Height), ft, fb, Math.Min(0.2, seam / Math.Max(1, r.Height)))); masks++; }
        dc.DrawImage(Paint(src), new Rect(r.X, r.Y, r.Width, r.Height));
        for (int i = 0; i < masks; i++) dc.Pop();
    }

    private ImageSource? _blur;
    private static readonly Brush SoftVeil = MakeVeil();
    private static Brush MakeVeil() { var b = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)); b.Freeze(); return b; }

    /// <summary>v1.53 the whole picture reduced to ~40 px wide: drawn large with smooth scaling it is a soft, blurred copy.</summary>
    private static ImageSource? Blurred(BitmapSource src)
    {
        try
        {
            double k = 20.0 / Math.Max(1, src.PixelWidth); // v1.71 softer (20 px wide): a colour field, not a second picture
            var small = new TransformedBitmap(src, new ScaleTransform(k, k));
            var bmp = new WriteableBitmap(small); bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    /// <summary>Each edge (4 % of the picture) reduced to a few pixels: drawn large with smooth scaling it is a soft continuation of that edge.</summary>
    private static (ImageSource?, ImageSource?, ImageSource?, ImageSource?) EdgeStrips(BitmapSource src)
    {
        try
        {
            int pw = src.PixelWidth, ph = src.PixelHeight;
            if (pw < 8 || ph < 8) return default;
            int ty = Math.Max(2, ph / 25), tx = Math.Max(2, pw / 25);
            ImageSource Strip(Int32Rect area, int outW, int outH)
            {
                var crop = new CroppedBitmap(src, area);
                var small = new TransformedBitmap(crop, new ScaleTransform((double)outW / area.Width, (double)outH / area.Height));
                var bmp = new WriteableBitmap(small);
                bmp.Freeze();
                return bmp;
            }
            return (Strip(new Int32Rect(0, 0, pw, ty), 16, 2), Strip(new Int32Rect(0, ph - ty, pw, ty), 16, 2),
                    Strip(new Int32Rect(0, 0, tx, ph), 2, 16), Strip(new Int32Rect(pw - tx, 0, tx, ph), 2, 16));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException) { return default; }
    }

    private static LinearGradientBrush Feather(Point a, Point b, bool fadeStart, bool fadeEnd, double f)
    {
        var stops = new GradientStopCollection
        {
            new(fadeStart ? Colors.Transparent : Colors.Black, 0), new(Colors.Black, fadeStart ? f : 0),
            new(Colors.Black, fadeEnd ? 1 - f : 1), new(fadeEnd ? Colors.Transparent : Colors.Black, 1),
        };
        return new LinearGradientBrush(stops, a, b) { MappingMode = BrushMappingMode.Absolute };
    }

    private void UpdateCursor() => Cursor = CanPan ? Cursors.SizeAll : null;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!CanPan) return;
        _dragFrom = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragFrom is not { } from || Drawn is not { } src) return;
        var p = e.GetPosition(this);
        Framing = PanBy(src, p.X - from.X, p.Y - from.Y);
        _dragFrom = p;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragFrom = null;
    }

    private void EndDrag()
    {
        if (_dragFrom is null) return;
        _dragFrom = null;
        ReleaseMouseCapture();
    }

    /// <summary>Keyboard reframing for the crop preview (arrow keys move by 2% of the frame).</summary>
    public void Nudge(double fx, double fy)
    {
        if (!CanPan || Drawn is not { } src) return;
        Framing = PanBy(src, -fx * ActualWidth, -fy * ActualHeight);
    }

    private ArtFraming PanBy(ImageSource src, double dx, double dy) =>
        (BannerTarget is double t
            ? ArtFramingMath.BannerPan(EffectiveFraming, src.Width, src.Height, ActualWidth, ActualHeight, dx, dy, AutoSubjectX, t)
            : ArtFramingMath.Pan(EffectiveFraming, src.Width, src.Height, ActualWidth, ActualHeight, dx, dy))
        with { Fit = (Framing ?? ArtFraming.Default).Fit };
}

/// <summary>Gives its child a height of width / <see cref="Aspect"/>, so a frame keeps one aspect ratio at every width.</summary>
public sealed class AspectBox : System.Windows.Controls.Decorator
{
    public static readonly DependencyProperty AspectProperty = DependencyProperty.Register(nameof(Aspect), typeof(double), typeof(AspectBox),
        new FrameworkPropertyMetadata(ArtFramingMath.BannerAspect, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Aspect { get => (double)GetValue(AspectProperty); set => SetValue(AspectProperty, value); }

    private Size For(double width)
    {
        double a = Aspect > 0.05 && double.IsFinite(Aspect) ? Aspect : ArtFramingMath.BannerAspect;
        return new Size(width, Math.Round(width / a));
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double w = double.IsInfinity(constraint.Width) ? 440 : constraint.Width;
        var s = For(w);
        Child?.Measure(s);
        return s;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var s = For(arrangeSize.Width);
        Child?.Arrange(new Rect(s));
        return s;
    }
}
