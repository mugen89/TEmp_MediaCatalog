using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BasicMedia.Desktop.Reader;

/// <summary>
/// A browser page that gets chapters: the pull window's own (lane 1, the one browsed with), one of the pages a run opens
/// beside it to get several chapters at once (lanes 2 to 4), or the page, kept out of sight, that looks at series pages
/// for new chapters (<see cref="ChapterChecker"/>). All are private, and share one session while open (an answered
/// notice, a sign-in).
/// <para>
/// Getting one chapter. Its page is opened; the pictures the page names but keeps for later (lazy loading) are asked for
/// at once; the page (or the box it reads in) is scrolled through so pictures that load as they come into view load,
/// noting each picture shown on the way (readers that keep only the pictures near the view). The reading column is
/// then found by shape, and with it the pictures the page names in its HTML or its scripts that aren't shown (readers
/// that show one page at a time, pictures that never loaded): those are loaded straight from their addresses, in the
/// page, as the page itself would. Each picture is taken as the browser has it: the bytes it received, else the
/// browser's own copy (DevTools' resource content), a <c>blob:</c> or <c>data:</c> picture as the page holds it.
/// Nothing is worked around: a page that answers with a check is left to the user, and pictures drawn on a canvas are
/// not taken. What happened is told on the status line and written to <c>Data\logs\pull.log</c> (counts, no addresses).
/// </para>
/// </summary>
internal sealed class PullLane : IDisposable
{
    private const int MaxDomainFilters = 4000;

    private readonly CoreWebView2Environment _env;
    private readonly List<string> _adFilters = [];
    private IReadOnlySet<string> _others = new HashSet<string>();
    private string? _runSite;
    private bool _disposed;

    private PullLane(int number, WebView2 web, CoreWebView2Environment env)
    {
        Number = number;
        Web = web;
        _env = env;
    }

    /// <summary>1 for the window's own page, 2 to 4 for the ones beside it (0: the one out of sight).</summary>
    public int Number { get; }

    public WebView2 Web { get; }

    /// <summary>The pictures the page received (while browsing: the page shown's, for its cover).</summary>
    public ImageCache Images { get; } = new(160L << 20);

    /// <summary>
    /// A run is on: where the page goes is watched. It stays on the site of the page it was sent to (where that page's
    /// own address leads included), and on that page once it's open, until <see cref="Release"/>.
    /// </summary>
    public bool InRun { get; set; }

    /// <summary>The lane's line on its tab, in a run of several (the window's).</summary>
    public TextBlock? Caption { get; set; }

    /// <summary>Waiting for the user: something covers the chapter's page (a notice, a question) until they answer it.</summary>
    public bool Waiting { get; private set; }

    public event Action? WaitingChanged;

    private void SetWaiting(bool on)
    {
        if (Waiting == on) return;
        Waiting = on;
        WaitingChanged?.Invoke();
    }

    /// <summary>Sets up a page whose browser has started (EnsureCoreWebView2Async): private, muted, no downloads or pop-ups, ads as set.</summary>
    public static async Task<PullLane> AttachAsync(int number, WebView2 web, CoreWebView2Environment env, bool main)
    {
        var lane = new PullLane(number, web, env);
        var core = web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = main;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.IsMuted = true;
        core.WebResourceRequested += lane.OnResourceRequested;
        lane.ApplyAdFilters();
        AdBlocker.Changed += lane.OnBlockListChanged;
        // the window's own page: the window decides (a link opened in a new tab, on the same site, opens there); others never open one
        if (!main) core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += lane.OnNavStarting;
        core.NavigationCompleted += lane.OnNavCompleted;
        core.DOMContentLoaded += lane.OnDomLoaded;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebResourceResponseReceived += lane.OnResponse;
        // pictures come from the site every time (and so can be read as they arrive)
        await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}");
        // the browser's own copy of what a page loaded can be read (Page.getResourceContent) once this is on
        await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
        return lane;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AdBlocker.Changed -= OnBlockListChanged;
        Images.Clear();
        _pendingBodies.Clear();
    }

    /// <summary>Runs a script that returns JSON.stringify(...) and gives that string back (null when it can't run).</summary>
    public async Task<string?> Script(string js)
    {
        if (_disposed || Web.CoreWebView2 is null) return null;
        var raw = await Web.CoreWebView2.ExecuteScriptAsync(js);
        // the result is that string, JSON-encoded once more
        try { return JsonSerializer.Deserialize<string>(raw); }
        catch (JsonException) { return null; }
    }

    /// <summary>Opens a page in a run (a chapter's, or a series page to look at) and waits for it; it's then held there until <see cref="Release"/>.</summary>
    public async Task<Nav> OpenAsync(string url, CancellationToken ct)
    {
        _runSite = SiteOf(url);
        try { return await NavigateAsync(url, ct); }
        finally { _holdPage = true; }
    }

    /// <summary>Done with the page opened: it may move on again (within its site, while the run is on).</summary>
    public void Release() => _holdPage = false;

    private static string? SiteOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? AdBlockList.SiteOf(u.Host) : null;

    private void OnNavStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; return; }
        if (InRun)
        {
            var ours = e.IsRedirected && _navIds.Contains(e.NavigationId);
            var u = Uri.TryCreate(e.Uri, UriKind.Absolute, out var x) ? x : null;
            // where the page's own address leads (a site that moved, say) is fine; once the page is open, it stays (no
            // moving on to ads, or to the next chapter by itself); before that, the page stays on its site
            if (ours) { if (u is not null) _runSite = AdBlockList.SiteOf(u.Host); }
            else if (_holdPage || (_runSite is not null && u is not null && AdBlockList.SiteOf(u.Host) != _runSite)) e.Cancel = true;
            if (!e.Cancel) _navIds.Add(e.NavigationId);
        }
        // while browsing, only the page shown's pictures are kept (its cover)
        else Images.Clear();
    }

    // ---- blocking (as in the player) -----------------------------------------------------------------------

    /// <summary>The pull window's "Block ads" switch (at first as ad blocking is in Settings).</summary>
    public static bool BlockAds => Prefs.Flag("pull.adblock", AdBlocker.Enabled);

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        // pictures are what's saved: never blocked (a list naming a picture host would leave chapters empty)
        if (!BlockAds || e.ResourceContext is CoreWebView2WebResourceContext.Image || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
        if (AdBlocker.List.Match(u.Host) is null) return;
        // a list may name a whole site: never the site being read itself
        if (Uri.TryCreate(Web.CoreWebView2.Source, UriKind.Absolute, out var page) && AdBlockList.SiteOf(page.Host) == AdBlockList.SiteOf(u.Host)) return;
        e.Response = e.ResourceContext == CoreWebView2WebResourceContext.Script
            ? _env.CreateWebResourceResponse(null, 200, "OK", "Content-Type: application/javascript")
            : _env.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    /// <summary>Asks to see the requests to the hosts the block list names (all of them past 4000), when ads are blocked.</summary>
    public void ApplyAdFilters()
    {
        if (_disposed || Web.CoreWebView2 is not { } core) return;
        foreach (var f in _adFilters)
            core.RemoveWebResourceRequestedFilter(f, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        _adFilters.Clear();
        if (!BlockAds) return;
        var list = AdBlocker.List;
        if (list.Count > MaxDomainFilters) _adFilters.Add("*");
        else
            foreach (var d in list.Domains)
            {
                _adFilters.Add($"*://{d}/*");
                _adFilters.Add($"*://*.{d}/*");
            }
        foreach (var f in _adFilters)
            core.AddWebResourceRequestedFilter(f, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
    }

    private void OnBlockListChanged() => Web.Dispatcher.BeginInvoke(ApplyAdFilters);

    /// <summary>Received pictures by address, the oldest let go past a size limit.</summary>
    public sealed class ImageCache(long max)
    {
        private readonly Dictionary<string, byte[]> _map = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _redirects = new(StringComparer.Ordinal);
        private readonly Queue<string> _order = new();
        private long _bytes;

        public void Put(string url, byte[] data)
        {
            if (_map.TryGetValue(url, out var old)) _bytes -= old.Length;
            else _order.Enqueue(url);
            _map[url] = data;
            _bytes += data.Length;
            while (_bytes > max && _order.TryDequeue(out var first))
                if (_map.Remove(first, out var d)) _bytes -= d.Length;
        }

        public void Redirect(string from, string to) => _redirects[from] = to;

        public byte[]? Get(string url)
        {
            url = Strip(url);
            for (var hop = 0; hop < 6; hop++)
            {
                if (_map.TryGetValue(url, out var d)) return d;
                if (!_redirects.TryGetValue(url, out var next)) return null;
                url = next;
            }
            return null;
        }

        public void Clear()
        {
            _map.Clear();
            _redirects.Clear();
            _order.Clear();
            _bytes = 0;
        }
    }

    // ---- getting a chapter ---------------------------------------------------------------------------------------

    /// <summary>How a chapter went: saved or not, a note for its row, what to log, and (when the run must stop) why, for the status line.</summary>
    public sealed record Outcome(bool Saved, string Note, string Log, string? Halt = null);

    /// <summary>For dev checks: take every picture from the browser's own copy, as if none had been seen arriving.</summary>
    internal static bool DevBrowserCopyOnly { get; set; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Gets one chapter into <paramref name="folder"/> as a .cbz (with no folder: into the library, encrypted) and adds
    /// it to the comic. <paramref name="others"/>: the keys of the series' other chapter addresses (a reader that runs
    /// on into the next chapter stops there).
    /// </summary>
    public async Task<Outcome> CaptureAsync(PullItem item, long comicId, string series, string? folder, IReadOnlySet<string> others,
        Action<string> say, CancellationToken ct)
    {
        _others = others;
        var log = new StringBuilder();
        string? last = null;
        var waited = false;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (log.Length > 0) log.Append(" | again: ");
            Images.Clear();
            say(attempt == 0 ? "opening the page…" : "opening the page again…");
            var nav = await OpenAsync(item.Url, ct);
            log.Append(nav.Note);
            if (!nav.Ok)
            {
                if (nav.Status == 429)
                    return new Outcome(false, "the site asked to slow down (429)", log.ToString(),
                        "The site asks to slow down (it answered 429). Wait a few minutes, then press Get chapters again, with fewer at once if several were: " +
                        "the chapters not saved yet are still ticked.");
                if (nav.Status is 401 or 403 or 503)
                    return new Outcome(false, $"the site answered {nav.Status}", log.ToString(),
                        $"The site answered {nav.Status} for this chapter: it may want a check passed or a sign-in, or it limits how fast pages open. " +
                        "If the page on the left asks for something, do it there, then press Get chapters again.");
                if (nav.Status is 404 or 410) return new Outcome(false, $"the chapter's page isn't there ({nav.Status})", log.ToString());
                last = $"the page didn't open ({nav.Note})";
                continue;
            }
            await Task.Delay(800, ct);

            var woke = await Call<int>("wake()");
            log.Append(" · ").Append(await ScrollAsync(say, ct));
            woke += await Call<int>("wake()");
            if (woke > 0) log.Append($" · set {woke} addresses from the page");
            var found = await ColumnAsync(say, ct);
            log.Append(" · ").Append(found.Note);
            var hints = found.Column.Count == 0 ? await Call<Hints>("hints()") : null;
            var named = await NamedAsync();
            var plan = PlanFor(found, named, hints is { Canvases: > 0 });
            log.Append($" · named {named.Select(n => n.Src).Distinct().Count()} · plan: {plan.Note}");

            var load = plan.Wants.Where(w => !w.Shown && Http(w.Src)).Select(w => w.Src).Distinct().ToList();
            var got = load.Count > 0 ? await LoadAsync(load, say, ct) : [];
            if (load.Count > 0) log.Append($" · loaded {got.Values.Count(l => l.Ok)} of {load.Count} from their addresses");
            var pick = Choose(plan, got);
            log.Append(" · ").Append(pick.Note);

            if (pick.Pages.Count == 0)
            {
                if (hints is not null) log.Append($" · canvases {hints.Canvases}, backgrounds {hints.Backgrounds}, frames {hints.Frames}, covered {hints.Covered}, locked {hints.Locked}");
                if (hints is { Covered: true, Canvases: 0 } && !waited)
                {
                    // a notice over the page (an age check, a cookie notice): the user answers it, the chapter is tried again
                    waited = true;
                    say("something covers the page (a notice or a question?): answer it in the page on the left to go on, or press Stop…");
                    _holdPage = false; // answering it may load the page again
                    var gone = false;
                    SetWaiting(true);
                    try
                    {
                        for (var i = 0; i < 240 && !gone; i++)
                        {
                            await Task.Delay(500, ct);
                            gone = await Call<Hints>("hints()") is { Covered: false };
                        }
                    }
                    finally { SetWaiting(false); }
                    log.Append(gone ? " · the cover went" : " · the cover stayed");
                    if (!gone)
                        return new Outcome(false, "something covers the page", log.ToString(),
                            "Something covers the chapter's page (a notice, an age check or a sign-in?). Answer it in the page on the left, then press Get chapters again.");
                    attempt--;
                    continue;
                }
                last = hints switch
                {
                    { Canvases: > 0 } => "the page draws its pictures on a canvas, which can't be saved",
                    { Covered: true } => "something covers the page",
                    { Backgrounds: > 0 } => "the page shows its pictures as backgrounds, which can't be saved yet",
                    { Frames: > 0 } => "no pictures found (they may be inside a frame, which can't be read yet)",
                    _ => "no pictures found on the page",
                };
                continue;
            }

            say($"reading {pick.Pages.Count} pictures…");
            var bytes = await BytesAsync(pick.Pages, ct);
            log.Append(" · ").Append(bytes.Note);
            var missing = pick.Missing + bytes.Missing;
            var total = bytes.Pages.Count + missing;
            if (missing > 0)
            {
                last = $"{missing} of {total} pictures couldn't be had";
                // twice short of a few: saved without them, and said so
                if (attempt == 0 || missing > Math.Max(1, total / 10) || bytes.Pages.Count == 0) continue;
            }
            say($"saving {bytes.Pages.Count} pictures…");
            var number = item.Chapter.Number;
            var info = new ComicInfo(series, ChapterNames.Format(number), item.Chapter.Title, Web: item.Url);
            if (folder is null)
            {
                // kept in the library, encrypted, under a name that says nothing when names are hidden
                var rel = await Task.Run(() => App.Lib.ChapterFiles.SavePulled(comicId, series, number, item.Chapter.Title, bytes.Pages, info), ct);
                App.Lib.ChapterFiles.AddPulled(comicId, new ChapterFound(rel, number, item.Chapter.Title, series, bytes.Pages.Count), item.Url);
                return new Outcome(true, missing > 0 ? $"{bytes.Pages.Count} pictures, {missing} missing" : $"{bytes.Pages.Count} pictures", log.ToString());
            }
            var path = Path.Combine(folder, CbzWriter.FileName(series, number, item.Chapter.Title));
            var existed = File.Exists(path);
            await Task.Run(() => CbzWriter.Write(path, bytes.Pages, info), ct);
            if (ComicScan.One(path, series) is not { } chapter) return new Outcome(false, "the saved file couldn't be read back", log.ToString());
            if (App.Lib.Chapters.Add(comicId, [chapter], item.Url).Count == 0 && existed) App.Lib.Chapters.Rewritten(comicId, chapter.Path, chapter.Pages);
            return new Outcome(true, missing > 0 ? $"{bytes.Pages.Count} pictures, {missing} missing" : $"{bytes.Pages.Count} pictures", log.ToString());
        }
        return new Outcome(false, last ?? "no pictures found on the page", log.ToString());
    }

    private static bool Http(string s) => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Folder(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
        ? $"{u.Scheme}://{u.Authority}{u.AbsolutePath[..(u.AbsolutePath.LastIndexOf('/') + 1)]}" : "";

    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";

    // ---- opening -------------------------------------------------------------------------------------------------

    public sealed record Nav(bool Ok, int Status, string Note);

    /// <summary>What happened to the navigations of the page being opened (its own, its redirects, the ones it starts itself).</summary>
    private sealed class NavWatch
    {
        public int OkStatus = -1;
        public DateTime? DomAt;
        public (int Status, CoreWebView2WebErrorStatus Error, DateTime At)? Fail;
    }

    private NavWatch? _watch;
    private readonly HashSet<ulong> _navIds = [];
    private bool _holdPage; // the chapter's page is open: it stays (no moving on to ads, or to the next chapter by itself)

    /// <summary>
    /// Opens a page and waits for it: done when it has loaded, or 8 seconds after its HTML is in when something on it
    /// never finishes loading. A page that answers with an error and then loads itself again (a browser check that
    /// passes on its own) gets 20 seconds to do so.
    /// </summary>
    private async Task<Nav> NavigateAsync(string url, CancellationToken ct)
    {
        var w = _watch = new NavWatch();
        _navIds.Clear();
        _holdPage = false;
        try
        {
            Web.CoreWebView2.Navigate(url);
            var start = DateTime.UtcNow;
            while (true)
            {
                await Task.Delay(250, ct);
                var now = DateTime.UtcNow;
                if (w.OkStatus >= 0) return new Nav(true, w.OkStatus, $"opened ({w.OkStatus})");
                var fail = w.Fail;
                var dom = w.DomAt;
                // loaded as far as the page goes (an HTTP answer that's fine, the navigation stopped by the page itself)
                if (fail is { Status: >= 200 and < 400 } f0 && dom is not null) return new Nav(true, f0.Status, $"opened ({f0.Status}, stopped)");
                if (dom is { } d && (fail is null || fail.Value.At < d) && now - d > TimeSpan.FromSeconds(8))
                    return new Nav(true, 0, "opened (still loading after 8 s)");
                if (fail is { } f && (dom is null || dom < f.At) && now - f.At > TimeSpan.FromSeconds(f.Status is 401 or 403 or 503 ? 20 : 3))
                    return new Nav(false, f.Status, f.Status > 0 ? $"answered {f.Status}" : $"failed ({f.Error})");
                if (now - start > TimeSpan.FromSeconds(45))
                    return dom is not null ? new Nav(true, 0, "opened (still loading after 45 s)") : new Nav(false, 0, "no answer in 45 s");
            }
        }
        finally { _watch = null; }
    }

    private void OnNavCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_watch is not { } w || !_navIds.Contains(e.NavigationId)) return;
        var code = e.HttpStatusCode;
        if (e.IsSuccess && code < 400) w.OkStatus = code == 0 ? 200 : code;
        else w.Fail = (code, e.WebErrorStatus, DateTime.UtcNow);
    }

    private void OnDomLoaded(object? sender, CoreWebView2DOMContentLoadedEventArgs e)
    {
        if (_watch is { } w && _navIds.Contains(e.NavigationId)) w.DomAt = DateTime.UtcNow;
    }

    // ---- the page's helper -----------------------------------------------------------------------------------

    /// <summary>
    /// Put into the page once per page (window.__bmPull). The scrolling box is the one holding the most picture height
    /// (the page itself when none does). A picture is loaded when it has at least 200 × 100 pixels and isn't a
    /// placeholder (an SVG); its real address, when it waits in the HTML, is in one of the usual data- attributes.
    /// </summary>
    private const string Helper = """
        if (!window.__bmPull) window.__bmPull = (() => {
          const attrs = ['data-src', 'data-lazy-src', 'data-original', 'data-url', 'data-echo', 'data-full', 'data-lazy', 'data-cfsrc',
                         'data-pagespeed-lazy-src', 'data-hi-res', 'data-large', 'data-img', 'data-image'];
          const ph = s => !s || /^data:image\/svg/i.test(s) || /\.svg(?:[?#]|$)/i.test(s);
          const abs = v => { try { const u = new URL(v, location.href); return u.protocol === 'http:' || u.protocol === 'https:' ? u.href : null; } catch (e) { return null; } };
          const realOf = i => {
            for (const a of attrs) {
              const v = (i.getAttribute(a) || '').trim();
              if (!v || v.startsWith('data:') || v.startsWith('#') || v.startsWith('{')) continue;
              const u = abs(v);
              if (u && !ph(u)) return u;
            }
            return null;
          };
          const srcOf = i => i.currentSrc || i.src || '';
          const isLoaded = i => i.complete && i.naturalWidth >= 200 && i.naturalHeight >= 100 && !ph(srcOf(i));
          const strip = s => { const k = s.indexOf('#'); return k < 0 ? s : s.slice(0, k); };
          const doc = () => document.scrollingElement || document.documentElement;
          const scrolls = e => { const oy = getComputedStyle(e).overflowY; return (oy === 'auto' || oy === 'scroll' || oy === 'overlay') && e.scrollHeight - e.clientHeight > 40; };
          const holder = el => { for (let e = el.parentElement; e && e !== document.body && e !== document.documentElement; e = e.parentElement) if (scrolls(e)) return e; return null; };
          const pageScrolls = () => doc().scrollHeight - innerHeight > 40;
          let box;
          const pick = () => {
            const votes = new Map();
            for (const i of document.images) {
              const r = i.getBoundingClientRect();
              if (r.width < 120 || r.height < 30) continue;
              const h = holder(i);
              votes.set(h, (votes.get(h) || 0) + r.height);
            }
            let best = null, most = 0;
            for (const [h, v] of votes) if (v > most) { most = v; best = h; }
            if (best || pageScrolls()) return best;
            let area = 0;
            for (const e of document.querySelectorAll('div,main,section,article,ul')) {
              if (!scrolls(e)) continue;
              const r = e.getBoundingClientRect();
              if (r.width * r.height > area) { area = r.width * r.height; best = e; }
            }
            return best;
          };
          const inBox = () => box && box.isConnected;
          const metrics = () => inBox()
            ? { top: box.scrollTop, view: box.clientHeight, h: box.scrollHeight }
            : { top: scrollY, view: innerHeight, h: Math.max(doc().scrollHeight, document.body ? document.body.scrollHeight : 0) };
          const docY = r => inBox() ? r.top - box.getBoundingClientRect().top + box.scrollTop : r.top + scrollY;
          const info = (i, r) => { const s = srcOf(i); return { src: s, real: realOf(i), nw: i.naturalWidth, nh: i.naturalHeight, w: r.width, h: r.height, x: r.left, y: docY(r), done: i.complete, ph: ph(s), live: true }; };
          // pictures shown so far, by address: readers that keep only the pictures near the view drop the others
          const seen = new Map(), owner = new WeakMap();
          const record = () => {
            for (const i of document.images) {
              if (!isLoaded(i)) continue;
              const r = i.getBoundingClientRect();
              if (r.width < 120 || r.height < 30) continue;
              const p = info(i, r), key = strip(p.src), old = owner.get(i);
              // the same picture swapped for a sharper one where it stands: only the new one
              if (old && old !== key) { const o = seen.get(old); if (o && Math.abs(o.y - p.y) < 2) seen.delete(old); }
              owner.set(i, key);
              seen.set(key, p);
            }
          };
          const counts = () => {
            let n = 0, loaded = 0, loading = 0;
            for (const i of document.images) {
              const r = i.getBoundingClientRect();
              if (r.width < 120 || r.height < 30 || r.right <= 0 || r.left >= innerWidth) continue;
              n++;
              if (!i.complete) loading++; else if (isLoaded(i)) loaded++;
            }
            return { big: n, loaded: loaded, loading: loading };
          };
          const shown = i => { const st = getComputedStyle(i); return st.visibility !== 'hidden' && st.display !== 'none'; };
          const inColumn = (r, width, mid, left) => r.width >= width * 0.45 && r.width <= width * 2.3
            && (Math.abs(r.left + r.width / 2 - mid) <= width * 0.15 || Math.abs(r.left - left) <= Math.max(8, width * 0.04));
          const gaps = (width, mid, left) => [...document.images].filter(i => {
            if (isLoaded(i)) return false;
            const r = i.getBoundingClientRect();
            return r.height >= 1 && inColumn(r, width, mid, left);
          });
          const covered = () => {
            const el = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
            for (let e = el; e && e !== document.body && e !== document.documentElement; e = e.parentElement) {
              if (getComputedStyle(e).position !== 'fixed') continue;
              const r = e.getBoundingClientRect();
              if (r.width * r.height < innerWidth * innerHeight * 0.4) continue;
              return ![...e.querySelectorAll('img,canvas')].some(i => { const q = i.getBoundingClientRect(); return q.width >= 300 && q.height >= 300; });
            }
            return false;
          };
          const loads = new Map();
          return {
            step() {
              if (box === undefined || (box && !box.isConnected)) box = pick();
              const a = metrics();
              const to = a.top + Math.max(200, Math.round(a.view * 0.85));
              if (inBox()) box.scrollTo({ top: to, behavior: 'instant' }); else window.scrollTo({ top: to, behavior: 'instant' });
              const b = metrics();
              record();
              return Object.assign({ top: b.top, view: b.view, h: b.h, end: b.top + b.view >= b.h - 8, moved: Math.abs(b.top - a.top) > 1,
                                     inner: !!inBox(), url: location.href, seen: seen.size }, counts());
            },
            state() { return counts(); },
            repick() { box = pick(); return !!box; },
            wake() {
              // pictures whose real address waits in the HTML (lazy loading): given it, so they load now
              let n = 0;
              for (const i of document.images) {
                if (isLoaded(i) || i.getClientRects().length === 0) continue;
                const real = realOf(i);
                const set = (i.getAttribute('data-srcset') || i.getAttribute('data-lazy-srcset') || '').trim();
                if (set && i.getAttribute('srcset') !== set) { i.setAttribute('srcset', set); n++; }
                else if (real && i.hasAttribute('srcset') && !set) i.removeAttribute('srcset');
                if (real && i.src !== real) { i.src = real; n++; }
                if (i.loading === 'lazy') { i.loading = 'eager'; n++; }
              }
              for (const s of document.querySelectorAll('picture source[data-srcset]')) {
                const set = s.getAttribute('data-srcset');
                if (set && s.getAttribute('srcset') !== set) { s.setAttribute('srcset', set); n++; }
              }
              return n;
            },
            pics() {
              record();
              const out = [], have = new Set();
              for (const i of document.images) {
                const r = i.getBoundingClientRect();
                if (r.width < 1 || r.height < 1 || !shown(i)) continue;
                const p = info(i, r);
                out.push(p);
                have.add(strip(p.src));
              }
              for (const [k, p] of seen) if (!have.has(k)) out.push(Object.assign({}, p, { live: false }));
              return out;
            },
            show(width, mid, left, skip) {
              const g = gaps(width, mid, left);
              if (skip < g.length) g[skip].scrollIntoView({ block: 'center', behavior: 'instant' });
              return g.length;
            },
            count(width, mid, left) { return gaps(width, mid, left).length; },
            named() {
              // the pictures the page names, in its order: its pictures (block 0), the HTML kept for browsers without
              // scripts, and addresses of pictures in its scripts (one block each); never the page's own picture (og:image)
              const skip = new Set();
              for (const m of document.querySelectorAll('meta[property="og:image"],meta[name="og:image"],meta[name="twitter:image"],meta[property="twitter:image"],link[rel="image_src"]')) {
                const u = abs(m.getAttribute('content') || m.getAttribute('href') || '');
                if (u) skip.add(u);
              }
              const out = [];
              let block = 0;
              const add = u => { if (u && !ph(u) && !skip.has(u)) out.push({ src: strip(u), block: block }); };
              for (const i of document.images) {
                const s = srcOf(i);
                add(isLoaded(i) && /^https?:/i.test(s) ? s : realOf(i) || (/^https?:/i.test(s) ? s : null));
              }
              for (const n of document.querySelectorAll('noscript')) {
                const t = n.textContent || '';
                if (!/<img/i.test(t)) continue;
                block++;
                for (const i of new DOMParser().parseFromString(t, 'text/html').querySelectorAll('img')) add(realOf(i) || abs(i.getAttribute('src') || ''));
              }
              const re = /https?:\\?\/\\?\/[^"'\s<>]+?\.(?:jpe?g|png|webp|gif|avif)(?:\?[^"'\s<>]*)?(?![\w.])/gi;
              for (const s of document.querySelectorAll('script:not([src])')) {
                if (/ld\+json/i.test(s.type || '')) continue;
                const t = s.textContent || '';
                if (t.length > 4000000 || !/https?:/i.test(t)) continue;
                block++;
                for (const m of t.matchAll(re)) add(abs(m[0].replace(/\\\//g, '/')));
              }
              return out;
            },
            load(urls) {
              // loaded as the page's own pictures are (its address as the referrer), so what arrives can be kept
              for (const u of urls) {
                if (loads.has(u)) continue;
                const im = new Image(), rec = { src: u, done: false, ok: false, nw: 0, nh: 0, el: im };
                im.onload = () => { rec.done = true; rec.ok = true; rec.nw = im.naturalWidth; rec.nh = im.naturalHeight; };
                im.onerror = () => { rec.done = true; };
                im.src = u;
                loads.set(u, rec);
              }
              return loads.size;
            },
            loaded() { return [...loads.values()].map(r => ({ src: r.src, done: r.done, ok: r.ok, nw: r.nw, nh: r.nh })); },
            hints() {
              let canvases = 0, backgrounds = 0;
              for (const c of document.querySelectorAll('canvas')) { const r = c.getBoundingClientRect(); if (r.width >= 300 && r.height >= 300) canvases++; }
              for (const e of document.querySelectorAll('div,a,span,figure,section,li')) {
                const r = e.getBoundingClientRect();
                if (r.width < 300 || r.height < 300) continue;
                if ((getComputedStyle(e).backgroundImage || '').startsWith('url(')) backgrounds++;
              }
              const hidden = x => x && getComputedStyle(x).overflowY === 'hidden';
              return { canvases: canvases, backgrounds: backgrounds, frames: document.querySelectorAll('iframe').length,
                       covered: covered(), locked: hidden(document.body) || hidden(document.documentElement) };
            }
          };
        })();
        """;

    /// <summary>Calls the page's helper (putting it there first when the page is new) and reads back what it returns.</summary>
    private async Task<T?> Call<T>(string call)
    {
        try { return await Script($"(() => {{ {Helper} return JSON.stringify(window.__bmPull.{call}); }})()") is { } json ? JsonSerializer.Deserialize<T>(json, Json) : default; }
        catch (Exception e) when (e is JsonException or COMException or InvalidOperationException or ArgumentException) { return default; }
    }

    private static string Js(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ---- scrolling ---------------------------------------------------------------------------------------------

    private sealed record Step(double Top, double View, double H, bool End, bool Moved, int Big, int Loaded, int Loading, bool Inner, string Url, int Seen);

    /// <summary>
    /// Scrolls the reading box (or the page) down most of a screen at a time, so pictures that load as they come into
    /// view load. Done at the end once the height and the pictures stay put: at once when nothing is loading, after
    /// about 5 seconds when something is (pictures that never come, in a side strip, say). At most 3 minutes; it stops
    /// early when nothing scrolls, and when the page moves on to another chapter's address (readers that run on into
    /// the next chapter).
    /// </summary>
    private async Task<string> ScrollAsync(Action<string> say, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var others = _others.ToHashSet();
        if (Uri.TryCreate(Web.CoreWebView2.Source, UriKind.Absolute, out var here)) others.Remove(ChapterLinks.Key(here));
        double lastH = -1;
        int lastLoaded = -1, quiet = 0, idle = 0, stuck = 0, steps = 0;
        Step? s = null;
        var why = "the end";
        while (true)
        {
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(3)) { why = "3 minutes"; break; }
            ct.ThrowIfCancellationRequested();
            var now = await Call<Step>("step()");
            steps++;
            if (now is not null)
            {
                s = now;
                say($"loading pictures: {s.Loaded} in view so far{(s.Loading > 0 ? $", {s.Loading} on the way" : "")}…");
                if (Uri.TryCreate(s.Url, UriKind.Absolute, out var at) && others.Contains(ChapterLinks.Key(at))) { why = "the next chapter's address"; break; }
                var still = Math.Abs(s.H - lastH) < 1 && s.Loaded == lastLoaded;
                if (s.End && still && s.Loading == 0) { if (++quiet >= 4) break; }
                else quiet = 0;
                if (s.End && still) { if (++idle >= 16) { why = "the end, some pictures still loading"; break; } }
                else idle = 0;
                if (!s.Moved && !s.End)
                {
                    stuck++;
                    if (stuck % 4 == 0) await Call<bool>("repick()"); // scrolling the wrong thing: look for the box again
                    if (stuck >= 24) { why = "nothing scrolls"; break; }
                }
                else stuck = 0;
                lastH = s.H;
                lastLoaded = s.Loaded;
            }
            else if (steps >= 30) { why = "the page doesn't answer"; break; }
            await Task.Delay(320, ct);
        }
        return s is null
            ? $"scroll: the page didn't answer ({steps} tries)"
            : $"scroll: {steps} steps in {(s.Inner ? "a box" : "the page")}, stopped at {why}; {s.Seen} pictures seen, {s.Loading} loading";
    }

    // ---- the reading column ----------------------------------------------------------------------------------

    private sealed record PicInfo(string Src, string? Real, int Nw, int Nh, double W, double H, double X, double Y, bool Done, bool Ph, bool Live)
    {
        public bool Loaded => Done && !Ph && Nw >= 200 && Nh >= 100;
        public bool Takeable => Http(Src) || Src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || Src.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Hints(int Canvases, int Backgrounds, int Frames, bool Covered, bool Locked);

    /// <summary>The column's pictures (loaded, top to bottom), the ones in its line not loaded (between its first and last, and before or after), and its line.</summary>
    private sealed record Found(List<PicInfo> Column, List<PicInfo> Inside, List<PicInfo> Outside, double Width, double Mid, double Left, string Note);

    /// <summary>
    /// The reading column (see <see cref="ColumnOf"/>), after bringing each of its pictures that hasn't shown yet into
    /// view and giving pictures still loading up to 15 seconds.
    /// </summary>
    private async Task<Found> ColumnAsync(Action<string> say, CancellationToken ct)
    {
        var pics = await Call<List<PicInfo>>("pics()") ?? [];
        var geo = ColumnOf(pics);
        var brought = 0;
        if (geo.Width > 0 && geo.Inside.Count + geo.Outside.Count > 0)
        {
            var line = $"{Js(geo.Width)},{Js(geo.Mid)},{Js(geo.Left)}";
            var skip = 0;
            for (var tries = 0; tries < 60; tries++)
            {
                ct.ThrowIfCancellationRequested();
                var left = await Call<int>($"show({line},{skip})");
                if (left <= skip) break;
                say($"loading pictures: {left - skip} more to bring into view…");
                await Task.Delay(700, ct);
                brought++;
                if (await Call<int>($"count({line})") >= left) skip++; // that one didn't come: the next
            }
        }
        for (var wait = 0; wait < 30; wait++)
        {
            pics = await Call<List<PicInfo>>("pics()") ?? [];
            geo = ColumnOf(pics);
            var coming = geo.Inside.Concat(geo.Outside).Count(p => !p.Done);
            if (coming == 0) break;
            say($"waiting for {coming} pictures…");
            await Task.Delay(500, ct);
        }
        var note = geo.Width > 0
            ? $"column: {geo.Column.Count} pictures {geo.Width:0} px wide ({geo.Column.Count(p => !p.Live)} no longer on the page), " +
              $"{geo.Inside.Count} not loaded between them, {geo.Outside.Count} before or after{(brought > 0 ? $"; brought {brought} into view" : "")}; {pics.Count} pictures in all"
            : $"column: none; {pics.Count} pictures on the page, {pics.Count(p => p.Loaded)} loaded";
        return new Found(geo.Column, geo.Inside, geo.Outside, geo.Width, geo.Mid, geo.Left, note);
    }

    /// <summary>
    /// The reading column: the rendered width (within a tenth) that the most loaded picture height shares, centred where
    /// those pictures are; then every picture centred there (or lined up on the same left edge) from about half that
    /// width to a double page, top to bottom, each once. Icons, avatars, side pictures and banners elsewhere fall away.
    /// With nothing loaded, the placeholders say where the column is.
    /// </summary>
    private static (List<PicInfo> Column, List<PicInfo> Inside, List<PicInfo> Outside, double Width, double Mid, double Left) ColumnOf(List<PicInfo> pics)
    {
        var ok = pics.Where(p => p.Loaded && p.Takeable && p.W >= 120).ToList();
        var basis = ok.Count > 0 ? ok : pics.Where(p => p.Live && p.W >= 120 && p.H >= 100).ToList();
        if (basis.Count == 0) return ([], [], [], 0, 0, 0);
        var width = basis.Select(p => p.W).Distinct().MaxBy(c => basis.Where(p => Math.Abs(p.W - c) <= c * 0.1).Sum(p => p.H));
        var core = basis.Where(p => Math.Abs(p.W - width) <= width * 0.1).ToList();
        var mid = Median(core.Select(p => p.X + p.W / 2));
        var left = Median(core.Select(p => p.X));
        bool In(PicInfo p) => p.W >= width * 0.45 && p.W <= width * 2.3
                              && (Math.Abs(p.X + p.W / 2 - mid) <= width * 0.15 || Math.Abs(p.X - left) <= Math.Max(8, width * 0.04));
        var column = ok.Where(In).OrderBy(p => Math.Round(p.Y)).ThenBy(p => p.X).DistinctBy(p => Strip(p.Src)).ToList();
        var gaps = pics.Where(p => p.Live && !p.Loaded && In(p)).OrderBy(p => p.Y).ToList();
        if (column.Count == 0) return (column, [], gaps, width, mid, left);
        var top = column.Min(p => p.Y);
        var bottom = column.Max(p => p.Y + p.H);
        return (column, gaps.Where(p => p.Y > top - 1 && p.Y < bottom).ToList(), gaps.Where(p => p.Y <= top - 1 || p.Y >= bottom).ToList(), width, mid, left);
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        return v.Count == 0 ? 0 : v[v.Count / 2];
    }

    // ---- what the page names ---------------------------------------------------------------------------------

    private sealed record NamedPic(string Src, int Block);

    private async Task<List<NamedPic>> NamedAsync() => (await Call<List<NamedPic>>("named()") ?? []).Where(n => Http(n.Src)).ToList();

    /// <summary>How sure a picture of the plan is: one that must be had, one to try, one that counts when it falls between pages kept.</summary>
    private enum Need { Must, Try, IfInside }

    private sealed record Want(string Src, Need Need, bool Shown);

    /// <summary>The pictures to get, in order; the column's natural width (0: decided once they're loaded); whether they're folders of named pictures to choose from.</summary>
    private sealed record Plan(List<Want> Wants, double Width, string Note, bool ByFolder);

    /// <summary>
    /// What to get. With a column: its pictures; the ones in its line that didn't load, by their addresses (counted
    /// missing when they come from the column's own hosts); and, when one list of the page's names them all in the
    /// order shown, the pictures that list names in the column's folders between them (or anywhere in it, when the
    /// column has one or two pictures: readers that show one page at a time), to keep if they turn out the column's
    /// size. Without a column (and no canvas): the folders the page names three pictures or more in.
    /// </summary>
    private static Plan PlanFor(Found found, List<NamedPic> named, bool canvases)
    {
        if (found.Column.Count > 0)
        {
            var hosts = found.Column.Where(p => Http(p.Src)).Select(p => Host(p.Src)).ToHashSet();
            var rows = new List<(Want W, double Y)>();
            foreach (var p in found.Column) rows.Add((new Want(Strip(p.Src), Need.Must, true), p.Y));
            foreach (var p in found.Inside)
            {
                var src = Strip(p.Real ?? p.Src);
                rows.Add((new Want(src, !Http(src) || hosts.Contains(Host(src)) ? Need.Must : Need.Try, false), p.Y));
            }
            foreach (var p in found.Outside)
                if (p.Real is { } real) rows.Add((new Want(Strip(real), Need.Try, false), p.Y));
            var wants = rows.OrderBy(t => t.Y).Select(t => t.W).DistinctBy(w => w.Src).ToList();
            var width = Median(found.Column.Select(p => (double)p.Nw));
            List<Want>? best = null;
            var bestExtra = 0;
            if (wants.All(w => Http(w.Src)))
            {
                var folders = found.Column.Select(p => Folder(p.Src)).ToHashSet();
                var have = wants.ToDictionary(w => w.Src);
                foreach (var block in named.GroupBy(n => n.Block))
                {
                    var list = block.Select(n => n.Src).Distinct().ToList();
                    var at = new Dictionary<string, int>();
                    for (var i = 0; i < list.Count; i++) at[list[i]] = i;
                    if (!wants.All(w => at.ContainsKey(w.Src))) continue;
                    var idx = wants.Select(w => at[w.Src]).ToList();
                    if (idx.Zip(idx.Skip(1)).Any(t => t.First > t.Second)) continue; // not in the order shown
                    int lo = idx.Min(), hi = idx.Max();
                    var all = new List<Want>();
                    var extra = 0;
                    for (var i = 0; i < list.Count; i++)
                    {
                        if (have.TryGetValue(list[i], out var w)) { all.Add(w); continue; }
                        if (!folders.Contains(Folder(list[i])) || (found.Column.Count > 2 && (i < lo || i > hi))) continue;
                        all.Add(new Want(list[i], Need.Try, false));
                        extra++;
                    }
                    if (extra > bestExtra) { best = all; bestExtra = extra; }
                }
            }
            return best is not null
                ? new Plan(best, width, $"{found.Column.Count} shown and {wants.Count - found.Column.Count} not loaded, {bestExtra} more named in the page", false)
                : new Plan(wants, width, $"{found.Column.Count} shown and {wants.Count - found.Column.Count} not loaded", false);
        }
        if (canvases) return new Plan([], 0, "none (canvases)", false);
        var groups = named.Select(n => n.Src).Distinct().GroupBy(Folder).Where(g => g.Count() >= 3).OrderByDescending(g => g.Count()).Take(4).ToList();
        return new Plan(groups.SelectMany(g => g).Select(s => new Want(s, Need.IfInside, false)).ToList(), 0,
            groups.Count == 0 ? "nothing named" : $"{groups.Sum(g => g.Count())} named in {groups.Count} folders", true);
    }

    private sealed record LoadState(string Src, bool Done, bool Ok, int Nw, int Nh);

    /// <summary>Loads pictures in the page from their addresses (up to 45 seconds), as the page would.</summary>
    private async Task<Dictionary<string, LoadState>> LoadAsync(List<string> urls, Action<string> say, CancellationToken ct)
    {
        foreach (var chunk in urls.Chunk(100)) await Call<int>($"load({JsonSerializer.Serialize(chunk)})");
        var started = DateTime.UtcNow;
        List<LoadState> states = [];
        while (DateTime.UtcNow - started < TimeSpan.FromSeconds(45))
        {
            await Task.Delay(400, ct);
            states = await Call<List<LoadState>>("loaded()") ?? states;
            var done = states.Count(s => s.Done);
            say($"loading {urls.Count} pictures named in the page: {done} done…");
            if (done >= urls.Count) break;
        }
        return states.GroupBy(s => s.Src).ToDictionary(g => g.Key, g => g.First());
    }

    private sealed record Picked(List<string> Pages, int Missing, string Note);

    /// <summary>
    /// The pages, in order, once loaded: shown ones; loaded ones of the column's size (from 85% of its natural width to
    /// a double page, 100 pixels tall or more); missing, the ones that must be had and couldn't be loaded. Folders of
    /// named pictures: the one with the most picture height of one width (400 pixels or more) wins; its pictures that
    /// couldn't be loaded between the ones kept count as missing.
    /// </summary>
    private static Picked Choose(Plan plan, Dictionary<string, LoadState> got)
    {
        static bool Fits(LoadState l, double width) => l.Ok && l.Nh >= 100 && l.Nw >= 200 && (width <= 0 || (l.Nw >= width * 0.85 && l.Nw <= width * 2.3));
        if (!plan.ByFolder)
        {
            var pages = new List<string>();
            int missing = 0, skipped = 0;
            foreach (var w in plan.Wants)
            {
                var l = got.GetValueOrDefault(w.Src);
                if (w.Shown || (l is not null && Fits(l, plan.Width))) pages.Add(w.Src);
                else if (w.Need == Need.Must && l is not { Ok: true }) missing++;
                else skipped++;
            }
            return new Picked(pages, missing, $"pages: {pages.Count}, {missing} missing, {skipped} left out");
        }
        Picked? best = null;
        double bestScore = 0;
        foreach (var folder in plan.Wants.GroupBy(w => Folder(w.Src)))
        {
            var list = folder.ToList();
            var loaded = list.Select(w => got.GetValueOrDefault(w.Src)).OfType<LoadState>().Where(l => l.Ok && l.Nw >= 400 && l.Nh >= 100).ToList();
            if (loaded.Count == 0) continue;
            double width = loaded.Select(l => l.Nw).Distinct().MaxBy(c => loaded.Where(l => Math.Abs(l.Nw - c) <= c * 0.15).Sum(l => l.Nh));
            var keep = list.Select(w => got.GetValueOrDefault(w.Src) is { } l && Fits(l, width)).ToList();
            var score = list.Where((_, i) => keep[i]).Sum(w => got[w.Src].Nh);
            if (score <= bestScore) continue;
            int first = keep.IndexOf(true), last = keep.LastIndexOf(true);
            var missing = list.Where((w, i) => i > first && i < last && !keep[i] && got.GetValueOrDefault(w.Src) is not { Ok: true }).Count();
            best = new Picked(list.Where((_, i) => keep[i]).Select(w => w.Src).ToList(), missing,
                $"pages: {keep.Count(k => k)} of {list.Count} named in one folder, {missing} missing");
            bestScore = score;
        }
        return best ?? new Picked([], 0, "pages: none of the named pictures is a page");
    }

    // ---- the pictures' bytes -----------------------------------------------------------------------------------

    private sealed record Bytes(List<(byte[], string)> Pages, int Missing, string Note);

    /// <summary>
    /// Each picture as the browser has it: as received, else the browser's own copy, else (blob:) as the page holds it,
    /// or from its data: address. Anything that isn't a picture (by its first bytes) counts as missing.
    /// </summary>
    private async Task<Bytes> BytesAsync(List<string> srcs, CancellationToken ct)
    {
        // pictures whose bytes are still being read: a moment for them
        for (var i = 0; i < 40 && srcs.Any(s => _pendingBodies.ContainsKey(Strip(s))); i++) await Task.Delay(250, ct);
        int received = 0, copied = 0, blobs = 0, data = 0, missing = 0;
        string? frame = null, why = null;
        var frameTried = false;
        var pages = new List<(byte[], string)>();
        foreach (var src in srcs)
        {
            ct.ThrowIfCancellationRequested();
            byte[]? b;
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { if ((b = DataUrl(src)) is not null) data++; }
            else if (src.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) { if ((b = await BlobAsync(src)) is not null) blobs++; }
            else if (!DevBrowserCopyOnly && (b = Images.Get(src)) is not null) received++;
            else
            {
                if (!frameTried) { (frame, why) = await FrameIdAsync(); frameTried = true; }
                string? error;
                (b, error) = await ResourceAsync(frame, src);
                if (b is not null) copied++;
                else why ??= error;
            }
            if (b is null || ImageSize.Extension(b) is not { } ext) { missing++; continue; }
            pages.Add((b, ext));
        }
        return new Bytes(pages, missing, $"bytes: {received} as received, {copied} from the browser's copy, {blobs} blob, {data} data, {missing} missing" +
                                         (missing > 0 && why is not null ? $" (the browser's copy: {why})" : ""));
    }

    private async Task<(string? Id, string? Error)> FrameIdAsync()
    {
        try
        {
            var json = await Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}");
            using var doc = JsonDocument.Parse(json);
            return (doc.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString(), null);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (null, Short(e)); }
    }

    /// <summary>An error's message, short and without addresses (for the log).</summary>
    private static string Short(Exception e)
    {
        var m = System.Text.RegularExpressions.Regex.Replace(e.Message, @"\S+://\S+", "…").ReplaceLineEndings(" ");
        return m.Length > 120 ? m[..120] : m;
    }

    /// <summary>The browser's own copy of a resource the page loaded (what DevTools shows), without asking the site again.</summary>
    private async Task<(byte[]? Bytes, string? Error)> ResourceAsync(string? frameId, string url)
    {
        if (frameId is null) return (null, "no frame");
        try
        {
            var json = await Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.getResourceContent", JsonSerializer.Serialize(new { frameId, url }));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.GetProperty("base64Encoded").GetBoolean() ? (Convert.FromBase64String(root.GetProperty("content").GetString() ?? ""), null) : (null, "not binary");
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (null, Short(e)); }
    }

    /// <summary>
    /// A blob: picture as the page holds it (the bytes behind its address); when the page has already let go of that
    /// address, the picture as shown, drawn as a PNG.
    /// </summary>
    private async Task<byte[]?> BlobAsync(string src)
    {
        var js = $$"""
            (async () => {
              const u = {{JsonSerializer.Serialize(src)}};
              try {
                const b = await (await fetch(u)).blob();
                return await new Promise((ok, no) => { const f = new FileReader(); f.onload = () => ok(f.result); f.onerror = no; f.readAsDataURL(b); });
              } catch (e) {
                const i = [...document.images].find(x => (x.currentSrc || x.src) === u);
                if (!i || !i.naturalWidth) return null;
                const c = document.createElement('canvas');
                c.width = i.naturalWidth; c.height = i.naturalHeight;
                c.getContext('2d').drawImage(i, 0, 0);
                return c.toDataURL('image/png');
              }
            })()
            """;
        try
        {
            var json = await Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = js, awaitPromise = true, returnByValue = true }));
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("result").TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? DataUrl(v.GetString()!) : null;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    private static byte[]? DataUrl(string src)
    {
        var comma = src.IndexOf(',');
        if (comma < 0 || !src[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
        try { return Convert.FromBase64String(src[(comma + 1)..]); }
        catch (FormatException) { return null; }
    }

    private static string Strip(string url)
    {
        var i = url.IndexOf('#');
        return i < 0 ? url : url[..i];
    }

    // ---- what the browser received --------------------------------------------------------------------------

    /// <summary>Answers that are never pictures (by their type); everything else is read, and kept when its first bytes are a picture's.</summary>
    private static readonly string[] NotPictures =
    [
        "text/", "application/javascript", "application/x-javascript", "application/ecmascript", "application/json", "application/ld+json",
        "application/manifest+json", "application/xml", "application/wasm", "application/vnd.apple.mpegurl", "application/x-mpegurl",
        "application/dash+xml", "font/", "application/font", "application/x-font", "video/", "audio/", "multipart/", "image/svg",
    ];

    private readonly Dictionary<string, int> _pendingBodies = new(StringComparer.Ordinal);

    /// <summary>
    /// Keeps the pictures the page receives (and where redirects led), so they can be saved as they were sent, whatever
    /// type the server gave them (many send pictures as plain data).
    /// </summary>
    private async void OnResponse(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        string url;
        try
        {
            url = Strip(e.Request.Uri);
            if (!Http(url)) return;
            var status = e.Response.StatusCode;
            if (status is >= 300 and < 400)
            {
                if (Header(e.Response.Headers, "Location") is { } loc && Uri.TryCreate(new Uri(url), loc, out var to)) Images.Redirect(url, Strip(to.AbsoluteUri));
                return;
            }
            if (status is not (200 or 203)) return;
            var type = Header(e.Response.Headers, "Content-Type") ?? "";
            if (NotPictures.Any(t => type.StartsWith(t, StringComparison.OrdinalIgnoreCase))) return;
            if (long.TryParse(Header(e.Response.Headers, "Content-Length"), out var length) && length > 60L << 20) return;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or UriFormatException) { return; }
        _pendingBodies[url] = _pendingBodies.GetValueOrDefault(url) + 1;
        try
        {
            using var body = await e.Response.GetContentAsync();
            if (body is null) return;
            using var ms = new MemoryStream();
            await body.CopyToAsync(ms);
            if (ms.Length < 256 || ImageSize.Extension(ms.GetBuffer().AsSpan(0, (int)Math.Min(ms.Length, 64))) is null) return;
            if (!_disposed) Images.Put(url, ms.ToArray());
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or ArgumentException) { }
        finally
        {
            if (_pendingBodies.TryGetValue(url, out var n) && n > 1) _pendingBodies[url] = n - 1;
            else _pendingBodies.Remove(url);
        }
    }

    private static string? Header(CoreWebView2HttpResponseHeaders headers, string name)
    {
        try { return headers.Contains(name) ? headers.GetHeader(name) : null; }
        catch (ArgumentException) { return null; }
    }

    // ---- the log ---------------------------------------------------------------------------------------------

    internal static string LogFile => Path.Combine(App.Paths.LogsDir, "pull.log");

    /// <summary>A line in Data\logs\pull.log: what happened, in counts (no addresses or names). Past 1 MB the older half goes.</summary>
    internal static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(App.Paths.LogsDir);
            var file = LogFile;
            if (File.Exists(file) && new FileInfo(file).Length > 1 << 20)
            {
                var lines = File.ReadAllLines(file);
                File.WriteAllLines(file, lines[(lines.Length / 2)..]);
            }
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
