namespace BasicMedia.Core.Updates;

/// <summary>
/// Copies an unpacked release over the app folder. Runs from the NEW version's exe (started from the staging folder)
/// after the old app has exited, so no file of the app folder is locked. Every file it overwrites or removes is
/// first saved to a backup folder; on any failure everything is put back.
/// The user's <c>Data</c> and <c>Tools</c> folders are never touched.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>List of the package's files (relative paths), shipped inside every release. Used to remove files a newer version no longer has.</summary>
    public const string ManifestName = "files.manifest";
    private static readonly string[] Protected = ["Data", "Tools"];

    public static bool IsSafeRelative(string rel)
    {
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel)) return false;
        var parts = rel.Split('/', '\\');
        if (parts.Any(p => p is ".." or "." || p.Length == 0)) return false;
        return !Protected.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
    }

    public static HashSet<string> ReadManifest(string dir)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(dir, ManifestName);
        if (!File.Exists(file)) return set;
        foreach (var line in File.ReadAllLines(file))
        {
            var rel = line.Trim().Replace('/', '\\');
            if (IsSafeRelative(rel)) set.Add(rel);
        }
        return set;
    }

    public static void Install(string sourceRoot, string targetRoot, string backupDir, IProgress<double>? progress = null, Action<string>? log = null)
    {
        sourceRoot = Path.GetFullPath(sourceRoot);
        targetRoot = Path.GetFullPath(targetRoot);
        var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(sourceRoot, f))
            .Where(IsSafeRelative)
            .ToList();
        var incoming = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        var stale = ReadManifest(targetRoot).Where(r => !incoming.Contains(r) && File.Exists(Path.Combine(targetRoot, r))).ToList();
        log?.Invoke($"Installing {files.Count} files from {sourceRoot} into {targetRoot}; removing {stale.Count} old files.");

        var copied = new List<(string Rel, bool HadOld)>();
        var removed = new List<string>();
        try
        {
            Directory.CreateDirectory(backupDir);
            var total = Math.Max(1, files.Count + stale.Count);
            var done = 0;
            foreach (var rel in files)
            {
                var dst = Path.Combine(targetRoot, rel);
                var hadOld = File.Exists(dst);
                if (hadOld) Retry(() => CopyFile(dst, Path.Combine(backupDir, rel)));
                copied.Add((rel, hadOld));
                Retry(() => CopyFile(Path.Combine(sourceRoot, rel), dst));
                progress?.Report(++done / (double)total);
            }
            foreach (var rel in stale)
            {
                var dst = Path.Combine(targetRoot, rel);
                var bak = Path.Combine(backupDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                Retry(() => File.Move(dst, bak, overwrite: true));
                removed.Add(rel);
                progress?.Report(++done / (double)total);
            }
            log?.Invoke("Install finished.");
        }
        catch (Exception e)
        {
            log?.Invoke($"Install failed ({e.Message}); restoring the previous version.");
            Rollback(targetRoot, backupDir, copied, removed, log);
            throw new UpdateException($"The update could not be installed: {e.Message.TrimEnd('.', ' ')}. The previous version was restored.", e);
        }
    }

    private static void Rollback(string targetRoot, string backupDir, List<(string Rel, bool HadOld)> copied, List<string> removed, Action<string>? log)
    {
        foreach (var rel in removed)
        {
            try { Retry(() => File.Move(Path.Combine(backupDir, rel), Path.Combine(targetRoot, rel), overwrite: true)); }
            catch (Exception e) { log?.Invoke($"  could not restore {rel}: {e.Message}"); }
        }
        for (var i = copied.Count - 1; i >= 0; i--)
        {
            var (rel, hadOld) = copied[i];
            var dst = Path.Combine(targetRoot, rel);
            try
            {
                if (hadOld) Retry(() => CopyFile(Path.Combine(backupDir, rel), dst));
                else if (File.Exists(dst)) Retry(() => File.Delete(dst));
            }
            catch (Exception e) { log?.Invoke($"  could not restore {rel}: {e.Message}"); }
        }
    }

    private static void CopyFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }

    /// <summary>Antivirus scanners and slow-exiting processes hold files briefly: retry for ~10 s.</summary>
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 40) { Thread.Sleep(250); }
        }
    }
}
