using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using Engine.Editor.DragDrop;
using Engine.Mathematics;
using Engine.Scene;
using Engine.RHI;
using Engine.Rendering;
using ImGuiNET;

using Engine.Physics;

namespace Engine.Editor.Panels;

public sealed class ViewportPanel : EditorPanel
{
    private readonly string _title;
    private readonly bool _tracksDesiredExtent;
    private readonly EditorContext? _editorContext;
    private ITexture? _texture;
    private IntPtr _textureId;
    private Size2D _textureSize;
    private System.Numerics.Vector2 _contentSize = new(1280f, 720f);

    public ImDrawListPtr DrawList { get; private set; }

    public override string Title => _title;

    public bool IsRenderVisible { get; private set; }

    public bool IsHovered { get; private set; }

    public bool IsWindowFocused { get; private set; }

    public bool ImageClicked { get; private set; }

    public System.Numerics.Vector2 ImageMinimum { get; private set; }

    public System.Numerics.Vector2 ImageSize { get; private set; }

    public System.Numerics.Vector2 WindowPosition { get; private set; }

    public System.Numerics.Vector2 MouseNormalized { get; private set; }

    public AssetDragPayload? DroppedAsset { get; private set; }

    public bool OverlayItemActive { get; private set; }

    public bool HasImage { get; private set; }

    public bool CanDrawOverlay => HasImage && HasNativeDrawList(DrawList);

    private static unsafe bool HasNativeDrawList(ImDrawListPtr drawList) => drawList.NativePtr != null;

    public Size2D DesiredExtent => new(
        Math.Max(16, (int)_contentSize.X),
        Math.Max(16, (int)_contentSize.Y));

    public ViewportPanel(string title, bool tracksDesiredExtent, EditorContext? editorContext = null)
    {
        _title = title;
        _tracksDesiredExtent = tracksDesiredExtent;
        _editorContext = editorContext;
    }

    public void SetTexture(ITexture texture, IntPtr textureId)
    {
        if (ReferenceEquals(_texture, texture) && _textureId == textureId)
            return;
        _texture = texture;
        _textureId = textureId;
        _textureSize = new Size2D((int)texture.Width, (int)texture.Height);
    }

    public override void Draw()
    {
        DroppedAsset = null;
        OverlayItemActive = false;
        IsHovered = false;
        IsWindowFocused = false;
        ImageClicked = false;
        HasImage = false;
        MouseNormalized = System.Numerics.Vector2.Zero;
        DrawList = default;
        ImageMinimum = System.Numerics.Vector2.Zero;
        ImageSize = System.Numerics.Vector2.Zero;
        WindowPosition = System.Numerics.Vector2.Zero;
        IsRenderVisible = false;
        if (!IsOpen)
        {
            IsHovered = false;
            ImageClicked = false;
            return;
        }
        bool open = IsOpen;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, System.Numerics.Vector2.Zero);
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            IsHovered = false;
            ImageClicked = false;
            ImGui.PopStyleVar();
            ImGui.End();
            return;
        }
        IsOpen = open;
        ImGui.PopStyleVar();
        IsWindowFocused = ImGui.IsWindowFocused();
        WindowPosition = ImGui.GetWindowPos();
        DrawList = ImGui.GetWindowDrawList();
        System.Numerics.Vector2 available = ImGui.GetContentRegionAvail();
        IsRenderVisible = open && available.X >= 8f && available.Y >= 8f;
        if (available.X > 8f && available.Y > 8f)
            _contentSize = available;
        if (available.X < 8f || available.Y < 8f || _texture is null)
        {
            IsHovered = ImGui.IsWindowHovered();
            IsWindowFocused = ImGui.IsWindowFocused();
            ImageClicked = false;
            ImGui.End();
            return;
        }
        float scaleX = _textureSize.Width > 0 ? available.X / _textureSize.Width : 1f;
        float scaleY = _textureSize.Height > 0 ? available.Y / _textureSize.Height : 1f;
        float scale = MathF.Min(scaleX, scaleY);
        float width = _textureSize.Width * scale;
        float height = _textureSize.Height * scale;
        ImGui.Image(_textureId, new System.Numerics.Vector2(width, height));
        ImageMinimum = ImGui.GetItemRectMin();
        ImageSize = new System.Numerics.Vector2(width, height);
        HasImage = width > 0f && height > 0f && HasNativeDrawList(DrawList);
        IsRenderVisible = IsRenderVisible && HasImage;
        IsHovered = HasImage && ImGui.IsItemHovered();
        bool imageClicked = HasImage && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (IsHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            ImGui.SetWindowFocus();
            IsWindowFocused = ImGui.IsWindowFocused();
        }
        if (HasImage && ImGui.BeginDragDropTarget())
        {
            DroppedAsset = ImGuiDragPayloads.AcceptAsset();
            DrawList.AddRect(
                ImageMinimum - new System.Numerics.Vector2(1f, 1f),
                ImageMinimum + ImageSize + new System.Numerics.Vector2(1f, 1f),
                ImGui.GetColorU32(EditorTheme.Focus),
                0f,
                ImDrawFlags.None,
                2f);
            ImGui.EndDragDropTarget();
        }
        if (HasImage && _editorContext is not null)
            DrawTransformOverlay();
        ImageClicked = imageClicked && IsHovered && !OverlayItemActive;
        if (HasImage && IsWindowFocused)
            DrawList.AddRect(
                ImageMinimum + System.Numerics.Vector2.One,
                ImageMinimum + ImageSize - System.Numerics.Vector2.One,
                ImGui.GetColorU32(EditorTheme.AccentActive));
        System.Numerics.Vector2 mouse = ImGui.GetMousePos() - ImageMinimum;
        MouseNormalized = new System.Numerics.Vector2(
            Math.Clamp(mouse.X / MathF.Max(width, 1f), 0f, 1f),
            Math.Clamp(mouse.Y / MathF.Max(height, 1f), 0f, 1f));
        ImGui.End();
    }

    private void DrawTransformOverlay()
    {
        System.Numerics.Vector2 imageMinimum = ImageMinimum;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new System.Numerics.Vector2(4f, 2f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new System.Numerics.Vector2(3f, 2f));
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0.96f);
        ImGui.PushClipRect(imageMinimum, imageMinimum + ImageSize, true);
        DrawList.ChannelsSplit(2);
        DrawList.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(imageMinimum + new System.Numerics.Vector2(10f, 10f));
        ImGui.BeginGroup();
        DrawModeButton("P", TransformMode.Translate, "Move (W)");
        ImGui.SameLine();
        DrawModeButton("R", TransformMode.Rotate, "Rotate (E)");
        ImGui.SameLine();
        DrawModeButton("S", TransformMode.Scale, "Scale (R)");
        ImGui.SameLine(0f, 6f);
        ImGui.TextDisabled("|");
        ImGui.SameLine(0f, 5f);
        bool localScale = _editorContext!.TransformMode == TransformMode.Scale;
        ImGui.BeginDisabled(localScale);
        bool local = localScale || _editorContext.TransformSpace == TransformSpace.Local;
        DrawSpaceButton("Local", TransformSpace.Local, local);
        ImGui.SameLine();
        DrawSpaceButton("Global", TransformSpace.Global, !local);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && localScale)
            ImGui.SetTooltip("Scale uses local axes.");
        ImGui.SameLine(0f, 6f);
        ImGui.TextDisabled("|");
        ImGui.SameLine(0f, 5f);
        DrawGizmoButton(_editorContext);
        ImGui.EndGroup();
        System.Numerics.Vector2 cardMaximum = ImGui.GetItemRectMax() + new System.Numerics.Vector2(4f, 4f);
        System.Numerics.Vector2 cardMinimum = ImGui.GetItemRectMin() - new System.Numerics.Vector2(4f, 4f);
        System.Numerics.Vector2 mouse = ImGui.GetMousePos();
        OverlayItemActive = mouse.X >= cardMinimum.X && mouse.X <= cardMaximum.X
            && mouse.Y >= cardMinimum.Y && mouse.Y <= cardMaximum.Y;
        DrawList.ChannelsSetCurrent(0);
        DrawList.AddRectFilled(cardMinimum, cardMaximum, ImGui.GetColorU32(ImGuiCol.WindowBg), EditorTheme.SurfaceRounding);
        DrawList.AddRect(cardMinimum, cardMaximum, ImGui.GetColorU32(ImGuiCol.Border), EditorTheme.SurfaceRounding);
        DrawList.ChannelsMerge();
        ImGui.PopClipRect();
        ImGui.PopStyleVar(3);
    }

    private void DrawModeButton(string label, TransformMode mode, string tooltip)
    {
        bool selected = _editorContext?.TransformMode == mode;
        if (selected)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, EditorTheme.AccentActive);
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Text);
        }
        if (ImGui.SmallButton(label) && _editorContext is not null)
            _editorContext.TransformMode = mode;
        if (selected)
            ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
    }

    private void DrawGizmoButton(EditorContext context)
    {
        bool selected = context.ShowColliderGizmos;
        if (selected)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, EditorTheme.AccentActive);
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Text);
        }
        if (ImGui.SmallButton("Gizmo"))
            context.ShowColliderGizmos = !context.ShowColliderGizmos;
        if (selected)
            ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Draw collider debug shapes in the scene view.");
    }

    private void DrawSpaceButton(string label, TransformSpace space, bool selected)
    {
        if (selected)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, EditorTheme.AccentActive);
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Text);
        }
        if (ImGui.SmallButton(label) && _editorContext is not null)
            _editorContext.TransformSpace = space;
        if (selected)
            ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(space == TransformSpace.Local ? "Use object axes." : "Use world axes.");
    }
}

public sealed class StatsPanel : EditorPanel
{
    private readonly EditorContext _context;
    private readonly RendererModule _renderer;
    private readonly FeatureInfo? _graphicsFeatures;
    private readonly IRHI? _rhi;

    public override string Title => "Stats";

    public StatsPanel(EditorContext context, RendererModule renderer, FeatureInfo? graphicsFeatures = null, IRHI? rhi = null)
    {
        _context = context;
        _renderer = renderer;
        _graphicsFeatures = graphicsFeatures;
        _rhi = rhi;
    }

    public override void Draw()
    {
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        DrawStats();
        ImGui.End();
    }

    private void DrawStats()
    {
        ImGui.TextUnformatted($"{ImGui.GetIO().Framerate:F0} FPS  |  {_context.Document.Scene.AllObjects.Count} objects  |  {_renderer.Lights.Count} lights");
        ImGui.Separator();
        if (ImGui.CollapsingHeader("Graphics", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (_graphicsFeatures is { } features)
            {
                ImGui.TextUnformatted($"Device: {features.DeviceName}");
                ImGui.TextUnformatted($"Vendor / API: {features.VendorName} / {features.ApiVersion}");
                ImGui.TextUnformatted($"Dedicated memory: {features.DedicatedVideoMemory / (1024.0 * 1024.0):F0} MiB");
                ImGui.TextUnformatted($"Compute / Ray tracing / Mesh shaders: {YesNo(features.SupportsCompute)} / {YesNo(features.SupportsRayTracing)} / {YesNo(features.SupportsMeshShaders)}");
            }
            else
                ImGui.TextUnformatted("Graphics device information unavailable");
            ImGui.TextUnformatted($"Views: Scene {(_renderer.SceneViewVisible ? "on" : "off")}, Game {(_renderer.GameViewVisible ? "on" : "off")}");
        }
        if (ImGui.CollapsingHeader("Geometry", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextUnformatted($"Render items / lights: {_renderer.Items.Count} / {_renderer.Lights.Count} ({_renderer.ActiveLights.Count} selected)");
            ImGui.TextUnformatted($"Source: {_renderer.SceneSourceVertexCount:N0} vertices / {_renderer.SceneSourceTriangleCount:N0} triangles");
            ImGui.TextUnformatted($"Submitted triangles: Scene {_renderer.SceneDrawnTriangleCount:N0} (LOD ≤ {_renderer.SceneLodLevel}), Game {_renderer.GameDrawnTriangleCount:N0} (LOD ≤ {_renderer.GameLodLevel}), Shadow {_renderer.ShadowDrawnTriangleCount:N0} (LOD0)");
            ImGui.TextUnformatted($"Drawn objects: Scene {_renderer.SceneDrawnObjects}, Game {_renderer.GameDrawnObjects}, Shadow {_renderer.ShadowDrawnObjects}; culled {_renderer.CulledObjects}");
        }
        if (ImGui.CollapsingHeader("Assets and LOD", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextUnformatted($"Pending / failed meshes: {_renderer.LoadingMeshCount} / {_renderer.FailedMeshCount}");
            if (_context.ModelAssets is { } assets)
            {
                ImGui.TextUnformatted($"Import/cache: {assets.LastMeshImportMilliseconds:F1} ms ({(assets.LastMeshCacheHit ? "cache hit" : "source")})");
                ImGui.TextUnformatted($"Mesh GPU upload: {assets.LastMeshUploadMilliseconds:F1} ms");
                ImGui.TextUnformatted($"LOD chains: {assets.LodChainCount} ({assets.GeneratingLodChains} generating, {assets.PendingLodUploads} pending upload)");
                ImGui.TextUnformatted($"LOD generation: {assets.LastLodGenerationMilliseconds:F1} ms ({(assets.LastLodCacheHit ? "cache hit" : "source")})");
                ImGui.TextUnformatted($"Uploaded levels / LOD meshes: {assets.UploadedLodLevels} / {_renderer.LodMeshCount}");
            }
        }
        if (ImGui.CollapsingHeader("GPU pass timings"))
        {
            if (_rhi?.SupportsGpuTimestamps != true)
                ImGui.TextUnformatted("GPU timestamps are not supported by this backend.");
            else if (_rhi.LatestGpuFrameTiming is not { } timing)
                ImGui.TextUnformatted("Waiting for a completed frame slot.");
            else
            {
                ImGui.TextUnformatted($"Frame {timing.FrameNumber} (delayed until GPU completion)");
                foreach (GpuPassTiming pass in timing.Passes)
                    ImGui.TextUnformatted($"{pass.Name}: {pass.Milliseconds:F3} ms");
                if (timing.Incomplete)
                    ImGui.TextUnformatted("Timing data is incomplete; one or more scopes were dropped or unavailable.");
                else if (timing.Passes.Count == 0)
                    ImGui.TextUnformatted("No pass timestamps were recorded.");
            }
        }
        if (ImGui.CollapsingHeader("Frame CPU timings"))
        {
            ImGui.TextUnformatted("CPU measurements only; not GPU execution time.");
            ImGui.TextUnformatted($"Scene sync: {_renderer.SceneSyncMilliseconds:F2} ms");
            ImGui.TextUnformatted($"Frame wait: {_renderer.FrameWaitMilliseconds:F2} ms");
            ImGui.TextUnformatted($"Frame setup/upload: {_renderer.UniformUploadMilliseconds:F2} ms");
            ImGui.TextUnformatted($"Record/submit/present: {_renderer.RenderCpuMilliseconds:F2} ms");
        }
    }

    private static string YesNo(bool value) => value ? "yes" : "no";
}

public sealed class ProjectSettingsPanel : EditorPanel
{
    private readonly RendererModule _renderer;
    private static readonly (AntialiasingMode Mode, string Label)[] AntialiasingModes =
    [
        (AntialiasingMode.Off, "Off"),
        (AntialiasingMode.Taa, "TAA"),
        (AntialiasingMode.Fxaa, "FXAA"),
        (AntialiasingMode.Smaa, "SMAA 1x"),
        (AntialiasingMode.SmaaT2x, "SMAA T2x"),
        (AntialiasingMode.Msaa2x, "MSAA 2x"),
        (AntialiasingMode.Msaa, "MSAA 4x"),
        (AntialiasingMode.Msaa8x, "MSAA 8x"),
        (AntialiasingMode.Msaa16x, "MSAA 16x"),
    ];

    private readonly ProjectSettings _settings;
    private readonly PlayModeController? _playMode;
    private readonly string _path;
    private readonly ProjectSettings _display = new();
    private ProjectSettings _active;
    private ProjectSettings? _settingsBeforePlay;
    private ProjectSettings? _rendererBeforePlay;
    private bool _dirty;
    private bool _playing;
    private bool _lastPlaying;

    public override string Title => "Project Settings";

    public event Action<bool>? VSyncChanged;

    public ProjectSettingsPanel(RendererModule renderer, ProjectSettings settings, string path, PlayModeController? playMode = null)
    {
        _renderer = renderer;
        _settings = settings;
        _path = path;
        _playMode = playMode;
        _active = settings;
    }

    public override void Draw()
    {
        UpdatePlayModeState();
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        bool rtAvailable = _renderer.RayTracingAvailable;
        if (!ImGui.BeginTabBar("project_settings_tabs"))
        {
            ImGui.End();
            return;
        }
        ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.Text);
        if (ImGui.BeginTabItem("Graphics"))
        {
            ImGui.TextDisabled("Rendering and post-processing quality.");
            ImGui.Separator();
            DrawAntialiasingSettings();
            if (ImGui.SliderFloat("Exposure", ref _active.Exposure, 0.1f, 4f))
            {
                _renderer.Exposure = _active.Exposure;
                _dirty = true;
            }
            if (ImGui.SliderFloat("LOD pixel budget", ref _active.LodPixelBudget, 0.25f, 8f))
            {
                _renderer.LodPixelBudget = _active.LodPixelBudget;
                _dirty = true;
            }
            DrawRayTracingSettings(rtAvailable);
            DrawShadowSettings(rtAvailable);
            DrawGiSettings(rtAvailable);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Physics"))
        {
            ImGui.TextDisabled("Physics layers and per-layer collision matrix.");
            ImGui.Separator();
            DrawPhysicsLayerSettings();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Application"))
        {
            ImGui.TextDisabled("Frame pacing and window presentation.");
            ImGui.Separator();
            if (ImGui.Checkbox("VSync", ref _settings.VSync))
            {
                VSyncChanged?.Invoke(_settings.VSync);
                _dirty = true;
            }
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        ImGui.PopStyleColor();
        Save();
        ImGui.End();
    }

    private void UpdatePlayModeState()
    {
        bool playing = _playMode is { State: not EditorPlayState.Stopped };
        if (playing && !_lastPlaying)
        {
            _settingsBeforePlay = _settings.Clone();
            _rendererBeforePlay = ProjectSettings.FromRenderer(_renderer, _settings.VSync);
        }
        else if (!playing && _lastPlaying)
        {
            if (_rendererBeforePlay is not null)
                _rendererBeforePlay.ApplyTo(_renderer);
            if (_settingsBeforePlay is not null)
                _settings.CopyFrom(_settingsBeforePlay);
            _rendererBeforePlay = null;
            _settingsBeforePlay = null;
            _dirty = false;
        }
        _playing = playing;
        _lastPlaying = playing;
        if (playing)
        {
            ProjectSettings snapshot = ProjectSettings.FromRenderer(_renderer, _settings.VSync);
            _display.CopyFrom(snapshot);
            _active = _display;
        }
        else
        {
            _active = _settings;
        }
    }

    private void DrawAntialiasingSettings()
    {
        AntialiasingMode selected = _active.Antialiasing;
        if (ImGui.BeginCombo("Antialiasing", AntialiasingLabel(selected)))
        {
            foreach (var (mode, label) in AntialiasingModes)
            {
                bool available = _renderer.SupportsAntialiasing(mode);
                if (ImGui.Selectable(available ? label : $"{label} (unavailable)", selected == mode,
                    available ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.Disabled))
                {
                    _active.Antialiasing = selected = mode;
                    _renderer.Antialiasing = mode;
                    _dirty = true;
                }
                if (selected == mode)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        AntialiasingMode effective = _renderer.EffectiveAntialiasing;
        if (effective != selected)
            ImGui.TextDisabled($"Using {AntialiasingLabel(effective)} on this device.");
        if (RendererModule.UsesSmaa(selected))
        {
            int quality = (int)_active.SmaaQuality;
            if (ImGui.Combo("SMAA quality", ref quality, "Low\0Medium\0High\0Ultra\0"))
            {
                _active.SmaaQuality = (SmaaQuality)quality;
                _renderer.SmaaQuality = _active.SmaaQuality;
                _dirty = true;
            }
        }
    }

    private static string AntialiasingLabel(AntialiasingMode mode) => AntialiasingModes.First(option => option.Mode == mode).Label;

    private void DrawPhysicsLayerSettings()
    {
        ImGui.TextUnformatted("Physics Layers");
        ImGui.Separator();
        _settings.NormalizeLayers();
        List<string> layers = _settings.PhysicsLayers;
        List<long> masks = _settings.LayerCollisionMasks;
        int removeIndex = -1;
        for (int i = 0; i < layers.Count; i++)
        {
            ImGui.PushID($"layer{i}");
            string name = layers[i];
            ImGui.TextUnformatted(i == 0 ? "Default" : $"Layer {i}");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-70f);
            if (i == 0)
            {
                ImGui.BeginDisabled();
                ImGui.InputText("##layername", ref name, 64);
                ImGui.EndDisabled();
            }
            else if (ImGui.InputText("##layername", ref name, 64) && !string.IsNullOrWhiteSpace(name))
            {
                layers[i] = name.Trim();
                _dirty = true;
            }
            ImGui.SameLine();
            ImGui.BeginDisabled(layers.Count <= 1);
            if (ImGui.SmallButton("X##layerremove"))
                removeIndex = i;
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        if (ImGui.SmallButton("+ Add layer") && layers.Count < global::Engine.Physics.PhysicsLayers.MaxLayers)
        {
            layers.Add($"Layer {layers.Count}");
            masks.Add(-1L);
            _dirty = true;
        }
        if (removeIndex >= 0)
        {
            layers.RemoveAt(removeIndex);
            masks.RemoveAt(removeIndex);
            _dirty = true;
        }
        _settings.NormalizeLayers();
        PhysicsLayers.SetNames(layers);

        ImGui.TextDisabled("The collision matrix defines which layers interact with each other.");
        if (ImGui.BeginTable("layer_collision_matrix", layers.Count + 1, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableSetupColumn("layer");
            for (int column = 0; column < layers.Count; column++)
                ImGui.TableSetupColumn(layers[column]);
            ImGui.TableHeadersRow();
            for (int row = 0; row < layers.Count; row++)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(layers[row]);
                for (int column = 0; column < layers.Count; column++)
                {
                    ImGui.TableSetColumnIndex(column + 1);
                    if (column < row)
                    {
                        ImGui.TextDisabled(" ");
                        continue;
                    }
                    long maskRow = masks[row];
                    long maskColumn = masks[column];
                    bool enabled = ((maskRow >> column) & 1L) != 0L && ((maskColumn >> row) & 1L) != 0L;
                    if (ImGui.Checkbox($"##cell{row}_{column}", ref enabled))
                    {
                        if (enabled)
                        {
                            masks[row] |= 1L << column;
                            masks[column] |= 1L << row;
                        }
                        else
                        {
                            masks[row] &= ~(1L << column);
                            masks[column] &= ~(1L << row);
                        }
                        _dirty = true;
                    }
                }
            }
            ImGui.EndTable();
        }
    }

    private void DrawRayTracingSettings(bool rtAvailable)
    {
        ImGui.TextUnformatted("Ray tracing");
        ImGui.Separator();
        if (!rtAvailable)
        {
            ImGui.TextDisabled("Ray tracing is unavailable on this device.");
            return;
        }
        ImGui.TextDisabled("Vulkan RT supported by the driver.");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Driver support does not imply dedicated RT cores. RTX branding is not required.");
        if (ImGui.Checkbox("Ray Tracing", ref _active.RayTracingEnabled))
        {
            _renderer.RayTracingEnabled = _active.RayTracingEnabled;
            _dirty = true;
        }
        if (!_active.RayTracingEnabled)
            return;
        if (ImGui.Checkbox("RT Reflections", ref _active.RayTracingReflectionsEnabled))
        {
            _renderer.RayTracingReflectionsEnabled = _active.RayTracingReflectionsEnabled;
            _dirty = true;
        }
        if (_active.RayTracingReflectionsEnabled)
        {
            if (ImGui.SliderFloat("RT reflection strength", ref _active.RayTracingReflectionStrength, 0f, 1f))
            {
                _renderer.RayTracingReflectionStrength = _active.RayTracingReflectionStrength;
                _dirty = true;
            }
            if (ImGui.SliderFloat("RT roughness limit", ref _active.RayTracingReflectionRoughnessLimit, 0.045f, 1f))
            {
                _renderer.RayTracingReflectionRoughnessLimit = _active.RayTracingReflectionRoughnessLimit;
                _dirty = true;
            }
            DrawRtQualityCombo("RT reflection quality", RayTracingQualityEffect.Reflections);
        }
        if (ImGui.SliderFloat("RT resolution scale", ref _active.RayTracingResolutionScale, 0.25f, 1f, "%.2f"))
        {
            _renderer.RayTracingResolutionScale = _active.RayTracingResolutionScale;
            _dirty = true;
        }
        if (ImGui.SliderFloat("RT ray bias", ref _active.RayTracingRayBias, 0.0001f, 0.1f, "%.4f"))
        {
            _renderer.RayTracingRayBias = _active.RayTracingRayBias;
            _dirty = true;
        }
        if (ImGui.SliderFloat("RT max distance", ref _active.RayTracingMaxDistance, 1f, 1000f))
        {
            _renderer.RayTracingMaxDistance = _active.RayTracingMaxDistance;
            _dirty = true;
        }
        int rtSamples = _active.RayTracingSamples;
        if (ImGui.SliderInt("RT samples", ref rtSamples, 1, 8))
        {
            _active.RayTracingSamples = rtSamples;
            _renderer.RayTracingSamples = rtSamples;
            _dirty = true;
        }
        bool adaptive = _active.RayTracingAdaptiveQuality;
        if (ImGui.Checkbox("RT adaptive quality", ref adaptive))
        {
            _active.RayTracingAdaptiveQuality = adaptive;
            _renderer.RayTracingAdaptiveQualityEnabled = adaptive;
            _dirty = true;
        }
    }

    private void DrawShadowSettings(bool rtAvailable)
    {
        ImGui.TextUnformatted("Shadows");
        ImGui.Separator();
        bool rtActive = rtAvailable && _active.RayTracingEnabled;
        ShadowMode mode = rtActive
            ? _active.ShadowMode
            : _active.ShadowMode == ShadowMode.RayTraced ? ShadowMode.Cascaded : _active.ShadowMode;
        if (DrawModeCombo("Shadow mode", mode, ["Off", "Cascaded", "Ray Traced"]) is { } picked)
        {
            _active.ShadowMode = picked;
            _renderer.ShadowMode = picked;
            _dirty = true;
            mode = rtActive ? picked : picked == ShadowMode.RayTraced ? ShadowMode.Cascaded : picked;
        }
        if (mode == ShadowMode.Off)
            return;
        float shadowIntensity = _active.ShadowIntensity;
        if (ImGui.SliderFloat("Shadow intensity", ref shadowIntensity, 0f, 3f))
        {
            _active.ShadowIntensity = shadowIntensity;
            _renderer.ShadowIntensity = shadowIntensity;
            _dirty = true;
        }
        if (mode == ShadowMode.RayTraced)
        {
            DrawRtQualityCombo("RT shadow quality", RayTracingQualityEffect.Shadows);
            return;
        }
        CascadedShadowSettings shadows = _active.Shadows;
        float strength = shadows.Strength;
        if (ImGui.SliderFloat("Shadow strength", ref strength, 0f, 1f))
        {
            _active.Shadows = shadows = shadows with { Strength = strength };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        int quality = (int)shadows.Quality;
        if (ImGui.Combo("Shadow quality", ref quality, "Low\0Medium\0High\0Soft (PCSS)\0"))
        {
            int resolution = quality == 0 ? 512 : quality == 1 ? 1024 : 2048;
            _active.Shadows = shadows = shadows with { Quality = (ShadowQuality)quality, Resolution = resolution };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        int resolutionIndex = shadows.Resolution == 128 ? 0 : shadows.Resolution == 256 ? 1 : shadows.Resolution == 512 ? 2 : shadows.Resolution == 1024 ? 3 : 4;
        if (ImGui.Combo("Cascade resolution", ref resolutionIndex, "128\0256\0512\01024\02048\0"))
        {
            _active.Shadows = shadows = shadows with { Resolution = 128 << resolutionIndex };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        float shadowDistance = shadows.Distance;
        if (ImGui.SliderFloat("Shadow distance", ref shadowDistance, 10f, 300f))
        {
            _active.Shadows = shadows = shadows with { Distance = shadowDistance };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        float splitLambda = shadows.SplitLambda;
        if (ImGui.SliderFloat("Cascade distribution", ref splitLambda, 0f, 1f))
        {
            _active.Shadows = shadows = shadows with { SplitLambda = splitLambda };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        float normalBias = shadows.NormalBias;
        if (ImGui.SliderFloat("Shadow normal bias", ref normalBias, 0f, 3f))
        {
            _active.Shadows = shadows = shadows with { NormalBias = normalBias };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        float receiverBias = shadows.ReceiverBias;
        if (ImGui.SliderFloat("Shadow receiver bias", ref receiverBias, 0f, 2f))
        {
            _active.Shadows = shadows = shadows with { ReceiverBias = receiverBias };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
        if (ImGui.SliderFloat("Shadow depth bias", ref _active.ShadowConstantBias, 0f, 4f))
        {
            _renderer.ShadowConstantBias = _active.ShadowConstantBias;
            _dirty = true;
        }
        if (ImGui.SliderFloat("Shadow slope bias", ref _active.ShadowSlopeBias, 0f, 4f))
        {
            _renderer.ShadowSlopeBias = _active.ShadowSlopeBias;
            _dirty = true;
        }
        if (shadows.Quality == ShadowQuality.Soft)
        {
            float angularRadius = shadows.AngularRadius;
            if (ImGui.SliderFloat("Sun angular radius", ref angularRadius, 0f, 0.05f, "%.4f rad"))
            {
                _active.Shadows = shadows = shadows with { AngularRadius = angularRadius };
                _renderer.ShadowSettings = shadows;
                _dirty = true;
            }
        }
        bool debugCascades = shadows.DebugCascades;
        if (ImGui.Checkbox("Show shadow cascades", ref debugCascades))
        {
            _active.Shadows = shadows = shadows with { DebugCascades = debugCascades };
            _renderer.ShadowSettings = shadows;
            _dirty = true;
        }
    }

    private void DrawGiSettings(bool rtAvailable)
    {
        ImGui.TextUnformatted("Global illumination");
        ImGui.Separator();
        bool rtActive = rtAvailable && _active.RayTracingEnabled;
        GlobalIlluminationMode mode = rtActive
            ? _active.GiMode
            : _active.GiMode == GlobalIlluminationMode.RayTraced ? GlobalIlluminationMode.ScreenSpace : _active.GiMode;
        if (DrawGiModeCombo(mode) is { } picked)
        {
            _active.GiMode = picked;
            _renderer.GiMode = picked;
            _dirty = true;
            mode = rtActive ? picked : picked == GlobalIlluminationMode.RayTraced ? GlobalIlluminationMode.ScreenSpace : picked;
        }
        switch (mode)
        {
            case GlobalIlluminationMode.Off:
                return;
            case GlobalIlluminationMode.RayTraced:
                DrawRtQualityCombo("RT GI quality", RayTracingQualityEffect.Gi);
                break;
            default:
                if (ImGui.SliderFloat("GI radius", ref _active.ScreenSpaceGiRadius, 0.25f, 4f))
                {
                    _renderer.ScreenSpaceGIRadius = _active.ScreenSpaceGiRadius;
                    _dirty = true;
                }
                break;
        }
        if (ImGui.SliderFloat("GI intensity", ref _active.ScreenSpaceGiIntensity, 0f, 2f))
        {
            _renderer.ScreenSpaceGIIntensity = _active.ScreenSpaceGiIntensity;
            _dirty = true;
        }
    }

    private ShadowMode? DrawModeCombo(string label, ShadowMode displayed, string[] names)
    {
        int index = (int)displayed;
        if (ImGui.Combo(label, ref index, names, names.Length) && index != (int)displayed)
            return (ShadowMode)index;
        return null;
    }

    private GlobalIlluminationMode? DrawGiModeCombo(GlobalIlluminationMode displayed)
    {
        string[] names = ["Off", "Screen Space", "Ray Traced"];
        int index = (int)displayed;
        if (ImGui.Combo("GI mode", ref index, names, names.Length) && index != (int)displayed)
            return (GlobalIlluminationMode)index;
        return null;
    }

    private void DrawRtQualityCombo(string label, RayTracingQualityEffect effect)
    {
        RayTracingQualityPreset current = effect switch
        {
            RayTracingQualityEffect.Shadows => _active.RayTracingShadowQuality,
            RayTracingQualityEffect.Reflections => _active.RayTracingReflectionQuality,
            _ => _active.RayTracingGiQuality,
        };
        string[] names = ["Low", "Medium", "High", "Ultra"];
        int index = (int)current;
        if (!ImGui.Combo(label, ref index, names, names.Length) || index == (int)current)
            return;
        RayTracingQualityPreset preset = (RayTracingQualityPreset)index;
        switch (effect)
        {
            case RayTracingQualityEffect.Shadows:
                _active.RayTracingShadowQuality = preset;
                _renderer.RayTracingShadowQuality = preset;
                break;
            case RayTracingQualityEffect.Reflections:
                _active.RayTracingReflectionQuality = preset;
                _renderer.RayTracingReflectionQuality = preset;
                break;
            default:
                _active.RayTracingGiQuality = preset;
                _renderer.RayTracingGiQuality = preset;
                break;
        }
        _dirty = true;
    }

    private void Save()
    {
        if (_playing || !_dirty)
            return;
        _dirty = false;
        try
        {
            _settings.Save(_path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed class SceneSettingsPanel : EditorPanel
{
    private readonly EditorContext _context;
    private readonly RendererModule _renderer;
    private System.Numerics.Vector4 _skyColor;
    private System.Numerics.Vector3 _sunDirection;
    private string? _sunLightName;
    private bool _sunLightFound;

    public override string Title => "Scene Settings";

    public SceneSettingsPanel(EditorContext context, RendererModule renderer)
    {
        _context = context;
        _renderer = renderer;
        IsOpen = false;
        Vector4 sky = renderer.SkyColor;
        _skyColor = new System.Numerics.Vector4(sky.X, sky.Y, sky.Z, sky.W);
    }

    public override void Draw()
    {
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        Scene.Scene scene = _context.Document.Scene;
        SyncFromScene(scene);

        string[] skyboxModes = ["Solid color", "Procedural"];
        int modeIndex = scene.SkyboxMode == SkyboxMode.Procedural ? 1 : 0;
        if (ImGui.Combo("Skybox", ref modeIndex, skyboxModes, skyboxModes.Length))
            scene.SkyboxMode = modeIndex == 1 ? SkyboxMode.Procedural : SkyboxMode.SolidColor;

        if (scene.SkyboxMode == SkyboxMode.SolidColor)
        {
            if (ImGui.ColorEdit4("Sky color", ref _skyColor))
            {
                scene.SkyColor = new Vector4(_skyColor.X, _skyColor.Y, _skyColor.Z, _skyColor.W);
                _renderer.SkyColor = scene.SkyColor;
            }
        }
        else
        {
            if (_sunLightFound)
            {
                ImGui.TextDisabled($"Sun follows directional light \"{_sunLightName}\".");
                ImGui.TextDisabled("Rotate it to move the sun: high - day, at the horizon - morning or evening, below - night.");
            }
            else
            {
                ImGui.TextDisabled("No directional light in the scene; using a manual sun direction.");
                if (ImGui.DragFloat3("Sun direction", ref _sunDirection, 0.005f, -1f, 1f))
                {
                    Vector3 direction = new(_sunDirection.X, _sunDirection.Y, _sunDirection.Z);
                    if (direction.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon)
                    {
                        direction = direction.Normalized;
                        scene.SunDirection = direction;
                        _sunDirection = new System.Numerics.Vector3(direction.X, direction.Y, direction.Z);
                    }
                }
            }

            ImGui.Separator();
            bool cloudsEnabled = scene.CloudsEnabled;
            if (ImGui.Checkbox("Clouds", ref cloudsEnabled))
                scene.CloudsEnabled = cloudsEnabled;
            if (scene.CloudsEnabled)
            {
                int presetIndex = Array.IndexOf(CloudPresets.Names, scene.CloudPreset);
                if (ImGui.Combo("Preset", ref presetIndex, CloudPresets.Names, CloudPresets.Names.Length)
                    && presetIndex >= 0 && presetIndex < CloudPresets.Names.Length)
                {
                    scene.CloudPreset = CloudPresets.Names[presetIndex];
                    CloudPresets.Settings preset = CloudPresets.Get(scene.CloudPreset);
                    scene.CloudCoverage = preset.Coverage;
                    scene.CloudDensity = preset.Density;
                }
                System.Numerics.Vector3 cloudVector = new(scene.CloudCoverage, scene.CloudDensity, scene.CloudWindSpeed);
                if (ImGui.SliderFloat("Coverage", ref cloudVector.X, 0f, 1f)
                    | ImGui.SliderFloat("Density", ref cloudVector.Y, 0.1f, 2f)
                    | ImGui.SliderFloat("Wind speed", ref cloudVector.Z, 0f, 2f))
                {
                    scene.CloudCoverage = cloudVector.X;
                    scene.CloudDensity = cloudVector.Y;
                    scene.CloudWindSpeed = cloudVector.Z;
                }
            }
        }
        ImGui.End();
    }

    private void SyncFromScene(Scene.Scene scene)
    {
        Vector4 sceneSky = scene.SkyColor;
        if (!sceneSky.Equals(new Vector4(_skyColor.X, _skyColor.Y, _skyColor.Z, _skyColor.W)))
            _skyColor = new System.Numerics.Vector4(sceneSky.X, sceneSky.Y, sceneSky.Z, sceneSky.W);
        Vector3 sceneSun = scene.SunDirection;
        if (!sceneSun.Equals(new Vector3(_sunDirection.X, _sunDirection.Y, _sunDirection.Z)))
            _sunDirection = new System.Numerics.Vector3(sceneSun.X, sceneSun.Y, sceneSun.Z);
        _sunLightFound = false;
        _sunLightName = null;
        foreach (GameObject gameObject in scene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            Engine.Scene.Light? light = gameObject.GetComponent<Engine.Scene.Light>();
            if (light is { Kind: LightKind.Directional })
            {
                _sunLightFound = true;
                _sunLightName = gameObject.Name;
                break;
            }
        }
    }
}
