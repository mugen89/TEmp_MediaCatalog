using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.ViewModels;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BasicMedia.Desktop.Reader;

/// <summary>
/// Looks at ongoing comics' series pages for new chapters while the app is open: each comic once a week (or a day, as
/// set in Settings › Comics), the longest unlooked-at first, one page at a time with a pause between, in a private page
/// kept out of sight. Only the page's links are read, as the pull window lists them, and the state it gives in words:
/// nothing is downloaded, and nothing on the page is pressed or answered. A page that can't be read so (a check, a
/// sign-in, a list that waits for a notice to be answered) is left for the user: the comic says so, and Check for new
/// on its page opens the series' page to see. The open profile's comics only; completed ones are never looked at.
/// </summary>
internal static class ChapterChecker
{
    /// <summary>Comics looked at in one round; the rest wait for the next round (half an hour later).</summary>
    private const int Batch = 12;
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(6);

    private static DispatcherTimer? _timer;
    private static bool _running;

    /// <summary>A comic was looked at (its count of new chapters, its note or its state may have changed).</summary>
    public static event Action<long>? Checked;

    /// <summary>A round started or ended.</summary>
    public static event Action? RunningChanged;

    public static void Notify(long comicId) => Checked?.Invoke(comicId);

    public static bool Running => _running;

    /// <summary>How often each comic is looked at: "week" (at first), "day" or "off".</summary>
    public static string Every
    {
        get => Prefs.Get("comics.check") is "day" or "off" ? Prefs.Get("comics.check")! : "week";
        set => Prefs.Set("comics.check", value is "day" or "off" ? value : "week");
    }

    private static TimeSpan Interval => Every == "day" ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7);

    /// <summary>Starts the rounds: the first two minutes after the app starts, then every half hour (each looks only at the comics due).</summary>
    public static void Start()
    {
        if (!App.Online || _timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromMinutes(30);
            if (Every != "off" && !_running && ShellVM.Instance.Profile is { } p)
            {
                var before = (DateTime.UtcNow - Interval).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                var due = App.Lib.Catalogs.DueChecks(p.Id, before, Batch);
                if (due.Count > 0) _ = RunAsync(due, tell: true);
            }
        };
        _timer.Start();
    }

    /// <summary>
    /// Looks now at <paramref name="ids"/> (those with a series page), or at all the open profile's comics that can be
    /// looked at. How many were looked at (-1 when a round is already on), and how many of them have more new chapters
    /// than before (told in a note when several comics were looked at).
    /// </summary>
    public static async Task<(int Looked, int Fresh)> CheckNowAsync(IReadOnlyCollection<long>? ids = null)
    {
        if (_running) return (-1, 0);
        if (ShellVM.Instance.Profile is not { } p) return (0, 0);
        List<(long Id, string Url)> list = ids is null
            ? App.Lib.Catalogs.DueChecks(p.Id, "9999", 500)
            : ids.Select(id => App.Lib.Catalogs.Get(id)).Where(c => c is { SourceUrl.Length: > 0 }).Select(c => (c!.Id, c.SourceUrl!)).ToList();
        if (list.Count == 0) return (0, 0);
        var fresh = await RunAsync(list, tell: ids is null || list.Count > 1);
        return (list.Count, fresh);
    }

    private sealed record Look(int Found, int New, string? Note, string? State);

    /// <summary>Looks at each comic's series page in turn; the number with more new chapters than before.</summary>
    private static async Task<int> RunAsync(List<(long Id, string Url)> list, bool tell)
    {
        if (_running) return 0;
        _running = true;
        RunningChanged?.Invoke();
        Window? host = null;
        PullLane? lane = null;
        var news = new List<(long Id, string Name, int Count)>();
        try
        {
            (host, lane) = await OpenAsync();
            PullLane.Log($"check: {list.Count} comics");
            for (var i = 0; i < list.Count; i++)
            {
                var (id, url) = list[i];
                if (App.Lib.Catalogs.Get(id) is not { } comic) continue;
                Look look;
                try { look = await LookAsync(lane, id, url); }
                catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or OperationCanceledException)
                {
                    look = new Look(0, 0, "its page couldn't be read", null);
                }
                App.Lib.Catalogs.SetCheck(id, look.New, look.Note, look.State);
                PullLane.Log($"check {i + 1} of {list.Count}: {look.Found} chapters on the page, {look.New} new" +
                             $"{(look.State is null ? "" : $", {look.State}")}{(look.Note is null ? "" : $"; {look.Note}")}");
                if (look.Note is null && look.New > comic.NewChapters) news.Add((id, comic.Name, look.New));
                Notify(id);
                if (i + 1 < list.Count) await Task.Delay(Gap);
            }
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            App.Log(e);
        }
        finally
        {
            lane?.Dispose();
            if (host is not null)
            {
                try { (host.Content as WebView2)?.Dispose(); }
                catch (Exception e) when (e is COMException or InvalidOperationException) { }
                host.Close();
            }
            _running = false;
            RunningChanged?.Invoke();
        }
        if (!tell || news.Count == 0 || App.Args.DevShot is not null) return news.Count;
        var shell = ShellVM.Instance;
        if (news.Count == 1)
        {
            var (id, name, count) = news[0];
            shell.Toast($"“{name}” has {count} new {(count == 1 ? "chapter" : "chapters")} on its site", "info", "Open", () =>
            {
                shell.Go(new CatalogVM(id));
                return Task.CompletedTask;
            });
        }
        else
            shell.Toast($"New chapters on the sites of {news.Count} comics", "info", "Show", () =>
            {
                shell.NavToCommand.Execute("read");
                return Task.CompletedTask;
            });
        return news.Count;
    }

    /// <summary>A private page out of sight (it draws as a shown page does, so lists that fill in as it's seen do).</summary>
    private static async Task<(Window Host, PullLane Lane)> OpenAsync()
    {
        var env = await WebEnv.GetAsync();
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White };
        var host = new Window
        {
            Title = "BasicMedia — looking for new chapters",
            Width = 1280,
            Height = 900,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = 0,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.ToolWindow,
            Content = web,
        };
        host.Show();
        try
        {
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await web.EnsureCoreWebView2Async(env, options);
            var lane = await PullLane.AttachAsync(0, web, env, main: false);
            lane.InRun = true;
            return (host, lane);
        }
        catch
        {
            host.Close();
            throw;
        }
    }

    private static async Task<Look> LookAsync(PullLane lane, long id, string url)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = cts.Token;
        var nav = await lane.OpenAsync(url, ct);
        try
        {
            if (!nav.Ok) return new Look(0, 0, nav.Status > 0 ? $"its page answered {nav.Status}" : "its page didn't open", null);
            // lists that fill in after the page loads: a moment, and two more looks when it has none yet
            SeriesPage.Scan? scan = null;
            for (var i = 0; i < 3 && (scan is null || scan.Chapters().Count < 2); i++)
            {
                await Task.Delay(i == 0 ? 1500 : 2500, ct);
                scan = SeriesPage.Parse(await lane.Script(SeriesPage.Script));
            }
            var found = scan?.Chapters() ?? [];
            if (found.Count < 2) return new Look(found.Count, 0, "no chapter list on its page (it may want something answered first)", scan?.State);
            var known = App.Lib.Chapters.Known(id);
            return new Look(found.Count, found.Count(c => SeriesPage.IsNew(c, known)), null, scan!.State);
        }
        finally { lane.Release(); }
    }
}
