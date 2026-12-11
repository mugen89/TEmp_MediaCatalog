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
    [ObservableProperty] private string _rankingsText = "";
    [ObservableProperty] private bool _devBusy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanCleanMissing))] private bool _maintBusy;
    public bool CanCleanMissing => !MaintBusy;
    [ObservableProperty] private string _missingText =
        "Clips, Dump files and folder entries whose file is gone: moved, renamed or deleted outside BasicMedia. Files on a drive that isn't connected are left alone.";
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
        _ = LoadRankings();
        _ = LoadPictures();
        _ = LoadStore();
        var paths = App.Paths;
        StorageText = "Measuring…";
        StorageText = await Task.Run(() =>
        {
            long Size(string dir) => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
            var db = File.Exists(paths.DbPath) ? new FileInfo(paths.DbPath).Length : 0;
            var assets = Size(paths.AssetsDir);
            long comics = 0;
            try { comics = Lib.Vault.Count().ChapterBytes; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return $"Library {MediaFileVM.Bytes(db)} · pictures {MediaFileVM.Bytes(assets - comics)}" + (comics > 0 ? $" · comics {MediaFileVM.Bytes(comics)}" : "")
                   + $" · cache {MediaFileVM.Bytes(Size(paths.CacheDir))}";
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

    // ---- comics: looking for new chapters -------------------------------------------------------------

    public IEnumerable<KeyValuePair<string, string>> ComicCheckChoices => [new("week", "Once a week"), new("day", "Once a day"), new("off", "Only when I ask")];

    /// <summary>How often each ongoing comic's series page is looked at for new chapters.</summary>
    public string ComicCheck
    {
        get => Reader.ChapterChecker.Every;
        set
        {
            Reader.ChapterChecker.Every = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ComicCheckNote));
        }
    }

    /// <summary>Where saved videos go (Videos\BasicMedia unless another place was picked).</summary>
    public string SaveFolder => DownloadsVM.Folder;

    public string SaveNote => App.Tools.YtDlp is null
        ? "Without yt-dlp (Tools, below), a video saves when it plays straight from its address; one that plays in a site's own player, or streams in pieces, needs it."
        : App.Tools.Ffmpeg is null
            ? "yt-dlp is there, so videos that play in a site's own player save too. Some sites keep the video and its sound apart: with ffmpeg.exe in the Tools folder, those are saved and joined."
            : "yt-dlp and ffmpeg are there: videos that play in a site's own player save too, the best up to 1080p, with their sound.";

    [RelayCommand]
    private void PickSaveFolder()
    {
        if (ComicTools.PickFolders("Where saved videos go", multi: false) is not [var dir]) return;
        Prefs.Set("save.folder", dir);
        OnPropertyChanged(nameof(SaveFolder));
        DownloadsVM.Instance.FolderChanged();
    }

    [RelayCommand]
    private void OpenSaveFolder() => DownloadsVM.Instance.OpenFolderCommand.Execute(null);

    public string ComicCheckNote
    {
        get
        {
            var n = Shell.Profile is { } p ? Lib.Catalogs.Checkable(p.Id) : 0;
            if (n == 0) return "No comic of this profile is looked at: none that isn't completed has a series page.";
            var what = n == 1 ? "1 comic of this profile has a series page to look at" : $"{n} comics of this profile have a series page to look at";
            return ComicCheck == "off" ? $"{what}: only when you press Check for new on its page, or ↻ on the Read page." : $"{what}.";
        }
    }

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
    [RelayCommand] private async Task ManageFieldSets() => await FieldSetManager.ShowAsync(ProfileId);
    [RelayCommand] private static async Task ShowKeys() => await KeySheet.ShowAsync();
    [RelayCommand] private static async Task EditKeys() => await KeyEditor.ShowAsync();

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

    private async Task LoadRankings()
    {
        var (clips, tourns) = await Task.Run(() => Lib.Tournaments.CountRankings());
        RankingsText = clips + tourns == 0
            ? "No clip has an ELO score and there are no tournaments."
            : $"{LinkActions.Count(clips, "clip has", "clips have")} an ELO score · {LinkActions.Count(tourns, "tournament", "tournaments")} (all profiles). Star ratings are not affected.";
    }

    /// <summary>Wipes ELO scores and/or every tournament in all profiles, for a fresh start. Backs up first.</summary>
    [RelayCommand]
    private async Task ResetRankings()
    {
        if (DevBusy) return;
        var (clips, tourns) = await Task.Run(() => Lib.Tournaments.CountRankings());
        if (clips + tourns == 0) { await Dialogs.Info("Nothing to reset", "No clip has an ELO score and there are no tournaments."); return; }
        var f = new Form();
        f.Note("This resets rankings in every profile. Star ratings, favorites and clips are kept. A copy of the library is saved in the backups folder first.");
        var elo = f.Check($"ELO scores: {LinkActions.Count(clips, "clip", "clips")} back to 1000 with no battles", clips > 0);
        var tn = f.Check($"Tournaments: delete all {tourns:N0}, with their brackets and results", tourns > 0);
        if (!await Dialogs.Show("Reset all rankings?", f.Panel, "Reset", danger: true, width: 560, validate: () => elo() || tn())) return;
        bool e = elo(), t = tn();
        DevBusy = true;
        try
        {
            var (backup, done) = await Task.Run(() => (Lib.FileRefs.Backup("before-resetting-rankings"), Lib.Tournaments.ResetRankings(e, t)));
            var parts = new List<string>();
            if (e) parts.Add($"ELO of {LinkActions.Count(done.RankedClips, "clip", "clips")}");
            if (t) parts.Add(LinkActions.Count(done.Tournaments, "tournament", "tournaments"));
            Shell.Toast($"Reset {string.Join(" and ", parts)}. A copy of the library was saved first.", "ok", "Show the copy", () =>
            {
                LinkActions.Reveal(backup);
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            App.Log(ex);
            Shell.Toast($"Could not reset the rankings: {ex.Message}", "error");
        }
        finally
        {
            DevBusy = false;
            await LoadRankings();
        }
    }

    // ---- maintenance ---------------------------------------------------------------------------

    /// <summary>
    /// Finds every file the library points at (all profiles) that is gone from disk and, after asking, removes what
    /// points at it: clips, Dump files and folder entries. Drives that are not connected are skipped. Backs up first.
    /// </summary>
    [RelayCommand]
    private async Task CleanMissing()
    {
        if (MaintBusy || DevBusy) return;
        MaintBusy = true;
        var before = MissingText;
        MissingText = "Checking every file the library points to…";
        try
        {
            var m = await Task.Run(() => Lib.FileRefs.FindMissing());
            var offline = m.Offline == 0 ? "" : $" {LinkActions.Count(m.Offline, "file is", "files are")} on a drive that isn't connected, so {(m.Offline == 1 ? "it was" : "they were")} left alone.";
            if (!m.Any)
            {
                MissingText = $"Last check: all {LinkActions.Count(m.Checked, "file is", "files are")} where the library expects {(m.Checked == 1 ? "it" : "them")}.{offline}";
                await Dialogs.Info("Nothing is missing", $"Every file the library points to is where it should be ({m.Checked:N0} checked).{offline}");
                return;
            }
            var f = new Form();
            var uses = new List<string>();
            if (m.Clips > 0) uses.Add($"{LinkActions.Count(m.Clips, "clip", "clips")} in {LinkActions.Count(m.Catalogs, "catalog or playlist", "catalogs and playlists")}");
            if (m.DumpFiles > 0) uses.Add(LinkActions.Count(m.DumpFiles, "file on the Dump", "files on the Dump"));
            if (m.Indexed > 0) uses.Add(LinkActions.Count(m.Indexed, "entry in Folders", "entries in Folders"));
            f.Note($"{LinkActions.Count(m.Paths.Count, "file the library points to is", "files the library points to are")} gone from disk: "
                   + $"{string.Join(", ", uses)} {(m.Clips + m.DumpFiles + m.Indexed == 1 ? "uses" : "use")} {(m.Paths.Count == 1 ? "it" : "them")}. "
                   + $"Cleaning up removes {(m.Clips + m.DumpFiles + m.Indexed == 1 ? "it" : "them")}; clips go with their ratings, notes, screenshots and bookmarks. "
                   + $"A copy of the library is saved in the backups folder first.{offline}");
            var sample = string.Join("\n", m.Paths.Take(6).Select(p => "•  " + LinkActions.Short(p, 90)))
                         + (m.Paths.Count > 6 ? $"\n…and {m.Paths.Count - 6:N0} more" : "");
            var list = new System.Windows.Controls.TextBlock { Text = sample, TextWrapping = System.Windows.TextWrapping.Wrap, FontSize = 12 };
            list.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "B.TextDim");
            f.Panel.Children.Add(list);
            if (!await Dialogs.Show(m.Paths.Count == 1 ? "Clean up a missing file?" : $"Clean up {m.Paths.Count:N0} missing files?", f.Panel, "Clean up", danger: true, width: 600))
            {
                MissingText = before;
                return;
            }
            var (backup, clips) = await Task.Run(() => (Lib.FileRefs.Backup("before-cleaning-up"), Lib.FileRefs.Forget(m.Paths)));
            Shell.RefreshDumpCount();
            MissingText = $"Last clean-up: {LinkActions.Count(m.Paths.Count, "missing file", "missing files")} taken out of the library.";
            Shell.Toast($"Cleaned up {LinkActions.Count(m.Paths.Count, "missing file", "missing files")} ({LinkActions.Count(clips, "clip", "clips")}). A copy of the library was saved first.",
                "ok", "Show the copy", () =>
                {
                    LinkActions.Reveal(backup);
                    return Task.CompletedTask;
                });
        }
        catch (Exception e)
        {
            App.Log(e);
            MissingText = before;
            Shell.Toast($"Could not check the files: {e.Message}", "error");
        }
        finally
        {
            MaintBusy = false;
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
        OnPropertyChanged(nameof(SaveNote));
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
