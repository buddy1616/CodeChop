using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using AvaloniaEdit;
using CODE.Compiler;
using CODE.LanguageService;

namespace CODE.IDE;

record Preferences(bool Dark, string[] Recent);

class MainWindow : Window
{
    readonly TreeView tree = new();
    readonly TabControl tabs = new();
    readonly List<SourceTab> sources = [];
    readonly TextBox build = Log(), console = Log();
    readonly ListBox issues = new();
    readonly TabControl bottom = new();
    readonly ComboBox startup = new() { MinWidth = 145, MaxWidth = 270 };
    readonly MenuItem recent = new() { Header = "Recent" };
    readonly TextBlock status = new() { Margin = new(12, 4) };
    readonly string? settings;
    Preferences prefs = new(true, []);
    string? root;
    CancellationTokenSource? execution;
    readonly Button stop = new() { Content = "Stop", IsEnabled = false };
    readonly DockPanel workspace = new();
    SourceTab? Active => tabs.SelectedItem as SourceTab;

    static TextBox Log() => new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = new("Consolas,DejaVu Sans Mono,monospace"),
        TextWrapping = TextWrapping.Wrap
    };

    public MainWindow(bool persist = true)
    {
        Title = "CODE Studio";
        Width = 1200; Height = 800; MinWidth = 820; MinHeight = 560;
        if (persist)
        {
            settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodeChop", "settings.json");
            if (File.Exists(settings))
                try { prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings)) ?? prefs; }
                catch (JsonException) { status.Text = "Preferences could not be read"; }
        }
        ApplyPreferences();
        var menu = new Menu();
        MenuItem Group(string label, params MenuItem[] children) => new() { Header = label, ItemsSource = children };
        MenuItem Item(string label, Func<Task> action)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => await Guard(action);
            return item;
        }
        MenuItem Command(string label, Action action) => Item(label, () => { action(); return Task.CompletedTask; });
        menu.ItemsSource = new[] {
            Group("File",Item("New Standard project",() => Create(false)),Item("New Freeball project",() => Create(true)),
                Item("New file",NewFile),Item("Open solution, project or file…",Pick),recent,
                Command("Save all    Ctrl+S",Save),Item("Close tab",CloseTab),
                Item("Rename file",Rename),Item("Delete file",Delete)),
            Group("Edit",Command("Undo",() => Active?.Editor.Undo()),Command("Redo",() => Active?.Editor.Redo()),
                Command("Find / Replace    Ctrl+F / Ctrl+H",() => {
                    Active?.Editor.Focus(); Active?.Editor.SearchPanel.Open();
                }),Command("Jump to matching bracket",() => Active?.Match())),
            Group("Project",Command("Refresh explorer",Refresh),Item("Convert entry mode",ConvertMode),
                Item("Build",() => Execute("build")),Item("Rebuild",() => Execute("rebuild")),
                Item("Clean",() => Execute("clean")),Item("Run",() => Execute("run"))),
            Group("View",Command("Toggle light / dark",() => {
                prefs = prefs with { Dark = !prefs.Dark }; ApplyPreferences();
            }))
        };
        Button Tool(string text, Func<Task> handler)
        {
            var b = new Button { Content = text, Margin = new(3, 0), Padding = new(12, 6) };
            b.Click += async (_, _) => await Guard(handler);
            return b;
        }
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new(8),
            Spacing = 4,
            Children = {
                new TextBlock { Text = "CODE", FontSize = 19, FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse("#38AB9C"), VerticalAlignment = VerticalAlignment.Center, Margin = new(4,0,18,0) },
                Tool("+ Standard",() => Create(false)),Tool("+ Freeball",() => Create(true)),
                Tool("Open",Pick),Tool("Save all",() => { Save(); return Task.CompletedTask; }),
                startup,Tool("Build",() => Execute("build")),Tool("▶  Run",() => Execute("run"))
            }
        };
        var explorer = new DockPanel();
        var label = new TextBlock
        {
            Text = "SOLUTION EXPLORER",
            FontSize = 11,
            LetterSpacing = 1.4,
            FontWeight = FontWeight.SemiBold,
            Margin = new(14)
        };
        DockPanel.SetDock(label, Dock.Top);
        explorer.Children.Add(label); explorer.Children.Add(tree);
        tree.DoubleTapped += async (_, _) => await Guard(() =>
        {
            if (tree.SelectedItem is TreeViewItem { Tag: string path }) Edit(path);
            return Task.CompletedTask;
        });
        bottom.ItemsSource = new[] {
            new TabItem { Header = "Build", Content = build },
            new TabItem { Header = "Problems", Content = issues },
            new TabItem { Header = "Console", Content = console }
        };
        issues.SelectionChanged += async (_, _) => await Guard(() =>
        {
            if (issues.SelectedItem is string line)
            {
                var match = Regex.Match(line, @"^(.+?)\((\d+),(\d+)");
                if (match.Success && File.Exists(match.Groups[1].Value))
                {
                    var editor = Edit(match.Groups[1].Value);
                    var row = editor.Document.GetLineByNumber(int.Parse(match.Groups[2].Value));
                    editor.CaretOffset = row.Offset + Math.Clamp(int.Parse(match.Groups[3].Value) - 1, 0, row.Length);
                    editor.ScrollToLine(row.LineNumber);
                }
            }
            return Task.CompletedTask;
        });
        var grid = new Grid { ColumnDefinitions = new("245,4,*"), RowDefinitions = new("*,4,190") };
        void Add(Control c, int x, int y, int span = 1)
        {
            Grid.SetColumn(c, x); Grid.SetRow(c, y); Grid.SetRowSpan(c, span); grid.Children.Add(c);
        }
        Add(explorer, 0, 0, 3);
        Add(new GridSplitter { ResizeDirection = GridResizeDirection.Columns }, 1, 0, 3);
        Add(tabs, 2, 0);
        Add(new GridSplitter { ResizeDirection = GridResizeDirection.Rows }, 2, 1);
        Add(bottom, 2, 2);
        var panel = workspace;
        stop.Click += (_, _) => execution?.Cancel();
        DockPanel.SetDock(menu, Dock.Top); DockPanel.SetDock(bar, Dock.Top);
        panel.Children.AddRange([menu, bar, grid]);
        var shell = new DockPanel();
        var footer = new DockPanel { Margin = new(6, 2) };

        DockPanel.SetDock(stop, Dock.Right);
        footer.Children.AddRange([stop, status]);
        DockPanel.SetDock(footer, Dock.Bottom);
        shell.Children.AddRange([footer, panel]);
        Content = shell;
        status.Text = "Create a project or open a trusted solution. Builds can execute project scripts.";
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                await Guard(() => { Save(); return Task.CompletedTask; });
            }
        };
        Closing += (_, e) =>
        {
            execution?.Cancel();
            if (sources.Any(s => s.Dirty)) { e.Cancel = true; Error("Save changes or close individual tabs before exiting."); }
        };
    }

    void Error(string message)
    {
        build.Text = message;
        bottom.SelectedIndex = 0;
        status.Text = "Action failed — see Build";
    }

    async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { Error(e.Message); }
    }

    void ApplyPreferences()
    {
        RequestedThemeVariant = prefs.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        recent.ItemsSource = prefs.Recent.Select(path =>
        {
            var item = new MenuItem { Header = path };
            item.Click += async (_, _) => await Guard(() => { Open(path); return Task.CompletedTask; });
            return item;
        }).ToArray();
        if (settings == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, JsonSerializer.Serialize(prefs));
    }

    async Task Pick()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Open solution, project or source" });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Open(path);
    }

    async Task<string?> Destination(string title, string name, string ext)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title,
            SuggestedFileName = name,
            DefaultExtension = ext
        });
        return file?.TryGetLocalPath();
    }

    async Task Create(bool free)
    {
        var path = await Destination("Create in an empty folder", "App.codeproj", "codeproj");
        if (path != null) Open(Project.Create(Path.ChangeExtension(path, ".codeproj"), free));
    }

    async Task NewFile()
    {
        var path = await Destination("New file", "Untitled.code", "code");
        if (path == null) return;
        using (File.Open(path, FileMode.CreateNew)) { }
        Refresh(); Edit(path);
    }

    public void Open(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        if (!Regex.IsMatch(path, @"\.(codesln|slnx?|\w+proj)$", RegexOptions.IgnoreCase)) { Edit(path); return; }
        if (sources.Any(s => s.Dirty)) throw new IOException("Save your open tabs before changing solutions.");
        var projects = Workspace.Projects(path);
        root = path;
        sources.Clear(); tabs.Items.Clear();
        Title = Path.GetFileName(path) + "  —  CODE Studio";
        Refresh();
        prefs = prefs with { Recent = prefs.Recent.Prepend(path).Distinct().Take(8).ToArray() };
        ApplyPreferences();
        var first = projects.FirstOrDefault();
        var source = first == null ? null : Workspace.Files(first).FirstOrDefault(p => p.EndsWith(".code") || p.EndsWith(".cs"));
        Edit(source ?? path);
    }

    void Refresh()
    {
        if (root == null) return;
        var projects = Workspace.Projects(root);
        TreeViewItem Node(string path, string? label = null) => new()
        {
            Header = label ?? Path.GetFileName(path),
            Tag = path,
            IsExpanded = true
        };
        var top = Node(root);
        foreach (var project in projects)
        {
            var node = root == project ? top : Node(project);
            if (node != top) top.Items.Add(node);
            if (!File.Exists(project)) continue;
            foreach (var file in Workspace.Files(project))
                node.Items.Add(Node(file, Path.GetRelativePath(Path.GetDirectoryName(project)!, file)));
        }
        tree.ItemsSource = new[] { top };
        var previous = (startup.SelectedItem as ComboBoxItem)?.Tag as string;
        startup.ItemsSource = projects.Select(p => new ComboBoxItem { Content = Path.GetFileName(p), Tag = p }).ToArray();
        startup.SelectedIndex = Math.Max(0, Array.IndexOf(projects, previous));
        startup.IsEnabled = !root.EndsWith(".codesln");
        if (!startup.IsEnabled)
            startup.SelectedIndex = Array.IndexOf(projects, Path.GetFullPath(Project.Read<Solution>(root).StartupProject, Path.GetDirectoryName(root)!));
    }

    public TextEditor Edit(string path)
    {
        var tab = sources.Find(s => s.File.Path == path);
        if (tab == null)
        {
            tab = new(path);
            sources.Add(tab);
            tabs.Items.Add(tab);
        }
        tabs.SelectedItem = tab;
        tab.Editor.Focus();
        status.Text = path;
        return tab.Editor;
    }

    public void Save()
    {
        foreach (var tab in sources) tab.Save();
        status.Text = "Saved";
    }

    void Remove(SourceTab tab) { tabs.Items.Remove(tab); sources.Remove(tab); }

    async Task<bool> Confirm(string message)
    {
        var window = new Window
        {
            Title = "CODE Studio",
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var ok = new Button { Content = "Continue" };
        var cancel = new Button { Content = "Cancel" };
        ok.Click += (_, _) => window.Close(true);
        cancel.Click += (_, _) => window.Close(false);
        window.Content = new StackPanel
        {
            Margin = new(22),
            Spacing = 16,
            Children = {
            new TextBlock { Text = message, MaxWidth = 480, TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { cancel,ok } }
        }
        };
        return await window.ShowDialog<bool>(this);
    }

    async Task CloseTab()
    {
        if (Active is { } tab && (!tab.Dirty || await Confirm("Discard unsaved changes?"))) Remove(tab);
    }

    async Task Rename()
    {
        if (Active is not { } tab) return;
        var old = tab.File.Path;
        var path = await Destination("Rename file", Path.GetFileName(old), Path.GetExtension(old).TrimStart('.'));
        if (path == null || path == old) return;
        tab.Save(); tab.File.Rename(path); Remove(tab);
        if (root == old) root = path;
        Edit(path); Refresh();
    }

    async Task Delete()
    {
        if (Active is not { } tab || !await Confirm("Permanently delete " + tab.File.Path + "?")) return;
        File.Delete(tab.File.Path);
        if (tab.File.Path == root) { root = null; tree.ItemsSource = null; startup.ItemsSource = null; }
        Remove(tab); Refresh();
    }

    async Task ConvertMode()
    {
        if (startup.SelectedItem is not ComboBoxItem { Tag: string path } || !path.EndsWith(".codeproj"))
            throw new InvalidOperationException("Select a CODE project");
        if (!await Confirm("Save all and switch modes? Returning to Standard removes the generated Bootstrap.code. Custom logic is preserved and blocks conversion.")) return;
        Save();
        Workspace.ConvertMode(path);
        Open(root!);
    }

    internal async Task VerifyRun(string expected)
    {
        await Execute("run");
        if (console.Text?.Trim() != expected || status.Text != "Exited with code 0")
            throw new Exception(build.Text + Environment.NewLine + console.Text);
    }

    async Task Execute(string action)
    {
        var file = root ?? throw new InvalidOperationException("Open a project or solution first.");
        Save(); Refresh();
        var project = (startup.SelectedItem as ComboBoxItem)?.Tag as string;
        bool native = file.EndsWith(".codeproj") || file.EndsWith(".codesln");
        status.Text = "Building " + Path.GetFileName(file);
        bottom.SelectedIndex = 0;
        build.Text = console.Text = "";
        issues.ItemsSource = null;
        workspace.IsEnabled = false;
        using var cancel = new CancellationTokenSource();
        execution = cancel;
        stop.IsEnabled = !native;
        try
        {
            string? exe = null;
            if (native)
            {
                exe = await Task.Run(() => Project.Build(file, action));
                build.Text = action + " succeeded  " + exe;
            }
            else
            {
                var result = await Workspace.Managed(file, action == "run" ? "build" : action, cancel.Token);
                build.Text = result.Output;
                if (result.Exit != 0) { status.Text = "Build failed"; return; }
            }
            status.Text = "Succeeded";
            if (action != "run") return;
            status.Text = "Running…";
            stop.IsEnabled = true;
            var run = native ? await Processes.Run(cancel.Token, Path.GetDirectoryName(exe!)!, exe!) :
                await Workspace.Managed(project ?? throw new Exception("Select a startup project"), "run", cancel.Token);
            console.Text = run.Output;
            bottom.SelectedIndex = 2;
            status.Text = "Exited with code " + run.Exit;
        }
        catch (OperationCanceledException) { status.Text = "Stopped"; }
        catch (Exception e) { Error(e.Message); }
        finally
        {
            execution = null;
            stop.IsEnabled = false;
            workspace.IsEnabled = true;
            issues.ItemsSource = build.Text?.Split('\n').Where(l => l.Contains(": error") || l.Contains(": warning")).Distinct().ToArray();
        }
    }
}
