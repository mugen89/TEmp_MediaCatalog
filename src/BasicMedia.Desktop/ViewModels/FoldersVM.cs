using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using BasicMedia.Core;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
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
    public string Meta => !Folder.Exists ? "not reachable" : Folder.LastScanAt is null ? "not scanned yet" : $"{Folder.FileCount} files · scanned {Core.Data.Iso.Ago(Folder.LastScanAt)}";
    public bool IsShared => Folder.ProfileId is null;
    public void Refresh(LibraryFolder f) { Folder = f; OnPropertyChanged(string.Empty); }
}

public sealed partial class MediaFileVM(MediaFile f, string? root = null) : ObservableObject
{
    public MediaFile File { get; } = f;
    public string Name => File.Name;
    public string Glyph_ => File.Kind switch { "audio" => Glyph.Music, "image" => Glyph.Photo, _ => Glyph.Video };
    public string Ext => File.Ext.ToUpperInvariant();
    public string SizeText => Bytes(File.Size);

    /// <summary>The file's sub-folder inside the scanned folder ("" at its top level); the full folder when outside it.</summary>
    public string Folder
    {
        get
        {
            var dir = System.IO.Path.GetDirectoryName(File.Path) ?? "";
            if (root is null) return dir;
            var rel = System.IO.Path.GetRelativePath(root, dir);
            return rel == "." ? "" : rel.StartsWith("..", StringComparison.Ordinal) ? dir : rel;
        }
    }
    public string UsedText => File.UsedIn == 0 ? "" : $"in {File.UsedIn} catalog{(File.UsedIn == 1 ? "" : "s")}";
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

/// <summary>The folder list that brings media in: add folders, scan them, send files to catalogs.</summary>
public sealed partial class FoldersVM : PageVM
{
    public override string NavKey => "folders";
    public override string Title => "Folders";

    public ObservableCollection<FolderVM> Folders { get; } = [];
    public ObservableCollection<MediaFileVM> Files { get; } = [];
    private List<MediaFileVM> _files = [];

    [ObservableProperty] private FolderVM? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _kind = "all";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _unusedOnly;

    public override Task ActivateAsync()
    {
        var keep = Selected?.Id;
        Folders.Clear();
        foreach (var f in Lib.Folders.Folders(ProfileId)) Folders.Add(new FolderVM(f));
        Selected = Folders.FirstOrDefault(f => f.Id == keep) ?? Folders.FirstOrDefault();
        return Task.CompletedTask;
    }

    partial void OnSelectedChanged(FolderVM? value) => _ = LoadFiles();
    partial void OnSearchChanged(string value) => Apply();
    partial void OnKindChanged(string value) => Apply();
    partial void OnUnusedOnlyChanged(bool value) => Apply();

    private async Task LoadFiles()
    {
        if (Selected is null) { _files = []; Apply(); return; }
        var id = Selected.Id;
        var root = Selected.Path_;
        var files = await Task.Run(() => Lib.Folders.Files(id));
        _files = files.Select(f => new MediaFileVM(f, root)).ToList();
        Apply();
    }

    private void Apply()
    {
        IEnumerable<MediaFileVM> q = _files;
        if (Kind != "all") q = q.Where(f => f.File.Kind == Kind);
        if (UnusedOnly) q = q.Where(f => f.File.UsedIn == 0);
        var s = Search.Trim();
        if (s.Length > 0) q = q.Where(f => f.File.Path.Contains(s, StringComparison.CurrentCultureIgnoreCase));
        Files.Clear();
        foreach (var f in q.Take(5000)) Files.Add(f);
        Status = Selected is null ? "" : $"{Files.Count} of {_files.Count} files";
    }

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
            var progress = new Progress<int>(n => Status = $"Scanning {folder.Label}… {n} files");
            var f = folder.Folder;
            var n = await Task.Run(() => new LibraryScanner(Lib).Scan(f, progress));
            Shell.Toast($"{folder.Label}: {n} media files", "ok");
            await ActivateAsync();
            await LoadFiles();
        }
        catch (Exception e) { Shell.Toast(e.Message, "error"); Status = ""; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task ScanAll()
    {
        foreach (var f in Folders.Where(f => f.Exists).ToList()) await Scan(f);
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
    }

    public void Play(MediaFileVM file)
    {
        var playable = Files.Where(x => x.File.Kind != "image").ToList();
        var i = playable.IndexOf(file);
        if (i < 0) { Reveal(file); return; }
        PlayerWindow.Play(playable.Select(x => new ClipVM(x.ToClip())).ToList(), i, null);
    }

    public static void Reveal(MediaFileVM file)
    {
        try { Process.Start("explorer.exe", $"/select,\"{file.File.Path}\""); } catch { }
    }

    /// <summary>Put files on the Dump, to file into catalogs later (the files stay where they are). Can be undone.</summary>
    public async Task SendToDump(IReadOnlyList<MediaFileVM> files)
    {
        if (files.Count == 0) return;
        var pid = ProfileId;
        var paths = files.Select(f => f.File.Path).ToList();
        var (n, fresh) = await Task.Run(() =>
        {
            var before = Lib.Dump.Files(pid).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = paths.Where(p => !before.Contains(Path.GetFullPath(p))).Select(Path.GetFullPath).ToList();
            return (Lib.Dump.Mark(pid, paths), added);
        });
        Shell.RefreshDumpCount();
        if (n == 0) { Shell.Toast(files.Count == 1 ? "Already on the Dump" : "Already on the Dump, all of them"); return; }
        Shell.Toast($"Put {LinkActions.Count(n, "file", "files")} on the Dump", "ok", "Undo", async () =>
        {
            await Task.Run(() => Lib.Dump.Unmark(fresh));
            Shell.RefreshDumpCount();
        });
    }

    /// <summary>Deletes the files themselves (Recycle Bin) after asking; clips that played them leave every catalog.</summary>
    public async Task DeleteFromDisk(IReadOnlyList<MediaFileVM> files)
    {
        var gone = await FileActions.DeleteFromDiskAsync(files.Select(f => f.File.Path).ToList());
        if (gone.Count > 0) await ActivateAsync(); // fresh counts; the file list reloads with the selection
    }

    public async Task AddToCatalog(IReadOnlyList<MediaFileVM> files)
    {
        var media = files.Where(f => f.File.Kind != "image").ToList();
        if (media.Count == 0) { Shell.Toast("Select video or audio files first.", "error"); return; }
        var target = await CatalogPicker.PickAsync(ProfileId, $"Add {media.Count} file{(media.Count == 1 ? "" : "s")} to…");
        if (target is null) return;
        var n = Lib.Clips.AddFiles(target.Value.Id, media.Select(f => f.File.Path));
        Shell.Toast($"Added {n} file{(n == 1 ? "" : "s")} to “{target.Value.Name}”", "ok");
        await LoadFiles();
    }
}
