using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class GalleryImageVM : ObservableObject
{
    public GalleryImage Image { get; private set; }
    public GalleryImageVM(GalleryImage g) { Image = g; Fallback = ThemeManager.FallbackGradient(g.Id * 7 + 3); }

    public long Id => Image.Id;
    public string Src => Image.Path;
    public string Name => Image.FileName;
    public Brush Fallback { get; }
    public bool IsAssigned => Image.IsAssigned;
    public string Place => Image.CatalogName ?? "Not in a catalog";
    public string? Category => Image.CategoryName;
    /// <summary>Width ÷ height; pictures not measured yet (or unreadable) lay out as 3:2.</summary>
    public double Aspect => Image.Width > 0 && Image.Height > 0 ? (double)Image.Width / Image.Height : 1.5;
    public string SizeText => Image.Width > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Image.Width} × {Image.Height}") : "";
    public string Detail => string.Join("  ·  ", new[] { Place, Category, SizeText }.Where(s => !string.IsNullOrEmpty(s)));

    [ObservableProperty] private bool _isSelected;

    public void Update(GalleryImage g)
    {
        Image = g;
        OnPropertyChanged(nameof(Image));
        OnPropertyChanged(nameof(IsAssigned));
        OnPropertyChanged(nameof(Place));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(SizeText));
    }

    public void SetSize(int width, int height)
    {
        Image.Width = width;
        Image.Height = height;
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(Detail));
    }

    public ViewerImage ToViewer() => new(Src, Name, Detail, this);
}

/// <param name="Title">Null when the page is not grouped.</param>
public sealed record GalleryGroup(string? Title, string? Meta, IReadOnlyList<GalleryImageVM> Items);

/// <summary>
/// The Gallery: every image of the profile's catalogs plus images not in a catalog yet, in justified rows that keep
/// each picture whole. Images are filed into catalogs with the strip on the right (moving one never copies the file).
/// </summary>
public sealed partial class GalleryVM : PageVM, IAssignHost
{
    public override string NavKey => "gallery";
    public override string Title => "Gallery";

    public const string Unassigned = "unassigned";
    public const string NoCategory = "nocat";

    private List<GalleryImageVM> _all = [];
    private readonly Dictionary<long, GalleryImageVM> _byId = [];
    private int _seed = Random.Shared.Next();
    private long? _anchor;
    private bool _measuring;
    private bool _ready;

    public GalleryVM()
    {
        _sort = Prefs.Pick("gallery.sort", "shuffle", "shuffle", "newest", "oldest", "name", "catalog");
        // zoom steps replaced the S / M / L sizes: carry an old choice over
        _zoom = Prefs.Level("gallery.zoom", Prefs.Get("gallery.size") switch { "sm" => 3, "lg" => 6, _ => DefaultZoom }, ZoomSteps.Length - 1);
        _showStrip = Prefs.Flag("gallery.strip", true);
        _show = Prefs.Pick("gallery.show", "pictures", "pictures", "screenshots");
        Shots = new ScreenshotsVM(embedded: true) { ShowPictures = () => Show = "pictures" };
        Assign = new AssignPanelVM(this);
        Assign.HideRequested += (_, _) => ShowStrip = false;
        _ready = true;
    }

    public AssignPanelVM Assign { get; }

    /// <summary>The filtered, sorted images (what the viewer pages through).</summary>
    public IReadOnlyList<GalleryImageVM> View { get; private set; } = [];
    /// <summary><see cref="View"/> in groups (one untitled group unless sorted by catalog).</summary>
    public IReadOnlyList<GalleryGroup> Groups { get; private set; } = [];

    /// <summary>The view must lay out again (filter, sort, sizes or the images changed).</summary>
    public event EventHandler? ViewChanged;
    /// <summary>The view should scroll to this image (after the viewer closes).</summary>
    public event EventHandler<GalleryImageVM>? RevealRequested;

    public ObservableCollection<KeyValuePair<string, string>> ScopeChoices { get; } = [new("all", "All images")];
    public static readonly (string Value, string Label)[] SortOptions =
        [("shuffle", "Shuffle"), ("newest", "Newest first"), ("oldest", "Oldest first"), ("name", "File name"), ("catalog", "By catalog")];
    public IEnumerable<KeyValuePair<string, string>> SortChoices => SortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _scope = "all";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsShuffle))] private string _sort;
    /// <summary>The zoom step: an index into <see cref="ZoomSteps"/>.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RowHeight))] private int _zoom;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StripShown))] private bool _showStrip;
    /// <summary>"pictures" (the gallery) or "screenshots" (every screenshot of the profile, as on the Screenshots page).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsShots), nameof(IsPictures), nameof(StripShown))] private string _show;
    public bool IsShots => Show == "screenshots";
    public bool IsPictures => !IsShots;
    /// <summary>The filing strip is for pictures; screenshots belong to their clips.</summary>
    public bool StripShown => ShowStrip && IsPictures;
    /// <summary>The screenshots side of the page.</summary>
    public ScreenshotsVM Shots { get; }
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionText), nameof(AnyAssignedSelected))] private int _selectedCount;
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private int _unassignedCount;

    public bool IsShuffle => Sort == "shuffle";
    public bool HasSelection => SelectedCount > 0;
    public string SelectionText => $"{LinkActions.Count(SelectedCount, "image", "images")} selected";
    public bool AnyAssignedSelected => View.Any(v => v.IsSelected && v.IsAssigned);
    public bool HasImages => _all.Count > 0;
    /// <summary>Row heights from tiny thumbnails to near full width.</summary>
    public static readonly double[] ZoomSteps = [72, 96, 124, 156, 200, 250, 310, 390, 480, 600];
    public const int DefaultZoom = 4;
    public int ZoomMax => ZoomSteps.Length - 1;
    public double RowHeight => ZoomSteps[Math.Clamp(Zoom, 0, ZoomMax)];

    partial void OnSearchChanged(string value) => Apply();
    partial void OnScopeChanged(string value) => Apply();
    partial void OnSortChanged(string value) { if (_ready) { Prefs.Set("gallery.sort", value); Apply(); } }
    partial void OnZoomChanged(int value) { if (_ready) { Prefs.Set("gallery.zoom", value.ToString()); ViewChanged?.Invoke(this, EventArgs.Empty); } }
    partial void OnShowStripChanged(bool value) { if (_ready) Prefs.Set("gallery.strip", value); }

    partial void OnShowChanged(string value)
    {
        if (!_ready) return;
        Prefs.Set("gallery.show", value);
        if (IsShots)
        {
            ClearSelection();
            _ = Shots.ActivateAsync();
        }
    }

    public override async Task ActivateAsync()
    {
        if (IsShots) _ = Shots.ActivateAsync();
        await ReloadAsync();
        await Assign.LoadAsync();
        _ = MeasureAsync();
    }

    /// <summary>Read the images again, keeping each picture's selection.</summary>
    public async Task ReloadAsync()
    {
        var pid = ProfileId;
        var (images, categories) = await Task.Run(() => (Lib.Catalogs.ProfileGallery(pid), Lib.Categories.ForProfile(pid)));
        var next = new List<GalleryImageVM>(images.Count);
        var seen = new HashSet<long>();
        foreach (var g in images)
        {
            if (_byId.TryGetValue(g.Id, out var vm)) vm.Update(g);
            else _byId[g.Id] = vm = new GalleryImageVM(g);
            next.Add(vm);
            seen.Add(g.Id);
        }
        foreach (var gone in _byId.Keys.Where(k => !seen.Contains(k)).ToList()) _byId.Remove(gone);
        _all = next;
        UnassignedCount = _all.Count(v => !v.IsAssigned);

        // filter choices: all, not in a catalog, then the categories that have images
        var keep = Scope;
        var choices = new List<KeyValuePair<string, string>> { new("all", "All images"), new(Unassigned, $"Not in a catalog ({UnassignedCount:N0})") };
        var used = _all.Where(v => v.Image.CategoryId is not null).Select(v => v.Image.CategoryId!.Value).ToHashSet();
        foreach (var c in categories.Where(c => used.Contains(c.Id))) choices.Add(new($"cat:{c.Id}", c.Name));
        if (used.Count > 0 && _all.Any(v => v.IsAssigned && v.Image.CategoryId is null)) choices.Add(new(NoCategory, "No category"));
        _ready = false;
        ScopeChoices.Clear();
        foreach (var c in choices) ScopeChoices.Add(c);
        Scope = choices.Any(c => c.Key == keep) ? keep : "all";
        // (re-assigning Scope after Clear() keeps the ComboBox showing it)
        OnPropertyChanged(nameof(Scope));
        _ready = true;
        OnPropertyChanged(nameof(HasImages));
        IsLoaded = true;
        Apply();
    }

    private void Apply()
    {
        if (!_ready) return;
        IEnumerable<GalleryImageVM> q = _all;
        q = Scope switch
        {
            Unassigned => q.Where(v => !v.IsAssigned),
            NoCategory => q.Where(v => v.IsAssigned && v.Image.CategoryId is null),
            _ when Scope.StartsWith("cat:") && long.TryParse(Scope[4..], out var cid) => q.Where(v => v.Image.CategoryId == cid),
            _ => q,
        };
        var s = Search.Trim();
        if (s.Length > 0)
            q = q.Where(v => v.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || v.Place.Contains(s, StringComparison.CurrentCultureIgnoreCase)
                             || (v.Category?.Contains(s, StringComparison.CurrentCultureIgnoreCase) ?? false));
        var list = q.ToList();
        var groups = new List<GalleryGroup>();
        switch (Sort)
        {
            case "oldest":
                list.Reverse();
                break;
            case "name":
                list = list.OrderBy(v => v.Name, NaturalComparer.Instance).ToList();
                break;
            case "catalog":
                // Images not in a catalog first (they are the ones to file), then each catalog in name order.
                list = list.OrderBy(v => v.IsAssigned ? 1 : 0).ThenBy(v => v.Image.CatalogName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(v => v.Image.CatalogId).ThenBy(v => v.Image.Position).ThenBy(v => v.Id).ToList();
                foreach (var g in list.GroupBy(v => v.Image.CatalogId))
                {
                    var items = g.ToList();
                    groups.Add(new GalleryGroup(items[0].Place, items.Count.ToString("N0"), items));
                }
                break;
            case "shuffle":
                list = Spread(list, _seed);
                break;
        }
        if (groups.Count == 0 && list.Count > 0) groups.Add(new GalleryGroup(null, null, list));
        View = list;
        Groups = groups;

        // Only what is shown can be selected.
        var shown = list.ToHashSet();
        foreach (var v in _all) if (v.IsSelected && !shown.Contains(v)) v.IsSelected = false;
        SelectionChanged();

        var n = list.Count;
        Summary = n == _all.Count
            ? $"{LinkActions.Count(n, "image", "images")}" + (UnassignedCount > 0 ? $"  ·  {UnassignedCount:N0} not in a catalog" : "")
            : $"{n:N0} of {LinkActions.Count(_all.Count, "image", "images")}";
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Shuffle so each catalog's pictures are spread evenly through the list instead of clumping (as in the Docker
    /// app): a picture's place is its rank inside its catalog, shuffled, divided by the catalog's size.
    /// </summary>
    private static List<GalleryImageVM> Spread(List<GalleryImageVM> items, int seed)
    {
        var keyed = new List<(GalleryImageVM V, double Key, double Tie)>(items.Count);
        foreach (var g in items.GroupBy(v => v.Image.CatalogId ?? 0))
        {
            var ranked = g.OrderBy(v => Rand(v.Id, seed, 1)).ToList();
            for (var i = 0; i < ranked.Count; i++)
                keyed.Add((ranked[i], (i + Rand(ranked[i].Id, seed, 2)) / ranked.Count, Rand(ranked[i].Id, seed, 3)));
        }
        return keyed.OrderBy(k => k.Key).ThenBy(k => k.Tie).Select(k => k.V).ToList();
    }

    /// <summary>A repeatable random number in [0, 1) for an id and a seed (SplitMix64).</summary>
    private static double Rand(long id, int seed, int salt)
    {
        unchecked
        {
            var x = (ulong)id * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)seed * 0xBF58476D1CE4E5B9UL ^ (ulong)salt * 0x94D049BB133111EBUL;
            x ^= x >> 30; x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27; x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (x >> 11) * (1.0 / (1UL << 53));
        }
    }

    [RelayCommand]
    private void Reshuffle()
    {
        _seed = Random.Shared.Next();
        if (Sort != "shuffle") Sort = "shuffle";
        else Apply();
    }

    /// <summary>
    /// Read the pixel sizes of pictures not measured yet (in the background, a batch at a time), for the rows. Pictures
    /// in the order shown go first, so the top of the page settles at once; the rows are laid out again after the
    /// first batch and then at most once a second, not after every batch. Sizes are saved, so this happens once.
    /// </summary>
    private async Task MeasureAsync()
    {
        if (_measuring) return;
        var order = new Dictionary<long, int>();
        for (var i = 0; i < View.Count; i++) order.TryAdd(View[i].Id, i);
        var todo = _all.Where(v => v.Image.Width == 0).OrderBy(v => order.TryGetValue(v.Id, out var i) ? i : int.MaxValue).ToList();
        if (todo.Count == 0) return;
        _measuring = true;
        var shown = DateTime.MinValue;
        var pending = false;
        try
        {
            foreach (var chunk in todo.Chunk(64))
            {
                var sizes = await Task.Run(() =>
                {
                    var list = chunk.Select(v => ImageLoader.MeasureFile(ImageLoader.ResolveFile(v.Src)) is { } s ? (v.Id, s.Width, s.Height) : (v.Id, -1, -1)).ToList();
                    Lib.Catalogs.SetImageSizes(list);
                    return list;
                });
                foreach (var (id, w, h) in sizes)
                    if (_byId.TryGetValue(id, out var vm)) vm.SetSize(w, h);
                pending = true;
                if (DateTime.UtcNow - shown < TimeSpan.FromSeconds(1)) continue;
                ViewChanged?.Invoke(this, EventArgs.Empty);
                (shown, pending) = (DateTime.UtcNow, false);
            }
        }
        catch (Exception e) { App.Log(e); }
        finally
        {
            _measuring = false;
            if (pending) ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- selection ----------------------------------------------------------------------------------

    public List<GalleryImageVM> Selected => View.Where(v => v.IsSelected).ToList();

    public void Toggle(GalleryImageVM v)
    {
        v.IsSelected = !v.IsSelected;
        _anchor = v.Id;
        SelectionChanged();
    }

    public void SelectOnly(GalleryImageVM v)
    {
        foreach (var x in View) x.IsSelected = ReferenceEquals(x, v);
        _anchor = v.Id;
        SelectionChanged();
    }

    /// <summary>Shift-click: select everything from the last clicked picture to this one.</summary>
    public void SelectRange(GalleryImageVM to)
    {
        var list = View;
        var a = _anchor is long id ? list.ToList().FindIndex(v => v.Id == id) : -1;
        var b = list.ToList().IndexOf(to);
        if (b < 0) return;
        if (a < 0) a = b;
        for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) list[i].IsSelected = true;
        SelectionChanged();
    }

    /// <summary>Add pictures to the selection (a group's "Select all").</summary>
    public void SelectMany(IEnumerable<GalleryImageVM> items)
    {
        foreach (var v in items) v.IsSelected = true;
        SelectionChanged();
    }

    [RelayCommand]
    public void SelectAll()
    {
        foreach (var v in View) v.IsSelected = true;
        SelectionChanged();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        foreach (var v in _all) v.IsSelected = false;
        _anchor = null;
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        SelectedCount = View.Count(v => v.IsSelected);
        OnPropertyChanged(nameof(AnyAssignedSelected));
        AssignSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- IAssignHost ----------------------------------------------------------------------------------

    public int AssignCount => SelectedCount;
    public string AssignNoun => LinkActions.Count(SelectedCount, "image", "images");
    public bool CatalogsOnly => true;
    public event EventHandler? AssignSelectionChanged;

    public Dictionary<long, int> Membership() =>
        Selected.Where(v => v.Image.CatalogId is not null).GroupBy(v => v.Image.CatalogId!.Value).ToDictionary(g => g.Key, g => g.Count());

    public async Task<AssignOutcome> AssignAsync(CatalogRef target)
    {
        var sel = Selected;
        var ids = sel.Select(v => v.Id).ToList();
        var moving = sel.Count(v => v.IsAssigned && v.Image.CatalogId != target.Id);
        var pid = ProfileId;
        var move = await Task.Run(() => Lib.Catalogs.MoveImages(ids, target.Id, pid));
        await ReloadAsync();
        return new AssignOutcome(move.Count, ids.Count - move.Count, LinkActions.Count(move.Count, "image", "images"), moving > 0 ? "Moved" : "Added",
            move.Count == 0 ? null : () => UndoAsync(move));
    }

    private async Task UndoAsync(ImageMove move)
    {
        await Task.Run(() => Lib.Catalogs.UndoMove(move));
        await ReloadAsync();
        Shell.Toast("Put back", "ok");
    }

    // ---- actions --------------------------------------------------------------------------------------

    /// <summary>Take the selected pictures out of their catalogs; they stay in the Gallery under "Not in a catalog".</summary>
    [RelayCommand]
    private async Task Unassign()
    {
        var ids = Selected.Where(v => v.IsAssigned).Select(v => v.Id).ToList();
        if (ids.Count == 0) return;
        var pid = ProfileId;
        var move = await Task.Run(() => Lib.Catalogs.MoveImages(ids, null, pid));
        await ReloadAsync();
        Shell.Toast($"Took {LinkActions.Count(move.Count, "image", "images")} out of {(move.Images.Select(m => m.From).Distinct().Count() == 1 ? "its catalog" : "their catalogs")}",
            "ok", "Undo", () => UndoAsync(move));
    }

    [RelayCommand]
    private async Task DeleteSelected() => await DeleteAsync(Selected);

    /// <summary>Delete pictures after asking. Returns false when cancelled.</summary>
    public async Task<bool> DeleteAsync(IReadOnlyList<GalleryImageVM> images)
    {
        if (images.Count == 0) return false;
        var covers = images.Count(v => v.IsAssigned);
        var what = images.Count == 1 ? "This picture is" : $"{images.Count:N0} pictures are";
        var extra = covers > 0 ? " A catalog that uses one as its cover or backdrop goes back to its default." : "";
        if (!await Dialogs.Confirm(images.Count == 1 ? "Delete this picture?" : $"Delete {images.Count:N0} pictures?",
                $"{what} removed from the Gallery and the image file is deleted from the app's store. This can't be undone.{extra}")) return false;
        var ids = images.Select(v => v.Id).ToList();
        await Task.Run(() => { foreach (var id in ids) Lib.Catalogs.DeleteImage(id); });
        await ReloadAsync();
        Shell.Toast(images.Count == 1 ? "Picture deleted" : $"{images.Count:N0} pictures deleted", "ok");
        return true;
    }

    /// <summary>Pick image files and add them as pictures not in a catalog yet.</summary>
    [RelayCommand]
    private async Task AddImages()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add images to the Gallery", Multiselect = true,
            Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.gif;*.bmp;*.jfif;*.avif;*.tif;*.tiff|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        await AddFilesAsync(dlg.FileNames);
    }

    /// <summary>Add image files (folders are searched too); the new pictures end up selected, ready to be filed.</summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var pid = ProfileId;
        var added = await Task.Run(() =>
        {
            var files = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    try { files.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(f => MediaKinds.KindOf(f) == "image").Take(5000)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                else if (MediaKinds.KindOf(p) == "image") files.Add(p);
            }
            return Lib.Catalogs.AddUnassignedImages(pid, files);
        });
        if (added.Count == 0) { Shell.Toast("No images there (jpg, png, webp, gif, bmp…)", "error"); return; }
        if (Scope != "all" && Scope != Unassigned) Scope = Unassigned;
        await ReloadAsync();
        var fresh = added.Select(a => a.Id).ToHashSet();
        foreach (var v in View) v.IsSelected = fresh.Contains(v.Id);
        SelectionChanged();
        Shell.Toast($"Added {LinkActions.Count(added.Count, "picture", "pictures")}{(ShowStrip ? " — pick a catalog on the right to file them" : "")}", "ok");
        _ = MeasureAsync();
    }

    [RelayCommand]
    private void ToggleStrip() => ShowStrip = !ShowStrip;

    // ---- viewing --------------------------------------------------------------------------------------

    public void Open(GalleryImageVM start, bool slideshow = false)
    {
        var list = View;
        if (list.Count == 0) return;
        var index = Math.Max(0, list.ToList().IndexOf(start));
        ImageViewer.Show(list.Select(v => v.ToViewer()).ToList(), index, ViewerActions(), slideshow,
            closed: last => { if (last?.Tag is GalleryImageVM v) RevealRequested?.Invoke(this, v); });
    }

    /// <summary>A slideshow of what is shown, from the first selected picture (or the start).</summary>
    [RelayCommand]
    private void Slideshow()
    {
        if (View.Count == 0) return;
        Open(View.FirstOrDefault(v => v.IsSelected) ?? View[0], slideshow: true);
    }

    private IReadOnlyList<ViewerAction> ViewerActions()
    {
        static GalleryImageVM? Of(ViewerImage i) => i.Tag as GalleryImageVM;
        static bool Assigned(ViewerImage i) => Of(i)?.IsAssigned == true;
        return
        [
            new("Open catalog", Glyph.Forward, i =>
            {
                if (Of(i)?.Image.CatalogId is long id) Shell.Go(new CatalogVM(id));
                return Task.FromResult(ViewerAfter.Close);
            }, Show: Assigned),
            new("Use as cover", Glyph.Photo, i => Task.FromResult(UseAs(Of(i), "cover_path", "cover")), Show: Assigned),
            new("Use as backdrop", Glyph.Palette, i => Task.FromResult(UseAs(Of(i), "backdrop_path", "backdrop")), Show: Assigned),
            new("Edit…", Glyph.Edit, async i =>
            {
                ImageViewer.CloseCurrent();
                if (await ImageEditor.EditAsync(i.Src) is not null) await ReloadAsync();
                return ViewerAfter.Close;
            }),
            new("Save a copy…", Glyph.Save, async i =>
            {
                await PictureExport.SaveCopyAsync(i.Src);
                return ViewerAfter.Stay;
            }),
            new("Delete", Glyph.Delete, async i => Of(i) is { } v && await DeleteAsync([v]) ? ViewerAfter.Removed : ViewerAfter.Stay, Danger: true),
        ];
    }

    /// <summary>Make a picture its catalog's cover or backdrop.</summary>
    public ViewerAfter UseAs(GalleryImageVM? v, string column, string what)
    {
        if (v?.Image.CatalogId is not long id) return ViewerAfter.Stay;
        Lib.Catalogs.Set(id, column, v.Src);
        Shell.Toast($"Now the {what} of “{v.Place}”", "ok");
        return ViewerAfter.Stay;
    }

    public void OpenCatalog(GalleryImageVM v)
    {
        if (v.Image.CatalogId is long id) Shell.Go(new CatalogVM(id));
    }

    public void Reveal(GalleryImageVM v) => RevealRequested?.Invoke(this, v);
}
