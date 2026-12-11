using System.IO;
using System.Windows;
using BasicMedia.Core;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;
using Microsoft.Win32;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// Plain copies of the app's pictures, for use outside the app: the pictures in the store are sealed
/// (<see cref="Core.Data.AssetVault"/>), so "Show in folder" would only show files nothing else can open.
/// </summary>
public static class PictureExport
{
    private static Library Lib => App.Lib;
    private static ShellVM Shell => ShellVM.Instance;

    /// <summary>Save one picture where the user picks.</summary>
    public static async Task SaveCopyAsync(string? src)
    {
        var file = ImageLoader.ResolveFile(src);
        if (file is null || !File.Exists(file))
        {
            Shell.Toast("This picture's file is missing", "error");
            return;
        }
        // a picture in the store: the name it had (a hidden name says nothing), with the ending its bytes say when it has none
        var name = src is not null && !Core.Data.AssetStore.IsExternal(src)
            ? await Task.Run(() => Lib.Pictures.FileNameOf(Lib.Store.NameOf(src), file))
            : Path.GetFileName(file);
        var ext = Path.GetExtension(name);
        var dlg = new SaveFileDialog
        {
            Title = "Save a copy of the picture",
            FileName = name,
            Filter = ext.Length > 1 ? $"{ext.TrimStart('.').ToUpperInvariant()} picture|*{ext}|All files|*.*" : "All files|*.*",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        var target = dlg.FileName;
        if (await InsideData(target)) return;
        try
        {
            await Task.Run(() => Lib.Vault.Export(file, target));
            Shell.Toast($"Saved a copy: {Path.GetFileName(target)}", "ok", "Show", () =>
            {
                LinkActions.Reveal(target);
                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not save the copy: {e.Message}", "error");
        }
    }

    /// <summary>Copies of pictures in a folder the user picks (one picture: a file name to save as).</summary>
    public static async Task ExportAsync(IReadOnlyList<string> sources)
    {
        if (sources.Count == 0) return;
        if (sources.Count == 1)
        {
            await SaveCopyAsync(sources[0]);
            return;
        }
        var dlg = new OpenFolderDialog { Title = $"Export {sources.Count} pictures to" };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        var dir = dlg.FolderName;
        if (await InsideData(dir)) return;
        // store paths as they are: the export names each picture from the name it had
        var files = sources.Select(s => new Core.Data.PictureFile(s, "")).ToList();
        var report = await Task.Run(() => Lib.Pictures.Export(files, dir));
        Report(report, dir);
    }

    /// <summary>Every picture of the current profile, sorted into folders by catalog, in a new folder under one the user picks.</summary>
    public static async Task<bool> ExportProfileAsync(Action<string>? status = null)
    {
        if (Shell.Profile is not { } profile) return false;
        var files = await Task.Run(() => Lib.Pictures.ForProfile(profile.Id));
        if (files.Count == 0)
        {
            await Dialogs.Info("No pictures", "This profile has no pictures yet: no gallery pictures, covers or screenshots.");
            return false;
        }
        var dlg = new OpenFolderDialog { Title = $"Export {files.Count:N0} pictures: pick where to put them" };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return false;
        if (await InsideData(dlg.FolderName)) return false;
        var root = Path.Combine(dlg.FolderName, $"BasicMedia pictures {DateTime.Now:yyyy-MM-dd HHmm}");
        for (var i = 2; Directory.Exists(root) || File.Exists(root); i++) root = Path.Combine(dlg.FolderName, $"BasicMedia pictures {DateTime.Now:yyyy-MM-dd HHmm} ({i})");
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => status?.Invoke($"Exporting… {p.Done:N0} / {p.Total:N0}"));
            var report = await Task.Run(() => Lib.Pictures.Export(files, root, progress));
            Report(report, root);
            return true;
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not export the pictures: {e.Message}", "error");
            return false;
        }
    }

    /// <summary>Copies inside the data folder would sit among the encrypted ones (and be encrypted by the next sweep).</summary>
    public static async Task<bool> InsideData(string path)
    {
        var data = Path.GetFullPath(App.Paths.DataDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(data, StringComparison.OrdinalIgnoreCase)) return false;
        await Dialogs.Info("Pick another folder", "That folder is inside BasicMedia's data folder. Pick a folder outside it for the copies.");
        return true;
    }

    private static void Report(Core.Data.PictureExportReport r, string dir)
    {
        foreach (var e in r.Errors) App.Log(new IOException("Export: " + e));
        var text = $"Exported {LinkActions.Count(r.Exported, "picture", "pictures")}";
        if (r.Missing > 0) text += $" · {r.Missing:N0} missing";
        if (r.Failed > 0) text += $" · {r.Failed:N0} could not be opened";
        Shell.Toast(text, r.Failed > 0 ? "error" : "ok", "Show", () =>
        {
            LinkActions.Reveal(dir);
            return Task.CompletedTask;
        });
    }
}
