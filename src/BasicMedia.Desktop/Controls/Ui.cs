using System.Windows;
using System.Windows.Media;

namespace BasicMedia.Desktop.Controls;

/// <summary>Attached properties the control templates read (hover colors, corner radius, icon glyph, placeholder).</summary>
public static class Ui
{
    public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached(
        "Hover", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetHover(DependencyObject o) => (Brush?)o.GetValue(HoverProperty);
    public static void SetHover(DependencyObject o, Brush? v) => o.SetValue(HoverProperty, v);

    public static readonly DependencyProperty HoverForegroundProperty = DependencyProperty.RegisterAttached(
        "HoverForeground", typeof(Brush), typeof(Ui), new PropertyMetadata(null));
    public static Brush? GetHoverForeground(DependencyObject o) => (Brush?)o.GetValue(HoverForegroundProperty);
    public static void SetHoverForeground(DependencyObject o, Brush? v) => o.SetValue(HoverForegroundProperty, v);

    public static readonly DependencyProperty CornerProperty = DependencyProperty.RegisterAttached(
        "Corner", typeof(CornerRadius), typeof(Ui), new PropertyMetadata(new CornerRadius(8)));
    public static CornerRadius GetCorner(DependencyObject o) => (CornerRadius)o.GetValue(CornerProperty);
    public static void SetCorner(DependencyObject o, CornerRadius v) => o.SetValue(CornerProperty, v);

    /// <summary>Segoe MDL2 / Fluent glyph shown before the content (buttons, nav items, text boxes).</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string? v) => o.SetValue(IconProperty, v);

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string? v) => o.SetValue(PlaceholderProperty, v);

    /// <summary>Small count badge on nav items / chips.</summary>
    public static readonly DependencyProperty BadgeProperty = DependencyProperty.RegisterAttached(
        "Badge", typeof(string), typeof(Ui), new PropertyMetadata(null));
    public static string? GetBadge(DependencyObject o) => (string?)o.GetValue(BadgeProperty);
    public static void SetBadge(DependencyObject o, string? v) => o.SetValue(BadgeProperty, v);
}

/// <summary>Segoe MDL2 Assets glyphs used across the app (Fluent Icons maps the same code points on Windows 11).</summary>
public static class Glyph
{
    public const string Home = "", Library = "", Settings = "", Back = "", Forward = "",
        Search = "", Add = "", Delete = "", Edit = "", Heart = "", HeartFill = "",
        Star = "", StarFill = "", Play = "", Pause = "", Shuffle = "", View = "",
        Tag = "", Folder = "", Link = "", Globe = "", Camera = "", Sort = "",
        Filter = "", More = "", Close = "", Minimize = "", Maximize = "", Restore = "",
        Check = "", Refresh = "", Download = "", Import = "", Export = "", Lock = "",
        Unlock = "", Contact = "", History = "", Clock = "", Copy = "", Grid = "",
        List = "", Video = "", Music = "", Photo = "", Layers = "", Next = "",
        Previous = "", Fullscreen = "", ExitFullscreen = "", Pin = "", Up = "", Down = "",
        ChevronRight = "", ChevronDown = "", Info = "", Warning = "", OpenExternal = "",
        Save = "", Palette = "", People = "", Course = "", Series = "", Journal = "",
        Sparkle = "", Trophy = "", Eye = "", Hide = "", Section = "", Collection = "",
        Dump = "", OpenPane = "", Remove = "", ChevronLeft = "";
}
