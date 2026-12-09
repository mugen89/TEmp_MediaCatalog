using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace BasicMedia.Core.Updates;

/// <summary>A semantic version: <c>1.2.3</c> or <c>1.2.3-beta.2</c>. A leading "v" and build metadata ("+abc") are ignored.</summary>
public readonly record struct SemVer(int Major, int Minor, int Patch, string Pre = "") : IComparable<SemVer>
{
    public static bool TryParse(string? text, out SemVer version)
    {
        version = default;
        var s = (text ?? "").Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        var dash = s.IndexOf('-');
        var pre = dash >= 0 ? s[(dash + 1)..] : "";
        var core = (dash >= 0 ? s[..dash] : s).Split('.');
        if (core.Length is < 1 or > 4) return false;
        var n = new int[3];
        for (var i = 0; i < Math.Min(3, core.Length); i++)
            if (!int.TryParse(core[i], out n[i]) || n[i] < 0) return false;
        version = new SemVer(n[0], n[1], n[2], pre);
        return true;
    }

    public static SemVer Parse(string? text) => TryParse(text, out var v) ? v : default;

    public int CompareTo(SemVer o)
    {
        var c = Major.CompareTo(o.Major);
        if (c == 0) c = Minor.CompareTo(o.Minor);
        if (c == 0) c = Patch.CompareTo(o.Patch);
        if (c != 0) return c;
        if (Pre.Length == 0 && o.Pre.Length == 0) return 0;
        if (Pre.Length == 0) return 1;   // 1.2.0 > 1.2.0-beta
        if (o.Pre.Length == 0) return -1;
        var a = Pre.Split('.');
        var b = o.Pre.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var an = int.TryParse(a[i], out var ai);
            var bn = int.TryParse(b[i], out var bi);
            c = an && bn ? ai.CompareTo(bi) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return Math.Sign(c);
        }
        return a.Length.CompareTo(b.Length);
    }

    public static bool operator >(SemVer a, SemVer b) => a.CompareTo(b) > 0;
    public static bool operator <(SemVer a, SemVer b) => a.CompareTo(b) < 0;
    public static bool operator >=(SemVer a, SemVer b) => a.CompareTo(b) >= 0;
    public static bool operator <=(SemVer a, SemVer b) => a.CompareTo(b) <= 0;

    public override string ToString() => Pre.Length == 0 ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Pre}";
}

public sealed class ReleaseAsset
{
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public long Size { get; init; }
    /// <summary>Lower-case hex SHA-256 when GitHub published a digest for the asset.</summary>
    public string? Sha256 { get; init; }
    /// <summary>A sibling "&lt;name&gt;.sha256" asset, used when there is no digest.</summary>
    public string? ShaUrl { get; init; }
}

public sealed class ReleaseInfo
{
    public string Tag { get; init; } = "";
    public SemVer Version { get; init; }
    public string Name { get; init; } = "";
    public string Notes { get; init; } = "";
    public string? PublishedAt { get; init; }
    public string PageUrl { get; init; } = "";
    public bool Prerelease { get; init; }
    public ReleaseAsset Package { get; init; } = new();
}

public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Finds, downloads and unpacks app updates published as GitHub releases. A release is installable when it has an
/// asset ending in <see cref="PackageSuffix"/> (the portable app folder, zipped). <paramref name="source"/> is
/// "owner/repo", or the path of a local releases.json in GitHub's format (for testing an update without publishing).
/// </summary>
public sealed class UpdateService(string source, string userAgent)
{
    public const string PackageSuffix = "-win-x64.zip";

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public string Source { get; } = source.Trim();
    public bool IsLocalFeed => IsFeedFile(Source);

    /// <summary>A local releases.json (for testing updates) rather than a GitHub "owner/repo".</summary>
    public static bool IsFeedFile(string source) => source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(source);

    private HttpRequestMessage Request(string url, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(userAgent);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (url.StartsWith("https://api.github.com/", StringComparison.Ordinal)) req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return req;
    }

    /// <summary>The newest installable release (drafts never; pre-releases only when asked), or null.</summary>
    public async Task<ReleaseInfo?> GetLatestAsync(bool includePrerelease, CancellationToken ct = default)
    {
        string json;
        if (IsLocalFeed)
        {
            if (!File.Exists(Source)) throw new UpdateException($"The update feed file was not found: {Source}");
            json = await File.ReadAllTextAsync(Source, ct);
        }
        else
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(Source, @"^[\w.-]+/[\w.-]+$")) throw new UpdateException($"“{Source}” is not a GitHub repository (owner/name).");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var req = Request($"https://api.github.com/repos/{Source}/releases?per_page=30", "application/vnd.github+json");
            HttpResponseMessage res;
            try { res = await Http.SendAsync(req, cts.Token); }
            catch (HttpRequestException e) { throw new UpdateException("Could not reach GitHub. Check the internet connection.", e); }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub did not answer in time.", e); }
            using (res)
            {
                if (res.StatusCode == HttpStatusCode.NotFound) throw new UpdateException($"The repository {Source} was not found. It may be private, renamed or deleted.");
                if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new UpdateException("GitHub's limit for update checks was reached. Try again in an hour.");
                if (!res.IsSuccessStatusCode) throw new UpdateException($"GitHub answered {(int)res.StatusCode} {res.ReasonPhrase}.");
                json = await res.Content.ReadAsStringAsync(ct);
            }
        }
        return Pick(json, includePrerelease, IsLocalFeed ? Path.GetDirectoryName(Path.GetFullPath(Source)) : null);
    }

    internal static ReleaseInfo? Pick(string json, bool includePrerelease, string? localDir)
    {
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        ReleaseInfo? best = null;
        foreach (var r in items)
        {
            if (Bool(r, "draft")) continue;
            var pre = Bool(r, "prerelease");
            if (pre && !includePrerelease) continue;
            var tag = Str(r, "tag_name") ?? "";
            if (!SemVer.TryParse(tag, out var version)) continue;
            if (best is not null && version <= best.Version) continue;
            if (!r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            var list = assets.EnumerateArray().ToList();
            var pkg = list.FirstOrDefault(a => (Str(a, "name") ?? "").EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase));
            if (pkg.ValueKind != JsonValueKind.Object) continue;
            var name = Str(pkg, "name")!;
            var shaAsset = list.FirstOrDefault(a => string.Equals(Str(a, "name"), name + ".sha256", StringComparison.OrdinalIgnoreCase));
            var digest = Str(pkg, "digest");
            best = new ReleaseInfo
            {
                Tag = tag, Version = version, Prerelease = pre,
                Name = Str(r, "name") is { Length: > 0 } n ? n : tag,
                Notes = Str(r, "body") ?? "",
                PublishedAt = Str(r, "published_at"),
                PageUrl = Str(r, "html_url") ?? "",
                Package = new ReleaseAsset
                {
                    Name = name,
                    Url = Resolve(Str(pkg, "browser_download_url") ?? name, localDir),
                    Size = pkg.TryGetProperty("size", out var size) && size.TryGetInt64(out var sz) ? sz : 0,
                    Sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null,
                    ShaUrl = shaAsset.ValueKind == JsonValueKind.Object ? Resolve(Str(shaAsset, "browser_download_url") ?? "", localDir) : null,
                },
            };
        }
        return best;
    }

    private static string Resolve(string url, string? localDir) =>
        localDir is null || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(url) ? url : Path.Combine(localDir, url);

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Download the package into <paramref name="dir"/>, verifying its SHA-256 when one is published.</summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, string dir, IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        var asset = release.Package;
        var dest = Path.Combine(dir, Path.GetFileName(asset.Name));
        var part = dest + ".part";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            Stream input;
            HttpResponseMessage? res = null;
            long total = asset.Size;
            if (!asset.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                input = File.OpenRead(asset.Url);
                total = input.Length;
            }
            else
            {
                using var req = Request(asset.Url, "application/octet-stream");
                res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!res.IsSuccessStatusCode) throw new UpdateException($"The download failed: {(int)res.StatusCode} {res.ReasonPhrase}.");
                total = res.Content.Headers.ContentLength ?? total;
                input = await res.Content.ReadAsStreamAsync(ct);
            }
            using (res)
            await using (input)
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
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

            var expected = asset.Sha256 ?? await ReadShaAsync(asset.ShaUrl, ct);
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (expected is not null && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download is damaged (its checksum does not match). Try again.");
            File.Move(part, dest, overwrite: true);
            return dest;
        }
        catch (HttpRequestException e)
        {
            throw new UpdateException("The download was interrupted. Check the internet connection and try again.", e);
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
        }
    }

    private async Task<string?> ReadShaAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        string text;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) text = await File.ReadAllTextAsync(url, ct);
        else
        {
            using var req = Request(url, "application/octet-stream");
            using var res = await Http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            text = await res.Content.ReadAsStringAsync(ct);
        }
        var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is { Length: 64 } && token.All(Uri.IsHexDigit) ? token.ToLowerInvariant() : null;
    }

    /// <summary>Unpack the package into an empty <paramref name="stagingDir"/>; returns the folder holding <paramref name="exeName"/>.</summary>
    public static string Extract(string zipPath, string stagingDir, string exeName)
    {
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
        Directory.CreateDirectory(stagingDir);
        try { ZipFile.ExtractToDirectory(zipPath, stagingDir); }
        catch (InvalidDataException e) { throw new UpdateException("The downloaded package is not a valid zip file.", e); }
        var root = stagingDir;
        var entries = Directory.GetFileSystemEntries(root);
        if (entries.Length == 1 && Directory.Exists(entries[0])) root = entries[0]; // a single wrapper folder
        if (!File.Exists(Path.Combine(root, exeName))) throw new UpdateException($"The package does not contain {exeName}; it is not a build of this app.");
        return root;
    }
}
