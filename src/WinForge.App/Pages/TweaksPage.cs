using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class MainWindow
{
    private bool _restorePoint = true;

    private Tweak RestorePointTweak => _catalog.FindTweak("WPFTweaksRestorePoint")!;

    private List<Tweak> SelectedTweaks() =>
        _catalog.Tweaks.Where(t => _tweaks.Contains(t.Id) && t.IsAction && t.Id != RestorePointTweak.Id).ToList();

    private FrameworkElement TweaksPage()
    {
        var search = new TextBox { PlaceholderText = "Search tweaks", Width = 220 };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None };
        var restore = new CheckBox { Content = "Restore point first", IsChecked = _restorePoint };
        restore.Click += (_, _) => _restorePoint = restore.IsChecked == true;

        void Fill()
        {
            list.Items.Clear();
            var q = search.Text.Trim();
            var shown = _catalog.Tweaks.Where(t => t.IsAction && t.Id != RestorePointTweak.Id &&
                (q.Length == 0 || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || t.Description.Contains(q, StringComparison.OrdinalIgnoreCase)));
            foreach (var group in shown.GroupBy(t => t.CleanCategory).OrderByDescending(g => g.Key.StartsWith("Essential")))
            {
                list.Items.Add(new TextBlock { Text = group.Key, FontSize = 18, Margin = new Thickness(0, 14, 0, 4) });
                foreach (var t in group)
                {
                    var state = _engine.State(t) switch
                    {
                        TweakState.Applied => "  · applied",
                        TweakState.Partial => "  · partly applied",
                        _ => "",
                    };
                    var title = t.Name + state + (t.Risk == Risk.Caution ? "  · caution" : "") + (t.IsOneWay ? "  · cannot be fully undone" : "");
                    var box = new CheckBox { Content = Described(title, t.Description), IsChecked = _tweaks.Contains(t.Id) };
                    box.Checked += (_, _) => _tweaks.Add(t.Id);
                    box.Unchecked += (_, _) => _tweaks.Remove(t.Id);
                    list.Items.Add(box);
                }
            }
        }

        string Describe(IEnumerable<Tweak> tweaks)
        {
            var sb = new StringBuilder();
            foreach (var t in tweaks)
            {
                sb.AppendLine(t.Name + (t.IsOneWay ? " (cannot be fully undone)" : ""));
                var changes = _engine.Preview(t);
                if (changes.Count == 0) sb.AppendLine("   Nothing to change.");
                foreach (var c in changes)
                    sb.AppendLine(c.Current.Length == 0 ? $"   {c.Target}:\n{c.New}" : $"   {c.Target}: {c.Current} -> {c.New}");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        async Task Apply()
        {
            var chosen = SelectedTweaks();
            if (chosen.Count == 0) { Log("Select at least one tweak first."); return; }
            if (!await ConfirmAsync($"Apply {chosen.Count} tweak(s)?", Describe(chosen), "Apply")) return;
            await RunAsync("Applying tweaks", async ct =>
            {
                if (_restorePoint)
                {
                    _status.Text = "Creating a restore point";
                    var rp = await _engine.CreateRestorePointAsync(RestorePointTweak, Log, ct);
                    if (!rp.Success) throw new InvalidOperationException("No restore point, so nothing was applied. Untick 'Restore point first' to continue without one.");
                }
                var failed = 0;
                foreach (var t in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    _status.Text = $"Applying: {t.Name}";
                    var result = await _engine.ApplyAsync(t, Log, ct);
                    foreach (var m in result.Messages) Log(m);
                    if (!result.Success) failed++;
                }
                if (failed > 0) throw new InvalidOperationException($"{failed} tweak(s) had errors.");
            });
            Fill();
        }

        async Task Undo()
        {
            var chosen = SelectedTweaks();
            if (chosen.Count == 0) { Log("Select at least one tweak first."); return; }
            var names = string.Join('\n', chosen.Select(t => t.Name + (t.IsOneWay ? " (only partly reversible)" : "")));
            if (!await ConfirmAsync($"Undo {chosen.Count} tweak(s)?", names + "\n\nTweaks with no record in History are set to WinUtil's defaults.", "Undo")) return;
            await RunAsync("Undoing tweaks", async ct =>
            {
                foreach (var t in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    var result = await _engine.UndoAsync(t, Log, ct);
                    foreach (var m in result.Messages) Log(m);
                }
            });
            Fill();
        }

        var presets = new ComboBox { PlaceholderText = "Preset", Width = 140 };
        foreach (var name in _catalog.Presets.Keys) presets.Items.Add(name);
        presets.SelectionChanged += (_, _) =>
        {
            if (presets.SelectedItem is string name) { SelectPreset(name); Fill(); }
        };
        search.TextChanged += (_, _) => Fill();
        Fill();

        var toolbar = Row(search, presets, restore,
            Button("Preview", async () => await ConfirmAsync("Preview (nothing is changed)", Describe(SelectedTweaks()), "OK")),
            Button("Apply", Apply),
            Button("Undo", Undo),
            Button("Clear", () => { _tweaks.Clear(); Fill(); return Task.CompletedTask; }));
        return ListPage("Tweaks", toolbar, list);
    }

    private void SelectPreset(string name)
    {
        _tweaks.Clear();
        foreach (var id in _catalog.Presets[name]) _tweaks.Add(id);
    }
}
