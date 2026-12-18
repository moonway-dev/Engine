using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly List<DecalTrail> _decalTrails = [];
    private DecalTrailFrame?[] _decalTrailFrames = [];
    private DecalTrailFrame? _activeTrailFrame;
    private readonly Dictionary<AssetReference, IDescriptorSet> _trailSets = [];
    private readonly HashSet<AssetReference> _warmedTrailMaterials = [];
    private readonly Dictionary<AssetReference, TrailMaterial> _frameTrailMaterials = [];
    private readonly record struct TrailMaterial(MaterialProperties Properties, ITexture? Albedo, ITexture? Normal, ITexture? Roughness, ITexture? Metallic);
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

    private void PrepareTrailMaterials()
    {
        _frameTrailMaterials.Clear();
        foreach (DecalTrail trail in _decalTrails)
        {
            AssetReference reference = trail.MaterialAsset;
            if (_frameTrailMaterials.ContainsKey(reference))
                continue;
            if (trail.Segments.Count == 0 && (reference.IsEmpty || _warmedTrailMaterials.Contains(reference)))
                continue;

            MaterialProperties? properties = reference.IsEmpty ? null : MaterialResolver?.Invoke(reference)?.Properties;
            properties ??= new MaterialProperties { AlbedoColor = Vector3.One };
            _frameTrailMaterials.Add(reference, new TrailMaterial(properties,
                ResolveTexture(properties.AlbedoTexture, MaterialTextureSlot.Albedo),
                ResolveTexture(properties.NormalTexture, MaterialTextureSlot.Normal),
                ResolveTexture(properties.RoughnessTexture, MaterialTextureSlot.Roughness),
                ResolveTexture(properties.MetallicTexture, MaterialTextureSlot.Metallic)));
            _warmedTrailMaterials.Add(reference);
        }
    }

    private void PrepareDecalTrails()
    {
        if (_decalTrailFrames.Length == 0)
            _decalTrailFrames = new DecalTrailFrame?[_frameSets.Length];
        ref DecalTrailFrame? slot = ref _decalTrailFrames[_activeFrameSlot];
        if (_decalTrails.Count != 0)
            slot ??= new DecalTrailFrame();
        _activeTrailFrame = slot;
        slot?.Prepare(_device!, _decalTrails,
            !_editorMode || SceneViewVisible ? _sceneCurrentViewProjection : null,
            _editorMode && GameViewVisible && _gameCameraPresent ? _gameCurrentViewProjection : null);
    }

    private List<DecalTrailFrame.Draw>? TrailDraws(bool gameView) =>
        gameView ? _activeTrailFrame?.GameDraws : _activeTrailFrame?.SceneDraws;

    private void CreateDecalTrailPipelines()
    {
        for (int variant = 0; variant <= (_rayTracingEnabled ? 1 : 0); variant++)
        {
            var description = _compiler!.CompileProgram(Path.Combine(_shaderDirectory, "DecalTrail.slang"),
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                new Dictionary<string, string?> { ["DECAL_RT"] = variant.ToString() });
            IShaderProgram program = _device!.CreateShaderProgram(description);
            _decalTrailPrograms[variant] = program;
            _decalTrailPipelines[variant] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = "DecalTrail",
                ShaderProgram = program,
                VertexLayouts = [ParticleTrailVertex.Layout],
                Topology = PrimitiveTopology.TriangleList,
                CullMode = CullMode.None,
                DepthTest = false,
                DepthWrite = false,
                BlendMode = BlendMode.Alpha,
                ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            });
        }
    }

    private void DrawDecalTrails(ICommandBuffer commands, RenderGraph graph, bool gameView, RenderGraphResource color, RenderGraphResource depth)
    {
        if (TrailDraws(gameView) is not { Count: > 0 } draws || _uniformRing is null) return;
        FrameAllocation frame = gameView ? _particleGameAllocation : _particleSceneAllocation;
        Size2D extent = color.Description.Extent;
        commands.BindGraphicsPipeline(_decalTrailPipeline!);
        commands.BindDescriptorSet(CreateDecalLightingSet(_decalTrailProgram!, gameView, graph, surface: false), 1);
        commands.SetViewport(new Viewport(0, 0, extent.Width, extent.Height, 0, 1));
        commands.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        _trailSets.Clear();
        IBuffer? boundBuffer = null;
        IDescriptorSet? boundSet = null;
        Color boundTint = default;
        foreach (var draw in draws)
        {
            if (boundBuffer != draw.Buffer)
            {
                commands.BindVertexBuffer(0, draw.Buffer);
                boundBuffer = draw.Buffer;
            }
            TrailMaterial material = _frameTrailMaterials[draw.Material];
            if (!_trailSets.TryGetValue(draw.Material, out IDescriptorSet? set))
            {
                set = _decalTrailProgram!.CreateDescriptorSet(0);
                set.WriteUniformBuffer(0, _uniformRing.Buffer, frame.Offset, (ulong)ParticleFrameData.SizeInBytes);
                set.WriteTexture(1, graph.GetTexture(depth));
                set.WriteTexture(2, material.Albedo ?? _defaultMaterialTextures!.WhiteSrgb);
                set.WriteSampler(3, _linearSampler!);
                set.WriteTexture(4, material.Normal ?? _defaultMaterialTextures!.FlatNormal);
                set.WriteTexture(5, material.Roughness ?? _defaultMaterialTextures!.WhiteLinear);
                set.WriteTexture(6, material.Metallic ?? _defaultMaterialTextures!.WhiteLinear);
                _frameSets[_activeFrameSlot].Add(set);
                _trailSets.Add(draw.Material, set);
            }
            if (boundSet != set || boundTint != draw.Tint)
            {
                if (boundSet != set)
                    commands.BindDescriptorSet(set, 0);
                MaterialProperties properties = material.Properties;
                TrailMaterialPush push = new()
                {
                    Color = new Vector4(properties.AlbedoColor * draw.Tint.ToVector3(), properties.Opacity * draw.Tint.A),
                    Surface = new Vector4(properties.NormalScale, properties.Roughness, properties.Metallic, 0f),
                    Sun = new Vector4(_sunDirection, material.Normal?.Format == TextureFormat.BC5Unorm ? 1f : 0f),
                };
                commands.PushConstants(StructuredSpan(in push), ShaderStages.Fragment);
                boundSet = set;
                boundTint = draw.Tint;
            }
            commands.Draw((uint)draw.Count, 1, (uint)draw.First);
        }
    }

    private void DisposeDecalTrails()
    {
        foreach (var slot in _decalTrailFrames) slot?.Dispose();
        _decalTrailFrames = [];
        _activeTrailFrame = null;
        _decalTrails.Clear();
        _trailSets.Clear();
        _frameTrailMaterials.Clear();
        _warmedTrailMaterials.Clear();
        for (int i = 0; i < _decalTrailPipelines.Length; i++)
        {
            _decalTrailPipelines[i]?.Dispose();
            _decalTrailPrograms[i]?.Dispose();
            _decalTrailPipelines[i] = null;
            _decalTrailPrograms[i] = null;
        }
    }
}
