using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using BasicMedia.Core.Data;
using BasicMedia.Core.Updates;
using BasicMedia.Desktop.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>
/// App updates from GitHub releases. Checks on startup (can be turned off) and on demand; downloads the
/// "-win-x64.zip" asset, verifies its SHA-256, unpacks it into Data\cache\update and restarts into the new
/// version, which copies itself over the app folder (see <see cref="UpdateRunner"/>). Data and Tools are kept.
/// </summary>
public sealed partial class UpdatesVM : ObservableObject
{
    public static UpdatesVM Instance { get; } = new();

    public static SemVer CurrentVersion { get; } = SemVer.Parse(
        typeof(UpdatesVM).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(UpdatesVM).Assembly.GetName().Version?.ToString(3));

    /// <summary>owner/repo baked in at build time (Directory.Build.props → UpdateRepo); the setting "updates.repo" overrides it.</summary>
    public static string DefaultRepo { get; } = typeof(UpdatesVM).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "";

    private static string UserAgent => $"BasicMedia-Desktop/{CurrentVersion}";
    private static string UpdateDir => Path.Combine(App.Paths.CacheDir, "update");
    private static string ExeName => Path.GetFileName(Environment.ProcessPath ?? "BasicMedia.exe");
    private static void Log(string line) => UpdateLog.Write(App.Paths.DataDir, line);

    private bool _loaded;
    private CancellationTokenSource? _cts;
    private (string Tag, string Root)? _staged;

    public string CurrentText => $"v{CurrentVersion}";
    public string Repo => App.Lib.Settings.Get("updates.repo") is { Length: > 0 } r ? r : DefaultRepo;
    public string SourceText => Repo.Length == 0 ? "No update source is set." : UpdateService.IsFeedFile(Repo) ? $"Test feed: {Repo}" : $"github.com/{Repo} · releases";

    [ObservableProperty] private bool _autoCheck = true;
    [ObservableProperty] private bool _includePrerelease;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanInstall), nameof(CanCheck))] private bool _busy;
    [ObservableProperty] private bool _downloading;
    /// <summary>The installer was started and this app waits for it to report in (indeterminate progress).</summary>
    [ObservableProperty] private bool _waiting;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _lastChecked = "";
    [ObservableProperty] private string? _blockReason;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(CanInstall), nameof(ShowBanner), nameof(BannerText), nameof(AvailableTitle), nameof(AvailableMeta), nameof(Notes), nameof(InstallText))]
    private ReleaseInfo? _available;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowBanner))] private string? _skipped;

    public bool HasUpdate => Available is not null;
    public bool CanCheck => !Busy;
    public bool CanInstall => HasUpdate && !Busy && BlockReason is null;
    public bool ShowBanner => Available is not null && Available.Tag != Skipped;
    public string BannerText => Available is null ? "" : $"Update to v{Available.Version}";
    public string AvailableTitle => Available is null ? "" : $"Version {Available.Version} is available";
    public string InstallText => _staged is { } s && s.Tag == Available?.Tag ? "Install and restart" : "Download and install";

    public string AvailableMeta
    {
        get
        {
            if (Available is not { } r) return "";
            var parts = new List<string> { $"you have v{CurrentVersion}" };
            if (r.Prerelease) parts.Add("pre-release");
            if (DateTimeOffset.TryParse(r.PublishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) parts.Add($"published {at.ToLocalTime():d MMM yyyy}");
            if (r.Package.Size > 0) parts.Add($"{r.Package.Size / 1048576.0:0} MB download");
            return string.Join(" · ", parts);
        }
    }

    public string Notes
    {
        get
        {
            var body = (Available?.Notes ?? "").Replace("\r", "").Trim();
            if (body.Length == 0) return "No release notes.";
            return body.Length > 1600 ? body[..1600].TrimEnd() + " …" : body;
        }
    }

    /// <summary>Read the settings; called once the library is open.</summary>
    public void Load()
    {
        var s = App.Lib.Settings;
        AutoCheck = s.Get("updates.autoCheck") != "false";
        IncludePrerelease = s.Get("updates.prerelease") == "true";
        Skipped = s.Get("updates.skip");
        LastChecked = s.Get("updates.lastCheck") is { } last ? $"Last checked {Iso.Ago(last)}" : "";
#if DEBUG
        BlockReason = "This is a development build, so updates are not installed here. Install them into a published copy (publish.ps1 or a GitHub release).";
#else
        BlockReason = CanWrite(App.Paths.AppDir) ? null : "The app folder is read-only (for example under Program Files). Move the app folder somewhere you can write to, then update.";
#endif
        _loaded = true;
        OnPropertyChanged(nameof(Repo));
        OnPropertyChanged(nameof(SourceText));
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".update-probe-{Environment.ProcessId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    partial void OnAutoCheckChanged(bool value) { if (_loaded) App.Lib.Settings.Set("updates.autoCheck", value ? "true" : "false"); }

    partial void OnIncludePrereleaseChanged(bool value)
    {
        if (!_loaded) return;
        App.Lib.Settings.Set("updates.prerelease", value ? "true" : "false");
        _ = CheckAsync(manual: true);
    }

    public async Task StartupCheckAsync()
    {
        if (!AutoCheck || App.Args.DevShot is not null || App.Args.Offline || Repo.Length == 0) return;
        await Task.Delay(TimeSpan.FromSeconds(4));
        await CheckAsync(manual: false);
    }

    [RelayCommand] private Task Check() => CheckAsync(manual: true);

    private async Task CheckAsync(bool manual)
    {
        if (Busy) return;
        if (Repo.Length == 0) { if (manual) Status = "No update source is set."; return; }
        Busy = true;
        Status = "Checking for updates…";
        try
        {
            var latest = await new UpdateService(Repo, UserAgent).GetLatestAsync(IncludePrerelease);
            App.Lib.Settings.Set("updates.lastCheck", Db.Now());
            LastChecked = "Last checked just now";
            if (latest is null || latest.Version <= CurrentVersion)
            {
                Available = null;
                Status = latest is null ? "No releases are published yet." : $"You have the latest version (v{CurrentVersion}).";
            }
            else
            {
                if (Available?.Tag != latest.Tag) Log($"v{CurrentVersion}: found {latest.Tag} ({latest.Package.Name}, {latest.Package.Size / 1048576.0:0.0} MB).");
                Available = latest;
                Status = "";
                if (!manual && ShowBanner) ShellVM.Instance.Toast($"BasicMedia {latest.Version} is available. See Settings › Updates.");
            }
        }
        catch (Exception e)
        {
            Status = manual ? (e is UpdateException ? e.Message : $"The update check failed: {e.Message}") : "";
            if (manual) Log($"Update check failed: {e.Message}");
            if (e is not UpdateException) App.Log(e);
        }
        finally { Busy = false; }
    }

    [RelayCommand] private Task Install() => InstallCore(confirm: true);

    /// <summary><c>--update</c>: check, then install the newest release without asking.</summary>
    public async Task InstallLatestAsync()
    {
        await CheckAsync(manual: true);
        if (Available is null) { ShellVM.Instance.Toast(Status.Length > 0 ? Status : "No update is available."); return; }
        if (BlockReason is not null) { ShellVM.Instance.Toast(BlockReason, "error"); return; }
        await InstallCore(confirm: false);
    }

    private async Task InstallCore(bool confirm)
    {
        if (!CanInstall || Available is not { } rel) return;
        Busy = true;
        Downloading = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        try
        {
            string root;
            if (_staged is { } st && st.Tag == rel.Tag && File.Exists(Path.Combine(st.Root, ExeName))) root = st.Root;
            else
            {
                Status = "Downloading…";
                var progress = new Progress<(long Done, long Total)>(p =>
                {
                    Progress = p.Total > 0 ? (double)p.Done / p.Total : 0;
                    Status = p.Total > 0 ? $"Downloading… {MediaFileVM.Bytes(p.Done)} of {MediaFileVM.Bytes(p.Total)}" : $"Downloading… {MediaFileVM.Bytes(p.Done)}";
                });
                Log($"Downloading {rel.Package.Name}.");
                var sw = Stopwatch.StartNew();
                var zip = await new UpdateService(Repo, UserAgent).DownloadAsync(rel, UpdateDir, progress, _cts.Token);
                Log($"Downloaded and verified (SHA-256) in {sw.Elapsed.TotalSeconds:0.0} s.");
                Status = "Unpacking…";
                Progress = 1;
                var staging = Path.Combine(UpdateDir, $"v{rel.Version}");
                sw.Restart();
                root = await Task.Run(() => UpdateService.Extract(zip, staging, ExeName));
                Log($"Unpacked in {sw.Elapsed.TotalSeconds:0.0} s.");
                try { File.Delete(zip); } catch { }
                _staged = (rel.Tag, root);
                OnPropertyChanged(nameof(InstallText));
            }
            Downloading = false;
            Status = $"Version {rel.Version} is ready to install.";
            var restart = !confirm || await Dialogs.Show($"Install version {rel.Version}?",
                Dialogs.Para("BasicMedia closes, installs the new version and opens again (a few seconds). Your library, images, settings and tools are kept. The replaced files are kept in Data\\cache\\update until the next update."),
                "Restart and install", "Later");
            if (!restart) { Status = $"Version {rel.Version} is downloaded. Click “{InstallText}” when you are ready."; return; }
            await LaunchAsync(root, rel, _cts.Token);
        }
        catch (OperationCanceledException) { Status = "Update cancelled."; Log("Update cancelled."); }
        catch (Exception e)
        {
            Status = e is UpdateException ? e.Message : $"The update failed: {e.Message}";
            Log($"Update failed: {e.Message}");
            App.Log(e);
        }
        finally
        {
            Busy = false;
            Downloading = false;
            Waiting = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// Starts the new version's exe in installer mode and closes this app once it reports in (a named event, see
    /// <see cref="UpdateRunner"/>). Antivirus programs can hold a new, unsigned exe for a minute before it runs; until
    /// the installer shows its window this app stays open, says what is happening and can still cancel.
    /// </summary>
    private async Task LaunchAsync(string root, ReleaseInfo rel, CancellationToken ct)
    {
        var readyName = $"BasicMedia.UpdateReady.{Environment.ProcessId}.{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
        var psi = new ProcessStartInfo(Path.Combine(root, ExeName)) { UseShellExecute = false, WorkingDirectory = root };
        string[] args =
        [
            UpdateRunner.Flag, "--source", root, "--target", App.Paths.AppDir, "--pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            "--data", App.Paths.DataDir, "--from", CurrentVersion.ToString(), "--to", rel.Version.ToString(), "--exe", ExeName, "--ready", readyName,
        ];
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (App.Args.Data is { } keep) { psi.ArgumentList.Add("--keep-data"); psi.ArgumentList.Add(Path.GetFullPath(keep)); }

        Log($"Starting the installer {psi.FileName}.");
        Status = "Starting the installer…";
        Downloading = true;
        Waiting = true;
        using var runner = Process.Start(psi) ?? throw new UpdateException("The installer could not be started.");
        var sw = Stopwatch.StartNew();
        while (!ready.WaitOne(0))
        {
            if (runner.HasExited)
            {
                Log($"The installer closed (exit code {runner.ExitCode}) before it reported in.");
                throw new UpdateException("The installer closed before it could start. Details are in Data\\logs\\update.log.");
            }
            if (ct.IsCancellationRequested)
            {
                // Safe: the installer changes nothing until this app has exited.
                try { runner.Kill(); } catch { }
                Log("Cancelled while waiting for the installer; it was stopped before changing anything.");
                throw new OperationCanceledException(ct);
            }
            if (sw.Elapsed > TimeSpan.FromMinutes(3))
            {
                Log("The installer did not report in within 3 min; closing anyway so it can continue.");
                break;
            }
            if (sw.Elapsed > TimeSpan.FromSeconds(3))
                Status = $"Waiting for the installer to start ({sw.Elapsed.TotalSeconds:0} s)… Antivirus programs sometimes check a new version before it runs; this can take a minute.";
            await Task.Delay(250, CancellationToken.None);
        }
        Log($"The installer reported in after {sw.Elapsed.TotalSeconds:0.0} s; v{CurrentVersion} closes.");
        Application.Current.Shutdown();
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void Skip()
    {
        if (Available is null) return;
        Skipped = Available.Tag;
        App.Lib.Settings.Set("updates.skip", Skipped);
        Status = $"Version {Available.Version} is skipped. The next newer version is offered again.";
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        var url = Available?.PageUrl is { Length: > 0 } u ? u : UpdateService.IsFeedFile(Repo) || Repo.Length == 0 ? null : $"https://github.com/{Repo}/releases";
        if (url is not null) WebLinksVM.OpenExternal(url);
    }

    /// <summary>After a restart: report how the last update went and tidy the update folder (keeps the newest backup).</summary>
    public void AfterStartup()
    {
        var dir = UpdateDir;
        var result = Path.Combine(dir, UpdateRunner.ResultFile);
        if (File.Exists(result))
        {
            try
            {
                var r = JsonSerializer.Deserialize<UpdateRunner.Result>(File.ReadAllText(result));
                File.Delete(result);
                if (r is not null)
                {
                    if (r.Ok) ShellVM.Instance.Toast($"Updated to version {r.To}.", "ok");
                    else ShellVM.Instance.Toast($"The update to {r.To} did not install, so version {r.From} was kept. {r.Error}", "error");
                }
            }
            catch (Exception e) { App.Log(e); }
        }
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                var backups = Directory.GetDirectories(dir, "backup-*").Select(d => new DirectoryInfo(d)).OrderByDescending(d => d.CreationTimeUtc).ToList();
                foreach (var old in backups.Skip(1)) TryDelete(old.FullName);
                foreach (var staging in Directory.GetDirectories(dir, "v*")) TryDelete(staging);
                foreach (var f in Directory.GetFiles(dir, "*.zip*")) try { File.Delete(f); } catch { }
            }
            catch { }
        });
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* still in use (the installer may be exiting); next start */ }
    }
}
