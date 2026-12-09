using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Dev;

/// <summary>
/// <c>--dev-shot &lt;dir&gt; [--shots a,b] [--themes x,y] [--size WxH]</c>: renders pages offscreen to PNG files and exits.
/// For checking layouts and themes without clicking through the app. Use with <c>--seed-demo</c> on an empty
/// <c>--data</c> folder (invented data), or with <c>--placeholders</c> to skip loading pictures.
/// </summary>
public static class DevShot
{
    public const string AllShots = "profiles,home,catalog-general,catalog-series,catalog-course,web,folders,import,settings";

    public static async Task RunAsync(ShellWindow shell, StartupArgs args)
    {
        var outDir = Path.GetFullPath(args.DevShot!);
        Directory.CreateDirectory(outDir);
        var (w, h) = Size(args.Size);
        shell.WindowStartupLocation = WindowStartupLocation.Manual;
        shell.Left = -32000;
        shell.Top = 0;
        shell.Width = w;
        shell.Height = h;
        shell.ShowActivated = false;
        shell.ShowInTaskbar = false;
        shell.Show();

        var log = new List<string>();
        var themes = Split(args.Themes ?? ThemeManager.Current.Id);
        var shots = Split(args.Shots ?? AllShots);
        foreach (var shot in shots)
        {
            foreach (var theme in themes)
            {
                try
                {
                    if (shot == "player") { log.Add(await PlayerShot(args, Path.Combine(outDir, $"{theme}-player.png"), theme)); continue; }
                    if (!await Navigate(ShellVM.Instance, shot)) { log.Add($"skip {shot}: nothing to show"); continue; }
                    ThemeManager.Apply(theme);
                    await Settle(shell);
                    var file = Path.Combine(outDir, $"{theme}-{shot}.png");
                    Save(shell, file);
                    log.Add($"ok   {file}");
                }
                catch (Exception e)
                {
                    log.Add($"fail {theme}-{shot}: {e.Message}");
                    App.Log(e);
                }
            }
        }
        File.WriteAllLines(Path.Combine(outDir, "shots.txt"), log);
        Application.Current.Shutdown(0);
    }

    /// <summary>
    /// Plays <c>--play</c> (a link or a file) in the real player window, off screen and muted, waits <c>--wait</c>
    /// seconds, then saves the window. The log line says how it played, what was blocked and what the page shows.
    /// </summary>
    private static async Task<string> PlayerShot(StartupArgs args, string file, string theme)
    {
        if (args.Play is not { Length: > 0 } target) return "skip player: give --play <link or file>";
        ThemeManager.Apply(theme);
        var isFile = File.Exists(target);
        var clip = new Clip
        {
            Id = 0,
            SourceType = isFile ? "file" : "url",
            Path = isFile ? Path.GetFullPath(target) : null,
            Url = isFile ? null : target,
            Title = isFile ? Path.GetFileName(target) : "Player test",
        };
        PlayerWindow.Play([new ClipVM(clip)], 0, null);
        await Task.Delay(TimeSpan.FromSeconds(args.Wait));
        return PlayerWindow.Instance is { } pw ? $"ok   {file} | {await pw.DevCaptureAsync(file)}" : "fail player: no window";
    }

    private static string[] Split(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static (int W, int H) Size(string s)
    {
        var parts = s.ToLowerInvariant().Split('x');
        return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) &&
               int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
            ? (Math.Clamp(w, 800, 4000), Math.Clamp(h, 500, 4000))
            : (1440, 900);
    }

    private static async Task<bool> Navigate(ShellVM shell, string shot)
    {
        var lib = App.Lib;
        var profiles = lib.Profiles.All();
        Profile? ByStyle(string style) => profiles.FirstOrDefault(p => p.PageStyle == style && !p.IsLocked) ?? profiles.FirstOrDefault(p => !p.IsLocked);

        if (shot == "profiles") { shell.ShowProfiles(); return true; }
        if (shot.StartsWith("catalog-", StringComparison.Ordinal))
        {
            var style = shot["catalog-".Length..];
            if (ByStyle(style) is not { } owner) return false;
            await shell.OpenProfileAsync(owner, askPin: false);
            var card = lib.Catalogs.Cards(owner.Id).OrderByDescending(c => c.BackdropPath is not null).ThenByDescending(c => c.ItemCount).FirstOrDefault();
            if (card is null) return false;
            shell.Go(new CatalogVM(card.Id));
            return true;
        }
        if (ByStyle(PageStyles.General) is not { } p) return false;
        await shell.OpenProfileAsync(p, askPin: false);
        if (shot != "home") shell.NavToCommand.Execute(shot);
        return true;
    }

    /// <summary>Let bindings, background loads, debounced row builds and image decoding finish.</summary>
    private static async Task Settle(Window w)
    {
        for (var i = 0; i < 4; i++) await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(250);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (ImageLoader.Pending > 0 && DateTime.UtcNow < until) await Task.Delay(50);
        for (var i = 0; i < 4; i++) await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
        w.UpdateLayout();
    }

    private static void Save(Window window, string file)
    {
        if (window.Content is not FrameworkElement root) return;
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(Application.Current.Resources["B.Bg"] as Brush ?? Brushes.Black, null, new Rect(0, 0, width, height));
        rtb.Render(bg);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
