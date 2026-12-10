using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Reader;

/// <summary>A chapter link found on the page, to tick.</summary>
public sealed partial class PullItem : ObservableObject
{
    public required WebChapter Chapter { get; init; }
    public string Url => Chapter.Url;
    public string Label => ChapterNames.Label(Chapter.Number, Chapter.Title);
    public bool IsNew { get; init; } = true;
    [ObservableProperty] private bool _picked;
    [ObservableProperty] private string _state = "";
    /// <summary>What happened to it: how many pictures, or why it wasn't saved.</summary>
    [ObservableProperty] private string _why = "";
}

/// <summary>
/// Gets chapters from a series' web page, on any site, in a visible private browser. The chapter links on the page
/// (on the same site, named like a chapter) are listed to tick. Each ticked chapter's page is then opened in turn, its
/// pictures loaded (scrolling through it, and from the addresses its HTML names), and the pictures of its reading
/// column, as the browser received them, are saved as a .cbz file (with a ComicInfo.xml) in the comic's folder
/// (see PullWindow.Capture.cs). Nothing is worked around: what the page shows or names is what is saved, one chapter at
/// a time with a pause between, and the user can stop at any moment. A site that asks for something (a sign-in, a
/// check, a notice) gets it from the user, in the page.
/// </summary>
public partial class PullWindow : Window
{
    private const int MaxDomainFilters = 4000;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2.5);
    private static PullWindow? _instance;

    private CoreWebView2Environment? _env;
    private Task? _init;
    private bool _webReady;
    private readonly List<string> _adFilters = [];

    private long? _comicId;
    private string? _seriesUrl, _coverUrl;
    private List<string> _coverCandidates = [];
    private bool _folderPicked, _nameTouched, _settingName;
    private string _folder = "";
    private readonly ObservableCollection<PullItem> _items = [];
    private CancellationTokenSource? _run;
    private string? _runSite;
    private readonly ImageCache _images = new(256L << 20);
    private bool _closed;
    private int _lastClicked = -1;

    /// <summary>Opens the window for comic <paramref name="comicId"/> (its series page, its new chapters), or for a new comic.</summary>
    public static void Open(long? comicId)
    {
        if (_instance is null)
        {
            _instance = new PullWindow();
            _instance.Closed += (_, _) => _instance = null;
            if (App.Args.DevShot is not null)
            {
                _instance.WindowStartupLocation = WindowStartupLocation.Manual;
                _instance.Left = -32000;
                _instance.Top = 0;
                _instance.ShowActivated = false;
                _instance.ShowInTaskbar = false;
            }
            _instance.Show();
        }
        else if (_instance._run is not null)
        {
            _instance.Activate();
            return; // busy: it keeps its comic
        }
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.Start(comicId);
    }

    internal static PullWindow? Instance => _instance;

    public PullWindow()
    {
        InitializeComponent();
        List.ItemsSource = _items;
        StateChanged += (_, _) =>
        {
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
            MaxBtn.Content = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        };
        AdsBtn.IsChecked = BlockAds;
        Closing += (_, _) => _run?.Cancel();
        Closed += (_, _) =>
        {
            _closed = true;
            AdBlocker.Changed -= OnBlockListChanged;
            _images.Clear();
        };
        UpdateButtons();
    }

    private static BasicMedia.Core.Library Lib => App.Lib;

    /// <summary>Where new comics' folders go: Documents\BasicMedia Comics, or the last place picked.</summary>
    private static string RootFolder => Prefs.Get("pull.root") is { Length: > 0 } r && Directory.Exists(r)
        ? r : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BasicMedia Comics");

    private async Task Start(long? comicId)
    {
        _comicId = comicId;
        _items.Clear();
        _seriesUrl = null;
        _folderPicked = false;
        _nameTouched = false;
        OpenBtn.Visibility = Visibility.Collapsed;
        Bar.Visibility = Visibility.Collapsed;
        StatusText.Text = "";
        var comic = comicId is { } id ? Lib.Catalogs.Get(id) : null;
        SetName(comic?.Name ?? "");
        SeriesBox.IsReadOnly = comic is not null;
        NewBtn.Visibility = comic is not null ? Visibility.Visible : Visibility.Collapsed;
        if (comic?.ComicFolder is { Length: > 0 } dir)
        {
            _folder = dir;
            _folderPicked = true;
        }
        UpdateFolder();
        UpdateNote();
        FoundText.Text = "Open a series' page on the left.";
        try { await EnsureWebAsync(); }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The WebView2 runtime is missing", "Install Microsoft Edge WebView2 Runtime to get chapters from web pages.");
            return;
        }
        catch (Exception e)
        {
            App.Log(e);
            ShowMessage("The browser could not start", e.Message);
            return;
        }
        if (comic?.SourceUrl is { Length: > 0 } url) Go(url);
        else Address.Focus();
        UpdateButtons();
    }

    // ---- the browser ------------------------------------------------------------------------------

    private Task EnsureWebAsync() => _init ??= InitWebAsync();

    private async Task InitWebAsync()
    {
        var env = await WebEnv.GetAsync();
        _env = env;
        // private: no history, cookies or cached pictures are kept once the window closes
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        await Web.EnsureCoreWebView2Async(env, options);
        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.IsMuted = true;
        core.WebResourceRequested += OnResourceRequested;
        ApplyAdFilters();
        AdBlocker.Changed += OnBlockListChanged;
        core.NewWindowRequested += (_, e) =>
        {
            // no pop-ups: a link the user opens in a new tab on the same site opens here instead
            e.Handled = true;
            if (_run is null && e.IsUserInitiated && SameSite(e.Uri, core.Source)) core.Navigate(e.Uri);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; return; }
            if (_run is not null)
            {
                var ours = e.IsRedirected && _navIds.Contains(e.NavigationId);
                var u = Uri.TryCreate(e.Uri, UriKind.Absolute, out var x) ? x : null;
                // where the chapter's own address leads (a site that moved, say) is fine; once its page is open, it stays
                // (no moving on to ads, or to the next chapter by itself); before that, the page stays on the chapter's site
                if (ours) { if (u is not null) _runSite = AdBlockList.SiteOf(u.Host); }
                else if (_holdPage || (_runSite is not null && u is not null && AdBlockList.SiteOf(u.Host) != _runSite)) e.Cancel = true;
                if (!e.Cancel) _navIds.Add(e.NavigationId);
            }
            // while browsing, only the page shown's pictures are kept (its cover)
            else _images.Clear();
        };
        core.SourceChanged += (_, _) => { if (!Address.IsKeyboardFocusWithin) Address.Text = core.Source == "about:blank" ? "" : core.Source; UpdateNav(); };
        core.HistoryChanged += (_, _) => UpdateNav();
        core.NavigationCompleted += async (_, e) =>
        {
            UpdateNav();
            if (_run is not null || !e.IsSuccess) return;
            await Task.Delay(700); // lists that fill in after the page loads
            if (_run is null) await FindChaptersAsync(quiet: true);
        };
        core.NavigationCompleted += OnNavCompleted;
        core.DOMContentLoaded += OnDomLoaded;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebResourceResponseReceived += OnResponse;
        // pictures come from the site every time (and so can be read as they arrive)
        await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}");
        // the browser's own copy of what a page loaded can be read (Page.getResourceContent) once this is on
        await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
        _webReady = true;
    }

    private static bool SameSite(string? a, string? b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && AdBlockList.SiteOf(x.Host) == AdBlockList.SiteOf(y.Host);

    private void Go(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || !_webReady) return;
        if (!t.Contains("://", StringComparison.Ordinal)) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            StatusText.Text = "That isn't a web address.";
            return;
        }
        Message.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
        Address.Text = u.AbsoluteUri;
        Web.CoreWebView2.Navigate(u.AbsoluteUri);
    }

    private void UpdateNav()
    {
        if (!_webReady) return;
        BackBtn.IsEnabled = _run is null && Web.CoreWebView2.CanGoBack;
        FwdBtn.IsEnabled = _run is null && Web.CoreWebView2.CanGoForward;
    }

    private void Address_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _run is not null) return;
        e.Handled = true;
        Go(Address.Text);
        Web.Focus();
    }

    private void Back_Click(object sender, RoutedEventArgs e) { if (_webReady && _run is null && Web.CoreWebView2.CanGoBack) Web.CoreWebView2.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (_webReady && _run is null && Web.CoreWebView2.CanGoForward) Web.CoreWebView2.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) { if (_webReady && _run is null) Web.CoreWebView2.Reload(); }
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ShowMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        Web.Visibility = Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    private async Task<string?> Script(string js)
    {
        if (!_webReady) return null;
        var raw = await Web.CoreWebView2.ExecuteScriptAsync(js);
        // the scripts return JSON.stringify(...): the result is that string, JSON-encoded once more
        try { return JsonSerializer.Deserialize<string>(raw); }
        catch (JsonException) { return null; }
    }

    // ---- finding the chapters ---------------------------------------------------------------------------

    private const string LinksScript = """
        (() => {
          const links = [];
          for (const a of document.querySelectorAll('a[href]')) {
            const t = (a.innerText || a.textContent || a.getAttribute('title') || a.getAttribute('aria-label') || '').replace(/\s+/g, ' ').trim();
            links.push({ href: a.href, text: t.slice(0, 300) });
          }
          const meta = n => { const m = document.querySelector('meta[property="' + n + '"], meta[name="' + n + '"]'); return m ? m.content : null; };
          const covers = [...document.images].filter(i => i.complete && i.naturalWidth >= 150 && i.naturalHeight / i.naturalWidth > 1.15 && i.naturalHeight / i.naturalWidth < 1.9)
            .sort((x, y) => y.naturalWidth * y.naturalHeight - x.naturalWidth * x.naturalHeight).slice(0, 6).map(i => i.currentSrc || i.src);
          return JSON.stringify({ url: location.href, title: document.title, ogTitle: meta('og:title'), ogImage: meta('og:image'), covers: covers, links: links });
        })()
        """;

    private sealed record ScanLink([property: JsonPropertyName("href")] string Href, [property: JsonPropertyName("text")] string? Text);
    private sealed record Scan(
        [property: JsonPropertyName("url")] string Url,
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("ogTitle")] string? OgTitle,
        [property: JsonPropertyName("ogImage")] string? OgImage,
        [property: JsonPropertyName("covers")] List<string>? Covers,
        [property: JsonPropertyName("links")] List<ScanLink>? Links);

    private void Find_Click(object sender, RoutedEventArgs e) => _ = FindChaptersAsync(quiet: false);

    /// <summary>Lists the chapter links of the page shown. A page with one or no chapter link (a chapter's own page) leaves the list as it is.</summary>
    private async Task FindChaptersAsync(bool quiet)
    {
        if (_run is not null) return;
        Scan? scan;
        try { scan = await Script(LinksScript) is { } json ? JsonSerializer.Deserialize<Scan>(json) : null; }
        catch (Exception e) when (e is JsonException or COMException or InvalidOperationException) { scan = null; }
        if (scan is null) return;
        var found = ChapterLinks.Find(scan.Url, (scan.Links ?? []).Select(l => new PageLink(l.Href, l.Text ?? "")));
        if (found.Count < 2 && _items.Count > 0)
        {
            if (!quiet) FoundText.Text = "This page links to no chapter list; the list below is from the series' page.";
            return;
        }
        _seriesUrl = found.Count >= 2 ? scan.Url : null;
        _coverUrl = scan.OgImage;
        _coverCandidates = scan.Covers ?? [];
        var known = _comicId is { } id ? Lib.Chapters.Known(id) : (Urls: new HashSet<string>(), Numbers: new HashSet<double>());
        // a chapter ticked (or unticked) by hand stays so when the list is found again, and one just got (or not) still says how it went
        var was = _items.GroupBy(i => ChapterLinks.Key(new Uri(i.Url))).ToDictionary(g => g.Key, g => g.First());
        _items.Clear();
        foreach (var c in found)
        {
            var key = ChapterLinks.Key(new Uri(c.Url));
            var isNew = !known.Urls.Contains(key) && (c.Number is not { } n || !known.Numbers.Contains(n));
            var old = was.GetValueOrDefault(key);
            var state = old is { State: "saved" or "failed" } ? old.State : _comicId is null ? "" : isNew ? "new" : "have";
            _items.Add(new PullItem { Chapter = c, IsNew = isNew, Picked = old?.Picked ?? (_comicId is not null && isNew), State = state, Why = old?.Why ?? "" });
        }
        if (!_nameTouched && _comicId is null && found.Count >= 2) SetName(SeriesName(scan));
        FoundText.Text = found.Count == 0
            ? "No chapter links here. Open the series' page: the one that lists its chapters."
            : _comicId is null
                ? $"{found.Count} chapters. Tick the ones to get."
                : $"{found.Count} chapters, {_items.Count(i => i.IsNew)} of them new.";
        UpdateButtons();
    }

    /// <summary>A series' name from the page's title: its first part ("Name - Site" → "Name").</summary>
    private static string SeriesName(Scan s)
    {
        var t = (s.OgTitle is { Length: > 0 } o ? o : s.Title ?? "").Trim();
        foreach (var sep in new[] { " | ", " - ", " – ", " — ", " :: ", " · " })
        {
            var i = t.IndexOf(sep, StringComparison.Ordinal);
            if (i > 0) t = t[..i];
        }
        if (t.StartsWith("Read ", StringComparison.OrdinalIgnoreCase)) t = t[5..];
        foreach (var tail in new[] { " Online", " Free" })
            if (t.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) t = t[..^tail.Length];
        return t.Trim();
    }

    // ---- picking ---------------------------------------------------------------------------------------

    private void All_Click(object sender, RoutedEventArgs e) { foreach (var i in _items) i.Picked = true; UpdateButtons(); }
    private void None_Click(object sender, RoutedEventArgs e) { foreach (var i in _items) i.Picked = false; UpdateButtons(); }
    private void New_Click(object sender, RoutedEventArgs e) { foreach (var i in _items) i.Picked = i.IsNew; UpdateButtons(); }

    private void Range_Click(object sender, RoutedEventArgs e)
    {
        static double? Num(string s) => double.TryParse(s.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        var from = Num(FromBox.Text) ?? double.MinValue;
        var to = Num(ToBox.Text) ?? double.MaxValue;
        foreach (var i in _items) i.Picked = i.Chapter.Number is { } n && n >= from && n <= to;
        UpdateButtons();
    }

    /// <summary>Shift + click ticks (or unticks) everything from the last one clicked.</summary>
    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PullItem item }) return;
        var at = _items.IndexOf(item);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _lastClicked >= 0 && _lastClicked < _items.Count)
            for (var i = Math.Min(at, _lastClicked); i <= Math.Max(at, _lastClicked); i++) _items[i].Picked = item.Picked;
        _lastClicked = at;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var n = _items.Count(i => i.Picked);
        if (_run is not null)
        {
            GetBtn.Content = "Stop";
            GetBtn.IsEnabled = true;
            Ui.SetIcon(GetBtn, "");
        }
        else
        {
            GetBtn.Content = n == 0 ? "Get chapters" : n == 1 ? "Get 1 chapter" : $"Get {n} chapters";
            GetBtn.IsEnabled = n > 0 && SeriesBox.Text.Trim().Length > 0;
            Ui.SetIcon(GetBtn, Glyph.Download);
        }
        Address.IsEnabled = _run is null;
        List.IsEnabled = _run is null;
        UpdateNav();
    }

    // ---- the comic and its folder -------------------------------------------------------------------------

    private void SetName(string name)
    {
        _settingName = true;
        SeriesBox.Text = name;
        _settingName = false;
        UpdateFolder();
        UpdateNote();
    }

    private void SeriesBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingName) _nameTouched = true;
        UpdateFolder();
        UpdateNote();
        UpdateButtons();
    }

    private void UpdateFolder()
    {
        if (!_folderPicked) _folder = Path.Combine(RootFolder, CbzWriter.SafeName(SeriesBox.Text.Trim().Length > 0 ? SeriesBox.Text : "New comic"));
        FolderText.Text = _folder;
        FolderText.ToolTip = _folder;
    }

    private void UpdateNote()
    {
        if (_comicId is not null) { SeriesNote.Text = "The chapters go to this comic."; return; }
        var name = SeriesBox.Text.Trim();
        var have = name.Length > 0 && Lib.Catalogs.Cards(ShellVM.Instance.Profile?.Id ?? 0, CatalogKinds.Comic)
            .Any(c => c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        SeriesNote.Text = name.Length == 0 ? "" : have ? "You have a comic of this name: the chapters go there." : "A new comic of this name is made.";
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (ComicTools.PickFolders("Where this comic's chapters go", multi: false) is not [var dir]) return;
        _folder = dir;
        _folderPicked = true;
        if (Path.GetDirectoryName(dir) is { } parent) Prefs.Set("pull.root", parent);
        UpdateFolder();
    }

    private void OpenComic_Click(object sender, RoutedEventArgs e)
    {
        if (_comicId is not { } id) return;
        ShellVM.Instance.Go(new CatalogVM(id));
        ShellVM.Instance.Toast("The comic is open in the main window", "ok");
    }

    // ---- getting the chapters -------------------------------------------------------------------------------

    private void Get_Click(object sender, RoutedEventArgs e)
    {
        if (_run is not null) { _run.Cancel(); StatusText.Text = "Stopping…"; return; }
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        var picked = _items.Where(i => i.Picked).ToList();
        var series = SeriesBox.Text.Trim();
        if (picked.Count == 0 || series.Length == 0 || !_webReady) return;
        var profile = ShellVM.Instance.Profile?.Id ?? 0;
        try { Directory.CreateDirectory(_folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"That folder can't be made: {ex.Message}";
            return;
        }
        var comicId = _comicId ??= ComicTools.FindOrCreate(profile, series);
        var comic = Lib.Catalogs.Get(comicId);
        if (comic is null) return;
        if (_seriesUrl is not null) Lib.Catalogs.Set(comicId, "source_url", _seriesUrl);
        if (string.IsNullOrEmpty(comic.ComicFolder)) Lib.Catalogs.Set(comicId, "comic_folder", _folder);
        SeriesBox.IsReadOnly = true;
        NewBtn.Visibility = Visibility.Visible;
        UpdateNote();
        var hadCover = !string.IsNullOrEmpty(comic.CoverPath) || CoverFromPage(comicId);

        _run = new CancellationTokenSource();
        var ct = _run.Token;
        UpdateButtons();
        Bar.Value = 0;
        Bar.Visibility = Visibility.Visible;
        OpenBtn.Visibility = Visibility.Collapsed;
        foreach (var i in picked) i.Why = "";
        Log($"run: {picked.Count} chapters; ads {(BlockAds ? "blocked" : "not blocked")}; browser {_env?.BrowserVersionString}");
        int saved = 0, failed = 0, streak = 0;
        var stopped = false;
        string? final = null; // what the status line ends with, when not the summary
        try
        {
            for (var k = 0; k < picked.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var item = picked[k];
                item.State = "…";
                List.ScrollIntoView(item);
                var head = $"{item.Label} · {k + 1} of {picked.Count}";
                StatusText.Text = head;
                _runSite = Uri.TryCreate(item.Url, UriKind.Absolute, out var u) ? AdBlockList.SiteOf(u.Host) : null;
                Outcome outcome;
                try { outcome = await CaptureAsync(item, comicId, series, say => StatusText.Text = $"{head}: {say}", ct); }
                finally { _holdPage = false; }
                Log($"chapter {k + 1} of {picked.Count} (number {ChapterNames.Format(item.Chapter.Number)}): {(outcome.Saved ? "saved" : "not saved")}, {outcome.Note} | {outcome.Log}");
                item.Why = outcome.Note;
                if (outcome.Saved)
                {
                    saved++;
                    streak = 0;
                    item.State = "saved";
                    item.Picked = false;
                    if (!hadCover) hadCover = await ComicTools.CoverFromFirstPageAsync(comicId);
                    ReaderWindow.NotifyChanged(comicId);
                }
                else
                {
                    failed++;
                    item.State = "failed";
                    StatusText.Text = $"{item.Label}: {outcome.Note}";
                    if (outcome.Halt is { } halt)
                    {
                        final = halt;
                        stopped = true;
                        break;
                    }
                    if (++streak >= 3)
                    {
                        final = $"Three chapters in a row couldn't be saved (the last: {outcome.Note}). If the site asks you to do something " +
                                "(sign in, confirm, pass a check), do it in the page, then try again. If its pictures don't show with ads blocked, untick Block ads.";
                        stopped = true;
                        break;
                    }
                }
                Bar.Value = (k + 1.0) / picked.Count;
                if (k + 1 < picked.Count) await Task.Delay(Pause, ct);
            }
        }
        catch (OperationCanceledException) { stopped = true; }
        catch (Exception) when (_closed) { stopped = true; } // the browser went with the window
        catch (Exception ex)
        {
            App.Log(ex);
            final = $"That stopped: {ex.Message}";
            stopped = true;
        }
        finally
        {
            _run.Dispose();
            _run = null;
            _runSite = null;
            _holdPage = false;
            _images.Clear();
            UpdateButtons();
        }
        foreach (var i in picked.Where(i => i.State == "…")) i.State = "";
        var summary = $"Saved {saved} {(saved == 1 ? "chapter" : "chapters")}{(failed > 0 ? $", {failed} failed" : "")}";
        Log($"run end: {summary.ToLowerInvariant()}{(stopped ? ", stopped" : "")}");
        if (_closed)
        {
            if (saved > 0) ShellVM.Instance.Toast($"{summary} to “{series}”", "ok");
            return;
        }
        StatusText.Text = final ?? summary + (stopped ? " · stopped." : ".");
        OpenBtn.Visibility = saved > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (saved > 0) ShellVM.Instance.Toast($"{summary} to “{series}”", "ok");
        if (_seriesUrl is not null && Web.CoreWebView2.Source != _seriesUrl) Web.CoreWebView2.Navigate(_seriesUrl);
    }

    /// <summary>The cover from the series page: its og:image, else its largest portrait picture (as the browser received them).</summary>
    private bool CoverFromPage(long comicId)
    {
        foreach (var url in new[] { _coverUrl }.Concat(_coverCandidates))
        {
            if (url is null || _images.Get(url) is not { } bytes || ComicTools.CoverJpeg(bytes) is not { } jpeg) continue;
            var img = Lib.Catalogs.AddImageBytes(comicId, jpeg.Jpeg, "cover.jpg", jpeg.W, jpeg.H);
            Lib.Catalogs.Set(comicId, "cover_path", img.Path);
            return true;
        }
        return false;
    }

    /// <summary>Received pictures by address, the oldest let go past a size limit.</summary>
    private sealed class ImageCache(long max)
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

    // ---- blocking (as in the player) -----------------------------------------------------------------------

    /// <summary>The window's own "Block ads" switch (at first as ad blocking is in Settings).</summary>
    private static bool BlockAds => Prefs.Flag("pull.adblock", AdBlocker.Enabled);

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        // pictures are what's saved: never blocked (a list naming a picture host would leave chapters empty)
        if (!BlockAds || e.ResourceContext is CoreWebView2WebResourceContext.Image || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u)) return;
        if (AdBlocker.List.Match(u.Host) is null) return;
        // a list may name a whole site: never the site being read itself
        if (Uri.TryCreate(Web.CoreWebView2.Source, UriKind.Absolute, out var page) && AdBlockList.SiteOf(page.Host) == AdBlockList.SiteOf(u.Host)) return;
        e.Response = e.ResourceContext == CoreWebView2WebResourceContext.Script
            ? _env!.CreateWebResourceResponse(null, 200, "OK", "Content-Type: application/javascript")
            : _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    private void ApplyAdFilters()
    {
        if (_env is null) return;
        var core = Web.CoreWebView2;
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

    private void OnBlockListChanged() => Dispatcher.BeginInvoke(ApplyAdFilters);

    /// <summary>Ads blocked or not, here; the page is loaded again to show the difference.</summary>
    private void Ads_Click(object sender, RoutedEventArgs e)
    {
        Prefs.Set("pull.adblock", AdsBtn.IsChecked == true);
        ApplyAdFilters();
        if (_webReady && _run is null && Web.Visibility == Visibility.Visible && Web.CoreWebView2.Source is { } src && src != "about:blank") Web.CoreWebView2.Reload();
    }

    // ---- dev screenshots -------------------------------------------------------------------------------------

    internal void DevGo(string url) => Go(url);
    internal int DevFound => _items.Count;
    internal void DevPickAll() { foreach (var i in _items) i.Picked = true; UpdateButtons(); }
    internal Task DevRunAsync() => RunAsync();
    internal string DevStatus => $"{FoundText.Text} | {StatusText.Text} | folder set: {!string.IsNullOrEmpty(_folder)}";
    internal IEnumerable<string> DevRows => _items.Select(i => $"{i.Label}: {i.State} ({i.Why})");
    internal long? DevComic => _comicId;

    internal async Task<string> DevCaptureAsync(string file)
    {
        if (!_webReady) return "fail pull: the web view did not start";
        using var page = new MemoryStream();
        if (Web.Visibility == Visibility.Visible) await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, page);
        var root = (FrameworkElement)Content;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var chrome = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        chrome.Render(root);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            dc.DrawImage(chrome, new Rect(0, 0, w, h));
            if (page.Length > 0)
            {
                page.Position = 0;
                var img = BitmapFrame.Create(page, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var at = Web.TranslatePoint(new Point(0, 0), root);
                dc.DrawImage(img, new Rect(at.X, at.Y, Web.ActualWidth, Web.ActualHeight));
            }
        }
        var final = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        final.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(final));
        await using (var fs = File.Create(file)) enc.Save(fs);
        return DevStatus;
    }
}
