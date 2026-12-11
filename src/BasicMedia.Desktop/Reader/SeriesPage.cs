using System.Text.Json;
using System.Text.Json.Serialization;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Models;

namespace BasicMedia.Desktop.Reader;

/// <summary>
/// A series' page as a browser shows it: its links (the chapter links among them are the ones on the same site named
/// like a chapter, see <see cref="ChapterLinks"/>), its title, the pictures that could be its cover, and its state when
/// it says so in words ("Status: Ongoing", "Status Completed"). Used by the pull window and by the look for new
/// chapters (<see cref="ChapterChecker"/>). Nothing on the page is pressed or changed.
/// </summary>
internal static class SeriesPage
{
    /// <summary>Read in the page; returns JSON.stringify of a <see cref="Scan"/>.</summary>
    public const string Script = """
        (() => {
          const links = [];
          for (const a of document.querySelectorAll('a[href]')) {
            const t = (a.innerText || a.textContent || a.getAttribute('title') || a.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim();
            links.push({ href: a.href, text: t.slice(0, 300) });
          }
          const meta = n => { const m = document.querySelector('meta[property="' + n + '"], meta[name="' + n + '"]'); return m ? m.content : null; };
          const covers = [...document.images].filter(i => i.complete && i.naturalWidth >= 150 && i.naturalHeight / i.naturalWidth > 1.15 && i.naturalHeight / i.naturalWidth < 1.9)
            .sort((x, y) => y.naturalWidth * y.naturalHeight - x.naturalWidth * x.naturalHeight).slice(0, 6).map(i => i.currentSrc || i.src);
          // the state, where the page says it in words: the first "Status" followed by one
          const text = (document.body ? document.body.innerText : '').slice(0, 300000);
          const m = text.match(/\bstatus\b\s*[:：\-–—]?\s*(on-?going|on going|completed?|finished|ended|concluded|releasing|publishing|hiatus|on hold|cancell?ed|dropped)\b/i);
          return JSON.stringify({ url: location.href, title: document.title, ogTitle: meta('og:title'), ogImage: meta('og:image'), covers: covers,
                                  links: links, status: m ? m[1] : null });
        })()
        """;

    public sealed record Link([property: JsonPropertyName("href")] string Href, [property: JsonPropertyName("text")] string? Text);

    public sealed record Scan(
        [property: JsonPropertyName("url")] string Url,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("ogTitle")] string? OgTitle,
        [property: JsonPropertyName("ogImage")] string? OgImage,
        [property: JsonPropertyName("covers")] List<string>? Covers,
        [property: JsonPropertyName("links")] List<Link>? Links,
        [property: JsonPropertyName("status")] string? Status)
    {
        /// <summary>The chapter links, in the page's order.</summary>
        public List<WebChapter> Chapters() => ChapterLinks.Find(Url, (Links ?? []).Select(l => new PageLink(l.Href, l.Text ?? "")));

        /// <summary>The state the page gives (<see cref="ComicStates"/>), or null.</summary>
        public string? State => ComicStates.FromPage(Status);
    }

    public static Scan? Parse(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<Scan>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>A chapter on the page that a comic doesn't have: by its address, else by its number.</summary>
    public static bool IsNew(WebChapter c, (HashSet<string> Urls, HashSet<double> Numbers) known) =>
        !known.Urls.Contains(ChapterLinks.Key(new Uri(c.Url))) && (c.Number is not { } n || !known.Numbers.Contains(n));
}
