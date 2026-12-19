using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Data;
using BasicMedia.Core.Playback;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// A clip playing in its own frame on a page (a battle card): the player's page (player.html, told it's in a card) in
/// a <see cref="WebView2CompositionControl"/>, which WPF draws like any element, so the page's buttons, menus, toasts
/// and dialogs stay on top and a scrolled list clips it. Several play at once; one is heard (the one started last, or
/// the one chosen with its sound button), the others are muted. As in the grid, no resume point is saved; a clip played
/// to its end is marked watched, and a length found is kept. Keys 1–9 pressed in the video go to the page around it.
/// </summary>
public sealed class InlinePlayer : Grid
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(nameof(Item), typeof(ClipVM), typeof(InlinePlayer),
        new PropertyMetadata(null, (d, _) => ((InlinePlayer)d).OnItemChanged()));
    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(nameof(IsPlaying), typeof(bool), typeof(InlinePlayer),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((InlinePlayer)d).OnPlayingChanged()));
    public static readonly DependencyProperty RunProperty = DependencyProperty.Register(nameof(Run), typeof(IReadOnlyList<ClipVM>), typeof(InlinePlayer));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double), typeof(InlinePlayer),
        new PropertyMetadata(8d, (d, _) => ((InlinePlayer)d).UpdateShape()));

    /// <summary>The clip to play.</summary>
    public ClipVM? Item { get => (ClipVM?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    /// <summary>Playing in the frame (bind it two-way: the player turns it off when it stops itself).</summary>
    public bool IsPlaying { get => (bool)GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
    /// <summary>The clips "open in the player" queues, this one among them (default: this clip alone).</summary>
    public IReadOnlyList<ClipVM>? Run { get => (IReadOnlyList<ClipVM>?)GetValue(RunProperty); set => SetValue(RunProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private const int MaxDomainFilters = 4000;
    private const string VolumeGlyph = "\uE767", MuteGlyph = "\uE74F";
    private static readonly List<InlinePlayer> Active = [];
    private static InlinePlayer? _heard;
    private static MediaServer? _server;
    /// <summary>One stream server for every clip playing in a frame (files and proxied streams).</summary>
    private static MediaServer Server => _server ??= new MediaServer();

    private WebView2CompositionControl? _web;
    private CoreWebView2Environment? _env;
    private bool _ready, _filtered;
    private string? _pending;
    private int _seq;
    private PlaybackPlan? _plan;
    private string? _embedSite;
    private double _t;

    private readonly Border _message;
    private readonly TextBlock _msgTitle = new() { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _msgText = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xB5, 0xB5, 0xB5)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _msgButton = new() { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    private Action? _msgAction;
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6), Visibility = Visibility.Collapsed };
    private readonly Button _soundBtn;
    /// <summary>The bar's buttons that need a video: hidden while the frame shows a message (Stop stays).</summary>
    private readonly Button[] _videoButtons;
    private readonly Border _flash = new() { Background = Brushes.White, Opacity = 0, IsHitTestVisible = false };

    public InlinePlayer()
    {
        Visibility = Visibility.Collapsed;
        Background = Brushes.Black;
        _msgButton.SetResourceReference(StyleProperty, "BtnGlass");
        _msgButton.Click += (_, e) => { e.Handled = true; _msgAction?.Invoke(); };
        _message = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0B, 0x0B, 0x0C)), Padding = new Thickness(14, 10, 14, 10), Visibility = Visibility.Collapsed,
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _msgTitle, _msgText, _msgButton } },
        };
        Children.Add(_message);
        Children.Add(_flash);

        _soundBtn = BarButton(VolumeGlyph, "", ToggleSound);
        _videoButtons =
        [
            _soundBtn,
            BarButton(Glyph.Camera, "Screenshot (saved on the clip; S in the video)", TakeScreenshot),
            BarButton(Glyph.Fullscreen, "Open it in the player, from this moment (F in the video)", () => _ = OpenInPlayerAsync()),
        ];
        foreach (var b in _videoButtons) _bar.Children.Add(b);
        _bar.Children.Add(BarButton(Glyph.Close, "Stop: back to the picture", () => IsPlaying = false));
        Children.Add(_bar);

        MouseEnter += (_, _) => { if (IsPlaying) _bar.Visibility = Visibility.Visible; };
        MouseLeave += (_, _) => _bar.Visibility = Visibility.Collapsed;
        SizeChanged += (_, _) => UpdateShape();
        Loaded += (_, _) => { if (IsPlaying && _web is null) _ = StartAsync(); };
        Unloaded += (_, _) => Halt(); // a new draw, another page: the clip stops and lets its browser go
        IsVisibleChanged += (_, e) => { if (e.NewValue is false && IsPlaying) IsPlaying = false; }; // hidden (another tab): it stops
    }

    private static Button BarButton(string glyph, string tip, Action click)
    {
        var b = new Button { ToolTip = tip, Margin = new Thickness(2, 0, 0, 0), Background = new SolidColorBrush(Color.FromArgb(0xB3, 0, 0, 0)), Foreground = Brushes.White };
        b.SetResourceReference(StyleProperty, "BtnIcon");
        Ui.SetIcon(b, glyph);
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>Rounded corners, as the picture under it has.</summary>
    private void UpdateShape() =>
        SetValue(ClipProperty, ActualWidth > 0 && ActualHeight > 0 ? new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), Radius, Radius) : null);

    private void OnItemChanged()
    {
        if (IsPlaying && IsLoaded) _ = StartAsync(); // another clip in the same frame
    }

    private void OnPlayingChanged()
    {
        if (IsPlaying)
        {
            Visibility = Visibility.Visible;
            if (IsLoaded) _ = StartAsync();
        }
        else
        {
            Halt();
            Visibility = Visibility.Collapsed;
        }
    }

    // ---- playing ---------------------------------------------------------------------------------

    private async Task StartAsync()
    {
        if (Item is not { } clip) return;
        var seq = ++_seq;
        if (!Active.Contains(this)) Active.Add(this);
        _heard = this; // the one started last is heard
        ApplySound();
        _message.Visibility = Visibility.Collapsed;
        try
        {
            var env = _env ??= await WebEnv.GetAsync(); // the player's profile: a YouTube sign-in counts here too
            if (seq != _seq) return;
            if (_web is null)
            {
                var web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Black };
                Children.Insert(0, web);
                _web = web;
                await web.EnsureCoreWebView2Async(env);
                if (seq != _seq || !ReferenceEquals(_web, web)) return; // stopped meanwhile
                Setup(web.CoreWebView2);
                ApplySound();
            }
            var item = clip.Clip.WebItemId is long wid ? App.Lib.Web.Get(wid) : null;
            var plan = await App.Playback.ResolveAsync(PlayRequest.ForClip(clip.Clip, item));
            var missing = plan is { Kind: PlayKind.LocalFile, Target: { } file } && !await Task.Run(() => File.Exists(file)); // a drive may be slow to answer
            if (seq != _seq) return;
            Present(clip, plan, missing);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (seq == _seq) ShowMessage("The WebView2 runtime is missing", "Install Microsoft Edge WebView2 Runtime to play clips inside the app.", null, null);
        }
        catch (Exception e)
        {
            App.Log(e);
            if (seq == _seq) ShowMessage("Playback failed", e.Message, "Open in the player", () => _ = OpenInPlayerAsync());
        }
    }

    private void Present(ClipVM clip, PlaybackPlan plan, bool missing)
    {
        _plan = plan;
        _embedSite = plan.Kind == PlayKind.Embed && Uri.TryCreate(plan.Target, UriKind.Absolute, out var eu) && eu.Host.Length > 0 ? AdBlockList.SiteOf(eu.Host) : null;
        object? load = plan.Kind switch
        {
            PlayKind.LocalFile when !missing => new { type = "load", mode = "video", src = Server.RegisterFile(plan.Target!), start = 0, title = clip.Title, cors = true, web = clip.IsWeb, inline = true },
            // always through the local proxy: the host's headers, HLS kept on the proxy, and frames for screenshots
            PlayKind.DirectStream => new { type = "load", mode = "video", src = Server.RegisterProxy(plan.Target!, plan.Headers), start = 0, title = clip.Title, cors = true, web = clip.IsWeb, inline = true },
            PlayKind.Embed when plan.Html is not null => new { type = "load", mode = "html", html = plan.Html, title = clip.Title, inline = true },
            PlayKind.Embed => new { type = "load", mode = "embed", src = plan.Target, title = clip.Title, start = 0, inline = true },
            _ => null,
        };
        if (load is null)
        {
            _ = _ready ? _web?.CoreWebView2?.ExecuteScriptAsync("document.querySelectorAll('video').forEach(v => v.pause())") : null;
            switch (plan.Kind)
            {
                case PlayKind.LocalFile:
                    ShowMessage("The file is missing", "It was moved, renamed or deleted, or its drive isn't connected.", null, null);
                    break;
                case PlayKind.Page:
                    ShowMessage("Plays on its site's page", "A frame plays files, streams and embedded players; the player shows the site's page.",
                        "Open in the player", () => _ = OpenInPlayerAsync());
                    break;
                case PlayKind.External:
                    ShowMessage("Opens outside the app", plan.Note ?? "This item opens in your browser or system player.", "Open it", () => OpenExternal(plan.Target));
                    break;
                default:
                    if (!clip.IsWeb) ShowMessage("The file is missing", plan.Note ?? "It was moved, renamed or deleted, or its drive isn't connected.", null, null); // no resolver found it
                    else ShowMessage("Can't play this item", plan.Note ?? "Nothing to play.", null, null);
                    break;
            }
            return;
        }
        if (_web?.CoreWebView2 is not { } core) return;
        if (plan.Kind == PlayKind.Embed && !_filtered) ApplyAdFilters(core); // embeds bring ads; files and streams don't need the lists
        var node = JsonSerializer.SerializeToNode(load)!.AsObject();
        node["keys"] = JsonSerializer.SerializeToNode(KeyMap.PlayerPageMap());
        var json = node.ToJsonString();
        _message.Visibility = Visibility.Collapsed;
        foreach (var b in _videoButtons) b.Visibility = Visibility.Visible;
        if (_ready) core.PostWebMessageAsJson(json);
        else
        {
            _pending = json;
            core.Navigate($"{MediaServer.Origin}/player.html");
        }
    }

    /// <summary>Stops the clip and lets its browser go (the picture shows again).</summary>
    private void Halt()
    {
        _seq++;
        Active.Remove(this);
        if (ReferenceEquals(_heard, this)) _heard = null;
        _bar.Visibility = Visibility.Collapsed;
        _message.Visibility = Visibility.Collapsed;
        _ready = false;
        _filtered = false;
        _pending = null;
        if (_web is not { } web) return;
        _web = null;
        Children.Remove(web);
        try { web.Dispose(); } catch (Exception e) { App.Log(e); }
    }

    private void ShowMessage(string title, string text, string? button, Action? action)
    {
        _msgTitle.Text = title;
        _msgText.Text = text;
        _msgAction = action;
        _msgButton.Content = button;
        _msgButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        _message.Visibility = Visibility.Visible;
        foreach (var b in _videoButtons) b.Visibility = Visibility.Collapsed; // no video: nothing to hear, capture or hand over
    }

    // ---- sound: one frame is heard --------------------------------------------------------------------

    private static void ApplySound()
    {
        foreach (var p in Active)
        {
            if (p._web?.CoreWebView2 is { } core) core.IsMuted = !ReferenceEquals(p, _heard) || App.Args.DevShot is not null;
            p.PaintSound();
        }
    }

    private void PaintSound()
    {
        var on = ReferenceEquals(_heard, this);
        Ui.SetIcon(_soundBtn, on ? VolumeGlyph : MuteGlyph);
        _soundBtn.ToolTip = on ? "You hear this one: click to mute it" : "Hear this one (the others go quiet)";
    }

    private void ToggleSound()
    {
        _heard = ReferenceEquals(_heard, this) ? null : this;
        ApplySound();
    }

    // ---- the page --------------------------------------------------------------------------------

    private void Setup(CoreWebView2 core)
    {
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.AddWebResourceRequestedFilter($"{MediaServer.Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // never a new window: no pop-ups from embeds
            if (e.IsUserInitiated && WebEnv.IsSignIn(e.Uri) && Window.GetWindow(this) is { } w) SignInWindow.Open(e.Uri, w);
        };
        core.NavigationStarting += (_, e) =>
        {
            // the page never leaves (frames navigate on their own); a new player page isn't ready yet
            if (!e.Uri.StartsWith(MediaServer.Origin + "/player.html", StringComparison.Ordinal)) e.Cancel = true;
            else _ready = false;
        };
        core.DownloadStarting += (_, e) =>
        {
            // the clip's own video (the ⋮ menu's Download) is saved by the app, as in the player; nothing else
            e.Cancel = true;
            e.Handled = true;
            if (Server.SourceOf(e.DownloadOperation.Uri) is { } src)
                DownloadsVM.Instance.SaveSource(Item, src, null, _plan, Window.GetWindow(this));
        };
        core.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind is CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.Geolocation
                or CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.ClipboardRead
                or CoreWebView2PermissionKind.MultipleAutomaticDownloads or CoreWebView2PermissionKind.OtherSensors
                or CoreWebView2PermissionKind.MidiSystemExclusiveMessages or CoreWebView2PermissionKind.WindowManagement
                or CoreWebView2PermissionKind.LocalFonts or CoreWebView2PermissionKind.FileReadWrite)
                e.State = CoreWebView2PermissionState.Deny;
        };
        core.WebMessageReceived += OnMessage;
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            // a frame can't fill the screen: the video's own fullscreen button opens it in the player instead
            if (!core.ContainsFullScreenElement) return;
            _ = core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
            _ = OpenInPlayerAsync();
        };
    }

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (uri.StartsWith(MediaServer.Origin + "/", StringComparison.Ordinal)) { Server.Handle(_env!, e); return; }
        if (!AdBlocker.Enabled || Server.IsStream(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return;
        if (AdBlocker.List.Match(u.Host) is not { } hit) return;
        // a list may name a whole site: never block the embed's own site, only third parties on it
        if (hit == AdBlockList.SiteOf(hit) && AdBlockList.SiteOf(u.Host) == _embedSite) return;
        e.Response = e.ResourceContext == CoreWebView2WebResourceContext.Script
            ? _env!.CreateWebResourceResponse(null, 200, "OK", "Content-Type: application/javascript")
            : _env!.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    private void ApplyAdFilters(CoreWebView2 core)
    {
        _filtered = true;
        if (!AdBlocker.Enabled) return;
        var list = AdBlocker.List;
        if (list.Count > MaxDomainFilters)
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            return;
        }
        foreach (var d in list.Domains)
        {
            core.AddWebResourceRequestedFilter($"*://{d}/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            core.AddWebResourceRequestedFilter($"*://*.{d}/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        }
    }

    private static double Num(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(MediaServer.Origin, StringComparison.Ordinal) || _web?.CoreWebView2 is not { } core) return; // only our own page
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("type", out var type)) return;
        var clip = Item;
        switch (type.GetString())
        {
            case "ready":
                _ready = true;
                if (_pending is { } p) { core.PostWebMessageAsJson(p); _pending = null; }
                break;
            case "meta":
                if (clip is { Id: > 0 } && Num(m, "d") is > 0 and var d && clip.Clip.Duration <= 0)
                {
                    App.Lib.Clips.Patch(clip.Id, new ClipPatch { Duration = d });
                    clip.Clip.Duration = d;
                }
                break;
            case "time": _t = Num(m, "t"); break;
            case "ended": if (clip is { Id: > 0, Watched: false }) SetWatched(clip, true); break;
            case "watched": if (clip is { Id: > 0 }) SetWatched(clip, !clip.Watched); break;
            case "fullscreen" or "page": _ = OpenInPlayerAsync(); break;
            case "external": OpenExternal(_plan?.Kind is PlayKind.LocalFile ? _plan.Target : clip?.Clip.LinkUrl ?? _plan?.Target); break;
            case "signin": if (Window.GetWindow(this) is { } w) SignInWindow.Open(null, w); break;
            case "shot":
                var data = m.TryGetProperty("data", out var de) ? de.GetString() : null;
                var comma = data?.IndexOf(',') ?? -1;
                if (clip is not { Id: > 0 } || data is null || comma < 0) { NotKept(Playing(m)); break; }
                _ = SaveShotAsync(clip, Convert.FromBase64String(data[(comma + 1)..]), Num(m, "t"), Playing(m));
                break;
            case "shot-native": _ = NativeShotAsync(clip, Playing(m)); break;
            case "key": if (m.TryGetProperty("key", out var k)) ForwardKey(k.GetString()); break;
        }
    }

    private static bool Playing(JsonElement m) => m.TryGetProperty("playing", out var p) && p.ValueKind == JsonValueKind.True;

    private void SetWatched(ClipVM clip, bool on)
    {
        App.Lib.Clips.Patch(clip.Id, new ClipPatch { Watched = on, Progress = 0 });
        clip.Watched = on;
        clip.Progress = 0;
        Post(new { type = "toast", text = on ? "Marked as watched" : "Marked as not watched" });
    }

    private void Post(object message)
    {
        if (_ready && _web?.CoreWebView2 is { } core) core.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    /// <summary>A digit pressed in the video belongs to the page around it (1–8 pick a clip in a battle): it gets the key as if typed there.</summary>
    private void ForwardKey(string? k)
    {
        if (k is not { Length: 1 } || k[0] is < '1' or > '9' || PresentationSource.FromVisual(this) is not { } source) return;
        var key = Key.D1 + (k[0] - '1');
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        RaiseEvent(down);
        if (!down.Handled) RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    /// <summary>Where the clip is now (seconds).</summary>
    private async Task<double> NowAsync()
    {
        try
        {
            if (_ready && _web?.CoreWebView2 is { } core
                && double.TryParse(await core.ExecuteScriptAsync("window.__bmNow ? window.__bmNow() : 0"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var t))
                return t;
        }
        catch (Exception e) { App.Log(e); }
        return _t;
    }

    /// <summary>Opens the clip in the player from where it is (its run with it), and stops it here.</summary>
    public async Task OpenInPlayerAsync()
    {
        if (Item is not { } clip) return;
        var at = await NowAsync();
        var run = Run is { Count: > 0 } r && r.Contains(clip) ? r.ToList() : [clip];
        IsPlaying = false;
        PlayerWindow.Play(run, Math.Max(0, run.IndexOf(clip)), null, at > 1 ? at : null);
    }

    private static void OpenExternal(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) { ShellVM.Instance?.Toast($"Could not open it: {e.Message}", "error"); }
    }

    // ---- screenshots: the whole frame, saved on the clip at once (no crop step in a card) ---------------

    private void TakeScreenshot()
    {
        if (_message.Visibility == Visibility.Visible) return; // no video here (a page, a missing file…): the frame would be empty or an earlier clip's
        if (Item is not { Id: > 0 }) { NotKept(false); return; }
        if (_ready) Post(new { type = "shot" }); // the page reads the video's own pixels (it pauses, then plays on)
        else _ = NativeShotAsync(Item, false);
    }

    private void NotKept(bool playing)
    {
        ShellVM.Instance?.Toast("Screenshots are kept for catalog clips", "info");
        if (playing) Post(new { type = "resume" });
    }

    /// <summary>Embeds are cross-origin: a picture of the frame as it shows.</summary>
    private async Task NativeShotAsync(ClipVM? clip, bool playing)
    {
        if (clip is not { Id: > 0 } || _web?.CoreWebView2 is not { } core) { NotKept(playing); return; }
        try
        {
            using var ms = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            await SaveShotAsync(clip, ms.ToArray(), await NowAsync(), playing);
        }
        catch (Exception e)
        {
            App.Log(e);
            ShellVM.Instance?.Toast($"Could not take the screenshot: {e.Message}", "error");
        }
    }

    private async Task SaveShotAsync(ClipVM clip, byte[] image, double t, bool playing)
    {
        try
        {
            var jpeg = await Task.Run(() => ToJpeg(image));
            await Task.Run(() => App.Lib.Clips.AddScreenshot(clip.Id, jpeg, t));
            ClipActions.Refresh(clip);
            Flash();
            ShellVM.Instance?.Toast($"Screenshot saved on “{clip.Title}” at {ClipShots.Time(t)}", "ok");
        }
        catch (Exception e)
        {
            App.Log(e);
            ShellVM.Instance?.Toast($"Could not save the screenshot: {e.Message}", "error");
        }
        finally
        {
            if (playing) Post(new { type = "resume" });
        }
    }

    private static byte[] ToJpeg(byte[] image)
    {
        var bmp = BitmapFrame.Create(new MemoryStream(image), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var enc = new JpegBitmapEncoder { QualityLevel = 92 };
        enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private void Flash() => _flash.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 0, TimeSpan.FromMilliseconds(350)));

    // ---- dev screenshots -----------------------------------------------------------------------------

    /// <summary>The frames playing now (dev checks).</summary>
    internal static IReadOnlyList<InlinePlayer> DevActive => Active;
    internal bool DevHeard => ReferenceEquals(_heard, this);

    /// <summary>For dev checks: the page's video elements (time, paused, muted by the app).</summary>
    internal async Task<string> DevStateAsync()
    {
        if (_message.Visibility == Visibility.Visible) return $"message: {_msgTitle.Text}";
        if (!_ready || _web?.CoreWebView2 is not { } core) return "not ready";
        var videos = await core.ExecuteScriptAsync(
            "JSON.stringify([...document.querySelectorAll('video')].map(v => ({t: +v.currentTime.toFixed(1), paused: v.paused, w: v.videoWidth, h: v.videoHeight})))");
        return $"{JsonSerializer.Deserialize<string>(videos)} muted={core.IsMuted} plan={_plan?.Kind}";
    }

    /// <summary>For dev screenshots: what the frame shows (WPF can't draw the browser's picture into a bitmap).</summary>
    internal async Task<BitmapSource?> DevCaptureAsync()
    {
        if (_web?.CoreWebView2 is not { } core) return null;
        using var ms = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        ms.Position = 0;
        return BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    internal void DevShot() => TakeScreenshot();

    /// <summary>For dev checks: a key pressed in the playing card (as the web view hands on arrows), or a digit the page posts back.</summary>
    internal void DevKey(Key key)
    {
        if (PresentationSource.FromVisual(this) is not { } source) return;
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        RaiseEvent(down);
        if (!down.Handled) RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }
    internal void DevPostedKey(string k) => ForwardKey(k);
    internal int DevBarButtons => _bar.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible);
}
