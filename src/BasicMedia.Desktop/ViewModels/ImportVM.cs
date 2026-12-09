using System.Collections.ObjectModel;
using BasicMedia.Core.Import;
using BasicMedia.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class PathRuleRow : ObservableObject
{
    [ObservableProperty] private string _from = "";
    [ObservableProperty] private string _to = "";
}

/// <summary>Import a BasicMedia (Docker) export: preview, path rules, target profile, run with progress.</summary>
public sealed partial class ImportVM : PageVM
{
    public override string NavKey => "import";
    public override string Title => "Import";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasBundle))] private string? _bundlePath;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPreview))] private ImportPreview? _preview;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasResult), nameof(ResultSummary))] private ImportResult? _result;
    [ObservableProperty] private string? _error;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TargetMode))] private bool _intoNewProfile = true;

    /// <summary>"new" | "existing" — for the segmented switch (RadioButtons bind to strings).</summary>
    public string TargetMode
    {
        get => IntoNewProfile ? "new" : "existing";
        set => IntoNewProfile = value != "existing";
    }

    public string ResultSummary => Result is not { } r ? "" :
        $"{r.Catalogs} catalogs · {r.Playlists} playlists · {r.Clips} clips · {r.Sections} sections · {r.WebLinks} new web links" +
        (r.ReusedWebLinks > 0 ? $" ({r.ReusedWebLinks} already there)" : "") +
        $" · {r.GalleryImages} gallery images · {r.Screenshots} screenshots · {r.Journal} journal notes" +
        (r.SkippedCatalogs > 0 ? $" · {r.SkippedCatalogs} skipped (already imported)" : "");
    [ObservableProperty] private string _newProfileName = "BasicMedia";
    [ObservableProperty] private string _newProfileStyle = PageStyles.General;
    [ObservableProperty] private Profile? _targetProfile;
    [ObservableProperty] private bool _includePlaylists = true;
    [ObservableProperty] private bool _includeAllWebLinks = true;
    [ObservableProperty] private bool _includeActivity = true;
    [ObservableProperty] private bool _includeTournaments = true;
    [ObservableProperty] private bool _includeShelf = true;
    [ObservableProperty] private bool _skipAlreadyImported = true;

    public bool HasBundle => BundlePath is not null;
    public bool HasPreview => Preview is not null;
    public bool HasResult => Result is not null;
    public ObservableCollection<Profile> Profiles { get; } = [];
    public ObservableCollection<PathRuleRow> Rules { get; } = [];
    public ObservableCollection<PathCheck> Checks { get; } = [];
    public IEnumerable<KeyValuePair<string, string>> StyleChoices => PageStyles.All.Select(s => new KeyValuePair<string, string>(s.Id, s.Label));

    public string PreviewSummary => Preview is not { } p ? "" :
        $"{p.Catalogs} catalogs · {p.Playlists} playlists · {p.Clips} clips ({p.FileClips} files, {p.WebClips} links) · {p.WebLinks} web links · {p.GalleryImages} gallery images · {p.Screenshots} screenshots";
    public string FilesSummary => Preview is not { } p ? "" : p.FilesChecked == 0 ? "No file clips." : $"{p.FilesFound} of {p.FilesChecked} file clips found on this PC";
    public string ExportedText => Preview is not { } p ? "" : $"Exported {Core.Data.Iso.Local(p.Manifest.ExportedAt):d MMM yyyy, HH:mm} · {(p.HasAssets ? $"{p.AssetBytes / 1048576.0:0} MB of images inside" : "no images inside")}";
    public string AlreadyText => Preview is not { } p || p.AlreadyImported.Count == 0 ? "" :
        "Already imported: " + string.Join(", ", p.AlreadyImported.Select(kv => $"{kv.Value} catalogs in “{kv.Key}”")) + ". Those are skipped unless you turn off “Skip what was already imported”.";

    public override Task ActivateAsync()
    {
        Profiles.Clear();
        foreach (var p in Lib.Profiles.All()) Profiles.Add(p);
        TargetProfile ??= Profiles.FirstOrDefault(p => p.Id == ProfileId);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task Browse()
    {
        var dlg = new OpenFileDialog { Title = "Choose a BasicMedia export", Filter = "BasicMedia export|basicmedia-export-*.zip;*.zip|All files|*.*" };
        if (dlg.ShowDialog() != true) return;
        BundlePath = dlg.FileName;
        await RunPreview();
    }

    [RelayCommand]
    private async Task BrowseFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Choose an unzipped export folder" };
        if (dlg.ShowDialog() != true) return;
        BundlePath = dlg.FolderName;
        await RunPreview();
    }

    [RelayCommand]
    private async Task RunPreview()
    {
        if (BundlePath is null) return;
        Error = null; Result = null; Busy = true; Stage = "Reading export…";
        try
        {
            var path = BundlePath;
            var rules = CurrentRules();
            Preview = await Task.Run(() => new BasicMediaImporter(Lib).Preview(path, rules));
            Checks.Clear();
            foreach (var c in Preview.PathChecks) Checks.Add(c);
            if (Rules.Count == 0)
                foreach (var c in Preview.PathChecks.Where(c => c.Found < c.Total).Take(3))
                    Rules.Add(new PathRuleRow { From = c.ContainerPrefix, To = c.MappedPrefix });
            OnPropertyChanged(nameof(PreviewSummary));
            OnPropertyChanged(nameof(FilesSummary));
            OnPropertyChanged(nameof(ExportedText));
            OnPropertyChanged(nameof(AlreadyText));
        }
        catch (Exception e) { Error = e.Message; Preview = null; }
        finally { Busy = false; Stage = ""; }
    }

    private List<PathRule> CurrentRules() => Rules.Where(r => !string.IsNullOrWhiteSpace(r.From) && !string.IsNullOrWhiteSpace(r.To))
        .Select(r => new PathRule { From = r.From.Trim(), To = r.To.Trim() }).ToList();

    [RelayCommand] private void AddRule() => Rules.Add(new PathRuleRow { From = "/drives/", To = "" });
    [RelayCommand] private void RemoveRule(PathRuleRow r) => Rules.Remove(r);

    [RelayCommand]
    private async Task Import()
    {
        if (BundlePath is null || Busy) return;
        Error = null; Result = null; Busy = true; Percent = 0; Stage = "Starting…";
        var opt = new ImportOptions
        {
            BundlePath = BundlePath, PathRules = CurrentRules(),
            TargetProfileId = IntoNewProfile ? null : TargetProfile?.Id,
            NewProfileName = NewProfileName, NewProfilePageStyle = NewProfileStyle,
            IncludePlaylists = IncludePlaylists, IncludeAllWebLinks = IncludeAllWebLinks, IncludeActivity = IncludeActivity,
            IncludeTournaments = IncludeTournaments, IncludeShelf = IncludeShelf, SkipAlreadyImported = SkipAlreadyImported,
        };
        var progress = new Progress<ImportProgress>(p => { Percent = p.Percent; Stage = p.Detail is null ? p.Stage : $"{p.Stage} — {p.Detail}"; });
        try
        {
            Result = await Task.Run(() => new BasicMediaImporter(Lib).Run(opt, progress));
            Shell.Toast($"Imported into “{Result.ProfileName}”", "ok");
            await ActivateAsync();
        }
        catch (Exception e) { Error = $"Import failed, nothing was changed: {e.Message}"; App.Log(e); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task OpenImported()
    {
        if (Result is null || Lib.Profiles.Get(Result.ProfileId) is not { } p) return;
        await Shell.OpenProfileAsync(p, askPin: false);
    }
}
