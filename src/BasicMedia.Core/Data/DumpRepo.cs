using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>
/// The Dump: links on the dump shelf (<see cref="WebRepo"/>) and local files marked for it (<c>file_marks</c>), waiting
/// to be filed into catalogs. A file mark is only a note about the file; the file itself is never moved.
/// </summary>
public sealed class DumpRepo(Db db)
{
    public List<DumpFile> Files(long profileId, string bucket = Shelves.Dump)
    {
        using var c = db.Open();
        return c.Query<DumpFile>("SELECT * FROM file_marks WHERE profile_id=@profileId AND bucket=@bucket ORDER BY added_at DESC, path",
            new { profileId, bucket }).ToList();
    }

    /// <summary>Put files on the Dump of a profile (a file already there keeps its date). Returns how many are new.</summary>
    public int Mark(long profileId, IEnumerable<string> paths, string bucket = Shelves.Dump) => db.Tx((c, t) =>
    {
        var now = Db.Now();
        var n = 0;
        foreach (var p in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var had = c.ExecuteScalar<long>("SELECT COUNT(*) FROM file_marks WHERE path=@p AND bucket=@bucket AND profile_id=@profileId", new { p, bucket, profileId }, t) > 0;
            c.Execute("""
                INSERT INTO file_marks(path, bucket, position, added_at, profile_id) VALUES(@p, @bucket, 0, @now, @profileId)
                ON CONFLICT(path) DO UPDATE SET bucket=excluded.bucket, profile_id=excluded.profile_id
                """, new { p, bucket, now, profileId }, t);
            if (!had) n++;
        }
        return n;
    });

    /// <summary>Take files off the Dump (the files stay where they are).</summary>
    public int Unmark(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0) return 0;
        using var c = db.Open();
        return c.Execute("DELETE FROM file_marks WHERE path IN @paths", new { paths });
    }

    /// <summary>The marks these files have now (any shelf, any profile), to put back with <see cref="Restore"/>.</summary>
    public List<DumpFile> MarksOf(IReadOnlyCollection<string> paths)
    {
        using var c = db.Open();
        return paths.Chunk(500).SelectMany(chunk => c.Query<DumpFile>("SELECT * FROM file_marks WHERE path IN @chunk", new { chunk })).ToList();
    }

    /// <summary>Put marks back exactly as they were, date and shelf included (the undo of <see cref="Unmark"/>).</summary>
    public void Restore(IReadOnlyCollection<DumpFile> marks)
    {
        if (marks.Count == 0) return;
        db.Tx((c, t) =>
        {
            foreach (var m in marks)
                c.Execute("""
                    INSERT INTO file_marks(path, bucket, position, added_at, profile_id) VALUES(@Path, @Bucket, @Position, COALESCE(@AddedAt, @now), @ProfileId)
                    ON CONFLICT(path) DO UPDATE SET bucket=excluded.bucket, position=excluded.position, added_at=excluded.added_at, profile_id=excluded.profile_id
                    """, new { m.Path, m.Bucket, m.Position, m.AddedAt, m.ProfileId, now = Db.Now() }, t);
        });
    }

    /// <summary>For every dumped file of the profile that a catalog or playlist uses: where, by name.</summary>
    public Dictionary<string, List<CatalogRef>> CatalogsOfFiles(long profileId)
    {
        using var c = db.Open();
        var map = new Dictionary<string, List<CatalogRef>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, id, name) in c.Query<(string, long, string)>("""
            SELECT DISTINCT i.path, k.id, k.name FROM file_marks f JOIN items i ON i.path = f.path JOIN catalogs k ON k.id = i.catalog_id
            WHERE f.profile_id = @profileId AND k.profile_id = @profileId ORDER BY k.name COLLATE NOCASE
            """, new { profileId }))
        {
            if (!map.TryGetValue(path, out var list)) map[path] = list = [];
            list.Add(new CatalogRef(id, name));
        }
        return map;
    }

    /// <summary>How many links and files on the Dump no catalog or playlist of the profile uses yet.</summary>
    public int UnfiledCount(long profileId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("""
            SELECT
              (SELECT COUNT(*) FROM web_items w
               WHERE (w.profile_id = @profileId OR w.profile_id IS NULL) AND w.bucket = 'dump'
                 AND NOT EXISTS (SELECT 1 FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE i.web_item_id = w.id AND k.profile_id = @profileId))
            + (SELECT COUNT(*) FROM file_marks f
               WHERE f.profile_id = @profileId AND f.bucket = 'dump'
                 AND NOT EXISTS (SELECT 1 FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE i.path = f.path AND k.profile_id = @profileId))
            """, new { profileId });
    }
}
