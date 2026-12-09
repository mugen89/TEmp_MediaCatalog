using System.Collections.ObjectModel;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BasicMedia.Desktop.ViewModels;

public sealed class ProfileCardVM(Profile p)
{
    public Profile Profile { get; } = p;
    public string Name => Profile.Name;
    public string Initials => ShellVM.Initials(Profile.Name, Profile.Icon);
    public string Color => Profile.Color;
    public bool IsLocked => Profile.IsLocked;
    public string Meta => $"{Profile.CatalogCount} catalog{(Profile.CatalogCount == 1 ? "" : "s")} · {PageStyles.Label(Profile.PageStyle)} pages";
    public string? Description => Profile.Description;
    public string Opened => Profile.LastOpenedAt is null ? "" : $"Opened {Core.Data.Iso.Ago(Profile.LastOpenedAt)}";
}

/// <summary>The profile picker: each profile is its own space with its own categories and catalogs.</summary>
public sealed partial class ProfilesVM : PageVM
{
    public override string NavKey => "profiles";
    public override string Title => "Profiles";
    public ObservableCollection<ProfileCardVM> Profiles { get; } = [];

    public override Task ActivateAsync()
    {
        Profiles.Clear();
        foreach (var p in Lib.Profiles.All()) Profiles.Add(new ProfileCardVM(p));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task Open(ProfileCardVM card) => await Shell.OpenProfileAsync(card.Profile);

    [RelayCommand]
    private async Task New()
    {
        if (await ProfileEditor.EditAsync(null)) await ActivateAsync();
    }

    public async Task Edit(ProfileCardVM card)
    {
        if (card.IsLocked)
        {
            var pin = await Dialogs.Pin($"Unlock “{card.Name}”", "Enter the PIN to edit this profile.");
            if (pin is null) return;
            if (!Core.Data.ProfileRepo.VerifyPin(card.Profile, pin)) { Shell.Toast("Wrong PIN", "error"); return; }
        }
        if (await ProfileEditor.EditAsync(card.Profile)) await ActivateAsync();
    }

    public async Task Delete(ProfileCardVM card)
    {
        if (card.IsLocked)
        {
            var pin = await Dialogs.Pin($"Unlock “{card.Name}”", "Enter the PIN to delete this profile.");
            if (pin is null || !Core.Data.ProfileRepo.VerifyPin(card.Profile, pin)) { if (pin is not null) Shell.Toast("Wrong PIN", "error"); return; }
        }
        if (!await Dialogs.Confirm($"Delete profile “{card.Name}”?",
                $"This deletes its {card.Profile.CatalogCount} catalogs, playlists, categories, web links and folder list from BasicMedia. Media files on disk are not touched. This cannot be undone.")) return;
        Lib.Profiles.Delete(card.Profile.Id);
        await ActivateAsync();
    }
}
