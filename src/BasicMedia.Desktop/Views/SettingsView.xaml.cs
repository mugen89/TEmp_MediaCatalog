using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void Swatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ThemeSwatchVM s } && DataContext is SettingsVM vm) vm.ApplyThemeCommand.Execute(s);
    }
}
