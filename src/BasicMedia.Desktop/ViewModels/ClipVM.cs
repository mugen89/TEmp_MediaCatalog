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
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(HasDuration));
        OnPropertyChanged(nameof(Meta));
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

public sealed record FieldRow(string Key, string Label, string Value, string Type, bool Wide = false)
{
    public bool IsUrl => Type == "url" && Uri.TryCreate(Value, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");
}
