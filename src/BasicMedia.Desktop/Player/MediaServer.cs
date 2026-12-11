using System.IO;
using System.Reflection;
using BasicMedia.Core.Playback;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// The player's two sources. https://bm.local serves the player page (an embedded resource) through WebView2's
/// request interception. Media does not go that way, because WebView2 reads an intercepted response to the end, one
/// response at a time, before the page sees a byte. Local files and proxied streams come instead from a
/// <see cref="StreamServer"/> on 127.0.0.1, which streams them, honours Range for seeking, and stops when the player
/// hangs up. Only files and streams the app registered are reachable; tokens are random and per session.
/// </summary>
public sealed class MediaServer : IDisposable
{
    public const string Origin = "https://bm.local";
    private readonly StreamServer _streams = new(Origin) { OnError = App.Log };

    /// <summary>A URL for a local file (CORS-enabled for <see cref="Origin"/>, so screenshots can read frames).</summary>
    public string RegisterFile(string path) => _streams.AddFile(path);

    /// <summary>A URL that streams <paramref name="url"/> with <paramref name="headers"/> (HLS playlists are rewritten to stay on the proxy).</summary>
    public string RegisterProxy(string url, IReadOnlyDictionary<string, string> headers) => _streams.AddProxy(url, headers);

    /// <summary>What a media server address plays: the file, or the remote stream and its headers (null if it isn't one).</summary>
    public StreamSource? SourceOf(string uri) => _streams.SourceOf(uri);

    /// <summary>Is this a request for the media server (the player must not block or intercept it)?</summary>
    public bool IsStream(string uri) => uri.StartsWith(_streams.Origin + "/", StringComparison.Ordinal);

    /// <summary>Answers a https://bm.local request: the player's page, or the page that plays clips together.</summary>
    public void Handle(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = new Uri(e.Request.Uri).AbsolutePath.Trim('/');
        if (path is "player.html" or "grid.html" && Assembly.GetExecutingAssembly().GetManifestResourceStream($"BasicMedia.Desktop.Player.{path}") is { } s)
            e.Response = env.CreateWebResourceResponse(s, 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        else
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
    }

    /// <summary>An embedded text resource of the player (focus.js…).</summary>
    public static string Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"BasicMedia.Desktop.Player.{name}")
            ?? throw new FileNotFoundException(name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public void Dispose() => _streams.Dispose();
}
