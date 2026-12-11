using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BasicMedia.Core.Data;

/// <summary>What <see cref="AssetStore.HideAll"/> did.</summary>
public sealed record HideReport(int Renamed, int Already, int Missing, int Failed, int Thumbs, int Folders, IReadOnlyList<string> Errors);

/// <summary>How the store's files are named now (see <see cref="AssetStore.NameCounts"/>).</summary>
public sealed record NameCounts(int Hidden, int Named, int NamedThumbs);

/// <summary>
/// Where the app's own files go in <c>Data\assets</c> and what they're called: readable names in folders that say what
/// they hold (<c>cat12/cover.jpg</c>, <c>screenshots/shot-40.jpg</c>, <c>comics/7/Series - Ch 0001.cbz</c>), or, once
/// <see cref="HideNames"/> is on, random ones with no ending in folders named by their first two letters
/// (<c>3f/3fa9…</c>), so nothing outside the app tells what a file is. The name a hidden file had, or would have had,
/// is kept in the <c>asset_names</c> table: exports and copies take it from there.
/// <para>Every database column that points into the store is in <see cref="Refs"/>: renaming a file moves all of them.</para>
/// </summary>
public sealed partial class AssetStore(Db db, AppPaths paths)
{
    public const string HideNamesKey = "store.hideNames";
    public const string ComicsKey = "store.comics";

    /// <summary>Every column holding a path into the store (relative to Data\assets; absolute paths and web addresses are other files).</summary>
    public static readonly (string Table, string Column)[] Refs =
    [
        ("gallery_images", "path"), ("screenshots", "path"), ("catalogs", "cover_path"), ("catalogs", "backdrop_path"),
        ("sections", "cover_path"), ("items", "cover_path"), ("profiles", "cover_path"), ("chapters", "path"),
    ];

    [GeneratedRegex("^[0-9a-f]{2}/[0-9a-f]{32}$")]
    private static partial Regex HiddenPattern();

    /// <summary>Whether a store path is a random name.</summary>
    public static bool IsHidden(string rel) => HiddenPattern().IsMatch(rel.Replace('\\', '/'));

    /// <summary>A path that isn't in the store: an absolute one (the user's own files) or a web address.</summary>
    public static bool IsExternal(string path) =>
        Path.IsPathRooted(path) || path.Contains("://", StringComparison.Ordinal) || path.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    // The flags are read every time (one small query), so every AssetStore of a library agrees at once.

    /// <summary>New files get random names (turned on by <see cref="HideAll"/>).</summary>
    public bool HideNames => Flag(HideNamesKey);

    /// <summary>Comics are kept in the store, sealed: chapters got from web pages are saved there.</summary>
    public bool ComicsInStore => Flag(ComicsKey);

    public void SetComicsInStore(bool on) => SetFlag(ComicsKey, on);

    private bool Flag(string key)
    {
        using var c = db.Open();
        return Flag(c, null, key);
    }

    private static bool Flag(SqliteConnection c, SqliteTransaction? t, string key) =>
        c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key=@key", new { key }, t) == "1";

    private void SetFlag(string key, bool on)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO settings(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            new { key, value = on ? "1" : "0" });
    }

    /// <summary><see cref="HideNames"/>, read through a connection that may be in a transaction.</summary>
    public static bool HiddenOn(SqliteConnection c, SqliteTransaction? t) => Flag(c, t, HideNamesKey);

    // ---- naming ---------------------------------------------------------------------------------------

    /// <summary>
    /// Where a new file goes: its absolute path and the path the database keeps. <paramref name="folder"/> and
    /// <paramref name="fileName"/> are what a readable name would be ("cat12", "cover.jpg"); with hidden names they're
    /// only remembered.
    /// </summary>
    public (string Abs, string Rel) NewFile(string folder, string fileName)
    {
        using var c = db.Open();
        return NewFile(folder, fileName, c, null);
    }

    /// <summary>
    /// <see cref="NewFile(string, string)"/> inside a transaction: what is remembered of a hidden name is written in it
    /// (writing through another connection would wait for this one's lock).
    /// </summary>
    public (string Abs, string Rel) NewFile(string folder, string fileName, SqliteConnection c, SqliteTransaction? t)
    {
        folder = folder.Replace('\\', '/').Trim('/');
        if (HiddenOn(c, t))
        {
            var (abs, rel) = NewHidden();
            c.Execute("INSERT INTO asset_names(path, name) VALUES(@rel, @name) ON CONFLICT(path) DO UPDATE SET name=excluded.name",
                new { rel, name = folder.Length > 0 ? $"{folder}/{fileName}" : fileName }, t);
            return (abs, rel);
        }
        var dir = folder.Length > 0 ? Path.Combine(paths.AssetsDir, folder.Replace('/', Path.DirectorySeparatorChar)) : paths.AssetsDir;
        Directory.CreateDirectory(dir);
        var name = AppPaths.UniqueFileName(dir, fileName);
        return (Path.Combine(dir, name), folder.Length > 0 ? $"{folder}/{name}" : name);
    }

    /// <summary>Splits a readable store path into its folder and file name ("cat12/a.jpg" → "cat12", "a.jpg").</summary>
    public static (string Folder, string Name) Split(string rel)
    {
        rel = rel.Replace('\\', '/');
        var slash = rel.LastIndexOf('/');
        return slash >= 0 ? (rel[..slash], rel[(slash + 1)..]) : ("", rel);
    }

    private (string Abs, string Rel) NewHidden()
    {
        while (true)
        {
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var rel = $"{id[..2]}/{id}";
            var abs = paths.AssetAbs(rel)!;
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            if (!File.Exists(abs)) return (abs, rel);
        }
    }

    /// <summary>Keeps the name a hidden file stands for.</summary>
    public void Remember(string rel, string name)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO asset_names(path, name) VALUES(@rel, @name) ON CONFLICT(path) DO UPDATE SET name=excluded.name", new { rel, name });
    }

    public void Forget(string rel)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM asset_names WHERE path=@rel", new { rel });
    }

    /// <summary>The name a store file stands for ("cat12/cover.jpg"): the one remembered for a hidden file, else its own.</summary>
    public string NameOf(string rel)
    {
        using var c = db.Open();
        return NameOf(rel, c, null);
    }

    /// <summary><see cref="NameOf(string)"/> through a connection that may be in a transaction.</summary>
    public static string NameOf(string rel, SqliteConnection c, SqliteTransaction? t) =>
        IsExternal(rel) ? rel : c.ExecuteScalar<string?>("SELECT name FROM asset_names WHERE path=@rel", new { rel }, t) ?? rel;

    /// <summary>The names many store files stand for, at once (exports).</summary>
    public Dictionary<string, string> NamesOf(IEnumerable<string> rels)
    {
        var wanted = rels.Where(r => !IsExternal(r)).Distinct(StringComparer.Ordinal).ToList();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wanted.Count == 0) return names;
        using var c = db.Open();
        foreach (var chunk in wanted.Chunk(500))
            foreach (var (path, name) in c.Query<(string, string)>("SELECT path, name FROM asset_names WHERE path IN @chunk", new { chunk }))
                names[path] = name;
        return names;
    }

    /// <summary>The hidden files remembered under <paramref name="name"/> (an import finds what it brought in before).</summary>
    public static List<string> PathsNamed(string name, SqliteConnection c, SqliteTransaction? t) =>
        c.Query<string>("SELECT path FROM asset_names WHERE name=@name", new { name }, t).ToList();

    // ---- what uses a file -----------------------------------------------------------------------------

    private static readonly string UsedSql = "SELECT " + string.Join(" + ", Refs.Select(r => $"(SELECT COUNT(*) FROM {r.Table} WHERE {r.Column}=@rel)"));

    /// <summary>Whether any row points at the store file <paramref name="rel"/>.</summary>
    public static bool IsUsed(SqliteConnection c, string rel, SqliteTransaction? t = null) => c.ExecuteScalar<long>(UsedSql, new { rel }, t) > 0;

    /// <summary>Deletes a store file (and what is remembered of it) once no row points at it. Returns whether it went.</summary>
    public bool DeleteIfUnused(string? rel)
    {
        if (string.IsNullOrEmpty(rel) || IsExternal(rel)) return false;
        using var c = db.Open();
        if (IsUsed(c, rel)) return false;
        var abs = paths.AssetAbs(rel);
        try
        {
            if (abs is not null && File.Exists(abs)) File.Delete(abs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        c.Execute("DELETE FROM asset_names WHERE path=@rel", new { rel });
        return true;
    }

    // ---- deleting later --------------------------------------------------------------------------------

    /// <summary>
    /// Store files to delete once <paramref name="due"/> has passed and nothing uses them any more (see
    /// <see cref="PurgeTrash"/>). Only files put here are ever deleted that way: a library restored from a backup
    /// can't make the store lose files it doesn't know about.
    /// </summary>
    public static void TrashLater(SqliteConnection c, SqliteTransaction? t, IEnumerable<string> rels, DateTime due)
    {
        var at = due.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var rel in rels.Where(r => !string.IsNullOrEmpty(r) && !IsExternal(r)).Distinct(StringComparer.Ordinal))
            c.Execute("INSERT INTO asset_trash(path, due_at) VALUES(@rel, @at) ON CONFLICT(path) DO UPDATE SET due_at=excluded.due_at", new { rel, at }, t);
    }

    /// <summary>Takes files off the list (what they were trashed for was undone).</summary>
    public static void Untrash(SqliteConnection c, SqliteTransaction? t, IEnumerable<string> rels)
    {
        var list = rels.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count > 0) c.Execute("DELETE FROM asset_trash WHERE path IN @list", new { list }, t);
    }

    /// <summary>Deletes the trashed files that are due and that nothing uses (one used again just leaves the list). Returns how many went.</summary>
    public int PurgeTrash()
    {
        List<string> due;
        var now = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        using (var c = db.Open()) due = c.Query<string>("SELECT path FROM asset_trash WHERE due_at <= @now", new { now }).ToList();
        var gone = 0;
        foreach (var rel in due)
        {
            using var c = db.Open();
            if (!IsUsed(c, rel))
            {
                var abs = paths.AssetAbs(rel);
                try
                {
                    if (abs is not null && File.Exists(abs)) File.Delete(abs);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // tried again next time
                c.Execute("DELETE FROM asset_names WHERE path=@rel", new { rel });
                gone++;
            }
            c.Execute("DELETE FROM asset_trash WHERE path=@rel", new { rel });
        }
        return gone;
    }

    // ---- hiding every name ----------------------------------------------------------------------------

    /// <summary>How many store files have random names, how many still have readable ones, and link thumbnails still ending in .img.</summary>
    public NameCounts NameCounts()
    {
        int hidden = 0, named = 0, thumbs = 0;
        foreach (var rel in StoreRels()) if (IsHidden(rel)) hidden++; else named++;
        if (Directory.Exists(paths.WebThumbCacheDir))
            thumbs = Directory.EnumerateFiles(paths.WebThumbCacheDir, "*.img").Count();
        return new NameCounts(hidden, named, thumbs);
    }

    /// <summary>Every file in Data\assets as a store path (files being written are left out).</summary>
    private IEnumerable<string> StoreRels()
    {
        if (!Directory.Exists(paths.AssetsDir)) yield break;
        foreach (var f in Directory.EnumerateFiles(paths.AssetsDir, "*", SearchOption.AllDirectories))
            if (!f.EndsWith(AssetVault.TempSuffix, StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                yield return paths.ToAssetRel(f);
    }

    /// <summary>
    /// Gives every file in the store a random name and turns <see cref="HideNames"/> on, so new files get one too.
    /// A file gets its new name as a second link (a copy where the disk can't link), every row pointing at it is moved
    /// in one transaction, and only then does the old name go: stopped at any point, nothing points at a missing file.
    /// Link thumbnails lose their ".img" ending, and folders left empty go.
    /// </summary>
    public HideReport HideAll(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        SetFlag(HideNamesKey, true);
        int renamed = 0, already = 0, missing = 0, failed = 0;
        var errors = new List<string>();

        // what the rows point at: each file (whatever the case) and every spelling of it
        var used = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> known;
        ILookup<string, string> byName;
        using (var c = db.Open())
        {
            foreach (var (table, column) in Refs)
                foreach (var p in c.Query<string>($"SELECT DISTINCT {column} FROM {table} WHERE {column} IS NOT NULL AND {column} <> ''"))
                {
                    if (IsExternal(p)) continue;
                    var key = p.Replace('\\', '/');
                    if (!used.TryGetValue(key, out var spellings)) used[key] = spellings = new HashSet<string>(StringComparer.Ordinal);
                    spellings.Add(p);
                }
            var rows = c.Query<(string Path, string Name)>("SELECT path, name FROM asset_names").ToList();
            known = rows.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            byName = rows.ToLookup(r => r.Name, r => r.Path, StringComparer.OrdinalIgnoreCase);
        }

        var onDisk = StoreRels().ToList();
        // a stopped run's copies: random names nothing points at and nothing remembers
        foreach (var rel in onDisk.Where(r => IsHidden(r) && !used.ContainsKey(r) && !known.Contains(r)).ToList())
        {
            var abs = paths.AssetAbs(rel)!;
            try
            {
                if (File.GetLastWriteTimeUtc(abs) < DateTime.UtcNow.AddMinutes(-10) && File.GetCreationTimeUtc(abs) < DateTime.UtcNow.AddMinutes(-10))
                {
                    File.Delete(abs);
                    onDisk.Remove(rel);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var todo = new List<(string Rel, string[] Spellings)>();
        foreach (var (rel, spellings) in used)
        {
            if (IsHidden(rel)) already++;
            else todo.Add((rel, spellings.ToArray()));
        }
        foreach (var rel in onDisk)
        {
            if (IsHidden(rel) || used.ContainsKey(rel)) continue;
            var abs = paths.AssetAbs(rel)!;
            try
            {
                // just written (a picture saved while this runs): its row may not be there yet
                if (File.GetLastWriteTimeUtc(abs) > DateTime.UtcNow.AddMinutes(-1)) continue;
                // an old name left behind by a stopped run, its file renamed already: only the leftover goes
                if (byName[rel].Any(h => SameFile(abs, paths.AssetAbs(h)!)))
                {
                    File.Delete(abs);
                    continue;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed++; Note(errors, rel, e.Message); continue; }
            todo.Add((rel, [])); // a file no row uses: it gets a random name too
        }

        var done = 0;
        foreach (var batch in todo.Chunk(64))
        {
            ct.ThrowIfCancellationRequested();
            var linked = new List<(string OldAbs, string NewAbs, string OldRel, string NewRel, string[] Spellings)>();
            foreach (var (rel, spellings) in batch)
            {
                var abs = paths.AssetAbs(rel)!;
                if (!File.Exists(abs)) { missing++; continue; }
                try
                {
                    var (newAbs, newRel) = NewHidden();
                    LinkOrCopy(abs, newAbs);
                    linked.Add((abs, newAbs, rel, newRel, spellings));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    Note(errors, rel, e.Message);
                }
            }
            try
            {
                db.Tx((c, t) =>
                {
                    c.Execute("CREATE TEMP TABLE IF NOT EXISTS rename_map(old TEXT PRIMARY KEY, new TEXT NOT NULL)", transaction: t);
                    c.Execute("DELETE FROM rename_map", transaction: t);
                    foreach (var l in linked)
                    {
                        foreach (var s in l.Spellings)
                            c.Execute("INSERT OR REPLACE INTO rename_map(old, new) VALUES(@s, @n)", new { s, n = l.NewRel }, t);
                        c.Execute("INSERT INTO asset_names(path, name) VALUES(@p, @n) ON CONFLICT(path) DO UPDATE SET name=excluded.name",
                            new { p = l.NewRel, n = l.OldRel }, t);
                    }
                    foreach (var (table, column) in Refs)
                        c.Execute($"UPDATE {table} SET {column} = (SELECT new FROM rename_map WHERE old = {table}.{column}) WHERE {column} IN (SELECT old FROM rename_map)",
                            transaction: t);
                    c.Execute("DELETE FROM rename_map", transaction: t);
                });
            }
            catch
            {
                foreach (var l in linked) try { File.Delete(l.NewAbs); } catch { }
                throw;
            }
            foreach (var l in linked)
            {
                renamed++;
                try { File.Delete(l.OldAbs); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Note(errors, l.OldRel, "the old name couldn't be removed: " + e.Message); }
            }
            done += batch.Length;
            progress?.Report((done, todo.Count));
        }

        // link thumbnails: <sha1>.img → <sha1>
        var thumbs = 0;
        if (Directory.Exists(paths.WebThumbCacheDir))
            foreach (var f in Directory.EnumerateFiles(paths.WebThumbCacheDir, "*.img").ToList())
            {
                try
                {
                    var to = f[..^4];
                    if (File.Exists(to)) File.Delete(f);
                    else File.Move(f, to);
                    thumbs++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

        var folders = RemoveEmptyFolders(paths.AssetsDir);
        return new HideReport(renamed, already, missing, failed, thumbs, folders, errors);
    }

    private static void Note(List<string> errors, string rel, string message)
    {
        if (errors.Count < 20) errors.Add($"{rel}: {message}");
    }

    /// <summary>Whether two files hold the same bytes.</summary>
    private static bool SameFile(string a, string b)
    {
        if (!File.Exists(a) || !File.Exists(b)) return false;
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (fa.Length != fb.Length) return false;
        var ba = new byte[1 << 16];
        var bb = new byte[1 << 16];
        int n;
        while ((n = fa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false)) > 0)
        {
            if (fb.ReadAtLeast(bb, n, throwOnEndOfStream: false) != n || !ba.AsSpan(0, n).SequenceEqual(bb.AsSpan(0, n))) return false;
        }
        return true;
    }

    /// <summary>Removes the empty folders under <paramref name="root"/> (not the root). Returns how many went.</summary>
    public static int RemoveEmptyFolders(string root)
    {
        if (!Directory.Exists(root)) return 0;
        var n = 0;
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList())
            try
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any()) continue;
                Directory.Delete(dir);
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return n;
    }

    /// <summary>A second name for a file (a hard link on NTFS, else a copy).</summary>
    private static void LinkOrCopy(string from, string to)
    {
        if (OperatingSystem.IsWindows() && CreateHardLink(to, from, IntPtr.Zero)) return;
        File.Copy(from, to, overwrite: false);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateHardLinkW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr securityAttributes);
}
