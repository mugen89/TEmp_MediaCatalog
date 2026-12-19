using System.Windows.Input;
using BasicMedia.Core.Models;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>
/// App: a WPF key with modifiers ("Ctrl+Shift+C"), handled by the shell, a page or a player window. Player: one key with
/// no modifier, handled inside the player page (player.html), stored as the browser's <c>e.key</c> lowercased.
/// </summary>
public enum KeyKind { App, Player }

public sealed record KeyAction(string Id, string Group, string Label, string Default, KeyKind Kind = KeyKind.App);

/// <summary>An action's key as menus show it (null when the user turned it off).</summary>
public static class KeyText
{
    public static string? Of(string id) => KeyMap.Get(id).Length == 0 ? null : KeyMap.Display(KeyMap.Find(id)!);
}

/// <summary>A shortcut that cannot be changed, listed in the F1 sheet.</summary>
public sealed record FixedKey(string Group, string Keys, string Label);

/// <summary>
/// Every customizable keyboard shortcut, with its default. The user's own keys are kept in the setting
/// <c>keys.map</c> (action id → key; an empty key turns the shortcut off). Settings › Keyboard edits them; F1 lists them.
/// </summary>
public static class KeyMap
{
    public const string SettingKey = "keys.map";
    public const string Global = "Anywhere", Catalog = "Catalog page", PlayerWin = "Player window", PlayerPage = "Player (playing a video)",
        Shelves = "Folders, Web links and the Dump", Reader = "Reader";

    public static readonly KeyAction[] Actions =
    [
        new("help", Global, "Keyboard shortcuts (this list)", "F1"),
        new("back", Global, "Back", "Alt+Left"),
        new("nav.home", Global, "Go to Catalogs", "Ctrl+D1"),
        new("nav.playlists", Global, "Go to Playlists", "Ctrl+D2"),
        new("nav.gallery", Global, "Go to Gallery", "Ctrl+D3"),
        new("nav.screenshots", Global, "Go to Screenshots", "Ctrl+D4"),
        new("nav.rankings", Global, "Go to Rankings", "Ctrl+D5"),
        new("nav.tournaments", Global, "Go to Tournaments", "Ctrl+D6"),
        new("nav.web", Global, "Go to Web links", "Ctrl+D7"),
        new("nav.dump", Global, "Go to the Dump", "Ctrl+D8"),
        new("nav.folders", Global, "Go to Folders", "Ctrl+D9"),
        new("nav.read", Global, "Go to Read", ""),
        new("nav.settings", Global, "Go to Settings", "Ctrl+OemComma"),

        new("cat.play", Catalog, "Play (or continue)", "Ctrl+P"),
        new("cat.shuffle", Catalog, "Shuffle", "Ctrl+Shift+P"),
        new("cat.together", Catalog, "Play together", "Ctrl+T"),
        new("cat.copyName", Catalog, "Copy the catalog's name", "Ctrl+Shift+C"),
        new("cat.rename", Catalog, "Rename the catalog", "F2"),
        new("cat.details", Catalog, "Edit the About (description and pieces)", "Ctrl+E"),
        new("cat.backdrop", Catalog, "Backdrop settings", "Ctrl+B"),
        new("cat.addFiles", Catalog, "Add files", "Ctrl+O"),

        new("shelf.dump", Shelves, "Move the selection to the Dump", "Ctrl+D"),
        new("shelf.other", Shelves, "Move to the other shelf: Web 1 (Inbox) ↔ Web 2, Video ↔ Video 2", "Ctrl+M"),
        new("shelf.restore", Shelves, "Restore from the Dump (back to the Inbox)", "Ctrl+Shift+D"),

        new("rd.next", Reader, "Next chapter", "Right"),
        new("rd.prev", Reader, "Previous chapter", "Left"),
        new("rd.fullscreen", Reader, "Fullscreen", "F11"),
        new("rd.wider", Reader, "Wider pages", "Ctrl+OemPlus"),
        new("rd.narrower", Reader, "Narrower pages", "Ctrl+OemMinus"),
        new("rd.fit", Reader, "Fit the pages to the window (and back)", "Ctrl+D0"),
        new("rd.chapters", Reader, "Show or hide the chapters", "Ctrl+L"),
        new("rd.auto", Reader, "Scroll by itself (on / off)", "A"),
        new("rd.dim", Reader, "Dimmer pages (a step each press, then back to full)", "B"),
        new("rd.down", Reader, "Down a screen (at the end of a chapter, the next one)", "Space"),
        new("rd.up", Reader, "Up a screen", "Shift+Space"),

        new("pw.fullscreen", PlayerWin, "Fullscreen", "F11"),
        new("pw.next", PlayerWin, "Next clip", "Ctrl+Right"),
        new("pw.prev", PlayerWin, "Previous clip", "Ctrl+Left"),
        new("pw.shot", PlayerWin, "Screenshot", "Ctrl+S"),
        new("pw.watched", PlayerWin, "Mark watched / unwatched", "Ctrl+D"),
        new("pw.queue", PlayerWin, "Show or hide the queue", "Ctrl+L"),
        new("pw.shots", PlayerWin, "Show or hide the clip's screenshots", "Ctrl+J"),
        new("pw.rename", PlayerWin, "Rename the clip", "F2"),

        new("toggle", PlayerPage, "Play / pause", " ", KeyKind.Player),
        new("toggle2", PlayerPage, "Play / pause (second key)", "k", KeyKind.Player),
        new("back10", PlayerPage, "Back 10 seconds", "j", KeyKind.Player),
        new("fwd10", PlayerPage, "Forward 10 seconds", "l", KeyKind.Player),
        new("back5", PlayerPage, "Back 5 seconds", "arrowleft", KeyKind.Player),
        new("fwd5", PlayerPage, "Forward 5 seconds", "arrowright", KeyKind.Player),
        new("volUp", PlayerPage, "Volume up", "arrowup", KeyKind.Player),
        new("volDown", PlayerPage, "Volume down", "arrowdown", KeyKind.Player),
        new("mute", PlayerPage, "Mute", "m", KeyKind.Player),
        new("frameBack", PlayerPage, "One frame back", ",", KeyKind.Player),
        new("frameFwd", PlayerPage, "One frame forward", ".", KeyKind.Player),
        new("slower", PlayerPage, "Slower", "[", KeyKind.Player),
        new("faster", PlayerPage, "Faster", "]", KeyKind.Player),
        new("next", PlayerPage, "Next clip", "n", KeyKind.Player),
        new("prev", PlayerPage, "Previous clip", "p", KeyKind.Player),
        new("shot", PlayerPage, "Screenshot", "s", KeyKind.Player),
        new("watched", PlayerPage, "Mark watched", "w", KeyKind.Player),
        new("fullscreen", PlayerPage, "Fullscreen", "f", KeyKind.Player),
    ];

    public static readonly FixedKey[] Fixed =
    [
        new(Global, "Mouse back button", "Back"),
        new("Lists and grids", "Ctrl+A", "Select all"),
        new("Lists and grids", "Esc", "Clear the selection"),
        new("Lists and grids", "Delete", "Delete the selection"),
        new("Lists and grids", "Enter", "Play / open the selection"),
        new("Lists and grids", "Arrows", "Move the selection (Dump, Gallery)"),
        new("Lists and grids", "Ctrl+K", "File into… strip (Dump, Gallery, Web links)"),
        new("Lists and grids", "Ctrl+V", "Paste links (Dump)"),
        new("Lists and grids", "Ctrl+wheel, Ctrl+ +/−/0", "Zoom pictures"),
        new(PlayerPage, "0 – 9", "Jump to 0 % … 90 %"),
        new(PlayerPage, "Esc", "Leave fullscreen"),
        new("Play together", "1 – 9", "Hear that tile"),
        new("Play together", "0 / M", "Mute all"),
        new("Play together", "Space", "Play / pause all"),
        new("Rankings and tournaments", "1 / ← and 2 / →", "Pick left or right"),
        new("Rankings and tournaments", "Space", "Skip / play"),
        new("Picture viewer", "← / →, wheel", "Previous / next picture"),
        new("Picture viewer", "Space", "Slideshow"),
        new("Picture editor", "Drag", "Select an area to crop"),
        new(Reader, "Page Down, ↓", "Scroll down; at the end of a chapter, the next one"),
        new(Reader, "Home / End", "The top / the end of the chapter"),
        new(Reader, "Ctrl + wheel", "Page width"),
        new(Reader, "↑ / ↓ while it scrolls by itself", "Slower / faster"),
        new(Reader, "Double-click", "Fullscreen"),
        new(Reader, "Esc", "Leave fullscreen, close the chapters, or close the reader"),
    ];

    private static Dictionary<string, string>? _user;

    private static Dictionary<string, string> User =>
        _user ??= App.Lib.Settings.GetJson<Dictionary<string, string>>(SettingKey) ?? new Dictionary<string, string>();

    public static KeyAction? Find(string id) => Actions.FirstOrDefault(a => a.Id == id);

    /// <summary>The key bound to an action now ("" when turned off).</summary>
    public static string Get(string id) => User.TryGetValue(id, out var k) ? k : Find(id)?.Default ?? "";

    public static bool IsCustom(string id) => User.ContainsKey(id) && User[id] != Find(id)?.Default;

    public static void Set(string id, string? key)
    {
        var a = Find(id);
        if (a is null) return;
        if (key is null || key == a.Default) User.Remove(id);
        else User[id] = key;
        Save();
    }

    public static void ResetAll()
    {
        User.Clear();
        Save();
    }

    private static void Save()
    {
        App.Lib.Settings.Set(SettingKey, User.Count == 0 ? null : Json.Write(User));
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Raised after a change (open player windows send the new keys to their page).</summary>
    public static event EventHandler? Changed;

    /// <summary>The player page's map, action → key, for the <c>keys</c> field of its <c>load</c> message.</summary>
    public static Dictionary<string, string> PlayerPageMap() =>
        Actions.Where(a => a.Kind == KeyKind.Player).ToDictionary(a => a.Id, a => Get(a.Id));

    /// <summary>Which other action of an overlapping scope already uses <paramref name="key"/>.</summary>
    public static KeyAction? Conflict(KeyAction a, string key)
    {
        if (key.Length == 0) return null;
        return Actions.FirstOrDefault(o => o.Id != a.Id && o.Kind == a.Kind && Get(o.Id) == key
                                           && (a.Kind == KeyKind.Player || o.Group == a.Group || o.Group == Global || a.Group == Global));
    }

    // ---- app keys ---------------------------------------------------------------------------------

    /// <summary>True when the key event is the action's shortcut.</summary>
    public static bool Is(string id, KeyEventArgs e) => Gesture(e) is { } g && g == Get(id);

    /// <summary>The first action of <paramref name="group"/> (or Anywhere, when null) whose key this is.</summary>
    public static string? Match(string group, KeyEventArgs e)
    {
        if (Gesture(e) is not { } g) return null;
        return Actions.FirstOrDefault(a => a.Kind == KeyKind.App && a.Group == group && Get(a.Id) == g)?.Id;
    }

    /// <summary>"Ctrl+Shift+C" for a key press, or null for a lone modifier.</summary>
    public static string? Gesture(KeyEventArgs e) => Gesture(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);

    public static string? Gesture(Key key, ModifierKeys mods)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            or Key.None or Key.System or Key.ImeProcessed or Key.DeadCharProcessed) return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    // ---- player page keys -------------------------------------------------------------------------

    /// <summary>The browser key name for a WPF key (no modifiers), or null if the player page can't use it.</summary>
    public static string? PageKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString().ToLowerInvariant(),
        Key.Space => " ",
        Key.Left => "arrowleft", Key.Right => "arrowright", Key.Up => "arrowup", Key.Down => "arrowdown",
        Key.OemComma => ",", Key.OemPeriod => ".", Key.OemOpenBrackets => "[", Key.Oem6 => "]",
        Key.OemMinus => "-", Key.OemPlus => "=", Key.Oem1 => ";", Key.Oem7 => "'", Key.OemQuestion => "/", Key.Oem5 => "\\",
        Key.Home => "home", Key.End => "end", Key.PageUp => "pageup", Key.PageDown => "pagedown",
        _ => null,
    };

    // ---- reader page keys ---------------------------------------------------------------------------

    /// <summary>The browser's <c>KeyboardEvent.code</c> for a WPF key, or null.</summary>
    public static string? CodeOf(Key key) => key switch
    {
        >= Key.A and <= Key.Z => "Key" + key,
        >= Key.D0 and <= Key.D9 => "Digit" + (key - Key.D0),
        >= Key.NumPad0 and <= Key.NumPad9 => "Numpad" + (key - Key.NumPad0),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Left => "ArrowLeft", Key.Right => "ArrowRight", Key.Up => "ArrowUp", Key.Down => "ArrowDown",
        Key.Space => "Space", Key.Home => "Home", Key.End => "End", Key.PageUp => "PageUp", Key.PageDown => "PageDown",
        Key.Enter => "Enter", Key.Tab => "Tab", Key.Back => "Backspace", Key.Delete => "Delete", Key.Insert => "Insert", Key.Escape => "Escape",
        Key.OemPlus => "Equal", Key.OemMinus => "Minus", Key.OemComma => "Comma", Key.OemPeriod => "Period",
        Key.OemOpenBrackets => "BracketLeft", Key.Oem6 => "BracketRight", Key.Oem1 => "Semicolon", Key.Oem7 => "Quote",
        Key.OemQuestion => "Slash", Key.Oem5 => "Backslash", Key.Oem3 => "Backquote",
        Key.Add => "NumpadAdd", Key.Subtract => "NumpadSubtract", Key.Multiply => "NumpadMultiply", Key.Divide => "NumpadDivide", Key.Decimal => "NumpadDecimal",
        _ => null,
    };

    /// <summary>A key setting ("Ctrl+OemPlus") as a web page sees it: the modifiers and the key's code, or null.</summary>
    public static (bool Ctrl, bool Shift, bool Alt, string Code)? PageCode(string gesture)
    {
        if (gesture.Length == 0) return null;
        var parts = gesture.Split('+');
        if (!Enum.TryParse<Key>(parts[^1], out var key) || int.TryParse(parts[^1], out _) || CodeOf(key) is not { } code) return null;
        return (parts.Contains("Ctrl"), parts.Contains("Shift"), parts.Contains("Alt"), code);
    }

    // ---- display ----------------------------------------------------------------------------------

    public static string Display(KeyAction a) => Display(Get(a.Id), a.Kind);

    public static string Display(string key, KeyKind kind)
    {
        if (key.Length == 0) return "—";
        if (kind == KeyKind.Player)
            return key switch
            {
                " " => "Space", "arrowleft" => "←", "arrowright" => "→", "arrowup" => "↑", "arrowdown" => "↓",
                "pageup" => "Page Up", "pagedown" => "Page Down", "home" => "Home", "end" => "End",
                _ => key.ToUpperInvariant(),
            };
        return string.Join(" + ", key.Split('+').Select(p => p switch
        {
            "OemComma" => ",", "OemPeriod" => ".", "OemMinus" => "−", "OemPlus" => "+", "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓",
            "Return" => "Enter", "Escape" => "Esc", "Next" => "Page Down", "Prior" => "Page Up", "Back" => "Backspace",
            _ when p.Length == 2 && p[0] == 'D' && char.IsDigit(p[1]) => p[1..],
            _ when p.StartsWith("NumPad") => "Num " + p[6..],
            _ => p,
        }));
    }
}
