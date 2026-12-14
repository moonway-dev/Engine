using System.Globalization;
using System.IO.Compression;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public enum AntialiasingMode
{
    Off,
    Taa,
    Fxaa,
    Smaa,
    Msaa,
    Msaa2x,
    Msaa8x,
    Msaa16x,
    SmaaT2x,
}

public enum SmaaQuality
{
    Low,
    Medium,
    High,
    Ultra,
}

public sealed partial class RendererModule
{
    private static readonly AntialiasingMode[] MsaaModes = [AntialiasingMode.Msaa16x, AntialiasingMode.Msaa8x, AntialiasingMode.Msaa, AntialiasingMode.Msaa2x];
    private const TextureFormat AaHistoryFormat = TextureFormat.R16G16B16A16Float;
    private const TextureFormat AaColorFormat = TextureFormat.B8G8R8A8Srgb;
    private const TextureFormat SmaaIntermediateFormat = TextureFormat.R8G8B8A8UNorm;
    private readonly Dictionary<(string Entry, SmaaQuality? Quality), (IShaderProgram Program, IGraphicsPipeline Pipeline)> _aaPipelines = [];
    private readonly Dictionary<(IShaderProgram Program, uint Samples), IGraphicsPipeline> _msaaPipelines = [];
    private uint _supportedMsaaCounts;
    private SmaaQuality _smaaQuality = SmaaQuality.High;
    private SmaaQuality _activeSmaaQuality;
    private AntialiasingMode _antialiasing = AntialiasingMode.Taa;
    private AntialiasingMode _activeAntialiasing;
    private IGraphicsPipeline? _msaaForwardPipeline;
    private IGraphicsPipeline? _msaaRtForwardPipeline;
    private IGraphicsPipeline? _msaaSsgiPipeline;
    private IGraphicsPipeline? _msaaRtSsgiPipeline;
    private IGraphicsPipeline? _msaaSkyPipeline;
    private ITexture? _smaaArea;
    private ITexture? _smaaSearch;
    private ISampler? _smaaPointSampler;
    private RenderGraphResource? _sceneToneOutput;
    private (RenderGraphPass Pass, RenderGraphResource Color)? _sceneMsaaClear;
    private (RenderGraphPass Pass, RenderGraphResource Color)? _gameMsaaClear;

    public AntialiasingMode Antialiasing
    {
        get => _antialiasing;
        set => _antialiasing = Enum.IsDefined(value) ? value : AntialiasingMode.Taa;
    }

    public SmaaQuality SmaaQuality
    {
        get => _smaaQuality;
        set => _smaaQuality = Enum.IsDefined(value) ? value : SmaaQuality.High;
    }

    public bool SupportsMsaa => _supportedMsaaCounts != 0;

    public bool SupportsAntialiasing(AntialiasingMode mode) => MsaaSamples(mode) > 1
        ? (_supportedMsaaCounts & MsaaSamples(mode)) != 0
        : mode switch
        {
            AntialiasingMode.Taa => _temporalEnabled && Environment.GetEnvironmentVariable("ENGINE_NOTAA") != "1",
            AntialiasingMode.SmaaT2x => _temporalEnabled,
            _ => true,
        };

    public AntialiasingMode EffectiveAntialiasing
    {
        get
        {
            if (SupportsAntialiasing(Antialiasing))
                return Antialiasing;
            if (Antialiasing == AntialiasingMode.Taa)
                return AntialiasingMode.Off;
            if (Antialiasing == AntialiasingMode.SmaaT2x)
                return AntialiasingMode.Smaa;
            uint requested = MsaaSamples(Antialiasing);
            foreach (AntialiasingMode mode in MsaaModes)
                if (MsaaSamples(mode) <= requested && SupportsAntialiasing(mode))
                    return mode;
            return AntialiasingMode.Fxaa;
        }
    }

    public static uint MsaaSamples(AntialiasingMode mode) => mode switch
    {
        AntialiasingMode.Msaa2x => 2,
        AntialiasingMode.Msaa => 4,
        AntialiasingMode.Msaa8x => 8,
        AntialiasingMode.Msaa16x => 16,
        _ => 1,
    };

    private void DetectMsaaSupport()
    {
        _supportedMsaaCounts = 0;
        foreach (AntialiasingMode mode in MsaaModes)
        {
            uint samples = MsaaSamples(mode);
            if (_device!.SupportsMultisampling(AaHistoryFormat, samples) && _device.SupportsMultisampling(TextureFormat.D32Float, samples))
                _supportedMsaaCounts |= samples;
        }
        _log!.Information($"Supported MSAA counts: {string.Join(", ", MsaaModes.Reverse().Where(SupportsAntialiasing).Select(MsaaSamples).Prepend(1u))}");
    }

    private bool TaaActive => _activeAntialiasing == AntialiasingMode.Taa;
    private bool SmaaTemporalActive => _activeAntialiasing == AntialiasingMode.SmaaT2x;
    public static bool UsesSmaa(AntialiasingMode mode) => mode is AntialiasingMode.Smaa or AntialiasingMode.SmaaT2x;
    private uint ActiveMsaaSamples => MsaaSamples(_activeAntialiasing);
    private bool MsaaActive => ActiveMsaaSamples > 1;
    private bool PostAaActive => _activeAntialiasing == AntialiasingMode.Fxaa || UsesSmaa(_activeAntialiasing);

    private Vector2 AntialiasingJitter(uint frame) => TaaActive ? TemporalJitter.Sample(frame)
        : SmaaTemporalActive ? new Vector2(0.25f, 0.25f) * ((frame & 1u) == 0u ? 1f : -1f) : Vector2.Zero;

    private RenderGraphResource AddForwardColor(RenderGraphPass pass, RenderGraphResource target, bool clear = true, Vector4 color = default)
    {
        if (!MsaaActive)
        {
            _graph!.WritesColor(pass, target, clear, color);
            return target;
        }

        RenderGraphResource multisampled = _graph!.DeclareTransientTexture($"{target.Name}MSAA", new TextureDescription
        {
            Extent = target.Description.Extent,
            Format = target.Description.Format,
            SampleCount = ActiveMsaaSamples,
        });
        _graph.WritesColor(pass, multisampled, clear, color, resolve: target);
        return multisampled;
    }

    private void AddForwardHdr(RenderGraphPass pass, RenderGraphResource color, RenderGraphResource depth, bool gameView)
    {
        if (!MsaaActive)
        {
            _graph!.WritesColor(pass, color, clear: true, SkyColor);
            _graph.WritesDepth(pass, depth, clear: true);
            return;
        }

        RenderGraphResource multisampledColor = AddForwardColor(pass, color, clear: false);
        RenderGraphResource multisampledDepth = _graph!.DeclareTransientTexture($"{depth.Name}MSAA", new TextureDescription
        {
            Extent = depth.Description.Extent,
            Format = depth.Description.Format,
            SampleCount = ActiveMsaaSamples,
        });
        _graph.WritesDepth(pass, multisampledDepth, clear: false, resolve: depth);
        Size2D extent = color.Description.Extent;
        RenderGraphPass sky = _graph.AddGraphicsPassBefore(pass, gameView ? "GameMsaaSky" : "SceneMsaaSky", (commandBuffer, _) =>
        {
            if (_skyboxMode == SkyboxMode.Procedural)
                ExecuteSkyPass(commandBuffer, extent, gameView, _msaaSkyPipeline);
        });
        sky.ShouldExecute = () => pass.ShouldExecute?.Invoke() ?? true;
        _graph.WritesColor(sky, multisampledColor, clear: true, SkyColor);
        _graph.WritesDepth(sky, multisampledDepth, clear: true);
        if (gameView)
            _gameMsaaClear = (sky, multisampledColor);
        else
            _sceneMsaaClear = (sky, multisampledColor);
    }

    private RenderGraphResource ToneOutput(string name, RenderGraphResource output, bool requiresIntermediate = false) => PostAaActive || requiresIntermediate
        ? _graph!.DeclareTransientTexture(name, new TextureDescription { Extent = output.Description.Extent, Format = output.Description.Format })
        : output;

    private void AddPostAntialiasing(RenderGraphPass tone, RenderGraphResource source, RenderGraphResource output, bool gameView)
    {
        if (!PostAaActive)
            return;

        string prefix = gameView ? "Game" : "Scene";
        if (_activeAntialiasing == AntialiasingMode.Fxaa)
        {
            AddPass("Fxaa", "fxaaMain", source, output);
            return;
        }

        TextureDescription intermediate = new() { Extent = output.Description.Extent, Format = SmaaIntermediateFormat };
        RenderGraphResource edges = _graph!.DeclareTransientTexture($"{prefix}SmaaEdges", intermediate);
        RenderGraphResource weights = _graph.DeclareTransientTexture($"{prefix}SmaaWeights", intermediate);
        AddPass("SmaaEdges", "edgesMain", source, edges);
        AddPass("SmaaWeights", "weightsMain", edges, weights);
        RenderGraphResource spatialOutput = SmaaTemporalActive ? ToneOutput($"{prefix}SmaaSpatial", output) : output;
        AddPass("SmaaBlend", "blendMain", source, spatialOutput, weights);
        if (SmaaTemporalActive)
            AddSmaaTemporalPass(tone, spatialOutput, output, gameView, prefix);

        void AddPass(string name, string entry, RenderGraphResource input, RenderGraphResource target, RenderGraphResource? auxiliary = null)
        {
            RenderGraphPass pass = _graph!.AddGraphicsPass(prefix + name, (commandBuffer, graph) =>
                ExecutePostAntialiasing(commandBuffer, graph, entry, input, auxiliary, target.Description.Extent, gameView));
            pass.ShouldExecute = () => tone.ShouldExecute?.Invoke() ?? true;
            _graph.ReadsSampled(pass, input);
            if (auxiliary is not null)
                _graph.ReadsSampled(pass, auxiliary);
            _graph.WritesColor(pass, target, clear: entry == "edgesMain", Vector4.Zero);
        }
    }

    private void ExecutePostAntialiasing(ICommandBuffer commandBuffer, RenderGraph graph, string entry, RenderGraphResource input,
        RenderGraphResource? auxiliary, Size2D extent, bool gameView)
    {
        var (program, pipeline) = _aaPipelines[AaPipelineKey(entry)];
        IDescriptorSet set = program.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(input));
        if (entry == "edgesMain")
            set.WriteSampler(2, _smaaPointSampler!);
        else
            set.WriteSampler(1, _linearSampler!);
        if (auxiliary is not null)
            set.WriteTexture(3, graph.GetTexture(auxiliary));
        if (entry == "weightsMain")
        {
            set.WriteTexture(4, _smaaArea!);
            set.WriteTexture(5, _smaaSearch!);
        }
        uint frame = gameView ? _gameJitterIndex : _sceneJitterIndex;
        float phase = SmaaTemporalActive && entry == "weightsMain" ? (frame & 1u) + 1u : 0f;
        DrawAaPass(commandBuffer, pipeline, set, extent, new Vector4(phase, 0f, 0f, 0f));
    }

    private void EnsureAntialiasingResources()
    {
        if (_activeAntialiasing == AntialiasingMode.Fxaa)
            EnsureAaPipeline("fxaaMain", AaColorFormat);
        else if (UsesSmaa(_activeAntialiasing))
        {
            EnsureAaPipeline("edgesMain", SmaaIntermediateFormat);
            EnsureAaPipeline("weightsMain", SmaaIntermediateFormat);
            EnsureAaPipeline("blendMain", AaColorFormat);
            if (SmaaTemporalActive)
                EnsureAaPipeline("smaaResolveMain", AaColorFormat, AaHistoryFormat);
            _smaaArea ??= CreateSmaaLookup("Area", 160, 560, SmaaIntermediateFormat, 4);
            _smaaSearch ??= CreateSmaaLookup("Search", 64, 16, TextureFormat.R8Unorm, 1);
            _smaaPointSampler ??= _device!.CreateSampler(new SamplerDescription
            {
                MagFilter = FilterMode.Nearest,
                MinFilter = FilterMode.Nearest,
                AddressMode = AddressMode.Clamp,
            });
        }
        else if (MsaaActive)
        {
            _msaaForwardPipeline = GetMsaaPipeline(_pbrProgram!, "PBRForwardMSAA");
            if (_pbrRtProgram is not null)
                _msaaRtForwardPipeline = GetMsaaPipeline(_pbrRtProgram, "PBRForwardRtMSAA");
            if (_pbrSsgiProgram is not null)
                _msaaSsgiPipeline = GetMsaaPipeline(_pbrSsgiProgram, "PBRForwardSsgiMSAA", formats: SsgiColorFormats());
            if (_pbrRtSsgiProgram is not null)
                _msaaRtSsgiPipeline = GetMsaaPipeline(_pbrRtSsgiProgram, "PBRForwardRtSsgiMSAA", formats: SsgiColorFormats());
            if (_pbrVgProgram is not null)
                _msaaVgForwardPipeline = GetMsaaPipeline(_pbrVgProgram, "PBRForwardVgMSAA", vertexPulling: true);
            if (_pbrRtVgProgram is not null)
                _msaaRtVgForwardPipeline = GetMsaaPipeline(_pbrRtVgProgram, "PBRForwardRtVgMSAA", vertexPulling: true);
            if (_pbrSsgiVgProgram is not null)
                _msaaSsgiVgForwardPipeline = GetMsaaPipeline(_pbrSsgiVgProgram, "PBRForwardSsgiVgMSAA", vertexPulling: true, formats: SsgiColorFormats());
            if (_pbrRtSsgiVgProgram is not null)
                _msaaRtSsgiVgForwardPipeline = GetMsaaPipeline(_pbrRtSsgiVgProgram, "PBRForwardRtSsgiVgMSAA", vertexPulling: true, formats: SsgiColorFormats());
            _msaaSkyPipeline = GetMsaaPipeline(_skyProgram!, "ProceduralSkyMSAA", sky: true);
        }
    }

    private IGraphicsPipeline GetMsaaPipeline(IShaderProgram program, string name, bool sky = false, bool vertexPulling = false,
        IReadOnlyList<TextureFormat>? formats = null)
    {
        uint samples = ActiveMsaaSamples;
        if (_msaaPipelines.TryGetValue((program, samples), out IGraphicsPipeline? pipeline))
            return pipeline;
        pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = $"{name}{samples}x",
            ShaderProgram = program,
            VertexLayouts = sky || vertexPulling ? [] : [Vertex.Layout],
            CullMode = CullMode.None,
            DepthWrite = !sky,
            DepthCompare = sky ? CompareOp.LessOrEqual : CompareOp.Less,
            ColorAttachmentFormats = sky ? [AaHistoryFormat] : formats ?? PbrColorFormats(),
            DepthAttachmentFormat = TextureFormat.D32Float,
            SampleCount = samples,
        });
        _msaaPipelines.Add((program, samples), pipeline);
        return pipeline;
    }

    private (string Entry, SmaaQuality? Quality) AaPipelineKey(string entry) =>
        (entry, entry is "edgesMain" or "weightsMain" ? _activeSmaaQuality : null);

    private void EnsureAaPipeline(string entry, params TextureFormat[] formats)
    {
        var key = AaPipelineKey(entry);
        if (_aaPipelines.ContainsKey(key))
            return;
        Dictionary<string, string?>? defines = key.Quality is { } quality ? new() { ["SMAA_QUALITY"] = ((int)quality).ToString(CultureInfo.InvariantCulture) } : null;
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(Path.Combine(_shaderDirectory, "Antialiasing.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, entry)], defines));
        try
        {
            IGraphicsPipeline pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = entry,
                ShaderProgram = program,
                VertexLayouts = [],
                CullMode = CullMode.None,
                DepthTest = false,
                DepthWrite = false,
                ColorAttachmentFormats = formats,
            });
            _aaPipelines.Add(key, (program, pipeline));
        }
        catch
        {
            program.Dispose();
            throw;
        }
    }

    private ITexture CreateSmaaLookup(string name, int width, int height, TextureFormat format, int bytesPerPixel)
    {
        using Stream resource = typeof(RendererModule).Assembly.GetManifestResourceStream($"Engine.Rendering.Smaa.{name}.gz")
            ?? throw new InvalidOperationException($"Missing SMAA lookup texture '{name}'.");
        using GZipStream compressed = new(resource, CompressionMode.Decompress);
        byte[] data = new byte[width * height * bytesPerPixel];
        compressed.ReadExactly(data);
        ITexture texture = _device!.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(width, height),
            Format = format,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        try
        {
            _device.UploadTextureData(texture, data);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void DisposeAntialiasingResources()
    {
        foreach (var (program, pipeline) in _aaPipelines.Values)
        {
            pipeline.Dispose();
            program.Dispose();
        }
        _aaPipelines.Clear();
        _smaaPointSampler?.Dispose();
        _smaaArea?.Dispose();
        _smaaSearch?.Dispose();
        foreach (IGraphicsPipeline pipeline in _msaaPipelines.Values)
            pipeline.Dispose();
        _msaaPipelines.Clear();
    }
}
