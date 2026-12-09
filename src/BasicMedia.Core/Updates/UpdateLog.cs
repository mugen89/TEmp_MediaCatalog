using System.IO;

namespace BasicMedia.Core.Updates;

/// <summary>
/// Data\logs\update.log. Both halves of an update (the old app that downloads, the new exe that installs) write here
/// with timestamps, so a slow or failed update can be traced step by step. Never throws.
/// </summary>
public static class UpdateLog
{
    private const long MaxBytes = 1 << 20; // then the log moves to update.log.1 and starts again

    public static string PathFor(string dataDir) => Path.Combine(dataDir, "logs", "update.log");

    public static void Write(string dataDir, string line)
    {
        try
        {
            var file = PathFor(dataDir);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}{Environment.NewLine}";
            // Two processes can write at the same moment (the old app starting the installer, the installer starting up).
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > MaxBytes) File.Move(file, file + ".1", overwrite: true);
                    File.AppendAllText(file, text);
                    return;
                }
                catch (IOException) when (attempt < 10) { Thread.Sleep(50); }
            }
        }
        catch { /* logging must never break an update */ }
    }
}
