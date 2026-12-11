using System.IO;
using System.Windows;
using System.Windows.Threading;
using BasicMedia.Core;
using BasicMedia.Core.Playback;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Dev;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop;

/// <summary>
/// Command line: --data &lt;dir&gt; | --theme &lt;id&gt; | --seed-demo | --dev-shot &lt;outDir&gt; [--shots a,b] [--themes x,y] [--size WxH]
/// [--placeholders] [--offline] [--play &lt;link or file&gt; [--wait seconds]] (the "player" shot).
/// </summary>
public sealed class StartupArgs
{
    public string? Data { get; set; }
    public string? Theme { get; set; }
    public bool SeedDemo { get; set; }
    public string? DevShot { get; set; }
    public string? Shots { get; set; }
    public string? Themes { get; set; }
    public string Size { get; set; } = "1440x900";
    public bool Placeholders { get; set; }
    public bool Offline { get; set; }
    /// <summary>The "player" dev shot: what to play, and how long to let it run before the picture.</summary>
    public string? Play { get; set; }
    public int Wait { get; set; } = 8;
    /// <summary>--update: install the newest release without asking, then restart (scripts, tests).</summary>
    public bool Update { get; set; }

    public static StartupArgs Parse(string[] args)
    {
        var a = new StartupArgs();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--data": a.Data = Next(); break;
                case "--theme": a.Theme = Next(); break;
                case "--seed-demo": a.SeedDemo = true; break;
                case "--dev-shot": a.DevShot = Next(); break;
                case "--shots": a.Shots = Next(); break;
                case "--themes": a.Themes = Next(); break;
                case "--size": a.Size = Next() ?? a.Size; break;
                case "--placeholders": a.Placeholders = true; break;
                case "--offline": a.Offline = true; break;
                case "--play": a.Play = Next(); break;
                case "--wait": a.Wait = int.TryParse(Next(), out var s) ? Math.Clamp(s, 1, 120) : a.Wait; break;
                case "--update": a.Update = true; break;
            }
        }
        return a;
    }
}

public partial class App : Application
{
    public static Library Lib { get; private set; } = null!;
    public static AppPaths Paths => Lib.Paths;
    public static ToolLocator Tools { get; private set; } = null!;
    public static PlaybackService Playback { get; private set; } = null!;
    public static StartupArgs Args { get; private set; } = new();
    /// <summary>The main window is closing: other windows close for good (a player kept for a page's download too).</summary>
    public static bool Quitting { get; set; }
    /// <summary>False for --offline and screenshot runs: nothing reaches out to the web on its own.</summary>
    public static bool Online => !Args.Offline && Args.DevShot is null;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (UpdateRunner.IsApplyMode(e.Args))
        {
            // Started from the update staging folder by the previous version: install, restart, exit. Opens no library.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            UpdateRunner.Run(this, e.Args);
            return;
        }
        Args = StartupArgs.Parse(e.Args);
        DispatcherUnhandledException += OnUnhandled;

        try
        {
            var paths = AppPaths.Resolve(Args.Data);
            Lib = new Library(paths);
            ImageLoader.Paths = paths;
            ImageLoader.Vault = Lib.Vault;
            ImageLoader.Store = Lib.Store;
            ImageLoader.Chapters = Lib.ChapterFiles;
            ImageLoader.Placeholders = Args.Placeholders;
            ImageLoader.AllowNetwork = !Args.Offline && Args.DevShot is null;
            Tools = new ToolLocator(paths);
            Playback = new PlaybackService(Tools, () => Lib.Settings.GetJson<List<EmbedRule>>("playback.embedRules") ?? []);
            ThemeManager.Apply(Args.Theme ?? Lib.Settings.Get("ui.theme"));
            if (Args.SeedDemo) DemoSeeder.Seed(Lib);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"BasicMedia could not open its library.\n\n{ex.Message}", "BasicMedia", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        UpdatesVM.Instance.Load();
        var shell = new ShellWindow();
        MainWindow = shell;
        if (Args.DevShot is not null)
        {
            _ = DevShot.RunAsync(shell, Args);
            return;
        }
        shell.Show();
        ShellVM.Instance.Start();
        ComicTools.PurgeLater(TimeSpan.FromSeconds(5)); // chapters taken off comics whose Undo passed while the app was closed
        Reader.ChapterChecker.Start();
        UpdatesVM.Instance.AfterStartup();
        _ = Args.Update ? UpdatesVM.Instance.InstallLatestAsync() : UpdatesVM.Instance.StartupCheckAsync();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        e.Handled = true;
        if (Args.DevShot is not null) { Console.Error.WriteLine(e.Exception); Shutdown(2); return; }
        ShellVM.Instance?.Toast($"Something went wrong: {e.Exception.Message}", "error");
    }

    public static void Log(Exception ex)
    {
        try
        {
            if (Lib is null) return;
            File.AppendAllText(Path.Combine(Paths.LogsDir, "app.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }
}
