using System.IO;
using System.Windows;
using System.Windows.Interop;
using BasicMedia.Core.Data;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>Settings › Storage: comics kept in the library (encrypted), and hiding the data folder's file names.</summary>
public sealed partial class SettingsVM
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanMoveComics), nameof(CanHideNames))] private bool _storeBusy;
    [ObservableProperty] private string _comicsText = "";
    [ObservableProperty] private string _comicsButton = "Move comics into the library…";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanMoveComics))] private bool _hasComicsToMove;
    [ObservableProperty] private string _namesText = "";
    [ObservableProperty] private string _namesButton = "Hide file names…";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanHideNames))] private bool _hasNamesToHide = true;
    public bool CanMoveComics => !StoreBusy && HasComicsToMove;
    public bool CanHideNames => !StoreBusy && HasNamesToHide;

    private async Task LoadStore()
    {
        try
        {
            var (plan, left, names, hidden) = await Task.Run(() =>
                (Lib.ChapterFiles.Plan(), Lib.ChapterFiles.Leftovers().Count, Lib.Store.NameCounts(), Lib.Store.HideNames));
            var outside = plan.Chapters - plan.Missing;
            var leftText = left == 0 ? "" : $" {LinkActions.Count(left, "file", "files")} moved earlier {(left == 1 ? "is" : "are")} still in {(left == 1 ? "its" : "their")} old folder: moving again removes {(left == 1 ? "it" : "them")}.";
            ComicsText = plan.Chapters + plan.Stored == 0
                ? "No comics yet. Moving comics into the library encrypts their chapters in the data folder: only BasicMedia can open them, and a comic's Export gets them back out as ordinary files."
                : outside > 0
                    ? $"{LinkActions.Count(outside, "chapter", "chapters")} ({MediaFileVM.Bytes(plan.Bytes)}) {(outside == 1 ? "is" : "are")} in your folders, where any app can open {(outside == 1 ? "it" : "them")}"
                      + (plan.Stored > 0 ? $"; {plan.Stored:N0} {(plan.Stored == 1 ? "is" : "are")} kept in the library, encrypted." : ".")
                      + (plan.Missing > 0 ? $" {LinkActions.Count(plan.Missing, "chapter isn't", "chapters aren't")} where {(plan.Missing == 1 ? "it was" : "they were")}." : "") + leftText
                    : $"{(plan.Stored == 1 ? "The chapter is" : $"All {plan.Stored:N0} chapters are")} kept in the library, encrypted: only BasicMedia can open them. "
                      + "A comic's Export makes copies anyone can open. Chapters from web pages are saved there too."
                      + (plan.Missing > 0 ? $" {LinkActions.Count(plan.Missing, "chapter isn't", "chapters aren't")} where {(plan.Missing == 1 ? "it was" : "they were")}." : "") + leftText;
            HasComicsToMove = outside > 0 || left > 0;
            ComicsButton = outside > 0 ? $"Move {LinkActions.Count(outside, "chapter", "chapters")}…" : left > 0 ? "Remove the old files…" : "Move comics into the library…";

            var named = names.Named + names.NamedThumbs;
            NamesText = !hidden
                ? "Files in the data folder are named after what they are: folders per catalog and comic, names like “cover.jpg” and “Series - Ch 0012.cbz”. "
                  + "Hiding the names gives every file a random name with no ending, so nothing outside BasicMedia tells what a file is."
                : named == 0
                    ? $"Hidden: {(names.Hidden == 1 ? "the file" : $"all {names.Hidden:N0} files")} in the data folder {(names.Hidden == 1 ? "has" : "have")} random names with no ending, and new ones get them too. "
                      + "Exports name their copies properly."
                    : $"Hidden for new files; {LinkActions.Count(named, "file still has its", "files still have their")} readable name. Hide them again to finish.";
            HasNamesToHide = !hidden || named > 0;
            NamesButton = !hidden ? "Hide file names…" : named > 0 ? $"Hide {LinkActions.Count(named, "name", "names")}…" : "Names are hidden";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            App.Log(e);
            ComicsText = NamesText = $"Could not check the data folder: {e.Message}";
        }
    }

    // ---- comics into the library ---------------------------------------------------------------------

    [RelayCommand]
    private async Task MoveComics()
    {
        if (StoreBusy) return;
        StoreBusy = true;
        try { await MoveComicsAsync(); }
        finally
        {
            StoreBusy = false;
            await LoadStore();
            await LoadPictures();
        }
    }

    private async Task MoveComicsAsync()
    {
        var (plan, left) = await Task.Run(() => (Lib.ChapterFiles.Plan(), Lib.ChapterFiles.Leftovers().Count));
        var outside = plan.Chapters - plan.Missing;
        if (outside == 0 && left == 0)
        {
            await Dialogs.Info("Nothing to move", plan.Missing > 0
                ? "The chapters still listed in your folders aren't where they were: there's nothing to move."
                : "Every chapter is already kept in the library.");
            return;
        }
        var dataRoot = Path.GetPathRoot(Path.GetFullPath(App.Paths.DataDir)) ?? App.Paths.DataDir;
        long free;
        try { free = new DriveInfo(dataRoot).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { free = long.MaxValue; }
        var need = (long)(plan.Bytes * 1.02) + (256L << 20);
        if (outside > 0 && free < need)
        {
            await Dialogs.Info("Not enough space",
                $"The chapters take {MediaFileVM.Bytes(plan.Bytes)}; {dataRoot} has {MediaFileVM.Bytes(free)} free. Make room on {dataRoot} (the data folder's drive) and try again.");
            return;
        }

        var f = new Form();
        if (outside > 0)
        {
            f.Note($"{LinkActions.Count(outside, "chapter", "chapters")} of {LinkActions.Count(plan.Comics, "comic", "comics")} ({MediaFileVM.Bytes(plan.Bytes)}) "
                   + $"{(outside == 1 ? "moves" : "move")} into BasicMedia's data folder on {dataRoot} ({MediaFileVM.Bytes(free)} free), each one encrypted. "
                   + "Then only BasicMedia can open them; a comic's Export (its ⋯ menu) makes copies anyone can open, properly named.");
            f.Note("Each chapter is encrypted into a copy, the copy is read back and checked, and only then is the original removed: stopping or a crash loses nothing, "
                   + "and what is moved stays moved. A folder of pictures becomes one encrypted .cbz.");
            f.Note("Chapters you get from web pages are saved in the library from now on. Chapters you add from your folders later stay there until you move them too.");
            if (plan.Missing > 0) f.Note($"{LinkActions.Count(plan.Missing, "chapter isn't", "chapters aren't")} where {(plan.Missing == 1 ? "it was" : "they were")}, so {(plan.Missing == 1 ? "it stays" : "they stay")} as {(plan.Missing == 1 ? "it is" : "they are")}.");
        }
        if (left > 0) f.Note($"{LinkActions.Count(left, "file", "files")} moved earlier {(left == 1 ? "is" : "are")} still in {(left == 1 ? "its" : "their")} old folder and {(left == 1 ? "is" : "are")} removed too.");
        var forGood = f.Check("Delete the originals for good", false,
            "Off: they go to the Recycle Bin, where other apps can still open them until it's emptied. On: they're deleted straight away and can't be brought back.");
        if (!await Dialogs.Show(outside > 0 ? "Move comics into the library?" : "Remove the old files?", f.Panel,
                outside > 0 ? $"Move {LinkActions.Count(outside, "chapter", "chapters")}" : "Remove", width: 600)) return;
        var deleteForGood = forGood();

        string? copy;
        try { copy = await Task.Run(() => Lib.FileRefs.Backup("before-moving-comics", keep: 3)); }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Nothing was moved: the library couldn't be copied first ({e.Message})", "error");
            return;
        }

        var owner = Application.Current.MainWindow is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        var dispatcher = Application.Current.Dispatcher;
        IReadOnlyCollection<string> Remove(IReadOnlyList<string> files)
        {
            if (!deleteForGood) return dispatcher.Invoke(() => FileActions.Recycle(files, owner)); // the shell's own UI belongs on the UI thread
            var gone = new List<string>();
            foreach (var file in files)
                try
                {
                    if (File.Exists(file))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    gone.Add(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
            return gone;
        }

        MoveReport r;
        try
        {
            r = await Busy.RunAsync(outside > 0 ? "Moving comics into the library" : "Removing the old files", "Each chapter is checked before its original goes.", (report, ct) =>
                Lib.ChapterFiles.MoveIn(Remove, new SyncProgress<MoveProgress>(p =>
                    report($"Chapter {p.Done:N0} of {p.Total:N0} · {MediaFileVM.Bytes(p.Bytes)} of {MediaFileVM.Bytes(p.TotalBytes)}",
                        p.TotalBytes > 0 ? (double)p.Bytes / p.TotalBytes : (double)p.Done / Math.Max(1, p.Total))), ct));
        }
        catch (Exception e)
        {
            App.Log(e);
            await Dialogs.Info("The move stopped", $"Something went wrong: {e.Message}\n\nWhat was moved before stays moved; the rest is where it was. A copy of the library from before was saved in the backups folder.");
            return;
        }
        foreach (var e in r.Errors) App.Log(new IOException("Move comics: " + e));
        ImageLoader.Clear();

        var lines = new List<string>();
        lines.Add(r.Moved > 0
            ? $"{LinkActions.Count(r.Moved, "chapter is", "chapters are")} ({MediaFileVM.Bytes(r.Bytes)}) kept in the library now, encrypted."
            : "No chapter was moved.");
        if (r.Removed > 0) lines.Add(deleteForGood
            ? $"{LinkActions.Count(r.Removed, "original was", "originals were")} deleted."
            : $"{LinkActions.Count(r.Removed, "original went", "originals went")} to the Recycle Bin: empty it to get rid of the copies other apps can open.");
        if (r.Kept > 0) lines.Add($"{LinkActions.Count(r.Kept, "original", "originals")} couldn't be removed (in use?): press the button again later to remove {(r.Kept == 1 ? "it" : "them")}.");
        if (r.Missing > 0) lines.Add($"{LinkActions.Count(r.Missing, "chapter wasn't", "chapters weren't")} found where {(r.Missing == 1 ? "it was" : "they were")}.");
        if (r.Failed > 0) lines.Add($"{LinkActions.Count(r.Failed, "chapter", "chapters")} couldn't be read and stayed where {(r.Failed == 1 ? "it was" : "they were")} (details in the log).");
        if (r.Stopped) lines.Add("Stopped: the rest is where it was. Press the button again to go on.");
        lines.Add($"A copy of the library from before was saved first ({Path.GetFileName(copy)}, in the backups folder).");
        await Dialogs.Info(r.Stopped ? "Moving stopped" : r.Failed > 0 ? "Moved, with problems" : "Comics moved", string.Join("\n\n", lines));
    }

    // ---- hiding names ------------------------------------------------------------------------------

    [RelayCommand]
    private async Task HideNames()
    {
        if (StoreBusy) return;
        StoreBusy = true;
        try { await HideNamesAsync(); }
        finally
        {
            StoreBusy = false;
            await LoadStore();
        }
    }

    private async Task HideNamesAsync()
    {
        var names = await Task.Run(() => Lib.Store.NameCounts());
        var f = new Form();
        f.Note("Every file BasicMedia keeps in its data folder (pictures, covers, screenshots, comics' chapters, link thumbnails) gets a random name with no ending, "
               + "in folders named by two letters, so nothing outside BasicMedia tells what a file is. New files get such names too, from then on.");
        f.Note("BasicMedia keeps each file's real name in the library, so exports (pictures, comics) name their copies properly.");
        f.Note("Each file gets its new name before its old one goes, and the library follows in one step at a time: stopping or a crash loses nothing. "
               + "The library's own files (library.db, its key, the logs) keep their names.");
        if (!await Dialogs.Show("Hide the file names?", f.Panel,
                names.Named + names.NamedThumbs > 0 ? $"Hide {LinkActions.Count(names.Named + names.NamedThumbs, "name", "names")}" : "Hide names", width: 600)) return;
        HideReport r;
        try
        {
            r = await Busy.RunAsync("Hiding file names", null, (report, ct) =>
                Lib.Store.HideAll(new SyncProgress<(int Done, int Total)>(p => report($"File {p.Done:N0} of {p.Total:N0}", (double)p.Done / Math.Max(1, p.Total))), ct));
        }
        catch (OperationCanceledException)
        {
            ImageLoader.Clear();
            Shell.Toast("Stopped: the names hidden so far stay hidden; press the button again to go on", "info");
            return;
        }
        catch (Exception e)
        {
            App.Log(e);
            ImageLoader.Clear();
            await Dialogs.Info("Hiding names stopped", $"Something went wrong: {e.Message}\n\nEvery file still opens: the names hidden so far stay hidden, the rest keep theirs.");
            return;
        }
        foreach (var e in r.Errors) App.Log(new IOException("Hide names: " + e));
        ImageLoader.Clear();
        var text = $"Hid {LinkActions.Count(r.Renamed + r.Thumbs, "file name", "file names")}";
        if (r.Failed > 0) text += $" · {r.Failed:N0} couldn't be renamed (in use?): press the button again later";
        if (r.Missing > 0) text += $" · {r.Missing:N0} files were already missing";
        Shell.Toast(text, r.Failed > 0 ? "error" : "ok");
    }

    /// <summary>An <see cref="IProgress{T}"/> that reports on the thread doing the work (<see cref="Busy"/> crosses to the UI).</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
