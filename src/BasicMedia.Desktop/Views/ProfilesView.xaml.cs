using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class ProfilesView : UserControl
{
    public ProfilesView() => InitializeComponent();

    private ProfilesVM? VM => DataContext as ProfilesVM;

    private void Card_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileCardVM card }) VM?.OpenCommand.Execute(card);
    }

    private void New_Click(object sender, MouseButtonEventArgs e) => VM?.NewCommand.Execute(null);

    private void CardMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileCardVM card } fe) Show(fe, card, drop: true);
    }

    private void Card_Menu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ProfileCardVM card } fe) return;
        e.Handled = true;
        Show(fe, card, drop: false);
    }

    private void Show(FrameworkElement fe, ProfileCardVM card, bool drop)
    {
        if (VM is not { } vm) return;
        object?[] items =
        [
            Menus.Item("Open", Glyph.Forward, () => vm.OpenCommand.Execute(card)),
            Menus.Item("Edit…", Glyph.Edit, () => _ = vm.Edit(card)),
            Menus.Sep(),
            Menus.Item("Delete…", Glyph.Delete, () => _ = vm.Delete(card)),
        ];
        if (drop) Menus.Drop(fe, items); else Menus.Show(fe, items);
    }
}
