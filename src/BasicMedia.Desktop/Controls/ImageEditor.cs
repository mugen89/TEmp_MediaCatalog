using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Basic picture editing for the app's own pictures (gallery, covers, backdrops): rotate, mirror, crop (free or a fixed
/// ratio). Every step works on the full-size picture and can be undone. Saving writes a new sealed file and points
/// everything that used the old one at it (<c>CatalogRepo.ReplaceAssetWithEdit</c>).
/// </summary>
public static class ImageEditor
{
    private static readonly (string Label, double? Ratio)[] Ratios =
        [("Free", null), ("1:1", 1), ("4:3", 4 / 3.0), ("3:2", 3 / 2.0), ("16:9", 16 / 9.0), ("21:9", 21 / 9.0), ("2:3", 2 / 3.0), ("9:16", 9 / 16.0)];

    /// <summary>Edits the picture at <paramref name="rel"/>. Returns its new asset path, or null when nothing was saved.</summary>
    public static async Task<string?> EditAsync(string rel)
    {
        if (string.IsNullOrEmpty(rel) || System.IO.Path.IsPathRooted(rel) || ImageLoader.IsUrl(rel))
        {
            ShellVM.Instance.Toast("Only pictures stored in the library can be edited.", "error");
            return null;
        }
        var abs = App.Paths.AssetAbs(rel);
        if (abs is null || !File.Exists(abs)) { ShellVM.Instance.Toast("The picture file is missing.", "error"); return null; }
        BitmapSource original;
        try
        {
            var bytes = await Task.Run(() => App.Lib.Vault.ReadAllBytes(abs));
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.StreamSource = new MemoryStream(bytes);
            bi.EndInit();
            bi.Freeze();
            original = bi;
        }
        catch (Exception e)
        {
            App.Log(e);
            ShellVM.Instance.Toast($"Could not open the picture: {e.Message}", "error");
            return null;
        }

        var history = new Stack<BitmapSource>();
        var current = original;
        double? ratio = null;
        Rect? sel = null; // in displayed (canvas) coordinates
        Point? dragFrom = null;
        Rect? moveFrom = null;

        var image = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        var shade = new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(0xA6, 0, 0, 0)), IsHitTestVisible = false };
        var box = new Rectangle { StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        box.SetResourceReference(Shape.StrokeProperty, "B.Accent");
        var stage = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stage.Children.Add(image);
        stage.Children.Add(shade);
        stage.Children.Add(box);
        var host = new Grid { Height = 460, Background = Brushes.Black, ClipToBounds = true };
        host.Children.Add(stage);
        var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        info.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");

        double Scale() => Math.Min(Math.Max(1, host.ActualWidth - 8) / current.PixelWidth, Math.Max(1, host.Height - 8) / current.PixelHeight);
        void Layout()
        {
            var sc = Scale();
            stage.Width = image.Width = Math.Max(1, current.PixelWidth * sc);
            stage.Height = image.Height = Math.Max(1, current.PixelHeight * sc);
            image.Source = current;
            PaintSel();
        }
        void PaintSel()
        {
            var full = new Rect(0, 0, stage.Width, stage.Height);
            if (sel is not { } r || r.Width < 4 || r.Height < 4)
            {
                box.Visibility = Visibility.Collapsed;
                shade.Data = null;
                info.Text = $"{current.PixelWidth} × {current.PixelHeight}";
                return;
            }
            box.Visibility = Visibility.Visible;
            Canvas.SetLeft(box, r.X); Canvas.SetTop(box, r.Y);
            box.Width = r.Width; box.Height = r.Height;
            shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(r));
            var px = ToPixels(r);
            info.Text = $"{current.PixelWidth} × {current.PixelHeight} · crop to {px.Width} × {px.Height}";
        }
        Int32Rect ToPixels(Rect r)
        {
            var sc = Scale();
            int x = (int)Math.Round(r.X / sc), y = (int)Math.Round(r.Y / sc);
            int w = (int)Math.Round(r.Width / sc), h = (int)Math.Round(r.Height / sc);
            x = Math.Clamp(x, 0, current.PixelWidth - 1); y = Math.Clamp(y, 0, current.PixelHeight - 1);
            w = Math.Clamp(w, 1, current.PixelWidth - x); h = Math.Clamp(h, 1, current.PixelHeight - y);
            return new Int32Rect(x, y, w, h);
        }
        void Apply(BitmapSource next)
        {
            history.Push(current);
            next.Freeze();
            current = next;
            sel = null;
            Layout();
        }
        Rect Clamp(Rect r) => Rect.Intersect(r, new Rect(0, 0, stage.Width, stage.Height)) is { IsEmpty: false } x ? x : Rect.Empty;

        stage.MouseLeftButtonDown += (_, e) =>
        {
            var p = e.GetPosition(stage);
            stage.CaptureMouse();
            if (sel is { } r && r.Contains(p)) { moveFrom = r; dragFrom = p; return; }
            moveFrom = null;
            dragFrom = p;
            sel = new Rect(p, p);
            PaintSel();
        };
        stage.MouseMove += (_, e) =>
        {
            if (dragFrom is not { } a || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(stage);
            if (moveFrom is { } m)
            {
                var x = Math.Clamp(m.X + p.X - a.X, 0, stage.Width - m.Width);
                var y = Math.Clamp(m.Y + p.Y - a.Y, 0, stage.Height - m.Height);
                sel = new Rect(x, y, m.Width, m.Height);
            }
            else
            {
                p = new Point(Math.Clamp(p.X, 0, stage.Width), Math.Clamp(p.Y, 0, stage.Height));
                double w = Math.Abs(p.X - a.X), h = Math.Abs(p.Y - a.Y);
                if (ratio is double q) { if (w / Math.Max(h, 0.01) > q) w = h * q; else h = w / q; }
                var x = p.X < a.X ? a.X - w : a.X;
                var y = p.Y < a.Y ? a.Y - h : a.Y;
                sel = Clamp(new Rect(x, y, w, h));
            }
            PaintSel();
        };
        stage.MouseLeftButtonUp += (_, _) => { dragFrom = null; moveFrom = null; stage.ReleaseMouseCapture(); };
        host.SizeChanged += (_, _) => { sel = null; Layout(); };

        // ---- toolbar
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        Button Tool(string text, string glyph, string tip, Action click)
        {
            var b = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 6, 6) };
            Ui.SetIcon(b, glyph);
            b.Click += (_, _) => click();
            tools.Children.Add(b);
            return b;
        }
        Tool("Rotate left", "", "Turn 90° counter-clockwise", () => Apply(new TransformedBitmap(current, new RotateTransform(-90))));
        Tool("Rotate right", "", "Turn 90° clockwise", () => Apply(new TransformedBitmap(current, new RotateTransform(90))));
        Tool("Mirror", "", "Flip left to right", () => Apply(new TransformedBitmap(current, new ScaleTransform(-1, 1))));
        Tool("Flip", "", "Flip top to bottom", () => Apply(new TransformedBitmap(current, new ScaleTransform(1, -1))));
        Tool("Crop", "", "Keep the selected area (drag on the picture to select)", () =>
        {
            if (sel is not { Width: >= 4, Height: >= 4 } r) { ShellVM.Instance.Toast("Drag on the picture to choose the area to keep"); return; }
            Apply(new CroppedBitmap(current, ToPixels(r)));
        });
        Tool("Undo", "", "Undo the last step", () =>
        {
            if (history.Count == 0) return;
            current = history.Pop();
            sel = null;
            Layout();
        });

        var ratioHost = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        ratioHost.SetResourceReference(FrameworkElement.StyleProperty, "SegmentHost");
        var ratioPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var group = Guid.NewGuid().ToString("N");
        foreach (var (label, q) in Ratios)
        {
            var rb = new RadioButton { Content = label, GroupName = group, IsChecked = q is null };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            rb.Checked += (_, _) => { ratio = q; sel = null; PaintSel(); };
            ratioPanel.Children.Add(rb);
        }
        ratioHost.Child = ratioPanel;

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var cropLabel = new TextBlock { Text = "Crop ratio", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 10) };
        cropLabel.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(cropLabel);
        top.Children.Add(ratioHost);
        bottom.Children.Add(info);

        var panel = new StackPanel();
        panel.Children.Add(tools);
        panel.Children.Add(top);
        panel.Children.Add(host);
        panel.Children.Add(bottom);
        panel.Loaded += (_, _) => Layout();

        if (!await Dialogs.Show("Edit picture", panel, "Save", width: 900,
                subtitle: "Drag on the picture to select an area, then Crop. Save replaces the picture everywhere it is used.")) return null;
        if (sel is { Width: >= 4, Height: >= 4 } pending && await Dialogs.Confirm("Crop to the selection?", "An area is selected but Crop was not pressed.", "Crop", danger: false))
            Apply(new CroppedBitmap(current, ToPixels(pending)));
        if (ReferenceEquals(current, original)) return null;

        try
        {
            var png = rel.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);
            BitmapEncoder enc = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 92 };
            enc.Frames.Add(BitmapFrame.Create(current));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var bytes = ms.ToArray();
            int w = current.PixelWidth, h = current.PixelHeight;
            var newRel = await Task.Run(() => App.Lib.Catalogs.ReplaceAssetWithEdit(rel, bytes, png ? ".png" : ".jpg", w, h));
            ShellVM.Instance.Toast("Picture saved", "ok");
            return newRel;
        }
        catch (Exception e)
        {
            App.Log(e);
            ShellVM.Instance.Toast($"Could not save the picture: {e.Message}", "error");
            return null;
        }
    }
}
