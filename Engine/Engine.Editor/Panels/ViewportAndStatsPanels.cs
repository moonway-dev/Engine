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

    internal bool Navigating { get; set; }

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
        {
            Navigating |= IsHovered && ImGui.IsMouseDown(ImGuiMouseButton.Right);
            ImGui.BeginDisabled(Navigating);
            DrawTransformOverlay();
            ImGui.EndDisabled();
        }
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
        if (!Navigating && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && localScale)
            ImGui.SetTooltip("Scale uses local axes.");
        ImGui.SameLine(0f, 6f);
        ImGui.TextDisabled("|");
        ImGui.SameLine(0f, 5f);
        DrawGizmoButton(_editorContext);
        ImGui.EndGroup();
        System.Numerics.Vector2 cardMaximum = ImGui.GetItemRectMax() + new System.Numerics.Vector2(4f, 4f);
        System.Numerics.Vector2 cardMinimum = ImGui.GetItemRectMin() - new System.Numerics.Vector2(4f, 4f);
        System.Numerics.Vector2 mouse = ImGui.GetMousePos();
        OverlayItemActive = !Navigating && mouse.X >= cardMinimum.X && mouse.X <= cardMaximum.X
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
            DrawGpuMemoryHeaps();
        }
        if (ImGui.CollapsingHeader("Geometry", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextUnformatted($"Render items / lights: {_renderer.Items.Count} / {_renderer.Lights.Count} ({_renderer.ActiveLights.Count} active)");
            ImGui.TextUnformatted($"Source: {_renderer.SceneSourceVertexCount:N0} vertices / {_renderer.SceneSourceTriangleCount:N0} triangles");
            ImGui.TextUnformatted($"Submitted triangles: Scene {_renderer.SceneDrawnTriangleCount:N0}, Game {_renderer.GameDrawnTriangleCount:N0}, Shadow {_renderer.ShadowDrawnTriangleCount:N0}");
            ImGui.TextUnformatted($"Drawn objects: Scene {_renderer.SceneDrawnObjects}, Game {_renderer.GameDrawnObjects}, Shadow {_renderer.ShadowDrawnObjects}; culled {_renderer.CulledObjects}");
            VirtualizedGeometrySettings geometry = _renderer.VirtualizedGeometry;
            ImGui.TextUnformatted($"Virtualized geometry: {(geometry.Enabled ? "on" : "off")}, preset {geometry.Preset}, {geometry.MaxPixelsPerEdge:F2} px/edge, pool {geometry.StreamingPoolSizeMiB} MiB, {(geometry.ForcedClusterLevel < 0 ? "auto cut" : $"forced cut {geometry.ForcedClusterLevel}")}");
            if (geometry.Enabled)
            {
                ImGui.TextUnformatted(_renderer.VirtualGeometryActive
                    ? $"Cluster pass: {_renderer.VirtualGeometryDrawnItems:N0} items / {_renderer.VirtualGeometryVisibleClusters:N0} clusters / {_renderer.VirtualGeometryDrawnTriangles:N0} triangles"
                    : "Cluster pass: no visible cluster meshes");
            }
            if (_renderer.RayTracingAvailable)
            {
                ImGui.TextUnformatted($"RT geometry: BLAS builds {_renderer.BottomLevelBuilds}, refits {_renderer.RtBottomLevelRefits}, TLAS builds {_renderer.RtTopLevelBuilds}, updates {_renderer.RtTopLevelUpdates}, trace skips {_renderer.RtTraceSkipCount}");
                ImGui.TextUnformatted(_renderer.RtPendingGeometryBuilds > 0
                    ? $"RT geometry queue: {_renderer.RtPendingGeometryBuilds} mesh(es) pending, last build {_renderer.LastRtGeometryBuildMilliseconds:F2} ms"
                    : $"RT geometry queue: empty, last build {_renderer.LastRtGeometryBuildMilliseconds:F2} ms");
            }
        }
        if (ImGui.CollapsingHeader("Assets", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextUnformatted($"Pending / failed meshes: {_renderer.LoadingMeshCount} / {_renderer.FailedMeshCount}");
            if (_context.ModelAssets is { } assets)
            {
                ImGui.TextUnformatted($"Estimated texture memory: {EditorMemoryFormat.MiB(assets.SharedTextureMemoryBytes)}");
                DrawTextureBudgetMode(assets);
                ImGui.TextUnformatted($"Import/cache: {assets.LastMeshImportMilliseconds:F1} ms ({(assets.LastMeshCacheHit ? "cache hit" : "source")})");
                ImGui.TextUnformatted($"Mesh GPU upload: {assets.LastMeshUploadMilliseconds:F1} ms");
                ImGui.TextUnformatted($"Cluster sets: {assets.ClusterSetCount} uploaded {assets.UploadedClusterSets}, building {assets.GeneratingClusterBuilds}, pending upload {assets.PendingClusterUploads}");
                ImGui.TextUnformatted($"Cluster build: {assets.LastClusterBuildMilliseconds:F1} ms ({(assets.LastClusterCacheHit ? "cache hit" : "source")}), upload {assets.LastClusterUploadMilliseconds:F2} ms");
                ImGui.TextUnformatted($"Cluster memory: {assets.ResidentClusterBytes / (1024.0 * 1024.0):F1} MiB resident");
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

    private void DrawGpuMemoryHeaps()
    {
        ImGui.SeparatorText("GPU memory heaps");
        IReadOnlyList<GpuMemoryHeapBudget>? heaps = _context.ModelAssets?.GpuMemoryBudgets;
        if (heaps is null || heaps.Count == 0)
        {
            ImGui.TextDisabled("GPU memory heap budgets are unavailable.");
            return;
        }
        if (!ImGui.BeginTable("gpu_memory_heaps", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Heap");
        ImGui.TableSetupColumn("Driver budget");
        ImGui.TableSetupColumn("Total process usage");
        ImGui.TableHeadersRow();
        foreach (GpuMemoryHeapBudget heap in heaps)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{heap.HeapIndex} ({heap.Kind})");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(EditorMemoryFormat.MiB(heap.BudgetBytes));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(EditorMemoryFormat.MiB(heap.UsedBytes));
        }
        ImGui.EndTable();
    }

    private static void DrawTextureBudgetMode(Engine.Assets.AssetDatabase assets) =>
        ImGui.TextUnformatted($"Texture budget: {EditorMemoryFormat.BudgetMode(assets)}");

    private static string YesNo(bool value) => value ? "yes" : "no";
}

internal static class EditorMemoryFormat
{
    public static string MiB(long bytes) => $"{bytes / (1024.0 * 1024.0):N1} MiB";

    public static string MiB(ulong bytes) => $"{bytes / (1024.0 * 1024.0):N1} MiB";

    public static string BudgetMode(Engine.Assets.AssetDatabase assets)
    {
        if (assets.ConfiguredTextureMemoryBudgetMiB != 0)
            return $"Manual ({assets.ConfiguredTextureMemoryBudgetMiB:N0} MiB hard cap)";

        string effectiveLimit = assets.TextureMemoryBudgetBytes == long.MaxValue
            ? "no fixed engine cap"
            : $"{MiB(assets.TextureMemoryBudgetBytes)} fallback hard cap";
        return $"Auto ({effectiveLimit}; recommended fallback {MiB(assets.RecommendedTextureMemoryBudgetBytes)})";
    }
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
    private static readonly (TemporalUpscaler Mode, string Label)[] TemporalUpscalers =
    [
        (TemporalUpscaler.Native, "Native"),
        (TemporalUpscaler.Dlss, "DLSS Super Resolution"),
        (TemporalUpscaler.Fsr, "FSR Upscaling"),
    ];
    private static readonly (TemporalQuality Mode, string Label)[] TemporalQualities =
    [
        (TemporalQuality.Quality, "Quality"),
        (TemporalQuality.Balanced, "Balanced"),
        (TemporalQuality.Performance, "Performance"),
        (TemporalQuality.UltraPerformance, "Ultra Performance"),
        (TemporalQuality.NativeAA, "Native AA"),
    ];
    private static readonly (FrameGenerationMode Mode, string Label)[] FrameGenerationModes =
    [
        (FrameGenerationMode.Off, "Off"),
        (FrameGenerationMode.Dlss, "DLSS Frame Generation (2x)"),
        (FrameGenerationMode.Fsr, "FSR Frame Generation (2x)"),
        (FrameGenerationMode.Dlss3X, "DLSS Multi Frame Generation (3x)"),
        (FrameGenerationMode.Dlss4X, "DLSS Multi Frame Generation (4x)"),
        (FrameGenerationMode.DlssDynamic, "DLSS Dynamic Multi Frame Generation"),
        (FrameGenerationMode.Dlss5X, "DLSS Multi Frame Generation (5x)"),
        (FrameGenerationMode.Dlss6X, "DLSS Multi Frame Generation (6x)"),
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
            DrawTextureSettings();
            DrawAntialiasingSettings();
            if (ImGui.SliderFloat("Exposure", ref _active.Exposure, 0.1f, 4f))
            {
                _renderer.Exposure = _active.Exposure;
                _dirty = true;
            }
            DrawRayTracingSettings(rtAvailable);
            DrawShadowSettings(rtAvailable);
            DrawReflectionSettings(rtAvailable);
            DrawAmbientOcclusionSettings(rtAvailable);
            DrawGiSettings(rtAvailable);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Virtualized geometry"))
        {
            DrawVirtualizedGeometrySettings();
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
        if (ImGui.BeginTabItem("Other"))
        {
            DrawTemporalSettings();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        ImGui.PopStyleColor();
        Save();
        ImGui.End();
    }

    private void DrawTextureSettings()
    {
        ImGui.TextUnformatted("Texture memory");
        if (Assets is { } assets)
        {
            ImGui.TextUnformatted($"Estimated GPU memory used by textures: {EditorMemoryFormat.MiB(assets.SharedTextureMemoryBytes)}");
            int budget = _active.TextureMemoryBudgetMiB;
            string budgetMode = budget > 0 ? "Manual limit"
                : assets.TextureMemoryBudgetBytes == long.MaxValue ? "Automatic (adjusts to available GPU memory)"
                : $"Automatic (estimated limit: {EditorMemoryFormat.MiB(assets.TextureMemoryBudgetBytes)})";
            ImGui.TextUnformatted($"Texture memory limit: {budgetMode}");
            if (ImGui.InputInt("Manual limit (MiB; 0 for automatic)", ref budget))
            {
                budget = Math.Clamp(budget, 0, 1048576);
                if (budget == 0 || (long)budget * 1024 * 1024 >= assets.SharedTextureMemoryBytes)
                {
                    assets.ApplyTextureSettings(budget, _active.TextureTwoChannelNormals);
                    _active.TextureMemoryBudgetMiB = budget;
                    _dirty = true;
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Leave at 0 to adjust texture detail as available GPU memory changes. A manual limit cannot be lower than current texture use.");
            if (ImGui.Checkbox("Optimize compression for normal maps", ref _active.TextureTwoChannelNormals))
            {
                assets.TextureTwoChannelNormals = _active.TextureTwoChannelNormals;
                _dirty = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Normal maps add detail to how surfaces are lit. This option stores two channels (BC5) instead of all channels (BC7). Leave it off if your materials use extra data packed into those maps.");
        }
        ImGui.Separator();
    }

    private void DrawTemporalSettings()
    {
        ImGui.TextUnformatted("Temporal rendering");
        ImGui.TextWrapped("Project requests are saved for Player builds, even when this device cannot run them. The offscreen editor preview does not generate frames.");
        ImGui.Separator();

        TemporalSettings requested = _active.Temporal;
        bool rayReconstruction = requested.RayReconstruction;
        TemporalUpscaler upscaler = DrawTemporalChoice("Requested upscaler", requested.Upscaler, TemporalUpscalers);
        TemporalQuality quality = DrawTemporalChoice("Requested quality", requested.Quality, TemporalQualities);
        FrameGenerationMode frameGeneration = DrawTemporalChoice("Requested frame generation", requested.FrameGeneration, FrameGenerationModes);
        ImGui.Checkbox("Request DLSS Ray Reconstruction", ref rayReconstruction);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Ray Reconstruction requires DLSS and a compatible ray-traced reflections configuration.");
        TemporalSettings updated = new(upscaler, quality, frameGeneration, rayReconstruction);
        if (updated != requested)
        {
            _active.Temporal = updated;
            _renderer.TemporalSettings = updated;
            _dirty = true;
        }
        if (_playing)
            ImGui.TextDisabled("Changes during play mode are temporary.");

        ImGui.SeparatorText("Editor preview");
        ImGui.TextUnformatted(TemporalLabel(_renderer.ActiveUpscaler, TemporalUpscalers));
        ImGui.SameLine();
        ImGui.TextDisabled(_renderer.RayReconstructionActive ? "Ray Reconstruction active" : "Ray Reconstruction off");
        ImGui.TextDisabled("Frame Generation runs in a separate Player window, not in this preview.");

        ImGui.SeparatorText("Adapter capabilities");
        if (_renderer.GraphicsAdapter is not { } adapter)
        {
            ImGui.TextDisabled("No graphics adapter is initialized.");
            return;
        }
        string api = adapter.Backend switch
        {
            GraphicsBackend.DirectX12 => "DX12",
            GraphicsBackend.DirectX11 => "DX11",
            _ => adapter.Backend.ToString(),
        };
        ImGui.TextColored(EditorTheme.MutedText, api);
        DrawTemporalCapabilities("dlss_capabilities", "DLSS Super Resolution", TemporalFeature.DlssSuperResolution,
            TemporalFeature.DlssFrameGeneration, rayReconstruction: true);
        DrawTemporalCapabilities("fsr_capabilities", "AMD FSR Upscaling", TemporalFeature.FsrUpscaling,
            TemporalFeature.FsrFrameGeneration, rayReconstruction: false);
    }

    private void DrawTemporalCapabilities(string table, string upscaleLabel, TemporalFeature upscale, TemporalFeature generation, bool rayReconstruction)
    {
        bool fsr = generation == TemporalFeature.FsrFrameGeneration;
        if (!ImGui.BeginTable(table, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Feature", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize("Check in Player").X + 24f);
        DrawTemporalSupport(upscaleLabel, _renderer.GetTemporalSupport(upscale));
        if (rayReconstruction)
            DrawTemporalSupport("DLSS Ray Reconstruction", _renderer.GetTemporalSupport(TemporalFeature.DlssRayReconstruction));
        foreach (var (mode, label) in FrameGenerationModes)
        {
            if (mode == FrameGenerationMode.Off || (mode == FrameGenerationMode.Fsr) != fsr)
                continue;
            DrawTemporalSupport(fsr ? "AMD " + label : label, _renderer.GetTemporalSupport(generation, mode), playerCheck: true);
        }
        ImGui.EndTable();
    }

    private static T DrawTemporalChoice<T>(string label, T value, (T Mode, string Label)[] options) where T : struct, Enum
    {
        if (!ImGui.BeginCombo(label, TemporalLabel(value, options)))
            return value;
        T result = value;
        foreach (var (mode, name) in options)
        {
            bool selected = EqualityComparer<T>.Default.Equals(value, mode);
            if (ImGui.Selectable(name, selected))
                result = mode;
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
        ImGui.EndCombo();
        return result;
    }

    private static string TemporalLabel<T>(T value, (T Mode, string Label)[] options) where T : struct, Enum
    {
        foreach (var (mode, label) in options)
        {
            if (EqualityComparer<T>.Default.Equals(value, mode))
                return label;
        }
        return value.ToString();
    }

    private static void DrawTemporalSupport(string label, TemporalFeatureSupport support, bool playerCheck = false)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(label);
        if (support.Supported && !string.IsNullOrWhiteSpace(support.Implementation))
            ImGui.TextDisabled(support.Implementation);
        ImGui.TableNextColumn();
        string status = !support.Supported ? "Unavailable" : playerCheck ? "Check in Player" : "Available";
        ImGui.TextColored(!support.Supported ? EditorTheme.MutedText : playerCheck ? EditorTheme.Warning : EditorTheme.Success, status);
        if (!string.IsNullOrWhiteSpace(support.Reason) && ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
            ImGui.TextUnformatted(support.Reason);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    private void UpdatePlayModeState()
    {
        bool playing = _playMode is { State: not EditorPlayState.Stopped };
        if (playing && !_lastPlaying)
        {
            _settingsBeforePlay = _settings.Clone();
            _rendererBeforePlay = ProjectSettings.FromRenderer(_renderer, _settings.VSync, Assets);
        }
        else if (!playing && _lastPlaying)
        {
            if (_rendererBeforePlay is not null)
                _rendererBeforePlay.ApplyTo(_renderer, Assets);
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
            ProjectSettings snapshot = ProjectSettings.FromRenderer(_renderer, _settings.VSync, Assets);
            _display.CopyFrom(snapshot);
            _active = _display;
        }
        else
        {
            _active = _settings;
        }
    }

    private static readonly (VirtualizedGeometryPreset Preset, string Label)[] VirtualizedGeometryPresets =
    [
        (VirtualizedGeometryPreset.Low, "Low"),
        (VirtualizedGeometryPreset.Medium, "Medium"),
        (VirtualizedGeometryPreset.High, "High"),
        (VirtualizedGeometryPreset.Ultra, "Ultra"),
        (VirtualizedGeometryPreset.Custom, "Custom"),
    ];

    private void DrawVirtualizedGeometrySettings()
    {
        ImGui.TextDisabled("Virtualized geometry draws clustered meshes, selected per frame by their projected error.");
        ImGui.Separator();
        VirtualizedGeometrySettings geometry = _active.VirtualizedGeometry;
        bool changed = false;

        bool enabled = geometry.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
        {
            geometry = geometry with { Enabled = enabled };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off draws every mesh at its full source resolution.");

        int presetIndex = Array.FindIndex(VirtualizedGeometryPresets, option => option.Preset == geometry.Preset);
        if (ImGui.Combo("Preset", ref presetIndex, "Low\0Medium\0High\0Ultra\0Custom\0"))
        {
            VirtualizedGeometryPreset picked = VirtualizedGeometryPresets[Math.Clamp(presetIndex, 0, VirtualizedGeometryPresets.Length - 1)].Preset;
            geometry = picked == VirtualizedGeometryPreset.Custom
                ? geometry with { Preset = picked }
                : VirtualizedGeometrySettings.ForPreset(picked) with { Enabled = geometry.Enabled };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A preset fills every value below. Custom keeps them editable by hand.");

        bool custom = geometry.Preset == VirtualizedGeometryPreset.Custom;
        if (!custom && !geometry.MatchesPreset(geometry.Preset) && ImGui.Button("Apply preset defaults"))
        {
            geometry = VirtualizedGeometrySettings.ForPreset(geometry.Preset) with { Enabled = geometry.Enabled };
            changed = true;
        }
        if (!custom)
            ImGui.TextDisabled($"Preset {geometry.Preset} is applied. Select Custom to edit the values by hand.");
        ImGui.BeginDisabled(!custom);

        ImGui.TextDisabled("Detail");
        ImGui.SetNextItemWidth(240f);
        float pixelsPerEdge = geometry.MaxPixelsPerEdge;
        if (ImGui.SliderFloat("Max pixels per edge", ref pixelsPerEdge,
            VirtualizedGeometrySettings.MinimumPixelsPerEdge, VirtualizedGeometrySettings.MaximumPixelsPerEdge, "%.2f"))
        {
            geometry = geometry with { MaxPixelsPerEdge = pixelsPerEdge };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Screen size at which a cluster stops being subdivided. Smaller keeps detail longer and costs more.");
        ImGui.SetNextItemWidth(240f);
        float fullDetail = geometry.FullDetailDistance;
        if (ImGui.SliderFloat("Full detail distance", ref fullDetail, 0f, VirtualizedGeometrySettings.MaximumFullDetailDistance))
        {
            geometry = geometry with { FullDetailDistance = fullDetail };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Meshes closer than this always draw their finest clusters. Zero switches to the screen size metric only.");
        ImGui.SetNextItemWidth(240f);
        int trianglesPerCluster = geometry.TrianglesPerCluster;
        if (ImGui.SliderInt("Triangles per cluster", ref trianglesPerCluster,
            VirtualizedGeometrySettings.MinimumTrianglesPerCluster, VirtualizedGeometrySettings.MaximumTrianglesPerCluster))
        {
            geometry = geometry with { TrianglesPerCluster = trianglesPerCluster };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Upper bound on the triangles a single cluster holds. Changed values require rebuilding the cluster cache.");
        ImGui.SetNextItemWidth(240f);
        int clustersPerGroup = geometry.ClustersPerGroup;
        if (ImGui.SliderInt("Clusters per group", ref clustersPerGroup,
            VirtualizedGeometrySettings.MinimumClustersPerGroup, VirtualizedGeometrySettings.MaximumClustersPerGroup))
        {
            geometry = geometry with { ClustersPerGroup = clustersPerGroup };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("How many clusters the parent level merges into one, which sets the depth of the cluster tree.");
        ImGui.SetNextItemWidth(240f);
        float proxyPercent = geometry.ProxyTrianglePercent;
        if (ImGui.SliderFloat("Proxy triangles (%)", ref proxyPercent, 0f, 100f))
        {
            geometry = geometry with { ProxyTrianglePercent = proxyPercent };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Share of the source triangles kept for the fallback mesh used by ray tracing and unsupported devices.");
        bool preserveArea = geometry.PreserveArea;
        if (ImGui.Checkbox("Preserve area", ref preserveArea))
        {
            geometry = geometry with { PreserveArea = preserveArea };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Area weighted simplification, which keeps flat and thin features from collapsing early.");

        ImGui.Separator();
        ImGui.TextDisabled("Streaming");
        ImGui.SetNextItemWidth(240f);
        int poolSize = geometry.StreamingPoolSizeMiB;
        if (ImGui.SliderInt("Streaming pool (MiB)", ref poolSize,
            VirtualizedGeometrySettings.MinimumStreamingPoolMiB, VirtualizedGeometrySettings.MaximumStreamingPoolMiB))
        {
            geometry = geometry with { StreamingPoolSizeMiB = poolSize };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Device memory reserved for resident cluster data. Clusters beyond it fall back to coarser levels.");
        ImGui.SetNextItemWidth(240f);
        float uploadBudget = geometry.UploadBudgetMs;
        if (ImGui.SliderFloat("Upload budget (ms)", ref uploadBudget, 0f, VirtualizedGeometrySettings.MaximumBudgetMilliseconds))
        {
            geometry = geometry with { UploadBudgetMs = uploadBudget };
            changed = true;
        }
        ImGui.SetNextItemWidth(240f);
        float buildBudget = geometry.BuildBudgetMs;
        if (ImGui.SliderFloat("Build budget (ms)", ref buildBudget, 0f, VirtualizedGeometrySettings.MaximumBudgetMilliseconds))
        {
            geometry = geometry with { BuildBudgetMs = buildBudget };
            changed = true;
        }

        ImGui.Separator();
        ImGui.TextDisabled("Tessellation and displacement");
        bool tessellation = geometry.Tessellation;
        if (ImGui.Checkbox("Tessellation", ref tessellation))
        {
            geometry = geometry with { Tessellation = tessellation };
            changed = true;
        }
        if (geometry.Tessellation)
        {
            ImGui.SetNextItemWidth(240f);
            float dicingRate = geometry.DicingRate;
            if (ImGui.SliderFloat("Dicing rate", ref dicingRate,
                VirtualizedGeometrySettings.MinimumDicingRate, VirtualizedGeometrySettings.MaximumDicingRate, "%.2f"))
            {
                geometry = geometry with { DicingRate = dicingRate };
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Size of the tessellated patches relative to the cluster. Higher values cut more, smaller triangles.");
            ImGui.SetNextItemWidth(240f);
            float displacementScale = geometry.DisplacementScale;
            if (ImGui.SliderFloat("Displacement scale", ref displacementScale, 0f, VirtualizedGeometrySettings.MaximumDisplacementLimit))
            {
                geometry = geometry with { DisplacementScale = displacementScale };
                changed = true;
            }
            ImGui.SetNextItemWidth(240f);
            float maxDisplacement = geometry.MaxDisplacement;
            if (ImGui.SliderFloat("Max displacement", ref maxDisplacement, 0f, VirtualizedGeometrySettings.MaximumDisplacementLimit))
            {
                geometry = geometry with { MaxDisplacement = maxDisplacement };
                changed = true;
            }
        }

        ImGui.EndDisabled();
        ImGui.Separator();
        ImGui.TextDisabled("Debug");
        int maximumCut = Math.Min(_renderer.VirtualGeometryMaximumCut, VirtualizedGeometrySettings.MaximumForcedClusterLevel);
        int forcedCut = Math.Min(geometry.ForcedClusterLevel, maximumCut);
        ImGui.BeginDisabled(!geometry.Enabled || (maximumCut == 0 && geometry.ForcedClusterLevel < 0));
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderInt("Force cluster cut", ref forcedCut, -1, maximumCut, forcedCut < 0 ? "auto" : "%d"))
        {
            geometry = geometry with { ForcedClusterLevel = forcedCut };
            changed = true;
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(maximumCut == 0 ? "No visible mesh has multiple cluster levels."
                : "Auto uses projected error. Level 0 is the coarsest cut.");

        if (changed)
            ApplyVirtualizedGeometry(geometry);
    }

    private void ApplyVirtualizedGeometry(VirtualizedGeometrySettings settings)
    {
        _active.VirtualizedGeometry = settings.Normalized();
        _renderer.VirtualizedGeometry = _active.VirtualizedGeometry;
        if (Assets is { } assets)
        {
            assets.ApplyVirtualizedGeometrySettings(_active.VirtualizedGeometry);
        }
        _dirty = true;
    }

    public Engine.Assets.AssetDatabase? Assets { get; set; }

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
        ImGui.TextDisabled("Ray tracing is supported by the driver.");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Driver support does not imply dedicated RT cores. RTX branding is not required.");
        if (ImGui.Checkbox("Ray Tracing", ref _active.RayTracingEnabled))
        {
            _renderer.RayTracingEnabled = _active.RayTracingEnabled;
            _dirty = true;
        }
        if (!_active.RayTracingEnabled)
            return;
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

    private void DrawReflectionSettings(bool rtAvailable)
    {
        ImGui.TextUnformatted("Reflections");
        ImGui.Separator();
        int selectedMode = (int)_active.ReflectionMode;
        if (ImGui.Combo("Method", ref selectedMode, "Off\0Screen Space (SSR)\0Ray Traced (RTR)\0"))
        {
            ReflectionMode mode = Enum.IsDefined((ReflectionMode)selectedMode)
                ? (ReflectionMode)selectedMode
                : ReflectionMode.ScreenSpace;
            _active.ReflectionMode = mode;
            _active.RayTracingReflectionsEnabled = mode == ReflectionMode.RayTraced;
            _active.ScreenSpaceReflectionsEnabled = mode == ReflectionMode.ScreenSpace;
            _renderer.ReflectionMode = mode;
            _dirty = true;
        }
        if (_active.ReflectionMode == ReflectionMode.ScreenSpace)
        {
            if (ImGui.SliderFloat("SSR intensity", ref _active.ScreenSpaceReflectionIntensity, 0f, 2f))
            {
                _renderer.ScreenSpaceReflectionIntensity = _active.ScreenSpaceReflectionIntensity;
                _dirty = true;
            }
            if (ImGui.SliderFloat("SSR max distance", ref _active.ScreenSpaceReflectionMaxDistance, 1f, 500f))
            {
                _renderer.ScreenSpaceReflectionMaxDistance = _active.ScreenSpaceReflectionMaxDistance;
                _dirty = true;
            }
            if (ImGui.SliderFloat("SSR thickness", ref _active.ScreenSpaceReflectionThickness, 0.01f, 2f))
            {
                _renderer.ScreenSpaceReflectionThickness = _active.ScreenSpaceReflectionThickness;
                _dirty = true;
            }
            if (ImGui.SliderInt("SSR steps", ref _active.ScreenSpaceReflectionSteps, 8, 128))
            {
                _renderer.ScreenSpaceReflectionSteps = _active.ScreenSpaceReflectionSteps;
                _dirty = true;
            }
            if (ImGui.SliderFloat("SSR roughness limit", ref _active.ScreenSpaceReflectionRoughnessLimit, 0.045f, 1f))
            {
                _renderer.ScreenSpaceReflectionRoughnessLimit = _active.ScreenSpaceReflectionRoughnessLimit;
                _dirty = true;
            }
        }
        else if (_active.ReflectionMode == ReflectionMode.RayTraced)
        {
            bool rtActive = rtAvailable && _active.RayTracingEnabled;
            if (!rtActive)
                ImGui.TextDisabled("Ray Traced Reflections are unavailable while ray tracing is disabled.");
            ImGui.BeginDisabled(!rtActive);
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
            ImGui.EndDisabled();
        }
    }

    private void DrawAmbientOcclusionSettings(bool rtAvailable)
    {
        ImGui.TextUnformatted("Ambient Occlusion");
        ImGui.Separator();
        bool rtActive = rtAvailable && _active.RayTracingEnabled;
        AmbientOcclusionMode displayed = !rtActive && _active.AmbientOcclusionMode == AmbientOcclusionMode.RayTraced
            ? AmbientOcclusionMode.ScreenSpace
            : _active.AmbientOcclusionMode;
        if (DrawAoModeCombo(displayed) is { } picked)
        {
            _active.AmbientOcclusionMode = picked;
            _renderer.AmbientOcclusionMode = picked;
            _dirty = true;
            displayed = rtActive ? picked : picked == AmbientOcclusionMode.RayTraced ? AmbientOcclusionMode.ScreenSpace : picked;
        }
        if (_active.AmbientOcclusionMode == AmbientOcclusionMode.ScreenSpace || (!rtActive && _active.AmbientOcclusionMode == AmbientOcclusionMode.RayTraced))
        {
            if (!_renderer.AmbientOcclusionAvailable)
                ImGui.TextDisabled("Screen-space ambient occlusion requires compute support.");
            if (ImGui.SliderFloat("SSAO intensity", ref _active.ScreenSpaceAoIntensity, 0f, 2f))
            {
                _renderer.ScreenSpaceAoIntensity = _active.ScreenSpaceAoIntensity;
                _dirty = true;
            }
            if (ImGui.SliderFloat("SSAO radius", ref _active.ScreenSpaceAoRadius, 0.05f, 5f))
            {
                _renderer.ScreenSpaceAoRadius = _active.ScreenSpaceAoRadius;
                _dirty = true;
            }
            if (ImGui.SliderInt("SSAO samples", ref _active.ScreenSpaceAoSamples, 4, 64))
            {
                _renderer.ScreenSpaceAoSamples = _active.ScreenSpaceAoSamples;
                _dirty = true;
            }
        }
        else if (_active.AmbientOcclusionMode == AmbientOcclusionMode.RayTraced)
        {
            if (ImGui.SliderFloat("RTAO intensity", ref _active.RayTracedAoIntensity, 0f, 2f))
            {
                _renderer.RayTracedAoIntensity = _active.RayTracedAoIntensity;
                _dirty = true;
            }
            if (ImGui.SliderFloat("RTAO radius", ref _active.RayTracedAoRadius, 0.05f, 10f))
            {
                _renderer.RayTracedAoRadius = _active.RayTracedAoRadius;
                _dirty = true;
            }
            if (ImGui.SliderInt("RTAO samples", ref _active.RayTracedAoSamples, 1, 8))
            {
                _renderer.RayTracedAoSamples = _active.RayTracedAoSamples;
                _dirty = true;
            }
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
                if (ImGui.Checkbox("Interleaved SSGI", ref _active.ScreenSpaceGiInterleaved))
                {
                    _renderer.ScreenSpaceGIInterleaved = _active.ScreenSpaceGiInterleaved;
                    _dirty = true;
                }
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

    private AmbientOcclusionMode? DrawAoModeCombo(AmbientOcclusionMode displayed)
    {
        string[] names = ["Off", "Screen Space (SSAO)", "Ray Traced (RTAO)"];
        int index = (int)displayed;
        if (ImGui.Combo("AO mode", ref index, names, names.Length) && index != (int)displayed)
            return (AmbientOcclusionMode)index;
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
