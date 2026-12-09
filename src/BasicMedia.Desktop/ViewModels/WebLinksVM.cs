using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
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
    public string Provider => (Item.Provider ?? Core.Data.WebRepo.ProviderOf(Item.Url)).ToUpperInvariant();
    public string? Thumb => Item.Thumbnail;
    public Brush Fallback { get; }
    public string DurationText => DurationConverter.Format(Item.Duration);
    public bool HasDuration => Item.Duration > 0;
    public string Status => Item.Status;
    public bool IsError => Item.Status == "error";
    public bool HasEmbed => !string.IsNullOrWhiteSpace(Item.EmbedHtml);
    public int UsedIn => Item.UsedIn;
    public string UsedText => Item.UsedIn == 0 ? "not in a catalog" : $"in {Item.UsedIn} catalog{(Item.UsedIn == 1 ? "" : "s")}";
    public string Added => Core.Data.Iso.Ago(Item.CreatedAt);
    public string BucketLabel => Item.Bucket == "web2" ? "Dump" : "Inbox";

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

    public Clip ToClip() => new()
    {
        Id = 0, SourceType = "url", WebItemId = Item.Id, Url = Item.Url, Title = Item.Title, WTitle = Item.Title, WUrl = Item.Url,
        WThumb = Item.Thumbnail, WProvider = Item.Provider, WDuration = Item.Duration, WPlayMode = Item.PlayMode, WDownload = Item.DownloadPath,
    };
}

/// <summary>The profile's web-link library (links can be used by many catalogs).</summary>
public sealed partial class WebLinksVM : PageVM
{
    public override string NavKey => "web";
    public override string Title => "Web links";

    private List<WebLinkVM> _all = [];
    public ObservableCollection<WebLinkVM> Items { get; } = [];
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _bucket = "all";
    [ObservableProperty] private string _newUrl = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _errorsOnly;

    public static readonly (string Value, string Label)[] Modes =
        [("auto", "Auto"), ("direct", "Direct stream"), ("embed", "Embed player"), ("page", "Site page"), ("external", "Browser")];
    public IEnumerable<KeyValuePair<string, string>> ModeChoices => Modes.Select(m => new KeyValuePair<string, string>(m.Value, m.Label));

    public override async Task ActivateAsync()
    {
        var pid = ProfileId;
        var items = await Task.Run(() => Lib.Web.ForProfile(pid));
        _all = items.Select(w => new WebLinkVM(w)).ToList();
        Apply();
        Probe(_all.Where(w => WebProbe.Due(w.Item)).Select(w => w.Id));
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnBucketChanged(string value) => Apply();
    partial void OnErrorsOnlyChanged(bool value) => Apply();

    private void Apply()
    {
        IEnumerable<WebLinkVM> q = _all;
        if (Bucket != "all") q = q.Where(w => w.Item.Bucket == Bucket);
        if (ErrorsOnly) q = q.Where(w => w.IsError);
        var s = Search.Trim();
        if (s.Length > 0) q = q.Where(w => w.Title.Contains(s, StringComparison.CurrentCultureIgnoreCase) || w.Url.Contains(s, StringComparison.OrdinalIgnoreCase) || w.Provider.Contains(s, StringComparison.OrdinalIgnoreCase));
        var list = q.ToList();
        Items.Clear();
        foreach (var w in list) Items.Add(w);
        Summary = list.Count == _all.Count ? $"{_all.Count} links" : $"{list.Count} of {_all.Count} links";
    }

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

    /// <summary>Adds links to the profile's library (those already there are skipped), then reads their details in the background.</summary>
    public async Task AddLinks(IReadOnlyList<string> links)
    {
        var pid = ProfileId;
        var (added, existing) = await Task.Run(() => Lib.Web.AddMany(pid, links));
        var already = existing == 0 ? "" : $", {existing} already in the library";
        Shell.Toast(added.Count switch
        {
            0 when existing == 1 => "That link is already in the library",
            0 => $"All {existing} links are already in the library",
            1 => $"Link added{already}",
            _ => $"{added.Count} links added{already}",
        }, added.Count > 0 ? "ok" : "info");
        await ActivateAsync();
    }

    // ---- link details (title, picture, length), read from each page ----------------------

    private static readonly SemaphoreSlim ProbeGate = new(3);
    private static readonly HashSet<long> Probing = [];

    private void Probe(IEnumerable<long> ids, bool refresh = false)
    {
        if (!App.Online) return;
        foreach (var id in ids)
            if (Probing.Add(id)) _ = ProbeOne(id, refresh);
    }

    private async Task ProbeOne(long id, bool refresh)
    {
        try
        {
            var item = await Task.Run(async () =>
            {
                await ProbeGate.WaitAsync();
                try
                {
                    if (Lib.Web.Get(id) is not { } w) return null;
                    await WebProbe.FillAsync(w, refresh);
                    Lib.Web.Update(w);
                    return w;
                }
                finally { ProbeGate.Release(); }
            });
            if (item is null) return;
            item.UsedIn = _all.FirstOrDefault(x => x.Id == id)?.UsedIn ?? 0;
            _all.FirstOrDefault(x => x.Id == id)?.Refresh(item);
        }
        catch (Exception e) { App.Log(e); }
        finally { Probing.Remove(id); }
    }

    /// <summary>Reads the links' pages again (title, picture, length; a gone page shows as a problem).</summary>
    public void RefreshDetails(IReadOnlyList<WebLinkVM> links)
    {
        if (!App.Online) { Shell.Toast("The app runs offline", "error"); return; }
        Probe(links.Select(l => l.Id), refresh: true);
        Shell.Toast(links.Count == 1 ? "Reading the page again…" : $"Reading {links.Count} pages again…");
    }

    public void Play(WebLinkVM w)
    {
        var queue = Items.Select(x => new ClipVM(x.ToClip())).ToList();
        PlayerWindow.Play(queue, Items.IndexOf(w), null);
    }

    public static void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { ShellVM.Instance.Toast($"Could not open the browser: {e.Message}", "error"); }
    }

    public async Task Edit(WebLinkVM w)
    {
        var item = w.Item;
        var f = new Form();
        var title = f.Text("Title", item.Title);
        var url = f.Text("URL", item.Url);
        var mode = f.Combo("Play with", Modes.Select(m => (m.Value, m.Label)), item.PlayMode,
            "Auto tries: downloaded copy → custom embed → embed rule → direct stream (yt-dlp) → the site's page.");
        var embed = f.Text("Custom embed HTML", item.EmbedHtml, "<iframe src=…> or <video src=…>", multiline: true,
            hint: "For sites with their own embed code. Used by Auto and Embed modes.");
        var headers = f.Text("Extra HTTP headers (JSON)", item.Headers, "{\"Referer\": \"https://…\"}");
        var bucket = f.Combo("Shelf", [("web1", "Inbox"), ("web2", "Dump")], item.Bucket);
        if (!await Dialogs.Show("Edit link", f.Panel, "Save", width: 600)) return;
        item.Title = string.IsNullOrWhiteSpace(title()) ? null : title().Trim();
        if (!string.IsNullOrWhiteSpace(url())) item.Url = url().Trim();
        item.PlayMode = mode() ?? "auto";
        item.EmbedHtml = string.IsNullOrWhiteSpace(embed()) ? null : embed().Trim();
        item.Headers = string.IsNullOrWhiteSpace(headers()) ? null : headers().Trim();
        item.Bucket = bucket() ?? "web1";
        Lib.Web.Update(item);
        w.Refresh(item);
        w.PlayMode = item.PlayMode;
    }

    public async Task Delete(WebLinkVM w)
    {
        var used = w.UsedIn > 0 ? $" It is used by {w.UsedIn} catalog clip{(w.UsedIn == 1 ? "" : "s")}, which are removed too." : "";
        if (!await Dialogs.Confirm("Delete this link?", $"“{w.Title}” is removed from the library.{used}")) return;
        Lib.Web.Delete(w.Id);
        _all.Remove(w);
        Items.Remove(w);
    }

    public void MoveBucket(WebLinkVM w)
    {
        w.Item.Bucket = w.Item.Bucket == "web2" ? "web1" : "web2";
        Lib.Web.Update(w.Item);
        w.Refresh(w.Item);
        Apply();
    }

    public async Task AddToCatalog(IReadOnlyList<WebLinkVM> links)
    {
        if (links.Count == 0) return;
        var target = await CatalogPicker.PickAsync(ProfileId, $"Add {links.Count} link{(links.Count == 1 ? "" : "s")} to…");
        if (target is null) return;
        Lib.Clips.AddWebItems(target.Value.Id, links.Select(l => l.Id));
        Shell.Toast($"Added to “{target.Value.Name}”", "ok");
        await ActivateAsync();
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
            catch (Core.Data.DuplicateNameException e) { ShellVM.Instance.Toast(e.Message, "error"); return null; }
        }
        return long.TryParse(pick(), out var id) ? (id, cats.First(c => c.Id == id).Name) : null;
    }
}
