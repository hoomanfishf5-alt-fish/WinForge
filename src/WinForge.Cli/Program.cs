using WinForge.Core;

const string Usage = """
    winforge-cli --list
    winforge-cli (--preset <name> | --profile <file.json>) [--apply | --undo] [--no-restore-point]
    Without --apply or --undo, only previews the changes.
    """;

var catalog = Catalog.Load();
string? After(string flag) => Array.IndexOf(args, flag) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
var known = new[] { "--list", "--preset", "--profile", "--apply", "--undo", "--no-restore-point" };
var bad = args.Where((a, i) => a.StartsWith('-') ? !known.Contains(a) : i == 0 || args[i - 1] is not ("--preset" or "--profile")).ToList();
if (args.Length == 0 || bad.Count > 0 || (args.Contains("--apply") && args.Contains("--undo"))) { Console.WriteLine(Usage); return 2; }

if (args.Contains("--list"))
{
    Console.WriteLine("Presets: " + string.Join(", ", catalog.Presets.Keys));
    foreach (var t in catalog.Tweaks) Console.WriteLine($"{t.Id,-48} {t.Name}");
    return 0;
}

IEnumerable<string> ids;
if (After("--preset") is { } preset && catalog.Presets.FirstOrDefault(p => p.Key.Equals(preset, StringComparison.OrdinalIgnoreCase)).Value is { } fromPreset)
    ids = fromPreset;
else if (After("--profile") is { } file && File.Exists(file))
    ids = Profile.Parse(File.ReadAllText(file)).Tweaks;
else { Console.WriteLine(Usage); return 2; }

if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("This tool only runs on Windows."); return 1; }

var runner = new ProcessRunner();
var engine = new TweakEngine(new WindowsRegistry(), runner, new PowerShellHost(runner), new Journal(Journal.DefaultPath));
var tweaks = ids.Select(catalog.FindTweak).OfType<Tweak>().Where(t => t.IsAction && t.Id != "WPFTweaksRestorePoint").ToList();
var apply = args.Contains("--apply");
var undo = args.Contains("--undo");

if (apply && !args.Contains("--no-restore-point"))
{
    var rp = await engine.CreateRestorePointAsync(catalog.FindTweak("WPFTweaksRestorePoint")!, Console.WriteLine);
    if (!rp.Success) { Console.Error.WriteLine("Restore point failed; nothing applied. Use --no-restore-point to skip it."); return 1; }
}

var failed = 0;
foreach (var t in tweaks)
{
    Console.WriteLine($"== {t.Name}{(t.Risk == Risk.Caution ? " [CAUTION]" : "")}{(t.IsOneWay ? " [ONE-WAY]" : "")}");
    if (!apply && !undo)
    {
        foreach (var c in engine.Preview(t)) Console.WriteLine($"   {c.Target}: {c.Current} -> {c.New}");
        continue;
    }
    var result = apply ? await engine.ApplyAsync(t, Console.WriteLine) : await engine.UndoAsync(t, Console.WriteLine);
    foreach (var m in result.Messages) Console.Error.WriteLine("   " + m);
    if (!result.Success) failed++;
}
return failed == 0 ? 0 : 1;
