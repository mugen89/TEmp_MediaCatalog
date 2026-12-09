using System.Globalization;
using BasicMedia.Core.Models;

namespace BasicMedia.Core;

/// <summary>Indexes the media files under a library folder (the folder list replaces the Docker app's volumes).</summary>
public sealed class LibraryScanner(Library lib)
{
    public int Scan(LibraryFolder folder, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder.Path)) throw new DirectoryNotFoundException($"Folder not found: {folder.Path}");
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = folder.Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };
        var files = new List<MediaFile>();
        foreach (var path in Directory.EnumerateFiles(folder.Path, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            var kind = MediaKinds.KindOf(path);
            if (kind is null) continue;
            try
            {
                var fi = new FileInfo(path);
                files.Add(new MediaFile
                {
                    FolderId = folder.Id, Path = fi.FullName, Name = fi.Name, Ext = fi.Extension.TrimStart('.').ToLowerInvariant(), Kind = kind,
                    Size = fi.Length, Mtime = fi.LastWriteTimeUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                });
            }
            catch (IOException) { }
            if (files.Count % 200 == 0) progress?.Report(files.Count);
        }
        lib.Folders.ReplaceFiles(folder.Id, files);
        progress?.Report(files.Count);
        return files.Count;
    }
}
