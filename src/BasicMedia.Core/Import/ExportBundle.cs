using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BasicMedia.Core.Import;

public sealed class BundleManifest
{
    [JsonPropertyName("format")] public string Format { get; set; } = "";
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("exportedAt")] public string? ExportedAt { get; set; }
    [JsonPropertyName("options")] public BundleOptions? Options { get; set; }
    [JsonPropertyName("source")] public BundleSource? Source { get; set; }
    [JsonPropertyName("counts")] public Dictionary<string, long>? Counts { get; set; }

    public long Count(string key) => Counts is not null && Counts.TryGetValue(key, out var v) ? v : 0;
}

public sealed class BundleOptions
{
    [JsonPropertyName("includeAssets")] public bool IncludeAssets { get; set; } = true;
}

public sealed class BundleSource
{
    [JsonPropertyName("mediaBase")] public string MediaBase { get; set; } = "/drives";
    [JsonPropertyName("resourcesDir")] public string? ResourcesDir { get; set; }
    [JsonPropertyName("mainRoot")] public string? MainRoot { get; set; }
    [JsonPropertyName("driveMount")] public string? DriveMount { get; set; }
}

/// <summary>A BasicMedia (Docker) export: a .zip, or the same layout unzipped into a folder.</summary>
public sealed class ExportBundle : IDisposable
{
    public const string Format = "basicmedia-export";
    public const int MaxVersion = 1;

    private readonly ZipArchive? _zip;
    private readonly string? _dir;
    public string SourcePath { get; }
    public BundleManifest Manifest { get; }

    private ExportBundle(string source, ZipArchive? zip, string? dir)
    {
        SourcePath = source;
        _zip = zip;
        _dir = dir;
        using var s = OpenEntry("manifest.json") ?? throw new InvalidDataException("This is not a BasicMedia export: manifest.json is missing.");
        Manifest = JsonSerializer.Deserialize<BundleManifest>(s) ?? throw new InvalidDataException("manifest.json is empty.");
        if (Manifest.Format != Format) throw new InvalidDataException($"Unknown export format “{Manifest.Format}”.");
        if (Manifest.Version > MaxVersion) throw new InvalidDataException($"Export version {Manifest.Version} is newer than this app understands ({MaxVersion}). Update BasicMedia Desktop.");
    }

    public static ExportBundle Open(string path)
    {
        if (Directory.Exists(path)) return new ExportBundle(path, null, path);
        if (Path.GetFileName(path).Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            return new ExportBundle(path, null, Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) throw new FileNotFoundException("Export file not found.", path);
        var zip = ZipFile.OpenRead(path);
        try { return new ExportBundle(path, zip, null); }
        catch { zip.Dispose(); throw; }
    }

    public Stream? OpenEntry(string name)
    {
        if (_zip is not null) return _zip.GetEntry(name)?.Open();
        var f = Path.Combine(_dir!, name.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(f) ? File.OpenRead(f) : null;
    }

    public long? EntryLength(string name)
    {
        if (_zip is not null) return _zip.GetEntry(name)?.Length;
        var f = Path.Combine(_dir!, name.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(f) ? new FileInfo(f).Length : null;
    }

    public JsonDocument ReadData()
    {
        var name = "data.json";
        using var s = OpenEntry(name) ?? throw new InvalidDataException("data.json is missing from the export.");
        return JsonDocument.Parse(s, new JsonDocumentOptions { MaxDepth = 256 });
    }

    public void Dispose() => _zip?.Dispose();
}

/// <summary>One prefix rewrite: container path prefix → Windows path prefix.</summary>
public sealed class PathRule
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

/// <summary>
/// Turns the Docker app's container paths into Windows paths. Explicit rules win (longest prefix
/// first); otherwise the drive mount convention applies: <c>/drives/H/00 P/a.mp4</c> → <c>H:\00 P\a.mp4</c>.
/// </summary>
public sealed class PathMapper
{
    private readonly List<PathRule> _rules;
    private readonly Regex _drive;

    public PathMapper(string? mediaBase, IEnumerable<PathRule>? rules)
    {
        var mb = (string.IsNullOrWhiteSpace(mediaBase) ? "/drives" : mediaBase).Replace('\\', '/').TrimEnd('/');
        _drive = new Regex("^" + Regex.Escape(mb) + "/([A-Za-z])(?:/(.*))?$", RegexOptions.CultureInvariant);
        _rules = (rules ?? []).Where(r => !string.IsNullOrWhiteSpace(r.From) && !string.IsNullOrWhiteSpace(r.To))
            .OrderByDescending(r => r.From.Length).ToList();
    }

    public string? Map(string? containerPath)
    {
        if (string.IsNullOrWhiteSpace(containerPath)) return containerPath;
        var s = containerPath.Replace('\\', '/');
        foreach (var r in _rules)
        {
            var from = r.From.Replace('\\', '/').TrimEnd('/');
            if (s.Equals(from, StringComparison.OrdinalIgnoreCase)) return r.To.Replace('/', '\\');
            if (s.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                return r.To.Replace('/', '\\').TrimEnd('\\') + "\\" + s[(from.Length + 1)..].Replace('/', '\\');
        }
        var m = _drive.Match(s);
        if (m.Success) return $"{char.ToUpperInvariant(m.Groups[1].Value[0])}:\\{m.Groups[2].Value.Replace('/', '\\')}";
        return containerPath;
    }
}
