namespace BasicMedia.Core;

/// <summary>
/// Where everything lives. The app is portable: by default all data sits in a <c>Data</c> folder
/// next to the executable (database, imported images, caches), so the whole folder can be copied
/// to another drive or PC. Overrides: <c>--data &lt;dir&gt;</c> or the <c>BASICMEDIA_DATA</c>
/// environment variable. If the exe folder is not writable (e.g. Program Files) we fall back to
/// %LOCALAPPDATA% and report <see cref="IsPortable"/> = false.
/// </summary>
public sealed class AppPaths
{
    public string AppDir { get; }
    public string DataDir { get; }
    public bool IsPortable { get; }

    public string DbPath => Path.Combine(DataDir, "library.db");
    /// <summary>App-managed images (covers, backdrops, galleries, screenshots). DB stores paths relative to this.</summary>
    public string AssetsDir => Path.Combine(DataDir, "assets");
    public string CacheDir => Path.Combine(DataDir, "cache");
    public string ThumbCacheDir => Path.Combine(CacheDir, "thumbs");
    public string WebThumbCacheDir => Path.Combine(CacheDir, "web");
    public string LogsDir => Path.Combine(DataDir, "logs");
    /// <summary>Copies of the library taken before big changes (made only when needed).</summary>
    public string BackupsDir => Path.Combine(DataDir, "backups");
    /// <summary>Optional bundled tools (ffmpeg.exe, ffprobe.exe, yt-dlp.exe) next to the app.</summary>
    public string ToolsDir => Path.Combine(AppDir, "Tools");

    private AppPaths(string appDir, string dataDir, bool portable)
    {
        AppDir = appDir;
        DataDir = dataDir;
        IsPortable = portable;
        foreach (var d in new[] { DataDir, AssetsDir, CacheDir, ThumbCacheDir, WebThumbCacheDir, LogsDir })
            Directory.CreateDirectory(d);
    }

    public static AppPaths Resolve(string? dataOverride = null)
    {
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var explicitDir = dataOverride ?? Environment.GetEnvironmentVariable("BASICMEDIA_DATA");
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return new AppPaths(appDir, Path.GetFullPath(explicitDir), portable: true);

        var portableDir = Path.Combine(appDir, "Data");
        if (CanWrite(appDir, portableDir))
            return new AppPaths(appDir, portableDir, portable: true);

        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BasicMediaDesktop", "Data");
        return new AppPaths(appDir, local, portable: false);
    }

    private static bool CanWrite(string appDir, string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var probe = Path.Combine(dataDir, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Absolute path of an asset stored as a relative path ("cat12/cover.jpg").</summary>
    public string? AssetAbs(string? rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return null;
        if (Path.IsPathRooted(rel)) return rel; // already absolute (e.g. a picked file outside the store)
        return Path.Combine(AssetsDir, rel.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Relative asset path (forward slashes) for a file inside <see cref="AssetsDir"/>.</summary>
    public string ToAssetRel(string abs)
    {
        var full = Path.GetFullPath(abs);
        var root = Path.GetFullPath(AssetsDir) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? full[root.Length..].Replace(Path.DirectorySeparatorChar, '/')
            : full;
    }

    /// <summary>A free file name inside <paramref name="dir"/> ("name.jpg", "name (2).jpg", …).</summary>
    public static string UniqueFileName(string dir, string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(name)) name = "file";
        var candidate = name + ext;
        for (var i = 2; File.Exists(Path.Combine(dir, candidate)); i++) candidate = $"{name} ({i}){ext}";
        return candidate;
    }
}
