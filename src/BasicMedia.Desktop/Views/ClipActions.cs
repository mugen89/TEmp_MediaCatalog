using System.Windows.Input;
using BasicMedia.Core.Data;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Player;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>
/// What can be done to a clip wherever it shows or plays (its rating, its name, its screenshots), and the player's
/// queue: Ctrl+click on a clip, Add to the queue and Play next put it in the run that is playing.
/// </summary>
public static class ClipActions
{
    /// <summary>A clip was edited (renamed, rated) somewhere: the player and the grid show its new state.</summary>
    public static event Action<ClipVM>? Edited;

    /// <summary>A catalog clip can be rated, renamed and given screenshots; links and files outside catalogs can't.</summary>
    public static bool CanEdit(ClipVM c) => c.Id > 0;

    public static void Rate(ClipVM c, int value, CatalogVM? owner = null)
    {
        if (!CanEdit(c)) return;
        value = Math.Clamp(value, 0, 5);
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Rating = value });
        c.Rating = value;
        owner?.ClipChanged(c.Id);
        Edited?.Invoke(c);
    }

    /// <summary>Gives the clip a name of its own; an empty one goes back to its link's title or its file's name.</summary>
    public static void Rename(ClipVM c, string? name, CatalogVM? owner = null)
    {
        if (!CanEdit(c)) return;
        App.Lib.Clips.Patch(c.Id, new ClipPatch { Title = name?.Trim() ?? "" });
        Refresh(c, owner);
    }

    /// <summary>Asks for the new name (in the main window) and renames the clip. False when cancelled.</summary>
    public static async Task<bool> RenameAsync(ClipVM c, CatalogVM? owner = null)
    {
        if (!CanEdit(c)) return false;
        var name = await Dialogs.Prompt("Rename the clip", "Name", c.Title, placeholder: c.IsWeb ? "Empty: the link's own title" : "Empty: the file's name");
        if (name is null || name.Trim() == c.Title) return false;
        Rename(c, name, owner);
        ShellVM.Instance?.Toast(RenamedText(c, name), "ok");
        return true;
    }

    /// <summary>What a rename did, for a toast: an empty name gives the clip back its link's title or its file's name.</summary>
    public static string RenamedText(ClipVM c, string name) =>
        name.Trim().Length > 0 ? "Renamed" : c.IsWeb ? "Back to the link's own title" : "Back to the file's name";

    /// <summary>Re-reads the clip after a change made elsewhere (a screenshot, a cover) and tells whoever shows it.</summary>
    public static void Refresh(ClipVM c, CatalogVM? owner = null)
    {
        if (c.Id > 0 && App.Lib.Clips.Get(c.Id) is { } fresh) c.Reload(fresh);
        owner?.ClipChanged(c.Id);
        Edited?.Invoke(c);
    }

    /// <summary>Menu items for a clip's edits: its rating, Rename… and Screenshots… (none for a clip outside catalogs).</summary>
    public static IEnumerable<object?> EditItems(ClipVM c, CatalogVM? owner = null)
    {
        if (!CanEdit(c)) yield break;
        yield return Menus.Sub("Rating", Glyph.Star, Enumerable.Range(0, 6).Select(i => (object?)Menus.Check(i == 0 ? "No rating" : new string('★', i), c.Rating == i, () => Rate(c, i, owner))));
        yield return Menus.Item("Rename…", Glyph.Edit, () => _ = RenameAsync(c, owner));
        yield return Menus.Item(c.ShotCount > 0 ? $"Screenshots ({c.ShotCount})…" : "Screenshots…", Glyph.Camera, () => _ = ClipShots.ShowAsync(c, owner));
    }

    // ---- the player's queue ----------------------------------------------------------------------

    /// <summary>Menu items for the playing queue: Play next and Add to the queue (none while no player plays).</summary>
    public static IEnumerable<object?> QueueItems(IReadOnlyList<ClipVM> clips)
    {
        if (!PlayerWindow.IsOpen || clips.Count == 0) yield break;
        var many = clips.Count > 1;
        yield return Menus.Item(many ? $"Play {clips.Count} next" : "Play next", Glyph.Next, () => Enqueue(clips, next: true));
        yield return Menus.Item(many ? $"Add {clips.Count} to the queue" : "Add to the queue", Glyph.Add, () => Enqueue(clips, next: false),
            gesture: many ? null : "Ctrl+click");
    }

    /// <summary>
    /// A click on a clip that plays on a click: with Ctrl, while the player plays, the clip goes into its queue instead
    /// (true). Otherwise nothing is done (false) and the click does what it always did.
    /// </summary>
    public static bool QueueClick(ClipVM c)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || !PlayerWindow.IsOpen) return false;
        Enqueue([c], next: false);
        return true;
    }

    /// <summary>Puts clips into the playing queue (at its end, or right after the clip playing) and says so, with an undo.</summary>
    public static void Enqueue(IReadOnlyList<ClipVM> clips, bool next)
    {
        var shell = ShellVM.Instance;
        var r = PlayerWindow.Enqueue(clips, next);
        if (r is null)
        {
            shell?.Toast("The player isn't open: play something first", "info");
            return;
        }
        var (added, moved, total) = r.Value;
        if (added.Count == 0 && moved == 0)
        {
            if (clips.Count == 1 && !next)
                shell?.Toast($"“{clips[0].Title}” is in the queue already", "info", "Play next", () => { Enqueue(clips, next: true); return Task.CompletedTask; });
            else shell?.Toast(clips.Count == 1 ? $"“{clips[0].Title}” is in the queue already" : "These clips are in the queue already", "info");
            return;
        }
        var what = added.Count + moved == 1 ? $"“{(added.Count == 1 ? added[0] : clips[0]).Title}”" : $"{added.Count + moved} clips";
        var text = next ? $"{what} will play next" : $"Added {what} to the queue ({total} in it)";
        if (added.Count > 0) shell?.Toast(text, "ok", "Undo", () => { PlayerWindow.Dequeue(added); return Task.CompletedTask; });
        else shell?.Toast(text, "ok");
    }
}
