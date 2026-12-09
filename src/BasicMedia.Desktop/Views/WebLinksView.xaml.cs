using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class WebLinksView : UserControl
{
    private Point? _downAt;
    private ListBoxItem? _downItem;
    private bool _collapseOnUp, _dragged;

    public WebLinksView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(UrlBox, OnUrlPaste);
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

    private List<WebLinkVM> Selection() => List.SelectedItems.OfType<WebLinkVM>().ToList();

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var n = List.SelectedItems.Count;
        AddSelectedBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddSelectedBtn.Content = n == 1 ? "File into…" : $"File {n:N0} into…";
        VM?.SetSelection(Selection());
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
        if (sender is FrameworkElement { DataContext: WebLinkVM w }) VM?.Play(w);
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
        object? Move(string bucket, string label) =>
            shelves.All(b => b == bucket) ? null : Menus.Item(label, Glyph.Layers, () => _ = vm.MoveTo(target, bucket));
        return
        [
            Menus.Item("Play", Glyph.Play, () => vm.Play(w)),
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
            Move(Shelves.Dump, many ? $"Move {sel.Count} to the Dump" : "Move to the Dump"),
            Move(Shelves.Inbox, many ? $"Move {sel.Count} to the Inbox" : "Move to the Inbox"),
            vm.ShowWeb2 ? Move(Shelves.Web2, many ? $"Move {sel.Count} to Web 2" : "Move to Web 2") : null,
            Menus.Sep(),
            Menus.Item(many ? $"Delete {sel.Count} links…" : "Delete…", Glyph.Delete, () => _ = vm.Delete(target), gesture: "Del"),
        ];
    }
}
