using System.Collections.ObjectModel;
using System.Windows.Threading;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>A page shown in the shell's content area.</summary>
public abstract partial class PageVM : ObservableObject
{
    public abstract string NavKey { get; }
    public virtual string Title => "";
    /// <summary>Reload data when navigated to (also on Back).</summary>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    protected static Library Lib => App.Lib;
    protected static ShellVM Shell => ShellVM.Instance;
    protected static long ProfileId => Shell.Profile?.Id ?? 0;
}

public sealed partial class ToastVM(string text, string kind) : ObservableObject
{
    public string Text { get; } = text;
    public string Kind { get; } = kind;
    public string Icon => Kind switch { "error" => Controls.Glyph.Warning, "ok" => Controls.Glyph.Check, _ => Controls.Glyph.Info };
}

public sealed partial class ShellVM : ObservableObject
{
    public static ShellVM Instance { get; private set; } = null!;
    private readonly Stack<PageVM> _back = new();

    public ShellVM() { Instance = this; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProfile), nameof(ProfileInitials), nameof(ProfileName))]
    private Profile? _profile;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanGoBack), nameof(PageTitle))]
    private PageVM? _page;

    [ObservableProperty] private string _nav = "home";

    public ObservableCollection<ToastVM> Toasts { get; } = [];
    public bool HasProfile => Profile is not null;
    public bool CanGoBack => _back.Count > 0;
    public string PageTitle => Page?.Title ?? "";
    public string ProfileName => Profile?.Name ?? "";
    public string ProfileInitials => Initials(Profile?.Name, Profile?.Icon);
    public string Version => UpdatesVM.CurrentVersion.ToString();
    public UpdatesVM Updates => UpdatesVM.Instance;

    public static string Initials(string? name, string? icon = null)
    {
        if (!string.IsNullOrWhiteSpace(icon)) return icon.Trim();
        var words = (name ?? "?").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length switch
        {
            0 => "?",
            1 => words[0][..Math.Min(2, words[0].Length)].ToUpperInvariant(),
            _ => $"{char.ToUpperInvariant(words[0][0])}{char.ToUpperInvariant(words[1][0])}",
        };
    }

    /// <summary>Open the last used profile when possible, else the profile picker.</summary>
    public void Start()
    {
        var all = Lib.Profiles.All();
        if (all.Count == 0)
        {
            var id = Lib.Profiles.Create("My library");
            all = Lib.Profiles.All();
            _ = OpenProfileAsync(all.First(p => p.Id == id));
            return;
        }
        var last = long.TryParse(Lib.Settings.Get("ui.lastProfile"), out var l) ? all.FirstOrDefault(p => p.Id == l) : null;
        var pick = last is { IsLocked: false } ? last : all.Count == 1 && !all[0].IsLocked ? all[0] : null;
        if (pick is not null) _ = OpenProfileAsync(pick);
        else ShowProfiles();
    }

    private static Library Lib => App.Lib;

    public void ShowProfiles()
    {
        _back.Clear();
        Profile = null;
        ThemeManager.Apply(Lib.Settings.Get("ui.theme"));
        Go(new ProfilesVM(), push: false);
    }

    public async Task<bool> OpenProfileAsync(Profile p, bool askPin = true)
    {
        if (askPin && p.IsLocked)
        {
            while (true)
            {
                var pin = await Dialogs.Pin($"Unlock “{p.Name}”", "This profile is locked with a PIN.");
                if (pin is null) return false;
                if (ProfileRepo.VerifyPin(p, pin)) break;
                Toast("Wrong PIN", "error");
            }
        }
        Lib.Profiles.Touch(p.Id);
        Lib.Settings.Set("ui.lastProfile", p.Id.ToString());
        Profile = Lib.Profiles.Get(p.Id);
        ApplyTheme();
        _back.Clear();
        Go(new HomeVM("catalog"), push: false);
        return true;
    }

    /// <summary>Profile theme override, else the app theme.</summary>
    public void ApplyTheme() => ThemeManager.Apply(Profile?.Theme ?? Lib.Settings.Get("ui.theme"));

    public void RefreshProfile()
    {
        if (Profile is null) return;
        Profile = Lib.Profiles.Get(Profile.Id);
    }

    public void Go(PageVM page, bool push = true)
    {
        if (push && Page is not null) _back.Push(Page);
        Page = page;
        Nav = page.NavKey;
        OnPropertyChanged(nameof(CanGoBack));
        _ = SafeActivate(page);
    }

    private async Task SafeActivate(PageVM page)
    {
        try { await page.ActivateAsync(); }
        catch (Exception e) { App.Log(e); Toast($"Could not load: {e.Message}", "error"); }
    }

    [RelayCommand]
    private void Back()
    {
        if (_back.Count == 0) return;
        var p = _back.Pop();
        Page = p;
        Nav = p.NavKey;
        OnPropertyChanged(nameof(CanGoBack));
        _ = SafeActivate(p);
    }

    [RelayCommand]
    private void NavTo(string key)
    {
        if (Profile is null && key != "profiles") return;
        _back.Clear();
        PageVM page = key switch
        {
            "playlists" => new HomeVM("playlist"),
            "web" => new WebLinksVM(),
            "folders" => new FoldersVM(),
            "import" => new ImportVM(),
            "settings" => new SettingsVM(),
            "profiles" => new ProfilesVM(),
            _ => new HomeVM("catalog"),
        };
        if (key == "profiles") { ShowProfiles(); return; }
        Go(page, push: false);
    }

    [RelayCommand]
    private void SwitchProfile() => ShowProfiles();

    public void Toast(string text, string kind = "info")
    {
        var t = new ToastVM(text, kind);
        Toasts.Add(t);
        while (Toasts.Count > 4) Toasts.RemoveAt(0);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == "error" ? 6 : 3.5) };
        timer.Tick += (_, _) => { timer.Stop(); Toasts.Remove(t); };
        timer.Start();
    }

    [RelayCommand]
    private void DismissToast(ToastVM t) => Toasts.Remove(t);
}
