using System.Diagnostics;
using System.Windows;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Core.Web;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// Reads links' pages in the background (title, picture, length), three at a time, and tells every page that shows
/// links. Only the page details are saved, so shelves and settings changed meanwhile are kept.
/// </summary>
public static class LinkProber
{
    private static readonly SemaphoreSlim Gate = new(3);
    private static readonly HashSet<long> Running = [];

    /// <summary>Raised on the UI thread with the link as read from its page.</summary>
    public static event Action<WebItem>? Probed;

    public static void Probe(IEnumerable<long> ids, bool refresh = false)
    {
        if (!App.Online) return;
        foreach (var id in ids)
            if (Running.Add(id)) _ = Run(id, refresh);
    }

    private static async Task Run(long id, bool refresh)
    {
        try
        {
            var item = await Task.Run(async () =>
            {
                await Gate.WaitAsync();
                try
                {
                    if (App.Lib.Web.Get(id) is not { } w) return null;
                    await WebProbe.FillAsync(w, refresh);
                    App.Lib.Web.UpdateDetails(w);
                    return w;
                }
                finally { Gate.Release(); }
            });
            if (item is not null) Probed?.Invoke(item);
        }
        catch (Exception e) { App.Log(e); }
        finally { Running.Remove(id); }
    }
}

/// <summary>What the Web links page and the Dump do to links the same way.</summary>
public static class LinkActions
{
    public static readonly (string Value, string Label)[] Modes =
        [("auto", "Auto"), ("direct", "Direct stream"), ("embed", "Embed player"), ("page", "Site page"), ("external", "Browser")];

    public static readonly (string Value, string Label)[] ShelfChoices =
        [(Shelves.Inbox, "Inbox"), (Shelves.Dump, "Dump"), (Shelves.Web2, "Web 2")];

    /// <summary>The link's edit dialog. Returns false when cancelled.</summary>
    public static async Task<bool> EditAsync(WebItem item)
    {
        var f = new Form();
        var title = f.Text("Title", item.Title);
        var url = f.Text("URL", item.Url);
        var mode = f.Combo("Play with", Modes.Select(m => (m.Value, m.Label)), item.PlayMode,
            "Auto tries: downloaded copy → custom embed → embed rule → direct stream (yt-dlp) → the site's page.");
        var embed = f.Text("Custom embed HTML", item.EmbedHtml, "<iframe src=…> or <video src=…>", multiline: true,
            hint: "For sites with their own embed code. Used by Auto and Embed modes.");
        var headers = f.Text("Extra HTTP headers (JSON)", item.Headers, "{\"Referer\": \"https://…\"}");
        var shelf = f.Combo("Shelf", ShelfChoices.Where(s => s.Value != Shelves.Web2 || item.Bucket == Shelves.Web2)
                .Concat(item.Bucket == Shelves.Filed ? [(Shelves.Filed, "No shelf (only in catalogs)")] : []), item.Bucket,
            "The Inbox is where new links land; the Dump is where links wait to be filed into catalogs.");
        if (!await Dialogs.Show("Edit link", f.Panel, "Save", width: 600)) return false;
        item.Title = string.IsNullOrWhiteSpace(title()) ? null : title().Trim();
        if (!string.IsNullOrWhiteSpace(url())) item.Url = url().Trim();
        item.PlayMode = mode() ?? "auto";
        item.EmbedHtml = string.IsNullOrWhiteSpace(embed()) ? null : embed().Trim();
        item.Headers = string.IsNullOrWhiteSpace(headers()) ? null : headers().Trim();
        item.Bucket = shelf() is { } b && Shelves.IsValid(b) ? b : item.Bucket;
        App.Lib.Web.Update(item);
        return true;
    }

    /// <summary>
    /// Delete links from the library after asking. Their catalog clips go too, screenshot files included.
    /// Returns false when cancelled.
    /// </summary>
    public static async Task<bool> DeleteAsync(IReadOnlyList<WebItem> links, int usedIn)
    {
        if (links.Count == 0) return false;
        var what = links.Count == 1 ? $"“{Short(links[0].Title ?? links[0].Url)}” is" : $"{links.Count} links are";
        var used = usedIn == 0 ? "" : $" {usedIn} catalog clip{(usedIn == 1 ? " plays" : "s play")} {(links.Count == 1 ? "it" : "them")} and will be removed too, with {(usedIn == 1 ? "its" : "their")} ratings, notes and screenshots.";
        if (!await Dialogs.Confirm(links.Count == 1 ? "Delete this link?" : $"Delete {links.Count} links?", $"{what} removed from the library.{used}")) return false;
        var ids = links.Select(l => l.Id).ToList();
        await Task.Run(() =>
        {
            App.Lib.Clips.Delete(App.Lib.Clips.ItemsForLinks(ids));
            App.Lib.Web.DeleteMany(ids);
        });
        return true;
    }

    public static void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { ShellVM.Instance.Toast($"Could not open the browser: {e.Message}", "error"); }
    }

    public static void Reveal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    public static void Copy(string? text, string done = "Copied")
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); ShellVM.Instance.Toast(done); }
        catch { ShellVM.Instance.Toast("The clipboard is busy, try again.", "error"); }
    }

    public static string Short(string s, int max = 60) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>"1 link", "3 links and 2 files".</summary>
    public static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";
}
