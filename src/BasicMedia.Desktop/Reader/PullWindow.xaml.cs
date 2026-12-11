using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
using Microsoft.Web.WebView2.Wpf;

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
/// (on the same site, named like a chapter) are listed to tick. Each ticked chapter's page is then opened, its
/// pictures loaded (scrolling through it, and from the addresses its HTML names), and the pictures of its reading
/// column, as the browser received them, are saved as a .cbz file (with a ComicInfo.xml) in the comic's folder (see
/// <see cref="PullLane"/>). Up to four chapters are got at once, each in its own full-size page of the window (shown
/// one at a time, by their tabs), taking the ticked chapters in turn; up to five of these windows can be open, one comic
/// each. Nothing is worked around: what a page shows or names is what is saved, with a pause between a page's chapters,
/// and the user can stop at any moment. A site that asks for something (a sign-in, a check, a notice) gets it from the
/// user, in the page; a site that asks to slow down stops the run.
/// </summary>
public partial class PullWindow : Window
{
    /// <summary>Windows open at once (one comic each).</summary>
    public const int MaxWindows = 5;
    /// <summary>Chapters got at once in one window.</summary>
    public const int MaxLanes = 4;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2.5);
    private static readonly List<PullWindow> Open_ = [];

    private CoreWebView2Environment? _env;
    private Task? _init;
    private PullLane? _main;
    private bool _webReady;
    private readonly List<PullLane> _extra = [];
    private readonly List<(PullLane Lane, ToggleButton Tab)> _tabs = [];
    /// <summary>The page in front (the address bar shows its address).</summary>
    private PullLane? _shown;

    private long? _comicId;
    private string? _seriesUrl, _coverUrl, _siteStatus;
    private List<string> _coverCandidates = [];
    private bool _folderPicked, _nameTouched, _settingName, _autoGet;
    private string _folder = "";
    private readonly ObservableCollection<PullItem> _items = [];
    private CancellationTokenSource? _run;
    private bool _closed;
    private int _lastClicked = -1;

    /// <summary>
    /// Opens the window for comic <paramref name="comicId"/> (its series page, its new chapters ticked), or for a new
    /// comic: the comic's own window when it has one, else a new one (up to five), else one not busy.
    /// <paramref name="getNew"/>: the new chapters are got as soon as the series page lists them.
    /// </summary>
    public static void Open(long? comicId, bool getNew = false)
    {
        var w = comicId is { } id ? Open_.FirstOrDefault(x => x._comicId == id) : null;
        if (w is { _run: not null })
        {
            w.Front();
            return; // busy with that comic: as it is
        }
        if (w is null && comicId is null) w = Open_.FirstOrDefault(x => x._run is null && x._comicId is null);
        if (w is null && Open_.Count >= MaxWindows)
        {
            w = Open_.FirstOrDefault(x => x._run is null);
            if (w is null)
            {
                ShellVM.Instance.Toast($"{MaxWindows} windows are getting chapters already: another can start once one of them is done (or stopped)", "info");
                Open_[0].Front();
                return;
            }
        }
        if (w is null)
        {
            w = new PullWindow();
            var last = Open_.LastOrDefault(x => x.IsLoaded);
            Open_.Add(w);
            w.Closed += (_, _) => Open_.Remove(w);
            if (App.Args.DevShot is not null)
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -32000;
                w.Top = 0;
                w.ShowActivated = false;
                w.ShowInTaskbar = false;
            }
            else if (last is not null)
            {
                // a little down and right of the last one, so both show
                var at = last.WindowState == WindowState.Normal ? new Rect(last.Left, last.Top, last.Width, last.Height) : last.RestoreBounds;
                var area = SystemParameters.WorkArea;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = at.Left + 36 + w.Width > area.Right ? area.Left + 24 : at.Left + 36;
                w.Top = at.Top + 36 + w.Height > area.Bottom ? area.Top + 24 : at.Top + 36;
            }
            w.Show();
        }
        w.Front();
        _ = w.Start(comicId, getNew);
    }

    /// <summary>The window opened last (dev screenshots).</summary>
    internal static PullWindow? Instance => Open_.LastOrDefault();

    /// <summary>Windows getting chapters right now.</summary>
    public static int Running => Open_.Count(w => w._run is not null);

    private void Front()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (App.Args.DevShot is null) Activate();
    }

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
        AdsBtn.IsChecked = PullLane.BlockAds;
        SetLanesChoice(LanesWanted);
        Closing += (_, _) => _run?.Cancel();
        Closed += (_, _) =>
        {
            _closed = true;
            foreach (var l in _extra) l.Dispose();
            _main?.Dispose();
        };
        UpdateButtons();
    }

    private static BasicMedia.Core.Library Lib => App.Lib;

    /// <summary>Where new comics' folders go: Documents\BasicMedia Comics, or the last place picked.</summary>
    private static string RootFolder => Prefs.Get("pull.root") is { Length: > 0 } r && Directory.Exists(r)
        ? r : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BasicMedia Comics");

    private async Task Start(long? comicId, bool getNew)
    {
        _comicId = comicId;
        _autoGet = getNew && comicId is not null;
        _items.Clear();
        _seriesUrl = null;
        _siteStatus = null;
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
        if (comic?.SourceUrl is { Length: > 0 } url)
        {
            Go(url);
            if (_autoGet) FoundText.Text = "Opening the series' page to get its new chapters…";
        }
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
        await Web.EnsureCoreWebView2Async(env, PrivateOptions(env));
        var core = Web.CoreWebView2;
        _main = await PullLane.AttachAsync(1, Web, env, main: true);
        core.NewWindowRequested += (_, e) =>
        {
            // no pop-ups: a link the user opens in a new tab on the same site opens here instead
            e.Handled = true;
            if (_run is null && e.IsUserInitiated && SameSite(e.Uri, core.Source)) core.Navigate(e.Uri);
        };
        core.SourceChanged += (_, _) =>
        {
            if (_main is not null && (_shown ?? _main) == _main) ShowAddress(_main);
            UpdateNav();
        };
        core.HistoryChanged += (_, _) => UpdateNav();
        core.NavigationCompleted += async (_, e) =>
        {
            UpdateNav();
            if (_run is not null || !e.IsSuccess) return;
            await Task.Delay(700); // lists that fill in after the page loads
            if (_run is null) await FindChaptersAsync(quiet: true);
        };
        _webReady = true;
    }

    /// <summary>A private page; all the private pages of the app's browser share one session while any is open.</summary>
    private static CoreWebView2ControllerOptions PrivateOptions(CoreWebView2Environment env)
    {
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        return options;
    }

    private static bool SameSite(string? a, string? b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && AdBlockList.SiteOf(x.Host) == AdBlockList.SiteOf(y.Host);

    private void Go(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return;
        if (!_webReady)
        {
            _ = GoWhenReadyAsync(t); // the browser is still starting: once it has
            return;
        }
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

    private async Task GoWhenReadyAsync(string text)
    {
        try { await EnsureWebAsync(); }
        catch (Exception e) when (e is COMException or InvalidOperationException or WebView2RuntimeNotFoundException) { return; } // Start says so
        if (_webReady && !_closed) Go(text);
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

    // ---- finding the chapters ---------------------------------------------------------------------------

    private void Find_Click(object sender, RoutedEventArgs e) => _ = FindChaptersAsync(quiet: false);

    /// <summary>Lists the chapter links of the page shown. A page with one or no chapter link (a chapter's own page) leaves the list as it is.</summary>
    private async Task FindChaptersAsync(bool quiet)
    {
        if (_run is not null || _main is null) return;
        SeriesPage.Scan? scan;
        try { scan = SeriesPage.Parse(await _main.Script(SeriesPage.Script)); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { scan = null; }
        if (scan is null) return;
        var found = scan.Chapters();
        if (found.Count < 2 && _items.Count > 0)
        {
            if (!quiet) FoundText.Text = "This page links to no chapter list; the list below is from the series' page.";
            return;
        }
        _seriesUrl = found.Count >= 2 ? scan.Url : null;
        _siteStatus = found.Count >= 2 ? scan.State : null;
        _coverUrl = scan.OgImage;
        _coverCandidates = scan.Covers ?? [];
        var known = _comicId is { } id ? Lib.Chapters.Known(id) : (Urls: new HashSet<string>(), Numbers: new HashSet<double>());
        // a chapter ticked (or unticked) by hand stays so when the list is found again, and one just got (or not) still says how it went
        var was = _items.GroupBy(i => ChapterLinks.Key(new Uri(i.Url))).ToDictionary(g => g.Key, g => g.First());
        _items.Clear();
        foreach (var c in found)
        {
            var key = ChapterLinks.Key(new Uri(c.Url));
            var isNew = SeriesPage.IsNew(c, known);
            var old = was.GetValueOrDefault(key);
            var state = old is { State: "saved" or "failed" } ? old.State : _comicId is null ? "" : isNew ? "new" : "have";
            _items.Add(new PullItem { Chapter = c, IsNew = isNew, Picked = old?.Picked ?? (_comicId is not null && isNew), State = state, Why = old?.Why ?? "" });
        }
        if (!_nameTouched && _comicId is null && found.Count >= 2) SetName(SeriesName(scan));
        var fresh = _items.Count(i => i.IsNew);
        FoundText.Text = found.Count == 0
            ? "No chapter links here. Open the series' page: the one that lists its chapters."
            : _comicId is null
                ? $"{found.Count} chapters. Tick the ones to get."
                : $"{found.Count} chapters, {fresh} of them new.";
        // the comic's own series page: that was a look for its new chapters (and at the state it gives)
        if (_comicId is { } cid && found.Count >= 2 && Lib.Catalogs.Get(cid) is { SourceUrl: { Length: > 0 } source } && SameSeries(source, scan.Url))
        {
            Lib.Catalogs.SetCheck(cid, fresh, null, scan.State);
            ChapterChecker.Notify(cid);
        }
        UpdateButtons();
        if (_autoGet && found.Count >= 2)
        {
            _autoGet = false;
            if (_items.Any(i => i.Picked) && GetBtn.IsEnabled) _ = RunAsync();
            else FoundText.Text = $"{found.Count} chapters, none of them new: nothing to get.";
        }
    }

    private static bool SameSeries(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && string.Equals(ChapterLinks.Key(x), ChapterLinks.Key(y), StringComparison.OrdinalIgnoreCase);

    /// <summary>A series' name from the page's title: its first part ("Name - Site" → "Name").</summary>
    private static string SeriesName(SeriesPage.Scan s)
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
            Ui.SetIcon(GetBtn, "");
        }
        else
        {
            GetBtn.Content = n == 0 ? "Get chapters" : n == 1 ? "Get 1 chapter" : $"Get {n} chapters";
            GetBtn.IsEnabled = n > 0 && SeriesBox.Text.Trim().Length > 0;
            Ui.SetIcon(GetBtn, Glyph.Download);
        }
        Address.IsEnabled = _run is null;
        List.IsEnabled = _run is null;
        LanesChoice.IsEnabled = _run is null;
        UpdateNav();
    }

    // ---- how many at once ---------------------------------------------------------------------------------

    /// <summary>Chapters got at once (1 to 4; 4 at first), as last picked.</summary>
    private static int LanesWanted
    {
        get => int.TryParse(Prefs.Get("pull.lanes"), out var n) ? Math.Clamp(n, 1, MaxLanes) : MaxLanes;
        set => Prefs.Set("pull.lanes", Math.Clamp(value, 1, MaxLanes).ToString());
    }

    private void SetLanesChoice(int n)
    {
        Lanes1.IsChecked = n == 1;
        Lanes2.IsChecked = n == 2;
        Lanes3.IsChecked = n == 3;
        Lanes4.IsChecked = n == 4;
    }

    private void Lanes_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && int.TryParse(t, out var n)) LanesWanted = n;
        SetLanesChoice(LanesWanted);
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
        var name = SeriesBox.Text.Trim();
        Title = name.Length > 0 ? $"{name} — Chapters from a web page" : "Chapters from a web page — BasicMedia";
        UpdateFolder();
        UpdateNote();
        UpdateButtons();
    }

    /// <summary>Comics are kept in the library (Settings › Storage): chapters are saved there, encrypted, not in a folder.</summary>
    private static bool InLibrary => Lib.Store.ComicsInStore;

    private void UpdateFolder()
    {
        if (InLibrary)
        {
            FolderText.Text = "The library, encrypted (open them with Export)";
            FolderText.ToolTip = "Comics are kept in BasicMedia's library (Settings › Storage): each chapter is saved there, encrypted. Export makes copies you can open anywhere.";
            FolderBtn.Visibility = Visibility.Collapsed;
            return;
        }
        FolderBtn.Visibility = Visibility.Visible;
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
        if (picked.Count == 0 || series.Length == 0 || _main is null || _run is not null) return;
        var profile = ShellVM.Instance.Profile?.Id ?? 0;
        var inLibrary = InLibrary;
        if (!inLibrary)
            try { Directory.CreateDirectory(_folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = $"That folder can't be made: {ex.Message}";
                return;
            }
        var comicId = _comicId ??= ComicTools.FindOrCreate(profile, series);
        var comic = Lib.Catalogs.Get(comicId);
        if (comic is null) return;
        if (_seriesUrl is not null)
        {
            Lib.Catalogs.Set(comicId, "source_url", _seriesUrl);
            Lib.Catalogs.SetCheck(comicId, _items.Count(i => i.IsNew), null, _siteStatus);
        }
        if (!inLibrary && string.IsNullOrEmpty(comic.ComicFolder)) Lib.Catalogs.Set(comicId, "comic_folder", _folder);
        SeriesBox.IsReadOnly = true;
        NewBtn.Visibility = Visibility.Visible;
        UpdateNote();
        var hadCover = !string.IsNullOrEmpty(comic.CoverPath) || CoverFromPage(comicId);

        _run = new CancellationTokenSource();
        var ct = _run.Token;
        _autoGet = false;
        UpdateButtons();
        Bar.Value = 0;
        Bar.Visibility = Visibility.Visible;
        OpenBtn.Visibility = Visibility.Collapsed;
        foreach (var i in picked) i.Why = "";
        var want = Math.Min(LanesWanted, picked.Count);
        if (want > 1) StatusText.Text = $"Opening {want} pages…";
        var lanes = await OpenLanesAsync(want);
        var n = lanes.Count;
        Log($"run: {picked.Count} chapters, {n} at once; ads {(PullLane.BlockAds ? "blocked" : "not blocked")}; browser {_env?.BrowserVersionString}");
        var others = _items.Select(i => ChapterLinks.Key(new Uri(i.Url))).ToHashSet();
        var queue = new Queue<PullItem>(picked);
        int saved = 0, failed = 0, streak = 0, done = 0;
        var stopped = false;
        var coverBusy = hadCover;
        string? final = null; // what the status line ends with, when not the summary

        void Overall()
        {
            if (n > 1) StatusText.Text = $"{done} of {picked.Count} done: {saved} saved{(failed > 0 ? $", {failed} failed" : "")} · {n} at once";
        }

        void Halt(string why)
        {
            final ??= why;
            stopped = true;
            _run?.Cancel();
        }

        // each lane takes the next ticked chapter until none is left
        async Task LaneAsync(PullLane lane)
        {
            try
            {
                while (!ct.IsCancellationRequested && queue.TryDequeue(out var item))
                {
                    var k = picked.IndexOf(item);
                    item.State = "…";
                    List.ScrollIntoView(item);
                    var head = $"{item.Label} · {k + 1} of {picked.Count}";
                    Action<string> say = n > 1 ? s => Say(lane, $"{item.Label}: {s}") : s => StatusText.Text = $"{head}: {s}";
                    if (n > 1) Say(lane, $"{item.Label}…");
                    else StatusText.Text = head;
                    PullLane.Outcome outcome;
                    try { outcome = await lane.CaptureAsync(item, comicId, series, inLibrary ? null : _folder, others, say, ct); }
                    finally { lane.Release(); }
                    Log($"lane {lane.Number}: chapter {k + 1} of {picked.Count} (number {ChapterNames.Format(item.Chapter.Number)}): " +
                        $"{(outcome.Saved ? "saved" : "not saved")}, {outcome.Note} | {outcome.Log}");
                    item.Why = outcome.Note;
                    done++;
                    if (outcome.Saved)
                    {
                        saved++;
                        streak = 0;
                        item.State = "saved";
                        item.Picked = false;
                        if (!coverBusy)
                        {
                            coverBusy = true; // one lane at a time
                            coverBusy = await ComicTools.CoverFromFirstPageAsync(comicId);
                        }
                        ReaderWindow.NotifyChanged(comicId);
                    }
                    else
                    {
                        failed++;
                        item.State = "failed";
                        if (n == 1) StatusText.Text = $"{item.Label}: {outcome.Note}";
                        if (outcome.Halt is { } halt) { Halt(halt); break; }
                        if (++streak >= 3)
                        {
                            Halt($"Three chapters in a row couldn't be saved (the last: {outcome.Note}). If the site asks you to do something " +
                                 "(sign in, confirm, pass a check), do it in the page, then try again. If its pictures don't show with ads blocked, untick Block ads.");
                            break;
                        }
                    }
                    Bar.Value = (double)done / picked.Count;
                    Overall();
                    if (n > 1) Say(lane, $"{item.Label}: {(outcome.Saved ? "saved" : "not saved")}");
                    if (queue.Count > 0) await Task.Delay(Pause, ct);
                }
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (Exception) when (_closed) { stopped = true; } // the browser went with the window
            catch (Exception ex)
            {
                App.Log(ex);
                Halt($"That stopped: {ex.Message}");
            }
        }

        try { await Task.WhenAll(lanes.Select(LaneAsync)); }
        finally
        {
            _run.Dispose();
            _run = null;
            CloseLanes();
            _main.Images.Clear();
            UpdateButtons();
        }
        foreach (var i in picked.Where(i => i.State == "…")) i.State = "";
        Lib.Catalogs.SetNewChapters(comicId, _items.Count(i => i.IsNew && i.State != "saved"));
        ChapterChecker.Notify(comicId);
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

    private static void Log(string line) => PullLane.Log(line);

    /// <summary>The cover from the series page: its og:image, else its largest portrait picture (as the browser received them).</summary>
    private bool CoverFromPage(long comicId)
    {
        if (_main is null) return false;
        foreach (var url in new[] { _coverUrl }.Concat(_coverCandidates))
        {
            if (url is null || _main.Images.Get(url) is not { } bytes || ComicTools.CoverJpeg(bytes) is not { } jpeg) continue;
            var img = Lib.Catalogs.AddImageBytes(comicId, jpeg.Jpeg, "cover.jpg", jpeg.W, jpeg.H);
            Lib.Catalogs.Set(comicId, "cover_path", img.Path);
            return true;
        }
        return false;
    }

    // ---- several at once: a page for each, full size, shown one at a time by its tab ---------------------------------

    /// <summary>
    /// The window's page and, for <paramref name="n"/> of 2 to 4, pages beside it (fewer if one can't start). They lie
    /// one over the other at full size, so each page lays out as it does alone and the pictures it asks for are the
    /// ones it would ask for alone; the tabs above bring one to the front. All are drawn all along.
    /// </summary>
    private async Task<List<PullLane>> OpenLanesAsync(int n)
    {
        var lanes = new List<PullLane> { _main! };
        _main!.InRun = true;
        for (var i = 2; i <= n && _env is not null && !_closed; i++)
        {
            var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White };
            LanesHost.Children.Add(web);
            try
            {
                await web.EnsureCoreWebView2Async(_env, PrivateOptions(_env));
                var lane = await PullLane.AttachAsync(i, web, _env, main: false);
                lane.InRun = true;
                web.CoreWebView2.SourceChanged += (_, _) => { if (_shown == lane) ShowAddress(lane); };
                _extra.Add(lane);
                lanes.Add(lane);
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or WebView2RuntimeNotFoundException)
            {
                App.Log(e);
                LanesHost.Children.Remove(web);
                web.Dispose();
                break;
            }
        }
        if (lanes.Count > 1)
        {
            foreach (var lane in lanes)
            {
                var text = new TextBlock { Text = $"{lane.Number}", TextTrimming = TextTrimming.CharacterEllipsis };
                var tab = new ToggleButton { Content = text, Margin = new Thickness(0, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
                tab.SetResourceReference(StyleProperty, "Chip");
                tab.ToolTip = "Show this page (answer a notice in it, say)";
                var l = lane;
                tab.Click += (_, _) => ShowLane(l, focus: true);
                lane.Caption = text;
                lane.WaitingChanged += () => OnWaiting(l);
                LaneTabs.Children.Add(tab);
                _tabs.Add((lane, tab));
            }
            LaneTabs.Columns = lanes.Count;
            LaneStrip.Visibility = Visibility.Visible;
            ShowLane(_main, focus: false);
        }
        return lanes;
    }

    private void CloseLanes()
    {
        _main!.InRun = false;
        _main.Release();
        foreach (var l in _extra)
        {
            l.InRun = false;
            l.Dispose();
            try { l.Web.Dispose(); }
            catch (Exception e) when (e is COMException or InvalidOperationException) { }
            LanesHost.Children.Remove(l.Web);
        }
        _extra.Clear();
        foreach (var (lane, _) in _tabs) lane.Caption = null;
        _tabs.Clear();
        LaneTabs.Children.Clear();
        LaneStrip.Visibility = Visibility.Collapsed;
        ShowLane(_main, focus: false);
    }

    private void ShowAddress(PullLane lane)
    {
        if (Address.IsKeyboardFocusWithin || lane.Web.CoreWebView2 is not { } core) return;
        Address.Text = core.Source == "about:blank" ? "" : core.Source;
    }

    /// <summary>A lane's line on its tab.</summary>
    private static void Say(PullLane lane, string text)
    {
        if (lane.Caption is { } c) c.Text = $"{lane.Number} · {text}";
    }

    /// <summary>Brings a lane's page to the front (its window over the others'), and ticks its tab.</summary>
    private void ShowLane(PullLane lane, bool focus)
    {
        if (lane.Web.Handle != IntPtr.Zero)
            SetWindowPos(lane.Web.Handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
        _shown = lane;
        ShowAddress(lane);
        foreach (var (l, tab) in _tabs)
        {
            tab.IsChecked = l == lane;
            if (l.Waiting) tab.SetResourceReference(ForegroundProperty, "B.Warn");
            else tab.ClearValue(ForegroundProperty);
        }
        if (focus) lane.Web.Focus();
    }

    /// <summary>A lane waits for the user (something covers its page): its tab says so, and its page comes to the front unless the one shown waits too.</summary>
    private void OnWaiting(PullLane lane)
    {
        var shown = _tabs.FirstOrDefault(t => t.Tab.IsChecked == true).Lane;
        ShowLane(lane.Waiting && shown is not { Waiting: true } ? lane : shown ?? lane, focus: false);
    }

    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    // ---- blocking ads -----------------------------------------------------------------------------------------

    /// <summary>Ads blocked or not, here; the page is loaded again to show the difference.</summary>
    private void Ads_Click(object sender, RoutedEventArgs e)
    {
        Prefs.Set("pull.adblock", AdsBtn.IsChecked == true);
        _main?.ApplyAdFilters();
        foreach (var l in _extra) l.ApplyAdFilters();
        if (_webReady && _run is null && Web.Visibility == Visibility.Visible && Web.CoreWebView2.Source is { } src && src != "about:blank") Web.CoreWebView2.Reload();
    }

    // ---- dev screenshots -------------------------------------------------------------------------------------

    internal void DevGo(string url) => Go(url);
    internal int DevFound => _items.Count;
    internal void DevPickAll() { foreach (var i in _items) i.Picked = true; UpdateButtons(); }
    internal Task DevRunAsync() => RunAsync();
    internal static void DevLanes(int n) => LanesWanted = n;
    internal bool DevRunning => _run is not null;
    internal string DevStatus => $"{FoundText.Text} | {StatusText.Text} | folder set: {!string.IsNullOrEmpty(_folder)}";
    internal IEnumerable<string> DevRows => _items.Select(i => $"{i.Label}: {i.State} ({i.Why})");
    internal long? DevComic => _comicId;

    /// <summary>The window as shown, with the page in front (each lane's page, with <paramref name="lane"/>).</summary>
    internal async Task<string> DevCaptureAsync(string file, int lane = 1)
    {
        if (!_webReady) return "fail pull: the web view did not start";
        var shown = _tabs.Count > 0 ? _tabs.FirstOrDefault(t => t.Lane.Number == lane).Lane ?? _main! : _main!;
        if (_tabs.Count > 0) ShowLane(shown, focus: false);
        using var page = new MemoryStream();
        if (shown.Web.Visibility == Visibility.Visible) await shown.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, page);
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
                var at = shown.Web.TranslatePoint(new Point(0, 0), root);
                dc.DrawImage(img, new Rect(at.X, at.Y, shown.Web.ActualWidth, shown.Web.ActualHeight));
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
