using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public sealed class DumpLineRow(DumpEntryVM entry) : IRow
{
    public DumpEntryVM Entry { get; } = entry;
    public bool SameAs(object other) => other is DumpLineRow r && ReferenceEquals(r.Entry, Entry);
}

public sealed class DumpTileRow(IReadOnlyList<DumpEntryVM> items, double width, double thumbHeight, double gap) : IRow
{
    public IReadOnlyList<DumpEntryVM> Items { get; } = items;
    public double TileWidth { get; } = width;
    public double ThumbHeight { get; } = thumbHeight;
    public Thickness ItemMargin { get; } = new(0, 0, gap, gap);
    public bool SameAs(object other) => other is DumpTileRow r && r.TileWidth == TileWidth && r.Items.SequenceEqual(Items);
}

public sealed class DupHeadRow(DupGroup group) : IRow
{
    public DupGroup Group { get; } = group;
    public string Meta => $"{Group.Items.Count} copies";
    public bool SameAs(object other) => other is DupHeadRow r && ReferenceEquals(r.Group, Group);
}

public partial class DumpView : UserControl
{
    private const double Gap = 12;
    private readonly ObservableCollection<object> _rows = [];
    private readonly Debouncer _rebuild;
    private DumpVM? _vm;
    private PageRow? _head;
    private double _lastWidth;
    private int _cols = 1;
    private Point? _downAt;
    private bool _dragged, _opened;

    public DumpView()
    {
        InitializeComponent();
        _rebuild = new Debouncer(Rebuild);
        List.ItemsSource = _rows;
        DataContextChanged += (_, _) => Attach(DataContext as DumpVM);
        Loaded += (_, _) => { if (_vm is null) Attach(DataContext as DumpVM); Focus(); };
        Unloaded += (_, _) => Attach(null);
        List.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _lastWidth) > 0.5) _rebuild.Run(); };
        PreviewKeyDown += OnKey;
    }

    private void Attach(DumpVM? vm)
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
        if (e.PropertyName is nameof(DumpVM.IsLoaded)) _rebuild.Run();
    }

    private void Rebuild()
    {
        var vm = _vm;
        if (vm is null || _head is null) return;
        var width = List.ActualWidth;
        if (width <= 0) return;
        _lastWidth = width;
        var avail = width - List.Padding.Left - List.Padding.Right - 14;
        var (cols, w) = Rows.Fit(avail, vm.TileWidth, Gap);
        _cols = vm.IsGrid ? cols : 1;
        var thumbH = Math.Round((w - 12) * 9 / 16);

        var rows = new List<object> { _head };
        if (vm.IsLoaded)
        {
            if (vm.View.Count == 0)
            {
                rows.Add(!vm.HasAny
                    ? new EmptyRow("The Dump is empty", "Paste links above, or add files. What you put here waits until you file it into catalogs with the strip on the right.")
                    : vm.UnfiledOnly && vm.UnfiledCount == 0 && !vm.ProblemsOnly && !vm.DuplicatesOnly && vm.Search.Trim().Length == 0
                        ? new EmptyRow("All filed", "Everything on the Dump is in a catalog or playlist. Turn off “Not in a catalog” to see it all.")
                        : new EmptyRow("Nothing matches", "Try another search, or turn a filter off."));
            }
            else if (vm.DuplicatesOnly)
            {
                foreach (var g in vm.DupGroups)
                {
                    rows.Add(new DupHeadRow(g));
                    AddEntries(rows, g.Items, vm.IsGrid, cols, w, thumbH);
                }
            }
            else AddEntries(rows, vm.View, vm.IsGrid, cols, w, thumbH);
        }
        rows.Add(new SpacerRow(96)); // room for the selection bar
        Rows.Sync(_rows, rows);
    }

    private static void AddEntries(List<object> rows, IReadOnlyList<DumpEntryVM> items, bool grid, int cols, double w, double thumbH)
    {
        if (grid) foreach (var chunk in Rows.Chunk(items, cols)) rows.Add(new DumpTileRow(chunk, w, thumbH, Gap));
        else foreach (var e in items) rows.Add(new DumpLineRow(e));
    }

    private void OnReveal(object? sender, DumpEntryVM entry)
    {
        var index = -1;
        for (var i = 0; i < _rows.Count; i++)
        {
            if (_rows[i] is DumpLineRow l && ReferenceEquals(l.Entry, entry) || _rows[i] is DumpTileRow t && t.Items.Contains(entry)) { index = i; break; }
        }
        if (index < 0) return;
        if (FindPanel(List) is VirtualizingStackPanel panel)
        {
            try { panel.BringIndexIntoViewPublic(index); } catch (InvalidOperationException) { }
        }
    }

    private static VirtualizingPanel? FindPanel(DependencyObject root)
    {
        if (root is VirtualizingPanel p) return p;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindPanel(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    // ---- clicking, selecting, dragging --------------------------------------------------------------

    private static bool OnButton(object source) => source is DependencyObject d && Behave.FindAncestor<ButtonBase>(d) is not null;

    private void Entry_Down(object sender, MouseButtonEventArgs e)
    {
        _dragged = false;
        _opened = false;
        if (OnButton(e.OriginalSource)) { _downAt = null; return; }
        _downAt = e.GetPosition(this);
        Focus();
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: DumpEntryVM entry } && _vm is { } vm)
        {
            _opened = true;
            _downAt = null;
            vm.SelectOnly(entry);
            vm.Play(entry);
            e.Handled = true;
        }
    }

    private void Entry_Move(object sender, MouseEventArgs e)
    {
        if (_downAt is not { } start || e.LeftButton != MouseButtonState.Pressed || _vm is not { } vm || !vm.ShowStrip) return;
        if (sender is not FrameworkElement { DataContext: DumpEntryVM entry } fe) return;
        var d = e.GetPosition(this) - start;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _downAt = null;
        _dragged = true;
        if (!entry.IsSelected)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) vm.Toggle(entry);
            else vm.SelectOnly(entry);
        }
        AssignPanel.StartDrag(fe, vm);
    }

    private void Entry_Up(object sender, MouseButtonEventArgs e)
    {
        var skip = _dragged || _opened || OnButton(e.OriginalSource);
        _dragged = _opened = false;
        _downAt = null;
        if (skip || sender is not FrameworkElement { DataContext: DumpEntryVM entry } || _vm is not { } vm) return;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift)) vm.SelectRange(entry);
        else if (mods.HasFlag(ModifierKeys.Control)) vm.Toggle(entry);
        else vm.SelectOnly(entry);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DumpEntryVM entry } && !(entry.Playable && ClipActions.QueueClick(entry.ToClipVM()))) _vm?.Play(entry);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DumpEntryVM entry } fe || _vm is not { } vm) return;
        if (!entry.IsSelected) vm.SelectOnly(entry);
        Menus.Drop(fe, MenuItems(entry));
    }

    private void Entry_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DumpEntryVM entry } fe || _vm is not { } vm) return;
        e.Handled = true;
        if (!entry.IsSelected) vm.SelectOnly(entry);
        Menus.Show(fe, MenuItems(entry));
    }

    private IEnumerable<object?> MenuItems(DumpEntryVM entry)
    {
        if (_vm is not { } vm) return [];
        var sel = vm.Selected;
        if (!sel.Contains(entry)) sel = [entry];
        var many = sel.Count > 1;
        var links = sel.Where(x => x.IsLink).ToList();
        var files = sel.Where(x => x.IsFile).ToList();
        object? openIn = null;
        if (!many && entry.In.Count == 1)
            openIn = Menus.Item($"Open “{LinkActions.Short(entry.In[0].Name, 40)}”", Glyph.Forward, () => vm.OpenCatalog(entry.In[0]));
        else if (!many && entry.In.Count > 1)
            openIn = Menus.Sub("Open the catalog", Glyph.Forward, entry.In.Select(c => (object?)Menus.Item(c.Name, null, () => vm.OpenCatalog(c))));
        return
        [
            entry.Playable ? Menus.Item("Play", Glyph.Play, () => vm.Play(entry), gesture: "Enter") : null,
            .. ClipActions.QueueItems(sel.Where(x => x.Playable).Select(x => x.ToClipVM()).ToList()),
            openIn,
            Menus.Item(many ? $"File {DumpVM.Noun(links.Count, files.Count)} into…" : "File into…", Glyph.Collection, FocusStrip, gesture: "Ctrl+K"),
            Menus.Sep(),
            !many && entry.IsLink ? Menus.Item("Edit…", Glyph.Edit, () => _ = vm.EditAsync(entry)) : null,
            links.Count > 0 ? Menus.Item(links.Count > 1 ? $"Read {links.Count} pages again" : "Read the page again", Glyph.Refresh, () => vm.RefreshDetails(links)) : null,
            !many && entry.IsLink ? Menus.Item("Open in the browser", Glyph.OpenExternal, () => LinkActions.OpenExternal(entry.Url)) : null,
            !many && entry.IsFile ? Menus.Item("Show in folder", Glyph.Folder, () => LinkActions.Reveal(entry.File!.Path)) : null,
            !many ? Menus.Item(entry.IsLink ? "Copy link" : "Copy path", Glyph.Copy, () => LinkActions.Copy(entry.Url, entry.IsLink ? "Link copied" : "Path copied")) : null,
            Menus.Sep(),
            Menus.Item(files.Count == 0 ? "Move to the Inbox" : "Take off the Dump", Glyph.Layers, () => _ = vm.TakeOffAsync(sel), gesture: KeyText.Of("shelf.restore")),
            links.Count > 0 ? Menus.Item(links.Count > 1 ? $"Delete {links.Count} links…" : "Delete link…", Glyph.Delete, () => _ = vm.RemoveAsync(links),
                gesture: files.Count == 0 ? "Del" : null) : null,
            files.Count > 0 ? Menus.Item(files.Count > 1 ? $"Delete {files.Count} files from the library…" : "Delete from the library…", Glyph.Delete,
                () => _ = vm.RemoveAsync(files), gesture: links.Count == 0 ? "Del" : null) : null,
            files.Count > 0 ? Menus.Item(files.Count > 1 ? $"Delete {files.Count} files from disk…" : "Delete the file from disk…", Glyph.Delete,
                () => _ = vm.DeleteFilesFromDiskAsync(files)) : null,
        ];
    }

    private void FileInto_Click(object sender, RoutedEventArgs e) => FocusStrip();

    private void FocusStrip()
    {
        if (_vm is not { } vm) return;
        vm.ShowStrip = true;
        vm.Assign.FocusSearch();
    }

    private void DupSelect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DupHeadRow r } || _vm is not { } vm) return;
        vm.ClearSelection();
        vm.SelectMany(r.Group.Items);
    }

    private void DupMerge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DupHeadRow r } && _vm is { } vm) _ = vm.MergeAsync([r.Group]);
    }

    // ---- keys and pasting -----------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm || Dialogs.OpenCount > 0) return;
        var typing = Keyboard.FocusedElement is TextBox;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.K) { FocusStrip(); e.Handled = true; return; }
        if (typing) return;
        if (KeyMap.Match(KeyMap.Shelves, e) is { } act) { _ = vm.ShelfKey(act); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.V when ctrl: PasteFromClipboard(); break;
            case Key.A when ctrl: vm.SelectAll(); break;
            case Key.Escape when vm.HasSelection: vm.ClearSelection(); break;
            case Key.Delete when vm.HasSelection: vm.RemoveSelectedCommand.Execute(null); break;
            case Key.Enter when vm.HasSelection: vm.PlayAllCommand.Execute(null); break;
            case Key.Down: vm.MoveSelection(_cols); break;
            case Key.Up: vm.MoveSelection(-_cols); break;
            case Key.Right when vm.IsGrid: vm.MoveSelection(1); break;
            case Key.Left when vm.IsGrid: vm.MoveSelection(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Ctrl+V on the page: links in copied text, or copied files, go on the Dump.</summary>
    private void PasteFromClipboard()
    {
        if (_vm is not { } vm) return;
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                _ = vm.AddFilePathsAsync(Clipboard.GetFileDropList().Cast<string>().ToList());
                return;
            }
            var links = Clipboard.ContainsText() ? LinkParser.Extract(Clipboard.GetText()) : [];
            if (links.Count > 0) _ = vm.AddLinksAsync(links);
            else ShellVM.Instance.Toast("Copy some links (or files) first, then press Ctrl+V here");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShellVM.Instance.Toast("The clipboard is busy, try again.", "error");
        }
    }

    /// <summary>Pasting text with several links into the box puts them all on the Dump at once.</summary>
    private void Url_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (_vm is not { } vm || e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is not string text) return;
        var links = LinkParser.Extract(text);
        if (links.Count < 2) return; // one link: an ordinary paste, Enter adds it
        e.CancelCommand();
        _ = vm.AddLinksAsync(links);
    }

    // ---- dropping links (from a browser) or files (from Explorer) -------------------------------------

    private static (List<string> Files, List<string> Links) Dropped(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(AssignPanel.DragFormat)) return ([], []);
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            return (paths.Where(p => MediaKinds.KindOf(p) is "video" or "audio" or "image").ToList(), []);
        var text = e.Data.GetData(DataFormats.UnicodeText) as string ?? e.Data.GetData(DataFormats.Text) as string;
        return ([], text is null ? [] : LinkParser.Extract(text));
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        var ok = !e.Data.GetDataPresent(AssignPanel.DragFormat)
                 && (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text));
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Page_DragLeave(object sender, DragEventArgs e) => DropHint.Visibility = Visibility.Collapsed;

    private void Page_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Handled || _vm is not { } vm) return;
        var (files, links) = Dropped(e);
        e.Handled = true;
        if (files.Count > 0) _ = vm.AddFilePathsAsync(files);
        else if (links.Count > 0) _ = vm.AddLinksAsync(links);
        else ShellVM.Instance.Toast("Nothing to put on the Dump there (links, or video, audio and picture files)");
    }
}
