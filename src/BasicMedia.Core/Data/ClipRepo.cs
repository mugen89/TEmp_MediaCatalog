using BasicMedia.Core.Models;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Data;

/// <summary>A partial update for one or many clips; null members are left unchanged.</summary>
/// <summary>Which clips a battle draws from: a minimum rating, watched or not, and whether the cover is a screenshot.</summary>
public sealed record RankFilter(int MinRating = 0, string Watched = "any", string Shot = "any")
{
    public bool IsAny => MinRating <= 0 && Watched == "any" && Shot == "any";

    /// <summary>SQL conditions over <c>i</c> (the rating comes in as <c>@minRating</c>).</summary>
    public IEnumerable<string> Conditions()
    {
        if (MinRating is >= 1 and <= 5) yield return "i.rating >= @minRating";
        if (Watched == "yes") yield return "i.watched = 1";
        else if (Watched == "un") yield return "i.watched = 0";
        if (Shot == "has") yield return "i.cover_is_shot = 1";
        else if (Shot == "no") yield return "i.cover_is_shot = 0";
    }
}

/// <summary>How far the rankings are: clips with a match, clips that can battle, matches played.</summary>
public sealed record RankStats(int Ranked, int Total, int Matches);

/// <summary>A clip to put into a catalog (<see cref="ClipRepo.AddInOrder"/>): a catalog clip (its id), else a link or a file.</summary>
public sealed record ClipSource(long ItemId, long? WebItemId = null, string? Path = null);

public sealed class ClipPatch
{
    public int? Rating { get; set; }
    public string? Note { get; set; }
    public bool? Watched { get; set; }
    public bool? Favorite { get; set; }
    public double? Progress { get; set; }
    public double? Duration { get; set; }
    public List<string>? Tags { get; set; }
    public List<string>? Reactions { get; set; }
    public string? Title { get; set; }
    /// <summary>Set <see cref="SetSection"/> to apply SectionId (null = ungroup).</summary>
    public bool SetSection { get; set; }
    public long? SectionId { get; set; }
}

public sealed class ClipRepo(Db db, AppPaths paths, AssetVault vault)
{
    private const string ClipSelect = """
        SELECT i.*,
               w.title AS w_title, w.url AS w_url, w.thumbnail AS w_thumb, w.provider AS w_provider,
               w.duration AS w_duration, w.download_path AS w_download, w.download_status AS w_dl_status,
               w.status AS w_status, w.play_mode AS w_play_mode,
               (SELECT COUNT(*) FROM bookmarks b WHERE b.item_id = i.id) AS bookmark_count,
               (SELECT COUNT(*) FROM screenshots s WHERE s.item_id = i.id) AS shot_count,
               EXISTS (SELECT 1 FROM edit_items e WHERE e.item_id = i.id) AS in_edits
        FROM items i LEFT JOIN web_items w ON w.id = i.web_item_id
        """;

    public List<Clip> ForCatalog(long catalogId)
    {
        using var c = db.Open();
        return c.Query<Clip>(ClipSelect + " WHERE i.catalog_id = @catalogId ORDER BY i.position, i.id", new { catalogId }).ToList();
    }

    public Clip? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<Clip>(ClipSelect + " WHERE i.id = @id", new { id });
    }

    // ---- adding ---------------------------------------------------------------------------------

    public int AddFiles(long catalogId, IEnumerable<string> files, long? sectionId = null) => db.Tx((c, t) =>
    {
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@catalogId", new { catalogId }, t);
        var n = 0;
        foreach (var f in files)
        {
            var full = Path.GetFullPath(f);
            c.Execute("""
                INSERT INTO items(catalog_id, position, source_type, path, title, section_id, added_at)
                VALUES(@catalogId, @pos, 'file', @full, @title, @sectionId, @now)
                """, new { catalogId, pos = ++pos, full, title = Path.GetFileName(full), sectionId, now = Db.Now() }, t);
            n++;
        }
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() }, t);
        return n;
    });

    /// <summary>Point a file clip at another file (it moved, or it was connected to the wrong one). Returns the old path.</summary>
    public string? Relink(long itemId, string file)
    {
        var full = Path.GetFullPath(file);
        using var c = db.Open();
        var old = c.ExecuteScalar<string?>("SELECT path FROM items WHERE id=@itemId", new { itemId });
        c.Execute("UPDATE items SET path=@full, source_type='file' WHERE id=@itemId AND web_item_id IS NULL", new { itemId, full });
        return old;
    }

    public int AddWebItems(long catalogId, IEnumerable<long> webItemIds, long? sectionId = null) => db.Tx((c, t) =>
    {
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@catalogId", new { catalogId }, t);
        var n = 0;
        foreach (var wid in webItemIds)
        {
            var url = c.ExecuteScalar<string?>("SELECT url FROM web_items WHERE id=@wid", new { wid }, t);
            if (url is null) continue;
            c.Execute("""
                INSERT INTO items(catalog_id, position, source_type, web_item_id, url, section_id, added_at)
                VALUES(@catalogId, @pos, 'url', @wid, @url, @sectionId, @now)
                """, new { catalogId, pos = ++pos, wid, url, sectionId, now = Db.Now() }, t);
            n++;
        }
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() }, t);
        return n;
    });

    /// <summary>
    /// File links into a catalog, skipping links it already has, at its end (in a section when given). Returns the new
    /// clips' ids (for undo).
    /// </summary>
    public List<long> AssignWebItems(long catalogId, IReadOnlyCollection<long> webItemIds, long? sectionId = null) => db.Tx((c, t) =>
    {
        var have = c.Query<long>("SELECT web_item_id FROM items WHERE catalog_id=@catalogId AND web_item_id IN @webItemIds",
            new { catalogId, webItemIds }, t).ToHashSet();
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@catalogId", new { catalogId }, t);
        var now = Db.Now();
        var added = new List<long>();
        foreach (var wid in webItemIds.Distinct())
        {
            if (!have.Add(wid)) continue;
            var url = c.ExecuteScalar<string?>("SELECT url FROM web_items WHERE id=@wid", new { wid }, t);
            if (url is null) continue;
            added.Add(c.ExecuteScalar<long>("""
                INSERT INTO items(catalog_id, position, source_type, web_item_id, url, section_id, added_at)
                VALUES(@catalogId, @pos, 'url', @wid, @url, @sectionId, @now) RETURNING id
                """, new { catalogId, pos = ++pos, wid, url, sectionId, now }, t));
        }
        if (added.Count > 0) c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now }, t);
        return added;
    });

    /// <summary>File local files into a catalog, skipping files it already has. Returns the new clips' ids (for undo).</summary>
    public List<long> AssignFiles(long catalogId, IReadOnlyCollection<string> paths) => db.Tx((c, t) =>
    {
        var have = c.Query<string>("SELECT path FROM items WHERE catalog_id=@catalogId AND path IS NOT NULL", new { catalogId }, t)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@catalogId", new { catalogId }, t);
        var now = Db.Now();
        var added = new List<long>();
        foreach (var f in paths)
        {
            var full = Path.GetFullPath(f);
            if (!have.Add(full)) continue;
            added.Add(c.ExecuteScalar<long>("""
                INSERT INTO items(catalog_id, position, source_type, path, title, added_at)
                VALUES(@catalogId, @pos, 'file', @full, @title, @now) RETURNING id
                """, new { catalogId, pos = ++pos, full, title = Path.GetFileName(full), now }, t));
        }
        if (added.Count > 0) c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now }, t);
        return added;
    });

    /// <summary>The clips that play these links (to delete them properly, screenshots included, before the links go).</summary>
    public List<long> ItemsForLinks(IReadOnlyCollection<long> webItemIds)
    {
        if (webItemIds.Count == 0) return [];
        using var c = db.Open();
        return c.Query<long>("SELECT id FROM items WHERE web_item_id IN @webItemIds", new { webItemIds }).ToList();
    }

    // ---- editing --------------------------------------------------------------------------------

    public void Patch(long itemId, ClipPatch p) => Bulk([itemId], p);

    public int Bulk(IReadOnlyCollection<long> itemIds, ClipPatch p)
    {
        if (itemIds.Count == 0) return 0;
        var sets = new List<string>();
        var args = new DynamicParameters();
        void Add(string col, object? v) { sets.Add($"{col}=@{col}"); args.Add(col, v); }
        if (p.Rating is int r) Add("rating", Math.Clamp(r, 0, 5));
        if (p.Note is not null) Add("note", string.IsNullOrWhiteSpace(p.Note) ? null : p.Note);
        if (p.Watched is bool w) Add("watched", w);
        if (p.Favorite is bool f) Add("favorite", f);
        if (p.Progress is double pr)
        {
            Add("progress", Math.Clamp(pr, 0, 1));
            sets.Add("continue_hidden=0"); // played again: back on Continue watching
        }
        if (p.Duration is double d) Add("duration", Math.Max(0, d));
        if (p.Tags is not null) Add("tags", Json.Write(p.Tags.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList()));
        if (p.Reactions is not null) Add("reactions", Json.Write(p.Reactions));
        if (p.Title is not null) Add("title", string.IsNullOrWhiteSpace(p.Title) ? null : p.Title.Trim());
        if (p.SetSection) Add("section_id", p.SectionId);
        if (sets.Count == 0) return 0;
        args.Add("ids", itemIds.ToArray());
        args.Add("now", Db.Now());
        using var c = db.Open();
        var n = c.Execute($"UPDATE items SET {string.Join(", ", sets)} WHERE id IN @ids", args);
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id IN (SELECT DISTINCT catalog_id FROM items WHERE id IN @ids)", args);
        return n;
    }

    public void Delete(IReadOnlyCollection<long> itemIds)
    {
        if (itemIds.Count == 0) return;
        List<string> shots;
        using (var c = db.Open())
        {
            shots = c.Query<string>("SELECT path FROM screenshots WHERE item_id IN @itemIds", new { itemIds }).ToList();
            c.Execute("UPDATE catalogs SET updated_at=@now WHERE id IN (SELECT DISTINCT catalog_id FROM items WHERE id IN @itemIds)", new { itemIds, now = Db.Now() });
            c.Execute("DELETE FROM items WHERE id IN @itemIds", new { itemIds });
        }
        var catalogs = new CatalogRepo(db, paths, vault);
        foreach (var s in shots) catalogs.DeleteAssetIfUnused(s);
    }

    public void Reorder(long catalogId, IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++)
            c.Execute("UPDATE items SET position=@p WHERE id=@id AND catalog_id=@catalogId", new { p = i + 1, id = ids[i], catalogId }, t);
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() }, t);
    });

    /// <summary>Deep-copy clips into another catalog with all enrichment; screenshot files are duplicated.</summary>
    public int CopyTo(long targetCatalogId, IReadOnlyCollection<long> itemIds) => db.Tx((c, t) =>
    {
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@targetCatalogId", new { targetCatalogId }, t);
        var store = new AssetStore(db, paths);
        var n = 0;
        foreach (var srcId in itemIds)
        {
            var s = c.QueryFirstOrDefault<Clip>("SELECT * FROM items WHERE id=@srcId", new { srcId }, t);
            if (s is null) continue;
            CopyOne(c, t, store, s, targetCatalogId, ++pos);
            n++;
        }
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@targetCatalogId", new { targetCatalogId, now = Db.Now() }, t);
        return n;
    });

    /// <summary>One clip copied into a catalog at <paramref name="pos"/> with its screenshots (files duplicated), cover and bookmarks. Returns the new id.</summary>
    private long CopyOne(SqliteConnection c, SqliteTransaction t, AssetStore store, Clip s, long targetCatalogId, long pos)
    {
        var srcId = s.Id;
        var newId = c.ExecuteScalar<long>("""
            INSERT INTO items(catalog_id, position, source_type, path, url, web_item_id, title, rating, note, watched,
                              favorite, tags, reactions, progress, duration, elo, elo_matches, added_at)
            VALUES(@targetCatalogId, @pos, @SourceType, @Path, @Url, @WebItemId, @Title, @Rating, @Note, @Watched,
                   @Favorite, @Tags, @Reactions, @Progress, @Duration, @Elo, @EloMatches, @now) RETURNING id
            """, new
        {
            targetCatalogId, pos, s.SourceType, s.Path, s.Url, s.WebItemId, s.Title, s.Rating, s.Note, s.Watched,
            s.Favorite, s.Tags, s.Reactions, s.Progress, s.Duration, s.Elo, s.EloMatches, now = Db.Now(),
        }, t);

        var map = new Dictionary<string, string>();
        foreach (var sh in c.Query<Screenshot>("SELECT * FROM screenshots WHERE item_id=@srcId ORDER BY t, id", new { srcId }, t))
        {
            var newRel = sh.Path;
            var abs = paths.AssetAbs(sh.Path);
            if (abs is not null && File.Exists(abs))
            {
                var ext = Path.GetExtension(AssetStore.NameOf(sh.Path, c, t));
                var (to, rel) = store.NewFile("screenshots", $"shot-{newId}{(ext.Length > 0 ? ext : ".jpg")}", c, t);
                vault.CopyIn(abs, to);
                newRel = rel;
            }
            map[sh.Path] = newRel;
            c.Execute("INSERT INTO screenshots(item_id, catalog_id, path, t, created_at) VALUES(@newId, @targetCatalogId, @newRel, @T, @now)",
                new { newId, targetCatalogId, newRel, sh.T, now = Db.Now() }, t);
        }
        string? cover = null;
        if (s.CoverPath is not null) cover = s.CoverIsShot ? map.GetValueOrDefault(s.CoverPath) : s.CoverPath;
        if (cover is not null)
            c.Execute("UPDATE items SET cover_path=@cover, cover_is_shot=@shot WHERE id=@newId", new { cover, shot = s.CoverIsShot, newId }, t);
        c.Execute("INSERT INTO bookmarks(item_id, t, note, created_at) SELECT @newId, t, note, created_at FROM bookmarks WHERE item_id=@srcId", new { newId, srcId }, t);
        return newId;
    }

    /// <summary>What plays a clip: its link, else its file, else its address (a catalog holds each once).</summary>
    private static string SourceKey(long? webItemId, string? path, string? url) =>
        webItemId is long w ? $"w:{w}" : !string.IsNullOrEmpty(path) ? $"p:{path.ToUpperInvariant()}" : $"u:{url}";

    /// <summary>
    /// Puts clips at the end of a catalog in the order given (a saved player queue): a catalog clip is copied with all
    /// it has (as <see cref="CopyTo"/> does), a link or a file not in a catalog becomes a new clip. A link or a file the
    /// catalog has already, or that came earlier in the list, is skipped. Returns the new clips' ids, in order.
    /// </summary>
    public List<long> AddInOrder(long catalogId, IReadOnlyList<ClipSource> clips) => db.Tx((c, t) =>
    {
        var have = c.Query<Clip>("SELECT web_item_id, path, url FROM items WHERE catalog_id=@catalogId", new { catalogId }, t)
            .Select(x => SourceKey(x.WebItemId, x.Path, x.Url)).ToHashSet(StringComparer.Ordinal);
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM items WHERE catalog_id=@catalogId", new { catalogId }, t);
        var store = new AssetStore(db, paths);
        var now = Db.Now();
        var added = new List<long>();
        foreach (var src in clips)
        {
            if (src.ItemId > 0)
            {
                var s = c.QueryFirstOrDefault<Clip>("SELECT * FROM items WHERE id=@id", new { id = src.ItemId }, t);
                if (s is null || !have.Add(SourceKey(s.WebItemId, s.Path, s.Url))) continue;
                added.Add(CopyOne(c, t, store, s, catalogId, ++pos));
            }
            else if (src.WebItemId is long wid)
            {
                var url = c.ExecuteScalar<string?>("SELECT url FROM web_items WHERE id=@wid", new { wid }, t);
                if (url is null || !have.Add(SourceKey(wid, null, url))) continue;
                added.Add(c.ExecuteScalar<long>("""
                    INSERT INTO items(catalog_id, position, source_type, web_item_id, url, added_at)
                    VALUES(@catalogId, @pos, 'url', @wid, @url, @now) RETURNING id
                    """, new { catalogId, pos = ++pos, wid, url, now }, t));
            }
            else if (!string.IsNullOrEmpty(src.Path))
            {
                var full = Path.GetFullPath(src.Path);
                if (!have.Add(SourceKey(null, full, null))) continue;
                added.Add(c.ExecuteScalar<long>("""
                    INSERT INTO items(catalog_id, position, source_type, path, title, added_at)
                    VALUES(@catalogId, @pos, 'file', @full, @title, @now) RETURNING id
                    """, new { catalogId, pos = ++pos, full, title = Path.GetFileName(full), now }, t));
            }
        }
        if (added.Count > 0) c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now }, t);
        return added;
    });

    public void Open(long itemId)
    {
        using var c = db.Open();
        var now = Db.Now();
        c.Execute("UPDATE items SET open_count = open_count + 1, last_opened_at=@now WHERE id=@itemId", new { itemId, now });
        c.Execute("INSERT INTO activity(at, kind, catalog_id, item_id) SELECT @now, 'item_open', catalog_id, id FROM items WHERE id=@itemId", new { itemId, now });
    }

    // ---- screenshots / clip cover -----------------------------------------------------------------

    public List<Screenshot> Screenshots(long itemId)
    {
        using var c = db.Open();
        return c.Query<Screenshot>("SELECT * FROM screenshots WHERE item_id=@itemId ORDER BY t, id", new { itemId }).ToList();
    }

    /// <summary>All screenshots of a profile (the Screenshots page), newest first.</summary>
    public List<Screenshot> ProfileScreenshots(long profileId) => ShotsWhere("k.profile_id = @profileId", new { profileId });

    /// <summary>The screenshots of one catalog's clips, newest first (with the same details as the profile's list).</summary>
    public List<Screenshot> CatalogScreenshots(long catalogId) => ShotsWhere("i.catalog_id = @catalogId", new { catalogId });

    private List<Screenshot> ShotsWhere(string where, object args)
    {
        using var c = db.Open();
        return c.Query<Screenshot>($"""
            SELECT s.id, s.item_id, i.catalog_id, s.path, s.t, s.created_at, k.name AS catalog_name,
                   COALESCE(NULLIF(i.title, ''), w.title, i.path, i.url) AS clip_title,
                   (i.cover_is_shot = 1 AND i.cover_path = s.path) AS is_cover, i.rating
            FROM screenshots s JOIN items i ON i.id = s.item_id JOIN catalogs k ON k.id = i.catalog_id
            LEFT JOIN web_items w ON w.id = i.web_item_id
            WHERE {where} ORDER BY s.created_at DESC, s.id DESC
            """, args).ToList();
    }

    public Screenshot AddScreenshot(long itemId, byte[] jpeg, double t)
    {
        using var c = db.Open();
        var (abs, rel) = new AssetStore(db, paths).NewFile("screenshots", $"shot-{itemId}.jpg", c, null);
        vault.WriteAllBytes(abs, jpeg);
        var catalogId = c.ExecuteScalar<long?>("SELECT catalog_id FROM items WHERE id=@itemId", new { itemId });
        var id = c.ExecuteScalar<long>("INSERT INTO screenshots(item_id, catalog_id, path, t, created_at) VALUES(@itemId, @catalogId, @rel, @t, @now) RETURNING id",
            new { itemId, catalogId, rel, t, now = Db.Now() });
        return new Screenshot { Id = id, ItemId = itemId, CatalogId = catalogId, Path = rel, T = t };
    }

    public void DeleteScreenshot(long shotId)
    {
        string? rel;
        using (var c = db.Open())
        {
            var s = c.QueryFirstOrDefault<Screenshot>("SELECT * FROM screenshots WHERE id=@shotId", new { shotId });
            if (s is null) return;
            rel = s.Path;
            c.Execute("DELETE FROM screenshots WHERE id=@shotId", new { shotId });
            c.Execute("UPDATE items SET cover_path=NULL, cover_is_shot=0 WHERE id=@ItemId AND cover_path=@Path", s);
        }
        new CatalogRepo(db, paths, vault).DeleteAssetIfUnused(rel);
    }

    public void SetCover(long itemId, string? path, bool isShot)
    {
        using var c = db.Open();
        c.Execute("UPDATE items SET cover_path=@path, cover_is_shot=@isShot WHERE id=@itemId", new { itemId, path, isShot = path is not null && isShot });
    }

    // ---- bookmarks ------------------------------------------------------------------------------

    public List<Bookmark> Bookmarks(long itemId)
    {
        using var c = db.Open();
        return c.Query<Bookmark>("SELECT * FROM bookmarks WHERE item_id=@itemId ORDER BY t", new { itemId }).ToList();
    }

    public long AddBookmark(long itemId, double t, string? note)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("INSERT INTO bookmarks(item_id, t, note, created_at) VALUES(@itemId, @t, @note, @now) RETURNING id",
            new { itemId, t = Math.Max(0, t), note = string.IsNullOrWhiteSpace(note) ? null : note, now = Db.Now() });
    }

    public void DeleteBookmark(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM bookmarks WHERE id=@id", new { id });
    }

    // ---- Edits (work list of references) --------------------------------------------------------

    public void AddToEdits(IEnumerable<long> itemIds) => db.Tx((c, t) =>
    {
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM edit_items", transaction: t);
        foreach (var id in itemIds)
            c.Execute("INSERT OR IGNORE INTO edit_items(item_id, position, added_at) VALUES(@id, @pos, @now)", new { id, pos = ++pos, now = Db.Now() }, t);
    });

    public void RemoveFromEdits(IEnumerable<long> itemIds)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM edit_items WHERE item_id IN @ids", new { ids = itemIds.ToArray() });
    }

    public List<Clip> Edits(long profileId)
    {
        using var c = db.Open();
        return c.Query<Clip>(ClipSelect.Replace("FROM items i", "FROM edit_items e0 JOIN items i ON i.id = e0.item_id")
            .Replace("SELECT i.*,", "SELECT i.*, k.name AS catalog_name,")
            .Replace("LEFT JOIN web_items w", "JOIN catalogs k ON k.id = i.catalog_id LEFT JOIN web_items w")
            + " WHERE k.profile_id = @profileId ORDER BY e0.position, e0.id", new { profileId }).ToList();
    }

    // ---- smart views (cross-catalog feeds, per profile) -----------------------------------------

    public static readonly (string Kind, string Label)[] SmartKinds =
        [("continue", "Continue"), ("recent", "Recently added"), ("favorites", "Favorites"), ("top", "Top rated"), ("unwatched", "Unwatched")];

    public List<Clip> Smart(long profileId, string kind, int limit = 60)
    {
        var where = kind switch
        {
            "favorites" => "i.favorite = 1",
            "top" => "i.rating >= 4",
            "unwatched" => "i.watched = 0",
            "continue" => ContinueWhere,
            _ => "1=1",
        };
        var order = kind switch
        {
            "recent" => "i.added_at DESC, i.id DESC",
            "continue" => "i.last_opened_at DESC, i.id DESC",
            "top" => "i.rating DESC, i.id DESC",
            _ => "i.id DESC",
        };
        using var c = db.Open();
        return c.Query<Clip>(ClipSelect.Replace("SELECT i.*,", "SELECT i.*, k.name AS catalog_name,")
            .Replace("LEFT JOIN web_items w", "JOIN catalogs k ON k.id = i.catalog_id AND k.kind = 'catalog' LEFT JOIN web_items w")
            + $" WHERE k.profile_id = @profileId AND {where} ORDER BY {order} LIMIT @limit", new { profileId, limit }).ToList();
    }

    private const string ContinueWhere = "i.progress > 0.02 AND i.progress < 0.95 AND i.continue_hidden = 0";

    /// <summary>
    /// Takes clips off Continue watching (all of the profile's when <paramref name="itemIds"/> is null). Their resume
    /// positions stay; playing one again brings it back. Returns the clips taken off, for undo.
    /// </summary>
    public List<long> HideFromContinue(long profileId, IReadOnlyCollection<long>? itemIds = null)
    {
        using var c = db.Open();
        var ids = c.Query<long>($"""
            SELECT i.id FROM items i JOIN catalogs k ON k.id = i.catalog_id AND k.kind = 'catalog'
            WHERE k.profile_id = @profileId AND {ContinueWhere}
            """, new { profileId }).ToList();
        if (itemIds is not null) ids = ids.Intersect(itemIds).ToList();
        foreach (var chunk in ids.Chunk(500))
            c.Execute("UPDATE items SET continue_hidden=1 WHERE id IN @chunk", new { chunk });
        return ids;
    }

    public void ShowInContinue(IReadOnlyCollection<long> itemIds)
    {
        using var c = db.Open();
        foreach (var chunk in itemIds.Chunk(500))
            c.Execute("UPDATE items SET continue_hidden=0 WHERE id IN @chunk", new { chunk });
    }

    // ---- ELO ------------------------------------------------------------------------------------

    /// <summary>Standard ELO (K=32) for one match; updates both clips and their match counters.</summary>
    public (int Winner, int Loser) ApplyElo(long winnerId, long loserId) =>
        db.Tx((c, t) => Elo(c, t, winnerId, loserId) is { } r ? ((int)Math.Round(r.Winner), (int)Math.Round(r.Loser)) : (0, 0));

    /// <summary>One match: both scores and match counters change. Null when either clip is gone.</summary>
    private static (double Winner, double Loser)? Elo(System.Data.IDbConnection c, System.Data.IDbTransaction t, long winnerId, long loserId)
    {
        var w = c.ExecuteScalar<double?>("SELECT elo FROM items WHERE id=@winnerId", new { winnerId }, t);
        var l = c.ExecuteScalar<double?>("SELECT elo FROM items WHERE id=@loserId", new { loserId }, t);
        if (w is not { } we || l is not { } le || winnerId == loserId) return null;
        const double K = 32;
        var expW = 1 / (1 + Math.Pow(10, (le - we) / 400));
        var newW = we + K * (1 - expW);
        var newL = le - K * (1 - expW);
        c.Execute("UPDATE items SET elo=@newW, elo_matches = elo_matches + 1 WHERE id=@winnerId", new { newW, winnerId }, t);
        c.Execute("UPDATE items SET elo=@newL, elo_matches = elo_matches + 1 WHERE id=@loserId", new { newL, loserId }, t);
        return (newW, newL);
    }

    /// <summary>A battle's result: the picked clip beats every other clip shown (one match each, in turn). Returns the matches played.</summary>
    public int ApplyBattle(long winnerId, IReadOnlyCollection<long> loserIds) =>
        db.Tx((c, t) => loserIds.Count(l => Elo(c, t, winnerId, l) is not null));

    /// <summary>
    /// Clips for a battle: <paramref name="n"/> clips of the profile's catalogs (catalogs excluded from rankings
    /// left out, unless <paramref name="catalogId"/> names one), from different catalogs where possible. A ranked
    /// draw takes the clips with the fewest matches first, so the standings settle; a random draw ignores that.
    /// </summary>
    public List<Clip> DrawBattle(long profileId, int n, RankFilter filter, bool random, long? catalogId = null)
    {
        var where = new List<string> { "k.profile_id = @profileId", "k.kind = 'catalog'" };
        where.Add(catalogId is null ? "k.exclude_from_rankings = 0" : "i.catalog_id = @catalogId");
        where.AddRange(filter.Conditions());
        using var c = db.Open();
        var pool = c.Query<Clip>(CrossCatalog + $" WHERE {string.Join(" AND ", where)} ORDER BY {(random ? "random()" : "i.elo_matches, random()")} LIMIT @take",
            new { profileId, catalogId, minRating = filter.MinRating, take = n * 5 }).ToList();
        var picked = new List<Clip>(n);
        var catalogs = new HashSet<long>();
        foreach (var x in pool)
            if (picked.Count < n && catalogs.Add(x.CatalogId)) picked.Add(x);
        foreach (var x in pool)
            if (picked.Count < n && !picked.Contains(x)) picked.Add(x);
        return picked;
    }

    /// <summary>The clips that played at least one match, best first, and the totals for the same clips.</summary>
    public (List<Clip> Clips, RankStats Stats) Standings(long profileId, long? catalogId = null, int limit = 200)
    {
        var where = $"k.profile_id = @profileId AND k.kind = 'catalog' AND {(catalogId is null ? "k.exclude_from_rankings = 0" : "i.catalog_id = @catalogId")}";
        using var c = db.Open();
        var clips = c.Query<Clip>(CrossCatalog + $" WHERE {where} AND i.elo_matches > 0 ORDER BY i.elo DESC, i.elo_matches DESC, i.id LIMIT @limit",
            new { profileId, catalogId, limit }).ToList();
        var s = c.QuerySingle<(long Ranked, long Total, long Slots)>(
            $"SELECT COALESCE(SUM(i.elo_matches > 0), 0), COUNT(*), COALESCE(SUM(i.elo_matches), 0) FROM items i JOIN catalogs k ON k.id = i.catalog_id WHERE {where}",
            new { profileId, catalogId });
        return (clips, new RankStats((int)s.Ranked, (int)s.Total, (int)(s.Slots / 2)));
    }

    /// <summary>These clips, with their catalog's name (any profile; missing ids are skipped).</summary>
    public List<Clip> ByIds(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var c = db.Open();
        return c.Query<Clip>(CrossCatalog + " WHERE i.id IN @ids", new { ids = ids.ToArray() }).ToList();
    }

    /// <summary>Clips with their catalog's name (callers add WHERE over <c>i</c> and <c>k</c>).</summary>
    private static readonly string CrossCatalog = ClipSelect.Replace("SELECT i.*,", "SELECT i.*, k.name AS catalog_name,")
        .Replace("LEFT JOIN web_items w", "JOIN catalogs k ON k.id = i.catalog_id LEFT JOIN web_items w");

    /// <summary>Paths of file clips that no longer exist on disk (for a "missing files" report).</summary>
    public List<(long Id, string Path)> MissingFiles(long profileId)
    {
        using var c = db.Open();
        return c.Query<(long, string)>("""
            SELECT i.id, i.path FROM items i JOIN catalogs k ON k.id = i.catalog_id
            WHERE k.profile_id=@profileId AND i.source_type='file' AND i.path IS NOT NULL
            """, new { profileId }).Where(x => !File.Exists(x.Item2)).ToList();
    }
}
