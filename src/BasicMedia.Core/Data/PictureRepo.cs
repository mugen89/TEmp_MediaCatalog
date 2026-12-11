using System.Security.Cryptography;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>A picture (asset-relative or absolute path) and the folder an export puts it in.</summary>
public sealed record PictureFile(string Path, string Folder);

/// <summary>What <see cref="PictureRepo.Export"/> did.</summary>
public sealed record PictureExportReport(int Exported, int Missing, int Failed, IReadOnlyList<string> Errors);

/// <summary>Which pictures belong to a profile, and plain copies of them for use outside the app (see <see cref="AssetVault"/>).</summary>
public sealed class PictureRepo(Db db, AppPaths paths, AssetVault vault)
{
    private readonly AssetStore _store = new(db, paths);

    public const string Unfiled = "Not in a catalog", ProfileFolder = "Profile", Playlists = "Playlists", Comics = "Comics", Screenshots = "Screenshots";

    private sealed class Row
    {
        public long Id { get; set; }
        public string? Name { get; set; }
        public string? Kind { get; set; }
        public long? CatalogId { get; set; }
        public string? Path { get; set; }
        public string? Backdrop { get; set; }
    }

    /// <summary>
    /// Every picture of a profile, once each: a catalog's gallery, cover, backdrop, section covers and clip covers in a
    /// folder named after the catalog (playlists under "Playlists", comics under "Comics"), its screenshots in "&lt;catalog&gt;\Screenshots",
    /// pictures not filed into a catalog in "Not in a catalog", and the profile's own picture in "Profile".
    /// </summary>
    public List<PictureFile> ForProfile(long profileId)
    {
        using var c = db.Open();
        var p = new { profileId };
        var catalogs = c.Query<Row>("""
            SELECT id AS Id, name AS Name, kind AS Kind, cover_path AS Path, backdrop_path AS Backdrop
            FROM catalogs WHERE profile_id=@profileId ORDER BY kind, name COLLATE NOCASE, id
            """, p).ToList();

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Unfiled, ProfileFolder, Playlists, Comics };
        var folderOf = new Dictionary<long, string>();
        foreach (var k in catalogs)
        {
            var name = SafeName(k.Name) ?? $"Catalog {k.Id}";
            var parent = k.Kind switch { "catalog" => null, "comic" => Comics, _ => Playlists };
            var folder = parent is null ? name : System.IO.Path.Combine(parent, name);
            for (var i = 2; !used.Add(folder); i++)
                folder = parent is null ? $"{name} ({i})" : System.IO.Path.Combine(parent, $"{name} ({i})");
            folderOf[k.Id] = folder;
        }

        var list = new List<PictureFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path, string folder)
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return; // a web picture, not a file
            if (seen.Add(path)) list.Add(new PictureFile(path, folder));
        }
        string FolderOf(long? id) => id is long v && folderOf.TryGetValue(v, out var f) ? f : Unfiled;

        foreach (var g in c.Query<Row>("""
                     SELECT g.catalog_id AS CatalogId, g.path AS Path FROM gallery_images g JOIN catalogs k ON k.id = g.catalog_id
                     WHERE k.profile_id=@profileId ORDER BY g.catalog_id, g.position, g.id
                     """, p))
            Add(g.Path, FolderOf(g.CatalogId));
        foreach (var k in catalogs)
        {
            Add(k.Path, folderOf[k.Id]);
            Add(k.Backdrop, folderOf[k.Id]);
        }
        foreach (var s in c.Query<Row>("""
                     SELECT s.catalog_id AS CatalogId, s.cover_path AS Path FROM sections s JOIN catalogs k ON k.id = s.catalog_id
                     WHERE k.profile_id=@profileId AND s.cover_path IS NOT NULL ORDER BY s.catalog_id, s.position, s.id
                     """, p))
            Add(s.Path, FolderOf(s.CatalogId));
        foreach (var i in c.Query<Row>("""
                     SELECT i.catalog_id AS CatalogId, i.cover_path AS Path FROM items i JOIN catalogs k ON k.id = i.catalog_id
                     WHERE k.profile_id=@profileId AND i.cover_path IS NOT NULL AND i.cover_is_shot = 0 ORDER BY i.catalog_id, i.position, i.id
                     """, p))
            Add(i.Path, FolderOf(i.CatalogId));
        foreach (var s in c.Query<Row>("""
                     SELECT i.catalog_id AS CatalogId, s.path AS Path FROM screenshots s
                     JOIN items i ON i.id = s.item_id JOIN catalogs k ON k.id = i.catalog_id
                     WHERE k.profile_id=@profileId ORDER BY i.catalog_id, s.item_id, s.t, s.id
                     """, p))
            Add(s.Path, System.IO.Path.Combine(FolderOf(s.CatalogId), Screenshots));
        foreach (var g in c.Query<string>("SELECT path FROM gallery_images WHERE catalog_id IS NULL AND profile_id=@profileId ORDER BY id", p))
            Add(g, Unfiled);
        Add(c.ExecuteScalar<string?>("SELECT cover_path FROM profiles WHERE id=@profileId", p), ProfileFolder);
        return list;
    }

    /// <summary>
    /// Plain copies of <paramref name="files"/> under <paramref name="root"/>, each in its folder. A name already taken
    /// gets a number; a missing or unreadable picture is counted and skipped.
    /// </summary>
    public PictureExportReport Export(IReadOnlyList<PictureFile> files, string root, IProgress<(int Done, int Total)>? progress = null,
        CancellationToken ct = default)
    {
        int done = 0, exported = 0, missing = 0, failed = 0;
        var errors = new List<string>();
        var names = _store.NamesOf(files.Select(f => f.Path));
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var abs = paths.AssetAbs(f.Path);
            if (abs is null || !File.Exists(abs)) missing++;
            else
                try
                {
                    var dir = System.IO.Path.Combine(root, f.Folder);
                    Directory.CreateDirectory(dir);
                    var name = FileNameOf(names.GetValueOrDefault(f.Path) ?? f.Path, abs);
                    vault.Export(abs, System.IO.Path.Combine(dir, AppPaths.UniqueFileName(dir, name)));
                    exported++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    failed++;
                    if (errors.Count < 20) errors.Add($"{f.Path}: {e.Message}");
                }
            progress?.Report((++done, files.Count));
        }
        return new PictureExportReport(exported, missing, failed, errors);
    }

    /// <summary>
    /// The name an exported picture gets: the one it had in the store (kept for a file whose name is hidden), with the
    /// ending its first bytes say when that name has none.
    /// </summary>
    public string FileNameOf(string name, string abs)
    {
        var file = System.IO.Path.GetFileName(name.Replace('/', System.IO.Path.DirectorySeparatorChar));
        if (System.IO.Path.HasExtension(file) && !AssetStore.IsHidden(name)) return file;
        string? ext = null;
        try
        {
            using var s = vault.OpenRead(abs);
            var head = new byte[64];
            var n = s.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            ext = BasicMedia.Core.Comics.ImageSize.Extension(head.AsSpan(0, n));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or VaultException or CryptographicException) { }
        if (AssetStore.IsHidden(name)) file = "picture";
        return file + (ext ?? (System.IO.Path.HasExtension(file) ? "" : ".jpg"));
    }

    /// <summary>A name usable as a Windows folder name, or null when nothing usable is left.</summary>
    public static string? SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var chars = name.Select(ch => bad.Contains(ch) || char.IsControl(ch) ? '_' : ch).ToArray();
        var s = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.', ' ');
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        if (s.Length == 0) return null;
        var stem = s.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            s = "_" + s;
        return s;
    }
}
