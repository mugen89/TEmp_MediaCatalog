using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Data;

/// <summary>How many places in the library point at files on disk.</summary>
public sealed record FileRefCounts(int CatalogClips, int PlaylistClips, int DumpFiles, int Folders, int IndexedFiles)
{
    public int Clips => CatalogClips + PlaylistClips;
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
    /// Files that are gone from disk: every clip that played them (all profiles), their Dump marks and their rows in
    /// the folder index go too. Returns the number of clips removed.
    /// </summary>
    public int Forget(IReadOnlyCollection<string> files)
    {
        var ids = new List<long>();
        using (var c = db.Open())
        {
            var indexed = 0;
            foreach (var f in files)
            {
                ids.AddRange(c.Query<long>("SELECT id FROM items WHERE source_type='file' AND path = @f COLLATE NOCASE", new { f }));
                c.Execute("DELETE FROM file_marks WHERE path = @f COLLATE NOCASE", new { f });
                indexed += c.Execute("DELETE FROM media_files WHERE path = @f COLLATE NOCASE", new { f });
            }
            if (indexed > 0)
                c.Execute("UPDATE library_folders SET file_count = (SELECT COUNT(*) FROM media_files m WHERE m.folder_id = library_folders.id)");
        }
        ids = ids.Distinct().ToList();
        DeleteClips(ids);
        return ids.Count;
    }

    private void DeleteClips(List<long> ids)
    {
        if (ids.Count == 0) return;
        foreach (var chunk in ids.Chunk(500)) clips.Delete(chunk);
        using var c = db.Open();
        c.Execute("UPDATE catalogs SET spotlight_item_id=NULL WHERE spotlight_item_id IS NOT NULL AND spotlight_item_id NOT IN (SELECT id FROM items)");
    }

    /// <summary>A copy of the library database taken while the app runs (SQLite online backup). Returns its path.</summary>
    public string Backup(string tag)
    {
        Directory.CreateDirectory(paths.BackupsDir);
        var file = Path.Combine(paths.BackupsDir, $"library-{tag}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        using var src = db.Open();
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        dst.Open();
        src.BackupDatabase(dst);
        return file;
    }
}
