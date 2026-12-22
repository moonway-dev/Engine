using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly record struct TemporalViewPlan(Size2D RenderSize, Size2D OutputSize, TemporalQuality Quality,
        TemporalFeature? UpscaleFeature, bool RayReconstruction)
    {
        public bool Enabled => UpscaleFeature.HasValue || RayReconstruction;
    }

    private sealed class TemporalViewState(uint id)
    {
        public uint Id { get; } = id;
        public TemporalFrameParameters Parameters;
        public bool HasPreviousCamera;
        public TemporalFeature? PreviousFeature;
        public TemporalFeature? EvaluatedFeature;
        public bool NativeHistoryWritten;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VendorMotionConstants
    {
        public Matrix4x4 PreviousSkyFromCurrentClip;
        public Vector4 JitterAndDelta;
        public float ScreenYSign;
        public uint Reset;
        public Vector2 Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VendorFallbackConstants
    {
        public Size2D OutputExtent;
        public Vector2 Jitter;
    }

    private readonly TemporalViewState _sceneTemporal = new(0);
    private readonly TemporalViewState _gameTemporal = new(1);
    private readonly Dictionary<(TemporalFeature Feature, TemporalQuality Quality, Size2D Output), Size2D> _vendorRenderSizes = [];
    private readonly Dictionary<string, (IShaderProgram Program, IComputePipeline Pipeline)> _vendorPasses = new(StringComparer.Ordinal);
    private readonly HashSet<(TemporalFeature Feature, string Reason)> _reportedUpscalerSupport = [];
    private TemporalSettings _temporalSettings;
    private TemporalViewPlan _sceneTemporalPlan;
    private TemporalViewPlan _gameTemporalPlan;
    private RenderGraphResource? _sceneVendorMotion;
    private const float UnproductiveFrameGenerationTimeout = 8f;

    private FrameGenerationMode _frameGenerationPlan;
    private bool _frameGenerationHistoryValid;
    private bool _frameGenerationRequested;
    private ulong _generatedPresentCount;
    private string _reportedStopReason = string.Empty;
    private float _unproductiveFrameGenerationSeconds;

    private void TrackFrameGenerationProgress(float deltaTime)
    {
        if (_generatedPresentCount != 0 || FrameGenerationFocused?.Invoke() == false)
        {
            _unproductiveFrameGenerationSeconds = 0f;
            return;
        }
        _unproductiveFrameGenerationSeconds += MathF.Max(deltaTime, 0f);
        if (_unproductiveFrameGenerationSeconds < UnproductiveFrameGenerationTimeout)
            return;
        _unproductiveFrameGenerationSeconds = 0f;
        FrameGenerationMode mode = _frameGenerationPlan;
        TemporalFeature feature = mode == FrameGenerationMode.Fsr ? TemporalFeature.FsrFrameGeneration : TemporalFeature.DlssFrameGeneration;
        string reason = $"The {_rhi!.Backend} SDK accepted the frame generation inputs but never presented a generated frame.";
        _log?.Warning(reason);
        _rhi.Temporal?.DisableFeature(feature, reason);
        StopFrameGeneration(reason);
    }

    public TemporalSettings TemporalSettings
    {
        get => _temporalSettings;
        set
        {
            _temporalSettings = value.Normalized();
            _frameGenerationRequested |= _temporalSettings.FrameGeneration != FrameGenerationMode.Off;
        }
    }

    public TemporalUpscaler ActiveUpscaler => PrimaryTemporalView.EvaluatedFeature switch
    {
        TemporalFeature.DlssSuperResolution or TemporalFeature.DlssRayReconstruction => TemporalUpscaler.Dlss,
        TemporalFeature.FsrUpscaling => TemporalUpscaler.Fsr,
        _ => TemporalUpscaler.Native,
    };

    public FrameGenerationMode ActiveFrameGeneration { get; private set; }

    public Func<bool>? FrameGenerationFocused { get; set; }

    public ulong GeneratedFrameCount => _generatedPresentCount;

    public bool FrameGenerationProducing => ActiveFrameGeneration != FrameGenerationMode.Off && _generatedPresentCount > 0;

    public bool RayReconstructionActive => PrimaryTemporalView.EvaluatedFeature == TemporalFeature.DlssRayReconstruction;

    public (GraphicsBackend Backend, string DeviceName)? GraphicsAdapter => _rhi is { } rhi
        ? (rhi.Backend, rhi.Device.Features.DeviceName) : null;

    private TemporalViewState PrimaryTemporalView => _editorMode && GameViewVisible && _gameCameraPresent ? _gameTemporal : _sceneTemporal;

    public TemporalFeatureSupport GetTemporalSupport(TemporalFeature feature, FrameGenerationMode mode = FrameGenerationMode.Off)
    {
        TemporalFeatureSupport support = _rhi?.Temporal?.GetSupport(feature, mode)
            ?? new(false, "No vendor temporal graphics implementation is available on this backend.");
        if (!_temporalEnabled && support.Supported)
            return new(false, "Vendor temporal graphics requires the renderer's compute path.", support.Implementation);
        if (feature == TemporalFeature.DlssRayReconstruction && support.Supported)
        {
            if (!_rayTracingEnabled || !_rtMasterEnabled || !RayTracingReflectionsEnabled)
                return new(false, "Ray Reconstruction requires ray-traced reflections.", support.Implementation);
            if (EffectiveShadowMode == ShadowMode.RayTraced)
                return new(false, "Ray Reconstruction requires raster shadows or shadows off; the ray-traced shadow path is already denoised.", support.Implementation);
        }
        if (feature is TemporalFeature.DlssFrameGeneration or TemporalFeature.FsrFrameGeneration)
        {
            if (_rhi?.Backend == GraphicsBackend.Vulkan)
                return new(false, "Frame Generation requires the Direct3D 12 backend.", support.Implementation);
            if (HasPostProcessStage(PostProcessStage.AfterUI))
                return new(false, "Frame Generation is incompatible with After UI post-processing.", support.Implementation);
            if (_editorMode)
            {
                const string editorReason = "Frame Generation is only active when running in the separate Player.";
                return support with { Reason = support.Supported ? editorReason : $"{editorReason} {support.Reason}" };
            }
        }
        return support;
    }

    public bool FrameGenerationRequiresRestart(FrameGenerationMode mode)
    {
        FrameGenerationMode startup = _rhiModule.StartupTemporal.FrameGeneration;
        return !_editorMode && mode != FrameGenerationMode.Off
            && _rhi?.Backend is GraphicsBackend.DirectX12 or GraphicsBackend.Vulkan
            && (startup == FrameGenerationMode.Off || (mode == FrameGenerationMode.Fsr) != (startup == FrameGenerationMode.Fsr));
    }

    private FrameGenerationMode SelectFrameGeneration()
    {
        FrameGenerationMode mode = TemporalSettings.FrameGeneration;
        if (_editorMode || mode == FrameGenerationMode.Off)
            return FrameGenerationMode.Off;
        TemporalFeature feature = mode == FrameGenerationMode.Fsr ? TemporalFeature.FsrFrameGeneration : TemporalFeature.DlssFrameGeneration;
        return GetTemporalSupport(feature, mode).Supported ? mode : FrameGenerationMode.Off;
    }

    private TemporalViewPlan SelectTemporalView(Size2D output)
    {
        TemporalSettings settings = TemporalSettings;
        TemporalFeature? feature = settings.Upscaler switch
        {
            TemporalUpscaler.Dlss => TemporalFeature.DlssSuperResolution,
            TemporalUpscaler.Fsr => TemporalFeature.FsrUpscaling,
            _ => null,
        };
        Size2D render = output;
        if (feature is { } upscale && GetTemporalSupport(upscale).Supported
            && VendorRenderSize(upscale, settings.Quality, output) is { } upscaleSize)
            render = upscaleSize;
        else
            feature = null;

        if (settings.Upscaler == TemporalUpscaler.Dlss && settings.RayReconstruction
            && GetTemporalSupport(TemporalFeature.DlssRayReconstruction).Supported
            && VendorRenderSize(TemporalFeature.DlssRayReconstruction, settings.Quality, output) is { } rrSize)
            return new(rrSize, output, settings.Quality, render == rrSize ? feature : null, true);

        return new(render, output, feature.HasValue ? settings.Quality : TemporalQuality.Quality, feature, false);
    }

    private Size2D? VendorRenderSize(TemporalFeature feature, TemporalQuality quality, Size2D output)
    {
        var key = (feature, quality, output);
        if (_vendorRenderSizes.TryGetValue(key, out Size2D cached))
            return cached;
        Size2D render = _rhi!.Temporal!.GetRenderSize(feature, quality, output);
        if (render.Width <= 0 || render.Height <= 0 || render.Width > output.Width || render.Height > output.Height)
            return null;
        if (_vendorRenderSizes.Count >= 12)
            _vendorRenderSizes.Clear();
        _vendorRenderSizes.Add(key, render);
        return render;
    }

    private TemporalViewPlan VendorPlan(bool gameView) => gameView ? _gameTemporalPlan : _sceneTemporalPlan;

    private TemporalViewState VendorView(bool gameView) => gameView ? _gameTemporal : _sceneTemporal;

    private float TemporalScreenYSign => _rhi!.Backend == GraphicsBackend.Vulkan ? 1f : -1f;

    private Vector2 ProjectedJitter(Vector2 jitter) => new(-jitter.X, -jitter.Y * TemporalScreenYSign);

    private Vector2 ViewJitter(uint frame, bool gameView)
    {
        TemporalViewPlan plan = VendorPlan(gameView);
        if (!plan.Enabled)
            return AntialiasingJitter(frame);
        float scale = (float)plan.OutputSize.Width / plan.RenderSize.Width;
        uint phases = (uint)Math.Clamp(MathF.Round(8f * scale * scale), 8f, 128f);
        return TemporalJitter.Sample(frame % phases) * 2f;
    }

    private void SetTemporalCamera(TemporalViewState state, TemporalViewPlan plan, Camera camera, Vector2 jitter, float deltaTime)
    {
        Matrix4x4 view = camera.ViewMatrix;
        Matrix4x4 projection = camera.ProjectionMatrix;
        state.Parameters = new TemporalFrameParameters
        {
            RenderSize = plan.RenderSize,
            OutputSize = plan.OutputSize,
            View = view,
            Projection = projection,
            PreviousView = state.HasPreviousCamera ? state.Parameters.View : view,
            PreviousProjection = state.HasPreviousCamera ? state.Parameters.Projection : projection,
            Jitter = ProjectedJitter(jitter),
            Exposure = Exposure,
            NearPlane = camera.NearPlane,
            FarPlane = camera.FarPlane,
            VerticalFov = camera.FieldOfViewY,
            DeltaTime = deltaTime,
            Reset = !state.HasPreviousCamera,
            FrameId = SubmittedFrameCount,
            ViewId = state.Id,
        };
        state.EvaluatedFeature = null;
        state.NativeHistoryWritten = false;
    }

    private void InvalidateTemporalView(TemporalViewState state)
    {
        if (state.HasPreviousCamera)
            _rhi?.Temporal?.Invalidate(state.Id);
        state.HasPreviousCamera = false;
        state.PreviousFeature = null;
        state.EvaluatedFeature = null;
        state.NativeHistoryWritten = false;
        if (ReferenceEquals(state, _sceneTemporal))
            _frameGenerationHistoryValid = false;
    }

    private void CommitVendorView(bool gameView)
    {
        TemporalViewState state = VendorView(gameView);
        state.HasPreviousCamera = true;
        state.PreviousFeature = state.EvaluatedFeature;
        if (!VendorPlan(gameView).Enabled)
            return;
        TemporalHistory history = gameView ? _gameHistory : _sceneHistory;
        if (state.NativeHistoryWritten)
            history.Commit();
        else
            history.Invalidate();
    }

    private void EnsureVendorShader(string entry)
    {
        if (_vendorPasses.ContainsKey(entry))
            return;
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(Path.Combine(_shaderDirectory, "TemporalInputs.slang"),
            [(ShaderStage.Compute, entry)]));
        try
        {
            if (entry == "motionMain")
                ValidateRtPushAbi(program.Reflection, Marshal.SizeOf<VendorMotionConstants>(), "Vendor motion");
            else if (entry == "fallbackMain")
                ValidateRtPushAbi(program.Reflection, Marshal.SizeOf<VendorFallbackConstants>(), "Vendor fallback");
            IComputePipeline pipeline = _device.CreateComputePipeline(new ComputePipelineDescription { Name = entry, ShaderProgram = program });
            _vendorPasses.Add(entry, (program, pipeline));
        }
        catch
        {
            program.Dispose();
            throw;
        }
    }

    private IDescriptorSet VendorSet(ICommandBuffer commandBuffer, string entry)
    {
        var (program, pipeline) = _vendorPasses[entry];
        IDescriptorSet set = program.CreateDescriptorSet(0);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(pipeline);
        return set;
    }

    private static void DispatchVendorPass(ICommandBuffer commandBuffer, IDescriptorSet set, Size2D size)
    {
        commandBuffer.BindDescriptorSet(set, 0);
        commandBuffer.Dispatch((uint)(size.Width + 7) / 8, (uint)(size.Height + 7) / 8);
    }

    private RenderGraphResource AddVendorMotion(RenderGraphPass before, bool gameView, Func<bool> visible)
    {
        EnsureVendorShader("motionMain");
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource motion = (gameView ? _gameMotionTarget : _motionTarget)!;
        if (VendorPlan(gameView).Enabled || !TaaActive)
        {
            RenderGraphPass particles = _graph!.AddGraphicsPassBefore(before, $"{prefix}ParticleVendorMotion",
                (commandBuffer, graph) => ExecuteParticleMotionPass(commandBuffer, graph, gameView));
            _graph.WritesColor(particles, motion, clear: false);
            _graph.ReadsShader(particles, depth, PipelineStages.FragmentShader);
            particles.ShouldExecute = () => visible() && (gameView ? _gameParticleDraws : _sceneParticleDraws).Count > 0;
        }

        RenderGraphResource output = _graph!.DeclareTransientTexture($"{prefix}VendorMotion", new TextureDescription
        {
            Extent = motion.Description.Extent,
            Format = TextureFormat.R16G16Float,
        });
        RenderGraphPass pass = _graph.AddComputePassBefore(before, $"{prefix}PrepareVendorMotion", (commandBuffer, graph) =>
        {
            TemporalFrameParameters parameters = VendorView(gameView).Parameters;
            Matrix4x4 previousRotation = parameters.PreviousView;
            Matrix4x4 currentRotation = parameters.View;
            previousRotation.M14 = previousRotation.M24 = previousRotation.M34 = 0f;
            currentRotation.M14 = currentRotation.M24 = currentRotation.M34 = 0f;
            Vector2 previousJitter = ProjectedJitter(gameView ? _gamePreviousJitter : _scenePreviousJitter);
            Vector2 delta = parameters.Jitter - previousJitter;
            VendorMotionConstants constants = new()
            {
                PreviousSkyFromCurrentClip = parameters.PreviousProjection * previousRotation * currentRotation.Invert() * parameters.Projection.Invert(),
                JitterAndDelta = new Vector4(parameters.Jitter.X, parameters.Jitter.Y, delta.X, delta.Y),
                ScreenYSign = TemporalScreenYSign,
                Reset = parameters.Reset ? 1u : 0u,
            };
            IDescriptorSet set = VendorSet(commandBuffer, "motionMain");
            set.WriteTexture(0, graph.GetTexture(motion));
            set.WriteStorageImage(1, graph.GetTexture(output));
            commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
            DispatchVendorPass(commandBuffer, set, output.Description.Extent);
        });
        pass.ShouldExecute = visible;
        _graph.ReadsSampled(pass, motion);
        _graph.WritesStorage(pass, output);
        return output;
    }

    private (RenderGraphResource Color, RenderGraphResource Bloom, RenderGraphPass Anchor, RenderGraphPass BloomPass) AddVendorHdr(bool gameView)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        TemporalViewPlan plan = VendorPlan(gameView);
        TemporalViewState state = VendorView(gameView);
        RenderGraphResource hdr = (gameView ? _gameHdrTarget : _hdrTarget)!;
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource motion = (gameView ? _gameMotionTarget : _motionTarget)!;
        RenderGraphResource bloom = (gameView ? _gameBloomTarget : _bloomTarget)!;
        RenderGraphResource output = graph.DeclareTransientTexture($"{prefix}VendorHdr", new TextureDescription
        {
            Extent = plan.OutputSize,
            Format = hdr.Description.Format,
        });
        Func<bool> visible = () => (gameView ? _gameForwardPass : _forwardPass)!.ShouldExecute?.Invoke() ?? true;
        RenderGraphPass anchor = graph.AddComputePass($"{prefix}PostAnchor", (_, _) => { });
        anchor.ShouldExecute = static () => false;
        RenderGraphPass bloomPass = graph.AddComputePass(gameView ? "GameBloom" : "Bloom",
            (commandBuffer, renderGraph) => ExecuteBloomPass(commandBuffer, renderGraph, output, bloom));
        bloomPass.ShouldExecute = visible;
        graph.ReadsSampled(bloomPass, output);
        graph.WritesStorage(bloomPass, bloom);

        RenderGraphResource vendorMotion = AddVendorMotion(bloomPass, gameView, visible);
        if (!gameView)
            _sceneVendorMotion = vendorMotion;
        RenderGraphResource? gi = gameView ? _gameGiTarget : _giTarget;
        RenderGraphPass? giTrace = gi is not null && _lastGiViaRt ? AddRtGiTrace(gameView, bloomPass, visible) : null;
        RenderGraphPass? reflectionTrace = _lastRtMasterEnabled && RayTracingReflectionsEnabled
            && (gameView ? _gameRtRawReflection : _rtRawReflection) is not null
            ? AddRtReflectionTrace(gameView, bloomPass) : null;
        if (_ambientOcclusionActive && AmbientOcclusionMode == AmbientOcclusionMode.RayTraced)
            AddRtaoTrace(gameView, bloomPass);
        if (gi is not null && giTrace is null)
        {
            RenderGraphResource rawGi = gi;
            RenderGraphPass ssgi = graph.AddComputePassBefore(bloomPass, gameView ? "GameScreenSpaceGI" : "ScreenSpaceGI", (commandBuffer, renderGraph) =>
                ExecuteSsgiPass(commandBuffer, renderGraph, (gameView ? _gameSsgiBounce : _ssgiBounce)!, depth,
                    (gameView ? _gameSsgiNormal : _ssgiNormal)!, rawGi, gameView ? _ssgiGameAllocation : _ssgiSceneAllocation));
            graph.ReadsSampled(ssgi, (gameView ? _gameSsgiBounce : _ssgiBounce)!);
            graph.ReadsSampled(ssgi, depth);
            graph.ReadsSampled(ssgi, (gameView ? _gameSsgiNormal : _ssgiNormal)!);
            graph.WritesStorage(ssgi, rawGi);
            ssgi.ShouldExecute = visible;
            RenderGraphPass resolve = AddSsgiResolve(gameView, bloomPass);
            resolve.ShouldExecute = visible;
            gi = (gameView ? _gameGiHistoryWrite : _sceneGiHistoryWrite)!;
        }

        bool RayInputsReady() => reflectionTrace?.ShouldExecute?.Invoke() == true
            && (giTrace is null || giTrace.ShouldExecute?.Invoke() == true);
        bool NeedsRegularColor() => visible() && state.EvaluatedFeature != TemporalFeature.DlssRayReconstruction;

        if (plan.RayReconstruction)
        {
            RenderGraphResource rawColor = hdr;
            if (gi is not null)
                rawColor = AddVendorGiComposite(gameView, bloomPass, rawColor, gi, giTrace, RayInputsReady, raw: true);
            if (_temporalEnabled && ScreenSpaceReflectionsEnabled)
                rawColor = AddScreenSpaceReflections(gameView, rawColor, bloomPass);
            RenderGraphResource rawReflections = (gameView ? _gameRtRawReflection : _rtRawReflection)!;
            RenderGraphResource originalSpecular = (gameView ? _gameRtSpecular : _rtSpecular)!;
            RenderGraphResource rrColor = graph.DeclareTransientTexture($"{prefix}RawReflectionComposite", hdr.Description);
            RenderGraphResource rrBase = rawColor;
            RenderGraphPass composite = graph.AddComputePassBefore(bloomPass, $"{prefix}RawReflectionComposite", (commandBuffer, renderGraph) =>
                ExecuteRtCompositePass(commandBuffer, renderGraph, rrBase, rawReflections, originalSpecular, rawReflections, rrColor, gameView));
            graph.ReadsSampled(composite, rrBase);
            graph.ReadsSampled(composite, rawReflections);
            graph.ReadsSampled(composite, originalSpecular);
            graph.WritesStorage(composite, rrColor);
            composite.ShouldExecute = RayInputsReady;
            RenderGraphResource rrTransparent = AddVendorTransparency(gameView, rrColor, bloomPass, RayInputsReady, "Raw");
            var (diffuseAlbedo, hitDistance) = AddVendorRayGuides(gameView, bloomPass, RayInputsReady);
            AddVendorEvaluation(bloomPass, gameView, TemporalFeature.DlssRayReconstruction, rrTransparent, depth, vendorMotion, output, RayInputsReady,
                diffuse: diffuseAlbedo, hitDistance: hitDistance);
        }

        RenderGraphResource regularColor = hdr;
        if (gi is not null)
            regularColor = AddVendorGiComposite(gameView, bloomPass, regularColor, gi, giTrace, NeedsRegularColor, raw: false);
        if (_temporalEnabled && ScreenSpaceReflectionsEnabled && !plan.RayReconstruction)
            regularColor = AddScreenSpaceReflections(gameView, regularColor, bloomPass);
        if (reflectionTrace is not null)
        {
            AddConditionalRtReflectionChain(gameView, regularColor, bloomPass, reflectionTrace, NeedsRegularColor);
            regularColor = (gameView ? _gameRtCompositeTarget : _rtCompositeTarget)!;
        }
        if (_ambientOcclusionActive)
            regularColor = AddAmbientOcclusion(gameView, regularColor, bloomPass, addTrace: false);
        RenderGraphResource transparent = AddVendorTransparency(gameView, regularColor, bloomPass, NeedsRegularColor, string.Empty);
        if (plan.UpscaleFeature is { } feature)
        {
            RenderGraphResource? reactive = feature == TemporalFeature.FsrUpscaling
                ? AddVendorReactiveMask(bloomPass, prefix, regularColor, transparent, NeedsRegularColor) : null;
            AddVendorEvaluation(bloomPass, gameView, feature, transparent, depth, vendorMotion, output, NeedsRegularColor, reactive: reactive);
        }
        AddVendorFallback(bloomPass, gameView, transparent, depth, motion, output, () => visible() && state.EvaluatedFeature is null);
        return (output, bloom, anchor, bloomPass);
    }

    private RenderGraphResource AddVendorTransparency(bool gameView, RenderGraphResource source, RenderGraphPass before, Func<bool> visible, string variant)
    {
        RenderGraphResource color = AddConditionalTransparentPass(gameView, source, before, visible, variant);
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphPass particles = _graph!.AddGraphicsPassBefore(before, $"{prefix}{variant}Particles",
            (commandBuffer, graph) => ExecuteParticlePass(commandBuffer, graph, gameView));
        _graph.WritesColor(particles, color, clear: false);
        _graph.ReadsShader(particles, (gameView ? _gameDepth : _mainDepth)!, PipelineStages.FragmentShader);
        DeclareClusterLightReads(particles, gameView);
        particles.ShouldExecute = () => visible() && (gameView ? _gameParticleDraws : _sceneParticleDraws).Count > 0;
        return color;
    }

    private RenderGraphResource AddVendorGiComposite(bool gameView, RenderGraphPass before, RenderGraphResource color,
        RenderGraphResource gi, RenderGraphPass? trace, Func<bool> execute, bool raw)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphResource output = raw ? graph.DeclareTransientTexture($"{prefix}RawGiColor", color.Description)
            : (gameView ? _gameCompositeTarget : _compositeTarget)!;
        RenderGraphResource resolved = gi;
        RenderGraphPass composite = graph.AddComputePassBefore(before, $"{prefix}{(raw ? "Raw" : string.Empty)}GiComposite",
            (commandBuffer, renderGraph) => ExecuteGiCompositePass(commandBuffer, renderGraph, color, resolved, output, gameView, trace));
        composite.ShouldExecute = execute;
        if (!raw && trace is not null)
            resolved = AddConditionalRtDenoiseChain(gameView, 2, gi, trace, composite, out _, execute);
        graph.ReadsSampled(composite, color);
        graph.ReadsSampled(composite, resolved);
        if (trace is not null)
            DeclareGiMaterialInputs(composite, gameView);
        else
        {
            graph.ReadsSampled(composite, (gameView ? _gameSsgiNormal : _ssgiNormal)!);
            graph.ReadsSampled(composite, _rayTracingEnabled
                ? (gameView ? _gameRtDiffuseResponse : _rtDiffuseResponse)!
                : (gameView ? _gameSsgiDiffuse : _ssgiDiffuse)!);
        }
        graph.WritesStorage(composite, output);
        return output;
    }

    private void DeclareGiMaterialInputs(RenderGraphPass pass, bool gameView)
    {
        _graph!.ReadsSampled(pass, (gameView ? _gameRtDiffuseResponse : _rtDiffuseResponse)!);
        _graph.ReadsSampled(pass, (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!);
    }

    private (RenderGraphResource Diffuse, RenderGraphResource HitDistance) AddVendorRayGuides(bool gameView, RenderGraphPass before, Func<bool> execute)
    {
        EnsureVendorShader("rayGuidesMain");
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphResource metadata = (gameView ? _gameRtReflectionValidity : _rtReflectionValidity)!;
        RenderGraphResource material = (gameView ? _gameRtDiffuseResponse : _rtDiffuseResponse)!;
        RenderGraphResource specular = (gameView ? _gameRtSpecular : _rtSpecular)!;
        Size2D extent = VendorPlan(gameView).RenderSize;
        RenderGraphResource hitDistance = _graph!.DeclareTransientTexture($"{prefix}SpecularHitDistance", new TextureDescription
        {
            Extent = extent,
            Format = TextureFormat.R32Float,
        });
        RenderGraphResource diffuse = _graph.DeclareTransientTexture($"{prefix}DiffuseAlbedo", new TextureDescription
        {
            Extent = extent,
            Format = TextureFormat.R16G16B16A16Float,
        });
        RenderGraphPass pass = _graph.AddComputePassBefore(before, $"{prefix}PrepareRayReconstructionGuides", (commandBuffer, graph) =>
        {
            IDescriptorSet set = VendorSet(commandBuffer, "rayGuidesMain");
            set.WriteTexture(2, graph.GetTexture(metadata));
            set.WriteStorageImage(3, graph.GetTexture(hitDistance));
            set.WriteTexture(10, graph.GetTexture(material));
            set.WriteTexture(11, graph.GetTexture(specular));
            set.WriteStorageImage(12, graph.GetTexture(diffuse));
            DispatchVendorPass(commandBuffer, set, extent);
        });
        pass.ShouldExecute = execute;
        _graph.ReadsSampled(pass, metadata);
        _graph.ReadsSampled(pass, material);
        _graph.ReadsSampled(pass, specular);
        _graph.WritesStorage(pass, hitDistance);
        _graph.WritesStorage(pass, diffuse);
        return (diffuse, hitDistance);
    }

    private RenderGraphResource AddVendorReactiveMask(RenderGraphPass before, string prefix, RenderGraphResource opaque,
        RenderGraphResource transparent, Func<bool> execute)
    {
        EnsureVendorShader("reactiveMaskMain");
        RenderGraphResource output = _graph!.DeclareTransientTexture($"{prefix}FsrReactive", new TextureDescription
        {
            Extent = opaque.Description.Extent,
            Format = TextureFormat.R8Unorm,
        });
        RenderGraphPass pass = _graph.AddComputePassBefore(before, $"{prefix}FsrReactive", (commandBuffer, graph) =>
        {
            IDescriptorSet set = VendorSet(commandBuffer, "reactiveMaskMain");
            set.WriteTexture(4, graph.GetTexture(opaque));
            set.WriteTexture(5, graph.GetTexture(transparent));
            set.WriteStorageImage(6, graph.GetTexture(output));
            DispatchVendorPass(commandBuffer, set, output.Description.Extent);
        });
        pass.ShouldExecute = execute;
        _graph.ReadsSampled(pass, opaque);
        _graph.ReadsSampled(pass, transparent);
        _graph.WritesStorage(pass, output);
        return output;
    }

    private void AddVendorEvaluation(RenderGraphPass before, bool gameView, TemporalFeature feature, RenderGraphResource color,
        RenderGraphResource depth, RenderGraphResource motion, RenderGraphResource output, Func<bool> execute,
        RenderGraphResource? reactive = null, RenderGraphResource? diffuse = null, RenderGraphResource? hitDistance = null)
    {
        string prefix = gameView ? "Game" : "Scene";
        TemporalViewState state = VendorView(gameView);
        RenderGraphResource? specular = hitDistance is not null ? (gameView ? _gameRtSpecularResponse : _rtSpecularResponse) : null;
        RenderGraphResource? normals = hitDistance is not null ? (gameView ? _gameRtNormalRoughness : _rtNormalRoughness) : null;
        RenderGraphPass pass = _graph!.AddComputePassBefore(before, $"{prefix}{feature}", (commandBuffer, graph) =>
        {
            ITexture? Texture(RenderGraphResource? resource) => resource is not null ? graph.GetTexture(resource) : null;
            TemporalFrame frame = new()
            {
                Parameters = state.Parameters with { Reset = state.Parameters.Reset || state.PreviousFeature != feature },
                Feature = feature,
                Quality = VendorPlan(gameView).Quality,
                Color = graph.GetTexture(color),
                Depth = graph.GetTexture(depth),
                Motion = graph.GetTexture(motion),
                Output = graph.GetTexture(output),
                ReactiveMask = Texture(reactive),
                DiffuseAlbedo = Texture(diffuse),
                SpecularAlbedo = Texture(specular),
                NormalRoughness = Texture(normals),
                SpecularHitDistance = Texture(hitDistance),
            };
            if (_rhi!.Temporal?.Evaluate(commandBuffer, in frame) == true)
                state.EvaluatedFeature = feature;
        });
        pass.ShouldExecute = execute;
        foreach (RenderGraphResource? resource in new[] { color, depth, motion, reactive, hitDistance, diffuse, specular, normals })
            if (resource is not null)
                _graph.ReadsSampled(pass, resource);
        _graph.WritesStorageAndTransfer(pass, output);
    }

    private void AddVendorFallback(RenderGraphPass before, bool gameView, RenderGraphResource color, RenderGraphResource depth,
        RenderGraphResource motion, RenderGraphResource output, Func<bool> execute)
    {
        EnsureVendorShader("fallbackMain");
        string prefix = gameView ? "Game" : "Scene";
        TemporalViewState state = VendorView(gameView);
        RenderGraphResource read = (gameView ? _gameHistoryRead : _historyRead)!;
        RenderGraphResource write = (gameView ? _gameHistoryWrite : _historyWrite)!;
        RenderGraphPass taa = _graph!.AddComputePassBefore(before, $"{prefix}VendorFallbackTaa", (commandBuffer, graph) =>
        {
            ExecuteTemporalPass(commandBuffer, graph, color, motion, depth, read, write, gameView ? _gameHistory : _sceneHistory);
            state.NativeHistoryWritten = true;
        });
        taa.ShouldExecute = () => execute() && SupportsAntialiasing(AntialiasingMode.Taa);
        foreach (RenderGraphResource resource in new[] { color, motion, depth, read })
            _graph.ReadsSampled(taa, resource);
        _graph.WritesStorage(taa, write);

        RenderGraphPass resolve = _graph.AddComputePassBefore(before, $"{prefix}VendorFallbackResolve", (commandBuffer, graph) =>
        {
            IDescriptorSet set = VendorSet(commandBuffer, "fallbackMain");
            set.WriteTexture(7, graph.GetTexture(state.NativeHistoryWritten ? write : color));
            set.WriteSampler(8, _linearSampler!);
            set.WriteStorageImage(9, graph.GetTexture(output));
            VendorFallbackConstants constants = new() { OutputExtent = output.Description.Extent, Jitter = state.Parameters.Jitter };
            commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
            DispatchVendorPass(commandBuffer, set, constants.OutputExtent);
        });
        resolve.ShouldExecute = execute;
        _graph.ReadsSampled(resolve, color);
        _graph.ReadsSampled(resolve, write);
        _graph.WritesStorage(resolve, output);
    }

    private sealed class PresentationTexture(RenderGraphResource resource, ITexture[] slots)
    {
        public RenderGraphResource Resource { get; } = resource;
        public ITexture[] Slots { get; } = slots;
        public RenderGraphResourceState[] States { get; } = Enumerable.Repeat(RenderGraphResourceState.Undefined, slots.Length).ToArray();
    }

    private readonly List<PresentationTexture> _presentationTextures = [];
    private IGraphicsPipeline? _presentationUiCopyPipeline;
    private TextureFormat _presentationUiFormat;
    private bool _reportedGeneratedFrames;
    private (TemporalSettings Settings, TemporalUpscaler Upscaler, bool RayReconstruction, FrameGenerationMode FrameGeneration)? _lastTemporalReport;

    private RenderGraphResource ImportPresentationTexture(string name, Size2D extent, TextureFormat format, TextureUsage usage)
    {
        ITexture[] textures = new ITexture[_frameSets.Length];
        try
        {
            for (int slot = 0; slot < textures.Length; slot++)
                textures[slot] = _device!.CreateTexture(new TextureDescription { Extent = extent, Format = format, Usage = usage | TextureUsage.Sampled });
            RenderGraphResource resource = _graph!.ImportTexture(name, textures[0], ImageLayout.Undefined);
            _presentationTextures.Add(new(resource, textures));
            return resource;
        }
        catch
        {
            foreach (ITexture? texture in textures)
                texture?.Dispose();
            throw;
        }
    }

    private void RebindPresentationTextures()
    {
        foreach (PresentationTexture export in _presentationTextures)
            _graph!.RebindImportedTexture(export.Resource, export.Slots[_activeFrameSlot], export.States[_activeFrameSlot]);
    }

    private void CommitPresentationTextureStates()
    {
        foreach (PresentationTexture export in _presentationTextures)
            export.States[_activeFrameSlot] = export.Resource.CurrentState;
    }

    private void DisposePresentationTextures()
    {
        foreach (PresentationTexture export in _presentationTextures)
        foreach (ITexture texture in export.Slots)
            texture.Dispose();
        _presentationTextures.Clear();
    }

    private void StopFrameGeneration(string reason)
    {
        if (ActiveFrameGeneration != FrameGenerationMode.Off && reason != _reportedStopReason)
        {
            _reportedStopReason = reason;
            _log?.Information($"Frame Generation stopped: {reason}");
        }
        _rhi?.Temporal?.SetFrameGeneration(FrameGenerationMode.Off);
        ActiveFrameGeneration = FrameGenerationMode.Off;
        _frameGenerationHistoryValid = false;
    }

    private RenderGraphPass AddFrameGenerationPasses(RenderGraphPass tonemapPass, RenderGraphResource hudless, RenderGraphResource realOutput)
    {
        RenderGraph graph = _graph!;
        RenderGraphResource hudlessExport = ImportPresentationTexture("FrameGenerationHudless", hudless.Description.Extent,
            hudless.Description.Format, TextureUsage.TransferDestination | TextureUsage.TransferSource);
        AddPostProcessCopy(tonemapPass, hudless, hudlessExport);
        AddPostProcessCopy(tonemapPass, hudless, realOutput);
        RenderGraphResource? ui = AddUiPasses(tonemapPass, realOutput, captureUi: true);
        RenderGraphResource depth = _mainDepth!;
        RenderGraphResource depthExport = ImportPresentationTexture("FrameGenerationDepth", depth.Description.Extent,
            depth.Description.Format, TextureUsage.TransferDestination | TextureUsage.DepthAttachment);
        RenderGraphResource motionExport = ImportPresentationTexture("FrameGenerationMotion", depth.Description.Extent,
            TextureFormat.R16G16Float, TextureUsage.TransferDestination);
        Func<bool> visible = () => tonemapPass.ShouldExecute?.Invoke() ?? true;
        FrameGenerationMode mode = _frameGenerationPlan;
        RenderGraphPass prepare = graph.AddComputePass("PrepareFrameGeneration", (commandBuffer, renderGraph) =>
        {
            TemporalPresentationFrame frame = new()
            {
                Parameters = _sceneTemporal.Parameters with { Reset = _sceneTemporal.Parameters.Reset || !_frameGenerationHistoryValid },
                Mode = mode,
                HudlessColor = renderGraph.GetTexture(hudlessExport),
                Depth = renderGraph.GetTexture(depthExport),
                Motion = renderGraph.GetTexture(motionExport),
                UiColor = ui is not null && GameUi is { Visible: true, HasContent: true } ? renderGraph.GetTexture(ui) : null,
            };
            if (_rhi!.Temporal?.PrepareFrameGeneration(commandBuffer, in frame) == true)
            {
                ActiveFrameGeneration = mode;
                _frameGenerationHistoryValid = true;
                _reportedStopReason = string.Empty;
                TrackFrameGenerationProgress(_sceneTemporal.Parameters.DeltaTime);
            }
            else
                StopFrameGeneration("the SDK rejected the frame inputs.");
        });
        prepare.ShouldExecute = visible;
        RenderGraphResource motion = _sceneVendorMotion ?? AddVendorMotion(prepare, gameView: false, visible);
        AddPresentationGeometryCopy(depth, depthExport, motion, motionExport, prepare, visible);
        foreach (RenderGraphResource resource in new[] { hudlessExport, depthExport, motionExport })
            graph.ReadsSampled(prepare, resource, PipelineStages.AllCommands);
        if (ui is not null)
            graph.ReadsSampled(prepare, ui, PipelineStages.AllCommands);
        return prepare;
    }

    private void AddPresentationGeometryCopy(RenderGraphResource depth, RenderGraphResource depthExport, RenderGraphResource motion,
        RenderGraphResource motionExport, RenderGraphPass before, Func<bool> execute)
    {
        RenderGraphPass copy = _graph!.AddTransferPassBefore(before, "FrameGenerationGeometry", (commandBuffer, graph) =>
        {
            commandBuffer.CopyImage(graph.GetTexture(depth), ImageLayout.TransferSrcOptimal, graph.GetTexture(depthExport), ImageLayout.TransferDstOptimal);
            commandBuffer.CopyImage(graph.GetTexture(motion), ImageLayout.TransferSrcOptimal, graph.GetTexture(motionExport), ImageLayout.TransferDstOptimal);
        });
        copy.ShouldExecute = execute;
        _graph.ReadsTransfer(copy, depth);
        _graph.ReadsTransfer(copy, motion);
        _graph.WritesTransfer(copy, depthExport);
        _graph.WritesTransfer(copy, motionExport);
    }

    private RenderGraphResource AddPresentationUiCopy(RenderGraphResource ui, RenderGraphPass upload, Func<bool> execute)
    {
        TextureFormat format = ui.Description.Format;
        if (_presentationUiCopyPipeline is null || format != _presentationUiFormat)
        {
            _presentationUiCopyPipeline?.Dispose();
            _presentationUiCopyPipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = "FrameGenerationUiCopy",
                ShaderProgram = _uiCompositeProgram!,
                VertexLayouts = [],
                CullMode = CullMode.None,
                DepthTest = false,
                DepthWrite = false,
                ColorAttachmentFormats = [format],
            });
            _presentationUiFormat = format;
        }
        RenderGraphResource output = ImportPresentationTexture("FrameGenerationUi", ui.Description.Extent, format, TextureUsage.ColorAttachment | TextureUsage.TransferSource);
        RenderGraphPass copy = _graph!.AddGraphicsPass("FrameGenerationUiCapture", (commandBuffer, graph) =>
            ExecuteUiCompositePass(commandBuffer, graph.GetTexture(ui), _presentationUiCopyPipeline!));
        copy.ShouldExecute = execute;
        _graph.DependsOn(copy, upload);
        _graph.ReadsSampled(copy, ui);
        _graph.WritesColor(copy, output, clear: true, Vector4.Zero);
        return output;
    }

    private void ReportTemporalState(int presented)
    {
        if (ActiveUpscaler == TemporalUpscaler.Native)
        {
            TemporalFeature? requestedFeature = TemporalSettings.Upscaler switch
            {
                TemporalUpscaler.Dlss => TemporalFeature.DlssSuperResolution,
                TemporalUpscaler.Fsr => TemporalFeature.FsrUpscaling,
                _ => null,
            };
            if (requestedFeature is { } feature)
            {
                TemporalFeatureSupport support = GetTemporalSupport(feature);
                if (_reportedUpscalerSupport.Add((feature, support.Reason)))
                    _log?.Information($"Requested temporal upscaler {feature} remained Native; support: Supported={support.Supported}, Reason='{support.Reason}', Implementation='{support.Implementation ?? "unavailable"}'.");
            }
        }

        var report = (TemporalSettings, ActiveUpscaler, RayReconstructionActive, ActiveFrameGeneration);
        bool generated = presented > 1;
        if (_lastTemporalReport == report && (_reportedGeneratedFrames || !generated)
            || _lastTemporalReport is null && TemporalSettings == default)
            return;
        _lastTemporalReport = report;
        _reportedGeneratedFrames = generated;
        TemporalFrameParameters parameters = PrimaryTemporalView.Parameters;
        _log?.Information($"Temporal graphics: upscaler {ActiveUpscaler} (requested {TemporalSettings.Upscaler}/{TemporalSettings.Quality}), "
            + $"ray reconstruction {(RayReconstructionActive ? "active" : "off")} (requested {TemporalSettings.RayReconstruction}), "
            + $"frame generation {ActiveFrameGeneration} (requested {TemporalSettings.FrameGeneration}), "
            + $"render {parameters.RenderSize.Width}x{parameters.RenderSize.Height} to {parameters.OutputSize.Width}x{parameters.OutputSize.Height}, presented {presented}.");
        FrameGenerationMode requested = TemporalSettings.FrameGeneration;
        if (!_editorMode && requested != FrameGenerationMode.Off && ActiveFrameGeneration == FrameGenerationMode.Off)
        {
            TemporalFeature feature = requested == FrameGenerationMode.Fsr ? TemporalFeature.FsrFrameGeneration : TemporalFeature.DlssFrameGeneration;
            TemporalFeatureSupport support = GetTemporalSupport(feature, requested);
            _log?.Information($"Frame Generation inactive: {(support.Supported ? "The SDK did not accept the frame inputs." : support.Reason)}");
        }
    }

    private void DisposeVendorShaders()
    {
        _presentationUiCopyPipeline?.Dispose();
        _presentationUiCopyPipeline = null;
        foreach (var (program, pipeline) in _vendorPasses.Values)
        {
            pipeline.Dispose();
            program.Dispose();
        }
        _vendorPasses.Clear();
        _vendorRenderSizes.Clear();
    }
}
