using System.Text.Json;

namespace WinForge.Core;

public sealed class Winget(IProcessRunner runner)
{
    private static readonly string[] Agreements = ["--accept-source-agreements", "--disable-interactivity"];

    public static List<string> Arguments(string verb, string wingetId)
    {
        var store = wingetId.StartsWith("msstore:", StringComparison.OrdinalIgnoreCase);
        var id = store ? wingetId["msstore:".Length..] : wingetId;
        List<string> a = [verb, "--id", id, "--exact", "--source", store ? "msstore" : "winget", "--silent", .. Agreements];
        if (verb is "install" or "upgrade") a.Add("--accept-package-agreements");
        return a;
    }

    public Task<RunResult> RunAsync(string verb, string wingetId, Action<string>? log, CancellationToken ct) =>
        runner.RunAsync(Tools.Winget, Arguments(verb, wingetId), onLine: log, ct: ct);

    public Task<RunResult> UpgradeAllAsync(Action<string>? log, CancellationToken ct) =>
        runner.RunAsync(Tools.Winget, ["upgrade", "--all", "--silent", "--accept-package-agreements", .. Agreements], onLine: log, ct: ct);

    /// <summary>Uses "winget export" (JSON) because the "list" table is localised and truncated.</summary>
    public async Task<HashSet<string>> InstalledAsync(CancellationToken ct = default)
    {
        var file = Path.Combine(Path.GetTempPath(), $"winforge-{Guid.NewGuid():N}.json");
        try
        {
            var result = await runner.RunAsync(Tools.Winget, ["export", "-o", file, .. Agreements], ct: ct);
            if (!File.Exists(file)) throw new InvalidOperationException("winget export failed: " + result.Output.Trim());
            return ParseExport(await File.ReadAllTextAsync(file, ct));
        }
        finally { File.Delete(file); }
    }

    public static HashSet<string> ParseExport(string json)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Sources", out var sources)) return ids;
        foreach (var source in sources.EnumerateArray())
            foreach (var p in source.GetProperty("Packages").EnumerateArray())
                if (p.GetProperty("PackageIdentifier").GetString() is { } id) ids.Add(id);
        return ids;
    }
}
