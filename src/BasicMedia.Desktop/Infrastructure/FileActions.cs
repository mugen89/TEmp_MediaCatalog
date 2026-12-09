using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>What the catalog pages, the Dump and Folders do to files on disk the same way.</summary>
public static class FileActions
{
    /// <summary>
    /// Deletes the original files after asking: they go to the Recycle Bin, and every clip that played them (in any
    /// catalog, playlist or profile), their Dump marks and their rows in the folder index are removed. Returns the
    /// files that are gone (empty when cancelled).
    /// </summary>
    public static async Task<List<string>> DeleteFromDiskAsync(IReadOnlyCollection<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return [];
        var clips = await Task.Run(() => App.Lib.FileRefs.ClipsUsing(list));
        var present = list.Count(File.Exists);
        var what = list.Count == 1 ? $"“{LinkActions.Short(Path.GetFileName(list[0]), 70)}”" : $"{list.Count:N0} files";
        var where = present == 0
            ? (list.Count == 1 ? "The file is already gone from the disk, so this only takes it out of the library." : "These files are already gone from the disk, so this only takes them out of the library.")
            : (list.Count == 1 ? "The file goes to the Recycle Bin." : $"{(present == list.Count ? "They" : $"{present:N0} of them")} go to the Recycle Bin.")
              + " Where Windows can't recycle (some network and USB drives), it asks before deleting for good.";
        var used = clips == 0 ? "" : $"\n\n{clips:N0} clip{(clips == 1 ? " plays" : "s play")} {(list.Count == 1 ? "it" : "them")} and will be removed too, with ratings, notes, screenshots and bookmarks. The Dump and Folders forget {(list.Count == 1 ? "it" : "them")} as well.";
        if (!await Dialogs.Confirm(list.Count == 1 ? "Delete the file from disk?" : $"Delete {list.Count:N0} files from disk?", $"{what}: {where}{used}",
                list.Count == 1 ? "Delete file" : "Delete files")) return [];

        var (saved, copy) = await BackUpFirstAsync(clips);
        if (!saved) return [];
        var owner = Application.Current.MainWindow is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        var gone = Recycle(list, owner);
        if (gone.Count > 0) await Task.Run(() => App.Lib.FileRefs.Forget(gone));
        var kept = list.Count - gone.Count;
        if (kept == 0) Done(gone.Count == 1 ? $"Deleted “{LinkActions.Short(Path.GetFileName(gone[0]), 50)}”" : $"Deleted {gone.Count:N0} files", "ok", copy);
        else if (gone.Count == 0) ShellVM.Instance.Toast("Nothing was deleted: the file is in use or the deletion was cancelled.", "error");
        else Done($"Deleted {gone.Count:N0} files; {kept:N0} stayed (in use, or the deletion was cancelled).", "error", copy);
        ShellVM.Instance.RefreshDumpCount();
        return gone;
    }

    /// <summary>
    /// Takes files out of the library after asking: they come off the Dump, and every clip that plays them (in any
    /// catalog, playlist or profile) goes too. The files stay on disk unless the box to recycle them is ticked. Returns
    /// false when cancelled.
    /// </summary>
    public static async Task<bool> DeleteFromLibraryAsync(IReadOnlyCollection<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return false;
        var clips = await Task.Run(() => App.Lib.FileRefs.ClipsUsing(list));
        var one = list.Count == 1;
        var what = one ? $"“{LinkActions.Short(Path.GetFileName(list[0]), 70)}”" : $"These {list.Count:N0} files";
        var f = new Form();
        f.Note(clips == 0
            ? $"{what} {(one ? "comes" : "come")} off the Dump. No catalog or playlist plays {(one ? "it" : "them")}."
            : $"{what} {(one ? "comes" : "come")} off the Dump, and {(clips == 1 ? "the clip that plays it leaves its catalog" : $"the {clips:N0} clips that play {(one ? "it" : "them")} leave their catalogs and playlists")}, "
              + "with ratings, notes, screenshots and bookmarks.");
        var recycle = f.Check(one ? "Also send the file to the Recycle Bin" : "Also send the files to the Recycle Bin", false,
            one ? "Leave this off to keep the file on disk: only the library forgets it." : "Leave this off to keep the files on disk: only the library forgets them.");
        if (!await Dialogs.Show(one ? "Delete the file from the library?" : $"Delete {list.Count:N0} files from the library?", f.Panel, "Delete", danger: true, width: 540))
            return false;

        var (saved, copy) = await BackUpFirstAsync(clips);
        if (!saved) return false;
        List<string> gone = [];
        if (recycle())
        {
            var owner = Application.Current.MainWindow is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
            gone = Recycle(list, owner);
        }
        var kept = list.Except(gone, StringComparer.OrdinalIgnoreCase).ToList();
        var removed = await Task.Run(() => App.Lib.FileRefs.Forget(gone) + App.Lib.FileRefs.Forget(kept, index: false));
        var head = one ? $"Deleted “{LinkActions.Short(Path.GetFileName(list[0]), 50)}” from the library" : $"Deleted {list.Count:N0} files from the library";
        var tail = removed == 0 ? "" : $" ({LinkActions.Count(removed, "clip", "clips")})";
        if (!recycle()) Done(head + tail, "ok", copy);
        else if (kept.Count == 0) Done($"{head}{tail}; {(one ? "the file is" : "the files are")} in the Recycle Bin", "ok", copy);
        else Done($"{head}{tail}; {kept.Count:N0} stayed on disk (in use, or the deletion was cancelled)", "error", copy);
        ShellVM.Instance.RefreshDumpCount();
        return true;
    }

    /// <summary>
    /// Saves a copy of the library before a delete takes clips out of it; the newest five of these copies are kept.
    /// Returns false, after saying so, when the copy can't be made: then nothing is deleted.
    /// </summary>
    private static async Task<(bool Saved, string? Copy)> BackUpFirstAsync(int clips)
    {
        if (clips == 0) return (true, null);
        try
        {
            return (true, await Task.Run(() => App.Lib.FileRefs.Backup("before-deleting-files", keep: 5)));
        }
        catch (Exception e)
        {
            App.Log(e);
            ShellVM.Instance.Toast($"Nothing was deleted: the library couldn't be copied first ({e.Message})", "error");
            return (false, null);
        }
    }

    /// <summary>The toast after a delete; when a copy of the library was saved first, it says so and can show it.</summary>
    private static void Done(string text, string kind, string? copy)
    {
        if (copy is null) ShellVM.Instance.Toast(text, kind);
        else ShellVM.Instance.Toast($"{text.TrimEnd('.')}. A copy of the library was saved first.", kind, "Show the copy", () =>
        {
            LinkActions.Reveal(copy);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Moves files to the Recycle Bin through the Windows shell. Where a file can't be recycled, Windows asks before
    /// deleting it for good. Returns the files that are gone afterwards (missing ones count as gone).
    /// </summary>
    public static List<string> Recycle(IReadOnlyCollection<string> files, IntPtr owner)
    {
        var existing = files.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (existing.Count > 0)
        {
            var op = new ShFileOp
            {
                Hwnd = owner,
                Func = FoDelete,
                From = string.Join('\0', existing) + "\0\0",
                Flags = FofAllowUndo | FofNoConfirmation | FofWantNukeWarning,
            };
            try { _ = SHFileOperation(ref op); } catch (Exception e) { App.Log(e); }
        }
        return files.Where(f => !File.Exists(f)).ToList();
    }

    private const uint FoDelete = 3;
    private const ushort FofNoConfirmation = 0x0010, FofAllowUndo = 0x0040, FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOp op);
}
