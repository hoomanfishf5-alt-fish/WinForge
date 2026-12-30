using System.Diagnostics;
using System.Text;
using WinForge.Core;

// Dependency-free test runner: "dotnet run --project tests/WinForge.Tests".
var failures = 0;
void Check(bool ok, string name) { if (!ok) failures++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); }

var catalog = Catalog.Load();
Check(catalog.Apps.Count > 200 && catalog.Tweaks.Count > 60 && catalog.Dns.Count == 8, "catalog loads");
Check(catalog.Presets.Values.SelectMany(x => x).All(id => catalog.FindTweak(id) is not null), "preset ids resolve");

var dir = Directory.CreateTempSubdirectory().FullName;
var journalFile = Path.Combine(dir, "journal.json");
var reg = new FakeRegistry();
var proc = new FakeRunner();
var scripts = new FakeScripts();
var engine = new TweakEngine(reg, proc, scripts, new Journal(journalFile));

var tweak = new Tweak("t", "T", "", "Essential Tweaks", "",
    [new(@"HKLM:\A", "x", "DWord", "0", "1", null, null, null), new(@"HKCU:\B", "y", "DWord", "0", "<RemoveEntry>", null, null, null)],
    [new("svc", "Disabled", "Automatic"), new("custom", "Disabled", "Automatic")], [], [], [], []);
reg.Write(@"HKLM:\A", "x", new("DWord", "7"));
void Service(string n, string start) => reg.Write($@"HKLM:\SYSTEM\CurrentControlSet\Services\{n}", "Start", new("DWord", start));
Service("svc", "2"); Service("custom", "3");

Check(engine.State(tweak) == TweakState.NotApplied, "state before apply");
Check(engine.Preview(tweak).Count == 4 && reg.Writes == 3, "preview lists changes and writes nothing");
await engine.ApplyAsync(tweak);
Check(reg.Read(@"HKLM:\A", "x")!.Data == "0" && reg.Read(@"HKCU:\B", "y")!.Data == "0", "apply writes values");
Check(proc.Calls.Single() == "config svc start= disabled", "customised service left alone");
await engine.ApplyAsync(tweak); // second apply must not replace the true original
engine = new TweakEngine(reg, proc, scripts, new Journal(journalFile)); // survives restart
proc.Calls.Clear();
Check((await engine.UndoAsync(tweak)).Success, "undo succeeds");
Check(reg.Read(@"HKLM:\A", "x")!.Data == "7", "undo restores the real prior value, not the default");
Check(reg.Read(@"HKCU:\B", "y") is null, "undo removes values that did not exist");
Check(proc.Calls.Contains("config svc start= auto"), "undo restores service");
Check(engine.Journal.Active("t").Count == 0, "journal marked reverted");

var tampered = new Journal(journalFile);
tampered.Add(new JournalEntry { TweakId = "t", Registry = [new(@"HKLM:\Evil", "run", new("String", "bad.exe"))], Services = [new("WinDefend", "Disabled")] });
proc.Calls.Clear();
await new TweakEngine(reg, proc, scripts, tampered).UndoAsync(tweak);
Check(reg.Read(@"HKLM:\Evil", "run") is null && proc.Calls.Count == 0, "tampered journal cannot write elsewhere");

reg.DenyWrites = true;
Check(!(await engine.ApplyAsync(tweak)).Success, "write failures are reported");
reg.DenyWrites = false;

var mpo = catalog.FindTweak("WPFMultiplaneOverlay")!;
await engine.ApplyChoiceAsync(mpo, "Fully Disabled");
Check(engine.CurrentChoice(mpo) == "Fully Disabled", "combo choice round trip");
await engine.ApplyChoiceAsync(mpo, "Enabled");
Check(engine.CurrentChoice(mpo) == "Enabled", "combo back to default");

Check(Winget.Arguments("install", "msstore:ABC") is var a && a.Contains("ABC") && a.Contains("msstore"), "store ids");
Check(Winget.ParseExport("""{"Sources":[{"Packages":[{"PackageIdentifier":"7zip.7zip"}]}]}""").Contains("7ZIP.7zip"), "winget export parsing");
Check(Profile.Parse(new Profile(["a"], ["b"]).ToJson()).Tweaks.Single() == "b", "profile round trip");
Check(DnsBenchmark.BuildQuery("a.io", 1).Length == 22, "dns query layout");

// Loads the real script library in PowerShell, when one is available.
if (Environment.GetEnvironmentVariable("WINFORGE_PWSH") is { Length: > 0 } pwsh)
{
    var names = catalog.Tweaks.SelectMany(t => t.Apply.Concat(t.Undo)).Concat(catalog.Features.SelectMany(f => f.Scripts)).ToList();
    var check = new StringBuilder();
    foreach (var s in names)
        check.AppendLine($"$null = [scriptblock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(s))}')))");
    foreach (var f in catalog.Features.Where(f => f.Function is not null)) check.AppendLine($"$null = Get-Command {f.Function} -ErrorAction Stop");
    foreach (var f in new[] { "Set-WinUtilDNS", "Invoke-WPFUpdatesdefault", "Invoke-WPFUpdatessecurity", "Invoke-WPFUpdatesdisable", "Remove-WinUtilAPPX", "Invoke-WinUtilFeatureInstall", "Invoke-WPFUltimatePerformance" })
        check.AppendLine($"$null = Get-Command {f} -ErrorAction Stop");

    async Task<(int, string)> Run(string script)
    {
        var psi = new ProcessStartInfo(pwsh) { RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var x in new[] { "-NoProfile", "-NonInteractive", "-Command", "$s=[Console]::In.ReadToEnd();& ([scriptblock]::Create($s));exit $LASTEXITCODE" }) psi.ArgumentList.Add(x);
        psi.Environment["LOCALAPPDATA"] = dir;
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        await p.StandardInput.WriteAsync(PowerShellHost.Compose(script));
        p.StandardInput.Close();
        await p.WaitForExitAsync();
        return (p.ExitCode, await output);
    }

    var good = await Run(check.ToString());
    Check(good.Item1 == 0, "script library loads; snippets parse; functions exist " + (good.Item1 == 0 ? "" : good.Item2));
    Check((await Run("throw 'boom'")).Item1 == 1, "script exception gives exit 1");
    Check((await Run("Write-WinUtilLog -Level ERROR -Message x")).Item1 == 1, "logged error gives exit 1");
}

Console.WriteLine(failures == 0 ? "All passed" : $"{failures} failed");
return failures == 0 ? 0 : 1;

class FakeRegistry : IRegistry
{
    private readonly Dictionary<string, RegValue> _v = new(StringComparer.OrdinalIgnoreCase);
    public int Writes; public bool DenyWrites;
    public RegValue? Read(string p, string n) => _v.GetValueOrDefault($@"{p}\{n}");
    public void Write(string p, string n, RegValue v) { if (DenyWrites) throw new UnauthorizedAccessException("denied"); Writes++; _v[$@"{p}\{n}"] = v; }
    public void Delete(string p, string n) { if (DenyWrites) throw new UnauthorizedAccessException("denied"); _v.Remove($@"{p}\{n}"); }
}
class FakeRunner : IProcessRunner
{
    public List<string> Calls = [];
    public Task<RunResult> RunAsync(string file, IReadOnlyList<string> args, string? stdin = null, Action<string>? onLine = null, CancellationToken ct = default)
    { Calls.Add(string.Join(' ', args)); return Task.FromResult(new RunResult(0, "")); }
}
class FakeScripts : IScriptHost
{
    public Task<RunResult> RunAsync(string script, Action<string>? log = null, CancellationToken ct = default) => Task.FromResult(new RunResult(0, ""));
}
