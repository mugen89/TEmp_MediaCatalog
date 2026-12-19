using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

public sealed class DuplicateNameException(string message) : Exception(message);

/// <summary>What <see cref="CatalogRepo.MoveImages"/> changed, so it can be undone.</summary>
public sealed class ImageMove
{
    /// <summary>Each moved image with the catalog and position it came from.</summary>
    public List<(long Id, long? From, int Position)> Images { get; } = [];
    /// <summary>Covers and backdrops that stopped pointing at a moved image.</summary>
    public List<(string Table, long Id, string Column, string Path)> Cleared { get; } = [];
    public int Count => Images.Count;
}

/// <summary>A catalog's About as stored: its description, piece values (JSON map), own pieces (JSON list) and set.</summary>
/// <summary>A tag and how many catalogs and clips carry it.</summary>
public sealed class TagUse
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}

public sealed record AboutState
{
    public long Id { get; init; }
    public string? Description { get; init; }
    public string Fields { get; init; } = "{}";
    public string OwnFields { get; init; } = "[]";
    public long? FieldSetId { get; init; }
}

public sealed class CatalogRepo(Db db, AppPaths paths, AssetVault vault)
{
    private readonly AssetStore _store = new(db, paths);

    // ---- listing ------------------------------------------------------------------------------

    public List<CatalogCard> Cards(long profileId, string kind = "catalog")
    {
        using var c = db.Open();
        var cards = c.Query<CatalogCard>("""
            SELECT k.id, k.profile_id, k.category_id, g.name AS category_name, k.kind, k.name, k.description,
                   k.cover_path, k.backdrop_path, k.rating, k.favorite, k.exclude_from_rankings, k.page_style,
                   k.open_count, k.last_opened_at, k.created_at, k.updated_at,
                   CASE WHEN k.kind = 'comic' THEN (SELECT COUNT(*) FROM chapters ch WHERE ch.catalog_id = k.id)
                        ELSE (SELECT COUNT(*) FROM items i WHERE i.catalog_id = k.id) END AS item_count,
                   CASE WHEN k.kind = 'comic' THEN (SELECT COUNT(*) FROM chapters ch WHERE ch.catalog_id = k.id AND ch.finished = 1)
                        ELSE (SELECT COUNT(*) FROM items i WHERE i.catalog_id = k.id AND i.watched = 1) END AS watched_count,
                   (SELECT COUNT(*) FROM gallery_images gi WHERE gi.catalog_id = k.id) AS image_count,
                   k.comic_status, k.new_chapters, (COALESCE(k.source_url, '') <> '') AS has_source,
                   CASE WHEN k.kind = 'comic' THEN (SELECT MAX(ch.read_at) FROM chapters ch WHERE ch.catalog_id = k.id) END AS last_read_at,
                   CASE WHEN k.kind = 'comic' THEN (SELECT MAX(ch.added_at) FROM chapters ch WHERE ch.catalog_id = k.id) END AS last_chapter_at,
                   CASE WHEN k.kind = 'comic' THEN (SELECT COUNT(*) FROM chapters ch WHERE ch.catalog_id = k.id AND ch.finished = 0
                        AND (ch.read_page > 0 OR ch.read_offset > 0.02)) ELSE 0 END AS started_count,
                   CASE WHEN k.kind = 'comic' THEN (SELECT COALESCE(SUM(CASE WHEN ch.finished = 1 THEN 1.0
                        WHEN ch.pages > 0 THEN MIN(1.0, (ch.read_page + ch.read_offset) * 1.0 / ch.pages) ELSE 0 END), 0)
                        FROM chapters ch WHERE ch.catalog_id = k.id) ELSE 0 END AS read_units
            FROM catalogs k LEFT JOIN categories g ON g.id = k.category_id
            WHERE k.profile_id = @profileId AND k.kind = @kind
            ORDER BY k.updated_at DESC
            """, new { profileId, kind }).ToList();
        if (cards.Count == 0) return cards;
        var byId = cards.ToDictionary(x => x.Id);

        foreach (var (catalogId, path) in c.Query<(long, string)>("""
            SELECT gi.catalog_id, gi.path FROM gallery_images gi JOIN catalogs k ON k.id = gi.catalog_id
            WHERE k.profile_id = @profileId AND k.kind = @kind ORDER BY gi.catalog_id, gi.position, gi.id
            """, new { profileId, kind }))
            if (byId.TryGetValue(catalogId, out var card) && card.Thumbs.Count < 12) card.Thumbs.Add(path);

        foreach (var (catalogId, name) in c.Query<(long, string)>("""
            SELECT ct.catalog_id, t.name FROM catalog_tags ct JOIN tags t ON t.id = ct.tag_id
            JOIN catalogs k ON k.id = ct.catalog_id WHERE k.profile_id = @profileId ORDER BY t.name
            """, new { profileId }))
            if (byId.TryGetValue(catalogId, out var card)) card.Tags.Add(name);
        return cards;
    }

    public Catalog? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<Catalog>("SELECT * FROM catalogs WHERE id=@id", new { id });
    }

    /// <summary>catalog → category → profile page style.</summary>
    public string EffectivePageStyle(long catalogId)
    {
        using var c = db.Open();
        var s = c.ExecuteScalar<string?>("""
            SELECT COALESCE(k.page_style, g.page_style, p.page_style)
            FROM catalogs k JOIN profiles p ON p.id = k.profile_id LEFT JOIN categories g ON g.id = k.category_id
            WHERE k.id = @catalogId
            """, new { catalogId });
        return PageStyles.Normalize(s);
    }

    // ---- create / update ------------------------------------------------------------------------

    public bool NameTaken(long profileId, string kind, string name, long? exceptId = null)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("""
            SELECT COUNT(*) FROM catalogs WHERE profile_id=@profileId AND kind=@kind
              AND lower(trim(name)) = lower(trim(@name)) AND (@exceptId IS NULL OR id <> @exceptId)
            """, new { profileId, kind, name, exceptId }) > 0;
    }

    public long Create(long profileId, string name, string kind = "catalog", long? categoryId = null)
    {
        name = name.Trim();
        if (name.Length == 0) name = kind switch { "catalog" => "Untitled catalog", "comic" => "Untitled comic", _ => "Untitled playlist" };
        if (NameTaken(profileId, kind, name)) throw new DuplicateNameException($"A {kind} named “{name}” already exists in this profile.");
        using var c = db.Open();
        var now = Db.Now();
        return c.ExecuteScalar<long>("""
            INSERT INTO catalogs(profile_id, category_id, kind, name, created_at, updated_at)
            VALUES(@profileId, @categoryId, @kind, @name, @now, @now) RETURNING id
            """, new { profileId, categoryId, kind, name, now });
    }

    public void Rename(long id, string name)
    {
        var cat = Get(id) ?? throw new InvalidOperationException("Catalog not found");
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Name required");
        if (NameTaken(cat.ProfileId, cat.Kind, name, id)) throw new DuplicateNameException($"A {cat.Kind} named “{name}” already exists in this profile.");
        Set(id, "name", name);
    }

    private static readonly HashSet<string> Settable =
    [
        "name", "description", "category_id", "cover_path", "backdrop_path", "backdrop_opts", "fields", "rating",
        "favorite", "spotlight_item_id", "page_style", "exclude_from_rankings", "view_prefs", "kind", "profile_id", "field_set_id",
        "own_fields", "source_url", "comic_folder", "comic_status",
    ];

    /// <summary>The About of catalogs: description, piece values, own pieces and set (for splitting descriptions, and undo).</summary>
    public List<AboutState> AboutOf(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return [];
        using var c = db.Open();
        return c.Query<AboutState>("SELECT id, description, fields, own_fields, field_set_id FROM catalogs WHERE id IN @ids", new { ids }).ToList();
    }

    /// <summary>Write the About of many catalogs at once (one transaction).</summary>
    public void SetAbout(IEnumerable<AboutState> states) => db.Tx((c, t) =>
    {
        var now = Db.Now();
        foreach (var s in states)
            c.Execute("""
                UPDATE catalogs SET description=@Description, fields=@Fields, own_fields=@OwnFields, field_set_id=@FieldSetId, updated_at=@now
                WHERE id=@Id
                """, new { s.Id, s.Description, s.Fields, s.OwnFields, s.FieldSetId, now }, t);
    });

    /// <summary>Set one column (whitelisted) and bump updated_at (except for pure view prefs).</summary>
    public void Set(long id, string column, object? value)
    {
        if (!Settable.Contains(column)) throw new ArgumentException($"Column {column} is not settable");
        using var c = db.Open();
        var touch = column == "view_prefs" ? "" : ", updated_at=@now";
        c.Execute($"UPDATE catalogs SET {column}=@value{touch} WHERE id=@id", new { id, value, now = Db.Now() });
    }

    // ---- comics: their state, and looking for their new chapters ----------------------------------------

    /// <summary>A comic's state, set by hand (<see cref="ComicStates"/>; null: not known).</summary>
    public void SetComicStatus(long id, string? status) => Set(id, "comic_status", ComicStates.Normalize(status));

    /// <summary>
    /// What a look at a comic's series page found: how many of its chapters the comic doesn't have, why the look
    /// couldn't be done (null when it could; the count from before stays), and the state the page gave (null when it
    /// gave none). A state the page changes becomes the comic's; one set by hand stays until then. Not a change to the
    /// comic itself: its "updated" stays.
    /// </summary>
    public void SetCheck(long id, int newChapters, string? note, string? siteStatus)
    {
        siteStatus = ComicStates.Normalize(siteStatus);
        using var c = db.Open();
        c.Execute("""
            UPDATE catalogs SET checked_at=@now, check_note=@note,
              new_chapters = CASE WHEN @note IS NULL THEN @newChapters ELSE new_chapters END,
              comic_status = CASE WHEN @siteStatus IS NOT NULL AND COALESCE(site_status, '') <> @siteStatus THEN @siteStatus ELSE comic_status END,
              site_status = COALESCE(@siteStatus, site_status)
            WHERE id=@id
            """, new { id, newChapters = Math.Max(0, newChapters), note, siteStatus, now = Db.Now() });
    }

    /// <summary>How many chapters on its series page a comic doesn't have (after getting some of them).</summary>
    public void SetNewChapters(long id, int count)
    {
        using var c = db.Open();
        c.Execute("UPDATE catalogs SET new_chapters=@count WHERE id=@id", new { id, count = Math.Max(0, count) });
    }

    /// <summary>
    /// A profile's comics whose series page is due a look for new chapters: those with a series page, not completed,
    /// not looked at since <paramref name="before"/> (ISO time); the longest unlooked-at first.
    /// </summary>
    public List<(long Id, string Url)> DueChecks(long profileId, string before, int limit)
    {
        using var c = db.Open();
        return c.Query<(long, string)>("""
            SELECT id, source_url FROM catalogs
            WHERE profile_id=@profileId AND kind='comic' AND COALESCE(source_url, '') <> '' AND COALESCE(comic_status, '') <> 'completed'
              AND (checked_at IS NULL OR checked_at < @before)
            ORDER BY COALESCE(checked_at, '') LIMIT @limit
            """, new { profileId, before, limit }).ToList();
    }

    /// <summary>A profile's comics that can be looked at for new chapters (with a series page, not completed).</summary>
    public int Checkable(long profileId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("""
            SELECT COUNT(*) FROM catalogs
            WHERE profile_id=@profileId AND kind='comic' AND COALESCE(source_url, '') <> '' AND COALESCE(comic_status, '') <> 'completed'
            """, new { profileId });
    }

    public void Touch(long id)
    {
        using var c = db.Open();
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@id", new { id, now = Db.Now() });
    }

    /// <summary>Move to another profile (categories are per profile, so the category is cleared).</summary>
    public void MoveToProfile(long id, long profileId)
    {
        using var c = db.Open();
        c.Execute("UPDATE catalogs SET profile_id=@profileId, category_id=NULL, updated_at=@now WHERE id=@id", new { id, profileId, now = Db.Now() });
    }

    /// <summary>
    /// Deletes the catalog, its clips, sections and gallery rows, and the files it owned: its pictures, and a comic's
    /// chapters kept in the library (chapters in the user's folders stay where they are).
    /// </summary>
    public void Delete(long id)
    {
        List<string> files;
        using (var c = db.Open())
        {
            files = c.Query<string>("""
                SELECT path FROM gallery_images WHERE catalog_id=@id
                UNION SELECT s.path FROM screenshots s JOIN items i ON i.id = s.item_id WHERE i.catalog_id=@id
                UNION SELECT path FROM chapters WHERE catalog_id=@id
                """, new { id }).ToList();
            c.Execute("DELETE FROM catalogs WHERE id=@id", new { id });
        }
        foreach (var rel in files) DeleteAssetIfUnused(rel);
        foreach (var folder in new[] { $"cat{id}", $"comics/{id}" })
            try
            {
                var dir = paths.AssetAbs(folder)!;
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Remove a file of the store unless some row still references it (covers can share gallery files).</summary>
    public void DeleteAssetIfUnused(string? rel) => _store.DeleteIfUnused(rel);

    /// <summary>Bump open tracking; returns the previous last-opened time (for "since last visit").</summary>
    public string? Open(long id)
    {
        using var c = db.Open();
        var prev = c.ExecuteScalar<string?>("SELECT last_opened_at FROM catalogs WHERE id=@id", new { id });
        var now = Db.Now();
        c.Execute("UPDATE catalogs SET open_count = open_count + 1, last_opened_at=@now WHERE id=@id", new { id, now });
        c.Execute("INSERT INTO activity(at, kind, catalog_id) VALUES(@now, 'catalog_open', @id)", new { id, now });
        return prev;
    }

    // ---- tags -----------------------------------------------------------------------------------

    public List<string> TagsOf(long catalogId)
    {
        using var c = db.Open();
        return c.Query<string>("SELECT t.name FROM catalog_tags ct JOIN tags t ON t.id = ct.tag_id WHERE ct.catalog_id=@catalogId ORDER BY t.name", new { catalogId }).ToList();
    }

    /// <summary>
    /// Every tag the profile uses, catalog and clip tags together (one spelling for each, case aside), the most used
    /// first: the tag editors suggest them.
    /// </summary>
    public List<TagUse> TagUse(long profileId)
    {
        using var c = db.Open();
        return c.Query<TagUse>("""
            SELECT name, SUM(n) AS count FROM (
              SELECT t.name AS name, COUNT(*) AS n FROM catalog_tags ct JOIN tags t ON t.id = ct.tag_id JOIN catalogs k ON k.id = ct.catalog_id
               WHERE k.profile_id = @profileId GROUP BY t.name
              UNION ALL
              SELECT j.value AS name, COUNT(*) AS n FROM items i JOIN catalogs k ON k.id = i.catalog_id,
                     json_each(CASE WHEN json_valid(i.tags) THEN i.tags ELSE '[]' END) j
               WHERE k.profile_id = @profileId AND j.type = 'text' AND trim(j.value) <> '' GROUP BY j.value)
            GROUP BY name COLLATE NOCASE ORDER BY count DESC, name COLLATE NOCASE
            """, new { profileId }).ToList();
    }

    public void SetTags(long catalogId, IEnumerable<string> tags) => db.Tx((c, t) =>
    {
        c.Execute("DELETE FROM catalog_tags WHERE catalog_id=@catalogId", new { catalogId }, t);
        foreach (var name in tags.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct())
        {
            var tagId = c.ExecuteScalar<long>("INSERT INTO tags(name) VALUES(@name) ON CONFLICT(name) DO UPDATE SET name=excluded.name RETURNING id", new { name }, t);
            c.Execute("INSERT OR IGNORE INTO catalog_tags(catalog_id, tag_id) VALUES(@catalogId, @tagId)", new { catalogId, tagId }, t);
        }
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() }, t);
    });

    // ---- sections -------------------------------------------------------------------------------

    public List<Section> Sections(long catalogId)
    {
        using var c = db.Open();
        return c.Query<Section>("SELECT * FROM sections WHERE catalog_id=@catalogId ORDER BY position, id", new { catalogId }).ToList();
    }

    public long AddSection(long catalogId, string name)
    {
        using var c = db.Open();
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM sections WHERE catalog_id=@catalogId", new { catalogId });
        var id = c.ExecuteScalar<long>("INSERT INTO sections(catalog_id, name, position) VALUES(@catalogId, @name, @pos) RETURNING id", new { catalogId, name = name.Trim(), pos });
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() });
        return id;
    }

    public void UpdateSection(long id, string name, string? description)
    {
        using var c = db.Open();
        c.Execute("UPDATE sections SET name=@name, description=@description WHERE id=@id", new { id, name = name.Trim(), description = string.IsNullOrWhiteSpace(description) ? null : description });
    }

    public void SetSectionCover(long id, string? path)
    {
        using var c = db.Open();
        c.Execute("UPDATE sections SET cover_path=@path WHERE id=@id", new { id, path });
    }

    /// <summary>Its clips fall back to ungrouped (FK SET NULL).</summary>
    public void DeleteSection(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM sections WHERE id=@id", new { id });
    }

    public void ReorderSections(IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++) c.Execute("UPDATE sections SET position=@p WHERE id=@id", new { p = i + 1, id = ids[i] }, t);
    });

    // ---- gallery --------------------------------------------------------------------------------

    public List<GalleryImage> Gallery(long catalogId)
    {
        using var c = db.Open();
        return c.Query<GalleryImage>("SELECT * FROM gallery_images WHERE catalog_id=@catalogId ORDER BY position, id", new { catalogId }).ToList();
    }

    /// <summary>
    /// The Gallery page: every image of the profile's catalogs plus its unassigned images, newest first, with the
    /// catalog's name and category. Playlists have no gallery (as in the Docker app).
    /// </summary>
    public List<GalleryImage> ProfileGallery(long profileId)
    {
        using var c = db.Open();
        return c.Query<GalleryImage>("""
            SELECT gi.*, k.name AS catalog_name, k.category_id, g.name AS category_name
            FROM gallery_images gi
            LEFT JOIN catalogs k ON k.id = gi.catalog_id
            LEFT JOIN categories g ON g.id = k.category_id
            WHERE (k.profile_id = @profileId AND k.kind = 'catalog') OR (gi.catalog_id IS NULL AND gi.profile_id = @profileId)
            ORDER BY gi.added_at DESC, gi.id DESC
            """, new { profileId }).ToList();
    }

    /// <summary>Copy image files into the store, sealed, as unassigned images of a profile (assets/gallery/), to be filed later.</summary>
    public List<GalleryImage> AddUnassignedImages(long profileId, IEnumerable<string> files)
    {
        var added = new List<GalleryImage>();
        using var c = db.Open();
        foreach (var f in files)
        {
            if (!File.Exists(f) || MediaKinds.KindOf(f) != "image") continue;
            var (abs, rel) = _store.NewFile("gallery", Path.GetFileName(f), c, null);
            vault.CopyIn(f, abs);
            var now = Db.Now();
            var id = c.ExecuteScalar<long>("INSERT INTO gallery_images(catalog_id, profile_id, path, position, added_at) VALUES(NULL, @profileId, @rel, 0, @now) RETURNING id",
                new { profileId, rel, now });
            added.Add(new GalleryImage { Id = id, ProfileId = profileId, Path = rel, AddedAt = now });
        }
        return added;
    }

    /// <summary>
    /// Move images into a catalog's gallery, at its end (null = make them unassigned). An image leaving a catalog stops
    /// being that catalog's cover, backdrop or section cover. The result can put everything back (<see cref="UndoMove"/>).
    /// </summary>
    public ImageMove MoveImages(IReadOnlyCollection<long> imageIds, long? catalogId, long profileId) => db.Tx((c, t) =>
    {
        var move = new ImageMove();
        var rows = c.Query<GalleryImage>("SELECT * FROM gallery_images WHERE id IN @imageIds", new { imageIds }, t).ToDictionary(r => r.Id);
        var pos = catalogId is null ? 0
            : c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM gallery_images WHERE catalog_id=@catalogId", new { catalogId }, t);
        var now = Db.Now();
        foreach (var id in imageIds.Distinct())
        {
            if (!rows.TryGetValue(id, out var row) || row.CatalogId == catalogId) continue;
            move.Images.Add((id, row.CatalogId, row.Position));
            if (row.CatalogId is long old)
            {
                var rel = row.Path;
                foreach (var col in new[] { "cover_path", "backdrop_path" })
                    if (c.Execute($"UPDATE catalogs SET {col}=NULL WHERE id=@old AND {col}=@rel", new { old, rel }, t) > 0)
                        move.Cleared.Add(("catalogs", old, col, rel));
                foreach (var sid in c.Query<long>("SELECT id FROM sections WHERE catalog_id=@old AND cover_path=@rel", new { old, rel }, t).ToList())
                {
                    c.Execute("UPDATE sections SET cover_path=NULL WHERE id=@sid", new { sid }, t);
                    move.Cleared.Add(("sections", sid, "cover_path", rel));
                }
                c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@old", new { old, now }, t);
            }
            c.Execute("UPDATE gallery_images SET catalog_id=@catalogId, profile_id=@profileId, position=@p WHERE id=@id",
                new { catalogId, profileId, p = catalogId is null ? 0 : ++pos, id }, t);
        }
        if (catalogId is not null && move.Images.Count > 0) c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now }, t);
        return move;
    });

    /// <summary>Put images back where a <see cref="MoveImages"/> found them, covers included.</summary>
    public void UndoMove(ImageMove move) => db.Tx((c, t) =>
    {
        foreach (var (id, from, position) in move.Images)
            c.Execute("UPDATE gallery_images SET catalog_id=@from, position=@position WHERE id=@id", new { id, from, position }, t);
        foreach (var (table, id, column, path) in move.Cleared)
        {
            var known = (table == "catalogs" && column is "cover_path" or "backdrop_path") || (table == "sections" && column == "cover_path");
            if (known) c.Execute($"UPDATE {table} SET {column}=@path WHERE id=@id AND {column} IS NULL", new { id, path }, t);
        }
    });

    /// <summary>Store measured pixel sizes (-1 marks a file that could not be read).</summary>
    public void SetImageSizes(IReadOnlyCollection<(long Id, int Width, int Height)> sizes)
    {
        if (sizes.Count == 0) return;
        db.Tx((c, t) =>
        {
            foreach (var (id, width, height) in sizes)
                c.Execute("UPDATE gallery_images SET width=@width, height=@height WHERE id=@id", new { id, width, height }, t);
        });
    }

    /// <summary>Copy picked image files into the asset store, sealed (assets/cat&lt;id&gt;/), and append them to the gallery.</summary>
    public List<GalleryImage> AddImages(long catalogId, IEnumerable<string> files)
    {
        var added = new List<GalleryImage>();
        using var c = db.Open();
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM gallery_images WHERE catalog_id=@catalogId", new { catalogId });
        foreach (var f in files)
        {
            if (!File.Exists(f) || MediaKinds.KindOf(f) != "image") continue;
            var (abs, rel) = _store.NewFile($"cat{catalogId}", Path.GetFileName(f), c, null);
            vault.CopyIn(f, abs);
            pos++;
            var id = c.ExecuteScalar<long>("INSERT INTO gallery_images(catalog_id, path, position, added_at) VALUES(@catalogId, @rel, @pos, @now) RETURNING id",
                new { catalogId, rel, pos, now = Db.Now() });
            added.Add(new GalleryImage { Id = id, CatalogId = catalogId, Path = rel, Position = (int)pos });
        }
        c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@catalogId", new { catalogId, now = Db.Now() });
        return added;
    }

    /// <summary>Stores a picture made in the app (a comic's cover from its first page) sealed in the gallery, at the end.</summary>
    public GalleryImage AddImageBytes(long catalogId, byte[] plain, string fileName, int width = 0, int height = 0)
    {
        using var c = db.Open();
        var (abs, rel) = _store.NewFile($"cat{catalogId}", fileName, c, null);
        vault.WriteAllBytes(abs, plain);
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) FROM gallery_images WHERE catalog_id=@catalogId", new { catalogId }) + 1;
        var id = c.ExecuteScalar<long>("""
            INSERT INTO gallery_images(catalog_id, path, position, width, height, added_at) VALUES(@catalogId, @rel, @pos, @width, @height, @now) RETURNING id
            """, new { catalogId, rel, pos, width, height, now = Db.Now() });
        return new GalleryImage { Id = id, CatalogId = catalogId, Path = rel, Position = (int)pos, Width = width, Height = height };
    }

    /// <summary>
    /// Saves an edited copy of an app picture (crop, rotate, mirror) as a new sealed asset next to it, points every row
    /// that used the old file at the new one (gallery, covers, backdrops), then deletes the old file if nothing else
    /// uses it. Returns the new asset path. A new name means no cached thumbnail of the old picture is shown again.
    /// </summary>
    public string ReplaceAssetWithEdit(string rel, byte[] plain, string ext, int width, int height)
    {
        if (AssetStore.IsExternal(rel)) throw new InvalidOperationException("Only the app's own pictures can be edited in place.");
        if (paths.AssetAbs(rel) is null) throw new InvalidOperationException("Unknown picture.");
        var (folder, oldName) = AssetStore.Split(_store.NameOf(rel));
        var stem = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(oldName), @"-edit\d*$", "");
        var (abs, newRel) = _store.NewFile(folder, stem + "-edit" + ext);
        vault.WriteAllBytes(abs, plain);
        db.Tx((c, t) =>
        {
            c.Execute("UPDATE gallery_images SET path=@newRel, width=@width, height=@height WHERE path=@rel", new { rel, newRel, width, height }, t);
            foreach (var (table, column) in AssetStore.Refs)
                c.Execute($"UPDATE {table} SET {column}=@newRel WHERE {column}=@rel", new { rel, newRel }, t);
        });
        DeleteAssetIfUnused(rel);
        return newRel;
    }

    /// <summary>Remove an image; clears it as cover / backdrop / section cover, then deletes the file if unused.</summary>
    public void DeleteImage(long imageId)
    {
        string? rel;
        using (var c = db.Open())
        {
            var row = c.QueryFirstOrDefault<GalleryImage>("SELECT * FROM gallery_images WHERE id=@imageId", new { imageId });
            if (row is null) return;
            rel = row.Path;
            c.Execute("DELETE FROM gallery_images WHERE id=@imageId", new { imageId });
            if (row.CatalogId is long cid)
            {
                c.Execute("UPDATE catalogs SET cover_path=NULL WHERE id=@cid AND cover_path=@rel", new { cid, rel });
                c.Execute("UPDATE catalogs SET backdrop_path=NULL WHERE id=@cid AND backdrop_path=@rel", new { cid, rel });
                c.Execute("UPDATE sections SET cover_path=NULL WHERE catalog_id=@cid AND cover_path=@rel", new { cid, rel });
            }
        }
        DeleteAssetIfUnused(rel);
    }

    public void ReorderImages(IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++) c.Execute("UPDATE gallery_images SET position=@p WHERE id=@id", new { p = i + 1, id = ids[i] }, t);
    });

    // ---- journal --------------------------------------------------------------------------------

    public List<JournalEntry> Journal(long catalogId)
    {
        using var c = db.Open();
        return c.Query<JournalEntry>("SELECT * FROM journal WHERE catalog_id=@catalogId ORDER BY at DESC, id DESC LIMIT 500", new { catalogId }).ToList();
    }

    public JournalEntry AddJournal(long catalogId, string body)
    {
        using var c = db.Open();
        var now = Db.Now();
        var id = c.ExecuteScalar<long>("INSERT INTO journal(catalog_id, body, at) VALUES(@catalogId, @body, @now) RETURNING id", new { catalogId, body = body.Trim(), now });
        return new JournalEntry { Id = id, CatalogId = catalogId, Body = body.Trim(), At = now };
    }

    public void DeleteJournal(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM journal WHERE id=@id", new { id });
    }
}
