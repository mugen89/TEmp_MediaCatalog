using System.Text.RegularExpressions;

namespace BasicMedia.Core.Web;

/// <summary>
/// A set of blocked domains (each also blocks its subdomains). Built from a small built-in list of common ad,
/// tracking and pop-up networks plus whatever the user adds: plain domain lists, hosts files, or the domain rules of
/// Adblock-style filter lists (||ads.example.com^). Cosmetic, path and exception rules are ignored.
/// </summary>
public sealed partial class AdBlockList
{
    private readonly HashSet<string> _domains;

    public AdBlockList(IEnumerable<string> domains)
    {
        _domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in domains)
            if (Normalize(d) is { } n) _domains.Add(n);
    }

    public int Count => _domains.Count;
    public IReadOnlyCollection<string> Domains => _domains;

    /// <summary>The blocked entry that covers <paramref name="host"/> (itself or a parent domain), or null.</summary>
    public string? Match(string? host)
    {
        if (string.IsNullOrEmpty(host)) return null;
        var h = host.TrimEnd('.');
        while (true)
        {
            if (_domains.Contains(h)) return h;
            var dot = h.IndexOf('.');
            if (dot < 0) return null;
            h = h[(dot + 1)..];
            if (!h.Contains('.')) return null; // never a bare top-level domain
        }
    }

    public bool Blocks(string? host) => Match(host) is not null;

    [GeneratedRegex(@"^(?=.{4,253}$)([a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?\.)+[a-z][a-z0-9-]{1,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex DomainShape();

    public static string? Normalize(string? d)
    {
        if (string.IsNullOrWhiteSpace(d)) return null;
        d = d.Trim().TrimEnd('.').ToLowerInvariant();
        if (d.StartsWith("*.")) d = d[2..];
        return DomainShape().IsMatch(d) && d is not ("localhost.localdomain" or "local") ? d : null;
    }

    private static readonly HashSet<string> NetworkOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "third-party", "3p", "~first-party", "script", "image", "stylesheet", "css", "object", "xmlhttprequest", "xhr", "subdocument",
        "frame", "media", "font", "websocket", "ping", "other", "all", "important",
    };

    /// <summary>The domains in a list: one per line, hosts-file lines, or ||domain^ rules; comments and other rules are skipped.</summary>
    public static IEnumerable<string> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or '!' or '[' || line.StartsWith("@@")) continue;
            if (line.Contains("##") || line.Contains("#@#") || line.Contains("#?#") || line.Contains("#$#")) continue; // cosmetic
            string? domain = null;
            if (line.StartsWith("||"))
            {
                var rule = line[2..];
                var options = "";
                var dollar = rule.IndexOf('$');
                if (dollar >= 0) { options = rule[(dollar + 1)..]; rule = rule[..dollar]; }
                if (!rule.EndsWith('^') && !rule.EndsWith("^|")) continue; // a path or wildcard: not a whole-domain rule
                if (options.Length > 0 && !options.Split(',').All(o => NetworkOptions.Contains(o.Trim()))) continue; // site-specific or special
                domain = rule.TrimEnd('|').TrimEnd('^');
            }
            else
            {
                var hash = line.IndexOf('#');
                if (hash > 0) line = line[..hash].Trim();
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] is "0.0.0.0" or "127.0.0.1" or "::" or "::1" or "::0") domain = parts[1];
                else if (parts.Length == 1 && !parts[0].Contains('/')) domain = parts[0];
            }
            if (Normalize(domain) is { } d) yield return d;
        }
    }

    /// <summary>"www.a.example.co.uk" → "example.co.uk": a host's registrable domain, by a simple rule (no public-suffix list).</summary>
    public static string SiteOf(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith('[') || System.Net.IPAddress.TryParse(host, out _)) return host; // an address is its own site
        var labels = host.Split('.');
        if (labels.Length <= 2) return host;
        // a country code under a generic second level: co.uk, com.au, ne.jp, org.br…
        var take = labels[^1].Length == 2 && SecondLevels.Contains(labels[^2]) ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    private static readonly HashSet<string> SecondLevels = new(StringComparer.Ordinal)
        { "co", "com", "net", "org", "gov", "edu", "ac", "ne", "or", "go", "gob", "mil", "nom", "ltd", "plc", "sch", "info", "biz", "gen", "web", "nic" };

    /// <summary>
    /// Common ad, tracking and pop-up networks. Kept to widely used general networks; add more (or a whole filter
    /// list) in Settings › Playback.
    /// </summary>
    public static readonly string[] BuiltIn =
    [
        // ad serving and exchanges
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com", "googletagservices.com", "imasdk.googleapis.com",
        "adnxs.com", "adsrvr.org", "amazon-adsystem.com", "criteo.com", "criteo.net", "taboola.com", "outbrain.com", "zemanta.com",
        "rubiconproject.com", "pubmatic.com", "openx.net", "casalemedia.com", "indexww.com", "smartadserver.com", "adform.net", "teads.tv",
        "yieldmo.com", "sharethrough.com", "triplelift.com", "3lift.com", "media.net", "bidswitch.net", "contextweb.com", "lijit.com",
        "33across.com", "gumgum.com", "spotxchange.com", "spotx.tv", "springserve.com", "adcolony.com", "sonobi.com", "districtm.io",
        "emxdgt.com", "rhythmone.com", "adkernel.com", "yieldlab.net", "smaato.net", "unrulymedia.com", "undertone.com", "advertising.com",
        "adtechus.com", "zedo.com", "serving-sys.com", "adroll.com", "mgid.com", "revcontent.com", "zergnet.com", "infolinks.com",
        "bidvertiser.com", "a-ads.com", "coinzilla.com",
        // pop-ups, pop-unders and redirect networks
        "popads.net", "popcash.net", "propellerads.com", "onclickads.net", "adsterra.com", "hilltopads.net", "adcash.com", "clickadu.com",
        // measurement and tracking
        "google-analytics.com", "googletagmanager.com", "scorecardresearch.com", "quantserve.com", "quantcount.com", "moatads.com",
        "adsafeprotected.com", "doubleverify.com", "chartbeat.com", "chartbeat.net", "hotjar.com", "mouseflow.com", "crazyegg.com",
        "fullstory.com", "clarity.ms", "rlcdn.com", "krxd.net", "bluekai.com", "demdex.net", "everesttech.net", "nr-data.net",
        "connect.facebook.net", "ads-twitter.com", "analytics.twitter.com", "bat.bing.com", "mc.yandex.ru", "an.yandex.ru",
        "analytics.tiktok.com", "ct.pinterest.com", "tr.snapchat.com",
    ];
}
