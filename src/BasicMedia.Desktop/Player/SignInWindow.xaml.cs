using System.Windows;
using BasicMedia.Desktop.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace BasicMedia.Desktop.Player;

/// <summary>
/// Google's own sign-in page in the player's browser profile (<see cref="WebEnv"/>): signing in here makes YouTube
/// embeds and pages in the player play as the user. The app never sees or stores the password; the page is Google's.
/// </summary>
public partial class SignInWindow : Window
{
    public const string YouTubeSignIn = "https://accounts.google.com/ServiceLogin?service=youtube&passive=true&continue=https%3A%2F%2Fwww.youtube.com%2F";
    private static SignInWindow? _open;
    private readonly string _start;

    /// <summary>Opens the sign-in window (or brings the open one forward) at <paramref name="uri"/> (YouTube's sign-in by default).</summary>
    public static void Open(string? uri = null, Window? owner = null)
    {
        if (_open is not null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = new SignInWindow(WebEnv.IsSignIn(uri) ? uri! : YouTubeSignIn);
        if (owner is { IsVisible: true }) _open.Owner = owner;
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>Raised when the window closes, so an open player can try the video again.</summary>
    public static event Action? Finished;

    private SignInWindow(string start)
    {
        _start = start;
        InitializeComponent();
        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) => Finished?.Invoke();
    }

    private async Task InitAsync()
    {
        try
        {
            await Web.EnsureCoreWebView2Async(await WebEnv.GetAsync());
            var core = Web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true; // Google's "help" and "try another way" links: stay in this window
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == "https") core.Navigate(e.Uri);
            };
            core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            core.Navigate(_start);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Hint.Text = "The Microsoft Edge WebView2 runtime is missing, so the app can't show Google's sign-in page.";
        }
        catch (Exception e)
        {
            App.Log(e);
            Hint.Text = $"The sign-in page could not open: {e.Message}";
        }
    }

    private void Done_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>For dev screenshots: the window as it is, then closed. Returns a log note (where the page is).</summary>
    internal static async Task<string> DevShotAsync(string file, int waitSeconds)
    {
        Open();
        var w = _open!;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        await Task.Delay(TimeSpan.FromSeconds(waitSeconds));
        if (w.Web.CoreWebView2 is not { } core) { w.Close(); return $"fail signin: the web view did not start | {w.Hint.Text}"; }
        await using (var fs = System.IO.File.Create(file)) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        var where = new Uri(core.Source).GetLeftPart(UriPartial.Path);
        var title = core.DocumentTitle;
        w.Close();
        return $"ok   {file} | at {where} | title \"{title}\"";
    }

    /// <summary>Deletes the Google and YouTube cookies of the app's browser profile (other sites keep theirs).</summary>
    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (Web.CoreWebView2 is not { } core) return;
        try
        {
            var n = 0;
            foreach (var url in new[] { "https://www.youtube.com", "https://youtube.com", "https://accounts.youtube.com", "https://www.google.com",
                         "https://accounts.google.com", "https://google.com", "https://myaccount.google.com" })
                foreach (var cookie in await core.CookieManager.GetCookiesAsync(url))
                {
                    core.CookieManager.DeleteCookie(cookie);
                    n++;
                }
            ShellVM.Instance.Toast(n > 0 ? "Signed out of Google and YouTube in the player" : "The player was not signed in");
            core.Navigate(YouTubeSignIn);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShellVM.Instance.Toast($"Could not sign out: {ex.Message}", "error");
        }
    }
}
