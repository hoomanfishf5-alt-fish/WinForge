using System.Text.Json;

namespace WinForge.Core;

public record RegistrySnapshot(string Path, string Name, RegValue? Before);
public record ServiceSnapshot(string Name, string Before);

public sealed class JournalEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset When { get; set; } = DateTimeOffset.Now;
    public string TweakId { get; set; } = "";
    public string Name { get; set; } = "";
    public List<RegistrySnapshot> Registry { get; set; } = [];
    public List<ServiceSnapshot> Services { get; set; } = [];
    public bool Reverted { get; set; }
}

/// <summary>Record of what each change replaced, saved before the change is made.</summary>
public sealed class Journal
{
    private readonly string _file;
    private readonly List<JournalEntry> _entries;

    public Journal(string file)
    {
        _file = file;
        _entries = [];
        if (!File.Exists(file)) return;
        try { _entries = JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(file)) ?? []; }
        catch (JsonException)
        {
            // Keep the unreadable file for manual recovery instead of overwriting it.
            File.Move(file, $"{file}.corrupt-{DateTime.Now:yyyyMMddHHmmss}");
        }
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinForge", "journal.json");

    public IReadOnlyList<JournalEntry> Entries => _entries;

    public IReadOnlyList<JournalEntry> Active(string tweakId) =>
        _entries.Where(e => e.TweakId == tweakId && !e.Reverted).ToList();

    public void Add(JournalEntry e) { _entries.Add(e); Save(); }

    public void MarkReverted(string tweakId)
    {
        foreach (var e in Active(tweakId)) e.Reverted = true;
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _file, overwrite: true);
    }
}
