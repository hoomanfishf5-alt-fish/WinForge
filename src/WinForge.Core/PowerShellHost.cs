using System.Reflection;
using System.Text;

namespace WinForge.Core;

public interface IScriptHost
{
    Task<RunResult> RunAsync(string script, Action<string>? log = null, CancellationToken ct = default);
}

/// <summary>
/// Runs WinUtil script snippets in Windows PowerShell with WinUtil's own helper functions loaded.
/// The script is piped through stdin, so no temporary .ps1 exists for another process to tamper with.
/// </summary>
public sealed class PowerShellHost(IProcessRunner runner) : IScriptHost
{
    private const string Bootstrap =
        "[Console]::InputEncoding=[Text.UTF8Encoding]::new($false);[Console]::OutputEncoding=[Console]::InputEncoding;" +
        "$s=[Console]::In.ReadToEnd();& ([scriptblock]::Create($s));exit $LASTEXITCODE";

    private static readonly Lazy<string> Library = new(BuildLibrary);

    private static string BuildLibrary()
    {
        var asm = Assembly.GetExecutingAssembly();
        var sb = new StringBuilder();
        foreach (var n in asm.GetManifestResourceNames().Where(n => n.StartsWith("ps.") && n != "ps._host.ps1").Order())
            sb.AppendLine(Catalog.Resource(n));
        sb.AppendLine("$sync = [hashtable]::Synchronized(@{ configs = @{} })");
        foreach (var c in new[] { "tweaks", "feature", "dns" })
            sb.AppendLine($"$sync.configs.{c} = @'\n{Catalog.Resource($"config.{c}.json")}\n'@ | ConvertFrom-Json");
        // Loaded last so these replace the WinUtil functions that expect its WPF window.
        sb.AppendLine(Catalog.Resource("ps._host.ps1"));
        return sb.ToString();
    }

    public static string Compose(string script) =>
        $"{Library.Value}\ntry {{\n{script}\n}} catch {{ Write-Host \"ERROR: $($_.Exception.Message)\"; exit 1 }}\nif ($global:WinForgeErrors -gt 0) {{ exit 1 }}\nexit 0\n";

    public Task<RunResult> RunAsync(string script, Action<string>? log = null, CancellationToken ct = default) =>
        runner.RunAsync(Tools.PowerShell,
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
             Convert.ToBase64String(Encoding.Unicode.GetBytes(Bootstrap))],
            Compose(script), log, ct);
}
