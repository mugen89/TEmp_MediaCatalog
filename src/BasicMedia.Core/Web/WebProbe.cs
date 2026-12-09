using BasicMedia.Core.Data;
using BasicMedia.Core.Models;

namespace BasicMedia.Core.Web;

/// <summary>Fills a library link's details (title, picture, length) from its page, like the container's metadata probe.</summary>
public static class WebProbe
{
    /// <summary>
    /// Reads the link's page and fills what is missing (with <paramref name="refresh"/>, also replaces the picture and
    /// length; a title is kept, the user may have written it). A page that is gone (404/410) marks the link as a problem;
    /// a site that refuses or does not answer leaves it pending (it may still play) for a later try. True when the page was read.
    /// </summary>
    public static async Task<bool> FillAsync(WebItem w, bool refresh = false, CancellationToken ct = default)
    {
        w.LastCheck = Db.Now();
        try
        {
            var info = await PageInspector.FetchAsync(w.Url, ct);
            if (string.IsNullOrWhiteSpace(w.Title) && !string.IsNullOrWhiteSpace(info.Title))
                w.Title = info.Title.Length > 300 ? info.Title[..300].TrimEnd() + "…" : info.Title;
            if (string.IsNullOrWhiteSpace(w.Title) && info.Media.Count == 1 && info.Media[0].Url == info.Url)
                w.Title = FileTitle(info.Url); // the link is a media file: its name is the best title there is
            if ((refresh || string.IsNullOrWhiteSpace(w.Thumbnail)) && IsHttp(info.Thumbnail)) w.Thumbnail = info.Thumbnail;
            if ((refresh || w.Duration <= 0) && info.Duration > 0) w.Duration = info.Duration;
            w.Status = "ready";
            w.Error = null;
            return true;
        }
        catch (PageFetchException e) when (e.Status is 404 or 410)
        {
            w.Status = "error";
            w.Error = e.Message;
        }
        catch (Exception e) when (e is HttpRequestException or PageFetchException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            w.Error = e is OperationCanceledException ? "The site did not answer in time." : e.Message;
        }
        return false;
    }

    /// <summary>A link whose details were never read, or whose last try failed more than six hours ago.</summary>
    public static bool Due(WebItem w) =>
        w.Status == "pending" && (Iso.Parse(w.LastCheck) is not { } last || DateTime.UtcNow - last > TimeSpan.FromHours(6));

    private static bool IsHttp(string? url) =>
        url is not null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    private static string? FileTitle(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(u.AbsolutePath));
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
