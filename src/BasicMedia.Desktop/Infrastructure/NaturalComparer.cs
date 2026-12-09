namespace BasicMedia.Desktop.Infrastructure;

/// <summary>Compares names the way people count: "img2" before "img10" (runs of digits compare as numbers).</summary>
public sealed class NaturalComparer : IComparer<string?>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (si < x.Length && x[si] == '0') si++;
                while (sj < y.Length && y[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < x.Length && char.IsAsciiDigit(x[ei])) ei++;
                while (ej < y.Length && char.IsAsciiDigit(y[ej])) ej++;
                // more significant digits = bigger number; same length compares digit by digit
                var c = (ei - si).CompareTo(ej - sj);
                if (c == 0) c = string.CompareOrdinal(x, si, y, sj, ei - si);
                if (c != 0) return c;
                i = ei;
                j = ej;
                continue;
            }
            int ni = i, nj = j;
            while (ni < x.Length && !char.IsAsciiDigit(x[ni])) ni++;
            while (nj < y.Length && !char.IsAsciiDigit(y[nj])) nj++;
            var t = string.Compare(x, i, y, j, Math.Max(ni - i, nj - j), StringComparison.CurrentCultureIgnoreCase);
            if (t != 0) return t;
            i = ni;
            j = nj;
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
