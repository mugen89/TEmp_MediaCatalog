using System.IO;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// The app's one browser profile (<c>Data\cache\webview</c>), shared by the player and the sign-in window, so a site
/// signed into once (YouTube) stays signed in for playback. WebView2 needs the same options for every control that
/// uses one profile folder, so they all come from here.
/// </summary>
public static class WebEnv
{
    private static Task<CoreWebView2Environment>? _env;

    public static Task<CoreWebView2Environment> GetAsync()
    {
        if (_env is { IsFaulted: true } or { IsCanceled: true }) _env = null; // let a later try (runtime installed meanwhile) work
        return _env ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(App.Paths.CacheDir, "webview"),
            new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
    }

    /// <summary>A Google or YouTube sign-in page (what an embed's "Sign in" link opens).</summary>
    public static bool IsSignIn(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == "https"
        && (u.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
            || (u.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.StartsWith("/signin", StringComparison.OrdinalIgnoreCase)));
}
