using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;
using Engine.Shaders;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private IShaderProgram? _cloudMarchProgram;
    private IShaderProgram? _cloudCompositeProgram;
    private IGraphicsPipeline? _cloudMarchPipeline;
    private IGraphicsPipeline? _cloudCompositePipeline;
    private ITexture? _cloudProfiles;
    private ITexture? _cloudDetail;
    private ISampler? _cloudDetailSampler;
    private float _cloudWindPhase;
    private readonly uint[] _cloudMasks = new uint[VolumetricCloudNoise.MaskCount];
    private (int X, int Y, IBuffer? Buffer)[] _cloudGrids = [];

    private void PrepareCloudGrid(Vector3 camera, bool gameView)
    {
        if (_cloudMarchPipeline is null || !CloudsEnabled || _skyboxMode != SkyboxMode.Procedural || CloudCoverage <= 0f || CloudDensity <= 0f)
            return;
        int centerX = (int)MathF.Floor((camera.X * 0.001f - _cloudWindPhase) / 6.5f);
        int centerY = (int)MathF.Floor((camera.Z * 0.001f - _cloudWindPhase * 0.63f) / 6.5f);
        ref var grid = ref _cloudGrids[_activeFrameSlot * 2 + (gameView ? 1 : 0)];
        if (grid.Buffer is not null && grid.X == centerX && grid.Y == centerY)
            return;
        grid.Buffer ??= _device!.CreateBuffer(new BufferDescription
        {
            Size = (ulong)_cloudMasks.Length * sizeof(uint),
            ElementStride = sizeof(uint),
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            Memory = MemoryUsage.CpuToGpu,
        });
        VolumetricCloudNoise.BuildCellMasks(_cloudMasks, centerX, centerY);
        _device!.UploadBufferData(grid.Buffer, MemoryMarshal.AsBytes(_cloudMasks.AsSpan()));
        grid.X = centerX;
        grid.Y = centerY;
    }

    public string? CloudsCacheDirectory { get; set; }
    public bool CloudsEnabled { get; set; }
    public float CloudCoverage { get; set; } = 0.30f;
    public float CloudDensity { get; set; } = 0.55f;
    public float CloudWindSpeed { get; set; } = 0.3f;
    public float CloudBottom { get; set; } = 1.3f;
    public float CloudTop { get; set; } = 4.3f;

    private void CreateCloudResources()
    {
        FeatureInfo features = _device!.Features;
        if (!features.SupportsVolumeTextures || !features.SupportsFloatBlending)
        {
            _log?.Information("Volumetric clouds are unavailable: the device lacks volume textures or float blending.");
            return;
        }

        _cloudGrids = new (int, int, IBuffer?)[_frameSets.Length * 2];
        _cloudMarchProgram = CompileCloudProgram("psMain");
        _cloudCompositeProgram = CompileCloudProgram("compositeMain");
        _cloudMarchPipeline = CreateCloudPipeline("CloudRaymarch", _cloudMarchProgram, BlendMode.None);
        _cloudCompositePipeline = CreateCloudPipeline("CloudComposite", _cloudCompositeProgram, BlendMode.Premultiplied);
        _cloudDetailSampler = _device!.CreateSampler(new SamplerDescription
        {
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            AddressMode = AddressMode.Repeat,
        });

        VolumetricCloudNoise.NoiseData noise = LoadCloudNoise();
        _cloudProfiles = CreateCloudTexture3D(VolumetricCloudNoise.ProfileSize, noise.Profiles);
        _cloudDetail = CreateCloudTexture3D(VolumetricCloudNoise.DetailSize, noise.Detail);
    }

    private IShaderProgram CompileCloudProgram(string fragmentEntry)
    {
        ShaderProgramDescription program = _compiler!.CompileProgram(Path.Combine(_shaderDirectory, "Clouds.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, fragmentEntry)]);
        int size = Marshal.SizeOf<CloudsConstants>();
        if (program.Reflection.PushConstants.Count != 1 || program.Reflection.PushConstants[0].Size != (uint)size)
            throw new InvalidOperationException($"Cloud push constant ABI mismatch for '{fragmentEntry}': host uses {size} bytes.");
        return _device!.CreateShaderProgram(program);
    }

    private IGraphicsPipeline CreateCloudPipeline(string name, IShaderProgram program, BlendMode blend) =>
        _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = name,
            ShaderProgram = program,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = blend,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
        });

    private ITexture CreateCloudTexture3D(int size, byte[] data)
    {
        ITexture texture = _device!.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(size, size),
            Format = TextureFormat.R8Unorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
            Dimension = TextureDimension.Texture3D,
            Depth = (uint)size,
        });
        _device.UploadTextureSubresources(texture,
        [
            new TextureSubresourceData { MipLevel = 0, ArrayLayer = 0, Data = data },
        ]);
        return texture;
    }

    private VolumetricCloudNoise.NoiseData LoadCloudNoise()
    {
        string? path = string.IsNullOrEmpty(CloudsCacheDirectory) ? null : Path.Combine(CloudsCacheDirectory, Convert.ToHexString(SHA256.HashData("volumetric-cloud-profiles-v1"u8)).ToLowerInvariant() + ".bin");
        if (path is not null && File.Exists(path))
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                if (VolumetricCloudNoise.ReadCache(stream) is { } cached)
                    return cached;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        _log?.Information("Generating volumetric cloud profiles and detail noise…");
        VolumetricCloudNoise.NoiseData noise = VolumetricCloudNoise.Generate();
        if (path is not null)
        {
            try
            {
                Directory.CreateDirectory(CloudsCacheDirectory!);
                using FileStream stream = File.Create(path);
                VolumetricCloudNoise.WriteCache(stream, noise);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
        return noise;
    }

    private void AddCloudPasses(RenderGraphPass before, RenderGraphPass forward, RenderGraphResource hdr, RenderGraphResource depth, bool gameView)
    {
        if (_cloudMarchPipeline is null)
            return;

        string prefix = gameView ? "Game" : string.Empty;
        Size2D extent = hdr.Description.Extent;
        Size2D halfExtent = new((extent.Width + 1) / 2, (extent.Height + 1) / 2);
        RenderGraphResource raymarch = _graph!.DeclareTransientTexture(prefix + "CloudRadiance", new TextureDescription
        {
            Extent = halfExtent,
            Format = TextureFormat.R16G16B16A16Float,
        });
        bool Visible() => (forward.ShouldExecute?.Invoke() ?? true)
            && _skyboxMode == SkyboxMode.Procedural && CloudsEnabled && CloudCoverage > 0f && CloudDensity > 0f;

        RenderGraphPass march = _graph.AddGraphicsPassBefore(before, prefix + "CloudRaymarch", (commandBuffer, graph) =>
            ExecuteCloudPass(commandBuffer, graph.GetTexture(depth), null, extent, halfExtent, gameView));
        march.ShouldExecute = Visible;
        _graph.ReadsShader(march, depth, PipelineStages.FragmentShader);
        _graph.WritesColor(march, raymarch, clear: false);

        RenderGraphPass composite = _graph.AddGraphicsPassBefore(before, prefix + "CloudComposite", (commandBuffer, graph) =>
            ExecuteCloudPass(commandBuffer, graph.GetTexture(depth), graph.GetTexture(raymarch), extent, extent, gameView));
        composite.ShouldExecute = Visible;
        _graph.ReadsShader(composite, depth, PipelineStages.FragmentShader);
        _graph.ReadsShader(composite, raymarch, PipelineStages.FragmentShader);
        _graph.WritesColor(composite, hdr, clear: false);
    }

    private void ExecuteCloudPass(ICommandBuffer commandBuffer, ITexture depth, ITexture? radiance, Size2D fullExtent, Size2D passExtent, bool gameView)
    {
        Matrix4x4 viewProjection = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        CloudsConstants constants = new()
        {
            InverseViewProjection = viewProjection.Invert(),
            CameraPosition = gameView ? _gameSkyCameraPosition : _sceneSkyCameraPosition,
            CloudBottom = CloudBottom,
            SunDirection = _sunDirection,
            CloudTop = MathF.Max(CloudTop, CloudBottom + 0.01f),
            Extent = new Vector2(fullExtent.Width, fullExtent.Height),
            Coverage = Math.Clamp(CloudCoverage, 0f, 1f),
            Density = Math.Clamp(CloudDensity, 0f, 2f),
            WindOffset = new Vector2(_cloudWindPhase, _cloudWindPhase * 0.63f),
            EnvironmentIntensity = EnvironmentLightIntensity(),
        };
        IShaderProgram program = radiance is null ? _cloudMarchProgram! : _cloudCompositeProgram!;
        IDescriptorSet set = program.CreateDescriptorSet(0);
        set.WriteTexture(0, _cloudProfiles!);
        set.WriteTexture(1, _cloudDetail!);
        set.WriteSampler(2, _linearSampler!);
        set.WriteSampler(3, _cloudDetailSampler!);
        set.WriteTexture(4, depth);
        if (radiance is not null)
            set.WriteTexture(5, radiance);
        set.WriteStorageBuffer(6, _cloudGrids[_activeFrameSlot * 2 + (gameView ? 1 : 0)].Buffer!);
        _frameSets[_activeFrameSlot].Add(set);

        commandBuffer.BindGraphicsPipeline(radiance is null ? _cloudMarchPipeline! : _cloudCompositePipeline!);
        commandBuffer.SetViewport(new Viewport(0f, 0f, passExtent.Width, passExtent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, passExtent.Width, passExtent.Height));
        commandBuffer.BindDescriptorSet(set, 0);
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Fragment);
        commandBuffer.Draw(3);
    }

    private void DisposeCloudResources()
    {
        foreach (var grid in _cloudGrids)
            grid.Buffer?.Dispose();
        _cloudGrids = [];
        _cloudMarchPipeline?.Dispose();
        _cloudCompositePipeline?.Dispose();
        _cloudMarchProgram?.Dispose();
        _cloudCompositeProgram?.Dispose();
        _cloudProfiles?.Dispose();
        _cloudDetail?.Dispose();
        _cloudDetailSampler?.Dispose();
    }
}
