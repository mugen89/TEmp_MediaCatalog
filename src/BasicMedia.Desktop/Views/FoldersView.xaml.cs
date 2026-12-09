using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class FoldersView : UserControl
{
    public FoldersView() => InitializeComponent();

    private FoldersVM? VM => DataContext as FoldersVM;

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var n = List.SelectedItems.Count;
        AddBtn.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddBtn.Content = n == 1 ? "Add to catalog" : $"Add {n} to catalog";
    }

    private List<MediaFileVM> Selection() => List.SelectedItems.OfType<MediaFileVM>().ToList();

    private void AddSelected_Click(object sender, RoutedEventArgs e)
    {
        if (VM is { } vm) _ = vm.AddToCatalog(Selection());
    }

    private void File_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is FrameworkElement { DataContext: MediaFileVM f }) VM?.Play(f);
    }

    private void File_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: MediaFileVM f } item || VM is not { } vm) return;
        e.Handled = true;
        if (!item.IsSelected) { List.SelectedItems.Clear(); item.IsSelected = true; }
        var sel = Selection();
        Menus.Show(item,
        [
            f.File.Kind == "image" ? null : Menus.Item("Play", Glyph.Play, () => vm.Play(f)),
            Menus.Item(sel.Count > 1 ? $"Add {sel.Count} files to a catalog…" : "Add to a catalog…", Glyph.Collection, () => _ = vm.AddToCatalog(sel)),
            Menus.Item(sel.Count > 1 ? $"Put {sel.Count} files on the Dump" : "Put on the Dump", Glyph.Dump, () => _ = vm.SendToDump(sel)),
            Menus.Sep(),
            Menus.Item("Show in Explorer", Glyph.Folder, () => FoldersVM.Reveal(f)),
            Menus.Item("Copy path", Glyph.Copy, () =>
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, sel.Select(s => s.File.Path))); ShellVM.Instance.Toast("Copied"); }
                catch { ShellVM.Instance.Toast("The clipboard is busy, try again.", "error"); }
            }),
            Menus.Sep(),
            Menus.Item(sel.Count > 1 ? $"Delete {sel.Count} files from disk…" : "Delete the file from disk…", Glyph.Delete, () => _ = vm.DeleteFromDisk(sel)),
        ]);
    }

    private void Folder_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: FolderVM f } item || VM is not { } vm) return;
        e.Handled = true;
        item.IsSelected = true;
        Menus.Show(item,
        [
            Menus.Item("Scan now", Glyph.Refresh, () => vm.ScanCommand.Execute(f), f.Exists && !vm.Busy),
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
