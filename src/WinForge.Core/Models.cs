namespace WinForge.Core;

public record AppEntry(string Id, string Name, string Category, string Description, string? WingetId, string Link, bool Foss);

public record RegistrySpec(string Path, string Name, string Type, string? Value, string? OriginalValue,
    string? DefaultState, IReadOnlyDictionary<string, string>? Choices, string? DefaultChoiceValue);

public record ServiceSpec(string Name, string StartupType, string? OriginalType);

public enum Risk { Normal, Caution }

public record Tweak(string Id, string Name, string Description, string Category, string Kind,
    IReadOnlyList<RegistrySpec> Registry, IReadOnlyList<ServiceSpec> Services,
    IReadOnlyList<string> Apply, IReadOnlyList<string> Undo, IReadOnlyList<string> Appx,
    IReadOnlyList<string> ComboItems)
{
    public Risk Risk => Category.Contains("CAUTION", StringComparison.OrdinalIgnoreCase) ? Risk.Caution : Risk.Normal;
    public bool IsToggle => Kind == "Toggle";
    public bool IsChoice => Kind == "Combobox" && Registry.Any(r => r.Choices is not null);
    public bool IsAction => Registry.Count + Services.Count + Apply.Count + Appx.Count > 0 && !IsToggle && !IsChoice;
    /// <summary>True when part of the change cannot be reversed (scripts with no undo, or package removal).</summary>
    public bool IsOneWay => Appx.Count > 0 || (Apply.Count > 0 && Undo.Count == 0);
    public string CleanCategory => Category.Replace("z__", "");
}

public record Feature(string Id, string Name, string Description, string Category, string? Function,
    IReadOnlyList<string> WindowsFeatures, IReadOnlyList<string> Scripts);

public record AppxEntry(string Name, string PackageId, string Category, string Description, bool Recommended);

public record DnsProvider(string Id, string? Primary, string? Secondary)
{
    public string Name => Id.Replace('_', ' ');
}
