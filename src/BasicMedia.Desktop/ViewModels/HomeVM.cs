using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class CatalogTileVM : ObservableObject
{
    public CatalogCard Card { get; }
    public CatalogTileVM(CatalogCard card)
    {
        Card = card;
        _favorite = card.Favorite;
        _rating = card.Rating;
        _comicStatus = card.ComicStatus;
        _newChapters = card.NewChapters;
        Fallback = ThemeManager.FallbackGradient(card.Id);
    }

    /// <summary>A comic's state (<see cref="ComicStates"/>; null: not said).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateLabel), nameof(HasState))] private string? _comicStatus;
    /// <summary>A comic's chapters on its site that it doesn't have, at the last look.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNew), nameof(NewText), nameof(NewTip))] private int _newChapters;
    public string StateText => ComicStates.Label(ComicStatus);
    public string StateLabel => StateText.ToUpperInvariant();
    public bool HasState => StateText.Length > 0;
    public bool HasNew => NewChapters > 0;
    public string NewText => $"{NewChapters} NEW";
    public string NewTip => NewChapters == 1 ? "1 new chapter on its site" : $"{NewChapters} new chapters on its site";

    public long Id => Card.Id;
    public string Name => Card.Name;
    public string? Cover => Card.CoverPath ?? Card.Thumbs.FirstOrDefault();
    public Brush Fallback { get; }
    public string Initials => ShellVM.Initials(Card.Name);
    public string? CategoryLabel => Card.CategoryName?.ToUpperInvariant();
    public string? Category => Card.CategoryName;
    public int ItemCount => Card.ItemCount;
    public int WatchedCount => Card.WatchedCount;
    public int ImageCount => Card.ImageCount;
    public bool HasImages => Card.ImageCount > 0;
    public string CountTip => Card.Kind == CatalogKinds.Comic
        ? $"{Card.ItemCount:N0} {(Card.ItemCount == 1 ? "chapter" : "chapters")}, {Card.WatchedCount:N0} read · {Card.ImageCount:N0} {(Card.ImageCount == 1 ? "image" : "images")} in the gallery"
        : $"{Card.ItemCount:N0} {(Card.ItemCount == 1 ? "clip" : "clips")}, {Card.WatchedCount:N0} watched · {Card.ImageCount:N0} {(Card.ImageCount == 1 ? "image" : "images")} in the gallery";
    public double Completion => Card.ItemCount == 0 ? 0 : (double)Card.WatchedCount / Card.ItemCount;
    public bool ShowRing => Card.WatchedCount > 0;
    public string Subtitle
    {
        get
        {
            var d = (Card.Description ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return !string.IsNullOrWhiteSpace(d) ? d : string.Join(" · ", Card.Tags);
        }
    }
    public IReadOnlyList<string> Tags => Card.Tags;
    public string UpdatedAgo => Core.Data.Iso.Ago(Card.UpdatedAt);
    public string OpenedAgo => Card.LastOpenedAt is null ? "never opened" : $"opened {Core.Data.Iso.Ago(Card.LastOpenedAt)}";
    public string CountText => Card.WatchedCount > 0 ? $"{Card.WatchedCount}/{Card.ItemCount}" : $"{Card.ItemCount}";

    // ---- a comic's reading (the Read page) ----
    public bool IsComic => Card.Kind == CatalogKinds.Comic;
    /// <summary>Chapters not read to the end.</summary>
    public int UnreadCount => Math.Max(0, Card.ItemCount - Card.WatchedCount);
    /// <summary>How much of the comic is read (0 … 1), a chapter being read counting for what's read of it.</summary>
    public double ReadFraction => Card.ItemCount == 0 ? 0 : Math.Clamp(Card.ReadUnits / Card.ItemCount, 0, 1);
    public bool AllRead => Card.ItemCount > 0 && Card.WatchedCount >= Card.ItemCount;
    /// <summary>Begun and not all read: the tile shows how far.</summary>
    public bool InProgress => IsComic && Card.ReadUnits > 0 && !AllRead;
    public bool CanRead => IsComic && Card.ItemCount > 0;
    public string ReadLabel => AllRead ? "Read again" : Card.ReadUnits > 0 ? "Continue reading" : "Start reading";
    public string ReadTip => AllRead ? "Read again from the first chapter" : ReadLabel;
    /// <summary>When a chapter was last opened in the reader; nothing for chapters only marked read by hand.</summary>
    public string LastReadText => Card.LastReadAt is { } at ? When("Read", at) : Card.ReadUnits > 0 ? "" : "Not read yet";
    public string UnreadText => Card.ItemCount == 0 ? "No chapters yet" : UnreadCount == 0 ? "All read" : $"{UnreadCount:N0} unread";
    public string TileTip => IsComic ? $"{Name}\n{(LastReadText.Length > 0 ? LastReadText + " · " : "")}{UnreadText}" : Name;
    /// <summary>The list's date column: when a comic was last read, else when the catalog last changed.</summary>
    public string WhenText => IsComic ? LastReadText : UpdatedAgo;

    private static string When(string verb, string? at)
    {
        var ago = Core.Data.Iso.Ago(at);
        if (ago.Length == 0) return "";
        return ago.EndsWith(" ago", StringComparison.Ordinal) || ago is "just now" or "yesterday" ? $"{verb} {ago}" : $"{verb} on {ago}";
    }

    [ObservableProperty] private bool _favorite;
    [ObservableProperty] private int _rating;
    /// <summary>Picked on the Read page (Ctrl + click), to mark several comics read or unread together.</summary>
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class ChipVM : ObservableObject
{
    public required string Label { get; init; }
    public long? Key { get; init; }
    public int Count { get; set; }
    public string CountText => Count.ToString();
    [ObservableProperty] private bool _isChecked;
}

/// <summary>A comic on the Read page's Continue reading strip: the chapter to read next.</summary>
public sealed class ContinueChapterVM
{
    public ContinueChapterVM(ChapterInProgress item)
    {
        Item = item;
        Fallback = ThemeManager.FallbackGradient(item.Chapter.CatalogId);
    }

    public ChapterInProgress Item { get; }
    public long ComicId => Item.Chapter.CatalogId;
    public long ChapterId => Item.Chapter.Id;
    public string ComicName => Item.ComicName;
    public string Label => Item.Chapter.Label;
    public string? Cover => Item.CoverPath;
    public Brush Fallback { get; }
    public string Initials => ShellVM.Initials(Item.ComicName);
    public double Progress => Item.Chapter.Progress;
    public bool Started => Item.Chapter.Started;
    public string State => Item.Chapter.Started ? $"{Math.Round(Item.Chapter.Progress * 100)} % read" : "Next";
}

public sealed class TileGroup
{
    public required string Name { get; init; }
    public required List<CatalogTileVM> Tiles { get; init; }
    public int Count => Tiles.Count;
}

/// <summary>The profile home: every catalog (or playlist, or comic) as a tile, with search, sort, category chips and filters.</summary>
public sealed partial class HomeVM : PageVM
{
    public string Kind { get; }
    public HomeVM(string kind) { Kind = kind; LoadPrefs(); }

    public override string NavKey => Kind switch { "playlist" => "playlists", "comic" => "read", _ => "home" };
    public override string Title => Kind switch { "playlist" => "Playlists", "comic" => "Read", _ => "Catalogs" };
    public bool IsCatalogs => Kind == "catalog";
    public bool IsComics => Kind == CatalogKinds.Comic;
    /// <summary>Comics being read: the chapter to read next of each.</summary>
    public ObservableCollection<ContinueChapterVM> ContinueChapters { get; } = [];

    private List<CatalogTileVM> _all = [];
    public ObservableCollection<CatalogTileVM> Tiles { get; } = [];
    public ObservableCollection<TileGroup> Groups { get; } = [];
    public ObservableCollection<ChipVM> CategoryChips { get; } = [];
    public ObservableCollection<ChipVM> TagChips { get; } = [];
    public ObservableCollection<ClipVM> ContinueClips { get; } = [];
    private readonly HashSet<string> _tags = new(StringComparer.OrdinalIgnoreCase);
    private bool _loading;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SortAscending), nameof(SortDirGlyph), nameof(SortDirTip))] private string _sort = "recent";
    /// <summary>How many clips a catalog has: "any", or a range key of <see cref="CountOptions"/>.</summary>
    [ObservableProperty] private string _clipCount = "any";
    /// <summary>How many gallery images a catalog has: "any", or a range key of <see cref="CountOptions"/>.</summary>
    [ObservableProperty] private string _imageCount = "any";
    /// <summary>Comics: "any", "ongoing", "completed" or "new" (with new chapters on their site).</summary>
    [ObservableProperty] private string _comicState = "any";
    public IEnumerable<KeyValuePair<string, string>> ComicStateChoices =>
        [new("any", "Ongoing or completed"), new("ongoing", "Ongoing"), new("completed", "Completed"), new("new", "With new chapters")];
    [ObservableProperty] private bool _lookingForNew;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth), nameof(TileHeight), nameof(ItemSize), nameof(IsList), nameof(IsGrid), nameof(IsTiles),
                                                   nameof(ShowZoom), nameof(ShowSizes))]
    private string _tileStyle = "poster";
    public bool IsTiles => TileStyle != "list";
    public string NewLabel => Kind switch { "playlist" => "New playlist", "comic" => "New comic", _ => "New catalog" };
    public bool ShowCategoryChips => IsCatalogs && CategoryChips.Count > 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth), nameof(TileHeight), nameof(ItemSize))]
    private string _tileSize = "md";
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private int _minRating;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGrid), nameof(IsList))] private bool _grouped;
    [ObservableProperty] private long? _categoryId;
    [ObservableProperty] private string _summary = "";
    /// <summary>The filters (categories, tags, the filter boxes) stay under the title while the tiles scroll.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FreezeTip))] private bool _freezeFilters;
    partial void OnFreezeFiltersChanged(bool value) { if (!_loading) Prefs.Set(P("freeze"), value); }
    public string FreezeTip => FreezeFilters
        ? "Frozen: the filters stay at the top while you scroll. Click to let them scroll away"
        : "Freeze the filters: categories, tags and the filter boxes stay at the top while you scroll";

    public bool IsList => TileStyle == "list" && !Grouped;
    public bool IsGrid => TileStyle != "list" && !Grouped;
    public double TileWidth => IsComics
        ? Math.Round(ZoomSteps[Math.Clamp(Zoom, 0, ZoomMax)] * (TileStyle == "wide" ? 1.52 : 1))
        : (TileStyle, TileSize) switch
        {
            ("wide", "sm") => 230, ("wide", "lg") => 360, ("wide", _) => 290,
            (_, "sm") => 150, (_, "lg") => 240, _ => 190,
        };

    /// <summary>The Read page's zoom: tile widths by step (posters; wide tiles are half as wide again).</summary>
    public static readonly double[] ZoomSteps = [100, 116, 132, 150, 170, 190, 212, 236, 262, 292, 326];
    public const int DefaultZoom = 5;
    public int ZoomMax => ZoomSteps.Length - 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth), nameof(TileHeight), nameof(ItemSize))] private int _zoom = DefaultZoom;
    /// <summary>The Read page zooms its tiles; the other pages have small, medium and large.</summary>
    public bool ShowZoom => IsComics && IsTiles;
    public bool ShowSizes => !IsComics && IsTiles;
    public double TileHeight => TileStyle == "wide" ? Math.Round(TileWidth * 9 / 16) : Math.Round(TileWidth * 1.5);
    public Size ItemSize => new(TileWidth + 14, TileHeight + 14);

    public static readonly (string Value, string Label)[] SortOptions =
        [("recent", "Recently updated"), ("opened", "Recently opened"), ("name", "Name A–Z"), ("items", "Most items"), ("fewitems", "Fewest items"),
         ("images", "Most images"), ("fewimages", "Fewest images"), ("category", "Category"), ("rating", "Rating")];
    public IEnumerable<KeyValuePair<string, string>> SortChoices => IsComics
        ? ComicSorts.Select(o => new KeyValuePair<string, string>(o.Value, o.Label))
        : SortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    /// <summary>The Read page's orders: each goes one way first (<c>Ascending</c>: A to Z, oldest or fewest first), and can be reversed.</summary>
    public static readonly (string Value, string Label, bool Ascending, string First, string Reversed)[] ComicSorts =
    [
        ("read", "Last read", false, "Most recently read first", "Least recently read first"),
        ("name", "Name", true, "A to Z", "Z to A"),
        ("added", "Date added", false, "Newest first", "Oldest first"),
        ("chapter", "Last chapter added", false, "Most recent first", "Least recent first"),
        ("unread", "Unread chapters", false, "Most unread first", "Fewest unread first"),
        ("progress", "Progress", false, "Most read first", "Least read first"),
        ("chapters", "Chapters", false, "Most chapters first", "Fewest chapters first"),
        ("new", "New on their site", false, "Most new chapters first", "Fewest new chapters first"),
        ("rating", "Rating", false, "Highest rated first", "Lowest rated first"),
        ("opened", "Last opened", false, "Most recently opened first", "Least recently opened first"),
    ];
    private static string ComicSortOf(string? s) => ComicSorts.Any(o => o.Value == s) ? s! : s is "items" or "fewitems" ? "chapters" : "read";
    private (string Value, string Label, bool Ascending, string First, string Reversed) ComicSortNow => ComicSorts.FirstOrDefault(o => o.Value == Sort) is { Value: not null } o ? o : ComicSorts[0];

    /// <summary>The Read page: the order turned around.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SortAscending), nameof(SortDirGlyph), nameof(SortDirTip))] private bool _sortReversed;
    public bool SortAscending => ComicSortNow.Ascending != SortReversed;
    /// <summary>An arrow up (A to Z, oldest or fewest first) or down.</summary>
    public string SortDirGlyph => ((char)(SortAscending ? 0xE74A : 0xE74B)).ToString();
    public string SortDirTip => $"{(SortReversed ? ComicSortNow.Reversed : ComicSortNow.First)}: click to turn the order around";

    [RelayCommand]
    private void ReverseSort() => SortReversed = !SortReversed;

    /// <summary>Comics: "any", "unread" (something left to read), "reading" (begun, not all read), "unstarted" (nothing read yet) or "finished" (all read).</summary>
    [ObservableProperty] private string _reading = "any";
    public IEnumerable<KeyValuePair<string, string>> ReadingChoices =>
        [new("any", "Read or not"), new("unread", "With unread chapters"), new("reading", "Reading"), new("unstarted", "Not started"), new("finished", "All read")];

    /// <summary>The count filters' ranges (key, lowest, highest).</summary>
    public static readonly (string Key, int Min, int Max)[] CountOptions =
        [("any", 0, int.MaxValue), ("0", 0, 0), ("1-4", 1, 4), ("5-9", 5, 9), ("10-24", 10, 24), ("25-49", 25, 49), ("50+", 50, int.MaxValue)];
    private static string RangeLabel(string key, string one, string many) => key switch
    {
        "any" => $"Any number of {many}",
        "0" => $"No {many}",
        "50+" => $"50 or more {many}",
        _ => $"{key.Replace("-", "–")} {many}",
    };
    public IEnumerable<KeyValuePair<string, string>> ClipCountChoices => CountOptions.Select(o => new KeyValuePair<string, string>(o.Key, RangeLabel(o.Key, "clip", Kind switch { "playlist" => "items", "comic" => "chapters", _ => "clips" })));
    public IEnumerable<KeyValuePair<string, string>> ImageCountChoices => CountOptions.Select(o => new KeyValuePair<string, string>(o.Key, RangeLabel(o.Key, "image", "images")));
    private static bool InRange(string key, int n) => CountOptions.FirstOrDefault(o => o.Key == key) is { Key: not null } o ? n >= o.Min && n <= o.Max : true;

    public static readonly int[] RatingOptions = [0, 1, 2, 3, 4, 5];

    public override async Task ActivateAsync()
    {
        _loading = true;
        var pid = ProfileId;
        var kind = Kind;
        var (cards, cats, cont, reading) = await Task.Run(() => (Lib.Catalogs.Cards(pid, kind), Lib.Categories.ForProfile(pid),
            kind == "catalog" ? Lib.Clips.Smart(pid, "continue", 16) : [], kind == CatalogKinds.Comic ? Lib.Chapters.InProgress(pid, 16) : []));
        // what was picked stays picked (the reader saving its place reloads the page behind it)
        var picked = _all.Where(t => t.IsSelected).Select(t => t.Id).ToHashSet();
        _all = cards.Select(c => new CatalogTileVM(c) { IsSelected = picked.Contains(c.Id) }).ToList();

        CategoryChips.Clear();
        CategoryChips.Add(new ChipVM { Label = "All", Key = null, Count = _all.Count });
        foreach (var g in cats) CategoryChips.Add(new ChipVM { Label = g.Name, Key = g.Id, Count = _all.Count(t => t.Card.CategoryId == g.Id) });
        var none = _all.Count(t => t.Card.CategoryId is null);
        if (none > 0 && cats.Count > 0) CategoryChips.Add(new ChipVM { Label = "Uncategorized", Key = -1, Count = none });
        if (CategoryId is long cid && CategoryChips.All(c => c.Key != cid)) CategoryId = null;

        TagChips.Clear();
        var used = _all.SelectMany(t => t.Tags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
        // the 30 most used, and any tag picked (from a catalog's Tags card) even when it's used less
        foreach (var tag in used.Where((g, i) => i < 30 || _tags.Contains(g.Key)))
            TagChips.Add(new ChipVM { Label = tag.Key, Count = tag.Count(), IsChecked = _tags.Contains(tag.Key) });
        _tags.RemoveWhere(t => !used.Any(g => g.Key.Equals(t, StringComparison.OrdinalIgnoreCase)));

        ContinueClips.Clear();
        foreach (var c in cont) ContinueClips.Add(new ClipVM(c));
        ContinueChapters.Clear();
        foreach (var r in reading) ContinueChapters.Add(new ContinueChapterVM(r));
        if (IsComics)
        {
            Reader.ReaderWindow.Saved -= OnReaderSaved;
            Reader.ReaderWindow.Saved += OnReaderSaved;
            Reader.ChapterChecker.Checked -= OnChecked;
            Reader.ChapterChecker.Checked += OnChecked;
        }
        _loading = false;
        OnPropertyChanged(nameof(ShowCategoryChips));
        Apply();
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnSortChanged(string value) => Apply(save: true);
    partial void OnTileStyleChanged(string value) => Apply(save: true);
    partial void OnTileSizeChanged(string value) => SavePrefs();
    partial void OnFavoritesOnlyChanged(bool value) => Apply(save: true);
    partial void OnMinRatingChanged(int value) => Apply(save: true);
    partial void OnGroupedChanged(bool value) => Apply(save: true);
    partial void OnCategoryIdChanged(long? value) => Apply(save: true);
    partial void OnClipCountChanged(string value) => Apply(save: true);
    partial void OnImageCountChanged(string value) => Apply(save: true);
    partial void OnComicStateChanged(string value) => Apply(save: true);
    partial void OnReadingChanged(string value) => Apply(save: true);
    partial void OnSortReversedChanged(bool value) => Apply(save: true);
    partial void OnZoomChanged(int value) => SavePrefs();

    [RelayCommand]
    private void PickCategory(ChipVM chip)
    {
        // The chip toggles itself on click; picking the current category again must leave it checked.
        if (CategoryId == chip.Key) { chip.IsChecked = true; return; }
        CategoryId = chip.Key;
    }

    [RelayCommand]
    /// <summary>Opens with only the catalogs tagged so (a tag clicked on a catalog's page).</summary>
    public void ShowTag(string tag)
    {
        _tags.Clear();
        _tags.Add(tag);
        foreach (var t in TagChips) t.IsChecked = _tags.Contains(t.Label);
    }

    private void ToggleTag(ChipVM chip)
    {
        if (!_tags.Remove(chip.Label)) _tags.Add(chip.Label);
        chip.IsChecked = _tags.Contains(chip.Label);
        Apply();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _loading = true;
        Search = ""; FavoritesOnly = false; MinRating = 0; CategoryId = null; ClipCount = "any"; ImageCount = "any"; ComicState = "any"; Reading = "any"; _tags.Clear();
        foreach (var t in TagChips) t.IsChecked = false;
        _loading = false;
        Apply(save: true);
    }

    public bool HasFilters => !string.IsNullOrWhiteSpace(Search) || FavoritesOnly || MinRating > 0 || CategoryId is not null || _tags.Count > 0
                              || ClipCount != "any" || ImageCount != "any" || (IsComics && (ComicState != "any" || Reading != "any"));

    private void Apply(bool save = false)
    {
        if (_loading) return;
        foreach (var c in CategoryChips) c.IsChecked = c.Key == CategoryId;
        IEnumerable<CatalogTileVM> q = _all;
        if (CategoryId is long cid) q = cid == -1 ? q.Where(t => t.Card.CategoryId is null) : q.Where(t => t.Card.CategoryId == cid);
        if (FavoritesOnly) q = q.Where(t => t.Favorite);
        if (MinRating > 0) q = q.Where(t => t.Rating >= MinRating);
        if (ClipCount != "any") q = q.Where(t => InRange(ClipCount, t.ItemCount));
        if (ImageCount != "any") q = q.Where(t => InRange(ImageCount, t.ImageCount));
        if (IsComics)
            q = ComicState switch
            {
                "ongoing" => q.Where(t => t.ComicStatus == ComicStates.Ongoing),
                "completed" => q.Where(t => t.ComicStatus == ComicStates.Completed),
                "new" => q.Where(t => t.NewChapters > 0),
                _ => q,
            };
        if (IsComics)
            q = Reading switch
            {
                "unread" => q.Where(t => t.UnreadCount > 0),
                "reading" => q.Where(t => t.InProgress),
                "unstarted" => q.Where(t => t.ItemCount > 0 && t.Card.ReadUnits <= 0),
                "finished" => q.Where(t => t.AllRead),
                _ => q,
            };
        if (_tags.Count > 0) q = q.Where(t => _tags.All(tag => t.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)));
        var s = Search.Trim();
        if (s.Length > 0)
            q = q.Where(t => t.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase)
                          || (t.Card.Description?.Contains(s, StringComparison.CurrentCultureIgnoreCase) ?? false)
                          || t.Tags.Any(x => x.Contains(s, StringComparison.CurrentCultureIgnoreCase)));
        q = IsComics ? SortComics(q) : Sort switch
        {
            "opened" => q.OrderByDescending(t => t.Card.LastOpenedAt ?? ""),
            "name" => q.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "items" => q.OrderByDescending(t => t.ItemCount),
            "fewitems" => q.OrderBy(t => t.ItemCount).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "images" => q.OrderByDescending(t => t.ImageCount).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "fewimages" => q.OrderBy(t => t.ImageCount).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "category" => q.OrderBy(t => t.Category ?? "￿", StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "rating" => q.OrderByDescending(t => t.Rating).ThenByDescending(t => t.Card.UpdatedAt),
            _ => q.OrderByDescending(t => t.Card.UpdatedAt ?? ""),
        };
        var list = q.ToList();
        Tiles.Clear();
        foreach (var t in list) Tiles.Add(t);

        Groups.Clear();
        if (Grouped)
            foreach (var g in list.GroupBy(t => t.Category ?? "Uncategorized").OrderBy(g => g.Key == "Uncategorized" ? "￿" : g.Key, StringComparer.CurrentCultureIgnoreCase))
                Groups.Add(new TileGroup { Name = g.Key, Tiles = g.ToList() });

        var noun = Kind switch { "playlist" => "playlist", "comic" => "comic", _ => "catalog" };
        Summary = list.Count == _all.Count ? $"{_all.Count} {noun}{(_all.Count == 1 ? "" : "s")}" : $"{list.Count} of {_all.Count} {noun}s";
        if (IsComics && list.Sum(t => t.ItemCount) is var chapters and > 0)
        {
            var unread = list.Sum(t => t.UnreadCount);
            Summary += $" · {chapters:N0} {(chapters == 1 ? "chapter" : "chapters")}, {(unread == 0 ? "all read" : $"{unread:N0} unread")}";
        }
        // a picked comic the filters hide is dropped: the bar's count is what can be seen
        var seen = list.ToHashSet();
        foreach (var t in _all) if (t.IsSelected && !seen.Contains(t)) t.IsSelected = false;
        UpdateSelection();
        OnPropertyChanged(nameof(HasFilters));
        if (save) SavePrefs();
    }

    /// <summary>
    /// The Read page's order: by one key, <see cref="SortAscending"/> or not. Comics without the key (never read, never
    /// opened, no chapters) come last either way, and ties go by name.
    /// </summary>
    private IEnumerable<CatalogTileVM> SortComics(IEnumerable<CatalogTileVM> q)
    {
        var up = SortAscending;
        return ComicSortNow.Value switch
        {
            "name" => By(q, t => t.Name, up, cmp: StringComparer.CurrentCultureIgnoreCase),
            "added" => By(q, t => t.Card.CreatedAt ?? "", up, cmp: StringComparer.Ordinal),
            "chapter" => By(q, t => t.Card.LastChapterAt ?? "", up, t => t.Card.LastChapterAt is not null, StringComparer.Ordinal),
            "unread" => By(q, t => t.UnreadCount, up),
            "progress" => By(q, t => t.ReadFraction, up, t => t.ItemCount > 0),
            "chapters" => By(q, t => t.ItemCount, up),
            "new" => By(q, t => t.NewChapters, up),
            "rating" => By(q, t => t.Rating, up),
            "opened" => By(q, t => t.Card.LastOpenedAt ?? "", up, t => t.Card.LastOpenedAt is not null, StringComparer.Ordinal),
            _ => By(q, t => t.Card.LastReadAt ?? "", up, t => t.Card.LastReadAt is not null, StringComparer.Ordinal),
        };
    }

    private static IEnumerable<CatalogTileVM> By<TKey>(IEnumerable<CatalogTileVM> q, Func<CatalogTileVM, TKey> key, bool ascending,
        Func<CatalogTileVM, bool>? has = null, IComparer<TKey>? cmp = null)
    {
        var o = q.OrderBy(t => has is null || has(t) ? 0 : 1);
        o = ascending ? o.ThenBy(key, cmp) : o.ThenByDescending(key, cmp);
        return o.ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    // ---- picking several comics (the Read page) -------------------------------------------------------

    [ObservableProperty] private int _selectedCount;
    private long? _anchorId; // the tile a Shift + click picks from

    /// <summary>The tiles in the order they're shown (by group when grouped).</summary>
    private List<CatalogTileVM> Shown() => Grouped ? Groups.SelectMany(g => g.Tiles).ToList() : Tiles.ToList();

    private void UpdateSelection() => SelectedCount = _all.Count(t => t.IsSelected);

    /// <summary>The picked comics, in the order they're shown.</summary>
    public List<CatalogTileVM> SelectedTiles() => Shown().Where(t => t.IsSelected).ToList();

    /// <summary>Ctrl + click: picks or drops one comic.</summary>
    public void ToggleTile(CatalogTileVM t)
    {
        t.IsSelected = !t.IsSelected;
        _anchorId = t.Id;
        UpdateSelection();
    }

    /// <summary>Shift + click: picks every comic shown from the last one clicked to this one.</summary>
    public void SelectRange(CatalogTileVM t)
    {
        var shown = Shown();
        var to = shown.IndexOf(t);
        if (to < 0) return;
        var from = _anchorId is { } a ? shown.FindIndex(x => x.Id == a) : -1;
        if (from < 0) from = to;
        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) shown[i].IsSelected = true;
        _anchorId ??= t.Id;
        UpdateSelection();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var t in Shown()) t.IsSelected = true;
        UpdateSelection();
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var t in _all) t.IsSelected = false;
        _anchorId = null;
        UpdateSelection();
    }

    /// <summary>The selection bar's Mark read / Mark unread: every chapter of the picked comics.</summary>
    public async Task MarkSelected(bool read)
    {
        var picked = SelectedTiles();
        if (picked.Count == 0) return;
        ClearSelection();
        await MarkComics(picked, read);
    }

    /// <summary>The selection bar's Export: copies of the picked comics' chapters, properly named, in a folder picked next.</summary>
    public async Task ExportSelected()
    {
        var picked = SelectedTiles().Where(t => t.ItemCount > 0).ToList();
        if (picked.Count == 0) { Shell.Toast("The picked comics have no chapters yet", "info"); return; }
        await ComicExport.ExportAsync(picked.Select(t => t.Id).ToList());
    }

    /// <summary>
    /// Marks every chapter of these comics read, or unread (they start over). Undo puts each chapter back as it was,
    /// its place in it too.
    /// </summary>
    public async Task MarkComics(IReadOnlyList<CatalogTileVM> tiles, bool read)
    {
        if (tiles.Count == 0) return;
        var ids = tiles.Select(t => t.Id).ToList();
        var before = await Task.Run(() => Lib.Chapters.ForComics(ids));
        var changing = before.Where(c => read ? !c.Finished : c.Finished || c.ReadPage > 0 || c.ReadOffset > 0).ToList();
        var what = tiles.Count == 1 ? $"“{tiles[0].Name}”" : $"{tiles.Count} comics";
        if (changing.Count == 0)
        {
            Shell.Toast(before.Count == 0 ? $"{what}: no chapters yet" : read ? $"{what}: every chapter is read already" : $"{what}: no chapter is read or started", "info");
            return;
        }
        await Task.Run(() => Lib.Chapters.SetFinishedForComics(ids, read));
        await ActivateAsync();
        Shell.Toast($"{what}: {changing.Count} {(changing.Count == 1 ? "chapter" : "chapters")} marked {(read ? "read" : "unread")}", "ok", "Undo", async () =>
        {
            await Task.Run(() => Lib.Chapters.RestoreReading(changing));
            await ActivateAsync();
        });
    }

    // ---- prefs (per profile, kept in profiles.prefs) ---------------------------------------------

    private string P(string key) => Kind switch { "playlist" => "pl." + key, "comic" => "rd." + key, _ => key };

    private void LoadPrefs()
    {
        _loading = true;
        try
        {
            var prefs = Json.Read<Dictionary<string, JsonElement>>(Shell.Profile?.Prefs) ?? [];
            string? S(string k) => prefs.TryGetValue(P(k), out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText() : null;
            TileStyle = S("tile") switch { "wide" or "list" => S("tile")!, "compact" => "list", _ => S("aspect") is "16:9" or "16/9" ? "wide" : "poster" };
            TileSize = S("size") is "sm" or "lg" ? S("size")! : "md";
            Sort = IsComics ? ComicSortOf(S("sort")) : SortOptions.Any(o => o.Value == S("sort")) ? S("sort")! : S("sort") == "type" ? "category" : "recent";
            SortReversed = IsComics && S("reverse") == "true";
            Zoom = int.TryParse(S("zoom"), out var z) ? Math.Clamp(z, 0, ZoomMax) : S("size") switch { "sm" => 3, "lg" => 7, _ => DefaultZoom };
            Reading = S("reading") is "unread" or "reading" or "unstarted" or "finished" ? S("reading")! : "any";
            Grouped = S("grouped") == "true";
            FreezeFilters = S("freeze") == "true";
            FavoritesOnly = S("favorites") == "true";
            MinRating = int.TryParse(S("minRating"), out var r) ? r : 0;
            ClipCount = CountOptions.Any(o => o.Key == S("clips")) ? S("clips")! : "any";
            ImageCount = CountOptions.Any(o => o.Key == S("images")) ? S("images")! : "any";
            ComicState = S("state") is "ongoing" or "completed" or "new" ? S("state")! : "any";
            var cat = S("category");
            if (long.TryParse(cat, out var id)) CategoryId = id;
            else if (!string.IsNullOrEmpty(cat) && Shell.Profile is { } p)
                CategoryId = Lib.Categories.ForProfile(p.Id).FirstOrDefault(g => g.Name.Equals(cat, StringComparison.OrdinalIgnoreCase))?.Id;
        }
        finally { _loading = false; }
    }

    private void SavePrefs()
    {
        if (_loading || Shell.Profile is not { } p) return;
        var prefs = Json.Read<Dictionary<string, object?>>(p.Prefs) ?? [];
        prefs[P("tile")] = TileStyle;
        prefs[P("size")] = TileSize;
        prefs[P("sort")] = Sort;
        prefs[P("grouped")] = Grouped ? "true" : "false";
        prefs[P("favorites")] = FavoritesOnly ? "true" : "false";
        prefs[P("minRating")] = MinRating.ToString();
        prefs[P("clips")] = ClipCount;
        prefs[P("images")] = ImageCount;
        if (IsComics)
        {
            prefs[P("state")] = ComicState;
            prefs[P("reading")] = Reading;
            prefs[P("reverse")] = SortReversed ? "true" : "false";
            prefs[P("zoom")] = Zoom.ToString();
        }
        prefs[P("category")] = CategoryId?.ToString() ?? "";
        p.Prefs = Json.Write(prefs);
        Lib.Profiles.SavePrefs(p.Id, p.Prefs);
    }

    // ---- actions --------------------------------------------------------------------------------

    public void Open(CatalogTileVM t) => Shell.Go(new CatalogVM(t.Id));

    public void ToggleFavorite(CatalogTileVM t)
    {
        t.Favorite = !t.Favorite;
        t.Card.Favorite = t.Favorite;
        Lib.Catalogs.Set(t.Id, "favorite", t.Favorite);
        if (FavoritesOnly) Apply();
    }

    public void Rate(CatalogTileVM t, int rating)
    {
        t.Rating = rating;
        t.Card.Rating = rating;
        Lib.Catalogs.Set(t.Id, "rating", rating);
    }

    [RelayCommand]
    private async Task NewCatalog()
    {
        var cats = Lib.Categories.ForProfile(ProfileId);
        var f = new Form();
        var name = f.Text("Name", "", Kind switch { "playlist" => "My playlist", "comic" => "The series' name", _ => "e.g. Season one, Python basics…" });
        Func<string?>? cat = null;
        if (Kind == "catalog" && cats.Count > 0)
            cat = f.Combo("Category", new[] { ("", "None") }.Concat(cats.Select(c => (c.Id.ToString(), c.Name))), CategoryId is > 0 ? CategoryId.ToString() : "");
        if (!await Dialogs.Show(NewLabel, f.Panel, "Create")) return;
        try
        {
            long? catId = long.TryParse(cat?.Invoke(), out var c) ? c : null;
            var id = Lib.Catalogs.Create(ProfileId, name(), Kind, catId);
            Shell.Go(new CatalogVM(id));
        }
        catch (DuplicateNameException e) { Shell.Toast(e.Message, "error"); }
    }

    public async Task Edit(CatalogTileVM t)
    {
        if (await CatalogEditor.EditAsync(t.Id)) await ActivateAsync();
    }

    public async Task Delete(CatalogTileVM t)
    {
        if (!await Dialogs.Confirm($"Delete “{t.Name}”?", IsComics
                ? ComicTools.DeleteText(t.Id)
                : $"This removes the {Kind} with its {t.ItemCount} clip{(t.ItemCount == 1 ? "" : "s")}, sections, gallery and screenshots from BasicMedia. Your media files are not touched.")) return;
        Lib.Catalogs.Delete(t.Id);
        Shell.Toast($"Deleted “{t.Name}”");
        await ActivateAsync();
    }

    [RelayCommand]
    private async Task ManageCategories()
    {
        if (await CategoryManager.ShowAsync(ProfileId)) await ActivateAsync();
    }

    public void PlayContinue(ClipVM clip) => Player.PlayerWindow.Play([clip], 0, null);

    public void OpenCatalogOf(ClipVM clip) => Shell.Go(new CatalogVM(clip.Clip.CatalogId));

    /// <summary>
    /// Takes clips off Continue watching: these, or every clip of the profile when <paramref name="clips"/> is null.
    /// Resume positions stay, and playing a clip again brings it back. Can be undone.
    /// </summary>
    public async Task HideContinue(IReadOnlyCollection<ClipVM>? clips = null)
    {
        var pid = ProfileId;
        var ids = clips?.Select(c => c.Id).ToList();
        var hidden = await Task.Run(() => Lib.Clips.HideFromContinue(pid, ids));
        if (hidden.Count == 0) return;
        var gone = hidden.ToHashSet();
        foreach (var c in ContinueClips.Where(c => gone.Contains(c.Id)).ToList()) ContinueClips.Remove(c);
        Shell.Toast(clips is null ? "Cleared Continue watching" : "Taken off Continue watching", "ok", "Undo", async () =>
        {
            await Task.Run(() => Lib.Clips.ShowInContinue(hidden));
            await ActivateAsync();
        });
    }

    [RelayCommand]
    private Task ClearContinue() => HideContinue();

    // ---- comics ---------------------------------------------------------------------------------------

    public override void Deactivate()
    {
        Reader.ReaderWindow.Saved -= OnReaderSaved;
        Reader.ChapterChecker.Checked -= OnChecked;
    }

    /// <summary>A comic was looked at for new chapters (or its state set): its tile follows.</summary>
    private void OnChecked(long id)
    {
        if (_all.FirstOrDefault(t => t.Id == id) is not { } t || Lib.Catalogs.Get(id) is not { } c) return;
        t.ComicStatus = c.ComicStatus;
        t.NewChapters = c.NewChapters;
        t.Card.HasSource = !string.IsNullOrWhiteSpace(c.SourceUrl);
        if (ComicState != "any") Apply();
    }

    public void SetComicState(CatalogTileVM t, string? state)
    {
        Lib.Catalogs.SetComicStatus(t.Id, state);
        Reader.ChapterChecker.Notify(t.Id);
    }

    /// <summary>Looks at every ongoing comic's site for new chapters now (only their lists are read).</summary>
    [RelayCommand]
    private async Task LookForNew()
    {
        if (LookingForNew) return;
        LookingForNew = true;
        try
        {
            var (looked, fresh) = await Reader.ChapterChecker.CheckNowAsync();
            if (looked < 0) Shell.Toast("Already looking for new chapters", "info");
            else if (looked == 0) Shell.Toast("No ongoing comic here has a series page to look at", "info");
            else if (fresh == 0) Shell.Toast(looked == 1 ? "Looked at 1 comic's site: nothing new" : $"Looked at {looked} comics' sites: nothing new", "ok");
        }
        finally { LookingForNew = false; }
    }

    /// <summary>Looks at one comic's site for new chapters now.</summary>
    public async Task LookForNew(CatalogTileVM t)
    {
        var (looked, fresh) = await Reader.ChapterChecker.CheckNowAsync([t.Id]);
        if (looked < 0) Shell.Toast("Other comics are being looked at right now: try again in a minute", "info");
        else if (looked > 0 && fresh == 0) Shell.Toast(t.NewChapters > 0 ? $"“{t.Name}”: {t.NewText.ToLowerInvariant()} on its site" : $"“{t.Name}”: nothing new on its site", "ok");
    }

    private bool _reloadQueued;

    /// <summary>A chapter's place changed in the reader: Continue reading and the counts follow (once the burst is over).</summary>
    private async void OnReaderSaved(long comicId)
    {
        if (_reloadQueued) return;
        _reloadQueued = true;
        await Task.Delay(400);
        _reloadQueued = false;
        await ActivateAsync();
    }

    public void ReadContinue(ContinueChapterVM c) => Reader.ReaderWindow.Open(c.ComicId, c.ChapterId);

    public void OpenComicOf(ContinueChapterVM c) => Shell.Go(new CatalogVM(c.ComicId));

    /// <summary>Continue reading on a comic's tile: the chapter to read next.</summary>
    public void ReadComic(CatalogTileVM t) => Reader.ReaderWindow.Open(t.Id);

    /// <summary>Add from a folder: a folder of chapters becomes a comic; a folder of series folders, one comic each.</summary>
    [RelayCommand]
    private async Task AddComicFolder()
    {
        if (ComicTools.PickFolders("Add comics: a series' folder, or a folder of series", multi: false) is not [var dir]) return;
        try
        {
            var id = await ComicTools.ImportFolderAsync(ProfileId, dir);
            if (id is { } one) Shell.Go(new CatalogVM(one));
            else await ActivateAsync();
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"That folder could not be read: {e.Message}", "error");
        }
    }

    /// <summary>A new comic from a web page's chapter list.</summary>
    [RelayCommand]
    private void GetComicFromWeb() => Reader.PullWindow.Open(null);
}
