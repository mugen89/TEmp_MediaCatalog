using System.IO;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Views;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>One screenshot on the Screenshots page.</summary>
public sealed partial class ShotVM(Screenshot shot) : ObservableObject
{
    public Screenshot Shot { get; } = shot;
    public long Id => Shot.Id;
    public long ClipId => Shot.ItemId;
    public string Src => Shot.Path;
    public bool IsCover => Shot.IsCover;
    public string TimeText => ClipShots.Time(Shot.T);
    public string Catalog => Shot.CatalogName ?? "";
    public string Title { get; } = TitleOf(shot.ClipTitle);
    public string Tip => $"{Title} · {Catalog}\nClick to play from {TimeText} · right-click for more";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasRating), nameof(RatingText))] private int _rating = shot.Rating;
    public bool HasRating => Rating > 0;
    public string RatingText => $"★ {Rating}";

    /// <summary>A clip without a title shows its file name (the query falls back to the path).</summary>
    private static string TitleOf(string? t) =>
        string.IsNullOrWhiteSpace(t) ? "(untitled)"
        : t.Contains(Path.DirectorySeparatorChar) || t.Contains(Path.AltDirectorySeparatorChar) ? Path.GetFileName(t) : t;
}

/// <summary>
/// Every screenshot of the profile's catalogs (the container's Screenshots tab). By default only the ones used as a
/// clip's cover (one picture per clip), shuffled so the first rows span as many catalogs as possible; clicking one
/// plays its clip from that moment.
/// </summary>
public sealed partial class ScreenshotsVM : PageVM
{
    public override string NavKey => "screenshots";
    public override string Title => "Screenshots";

    private List<ShotVM> _all = [];
    private readonly bool _ready;
    private int _seed = Random.Shared.Next();

    /// <summary>What is shown, in order.</summary>
    public List<ShotVM> View { get; private set; } = [];
    public event EventHandler? ViewChanged;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _coversOnly = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsShuffle))] private string _order = "shuffle";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth))] private string _size;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isLoaded;

    public bool IsShuffle => Order == "shuffle";
    public bool HasShots => _all.Count > 0;
    public bool HasCovers => _all.Any(s => s.IsCover);
    /// <summary>The smallest tile width for the chosen size (tiles stretch to fill the row).</summary>
    public double TileWidth => Size switch { "sm" => 150, "lg" => 270, "xl" => 350, _ => 200 };

    public ScreenshotsVM()
    {
        _size = Prefs.Pick("shots.size", "md", "sm", "md", "lg", "xl");
        _ready = true;
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnCoversOnlyChanged(bool value) => Apply();
    partial void OnOrderChanged(string value) => Apply();
    partial void OnSizeChanged(string value)
    {
        if (!_ready) return;
        Prefs.Set("shots.size", value);
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public override Task ActivateAsync() => ReloadAsync();

    public async Task ReloadAsync()
    {
        var pid = ProfileId;
        var shots = await Task.Run(() => Lib.Clips.ProfileScreenshots(pid));
        _all = shots.Select(s => new ShotVM(s)).ToList();
        OnPropertyChanged(nameof(HasShots));
        OnPropertyChanged(nameof(HasCovers));
        IsLoaded = true;
        Apply();
    }

    private void Apply()
    {
        if (!_ready) return;
        IEnumerable<ShotVM> q = _all;
        if (CoversOnly) q = q.Where(s => s.IsCover);
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length > 0)
            q = q.Where(s => words.All(w => s.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || s.Catalog.Contains(w, StringComparison.OrdinalIgnoreCase)));
        var list = q.ToList(); // newest first
        View = IsShuffle ? AcrossCatalogs(list, _seed) : list;
        var catalogs = View.Select(s => s.Shot.CatalogId).Distinct().Count();
        Summary = !HasShots
            ? "Screenshots you take in the player, from every catalog"
            : CoversOnly
                ? $"{LinkActions.Count(View.Count, "cover", "covers")} from {LinkActions.Count(catalogs, "catalog", "catalogs")} · {LinkActions.Count(_all.Count, "screenshot", "screenshots")} in all"
                : $"{LinkActions.Count(View.Count, "screenshot", "screenshots")} from {LinkActions.Count(catalogs, "catalog", "catalogs")}";
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The container's stratified shuffle: one screenshot per catalog per pass, so a catalog with many screenshots
    /// doesn't fill the first rows. Catalog order and the order within each are seeded (stable until reshuffled).
    /// </summary>
    internal static List<ShotVM> AcrossCatalogs(IReadOnlyList<ShotVM> shots, int seed)
    {
        var buckets = shots.GroupBy(s => s.Shot.CatalogId ?? 0)
            .OrderBy(g => Hash($"c{g.Key}", seed))
            .Select(g => g.OrderBy(s => Hash(s.Id.ToString(), seed)).ToList())
            .ToList();
        var result = new List<ShotVM>(shots.Count);
        for (var i = 0; result.Count < shots.Count; i++)
            foreach (var b in buckets)
                if (i < b.Count) result.Add(b[i]);
        return result;
    }

    private static uint Hash(string s, int seed)
    {
        var h = unchecked((uint)seed);
        foreach (var ch in s) h = unchecked((h ^ ch) * 0x01000193);
        return h;
    }

    [RelayCommand]
    private void Reshuffle()
    {
        _seed = Random.Shared.Next();
        if (IsShuffle) Apply();
        else Order = "shuffle";
    }

    // ---- actions on one screenshot ---------------------------------------------------------------

    /// <summary>
    /// Play the screenshot's clip, with the rest of its catalog queued after it: from the screenshot's moment, or (with
    /// <paramref name="fromShot"/> false) from where it was left.
    /// </summary>
    public async Task Play(ShotVM s, bool fromShot = true)
    {
        var catalogId = s.Shot.CatalogId;
        var clips = await Task.Run(() => catalogId is { } id ? Lib.Clips.ForCatalog(id) : Lib.Clips.Get(s.ClipId) is { } one ? [one] : []);
        var index = clips.FindIndex(c => c.Id == s.ClipId);
        if (index < 0)
        {
            Shell.Toast("That clip is gone", "error");
            await ReloadAsync();
            return;
        }
        PlayerWindow.Play(clips.Select(c => new ClipVM(c)).ToList(), index, null, fromShot ? Math.Max(0.01, s.Shot.T) : null);
    }

    public void OpenCatalog(ShotVM s)
    {
        if (s.Shot.CatalogId is { } id) Shell.Go(new CatalogVM(id));
    }

    public async Task SetCover(ShotVM s, bool on)
    {
        Lib.Clips.SetCover(s.ClipId, on ? s.Src : null, isShot: on);
        await ReloadAsync();
        Shell.Toast(on ? "Cover set" : "The clip's cover is back to its default", "ok");
    }

    public void Rate(ShotVM s, int value)
    {
        Lib.Clips.Patch(s.ClipId, new ClipPatch { Rating = value });
        foreach (var o in _all.Where(o => o.ClipId == s.ClipId)) o.Rating = value; // the clip's other screenshots
    }

    public async Task<bool> Delete(ShotVM s)
    {
        if (!await Dialogs.Confirm("Delete this screenshot?",
                s.IsCover ? $"The screenshot at {s.TimeText} is deleted, and the clip goes back to its default cover." : $"The screenshot at {s.TimeText} is deleted from the clip.")) return false;
        Lib.Clips.DeleteScreenshot(s.Id);
        await ReloadAsync();
        return true;
    }

    /// <summary>The clip's own screenshots panel.</summary>
    public async Task ClipScreenshots(ShotVM s)
    {
        if (Lib.Clips.Get(s.ClipId) is not { } clip) return;
        await ClipShots.ShowAsync(new ClipVM(clip), null);
        await ReloadAsync();
    }

    /// <summary>Full-window viewer over what is shown, from <paramref name="s"/>.</summary>
    public void Open(ShotVM s)
    {
        var shown = View.ToList();
        var index = Math.Max(0, shown.IndexOf(s));
        static ShotVM Of(ViewerImage i) => (ShotVM)i.Tag!;
        var changed = false;
        ImageViewer.Show(shown.Select(x => new ViewerImage(x.Src, $"{x.Title} · {x.TimeText}", x.Catalog, x)).ToList(), index,
        [
            new("Play from here", Glyph.Play, i => { _ = Play(Of(i)); return Task.FromResult(ViewerAfter.Close); }),
            new("Make it the cover", Glyph.Photo, i =>
            {
                Lib.Clips.SetCover(Of(i).ClipId, Of(i).Src, isShot: true);
                changed = true;
                Shell.Toast("Cover set", "ok");
                return Task.FromResult(ViewerAfter.Stay);
            }, Show: i => !Of(i).IsCover),
            new("Save a copy…", Glyph.Save, async i => { await PictureExport.SaveCopyAsync(Of(i).Src); return ViewerAfter.Stay; }),
            new("Delete", Glyph.Delete, async i =>
            {
                if (!await Dialogs.Confirm("Delete this screenshot?", $"The screenshot at {Of(i).TimeText} is deleted from the clip.")) return ViewerAfter.Stay;
                Lib.Clips.DeleteScreenshot(Of(i).Id);
                changed = true;
                return ViewerAfter.Removed;
            }, Danger: true),
        ], closed: last => { if (changed) _ = ReloadAsync(); });
    }
}
