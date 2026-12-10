using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>Which fields a catalog shows, and where they came from.</summary>
/// <param name="Source">"set" (the catalog's own pick), "category", "default" (the profile's default set) or "none".</param>
public sealed record EffectiveFields(List<FieldDef> Defs, FieldSet? Set, string Source);

/// <summary>One piece of a catalog's About: from its set (or category), or its own (<see cref="Catalog.OwnFields"/>).</summary>
public sealed record AboutPiece(FieldDef Def, bool Own);

/// <summary>
/// Field sets: named lists of custom fields per profile. A catalog shows its own set if it picked one, else its
/// category's fields (the older way, still honoured), else the profile's default set.
/// </summary>
public sealed class FieldSetRepo(Db db)
{
    public List<FieldSet> ForProfile(long profileId)
    {
        using var c = db.Open();
        return c.Query<FieldSet>("""
            SELECT s.*, (SELECT COUNT(*) FROM catalogs k WHERE k.field_set_id = s.id) AS catalog_count
            FROM field_sets s WHERE s.profile_id = @profileId ORDER BY s.position, s.name COLLATE NOCASE
            """, new { profileId }).ToList();
    }

    public FieldSet? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<FieldSet>("SELECT * FROM field_sets WHERE id=@id", new { id });
    }

    public FieldSet? Default(long profileId)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<FieldSet>("SELECT * FROM field_sets WHERE profile_id=@profileId AND is_default=1 LIMIT 1", new { profileId });
    }

    public long Create(long profileId, string name, IReadOnlyList<FieldDef> fields, bool isDefault = false) => db.Tx((c, t) =>
    {
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM field_sets WHERE profile_id=@profileId", new { profileId }, t);
        var first = c.ExecuteScalar<long>("SELECT COUNT(*) FROM field_sets WHERE profile_id=@profileId", new { profileId }, t) == 0;
        if (isDefault || first) c.Execute("UPDATE field_sets SET is_default=0 WHERE profile_id=@profileId", new { profileId }, t);
        return c.ExecuteScalar<long>("""
            INSERT INTO field_sets(profile_id, name, fields, is_default, position) VALUES(@profileId, @name, @fields, @def, @pos) RETURNING id
            """, new { profileId, name = name.Trim(), fields = Json.Write(fields), def = isDefault || first, pos }, t);
    });

    public void Update(long id, string name, IReadOnlyList<FieldDef> fields)
    {
        using var c = db.Open();
        c.Execute("UPDATE field_sets SET name=@name, fields=@fields WHERE id=@id", new { id, name = name.Trim(), fields = Json.Write(fields) });
    }

    /// <summary>Make a set the profile's default (null: no default).</summary>
    public void SetDefault(long profileId, long? id) => db.Tx((c, t) =>
    {
        c.Execute("UPDATE field_sets SET is_default=0 WHERE profile_id=@profileId", new { profileId }, t);
        if (id is long x) c.Execute("UPDATE field_sets SET is_default=1 WHERE id=@x AND profile_id=@profileId", new { x, profileId }, t);
    });

    /// <summary>Delete a set. Catalogs that used it fall back to their category / the default; their values stay.</summary>
    public void Delete(long id) => db.Tx((c, t) =>
    {
        c.Execute("UPDATE catalogs SET field_set_id=NULL WHERE field_set_id=@id", new { id }, t);
        c.Execute("DELETE FROM field_sets WHERE id=@id", new { id }, t);
    });

    public void Reorder(IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++) c.Execute("UPDATE field_sets SET position=@p WHERE id=@id", new { p = i + 1, id = ids[i] }, t);
    });

    public EffectiveFields Effective(Catalog k)
    {
        if (k.FieldSetId is long sid && Get(sid) is { } own) return new(own.FieldDefs, own, "set");
        if (k.CategoryId is long cid)
        {
            using var c = db.Open();
            var json = c.ExecuteScalar<string?>("SELECT fields FROM categories WHERE id=@cid", new { cid });
            var defs = Json.Read<List<FieldDef>>(json ?? "[]") ?? [];
            if (defs.Count > 0) return new(defs, null, "category");
        }
        if (Default(k.ProfileId) is { } d) return new(d.FieldDefs, d, "default");
        return new([], null, "none");
    }

    /// <summary>Every About piece of a catalog: its set's (see <see cref="Effective"/>), then its own (a key the set has is the set's).</summary>
    public List<AboutPiece> Pieces(Catalog k, EffectiveFields? eff = null)
    {
        var list = (eff ?? Effective(k)).Defs.Select(d => new AboutPiece(d, false)).ToList();
        foreach (var d in k.OwnFieldDefs)
            if (d.Key.Length > 0 && list.All(p => !p.Def.Key.Equals(d.Key, StringComparison.OrdinalIgnoreCase))) list.Add(new AboutPiece(d, true));
        return list;
    }

    /// <summary>Key → label of every piece the profile's sets and categories define (to name a value kept from another set).</summary>
    public Dictionary<string, string> KnownLabels(long profileId)
    {
        using var c = db.Open();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lists = c.Query<string>("SELECT fields FROM field_sets WHERE profile_id=@profileId UNION ALL SELECT fields FROM categories WHERE profile_id=@profileId",
            new { profileId });
        foreach (var json in lists)
            foreach (var d in Json.Read<List<FieldDef>>(json) ?? [])
                if (d.Key.Length > 0 && !string.IsNullOrWhiteSpace(d.Label)) map.TryAdd(d.Key, d.Label);
        return map;
    }
}
