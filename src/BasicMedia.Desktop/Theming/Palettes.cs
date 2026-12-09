using System.Windows;
using System.Windows.Media;

namespace BasicMedia.Desktop.Theming;

/// <summary>One theme: a handful of surface/text/accent colors. Every style reads them via DynamicResource "B.*" (brushes) / "C.*" (colors).</summary>
public sealed record Palette(
    string Id, string Name, bool IsDark,
    string Bg, string Surface, string Surface2, string Surface3, string Border, string BorderStrong,
    string Text, string TextDim, string TextMute,
    string Accent, string AccentHover, string AccentText,
    string Danger = "#EF4444", string Warn = "#F59E0B", string Ok = "#22C55E", string Heart = "#F43F5E", string Star = "#FBBF24")
{
    public IEnumerable<(string Key, Color Color)> Colors()
    {
        yield return ("Bg", C(Bg));
        yield return ("Surface", C(Surface));
        yield return ("Surface2", C(Surface2));
        yield return ("Surface3", C(Surface3));
        yield return ("Border", C(Border));
        yield return ("BorderStrong", C(BorderStrong));
        yield return ("Text", C(Text));
        yield return ("TextDim", C(TextDim));
        yield return ("TextMute", C(TextMute));
        yield return ("Accent", C(Accent));
        yield return ("AccentHover", C(AccentHover));
        yield return ("AccentText", C(AccentText));
        yield return ("AccentSoft", WithAlpha(C(Accent), (byte)(IsDark ? 0x2E : 0x22)));
        yield return ("AccentSoft2", WithAlpha(C(Accent), (byte)(IsDark ? 0x55 : 0x44)));
        yield return ("Danger", C(Danger));
        yield return ("DangerSoft", WithAlpha(C(Danger), 0x2A));
        yield return ("Warn", C(Warn));
        yield return ("WarnSoft", WithAlpha(C(Warn), (byte)(IsDark ? 0x1C : 0x26)));
        yield return ("Ok", C(Ok));
        yield return ("Heart", C(Heart));
        yield return ("Star", C(Star));
        yield return ("Hover", IsDark ? WithAlpha(Colors_.White, 0x10) : WithAlpha(Colors_.Black, 0x0B));
        yield return ("Pressed", IsDark ? WithAlpha(Colors_.White, 0x1A) : WithAlpha(Colors_.Black, 0x14));
        yield return ("Scrim", IsDark ? Color.FromArgb(0xB3, 0, 0, 0) : Color.FromArgb(0x80, 0x0F, 0x17, 0x2A));
        yield return ("Shadow", IsDark ? Color.FromArgb(0xFF, 0, 0, 0) : Color.FromArgb(0x55, 0x0F, 0x17, 0x2A));
        yield return ("Pill", Color.FromArgb(0xA6, 0x0B, 0x0F, 0x14)); // dark glass pill over images (all themes)
    }

    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static class Colors_
    {
        public static readonly Color White = System.Windows.Media.Colors.White;
        public static readonly Color Black = System.Windows.Media.Colors.Black;
    }
}

public static class Palettes
{
    public const string DefaultId = "matrix";

    public static readonly Palette[] All =
    [
        // ---- dark ----
        new("matrix", "Matrix", true, "#030604", "#070D09", "#0B140E", "#112016", "#173022", "#22472F", "#D8F8E1", "#8DBB9B", "#57806A", "#22E56A", "#4DF08A", "#02140A"),
        new("emerald", "Emerald", true, "#04110D", "#081A14", "#0C231B", "#123026", "#18392D", "#22503F", "#E3FBF1", "#93C4AF", "#5E8A78", "#10B981", "#34D399", "#022C1F"),
        new("forest", "Forest", true, "#0A0F0B", "#101712", "#151E17", "#1C281F", "#243228", "#314536", "#E5EFE6", "#9DB3A2", "#687D6D", "#5FB878", "#7CCB92", "#08170D"),
        new("toxic", "Toxic", true, "#080808", "#0F0F0F", "#151515", "#1D1D1D", "#262626", "#363636", "#F0FFE0", "#A8B89A", "#6E7A64", "#B6F23A", "#C9F86A", "#121A02"),
        new("midnight", "Midnight", true, "#020617", "#0B1222", "#0F172A", "#1E293B", "#1E293B", "#334155", "#E2E8F0", "#94A3B8", "#64748B", "#3B82F6", "#60A5FA", "#FFFFFF"),
        new("graphite", "Graphite", true, "#0E0E10", "#151518", "#1B1B1F", "#25252B", "#2A2A31", "#3A3A43", "#ECECF1", "#A1A1AA", "#71717A", "#8B5CF6", "#A78BFA", "#FFFFFF"),
        new("ember", "Ember", true, "#0F0A08", "#17100D", "#1E1511", "#2A1D17", "#33241C", "#4A3327", "#FBEDE4", "#C3A493", "#8A6E5F", "#F97316", "#FB923C", "#1F0B02"),
        new("oled", "OLED", true, "#000000", "#050505", "#0B0B0B", "#161616", "#1C1C1C", "#2E2E2E", "#F5F5F5", "#A3A3A3", "#6B6B6B", "#FFFFFF", "#D4D4D4", "#000000"),
        // ---- light ----
        new("daylight", "Daylight", false, "#F1F5F9", "#FFFFFF", "#FFFFFF", "#E9EEF4", "#DDE3EA", "#C5CED9", "#0F172A", "#475569", "#8A96A8", "#2563EB", "#1D4ED8", "#FFFFFF"),
        new("mint", "Mint", false, "#ECF5F0", "#FFFFFF", "#FAFFFC", "#E0EEE6", "#D3E5DA", "#B5D1C0", "#0B2A1C", "#456B58", "#7F9C8D", "#059669", "#047857", "#FFFFFF"),
        new("paper", "Paper", false, "#F4EFE6", "#FFFCF6", "#FFFDF9", "#ECE4D6", "#E2D8C6", "#CDBFA6", "#2B2116", "#6B5A45", "#9A8A74", "#C2410C", "#9A3412", "#FFFFFF"),
    ];

    public static Palette Get(string? id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

/// <summary>Applies a palette to the application resources; DynamicResource consumers update live.</summary>
public static class ThemeManager
{
    public static Palette Current { get; private set; } = Palettes.All[0];
    public static event Action? Changed;

    public static void Apply(string? id)
    {
        var p = Palettes.Get(id);
        var res = Application.Current.Resources;
        foreach (var (key, color) in p.Colors())
        {
            res["C." + key] = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res["B." + key] = brush;
        }
        res["IsDarkTheme"] = p.IsDark;
        Current = p;
        Changed?.Invoke();
    }

    /// <summary>A soft two-stop gradient derived from an id (cards without an image), tuned to the theme.</summary>
    public static Brush FallbackGradient(long seed)
    {
        var hue = (seed * 47 % 360 + 360) % 360;
        var dark = Current.IsDark;
        var a = Hsl(hue, dark ? 0.38 : 0.45, dark ? 0.26 : 0.74);
        var b = Hsl((hue + 38) % 360, dark ? 0.42 : 0.5, dark ? 0.12 : 0.6);
        var g = new LinearGradientBrush(a, b, new Point(0, 0), new Point(1, 1));
        g.Freeze();
        return g;
    }

    public static Color Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
