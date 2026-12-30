using System.Text.Json;

namespace WinForge.Core;

/// <summary>A portable selection of apps and tweaks.</summary>
public record Profile(List<string> Apps, List<string> Tweaks)
{
    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public static Profile Parse(string json)
    {
        var p = JsonSerializer.Deserialize<Profile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return new(p?.Apps ?? [], p?.Tweaks ?? []);
    }
}
