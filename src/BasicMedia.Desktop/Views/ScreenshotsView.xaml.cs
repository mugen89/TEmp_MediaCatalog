using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public sealed class ShotCell(ShotVM shot, double width, double height, Thickness margin)
{
    public ShotVM Shot { get; } = shot;
    public double Width { get; } = width;
    public double Height { get; } = height;
    public Thickness Margin { get; } = margin;
}

public sealed class ShotRow(IReadOnlyList<ShotCell> cells) : IRow
{
    public IReadOnlyList<ShotCell> Cells { get; } = cells;
    public bool SameAs(object other) =>
        other is ShotRow r && r.Cells.Count == Cells.Count
        && r.Cells.Zip(Cells).All(p => ReferenceEquals(p.First.Shot, p.Second.Shot) && p.First.Width == p.Second.Width && p.First.Margin == p.Second.Margin);
}

/// <summary>The Screenshots page: 16:9 tiles that fill each row, in a virtualized list.</summary>
public partial class ScreenshotsView : UserControl
{
    private const double Gap = 10;
    private readonly ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private ScreenshotsVM? _vm;
    private PageRow? _head;
    private double _lastWidth;
    private object? _downOn;

    public ScreenshotsView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        List.ItemsSource = _rows;
        DataContextChanged += (_, _) => Attach(DataContext as ScreenshotsVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as ScreenshotsVM); Focus(); };
        Unloaded += (_, _) => Attach(null);
        List.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        PreviewMouseWheel += (_, e) => { if (_vm is { } vm && ZoomBar.Wheel(e, vm.Zoom, vm.ZoomMax) is { } z) vm.Zoom = z; };
        PreviewKeyDown += (_, e) =>
        {
            if (_vm is not { } vm || Dialogs.OpenCount > 0 || Keyboard.FocusedElement is TextBox) return;
            if (ZoomBar.KeyStep(e, vm.Zoom, vm.ZoomMax, ScreenshotsVM.DefaultZoom) is { } z) vm.Zoom = z;
        };
    }

    private void Slideshow_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { View.Count: > 0 } vm) vm.Open(vm.View[0], slideshow: true);
    }

    private void Attach(ScreenshotsVM? vm)
    {
        if (_vm is not null)
        {
            _vm.ViewChanged -= OnViewChanged;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        if (vm is null) return;
        vm.ViewChanged += OnViewChanged;
        vm.PropertyChanged += OnVm;
        _head = new PageRow(vm, "head");
        _rows.Clear();
        _rebuild.Run();
    }

    private void OnViewChanged(object? sender, EventArgs e) => _rebuild.Run();

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScreenshotsVM.IsLoaded)) _rebuild.Run();
    }

    private void Rebuild()
    {
        var vm = _vm;
        if (vm is null || _head is null) return;
        var width = List.ActualWidth;
        if (width <= 0) return;
        _lastWidth = width;
        // the list's padding, and room for its scroll bar
        var avail = Math.Floor(width - List.Padding.Left - List.Padding.Right - 14);

        var rows = new List<object> { _head };
        if (vm.IsLoaded)
        {
            if (vm.View.Count == 0)
            {
                rows.Add(!vm.HasShots
                    ? new EmptyRow("No screenshots yet", "Play a catalog clip and press the camera button (or S) to take one: you pick the part of the frame to keep, and it is saved on the clip.")
                    : vm.CoversOnly && !vm.HasCovers && vm.Search.Trim().Length == 0
                        ? new EmptyRow("No clip covers yet", "Turn off “Covers only” to see every screenshot, then right-click one and choose “Make it the clip's cover”.")
                        : new EmptyRow("Nothing matches", "Try another search."));
            }
            else
            {
                var (cols, w) = Rows.Fit(avail, vm.TileWidth, Gap);
                var h = Math.Round(w * 9 / 16);
                foreach (var chunk in Rows.Chunk(vm.View, cols))
                    rows.Add(new ShotRow(chunk.Select((s, i) => new ShotCell(s, w, h, new Thickness(0, 0, i < cols - 1 ? Gap : 0, Gap))).ToList()));
            }
        }
        rows.Add(new SpacerRow(40));
        Rows.Sync(_rows, rows);
    }

    // A click is a press and release on the same tile (not the end of a scroll-bar drag).
    private void Tile_Down(object sender, MouseButtonEventArgs e) => _downOn = (sender as FrameworkElement)?.DataContext;

    private void Tile_Up(object sender, MouseButtonEventArgs e)
    {
        var down = _downOn;
        _downOn = null;
        if (sender is not FrameworkElement { DataContext: ShotVM s } || !ReferenceEquals(down, s) || _vm is not { } vm) return;
        _ = vm.Play(s);
    }

    private void Tile_Rated(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShotVM s }) _vm?.Rate(s, s.Rating);
    }

    private void Tile_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ShotVM s } fe || _vm is not { } vm) return;
        e.Handled = true;
        Menus.Show(fe, MenuFor(vm, s));
    }

    /// <summary>A screenshot's menu (here and in a catalog page's Screenshots strip).</summary>
    public static IEnumerable<object?> MenuFor(ScreenshotsVM vm, ShotVM s) =>
        [
            Menus.Item($"Play from {s.TimeText}", Glyph.Play, () => _ = vm.Play(s)),
            Menus.Item("Play the clip", Glyph.Video, () => _ = vm.Play(s, fromShot: false)),
            vm.Owner is null ? Menus.Item("Open the catalog", Glyph.Library, () => vm.OpenCatalog(s)) : null,
            Menus.Sep(),
            Menus.Item("View", Glyph.View, () => vm.Open(s)),
            s.IsCover
                ? Menus.Item("Reset the clip's cover", Glyph.Refresh, () => _ = vm.SetCover(s, false))
                : Menus.Item("Make it the clip's cover", Glyph.Photo, () => _ = vm.SetCover(s, true)),
            Menus.Sub("Rating", Glyph.Star, Enumerable.Range(0, 6).Select(i => (object?)Menus.Check(i == 0 ? "No rating" : new string('★', i), s.Rating == i, () => vm.Rate(s, i)))),
            Menus.Item("The clip's screenshots…", Glyph.Camera, () => _ = vm.ClipScreenshots(s)),
            Menus.Sep(),
            Menus.Item("Save a copy…", Glyph.Save, () => _ = PictureExport.SaveCopyAsync(s.Src)),
            Menus.Item("Delete…", Glyph.Delete, () => _ = vm.Delete(s)),
        ];
}
