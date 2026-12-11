using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Import;

public sealed class ImportOptions
{
    public string BundlePath { get; set; } = "";
    /// <summary>Import into this profile; null = create a new one named <see cref="NewProfileName"/>.</summary>
    public long? TargetProfileId { get; set; }
    public string NewProfileName { get; set; } = "BasicMedia";
    public string NewProfilePageStyle { get; set; } = PageStyles.General;
    public List<PathRule> PathRules { get; set; } = [];
    public bool IncludePlaylists { get; set; } = true;
    /// <summary>Also bring web links that no catalog uses (the whole Web library).</summary>
    public bool IncludeAllWebLinks { get; set; } = true;
    public bool IncludeActivity { get; set; } = true;
    public bool IncludeTournaments { get; set; } = true;
    public bool IncludeShelf { get; set; } = true;
    /// <summary>Skip catalogs (and reuse links) already imported into the target profile from the same source.</summary>
    public bool SkipAlreadyImported { get; set; } = true;
}

public sealed record ImportProgress(string Stage, double Percent, string? Detail = null);

public sealed class PathCheck
{
    public string ContainerPrefix { get; set; } = "";
    public string MappedPrefix { get; set; } = "";
    public int Total { get; set; }
    public int Found { get; set; }
}

public sealed class ImportPreview
{
    public required BundleManifest Manifest { get; init; }
    public List<string> Categories { get; } = [];
    public int Catalogs { get; set; }
    public int Playlists { get; set; }
    public int Clips { get; set; }
    public int FileClips { get; set; }
    public int WebClips { get; set; }
    public int WebLinks { get; set; }
    public int GalleryImages { get; set; }
    public int Screenshots { get; set; }
    public long AssetBytes { get; set; }
    public bool HasAssets { get; set; }
    public List<PathCheck> PathChecks { get; } = [];
    public int FilesChecked { get; set; }
    public int FilesFound { get; set; }
    /// <summary>profile name → catalogs already imported there from this source.</summary>
    public Dictionary<string, int> AlreadyImported { get; } = [];
    public List<string> Warnings { get; } = [];
}

public sealed class ImportResult
{
    public long ProfileId { get; set; }
    public string ProfileName { get; set; } = "";
    public int Categories { get; set; }
    public int Catalogs { get; set; }
    public int Playlists { get; set; }
    public int SkippedCatalogs { get; set; }
    public int Clips { get; set; }
    public int WebLinks { get; set; }
    public int ReusedWebLinks { get; set; }
    public int Sections { get; set; }
    public int GalleryImages { get; set; }
    public int Screenshots { get; set; }
    public int Bookmarks { get; set; }
    public int Journal { get; set; }
    public int Tags { get; set; }
    public int Edits { get; set; }
    public int Activity { get; set; }
    public int Tournaments { get; set; }
    public int AssetsCopied { get; set; }
    public int AssetsReused { get; set; }
    public long AssetBytes { get; set; }
    public int MissingAssets { get; set; }
    public int MissingFiles { get; set; }
    public TimeSpan Elapsed { get; set; }
    public List<string> Warnings { get; } = [];
}

/// <summary>Imports a BasicMedia (Docker) export into BasicMedia Desktop. Format: Docker repo docs/EXPORT-FORMAT.md.</summary>
public sealed class BasicMediaImporter(Library lib)
{
    // ---- preview --------------------------------------------------------------------------------

    public ImportPreview Preview(string bundlePath, IEnumerable<PathRule>? rules = null)
    {
        using var bundle = ExportBundle.Open(bundlePath);
        using var doc = bundle.ReadData();
        var root = doc.RootElement;
        var tables = root.GetProperty("tables");
        var mapper = new PathMapper(bundle.Manifest.Source?.MediaBase, rules);
        var pv = new ImportPreview { Manifest = bundle.Manifest };

        foreach (var name in CategoryNames(root)) pv.Categories.Add(name);
        foreach (var p in Rows(tables, "playlists")) { if (p.B("is_catalog")) pv.Catalogs++; else pv.Playlists++; }
        foreach (var i in Rows(tables, "playlist_items")) { pv.Clips++; if (i.S("source_type") == "url") pv.WebClips++; else pv.FileClips++; }
        pv.WebLinks = Rows(tables, "web_items").Count();
        pv.GalleryImages = Rows(tables, "catalog_images").Count();
        pv.Screenshots = Rows(tables, "clip_screenshots").Count();
        pv.AssetBytes = bundle.Manifest.Count("assetBytes");
        pv.HasAssets = bundle.Manifest.Options?.IncludeAssets ?? true;
        if (!pv.HasAssets) pv.Warnings.Add("This export has no images inside. Images are copied from their original location when it is reachable from this PC.");

        // Check where file clips land after path mapping, grouped by their top folders.
        var groups = new Dictionary<string, PathCheck>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in Rows(tables, "playlist_items"))
        {
            var p = i.S("path");
            if (i.S("source_type") != "file" || string.IsNullOrEmpty(p)) continue;
            var key = PrefixOf(p, 3);
            if (!groups.TryGetValue(key, out var g))
                groups[key] = g = new PathCheck { ContainerPrefix = key, MappedPrefix = mapper.Map(key) ?? key };
            g.Total++;
            pv.FilesChecked++;
            if (File.Exists(mapper.Map(p))) { g.Found++; pv.FilesFound++; }
        }
        pv.PathChecks.AddRange(groups.Values.OrderByDescending(g => g.Total));
        if (pv.FilesChecked > 0 && pv.FilesFound < pv.FilesChecked)
            pv.Warnings.Add($"{pv.FilesChecked - pv.FilesFound} of {pv.FilesChecked} file clips were not found at their mapped path. They import anyway (shown as missing); add a path rule if a drive letter or folder changed.");

        using var c = lib.Db.Open();
        var refs = Rows(tables, "playlists").Select(p => $"bm:playlist:{p.Id}").ToHashSet();
        foreach (var (profile, sref) in c.Query<(string, string)>("SELECT p.name, k.source_ref FROM catalogs k JOIN profiles p ON p.id = k.profile_id WHERE k.source_ref LIKE 'bm:playlist:%'"))
            if (refs.Contains(sref)) pv.AlreadyImported[profile] = pv.AlreadyImported.GetValueOrDefault(profile) + 1;
        return pv;
    }

    // ---- run ------------------------------------------------------------------------------------

    public ImportResult Run(ImportOptions opt, IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var bundle = ExportBundle.Open(opt.BundlePath);
        progress?.Report(new("Reading export", 1));
        using var doc = bundle.ReadData();
        var run = new ImportRun(lib, bundle, doc.RootElement, opt, progress, ct);
        try
        {
            run.Execute();
        }
        catch
        {
            run.RollbackFiles();
            throw;
        }
        run.Result.Elapsed = sw.Elapsed;
        progress?.Report(new("Done", 100));
        return run.Result;
    }

    // ---- shared helpers ---------------------------------------------------------------------------

    internal static IEnumerable<Row> Rows(JsonElement tables, string name) =>
        tables.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().Select(e => new Row(e)) : [];

    internal static List<string> CategoryNames(JsonElement root)
    {
        var names = new List<string>();
        if (root.TryGetProperty("settings", out var s) && s.TryGetProperty("catalogTypes", out var types) && types.ValueKind == JsonValueKind.Array)
            foreach (var t in types.EnumerateArray()) if (t.GetString() is { Length: > 0 } n && !names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        foreach (var p in Rows(root.GetProperty("tables"), "playlists"))
            if (p.S("catalog_type") is { Length: > 0 } n && !names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
        return names;
    }

    private static string PrefixOf(string p, int segments)
    {
        var parts = p.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', parts.Take(Math.Min(segments, Math.Max(1, parts.Length - 1))));
    }

    /// <summary>One raw exported row (node-postgres JSON: ids as strings, JSONB as JSON).</summary>
    internal readonly struct Row(JsonElement e)
    {
        public JsonElement Raw => e;
        private bool Get(string k, out JsonElement v) => e.TryGetProperty(k, out v) && v.ValueKind != JsonValueKind.Null;

        public long Id => L("id") ?? 0;

        public string? S(string k) => Get(k, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => v.GetRawText(),
            }
            : null;

        public long? L(string k)
        {
            if (!Get(k, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out var n) ? n : (long)v.GetDouble();
            return long.TryParse(v.GetString(), out var p) ? p : null;
        }

        public int I(string k, int def = 0) => (int)(L(k) ?? def);

        public double D(string k, double def = 0)
        {
            if (!Get(k, out var v)) return def;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            return double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : def;
        }

        public bool B(string k) => Get(k, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetDouble() != 0));

        /// <summary>A JSON column (object/array) as text; strings holding JSON pass through.</summary>
        public string J(string k, string def)
        {
            if (!Get(k, out var v)) return def;
            return v.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? v.GetRawText() : v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;
        }
    }

    /// <summary>One import run: owns the transaction, id maps and the copied files (for rollback).</summary>
    private sealed class ImportRun
    {
        private readonly Library _lib;
        private readonly ExportBundle _bundle;
        private readonly JsonElement _root;
        private readonly JsonElement _tables;
        private readonly ImportOptions _opt;
        private readonly IProgress<ImportProgress>? _progress;
        private readonly CancellationToken _ct;
        private readonly PathMapper _mapper;
        private readonly Dictionary<string, JsonElement> _assets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> _assetDone = new(StringComparer.Ordinal);
        private readonly List<string> _createdFiles = [];
        private readonly Dictionary<long, long> _catalogs = [], _sections = [], _items = [], _web = [], _entrants = [];
        private readonly HashSet<long> _skippedCatalogs = [];
        private readonly HashSet<long> _newWeb = [];
        private readonly Dictionary<string, long> _categories = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Some of this export is already in the profile: history without a home (deleted links/catalogs) was brought the first time.</summary>
        private bool Reimport => Result.SkippedCatalogs > 0 || Result.ReusedWebLinks > 0;
        private int _assetTotal, _assetSeen;
        private SqliteConnection _c = null!;
        private SqliteTransaction _t = null!;
        public ImportResult Result { get; } = new();

        public ImportRun(Library lib, ExportBundle bundle, JsonElement root, ImportOptions opt, IProgress<ImportProgress>? progress, CancellationToken ct)
        {
            _lib = lib; _bundle = bundle; _root = root; _opt = opt; _progress = progress; _ct = ct;
            _tables = root.GetProperty("tables");
            _mapper = new PathMapper(bundle.Manifest.Source?.MediaBase, opt.PathRules);
            if (root.TryGetProperty("assets", out var a) && a.ValueKind == JsonValueKind.Object)
                foreach (var p in a.EnumerateObject()) _assets[p.Name] = p.Value;
            _assetTotal = Math.Max(1, _assets.Count);
        }

        private void Report(string stage, double pct, string? detail = null) => _progress?.Report(new(stage, Math.Clamp(pct, 0, 100), detail));
        private IEnumerable<Row> Rows(string t) => BasicMediaImporter.Rows(_tables, t);
        private long Insert(string sql, object args) => _c.ExecuteScalar<long>(sql, args, _t);
        private void Exec(string sql, object args) => _c.Execute(sql, args, _t);

        public void Execute()
        {
            using var c = _lib.Db.Open();
            using var t = c.BeginTransaction();
            _c = c; _t = t;

            var profileId = ResolveProfile();
            Result.ProfileId = profileId;

            Report("Categories", 4);
            ImportCategories(profileId);
            Report("Web links", 6);
            ImportWebItems(profileId);
            Report("Catalogs", 12);
            ImportCatalogs(profileId);
            Report("Sections", 16);
            ImportSections();
            Report("Clips", 18);
            ImportItems();
            Report("Covers & backdrops", 24);
            ImportCatalogImagesRefs();
            Report("Gallery images", 30);
            ImportGallery(profileId);
            Report("Screenshots", 60);
            ImportScreenshots();
            Report("Tags, bookmarks, journal", 92);
            ImportTagsBookmarksJournal();
            ImportEditsActivityEvents(profileId);
            if (_opt.IncludeTournaments) ImportTournaments(profileId);
            if (_opt.IncludeShelf) ImportShelf(profileId);
            ImportPrefs(profileId);

            Result.MissingFiles = _items.Count == 0 ? 0 : CountMissingFiles();
            Exec("INSERT INTO imports(at, source_file, format, version, exported_at, profile_id, summary) VALUES(@now, @src, @fmt, @ver, @exp, @profileId, @summary)", new
            {
                now = Db.Now(), src = _bundle.SourcePath, fmt = _bundle.Manifest.Format, ver = _bundle.Manifest.Version,
                exp = _bundle.Manifest.ExportedAt, profileId, summary = Json.Write(Result),
            });
            Report("Saving", 98);
            _ct.ThrowIfCancellationRequested();
            t.Commit();
        }

        public void RollbackFiles()
        {
            foreach (var f in _createdFiles) { try { File.Delete(f); } catch { } }
        }

        private long ResolveProfile()
        {
            if (_opt.TargetProfileId is long id)
            {
                Result.ProfileName = _c.ExecuteScalar<string?>("SELECT name FROM profiles WHERE id=@id", new { id }, _t)
                    ?? throw new InvalidOperationException("Target profile not found.");
                return id;
            }
            var name = string.IsNullOrWhiteSpace(_opt.NewProfileName) ? "BasicMedia" : _opt.NewProfileName.Trim();
            Result.ProfileName = name;
            var pos = _c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM profiles", transaction: _t);
            return Insert("INSERT INTO profiles(name, icon, color, page_style, position, created_at) VALUES(@name, '', '#22C55E', @style, @pos, @now) RETURNING id",
                new { name, style = PageStyles.Normalize(_opt.NewProfilePageStyle), pos, now = Db.Now() });
        }

        private void ImportCategories(long profileId)
        {
            var typeFields = _root.TryGetProperty("settings", out var s) && s.TryGetProperty("typeFields", out var tf) && tf.ValueKind == JsonValueKind.Object ? tf : default;
            var pos = _c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM categories WHERE profile_id=@profileId", new { profileId }, _t);
            foreach (var name in CategoryNames(_root))
            {
                var existing = _c.ExecuteScalar<long?>("SELECT id FROM categories WHERE profile_id=@profileId AND name=@name COLLATE NOCASE", new { profileId, name }, _t);
                if (existing is long id) { _categories[name] = id; continue; }
                var fields = typeFields.ValueKind == JsonValueKind.Object && typeFields.TryGetProperty(name, out var f) && f.ValueKind == JsonValueKind.Array ? f.GetRawText() : "[]";
                _categories[name] = Insert("INSERT INTO categories(profile_id, name, fields, position, created_at) VALUES(@profileId, @name, @fields, @pos, @now) RETURNING id",
                    new { profileId, name, fields, pos = ++pos, now = Db.Now() });
                Result.Categories++;
            }
        }

        private void ImportWebItems(long profileId)
        {
            HashSet<long>? used = null;
            if (!_opt.IncludeAllWebLinks)
                used = Rows("playlist_items").Select(i => i.L("web_item_id")).Where(x => x is not null).Select(x => x!.Value).ToHashSet();
            var existing = _opt.SkipAlreadyImported
                ? _c.Query<(string, long)>("SELECT source_ref, id FROM web_items WHERE profile_id=@profileId AND source_ref IS NOT NULL", new { profileId }, _t)
                    .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2)
                : [];
            foreach (var w in Rows("web_items"))
            {
                if (used is not null && !used.Contains(w.Id)) continue;
                var sref = $"bm:web:{w.Id}";
                if (existing.TryGetValue(sref, out var have)) { _web[w.Id] = have; Result.ReusedWebLinks++; continue; }
                _web[w.Id] = Insert("""
                    INSERT INTO web_items(profile_id, url, title, provider, video_id, thumbnail, duration, uploader, status, error,
                                          download_path, download_status, bucket, position, last_check, created_at, source_ref)
                    VALUES(@profileId, @url, @title, @provider, @videoId, @thumbnail, @duration, @uploader, @status, @error,
                           @downloadPath, @downloadStatus, @bucket, @position, @lastCheck, @createdAt, @sref) RETURNING id
                    """, new
                {
                    profileId, url = w.S("url") ?? "", title = w.S("title"), provider = w.S("provider"), videoId = w.S("video_id"),
                    thumbnail = w.S("thumbnail"), duration = w.D("duration"), uploader = w.S("uploader"), status = w.S("status") ?? "ready",
                    error = w.S("error"), downloadPath = _mapper.Map(w.S("download_path")),
                    downloadStatus = w.S("download_status") ?? "none", bucket = w.S("bucket") ?? "web1", position = w.I("position"),
                    lastCheck = w.S("last_check"), createdAt = w.S("created_at") ?? Db.Now(), sref,
                });
                _newWeb.Add(w.Id);
                Result.WebLinks++;
            }
        }

        private void ImportCatalogs(long profileId)
        {
            var existing = _opt.SkipAlreadyImported
                ? _c.Query<string>("SELECT source_ref FROM catalogs WHERE profile_id=@profileId AND source_ref IS NOT NULL", new { profileId }, _t).ToHashSet()
                : [];
            foreach (var p in Rows("playlists"))
            {
                var isCatalog = p.B("is_catalog");
                if (!isCatalog && !_opt.IncludePlaylists) { _skippedCatalogs.Add(p.Id); continue; }
                var sref = $"bm:playlist:{p.Id}";
                if (existing.Contains(sref)) { _skippedCatalogs.Add(p.Id); Result.SkippedCatalogs++; continue; }
                long? categoryId = p.S("catalog_type") is { Length: > 0 } type && _categories.TryGetValue(type, out var cid) ? cid : null;
                _catalogs[p.Id] = Insert("""
                    INSERT INTO catalogs(profile_id, category_id, kind, name, description, backdrop_opts, fields, rating, favorite,
                                         exclude_from_rankings, view_prefs, open_count, last_opened_at, created_at, updated_at, source_ref)
                    VALUES(@profileId, @categoryId, @kind, @name, @description, @backdropOpts, @fields, @rating, @favorite,
                           @exclude, @viewPrefs, @openCount, @lastOpened, @createdAt, @updatedAt, @sref) RETURNING id
                    """, new
                {
                    profileId, categoryId, kind = isCatalog ? "catalog" : "playlist", name = p.S("name") ?? "Untitled",
                    description = p.S("description"), backdropOpts = p.J("backdrop_opts", "{}"), fields = p.J("fields", "{}"),
                    rating = p.I("rating"), favorite = p.B("favorite"), exclude = p.B("exclude_from_rankings"),
                    viewPrefs = CatalogViewPrefs(p.Id), openCount = p.I("open_count"), lastOpened = p.S("last_opened_at"),
                    createdAt = p.S("created_at") ?? Db.Now(), updatedAt = p.S("updated_at") ?? Db.Now(), sref,
                });
                if (isCatalog) Result.Catalogs++; else Result.Playlists++;
            }
        }

        private void ImportSections()
        {
            foreach (var s in Rows("catalog_sections"))
            {
                if (!_catalogs.TryGetValue(s.L("playlist_id") ?? 0, out var catalogId)) continue;
                _sections[s.Id] = Insert("INSERT INTO sections(catalog_id, name, description, position, created_at) VALUES(@catalogId, @name, @description, @position, @createdAt) RETURNING id",
                    new { catalogId, name = s.S("name") ?? "Section", description = s.S("description"), position = s.I("position"), createdAt = s.S("created_at") ?? Db.Now() });
                Result.Sections++;
            }
        }

        private void ImportItems()
        {
            foreach (var i in Rows("playlist_items"))
            {
                _ct.ThrowIfCancellationRequested();
                if (!_catalogs.TryGetValue(i.L("playlist_id") ?? 0, out var catalogId)) continue;
                var isUrl = i.S("source_type") == "url";
                long? webId = isUrl && i.L("web_item_id") is long w && _web.TryGetValue(w, out var nw) ? nw : null;
                long? sectionId = i.L("section_id") is long s && _sections.TryGetValue(s, out var ns) ? ns : null;
                _items[i.Id] = Insert("""
                    INSERT INTO items(catalog_id, position, source_type, path, url, web_item_id, title, section_id, rating, note, watched,
                                      favorite, tags, reactions, progress, elo, elo_matches, cover_is_shot, open_count, last_opened_at,
                                      added_at, source_ref)
                    VALUES(@catalogId, @position, @sourceType, @path, @url, @webId, @title, @sectionId, @rating, @note, @watched,
                           @favorite, @tags, @reactions, @progress, @elo, @eloMatches, @coverIsShot, @openCount, @lastOpened,
                           @addedAt, @sref) RETURNING id
                    """, new
                {
                    catalogId, position = i.I("position"), sourceType = isUrl ? "url" : "file", path = isUrl ? null : _mapper.Map(i.S("path")),
                    url = i.S("url"), webId, title = i.S("title"), sectionId, rating = i.I("rating"), note = i.S("note"),
                    watched = i.B("watched"), favorite = i.B("favorite"), tags = i.J("tags", "[]"), reactions = i.J("reactions", "[]"),
                    progress = i.D("progress"), elo = i.D("elo", 1000), eloMatches = i.I("elo_matches"), coverIsShot = i.B("cover_is_shot"),
                    openCount = i.I("open_count"), lastOpened = i.S("last_opened_at"), addedAt = i.S("added_at") ?? Db.Now(), sref = $"bm:item:{i.Id}",
                });
                Result.Clips++;
            }
            // Spotlights point at clips, so they're set once clips have their new ids.
            foreach (var p in Rows("playlists"))
                if (_catalogs.TryGetValue(p.Id, out var cid) && p.L("spotlight_item_id") is long sp && _items.TryGetValue(sp, out var ni))
                    Exec("UPDATE catalogs SET spotlight_item_id=@ni WHERE id=@cid", new { ni, cid });
        }

        /// <summary>Covers, backdrops, section covers and clip covers — after every catalog has its new id.</summary>
        private void ImportCatalogImagesRefs()
        {
            foreach (var p in Rows("playlists"))
            {
                if (!_catalogs.TryGetValue(p.Id, out var cid)) continue;
                var cover = Asset(p.S("cover_path"));
                var backdrop = Asset(p.S("backdrop_path"));
                if (cover is not null || backdrop is not null)
                    Exec("UPDATE catalogs SET cover_path=@cover, backdrop_path=@backdrop WHERE id=@cid", new { cover, backdrop, cid });
            }
            foreach (var s in Rows("catalog_sections"))
                if (_sections.TryGetValue(s.Id, out var sid) && Asset(s.S("cover_path")) is { } sc)
                    Exec("UPDATE sections SET cover_path=@sc WHERE id=@sid", new { sc, sid });
            foreach (var i in Rows("playlist_items"))
                if (_items.TryGetValue(i.Id, out var iid) && i.S("cover_path") is { } cp && Asset(cp) is { } ic)
                    Exec("UPDATE items SET cover_path=@ic WHERE id=@iid", new { ic, iid });
        }

        private void ImportGallery(long profileId)
        {
            foreach (var g in Rows("catalog_images"))
            {
                _ct.ThrowIfCancellationRequested();
                var old = g.L("playlist_id");
                long? catalogId = null;
                if (old is long o) { if (!_catalogs.TryGetValue(o, out var n)) continue; catalogId = n; }
                var rel = Asset(g.S("path"));
                if (rel is null) continue;
                if (catalogId is null && _c.ExecuteScalar<long>("SELECT COUNT(*) FROM gallery_images WHERE catalog_id IS NULL AND profile_id=@profileId AND path=@rel",
                        new { profileId, rel }, _t) > 0) continue; // unassigned image already brought by an earlier import
                Exec("INSERT INTO gallery_images(catalog_id, profile_id, path, position, added_at) VALUES(@catalogId, @profileId, @rel, @position, @addedAt)",
                    new { catalogId, profileId, rel, position = g.I("position"), addedAt = g.S("added_at") ?? Db.Now() });
                Result.GalleryImages++;
            }
        }

        private void ImportScreenshots()
        {
            foreach (var s in Rows("clip_screenshots"))
            {
                _ct.ThrowIfCancellationRequested();
                if (!_items.TryGetValue(s.L("item_id") ?? 0, out var itemId)) continue;
                var rel = Asset(s.S("path"));
                if (rel is null) continue;
                Exec("INSERT INTO screenshots(item_id, catalog_id, path, t, created_at) VALUES(@itemId, (SELECT catalog_id FROM items WHERE id=@itemId), @rel, @t, @createdAt)",
                    new { itemId, rel, t = s.D("t"), createdAt = s.S("created_at") ?? Db.Now() });
                Result.Screenshots++;
            }
        }

        private void ImportTagsBookmarksJournal()
        {
            var tagNames = Rows("tags").ToDictionary(t => t.Id, t => (t.S("name") ?? "").Trim().ToLowerInvariant());
            foreach (var pt in Rows("playlist_tags"))
            {
                if (!_catalogs.TryGetValue(pt.L("playlist_id") ?? 0, out var cid)) continue;
                if (!tagNames.TryGetValue(pt.L("tag_id") ?? 0, out var name) || name.Length == 0) continue;
                var tagId = Insert("INSERT INTO tags(name) VALUES(@name) ON CONFLICT(name) DO UPDATE SET name=excluded.name RETURNING id", new { name });
                Exec("INSERT OR IGNORE INTO catalog_tags(catalog_id, tag_id) VALUES(@cid, @tagId)", new { cid, tagId });
                Result.Tags++;
            }
            foreach (var b in Rows("clip_bookmarks"))
                if (_items.TryGetValue(b.L("item_id") ?? 0, out var iid))
                {
                    Exec("INSERT INTO bookmarks(item_id, t, note, created_at) VALUES(@iid, @t, @note, @createdAt)", new { iid, t = b.D("t"), note = b.S("note"), createdAt = b.S("created_at") ?? Db.Now() });
                    Result.Bookmarks++;
                }
            foreach (var j in Rows("catalog_journal"))
                if (_catalogs.TryGetValue(j.L("playlist_id") ?? 0, out var cid))
                {
                    Exec("INSERT INTO journal(catalog_id, body, at) VALUES(@cid, @body, @at)", new { cid, body = j.S("body") ?? "", at = j.S("at") ?? Db.Now() });
                    Result.Journal++;
                }
        }

        private void ImportEditsActivityEvents(long profileId)
        {
            var pos = _c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM edit_items", transaction: _t);
            foreach (var e in Rows("edit_items").OrderBy(e => e.I("position")))
                if (_items.TryGetValue(e.L("item_id") ?? 0, out var iid))
                {
                    Exec("INSERT OR IGNORE INTO edit_items(item_id, position, added_at) VALUES(@iid, @pos, @addedAt)", new { iid, pos = ++pos, addedAt = e.S("added_at") ?? Db.Now() });
                    Result.Edits++;
                }
            if (_opt.IncludeActivity)
            {
                var exportedCatalogs = Rows("playlists").Select(p => p.Id).ToHashSet();
                foreach (var a in Rows("activity_log"))
                {
                    var old = a.L("playlist_id") ?? 0;
                    long? cid = null, iid = null;
                    if (_catalogs.TryGetValue(old, out var nc))
                    {
                        cid = nc;
                        iid = a.L("item_id") is long o && _items.TryGetValue(o, out var n) ? n : null;
                    }
                    // A catalog that was deleted in BasicMedia: keep the open for the heatmap, unlinked.
                    else if (exportedCatalogs.Contains(old) || Reimport) continue;
                    Exec("INSERT INTO activity(at, kind, catalog_id, item_id) VALUES(@at, @kind, @cid, @iid)", new { at = a.S("at") ?? Db.Now(), kind = a.S("kind") ?? "catalog_open", cid, iid });
                    Result.Activity++;
                }
            }
            var exportedWeb = Rows("web_items").Select(w => w.Id).ToHashSet();
            foreach (var ev in Rows("web_item_events"))
            {
                long? wid = null;
                if (ev.L("web_item_id") is long o && exportedWeb.Contains(o))
                {
                    if (!_newWeb.Contains(o)) continue; // link reused from an earlier import, or filtered out
                    wid = _web[o];
                }
                else if (Reimport || !_opt.IncludeAllWebLinks) continue; // history of deleted links: first import only
                Exec("INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, detail, at) VALUES(@wid, @profileId, @url, @title, @provider, @event, @detail, @at)",
                    new { wid, profileId, url = ev.S("url") ?? "", title = ev.S("title"), provider = ev.S("provider"), @event = ev.S("event") ?? "added", detail = ev.S("detail"), at = ev.S("at") ?? Db.Now() });
            }
        }

        private void ImportTournaments(long profileId)
        {
            var tmap = new Dictionary<long, long>();
            var existing = _c.Query<string>("SELECT source_ref FROM tournaments WHERE profile_id=@profileId AND source_ref IS NOT NULL", new { profileId }, _t).ToHashSet();
            foreach (var t in Rows("tournaments"))
            {
                if (existing.Contains($"bm:tournament:{t.Id}")) continue;
                long? champ = t.L("champion_item_id") is long a && _items.TryGetValue(a, out var na) ? na : null;
                long? runner = t.L("runnerup_item_id") is long b && _items.TryGetValue(b, out var nb) ? nb : null;
                tmap[t.Id] = Insert("""
                    INSERT INTO tournaments(profile_id, name, size, mode, scope, filters, status, champion_item_id, runnerup_item_id, created_at, completed_at, source_ref)
                    VALUES(@profileId, @name, @size, @mode, @scope, @filters, @status, @champ, @runner, @createdAt, @completedAt, @sref) RETURNING id
                    """, new
                {
                    profileId, name = t.S("name"), size = t.I("size"), mode = t.S("mode") ?? "single", scope = t.S("scope") ?? "all",
                    filters = t.J("filters", "{}"), status = t.S("status") ?? "active", champ, runner,
                    createdAt = t.S("created_at") ?? Db.Now(), completedAt = t.S("completed_at"), sref = $"bm:tournament:{t.Id}",
                });
                Result.Tournaments++;
            }
            foreach (var e in Rows("tournament_entrants"))
            {
                if (!tmap.TryGetValue(e.L("tournament_id") ?? 0, out var tid)) continue;
                long? iid = e.L("item_id") is long a && _items.TryGetValue(a, out var na) ? na : null;
                long? cid = e.L("playlist_id") is long b && _catalogs.TryGetValue(b, out var nb) ? nb : null;
                long? wid = e.L("web_item_id") is long w && _web.TryGetValue(w, out var nw) ? nw : null;
                _entrants[e.Id] = Insert("""
                    INSERT INTO tournament_entrants(tournament_id, item_id, catalog_id, seed, wins, losses, placement, eliminated, out_order,
                                                    name, path, source_type, web_item_id, catalog_name)
                    VALUES(@tid, @iid, @cid, @seed, @wins, @losses, @placement, @eliminated, @outOrder, @name, @path, @sourceType, @wid, @catalogName) RETURNING id
                    """, new
                {
                    tid, iid, cid, seed = e.I("seed"), wins = e.I("wins"), losses = e.I("losses"), placement = e.L("placement"),
                    eliminated = e.B("eliminated"), outOrder = e.L("out_order"), name = e.S("name"), path = _mapper.Map(e.S("path")),
                    sourceType = e.S("source_type"), wid, catalogName = e.S("catalog_name"),
                });
            }
            foreach (var m in Rows("tournament_matches"))
            {
                if (!tmap.TryGetValue(m.L("tournament_id") ?? 0, out var tid)) continue;
                long? E(string k) => m.L(k) is long o && _entrants.TryGetValue(o, out var n) ? n : null;
                Exec("""
                    INSERT INTO tournament_matches(tournament_id, idx, bracket, round, slot, seed_a, seed_b, a_entrant_id, b_entrant_id,
                                                   winner_entrant_id, win_to_idx, win_to_slot, lose_to_idx, lose_to_slot, reset_idx, status, created_at)
                    VALUES(@tid, @idx, @bracket, @round, @slot, @seedA, @seedB, @a, @b, @winner, @winTo, @winSlot, @loseTo, @loseSlot, @reset, @status, @createdAt)
                    """, new
                {
                    tid, idx = m.I("idx"), bracket = m.S("bracket") ?? "W", round = m.I("round"), slot = m.I("slot"),
                    seedA = m.L("seed_a"), seedB = m.L("seed_b"), a = E("a_entrant_id"), b = E("b_entrant_id"), winner = E("winner_entrant_id"),
                    winTo = m.L("win_to_idx"), winSlot = m.S("win_to_slot"), loseTo = m.L("lose_to_idx"), loseSlot = m.S("lose_to_slot"),
                    reset = m.L("reset_idx"), status = m.S("status") ?? "pending", createdAt = m.S("created_at") ?? Db.Now(),
                });
            }
        }

        private void ImportShelf(long profileId)
        {
            foreach (var f in Rows("file_buckets"))
                if (_mapper.Map(f.S("path")) is { Length: > 0 } p)
                    Exec("""
                        INSERT INTO file_marks(path, bucket, position, added_at, profile_id) VALUES(@p, @bucket, @position, @addedAt, @profileId)
                        ON CONFLICT(path) DO UPDATE SET profile_id = excluded.profile_id WHERE file_marks.profile_id IS NULL
                        """,
                        new { p, bucket = f.S("bucket") ?? "browse2", position = f.I("position"), addedAt = f.S("added_at") ?? Db.Now(), profileId });
        }

        // ---- browser view prefs -> profile prefs, saved views, per-catalog view ------------------

        private JsonElement Prefs => _root.TryGetProperty("clientPrefs", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;

        private string? Pref(string key) => Prefs.ValueKind == JsonValueKind.Object && Prefs.TryGetProperty(key, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Null or JsonValueKind.Undefined => null, _ => v.GetRawText() }
            : null;

        private string CatalogViewPrefs(long oldId)
        {
            var view = Pref($"bm.cat.{oldId}.clipView");
            var size = Pref($"bm.cat.{oldId}.clipSize");
            var sort = Pref($"bm.cat.{oldId}.clipSort");
            var rev = Pref($"bm.cat.{oldId}.clipSortRev");
            if (view is null && size is null && sort is null && rev is null) return "{}";
            return Json.Write(new Dictionary<string, object?>
            {
                ["view"] = view, ["size"] = size, ["sort"] = sort, ["sortRev"] = rev == "true",
            }.Where(kv => kv.Value is not null).ToDictionary());
        }

        private void ImportPrefs(long profileId)
        {
            if (Prefs.ValueKind != JsonValueKind.Object) return;
            var current = Json.Read<Dictionary<string, JsonElement>>(_c.ExecuteScalar<string>("SELECT prefs FROM profiles WHERE id=@profileId", new { profileId }, _t)) ?? [];
            var prefs = current.ToDictionary(k => k.Key, k => (object?)k.Value);
            if (Pref("bm.catalog.tile") is { } tile) prefs["tile"] = tile;
            if (Pref("bm.catalog.aspect") is { } aspect) prefs["aspect"] = aspect;
            if (Pref("bm.catalog.sort") is { } sort) prefs["sort"] = sort;
            if (Pref("bm.catalog.typeFilter") is { } tf && tf != "all") prefs["category"] = tf;
            Exec("UPDATE profiles SET prefs=@p WHERE id=@profileId", new { p = Json.Write(prefs), profileId });

            if (Prefs.TryGetProperty("bm.catalog.savedViews", out var views) && views.ValueKind == JsonValueKind.Array)
            {
                var have = _c.Query<string>("SELECT name FROM saved_views WHERE profile_id=@profileId", new { profileId }, _t).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var pos = _c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM saved_views WHERE profile_id=@profileId", new { profileId }, _t);
                foreach (var v in views.EnumerateArray())
                {
                    if (v.ValueKind != JsonValueKind.Object) continue;
                    var r = new Row(v);
                    if (!have.Add(r.S("name") ?? "View")) continue;
                    var spec = new Dictionary<string, object?>
                    {
                        ["category"] = r.S("typeFilter") ?? "all",
                        ["minRating"] = r.I("minRating"),
                        ["sort"] = r.S("sortBy") ?? "recent",
                        ["tags"] = v.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array ? tg.EnumerateArray().Select(x => x.GetString()).ToList() : new List<string?>(),
                    };
                    Exec("INSERT INTO saved_views(profile_id, name, spec, position, created_at) VALUES(@profileId, @name, @spec, @pos, @now)",
                        new { profileId, name = r.S("name") ?? "View", spec = Json.Write(spec), pos = ++pos, now = Db.Now() });
                }
            }
        }

        private int CountMissingFiles() =>
            _c.Query<string>("SELECT path FROM items WHERE source_type='file' AND path IS NOT NULL AND id IN (SELECT value FROM json_each(@ids))",
                new { ids = Json.Write(_items.Values.ToList()) }, _t).Count(p => !File.Exists(p));

        // ---- assets ---------------------------------------------------------------------------------

        private static readonly Regex CatDir = new(@"^cat(\d+)/(.+)$", RegexOptions.CultureInvariant);

        /// <summary>Bring one stored image into the asset store; returns its new relative path (null if unavailable).</summary>
        private string? Asset(string? abs)
        {
            if (string.IsNullOrWhiteSpace(abs)) return null;
            if (_assetDone.TryGetValue(abs, out var done)) return done;
            string? result = null;
            var host = _mapper.Map(abs);
            if (_assets.TryGetValue(abs, out var a) && !(a.TryGetProperty("missing", out var miss) && miss.ValueKind == JsonValueKind.True))
            {
                var entry = a.TryGetProperty("file", out var f) ? f.GetString() : null;
                var included = !(a.TryGetProperty("included", out var inc) && inc.ValueKind == JsonValueKind.False);
                var rel = TargetRel(entry is not null && entry.StartsWith("assets/") ? entry[7..] : Path.GetFileName(abs));
                if (entry is not null && included && _bundle.EntryLength(entry) is not null) result = CopyEntry(entry, rel);
                else if (host is not null && File.Exists(host)) result = CopyFile(host, rel);
            }
            else if (host is not null && File.Exists(host))
            {
                result = CopyFile(host, TargetRel(RelUnderResources(abs) ?? $"imported/{Path.GetFileName(abs)}"));
            }
            if (result is null) Result.MissingAssets++;
            _assetDone[abs] = result;
            _assetSeen++;
            if (_assetSeen % 25 == 0) Report("Images", 30 + 60.0 * _assetSeen / _assetTotal, $"{_assetSeen} of {_assetTotal}");
            return result;
        }

        private string? RelUnderResources(string abs)
        {
            var res = _bundle.Manifest.Source?.ResourcesDir?.TrimEnd('/');
            return res is not null && abs.StartsWith(res + "/", StringComparison.Ordinal) ? abs[(res.Length + 1)..] : null;
        }

        /// <summary>cat&lt;oldId&gt;/x → cat&lt;newId&gt;/x so imported galleries sit with the new catalog.</summary>
        private string TargetRel(string rel)
        {
            var m = CatDir.Match(rel);
            if (!m.Success) return rel;
            var old = long.Parse(m.Groups[1].Value);
            return _catalogs.TryGetValue(old, out var n) ? $"cat{n}/{m.Groups[2].Value}" : $"imported/cat{old}/{m.Groups[2].Value}";
        }

        private string CopyEntry(string entry, string rel) => Place(rel, _bundle.EntryLength(entry) ?? -1, () => _bundle.OpenEntry(entry)!);

        private string CopyFile(string file, string rel) => Place(rel, new FileInfo(file).Length, () => File.OpenRead(file));

        /// <summary>
        /// Write to assets/&lt;rel&gt;, sealed (<see cref="AssetVault"/>); an existing file with the same picture is
        /// reused, a different one gets a unique name.
        /// </summary>
        private string Place(string rel, long length, Func<Stream> open)
        {
            if (AssetStore.HiddenOn(_c, _t)) return PlaceHidden(rel, length, open);
            var target = _lib.Paths.AssetAbs(rel)!;
            var dir = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(dir);
            if (File.Exists(target))
            {
                if (SameContent(target, length, open))
                {
                    Result.AssetsReused++;
                    return _lib.Paths.ToAssetRel(target);
                }
                target = Path.Combine(dir, AppPaths.UniqueFileName(dir, Path.GetFileName(target)));
            }
            byte[] data;
            using (var src = open())
            using (var buffer = new MemoryStream(length > 0 ? (int)Math.Min(length, int.MaxValue) : 0))
            {
                src.CopyTo(buffer);
                data = buffer.ToArray();
            }
            _lib.Vault.WriteAllBytes(target, data);
            _createdFiles.Add(target);
            Result.AssetsCopied++;
            Result.AssetBytes += data.Length;
            return _lib.Paths.ToAssetRel(target);
        }

        /// <summary>
        /// <see cref="Place"/> when the store's names are hidden: a file brought in before under the same name with the
        /// same picture is reused, else the picture gets a random name and <paramref name="rel"/> is remembered.
        /// </summary>
        private string PlaceHidden(string rel, long length, Func<Stream> open)
        {
            foreach (var known in AssetStore.PathsNamed(rel, _c, _t))
            {
                var abs = _lib.Paths.AssetAbs(known)!;
                if (File.Exists(abs) && SameContent(abs, length, open))
                {
                    Result.AssetsReused++;
                    return known;
                }
            }
            var (folder, name) = AssetStore.Split(rel);
            var (target, newRel) = _lib.Store.NewFile(folder, name, _c, _t);
            byte[] data;
            using (var src = open())
            using (var buffer = new MemoryStream(length > 0 ? (int)Math.Min(length, int.MaxValue) : 0))
            {
                src.CopyTo(buffer);
                data = buffer.ToArray();
            }
            _lib.Vault.WriteAllBytes(target, data);
            _createdFiles.Add(target);
            Result.AssetsCopied++;
            Result.AssetBytes += data.Length;
            return newRel;
        }

        /// <summary>Whether the stored file (sealed or not) holds the same picture as the source.</summary>
        private bool SameContent(string file, long length, Func<Stream> open)
        {
            byte[] stored;
            try { stored = _lib.Vault.ReadAllBytes(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            if (length >= 0 && stored.Length != length) return false;
            using var a = new MemoryStream(stored, writable: false);
            using var b = open();
            var ba = new byte[81920];
            var bb = new byte[81920];
            while (true)
            {
                var na = a.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false);
                var nb = b.ReadAtLeast(bb, bb.Length, throwOnEndOfStream: false);
                if (na != nb || !ba.AsSpan(0, na).SequenceEqual(bb.AsSpan(0, nb))) return false;
                if (na == 0) return true;
            }
        }
    }
}
