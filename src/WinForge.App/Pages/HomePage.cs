using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class MainWindow
{
    private FrameworkElement HomePage() => Scroll("WinForge",
        Note($"{Environment.MachineName} · Windows build {Environment.OSVersion.Version.Build}"),
        Note("Choose a starting point. Selecting a preset changes nothing until you review it and press Apply."),
        Row([.. _catalog.Presets.Keys.Select(name => (UIElement)Button($"{name} preset", () =>
        {
            SelectPreset(name);
            Navigate("tweaks");
            return Task.CompletedTask;
        }))]),
        Row(Button("Export selection", ExportAsync), Button("Import selection", ImportAsync)),
        Note("Catalog and scripts come from Chris Titus Tech's WinUtil (MIT licence). WinForge is not affiliated with or endorsed by that project."));

    // The Windows App SDK pickers are used because the older WinRT ones fail in elevated apps.
    private async Task ExportAsync()
    {
        var picker = new FileSavePicker(AppWindow.Id) { SuggestedFileName = "winforge-profile" };
        picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
        if (await picker.PickSaveFileAsync() is not { } file) return;
        await RunAsync("Exporting selection", ct =>
            File.WriteAllTextAsync(file.Path, new Profile([.. _apps], [.. _tweaks]).ToJson(), ct));
    }

    private async Task ImportAsync()
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(".json");
        if (await picker.PickSingleFileAsync() is not { } file) return;
        await RunAsync("Importing selection", async ct =>
        {
            var profile = Profile.Parse(await File.ReadAllTextAsync(file.Path, ct));
            _apps.Clear();
            _apps.UnionWith(profile.Apps.Where(id => _catalog.Apps.Any(a => a.Id == id)));
            _tweaks.Clear();
            _tweaks.UnionWith(profile.Tweaks.Where(id => _catalog.FindTweak(id) is not null));
            Log($"Selected {_apps.Count} app(s) and {_tweaks.Count} tweak(s). Review them before installing or applying.");
        });
    }
}
