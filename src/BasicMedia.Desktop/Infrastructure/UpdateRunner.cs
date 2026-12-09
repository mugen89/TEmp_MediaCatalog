using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BasicMedia.Core.Updates;
using BasicMedia.Desktop.Theming;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// The second half of an update. The old app downloads and unpacks the new version into Data\cache\update\v…,
/// starts the NEW exe from there with <see cref="Flag"/>, and exits. This mode waits for the old process to end,
/// copies the new files over the app folder (backup + rollback in <see cref="UpdateInstaller"/>), writes
/// <see cref="ResultFile"/> for the next start, and launches the app from its own folder again.
/// The arguments are a contract between versions: only add to them.
/// </summary>
public static class UpdateRunner
{
    public const string Flag = "--apply-update";
    public const string ResultFile = "result.json";

    public sealed record Result(bool Ok, string From, string To, string? Error, string At);

    public static bool IsApplyMode(string[] args) => args.Length > 0 && args[0] == Flag;

    public static void Run(Application app, string[] args)
    {
        string? Arg(string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        var source = Arg("--source");
        var target = Arg("--target");
        var data = Arg("--data");
        var from = Arg("--from") ?? "?";
        var to = Arg("--to") ?? "?";
        var oldExe = Arg("--exe");
        var keepData = Arg("--keep-data");
        _ = int.TryParse(Arg("--pid"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid);

        if (source is null || target is null || data is null || !Directory.Exists(source) || !Directory.Exists(target))
        {
            MessageBox.Show("This copy of BasicMedia was started to install an update, but the update details are missing.", "BasicMedia update",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            app.Shutdown(1);
            return;
        }

        void Log(string line) => UpdateLog.Write(data, line);

        ThemeManager.Apply(null);
        var (window, bar, text) = BuildWindow(to);
        window.Show();

        // Tell the old app that this window is up, so it can close (it waits so the user always sees one of the two).
        if (Arg("--ready") is { Length: > 0 } readyName)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(readyName, out var ready))
                    using (ready) ready.Set();
            }
            catch (Exception e) { Log($"Could not signal the running app: {e.Message}"); }
        }
        var progress = new Progress<double>(v => bar.Value = v); // created on the UI thread: reports marshal back to it

        Task.Run(() =>
        {
            Log($"Update {from} -> {to}: waiting for the running app (pid {pid}) to close.");
            if (pid > 0)
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (!p.WaitForExit(60_000))
                    {
                        Log("The running app did not close within 60 s; the update was not installed.");
                        return (false, "The running app did not close.");
                    }
                }
                catch (ArgumentException) { /* already gone */ }
                catch (Exception e) { Log($"Could not watch the running app: {e.Message}"); }
            }
            Thread.Sleep(400);
            app.Dispatcher.Invoke(() => text.Text = $"Installing version {to}…");

            var backup = Path.Combine(data, "cache", "update", $"backup-v{from}");
            try
            {
                if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
                UpdateInstaller.Install(source, target, backup, progress, Log);
                return (true, (string?)null);
            }
            catch (Exception e)
            {
                Log(e.ToString());
                return (false, e is UpdateException ? e.Message : $"{e.GetType().Name}: {e.Message}");
            }
        }).ContinueWith(t =>
        {
            var (ok, error) = t.IsFaulted ? (false, t.Exception?.GetBaseException().Message) : t.Result;
            try
            {
                var result = new Result(ok, from, to, error, DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                File.WriteAllText(Path.Combine(data, "cache", "update", ResultFile), JsonSerializer.Serialize(result));
            }
            catch (Exception e) { Log($"Could not write the result: {e.Message}"); }

            // Start the app from its own folder: the new exe on success, the old one after a rollback.
            var exeName = ok || oldExe is null ? Path.GetFileName(Environment.ProcessPath ?? "BasicMedia.exe") : oldExe;
            var exe = Path.Combine(target, exeName);
            // Antivirus programs can hold a new, unsigned exe for analysis before it starts (seen: ~40 s), so say what is happening.
            app.Dispatcher.Invoke(() =>
            {
                text.Text = ok ? "Starting BasicMedia…" : "The update could not be installed. Starting the previous version…";
                bar.IsIndeterminate = true;
            });
            Log($"Starting {exe}.");
            try
            {
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = target };
                if (keepData is not null) { psi.ArgumentList.Add("--data"); psi.ArgumentList.Add(keepData); }
                Process.Start(psi);
                Log(ok ? $"Installed {to}; started {exe}." : $"Kept {from}; started {exe}.");
            }
            catch (Exception e) { Log($"Could not start {exe}: {e.Message}"); }
            app.Dispatcher.Invoke(() => app.Shutdown(ok ? 0 : 1));
        });
    }

    private static (Window Window, ProgressBar Bar, TextBlock Text) BuildWindow(string version)
    {
        var text = new TextBlock { Text = "Waiting for BasicMedia to close…", Margin = new Thickness(0, 6, 0, 14), TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        var title = new TextBlock { Text = $"Updating BasicMedia to {version}", FontSize = 16, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        var bar = new ProgressBar { Height = 6, Maximum = 1 };
        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 24) };
        panel.Children.Add(title);
        panel.Children.Add(text);
        panel.Children.Add(bar);
        var border = new Border { Child = panel, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12) };
        border.SetResourceReference(Border.BackgroundProperty, "B.Surface2");
        border.SetResourceReference(Border.BorderBrushProperty, "B.BorderStrong");
        var window = new Window
        {
            Title = "Updating BasicMedia", Width = 440, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true,
            ShowInTaskbar = true, Content = border, FontFamily = new FontFamily("Segoe UI"), FontSize = 13,
        };
        return (window, bar, text);
    }
}
