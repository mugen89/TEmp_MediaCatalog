using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A catalog's page. The page style (general / series / course) changes the clip area's layout.</summary>
public sealed partial class CatalogVM : PageVM
{
    public long Id { get; }
    private bool _opened;
    private bool _loading;

    public CatalogVM(long id)
    {
        Id = id;
        Shots = new ScreenshotsVM(catalogId: id) { Owner = this };
        Shots.Changed += (_, _) => _ = ActivateAsync(); // a cover changed or a screenshot went: the clips show it
    }

    /// <summary>The catalog's screenshots (newest first), for its Screenshots strip.</summary>
    public ScreenshotsVM Shots { get; }

    /// <summary>The Gallery and Screenshots strips' picture height: an index into <see cref="StripSteps"/>.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StripSize), nameof(StripShotWidth))]
    private int _stripZoom = Prefs.Level("catalog.strip.zoom", DefaultStripZoom, StripSteps.Length - 1);
    public static readonly double[] StripSteps = [72, 96, 128, 168, 216, 280];
    public const int DefaultStripZoom = 2;
    public int StripZoomMax => StripSteps.Length - 1;
    public double StripSize => StripSteps[Math.Clamp(StripZoom, 0, StripZoomMax)];
    public double StripShotWidth => Math.Round(StripSize * 16 / 9);
    partial void OnStripZoomChanged(int value) => Prefs.Set("catalog.strip.zoom", value.ToString());

    /// <summary>Whether the Gallery strip shows its pictures (open at first; the choice holds for every catalog).</summary>
    [ObservableProperty] private bool _galleryOpen = Prefs.Flag("catalog.gallery.open", true);
    /// <summary>Whether the Screenshots strip shows its pictures (closed at first; the choice holds for every catalog).</summary>
    [ObservableProperty] private bool _shotsOpen = Prefs.Flag("catalog.shots.open", false);
    partial void OnGalleryOpenChanged(bool value) => Prefs.Set("catalog.gallery.open", value);
    partial void OnShotsOpenChanged(bool value) => Prefs.Set("catalog.shots.open", value);

    /// <summary>The top of the page (backdrop, title, cover and About) stays put while the rest scrolls under it (one choice for every catalog).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FreezeTip))] private bool _freezeTop = Prefs.Flag("catalog.freeze", false);
    partial void OnFreezeTopChanged(bool value) => Prefs.Set("catalog.freeze", value);
    public string FreezeTip => FreezeTop
        ? "Frozen: the top of the page stays while the clips scroll. Click to let it scroll away"
        : "Freeze the top: the title, cover and About stay while the clips scroll under them";

    [RelayCommand]
    private void ToggleGallery() => GalleryOpen = !GalleryOpen;

    [RelayCommand]
    private void ToggleShots() => ShotsOpen = !ShotsOpen;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title), nameof(IsPlaylist), nameof(NavKey), nameof(IsComic), nameof(IsNotComic), nameof(HasSource), nameof(SourceUrl))]
    private Catalog? _catalog;

    public override string NavKey => Catalog?.Kind switch { "playlist" => "playlists", "comic" => "read", _ => "home" };
    public override string Title => Catalog?.Name ?? "";
    public bool IsPlaylist => Catalog?.Kind == "playlist";

    // ---- header -------------------------------------------------------------------------------
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _favorite;
    [ObservableProperty] private int _rating;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(DescriptionLong))] private string? _description;
    [ObservableProperty] private bool _excludeFromRankings;
    [ObservableProperty] private Category? _category;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGeneral), nameof(IsSeries), nameof(IsCourse), nameof(PageStyleLabel), nameof(ShowSizes), nameof(ShowSpotlight), nameof(PrimaryPlayText), nameof(ShowUpNextCard))]
    private string _pageStyle = PageStyles.General;
    [ObservableProperty] private string _styleChoice = "";

    public ObservableCollection<Category> Categories { get; } = [];
    public ObservableCollection<string> Tags { get; } = [];
    /// <summary>The About's short pieces (Born, Country…), shown as a grid of facts.</summary>
    public ObservableCollection<FieldRow> Facts { get; } = [];
    /// <summary>The About's long pieces (Biography…), each a heading with its text.</summary>
    public ObservableCollection<FieldRow> Blocks { get; } = [];
    /// <summary>Every piece in the set's order, for the tile and table views.</summary>
    public ObservableCollection<FieldRow> AllPieces { get; } = [];

    // ---- how the About looks (one choice for every catalog) ----
    public static readonly string[] AboutLayouts = ["tiles", "list", "table"];

    /// <summary>tiles: each piece in its own box, side by side · list: one under another · table: names left, values right.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAboutTiles), nameof(IsAboutList), nameof(IsAboutTable), nameof(ClampPieces))]
    private string _aboutLayout = Prefs.Pick("about.layout", "tiles", AboutLayouts);
    public bool IsAboutTiles => AboutLayout == "tiles";
    public bool IsAboutList => AboutLayout == "list";
    public bool IsAboutTable => AboutLayout == "table";
    partial void OnAboutLayoutChanged(string value) => Prefs.Set("about.layout", value);

    /// <summary>The tiles' smallest width: s, m or l.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(AboutTileWidth))]
    private string _aboutTileSize = Prefs.Pick("about.tile", "m", "s", "m", "l");
    public double AboutTileWidth => AboutTileSize switch { "s" => 160, "l" => 290, _ => 215 };
    partial void OnAboutTileSizeChanged(string value) => Prefs.Set("about.tile", value);

    /// <summary>The About stops level with the cover's bottom (faded), with Show more for the rest.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ClampPieces))]
    private bool _aboutCut = Prefs.Flag("about.cut", true);
    partial void OnAboutCutChanged(bool value) => Prefs.Set("about.cut", value);

    /// <summary>Show more was pressed: the whole About shows (this visit only).</summary>
    [ObservableProperty] private bool _aboutExpanded;

    /// <summary>Long blocks and the description fold on their own: in the list view when the About isn't cut at the cover.</summary>
    public bool ClampPieces => IsAboutList && !AboutCut;
    /// <summary>The About set the catalog shows, as its button says it.</summary>
    [ObservableProperty] private string _aboutSetLabel = "";
    /// <summary>The About has something to show (a description or a piece).</summary>
    [ObservableProperty] private bool _hasAbout;
    /// <summary>The description is long enough to fold ("Show more").</summary>
    public bool DescriptionLong => Description is { } d && (d.Length > 700 || d.Count(ch => ch == '\n') > 8);
    public bool IsGeneral => PageStyle == PageStyles.General;
    public bool IsSeries => PageStyle == PageStyles.Series;
    public bool IsCourse => PageStyle == PageStyles.Course;
    public string PageStyleLabel => PageStyles.Label(PageStyle);
    public IEnumerable<KeyValuePair<string, string>> StyleChoices =>
        new[] { new KeyValuePair<string, string>("", $"Inherit ({PageStyles.Label(_inheritedStyle)})") }
            .Concat(PageStyles.All.Select(s => new KeyValuePair<string, string>(s.Id, s.Label)));
    private string _inheritedStyle = PageStyles.General;

    // ---- hero / cover -------------------------------------------------------------------------
    public string? HeroImage => Catalog?.BackdropPath ?? Catalog?.CoverPath ?? Gallery.FirstOrDefault()?.Path;
    public bool HasHero => HeroImage is not null;
    public BackdropOptions Backdrop => Catalog?.Backdrop ?? new BackdropOptions();
    [ObservableProperty] private double _heroHeight = 168;
    [ObservableProperty] private double _heroOverlay = 0.4;
    [ObservableProperty] private double _heroBlur;
    [ObservableProperty] private double _heroFocusY = 0.5;
    [ObservableProperty] private double _heroFocusX = 0.5;
    [ObservableProperty] private double _heroZoom = 1;
    [ObservableProperty] private bool _heroFit;
    [ObservableProperty] private bool _heroFitBlur;
    [ObservableProperty] private bool _heroMirror;
    [ObservableProperty] private double _heroGradient = 0.65;
    [ObservableProperty] private Brush _heroBack = Brushes.Black;
    [ObservableProperty] private System.Windows.HorizontalAlignment _heroTitleH = System.Windows.HorizontalAlignment.Left;
    [ObservableProperty] private System.Windows.VerticalAlignment _heroTitleV = System.Windows.VerticalAlignment.Bottom;
    [ObservableProperty] private bool _showHeroTitle = true;
    public string? Cover => Catalog?.CoverPath ?? Gallery.FirstOrDefault()?.Path;
    public Brush Fallback => ThemeManager.FallbackGradient(Id);
    public string Initials => ShellVM.Initials(Name);

    // ---- spotlight ----------------------------------------------------------------------------
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowSpotlight))] private ClipVM? _spotlight;
    /// <summary>Series and course pages lead with "up next" instead of a random pick.</summary>
    public bool ShowSpotlight => Spotlight is not null && IsGeneral;
    [ObservableProperty] private bool _spotlightPinned;

    // ---- clips --------------------------------------------------------------------------------
    private List<ClipVM> _all = [];
    private List<Section> _sections = [];
    public IReadOnlyList<ClipVM> All => _all;
    public ObservableCollection<SectionGroup> Groups { get; } = [];
    public ObservableCollection<ClipVM> FlatClips { get; } = [];
    public ObservableCollection<SectionGroup> Seasons { get; } = [];
    [ObservableProperty] private SectionGroup? _season;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PrimaryPlayText), nameof(ShowUpNextCard))] private ClipVM? _nextUp;

    /// <summary>Series pages show the next episode in the overview, next to the description.</summary>
    public bool ShowUpNextCard => IsSeries && NextUp is not null;

    [ObservableProperty] private string _clipSearch = "";
    [ObservableProperty] private bool _hideWatched;
    [ObservableProperty] private string _clipSort = "position";
    [ObservableProperty] private bool _sortReverse;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsClipGrid), nameof(IsClipList), nameof(ShowSizes))] private string _clipView = "grid";
    /// <summary>"S1 · E3" (series) or "Module 2 · Lesson 3" (course) for the next-up clip.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PrimaryPlayText))] private string _nextUpTag = "";

    /// <summary>The header's main button: series and courses continue where you are; general pages play from the top.</summary>
    public string PrimaryPlayText => IsComic ? ComicPlayText : IsGeneral || NextUp is null ? "Play" : IsCourse ? "Continue" : $"Play {NextUpTag}";

    [RelayCommand]
    private void PrimaryPlay()
    {
        if (IsComic) { Read(); return; }
        if (!IsGeneral && NextUp is not null) PlayNext();
        else PlayAll();
    }
    public bool ShowSizes => IsGeneral && IsClipGrid;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ClipWidth), nameof(ClipThumbHeight))] private string _clipSize = "md";
    [ObservableProperty] private bool _selectMode;
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private int _watchedCount;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";

    public bool IsClipGrid => ClipView != "list";
    public bool IsClipList => ClipView == "list";
    public double ClipWidth => ClipSize switch { "sm" => 160, "lg" => 280, "xl" => 360, "xxl" => 460, _ => 210 };
    public double ClipThumbHeight => Math.Round(ClipWidth * 9 / 16);

    public static readonly (string Value, string Label)[] ClipSortOptions =
        [("position", "Manual order"), ("name", "Name A–Z"), ("rating", "Rating"), ("elo", "Rank (ELO)"), ("unwatched", "Unwatched first"), ("favorite", "Favorites first"), ("added", "Recently added"), ("duration", "Duration")];
    public IEnumerable<KeyValuePair<string, string>> ClipSortChoices => ClipSortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));
    public static readonly (string Value, string Label)[] SizeOptions = [("sm", "Small"), ("md", "Medium"), ("lg", "Large"), ("xl", "X-Large"), ("xxl", "XX-Large")];
    public IEnumerable<KeyValuePair<string, string>> SizeChoices => SizeOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    // ---- gallery / journal / tags -----------------------------------------------------------------
    public ObservableCollection<GalleryImage> Gallery { get; } = [];
    public ObservableCollection<JournalEntry> Journal { get; } = [];
    [ObservableProperty] private string _journalText = "";
    [ObservableProperty] private string _newSection = "";

    /// <summary>The profile's tags, the most used first: what the tag boxes suggest.</summary>
    [ObservableProperty] private IReadOnlyList<TagUse> _tagSuggestions = [];
    /// <summary>The clips' tags as filter chips over the clips (each with how many clips carry it).</summary>
    public ObservableCollection<ChipVM> ClipTagChips { get; } = [];
    private readonly HashSet<string> _tagFilter = new(StringComparer.OrdinalIgnoreCase);
    public bool HasClipTags => ClipTagChips.Count > 0;
    public bool HasTagFilter => _tagFilter.Count > 0;

    public override async Task ActivateAsync()
    {
        _loading = true;
        if (!_opened) { Lib.Catalogs.Open(Id); _opened = true; }
        var id = Id;
        var data = await Task.Run(() =>
        {
            var cat = Lib.Catalogs.Get(id);
            if (cat is null) return default;
            var clips = Lib.Clips.ForCatalog(id);
            var missing = clips.Where(c => !c.IsWeb && c.Path is not null && !File.Exists(c.Path)).Select(c => c.Id).ToHashSet();
            var shots = Lib.Clips.CatalogScreenshots(id).GroupBy(s => s.ItemId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderBy(s => s.T).Select(s => s.Path).ToList());
            return (cat, clips, missing, Lib.Catalogs.Sections(id), Lib.Catalogs.Gallery(id), Lib.Catalogs.Journal(id),
                Lib.Catalogs.TagsOf(id), Lib.Categories.ForProfile(cat.ProfileId), Lib.Catalogs.EffectivePageStyle(id), shots,
                Lib.Catalogs.TagUse(cat.ProfileId));
        });
        if (data.cat is null) { Shell.Toast("This catalog no longer exists.", "error"); Shell.BackCommand.Execute(null); return; }

        Catalog = data.cat;
        Name = data.cat.Name;
        Favorite = data.cat.Favorite;
        Rating = data.cat.Rating;
        Description = data.cat.Description;
        ExcludeFromRankings = data.cat.ExcludeFromRankings;
        Categories.Clear();
        foreach (var g in data.Item8) Categories.Add(g);
        Category = Categories.FirstOrDefault(g => g.Id == data.cat.CategoryId);
        _inheritedStyle = PageStyles.Normalize(Category?.PageStyle ?? Shell.Profile?.PageStyle);
        PageStyle = data.Item9;
        StyleChoice = data.cat.PageStyle ?? "";
        OnPropertyChanged(nameof(StyleChoices));

        Tags.Clear();
        foreach (var t in data.Item7) Tags.Add(t);
        TagSuggestions = data.Item11;
        Gallery.Clear();
        foreach (var g in data.Item5) Gallery.Add(g);
        Journal.Clear();
        foreach (var j in data.Item6) Journal.Add(j);
        BuildAbout();

        SaveBackdropPreview(data.cat.Backdrop);

        var view = Json.Read<Dictionary<string, System.Text.Json.JsonElement>>(data.cat.ViewPrefs) ?? [];
        string? V(string k) => view.TryGetValue(k, out var e) ? e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : e.GetRawText() : null;
        ClipView = V("view") == "list" ? "list" : "grid";
        ClipSize = SizeOptions.Any(o => o.Value == V("size")) ? V("size")! : "md";
        ClipSort = ClipSortOptions.Any(o => o.Value == V("sort")) ? V("sort")! : "position";
        SortReverse = V("sortRev") == "true";
        HideWatched = V("hideWatched") == "true";

        _sections = data.Item4;
        _all = data.clips.Select(c => new ClipVM(c) { IsMissing = data.missing.Contains(c.Id), ShotPaths = data.shots.GetValueOrDefault(c.Id) ?? [] }).ToList();
        BuildTagChips();
        _loading = false;
        Rebuild();
        PickSpotlight(keep: true);
        NotifyHero();
        _ = Shots.ReloadAsync();
        if (IsComic)
        {
            Reader.ReaderWindow.Saved -= OnReaderSaved;
            Reader.ReaderWindow.Saved += OnReaderSaved;
            await LoadChaptersAsync();
        }
    }

    [RelayCommand]
    private void CopyName() => LinkActions.Copy(Name, "Name copied");

    [RelayCommand]
    public async Task Rename()
    {
        var n = (await Dialogs.Prompt(IsPlaylist ? "Rename playlist" : "Rename catalog", "Name", Name, "Rename") ?? "").Trim();
        if (n.Length == 0 || n == Name) return;
        try { Lib.Catalogs.Rename(Id, n); }
        catch (DuplicateNameException e) { Shell.Toast(e.Message, "error"); return; }
        await ActivateAsync();
        Shell.Toast("Renamed", "ok");
    }

    private void NotifyHero()
    {
        OnPropertyChanged(nameof(HeroImage));
        OnPropertyChanged(nameof(HasHero));
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(Backdrop));
        OnPropertyChanged(nameof(Initials));
    }

    // ---- about: description and pieces ----------------------------------------------------------------

    private EffectiveFields? _aboutSet;

    private void BuildAbout()
    {
        Facts.Clear();
        Blocks.Clear();
        AllPieces.Clear();
        if (Catalog is null) return;
        var values = Catalog.FieldValues;
        _aboutSet = Lib.FieldSets.Effective(Catalog);
        var pieces = Lib.FieldSets.Pieces(Catalog, _aboutSet);
        foreach (var (d, own) in pieces)
        {
            var v = values.GetValueOrDefault(d.Key) ?? "";
            if (v.Trim().Length == 0 && d.HideEmpty) continue;
            var row = new FieldRow(d.Key, string.IsNullOrWhiteSpace(d.Label) ? d.Key : d.Label, v, d.Type, d.IsBlock, own);
            (row.Wide ? Blocks : Facts).Add(row);
            AllPieces.Add(row);
        }
        // values without a piece: typed under another set, or before pieces had kinds
        var known = Lib.FieldSets.KnownLabels(Catalog.ProfileId);
        foreach (var (k, v) in values)
        {
            if (string.IsNullOrWhiteSpace(v) || pieces.Any(p => p.Def.Key.Equals(k, StringComparison.OrdinalIgnoreCase))) continue;
            var row = new FieldRow(k, known.GetValueOrDefault(k) ?? k, v, "text", v.Length > 160, Loose: true);
            (row.Wide ? Blocks : Facts).Add(row);
            AllPieces.Add(row);
        }
        AboutSetLabel = _aboutSet.Source switch
        {
            "set" => _aboutSet.Set!.Name,
            "default" => _aboutSet.Set!.Name,
            "category" => "The category's pieces",
            _ => Facts.Count + Blocks.Count > 0 ? "Own pieces" : "Choose a set",
        };
        HasAbout = Facts.Count + Blocks.Count > 0 || !string.IsNullOrWhiteSpace(Description);
    }

    /// <summary>Show another set's pieces (null: the automatic one: the category's, else the profile's default).</summary>
    public void UseSet(long? id)
    {
        if (Catalog is null || id == Catalog.FieldSetId) return;
        Lib.Catalogs.Set(Id, "field_set_id", id);
        Catalog.FieldSetId = id;
        BuildAbout();
    }

    /// <summary>What the automatic choice gives this catalog now (for the set menu).</summary>
    public string AutoSetLabel()
    {
        if (Catalog is null) return "none";
        var auto = Lib.FieldSets.Effective(new Catalog { ProfileId = Catalog.ProfileId, CategoryId = Catalog.CategoryId });
        return auto.Source switch { "category" => "the category's pieces", "default" => $"the default, {auto.Set!.Name}", _ => "no set" };
    }

    [RelayCommand]
    private async Task ManageFieldSets()
    {
        if (Catalog is null) return;
        if (await FieldSetManager.ShowAsync(Catalog.ProfileId)) await ActivateAsync();
    }

    /// <summary>Make a set of the catalog's pieces now (its set's and its own), to use for other catalogs.</summary>
    [RelayCommand]
    private async Task SaveAsSet()
    {
        if (await AboutEditor.SaveAsSetAsync(Id)) await ActivateAsync();
    }

    [RelayCommand]
    private async Task AddPiece()
    {
        if (await AboutEditor.AddPieceAsync(Id)) await ActivateAsync();
    }

    [RelayCommand]
    private async Task ArrangePieces()
    {
        if (await AboutEditor.ArrangeAsync(Id)) await ActivateAsync();
    }

    [RelayCommand]
    private async Task SplitDescription()
    {
        if (await AboutEditor.SplitAsync(Id, async () => await ActivateAsync())) await ActivateAsync();
    }

    /// <summary>Whether the description has "Label: value" lines or "Heading:" sections to make pieces of.</summary>
    public bool CanSplit => AboutSplitter.Parse(Description).Pieces.Count > 0;

    /// <summary>Take one of the catalog's own pieces away (its value goes with it).</summary>
    public async Task RemovePiece(FieldRow r)
    {
        if (await AboutEditor.RemovePieceAsync(Id, r.Key)) await ActivateAsync();
    }

    [RelayCommand]
    private static void OpenFieldLink(FieldRow? r)
    {
        if (r?.IsUrl == true) LinkActions.OpenExternal(r.Value);
    }

    [RelayCommand]
    private static void CopyField(FieldRow? r)
    {
        if (r is not null) LinkActions.Copy(r.Value, $"{r.Label} copied");
    }

    // ---- clip list building -------------------------------------------------------------------

    partial void OnClipSearchChanged(string value) => Rebuild();
    partial void OnHideWatchedChanged(bool value) { Rebuild(); SaveView(); }
    partial void OnClipSortChanged(string value) { Rebuild(); SaveView(); }
    partial void OnSortReverseChanged(bool value) { Rebuild(); SaveView(); }
    partial void OnClipViewChanged(string value) => SaveView();
    partial void OnClipSizeChanged(string value) => SaveView();
    partial void OnSelectModeChanged(bool value)
    {
        if (!value) foreach (var c in _all) c.IsSelected = false;
        UpdateSelection();
    }

    private IEnumerable<ClipVM> Sorted(IEnumerable<ClipVM> clips)
    {
        IEnumerable<ClipVM> q = ClipSort switch
        {
            "name" => clips.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase),
            "rating" => clips.OrderByDescending(c => c.Rating).ThenBy(c => c.Clip.Position),
            "elo" => clips.OrderByDescending(c => c.Clip.Elo),
            "unwatched" => clips.OrderBy(c => c.Watched).ThenBy(c => c.Clip.Position),
            "favorite" => clips.OrderByDescending(c => c.Favorite).ThenBy(c => c.Clip.Position),
            "added" => clips.OrderByDescending(c => c.Clip.AddedAt ?? ""),
            "duration" => clips.OrderByDescending(c => c.Clip.EffectiveDuration),
            _ => clips.OrderBy(c => c.Clip.Position).ThenBy(c => c.Id),
        };
        return SortReverse ? q.Reverse() : q;
    }

    public void Rebuild()
    {
        if (_loading) return;
        var s = ClipSearch.Trim();
        bool Visible(ClipVM c) =>
            (!HideWatched || !c.Watched) &&
            (_tagFilter.Count == 0 || _tagFilter.All(t => c.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))) &&
            (s.Length == 0 || c.Title.Contains(s, StringComparison.CurrentCultureIgnoreCase) || (c.Note?.Contains(s, StringComparison.CurrentCultureIgnoreCase) ?? false)
                           || c.Tags.Any(t => t.Contains(s, StringComparison.CurrentCultureIgnoreCase)));

        var selectedSeason = Season?.Id;
        Groups.Clear();
        Seasons.Clear();
        var hasSections = _sections.Count > 0;
        var index = 0;
        foreach (var sec in _sections)
        {
            var g = new SectionGroup(sec, ++index) { ShowHeader = true };
            var n = 0;
            foreach (var c in Sorted(_all.Where(c => c.SectionId == sec.Id)))
            {
                c.Number = ++n;
                if (Visible(c)) g.Clips.Add(c);
            }
            Groups.Add(g);
            Seasons.Add(g);
        }
        var known = _sections.Select(x => x.Id).ToHashSet();
        var loose = new SectionGroup(null, 0) { ShowHeader = hasSections };
        var m = 0;
        foreach (var c in Sorted(_all.Where(c => c.SectionId is not long sid || !known.Contains(sid))))
        {
            c.Number = ++m;
            if (Visible(c)) loose.Clips.Add(c);
        }
        if (loose.Clips.Count > 0 || !hasSections) Groups.Insert(hasSections ? Groups.Count : 0, loose);
        if (loose.Count > 0 && hasSections) Seasons.Add(loose);
        if (!hasSections) Seasons.Add(loose);

        FlatClips.Clear();
        foreach (var g in Groups) foreach (var c in g.Clips) FlatClips.Add(c);

        Season = Seasons.FirstOrDefault(x => x.Id == selectedSeason) ?? Seasons.FirstOrDefault(x => x.Clips.Any(c => !c.Watched)) ?? Seasons.FirstOrDefault();
        Recount();
    }

    private void Recount()
    {
        if (IsComic) { RecountChapters(); return; }
        var total = _all.Count;
        WatchedCount = _all.Count(c => c.Watched);
        Progress = total == 0 ? 0 : (double)WatchedCount / total;
        ProgressText = $"{WatchedCount} of {total} watched · {Progress:P0}";
        var shown = Groups.Sum(g => g.Clips.Count);
        CountText = shown == total ? $"{total} item{(total == 1 ? "" : "s")}" : $"{shown} of {total} items";
        foreach (var g in Groups) g.Recount();
        // Next up: first unwatched clip in manual order (resume one in progress first).
        var ordered = _sections.SelectMany(sec => _all.Where(c => c.SectionId == sec.Id).OrderBy(c => c.Clip.Position))
            .Concat(_all.Where(c => c.SectionId is null || !_sections.Any(x => x.Id == c.SectionId)).OrderBy(c => c.Clip.Position)).ToList();
        var next = ordered.FirstOrDefault(c => c.HasProgress) ?? ordered.FirstOrDefault(c => !c.Watched);
        foreach (var c in _all) c.IsNext = ReferenceEquals(c, next);
        NextUp = next;
        if (next is null) NextUpTag = "";
        else
        {
            var si = _sections.FindIndex(s => s.Id == next.SectionId);
            var n = _all.Where(c => c.SectionId == next.SectionId || (si < 0 && (c.SectionId is null || _sections.All(s => s.Id != c.SectionId))))
                        .OrderBy(c => c.Clip.Position).ThenBy(c => c.Id).ToList().IndexOf(next) + 1;
            NextUpTag = IsCourse
                ? (si >= 0 ? $"Module {si + 1} · Lesson {n}" : $"Lesson {n}")
                : (si >= 0 ? $"S{si + 1} · E{n}" : $"Episode {n}");
        }
        UpdateSelection();
    }

    private void SaveView()
    {
        if (_loading || Catalog is null) return;
        var prefs = new Dictionary<string, object?>
        {
            ["view"] = ClipView, ["size"] = ClipSize, ["sort"] = ClipSort, ["sortRev"] = SortReverse ? "true" : "false", ["hideWatched"] = HideWatched ? "true" : "false",
        };
        Catalog.ViewPrefs = Json.Write(prefs);
        Lib.Catalogs.Set(Id, "view_prefs", Catalog.ViewPrefs);
    }

    public void UpdateSelection() => SelectedCount = _all.Count(c => c.IsSelected);
    private List<ClipVM> Selected() => _all.Where(c => c.IsSelected).ToList();
    public List<ClipVM> VisibleOrder() => IsSeries && Season is not null ? Season.Clips.ToList() : FlatClips.ToList();

    // ---- spotlight ----------------------------------------------------------------------------

    private void PickSpotlight(bool keep)
    {
        if (Catalog?.SpotlightItemId is long sid && _all.FirstOrDefault(c => c.Id == sid) is { } pinned)
        {
            Spotlight = pinned; SpotlightPinned = true; return;
        }
        SpotlightPinned = false;
        if (keep && Spotlight is not null && _all.Contains(Spotlight)) return;
        var pool = _all.Where(c => !c.Watched).ToList();
        if (pool.Count == 0) pool = _all;
        Spotlight = pool.Count == 0 ? null : pool[Random.Shared.Next(pool.Count)];
    }

    [RelayCommand] private void RerollSpotlight() { if (!SpotlightPinned) PickSpotlight(keep: false); }

    [RelayCommand]
    private void PinSpotlight()
    {
        if (Spotlight is null || Catalog is null) return;
        var pin = !SpotlightPinned;
        Catalog.SpotlightItemId = pin ? Spotlight.Id : null;
        Lib.Catalogs.Set(Id, "spotlight_item_id", Catalog.SpotlightItemId);
        SpotlightPinned = pin;
    }

    public void SetSpotlight(ClipVM c)
    {
        if (Catalog is null) return;
        Catalog.SpotlightItemId = c.Id;
        Lib.Catalogs.Set(Id, "spotlight_item_id", c.Id);
        Spotlight = c;
        SpotlightPinned = true;
        Shell.Toast("Pinned as spotlight");
    }

    // ---- playback -----------------------------------------------------------------------------

    /// <summary>Play <paramref name="c"/> with the rest of the page queued after it; <paramref name="at"/> (seconds) starts it there.</summary>
    public void Play(ClipVM c, double? at = null)
    {
        var queue = VisibleOrder();
        var i = queue.IndexOf(c);
        if (i < 0) { queue = [c]; i = 0; }
        PlayerWindow.Play(queue, i, this, at);
    }

    [RelayCommand]
    private void PlayAll()
    {
        var q = VisibleOrder();
        if (q.Count == 0) return;
        var start = q.FindIndex(c => c.IsNext);
        PlayerWindow.Play(q, Math.Max(0, start), this);
    }

    [RelayCommand]
    private void Shuffle()
    {
        var q = VisibleOrder().OrderBy(_ => Random.Shared.Next()).ToList();
        if (q.Count > 0) PlayerWindow.Play(q, 0, this);
    }

    /// <summary>Several clips at once (what the page shows), side by side.</summary>
    [RelayCommand]
    private void PlayTogether() => GridWindow.Open(VisibleOrder(), this);

    /// <summary>The selected clips, in the page's order, as a new run in the player.</summary>
    public void PlaySelected()
    {
        var picked = Selected();
        if (picked.Count > 0) PlayerWindow.Play(VisibleOrder().Where(picked.Contains).ToList() is { Count: > 0 } q ? q : picked, 0, this);
    }

    /// <summary>The selected clips at once, side by side (one selected: it comes first, then the page's other clips).</summary>
    public void PlaySelectedTogether()
    {
        var picked = Selected();
        var list = picked.Count >= 2 ? picked : picked.Concat(VisibleOrder().Except(picked)).ToList();
        GridWindow.Open(list, this);
    }

    [RelayCommand] private void PlayNext() { if (NextUp is not null) Play(NextUp); }
    [RelayCommand] private void PlaySpotlight() { if (Spotlight is not null) Play(Spotlight); }

    /// <summary>Called by the player after it saved progress / watched state.</summary>
    public void ClipChanged(long clipId)
    {
        var vm = _all.FirstOrDefault(c => c.Id == clipId);
        if (vm is null) return;
        if (Lib.Clips.Get(clipId) is { } fresh) vm.Reload(fresh);
        Recount();
        _ = Shots.ReloadAsync(); // the player may have taken a screenshot
    }

    // ---- catalog edits ------------------------------------------------------------------------

    [RelayCommand]
    private void ToggleFavorite()
    {
        Favorite = !Favorite;
        Lib.Catalogs.Set(Id, "favorite", Favorite);
    }

    public void SetRating(int value)
    {
        Rating = value;
        Lib.Catalogs.Set(Id, "rating", value);
    }

    partial void OnExcludeFromRankingsChanged(bool value)
    {
        if (!_loading && Catalog is not null) Lib.Catalogs.Set(Id, "exclude_from_rankings", value);
    }

    partial void OnCategoryChanged(Category? value)
    {
        if (_loading || Catalog is null) return;
        Catalog.CategoryId = value?.Id;
        Lib.Catalogs.Set(Id, "category_id", value?.Id);
        _inheritedStyle = PageStyles.Normalize(value?.PageStyle ?? Shell.Profile?.PageStyle);
        OnPropertyChanged(nameof(StyleChoices));
        PageStyle = Lib.Catalogs.EffectivePageStyle(Id);
        BuildAbout();
    }

    partial void OnStyleChoiceChanged(string value)
    {
        if (_loading || Catalog is null) return;
        Catalog.PageStyle = string.IsNullOrEmpty(value) ? null : value;
        Lib.Catalogs.Set(Id, "page_style", Catalog.PageStyle);
        PageStyle = Lib.Catalogs.EffectivePageStyle(Id);
        Rebuild();
    }

    [RelayCommand]
    private async Task Edit()
    {
        if (await CatalogEditor.EditAsync(Id)) await ActivateAsync();
    }

    [RelayCommand]
    private async Task EditDescription()
    {
        var text = await Dialogs.Prompt("Description", "Description", Description, multiline: true);
        if (text is null) return;
        Description = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        Lib.Catalogs.Set(Id, "description", Description);
        HasAbout = Facts.Count + Blocks.Count > 0 || !string.IsNullOrWhiteSpace(Description);
    }

    [RelayCommand]
    private async Task EditFields()
    {
        if (await AboutEditor.EditAsync(Id)) await ActivateAsync();
    }

    [RelayCommand]
    private async Task EditBackdrop()
    {
        if (await CatalogEditor.EditBackdropAsync(this)) await ActivateAsync();
    }

    public void SaveBackdropPreview(BackdropOptions o)
    {
        HeroHeight = o.HeightPx;
        HeroOverlay = o.Overlay / 100.0;
        HeroBlur = o.Blur;
        HeroFocusY = o.PosY / 100.0;
        HeroFocusX = o.PosX / 100.0;
        HeroZoom = Math.Max(0.1, o.Zoom / 100.0);
        HeroFit = o.Fit == "fit";
        HeroFitBlur = HeroFit && o.FitBack != "color";
        HeroMirror = o.Mirror;
        HeroGradient = Math.Clamp(o.Gradient, 0, 100) / 100.0;
        HeroTitleH = o.TitleAlign switch { "center" => System.Windows.HorizontalAlignment.Center, "right" => System.Windows.HorizontalAlignment.Right, _ => System.Windows.HorizontalAlignment.Left };
        HeroTitleV = o.TitleV switch { "center" => System.Windows.VerticalAlignment.Center, "top" => System.Windows.VerticalAlignment.Top, _ => System.Windows.VerticalAlignment.Bottom };
        Brush back = Brushes.Black;
        if (HeroFit && o.FitBack == "color")
            try { back = (Brush)new BrushConverter().ConvertFromString(o.BackColor)!; back.Freeze(); } catch { back = Brushes.Black; }
        HeroBack = back;
        ShowHeroTitle = o.ShowTitle;
    }

    // ---- tags: the catalog's own, and its clips' --------------------------------------------------------

    /// <summary>The catalog's tags as its Tags box left them.</summary>
    public void SaveTags()
    {
        Lib.Catalogs.SetTags(Id, Tags);
        _ = RefreshTagSuggestions();
    }

    private async Task RefreshTagSuggestions()
    {
        if (Catalog?.ProfileId is not long pid) return;
        TagSuggestions = await Task.Run(() => Lib.Catalogs.TagUse(pid));
    }

    /// <summary>The filter chips: every tag of the catalog's clips, the most used first. A filter on a tag no clip has any more goes.</summary>
    private void BuildTagChips()
    {
        var counts = _all.SelectMany(c => c.Tags.Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.First(), Count: g.Count()))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _tagFilter.RemoveWhere(t => !counts.Any(x => x.Name.Equals(t, StringComparison.OrdinalIgnoreCase)));
        ClipTagChips.Clear();
        foreach (var (name, count) in counts) ClipTagChips.Add(new ChipVM { Label = name, Count = count, IsChecked = _tagFilter.Contains(name) });
        OnPropertyChanged(nameof(HasClipTags));
        OnPropertyChanged(nameof(HasTagFilter));
    }

    [RelayCommand]
    private void ToggleClipTag(ChipVM chip)
    {
        if (!_tagFilter.Remove(chip.Label)) _tagFilter.Add(chip.Label);
        chip.IsChecked = _tagFilter.Contains(chip.Label);
        OnPropertyChanged(nameof(HasTagFilter));
        Rebuild();
    }

    [RelayCommand]
    public void ClearTagFilter()
    {
        _tagFilter.Clear();
        foreach (var c in ClipTagChips) c.IsChecked = false;
        OnPropertyChanged(nameof(HasTagFilter));
        Rebuild();
    }

    /// <summary>A tag clicked on a clip: only the clips with it; clicked again while it's the only one, all of them. How many show (0: all again).</summary>
    public int ShowTag(string tag)
    {
        var only = _tagFilter.Count == 1 && _tagFilter.Contains(tag);
        _tagFilter.Clear();
        if (!only) _tagFilter.Add(tag);
        foreach (var c in ClipTagChips) c.IsChecked = _tagFilter.Contains(c.Label);
        OnPropertyChanged(nameof(HasTagFilter));
        Rebuild();
        return only ? 0 : FlatClips.Count;
    }

    /// <summary>The clips' tags were changed: their chips, the filter and the suggestions follow.</summary>
    private void TagsChanged()
    {
        BuildTagChips();
        Rebuild();
        _ = RefreshTagSuggestions();
    }

    /// <summary>Tags added to every clip given (asked for in a dialog), with an Undo.</summary>
    public async Task TagClips(IReadOnlyCollection<ClipVM> clips)
    {
        if (clips.Count == 0) return;
        var box = new TagBox { Suggestions = TagSuggestions, AlwaysSuggest = true, MaxSuggestions = 16, Placeholder = "Type a tag, or pick one below" };
        box.Loaded += (_, _) => box.FocusInput();
        var f = new Form();
        f.Add(null, box);
        f.Note("Enter or a comma adds a tag to the list; Add puts them all on the clips. Tags the clips have already stay.");
        var what = clips.Count == 1 ? $"“{clips.First().Title}”" : $"{clips.Count} clips";
        if (!await Dialogs.Show($"Tag {what}", f.Panel, "Add", width: 520)) return;
        var add = box.Value();
        if (add.Count == 0) return;
        var before = clips.ToDictionary(c => c.Id, c => c.Tags.ToList());
        var changed = 0;
        foreach (var c in clips)
        {
            var next = c.Tags.Concat(add.Where(t => !c.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))).ToList();
            if (next.Count == c.Tags.Count) continue;
            Lib.Clips.Patch(c.Id, new ClipPatch { Tags = next });
            if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
            changed++;
        }
        TagsChanged();
        var tagsText = string.Join(", ", add.Select(t => $"“{t}”"));
        if (changed == 0) { Shell.Toast($"Every clip had {tagsText} already"); return; }
        Shell.Toast($"Tagged {(changed == 1 ? "1 clip" : $"{changed} clips")} {tagsText}", "ok", "Undo", () => { RestoreTags(clips, before); return Task.CompletedTask; });
    }

    /// <summary>A tag taken off every clip given, with an Undo.</summary>
    public void UntagClips(IReadOnlyCollection<ClipVM> clips, string tag)
    {
        var before = clips.ToDictionary(c => c.Id, c => c.Tags.ToList());
        var changed = 0;
        foreach (var c in clips)
        {
            var next = c.Tags.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList();
            if (next.Count == c.Tags.Count) continue;
            Lib.Clips.Patch(c.Id, new ClipPatch { Tags = next });
            if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
            changed++;
        }
        TagsChanged();
        if (changed > 0)
            Shell.Toast($"“{tag}” taken off {(changed == 1 ? "1 clip" : $"{changed} clips")}", "ok", "Undo", () => { RestoreTags(clips, before); return Task.CompletedTask; });
    }

    private void RestoreTags(IReadOnlyCollection<ClipVM> clips, Dictionary<long, List<string>> before)
    {
        foreach (var c in clips)
        {
            if (!before.TryGetValue(c.Id, out var tags)) continue;
            Lib.Clips.Patch(c.Id, new ClipPatch { Tags = tags });
            if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        }
        TagsChanged();
    }

    public void SetCover(string? rel)
    {
        if (Catalog is null) return;
        Catalog.CoverPath = rel;
        Lib.Catalogs.Set(Id, "cover_path", rel);
        NotifyHero();
    }

    /// <summary>Crop, rotate or mirror the picture the backdrop shows (the backdrop, else the cover, else the first gallery picture).</summary>
    public async Task EditHeroImageAsync()
    {
        if (HeroImage is not { } rel) { Shell.Toast("Choose a backdrop image first"); return; }
        var newRel = await Controls.ImageEditor.EditAsync(rel);
        if (newRel is null) return;
        if (Catalog is { } c)
        {
            if (c.BackdropPath == rel) c.BackdropPath = newRel;
            if (c.CoverPath == rel) c.CoverPath = newRel;
        }
        var g = Gallery.FirstOrDefault(x => x.Path == rel);
        if (g is not null) g.Path = newRel;
        NotifyHero();
    }

    public void SetBackdrop(string? rel)
    {
        if (Catalog is null) return;
        Catalog.BackdropPath = rel;
        Lib.Catalogs.Set(Id, "backdrop_path", rel);
        NotifyHero();
    }

    /// <summary>Pick image files, copy them into the gallery and return them.</summary>
    // ---- drag and drop ----------------------------------------------------------------------------

    /// <summary>Image files dropped from Explorer: into the gallery; with <paramref name="useAs"/> "cover" or "backdrop" the first one becomes that.</summary>
    public void DropImages(IReadOnlyList<string> files, string? useAs = null)
    {
        var added = Lib.Catalogs.AddImages(Id, files);
        foreach (var g in added) Gallery.Add(g);
        if (added.Count > 0 && useAs == "cover") SetCover(added[0].Path);
        else if (added.Count > 0 && useAs == "backdrop") SetBackdrop(added[0].Path);
        NotifyHero();
        Shell.Toast(useAs is null ? $"Added {LinkActions.Count(added.Count, "picture", "pictures")} to the gallery" : $"New {useAs} set", "ok");
    }

    /// <summary>Media files dropped from Explorer: new clips, in <paramref name="section"/> (or the current season of a series).</summary>
    public async Task DropMediaAsync(IReadOnlyList<string> files, SectionGroup? section)
    {
        var sid = section?.Section?.Id ?? (IsSeries ? Season?.Section?.Id : null);
        var n = Lib.Clips.AddFiles(Id, files, sid);
        await ActivateAsync();
        Shell.Toast(section?.Section is { } s ? $"Added {LinkActions.Count(n, "file", "files")} to “{s.Name}”" : $"Added {LinkActions.Count(n, "file", "files")}", "ok");
    }

    /// <summary>A file dropped on a file clip: the clip now plays that file (undo from the toast).</summary>
    public async Task RelinkAsync(ClipVM clip, string file)
    {
        var old = Lib.Clips.Relink(clip.Id, file);
        await ActivateAsync();
        Shell.Toast($"“{clip.Title}” now plays {Path.GetFileName(file)}", "ok", "Undo", async () =>
        {
            if (old is not null) Lib.Clips.Relink(clip.Id, old);
            await ActivateAsync();
        });
    }

    /// <summary>
    /// Clips dragged onto another clip: they go just before it, into its section. Positions only change in Manual
    /// order (other sorts just move them to the section).
    /// </summary>
    public void DropClips(IReadOnlyList<ClipVM> moving, ClipVM? before, SectionGroup? section)
    {
        if (moving.Count == 0) return;
        var target = before?.SectionId ?? section?.Section?.Id;
        var toSection = before is not null || section is not null;
        if (toSection && moving.Any(c => c.SectionId != target))
            Lib.Clips.Bulk(moving.Select(c => c.Id).ToList(), new ClipPatch { SetSection = true, SectionId = target });
        if (before is not null && ClipSort == "position" && !moving.Contains(before))
        {
            var ordered = _all.OrderBy(x => x.Clip.Position).ThenBy(x => x.Id).Where(x => !moving.Contains(x)).ToList();
            var at = ordered.IndexOf(before);
            ordered.InsertRange(at < 0 ? ordered.Count : at, moving.OrderBy(x => x.Clip.Position));
            Lib.Clips.Reorder(Id, ordered.Select(x => x.Id).ToList());
        }
        else if (before is not null && ClipSort != "position")
            Shell.Toast("Switch the sort to Manual order to place clips by dragging");
        _ = ActivateAsync();
    }

    /// <summary>A section dragged onto another: it goes just before it.</summary>
    public async Task DropSection(SectionGroup moving, SectionGroup before)
    {
        if (moving.Section is null || before.Section is null || moving == before) return;
        var ids = _sections.Select(s => s.Id).Where(x => x != moving.Section.Id).ToList();
        var at = ids.IndexOf(before.Section.Id);
        ids.Insert(at < 0 ? ids.Count : at, moving.Section.Id);
        Lib.Catalogs.ReorderSections(ids);
        await ActivateAsync();
    }

    public List<GalleryImage> PickImages(bool multi = true)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add images", Multiselect = multi,
            Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.gif;*.bmp;*.jfif;*.avif|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return [];
        var added = Lib.Catalogs.AddImages(Id, dlg.FileNames);
        foreach (var g in added) Gallery.Add(g);
        NotifyHero();
        return added;
    }

    [RelayCommand]
    private void AddImages()
    {
        var n = PickImages().Count;
        if (n > 0) Shell.Toast($"Added {n} image{(n == 1 ? "" : "s")} to the gallery", "ok");
    }

    public async Task DeleteImage(GalleryImage g)
    {
        if (!await Dialogs.Confirm("Delete this image?", "It is removed from the gallery (and as cover or backdrop if it was used).")) return;
        Lib.Catalogs.DeleteImage(g.Id);
        Gallery.Remove(g);
        if (Catalog is not null)
        {
            if (Catalog.CoverPath == g.Path) Catalog.CoverPath = null;
            if (Catalog.BackdropPath == g.Path) Catalog.BackdropPath = null;
        }
        NotifyHero();
    }

    [RelayCommand]
    private void AddJournal()
    {
        if (string.IsNullOrWhiteSpace(JournalText)) return;
        Journal.Insert(0, Lib.Catalogs.AddJournal(Id, JournalText));
        JournalText = "";
    }

    [RelayCommand]
    private void DeleteJournal(JournalEntry j)
    {
        Lib.Catalogs.DeleteJournal(j.Id);
        Journal.Remove(j);
    }

    [RelayCommand]
    private async Task DeleteCatalog()
    {
        if (!await Dialogs.Confirm($"Delete “{Name}”?", IsComic ? ComicTools.DeleteText(Id)
                : $"This removes it with its {_all.Count} clips, sections, gallery and screenshots from BasicMedia. Your media files are not touched.")) return;
        Lib.Catalogs.Delete(Id);
        Shell.Toast($"Deleted “{Name}”");
        Shell.NavToCommand.Execute(IsPlaylist ? "playlists" : "home");
    }

    // ---- sections -----------------------------------------------------------------------------

    [RelayCommand]
    private async Task AddSection()
    {
        var name = NewSection.Trim();
        if (name.Length == 0)
        {
            name = (await Dialogs.Prompt(IsSeries ? "New season" : IsCourse ? "New module" : "New section", "Name", placeholder: IsSeries ? "Season 1" : "Section name") ?? "").Trim();
            if (name.Length == 0) return;
        }
        Lib.Catalogs.AddSection(Id, name);
        NewSection = "";
        await ActivateAsync();
    }

    public async Task RenameSection(SectionGroup g)
    {
        if (g.Section is null) return;
        var f = new Form();
        var name = f.Text("Name", g.Section.Name);
        var desc = f.Text("Description", g.Section.Description, multiline: true);
        if (!await Dialogs.Show("Edit section", f.Panel, "Save")) return;
        if (string.IsNullOrWhiteSpace(name())) return;
        Lib.Catalogs.UpdateSection(g.Section.Id, name(), desc());
        await ActivateAsync();
    }

    public async Task DeleteSection(SectionGroup g)
    {
        if (g.Section is null) return;
        if (!await Dialogs.Confirm($"Delete section “{g.Title}”?", "Its clips stay in the catalog and become ungrouped.")) return;
        Lib.Catalogs.DeleteSection(g.Section.Id);
        await ActivateAsync();
    }

    public async Task MoveSection(SectionGroup g, int delta)
    {
        if (g.Section is null) return;
        var ids = _sections.Select(s => s.Id).ToList();
        var i = ids.IndexOf(g.Section.Id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= ids.Count) return;
        (ids[i], ids[j]) = (ids[j], ids[i]);
        Lib.Catalogs.ReorderSections(ids);
        await ActivateAsync();
    }

    public void SetSectionCover(SectionGroup g, string? rel)
    {
        if (g.Section is null) return;
        Lib.Catalogs.SetSectionCover(g.Section.Id, rel);
        _ = ActivateAsync();
    }

    public IReadOnlyList<Section> SectionList => _sections;

    // ---- clip edits ---------------------------------------------------------------------------

    public void ToggleWatched(ClipVM c)
    {
        c.Watched = !c.Watched;
        Lib.Clips.Patch(c.Id, new ClipPatch { Watched = c.Watched, Progress = c.Watched ? 0 : null });
        if (c.Watched) c.Progress = 0;
        if (HideWatched) Rebuild(); else Recount();
    }

    public void ToggleFavorite(ClipVM c)
    {
        c.Favorite = !c.Favorite;
        Lib.Clips.Patch(c.Id, new ClipPatch { Favorite = c.Favorite });
    }

    public void Rate(ClipVM c, int value)
    {
        c.Rating = value;
        Lib.Clips.Patch(c.Id, new ClipPatch { Rating = value });
    }

    public async Task EditClip(ClipVM c)
    {
        var f = new Form();
        var title = f.Text("Title", c.Title);
        var note = f.Text("Note", c.Note, multiline: true);
        var tagBox = new TagBox { Tags = c.Tags.ToList(), Suggestions = TagSuggestions, AlwaysSuggest = true, MaxSuggestions = 14 };
        f.Add("Tags", tagBox, "Type a tag and press Enter (or a comma); a click on one below adds it. × takes one off.");
        Func<string?>? section = null;
        if (_sections.Count > 0)
            section = f.Combo(IsSeries ? "Season" : IsCourse ? "Module" : "Section",
                new[] { ("", "None") }.Concat(_sections.Select(s => (s.Id.ToString(), s.Name))), c.SectionId?.ToString() ?? "");
        var rating = f.Segments("Rating", Enumerable.Range(0, 6).Select(i => (i.ToString(), i == 0 ? "–" : new string('★', i))), c.Rating.ToString());
        var watched = f.Check("Watched", c.Watched);
        var fav = f.Check("Favorite", c.Favorite);
        f.Note(c.Location ?? "");
        if (!await Dialogs.Show("Edit clip", f.Panel, "Save", width: 540)) return;
        var patch = new ClipPatch
        {
            Title = title(), Note = note(), Rating = int.Parse(rating()), Watched = watched(), Favorite = fav(),
            Tags = tagBox.Value(),
        };
        if (section is not null) { patch.SetSection = true; patch.SectionId = long.TryParse(section(), out var sid) ? sid : null; }
        Lib.Clips.Patch(c.Id, patch);
        if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        TagsChanged();
    }

    public void MoveToSection(IReadOnlyCollection<ClipVM> clips, long? sectionId)
    {
        Lib.Clips.Bulk(clips.Select(c => c.Id).ToList(), new ClipPatch { SetSection = true, SectionId = sectionId });
        foreach (var c in clips) if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        Rebuild();
    }

    public async Task Remove(IReadOnlyCollection<ClipVM> clips)
    {
        if (clips.Count == 0) return;
        var what = clips.Count == 1 ? $"“{clips.First().Title}”" : $"{clips.Count} clips";
        if (!await Dialogs.Confirm($"Remove {what}?", "They are removed from this catalog with their screenshots and bookmarks. Media files are not touched.", "Remove")) return;
        Lib.Clips.Delete(clips.Select(c => c.Id).ToList());
        await ActivateAsync();
    }

    /// <summary>Deletes the files these clips play (Recycle Bin) after asking; the clips go from every catalog.</summary>
    public async Task DeleteFromDisk(IReadOnlyCollection<ClipVM> clips)
    {
        var files = clips.Where(c => !c.IsWeb && !string.IsNullOrEmpty(c.Location)).Select(c => c.Location!).ToList();
        if ((await FileActions.DeleteFromDiskAsync(files)).Count > 0) await ActivateAsync();
    }

    public void Bulk(IReadOnlyCollection<ClipVM> clips, ClipPatch patch)
    {
        Lib.Clips.Bulk(clips.Select(c => c.Id).ToList(), patch);
        foreach (var c in clips) if (Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        Rebuild();
    }

    public void CopyTo(IReadOnlyCollection<ClipVM> clips, long targetCatalogId, string targetName)
    {
        var n = Lib.Clips.CopyTo(targetCatalogId, clips.Select(c => c.Id).ToList());
        Shell.Toast($"Copied {n} clip{(n == 1 ? "" : "s")} to “{targetName}”", "ok");
    }

    public void MoveClip(ClipVM c, int delta)
    {
        var peers = _all.Where(x => x.SectionId == c.SectionId).OrderBy(x => x.Clip.Position).ThenBy(x => x.Id).ToList();
        var i = peers.IndexOf(c);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= peers.Count) return;
        var ordered = _all.OrderBy(x => x.Clip.Position).ThenBy(x => x.Id).ToList();
        var a = ordered.IndexOf(peers[i]);
        var b = ordered.IndexOf(peers[j]);
        (ordered[a], ordered[b]) = (ordered[b], ordered[a]);
        Lib.Clips.Reorder(Id, ordered.Select(x => x.Id).ToList());
        for (var k = 0; k < ordered.Count; k++) ordered[k].Clip.Position = k + 1;
        Rebuild();
    }

    [RelayCommand]
    private void AddFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add media files", Multiselect = true,
            Filter = "Media|*.mp4;*.m4v;*.mkv;*.webm;*.mov;*.avi;*.wmv;*.mpg;*.mpeg;*.ts;*.vid;*.mp3;*.m4a;*.flac;*.wav;*.ogg;*.opus|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        var n = Lib.Clips.AddFiles(Id, dlg.FileNames, Season?.Id is long sid && IsSeries ? sid : null);
        Shell.Toast($"Added {n} file{(n == 1 ? "" : "s")}", "ok");
        _ = ActivateAsync();
    }

    [RelayCommand]
    private async Task AddLink()
    {
        var text = await Dialogs.Prompt("Add a link", "Video page URL", ok: "Add", placeholder: "https://…");
        if (string.IsNullOrWhiteSpace(text)) return;
        var links = LinkParser.Extract(text);
        if (links.Count == 0) { Shell.Toast("That is not a web address.", "error"); return; }
        await AddLinks(links);
    }

    /// <summary>Paste any text (a list, a chat, notes, a page's source): every http(s) link in it becomes a clip, once.</summary>
    [RelayCommand]
    private async Task PasteLinks()
    {
        var text = await Dialogs.Prompt("Add many links", "Text with links", null, "Add links", multiline: true,
            placeholder: "Paste anything: a list, a chat, notes, a page's source… Every http(s) link in it is added once, in order.");
        if (text is null) return;
        var links = LinkParser.Extract(text);
        if (links.Count == 0) { Shell.Toast("No links found in that text", "error"); return; }
        await AddLinks(links);
    }

    /// <summary>
    /// Makes clips of links, in the order given, after the others (in a series: in the season shown). Links new to the
    /// library join it as on the Web links page (its Inbox) and their pages are read for title and picture; links this
    /// catalog has already are left out. Can be undone.
    /// </summary>
    public async Task AddLinks(IReadOnlyList<string> links)
    {
        var (pid, id) = (ProfileId, Id);
        long? section = Season?.Id is long sid && IsSeries ? sid : null;
        var (fresh, ids, made) = await Task.Run(() =>
        {
            var (added, _) = Lib.Web.AddMany(pid, links);
            var all = Lib.Web.IdsOf(pid, links);
            return (added, all, Lib.Clips.AssignWebItems(id, all, section));
        });
        LinkProber.Probe(fresh);
        await ActivateAsync();
        var here = ids.Count - made.Count;
        if (made.Count == 0)
        {
            Shell.Toast(ids.Count == 1 ? "That link is here already" : $"All {ids.Count:N0} links are here already");
            return;
        }
        var note = here == 0 ? "" : $", {LinkActions.Count(here, "was", "were")} here already";
        Shell.Toast($"Added {LinkActions.Count(made.Count, "link", "links")}{note}", "ok", "Undo", async () =>
        {
            await Task.Run(() => Lib.Clips.Delete(made));
            await ActivateAsync();
            Shell.Toast("Taken back out", "ok");
        });
    }

    [RelayCommand] private void SelectAll() { foreach (var c in FlatClips) c.IsSelected = true; UpdateSelection(); }

    [RelayCommand] private void ClearSelection() { foreach (var c in _all) c.IsSelected = false; UpdateSelection(); }

    public List<ClipVM> SelectedClips() => Selected();

    public void ShowAllSeasons(SectionGroup g) => Season = g;
}
