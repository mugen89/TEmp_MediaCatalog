using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core;
using BasicMedia.Core.Data;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Decodes images off the UI thread, sized to what is shown, with a byte-budgeted LRU cache.
/// Sources: asset-relative paths ("cat12/a.jpg"), absolute file paths, or http(s) URLs (cached under Data\cache\web).
/// The app's own pictures are sealed (<see cref="AssetVault"/>): every file is read through <see cref="Vault"/>, which
/// opens sealed files and passes plain ones (the user's own files, pictures from before sealing) through.
/// </summary>
public static class ImageLoader
{
    private static readonly SemaphoreSlim Gate = new(4);
    private static readonly SemaphoreSlim NetGate = new(4);
    private static readonly object Sync = new();
    private static readonly LinkedList<(string Key, BitmapSource Bmp, long Bytes)> Lru = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Bmp, long Bytes)>> Index = new();
    private static readonly ConcurrentDictionary<string, byte> FailedUrls = new();
    private static readonly ConcurrentDictionary<string, Task<string?>> Downloads = new();
    private static long _bytes;
    private const long Budget = 320L * 1024 * 1024;
    private static int _pending;
    private static HttpClient? _http;

    public static AppPaths? Paths { get; set; }
    /// <summary>Opens sealed pictures and seals downloaded link thumbnails.</summary>
    public static AssetVault? Vault { get; set; }
    /// <summary>When set, every image is replaced by a neutral placeholder (dev screenshots of private libraries).</summary>
    public static bool Placeholders { get; set; }
    /// <summary>Allow fetching web thumbnails (off = only already-cached ones).</summary>
    public static bool AllowNetwork { get; set; } = true;
    public static int Pending => Volatile.Read(ref _pending);

    private static HttpClient Http => _http ??= CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        return h;
    }

    public static string? ResolveFile(string? src)
    {
        if (string.IsNullOrWhiteSpace(src) || IsUrl(src)) return null;
        return Path.IsPathRooted(src) ? src : Paths?.AssetAbs(src);
    }

    public static bool IsUrl(string s) => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Key(string src, int w, int h, bool fit = false) => $"{src}|{Bucket(w)}x{Bucket(h)}{(fit ? "|fit" : "")}";
    private static int Bucket(int v) => v <= 0 ? 0 : (int)(Math.Ceiling(v / 64.0) * 64);

    public static BitmapSource? TryGet(string src, int w, int h) => Get(Key(src, w, h));

    public static BitmapSource? TryGetFit(string src, int w, int h) => Get(Key(src, w, h, fit: true));

    private static BitmapSource? Get(string key)
    {
        lock (Sync)
        {
            if (!Index.TryGetValue(key, out var node)) return null;
            Lru.Remove(node);
            Lru.AddFirst(node);
            return node.Value.Bmp;
        }
    }

    /// <summary>Load an image decoded to cover a w×h box (device pixels). Returns null when unavailable.</summary>
    public static Task<BitmapSource?> LoadAsync(string src, int w, int h, CancellationToken ct = default) => Load(src, w, h, false, ct);

    /// <summary>Load an image decoded to fit inside a w×h box, never larger than the file (the full-window viewer).</summary>
    public static Task<BitmapSource?> LoadFitAsync(string src, int w, int h, CancellationToken ct = default) => Load(src, w, h, true, ct);

    private static async Task<BitmapSource?> Load(string src, int w, int h, bool fit, CancellationToken ct)
    {
        var key = Key(src, w, h, fit);
        if (Get(key) is { } hit) return hit;
        Interlocked.Increment(ref _pending);
        try
        {
            string? file;
            if (Placeholders) return null;
            if (IsUrl(src)) file = await DownloadAsync(src, ct);
            else file = ResolveFile(src);
            if (file is null || !File.Exists(file)) return null;
            await Gate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var bmp = await Task.Run(() => Decode(file, w, h, fit), ct);
                if (bmp is not null) Add(key, bmp);
                return bmp;
            }
            finally { Gate.Release(); }
        }
        catch (OperationCanceledException) { return null; }
        catch { return null; }
        finally { Interlocked.Decrement(ref _pending); }
    }

    /// <summary>The pixel size of an image file without decoding it, or null when it can't be read.</summary>
    public static (int Width, int Height)? MeasureFile(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            using var fs = OpenFile(file);
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            return frame.PixelWidth > 0 && frame.PixelHeight > 0 ? (frame.PixelWidth, frame.PixelHeight) : null;
        }
        catch { return null; }
    }

    /// <summary>A picture's plain bytes as a seekable stream (sealed ones are opened in memory).</summary>
    private static Stream OpenFile(string file) => Vault is { } v
        ? v.OpenRead(file)
        : new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    private static BitmapSource? Decode(string file, int w, int h, bool fit = false)
    {
        using var fs = OpenFile(file);
        int pw = 0, ph = 0;
        try
        {
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            pw = frame.PixelWidth; ph = frame.PixelHeight;
        }
        catch { }
        fs.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = fs;
        if (pw > 0 && ph > 0 && (w > 0 || h > 0))
        {
            // Cover: decode just big enough to cover the box (UniformToFill crops the rest).
            // Fit: just big enough to fill the box without cropping.
            var sw = w > 0 ? (double)w / pw : double.MaxValue;
            var sh = h > 0 ? (double)h / ph : double.MaxValue;
            var scale = fit ? Math.Min(sw, sh) : Math.Max(w > 0 ? sw : 0, h > 0 ? sh : 0);
            if (scale < 1) bi.DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(pw * scale));
        }
        else if (w > 0) bi.DecodePixelWidth = w;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static void Add(string key, BitmapSource bmp)
    {
        var bytes = (long)bmp.PixelWidth * bmp.PixelHeight * 4;
        lock (Sync)
        {
            if (Index.TryGetValue(key, out var old)) { Lru.Remove(old); _bytes -= old.Value.Bytes; }
            var node = Lru.AddFirst((key, bmp, bytes));
            Index[key] = node;
            _bytes += bytes;
            while (_bytes > Budget && Lru.Last is { } last)
            {
                Lru.RemoveLast();
                Index.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
            }
        }
    }

    /// <summary>
    /// Web thumbnails are cached on disk (Data\cache\web\&lt;sha1&gt;, sealed) so the app works offline after one fetch.
    /// </summary>
    public static Task<string?> DownloadAsync(string url, CancellationToken ct)
    {
        if (Paths is null) return Task.FromResult<string?>(null);
        var file = Path.Combine(Paths.WebThumbCacheDir, Hash(url) + ".img");
        if (File.Exists(file)) return Task.FromResult<string?>(file);
        if (!AllowNetwork || FailedUrls.ContainsKey(url)) return Task.FromResult<string?>(null);
        return Downloads.GetOrAdd(url, u => Fetch(u, file));
    }

    private static async Task<string?> Fetch(string url, string file)
    {
        await NetGate.WaitAsync();
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > MaxThumbBytes) { FailedUrls[url] = 1; return null; }
            using var body = new MemoryStream();
            await using (var net = await resp.Content.ReadAsStreamAsync())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await net.ReadAsync(buffer)) > 0)
                {
                    body.Write(buffer, 0, n);
                    if (body.Length > MaxThumbBytes) { FailedUrls[url] = 1; return null; }
                }
            }
            var bytes = body.ToArray();
            await Task.Run(() =>
            {
                if (Vault is { } v) v.WriteAllBytes(file, bytes);
                else File.WriteAllBytes(file, bytes);
            });
            return file;
        }
        catch { FailedUrls[url] = 1; return null; }
        finally { NetGate.Release(); Downloads.TryRemove(url, out _); }
    }

    private const long MaxThumbBytes = 32L * 1024 * 1024;

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    public static void Clear()
    {
        lock (Sync) { Lru.Clear(); Index.Clear(); _bytes = 0; }
    }
}
