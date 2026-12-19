using System.ComponentModel;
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
        VM.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellVM.Page)) ShowPage(VM.Page); };
        StateChanged += (_, _) => SyncState();
        PreviewKeyDown += OnKey;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && Dialogs.OpenCount == 0) VM.BackCommand.Execute(null); };
    }

    private bool _quitOk;

    /// <summary>
    /// A page in a view of its own. Bound straight to the page, the host would keep the view when the next page is of
    /// the same type (a catalog after a catalog, Playlists after Catalogs) and hand it over with its scroll position,
    /// folded sections and the like.
    /// </summary>
    private void ShowPage(ViewModels.PageVM? page) =>
        PageHost.Content = page is null ? null : new System.Windows.Controls.ContentControl { Content = page, Focusable = false };

    /// <summary>The Downloads button of the title bar (dev shots draw its list).</summary>
    internal DownloadsButton Downloads => DlBtn;

    /// <summary>Videos still being saved: quitting stops them, so it asks first.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        var running = DownloadsVM.Instance.Running;
        if (!_quitOk && running > 0 && App.Args.DevShot is null)
        {
            e.Cancel = true;
            _ = AskQuit(running);
            return;
        }
        App.Quitting = true;
        base.OnClosing(e);
    }

    private async Task AskQuit(int running)
    {
        if (Dialogs.OpenCount > 0) return;
        var ok = await Dialogs.Confirm(running == 1 ? "A video is still being saved" : $"{running} videos are still being saved",
            "Quitting stops them, and what they saved so far is thrown away. Downloads (in the title bar) shows how far they are.",
            ok: "Quit anyway", danger: true);
        if (!ok) return;
        await DownloadsVM.Instance.StopAllAsync(TimeSpan.FromSeconds(3));
        _quitOk = true;
        Close();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Dialogs.OpenCount > 0 || ImageViewer.IsOpen) return;
        // A key without Ctrl/Alt typed into an editable box is text, not a shortcut (F-keys still work).
        var typing = Keyboard.FocusedElement is System.Windows.Controls.TextBox { IsReadOnly: false }
                     && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && e.Key is not (>= Key.F1 and <= Key.F24);
        if (typing) return;
        if (KeyMap.Match(KeyMap.Global, e) is { } g)
        {
            e.Handled = true;
            switch (g)
            {
                case "help": _ = KeySheet.ShowAsync(); break;
                case "back": VM.BackCommand.Execute(null); break;
                case var n when n.StartsWith("nav."): VM.NavToCommand.Execute(n[4..]); break;
                default: e.Handled = false; break;
            }
            return;
        }
        if (VM.Page is CatalogVM cat && KeyMap.Match(KeyMap.Catalog, e) is { } c)
        {
            e.Handled = true;
            switch (c)
            {
                case "cat.play": cat.PrimaryPlayCommand.Execute(null); break;
                case "cat.shuffle" when cat.IsComic: break;
                case "cat.together" when cat.IsComic: break;
                case "cat.shuffle": cat.ShuffleCommand.Execute(null); break;
                case "cat.together": cat.PlayTogetherCommand.Execute(null); break;
                case "cat.copyName": cat.CopyNameCommand.Execute(null); break;
                case "cat.rename": cat.RenameCommand.Execute(null); break;
                case "cat.details": cat.EditFieldsCommand.Execute(null); break;
                case "cat.backdrop": cat.EditBackdropCommand.Execute(null); break;
                case "cat.addFiles" when cat.IsComic: cat.AddChapterFoldersCommand.Execute(null); break;
                case "cat.addFiles": cat.AddFilesCommand.Execute(null); break;
                default: e.Handled = false; break;
            }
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
