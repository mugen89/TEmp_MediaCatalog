using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core.Data;
using BasicMedia.Core.Playback;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.ViewModels;
using BasicMedia.Desktop.Views;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// A battle played side by side (Rankings, a tournament's match): every tile gets a pick button, and the window
/// follows the page's battles (a pick here or on the page, a skip, another match).
/// </summary>
public interface IGridBattle
{
    /// <summary>The clips of the battle now, in order; empty when there is none (the tournament is over).</summary>
    IReadOnlyList<ClipVM> BattleClips { get; }
    string BattleTitle { get; }
    /// <summary>The line under the title: what to do.</summary>
    string BattlePrompt { get; }
    /// <summary>The tiles' pick button ("Pick", "Best", "Wins") and its tooltip.</summary>
    string BattlePickLabel { get; }
    string BattlePickTip { get; }
    /// <summary>The bar's button for another battle ("Skip these", "Another match"); null hides it.</summary>
    string? BattleSkipLabel { get; }
    /// <summary>Why there is no battle (too few clips, the tournament is over).</summary>
    string BattleOverText { get; }
    /// <summary><paramref name="clip"/> wins; the next battle comes through <see cref="BattleChanged"/>.</summary>
    Task BattlePickAsync(ClipVM clip);
    void BattleSkip();
    /// <summary>Another battle is drawn (or none is left).</summary>
    event Action? BattleChanged;
}

/// <summary>
/// Play together: 2 to 9 clips at once, each in a tile of one page (grid.html on https://bm.local, fed by the same
/// local stream server as the player). Every tile is silent except the one you choose to hear (1–9). A tile has its
/// own rating, favorite, watched, screenshot, "another clip here", next and "open in the player" buttons. The clips
/// come from a list (a catalog's clips, a selection, a match); resume points and watched marks stay as they are
/// unless you change them here.
/// </summary>
public partial class GridWindow : Window
{
    public static readonly int[] Layouts = [2, 3, 4, 6, 9];
    private const int MaxDomainFilters = 4000;

    private static GridWindow? _instance;
    private readonly MediaServer _server = new();
    private CoreWebView2Environment? _env;
    private Task? _init;
    private bool _webReady, _ready;
    private readonly List<string> _outbox = [];

    private List<ClipVM> _pool = [];
    private ClipVM?[] _tiles = [];
    /// <summary>What each tile's video address plays (its ⋮ menu's Download saves that clip).</summary>
    private readonly Dictionary<string, (ClipVM Clip, PlaybackPlan Plan)> _srcs = new(StringComparer.Ordinal);
    private readonly int[] _seq = new int[Layouts[^1]]; // per tile: a newer load wins
    private int _cursor;
    private CatalogVM? _owner;
    private bool _loop;
    private bool _fullscreen;
    private FullscreenHelper? _fs;
    private int _pickFor = -1, _shotsFor = -1, _roundRobin; // _shotsFor: the tile whose screenshots the panel shows
    /// <summary>The battle the tiles show (null: plain Play together); <see cref="_picking"/> while a pick is saved.</summary>
    private IGridBattle? _battle;
    private bool _picking;

    private readonly List<string> _adFilters = [];
    private readonly HashSet<string> _embedSites = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A row of the clips panel.</summary>
    public sealed record PickItem(ClipVM Clip, string Sub, string Where);

    /// <summary>
    /// Plays <paramref name="pool"/> together (or puts it in the open window): <paramref name="slots"/> tiles, else as
    /// many as the clips need up to the last layout chosen. <paramref name="owner"/> hears about ratings and screenshots.
    /// </summary>
    public static void Open(IReadOnlyList<ClipVM> pool, CatalogVM? owner, string? title = null, int? slots = null) =>
        Open(pool, owner, title, slots, null);

    /// <summary>
    /// Plays <paramref name="battle"/>'s clips side by side, each tile with a pick button; the window then follows its
    /// battles until it is opened for something else or closed.
    /// </summary>
    public static void OpenBattle(IGridBattle battle)
    {
        var clips = battle.BattleClips;
        if (clips.Count == 0) { ShellVM.Instance?.Toast(battle.BattleOverText, "info"); return; }
        Open(clips, null, battle.BattleTitle, clips.Count, battle);
    }

    private static void Open(IReadOnlyList<ClipVM> pool, CatalogVM? owner, string? title, int? slots, IGridBattle? battle)
    {
        var list = pool.Distinct().ToList();
        if (list.Count == 0)
        {
            ShellVM.Instance?.Toast("Nothing to play", "info");
            return;
        }
        if (_instance is null)
        {
            _instance = new GridWindow();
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
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
        _ = _instance.Start(list, owner, title, slots, battle);
    }

    /// <summary>The open window (dev screenshots).</summary>
    internal static GridWindow? Instance => _instance;

    public GridWindow()
    {
        InitializeComponent();
        _loop = Prefs.Flag("grid.loop", true);
        LoopBtn.IsChecked = _loop;
        StateChanged += (_, _) =>
        {
            if (_fullscreen) return;
            var b = SystemParameters.WindowResizeBorderThickness;
            Root.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(b.Left + 1, b.Top + 1, b.Right + 1, b.Bottom + 1) : new Thickness(1);
            MaxBtn.Content = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        };
        PreviewKeyDown += (_, e) => { if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        SignInWindow.Finished += OnSignInFinished;
        ClipActions.Edited += PostState;
        Shots.Seek += t => { if (_shotsFor >= 0) Post(new { type = "seek", i = _shotsFor, t }); };
        Shots.Changed += c => ClipActions.Refresh(c, _owner);
        Closed += (_, _) =>
        {
            if (_battle is not null) _battle.BattleChanged -= OnBattleChanged;
            AdBlocker.Changed -= OnBlockListChanged;
            SignInWindow.Finished -= OnSignInFinished;
            ClipActions.Edited -= PostState;
            _server.Dispose();
        };
    }

    /// <summary>After a sign-in, YouTube tiles may play now: load them again.</summary>
    private void OnSignInFinished()
    {
        for (var i = 0; i < _tiles.Length; i++)
            if (_tiles[i] is { IsWeb: true } c) _ = Load(i, c);
    }

    private async Task Start(List<ClipVM> pool, CatalogVM? owner, string? title, int? slots, IGridBattle? battle = null)
    {
        _pool = pool;
        _owner = owner;
        _cursor = 0;
        _roundRobin = 0;
        TitleText.Text = title ?? (owner?.Name is { Length: > 0 } name ? $"Play together · {name}" : "Play together");
        Title = $"{TitleText.Text} — BasicMedia";
        SetBattle(battle);
        ClosePanel();
        try { await EnsureWebAsync(); }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowMessage("The WebView2 runtime is missing", "Install Microsoft Edge WebView2 Runtime to play clips together.");
            return;
        }
        catch (Exception e)
        {
            App.Log(e);
            ShowMessage("Play together could not start", e.Message);
            return;
        }
        for (var i = 0; i < _seq.Length; i++) _seq[i]++; // loads still on their way are for the old list
        _tiles = [];
        SetSlots(SlotsFor(pool.Count, slots));
        Post(new { type = "hear", i = 0 }); // the first tile has the sound
        for (var i = 0; i < _tiles.Length; i++) _ = Load(i, NextFromPool());
        UpdateSub();
        Web.Focus();
    }

    /// <summary>A layout for <paramref name="count"/> clips: the one asked for, else the last one chosen (or fewer tiles for fewer clips).</summary>
    private static int SlotsFor(int count, int? asked)
    {
        if (asked is { } a) return Layouts.FirstOrDefault(l => l >= a, Layouts[^1]);
        var pref = int.TryParse(Prefs.Get("grid.slots"), out var p) && Layouts.Contains(p) ? p : 4;
        return count >= pref ? pref : Layouts.First(l => l >= count);
    }

    private void SetSlots(int n)
    {
        var old = _tiles;
        _tiles = new ClipVM?[n];
        Array.Copy(old, _tiles, Math.Min(old.Length, n));
        for (var i = n; i < old.Length; i++) _seq[i]++; // dropped tiles: their loads no longer count
        Post(new { type = "slots", n });
        LayoutBtn.Content = $"{n} tiles";
    }

    private void UpdateSub() =>
        SubText.Text = _battle is { } b
            ? $"{b.BattlePrompt} · 1–9 hear one tile · Space pauses all"
            : $"{_pool.Count} {(_pool.Count == 1 ? "clip" : "clips")} to choose from · 1–9 hear one tile · Space pauses all";

    // ---- a battle (Rankings, a tournament's match) --------------------------------------------------------------

    private void SetBattle(IGridBattle? battle)
    {
        if (!ReferenceEquals(_battle, battle))
        {
            if (_battle is not null) _battle.BattleChanged -= OnBattleChanged;
            _battle = battle;
            if (battle is not null) battle.BattleChanged += OnBattleChanged;
        }
        _picking = false;
        PaintBattle();
    }

    /// <summary>The tiles' pick buttons (waiting while a pick is saved) and the bar: skip instead of layout and shuffle.</summary>
    private void PaintBattle()
    {
        var b = _battle;
        Post(new { type = "battle", label = b?.BattlePickLabel, tip = b?.BattlePickTip, busy = _picking });
        SkipBtn.Content = b?.BattleSkipLabel;
        SkipBtn.Visibility = b?.BattleSkipLabel is null ? Visibility.Collapsed : Visibility.Visible;
        LayoutBtn.Visibility = ShuffleBtn.Visibility = b is null ? Visibility.Visible : Visibility.Collapsed; // every clip of a battle has its tile
        UpdateSub();
    }

    /// <summary>The page drew another battle (a pick here or there, a skip, other filters): the tiles show it.</summary>
    private void OnBattleChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnBattleChanged)); return; }
        if (_battle is not { } b) return;
        var clips = b.BattleClips;
        if (clips.Count == 0)
        {
            Toast(b.BattleOverText);
            SetBattle(null); // the tiles play on, without pick buttons
            return;
        }
        _ = Start(clips.ToList(), null, b.BattleTitle, clips.Count, b);
    }

    private async Task PickAsync(IGridBattle b, ClipVM clip)
    {
        _picking = true;
        PaintBattle(); // the pick buttons wait for the next battle
        Toast($"Picked “{clip.Title}”");
        try { await b.BattlePickAsync(clip); }
        catch (Exception e)
        {
            App.Log(e);
            Toast($"Could not save the result: {e.Message}");
        }
        finally
        {
            // no new battle came (the page was busy, or it reported an error): the buttons work again
            if (_picking && ReferenceEquals(_battle, b)) { _picking = false; PaintBattle(); }
        }
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => _battle?.BattleSkip();

    /// <summary>The next clip of the list that no tile shows (after the last one taken), or null. Clips known to be missing are passed over.</summary>
    private ClipVM? NextFromPool()
    {
        for (var k = 0; k < _pool.Count; k++)
        {
            var c = _pool[(_cursor + k) % _pool.Count];
            if (_tiles.Contains(c) || c.IsMissing) continue;
            _cursor = (_cursor + k + 1) % _pool.Count;
            return c;
        }
        return null;
    }

    private static string SubOf(ClipVM c)
    {
        var parts = new List<string>();
        if (c.CatalogName is { Length: > 0 } cat) parts.Add(cat);
        if (c.HasDuration) parts.Add(c.DurationText);
        if (c.Watched) parts.Add("watched");
        return string.Join(" · ", parts);
    }

    /// <summary>Plays <paramref name="clip"/> in tile <paramref name="i"/> (null empties it).</summary>
    private async Task Load(int i, ClipVM? clip, double? at = null)
    {
        if (i < 0 || i >= _tiles.Length) return;
        var seq = ++_seq[i];
        _tiles[i] = clip;
        UpdateSub();
        if (Panel.Visibility == Visibility.Visible) FillPanel();
        if (clip is null)
        {
            Post(new { type = "set", i, tile = (object?)null });
            return;
        }

        Dictionary<string, object?> Tile(string mode) => new()
        {
            ["mode"] = mode,
            ["title"] = clip.Title,
            ["sub"] = SubOf(clip),
            ["clip"] = clip.Id > 0,
            ["rating"] = clip.Rating,
            ["fav"] = clip.Favorite,
            ["watched"] = clip.Watched,
            ["start"] = clip.Progress,
            ["at"] = at,
            ["web"] = clip.IsWeb,
        };
        Post(new { type = "set", i, tile = Tile("loading") });

        PlaybackPlan plan;
        var missing = false;
        try
        {
            var web = clip.Clip.WebItemId is long wid ? App.Lib.Web.Get(wid) : null;
            plan = await App.Playback.ResolveAsync(PlayRequest.ForClip(clip.Clip, web));
            if (plan is { Kind: PlayKind.LocalFile, Target: { } file }) missing = !await Task.Run(() => File.Exists(file)); // off the UI thread: a drive may be slow to answer
        }
        catch (Exception e)
        {
            App.Log(e);
            if (i >= _tiles.Length || seq != _seq[i]) return;
            var failed = Tile("msg");
            failed["msgTitle"] = "Playback failed";
            failed["msgText"] = e.Message;
            failed["button"] = "Open in the player";
            Post(new { type = "set", i, tile = failed });
            return;
        }
        if (i >= _tiles.Length || seq != _seq[i]) return;

        var t = Tile(plan.Kind switch
        {
            PlayKind.LocalFile or PlayKind.DirectStream => "video",
            PlayKind.Embed => plan.Html is null ? "embed" : "html",
            _ => "msg",
        });
        switch (plan.Kind)
        {
            case PlayKind.LocalFile when missing:
                t["mode"] = "msg";
                t["msgTitle"] = "The file is missing";
                t["msgText"] = "It was moved, renamed or deleted, or its drive isn't connected.";
                break;
            case PlayKind.LocalFile:
                t["src"] = _server.RegisterFile(plan.Target!);
                _srcs[(string)t["src"]!] = (clip, plan);
                break;
            case PlayKind.DirectStream:
                t["src"] = _server.RegisterProxy(plan.Target!, plan.Headers); // the local proxy: the host's headers, and frames for screenshots
                _srcs[(string)t["src"]!] = (clip, plan);
                break;
            case PlayKind.Embed when plan.Html is not null:
                t["html"] = plan.Html;
                break;
            case PlayKind.Embed:
                t["src"] = plan.Target;
                if (Uri.TryCreate(plan.Target, UriKind.Absolute, out var u) && u.Host.Length > 0) _embedSites.Add(AdBlockList.SiteOf(u.Host));
                break;
            case PlayKind.Page:
                t["msgTitle"] = "Plays on its site's page";
                t["msgText"] = "Tiles play files, streams and embedded players. The player can show the site's page.";
                t["button"] = "Open in the player";
                break;
            case PlayKind.External:
                t["msgTitle"] = "Opens outside the app";
                t["msgText"] = plan.Note ?? "This item opens in your browser or system player.";
                t["button"] = "Open it";
                break;
            default:
                t["msgTitle"] = "Can't play this item";
                t["msgText"] = plan.Note ?? "Nothing to play.";
                break;
        }
        Post(new { type = "set", i, tile = t });
    }

    // ---- the page ----------------------------------------------------------------------------

    private Task EnsureWebAsync() => _init ??= InitWebAsync();

    private async Task InitWebAsync()
    {
        var env = await WebEnv.GetAsync(); // the player's profile: a YouTube sign-in counts here too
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
            e.Handled = true; // never a new window: no pop-ups from the embeds
            if (e.IsUserInitiated && WebEnv.IsSignIn(e.Uri)) SignInWindow.Open(e.Uri, this);
        };
        core.NavigationStarting += (_, e) =>
        {
            // the page never leaves: frames navigate on their own, but nothing moves the whole view
            if (!e.Uri.StartsWith(MediaServer.Origin + "/grid.html", StringComparison.Ordinal)) e.Cancel = true;
        };
        core.DownloadStarting += (_, e) =>
        {
            // the grid's browser saves nothing itself; a tile's own video (its ⋮ menu's Download, Save video as) is
            // saved by the app, as in the player, and shows in Downloads
            e.Cancel = true;
            e.Handled = true;
            if (_server.SourceOf(e.DownloadOperation.Uri) is not { } src) return;
            _srcs.TryGetValue(e.DownloadOperation.Uri, out var tile);
            DownloadsVM.Instance.SaveSource(tile.Clip, src, null, tile.Plan, this);
        };
        core.PermissionRequested += (_, e) =>
        {
            // embeds have no business asking for these: denied without a prompt
            if (e.PermissionKind is CoreWebView2PermissionKind.Notifications or CoreWebView2PermissionKind.Geolocation
                or CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.ClipboardRead
                or CoreWebView2PermissionKind.MultipleAutomaticDownloads or CoreWebView2PermissionKind.OtherSensors
                or CoreWebView2PermissionKind.MidiSystemExclusiveMessages or CoreWebView2PermissionKind.WindowManagement
                or CoreWebView2PermissionKind.LocalFonts or CoreWebView2PermissionKind.FileReadWrite)
                e.State = CoreWebView2PermissionState.Deny;
        };
        core.WebMessageReceived += OnMessage;
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);
        Web.PreviewKeyDown += (_, e) => { if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; };
        _webReady = true;
        core.Navigate($"{MediaServer.Origin}/grid.html");
    }

    /// <summary>Sends a message to the page (kept until the page is ready).</summary>
    private void Post(object message)
    {
        var json = JsonSerializer.Serialize(message);
        if (_webReady && _ready) Web.CoreWebView2.PostWebMessageAsJson(json);
        else _outbox.Add(json);
    }

    private void Toast(string text) => Post(new { type = "toast", text });

    private void ShowMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        Web.Visibility = Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    private static double Num(JsonElement m, string name) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(MediaServer.Origin, StringComparison.Ordinal)) return; // only our own page
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch { return; }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("type", out var type)) return;
        var i = m.TryGetProperty("i", out var ie) && ie.ValueKind == JsonValueKind.Number ? ie.GetInt32() : -1;
        var clip = i >= 0 && i < _tiles.Length ? _tiles[i] : null;
        switch (type.GetString())
        {
            case "ready":
                _ready = true;
                Post(new { type = "accent", color = AccentColor() });
                Post(new { type = "loop", on = _loop });
                foreach (var json in _outbox) Web.CoreWebView2.PostWebMessageAsJson(json);
                _outbox.Clear();
                break;
            case "pick": OpenPanel(i); break;
            case "win": if (_battle is { } battle && clip is not null && !_picking) _ = PickAsync(battle, clip); break;
            case "next":
                if (NextFromPool() is { } next) _ = Load(i, next);
                else Toast("Every clip of the list is already playing");
                break;
            case "remove": _ = Load(i, null); break;
            case "open": if (clip is not null) OpenInPlayer(clip, Num(m, "t")); break;
            case "rate": if (clip is { Id: > 0 }) ClipActions.Rate(clip, (int)Num(m, "v"), _owner); break;
            case "rename": if (clip is { Id: > 0 }) Rename(clip, m.TryGetProperty("name", out var nm) ? nm.GetString() : null); break;
            case "shots": OpenShots(i); break;
            case "fav": if (clip is { Id: > 0 }) ToggleFavorite(clip); break;
            case "watched": if (clip is { Id: > 0 }) ToggleWatched(clip); break;
            case "shot": SaveFrame(clip, m.TryGetProperty("data", out var data) ? data.GetString() : null, Num(m, "t"), i); break;
            case "shot-native": _ = CaptureTile(i, clip, Num(m, "t"), new Rect(Num(m, "x"), Num(m, "y"), Num(m, "w"), Num(m, "h"))); break;
            case "ended": if (NextFromPool() is { } after) _ = Load(i, after); break;
            case "meta":
                var d = Num(m, "d");
                if (clip is { Id: > 0 } && d > 0 && clip.Clip.Duration <= 0)
                {
                    App.Lib.Clips.Patch(clip.Id, new ClipPatch { Duration = d });
                    clip.Clip.Duration = d;
                }
                break;
            case "playing":
                var on = m.TryGetProperty("on", out var p) && p.ValueKind == JsonValueKind.True;
                Ui.SetIcon(PlayBtn, on ? "" : "");
                PlayBtn.ToolTip = on ? "Pause all (Space)" : "Play all (Space)";
                break;
            case "fullscreen": SetFullscreen(!_fullscreen); break;
            case "escape":
                if (_fullscreen) SetFullscreen(false);
                else if (Panel.Visibility == Visibility.Visible) ClosePanel();
                break;
        }
    }

    private string AccentColor() =>
        TryFindResource("B.Accent") is SolidColorBrush { Color: var c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#3B82F6";

    // ---- a clip's state ------------------------------------------------------------------------

    private void Rename(ClipVM c, string? name)
    {
        if (name is null || name.Trim() == c.Title) { PostState(c); return; } // the page shows the name it had
        ClipActions.Rename(c, name, _owner); // tells every tile through PostState
        Toast(ClipActions.RenamedText(c, name));
    }

    private void ToggleFavorite(ClipVM c)
    {
        var on = !c.Favorite;
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Favorite = on });
        c.Favorite = on;
        Changed(c);
        Toast(on ? "Added to the favorites" : "Removed from the favorites");
    }

    private void ToggleWatched(ClipVM c)
    {
        var on = !c.Watched;
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Watched = on, Progress = 0 });
        c.Watched = on;
        c.Progress = 0;
        Changed(c);
        Toast(on ? "Marked as watched" : "Marked as not watched");
    }

    /// <summary>Every tile showing <paramref name="c"/> shows its new state; the page it came from hears about it.</summary>
    private void Changed(ClipVM c)
    {
        PostState(c);
        _owner?.ClipChanged(c.Id);
    }

    /// <summary>Tiles showing <paramref name="c"/> show its name, rating and marks as they are now (also after an edit elsewhere).</summary>
    private void PostState(ClipVM c)
    {
        for (var k = 0; k < _tiles.Length; k++)
            if (_tiles[k] == c) Post(new { type = "state", i = k, state = new { title = c.Title, rating = c.Rating, fav = c.Favorite, watched = c.Watched } });
        if (_shotsFor >= 0 && ReferenceEquals(Shots.Item, c)) PanelHint.Text = c.Title;
    }

    private void OpenInPlayer(ClipVM clip, double t)
    {
        Post(new { type = "all", play = false }); // the grid waits while the player plays it
        PlayerWindow.Play([clip], 0, _owner, t > 1 ? t : null);
    }

    // ---- screenshots ---------------------------------------------------------------------------

    /// <summary>A frame the page read from a tile's video (a JPEG): saved on the clip as it is.</summary>
    private void SaveFrame(ClipVM? clip, string? dataUrl, double t, int i)
    {
        var comma = dataUrl?.IndexOf(',') ?? -1;
        if (clip is not { Id: > 0 } || dataUrl is null || comma < 0)
        {
            Toast("Screenshots are saved for catalog clips only");
            return;
        }
        _ = SaveShot(clip, Convert.FromBase64String(dataUrl[(comma + 1)..]), t);
    }

    /// <summary>Embeds are cross-origin: a picture of the tile as the view shows it.</summary>
    private async Task CaptureTile(int i, ClipVM? clip, double t, Rect box)
    {
        var ok = false;
        try
        {
            if (clip is not { Id: > 0 }) { Toast("Screenshots are saved for catalog clips only"); return; }
            using var ms = new MemoryStream();
            await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            ms.Position = 0;
            var bmp = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            // page pixels → device pixels
            var scale = (Web.ActualWidth > 0 ? bmp.PixelWidth / Web.ActualWidth : 1) * Web.ZoomFactor;
            var x = Math.Clamp((int)Math.Round(box.X * scale), 0, bmp.PixelWidth - 1);
            var y = Math.Clamp((int)Math.Round(box.Y * scale), 0, bmp.PixelHeight - 1);
            var w = Math.Clamp((int)Math.Round(box.Width * scale), 0, bmp.PixelWidth - x);
            var h = Math.Clamp((int)Math.Round(box.Height * scale), 0, bmp.PixelHeight - y);
            if (w < 16 || h < 16) { Toast("Could not take the screenshot"); return; }
            var enc = new JpegBitmapEncoder { QualityLevel = 92 };
            enc.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(new CroppedBitmap(bmp, new Int32Rect(x, y, w, h)), PixelFormats.Bgr24, null, 0)));
            using var jpeg = new MemoryStream();
            enc.Save(jpeg);
            ok = await SaveShot(clip, jpeg.ToArray(), t);
        }
        catch (Exception e)
        {
            App.Log(e);
            Toast($"Could not take the screenshot: {e.Message}");
        }
        finally
        {
            Post(new { type = "shot-done", i, ok });
        }
    }

    private async Task<bool> SaveShot(ClipVM clip, byte[] jpeg, double t)
    {
        try
        {
            await Task.Run(() => App.Lib.Clips.AddScreenshot(clip.Id, jpeg, t));
            ClipActions.Refresh(clip, _owner); // its count (and a first screenshot may be its picture now)
            if (_shotsFor >= 0 && ReferenceEquals(Shots.Item, clip)) _ = Shots.ReloadAsync();
            Toast("Screenshot saved");
            return true;
        }
        catch (Exception e)
        {
            App.Log(e);
            Toast($"Could not save the screenshot: {e.Message}");
            return false;
        }
    }

    // ---- the clips panel -------------------------------------------------------------------------

    private void OpenPanel(int slot)
    {
        if (_fullscreen) SetFullscreen(false);
        ShowShotsMode(false);
        _pickFor = slot >= 0 && slot < _tiles.Length ? slot : -1;
        PanelTitle.Text = _pickFor >= 0 ? $"Tile {_pickFor + 1}: choose a clip" : "The clips";
        Panel.Visibility = Visibility.Visible;
        ClipsBtn.IsChecked = true;
        PanelSearch.Text = "";
        FillPanel();
        PanelSearch.Focus();
    }

    private void ClosePanel()
    {
        Panel.Visibility = Visibility.Collapsed;
        ClipsBtn.IsChecked = false;
        _pickFor = -1;
        ShowShotsMode(false);
    }

    /// <summary>The panel shows one tile's screenshots: a click plays that tile from the moment it was taken.</summary>
    private void OpenShots(int slot)
    {
        if (slot < 0 || slot >= _tiles.Length || _tiles[slot] is not { } clip) return;
        if (_fullscreen) SetFullscreen(false);
        _pickFor = -1;
        ShowShotsMode(true);
        _shotsFor = slot;
        PanelTitle.Text = $"Tile {slot + 1}: screenshots";
        PanelHint.Text = clip.Title;
        if (ReferenceEquals(Shots.Item, clip)) _ = Shots.ReloadAsync();
        else Shots.Item = clip;
        Panel.Visibility = Visibility.Visible;
        ClipsBtn.IsChecked = false;
    }

    private void ShowShotsMode(bool on)
    {
        if (!on)
        {
            _shotsFor = -1;
            Shots.Item = null;
        }
        Shots.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PanelSearch.Visibility = PanelList.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) PanelEmpty.Visibility = Visibility.Collapsed;
    }

    /// <summary>The tile a click in the panel fills: the one asked for, else an empty one, else each in turn.</summary>
    private int TargetSlot(bool take)
    {
        if (_pickFor >= 0) return _pickFor;
        var empty = Array.IndexOf(_tiles, null);
        if (empty >= 0 || _tiles.Length == 0) return empty;
        var s = _roundRobin % _tiles.Length;
        if (take) _roundRobin++;
        return s;
    }

    private void FillPanel()
    {
        if (_shotsFor >= 0)
        {
            // the tile got another clip: its screenshots, or the panel goes when the tile is empty
            if (_shotsFor >= _tiles.Length || _tiles[_shotsFor] is not { } shown) { ClosePanel(); return; }
            Shots.Item = shown;
            PanelHint.Text = shown.Title;
            return;
        }
        var q = PanelSearch.Text.Trim();
        var items = _pool
            .Where(c => q.Length == 0 || c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (c.CatalogName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(c =>
            {
                var at = Array.IndexOf(_tiles, c);
                return new PickItem(c, SubOf(c), at < 0 ? "" : $"playing in tile {at + 1}");
            })
            .ToList();
        PanelList.ItemsSource = items;
        PanelEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var target = TargetSlot(take: false);
        PanelHint.Text = _pool.Count == 0 ? "" : target < 0 ? "" : _pickFor >= 0
            ? "Click a clip to play it in this tile."
            : $"Click a clip to play it in tile {target + 1}.";
    }

    private void Pick(ClipVM clip)
    {
        var slot = TargetSlot(take: true);
        if (slot < 0) return;
        var once = _pickFor >= 0;
        _ = Load(slot, clip);
        if (once) ClosePanel();
        else FillPanel();
    }

    private void PanelList_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } src && Behave.FindAncestor<ListBoxItem>(src) is { DataContext: PickItem p }) Pick(p.Clip);
    }

    private void PanelList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PanelList.SelectedItem is PickItem p) { Pick(p.Clip); e.Handled = true; }
    }

    private void PanelSearch_TextChanged(object sender, TextChangedEventArgs e) => FillPanel();

    private void PanelSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PanelList.Items.Count > 0 && PanelList.Items[0] is PickItem first) { Pick(first.Clip); e.Handled = true; }
        else if (e.Key == Key.Down && PanelList.Items.Count > 0)
        {
            PanelList.SelectedIndex = 0;
            (PanelList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void PanelClose_Click(object sender, RoutedEventArgs e) => ClosePanel();

    private void Clips_Click(object sender, RoutedEventArgs e)
    {
        if (Panel.Visibility == Visibility.Visible && _shotsFor < 0) ClosePanel();
        else OpenPanel(-1); // from a tile's screenshots: the clips
    }

    // ---- the bar ---------------------------------------------------------------------------------

    private void PlayAll_Click(object sender, RoutedEventArgs e) => Post(new { type = "toggle" });
    private void Mute_Click(object sender, RoutedEventArgs e) => Post(new { type = "hear", i = -1 });

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        Menus.Drop(fe, Layouts.Select(n => (object?)Menus.Check($"{n} tiles", n == _tiles.Length, () => ChangeSlots(n))));
    }

    private void ChangeSlots(int n)
    {
        if (n == _tiles.Length) return;
        Prefs.Set("grid.slots", n.ToString());
        var old = _tiles.Length;
        SetSlots(n);
        for (var i = old; i < n; i++) _ = Load(i, NextFromPool());
        UpdateSub();
        if (Panel.Visibility == Visibility.Visible) FillPanel();
    }

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_pool.Count == 0) return;
        var picks = _pool.OrderBy(_ => Random.Shared.Next()).Take(_tiles.Length).ToList();
        for (var i = 0; i < _tiles.Length; i++) _tiles[i] = null; // so a pick can move to another tile
        for (var i = 0; i < _tiles.Length; i++) _ = Load(i, i < picks.Count ? picks[i] : null);
    }

    private void Loop_Click(object sender, RoutedEventArgs e)
    {
        _loop = LoopBtn.IsChecked == true;
        Prefs.Set("grid.loop", _loop ? "true" : "false");
        Post(new { type = "loop", on = _loop });
        Toast(_loop ? "Clips start over when they end" : "When a clip ends, the next one from the list takes its tile");
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private bool HandleKey(Key key, ModifierKeys mods)
    {
        if (KeyMap.Gesture(key, mods) is { } g && g == KeyMap.Get("pw.fullscreen")) { SetFullscreen(!_fullscreen); return true; }
        switch (key)
        {
            case Key.Escape when _fullscreen: SetFullscreen(false); return true;
            case Key.Escape when Panel.Visibility == Visibility.Visible: ClosePanel(); return true;
        }
        // the page has its own keys; these are for when the focus is on the bar
        if (mods != ModifierKeys.None || Web.IsKeyboardFocusWithin || Panel.IsKeyboardFocusWithin) return false;
        switch (key)
        {
            case >= Key.D1 and <= Key.D9: Post(new { type = "hear", i = key - Key.D1 }); return true;
            case >= Key.NumPad1 and <= Key.NumPad9: Post(new { type = "hear", i = key - Key.NumPad1 }); return true;
            case Key.D0 or Key.NumPad0 or Key.M: Post(new { type = "hear", i = -1 }); return true;
            case Key.Space: Post(new { type = "toggle" }); return true;
            case Key.F: SetFullscreen(!_fullscreen); return true;
        }
        return false;
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            ClosePanel();
            BarRow.Height = new GridLength(0);
            Bar.Visibility = Visibility.Collapsed;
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
        }
    }

    // ---- blocking (as in the player) --------------------------------------------------------------

    private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (uri.StartsWith(MediaServer.Origin + "/", StringComparison.Ordinal)) { _server.Handle(_env!, e); return; }
        if (!AdBlocker.Enabled || _server.IsStream(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return;
        if (AdBlocker.List.Match(u.Host) is not { } hit) return;
        // a list may name a whole site: never block an embed's own site, only third parties on it
        if (hit == AdBlockList.SiteOf(hit) && _embedSites.Contains(AdBlockList.SiteOf(u.Host))) return;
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
        if (!AdBlocker.Enabled) return;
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

    // ---- dev screenshots ---------------------------------------------------------------------------

    /// <summary>For dev checks: what each tile plays.</summary>
    internal async Task<string> DevTiles() => _webReady ? await Web.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.__bmTiles ? window.__bmTiles() : null)") : "null";

    /// <summary>For dev checks: shows tile <paramref name="i"/>'s bar without the mouse, or takes its screenshot.</summary>
    internal void DevPin(int i) => Post(new { type = "pin", i });
    internal bool DevBattle => _battle is not null;
    internal string DevBar => $"{TitleText.Text} / {SubText.Text}" + (SkipBtn.Visibility == Visibility.Visible ? $" / [{SkipBtn.Content}]" : "");
    internal void DevSkip() => _battle?.BattleSkip();
    internal void DevShot(int i) => Post(new { type = "shot", i });
    internal void DevOpenPanel(int slot) => OpenPanel(slot);
    internal void DevOpenShots(int slot) => OpenShots(slot);
    internal int DevShotsCount => Shots.Count;
    internal string DevPanelTitle => $"{PanelTitle.Text} / {PanelHint.Text}";
    internal void DevSeek(double t) { if (_shotsFor >= 0) Post(new { type = "seek", i = _shotsFor, t }); }

    /// <summary>For dev checks: runs a script in the grid's page and gives its JSON result.</summary>
    internal async Task<string> DevEval(string script) => _webReady ? await Web.CoreWebView2.ExecuteScriptAsync(script) : "null";

    internal async Task<string> DevCaptureAsync(string file)
    {
        if (!_webReady) return "fail grid: the web view did not start";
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
        return $"{SubText.Text} | tiles: {await DevTiles()}";
    }
}
