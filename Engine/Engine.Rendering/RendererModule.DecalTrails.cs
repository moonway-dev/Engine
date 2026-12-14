using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly List<DecalTrail> _decalTrails = [];
    private readonly List<ParticleTrailVertex> _trailVertices = [];
    private readonly List<(AssetReference Material, int First, int Count)> _trailDraws = [];
    private (IBuffer? Buffer, ulong Capacity)[] _decalTrailBuffers = [];
    private readonly IShaderProgram?[] _decalTrailPrograms = new IShaderProgram?[2];
    private readonly IGraphicsPipeline?[] _decalTrailPipelines = new IGraphicsPipeline?[2];
    private IShaderProgram? _decalTrailProgram => _decalTrailPrograms[_lastRtMasterEnabled ? 1 : 0];
    private IGraphicsPipeline? _decalTrailPipeline => _decalTrailPipelines[_lastRtMasterEnabled ? 1 : 0];

    [StructLayout(LayoutKind.Sequential)]
    private struct TrailMaterialPush
    {
        public Vector4 Color;
        public Vector4 Surface;
        public Vector4 Sun;
    }

    private void PrepareDecalTrails()
    {
        if (_decalTrails.Count == 0) { _trailVertices.Clear(); return; }
        _trailVertices.Clear();
        _trailDraws.Clear();
        foreach (DecalTrail trail in _decalTrails)
        {
            int first = _trailVertices.Count;
            var segments = trail.Segments;
            Color colorValue = trail.Color;
            Color tint = new(colorValue.R, colorValue.G, colorValue.B, colorValue.A * Math.Clamp(trail.Opacity, 0f, 1f));
            for (int i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                Vector3 direction = segment.End - segment.Start;
                if (direction.LengthSquared < 0.000001f) continue;
                Vector3 side = Vector3.Cross(Vector3.Up, direction.Normalized).Normalized;
                if (side.LengthSquared < 0.000001f) continue;
                Vector3 startSide = side;
                Vector3 endSide = side;
                if (i > 0 && (segments[i - 1].End - segment.Start).LengthSquared < 0.000001f)
                {
                    Vector3 previous = (segments[i - 1].End - segments[i - 1].Start).Normalized;
                    Vector3 combined = Vector3.Cross(Vector3.Up, previous) + side;
                    if (combined.LengthSquared > 0.000001f) startSide = combined.Normalized;
                }
                if (i + 1 < segments.Count && (segments[i + 1].Start - segment.End).LengthSquared < 0.000001f)
                {
                    Vector3 next = (segments[i + 1].End - segments[i + 1].Start).Normalized;
                    Vector3 combined = Vector3.Cross(Vector3.Up, next) + side;
                    if (combined.LengthSquared > 0.000001f) endSide = combined.Normalized;
                }
                float width = MathF.Max(0.001f, trail.Width) * 0.5f;
                Vector3 lift = Vector3.Up * 0.015f;
                ParticleTrailVertex a = new() { Position = segment.Start + startSide * width + lift, Color = tint, Uv = new Vector2(0, 0) };
                ParticleTrailVertex b = new() { Position = segment.Start - startSide * width + lift, Color = tint, Uv = new Vector2(1, 0) };
                ParticleTrailVertex c = new() { Position = segment.End - endSide * width + lift, Color = tint, Uv = new Vector2(1, 1) };
                ParticleTrailVertex d = new() { Position = segment.End + endSide * width + lift, Color = tint, Uv = new Vector2(0, 1) };
                _trailVertices.Add(a); _trailVertices.Add(b); _trailVertices.Add(c);
                _trailVertices.Add(a); _trailVertices.Add(c); _trailVertices.Add(d);
            }
            if (_trailVertices.Count > first) _trailDraws.Add((trail.MaterialAsset, first, _trailVertices.Count - first));
        }
        if (_trailVertices.Count == 0) return;
        if (_decalTrailBuffers.Length == 0) _decalTrailBuffers = new (IBuffer?, ulong)[_frameSets.Length];
        ref var slot = ref _decalTrailBuffers[_activeFrameSlot];
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_trailVertices));
        if (slot.Buffer is null || slot.Capacity < (ulong)bytes.Length)
        {
            slot.Buffer?.Dispose();
            ulong capacity = Math.Max((ulong)bytes.Length, 262144UL);
            slot = (_device!.CreateBuffer(new BufferDescription { Size = capacity, Usage = BufferUsage.Vertex | BufferUsage.TransferDestination, Memory = MemoryUsage.CpuToGpu }), capacity);
        }
        _device!.UploadBufferData(slot.Buffer!, bytes);
    }

    private void DrawDecalTrails(ICommandBuffer commands, RenderGraph graph, bool gameView, RenderGraphResource color, RenderGraphResource depth)
    {
        if (_trailVertices.Count == 0 || _uniformRing is null) return;
        if (_decalTrailPipeline is null)
        {
            int variant = _lastRtMasterEnabled ? 1 : 0;
            var desc = _compiler!.CompileProgram(Path.Combine(_shaderDirectory, "DecalTrail.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], new Dictionary<string, string?> { ["DECAL_RT"] = variant.ToString() });
            IShaderProgram program = _device!.CreateShaderProgram(desc);
            _decalTrailPrograms[variant] = program;
            _decalTrailPipelines[variant] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription { Name = "DecalTrail", ShaderProgram = program, VertexLayouts = [ParticleTrailVertex.Layout], Topology = PrimitiveTopology.TriangleList, CullMode = CullMode.None, DepthTest = false, DepthWrite = false, BlendMode = BlendMode.Alpha, ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float] });
        }
        IBuffer buffer = _decalTrailBuffers[_activeFrameSlot].Buffer!;
        FrameAllocation frame = gameView ? _particleGameAllocation : _particleSceneAllocation;
        Size2D extent = color.Description.Extent;
        commands.BindGraphicsPipeline(_decalTrailPipeline!);
        commands.BindDescriptorSet(CreateDecalLightingSet(_decalTrailProgram!, gameView, graph, surface: false), 1);
        commands.SetViewport(new Viewport(0, 0, extent.Width, extent.Height, 0, 1));
        commands.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        commands.BindVertexBuffer(0, buffer);
        foreach (var draw in _trailDraws)
        {
            MaterialProperties properties = draw.Material.IsEmpty ? new MaterialProperties { AlbedoColor = Vector3.One } : MaterialResolver?.Invoke(draw.Material)?.Properties ?? new MaterialProperties { AlbedoColor = Vector3.One };
            IDescriptorSet set = _decalTrailProgram!.CreateDescriptorSet(0);
            set.WriteUniformBuffer(0, _uniformRing.Buffer, frame.Offset, (ulong)ParticleFrameData.SizeInBytes);
            set.WriteTexture(1, graph.GetTexture(depth));
            set.WriteTexture(2, properties.AlbedoTexture.IsEmpty ? _defaultMaterialTextures!.WhiteSrgb : TextureResolver?.Invoke(properties.AlbedoTexture, MaterialTextureSlot.Albedo) ?? _defaultMaterialTextures!.WhiteSrgb);
            set.WriteSampler(3, _linearSampler!);
            set.WriteTexture(4, properties.NormalTexture.IsEmpty ? _defaultMaterialTextures!.FlatNormal : TextureResolver?.Invoke(properties.NormalTexture, MaterialTextureSlot.Normal) ?? _defaultMaterialTextures!.FlatNormal);
            set.WriteTexture(5, properties.RoughnessTexture.IsEmpty ? _defaultMaterialTextures!.WhiteLinear : TextureResolver?.Invoke(properties.RoughnessTexture, MaterialTextureSlot.Roughness) ?? _defaultMaterialTextures!.WhiteLinear);
            set.WriteTexture(6, properties.MetallicTexture.IsEmpty ? _defaultMaterialTextures!.WhiteLinear : TextureResolver?.Invoke(properties.MetallicTexture, MaterialTextureSlot.Metallic) ?? _defaultMaterialTextures!.WhiteLinear);
            _frameSets[_activeFrameSlot].Add(set);
            commands.BindDescriptorSet(set, 0);
            TrailMaterialPush push = new() { Color = new Vector4(properties.AlbedoColor, properties.Opacity), Surface = new Vector4(properties.NormalScale, properties.Roughness, properties.Metallic, 0f), Sun = new Vector4(_sunDirection, 0f) };
            commands.PushConstants(StructuredSpan(in push), ShaderStages.Fragment);
            commands.Draw((uint)draw.Count, 1, (uint)draw.First);
        }
    }

    private void DisposeDecalTrails()
    {
        foreach (var slot in _decalTrailBuffers) slot.Buffer?.Dispose();
        _decalTrailBuffers = [];
        for (int i = 0; i < _decalTrailPipelines.Length; i++)
        {
            _decalTrailPipelines[i]?.Dispose();
            _decalTrailPrograms[i]?.Dispose();
            _decalTrailPipelines[i] = null;
            _decalTrailPrograms[i] = null;
        }
    }
}
