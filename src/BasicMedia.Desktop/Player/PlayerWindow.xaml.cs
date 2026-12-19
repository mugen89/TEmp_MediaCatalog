using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BasicMedia.Core.Comics;
using BasicMedia.Core.Data;
using BasicMedia.Core.Downloads;
using BasicMedia.Core.Playback;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// One reusable player window. Local files and streams play in an HTML5 video element on https://bm.local, fed by the
/// local stream server (resume, screenshots, keyboard); embeds load the provider's player; "page" mode loads the site
/// itself for custom players and, once its video plays, fills the window with that player. Ads, pop-ups and jumps to
/// other sites are blocked while the player shows web content. Downloads: the video's own (its ⋮ menu, Save video as,
/// the bar's Save) is saved by the app; a video, music or picture file a site's page offers is saved by this window's
/// browser (which stays, hidden, until it's done if the window is closed); any other file is stopped.
/// </summary>
public partial class PlayerWindow : Window
{
    private const int MaxDomainFilters = 4000; // above this, one catch-all filter and a lookup per request

    private static PlayerWindow? _instance;
    private readonly MediaServer _server = new();
    private CoreWebView2Environment? _env;
    private List<ClipVM> _queue = [];
    private int _index;
    private CatalogVM? _owner;
    private PlaybackPlan? _plan;
    private bool _ready;
    private bool _webReady;
    private Task? _init;
    private DateTime _lastSave = DateTime.MinValue;
    private double _lastT, _lastD;
    private bool _fullscreen;
    private FullscreenHelper? _fs;
    private int _loadSeq;
    private string? _note;

    // navigation guard: a navigation the app starts is "ours" (matched by its address; its redirects share its id),
    // and the sites it reached are "home"
    private string? _expectUri;
    private ulong _navId;
    private readonly HashSet<string> _homeSites = new(StringComparer.OrdinalIgnoreCase);
    private string? _embedSite;

    // ad blocking
    private readonly List<string> _adFilters = [];
    private int _blocked;
    private bool _blockedQueued;

    // site pages: fill the window with the video
    private string? _focusScript;
    private string? _focusScriptId;

    // the side panel: "queue" or "shots" (the clip's screenshots)
    private string _tab = Prefs.Pick("player.panel", "queue", "queue", "shots");
    private bool _painting;

    /// <summary>The player plays a run of clips (Ctrl+click, Add to the queue and Play next put clips into it).</summary>
    public static bool IsOpen => _instance is { IsVisible: true } w && w._queue.Count > 0;

    /// <summary>
    /// Puts clips into the playing run: at its end, or right after the clip playing (<paramref name="next"/>, which also
    /// moves up one already in it). Null when no player plays; else the clips added, how many moved up and the run's length.
    /// </summary>
    public static (List<ClipVM> Added, int Moved, int Total)? Enqueue(IReadOnlyList<ClipVM> clips, bool next) =>
        IsOpen ? _instance!.AddToQueue(clips, next) : null;

    /// <summary>Takes clips out of the playing run (the undo of <see cref="Enqueue"/>); the one playing stays.</summary>
    public static void Dequeue(IReadOnlyList<ClipVM> clips) => _instance?.RemoveFromQueue(clips);

    /// <summary>Play <paramref name="queue"/> from <paramref name="index"/>; <paramref name="at"/> (seconds) starts that clip there, not at its resume point.</summary>
    public static void Play(IReadOnlyList<ClipVM> queue, int index, CatalogVM? owner, double? at = null)
    {
        if (queue.Count == 0) return;
        if (_instance is null)
        {
            _instance = new PlayerWindow();
            _instance.Closed += (_, _) => _instance = null;
            if (App.Args.DevShot is not null)
            {
                // screenshot runs: off screen and silent
                _instance.WindowStartupLocation = WindowStartupLocation.Manual;
                _instance.Left = -32000;
                _instance.Top = 0;
                _instance.Width = 1280;
                _instance.Height = 760;
                _instance.ShowActivated = false;
                _instance.ShowInTaskbar = false;
            }
            _instance.Show();
        }
        if (!_instance.IsVisible) _instance.Wake(); // kept, hidden, while a page's download finished
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.LoadQueue(queue, index, owner, at);
    }

    public PlayerWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) =>
        {
            if (_fullscreen) return;
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
            MaxBtn.Content = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        };
        PreviewKeyDown += (_, e) => { if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        Closing += (_, e) =>
        {
            SaveProgress(force: true);
            if (App.Quitting || !DownloadsVM.Instance.HasPageSaves(this)) return;
            // a site's file is still being saved by this window's browser: the window goes, its browser stays until it's done
            e.Cancel = true;
            GoQuiet();
        };
        SignInWindow.Finished += OnSignInFinished;
        KeyMap.Changed += OnKeysChanged;
        DownloadsVM.Instance.PageSaveEnded += OnPageSaveEnded;
        ClipActions.Edited += OnClipEdited;
        Shots.Seek += SeekTo;
        Shots.Changed += c => _owner?.ClipChanged(c.Id);
        Closed += (_, _) =>
        {
            Cropper.Cancel();
            AdBlocker.Changed -= OnBlockListChanged;
            SignInWindow.Finished -= OnSignInFinished;
            KeyMap.Changed -= OnKeysChanged;
            DownloadsVM.Instance.PageSaveEnded -= OnPageSaveEnded;
            ClipActions.Edited -= OnClipEdited;
            _server.Dispose();
        };
    }

    /// <summary>A clip of the run was renamed or rated elsewhere (a page's menu, the grid): show it.</summary>
    private void OnClipEdited(ClipVM c)
    {
        if (!_queue.Contains(c)) return;
        if (ReferenceEquals(c, Current))
        {
            TitleText.Text = c.Title;
            Title = $"{c.Title} — BasicMedia";
            Stars.Value = c.Rating;
        }
        if (QueuePanel.IsVisible && QueuePane.IsVisible) FillQueue(scroll: false);
    }

    /// <summary>Hidden while a page's download finishes: silent, and off the screen and taskbar.</summary>
    private void GoQuiet()
    {
        Cropper.Cancel();
        DlBtn.Close();
        if (_fullscreen) SetFullscreen(false);
        try { if (_webReady) Web.CoreWebView2.IsMuted = true; } catch { }
        Hide();
    }

    /// <summary>Back from <see cref="GoQuiet"/>: played again.</summary>
    private void Wake()
    {
        try { if (_webReady) Web.CoreWebView2.IsMuted = App.Args.DevShot is not null; } catch { }
        Show();
    }

    private void OnPageSaveEnded(Window owner)
    {
        // the last page download of a window kept only for it: now it can close
        if (ReferenceEquals(owner, this) && !IsVisible && !DownloadsVM.Instance.HasPageSaves(this)) Close();
    }

    /// <summary>
    /// A download in the player. The video's own (its ⋮ menu's Download, Save video as) is saved by the app from where
    /// it comes from: the file, or the stream with the headers its host wants. A video, music or picture file a site's
    /// page offers is saved by the browser and followed in Downloads; anything else (programs, archives) is stopped.
    /// </summary>
    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true; // the app's Downloads list shows it, not the browser's
        var op = e.DownloadOperation;
        var chosen = Picked(e.ResultFilePath);
        if (_server.SourceOf(op.Uri) is { } src)
        {
            e.Cancel = true;
            DownloadsVM.Instance.SaveSource(Current, src, chosen, _plan, this);
            return;
        }
        if (!SaveFiles.IsMedia(op.MimeType, e.ResultFilePath))
        {
            e.Cancel = true;
            Note($"stopped a download that isn't a video, music or a picture ({Path.GetFileName(e.ResultFilePath)})");
            return;
        }
        try
        {
            if (chosen is null)
            {
                var folder = DownloadsVM.Folder;
                Directory.CreateDirectory(folder);
                e.ResultFilePath = UniqueFile(folder, Path.GetFileName(e.ResultFilePath));
            }
            DownloadsVM.Instance.TrackPage(op, e.ResultFilePath, this);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            e.Cancel = true;
            Note($"couldn't save the page's download: {ex.Message}");
        }
    }

    /// <summary>The place picked in a Save as box, or null when the browser chose its own folder.</summary>
    private string? Picked(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            var own = Web.CoreWebView2.Profile.DefaultDownloadFolderPath;
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(own)) return null;
            return string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(own).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? null : path;
        }
        catch { return null; }
    }

    /// <summary>"name.mp4", else "name (2).mp4"…: a file name not in <paramref name="folder"/> yet.</summary>
    private static string UniqueFile(string folder, string name)
    {
        var safe = CbzWriter.SafeName(Path.GetFileNameWithoutExtension(name), 120);
        var ext = Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(folder, (i == 1 ? safe : $"{safe} ({i})") + ext);
            if (!File.Exists(p) && !DownloadsVM.Instance.Items.Any(d => d.IsRunning && string.Equals(d.Path ?? "", p, StringComparison.OrdinalIgnoreCase))) return p;
        }
    }

    /// <summary>Save shows for a web clip that isn't on this PC yet (a saved one plays from here, as a local file).</summary>
    private void UpdateSaveBtn()
    {
        var clip = Current;
        var can = clip is { IsWeb: true } && _plan is { Kind: not (PlayKind.LocalFile or PlayKind.External or PlayKind.Unavailable) }
                  && !(clip.Clip.WDownload is { Length: > 0 } saved && File.Exists(saved));
        SaveBtn.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        if (!can) return;
        var plain = _plan is { Kind: PlayKind.DirectStream } p && !p.Resolver.Contains("HLS", StringComparison.Ordinal) && !SaveFiles.IsPlaylist(p.Target);
        SaveBtn.ToolTip = plain || App.Tools.YtDlp is not null
            ? "Save this video on this PC (it then plays from there; Downloads shows how it's going)"
            : "Save this video on this PC: this one needs yt-dlp (Settings › Playback › Tools)";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { IsWeb: true } clip) DownloadsVM.Instance.SaveClip(clip, _plan, this);
    }

    /// <summary>After a sign-in, try the current video again: YouTube may play it now.</summary>
    private void OnSignInFinished()
    {
        if (_plan is { Kind: PlayKind.Embed or PlayKind.Page } && Current is not null) _ = LoadCurrent();
    }

    private Task EnsureWebAsync() => _init ??= InitWebAsync();

    private async Task InitWebAsync()
    {
        var env = await WebEnv.GetAsync(); // the profile the sign-in window shares
        _env = env;
        await Web.EnsureCoreWebView2Async(env);
        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        if (App.Args.DevShot is not null) core.IsMuted = true;
        core.AddWebResourceRequestedFilter($"{MediaServer.Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        ApplyAdFilters();
        AdBlocker.Changed += OnBlockListChanged;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // never a new window: no pop-ups or pop-unders from embeds and sites
            if (e.IsUserInitiated && WebEnv.IsSignIn(e.Uri))
            {
                SignInWindow.Open(e.Uri, this); // an embed's "Sign in" link: Google's page, in the app's own profile
                return;
            }
            if (_plan?.Kind == PlayKind.Page && e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)
                && u.Scheme is "http" or "https" && _homeSites.Contains(AdBlockList.SiteOf(u.Host)))
            {
                core.Navigate(e.Uri); // the site's own link that asked for a new tab (a related video): open it here
                return;
            }
            if (_plan?.Kind == PlayKind.Embed && e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var w)
                && w.Scheme is "http" or "https" && AdBlockList.SiteOf(w.Host) == _embedSite)
            {
                _ = ShowSitePage(e.Uri); // the embed's "Watch on YouTube" (or a related video): that page, here
                return;
            }
            if (AdBlocker.Enabled) CountBlocked();
        };
        core.NavigationStarting += OnNavigationStarting;
        core.DownloadStarting += OnDownloadStarting;
        core.PermissionRequested += OnPermissionRequested;
        core.WebMessageReceived += OnMessage;
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);
        Web.PreviewKeyDown += (_, e) => { if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        _webReady = true;
        _ = RefreshListsAsync();
    }

    private static async Task RefreshListsAsync()
    {
        try { if (AdBlocker.ListUrls().Count > 0) await AdBlocker.UpdateListsAsync(force: false); }
        catch (Exception e) { App.Log(e); }
    }

    private async Task LoadQueue(IReadOnlyList<ClipVM> queue, int index, CatalogVM? owner, double? at = null)
    {
        SaveProgress(force: true);
        Cropper.Cancel();
        _queue = queue.ToList();
        _index = Math.Clamp(index, 0, _queue.Count - 1);
        QueueSearch.Text = ""; // a new run: the last one's search would hide its clips
        _owner = owner;
        _startAt = at is > 0 ? at : null;
        await LoadCurrent();
    }

    /// <summary>Where the next load starts (seconds), once: playing from a screenshot.</summary>
    private double? _startAt;

    private ClipVM? Current => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;

    private async Task LoadCurrent()
    {
        var clip = Current;
        if (clip is null) return;
        var at = _startAt;
        _startAt = null;
        var seq = ++_loadSeq;
        _lastT = 0; _lastD = 0;
        _note = null;
        _blocked = 0;
        UpdateBlocked();
        EndRename(save: false);
        TitleText.Text = clip.Title;
        Title = $"{clip.Title} — BasicMedia";
        WatchedBtn.IsChecked = clip.Watched;
        FavBtn.IsChecked = clip.Favorite;
        var own = ClipActions.CanEdit(clip); // rating, name and screenshots belong to catalog clips
        Stars.Value = clip.Rating;
        Stars.Visibility = RenameBtn.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
        PrevBtn.IsEnabled = _index > 0;
        NextBtn.IsEnabled = _index < _queue.Count - 1;
        UpdateQueue(scroll: true);
        FocusBtn.Visibility = Visibility.Collapsed;
        SaveBtn.Visibility = Visibility.Collapsed;
        SubText.Text = Sub(clip, "resolving…");

        try
        {
            await EnsureWebAsync();
            var web = clip.Clip.WebItemId is long wid ? App.Lib.Web.Get(wid) : null;
            var plan = await App.Playback.ResolveAsync(PlayRequest.ForClip(clip.Clip, web));
            if (seq != _loadSeq) return;
            if (clip.Id > 0) App.Lib.Clips.Open(clip.Id);
            await Present(clip, plan, at);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The WebView2 runtime is missing", "Install Microsoft Edge WebView2 Runtime to play inside the app. Opening externally instead.", canExternal: true);
            OpenExternal(clip.Location);
        }
        catch (Exception e)
        {
            App.Log(e);
            ShowMessage("Playback failed", e.Message, canExternal: true);
        }
    }

    private async Task Present(ClipVM clip, PlaybackPlan plan, double? at = null)
    {
        _plan = plan;
        UpdateSub();
        _embedSite = plan.Kind == PlayKind.Embed && Uri.TryCreate(plan.Target, UriKind.Absolute, out var eu) && eu.Host.Length > 0 ? AdBlockList.SiteOf(eu.Host) : null;
        await SetFocusScript(plan.Kind == PlayKind.Page);
        FocusBtn.Visibility = plan.Kind == PlayKind.Page ? Visibility.Visible : Visibility.Collapsed;
        FocusBtn.IsChecked = false;
        var web = clip.Clip.IsWeb;

        switch (plan.Kind)
        {
            case PlayKind.LocalFile:
                await ShowPage(new { type = "load", mode = "video", src = _server.RegisterFile(plan.Target!), start = clip.Progress, at, title = clip.Title, cors = true, web });
                break;
            case PlayKind.DirectStream:
                // Always through the local proxy: it streams with the headers the host wants, rewrites HLS playlists,
                // and lets the page read frames for screenshots.
                await ShowPage(new { type = "load", mode = "video", src = _server.RegisterProxy(plan.Target!, plan.Headers), start = clip.Progress, at, title = clip.Title, cors = true, web });
                break;
            case PlayKind.Embed when plan.Html is not null:
                await ShowPage(new { type = "load", mode = "html", html = plan.Html, title = clip.Title });
                break;
            case PlayKind.Embed:
                await ShowPage(new { type = "load", mode = "embed", src = plan.Target, title = clip.Title, start = clip.Progress, at });
                break;
            case PlayKind.Page:
                ShowWeb();
                NavigateOwn(plan.Target!);
                break;
            case PlayKind.External:
                ShowMessage("Opened outside the app", plan.Note ?? "This item opens in your browser or system player.", canExternal: true);
                OpenExternal(plan.Target);
                break;
            default:
                ShowMessage("Can't play this item", plan.Note ?? "Nothing to play.", canExternal: false);
                break;
        }
        UpdateSaveBtn();
    }

    /// <summary>
    /// The stream or embed did not play (or the embed's own link asked for the site): show the link's own page
    /// (or <paramref name="uri"/>, a page on the same site) in the player instead.
    /// </summary>
    private async Task ShowSitePage(string? uri = null)
    {
        if (Current is not { } clip || clip.Clip.LinkUrl is not { } link || !PlaybackService.IsHttp(link)) return;
        PlaybackService.Forget(link); // a stale stream address should not come back from the cache next time
        var target = uri is not null && PlaybackService.IsHttp(uri) ? uri : link;
        await Present(clip, new PlaybackPlan(PlayKind.Page, target, "page") { Note = _plan?.Kind == PlayKind.Embed ? "the site's page" : "the stream did not play" });
    }

    private void UpdateSub()
    {
        if (Current is not { } clip || _plan is not { } plan) return;
        var how = Describe(plan);
        if (plan.Note is { } n) how += " · " + n;
        if (_note is { } note) how += " · " + note;
        SubText.Text = Sub(clip, how);
    }

    private void Note(string text)
    {
        _note = text;
        UpdateSub();
    }

    private string Sub(ClipVM clip, string how)
    {
        var where = clip.CatalogName ?? _owner?.Name;
        return $"{_index + 1} / {_queue.Count}{(where is null ? "" : " · " + where)} · {how}";
    }

    private static string Describe(PlaybackPlan p) => p.Kind switch
    {
        PlayKind.LocalFile => p.Resolver == "downloaded" ? "downloaded copy" : "local file",
        PlayKind.DirectStream => $"direct stream ({p.Resolver})",
        PlayKind.Embed => p.Resolver,
        PlayKind.Page => "site page",
        PlayKind.External => "external",
        _ => "unavailable",
    };

    private object? _pending;

    private async Task ShowPage(object load)
    {
        // The user's player keys travel with every load (Settings › Keyboard).
        var node = JsonSerializer.SerializeToNode(load)!.AsObject();
        node["keys"] = JsonSerializer.SerializeToNode(KeyMap.PlayerPageMap());
        load = node;
        ShowWeb();
        var core = Web.CoreWebView2;
        if (_ready && core.Source.StartsWith(MediaServer.Origin))
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(load));
            return;
        }
        _pending = load;
        NavigateOwn($"{MediaServer.Origin}/player.html");
        await Task.CompletedTask;
    }

    private void ShowWeb()
    {
        Message.Visibility = Visibility.Collapsed;
        Web.Visibility = Visibility.Visible;
    }

    private void ShowMessage(string title, string text, bool canExternal)
    {
        if (_webReady && _ready) Web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"stop\"}");
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessageExternal.Visibility = canExternal ? Visibility.Visible : Visibility.Collapsed;
        Web.Visibility = Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
        var type = m.ValueKind == JsonValueKind.Object && m.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "focus") // from a site page's focus script (any origin): only updates the button
        {
            FocusBtn.IsChecked = m.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True;
            return;
        }
        if (!e.Source.StartsWith(MediaServer.Origin)) return; // only our own page may control the app
        switch (type)
        {
            case "ready":
                _ready = true;
                if (_pending is not null) { Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(_pending)); _pending = null; }
                break;
            case "meta":
                if (m.TryGetProperty("d", out var md) && md.ValueKind == JsonValueKind.Number) _lastD = md.GetDouble();
                SaveDuration();
                break;
            case "time":
                _lastT = m.GetProperty("t").GetDouble();
                _lastD = m.GetProperty("d").GetDouble();
                SaveProgress(force: m.TryGetProperty("paused", out var p) && p.GetBoolean());
                break;
            case "ended": OnEnded(); break;
            case "next": Step(1); break;
            case "prev": Step(-1); break;
            case "watched": ToggleWatched(); break;
            case "fullscreen": SetFullscreen(!_fullscreen); break;
            case "escape": if (_fullscreen) SetFullscreen(false); break;
            case "external": External_Click(this, new RoutedEventArgs()); break;
            case "page": _ = ShowSitePage(); break;
            case "signin": SignInWindow.Open(null, this); break;
            case "embed-error":
                Note(m.TryGetProperty("text", out var et) ? et.GetString() ?? "the embed refused to play" : "the embed refused to play");
                break;
            case "shot":
                SaveShot(m.GetProperty("data").GetString(), m.TryGetProperty("t", out var st) ? st.GetDouble() : 0, Playing(m));
                break;
            case "shot-native": _ = NativeShot(Playing(m)); break;
        }
    }

    // ---- blocking ----------------------------------------------------------------------------

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (uri.StartsWith(MediaServer.Origin + "/", StringComparison.Ordinal)) { _server.Handle(_env!, e); return; }
        if (!AdBlocker.Enabled || _server.IsStream(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return;
        if (AdBlocker.List.Match(u.Host) is not { } hit) return;
        // A list may name a whole site: never block the site the user opened (or its embed player), only third parties on it.
        var site = AdBlockList.SiteOf(u.Host);
        if (hit == AdBlockList.SiteOf(hit) && (_homeSites.Contains(site) || site == _embedSite)) return;
        e.Response = e.ResourceContext == CoreWebView2WebResourceContext.Script
            ? _env!.CreateWebResourceResponse(null, 200, "OK", "Content-Type: application/javascript") // an empty script: no load error for pages to react to
            : _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
        CountBlocked();
    }

    private void ApplyAdFilters()
    {
        if (_env is null) return;
        var core = Web.CoreWebView2;
        foreach (var f in _adFilters)
            core.RemoveWebResourceRequestedFilter(f, CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        _adFilters.Clear();
        if (!AdBlocker.Enabled) return;
        var list = AdBlocker.List;
        // Per-domain filters keep every other request away from this (UI) thread; a huge list uses one catch-all filter.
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

    private void NavigateOwn(string uri)
    {
        _expectUri = uri;
        Web.CoreWebView2.Navigate(uri);
    }

    /// <summary>Same scheme, host and port: a page's own redirect racing ours to the same host is harmless either way.</summary>
    private static bool SameServer(string? a, Uri? b) =>
        a is not null && b is not null && Uri.TryCreate(a, UriKind.Absolute, out var x)
        && x.Scheme == b.Scheme && x.Port == b.Port && string.Equals(x.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;
        Uri.TryCreate(uri, UriKind.Absolute, out var u);
        if (SameServer(_expectUri, u))
        {
            _expectUri = null;
            _navId = e.NavigationId;
            _homeSites.Clear();
        }
        var ours = e.NavigationId == _navId;
        if (ours && u is { Host.Length: > 0 }) _homeSites.Add(AdBlockList.SiteOf(u.Host)); // where our page (and its redirects) went
        // Someone else moving the whole view: a site's own links are fine on a site page; a jump elsewhere is an ad.
        var allowed = ours || !AdBlocker.Enabled
            || (_plan?.Kind == PlayKind.Page && u is { Scheme: "http" or "https" } && _homeSites.Contains(AdBlockList.SiteOf(u.Host)));
        if (!allowed)
        {
            e.Cancel = true;
            CountBlocked();
            Note($"stopped a jump to {u?.Host ?? "another page"}");
            return;
        }
        if (!uri.StartsWith(MediaServer.Origin)) _ready = false;
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // Sites in the player have no business asking for these; deny without a prompt.
        if (e.PermissionKind is CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.Geolocation
            or CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.ClipboardRead
            or CoreWebView2PermissionKind.MultipleAutomaticDownloads or CoreWebView2PermissionKind.OtherSensors
            or CoreWebView2PermissionKind.MidiSystemExclusiveMessages or CoreWebView2PermissionKind.WindowManagement
            or CoreWebView2PermissionKind.LocalFonts or CoreWebView2PermissionKind.FileReadWrite)
            e.State = CoreWebView2PermissionState.Deny;
    }

    private void CountBlocked()
    {
        _blocked++;
        if (_blockedQueued) return;
        _blockedQueued = true; // one UI update per burst
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _blockedQueued = false; UpdateBlocked(); });
    }

    private void UpdateBlocked()
    {
        BlockedBadge.Visibility = _blocked > 0 ? Visibility.Visible : Visibility.Collapsed;
        BlockedText.Text = _blocked.ToString("N0");
    }

    // ---- site pages: focus the video ---------------------------------------------------------

    private async Task SetFocusScript(bool page)
    {
        var core = Web.CoreWebView2;
        if (_focusScriptId is { } id) { core.RemoveScriptToExecuteOnDocumentCreated(id); _focusScriptId = null; }
        if (!page) return;
        _focusScript ??= MediaServer.Resource("focus.js");
        var auto = App.Lib.Settings.Get("player.focusVideo") != "false";
        _focusScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(_focusScript.Replace("/*AUTO*/true", auto ? "true" : "false"));
    }

    private async void Focus_Click(object sender, RoutedEventArgs e)
    {
        if (!_webReady || _plan?.Kind != PlayKind.Page) { FocusBtn.IsChecked = false; return; }
        try
        {
            var r = await Web.CoreWebView2.ExecuteScriptAsync("window.__bmFocus ? window.__bmFocus.toggle() : null");
            FocusBtn.IsChecked = r == "true";
            if (r == "null") Note("no video on the page yet — start it, then try again");
        }
        catch (Exception ex) { App.Log(ex); }
    }

    // ---- progress / watched ------------------------------------------------------------------

    private void SaveDuration()
    {
        if (Current is not { Id: > 0 } c || _lastD <= 0 || c.Clip.Duration > 0) return;
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Duration = _lastD });
        c.Clip.Duration = _lastD;
    }

    private void SaveProgress(bool force)
    {
        if (Current is not { Id: > 0 } c || _lastD <= 0) return;
        if (!force && DateTime.UtcNow - _lastSave < TimeSpan.FromSeconds(8)) return;
        _lastSave = DateTime.UtcNow;
        var frac = Math.Clamp(_lastT / _lastD, 0, 1);
        if (frac >= 0.97) { MarkWatched(c, true); return; }
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Progress = frac });
        c.Progress = frac;
        _owner?.ClipChanged(c.Id);
    }

    private void MarkWatched(ClipVM c, bool watched)
    {
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Watched = watched, Progress = 0 });
        c.Watched = watched;
        c.Progress = 0;
        WatchedBtn.IsChecked = watched;
        _owner?.ClipChanged(c.Id);
    }

    private void OnEnded()
    {
        if (Current is { Id: > 0 } c) MarkWatched(c, true);
        if (App.Lib.Settings.Get("player.autoNext") != "false" && _index < _queue.Count - 1) Step(1);
    }

    private void ToggleWatched()
    {
        if (Current is not { Id: > 0 } c) return;
        MarkWatched(c, !c.Watched);
        Toast(c.Watched ? "Marked as watched" : "Marked as not watched");
    }

    private void Step(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _queue.Count) return;
        Cropper.Cancel();
        SaveProgress(force: true);
        _index = next;
        _ = LoadCurrent();
    }

    // ---- screenshots ------------------------------------------------------------------------

    private static bool Playing(JsonElement m) => m.TryGetProperty("playing", out var p) && p.ValueKind == JsonValueKind.True;

    /// <summary>A frame the page read from a local video (its own pixels, PNG); the page paused it.</summary>
    private void SaveShot(string? dataUrl, double t, bool playing)
    {
        var comma = dataUrl?.IndexOf(',') ?? -1;
        if (Current is not { Id: > 0 } c || dataUrl is null || comma < 0)
        {
            Toast("Screenshots are saved for catalog clips only");
            Resume(playing);
            return;
        }
        _ = CropAndSave(c, Convert.FromBase64String(dataUrl[(comma + 1)..]), t, playing);
    }

    /// <summary>Embeds and site pages are cross-origin: capture what the view shows instead.</summary>
    private async Task NativeShot(bool playing)
    {
        if (Current is not { Id: > 0 } c || !_webReady)
        {
            Toast("Screenshots are saved for catalog clips only");
            Resume(playing);
            return;
        }
        using var ms = new MemoryStream();
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        await CropAndSave(c, ms.ToArray(), _lastT, playing);
    }

    /// <summary>
    /// The crop step (<see cref="ShotCropper"/>), then the kept area is saved on the clip as a JPEG (encrypted, like every
    /// picture). Playback goes on afterwards if it was playing.
    /// </summary>
    private async Task CropAndSave(ClipVM clip, byte[] frame, double t, bool playing)
    {
        if (Cropper.IsOpen) return; // one at a time (the open one resumes playback when it closes)
        BitmapSource bmp;
        try { bmp = BitmapFrame.Create(new MemoryStream(frame), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); }
        catch (Exception e)
        {
            App.Log(e);
            Toast("Could not read the screenshot");
            Resume(playing);
            return;
        }
        Web.Visibility = Visibility.Hidden;
        Int32Rect? keep;
        try { keep = await Cropper.RunAsync(bmp); }
        finally { Web.Visibility = Visibility.Visible; }
        if (keep is { Width: > 0, Height: > 0 } r)
        {
            try
            {
                var whole = r.X == 0 && r.Y == 0 && r.Width == bmp.PixelWidth && r.Height == bmp.PixelHeight;
                BitmapSource part = whole ? bmp : new CroppedBitmap(bmp, r);
                var enc = new JpegBitmapEncoder { QualityLevel = 92 };
                enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(part, PixelFormats.Bgr24, null, 0)));
                using var outMs = new MemoryStream();
                enc.Save(outMs);
                var jpeg = outMs.ToArray();
                await Task.Run(() => App.Lib.Clips.AddScreenshot(clip.Id, jpeg, t));
                ClipActions.Refresh(clip, _owner); // its count, on the page it came from too
                if (ReferenceEquals(Shots.Item, clip)) _ = Shots.ReloadAsync();
                Toast(whole ? "Screenshot saved" : $"Screenshot saved ({r.Width} × {r.Height})");
            }
            catch (Exception e)
            {
                App.Log(e);
                Toast($"Could not save the screenshot: {e.Message}");
            }
        }
        Resume(playing);
        Web.Focus();
    }

    private void Resume(bool playing)
    {
        if (playing && _webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin))
            Web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"resume\"}");
    }

    /// <summary>A note in the player's own page only (the main window says it already).</summary>
    private void PageToast(string text)
    {
        if (_webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin))
            Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "toast", text }));
    }

    private void Toast(string text)
    {
        if (_webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin))
            Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "toast", text }));
        else ShellVM.Instance?.Toast(text);
    }

    // ---- window ----------------------------------------------------------------------------

    private bool HandleKey(Key key, ModifierKeys mods)
    {
        if (Cropper.IsOpen) return Cropper.HandleKey(key) || key is not (Key.Tab or Key.Space); // the crop step has the keys
        if (key == Key.Escape && _fullscreen) { SetFullscreen(false); return true; }
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox && IsTextKey(key, mods)) return false; // typing: a search, a name
        var g = KeyMap.Gesture(key, mods);
        if (g is null) return false;
        if (g == KeyMap.Get("pw.fullscreen")) { SetFullscreen(!_fullscreen); return true; }
        if (g == KeyMap.Get("pw.next")) { Step(1); return true; }
        if (g == KeyMap.Get("pw.prev")) { Step(-1); return true; }
        if (g == KeyMap.Get("pw.shot")) { Shot_Click(this, new RoutedEventArgs()); return true; }
        if (g == KeyMap.Get("pw.watched")) { ToggleWatched(); return true; }
        if (g == KeyMap.Get("pw.queue") && _queue.Count > 1) { ToggleQueue(); return true; }
        if (g == KeyMap.Get("pw.shots") && Current is { Id: > 0 }) { ToggleShots(); return true; }
        if (g == KeyMap.Get("pw.rename") && !_fullscreen) { BeginRename(); return true; }
        return false;
    }

    /// <summary>A key a text box uses itself: letters and the like, and Ctrl with arrows, editing or the clipboard.</summary>
    private static bool IsTextKey(Key key, ModifierKeys mods) =>
        (mods & ~ModifierKeys.Shift) == ModifierKeys.None
            ? key is not (>= Key.F1 and <= Key.F24)
            : mods.HasFlag(ModifierKeys.Control) && key is Key.Left or Key.Right or Key.Home or Key.End or Key.Back or Key.Delete
                                                      or Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y;

    private void OnKeysChanged(object? sender, EventArgs e)
    {
        if (_webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin))
            Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "keys", map = KeyMap.PlayerPageMap() }));
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            BarRow.Height = new GridLength(0);
            Bar.Visibility = Visibility.Collapsed;
            if (QueuePanel.IsKeyboardFocusWithin) Web.Focus();
            QueuePanel.Visibility = Visibility.Collapsed; // the video alone; the queue comes back after
            Root.BorderThickness = new Thickness(0);
            (_fs ??= new FullscreenHelper(this)).Enter();
        }
        else
        {
            BarRow.Height = new GridLength(46);
            Bar.Visibility = Visibility.Visible;
            _fs?.Exit();
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
            if (_webReady && Web.CoreWebView2.ContainsFullScreenElement)
                _ = Web.CoreWebView2.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
            UpdateQueue(scroll: true);
        }
    }

    // ---- the queue: every clip of this run, like a media player's playlist; a click plays one ----------

    /// <summary>A row of the queue panel.</summary>
    public sealed record QueueItem(ClipVM Clip, int Index, string Sub, bool IsCurrent)
    {
        public string Number => (Index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// The side panel shows unless it was hidden (remembered as <c>player.queue</c>) or in fullscreen: the queue for a
    /// run of two clips or more, the screenshots of a catalog clip (the tab last chosen, <c>player.panel</c>).
    /// </summary>
    private void UpdateQueue(bool scroll = false)
    {
        var many = _queue.Count > 1;
        var shotsOk = Current is { Id: > 0 };
        QueueBtn.Visibility = many ? Visibility.Visible : Visibility.Collapsed;
        ShotsBtn.Visibility = shotsOk ? Visibility.Visible : Visibility.Collapsed;
        var tab = _tab == "shots" && shotsOk ? "shots" : "queue";
        var show = !_fullscreen && Prefs.Flag("player.queue", true) && (tab == "shots" || many);
        _painting = true;
        try
        {
            QueuePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            QueueBtn.IsChecked = show && tab == "queue";
            ShotsBtn.IsChecked = show && tab == "shots";
            QueueTab.IsChecked = tab == "queue";
            ShotsTab.IsChecked = tab == "shots";
            ShotsTab.IsEnabled = shotsOk;
            QueuePane.Visibility = tab == "queue" ? Visibility.Visible : Visibility.Collapsed;
            Shots.Visibility = tab == "shots" ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _painting = false; }
        if (!show) return;
        if (tab == "queue") FillQueue(scroll);
        else Shots.Item = Current;
    }

    private void FillQueue(bool scroll)
    {
        var q = QueueSearch.Text.Trim();
        var several = _queue.Select(x => x.CatalogName).Distinct().Skip(1).Any();
        var items = _queue.Select((c, i) => new QueueItem(c, i, QueueSub(c, several), i == _index))
            .Where(x => q.Length == 0 || x.Clip.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                        || (x.Clip.CatalogName?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false))
            .ToList();
        QueueList.ItemsSource = items;
        QueueEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueHint.Text = $"{_index + 1:N0} of {_queue.Count:N0}";
        if (scroll && items.FirstOrDefault(x => x.IsCurrent) is { } now)
        {
            QueueList.SelectedItem = now;
            QueueList.ScrollIntoView(now);
        }
    }

    /// <summary>A queue row's second line: how far it was watched, and its catalog when the run spans several.</summary>
    private static string QueueSub(ClipVM c, bool several) =>
        string.Join(" · ", new[] { c.StatusText, several ? c.CatalogName : null }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Shows the panel on <paramref name="tab"/>, or hides it when it shows that tab already.</summary>
    private void TogglePanel(string tab)
    {
        var showing = QueuePanel.Visibility == Visibility.Visible && (tab == "shots" ? Shots.IsVisible : QueuePane.IsVisible);
        if (showing) Prefs.Set("player.queue", false);
        else
        {
            _tab = tab;
            Prefs.Set(("player.queue", "true"), ("player.panel", tab));
        }
        UpdateQueue(scroll: true);
        if (QueuePanel.Visibility != Visibility.Visible) Web.Focus();
        else if (tab == "queue") QueueList.Focus();
    }

    private void ToggleQueue() => TogglePanel("queue");
    private void ToggleShots() => TogglePanel("shots");

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_painting) return;
        _tab = ReferenceEquals(sender, ShotsTab) ? "shots" : "queue";
        Prefs.Set("player.panel", _tab);
        UpdateQueue(scroll: true);
    }

    /// <summary>Play the queue's clip at <paramref name="index"/> (the one playing now keeps its place).</summary>
    private void PlayAt(int index)
    {
        if (index != _index) Step(index - _index);
        Web.Focus(); // the video's keys (pause, seek) work again
    }

    private void Queue_Click(object sender, RoutedEventArgs e) => ToggleQueue();
    private void Shots_Click(object sender, RoutedEventArgs e) => ToggleShots();

    private void QueueClose_Click(object sender, RoutedEventArgs e)
    {
        Prefs.Set("player.queue", false);
        UpdateQueue();
        Web.Focus();
    }

    // ---- changing the run: clips added from the app's pages, moved, taken out -----------------------

    /// <summary>What plays a clip: one clip, link or file is in a run once.</summary>
    private static string KeyOf(ClipVM c) => c.Id > 0 ? $"i:{c.Id}" : c.Clip.WebItemId is long w ? $"w:{w}" : $"p:{c.Location}";

    private (List<ClipVM> Added, int Moved, int Total) AddToQueue(IReadOnlyList<ClipVM> clips, bool next)
    {
        var current = Current;
        var added = new List<ClipVM>();
        var moved = 0;
        var insert = new List<ClipVM>();
        foreach (var c in clips.DistinctBy(KeyOf))
        {
            var at = _queue.FindIndex(x => KeyOf(x) == KeyOf(c));
            if (at < 0)
            {
                added.Add(c);
                insert.Add(c);
                continue;
            }
            if (!next || at == _index) continue;
            // Play next: one already in the run moves up to play after the one playing
            var have = _queue[at];
            _queue.RemoveAt(at);
            if (at < _index) _index--;
            insert.Add(have);
            moved++;
        }
        if (insert.Count > 0)
        {
            _queue.InsertRange(next ? _index + 1 : _queue.Count, insert);
            if (current is not null) _index = _queue.IndexOf(current);
            QueueChanged();
            PageToast(next ? (insert.Count == 1 ? $"“{insert[0].Title}” plays next" : $"{insert.Count} clips play next")
                           : added.Count == 1 ? $"Added “{added[0].Title}” to the queue" : $"Added {added.Count} clips to the queue");
        }
        return (added, moved, _queue.Count);
    }

    private void RemoveFromQueue(IReadOnlyList<ClipVM> clips)
    {
        var current = Current;
        var n = _queue.RemoveAll(c => !ReferenceEquals(c, current) && clips.Contains(c));
        if (n == 0) return;
        _index = current is null ? 0 : _queue.IndexOf(current);
        QueueChanged();
    }

    private void MoveInQueue(int from, int to)
    {
        if (from == to || from < 0 || from >= _queue.Count || to < 0 || to >= _queue.Count) return;
        var current = Current;
        var c = _queue[from];
        _queue.RemoveAt(from);
        _queue.Insert(to, c);
        if (current is not null) _index = _queue.IndexOf(current);
        QueueChanged();
    }

    /// <summary>After the run changed: Previous / Next, the "3 / 12" line and the panel.</summary>
    private void QueueChanged()
    {
        PrevBtn.IsEnabled = _index > 0;
        NextBtn.IsEnabled = _index < _queue.Count - 1;
        UpdateSub();
        UpdateQueue(scroll: false);
    }

    private void QueueList_Menu(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is not { } src || Views.Behave.FindAncestor<System.Windows.Controls.ListBoxItem>(src) is not { DataContext: QueueItem item } row) return;
        e.Handled = true;
        var c = item.Clip;
        var i = _queue.IndexOf(c);
        if (i < 0) return;
        var isCurrent = i == _index;
        Views.Menus.Show(row,
        [
            isCurrent ? null : Views.Menus.Item("Play", Glyph.Play, () => PlayAt(i)),
            isCurrent || i == _index + 1 ? null : Views.Menus.Item("Play next", Glyph.Next, () => MoveInQueue(i, i < _index ? _index : _index + 1)),
            i == 0 ? null : Views.Menus.Item("Move up", Glyph.Up, () => MoveInQueue(i, i - 1)),
            i == _queue.Count - 1 ? null : Views.Menus.Item("Move down", Glyph.Down, () => MoveInQueue(i, i + 1)),
            Views.Menus.Sep(),
            ClipActions.CanEdit(c) ? Views.Menus.Sub("Rating", Glyph.Star, Enumerable.Range(0, 6).Select(r => (object?)Views.Menus.Check(r == 0 ? "No rating" : new string('★', r), c.Rating == r, () => ClipActions.Rate(c, r, _owner)))) : null,
            isCurrent && ClipActions.CanEdit(c) ? Views.Menus.Item("Rename…", Glyph.Edit, BeginRename, gesture: KeyText.Of("pw.rename")) : null,
            isCurrent && ClipActions.CanEdit(c) ? Views.Menus.Item("Screenshots", Glyph.Camera, () => TogglePanel("shots")) : null,
            Views.Menus.Sep(),
            isCurrent ? null : Views.Menus.Item("Take it out of the queue", Glyph.Remove, () => RemoveFromQueue([c])),
        ]);
    }

    // ---- the queue kept: a new playlist, or added to one ----------------------------------------------

    private long? _saveInto; // the playlist the save box adds to (null: a new one)

    private void SaveQueue_Click(object sender, RoutedEventArgs e)
    {
        if (ShellVM.Instance?.Profile is not { } profile) return;
        var lists = App.Lib.Catalogs.Cards(profile.Id, "playlist").OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (lists.Count == 0) { ShowSaveBox(); return; }
        Views.Menus.Drop(SaveQueueBtn,
        [
            Views.Menus.Item("New playlist…", Glyph.Add, ShowSaveBox),
            Views.Menus.Sep(),
            Views.Menus.Sub("Add to a playlist", Glyph.List, lists.Select(p => (object?)Views.Menus.Item(
                $"{p.Name}  ({p.ItemCount:N0})", null, () => _ = SaveQueueAsync(p.Id, p.Name)))),
        ]);
    }

    private void ShowSaveBox()
    {
        if (ShellVM.Instance?.Profile is not { } profile) return;
        var name = $"Queue {DateTime.Now:d MMM yyyy}";
        for (var n = 2; App.Lib.Catalogs.NameTaken(profile.Id, "playlist", name); n++) name = $"Queue {DateTime.Now:d MMM yyyy} ({n})";
        _saveInto = null;
        SaveTitle.Text = $"A new playlist with the {_queue.Count:N0} clips of the queue, in this order";
        SaveName.Text = name;
        SaveError.Visibility = Visibility.Collapsed;
        SaveBox.Visibility = Visibility.Visible;
        SaveName.Focus();
        SaveName.SelectAll();
    }

    private void SaveBoxCancel_Click(object sender, RoutedEventArgs e) => SaveBox.Visibility = Visibility.Collapsed;
    private void SaveBoxOk_Click(object sender, RoutedEventArgs e) => _ = SaveQueueAsync(_saveInto, SaveName.Text.Trim());

    private void SaveName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _ = SaveQueueAsync(_saveInto, SaveName.Text.Trim()); e.Handled = true; }
        else if (e.Key == Key.Escape) { SaveBox.Visibility = Visibility.Collapsed; QueueList.Focus(); e.Handled = true; }
    }

    /// <summary>The run's clips, in order, into a new playlist named <paramref name="name"/> or into the playlist <paramref name="into"/>.</summary>
    private async Task SaveQueueAsync(long? into, string name)
    {
        if (ShellVM.Instance is not { Profile: { } profile } shell || _queue.Count == 0) return;
        var sources = _queue.Select(c => c.Id > 0 ? new ClipSource(c.Id)
            : c.IsWeb ? new ClipSource(0, c.Clip.WebItemId) : new ClipSource(0, null, c.Clip.Path)).ToList();
        try
        {
            var (id, added) = await Task.Run(() =>
            {
                var id = into ?? App.Lib.Catalogs.Create(profile.Id, name, "playlist");
                return (id, App.Lib.Clips.AddInOrder(id, sources).Count);
            });
            SaveBox.Visibility = Visibility.Collapsed;
            var skipped = sources.Count - added;
            var text = into is null
                ? $"Saved the queue as the playlist “{name}” ({LinkActions.Count(added, "clip", "clips")})"
                : $"Added {LinkActions.Count(added, "clip", "clips")} to “{name}”" + (skipped > 0 ? $" ({skipped:N0} there already)" : "");
            PageToast(text);
            shell.Toast(text, "ok", "Open", () =>
            {
                shell.Go(new CatalogVM(id));
                Application.Current.MainWindow?.Activate();
                return Task.CompletedTask;
            });
        }
        catch (DuplicateNameException ex)
        {
            SaveError.Text = ex.Message;
            SaveError.Visibility = Visibility.Visible;
            SaveName.Focus();
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SaveError.Text = $"Could not save the playlist: {ex.Message}";
            SaveError.Visibility = Visibility.Visible;
        }
    }

    // ---- the clip's own: rating, name, screenshots ---------------------------------------------------

    private void Stars_Rated(object sender, RoutedEventArgs e)
    {
        if (Current is not { Id: > 0 } c) return;
        ClipActions.Rate(c, Stars.Value, _owner);
        Toast(Stars.Value == 0 ? "Rating cleared" : $"Rated {new string('★', Stars.Value)}");
        Web.Focus();
    }

    private void Rename_Click(object sender, RoutedEventArgs e) => BeginRename();

    private void BeginRename()
    {
        if (Current is not { Id: > 0 } c || _fullscreen) return;
        TitleEdit.Text = c.Title;
        TitleArea.Visibility = Visibility.Hidden;
        TitleEdit.Visibility = Visibility.Visible;
        TitleEdit.Focus();
        TitleEdit.SelectAll();
    }

    private void EndRename(bool save)
    {
        if (TitleEdit.Visibility != Visibility.Visible) return;
        TitleEdit.Visibility = Visibility.Collapsed;
        TitleArea.Visibility = Visibility.Visible;
        if (save && Current is { Id: > 0 } c && TitleEdit.Text.Trim() != c.Title)
        {
            ClipActions.Rename(c, TitleEdit.Text, _owner);
            TitleText.Text = c.Title;
            Title = $"{c.Title} — BasicMedia";
            Toast(ClipActions.RenamedText(c, TitleEdit.Text));
            if (QueuePanel.IsVisible && QueuePane.IsVisible) FillQueue(scroll: false);
        }
    }

    private void TitleEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        EndRename(save: e.Key == Key.Enter);
        Web.Focus();
    }

    private void TitleEdit_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename(save: true);

    /// <summary>Plays the clip from <paramref name="t"/> (a screenshot's moment).</summary>
    private void SeekTo(double t)
    {
        if (_webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin))
        {
            Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "seek", t }));
            Web.Focus();
        }
        else Toast("A site's page plays on its own: it can't jump to a moment");
    }

    private void QueueList_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } src && Views.Behave.FindAncestor<System.Windows.Controls.ListBoxItem>(src) is { DataContext: QueueItem item })
            PlayAt(item.Index);
    }

    private void QueueList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && QueueList.SelectedItem is QueueItem item) { PlayAt(item.Index); e.Handled = true; }
    }

    private void QueueSearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => FillQueue(scroll: false);

    private void QueueSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && QueueList.Items.Count > 0 && QueueList.Items[0] is QueueItem first) { PlayAt(first.Index); e.Handled = true; }
        else if (e.Key == Key.Down && QueueList.Items.Count > 0)
        {
            QueueList.SelectedIndex = 0;
            (QueueList.ItemContainerGenerator.ContainerFromIndex(0) as System.Windows.Controls.ListBoxItem)?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && QueueSearch.Text.Length > 0) { QueueSearch.Text = ""; e.Handled = true; }
    }

    private static void OpenExternal(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { ShellVM.Instance?.Toast($"Could not open it: {e.Message}", "error"); }
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);

    private void Shot_Click(object sender, RoutedEventArgs e)
    {
        if (Cropper.IsOpen) return;
        // The player's own page takes it (local video, streams, embeds): it pauses playback and knows the time.
        // A site's page is the site's: the app captures the view as it is.
        if (_webReady && _ready && Web.CoreWebView2.Source.StartsWith(MediaServer.Origin)) Web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"shot\"}");
        else _ = NativeShot(false);
    }

    private void Watched_Click(object sender, RoutedEventArgs e) => ToggleWatched();

    private void Fav_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { Id: > 0 } c) { FavBtn.IsChecked = false; return; }
        c.Favorite = FavBtn.IsChecked == true;
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Favorite = c.Favorite });
        _owner?.ClipChanged(c.Id);
    }

    private void External_Click(object sender, RoutedEventArgs e)
    {
        // A web clip opens its page (not the raw stream address); files open in the system player.
        var target = _plan?.Kind is PlayKind.LocalFile or PlayKind.External or PlayKind.Unavailable ? _plan.Target : Current?.Clip.LinkUrl ?? _plan?.Target;
        OpenExternal(target ?? Current?.Location);
    }

    // ---- dev screenshots (--dev-shot <dir> --shots player --play <link or file>) ----------------

    internal static PlayerWindow? Instance => _instance;

    /// <summary>For dev checks: the address the page's video plays from.</summary>
    internal async Task<string?> DevVideoSrcAsync() =>
        JsonSerializer.Deserialize<string?>(await Web.CoreWebView2.ExecuteScriptAsync("(document.querySelector('video') || {}).currentSrc || null"));

    /// <summary>For dev checks: what the ⋮ menu's Download does with the player's own video (as the download event does).</summary>
    internal DownloadVM? DevSaveOwn(string src) => _server.SourceOf(src) is { } s ? DownloadsVM.Instance.SaveSource(Current, s, null, _plan, this) : null;

    /// <summary>For dev checks: presses the bar's Save.</summary>
    internal void DevSave() => Save_Click(this, new RoutedEventArgs());

    internal bool DevSaveShown => SaveBtn.Visibility == Visibility.Visible;

    /// <summary>
    /// For dev checks: opens the video's own ⋮ menu and presses its Download, as a person does (mouse presses sent to
    /// the page through the browser's DevTools protocol, at the buttons the media controls show).
    /// </summary>
    internal async Task<string> DevMenuDownloadAsync()
    {
        var core = Web.CoreWebView2;
        async Task<(double X, double Y)?> Find(string pseudo)
        {
            var doc = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.getDocument", "{\"depth\":-1,\"pierce\":true}"));
            int? id = null;
            void Walk(JsonElement n)
            {
                if (id is not null) return;
                if (n.TryGetProperty("attributes", out var a))
                {
                    var list = a.EnumerateArray().Select(x => x.GetString()).ToList();
                    for (var i = 0; i + 1 < list.Count; i += 2)
                        if (list[i] == "pseudo" && list[i + 1] == pseudo) { id = n.GetProperty("nodeId").GetInt32(); return; }
                }
                foreach (var key in new[] { "children", "shadowRoots" })
                    if (n.TryGetProperty(key, out var kids)) foreach (var k in kids.EnumerateArray()) Walk(k);
            }
            Walk(doc.RootElement.GetProperty("root"));
            if (id is null) return null;
            var box = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("DOM.getBoxModel", $"{{\"nodeId\":{id}}}"));
            var q = box.RootElement.GetProperty("model").GetProperty("border").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            return ((q[0] + q[2] + q[4] + q[6]) / 4, (q[1] + q[3] + q[5] + q[7]) / 4);
        }
        if (await Find("-internal-media-controls-overflow-button") is not { } more) return "no ⋮ button in the video's controls";
        await DevClickAt(more.X, more.Y);
        await Task.Delay(700);
        if (await Find("-internal-media-controls-download-button") is not { } item) return $"⋮ at {more.X:0},{more.Y:0}, but no Download in its menu";
        await DevClickAt(item.X, item.Y);
        return $"pressed ⋮ ({more.X:0},{more.Y:0}) then Download ({item.X:0},{item.Y:0})";
    }

    /// <summary>For dev checks: a mouse click on the page at (x, y), sent through the browser's DevTools protocol.</summary>
    private async Task DevClickAt(double px, double py)
    {
        var core = Web.CoreWebView2;
        var x = px.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var y = py.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseMoved\",\"x\":{x},\"y\":{y}}}");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1}}");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1}}");
    }

    /// <summary>For dev checks: clicks the page's element <paramref name="selector"/> (a site's link), as a person does.</summary>
    internal async Task<string> DevClickAsync(string selector)
    {
        var r = await Web.CoreWebView2.ExecuteScriptAsync(
            $"(() => {{ const e = document.querySelector({JsonSerializer.Serialize(selector)}); if (!e) return null; e.scrollIntoView({{block: 'center'}}); " +
            "const b = e.getBoundingClientRect(); return [b.left + b.width / 2, b.top + b.height / 2]; })()");
        if (JsonSerializer.Deserialize<double[]?>(r) is not [var x, var y]) return $"no {selector} on the page";
        await DevClickAt(x, y);
        return $"clicked {selector} at {x:0},{y:0}";
    }

    internal string DevSub => SubText.Text;

    /// <summary>Saves the window (bar and page) to <paramref name="file"/>; returns a status line for the shot log.</summary>
    /// <summary>For dev screenshots: take a screenshot, select a box, save the window, then save the box on the clip.</summary>
    internal async Task<string> DevCropAsync(string file)
    {
        if (Current is not { Id: > 0 } clip) return "fail crop: not a catalog clip";
        var before = App.Lib.Clips.Screenshots(clip.Id).Select(s => s.Id).ToHashSet();
        Shot_Click(this, new RoutedEventArgs());
        for (var i = 0; i < 50 && !Cropper.IsOpen; i++) await Task.Delay(100);
        if (!Cropper.IsOpen) return "fail crop: the crop step did not open";
        await Task.Delay(400);
        Cropper.DevSelect(0.25, 0.2, 0.5, 0.5);
        await Task.Delay(300);
        var page = await DevCaptureAsync(file);
        Cropper.DevSave();
        BasicMedia.Core.Models.Screenshot? added = null;
        for (var i = 0; i < 50 && added is null; i++)
        {
            await Task.Delay(100);
            added = App.Lib.Clips.Screenshots(clip.Id).FirstOrDefault(s => !before.Contains(s.Id));
        }
        if (added is null) return $"{page} | fail crop: nothing saved";
        var abs = App.Paths.AssetAbs(added.Path)!;
        var img = BitmapFrame.Create(new MemoryStream(App.Lib.Vault.ReadAllBytes(abs)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        await Task.Delay(1500); // the page plays on
        return $"{page} | saved {img.PixelWidth}x{img.PixelHeight} at t={added.T:0.0}, sealed={AssetVault.IsSealedFile(abs)} | after: {await DevVideoState()}";
    }

    /// <summary>For dev checks: the page's video elements (time, paused, duration, size).</summary>
    /// <summary>For dev checks: the bar's rating and rename, the side panel, the queue and its save, as the user does them.</summary>
    internal void DevRate(int v) { Stars.Value = v; Stars_Rated(Stars, new RoutedEventArgs()); }
    internal void DevRename(string name) { BeginRename(); TitleEdit.Text = name; EndRename(true); }
    internal string DevTitle => TitleText.Text;
    internal string DevQueue => string.Join(", ", _queue.Select((c, i) => (i == _index ? "> " : "") + c.Title));
    internal void DevPanel(string tab) { _tab = tab; Prefs.Set(("player.queue", "true"), ("player.panel", tab)); UpdateQueue(scroll: true); }
    internal string DevPanelState => $"{(QueuePanel.IsVisible ? "shown" : "hidden")}, tab {(Shots.IsVisible ? "screenshots" : "queue")}, {Shots.Count} screenshots";
    internal Task DevSaveQueue(string name) => SaveQueueAsync(null, name);
    internal void DevSeek(double t) => SeekTo(t);

    internal async Task<string> DevVideoState() => await Web.CoreWebView2.ExecuteScriptAsync(
        "JSON.stringify([...document.querySelectorAll('video')].map(v => ({t: +v.currentTime.toFixed(1), paused: v.paused, d: +(v.duration || 0).toFixed(1), w: v.videoWidth, h: v.videoHeight})))");

    internal async Task<string> DevCaptureAsync(string file)
    {
        if (!_webReady) return $"fail player: the web view did not start | {SubText.Text}";
        var core = Web.CoreWebView2;
        using var page = new MemoryStream();
        if (Web.Visibility == Visibility.Visible) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, page);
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
            if (DevShowDownloads) DlBtn.DevDraw(dc, root);
        }
        var final = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        final.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(final));
        await using (var fs = File.Create(file)) enc.Save(fs);
        var state = Web.Visibility == Visibility.Visible
            ? await core.ExecuteScriptAsync("JSON.stringify({title: document.title, focus: window.__bmFocus ? window.__bmFocus.state() : null, " +
                "embed: window.__bmEmbed ? window.__bmEmbed() : null, bar: (document.getElementById('bar') || {}).textContent || null, " +
                "videos: [...document.querySelectorAll('video')].map(v => ({t: +v.currentTime.toFixed(1), paused: v.paused, w: v.videoWidth, h: v.videoHeight, err: v.error && v.error.code}))})")
            : $"\"message: {MessageTitle.Text}\"";
        return $"{SubText.Text} | blocked {_blocked} | focus button {(FocusBtn.Visibility == Visibility.Visible ? FocusBtn.IsChecked : "hidden")} | page {state} | at {core.Source}";
    }

    /// <summary>For dev shots: the Downloads list drawn into the saved window, where it opens.</summary>
    internal bool DevShowDownloads { get; set; }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
