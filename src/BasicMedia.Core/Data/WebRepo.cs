using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

public sealed class WebRepo(Db db)
{
    /// <summary>Links visible in a profile: its own plus shared ones (profile_id NULL).</summary>
    public List<WebItem> ForProfile(long profileId, string? bucket = null, string? search = null)
    {
        using var c = db.Open();
        return c.Query<WebItem>("""
            SELECT w.*, (SELECT COUNT(*) FROM items i WHERE i.web_item_id = w.id) AS used_in
            FROM web_items w
            WHERE (w.profile_id = @profileId OR w.profile_id IS NULL)
              AND (@bucket IS NULL OR w.bucket = @bucket)
              AND (@search IS NULL OR w.title LIKE @like OR w.url LIKE @like OR w.provider LIKE @like)
            ORDER BY w.bucket, w.position, w.id DESC
            """, new { profileId, bucket, search, like = $"%{search}%" }).ToList();
    }

    public WebItem? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<WebItem>("SELECT * FROM web_items WHERE id=@id", new { id });
    }

    /// <summary>Add a link (metadata pending until a probe fills it). Returns the existing id when the URL is already in the profile.</summary>
    public long Add(long? profileId, string url, string? title = null)
    {
        url = url.Trim();
        using var c = db.Open();
        var existing = c.ExecuteScalar<long?>("SELECT id FROM web_items WHERE url=@url AND (profile_id=@profileId OR (profile_id IS NULL AND @profileId IS NULL))", new { url, profileId });
        if (existing is long id) return id;
        var provider = ProviderOf(url);
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM web_items WHERE profile_id IS @profileId AND bucket='web1'", new { profileId });
        var newId = c.ExecuteScalar<long>("""
            INSERT INTO web_items(profile_id, url, title, provider, status, position, created_at)
            VALUES(@profileId, @url, @title, @provider, 'pending', @pos, @now) RETURNING id
            """, new { profileId, url, title, provider, pos, now = Db.Now() });
        c.Execute("INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, at) VALUES(@newId, @profileId, @url, @title, @provider, 'added', @now)",
            new { newId, profileId, url, title, provider, now = Db.Now() });
        return newId;
    }

    /// <summary>
    /// The ids of these links as the profile sees them (its own first, else shared), once each and in the order given;
    /// links not in the library are left out. Pairs with <see cref="AddMany"/>, whose two lists lose the order.
    /// </summary>
    public List<long> IdsOf(long? profileId, IEnumerable<string> urls)
    {
        using var c = db.Open();
        var ids = new List<long>();
        foreach (var url in urls.Select(u => u.Trim()).Where(u => u.Length > 0).Distinct())
            if (c.ExecuteScalar<long?>("SELECT id FROM web_items WHERE url=@url AND (profile_id IS @profileId OR profile_id IS NULL) ORDER BY profile_id IS NULL LIMIT 1",
                    new { url, profileId }) is long id && !ids.Contains(id))
                ids.Add(id);
        return ids;
    }

    /// <summary>
    /// Add many links to a shelf in one transaction. A link already visible in the profile (its own or shared) is not
    /// added again. Returns the ids of the new links and of the links that were already there.
    /// </summary>
    public (List<long> Added, List<long> Existing) AddMany(long? profileId, IEnumerable<string> urls, string bucket = Shelves.Inbox)
    {
        if (!Shelves.IsValid(bucket)) throw new ArgumentException($"Unknown shelf {bucket}", nameof(bucket));
        var added = new List<long>();
        var existing = new List<long>();
        db.Tx((c, t) =>
        {
            var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM web_items WHERE profile_id IS @profileId AND bucket=@bucket", new { profileId, bucket }, t);
            var now = Db.Now();
            foreach (var raw in urls)
            {
                var url = raw.Trim();
                if (url.Length == 0) continue;
                if (c.ExecuteScalar<long?>("SELECT id FROM web_items WHERE url=@url AND (profile_id IS @profileId OR profile_id IS NULL) LIMIT 1", new { url, profileId }, t) is long have)
                {
                    if (!existing.Contains(have)) existing.Add(have);
                    continue;
                }
                var provider = ProviderOf(url);
                var id = c.ExecuteScalar<long>("""
                    INSERT INTO web_items(profile_id, url, title, provider, status, bucket, position, created_at)
                    VALUES(@profileId, @url, NULL, @provider, 'pending', @bucket, @pos, @now) RETURNING id
                    """, new { profileId, url, provider, bucket, pos = ++pos, now }, t);
                c.Execute("INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, at) VALUES(@id, @profileId, @url, NULL, @provider, 'added', @now)",
                    new { id, profileId, url, provider, now }, t);
                added.Add(id);
            }
        });
        return (added, existing);
    }

    /// <summary>Put links on another shelf. Catalogs keep using them. Returns how many moved.</summary>
    public int MoveTo(IReadOnlyCollection<long> ids, string bucket)
    {
        if (!Shelves.IsValid(bucket)) throw new ArgumentException($"Unknown shelf {bucket}", nameof(bucket));
        if (ids.Count == 0) return 0;
        using var c = db.Open();
        return c.Execute("UPDATE web_items SET bucket=@bucket, position=0 WHERE id IN @ids AND bucket <> @bucket", new { ids, bucket });
    }

    /// <summary>For every link used in the profile's catalogs and playlists: where it is used, by name.</summary>
    public Dictionary<long, List<CatalogRef>> CatalogsOfLinks(long profileId)
    {
        using var c = db.Open();
        var map = new Dictionary<long, List<CatalogRef>>();
        foreach (var (wid, id, name) in c.Query<(long, long, string)>("""
            SELECT DISTINCT i.web_item_id, k.id, k.name FROM items i JOIN catalogs k ON k.id = i.catalog_id
            WHERE k.profile_id = @profileId AND i.web_item_id IS NOT NULL ORDER BY k.name COLLATE NOCASE
            """, new { profileId }))
        {
            if (!map.TryGetValue(wid, out var list)) map[wid] = list = [];
            list.Add(new CatalogRef(id, name));
        }
        return map;
    }

    /// <summary>
    /// Merge links that are the same address into <paramref name="keepId"/>: the catalog clips of the others now play
    /// the kept link, empty details (title, picture, length) are filled from them, then they are deleted.
    /// </summary>
    public int Merge(long keepId, IReadOnlyCollection<long> otherIds)
    {
        var ids = otherIds.Where(x => x != keepId).Distinct().ToList();
        if (ids.Count == 0) return 0;
        return db.Tx((c, t) =>
        {
            var keep = c.QueryFirstOrDefault<WebItem>("SELECT * FROM web_items WHERE id=@keepId", new { keepId }, t);
            if (keep is null) return 0;
            var others = c.Query<WebItem>("SELECT * FROM web_items WHERE id IN @ids", new { ids }, t).ToList();
            if (others.Count == 0) return 0;
            keep.Title ??= others.Select(o => o.Title).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            keep.Thumbnail ??= others.Select(o => o.Thumbnail).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            keep.Uploader ??= others.Select(o => o.Uploader).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            keep.EmbedHtml ??= others.Select(o => o.EmbedHtml).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            keep.Headers ??= others.Select(o => o.Headers).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            if (keep.Duration <= 0) keep.Duration = others.Select(o => o.Duration).FirstOrDefault(d => d > 0);
            if (keep.Status != "ready" && others.Any(o => o.Status == "ready")) { keep.Status = "ready"; keep.Error = null; }
            c.Execute("""
                UPDATE web_items SET title=@Title, thumbnail=@Thumbnail, uploader=@Uploader, embed_html=@EmbedHtml, headers=@Headers,
                  duration=@Duration, status=@Status, error=@Error WHERE id=@Id
                """, keep, t);
            var gone = others.Select(o => o.Id).ToList();
            c.Execute("UPDATE items SET web_item_id=@keepId, url=@url WHERE web_item_id IN @gone", new { keepId, url = keep.Url, gone }, t);
            var now = Db.Now();
            c.Execute("""
                INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, detail, at)
                SELECT id, profile_id, url, title, provider, 'merged', @detail, @now FROM web_items WHERE id IN @gone
                """, new { gone, detail = $"into link {keepId}", now }, t);
            c.Execute("DELETE FROM web_items WHERE id IN @gone", new { gone }, t);
            return gone.Count;
        });
    }

    /// <summary>
    /// The address with what does not change the page left out, for finding the same link added twice: the scheme,
    /// "www.", letter case in the host, a trailing slash and the #fragment. The query string is kept.
    /// </summary>
    public static string DuplicateKey(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return url.Trim();
        var host = u.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.IdnHost[4..] : u.IdnHost;
        var port = u.IsDefaultPort ? "" : ":" + u.Port;
        var path = u.AbsolutePath.Length > 1 ? u.AbsolutePath.TrimEnd('/') : "";
        return $"{host.ToLowerInvariant()}{port}{path}{u.Query}";
    }

    public void Update(WebItem w)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE web_items SET title=@Title, thumbnail=@Thumbnail, duration=@Duration, uploader=@Uploader,
              provider=@Provider, video_id=@VideoId, status=@Status, error=@Error, play_mode=@PlayMode,
              embed_html=@EmbedHtml, headers=@Headers, bucket=@Bucket, download_path=@DownloadPath,
              download_status=@DownloadStatus, last_check=@LastCheck
            WHERE id=@Id
            """, w);
    }

    /// <summary>Where the link's video was saved on this PC (it then plays from there), touching nothing else of the link.</summary>
    public void SetDownload(long id, string? path, string status)
    {
        using var c = db.Open();
        c.Execute("UPDATE web_items SET download_path=@path, download_status=@status WHERE id=@id", new { id, path, status });
    }

    /// <summary>
    /// Save what reading the link's page found (title, picture, length, status) and nothing else, so a link moved to
    /// another shelf or edited while its page was being read keeps that change.
    /// </summary>
    public void UpdateDetails(WebItem w)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE web_items SET title=@Title, thumbnail=@Thumbnail, duration=@Duration, uploader=@Uploader, provider=@Provider,
              video_id=@VideoId, status=@Status, error=@Error, last_check=@LastCheck
            WHERE id=@Id
            """, w);
    }

    /// <summary>Copy the page details <see cref="UpdateDetails"/> saves from one copy of a link to another.</summary>
    public static void CopyDetails(WebItem from, WebItem to)
    {
        to.Title = from.Title;
        to.Thumbnail = from.Thumbnail;
        to.Duration = from.Duration;
        to.Uploader = from.Uploader;
        to.Provider = from.Provider;
        to.VideoId = from.VideoId;
        to.Status = from.Status;
        to.Error = from.Error;
        to.LastCheck = from.LastCheck;
    }

    public void Delete(long id) => DeleteMany([id]);

    /// <summary>
    /// Empties the Dump of a profile like a recycle bin: links a catalog or playlist uses (any profile) leave the Dump for
    /// no shelf (<see cref="Shelves.Filed"/>), so their clips keep playing; the others are deleted from the library.
    /// Returns (kept, deleted).
    /// </summary>
    public (int Kept, int Deleted) ClearDump(long profileId)
    {
        List<long> used, unused;
        using (var c = db.Open())
        {
            var all = c.Query<(long Id, bool Used)>("""
                SELECT w.id, EXISTS (SELECT 1 FROM items i WHERE i.web_item_id = w.id) FROM web_items w
                WHERE (w.profile_id = @profileId OR w.profile_id IS NULL) AND w.bucket = 'dump'
                """, new { profileId }).ToList();
            used = all.Where(x => x.Used).Select(x => x.Id).ToList();
            unused = all.Where(x => !x.Used).Select(x => x.Id).ToList();
        }
        if (used.Count > 0)
        {
            using var c = db.Open();
            c.Execute("UPDATE web_items SET bucket=@filed, position=0 WHERE id IN @used", new { used, filed = Shelves.Filed });
        }
        DeleteMany(unused); // none of them is used by a clip, so no clip goes
        return (used.Count, unused.Count);
    }

    /// <summary>Delete links from the library; the catalog clips that use them go too.</summary>
    public void DeleteMany(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        db.Tx((c, t) =>
        {
            c.Execute("""
                INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, at)
                SELECT id, profile_id, url, title, provider, 'deleted', @now FROM web_items WHERE id IN @ids
                """, new { ids, now = Db.Now() }, t);
            c.Execute("UPDATE catalogs SET updated_at=@now WHERE id IN (SELECT DISTINCT catalog_id FROM items WHERE web_item_id IN @ids)", new { ids, now = Db.Now() }, t);
            c.Execute("DELETE FROM web_items WHERE id IN @ids", new { ids }, t);
        });
    }

    /// <summary>A short provider name from the host ("www.example.com" → "example").</summary>
    public static string ProviderOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "web";
        var host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        if (host.EndsWith("youtu.be", StringComparison.OrdinalIgnoreCase)) return "youtube";
        var parts = host.Split('.');
        return parts.Length >= 2 ? parts[^2].ToLowerInvariant() : host.ToLowerInvariant();
    }
}

public sealed class LibraryRepo(Db db)
{
    public List<LibraryFolder> Folders(long profileId)
    {
        using var c = db.Open();
        return c.Query<LibraryFolder>("SELECT * FROM library_folders WHERE profile_id=@profileId OR profile_id IS NULL ORDER BY label, path", new { profileId }).ToList();
    }

    public long AddFolder(long? profileId, string path, string? label = null, bool recursive = true)
    {
        var full = Path.GetFullPath(path);
        using var c = db.Open();
        var existing = c.ExecuteScalar<long?>("SELECT id FROM library_folders WHERE path=@full COLLATE NOCASE AND profile_id IS @profileId", new { full, profileId });
        if (existing is long id) return id;
        return c.ExecuteScalar<long>("INSERT INTO library_folders(profile_id, path, label, recursive, added_at) VALUES(@profileId, @full, @label, @recursive, @now) RETURNING id",
            new { profileId, full, label = string.IsNullOrWhiteSpace(label) ? new DirectoryInfo(full).Name : label, recursive, now = Db.Now() });
    }

    public void UpdateFolder(LibraryFolder f)
    {
        using var c = db.Open();
        c.Execute("UPDATE library_folders SET label=@Label, recursive=@Recursive, enabled=@Enabled, profile_id=@ProfileId WHERE id=@Id", f);
    }

    public void RemoveFolder(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM library_folders WHERE id=@id", new { id });
    }

    /// <param name="profileId">When given, each file's <see cref="MediaFile.Shelf"/> for that profile is read too.</param>
    public List<MediaFile> Files(long folderId, string? search = null, string? kind = null, long? profileId = null)
    {
        using var c = db.Open();
        return c.Query<MediaFile>("""
            SELECT m.*, (SELECT COUNT(*) FROM items i WHERE i.path = m.path) AS used_in,
                   (SELECT f.bucket FROM file_marks f WHERE f.path = m.path AND f.profile_id = @profileId) AS shelf
            FROM media_files m WHERE m.folder_id=@folderId
              AND (@kind IS NULL OR m.kind=@kind) AND (@search IS NULL OR m.name LIKE @like)
            ORDER BY m.name
            """, new { folderId, kind, search, like = $"%{search}%", profileId }).ToList();
    }

    /// <summary>For a folder's files: the profile's catalogs and playlists that play each one, by path.</summary>
    public Dictionary<string, List<CatalogRef>> CatalogsOfFolder(long folderId, long profileId)
    {
        using var c = db.Open();
        var map = new Dictionary<string, List<CatalogRef>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, id, name) in c.Query<(string, long, string)>("""
            SELECT DISTINCT m.path, k.id, k.name FROM media_files m JOIN items i ON i.path = m.path JOIN catalogs k ON k.id = i.catalog_id
            WHERE m.folder_id = @folderId AND k.profile_id = @profileId ORDER BY k.name COLLATE NOCASE
            """, new { folderId, profileId }))
        {
            if (!map.TryGetValue(path, out var list)) map[path] = list = [];
            list.Add(new CatalogRef(id, name));
        }
        return map;
    }

    /// <summary>Replace a folder's file index with a fresh scan (keeps rows for unchanged paths).</summary>
    public void ReplaceFiles(long folderId, IReadOnlyCollection<MediaFile> files) => db.Tx((c, t) =>
    {
        var now = Db.Now();
        c.Execute("CREATE TEMP TABLE IF NOT EXISTS scan_paths(path TEXT PRIMARY KEY)", transaction: t);
        c.Execute("DELETE FROM scan_paths", transaction: t);
        foreach (var f in files)
        {
            c.Execute("INSERT OR IGNORE INTO scan_paths(path) VALUES(@Path)", f, t);
            c.Execute("""
                INSERT INTO media_files(folder_id, path, name, ext, kind, size, mtime, added_at)
                VALUES(@folderId, @Path, @Name, @Ext, @Kind, @Size, @Mtime, @now)
                ON CONFLICT(folder_id, path) DO UPDATE SET name=excluded.name, ext=excluded.ext, kind=excluded.kind,
                  size=excluded.size, mtime=excluded.mtime
                """, new { folderId, f.Path, f.Name, f.Ext, f.Kind, f.Size, f.Mtime, now }, t);
        }
        c.Execute("DELETE FROM media_files WHERE folder_id=@folderId AND path NOT IN (SELECT path FROM scan_paths)", new { folderId }, t);
        c.Execute("UPDATE library_folders SET file_count=@n, last_scan_at=@now WHERE id=@folderId", new { folderId, n = files.Count, now }, t);
    });
}
