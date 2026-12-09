using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Data;

/// <summary>How many places in the library point at files on disk.</summary>
public sealed record FileRefCounts(int CatalogClips, int PlaylistClips, int DumpFiles, int Folders, int IndexedFiles)
{
    public int Clips => CatalogClips + PlaylistClips;
}

/// <summary>
/// Files the library points at that are gone from disk (<see cref="FileRefRepo.FindMissing"/>): what uses them, and how
/// many files were left alone because their drive or share is not connected.
/// </summary>
public sealed record MissingFiles(IReadOnlyList<string> Paths, int Clips, int Catalogs, int DumpFiles, int Indexed, int Checked, int Offline)
{
    public bool Any => Paths.Count > 0;
}

/// <summary>
/// The library's references to files on disk: clips that play a file, files on the Dump, and the folder list with its
/// scanned index. Nothing here deletes a file on disk.
/// </summary>
public sealed class FileRefRepo(Db db, AppPaths paths, ClipRepo clips)
{
    public FileRefCounts Count()
    {
        using var c = db.Open();
        return new FileRefCounts(
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE i.source_type='file' AND k.kind='catalog'"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE i.source_type='file' AND k.kind<>'catalog'"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM file_marks"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM library_folders"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM media_files"));
    }

    /// <summary>
    /// Removes the chosen kinds of file references from every profile: file clips (with their screenshots and
    /// bookmarks), the Dump's files, and the folder list with its scanned index. Returns what was removed.
    /// </summary>
    public FileRefCounts RemoveAll(bool fileClips, bool dump, bool folders)
    {
        var before = Count();
        if (fileClips)
        {
            List<long> ids;
            using (var c = db.Open()) ids = c.Query<long>("SELECT id FROM items WHERE source_type='file'").ToList();
            DeleteClips(ids);
        }
        using (var c = db.Open())
        {
            if (dump) c.Execute("DELETE FROM file_marks");
            if (folders) c.Execute("DELETE FROM library_folders"); // the scanned index goes with it (ON DELETE CASCADE)
        }
        return new FileRefCounts(fileClips ? before.CatalogClips : 0, fileClips ? before.PlaylistClips : 0, dump ? before.DumpFiles : 0,
            folders ? before.Folders : 0, folders ? before.IndexedFiles : 0);
    }

    /// <summary>How many clips, in any profile, play one of these files.</summary>
    public int ClipsUsing(IReadOnlyCollection<string> files)
    {
        using var c = db.Open();
        return files.Sum(f => c.ExecuteScalar<int>("SELECT COUNT(*) FROM items WHERE source_type='file' AND path = @f COLLATE NOCASE", new { f }));
    }

    /// <summary>
    /// Takes files out of the library: every clip that played them (all profiles) and their Dump marks go, and (with
    /// <paramref name="index"/>, for files that are gone from disk) their rows in the folder index. Returns the number
    /// of clips removed.
    /// </summary>
    public int Forget(IReadOnlyCollection<string> files, bool index = true)
    {
        var ids = new List<long>();
        using (var c = db.Open())
        {
            var indexed = 0;
            foreach (var f in files)
            {
                ids.AddRange(c.Query<long>("SELECT id FROM items WHERE source_type='file' AND path = @f COLLATE NOCASE", new { f }));
                c.Execute("DELETE FROM file_marks WHERE path = @f COLLATE NOCASE", new { f });
                if (index) indexed += c.Execute("DELETE FROM media_files WHERE path = @f COLLATE NOCASE", new { f });
            }
            if (indexed > 0)
                c.Execute("UPDATE library_folders SET file_count = (SELECT COUNT(*) FROM media_files m WHERE m.folder_id = library_folders.id)");
        }
        ids = ids.Distinct().ToList();
        DeleteClips(ids);
        return ids.Count;
    }

    /// <summary>
    /// Every file the library points at (clips in all profiles, the Dump, the folder index) that is gone from disk.
    /// Files on a drive or share that is not connected are left out (counted in <see cref="MissingFiles.Offline"/>):
    /// they may well be there once it is back.
    /// </summary>
    public MissingFiles FindMissing(CancellationToken ct = default)
    {
        List<(long Id, long CatalogId, string Path)> clipRows;
        List<string> marks, indexed;
        using (var c = db.Open())
        {
            clipRows = c.Query<(long, long, string)>("SELECT id, catalog_id, path FROM items WHERE source_type='file' AND path IS NOT NULL AND path <> ''").ToList();
            marks = c.Query<string>("SELECT path FROM file_marks").ToList();
            indexed = c.Query<string>("SELECT path FROM media_files").ToList();
        }
        var all = clipRows.Select(r => r.Path).Concat(marks).Concat(indexed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var roots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var offline = 0;
        foreach (var p in all)
        {
            ct.ThrowIfCancellationRequested();
            string? root;
            try { root = Path.IsPathFullyQualified(p) ? Path.GetPathRoot(p) : null; }
            catch (ArgumentException) { root = null; }
            if (string.IsNullOrEmpty(root)) continue; // not a full path: nothing to judge it by
            if (!roots.TryGetValue(root, out var online)) roots[root] = online = Directory.Exists(root);
            if (!online) { offline++; continue; }
            if (!File.Exists(p)) missing.Add(p);
        }
        var gone = clipRows.Where(r => missing.Contains(r.Path)).ToList();
        return new MissingFiles(missing.Order(StringComparer.OrdinalIgnoreCase).ToList(), gone.Count, gone.Select(r => r.CatalogId).Distinct().Count(),
            marks.Count(missing.Contains), indexed.Count(missing.Contains), all.Count, offline);
    }

    private void DeleteClips(List<long> ids)
    {
        if (ids.Count == 0) return;
        foreach (var chunk in ids.Chunk(500)) clips.Delete(chunk);
        using var c = db.Open();
        c.Execute("UPDATE catalogs SET spotlight_item_id=NULL WHERE spotlight_item_id IS NOT NULL AND spotlight_item_id NOT IN (SELECT id FROM items)");
    }

    /// <summary>
    /// A copy of the library database taken while the app runs (SQLite online backup). Returns its path. With
    /// <paramref name="keep"/> above 0, older copies with the same tag are deleted so that only the newest
    /// <paramref name="keep"/> remain (for copies taken often, such as before every delete that removes clips).
    /// </summary>
    public string Backup(string tag, int keep = 0)
    {
        Directory.CreateDirectory(paths.BackupsDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var file = Path.Combine(paths.BackupsDir, $"library-{tag}-{stamp}.db");
        for (var n = 2; File.Exists(file); n++) file = Path.Combine(paths.BackupsDir, $"library-{tag}-{stamp}-{n}.db");
        using (var src = db.Open())
        using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
        {
            dst.Open();
            src.BackupDatabase(dst);
        }
        if (keep > 0)
            foreach (var old in new DirectoryInfo(paths.BackupsDir).GetFiles($"library-{tag}-*.db")
                         .Where(f => !string.Equals(f.FullName, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal)
                         .Skip(keep - 1))
                try { old.Delete(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        return file;
    }
}
