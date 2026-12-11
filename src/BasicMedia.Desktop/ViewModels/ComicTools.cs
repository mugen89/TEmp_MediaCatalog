using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>Bringing comics and chapters in from disk, and their covers.</summary>
public static class ComicTools
{
    private static BasicMedia.Core.Library Lib => App.Lib;

    /// <summary>Folders the user picks (null when cancelled).</summary>
    /// <summary>
    /// Deletes, once their Undo has passed, the files of chapters taken off comics that were kept in the library (see
    /// <see cref="AssetStore.PurgeTrash"/>). At start, with no wait, it deletes what an earlier run left due.
    /// </summary>
    public static void PurgeLater(TimeSpan? wait = null) => _ = Task.Run(async () =>
    {
        await Task.Delay(wait ?? ChapterRepo.UndoWindow + TimeSpan.FromSeconds(2));
        try { Lib.Store.PurgeTrash(); }
        catch (Exception e) { App.Log(e); }
    });

    /// <summary>What deleting a comic does, for its confirmation: chapters kept in the library go with it.</summary>
    public static string DeleteText(long comicId)
    {
        var chapters = Lib.Chapters.ForCatalog(comicId);
        var stored = chapters.Count(c => ChapterFiles.IsStored(c.Path));
        var list = $"its list of {LinkActions.Count(chapters.Count, "chapter", "chapters")}, where you were in each, its gallery and journal";
        if (stored == 0) return $"This removes the comic from BasicMedia: {list}. The chapters' folders and files are not touched.";
        if (stored == chapters.Count)
            return $"This deletes the comic: {list}, and the chapters' files, which are kept in the library only. Export the comic first (its ⋯ menu) to keep copies.";
        return $"This deletes the comic: {list}. {LinkActions.Count(stored, "chapter is", "chapters are")} kept in the library only: "
               + "their files are deleted too (export them first to keep copies). The other chapters' files are not touched.";
    }

    public static string[]? PickFolders(string title, bool multi = true)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = multi };
        return dlg.ShowDialog() == true ? dlg.FolderNames : null;
    }

    /// <summary>.cbz / .zip files the user picks (null when cancelled).</summary>
    public static string[]? PickArchives()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add chapters: .cbz or .zip files",
            Multiselect = true,
            Filter = "Comic archives (*.cbz;*.zip)|*.cbz;*.zip|All files (*.*)|*.*",
        };
        return dlg.ShowDialog() == true ? dlg.FileNames : null;
    }

    /// <summary>The chapters in these folders and archives (a folder may hold many chapters, or be one).</summary>
    public static List<ChapterFound> Scan(IEnumerable<string> paths, string? series = null, CancellationToken ct = default)
    {
        var found = new List<ChapterFound>();
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(p)) found.AddRange(ComicScan.Chapters(p, ct));
            else if (File.Exists(p) && ComicBook.IsArchivePath(p) && ComicScan.One(p, series) is { } one) found.Add(one);
        }
        return ComicScan.Sort(found.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds what is in <paramref name="paths"/> to comic <paramref name="comicId"/> (chapters it has are skipped), and makes
    /// the first page its cover when it has none. Returns how many chapters came in and how many were there already.
    /// </summary>
    public static async Task<(int Added, int Known)> AddAsync(long comicId, IReadOnlyCollection<string> paths)
    {
        var comic = Lib.Catalogs.Get(comicId);
        if (comic is null) return (0, 0);
        var found = await Task.Run(() => Scan(paths, comic.Name));
        var known = Lib.Chapters.Paths(comicId);
        var fresh = found.Where(f => !known.Contains(f.Path)).ToList();
        if (fresh.Count > 0) Lib.Chapters.Add(comicId, fresh);
        if (comic.ComicFolder is null && paths.FirstOrDefault(Directory.Exists) is { } folder) Lib.Catalogs.Set(comicId, "comic_folder", folder);
        if (fresh.Count > 0 && string.IsNullOrEmpty(comic.CoverPath)) await CoverFromFirstPageAsync(comicId);
        return (fresh.Count, found.Count - fresh.Count);
    }

    /// <summary>The toast after adding chapters.</summary>
    public static void Tell((int Added, int Known) r)
    {
        var shell = ShellVM.Instance;
        if (r.Added == 0 && r.Known == 0)
            shell.Toast("No chapters there: a chapter is a folder of pictures, or a .cbz / .zip file", "info");
        else if (r.Added == 0)
            shell.Toast(r.Known == 1 ? "That chapter is here already" : $"All {r.Known} chapters are here already", "info");
        else
            shell.Toast($"Added {r.Added} {(r.Added == 1 ? "chapter" : "chapters")}{(r.Known > 0 ? $" ({r.Known} were here already)" : "")}", "ok");
    }

    /// <summary>
    /// Makes a cover from the comic's first page (its top, as a 2:3 picture) and stores it sealed in the comic's gallery.
    /// Pages Windows can't decode are passed over. Returns false when no page would do.
    /// </summary>
    public static async Task<bool> CoverFromFirstPageAsync(long comicId)
    {
        var chapters = Lib.Chapters.ForCatalog(comicId);
        var made = await Task.Run(() =>
        {
            foreach (var ch in chapters.Take(3))
            {
                try
                {
                    using var book = Lib.ChapterFiles.Open(ch.Path);
                    for (var i = 0; i < Math.Min(book.Count, 4); i++)
                        if (CoverJpeg(book.Read(i)) is { } jpeg) return jpeg;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { }
            }
            return ((byte[], int, int)?)null;
        });
        if (made is not { } m) return false;
        var img = Lib.Catalogs.AddImageBytes(comicId, m.Item1, "cover.jpg", m.Item2, m.Item3);
        Lib.Catalogs.Set(comicId, "cover_path", img.Path);
        return true;
    }

    /// <summary>A page's top as a cover: at most 600 pixels wide, 2:3 (or the whole page when it is shorter). Null when it can't be decoded.</summary>
    public static (byte[] Jpeg, int W, int H)? CoverJpeg(byte[] page)
    {
        try
        {
            var size = ImageSize.Of(page);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.StreamSource = new MemoryStream(page, writable: false);
            if (size is { W: > 600 }) bmp.DecodePixelWidth = 600;
            bmp.EndInit();
            bmp.Freeze();
            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            if (w < 16 || h < 16) return null;
            var keep = Math.Min(h, (int)Math.Round(w * 1.5));
            BitmapSource top = keep < h ? new CroppedBitmap(bmp, new Int32Rect(0, 0, w, keep)) : bmp;
            var enc = new JpegBitmapEncoder { QualityLevel = 88 };
            enc.Frames.Add(BitmapFrame.Create(top));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return (ms.ToArray(), w, keep);
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or IOException
                                      or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Read page's "Add from a folder": a folder of series (each sub-folder a comic) adds each one; a folder of
    /// chapters adds one comic named after it. A comic of the same name gets the new chapters. Returns the comic to
    /// open when there was just one.
    /// </summary>
    public static async Task<long?> ImportFolderAsync(long profileId, string folder)
    {
        var shell = ShellVM.Instance;
        var shelf = await Task.Run(() => ComicScan.Shelf(folder));
        if (shelf.Count > 1)
        {
            var names = shelf.Take(8).Select(s => $"{Path.GetFileName(s.Folder)} · {s.Chapters.Count} {(s.Chapters.Count == 1 ? "chapter" : "chapters")}");
            var more = shelf.Count > 8 ? $"\n…and {shelf.Count - 8} more" : "";
            if (!await Dialogs.Confirm($"Add {shelf.Count} comics?",
                    $"Each folder here is a comic of its own:\n\n{string.Join("\n", names)}{more}\n\nThe pictures stay where they are; BasicMedia reads them in place.",
                    $"Add {shelf.Count} comics", danger: false)) return null;
            int comics = 0, chapters = 0;
            foreach (var (dir, found) in shelf)
            {
                var id = FindOrCreate(profileId, Path.GetFileName(dir.TrimEnd('\\', '/')));
                var r = await AddAsync(id, [dir]);
                comics++;
                chapters += r.Added;
            }
            shell.Toast($"Added {comics} comics with {chapters} chapters", "ok");
            return null;
        }
        var target = shelf.Count == 1 ? shelf[0].Folder : folder;
        var series = await Task.Run(() => ComicScan.Chapters(target));
        if (series.Count == 0)
        {
            shell.Toast("No chapters there: a chapter is a folder of pictures, or a .cbz / .zip file", "info");
            return null;
        }
        var name = series.Select(s => s.Series).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? Path.GetFileName(target.TrimEnd('\\', '/'));
        var comicId = FindOrCreate(profileId, name);
        Tell(await AddAsync(comicId, [target]));
        return comicId;
    }

    /// <summary>The profile's comic called <paramref name="name"/>, made when there is none.</summary>
    public static long FindOrCreate(long profileId, string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Untitled comic" : name.Trim();
        var have = Lib.Catalogs.Cards(profileId, CatalogKinds.Comic).FirstOrDefault(c => c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (have is not null) return have.Id;
        for (var n = 1; ; n++)
        {
            try { return Lib.Catalogs.Create(profileId, n == 1 ? name : $"{name} ({n})", CatalogKinds.Comic); }
            catch (DuplicateNameException) when (n < 50) { } // a catalog or playlist has the name
        }
    }
}
