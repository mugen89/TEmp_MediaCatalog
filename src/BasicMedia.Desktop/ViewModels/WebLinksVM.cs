using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

public sealed partial class WebLinkVM : ObservableObject
{
    public WebItem Item { get; private set; }
    public WebLinkVM(WebItem w) { Item = w; _playMode = w.PlayMode; Fallback = ThemeManager.FallbackGradient(w.Id * 13 + 5); }

    public long Id => Item.Id;
    public string Title => string.IsNullOrWhiteSpace(Item.Title) ? Item.Url : Item.Title!;
    public string Url => Item.Url;
    public string Provider => (Item.Provider ?? WebRepo.ProviderOf(Item.Url)).ToUpperInvariant();
    public string? Thumb => Item.Thumbnail;
    public Brush Fallback { get; }
    public string DurationText => DurationConverter.Format(Item.Duration);
    public bool HasDuration => Item.Duration > 0;
    public string Status => Item.Status;
    public bool IsError => Item.Status == "error";
    /// <summary>For the link frame and badge styles (every item here is a link; dead ones are amber).</summary>
    public bool IsLink => true;
    public bool IsDeadLink => IsError;
    public bool HasEmbed => !string.IsNullOrWhiteSpace(Item.EmbedHtml);
    public int UsedIn => Item.UsedIn;
    /// <summary>The profile's catalogs and playlists that have this link.</summary>
    public IReadOnlyList<CatalogRef> In { get; private set; } = [];
    public bool Filed => In.Count > 0;
    public string UsedText => In.Count switch { 0 => "not in a catalog", 1 => $"in “{In[0].Name}”", _ => $"in {In.Count} catalogs" };
    public string UsedTip => In.Count == 0 ? "No catalog or playlist of this profile has this link" : "In " + string.Join(", ", In.Select(c => c.Name));
    public string Added => Iso.Ago(Item.CreatedAt);
    public string BucketLabel => Shelves.Label(Item.Bucket);

    [ObservableProperty] private string _playMode;
    [ObservableProperty] private bool _isSelected;

    partial void OnPlayModeChanged(string value)
    {
        if (Item.PlayMode == value) return;
        Item.PlayMode = value;
        App.Lib.Web.Update(Item);
    }

    public void Refresh(WebItem w)
    {
        Item = w;
        OnPropertyChanged(string.Empty);
    }

    public void SetIn(IReadOnlyList<CatalogRef> list)
    {
        if (In.Count == 0 && list.Count == 0) return;
        In = list;
        OnPropertyChanged(nameof(In));
        OnPropertyChanged(nameof(Filed));
        OnPropertyChanged(nameof(UsedText));
        OnPropertyChanged(nameof(UsedTip));
    }

    public Clip ToClip() => new()
    {
        Id = 0, SourceType = "url", WebItemId = Item.Id, Url = Item.Url, Title = Item.Title, WTitle = Item.Title, WUrl = Item.Url,
        WThumb = Item.Thumbnail, WProvider = Item.Provider, WDuration = Item.Duration, WPlayMode = Item.PlayMode, WDownload = Item.DownloadPath,
    };
}

/// <summary>The profile's web-link library (links can be used by many catalogs), on its shelves: Inbox, Dump, Web 2.</summary>
public sealed partial class WebLinksVM : PageVM, IAssignHost
{
    public override string NavKey => "web";
    public override string Title => "Web links";

    private List<WebLinkVM> _all = [];
    private List<WebLinkVM> _selection = [];
    private readonly bool _ready;
    public ObservableCollection<WebLinkVM> Items { get; } = [];

    public WebLinksVM()
    {
        _showStrip = Prefs.Flag("web.strip", true);
        _layout = Prefs.Pick("web.layout", "list", "list", "grid");
        _size = Prefs.Pick("web.size", "md", "sm", "md", "lg");
        Assign = new AssignPanelVM(this);
        Assign.HideRequested += (_, _) => ShowStrip = false;
        _ready = true;
    }

    public AssignPanelVM Assign { get; }

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _bucket = "all";
    [ObservableProperty] private string _newUrl = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _errorsOnly;
    [ObservableProperty] private bool _unfiledOnly;
    [ObservableProperty] private bool _showStrip;
    [ObservableProperty] private int _inboxCount;
    [ObservableProperty] private int _dumpCount;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowWeb2))] private int _web2Count;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))] private int _selectedCount;
    /// <summary>"list" (rows with the play mode) or "grid" (tiles).</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsGrid))] private string _layout;
    /// <summary>The tiles' size: sm, md or lg.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TileWidth))] private string _size;

    public bool IsGrid => Layout == "grid";
    /// <summary>The smallest tile width for the chosen size (tiles stretch to fill the row).</summary>
    public double TileWidth => Size switch { "sm" => 190, "lg" => 300, _ => 236 };
    /// <summary>The tiles must lay out again (layout or size changed).</summary>
    public event EventHandler? ViewChanged;

    /// <summary>Web 2 is the Docker app's second shelf: shown when it has links.</summary>
    public bool ShowWeb2 => Web2Count > 0 || Bucket == Shelves.Web2;
    public bool HasSelection => SelectedCount > 0;

    public IEnumerable<KeyValuePair<string, string>> ModeChoices => LinkActions.Modes.Select(m => new KeyValuePair<string, string>(m.Value, m.Label));

    public override async Task ActivateAsync()
    {
        LinkProber.Probed -= OnProbed;
        LinkProber.Probed += OnProbed;
        await ReloadAsync();
        await Assign.LoadAsync();
        LinkProber.Probe(_all.Where(w => WebProbe.Due(w.Item)).Select(w => w.Id));
    }

    public override void Deactivate() => LinkProber.Probed -= OnProbed;

    private async Task ReloadAsync()
    {
        var pid = ProfileId;
        var (items, inLinks) = await Task.Run(() => (Lib.Web.ForProfile(pid), Lib.Web.CatalogsOfLinks(pid)));
        var old = _all.ToDictionary(w => w.Id);
        _all = items.Select(w =>
        {
            if (old.TryGetValue(w.Id, out var vm)) vm.Refresh(w);
            else vm = new WebLinkVM(w);
            vm.SetIn(inLinks.TryGetValue(w.Id, out var cats) ? cats : []);
            return vm;
        }).ToList();
        Apply();
    }

    private async Task RefreshMembershipAsync()
    {
        var pid = ProfileId;
        var inLinks = await Task.Run(() => Lib.Web.CatalogsOfLinks(pid));
        foreach (var w in _all) w.SetIn(inLinks.TryGetValue(w.Id, out var cats) ? cats : []);
        if (UnfiledOnly) Apply();
        Assign.OnSelection();
        Shell.RefreshDumpCount();
    }

    private void OnProbed(WebItem w)
    {
        if (_all.FirstOrDefault(x => x.Id == w.Id) is not { } vm) return;
        WebRepo.CopyDetails(w, vm.Item);
        vm.Refresh(vm.Item);
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnBucketChanged(string value) { OnPropertyChanged(nameof(ShowWeb2)); Apply(); }
    partial void OnErrorsOnlyChanged(bool value) => Apply();
    partial void OnUnfiledOnlyChanged(bool value) => Apply();
    partial void OnShowStripChanged(bool value) { if (_ready) Prefs.Set("web.strip", value); }
    partial void OnLayoutChanged(string value) { if (_ready) { Prefs.Set("web.layout", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }
    partial void OnSizeChanged(string value) { if (_ready) { Prefs.Set("web.size", value); ViewChanged?.Invoke(this, EventArgs.Empty); } }

    private void Apply()
    {
        InboxCount = _all.Count(w => w.Item.Bucket == Shelves.Inbox);
        DumpCount = _all.Count(w => w.Item.Bucket == Shelves.Dump);
        Web2Count = _all.Count(w => w.Item.Bucket == Shelves.Web2);
        IEnumerable<WebLinkVM> q = _all;
        if (Bucket != "all") q = q.Where(w => w.Item.Bucket == Bucket);
        if (ErrorsOnly) q = q.Where(w => w.IsError);
        if (UnfiledOnly) q = q.Where(w => !w.Filed);
        var s = Search.Trim();
        if (s.Length > 0) q = q.Where(w => w.Title.Contains(s, StringComparison.CurrentCultureIgnoreCase) || w.Url.Contains(s, StringComparison.OrdinalIgnoreCase) || w.Provider.Contains(s, StringComparison.OrdinalIgnoreCase));
        var list = q.ToList();
        Sync(Items, list);
        Summary = list.Count == _all.Count ? LinkActions.Count(_all.Count, "link", "links") : $"{list.Count:N0} of {LinkActions.Count(_all.Count, "link", "links")}";
    }

    /// <summary>
    /// Make the shown list match <paramref name="next"/> by removing and inserting only what changed, so the list keeps
    /// its scroll position and selection (filters keep the order, so that is enough; else it is rebuilt).
    /// </summary>
    private static void Sync(ObservableCollection<WebLinkVM> target, List<WebLinkVM> next)
    {
        var keep = next.ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i])) target.RemoveAt(i);
        var have = target.ToHashSet();
        var j = 0;
        foreach (var x in next)
        {
            if (j < target.Count && ReferenceEquals(target[j], x)) { j++; continue; }
            if (have.Contains(x)) { Rebuild(); return; }
            target.Insert(j++, x);
        }
        return;

        void Rebuild()
        {
            target.Clear();
            foreach (var x in next) target.Add(x);
        }
    }

    /// <summary>The list's selection (the view tells), for the strip and the menus.</summary>
    public void SetSelection(List<WebLinkVM> selection)
    {
        _selection = selection;
        SelectedCount = selection.Count;
        AssignSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- IAssignHost ----------------------------------------------------------------------------------

    public int AssignCount => _selection.Count;
    public string AssignNoun => LinkActions.Count(_selection.Count, "link", "links");
    public bool CatalogsOnly => false;
    public event EventHandler? AssignSelectionChanged;

    public Dictionary<long, int> Membership()
    {
        var map = new Dictionary<long, int>();
        foreach (var w in _selection)
            foreach (var c in w.In) map[c.Id] = map.GetValueOrDefault(c.Id) + 1;
        return map;
    }

    public async Task<AssignOutcome> AssignAsync(CatalogRef target)
    {
        var ids = _selection.Select(w => w.Id).ToList();
        var made = await Task.Run(() => Lib.Clips.AssignWebItems(target.Id, ids));
        foreach (var w in _selection.Where(w => w.In.All(c => c.Id != target.Id))) w.Item.UsedIn++;
        await RefreshMembershipAsync();
        return new AssignOutcome(made.Count, ids.Count - made.Count, LinkActions.Count(made.Count, "link", "links"), "Added",
            made.Count == 0 ? null : async () =>
            {
                await Task.Run(() => Lib.Clips.Delete(made));
                await ReloadAsync();
                Assign.OnSelection();
                Shell.RefreshDumpCount();
                Shell.Toast("Taken back out", "ok");
            });
    }

    [RelayCommand]
    private void ToggleStrip() => ShowStrip = !ShowStrip;

    // ---- adding ---------------------------------------------------------------------------------------

    /// <summary>Adds every link in the box: one address, or any text with many in it.</summary>
    [RelayCommand]
    private async Task Add()
    {
        var links = LinkParser.Extract(NewUrl);
        if (links.Count == 0) { Shell.Toast("Paste a web address (https://…)", "error"); return; }
        NewUrl = "";
        await AddLinks(links);
    }

    [RelayCommand]
    private async Task PasteList()
    {
        var text = await Dialogs.Prompt("Add many links", "Text with links", null, "Add links", multiline: true,
            placeholder: "Paste anything: a list, a chat, notes, a page's source… Every http(s) link in it is added once.");
        if (text is null) return;
        var links = LinkParser.Extract(text);
        if (links.Count == 0) { Shell.Toast("No links found in that text", "error"); return; }
        await AddLinks(links);
    }

    [RelayCommand]
    private async Task ImportFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import links from a file",
            Filter = "Lists, sheets and pages|*.txt;*.csv;*.tsv;*.md;*.json;*.html;*.htm;*.xml;*.xlsx;*.xlsm;*.url|All files|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        List<string> links;
        try { links = await Task.Run(() => LinkParser.ExtractFromFile(dlg.FileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            Shell.Toast($"Could not read the file: {e.Message}", "error");
            return;
        }
        if (links.Count == 0) { Shell.Toast("No links found in that file", "error"); return; }
        // Show what was found: a page or sheet can carry links nobody wants (menus, images); remove lines before adding.
        var text = await Dialogs.Prompt($"{links.Count} link{(links.Count == 1 ? "" : "s")} found", $"From “{Path.GetFileName(dlg.FileName)}” — remove any you don't want",
            string.Join(Environment.NewLine, links), "Add links", multiline: true);
        if (text is null) return;
        links = LinkParser.Extract(text);
        if (links.Count > 0) await AddLinks(links);
    }

    /// <summary>Adds links to the profile's Inbox (those already in the library are skipped), then reads their details in the background.</summary>
    public async Task AddLinks(IReadOnlyList<string> links)
    {
        var pid = ProfileId;
        var (added, existing) = await Task.Run(() => Lib.Web.AddMany(pid, links));
        var already = existing.Count == 0 ? "" : $", {existing.Count:N0} already in the library";
        Shell.Toast(added.Count switch
        {
            0 when existing.Count == 1 => "That link is already in the library",
            0 => $"All {existing.Count:N0} links are already in the library",
            1 => $"Link added{already}",
            _ => $"{added.Count:N0} links added{already}",
        }, added.Count > 0 ? "ok" : "info");
        await ReloadAsync();
        LinkProber.Probe(added);
    }

    // ---- what can be done with links ------------------------------------------------------------------

    /// <summary>Reads the links' pages again (title, picture, length; a gone page shows as a problem).</summary>
    public void RefreshDetails(IReadOnlyList<WebLinkVM> links)
    {
        if (!App.Online) { Shell.Toast("The app runs offline", "error"); return; }
        LinkProber.Probe(links.Select(l => l.Id), refresh: true);
        Shell.Toast(links.Count == 1 ? "Reading the page again…" : $"Reading {links.Count:N0} pages again…");
    }

    public void Play(WebLinkVM w)
    {
        var queue = Items.Select(x => new ClipVM(x.ToClip())).ToList();
        PlayerWindow.Play(queue, Items.IndexOf(w), null);
    }

    public async Task Edit(WebLinkVM w)
    {
        var bucket = w.Item.Bucket;
        if (!await LinkActions.EditAsync(w.Item)) return;
        w.Refresh(w.Item);
        w.PlayMode = w.Item.PlayMode;
        if (w.Item.Bucket != bucket) { Apply(); Shell.RefreshDumpCount(); }
    }

    public async Task Delete(IReadOnlyList<WebLinkVM> links)
    {
        if (!await LinkActions.DeleteAsync(links.Select(l => l.Item).ToList(), links.Sum(l => l.UsedIn))) return;
        var gone = links.ToHashSet();
        _all.RemoveAll(gone.Contains);
        Apply();
        Shell.RefreshDumpCount();
    }

    /// <summary>Put links on another shelf (catalogs keep using them). Can be undone.</summary>
    public Task MoveTo(IReadOnlyList<WebLinkVM> links, string bucket) => MoveEach(links.Select(l => (l, bucket)).ToList());

    /// <summary>Put each link on its own shelf (the shelf keys move a mixed selection both ways). Can be undone.</summary>
    public async Task MoveEach(IReadOnlyList<(WebLinkVM Link, string To)> moves)
    {
        var real = moves.Where(m => m.Link.Item.Bucket != m.To).DistinctBy(m => m.Link.Id).ToList();
        if (real.Count == 0) return;
        var from = real.ToDictionary(m => m.Link, m => m.Link.Item.Bucket);
        await Task.Run(() => { foreach (var g in real.GroupBy(m => m.To)) Lib.Web.MoveTo(g.Select(m => m.Link.Id).ToList(), g.Key); });
        foreach (var (l, to) in real) { l.Item.Bucket = to; l.Item.Position = 0; l.Refresh(l.Item); }
        Apply();
        Shell.RefreshDumpCount();
        var targets = real.Select(m => m.To).Distinct().ToList();
        var what = LinkActions.Count(real.Count, "link", "links");
        Shell.Toast(targets.Count == 1 ? $"Moved {what} to {ShelfName(targets[0])}" : $"Moved {what} between the Inbox and Web 2", "ok", "Undo", async () =>
        {
            await Task.Run(() => { foreach (var g in from.GroupBy(kv => kv.Value)) Lib.Web.MoveTo(g.Select(kv => kv.Key.Id).ToList(), g.Key); });
            foreach (var (l, b) in from) { l.Item.Bucket = b; l.Refresh(l.Item); }
            Apply();
            Shell.RefreshDumpCount();
        });
    }

    /// <summary>
    /// A shelf key on the selection: to the Dump; back from the Dump to the Inbox; or across to the other shelf
    /// (Inbox, that is Web 1, and Web 2; links on no shelf go to Web 2, links on the Dump stay).
    /// </summary>
    public async Task ShelfKey(string action, IReadOnlyList<WebLinkVM> sel)
    {
        switch (action)
        {
            case "shelf.dump":
                await MoveTo(sel, Shelves.Dump);
                break;
            case "shelf.restore":
                var dumped = sel.Where(l => l.Item.Bucket == Shelves.Dump).ToList();
                if (dumped.Count == 0) Shell.Toast("None of the selected links is on the Dump");
                else await MoveTo(dumped, Shelves.Inbox);
                break;
            case "shelf.other":
                var moves = sel.Where(l => l.Item.Bucket != Shelves.Dump).Select(l => (l, l.Item.Bucket == Shelves.Web2 ? Shelves.Inbox : Shelves.Web2)).ToList();
                if (moves.Count == 0) Shell.Toast($"Those links are on the Dump: {KeyMap.Display(KeyMap.Find("shelf.restore")!)} puts them back in the Inbox");
                else await MoveEach(moves);
                break;
        }
    }

    public static string ShelfName(string bucket) => bucket switch { Shelves.Inbox => "the Inbox", Shelves.Dump => "the Dump", Shelves.Filed => "no shelf", _ => "Web 2" };

    /// <summary>File links with the catalog picker (when the strip is hidden).</summary>
    public async Task AddToCatalog(IReadOnlyList<WebLinkVM> links)
    {
        if (links.Count == 0) return;
        var target = await CatalogPicker.PickAsync(ProfileId, $"Add {LinkActions.Count(links.Count, "link", "links")} to…");
        if (target is null) return;
        var made = Lib.Clips.AssignWebItems(target.Value.Id, links.Select(l => l.Id).ToList());
        Shell.Toast(made.Count == 0 ? $"Already in “{target.Value.Name}”" : $"Added {LinkActions.Count(made.Count, "link", "links")} to “{target.Value.Name}”", "ok");
        await RefreshMembershipAsync();
    }
}

/// <summary>Choose a catalog (or playlist) of the profile, or create one.</summary>
public static class CatalogPicker
{
    public static async Task<(long Id, string Name)?> PickAsync(long profileId, string title)
    {
        var lib = App.Lib;
        var cats = lib.Catalogs.Cards(profileId).Concat(lib.Catalogs.Cards(profileId, "playlist")).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var f = new Form();
        var pick = f.Combo("Catalog", new[] { ("new", "＋ New catalog…") }.Concat(cats.Select(c => (c.Id.ToString(), c.Kind == "playlist" ? $"{c.Name} (playlist)" : c.Name))), cats.FirstOrDefault()?.Id.ToString());
        var newName = f.Text("New catalog name", "", "only when creating a new one");
        if (!await Dialogs.Show(title, f.Panel, "Add")) return null;
        if (pick() == "new")
        {
            var n = newName().Trim();
            if (n.Length == 0) { ShellVM.Instance.Toast("Enter a name for the new catalog.", "error"); return null; }
            try { return (lib.Catalogs.Create(profileId, n), n); }
            catch (DuplicateNameException e) { ShellVM.Instance.Toast(e.Message, "error"); return null; }
        }
        return long.TryParse(pick(), out var id) ? (id, cats.First(c => c.Id == id).Name) : null;
    }
}
