using Engine.Core;
﻿using System.Diagnostics;
using Engine.Editor.Build;
using Engine.Editor.Documents;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.RHI;
using Engine.Scene;
using ImGuiNET;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector4 = System.Numerics.Vector4;

namespace Engine.Editor.Panels;

public sealed class ToolbarPanel
{
    private const float IconSize = 11f;
    private static readonly NumericsVector4 Transparent = new(0f, 0f, 0f, 0f);

    private readonly EditorContext _context;
    private readonly PlayModeController? _playMode;
    private readonly Func<string, IntPtr>? _icons;
    private readonly Action<string>? _openProject;
    private string _pathBuffer = string.Empty;
    private bool _showOpenProject;
    private bool _showSaveAs;
    private bool _showAbout;
    private string? _error;

    public ToolbarPanel(EditorContext context, PlayModeController? playMode = null, Func<string, IntPtr>? icons = null, Action<string>? openProject = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _playMode = playMode;
        _icons = icons;
        _openProject = openProject;
    }

    public bool BuildSettingsOpen
    {
        get => _showBuildSettings;
        set => _showBuildSettings = value;
    }

    public void Draw(Action? drawAdditionalMenus = null)
    {
        SceneDocument document = _context.Document;
        if (ImGui.BeginMainMenuBar())
        {
            if (ImGui.BeginMenu("File"))
            {
                if (ImGui.MenuItem("New Scene", "Ctrl+N"))
                    Try(() => document.New());
                if (document.IsEditingPrefab && ImGui.MenuItem("Return to Scene"))
                    Try(document.ClosePrefab);
                if (ImGui.MenuItem("Open Project...", "Ctrl+O"))
                    OpenProjectDialog();
                ImGui.Separator();
                if (ImGui.MenuItem("Save", "Ctrl+S"))
                {
                    if (_context.SelectedEditorObject is null && document.Path is null)
                        OpenPathDialog(saveAs: true);
                    else
                        Try(_context.SaveActive);
                }
                if (ImGui.MenuItem("Save All"))
                {
                    if (Try(_context.SaveAll) == false && document.IsDirty && document.Path is null)
                        OpenPathDialog(saveAs: true);
                }
                if (ImGui.MenuItem("Save Scene As...", "Ctrl+Shift+S", false, !document.IsEditingPrefab))
                    OpenPathDialog(saveAs: true);
                ImGui.Separator();
                if (ImGui.MenuItem("Build Settings..."))
                    _showBuildSettings = true;
                if (ImGui.MenuItem("Build Game", !_buildRunning))
                    RunBuild();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Edit"))
            {
                if (ImGui.MenuItem(_context.History.UndoName is { } undo ? $"Undo {undo}" : "Undo", "Ctrl+Z", false, _context.History.CanUndo))
                    _context.Undo();
                if (ImGui.MenuItem(_context.History.RedoName is { } redo ? $"Redo {redo}" : "Redo", "Ctrl+Y", false, _context.History.CanRedo))
                    _context.Redo();
                ImGui.Separator();
                if (ImGui.MenuItem("Duplicate", "Ctrl+D", false, _context.CanEditSceneSelection && document.SelectedObject is not null))
                    _context.Hierarchy.Duplicate(document.SelectedObject);
                if (ImGui.MenuItem("Delete", "Delete", false, _context.CanEditSceneSelection && document.SelectedObject is not null))
                    _context.Hierarchy.Delete(document.SelectedObject);
                ImGui.EndMenu();
            }
            drawAdditionalMenus?.Invoke();
            if (ImGui.BeginMenu("Help"))
            {
                if (ImGui.MenuItem("About Editor"))
                    _showAbout = true;
                ImGui.EndMenu();
            }
            DrawPlayControls();
            ImGui.EndMainMenuBar();
        }
        DrawPathDialog();
        DrawOpenProjectDialog();
        DrawBuildSettingsWindow();
        if (_showAbout)
        {
            _showAbout = false;
            ImGui.OpenPopup("About Editor");
        }
        if (ImGui.BeginPopupModal("About Editor", ImGuiWindowFlags.AlwaysAutoResize))
        {
            IntPtr logoTexture = _icons?.Invoke("logo") ?? IntPtr.Zero;
            if (logoTexture != IntPtr.Zero)
                ImGui.Image(logoTexture, new NumericsVector2(64f, 64f));
            else
                ImGui.TextUnformatted("ENGINE");
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted($"{EngineInfo.EngineName} Editor");
            ImGui.TextDisabled("Real-time 3D game engine and editor");
            ImGui.EndGroup();
            ImGui.Separator();
            ImGui.TextUnformatted($"Version: {EngineInfo.EngineVersion}");
            ImGui.TextDisabled(EngineInfo.RuntimeDescription);
            ImGui.TextDisabled(EngineInfo.OperatingSystem);
            ImGui.TextDisabled($"{(EngineInfo.Is64BitProcess ? "64-bit" : "32-bit")} process");
            if (ImGui.Button("Close"))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    public void RequestOpen() => OpenProjectDialog();

    public void RequestNewScene() => Try(() => _context.Document.New());

    public void RequestSaveAs()
    {
        if (!_context.Document.IsEditingPrefab)
            OpenPathDialog(saveAs: true);
    }

    private void DrawPlayControls()
    {
        if (_playMode is null)
            return;
        EditorPlayState state = _playMode.State;
        float frameHeight = ImGui.GetFrameHeight();
        float totalWidth = frameHeight * 3f + ImGui.GetStyle().ItemSpacing.X * 2f;
        NumericsVector2 origin = ImGui.GetWindowPos();
        ImGui.SetCursorScreenPos(new NumericsVector2(
            MathF.Max(ImGui.GetCursorScreenPos().X, origin.X + ImGui.GetWindowWidth() - totalWidth - ImGui.GetStyle().FramePadding.X),
            origin.Y + (ImGui.GetWindowHeight() - frameHeight) * 0.5f));

        bool playing = state != EditorPlayState.Stopped;
        if (DrawIconButton(playing ? "stop" : "play", "##PlayStop",
                playing ? EditorTheme.Error : EditorTheme.Success))
            _playMode.TogglePlay();
        DrawIconButtonTooltip(playing ? "Stop (Ctrl+P)" : "Play (Ctrl+P)");
        ImGui.SameLine();

        if (DrawIconButton(state == EditorPlayState.Paused ? "play" : "pause",
                "##PauseResume",
                state == EditorPlayState.Playing ? EditorTheme.Warning : EditorTheme.MutedText,
                enabled: state != EditorPlayState.Stopped))
        {
            if (state == EditorPlayState.Playing)
                _playMode.Pause();
            else if (state == EditorPlayState.Paused)
                _playMode.Resume();
        }
        DrawIconButtonTooltip(state == EditorPlayState.Paused ? "Resume (Ctrl+Shift+P)" : "Pause (Ctrl+Shift+P)");
        ImGui.SameLine();

        if (DrawIconButton("step", "##Step", EditorTheme.MutedText, enabled: state == EditorPlayState.Paused))
            _playMode.Step();
        DrawIconButtonTooltip("Step One Frame (F10)");
    }

    private bool DrawIconButton(string icon, string id, NumericsVector4 tint, bool enabled = true)
    {
        if (!enabled)
            ImGui.BeginDisabled();
        IntPtr texture = _icons?.Invoke(icon) ?? IntPtr.Zero;
        ImGui.PushStyleColor(ImGuiCol.Button, Transparent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new NumericsVector4(1f, 1f, 1f, 0.08f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new NumericsVector4(1f, 1f, 1f, 0.16f));
        bool clicked = ImGui.Button(id, new NumericsVector2(ImGui.GetFrameHeight()));
        ImGui.PopStyleColor(3);
        if (texture != IntPtr.Zero)
            EditorIcons.DrawCentered(ImGui.GetWindowDrawList(), texture, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), IconSize, ImGui.GetColorU32(tint));
        if (!enabled)
            ImGui.EndDisabled();
        return clicked && enabled;
    }

    private static void DrawIconButtonTooltip(string tooltip)
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
    }

    private void OpenPathDialog(bool saveAs)
    {
        _pathBuffer = _context.Document.Path
            ?? Path.Combine(_context.AssetsRoot, "Scenes", "Untitled.scene");
        _showSaveAs = saveAs;
        _error = null;
    }

    private void OpenProjectDialog()
    {
        _pathBuffer = FindProjectFile(_context.AssetsRoot) ?? ProjectFilePath.Default(_context.AssetsRoot);
        _showOpenProject = true;
        _error = null;
    }

    private static string? FindProjectFile(string directory)
    {
        string? current = directory;
        for (int depth = 0; depth < 3 && current is not null; depth++)
        {
            try
            {
                string match = ProjectFilePath.Resolve(current);
                if (File.Exists(match))
                    return match;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        return null;
    }

    private void DrawOpenProjectDialog()
    {
        if (_showOpenProject)
            ImGui.OpenPopup("Open Project");
        bool visible = true;
        if (!ImGui.BeginPopupModal("Open Project", ref visible, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        _showOpenProject = false;
        ImGui.TextWrapped("Select a .project file to switch the editor to that project.");
        ImGui.Separator();
        ImGui.SetNextItemWidth(460f);
        ImGui.InputText("##ProjectPath", ref _pathBuffer, 2048);
        if (_error is not null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Error);
            ImGui.TextWrapped(_error);
            ImGui.PopStyleColor();
        }
        if (ImGui.Button("Open"))
        {
            string candidate = _pathBuffer.Trim();
            if (!File.Exists(candidate))
                _error = $"File not found: {candidate}";
            else if (!candidate.EndsWith(".project", StringComparison.OrdinalIgnoreCase))
                _error = "Please choose a .project file.";
            else
            {
                string resolved = Path.GetFullPath(candidate);
                _openProject?.Invoke(resolved);
                visible = false;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            visible = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void DrawPathDialog()
    {
        if (_showSaveAs)
            ImGui.OpenPopup("Save Scene As");
        DrawDialog("Save Scene As", ref _showSaveAs, "Save", path => _context.Document.SaveAs(path));
    }

    private void DrawDialog(string title, ref bool requested, string actionLabel, Action<string> action)
    {
        bool visible = true;
        if (!ImGui.BeginPopupModal(title, ref visible, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        requested = false;
        ImGui.SetNextItemWidth(420f);
        ImGui.InputText("Path", ref _pathBuffer, 2048);
        if (_error is not null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Error);
            ImGui.TextWrapped(_error);
            ImGui.PopStyleColor();
        }
        if (ImGui.Button(actionLabel))
        {
            if (Try(() => action(_pathBuffer)))
            {
                visible = false;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            visible = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private bool _showBuildSettings;
    private volatile bool _buildRunning;
    private volatile BuildProgress _buildProgress = new(0, "Ready");
    private sealed record BuildProgress(int CompletedSteps, string Stage);
    private BuildRunner? _runner;
    private ProjectSettings? _projectSettings;
    private string? _projectSettingsPath;
    private string? _engineRoot;
    private string _productName = "Game";
    private string _version = "1.0.0";
    private int _platformIndex;
    private int _modeIndex;
    private int _configurationIndex;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _buildLog = new();
    private BuildReport? _lastReport;
    private string? _buildError;
    private static readonly string[] Platforms = ["win-x64", "linux-x64", "osx-arm64"];

    private GraphicsBackend _editorBackend = GraphicsBackend.Null;
    private int _targetRhiIndex;

    public void ConfigureBuild(ProjectSettings? projectSettings, string? projectSettingsPath, string? engineRoot, GraphicsBackend editorBackend = GraphicsBackend.Null)
    {
        _projectSettings = projectSettings;
        _projectSettingsPath = projectSettingsPath;
        _engineRoot = engineRoot;
        _editorBackend = editorBackend;
        if (projectSettings is null || _productNameLoaded)
            return;
        _productNameLoaded = true;
        EngineBuildProfile profile = projectSettings.Build;
        _productName = string.IsNullOrWhiteSpace(profile.ProductName) ? "Game" : profile.ProductName;
        _version = string.IsNullOrWhiteSpace(profile.Version) ? "1.0.0" : profile.Version;
        _platformIndex = Math.Clamp(Array.IndexOf(Platforms, profile.Platform), 0, Platforms.Length - 1);
        _modeIndex = profile.Mode.Equals("Managed", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _configurationIndex = profile.Configuration.Equals("Release", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _targetRhiIndex = ResolveTargetRhiIndex(profile.TargetRhi);
    }

    private List<string> TargetRhiOptions()
    {
        List<string> options = ["auto (editor device)"];
        foreach (IRhiFactory factory in RhiBackendRegistry.Factories)
        {
            if (factory.Backend == GraphicsBackend.Null)
                continue;
            string name = RhiBackendRegistry.NameOf(factory.Backend);
            if (!options.Contains(name, StringComparer.OrdinalIgnoreCase))
                options.Add(name);
        }
        return options;
    }

    private int ResolveTargetRhiIndex(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return 0;
        int index = TargetRhiOptions().FindIndex(option => option.Equals(target.Trim(), StringComparison.OrdinalIgnoreCase));
        return index < 0 ? 0 : index;
    }

    private string SelectedTargetRhi()
    {
        List<string> options = TargetRhiOptions();
        int index = Math.Clamp(_targetRhiIndex, 0, options.Count - 1);
        string selected = options[index];
        return selected.StartsWith("auto", StringComparison.OrdinalIgnoreCase) ? string.Empty : selected;
    }

    private bool _productNameLoaded;

    private EngineBuildProfile Profile => new()
    {
        ProductName = _productName.Trim(),
        Version = _version.Trim(),
        Platform = Platforms[_platformIndex],
        Mode = _modeIndex == 1 ? "Managed" : "Aot",
        Scenes = _projectSettings?.Build.Scenes ?? [],
        StartupScene = _projectSettings?.Build.StartupScene ?? string.Empty,
        Configuration = _configurationIndex == 1 ? "Release" : "Debug",
        OutputDirectory = _projectSettings?.Build.OutputDirectory ?? "Builds",
        ApplicationIcon = _projectSettings?.Build.ApplicationIcon ?? string.Empty,
        TargetRhi = SelectedTargetRhi(),
        ShaderTargets = _projectSettings?.Build.ShaderTargets ?? [],
        PackKey = _projectSettings?.Build.PackKey ?? string.Empty,
    };

    private void RunBuild()
    {
        if (_buildRunning || _projectSettings is null)
            return;
        _buildError = null;
        _lastReport = null;
        _buildLog.Clear();
        _buildProgress = new(0, "Validating");
        _buildRunning = true;
        SyncStartupScene(_projectSettings.Build);
        _projectSettings.Build.ProductName = _productName.Trim();
        _projectSettings.Build.Version = _version.Trim();
        _projectSettings.Build.Platform = Platforms[_platformIndex];
        _projectSettings.Build.Mode = _modeIndex == 1 ? "Managed" : "Aot";
        _projectSettings.Build.Configuration = _configurationIndex == 1 ? "Release" : "Debug";
        _projectSettings.Build.TargetRhi = SelectedTargetRhi();
        try
        {
            _projectSettings.Save(_projectSettingsPath!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _buildLog.Enqueue($"warning: could not save build settings: {exception.Message}");
        }
        EngineBuildProfile buildProfile = Profile;
        BuildRequest request = new()
        {
            ProjectRoot = _context.AssetsRoot,
            EngineRoot = string.IsNullOrWhiteSpace(_engineRoot) ? FindEngineRoot(_context.AssetsRoot) ?? _context.AssetsRoot : _engineRoot!,
            Profile = buildProfile,
            EditorBackend = _editorBackend,
            Log = line => _buildLog.Enqueue(line),
            Progress = (completedSteps, stage) => _buildProgress = new(completedSteps, stage),
        };
        _runner = new BuildRunner(request);
        Task.Run(() =>
        {
            try
            {
                BuildReport report = _runner.Run();
                _lastReport = report;
                if (!report.Success)
                    _buildError = report.Errors.FirstOrDefault();
            }
            catch (Exception exception)
            {
                _buildError = exception.Message;
                _buildLog.Enqueue($"error: {exception.Message}");
            }
            finally
            {
                PersistPackKey(buildProfile);
                _buildRunning = false;
            }
        });
    }

    private void PersistPackKey(EngineBuildProfile buildProfile)
    {
        if (_projectSettings is null || string.IsNullOrWhiteSpace(buildProfile.PackKey))
            return;
        if (buildProfile.PackKey.Equals(_projectSettings.Build.PackKey, StringComparison.Ordinal))
            return;
        _projectSettings.Build.PackKey = buildProfile.PackKey;
        try
        {
            _projectSettings.Save(_projectSettingsPath!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _buildLog.Enqueue($"warning: could not persist the project pack key: {exception.Message}");
        }
    }

    private static string? FindEngineRoot(string directory)
    {
        string? current = directory;
        for (int depth = 0; depth < 8 && current is not null; depth++)
        {
            if (File.Exists(Path.Combine(current, "Engine.sln")))
                return current;
            current = Path.GetDirectoryName(current);
        }
        return null;
    }

    private void DrawBuildSettingsWindow()
    {
        if (!_showBuildSettings)
            return;
        ImGui.SetNextWindowSize(new NumericsVector2(720f, 700f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Build Settings", ref _showBuildSettings))
        {
            float footerHeight = ImGui.GetFrameHeightWithSpacing() * 2f + ImGui.GetStyle().ItemSpacing.Y;
            if (ImGui.BeginTabBar("build_settings_tabs"))
            {
                if (ImGui.BeginTabItem("Settings"))
                {
                    ImGui.BeginChild("build_settings_content", new NumericsVector2(0f, -footerHeight), ImGuiChildFlags.None);
                    float labelWidth = Math.Min(115f, Math.Max(70f, ImGui.GetContentRegionAvail().X * 0.35f));
                    ImGui.SeparatorText("Product");
                    if (ImGui.BeginTable("product_fields", 2, ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted("Product Name");
                        ImGui.TableSetColumnIndex(1);
                        ImGui.SetNextItemWidth(-1f);
                        ImGui.InputText("##ProductName", ref _productName, 128);
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(0);
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextUnformatted("Version");
                        ImGui.TableSetColumnIndex(1);
                        ImGui.SetNextItemWidth(-1f);
                        ImGui.InputText("##Version", ref _version, 32);
                        ImGui.EndTable();
                    }
                    ImGui.Spacing();
                    ImGui.SeparatorText("Target");
                    List<string> targets = TargetRhiOptions();
                    string[] targetArray = [.. targets];
                    if (ImGui.BeginTable("target_fields", 2, ImGuiTableFlags.SizingStretchProp))
                    {
                        ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
                        DrawBuildCombo("Platform", ref _platformIndex, Platforms);
                        DrawBuildCombo("Mode", ref _modeIndex, BuildModes);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(_modeIndex == 0
                                ? "Native AOT compiles scripts into the executable."
                                : "Managed bundles the .NET runtime and compiled script assembly.");
                        DrawBuildCombo("Configuration", ref _configurationIndex, BuildConfigurations);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip(_configurationIndex == 0
                                ? "Debug includes a build report for launcher tooling."
                                : "Release contains the distributable without auxiliary files.");
                        if (DrawBuildCombo("Target RHI", ref _targetRhiIndex, targetArray) && _projectSettings is not null)
                            _projectSettings.Build.TargetRhi = SelectedTargetRhi();
                        if (ImGui.IsItemHovered())
                        {
                            string editorName = _editorBackend is GraphicsBackend.Null ? "unknown" : RhiBackendRegistry.NameOf(_editorBackend);
                            ImGui.SetTooltip(_targetRhiIndex == 0
                                ? $"Player backend: editor device ({editorName}). All shader targets are included."
                                : $"Player backend: {targets[Math.Clamp(_targetRhiIndex, 0, targets.Count - 1)]}. All shader targets are included.");
                        }
                        ImGui.EndTable();
                    }

                    EngineBuildProfile current = _projectSettings?.Build ?? new EngineBuildProfile();
                    ImGui.SeparatorText("Application Icon");
                    ImGui.TextDisabled("Drop a texture from Project (Windows builds).");
                    AssetDragPayload? iconDrop = AssetDropField.Draw("ApplicationIcon", current.ApplicationIcon, AssetKind.Texture);
                    if (iconDrop is { } iconPayload)
                        SaveApplicationIcon(iconPayload.RelativePath);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(string.IsNullOrWhiteSpace(current.ApplicationIcon)
                            ? "Drop a texture from the Project window."
                            : current.ApplicationIcon);
                    ImGui.BeginDisabled(string.IsNullOrWhiteSpace(current.ApplicationIcon));
                    if (ImGui.SmallButton("Clear Icon"))
                        SaveApplicationIcon(string.Empty);
                    ImGui.EndDisabled();
                    ImGui.SeparatorText("Scenes In Build");
                    ImGui.TextDisabled("Drag scenes from the Project window. The top scene is the startup scene.");
                    List<string> scenes = current.Scenes;
                    float listHeight = Math.Clamp(ImGui.GetFrameHeightWithSpacing() * (scenes.Count + 1), ImGui.GetFrameHeightWithSpacing() * 3f, ImGui.GetFrameHeightWithSpacing() * 8f);
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, new NumericsVector4(0f, 0f, 0f, 0f));
                    ImGui.BeginChild("scenes_in_build", new NumericsVector2(0f, listHeight), ImGuiChildFlags.None);
                    ImGui.PopStyleColor();
                    for (int i = 0; i < scenes.Count; i++)
                    {
                        string scene = scenes[i];
                        ImGui.PushID(i);
                        if (i == 0)
                        {
                            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Text);
                            ImGui.TextUnformatted("Startup");
                            ImGui.PopStyleColor();
                            ImGui.SameLine();
                        }
                        bool rowSelected = false;
                        float removeWidth = ImGui.CalcTextSize("X").X + ImGui.GetStyle().FramePadding.X * 2f;
                        float sceneWidth = Math.Max(1f, ImGui.GetContentRegionAvail().X - removeWidth - ImGui.GetStyle().ItemSpacing.X);
                        if (ImGui.Selectable(scene, ref rowSelected, ImGuiSelectableFlags.AllowOverlap, new NumericsVector2(sceneWidth, 0f)))
                        {
                        }
                        if (ImGui.BeginDragDropSource())
                        {
                            ImGuiDragPayloads.SetSceneOrder(i);
                            ImGui.TextUnformatted(scene);
                            ImGui.EndDragDropSource();
                        }
                        if (ImGui.BeginDragDropTarget())
                        {
                            int? reorderFrom = ImGuiDragPayloads.AcceptSceneOrder();
                            if (reorderFrom.HasValue && reorderFrom.Value != i)
                            {
                                string moved = scenes[reorderFrom.Value];
                                scenes.RemoveAt(reorderFrom.Value);
                                scenes.Insert(i, moved);
                            }
                            AssetDragPayload? dropped = ImGuiDragPayloads.AcceptAsset();
                            if (dropped is { Kind: AssetKind.Scene, RelativePath: var rowPath })
                            {
                                scenes.RemoveAll(value => value.Equals(rowPath, StringComparison.OrdinalIgnoreCase));
                                int insertAt = Math.Clamp(i, 0, scenes.Count);
                                scenes.Insert(insertAt, rowPath);
                            }
                            ImGui.EndDragDropTarget();
                        }
                        ImGui.SameLine();
                        if (ImGui.SmallButton("X##remove"))
                        {
                            scenes.RemoveAt(i);
                            ImGui.PopID();
                            ImGui.EndChild();
                            SyncStartupScene(current);
                            goto buildSection;
                        }
                        ImGui.PopID();
                    }
                    NumericsVector2 dropPosition = ImGui.GetCursorScreenPos();
                    NumericsVector2 dropSize = ImGui.GetContentRegionAvail();
                    dropSize.X = Math.Max(1f, dropSize.X);
                    dropSize.Y = Math.Max(ImGui.GetFrameHeight(), dropSize.Y);
                    ImGui.InvisibleButton("##SceneDropArea", dropSize);
                    if (scenes.Count == 0)
                        ImGui.GetWindowDrawList().AddText(dropPosition, ImGui.GetColorU32(ImGuiCol.TextDisabled), "Drop .scene files here");
                    if (ImGui.BeginDragDropTarget())
                    {
                        AssetDragPayload? dropped = ImGuiDragPayloads.AcceptAsset();
                        if (dropped is { Kind: AssetKind.Scene, RelativePath: var droppedPath })
                        {
                            if (!scenes.Any(value => value.Equals(droppedPath, StringComparison.OrdinalIgnoreCase)))
                                scenes.Add(droppedPath);
                        }
                        ImGui.EndDragDropTarget();
                    }
                    ImGui.EndChild();
                    SyncStartupScene(current);
            buildSection:
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Build Output"))
                {
                    ImGui.BeginChild("build_output_content", new NumericsVector2(0f, -footerHeight), ImGuiChildFlags.None);
                    DrawBuildOutput();
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
            ImGui.Separator();
            ImGui.BeginDisabled(_buildRunning || _projectSettings is null);
            if (ImGui.Button(_buildRunning ? "Building..." : "Build", new NumericsVector2(120f, 0f)))
                RunBuild();
            ImGui.EndDisabled();
            ImGui.SameLine();
            string? output = _lastReport?.OutputDirectory;
            ImGui.BeginDisabled(output is null || !Directory.Exists(output));
            if (ImGui.Button("Open Folder") && output is not null)
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{output}\"") { UseShellExecute = true });
            ImGui.EndDisabled();
            bool running = _buildRunning;
            BuildProgress progress = _buildProgress;
            string progressText = running ? $"{progress.CompletedSteps}/{BuildRunner.ProgressStepCount} · {progress.Stage}"
                : _lastReport?.Success is true ? "Build complete"
                : _buildError is not null || _lastReport?.Success is false ? "Build failed" : "Ready";
            ImGui.SameLine();
            ImGui.ProgressBar((float)progress.CompletedSteps / BuildRunner.ProgressStepCount, new NumericsVector2(-1f, 0f), progressText);
            if (_buildError is not null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Error);
                ImGui.TextWrapped($"Build failed: {_buildError}");
                ImGui.PopStyleColor();
            }
        }
        ImGui.End();
    }

    private void SaveApplicationIcon(string path)
    {
        if (_projectSettings is null || string.IsNullOrWhiteSpace(_projectSettingsPath))
        {
            _context.Error = "Could not save the application icon: project settings are unavailable.";
            return;
        }
        string previous = _projectSettings.Build.ApplicationIcon;
        if (previous == path)
            return;
        _projectSettings.Build.ApplicationIcon = path;
        try
        {
            _projectSettings.Save(_projectSettingsPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _projectSettings.Build.ApplicationIcon = previous;
            _context.Error = $"Could not save the application icon: {exception.Message}";
        }
    }

    private static bool DrawBuildCombo(string label, ref int index, string[] options)
    {
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.TableSetColumnIndex(1);
        ImGui.SetNextItemWidth(-1f);
        return ImGui.Combo($"##{label}", ref index, options, options.Length);
    }

    private void DrawBuildOutput()
    {
        if (_lastReport is { } report)
        {
            ImGui.Text($"Last build: {report.Success} in {report.Duration.TotalSeconds:F1}s, {report.FileCount} files, {report.TotalBytes / (1024.0 * 1024.0):F1} MB");
            if (report.Warnings.Count > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Warning);
                ImGui.TextWrapped(string.Join("\n", report.Warnings.Take(8)));
                ImGui.PopStyleColor();
            }
        }
        string[] buildLog = _buildLog.ToArray();
        if (buildLog.Length == 0)
            ImGui.TextDisabled("Build output will appear here.");
        else
        {
            ImGui.SeparatorText("Build Log");
            ImGui.PushStyleColor(ImGuiCol.ChildBg, new NumericsVector4(0f, 0f, 0f, 0f));
            ImGui.BeginChild("build_log", new NumericsVector2(0f, 0f), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar);
            ImGui.PopStyleColor();
            foreach (string line in buildLog.TakeLast(200))
                ImGui.TextUnformatted(line);
            if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 4f)
                ImGui.SetScrollHereY(1f);
            ImGui.EndChild();
        }
    }

    private static void SyncStartupScene(EngineBuildProfile profile)
    {
        profile.StartupScene = profile.Scenes.Count > 0 ? profile.Scenes[0] : string.Empty;
    }

    private static readonly string[] BuildModes = ["Native AOT", "Managed"];
    private static readonly string[] BuildConfigurations = ["Debug", "Release"];

    private bool Try(Action action)
    {
        try
        {
            action();
            _error = null;
            return true;
        }
        catch (Exception exception)
        {
            _error = exception.Message;
            _context.Error = exception.Message;
            return false;
        }
    }

    private static string UndoLabel(SceneDocument document) =>
        document.History.UndoName is { } name ? $"Undo {name}" : "Undo";

    private static string RedoLabel(SceneDocument document) =>
        document.History.RedoName is { } name ? $"Redo {name}" : "Redo";
}
