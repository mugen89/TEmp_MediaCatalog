using BasicMedia.Core.Comics;
using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>The chapters of comics (catalogs of kind 'comic'), and where each was left off.</summary>
public sealed class ChapterRepo(Db db)
{
    private const string Order = "ORDER BY number IS NULL, number, title, id";

    public List<Chapter> ForCatalog(long catalogId)
    {
        using var c = db.Open();
        return c.Query<Chapter>($"SELECT * FROM chapters WHERE catalog_id=@catalogId {Order}", new { catalogId }).ToList();
    }

    public Chapter? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<Chapter>("SELECT * FROM chapters WHERE id=@id", new { id });
    }

    /// <summary>Adds the chapters a comic doesn't have yet (by path). Returns the new ones' ids.</summary>
    public List<long> Add(long catalogId, IEnumerable<ChapterFound> chapters, string? url = null)
    {
        var added = new List<long>();
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var now = Db.Now();
        foreach (var ch in chapters)
        {
            var id = c.ExecuteScalar<long?>("""
                INSERT OR IGNORE INTO chapters(catalog_id, number, title, path, url, pages, added_at)
                VALUES(@catalogId, @Number, @Title, @Path, @url, @Pages, @now) RETURNING id
                """, new { catalogId, ch.Number, ch.Title, ch.Path, url, ch.Pages, now }, tx);
            if (id is { } v) added.Add(v);
        }
        if (added.Count > 0) c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { now, catalogId }, tx);
        tx.Commit();
        return added;
    }

    /// <summary>A chapter file written again (a chapter got again): its page count, and its sizes measured afresh.</summary>
    public void Rewritten(long catalogId, string path, int pages)
    {
        using var c = db.Open();
        c.Execute("UPDATE chapters SET pages=@pages, sizes=NULL WHERE catalog_id=@catalogId AND path=@path COLLATE NOCASE", new { catalogId, path, pages });
    }

    /// <summary>Paths a comic's chapters have (to skip what is already there).</summary>
    public HashSet<string> Paths(long catalogId)
    {
        using var c = db.Open();
        return c.Query<string>("SELECT path FROM chapters WHERE catalog_id=@catalogId", new { catalogId }).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The web pages a comic's chapters came from, and their numbers (to tell which chapters on a page are new).</summary>
    public (HashSet<string> Urls, HashSet<double> Numbers) Known(long catalogId)
    {
        using var c = db.Open();
        var rows = c.Query<(string? Url, double? Number)>("SELECT url, number FROM chapters WHERE catalog_id=@catalogId", new { catalogId }).ToList();
        return (rows.Where(r => r.Url is not null).Select(r => ChapterLinks.Key(new Uri(r.Url!))).ToHashSet(StringComparer.OrdinalIgnoreCase),
                rows.Where(r => r.Number is not null).Select(r => r.Number!.Value).ToHashSet());
    }

    /// <summary>Where reading stopped. Reaching the end marks the chapter read.</summary>
    public void SaveProgress(long id, int page, double offset, bool finished)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE chapters SET read_page=@page, read_offset=@offset, read_at=@now, finished=CASE WHEN @finished THEN 1 ELSE finished END WHERE id=@id
            """, new { id, page, offset = Math.Clamp(offset, 0, 1), finished, now = Db.Now() });
    }

    public void SetFinished(IReadOnlyCollection<long> ids, bool finished)
    {
        if (ids.Count == 0) return;
        using var c = db.Open();
        // marking unread starts the chapter over; marking read keeps the place
        c.Execute(finished
            ? "UPDATE chapters SET finished=1 WHERE id IN @ids"
            : "UPDATE chapters SET finished=0, read_page=0, read_offset=0 WHERE id IN @ids", new { ids });
    }

    /// <summary>Marks every chapter of these comics read (or unread: they start over).</summary>
    public void SetFinishedForComics(IReadOnlyCollection<long> catalogIds, bool finished)
    {
        if (catalogIds.Count == 0) return;
        using var c = db.Open();
        c.Execute(finished
            ? "UPDATE chapters SET finished=1 WHERE catalog_id IN @catalogIds"
            : "UPDATE chapters SET finished=0, read_page=0, read_offset=0 WHERE catalog_id IN @catalogIds", new { catalogIds });
    }

    /// <summary>Puts chapters' read marks and places back as they were (Undo).</summary>
    public void RestoreReading(IEnumerable<Chapter> chapters)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var ch in chapters)
            c.Execute("UPDATE chapters SET finished=@Finished, read_page=@ReadPage, read_offset=@ReadOffset WHERE id=@Id", ch, tx);
        tx.Commit();
    }

    /// <summary>The chapters of these comics, as they are now (to undo a change to their read marks).</summary>
    public List<Chapter> ForComics(IReadOnlyCollection<long> catalogIds)
    {
        if (catalogIds.Count == 0) return [];
        using var c = db.Open();
        return c.Query<Chapter>("SELECT * FROM chapters WHERE catalog_id IN @catalogIds", new { catalogIds }).ToList();
    }

    /// <summary>A chapter's pages and their sizes, measured when it was opened.</summary>
    public void SetPages(long id, int pages, string? sizes)
    {
        using var c = db.Open();
        c.Execute("UPDATE chapters SET pages=@pages, sizes=@sizes WHERE id=@id", new { id, pages, sizes });
    }

    public void Rename(long id, double? number, string title)
    {
        using var c = db.Open();
        c.Execute("UPDATE chapters SET number=@number, title=@title WHERE id=@id", new { id, number, title = title.Trim() });
    }

    public void Relink(long id, string path)
    {
        using var c = db.Open();
        c.Execute("UPDATE chapters SET path=@path, sizes=NULL WHERE id=@id", new { id, path });
    }

    /// <summary>How long a removed chapter's file kept in the library waits before it may be deleted (its Undo).</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Takes chapters off their comic. Files in the user's folders stay; a file kept in the library is deleted once the
    /// Undo has passed (<see cref="AssetStore.PurgeTrash"/>). Returns the chapters, for Undo.
    /// </summary>
    public List<Chapter> Remove(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        var gone = c.Query<Chapter>("SELECT * FROM chapters WHERE id IN @ids", new { ids }, tx).ToList();
        c.Execute("DELETE FROM chapters WHERE id IN @ids", new { ids }, tx);
        AssetStore.TrashLater(c, tx, gone.Select(ch => ch.Path).Where(ChapterFiles.IsStored), DateTime.UtcNow + UndoWindow);
        tx.Commit();
        return gone;
    }

    /// <summary>Puts removed chapters back as they were.</summary>
    public void Restore(IEnumerable<Chapter> chapters)
    {
        var list = chapters.ToList();
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var ch in list)
            c.Execute("""
                INSERT OR IGNORE INTO chapters(id, catalog_id, number, title, path, url, pages, sizes, read_page, read_offset, finished, read_at, added_at)
                VALUES(@Id, @CatalogId, @Number, @Title, @Path, @Url, @Pages, @Sizes, @ReadPage, @ReadOffset, @Finished, @ReadAt, @AddedAt)
                """, ch, tx);
        AssetStore.Untrash(c, tx, list.Select(ch => ch.Path));
        tx.Commit();
    }

    /// <summary>
    /// The Read page's Continue reading: for each comic read lately (newest first), the chapter to read next — the one
    /// being read, else the next unread one. Comics with every chapter read are left out.
    /// </summary>
    public List<ChapterInProgress> InProgress(long profileId, int limit = 12)
    {
        using var c = db.Open();
        var comics = c.Query<(long Id, string Name, string? Cover)>("""
            SELECT k.id, k.name, k.cover_path FROM catalogs k
            WHERE k.profile_id = @profileId AND k.kind = 'comic'
              AND EXISTS (SELECT 1 FROM chapters x WHERE x.catalog_id = k.id AND x.read_at IS NOT NULL)
            ORDER BY (SELECT MAX(x.read_at) FROM chapters x WHERE x.catalog_id = k.id) DESC
            LIMIT @take
            """, new { profileId, take = limit * 3 }).ToList();
        var list = new List<ChapterInProgress>();
        foreach (var k in comics)
        {
            var chapters = c.Query<Chapter>($"SELECT * FROM chapters WHERE catalog_id=@id {Order}", new { id = k.Id }).ToList();
            if (NextToRead(chapters) is not { Finished: false } next) continue;
            list.Add(new ChapterInProgress { Chapter = next, ComicName = k.Name, CoverPath = k.Cover });
            if (list.Count == limit) break;
        }
        return list;
    }

    /// <summary>The chapter to read next: the one being read, else the first unread after the last read one, else the first.</summary>
    public static Chapter? NextToRead(IReadOnlyList<Chapter> chapters)
    {
        if (chapters.Count == 0) return null;
        var started = chapters.Where(c => c.Started).OrderByDescending(c => c.ReadAt, StringComparer.Ordinal).FirstOrDefault();
        if (started is not null) return started;
        var last = -1;
        for (var i = 0; i < chapters.Count; i++) if (chapters[i].Finished) last = i;
        for (var i = last + 1; i < chapters.Count; i++) if (!chapters[i].Finished) return chapters[i];
        return chapters.FirstOrDefault(c => !c.Finished) ?? chapters[0];
    }
}
