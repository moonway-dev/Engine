using System.Runtime.InteropServices;
using Engine.Scene;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly List<Decal> _decals = [];
    private readonly Dictionary<(AssetReference, AssetReference, AssetReference, AssetReference), IDescriptorSet> _decalSets = [];
    private readonly IShaderProgram?[] _decalPrograms = new IShaderProgram?[2];
    private readonly IGraphicsPipeline?[] _decalPipelines = new IGraphicsPipeline?[2];
    private IShaderProgram? _decalProgram => _decalPrograms[_lastRtMasterEnabled ? 1 : 0];
    private IGraphicsPipeline? _decalPipeline => _decalPipelines[_lastRtMasterEnabled ? 1 : 0];
    private ShaderStages _decalPushStages = ShaderStages.Fragment;

    [StructLayout(LayoutKind.Sequential)]
    private struct DecalPush
    {
        public Matrix4x4 WorldToDecal;
        public Vector4 Color;
        public Vector4 Projection;
        public Vector4 Surface;
        public Vector4 Sun;
    }

    private void AddDecalPass(bool gameView, RenderGraphResource color, RenderGraphResource depth, RenderGraphPass forward)
    {
        RenderGraphPass pass = _graph!.AddGraphicsPass(gameView ? "GameDecals" : "SceneDecals", (commands, graph) => { DrawDecals(commands, graph, gameView, color, depth); DrawDecalTrails(commands, graph, gameView, color, depth); });
        pass.ShouldExecute = () => (_decals.Count != 0 || TrailDraws(gameView) is { Count: > 0 }) && (forward.ShouldExecute?.Invoke() ?? true);
        AddDecalSurfacePass(pass, depth, gameView);
        _graph.WritesColor(pass, color, clear: false);
        _graph.ReadsShader(pass, depth, PipelineStages.FragmentShader);
        _graph.ReadsShader(pass, (gameView ? _gameShadowDepth : _shadowDepth)!, PipelineStages.FragmentShader);
        DeclareClusterLightReads(pass, gameView);
        if (_lastRtMasterEnabled) _graph.ReadsShader(pass, (gameView ? _gameRtResolvedVisibility : _rtResolvedVisibility)!, PipelineStages.FragmentShader);
    }

    private void DrawDecals(ICommandBuffer commands, RenderGraph graph, bool gameView, RenderGraphResource color, RenderGraphResource depth)
    {
        if (_decals.Count == 0 || _uniformRing is null || _linearSampler is null || _defaultMaterialTextures is null)
            return;
        EnsureDecalPipeline();
        Size2D extent = color.Description.Extent;
        Matrix4x4 viewProjection = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        FrameAllocation frame = gameView ? _particleGameAllocation : _particleSceneAllocation;
        ITexture depthTexture = graph.GetTexture(depth);
        _decalSets.Clear();
        commands.BindGraphicsPipeline(_decalPipeline!);
        commands.BindDescriptorSet(CreateDecalLightingSet(_decalProgram!, gameView, graph), 1);
        commands.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        foreach (Decal decal in _decals)
        {
            Vector3 size = decal.Size;
            if (size.X <= 0.0001f || size.Y <= 0.0001f || size.Z <= 0.0001f || decal.Opacity <= 0f)
                continue;
            Matrix4x4 transform = decal.Transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha) * Matrix4x4.CreateScale(size);
            if (MathF.Abs(transform.GetDeterminant()) < 1e-10f || !GetDecalScissor(viewProjection * transform, extent, out Rect scissor))
                continue;
            MaterialProperties? material = decal.MaterialAsset.IsEmpty ? null : MaterialResolver?.Invoke(decal.MaterialAsset)?.Properties;
            AssetReference textureRef = material?.AlbedoTexture ?? decal.Texture;
            var key = (textureRef, material?.NormalTexture ?? default, material?.RoughnessTexture ?? default, material?.MetallicTexture ?? default);
            ITexture normal = ResolveTexture(key.Item2, MaterialTextureSlot.Normal) ?? _defaultMaterialTextures.FlatNormal;
            if (!_decalSets.TryGetValue(key, out IDescriptorSet? set))
            {
                ITexture texture = textureRef.IsEmpty ? _defaultMaterialTextures.WhiteSrgb
                    : TextureResolver?.Invoke(textureRef, MaterialTextureSlot.Albedo) ?? _defaultMaterialTextures.WhiteSrgb;
                set = _decalProgram!.CreateDescriptorSet(0);
                set.WriteUniformBuffer(0, _uniformRing.Buffer, frame.Offset, (ulong)ParticleFrameData.SizeInBytes);
                set.WriteTexture(1, texture);
                set.WriteSampler(2, _linearSampler);
                set.WriteTexture(3, depthTexture);
                set.WriteTexture(4, normal);
                set.WriteTexture(5, key.Item3.IsEmpty ? _defaultMaterialTextures.WhiteLinear : TextureResolver?.Invoke(key.Item3, MaterialTextureSlot.Roughness) ?? _defaultMaterialTextures.WhiteLinear);
                set.WriteTexture(6, key.Item4.IsEmpty ? _defaultMaterialTextures.WhiteLinear : TextureResolver?.Invoke(key.Item4, MaterialTextureSlot.Metallic) ?? _defaultMaterialTextures.WhiteLinear);
                _frameSets[_activeFrameSlot].Add(set);
                _decalSets.Add(key, set);
            }
            Vector3 axis = decal.Transform.Up.Normalized;
            Color colorValue = decal.Color;
            DecalPush push = new()
            {
                WorldToDecal = transform.Invert(),
                Color = new Vector4(colorValue.R * (material?.AlbedoColor.X ?? 1f), colorValue.G * (material?.AlbedoColor.Y ?? 1f), colorValue.B * (material?.AlbedoColor.Z ?? 1f), Math.Clamp(colorValue.A * decal.Opacity * (material?.Opacity ?? 1f), 0f, 1f)),
                Projection = new Vector4(axis, MathF.Cos(Math.Clamp(decal.AngleFade, 0f, 180f) * MathUtil.DegToRad)),
                Surface = new Vector4(material?.NormalScale ?? 0f, material?.Roughness ?? 1f, material?.Metallic ?? 0f, material is null ? 0f : 1f),
                Sun = new Vector4(_sunDirection, normal.Format == TextureFormat.BC5Unorm ? 1f : 0f),
            };
            commands.SetScissor(scissor);
            commands.BindDescriptorSet(set, 0);
            commands.PushConstants(StructuredSpan(in push), _decalPushStages);
            commands.Draw(3);
        }
    }

    private IDescriptorSet CreateDecalLightingSet(IShaderProgram program, bool gameView, RenderGraph graph, bool surface = true)
    {
        IDescriptorSet set = program.CreateDescriptorSet(1);
        FrameAllocation shadow = gameView ? _gameShadowAllocation : _shadowAllocation;
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, shadow.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        set.WriteTexture(1, graph.GetTexture((gameView ? _gameShadowDepth : _shadowDepth)!));
        set.WriteSampler(2, _shadowCompareSampler!);
        BindClusteredLighting(set, gameView, 3, 4, 5);
        set.WriteTexture(6, _iblResources!.Irradiance);
        set.WriteTexture(7, _iblResources.PrefilteredSpecular);
        set.WriteTexture(8, _iblResources.BrdfLut);
        set.WriteSampler(9, _iblResources.Sampler);
        if (surface)
        {
            set.WriteTexture(12, graph.GetTexture((gameView ? _gameDecalNormal : _sceneDecalNormal)!));
            set.WriteTexture(13, graph.GetTexture((gameView ? _gameDecalMaterial : _sceneDecalMaterial)!));
        }
        if (_lastRtMasterEnabled)
        {
            set.WriteTexture(10, graph.GetTexture((gameView ? _gameRtResolvedVisibility : _rtResolvedVisibility)!));
            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
            set.WriteUniformBuffer(11, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
        }
        _frameSets[_activeFrameSlot].Add(set);
        return set;
    }

    private static bool GetDecalScissor(Matrix4x4 clipTransform, Size2D extent, out Rect scissor)
    {
        float minX = 1f, minY = 1f, maxX = -1f, maxY = -1f;
        int behind = 0;
        for (int i = 0; i < 8; i++)
        {
            Vector4 clip = Vector4.Transform(new Vector4((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f, 1f), clipTransform);
            if (clip.W <= 0.0001f)
            {
                behind++;
                continue;
            }
            float x = clip.X / clip.W;
            float y = clip.Y / clip.W;
            minX = MathF.Min(minX, x);
            minY = MathF.Min(minY, y);
            maxX = MathF.Max(maxX, x);
            maxY = MathF.Max(maxY, y);
        }
        if (behind == 8)
        {
            scissor = default;
            return false;
        }
        if (behind != 0)
        {
            scissor = new Rect(0, 0, extent.Width, extent.Height);
            return true;
        }
        if (minX > 1f || maxX < -1f || minY > 1f || maxY < -1f)
        {
            scissor = default;
            return false;
        }
        int left = Math.Clamp((int)MathF.Floor((minX * 0.5f + 0.5f) * extent.Width) - 1, 0, (int)extent.Width);
        int top = Math.Clamp((int)MathF.Floor((minY * 0.5f + 0.5f) * extent.Height) - 1, 0, (int)extent.Height);
        int right = Math.Clamp((int)MathF.Ceiling((maxX * 0.5f + 0.5f) * extent.Width) + 1, 0, (int)extent.Width);
        int bottom = Math.Clamp((int)MathF.Ceiling((maxY * 0.5f + 0.5f) * extent.Height) + 1, 0, (int)extent.Height);
        scissor = new Rect(left, top, (uint)(right - left), (uint)(bottom - top));
        return right > left && bottom > top;
    }

    private void EnsureDecalPipeline()
    {
        if (_decalPipeline is not null)
            return;
        int variant = _lastRtMasterEnabled ? 1 : 0;
        var description = _compiler!.CompileProgram(Path.Combine(_shaderDirectory, "Decal.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], new Dictionary<string, string?> { ["DECAL_RT"] = variant.ToString() });
        IShaderProgram program = _device!.CreateShaderProgram(description);
        _decalPrograms[variant] = program;
        if (description.Reflection.PushConstants.Count > 0)
            _decalPushStages = description.Reflection.PushConstants[0].Stages;
        _decalPipelines[variant] = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "Decals",
            ShaderProgram = program,
            VertexLayouts = [],
            Topology = PrimitiveTopology.TriangleList,
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = BlendMode.Alpha,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
        });
    }

    private void DisposeDecals()
    {
        DisposeDecalSurface();
        _decals.Clear();
        _decalSets.Clear();
        for (int i = 0; i < _decalPipelines.Length; i++)
        {
            _decalPipelines[i]?.Dispose();
            _decalPipelines[i] = null;
            _decalPrograms[i]?.Dispose();
            _decalPrograms[i] = null;
        }
    }
}

