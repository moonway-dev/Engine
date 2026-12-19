using Engine.Animation;
using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using Engine.Core;
using Engine.Editor.Input;
using Engine.Editor.Commands;
using Engine.Editor.DragDrop;
using Engine.Editor.Models;
using Engine.Editor.Mcp;
using Engine.Editor.Panels;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;

namespace Engine.Editor;

public sealed class EditorOverlay : IDisposable
{
    private readonly EditorContext _context;
    private readonly ToolbarPanel _toolbar;
    private readonly HierarchyPanel _hierarchy;
    private readonly InspectorPanel _inspector;
    private readonly AnimationTimelinePanel _animation;
    private readonly AnimationGraphPanel _animationGraph;
    private readonly ProjectBrowserPanel _projectBrowser;
    private readonly ConsolePanel _console;
    private readonly StatsPanel _stats;
    private readonly ProjectSettingsPanel _projectSettings;
    private readonly SceneSettingsPanel _sceneSettings;
    private readonly ViewportPanel _sceneView;
    private readonly ViewportPanel _gameView;
    private readonly AssistantPanel? _assistant;
    private readonly List<IEditorPanel> _panels;
    private readonly EditorHotkeyService _hotkeys = new();
    private readonly RendererModule _renderer;
    private readonly TransformGizmo _gizmo;
    private readonly List<(Engine.Scene.Scene Scene, string Path, Vector3 Position)> _pendingModels = [];
    private readonly PlayModeController? _playMode;
    private EditorPlayState? _lastPlayState;
    private readonly string? _panelStatePath;
    private Dictionary<string, bool> _panelStates = [];
    private uint _dockSpaceId;
    private bool _showDemo;
    private bool _disposed;

    public event Action<bool>? VSyncChanged;

    public EditorContext Context => _context;

    public bool SceneViewFocused => _sceneView.IsWindowFocused;

    public Size2D DesiredViewExtent => _sceneView.DesiredExtent;

    public Size2D DesiredGameViewExtent => _gameView.IsOpen ? _gameView.DesiredExtent : default;

    public bool GameViewFocused => _gameView.IsWindowFocused;

    public bool GameViewHovered => _gameView.IsHovered;

    public bool ViewportHovered => _sceneView.IsHovered;

    internal bool TerrainCursorActive
    {
        get
        {
            if (!TerrainSculptTool.Enabled || _context.Document.IsPlaying || !_sceneView.IsHovered
                || _sceneView.Navigating || _sceneView.OverlayItemActive
                || _context.Document.SelectedObject?.GetComponent<Terrain>() is not { IsActiveInHierarchy: true, Data: not null } terrain)
                return false;
            var mouse = _sceneView.MouseNormalized;
            PickingRay ray = ScenePicking.CreateRay(_renderer.EditorCamera, new Vector2(mouse.X, mouse.Y));
            return terrain.Raycast(ray.Origin, ray.Direction, out _);
        }
    }

    public System.Numerics.Vector2 SceneViewCenter => _sceneView.ImageMinimum + _sceneView.ImageSize * 0.5f;

    public System.Numerics.Vector2 GameViewCenter => _gameView.ImageMinimum + _gameView.ImageSize * 0.5f;

    public (System.Numerics.Vector2 Minimum, System.Numerics.Vector2 Size) GameViewImageRect => (_gameView.ImageMinimum, _gameView.ImageSize);

    public System.Numerics.Vector2 SceneViewWindowPosition => _sceneView.WindowPosition;

    public bool WantCaptureMouse => ImGui.GetIO().WantCaptureMouse;

    public bool WantCaptureKeyboard => ImGui.GetIO().WantCaptureKeyboard;

    public bool WantTextInput => ImGui.GetIO().WantTextInput;

    public bool SceneViewMouseCaptured => (WantCaptureMouse && !_sceneView.IsHovered) || _sceneView.OverlayItemActive;

    public bool SuppressViewportClicks { get; set; }

    internal void UpdateSceneNavigation(bool rightDown, bool captured)
    {
        var mouse = ImGui.GetMousePos() - _sceneView.ImageMinimum;
        bool inside = _sceneView.HasImage && mouse.X >= 0f && mouse.Y >= 0f
            && mouse.X < _sceneView.ImageSize.X && mouse.Y < _sceneView.ImageSize.Y;
        _sceneView.Navigating = IsNavigating(rightDown, captured, _sceneView.Navigating, inside);
    }

    internal static bool IsNavigating(bool rightDown, bool captured, bool wasNavigating, bool inside) =>
        rightDown && (captured || wasNavigating || inside);

    public GameObject? SelectedObject => _context.Document.SelectedObject;

    public EditorOverlay(
        RendererModule renderer,
        EditorContext context,
        MemoryLogSink logSink,
        ProjectSettings projectSettings,
        string projectSettingsPath,
        FeatureInfo? graphicsFeatures = null,
        IRHI? rhi = null,
        PlayModeController? playMode = null,
        Func<string, IntPtr>? iconResolver = null,
        Func<Engine.Editor.Models.AssetEntry, AssetPreview>? previewResolver = null,
        Action<string>? openProjectHandler = null,
        string? engineRoot = null,
        McpHub? mcp = null,
        string? panelStatePath = null)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _playMode = playMode;
        _gizmo = new TransformGizmo(context, renderer.EditorCamera);
        _toolbar = new ToolbarPanel(context, playMode, iconResolver, openProjectHandler);
        _toolbar.ConfigureBuild(projectSettings, projectSettingsPath, engineRoot, rhi?.Backend ?? Engine.RHI.GraphicsBackend.Null);
        _projectBrowser = new ProjectBrowserPanel(context, iconResolver, previewResolver);
        _hierarchy = new HierarchyPanel(context, iconResolver);
        _inspector = new InspectorPanel(context, iconResolver);
        _animation = new AnimationTimelinePanel(context, new EditorIcons(iconResolver));
        _animationGraph = new AnimationGraphPanel(context);
        _console = new ConsolePanel(logSink, iconResolver);
        _stats = new StatsPanel(context, renderer, graphicsFeatures, rhi);
        _projectSettings = new ProjectSettingsPanel(renderer, projectSettings, projectSettingsPath, playMode) { Assets = context.ModelAssets };
        _sceneSettings = new SceneSettingsPanel(context, renderer);
        _sceneView = new ViewportPanel("Scene View", tracksDesiredExtent: true, context);
        _gameView = new ViewportPanel("Game View", tracksDesiredExtent: false);
        _assistant = mcp is null ? null : new AssistantPanel(mcp);
        _panels = [_hierarchy, _inspector, _projectBrowser, _console, _stats, new ProfilerPanel(renderer, rhi), _projectSettings, _sceneSettings, _sceneView, _gameView, _animation, _animationGraph];
        if (context.Audio is { } audio)
            _panels.Add(new AudioMixersPanel(audio, playMode, projectSettings, projectSettingsPath) { IsOpen = false });
        if (_assistant is not null)
            _panels.Add(_assistant);
        _panelStatePath = panelStatePath;
        LoadPanelStates();
        _projectSettings.VSyncChanged += OnVSyncChanged;
        RegisterDefaultHotkeys();
    }

    public bool HandleHotkey(KeyCode key, KeyModifiers modifiers, bool textInputActive) =>
        _hotkeys.TryHandle(key, modifiers, textInputActive);

    public void Draw()
    {
        try
        {
            _context.RefreshMaterials();
            _context.RefreshLibraries();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        {
            _context.Error = exception.Message;
        }
        ProcessPendingModels();
        _context.ModelAssets?.PumpClusterUploads();
        _toolbar.Draw(DrawWindowMenu);
        DrawDockSpaceAndStatus();
        HandlePlayStateTransition();
        DrawPlayStartup();
        foreach (IEditorPanel panel in _panels)
            panel.Draw();
        SavePanelStates();
        _renderer.SceneViewVisible = _sceneView.IsRenderVisible;
        _renderer.GameViewVisible = _gameView.IsRenderVisible;
        HandleSceneViewInteraction();
        if (_context.Error is { } error)
        {
            ImGui.Begin("Editor Error");
            ImGui.TextWrapped(error);
            if (ImGui.Button("Dismiss"))
                _context.Error = null;
            ImGui.End();
        }
        if (_showDemo)
            ImGui.ShowDemoWindow(ref _showDemo);
    }

    public void QueueExternalDrop(IReadOnlyList<string> paths, System.Numerics.Vector2 position) =>
        _projectBrowser.QueueExternalDrop(paths, position);

    public void SetViewTexture(ITexture texture, IntPtr textureId) =>
        _sceneView.SetTexture(texture, textureId);

    public void SetGameTexture(ITexture texture, IntPtr textureId) =>
        _gameView.SetTexture(texture, textureId);

    private void DrawDockSpaceAndStatus()
    {
        ImGuiViewportPtr viewport = ImGui.GetMainViewport();
        System.Numerics.Vector2 position = viewport.WorkPos;
        System.Numerics.Vector2 size = viewport.WorkSize;
        float statusHeight = ImGui.GetTextLineHeight() + ImGui.GetStyle().WindowPadding.Y * 2f;
        statusHeight = Math.Min(statusHeight, size.Y);
        ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNavFocus |
            ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings;
        if (_dockSpaceId == 0)
            _dockSpaceId = ImGui.DockSpaceOverViewport(0, viewport, ImGuiDockNodeFlags.None);
        else
        {
            ImGui.SetNextWindowPos(position);
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(size.X, Math.Max(0f, size.Y - statusHeight)));
            ImGui.SetNextWindowViewport(viewport.ID);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, System.Numerics.Vector2.Zero);
            ImGui.Begin($"WindowOverViewport_{viewport.ID:X8}", flags);
            ImGui.DockSpace(_dockSpaceId, System.Numerics.Vector2.Zero, ImGuiDockNodeFlags.None);
            ImGui.End();
            ImGui.PopStyleVar(3);
        }

        ImGui.SetNextWindowPos(new System.Numerics.Vector2(position.X, position.Y + size.Y - statusHeight));
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(size.X, statusHeight));
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.Begin("##EditorStatus", flags | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (_console.LastEntry is { } entry)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.LogColor(entry.Level));
            string message = entry.Message.Replace('\r', ' ').Replace('\n', ' ');
            ImGui.TextUnformatted($"[{entry.Timestamp:HH:mm:ss}] {entry.Category}: {message}");
            ImGui.PopStyleColor();
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private void DrawPlayStartup()
    {
        const string popup = "Entering Play Mode";
        var progress = _playMode?.StartupProgress;
        bool open = ImGui.IsPopupOpen(popup);
        if (!open && !progress.HasValue)
            return;
        if (!open)
            ImGui.OpenPopup(popup);
        if (!ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (progress is { } stage)
        {
            ImGui.TextUnformatted(stage.Label);
            ImGui.ProgressBar(stage.Fraction, new System.Numerics.Vector2(300f, 0f), "");
            if (ImGui.Button("Cancel"))
            {
                _playMode!.ExitPlay();
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            ImGui.TextDisabled(_playMode!.StartupElapsed.ToString(@"mm\:ss"));
        }
        else
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void HandlePlayStateTransition()
    {
        if (_playMode is null || _playMode.State == _lastPlayState)
            return;
        EditorPlayState previous = _lastPlayState ?? EditorPlayState.Stopped;
        _lastPlayState = _playMode.State;
        if (previous == EditorPlayState.Stopped && _playMode.State == EditorPlayState.Playing)
        {
            _gameView.IsOpen = true;
            ImGui.SetWindowFocus("Game View");
        }
    }

    internal void CollectSceneHandles(List<SceneHandleVertex> overlay, List<SceneHandleVertex> depth) => _gizmo.Collect(overlay, depth);

    private void HandleSceneViewInteraction()
    {
        HandleSceneViewAssetDrop();
        if (!_sceneView.CanDrawOverlay)
        {
            _gizmo.CancelDrag();
            return;
        }
        ImGuiIOPtr io = ImGui.GetIO();
        bool sceneInputBlocked = io.WantCaptureMouse && !_sceneView.IsHovered;
        bool sceneImageHovered = _sceneView.IsHovered && !sceneInputBlocked;
        bool sceneImageClicked = _sceneView.ImageClicked && !sceneInputBlocked && !SuppressViewportClicks && !_sceneView.OverlayItemActive && !_sceneView.Navigating;
        if (sceneImageClicked)
            _context.SelectScene();
        if (!_context.CanEditSceneSelection)
        {
            _gizmo.CancelDrag();
            return;
        }
        bool navigating = _sceneView.Navigating || SuppressViewportClicks;
        var mouse = ImGui.GetMousePos() - _sceneView.ImageMinimum;
        bool gizmoConsumed = _gizmo.Update(new Vector2(_sceneView.ImageSize.X, _sceneView.ImageSize.Y),
            new Vector2(mouse.X, mouse.Y), sceneImageHovered && !_sceneView.OverlayItemActive && !navigating,
            sceneImageClicked, ImGui.IsMouseDown(ImGuiMouseButton.Left), navigating || ImGui.IsKeyPressed(ImGuiKey.Escape));
        if (navigating || gizmoConsumed || sceneInputBlocked || _sceneView.OverlayItemActive)
            return;
        if (sceneImageClicked)
        {
            Vector2 normalized = new(_sceneView.MouseNormalized.X, _sceneView.MouseNormalized.Y);
            PickingHit? hit = _renderer.PickEditorView(normalized);
            _context.Document.Select(hit?.GameObject);
        }
        GameObject? selected = _context.Document.SelectedObject;
        if (selected is null || !sceneImageHovered || !_sceneView.IsWindowFocused)
            return;
        if (WantCaptureKeyboard || WantTextInput || ImGui.IsAnyItemActive() || ImGui.IsAnyItemFocused())
            return;
        Transform transform = selected.Transform;
        float grid = 0.25f;
        Vector3 position = transform.LocalPosition;
        Vector3 scale = transform.LocalScale;
        Quaternion rotation = transform.LocalRotation;
        switch (_context.TransformMode)
        {
            case TransformMode.Translate when ImGui.IsKeyPressed(ImGuiKey.UpArrow):
                ExecuteTransform("Move", (selected.Id, "position"), () => transform.LocalPosition, value => transform.LocalPosition = value, position + Vector3.Up * grid);
                break;
            case TransformMode.Translate when ImGui.IsKeyPressed(ImGuiKey.DownArrow):
                ExecuteTransform("Move", (selected.Id, "position"), () => transform.LocalPosition, value => transform.LocalPosition = value, position - Vector3.Up * grid);
                break;
            case TransformMode.Translate when ImGui.IsKeyPressed(ImGuiKey.RightArrow):
                ExecuteTransform("Move", (selected.Id, "position"), () => transform.LocalPosition, value => transform.LocalPosition = value, position + Vector3.Right * grid);
                break;
            case TransformMode.Translate when ImGui.IsKeyPressed(ImGuiKey.LeftArrow):
                ExecuteTransform("Move", (selected.Id, "position"), () => transform.LocalPosition, value => transform.LocalPosition = value, position - Vector3.Right * grid);
                break;
            case TransformMode.Rotate when ImGui.IsKeyPressed(ImGuiKey.RightArrow):
                ExecuteTransform("Rotate", (selected.Id, "rotation"), () => transform.LocalRotation, value => transform.LocalRotation = value, Quaternion.FromAxisAngle(Vector3.Up, MathUtil.DegToRad * 5f) * rotation);
                break;
            case TransformMode.Rotate when ImGui.IsKeyPressed(ImGuiKey.LeftArrow):
                ExecuteTransform("Rotate", (selected.Id, "rotation"), () => transform.LocalRotation, value => transform.LocalRotation = value, Quaternion.FromAxisAngle(Vector3.Up, -MathUtil.DegToRad * 5f) * rotation);
                break;
            case TransformMode.Scale when ImGui.IsKeyPressed(ImGuiKey.UpArrow):
                ExecuteTransform("Scale", (selected.Id, "scale"), () => transform.LocalScale, value => transform.LocalScale = value, EditorContext.ClampScale(scale + Vector3.One * 0.1f));
                break;
            case TransformMode.Scale when ImGui.IsKeyPressed(ImGuiKey.DownArrow):
                ExecuteTransform("Scale", (selected.Id, "scale"), () => transform.LocalScale, value => transform.LocalScale = value, EditorContext.ClampScale(scale - Vector3.One * 0.1f));
                break;
        }
    }

    private void HandleSceneViewAssetDrop()
    {
        if (_sceneView.DroppedAsset is not AssetDragPayload payload)
            return;
        switch (payload.Kind)
        {
            case AssetKind.Prefab:
                InstantiateDroppedPrefab(payload);
                break;
            case AssetKind.Mesh:
                CreateDroppedMesh(payload);
                break;
            case AssetKind.Texture:
                AssignDroppedTexture(payload);
                break;
            case AssetKind.Material:
                AssignMaterialUnderCursor(payload);
                break;
        }
    }

    private void AssignMaterialUnderCursor(AssetDragPayload payload)
    {
        PickingHit? hit = _renderer.PickEditorView(new Vector2(_sceneView.MouseNormalized.X, _sceneView.MouseNormalized.Y));
        MeshRenderer? renderer = hit?.MeshRenderer;
        if (renderer is null)
        {
            _context.Error = "Drop materials onto an object with a MeshRenderer in the Scene View.";
            return;
        }
        try { _context.AssignMaterial(renderer.Id, payload.RelativePath); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            _context.Error = exception.Message;
        }
    }

    private void InstantiateDroppedPrefab(AssetDragPayload payload)
    {
        string path = ResolveAssetPath(payload.RelativePath);
        Vector3 position = GetDropPosition();
        Guid createdId = Guid.Empty;
        _context.Document.Execute(new SnapshotCommand("Instantiate Prefab", _context.Document, () =>
        {
            PrefabAsset prefab = PrefabAsset.Load(path, payload.RelativePath);
            GameObject created = prefab.Instantiate(_context.Document.Scene);
            created.Transform.Position = position;
            createdId = created.Id;
            _context.Document.Select(created);
        }), false);
        _context.Document.Select(createdId);
    }

    private void CreateDroppedMesh(AssetDragPayload payload)
    {
        Vector3 position = GetDropPosition();
        if (_context.ModelAssets is not null)
        {
            _pendingModels.Add((_context.Document.Scene, payload.RelativePath, position));
            return;
        }
        Guid createdId = Guid.Empty;
        _context.Document.Execute(new SnapshotCommand("Create Mesh", _context.Document, () =>
        {
            GameObject created = _context.Document.Scene.CreateObject(Path.GetFileNameWithoutExtension(payload.RelativePath));
            created.Transform.Position = position;
            created.AddComponent<MeshRenderer>().ResourceKey = payload.RelativePath;
            createdId = created.Id;
            _context.Document.Select(created);
        }), false);
        _context.Document.Select(createdId);
    }

    private void ProcessPendingModels()
    {
        if (_context.ModelAssets is not { } assets)
            return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            _pendingModels.Clear();
        for (int i = _pendingModels.Count - 1; i >= 0; i--)
        {
            var pending = _pendingModels[i];
            if (!ReferenceEquals(pending.Scene, _context.Document.Scene))
            {
                _pendingModels.RemoveAt(i);
                continue;
            }
            Engine.Assets.ModelData? model;
            try
            {
                model = assets.RequestModel(pending.Path);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
            {
                _context.Error = exception.Message;
                _pendingModels.RemoveAt(i);
                continue;
            }
            if (model is null)
            {
                if (assets.IsMeshImportFailed(pending.Path))
                {
                    _context.Error = $"Model import failed: {pending.Path}";
                    _pendingModels.RemoveAt(i);
                }
                continue;
            }
            _pendingModels.RemoveAt(i);
            Guid createdId = Guid.Empty;
            _context.Document.Execute(new SnapshotCommand("Create Model", _context.Document, () =>
            {
                GameObject root = _context.Document.Scene.CreateObject(Path.GetFileNameWithoutExtension(pending.Path));
                root.Transform.Position = pending.Position;
                InstantiateModel(_context.Document.Scene, root, pending.Path, model, _context.ModelAssets?.GetModelMaterials(pending.Path));
                if (model.IsSkinned && model.Clips.Length > 0 && _context.ModelAssets is { } modelAssets)
                {
                    AnimationPlayer player = root.AddComponent<AnimationPlayer>();
                    player.Model = pending.Path;
                    player.LibraryAsset = EnsureAnimationLibrary(modelAssets, pending.Path) ?? string.Empty;
                    if (string.IsNullOrEmpty(player.LibraryAsset))
                        AttachRuntimeLibrary(player, model, pending.Path, modelAssets);
                }
                if (model.Nodes.Length == 0 && model.Parts.Length > 256)
                    _context.Error = "Model has more than 256 parts; kept combined to avoid excessive draw calls.";
                createdId = root.Id;
                _context.Document.Select(root);
            }), false);
            _context.Document.Select(createdId);
        }
    }

    private static string? EnsureAnimationLibrary(Engine.Assets.AssetDatabase assets, string modelPath)
    {
        IReadOnlyList<AssetReference> clips = assets.GetModelClips(modelPath);
        if (clips.Count == 0)
            return null;
        string libraryPath = Path.ChangeExtension(modelPath, ".animlib");
        if (assets.Libraries.Exists(libraryPath))
            return libraryPath;
        Engine.Assets.AnimationLibraryAsset library = new() { Name = Path.GetFileNameWithoutExtension(modelPath) };
        foreach (AssetReference clip in clips)
        {
            string name = Path.GetFileNameWithoutExtension(clip.Key);
            if (!library.AddClip(name, clip.Key))
                assets.ReportDiagnostic($"Animation library '{libraryPath}': duplicate clip '{name}'.");
        }
        if (library.Clips.Length == 0)
            return null;
        try
        {
            assets.Libraries.Create(libraryPath, library);
            return libraryPath;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            assets.ReportDiagnostic($"Animation library '{libraryPath}': {exception.Message}");
            return null;
        }
    }

    private static void AttachRuntimeLibrary(AnimationPlayer player, Engine.Assets.ModelData model, string modelPath, Engine.Assets.AssetDatabase assets)
    {
        AnimationLibrary library = new();
        Skeleton? skeleton = assets.GetModelSkeleton(modelPath);
        foreach (AnimationClip clip in model.Clips)
            library.AddAnimation(clip.Name, AnimationLibrary.FromClipAnimation(clip, skeleton));
        player.AddLibrary(string.Empty, library);
    }

    internal static void InstantiateModel(
        Engine.Scene.Scene scene,
        GameObject root,
        string path,
        Engine.Assets.ModelData model,
        IReadOnlyList<AssetReference>? materials = null)
    {
        if (model.Nodes.Length > 0)
        {
            GameObject[] objects = new GameObject[model.Nodes.Length];
            for (int i = 0; i < objects.Length; i++)
            {
                var node = model.Nodes[i];
                GameObject gameObject = scene.CreateObject(node.Name, node.ParentIndex < 0 ? root : objects[node.ParentIndex]);
                gameObject.Transform.LocalPosition = node.Position;
                gameObject.Transform.LocalRotation = node.Rotation;
                gameObject.Transform.LocalScale = node.Scale;
                objects[i] = gameObject;
            }
            Dictionary<int, List<MeshPart>> partsByOwner = [];
            foreach (var part in model.Parts)
            {
                int meshIndex = part.NodeIndex;
                int ownerIndex = meshIndex;
                string name = model.Nodes[meshIndex].Name;
                if (name.StartsWith("mesh_", StringComparison.OrdinalIgnoreCase))
                {
                    string helperPrefix = name + "_$AssimpFbx$_";
                    int parent = model.Nodes[meshIndex].ParentIndex;
                    while (parent >= 0 && model.Nodes[parent].Name.StartsWith(helperPrefix, StringComparison.Ordinal))
                        parent = model.Nodes[parent].ParentIndex;
                    if (parent >= 0)
                        ownerIndex = parent;
                }
                if (!partsByOwner.TryGetValue(ownerIndex, out List<MeshPart>? parts))
                    partsByOwner[ownerIndex] = parts = [];
                parts.Add(new MeshPart
                {
                    PartId = model.IsSkinned ? part.Id : part.LocalId,
                    MeshTransform = model.IsSkinned || ownerIndex == meshIndex ? default : objects[meshIndex].Id,
                    MaterialAsset = ResolveMaterial(part),
                });
            }
            foreach ((int ownerIndex, List<MeshPart> parts) in partsByOwner)
                AddRenderer(objects[ownerIndex], parts);
        }
        else if (model.Parts.Length is > 0 and <= 256)
        {
            AddRenderer(root, [.. model.Parts.Select(part => new MeshPart { PartId = part.Id, MaterialAsset = ResolveMaterial(part) })]);
        }
        else
        {
            AddRenderer(root, []);
        }

        AssetReference ResolveMaterial(Engine.Assets.ModelPart part) =>
            materials is not null && part.MaterialIndex >= 0 && part.MaterialIndex < materials.Count
                ? materials[part.MaterialIndex]
                : default;

        void AddRenderer(GameObject gameObject, List<MeshPart> parts)
        {
            if (model.IsSkinned)
            {
                SkinnedMeshRenderer skinned = gameObject.AddComponent<SkinnedMeshRenderer>();
                skinned.ResourceKey = path;
                skinned.Parts = parts;
                skinned.Skeleton = model.Skeleton;
                skinned.MeshTransform = root.Id;
                return;
            }
            MeshRenderer renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.ResourceKey = path;
            renderer.Parts = parts;
        }
    }

    private void AssignDroppedTexture(AssetDragPayload payload)
    {
        GameObject? selected = _context.Document.SelectedObject;
        MeshRenderer? component = selected?.GetComponent<MeshRenderer>();
        if (component is null)
            return;
        if (!component.MaterialAsset.IsEmpty)
        {
            _context.SelectMaterial(component.MaterialAsset);
            _context.Error = "This object uses a shared material. Drop the texture onto the desired slot in its Inspector.";
            return;
        }
        AssetReference before = component.AlbedoTexture;
        AssetReference after = payload.RelativePath;
        Guid componentId = component.Id;
        _context.Document.Execute(new PropertyCommand<AssetReference>(
            "Set Albedo Texture",
            (componentId, nameof(MeshRenderer.AlbedoTexture)),
            () => ResolveMeshRenderer(componentId).AlbedoTexture,
            value => ResolveMeshRenderer(componentId).AlbedoTexture = value,
            before,
            after), false);
    }

    private MeshRenderer ResolveMeshRenderer(Guid id) =>
        _context.Document.Scene.FindComponentById(id) as MeshRenderer
        ?? throw new InvalidOperationException("The MeshRenderer no longer exists.");

    private Vector3 GetDropPosition()
    {
        PickingRay ray = ScenePicking.CreateRay(
            _renderer.EditorCamera,
            new Vector2(_sceneView.MouseNormalized.X, _sceneView.MouseNormalized.Y));
        if (MathF.Abs(ray.Direction.Y) > MathUtil.Epsilon)
        {
            float distance = -ray.Origin.Y / ray.Direction.Y;
            if (distance > 0f)
                return ray.Origin + ray.Direction * distance;
        }
        return ray.Origin + ray.Direction * 5f;
    }

    private string ResolveAssetPath(string relativePath)
    {
        string root = Path.GetFullPath(_context.AssetsRoot);
        string path = Path.GetFullPath(Path.Combine(root, relativePath));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Asset path must remain inside the project Assets directory.");
        return path;
    }

    private void ExecuteTransform<T>(string name, object key, Func<T> read, Action<T> write, T value) =>
        _context.Document.Execute(new PropertyCommand<T>(name, key, read, write, value));

    private void LoadPanelStates()
    {
        if (_panelStatePath is null || !File.Exists(_panelStatePath))
            return;
        try
        {
            _panelStates = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(_panelStatePath)) ?? [];
            foreach (IEditorPanel panel in _panels)
                if (_panelStates.TryGetValue(panel.Title, out bool open))
                    panel.IsOpen = open;
            if (_panelStates.TryGetValue("ImGui Demo", out bool showDemo))
                _showDemo = showDemo;
            if (_panelStates.TryGetValue("Build Settings", out bool buildSettingsOpen))
                _toolbar.BuildSettingsOpen = buildSettingsOpen;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _context.Error = $"Could not load panel state: {exception.Message}";
        }
    }

    private void SavePanelStates()
    {
        if (_panelStatePath is null)
            return;
        Dictionary<string, bool> states = new(_panelStates);
        bool changed = false;
        foreach (IEditorPanel panel in _panels)
        {
            if (!states.TryGetValue(panel.Title, out bool previous) || previous != panel.IsOpen)
                changed = true;
            states[panel.Title] = panel.IsOpen;
        }
        foreach ((string name, bool open) in new[] { ("ImGui Demo", _showDemo), ("Build Settings", _toolbar.BuildSettingsOpen) })
        {
            if (!states.TryGetValue(name, out bool previous) || previous != open)
                changed = true;
            states[name] = open;
        }
        if (!changed)
            return;
        try
        {
            string? directory = Path.GetDirectoryName(_panelStatePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(_panelStatePath, System.Text.Json.JsonSerializer.Serialize(states));
            _panelStates = states;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _context.Error = $"Could not save panel state: {exception.Message}";
        }
    }

    private void DrawWindowMenu()
    {
        if (ImGui.BeginMenu("Window"))
        {
            foreach (IEditorPanel panel in _panels)
            {
                bool open = panel.IsOpen;
                if (ImGui.MenuItem(panel.Title, null, ref open))
                    panel.IsOpen = open;
            }
            ImGui.Separator();
            ImGui.MenuItem("ImGui Demo", null, ref _showDemo);
            ImGui.EndMenu();
        }
    }

    internal static void RegisterTransformHotkeys(EditorHotkeyService hotkeys, EditorContext context, Func<bool> canExecute)
    {
        void Register(string id, KeyCode key, TransformMode mode) => hotkeys.Register(new EditorHotkeyBinding(
            id, $"{mode} Mode", new EditorHotkey(key), () => context.TransformMode = mode) { CanExecute = canExecute });

        Register("transform.translate", KeyCode.W, TransformMode.Translate);
        Register("transform.rotate", KeyCode.E, TransformMode.Rotate);
        Register("transform.scale", KeyCode.R, TransformMode.Scale);
    }

    private void RegisterDefaultHotkeys()
    {
        _hotkeys.Register(new EditorHotkeyBinding("scene.new", "New Scene", new EditorHotkey(KeyCode.N, KeyModifiers.Control), _toolbar.RequestNewScene));
        _hotkeys.Register(new EditorHotkeyBinding("scene.open", "Open Project", new EditorHotkey(KeyCode.O, KeyModifiers.Control), _toolbar.RequestOpen));
        _hotkeys.Register(new EditorHotkeyBinding("scene.save", "Save Scene", new EditorHotkey(KeyCode.S, KeyModifiers.Control), Save));
        _hotkeys.Register(new EditorHotkeyBinding("scene.saveAs", "Save Scene As", new EditorHotkey(KeyCode.S, KeyModifiers.Control | KeyModifiers.Shift), _toolbar.RequestSaveAs));
        _hotkeys.Register(new EditorHotkeyBinding("edit.undo", "Undo", new EditorHotkey(KeyCode.Z, KeyModifiers.Control), () => _context.Undo())
        {
            CanExecute = () => _context.History.CanUndo,
        });
        _hotkeys.Register(new EditorHotkeyBinding("edit.redo", "Redo", new EditorHotkey(KeyCode.Y, KeyModifiers.Control), () => _context.Redo())
        {
            CanExecute = () => _context.History.CanRedo,
        });
        _hotkeys.Register(new EditorHotkeyBinding("edit.duplicate", "Duplicate", new EditorHotkey(KeyCode.D, KeyModifiers.Control), () => _context.Hierarchy.Duplicate(_context.Document.SelectedObject))
        {
            CanExecute = () => _context.CanEditSceneSelection && _context.Document.SelectedObject is not null,
        });
        _hotkeys.Register(new EditorHotkeyBinding("edit.delete", "Delete", new EditorHotkey(KeyCode.Delete), () => _context.Hierarchy.Delete(_context.Document.SelectedObject))
        {
            CanExecute = () => _context.CanEditSceneSelection && _context.Document.SelectedObject is not null,
        });
        _hotkeys.Register(new EditorHotkeyBinding("edit.rename", "Rename", new EditorHotkey(KeyCode.F2), _hierarchy.BeginRenameSelected)
        {
            CanExecute = () => _context.CanEditSceneSelection && _context.Document.SelectedObject is not null,
        });
        RegisterTransformHotkeys(_hotkeys, _context, () => !_sceneView.Navigating && !SuppressViewportClicks && !_gizmo.Captured);
        if (_playMode is not null)
        {
            _hotkeys.Register(new EditorHotkeyBinding("play.toggle", "Play / Stop", new EditorHotkey(KeyCode.P, KeyModifiers.Control), _playMode.TogglePlay));
            _hotkeys.Register(new EditorHotkeyBinding("play.pause", "Pause / Resume", new EditorHotkey(KeyCode.P, KeyModifiers.Control | KeyModifiers.Shift), _playMode.TogglePause));
            _hotkeys.Register(new EditorHotkeyBinding("play.step", "Step One Frame", new EditorHotkey(KeyCode.F10), _playMode.Step)
            {
                CanExecute = () => _playMode.State == EditorPlayState.Paused,
            });
        }
    }

    private void Save()
    {
        try
        {
            _context.SaveActive();
        }
        catch (InvalidOperationException) when (_context.SelectedEditorObject is null && _context.Document.Path is null)
        {
            _toolbar.RequestSaveAs();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _context.Error = exception.Message;
        }
    }

    private void OnVSyncChanged(bool value) => VSyncChanged?.Invoke(value);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        FrameProfiler.Enabled = false;
        FrameProfiler.ProfileScripts = false;
        _projectSettings.VSyncChanged -= OnVSyncChanged;
        _context.Dispose();
    }
}
