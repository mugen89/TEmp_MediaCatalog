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

        var owner = Application.Current.MainWindow is { } w ? new WindowInteropHelper(w).Handle : IntPtr.Zero;
        var gone = Recycle(list, owner);
        if (gone.Count > 0) await Task.Run(() => App.Lib.FileRefs.Forget(gone));
        var kept = list.Count - gone.Count;
        if (kept == 0) ShellVM.Instance.Toast(gone.Count == 1 ? $"Deleted “{LinkActions.Short(Path.GetFileName(gone[0]), 50)}”" : $"Deleted {gone.Count:N0} files", "ok");
        else ShellVM.Instance.Toast(gone.Count == 0 ? "Nothing was deleted: the file is in use or the deletion was cancelled."
            : $"Deleted {gone.Count:N0} files; {kept:N0} stayed (in use, or the deletion was cancelled).", "error");
        ShellVM.Instance.RefreshDumpCount();
        return gone;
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
