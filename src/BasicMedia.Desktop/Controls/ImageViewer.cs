using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using BasicMedia.Desktop.Infrastructure;

namespace BasicMedia.Desktop.Controls;

/// <param name="Src">Asset-relative path, absolute file path or URL (as <see cref="ImageLoader"/> takes).</param>
/// <param name="Detail">A second line under the title ("Catalog · 1920 × 1080").</param>
public sealed record ViewerImage(string Src, string Title, string? Detail = null, object? Tag = null);

/// <summary>What the viewer does after an action ran on the shown image.</summary>
public enum ViewerAfter { Stay, Removed, Close }

/// <param name="Show">When given, the button only shows for the images it returns true for.</param>
public sealed record ViewerAction(string Label, string Icon, Func<ViewerImage, Task<ViewerAfter>> Run, bool Danger = false, Func<ViewerImage, bool>? Show = null);

/// <summary>
/// The full-window image viewer, drawn in the dialog layer: ←/→ (or the wheel) to page, wrapping around; Space for a
/// slideshow; Esc or a click beside the picture to close. Pictures show whole and are never enlarged past their pixels.
/// </summary>
public sealed class ImageViewer
{
    private const double SlideSeconds = 3;
    private static readonly Brush Back = Frozen(Color.FromArgb(0xF2, 0x08, 0x08, 0x0A));
    private static readonly Brush Fore = Brushes.White;
    private static readonly Brush ForeDim = Frozen(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF));

    private readonly List<ViewerImage> _images;
    private readonly IReadOnlyList<ViewerAction> _actions;
    private readonly Action<ViewerImage?>? _closed;
    private readonly Grid _frame = new() { Focusable = true, FocusVisualStyle = null };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { Foreground = ForeDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly TextBlock _counter = new() { Foreground = ForeDim, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private readonly TextBlock _title = new() { Foreground = Fore, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail = new() { Foreground = ForeDim, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _play;
    private readonly Button _prev, _next;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(SlideSeconds) };
    private CancellationTokenSource? _cts;
    private FramePlayer? _anim; // an animated GIF playing
    private int _index;
    private double _wheel;
    private bool _busy;
    private Size _decodedFor;

    private static ImageViewer? _current;
    public static bool IsOpen => _current is not null;

    /// <summary>Close the viewer if it is open (tools and page changes).</summary>
    public static void CloseCurrent() => _current?.Close();

    /// <summary>Open the viewer on <paramref name="images"/>[<paramref name="index"/>].</summary>
    /// <param name="closed">Called on close with the picture shown last.</param>
    public static void Show(IReadOnlyList<ViewerImage> images, int index, IReadOnlyList<ViewerAction>? actions = null, bool slideshow = false,
        Action<ViewerImage?>? closed = null)
    {
        if (Dialogs.Layer is null || images.Count == 0 || IsOpen) return;
        var v = new ImageViewer(images, Math.Clamp(index, 0, images.Count - 1), actions ?? [], closed);
        v.Open(slideshow);
    }

    private ImageViewer(IReadOnlyList<ViewerImage> images, int index, IReadOnlyList<ViewerAction> actions, Action<ViewerImage?>? closed)
    {
        _images = [.. images];
        _index = index;
        _actions = actions;
        _closed = closed;

        // A click on the backdrop (beside the picture) closes.
        var backdrop = new Border { Background = Back };
        backdrop.MouseLeftButtonUp += (_, _) => Close();
        _frame.Children.Add(backdrop);

        var stage = new Grid { Margin = new Thickness(76, 62, 76, 92), IsHitTestVisible = true };
        stage.Children.Add(_status);
        stage.Children.Add(_image);
        _frame.Children.Add(stage);

        _prev = Glass(Glyph.ChevronLeft, "Previous (←)", 46);
        _prev.HorizontalAlignment = HorizontalAlignment.Left;
        _prev.Margin = new Thickness(16, 0, 0, 0);
        _prev.Click += (_, _) => Step(-1);
        _next = Glass(Glyph.ChevronRight, "Next (→)", 46);
        _next.HorizontalAlignment = HorizontalAlignment.Right;
        _next.Margin = new Thickness(0, 0, 16, 0);
        _next.Click += (_, _) => Step(1);
        _frame.Children.Add(_prev);
        _frame.Children.Add(_next);

        // top bar: counter and title on the left; slideshow and close on the right
        var top = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 12, 14, 0), LastChildFill = true };
        var close = Glass(Glyph.Close, "Close (Esc)", 38);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        _play = Glass(Glyph.Play, "Slideshow (Space)", 38);
        _play.Margin = new Thickness(0, 0, 8, 0);
        _play.Click += (_, _) => ToggleSlideshow();
        DockPanel.SetDock(_play, Dock.Right);
        top.Children.Add(_play);
        DockPanel.SetDock(_counter, Dock.Left);
        top.Children.Add(_counter);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        titles.Children.Add(_title);
        titles.Children.Add(_detail);
        top.Children.Add(titles);
        _frame.Children.Add(top);

        // footer: what can be done with this picture
        var foot = new Border { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(20, 0, 20, 18), Child = _buttons };
        _frame.Children.Add(foot);

        // The layer covers the title bar too: without this its buttons would drag the window instead.
        WindowChrome.SetIsHitTestVisibleInChrome(_frame, true);

        _frame.PreviewKeyDown += OnKey;
        _frame.MouseWheel += OnWheel;
        _frame.SizeChanged += (_, e) =>
        {
            if (_image.Source is not null && (e.NewSize.Width > _decodedFor.Width * 1.3 || e.NewSize.Height > _decodedFor.Height * 1.3)) ShowCurrent();
        };
        _timer.Tick += (_, _) => Step(1, fromTimer: true);
    }

    private void Open(bool slideshow)
    {
        _current = this;
        Dialogs.Layer!.Children.Add(_frame);
        Dialogs.Layer.Visibility = Visibility.Visible;
        _frame.Loaded += (_, _) =>
        {
            Keyboard.Focus(_frame);
            ShowCurrent();
            if (slideshow && _images.Count > 1) ToggleSlideshow();
        };
    }

    private void Close()
    {
        if (_current != this) return;
        _current = null;
        _timer.Stop();
        _cts?.Cancel();
        _anim?.Stop();
        _anim = null;
        var layer = Dialogs.Layer!;
        layer.Children.Remove(_frame);
        if (layer.Children.Count == 0) layer.Visibility = Visibility.Collapsed;
        _closed?.Invoke(_images.Count > 0 ? _images[Math.Clamp(_index, 0, _images.Count - 1)] : null);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Left or Key.PageUp or Key.Up: Step(-1); break;
            case Key.Right or Key.PageDown or Key.Down: Step(1); break;
            case Key.Home: Go(0); break;
            case Key.End: Go(_images.Count - 1); break;
            case Key.Space: ToggleSlideshow(); break;
            case Key.Delete when _actions.FirstOrDefault(a => a.Danger && Visible(a)) is { } del: _ = Run(del); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        // Touchpads send many small steps: page once per notch's worth.
        _wheel += e.Delta;
        if (Math.Abs(_wheel) >= 120)
        {
            Step(_wheel < 0 ? 1 : -1);
            _wheel = 0;
        }
        e.Handled = true;
    }

    private void Step(int delta, bool fromTimer = false)
    {
        if (_images.Count == 0) return;
        if (!fromTimer && _timer.IsEnabled) { _timer.Stop(); _timer.Start(); }
        Go(((_index + delta) % _images.Count + _images.Count) % _images.Count);
    }

    private void Go(int index)
    {
        if (_images.Count == 0) return;
        _index = Math.Clamp(index, 0, _images.Count - 1);
        ShowCurrent();
    }

    private void ToggleSlideshow()
    {
        if (_timer.IsEnabled) _timer.Stop();
        else if (_images.Count > 1) _timer.Start();
        Ui.SetIcon(_play, _timer.IsEnabled ? Glyph.Pause : Glyph.Play);
        _play.ToolTip = _timer.IsEnabled ? "Stop the slideshow (Space)" : "Slideshow (Space)";
    }

    private (int W, int H) DecodeBox()
    {
        var size = _frame.ActualWidth > 0 ? new Size(_frame.ActualWidth, _frame.ActualHeight) : new Size(Dialogs.Layer!.ActualWidth, Dialogs.Layer.ActualHeight);
        _decodedFor = size;
        var dpi = VisualTreeHelper.GetDpi(_frame);
        return ((int)Math.Ceiling(Math.Max(320, size.Width) * dpi.DpiScaleX), (int)Math.Ceiling(Math.Max(240, size.Height) * dpi.DpiScaleY));
    }

    private void ShowCurrent()
    {
        if (_images.Count == 0) { Close(); return; }
        var img = _images[_index];
        _counter.Text = _images.Count > 1 ? $"{_index + 1:N0} / {_images.Count:N0}" : "";
        _title.Text = img.Title;
        _detail.Text = img.Detail ?? "";
        _detail.Visibility = string.IsNullOrEmpty(img.Detail) ? Visibility.Collapsed : Visibility.Visible;
        _prev.Visibility = _next.Visibility = _images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _play.Visibility = _images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        BuildButtons(img);

        _cts?.Cancel();
        _anim?.Stop();
        _anim = null;
        var cts = _cts = new CancellationTokenSource();
        var (w, h) = DecodeBox();
        if (ImageLoader.TryGetFit(img.Src, w, h) is { } hit)
        {
            Set(hit);
            Preload(w, h);
            _ = AnimateAsync(img, w, h, cts.Token);
            return;
        }
        _image.Source = null;
        _status.Text = ImageLoader.Placeholders ? "Image hidden" : "Loading…";
        _ = LoadAsync(img, w, h, cts.Token);
    }

    private async Task LoadAsync(ViewerImage img, int w, int h, CancellationToken ct)
    {
        var bmp = await ImageLoader.LoadFitAsync(img.Src, w, h, ct);
        if (ct.IsCancellationRequested || _current != this) return;
        if (bmp is null) { _status.Text = ImageLoader.Placeholders ? "Image hidden" : "This picture can't be shown — the file is missing or unreadable."; return; }
        Set(bmp);
        Preload(w, h);
        await AnimateAsync(img, w, h, ct);
    }

    /// <summary>An animated GIF plays here: its frames are decoded once its still shows, then replace it in turn.</summary>
    private async Task AnimateAsync(ViewerImage img, int w, int h, CancellationToken ct)
    {
        if (!ImageLoader.IsGif(img.Src)) return;
        var anim = await ImageLoader.LoadAnimationAsync(img.Src, w, h, fit: true, ct);
        if (anim is null || ct.IsCancellationRequested || _current != this) return;
        _anim?.Stop();
        _anim = FramePlayer.Play(anim, f => _image.Source = f);
    }

    private void Set(BitmapSource bmp)
    {
        // Never enlarge past the picture's own pixels (Uniform alone would stretch small pictures to the window).
        var dpi = VisualTreeHelper.GetDpi(_frame);
        _image.MaxWidth = bmp.PixelWidth / dpi.DpiScaleX;
        _image.MaxHeight = bmp.PixelHeight / dpi.DpiScaleY;
        _image.Source = bmp;
        _status.Text = "";
    }

    /// <summary>Decode the neighbours ahead so paging is instant.</summary>
    private void Preload(int w, int h)
    {
        if (_images.Count < 2) return;
        foreach (var d in new[] { 1, -1 })
        {
            var n = _images[((_index + d) % _images.Count + _images.Count) % _images.Count];
            if (ImageLoader.TryGetFit(n.Src, w, h) is null) _ = ImageLoader.LoadFitAsync(n.Src, w, h);
        }
    }

    private bool Visible(ViewerAction a) => _images.Count > 0 && (a.Show?.Invoke(_images[_index]) ?? true);

    private void BuildButtons(ViewerImage img)
    {
        _buttons.Children.Clear();
        foreach (var a in _actions)
        {
            if (a.Show is not null && !a.Show(img)) continue;
            var b = Glass(a.Icon, null, 0);
            b.Content = a.Label;
            b.Padding = new Thickness(13, 8, 15, 8);
            b.Margin = new Thickness(8, 0, 0, 0);
            if (a.Danger) b.Foreground = Frozen(Color.FromRgb(0xFF, 0x8A, 0x8A));
            b.Click += (_, _) => _ = Run(a);
            _buttons.Children.Add(b);
        }
    }

    private async Task Run(ViewerAction a)
    {
        if (_busy || _images.Count == 0) return;
        _busy = true;
        var wasPlaying = _timer.IsEnabled;
        _timer.Stop();
        try
        {
            var img = _images[_index];
            var after = await a.Run(img);
            if (_current != this) return;
            switch (after)
            {
                case ViewerAfter.Close:
                    Close();
                    return;
                case ViewerAfter.Removed:
                    _images.Remove(img);
                    if (_images.Count == 0) { Close(); return; }
                    _index = Math.Min(_index, _images.Count - 1);
                    ShowCurrent();
                    break;
                default:
                    BuildButtons(_images[_index]);
                    break;
            }
            if (wasPlaying && _images.Count > 1) _timer.Start();
        }
        catch (Exception e)
        {
            App.Log(e);
            ViewModels.ShellVM.Instance.Toast($"That did not work: {e.Message}", "error");
        }
        finally
        {
            _busy = false;
            if (_current == this) Keyboard.Focus(_frame);
        }
    }

    private static Button Glass(string icon, string? tip, double size)
    {
        var b = new Button { ToolTip = tip, Foreground = Fore, Focusable = false };
        b.SetResourceReference(FrameworkElement.StyleProperty, "BtnGlass");
        Ui.SetIcon(b, icon);
        if (size > 0)
        {
            b.Width = b.Height = size;
            b.Padding = new Thickness(0);
            Ui.SetCorner(b, new CornerRadius(size / 2));
            b.VerticalAlignment = VerticalAlignment.Center;
        }
        return b;
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
