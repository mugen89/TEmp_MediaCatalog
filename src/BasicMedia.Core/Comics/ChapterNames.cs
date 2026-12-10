using System.Globalization;
using System.Text.RegularExpressions;

namespace BasicMedia.Core.Comics;

/// <summary>
/// Chapter numbers and titles from link texts, URLs, file and folder names: "Chapter 12", "Ch.12.5", "Ep 3",
/// "/chapter-12", "Series - Ch 0012.cbz", "012 The beginning". Dates are taken out first ("Chapter 12  Aug 3 2025"
/// would otherwise read as 2025), then a number after a chapter word wins, then a leading number, then the last one.
/// </summary>
public static partial class ChapterNames
{
    [GeneratedRegex(@"\b(?:jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?(?:\s+\d{1,2}(?:st|nd|rd|th)?)?,?(?:\s+\d{4})?", RegexOptions.IgnoreCase)]
    private static partial Regex MonthDate();
    [GeneratedRegex(@"\b\d{1,4}[/.-]\d{1,2}[/.-]\d{1,4}\b")]
    private static partial Regex NumericDate();
    [GeneratedRegex(@"\b\d+\s*(?:sec|second|min|minute|hour|hr|day|week|month|year)s?\s+ago\b", RegexOptions.IgnoreCase)]
    private static partial Regex Ago();
    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex Year();
    [GeneratedRegex(@"(?<![a-z])(?:chapter|chap|ch|episode|ep|#)\.?\s*[-_:]?\s*(\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex Marked();
    [GeneratedRegex(@"(?<![a-z])(?:vol(?:ume)?|v|season|s|part|pt)\.?\s*\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex Volume();
    [GeneratedRegex(@"(?<![\d.])\d+(?:\.\d+)?(?![\d.])")]
    private static partial Regex AnyNumber();
    [GeneratedRegex(@"(?<![a-z])(?:chapter|chap|ch|episode|ep)[-_ ]?(\d+)(?:[-_.](\d{1,2}))?(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex UrlMarked();
    [GeneratedRegex(@"(?:^|[?&])(?:chapter|chap|ch|episode|ep|episode_no|chapter_no|no)=(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlQuery();
    [GeneratedRegex(@"^\s*(?:chapter|chap|ch|episode|ep|#)\.?\s*[-_:]?\s*\d+(?:[.,]\d+)?\s*[-–—:|.]*\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingMarked();
    [GeneratedRegex(@"^\s*\d+(?:\.\d+)?\s*[-–—:|.]+\s*|^\s*\d+(?:\.\d+)?\s*$")]
    private static partial Regex LeadingNumber();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>The text without dates and "3 days ago".</summary>
    private static string Clean(string text)
    {
        var t = Spaces().Replace(text, " ");
        t = Ago().Replace(t, " ");
        t = MonthDate().Replace(t, " ");
        t = NumericDate().Replace(t, " ");
        return t;
    }

    private static double? Parse(string s) =>
        double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 1_000_000 ? v : null;

    /// <summary>A number after a chapter word ("Chapter 12", "Ep. 3", "#7"), or null.</summary>
    public static double? MarkedNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Marked().Match(Clean(text));
        return m.Success ? Parse(m.Groups[1].Value) : null;
    }

    /// <summary>The chapter number of a link text, file or folder name, or null.</summary>
    public static double? NumberOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Clean(text);
        var m = Marked().Match(t);
        if (m.Success) return Parse(m.Groups[1].Value);
        t = Year().Replace(Volume().Replace(t, " "), " ");
        var all = AnyNumber().Matches(t);
        if (all.Count == 0) return null;
        // "012 The beginning": the leading number; "Series name 12": the last one
        return t.TrimStart().StartsWith(all[0].Value, StringComparison.Ordinal) ? Parse(all[0].Value) : Parse(all[^1].Value);
    }

    /// <summary>The chapter number in a link: "/chapter-12", "/ch_12-5" (12.5), "?episode_no=12", or null.</summary>
    public static double? NumberOfUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var path = Uri.UnescapeDataString(u.AbsolutePath);
        var all = UrlMarked().Matches(path);
        if (all.Count > 0)
        {
            var m = all[^1];
            return Parse(m.Groups[2].Success ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : m.Groups[1].Value);
        }
        var q = UrlQuery().Match(u.Query);
        return q.Success ? Parse(q.Groups[1].Value) : null;
    }

    /// <summary>The title part of a text: without "Chapter 12", a leading number, dates or "ago"; "" when nothing else is left.</summary>
    public static string TitleOf(string? text, string? series = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var t = Clean(text).Trim();
        if (series is { Length: > 0 } && t.StartsWith(series, StringComparison.OrdinalIgnoreCase)) t = t[series.Length..];
        t = t.Trim(' ', '-', '–', '—', ':', '|', '.', '_');
        t = LeadingMarked().Replace(t, "");
        t = LeadingNumber().Replace(t, "");
        t = Spaces().Replace(t, " ").Trim(' ', '-', '–', '—', ':', '|', '.', '_');
        return AnyNumber().Replace(t, "").Trim().Length == 0 && t.Length < 6 ? "" : t;
    }

    /// <summary>"12", "12.5", or "" for none.</summary>
    public static string Format(double? number) => number is { } n ? n.ToString("0.###", CultureInfo.InvariantCulture) : "";

    /// <summary>"Chapter 12", "Chapter 12: The title", or the title alone for a chapter without a number.</summary>
    public static string Label(double? number, string? title) =>
        number is null ? (string.IsNullOrWhiteSpace(title) ? "Chapter" : title!)
        : string.IsNullOrWhiteSpace(title) ? $"Chapter {Format(number)}" : $"Chapter {Format(number)}: {title}";
}

/// <summary>Name order as people read it: "2" before "10", case ignored.</summary>
public sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var x = a[si..i].TrimStart('0');
                var y = b[sj..j].TrimStart('0');
                if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                var c = string.CompareOrdinal(x, y);
                if (c != 0) return c;
                continue;
            }
            var d = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
            if (d != 0) return d;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
