using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Playback;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Dev;

public static partial class DevShot
{
    /// <summary>
    /// save: saving videos, against a local stand-in site (<c>--play http://127.0.0.1:PORT</c>, whose /v/test-pattern.mp4
    /// comes slowly and whose /page.html offers a video and a program to download). (1) A web clip of that video plays and
    /// its video's own ⋮ › Download is pressed, as a person does; mid-way the player and the main window are saved with
    /// their Downloads lists ({theme}-save.png, {theme}-save-main.png); the file must arrive whole, and the link then
    /// plays from it. (2) A second link: the bar's Save. (3) A third: Stop mid-way, nothing left behind. (4) A fourth, the
    /// catalog's Save the video. (5) The site's page, in page mode: its video link is saved by the player's browser while
    /// the player is closed (it stays hidden until the file is in), and its program link is stopped. With a yt-dlp (or
    /// a stand-in): (6–8) three page-mode links, one failing, one stopped; (9) a stream in pieces (/v/stream.m3u8): its
    /// playlist is never saved as it is: yt-dlp gets the link.
    /// It changes the library under --data, and saves to a "saved" folder next to the shots.
    /// </summary>
    private static async Task<string> SaveShot(ShellWindow shell, string file, string theme, StartupArgs args)
    {
        if (args.Play is not { Length: > 0 } site || !site.StartsWith("http://127.0.0.1:", StringComparison.Ordinal)) return "skip save: give --play http://127.0.0.1:<port> (the stand-in site)";
        site = site.TrimEnd('/');
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        if ((ShellVM.Instance.Profile ?? lib.Profiles.All().FirstOrDefault()) is not { } profile) return "skip save: no profile";
        await Navigate(ShellVM.Instance, "home");
        var dir = Path.Combine(Path.GetDirectoryName(file)!, "saved");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Prefs.Set("save.folder", dir);
        long size;
        using (var http = new HttpClient())
        using (var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"{site}/v/test-pattern.mp4")))
            size = head.Content.Headers.ContentLength ?? -1;
        var catId = lib.Catalogs.Create(profile.Id, $"Saving test {DateTime.Now:HHmmss}");
        ClipVM Link(string url, string title, string? mode = null)
        {
            var id = lib.Web.Add(profile.Id, url, title);
            if (mode is not null && lib.Web.Get(id) is { } w)
            {
                w.PlayMode = mode;
                lib.Web.Update(w);
            }
            lib.Clips.AddWebItems(catId, [id]);
            return new ClipVM(lib.Clips.ForCatalog(catId).Last(x => x.WebItemId == id));
        }
        static async Task<bool> Until(Func<bool> ok, double seconds)
        {
            for (var t = 0.0; t < seconds; t += 0.2)
            {
                if (ok()) return true;
                await Task.Delay(200);
            }
            return ok();
        }
        string Files(string start) => string.Join(", ", Directory.Exists(dir)
            ? Directory.GetFiles(dir, start + "*").Select(f => $"{Path.GetFileName(f)} {new FileInfo(f).Length}") : []);
        var log = new List<string> { $"site file {size} bytes" };
        var vm = DownloadsVM.Instance;

        // (1) the video's own ⋮ › Download
        var one = Link($"{site}/v/test-pattern.mp4?a=1", "Saving test one");
        PlayerWindow.Play([one], 0, null);
        if (!await Until(() => PlayerWindow.Instance is { DevSaveShown: true }, 25)) return $"fail save: the player's Save didn't show | {PlayerWindow.Instance?.DevSub}";
        var pw = PlayerWindow.Instance!;
        await Task.Delay(2500);
        log.Add("menu: " + await pw.DevMenuDownloadAsync());
        if (!await Until(() => vm.Items.Any(i => i.IsRunning), 8))
        {
            log.Add("the ⋮ menu started nothing: the same step by hand");
            if (await pw.DevVideoSrcAsync() is { } src) pw.DevSaveOwn(src);
        }
        var first = vm.Items.FirstOrDefault();
        if (first is null) return "fail save: nothing was saved | " + string.Join(" | ", log);
        await Until(() => first.Percent > 25, 20);
        pw.DevShowDownloads = true;
        log.Add("player: " + await pw.DevCaptureAsync(file));
        pw.DevShowDownloads = false;
        SaveWithDownloads(shell, file.Replace(".png", "-main.png"));
        log.Add($"mid-way: {first.Name} | {first.Status} | {first.From} | tip: {vm.Tip}");
        if (!await Until(() => first.IsFinished, 90)) return "fail save: (1) didn't finish | " + string.Join(" | ", log);
        var w1 = lib.Web.Get(one.Clip.WebItemId!.Value)!;
        log.Add($"(1) {first.State}: {first.Status} | files: {Files("Saving test one")} | whole: {first.Path is { } p1 && new FileInfo(p1).Length == size} | link: {w1.DownloadStatus} {Path.GetFileName(w1.DownloadPath ?? "-")}");
        PlayerWindow.Play([new ClipVM(lib.Clips.Get(one.Id)!)], 0, null);
        await Task.Delay(3000);
        log.Add($"replay: {pw.DevSub} | Save shown: {pw.DevSaveShown}");

        // (2) the bar's Save
        var two = Link($"{site}/v/test-pattern.mp4?b=2", "Saving test two");
        PlayerWindow.Play([two], 0, null);
        await Until(() => pw.DevSaveShown, 25);
        pw.DevSave();
        var second = vm.Items.First();
        await Until(() => second.IsFinished, 90);
        log.Add($"(2) {second.State}: {second.Status} | files: {Files("Saving test two")}");

        // (3) Stop mid-way
        var three = Link($"{site}/v/test-pattern.mp4?c=3", "Saving test three");
        PlayerWindow.Play([three], 0, null);
        await Until(() => pw.DevSaveShown, 25);
        pw.DevSave();
        var third = vm.Items.First();
        await Until(() => third.Done > 1_000_000, 20);
        third.StopCommand.Execute(null);
        await Until(() => third.IsFinished, 10);
        await Task.Delay(500);
        log.Add($"(3) {third.State}: {third.Status} | files: [{Files("Saving test three")}]");

        // (4) the catalog's Save the video (worked out from the link, no player)
        var four = Link($"{site}/v/test-pattern.mp4?d=4", "Saving test four");
        vm.SaveClips([four], shell);
        var fourth = vm.Items.First();
        await Until(() => fourth.IsFinished, 90);
        log.Add($"(4) {fourth.State}: {fourth.Status} | files: {Files("Saving test four")}");

        // (5) the site's page: its video link, saved by the player's browser while the player is closed; its program link
        var five = Link($"{site}/page.html", "Saving test page", mode: "page");
        PlayerWindow.Play([five], 0, null);
        await Task.Delay(4000);
        log.Add("page: " + await pw.DevClickAsync("#dl"));
        var fifth = await Until(() => vm.Items.FirstOrDefault() is { From: var f, IsRunning: true } && f.Contains("127.0.0.1") && vm.Items.First() != fourth, 10) ? vm.Items.First() : null;
        if (fifth is null) log.Add("(5) the page's download didn't start");
        else
        {
            await Until(() => fifth.Done > 500_000, 20);
            pw.Close();
            await Task.Delay(500);
            log.Add($"closed mid-way: window {(PlayerWindow.Instance is null ? "gone" : PlayerWindow.Instance.IsVisible ? "still shown" : "hidden")} | {fifth.Status}");
            await Until(() => fifth.IsFinished, 90);
            await Task.Delay(800);
            log.Add($"(5) {fifth.State}: {fifth.Status} | files: {Files("site-clip")} | window after: {(PlayerWindow.Instance is null ? "closed" : "still there")}");
        }
        PlayerWindow.Play([five], 0, null);
        await Task.Delay(4000);
        var pw2 = PlayerWindow.Instance!;
        var count = vm.Items.Count;
        log.Add("program: " + await pw2.DevClickAsync("#exe"));
        await Task.Delay(2500);
        log.Add($"program after: saves {count} -> {vm.Items.Count} | {pw2.DevSub} | files: [{Files("setup")}]");
        pw2.Close();

        // (6–8) with yt-dlp (when there is one: these checks give a stand-in): a link that plays from its site's page;
        // one that fails; one stopped mid-way
        if (App.Tools.YtDlp is { } yt)
        {
            async Task<DownloadVM> SaveLink(string url, string title, Action<DownloadVM>? midway = null)
            {
                var c = Link(url, title, mode: "page");
                vm.SaveClips([c], shell);
                var item = vm.Items.First();
                var seen = new List<string>();
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(DownloadVM.Status)) return;
                    var head = item.Status.Split(':')[0];
                    if (seen.Count < 8 && !seen.Contains(head)) seen.Add(head);
                };
                if (midway is not null)
                {
                    await Until(() => item.Done > 1_000_000, 20);
                    midway(item);
                }
                await Until(() => item.IsFinished, 60);
                await Task.Delay(500);
                var w = lib.Web.Get(c.Clip.WebItemId!.Value)!;
                log.Add($"{title}: {item.State}: {item.Status} | seen: {string.Join(" / ", seen)} | files: [{Files(title)}] | link: {w.DownloadStatus}");
                return item;
            }
            log.Add($"yt-dlp: {Path.GetFileName(yt)} in a folder named {Path.GetFileName(Path.GetDirectoryName(yt))}, ffmpeg: {(App.Tools.Ffmpeg is null ? "none" : "there")}");
            await SaveLink($"{site}/page.html?y=6", "Saving test six");
            await SaveLink($"{site}/page.html?fail=7", "Saving test seven");
            await SaveLink($"{site}/page.html?slow=8", "Saving test eight", i => i.StopCommand.Execute(null));

            // (9) a stream in pieces, as the video's ⋮ › Download hands it over
            var nine = Link($"{site}/v/stream.m3u8", "Saving test nine");
            var plan9 = await App.Playback.ResolveAsync(PlayRequest.ForClip(nine.Clip, lib.Web.Get(nine.Clip.WebItemId!.Value)), CancellationToken.None);
            var it9 = vm.SaveSource(nine, new StreamSource(null, plan9.Target, plan9.Headers), null, plan9, shell);
            log.Add($"(9) plan {plan9.Kind} by {plan9.Resolver}: {(it9 is null ? "nothing started" : it9.From)}");
            if (it9 is not null)
            {
                await Until(() => it9.IsFinished, 60);
                await Task.Delay(500);
                log.Add($"(9) {it9.State}: {it9.Status} | files: [{Files("Saving test nine")}] | link: {lib.Web.Get(nine.Clip.WebItemId!.Value)!.DownloadStatus}");
            }
        }
        return $"ok   {file} | " + string.Join(" | ", log);
    }

    /// <summary>The main window saved with its Downloads list drawn where it opens.</summary>
    private static void SaveWithDownloads(ShellWindow shell, string file)
    {
        if (shell.Content is not FrameworkElement root) return;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var page = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        page.Render(root);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Application.Current.Resources["B.Bg"] as Brush ?? Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawImage(page, new Rect(0, 0, w, h));
            shell.Downloads.DevDraw(dc, root);
        }
        var all = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        all.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(all));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
