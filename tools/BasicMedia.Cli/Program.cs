using System.Diagnostics;
using BasicMedia.Core;
using BasicMedia.Core.Import;
using BasicMedia.Core.Models;
using Dapper;

// bmcli — maintenance and test tool for BasicMedia Desktop's library (same Data folder rules as the app).
//
//   bmcli [--data <dir>] preview <export.zip|folder> [--rule /drives/X/a=Y:\b]...
//   bmcli [--data <dir>] import  <export.zip|folder> [--profile <id> | --new-profile <name>] [--style general|series|course]
//                                [--rule from=to]... [--no-playlists] [--used-links-only] [--no-activity] [--no-tournaments]
//                                [--no-shelf] [--no-skip]
//   bmcli [--data <dir>] stats
//   bmcli [--data <dir>] check          (reads every profile/catalog/clip through the repositories)
//   bmcli [--data <dir>] pictures [--seal] [--export <dir>]
//                                       (encrypted / plain counts; seal the plain ones; plain copies of every picture)

var argv = args.ToList();
string? dataDir = TakeOption(argv, "--data");
if (argv.Count == 0 || argv[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("""
        bmcli [--data <dir>] <command>
          preview <bundle> [--rule from=to]...      show what an export contains and where its files map
          import  <bundle> [options]                import an export (see Program.cs header for options)
          stats                                     row counts per table and per profile
          check                                     read everything through the repositories (mapping test)
          pictures [--seal] [--export <dir>]        encrypted/plain picture counts; encrypt the plain ones; export copies
        """);
    return 0;
}

var paths = AppPaths.Resolve(dataDir);
Console.WriteLine($"Data: {paths.DataDir}{(paths.IsPortable ? "" : "  (not portable: exe folder is read-only)")}");
var lib = new Library(paths);
var cmd = argv[0];
argv.RemoveAt(0);

try
{
    switch (cmd)
    {
        case "preview": return Preview(argv);
        case "import": return Import(argv);
        case "stats": return Stats();
        case "check": return Check();
        case "pictures": return Pictures(argv);
        case "sql": return Sql(string.Join(' ', argv));
        default: Console.Error.WriteLine($"Unknown command: {cmd}"); return 2;
    }
}
catch (Exception e)
{
    Console.Error.WriteLine($"ERROR: {e.Message}");
    Console.Error.WriteLine(e.StackTrace);
    return 1;
}

int Preview(List<string> a)
{
    var rules = TakeRules(a);
    var bundle = a.FirstOrDefault() ?? throw new ArgumentException("preview: export path required");
    var pv = new BasicMediaImporter(lib).Preview(bundle, rules);
    var m = pv.Manifest;
    Console.WriteLine($"Format {m.Format} v{m.Version}, exported {m.ExportedAt}");
    Console.WriteLine($"Categories {pv.Categories.Count} | catalogs {pv.Catalogs} | playlists {pv.Playlists} | clips {pv.Clips} (files {pv.FileClips}, links {pv.WebClips})");
    Console.WriteLine($"Web links {pv.WebLinks} | gallery images {pv.GalleryImages} | screenshots {pv.Screenshots} | images inside: {pv.HasAssets} ({pv.AssetBytes / 1048576.0:0.0} MB)");
    Console.WriteLine($"File clips found at mapped path: {pv.FilesFound}/{pv.FilesChecked}");
    foreach (var g in pv.PathChecks.Take(12))
        Console.WriteLine($"  {g.Found,5}/{g.Total,-5} {g.ContainerPrefix}  ->  {g.MappedPrefix}");
    foreach (var (p, n) in pv.AlreadyImported) Console.WriteLine($"Already imported into profile {p}: {n} catalogs");
    foreach (var w in pv.Warnings) Console.WriteLine($"! {w}");
    return 0;
}

int Import(List<string> a)
{
    var opt = new ImportOptions { PathRules = TakeRules(a) };
    if (TakeOption(a, "--profile") is { } pid) opt.TargetProfileId = long.Parse(pid);
    if (TakeOption(a, "--new-profile") is { } pname) opt.NewProfileName = pname;
    if (TakeOption(a, "--style") is { } style) opt.NewProfilePageStyle = style;
    opt.IncludePlaylists = !TakeFlag(a, "--no-playlists");
    opt.IncludeAllWebLinks = !TakeFlag(a, "--used-links-only");
    opt.IncludeActivity = !TakeFlag(a, "--no-activity");
    opt.IncludeTournaments = !TakeFlag(a, "--no-tournaments");
    opt.IncludeShelf = !TakeFlag(a, "--no-shelf");
    opt.SkipAlreadyImported = !TakeFlag(a, "--no-skip");
    opt.BundlePath = a.FirstOrDefault() ?? throw new ArgumentException("import: export path required");

    var last = "";
    var progress = new SyncProgress<ImportProgress>(p =>
    {
        var line = $"  {p.Percent,5:0.0}%  {p.Stage}{(p.Detail is null ? "" : $" — {p.Detail}")}";
        if (line != last) { Console.WriteLine(line); last = line; }
    });
    var r = new BasicMediaImporter(lib).Run(opt, progress);
    Console.WriteLine($"Imported into profile #{r.ProfileId} in {r.Elapsed.TotalSeconds:0.0}s");
    Console.WriteLine($"  categories {r.Categories}, catalogs {r.Catalogs}, playlists {r.Playlists}, skipped {r.SkippedCatalogs}");
    Console.WriteLine($"  clips {r.Clips}, sections {r.Sections}, web links {r.WebLinks} (+{r.ReusedWebLinks} reused)");
    Console.WriteLine($"  gallery {r.GalleryImages}, screenshots {r.Screenshots}, bookmarks {r.Bookmarks}, journal {r.Journal}, tags {r.Tags}");
    Console.WriteLine($"  edits {r.Edits}, activity {r.Activity}, tournaments {r.Tournaments}");
    Console.WriteLine($"  images copied {r.AssetsCopied} ({r.AssetBytes / 1048576.0:0.0} MB), reused {r.AssetsReused}, missing {r.MissingAssets}");
    Console.WriteLine($"  file clips not found on disk: {r.MissingFiles}");
    foreach (var w in r.Warnings) Console.WriteLine($"! {w}");
    return 0;
}

int Stats()
{
    using var c = lib.Db.Open();
    string[] tables =
    [
        "profiles", "categories", "catalogs", "sections", "items", "web_items", "gallery_images", "tags", "catalog_tags",
        "bookmarks", "screenshots", "journal", "activity", "edit_items", "web_item_events", "file_marks", "tournaments",
        "tournament_entrants", "tournament_matches", "saved_views", "library_folders", "media_files", "imports",
    ];
    foreach (var t in tables) Console.WriteLine($"  {t,-20} {c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {t}"),8}");
    Console.WriteLine($"  schema version       {c.ExecuteScalar<long>("PRAGMA user_version"),8}");
    var assetFiles = Directory.Exists(paths.AssetsDir) ? Directory.EnumerateFiles(paths.AssetsDir, "*", SearchOption.AllDirectories).ToList() : [];
    Console.WriteLine($"  asset files          {assetFiles.Count,8}  ({assetFiles.Sum(f => new FileInfo(f).Length) / 1048576.0:0.0} MB)");
    Console.WriteLine($"  db size              {new FileInfo(paths.DbPath).Length / 1024.0:0} KB");
    return 0;
}

int Check()
{
    var sw = Stopwatch.StartNew();
    var problems = 0;
    foreach (var p in lib.Profiles.All())
    {
        var cards = lib.Catalogs.Cards(p.Id);
        var lists = lib.Catalogs.Cards(p.Id, "playlist");
        var cats = lib.Categories.ForProfile(p.Id);
        Console.WriteLine($"Profile #{p.Id}: style={p.PageStyle} locked={p.IsLocked} catalogs={p.CatalogCount} cards={cards.Count} playlists={lists.Count} categories={cats.Count}");
        int clips = 0, web = 0, watched = 0, fav = 0, rated = 0, shots = 0, sections = 0, gallery = 0, covers = 0, missingCover = 0, tagged = 0;
        foreach (var card in cards.Concat(lists))
        {
            var k = lib.Catalogs.Get(card.Id)!;
            _ = k.Backdrop; _ = k.FieldValues;
            if (k.CoverPath is not null) { covers++; if (!File.Exists(paths.AssetAbs(k.CoverPath))) missingCover++; }
            sections += lib.Catalogs.Sections(card.Id).Count;
            gallery += lib.Catalogs.Gallery(card.Id).Count;
            if (card.Tags.Count > 0) tagged++;
            var list = lib.Clips.ForCatalog(card.Id);
            foreach (var cl in list)
            {
                clips++;
                if (cl.IsWeb) web++;
                if (cl.Watched) watched++;
                if (cl.Favorite) fav++;
                if (cl.Rating > 0) rated++;
                shots += cl.ShotCount;
                _ = cl.TagList; _ = cl.DisplayTitle;
                if (cl.IsWeb && cl.WebItemId is null) { problems++; if (problems < 5) Console.WriteLine($"  ! link clip #{cl.Id} has no web item"); }
            }
            if (card.ItemCount != list.Count) { problems++; Console.WriteLine($"  ! catalog #{card.Id} item count mismatch"); }
        }
        Console.WriteLine($"  clips={clips} links={web} watched={watched} favorite={fav} rated={rated} shots={shots} sections={sections} gallery={gallery} tagged catalogs={tagged}");
        Console.WriteLine($"  covers={covers} (missing files {missingCover}); continue={lib.Clips.Smart(p.Id, "continue").Count} edits={lib.Clips.Edits(p.Id).Count} web library={lib.Web.ForProfile(p.Id).Count}");
        var page = lib.Catalogs.ProfileGallery(p.Id);
        _ = lib.Web.CatalogsOfLinks(p.Id);
        _ = lib.Dump.CatalogsOfFiles(p.Id);
        Console.WriteLine($"  gallery page={page.Count} (not in a catalog {page.Count(g => !g.IsAssigned)}, not measured {page.Count(g => g.Width == 0)}); " +
                          $"shelves inbox={lib.Web.ForProfile(p.Id, Shelves.Inbox).Count} dump={lib.Web.ForProfile(p.Id, Shelves.Dump).Count} web2={lib.Web.ForProfile(p.Id, Shelves.Web2).Count}; " +
                          $"dumped files={lib.Dump.Files(p.Id).Count}; unfiled on the Dump={lib.Dump.UnfiledCount(p.Id)}");
        var first = cards.FirstOrDefault();
        if (first is not null) Console.WriteLine($"  effective page style of first catalog: {lib.Catalogs.EffectivePageStyle(first.Id)}");
        // comics: chapters (files or folders on disk, which may have been moved: reported, not a problem)
        var comics = lib.Catalogs.Cards(p.Id, "comic");
        int chapters = 0, read = 0, started = 0, fromWeb = 0, missingChapter = 0;
        foreach (var card in comics)
        {
            var list = lib.Chapters.ForCatalog(card.Id);
            foreach (var ch in list)
            {
                chapters++;
                if (ch.Finished) read++;
                else if (ch.Started) started++;
                if (ch.Url is not null) fromWeb++;
                if (!File.Exists(ch.Path) && !Directory.Exists(ch.Path)) missingChapter++;
            }
            if (card.ItemCount != list.Count) { problems++; Console.WriteLine($"  ! comic #{card.Id} chapter count mismatch"); }
        }
        Console.WriteLine($"  comics={comics.Count} chapters={chapters} read={read} started={started} from web pages={fromWeb} (not found on disk {missingChapter}); " +
                          $"continue reading={lib.Chapters.InProgress(p.Id, 16).Count}");
    }
    Console.WriteLine($"Checked in {sw.ElapsedMilliseconds} ms, problems: {problems}");
    return problems == 0 ? 0 : 3;
}

int Pictures(List<string> a)
{
    var export = TakeOption(a, "--export");
    var seal = a.Remove("--seal");
    var n = lib.Vault.Count();
    Console.WriteLine($"Pictures: {n.Sealed} encrypted, {n.Plain} plain ({n.PlainBytes / 1048576.0:0.0} MB), {n.Foreign} under a key this library doesn't have");
    Console.WriteLine($"Key file: {(File.Exists(lib.Vault.KeyFile) ? "present" : "missing")}");
    if (seal)
    {
        var r = lib.Vault.SealAll();
        Console.WriteLine($"Sealed {r.Sealed}, already {r.Already}, other key {r.Foreign}, failed {r.Failed}");
        foreach (var e in r.Errors) Console.WriteLine($"  ! {e}");
        if (r.Failed > 0) return 3;
    }
    if (export is not null)
    {
        // Every file of the store, in its own folder structure (assets/cat12/a.jpg -> <dir>/cat12/a.jpg).
        var files = lib.Vault.StoreFiles()
            .Where(f => f.StartsWith(paths.AssetsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(f => new BasicMedia.Core.Data.PictureFile(f, Path.GetDirectoryName(Path.GetRelativePath(paths.AssetsDir, f)) ?? ""))
            .ToList();
        var r = lib.Pictures.Export(files, Path.GetFullPath(export));
        Console.WriteLine($"Exported {r.Exported} to {Path.GetFullPath(export)}; missing {r.Missing}, failed {r.Failed}");
        foreach (var e in r.Errors) Console.WriteLine($"  ! {e}");
        if (r.Failed > 0) return 3;
    }
    return 0;
}

int Sql(string sql)
{
    using var c = lib.Db.Open();
    var rows = c.Query(sql).Cast<IDictionary<string, object?>>().ToList();
    if (rows.Count == 0) { Console.WriteLine("(no rows)"); return 0; }
    Console.WriteLine(string.Join(" | ", rows[0].Keys));
    foreach (var r in rows.Take(200)) Console.WriteLine(string.Join(" | ", r.Values.Select(v => v?.ToString() ?? "NULL")));
    return 0;
}

static string? TakeOption(List<string> a, string name)
{
    var i = a.IndexOf(name);
    if (i < 0 || i + 1 >= a.Count) return null;
    var v = a[i + 1];
    a.RemoveRange(i, 2);
    return v;
}

static bool TakeFlag(List<string> a, string name) => a.Remove(name);

static List<PathRule> TakeRules(List<string> a)
{
    var rules = new List<PathRule>();
    while (TakeOption(a, "--rule") is { } r)
    {
        var eq = r.IndexOf('=');
        if (eq > 0) rules.Add(new PathRule { From = r[..eq], To = r[(eq + 1)..] });
    }
    return rules;
}

/// <summary>Progress that reports on the calling thread (Progress&lt;T&gt; posts to the thread pool in a console app).</summary>
sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
