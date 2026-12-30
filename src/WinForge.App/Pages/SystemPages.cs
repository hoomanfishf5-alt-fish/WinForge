using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class MainWindow
{
    private FrameworkElement TogglesPage()
    {
        var items = new List<UIElement> { Note("Each change takes effect immediately. Some restart Explorer.") };

        foreach (var t in _catalog.Tweaks.Where(t => t.IsToggle))
        {
            var toggle = new ToggleSwitch { IsOn = _engine.State(t) == TweakState.Applied };
            toggle.Toggled += async (_, _) =>
            {
                var on = toggle.IsOn;
                await RunAsync($"{t.Name}: {(on ? "on" : "off")}", async ct =>
                {
                    var r = on ? await _engine.ApplyAsync(t, Log, ct) : await _engine.UndoAsync(t, Log, ct);
                    if (!r.Success) throw new InvalidOperationException(string.Join("; ", r.Messages));
                });
                Show("toggles"); // re-read the real state, whatever happened
            };
            items.Add(Described(t.Name, t.Description));
            items.Add(toggle);
        }

        foreach (var t in _catalog.Tweaks.Where(t => t.IsChoice))
        {
            var combo = new ComboBox { Width = 260 };
            foreach (var option in t.ComboItems) combo.Items.Add(option);
            combo.SelectedItem = _engine.CurrentChoice(t);
            combo.SelectionChanged += async (_, _) =>
            {
                if (combo.SelectedItem is not string option) return;
                await RunAsync($"{t.Name}: {option}", async ct =>
                {
                    var r = await _engine.ApplyChoiceAsync(t, option, ct);
                    if (!r.Success) throw new InvalidOperationException(string.Join("; ", r.Messages));
                });
                Show("toggles");
            };
            items.Add(Described(t.Name, t.Description));
            items.Add(combo);
        }
        return Scroll("Preferences", [.. items]);
    }

    private FrameworkElement FeaturesPage()
    {
        var actions = _catalog.Features.Select(f => (f.Category, f.Name, f.Description, Script:
            f.WindowsFeatures.Count > 0 ? $"Invoke-WinUtilFeatureInstall '{f.Id}'"
            : f.Function ?? string.Join('\n', f.Scripts))).ToList();
        actions.Add(("Power", "Ultimate Performance plan: enable", "Not recommended on laptops.", "Invoke-WPFUltimatePerformance -Enable"));
        actions.Add(("Power", "Ultimate Performance plan: remove", "Restores the default power plans.", "Invoke-WPFUltimatePerformance"));

        var items = new List<UIElement>();
        foreach (var group in actions.GroupBy(a => a.Category))
        {
            items.Add(new TextBlock { Text = group.Key, FontSize = 18, Margin = new Thickness(0, 14, 0, 0) });
            foreach (var a in group)
            {
                items.Add(Described(a.Name, a.Description));
                items.Add(Button("Run", async () =>
                {
                    if (group.Key == "Legacy Windows Panels" || await ConfirmAsync(a.Name + "?", a.Description, "Run"))
                        await RunScriptAsync(a.Name, a.Script);
                }));
            }
        }
        return Scroll("Features and fixes", [.. items]);
    }

    private FrameworkElement DebloatPage()
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.None };
        var boxes = new List<(AppxEntry App, CheckBox Box)>();
        foreach (var app in _catalog.Appx.OrderBy(a => a.Name))
        {
            var box = new CheckBox { Content = Described(app.Name + (app.Recommended ? "  · usually safe to remove" : ""), app.Description) };
            boxes.Add((app, box));
            list.Items.Add(box);
        }

        var toolbar = Row(
            Button("Select recommended", () =>
            {
                foreach (var (app, box) in boxes) box.IsChecked = app.Recommended;
                return Task.CompletedTask;
            }),
            Button("Show installed only", () => RunAsync("Reading installed packages", async ct =>
            {
                var r = await _shell.RunAsync("Get-AppxPackage -AllUsers | ForEach-Object { Write-Host ('PKG:' + $_.Name) }", null, ct);
                if (!r.Ok) throw new InvalidOperationException(r.Output);
                var names = r.Output.Split('\n').Where(l => l.StartsWith("PKG:")).Select(l => l[4..].Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                list.Items.Clear();
                foreach (var (app, box) in boxes)
                {
                    if (names.Any(n => n.Contains(app.PackageId, StringComparison.OrdinalIgnoreCase))) list.Items.Add(box);
                    else box.IsChecked = false;
                }
            })),
            Button("Remove selected", async () =>
            {
                var chosen = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.App).ToList();
                if (chosen.Count == 0) { Log("Select at least one package first."); return; }
                if (!await ConfirmAsync($"Remove {chosen.Count} package(s) for all users?",
                        string.Join('\n', chosen.Select(a => a.Name)) + "\n\nThis is not undone from History. Reinstall from the Microsoft Store if needed.", "Remove")) return;
                var ids = string.Join(',', chosen.Select(a => $"'{a.PackageId}'"));
                await RunScriptAsync("Removing packages",
                    $"foreach ($p in @({ids})) {{ Remove-WinUtilAPPX -Name $p }}\nRemove-WinUtilProvisionedAPPX -PackageList @({ids})");
            }));
        return ListPage("Debloat", toolbar, list);
    }

    private FrameworkElement DnsPage()
    {
        var combo = new ComboBox { Header = "Provider for all active adapters", Width = 320 };
        combo.Items.Add("DHCP");
        foreach (var d in _catalog.Dns) combo.Items.Add(d.Id);
        var results = new StackPanel { Spacing = 4 };

        return Scroll("DNS", combo,
            Button("Apply", async () =>
            {
                if (combo.SelectedItem is not string id) return;
                if (await ConfirmAsync($"Set DNS to {id}?", "DHCP returns to your router's automatic setting.", "Apply"))
                    await RunScriptAsync($"DNS: {id}", $"if (-not (Set-WinUtilDNS '{id}')) {{ exit 1 }}");
            }),
            Button("Benchmark providers", () => RunAsync("Benchmarking DNS", async ct =>
            {
                results.Children.Clear();
                var measured = new List<(string Id, double Ms)>();
                foreach (var d in _catalog.Dns.Where(d => d.Primary is not null))
                    if (await DnsBenchmark.MeasureAsync(d.Primary!, ct: ct) is { } ms) measured.Add((d.Id, ms));
                foreach (var (id, ms) in measured.OrderBy(m => m.Ms))
                    results.Children.Add(new TextBlock { Text = $"{ms,6:0} ms   {id.Replace('_', ' ')}" });
                if (measured.Count == 0) results.Children.Add(Note("No provider answered. A firewall or VPN may be blocking UDP port 53."));
                else combo.SelectedItem = measured.MinBy(m => m.Ms).Id;
            })),
            results);
    }

    private FrameworkElement UpdatesPage()
    {
        UIElement Option(string title, string description, string script, string warning) => Row(
            Button(title, async () =>
            {
                if (await ConfirmAsync(title + "?", warning, "Apply")) await RunScriptAsync(title, script);
            }),
            new TextBlock { Text = description, VerticalAlignment = VerticalAlignment.Center });

        return Scroll("Windows Update",
            Option("Default", "Windows' normal behaviour", "Invoke-WPFUpdatesdefault", "Removes update policies and re-enables update services."),
            Option("Security", "Delayed feature updates", "Invoke-WPFUpdatessecurity",
                "Defers feature updates 365 days and quality updates 4 days, and stops driver updates through Windows Update."),
            Option("Disable", "Not recommended", "Invoke-WPFUpdatesdisable -Confirmed",
                "You will receive no security updates until you choose Default again. Downloaded update files are deleted."),
            Note("Restart Windows after changing this."));
    }

    private FrameworkElement HistoryPage()
    {
        var items = new List<UIElement> { Note($"Recorded in {Journal.DefaultPath}. Undo restores the values that were there before.") };
        foreach (var group in _engine.Journal.Entries.Where(e => !e.Reverted).GroupBy(e => e.TweakId))
        {
            if (_catalog.FindTweak(group.Key) is not { } tweak) continue;
            var limits = tweak.IsOneWay ? " Script or package changes may not be reversible." : "";
            items.Add(Described(tweak.Name, $"First applied {group.Min(e => e.When):g}.{limits}"));
            items.Add(Button("Undo", async () =>
            {
                if (!await ConfirmAsync($"Undo {tweak.Name}?", "Restores the recorded values." + limits, "Undo")) return;
                await RunAsync($"Undoing {tweak.Name}", async ct =>
                {
                    var r = await _engine.UndoAsync(tweak, Log, ct, exact: true);
                    if (!r.Success) throw new InvalidOperationException(string.Join("; ", r.Messages));
                });
                Show("history");
            }));
        }
        if (items.Count == 1) items.Add(Note("No changes recorded yet."));
        return Scroll("History", [.. items]);
    }
}
