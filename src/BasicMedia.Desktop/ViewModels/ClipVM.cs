using System.Collections.ObjectModel;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>One clip as shown on a catalog page, a smart strip or the player queue.</summary>
public sealed partial class ClipVM : ObservableObject
{
    public Clip Clip { get; private set; }

    public ClipVM(Clip clip)
    {
        Clip = clip;
        _title = clip.DisplayTitle;
        _watched = clip.Watched;
        _favorite = clip.Favorite;
        _rating = clip.Rating;
        _progress = clip.Progress;
        Fallback = ThemeManager.FallbackGradient(clip.Id * 7 + 3);
    }

    public long Id => Clip.Id;
    public bool IsWeb => Clip.IsWeb;
    /// <summary>Links wear the red link frame (see the LinkFrame style); dead ones are amber.</summary>
    public bool IsLink => Clip.IsWeb;
    public bool IsDeadLink => Clip.IsWeb && Clip.WStatus == "error";
    public string? Thumb => Clip.CoverPath ?? (Clip.IsWeb ? Clip.WThumb : null);
    public Brush Fallback { get; }
    public string FallbackGlyph => IsWeb ? Glyph.Globe : Clip.IsAudio ? Glyph.Music : Glyph.Video;
    public string Badge => IsWeb ? (Clip.WProvider is { Length: > 0 } p ? p : WebRepo.ProviderOf(Clip.LinkUrl ?? "")).ToUpperInvariant() : Clip.Ext.ToUpperInvariant();
    public string DurationText => DurationConverter.Format(Clip.EffectiveDuration);
    public bool HasDuration => Clip.EffectiveDuration > 0;
    public string? Note => Clip.Note;
    public string? CatalogName => Clip.CatalogName;
    public IReadOnlyList<string> Tags => Clip.TagList;
    public bool HasTags => Tags.Count > 0;
    public string? Location => IsWeb ? Clip.LinkUrl : Clip.Path;
    public int BookmarkCount => Clip.BookmarkCount;
    public int ShotCount => Clip.ShotCount;
    /// <summary>The clip's screenshots in time order: they show in turn while the mouse is over its picture.</summary>
    public IReadOnlyList<string> ShotPaths { get; init; } = [];
    public long? SectionId => Clip.SectionId;

    [ObservableProperty] private string _title;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProgress), nameof(StatusText))] private bool _watched;
    [ObservableProperty] private bool _favorite;
    [ObservableProperty] private int _rating;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProgress), nameof(StatusText))] private double _progress;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private int _number;
    [ObservableProperty] private bool _isMissing;
    [ObservableProperty] private bool _isNext;

    public bool HasProgress => Progress > 0.01 && Progress < 0.97 && !Watched;
    public string StatusText => Watched ? "Watched" : HasProgress ? $"{Progress:P0} watched" : "";
    public string Meta
    {
        get
        {
            var parts = new List<string>();
            if (Badge.Length > 0) parts.Add(Badge);
            if (HasDuration) parts.Add(DurationText);
            if (Clip.CatalogName is { } c) parts.Add(c);
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Re-read from the database after an edit made elsewhere (player, dialogs).</summary>
    public void Reload(Clip fresh)
    {
        fresh.CatalogName ??= Clip.CatalogName; // a clip read on its own comes without it
        Clip = fresh;
        Title = fresh.DisplayTitle;
        Watched = fresh.Watched;
        Favorite = fresh.Favorite;
        Rating = fresh.Rating;
        Progress = fresh.Progress;
        OnPropertyChanged(nameof(Thumb));
        OnPropertyChanged(nameof(IsDeadLink));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(HasDuration));
        OnPropertyChanged(nameof(Meta));
        OnPropertyChanged(nameof(ShotCount));
    }
}

/// <summary>A section of a catalog (season / module) and its clips. Ungrouped clips have no section.</summary>
public sealed partial class SectionGroup : ObservableObject
{
    public Section? Section { get; }
    public SectionGroup(Section? section, int index) { Section = section; Index = index; }

    public long? Id => Section?.Id;
    public int Index { get; }
    public bool IsUngrouped => Section is null;
    public string Title => Section?.Name ?? "Ungrouped";
    public string? Description => Section?.Description;
    public string? Cover => Section?.CoverPath;
    public ObservableCollection<ClipVM> Clips { get; } = [];
    /// <summary>Show the header (hidden when the catalog has no sections at all).</summary>
    public bool ShowHeader { get; set; } = true;

    [ObservableProperty] private bool _expanded = true;
    [ObservableProperty] private bool _isSelected;

    public int Count => Clips.Count;
    public int WatchedCount => Clips.Count(c => c.Watched);
    public double Progress => Count == 0 ? 0 : (double)WatchedCount / Count;
    public string ProgressText => $"{WatchedCount}/{Count}";
    public string DurationText
    {
        get
        {
            var total = Clips.Sum(c => c.Clip.EffectiveDuration);
            return total > 0 ? DurationConverter.Format(total) : "";
        }
    }

    public void Recount()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(WatchedCount));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(DurationText));
    }
}

/// <summary>One piece of a catalog's About as the page shows it.</summary>
/// <param name="Wide">A block (heading and text across the card) rather than a fact in the grid.</param>
/// <param name="Own">One of the catalog's own pieces (not its set's).</param>
/// <param name="Loose">A value with no piece: typed under another set (it keeps its key).</param>
public sealed record FieldRow(string Key, string Label, string Value, string Type, bool Wide = false, bool Own = false, bool Loose = false)
{
    public bool IsUrl => Uri.TryCreate(Value.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && !Value.Trim().Contains(' ')
                         && (Type == "url" || Type == "text");

    /// <summary>The value as shown: a birth date with the age now; a link without its https:// and www.</summary>
    public string Display => Value.Trim().Length == 0 ? "—"
        : Type == "birthdate" ? FieldDates.WithAge(Value)
        : IsUrl ? ShortUrl(Value.Trim())
        : Value.Trim();

    /// <summary>A fact's width in the grid: one column, or two for a long value.</summary>
    public double CellWidth => Display.Length > 34 || Label.Length > 28 ? 354 : 170;

    /// <summary>A block long enough to fold ("Show more").</summary>
    public bool IsLong => Value.Length > 600 || Value.Count(ch => ch == '\n') > 7;

    /// <summary>A short one-line value: shown big in a tile.</summary>
    public bool IsHeadline => !Display.Contains('\n') && Display.Length <= 30;

    /// <summary>The columns its tile takes in the About's tile view (0: the whole row), by how much it says.</summary>
    public int Span
    {
        get
        {
            var d = Display.Replace("\r", "");
            if (!d.Contains('\n'))
                return d.Length <= 30 && Label.Length <= 32 ? 1 : d.Length <= 70 ? 2 : d.Length <= 140 ? 3 : d.Length <= 300 ? 4 : 0;
            var lines = d.Split('\n');
            var longest = lines.Max(l => l.TrimEnd().Length);
            return longest <= 34 ? (lines.Length <= 16 ? 1 : 2) : longest <= 80 ? 2 : longest <= 160 ? 3 : 0;
        }
    }

    private static string ShortUrl(string url)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(url, "^https?://(www\\.)?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).TrimEnd('/');
        return s.Length > 48 ? s[..47] + "…" : s;
    }
}
