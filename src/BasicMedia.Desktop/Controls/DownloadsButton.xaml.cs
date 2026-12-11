using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// The Downloads button of a window's bar: hidden until something is saved, then a list of the saves with their
/// progress. A save started from this window opens the list, so it's seen at once.
/// </summary>
public partial class DownloadsButton : UserControl
{
    private DateTime _closedAt;

    public DownloadsButton()
    {
        InitializeComponent();
        Root.DataContext = DownloadsVM.Instance;
        // under the button, its right edge on the button's
        Pop.CustomPopupPlacementCallback = (popup, target, _) =>
            [new CustomPopupPlacement(new Point(target.Width - popup.Width + 12, target.Height + 4), PopupPrimaryAxis.Horizontal)];
        Loaded += (_, _) => DownloadsVM.Instance.Started += OnStarted;
        Unloaded += (_, _) => DownloadsVM.Instance.Started -= OnStarted;
    }

    public bool IsOpen => Pop.IsOpen;

    /// <summary>Shows the list.</summary>
    public void Open() => Pop.IsOpen = true;

    public void Close() => Pop.IsOpen = false;

    private void OnStarted(DownloadVM item, Window? from)
    {
        if (App.Args.DevShot is not null) return; // dev windows are off screen: a list would open on the screen
        if (from is null || !ReferenceEquals(from, Window.GetWindow(this)) || !from.IsVisible) return;
        // after the button has appeared (the first save shows it)
        Dispatcher.BeginInvoke(Open, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Btn_Click(object sender, RoutedEventArgs e)
    {
        // a click on the button while the list is open closes it (the list closes on the press): not open it again
        if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 300) return;
        Pop.IsOpen = true;
    }

    private void Pop_Closed(object? sender, EventArgs e) => _closedAt = DateTime.UtcNow;

    /// <summary>For dev shots: draws the list where it opens (under the button) into a window's picture, without opening it on the screen.</summary>
    internal void DevDraw(DrawingContext dc, Visual root)
    {
        if (Pop.Child is not FrameworkElement list || !Btn.IsVisible) return;
        list.DataContext = DownloadsVM.Instance;
        list.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        list.Arrange(new Rect(list.DesiredSize));
        list.UpdateLayout();
        var size = list.DesiredSize;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(list);
        var at = Btn.TranslatePoint(new Point(0, 0), (UIElement)root);
        dc.DrawImage(bmp, new Rect(at.X + Btn.ActualWidth - list.ActualWidth, at.Y + Btn.ActualHeight + 4, size.Width, size.Height));
    }
}
