using System.Reflection;
using System.Text.Json;

namespace WinForge.Core;

public sealed class Catalog
{
    public IReadOnlyList<AppEntry> Apps { get; private init; } = [];
    public IReadOnlyList<Tweak> Tweaks { get; private init; } = [];
    public IReadOnlyList<Feature> Features { get; private init; } = [];
    public IReadOnlyList<AppxEntry> Appx { get; private init; } = [];
    public IReadOnlyList<DnsProvider> Dns { get; private init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Presets { get; private init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    public Tweak? FindTweak(string id) => Tweaks.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static string Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private static IEnumerable<(string Id, JsonElement E)> Entries(string file)
    {
        using var doc = JsonDocument.Parse(Resource($"config.{file}.json"));
        return doc.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.Clone())).ToList();
    }

    private static string? Str(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<JsonElement> Arr(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static List<string> Strings(JsonElement e, string n) =>
        Arr(e, n).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();

    public static Catalog Load() => new()
    {
        Apps = Entries("applications").Select(x => new AppEntry(x.Id, Str(x.E, "content") ?? x.Id,
                Str(x.E, "category") ?? "Other", Str(x.E, "description") ?? "",
                Str(x.E, "winget") is { Length: > 0 } w && w != "na" ? w : null,
                Str(x.E, "link") ?? "",
                x.E.TryGetProperty("foss", out var f) && f.ValueKind == JsonValueKind.True))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),

        Tweaks = Entries("tweaks").Select(x => new Tweak(x.Id, Str(x.E, "Content") ?? x.Id, Str(x.E, "Description") ?? "",
                Str(x.E, "category") ?? "Other", Str(x.E, "Type") ?? "",
                Arr(x.E, "registry").Select(r => new RegistrySpec(Str(r, "Path")!, Str(r, "Name")!, Str(r, "Type") ?? "String",
                    Str(r, "Value"), Str(r, "OriginalValue"), Str(r, "DefaultState"),
                    r.TryGetProperty("Values", out var vs)
                        ? vs.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "")
                        : null,
                    Str(r, "DefaultValue"))).ToList(),
                Arr(x.E, "service").Select(s => new ServiceSpec(Str(s, "Name")!, Str(s, "StartupType")!, Str(s, "OriginalType"))).ToList(),
                Strings(x.E, "InvokeScript"), Strings(x.E, "UndoScript"), Strings(x.E, "appx"),
                (Str(x.E, "ComboItems") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)))
            .ToList(),

        Features = Entries("feature").Select(x => new Feature(x.Id, Str(x.E, "Content") ?? x.Id, Str(x.E, "Description") ?? "",
                Str(x.E, "category") ?? "Other", Str(x.E, "function"), Strings(x.E, "feature"), Strings(x.E, "InvokeScript")))
            .Where(f => f.Function is not null || f.WindowsFeatures.Count > 0 || f.Scripts.Count > 0)
            .Where(f => f.Function != "Invoke-WPFFeatureInstall")
            .ToList(),

        Appx = Entries("appx").Select(x => new AppxEntry(Str(x.E, "Content") ?? x.Id, Str(x.E, "PackageId") ?? "",
                Str(x.E, "Category") ?? "Other", Str(x.E, "Description") ?? "",
                Entries("preset").First(p => p.Id == "AppxDefault").E.EnumerateArray().Any(v => v.GetString() == x.Id)))
            .Where(a => a.PackageId.Length > 0).ToList(),

        Dns = Entries("dns").Select(x => new DnsProvider(x.Id, Str(x.E, "Primary"), Str(x.E, "Secondary"))).ToList(),

        Presets = Entries("preset").Where(x => x.Id != "AppxDefault").ToDictionary(x => x.Id,
            x => (IReadOnlyList<string>)x.E.EnumerateArray().Select(v => v.GetString()!).ToList()),
    };
}
