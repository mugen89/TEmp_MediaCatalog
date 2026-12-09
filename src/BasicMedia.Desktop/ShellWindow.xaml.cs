using System.Windows;
using System.Windows.Input;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop;

public partial class ShellWindow : Window
{
    public ShellVM VM { get; } = new();

    public ShellWindow()
    {
        InitializeComponent();
        DataContext = VM;
        Dialogs.Layer = DialogLayer;
        StateChanged += (_, _) => SyncState();
        PreviewKeyDown += OnKey;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && Dialogs.OpenCount == 0) VM.BackCommand.Execute(null); };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Dialogs.OpenCount > 0) return;
        if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt || e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            VM.BackCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>A maximized chrome-less window overhangs the screen by the resize border; pad it back in.</summary>
    private void SyncState()
    {
        if (WindowState == WindowState.Maximized)
        {
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1);
            MaxBtn.Content = Glyph.Restore;
        }
        else
        {
            Root.BorderThickness = new Thickness(1);
            MaxBtn.Content = Glyph.Maximize;
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
