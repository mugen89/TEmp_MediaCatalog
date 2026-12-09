using System.Text.Json;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Infrastructure;

/// <summary>View preferences of the open profile, kept as one JSON object in <c>profiles.prefs</c> (with the home page's).</summary>
public static class Prefs
{
    public static string? Get(string key)
    {
        if (ShellVM.Instance.Profile is not { } p) return null;
        var map = Json.Read<Dictionary<string, JsonElement>>(p.Prefs);
        if (map is null || !map.TryGetValue(key, out var v)) return null;
        return v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Null or JsonValueKind.Undefined => null, _ => v.GetRawText() };
    }

    public static string Get(string key, string fallback) => Get(key) is { Length: > 0 } v ? v : fallback;

    /// <summary>A value that must be one of <paramref name="allowed"/>.</summary>
    public static string Pick(string key, string fallback, params string[] allowed) => Get(key) is { } v && allowed.Contains(v) ? v : fallback;

    public static bool Flag(string key, bool fallback) => Get(key) switch { "true" => true, "false" => false, _ => fallback };

    /// <summary>A whole number from 0 to <paramref name="max"/> (a zoom step…), else <paramref name="fallback"/>.</summary>
    public static int Level(string key, int fallback, int max) => int.TryParse(Get(key), out var v) ? Math.Clamp(v, 0, max) : fallback;

    public static void Set(string key, string? value) => Set([(key, value)]);

    public static void Set(params (string Key, string? Value)[] values)
    {
        if (ShellVM.Instance.Profile is not { } p) return;
        var map = Json.Read<Dictionary<string, object?>>(p.Prefs) ?? [];
        foreach (var (k, v) in values) map[k] = v;
        p.Prefs = Json.Write(map);
        App.Lib.Profiles.SavePrefs(p.Id, p.Prefs);
    }

    public static void Set(string key, bool value) => Set(key, value ? "true" : "false");
}
