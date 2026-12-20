using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Launcher.Models;
using Launcher.Services;
using System.Diagnostics;
using System.Text.Json;

namespace Launcher;

public sealed class MainWindow : Window
{
    private static readonly IBrush Ink = Brushes.White;
    private static readonly IBrush Muted = Brushes.White;
    
    private readonly SettingsStore store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EngineLauncher", "settings.json"));
    private LauncherSettings settings = new();
    private readonly StackPanel menu = new() { Spacing = 6 };
    private readonly StackPanel brand = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    private readonly StackPanel footer = new() { Spacing = 6 };
    private readonly Grid side = new() { Background = Brushes.Black, RowDefinitions = new RowDefinitions("Auto,*,Auto"), Width = 72 };
    private bool sidebarCollapsed = true;
    private readonly Grid shell = new() { Background = Brushes.Black };
    private readonly Grid overlayRoot = new() { Background = Brushes.Black };
    private readonly ContentControl page = new();
    private string currentPage = "Projects";
    private bool busy;
    private string log = "";
    private string activity = "";
    private double? activityProgress;
    private TextBlock? activityLabel;
    private ProgressBar? activityBar;
    private readonly string[] arguments;
    private string? workspacePath;

    public MainWindow(string[]? args = null)
    {
        arguments = args ?? [];
        Title = "Engine Launcher";
        Width = 1280;
        Height = 820;
        MinWidth = 900;
        MinHeight = 620;
        Background = Brushes.Black;
        TransparencyLevelHint = [WindowTransparencyLevel.None];
        FontFamily = new FontFamily("Inter, Segoe UI, sans-serif");
        shell.ColumnDefinitions = new ColumnDefinitions("Auto,*");
        side.Transitions = new Transitions { new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() } };
        brand.Margin = new Thickness(20, 30, 0, 45);
        try { brand.Children.Add(new Image { Source = new Bitmap(AssetLoader.Open(new Uri("avares://Launcher/logo.png"))), Width = 33, Height = 33 }); } catch { }
        var title = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Text("ENGINE", 15, FontWeight.Bold));
        title.Children.Add(Text("LAUNCHER", 9, FontWeight.SemiBold, Muted));
        brand.Children.Add(title);
        title.IsVisible = false;
        var brandButton = new Border { Child = brand, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(brandButton, "Collapse or expand sidebar");
        brandButton.PointerPressed += (_, _) => { sidebarCollapsed = !sidebarCollapsed; side.Width = sidebarCollapsed ? 72 : 232; if (brand.Children.Count > 1) brand.Children[1].IsVisible = !sidebarCollapsed; brand.Margin = sidebarCollapsed ? new Thickness(20, 30, 0, 45) : new Thickness(25, 30, 20, 45); footer.IsVisible = !sidebarCollapsed; ShowPage(currentPage); };
        side.Children.Add(brandButton);
        menu.Margin = new Thickness(14, 0);
        Grid.SetRow(menu, 1);
        side.Children.Add(menu);
        footer.Margin = new Thickness(26, 20, 20, 28);
        footer.IsVisible = false;
        footer.Children.Add(Text("ENGINE LAUNCHER", 10, FontWeight.Bold, Muted));
        footer.Children.Add(Text("Your workspace, in one place.", 11, FontWeight.Normal, Muted));
        Grid.SetRow(footer, 2);
        side.Children.Add(footer);
        shell.Children.Add(side);
        Grid.SetColumn(page, 1);
        shell.Children.Add(page);
        overlayRoot.Children.Add(shell);
        Content = overlayRoot;
        Opened += async (_, _) => await Initialize();
    }

    private async Task Initialize()
    {
        try
        {
            settings = await store.LoadAsync();
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            settings = settings with {
                ProjectsDirectory = string.IsNullOrWhiteSpace(settings.ProjectsDirectory) ? Path.Combine(home, "Engine Projects") : settings.ProjectsDirectory,
                InstallationsDirectory = string.IsNullOrWhiteSpace(settings.InstallationsDirectory) ? Path.Combine(home, "Engine Installations") : settings.InstallationsDirectory,
                RepositoryUrl = string.IsNullOrWhiteSpace(settings.RepositoryUrl) ? "https://github.com/moonway-dev/Engine.git" : settings.RepositoryUrl,
                DefaultBranch = string.IsNullOrWhiteSpace(settings.DefaultBranch) ? "main" : settings.DefaultBranch,
                DefaultBackend = settings.DefaultBackend is "dx12" or "vulkan" or "dx11" ? settings.DefaultBackend : "dx12"
            };
            for (var i = 0; i < arguments.Length; i++)
            {
                var argument = arguments[i];
                if (argument == "--workspace")
                {
                    if (++i >= arguments.Length || string.IsNullOrWhiteSpace(arguments[i])) throw new ArgumentException("--workspace requires a path to the engine directory.");
                    workspacePath = arguments[i];
                }
                else if (argument.StartsWith("--workspace=", StringComparison.Ordinal)) workspacePath = argument[12..];
                else throw new ArgumentException($"Unknown argument: {argument}");
            }
            if (workspacePath is not null)
            {
                if (string.IsNullOrWhiteSpace(workspacePath)) throw new ArgumentException("--workspace requires a path to the engine directory.");
                workspacePath = Path.GetFullPath(workspacePath);
                settings = new WorkspaceImporter().Import(settings, workspacePath);
            }
            settings = settings with { Projects = WorkspaceImporter.Deduplicate(settings.Projects) };
            await Save();
            ShowPage("Projects");
        }
        catch (Exception ex) { ShowPage("Projects"); await Error(ex.Message); }
    }

    private async Task Save() => await store.SaveAsync(settings);
    private static TextBlock Text(string text, double size, FontWeight weight = default, IBrush? color = null) => new() { Text = text, FontSize = size, FontWeight = weight, Foreground = color ?? Ink, TextWrapping = TextWrapping.Wrap };
    private static Border Card(Control child, double padding = 22) => new() { Child = child, Padding = new Thickness(padding), Background = Brush.Parse("#0A0A0A"), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(24) };
    private static Image LoadIcon(string name, double size = 17) => new() { Source = new Bitmap(AssetLoader.Open(new Uri($"avares://Launcher/Assets/{name}.png"))), Width = size, Height = size, Stretch = Stretch.Uniform };
    private static FuncControlTemplate<Button> ButtonTemplate() => new((owner, _) =>
    {
        var presenter = new ContentPresenter { HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        presenter.Bind(ContentPresenter.ContentProperty, new Binding(nameof(Avalonia.Controls.Button.Content)) { Source = owner });
        presenter.Bind(ContentPresenter.BackgroundProperty, new Binding(nameof(Avalonia.Controls.Button.Background)) { Source = owner });
        presenter.Bind(ContentPresenter.ForegroundProperty, new Binding(nameof(Avalonia.Controls.Button.Foreground)) { Source = owner });
        presenter.Bind(ContentPresenter.PaddingProperty, new Binding(nameof(Avalonia.Controls.Button.Padding)) { Source = owner });
        presenter.Bind(ContentPresenter.CornerRadiusProperty, new Binding(nameof(Avalonia.Controls.Button.CornerRadius)) { Source = owner });
        presenter.Bind(ContentPresenter.HorizontalContentAlignmentProperty, new Binding(nameof(Avalonia.Controls.Button.HorizontalContentAlignment)) { Source = owner });
        return presenter;
    });
    private static Button Button(string label, bool primary = false)
    {
        var b = new Button { Content = label, Background = primary ? Brushes.White : Brushes.Black, Foreground = primary ? Brushes.Black : Ink, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(999), Padding = new Thickness(19, 11), FontSize = 12, FontWeight = FontWeight.SemiBold, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.ClipToBounds = true;
        var hoverMotion = new ScaleTransform { Transitions = new Transitions { new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseOut() }, new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(120), Easing = new CubicEaseOut() } } };
        b.RenderTransform = hoverMotion;
        b.RenderTransformOrigin = RelativePoint.Center;
        b.PointerEntered += (_, _) => { hoverMotion.ScaleX = 1.025; hoverMotion.ScaleY = 1.025; };
        b.PointerExited += (_, _) => { hoverMotion.ScaleX = 1; hoverMotion.ScaleY = 1; };
        b.Template = ButtonTemplate();
        b.PointerEntered += (_, _) => { b.Background = primary ? Brushes.White : Brush.Parse("#0A0A0A"); b.Foreground = primary ? Brushes.Black : Brushes.White; };
        b.PointerExited += (_, _) => { b.Background = primary ? Brushes.White : Brushes.Black; b.Foreground = primary ? Brushes.Black : Ink; };
        var icon = label switch { "+  New project" or "+  Install engine" => "plus-000000", "Open" => "open-000000", "Remove" => "trash-FFFFFF", _ => null };
        if (icon is not null)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var glyph = LoadIcon(icon, 14);
            var caption = Text(label.Replace("+  ", ""), 12, FontWeight.SemiBold, primary ? Brushes.Black : Ink);
            content.Children.Add(glyph);
            content.Children.Add(caption);
            if (!primary)
            {
                b.PointerEntered += (_, _) => { caption.Foreground = Brushes.White; glyph.Source = LoadIcon("trash-FFFFFF", 14).Source; };
                b.PointerExited += (_, _) => { caption.Foreground = Ink; glyph.Source = LoadIcon(icon, 14).Source; };
            }
            b.Content = content;
        }
        return b;
    }
    private static TextBox Field(string value, string watermark = "")
    {
        var field = new TextBox { Text = value, Watermark = watermark, Background = Brushes.Black, Foreground = Brushes.White, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(999), Padding = new Thickness(13, 11), MinWidth = 220 };
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled" }) field.Resources[key] = Brushes.Black;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlPlaceholderForeground" }) field.Resources[key] = Brushes.White;
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled" }) field.Resources[key] = Brushes.Transparent;
        return field;
    }
    private static StackPanel Stack(params Control[] children) { var s = new StackPanel { Spacing = 8 }; foreach (var child in children) s.Children.Add(child); return s; }
    private static Grid Row(Control left, Control right) { var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") }; g.Children.Add(left); Grid.SetColumn(right, 1); g.Children.Add(right); return g; }
    private static Grid FormRow(Control left, Control right) { left.Height = 44; right.Height = 44; var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,Auto") }; g.Children.Add(left); Grid.SetColumn(right, 2); g.Children.Add(right); return g; }
    private static Control Heading(string eyebrow, string heading, string description, Control? action = null)
    {
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(Text(eyebrow.ToUpperInvariant(), 10, FontWeight.Bold, Muted));
        content.Children.Add(Text(heading, 32, FontWeight.Bold));
        content.Children.Add(Text(description, 13, FontWeight.Normal, Muted));
        return action is null ? content : Row(content, action);
    }
    private void ShowPage(string name)
    {
        var changed = currentPage != name;
        currentPage = name;
        menu.Children.Clear();
        foreach (var item in new[] { ("Projects", "projects"), ("Installations", "engine"), ("Settings", "preferences") })
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var image = LoadIcon(item.Item2 + (name == item.Item1 ? "-000000" : "-FFFFFF"));
            label.Children.Add(image);
            TextBlock? caption = null;
            if (!sidebarCollapsed) { caption = Text(item.Item1, 13, name == item.Item1 ? FontWeight.SemiBold : FontWeight.Normal, name == item.Item1 ? Brushes.Black : Brushes.White); label.Children.Add(caption); }
            var nav = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 12), CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(0), Background = name == item.Item1 ? Brushes.White : Brushes.Black };
            nav.ClipToBounds = true;
            nav.Template = ButtonTemplate();
            nav.PointerEntered += (_, _) => { nav.Background = name == item.Item1 ? Brushes.White : Brush.Parse("#0A0A0A"); image.Source = LoadIcon(item.Item2 + (name == item.Item1 ? "-000000" : "-FFFFFF")).Source; if (caption is not null) caption.Foreground = name == item.Item1 ? Brushes.Black : Brushes.White; };
            nav.PointerExited += (_, _) => { nav.Background = name == item.Item1 ? Brushes.White : Brushes.Black; image.Source = LoadIcon(item.Item2 + (name == item.Item1 ? "-000000" : "-FFFFFF")).Source; if (caption is not null) caption.Foreground = name == item.Item1 ? Brushes.Black : Brushes.White; };
            ToolTip.SetTip(nav, item.Item1);
            nav.Click += (_, _) => ShowPage(item.Item1);
            menu.Children.Add(nav);
        }
        page.Content = name switch { "Installations" => InstallationsPage(), "Settings" => SettingsPage(), _ => ProjectsPage() };
        if (changed)
        {
            page.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(130), Easing = new CubicEaseOut() } };
            page.Opacity = 0;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => page.Opacity = 1, Avalonia.Threading.DispatcherPriority.Render);
        }
    }
    private Control Wrap(StackPanel content) => new ScrollViewer { Content = content, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private StackPanel Page() => new() { Margin = new Thickness(50, 45, 50, 50), Spacing = 24, MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Stretch };

    private Control ProjectsPage()
    {
        var p = Page();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var add = Button("Add existing"); add.Click += async (_, _) => await AddExisting();
        var create = Button("+  New project", true); create.Click += async (_, _) => await CreateProject();
        actions.Children.Add(add); actions.Children.Add(create);
        p.Children.Add(Heading("Your workspace", "Projects", "Create something new or pick up where you left off.", actions));
        p.Children.Add(Row(Text("RECENT PROJECTS", 10, FontWeight.Bold, Muted), Text($"{settings.Projects.Count} TOTAL", 10, FontWeight.Bold, Muted)));
        if (settings.Projects.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 55), Spacing = 12 };
            empty.Children.Add(LoadIcon("projects-FFFFFF", 34));
            empty.Children.Add(Text("Your next idea starts here", 18, FontWeight.Bold));
            empty.Children.Add(Text("Create a project or add one from your computer.", 12, FontWeight.Normal, Muted));
            p.Children.Add(Card(empty));
        }
        foreach (var project in settings.Projects.OrderByDescending(x => x.LastOpenedAt))
        {
            var details = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            details.Children.Add(Text(project.Name, 15, FontWeight.SemiBold));
            details.Children.Add(Text(project.Path, 11, FontWeight.Normal, Muted));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var remove = Button("Remove"); remove.Click += async (_, _) => { settings.Projects.Remove(project); await Save(); ShowPage("Projects"); };
            var open = Button("Open", true); open.Click += async (_, _) => await OpenProject(project);
            buttons.Children.Add(remove); buttons.Children.Add(open);
            p.Children.Add(Card(Row(details, buttons), 18));
        }
        return Wrap(p);
    }

    private async Task AddExisting()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add an existing project", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("Engine project") { Patterns = ["*.project"] }] });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        await AddProject(path);
    }
    private async Task AddProject(string path)
    {
        path = Path.GetFullPath(path);
        if (!settings.Projects.Any(x => WorkspaceImporter.SameProject(x.Path, path))) settings.Projects.Add(new LauncherProject { Name = Path.GetFileNameWithoutExtension(path), Path = path });
        await Save(); ShowPage("Projects");
    }
    private async Task CreateProject()
    {
        var name = Field("", "My Project");
        var location = Field(settings.ProjectsDirectory);
        var browse = Button("Browse");
        browse.Click += async (_, _) => { var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a location" }); if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) location.Text = path; };
        var body = Stack(Text("PROJECT NAME", 10, FontWeight.Bold, Muted), name, Text("LOCATION", 10, FontWeight.Bold, Muted), FormRow(location, browse));
        if (!await Dialog("New project", "Start with a clean workspace.", body, "Create project")) return;
        try
        {
            var n = (name.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(n) || n is "." or ".." || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.EndsWith('.') || n.EndsWith(' ')) throw new InvalidOperationException("Enter a valid project name.");
            var root = Path.Combine(Path.GetFullPath(location.Text ?? ""), n);
            if (Directory.Exists(root)) throw new InvalidOperationException("A folder with this name already exists.");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Scenes"));
            var path = Path.Combine(root, n + ".project");
            await File.WriteAllTextAsync(Path.Combine(root, "Scenes", "Main.scene"), "{\"version\":2,\"name\":\"Main\",\"objects\":[]}");
            await File.WriteAllTextAsync(path, "{\"SettingsVersion\":5,\"LastScene\":\"Scenes/Main.scene\"}");
            await AddProject(path);
        }
        catch (Exception ex) { await Error(ex.Message); }
    }
    private async Task OpenProject(LauncherProject project)
    {
        if (!File.Exists(project.Path)) { await Error("Project file not found. Check its location or remove it from the list."); return; }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var workspaceProjects = workspacePath is null ? null : Path.TrimEndingDirectorySeparator(Path.Combine(workspacePath, "Projects")) + Path.DirectorySeparatorChar;
        var install = settings.Installations.FirstOrDefault(x => workspaceProjects is not null && Path.GetFullPath(project.Path).StartsWith(workspaceProjects, comparison) && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(x.Path)), Path.TrimEndingDirectorySeparator(workspacePath!), comparison) && File.Exists(Path.Combine(x.Path, "Samples", "Editor", "Editor.csproj")))
            ?? settings.Installations.FirstOrDefault(x => File.Exists(Path.Combine(x.Path, "Samples", "Editor", "Editor.csproj")));
        if (install is null) { await Error("Install the engine first from the Installations page."); return; }
        try
        {
            LaunchEditor(install.Path, project.Path);
            var index = settings.Projects.IndexOf(project); settings.Projects[index] = project with { LastOpenedAt = DateTimeOffset.Now };
            await Save(); ShowPage("Projects");
        }
        catch (Exception ex) { await Error(ex.Message); }
    }
    private Control InstallationsPage()
    {
        var p = Page();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var add = Button("Add existing"); add.IsEnabled = !busy; add.Click += async (_, _) => await AddInstallation();
        var install = Button("+  Install engine", true); install.IsEnabled = !busy; install.Click += async (_, _) => await Install();
        actions.Children.Add(add); actions.Children.Add(install);
        p.Children.Add(Heading("Engine versions", "Installations", "Manage the engine that powers your projects.", actions));
        p.Children.Add(Row(Text("INSTALLED ENGINES", 10, FontWeight.Bold, Muted), Text($"{settings.Installations.Count} TOTAL", 10, FontWeight.Bold, Muted)));
        if (settings.Installations.Count == 0) p.Children.Add(Card(Stack(Text("No engine installed", 16, FontWeight.Bold), Text("Install from Git or add an existing checkout to get started.", 12, FontWeight.Normal, Muted))));
        foreach (var item in settings.Installations)
        {
            var detail = Stack(Text(EngineVersion.Read(item.Path), 15, FontWeight.SemiBold), Text(item.Path, 11, FontWeight.Normal, Muted), Text(string.IsNullOrWhiteSpace(item.RepositoryUrl) ? "Local" : item.RepositoryUrl, 11, FontWeight.Normal, Muted));
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var remove = Button("Remove"); remove.IsEnabled = !busy; remove.Click += async (_, _) => { settings.Installations.Remove(item); await Save(); ShowPage("Installations"); };
            var build = Button("Build"); build.IsEnabled = !busy; build.Click += async (_, _) => await RunOperation(async output => { output("@stage:Building engine"); await new EngineService().BuildAsync(item.Path, output); });
            var update = Button("Update", true); update.IsEnabled = !busy; update.Click += async (_, _) => await RunOperation(async output => { var service = new EngineService(); output("@stage:Updating engine"); await service.UpdateAsync(item.Path, output); output("@stage:Building engine"); await service.BuildAsync(item.Path, output); });
            controls.Children.Add(remove); controls.Children.Add(build); controls.Children.Add(update);
            p.Children.Add(Card(Row(detail, controls), 18));
        }
        if (!string.IsNullOrEmpty(activity))
        {
            activityLabel = Text(activity, 13, FontWeight.SemiBold);
            activityBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = activityProgress ?? 0, IsIndeterminate = busy && activityProgress is null, Height = 6, Foreground = Brushes.White, Background = Brushes.Black, CornerRadius = new CornerRadius(999), IsVisible = busy || activityProgress is not null };
            p.Children.Add(Card(Stack(Text("ACTIVITY", 10, FontWeight.Bold, Muted), activityLabel, activityBar)));
        }
        return Wrap(p);
    }
    private async Task AddInstallation()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select an engine checkout" });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } path) return;
        try
        {
            new EngineService().ValidateRepository(path);
            if (!settings.Installations.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) settings.Installations.Add(new EngineInstallation { Version = EngineVersion.Read(path), Path = path, InstalledAt = DateTimeOffset.Now });
            await Save(); ShowPage("Installations");
        }
        catch (Exception ex) { await Error(ex.Message); }
    }
    private async Task Install()
    {
        var url = Field(settings.RepositoryUrl);
        var branch = Field(settings.DefaultBranch);
        var folder = Field(Path.Combine(settings.InstallationsDirectory, "Engine"));
        var browse = Button("Browse");
        browse.Click += async (_, _) => { var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose installation parent folder" }); if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } path) folder.Text = Path.Combine(path, "Engine"); };
        var body = Stack(Text("GIT REPOSITORY", 10, FontWeight.Bold, Muted), url, Text("BRANCH", 10, FontWeight.Bold, Muted), branch, Text("INSTALLATION PATH", 10, FontWeight.Bold, Muted), FormRow(folder, browse));
        if (!await Dialog("Install engine", "Clone the repository and build the editor.", body, "Install engine")) return;
        var destination = folder.Text ?? "";
        var repository = url.Text ?? "";
        var selectedBranch = branch.Text ?? "";
        await RunOperation(async output => {
            var service = new EngineService();
            output("@stage:Downloading engine");
            await service.CloneAsync(repository, destination, selectedBranch, output);
            var installation = new EngineInstallation { Version = EngineVersion.Read(destination), Path = Path.GetFullPath(destination), RepositoryUrl = repository, Branch = selectedBranch, InstalledAt = DateTimeOffset.Now };
            settings.Installations.Add(installation);
            await Save();
            output("@stage:Building engine");
            await service.BuildAsync(destination, output);
        });
    }
    private async Task RunOperation(Func<Action<string>, Task> operation)
    {
        if (busy) return;
        busy = true; log = ""; activity = "Starting…"; activityProgress = null; ShowPage("Installations");
        void ApplyOutput(string line) {
            if (!busy) return;
            if (line.StartsWith("@stage:")) { activity = line[7..]; activityProgress = null; }
            else {
                log = (log + "\n" + line); if (log.Length > 10000) log = log[^10000..];
                var match = System.Text.RegularExpressions.Regex.Match(line, @"(Receiving objects|Resolving deltas|Updating files):\s*(\d{1,3})%");
                if (match.Success && activity.StartsWith("Downloading engine")) { activityProgress = double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture); activity = "Downloading engine · " + match.Groups[1].Value + " · " + activityProgress + "%"; }
            }
            if (activityLabel is not null) activityLabel.Text = activity;
            if (activityBar is not null) { activityBar.IsIndeterminate = activityProgress is null; if (activityProgress is { } value) activityBar.Value = value; }
        }
        void Output(string line) { if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) ApplyOutput(line); else Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyOutput(line)); }
        try { await operation(Output); activity = "Completed successfully"; activityProgress = 100; }
        catch (Exception ex) { var detail = log.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(x => x.Contains("fatal:", StringComparison.OrdinalIgnoreCase) || x.Contains("error", StringComparison.OrdinalIgnoreCase)); activity = "Failed: " + (detail?.Trim() ?? ex.Message); activityProgress = null; }
        finally { busy = false; if (currentPage == "Installations") ShowPage("Installations"); }
    }
    private void LaunchEditor(string enginePath, string projectPath) => new EngineService().LaunchEditor(enginePath, projectPath, settings.DefaultBackend);

    private Control SettingsPage()
    {
        var p = Page();
        p.Children.Add(Heading("Preferences", "Settings", "Make the launcher feel like yours."));
        var projects = Field(settings.ProjectsDirectory);
        var installs = Field(settings.InstallationsDirectory);
        var repository = Field(settings.RepositoryUrl);
        var branch = Field(settings.DefaultBranch);
        var backend = new ComboBox { ItemsSource = new[] { "DirectX 12", "Vulkan", "DirectX 11" }, SelectedItem = settings.DefaultBackend switch { "vulkan" => "Vulkan", "dx11" => "DirectX 11", _ => "DirectX 12" }, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Black, Foreground = Brushes.White, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(999), Padding = new Thickness(13, 11) };
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(Text("DEFAULT LOCATIONS", 10, FontWeight.Bold, Muted));
        form.Children.Add(Text("Projects", 13, FontWeight.SemiBold)); form.Children.Add(projects);
        form.Children.Add(Text("Engine installations", 13, FontWeight.SemiBold)); form.Children.Add(installs);
        form.Children.Add(Text("DEFAULT REPOSITORY", 10, FontWeight.Bold, Muted));
        form.Children.Add(Text("Repository URL", 13, FontWeight.SemiBold)); form.Children.Add(repository);
        form.Children.Add(Text("Branch", 13, FontWeight.SemiBold)); form.Children.Add(branch);
        form.Children.Add(Text("DEFAULT BACKEND", 10, FontWeight.Bold, Muted));
        form.Children.Add(Text("Graphics API", 13, FontWeight.SemiBold)); form.Children.Add(backend);
        var save = Button("Save changes", true); save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Click += async (_, _) => {
            try {
                if (string.IsNullOrWhiteSpace(projects.Text) || string.IsNullOrWhiteSpace(installs.Text) || string.IsNullOrWhiteSpace(repository.Text) || string.IsNullOrWhiteSpace(branch.Text)) throw new InvalidOperationException("All settings are required.");
                settings = settings with { ProjectsDirectory = Path.GetFullPath(projects.Text), InstallationsDirectory = Path.GetFullPath(installs.Text), RepositoryUrl = repository.Text.Trim(), DefaultBranch = branch.Text.Trim(), DefaultBackend = backend.SelectedItem switch { "Vulkan" => "vulkan", "DirectX 11" => "dx11", _ => "dx12" } };
                await Save(); save.Content = "Saved ✓";
            } catch (Exception ex) { await Error(ex.Message); }
        };
        form.Children.Add(save); p.Children.Add(Card(form, 24));
        return Wrap(p);
    }
    private async Task<bool> Dialog(string title, string description, Control content, string confirm)
    {
        var completion = new TaskCompletionSource<bool>();
        var dim = new Grid { Background = Brush.Parse("#66000000") };
        shell.Effect = new BlurEffect { Radius = 10 };
        var body = new StackPanel { Spacing = 18, Width = 460, MaxWidth = 460 };
        body.Children.Add(Heading("Engine launcher", title, description));
        body.Children.Add(content);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        var cancel = Button("Cancel");
        var ok = Button(confirm, true);
        dim.Opacity = 0;
        dim.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() } };
        var modalMotion = new ScaleTransform { ScaleX = 0.96, ScaleY = 0.96, Transitions = new Transitions { new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() }, new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() } } };
        async void Close(bool result) { dim.IsHitTestVisible = false; dim.Opacity = 0; modalMotion.ScaleX = 0.96; modalMotion.ScaleY = 0.96; await Task.Delay(160); overlayRoot.Children.Remove(dim); shell.Effect = null; completion.TrySetResult(result); }
        cancel.Click += (_, _) => Close(false);
        ok.Click += (_, _) => Close(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        body.Children.Add(buttons);
        var panel = new Border { Child = body, Background = Brush.Parse("#0A0A0A"), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(30), Padding = new Thickness(30), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 540, RenderTransform = modalMotion, RenderTransformOrigin = RelativePoint.Center };
        dim.Children.Add(panel);
        overlayRoot.Children.Add(dim);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { dim.Opacity = 1; modalMotion.ScaleX = 1; modalMotion.ScaleY = 1; }, Avalonia.Threading.DispatcherPriority.Render);
        return await completion.Task;
    }
    private async Task Error(string message) => await Dialog("Something went wrong", message, new Border(), "OK");
}
