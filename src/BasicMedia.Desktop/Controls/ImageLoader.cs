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
    private static readonly SemaphoreSlim PageGate = new(2); // a chapter's first page can be a tall strip: two at a time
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
    /// <summary>The store's names: a hidden name says nothing, the name remembered for it tells a GIF.</summary>
    public static AssetStore? Store { get; set; }
    /// <summary>Opens comics' chapters wherever they are (the user's folders, or the library, sealed).</summary>
    public static ChapterFiles? Chapters { get; set; }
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

    /// <summary>Marks a source as Windows' own thumbnail of a file (a video's frame, see <see cref="ShellThumbs"/>).</summary>
    public const string ThumbPrefix = "thumb:";

    /// <summary>The source for Windows' thumbnail of <paramref name="file"/> (nothing is decoded or saved by the app).</summary>
    public static string Thumb(string file) => ThumbPrefix + file;

    /// <summary>Marks a source as the first page of a comic's chapter (a folder of pictures, or a .cbz/.zip).</summary>
    public const string PagePrefix = "page:";

    /// <summary>
    /// The source for the first page of the chapter at <paramref name="chapterPath"/>: read and shrunk in memory, its top
    /// kept (a webtoon's strip is tall), never saved anywhere.
    /// </summary>
    public static string FirstPage(string chapterPath) => PagePrefix + chapterPath;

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

    /// <summary>Whether a source is a GIF picture (by its name, or the name remembered for a hidden one), so it may be animated.</summary>
    public static bool IsGif(string? src)
    {
        if (src is not { Length: > 0 } || src.StartsWith(ThumbPrefix, StringComparison.Ordinal) || src.StartsWith(PagePrefix, StringComparison.Ordinal)) return false;
        var path = src.Split('?', '#')[0];
        if (Store is { } store && !IsUrl(src) && AssetStore.IsHidden(path))
            return HiddenGifs.GetOrAdd(path, p =>
            {
                try { return Path.GetExtension(store.NameOf(p)).Equals(".gif", StringComparison.OrdinalIgnoreCase); }
                catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException) { return false; }
            });
        return Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);
    }

    // a hidden name is never reused for another file, so what it is can be remembered for good
    private static readonly ConcurrentDictionary<string, bool> HiddenGifs = new();

    // the last few animations, in memory only (they are big: every frame is a whole picture)
    private static readonly List<(string Key, ImageAnimation Anim)> Animations = [];

    /// <summary>
    /// The frames of an animated GIF in the same box as <see cref="LoadAsync"/> (or <see cref="LoadFitAsync"/> with
    /// <paramref name="fit"/>); null for anything else, a still GIF included.
    /// </summary>
    public static async Task<ImageAnimation?> LoadAnimationAsync(string src, int w, int h, bool fit = false, CancellationToken ct = default)
    {
        if (Placeholders || !IsGif(src)) return null;
        var key = Key(src, w, h, fit);
        lock (Animations)
        {
            var i = Animations.FindIndex(a => a.Key == key);
            if (i >= 0)
            {
                var hit = Animations[i];
                Animations.RemoveAt(i);
                Animations.Add(hit);
                return hit.Anim;
            }
        }
        try
        {
            var file = IsUrl(src) ? await DownloadAsync(src, ct) : ResolveFile(src);
            if (file is null || !File.Exists(file)) return null;
            await Gate.WaitAsync(ct);
            ImageAnimation? anim;
            try
            {
                anim = await Task.Run(() =>
                {
                    using var fs = OpenFile(file);
                    return GifFrames.Decode(fs, w, h, fit);
                }, ct);
            }
            finally { Gate.Release(); }
            if (anim is null) return null;
            lock (Animations)
            {
                Animations.Add((key, anim));
                while (Animations.Count > 4 || (Animations.Count > 1 && Animations.Sum(a => a.Anim.Bytes) > 160L << 20)) Animations.RemoveAt(0);
            }
            return anim;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    private static async Task<BitmapSource?> Load(string src, int w, int h, bool fit, CancellationToken ct)
    {
        var key = Key(src, w, h, fit);
        if (Get(key) is { } hit) return hit;
        Interlocked.Increment(ref _pending);
        try
        {
            string? file;
            if (Placeholders) return null;
            if (src.StartsWith(ThumbPrefix, StringComparison.Ordinal))
            {
                var thumb = await ShellThumbs.GetAsync(src[ThumbPrefix.Length..], Math.Max(Bucket(w), Bucket(h)), ct);
                if (thumb is not null) Add(key, thumb);
                return thumb;
            }
            if (src.StartsWith(PagePrefix, StringComparison.Ordinal))
            {
                await PageGate.WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var page = await Task.Run(() => DecodeFirstPage(src[PagePrefix.Length..], w, h), ct);
                    if (page is not null) Add(key, page);
                    return page;
                }
                finally { PageGate.Release(); }
            }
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

    /// <summary>
    /// A chapter's first page, just big enough to cover a <paramref name="w"/> × <paramref name="h"/> box. A page taller
    /// than the box (a webtoon's strip) keeps only its top, copied out so the rest isn't held in memory.
    /// </summary>
    private static BitmapSource? DecodeFirstPage(string chapterPath, int w, int h)
    {
        var files = Chapters;
        if (files is not null ? !files.Exists(chapterPath) : !File.Exists(chapterPath) && !Directory.Exists(chapterPath)) return null;
        byte[] data;
        try
        {
            using var book = files?.Open(chapterPath) ?? Core.Comics.ComicBook.Open(chapterPath);
            if (book.Count == 0) return null;
            data = book.Read(0);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException) { return null; }
        using var ms = new MemoryStream(data, writable: false);
        int pw, ph;
        try
        {
            var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            pw = frame.PixelWidth;
            ph = frame.PixelHeight;
        }
        catch { return null; }
        if (pw <= 0 || ph <= 0) return null;
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bi.StreamSource = ms;
        if (w > 0 && h > 0)
        {
            var scale = Math.Max((double)w / pw, (double)h / ph);
            if (scale < 1) bi.DecodePixelWidth = Math.Max(1, (int)Math.Ceiling(pw * scale));
        }
        bi.EndInit();
        bi.Freeze();
        if (w <= 0 || h <= 0) return bi;
        var keep = (int)Math.Ceiling(bi.PixelWidth * (double)h / w);
        if (bi.PixelHeight <= keep * 1.05) return bi;
        var top = new CroppedBitmap(bi, new System.Windows.Int32Rect(0, 0, bi.PixelWidth, keep));
        var stride = top.PixelWidth * ((top.Format.BitsPerPixel + 7) / 8);
        var pixels = new byte[stride * top.PixelHeight];
        top.CopyPixels(pixels, stride, 0);
        var copy = BitmapSource.Create(top.PixelWidth, top.PixelHeight, top.DpiX, top.DpiY, top.Format, top.Palette, pixels, stride);
        copy.Freeze();
        return copy;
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
    /// Web thumbnails are cached on disk (Data\cache\web\&lt;sha1&gt;.img, sealed; with hidden names no ".img") so the
    /// app works offline after one fetch.
    /// </summary>
    public static Task<string?> DownloadAsync(string url, CancellationToken ct)
    {
        if (Paths is null) return Task.FromResult<string?>(null);
        var bare = Path.Combine(Paths.WebThumbCacheDir, Hash(url));
        if (File.Exists(bare)) return Task.FromResult<string?>(bare);
        var named = bare + ".img";
        if (File.Exists(named)) return Task.FromResult<string?>(named);
        if (!AllowNetwork || FailedUrls.ContainsKey(url)) return Task.FromResult<string?>(null);
        return Downloads.GetOrAdd(url, u => Fetch(u, HideThumbNames() ? bare : named));
    }

    private static bool HideThumbNames()
    {
        try { return Store?.HideNames == true; }
        catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException) { return false; }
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
