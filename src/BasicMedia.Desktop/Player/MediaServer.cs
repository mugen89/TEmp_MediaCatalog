using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// Serves https://bm.local/* to the player's WebView: the player page (embedded resource), registered local
/// files with HTTP Range support, and a proxy for direct streams that need headers (Referer/User-Agent).
/// Only files the app registered are reachable; tokens are random and per session.
/// </summary>
public sealed class MediaServer
{
    public const string Origin = "https://bm.local";
    private const long Chunk = 8L * 1024 * 1024;
    private readonly ConcurrentDictionary<string, string> _files = new();
    private readonly ConcurrentDictionary<string, (string Url, IReadOnlyDictionary<string, string> Headers)> _proxies = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.None, AllowAutoRedirect = true })
    { Timeout = TimeSpan.FromSeconds(60) };

    public string RegisterFile(string path)
    {
        var token = Guid.NewGuid().ToString("N");
        _files[token] = path;
        return $"{Origin}/media/{token}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    public string RegisterProxy(string url, IReadOnlyDictionary<string, string> headers)
    {
        var token = Guid.NewGuid().ToString("N");
        _proxies[token] = (url, headers);
        return $"{Origin}/proxy/{token}";
    }

    public void Attach(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter($"{Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => Handle(core, e);
    }

    private void Handle(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = core.Environment;
        var uri = new Uri(e.Request.Uri);
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        try
        {
            if (parts.Length >= 1 && parts[0] == "player.html")
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BasicMedia.Desktop.Player.player.html");
                e.Response = s is null ? NotFound(env) : env.CreateWebResourceResponse(s, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
            }
            else if (parts.Length >= 2 && parts[0] == "media" && _files.TryGetValue(parts[1], out var file))
                e.Response = ServeFile(env, file, Header(e.Request, "Range"));
            else if (parts.Length >= 2 && parts[0] == "proxy" && _proxies.TryGetValue(parts[1], out var proxy))
            {
                var deferral = e.GetDeferral();
                _ = ProxyAsync(env, e, proxy.Url, proxy.Headers, Header(e.Request, "Range"), deferral);
            }
            else e.Response = NotFound(env);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            e.Response = env.CreateWebResourceResponse(null, 500, "Error", "");
        }
    }

    private static string? Header(CoreWebView2WebResourceRequest r, string name) => r.Headers.Contains(name) ? r.Headers.GetHeader(name) : null;

    private static CoreWebView2WebResourceResponse NotFound(CoreWebView2Environment env) => env.CreateWebResourceResponse(null, 404, "Not Found", "");

    private static CoreWebView2WebResourceResponse ServeFile(CoreWebView2Environment env, string path, string? range)
    {
        if (!File.Exists(path)) return NotFound(env);
        var total = new FileInfo(path).Length;
        long start = 0, end = total - 1;
        var partial = false;
        if (range is not null && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = range[6..].Split(',')[0].Split('-');
            if (long.TryParse(spec[0], out var a)) start = a;
            else if (spec.Length > 1 && long.TryParse(spec[1], out var suffix)) start = Math.Max(0, total - suffix);
            if (spec.Length > 1 && long.TryParse(spec[1], out var b) && spec[0].Length > 0) end = Math.Min(b, total - 1);
            partial = true;
        }
        if (start >= total && total > 0)
            return env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{total}");
        if (partial && end - start + 1 > Chunk) end = start + Chunk - 1;
        var length = Math.Max(0, end - start + 1);
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        fs.Position = start;
        var body = new SubStream(fs, length);
        var headers = $"Content-Type: {Mime(path)}\r\nContent-Length: {length}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store";
        if (partial) headers += $"\r\nContent-Range: bytes {start}-{end}/{total}";
        return env.CreateWebResourceResponse(body, partial ? 206 : 200, partial ? "Partial Content" : "OK", headers);
    }

    private static async Task ProxyAsync(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e, string url,
        IReadOnlyDictionary<string, string> headers, string? range, CoreWebView2Deferral deferral)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers)
                if (!k.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)) req.Headers.TryAddWithoutValidation(k, v);
            // Bounded windows keep memory flat; the media element asks for the next window itself.
            long start = 0;
            if (range is not null && range.StartsWith("bytes=") && long.TryParse(range[6..].Split('-')[0], out var a)) start = a;
            req.Headers.TryAddWithoutValidation("Range", $"bytes={start}-{start + Chunk - 1}");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            var ms = new MemoryStream();
            await resp.Content.CopyToAsync(ms);
            ms.Position = 0;
            var h = new List<string> { $"Content-Type: {resp.Content.Headers.ContentType?.ToString() ?? "video/mp4"}", $"Content-Length: {ms.Length}", "Accept-Ranges: bytes", "Cache-Control: no-store" };
            if (resp.Content.Headers.ContentRange is { } cr) h.Add($"Content-Range: {cr}");
            var status = (int)resp.StatusCode;
            e.Response = env.CreateWebResourceResponse(ms, status, resp.ReasonPhrase ?? "OK", string.Join("\r\n", h));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            e.Response = env.CreateWebResourceResponse(null, 502, "Bad Gateway", "");
        }
        finally { deferral.Complete(); }
    }

    public static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mov" => "video/mp4",
        ".webm" or ".mkv" => "video/webm",
        ".ogv" => "video/ogg",
        ".mp3" => "audio/mpeg",
        ".m4a" or ".aac" => "audio/mp4",
        ".flac" => "audio/flac",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        _ => "application/octet-stream",
    };

    /// <summary>A read-only window over a stream; disposes the inner stream once fully read.</summary>
    private sealed class SubStream(Stream inner, long length) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var left = length - _read;
            if (left <= 0) { inner.Dispose(); return 0; }
            var n = inner.Read(buffer, offset, (int)Math.Min(count, left));
            _read += n;
            if (n == 0 || _read >= length) inner.Dispose();
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
