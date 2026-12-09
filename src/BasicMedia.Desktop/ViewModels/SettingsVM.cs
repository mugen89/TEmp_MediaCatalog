using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Playback;
using BasicMedia.Core.Updates;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class ThemeSwatchVM(Palette p) : ObservableObject
{
    public Palette Palette { get; } = p;
    public string Name => Palette.Name;
    public Brush Bg { get; } = Freeze(p.Bg);
    public Brush Surface { get; } = Freeze(p.Surface2);
    public Brush Surface3 { get; } = Freeze(p.Surface3);
    public Brush Accent { get; } = Freeze(p.Accent);
    public Brush Text { get; } = Freeze(p.Text);
    public Brush Dim { get; } = Freeze(p.TextMute);
    public Brush Border { get; } = Freeze(p.BorderStrong);
    [ObservableProperty] private bool _isCurrent;

    private static Brush Freeze(string hex)
    {
        var b = new SolidColorBrush(Palette.C(hex));
        b.Freeze();
        return b;
    }
}

public sealed partial class EmbedRuleVM : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _pattern = "";
    [ObservableProperty] private string _embed = "";
    [ObservableProperty] private bool _enabled = true;
    public EmbedRule ToRule() => new() { Name = Name, Pattern = Pattern, Embed = Embed, Enabled = Enabled };
}

public sealed partial class SettingsVM : PageVM
{
    public override string NavKey => "settings";
    public override string Title => "Settings";

    public ObservableCollection<ThemeSwatchVM> DarkThemes { get; } = [];
    public ObservableCollection<ThemeSwatchVM> LightThemes { get; } = [];
    public ObservableCollection<EmbedRuleVM> Rules { get; } = [];
    public IReadOnlyList<EmbedRule> BuiltInRules => EmbedRule.BuiltIn;

    [ObservableProperty] private bool _themeForProfile;
    [ObservableProperty] private string _storageText = "";
    [ObservableProperty] private string _testUrl = "";
    [ObservableProperty] private string _testResult = "";
    [ObservableProperty] private bool _autoNext = true;
    [ObservableProperty] private bool _blockAds = true;
    [ObservableProperty] private bool _focusVideo = true;
    [ObservableProperty] private string _customBlock = "";
    [ObservableProperty] private string _blockLists = "";
    [ObservableProperty] private string _blockStatus = "";
    [ObservableProperty] private bool _blockBusy;
    [ObservableProperty] private string _ytDlpVersion = "";
    [ObservableProperty] private string _ytDlpStatus = "";
    [ObservableProperty] private bool _ytDlpBusy;
    [ObservableProperty] private string _fileRefsText = "";
    [ObservableProperty] private bool _devBusy;
    [ObservableProperty] private string _picturesText = "";
    [ObservableProperty] private string _sealText = "";
    [ObservableProperty] private string _sealButton = "Encrypt pictures…";
    [ObservableProperty] private bool _hasPlainPictures;
    private bool _loading;

    public string DataDir => App.Paths.DataDir;
    public string PortableText => App.Paths.IsPortable
        ? "Portable: everything is stored next to the app. Copy the whole folder to move or back up your library."
        : "The app folder is read-only, so data is stored in your user profile instead.";
    public string ToolsDir => App.Paths.ToolsDir;
    public string FfmpegText => App.Tools.Ffmpeg ?? "not found";
    public string FfprobeText => App.Tools.Ffprobe ?? "not found";
    public string YtDlpText => App.Tools.YtDlp is { } y ? YtDlpVersion.Length > 0 ? $"{y}  ·  {YtDlpVersion}" : y : "not found";
    public bool HasYtDlp => App.Tools.YtDlp is not null;
    /// <summary>The app keeps its own copy in Tools (it wins over one on PATH); the button gets or updates that copy.</summary>
    public string YtDlpButton => File.Exists(Path.Combine(App.Paths.ToolsDir, YtDlpInstaller.AssetName)) ? "Update yt-dlp" : "Get yt-dlp";
    public string BuiltInBlockText => $"A built-in list of {AdBlockList.BuiltIn.Length} common ad, pop-up and tracking networks is always used. Add your own domains (one per line; hosts-file lines and ||domain^ rules work too) and the addresses of filter lists to download (domain lists, hosts files or adblock lists). Lists are refreshed weekly while the player is used.";
    public string ProfileName => Shell.Profile?.Name ?? "";
    public UpdatesVM Updates => UpdatesVM.Instance;

    public override async Task ActivateAsync()
    {
        var current = ThemeManager.Current.Id;
        ThemeForProfile = Shell.Profile?.Theme is not null;
        DarkThemes.Clear();
        LightThemes.Clear();
        foreach (var p in Palettes.All)
            (p.IsDark ? DarkThemes : LightThemes).Add(new ThemeSwatchVM(p) { IsCurrent = p.Id == current });
        Rules.Clear();
        foreach (var r in Lib.Settings.GetJson<List<EmbedRule>>("playback.embedRules") ?? [])
            Rules.Add(new EmbedRuleVM { Name = r.Name, Pattern = r.Pattern, Embed = r.Embed, Enabled = r.Enabled });
        _loading = true;
        AutoNext = Lib.Settings.Get("player.autoNext") != "false";
        BlockAds = AdBlocker.Enabled;
        FocusVideo = Lib.Settings.Get("player.focusVideo") != "false";
        CustomBlock = Lib.Settings.Get(AdBlocker.CustomKey) ?? "";
        BlockLists = Lib.Settings.Get(AdBlocker.ListsKey) ?? "";
        _loading = false;
        BlockStatus = BlockSummary();
        _ = LoadYtDlpVersion();
        _ = LoadFileRefs();
        _ = LoadPictures();
        var paths = App.Paths;
        StorageText = "Measuring…";
        StorageText = await Task.Run(() =>
        {
            long Size(string dir) => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
            var db = File.Exists(paths.DbPath) ? new FileInfo(paths.DbPath).Length : 0;
            return $"Library {MediaFileVM.Bytes(db)} · images {MediaFileVM.Bytes(Size(paths.AssetsDir))} · cache {MediaFileVM.Bytes(Size(paths.CacheDir))}";
        });
    }

    [RelayCommand]
    private void ApplyTheme(ThemeSwatchVM s)
    {
        if (ThemeForProfile && Shell.Profile is { } p)
        {
            p.Theme = s.Palette.Id;
            Lib.Profiles.Update(p);
        }
        else
        {
            Lib.Settings.Set("ui.theme", s.Palette.Id);
            if (Shell.Profile is { Theme: not null } p2) { p2.Theme = null; Lib.Profiles.Update(p2); }
        }
        ThemeManager.Apply(s.Palette.Id);
        foreach (var x in DarkThemes.Concat(LightThemes)) x.IsCurrent = x == s;
    }

    partial void OnThemeForProfileChanged(bool value)
    {
        if (value || Shell.Profile is not { Theme: not null } p) return;
        p.Theme = null;
        Lib.Profiles.Update(p);
        Shell.ApplyTheme();
    }

    partial void OnAutoNextChanged(bool value) => Lib.Settings.Set("player.autoNext", value ? "true" : "false");

    partial void OnBlockAdsChanged(bool value)
    {
        if (_loading) return;
        Lib.Settings.Set(AdBlocker.EnabledKey, value ? "true" : "false");
        AdBlocker.Invalidate();
    }

    partial void OnFocusVideoChanged(bool value)
    {
        if (!_loading) Lib.Settings.Set("player.focusVideo", value ? "true" : "false");
    }

    partial void OnYtDlpVersionChanged(string value) => OnPropertyChanged(nameof(YtDlpText));

    private string BlockSummary()
    {
        var updated = Lib.Settings.Get(AdBlocker.UpdatedKey) is { } u && Core.Data.Iso.Ago(u) is { Length: > 0 } ago ? $" Lists updated {ago}." : "";
        return $"{AdBlocker.List.Count:N0} domains blocked.{updated}";
    }

    [RelayCommand]
    private async Task SaveBlocking()
    {
        var custom = CustomBlock.Trim();
        var bad = BlockLists.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(u => !(Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme is "http" or "https")).ToList();
        if (bad.Count > 0) { Shell.Toast($"Not a web address: {bad[0]}", "error"); return; }
        var listsChanged = (Lib.Settings.Get(AdBlocker.ListsKey) ?? "") != BlockLists.Trim();
        Lib.Settings.Set(AdBlocker.CustomKey, custom);
        Lib.Settings.Set(AdBlocker.ListsKey, BlockLists.Trim());
        AdBlocker.Invalidate();
        Shell.Toast("Blocking saved", "ok");
        if (listsChanged && AdBlocker.ListUrls().Count > 0) await UpdateLists(false);
        else BlockStatus = BlockSummary();
    }

    [RelayCommand]
    private async Task UpdateListsNow() => await UpdateLists(true);

    private async Task UpdateLists(bool force)
    {
        if (BlockBusy) return;
        if (AdBlocker.ListUrls().Count == 0) { BlockStatus = BlockSummary() + " No filter lists to download."; return; }
        BlockBusy = true;
        BlockStatus = "Downloading the filter lists…";
        try { BlockStatus = await AdBlocker.UpdateListsAsync(force); }
        catch (Exception e) { App.Log(e); BlockStatus = e.Message; }
        finally { BlockBusy = false; }
    }

    private async Task LoadYtDlpVersion()
    {
        YtDlpVersion = App.Tools.YtDlp is { } exe ? await YtDlpInstaller.VersionAsync(exe) ?? "does not run" : "";
    }

    [RelayCommand]
    private async Task InstallYtDlp()
    {
        if (YtDlpBusy) return;
        YtDlpBusy = true;
        YtDlpStatus = "Looking for the latest release…";
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
                YtDlpStatus = p.Total > 0 ? $"Downloading… {p.Done * 100 / p.Total}% of {MediaFileVM.Bytes(p.Total)}" : $"Downloading… {MediaFileVM.Bytes(p.Done)}");
            var tag = await YtDlpInstaller.InstallAsync(App.Paths.ToolsDir, UpdatesVM.UserAgent, progress);
            YtDlpStatus = $"Installed yt-dlp {tag} (checksum verified).";
            RefreshTools();
        }
        catch (Exception e)
        {
            App.Log(e);
            YtDlpStatus = e.Message;
        }
        finally { YtDlpBusy = false; }
    }

    [RelayCommand]
    private async Task EditProfile()
    {
        if (Shell.Profile is null) return;
        if (await ProfileEditor.EditAsync(Shell.Profile))
        {
            Shell.RefreshProfile();
            Shell.ApplyTheme();
            await ActivateAsync();
        }
    }

    [RelayCommand] private async Task ManageCategories() => await CategoryManager.ShowAsync(ProfileId);

    [RelayCommand] private void OpenDataFolder() => OpenFolder(App.Paths.DataDir);

    [RelayCommand] private static void YouTubeSignIn() => SignInWindow.Open(null, System.Windows.Application.Current.MainWindow);

    // ---- developer tools ----------------------------------------------------------------------

    private async Task LoadFileRefs()
    {
        var n = await Task.Run(() => Lib.FileRefs.Count());
        FileRefsText = n.Clips + n.DumpFiles + n.Folders == 0
            ? "No catalog or playlist plays a file, the Dump has no files and the folder list is empty."
            : $"{LinkActions.Count(n.Clips, "clip plays", "clips play")} a file ({n.CatalogClips:N0} in catalogs, {n.PlaylistClips:N0} in playlists) · "
              + $"{n.DumpFiles:N0} on the Dump · {LinkActions.Count(n.Folders, "folder", "folders")} with {n.IndexedFiles:N0} files scanned. Links are not affected.";
    }

    /// <summary>
    /// Takes every file out of the library, in all profiles, so files can be connected again from scratch. Files on
    /// disk are never touched; links stay. A copy of the library is saved first.
    /// </summary>
    [RelayCommand]
    private async Task RemoveAllFiles()
    {
        if (DevBusy) return;
        var n = await Task.Run(() => Lib.FileRefs.Count());
        if (n.Clips + n.DumpFiles + n.Folders == 0)
        {
            await Dialogs.Info("Nothing to remove", "No catalog or playlist plays a file, the Dump has no files and the folder list is empty.");
            return;
        }
        var f = new Form();
        f.Note("This takes files out of the library in every profile, so you can connect them again from scratch. The files on disk are not touched and links are kept. A copy of the library is saved in the backups folder first.");
        var clips = f.Check($"File clips: {n.CatalogClips:N0} in catalogs, {n.PlaylistClips:N0} in playlists", n.Clips > 0,
            "Their ratings, notes, screenshots and bookmarks go with them. Catalogs themselves stay, with their galleries.");
        var dump = f.Check($"Files on the Dump: {n.DumpFiles:N0}", n.DumpFiles > 0);
        var folders = f.Check($"The folder list: {LinkActions.Count(n.Folders, "folder", "folders")}, {n.IndexedFiles:N0} files scanned", false,
            "Leave this off to keep your folders; you can scan them again to list their files.");
        if (!await Dialogs.Show("Remove all files?", f.Panel, "Remove", danger: true, width: 580,
                validate: () => clips() || dump() || folders())) return;
        bool c = clips(), d = dump(), fo = folders();
        DevBusy = true;
        try
        {
            var (backup, done) = await Task.Run(() =>
            {
                var b = Lib.FileRefs.Backup("before-removing-files");
                return (b, Lib.FileRefs.RemoveAll(c, d, fo));
            });
            Shell.RefreshDumpCount();
            var parts = new List<string>();
            if (c) parts.Add(LinkActions.Count(done.Clips, "file clip", "file clips"));
            if (d) parts.Add(LinkActions.Count(done.DumpFiles, "file from the Dump", "files from the Dump"));
            if (fo) parts.Add(LinkActions.Count(done.Folders, "folder", "folders"));
            Shell.Toast($"Removed {string.Join(", ", parts)}. A copy of the library was saved first.", "ok", "Show the copy", () =>
            {
                LinkActions.Reveal(backup);
                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not remove the files: {e.Message}", "error");
        }
        finally
        {
            DevBusy = false;
            await LoadFileRefs();
        }
    }

    // ---- pictures -----------------------------------------------------------------------------

    private async Task LoadPictures()
    {
        VaultCounts n;
        try { n = await Task.Run(() => Lib.Vault.Count()); }
        catch (Exception e)
        {
            App.Log(e);
            PicturesText = SealText = $"Could not check the pictures: {e.Message}";
            return;
        }
        var foreign = n.Foreign == 0 ? "" : $" {LinkActions.Count(n.Foreign, "picture was", "pictures were")} encrypted with a key this library doesn't have, so they can't be shown.";
        PicturesText = n.Total == 0
            ? "Pictures are encrypted as they're added: only BasicMedia can open them. Export makes copies you can open anywhere."
            : n.Plain == 0
                ? $"All {LinkActions.Count(n.Sealed, "picture is", "pictures are")} encrypted: only BasicMedia can open them. Export makes copies you can open anywhere.{foreign}"
                : $"{n.Sealed:N0} of {LinkActions.Count(n.Total, "picture is", "pictures are")} encrypted; {n.Plain:N0} from before can still be opened by other apps (Developer tools › Encrypt pictures).{foreign}";
        HasPlainPictures = n.Plain > 0;
        SealButton = n.Plain > 0 ? $"Encrypt {LinkActions.Count(n.Plain, "picture", "pictures")}…" : "Encrypt pictures…";
        SealText = n.Plain > 0
            ? $"{LinkActions.Count(n.Plain, "picture", "pictures")} ({MediaFileVM.Bytes(n.PlainBytes)}) from before encryption can still be opened by other apps. New pictures are encrypted as they're added."
            : "Every picture is encrypted (gallery, covers, screenshots and link thumbnails). New ones are encrypted as they're added.";
    }

    /// <summary>Seal the pictures added before encryption existed. Files are replaced one by one, each only after its sealed copy checks out.</summary>
    [RelayCommand]
    private async Task SealPictures()
    {
        if (DevBusy) return;
        var n = await Task.Run(() => Lib.Vault.Count());
        if (n.Plain == 0)
        {
            await Dialogs.Info("Nothing to encrypt", "Every picture is already encrypted.");
            await LoadPictures();
            return;
        }
        var f = new Form();
        f.Note($"{LinkActions.Count(n.Plain, "picture", "pictures")} ({MediaFileVM.Bytes(n.PlainBytes)}) were added before encryption, so other apps can still open them. " +
               "Each one is encrypted into a copy, the copy is checked, and only then does it replace the original. Afterwards only BasicMedia can open them; " +
               "Export pictures (Settings › Storage) makes copies you can open anywhere.");
        f.Note($"The key is kept in library.db and in {Path.GetFileName(Lib.Vault.KeyFile)} in the data folder. Keep them with the library: the pictures can't be opened without the key.");
        if (!await Dialogs.Show("Encrypt the pictures?", f.Panel, "Encrypt", width: 580)) return;
        DevBusy = true;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p => SealText = $"Encrypting… {p.Done:N0} / {p.Total:N0}");
            var r = await Task.Run(() => Lib.Vault.SealAll(progress));
            foreach (var e in r.Errors) App.Log(new IOException("Encrypt pictures: " + e));
            Shell.Toast(r.Failed == 0
                    ? $"Encrypted {LinkActions.Count(r.Sealed, "picture", "pictures")}"
                    : $"Encrypted {LinkActions.Count(r.Sealed, "picture", "pictures")}; {r.Failed:N0} could not be encrypted and were left as they were (details in the log)",
                r.Failed == 0 ? "ok" : "error");
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not encrypt the pictures: {e.Message}", "error");
        }
        finally
        {
            DevBusy = false;
            await LoadPictures();
        }
    }

    [RelayCommand]
    private async Task ExportPictures()
    {
        try { await PictureExport.ExportProfileAsync(s => PicturesText = s); }
        finally { await LoadPictures(); }
    }

    [RelayCommand]
    private void OpenToolsFolder()
    {
        Directory.CreateDirectory(App.Paths.ToolsDir);
        OpenFolder(App.Paths.ToolsDir);
    }

    [RelayCommand]
    private void RefreshTools()
    {
        App.Tools.Reset();
        OnPropertyChanged(nameof(FfmpegText));
        OnPropertyChanged(nameof(FfprobeText));
        OnPropertyChanged(nameof(YtDlpText));
        OnPropertyChanged(nameof(HasYtDlp));
        OnPropertyChanged(nameof(YtDlpButton));
        _ = LoadYtDlpVersion();
    }

    private static void OpenFolder(string dir)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); } catch { }
    }

    [RelayCommand] private void AddRule() => Rules.Add(new EmbedRuleVM { Name = "New rule", Pattern = @"example\.com/video/(?<id>\w+)", Embed = "https://example.com/embed/{id}" });
    [RelayCommand] private void RemoveRule(EmbedRuleVM r) => Rules.Remove(r);

    [RelayCommand]
    private void SaveRules()
    {
        Lib.Settings.SetJson("playback.embedRules", Rules.Select(r => r.ToRule()).ToList());
        Shell.Toast("Embed rules saved", "ok");
    }

    [RelayCommand]
    private async Task TestPlayback()
    {
        var url = TestUrl.Trim();
        if (url.Length == 0) return;
        TestResult = "Resolving…";
        try
        {
            Lib.Settings.SetJson("playback.embedRules", Rules.Select(r => r.ToRule()).ToList());
            var plan = await App.Playback.ResolveAsync(new PlayRequest { Url = url });
            TestResult = $"{plan.Kind} via {plan.Resolver}{(plan.Target is { } t && t != url ? $"\n{t}" : "")}{(plan.Note is { } n ? $"\n{n}" : "")}";
        }
        catch (Exception e) { TestResult = e.Message; }
    }
}
