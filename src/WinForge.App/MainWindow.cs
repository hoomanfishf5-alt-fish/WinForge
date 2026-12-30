using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinForge.Core;

namespace WinForge.UI;

public sealed partial class MainWindow : Window
{
    private readonly Catalog _catalog = Catalog.Load();
    private readonly ProcessRunner _runner = new();
    private readonly PowerShellHost _shell;
    private readonly TweakEngine _engine;
    private readonly Winget _winget;

    // Selections live here so they survive switching pages.
    private readonly HashSet<string> _apps = [];
    private readonly HashSet<string> _tweaks = [];

    private readonly NavigationView _nav = new()
    {
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsSettingsVisible = false,
        OpenPaneLength = 220,
    };
    private readonly TextBlock _status = new() { Text = "Ready", VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing _ring = new() { IsActive = false, Width = 18, Height = 18 };
    private readonly Button _cancel = new() { Content = "Cancel", IsEnabled = false };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, AcceptsReturn = true, Height = 180,
        FontFamily = new FontFamily("Consolas"), FontSize = 12,
    };
    private CancellationTokenSource? _cts;
    private string _page = "home";

    public MainWindow()
    {
        _shell = new PowerShellHost(_runner);
        _engine = new TweakEngine(new WindowsRegistry(), _runner, _shell, new Journal(Journal.DefaultPath));
        _winget = new Winget(_runner);

        Title = "WinForge";
        SystemBackdrop = new MicaBackdrop();

        foreach (var (tag, text, icon) in new[]
        {
            ("home", "Home", Symbol.Home), ("apps", "Apps", Symbol.AllApps), ("tweaks", "Tweaks", Symbol.Repair),
            ("toggles", "Preferences", Symbol.Switch), ("features", "Features and fixes", Symbol.Manage),
            ("debloat", "Debloat", Symbol.Delete), ("dns", "DNS", Symbol.Globe),
            ("updates", "Windows Update", Symbol.Sync), ("history", "History", Symbol.Clock),
        })
            _nav.MenuItems.Add(new NavigationViewItem { Content = text, Tag = tag, Icon = new SymbolIcon(icon) });
        _nav.SelectionChanged += (_, e) =>
        {
            if (e.SelectedItem is NavigationViewItem { Tag: string tag }) Show(tag);
        };
        _cancel.Click += (_, _) => _cts?.Cancel();

        var bar = Row(_ring, _status, _cancel);
        bar.Margin = new Thickness(12, 6, 12, 6);
        var activity = new Expander
        {
            Header = "Activity log", Content = _log,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(root, _nav, 0);
        Place(root, bar, 1);
        Place(root, activity, 2);
        Content = root;

        AppWindow.Closing += (_, e) =>
        {
            if (_cts is null) return;
            e.Cancel = true;
            Log("An operation is still running. Cancel it or wait before closing.");
        };
        _nav.SelectedItem = _nav.MenuItems[0];
    }

    private void Show(string tag)
    {
        _page = tag;
        try
        {
            _nav.Content = tag switch
            {
                "apps" => AppsPage(),
                "tweaks" => TweaksPage(),
                "toggles" => TogglesPage(),
                "features" => FeaturesPage(),
                "debloat" => DebloatPage(),
                "dns" => DnsPage(),
                "updates" => UpdatesPage(),
                "history" => HistoryPage(),
                _ => HomePage(),
            };
        }
        catch (Exception e)
        {
            Log($"Could not open the page: {e.Message}");
        }
    }

    private void Navigate(string tag)
    {
        var item = _nav.MenuItems.OfType<NavigationViewItem>().First(i => (string)i.Tag == tag);
        if (ReferenceEquals(_nav.SelectedItem, item)) Show(tag);
        else _nav.SelectedItem = item;
    }

    private void Log(string line) => DispatcherQueue.TryEnqueue(() =>
    {
        var text = _log.Text + line + "\n";
        _log.Text = text.Length > 40_000 ? text[^30_000..] : text;
        _log.Select(_log.Text.Length, 0);
    });

    /// <summary>Runs one operation at a time, with the pages disabled until it finishes.</summary>
    private async Task RunAsync(string title, Func<CancellationToken, Task> work)
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _nav.IsEnabled = false;
        _cancel.IsEnabled = true;
        _ring.IsActive = true;
        _status.Text = title;
        Log($"--- {title}");
        try
        {
            await work(_cts.Token);
            _status.Text = $"{title}: finished";
        }
        catch (OperationCanceledException)
        {
            _status.Text = $"{title}: cancelled";
            Log("Cancelled. Changes already made stay in place; see History.");
        }
        catch (Exception e)
        {
            _status.Text = $"{title}: failed (see the activity log)";
            Log($"ERROR: {e.Message}");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _nav.IsEnabled = true;
            _cancel.IsEnabled = false;
            _ring.IsActive = false;
        }
    }

    private Task RunScriptAsync(string title, string script) => RunAsync(title, async ct =>
    {
        var result = await _shell.RunAsync(script, Log, ct);
        if (!result.Ok) throw new InvalidOperationException($"Exit code {result.ExitCode}.");
    });

    private async Task<bool> ConfirmAsync(string title, string message, string action = "Continue")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = new ScrollViewer
            {
                MaxHeight = 400,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static void Place(Grid grid, FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static Button Button(string text, Func<Task> click)
    {
        var b = new Button { Content = text };
        b.Click += async (_, _) => await click();
        return b;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    private static TextBlock Note(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };

    /// <summary>Title and toolbar stay put; the list scrolls.</summary>
    private static Grid ListPage(string title, UIElement toolbar, FrameworkElement body)
    {
        var header = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(Heading(title));
        header.Children.Add(new ScrollViewer
        {
            Content = toolbar,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 0, 8),
        });
        var grid = new Grid { Padding = new Thickness(24, 12, 24, 0) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Place(grid, header, 0);
        Place(grid, body, 1);
        return grid;
    }

    private static ScrollViewer Scroll(string title, params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 12, Padding = new Thickness(24, 12, 24, 24) };
        panel.Children.Add(Heading(title));
        foreach (var c in children) panel.Children.Add(c);
        return new ScrollViewer { Content = panel };
    }

    private static StackPanel Described(string title, string description)
    {
        var p = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 4) };
        p.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (description.Length > 0) p.Children.Add(Note(description));
        return p;
    }
}
