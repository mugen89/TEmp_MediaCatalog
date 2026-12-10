using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class FolderVM(LibraryFolder f) : ObservableObject
{
    public LibraryFolder Folder { get; private set; } = f;
    public long Id => Folder.Id;
    public string Label => Folder.Label ?? Path.GetFileName(Folder.Path.TrimEnd('\\'));
    public string Path_ => Folder.Path;
    public bool Exists => Folder.Exists;
    /// <summary>Scans take the files in its sub-folders too.</summary>
    public bool Recursive => Folder.Recursive;
    public string Meta => !Folder.Exists ? "not reachable" : Folder.LastScanAt is null ? "not scanned yet"
        : $"{Folder.FileCount:N0} files{(Folder.Recursive ? "" : " · top level only")} · scanned {Iso.Ago(Folder.LastScanAt)}";
    public bool IsShared => Folder.ProfileId is null;
    public void Refresh(LibraryFolder f) { Folder = f; OnPropertyChanged(string.Empty); }
}

public sealed partial class MediaFileVM : ObservableObject
{
    private readonly string? _rootLabel;

    public MediaFileVM(MediaFile f, string? root = null, string? rootLabel = null)
    {
        File = f;
        _rootLabel = rootLabel;
        Dir = Path.GetDirectoryName(f.Path) ?? "";
        if (root is null) Folder = Dir;
        else
        {
            var rel = Path.GetRelativePath(root, Dir);
            Folder = rel == "." ? "" : rel.StartsWith("..", StringComparison.Ordinal) ? Dir : rel;
        }
        Fallback = ThemeManager.FallbackGradient(f.Path.Aggregate(17L, (h, ch) => (h * 31 + char.ToLowerInvariant(ch)) & 0xFFFFFF));
    }

    public MediaFile File { get; }
    public string Name => File.Name;
    public string Glyph_ => File.Kind switch { "audio" => Glyph.Music, "image" => Glyph.Photo, _ => Glyph.Video };
    public string Ext => File.Ext.ToUpperInvariant();
    public string SizeText => Bytes(File.Size);
    public bool IsImage => File.Kind == "image";
    /// <summary>What tiles and rows show: the picture itself, or Windows' thumbnail of a video or song.</summary>
    public string Thumb => IsImage ? File.Path : ImageLoader.Thumb(File.Path);
    public Brush Fallback { get; }
    /// <summary>The folder the file is in.</summary>
    public string Dir { get; }

    /// <summary>The file's sub-folder inside the scanned folder ("" at its top level); the full folder when outside it.</summary>
    public string Folder { get; }

    /// <summary>
    /// Where the file is: the sub-folders it is in inside the scanned folder ("Clips › Extras"), or the scanned folder's
    /// name for a file at its top level (the full folder is the tooltip, <see cref="Dir"/>).
    /// </summary>
    public string Location => Folder.Length == 0 ? _rootLabel ?? Dir
        : Path.IsPathRooted(Folder) ? Folder : Folder.Replace("\\", " › ");

    public string Modified => File.Mtime is null ? "" : Iso.Ago(File.Mtime);

    /// <summary>The Folders shelf it is on (<see cref="FileShelves"/>).</summary>
    public string Shelf => FileShelves.Of(File.Shelf);
    public string ShelfLabel => FileShelves.Label(File.Shelf);

    public void SetShelf(string shelf)
    {
        File.Shelf = shelf == FileShelves.Inbox ? null : shelf;
        OnPropertyChanged(nameof(Shelf));
        OnPropertyChanged(nameof(ShelfLabel));
    }

    /// <summary>The profile's catalogs and playlists that play this file.</summary>
    public IReadOnlyList<CatalogRef> In { get; private set; } = [];
    public bool Filed => In.Count > 0;
    public string InText => In.Count switch { 0 => "Not in a catalog", 1 => In[0].Name, _ => $"{In[0].Name}  +{In.Count - 1}" };
    public string InTip => In.Count == 0 ? "No catalog or playlist has this file yet" : "In " + string.Join(", ", In.Select(c => c.Name));

    public void SetIn(IReadOnlyList<CatalogRef> list)
    {
        if (In.Count == 0 && list.Count == 0) return;
        In = list;
        OnPropertyChanged(nameof(In));
        OnPropertyChanged(nameof(Filed));
        OnPropertyChanged(nameof(InText));
        OnPropertyChanged(nameof(InTip));
    }

    [ObservableProperty] private bool _isSelected;

    public static string Bytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    public Clip ToClip() => new() { Id = 0, SourceType = "file", Path = File.Path, Title = File.Name };
}

/// <summary>
/// The folder list that brings media in: add folders, scan them, sort their files onto shelves (Inbox, Video, Video 2,
/// Dump; like the links' shelves) and file them into catalogs with the strip on the right.
/// </summary>
public sealed partial class FoldersVM : PageVM, IAssignHost
{
    public override string NavKey => "folders";
    public override string Title => "Folders";

    public ObservableCollection<FolderVM> Folders { get; } = [];
    public ObservableCollection<MediaFileVM> Files { get; } = [];
    private List<MediaFileVM> _files = [];
    private List<MediaFileVM> _selection = [];
    private int _loads;
    private readonly bool _ready;

    public FoldersVM()
    {
        _shelf = Prefs.Pick("folders.shelf", FileShelves.Inbox, "all", FileShelves.Inbox, FileShelves.Video, FileShelves.Video2, FileShelves.Dump);
        _sort = Prefs.Pick("folders.sort", "name", "name", "location", "newest", "largest");
        _layout = Prefs.Pick("folders.layout", "list", "list", "grid");
        _size = Prefs.Pick("folders.size", "md", "sm", "md", "lg");
        _showStrip = Prefs.Flag("folders.strip", true);
        Assign = new AssignPanelVM(this);
        Assign.HideRequested += (_, _) => ShowStrip = false;
        _ready = true;
    }

    public AssignPanelVM Assign { get; }

    [ObservableProperty] private FolderVM? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _kind = "all";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _unusedOnly;
    /// <summary>The shelf shown: "all" or one of <see cref="FileShelves"/>.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAll))] private string _shelf;
    [ObservableProperty] private string _sort;
    /// <summary>"list" (rows with columns) or "grid" (tiles).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGrid))] private string _layout;
    /// <summary>The tiles' size: sm, md or lg.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth))] private string _size;
    [ObservableProperty] private bool _showStrip;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))] private int _selectedCount;
    [ObservableProperty] private int _allCount;
    [ObservableProperty] private int _inboxCount;
    [ObservableProperty] private int _videoCount;
    [ObservableProperty] private int _video2Count;
    [ObservableProperty] private int _dumpCount;

    public bool IsAll => Shelf == "all";
    public bool IsGrid => Layout == "grid";
    /// <summary>The smallest tile width for the chosen size (tiles stretch to fill the row).</summary>
    public double TileWidth => Size switch { "sm" => 190, "lg" => 300, _ => 236 };
    public bool HasSelection => SelectedCount > 0;

    public static readonly (string Value, string Label)[] SortOptions =
        [("name", "Name A–Z"), ("location", "Location"), ("newest", "Newest files"), ("largest", "Largest first")];
    public IEnumerable<KeyValuePair<string, string>> SortChoices => SortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));
    public IEnumerable<KeyValuePair<string, string>> KindChoices =>
        [new("all", "All kinds"), new("video", "Videos"), new("audio", "Audio"), new("image", "Images")];

    /// <summary>The tiles must lay out again (layout or size changed).</summary>
    public event EventHandler? ViewChanged;

    public override async Task ActivateAsync()
    {
        var keep = Selected?.Id;
        Folders.Clear();
        foreach (var f in Lib.Folders.Folders(ProfileId)) Folders.Add(new FolderVM(f));
        Selected = Folders.FirstOrDefault(f => f.Id == keep) ?? Folders.FirstOrDefault();
        await Assign.LoadAsync();
    }

    partial void OnSelectedChanged(FolderVM? value) => _ = LoadFiles();
    partial void OnSearchChanged(string value) => Apply();
    partial void OnKindChanged(string value) => Apply();
    partial void OnUnusedOnlyChanged(bool value) => Apply();
    partial void OnShelfChanged(string value) { if (_ready) { Prefs.Set("folders.shelf", value); Apply(); } }
    partial void OnSortChanged(string value) { if (_ready) { Prefs.Set("folders.sort", value); Apply(); } }
    partial void OnShowStripChanged(bool value) { if (_ready) Prefs.Set("folders.strip", value); }
    partial void OnLayoutChanged(string value) { if (_ready) { Prefs.Set("folders.layout", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }
    partial void OnSizeChanged(string value) { if (_ready) { Prefs.Set("folders.size", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }

    private async Task LoadFiles()
    {
        var load = ++_loads;
        if (Selected is not { } folder) { _files = []; Apply(); return; }
        var (id, root, label, pid) = (folder.Id, folder.Path_, folder.Label, ProfileId);
        var (files, inMap) = await Task.Run(() => (Lib.Folders.Files(id, profileId: pid), Lib.Folders.CatalogsOfFolder(id, pid)));
        if (load != _loads) return; // another folder was picked meanwhile
        _files = files.Select(f =>
        {
            var vm = new MediaFileVM(f, root, label);
            vm.SetIn(inMap.TryGetValue(f.Path, out var cats) ? cats : []);
            return vm;
        }).ToList();
        Apply();
    }

    /// <summary>Re-read only which catalogs have which file (after filing or undoing).</summary>
    private async Task RefreshMembershipAsync()
    {
        if (Selected is not { } folder) return;
        var (id, pid) = (folder.Id, ProfileId);
        var inMap = await Task.Run(() => Lib.Folders.CatalogsOfFolder(id, pid));
        foreach (var f in _files) f.SetIn(inMap.TryGetValue(f.File.Path, out var cats) ? cats : []);
        if (UnusedOnly) Apply();
        Assign.OnSelection();
        Shell.RefreshDumpCount();
    }

    private void Apply()
    {
        AllCount = _files.Count;
        InboxCount = _files.Count(f => f.Shelf == FileShelves.Inbox);
        VideoCount = _files.Count(f => f.Shelf == FileShelves.Video);
        Video2Count = _files.Count(f => f.Shelf == FileShelves.Video2);
        DumpCount = _files.Count(f => f.Shelf == FileShelves.Dump);

        IEnumerable<MediaFileVM> q = _files;
        if (!IsAll) q = q.Where(f => f.Shelf == Shelf);
        if (Kind != "all") q = q.Where(f => f.File.Kind == Kind);
        if (UnusedOnly) q = q.Where(f => !f.Filed);
        var s = Search.Trim();
        if (s.Length > 0) q = q.Where(f => f.File.Path.Contains(s, StringComparison.CurrentCultureIgnoreCase));
        var byName = StringComparer.CurrentCultureIgnoreCase;
        q = Sort switch
        {
            "location" => q.OrderBy(f => f.Folder, byName).ThenBy(f => f.Name, byName),
            "newest" => q.OrderByDescending(f => f.File.Mtime ?? "", StringComparer.Ordinal).ThenBy(f => f.Name, byName),
            "largest" => q.OrderByDescending(f => f.File.Size).ThenBy(f => f.Name, byName),
            _ => q.OrderBy(f => f.Name, byName),
        };
        var list = q.ToList();
        Sync(Files, list);
        // what is no longer shown is no longer selected (it moved to another shelf, or a filter hides it)
        var shown = list.ToHashSet();
        foreach (var f in _files) if (f.IsSelected && !shown.Contains(f)) f.IsSelected = false;
        if (_selection.Any(f => !shown.Contains(f))) SetSelection(_selection.Where(shown.Contains).ToList());
        var shelf = IsAll ? "" : $" · {FileShelves.Label(Shelf)}";
        Status = Selected is null ? "" : list.Count == _files.Count ? $"{LinkActions.Count(_files.Count, "file", "files")}{shelf}"
            : $"{list.Count:N0} of {LinkActions.Count(_files.Count, "file", "files")}{shelf}";
    }

    /// <summary>
    /// Make the shown list match <paramref name="next"/> by removing and inserting only what changed, so the list keeps
    /// its scroll position and selection (filters keep the order); a new order rebuilds it.
    /// </summary>
    private static void Sync(ObservableCollection<MediaFileVM> target, List<MediaFileVM> next)
    {
        var keep = next.ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        var have = target.ToHashSet();
        var j = 0;
        foreach (var x in next)
        {
            if (j < target.Count && ReferenceEquals(target[j], x)) { j++; continue; }
            if (have.Contains(x)) { Rebuild(); return; }
            target.Insert(j++, x);
        }
        return;

        void Rebuild()
        {
            target.Clear();
            foreach (var x in next) target.Add(x);
        }
    }

    /// <summary>The selection (the view tells), for the strip and the menus.</summary>
    public void SetSelection(List<MediaFileVM> selection)
    {
        _selection = selection;
        SelectedCount = selection.Count;
        AssignSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- IAssignHost: video and audio files become clips; pictures stay out --------------------------

    public int AssignCount => _selection.Count(f => !f.IsImage);
    public string AssignNoun => LinkActions.Count(AssignCount, "file", "files");
    public bool CatalogsOnly => false;
    public event EventHandler? AssignSelectionChanged;

    public Dictionary<long, int> Membership()
    {
        var map = new Dictionary<long, int>();
        foreach (var f in _selection.Where(f => !f.IsImage))
            foreach (var c in f.In) map[c.Id] = map.GetValueOrDefault(c.Id) + 1;
        return map;
    }

    public async Task<AssignOutcome> AssignAsync(CatalogRef target)
    {
        var files = _selection.Where(f => !f.IsImage).ToList();
        var pictures = _selection.Count - files.Count;
        var paths = files.Select(f => f.File.Path).ToList();
        var made = await Task.Run(() => Lib.Clips.AssignFiles(target.Id, paths));
        await RefreshMembershipAsync();
        if (pictures > 0) Shell.Toast($"{LinkActions.Count(pictures, "picture was", "pictures were")} left out: pictures go into a catalog's Gallery");
        return new AssignOutcome(made.Count, files.Count - made.Count, LinkActions.Count(made.Count, "file", "files"), "Added",
            made.Count == 0 ? null : async () =>
            {
                await Task.Run(() => Lib.Clips.Delete(made));
                await RefreshMembershipAsync();
                Apply();
                Shell.Toast("Taken back out", "ok");
            });
    }

    [RelayCommand]
    private void ToggleStrip() => ShowStrip = !ShowStrip;

    // ---- shelves --------------------------------------------------------------------------------------

    public static string ShelfName(string shelf) => shelf switch
    {
        FileShelves.Inbox => "the Inbox", FileShelves.Dump => "the Dump", _ => FileShelves.Label(shelf),
    };

    /// <summary>Put files on another shelf: they leave the one shown. The Dump shelf is the Dump page's. Can be undone.</summary>
    public Task MoveTo(IReadOnlyList<MediaFileVM> files, string shelf) => MoveEach(files.Select(f => (f, shelf)).ToList());

    /// <summary>Put each file on its own shelf (the shelf keys move a mixed selection both ways). Can be undone.</summary>
    public async Task MoveEach(IReadOnlyList<(MediaFileVM File, string To)> moves)
    {
        var moving = moves.Where(m => m.File.Shelf != m.To).DistinctBy(m => m.File.File.Path).ToList();
        if (moving.Count == 0) return;
        var before = moving.ToDictionary(m => m.File, m => m.File.Shelf);
        var paths = moving.Select(m => m.File.File.Path).ToList();
        var pid = ProfileId;
        var old = await Task.Run(() =>
        {
            var marks = Lib.Dump.MarksOf(paths);
            foreach (var g in moving.GroupBy(m => m.To))
            {
                var some = g.Select(m => m.File.File.Path).ToList();
                if (g.Key == FileShelves.Inbox) Lib.Dump.Unmark(some);
                else Lib.Dump.Mark(pid, some, g.Key);
            }
            return marks;
        });
        foreach (var (f, to) in moving) f.SetShelf(to);
        Apply();
        Shell.RefreshDumpCount();
        var targets = moving.Select(m => m.To).Distinct().ToList();
        var what = LinkActions.Count(moving.Count, "file", "files");
        Shell.Toast(targets.Count == 1 ? $"Moved {what} to {ShelfName(targets[0])}" : $"Moved {what} between Video and Video 2", "ok", "Undo", async () =>
        {
            await Task.Run(() =>
            {
                Lib.Dump.Unmark(paths);
                Lib.Dump.Restore(old);
            });
            foreach (var (f, s) in before) f.SetShelf(s);
            Apply();
            Shell.RefreshDumpCount();
        });
    }

    /// <summary>
    /// A shelf key on the selection: to the Dump; back from the Dump to the Inbox; or across to the other shelf
    /// (Video and Video 2; Inbox files go to Video; files on the Dump stay).
    /// </summary>
    public async Task ShelfKey(string action, IReadOnlyList<MediaFileVM> sel)
    {
        switch (action)
        {
            case "shelf.dump":
                await MoveTo(sel, FileShelves.Dump);
                break;
            case "shelf.restore":
                var dumped = sel.Where(f => f.Shelf == FileShelves.Dump).ToList();
                if (dumped.Count == 0) Shell.Toast("None of the selected files is on the Dump");
                else await MoveTo(dumped, FileShelves.Inbox);
                break;
            case "shelf.other":
                var moves = sel.Where(f => f.Shelf != FileShelves.Dump).Select(f => (f, f.Shelf == FileShelves.Video ? FileShelves.Video2 : FileShelves.Video)).ToList();
                if (moves.Count == 0) Shell.Toast($"Those files are on the Dump: {KeyMap.Display(KeyMap.Find("shelf.restore")!)} puts them back in the Inbox");
                else await MoveEach(moves);
                break;
        }
    }

    // ---- folders --------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task AddFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Add a media folder", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        long last = 0;
        foreach (var path in dlg.FolderNames) last = Lib.Folders.AddFolder(ProfileId, path);
        await ActivateAsync();
        Selected = Folders.FirstOrDefault(f => f.Id == last) ?? Selected;
        if (Selected is not null) await Scan(Selected);
    }

    [RelayCommand]
    private async Task Scan(FolderVM? folder)
    {
        folder ??= Selected;
        if (folder is null || Busy) return;
        Busy = true;
        Status = $"Scanning {folder.Label}…";
        try
        {
            var progress = new Progress<int>(n => Status = $"Scanning {folder.Label}… {n:N0} files");
            var f = folder.Folder;
            var n = await Task.Run(() => new LibraryScanner(Lib).Scan(f, progress));
            Shell.Toast($"{folder.Label}: {LinkActions.Count(n, "media file", "media files")}", "ok");
            await ActivateAsync();
        }
        catch (Exception e) { Shell.Toast(e.Message, "error"); Status = ""; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task ScanAll()
    {
        foreach (var f in Folders.Where(f => f.Exists).ToList()) await Scan(f);
    }

    /// <summary>Whether the folder's scans take its sub-folders too; scans it again so the list follows.</summary>
    public async Task SetRecursive(FolderVM folder, bool on)
    {
        if (folder.Recursive == on) return;
        if (Busy)
        {
            folder.Refresh(folder.Folder); // the switch goes back
            Shell.Toast("A scan is running. Try again when it is done.", "error");
            return;
        }
        folder.Folder.Recursive = on;
        Lib.Folders.UpdateFolder(folder.Folder);
        folder.Refresh(folder.Folder);
        if (folder.Exists) await Scan(folder);
        else Shell.Toast("The folder can't be reached; it is scanned again when it can.", "error");
    }

    public async Task Remove(FolderVM f)
    {
        if (!await Dialogs.Confirm($"Remove “{f.Label}” from the folder list?", "Only the folder entry and its file index are removed. Files on disk and catalog clips are not touched.", "Remove")) return;
        Lib.Folders.RemoveFolder(f.Id);
        await ActivateAsync();
    }

    public async Task Rename(FolderVM f)
    {
        var label = await Dialogs.Prompt("Folder label", "Label", f.Label);
        if (string.IsNullOrWhiteSpace(label)) return;
        f.Folder.Label = label.Trim();
        Lib.Folders.UpdateFolder(f.Folder);
        f.Refresh(f.Folder);
        await LoadFiles(); // the Location column starts with the label
    }

    // ---- files ----------------------------------------------------------------------------------------

    public void Play(MediaFileVM file)
    {
        var playable = Files.Where(x => !x.IsImage).ToList();
        var i = playable.IndexOf(file);
        if (i < 0) { Reveal(file); return; }
        PlayerWindow.Play(playable.Select(x => new ClipVM(x.ToClip())).ToList(), i, null);
    }

    public static void Reveal(MediaFileVM file)
    {
        try { Process.Start("explorer.exe", $"/select,\"{file.File.Path}\""); } catch { }
    }

    /// <summary>Deletes the files themselves (Recycle Bin) after asking; clips that played them leave every catalog.</summary>
    public async Task DeleteFromDisk(IReadOnlyList<MediaFileVM> files)
    {
        var gone = await FileActions.DeleteFromDiskAsync(files.Select(f => f.File.Path).ToList());
        if (gone.Count > 0) await ActivateAsync(); // fresh counts; the file list reloads with the selection
    }

    /// <summary>File with the catalog picker (when the strip is hidden).</summary>
    public async Task AddToCatalog(IReadOnlyList<MediaFileVM> files)
    {
        var media = files.Where(f => !f.IsImage).ToList();
        if (media.Count == 0) { Shell.Toast("Select video or audio files first.", "error"); return; }
        var target = await CatalogPicker.PickAsync(ProfileId, $"Add {LinkActions.Count(media.Count, "file", "files")} to…");
        if (target is null) return;
        var made = await Task.Run(() => Lib.Clips.AssignFiles(target.Value.Id, media.Select(f => f.File.Path).ToList()));
        Shell.Toast(made.Count == 0 ? $"Already in “{target.Value.Name}”" : $"Added {LinkActions.Count(made.Count, "file", "files")} to “{target.Value.Name}”", "ok");
        await RefreshMembershipAsync();
    }
}
