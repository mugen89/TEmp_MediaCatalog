using System.Security.Cryptography;
using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

public sealed class ProfileRepo(Db db)
{
    public List<Profile> All()
    {
        using var c = db.Open();
        return c.Query<Profile>("""
            SELECT p.*, (SELECT COUNT(*) FROM catalogs k WHERE k.profile_id = p.id AND k.kind = 'catalog') AS catalog_count
            FROM profiles p ORDER BY p.position, p.id
            """).ToList();
    }

    public Profile? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<Profile>("""
            SELECT p.*, (SELECT COUNT(*) FROM catalogs k WHERE k.profile_id = p.id AND k.kind = 'catalog') AS catalog_count
            FROM profiles p WHERE p.id = @id
            """, new { id });
    }

    public long Create(string name, string pageStyle = PageStyles.General, string icon = "", string color = "#22C55E", string? description = null)
    {
        using var c = db.Open();
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM profiles");
        return c.ExecuteScalar<long>("""
            INSERT INTO profiles(name, description, icon, color, page_style, position)
            VALUES(@name, @description, @icon, @color, @pageStyle, @pos) RETURNING id
            """, new { name = name.Trim(), description, icon, color, pageStyle = PageStyles.Normalize(pageStyle), pos });
    }

    public void Update(Profile p)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE profiles SET name=@Name, description=@Description, icon=@Icon, color=@Color,
              page_style=@PageStyle, theme=@Theme, cover_path=@CoverPath, position=@Position
            WHERE id=@Id
            """, p);
    }

    public void SavePrefs(long id, string prefsJson)
    {
        using var c = db.Open();
        c.Execute("UPDATE profiles SET prefs=@prefsJson WHERE id=@id", new { id, prefsJson });
    }

    public void Touch(long id)
    {
        using var c = db.Open();
        c.Execute("UPDATE profiles SET last_opened_at=@now WHERE id=@id", new { id, now = Db.Now() });
    }

    public void Reorder(IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++) c.Execute("UPDATE profiles SET position=@p WHERE id=@id", new { p = i + 1, id = ids[i] }, t);
    });

    /// <summary>Deletes the profile and everything in it (catalogs, clips, links, folders cascade).</summary>
    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM profiles WHERE id=@id", new { id });
    }

    // ---- PIN lock -----------------------------------------------------------------------------
    // Not encryption: the DB is a plain file. A PIN only keeps a profile out of casual view.

    public void SetPin(long id, string? pin)
    {
        using var c = db.Open();
        c.Execute("UPDATE profiles SET pin_hash=@h WHERE id=@id", new { id, h = string.IsNullOrEmpty(pin) ? null : HashPin(pin) });
    }

    public static bool VerifyPin(Profile p, string pin)
    {
        if (string.IsNullOrEmpty(p.PinHash)) return true;
        var parts = p.PinHash.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
        var iter = int.Parse(parts[1]);
        var salt = Convert.FromBase64String(parts[2]);
        var want = Convert.FromBase64String(parts[3]);
        var got = Rfc2898DeriveBytes.Pbkdf2(pin, salt, iter, HashAlgorithmName.SHA256, want.Length);
        return CryptographicOperations.FixedTimeEquals(got, want);
    }

    private static string HashPin(string pin)
    {
        const int iter = 120_000;
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, iter, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${iter}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
}

public sealed class CategoryRepo(Db db)
{
    public List<Category> ForProfile(long profileId)
    {
        using var c = db.Open();
        return c.Query<Category>("""
            SELECT g.*, (SELECT COUNT(*) FROM catalogs k WHERE k.category_id = g.id AND k.kind = 'catalog') AS catalog_count
            FROM categories g WHERE g.profile_id = @profileId ORDER BY g.position, g.name
            """, new { profileId }).ToList();
    }

    public Category? Get(long id)
    {
        using var c = db.Open();
        return c.QueryFirstOrDefault<Category>("SELECT * FROM categories WHERE id=@id", new { id });
    }

    /// <summary>Create (or return the existing) category with this name in the profile.</summary>
    public long Ensure(long profileId, string name, string? fieldsJson = null)
    {
        using var c = db.Open();
        var existing = c.ExecuteScalar<long?>("SELECT id FROM categories WHERE profile_id=@profileId AND name=@name COLLATE NOCASE", new { profileId, name = name.Trim() });
        if (existing is long id) return id;
        var pos = c.ExecuteScalar<long>("SELECT COALESCE(MAX(position), 0) + 1 FROM categories WHERE profile_id=@profileId", new { profileId });
        return c.ExecuteScalar<long>("INSERT INTO categories(profile_id, name, fields, position) VALUES(@profileId, @name, @fields, @pos) RETURNING id",
            new { profileId, name = name.Trim(), fields = fieldsJson ?? "[]", pos });
    }

    public void Update(Category g)
    {
        using var c = db.Open();
        c.Execute("""
            UPDATE categories SET name=@Name, description=@Description, color=@Color, icon=@Icon,
              page_style=@PageStyle, fields=@Fields, position=@Position WHERE id=@Id
            """, g);
    }

    public void Reorder(IReadOnlyList<long> ids) => db.Tx((c, t) =>
    {
        for (var i = 0; i < ids.Count; i++) c.Execute("UPDATE categories SET position=@p WHERE id=@id", new { p = i + 1, id = ids[i] }, t);
    });

    /// <summary>Catalogs in it become uncategorized (FK SET NULL).</summary>
    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM categories WHERE id=@id", new { id });
    }
}

public sealed class SettingsRepo(Db db)
{
    public string? Get(string key)
    {
        using var c = db.Open();
        return c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key=@key", new { key });
    }

    public void Set(string key, string? value)
    {
        using var c = db.Open();
        if (value is null) c.Execute("DELETE FROM settings WHERE key=@key", new { key });
        else c.Execute("INSERT INTO settings(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value=excluded.value", new { key, value });
    }

    public T? GetJson<T>(string key) => Json.Read<T>(Get(key));
    public void SetJson<T>(string key, T value) => Set(key, Json.Write(value));
}
