using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Reader;
using BasicMedia.Desktop.Theming;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Dev;

/// <summary>
/// Dev screenshots of reading: synthetic comics (pictures drawn here, under --data) on the Read page and a comic's
/// page, the reader (and a check that its pages meet with no seam at several display scales), and getting chapters
/// from a web page (--play: a series page on a local test server).
/// </summary>
public static partial class DevShot
{
    /// <summary>The demo comics, made once per --data folder: a webtoon (tall pages of mixed heights), a .cbz comic and an unread one.</summary>
    private static async Task<List<long>> SeedComics(long profileId)
    {
        var lib = App.Lib;
        var have = lib.Catalogs.Cards(profileId, CatalogKinds.Comic);
        // always in this order (the Read page's order changes as they're read)
        string[] names = ["Demo Tower", "Moonlit Harbor", "Quiet Garden"];
        if (names.All(n => have.Any(c => c.Name == n))) return names.Select(n => have.First(c => c.Name == n).Id).ToList();
        var root = Path.Combine(App.Paths.DataDir, "demo-comics");
        // a webtoon: folders of tall pages, heights that don't divide evenly at any scale
        var tower = Path.Combine(root, "Demo Tower");
        int[][] heights = [[1531, 997, 2203, 1288, 1777, 1013], [1234, 1999, 1501, 1111], [2048, 1366, 1709]];
        for (var ch = 0; ch < heights.Length; ch++)
        {
            var dir = Path.Combine(tower, $"Chapter {ch + 1}");
            Directory.CreateDirectory(dir);
            for (var p = 0; p < heights[ch].Length; p++)
                File.WriteAllBytes(Path.Combine(dir, $"{p + 1:00}.png"), Page(720, heights[ch][p], ch * 10 + p, $"{ch + 1} · {p + 1}"));
        }
        // a comic of .cbz files, with a chapter in between (12.5) and titles
        var moon = Path.Combine(root, "Moonlit Harbor");
        Directory.CreateDirectory(moon);
        foreach (var (n, title) in new[] { (1.0, "Arrival"), (2.0, "The Lighthouse"), (2.5, "Side story"), (3.0, "") })
            CbzWriter.Write(Path.Combine(moon, CbzWriter.FileName("Moonlit Harbor", n, title)),
                Enumerable.Range(0, 4).Select(i => (Jpeg(800, 1200, 40 + (int)(n * 10) + i, $"{n.ToString(CultureInfo.InvariantCulture)} · {i + 1}"), ".jpg")).ToList(),
                new ComicInfo("Moonlit Harbor", n.ToString(CultureInfo.InvariantCulture), title));
        // one nobody started
        var quiet = Path.Combine(root, "Quiet Garden");
        for (var ch = 1; ch <= 2; ch++)
        {
            var dir = Path.Combine(quiet, $"Ep {ch}");
            Directory.CreateDirectory(dir);
            for (var p = 1; p <= 3; p++) File.WriteAllBytes(Path.Combine(dir, $"{p}.png"), Page(700, 1000, 80 + ch * 5 + p, $"{ch} · {p}"));
        }
        var ids = new List<long>();
        foreach (var dir in new[] { tower, moon, quiet })
        {
            var id = ComicTools.FindOrCreate(profileId, Path.GetFileName(dir));
            await ComicTools.AddAsync(id, [dir]);
            ids.Add(id);
        }
        lib.Catalogs.Set(ids[0], "description", "A synthetic webtoon for screenshots: tall pages that must meet with no seam.");
        // reading state: the webtoon half way through chapter 2, the harbor read up to chapter 2
        var towerCh = lib.Chapters.ForCatalog(ids[0]);
        lib.Chapters.SaveProgress(towerCh[0].Id, 5, 0.9, finished: true);
        lib.Chapters.SaveProgress(towerCh[1].Id, 1, 0.5, finished: false);
        var moonCh = lib.Chapters.ForCatalog(ids[1]);
        lib.Chapters.SetFinished([moonCh[0].Id, moonCh[1].Id], true);
        lib.Chapters.SaveProgress(moonCh[1].Id, 3, 1, finished: true);
        return ids;
    }

    private static readonly Color[] Tints =
        [Color.FromRgb(0xF4, 0xE1, 0xC1), Color.FromRgb(0xCF, 0xE8, 0xF7), Color.FromRgb(0xD9, 0xF2, 0xD0), Color.FromRgb(0xF6, 0xD3, 0xE0), Color.FromRgb(0xE4, 0xDC, 0xF8)];

    /// <summary>A light page: a gradient, panels inside a clear margin, and its label in the middle.</summary>
    private static DrawingVisual DrawPage(int w, int h, int seed, string label)
    {
        var a = Tints[seed % Tints.Length];
        var b = Tints[(seed + 2) % Tints.Length];
        var v = new DrawingVisual();
        using var dc = v.RenderOpen();
        dc.DrawRectangle(new LinearGradientBrush(a, b, 90), null, new Rect(0, 0, w, h));
        var margin = w * 0.12;
        var panel = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0x30, 0x30, 0x40)), 3);
        for (double y = 90; y + 260 < h - 90; y += 330)
            dc.DrawRoundedRectangle(panel, pen, new Rect(margin, y, w - margin * 2, 260), 14, 14);
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 64, Brushes.Black, 1.0);
        dc.DrawText(text, new Point((w - text.Width) / 2, (h - text.Height) / 2));
        return v;
    }

    private static byte[] Encode(BitmapEncoder enc, DrawingVisual v, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] Page(int w, int h, int seed, string label) => Encode(new PngBitmapEncoder(), DrawPage(w, h, seed, label), w, h);
    private static byte[] Jpeg(int w, int h, int seed, string label) => Encode(new JpegBitmapEncoder { QualityLevel = 85 }, DrawPage(w, h, seed, label), w, h);

    /// <summary>
    /// read-home and read-comic: the demo comics, on the Read page or the webtoon's page. read-comic-tiles: the webtoon's
    /// chapters as tiles, two picked (a click, then a Shift + click); read-comic-picked: the same as lines. read-comic-marked: the harbor's unread chapters
    /// picked and marked read, Undo pressed (they're put back), then marked again. read-home-select: two comics picked on
    /// the Read page. read-home-marked: every chapter of the unread comic marked read from there, Undo, marked again.
    /// The marking shots start from the seeded state, so each theme's run shows the same.
    /// </summary>
    private static async Task<string?> DevComics(string extra)
    {
        var shell = ShellVM.Instance;
        if (shell.Profile is not { } p) return null;
        var ids = await SeedComics(p.Id);
        var lib = App.Lib;
        if (extra is "read-comic" or "read-comic-tiles" or "read-comic-picked" or "read-comic-marked")
        {
            if (extra == "read-comic-marked") lib.Chapters.SetFinished(lib.Chapters.ForCatalog(ids[1]).Skip(2).Select(c => c.Id).ToList(), false);
            var vm = new CatalogVM(extra == "read-comic-marked" ? ids[1] : ids[0]);
            shell.Go(vm);
            for (var i = 0; i < 100 && vm.ChapterTotal == 0; i++) await Task.Delay(50);
            vm.ChapterView = extra == "read-comic-tiles" ? "tiles" : "list";
            await Task.Delay(300);
            string Line() => $"chapters {vm.ChapterTotal} · {vm.CountText} · {vm.ProgressText} · next: {vm.ReadNext?.Label} · button: {vm.PrimaryPlayText} · " +
                             $"under it: {vm.ReadNextSub} · bookmark: {vm.LastRead?.DisplayTitle} ({vm.LastRead?.PlaceText})";
            if (extra == "read-comic") return Line();
            if (extra is "read-comic-tiles" or "read-comic-picked")
            {
                var all = vm.AllChapters;
                vm.ToggleChapter(all[0]);
                vm.SelectChapterRange(all[1]); // Shift + click: the run from the one clicked before
                await Task.Delay(1500); // the first pages come in
                return $"{Line()} · picked {vm.ChapterSelectedCount} (picking {vm.ChapterSelectMode}) · tiles: {string.Join(" | ", all.Select(c => $"{c.DisplayTitle}: {c.TileSub}"))}";
            }
            foreach (var c in vm.AllChapters.Where(c => !c.Finished).ToList()) vm.ToggleChapter(c);
            var picked = vm.ChapterSelectedCount;
            await vm.MarkSelected(true);
            var marked = vm.ProgressText;
            var toast = shell.Toasts.LastOrDefault();
            if (toast?.Action is { } undo) await undo();
            var undone = vm.ProgressText;
            // the menu's ranges; after the first the list has loaded again, so the others get chapters as they were before
            // (a menu opened just before the reader saved its place): they must still find theirs
            var was = vm.AllChapters.ToList();
            await vm.MarkReadUpTo(was[2]);
            var upTo = vm.ProgressText;
            await vm.MarkUnreadFrom(was[1]);
            var from = vm.ProgressText;
            await vm.MarkReadUpTo(was[2]);
            var upToAgain = vm.ProgressText;
            foreach (var c in vm.AllChapters.Where(c => !c.Finished).ToList()) vm.ToggleChapter(c);
            await vm.MarkSelected(true);
            return $"picked {picked}, marked read: {marked} · toast: {toast?.Text} [{toast?.ActionText}] · after Undo: {undone} · " +
                   $"read up to the third: {upTo} (want 3 of 4) · unread from the second, an older copy: {from} (want 1 of 4) · " +
                   $"read up to the third, an older copy: {upToAgain} (want 3 of 4) · marked again: {vm.ProgressText} · picked now {vm.ChapterSelectedCount} · {Line()}";
        }
        if (shell.Page is HomeVM home)
        {
            if (extra == "read-home-marked") lib.Chapters.SetFinishedForComics([ids[2]], false);
            await home.ActivateAsync();
            var line = $"{home.Summary} · continue: {string.Join(", ", home.ContinueChapters.Select(c => $"{c.ComicName}/{c.Label}/{c.State}"))}";
            if (extra == "read-home") return line;
            if (extra is "read-home-zoom" or "read-home-list" or "read-home-sort" or "read-home-hover" or "read-home-export") return await ReadPageShot(home, extra);
            CatalogTileVM? Tile(long id) => home.Tiles.FirstOrDefault(t => t.Id == id);
            if (Tile(ids[1]) is not { } moon || Tile(ids[2]) is not { } quiet) return $"{line} · the demo comics aren't shown";
            if (extra == "read-home-select")
            {
                home.ToggleTile(quiet);
                home.SelectRange(moon); // Shift + click: the run from the one clicked before
                return $"{line} · picked {home.SelectedCount}: {string.Join(", ", home.SelectedTiles().Select(t => t.Name))}";
            }
            string Count() => Tile(ids[2]) is { } t ? $"{t.WatchedCount}/{t.ItemCount}" : "?";
            home.ToggleTile(quiet);
            await home.MarkSelected(true);
            var marked = Count();
            var toast = shell.Toasts.LastOrDefault();
            if (toast?.Action is { } undo) await undo();
            var undone = Count();
            await home.MarkComics([Tile(ids[2])!], true);
            return $"{line} · marked read: {marked} · toast: {toast?.Text} [{toast?.ActionText}] · after Undo: {undone} · marked again: {Count()} · picked now {home.SelectedCount}";
        }
        return "";
    }

    /// <summary>Six more comics for the Read page's zoom, order and filter shots: the demo chapters again, read to different points.</summary>
    private static async Task SeedMoreComics(long profileId)
    {
        var lib = App.Lib;
        string[] names = ["Amber Coast", "Paper Lanterns", "Silent Orbit", "Copper Valley", "Winter Market", "Glass Meadow"];
        var have = lib.Catalogs.Cards(profileId, CatalogKinds.Comic);
        if (names.All(n => have.Any(c => c.Name == n))) return;
        var root = Path.Combine(App.Paths.DataDir, "demo-comics");
        for (var i = 0; i < names.Length; i++)
        {
            var id = ComicTools.FindOrCreate(profileId, names[i]);
            await ComicTools.AddAsync(id, [Path.Combine(root, i % 2 == 0 ? "Demo Tower" : "Quiet Garden")]);
            var ch = lib.Chapters.ForCatalog(id);
            switch (i)
            {
                case 0: lib.Chapters.SetFinished(ch.Select(c => c.Id).ToList(), true); lib.Catalogs.SetComicStatus(id, ComicStates.Completed); break;
                case 1: lib.Chapters.SaveProgress(ch[0].Id, 1, 0.3, finished: false); break;
                case 2: lib.Catalogs.Set(id, "rating", 4); break;
                case 3: lib.Chapters.SetFinished([ch[0].Id], true); lib.Catalogs.SetComicStatus(id, ComicStates.Ongoing); break;
                case 4: lib.Catalogs.Set(id, "favorite", true); break;
                default: lib.Chapters.SetFinished([ch[0].Id], true); lib.Chapters.SaveProgress(ch[1].Id, 2, 0.5, finished: false); lib.Catalogs.Set(id, "rating", 5); break;
            }
            await Task.Delay(20); // each its own last-read time
        }
    }

    /// <summary>
    /// The Read page with nine comics. read-home-zoom: zoomed far out. read-home-list: as a list. read-home-hover: a comic's
    /// Read button, as when pointed at. read-home-export: two comics picked and Export pressed (its dialog). read-home-sort:
    /// every order both ways and every reading filter, in the log; shown by name Z to A with unread chapters.
    /// </summary>
    private static async Task<string> ReadPageShot(HomeVM home, string extra)
    {
        if (ShellVM.Instance.Profile is not { } p) return "";
        await SeedMoreComics(p.Id);
        await home.ActivateAsync();
        // as these shots found it, for each theme's run
        home.ClearSelectionCommand.Execute(null);
        home.Reading = "any"; home.ComicState = "any"; home.SortReversed = false; home.Sort = "read"; home.TileStyle = "poster"; home.Zoom = HomeVM.DefaultZoom;
        await Task.Delay(300);
        string Names() => string.Join(", ", home.Tiles.Select(t => t.Name));
        switch (extra)
        {
            case "read-home-zoom":
                home.Zoom = 1;
                await Task.Delay(500);
                return $"{home.Summary} · zoom {home.Zoom}: at least {home.TileWidth} wide";
            case "read-home-list":
                home.TileStyle = "list";
                await Task.Delay(400);
                return $"{home.Summary} · {string.Join(" | ", home.Tiles.Select(t => $"{t.Name}: {t.WhenText}, {t.UnreadText}"))}";
            case "read-home-hover":
            {
                await Task.Delay(800);
                if (Find<System.Windows.Controls.Button>(Application.Current.MainWindow, b => b.Name == "readBtn" && b.DataContext is CatalogTileVM { InProgress: true }) is { } btn)
                    btn.Visibility = Visibility.Visible; // as when pointed at
                await Task.Delay(200);
                return $"{home.Summary} · {string.Join(" | ", home.Tiles.Select(t => $"{t.TileTip.Replace("\n", " / ")} [{t.ReadTip}]"))}";
            }
            case "read-home-export":
                home.ToggleTile(home.Tiles[0]);
                home.ToggleTile(home.Tiles[1]);
                _ = home.ExportSelected(); // the dialog; closed (cancelled) after the shot
                await Task.Delay(700);
                return $"picked {home.SelectedCount}: {string.Join(", ", home.SelectedTiles().Select(t => t.Name))}";
            default:
            {
                var lines = new List<string>();
                foreach (var (value, label, _, first, reversed) in HomeVM.ComicSorts)
                {
                    home.Sort = value;
                    home.SortReversed = false;
                    var a = Names();
                    home.SortReversed = true;
                    lines.Add($"{label}: {first}: {a} || {reversed}: {Names()}");
                }
                home.Sort = "read";
                home.SortReversed = false;
                foreach (var r in home.ReadingChoices)
                {
                    home.Reading = r.Key;
                    lines.Add($"{r.Value}: {Names()}");
                }
                home.Reading = "unread";
                home.Sort = "name";
                home.SortReversed = true;
                await Task.Delay(400);
                return string.Join(" ## ", lines) + $" ## shown: {home.Summary} · arrow {(home.SortAscending ? "up" : "down")} · {home.SortDirTip}";
            }
        }
    }

    /// <summary>
    /// The reader on the demo webtoon. reader: chapter 2 where it was left. reader-panel: with the chapters panel.
    /// reader-seams: at page zoom 1, 1.25, 1.5 and 1.75 (stand-ins for display scaling) and at two widths, each page
    /// boundary in view is checked in the captured picture for dark rows between pages, and the page's own layout for
    /// gaps and edges off whole device pixels; then the end is reached (the chapter is marked read) and the place saved.
    /// </summary>
    private static async Task<string> ReaderShot(string file, string theme, string shot)
    {
        var shell = ShellVM.Instance;
        if ((shell.Profile ?? App.Lib.Profiles.All().FirstOrDefault()) is not { } p) return $"skip {shot}: no profile";
        if (shell.Profile is null) await shell.OpenProfileAsync(p, askPin: false);
        ThemeManager.Apply(theme);
        var ids = await SeedComics(p.Id);
        var chapters = App.Lib.Chapters.ForCatalog(ids[0]);
        if (shot is "reader-dim" or "reader-auto")
        {
            // from the seeded place: chapter 2 half read, chapter 3 untouched
            App.Lib.Chapters.SetFinished([chapters[1].Id, chapters[2].Id], false);
            App.Lib.Chapters.SaveProgress(chapters[1].Id, 1, 0.5, finished: false);
        }
        ReaderWindow.Open(ids[0], shot == "reader-seams" ? chapters[0].Id : null, fromStart: shot == "reader-seams");
        await Task.Delay(2500);
        if (ReaderWindow.Instance is not { } rw) return $"fail {shot}: no reader";
        var notes = new List<string>();
        // the chapter shown and its pictures in (a slow start would otherwise move the place after a check scrolled)
        var probeOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        for (var i = 0; i < 50; i++)
        {
            Probe? pr = null;
            try { pr = JsonSerializer.Deserialize<Probe>(JsonSerializer.Deserialize<string>(await rw.DevProbeAsync()) ?? "null", probeOpts); }
            catch (JsonException) { }
            if (pr is { Pages: > 0, Loaded: > 0 }) break;
            await Task.Delay(200);
        }
        if (shot == "reader-dim")
        {
            // back in a half-read chapter: the note says where. Then a step dimmer twice (the key), warmer, and the corner counter as in fullscreen
            notes.Add($"opened: {await rw.DevProbeAsync()}");
            rw.DevRun("rd.dim");
            rw.DevRun("rd.dim");
            rw.DevDim(70, true);
            rw.DevPageFullscreen(true);
            await Task.Delay(700);
            notes.Add($"dimmed: {await rw.DevProbeAsync()} · width {rw.DevWidth}");
        }
        if (shot == "reader-auto")
        {
            // scrolling by itself to a chapter's end: a 3 s countdown, then the next chapter, still scrolling, at the same speed
            // (going back a chapter while it scrolls mustn't start a second loop: that would double it)
            rw.DevScroll(1e9);
            await Task.Delay(900);
            rw.DevRun("rd.auto");
            await Task.Delay(1300);
            notes.Add($"at the end of {rw.DevChapter}: {await rw.DevProbeAsync()}");
        }
        if (shot == "reader-panel") { rw.DevRun("rd.chapters"); await Task.Delay(600); }
        if (shot == "reader-seams")
        {
            foreach (var width in new[] { 800, 0 })
            {
                if (width == 0) rw.DevRun("rd.fit");
                foreach (var zoom in new[] { 1.0, 1.25, 1.5, 1.75 })
                {
                    rw.DevZoom(zoom);
                    await Task.Delay(700);
                    var (dark, checkedRows, probe) = await SeamCheck(rw);
                    notes.Add($"{(width == 0 ? "fit" : $"{width}px")} zoom {zoom}: {probe} | dark rows at page edges {dark} of {checkedRows}");
                }
            }
            rw.DevZoom(1.25);
            await Task.Delay(500);
        }
        var note = await rw.DevCaptureAsync(file);
        if (shot == "reader-dim")
        {
            rw.DevDim(100, false);
            rw.DevPageFullscreen(false);
            await Task.Delay(300);
            notes.Add($"back: {await rw.DevProbeAsync()}");
        }
        if (shot == "reader-auto")
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            async Task<double> Y()
            {
                try { return JsonSerializer.Deserialize<Probe>(JsonSerializer.Deserialize<string>(await rw.DevProbeAsync()) ?? "null", opts)?.Scroll ?? -1; }
                catch (JsonException) { return -1; }
            }
            await Task.Delay(3500);
            notes.Add($"then: {rw.DevChapter}, scrolling {rw.DevAuto}");
            var a0 = await Y();
            await Task.Delay(1000);
            var a1 = await Y();
            rw.DevRun("rd.prev");
            await Task.Delay(1200);
            var b0 = await Y();
            await Task.Delay(1000);
            var b1 = await Y();
            notes.Add($"speed: {a1 - a0:0} px/s, after going back a chapter while scrolling ({rw.DevChapter}, scrolling {rw.DevAuto}) {b1 - b0:0} px/s");
            rw.DevRun("rd.auto");
            await Task.Delay(300);
            notes.Add($"off: {await rw.DevProbeAsync()}");
        }
        if (shot == "reader")
        {
            // a screen at a time: Space from the app (its bar had the focus), then Space and Shift + Space pressed in the page
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            async Task<double> Y()
            {
                try { return JsonSerializer.Deserialize<Probe>(JsonSerializer.Deserialize<string>(await rw.DevProbeAsync()) ?? "null", opts)?.Scroll ?? -1; }
                catch (JsonException) { return -1; }
            }
            var y0 = await Y();
            rw.DevRun("rd.down");
            await Task.Delay(900);
            var y1 = await Y();
            await rw.DevKeyAsync("Space", " ", 32, shift: false);
            await Task.Delay(900);
            var y2 = await Y();
            await rw.DevKeyAsync("Space", " ", 32, shift: true);
            await Task.Delay(900);
            var y3 = await Y();
            notes.Add($"paging: at {y0:0}, Space from the app {y1:0}, Space in the page {y2:0}, Shift + Space {y3:0}");
        }
        if (shot == "reader-seams")
        {
            // reading to the end marks the chapter read; the place is saved on the way
            rw.DevScroll(1e9);
            await Task.Delay(1500);
            var after = App.Lib.Chapters.Get(chapters[0].Id)!;
            notes.Add($"after the end: finished {after.Finished}, page {after.ReadPage}, sizes known {after.Sizes is not null}");
            rw.DevRun("rd.next");
            await Task.Delay(1500);
            notes.Add($"next: {await rw.DevProbeAsync()}");
        }
        rw.Close();
        await Task.Delay(300);
        return $"ok   {file} | {note}{(notes.Count > 0 ? " | " + string.Join(" | ", notes) : "")}";
    }

    private sealed record Probe(double Dpr, double Col, int Pages, int Loaded, int Gaps, int OffPixel, double Worst, double Scroll, double StripTop, double StripH, double View);

    /// <summary>
    /// Scrolls each boundary between pages into the middle of the view and looks at the captured picture there: a
    /// row whose left and right page margins are both dark is a seam (the pages are light; the reader is near black).
    /// </summary>
    private static async Task<(int Dark, int Rows, string Probe)> SeamCheck(ReaderWindow rw)
    {
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        Probe? Read(string json) { try { return JsonSerializer.Deserialize<Probe>(JsonSerializer.Deserialize<string>(json) ?? "null", opts); } catch (JsonException) { return null; } }
        var first = Read(await rw.DevProbeAsync());
        if (first is null) return (-1, 0, "no probe");
        var tops = JsonSerializer.Deserialize<double[]>(JsonSerializer.Deserialize<string>(await rw.DevTopsAsync()) ?? "[]") ?? [];
        int dark = 0, rows = 0;
        Probe? last = first;
        for (var i = 1; i < tops.Length; i++)
        {
            var edge = first.StripTop + tops[i];
            rw.DevScroll(Math.Max(0, edge - first.View / 2));
            await Task.Delay(900);
            last = Read(await rw.DevProbeAsync()) ?? last;
            if (last is null || await rw.DevPageAsync() is not { } shot) continue;
            var scale = shot.PixelHeight / Math.Max(1, rw.Web.ActualHeight);
            var bytes = new byte[shot.PixelWidth * shot.PixelHeight * 4];
            var bgra = new FormatConvertedBitmap(shot, PixelFormats.Bgra32, null, 0);
            bgra.CopyPixels(bytes, shot.PixelWidth * 4, 0);
            // the column's margins, in captured pixels
            var left = (rw.Web.ActualWidth * scale - last.Col * last.Dpr) / 2;
            int x1 = (int)(left + last.Col * last.Dpr * 0.05), x2 = (int)(left + last.Col * last.Dpr * 0.95);
            var y = (edge - last.Scroll) * last.Dpr;
            for (var yy = (int)Math.Floor(y - 3); yy <= (int)Math.Ceiling(y + 3); yy++)
            {
                if (yy < 0 || yy >= shot.PixelHeight || x1 < 0 || x2 >= shot.PixelWidth) continue;
                rows++;
                if (Luma(bytes, (yy * shot.PixelWidth + x1) * 4) < 120 && Luma(bytes, (yy * shot.PixelWidth + x2) * 4) < 120) dark++;
            }
        }
        var probe = last is null ? "no probe" : $"dpr {last.Dpr:0.###}, {last.Pages} pages ({last.Loaded} loaded), gaps {last.Gaps}, edges off whole pixels {last.OffPixel} (worst {last.Worst})";
        return (dark, rows, probe);

        static double Luma(byte[] b, int i) => 0.114 * b[i] + 0.587 * b[i + 1] + 0.299 * b[i + 2];
    }

    /// <summary>
    /// pull: a new comic from --play (a series page on a local test server): the chapters found, all of them got,
    /// and what came of it (files, chapters, cover).
    /// </summary>
    private static async Task<string> PullShot(string file, string theme, StartupArgs args)
    {
        if (args.Play is not { Length: > 0 } url || !url.StartsWith("http://127.0.0.1", StringComparison.Ordinal)) return "skip pull: give --play http://127.0.0.1:<port>/<series page>";
        var shell = ShellVM.Instance;
        if ((shell.Profile ?? App.Lib.Profiles.All().FirstOrDefault()) is not { } p) return "skip pull: no profile";
        if (shell.Profile is null) await shell.OpenProfileAsync(p, askPin: false);
        ThemeManager.Apply(theme);
        var outRoot = Path.Combine(App.Paths.DataDir, "pulled");
        Directory.CreateDirectory(outRoot);
        Prefs.Set("pull.root", outRoot);
        // BM_PULL_COPYONLY=1: every picture from the browser's own copy (the fallback when a picture's bytes weren't seen arriving)
        PullLane.DevBrowserCopyOnly = Environment.GetEnvironmentVariable("BM_PULL_COPYONLY") == "1";
        // BM_PULL_LANES=1 to 4: chapters got at once (as last picked; 4 at first)
        if (int.TryParse(Environment.GetEnvironmentVariable("BM_PULL_LANES"), out var lanes)) PullWindow.DevLanes(lanes);
        PullWindow.Open(null);
        await Task.Delay(1500);
        if (PullWindow.Instance is not { } pw) return "fail pull: no window";
        pw.DevGo(url);
        for (var i = 0; i < 100 && pw.DevFound < 2; i++) await Task.Delay(150);
        var found = pw.DevFound;
        var listShot = Path.ChangeExtension(file, null) + "-list.png";
        await pw.DevCaptureAsync(listShot);
        pw.DevPickAll();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = pw.DevRunAsync();
        // several at once: the window a little into the run, its second page brought to the front (the others go on behind it)
        await Task.Delay(6000);
        var mid = run.IsCompleted ? "over by then" : await pw.DevCaptureAsync(Path.ChangeExtension(file, null) + "-lanes.png", lane: 2);
        await run;
        var took = clock.Elapsed.TotalSeconds;
        await Task.Delay(800);
        var note = await pw.DevCaptureAsync(file);
        var rows = string.Join(" || ", pw.DevRows);
        var comic = pw.DevComic is { } id ? App.Lib.Catalogs.Get(id) : null;
        var chapters = comic is null ? [] : App.Lib.Chapters.ForCatalog(comic.Id);
        var files = comic?.ComicFolder is { } dir && Directory.Exists(dir) ? Directory.GetFiles(dir, "*.cbz").Length : 0;
        var pages = string.Join(",", chapters.Select(c => c.Pages));
        var info = "";
        if (chapters.Count > 0)
        {
            using var b = App.Lib.ChapterFiles.Open(chapters[0].Path);
            info = $"{b.Info()?.Series} / {b.Info()?.Number} / {b.Info()?.Web}";
        }
        pw.Close();
        return $"ok   {file} | found {found} | took {took:0}s | mid-run: {mid} | {note} | comic: {comic?.Name}, source set {comic?.SourceUrl is not null}, cover {comic?.CoverPath is not null}, " +
               $"{chapters.Count} chapters ({string.Join(",", chapters.Select(c => c.NumberText))}), pages {pages}, {files} .cbz, new {comic?.NewChapters}, state {comic?.ComicStatus ?? "-"} | " +
               $"first's info: {info} | rows: {rows}";
    }

    /// <summary>
    /// check: the two series of --play's test site looked at for new chapters, as the weekly look does: "Demo Quest"
    /// (the comic the pull shot made, else a new empty one) and "Edge Quest" (empty). Then Demo Quest's page and the
    /// Read page (saved as -read). Only the series pages are read: nothing is saved but what the look found.
    /// </summary>
    private static async Task<string> CheckShot(Window window, string file, string theme, StartupArgs args)
    {
        if (args.Play is not { Length: > 0 } url || !url.StartsWith("http://127.0.0.1", StringComparison.Ordinal)) return "skip check: give --play http://127.0.0.1:<port>/<series page>";
        var shell = ShellVM.Instance;
        if ((shell.Profile ?? App.Lib.Profiles.All().FirstOrDefault()) is not { } p) return "skip check: no profile";
        if (shell.Profile is null) await shell.OpenProfileAsync(p, askPin: false);
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        var site = new Uri(url);
        var ids = new List<long>();
        foreach (var (name, path) in new[] { ("Demo Quest", "/series/demo-quest"), ("Edge Quest", "/series/edge-quest") })
        {
            var id = ComicTools.FindOrCreate(p.Id, name);
            if (lib.Catalogs.Get(id)?.SourceUrl is not { Length: > 0 }) lib.Catalogs.Set(id, "source_url", new Uri(site, path).AbsoluteUri);
            ids.Add(id);
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (looked, fresh) = await ChapterChecker.CheckNowAsync(ids);
        var notes = new List<string> { $"looked at {looked} in {clock.Elapsed.TotalSeconds:0.0}s, {fresh} with more new than before" };
        foreach (var id in ids)
            if (lib.Catalogs.Get(id) is { } c)
                notes.Add($"{c.Name}: {lib.Chapters.ForCatalog(id).Count} chapters here, {c.NewChapters} new, state {c.ComicStatus ?? "-"} (site says {c.SiteStatus ?? "-"}), " +
                          $"note {c.CheckNote ?? "-"}, looked at {c.CheckedAt is not null}");
        var weekAgo = (DateTime.UtcNow - TimeSpan.FromDays(7)).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        notes.Add($"due for the weekly look: {lib.Catalogs.DueChecks(p.Id, weekAgo, 50).Count}, can be looked at: {lib.Catalogs.Checkable(p.Id)}");
        var vm = new CatalogVM(ids[0]);
        shell.Go(vm);
        for (var i = 0; i < 100 && vm.Catalog is null; i++) await Task.Delay(50);
        await Settle(window);
        await Task.Delay(500);
        notes.Add($"page: {vm.ComicStateLabel} · {vm.CheckLine} · get button {(vm.HasNewChapters ? vm.GetNewText : "-")}");
        Save(window, file);
        shell.NavToCommand.Execute("read");
        await Settle(window);
        if (shell.Page is HomeVM home)
            notes.Add("tiles: " + string.Join(", ", home.Tiles.Select(t => $"{t.Name} [{t.StateText}{(t.HasNew ? $", {t.NewText}" : "")}]")));
        Save(window, Path.ChangeExtension(file, null) + "-read.png");
        return $"ok   {file} | {string.Join(" | ", notes)}";
    }

    /// <summary>
    /// getnew: Demo Quest's new chapters got as its Get button does: its series page opens in the window, which gets
    /// them once it lists them (switch the test site's 13th chapter on, and run check, first).
    /// </summary>
    private static async Task<string> GetNewShot(string file, string theme, StartupArgs args)
    {
        var shell = ShellVM.Instance;
        if ((shell.Profile ?? App.Lib.Profiles.All().FirstOrDefault()) is not { } p) return "skip getnew: no profile";
        if (shell.Profile is null) await shell.OpenProfileAsync(p, askPin: false);
        ThemeManager.Apply(theme);
        var lib = App.Lib;
        if (lib.Catalogs.Cards(p.Id, CatalogKinds.Comic).FirstOrDefault(c => c.Name == "Demo Quest") is not { } card) return "skip getnew: run pull first";
        var outRoot = Path.Combine(App.Paths.DataDir, "pulled");
        Directory.CreateDirectory(outRoot);
        Prefs.Set("pull.root", outRoot);
        var before = lib.Chapters.ForCatalog(card.Id).Count;
        var newBefore = lib.Catalogs.Get(card.Id)?.NewChapters;
        PullWindow.Open(card.Id, getNew: true);
        if (PullWindow.Instance is not { } pw) return "fail getnew: no window";
        var started = false;
        for (var i = 0; i < 150 && !(started = pw.DevRunning); i++) await Task.Delay(100);
        for (var i = 0; i < 1800 && pw.DevRunning; i++) await Task.Delay(100);
        await Task.Delay(1500);
        var note = await pw.DevCaptureAsync(file);
        var c = lib.Catalogs.Get(card.Id)!;
        var after = lib.Chapters.ForCatalog(card.Id);
        var rows = string.Join(" || ", pw.DevRows.Where(r => !r.Contains(": have (", StringComparison.Ordinal)));
        pw.Close();
        return $"ok   {file} | new before {newBefore}, run started {started} | {note} | chapters {before} → {after.Count} ({string.Join(",", after.Select(x => x.NumberText))}), " +
               $"new now {c.NewChapters} | rows not had before: {rows}";
    }
}
