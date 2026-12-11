using System.IO;
using System.Windows;
using BasicMedia.Core;
using BasicMedia.Core.Comics;
using BasicMedia.Desktop.ViewModels;
using Microsoft.Win32;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// Plain, properly named copies of comics' chapters for use outside the app: the chapters kept in the library are
/// encrypted under names that say nothing, so this is how to get a comic back out.
/// </summary>
public static class ComicExport
{
    private static Library Lib => App.Lib;
    private static ShellVM Shell => ShellVM.Instance;

    /// <summary>
    /// Asks how (.cbz files or folders of pictures) and where, then copies the chapters of the comics — all of them,
    /// or only <paramref name="chapterIds"/> of one comic — each comic into a folder named after it.
    /// </summary>
    public static async Task ExportAsync(IReadOnlyList<long> comicIds, IReadOnlyCollection<long>? chapterIds = null)
    {
        if (comicIds.Count == 0) return;
        var comics = comicIds.Select(id => Lib.Catalogs.Get(id)).OfType<Core.Models.Catalog>().ToList();
        if (comics.Count == 0) return;
        var counts = comics.ToDictionary(c => c.Id, c => Lib.Chapters.ForCatalog(c.Id).Count);
        var total = chapterIds?.Count ?? counts.Values.Sum();
        if (total == 0)
        {
            Shell.Toast(comics.Count == 1 ? "This comic has no chapters to export" : "These comics have no chapters to export", "info");
            return;
        }

        var one = comics.Count == 1;
        var f = new Form();
        var example = CbzWriter.FileName(comics[0].Name, 1, "");
        f.Note(one
            ? $"Copies anyone can open, in a folder named “{CbzWriter.SafeName(comics[0].Name, 120)}”: one file per chapter, named like “{example}”."
            : $"Copies anyone can open, each comic in a folder named after it: one file per chapter, named like “{example}”.");
        var shape = f.Segments("Save each chapter as", [("cbz", ".cbz file"), ("folder", "Folder of pictures")], Prefs.Get("comic.exportAs") == "folder" ? "folder" : "cbz");
        f.Note("Nothing in the library changes. A name already in the folder gets a number: nothing is overwritten.");
        var what = chapterIds is not null ? LinkActions.Count(total, "chapter", "chapters") : one ? $"“{LinkActions.Short(comics[0].Name, 60)}”" : $"{comics.Count:N0} comics";
        if (!await Dialogs.Show($"Export {what}", f.Panel, "Pick a folder…", width: 560,
                subtitle: chapterIds is null ? LinkActions.Count(total, "chapter", "chapters") : null)) return;
        var asFolders = shape() == "folder";
        Prefs.Set("comic.exportAs", asFolders ? "folder" : "cbz");

        var dlg = new OpenFolderDialog { Title = one ? $"Export “{comics[0].Name}” to" : $"Export {comics.Count:N0} comics to" };
        if (dlg.ShowDialog(Application.Current.MainWindow) != true) return;
        var root = dlg.FolderName;
        if (await PictureExport.InsideData(root)) return;

        try
        {
            var reports = await Busy.RunAsync($"Exporting {what}", root, (report, ct) =>
            {
                var list = new List<Core.Data.ComicExportReport>();
                var done = 0;
                foreach (var comic in comics)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = done;
                    var progress = new SyncProgress<(int Done, int Total)>(p =>
                        report($"{LinkActions.Short(comic.Name, 50)}: chapter {p.Done:N0} of {p.Total:N0}", (double)(before + p.Done) / total));
                    list.Add(Lib.ChapterFiles.Export(comic.Id, chapterIds, root, asFolders, progress, ct));
                    done += chapterIds?.Count ?? counts[comic.Id];
                }
                return list;
            });
            var exported = reports.Sum(r => r.Exported);
            var missing = reports.Sum(r => r.Missing);
            var failed = reports.Sum(r => r.Failed);
            foreach (var e in reports.SelectMany(r => r.Errors)) App.Log(new IOException("Comic export: " + e));
            var text = $"Exported {LinkActions.Count(exported, "chapter", "chapters")}";
            if (missing > 0) text += $" · {missing:N0} missing";
            if (failed > 0) text += $" · {failed:N0} could not be read (details in the log)";
            var show = reports.Count == 1 ? reports[0].Folder : root;
            Shell.Toast(text, failed > 0 ? "error" : "ok", "Show", () =>
            {
                LinkActions.Reveal(show);
                return Task.CompletedTask;
            });
        }
        catch (OperationCanceledException)
        {
            Shell.Toast("Export stopped: the chapters copied so far are in the folder", "info", "Show", () =>
            {
                LinkActions.Reveal(root);
                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not export: {e.Message}", "error");
        }
    }

    /// <summary>An <see cref="IProgress{T}"/> that reports on the thread doing the work (the dialog's own report crosses to the UI).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
