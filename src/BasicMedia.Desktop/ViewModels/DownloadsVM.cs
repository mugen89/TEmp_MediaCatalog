using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BasicMedia.Core.Downloads;
using BasicMedia.Core.Playback;
using BasicMedia.Desktop.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>One video being saved, or saved: its progress, and Stop / Show / take off the list.</summary>
public sealed partial class DownloadVM : ObservableObject
{
    private readonly CancellationTokenSource _stop = new();
    private (DateTime At, long Bytes) _mark;
    private double _speed;

    /// <summary>A page's own download, saved by the browser of <see cref="Owner"/> (a player window).</summary>
    internal CoreWebView2DownloadOperation? Op { get; init; }
    internal Window? Owner { get; init; }
    /// <summary>The link this becomes the saved copy of, when it's that link's own video.</summary>
    internal long? LinkId { get; init; }
    internal ClipVM? Clip { get; init; }
    internal CancellationToken Token => _stop.Token;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _status = "Getting ready…";
    [ObservableProperty] private double _percent;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsDone), nameof(IsFinished), nameof(Icon))]
    private string _state = "running"; // running | done | failed | stopped

    /// <summary>"from example.com", "a copy of a file on this PC".</summary>
    public string From { get; init; } = "";
    public string? Path { get; private set; }
    public bool IsRunning => State == "running";
    public bool IsDone => State == "done";
    public bool IsFinished => State != "running";
    public string Icon => State switch
    {
        "done" => Controls.Glyph.Check,
        "failed" => Controls.Glyph.Warning,
        "stopped" => Controls.Glyph.Close,
        _ => Controls.Glyph.Download,
    };
    internal long Done { get; private set; }
    internal long Total { get; private set; }

    internal void Waiting() => Status = "Waiting: three are being saved already…";

    internal void Report(SaveProgress p)
    {
        if (!IsRunning) return;
        Done = p.Done;
        Total = p.Total;
        Percent = p.Total > 0 ? p.Fraction * 100 : 0;
        var stage = p.Stage is { Length: > 0 } s ? char.ToUpperInvariant(s[0]) + s[1..] + ": " : "";
        if (p.Stage is "joining the video and the sound" or "tidying up the file" or "finishing")
        {
            Status = stage.TrimEnd(' ', ':') + "…";
            return;
        }
        var size = p.Total > 0 ? $"{MediaFileVM.Bytes(p.Done)} of {MediaFileVM.Bytes(p.Total)}" : MediaFileVM.Bytes(p.Done);
        var speed = p.Speed > 0 ? $" · {MediaFileVM.Bytes((long)p.Speed)}/s" : "";
        var left = p.Speed > 1024 && p.Total > p.Done ? " · " + Left((p.Total - p.Done) / p.Speed) : "";
        Status = $"{stage}{size}{speed}{left}";
        DownloadsVM.Instance.Refresh();
    }

    /// <summary>A browser download's bytes so far (it says nothing of its speed: worked out here).</summary>
    internal void ReportBytes(long done, long total)
    {
        var now = DateTime.UtcNow;
        if (_mark.At == default) _mark = (now, done);
        else if ((now - _mark.At).TotalSeconds >= 1)
        {
            var fresh = (done - _mark.Bytes) / (now - _mark.At).TotalSeconds;
            _speed = _speed <= 0 ? fresh : _speed * 0.6 + fresh * 0.4;
            _mark = (now, done);
        }
        Report(new SaveProgress(done, total, _speed));
    }

    private static string Left(double seconds) => seconds switch
    {
        < 60 => $"{Math.Max(1, (int)seconds)} s left",
        < 3600 => $"{(int)Math.Ceiling(seconds / 60)} min left",
        _ => $"{(int)(seconds / 3600)} h {(int)(seconds % 3600 / 60)} min left",
    };

    internal void Finish(string path, string note)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        Percent = 100;
        Status = $"{MediaFileVM.Bytes(size)} · {note}";
        State = "done";
        OnPropertyChanged(nameof(Path));
    }

    internal void Fail(string reason)
    {
        Status = $"Couldn't save it: {reason}";
        State = "failed";
    }

    internal void Stopped()
    {
        Status = "Stopped: nothing was kept";
        State = "stopped";
    }

    [RelayCommand]
    private void Stop()
    {
        _stop.Cancel();
        try { Op?.Cancel(); } catch { }
    }

    [RelayCommand]
    private void Show() => LinkActions.Reveal(Path);

    [RelayCommand]
    private void Remove()
    {
        if (IsFinished) DownloadsVM.Instance.Items.Remove(this);
    }
}

/// <summary>
/// Videos being saved this session: a link's own video (straight from its address, or with yt-dlp), the player's
/// video from its ⋮ menu, or a file a site's page offers. The Downloads button of the main window and of the player
/// show them; a link's saved video then plays from this PC.
/// </summary>
public sealed partial class DownloadsVM : ObservableObject
{
    public static DownloadsVM Instance { get; } = new();
    private const int AtOnce = 3;
    private readonly SemaphoreSlim _slots = new(AtOnce);

    public ObservableCollection<DownloadVM> Items { get; } = [];

    /// <summary>A save began from this window (the window shows its list).</summary>
    public event Action<DownloadVM, Window?>? Started;
    /// <summary>A page's own download of this window ended (a player kept open only for it can close).</summary>
    public event Action<Window>? PageSaveEnded;

    private DownloadsVM() => Items.CollectionChanged += (_, _) => Refresh();

    public bool HasAny => Items.Count > 0;
    public int Running => Items.Count(i => i.IsRunning);
    public bool IsRunning => Running > 0;
    public bool HasFinished => Items.Any(i => i.IsFinished);
    /// <summary>How far the running saves are, together (0 to 100).</summary>
    public double Overall { get; private set; }
    public string Tip => Running switch
    {
        0 => "Downloads: the videos saved since BasicMedia opened",
        1 => $"Downloads: saving one video ({Overall:0}%)",
        var n => $"Downloads: saving {n} videos ({Overall:0}%)",
    };
    public string FolderText => Folder;

    /// <summary>Where saved videos go (Settings › Saving videos): Videos\BasicMedia unless another place was picked.</summary>
    public static string Folder => Prefs.Get("save.folder") is { Length: > 0 } f ? f : DefaultFolder;
    public static string DefaultFolder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "BasicMedia");

    internal void Refresh()
    {
        var running = Items.Where(i => i.IsRunning).ToList();
        var total = running.Sum(i => i.Total);
        Overall = running.Count == 0 ? 0 : total > 0 && running.All(i => i.Total > 0)
            ? running.Sum(i => i.Done) * 100.0 / total
            : running.Average(i => i.Percent);
        OnPropertyChanged(nameof(HasAny));
        OnPropertyChanged(nameof(Running));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(HasFinished));
        OnPropertyChanged(nameof(Overall));
        OnPropertyChanged(nameof(Tip));
        OnPropertyChanged(nameof(FolderText)); // a profile has its own place
    }

    public void FolderChanged() => OnPropertyChanged(nameof(FolderText));

    public bool IsSaving(long linkId) => Items.Any(i => i.IsRunning && i.LinkId == linkId);
    public bool HasPageSaves(Window owner) => Items.Any(i => i.IsRunning && i.Op is not null && ReferenceEquals(i.Owner, owner));

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Process.Start("explorer.exe", $"\"{Folder}\"");
        }
        catch (Exception e) { ShellVM.Instance.Toast($"Could not open the folder: {e.Message}", "error"); }
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var i in Items.Where(i => i.IsFinished).ToList()) Items.Remove(i);
    }

    /// <summary>Stops every save and waits a moment for each to throw away what it had (before the app quits).</summary>
    public async Task StopAllAsync(TimeSpan wait)
    {
        var running = Items.Where(i => i.IsRunning).ToList();
        foreach (var i in running) i.StopCommand.Execute(null);
        var until = DateTime.UtcNow + wait;
        while (running.Any(i => i.IsRunning) && DateTime.UtcNow < until) await Task.Delay(100);
    }

    // ---- starting saves --------------------------------------------------------------------------

    /// <summary>Saves web clips' own videos (the catalog's Save the video).</summary>
    public void SaveClips(IEnumerable<ClipVM> clips, Window? from)
    {
        foreach (var c in clips) SaveClip(c, null, from);
    }

    /// <summary>
    /// Saves a web clip's video: the stream it plays straight from its address, else (a site's player, a stream in
    /// pieces) with yt-dlp. <paramref name="plan"/> is how it plays now; without it, it's worked out first.
    /// </summary>
    public DownloadVM? SaveClip(ClipVM clip, PlaybackPlan? plan, Window? from)
    {
        if (!clip.IsWeb || clip.Clip.LinkUrl is not { } link) return null;
        if (clip.Clip.WDownload is { Length: > 0 } saved && File.Exists(saved))
        {
            ShellVM.Instance.Toast("This video is saved on this PC already", "info", "Show", () => { LinkActions.Reveal(saved); return Task.CompletedTask; });
            return null;
        }
        var linkId = clip.Clip.WebItemId;
        if (linkId is long id && Items.FirstOrDefault(i => i.IsRunning && i.LinkId == id) is { } already)
        {
            Started?.Invoke(already, from);
            return already;
        }
        var item = new DownloadVM { Name = clip.Title, From = "from " + HostOf(link), LinkId = linkId, Clip = clip };
        Begin(item, from);
        var folder = Folder;
        var ytdlp = App.Tools.YtDlp;
        var ffmpeg = App.Tools.Ffmpeg;
        _ = RunAsync(item, async (progress, ct) =>
        {
            if (plan is null)
            {
                var web = linkId is long wid ? App.Lib.Web.Get(wid) : null;
                plan = await App.Playback.ResolveAsync(PlayRequest.ForClip(clip.Clip, web), ct);
            }
            if (plan is { Kind: PlayKind.LocalFile, Resolver: "downloaded", Target: { } saved })
                return (saved, "it was saved already", false);
            if (plan is { Kind: PlayKind.DirectStream, Target: { } url } && !IsPieces(plan))
                return (await SaveHttp(url, plan.Headers, folder, clip.Title, null, progress, ct), Linked(linkId), linkId is not null);
            if (ytdlp is not null && PlaybackService.IsHttp(link))
                return (await SaveYtDlp(ytdlp, ffmpeg, link, folder, clip.Title, progress, ct), Linked(linkId), linkId is not null);
            throw new SaveException(plan is { Kind: PlayKind.DirectStream }
                ? "this video streams in pieces (HLS): saving it needs yt-dlp (Settings › Playback › Tools)"
                : "it plays from the site's own player: saving it needs yt-dlp (Settings › Playback › Tools)");
        });
        return item;
    }

    /// <summary>
    /// Saves what the player's own video element plays (its ⋮ menu's Download, or Save video as): the file is copied,
    /// a stream is saved from its address with its headers. <paramref name="chosen"/> is a place picked in a Save as box.
    /// </summary>
    public DownloadVM? SaveSource(ClipVM? clip, StreamSource src, string? chosen, PlaybackPlan? plan, Window? from)
    {
        var folder = Folder;
        var title = clip?.Title ?? System.IO.Path.GetFileNameWithoutExtension(src.File ?? src.Url ?? "video");
        if (src.File is { } file)
        {
            if (chosen is null && clip?.Clip.WDownload is { } savedCopy && string.Equals(savedCopy, file, StringComparison.OrdinalIgnoreCase))
            {
                ShellVM.Instance.Toast("This video is saved on this PC already", "info", "Show", () => { LinkActions.Reveal(file); return Task.CompletedTask; });
                return null;
            }
            var copy = new DownloadVM { Name = System.IO.Path.GetFileName(chosen) is { Length: > 0 } cn ? cn : title, From = "a copy of a file on this PC", Clip = clip };
            Begin(copy, from);
            _ = RunAsync(copy, async (progress, ct) =>
            {
                if (chosen is not null) return (await CopySaver.SaveAsync(file, chosen, progress, ct, overwrite: true), "copied", false);
                var name = SaveFiles.Reserve(folder, title);
                try { return (await CopySaver.SaveAsync(file, System.IO.Path.Combine(folder, name + System.IO.Path.GetExtension(file).ToLowerInvariant()), progress, ct), "copied", false); }
                finally { SaveFiles.Release(folder, name); }
            });
            return copy;
        }
        if (src.Url is not { } url) return null;
        // a stream in pieces (an HLS playlist): saved whole only by yt-dlp, from the clip's link
        if (SaveFiles.IsPlaylist(url) || (plan is not null && plan.Target == url && IsPieces(plan)))
            return clip is { IsWeb: true } ? SaveClip(clip, plan, from) : null;
        // the clip's own stream (what it plays now): saved, it becomes the clip's copy
        var own = clip is { IsWeb: true } && plan is { Kind: PlayKind.DirectStream } && plan.Target == url && !IsPieces(plan);
        var linkId = own ? clip!.Clip.WebItemId : null;
        if (linkId is long id && Items.FirstOrDefault(i => i.IsRunning && i.LinkId == id) is { } already)
        {
            Started?.Invoke(already, from);
            return already;
        }
        var item = new DownloadVM { Name = title, From = "from " + HostOf(url), LinkId = linkId, Clip = clip };
        Begin(item, from);
        _ = RunAsync(item, async (progress, ct) =>
            (await SaveHttp(url, src.Headers, folder, title, chosen, progress, ct), Linked(linkId), linkId is not null));
        return item;
    }

    /// <summary>Follows a file a site's page is saving in the player's browser (a site's own download link).</summary>
    public DownloadVM TrackPage(CoreWebView2DownloadOperation op, string path, Window owner)
    {
        var item = new DownloadVM { Name = System.IO.Path.GetFileName(path), From = "from " + HostOf(op.Uri), Op = op, Owner = owner };
        Begin(item, owner);
        void Ended()
        {
            Refresh();
            PageSaveEnded?.Invoke(owner);
        }
        op.BytesReceivedChanged += (_, _) => item.ReportBytes(op.BytesReceived, (long)(op.TotalBytesToReceive ?? 0));
        op.StateChanged += (_, _) =>
        {
            if (!item.IsRunning) return;
            switch (op.State)
            {
                case CoreWebView2DownloadState.Completed:
                    item.Finish(op.ResultFilePath, "saved");
                    Toast(item);
                    Ended();
                    break;
                case CoreWebView2DownloadState.Interrupted when op.InterruptReason is CoreWebView2DownloadInterruptReason.UserCanceled
                    or CoreWebView2DownloadInterruptReason.UserShutdown:
                    item.Stopped();
                    Ended();
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    item.Fail(Reason(op.InterruptReason));
                    Toast(item);
                    Ended();
                    break;
            }
        };
        return item;
    }

    private void Begin(DownloadVM item, Window? from)
    {
        Items.Insert(0, item);
        while (Items.Count > 40 && Items.LastOrDefault(i => i.IsFinished) is { } old) Items.Remove(old);
        Started?.Invoke(item, from);
    }

    /// <summary>Runs a save off the UI thread, at most three at once; on the way back, the link gets its saved copy.</summary>
    private async Task RunAsync(DownloadVM item, Func<IProgress<SaveProgress>, CancellationToken, Task<(string Path, string Note, bool Link)>> work)
    {
        var progress = new Progress<SaveProgress>(item.Report);
        var waited = false;
        try
        {
            if (!_slots.Wait(0))
            {
                item.Waiting();
                waited = true;
                await _slots.WaitAsync(item.Token);
            }
            if (waited) item.Status = "Getting ready…";
            try
            {
                var (path, note, link) = await Task.Run(() => work(progress, item.Token));
                if (link && item.LinkId is long id)
                {
                    App.Lib.Web.SetDownload(id, path, "done");
                    if (item.Clip is { } c) c.Clip.WDownload = path;
                }
                item.Finish(path, note);
                Toast(item);
            }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) when (item.Token.IsCancellationRequested) { item.Stopped(); }
        catch (SaveException e) { item.Fail(e.Message); Toast(item); }
        catch (Exception e)
        {
            App.Log(e);
            item.Fail(e.Message);
            Toast(item);
        }
        finally { Refresh(); }
    }

    private static string Linked(long? linkId) => linkId is null ? "saved" : "saved · it plays from this PC now";

    private static async Task<string> SaveHttp(string url, IReadOnlyDictionary<string, string>? headers, string folder, string title, string? chosen,
        IProgress<SaveProgress> progress, CancellationToken ct)
    {
        if (chosen is not null) return await HttpSaver.SaveAsync(url, headers, _ => chosen, progress, ct, overwrite: true);
        var name = SaveFiles.Reserve(folder, title);
        try { return await HttpSaver.SaveAsync(url, headers, mime => System.IO.Path.Combine(folder, name + SaveFiles.ExtFor(mime, url)), progress, ct); }
        finally { SaveFiles.Release(folder, name); }
    }

    private static async Task<string> SaveYtDlp(string exe, string? ffmpeg, string link, string folder, string title, IProgress<SaveProgress> progress, CancellationToken ct)
    {
        var name = SaveFiles.Reserve(folder, title);
        try { return await YtDlpSaver.SaveAsync(exe, ffmpeg, link, folder, name, progress, ct); }
        finally { SaveFiles.Release(folder, name); }
    }

    /// <summary>A stream that comes in pieces (HLS): a plain save can't put it together.</summary>
    private static bool IsPieces(PlaybackPlan plan) => plan.Resolver.Contains("HLS", StringComparison.Ordinal) || SaveFiles.IsPlaylist(plan.Target);

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0
        ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : "the web";

    private static void Toast(DownloadVM item)
    {
        if (item.IsDone && item.Path is { } p)
            ShellVM.Instance.Toast($"Saved “{item.Name}”", "ok", "Show", () => { LinkActions.Reveal(p); return Task.CompletedTask; });
        else if (item.State == "failed")
            ShellVM.Instance.Toast($"“{LinkActions.Short(item.Name, 40)}” wasn't saved: {item.Status["Couldn't save it: ".Length..]}", "error");
    }

    private static string Reason(CoreWebView2DownloadInterruptReason r) => r switch
    {
        CoreWebView2DownloadInterruptReason.FileNoSpace => "the drive is full",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "the folder can't be written to",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "the file's name is too long",
        CoreWebView2DownloadInterruptReason.FileMalicious or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "Windows flagged the file as unsafe",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "a policy on this PC blocks it",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkDisconnected => "the connection dropped",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "the site stopped answering",
        CoreWebView2DownloadInterruptReason.ServerForbidden or CoreWebView2DownloadInterruptReason.ServerUnauthorized => "the site refused it",
        CoreWebView2DownloadInterruptReason.ServerBadContent => "the site doesn't have it any more",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "the browser's download stopped working",
        _ => "the download was cut off (" + r + ")",
    };
}
