using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;

namespace BasicMedia.Desktop.Dev;

/// <summary>
/// <c>--dev-shot &lt;dir&gt; [--shots a,b] [--themes x,y] [--size WxH]</c>: renders pages offscreen to PNG files and exits.
/// For checking layouts and themes without clicking through the app. Use with <c>--seed-demo</c> on an empty
/// <c>--data</c> folder (invented data), or with <c>--placeholders</c> to skip loading pictures.
/// </summary>
public static partial class DevShot
{
    public const string AllShots = "profiles,home,read,catalog-general,catalog-series,catalog-course,gallery,screenshots,rankings,tournaments,web,dump,folders,import,settings";

    /// <summary>Shots that open a page and then do something on it (not in <see cref="AllShots"/>).</summary>
    public const string ExtraShots = "gallery-viewer,gallery-selected,gallery-filed,dump-selected,dump-grid,dump-dups,dump-filed,dump-undo,web-strip," +
                                     "settings-dev,settings-remove,settings-seal,home-cleared,catalog-end,screenshots-all,clip-shots," +
                                     "rankings-8,rankings-standings,rankings-random,catalog-rank," +
                                     "tournament-match,tournament-bracket,tournament-direct,tournament-results,tournament-standings,tournament-history,catalog-tournament," +
                                     "web-tiles,gallery-shots,gallery-zoom,screenshots-zoom,catalog-shots,home-counts,settings-maint,settings-save,settings-missing,dump-delete,dump-deleted," +
                                     "keys,key-editor,catalog-backdrop,catalog-fit,fieldset-edit,catalog-drop,dump-clear," +
                                     "folders-tiles,folders-strip,folders-moved,catalog-strips,catalog-links,clip-hover,gallery-gif," +
                                     "read-home,read-comic,reader,reader-panel,reader-seams," +
                                     "read-comic-tiles,read-comic-picked,read-comic-marked,read-home-select,read-home-marked,reader-dim,reader-auto," +
                                     "catalog-frozen,catalog-frozen-start,catalog-frozen-series,home-frozen,nav-place,rankings-incard,tournaments-incard,rankings-together,tournaments-together," +
                                     "catalog-tags,catalog-tag-filter,clip-edit-tags,catalog-tag-bulk,catalog-tag-home";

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
                    if (shot is "player" or "player-queue") { log.Add(await PlayerShot(args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme, shot == "player-queue")); continue; }
                    if (shot is "player-edit") { log.Add(await PlayerEditShot(args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme)); continue; }
                    if (shot is "player-crop" or "player-from") { log.Add(await PlayerCropShot(args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme, shot == "player-from")); continue; }
                    if (shot is "grid" or "grid-panel" or "grid-9" or "grid-edit") { log.Add(await GridShot(args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme, shot)); continue; }
                    if (shot is "reader" or "reader-panel" or "reader-seams" or "reader-dim" or "reader-auto") { log.Add(await ReaderShot(Path.Combine(outDir, $"{theme}-{shot}.png"), theme, shot)); continue; }
                    if (shot == "pull") { log.Add(await PullShot(Path.Combine(outDir, $"{theme}-{shot}.png"), theme, args)); continue; }
                    if (shot == "check") { log.Add(await CheckShot(shell, Path.Combine(outDir, $"{theme}-{shot}.png"), theme, args)); continue; }
                    if (shot == "getnew") { log.Add(await GetNewShot(Path.Combine(outDir, $"{theme}-{shot}.png"), theme, args)); continue; }
                    if (shot == "save") { log.Add(await SaveShot(shell, Path.Combine(outDir, $"{theme}-{shot}.png"), theme, args)); continue; }
                    if (shot == "rankings-incard") { log.Add(await InCardShot(shell, args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme)); continue; }
                    if (shot == "tournaments-incard") { log.Add(await MatchInCardShot(shell, args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme)); continue; }
                    if (shot == "rankings-together") { log.Add(await RankingsTogetherShot(shell, args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme)); continue; }
                    if (shot == "tournaments-together") { log.Add(await TournamentTogetherShot(shell, args, Path.Combine(outDir, $"{theme}-{shot}.png"), theme)); continue; }
                    if (shot == "signin") { ThemeManager.Apply(theme); log.Add(await SignInWindow.DevShotAsync(Path.Combine(outDir, $"{theme}-signin.png"), args.Wait)); continue; }
                    var (page, extra) = Extra(shot);
                    if (!await Navigate(ShellVM.Instance, page)) { log.Add($"skip {shot}: nothing to show"); continue; }
                    ThemeManager.Apply(theme);
                    await Settle(shell);
                    string? note = null;
                    if (extra is not null)
                    {
                        if (await Do(extra) is not { } done) { log.Add($"skip {shot}: nothing to do"); continue; }
                        note = done.Length > 0 ? done : null;
                        await Settle(shell);
                    }
                    var file = Path.Combine(outDir, $"{theme}-{shot}.png");
                    Save(shell, file);
                    log.Add($"ok   {file}{(note is null ? "" : " | " + note)}");
                    ImageViewer.CloseCurrent();
                    Infrastructure.Dialogs.CloseAll();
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
    /// <param name="queue">Six clips of the file, from the third: the queue panel shows them.</param>
    private static async Task<string> PlayerShot(StartupArgs args, string file, string theme, bool queue = false)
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
        if (queue)
        {
            var clips = Enumerable.Range(1, 6).Select(i => new ClipVM(new Clip
            {
                Id = 0, SourceType = clip.SourceType, Path = clip.Path, Url = clip.Url, Title = $"Queue test {i}", Duration = 60 * i,
            })).ToList();
            Prefs.Set("player.queue", true);
            PlayerWindow.Play(clips, 2, null);
        }
        else PlayerWindow.Play([new ClipVM(clip)], 0, null);
        await Task.Delay(TimeSpan.FromSeconds(args.Wait));
        return PlayerWindow.Instance is { } pw ? $"ok   {file} | {await pw.DevCaptureAsync(file)}" : "fail player: no window";
    }

    /// <summary>
    /// Play together: <c>--play &lt;video file&gt;</c> becomes a clip of the first catalog and plays in four tiles
    /// (named Test pattern 1–4), with that catalog's other clips to choose from. After <c>--wait</c> seconds tile 1
    /// shows its bar, tile 2 takes a screenshot (saved on the clip) and the window is saved. grid-panel also opens the
    /// clips panel for tile 3; grid-9 plays nine tiles (the catalog's clips after the four). It changes the library under --data.
    /// </summary>
    private static async Task<string> GridShot(StartupArgs args, string file, string theme, string shot)
    {
        if (args.Play is not { Length: > 0 } target || !File.Exists(target)) return $"skip {shot}: give --play <video file>";
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        if ((ShellVM.Instance.Profile ?? lib.Profiles.All().FirstOrDefault()) is not { } profile
            || lib.Catalogs.Cards(profile.Id).FirstOrDefault() is not { } card) return $"skip {shot}: no catalog";
        var path = Path.GetFullPath(target);
        lib.Clips.AssignFiles(card.Id, [path]);
        var clip = lib.Clips.ForCatalog(card.Id).Last(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        var tiles = Enumerable.Range(1, 4).Select(k => new ClipVM(lib.Clips.Get(clip.Id)!) { Title = $"Test pattern {k}" }).ToList();
        var others = lib.Clips.ForCatalog(card.Id).Where(c => c.Id != clip.Id).Take(12).Select(c => new ClipVM(c));
        GridWindow.Open([.. tiles, .. others], null, "Play together · Demo", slots: shot == "grid-9" ? 9 : 4);
        await Task.Delay(TimeSpan.FromSeconds(args.Wait));
        if (GridWindow.Instance is not { } gw) return $"fail {shot}: no window";
        var before = lib.Clips.Screenshots(clip.Id).Count;
        if (shot == "grid-edit") return await GridEditShot(gw, file, clip.Id, before);
        gw.DevPin(0);
        gw.DevShot(1);
        if (shot == "grid-panel") gw.DevOpenPanel(2);
        await Task.Delay(1500);
        var after = lib.Clips.Screenshots(clip.Id).Count;
        var note = await gw.DevCaptureAsync(file);
        gw.Close();
        return $"ok   {file} | {note} | screenshots of the clip: {before} -> {after}";
    }

    /// <summary>
    /// player-edit: <c>--play &lt;video file&gt;</c> becomes a clip of the first catalog and plays first in a run of
    /// three (with two other clips of the catalog). The bar rates it 4 and renames it; the side panel shows its
    /// screenshots (one is made when it has none) and a click on one plays from there (seek); Add to the queue and Play
    /// next put two more clips in the run, adding one again changes nothing, Undo takes one out; the run is saved as a
    /// new playlist. Saved: the screenshots tab (<c>player-edit.png</c>) and the queue tab (<c>-queue.png</c>). It
    /// changes the library under --data.
    /// </summary>
    private static async Task<string> PlayerEditShot(StartupArgs args, string file, string theme)
    {
        if (args.Play is not { Length: > 0 } target || !File.Exists(target)) return "skip player-edit: give --play <video file>";
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        if ((ShellVM.Instance.Profile ?? lib.Profiles.All().FirstOrDefault()) is not { } profile
            || lib.Catalogs.Cards(profile.Id).FirstOrDefault() is not { } card) return "skip player-edit: no catalog";
        var path = Path.GetFullPath(target);
        lib.Clips.AssignFiles(card.Id, [path]);
        var clip = lib.Clips.ForCatalog(card.Id).Last(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        var others = lib.Clips.ForCatalog(card.Id).Where(c => c.Id != clip.Id).Select(c => new ClipVM(c)).ToList();
        if (others.Count < 4) return "skip player-edit: the catalog needs five clips";
        if (lib.Clips.Screenshots(clip.Id).Count == 0) lib.Clips.AddScreenshot(clip.Id, SolidJpeg(Color.FromRgb(0x2E, 0x86, 0x5F)), 2);
        if (ShellVM.Instance.Profile?.Id != profile.Id) await ShellVM.Instance.OpenProfileAsync(profile, askPin: false); // the queue is saved into the open profile
        var panelPref = Prefs.Get("player.panel");
        var me = new ClipVM(lib.Clips.Get(clip.Id)!);
        PlayerWindow.Play([me, others[0], others[1]], 0, null);
        await Task.Delay(TimeSpan.FromSeconds(args.Wait));
        if (PlayerWindow.Instance is not { } pw) return "fail player-edit: no window";
        var log = new List<string>();
        try
        {
            pw.DevRate(4);
            pw.DevRename("Renamed in the player");
            var fresh = lib.Clips.Get(clip.Id)!;
            log.Add($"rated {fresh.Rating}, named \"{fresh.DisplayTitle}\" (bar \"{pw.DevTitle}\")");
            ClipActions.Enqueue([others[2]], next: false);
            ClipActions.Enqueue([others[3]], next: true);
            log.Add($"queue: {pw.DevQueue}");
            var again = PlayerWindow.Enqueue([others[2]], next: false);
            log.Add($"again: {again?.Added.Count} added, {again?.Moved} moved");
            PlayerWindow.Dequeue([others[2]]);
            log.Add($"after the undo: {pw.DevQueue}");
            var name = $"Saved queue {DateTime.Now:HHmmss}";
            await pw.DevSaveQueue(name);
            var saved = lib.Catalogs.Cards(profile.Id, "playlist").FirstOrDefault(p => p.Name == name);
            log.Add(saved is null ? "save: no playlist" : $"saved \"{name}\": {string.Join(", ", lib.Clips.ForCatalog(saved.Id).Select(c => c.DisplayTitle))}");
            pw.DevPanel("shots");
            await Task.Delay(900);
            var at = lib.Clips.Screenshots(clip.Id).Min(s => s.T);
            pw.DevSeek(at);
            await Task.Delay(800);
            log.Add($"panel {pw.DevPanelState}; seek to {at:0.0}: {await pw.DevVideoState()}");
            log.Add(await pw.DevCaptureAsync(file));
            pw.DevPanel("queue");
            await Task.Delay(500);
            log.Add(await pw.DevCaptureAsync(Path.ChangeExtension(file, null) + "-queue.png"));

            // Web links, the Dump and Folders: a play button's Ctrl+click queues the clip its page builds (once)
            foreach (var page in new[] { "web", "dump", "folders" })
            {
                ShellVM.Instance.NavToCommand.Execute(page);
                ClipVM? c = null;
                for (var i = 0; i < 60 && c is null; i++)
                {
                    await Task.Delay(100);
                    c = ShellVM.Instance.Page switch
                    {
                        WebLinksVM w => w.Items.FirstOrDefault() is { } x ? new ClipVM(x.ToClip()) : null,
                        DumpVM d => d.View.FirstOrDefault(x => x.Playable)?.ToClipVM(),
                        FoldersVM f => f.Files.FirstOrDefault(x => !x.IsImage) is { } x ? new ClipVM(x.ToClip()) : null,
                        _ => null,
                    };
                }
                if (c is null) { log.Add($"{page}: nothing to queue"); continue; }
                var once = PlayerWindow.Enqueue([c], next: false);
                var twice = PlayerWindow.Enqueue([c], next: false);
                log.Add($"{page}: \"{c.Title}\" {once?.Added.Count} added, again {twice?.Added.Count}, {pw.DevQueue.Split(", ").Length} in the run");
            }
        }
        finally
        {
            Prefs.Set("player.panel", panelPref ?? "queue");
            pw.Close();
        }
        return $"ok   {file} | {string.Join(" | ", log)}";
    }

    /// <summary>A small one-colour JPEG: a screenshot for clips that have none.</summary>
    private static byte[] SolidJpeg(Color color)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 320, 180));
        var bmp = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// grid-edit: tile 1 is renamed in the page (double-click on its name, a new name, Enter), tile 2 takes a screenshot
    /// and its pictures button opens its screenshots beside the tiles, then the first screenshot's moment plays (seek).
    /// Logged: the clip's name in the library and on the tile, the screenshots before and after, the panel, the times.
    /// </summary>
    private static async Task<string> GridEditShot(GridWindow gw, string file, long clipId, int before)
    {
        var lib = App.Lib;
        const string name = "Renamed in the grid";
        var typed = await gw.DevEval($$"""
            (() => {
              const t = document.querySelectorAll('.tile')[0];
              t.querySelector('.title b').dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
              const box = t.querySelector('.title input');
              if (!box) return 'no box';
              box.value = '{{name}}';
              box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
              return 'typed';
            })()
            """);
        gw.DevShot(1);
        await Task.Delay(1500);
        var dbName = lib.Clips.Get(clipId)?.Title;
        var tileName = await gw.DevEval("document.querySelectorAll('.tile')[0].querySelector('.title b').textContent");
        var after = lib.Clips.Screenshots(clipId).Count;
        gw.DevPin(1);
        gw.DevOpenShots(1);
        await Task.Delay(1200);
        var panel = $"{gw.DevPanelTitle}: {gw.DevShotsCount} shown";
        var first = lib.Clips.Screenshots(clipId).OrderBy(s => s.T).FirstOrDefault()?.T ?? 1;
        var at = Math.Max(0.5, first);
        gw.DevSeek(at);
        await Task.Delay(700);
        var tiles = await gw.DevTiles();
        // the rename box, open on tile 3 for the picture (Esc-free: it closes with the window)
        await gw.DevEval("document.querySelectorAll('.tile')[2].querySelector('.title b').dispatchEvent(new MouseEvent('dblclick', { bubbles: true }))");
        gw.DevPin(2);
        await Task.Delay(300);
        var note = await gw.DevCaptureAsync(file);
        gw.Close();
        return $"ok   {file} | {note} | rename {typed}: library \"{dbName}\", tile {tileName} | screenshots {before} -> {after} | panel {panel} | seek to {at:0.0}: {tiles}";
    }

    /// <summary>
    /// The screenshot crop step: <c>--play &lt;video file&gt;</c> becomes a clip of the first catalog and plays; after
    /// <c>--wait</c> seconds a screenshot is taken, a box selected, the window saved, and the box saved on the clip.
    /// With <paramref name="from"/>, the clip starts at second 6 instead (as a click on a screenshot does) and the
    /// window is saved after the wait.
    /// </summary>
    private static async Task<string> PlayerCropShot(StartupArgs args, string file, string theme, bool from)
    {
        if (args.Play is not { Length: > 0 } target || !File.Exists(target)) return "skip player-crop: give --play <video file>";
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        if ((ShellVM.Instance.Profile ?? lib.Profiles.All().FirstOrDefault()) is not { } profile
            || lib.Catalogs.Cards(profile.Id).FirstOrDefault() is not { } card) return "skip player-crop: no catalog";
        var path = Path.GetFullPath(target);
        lib.Clips.AssignFiles(card.Id, [path]);
        var clip = lib.Clips.ForCatalog(card.Id).Last(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        PlayerWindow.Play([new ClipVM(clip)], 0, null, from ? 6 : null);
        await Task.Delay(TimeSpan.FromSeconds(args.Wait));
        if (PlayerWindow.Instance is not { } pw) return "fail player-crop: no window";
        return from ? $"ok   {file} | {await pw.DevCaptureAsync(file)} | video: {await pw.DevVideoState()}" : $"ok   {file} | {await pw.DevCropAsync(file)}";
    }

    /// <summary>
    /// Tournament shots on the demo library: a 16-clip double elimination with 3 matches played (match) or 13
    /// (bracket), played to the end (results), then a direct one too (standings), or a finished one and one in
    /// progress (history); an 8-clip direct one played to the end shows its bracket (direct). Winners are drawn from a fixed seed. It changes the library under --data.
    /// </summary>
    private static async Task<string> DevTournament(TournamentsVM t, string extra)
    {
        for (var i = 0; i < 100 && !(t.IsLoaded && t.Pool is not null); i++) await Task.Delay(50);
        var rnd = new Random(5);
        async Task<string> Run(string mode, string size, int matches)
        {
            t.Mode = mode;
            t.Size = size;
            t.Tab = "new";
            await t.StartCommand.ExecuteAsync(null);
            if (t.Current is null) return "no tournament";
            for (var i = 0; i < matches && t.ShowMatch && t is { SideA: { } a, SideB: { } b }; i++) await t.Pick(rnd.Next(2) == 0 ? a : b);
            return $"{t.PlayTitle}: {t.ProgressText}; {(t.IsComplete ? $"champion {t.Champion?.Title}" : t.MatchLabel)}";
        }
        switch (extra)
        {
            case "tourn-match":
                return await Run("double", "16", 3);
            case "tourn-bracket":
            {
                var note = await Run("double", "16", 13);
                t.Sub = "bracket";
                return note;
            }
            case "tourn-direct":
            {
                var note = await Run("single", "8", 1000);
                t.Sub = "bracket";
                return note;
            }
            case "tourn-results":
                return await Run("double", "16", 1000);
            case "tourn-standings":
            {
                var note = await Run("double", "16", 1000) + " | " + await Run("single", "8", 1000);
                t.Tab = "standings";
                await t.LoadStandings();
                return $"{note} | {t.StandingsText}; {t.ClipStandings.Count} clips, {t.CatalogStandings.Count} catalogs";
            }
            default: // tourn-history
            {
                var note = await Run("single", "8", 1000) + " | " + await Run("double", "8", 4);
                t.Tab = "history";
                await t.LoadHistory();
                return $"{note} | {t.Summary}";
            }
        }
    }

    private static (string Page, string? Extra) Extra(string shot) => shot switch
    {
        "gallery-viewer" => ("gallery", "viewer"),
        "keys" => ("home", "keys"),
        "catalog-drop" => ("catalog-general", "drop"),
        "dump-clear" => ("dump", "clear-dump"),
        "key-editor" => ("home", "key-editor"),
        "catalog-backdrop" => ("catalog-general", "backdrop"),
        "catalog-fit" => ("catalog-general", "fit"),
        "fieldset-edit" => ("catalog-general", "fieldset"),
        "gallery-selected" => ("gallery", "select-images"),
        "gallery-filed" => ("gallery", "file-image"),
        "dump-selected" => ("dump", "select-dump"),
        "dump-grid" => ("dump", "grid"),
        "dump-dups" => ("dump", "dups"),
        "dump-filed" => ("dump", "file-entry"),
        "dump-undo" => ("dump", "file-undo"),
        "web-strip" => ("web", "web-strip"),
        "settings-dev" => ("settings", "scroll-end"),
        "catalog-end" => ("catalog-general", "scroll-end"),
        "settings-remove" => ("settings", "remove-files"),
        "settings-seal" => ("settings", "seal-pictures"),
        "home-cleared" => ("home", "clear-continue"),
        "screenshots-all" => ("screenshots", "all-shots"),
        "clip-shots" => ("catalog-general", "clip-shots"),
        "rankings-8" => ("rankings", "battle-8"),
        "rankings-standings" => ("rankings", "battle-standings"),
        "rankings-random" => ("rankings", "battle-random"),
        "catalog-rank" => ("catalog-general", "rank-catalog"),
        "tournament-match" => ("tournaments", "tourn-match"),
        "tournament-bracket" => ("tournaments", "tourn-bracket"),
        "tournament-direct" => ("tournaments", "tourn-direct"),
        "tournament-results" => ("tournaments", "tourn-results"),
        "tournament-standings" => ("tournaments", "tourn-standings"),
        "tournament-history" => ("tournaments", "tourn-history"),
        "catalog-tournament" => ("catalog-general", "tourn-catalog"),
        "web-tiles" => ("web", "web-tiles"),
        "gallery-shots" => ("gallery", "gallery-shots"),
        "gallery-zoom" => ("gallery", "gallery-zoom"),
        "screenshots-zoom" => ("screenshots", "shots-zoom"),
        "catalog-shots" => ("catalog-general", "catalog-shots"),
        "home-counts" => ("home", "home-counts"),
        "settings-maint" => ("settings", "maint"),
        "settings-save" => ("settings", "save-section"),
        "settings-missing" => ("settings", "maint-missing"),
        "dump-delete" => ("dump", "dump-delete"),
        "dump-deleted" => ("dump", "dump-deleted"),
        "folders-tiles" => ("folders", "folders-tiles"),
        "folders-strip" => ("folders", "folders-strip"),
        "folders-moved" => ("folders", "folders-moved"),
        "catalog-strips" => ("catalog-general", "catalog-strips"),
        "catalog-links" => ("catalog-general", "catalog-links"),
        "clip-hover" => ("catalog-general", "clip-hover"),
        "gallery-gif" => ("catalog-general", "gallery-gif"),
        "cover-gif" => ("catalog-general", "cover-gif"),
        "about-card" or "about-edit" or "about-add" or "about-split" or "about-split-done" or "about-split-undo" or "about-menus" or "about-sets"
            or "about-new-set" or "about-split-all" or "about-split-all-done" or "about-split-all-undo" or "about-flow"
            or "about-tiles" or "about-open" or "about-list" or "about-table" or "about-uncut" or "about-small" or "about-large" or "about-view-menu"
            => ("catalog-general", shot),
        "web-keys" => ("web", "web-keys"),
        "read-home" or "read-comic" or "read-comic-tiles" or "read-comic-picked" or "read-comic-marked" or "read-home-select" or "read-home-marked"
            or "read-home-zoom" or "read-home-list" or "read-home-sort" or "read-home-hover" or "read-home-export" => ("read", shot),
        "settings-store" => ("settings", "store-rows"),
        "settings-move" => ("settings", "store-move"),
        "settings-hide" => ("settings", "store-hide"),
        "settings-stored" => ("settings", "store-done"),
        "folders-keys" => ("folders", "folders-keys"),
        "catalog-frozen" => ("catalog-general", "freeze-top"),
        "catalog-frozen-start" => ("catalog-general", "freeze-top-start"),
        "catalog-frozen-series" => ("catalog-series", "freeze-top"),
        "home-frozen" => ("home", "freeze-filters"),
        "nav-place" => ("home", "nav-place"),
        "catalog-tags" => ("catalog-general", "tags-shown"),
        "catalog-tag-filter" => ("catalog-general", "tag-filter"),
        "clip-edit-tags" => ("catalog-general", "edit-tags"),
        "catalog-tag-bulk" => ("catalog-general", "tag-bulk"),
        "catalog-tag-home" => ("catalog-general", "tag-home"),
        "dump-keys" => ("dump", "dump-keys"),
        _ => (shot, null),
    };

    /// <summary>
    /// The "something" of an extra shot, on the page just opened: null when there is nothing to do it on, else a note
    /// for the log ("" for none). Filing goes through the strip as a click would; it changes the library under --data.
    /// </summary>
    private static async Task<string?> Do(string extra)
    {
        var shell = ShellVM.Instance;
        var page = shell.Page;
        static AssignTargetVM? FirstTarget(AssignPanelVM a) => a.Rows.OfType<AssignTargetVM>().FirstOrDefault(t => !t.AllIn);
        switch (extra)
        {
            case "read-home" or "read-comic" or "read-comic-tiles" or "read-comic-picked" or "read-comic-marked" or "read-home-select" or "read-home-marked"
                or "read-home-zoom" or "read-home-list" or "read-home-sort" or "read-home-hover" or "read-home-export":
                return await DevComics(extra);
            case "file-image" when page is GalleryVM g && g.View.FirstOrDefault(v => !v.IsAssigned) is { } img:
            {
                g.SelectOnly(img);
                if (FirstTarget(g.Assign) is not { } t) return null;
                var before = g.UnassignedCount;
                await g.Assign.Assign(t);
                return $"not in a catalog {before} -> {g.UnassignedCount}; toast: {shell.Toasts.LastOrDefault()?.Text}";
            }
            case "file-entry" or "file-undo" when page is DumpVM d && d.View.FirstOrDefault(e => !e.Filed) is { } entry:
            {
                d.Layout = "list";
                d.SelectOnly(entry);
                if (FirstTarget(d.Assign) is not { } t) return null;
                var before = d.UnfiledCount;
                await d.Assign.Assign(t);
                var note = $"unfiled {before} -> {d.UnfiledCount}; next selected: {d.View.Count(e => e.IsSelected)}; toast: {shell.Toasts.LastOrDefault()?.Text}";
                if (extra == "file-entry") return note;
                if (shell.Toasts.LastOrDefault(x => x.HasAction) is not { } toast) return note + "; no undo";
                await shell.RunToastActionCommand.ExecuteAsync(toast);
                await Task.Delay(300);
                return note + $"; after undo {d.UnfiledCount}, badge {shell.DumpUnfiled}";
            }
            case "battle-8" when page is RankingsVM r:
                r.Size = "8";
                await r.Draw();
                return $"{r.Cards.Count} clips from {r.Cards.Select(c => c.Clip.Clip.CatalogId).Distinct().Count()} catalogs";
            case "battle-standings" when page is RankingsVM r && r.Cards.Count > 1:
            {
                var first = r.Cards[0].Clip.Title;
                for (var i = 0; i < 6 && r.Cards.Count > 1; i++) await r.Pick(r.Cards[0]);
                await r.LoadStandings();
                r.Tab = "standings";
                return $"6 picks; {r.Stats}; first pick was {(r.Standings.Any(s => s.Clip.Title == first) ? "" : "not ")}ranked";
            }
            case "battle-random" when page is RankingsVM r && r.Cards.Count > 1:
            {
                await r.LoadStandings();
                var before = r.Stats;
                r.Mode = "random";
                await r.Draw();
                for (var i = 0; i < 3 && r.Cards.Count > 1; i++) await r.Pick(r.Cards[0]);
                await r.LoadStandings();
                return $"random picks {r.Picks.Count}; scores before: {before}; after: {r.Stats}";
            }
            case "rank-catalog" when page is CatalogVM c:
                shell.Go(new RankingsVM(c.Id));
                await Task.Delay(400);
                return shell.Page is RankingsVM rv ? $"{rv.Cards.Count} clips, all from this catalog: {rv.Cards.All(x => x.Clip.Clip.CatalogId == c.Id)}" : "no rankings page";
            case "tourn-match" or "tourn-bracket" or "tourn-direct" or "tourn-results" or "tourn-standings" or "tourn-history" when page is TournamentsVM t:
                return await DevTournament(t, extra);
            case "tourn-catalog" when page is CatalogVM c:
            {
                shell.Go(new TournamentsVM(c.Id));
                for (var i = 0; i < 100 && shell.Page is not TournamentsVM { IsLoaded: true, Pool: not null }; i++) await Task.Delay(50);
                return shell.Page is TournamentsVM tv ? $"{tv.ChosenText}; {tv.PoolText}; catalog has {c.All.Count}; size {tv.Size}" : "no tournaments page";
            }
            case "all-shots" when page is ScreenshotsVM s:
                s.CoversOnly = false;
                s.Order = "newest";
                return s.Summary;
            case "clip-shots" when page is CatalogVM c && c.All.FirstOrDefault(x => x.ShotCount > 1) is { } clip:
                _ = ClipShots.ShowAsync(clip, c);
                return $"{clip.ShotCount} screenshots";
            case "drop" when page is CatalogVM c && c.All.Count > 3:
            {
                string Order() => string.Join(",", App.Lib.Clips.ForCatalog(c.Id).OrderBy(x => x.Position).Select(x => x.Id));
                var before = Order();
                c.ClipSort = "position";
                var ordered = c.All.OrderBy(x => x.Clip.Position).ToList();
                c.DropClips([ordered[0], ordered[1]], ordered[^1], null);
                await Task.Delay(300);
                var after = Order();
                var file = c.All.FirstOrDefault(x => !x.IsWeb);
                var relinked = "";
                if (file is not null)
                {
                    await c.RelinkAsync(file, Path.Combine(Path.GetTempPath(), "relinked-demo.mp4"));
                    relinked = $"; relinked {file.Id} -> {App.Lib.Clips.Get(file.Id)?.Path}";
                }
                return $"order {before} -> {after}{relinked}";
            }
            case "clear-dump" when page is DumpVM d:
            {
                var lib = App.Lib;
                var pid = shell.Profile!.Id;
                string State() => $"clips={lib.Catalogs.Cards(pid).Concat(lib.Catalogs.Cards(pid, "playlist")).Sum(k => lib.Clips.ForCatalog(k.Id).Count)} links={lib.Web.ForProfile(pid).Count} "
                                  + $"dump={lib.Web.ForProfile(pid, Core.Models.Shelves.Dump).Count}+{lib.Dump.Files(pid).Count} inbox={lib.Web.ForProfile(pid, Core.Models.Shelves.Inbox).Count} "
                                  + $"filed={lib.Web.ForProfile(pid, Core.Models.Shelves.Filed).Count}";
                var before = State();
                lib.Dump.Unmark(lib.Dump.Files(pid).Select(f => f.Path).ToList());
                var (kept, deleted) = lib.Web.ClearDump(pid);
                await d.ReloadAsync();
                return $"{before} -> {State()} (kept {kept}, deleted {deleted})";
            }
            case "keys":
                _ = Infrastructure.KeySheet.ShowAsync();
                return "";
            case "key-editor":
                _ = Infrastructure.KeyEditor.ShowAsync();
                return "";
            case "backdrop" when page is CatalogVM c:
                c.EditBackdropCommand.Execute(null);
                return "";
            case "fit" when page is CatalogVM c:
                App.Lib.Catalogs.Set(c.Id, "backdrop_opts", Core.Models.Json.Write(new Core.Models.BackdropOptions
                    { Fit = "fit", Height = "xl", Zoom = 100, PosX = 50, TitleAlign = "center", TitleV = "center", Mirror = true }));
                await c.ActivateAsync();
                return "fit, xl, centered title, mirrored";
            case "fieldset" when page is CatalogVM c && c.Catalog is { } k:
            {
                var id = App.Lib.FieldSets.Create(k.ProfileId, "Person", [
                    new() { Key = "name", Label = "Name" }, new() { Key = "born", Label = "Born", Type = "date" },
                    new() { Key = "country", Label = "Country", Type = "choice", Options = ["Norway", "Japan", "Chile"] },
                    new() { Key = "site", Label = "Website", Type = "url" }, new() { Key = "bio", Label = "Biography", Type = "longtext", Wide = true }], isDefault: true);
                App.Lib.Catalogs.Set(c.Id, "field_set_id", id);
                App.Lib.Catalogs.Set(c.Id, "fields", Core.Models.Json.Write(new Dictionary<string, string>
                    { ["name"] = "Example Person", ["born"] = "1970", ["country"] = "Norway", ["site"] = "https://example.com", ["bio"] = "A made-up biography for the demo library. It runs over a few lines so the wide layout shows how long text sits under its label." }));
                await c.ActivateAsync();
                return $"set {id}; {c.Facts.Count} facts, {c.Blocks.Count} blocks shown";
            }
            case "about-tiles" or "about-open" or "about-list" or "about-table" or "about-uncut" or "about-small" or "about-large"
                when page is CatalogVM c && c.Catalog is not null:
            {
                await SeedAbout(c, lengthy: true);
                c.AboutLayout = extra switch { "about-list" => "list", "about-table" => "table", _ => "tiles" };
                c.AboutTileSize = extra switch { "about-small" => "s", "about-large" => "l", _ => "m" };
                c.AboutCut = extra != "about-uncut";
                c.AboutExpanded = extra == "about-open";
                await Task.Delay(400);
                var clamp = FindAll<ClampBox>(Application.Current.MainWindow).FirstOrDefault(b => b.IsVisible);
                var card = clamp is null ? null : FindAncestorNamed(clamp, "aboutCard");
                var cover = clamp?.MatchBottom;
                var gap = card is null || cover is null ? double.NaN
                    : cover.TranslatePoint(new Point(0, cover.ActualHeight), card).Y - card.ActualHeight;
                return $"layout {c.AboutLayout}, tiles {c.AboutTileSize}, cut {c.AboutCut}, open {c.AboutExpanded}; pieces {c.AllPieces.Count} "
                       + $"(spans {string.Join(",", c.AllPieces.Select(r => r.Span))}); clamp limit {clamp?.Limit:0}, overflows {clamp?.Overflows}, "
                       + $"box {clamp?.ActualHeight:0}; card {card?.ActualHeight:0}; cover bottom minus card bottom {gap:0.#}";
            }
            case "about-view-menu" when page is CatalogVM c && c.Catalog is not null:
            {
                await SeedAbout(c, lengthy: true);
                var btn = FindAll<System.Windows.Controls.Button>(Application.Current.MainWindow).FirstOrDefault(b => b.Name == "aboutView" && b.IsVisible);
                btn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(300);
                var text = MenuText(Menus.Last);
                Menus.Last?.SetCurrentValue(System.Windows.Controls.ContextMenu.IsOpenProperty, false);
                return text;
            }
            case "about-card" when page is CatalogVM c && c.Catalog is not null:
                await SeedAbout(c);
                return $"{c.Facts.Count} facts ({string.Join("; ", c.Facts.Select(f => $"{f.Label} = {f.Display}"))}), "
                       + $"{c.Blocks.Count} blocks ({string.Join(", ", c.Blocks.Select(b => b.Label))}); set button: {c.AboutSetLabel}; can split: {c.CanSplit}";
            case "about-edit" when page is CatalogVM c && c.Catalog is not null:
                await SeedAbout(c);
                _ = AboutEditor.EditAsync(c.Id); // the dialog; closed (cancelled) after the shot
                await Task.Delay(300);
                return $"{FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Count(t => t.IsVisible)} boxes";
            case "about-add" when page is CatalogVM c && c.Catalog is not null:
            {
                await SeedAbout(c);
                _ = AboutEditor.AddPieceAsync(c.Id);
                await Task.Delay(300);
                // type as a person would: the kind follows the name until it is chosen by hand
                var boxes = FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Where(t => t.IsVisible).ToList();
                if (boxes.Count == 0) return null;
                boxes[0].Text = "Date of birth";
                await Task.Delay(150);
                var kind = (FindAll<System.Windows.Controls.ComboBox>(Dialogs.Layer).FirstOrDefault()?.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content;
                if (FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Where(t => t.IsVisible).Skip(1).FirstOrDefault() is { } value) value.Text = "12 April 1985";
                await Task.Delay(150);
                return $"kind for “Date of birth”: {kind}";
            }
            case "about-split" when page is CatalogVM c && c.Catalog is not null:
                await SeedAbout(c);
                _ = AboutEditor.SplitAsync(c.Id, () => c.ActivateAsync());
                await Task.Delay(300);
                return $"{AboutSplitter.Parse(c.Description).Pieces.Count} pieces found";
            case "about-split-done" or "about-split-undo" when page is CatalogVM c && c.Catalog is not null:
            {
                // Makes the pieces as the dialog's button would; -undo then presses Undo on the message. Changes the library under --data.
                await SeedAbout(c);
                var before = App.Lib.Catalogs.AboutOf([c.Id]).Single();
                var was = $"{c.Facts.Count} facts, {c.Blocks.Count} blocks, description {c.Description?.Length} chars";
                var done = AboutEditor.SplitAsync(c.Id, () => c.ActivateAsync());
                await Task.Delay(300);
                Dialogs.AcceptTop();
                await done;
                await c.ActivateAsync();
                var now = $"{c.Facts.Count} facts, {c.Blocks.Count} blocks, description {c.Description?.Length} chars";
                var toast = shell.Toasts.LastOrDefault(t => t.HasAction);
                var note = $"before: {was} | after: {now}; new pieces: {string.Join(", ", c.Facts.Concat(c.Blocks).Where(r => r.Own).Select(r => $"{r.Label} ({r.Type})"))} | {toast?.Text}";
                if (extra == "about-split-done") return note;
                if (toast is null) return note + " | no undo";
                await toast.Action!();
                await Task.Delay(200);
                var back = App.Lib.Catalogs.AboutOf([c.Id]).Single();
                return note + $" | undo: {c.Facts.Count} facts, {c.Blocks.Count} blocks; same as before: {back == before}";
            }
            case "about-flow" when page is CatalogVM c && c.Catalog is { } k:
            {
                // The About's dialogs saved as their buttons would, each checked in the library. Changes the library under --data.
                await SeedAbout(c);
                var steps = new List<string>();
                string Own() => string.Join(", ", (App.Lib.Catalogs.Get(c.Id)?.OwnFieldDefs ?? []).Select(d => $"{d.Label}:{d.Type}"));
                string Val(string key) => App.Lib.Catalogs.Get(c.Id)?.FieldValues.GetValueOrDefault(key) ?? "-";
                // 1. Edit: a set piece by name, a new piece, and an own piece emptied (it goes)
                var edit = AboutEditor.EditAsync(c.Id);
                await Task.Delay(300);
                var boxes = FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Where(t => t.IsVisible && t.TemplatedParent is null).ToList();
                if (boxes.FirstOrDefault(t => t.Text == "Green") is { } colour) colour.Text = "";
                boxes.Last().Text = string.Join(Environment.NewLine, "Born: 1 May 1990", "Hair: Brown", "Shoe size: 41");
                Dialogs.AcceptTop();
                var saved = await edit;
                await c.ActivateAsync();
                steps.Add($"edit saved {saved}: born {Val("born")}; own {Own()}; toast {shell.Toasts.LastOrDefault()?.Text}");
                // 2. Add a piece of its own
                var add = AboutEditor.AddPieceAsync(c.Id);
                await Task.Delay(300);
                var addBoxes = FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Where(t => t.IsVisible && t.TemplatedParent is null).ToList();
                addBoxes[0].Text = "Website 2";
                await Task.Delay(100);
                FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).Where(t => t.IsVisible && t.TemplatedParent is null).Skip(1).First().Text = "https://example.org/demo";
                Dialogs.AcceptTop();
                await add;
                await c.ActivateAsync();
                steps.Add($"add: own {Own()}; links {c.Facts.Count(f => f.IsUrl)}");
                // 3. Arrange, unchanged: the same pieces stay
                var arrange = AboutEditor.ArrangeAsync(c.Id);
                await Task.Delay(300);
                Dialogs.AcceptTop();
                await arrange;
                steps.Add($"arrange: own {Own()}");
                // 4. Remove an own piece, then Undo
                var hair = c.Facts.FirstOrDefault(f => f.Label == "Hair");
                if (hair is not null) await c.RemovePiece(hair);
                steps.Add($"remove Hair: own {Own()}; value {Val(hair?.Key ?? "")}");
                if (shell.Toasts.LastOrDefault(t => t.HasAction) is { } undo) { await undo.Action!(); steps.Add($"undo: own {Own()}; value {Val(hair?.Key ?? "")}"); }
                // 5. Save the pieces as a set and use it: the own pieces move into the set
                var save = AboutEditor.SaveAsSetAsync(c.Id);
                await Task.Delay(300);
                Dialogs.AcceptTop();
                await save;
                await c.ActivateAsync();
                var now = App.Lib.Catalogs.Get(c.Id)!;
                var set = now.FieldSetId is long sid ? App.Lib.FieldSets.Get(sid) : null;
                steps.Add($"save as set: catalog uses “{set?.Name}” ({set?.FieldDefs.Count} pieces); own now [{Own()}]; card {c.Facts.Count} facts, {c.Blocks.Count} blocks; set button {c.AboutSetLabel}");
                return string.Join(" | ", steps);
            }
            case "about-menus" when page is CatalogVM c && c.Catalog is not null:
            {
                await SeedAbout(c);
                await Task.Delay(200);
                var notes = new List<string>();
                foreach (var name in new[] { "aboutSet", "aboutMore" })
                {
                    if (Find<System.Windows.Controls.Button>(Application.Current.MainWindow, b => b.Name == name) is not { } b) { notes.Add($"{name}: not found"); continue; }
                    b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
                    await Task.Delay(150);
                    notes.Add($"{name}: {MenuText(Menus.Last)}");
                    if (Menus.Last is { } m) m.IsOpen = false;
                }
                // a piece's own menu, as a right-click on the first fact and on the first block opens it
                foreach (var row in new[] { c.Facts.FirstOrDefault(f => f.IsUrl), c.Blocks.FirstOrDefault() })
                {
                    if (row is null || Find<FrameworkElement>(Application.Current.MainWindow, x => ReferenceEquals(x.DataContext, row) && x is System.Windows.Controls.StackPanel) is not { } cell) continue;
                    cell.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Right)
                        { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent, Source = cell });
                    await Task.Delay(150);
                    notes.Add($"{row.Label}: {MenuText(Menus.Last)}");
                    if (Menus.Last is { } m) m.IsOpen = false;
                }
                return string.Join(" || ", notes);
            }
            case "about-sets" when page is CatalogVM c && c.Catalog is { } k:
                await SeedAbout(c);
                _ = FieldSetManager.ShowAsync(k.ProfileId);
                await Task.Delay(300);
                return $"{App.Lib.FieldSets.ForProfile(k.ProfileId).Count} sets";
            case "about-new-set" when page is CatalogVM c && c.Catalog is { } k:
            {
                _ = FieldSetManager.EditAsync(k.ProfileId, null);
                await Task.Delay(300);
                // "Start from" the Person template, as picking it would
                if (FindAll<System.Windows.Controls.ComboBox>(Dialogs.Layer).FirstOrDefault(x => x.Items.Count == FieldTemplates.All.Length + 1) is not { } from) return null;
                from.SelectedIndex = 1;
                await Task.Delay(200);
                return $"template: {(from.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content}; name box: {FindAll<System.Windows.Controls.TextBox>(Dialogs.Layer).FirstOrDefault()?.Text}";
            }
            case "about-split-all" or "about-split-all-done" or "about-split-all-undo" when page is CatalogVM c && c.Catalog is { } k:
            {
                // Descriptions with "Label: value" lines on four catalogs, then the dialog for all of them; -done presses
                // its button, -undo then presses Undo on the message. Changes the library under --data.
                var ids = await SeedDescriptions(k.ProfileId);
                var before = App.Lib.Catalogs.AboutOf(ids);
                var setsBefore = App.Lib.FieldSets.ForProfile(k.ProfileId).Count;
                var done = AboutEditor.SplitAllAsync(k.ProfileId);
                await Task.Delay(300);
                var ticks = FindAll<System.Windows.Controls.CheckBox>(Dialogs.Layer).Where(x => x.Width == 300).Select(x => $"{(x.IsChecked == true ? "[x]" : "[ ]")} {x.ToolTip}").ToList();
                var note = $"{ids.Count} catalogs seeded; names: {string.Join(", ", ticks)}";
                if (extra == "about-split-all") return note;
                Dialogs.AcceptTop();
                await done;
                await c.ActivateAsync();
                var after = App.Lib.Catalogs.AboutOf(ids);
                var set = App.Lib.FieldSets.ForProfile(k.ProfileId).LastOrDefault();
                var toast = shell.Toasts.LastOrDefault(t => t.HasAction);
                note += $" | {toast?.Text} | sets {setsBefore} -> {App.Lib.FieldSets.ForProfile(k.ProfileId).Count}; new set: {set?.Name} ({string.Join(", ", set?.FieldDefs.Select(d => $"{d.Label}:{d.Type}") ?? [])})"
                        + $" | catalogs on it: {after.Count(a => a.FieldSetId == set?.Id)}; descriptions left: {string.Join(" / ", after.Select(a => a.Description?.Length ?? 0))}";
                if (extra == "about-split-all-done") return note;
                if (toast is null) return note + " | no undo";
                await toast.Action!();
                await Task.Delay(200);
                var back = App.Lib.Catalogs.AboutOf(ids);
                return note + $" | undo: same as before {back.SequenceEqual(before)}; sets now {App.Lib.FieldSets.ForProfile(k.ProfileId).Count}";
            }
            case "web-keys" when page is WebLinksVM w:
            {
                // The shelf keys' work on two Inbox links: across to Web 2 and back, to the Dump, restored; then Undo.
                w.Bucket = Shelves.Inbox;
                await Task.Delay(300);
                var pick = w.Items.Take(2).ToList();
                if (pick.Count == 0) return null;
                string Where() => string.Join("/", pick.Select(p => p.Item.Bucket));
                var steps = new List<string> { $"keys: {Gestures()}", $"start {Where()}" };
                foreach (var act in new[] { "shelf.other", "shelf.other", "shelf.dump", "shelf.other", "shelf.restore" })
                {
                    await w.ShelfKey(act, pick);
                    steps.Add($"{act} -> {Where()}");
                }
                await w.ShelfKey("shelf.other", pick);
                steps.Add($"shelf.other -> {Where()}");
                if (shell.Toasts.LastOrDefault(t => t.HasAction) is { } toast) { await toast.Action!(); steps.Add($"undo -> {Where()}"); }
                await w.ShelfKey("shelf.other", [pick[0]]);
                steps.Add($"one across: {Where()}; Web 2 tab {(w.ShowWeb2 ? "shown" : "hidden")}");
                return string.Join(" | ", steps);
            }
            case "folders-keys" when page is FoldersVM f && f.Selected is not null:
            {
                for (var i = 0; i < 60 && f.AllCount == 0; i++) await Task.Delay(50);
                f.Layout = "list";
                f.Shelf = "all";
                await Task.Delay(300);
                var pick = f.Files.Where(x => x.Shelf == FileShelves.Inbox).Take(2).ToList();
                if (pick.Count == 0) return null;
                string Where() => string.Join("/", pick.Select(p => p.Shelf));
                var steps = new List<string> { $"start {Where()}" };
                foreach (var act in new[] { "shelf.other", "shelf.other", "shelf.other", "shelf.dump", "shelf.other", "shelf.restore" })
                {
                    await f.ShelfKey(act, pick);
                    steps.Add($"{act} -> {Where()}");
                }
                await f.ShelfKey("shelf.other", [pick[0]]);
                await f.ShelfKey("shelf.other", pick);
                steps.Add($"one, then both across -> {Where()}");
                if (shell.Toasts.LastOrDefault(t => t.HasAction) is { } toast) { await toast.Action!(); steps.Add($"undo -> {Where()}"); }
                steps.Add($"marks: {string.Join("/", App.Lib.Dump.MarksOf(pick.Select(p => p.File.Path).ToList()).Select(m => m.Bucket))}");
                return string.Join(" | ", steps);
            }
            case "dump-keys" when page is DumpVM d:
            {
                d.UnfiledOnly = false;
                await Task.Delay(200);
                if (d.View.FirstOrDefault(e => e.IsLink) is not { } link) return null;
                var count = d.View.Count;
                await d.ShelfKey("shelf.dump");
                var hint = shell.Toasts.LastOrDefault()?.Text;
                d.SelectOnly(link);
                await d.ShelfKey("shelf.restore");
                var moved = $"{count} -> {d.View.Count} entries; the link is on {App.Lib.Web.Get(link.Link!.Id)?.Bucket}";
                return $"Ctrl+D here: {hint} | restore: {moved} | {shell.Toasts.LastOrDefault(t => t.HasAction)?.Text}";
            }
            case "viewer" when page is GalleryVM g && g.View.Count > 0:
                g.Open(g.View.FirstOrDefault(v => v.Image.Width > v.Image.Height) ?? g.View[0]);
                return "";
            case "select-images" when page is GalleryVM g && g.View.Count > 1:
                g.SelectOnly(g.View[0]);
                g.Toggle(g.View[1]);
                return "";
            case "select-dump" when page is DumpVM d && d.View.Count > 0:
                d.UnfiledOnly = false;
                d.Layout = "list";
                d.SelectOnly(d.View.FirstOrDefault(e => e.Filed) ?? d.View[0]);
                return "";
            case "grid" when page is DumpVM d:
                d.UnfiledOnly = false;
                d.Layout = "grid";
                return "";
            case "dups" when page is DumpVM d && d.HasDuplicates:
                d.DuplicatesOnly = true;
                return "";
            case "web-strip" when page is WebLinksVM w:
                w.Bucket = Core.Models.Shelves.Dump;
                return "";
            case "scroll-end" or "remove-files" or "seal-pictures":
            {
                await Task.Delay(300); // counts and rows load in the background
                if (Find<System.Windows.Controls.ScrollViewer>(Application.Current.MainWindow, v => ReferenceEquals(v.DataContext, page) && v.ScrollableHeight > 0) is { } sv)
                    sv.ScrollToEnd();
                if (page is not SettingsVM s) return extra == "scroll-end" ? "" : null;
                if (extra == "remove-files") _ = s.RemoveAllFilesCommand.ExecuteAsync(null); // the dialog; closed after the shot
                if (extra == "seal-pictures") _ = s.SealPicturesCommand.ExecuteAsync(null); // the dialog (or "nothing to encrypt")
                await Task.Delay(400);
                return $"{s.FileRefsText} | {s.PicturesText} | {s.SealText}";
            }
            case "web-tiles" when page is WebLinksVM w:
                w.Layout = "grid";
                await Task.Delay(300);
                return $"{w.Items.Count} links, {w.Size} tiles";
            case "gallery-shots" when page is GalleryVM g:
                g.Show = "screenshots";
                for (var i = 0; i < 60 && !g.Shots.IsLoaded; i++) await Task.Delay(50);
                return g.Shots.Summary;
            case "gallery-zoom" when page is GalleryVM g:
                g.Show = "pictures";
                g.Zoom = 1;
                return $"zoom {g.Zoom}: rows {g.RowHeight}px";
            case "shots-zoom" when page is ScreenshotsVM s:
                s.Zoom = 7;
                return $"zoom {s.Zoom}: tiles from {s.TileWidth}px";
            case "folders-tiles" when page is FoldersVM f && f.Selected is { } folder:
            {
                // scan again (files may have been put in the folder under --data), then every shelf as tiles
                await f.ScanCommand.ExecuteAsync(folder);
                for (var i = 0; i < 60 && f.AllCount == 0; i++) await Task.Delay(50);
                f.Shelf = "all";
                f.Sort = "largest"; // files with content first: Windows has thumbnails of those
                f.Layout = "grid";
                await Task.Delay(2500); // Windows' thumbnails come in
                return $"{f.Files.Count} files: inbox {f.InboxCount}, video {f.VideoCount}, video 2 {f.Video2Count}, dump {f.DumpCount}; {f.Size} tiles; {f.Status}";
            }
            case "folders-strip" when page is FoldersVM f && f.Selected is not null:
            {
                for (var i = 0; i < 60 && f.AllCount == 0; i++) await Task.Delay(50);
                f.Layout = "list";
                f.Shelf = "all";
                f.ShowStrip = true;
                await Task.Delay(400);
                if (Find<System.Windows.Controls.ListBox>(Application.Current.MainWindow, l => l.Name == "List" && ReferenceEquals(l.DataContext, f)) is not { } list) return null;
                foreach (var x in f.Files.Where(x => !x.IsImage).Take(3)) list.SelectedItems.Add(x);
                await Task.Delay(1200);
                return $"{f.SelectedCount} selected ({f.AssignNoun}); strip: {f.Assign.Rows.Count} rows, in {f.Membership().Count} catalogs";
            }
            case "folders-moved" when page is FoldersVM f && f.Selected is not null:
            {
                for (var i = 0; i < 60 && f.AllCount == 0; i++) await Task.Delay(50);
                f.Layout = "list";
                f.Shelf = FileShelves.Inbox;
                string Counts() => $"inbox {f.InboxCount}, video {f.VideoCount}, video 2 {f.Video2Count}, dump {f.DumpCount}, shown {f.Files.Count}";
                var before = Counts();
                var pick = f.Files.Take(3).ToList();
                var paths = pick.Select(p => p.File.Path).ToList();
                await f.MoveTo(pick, FileShelves.Video);
                var moved = $"{Counts()}; video marks {App.Lib.Dump.MarksOf(paths).Count(m => m.Bucket == FileShelves.Video)}";
                if (shell.Toasts.LastOrDefault(t => t.HasAction) is { } toast) await toast.Action!();
                var undone = $"{Counts()}; marks {App.Lib.Dump.MarksOf(paths).Count}";
                await f.MoveTo(pick.Take(2).ToList(), FileShelves.Dump);
                await Task.Delay(300);
                return $"before: {before} | 3 to Video: {moved} | undo: {undone} | 2 to the Dump: {Counts()}; the Dump page has {App.Lib.Dump.Files(shell.Profile!.Id).Count} files";
            }
            case "catalog-links" when page is CatalogVM c:
            {
                // links pasted in any text: each once, in order, at the end; a second paste adds nothing; Undo takes them out
                for (var i = 0; i < 60 && c.Catalog is null; i++) await Task.Delay(50);
                var text = "Tonight's list:\n1. https://example.com/watch/harbor-lights\n2) https://example.org/v/night-ferry, then (https://example.net/clip/last-tram).\n"
                           + "Again: https://example.com/watch/harbor-lights";
                var links = Core.Web.LinkParser.Extract(text);
                int Count() => App.Lib.Clips.ForCatalog(c.Id).Count;
                var before = Count();
                await c.AddLinks(links);
                var added = Count();
                var inOrder = App.Lib.Clips.ForCatalog(c.Id).OrderBy(x => x.Position).TakeLast(links.Count).Select(x => x.Url).SequenceEqual(links);
                var undo = shell.Toasts.LastOrDefault(t => t.HasAction);
                await c.AddLinks(links);
                var again = Count();
                if (undo is not null) await undo.Action!();
                var undone = Count();
                await c.AddLinks(links.Take(2).ToList());
                await Task.Delay(300);
                if (Find<System.Windows.Controls.ScrollViewer>(Application.Current.MainWindow, v => ReferenceEquals(v.DataContext, c) && v.ScrollableHeight > 0) is { } sv) sv.ScrollToEnd();
                await Task.Delay(300);
                return $"{links.Count} links in the text; clips {before} -> {added} (in order: {inOrder}); same paste again -> {again}; undo -> {undone}; 2 again -> {Count()}";
            }
            case "clip-hover" when page is CatalogVM c:
            {
                // the catalog with the most screenshots; the picture of a clip with several plays them in turn while hovered
                c = await MostShots(shell, c);
                var main = Application.Current.MainWindow;
                if (Find<CoverView>(main, v => v.DataContext is ClipVM { ShotPaths.Count: > 1 } && v.IsVisible) is not { } cover) return null;
                cover.BringIntoView();
                await Task.Delay(400);
                var still = Fingerprint(cover);
                cover.Playing = true; // as the mouse would
                await Task.Delay(600);
                var one = Fingerprint(cover);
                await Task.Delay(700);
                var two = Fingerprint(cover);
                var n = ((ClipVM)cover.DataContext).ShotPaths.Count;
                return $"{n} screenshots: still {still}, playing {one}, then {two} ({(still != one && one != two ? "plays" : "DOES NOT PLAY")})";
            }
            case "gallery-gif" when page is CatalogVM c:
            {
                // a GIF (--play) added to the gallery: its frames, and its picture playing while hovered
                if (App.Args.Play is not { } gif || !ImageLoader.IsGif(gif) || !File.Exists(gif)) return null;
                for (var i = 0; i < 80 && c.Catalog is null; i++) await Task.Delay(50);
                if (App.Lib.Catalogs.AddImages(c.Id, [gif]).FirstOrDefault()?.Path is not { } src) return null;
                c.GalleryOpen = true;
                await c.ActivateAsync();
                await Task.Delay(500);
                var anim = await ImageLoader.LoadAnimationAsync(src, 320, 180);
                // every frame at its own size, to compare with another decoder: <out>\gif-<name>-NN.png and the delays
                var native = await ImageLoader.LoadAnimationAsync(src, 0, 0);
                if (native is not null && App.Args.DevShot is { } outDir)
                {
                    for (var i = 0; i < native.Frames.Count; i++)
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(native.Frames[i]));
                        using var fs = File.Create(Path.Combine(outDir, $"gif-{Path.GetFileNameWithoutExtension(gif)}-{i:00}.png"));
                        enc.Save(fs);
                    }
                    File.WriteAllText(Path.Combine(outDir, $"gif-{Path.GetFileNameWithoutExtension(gif)}-delays.txt"),
                        string.Join(",", native.Delays.Select(d => d.TotalMilliseconds.ToString(CultureInfo.InvariantCulture))));
                }
                if (Find<CoverView>(Application.Current.MainWindow, v => v.Source == src && v.IsVisible) is not { } cover)
                    return $"{native?.Frames.Count ?? 0} frames; its tile is not on the page";
                cover.BringIntoView();
                await Task.Delay(400);
                var still = Fingerprint(cover);
                cover.Playing = true;
                await Task.Delay(700);
                var one = Fingerprint(cover);
                await Task.Delay(330);
                var two = Fingerprint(cover);
                return $"{anim?.Frames.Count ?? 0} frames over {anim?.Delays.Sum(d => d.TotalMilliseconds) ?? 0:0} ms, {anim?.Frames[0].PixelWidth}x{anim?.Frames[0].PixelHeight}; "
                       + $"still {still}, playing {one}, then {two} ({(still != one && one != two ? "plays" : "DOES NOT PLAY")})";
            }
            case "cover-gif" when page is CatalogVM c:
            {
                // a GIF (--play) made the cover: it plays on the page by itself, and on its Home tile only while pointed at
                if (App.Args.Play is not { } gif || !ImageLoader.IsGif(gif) || !File.Exists(gif)) return null;
                for (var i = 0; i < 80 && c.Catalog is null; i++) await Task.Delay(50);
                if (App.Lib.Catalogs.AddImages(c.Id, [gif]).FirstOrDefault()?.Path is not { } src) return null;
                c.SetCover(src);
                await c.ActivateAsync();
                await Task.Delay(900);
                string Plays(CoverView v, string a, string b) => a != b ? "plays" : "STILL";
                var notes = new List<string>();
                if (Find<CoverView>(Application.Current.MainWindow, v => v.Source == src && v.IsVisible) is { } onPage)
                {
                    var one = Fingerprint(onPage);
                    await Task.Delay(330);
                    notes.Add($"on its page: {Plays(onPage, one, Fingerprint(onPage))} (playing {onPage.Playing})");
                }
                else notes.Add("on its page: no cover shown");
                var id = c.Id;
                shell.NavToCommand.Execute("home");
                await Task.Delay(1200);
                if (Find<CoverView>(Application.Current.MainWindow, v => v.Source == src && v.IsVisible) is { } tile)
                {
                    tile.BringIntoView();
                    await Task.Delay(500);
                    var one = Fingerprint(tile);
                    await Task.Delay(330);
                    notes.Add($"its tile, not pointed at: {Plays(tile, one, Fingerprint(tile))} (playing {tile.Playing})");
                    tile.Playing = true; // as when pointed at
                    await Task.Delay(700);
                    one = Fingerprint(tile);
                    await Task.Delay(330);
                    notes.Add($"pointed at: {Plays(tile, one, Fingerprint(tile))}");
                    tile.Playing = false;
                }
                else notes.Add("its tile is not on Home");
                shell.Go(new CatalogVM(id));
                await Task.Delay(900);
                return string.Join("; ", notes);
            }
            case "catalog-shots" or "catalog-strips" when page is CatalogVM c:
            {
                // the catalog with the most screenshots, scrolled to its Gallery and Screenshots strips
                var best = App.Lib.Clips.ProfileScreenshots(shell.Profile!.Id).Where(s => s.CatalogId is not null)
                    .GroupBy(s => s.CatalogId!.Value).OrderByDescending(x => x.Count()).FirstOrDefault();
                if (best is not null && best.Key != c.Id)
                {
                    c = new CatalogVM(best.Key);
                    shell.Go(c);
                }
                for (var i = 0; i < 80 && !(c.Catalog is not null && c.Shots.IsLoaded); i++) await Task.Delay(50);
                if (extra == "catalog-strips") (c.GalleryOpen, c.ShotsOpen) = (false, true); // the other way round from the start
                await Task.Delay(400);
                var main = Application.Current.MainWindow;
                if (Find<System.Windows.Controls.ContentPresenter>(main, cp => cp.Content is PageRow { Kind: "gallery" } r && ReferenceEquals(r.Page, c)) is { } row
                    && Find<System.Windows.Controls.ScrollViewer>(main, v => ReferenceEquals(v.DataContext, c) && v.ScrollableHeight > 0) is { } sv)
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + row.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 8);
                return $"{c.Shots.Count} screenshots ({(c.ShotsOpen ? "open" : "closed")}), {c.Gallery.Count} pictures ({(c.GalleryOpen ? "open" : "closed")}), strip zoom {c.StripZoom}";
            }
            case "home-counts" when page is HomeVM h:
            {
                foreach (var range in new[] { "5-9", "10-24", "1-4", "25-49" })
                {
                    h.ClipCount = range;
                    await Task.Delay(200);
                    if (h.Tiles.Count > 1) break;
                }
                h.Sort = "fewitems";
                await Task.Delay(200);
                return $"clips {h.ClipCount}: {h.Tiles.Count} catalogs";
            }
            case "save-section" when page is SettingsVM:
            {
                // the Saving videos section at the top of the window
                await Task.Delay(300);
                var main = Application.Current.MainWindow;
                if (Find<System.Windows.Controls.TextBlock>(main, t => t.Text == "Saving videos") is { } title
                    && Find<System.Windows.Controls.ScrollViewer>(main, v => ReferenceEquals(v.DataContext, page) && v.ScrollableHeight > 0) is { } sv)
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + title.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 40);
                return "";
            }
            case "store-rows" or "store-move" or "store-hide" or "store-done" when page is SettingsVM s:
            {
                var report = "";
                if (extra == "store-done" && shell.Profile is { } prof)
                {
                    // the demo comics moved into the library and every name hidden, as the two buttons do (on the library under --data)
                    await SeedComics(prof.Id);
                    var lib = App.Lib;
                    var moved = await Task.Run(() => lib.ChapterFiles.MoveIn(paths =>
                    {
                        foreach (var f in paths) if (File.Exists(f)) File.Delete(f);
                        return paths.Where(f => !File.Exists(f)).ToList();
                    }));
                    var hid = await Task.Run(() => lib.Store.HideAll());
                    report = $"moved {moved.Moved} ({moved.Bytes:N0} bytes), missing {moved.Missing}, failed {moved.Failed}, removed {moved.Removed}, kept {moved.Kept}"
                             + $"{(moved.Errors.Count > 0 ? " [" + string.Join("; ", moved.Errors) + "]" : "")} · hid {hid.Renamed}, already {hid.Already}, "
                             + $"missing {hid.Missing}, failed {hid.Failed}, thumbs {hid.Thumbs}, folders {hid.Folders}{(hid.Errors.Count > 0 ? " [" + string.Join("; ", hid.Errors) + "]" : "")} · ";
                    await s.ActivateAsync();
                }
                await Task.Delay(400);
                var main = Application.Current.MainWindow;
                if (Find<System.Windows.Controls.TextBlock>(main, t => t.Text == "Storage") is { } title
                    && Find<System.Windows.Controls.ScrollViewer>(main, v => ReferenceEquals(v.DataContext, page) && v.ScrollableHeight > 0) is { } sv)
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + title.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 40);
                if (extra == "store-move") _ = s.MoveComicsCommand.ExecuteAsync(null); // the dialog; closed (cancelled) after the shot
                if (extra == "store-hide") _ = s.HideNamesCommand.ExecuteAsync(null);
                await Task.Delay(700);
                return $"{report}{s.ComicsText} | {s.NamesText} | {s.StorageText}";
            }
            case "maint" or "maint-missing" when page is SettingsVM s:
            {
                await Task.Delay(300);
                var main = Application.Current.MainWindow;
                if (Find<System.Windows.Controls.TextBlock>(main, t => t.Text == "Maintenance") is { } title
                    && Find<System.Windows.Controls.ScrollViewer>(main, v => ReferenceEquals(v.DataContext, page) && v.ScrollableHeight > 0) is { } sv)
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + title.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 40);
                if (extra == "maint-missing")
                {
                    _ = s.CleanMissingCommand.ExecuteAsync(null); // the dialog; closed (cancelled) after the shot
                    await Task.Delay(800);
                }
                return s.MissingText;
            }
            case "dump-delete" when page is DumpVM d:
            {
                d.UnfiledOnly = false;
                await Task.Delay(200);
                if (d.View.FirstOrDefault(e => e.IsFile) is not { } f) return null;
                d.SelectOnly(f);
                _ = d.RemoveAsync([f]); // the dialog; closed (cancelled) after the shot
                await Task.Delay(300);
                return "";
            }
            case "dump-deleted" when page is DumpVM d:
            {
                // Deletes (from the library only) a Dump file that clips play, confirming the dialog: the library is
                // copied first, and the toast says so. Changes the library under --data.
                d.UnfiledOnly = false;
                await Task.Delay(200);
                if (d.View.FirstOrDefault(e => e.IsFile && App.Lib.FileRefs.ClipsUsing([e.File!.Path]) > 0) is not { } f) return null;
                int Copies() => Directory.Exists(App.Lib.Paths.BackupsDir) ? Directory.GetFiles(App.Lib.Paths.BackupsDir).Length : 0;
                var before = Copies();
                var clips = App.Lib.FileRefs.ClipsUsing([f.File!.Path]);
                var done = d.RemoveAsync([f]);
                await Task.Delay(400);
                Infrastructure.Dialogs.AcceptTop();
                await done;
                await Task.Delay(300);
                return $"{clips} clip(s) went; copies of the library: {before} -> {Copies()}; " +
                       $"the file {(File.Exists(f.File.Path) ? "is still on disk" : "is gone from disk")}";
            }
            case "tags-shown" or "tag-filter" when page is CatalogVM c:
            {
                for (var i = 0; i < 60 && c.Catalog is null; i++) await Task.Delay(50);
                var note = $"{c.ClipTagChips.Count} tag chips ({string.Join(", ", c.ClipTagChips.Select(x => $"{x.Label} {x.Count}"))}), {c.All.Count(x => x.HasTags)} of {c.All.Count} clips tagged";
                if (extra == "tag-filter" && c.ClipTagChips.FirstOrDefault() is { } chip)
                {
                    var shown = c.ShowTag(chip.Label);
                    note += $"; only “{chip.Label}”: {shown} shown, all have it: {c.FlatClips.All(x => x.Tags.Contains(chip.Label, StringComparer.OrdinalIgnoreCase))}";
                }
                await Task.Delay(300);
                if (Find<CatalogView>(Application.Current.MainWindow, _ => true) is { } view && Behave.FindScroll(view.List) is { } sv
                    && view.List.Items.OfType<PageRow>().FirstOrDefault(r => r.Kind == "toolbar") is { } bar
                    && view.List.ItemContainerGenerator.ContainerFromItem(bar) is FrameworkElement row)
                    sv.ScrollToVerticalOffset(sv.VerticalOffset + row.TransformToAncestor(sv).Transform(new Point(0, 0)).Y - 8);
                return note;
            }
            case "edit-tags" when page is CatalogVM c && c.All.FirstOrDefault(x => x.HasTags) is { } tagged:
                _ = c.EditClip(tagged);
                await Task.Delay(400);
                return $"editing “{tagged.Title}”: {string.Join(", ", tagged.Tags)}; {c.TagSuggestions.Count} tags to suggest";
            case "tag-bulk" when page is CatalogVM c && c.All.Count >= 3:
            {
                var sel = c.All.Take(3).ToList();
                c.SelectMode = true;
                foreach (var x in sel) x.IsSelected = true;
                c.UpdateSelection();
                var tag = sel.SelectMany(x => x.Tags).FirstOrDefault() ?? "";
                int Has() => sel.Count(x => x.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
                var before = Has();
                c.UntagClips(sel, tag);
                var after = Has();
                var toast = shell.Toasts.LastOrDefault(x => x.HasAction);
                if (toast is not null) await shell.RunToastActionCommand.ExecuteAsync(toast);
                await Task.Delay(200);
                var note = $"“{tag}” on {before} of 3, taken off: {after}, after Undo: {Has()}";
                _ = c.TagClips(sel); // the Add tags dialog, for the picture
                await Task.Delay(400);
                return note;
            }
            case "tag-home" when page is CatalogVM c && c.Tags.FirstOrDefault() is { } ctag:
            {
                var home = new HomeVM("catalog");
                home.ShowTag(ctag);
                shell.Go(home);
                for (var i = 0; i < 60 && home.TagChips.Count == 0; i++) await Task.Delay(50);
                await Task.Delay(300);
                return $"catalogs tagged “{ctag}”: {home.Tiles.Count} (all tagged: {home.Tiles.All(t => t.Tags.Contains(ctag, StringComparer.OrdinalIgnoreCase))}); chip on: {home.TagChips.FirstOrDefault(x => x.Label == ctag)?.IsChecked}";
            }
            case "freeze-top" or "freeze-top-start" when page is CatalogVM c:
            {
                c.FreezeTop = true;
                Prefs.Set("catalog.freeze", false); // this page only: the next shots open as before
                await Task.Delay(500);
                if (Find<CatalogView>(Application.Current.MainWindow, _ => true) is not { } view || Behave.FindScroll(view.List) is not { } sv) return "no list";
                if (extra == "freeze-top") sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, 600)); // -start: the cards under the About come first
                await Task.Delay(400);
                return $"frozen top {view.FrozenBox.ActualHeight:0} px (shown {view.FrozenBox.IsVisible}), list at {sv.VerticalOffset:0} of {sv.ScrollableHeight:0}, " +
                       $"header still in the list: {view.List.Items.OfType<PageRow>().Any(r => r.Kind == "header")}";
            }
            case "nav-place" when page is HomeVM h:
            {
                // where each page opens: a new one at the top (even after a page of its kind), one shown again with
                // Back where it was left
                var ids = h.Tiles.Select(t => t.Id).Take(2).ToList();
                if (ids.Count < 2) return "needs two catalogs";
                static System.Windows.Controls.ScrollViewer? Scroll<TView>() where TView : FrameworkElement =>
                    Find<TView>(Application.Current.MainWindow, _ => true) is { } v && v.FindName("List") is System.Windows.Controls.ItemsControl list ? Behave.FindScroll(list) : null;
                async Task<double> At<TView>(double? scrollTo = null) where TView : FrameworkElement
                {
                    await Task.Delay(900);
                    if (Scroll<TView>() is not { } sv) return -1;
                    if (scrollTo is { } y) { sv.ScrollToVerticalOffset(Math.Min(y, sv.ScrollableHeight)); await Task.Delay(400); }
                    return Math.Round(sv.VerticalOffset);
                }
                var log = new List<string> { $"Catalogs scrolled to {await At<HomeView>(400)}" };
                ShellVM.Instance.Go(new CatalogVM(ids[0]));
                log.Add($"catalog A opens at {await At<CatalogView>()}");
                log.Add($"A scrolled to {await At<CatalogView>(700)}");
                ShellVM.Instance.Go(new CatalogVM(ids[1]));
                log.Add($"catalog B opens at {await At<CatalogView>()}");
                ShellVM.Instance.BackCommand.Execute(null);
                log.Add($"Back: A at {await At<CatalogView>()}");
                ShellVM.Instance.BackCommand.Execute(null);
                log.Add($"Back: Catalogs at {await At<HomeView>()}");
                ShellVM.Instance.NavToCommand.Execute("playlists");
                log.Add($"Playlists open at {await At<HomeView>()}");
                return string.Join(", ", log);
            }
            case "freeze-filters" when page is HomeVM h:
            {
                h.FreezeFilters = true;
                Prefs.Set("freeze", false);
                await Task.Delay(500);
                if (Find<HomeView>(Application.Current.MainWindow, _ => true) is not { } view || Behave.FindScroll(view.List) is not { } sv) return "no list";
                sv.ScrollToEnd();
                await Task.Delay(400);
                return $"frozen filters {view.FrozenBox.ActualHeight:0} px (shown {view.FrozenBox.IsVisible}), list at {sv.VerticalOffset:0} of {sv.ScrollableHeight:0}, " +
                       $"filters still in the list: {view.List.Items.OfType<PageRow>().Any(r => r.Kind == "filters")}";
            }
            case "clear-continue" when page is HomeVM h && h.ContinueClips.Count > 0:
            {
                var before = h.ContinueClips.Count;
                await h.HideContinue();
                var note = $"continue {before} -> {h.ContinueClips.Count}; toast: {shell.Toasts.LastOrDefault()?.Text}";
                if (shell.Toasts.LastOrDefault(x => x.HasAction) is not { } toast) return note + "; no undo";
                await shell.RunToastActionCommand.ExecuteAsync(toast);
                await Task.Delay(300);
                var back = h.ContinueClips.Count;
                await h.HideContinue(); // leave it cleared for the picture
                return note + $"; after undo {back}; cleared again {h.ContinueClips.Count}";
            }
        }
        return null;
    }

    /// <summary>
    /// A synthetic About on the catalog: the Person set (made from its template if the profile has none) with values,
    /// two pieces of its own, and a description with prose, "Label: value" lines and a "Heading:" section.
    /// </summary>
    private static async Task<long> SeedAbout(CatalogVM c, bool lengthy = false)
    {
        var lib = App.Lib;
        var k = c.Catalog!;
        var setId = lib.FieldSets.ForProfile(k.ProfileId).FirstOrDefault(s => s.Name == "Person")?.Id
                    ?? lib.FieldSets.Create(k.ProfileId, "Person", FieldTemplates.Copy("Person"));
        var values = new Dictionary<string, string>
        {
            ["aka"] = "The Example", ["born"] = "12 April 1985", ["birthplace"] = "Bergen", ["country"] = "Norway", ["height"] = "1.75 m",
            ["active"] = "2005–present", ["website"] = "https://example.com/profile",
            ["biography"] = """
                A made-up biography for the demo library. It runs over a few lines so the block shows how long text sits under its heading.
                Nothing here is about a real person: every value on this card is invented for screenshots.
                """,
            ["nickname"] = "Demo", ["favourite_colour"] = "Green",
        };
        List<FieldDef> own = [new() { Key = "nickname", Label = "Nickname" }, new() { Key = "favourite_colour", Label = "Favourite colour" }];
        if (lengthy)
        {
            // as long as a real About gets: a long list of names, a block of short lines, and paragraphs of biography
            values["aka"] = "The Example · Exemplar · Demo Person · Sample Name · Placeholder · Test Subject · Specimen · Model A · Model B · Stand-in · Figure Eight";
            values["details"] = "Hair: Brown\nEyes: Green\nShoe size: 41\nHobbies: Climbing, chess\nLanguages: Norwegian, English\nFavourite food: Pancakes\nPets: One cat\nInstrument: Piano";
            values["biography"] = string.Join("\n\n", Enumerable.Range(1, 4).Select(i =>
                $"Part {i} of an invented biography for the demo library. It runs on for a while so the About has more to show than the cover is tall, " +
                "and nothing in it is about a real person: every value on this card is made up for screenshots."));
            own.Add(new FieldDef { Key = "details", Label = "Details", Type = "longtext" });
        }
        lib.Catalogs.SetAbout([new Core.Data.AboutState
        {
            Id = c.Id, FieldSetId = setId, Fields = Json.Write(values), OwnFields = Json.Write(own),
            Description = """
                An invented catalog for the demo library: this prose stays as the description.

                Shoe size: 41
                Eye colour: Green
                Hobbies: Climbing, chess

                Career:
                Started in 2005 as a demo.
                Moved on in 2010 to bigger demos.
                """,
        }]);
        await c.ActivateAsync();
        return setId;
    }

    private static FrameworkElement? FindAncestorNamed(DependencyObject d, string name)
    {
        for (var p = System.Windows.Media.VisualTreeHelper.GetParent(d); p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
            if (p is FrameworkElement fe && fe.Name == name) return fe;
        return null;
    }

    /// <summary>Synthetic descriptions with "Label: value" lines on the profile's first four catalogs (no set of their own).</summary>
    private static async Task<List<long>> SeedDescriptions(long profileId)
    {
        var lib = App.Lib;
        var ids = lib.Catalogs.Cards(profileId).Select(k => k.Id).Take(4).ToList();
        string[] texts =
        [
            """
            Born: 3 March 1990
            Country: Japan
            Height: 1.62 m

            Some invented prose stays below the facts.
            """,
            """
            Born: 21.07.1978
            Country: Chile
            Height: 1.80 m
            Shoe size: 44
            """,
            """
            Country: Norway
            Born: 1995

            Biography:
            An invented life story, in two lines.
            It goes on here.
            """,
            """
            Height: 1.70 m
            Born: May 5, 1988
            """,
        ];
        var states = lib.Catalogs.AboutOf(ids);
        lib.Catalogs.SetAbout(states.Select((s, i) => s with { Description = texts[i % texts.Length], FieldSetId = null, OwnFields = "[]", Fields = "{}" }).ToList());
        await Task.CompletedTask;
        return ids;
    }

    private static string Gestures() =>
        string.Join(", ", new[] { "shelf.dump", "shelf.other", "shelf.restore" }.Select(id => $"{id}={KeyMap.Get(id)}"))
        + $"; Ctrl+M matches {KeyMap.Gesture(System.Windows.Input.Key.M, System.Windows.Input.ModifierKeys.Control) == KeyMap.Get("shelf.other")}"
        + $", Ctrl+Shift+D matches {KeyMap.Gesture(System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift) == KeyMap.Get("shelf.restore")}";

    /// <summary>What a menu offers: "Header [keys] ✓ | …".</summary>
    private static string MenuText(System.Windows.Controls.ContextMenu? m) => m is null ? "no menu" :
        string.Join(" | ", m.Items.OfType<System.Windows.Controls.MenuItem>()
            .Select(i => $"{i.Header}{(i.InputGestureText is { Length: > 0 } g ? $" [{g}]" : "")}{(i.IsChecked ? " ✓" : "")}"));

    private static List<T> FindAll<T>(DependencyObject? root) where T : DependencyObject
    {
        var found = new List<T>();
        void Walk(DependencyObject d)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is T t) found.Add(t);
                Walk(child);
            }
        }
        if (root is not null) Walk(root);
        return found;
    }

    private static T? Find<T>(DependencyObject? root, Func<T, bool> match) where T : DependencyObject
    {
        if (root is null) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && match(t)) return t;
            if (Find(child, match) is { } found) return found;
        }
        return null;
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

    /// <summary>The catalog with the most screenshots (opened when it isn't the one shown), loaded.</summary>
    private static async Task<CatalogVM> MostShots(ShellVM shell, CatalogVM c)
    {
        var best = App.Lib.Clips.ProfileScreenshots(shell.Profile!.Id).Where(s => s.CatalogId is not null)
            .GroupBy(s => s.CatalogId!.Value).OrderByDescending(x => x.Count()).FirstOrDefault();
        if (best is not null && best.Key != c.Id)
        {
            c = new CatalogVM(best.Key);
            shell.Go(c);
        }
        for (var i = 0; i < 80 && !(c.Catalog is not null && c.Shots.IsLoaded); i++) await Task.Delay(50);
        await Task.Delay(400);
        return c;
    }

    /// <summary>A short hash of what an element shows now (to tell whether a picture changed).</summary>
    private static string Fingerprint(FrameworkElement e)
    {
        int w = Math.Max(1, (int)Math.Ceiling(e.ActualWidth)), h = Math.Max(1, (int)Math.Ceiling(e.ActualHeight));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(e);
        var px = new byte[w * h * 4];
        rtb.CopyPixels(px, w * 4, 0);
        var hash = 2166136261u;
        foreach (var b in px) hash = (hash ^ b) * 16777619u;
        return hash.ToString("x8");
    }

    /// <summary>
    /// Rankings with In the cards on: with <c>--play &lt;video file&gt;</c> the battle's first two clips are relinked to
    /// it (the library under --data changes) and both play in their cards for <c>--wait</c> seconds, the second heard
    /// (a dev run mutes them all). The log gives each card's video, a screenshot taken in the first card (saved on its
    /// clip), and Stop them. The picture draws each card's frame, as its browser captures it, over the window.
    /// </summary>
    private static async Task<string> InCardShot(ShellWindow shell, StartupArgs args, string file, string theme)
    {
        if (args.Play is not { Length: > 0 } target || !File.Exists(target)) return "skip rankings-incard: give --play <video file>";
        if (!await Navigate(ShellVM.Instance, "rankings")) return "skip rankings-incard: nothing to show";
        ThemeManager.Apply(theme);
        await Settle(shell);
        if (ShellVM.Instance.Page is not RankingsVM r) return "fail rankings-incard: no rankings page";
        r.Size = "4";
        // file clips only: a link clip would be looked up on its site (dev runs stay off real sites)
        var files = new List<BattleCardVM>();
        for (var i = 0; i < 8 && files.Count < 3; i++)
        {
            await r.Draw();
            await Settle(shell);
            files = r.Cards.Where(c => !c.Clip.IsWeb).ToList();
        }
        if (files.Count < 2) return "skip rankings-incard: no draw with 2 file clips";
        var path = Path.GetFullPath(target);
        foreach (var card in files.Take(2))
        {
            App.Lib.Clips.Relink(card.Clip.Id, path);
            if (App.Lib.Clips.Get(card.Clip.Id) is { } fresh) card.Clip.Reload(fresh);
        }
        r.InCard = true;
        Prefs.Set("rank.incard", false); // this run only
        files[0].IsPlaying = true;
        await Task.Delay(800);
        files[1].IsPlaying = true; // started last: the one heard
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(4, args.Wait)));
        await Settle(shell);
        var notes = new List<string>();
        foreach (var p in InlinePlayer.DevActive.ToList()) notes.Add($"{p.Item?.Title}: {await p.DevStateAsync()} heard={p.DevHeard}");
        var frames = new List<(Rect, BitmapSource)>();
        foreach (var p in InlinePlayer.DevActive.ToList())
            if (await p.DevCaptureAsync() is { } bmp && shell.Content is Visual root)
                frames.Add((p.TransformToAncestor(root).TransformBounds(new Rect(0, 0, p.ActualWidth, p.ActualHeight)), bmp));
        Save(shell, file, frames);

        var first = files[0].Clip;
        var shotsBefore = first.ShotCount;
        InlinePlayer.DevActive.FirstOrDefault(p => ReferenceEquals(p.Item, first))?.DevShot();
        for (var i = 0; i < 40 && first.ShotCount == shotsBefore; i++) await Task.Delay(100);
        notes.Add($"screenshot in card 1: {shotsBefore} -> {first.ShotCount}; toast: {ShellVM.Instance.Toasts.LastOrDefault()?.Text}");
        if (files.Count > 2)
        {
            // a frame with no video (here a missing file) shows a message: its bar keeps Stop only, and takes no screenshot
            var gone = files[2];
            App.Lib.Clips.Relink(gone.Clip.Id, Path.Combine(Path.GetDirectoryName(path)!, "gone-" + Guid.NewGuid().ToString("N")[..8] + ".mp4"));
            if (App.Lib.Clips.Get(gone.Clip.Id) is { } fresh) gone.Clip.Reload(fresh);
            gone.IsPlaying = true;
            await Task.Delay(1500);
            if (InlinePlayer.DevActive.FirstOrDefault(p => ReferenceEquals(p.Item, gone.Clip)) is { } p)
            {
                var before = gone.Clip.ShotCount;
                p.DevShot();
                await Task.Delay(800);
                notes.Add($"missing file: {await p.DevStateAsync()}; bar buttons {p.DevBarButtons}; screenshot {before} -> {gone.Clip.ShotCount}");
            }
        }
        r.StopAll();
        await Task.Delay(300);
        notes.Add($"after Stop them: {InlinePlayer.DevActive.Count} playing, cards playing {r.Cards.Count(c => c.IsPlaying)}");
        r.InCard = false;
        return $"ok   {file} | " + string.Join(" | ", notes);
    }

    /// <summary>
    /// tournaments-incard: an 8-clip tournament starts; the match's two clips are relinked to <c>--play</c> and play in
    /// their cards (Play both here, clip 1 heard). Logged: each card's state, that ← pressed in a playing card doesn't
    /// pick (the video keeps its keys), and that 2 posted back by the page does pick, which stops the cards.
    /// </summary>
    private static async Task<string> MatchInCardShot(ShellWindow shell, StartupArgs args, string file, string theme)
    {
        if (args.Play is not { Length: > 0 } target || !File.Exists(target)) return "skip tournaments-incard: give --play <video file>";
        if (!await Navigate(ShellVM.Instance, "tournaments")) return "skip tournaments-incard: nothing to show";
        ThemeManager.Apply(theme);
        await Settle(shell);
        if (ShellVM.Instance.Page is not TournamentsVM t) return "fail tournaments-incard: no tournaments page";
        for (var i = 0; i < 100 && !(t.IsLoaded && t.Pool is not null); i++) await Task.Delay(50);
        t.Mode = "single";
        t.Size = "8";
        t.Tab = "new";
        await t.StartCommand.ExecuteAsync(null);
        await Settle(shell);
        // a match of two file clips: a link clip would be looked up on its site (dev runs stay off real sites)
        for (var i = 0; i < 8 && !(t.SideA?.Clip is { IsWeb: false } && t.SideB?.Clip is { IsWeb: false }); i++) t.NextMatchCommand.Execute(null);
        if (t.SideA?.Clip is not { IsWeb: false } a || t.SideB?.Clip is not { IsWeb: false } b) return "skip tournaments-incard: no match of two file clips";
        var path = Path.GetFullPath(target);
        foreach (var c in new[] { a, b })
        {
            App.Lib.Clips.Relink(c.Id, path);
            if (App.Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        }
        t.InCard = true;
        Prefs.Set("tourn.incard", false); // this run only
        t.PlayBothHereCommand.Execute(null);
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(4, args.Wait)));
        await Settle(shell);
        var notes = new List<string>();
        foreach (var p in InlinePlayer.DevActive.ToList()) notes.Add($"{p.Item?.Title}: {await p.DevStateAsync()} heard={p.DevHeard}");
        var frames = new List<(Rect, BitmapSource)>();
        foreach (var p in InlinePlayer.DevActive.ToList())
            if (await p.DevCaptureAsync() is { } bmp && shell.Content is Visual root)
                frames.Add((p.TransformToAncestor(root).TransformBounds(new Rect(0, 0, p.ActualWidth, p.ActualHeight)), bmp));
        Save(shell, file, frames);

        var done = t.Done;
        var card = InlinePlayer.DevActive.FirstOrDefault();
        card?.DevKey(System.Windows.Input.Key.Left);
        await Task.Delay(500);
        notes.Add($"← in a playing card: matches played {done} -> {t.Done}, playing {InlinePlayer.DevActive.Count}");
        card?.DevPostedKey("2");
        for (var i = 0; i < 40 && t.Done == done; i++) await Task.Delay(100);
        await Task.Delay(300);
        notes.Add($"2 from the page: matches played {done} -> {t.Done}, playing {InlinePlayer.DevActive.Count}, any playing {t.AnyPlaying}");
        t.InCard = false;
        return $"ok   {file} | " + string.Join(" | ", notes);
    }

    /// <summary>Catalogs of the open profile with no link clips (dev runs stay off real sites).</summary>
    private static List<CatalogCard> FileOnlyCatalogs()
    {
        var lib = App.Lib;
        return ShellVM.Instance.Profile is not { } p ? []
            : lib.Catalogs.Cards(p.Id).Where(c => c.ItemCount > 0 && lib.Clips.ForCatalog(c.Id).All(x => x.WebItemId is null)).OrderByDescending(c => c.ItemCount).ToList();
    }

    /// <summary>The titles in the Play together tiles, and the tiles' pick buttons (shown ones).</summary>
    private static async Task<(string[] Titles, string Wins)> GridTiles(GridWindow gw)
    {
        var json = await gw.DevEval("""
            JSON.stringify([...document.querySelectorAll('.tile')].filter(t => !t.classList.contains('empty')).map(t => [
              t.querySelector('.title b').textContent,
              getComputedStyle(t.querySelector('.win')).display === 'none' ? '' : t.querySelector('.win').textContent]))
            """);
        var rows = JsonSerializer.Deserialize<string>(json) is { } inner ? JsonSerializer.Deserialize<string[][]>(inner) ?? [] : [];
        return (rows.Select(r => r[0]).ToArray(), string.Join(",", rows.Select(r => r[1].Length == 0 ? "-" : r[1].Trim())));
    }

    private static async Task<bool> Until(Func<bool> done, int ms = 6000)
    {
        for (var i = 0; i < ms / 100 && !done(); i++) await Task.Delay(100);
        return done();
    }

    /// <summary>
    /// rankings-together: Rankings › Side by side, on a catalog with no links (a link would be looked up on its site).
    /// Every tile has a Pick button; a pick on tile 2 counts and the next battle loads in the tiles; Skip these (the
    /// window's bar) and a pick on the page reach the window too. Saved: the window with its pick buttons. With
    /// <c>--play &lt;video file&gt;</c> the first battle plays it.
    /// </summary>
    private static async Task<string> RankingsTogetherShot(ShellWindow shell, StartupArgs args, string file, string theme)
    {
        if (!await Navigate(ShellVM.Instance, "rankings")) return "skip rankings-together: nothing to show";
        ThemeManager.Apply(theme);
        await Settle(shell);
        if (ShellVM.Instance.Page is not RankingsVM r) return "fail rankings-together: no rankings page";
        if (FileOnlyCatalogs().FirstOrDefault(c => c.ItemCount >= 4) is not { } scope) return "skip rankings-together: no catalog without links";
        r.Mode = "ranked";
        r.Size = "2";
        r.Scope = scope.Id;
        await r.Draw();
        await Settle(shell);
        if (r.Cards.Count < 2) return "skip rankings-together: fewer than 2 clips";
        if (args.Play is { Length: > 0 } target && File.Exists(target))
            foreach (var card in r.Cards)
            {
                App.Lib.Clips.Relink(card.Clip.Id, Path.GetFullPath(target));
                if (App.Lib.Clips.Get(card.Clip.Id) is { } fresh) card.Clip.Reload(fresh);
            }
        r.WatchTogether();
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(3, args.Wait)));
        if (GridWindow.Instance is not { } gw) return "fail rankings-together: no window";
        var notes = new List<string>();
        string Page() => string.Join(" vs ", r.CardClips.Select(c => c.Title));
        async Task<string> Tiles(string what)
        {
            var (titles, wins) = await GridTiles(gw);
            return $"{what}: tiles {string.Join(" vs ", titles)} [{wins}] (same as the page: {string.Join(" vs ", titles) == Page()})";
        }
        try
        {
            notes.Add($"{scope.Name}: {gw.DevBar}");
            notes.Add(await Tiles("opened"));
            gw.DevPin(1); // tile 2's bar, as on hover: its name clears the number and the pick button
            await Task.Delay(300);
            notes.Add(await gw.DevCaptureAsync(file));
            gw.DevPin(-1);

            var voted = r.Voted;
            var second = r.CardClips[1].Title;
            await gw.DevEval("document.querySelectorAll('.tile')[1].querySelector('.win').click(), 'clicked'");
            await Until(() => r.Voted > voted);
            await Task.Delay(1200);
            notes.Add($"Pick on tile 2 (\"{second}\"): voted {voted} -> {r.Voted}; " + await Tiles("next battle") + $"; waiting: {await gw.DevEval("document.body.classList.contains('busy')")}");

            var before = Page();
            gw.DevSkip();
            await Until(() => Page() != before);
            await Task.Delay(1200);
            notes.Add(await Tiles("Skip these"));

            voted = r.Voted;
            r.PickNumber(1);
            await Until(() => r.Voted > voted);
            await Task.Delay(1200);
            notes.Add($"pick on the page: voted {voted} -> {r.Voted}; " + await Tiles("window"));
            notes.Add(gw.DevBar);
        }
        finally { gw.Close(); }
        return $"ok   {file} | " + string.Join(" | ", notes);
    }

    /// <summary>
    /// tournaments-together: an 8-clip tournament of catalogs with no links, played in Side by side to the end: the
    /// tiles' Wins buttons decide every match and the next one loads; Another match (the bar) shows another ready one.
    /// At the end the window keeps its tiles without pick buttons. Saved: the window at the first match.
    /// </summary>
    private static async Task<string> TournamentTogetherShot(ShellWindow shell, StartupArgs args, string file, string theme)
    {
        if (!await Navigate(ShellVM.Instance, "tournaments")) return "skip tournaments-together: nothing to show";
        ThemeManager.Apply(theme);
        await Settle(shell);
        if (ShellVM.Instance.Page is not TournamentsVM t) return "fail tournaments-together: no tournaments page";
        await Until(() => t.IsLoaded && t.Pool is not null);
        var files = FileOnlyCatalogs().Select(c => c.Id).ToHashSet();
        t.Tab = "new";
        t.Mode = "single";
        t.Size = "8";
        t.Scope = "catalogs";
        foreach (var c in t.Catalogs) c.IsChecked = files.Contains(c.Id);
        await Until(() => t.Pool is >= 8);
        if (t.Pool is not >= 8) return $"skip tournaments-together: {t.Pool} clips without links";
        await t.StartCommand.ExecuteAsync(null);
        await Settle(shell);
        if (t.SideA?.Clip is not { } a || t.SideB?.Clip is not { } b) return "skip tournaments-together: no match";
        if (args.Play is { Length: > 0 } target && File.Exists(target))
            foreach (var c in new[] { a, b })
            {
                App.Lib.Clips.Relink(c.Id, Path.GetFullPath(target));
                if (App.Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
            }
        t.WatchTogether();
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(3, args.Wait)));
        if (GridWindow.Instance is not { } gw) return "fail tournaments-together: no window";
        var notes = new List<string>();
        string Page() => string.Join(" vs ", t.MatchClips.Select(c => c.Title));
        try
        {
            var (titles, wins) = await GridTiles(gw);
            notes.Add($"{gw.DevBar} | tiles {string.Join(" vs ", titles)} [{wins}] (same as the page: {string.Join(" vs ", titles) == Page()})");
            notes.Add(await gw.DevCaptureAsync(file));

            var shown = Page();
            gw.DevSkip();
            await Until(() => Page() != shown);
            await Task.Delay(800);
            (titles, _) = await GridTiles(gw);
            notes.Add($"Another match: {shown} -> {string.Join(" vs ", titles)} (same as the page: {string.Join(" vs ", titles) == Page()})");

            var played = new List<string>();
            for (var k = 0; k < 10 && !t.IsComplete; k++)
            {
                var done = t.Done;
                var winner = t.MatchClips.ElementAtOrDefault(k % 2)?.Title;
                await gw.DevEval($"document.querySelectorAll('.tile')[{k % 2}].querySelector('.win').click(), 'clicked'");
                if (!await Until(() => t.Done > done)) { played.Add($"no result for \"{winner}\""); break; }
                await Task.Delay(900);
                (titles, wins) = await GridTiles(gw);
                played.Add($"{t.Done}: {winner}" + (t.IsComplete ? "" : $" -> {string.Join(" vs ", titles)} [{wins}]{(string.Join(" vs ", titles) == Page() ? "" : " (NOT the page's)")}"));
            }
            notes.Add("played in the window: " + string.Join("; ", played));
            (titles, wins) = await GridTiles(gw);
            notes.Add($"complete {t.IsComplete}, champion {t.Champion?.Title}; window battle {gw.DevBattle}, pick buttons [{wins}], tiles {titles.Length}; {gw.DevBar}");
        }
        finally { gw.Close(); }
        return $"ok   {file} | " + string.Join(" | ", notes);
    }

    private static void Save(Window window, string file, IReadOnlyList<(Rect Where, BitmapSource Frame)>? frames = null)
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
        if (frames is { Count: > 0 })
        {
            var over = new DrawingVisual();
            using (var dc = over.RenderOpen())
                foreach (var (where, frame) in frames) dc.DrawImage(frame, where);
            rtb.Render(over);
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
