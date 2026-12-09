using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using BasicMedia.Core.Models;

namespace BasicMedia.Core.Playback;

/// <summary>How a clip will be played.</summary>
public enum PlayKind
{
    /// <summary>A file on this PC, played by the built-in player.</summary>
    LocalFile,
    /// <summary>A direct media URL (mp4/webm…), played by the built-in player, optionally with HTTP headers.</summary>
    DirectStream,
    /// <summary>A provider's embeddable player (iframe URL) or a custom embed snippet.</summary>
    Embed,
    /// <summary>The site's own page, loaded inside the app (sites with custom players).</summary>
    Page,
    /// <summary>Hand off to the default browser / system player.</summary>
    External,
    Unavailable,
}

public sealed record PlaybackPlan(PlayKind Kind, string? Target, string Resolver)
{
    /// <summary>Embed: a custom HTML snippet (iframe/embed/video) used instead of <see cref="Target"/>.</summary>
    public string? Html { get; init; }
    /// <summary>DirectStream: headers the media host expects (Referer, User-Agent…).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
    /// <summary>Why a better tier was not used (shown in the player's status line).</summary>
    public string? Note { get; init; }
}

/// <summary>What to play: a file clip, a web link, or a bare URL.</summary>
public sealed class PlayRequest
{
    public string? FilePath { get; init; }
    public WebItem? Web { get; init; }
    public string? Url { get; init; }
    /// <summary>auto | direct | embed | page | external (per-link override).</summary>
    public string Mode { get; init; } = "auto";

    public string? LinkUrl => Web?.Url ?? Url;

    public static PlayRequest ForClip(Clip c, WebItem? w) => c.IsWeb
        ? new PlayRequest { Web = w, Url = c.LinkUrl, Mode = w?.PlayMode ?? "auto" }
        : new PlayRequest { FilePath = c.Path };
}

public interface IPlaybackResolver
{
    string Name { get; }
    /// <summary>Modes this resolver takes part in ("auto" always included when it is in the default chain).</summary>
    IReadOnlyCollection<string> Modes { get; }
    Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct);
}

/// <summary>A URL → embed-player rule. <c>Pattern</c> is a regex with a named group <c>id</c>; <c>Embed</c> uses <c>{id}</c>.</summary>
public sealed class EmbedRule
{
    public string Name { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Embed { get; set; } = "";
    public bool Enabled { get; set; } = true;

    public string? Match(string url)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(Pattern) || string.IsNullOrWhiteSpace(Embed)) return null;
        try
        {
            var m = Regex.Match(url, Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            if (!m.Success) return null;
            var id = m.Groups["id"].Success ? m.Groups["id"].Value : m.Value;
            return Embed.Replace("{id}", Uri.EscapeDataString(id)).Replace("{url}", Uri.EscapeDataString(url));
        }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException) { return null; }
    }

    public static readonly EmbedRule[] BuiltIn =
    [
        new() { Name = "YouTube", Pattern = @"(?:youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/|live/|v/)|youtu\.be/)(?<id>[\w-]{11})", Embed = "https://www.youtube-nocookie.com/embed/{id}?autoplay=1&rel=0" },
        new() { Name = "Vimeo", Pattern = @"vimeo\.com/(?:video/|channels/[\w-]+/|groups/[\w-]+/videos/)?(?<id>\d{5,})", Embed = "https://player.vimeo.com/video/{id}?autoplay=1" },
        new() { Name = "Dailymotion", Pattern = @"(?:dailymotion\.com/video/|dai\.ly/)(?<id>[a-z0-9]+)", Embed = "https://www.dailymotion.com/embed/video/{id}?autoplay=1" },
        new() { Name = "Streamable", Pattern = @"streamable\.com/(?:e/)?(?<id>\w+)", Embed = "https://streamable.com/e/{id}?autoplay=1" },
    ];
}

/// <summary>Finds bundled tools: <c>&lt;app&gt;\Tools</c> first, then PATH.</summary>
public sealed class ToolLocator(AppPaths paths)
{
    private readonly ConcurrentDictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string? Find(string exe) => _cache.GetOrAdd(exe, name =>
    {
        var file = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        var local = Path.Combine(paths.ToolsDir, file);
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), file); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    });

    public void Reset() => _cache.Clear();
    public string? YtDlp => Find("yt-dlp");
    public string? Ffmpeg => Find("ffmpeg");
    public string? Ffprobe => Find("ffprobe");
}

/// <summary>Runs the resolver chain for a request's mode; the first plan wins.</summary>
public sealed class PlaybackService
{
    /// <summary>Containers/codecs the built-in (Chromium) player decodes. Others go to the system player.</summary>
    public static readonly HashSet<string> BrowserPlayable = new(StringComparer.OrdinalIgnoreCase)
        { "mp4", "m4v", "webm", "mov", "ogv", "ogg", "mp3", "m4a", "aac", "wav", "flac", "opus", "mkv" };

    private readonly List<IPlaybackResolver> _chain;
    public IReadOnlyList<IPlaybackResolver> Chain => _chain;

    public PlaybackService(ToolLocator tools, Func<IReadOnlyList<EmbedRule>> userRules)
    {
        _chain =
        [
            new LocalFileResolver(),
            new DownloadedResolver(),
            new CustomEmbedResolver(),
            new EmbedRuleResolver(userRules),
            new DirectUrlResolver(),
            new YtDlpResolver(tools),
            new PageResolver(),
            new ExternalResolver(),
        ];
    }

    public async Task<PlaybackPlan> ResolveAsync(PlayRequest r, CancellationToken ct = default)
    {
        var mode = r.Mode is "direct" or "embed" or "page" or "external" ? r.Mode : "auto";
        string? skipped = null;
        foreach (var res in _chain.Where(x => x.Modes.Contains(mode)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var plan = await res.ResolveAsync(r, ct);
                if (plan is not null) return skipped is null || plan.Note is not null ? plan : plan with { Note = skipped };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { skipped = $"{res.Name}: {e.Message}"; }
        }
        // Forced mode found nothing: fall back to the page, then external.
        if (mode != "auto" && r.LinkUrl is { } url && IsHttp(url))
            return new PlaybackPlan(PlayKind.Page, url, "page") { Note = $"No {mode} player for this link — showing the page." };
        return new PlaybackPlan(PlayKind.Unavailable, r.FilePath ?? r.LinkUrl, "none")
        {
            Note = r.FilePath is not null ? "File not found. It may be on a drive that is not connected." : "Nothing to play.",
        };
    }

    internal static bool IsHttp(string? url) => url is not null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    internal static PlaybackPlan ForFile(string path, string resolver)
    {
        var ext = Path.GetExtension(path).TrimStart('.');
        return BrowserPlayable.Contains(ext)
            ? new PlaybackPlan(PlayKind.LocalFile, path, resolver)
            : new PlaybackPlan(PlayKind.External, path, resolver) { Note = $".{ext} files open in the system player." };
    }
}

internal sealed class LocalFileResolver : IPlaybackResolver
{
    public string Name => "local file";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "direct", "embed", "page", "external"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(r.FilePath is { } p && File.Exists(p) ? PlaybackService.ForFile(p, "local") : null);
}

internal sealed class DownloadedResolver : IPlaybackResolver
{
    public string Name => "downloaded copy";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "direct"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(r.Web?.DownloadPath is { } p && File.Exists(p) ? PlaybackService.ForFile(p, "downloaded") : null);
}

internal sealed class CustomEmbedResolver : IPlaybackResolver
{
    public string Name => "custom embed";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "embed"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(string.IsNullOrWhiteSpace(r.Web?.EmbedHtml) ? null
            : new PlaybackPlan(PlayKind.Embed, r.LinkUrl, "custom embed") { Html = r.Web!.EmbedHtml });
}

internal sealed class EmbedRuleResolver(Func<IReadOnlyList<EmbedRule>> userRules) : IPlaybackResolver
{
    public string Name => "embed rules";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "embed"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct)
    {
        if (r.LinkUrl is not { } url) return Task.FromResult<PlaybackPlan?>(null);
        foreach (var rule in userRules().Concat(EmbedRule.BuiltIn))
            if (rule.Match(url) is { } embed)
                return Task.FromResult<PlaybackPlan?>(new PlaybackPlan(PlayKind.Embed, embed, $"embed: {rule.Name}"));
        return Task.FromResult<PlaybackPlan?>(null);
    }
}

internal sealed class DirectUrlResolver : IPlaybackResolver
{
    private static readonly Regex MediaExt = new(@"\.(mp4|m4v|webm|mov|ogv|mp3|m4a|ogg|opus|wav|flac)(\?|#|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public string Name => "direct link";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "direct"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(r.LinkUrl is { } u && PlaybackService.IsHttp(u) && Uri.TryCreate(u, UriKind.Absolute, out var uri) && MediaExt.IsMatch(uri.AbsolutePath)
            ? new PlaybackPlan(PlayKind.DirectStream, u, "direct") : null);
}

/// <summary>Asks yt-dlp for a progressive (single-file) stream URL plus the headers it needs.</summary>
internal sealed class YtDlpResolver(ToolLocator tools) : IPlaybackResolver
{
    private static readonly ConcurrentDictionary<string, (DateTime At, PlaybackPlan Plan)> Cache = new();
    public string Name => "yt-dlp";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "direct"];

    public async Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct)
    {
        if (r.LinkUrl is not { } url || !PlaybackService.IsHttp(url) || tools.YtDlp is not { } exe) return null;
        if (Cache.TryGetValue(url, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(20)) return hit.Plan;

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in new[] { "-J", "--no-playlist", "--no-warnings", "-f", "b[protocol^=http][ext=mp4]/b[protocol^=http]/b", url }) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start yt-dlp");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var outTask = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var errTask = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var json = await outTask;
            if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException(FirstLine(await errTask) ?? $"exit code {p.ExitCode}");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var media = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            var protocol = root.TryGetProperty("protocol", out var pr) ? pr.GetString() ?? "" : "";
            if (media is null) return null;
            if (protocol.Contains("m3u8") || protocol.Contains("dash")) return null; // segmented streams: not playable by the built-in player yet
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("http_headers", out var h) && h.ValueKind == JsonValueKind.Object)
                foreach (var kv in h.EnumerateObject()) if (kv.Value.GetString() is { } v) headers[kv.Name] = v;
            if (!headers.ContainsKey("Referer")) headers["Referer"] = url;
            var plan = new PlaybackPlan(PlayKind.DirectStream, media, "yt-dlp") { Headers = headers };
            Cache[url] = (DateTime.UtcNow, plan);
            return plan;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException("timed out");
        }
    }

    private static string? FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}

internal sealed class PageResolver : IPlaybackResolver
{
    public string Name => "page";
    public IReadOnlyCollection<string> Modes { get; } = ["auto", "page"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(r.LinkUrl is { } u && PlaybackService.IsHttp(u) ? new PlaybackPlan(PlayKind.Page, u, "page") : null);
}

internal sealed class ExternalResolver : IPlaybackResolver
{
    public string Name => "external";
    public IReadOnlyCollection<string> Modes { get; } = ["external"];
    public Task<PlaybackPlan?> ResolveAsync(PlayRequest r, CancellationToken ct) =>
        Task.FromResult(r.LinkUrl is { } u ? new PlaybackPlan(PlayKind.External, u, "external") : null);
}
