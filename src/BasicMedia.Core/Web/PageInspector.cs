using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BasicMedia.Core.Web;

/// <summary>A video file or stream a page points at.</summary>
public sealed record MediaLink(string Url, string? Type = null, int Height = 0)
{
    public bool IsHls => Type?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true || PageInspector.PathHasExtension(Url, ".m3u8");
}

/// <summary>What a web page says about itself: its title, picture and length, and the video it carries.</summary>
public sealed class PageInfo
{
    /// <summary>The page's final address, after redirects.</summary>
    public string Url { get; init; } = "";
    public string? Title { get; set; }
    public string? Thumbnail { get; set; }
    public double Duration { get; set; }
    public string? SiteName { get; set; }
    /// <summary>Direct files and HLS streams, best first.</summary>
    public List<MediaLink> Media { get; } = [];
    /// <summary>Embeddable player pages, best first.</summary>
    public List<string> Embeds { get; } = [];
}

public sealed class PageFetchException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// Reads a page the way link previews do: schema.org VideoObject (JSON-LD), Open Graph and Twitter cards, oEmbed,
/// and plain &lt;video&gt;/&lt;source&gt; tags. No site-specific code: it works for any site that describes its video.
/// </summary>
public static partial class PageInspector
{
    public const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36 Edg/142.0.0.0";
    private const int MaxHtml = 3 * 1024 * 1024;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 8,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = true,
        CookieContainer = new CookieContainer(), // some sites set a consent cookie on the first hop of a redirect
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    private static HttpRequestMessage Get(string url, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserAgent);
        req.Headers.TryAddWithoutValidation("Accept", accept);
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        return req;
    }

    public static async Task<PageInfo> FetchAsync(string url, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var req = Get(url, "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!res.IsSuccessStatusCode) throw new PageFetchException((int)res.StatusCode, $"The site answered {(int)res.StatusCode} {res.ReasonPhrase}.");
        var final = res.RequestMessage?.RequestUri ?? new Uri(url);
        var info = new PageInfo { Url = final.AbsoluteUri };
        var type = res.Content.Headers.ContentType?.MediaType ?? "";
        if (type.StartsWith("video/") || type.StartsWith("audio/") || type.Contains("mpegurl"))
        {
            info.Media.Add(new MediaLink(final.AbsoluteUri, type)); // the link is the media itself
            return info;
        }
        if (type.Length > 0 && !type.Contains("html") && !type.Contains("xml")) return info;
        var html = await ReadTextAsync(res.Content, MaxHtml, cts.Token);
        Parse(html, final, info);
        if (OEmbedHref(html, final) is { } oembed && (info.Embeds.Count == 0 || info.Title is null))
        {
            try { await AddOEmbedAsync(oembed, info, cts.Token); }
            catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        return info;
    }

    /// <summary>Is <paramref name="url"/> really media? A two-byte range request (HLS: the playlist head) with the headers the player will send.</summary>
    public static async Task<bool> ProbeAsync(MediaLink link, IReadOnlyDictionary<string, string> headers, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        using var req = new HttpRequestMessage(HttpMethod.Get, link.Url);
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        if (!link.IsHls) req.Headers.TryAddWithoutValidation("Range", "bytes=0-1");
        try
        {
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!res.IsSuccessStatusCode) return false;
            var type = res.Content.Headers.ContentType?.MediaType ?? "";
            if (link.IsHls || type.Contains("mpegurl"))
            {
                var head = await ReadTextAsync(res.Content, 4096, cts.Token);
                return head.TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal);
            }
            return !type.StartsWith("text/") && !type.Contains("json") && !type.Contains("xml");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    private static async Task<string> ReadTextAsync(HttpContent content, int max, CancellationToken ct)
    {
        await using var s = await content.ReadAsStreamAsync(ct);
        var buf = new byte[max];
        var n = 0;
        int r;
        while (n < max && (r = await s.ReadAsync(buf.AsMemory(n, max - n), ct)) > 0) n += r;
        Encoding enc;
        try { enc = content.Headers.ContentType?.CharSet is { Length: > 0 } cs ? Encoding.GetEncoding(cs.Trim('"')) : Encoding.UTF8; }
        catch (ArgumentException) { enc = Encoding.UTF8; }
        return enc.GetString(buf, 0, n);
    }

    // ---- parsing ---------------------------------------------------------------------------------

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex MetaTag();
    [GeneratedRegex(@"<(video|source)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex VideoTag();
    [GeneratedRegex(@"<iframe\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IframeTag();
    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex LinkTag();
    [GeneratedRegex(@"<title[^>]*>([^<]{1,400})</title>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TitleTag();
    [GeneratedRegex(@"<script\b[^>]*type\s*=\s*[""']?application/ld\+json[""']?[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)] private static partial Regex LdJson();
    [GeneratedRegex(@"([\w:.-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))", RegexOptions.CultureInvariant)] private static partial Regex Attr();
    [GeneratedRegex(@"(\d{3,4})\s*p?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Height();

    private static Dictionary<string, string> Attrs(string tag)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Attr().Matches(tag))
            d.TryAdd(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value));
        return d;
    }

    internal static void Parse(string html, Uri page, PageInfo info)
    {
        var media = new List<(MediaLink Link, int Rank)>();
        var embeds = new List<(string Url, int Rank)>();
        void AddMedia(string? url, string? type, int height, int rank)
        {
            if (Absolute(url, page) is not { } abs) return;
            var t = type?.ToLowerInvariant();
            if (t is not null && (t.Contains("html") || t.Contains("flash"))) { AddEmbed(abs, rank); return; }
            if (PathHasExtension(abs, ".mpd") || t?.Contains("dash") == true) return; // DASH is not playable by the built-in player
            if (t is null && !LooksLikeMedia(abs)) { AddEmbed(abs, rank); return; }
            media.Add((new MediaLink(abs, t, height), rank));
        }
        void AddEmbed(string? url, int rank)
        {
            if (Absolute(url, page) is { } abs && !LooksLikeMedia(abs)) embeds.Add((abs, rank));
        }

        // Open Graph, Twitter cards, microdata
        var metas = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in MetaTag().Matches(html))
        {
            var a = Attrs(m.Value);
            var key = a.GetValueOrDefault("property") ?? a.GetValueOrDefault("name") ?? a.GetValueOrDefault("itemprop");
            var value = a.GetValueOrDefault("content");
            if (key is null || string.IsNullOrWhiteSpace(value)) continue;
            if (!metas.TryGetValue(key, out var list)) metas[key] = list = [];
            list.Add(value.Trim());
        }
        string? Meta(params string[] keys) => keys.Select(k => metas.GetValueOrDefault(k)?.FirstOrDefault()).FirstOrDefault(v => v is not null);

        info.Title ??= Meta("og:title", "twitter:title", "name");
        info.Thumbnail ??= Absolute(Meta("og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src", "thumbnailUrl"), page);
        info.SiteName ??= Meta("og:site_name");
        if (info.Duration <= 0 && Meta("og:video:duration", "video:duration", "duration") is { } dur) info.Duration = ParseDuration(dur);
        var ogType = Meta("og:video:type");
        var ogHeight = int.TryParse(Meta("og:video:height"), out var oh) ? oh : 0;
        foreach (var key in new[] { "og:video:secure_url", "og:video:url", "og:video" })
            foreach (var v in metas.GetValueOrDefault(key) ?? []) AddMedia(v, ogType, ogHeight, 2);
        foreach (var v in metas.GetValueOrDefault("twitter:player:stream") ?? []) AddMedia(v, Meta("twitter:player:stream:content_type"), 0, 3);
        foreach (var v in metas.GetValueOrDefault("twitter:player") ?? []) AddEmbed(v, 3);
        foreach (var v in metas.GetValueOrDefault("contentUrl") ?? []) AddMedia(v, null, 0, 1);
        foreach (var v in metas.GetValueOrDefault("embedUrl") ?? []) AddEmbed(v, 1);

        // schema.org VideoObject
        foreach (Match m in LdJson().Matches(html))
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(m.Groups[1].Value.Trim(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
            catch (JsonException) { continue; }
            using (doc)
                foreach (var v in VideoObjects(doc.RootElement, 0))
                {
                    info.Title ??= Str(v, "name") is { } n ? WebUtility.HtmlDecode(n) : null;
                    info.Thumbnail ??= Absolute(FirstUrl(v, "thumbnailUrl") ?? FirstUrl(v, "thumbnail") ?? FirstUrl(v, "image"), page);
                    if (info.Duration <= 0 && Str(v, "duration") is { } d) info.Duration = ParseDuration(d);
                    var h = v.TryGetProperty("height", out var hp) ? ParseHeight(hp.ValueKind == JsonValueKind.Number ? hp.GetRawText() : hp.ToString()) : 0;
                    AddMedia(Str(v, "contentUrl"), Str(v, "encodingFormat"), h, 0);
                    AddEmbed(Str(v, "embedUrl"), 0);
                }
        }

        // <video src> / <source src type size|res|label>
        foreach (Match m in VideoTag().Matches(html))
        {
            var a = Attrs(m.Value);
            var src = a.GetValueOrDefault("src") ?? a.GetValueOrDefault("data-src");
            if (src is null || src.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) continue;
            var height = new[] { "size", "res", "data-res", "label", "title", "data-quality", "quality", "height" }
                .Select(k => ParseHeight(a.GetValueOrDefault(k))).FirstOrDefault(h => h > 0);
            var type = a.GetValueOrDefault("type");
            if (type is not null || LooksLikeMedia(src)) AddMedia(src, type ?? "video/mp4", height, 4);
            if (info.Thumbnail is null && a.GetValueOrDefault("poster") is { } poster) info.Thumbnail = Absolute(poster, page);
        }

        // a page that embeds a player (an article with a video): only full-screen-capable frames, which ads rarely are
        foreach (Match m in IframeTag().Matches(html))
        {
            var a = Attrs(m.Value);
            if (!a.ContainsKey("allowfullscreen") && !(a.GetValueOrDefault("allow")?.Contains("fullscreen") ?? false)) continue;
            var src = a.GetValueOrDefault("src") ?? a.GetValueOrDefault("data-src");
            if (src is not null && Regex.IsMatch(src, @"/(embed|player|e)/|player\.|/embed\b|\bembed=", RegexOptions.IgnoreCase)) AddEmbed(src, 5);
        }

        info.Title ??= TitleTag().Match(html) is { Success: true } t ? t.Groups[1].Value.Trim() : null;
        if (info.Title is not null) info.Title = WebUtility.HtmlDecode(info.Title).Trim();

        foreach (var (link, _) in media
                     .OrderByDescending(x => x.Link.Height)
                     .ThenBy(x => x.Link.IsHls ? 1 : 0) // a file plays and seeks best; HLS next
                     .ThenBy(x => PathHasExtension(x.Link.Url, ".mp4") ? 0 : 1)
                     .ThenBy(x => x.Rank))
            if (!info.Media.Any(x => x.Url == link.Url)) info.Media.Add(link);
        foreach (var (url, _) in embeds.OrderBy(x => x.Rank))
            if (!info.Embeds.Contains(url) && url != page.AbsoluteUri) info.Embeds.Add(url);
    }

    private static IEnumerable<JsonElement> VideoObjects(JsonElement e, int depth)
    {
        if (depth > 8) yield break;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray())
                foreach (var v in VideoObjects(x, depth + 1)) yield return v;
            yield break;
        }
        if (e.ValueKind != JsonValueKind.Object) yield break;
        if (e.TryGetProperty("@type", out var type) && (type.ValueKind == JsonValueKind.String ? type.GetString() == "VideoObject"
                : type.ValueKind == JsonValueKind.Array && type.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "VideoObject")))
            yield return e;
        foreach (var p in e.EnumerateObject())
            if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                foreach (var v in VideoObjects(p.Value, depth + 1)) yield return v;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).FirstOrDefault(x => x is not null),
            _ => null,
        } : null;

    private static string? FirstUrl(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.String) return v.GetString();
        if (v.ValueKind == JsonValueKind.Object) return Str(v, "url") ?? Str(v, "contentUrl");
        if (v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String) return x.GetString();
                else if (x.ValueKind == JsonValueKind.Object && (Str(x, "url") ?? Str(x, "contentUrl")) is { } u) return u;
        return null;
    }

    private static string? OEmbedHref(string html, Uri page)
    {
        foreach (Match m in LinkTag().Matches(html))
        {
            var a = Attrs(m.Value);
            if (a.GetValueOrDefault("type")?.Equals("application/json+oembed", StringComparison.OrdinalIgnoreCase) == true)
                return Absolute(a.GetValueOrDefault("href"), page);
        }
        return null;
    }

    private static async Task AddOEmbedAsync(string url, PageInfo info, CancellationToken ct)
    {
        using var req = Get(url, "application/json");
        using var res = await Http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(await ReadTextAsync(res.Content, 256 * 1024, ct));
        var r = doc.RootElement;
        info.Title ??= Str(r, "title");
        info.Thumbnail ??= Str(r, "thumbnail_url");
        if (Str(r, "html") is { } html && IframeTag().Match(html) is { Success: true } f && Attrs(f.Value).GetValueOrDefault("src") is { } src
            && Absolute(src, new Uri(info.Url)) is { } abs && !info.Embeds.Contains(abs))
            info.Embeds.Add(abs);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static string? Absolute(string? url, Uri page)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = WebUtility.HtmlDecode(url.Trim()).Replace("\\/", "/");
        if (!Uri.TryCreate(page, url, out var abs) || (abs.Scheme != Uri.UriSchemeHttp && abs.Scheme != Uri.UriSchemeHttps)) return null;
        return abs.AbsoluteUri;
    }

    private static readonly string[] MediaExtensions = [".mp4", ".m4v", ".webm", ".mov", ".m3u8", ".ogv", ".mp3", ".m4a", ".ogg", ".opus", ".flac", ".wav"];
    private static bool LooksLikeMedia(string url) => MediaExtensions.Any(e => PathHasExtension(url, e));

    public static bool PathHasExtension(string url, string ext) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath.EndsWith(ext, StringComparison.OrdinalIgnoreCase) : url.Split('?')[0].EndsWith(ext, StringComparison.OrdinalIgnoreCase);

    private static int ParseHeight(string? s) => s is not null && Height().Match(s) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var h) && h is >= 100 and <= 4320 ? h : 0;

    /// <summary>Seconds from "PT1H2M3S", "PT00H40M09S", "123", "1:02:03".</summary>
    public static double ParseDuration(string s)
    {
        s = s.Trim();
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs)) return secs;
        var iso = Regex.Match(s, @"^P(?:(\d+)D)?T?(?:(\d+(?:\.\d+)?)H)?(?:(\d+(?:\.\d+)?)M)?(?:(\d+(?:\.\d+)?)S)?$", RegexOptions.IgnoreCase);
        if (iso.Success)
        {
            double G(int i) => iso.Groups[i].Success ? double.Parse(iso.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            return G(1) * 86400 + G(2) * 3600 + G(3) * 60 + G(4);
        }
        var parts = s.Split(':');
        if (parts.Length is 2 or 3 && parts.All(p => int.TryParse(p, out _)))
            return parts.Select(int.Parse).Aggregate(0.0, (acc, p) => acc * 60 + p);
        return 0;
    }
}
