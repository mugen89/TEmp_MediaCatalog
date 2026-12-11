using System.Windows;
using System.Windows.Controls;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>Long work (moving comics into the library, hiding file names, exports) behind a dialog that shows how far it has got.</summary>
public static class Busy
{
    /// <summary>
    /// Runs <paramref name="work"/> off the UI thread behind a dialog. The work reports a line of text and how far it
    /// is (0–1, or null while that isn't known). Stop asks it to stop through the token and the dialog waits for it;
    /// only a click stops it (Esc and Enter do nothing). Returns what the work returned and throws what it threw.
    /// </summary>
    public static async Task<T> RunAsync<T>(string title, string? subtitle, Func<Action<string, double?>, CancellationToken, T> work, bool canStop = true)
    {
        using var cts = new CancellationTokenSource();
        var text = Dialogs.Para("Starting…");
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, IsIndeterminate = true, Margin = new Thickness(0, 14, 0, 2) };
        var body = new StackPanel();
        body.Children.Add(text);
        body.Children.Add(bar);
        var dispatcher = Application.Current.Dispatcher;
        var stopping = false;
        void Report(string line, double? done) => dispatcher.BeginInvoke(() =>
        {
            if (!stopping) text.Text = line;
            if (done is { } v)
            {
                bar.IsIndeterminate = false;
                bar.Value = Math.Clamp(v, 0, 1);
            }
        });

        Action<bool>? close = null;
        _ = Dialogs.Show(title, body, canStop ? "Stop" : "Please wait", cancel: null, width: 540, subtitle: subtitle, keys: false,
            closer: c => close = c,
            validate: () =>
            {
                if (canStop && !stopping)
                {
                    stopping = true;
                    text.Text = "Stopping: what is done is kept…";
                    cts.Cancel();
                }
                return false; // the dialog closes when the work has stopped
            });
        try
        {
            return await Task.Run(() => work(Report, cts.Token));
        }
        finally
        {
            close?.Invoke(false);
        }
    }

    /// <summary>"1.2 GB of 16 GB" style sizes.</summary>
    public static string Size(long bytes) => ViewModels.MediaFileVM.Bytes(bytes);
}
