using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BasicMedia.Core.Web;

/// <summary>
/// Finds web links in pasted text: one per line, a list separated by spaces or commas, prose, HTML, or a blob with no
/// separators at all. Like the Docker app's bulk add, every http(s):// starts a new link, so "…a.com/xhttps://b.com…"
/// still splits, and so does "link:https://…"; a scheme right after '=', '/', '?', '&amp;' or '%' stays part of the link
/// around it (redirectors, archive links).
/// </summary>
public static partial class LinkParser
{
    [GeneratedRegex(@"(?<![=/?&%])(https?://)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkStart();

    private static readonly char[] Stops = [' ', '\t', '\r', '\n', ',', '"', '\'', '<', '>', '|', '`', '\u00A0', '\u2028', '\u3000'];

    /// <summary>The distinct http(s) links in <paramref name="text"/>, in the order they appear.</summary>
    public static List<string> Extract(string? text)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in LinkStart().Replace(text, "\n$1").Split('\n'))
        {
            if (!part.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !part.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
            var end = part.IndexOfAny(Stops);
            if (Clean(end < 0 ? part : part[..end]) is { } link && seen.Add(link)) list.Add(link);
        }
        return list;
    }

    private static string? Clean(string s)
    {
        // Punctuation that ends a sentence or closes a bracket around the link is not part of it.
        while (s.Length > 0)
        {
            var c = s[^1];
            if (c is '.' or ';' or ':' or '!' or '?' or '*') { s = s[..^1]; continue; }
            if (c == ')' && s.Count(ch => ch == '(') < s.Count(ch => ch == ')')) { s = s[..^1]; continue; }
            if (c == ']' && s.Count(ch => ch == '[') < s.Count(ch => ch == ']')) { s = s[..^1]; continue; }
            break;
        }
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return null;
        if (u.Host.Length == 0 || (!u.Host.Contains('.') && u.Host != "localhost")) return null;
        return s;
    }

    /// <summary>Links in a file: text of any kind (txt, csv, html, json, md…) or an Excel workbook (cells and hyperlinks).</summary>
    public static List<string> ExtractFromFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".xlsx" or ".xlsm") return Extract(XlsxText(path));
        var info = new FileInfo(path);
        if (info.Length > 64L * 1024 * 1024) throw new InvalidOperationException("The file is too large to read links from (over 64 MB).");
        return Extract(File.ReadAllText(path));
    }

    /// <summary>All cell text and hyperlink targets of a workbook, one per line.</summary>
    private static string XlsxText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var sb = new System.Text.StringBuilder();
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var isSheet = name.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
            var isRels = name.StartsWith("xl/worksheets/_rels/", StringComparison.OrdinalIgnoreCase);
            if (!isSheet && !isRels && !name.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase)) continue;
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            if (isRels)
            {
                foreach (var rel in doc.Descendants().Where(e => e.Name.LocalName == "Relationship"))
                    if ((string?)rel.Attribute("TargetMode") == "External") sb.Append((string?)rel.Attribute("Target")).Append('\n');
            }
            else
            {
                // shared strings (<t>), inline strings (<is><t>) and formula/plain values (<v>)
                foreach (var t in doc.Descendants().Where(e => e.Name.LocalName is "t" or "v")) sb.Append(t.Value).Append('\n');
            }
        }
        return sb.ToString();
    }
}
