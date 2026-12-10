using System.IO;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A link or a local file on the Dump.</summary>
public sealed partial class DumpEntryVM : ObservableObject
{
    private DumpEntryVM(WebItem? link, DumpFile? file)
    {
        Link = link;
        File = file;
        Fallback = ThemeManager.FallbackGradient(link?.Id * 13 + 5 ?? file!.Path.Aggregate(17L, (h, ch) => (h * 31 + char.ToLowerInvariant(ch)) & 0xFFFFFF));
        DupKey = link is not null ? $"{link.ProfileId}|{WebRepo.DuplicateKey(link.Url)}" : "file|" + file!.Path.ToLowerInvariant();
    }

    public static DumpEntryVM ForLink(WebItem w) => new(w, null);
    public static DumpEntryVM ForFile(DumpFile f) => new(null, f);

    public WebItem? Link { get; private set; }
    public DumpFile? File { get; }
    public bool IsLink => Link is not null;
    public bool IsFile => File is not null;
    /// <summary>"link", or the file's kind: video, audio, image, other.</summary>
    public string Kind => IsLink ? "link" : MediaKinds.KindOf(File!.Path) ?? "other";
    public bool Playable => (IsLink || Kind is "video" or "audio") && !Missing;
    public string DupKey { get; }

    public string Title => IsLink ? (string.IsNullOrWhiteSpace(Link!.Title) ? Link.Url : Link.Title!) : Path.GetFileName(File!.Path);
    public string Sub => IsLink ? Link!.Url : Path.GetDirectoryName(File!.Path) ?? "";
    public string? Thumb => IsLink ? Link!.Thumbnail : Kind == "image" ? File!.Path : null;
    public string Badge => IsLink ? (Link!.Provider ?? WebRepo.ProviderOf(Link.Url)).ToUpperInvariant() : Path.GetExtension(File!.Path).TrimStart('.').ToUpperInvariant();
    public string Icon => IsLink ? Glyph.Globe : Kind switch { "audio" => Glyph.Music, "image" => Glyph.Photo, _ => Glyph.Video };
    public Brush Fallback { get; }
    public bool HasDuration => IsLink && Link!.Duration > 0;
    public string DurationText => IsLink ? DurationConverter.Format(Link!.Duration) : "";
    public string? AddedAt => IsLink ? Link!.CreatedAt : File!.AddedAt;
    public string Added => Iso.Ago(AddedAt);
    public string Url => IsLink ? Link!.Url : File!.Path;

    /// <summary>Set for a file that is not where it was (moved, deleted, or its drive is not connected).</summary>
    public bool Missing { get; set; }
    public bool IsError => IsLink ? Link!.Status == "error" : Missing;
    /// <summary>Links wear the red link frame (see the LinkFrame style); dead ones are amber.</summary>
    public bool IsDeadLink => IsLink && Link!.Status == "error";
    public string? Problem => IsLink ? Link!.Status == "error" ? Link.Error ?? "The page could not be read" : null : Missing ? "The file is not there" : null;
    public bool IsPending => IsLink && Link!.Status == "pending";

    /// <summary>The profile's catalogs and playlists that already have this.</summary>
    public IReadOnlyList<CatalogRef> In { get; private set; } = [];
    public bool Filed => In.Count > 0;
    public string InText => In.Count switch { 0 => "Not in a catalog", 1 => In[0].Name, _ => $"{In[0].Name}  +{In.Count - 1}" };
    public string InTip => In.Count == 0 ? "No catalog or playlist has this yet" : "In " + string.Join(", ", In.Select(c => c.Name));

    [ObservableProperty] private bool _isSelected;
    /// <summary>In the duplicates view: the copy a merge keeps.</summary>
    [ObservableProperty] private bool _isKeep;

    public void SetIn(IReadOnlyList<CatalogRef> list)
    {
        if (In.Count == 0 && list.Count == 0) return;
        In = list;
        OnPropertyChanged(nameof(In));
        OnPropertyChanged(nameof(Filed));
        OnPropertyChanged(nameof(InText));
        OnPropertyChanged(nameof(InTip));
    }

    public void SetMissing(bool missing)
    {
        if (Missing == missing) return;
        Missing = missing;
        OnPropertyChanged(nameof(Playable));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(Problem));
    }

    public void Refresh(WebItem w)
    {
        Link = w;
        foreach (var p in new[] { nameof(Link), nameof(Title), nameof(Thumb), nameof(Badge), nameof(HasDuration), nameof(DurationText), nameof(IsError), nameof(IsDeadLink), nameof(Problem), nameof(IsPending), nameof(Url), nameof(Sub) })
            OnPropertyChanged(p);
    }

    public ClipVM ToClipVM() => new(IsLink
        ? new Clip
        {
            Id = 0, SourceType = "url", WebItemId = Link!.Id, Url = Link.Url, Title = Link.Title, WTitle = Link.Title, WUrl = Link.Url,
            WThumb = Link.Thumbnail, WProvider = Link.Provider, WDuration = Link.Duration, WPlayMode = Link.PlayMode, WDownload = Link.DownloadPath,
        }
        : new Clip { Id = 0, SourceType = "file", Path = File!.Path, Title = Path.GetFileName(File.Path) });
}

/// <summary>Copies of one address on the Dump. <see cref="Keep"/> is the one a merge keeps.</summary>
public sealed record DupGroup(string Title, IReadOnlyList<DumpEntryVM> Items, DumpEntryVM Keep);

/// <summary>
/// The Dump: links and files waiting to be filed into catalogs (the Docker app's Dump shelf). It shows which catalogs
/// already have each one, finds the same link added twice, and files the selection with the strip on the right.
/// </summary>
public sealed partial class DumpVM : PageVM, IAssignHost
{
    public override string NavKey => "dump";
    public override string Title => "Dump";

    private List<DumpEntryVM> _all = [];
    private List<DupGroup> _dups = [];
    private readonly Dictionary<string, DumpEntryVM> _byKey = [];
    private string? _anchor;
    private bool _ready;

    public DumpVM()
    {
        _sort = Prefs.Pick("dump.sort", "newest", "newest", "oldest", "title", "site");
        _layout = Prefs.Pick("dump.layout", "list", "list", "grid");
        _size = Prefs.Pick("dump.size", "md", "sm", "md", "lg");
        _unfiledOnly = Prefs.Flag("dump.unfiled", true);
        _showStrip = Prefs.Flag("dump.strip", true);
        Assign = new AssignPanelVM(this);
        Assign.HideRequested += (_, _) => ShowStrip = false;
        _ready = true;
    }

    public AssignPanelVM Assign { get; }
    public IReadOnlyList<DumpEntryVM> View { get; private set; } = [];
    /// <summary>Set when showing duplicates: the groups, in order.</summary>
    public IReadOnlyList<DupGroup> DupGroups { get; private set; } = [];

    public event EventHandler? ViewChanged;
    public event EventHandler<DumpEntryVM>? RevealRequested;

    public static readonly (string Value, string Label)[] SortOptions =
        [("newest", "Newest first"), ("oldest", "Oldest first"), ("title", "Title A–Z"), ("site", "Site / type")];
    public IEnumerable<KeyValuePair<string, string>> SortChoices => SortOptions.Select(o => new KeyValuePair<string, string>(o.Value, o.Label));

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _kind = "all";
    [ObservableProperty] private bool _unfiledOnly;
    [ObservableProperty] private bool _problemsOnly;
    [ObservableProperty] private bool _duplicatesOnly;
    [ObservableProperty] private string _sort;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGrid))] private string _layout;
    [ObservableProperty] private string _size;
    [ObservableProperty] private bool _showStrip;
    [ObservableProperty] private string _newUrl = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))] private int _selectedCount;
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private int _linkCount;
    [ObservableProperty] private int _fileCount;
    [ObservableProperty] private int _unfiledCount;
    [ObservableProperty] private int _problemCount;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDuplicates))] private int _duplicateCount;

    public bool IsGrid => Layout == "grid";
    public bool HasSelection => SelectedCount > 0;
    public bool HasDuplicates => DuplicateCount > 0;
    public bool HasAny => _all.Count > 0;
    public int SelectedLinks => View.Count(e => e.IsSelected && e.IsLink);
    public int SelectedFiles => View.Count(e => e.IsSelected && e.IsFile);
    public bool HasSelectedLinks => SelectedLinks > 0;
    public string SelectionText => $"{Noun(SelectedLinks, SelectedFiles)} selected";
    public double TileWidth => Size switch { "sm" => 190, "lg" => 300, _ => 236 };

    partial void OnSearchChanged(string value) => Apply();
    partial void OnKindChanged(string value) => Apply();
    partial void OnUnfiledOnlyChanged(bool value) { if (_ready) { Prefs.Set("dump.unfiled", value); Apply(); } }
    partial void OnProblemsOnlyChanged(bool value) => Apply();
    partial void OnDuplicatesOnlyChanged(bool value) => Apply();
    partial void OnSortChanged(string value) { if (_ready) { Prefs.Set("dump.sort", value); Apply(); } }
    partial void OnLayoutChanged(string value) { if (_ready) { Prefs.Set("dump.layout", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }
    partial void OnSizeChanged(string value) { if (_ready) { Prefs.Set("dump.size", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }
    partial void OnShowStripChanged(bool value) { if (_ready) Prefs.Set("dump.strip", value); }

    public static string Noun(int links, int files) => (links, files) switch
    {
        (_, 0) => LinkActions.Count(links, "link", "links"),
        (0, _) => LinkActions.Count(files, "file", "files"),
        _ => $"{LinkActions.Count(links, "link", "links")} and {LinkActions.Count(files, "file", "files")}",
    };

    public override async Task ActivateAsync()
    {
        LinkProber.Probed -= OnProbed;
        LinkProber.Probed += OnProbed;
        await ReloadAsync();
        await Assign.LoadAsync();
        LinkProber.Probe(_all.Where(e => e.IsLink && WebProbe.Due(e.Link!)).Select(e => e.Link!.Id));
    }

    public override void Deactivate() => LinkProber.Probed -= OnProbed;

    /// <summary>Read the Dump again, keeping the selection.</summary>
    public async Task ReloadAsync()
    {
        var pid = ProfileId;
        var (links, files, inLinks, inFiles) = await Task.Run(() =>
        {
            var f = Lib.Dump.Files(pid);
            return (Lib.Web.ForProfile(pid, Shelves.Dump), f, Lib.Web.CatalogsOfLinks(pid), Lib.Dump.CatalogsOfFiles(pid));
        });
        var next = new List<DumpEntryVM>(links.Count + files.Count);
        var seen = new HashSet<string>();
        foreach (var w in links)
        {
            var key = "l" + w.Id;
            if (_byKey.TryGetValue(key, out var e)) e.Refresh(w);
            else _byKey[key] = e = DumpEntryVM.ForLink(w);
            e.SetIn(inLinks.TryGetValue(w.Id, out var cats) ? cats : []);
            next.Add(e);
            seen.Add(key);
        }
        foreach (var f in files)
        {
            var key = "f" + f.Path.ToLowerInvariant();
            if (!_byKey.TryGetValue(key, out var e)) _byKey[key] = e = DumpEntryVM.ForFile(f);
            e.SetIn(inFiles.TryGetValue(f.Path, out var cats) ? cats : []);
            next.Add(e);
            seen.Add(key);
        }
        foreach (var gone in _byKey.Keys.Where(k => !seen.Contains(k)).ToList()) _byKey.Remove(gone);
        _all = next;
        IsLoaded = true;
        OnPropertyChanged(nameof(HasAny));
        Apply();
        _ = CheckFilesAsync(next.Where(e => e.IsFile).ToList());
    }

    /// <summary>Re-read only which catalogs have what (after filing or undoing).</summary>
    private async Task RefreshMembershipAsync()
    {
        var pid = ProfileId;
        var (inLinks, inFiles) = await Task.Run(() => (Lib.Web.CatalogsOfLinks(pid), Lib.Dump.CatalogsOfFiles(pid)));
        foreach (var e in _all)
            e.SetIn(e.IsLink ? inLinks.TryGetValue(e.Link!.Id, out var a) ? a : [] : inFiles.TryGetValue(e.File!.Path, out var b) ? b : []);
        Apply();
        Shell.RefreshDumpCount();
    }

    /// <summary>Mark files that are not there any more (a drive that is not connected counts too).</summary>
    private async Task CheckFilesAsync(List<DumpEntryVM> files)
    {
        if (files.Count == 0) return;
        var missing = await Task.Run(() => files.Where(e => !System.IO.File.Exists(e.File!.Path)).ToHashSet());
        var changed = false;
        foreach (var e in files)
        {
            if (e.Missing == missing.Contains(e)) continue;
            e.SetMissing(!e.Missing);
            changed = true;
        }
        if (changed) Apply();
    }

    private void OnProbed(WebItem w)
    {
        if (!_byKey.TryGetValue("l" + w.Id, out var e) || e.Link is not { } old) return;
        WebRepo.CopyDetails(w, old);
        e.Refresh(old);
    }

    private void Apply()
    {
        if (!_ready) return;
        LinkCount = _all.Count(e => e.IsLink);
        FileCount = _all.Count(e => e.IsFile);
        UnfiledCount = _all.Count(e => !e.Filed);
        ProblemCount = _all.Count(e => e.IsError);

        // the same address more than once (per owner)
        var dups = _dups = _all.Where(e => e.IsLink).GroupBy(e => e.DupKey).Where(g => g.Count() > 1)
            .Select(g =>
            {
                var items = g.OrderBy(e => e.Link!.Id).ToList();
                var keep = items.OrderByDescending(e => e.In.Count).ThenByDescending(e => e.Link!.Status == "ready")
                    .ThenByDescending(e => !string.IsNullOrWhiteSpace(e.Link!.Title)).ThenByDescending(e => !string.IsNullOrWhiteSpace(e.Link!.Thumbnail))
                    .ThenBy(e => e.Link!.Id).First();
                return new DupGroup(WebRepo.DuplicateKey(keep.Url), items, keep);
            }).OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
        DuplicateCount = dups.Sum(g => g.Items.Count - 1);

        IEnumerable<DumpEntryVM> q = _all;
        if (Kind == "links") q = q.Where(e => e.IsLink);
        else if (Kind == "files") q = q.Where(e => e.IsFile);
        if (UnfiledOnly && !DuplicatesOnly) q = q.Where(e => !e.Filed);
        if (ProblemsOnly) q = q.Where(e => e.IsError);
        var s = Search.Trim();
        if (s.Length > 0)
            q = q.Where(e => e.Title.Contains(s, StringComparison.CurrentCultureIgnoreCase) || e.Url.Contains(s, StringComparison.OrdinalIgnoreCase)
                             || e.Badge.Contains(s, StringComparison.OrdinalIgnoreCase) || e.In.Any(c => c.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase)));
        List<DumpEntryVM> list;
        if (DuplicatesOnly)
        {
            var keep = q.ToHashSet();
            DupGroups = dups.Where(g => g.Items.Any(keep.Contains)).ToList();
            list = DupGroups.SelectMany(g => g.Items).ToList();
        }
        else
        {
            DupGroups = [];
            list = Sort switch
            {
                "oldest" => q.OrderBy(e => e.AddedAt).ThenBy(e => e.Title, NaturalComparer.Instance).ToList(),
                "title" => q.OrderBy(e => e.Title, NaturalComparer.Instance).ToList(),
                "site" => q.OrderBy(e => e.IsFile).ThenBy(e => e.Badge, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Title, NaturalComparer.Instance).ToList(),
                _ => q.OrderByDescending(e => e.AddedAt).ThenBy(e => e.Title, NaturalComparer.Instance).ToList(),
            };
        }
        View = list;
        var keeps = DuplicatesOnly ? DupGroups.Select(g => g.Keep).ToHashSet() : [];
        foreach (var e in _all) e.IsKeep = keeps.Contains(e);

        var shown = list.ToHashSet();
        foreach (var e in _all) if (e.IsSelected && !shown.Contains(e)) e.IsSelected = false;
        SelectionChanged();

        var total = _all.Count;
        Summary = total == 0 ? "Nothing here yet"
            : $"{Noun(LinkCount, FileCount)}  ·  {(UnfiledCount == 0 ? "all filed" : $"{UnfiledCount:N0} not in a catalog")}"
              + (list.Count != total ? $"  ·  showing {list.Count:N0}" : "");
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- selection ----------------------------------------------------------------------------------

    public List<DumpEntryVM> Selected => View.Where(e => e.IsSelected).ToList();

    public void Toggle(DumpEntryVM e)
    {
        e.IsSelected = !e.IsSelected;
        _anchor = e.DupKey + e.Url;
        SelectionChanged();
    }

    public void SelectOnly(DumpEntryVM e)
    {
        foreach (var x in View) if (x.IsSelected != ReferenceEquals(x, e)) x.IsSelected = ReferenceEquals(x, e);
        _anchor = e.DupKey + e.Url;
        SelectionChanged();
    }

    public void SelectRange(DumpEntryVM to)
    {
        var list = View.ToList();
        var a = _anchor is { } k ? list.FindIndex(x => x.DupKey + x.Url == k) : -1;
        var b = list.IndexOf(to);
        if (b < 0) return;
        if (a < 0) a = b;
        foreach (var x in list) x.IsSelected = false;
        for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) list[i].IsSelected = true;
        SelectionChanged();
    }

    public void SelectMany(IEnumerable<DumpEntryVM> items)
    {
        foreach (var e in items) e.IsSelected = true;
        SelectionChanged();
    }

    /// <summary>Arrow keys: move the selection to the item <paramref name="delta"/> places away.</summary>
    public void MoveSelection(int delta)
    {
        if (View.Count == 0) return;
        var list = View.ToList();
        var cur = list.FindLastIndex(e => e.IsSelected);
        var i = cur < 0 ? (delta > 0 ? 0 : list.Count - 1) : Math.Clamp(cur + delta, 0, list.Count - 1);
        SelectOnly(list[i]);
        RevealRequested?.Invoke(this, list[i]);
    }

    [RelayCommand]
    public void SelectAll()
    {
        foreach (var e in View) e.IsSelected = true;
        SelectionChanged();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        foreach (var e in _all) e.IsSelected = false;
        _anchor = null;
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        SelectedCount = View.Count(e => e.IsSelected);
        OnPropertyChanged(nameof(SelectedLinks));
        OnPropertyChanged(nameof(SelectedFiles));
        OnPropertyChanged(nameof(HasSelectedLinks));
        OnPropertyChanged(nameof(SelectionText));
        AssignSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- IAssignHost ----------------------------------------------------------------------------------

    public int AssignCount => SelectedCount;
    public string AssignNoun => Noun(SelectedLinks, SelectedFiles);
    public bool CatalogsOnly => false;
    public event EventHandler? AssignSelectionChanged;

    public Dictionary<long, int> Membership()
    {
        var map = new Dictionary<long, int>();
        foreach (var e in Selected)
            foreach (var c in e.In) map[c.Id] = map.GetValueOrDefault(c.Id) + 1;
        return map;
    }

    public async Task<AssignOutcome> AssignAsync(CatalogRef target)
    {
        var sel = Selected;
        var single = sel.Count == 1 ? sel[0] : null;
        var at = single is null ? -1 : View.ToList().IndexOf(single);
        var linkIds = sel.Where(e => e.IsLink).Select(e => e.Link!.Id).ToList();
        var paths = sel.Where(e => e.IsFile).Select(e => e.File!.Path).ToList();
        var (fromLinks, fromFiles) = await Task.Run(() => (Lib.Clips.AssignWebItems(target.Id, linkIds), Lib.Clips.AssignFiles(target.Id, paths)));
        var made = fromLinks.Concat(fromFiles).ToList();
        await RefreshMembershipAsync();

        // Filing one at a time: go on to the next one. Filing many: start over.
        if (single is not null && made.Count > 0 && View.Count > 0)
        {
            var list = View.ToList();
            var next = list.Contains(single) ? Math.Min(at + 1, list.Count - 1) : Math.Min(Math.Max(at, 0), list.Count - 1);
            SelectOnly(list[next]);
            RevealRequested?.Invoke(this, list[next]);
        }
        else if (made.Count > 0 && UnfiledOnly) ClearSelection();

        return new AssignOutcome(made.Count, sel.Count - made.Count, Noun(fromLinks.Count, fromFiles.Count), "Added",
            made.Count == 0 ? null : async () =>
            {
                await Task.Run(() => Lib.Clips.Delete(made));
                await RefreshMembershipAsync();
                SelectMany(sel.Where(e => View.Contains(e)));
                Shell.Toast("Taken back out", "ok");
            });
    }

    // ---- adding ---------------------------------------------------------------------------------------

    /// <summary>Adds every link in the box straight to the Dump.</summary>
    [RelayCommand]
    private async Task Add()
    {
        var links = LinkParser.Extract(NewUrl);
        if (links.Count == 0) { Shell.Toast("Paste a web address (https://…)", "error"); return; }
        NewUrl = "";
        await AddLinksAsync(links);
    }

    [RelayCommand]
    private async Task PasteList()
    {
        var text = await Dialogs.Prompt("Add many links to the Dump", "Text with links", null, "Add links", multiline: true,
            placeholder: "Paste anything: a list, a chat, notes, a page's source… Every http(s) link in it is added once.");
        if (text is null) return;
        var links = LinkParser.Extract(text);
        if (links.Count == 0) { Shell.Toast("No links found in that text", "error"); return; }
        await AddLinksAsync(links);
    }

    /// <summary>
    /// Put links on the Dump: new ones are added, ones already in the library move here from their shelf. The new
    /// ones end up selected, ready to be filed.
    /// </summary>
    public async Task AddLinksAsync(IReadOnlyList<string> links)
    {
        var pid = ProfileId;
        var (added, existing, moved) = await Task.Run(() =>
        {
            var (a, e) = Lib.Web.AddMany(pid, links, Shelves.Dump);
            return (a, e, Lib.Web.MoveTo(e, Shelves.Dump));
        });
        var here = existing.Count - moved;
        var parts = new List<string>();
        if (added.Count > 0) parts.Add(added.Count == 1 ? "Link added" : $"{added.Count:N0} links added");
        if (moved > 0) parts.Add($"{moved:N0} moved here from {(moved == 1 ? "its shelf" : "their shelves")}");
        if (here > 0) parts.Add(here == 1 && links.Count == 1 ? "That link is already on the Dump" : $"{here:N0} already here");
        Shell.Toast(string.Join(", ", parts), added.Count + moved > 0 ? "ok" : "info");
        // show what was just added
        if (Kind == "files") Kind = "all";
        ProblemsOnly = false;
        DuplicatesOnly = false;
        await ReloadAsync();
        var ids = added.Concat(existing).ToHashSet();
        ClearSelection();
        SelectMany(View.Where(e => e.IsLink && ids.Contains(e.Link!.Id)));
        if (Selected.FirstOrDefault() is { } first) RevealRequested?.Invoke(this, first);
        LinkProber.Probe(added);
        Shell.RefreshDumpCount();
    }

    /// <summary>Put local media files on the Dump (they stay where they are).</summary>
    [RelayCommand]
    private async Task AddFiles()
    {
        var dlg = new OpenFileDialog { Title = "Put files on the Dump", Multiselect = true, Filter = "Media|*.*" };
        if (dlg.ShowDialog() != true) return;
        await AddFilePathsAsync(dlg.FileNames);
    }

    public async Task AddFilePathsAsync(IEnumerable<string> paths)
    {
        var pid = ProfileId;
        var files = paths.Where(p => System.IO.File.Exists(p) && MediaKinds.KindOf(p) is "video" or "audio" or "image").ToList();
        if (files.Count == 0) { Shell.Toast("No media files there (video, audio or pictures)", "error"); return; }
        var n = await Task.Run(() => Lib.Dump.Mark(pid, files));
        Shell.Toast(n == 0 ? "Already on the Dump" : $"{LinkActions.Count(n, "file", "files")} put on the Dump", "ok");
        if (Kind == "links") Kind = "all";
        await ReloadAsync();
        var keys = files.Select(f => Path.GetFullPath(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ClearSelection();
        SelectMany(View.Where(e => e.IsFile && keys.Contains(e.File!.Path)));
        Shell.RefreshDumpCount();
    }

    // ---- what can be done with entries ----------------------------------------------------------------

    [RelayCommand]
    private void ToggleStrip() => ShowStrip = !ShowStrip;

    public void Play(DumpEntryVM start)
    {
        var queue = View.Where(e => e.Playable).ToList();
        if (!start.Playable) { if (start.IsFile) LinkActions.Reveal(start.File!.Path); return; }
        PlayerWindow.Play(queue.Select(e => e.ToClipVM()).ToList(), Math.Max(0, queue.IndexOf(start)), null);
    }

    /// <summary>Several at once, side by side: the selection (two or more), else everything shown.</summary>
    [RelayCommand]
    private void PlayTogether()
    {
        var picked = View.Where(e => e.IsSelected && e.Playable).ToList();
        var list = picked.Count >= 2 ? picked : View.Where(e => e.Playable).ToList();
        if (list.Count == 0) { Shell.Toast("Nothing here can be played"); return; }
        GridWindow.Open(list.Select(e => e.ToClipVM()).ToList(), null, "Play together · Dump");
    }

    /// <summary>Play everything shown, from the first selected (or the top).</summary>
    [RelayCommand]
    private void PlayAll()
    {
        var start = View.FirstOrDefault(e => e.IsSelected && e.Playable) ?? View.FirstOrDefault(e => e.Playable);
        if (start is null) { Shell.Toast("Nothing here can be played"); return; }
        Play(start);
    }

    public async Task EditAsync(DumpEntryVM e)
    {
        if (e.Link is not { } w) return;
        if (!await LinkActions.EditAsync(w)) return;
        e.Refresh(w);
        if (w.Bucket != Shelves.Dump) await ReloadAsync();
    }

    public void RefreshDetails(IReadOnlyList<DumpEntryVM> entries)
    {
        var ids = entries.Where(e => e.IsLink).Select(e => e.Link!.Id).ToList();
        if (ids.Count == 0) return;
        if (!App.Online) { Shell.Toast("The app runs offline", "error"); return; }
        LinkProber.Probe(ids, refresh: true);
        Shell.Toast(ids.Count == 1 ? "Reading the page again…" : $"Reading {ids.Count:N0} pages again…");
    }

    /// <summary>
    /// Empties the Dump like a recycle bin, keeping every catalog intact: links no catalog uses are deleted, links a
    /// catalog uses leave the Dump (no shelf; they stay under Web links › All), and files come off it (they stay on disk,
    /// and their clips stay). A copy of the library is saved first.
    /// </summary>
    [RelayCommand]
    private async Task ClearDump()
    {
        if (_all.Count == 0) { Shell.Toast("The Dump is already empty"); return; }
        var links = _all.Where(e => e.IsLink).ToList();
        int used = links.Count(e => e.Filed), unused = links.Count - used, files = _all.Count(e => e.IsFile);
        var lines = new List<string>();
        if (unused > 0) lines.Add($"• {LinkActions.Count(unused, "link no catalog uses is", "links no catalog uses are")} deleted from the library.");
        if (used > 0) lines.Add($"• {LinkActions.Count(used, "link used by a catalog leaves", "links used by catalogs leave")} the Dump; the clips keep playing (find them under Web links › All).");
        if (files > 0) lines.Add($"• {LinkActions.Count(files, "file comes", "files come")} off the Dump; files on disk and their clips stay.");
        lines.Add("Your catalogs are not changed. A copy of the library is saved first.");
        if (!await Dialogs.Confirm("Clear the Dump?", string.Join("\n", lines), "Clear the Dump")) return;
        var pid = ProfileId;
        var paths = _all.Where(e => e.IsFile).Select(e => e.File!.Path).ToList();
        try
        {
            var (kept, deleted) = await Task.Run(() =>
            {
                Lib.FileRefs.Backup("before-clearing-dump", keep: 5);
                Lib.Dump.Unmark(paths);
                return Lib.Web.ClearDump(pid);
            });
            await ReloadAsync();
            Shell.RefreshDumpCount();
            var parts = new List<string>();
            if (deleted > 0) parts.Add($"deleted {LinkActions.Count(deleted, "unused link", "unused links")}");
            if (kept > 0) parts.Add($"kept {LinkActions.Count(kept, "link", "links")} for their catalogs");
            if (paths.Count > 0) parts.Add($"took off {LinkActions.Count(paths.Count, "file", "files")}");
            Shell.Toast($"Dump cleared: {string.Join(", ", parts)}", "ok");
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not clear the Dump: {e.Message}", "error");
        }
    }

    /// <summary>Links go back to the Inbox; files come off the Dump (the files stay where they are). Can be undone.</summary>
    public async Task TakeOffAsync(IReadOnlyList<DumpEntryVM> entries)
    {
        var ids = entries.Where(e => e.IsLink).Select(e => e.Link!.Id).ToList();
        var marks = entries.Where(e => e.IsFile).Select(e => e.File!).ToList();
        var paths = marks.Select(m => m.Path).ToList();
        if (ids.Count + paths.Count == 0) return;
        await Task.Run(() => { Lib.Web.MoveTo(ids, Shelves.Inbox); Lib.Dump.Unmark(paths); });
        await ReloadAsync();
        Shell.RefreshDumpCount();
        var what = ids.Count > 0 && paths.Count == 0 ? $"Moved {LinkActions.Count(ids.Count, "link", "links")} to the Inbox"
            : $"Took {Noun(ids.Count, paths.Count)} off the Dump";
        Shell.Toast(what, "ok", "Undo", async () =>
        {
            await Task.Run(() => { Lib.Web.MoveTo(ids, Shelves.Dump); Lib.Dump.Restore(marks); });
            await ReloadAsync();
            Shell.RefreshDumpCount();
        });
    }

    /// <summary>
    /// The Delete key: links and files are deleted from the library, each after asking, and their catalog clips go too.
    /// Files stay on disk unless the box to recycle them is ticked ("Off the Dump" only takes things off the Dump).
    /// </summary>
    public async Task RemoveAsync(IReadOnlyList<DumpEntryVM> entries)
    {
        var links = entries.Where(e => e.IsLink).ToList();
        var files = entries.Where(e => e.IsFile).ToList();
        if (links.Count > 0)
        {
            var used = links.Sum(e => e.Link!.UsedIn);
            if (!await LinkActions.DeleteAsync(links.Select(e => e.Link!).ToList(), used)) return;
        }
        if (files.Count > 0) await FileActions.DeleteFromLibraryAsync(files.Select(e => e.File!.Path).ToList());
        await ReloadAsync();
        Shell.RefreshDumpCount();
    }

    /// <summary>Deletes the files themselves (Recycle Bin) after asking; their clips leave every catalog too.</summary>
    public async Task DeleteFilesFromDiskAsync(IReadOnlyList<DumpEntryVM> entries)
    {
        var paths = entries.Where(e => e.IsFile).Select(e => e.File!.Path).ToList();
        if ((await FileActions.DeleteFromDiskAsync(paths)).Count > 0) await ReloadAsync();
    }

    [RelayCommand]
    private async Task RemoveSelected() => await RemoveAsync(Selected);

    [RelayCommand]
    private async Task TakeOffSelected() => await TakeOffAsync(Selected);

    /// <summary>A shelf key here: restore puts the selection back (links in the Inbox, files off the Dump); the others only say so.</summary>
    public async Task ShelfKey(string action)
    {
        var restore = KeyMap.Display(KeyMap.Find("shelf.restore")!);
        switch (action)
        {
            case "shelf.restore" when Selected.Count > 0:
                await TakeOffAsync(Selected);
                break;
            case "shelf.restore":
                Shell.Toast("Select what to restore first");
                break;
            case "shelf.dump":
                Shell.Toast($"Already on the Dump: {restore} puts the selection back in the Inbox");
                break;
            case "shelf.other":
                Shell.Toast($"The Dump has no other shelf: {restore} puts the selection back in the Inbox, then move it from Web links or Folders");
                break;
        }
    }

    /// <summary>Merge each group of the same address into one link (the clips of catalogs follow the kept one).</summary>
    public async Task MergeAsync(IReadOnlyList<DupGroup> groups)
    {
        if (groups.Count == 0) return;
        var extra = groups.Sum(g => g.Items.Count - 1);
        var title = groups.Count == 1 ? "Merge these links?" : $"Merge {extra:N0} duplicate links?";
        var body = $"{(groups.Count == 1 ? "The address keeps one link" : "Each address keeps one link")}: the one most catalogs use, else the one with details. "
                   + $"The other cop{(extra == 1 ? "y is" : "ies are")} deleted, and catalog clips that played {(extra == 1 ? "it" : "them")} play the kept link. This can't be undone.";
        if (!await Dialogs.Confirm(title, body, "Merge", danger: false)) return;
        var plan = groups.Select(g => (Keep: g.Keep.Link!.Id, Others: g.Items.Where(x => !ReferenceEquals(x, g.Keep)).Select(x => x.Link!.Id).ToList())).ToList();
        var n = await Task.Run(() => plan.Sum(p => Lib.Web.Merge(p.Keep, p.Others)));
        await ReloadAsync();
        Shell.RefreshDumpCount();
        Shell.Toast($"Merged — {LinkActions.Count(n, "copy", "copies")} removed", "ok");
        if (DuplicateCount == 0) DuplicatesOnly = false;
    }

    /// <summary>Merge the duplicates shown (all of them when the list is not narrowed down).</summary>
    [RelayCommand]
    private Task MergeAll() => MergeAsync(DupGroups.Count > 0 ? DupGroups : _dups);

    public void OpenCatalog(CatalogRef c) => Shell.Go(new CatalogVM(c.Id));
}
