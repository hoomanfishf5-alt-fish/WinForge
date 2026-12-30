using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class MainWindow
{
    private HashSet<string> _installed = new(StringComparer.OrdinalIgnoreCase);

    private FrameworkElement AppsPage()
    {
        var search = new TextBox { PlaceholderText = "Search apps", Width = 220 };
        var category = new ComboBox { Width = 200 };
        category.Items.Add("All categories");
        foreach (var c in _catalog.Apps.Select(a => a.Category).Distinct().Order()) category.Items.Add(c);
        category.SelectedIndex = 0;
        var foss = new CheckBox { Content = "Open source only" };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None };

        bool IsInstalled(AppEntry a) => a.WingetId is { } id && _installed.Contains(id.Replace("msstore:", ""));

        void Fill()
        {
            list.Items.Clear();
            var q = search.Text.Trim();
            foreach (var app in _catalog.Apps.Where(a =>
                         (q.Length == 0 || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Description.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
                         (category.SelectedIndex == 0 || a.Category == (string)category.SelectedItem) &&
                         (foss.IsChecked != true || a.Foss)))
            {
                var title = app.Name + (app.Foss ? "  · open source" : "") + (IsInstalled(app) ? "  · installed" : "")
                            + (app.WingetId is null ? "  · no WinGet package" : "");
                var box = new CheckBox
                {
                    Content = Described(title, app.Description),
                    IsChecked = _apps.Contains(app.Id),
                    IsEnabled = app.WingetId is not null,
                };
                box.Checked += (_, _) => _apps.Add(app.Id);
                box.Unchecked += (_, _) => _apps.Remove(app.Id);
                list.Items.Add(box);
            }
        }

        async Task Packages(string verb, string title)
        {
            var chosen = _catalog.Apps.Where(a => _apps.Contains(a.Id) && a.WingetId is not null).ToList();
            if (chosen.Count == 0) { Log("Select at least one app first."); return; }
            if (!await ConfirmAsync($"{title} {chosen.Count} app(s)?", string.Join('\n', chosen.Select(a => a.Name)), title)) return;
            await RunAsync($"{title} apps", async ct =>
            {
                var failed = new List<string>();
                foreach (var app in chosen)
                {
                    _status.Text = $"{title}: {app.Name}";
                    var result = await _winget.RunAsync(verb, app.WingetId!, Log, ct);
                    if (!result.Ok) failed.Add($"{app.Name} (0x{result.ExitCode:X8})");
                }
                if (failed.Count > 0) throw new InvalidOperationException("Failed: " + string.Join(", ", failed));
            });
        }

        search.TextChanged += (_, _) => Fill();
        category.SelectionChanged += (_, _) => Fill();
        foss.Click += (_, _) => Fill();
        Fill();

        var toolbar = Row(search, category, foss,
            Button("Install", () => Packages("install", "Install")),
            Button("Upgrade", () => Packages("upgrade", "Upgrade")),
            Button("Uninstall", () => Packages("uninstall", "Uninstall")),
            Button("Upgrade everything", async () =>
            {
                if (await ConfirmAsync("Upgrade everything?", "Runs winget upgrade --all.", "Upgrade"))
                    await RunAsync("Upgrading all packages", async ct =>
                    {
                        var r = await _winget.UpgradeAllAsync(Log, ct);
                        if (!r.Ok) throw new InvalidOperationException($"winget exited with 0x{r.ExitCode:X8}");
                    });
            }),
            Button("Detect installed", async () =>
            {
                await RunAsync("Detecting installed apps", async ct => _installed = await _winget.InstalledAsync(ct));
                Fill();
            }),
            Button("Clear selection", () => { _apps.Clear(); Fill(); return Task.CompletedTask; }));
        return ListPage("Apps", toolbar, list);
    }
}
