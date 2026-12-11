using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace BasicMedia.Core.Playback;

/// <summary>
/// A small HTTP/1.1 server on 127.0.0.1 for the player's media element: it streams registered local files and
/// proxies registered remote streams with the headers their host wants (Referer, User-Agent…). Unlike WebView2's
/// WebResourceRequested (which reads a whole response before the page sees a byte, one response at a time),
/// a socket gives progressive delivery, parallel range requests for seeking, and aborted transfers stop at once.
/// Only registered random tokens are served, and only to requests addressed to this host name (DNS rebinding).
/// </summary>
/// <summary>Where a stream server address gets its bytes: a file on this PC, or a remote address and the headers it needs.</summary>
public sealed record StreamSource(string? File, string? Url, IReadOnlyDictionary<string, string>? Headers);

public sealed class StreamServer : IDisposable
{
    private static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "TE", "Upgrade", "Proxy-Connection", "Proxy-Authorization", "Accept-Encoding", "Range", "Content-Length" };

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private readonly HttpClient _http;
    private readonly string _allowedOrigin;
    private readonly string _host, _hostAlias;

    public int Port { get; }
    /// <summary>The server's origin, e.g. http://127.0.0.1:52714.</summary>
    public string Origin { get; }
    /// <summary>Unexpected errors (not hang-ups), for the app log.</summary>
    public Action<Exception>? OnError { get; set; }
    /// <summary>Optional request trace (method, path, range, status), for diagnostics.</summary>
    public Action<string>? Trace { get; set; }

    /// <param name="allowedOrigin">The page origin allowed to read responses via CORS (canvas screenshots need it).</param>
    public StreamServer(string allowedOrigin, HttpMessageHandler? upstream = null)
    {
        _allowedOrigin = allowedOrigin;
        _http = new HttpClient(upstream ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Origin = $"http://127.0.0.1:{Port}";
        _host = $"127.0.0.1:{Port}";
        _hostAlias = $"localhost:{Port}";
        _ = AcceptLoop();
    }

    private abstract record Entry;
    private sealed record FileEntry(string Path) : Entry;
    private sealed record ProxyEntry(string Url, IReadOnlyDictionary<string, string> Headers) : Entry;

    /// <summary>Serve a local file; returns its URL (valid for this session).</summary>
    public string AddFile(string path)
    {
        var token = NewToken();
        _entries[token] = new FileEntry(path);
        return $"{Origin}/media/{token}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    /// <summary>
    /// Proxy a remote stream, sending <paramref name="headers"/> upstream; returns its URL (valid for this session).
    /// HLS playlists are rewritten so their segments, keys and variant playlists come through the proxy too.
    /// </summary>
    public string AddProxy(string url, IReadOnlyDictionary<string, string> headers)
    {
        // The same upstream URL with the same headers keeps one token (live playlists are re-read every few seconds).
        var key = $"{RuntimeHelpers.GetHashCode(headers)}|{url}";
        var token = _proxyTokens.GetOrAdd(key, _ =>
        {
            var t = NewToken();
            _entries[t] = new ProxyEntry(url, headers);
            return t;
        });
        // The last path segment rides along (ignored by the server) so the player sees ".m3u8", ".ts", ".mp4"…
        var name = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Path.GetFileName(u.AbsolutePath) : "";
        return $"{Origin}/proxy/{token}/{(name.Length is > 0 and < 120 ? Uri.EscapeDataString(name) : "stream")}";
    }

    private readonly ConcurrentDictionary<string, string> _proxyTokens = new();

    /// <summary>What one of this server's addresses serves: a file on this PC, or a remote stream and its headers.</summary>
    public StreamSource? SourceOf(string url)
    {
        if (!url.StartsWith(Origin + "/", StringComparison.Ordinal) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !_entries.TryGetValue(parts[1], out var e)) return null;
        return e switch
        {
            FileEntry f => new StreamSource(f.Path, null, null),
            ProxyEntry p => new StreamSource(null, p.Url, p.Headers),
            _ => null,
        };
    }

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        _http.Dispose();
    }

    // ---- connections -------------------------------------------------------------------------

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await _listener.AcceptSocketAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(() => ServeConnection(socket));
        }
    }

    private async Task ServeConnection(Socket socket)
    {
        socket.NoDelay = true;
        await using var stream = new NetworkStream(socket, ownsSocket: true);
        var reader = new HeadReader(stream);
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                Request? req;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(60)); // idle keep-alive connections close after a minute
                    req = await reader.ReadAsync(idle.Token);
                }
                if (req is null || !await Handle(req, stream, _stop.Token)) return;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { } // the player hung up
        catch (Exception e) { OnError?.Invoke(e); }
    }

    /// <summary>Answers one request; returns whether the connection can be reused.</summary>
    private async Task<bool> Handle(Request req, Stream client, CancellationToken ct)
    {
        var keepAlive = !string.Equals(req["Connection"], "close", StringComparison.OrdinalIgnoreCase);
        var host = req["Host"];
        if (!string.Equals(host, _host, StringComparison.OrdinalIgnoreCase) && !string.Equals(host, _hostAlias, StringComparison.OrdinalIgnoreCase))
        {
            await WriteHead(client, 421, "Misdirected Request", [], 0, false, ct);
            return false;
        }
        if (req.Method == "OPTIONS")
        {
            var allow = new List<(string, string)> { ("Access-Control-Allow-Methods", "GET, HEAD, OPTIONS"), ("Access-Control-Max-Age", "600") };
            if (req["Access-Control-Request-Headers"] is { } rh) allow.Add(("Access-Control-Allow-Headers", rh));
            if (req["Access-Control-Request-Private-Network"] is not null) allow.Add(("Access-Control-Allow-Private-Network", "true"));
            await WriteHead(client, 204, "No Content", allow, 0, keepAlive, ct);
            return keepAlive;
        }
        if (req.Method is not ("GET" or "HEAD"))
        {
            await WriteHead(client, 405, "Method Not Allowed", [("Allow", "GET, HEAD, OPTIONS")], 0, false, ct);
            return false;
        }
        var parts = req.Target.Split('?', 2)[0].Trim('/').Split('/');
        if (parts.Length >= 2 && _entries.TryGetValue(parts[1], out var entry))
        {
            if (parts[0] == "media" && entry is FileEntry f) return await ServeFile(req, client, f.Path, keepAlive, ct);
            if (parts[0] == "proxy" && entry is ProxyEntry p) return await ServeProxy(req, client, p, keepAlive, ct);
        }
        Trace?.Invoke($"{req.Method} {parts.FirstOrDefault()} → 404");
        await WriteHead(client, 404, "Not Found", [], 0, keepAlive, ct);
        return keepAlive;
    }

    private async Task<bool> ServeFile(Request req, Stream client, string path, bool keepAlive, CancellationToken ct)
    {
        FileStream fs;
        try { fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await WriteHead(client, 404, "Not Found", [], 0, keepAlive, ct);
            return keepAlive;
        }
        await using (fs)
        {
            var total = fs.Length;
            var range = req["Range"];
            var (status, start, end) = ParseRange(range, total);
            Trace?.Invoke($"{req.Method} media {range ?? "(all)"} → {status}");
            if (status == 416)
            {
                await WriteHead(client, 416, "Range Not Satisfiable", [("Content-Range", $"bytes */{total}")], 0, keepAlive, ct);
                return keepAlive;
            }
            var length = end - start + 1;
            var headers = new List<(string, string)> { ("Content-Type", MimeOf(path)), ("Accept-Ranges", "bytes") };
            if (status == 206) headers.Add(("Content-Range", $"bytes {start}-{end}/{total}"));
            await WriteHead(client, status, status == 206 ? "Partial Content" : "OK", headers, length, keepAlive, ct);
            if (req.Method == "HEAD" || length <= 0) return keepAlive;
            fs.Position = start;
            return await Pump(fs, client, length, ct) == length && keepAlive;
        }
    }

    private async Task<bool> ServeProxy(Request req, Stream client, ProxyEntry p, bool keepAlive, CancellationToken ct)
    {
        using var up = new HttpRequestMessage(req.Method == "HEAD" ? HttpMethod.Head : HttpMethod.Get, p.Url);
        foreach (var (k, v) in p.Headers)
            if (!HopHeaders.Contains(k)) up.Headers.TryAddWithoutValidation(k, v);
        var range = req["Range"];
        // Playlists are small and rewritten whole, so they are never fetched in ranges.
        if (range is not null && !IsPlaylist(null, p.Url)) up.Headers.TryAddWithoutValidation("Range", range);

        HttpResponseMessage resp;
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connect.CancelAfter(TimeSpan.FromSeconds(30));
            try { resp = await _http.SendAsync(up, HttpCompletionOption.ResponseHeadersRead, connect.Token); }
            catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                Trace?.Invoke($"{req.Method} proxy {range ?? "(all)"} → 502 ({e.Message})");
                await WriteHead(client, 502, "Bad Gateway", [], 0, keepAlive, ct);
                return keepAlive;
            }
        }
        using (resp)
        {
            var status = (int)resp.StatusCode;
            var c = resp.Content.Headers;
            Trace?.Invoke($"{req.Method} proxy {range ?? "(all)"} → {status} {c.ContentLength?.ToString() ?? "?"} bytes");
            var type = c.ContentType?.ToString();
            var whole = status == 200 || (status == 206 && c.ContentRange is { From: 0, To: { } to, Length: { } len } && to + 1 == len);
            if (whole && IsPlaylist(type, p.Url) && c.ContentLength is null or < 8 * 1024 * 1024)
                return await ServePlaylist(req, client, resp, p, keepAlive, ct);
            var headers = new List<(string, string)> { ("Content-Type", string.IsNullOrEmpty(type) || type.StartsWith("text/plain") ? MimeOf(new Uri(p.Url).AbsolutePath, "video/mp4") : type) };
            if (c.ContentRange is { } cr) headers.Add(("Content-Range", cr.ToString()));
            if (c.ContentRange is not null || resp.Headers.AcceptRanges.Contains("bytes")) headers.Add(("Accept-Ranges", "bytes"));
            var length = c.ContentLength;
            var reuse = keepAlive && length is not null; // without a length the end of the body is the end of the connection
            await WriteHead(client, status, resp.ReasonPhrase ?? "OK", headers, length, reuse, ct);
            if (req.Method == "HEAD") return reuse;
            await using var body = await resp.Content.ReadAsStreamAsync(ct);
            var sent = await Pump(body, client, length, ct); // a hang-up throws here; disposing resp aborts the download
            return reuse && sent == length;
        }
    }

    private static bool IsPlaylist(string? contentType, string url) =>
        contentType?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true
        || (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)));

    /// <summary>An HLS playlist: every URI in it (segments, keys, init maps, variants, renditions) is pointed at the proxy.</summary>
    private async Task<bool> ServePlaylist(Request req, Stream client, HttpResponseMessage resp, ProxyEntry p, bool keepAlive, CancellationToken ct)
    {
        string text;
        await using (var body = await resp.Content.ReadAsStreamAsync(ct))
        using (var reader = new StreamReader(body, Encoding.UTF8))
            text = await reader.ReadToEndAsync(ct);
        if (!text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith("#EXTM3U", StringComparison.Ordinal))
        {
            // Not a playlist after all (a mislabelled file): hand it over unchanged.
            var raw = Encoding.UTF8.GetBytes(text);
            await WriteHead(client, 200, "OK", [("Content-Type", resp.Content.Headers.ContentType?.ToString() ?? "application/octet-stream")], raw.Length, keepAlive, ct);
            if (req.Method != "HEAD") await client.WriteAsync(raw, ct);
            return keepAlive;
        }
        var baseUri = resp.RequestMessage?.RequestUri ?? new Uri(p.Url); // after redirects, relative URIs resolve against the final address
        var bytes = Encoding.UTF8.GetBytes(RewritePlaylist(text, baseUri, p.Headers));
        await WriteHead(client, 200, "OK", [("Content-Type", "application/vnd.apple.mpegurl")], bytes.Length, keepAlive, ct);
        if (req.Method != "HEAD") await client.WriteAsync(bytes, ct);
        return keepAlive;
    }

    private static readonly System.Text.RegularExpressions.Regex UriAttr = new("URI=\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public string RewritePlaylist(string text, Uri baseUri, IReadOnlyDictionary<string, string> headers)
    {
        string Proxied(string reference)
        {
            reference = reference.Trim();
            if (reference.Length == 0 || reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || reference.StartsWith("skd:", StringComparison.OrdinalIgnoreCase))
                return reference; // inline data and FairPlay key ids are not fetched over HTTP
            return Uri.TryCreate(baseUri, reference, out var abs) && (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps)
                ? AddProxy(abs.AbsoluteUri, headers) : reference;
        }
        var sb = new StringBuilder(text.Length * 2);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) { }
            else if (line[0] == '#') sb.Append(UriAttr.Replace(line, m => $"URI=\"{Proxied(m.Groups[1].Value)}\""));
            else sb.Append(Proxied(line));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Copies up to <paramref name="limit"/> bytes as they arrive; gives up when the source stalls for a minute.</summary>
    private static async Task<long> Pump(Stream from, Stream to, long? limit, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            long sent = 0, left = limit ?? long.MaxValue;
            while (left > 0)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(60));
                var n = await from.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), idle.Token);
                if (n == 0) break;
                await to.WriteAsync(buf.AsMemory(0, n), idle.Token);
                sent += n;
                left -= n;
            }
            return sent;
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private async Task WriteHead(Stream client, int status, string reason, IEnumerable<(string Name, string Value)> headers, long? length, bool keepAlive, CancellationToken ct)
    {
        var sb = new StringBuilder($"HTTP/1.1 {status} {reason}\r\n");
        foreach (var (k, v) in headers) sb.Append(k).Append(": ").Append(v).Append("\r\n");
        if (length is { } n) sb.Append("Content-Length: ").Append(n).Append("\r\n");
        sb.Append("Access-Control-Allow-Origin: ").Append(_allowedOrigin).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append(keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n");
        sb.Append("\r\n");
        await client.WriteAsync(Encoding.Latin1.GetBytes(sb.ToString()), ct);
    }

    /// <summary>One byte range of a resource of <paramref name="total"/> bytes: 200 for the whole thing, 206 for a range, 416 when unsatisfiable.</summary>
    public static (int Status, long Start, long End) ParseRange(string? header, long total)
    {
        if (header is null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return (200, 0, total - 1);
        var spec = header[6..].Split(',')[0].Trim().Split('-');
        if (spec.Length != 2) return (200, 0, total - 1);
        long start, end;
        if (spec[0].Length == 0) // suffix: the last N bytes
        {
            if (!long.TryParse(spec[1], out var suffix) || suffix <= 0) return (416, 0, -1);
            start = Math.Max(0, total - suffix);
            end = total - 1;
        }
        else
        {
            if (!long.TryParse(spec[0], out start)) return (200, 0, total - 1);
            end = spec[1].Length > 0 && long.TryParse(spec[1], out var e) ? Math.Min(e, total - 1) : total - 1;
        }
        if (start >= total || end < start) return (416, 0, -1);
        return (206, start, end);
    }

    public static string MimeOf(string path, string fallback = "application/octet-stream") => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mov" => "video/mp4",
        ".webm" or ".mkv" => "video/webm",
        ".ogv" => "video/ogg",
        ".mp3" => "audio/mpeg",
        ".m4a" or ".aac" => "audio/mp4",
        ".flac" => "audio/flac",
        ".wav" => "audio/wav",
        ".ogg" or ".opus" => "audio/ogg",
        ".m3u8" or ".m3u" => "application/vnd.apple.mpegurl",
        ".ts" => "video/mp2t",
        ".m4s" => "video/iso.segment",
        _ => Sniffed(path) ?? fallback,
    };

    /// <summary>A local file whose name doesn't say (a .vid): its first bytes do. URL paths are never looked up.</summary>
    private static string? Sniffed(string path) =>
        Path.IsPathFullyQualified(path) && File.Exists(path)
            ? Models.MediaSniff.Container(path) switch { "mp4" => "video/mp4", "webm" => "video/webm", "ogg" => "video/ogg", _ => null }
            : null;

    // ---- request heads -----------------------------------------------------------------------

    private sealed record Request(string Method, string Target, Dictionary<string, string> Headers)
    {
        public string? this[string name] => Headers.TryGetValue(name, out var v) ? v : null;
    }

    /// <summary>Reads request heads off a connection; GET/HEAD/OPTIONS carry no body.</summary>
    private sealed class HeadReader(Stream s)
    {
        private readonly byte[] _buf = new byte[16 * 1024];
        private int _len;

        public async Task<Request?> ReadAsync(CancellationToken ct)
        {
            while (true)
            {
                var end = _buf.AsSpan(0, _len).IndexOf("\r\n\r\n"u8);
                if (end >= 0)
                {
                    var head = Encoding.Latin1.GetString(_buf, 0, end);
                    var used = end + 4;
                    Buffer.BlockCopy(_buf, used, _buf, 0, _len - used);
                    _len -= used;
                    return Parse(head);
                }
                if (_len == _buf.Length) throw new IOException("request head too large");
                var n = await s.ReadAsync(_buf.AsMemory(_len), ct);
                if (n == 0) return null;
                _len += n;
            }
        }

        private static Request Parse(string head)
        {
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            if (first.Length < 3) throw new IOException("bad request line");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var i = line.IndexOf(':');
                if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
            return new Request(first[0], first[1], headers);
        }
    }
}
