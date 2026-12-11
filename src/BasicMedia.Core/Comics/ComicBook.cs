using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace BasicMedia.Core.Comics;

/// <summary>
/// One chapter's pictures in reading order: a folder of pictures, or a .cbz / .zip file (pictures in name order,
/// <c>ComicInfo.xml</c> alongside). Reading from an archive is serialized; open one book per reader.
/// </summary>
public sealed class ComicBook : IDisposable
{
    public static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase) { ".cbz", ".zip" };
    public static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".webp", ".gif", ".bmp", ".avif" };

    public static bool IsArchivePath(string path) => ArchiveExtensions.Contains(Path.GetExtension(path));

    /// <summary>A picture's name (not a hidden file or a macOS resource copy).</summary>
    public static bool IsPageName(string name)
    {
        var file = Path.GetFileName(name.Replace('\\', '/').TrimEnd('/').Split('/')[^1]);
        return file.Length > 0 && !file.StartsWith('.') && !name.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase)
               && PageExtensions.Contains(Path.GetExtension(file));
    }

    private readonly ZipArchive? _zip;
    private readonly List<string> _pages;
    private readonly object _gate = new();

    private ComicBook(string path, ZipArchive? zip, List<string> pages)
    {
        BookPath = path;
        _zip = zip;
        _pages = pages;
    }

    /// <summary>The folder or archive.</summary>
    public string BookPath { get; }
    public int Count => _pages.Count;
    /// <summary>The pages: file paths (a folder) or entry names (an archive).</summary>
    public IReadOnlyList<string> Pages => _pages;
    public string NameOf(int index) => Path.GetFileName(_pages[index].Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Opens a folder, a .cbz/.zip, or a chapter kept in the library (a sealed archive, read through
    /// <paramref name="vault"/>; its name may have no ending). Throws when it is missing or not an archive.
    /// </summary>
    public static ComicBook Open(string path, Data.AssetVault? vault = null)
    {
        if (IsArchivePath(path) || (!Path.HasExtension(path) && File.Exists(path)))
        {
            var fs = vault is not null
                ? vault.OpenRead(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            try
            {
                var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                var pages = zip.Entries.Where(e => e.Length > 0 && IsPageName(e.FullName)).Select(e => e.FullName)
                    .Order(NaturalOrder.Instance).ToList();
                return new ComicBook(path, zip, pages);
            }
            catch
            {
                fs.Dispose();
                throw;
            }
        }
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"Not found: {path}");
        var files = Directory.EnumerateFiles(path).Where(IsPageName).Order(NaturalOrder.Instance).ToList();
        return new ComicBook(path, null, files);
    }

    /// <summary>A page's ending: the one its name has, else the one its first bytes say (".jpg" when they say nothing).</summary>
    public string ExtensionOf(int index, ReadOnlySpan<byte> data)
    {
        var ext = Path.GetExtension(NameOf(index)).ToLowerInvariant();
        return PageExtensions.Contains(ext) ? ext : ImageSize.Extension(data) ?? ".jpg";
    }

    /// <summary>Page <paramref name="index"/>'s bytes.</summary>
    public byte[] Read(int index)
    {
        var name = _pages[index];
        if (_zip is null) return File.ReadAllBytes(name);
        lock (_gate)
        {
            var e = _zip.GetEntry(name) ?? throw new FileNotFoundException(name);
            using var s = e.Open();
            using var ms = new MemoryStream((int)Math.Min(e.Length, int.MaxValue));
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    /// <summary>Page <paramref name="index"/>'s width and height from its first bytes, or null for a format that doesn't say.</summary>
    public (int W, int H)? SizeOf(int index)
    {
        var name = _pages[index];
        if (_zip is null)
        {
            using var fs = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 14);
            return ImageSize.Of(fs);
        }
        lock (_gate)
        {
            var e = _zip.GetEntry(name);
            if (e is null) return null;
            using var s = e.Open();
            return ImageSize.Of(s);
        }
    }

    /// <summary>The ComicInfo.xml of the archive or folder (series, number, title…), or null.</summary>
    public ComicInfo? Info()
    {
        try
        {
            if (_zip is null)
            {
                var f = Directory.EnumerateFiles(BookPath).FirstOrDefault(p => Path.GetFileName(p).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
                if (f is null) return null;
                using var fs = File.OpenRead(f);
                return ComicInfo.Parse(fs);
            }
            lock (_gate)
            {
                var e = _zip.Entries.FirstOrDefault(x => Path.GetFileName(x.FullName).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
                if (e is null) return null;
                using var s = e.Open();
                return ComicInfo.Parse(s);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Every page's size; (0, 0) for one that can't be read or doesn't say.</summary>
    public List<(int W, int H)> Sizes(CancellationToken ct = default)
    {
        var sizes = new List<(int, int)>(Count);
        for (var i = 0; i < Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try { sizes.Add(SizeOf(i) ?? (0, 0)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { sizes.Add((0, 0)); }
        }
        return sizes;
    }

    /// <summary>Closes the archive; a read still under way finishes first, later ones throw <see cref="ObjectDisposedException"/>.</summary>
    public void Dispose()
    {
        lock (_gate) _zip?.Dispose();
    }
}

/// <summary>What a ComicInfo.xml says about a chapter (the parts the app uses).</summary>
public sealed record ComicInfo(string? Series, string? Number, string? Title, string? Summary = null, string? Writer = null,
    string? Penciller = null, string? Genre = null, string? Web = null, int? Year = null)
{
    public static ComicInfo? Parse(Stream xml)
    {
        var root = XDocument.Load(xml).Root;
        if (root is null || !root.Name.LocalName.Equals("ComicInfo", StringComparison.OrdinalIgnoreCase)) return null;
        string? V(string name) => root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() is { Length: > 0 } v ? v : null;
        return new ComicInfo(V("Series"), V("Number"), V("Title"), V("Summary"), V("Writer"), V("Penciller"), V("Genre"), V("Web"),
            int.TryParse(V("Year"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null);
    }

    public string ToXml(int pageCount)
    {
        var x = new XElement("ComicInfo",
            new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
            new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema"));
        void Add(string name, string? value) { if (!string.IsNullOrWhiteSpace(value)) x.Add(new XElement(name, value)); }
        Add("Title", Title);
        Add("Series", Series);
        Add("Number", Number);
        Add("Summary", Summary);
        Add("Writer", Writer);
        Add("Penciller", Penciller);
        Add("Genre", Genre);
        Add("Web", Web);
        if (Year is > 0) Add("Year", Year.Value.ToString(CultureInfo.InvariantCulture));
        x.Add(new XElement("PageCount", pageCount));
        return new XDeclaration("1.0", "utf-8", null) + Environment.NewLine + x;
    }
}

/// <summary>Writes a chapter as a .cbz: the pictures stored as 001.jpg, 002.png… and a ComicInfo.xml.</summary>
public static class CbzWriter
{
    /// <summary>Writes under a .part name and moves it into place once complete, so a stopped download leaves no broken .cbz.</summary>
    public static void Write(string path, IReadOnlyList<(byte[] Data, string Ext)> pages, ComicInfo info)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".part";
        try
        {
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                Write(fs, pages, info);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    /// <summary>Writes the .cbz into <paramref name="output"/> (left open).</summary>
    public static void Write(Stream output, IReadOnlyList<(byte[] Data, string Ext)> pages, ComicInfo info)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var width = Math.Max(3, pages.Count.ToString(CultureInfo.InvariantCulture).Length);
        for (var i = 0; i < pages.Count; i++)
        {
            var e = zip.CreateEntry((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0') + pages[i].Ext, CompressionLevel.NoCompression);
            using var s = e.Open();
            s.Write(pages[i].Data);
        }
        var meta = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
        using (var w = new StreamWriter(meta.Open(), new UTF8Encoding(false))) w.Write(info.ToXml(pages.Count));
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// <summary>A name Windows takes for a file or folder: no reserved characters or names, no trailing dot or space.</summary>
    public static string SafeName(string? name, int max = 100)
    {
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in (name ?? "").Trim())
            sb.Append(bad.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        var s = string.Join(" ", sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > max) s = s[..max];
        s = s.TrimEnd('.', ' ');
        if (s.Length == 0) s = "Untitled";
        if (Reserved.Contains(s.Split('.')[0])) s = "_" + s;
        return s;
    }

    /// <summary>"Series - Ch 0012.cbz", "Series - Ch 0012.5.cbz"; a chapter without a number goes by its title.</summary>
    public static string FileName(string series, double? number, string title)
    {
        var tail = number is { } n
            ? "Ch " + ((long)Math.Floor(n)).ToString(CultureInfo.InvariantCulture).PadLeft(4, '0')
              + (n % 1 == 0 ? "" : (n % 1).ToString("0.###", CultureInfo.InvariantCulture)[1..])
            : SafeName(title.Length > 0 ? title : "Chapter", 60);
        return $"{SafeName(series, 120)} - {tail}.cbz";
    }
}
