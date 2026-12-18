using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private struct ParticleDraw
    {
        public ParticleSystem System;
        public int InstanceOffset;
        public int InstanceCount;
        public bool Gpu;
        public int TrailOffset;
        public int TrailCount;
        public Mesh? Mesh;
        public ITexture Albedo;
        public ITexture TrailAlbedo;
        public ParticlePushConstants Push;
    }

    private readonly record struct ParticleMeshGroup(int MeshIndex, int Offset, int Count, Mesh? Mesh);

    [StructLayout(LayoutKind.Sequential)]
    private struct ParticleShadowPush
    {
        public Matrix4x4 LightViewProjection;
        public uint InstanceOffset;
        public float AlphaCutoff;
        public float Opacity;
        public uint Padding1;
        public Vector3 LightRight;
        public float Padding2;
        public Vector3 LightUp;
        public float Padding3;
    }

    private readonly List<ParticleSystem> _particleSystems = [];
    private readonly List<ParticleDraw> _sceneParticleDraws = [];
    private readonly List<ParticleDraw> _gameParticleDraws = [];
    private int[] _particleOrder = new int[64];
    private readonly List<ParticleMeshGroup> _particleGroups = [];
    private readonly List<(Vector3 Position, Color Color, float Intensity, float Range)> _particleLights = [];
    private readonly Dictionary<ParticleBlendMode, IGraphicsPipeline> _particleBillboardPipelines = [];
    private readonly Dictionary<ParticleBlendMode, IGraphicsPipeline> _particleTrailPipelines = [];
    private readonly Dictionary<ParticleBlendMode, IGraphicsPipeline> _particleMeshPipelines = [];
    private readonly Dictionary<AssetReference, ITexture?> _particleFrameTextures = [];
    private readonly Dictionary<AssetReference, Mesh?> _particleFrameMeshes = [];
    private IShaderProgram? _particleBillboardProgram;
    private IShaderProgram? _particleTrailProgram;
    private IShaderProgram? _particleMeshProgram;
    private IShaderProgram? _particleMotionProgram;
    private IGraphicsPipeline? _particleMotionPipeline;
    private (IShaderProgram Program, IGraphicsPipeline Pipeline) _particleBillboardShadow;
    private (IShaderProgram Program, IGraphicsPipeline Pipeline) _particleMeshShadow;
    private (IShaderProgram Program, IGraphicsPipeline Pipeline) _particleTrailShadow;
    private ShaderStages _particlePushStages = ShaderStages.Vertex | ShaderStages.Fragment;
    private ParticleGpuBuffers? _particleBuffers;
    private ParticleInstance[] _particleInstances = [];
    private ParticleTrailVertex[] _particleTrailVertices = [];
    private FrameAllocation _particleSceneAllocation;
    private FrameAllocation _particleGameAllocation;
    private IBuffer? _particleInstanceBuffer;
    private IBuffer? _particleTrailBuffer;
    private int _particleInstanceTotal;
    private int _particleTrailVertexTotal;

    public Func<Vector3, Vector3, float, float, int, bool, ParticleSweepHit?>? ParticleSweepQuery { get; set; }
    public Func<GameObject, ParticleTriggerShape?>? ParticleTriggerResolver { get; set; }

    public int ParticleCount { get; private set; }
    public int ParticleDrawCount => _sceneParticleDraws.Count + _gameParticleDraws.Count;

    private void CreateParticleResources()
    {
        if (_compiler is null || _device is null || _rhi is null)
            return;
        ShaderProgramDescription billboardProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "ParticleBillboard.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _particleBillboardProgram = _device.CreateShaderProgram(billboardProgram);
        ShaderProgramDescription trailProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "ParticleTrail.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _particleTrailProgram = _device.CreateShaderProgram(trailProgram);
        ShaderProgramDescription meshProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "ParticleMesh.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _particleMeshProgram = _device.CreateShaderProgram(meshProgram);
        ShaderProgramDescription motionProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "ParticleMotion.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _particleMotionProgram = _device.CreateShaderProgram(motionProgram);
        _particleBillboardShadow = CreateParticleShadowPipeline("vsMain", PrimitiveTopology.TriangleStrip, []);
        _particleMeshShadow = CreateParticleShadowPipeline("vsMesh", PrimitiveTopology.TriangleList, [Vertex.Layout]);
        _particleTrailShadow = CreateParticleShadowPipeline("vsTrail", PrimitiveTopology.TriangleList, [ParticleTrailVertex.Layout]);
        _particleMotionPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "ParticleMotion",
            ShaderProgram = _particleMotionProgram,
            VertexLayouts = [],
            Topology = PrimitiveTopology.TriangleStrip,
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = BlendMode.None,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
        });
        if (billboardProgram.Reflection.PushConstants.Count > 0)
            _particlePushStages = billboardProgram.Reflection.PushConstants[0].Stages;
        foreach (ParticleBlendMode blend in Enum.GetValues<ParticleBlendMode>())
        {
            _particleBillboardPipelines[blend] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = $"ParticleBillboard{blend}",
                ShaderProgram = _particleBillboardProgram,
                VertexLayouts = [],
                Topology = PrimitiveTopology.TriangleStrip,
                CullMode = CullMode.None,
                DepthTest = false,
                DepthWrite = false,
                BlendMode = ToBlendMode(blend),
                ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            });
            _particleTrailPipelines[blend] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = $"ParticleTrail{blend}",
                ShaderProgram = _particleTrailProgram,
                VertexLayouts = [ParticleTrailVertex.Layout],
                Topology = PrimitiveTopology.TriangleList,
                CullMode = CullMode.None,
                DepthTest = false,
                DepthWrite = false,
                BlendMode = ToBlendMode(blend),
                ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            });
            _particleMeshPipelines[blend] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = $"ParticleMesh{blend}",
                ShaderProgram = _particleMeshProgram,
                VertexLayouts = [Vertex.Layout],
                Topology = PrimitiveTopology.TriangleList,
                CullMode = CullMode.Back,
                DepthTest = false,
                DepthWrite = false,
                BlendMode = ToBlendMode(blend),
                ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            });
        }
        _particleBuffers = new ParticleGpuBuffers(_device, (int)_rhi.FramesInFlight);
    }

    private static BlendMode ToBlendMode(ParticleBlendMode blend) => blend switch
    {
        ParticleBlendMode.Additive => BlendMode.Additive,
        ParticleBlendMode.Premultiplied => BlendMode.Premultiplied,
        ParticleBlendMode.Multiply => BlendMode.Multiply,
        _ => BlendMode.Alpha,
    };

    private void AllocateParticleFrameUniforms()
    {
        if (_uniformRing is null)
            return;
        Camera sceneCamera = _editorMode ? EditorCamera : Camera;
        ParticleFrameData sceneData = BuildParticleFrameData(sceneCamera, _sceneCurrentViewProjection, _scenePreviousViewProjection, _lastTargetExtent);
        ParticleFrameData gameData = BuildParticleFrameData(Camera, _gameCurrentViewProjection, _gamePreviousViewProjection, _editorMode ? _gameRenderExtent : _lastTargetExtent);
        _particleSceneAllocation = _uniformRing.Allocate(ParticleFrameData.SizeInBytes);
        _uniformRing.Write(_particleSceneAllocation, StructuredSpan(in sceneData));
        _particleGameAllocation = _uniformRing.Allocate(ParticleFrameData.SizeInBytes);
        _uniformRing.Write(_particleGameAllocation, StructuredSpan(in gameData));
    }

    private static ParticleFrameData BuildParticleFrameData(Camera camera, Matrix4x4 viewProjection, Matrix4x4 previousViewProjection, Size2D extent) => new()
    {
        ViewProjection = viewProjection,
        PreviousViewProjection = previousViewProjection,
        InverseViewProjection = viewProjection.Invert(),
        CameraPosition = new Vector4(camera.Position, 0f),
        CameraRight = new Vector4(camera.Right, 0f),
        CameraUp = new Vector4(camera.Up, 0f),
        CameraForward = new Vector4(camera.Forward, 0f),
        Extent = new Vector4(extent.Width, extent.Height, 1f / Math.Max(extent.Width, 1), 1f / Math.Max(extent.Height, 1)),
    };

    private void UpdateParticles(float deltaTime, float unscaledDeltaTime, float interpolationAlpha)
    {
        _sceneParticleDraws.Clear();
        _gameParticleDraws.Clear();
        _particleLights.Clear();
        _particleInstanceTotal = 0;
        _gpuParticleJobs.Clear();
        _gpuParticleCurves.Clear();
        _gpuParticleSystems.Clear();
        _gpuParticleCount = 0;
        _particleTrailVertexTotal = 0;
        ParticleCount = 0;
        if (_particleSystems.Count == 0 || _particleBuffers is null)
            return;

        Camera primaryCamera = _editorMode && (!GameViewVisible || !_gameCameraPresent) ? EditorCamera : Camera;
        Camera sceneCamera = _editorMode ? EditorCamera : Camera;
        bool sceneVisible = !_editorMode || SceneViewVisible;
        bool gameVisible = !_editorMode || (GameViewVisible && _gameCameraPresent);
        Matrix4x4 sceneViewProjection = sceneCamera.ViewProjection;
        Matrix4x4 gameViewProjection = Camera.ViewProjection;
        ParticleUpdateContext context = new(
            deltaTime,
            unscaledDeltaTime,
            interpolationAlpha,
            primaryCamera.Position,
            true,
            ParticleSweepQuery,
            ParticleTriggerResolver,
            MeshResolver);

        _particleFrameTextures.Clear();
        _particleFrameMeshes.Clear();
        _particleSystems.Sort(static (left, right) => left.Renderer.SortingOrder.CompareTo(right.Renderer.SortingOrder));
        foreach (ParticleSystem system in _particleSystems)
        {
            bool visible = false;
            if (sceneVisible && IsSystemVisible(system, sceneViewProjection))
                visible = true;
            else if (gameVisible && _editorMode && IsSystemVisible(system, gameViewProjection))
                visible = true;
            ParticleUpdateContext systemContext = context with { Visible = visible };
            if (SupportsGpuParticles(system))
            {
                _gpuParticleSystems.Add(system);
                QueueGpuParticles(system, systemContext);
                continue;
            }
            system.Runtime.GpuCount = 0;
            ParticleSimulation.Update(system, systemContext);
            ParticleCount += system.Runtime.Count;
        }

        int instanceBytes = 0;
        int trailBytes = 0;
        foreach (ParticleSystem system in _particleSystems)
        {
            if (system.Runtime.DestroyRequested || _gpuParticleSystems.Contains(system))
                continue;
            if (system.Renderer.RenderMode == ParticleRenderMode.None)
                continue;
            int count = system.Runtime.Count;
            instanceBytes += count * ParticleInstance.SizeInBytes;
            if (system.Trails.Enabled && count > 0)
                trailBytes += count * Math.Clamp(system.Trails.MaxVertices, 2, 64) * 6 * ParticleTrailVertex.SizeInBytes;
        }
        if (_particleInstances.Length < instanceBytes / ParticleInstance.SizeInBytes)
            _particleInstances = new ParticleInstance[instanceBytes / ParticleInstance.SizeInBytes];
        if (_particleTrailVertices.Length < trailBytes / ParticleTrailVertex.SizeInBytes)
            _particleTrailVertices = new ParticleTrailVertex[Math.Max(trailBytes / ParticleTrailVertex.SizeInBytes, 64)];

        foreach (ParticleSystem system in _particleSystems)
        {
            if (system.Runtime.DestroyRequested || _gpuParticleSystems.Contains(system))
                continue;
            if (system.Renderer.RenderMode == ParticleRenderMode.None)
                continue;
            ParticleRendererModule renderer = system.Renderer;
            int instanceOffset = _particleInstanceTotal;
            _particleGroups.Clear();
            int instanceCount = BuildInstances(system, primaryCamera, instanceOffset, _particleGroups);
            if (instanceCount > 0)
                _particleInstanceTotal += instanceCount;
            int trailOffset = _particleTrailVertexTotal;
            int trailCount = BuildTrails(system, primaryCamera, trailOffset);
            if (trailCount > 0)
                _particleTrailVertexTotal += trailCount;
            if (instanceCount == 0 && trailCount == 0)
                continue;
            ResolvedMaterial? material = renderer.Material.IsEmpty ? null : MaterialResolver?.Invoke(renderer.Material);
            ResolvedMaterial? trailMaterial = renderer.TrailMaterial.IsEmpty ? null : MaterialResolver?.Invoke(renderer.TrailMaterial);
            ITexture? albedo = ResolveAlbedo(material);
            ITexture? trailAlbedo = ResolveAlbedo(trailMaterial ?? material);
            foreach (ParticleMeshGroup group in _particleGroups)
            {
                if (albedo is null)
                    continue;
                ParticleDraw draw = new()
                {
                    System = system,
                    InstanceOffset = instanceOffset + group.Offset,
                    InstanceCount = group.Count,
                    Mesh = group.Mesh,
                    Albedo = albedo,
                    TrailAlbedo = trailAlbedo ?? albedo,
                    Push = BuildPush(system, (uint)(instanceOffset + group.Offset)),
                };
                _sceneParticleDraws.Add(draw);
                if (_editorMode)
                    _gameParticleDraws.Add(draw);
            }
            if (trailCount > 0 && trailAlbedo is not null)
            {
                ParticleDraw trailDraw = new()
                {
                    System = system,
                    TrailOffset = trailOffset,
                    TrailCount = trailCount,
                    Albedo = albedo ?? trailAlbedo,
                    TrailAlbedo = trailAlbedo,
                    Push = BuildPush(system, 0),
                };
                _sceneParticleDraws.Add(trailDraw);
                if (_editorMode)
                    _gameParticleDraws.Add(trailDraw);
            }
        }
        if (_gpuParticleJobs.Count != 0)
        {
            _sceneParticleDraws.Sort(static (a, b) => a.System.Renderer.SortingOrder.CompareTo(b.System.Renderer.SortingOrder));
            _gameParticleDraws.Sort(static (a, b) => a.System.Renderer.SortingOrder.CompareTo(b.System.Renderer.SortingOrder));
        }
        CollectParticleLights();
        for (int index = _particleSystems.Count - 1; index >= 0; index--)
        {
            ParticleSystem system = _particleSystems[index];
            if (system.Runtime.DestroyRequested)
                system.Owner.RemoveComponent(system);
        }
    }

    private void UploadParticleBuffers()
    {
        if (_particleBuffers is null || (_particleInstanceTotal == 0 && _particleTrailVertexTotal == 0))
            return;
        int slot = _activeFrameSlot;
        if (_particleInstanceTotal > 0)
        {
            ReadOnlySpan<byte> instances = MemoryMarshal.AsBytes(_particleInstances.AsSpan(0, _particleInstanceTotal));
            _particleInstanceBuffer = _particleBuffers.EnsureInstances(slot, instances.Length);
            _particleBuffers.WriteInstances(slot, 0, instances);
        }
        if (_particleTrailVertexTotal > 0)
        {
            ReadOnlySpan<byte> trails = MemoryMarshal.AsBytes(_particleTrailVertices.AsSpan(0, _particleTrailVertexTotal));
            _particleTrailBuffer = _particleBuffers.EnsureTrails(slot, trails.Length);
            _particleBuffers.WriteTrails(slot, 0, trails);
        }
    }

    private static bool IsSystemVisible(ParticleSystem system, Matrix4x4 viewProjection)
    {
        ParticleRuntime runtime = system.Runtime;
        Vector3 center = system.Owner.Transform.Position;
        float radius = MathF.Max(system.Shape.Radius, 0.5f);
        if (runtime.Count > 0)
        {
            Vector3 minimum = center;
            Vector3 maximum = center;
            for (int index = 0; index < runtime.Count; index++)
            {
                Vector3 position = runtime.WorldPosition[index];
                Vector3 size = runtime.WorldSize[index];
                float extent = MathF.Max(size.X, MathF.Max(size.Y, size.Z)) + MathF.Max(system.Trails.Enabled ? system.Trails.MinVertexDistance : 0f, 0f);
                minimum = Vector3.Min(minimum, position - new Vector3(extent));
                maximum = Vector3.Max(maximum, position + new Vector3(extent));
            }
            return FrustumCulling.IsVisible(minimum, maximum, viewProjection);
        }
        Vector3 shapeExtent = new Vector3(radius + system.Shape.Length + system.Shape.BoxExtents.Length);
        return FrustumCulling.IsVisible(center - shapeExtent, center + shapeExtent, viewProjection);
    }

    private int BuildInstances(ParticleSystem system, Camera camera, int offset, List<ParticleMeshGroup> groups)
    {
        ParticleRuntime runtime = system.Runtime;
        int count = runtime.Count;
        if (count == 0)
            return 0;
        if (_particleOrder.Length < count)
            _particleOrder = new int[Math.Max(count, _particleOrder.Length * 2)];
        ParticleRendererModule renderer = system.Renderer;
        ResolvedMaterial? material = renderer.Material.IsEmpty ? null : MaterialResolver?.Invoke(renderer.Material);
        Vector3 materialColor = material?.Properties.AlbedoColor ?? Vector3.One;
        float materialOpacity = material?.Properties.Opacity ?? 1f;
        if (renderer.Meshes.Count == 0)
        {
            int sorted = ParticleSimulation.BuildSortedOrder(system, _particleOrder, camera.Position, camera.Forward);
            WriteInstances(runtime, offset, sorted, materialColor, materialOpacity);
            groups.Add(new ParticleMeshGroup(0, 0, sorted, renderer.RenderMode == ParticleRenderMode.Mesh ? ResolveParticleMesh(renderer.Mesh) : null));
            return sorted;
        }
        int written = 0;
        int meshCount = renderer.Meshes.Count;
        for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
        {
            int sorted = ParticleSimulation.BuildSortedOrder(system, _particleOrder, camera.Position, camera.Forward, meshIndex);
            if (sorted == 0)
                continue;
            WriteInstances(runtime, offset + written, sorted, materialColor, materialOpacity);
            Mesh? mesh = ResolveParticleMesh(renderer.Meshes[meshIndex].Mesh);
            groups.Add(new ParticleMeshGroup(meshIndex, written, sorted, mesh));
            written += sorted;
        }
        return written;
    }

    private void WriteInstances(ParticleRuntime runtime, int offset, int count, Vector3 materialColor, float materialOpacity)
    {
        for (int index = 0; index < count; index++)
        {
            int particle = _particleOrder[index];
            Color color = runtime.WorldColor[particle];
            ParticleInstance instance = new()
            {
                PositionSize = new Vector4(runtime.WorldPosition[particle], runtime.WorldRotation[particle].Z),
                SizeRotation = new Vector4(runtime.WorldSize[particle], 0f),
                Color = new Vector4(color.R * materialColor.X, color.G * materialColor.Y, color.B * materialColor.Z, color.A * materialOpacity),
                UvRect = runtime.UvRect[particle],
                Velocity = new Vector4(runtime.WorldVelocity[particle], runtime.Lifetime[particle] > 0f ? runtime.AgeSeconds[particle] / runtime.Lifetime[particle] : 1f),
                RotationEuler = new Vector4(runtime.WorldRotation[particle], 0f),
                Custom0 = runtime.Custom0[particle],
                Custom1 = runtime.Custom1[particle],
                PreviousPosition = new Vector4(runtime.PreviousWorldPosition[particle], 0f),
            };
            _particleInstances[offset + index] = instance;
        }
    }

    private int BuildTrails(ParticleSystem system, Camera camera, int offset)
    {
        if (!system.Trails.Enabled)
            return 0;
        ParticleRuntime runtime = system.Runtime;
        if (runtime.Count == 0)
            return 0;
        ParticleTrailModule trails = system.Trails;
        Matrix4x4 placement = trails.WorldSpace ? Matrix4x4.Identity : ParticleSimulation.GetSimulationMatrix(system);
        int written = 0;
        for (int particle = 0; particle < runtime.Count; particle++)
        {
            int vertices = runtime.TrailCount[particle];
            if (vertices < 2)
                continue;
            if (trails.Mode == ParticleTrailMode.Particles)
            {
                for (int index = 0; index < vertices; index++)
                {
                    if (offset + written + 6 > _particleTrailVertices.Length)
                        return written;
                    float t = (float)index / (vertices - 1);
                    Vector3 position = Vector3.TransformPoint(runtime.GetTrailVertex(particle, index), placement);
                    float width = MathF.Max(TrailWidth(system, particle, t) * 0.5f, 0.001f);
                    Color color = TrailColor(system, particle, t);
                    Vector3 toCamera = camera.Position - position;
                    toCamera = toCamera.LengthSquared > 1e-8f ? toCamera.Normalized : camera.Forward;
                    Vector3 right = Vector3.Cross(toCamera, camera.Forward);
                    right = right.LengthSquared > 1e-8f ? right.Normalized : camera.Right;
                    Vector3 up = Vector3.Cross(right, toCamera).Normalized;
                    ParticleTrailVertex v0 = new() { Position = position - right * width - up * width, Color = color, Uv = new Vector2(t, 0f) };
                    ParticleTrailVertex v1 = new() { Position = position + right * width - up * width, Color = color, Uv = new Vector2(t, 1f) };
                    ParticleTrailVertex v2 = new() { Position = position + right * width + up * width, Color = color, Uv = new Vector2(t, 1f) };
                    ParticleTrailVertex v3 = new() { Position = position - right * width + up * width, Color = color, Uv = new Vector2(t, 0f) };
                    _particleTrailVertices[offset + written] = v0;
                    _particleTrailVertices[offset + written + 1] = v1;
                    _particleTrailVertices[offset + written + 2] = v2;
                    _particleTrailVertices[offset + written + 3] = v0;
                    _particleTrailVertices[offset + written + 4] = v2;
                    _particleTrailVertices[offset + written + 5] = v3;
                    written += 6;
                }
                continue;
            }
            Vector3 previous = Vector3.TransformPoint(runtime.GetTrailVertex(particle, 0), placement);
            for (int index = 1; index < vertices; index++)
            {
                Vector3 current = Vector3.TransformPoint(runtime.GetTrailVertex(particle, index), placement);
                if ((current - previous).LengthSquared <= 1e-10f)
                    continue;
                float t0 = (float)(index - 1) / (vertices - 1);
                float t1 = (float)index / (vertices - 1);
                float previousWidth = TrailWidth(system, particle, t0) * 0.5f;
                float currentWidth = TrailWidth(system, particle, t1) * 0.5f;
                Vector3 tangent = (current - previous).Normalized;
                Vector3 toCamera = (camera.Position - previous).Normalized;
                Vector3 side = Vector3.Cross(tangent, toCamera);
                side = side.LengthSquared <= 1e-10f ? camera.Right : side.Normalized;
                Color previousColor = TrailColor(system, particle, t0);
                Color currentColor = TrailColor(system, particle, t1);
                (float u0, float u1) = TrailUv(trails.TextureMode, index, vertices);
                if (offset + written + 6 > _particleTrailVertices.Length)
                    return written;
                ParticleTrailVertex v0 = new() { Position = previous + side * previousWidth, Color = previousColor, Uv = new Vector2(u0, 0f) };
                ParticleTrailVertex v1 = new() { Position = previous - side * previousWidth, Color = previousColor, Uv = new Vector2(u0, 1f) };
                ParticleTrailVertex v2 = new() { Position = current - side * currentWidth, Color = currentColor, Uv = new Vector2(u1, 1f) };
                ParticleTrailVertex v3 = new() { Position = current + side * currentWidth, Color = currentColor, Uv = new Vector2(u1, 0f) };
                _particleTrailVertices[offset + written] = v0;
                _particleTrailVertices[offset + written + 1] = v1;
                _particleTrailVertices[offset + written + 2] = v2;
                _particleTrailVertices[offset + written + 3] = v0;
                _particleTrailVertices[offset + written + 4] = v2;
                _particleTrailVertices[offset + written + 5] = v3;
                written += 6;
                previous = current;
            }
        }
        return written;
    }

    private static (float Start, float End) TrailUv(ParticleTrailTextureMode mode, int index, int count)
    {
        float start = (float)(index - 1) / MathF.Max(count - 1, 1);
        float end = (float)index / MathF.Max(count - 1, 1);
        return mode switch
        {
            ParticleTrailTextureMode.Tile => (index - 1, index),
            ParticleTrailTextureMode.DistributePerSegment => (start * (count - 1), end * (count - 1)),
            ParticleTrailTextureMode.RepeatPerSegment => (0f, 1f),
            _ => (start, end),
        };
    }

    private float TrailWidth(ParticleSystem system, int particle, float t)
    {
        ParticleTrailModule trails = system.Trails;
        float width = 1f;
        if (trails.SizeAffectsWidth)
            width = MathF.Max(system.Runtime.WorldSize[particle].X, 0.001f);
        return width * MathF.Max(trails.WidthOverTrail.Evaluate(t, system.Runtime.Random[particle]), 0.001f);
    }

    private Color TrailColor(ParticleSystem system, int particle, float t)
    {
        ParticleTrailModule trails = system.Trails;
        Color color = trails.InheritParticleColor ? system.Runtime.WorldColor[particle] : Color.White;
        color = MultiplyColor(color, trails.ColorOverTrail.Evaluate(t, system.Runtime.Random[particle]));
        return color;
    }

    private static Color MultiplyColor(Color a, Color b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);

    private ParticlePushConstants BuildPush(ParticleSystem system, uint instanceOffset)
    {
        ParticleRendererModule renderer = system.Renderer;
        Quaternion rotation = system.Owner.Transform.Rotation;
        float flipMode = 0f;
        if (renderer.Flip.X >= 0.5f)
            flipMode = 1f;
        else if (renderer.Flip.Y >= 0.5f)
            flipMode = 2f;
        return new ParticlePushConstants
        {
            InstanceOffset = instanceOffset,
            RenderMode = (uint)renderer.RenderMode,
            Alignment = (uint)renderer.Alignment,
            Lighting = renderer.Lighting == ParticleLightingMode.Lit ? 1u : 0u,
            VelocityScale = renderer.VelocityScale,
            LengthScale = renderer.LengthScale,
            SoftDistance = renderer.SoftParticles ? MathF.Max(renderer.SoftDistance, 0.0001f) : 0f,
            Opacity = 1f,
            MinParticleSize = renderer.MinParticleSize,
            MaxParticleSize = renderer.MaxParticleSize,
            PivotX = renderer.Pivot.X,
            PivotY = renderer.Pivot.Y,
            CameraScale = renderer.CameraScale,
            FlipMode = (uint)flipMode,
            NormalDirection = Math.Clamp(renderer.NormalDirection, 0f, 1f),
            EmitterRight = Vector3.Right.RotateBy(rotation),
            EmitterUp = Vector3.Up.RotateBy(rotation),
            EmitterForward = Vector3.Forward.RotateBy(rotation),
        };
    }

    private Mesh? ResolveParticleMesh(AssetReference reference)
    {
        if (reference.IsEmpty || MeshResolver is null)
            return null;
        if (_particleFrameMeshes.TryGetValue(reference, out Mesh? cached))
            return cached;
        Mesh? mesh = null;
        try
        {
            mesh = MeshResolver(reference.Key);
        }
        catch
        {
            mesh = null;
        }
        _particleFrameMeshes[reference] = mesh;
        return mesh;
    }

    private ITexture? ResolveAlbedo(ResolvedMaterial? material)
    {
        AssetReference reference = material?.Properties.AlbedoTexture ?? default;
        if (reference.IsEmpty)
            return _defaultMaterialTextures!.WhiteSrgb;
        if (_particleFrameTextures.TryGetValue(reference, out ITexture? cached))
            return cached;
        ITexture? texture = TextureResolver?.Invoke(reference, MaterialTextureSlot.Albedo);
        if (texture is not null)
            TextureResidencyRequested?.Invoke(texture, float.MaxValue);
        _particleFrameTextures[reference] = texture;
        return texture;
    }

    private void AppendParticleLights()
    {
        if (_particleLights.Count == 0)
            return;
        for (int index = 0; index < _particleLights.Count; index++)
        {
            (Vector3 position, Color color, float intensity, float range) = _particleLights[index];
            _lights.Add(Light.Point(position, new Vector3(color.R, color.G, color.B), intensity, MathF.Max(range, 0.01f)));
        }
    }

    private void CollectParticleLights()
    {
        _particleLights.Clear();
        if (_particleSystems.Count == 0)
            return;
        foreach (ParticleSystem system in _particleSystems)
        {
            if (system.Lights.Enabled)
                ParticleSimulation.BuildParticleLights(system, _particleLights, system.Lights.MaximumLights);
        }
    }

    private void ExecuteParticlePass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        IReadOnlyList<ParticleDraw> draws = gameView ? _gameParticleDraws : _sceneParticleDraws;
        if (draws.Count == 0)
            return;
        FrameAllocation frameAllocation = gameView ? _particleGameAllocation : _particleSceneAllocation;
        RenderGraphResource depth = gameView ? _gameDepth! : _mainDepth!;
        ITexture depthTexture = graph.GetTexture(depth);
        Size2D extent = gameView ? _gameRenderExtent : _lastTargetExtent;
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        foreach (ParticleDraw draw in draws)
        {
            bool meshRequested = draw.System.Renderer.RenderMode == ParticleRenderMode.Mesh;
            bool meshDraw = meshRequested && draw.Mesh is not null;
            if ((!meshRequested || meshDraw) && draw.InstanceCount > 0 && ParticleInstancesFor(draw) is { } instanceBuffer)
            {
                IGraphicsPipeline pipeline = meshDraw
                    ? _particleMeshPipelines[draw.System.Renderer.BlendMode]
                    : _particleBillboardPipelines[draw.System.Renderer.BlendMode];
                IShaderProgram program = meshDraw
                    ? _particleMeshProgram!
                    : _particleBillboardProgram!;
                IDescriptorSet set = program.CreateDescriptorSet(0);
                set.WriteUniformBuffer(0, _uniformRing!.Buffer, frameAllocation.Offset, (ulong)ParticleFrameData.SizeInBytes);
                set.WriteTexture(1, draw.Albedo);
                set.WriteSampler(2, _linearSampler!);
                set.WriteTexture(3, depthTexture);
                set.WriteStorageBuffer(4, instanceBuffer);
                BindClusteredLighting(set, gameView, 5, 6, 7);
                _frameSets[_activeFrameSlot].Add(set);
                commandBuffer.BindGraphicsPipeline(pipeline);
                commandBuffer.BindDescriptorSet(set, 0);
                commandBuffer.PushConstants(StructuredSpan(in draw.Push), _particlePushStages);
                if (meshDraw && draw.Mesh is { } mesh)
                {
                    commandBuffer.BindVertexBuffer(0, mesh.VertexBuffer);
                    commandBuffer.BindIndexBuffer(mesh.IndexBuffer, IndexType.UInt32);
                    commandBuffer.DrawIndexed(mesh.IndexCount, (uint)draw.InstanceCount);
                }
                else
                {
                    commandBuffer.Draw(4, (uint)draw.InstanceCount);
                }
            }
            if (draw.TrailCount > 0 && _particleTrailBuffer is { } trailBuffer)
            {
                IShaderProgram trailProgram = _particleTrailProgram!;
                IDescriptorSet set = trailProgram.CreateDescriptorSet(0);
                set.WriteUniformBuffer(0, _uniformRing!.Buffer, frameAllocation.Offset, (ulong)ParticleFrameData.SizeInBytes);
                set.WriteTexture(1, draw.TrailAlbedo);
                set.WriteSampler(2, _linearSampler!);
                set.WriteTexture(3, depthTexture);
                _frameSets[_activeFrameSlot].Add(set);
                commandBuffer.BindGraphicsPipeline(_particleTrailPipelines[draw.System.Renderer.BlendMode]);
                commandBuffer.BindDescriptorSet(set, 0);
                commandBuffer.PushConstants(StructuredSpan(in draw.Push), _particlePushStages);
                commandBuffer.BindVertexBuffer(0, trailBuffer, (ulong)(draw.TrailOffset * ParticleTrailVertex.SizeInBytes));
                commandBuffer.Draw((uint)draw.TrailCount);
            }
        }
    }

    private (IShaderProgram Program, IGraphicsPipeline Pipeline) CreateParticleShadowPipeline(
        string vertexEntry, PrimitiveTopology topology, IReadOnlyList<VertexLayoutDescription> layouts)
    {
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "ParticleShadow.slang"),
            [(ShaderStage.Vertex, vertexEntry), (ShaderStage.Fragment, "psMain")]));
        IGraphicsPipeline pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = $"ParticleShadow.{vertexEntry}",
            ShaderProgram = program,
            VertexLayouts = layouts,
            Topology = topology,
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            DepthBiasEnabled = true,
            DepthBiasConstant = _shadowConstantBias,
            DepthBiasSlope = _shadowSlopeBias,
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        return (program, pipeline);
    }

    private static bool CastsParticleShadow(ParticleDraw draw) => draw.System.Renderer.CastShadows
        && draw.Push.Opacity > 0f && (draw.TrailCount > 0 || (draw.InstanceCount > 0
            && (draw.System.Renderer.RenderMode != ParticleRenderMode.Mesh || draw.Mesh is not null)));

    private bool HasParticleShadowCasters(bool gameView) =>
        (gameView ? _gameParticleDraws : _sceneParticleDraws).Exists(CastsParticleShadow);

    private void AddParticleShadowBounds(List<ShadowCasterBounds> bounds)
    {
        foreach (ParticleDraw draw in _sceneParticleDraws)
        {
            if (!CastsParticleShadow(draw))
                continue;
            Vector3 minimum = new(float.PositiveInfinity);
            Vector3 maximum = new(float.NegativeInfinity);
            if (draw.TrailCount > 0)
            {
                foreach (ParticleTrailVertex vertex in _particleTrailVertices.AsSpan(draw.TrailOffset, draw.TrailCount))
                {
                    minimum = Vector3.Min(minimum, vertex.Position);
                    maximum = Vector3.Max(maximum, vertex.Position);
                }
            }
            else
            {
                float meshRadius = draw.Mesh is { } mesh
                    ? Vector3.Max(-mesh.BoundsMin, mesh.BoundsMax).Length : 1f;
                foreach (ParticleInstance instance in _particleInstances.AsSpan(draw.InstanceOffset, draw.InstanceCount))
                {
                    Vector3 size = instance.SizeRotation.XYZ;
                    float radius = meshRadius * MathF.Max(MathF.Abs(size.X),
                        MathF.Max(MathF.Abs(size.Y), MathF.Abs(size.Z)));
                    Vector3 extent = new(radius);
                    minimum = Vector3.Min(minimum, instance.PositionSize.XYZ - extent);
                    maximum = Vector3.Max(maximum, instance.PositionSize.XYZ + extent);
                }
            }
            bounds.Add(new ShadowCasterBounds(minimum, maximum));
        }
    }

    private void DrawParticleShadows(ICommandBuffer commandBuffer, ShadowData shadow, int cascade, bool gameView)
    {
        List<ParticleDraw> draws = gameView ? _gameParticleDraws : _sceneParticleDraws;
        if (_particleBillboardShadow.Pipeline is null || draws.Count == 0)
            return;
        Matrix4x4 lightViewProjection = shadow.LightViewProjections[cascade];
        Vector3 lightRight = new(lightViewProjection.M11, lightViewProjection.M12, lightViewProjection.M13);
        Vector3 lightUp = new(-lightViewProjection.M21, -lightViewProjection.M22, -lightViewProjection.M23);
        lightRight = lightRight.LengthSquared > 1e-8f ? lightRight.Normalized : Vector3.Right;
        lightUp = lightUp.LengthSquared > 1e-8f ? lightUp.Normalized : Vector3.Up;
        foreach (ParticleDraw draw in draws)
        {
            if (!CastsParticleShadow(draw))
                continue;
            bool trail = draw.TrailCount > 0;
            if (trail ? _particleTrailBuffer is null : _particleInstanceBuffer is null)
                continue;
            (IShaderProgram program, IGraphicsPipeline pipeline) = trail ? _particleTrailShadow
                : draw.Mesh is not null ? _particleMeshShadow : _particleBillboardShadow;
            IDescriptorSet set = program.CreateDescriptorSet(0);
            set.WriteTexture(0, trail ? draw.TrailAlbedo : draw.Albedo);
            set.WriteSampler(1, _linearSampler!);
            if (!trail)
                set.WriteStorageBuffer(2, _particleInstanceBuffer!);
            _frameSets[_activeFrameSlot].Add(set);
            ParticleShadowPush push = new()
            {
                LightViewProjection = lightViewProjection,
                InstanceOffset = (uint)draw.InstanceOffset,
                AlphaCutoff = 0.1f,
                Opacity = draw.Push.Opacity,
                LightRight = lightRight,
                LightUp = lightUp,
            };
            commandBuffer.BindGraphicsPipeline(pipeline);
            commandBuffer.BindDescriptorSet(set, 0);
            commandBuffer.PushConstants(StructuredSpan(in push), program.Reflection.PushConstants[0].Stages);
            if (trail)
            {
                commandBuffer.BindVertexBuffer(0, _particleTrailBuffer!, (ulong)(draw.TrailOffset * ParticleTrailVertex.SizeInBytes));
                commandBuffer.Draw((uint)draw.TrailCount);
            }
            else if (draw.Mesh is { } mesh)
            {
                commandBuffer.BindVertexBuffer(0, mesh.VertexBuffer);
                commandBuffer.BindIndexBuffer(mesh.IndexBuffer, IndexType.UInt32);
                commandBuffer.DrawIndexed(mesh.IndexCount, (uint)draw.InstanceCount);
            }
            else
            {
                commandBuffer.Draw(4, (uint)draw.InstanceCount);
            }
        }
    }

    private void ExecuteParticleMotionPass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        IReadOnlyList<ParticleDraw> draws = gameView ? _gameParticleDraws : _sceneParticleDraws;
        if (draws.Count == 0 || _particleMotionPipeline is null)
            return;
        FrameAllocation frameAllocation = gameView ? _particleGameAllocation : _particleSceneAllocation;
        RenderGraphResource depth = gameView ? _gameDepth! : _mainDepth!;
        ITexture depthTexture = graph.GetTexture(depth);
        Size2D extent = gameView ? _gameRenderExtent : _lastTargetExtent;
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        foreach (ParticleDraw draw in draws)
        {
            if (draw.InstanceCount == 0 || draw.System.Renderer.RenderMode == ParticleRenderMode.Mesh
                || ParticleInstancesFor(draw) is not { } instanceBuffer)
                continue;
            IDescriptorSet set = _particleMotionProgram!.CreateDescriptorSet(0);
            set.WriteUniformBuffer(0, _uniformRing!.Buffer, frameAllocation.Offset, (ulong)ParticleFrameData.SizeInBytes);
            set.WriteTexture(1, draw.Albedo);
            set.WriteSampler(2, _linearSampler!);
            set.WriteTexture(3, depthTexture);
            set.WriteStorageBuffer(4, instanceBuffer);
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindGraphicsPipeline(_particleMotionPipeline);
            commandBuffer.BindDescriptorSet(set, 0);
            commandBuffer.PushConstants(StructuredSpan(in draw.Push), _particlePushStages);
            commandBuffer.Draw(4, (uint)draw.InstanceCount);
        }
    }

    private void DisposeParticleResources()
    {
        DisposeGpuParticles();
        _particleBuffers?.Dispose();
        _particleBuffers = null;
        foreach (IGraphicsPipeline pipeline in _particleBillboardPipelines.Values)
            pipeline.Dispose();
        foreach (IGraphicsPipeline pipeline in _particleTrailPipelines.Values)
            pipeline.Dispose();
        foreach (IGraphicsPipeline pipeline in _particleMeshPipelines.Values)
            pipeline.Dispose();
        _particleBillboardPipelines.Clear();
        _particleTrailPipelines.Clear();
        _particleMeshPipelines.Clear();
        _particleBillboardProgram?.Dispose();
        _particleTrailProgram?.Dispose();
        _particleMeshProgram?.Dispose();
        _particleMotionProgram?.Dispose();
        _particleMotionPipeline?.Dispose();
        _particleMotionPipeline = null;
        _particleBillboardShadow.Pipeline?.Dispose();
        _particleMeshShadow.Pipeline?.Dispose();
        _particleTrailShadow.Pipeline?.Dispose();
        _particleBillboardShadow.Program?.Dispose();
        _particleMeshShadow.Program?.Dispose();
        _particleTrailShadow.Program?.Dispose();
        _particleBillboardShadow = default;
        _particleMeshShadow = default;
        _particleTrailShadow = default;
        _particleBillboardProgram = null;
        _particleTrailProgram = null;
        _particleMeshProgram = null;
    }
}