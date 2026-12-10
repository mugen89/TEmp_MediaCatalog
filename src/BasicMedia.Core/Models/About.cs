using System.Globalization;
using System.Text.RegularExpressions;

namespace BasicMedia.Core.Models;

/// <summary>
/// Ready-made sets of About pieces. A new set can start from one; it is a copy, so changing the set never changes the
/// template (and the templates can change between versions without touching anyone's sets).
/// </summary>
public static class FieldTemplates
{
    private static FieldDef F(string key, string label, string type = "text", params string[] options) =>
        new() { Key = key, Label = label, Type = type, Wide = type == "longtext", Options = options.Length > 0 ? [.. options] : null };

    public static readonly (string Name, string Hint, FieldDef[] Fields)[] All =
    [
        ("Person", "Also known as, born, country, height, biography…", [
            F("aka", "Also known as"), F("born", "Born", "birthdate"), F("birthplace", "Birthplace"), F("country", "Country", "country"),
            F("height", "Height"), F("active", "Years active"), F("website", "Website", "url"),
            F("biography", "Biography", "longtext"), F("trivia", "Trivia", "longtext")]),
        ("Film", "Year, director, country, cast, plot…", [
            F("year", "Year", "number"), F("director", "Director"), F("country", "Country", "country"), F("runtime", "Runtime"),
            F("genre", "Genre"), F("cast", "Cast"), F("plot", "Plot", "longtext")]),
        ("Series", "Network, years, seasons, synopsis…", [
            F("network", "Network"), F("years", "Years"), F("seasons", "Seasons", "number"), F("country", "Country", "country"),
            F("creator", "Created by"), F("synopsis", "Synopsis", "longtext")]),
        ("Course", "Teacher, platform, level, length, link…", [
            F("teacher", "Teacher"), F("platform", "Platform"), F("level", "Level", "choice", "Beginner", "Intermediate", "Advanced"),
            F("length", "Length"), F("link", "Link", "url"), F("summary", "Summary", "longtext")]),
        ("Channel", "Platform, country, since, link…", [
            F("platform", "Platform"), F("country", "Country", "country"), F("since", "Since", "date"),
            F("link", "Link", "url"), F("about", "About", "longtext")]),
    ];

    /// <summary>Fresh copies of a template's pieces (none for an unknown name).</summary>
    public static List<FieldDef> Copy(string? name) =>
        All.FirstOrDefault(t => t.Name == name).Fields?.Select(Clone).ToList() ?? [];

    public static FieldDef Clone(FieldDef d) => new()
    {
        Key = d.Key, Label = d.Label, Type = d.Type, Options = d.Options?.ToList(), Wide = d.Wide, HideEmpty = d.HideEmpty, Placeholder = d.Placeholder,
    };

    /// <summary>A key for a label ("Date of birth" → date_of_birth) that no piece in <paramref name="taken"/> has yet.</summary>
    public static string NewKey(string label, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var slug = Regex.Replace(label.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}]+", "_").Trim('_');
        if (slug.Length == 0) slug = "piece";
        var key = slug;
        for (var n = 2; used.Contains(key); n++) key = $"{slug}_{n}";
        return key;
    }

    /// <summary>A label or key reduced to letters and digits, for matching "Date of birth:" to a piece "Date of Birth".</summary>
    public static string Norm(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", "");

    /// <summary>The kind a new piece most likely is, from its name and value.</summary>
    public static string GuessType(string label, string value, bool block = false)
    {
        if (block) return "longtext";
        var v = value.Trim();
        if (Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && !v.Contains(' ')) return "url";
        var n = Norm(label);
        if (n is "born" or "birthday" or "birthdate" or "dateofbirth" or "dob" or "birth" && FieldDates.Find(v) is not null) return "birthdate";
        if (n is "country" or "countryoforigin" && Countries.Find(v) is not null) return "country";
        return v.Length > 120 ? "longtext" : "text";
    }
}

/// <summary>Country names for the Country piece's suggestions (any other text can be typed too).</summary>
public static class Countries
{
    public static readonly string[] All =
    [
        "Afghanistan", "Albania", "Algeria", "Andorra", "Angola", "Antigua and Barbuda", "Argentina", "Armenia", "Australia", "Austria",
        "Azerbaijan", "Bahamas", "Bahrain", "Bangladesh", "Barbados", "Belarus", "Belgium", "Belize", "Benin", "Bhutan", "Bolivia",
        "Bosnia and Herzegovina", "Botswana", "Brazil", "Brunei", "Bulgaria", "Burkina Faso", "Burundi", "Cambodia", "Cameroon", "Canada",
        "Cape Verde", "Central African Republic", "Chad", "Chile", "China", "Colombia", "Comoros", "Congo", "Costa Rica", "Croatia", "Cuba",
        "Cyprus", "Czech Republic", "Democratic Republic of the Congo", "Denmark", "Djibouti", "Dominica", "Dominican Republic", "Ecuador",
        "Egypt", "El Salvador", "England", "Equatorial Guinea", "Eritrea", "Estonia", "Eswatini", "Ethiopia", "Fiji", "Finland", "France",
        "Gabon", "Gambia", "Georgia", "Germany", "Ghana", "Greece", "Grenada", "Guatemala", "Guinea", "Guinea-Bissau", "Guyana", "Haiti",
        "Honduras", "Hong Kong", "Hungary", "Iceland", "India", "Indonesia", "Iran", "Iraq", "Ireland", "Israel", "Italy", "Ivory Coast",
        "Jamaica", "Japan", "Jordan", "Kazakhstan", "Kenya", "Kiribati", "Kosovo", "Kuwait", "Kyrgyzstan", "Laos", "Latvia", "Lebanon",
        "Lesotho", "Liberia", "Libya", "Liechtenstein", "Lithuania", "Luxembourg", "Madagascar", "Malawi", "Malaysia", "Maldives", "Mali",
        "Malta", "Marshall Islands", "Mauritania", "Mauritius", "Mexico", "Micronesia", "Moldova", "Monaco", "Mongolia", "Montenegro",
        "Morocco", "Mozambique", "Myanmar", "Namibia", "Nauru", "Nepal", "Netherlands", "New Zealand", "Nicaragua", "Niger", "Nigeria",
        "North Korea", "North Macedonia", "Northern Ireland", "Norway", "Oman", "Pakistan", "Palau", "Palestine", "Panama",
        "Papua New Guinea", "Paraguay", "Peru", "Philippines", "Poland", "Portugal", "Puerto Rico", "Qatar", "Romania", "Russia", "Rwanda",
        "Saint Kitts and Nevis", "Saint Lucia", "Saint Vincent and the Grenadines", "Samoa", "San Marino", "Sao Tome and Principe",
        "Saudi Arabia", "Scotland", "Senegal", "Serbia", "Seychelles", "Sierra Leone", "Singapore", "Slovakia", "Slovenia",
        "Solomon Islands", "Somalia", "South Africa", "South Korea", "South Sudan", "Spain", "Sri Lanka", "Sudan", "Suriname", "Sweden",
        "Switzerland", "Syria", "Taiwan", "Tajikistan", "Tanzania", "Thailand", "Timor-Leste", "Togo", "Tonga", "Trinidad and Tobago",
        "Tunisia", "Turkey", "Turkmenistan", "Tuvalu", "Uganda", "Ukraine", "United Arab Emirates", "United Kingdom", "United States",
        "Uruguay", "Uzbekistan", "Vanuatu", "Vatican City", "Venezuela", "Vietnam", "Wales", "Yemen", "Zambia", "Zimbabwe",
    ];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USA"] = "United States", ["US"] = "United States", ["U.S."] = "United States", ["U.S.A."] = "United States",
        ["United States of America"] = "United States", ["America"] = "United States", ["UK"] = "United Kingdom",
        ["U.K."] = "United Kingdom", ["Great Britain"] = "United Kingdom", ["Britain"] = "United Kingdom", ["Czechia"] = "Czech Republic",
        ["Holland"] = "Netherlands", ["The Netherlands"] = "Netherlands", ["Côte d'Ivoire"] = "Ivory Coast", ["Burma"] = "Myanmar",
        ["Republic of Korea"] = "South Korea", ["Korea"] = "South Korea", ["UAE"] = "United Arab Emirates", ["Russian Federation"] = "Russia",
    };

    /// <summary>The list's spelling of a country typed some other way (case, "USA", "UK"…), or null.</summary>
    public static string? Find(string? s)
    {
        s = (s ?? "").Trim().TrimEnd('.');
        if (s.Length == 0) return null;
        if (Aliases.TryGetValue(s, out var a)) return a;
        return All.FirstOrDefault(c => c.Equals(s, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Dates as people type them, for Born pieces (which show the age).</summary>
public static class FieldDates
{
    private static readonly string[] Months = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames.Where(m => m.Length > 0).ToArray();
    private const string Month = "(?<mon>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\\.?";

    private static readonly Regex Iso = new(@"\b(?<y>\d{4})[-/.](?<m>\d{1,2})[-/.](?<d>\d{1,2})\b", RegexOptions.Compiled);
    private static readonly Regex Dotted = new(@"\b(?<a>\d{1,2})(?<sep>[./])(?<b>\d{1,2})\k<sep>(?<y>\d{4})\b", RegexOptions.Compiled);
    private static readonly Regex MonthFirst = new($@"\b{Month}\s+(?<d>\d{{1,2}})(?:st|nd|rd|th)?,?\s+(?<y>\d{{4}})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DayFirst = new($@"\b(?<d>\d{{1,2}})(?:st|nd|rd|th)?(?:\s+of)?\s+{Month},?\s+(?<y>\d{{4}})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MonthYear = new($@"\b{Month},?\s+(?<y>\d{{4}})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex YearOnly = new(@"\b(?<y>1[5-9]\d{2}|20\d{2})\b", RegexOptions.Compiled);
    private static readonly Regex StaleAge = new(@"\s*[\(\[]?\s*(?:age[d]?\s*:?\s*\d{1,3}|\d{1,3}\s*(?:years?|yrs?)(?:\s*old)?)\s*[\)\]]?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The first date in the text and how precise it is: 'd' day, 'm' month, 'y' year only.</summary>
    public static (DateTime Date, char Precision)? Find(string? text)
    {
        var s = text ?? "";
        if (Iso.Match(s) is { Success: true } iso && Make(N(iso, "y"), N(iso, "m"), N(iso, "d")) is { } a) return (a, 'd');
        if (MonthFirst.Match(s) is { Success: true } mf && Make(N(mf, "y"), Mon(mf), N(mf, "d")) is { } b) return (b, 'd');
        if (DayFirst.Match(s) is { Success: true } df && Make(N(df, "y"), Mon(df), N(df, "d")) is { } c) return (c, 'd');
        if (Dotted.Match(s) is { Success: true } dt)
        {
            int x = N(dt, "a"), y = N(dt, "b");
            // 12.04.1985 is day first; with slashes it is month first (04/12/1985) unless the first number can't be a month
            var dayFirst = dt.Groups["sep"].Value == "." || x > 12;
            if (Make(N(dt, "y"), dayFirst ? y : x, dayFirst ? x : y) is { } d) return (d, 'd');
        }
        if (MonthYear.Match(s) is { Success: true } my && Make(N(my, "y"), Mon(my), 1) is { } e) return (e, 'm');
        if (YearOnly.Match(s) is { Success: true } yo) return (new DateTime(N(yo, "y"), 1, 1), 'y');
        return null;
    }

    /// <summary>Whole years from <paramref name="born"/> to <paramref name="today"/>.</summary>
    public static int Age(DateTime born, DateTime today)
    {
        var age = today.Year - born.Year;
        if (today.Month < born.Month || (today.Month == born.Month && today.Day < born.Day)) age--;
        return age;
    }

    /// <summary>A Born value as shown: the text as typed (an age written into it dropped, as it goes stale) and the age now.</summary>
    public static string WithAge(string? value, DateTime? today = null)
    {
        var v = (value ?? "").Trim();
        if (Find(v) is not { } f) return v;
        var now = today ?? DateTime.Today;
        var age = f.Precision == 'y' ? now.Year - f.Date.Year : Age(f.Date, now);
        if (age is < 0 or > 130) return v;
        var text = StaleAge.Replace(v, "").Trim().TrimEnd(',', ';', '·', '-').Trim();
        if (text.Length == 0) text = v;
        return f.Precision == 'y' ? $"{text} · about {age}" : $"{text} · {age} years old";
    }

    private static int N(Match m, string g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);

    private static int Mon(Match m)
    {
        var t = m.Groups["mon"].Value.TrimEnd('.');
        return Array.FindIndex(Months, x => x.StartsWith(t, StringComparison.OrdinalIgnoreCase)) + 1;
    }

    private static DateTime? Make(int y, int m, int d) =>
        y is >= 1000 and <= 2999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateTime(y, m, d) : null;
}

/// <summary>One piece found in a description: a "Label: value" line, or a "Heading:" line with the text under it.</summary>
/// <param name="Line">The first line it takes (0-based).</param>
/// <param name="LineCount">How many lines it takes (a heading and its text).</param>
public sealed record SplitPiece(string Label, string Value, int Line, int LineCount, bool IsBlock);

/// <summary>A description read as pieces. <see cref="Rest"/> gives back the text without the pieces taken out.</summary>
public sealed class SplitResult
{
    public required string[] Lines { get; init; }
    public required string NewLine { get; init; }
    public List<SplitPiece> Pieces { get; } = [];
    /// <summary>"Heading:" lines with label lines under them: the heading goes once all of those are taken.</summary>
    internal List<(int Line, List<int> Under)> Groups { get; } = [];

    public string Rest(IEnumerable<SplitPiece> taken)
    {
        var gone = new HashSet<int>();
        foreach (var p in taken)
            for (var i = 0; i < p.LineCount; i++) gone.Add(p.Line + i);
        foreach (var (line, under) in Groups)
            if (under.Count > 0 && under.All(gone.Contains)) gone.Add(line);
        if (gone.Count == 0) return string.Join(NewLine, Lines);
        var keep = new List<string>();
        for (var i = 0; i < Lines.Length; i++)
        {
            if (gone.Contains(i)) continue;
            var l = Lines[i].TrimEnd();
            if (l.Trim().Length == 0)
            {
                if (keep.Count > 0 && keep[^1].Length > 0) keep.Add("");
            }
            else keep.Add(l);
        }
        while (keep.Count > 0 && keep[^1].Length == 0) keep.RemoveAt(keep.Count - 1);
        return string.Join(NewLine, keep);
    }
}

/// <summary>
/// Finds the pieces in an About text pasted from somewhere else: "Born: 12 April 1985" lines (a tab works as the colon
/// too, as tables paste that way) and "Biography:" lines with paragraphs under them.
/// </summary>
public static class AboutSplitter
{
    private static readonly Regex Pair = new(@"^\s*(?:[-–•*·]\s+)?(?<label>[^:：\t\r\n]{1,40}?)\s*(?:[:：]|\t+)\s*(?<value>.*?)\s*$", RegexOptions.Compiled);

    public static SplitResult Parse(string? text)
    {
        var raw = text ?? "";
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var r = new SplitResult { Lines = lines, NewLine = raw.Contains("\r\n") ? "\r\n" : "\n" };
        List<int>? group = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            if (Match(lines[i]) is not { } m) { group = null; continue; }
            if (m.Value.Length > 0)
            {
                r.Pieces.Add(new SplitPiece(m.Label, m.Value, i, 1, false));
                group?.Add(i);
                continue;
            }
            // "Heading:" on its own: label lines under it make it a group's heading; text under it makes a block
            var next = i + 1;
            while (next < lines.Length && lines[next].Trim().Length == 0) next++;
            if (next < lines.Length && Match(lines[next]) is { Value.Length: > 0 })
            {
                group = [];
                r.Groups.Add((i, group));
                continue;
            }
            group = null;
            var end = i + 1;
            while (end < lines.Length && Match(lines[end]) is null) end++;
            var body = string.Join(r.NewLine, lines[(i + 1)..end].Select(l => l.TrimEnd())).Trim();
            if (body.Length == 0) continue;
            r.Pieces.Add(new SplitPiece(m.Label, body, i, end - i, true));
            i = end - 1;
        }
        return r;
    }

    /// <summary>"Label: value" (value may be empty) when the line reads like one, else null.</summary>
    public static (string Label, string Value)? Match(string line)
    {
        var m = Pair.Match(line);
        if (!m.Success) return null;
        var label = Regex.Replace(m.Groups["label"].Value.Trim(), @"\s+", " ");
        var value = Regex.Replace(m.Groups["value"].Value.Trim(), @"\t+", ", ");
        if (!IsLabel(label) || value.StartsWith("//", StringComparison.Ordinal)) return null;
        return (label, value);
    }

    private static bool IsLabel(string label) =>
        label.Length is >= 1 and <= 40 && label.Any(char.IsLetter)
        && label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4
        && !label.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !label.Contains("www.", StringComparison.OrdinalIgnoreCase)
        && label.IndexOfAny(['!', '?', ';', '"', '“', '”', '\\', '=', '<', '>']) < 0 && !label.Contains(". ", StringComparison.Ordinal);
}
