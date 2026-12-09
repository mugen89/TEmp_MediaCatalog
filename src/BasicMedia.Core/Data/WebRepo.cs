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
    /// Add many links in one transaction. A link already visible in the profile (its own or shared) is not added again.
    /// Returns the ids of the new links and how many were already there.
    /// </summary>
    public (List<long> Added, int Existing) AddMany(long? profileId, IEnumerable<string> urls)
    {
        var added = new List<long>();
        var existing = 0;
        db.Tx((c, t) =>
        {
            var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM web_items WHERE profile_id IS @profileId AND bucket='web1'", new { profileId }, t);
            var now = Db.Now();
            foreach (var raw in urls)
            {
                var url = raw.Trim();
                if (url.Length == 0) continue;
                if (c.ExecuteScalar<long?>("SELECT id FROM web_items WHERE url=@url AND (profile_id IS @profileId OR profile_id IS NULL) LIMIT 1", new { url, profileId }, t) is not null)
                {
                    existing++;
                    continue;
                }
                var provider = ProviderOf(url);
                var id = c.ExecuteScalar<long>("""
                    INSERT INTO web_items(profile_id, url, title, provider, status, position, created_at)
                    VALUES(@profileId, @url, NULL, @provider, 'pending', @pos, @now) RETURNING id
                    """, new { profileId, url, provider, pos = ++pos, now }, t);
                c.Execute("INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, at) VALUES(@id, @profileId, @url, NULL, @provider, 'added', @now)",
                    new { id, profileId, url, provider, now }, t);
                added.Add(id);
            }
        });
        return (added, existing);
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

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("""
            INSERT INTO web_item_events(web_item_id, profile_id, url, title, provider, event, at)
            SELECT id, profile_id, url, title, provider, 'deleted', @now FROM web_items WHERE id=@id
            """, new { id, now = Db.Now() });
        c.Execute("DELETE FROM web_items WHERE id=@id", new { id });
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

    public List<MediaFile> Files(long folderId, string? search = null, string? kind = null)
    {
        using var c = db.Open();
        return c.Query<MediaFile>("""
            SELECT m.*, (SELECT COUNT(*) FROM items i WHERE i.path = m.path) AS used_in
            FROM media_files m WHERE m.folder_id=@folderId
              AND (@kind IS NULL OR m.kind=@kind) AND (@search IS NULL OR m.name LIKE @like)
            ORDER BY m.name
            """, new { folderId, kind, search, like = $"%{search}%" }).ToList();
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
