using System.Text.RegularExpressions;
using BasicMedia.Core.Web;

namespace BasicMedia.Core.Comics;

/// <summary>A chapter found on disk: a folder of pictures or a .cbz/.zip.</summary>
public sealed record ChapterFound(string Path, double? Number, string Title, string? Series, int Pages);

/// <summary>Finds chapters in folders: .cbz/.zip files, sub-folders of pictures, or a folder that is itself one chapter.</summary>
public static class ComicScan
{
    private static readonly EnumerationOptions Plain = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };

    /// <summary>One folder or archive as a chapter (null when it has no pictures or can't be read).</summary>
    public static ChapterFound? One(string path, string? series = null)
    {
        try
        {
            using var book = ComicBook.Open(path);
            if (book.Count == 0) return null;
            var info = book.Info();
            var name = ComicBook.IsArchivePath(path) ? System.IO.Path.GetFileNameWithoutExtension(path) : System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
            var seriesName = info?.Series ?? series;
            var stripped = seriesName is { Length: > 0 } && name.StartsWith(seriesName, StringComparison.OrdinalIgnoreCase) ? name[seriesName.Length..] : name;
            double? number = info?.Number is { } n && double.TryParse(n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? v : ChapterNames.NumberOf(stripped);
            var title = info?.Title is { Length: > 0 } t ? t : ChapterNames.TitleOf(stripped);
            return new ChapterFound(System.IO.Path.GetFullPath(path), number, title, info?.Series, book.Count);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The chapters in <paramref name="folder"/>: its archives and its sub-folders of pictures (looking up to three levels
    /// down), in chapter order; the folder itself when it holds pictures and nothing else does.
    /// </summary>
    public static List<ChapterFound> Chapters(string folder, CancellationToken ct = default)
    {
        var series = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
        var found = new List<ChapterFound>();
        Walk(folder, 0);
        if (found.Count == 0 && One(folder, series) is { } self) found.Add(self);
        return Sort(found);

        void Walk(string dir, int depth)
        {
            ct.ThrowIfCancellationRequested();
            IEnumerable<string> files, dirs;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", Plain).ToList();
                dirs = Directory.EnumerateDirectories(dir, "*", Plain).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var f in files.Where(ComicBook.IsArchivePath))
                if (One(f, series) is { } c) found.Add(c);
            if (depth >= 3) return;
            foreach (var d in dirs)
            {
                ct.ThrowIfCancellationRequested();
                bool hasPages;
                try { hasPages = Directory.EnumerateFiles(d, "*", Plain).Any(ComicBook.IsPageName); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (hasPages && One(d, series) is { } c) found.Add(c);
                else Walk(d, depth + 1);
            }
        }
    }

    /// <summary>Chapter order: by number, the ones without at the end by name.</summary>
    public static List<ChapterFound> Sort(IEnumerable<ChapterFound> chapters) =>
        chapters.OrderBy(c => c.Number is null).ThenBy(c => c.Number).ThenBy(c => c.Path, NaturalOrder.Instance).ToList();

    /// <summary>
    /// Series in a shelf folder: each sub-folder that holds chapters of its own (several .cbz files or chapter folders).
    /// Empty when the folder is itself one series.
    /// </summary>
    public static List<(string Folder, List<ChapterFound> Chapters)> Shelf(string root, CancellationToken ct = default)
    {
        var shelf = new List<(string, List<ChapterFound>)>();
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(root, "*", Plain).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return shelf; }
        foreach (var d in dirs.Order(NaturalOrder.Instance))
        {
            ct.ThrowIfCancellationRequested();
            bool pagesHere;
            try { pagesHere = Directory.EnumerateFiles(d, "*", Plain).Any(ComicBook.IsPageName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (pagesHere) return []; // a chapter folder: the root is one series
            var chapters = Chapters(d, ct);
            if (chapters.Count > 0) shelf.Add((d, chapters));
        }
        return shelf;
    }
}

/// <summary>A link on a web page, as the page's script collected it.</summary>
public sealed record PageLink(string Href, string Text);

/// <summary>A chapter link found on a series page.</summary>
public sealed record WebChapter(string Url, double? Number, string Title, string Text);

/// <summary>
/// Finds the chapter links of a series page, on any site: links on the same site whose address or text names a chapter
/// ("/chapter-12", "Chapter 12", "Ep. 3"). Navigation buttons (First, Latest, Next…) are left out, and each address
/// and number is kept once.
/// </summary>
public static partial class ChapterLinks
{
    [GeneratedRegex(@"^\s*(?:first|latest|last|newest|oldest|next|prev|previous|start reading|continue reading|read (?:first|last|latest|now))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Navigation();

    public static List<WebChapter> Find(string pageUrl, IEnumerable<PageLink> links)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page)) return [];
        var site = AdBlockList.SiteOf(page.Host);
        var self = Key(page);
        var byUrl = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byNumber = new HashSet<double>();
        var found = new List<WebChapter>();
        foreach (var l in links)
        {
            if (!Uri.TryCreate(page, l.Href, out var u) || u.Scheme is not ("http" or "https")) continue;
            var key = Key(u);
            if (key == self || AdBlockList.SiteOf(u.Host) != site) continue; // the page itself, or another site (an ad, a share button)
            var text = string.Join(" ", (l.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > 300) text = text[..300];
            if (Navigation().IsMatch(text)) continue;
            var number = ChapterNames.NumberOfUrl(u.AbsoluteUri) ?? ChapterNames.MarkedNumber(text);
            if (number is null) continue; // not a chapter link
            if (!byUrl.Add(key) || !byNumber.Add(number.Value)) continue;
            var clean = u.GetLeftPart(UriPartial.Query);
            found.Add(new WebChapter(clean, number, ChapterNames.TitleOf(text), text));
        }
        return found.OrderBy(c => c.Number).ToList();
    }

    /// <summary>The address without its #fragment and trailing slash, for comparing links.</summary>
    public static string Key(Uri u) => u.GetLeftPart(UriPartial.Query).TrimEnd('/');
}
