using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>A row of file tiles (the Folders page's grid layout).</summary>
public sealed class FileTileRow(IReadOnlyList<MediaFileVM> items, double width, double thumbHeight, double gap) : IRow
{
    public IReadOnlyList<MediaFileVM> Items { get; } = items;
    public double TileWidth { get; } = width;
    public double ThumbHeight { get; } = thumbHeight;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap);
    public bool SameAs(object other) => other is FileTileRow r && r.TileWidth == TileWidth && r.Items.SequenceEqual(Items);
}

public partial class FoldersView : UserControl
{
    private const double Gap = 12;
    private Point? _downAt;
    private ListBoxItem? _downItem;
    private bool _collapseOnUp, _dragged;
    private readonly ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private FoldersVM? _vm;
    private double _lastWidth;
    // the tiles: what a press started on, and the anchor of Shift-click ranges
    private MediaFileVM? _tileDown, _anchor;
    private bool _tileOpened;

    public FoldersView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        Tiles.ItemsSource = _rows;
        Tiles.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnListScroll));
        DataContextChanged += (_, _) => Attach(DataContext as FoldersVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as FoldersVM); };
        Unloaded += (_, _) => Attach(null);
    }

    private FoldersVM? VM => DataContext as FoldersVM;

    private void Attach(FoldersVM? vm)
    {
        if (_vm is not null)
        {
            _vm.ViewChanged -= OnViewChanged;
            _vm.Files.CollectionChanged -= OnItemsChanged;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        if (vm is null) return;
        vm.ViewChanged += OnViewChanged;
        vm.Files.CollectionChanged += OnItemsChanged;
        vm.PropertyChanged += OnVm;
        _rows.Clear();
        _rebuild.Run();
        MarkSort();
    }

    private void OnViewChanged(object? sender, EventArgs e) => _rebuild.Run();
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) { if (_vm?.IsGrid == true) _rebuild.Run(); }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FoldersVM.Sort)) { MarkSort(); return; }
        if (e.PropertyName != nameof(FoldersVM.IsGrid)) return;
        // a new layout starts with nothing selected (the list and the tiles keep their selections differently)
        List.SelectedItems.Clear();
        foreach (var f in _vm!.Files) f.IsSelected = false;
        _anchor = null;
        Publish();
    }

    /// <summary>The tiles, as rows that fill the width (only while the grid layout is shown).</summary>
    private void Rebuild()
    {
        var vm = _vm;
        if (vm is null) return;
        if (!vm.IsGrid) { _rows.Clear(); return; }
        var width = Tiles.ActualWidth;
        if (width <= 0) return;
        _lastWidth = width;
        var (cols, w) = Rows.Fit(width - 14, vm.TileWidth, Gap);
        var thumbH = Math.Round((w - 12) * 9 / 16);
        var rows = new List<object>();
        foreach (var chunk in Rows.Chunk(vm.Files, cols)) rows.Add(new FileTileRow(chunk, w, thumbH, Gap));
        rows.Add(new SpacerRow(40));
        Rows.Sync(_rows, rows);
    }

    /// <summary>The column titles line up with the rows, whether the list shows its scroll bar or not.</summary>
    private void OnListScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer sv) return;
        var right = 9 + (sv.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 10 : 0);
        if (Math.Abs(Head.Margin.Right - right) > 0.1) Head.Margin = new Thickness(9, 0, right, 4);
    }

    /// <summary>The column the list is sorted by shows in the accent colour.</summary>
    private void MarkSort()
    {
        foreach (var b in new[] { HeadName, HeadLocation, HeadSize })
            if (Equals(b.Tag, _vm?.Sort)) b.SetResourceReference(ForegroundProperty, "B.Accent");
            else b.ClearValue(ForegroundProperty);
    }

    private void Head_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string sort } && VM is { } vm) vm.Sort = sort;
    }

    private void Recursive_Click(object sender, RoutedEventArgs e)
    {
        if (VM is { Selected: { } f } vm) _ = vm.SetRecursive(f, RecursiveBtn.IsChecked == true);
    }

    // ---- selection ----------------------------------------------------------------------------------

    private List<MediaFileVM> Selection() =>
        VM is { IsGrid: true } vm ? vm.Files.Where(f => f.IsSelected).ToList() : List.SelectedItems.OfType<MediaFileVM>().ToList();

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM?.IsGrid == true) return; // the tiles keep their own selection
        Publish();
    }

    /// <summary>Tell the page and the strip what is selected.</summary>
    private void Publish()
    {
        var sel = Selection();
        var n = sel.Count;
        FileIntoBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        FileIntoBtn.Content = n == 1 ? "File into…" : $"File {n:N0} into…";
        VM?.SetSelection(sel);
    }

    private void FileInto_Click(object sender, RoutedEventArgs e) => FileInto();

    /// <summary>Pick a catalog for the selection: in the strip (shown if hidden).</summary>
    private void FileInto()
    {
        if (VM is not { } vm) return;
        vm.ShowStrip = true;
        vm.Assign.FocusSearch();
    }

    /// <summary>Keys act on the files only while they have the focus (not the folder list or a box).</summary>
    private bool FilesFocused() =>
        Keyboard.FocusedElement is DependencyObject d && (ReferenceEquals(d, this) || ReferenceEquals(d, List) || List.IsAncestorOf(d) || Tiles.IsAncestorOf(d));

    private void Page_KeyDown(object sender, KeyEventArgs e)
    {
        if (Dialogs.OpenCount > 0 || VM is not { } vm) return;
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { FileInto(); e.Handled = true; }
        else if (!FilesFocused()) return;
        else if (e.Key == Key.Delete && Selection() is { Count: > 0 } sel) { _ = vm.DeleteFromDisk(sel); e.Handled = true; }
        else if (KeyMap.Match(KeyMap.Shelves, e) is { } act)
        {
            if (Selection() is { Count: > 0 } picked) _ = vm.ShelfKey(act, picked);
            else ShellVM.Instance.Toast("Select files first");
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && Selection() is { Count: > 0 } s)
        {
            vm.Play(s[0]);
            e.Handled = true;
        }
        else if (vm.IsGrid && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            foreach (var f in vm.Files) f.IsSelected = true;
            Publish();
            e.Handled = true;
        }
        else if (vm.IsGrid && e.Key == Key.Escape && Selection().Count > 0)
        {
            foreach (var f in vm.Files) f.IsSelected = false;
            Publish();
            e.Handled = true;
        }
    }

    // ---- tiles: click selects (Ctrl/Shift for more), double-click plays, drag files the selection -----------

    private static bool OnTileButton(object source) =>
        source is DependencyObject d && Behave.FindAncestor<Border>(d) is { Name: "play" };

    private void Tile_Down(object sender, MouseButtonEventArgs e)
    {
        _dragged = _tileOpened = false;
        _tileDown = null;
        if (sender is not FrameworkElement { DataContext: MediaFileVM f } || OnTileButton(e.OriginalSource)) return;
        Focus();
        if (e.ClickCount == 2)
        {
            _tileOpened = true;
            SelectOnly(f);
            VM?.Play(f);
            e.Handled = true;
            return;
        }
        _tileDown = f;
        _downAt = e.GetPosition(this);
    }

    private void Tile_Move(object sender, MouseEventArgs e)
    {
        if (_tileDown is not { } f || _downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || VM is not { ShowStrip: true } vm) return;
        if (sender is not FrameworkElement fe) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _downAt = null;
        _dragged = true;
        if (!f.IsSelected)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Toggle(f);
            else SelectOnly(f);
        }
        AssignPanel.StartDrag(fe, vm);
    }

    private void Tile_Up(object sender, MouseButtonEventArgs e)
    {
        var down = _tileDown;
        var skip = _dragged || _tileOpened;
        _tileDown = null;
        _downAt = null;
        _dragged = _tileOpened = false;
        if (skip || sender is not FrameworkElement { DataContext: MediaFileVM f } || !ReferenceEquals(down, f)) return;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift)) SelectRange(f);
        else if (mods.HasFlag(ModifierKeys.Control)) Toggle(f);
        else SelectOnly(f);
    }

    private void TilePlay_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaFileVM f }) return;
        e.Handled = true;
        _tileDown = null;
        if (!f.IsImage && ClipActions.QueueClick(new ClipVM(f.ToClip()))) return; // Ctrl: into the playing queue
        VM?.Play(f);
    }

    private void Tile_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaFileVM f } fe) return;
        e.Handled = true;
        if (!f.IsSelected) SelectOnly(f);
        Menus.Show(fe, Items(f));
    }

    private void SelectOnly(MediaFileVM f)
    {
        if (VM is not { } vm) return;
        foreach (var x in vm.Files) x.IsSelected = ReferenceEquals(x, f);
        _anchor = f;
        Publish();
    }

    private void Toggle(MediaFileVM f)
    {
        f.IsSelected = !f.IsSelected;
        _anchor = f;
        Publish();
    }

    private void SelectRange(MediaFileVM f)
    {
        if (VM is not { } vm) return;
        var a = _anchor is null ? -1 : vm.Files.IndexOf(_anchor);
        var b = vm.Files.IndexOf(f);
        if (a < 0 || b < 0) { SelectOnly(f); return; }
        var (lo, hi) = (Math.Min(a, b), Math.Max(a, b));
        for (var i = 0; i < vm.Files.Count; i++) vm.Files[i].IsSelected = i >= lo && i <= hi;
        Publish();
    }

    // ---- rows: double-click plays; drag the selection onto a catalog in the strip ------------------

    private static bool OnControl(object source) =>
        source is DependencyObject d && (Behave.FindAncestor<ButtonBase>(d) is not null || Behave.FindAncestor<ComboBox>(d) is not null);

    private void Row_Down(object sender, MouseButtonEventArgs e)
    {
        _dragged = _collapseOnUp = false;
        _downAt = null;
        if (sender is not ListBoxItem item || OnControl(e.OriginalSource) || e.ClickCount > 1) return;
        _downAt = e.GetPosition(this);
        _downItem = item;
        // Pressing on a row of a multi-selection keeps the selection, so it can be dragged; a plain click selects just it on release.
        if (item.IsSelected && Keyboard.Modifiers == ModifierKeys.None && List.SelectedItems.Count > 1)
        {
            _collapseOnUp = true;
            item.Focus();
            e.Handled = true;
        }
    }

    private void Row_Move(object sender, MouseEventArgs e)
    {
        if (_downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || VM is not { } vm || !vm.ShowStrip || _downItem is null) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _downAt = null;
        _dragged = true;
        if (!_downItem.IsSelected) { List.SelectedItems.Clear(); _downItem.IsSelected = true; }
        AssignPanel.StartDrag(_downItem, vm);
    }

    private void Row_Up(object sender, MouseButtonEventArgs e)
    {
        if (_collapseOnUp && !_dragged && sender is ListBoxItem item)
        {
            List.SelectedItems.Clear();
            item.IsSelected = true;
        }
        _collapseOnUp = _dragged = false;
        _downAt = null;
    }

    private void Row_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not FrameworkElement { DataContext: MediaFileVM f }) return;
        if (OnControl(e.OriginalSource)) return;
        VM?.Play(f);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MediaFileVM f } && !(!f.IsImage && ClipActions.QueueClick(new ClipVM(f.ToClip())))) VM?.Play(f);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MediaFileVM f } fe) return;
        if (!List.SelectedItems.Contains(f)) { List.SelectedItems.Clear(); List.SelectedItem = f; }
        Menus.Drop(fe, Items(f));
    }

    private void Row_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: MediaFileVM f } item) return;
        e.Handled = true;
        if (!item.IsSelected) { List.SelectedItems.Clear(); item.IsSelected = true; }
        Menus.Show(item, Items(f));
    }

    private IEnumerable<object?> Items(MediaFileVM f)
    {
        if (VM is not { } vm) return [];
        var sel = Selection();
        var many = sel.Count > 1 && sel.Contains(f);
        IReadOnlyList<MediaFileVM> target = many ? sel : [f];
        var n = target.Count;
        // the shelf keys that do the same: Ctrl+M crosses Video and Video 2 (Inbox files go to Video)
        string? Keys(string shelf) => shelf switch
        {
            FileShelves.Dump => KeyText.Of("shelf.dump"),
            FileShelves.Inbox when target.All(x => x.Shelf == FileShelves.Dump) => KeyText.Of("shelf.restore"),
            FileShelves.Video when target.All(x => x.Shelf is FileShelves.Inbox or FileShelves.Video2) => KeyText.Of("shelf.other"),
            FileShelves.Video2 when target.All(x => x.Shelf == FileShelves.Video) => KeyText.Of("shelf.other"),
            _ => null,
        };
        object? Move(string shelf) => target.All(x => x.Shelf == shelf) ? null
            : Menus.Item(many ? $"Move {n} to {FoldersVM.ShelfName(shelf)}" : $"Move to {FoldersVM.ShelfName(shelf)}",
                shelf == FileShelves.Dump ? Glyph.Dump : Glyph.Layers, () => _ = vm.MoveTo(target, shelf), gesture: Keys(shelf));
        return
        [
            f.IsImage ? null : Menus.Item("Play", Glyph.Play, () => vm.Play(f)),
            .. ClipActions.QueueItems(target.Where(x => !x.IsImage).Select(x => new ClipVM(x.ToClip())).ToList()),
            Menus.Item(many ? $"File {n} files into…" : "File into…", Glyph.Collection, () =>
            {
                if (vm.ShowStrip) FileInto();
                else _ = vm.AddToCatalog(target);
            }, gesture: "Ctrl+K"),
            Menus.Sep(),
            Move(FileShelves.Inbox),
            Move(FileShelves.Video),
            Move(FileShelves.Video2),
            Move(FileShelves.Dump),
            Menus.Sep(),
            Menus.Item("Show in Explorer", Glyph.Folder, () => FoldersVM.Reveal(f)),
            Menus.Item(many ? $"Copy {n} paths" : "Copy path", Glyph.Copy,
                () => LinkActions.Copy(string.Join(Environment.NewLine, target.Select(x => x.File.Path)), many ? "Paths copied" : "Path copied")),
            Menus.Sep(),
            Menus.Item(many ? $"Delete {n} files from disk…" : "Delete the file from disk…", Glyph.Delete, () => _ = vm.DeleteFromDisk(target), gesture: "Del"),
        ];
    }

    // ---- the folder list ----------------------------------------------------------------------------

    private void Folder_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: FolderVM f } item || VM is not { } vm) return;
        e.Handled = true;
        item.IsSelected = true;
        Menus.Show(item,
        [
            Menus.Item("Scan now", Glyph.Refresh, () => vm.ScanCommand.Execute(f), f.Exists && !vm.Busy),
            Menus.Check("Include sub-folders", f.Recursive, () => _ = vm.SetRecursive(f, !f.Recursive)),
            Menus.Item("Rename…", Glyph.Edit, () => _ = vm.Rename(f)),
            Menus.Item("Open in Explorer", Glyph.Folder, () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{f.Path_}\"") { UseShellExecute = true }); } catch { }
            }, f.Exists),
            Menus.Sep(),
            Menus.Item("Remove from the list…", Glyph.Delete, () => _ = vm.Remove(f)),
        ]);
    }
}
