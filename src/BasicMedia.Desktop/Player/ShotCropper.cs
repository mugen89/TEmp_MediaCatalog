using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using BasicMedia.Desktop.Controls;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// The step after a screenshot (the container's RegionSelect): drag a box over the frame to keep part of it, or keep the
/// whole frame. A ratio locks the box; dragging inside the box moves it. Enter saves, Esc cancels. The player hides its
/// web view meanwhile (nothing WPF draws can sit on top of it).
/// </summary>
public sealed class ShotCropper : Grid
{
    private static readonly (string Label, double? Ratio)[] Ratios =
        [("Free", null), ("1:1", 1), ("3:2", 3 / 2.0), ("2:3", 2 / 3.0), ("4:3", 4 / 3.0), ("16:9", 16 / 9.0), ("9:16", 9 / 16.0)];
    private const double MinBox = 6;

    private readonly Grid _host = new() { Background = Brushes.Black, ClipToBounds = true };
    private readonly Canvas _stage = new() { Background = Brushes.Transparent, Cursor = Cursors.Cross, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(0xA6, 0, 0, 0)), IsHitTestVisible = false };
    private readonly Rectangle _box = new() { StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _size = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly List<RadioButton> _ratioButtons = [];

    private BitmapSource? _bmp;
    private double _scale = 1;
    private Rect? _sel;
    private double? _ratio;
    private Point? _dragFrom;
    private Rect? _moveFrom;
    private TaskCompletionSource<Int32Rect?>? _tcs;

    public bool IsOpen => _tcs is not null;

    public ShotCropper()
    {
        Visibility = Visibility.Collapsed;
        Focusable = true;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetResourceReference(BackgroundProperty, "B.Surface");

        // Header: what to do, the ratios, and the three ways out.
        var head = new DockPanel { Margin = new Thickness(14, 8, 10, 8), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        var ratioHost = new Border { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        ratioHost.SetResourceReference(StyleProperty, "SegmentHost");
        var ratioPanel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, ratio) in Ratios)
        {
            var rb = new RadioButton { Content = label, Padding = new Thickness(8, 4, 8, 4), GroupName = "shot-ratio", IsChecked = ratio is null, Tag = ratio };
            rb.SetResourceReference(StyleProperty, "Segment");
            rb.Checked += (_, _) => SetRatio(ratio);
            _ratioButtons.Add(rb);
            ratioPanel.Children.Add(rb);
        }
        ratioHost.Child = ratioPanel;
        actions.Children.Add(ratioHost);
        actions.Children.Add(Button("Center", null, "BtnGhost", () => Center(_ratio), "A centered box (of the chosen ratio) as big as fits"));
        actions.Children.Add(Button("Whole frame", Glyph.Fullscreen, "Btn", () => Finish(Whole()), "Keep the whole frame"));
        actions.Children.Add(Button("Save selection", Glyph.Check, "BtnPrimary", () => Save(), "Keep the area in the box (Enter)"));
        actions.Children.Add(Button(null, Glyph.Close, "BtnGhost", () => Finish(null), "Cancel (Esc)"));
        head.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new TextBlock { Text = Glyph.Camera, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "B.Accent");
        var text = new TextBlock { Text = "Drag to select the area to keep", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        title.Children.Add(icon);
        title.Children.Add(text);
        head.Children.Add(title);
        Children.Add(head);

        // The frame, centered and scaled down to fit (never up).
        _box.SetResourceReference(Shape.StrokeProperty, "B.Accent");
        _stage.Children.Add(_image);
        _stage.Children.Add(_shade);
        _stage.Children.Add(_box);
        _host.Children.Add(_stage);
        SetRow(_host, 1);
        Children.Add(_host);
        _host.SizeChanged += (_, _) => Fit();
        _stage.MouseLeftButtonDown += OnDown;
        _stage.MouseMove += OnMove;
        _stage.MouseLeftButtonUp += OnUp;
        _stage.LostMouseCapture += (_, _) => { _dragFrom = null; _moveFrom = null; };

        var foot = new DockPanel { Margin = new Thickness(14, 6, 14, 7) };
        DockPanel.SetDock(_size, Dock.Right);
        _size.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        foot.Children.Add(_size);
        var hint = new TextBlock { Text = "Enter saves the box (the whole frame when there is none) · Esc cancels · drag inside the box to move it", TextTrimming = TextTrimming.CharacterEllipsis };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        foot.Children.Add(hint);
        SetRow(foot, 2);
        Children.Add(foot);
    }

    private static Button Button(string? label, string? icon, string style, Action click, string tip)
    {
        var b = new Button { Content = label, ToolTip = tip, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(StyleProperty, label is null ? "BtnIcon" : style);
        if (icon is not null) Ui.SetIcon(b, icon);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Show <paramref name="frame"/>; the result is the area to keep in its pixels, or null when cancelled.</summary>
    public Task<Int32Rect?> RunAsync(BitmapSource frame)
    {
        _tcs?.TrySetResult(null);
        _bmp = frame;
        _image.Source = frame;
        _sel = null;
        _box.Visibility = Visibility.Collapsed;
        _shade.Data = null;
        _tcs = new TaskCompletionSource<Int32Rect?>();
        Visibility = Visibility.Visible;
        Fit();
        Dispatcher.BeginInvoke(() => Focus());
        return _tcs.Task;
    }

    /// <summary>Enter and Esc while open (the player routes its keys here first).</summary>
    public bool HandleKey(Key key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case Key.Enter: Save(); return true;
            case Key.Escape: Finish(null); return true;
            default: return false;
        }
    }

    public void Cancel() => Finish(null);

    private void Save() => Finish(_sel is { } s && s.Width >= MinBox && s.Height >= MinBox ? ToPixels(s) : Whole());

    private Int32Rect Whole() => new(0, 0, _bmp?.PixelWidth ?? 0, _bmp?.PixelHeight ?? 0);

    private Int32Rect ToPixels(Rect s)
    {
        int w = _bmp!.PixelWidth, h = _bmp.PixelHeight;
        var x = (int)Math.Round(s.X / _scale);
        var y = (int)Math.Round(s.Y / _scale);
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        var rw = Math.Clamp((int)Math.Round(s.Width / _scale), 1, w - x);
        var rh = Math.Clamp((int)Math.Round(s.Height / _scale), 1, h - y);
        return new Int32Rect(x, y, rw, rh);
    }

    private void Finish(Int32Rect? result)
    {
        if (_tcs is not { } tcs) return;
        _tcs = null;
        Visibility = Visibility.Collapsed;
        _image.Source = null;
        _bmp = null;
        if (IsMouseCaptured || _stage.IsMouseCaptured) _stage.ReleaseMouseCapture();
        tcs.TrySetResult(result);
    }

    // ---- layout --------------------------------------------------------------------------------------

    private void Fit()
    {
        if (_bmp is null || _host.ActualWidth <= 0 || _host.ActualHeight <= 0) return;
        double availW = Math.Max(40, _host.ActualWidth - 32), availH = Math.Max(40, _host.ActualHeight - 24);
        var scale = Math.Min(1, Math.Min(availW / _bmp.PixelWidth, availH / _bmp.PixelHeight));
        if (_sel is { } s && _scale > 0) _sel = new Rect(s.X * scale / _scale, s.Y * scale / _scale, s.Width * scale / _scale, s.Height * scale / _scale);
        _scale = scale;
        _stage.Width = _image.Width = _bmp.PixelWidth * scale;
        _stage.Height = _image.Height = _bmp.PixelHeight * scale;
        Draw();
    }

    private void Draw()
    {
        if (_bmp is null) return;
        var full = new Rect(0, 0, _stage.Width, _stage.Height);
        if (_sel is not { } s || s.Width < 1 || s.Height < 1)
        {
            _shade.Data = null;
            _box.Visibility = Visibility.Collapsed;
            _size.Text = $"{_bmp.PixelWidth} × {_bmp.PixelHeight} · the whole frame";
            return;
        }
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(s));
        Canvas.SetLeft(_box, s.X);
        Canvas.SetTop(_box, s.Y);
        _box.Width = s.Width;
        _box.Height = s.Height;
        _box.Visibility = Visibility.Visible;
        var px = ToPixels(s);
        _size.Text = s.Width >= MinBox && s.Height >= MinBox ? $"{px.Width} × {px.Height} of {_bmp.PixelWidth} × {_bmp.PixelHeight}" : $"{_bmp.PixelWidth} × {_bmp.PixelHeight} · the whole frame";
    }

    private void SetRatio(double? ratio)
    {
        _ratio = ratio;
        if (ratio is not null) Center(ratio);
    }

    /// <summary>The biggest box of <paramref name="ratio"/> (the frame's own when null) in the middle.</summary>
    private void Center(double? ratio)
    {
        if (_bmp is null) return;
        double W = _stage.Width, H = _stage.Height;
        var r = ratio ?? W / H;
        double w = W, h = w / r;
        if (h > H) { h = H; w = h * r; }
        _sel = new Rect((W - w) / 2, (H - h) / 2, w, h);
        Draw();
    }

    // ---- mouse ---------------------------------------------------------------------------------------

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _stage.Width), Math.Clamp(p.Y, 0, _stage.Height));

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = Clamp(e.GetPosition(_stage));
        _dragFrom = p;
        _moveFrom = _sel is { } s && s.Width >= MinBox && s.Height >= MinBox && s.Contains(p) ? s : null;
        if (_moveFrom is null) { _sel = new Rect(p, p); Draw(); }
        _stage.CaptureMouse();
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var p = Clamp(e.GetPosition(_stage));
        if (_dragFrom is not { } from)
        {
            _stage.Cursor = _sel is { } cur && cur.Width >= MinBox && cur.Contains(p) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }
        if (_moveFrom is { } m)
        {
            var x = Math.Clamp(m.X + p.X - from.X, 0, _stage.Width - m.Width);
            var y = Math.Clamp(m.Y + p.Y - from.Y, 0, _stage.Height - m.Height);
            _sel = new Rect(x, y, m.Width, m.Height);
        }
        else
        {
            double w = Math.Abs(p.X - from.X), h = Math.Abs(p.Y - from.Y);
            if (_ratio is { } r && w > 0 && h > 0)
            {
                // Lock to the ratio by the axis the pointer pushed further, then keep it inside the frame.
                if (w / h > r) w = h * r; else h = w / r;
                var maxW = p.X < from.X ? from.X : _stage.Width - from.X;
                var maxH = p.Y < from.Y ? from.Y : _stage.Height - from.Y;
                if (w > maxW) { w = maxW; h = w / r; }
                if (h > maxH) { h = maxH; w = h * r; }
            }
            _sel = new Rect(p.X < from.X ? from.X - w : from.X, p.Y < from.Y ? from.Y - h : from.Y, w, h);
        }
        Draw();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragFrom is null) return;
        _dragFrom = null;
        _moveFrom = null;
        _stage.ReleaseMouseCapture();
        if (_sel is { } s && (s.Width < MinBox || s.Height < MinBox)) { _sel = null; Draw(); } // a click: no box
        e.Handled = true;
    }

    // ---- dev screenshots -------------------------------------------------------------------------------

    /// <summary>Select a box given as fractions of the frame (dev screenshots).</summary>
    internal void DevSelect(double x, double y, double w, double h)
    {
        _sel = new Rect(x * _stage.Width, y * _stage.Height, w * _stage.Width, h * _stage.Height);
        Draw();
    }

    internal void DevSave() => Save();
}
