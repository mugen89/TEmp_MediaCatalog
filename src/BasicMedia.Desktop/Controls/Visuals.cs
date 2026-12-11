using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// An image with rounded corners that loads asynchronously and crops like UniformToFill with a movable
/// vertical focus (the hero backdrop's "position"). Draws <see cref="Fallback"/> (+ optional <see cref="Initials"/>) until loaded.
/// </summary>
public sealed class CoverView : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(CoverView),
        new FrameworkPropertyMetadata(null, (d, _) =>
        {
            var c = (CoverView)d;
            c.Reload();
            if (c.Playing) c.Replay();
        }));
    /// <summary>
    /// Plays while true (bound to the mouse being over a tile): the pictures of <see cref="Frames"/> in turn, else an
    /// animated GIF's own frames. Stopped, the still shows again.
    /// </summary>
    public static readonly DependencyProperty PlayingProperty = DependencyProperty.Register(nameof(Playing), typeof(bool), typeof(CoverView),
        new FrameworkPropertyMetadata(false, (d, _) => ((CoverView)d).Replay()));
    /// <summary>Pictures shown in turn while <see cref="Playing"/>: a clip's screenshots, in time order, like a glimpse of it.</summary>
    public static readonly DependencyProperty FramesProperty = DependencyProperty.Register(nameof(Frames), typeof(IReadOnlyList<string>), typeof(CoverView),
        new FrameworkPropertyMetadata(null, (d, _) =>
        {
            var c = (CoverView)d;
            if (c.Playing) c.Replay();
        }));
    public bool Playing { get => (bool)GetValue(PlayingProperty); set => SetValue(PlayingProperty, value); }
    public IReadOnlyList<string>? Frames { get => (IReadOnlyList<string>?)GetValue(FramesProperty); set => SetValue(FramesProperty, value); }
    public static readonly DependencyProperty FallbackProperty = DependencyProperty.Register(nameof(Fallback), typeof(Brush), typeof(CoverView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(CoverView),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FocusYProperty = DependencyProperty.Register(nameof(FocusY), typeof(double), typeof(CoverView),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FocusXProperty = DependencyProperty.Register(nameof(FocusX), typeof(double), typeof(CoverView),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>1 = the image just fills (or, with <see cref="Fit"/>, just fits); above 1 zooms in.</summary>
    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(nameof(Zoom), typeof(double), typeof(CoverView),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Show the whole image (letterboxed) instead of filling and cropping.</summary>
    public static readonly DependencyProperty FitProperty = DependencyProperty.Register(nameof(Fit), typeof(bool), typeof(CoverView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MirrorProperty = DependencyProperty.Register(nameof(Mirror), typeof(bool), typeof(CoverView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InitialsProperty = DependencyProperty.Register(nameof(Initials), typeof(string), typeof(CoverView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InitialsBrushProperty = DependencyProperty.Register(nameof(InitialsBrush), typeof(Brush), typeof(CoverView),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsIconProperty = DependencyProperty.Register(nameof(IsIcon), typeof(bool), typeof(CoverView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Corners to round: top-left, top-right, bottom-right, bottom-left (all by default).</summary>
    public static readonly DependencyProperty CornersProperty = DependencyProperty.Register(nameof(Corners), typeof(CornerRadius?), typeof(CoverView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Source { get => (string?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public Brush? Fallback { get => (Brush?)GetValue(FallbackProperty); set => SetValue(FallbackProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public double FocusY { get => (double)GetValue(FocusYProperty); set => SetValue(FocusYProperty, value); }
    public double FocusX { get => (double)GetValue(FocusXProperty); set => SetValue(FocusXProperty, value); }
    public double Zoom { get => (double)GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public bool Fit { get => (bool)GetValue(FitProperty); set => SetValue(FitProperty, value); }
    public bool Mirror { get => (bool)GetValue(MirrorProperty); set => SetValue(MirrorProperty, value); }
    public string? Initials { get => (string?)GetValue(InitialsProperty); set => SetValue(InitialsProperty, value); }
    public Brush InitialsBrush { get => (Brush)GetValue(InitialsBrushProperty); set => SetValue(InitialsBrushProperty, value); }
    public bool IsIcon { get => (bool)GetValue(IsIconProperty); set => SetValue(IsIconProperty, value); }
    public CornerRadius? Corners { get => (CornerRadius?)GetValue(CornersProperty); set => SetValue(CornersProperty, value); }

    private BitmapSource? _img;
    private string? _loadedFor;
    private Size _loadedSize;
    private CancellationTokenSource? _cts;
    // playing: the frame drawn instead of the still, what moves it on, and what stops its loads
    private BitmapSource? _frame;
    private FramePlayer? _player;
    private CancellationTokenSource? _playCts;
    private Size _playSize;

    public CoverView()
    {
        Loaded += (_, _) =>
        {
            Reload();
            if (Playing) Replay();
        };
        Unloaded += (_, _) =>
        {
            _cts?.Cancel();
            _cts = null;
            StopPlaying();
        };
        SizeChanged += (_, e) =>
        {
            if (_img is not null && (e.NewSize.Width > _loadedSize.Width * 1.35 || e.NewSize.Height > _loadedSize.Height * 1.35)) Reload(force: true);
            else if (_img is null && _loadedFor is null) Reload();
            // a GIF playing in a box grown well past the one its frames were made for: made again, sharp
            if (_player is not null && Frames is not { Count: > 0 } && (e.NewSize.Width > _playSize.Width * 1.35 || e.NewSize.Height > _playSize.Height * 1.35)) Replay();
        };
    }

    private void Reload(bool force = false)
    {
        var src = Source;
        if (string.IsNullOrWhiteSpace(src)) { _cts?.Cancel(); _img = null; _loadedFor = null; InvalidateVisual(); return; }
        if (!IsLoaded) return;
        if (!force && src == _loadedFor && _img is not null) return;
        var size = RenderSize;
        if (size.Width < 1 && size.Height < 1) size = new Size(Width is > 0 ? Width : 240, Height is > 0 ? Height : 160);
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(size.Width * dpi.DpiScaleX), h = (int)Math.Ceiling(size.Height * dpi.DpiScaleY);
        if (ImageLoader.TryGet(src, w, h) is { } hit)
        {
            _img = hit; _loadedFor = src; _loadedSize = size; InvalidateVisual(); return;
        }
        if (src != _loadedFor) { _img = null; InvalidateVisual(); }
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _loadedFor = src;
        _ = LoadAsync(src, w, h, size, cts.Token);
    }

    private async Task LoadAsync(string src, int w, int h, Size size, CancellationToken ct)
    {
        var bmp = await ImageLoader.LoadAsync(src, w, h, ct);
        if (ct.IsCancellationRequested || Source != src) return;
        _img = bmp;
        _loadedSize = size;
        InvalidateVisual();
    }

    // ---- playing (a clip's screenshots in turn, or a GIF's frames) ---------------------------------------

    /// <summary>Start or stop playing for the current <see cref="Playing"/>, <see cref="Frames"/> and source.</summary>
    private void Replay()
    {
        StopPlaying();
        if (!Playing || !IsLoaded || ImageLoader.Placeholders) return;
        var (w, h) = PixelSize();
        _playSize = RenderSize;
        var cts = _playCts = new CancellationTokenSource();
        if (Frames is { Count: > 0 } frames)
        {
            var list = frames.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var still = Source is { Length: > 0 } s ? list.FindIndex(f => string.Equals(f, s, StringComparison.OrdinalIgnoreCase)) : -1;
            if (still >= 0)
            {
                // the still is one of them (a screenshot made the cover): from the one after it, round to it again
                if (list.Count < 2) return;
                list = [.. list.Skip(still + 1), .. list.Take(still + 1)];
            }
            else if (Source is { Length: > 0 } cover && list.Count > 0) list.Add(cover); // the still takes its turn too
            if (list.Count == 0) return;
            foreach (var f in list.Take(2))
                if (ImageLoader.TryGet(f, w, h) is null) _ = ImageLoader.LoadAsync(f, w, h, cts.Token);
            // a moment first: passing over a tile on the way to another doesn't flash it
            _player = new FramePlayer(list.Count, _ => TimeSpan.FromMilliseconds(650), i => _ = ShowFrameAsync(list, i, w, h, cts.Token), TimeSpan.FromMilliseconds(220));
        }
        else if (ImageLoader.IsGif(Source)) _ = PlayGifAsync(Source!, w, h, cts.Token);
    }

    private async Task ShowFrameAsync(List<string> list, int i, int w, int h, CancellationToken ct)
    {
        var img = ImageLoader.TryGet(list[i], w, h) ?? await ImageLoader.LoadAsync(list[i], w, h, ct);
        if (ct.IsCancellationRequested || img is null) return;
        _frame = img;
        InvalidateVisual();
        var next = list[(i + 1) % list.Count];
        if (ImageLoader.TryGet(next, w, h) is null) _ = ImageLoader.LoadAsync(next, w, h, ct); // ready for its turn
    }

    private async Task PlayGifAsync(string src, int w, int h, CancellationToken ct)
    {
        var anim = await ImageLoader.LoadAnimationAsync(src, w, h, Fit, ct);
        if (anim is null || ct.IsCancellationRequested || Source != src) return;
        _player = FramePlayer.Play(anim, f =>
        {
            _frame = f;
            InvalidateVisual();
        });
    }

    private void StopPlaying()
    {
        _playCts?.Cancel();
        _playCts = null;
        _player?.Stop();
        _player = null;
        if (_frame is null) return;
        _frame = null;
        InvalidateVisual();
    }

    private (int W, int H) PixelSize()
    {
        var size = RenderSize;
        if (size.Width < 1 && size.Height < 1) size = new Size(Width is > 0 ? Width : 240, Height is > 0 ? Height : 160);
        var dpi = VisualTreeHelper.GetDpi(this);
        return ((int)Math.Ceiling(size.Width * dpi.DpiScaleX), (int)Math.Ceiling(size.Height * dpi.DpiScaleY));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        if (rect.Width < 1 || rect.Height < 1) return;
        var geo = Rounded(rect);
        var img = _frame ?? _img;
        if (img is not null)
        {
            if (!Fit && !Mirror && Math.Abs(Zoom - 1) < 0.001 && Math.Abs(FocusX - 0.5) < 0.001)
            {
                var brush = new ImageBrush(img) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Viewbox = CropBox(img, rect) };
                brush.Freeze();
                dc.DrawGeometry(brush, null, geo);
                return;
            }
            // Fit / zoom / horizontal focus / mirror: place the image, then clip it to the rounded shape.
            double ia = (double)img.PixelWidth / Math.Max(1, img.PixelHeight), ca = rect.Width / rect.Height;
            double dw, dh;
            if ((ia > ca) != Fit) { dh = rect.Height; dw = dh * ia; }
            else { dw = rect.Width; dh = dw / ia; }
            var z = Math.Clamp(Zoom, 0.1, 10);
            dw *= z; dh *= z;
            var dest = new Rect((rect.Width - dw) * Math.Clamp(FocusX, 0, 1), (rect.Height - dh) * Math.Clamp(FocusY, 0, 1), dw, dh);
            dc.PushClip(geo);
            if (Mirror) dc.PushTransform(new ScaleTransform(-1, 1, rect.Width / 2, 0));
            dc.DrawImage(img, dest);
            if (Mirror) dc.Pop();
            dc.Pop();
            return;
        }
        dc.DrawGeometry(Fallback ?? Brushes.DimGray, null, geo);
        if (!string.IsNullOrEmpty(Initials))
        {
            var size = Math.Max(10, Math.Min(rect.Width, rect.Height) * (IsIcon ? 0.3 : 0.34));
            var face = IsIcon ? new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                              : new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var ft = new FormattedText(Initials, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, InitialsBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point((rect.Width - ft.Width) / 2, (rect.Height - ft.Height) / 2));
        }
    }

    private Geometry Rounded(Rect rect)
    {
        var c = Corners ?? new CornerRadius(Radius);
        if (c.TopLeft == c.TopRight && c.TopRight == c.BottomRight && c.BottomRight == c.BottomLeft)
            return new RectangleGeometry(rect, c.TopLeft, c.TopLeft);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            double l = rect.Left, t = rect.Top, r = rect.Right, b = rect.Bottom;
            ctx.BeginFigure(new Point(l + c.TopLeft, t), true, true);
            ctx.LineTo(new Point(r - c.TopRight, t), false, false);
            if (c.TopRight > 0) ctx.ArcTo(new Point(r, t + c.TopRight), new Size(c.TopRight, c.TopRight), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r, b - c.BottomRight), false, false);
            if (c.BottomRight > 0) ctx.ArcTo(new Point(r - c.BottomRight, b), new Size(c.BottomRight, c.BottomRight), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(l + c.BottomLeft, b), false, false);
            if (c.BottomLeft > 0) ctx.ArcTo(new Point(l, b - c.BottomLeft), new Size(c.BottomLeft, c.BottomLeft), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(l, t + c.TopLeft), false, false);
            if (c.TopLeft > 0) ctx.ArcTo(new Point(l + c.TopLeft, t), new Size(c.TopLeft, c.TopLeft), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>Relative viewbox that fills the rect without distortion; vertical crop follows FocusY (0 top … 1 bottom).</summary>
    private Rect CropBox(BitmapSource img, Rect rect)
    {
        double ia = (double)img.PixelWidth / Math.Max(1, img.PixelHeight), ca = rect.Width / rect.Height;
        if (ia > ca)
        {
            var f = ca / ia;
            return new Rect((1 - f) / 2, 0, f, 1);
        }
        var v = ia / ca;
        return new Rect(0, (1 - v) * Math.Clamp(FocusY, 0, 1), 1, v);
    }
}

/// <summary>A small circular progress ring (catalog completion).</summary>
public sealed class Ring : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(2.5, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Ring),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Ring),
        new FrameworkPropertyMetadata(Brushes.LimeGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var d = Math.Min(RenderSize.Width, RenderSize.Height);
        if (d <= Thickness * 2) return;
        var r = (d - Thickness) / 2;
        var c = new Point(RenderSize.Width / 2, RenderSize.Height / 2);
        dc.DrawEllipse(null, new Pen(Track, Thickness), c, r, r);
        var v = Math.Clamp(Value, 0, 1);
        if (v <= 0) return;
        var pen = new Pen(Fill, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (v >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
        var angle = v * 2 * Math.PI;
        var start = new Point(c.X, c.Y - r);
        var end = new Point(c.X + r * Math.Sin(angle), c.Y - r * Math.Cos(angle));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>0–5 star rating. Click a star to set it; click the current value again to clear.</summary>
public sealed class StarRating : StackPanel
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(StarRating),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((StarRating)d).Paint(-1)));
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(nameof(IsReadOnly), typeof(bool), typeof(StarRating),
        new PropertyMetadata(false));
    public static readonly DependencyProperty StarSizeProperty = DependencyProperty.Register(nameof(StarSize), typeof(double), typeof(StarRating),
        new PropertyMetadata(14d, (d, _) => ((StarRating)d).Build()));
    public static readonly RoutedEvent RatedEvent = EventManager.RegisterRoutedEvent(nameof(Rated), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(StarRating));

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool IsReadOnly { get => (bool)GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public double StarSize { get => (double)GetValue(StarSizeProperty); set => SetValue(StarSizeProperty, value); }
    public event RoutedEventHandler Rated { add => AddHandler(RatedEvent, value); remove => RemoveHandler(RatedEvent, value); }

    public StarRating()
    {
        Orientation = Orientation.Horizontal;
        Build();
        MouseLeave += (_, _) => Paint(-1);
    }

    private void Build()
    {
        Children.Clear();
        for (var i = 1; i <= 5; i++)
        {
            var n = i;
            var t = new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = StarSize, Margin = new Thickness(0, 0, StarSize * 0.15, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand,
            };
            t.MouseEnter += (_, _) => { if (!IsReadOnly) Paint(n); };
            t.MouseLeftButtonUp += (_, e) =>
            {
                if (IsReadOnly) return;
                Value = Value == n ? 0 : n;
                RaiseEvent(new RoutedEventArgs(RatedEvent, this));
                e.Handled = true;
            };
            t.MouseLeftButtonDown += (_, e) => { if (!IsReadOnly) e.Handled = true; };
            Children.Add(t);
        }
        Paint(-1);
    }

    private void Paint(int hover)
    {
        var v = hover > 0 ? hover : Value;
        for (var i = 0; i < Children.Count; i++)
        {
            var t = (TextBlock)Children[i];
            var on = i < v;
            t.Text = on ? Glyph.StarFill : Glyph.Star;
            t.SetResourceReference(TextBlock.ForegroundProperty, on ? "B.Star" : "B.TextMute");
            t.Cursor = IsReadOnly ? null : Cursors.Hand;
        }
    }
}
