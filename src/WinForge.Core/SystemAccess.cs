using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace WinForge.Core;

/// <summary>A registry value as text. Binary data is hex; multi-strings are newline separated.</summary>
public record RegValue(string Type, string Data);

public interface IRegistry
{
    RegValue? Read(string path, string name);
    void Write(string path, string name, RegValue value);
    void Delete(string path, string name);
}

public record RunResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
}

public interface IProcessRunner
{
    Task<RunResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null,
        Action<string>? onLine = null, CancellationToken ct = default);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<RunResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null,
        Action<string>? onLine = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (stdin is not null) psi.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var a in args) psi.ArgumentList.Add(a);

        var output = new StringBuilder();
        void Line(string? l)
        {
            if (l is null) return;
            lock (output) output.AppendLine(l);
            onLine?.Invoke(l);
        }

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception ex) { return new RunResult(-1, $"Could not start {file}: {ex.Message}"); }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            if (stdin is not null) await p.StandardInput.WriteAsync(stdin.AsMemory(), ct);
            p.StandardInput.Close();
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return new RunResult(p.ExitCode, output.ToString());
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class WindowsRegistry : IRegistry
{
    private static (RegistryKey Root, string Sub) Split(string path)
    {
        var i = path.IndexOf('\\');
        var sub = path[(i + 1)..];
        return path[..i].TrimEnd(':').ToUpperInvariant() switch
        {
            "HKLM" => (Microsoft.Win32.Registry.LocalMachine, sub),
            "HKCU" => (Microsoft.Win32.Registry.CurrentUser, sub),
            "HKU" => (Microsoft.Win32.Registry.Users, sub),
            "HKCR" => (Microsoft.Win32.Registry.ClassesRoot, sub),
            var h => throw new ArgumentException($"Unsupported registry hive {h}"),
        };
    }

    public RegValue? Read(string path, string name)
    {
        var (root, sub) = Split(path);
        using var key = root.OpenSubKey(sub);
        var raw = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null) return null;
        return key!.GetValueKind(name) switch
        {
            RegistryValueKind.DWord => new("DWord", unchecked((uint)(int)raw).ToString()),
            RegistryValueKind.QWord => new("QWord", unchecked((ulong)(long)raw).ToString()),
            RegistryValueKind.ExpandString => new("ExpandString", (string)raw),
            RegistryValueKind.MultiString => new("MultiString", string.Join('\n', (string[])raw)),
            RegistryValueKind.Binary or RegistryValueKind.None => new("Binary", Convert.ToHexString((byte[])raw)),
            _ => new("String", raw.ToString() ?? ""),
        };
    }

    public void Write(string path, string name, RegValue v)
    {
        var (root, sub) = Split(path);
        using var key = root.CreateSubKey(sub, writable: true);
        (object data, RegistryValueKind kind) = v.Type switch
        {
            "DWord" => ((object)unchecked((int)uint.Parse(v.Data)), RegistryValueKind.DWord),
            "QWord" => (unchecked((long)ulong.Parse(v.Data)), RegistryValueKind.QWord),
            "ExpandString" => (v.Data, RegistryValueKind.ExpandString),
            "MultiString" => (v.Data.Split('\n'), RegistryValueKind.MultiString),
            "Binary" => (Convert.FromHexString(v.Data), RegistryValueKind.Binary),
            _ => (v.Data, RegistryValueKind.String),
        };
        key.SetValue(name, data, kind);
    }

    public void Delete(string path, string name)
    {
        var (root, sub) = Split(path);
        using var key = root.OpenSubKey(sub, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

public static class Tools
{
    // Full paths, so an elevated process never picks up a look-alike from PATH.
    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    public static string PowerShell => System32(@"WindowsPowerShell\v1.0\powershell.exe");
    public static string Sc => System32("sc.exe");
    public static string Winget
    {
        get
        {
            var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");
            return File.Exists(p) ? p : "winget.exe";
        }
    }
}
