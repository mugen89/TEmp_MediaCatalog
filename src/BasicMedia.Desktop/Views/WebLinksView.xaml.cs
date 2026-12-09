using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class WebLinksView : UserControl
{
    public WebLinksView() => InitializeComponent();

    private WebLinksVM? VM => DataContext as WebLinksVM;

    private List<WebLinkVM> Selected() => VM?.Items.Where(w => w.IsSelected).ToList() ?? [];

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var n = List.SelectedItems.Count;
        AddSelectedBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddSelectedBtn.Content = n == 1 ? "Add to catalog" : $"Add {n} to catalog";
    }

    private void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        var links = List.SelectedItems.OfType<WebLinkVM>().ToList();
        if (VM is { } vm && links.Count > 0) _ = vm.AddToCatalog(links);
    }

    private void Row_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not FrameworkElement { DataContext: WebLinkVM w }) return;
        if (e.OriginalSource is DependencyObject d && Behave.FindAncestor<ComboBox>(d) is not null) return;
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
        var sel = List.SelectedItems.OfType<WebLinkVM>().ToList();
        var many = sel.Count > 1 && sel.Contains(w);
        return
        [
            Menus.Item("Play", Glyph.Play, () => vm.Play(w)),
            many ? null : Menus.Item("Edit…", Glyph.Edit, () => _ = vm.Edit(w)),
            Menus.Item(many ? $"Add {sel.Count} links to a catalog…" : "Add to a catalog…", Glyph.Collection, () => _ = vm.AddToCatalog(many ? sel : [w])),
            Menus.Sep(),
            Menus.Item("Open in the browser", Glyph.OpenExternal, () => WebLinksVM.OpenExternal(w.Url)),
            Menus.Item("Copy link", Glyph.Copy, () =>
            {
                try { Clipboard.SetText(w.Url); ShellVM.Instance.Toast("Link copied"); } catch { ShellVM.Instance.Toast("The clipboard is busy, try again.", "error"); }
            }),
            many ? null : Menus.Item(w.Item.Bucket == "web2" ? "Move to Inbox" : "Move to Dump", Glyph.Layers, () => vm.MoveBucket(w)),
            Menus.Sep(),
            many ? null : Menus.Item("Delete…", Glyph.Delete, () => _ = vm.Delete(w)),
        ];
    }
}
