using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using BasicMedia.Core.Data;
using BasicMedia.Core.Playback;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// One reusable player window. Local files and direct streams play in an HTML5 video element served from
/// https://bm.local (same origin → resume, screenshots); embeds load the provider's player; "page" mode
/// loads the site itself for custom players.
/// </summary>
public partial class PlayerWindow : Window
{
    private static PlayerWindow? _instance;
    private readonly MediaServer _server = new();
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
    private WindowState _restoreState;
    private int _loadSeq;

    public static void Play(IReadOnlyList<ClipVM> queue, int index, CatalogVM? owner)
    {
        if (queue.Count == 0) return;
        if (_instance is null)
        {
            _instance = new PlayerWindow();
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.LoadQueue(queue, index, owner);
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
        Closing += (_, _) => SaveProgress(force: true);
    }

    private Task EnsureWebAsync() => _init ??= InitWebAsync();

    private async Task InitWebAsync()
    {
        var dir = Path.Combine(App.Paths.CacheDir, "webview");
        var env = await CoreWebView2Environment.CreateAsync(null, dir, new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
        await Web.EnsureCoreWebView2Async(env);
        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        _server.Attach(core);
        core.NewWindowRequested += (_, e) => e.Handled = true; // no pop-ups from embeds / sites
        core.WebMessageReceived += OnMessage;
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);
        Web.CoreWebView2.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(MediaServer.Origin)) _ready = false; };
        Web.PreviewKeyDown += (_, e) => { if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        _webReady = true;
    }

    private async Task LoadQueue(IReadOnlyList<ClipVM> queue, int index, CatalogVM? owner)
    {
        SaveProgress(force: true);
        _queue = queue.ToList();
        _index = Math.Clamp(index, 0, _queue.Count - 1);
        _owner = owner;
        await LoadCurrent();
    }

    private ClipVM? Current => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;

    private async Task LoadCurrent()
    {
        var clip = Current;
        if (clip is null) return;
        var seq = ++_loadSeq;
        _lastT = 0; _lastD = 0;
        TitleText.Text = clip.Title;
        Title = $"{clip.Title} — BasicMedia";
        WatchedBtn.IsChecked = clip.Watched;
        FavBtn.IsChecked = clip.Favorite;
        PrevBtn.IsEnabled = _index > 0;
        NextBtn.IsEnabled = _index < _queue.Count - 1;
        SubText.Text = Sub(clip, "resolving…");

        try
        {
            await EnsureWebAsync();
            var web = clip.Clip.WebItemId is long wid ? App.Lib.Web.Get(wid) : null;
            var plan = await App.Playback.ResolveAsync(PlayRequest.ForClip(clip.Clip, web));
            if (seq != _loadSeq) return;
            _plan = plan;
            SubText.Text = Sub(clip, $"{Describe(plan)}{(plan.Note is { } n ? " · " + n : "")}");
            if (clip.Id > 0) App.Lib.Clips.Open(clip.Id);

            switch (plan.Kind)
            {
                case PlayKind.LocalFile:
                    await ShowPage(new { type = "load", mode = "video", src = _server.RegisterFile(plan.Target!), start = clip.Progress, title = clip.Title, sameOrigin = true });
                    break;
                case PlayKind.DirectStream:
                    var src = plan.Headers.Count > 0 ? _server.RegisterProxy(plan.Target!, plan.Headers) : plan.Target!;
                    await ShowPage(new { type = "load", mode = "video", src, start = clip.Progress, title = clip.Title, sameOrigin = plan.Headers.Count > 0 });
                    break;
                case PlayKind.Embed when plan.Html is not null:
                    await ShowPage(new { type = "load", mode = "html", html = plan.Html, title = clip.Title });
                    break;
                case PlayKind.Embed:
                    await ShowPage(new { type = "load", mode = "embed", src = plan.Target, title = clip.Title });
                    break;
                case PlayKind.Page:
                    ShowWeb();
                    Web.CoreWebView2.Navigate(plan.Target!);
                    break;
                case PlayKind.External:
                    ShowMessage("Opened outside the app", plan.Note ?? "This item opens in your browser or system player.", canExternal: true);
                    OpenExternal(plan.Target);
                    break;
                default:
                    ShowMessage("Can't play this item", plan.Note ?? "Nothing to play.", canExternal: false);
                    break;
            }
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
        ShowWeb();
        var core = Web.CoreWebView2;
        if (_ready && core.Source.StartsWith(MediaServer.Origin))
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(load));
            return;
        }
        _pending = load;
        core.Navigate($"{MediaServer.Origin}/player.html");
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
        if (!e.Source.StartsWith(MediaServer.Origin)) return; // only our own page may talk to the app
        var type = m.TryGetProperty("type", out var t) ? t.GetString() : null;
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
            case "external": OpenExternal(_plan?.Target ?? Current?.Location); break;
            case "shot":
                SaveShot(m.GetProperty("data").GetString(), m.TryGetProperty("t", out var st) ? st.GetDouble() : 0);
                break;
            case "shot-native": _ = NativeShot(); break;
        }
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
        SaveProgress(force: true);
        _index = next;
        _ = LoadCurrent();
    }

    // ---- screenshots ------------------------------------------------------------------------

    private void SaveShot(string? dataUrl, double t)
    {
        if (Current is not { Id: > 0 } c || dataUrl is null) { Toast("Screenshots are saved for catalog clips only"); return; }
        var comma = dataUrl.IndexOf(',');
        if (comma < 0) return;
        var bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
        App.Lib.Clips.AddScreenshot(c.Id, bytes, t);
        _owner?.ClipChanged(c.Id);
    }

    /// <summary>Embeds and site pages are cross-origin: capture what the view shows instead.</summary>
    private async Task NativeShot()
    {
        if (Current is not { Id: > 0 } c || !_webReady) { Toast("Screenshots are saved for catalog clips only"); return; }
        using var ms = new MemoryStream();
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
        App.Lib.Clips.AddScreenshot(c.Id, ms.ToArray(), _lastT);
        _owner?.ClipChanged(c.Id);
        Toast("Screenshot saved");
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
        var ctrl = mods.HasFlag(ModifierKeys.Control);
        switch (key)
        {
            case Key.F11: SetFullscreen(!_fullscreen); return true;
            case Key.Escape when _fullscreen: SetFullscreen(false); return true;
            case Key.Right when ctrl: Step(1); return true;
            case Key.Left when ctrl: Step(-1); return true;
            case Key.S when ctrl: Shot_Click(this, new RoutedEventArgs()); return true;
            case Key.D when ctrl: ToggleWatched(); return true;
        }
        return false;
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            _restoreState = WindowState;
            BarRow.Height = new GridLength(0);
            Bar.Visibility = Visibility.Collapsed;
            Root.BorderThickness = new Thickness(0);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            BarRow.Height = new GridLength(46);
            Bar.Visibility = Visibility.Visible;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _restoreState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            Root.BorderThickness = new Thickness(1);
            if (_webReady && Web.CoreWebView2.ContainsFullScreenElement)
                _ = Web.CoreWebView2.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
        }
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
        if (_plan?.Kind is PlayKind.LocalFile or PlayKind.DirectStream && _ready) Web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"shot\"}");
        else _ = NativeShot();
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
        var target = _plan?.Kind is PlayKind.LocalFile or PlayKind.External or PlayKind.Unavailable ? _plan.Target : Current?.Clip.LinkUrl ?? _plan?.Target;
        OpenExternal(target ?? Current?.Location);
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
