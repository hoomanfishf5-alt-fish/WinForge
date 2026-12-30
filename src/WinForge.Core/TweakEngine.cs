namespace WinForge.Core;

public enum TweakState { Unknown, NotApplied, Partial, Applied }

public record Change(string Target, string Current, string New);

public record TweakResult(bool Success, IReadOnlyList<string> Messages);

public sealed class TweakEngine(IRegistry registry, IProcessRunner runner, IScriptHost scripts, Journal journal)
{
    private const string Remove = "<RemoveEntry>";

    public Journal Journal => journal;

    private static string ServiceKey(string name) => $@"HKLM:\SYSTEM\CurrentControlSet\Services\{name}";

    public string? ServiceStartup(string name)
    {
        var start = registry.Read(ServiceKey(name), "Start")?.Data;
        return start switch
        {
            "2" => registry.Read(ServiceKey(name), "DelayedAutostart")?.Data == "1" ? "AutomaticDelayedStart" : "Automatic",
            "3" => "Manual",
            "4" => "Disabled",
            _ => null, // missing, or a boot/system driver that is left alone
        };
    }

    private static RegValue? Target(RegistrySpec r, string? value) =>
        value is null or Remove ? null : new RegValue(r.Type, value);

    private static string Show(RegValue? v) => v is null ? "(not set)" : $"{v.Data} [{v.Type}]";

    private static bool Same(RegValue? a, RegValue? b) => a?.Data == b?.Data;

    // Like WinUtil: a service the user has already customised is not overwritten.
    private bool ShouldChange(ServiceSpec s, string current) =>
        current != s.StartupType && (s.OriginalType is null || current == s.OriginalType);

    public TweakState State(Tweak t)
    {
        try
        {
            var checks = new List<bool>();
            foreach (var r in t.Registry.Where(r => r.Choices is null))
            {
                var current = registry.Read(r.Path, r.Name);
                if (current is null && t.IsToggle && r.DefaultState is not null)
                    checks.Add(r.DefaultState == "true");
                else checks.Add(Same(current, Target(r, r.Value)));
            }
            foreach (var s in t.Services)
                if (ServiceStartup(s.Name) is { } now) checks.Add(now == s.StartupType);

            if (checks.Count == 0) return TweakState.Unknown; // script-only: nothing to inspect
            if (checks.All(c => c)) return TweakState.Applied;
            return !t.IsToggle && checks.Any(c => c) ? TweakState.Partial : TweakState.NotApplied;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return TweakState.Unknown;
        }
    }

    public string CurrentChoice(Tweak t)
    {
        foreach (var option in t.ComboItems)
            if (t.Registry.Where(r => r.Choices is not null).All(r =>
                {
                    var current = registry.Read(r.Path, r.Name);
                    var want = Target(r, r.Choices!.GetValueOrDefault(option));
                    // An absent value and the Windows default mean the same thing.
                    return Same(current, want) || (want is null && current?.Data == r.DefaultChoiceValue);
                }))
                return option;
        return "";
    }

    /// <summary>What applying would do, without doing it.</summary>
    public IReadOnlyList<Change> Preview(Tweak t)
    {
        var changes = new List<Change>();
        foreach (var r in t.Registry.Where(r => r.Choices is null))
        {
            var now = registry.Read(r.Path, r.Name);
            var next = Target(r, r.Value);
            if (!Same(now, next)) changes.Add(new($@"{r.Path}\{r.Name}", Show(now), Show(next)));
        }
        foreach (var s in t.Services)
        {
            if (ServiceStartup(s.Name) is not { } now || now == s.StartupType) continue;
            changes.Add(new($"Service {s.Name}", now, ShouldChange(s, now) ? s.StartupType : "(kept: you customised it)"));
        }
        changes.AddRange(t.Apply.Select(a => new Change("PowerShell script", "", a.Trim())));
        changes.AddRange(t.Appx.Select(a => new Change($"Store package {a}", "installed", "removed")));
        return changes;
    }

    private JournalEntry Snapshot(Tweak t) => new()
    {
        TweakId = t.Id,
        Name = t.Name,
        Registry = t.Registry.Select(r => new RegistrySnapshot(r.Path, r.Name, registry.Read(r.Path, r.Name))).ToList(),
        Services = t.Services.Where(s => ServiceStartup(s.Name) is { } now && ShouldChange(s, now))
            .Select(s => new ServiceSnapshot(s.Name, ServiceStartup(s.Name)!)).ToList(),
    };

    public async Task<TweakResult> ApplyAsync(Tweak t, Action<string>? log = null, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var entry = Snapshot(t);
        journal.Add(entry); // before any write, so a crash part way through can still be undone

        foreach (var s in entry.Services)
            await SetService(s.Name, t.Services.First(x => x.Name == s.Name).StartupType, errors, ct);
        foreach (var r in t.Registry.Where(r => r.Choices is null))
            Set(r.Path, r.Name, Target(r, r.Value), errors);
        await RunScripts(t.Apply, errors, log, ct);
        if (t.Appx.Count > 0)
            await RunScripts(t.Appx.Select(a => $"Remove-WinUtilAPPX -Name {Quote(a)}")
                .Append($"Remove-WinUtilProvisionedAPPX -PackageList {string.Join(',', t.Appx.Select(Quote))}"), errors, log, ct);
        return new(errors.Count == 0, errors);
    }

    public async Task<TweakResult> ApplyChoiceAsync(Tweak t, string option, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!t.ComboItems.Contains(option)) return new(false, [$"Unknown option {option}"]);
        var errors = new List<string>();
        journal.Add(Snapshot(t));
        foreach (var r in t.Registry.Where(r => r.Choices is not null))
            Set(r.Path, r.Name, Target(r, r.Choices!.GetValueOrDefault(option)), errors);
        await Task.CompletedTask;
        return new(errors.Count == 0, errors);
    }

    /// <summary>
    /// Restores the values that were there before the first still-active apply. Without a record
    /// (for example the change was made by another tool) WinUtil's documented defaults are used.
    /// </summary>
    public async Task<TweakResult> UndoAsync(Tweak t, Action<string>? log = null, CancellationToken ct = default, bool? exact = null)
    {
        var errors = new List<string>();
        var active = journal.Active(t.Id);

        // Switching a toggle off means "off", unless the caller asks for the recorded values (History).
        if (active.Count > 0 && (exact ?? !t.IsToggle))
        {
            // The journal is a user-writable file and this process is elevated, so only
            // restore locations that the built-in catalog says this tweak touches.
            foreach (var s in active.SelectMany(e => e.Services).DistinctBy(s => s.Name)
                         .Where(s => t.Services.Any(x => x.Name == s.Name)))
                await SetService(s.Name, s.Before, errors, ct);
            foreach (var r in active.SelectMany(e => e.Registry).DistinctBy(r => (r.Path, r.Name))
                         .Where(r => t.Registry.Any(x => x.Path == r.Path && x.Name == r.Name)))
                Set(r.Path, r.Name, r.Before, errors);
        }
        else
        {
            foreach (var s in t.Services.Where(s => s.OriginalType is not null && ServiceStartup(s.Name) == s.StartupType))
                await SetService(s.Name, s.OriginalType!, errors, ct);
            foreach (var r in t.Registry)
            {
                if (r.Choices is not null) Set(r.Path, r.Name, Target(r, r.DefaultChoiceValue), errors);
                else if (r.OriginalValue is not null) Set(r.Path, r.Name, Target(r, r.OriginalValue), errors);
            }
        }

        await RunScripts(t.Undo, errors, log, ct);
        if (errors.Count == 0) journal.MarkReverted(t.Id);
        return new(errors.Count == 0, errors);
    }

    public async Task<TweakResult> CreateRestorePointAsync(Tweak restorePoint, Action<string>? log = null, CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var r in restorePoint.Registry) Set(r.Path, r.Name, Target(r, r.Value), errors);
        // Checkpoint-Computer errors are non-terminating by default, which would read as success.
        await RunScripts(restorePoint.Apply.Select(s => "$ErrorActionPreference = 'Stop'\n" + s), errors, log, ct);
        return new(errors.Count == 0, errors);
    }

    private static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    private void Set(string path, string name, RegValue? value, List<string> errors)
    {
        try
        {
            if (value is null) registry.Delete(path, name);
            else registry.Write(path, name, value);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException or FormatException or OverflowException or ArgumentException)
        {
            errors.Add($@"{path}\{name}: {e.Message}");
        }
    }

    private async Task SetService(string name, string startup, List<string> errors, CancellationToken ct)
    {
        var mode = startup switch
        {
            "Automatic" => "auto",
            "AutomaticDelayedStart" => "delayed-auto",
            "Manual" => "demand",
            "Disabled" => "disabled",
            _ => null,
        };
        if (mode is null) { errors.Add($"Service {name}: unsupported startup type {startup}"); return; }
        var result = await runner.RunAsync(Tools.Sc, ["config", name, "start=", mode], ct: ct);
        if (!result.Ok) errors.Add($"Service {name}: {result.Output.Trim()}");
    }

    private async Task RunScripts(IEnumerable<string> list, List<string> errors, Action<string>? log, CancellationToken ct)
    {
        foreach (var script in list)
        {
            var result = await scripts.RunAsync(script, log, ct);
            if (!result.Ok) errors.Add($"Script failed (exit {result.ExitCode}). See the activity log.");
        }
    }
}
