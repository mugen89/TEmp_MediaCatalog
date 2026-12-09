using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace BasicMedia.Core.Updates;

/// <summary>
/// Installs the official yt-dlp.exe (github.com/yt-dlp/yt-dlp releases) into the app's Tools folder, where it takes
/// precedence over any copy on PATH. The download is checked against the release's published SHA-256.
/// </summary>
public static class YtDlpInstaller
{
    public const string Repo = "yt-dlp/yt-dlp";
    public const string AssetName = "yt-dlp.exe";

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(15) })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The version a yt-dlp executable reports ("2026.03.17"), or null when it does not run.</summary>
    public static async Task<string?> VersionAsync(string exe, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20)); // the first run of a fresh exe can be slow while antivirus scans it
            using var kill = cts.Token.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } });
            var output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            return p.ExitCode == 0 && line is { Length: > 0 } ? line : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Downloads the newest release into <paramref name="toolsDir"/>; returns its version tag.</summary>
    public static async Task<string> InstallAsync(string toolsDir, string userAgent, IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        HttpRequestMessage Request(string url, string accept)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(userAgent);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            return req;
        }

        string tag, url;
        long size;
        string? sha = null, sumsUrl = null;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var req = Request($"https://api.github.com/repos/{Repo}/releases/latest", "application/vnd.github+json");
            HttpResponseMessage res;
            try { res = await Http.SendAsync(req, cts.Token); }
            catch (HttpRequestException e) { throw new UpdateException("Could not reach GitHub. Check the internet connection.", e); }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub did not answer in time.", e); }
            using (res)
            {
                if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new UpdateException("GitHub's download limit was reached. Try again in an hour.");
                if (!res.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)res.StatusCode} {res.ReasonPhrase}.");
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                var r = doc.RootElement;
                tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                JsonElement? exe = null;
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (name == AssetName) exe = a;
                    else if (name == "SHA2-256SUMS") sumsUrl = a.GetProperty("browser_download_url").GetString();
                }
                if (exe is not { } e) throw new UpdateException($"The latest yt-dlp release has no {AssetName}.");
                url = e.GetProperty("browser_download_url").GetString()!;
                size = e.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
                if (e.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = digest[7..].ToLowerInvariant();
            }
        }
        if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) throw new UpdateException("Unexpected download address for yt-dlp.");

        if (sha is null && sumsUrl is not null)
        {
            using var req = Request(sumsUrl, "text/plain");
            using var res = await Http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
                foreach (var line in (await res.Content.ReadAsStringAsync(ct)).Split('\n'))
                {
                    var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[1].TrimStart('*') == AssetName && parts[0].Length == 64) sha = parts[0].ToLowerInvariant();
                }
        }
        if (sha is null) throw new UpdateException("The yt-dlp release publishes no checksum, so the download can't be verified.");

        Directory.CreateDirectory(toolsDir);
        var dest = Path.Combine(toolsDir, AssetName);
        var part = dest + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var req = Request(url, "application/octet-stream"))
            using (var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!res.IsSuccessStatusCode) throw new UpdateException($"The download failed: {(int)res.StatusCode} {res.ReasonPhrase}.");
                var total = res.Content.Headers.ContentLength ?? size;
                await using var input = await res.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                var buffer = new byte[1 << 16];
                long done = 0;
                var last = Environment.TickCount64;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (Environment.TickCount64 - last > 150) { progress?.Report((done, total)); last = Environment.TickCount64; }
                }
                progress?.Report((done, total));
            }
            if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download is damaged (its checksum does not match). Try again.");
            File.Move(part, dest, overwrite: true);
            return tag;
        }
        catch (HttpRequestException e) { throw new UpdateException("The download was interrupted. Check the internet connection and try again.", e); }
        catch (UnauthorizedAccessException e) { throw new UpdateException($"Can't write to {toolsDir}. Is the app folder read-only?", e); }
        catch (IOException e) when (e is not FileNotFoundException) { throw new UpdateException($"Could not save yt-dlp: {e.Message}", e); }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
        }
    }
}
