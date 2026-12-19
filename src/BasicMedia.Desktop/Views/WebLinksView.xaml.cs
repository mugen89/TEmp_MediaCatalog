using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>A row of link tiles (the Web links page's grid layout).</summary>
public sealed class WebTileRow(IReadOnlyList<WebLinkVM> items, double width, double thumbHeight, double gap) : IRow
{
    public IReadOnlyList<WebLinkVM> Items { get; } = items;
    public double TileWidth { get; } = width;
    public double ThumbHeight { get; } = thumbHeight;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap);
    public bool SameAs(object other) => other is WebTileRow r && r.TileWidth == TileWidth && r.Items.SequenceEqual(Items);
}

public partial class WebLinksView : UserControl
{
    private const double Gap = 12;
    private Point? _downAt;
    private ListBoxItem? _downItem;
    private bool _collapseOnUp, _dragged;
    private readonly ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private WebLinksVM? _vm;
    private double _lastWidth;
    // the tiles: what a press started on, and the anchor of Shift-click ranges
    private WebLinkVM? _tileDown, _anchor;
    private bool _tileOpened;

    public WebLinksView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(UrlBox, OnUrlPaste);
        _rebuild = new Debouncer(Rebuild);
        Tiles.ItemsSource = _rows;
        Tiles.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        DataContextChanged += (_, _) => Attach(DataContext as WebLinksVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as WebLinksVM); };
        Unloaded += (_, _) => Attach(null);
    }

    private void Attach(WebLinksVM? vm)
    {
        if (_vm is not null)
        {
            _vm.ViewChanged -= OnViewChanged;
            _vm.Items.CollectionChanged -= OnItemsChanged;
            _vm.PropertyChanged -= OnVm;
        }
        _vm = vm;
        if (vm is null) return;
        vm.ViewChanged += OnViewChanged;
        vm.Items.CollectionChanged += OnItemsChanged;
        vm.PropertyChanged += OnVm;
        _rows.Clear();
        _rebuild.Run();
    }

    private void OnViewChanged(object? sender, EventArgs e) => _rebuild.Run();
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) { if (_vm?.IsGrid == true) _rebuild.Run(); }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WebLinksVM.IsGrid)) return;
        // a new layout starts with nothing selected (the list and the tiles keep their selections differently)
        List.SelectedItems.Clear();
        foreach (var w in _vm!.Items) w.IsSelected = false;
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
        foreach (var chunk in Rows.Chunk(vm.Items, cols)) rows.Add(new WebTileRow(chunk, w, thumbH, Gap));
        rows.Add(new SpacerRow(40));
        Rows.Sync(_rows, rows);
    }

    /// <summary>Pasting text with several links into the box adds them all at once.</summary>
    private void OnUrlPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (VM is not { } vm || e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is not string text) return;
        var links = BasicMedia.Core.Web.LinkParser.Extract(text);
        if (links.Count < 2) return; // one link: an ordinary paste, Enter adds it
        e.CancelCommand();
        _ = vm.AddLinks(links);
    }

    private WebLinksVM? VM => DataContext as WebLinksVM;

    private List<WebLinkVM> Selection() =>
        VM is { IsGrid: true } vm ? vm.Items.Where(w => w.IsSelected).ToList() : List.SelectedItems.OfType<WebLinkVM>().ToList();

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
        AddSelectedBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddSelectedBtn.Content = n == 1 ? "File into…" : $"File {n:N0} into…";
        VM?.SetSelection(sel);
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e) => FileInto();

    /// <summary>Pick a catalog for the selection: in the strip (shown if hidden).</summary>
    private void FileInto()
    {
        if (VM is not { } vm) return;
        vm.ShowStrip = true;
        vm.Assign.FocusSearch();
    }

    private void Page_KeyDown(object sender, KeyEventArgs e)
    {
        if (Dialogs.OpenCount > 0 || VM is not { } vm) return;
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { FileInto(); e.Handled = true; }
        else if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBox && Selection() is { Count: > 0 } sel) { _ = vm.Delete(sel); e.Handled = true; }
        else if (Keyboard.FocusedElement is not TextBox && KeyMap.Match(KeyMap.Shelves, e) is { } act)
        {
            if (Selection() is { Count: > 0 } picked) _ = vm.ShelfKey(act, picked);
            else ShellVM.Instance.Toast("Select links first");
            e.Handled = true;
        }
        else if (vm.IsGrid && Keyboard.FocusedElement is not TextBox)
        {
            if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
            {
                foreach (var w in vm.Items) w.IsSelected = true;
                Publish();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Selection().Count > 0)
            {
                foreach (var w in vm.Items) w.IsSelected = false;
                Publish();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Selection() is { Count: > 0 } s)
            {
                vm.Play(s[0]);
                e.Handled = true;
            }
        }
    }

    // ---- tiles: click selects (Ctrl/Shift for more), double-click plays, drag files the selection -----------

    private static bool OnTileButton(object source) =>
        source is DependencyObject d && Behave.FindAncestor<Border>(d) is { Name: "play" };

    private void Tile_Down(object sender, MouseButtonEventArgs e)
    {
        _dragged = _tileOpened = false;
        _tileDown = null;
        if (sender is not FrameworkElement { DataContext: WebLinkVM w } || OnTileButton(e.OriginalSource)) return;
        Focus();
        if (e.ClickCount == 2)
        {
            _tileOpened = true;
            SelectOnly(w);
            VM?.Play(w);
            e.Handled = true;
            return;
        }
        _tileDown = w;
        _downAt = e.GetPosition(this);
    }

    private void Tile_Move(object sender, MouseEventArgs e)
    {
        if (_tileDown is not { } w || _downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || VM is not { ShowStrip: true } vm) return;
        if (sender is not FrameworkElement fe) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _downAt = null;
        _dragged = true;
        if (!w.IsSelected)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Toggle(w);
            else SelectOnly(w);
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
        if (skip || sender is not FrameworkElement { DataContext: WebLinkVM w } || !ReferenceEquals(down, w)) return;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift)) SelectRange(w);
        else if (mods.HasFlag(ModifierKeys.Control)) Toggle(w);
        else SelectOnly(w);
    }

    private void TilePlay_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WebLinkVM w }) return;
        e.Handled = true;
        _tileDown = null;
        if (ClipActions.QueueClick(new ClipVM(w.ToClip()))) return; // Ctrl: into the playing queue
        VM?.Play(w);
    }

    private void Tile_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WebLinkVM w } fe) return;
        e.Handled = true;
        if (!w.IsSelected) SelectOnly(w);
        Menus.Show(fe, Items(w));
    }

    private void SelectOnly(WebLinkVM w)
    {
        if (VM is not { } vm) return;
        foreach (var x in vm.Items) x.IsSelected = ReferenceEquals(x, w);
        _anchor = w;
        Publish();
    }

    private void Toggle(WebLinkVM w)
    {
        w.IsSelected = !w.IsSelected;
        _anchor = w;
        Publish();
    }

    private void SelectRange(WebLinkVM w)
    {
        if (VM is not { } vm) return;
        var a = _anchor is null ? -1 : vm.Items.IndexOf(_anchor);
        var b = vm.Items.IndexOf(w);
        if (a < 0 || b < 0) { SelectOnly(w); return; }
        var (lo, hi) = (Math.Min(a, b), Math.Max(a, b));
        for (var i = 0; i < vm.Items.Count; i++) vm.Items[i].IsSelected = i >= lo && i <= hi;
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
        if (e.ChangedButton != MouseButton.Left || sender is not FrameworkElement { DataContext: WebLinkVM w }) return;
        if (OnControl(e.OriginalSource)) return;
        VM?.Play(w);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WebLinkVM w } && !ClipActions.QueueClick(new ClipVM(w.ToClip()))) VM?.Play(w);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WebLinkVM w } fe) Menus.Drop(fe, Items(w));
    }

    private void Row_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: WebLinkVM w } item) return;
        e.Handled = true;
        if (!item.IsSelected) { List.SelectedItems.Clear(); item.IsSelected = true; }
        Menus.Show(item, Items(w));
    }

    private IEnumerable<object?> Items(WebLinkVM w)
    {
        if (VM is not { } vm) return [];
        var sel = Selection();
        var many = sel.Count > 1 && sel.Contains(w);
        IReadOnlyList<WebLinkVM> target = many ? sel : [w];
        var shelves = target.Select(x => x.Item.Bucket).Distinct().ToList();
        object? Move(string bucket, string label, string? keys = null) =>
            shelves.All(b => b == bucket) ? null : Menus.Item(label, bucket == Shelves.Dump ? Glyph.Dump : Glyph.Layers, () => _ = vm.MoveTo(target, bucket), gesture: keys);
        return
        [
            Menus.Item("Play", Glyph.Play, () => vm.Play(w)),
            .. ClipActions.QueueItems(target.Select(x => new ClipVM(x.ToClip())).ToList()),
            many ? null : Menus.Item("Edit…", Glyph.Edit, () => _ = vm.Edit(w)),
            Menus.Item(many ? $"File {sel.Count} links into…" : "File into…", Glyph.Collection, () =>
            {
                if (vm.ShowStrip) FileInto();
                else _ = vm.AddToCatalog(target);
            }, gesture: "Ctrl+K"),
            Menus.Sep(),
            Menus.Item("Open in the browser", Glyph.OpenExternal, () => LinkActions.OpenExternal(w.Url)),
            many ? null : Menus.Item("Copy link", Glyph.Copy, () => LinkActions.Copy(w.Url, "Link copied")),
            Menus.Item(many ? $"Read {sel.Count} pages again" : "Read the page again", Glyph.Refresh, () => vm.RefreshDetails(target)),
            Menus.Sep(),
            Move(Shelves.Dump, many ? $"Move {sel.Count} to the Dump" : "Move to the Dump", KeyText.Of("shelf.dump")),
            Move(Shelves.Inbox, many ? $"Move {sel.Count} to the Inbox" : "Move to the Inbox",
                shelves.All(b => b == Shelves.Dump) ? KeyText.Of("shelf.restore") : shelves.All(b => b == Shelves.Web2) ? KeyText.Of("shelf.other") : null),
            vm.ShowWeb2 ? Move(Shelves.Web2, many ? $"Move {sel.Count} to Web 2" : "Move to Web 2",
                shelves.All(b => b != Shelves.Dump && b != Shelves.Web2) ? KeyText.Of("shelf.other") : null) : null,
            Menus.Sep(),
            Menus.Item(many ? $"Delete {sel.Count} links…" : "Delete…", Glyph.Delete, () => _ = vm.Delete(target), gesture: "Del"),
        ];
    }
}
