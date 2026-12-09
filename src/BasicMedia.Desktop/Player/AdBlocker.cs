using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using BasicMedia.Core.Data;
using BasicMedia.Core.Web;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// The player's ad blocking: its settings, the combined list (built-in networks, the user's own domains, and any
/// filter lists the user subscribed to, cached under Data\cache\filters and refreshed weekly).
/// </summary>
public static class AdBlocker
{
    public const string EnabledKey = "player.adblock";
    public const string CustomKey = "player.adblock.custom";
    public const string ListsKey = "player.adblock.lists";
    public const string UpdatedKey = "player.adblock.updated";

    private static AdBlockList? _list;
    private static bool? _enabled;
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(15) })
    { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>The list or the on/off setting changed (an open player re-applies it).</summary>
    public static event Action? Changed;

    /// <summary>Read once and kept: the player asks on every request it filters.</summary>
    public static bool Enabled => _enabled ??= App.Lib.Settings.Get(EnabledKey) != "false";
    public static string ListsDir => Path.Combine(App.Paths.CacheDir, "filters");
    public static AdBlockList List => _list ??= Build();

    public static void Invalidate()
    {
        _list = null;
        _enabled = null;
        Changed?.Invoke();
    }

    private static AdBlockList Build()
    {
        IEnumerable<string> all = AdBlockList.BuiltIn.Concat(AdBlockList.Parse(App.Lib.Settings.Get(CustomKey)));
        foreach (var url in ListUrls())
        {
            var file = CachePath(url);
            try { if (File.Exists(file)) all = all.Concat(AdBlockList.Parse(File.ReadAllText(file))); }
            catch (IOException) { }
        }
        return new AdBlockList(all);
    }

    public static IReadOnlyList<string> ListUrls() =>
        (App.Lib.Settings.Get(ListsKey) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(u => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string CachePath(string url) =>
        Path.Combine(ListsDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..20].ToLowerInvariant() + ".txt");

    private static bool _updating;

    /// <summary>Downloads the subscribed lists: all of them when <paramref name="force"/>, else those older than a week. Returns a status line.</summary>
    public static async Task<string> UpdateListsAsync(bool force, CancellationToken ct = default)
    {
        var urls = ListUrls();
        if (_updating) return "Already updating the lists…";
        _updating = true;
        try
        {
            Directory.CreateDirectory(ListsDir);
            var keep = urls.Select(CachePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(ListsDir, "*.txt"))
                if (!keep.Contains(f)) try { File.Delete(f); } catch (IOException) { }
            var errors = new List<string>();
            var fetched = 0;
            foreach (var url in urls)
            {
                var file = CachePath(url);
                if (!force && File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(7)) continue;
                try
                {
                    using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode} {res.ReasonPhrase}");
                    if (res.Content.Headers.ContentLength > 40L * 1024 * 1024) throw new InvalidDataException("the list is larger than 40 MB");
                    var text = await res.Content.ReadAsStringAsync(ct);
                    if (!AdBlockList.Parse(text).Any()) throw new InvalidDataException("no domain rules found in it");
                    await File.WriteAllTextAsync(file + ".part", text, ct);
                    File.Move(file + ".part", file, overwrite: true);
                    fetched++;
                }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    errors.Add($"{(Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url)}: {e.Message}");
                }
            }
            if (fetched > 0) App.Lib.Settings.Set(UpdatedKey, Db.Now());
            Invalidate();
            var summary = $"{List.Count:N0} domains blocked ({AdBlockList.BuiltIn.Length} built in).";
            return errors.Count == 0 ? summary : $"{summary} Could not update: {string.Join("; ", errors)}";
        }
        finally { _updating = false; }
    }
}
