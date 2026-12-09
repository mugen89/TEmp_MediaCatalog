using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>One picture in a justified row, at its laid-out size.</summary>
public sealed class GalleryCell(GalleryImageVM image, double width, double height, Thickness margin)
{
    public GalleryImageVM Image { get; } = image;
    public double Width { get; } = width;
    public double Height { get; } = height;
    public Thickness Margin { get; } = margin;
}

public sealed class GalleryRow(IReadOnlyList<GalleryCell> cells) : IRow
{
    public IReadOnlyList<GalleryCell> Cells { get; } = cells;
    public bool SameAs(object other) =>
        other is GalleryRow r && r.Cells.Count == Cells.Count
        && r.Cells.Zip(Cells).All(p => ReferenceEquals(p.First.Image, p.Second.Image) && p.First.Width == p.Second.Width && p.First.Height == p.Second.Height
                                       && p.First.Margin == p.Second.Margin);
}

public partial class GalleryView : UserControl
{
    private const double Gap = 8;
    private readonly ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private GalleryVM? _vm;
    private PageRow? _head;
    private double _lastWidth;
    private Point? _downAt;
    private bool _dragged;

    public GalleryView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        List.ItemsSource = _rows;
        DataContextChanged += (_, _) => Attach(DataContext as GalleryVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as GalleryVM); FocusSide(); };
        Unloaded += (_, _) => Attach(null);
        List.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        PreviewKeyDown += OnKey;
        PreviewMouseWheel += (_, e) => { if (_vm is { IsPictures: true } vm && ZoomBar.Wheel(e, vm.Zoom, vm.ZoomMax) is { } z) vm.Zoom = z; };
    }

    private void Attach(GalleryVM? vm)
    {
        if (_vm is not null)
        {
            _vm.ViewChanged -= OnViewChanged;
            _vm.RevealRequested -= OnReveal;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        if (vm is null) return;
        vm.ViewChanged += OnViewChanged;
        vm.RevealRequested += OnReveal;
        vm.PropertyChanged += OnVm;
        _head = new PageRow(vm, "head");
        _rows.Clear();
        _rebuild.Run();
    }

    private void OnViewChanged(object? sender, EventArgs e) => _rebuild.Run();

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GalleryVM.IsLoaded)) _rebuild.Run();
        if (e.PropertyName is nameof(GalleryVM.IsShots)) Dispatcher.BeginInvoke(FocusSide, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Keys go to the side that is shown (pictures here, or the screenshots view).</summary>
    private void FocusSide()
    {
        if (_vm?.IsShots == true) ShotsView.Focus();
        else Focus();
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
                rows.Add(!vm.HasImages
                    ? new EmptyRow("No pictures yet", "Add images, or drop them on this page. They wait under “Not in a catalog” until you file them; every catalog's gallery shows up here too.")
                    : vm.Scope == GalleryVM.Unassigned && vm.Search.Trim().Length == 0
                        ? new EmptyRow("Everything is filed", "No pictures are waiting for a catalog.")
                        : new EmptyRow("Nothing matches", "Try another search, or show all images."));
            }
            else
            {
                foreach (var g in vm.Groups)
                {
                    if (g.Title is not null) rows.Add(new GroupRow(g.Title, g.Meta, g));
                    rows.AddRange(Justify(g.Items, avail, vm.RowHeight, Gap));
                }
            }
        }
        rows.Add(new SpacerRow(96)); // room for the selection bar
        Rows.Sync(_rows, rows);
    }

    /// <summary>
    /// Justified rows: pictures keep their shape and each full row fills the width exactly, at a height close to the
    /// target. The last row keeps the target height. Very tall or very wide pictures are cropped a little (3:1 at most).
    /// </summary>
    internal static List<GalleryRow> Justify(IReadOnlyList<GalleryImageVM> items, double avail, double target, double gap)
    {
        var rows = new List<GalleryRow>();
        var cur = new List<(GalleryImageVM V, double A)>();
        double sum = 0;
        foreach (var v in items)
        {
            var a = Math.Clamp(v.Aspect, 0.4, 3.0);
            cur.Add((v, a));
            sum += a;
            if (sum * target + gap * (cur.Count - 1) < avail) continue;
            var h = (avail - gap * (cur.Count - 1)) / sum;
            if (cur.Count > 1)
            {
                // Ending the row before this picture may give a height closer to the target.
                var prev = sum - a;
                var hPrev = (avail - gap * (cur.Count - 2)) / prev;
                if (hPrev <= target * 1.4 && Math.Abs(Math.Log(hPrev / target)) < Math.Abs(Math.Log(h / target)))
                {
                    rows.Add(Row(cur.GetRange(0, cur.Count - 1), hPrev, avail, gap, fill: true));
                    cur.RemoveRange(0, cur.Count - 1);
                    sum = a;
                    if (sum * target >= avail)
                    {
                        rows.Add(Row(cur, avail / sum, avail, gap, fill: true));
                        cur.Clear();
                        sum = 0;
                    }
                    continue;
                }
            }
            rows.Add(Row(cur, h, avail, gap, fill: true));
            cur.Clear();
            sum = 0;
        }
        if (cur.Count > 0) rows.Add(Row(cur, target, avail, gap, fill: false));
        return rows;
    }

    private static GalleryRow Row(List<(GalleryImageVM V, double A)> items, double height, double avail, double gap, bool fill)
    {
        var h = Math.Max(40, Math.Floor(height));
        var cells = new List<GalleryCell>(items.Count);
        double used = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var last = i == items.Count - 1;
            var w = Math.Max(24, Math.Floor(items[i].A * height));
            // the last picture of a full row takes up the rounding, so right edges line up
            if (last && fill) w = Math.Max(24, avail - used);
            cells.Add(new GalleryCell(items[i].V, w, h, new Thickness(0, 0, last ? 0 : gap, gap)));
            used += w + gap;
        }
        return new GalleryRow(cells);
    }

    private void OnReveal(object? sender, GalleryImageVM v)
    {
        var index = -1;
        for (var i = 0; i < _rows.Count; i++)
            if (_rows[i] is GalleryRow r && r.Cells.Any(c => ReferenceEquals(c.Image, v))) { index = i; break; }
        if (index < 0) return;
        if (FindPanel(List) is VirtualizingStackPanel panel)
        {
            try { panel.BringIndexIntoViewPublic(index); } catch (InvalidOperationException) { }
        }
        Focus();
    }

    private static VirtualizingPanel? FindPanel(DependencyObject root)
    {
        if (root is VirtualizingPanel p) return p;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindPanel(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    // ---- clicking, selecting and dragging pictures --------------------------------------------------

    private static bool InCheck(object source)
    {
        for (var d = source as DependencyObject; d is not null && d is not GalleryView; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement { Tag: "check" }) return true;
        return false;
    }

    private void Tile_Down(object sender, MouseButtonEventArgs e)
    {
        _dragged = false;
        _downAt = InCheck(e.OriginalSource) ? null : e.GetPosition(this);
        Focus();
    }

    private void Tile_Move(object sender, MouseEventArgs e)
    {
        if (_downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || _vm is not { } vm || !vm.ShowStrip) return;
        if (sender is not FrameworkElement { DataContext: GalleryImageVM v } fe) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _downAt = null;
        _dragged = true;
        // Dragging a picture that isn't selected drags just that one.
        if (!v.IsSelected)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) vm.Toggle(v);
            else vm.SelectOnly(v);
        }
        AssignPanel.StartDrag(fe, vm);
    }

    private void Tile_Up(object sender, MouseButtonEventArgs e)
    {
        if (_dragged || sender is not FrameworkElement { DataContext: GalleryImageVM v } || _vm is not { } vm) { _dragged = false; return; }
        _downAt = null;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift)) vm.SelectRange(v);
        else if (mods.HasFlag(ModifierKeys.Control) || vm.HasSelection) vm.Toggle(v);
        else vm.Open(v);
    }

    private void Check_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: GalleryImageVM v } || _vm is not { } vm) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) vm.SelectRange(v);
        else vm.Toggle(v);
    }

    private void GroupSelect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GroupRow { Group: GalleryGroup g } } && _vm is { } vm) vm.SelectMany(g.Items);
    }

    private void ViewSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm && vm.Selected.FirstOrDefault() is { } v) vm.Open(v);
    }

    private void FileInto_Click(object sender, RoutedEventArgs e) => FocusStrip();

    private void FocusStrip()
    {
        if (_vm is not { } vm) return;
        vm.ShowStrip = true;
        vm.Assign.FocusSearch();
    }

    private void Tile_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GalleryImageVM v } fe || _vm is not { } vm) return;
        e.Handled = true;
        if (!v.IsSelected) vm.SelectOnly(v);
        var sel = vm.Selected;
        var many = sel.Count > 1;
        Menus.Show(fe,
        [
            Menus.Item("View", Glyph.View, () => vm.Open(v)),
            Menus.Item("Slideshow from here", Glyph.Play, () => vm.Open(v, slideshow: true)),
            v.IsAssigned && !many ? Menus.Item($"Open “{LinkActions.Short(v.Place, 40)}”", Glyph.Forward, () => vm.OpenCatalog(v)) : null,
            Menus.Sep(),
            Menus.Item(many ? $"File {sel.Count} pictures into…" : "File into…", Glyph.Collection, FocusStrip, gesture: "Ctrl+K"),
            v.IsAssigned && !many ? Menus.Item("Use as the catalog's cover", Glyph.Photo, () => vm.UseAs(v, "cover_path", "cover")) : null,
            v.IsAssigned && !many ? Menus.Item("Use as the catalog's backdrop", Glyph.Palette, () => vm.UseAs(v, "backdrop_path", "backdrop")) : null,
            sel.Any(x => x.IsAssigned) ? Menus.Item(many ? "Take out of their catalogs" : "Take out of the catalog", Glyph.Close, () => vm.UnassignCommand.Execute(null)) : null,
            Menus.Sep(),
            Menus.Item(many ? $"Export {sel.Count} pictures…" : "Save a copy…", Glyph.Save, () => _ = PictureExport.ExportAsync(sel.Select(x => x.Src).ToList())),
            Menus.Item(many ? $"Delete {sel.Count} pictures…" : "Delete…", Glyph.Delete, () => vm.DeleteSelectedCommand.Execute(null), gesture: "Del"),
        ]);
    }

    // ---- keys -----------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm || Dialogs.OpenCount > 0 || vm.IsShots) return; // the screenshots side has its own keys
        var typing = Keyboard.FocusedElement is TextBox;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.K) { FocusStrip(); e.Handled = true; return; }
        if (typing) return;
        if (ZoomBar.KeyStep(e, vm.Zoom, vm.ZoomMax, GalleryVM.DefaultZoom) is { } z) { vm.Zoom = z; return; }
        switch (e.Key)
        {
            case Key.A when ctrl: vm.SelectAll(); break;
            case Key.Escape when vm.HasSelection: vm.ClearSelection(); break;
            case Key.Delete when vm.HasSelection: vm.DeleteSelectedCommand.Execute(null); break;
            case Key.Enter or Key.Space when vm.HasSelection: vm.Open(vm.Selected[0]); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- dropping image files from Explorer ---------------------------------------------------------

    private static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent(AssignPanel.DragFormat);

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        var ok = HasFiles(e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Page_DragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void Page_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Handled || !HasFiles(e) || _vm is not { } vm || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        _ = vm.AddFilesAsync(paths);
    }
}
