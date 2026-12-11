using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Playback;

namespace BasicMedia.Core.Downloads;

/// <summary>How far a save got: bytes so far, the whole size when known (else 0), bytes a second, and what it is on.</summary>
public readonly record struct SaveProgress(long Done, long Total, double Speed, string? Stage = null)
{
    public double Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;
}

/// <summary>A save that did not work, with a reason short enough to show.</summary>
public sealed class SaveException(string message) : Exception(message);

/// <summary>Names, places and kinds of saved files.</summary>
public static class SaveFiles
{
    private static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mkv", ".webm", ".mov", ".avi", ".wmv", ".flv", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".3gp", ".ogv",
        ".mp3", ".m4a", ".aac", ".flac", ".wav", ".opus", ".ogg", ".oga", ".wma",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp",
        ".srt", ".vtt", ".ass", ".ssa",
    };

    private static readonly HashSet<string> ProgramExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf",
        ".hta", ".jar", ".lnk", ".url", ".reg", ".dll", ".cpl", ".apk", ".dmg", ".iso", ".img", ".vhd", ".vhdx",
    };

    /// <summary>A video, music, picture or subtitles file, by its type or its name; never a program.</summary>
    public static bool IsMedia(string? mime, string? name)
    {
        var ext = Path.GetExtension(name ?? "");
        if (ProgramExts.Contains(ext)) return false;
        var m = (mime ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return m.StartsWith("video/", StringComparison.Ordinal) || m.StartsWith("audio/", StringComparison.Ordinal)
            || m.StartsWith("image/", StringComparison.Ordinal) || MediaExts.Contains(ext);
    }

    /// <summary>The file ending for an address that names one, else for the response's type; ".mp4" when neither says.</summary>
    public static string ExtFor(string? mime, string? url)
    {
        var fromUrl = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Path.GetExtension(u.AbsolutePath) : "";
        if (MediaExts.Contains(fromUrl)) return fromUrl.ToLowerInvariant();
        return (mime ?? "").Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "video/webm" or "audio/webm" => ".webm",
            "video/x-matroska" => ".mkv",
            "video/quicktime" => ".mov",
            "video/x-msvideo" => ".avi",
            "video/x-flv" => ".flv",
            "video/mp2t" => ".ts",
            "video/3gpp" => ".3gp",
            "video/ogg" => ".ogv",
            "audio/mpeg" => ".mp3",
            "audio/mp4" or "audio/x-m4a" => ".m4a",
            "audio/aac" => ".aac",
            "audio/flac" => ".flac",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/ogg" => ".ogg",
            "audio/opus" => ".opus",
            _ => ".mp4",
        };
    }

    /// <summary>Is this a stream that comes in pieces (an HLS playlist), which a plain save can't put together?</summary>
    public static bool IsPlaylist(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && Path.GetExtension(u.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".m3u";

    private static readonly object Gate = new();
    private static readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A name in <paramref name="folder"/> that no file starts with yet ("Title", then "Title (2)"…), held until
    /// <see cref="Release"/> so two saves at once never share one. The folder is made if it isn't there.
    /// </summary>
    public static string Reserve(string folder, string? title)
    {
        Directory.CreateDirectory(folder);
        var name = CbzWriter.SafeName(title, 120);
        lock (Gate)
        {
            for (var i = 1; ; i++)
            {
                var b = i == 1 ? name : $"{name} ({i})";
                var key = Path.Combine(folder, b);
                if (Taken.Contains(key) || File.Exists(key) || Directory.Exists(key) || Directory.EnumerateFileSystemEntries(folder, b + ".*").Any()) continue;
                Taken.Add(key);
                return b;
            }
        }
    }

    public static void Release(string folder, string name)
    {
        lock (Gate) Taken.Remove(Path.Combine(folder, name));
    }

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

/// <summary>Bytes a second over the last few seconds, and progress reports a few times a second at most.</summary>
internal sealed class Meter(IProgress<SaveProgress>? progress)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(double T, long Bytes)> _window = new();
    private long _inWindow;
    private double _lastReport = -1;
    public string? Stage { get; set; }
    public double Speed { get; private set; }

    public void Add(long bytes, long done, long total)
    {
        var t = _clock.Elapsed.TotalSeconds;
        _window.Enqueue((t, bytes));
        _inWindow += bytes;
        while (_window.Count > 1 && t - _window.Peek().T > 4) _inWindow -= _window.Dequeue().Bytes;
        var span = t - _window.Peek().T;
        if (span >= 0.5) Speed = (_inWindow - _window.Peek().Bytes) / span;
        else if (t >= 0.5 && _window.Count == 1) Speed = 0;
        if (t - _lastReport < 0.25) return;
        _lastReport = t;
        progress?.Report(new SaveProgress(done, total, Speed, Stage));
    }

    public void Report(long done, long total) => progress?.Report(new SaveProgress(done, total, Speed, Stage));
}

/// <summary>Copies a file on this PC, with progress.</summary>
public static class CopySaver
{
    public static async Task<string> SaveAsync(string from, string to, IProgress<SaveProgress>? progress, CancellationToken ct, bool overwrite = false)
    {
        var part = to + ".part";
        try
        {
            var meter = new Meter(progress);
            long done = 0, total;
            await using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, useAsync: true))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                total = src.Length;
                var buf = new byte[1 << 20];
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    meter.Add(n, done, total);
                }
            }
            meter.Report(done, total);
            File.Move(part, to, overwrite);
            return to;
        }
        catch
        {
            SaveFiles.TryDelete(part);
            throw;
        }
    }
}

/// <summary>
/// Saves a web address to a file with the headers its host wants (as the player's proxy sends them), carrying on from
/// where it stopped when the connection drops. Written to "….part" until it is whole.
/// </summary>
public static class HttpSaver
{
    private static readonly HashSet<string> Hop = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Upgrade", "Proxy-Connection", "Proxy-Authorization", "Accept-Encoding", "Range", "Content-Length" };

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.None,
        AllowAutoRedirect = true,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private const int MaxDrops = 5;

    /// <summary>Saves <paramref name="url"/>; <paramref name="pathFor"/> gets the response's type and names the file. Returns the file.</summary>
    public static async Task<string> SaveAsync(string url, IReadOnlyDictionary<string, string>? headers, Func<string?, string> pathFor,
        IProgress<SaveProgress>? progress, CancellationToken ct, bool overwrite = false)
    {
        string? path = null, part = null;
        long done = 0, total = 0;
        var meter = new Meter(progress);
        var drops = 0;
        try
        {
            while (true)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                foreach (var (k, v) in headers ?? new Dictionary<string, string>())
                    if (!Hop.Contains(k)) req.Headers.TryAddWithoutValidation(k, v);
                if (done > 0) req.Headers.Range = new RangeHeaderValue(done, null);

                HttpResponseMessage resp;
                try
                {
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    connect.CancelAfter(TimeSpan.FromSeconds(30));
                    resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connect.Token);
                }
                catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
                {
                    if (done > 0 && ++drops <= MaxDrops)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2 * drops), ct);
                        continue;
                    }
                    throw new SaveException(e is OperationCanceledException ? "the site didn't answer" : $"couldn't reach the site ({e.Message})");
                }

                var whole = false;
                using (resp)
                {
                    if (!resp.IsSuccessStatusCode) throw new SaveException(StatusText(resp.StatusCode));
                    var c = resp.Content.Headers;
                    if (done > 0 && resp.StatusCode != HttpStatusCode.PartialContent) done = 0; // it can't carry on: from the start again
                    if (path is null)
                    {
                        path = pathFor(c.ContentType?.MediaType);
                        part = path + ".part";
                    }
                    total = c.ContentRange?.Length ?? (c.ContentLength is { } len ? done + len : 0);
                    await using var body = await resp.Content.ReadAsStreamAsync(ct);
                    await using var file = new FileStream(part!, done > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16, useAsync: true);
                    var buf = new byte[1 << 16];
                    var dropped = false;
                    while (true)
                    {
                        int n;
                        try
                        {
                            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            stall.CancelAfter(TimeSpan.FromSeconds(45));
                            n = await body.ReadAsync(buf, stall.Token);
                        }
                        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or HttpRequestException or OperationCanceledException)
                        {
                            dropped = true;
                            break;
                        }
                        if (n == 0) break;
                        await file.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        meter.Add(n, done, total);
                    }
                    whole = !dropped && (total == 0 || done >= total);
                }
                if (whole) break;
                if (++drops > MaxDrops) throw new SaveException("the connection kept dropping");
                await Task.Delay(TimeSpan.FromSeconds(2 * drops), ct);
            }
            meter.Report(done, Math.Max(total, done));
            File.Move(part!, path!, overwrite);
            return path!;
        }
        catch
        {
            if (part is not null) SaveFiles.TryDelete(part);
            throw;
        }
    }

    private static string StatusText(HttpStatusCode s) => (int)s switch
    {
        401 or 403 => $"the site refused it ({(int)s}): the address may only work in the player for a while",
        404 or 410 => $"the site doesn't have it any more ({(int)s})",
        429 => "the site says too many requests (429): try again later",
        >= 500 => $"the site had a problem ({(int)s})",
        _ => $"the site answered {(int)s}",
    };
}

/// <summary>
/// Saves a link's video with yt-dlp (the user's own copy: Settings › Tools), up to 1080p, H.264 first; with ffmpeg
/// there, the best video and its sound are saved apart and joined, else the best file that has both.
/// </summary>
public static class YtDlpSaver
{
    private const string DownloadLine = "BMDL %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s %(progress.speed)s";
    private const string PostLine = "BMPP %(progress.postprocessor)s";

    public static async Task<string> SaveAsync(string exe, string? ffmpeg, string url, string folder, string name,
        IProgress<SaveProgress>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PYTHONUNBUFFERED"] = "1";   // else its lines come in big lumps, long after the fact
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var a in Args(ffmpeg, url, folder, name)) psi.ArgumentList.Add(a);
        var output = new YtDlpOutput(progress, joined: ffmpeg is not null);
        using var p = Process.Start(psi) ?? throw new SaveException("yt-dlp did not start");
        var outTask = Pump(p.StandardOutput, output.Line);
        var errTask = Pump(p.StandardError, output.Line);
        try
        {
            await p.WaitForExitAsync(ct);
            await Task.WhenAll(outTask, errTask);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
            Leftovers(folder, name);
            throw;
        }
        if (p.ExitCode != 0)
        {
            Leftovers(folder, name);
            throw new SaveException(output.Error is { } e ? Explain(e, ffmpeg) : $"yt-dlp stopped (exit code {p.ExitCode})");
        }
        return output.Files.LastOrDefault(File.Exists) ?? Finished(folder, name)
            ?? throw new SaveException("yt-dlp finished, but its file isn't there");
    }

    internal static List<string> Args(string? ffmpeg, string url, string folder, string name)
    {
        var a = new List<string>
        {
            "--newline", "--progress", "--no-playlist", "--no-warnings", "--no-overwrites", "--no-mtime", "--socket-timeout", "20",
            "--progress-template", "download:" + DownloadLine,
            "--progress-template", "postprocess:" + PostLine,
            "--print", "after_move:filepath",
            "-o", Path.Combine(folder, name.Replace("%", "%%") + ".%(ext)s"),
            "-S", "res:1080,codec:h264",
        };
        if (ffmpeg is not null) a.AddRange(["--ffmpeg-location", ffmpeg, "-f", "bv*+ba/b", "--merge-output-format", "mp4/mkv"]);
        else a.AddRange(["-f", "b"]);
        a.AddRange(["--", url]); // "--": a link is never read as an option
        return a;
    }

    private static string Explain(string error, string? ffmpeg) =>
        ffmpeg is null && error.Contains("format is not available", StringComparison.OrdinalIgnoreCase)
            ? "this site keeps the video and its sound apart: with ffmpeg.exe in the Tools folder they can be saved and joined"
            : error;

    private static async Task Pump(StreamReader r, Action<string> line)
    {
        try
        {
            while (await r.ReadLineAsync() is { } l) line(l);
        }
        catch (IOException) { } catch (ObjectDisposedException) { }
    }

    /// <summary>What a stopped or failed save left behind: every file of its name (the name was free when it began).</summary>
    private static void Leftovers(string folder, string name)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, name + ".*")) SaveFiles.TryDelete(f);
        }
        catch { }
    }

    /// <summary>The saved file when yt-dlp didn't say: its name, any ending but a part's.</summary>
    private static string? Finished(string folder, string name)
    {
        try
        {
            return Directory.EnumerateFiles(folder, name + ".*")
                .Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                            && !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"\.(f[\w-]+|temp)\.\w+$"))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch { return null; }
    }
}

/// <summary>Reads yt-dlp's lines: its progress (in the template <see cref="YtDlpSaver"/> asks for), errors, and the file it made.</summary>
internal sealed class YtDlpOutput(IProgress<SaveProgress>? progress, bool joined)
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastReport = -1;
    private long _last = -1;
    private int _part = 1;
    public string? Error { get; private set; }
    public List<string> Files { get; } = [];

    public void Line(string line)
    {
        lock (_gate)
        {
            if (line.StartsWith("BMDL ", StringComparison.Ordinal)) Download(line);
            else if (line.StartsWith("BMPP ", StringComparison.Ordinal)) progress?.Report(new SaveProgress(1, 1, 0, Post(line[5..].Trim())));
            else if (line.StartsWith("ERROR:", StringComparison.Ordinal)) Error = YtDlpResolver.YtDlpError(line) ?? Error;
            else if (line.Trim() is { Length: > 3 } t && !t.StartsWith('[') && Path.IsPathFullyQualified(t)) Files.Add(t);
        }
    }

    private void Download(string line)
    {
        var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length < 5) return;
        var done = (long)(Num(f[1]) ?? 0);
        var total = (long)(Num(f[2]) ?? Num(f[3]) ?? 0);
        var speed = Num(f[4]) ?? 0;
        if (_last >= 0 && done + (1 << 20) < _last) _part++; // a new file began (the sound, after the video)
        _last = done;
        var t = _clock.Elapsed.TotalSeconds;
        if (t - _lastReport < 0.25 && (total == 0 || done < total)) return;
        _lastReport = t;
        progress?.Report(new SaveProgress(done, total, speed, joined ? (_part == 1 ? "the video" : "the sound") : _part > 1 ? $"part {_part}" : null));
    }

    private static double? Num(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 && !double.IsInfinity(v) ? v : null;

    private static string Post(string name) => name switch
    {
        "Merger" => "joining the video and the sound",
        _ when name.Contains("Fixup", StringComparison.OrdinalIgnoreCase) => "tidying up the file",
        _ => "finishing",
    };
}
