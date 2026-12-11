using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>What moving comics into the library would take (see <see cref="ChapterFiles.Plan"/>).</summary>
public sealed record MovePlan(int Comics, int Chapters, int Files, long Bytes, int Missing, int Stored);

/// <summary>How far a move has got.</summary>
public sealed record MoveProgress(int Done, int Total, long Bytes, long TotalBytes);

/// <summary>What <see cref="ChapterFiles.MoveIn"/> did. <see cref="Removed"/> originals are gone; <see cref="Kept"/> couldn't be removed.</summary>
public sealed record MoveReport(int Moved, int Missing, int Failed, long Bytes, int Removed, int Kept, bool Stopped, IReadOnlyList<string> Errors);

/// <summary>What <see cref="ChapterFiles.Export"/> did, and the folder it made.</summary>
public sealed record ComicExportReport(int Exported, int Missing, int Failed, string Folder, IReadOnlyList<string> Errors);

/// <summary>
/// The files of comics' chapters. A chapter is read where it is (a .cbz/.zip or a folder of pictures, an absolute
/// path) or kept in the library: one sealed archive in Data\assets (a store path, see <see cref="AssetStore"/>).
/// <see cref="MoveIn"/> brings chapters into the library: each one is sealed, read back and checked against the
/// original, and only once the database points at the copy is the original handed back to be removed.
/// </summary>
public sealed class ChapterFiles(Db db, AppPaths paths, AssetVault vault, AssetStore store)
{
    /// <summary>Whether a chapter's path is in the library (a store path) rather than in the user's folders.</summary>
    public static bool IsStored(string path) => !string.IsNullOrEmpty(path) && !Path.IsPathRooted(path);

    /// <summary>The chapter's file or folder on disk.</summary>
    public string Abs(string path) => IsStored(path) ? paths.AssetAbs(path)! : path;

    public bool Exists(string path)
    {
        var abs = Abs(path);
        return File.Exists(abs) || Directory.Exists(abs);
    }

    /// <summary>Opens a chapter wherever it is. Throws like <see cref="ComicBook.Open"/>.</summary>
    public ComicBook Open(string path) => ComicBook.Open(Abs(path), vault);

    /// <summary>The folder a stored chapter's readable name would sit in.</summary>
    private static string FolderOf(long comicId) => $"comics/{comicId.ToString(CultureInfo.InvariantCulture)}";

    // ---- moving chapters into the library -------------------------------------------------------------

    private sealed class Row
    {
        public long Id { get; set; }
        public long CatalogId { get; set; }
        public double? Number { get; set; }
        public string Title { get; set; } = "";
        public string Path { get; set; } = "";
        public string ComicName { get; set; } = "";
        public string? ComicFolder { get; set; }
    }

    private List<Row> Rows()
    {
        using var c = db.Open();
        return c.Query<Row>("""
            SELECT ch.id, ch.catalog_id, ch.number, ch.title, ch.path, k.name AS comic_name, k.comic_folder
            FROM chapters ch JOIN catalogs k ON k.id = ch.catalog_id
            ORDER BY k.id, ch.number IS NULL, ch.number, ch.title, ch.id
            """).ToList();
    }

    private static long SizeOf(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (Directory.Exists(path))
                return Directory.EnumerateFiles(path).Where(ComicBook.IsPageName).Sum(f => new FileInfo(f).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return -1;
    }

    /// <summary>Every profile's chapters still in the user's folders: how many, how big, how many are missing, and how many are in the library already.</summary>
    public MovePlan Plan(CancellationToken ct = default)
    {
        var rows = Rows();
        var outside = rows.Where(r => !IsStored(r.Path)).ToList();
        long bytes = 0;
        int missing = 0, files = 0;
        foreach (var g in outside.GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var size = SizeOf(g.Key);
            if (size < 0) missing += g.Count();
            else { files++; bytes += size; }
        }
        return new MovePlan(outside.Select(r => r.CatalogId).Distinct().Count(), outside.Count, files, bytes, missing, rows.Count - outside.Count);
    }

    /// <summary>The originals of moved chapters that couldn't be removed yet (in use, or the move was stopped between the two).</summary>
    public const string LeftoversKey = "store.leftovers";

    /// <summary>
    /// Brings every chapter still in the user's folders into the library, comic by comic, and turns
    /// <see cref="AssetStore.ComicsInStore"/> on (chapters from web pages are saved there from now on). Once a chapter's
    /// copy is checked and the database points at it, <paramref name="remove"/> gets its originals (its file, or a
    /// folder chapter's pictures and ComicInfo.xml) and returns those that are gone. Originals that stay are remembered
    /// (<see cref="Leftovers"/>) and tried again first on the next move. Folders left empty go too, and a comic with
    /// every chapter in the library forgets its folder. Stopping keeps what is done.
    /// </summary>
    public MoveReport MoveIn(Func<IReadOnlyList<string>, IReadOnlyCollection<string>> remove, IProgress<MoveProgress>? progress = null,
        CancellationToken ct = default)
    {
        store.SetComicsInStore(true);
        vault.CleanTemp();
        int moved = 0, missing = 0, failed = 0, removed = 0, kept = 0, done = 0;
        long bytes = 0;
        var stopped = false;
        var errors = new List<string>();

        // what a stopped move left behind
        var left = Leftovers();
        if (left.Count > 0)
        {
            var (r, k) = RemoveOriginals(left, remove);
            removed += r;
            kept += k;
            foreach (var dir in left.Select(Path.GetDirectoryName).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                RemoveIfEmpty(dir!);
        }

        var outside = Rows().Where(r => !IsStored(r.Path)).ToList();
        var sources = outside.GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var sizes = sources.ToDictionary(g => g.Key, g => SizeOf(g.Key), StringComparer.OrdinalIgnoreCase);
        var totalBytes = sizes.Values.Where(v => v > 0).Sum();

        foreach (var comic in sources.GroupBy(g => g.First().CatalogId))
        {
            var folders = new List<string>();
            foreach (var source in comic)
            {
                if (ct.IsCancellationRequested) { stopped = true; break; }
                var first = source.First();
                var ids = source.Select(r => r.Id).ToList();
                if (sizes[source.Key] < 0) missing += ids.Count;
                else
                    try
                    {
                        var (rel, from) = SealIn(source.Key, first.CatalogId, first.ComicName, first.Number, first.Title, ct);
                        // the copy and the originals to remove, in one step: a crash between this and the removal leaves a note
                        db.Tx((c, t) =>
                        {
                            c.Execute("UPDATE chapters SET path=@rel WHERE id IN @ids", new { rel, ids }, t);
                            SaveLeftovers(c, t, ReadLeftovers(c, t).Concat(from));
                        });
                        moved += ids.Count;
                        bytes += sizes[source.Key];
                        var (r, k) = RemoveOriginals(from, remove);
                        removed += r;
                        kept += k;
                        // the chapter's folder, or the folder its file was in: removed below if nothing else is left there
                        var folder = Directory.Exists(source.Key) ? source.Key : Path.GetDirectoryName(source.Key);
                        if (!string.IsNullOrEmpty(folder) && !string.Equals(Path.GetPathRoot(folder), folder, StringComparison.OrdinalIgnoreCase))
                            folders.Add(folder);
                    }
                    catch (OperationCanceledException) { stopped = true; break; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
                    {
                        failed += ids.Count;
                        if (errors.Count < 20) errors.Add($"comic {first.CatalogId}, chapter {first.Id}: {e.Message}");
                    }
                progress?.Report(new MoveProgress(++done, sources.Count, bytes, totalBytes));
            }

            foreach (var dir in folders.Distinct(StringComparer.OrdinalIgnoreCase)) RemoveIfEmpty(dir);
            var comicId = comic.Key;
            using (var c = db.Open())
            {
                var outsideLeft = c.Query<string>("SELECT path FROM chapters WHERE catalog_id=@comicId", new { comicId }).Count(p => !IsStored(p));
                var folder = c.ExecuteScalar<string?>("SELECT comic_folder FROM catalogs WHERE id=@comicId", new { comicId });
                if (outsideLeft == 0)
                {
                    c.Execute("UPDATE catalogs SET comic_folder=NULL WHERE id=@comicId", new { comicId });
                    if (!string.IsNullOrEmpty(folder)) RemoveIfEmpty(folder);
                }
            }
            if (stopped) break;
        }
        return new MoveReport(moved, missing, failed, bytes, removed, kept, stopped, errors);
    }

    /// <summary>Originals of moved chapters still on disk (see <see cref="MoveIn"/>); ones gone meanwhile are dropped.</summary>
    public List<string> Leftovers()
    {
        using var c = db.Open();
        var list = ReadLeftovers(c, null);
        var present = list.Where(File.Exists).ToList();
        if (present.Count != list.Count) SaveLeftovers(c, null, present);
        return present;
    }

    private static List<string> ReadLeftovers(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction? t) =>
        Json.Read<List<string>>(c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key=@LeftoversKey", new { LeftoversKey }, t)) ?? [];

    private static void SaveLeftovers(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction? t, IEnumerable<string> files)
    {
        var list = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) c.Execute("DELETE FROM settings WHERE key=@LeftoversKey", new { LeftoversKey }, t);
        else
            c.Execute("INSERT INTO settings(key, value) VALUES(@LeftoversKey, @value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                new { LeftoversKey, value = Json.Write(list) }, t);
    }

    /// <summary>Hands the originals to <paramref name="remove"/>; what is gone is forgotten, what stays is remembered.</summary>
    private (int Removed, int Kept) RemoveOriginals(IReadOnlyCollection<string> files, Func<IReadOnlyList<string>, IReadOnlyCollection<string>> remove)
    {
        var present = files.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var gone = present.Count == 0 ? [] : remove(present);
        var stay = present.Where(File.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        db.Tx((c, t) => SaveLeftovers(c, t, ReadLeftovers(c, t).Where(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase) || stay.Contains(f))));
        return (present.Count - stay.Count, stay.Count);
    }

    /// <summary>
    /// Seals one chapter into the library: a .cbz/.zip as it is, or a folder's pictures packed as one .cbz. The copy is
    /// read back and checked (the archive's bytes, or every page) before it counts. Returns its store path and the files
    /// it came from, to remove once the database points at the copy.
    /// </summary>
    public (string Rel, List<string> Originals) SealIn(string source, long comicId, string comicName, double? number, string title, CancellationToken ct = default)
    {
        var (abs, rel) = store.NewFile(FolderOf(comicId), CbzWriter.FileName(comicName, number, title));
        try
        {
            var originals = Directory.Exists(source) ? PackFolder(source, abs, comicName, number, title, ct) : SealFile(source, abs, ct);
            return (rel, originals);
        }
        catch
        {
            try { File.Delete(abs); } catch { }
            store.Forget(rel);
            throw;
        }
    }

    private List<string> SealFile(string source, string target, CancellationToken ct)
    {
        byte[] want;
        using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var w = vault.CreateSealed(target))
        {
            var buffer = new byte[1 << 16];
            int n;
            while ((n = src.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
                w.Stream.Write(buffer, 0, n);
            }
            w.Complete();
            want = hash.GetHashAndReset();
        }
        byte[] got;
        using (var back = vault.OpenRead(target)) got = SHA256.HashData(back);
        if (!got.AsSpan().SequenceEqual(want))
            throw new VaultException("The encrypted copy didn't read back the same; the chapter was left where it was.");
        return [source];
    }

    private List<string> PackFolder(string folder, string target, string comicName, double? number, string title, CancellationToken ct)
    {
        using var book = ComicBook.Open(folder);
        if (book.Count == 0) throw new InvalidDataException("The chapter's folder has no pictures.");
        var info = book.Info() ?? new ComicInfo(comicName, ChapterNames.Format(number), title);
        var hashes = new List<byte[]>(book.Count);
        using (var zip = new MemoryStream())
        {
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            {
                var width = Math.Max(3, book.Count.ToString(CultureInfo.InvariantCulture).Length);
                for (var i = 0; i < book.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var data = book.Read(i);
                    hashes.Add(SHA256.HashData(data));
                    var e = archive.CreateEntry((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0') + book.ExtensionOf(i, data), CompressionLevel.NoCompression);
                    using var s = e.Open();
                    s.Write(data);
                }
                var meta = archive.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
                using (var w = new StreamWriter(meta.Open(), new UTF8Encoding(false))) w.Write(info.ToXml(book.Count));
            }
            zip.Position = 0;
            vault.SealStream(zip, target, ct);
        }
        using (var back = ComicBook.Open(target, vault))
        {
            if (back.Count != hashes.Count) throw new VaultException("The encrypted copy is missing pages; the chapter was left where it was.");
            for (var i = 0; i < back.Count; i++)
                if (!SHA256.HashData(back.Read(i)).AsSpan().SequenceEqual(hashes[i]))
                    throw new VaultException("The encrypted copy didn't read back the same; the chapter was left where it was.");
        }
        var originals = book.Pages.ToList();
        var meta2 = Directory.EnumerateFiles(folder).FirstOrDefault(p => Path.GetFileName(p).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
        if (meta2 is not null) originals.Add(meta2);
        return originals;
    }

    private static readonly HashSet<string> Junk = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini", ".DS_Store" };

    /// <summary>
    /// Removes a folder that has nothing left but what Windows leaves in folders of pictures (Thumbs.db, which holds
    /// small copies of them, and desktop.ini). Returns whether it went.
    /// </summary>
    public static bool RemoveIfEmpty(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            var entries = Directory.EnumerateFileSystemEntries(dir).ToList();
            if (entries.Any(e => Directory.Exists(e) || !Junk.Contains(Path.GetFileName(e)))) return false;
            foreach (var f in entries)
            {
                File.SetAttributes(f, FileAttributes.Normal);
                File.Delete(f);
            }
            Directory.Delete(dir);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---- chapters got from web pages, and brought in from folders --------------------------------------

    /// <summary>Saves a chapter got from a web page straight into the library, sealed, and checks it reads back whole. Returns its store path.</summary>
    public string SavePulled(long comicId, string comicName, double? number, string title, IReadOnlyList<(byte[] Data, string Ext)> pages, ComicInfo info)
    {
        var (abs, rel) = store.NewFile(FolderOf(comicId), CbzWriter.FileName(comicName, number, title));
        try
        {
            using (var zip = new MemoryStream())
            {
                CbzWriter.Write(zip, pages, info);
                zip.Position = 0;
                vault.SealStream(zip, abs);
            }
            using (var back = ComicBook.Open(abs, vault))
                if (back.Count != pages.Count) throw new VaultException("The saved chapter didn't read back whole.");
            return rel;
        }
        catch
        {
            try { File.Delete(abs); } catch { }
            store.Forget(rel);
            throw;
        }
    }

    /// <summary>
    /// Adds a chapter saved into the library (<see cref="SavePulled"/>). One the comic has already (from the same web
    /// page, else with the same number and title) is pointed at the new file instead, its place kept, and its old file
    /// in the library goes. Returns whether the chapter is new.
    /// </summary>
    public bool AddPulled(long comicId, ChapterFound found, string? url)
    {
        string? old = null;
        var added = db.Tx((c, t) =>
        {
            var row = c.QueryFirstOrDefault<(long Id, string Path)?>("""
                SELECT id, path FROM chapters
                WHERE catalog_id=@comicId AND ((@url IS NOT NULL AND url=@url) OR (number IS @Number AND title=@Title))
                ORDER BY (@url IS NOT NULL AND url=@url) DESC, id LIMIT 1
                """, new { comicId, url, found.Number, found.Title }, t);
            var now = Db.Now();
            if (row is { } r)
            {
                c.Execute("UPDATE chapters SET path=@Path, pages=@Pages, sizes=NULL, url=COALESCE(@url, url) WHERE id=@id",
                    new { found.Path, found.Pages, url, id = r.Id }, t);
                old = r.Path;
                return false;
            }
            c.Execute("""
                INSERT INTO chapters(catalog_id, number, title, path, url, pages, added_at) VALUES(@comicId, @Number, @Title, @Path, @url, @Pages, @now)
                """, new { comicId, found.Number, found.Title, found.Path, url, found.Pages, now }, t);
            c.Execute("UPDATE catalogs SET updated_at=@now WHERE id=@comicId", new { now, comicId }, t);
            return true;
        });
        if (old is not null && IsStored(old) && !string.Equals(old, found.Path, StringComparison.Ordinal)) store.DeleteIfUnused(old);
        return added;
    }

    // ---- export ------------------------------------------------------------------------------------------

    /// <summary>
    /// Plain copies of a comic's chapters (all of them, or <paramref name="chapterIds"/>) in a folder named after it
    /// under <paramref name="root"/>: each a .cbz named "Series - Ch 0012.cbz", or with <paramref name="asFolders"/> a
    /// folder of that name with its pages 001.jpg, 002.jpg…. Names already there get a number; nothing is overwritten.
    /// </summary>
    public ComicExportReport Export(long comicId, IReadOnlyCollection<long>? chapterIds, string root, bool asFolders,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        string name;
        List<Chapter> chapters;
        using (var c = db.Open())
        {
            name = c.ExecuteScalar<string?>("SELECT name FROM catalogs WHERE id=@comicId", new { comicId }) ?? $"Comic {comicId}";
            chapters = c.Query<Chapter>("SELECT * FROM chapters WHERE catalog_id=@comicId ORDER BY number IS NULL, number, title, id", new { comicId }).ToList();
        }
        if (chapterIds is not null)
        {
            var wanted = chapterIds.ToHashSet();
            chapters = chapters.Where(ch => wanted.Contains(ch.Id)).ToList();
        }
        var dir = Path.Combine(root, CbzWriter.SafeName(name, 120));
        Directory.CreateDirectory(dir);
        int exported = 0, missing = 0, failed = 0, done = 0;
        var errors = new List<string>();
        foreach (var ch in chapters)
        {
            ct.ThrowIfCancellationRequested();
            var fileName = CbzWriter.FileName(name, ch.Number, ch.Title);
            if (!Exists(ch.Path)) missing++;
            else
                try
                {
                    if (asFolders) ExportFolder(ch.Path, Path.Combine(dir, FreeFolderName(dir, Path.GetFileNameWithoutExtension(fileName))), ct);
                    else ExportArchive(ch, name, Path.Combine(dir, AppPaths.UniqueFileName(dir, fileName)), ct);
                    exported++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
                {
                    failed++;
                    if (errors.Count < 20) errors.Add($"comic {comicId}, chapter {ch.Id}: {e.Message}");
                }
            progress?.Report((++done, chapters.Count));
        }
        return new ComicExportReport(exported, missing, failed, dir, errors);
    }

    private void ExportArchive(Chapter ch, string comicName, string target, CancellationToken ct)
    {
        var abs = Abs(ch.Path);
        if (!Directory.Exists(abs))
        {
            vault.Export(abs, target); // the archive's own bytes, opened when sealed
            return;
        }
        using var book = ComicBook.Open(abs);
        var pages = new List<(byte[] Data, string Ext)>(book.Count);
        for (var i = 0; i < book.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var data = book.Read(i);
            pages.Add((data, book.ExtensionOf(i, data)));
        }
        CbzWriter.Write(target, pages, book.Info() ?? new ComicInfo(comicName, ChapterNames.Format(ch.Number), ch.Title));
    }

    private void ExportFolder(string path, string dir, CancellationToken ct)
    {
        using var book = Open(path);
        Directory.CreateDirectory(dir);
        var width = Math.Max(3, book.Count.ToString(CultureInfo.InvariantCulture).Length);
        for (var i = 0; i < book.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var data = book.Read(i);
            File.WriteAllBytes(Path.Combine(dir, (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0') + book.ExtensionOf(i, data)), data);
        }
    }

    private static string FreeFolderName(string parent, string name)
    {
        var candidate = name;
        for (var i = 2; Directory.Exists(Path.Combine(parent, candidate)) || File.Exists(Path.Combine(parent, candidate)); i++) candidate = $"{name} ({i})";
        return candidate;
    }

    // ---- clean-up ----------------------------------------------------------------------------------------

    /// <summary>Deletes the stored files of these chapter paths that no chapter (or anything else) uses any more. Returns how many went.</summary>
    public int DeleteUnused(IEnumerable<string> chapterPaths) => chapterPaths.Where(IsStored).Distinct(StringComparer.Ordinal).Count(store.DeleteIfUnused);
}
