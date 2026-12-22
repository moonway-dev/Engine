using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Scene;
using Engine.Shaders;

namespace Engine.Rendering;

public sealed partial class RendererModule : IUpdatableModule
{
    public const string LogCategory = "Renderer";

    private readonly RhiModule _rhiModule;
    private readonly string _shaderDirectory;
    private readonly List<RenderItem> _items = [];
    private readonly List<Light> _lights = [];
    private readonly Light[] _prefabPreviewLights =
    [
        Light.Directional(new Vector3(-0.45f, -0.8f, 0.55f), new Vector3(1f, 0.98f, 0.94f), 1.25f),
    ];
    private readonly List<ShadowCasterBounds> _shadowCasterBounds = [];
    private readonly List<Light> _sceneLightBuffer = [];
    private readonly List<MeshRenderer> _activeComponentKeys = [];
    private readonly Dictionary<MeshRenderer, Transform?> _activeComponents = [];
    private readonly Stack<GameObject> _sceneTraversal = [];
    private readonly List<(RayTracingDrawItem Draw, float Depth)> _transparentItems = [];
    private IReadOnlyList<Light> _activeLights = [];
    private readonly List<Material> _materials = [];
    private readonly Dictionary<MeshRenderer, List<RenderItem?>> _sceneItems = [];
    private readonly Dictionary<MeshRenderer, List<Material?>> _sceneMaterials = [];
    private readonly Dictionary<(MeshRenderer Component, int Part), SceneMaterialState> _sceneMaterialStates = [];
    private readonly Dictionary<AssetReference, ResolvedMaterial?> _frameMaterialResolutions = [];
    private readonly Dictionary<(AssetReference, MaterialTextureSlot), long> _frameTextureRevisions = [];
    private bool _materialIdle;
    private List<IDescriptorSet>[] _frameSets = [];
    private IEngineContext? _context;
    private IRHI? _rhi;
    private IDevice? _device;
    private ILogger? _log;
    private SlangShaderCompiler? _compiler;
    private RenderGraph? _graph;
    private FrameUniformRing? _uniformRing;
    private IGraphicsPipeline? _shadowPipeline;
    private IGraphicsPipeline? _pbrPipeline;
    private IGraphicsPipeline? _pbrSsgiPipeline;
    private IGraphicsPipeline? _pbrRtSsgiPipeline;
    private IGraphicsPipeline? _pbrTransparentPipeline;
    private IShaderProgram? _pbrTransparentProgram;
    private IShaderProgram? _pbrRtTransparentProgram;
    private IGraphicsPipeline? _tonemapPipeline;
    private IShaderProgram? _debugLinesProgram;
    private IGraphicsPipeline? _debugLinesPipeline;
    private (IBuffer? Buffer, ulong Capacity)[] _debugLinesBuffers = [];
    private uint _debugLinesVertexCount;
    private IShaderProgram? _skyProgram;
    private IGraphicsPipeline? _skyPipeline;
    private SkyboxMode _skyboxMode = SkyboxMode.SolidColor;
    private Vector3 _sunDirection = new(0.35f, 0.45f, -0.55f);
    private Vector3 _sceneSkyCameraPosition;
    private Vector3 _gameSkyCameraPosition;
    public Func<bool>? ShouldPresentFrame { get; set; }
    public event Action? FramePresented;
    public ulong SubmittedFrameCount { get; private set; }
    public ulong PresentedFrameCount { get; private set; }
    public ulong SkippedAcquireCount { get; private set; }
    public ulong ThrottledFrameCount { get; private set; }
    public bool HasPresentationFeedback => _rhi?.LastFramePresented.HasValue == true;
    public Action? ColliderGizmoSource { get; set; }
    private IComputePipeline? _bloomPipeline;
    private IComputePipeline? _temporalPipeline;
    private IComputePipeline? _rtGiTemporalPipeline;
    private IComputePipeline? _ssgiPipeline;
    private IComputePipeline? _ssrPipeline;
    private IComputePipeline? _ssaoPipeline;
    private IComputePipeline? _aoTemporalPipeline;
    private IComputePipeline? _aoSpatialPipeline;
    private IComputePipeline? _aoCompositePipeline;
    private IRayTracingPipeline? _rtaoPipeline;
    private ShaderBindingTable? _rtaoSbt;
    private IComputePipeline? _giCompositePipeline;
    private IShaderProgram? _shadowProgram;
    private IShaderProgram? _ssgiProgram;
    private IShaderProgram? _ssrProgram;
    private IShaderProgram? _ssaoProgram;
    private IShaderProgram? _aoTemporalProgram;
    private IShaderProgram? _aoSpatialProgram;
    private IShaderProgram? _aoCompositeProgram;
    private IShaderProgram? _rtaoProgram;
    private IShaderProgram? _giCompositeProgram;
    private IShaderProgram? _pbrProgram;
    private IShaderProgram? _pbrSsgiProgram;
    private IShaderProgram? _pbrRtSsgiProgram;
    private IShaderProgram? _tonemapProgram;
    private IShaderProgram? _bloomProgram;
    private IShaderProgram? _temporalProgram;
    private IShaderProgram? _rtGiTemporalProgram;
    private IShaderProgram? _rtTemporalProgram;
    private IComputePipeline? _rtTemporalPipeline;
    private readonly Dictionary<(bool GameView, int Effect), RtDenoiserHistory> _rtDenoisers = [];
    private readonly List<(RtDenoiserHistory History, RenderGraphResource ColorRead, RenderGraphResource ColorWrite, RenderGraphResource MomentsRead, RenderGraphResource MomentsWrite, RenderGraphResource GeometryRead, RenderGraphResource GeometryWrite, bool GameView, int Effect)> _rtDenoiserStates = [];
    private IShaderProgram? _rtReflectionTemporalProgram;
    private IComputePipeline? _rtReflectionTemporalPipeline;
    private ITexture? _bloomFallbackTexture;
    private ImageBasedLightingResources? _iblResources;
    private RenderGraphResource? _shadowDepth;
    private RenderGraphResource? _gameShadowDepth;
    private RenderGraphResource? _mainDepth;
    private RenderGraphResource? _hdrTarget;
    private RenderGraphResource? _motionTarget;
    private RenderGraphResource? _historyRead;
    private RenderGraphResource? _historyWrite;
    private RenderGraphResource? _sceneReflectionHistoryRead;
    private RenderGraphResource? _sceneReflectionHistoryWrite;
    private RenderGraphResource? _gameReflectionHistoryRead;
    private RenderGraphResource? _gameReflectionHistoryWrite;
    private RenderGraphResource? _giTarget;
    private RenderGraphResource? _rtGiFiltered;
    private RenderGraphResource? _rtGiFilterScratch;
    private RenderGraphResource? _gameRtGiFiltered;
    private RenderGraphResource? _gameRtGiFilterScratch;
    private RenderGraphResource? _compositeTarget;
    private RenderGraphResource? _sceneGiHistoryRead;
    private RenderGraphResource? _sceneGiHistoryWrite;
    private RenderGraphResource? _bloomTarget;
    private RenderGraphResource? _bloomFallback;
    private RenderGraphResource? _gameDepth;
    private RenderGraphResource? _gameHdrTarget;
    private RenderGraphResource? _gameMotionTarget;
    private RenderGraphResource? _gameHistoryRead;
    private RenderGraphResource? _gameHistoryWrite;
    private RenderGraphResource? _gameGiTarget;
    private RenderGraphResource? _gameCompositeTarget;
    private RenderGraphResource? _gameGiHistoryRead;
    private RenderGraphResource? _gameGiHistoryWrite;
    private RenderGraphResource? _gameBloomTarget;
    private RenderGraphResource? _gameTarget;
    private RenderGraphResource? _swapchainTarget;
    private RenderGraphResource? _tonemapTarget;
    private RenderGraphResource? _viewTarget;
    private RenderGraphResource? _uiColorTarget;
    private IGameUiLayer? _gameUi;
    private IGraphicsPipeline? _uiCompositePipeline;
    private IShaderProgram? _uiCompositeProgram;
    private RenderGraphPass? _forwardPass;
    private RenderGraphPass? _tonemapPass;
    private RenderGraphPass? _gameForwardPass;
    private RenderGraphPass? _gameTonemapPass;
    private RenderGraphPass? _ssgiPass;
    private RenderGraphPass? _giTemporalPass;
    private RenderGraphPass? _giCompositePass;
    private RenderGraphPass? _gameSsgiPass;
    private RenderGraphPass? _gameGiTemporalPass;
    private RenderGraphPass? _gameGiCompositePass;
    private Vector4 _skyColor = new(0.35f, 0.55f, 0.85f, 1f);
    private ISampler? _linearSampler;
    private ISampler? _shadowCompareSampler;
    private MaterialDefaultTextures? _defaultMaterialTextures;
    private ShaderStages _pbrPushStages = ShaderStages.Vertex;
    private ShaderStages _shadowPushStages = ShaderStages.Vertex;
    private ShaderStages _tonemapPushStages = ShaderStages.Fragment;
    private bool _tonemapProgramHasPush;
    private FrameAllocation _cameraAllocation;
    private FrameAllocation _shadowAllocation;
    private FrameAllocation _gameShadowAllocation;
    private FrameAllocation _gameCameraAllocation;
    private FrameAllocation _ssgiSceneAllocation;
    private FrameAllocation _ssgiGameAllocation;
    private FrameAllocation _ssrSceneAllocation;
    private FrameAllocation _ssrGameAllocation;
    private FrameAllocation _ssaoSceneAllocation;
    private FrameAllocation _ssaoGameAllocation;
    private FrameAllocation _rtaoSceneAllocation;
    private FrameAllocation _rtaoGameAllocation;
    private RayTracingScene? _sceneRayTracingScene;
    private RayTracingScene? _gameRayTracingScene;
    private PersistentGpuScene? _persistentGpuScene;
    private RayTracingFrameSlotReadiness? _sceneRtReadiness;
    private RayTracingFrameSlotReadiness? _gameRtReadiness;
    private readonly List<RayTracingBuildGraphSlot> _rtBuildGraphSlots = [];
    private RenderGraphPass? _skinningPass;
    private bool _sceneRtCanTraceThisFrame;
    private bool _gameRtCanTraceThisFrame;
    private RenderGraphResource? _rtNormalRoughness;
    private RenderGraphResource? _rtDepth;
    private RenderGraphResource? _rtMotion;
    private RenderGraphResource? _rtVisibility;
    private RenderGraphResource? _rtVisibilityValidity;
    private RenderGraphResource? _rtResolvedVisibility;
    private RenderGraphResource? _rtReflectionValidity;
    private RenderGraphResource? _rtGiValidity;
    private RenderGraphResource? _gameRtNormalRoughness;
    private RenderGraphResource? _gameRtDepth;
    private RenderGraphResource? _gameRtMotion;
    private RenderGraphResource? _gameRtVisibility;
    private RenderGraphResource? _gameRtVisibilityValidity;
    private RenderGraphResource? _gameRtResolvedVisibility;
    private RenderGraphResource? _gameRtReflectionValidity;
    private RenderGraphResource? _gameRtGiValidity;
    private RenderGraphBufferResource? _rtSbt;
    private RenderGraphPass? _rtScenePrepassPass;
    private RenderGraphPass? _rtSceneTracePass;
    private RenderGraphPass? _rtGamePrepassPass;
    private RenderGraphPass? _rtGameTracePass;
    private FrameAllocation _rtSceneViewAllocation;
    private FrameAllocation _rtGameViewAllocation;
    private FrameAllocation _rtSceneControlAllocation;
    private FrameAllocation _rtGameControlAllocation;
    private IShaderProgram? _rtPrepassProgram;
    private IShaderProgram? _rtGiPrepassProgram;
    private IShaderProgram? _rtShadowProgram;
    private IShaderProgram? _pbrRtProgram;
    private IGraphicsPipeline? _rtPrepassPipeline;
    private IGraphicsPipeline? _rtGiPrepassPipeline;
    private RenderGraphResource? _rtGiSurface;
    private RenderGraphResource? _gameRtGiSurface;
    private IGraphicsPipeline? _pbrRtPipeline;
    private IGraphicsPipeline? _pbrRtTransparentPipeline;
    private IRayTracingPipeline? _rtShadowPipeline;
    private ShaderBindingTable? _rtShadowSbt;
    private ShaderStages _rtPrepassPushStages = ShaderStages.Vertex;
    private IShaderProgram? _rtReflectionProgram;
    private IShaderProgram? _rtFilterProgram;
    private IShaderProgram? _rtCompositeProgram;
    private IShaderProgram? _rtGiProgram;
    private IRayTracingPipeline? _rtReflectionPipeline;
    private ShaderBindingTable? _rtReflectionSbt;
    private IRayTracingPipeline? _rtGiPipeline;
    private ShaderBindingTable? _rtGiSbt;
    private IComputePipeline? _rtFilterPipeline;
    private IComputePipeline? _rtCompositePipeline;
    private RenderGraphResource? _rtRawReflection;
    private RenderGraphResource? _rtFilteredReflection;
    private RenderGraphResource? _rtSpecular;
    private RenderGraphResource? _rtSpecularResponse;
    private RenderGraphResource? _rtDiffuseResponse;
    private RenderGraphResource? _rtCompositeTarget;
    private RenderGraphResource? _gameRtRawReflection;
    private RenderGraphResource? _gameRtFilteredReflection;
    private RenderGraphResource? _gameRtSpecular;
    private RenderGraphResource? _gameRtSpecularResponse;
    private RenderGraphResource? _gameRtDiffuseResponse;
    private RenderGraphResource? _gameRtCompositeTarget;
    private RenderGraphResource? _ssrNormalRoughness;
    private RenderGraphResource? _gameSsrNormalRoughness;
    private RenderGraphResource? _ssrCompositeTarget;
    private RenderGraphResource? _gameSsrCompositeTarget;
    private RenderGraphResource? _sceneAoTarget;
    private RenderGraphResource? _gameAoTarget;
    private RenderGraphResource? _sceneAoCompositeTarget;
    private RenderGraphResource? _gameAoCompositeTarget;
    private RenderGraphResource? _sceneAoHistoryRead;
    private RenderGraphResource? _sceneAoHistoryWrite;
    private RenderGraphResource? _gameAoHistoryRead;
    private RenderGraphResource? _gameAoHistoryWrite;
    private RenderGraphResource? _sceneAoGeometryRead;
    private RenderGraphResource? _sceneAoGeometryWrite;
    private RenderGraphResource? _gameAoGeometryRead;
    private RenderGraphResource? _gameAoGeometryWrite;
    private RenderGraphBufferResource? _rtAoSbtResource;
    private RenderGraphPass? _rtSceneAoPass;
    private RenderGraphPass? _rtGameAoPass;
    private RenderGraphResource? _ssgiDiffuse;
    private RenderGraphResource? _gameSsgiDiffuse;
    private RenderGraphResource? _ssgiBounce;
    private RenderGraphResource? _gameSsgiBounce;
    private RenderGraphResource? _ssgiNormal;
    private RenderGraphResource? _gameSsgiNormal;
    private RenderGraphBufferResource? _rtReflectionSbtResource;
    private RenderGraphBufferResource? _rtGiSbtResource;
    private RenderGraphPass? _rtSceneReflectionTracePass;
    private RenderGraphPass? _rtSceneCompositePass;
    private RenderGraphPass? _rtGameReflectionTracePass;
    private RenderGraphPass? _rtGameCompositePass;
    private RenderGraphPass? _rtSceneGiPass;
    private RenderGraphPass? _rtGameGiPass;
    private ShaderStages _rtFilterPushStages = ShaderStages.Compute;
    private ShaderStages _rtCompositePushStages = ShaderStages.Compute;
    private int _rtPointLightIndex = -1;
    private bool _rtMasterEnabled = true;
    private ReflectionMode _reflectionMode = ReflectionMode.ScreenSpace;
    private AmbientOcclusionMode _ambientOcclusionMode = AmbientOcclusionMode.ScreenSpace;
    private GlobalIlluminationMode _giMode = GlobalIlluminationMode.ScreenSpace;
    private ShadowMode _shadowMode = ShadowMode.Cascaded;
    private int _rtSamples = 2;
    private float _rtResolutionScale = 1f;
    private bool _rtAdaptiveQualityEnabled = true;
    private RayTracingQualityPreset _rtShadowPreset = RayTracingQualityPreset.High;
    private RayTracingQualityPreset _rtReflectionPreset = RayTracingQualityPreset.High;
    private RayTracingQualityPreset _rtGiPreset = RayTracingQualityPreset.High;
    private readonly RayTracingQualityController _rtQualityController = new();

    private readonly float[] _rtTimingMilliseconds = new float[6];
    private float _rtRayBias = 0.002f;
    private float _rtMaxDistance = 200f;
    private float _rtRoughnessLimit = 0.3f;
    private float _rtReflectionStrength = 0.6f;
    private float _screenSpaceReflectionIntensity = 0.5f;
    private float _screenSpaceReflectionMaxDistance = 100f;
    private float _screenSpaceReflectionThickness = 0.2f;
    private int _screenSpaceReflectionSteps = 64;
    private float _screenSpaceReflectionRoughnessLimit = 0.8f;
    private float _screenSpaceAoIntensity = 1f;
    private float _screenSpaceAoRadius = 1.25f;
    private int _screenSpaceAoSamples = 16;
    private float _rayTracedAoIntensity = 1f;
    private float _rayTracedAoRadius = 1.5f;
    private int _rayTracedAoSamples = 2;
    private int _rtReflectionTextureArraySize;
    private readonly TemporalHistory _sceneHistory = new();
    private readonly TemporalHistory _gameHistory = new();
    private readonly TemporalHistory _sceneGiHistory = new();
    private readonly TemporalHistory _gameGiHistory = new();
    private readonly TemporalHistory _sceneReflectionHistory = new();
    private readonly TemporalHistory _gameReflectionHistory = new();
    private readonly TemporalHistory _sceneAoHistory = new();
    private readonly TemporalHistory _gameAoHistory = new();
    private readonly TemporalHistory _sceneAoGeometryHistory = new();
    private readonly TemporalHistory _gameAoGeometryHistory = new();
    private readonly Dictionary<RenderItem, Matrix4x4> _scenePreviousModels = [];
    private readonly Dictionary<RenderItem, Matrix4x4> _gamePreviousModels = [];
    private readonly List<RayTracingDrawItem> _scenePreparedDrawItems = [];
    private readonly List<RayTracingDrawItem> _gamePreparedDrawItems = [];
    private readonly List<RayTracingDrawItem> _sceneRtDrawItems = [];
    private readonly List<RayTracingDrawItem> _gameRtDrawItems = [];
    private readonly HashSet<RenderItem> _sceneDrawnItems = [];
    private readonly HashSet<RenderItem> _gameDrawnItems = [];
    private Matrix4x4 _sceneCurrentViewProjection;
    private Matrix4x4 _gameCurrentViewProjection;
    private Matrix4x4 _scenePreviousViewProjection;
    private Matrix4x4 _gamePreviousViewProjection;
    private Vector2 _sceneJitter;
    private Vector2 _gameJitter;
    private Vector2 _scenePreviousJitter;
    private Vector2 _gamePreviousJitter;
    private uint _sceneJitterIndex;
    private uint _gameJitterIndex;
    private bool _sceneViewRendered;
    private bool _gameViewRendered;
    private const float SkyDepthThreshold = 0.9999f;
    private ShadowData _currentShadowData;
    private ShadowData _currentGameShadowData;
    private CascadedShadowSettings _shadowSettings = new();
    private int _lastShadowResolution;
    private float _shadowConstantBias = 1.25f;
    private float _shadowSlopeBias = 1.75f;
    private int _activeFrameSlot;
    private Size2D _lastTargetExtent;
    private Size2D _viewExtent;
    private Size2D _gameViewExtent;
    private Size2D _gameRenderExtent;
    private Size2D _lastGameExtent;
    private Size2D _presentExtent;
    private bool _editorMode;
    private bool _lastEditorMode;
    private bool _gameCameraPresent;
    private Engine.Scene.Camera? _activeSceneCamera;
    private bool _skipOverlayThisFrame;
    private bool _temporalEnabled;
    private bool _rayTracingEnabled;
    private bool _rtDynamicGeometry = true;
    private bool _lastGiEnabled;
    private bool _lastSsrEnabled;
    private AmbientOcclusionMode _lastAmbientOcclusionMode = (AmbientOcclusionMode)(-1);
    private bool _ambientOcclusionActive;
    private bool _lastGiViaRt;
    private bool _ssgiActive;
    private bool _lastRtMasterEnabled;
    private bool _lastRtGiActive;
    private float _lastRtResolutionScale;
    private bool _initialized;
    private long _sceneSyncVersion = -1;
    private long _externalResourceRevision;
    private long _lastExternalResourceRevision = -1;
    private long _lastMaterialRevision = -1;
    private long _lastReportedTimingFrame = -1;
    private Scene.Scene? _attachedScene;

    public float RenderInterpolationAlpha { get; set; } = 1f;

    public long ExternalResourceRevision
    {
        get => _externalResourceRevision;
        set => _externalResourceRevision = value;
    }

    public string? ShaderCacheDirectory { get; set; }

    public string Name => "Renderer";

    public Camera Camera { get; } = new();

    public Vector4 SkyColor
    {
        get => _skyColor;
        set
        {
            if (_skyColor == value)
                return;
            _skyColor = value;
            if (_graph is null)
                return;
            if (_sceneMsaaClear is { } sceneClear)
                _graph.SetColorClear(sceneClear.Pass, sceneClear.Color, _skyColor);
            else if (_forwardPass is not null)
                _graph.SetColorClear(_forwardPass, _hdrTarget!, _skyColor);
            if (_tonemapPass is not null)
                _graph.SetColorClear(_tonemapPass, _sceneToneOutput!, _skyColor);
            if (_gameMsaaClear is { } gameClear)
                _graph.SetColorClear(gameClear.Pass, gameClear.Color, _skyColor);
            else if (_gameForwardPass is not null)
                _graph.SetColorClear(_gameForwardPass, _gameHdrTarget!, _skyColor);
        }
    }

    public Vector4 EditorBackground { get; set; } = new(0.06f, 0.06f, 0.08f, 1f);

    public float Exposure { get; set; } = 1f;

    public VirtualizedGeometrySettings VirtualizedGeometry { get; set; } = VirtualizedGeometrySettings.Default;

    public float ShadowStrength
    {
        get => _shadowSettings.Strength;
        set => ShadowSettings = _shadowSettings with { Strength = value };
    }

    public float ShadowIntensity { get; set; } = 1f;

    public int ShadowMapSize
    {
        get => _shadowSettings.Resolution;
        set => ShadowSettings = _shadowSettings with { Resolution = value };
    }

    public CascadedShadowSettings ShadowSettings
    {
        get => _shadowSettings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            if (_shadowSettings == value)
                return;
            _shadowSettings = value;
            _sceneHistory.Invalidate();
            _gameHistory.Invalidate();
        }
    }

    public float ShadowConstantBias
    {
        get => _shadowConstantBias;
        set => SetShadowRasterBias(value, _shadowSlopeBias);
    }

    public float ShadowSlopeBias
    {
        get => _shadowSlopeBias;
        set => SetShadowRasterBias(_shadowConstantBias, value);
    }

    private void SetShadowRasterBias(float constant, float slope)
    {
        if (!float.IsFinite(constant) || constant < 0f || constant > 16f || !float.IsFinite(slope) || slope < 0f || slope > 16f)
            throw new ArgumentOutOfRangeException(nameof(constant));
        if (_shadowConstantBias == constant && _shadowSlopeBias == slope)
            return;
        _shadowConstantBias = constant;
        _shadowSlopeBias = slope;
        if (_initialized)
        {
            _rhi!.WaitIdle();
            _shadowPipeline?.Dispose();
            CreateShadowPipeline();
        }
        _sceneHistory.Invalidate();
        _gameHistory.Invalidate();
    }

    public AmbientOcclusionMode AmbientOcclusionMode
    {
        get => _ambientOcclusionMode;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_ambientOcclusionMode == value)
                return;
            _ambientOcclusionMode = value;
            _sceneAoHistory.Invalidate();
            _gameAoHistory.Invalidate();
            _sceneAoGeometryHistory.Invalidate();
            _gameAoGeometryHistory.Invalidate();
            _postProcessSignatureDirty = true;
        }
    }

    public float ScreenSpaceAoIntensity
    {
        get => _screenSpaceAoIntensity;
        set => _screenSpaceAoIntensity = ValidateRange(value, 0f, 2f, nameof(value));
    }

    public float ScreenSpaceAoRadius
    {
        get => _screenSpaceAoRadius;
        set => _screenSpaceAoRadius = ValidateRange(value, 0.05f, 5f, nameof(value));
    }

    public int ScreenSpaceAoSamples
    {
        get => _screenSpaceAoSamples;
        set => _screenSpaceAoSamples = value is >= 4 and <= 64 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float RayTracedAoIntensity
    {
        get => _rayTracedAoIntensity;
        set => _rayTracedAoIntensity = ValidateRange(value, 0f, 2f, nameof(value));
    }

    public float RayTracedAoRadius
    {
        get => _rayTracedAoRadius;
        set => _rayTracedAoRadius = ValidateRange(value, 0.05f, 10f, nameof(value));
    }

    public int RayTracedAoSamples
    {
        get => _rayTracedAoSamples;
        set => _rayTracedAoSamples = value is >= 1 and <= 8 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public GlobalIlluminationMode GiMode
    {
        get => _giMode;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_giMode == value)
                return;
            _giMode = value;
            _sceneGiHistory.Invalidate();
            _gameGiHistory.Invalidate();
        }
    }

    public ShadowMode ShadowMode
    {
        get => _shadowMode;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_shadowMode == value)
                return;
            _shadowMode = value;
            ResetTemporalHistory();
        }
    }

    public float ScreenSpaceGIIntensity { get; set; } = 0.5f;

    public bool RayTracingAvailable => _initialized && _rayTracingEnabled;
    public bool ScreenSpaceReflectionsAvailable => _initialized && _temporalEnabled;
    public bool AmbientOcclusionAvailable => _initialized && _temporalEnabled;
    public bool RayTracedAmbientOcclusionAvailable => _initialized && _rayTracingEnabled && _rtMasterEnabled;

    public bool RayTracingEnabled
    {
        get => _rtMasterEnabled;
        set
        {
            if (_rtMasterEnabled == value) return;
            _rtMasterEnabled = value;
            ResetTemporalHistory();
        }
    }

    public ReflectionMode ReflectionMode
    {
        get => _reflectionMode;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_reflectionMode == value)
                return;
            _reflectionMode = value;
            _sceneReflectionHistory.Invalidate();
            _gameReflectionHistory.Invalidate();
            _postProcessSignatureDirty = true;
        }
    }

    public bool RayTracingReflectionsEnabled
    {
        get => ReflectionMode == ReflectionMode.RayTraced;
        set
        {
            if (value)
                ReflectionMode = ReflectionMode.RayTraced;
            else if (ReflectionMode == ReflectionMode.RayTraced)
                ReflectionMode = ReflectionMode.Off;
        }
    }

    public bool ScreenSpaceReflectionsEnabled
    {
        get => ReflectionMode == ReflectionMode.ScreenSpace;
        set
        {
            if (value)
                ReflectionMode = ReflectionMode.ScreenSpace;
            else if (ReflectionMode == ReflectionMode.ScreenSpace)
                ReflectionMode = ReflectionMode.Off;
        }
    }

    public float ScreenSpaceReflectionIntensity
    {
        get => _screenSpaceReflectionIntensity;
        set => _screenSpaceReflectionIntensity = ValidateRange(value, 0f, 2f, nameof(value));
    }

    public float ScreenSpaceReflectionMaxDistance
    {
        get => _screenSpaceReflectionMaxDistance;
        set => _screenSpaceReflectionMaxDistance = ValidateRange(value, 1f, 1000f, nameof(value));
    }

    public float ScreenSpaceReflectionThickness
    {
        get => _screenSpaceReflectionThickness;
        set => _screenSpaceReflectionThickness = ValidateRange(value, 0.01f, 2f, nameof(value));
    }

    public int ScreenSpaceReflectionSteps
    {
        get => _screenSpaceReflectionSteps;
        set => _screenSpaceReflectionSteps = value is >= 8 and <= 128 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float ScreenSpaceReflectionRoughnessLimit
    {
        get => _screenSpaceReflectionRoughnessLimit;
        set => _screenSpaceReflectionRoughnessLimit = ValidateRange(value, 0.045f, 1f, nameof(value));
    }

    private static float ValidateRange(float value, float minimum, float maximum, string parameterName) =>
        float.IsFinite(value) && value >= minimum && value <= maximum
            ? value
            : throw new ArgumentOutOfRangeException(parameterName);

    public float RayTracingResolutionScale
    {
        get => _rtResolutionScale;
        set
        {
            if (!float.IsFinite(value) || value < 0.25f || value > 1f)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_rtResolutionScale == value)
                return;
            _rtResolutionScale = value;
            _sceneHistory.Invalidate();
            _gameHistory.Invalidate();
            _sceneGiHistory.Invalidate();
            _gameGiHistory.Invalidate();
        }
    }

    public float RayTracingRayBias
    {
        get => _rtRayBias;
        set
        {
            if (!float.IsFinite(value) || value < 0.0001f || value > 0.1f)
                throw new ArgumentOutOfRangeException(nameof(value));
            _rtRayBias = value;
        }
    }

    public float RayTracingMaxDistance
    {
        get => _rtMaxDistance;
        set
        {
            if (!float.IsFinite(value) || value < 1f || value > 10000f)
                throw new ArgumentOutOfRangeException(nameof(value));
            _rtMaxDistance = value;
        }
    }

    public float RayTracingReflectionRoughnessLimit
    {
        get => _rtRoughnessLimit;
        set
        {
            if (!float.IsFinite(value) || value < 0.045f || value > 1f)
                throw new ArgumentOutOfRangeException(nameof(value));
            _rtRoughnessLimit = value;
        }
    }

    public int RayTracingSamples
    {
        get => _rtSamples;
        set
        {
            if (value is < 1 or > 8)
                throw new ArgumentOutOfRangeException(nameof(value));
            _rtSamples = value;
        }
    }

    public bool RayTracingAdaptiveQualityEnabled
    {
        get => _rtAdaptiveQualityEnabled;
        set => _rtAdaptiveQualityEnabled = value;
    }

    public RayTracingQualityPreset RayTracingShadowQuality
    {
        get => _rtShadowPreset;
        set => _rtShadowPreset = ValidateRayTracingPreset(value);
    }

    public RayTracingQualityPreset RayTracingReflectionQuality
    {
        get => _rtReflectionPreset;
        set => _rtReflectionPreset = ValidateRayTracingPreset(value);
    }

    public RayTracingQualityPreset RayTracingGiQuality
    {
        get => _rtGiPreset;
        set => _rtGiPreset = ValidateRayTracingPreset(value);
    }

    public (int Stage, RayTracingQualityProfile Profile, double GpuMilliseconds) GetRayTracingQuality(RayTracingQualityCamera camera, RayTracingQualityEffect effect)
    {
        if (!_editorMode)
            camera = RayTracingQualityCamera.Game;
        RayTracingQualityPreset preset = effect switch
        {
            RayTracingQualityEffect.Shadows => _rtShadowPreset,
            RayTracingQualityEffect.Reflections => _rtReflectionPreset,
            _ => _rtGiPreset,
        };
        bool sceneActive = !_editorMode || SceneViewVisible;
        bool gameActive = _editorMode && GameViewVisible && _gameCameraPresent;
        int stage = _rtQualityController.GetStage(camera, effect, preset, _rtAdaptiveQualityEnabled, sceneActive, gameActive);
        RayTracingQualityProfile profile = RayTracingQualityProfile.FromStage(stage);
        if (effect == RayTracingQualityEffect.Shadows)
            profile = profile with { ResolutionScale = 1f };
        return (stage, profile, _rtQualityController.GetLastMilliseconds(camera, effect));
    }

    private static RayTracingQualityPreset ValidateRayTracingPreset(RayTracingQualityPreset value) =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));

    public float RayTracingReflectionStrength
    {
        get => _rtReflectionStrength;
        set
        {
            if (!float.IsFinite(value) || value < 0f || value > 1f)
                throw new ArgumentOutOfRangeException(nameof(value));
            _rtReflectionStrength = value;
        }
    }

    public bool ScreenSpaceGIInterleaved { get; set; }

    public float ScreenSpaceGIRadius
    {
        get;
        set
        {
            value = float.IsFinite(value) ? Math.Max(value, 0.05f) : 1.5f;
            if (field == value)
                return;
            field = value;
            if (_ssgiActive)
            {
                _sceneGiHistory.Invalidate();
                _gameGiHistory.Invalidate();
                foreach (var state in _ssgiGeometry)
                    state.History.Invalidate();
            }
        }
    } = 1.5f;

    public float ScreenSpaceGIHistoryWeight
    {
        get;
        set => field = float.IsFinite(value) ? Math.Clamp(value, 0f, 0.99f) : 0.95f;
    } = 0.95f;

    public IReadOnlyList<RenderItem> Items => _items;

    public Camera EditorCamera { get; } = new();

    public PickingHit? PickEditorView(Vector2 normalizedViewport) => ScenePicking.Pick(ScenePicking.CreateRay(EditorCamera, normalizedViewport), _items);

    public IReadOnlyList<Light> Lights => _lights;

    public bool PrefabPreviewLightingEnabled { get; set; }

    public IReadOnlyList<Light> ActiveLights => _activeLights;

    public TextureFormat OverlayFormat => TextureFormat.B8G8R8A8Srgb;

    public ITexture? ViewTexture => _viewTarget is null ? null : TryGetGraphTexture(_viewTarget);

    public TextureFormat ViewFormat => _viewTarget?.Description.Format ?? TextureFormat.B8G8R8A8Srgb;

    public ITexture? GameTexture => _gameTarget is null ? ViewTexture : TryGetGraphTexture(_gameTarget);

    public TextureFormat GameFormat => _gameTarget?.Description.Format ?? ViewFormat;

    public IGameUiLayer? GameUi
    {
        get => _gameUi;
        set
        {
            if (ReferenceEquals(_gameUi, value))
                return;
            _gameUi = value;
            _uiColorTarget = null;
            if (_initialized)
            {
                _lastGameExtent = new Size2D(-1, -1);
                RebuildTargets();
            }
        }
    }

    public Action<ICommandBuffer>? OverlayRender { get; set; }

    public Action<int>? PrepareEditorResources { get; set; }

    public Action<ICommandBuffer, int>? RenderEditorResources { get; set; }

    public ImageBasedLightingResources? ImageBasedLighting => _iblResources;

    public ITexture? DebugHdrTexture => _hdrTarget is null ? null : TryGetGraphTexture(_hdrTarget);

    public ImageLayout DebugHdrLayout => _hdrTarget?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugPresentTexture => _tonemapTarget is null ? null : TryGetGraphTexture(_tonemapTarget);

    public ImageLayout DebugPresentLayout => _tonemapTarget?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugShadowTexture => _shadowDepth is null ? null : TryGetGraphTexture(_shadowDepth);

    public ImageLayout DebugShadowLayout => _shadowDepth?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugRtVisibilityTexture => _rtVisibility is null ? null : TryGetGraphTexture(_rtVisibility);

    public ImageLayout DebugRtVisibilityLayout => _rtVisibility?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugRtRawReflectionTexture => _rtRawReflection is null ? null : TryGetGraphTexture(_rtRawReflection);

    public ImageLayout DebugRtRawReflectionLayout => _rtRawReflection?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugRtDepthTexture => _rtDepth is null ? null : TryGetGraphTexture(_rtDepth);

    public ImageLayout DebugRtDepthLayout => _rtDepth?.CurrentLayout ?? ImageLayout.Undefined;

    public ITexture? DebugRtNormalRoughnessTexture => _rtNormalRoughness is null ? null : TryGetGraphTexture(_rtNormalRoughness);

    public ImageLayout DebugRtNormalRoughnessLayout => _rtNormalRoughness?.CurrentLayout ?? ImageLayout.Undefined;

    public int DebugRenderItemCount => AllSceneItems().Count();

    public ITexture? SwapchainTargetTexture => _swapchainTarget?.Texture;

    public Func<string, Mesh>? MeshResolver { get; set; }

    public Func<string, Mesh?>? MeshRequestResolver { get; set; }

    public Func<string, string, Mesh?>? ModelPartRequestResolver { get; set; }

    public int LoadingMeshCount { get; private set; }

    public int FailedMeshCount { get; private set; }

    public Func<string, bool>? MeshImportFailedResolver { get; set; }

    public long SceneSourceTriangleCount => AllSceneItems().Sum(item => (long)item.Mesh.IndexCount / 3);

    public long SceneSourceVertexCount => AllSceneItems().Sum(item => (long)item.Mesh.VertexCount);

    public long SceneDrawnTriangleCount { get; private set; }

    public long GameDrawnTriangleCount { get; private set; }

    public long ShadowDrawnTriangleCount { get; private set; }

    public int SceneDrawnObjects { get; private set; }

    internal bool WasDrawnInGame(GameObject root)
    {
        foreach (RenderItem item in _editorMode ? _gameDrawnItems : _sceneDrawnItems)
        {
            for (Transform? transform = item.BoundTransform; transform is not null; transform = transform.Parent)
            {
                if (transform == root.Transform)
                    return true;
            }
        }
        return false;
    }

    public int GameDrawnObjects { get; private set; }

    public int ShadowDrawnObjects { get; private set; }

    public Func<Mesh, Mesh?>? ClusterProxyResolver { get; set; }

    public Func<Mesh, bool>? ClusterResidencyResolver { get; set; }

    public Action<ITexture, float>? TextureResidencyRequested { get; set; }

    public Func<AssetReference, MaterialTextureSlot, ITexture?>? TextureResolver { get; set; }

    public Func<AssetReference, ResolvedMaterial?>? MaterialResolver { get; set; }

    public Func<long>? MaterialRevisionResolver { get; set; }

    public Func<AssetReference, MaterialTextureSlot, long>? TextureRevisionResolver { get; set; }

    public RendererModule(RhiModule rhiModule, string shaderDirectory)
    {
        _rhiModule = rhiModule;
        _shaderDirectory = ResolveShaderDirectory(shaderDirectory);
    }

    public void EnableEditorMode(Size2D initialViewExtent)
    {
        _editorMode = true;
        _viewExtent = initialViewExtent;
        if (_initialized)
            RebuildTargets();
    }

    public void RefreshTargets()
    {
        if (_initialized)
            RebuildTargets();
    }

    public void SetViewExtent(Size2D extent)
    {
        if (extent.Width < 8 || extent.Height < 8 || extent == _viewExtent)
            return;
        _viewExtent = extent;
        if (_initialized)
            RebuildTargets();
    }

    public void SetGameViewExtent(Size2D extent)
    {
        if (extent.Width < 8 || extent.Height < 8 || extent == _gameViewExtent)
            return;
        _gameViewExtent = extent;
        if (_initialized && _editorMode)
            RebuildTargets();
    }

    public void SetViewExtents(Size2D viewExtent, Size2D gameViewExtent)
    {
        bool viewChanged = viewExtent.Width >= 8 && viewExtent.Height >= 8 && viewExtent != _viewExtent;
        bool gameChanged = gameViewExtent.Width >= 8 && gameViewExtent.Height >= 8 && gameViewExtent != _gameViewExtent;
        if (!viewChanged && !gameChanged)
            return;
        if (viewChanged)
            _viewExtent = viewExtent;
        if (gameChanged)
            _gameViewExtent = gameViewExtent;
        if (_initialized)
            RebuildTargets();
        NotifyCameraCut();
    }

    public void AttachScene(Scene.Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ClearScene();
        _attachedScene = scene;
        AttachPreparedTerrains(scene);
        SkyColor = scene.SkyColor;
        _skyboxMode = scene.SkyboxMode;
    }

    public void DetachScene(Scene.Scene scene)
    {
        if (ReferenceEquals(_attachedScene, scene))
            ClearScene();
    }

    private void ClearScene()
    {
        if (_attachedScene is not null)
        {
            _rhi?.WaitIdle();
            _sceneRayTracingScene?.ResetSceneResources();
            _gameRayTracingScene?.ResetSceneResources();
            _sceneRtReadiness?.InvalidateAll();
            _gameRtReadiness?.InvalidateAll();
            _sceneRtCanTraceThisFrame = false;
            _gameRtCanTraceThisFrame = false;
            ReleaseSkinPalettes(_attachedScene);
        }
        _attachedScene = null;
        ClearSprites();
        ClearTerrainMeshes();
        foreach (RenderItem item in AllSceneItems())
            _items.Remove(item);
        _sceneItems.Clear();
        if (_sceneMaterials.Count > 0)
            _rhi?.WaitIdle();
        foreach (Material material in AllSceneMaterials())
        {
            _materials.Remove(material);
            material.Dispose();
        }
        _sceneMaterials.Clear();
        _sceneMaterialStates.Clear();
        _warmedTrailMaterials.Clear();
        _lights.Clear();
        _activeLights = [];
        _cloudWindPhase = 0f;
        ResetTemporalHistory();
        _scenePreviousModels.Clear();
        _gamePreviousModels.Clear();
        _sceneSyncVersion = -1;
        _spatialSceneVersion = -1;
        _spatialTerrainRevision = -1;
        _spatialItems.Clear();
        _spatialNodes.Clear();
        _spatialVisible.Clear();
        _spatialRtItems.Clear();
        _persistentGpuScene?.Clear();
    }

    public void NotifyCameraCut() => ResetTemporalHistory();

    public RenderItem AddMesh(Mesh mesh, Material material, Vector3 position, Quaternion? rotation = null, Vector3? scale = null)
    {
        RenderItem item = new()
        {
            Mesh = mesh,
            Material = material,
            Position = position,
            Rotation = rotation ?? Quaternion.Identity,
            Scale = scale ?? Vector3.One,
        };
        _items.Add(item);
        return item;
    }

    public void AddLight(Light light) => _lights.Add(light);

    public Material CreateMaterial(Vector3? albedo = null, float metallic = 0f, float roughness = 0.5f, Vector2? uvScale = null)
    {
        Material material = new()
        {
            AlbedoColor = albedo ?? new Vector3(0.8f, 0.8f, 0.8f),
            Metallic = metallic,
            Roughness = roughness,
            UvScale = uvScale ?? new Vector2(1f, 1f),
            ParamsBuffer = _device!.CreateBuffer(new BufferDescription
            {
                Size = (ulong)Marshal.SizeOf<MaterialData>(),
                Usage = BufferUsage.Uniform | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            }),
        };
        MaterialTextureSet textures = material.ResolveTextures(_defaultMaterialTextures!);
        material.Set = _pbrProgram!.CreateDescriptorSet(1);
        material.Set.WriteUniformBuffer(0, material.ParamsBuffer);
        material.Set.WriteTexture(1, textures.Albedo);
        material.Set.WriteTexture(2, textures.Metallic);
        material.Set.WriteTexture(3, textures.Roughness);
        material.Set.WriteTexture(4, textures.Normal);
        material.Set.WriteTexture(5, textures.AmbientOcclusion);
        material.Set.WriteSampler(6, _linearSampler!);
        material.Set.WriteTexture(7, textures[MaterialTextureSlot.Emission]);
        if (_rtPrepassProgram is not null)
            material.RtPrepassSet = CreateRtPrepassSet(_rtPrepassProgram, material, textures);
        if (_rtGiPrepassProgram is not null)
            material.RtGiPrepassSet = CreateRtPrepassSet(_rtGiPrepassProgram, material, textures);
        if (_pbrRtProgram is not null)
        {
            material.RtSet = _pbrRtProgram.CreateDescriptorSet(1);
            material.RtSet.WriteUniformBuffer(0, material.ParamsBuffer);
            material.RtSet.WriteTexture(1, textures.Albedo);
            material.RtSet.WriteTexture(2, textures.Metallic);
            material.RtSet.WriteTexture(3, textures.Roughness);
            material.RtSet.WriteTexture(4, textures.Normal);
            material.RtSet.WriteTexture(5, textures.AmbientOcclusion);
            material.RtSet.WriteSampler(6, _linearSampler!);
            material.RtSet.WriteTexture(7, textures[MaterialTextureSlot.Emission]);
        }
        _materials.Add(material);
        return material;
    }

    public void Initialize(IEngineContext context)
    {
        _context = context;
        _log = context.Logging.CreateLogger(LogCategory);
        ComponentRegistry.RegisterGlobal(() => new MeshRenderer());
        ComponentRegistry.RegisterGlobal(() => new SpriteRenderer());
        ComponentRegistry.RegisterGlobal(() => new Terrain());
        ComponentRegistry.RegisterGlobal(() => new SkinnedMeshRenderer());
        ComponentRegistry.RegisterGlobal(() => new PostProcessStack());
        ComponentRegistry.RegisterGlobal(() => new ParticleSystem());
        ComponentRegistry.RegisterGlobal(() => new Decal());
        ComponentRegistry.RegisterGlobal(() => new DecalTrail());
        Engine.Scene.SceneSerializer.RegisterSupportedType(typeof(MeshPart));
        Engine.Scene.SceneSerializer.RegisterSupportedType(typeof(MaterialProperties));
        Engine.Scene.SceneSerializer.RegisterJsonTypeInfo(MeshPartJsonContext.Parts);
        _rhi = _rhiModule.Instance ?? throw new InvalidOperationException("RHI module must be initialized before Renderer.");
        _rhiModule.RenderFrames = false;
        _device = _rhi.Device;
        DetectMsaaSupport();
        _rayTracingEnabled = RayTracingPolicy.ShouldEnable(_rhiModule.RayTracingMode, _device.Features);
        if (_rhiModule.RayTracingMode != RayTracingMode.Off && !_rayTracingEnabled)
        {
            _log.Warning(
                $"Ray tracing is unavailable; retaining raster shadows. {_device.Features.RayTracingUnavailableReason ?? "The device lacks acceleration structures or ray-tracing pipelines."}");
        }
        _compiler = new SlangShaderCompiler(_log, cacheDirectory: ShaderCacheDirectory, target: _device.ShaderTarget);
        _graph = new RenderGraph(_device, _log);
        int framesInFlight = (int)_rhi.FramesInFlight;
        _persistentGpuScene = new PersistentGpuScene(_device, framesInFlight);
        _uniformRing = new FrameUniformRing(_device, framesInFlight, 256 * 1024);
        _frameSets = Enumerable.Range(0, framesInFlight).Select(_ => new List<IDescriptorSet>()).ToArray();
        _debugLinesBuffers = new (IBuffer?, ulong)[framesInFlight];
        if (_rayTracingEnabled)
        {
            _sceneRtReadiness = new RayTracingFrameSlotReadiness(framesInFlight);
            _gameRtReadiness = new RayTracingFrameSlotReadiness(framesInFlight);
        }
        _linearSampler = _device.CreateSampler(new SamplerDescription { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, MaxAnisotropy = 8 });
        _shadowCompareSampler = _device.CreateSampler(new SamplerDescription
        {
            MagFilter = FilterMode.Linear,
            MinFilter = FilterMode.Linear,
            AddressMode = AddressMode.Clamp,
            CompareEnabled = true,
            CompareOp = CompareOp.Less,
        });
        _defaultMaterialTextures = MaterialDefaultTextures.Create(_device);
        if (_rayTracingEnabled)
        {
            _rtReflectionTextureArraySize = RayTracingTextureCapacity.Calculate(_device.Features);
            _rtDynamicGeometry = Environment.GetEnvironmentVariable("ENGINE_NORTDYNAMIC") != "1";
            _sceneRayTracingScene = new RayTracingScene(_device, framesInFlight, _defaultMaterialTextures, _rtReflectionTextureArraySize, _rhi.Retire)
            {
                DynamicGeometryEnabled = _rtDynamicGeometry,
            };
            _gameRayTracingScene = new RayTracingScene(_device, framesInFlight, _defaultMaterialTextures, _rtReflectionTextureArraySize, _rhi.Retire)
            {
                DynamicGeometryEnabled = _rtDynamicGeometry,
            };
            _log.Information($"RT material texture array capacity: {_rtReflectionTextureArraySize / RayTracingTextureCapacity.TexturesPerMaterial} material sets ({_rtReflectionTextureArraySize} sampled images), dynamic geometry {_rtDynamicGeometry}");
        }
        _bloomFallbackTexture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(1, 1),
            Format = TextureFormat.R16G16B16A16Float,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        _device.UploadTextureData(_bloomFallbackTexture, BlackHalfPixel());
        _temporalEnabled = _device.Features.SupportsCompute;
        CompilePipelines();
        InitializeClusteredLighting();
        _iblResources = ImageBasedLightingResources.Create(
            _device,
            _compiler,
            Path.Combine(_shaderDirectory, "IBLBake.slang"));
        _initialized = true;
        RebuildTargets();

        _log.Information($"Renderer initialized ({_items.Count} render item(s), {_lights.Count} light(s))");
    }

    public double SceneSyncMilliseconds { get; private set; }
    public double FrameWaitMilliseconds { get; private set; }
    public double UniformUploadMilliseconds { get; private set; }
    public double LightUpdateMilliseconds { get; private set; }
    public double DrawPrepareMilliseconds { get; private set; }
    public double DescriptorMilliseconds { get; private set; }
    public double GraphExecuteMilliseconds { get; private set; }
    public int RtStageChangeCount => _rtQualityController.StageChangeCount;
    public int RtTraceSkipCount { get; private set; }

    public bool SceneWarmup { get; set; }

    public bool SceneRayTracingReady => !_lastRtMasterEnabled || _sceneRtDrawItems.Count == 0
        || (_sceneRayTracingScene is { PendingGeometryBuilds: 0 } && _sceneRtCanTraceThisFrame);
    public int RtPendingGeometryBuilds => Math.Max(_gameRayTracingScene?.PendingGeometryBuilds ?? 0, _sceneRayTracingScene?.PendingGeometryBuilds ?? 0);

    public double LastRtGeometryBuildMilliseconds => Math.Max(_gameRayTracingScene?.LastGeometryBuildMilliseconds ?? 0.0, _sceneRayTracingScene?.LastGeometryBuildMilliseconds ?? 0.0);

    public int RtTopLevelBuilds => (_gameRayTracingScene?.TopLevelBuildCount ?? 0) + (_sceneRayTracingScene?.TopLevelBuildCount ?? 0);
    public int RtTopLevelUpdates => (_gameRayTracingScene?.TopLevelUpdateCount ?? 0) + (_sceneRayTracingScene?.TopLevelUpdateCount ?? 0);
    public int RtBottomLevelRefits => (_gameRayTracingScene?.BottomLevelRefitCount ?? 0) + (_sceneRayTracingScene?.BottomLevelRefitCount ?? 0);
    public int BottomLevelBuilds => (_gameRayTracingScene?.BottomLevelBuildCount ?? 0) + (_sceneRayTracingScene?.BottomLevelBuildCount ?? 0);

    public bool RayTracingDynamicGeometry
    {
        get => _rtDynamicGeometry;
        set
        {
            _rtDynamicGeometry = value;
            if (_sceneRayTracingScene is not null)
                _sceneRayTracingScene.DynamicGeometryEnabled = value;
            if (_gameRayTracingScene is not null)
                _gameRayTracingScene.DynamicGeometryEnabled = value;
        }
    }
    public double GraphCommandMilliseconds => _graph?.LastCommandMilliseconds ?? 0;
    public IReadOnlyDictionary<string, double>? GraphPassMilliseconds => _graph?.LastPassMilliseconds;
    public double GraphOverheadMilliseconds => _graph?.LastOverheadMilliseconds ?? 0;
    public double FrameSubmitMilliseconds { get; private set; }
    public double RenderCpuMilliseconds { get; private set; }
    public Size2D RenderExtent => _lastTargetExtent;
    public Size2D GameRenderExtent => _gameRenderExtent;
    public int DrawnObjects { get; private set; }
    public int CulledObjects { get; private set; }

    public void Update(in FrameTime frameTime)
    {
        if (!_initialized)
            return;
        float interpolationAlpha = Math.Clamp(frameTime.FixedInterpolationAlpha, 0f, 1f);
        foreach (RenderItem item in AllSceneItems())
            item.RenderInterpolationAlpha = interpolationAlpha;
        RenderInterpolationAlpha = interpolationAlpha;
        _skipOverlayThisFrame = false;
        DrawnObjects = 0;
        InstancedDrawCalls = 0;
        CulledObjects = 0;
        SceneDrawnTriangleCount = 0;
        GameDrawnTriangleCount = 0;
        ShadowDrawnTriangleCount = 0;
        SceneDrawnObjects = 0;
        GameDrawnObjects = 0;
        ShadowDrawnObjects = 0;
        _postFxTime = frameTime.TotalTime;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncScene();
        SceneSyncMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _cloudWindPhase += frameTime.DeltaTime * Math.Clamp(CloudWindSpeed, 0f, 2f) * 0.035f;
        UpdateParticles(frameTime.DeltaTime, frameTime.UnscaledDeltaTime, RenderInterpolationAlpha);
        EnsurePostProcessSignatureApplied();
        start = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateLights();
        LightUpdateMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        ColliderGizmoSource?.Invoke();
        if (_rhi!.LatestGpuFrameTiming is { } completedTiming && completedTiming.FrameNumber != _lastReportedTimingFrame)
        {
            _rtQualityController.Update(completedTiming, _rhi.SupportsGpuTimestamps, standalone: !_editorMode);
            _lastReportedTimingFrame = completedTiming.FrameNumber;
            ReportClusterGpuTiming(completedTiming);
            for (int cameraIndex = 0; cameraIndex < 2; cameraIndex++)
            for (int effectIndex = 0; effectIndex < 3; effectIndex++)
                _rtTimingMilliseconds[cameraIndex * 3 + effectIndex] = (float)_rtQualityController.GetLastMilliseconds((RayTracingQualityCamera)cameraIndex, (RayTracingQualityEffect)effectIndex);
        }
        else if (!_rhi.SupportsGpuTimestamps)
            _rtQualityController.Update(null, false);
        start = System.Diagnostics.Stopwatch.GetTimestamp();
        if (ShouldPresentFrame?.Invoke() == false)
        {
            ThrottledFrameCount++;
            StopFrameGeneration("the frame pacer skipped this frame.");
            return;
        }
        FrameStatus status = _rhi.BeginFrame();
        FrameWaitMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (status is FrameStatus.Skipped)
        {
            SkippedAcquireCount++;
            StopFrameGeneration("the swapchain had no image to present.");
            if (_rhi.NonBlockingFrames)
                Thread.Sleep(1);
            return;
        }
        _rhi.DrainRetired();
        start = System.Diagnostics.Stopwatch.GetTimestamp();
        _skipOverlayThisFrame = _editorMode && _rhi.Swapchain.Extent != _presentExtent;
        RebuildTargets();
        _rhi.Temporal?.SetFrameGeneration(_frameGenerationPlan);
        ActiveFrameGeneration = FrameGenerationMode.Off;

        _activeFrameSlot = (int)_rhi.CurrentFrameSlot;
        long terrainStart = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncTerrains();
        SceneSyncMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(terrainStart).TotalMilliseconds;
        if (DebugDraw.HasLines)
            UploadDebugLines();
        else
            _debugLinesVertexCount = 0;
        UploadParticleBuffers();
        PrepareEditorResources?.Invoke(_activeFrameSlot);
        foreach (IDescriptorSet frameSet in _frameSets[_activeFrameSlot])
            frameSet.Dispose();
        _frameSets[_activeFrameSlot].Clear();
        _uniformRing!.BeginFrame(_activeFrameSlot);
        PrepareGpuParticles();
        BeginVirtualizedGeometryFrame(_activeFrameSlot, _frameSets.Length);
        if (_editorMode && !SceneViewVisible)
        {
            _sceneHistory.Invalidate();
            _sceneGiHistory.Invalidate();
            InvalidateTemporalView(_sceneTemporal);
            _sceneJitterIndex = 0;
            _scenePreviousModels.Clear();
        }
        if (_editorMode && (!GameViewVisible || !_gameCameraPresent))
        {
            _gameJitterIndex = 0;
            _gameHistory.Invalidate();
            _gameGiHistory.Invalidate();
            InvalidateTemporalView(_gameTemporal);
            _gamePreviousModels.Clear();
        }
        AllocateFrameUniforms(frameTime.UnscaledDeltaTime);
        PrepareSprites();
        PrepareDecalTrails();
        UploadClusterLights();
        PrepareClusterDiagnostics();
        if (_editorMode && SceneViewVisible)
            PrepareSceneHandles();
        UniformUploadMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = System.Diagnostics.Stopwatch.GetTimestamp();

        _graph!.RebindImportedTexture(
            _swapchainTarget!,
            _rhi.Swapchain.GetRenderTarget(_rhi.CurrentImageIndex),
            ImageLayout.Undefined,
            _rhi.Swapchain.PresentLayout);
        long descriptorStart = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateGraphDescriptors();
        DescriptorMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(descriptorStart).TotalMilliseconds;

        _sceneViewRendered = _temporalEnabled && (!_editorMode || SceneViewVisible);
        _gameViewRendered = _temporalEnabled && _editorMode && GameViewVisible && _gameCameraPresent;
        long prepareStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _sceneDrawnItems.Clear();
        _gameDrawnItems.Clear();
        _scenePreparedDrawItems.Clear();
        _gamePreparedDrawItems.Clear();
        _sceneRtDrawItems.Clear();
        _gameRtDrawItems.Clear();
        _texturePixelDemands.Clear();
        PrepareSpatialItems();
        _persistentGpuScene?.Upload(_activeFrameSlot);
        if (!_editorMode || SceneViewVisible)
        {
            Camera sceneCamera = _editorMode ? EditorCamera : Camera;
            PrepareViewDrawItems(_scenePreparedDrawItems, _sceneRtDrawItems, sceneCamera, _lastTargetExtent);
            PrepareVirtualizedGeometry(_scenePreparedDrawItems, gameView: false, sceneCamera, _lastTargetExtent);
            PrepareHiZ(sceneCamera, _lastTargetExtent, _scenePreparedDrawItems, false);
        }
        if (_editorMode && GameViewVisible && _gameCameraPresent)
        {
            Size2D gameExtent = _gameRenderExtent;
            PrepareViewDrawItems(_gamePreparedDrawItems, _gameRtDrawItems, Camera, gameExtent);
            PrepareVirtualizedGeometry(_gamePreparedDrawItems, gameView: true, Camera, gameExtent);
            PrepareHiZ(Camera, gameExtent, _gamePreparedDrawItems, true);
        }
        if (TextureResidencyRequested is { } textureDemand)
            foreach ((ITexture texture, float pixels) in _texturePixelDemands)
                textureDemand(texture, pixels);
        _texturePixelDemands.Clear();
        foreach (RayTracingBuildGraphSlot buildSlot in _rtBuildGraphSlots)
        {
            buildSlot.Enabled = false;
            buildSlot.Recorded = false;
        }
        _sceneRtCanTraceThisFrame = false;
        _gameRtCanTraceThisFrame = false;
        if (_lastRtMasterEnabled && (!_editorMode || SceneViewVisible))
            PrepareRayTracingView(_sceneRayTracingScene, _sceneRtReadiness, _sceneRtDrawItems, gameView: false);
        if (_lastRtMasterEnabled && _editorMode && GameViewVisible && _gameCameraPresent)
            PrepareRayTracingView(_gameRayTracingScene, _gameRtReadiness, _gameRtDrawItems, gameView: true);
        if (_rayTracingEnabled)
        {
            WriteRtShadowControl(_rtSceneControlAllocation, _sceneRtCanTraceThisFrame, _currentShadowData, _lastTargetExtent, gameView: false);
            WriteRtShadowControl(_rtGameControlAllocation, _gameRtCanTraceThisFrame, _currentGameShadowData, _gameRenderExtent, gameView: true);
        }
        DrawPrepareMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(prepareStart).TotalMilliseconds;
        long uploadStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _uniformRing.FlushFrame();
        _device!.FlushUploads();
        UniformUploadMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(uploadStart).TotalMilliseconds;
        ICommandBuffer commandBuffer = _rhi.GetFrameCommandBuffer();
        commandBuffer.Begin();
        RenderEditorResources?.Invoke(commandBuffer, _activeFrameSlot);
        long graphStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _graph.Execute(commandBuffer);
        CommitPresentationTextureStates();
        GraphExecuteMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(graphStart).TotalMilliseconds;
        commandBuffer.End();
        long submitStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _rhi.EndFrame(commandBuffer);
        FrameSubmitMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(submitStart).TotalMilliseconds;
        SubmittedFrameCount++;
        int presented = ActiveFrameGeneration != FrameGenerationMode.Off ? _rhi.Temporal?.PresentedFrames ?? 0 : 0;
        presented = Math.Max(presented, _rhi.LastFramePresented == true ? 1 : 0);
        PresentedFrameCount += (ulong)presented;
        if (presented > 1)
            _generatedPresentCount += (ulong)(presented - 1);
        if (_rhi.LastFramePresented == true)
            FramePresented?.Invoke();
        else if (_rhi.LastFramePresented == false)
            StopFrameGeneration("the present call failed.");
        foreach (RayTracingBuildGraphSlot buildSlot in _rtBuildGraphSlots)
        {
            if (!buildSlot.Recorded)
                continue;
            IAccelerationStructure topLevel = buildSlot.Scene.GetFrame(buildSlot.FrameSlot).TopLevel!;
            buildSlot.Readiness.MarkSubmitted(buildSlot.FrameSlot, topLevel);
        }
        CommitTemporalFrame();
        ReportTemporalState(presented);
        RenderCpuMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private void AllocateFrameUniforms(float deltaTime)
    {
        Size2D extent = _lastTargetExtent;
        Size2D gameProjectionExtent = _editorMode ? _gameRenderExtent : extent;
        Camera sceneCamera = _editorMode ? EditorCamera : Camera;
        sceneCamera.AspectRatio = (float)_sceneTemporalPlan.OutputSize.Width / _sceneTemporalPlan.OutputSize.Height;
        if (_editorMode)
            Camera.AspectRatio = (float)_gameTemporalPlan.OutputSize.Width / _gameTemporalPlan.OutputSize.Height;
        _sceneJitter = ViewJitter(_sceneJitterIndex, gameView: false);
        _gameJitter = ViewJitter(_gameJitterIndex, gameView: _editorMode);
        if (!_editorMode || SceneViewVisible)
            SetTemporalCamera(_sceneTemporal, _sceneTemporalPlan, sceneCamera, _sceneJitter, deltaTime);
        if (_editorMode && GameViewVisible && _gameCameraPresent)
            SetTemporalCamera(_gameTemporal, _gameTemporalPlan, Camera, _gameJitter, deltaTime);
        Matrix4x4 sceneViewProjection = sceneCamera.CreateJitteredViewProjection(_sceneJitter, extent);
        Matrix4x4 gameViewProjection = Camera.CreateJitteredViewProjection(_gameJitter, gameProjectionExtent);
        _sceneCurrentViewProjection = sceneViewProjection;
        _gameCurrentViewProjection = gameViewProjection;
        if (_sceneJitterIndex == 0 || ((TaaActive || SmaaTemporalActive) && !_sceneHistory.IsValid))
        {
            _scenePreviousViewProjection = sceneViewProjection;
            _scenePreviousJitter = _sceneJitter;
        }
        if (_gameJitterIndex == 0 || ((TaaActive || SmaaTemporalActive) && !_gameHistory.IsValid))
        {
            _gamePreviousViewProjection = gameViewProjection;
            _gamePreviousJitter = _gameJitter;
        }
        CameraData cameraData = new()
        {
            ViewProjection = sceneViewProjection,
            PreviousViewProjection = _scenePreviousViewProjection,
            CameraPosition = sceneCamera.Position,
            Jitter = _sceneJitter,
            PreviousJitter = _scenePreviousJitter,
        };
        CameraData gameCameraData = new()
        {
            ViewProjection = gameViewProjection,
            PreviousViewProjection = _gamePreviousViewProjection,
            CameraPosition = Camera.Position,
            Jitter = _gameJitter,
            PreviousJitter = _gamePreviousJitter,
        };
        _sceneSkyCameraPosition = sceneCamera.Position;
        _gameSkyCameraPosition = Camera.Position;
        if (!_editorMode || SceneViewVisible)
            PrepareCloudGrid(_sceneSkyCameraPosition, gameView: false);
        if (_editorMode && GameViewVisible && _gameCameraPresent)
            PrepareCloudGrid(_gameSkyCameraPosition, gameView: true);
        List<ShadowCasterBounds> casterBounds = _shadowCasterBounds;
        casterBounds.Clear();
        if (EffectiveShadowMode != ShadowMode.Off && _directionalShadowLightIndex >= 0)
        {
            foreach (RenderItem renderItem in AllSceneItems())
            {
                if (renderItem.RenderingMode.CastsShadows())
                    casterBounds.Add(CascadedShadows.TransformBounds(renderItem.Mesh.BoundsMin, renderItem.Mesh.BoundsMax, renderItem.ModelMatrix));
            }
            AddParticleShadowBounds(casterBounds);
        }
        bool gameActive = _editorMode && GameViewVisible && _gameCameraPresent;
        _currentShadowData = BuildShadowData(gameActive && !SceneViewVisible ? Camera : sceneCamera, casterBounds);
        _currentGameShadowData = gameActive && SceneViewVisible ? BuildShadowData(Camera, casterBounds) : _currentShadowData;
        _cameraAllocation = _uniformRing!.Allocate(CameraData.SizeInBytes);
        _uniformRing.Write(_cameraAllocation, StructuredSpan(in cameraData));
        _gameCameraAllocation = _uniformRing.Allocate(CameraData.SizeInBytes);
        _uniformRing.Write(_gameCameraAllocation, StructuredSpan(in gameCameraData));
        AllocateParticleFrameUniforms();
        if (_ssgiActive && (!_editorMode || SceneViewVisible))
        {
            SsgiData sceneSsgiData = new()
            {
                ViewProjection = sceneViewProjection,
                InverseViewProjection = sceneViewProjection.Invert(),
                CameraPositionAndRadius = new Vector4(sceneCamera.Position, ScreenSpaceGIRadius),
                ExtentAndFrame = new Vector4(extent.Width, extent.Height, _sceneJitterIndex & 4095u, SkyDepthThreshold),
            };
            _ssgiSceneAllocation = _uniformRing.Allocate(SsgiData.SizeInBytes);
            _uniformRing.Write(_ssgiSceneAllocation, StructuredSpan(in sceneSsgiData));
        }
        if (_ssgiActive && gameActive)
        {
            SsgiData gameSsgiData = new()
            {
                ViewProjection = gameViewProjection,
                InverseViewProjection = gameViewProjection.Invert(),
                CameraPositionAndRadius = new Vector4(Camera.Position, ScreenSpaceGIRadius),
                ExtentAndFrame = new Vector4(gameProjectionExtent.Width, gameProjectionExtent.Height, _gameJitterIndex & 4095u, SkyDepthThreshold),
            };
            _ssgiGameAllocation = _uniformRing.Allocate(SsgiData.SizeInBytes);
            _uniformRing.Write(_ssgiGameAllocation, StructuredSpan(in gameSsgiData));
        }
        if (_temporalEnabled && ScreenSpaceReflectionsEnabled && (!_editorMode || SceneViewVisible))
        {
            SsrData data = BuildSsrData(sceneCamera, sceneViewProjection, extent, _sceneJitterIndex);
            _ssrSceneAllocation = _uniformRing.Allocate(SsrData.SizeInBytes);
            _uniformRing.Write(_ssrSceneAllocation, StructuredSpan(in data));
        }
        if (_temporalEnabled && ScreenSpaceReflectionsEnabled && gameActive)
        {
            SsrData data = BuildSsrData(Camera, gameViewProjection, gameProjectionExtent, _gameJitterIndex);
            _ssrGameAllocation = _uniformRing.Allocate(SsrData.SizeInBytes);
            _uniformRing.Write(_ssrGameAllocation, StructuredSpan(in data));
        }
        if (_ambientOcclusionActive && AmbientOcclusionMode == AmbientOcclusionMode.ScreenSpace && (!_editorMode || SceneViewVisible))
        {
            SsaoData data = BuildSsaoData(sceneCamera, sceneViewProjection, extent, _sceneJitterIndex);
            _ssaoSceneAllocation = _uniformRing.Allocate(SsaoData.SizeInBytes);
            _uniformRing.Write(_ssaoSceneAllocation, StructuredSpan(in data));
        }
        if (_ambientOcclusionActive && AmbientOcclusionMode == AmbientOcclusionMode.ScreenSpace && gameActive)
        {
            SsaoData data = BuildSsaoData(Camera, gameViewProjection, gameProjectionExtent, _gameJitterIndex);
            _ssaoGameAllocation = _uniformRing.Allocate(SsaoData.SizeInBytes);
            _uniformRing.Write(_ssaoGameAllocation, StructuredSpan(in data));
        }
        _shadowAllocation = _uniformRing.Allocate(Marshal.SizeOf<ShadowData>());
        _uniformRing.Write(_shadowAllocation, StructuredSpan(in _currentShadowData));
        _gameShadowAllocation = _uniformRing.Allocate(Marshal.SizeOf<ShadowData>());
        _uniformRing.Write(_gameShadowAllocation, StructuredSpan(in _currentGameShadowData));
        _sceneClusterAllocation = AllocateClusterConstants(sceneCamera, sceneViewProjection, extent);
        _gameClusterAllocation = AllocateClusterConstants(Camera, gameViewProjection, gameProjectionExtent);
        if (_rayTracingEnabled)
        {
            _rtPointLightIndex = FindRtPointLightIndex();
            _rtSceneViewAllocation = _uniformRing.Allocate(RtViewData.SizeInBytes);
            RtViewData sceneRtView = BuildRtViewData(sceneCamera, sceneViewProjection, _scenePreviousViewProjection, _sceneJitterIndex, _currentShadowData, _rtPointLightIndex, gameView: false);
            _uniformRing.Write(_rtSceneViewAllocation, StructuredSpan(in sceneRtView));
            _rtGameViewAllocation = _uniformRing.Allocate(RtViewData.SizeInBytes);
            RtViewData gameRtView = BuildRtViewData(Camera, gameViewProjection, _gamePreviousViewProjection, _gameJitterIndex, _currentGameShadowData, _rtPointLightIndex, gameView: true);
            _uniformRing.Write(_rtGameViewAllocation, StructuredSpan(in gameRtView));
            _rtSceneControlAllocation = _uniformRing.Allocate(RtShadowControl.SizeInBytes);
            RtShadowControl sceneControl = default;
            _uniformRing.Write(_rtSceneControlAllocation, StructuredSpan(in sceneControl));
            _rtGameControlAllocation = _uniformRing.Allocate(RtShadowControl.SizeInBytes);
            RtShadowControl gameControl = default;
            _uniformRing.Write(_rtGameControlAllocation, StructuredSpan(in gameControl));
            RtAoData sceneRtAo = BuildRtAoData(_sceneJitterIndex);
            _rtaoSceneAllocation = _uniformRing.Allocate(RtAoData.SizeInBytes);
            _uniformRing.Write(_rtaoSceneAllocation, StructuredSpan(in sceneRtAo));
            RtAoData gameRtAo = BuildRtAoData(_gameJitterIndex);
            _rtaoGameAllocation = _uniformRing.Allocate(RtAoData.SizeInBytes);
            _uniformRing.Write(_rtaoGameAllocation, StructuredSpan(in gameRtAo));
        }
    }

    private int FindRtPointLightIndex()
    {
        int best = -1;
        float bestIntensity = 0f;
        for (int index = 0; index < _activeLights.Count; index++)
        {
            Light light = _activeLights[index];
            if (light.Type == LightType.Point && light.Intensity > bestIntensity)
            {
                best = index;
                bestIntensity = light.Intensity;
            }
        }
        return best;
    }

    private void UpdateGraphDescriptors()
    {
        UpdateRtDenoiserDescriptors();
        foreach (var state in _ssgiGeometry)
            RebindDenoiserHistory(state.History, state.Read, state.Write);
        RebindPresentationTextures();
        if (_uiColorTarget is { } uiColor && GameUi is { } uiLayer)
            _graph!.RebindImportedTexture(uiColor, uiLayer.Color, uiLayer.CurrentLayout);
        if (!_temporalEnabled)
            return;
        _graph!.RebindImportedTexture(
            _historyRead!,
            _sceneHistory.ReadTexture,
            _sceneHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
        _graph.RebindImportedTexture(
            _historyWrite!,
            _sceneHistory.WriteTexture,
            _sceneHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
            ImageLayout.ShaderReadOnlyOptimal);
        if (_editorMode)
        {
            _graph.RebindImportedTexture(
                _gameHistoryRead!,
                _gameHistory.ReadTexture,
                _gameHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(
                _gameHistoryWrite!,
                _gameHistory.WriteTexture,
                _gameHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                ImageLayout.ShaderReadOnlyOptimal);
        }
        if (_sceneGiHistoryRead is not null && _sceneGiHistoryWrite is not null)
        {
            _graph.RebindImportedTexture(
                _sceneGiHistoryRead,
                _sceneGiHistory.ReadTexture,
                _sceneGiHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(
                _sceneGiHistoryWrite,
                _sceneGiHistory.WriteTexture,
                _sceneGiHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                ImageLayout.ShaderReadOnlyOptimal);
        }
        if (_gameGiHistoryRead is not null && _gameGiHistoryWrite is not null)
        {
            _graph.RebindImportedTexture(
                _gameGiHistoryRead,
                _gameGiHistory.ReadTexture,
                _gameGiHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(
                _gameGiHistoryWrite,
                _gameGiHistory.WriteTexture,
                _gameGiHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                ImageLayout.ShaderReadOnlyOptimal);
        }
        if (_sceneReflectionHistoryRead is not null && _sceneReflectionHistoryWrite is not null)
        {
            _graph.RebindImportedTexture(
                _sceneReflectionHistoryRead,
                _sceneReflectionHistory.ReadTexture,
                _sceneReflectionHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(
                _sceneReflectionHistoryWrite,
                _sceneReflectionHistory.WriteTexture,
                _sceneReflectionHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                ImageLayout.ShaderReadOnlyOptimal);
        }
        if (_gameReflectionHistoryRead is not null && _gameReflectionHistoryWrite is not null)
        {
            _graph.RebindImportedTexture(
                _gameReflectionHistoryRead,
                _gameReflectionHistory.ReadTexture,
                _gameReflectionHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(
                _gameReflectionHistoryWrite,
                _gameReflectionHistory.WriteTexture,
                _gameReflectionHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined,
                ImageLayout.ShaderReadOnlyOptimal);
        }
        if (_ambientOcclusionActive)
        {
            RebindAoHistory(gameView: false);
            if (_editorMode)
                RebindAoHistory(gameView: true);
        }
    }

    public bool SceneViewVisible { get; set; } = true;
    public bool GameViewVisible { get; set; } = true;

    private void BuildGraphTopology(Size2D sceneExtent)
    {
        _rtDenoiserStates.Clear();
        DisposeSsgiGeometry();
        _uiColorTarget = null;
        _sceneVendorMotion = null;
        _forwardPass = null;
        _tonemapPass = null;
        _gameForwardPass = null;
        _gameTonemapPass = null;
        _ssgiPass = null;
        _giTemporalPass = null;
        _giCompositePass = null;
        _gameSsgiPass = null;
        _gameGiTemporalPass = null;
        _gameGiCompositePass = null;
        _rtScenePrepassPass = null;
        _rtSceneTracePass = null;
        _rtGamePrepassPass = null;
        _rtGameTracePass = null;
        _rtSceneReflectionTracePass = null;
        _rtSceneCompositePass = null;
        _rtGameReflectionTracePass = null;
        _rtGameCompositePass = null;
        _rtSceneGiPass = null;
        _rtGameGiPass = null;
        _rtSceneAoPass = null;
        _rtGameAoPass = null;
        DeclareClusterLightInput();
        _gameClusterLists = null;
        _gameClusterReadback = null;
        _skinningPass = _graph!.AddComputePass("Skinning", ExecuteSkinningPass);
        RenderGraphPass shadowPass = _graph!.AddGraphicsPass("SceneShadows", (commandBuffer, _) => ExecuteShadowPass(commandBuffer, _currentShadowData, gameView: false));
        _graph.WritesDepth(shadowPass, _shadowDepth!, clear: true, 1f);

        _graph.AddComputePass("ParticleSimulation", (commands, _) => ExecuteGpuParticles(commands));
        _graph.AddComputePass("ClusterSelection", (commands, _) => ExecuteClusterSelection(commands));
        _graph.AddComputePass("ClusterSkinning", (commandBuffer, _) => ExecuteClusterSkinningPass(commandBuffer));
        _graph.AddComputePass("SceneHiZ", (commands, _) => ExecuteHiZ(commands, false));
        _forwardPass = _graph.AddGraphicsPass("ForwardPass", (commandBuffer, _) => ExecuteForwardPass(commandBuffer, sceneExtent));
        _sceneClusterLists = AddClusterLightCullPass(_forwardPass, sceneExtent, gameView: false);
        AddForwardHdr(_forwardPass, _hdrTarget!, _mainDepth!, gameView: false);
        AddForwardColor(_forwardPass, _motionTarget!);
        if (_rayTracingEnabled && _rtSpecular is not null)
        {
            AddForwardColor(_forwardPass, _rtSpecular!);
            AddForwardColor(_forwardPass, _rtSpecularResponse!);
            AddForwardColor(_forwardPass, _rtDiffuseResponse!);
        }
        if (_ssgiActive)
        {
            if (_ssgiDiffuse is not null)
                AddForwardColor(_forwardPass, _ssgiDiffuse);
            AddForwardColor(_forwardPass, _ssgiBounce!);
            AddForwardColor(_forwardPass, _ssgiNormal!);
        }
        AddForwardColor(_forwardPass, _ssrNormalRoughness!);
        _graph.ReadsShader(_forwardPass, _shadowDepth!, PipelineStages.FragmentShader);
        if (_lastRtMasterEnabled && _rtNormalRoughness is not null)
            AddRtShadowChain(gameView: false, sceneExtent, _forwardPass);
        AddDecalPass(false, _hdrTarget!, _mainDepth!, _forwardPass);

        RenderGraphPass? temporalPass = null;
        RenderGraphPass? bloomPass = null;
        RenderGraphResource sceneColor = _hdrTarget!;
        RenderGraphResource sceneBloom = _bloomFallback!;
        RenderGraphResource sceneParticleTarget = _hdrTarget!;
        if (_sceneTemporalPlan.Enabled)
            (sceneColor, sceneBloom, temporalPass, bloomPass) = AddVendorHdr(gameView: false);
        else if (_temporalEnabled)
        {
            RenderGraphResource sceneTemporalInput = _hdrTarget!;
            if (TaaActive)
            {
                temporalPass = _graph.AddComputePass("TemporalResolve", (commandBuffer, graph) =>
                    ExecuteTemporalPass(commandBuffer, graph, sceneTemporalInput, _motionTarget!, _mainDepth!, _historyRead!, _historyWrite!, _sceneHistory));
                _graph.ReadsShader(temporalPass, _motionTarget!, PipelineStages.ComputeShader);
                _graph.ReadsShader(temporalPass, _mainDepth!, PipelineStages.ComputeShader);
                _graph.ReadsShader(temporalPass, _historyRead!, PipelineStages.ComputeShader);
                _graph.WritesStorage(temporalPass, _historyWrite!, PipelineStages.ComputeShader);
                sceneColor = _historyWrite!;
            }
            else
            {
                temporalPass = _graph.AddComputePass("ScenePostAnchor", (_, _) => { });
                temporalPass.ShouldExecute = static () => false;
            }

            RenderGraphPass? giCompositePass = null;
            if (_giTarget is not null)
            {
                bool giViaRt = _lastGiViaRt;
                if (giViaRt)
                {
                    AddRtGiTrace(gameView: false, temporalPass, () => _forwardPass!.ShouldExecute?.Invoke() ?? true);
                }
                else
                {
                    _ssgiPass = _graph.AddComputePass("ScreenSpaceGI", (commandBuffer, graph) =>
                        ExecuteSsgiPass(commandBuffer, graph, _ssgiBounce!, _mainDepth!, _ssgiNormal!, _giTarget!, _ssgiSceneAllocation));
                    _graph.ReadsShader(_ssgiPass, _ssgiBounce!, PipelineStages.ComputeShader);
                    _graph.ReadsShader(_ssgiPass, _mainDepth!, PipelineStages.ComputeShader);
                    _graph.ReadsShader(_ssgiPass, _ssgiNormal!, PipelineStages.ComputeShader);
                    _graph.WritesStorage(_ssgiPass, _giTarget!, PipelineStages.ComputeShader);
                }

                RenderGraphResource resolvedGi = _sceneGiHistoryWrite!;
                RenderGraphResource giInput = giViaRt ? _hdrTarget! : sceneColor;
                void CompositeGi(ICommandBuffer commandBuffer, RenderGraph graph) =>
                    ExecuteGiCompositePass(commandBuffer, graph, giInput, resolvedGi, _compositeTarget!,
                        gameView: false, rtTrace: giViaRt ? _rtSceneGiPass : null);
                _giCompositePass = giCompositePass = giViaRt
                    ? _graph.AddComputePassBefore(temporalPass, "GiComposite", CompositeGi)
                    : _graph.AddComputePass("GiComposite", CompositeGi);
                if (giViaRt)
                    resolvedGi = AddRtDenoiseChain(false, 2, _giTarget!, _rtSceneGiPass!, _giCompositePass, out _giTemporalPass);
                else
                    _giTemporalPass = AddSsgiResolve(false, _giCompositePass);
                _graph.ReadsShader(_giCompositePass, giInput, PipelineStages.ComputeShader);
                _graph.ReadsShader(_giCompositePass, resolvedGi, PipelineStages.ComputeShader);
                if (giViaRt)
                    DeclareGiMaterialInputs(_giCompositePass, gameView: false);
                else
                {
                    _graph.ReadsShader(_giCompositePass, _ssgiNormal!, PipelineStages.ComputeShader);
                    _graph.ReadsShader(_giCompositePass, _rayTracingEnabled ? _rtDiffuseResponse! : _ssgiDiffuse!, PipelineStages.ComputeShader);
                }
                _graph.WritesStorage(_giCompositePass, _compositeTarget!, PipelineStages.ComputeShader);
                if (giViaRt && TaaActive)
                    sceneTemporalInput = _compositeTarget!;
                else
                    sceneColor = _compositeTarget!;
            }

            if (TaaActive)
                _graph.ReadsShader(temporalPass, sceneTemporalInput, PipelineStages.ComputeShader);
            sceneParticleTarget = sceneTemporalInput;

            RenderGraphResource bloomSource = sceneColor;
            bloomPass = _graph.AddComputePass("Bloom", (commandBuffer, graph) => ExecuteBloomPass(commandBuffer, graph, bloomSource, _bloomTarget!));
            _graph.ReadsShader(bloomPass, sceneColor, PipelineStages.ComputeShader);
            _graph.WritesStorage(bloomPass, _bloomTarget!, PipelineStages.ComputeShader);
            if (ScreenSpaceReflectionsEnabled)
            {
                sceneColor = bloomSource = AddScreenSpaceReflections(false, sceneColor, bloomPass);
                _graph.ReadsShader(bloomPass, sceneColor, PipelineStages.ComputeShader);
            }
            if (_lastRtMasterEnabled && _rtRawReflection is not null)
            {
                AddRtReflectionChain(gameView: false, sceneColor, bloomPass);
                sceneColor = bloomSource = _rtCompositeTarget!;
                _graph.ReadsShader(bloomPass, _rtCompositeTarget!, PipelineStages.ComputeShader);
            }
            if (_ambientOcclusionActive)
            {
                sceneColor = bloomSource = AddAmbientOcclusion(false, sceneColor, bloomPass);
                _graph.ReadsShader(bloomPass, sceneColor, PipelineStages.ComputeShader);
            }
            sceneColor = bloomSource = AddTransparentPass(false, sceneColor, bloomPass);
            _graph.ReadsShader(bloomPass, sceneColor, PipelineStages.ComputeShader);
            sceneBloom = _bloomTarget!;
        }

        RenderGraphResource tonemapOutput = _viewTarget ?? _tonemapTarget!;
        bool sceneAfterPost = !_editorMode && HasPostProcessStage(PostProcessStage.AfterPostProcess);
        bool sceneAfterUi = !_editorMode && HasPostProcessStage(PostProcessStage.AfterUI);
        bool scenePostFx = sceneAfterPost || sceneAfterUi;
        bool generateFrames = _frameGenerationPlan != FrameGenerationMode.Off;
        _sceneToneOutput = ToneOutput("SceneToneColor", tonemapOutput, scenePostFx || generateFrames);
        _tonemapPass = _graph.AddGraphicsPass("TonemapPass", (commandBuffer, _) => ExecuteTonemapPass(commandBuffer, tonemapOutput.Description.Extent, sceneColor, sceneBloom));
        _graph.WritesColor(_tonemapPass, _sceneToneOutput, clear: true, SkyColor);
        _graph.ReadsShader(_tonemapPass, sceneColor, PipelineStages.FragmentShader);
        _graph.ReadsShader(_tonemapPass, sceneBloom, PipelineStages.FragmentShader);
        if (!_temporalEnabled)
        {
            sceneColor = AddTransparentPass(false, sceneColor, _tonemapPass);
            _graph.ReadsShader(_tonemapPass, sceneColor, PipelineStages.FragmentShader);
        }
        RenderGraphResource sceneLdr = _sceneToneOutput;
        if (PostAaActive)
        {
            RenderGraphResource sceneAaTarget = scenePostFx || generateFrames ? DeclareIntermediate("ScenePostAa", tonemapOutput) : tonemapOutput;
            AddPostAntialiasing(_tonemapPass, _sceneToneOutput, sceneAaTarget, gameView: false);
            sceneLdr = sceneAaTarget;
        }
        RenderGraphPass? prepareGeneration = null;
        RenderGraphResource? fsrHudless = null;
        if (!_editorMode)
        {
            RenderGraphResource sceneStageTarget = scenePostFx ? DeclareIntermediate("SceneAfterPostFx", tonemapOutput)
                : generateFrames ? sceneLdr : tonemapOutput;
            RenderGraphResource sceneAfterPostResult = AddPostProcessStage(_tonemapPass, sceneLdr, sceneStageTarget, PostProcessStage.AfterPostProcess, gameView: false, _mainDepth!, _motionTarget!);
            AddPostProcessCopy(_tonemapPass, sceneAfterPostResult, sceneStageTarget);
            if (generateFrames)
            {
                prepareGeneration = AddFrameGenerationPasses(_tonemapPass, sceneStageTarget, tonemapOutput);
                if (_frameGenerationPlan == FrameGenerationMode.Fsr)
                    fsrHudless = sceneStageTarget;
            }
            else
            {
                AddUiPasses(_tonemapPass, sceneStageTarget);
                RenderGraphResource sceneResult = AddPostProcessStage(_tonemapPass, sceneStageTarget, tonemapOutput, PostProcessStage.AfterUI, gameView: false, _mainDepth!, _motionTarget!);
                AddPostProcessCopy(_tonemapPass, sceneResult, tonemapOutput);
            }
        }

        if (!MsaaActive)
        {
            Func<bool> sceneSkyVisible = () => (_forwardPass!.ShouldExecute?.Invoke() ?? true)
                && _skyPipeline is not null
                && _skyboxMode == SkyboxMode.Procedural;
            RenderGraphPass sceneSkyPass = _graph.AddGraphicsPassBefore(_rtSceneGiPass ?? temporalPass ?? _graph.Passes.Single(pass => pass.Name == "SceneTransparencyCopy"), "ProceduralSky",
                (commandBuffer, _) => ExecuteSkyPass(commandBuffer, sceneExtent, gameView: false));
            sceneSkyPass.ShouldExecute = sceneSkyVisible;
            _graph.WritesColor(sceneSkyPass, _hdrTarget!, clear: false);
            _graph.ReadsDepth(sceneSkyPass, _mainDepth!);
        }

        RenderGraphPass gizmoPass = _graph.AddGraphicsPassBefore(_sceneTemporalPlan.Enabled ? temporalPass! : _tonemapPass, "ColliderGizmos",
            (commandBuffer, _) => ExecuteColliderGizmoPass(commandBuffer, sceneExtent));
        gizmoPass.ShouldExecute = () => DebugDraw.HasLines;
        _graph.WritesColor(gizmoPass, _sceneTemporalPlan.Enabled ? _hdrTarget! : sceneColor, clear: false);
        _graph.ReadsDepth(gizmoPass, _mainDepth!);

        AddCloudPasses(_rtSceneGiPass ?? temporalPass ?? _graph.Passes.Single(pass => pass.Name == "SceneTransparencyCopy"),
            _forwardPass, _hdrTarget!, _mainDepth!, gameView: false);

        if (_editorMode)
        {
            RenderGraphPass gameShadowPass = _graph.AddGraphicsPass("GameShadows", (commandBuffer, _) => ExecuteShadowPass(commandBuffer, _currentGameShadowData, gameView: true));
            _graph.WritesDepth(gameShadowPass, _gameShadowDepth!, clear: true, 1f);
            gameShadowPass.ShouldExecute = () => GameViewVisible && _gameCameraPresent && ShouldRenderShadowAtlas(_currentGameShadowData, gameView: true);
            _graph.AddComputePass("GameHiZ", (commands, _) => ExecuteHiZ(commands, true));
            _gameForwardPass = _graph.AddGraphicsPass("GameForward", (commandBuffer, _) => ExecuteForwardPass(commandBuffer, _gameRenderExtent, _gameCameraAllocation));
            _gameClusterLists = AddClusterLightCullPass(_gameForwardPass, _gameDepth!.Description.Extent, gameView: true);
            AddForwardHdr(_gameForwardPass, _gameHdrTarget!, _gameDepth!, gameView: true);
            AddForwardColor(_gameForwardPass, _gameMotionTarget!);
            if (_rayTracingEnabled && _gameRtSpecular is not null)
            {
                AddForwardColor(_gameForwardPass, _gameRtSpecular!);
                AddForwardColor(_gameForwardPass, _gameRtSpecularResponse!);
                AddForwardColor(_gameForwardPass, _gameRtDiffuseResponse!);
            }
            if (_ssgiActive)
            {
                if (_gameSsgiDiffuse is not null)
                    AddForwardColor(_gameForwardPass, _gameSsgiDiffuse);
                AddForwardColor(_gameForwardPass, _gameSsgiBounce!);
                AddForwardColor(_gameForwardPass, _gameSsgiNormal!);
            }
            AddForwardColor(_gameForwardPass, _gameSsrNormalRoughness!);
            _graph.ReadsShader(_gameForwardPass, _gameShadowDepth!, PipelineStages.FragmentShader);
            if (_lastRtMasterEnabled && _gameRtNormalRoughness is not null)
                AddRtShadowChain(gameView: true, _gameDepth!.Description.Extent, _gameForwardPass);
            AddDecalPass(true, _gameHdrTarget!, _gameDepth!, _gameForwardPass);

            RenderGraphPass? gameTemporalPass = null;
            RenderGraphPass? gameBloomPass = null;
            RenderGraphResource gameColor = _gameHdrTarget!;
            RenderGraphResource gameBloom = _bloomFallback!;
            RenderGraphResource gameParticleTarget = _gameHdrTarget!;
            if (_gameTemporalPlan.Enabled)
                (gameColor, gameBloom, gameTemporalPass, gameBloomPass) = AddVendorHdr(gameView: true);
            else if (_temporalEnabled)
            {
                RenderGraphResource gameTemporalInput = _gameHdrTarget!;
                if (TaaActive)
                {
                    gameTemporalPass = _graph.AddComputePass("GameTemporal", (commandBuffer, graph) =>
                        ExecuteTemporalPass(commandBuffer, graph, gameTemporalInput, _gameMotionTarget!, _gameDepth!, _gameHistoryRead!, _gameHistoryWrite!, _gameHistory));
                    _graph.ReadsShader(gameTemporalPass, _gameMotionTarget!, PipelineStages.ComputeShader);
                    _graph.ReadsShader(gameTemporalPass, _gameDepth!, PipelineStages.ComputeShader);
                    _graph.ReadsShader(gameTemporalPass, _gameHistoryRead!, PipelineStages.ComputeShader);
                    _graph.WritesStorage(gameTemporalPass, _gameHistoryWrite!, PipelineStages.ComputeShader);
                    gameColor = _gameHistoryWrite!;
                }
                else
                {
                    gameTemporalPass = _graph.AddComputePass("GamePostAnchor", (_, _) => { });
                    gameTemporalPass.ShouldExecute = static () => false;
                }

                if (_gameGiTarget is not null)
                {
                    bool giViaRt = _lastGiViaRt;
                    if (giViaRt)
                    {
                        AddRtGiTrace(gameView: true, gameTemporalPass, () => _gameForwardPass!.ShouldExecute?.Invoke() ?? true);
                    }
                    else
                    {
                        _gameSsgiPass = _graph.AddComputePass("GameScreenSpaceGI", (commandBuffer, graph) =>
                            ExecuteSsgiPass(commandBuffer, graph, _gameSsgiBounce!, _gameDepth!, _gameSsgiNormal!, _gameGiTarget!, _ssgiGameAllocation));
                        _graph.ReadsShader(_gameSsgiPass, _gameSsgiBounce!, PipelineStages.ComputeShader);
                        _graph.ReadsShader(_gameSsgiPass, _gameDepth!, PipelineStages.ComputeShader);
                        _graph.ReadsShader(_gameSsgiPass, _gameSsgiNormal!, PipelineStages.ComputeShader);
                        _graph.WritesStorage(_gameSsgiPass, _gameGiTarget!, PipelineStages.ComputeShader);
                    }

                    RenderGraphResource resolvedGi = _gameGiHistoryWrite!;
                    RenderGraphResource giInput = giViaRt ? _gameHdrTarget! : gameColor;
                    void CompositeGi(ICommandBuffer commandBuffer, RenderGraph graph) =>
                        ExecuteGiCompositePass(commandBuffer, graph, giInput, resolvedGi, _gameCompositeTarget!,
                            gameView: true, rtTrace: giViaRt ? _rtGameGiPass : null);
                    _gameGiCompositePass = giViaRt
                        ? _graph.AddComputePassBefore(gameTemporalPass, "GameGiComposite", CompositeGi)
                        : _graph.AddComputePass("GameGiComposite", CompositeGi);
                    if (giViaRt)
                        resolvedGi = AddRtDenoiseChain(true, 2, _gameGiTarget!, _rtGameGiPass!, _gameGiCompositePass, out _gameGiTemporalPass);
                    else
                        _gameGiTemporalPass = AddSsgiResolve(true, _gameGiCompositePass);
                    _graph.ReadsShader(_gameGiCompositePass, giInput, PipelineStages.ComputeShader);
                    _graph.ReadsShader(_gameGiCompositePass, resolvedGi, PipelineStages.ComputeShader);
                    if (giViaRt)
                        DeclareGiMaterialInputs(_gameGiCompositePass, gameView: true);
                    else
                    {
                        _graph.ReadsShader(_gameGiCompositePass, _gameSsgiNormal!, PipelineStages.ComputeShader);
                        _graph.ReadsShader(_gameGiCompositePass, _rayTracingEnabled ? _gameRtDiffuseResponse! : _gameSsgiDiffuse!, PipelineStages.ComputeShader);
                    }
                    _graph.WritesStorage(_gameGiCompositePass, _gameCompositeTarget!, PipelineStages.ComputeShader);
                    if (giViaRt && TaaActive)
                        gameTemporalInput = _gameCompositeTarget!;
                    else
                        gameColor = _gameCompositeTarget!;
                }

                if (TaaActive)
                    _graph.ReadsShader(gameTemporalPass, gameTemporalInput, PipelineStages.ComputeShader);
                gameParticleTarget = gameTemporalInput;

                RenderGraphResource gameBloomSource = gameColor;
                gameBloomPass = _graph.AddComputePass("GameBloom", (commandBuffer, graph) => ExecuteBloomPass(commandBuffer, graph, gameBloomSource, _gameBloomTarget!));
                _graph.ReadsShader(gameBloomPass, gameColor, PipelineStages.ComputeShader);
                _graph.WritesStorage(gameBloomPass, _gameBloomTarget!, PipelineStages.ComputeShader);
                if (ScreenSpaceReflectionsEnabled)
                {
                    gameColor = gameBloomSource = AddScreenSpaceReflections(true, gameColor, gameBloomPass);
                    _graph.ReadsShader(gameBloomPass, gameColor, PipelineStages.ComputeShader);
                }
                if (_lastRtMasterEnabled && _gameRtRawReflection is not null)
                {
                    AddRtReflectionChain(gameView: true, gameColor, gameBloomPass);
                    gameColor = gameBloomSource = _gameRtCompositeTarget!;
                    _graph.ReadsShader(gameBloomPass, _gameRtCompositeTarget!, PipelineStages.ComputeShader);
                }
                if (_ambientOcclusionActive)
                {
                    gameColor = gameBloomSource = AddAmbientOcclusion(true, gameColor, gameBloomPass);
                    _graph.ReadsShader(gameBloomPass, gameColor, PipelineStages.ComputeShader);
                }
                gameColor = gameBloomSource = AddTransparentPass(true, gameColor, gameBloomPass);
                _graph.ReadsShader(gameBloomPass, gameColor, PipelineStages.ComputeShader);
                gameBloom = _gameBloomTarget!;
            }

            RenderGraphResource gameToneOutput = ToneOutput("GameToneColor", _gameTarget!, requiresIntermediate: HasPostProcessEffects);
            _gameTonemapPass = _graph.AddGraphicsPass("GameTonemap", (commandBuffer, _) => ExecuteTonemapPass(commandBuffer, _gameTarget!.Description.Extent, gameColor, gameBloom, renderContent: _gameCameraPresent));
            _graph.WritesColor(_gameTonemapPass, gameToneOutput, clear: true, Vector4.Zero);
            _graph.ReadsShader(_gameTonemapPass, gameColor, PipelineStages.FragmentShader);
            _graph.ReadsShader(_gameTonemapPass, gameBloom, PipelineStages.FragmentShader);
            if (!_temporalEnabled)
            {
                gameColor = AddTransparentPass(true, gameColor, _gameTonemapPass);
                _graph.ReadsShader(_gameTonemapPass, gameColor, PipelineStages.FragmentShader);
            }

            if (!MsaaActive)
            {
                Func<bool> gameSkyVisible = () => (_gameForwardPass!.ShouldExecute?.Invoke() ?? true)
                    && _skyPipeline is not null
                    && _skyboxMode == SkyboxMode.Procedural;
                RenderGraphPass gameSkyPass = _graph.AddGraphicsPassBefore(_rtGameGiPass ?? gameTemporalPass ?? _graph.Passes.Single(pass => pass.Name == "GameTransparencyCopy"), "GameProceduralSky",
                    (commandBuffer, _) => ExecuteSkyPass(commandBuffer, _gameRenderExtent, gameView: true));
                gameSkyPass.ShouldExecute = gameSkyVisible;
                _graph.WritesColor(gameSkyPass, _gameHdrTarget!, clear: false);
                _graph.ReadsDepth(gameSkyPass, _gameDepth!);
            }

            AddCloudPasses(_rtGameGiPass ?? gameTemporalPass ?? _graph.Passes.Single(pass => pass.Name == "GameTransparencyCopy"),
                _gameForwardPass, _gameHdrTarget!, _gameDepth!, gameView: true);

            _gameForwardPass.ShouldExecute = () => GameViewVisible && _gameCameraPresent;
            if (TaaActive && gameTemporalPass is not null)
                gameTemporalPass.ShouldExecute = _gameForwardPass.ShouldExecute;
            if (_gameSsgiPass is not null)
                _gameSsgiPass.ShouldExecute = _gameForwardPass.ShouldExecute;
            if (_gameGiTemporalPass is not null && !_lastGiViaRt)
                _gameGiTemporalPass.ShouldExecute = _gameForwardPass.ShouldExecute;
            if (_gameGiCompositePass is not null)
                _gameGiCompositePass.ShouldExecute = _gameForwardPass.ShouldExecute;
            if (gameBloomPass is not null)
                gameBloomPass.ShouldExecute = _gameForwardPass.ShouldExecute;
            _gameTonemapPass.ShouldExecute = () => GameViewVisible;

            bool gameAfterPost = HasPostProcessStage(PostProcessStage.AfterPostProcess);
            bool gameAfterUi = HasPostProcessStage(PostProcessStage.AfterUI);
            bool gamePostFx = gameAfterPost || gameAfterUi;
            RenderGraphResource gameLdr = gameToneOutput;
            if (PostAaActive)
            {
                RenderGraphResource gameAaTarget = gamePostFx ? DeclareIntermediate("GamePostAa", _gameTarget!) : _gameTarget!;
                AddPostAntialiasing(_gameTonemapPass, gameToneOutput, gameAaTarget, gameView: true);
                gameLdr = gameAaTarget;
            }
            RenderGraphResource gameStageTarget = gamePostFx ? DeclareIntermediate("GameAfterPostFx", _gameTarget!) : _gameTarget!;
            RenderGraphResource gameAfterPostResult = AddPostProcessStage(_gameTonemapPass, gameLdr, gameStageTarget, PostProcessStage.AfterPostProcess, gameView: true, _gameDepth!, _gameMotionTarget!);
            if (!ReferenceEquals(gameAfterPostResult, gameStageTarget))
                AddPostProcessCopy(_gameTonemapPass, gameAfterPostResult, gameStageTarget);
            AddUiPasses(_gameTonemapPass, gameStageTarget);
            RenderGraphResource gameResult = AddPostProcessStage(_gameTonemapPass, gameStageTarget, _gameTarget!, PostProcessStage.AfterUI, gameView: true, _gameDepth!, _gameMotionTarget!);
            if (!ReferenceEquals(gameResult, _gameTarget!))
                AddPostProcessCopy(_gameTonemapPass, gameResult, _gameTarget!);

            if (!_gameTemporalPlan.Enabled)
            {
                bool gameParticleTaa = TaaActive && gameTemporalPass is not null;
                RenderGraphPass gameParticlePass = gameParticleTaa
                    ? _graph.AddGraphicsPassBefore(gameTemporalPass!, "GameParticles",
                        (commandBuffer, graph) => ExecuteParticlePass(commandBuffer, graph, gameView: true))
                    : _graph.AddGraphicsPassBefore(_gameTonemapPass!, "GameParticles",
                        (commandBuffer, graph) => ExecuteParticlePass(commandBuffer, graph, gameView: true));
                _graph.WritesColor(gameParticlePass, gameParticleTaa ? gameParticleTarget : gameColor, clear: false);
                _graph.ReadsShader(gameParticlePass, _gameDepth!, PipelineStages.FragmentShader);
                DeclareClusterLightReads(gameParticlePass, gameView: true);
                gameParticlePass.ShouldExecute = () => _gameParticleDraws.Count > 0 && (_gameForwardPass!.ShouldExecute?.Invoke() ?? true);
                if (gameParticleTaa)
                {
                    RenderGraphPass gameParticleMotionPass = _graph.AddGraphicsPassBefore(gameTemporalPass!, "GameParticleMotion",
                        (commandBuffer, graph) => ExecuteParticleMotionPass(commandBuffer, graph, gameView: true));
                    _graph.WritesColor(gameParticleMotionPass, _gameMotionTarget!, clear: false);
                    _graph.ReadsShader(gameParticleMotionPass, _gameDepth!, PipelineStages.FragmentShader);
                    gameParticleMotionPass.ShouldExecute = gameParticlePass.ShouldExecute;
                }
            }

            AddSceneHandlePass();
            RenderGraphPass overlayPass = _graph.AddGraphicsPass("EditorOverlay", (commandBuffer, _) =>
            {
                if (!_skipOverlayThisFrame)
                    OverlayRender?.Invoke(commandBuffer);
            });
            _graph.WritesColor(overlayPass, _tonemapTarget!, clear: true, EditorBackground);
            _graph.ReadsShader(overlayPass, _viewTarget!, PipelineStages.FragmentShader);
            _graph.ReadsShader(overlayPass, _gameTarget!, PipelineStages.FragmentShader);
        }

        if (!_sceneTemporalPlan.Enabled)
        {
            bool sceneParticleTaa = TaaActive && temporalPass is not null;
            RenderGraphPass sceneParticlePass = sceneParticleTaa
                ? _graph.AddGraphicsPassBefore(temporalPass!, "SceneParticles",
                    (commandBuffer, graph) => ExecuteParticlePass(commandBuffer, graph, gameView: false))
                : _graph.AddGraphicsPassBefore(_tonemapPass!, "SceneParticles",
                    (commandBuffer, graph) => ExecuteParticlePass(commandBuffer, graph, gameView: false));
            _graph.WritesColor(sceneParticlePass, sceneParticleTaa ? sceneParticleTarget : sceneColor, clear: false);
            _graph.ReadsShader(sceneParticlePass, _mainDepth!, PipelineStages.FragmentShader);
            DeclareClusterLightReads(sceneParticlePass, gameView: false);
            sceneParticlePass.ShouldExecute = () => _sceneParticleDraws.Count > 0 && (_forwardPass!.ShouldExecute?.Invoke() ?? true);
            if (sceneParticleTaa)
            {
                RenderGraphPass sceneParticleMotionPass = _graph.AddGraphicsPassBefore(temporalPass!, "SceneParticleMotion",
                    (commandBuffer, graph) => ExecuteParticleMotionPass(commandBuffer, graph, gameView: false));
                _graph.WritesColor(sceneParticleMotionPass, _motionTarget!, clear: false);
                _graph.ReadsShader(sceneParticleMotionPass, _mainDepth!, PipelineStages.FragmentShader);
                sceneParticleMotionPass.ShouldExecute = sceneParticlePass.ShouldExecute;
            }
        }

        RenderGraphResource copySource = _viewTarget is not null ? _tonemapTarget! : tonemapOutput;
        RenderGraphPass presentPass = _graph.AddTransferPass("PresentCopy", (commandBuffer, graph) =>
        {
            commandBuffer.CopyImage(
                graph.GetTexture(ActiveFrameGeneration == FrameGenerationMode.Fsr && fsrHudless is not null ? fsrHudless : copySource),
                ImageLayout.TransferSrcOptimal,
                graph.GetTexture(_swapchainTarget!),
                ImageLayout.TransferDstOptimal);
        });
        shadowPass.ShouldExecute = () => (!_editorMode || SceneViewVisible) && ShouldRenderShadowAtlas(_currentShadowData, gameView: false);
        _forwardPass.ShouldExecute = () => !_editorMode || SceneViewVisible;
        if (TaaActive && temporalPass is not null)
            temporalPass.ShouldExecute = _forwardPass.ShouldExecute;
        if (_ssgiPass is not null)
            _ssgiPass.ShouldExecute = _forwardPass.ShouldExecute;
        if (_giTemporalPass is not null && !_lastGiViaRt)
            _giTemporalPass.ShouldExecute = _forwardPass.ShouldExecute;
        if (_giCompositePass is not null)
            _giCompositePass.ShouldExecute = _forwardPass.ShouldExecute;
        if (bloomPass is not null)
            bloomPass.ShouldExecute = _forwardPass.ShouldExecute;
        _tonemapPass.ShouldExecute = _forwardPass.ShouldExecute;
        _graph.ReadsTransfer(presentPass, copySource);
        if (fsrHudless is not null)
            _graph.ReadsTransfer(presentPass, fsrHudless);
        if (prepareGeneration is not null)
            _graph.DependsOn(presentPass, prepareGeneration);
        _graph.WritesTransfer(presentPass, _swapchainTarget!);
    }

    private readonly List<(Mesh Mesh, Matrix4x4 Model)> _shadowDrawScratch = [];

    private void ExecuteShadowPass(ICommandBuffer commandBuffer, ShadowData shadow, bool gameView)
    {
        if (shadow.LightIndex < 0 || shadow.LightDirectionAndStrength.W <= 0f)
            return;
        _shadowDrawScratch.Clear();
        if (UseRasterShadows(gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame))
        {
            foreach (RenderItem item in AllSceneItems())
            {
                if (item.RenderingMode.CastsShadows() && !IsTransparentMaterial(item.Material))
                    _shadowDrawScratch.Add((ProxyMeshOf(item), item.ModelMatrix));
            }
        }
        for (int cascade = 0; cascade < CascadedShadows.CascadeCount; cascade++)
        {
            Rect tile = CascadedShadows.Tile(cascade, ShadowMapSize);
            commandBuffer.SetViewport(new Viewport(tile.X, tile.Y, tile.Width, tile.Height, 0f, 1f));
            commandBuffer.SetScissor(tile);
            if (_shadowDrawScratch.Count > 0)
                commandBuffer.BindGraphicsPipeline(_shadowPipeline!);
            Matrix4x4 lightViewProjection = shadow.LightViewProjections[cascade];
            foreach ((Mesh shadowMesh, Matrix4x4 model) in _shadowDrawScratch)
            {
                Matrix4x4 matrix = lightViewProjection * model;
                if (!FrustumCulling.IsVisible(shadowMesh.BoundsMin, shadowMesh.BoundsMax, matrix))
                {
                    CulledObjects++;
                    continue;
                }
                DrawnObjects++;
                ShadowDrawnObjects++;
                ShadowDrawnTriangleCount += shadowMesh.TriangleCount;
                ShadowModelConstants constants = new() { ModelViewProjection = matrix };
                commandBuffer.PushConstants(StructuredSpan(in constants), _shadowPushStages);
                shadowMesh.Draw(commandBuffer);
            }
            DrawParticleShadows(commandBuffer, shadow, cascade, gameView);
        }
        _shadowDrawScratch.Clear();
    }


    private void ExecuteForwardPass(ICommandBuffer commandBuffer, Size2D extent) =>
        ExecuteForwardPass(commandBuffer, extent, _cameraAllocation);

    private void ExecuteForwardPass(ICommandBuffer commandBuffer, Size2D extent, FrameAllocation cameraAllocation, bool transparent = false)
    {
        bool gameView = cameraAllocation == _gameCameraAllocation;
        bool rtActive = _lastRtMasterEnabled;
        bool ssgiActive = _ssgiActive && !transparent && _pbrSsgiProgram is not null;
        IGraphicsPipeline pipeline = transparent
            ? (rtActive ? _pbrRtTransparentPipeline! : _pbrTransparentPipeline!)
            : MsaaActive
                ? ssgiActive
                    ? (rtActive ? _msaaRtSsgiPipeline! : _msaaSsgiPipeline!)
                    : (rtActive ? _msaaRtForwardPipeline! : _msaaForwardPipeline!)
                : ssgiActive
                    ? (rtActive ? _pbrRtSsgiPipeline! : _pbrSsgiPipeline!)
                    : (rtActive ? _pbrRtPipeline! : _pbrPipeline!);
        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));

        FrameAllocation shadowAllocation = gameView ? _gameShadowAllocation : _shadowAllocation;
        RenderGraphResource shadowDepth = gameView ? _gameShadowDepth! : _shadowDepth!;
        IShaderProgram program = (transparent
            ? (rtActive ? _pbrRtTransparentProgram : _pbrTransparentProgram)
            : ssgiActive ? (rtActive ? _pbrRtSsgiProgram : _pbrSsgiProgram)
            : (rtActive ? _pbrRtProgram : _pbrProgram))!;
        IDescriptorSet frameSet = program.CreateDescriptorSet(0);
        frameSet.WriteUniformBuffer(0, _uniformRing!.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
        frameSet.WriteUniformBuffer(1, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        frameSet.WriteTexture(2, _graph!.GetTexture(shadowDepth));
        frameSet.WriteSampler(3, _shadowCompareSampler!);
        BindClusteredLighting(frameSet, gameView, 4, 11, 12);
        frameSet.WriteTexture(5, _iblResources!.Irradiance);
        frameSet.WriteTexture(6, _iblResources.PrefilteredSpecular);
        frameSet.WriteTexture(7, _iblResources.BrdfLut);
        frameSet.WriteSampler(8, _iblResources.Sampler);
        if (rtActive)
        {
            frameSet.WriteTexture(9, _graph.GetTexture(gameView ? _gameRtResolvedVisibility! : _rtResolvedVisibility!));
            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
            frameSet.WriteUniformBuffer(10, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
        }
        _frameSets[_activeFrameSlot].Add(frameSet);
        commandBuffer.BindDescriptorSet(frameSet, 0);
        Dictionary<IShaderProgram, IDescriptorSet> terrainFrameSets = [];
        IShaderProgram? boundTerrainProgram = null;
        IDescriptorSet? virtualGeometryFrameSet = CreateVirtualGeometryFrameSet(gameView, cameraAllocation,
            shadowAllocation, shadowDepth);

        Dictionary<RenderItem, Matrix4x4> previousModels = gameView ? _gamePreviousModels : _scenePreviousModels;
        IReadOnlyList<RayTracingDrawItem> preparedDrawItems = gameView ? _gamePreparedDrawItems : _scenePreparedDrawItems;
        if (!transparent) PrepareMeshBatches(gameView, preparedDrawItems);
        List<(RayTracingDrawItem Draw, float Depth)> transparentItems = _transparentItems;
        transparentItems.Clear();
        bool geometryPipelineBound = false;
        Vector3 sortOrigin = gameView ? _gameSkyCameraPosition : _sceneSkyCameraPosition;
        Vector3 sortForward = (gameView || !_editorMode ? Camera : EditorCamera).Forward;
        foreach (RayTracingDrawItem preparedDraw in preparedDrawItems)
        {
            RenderItem renderItem = preparedDraw.Item;
            Mesh drawMesh = preparedDraw.Mesh;
            if (transparent ? !IsTransparentMaterial(renderItem.Material) : !RendersOpaqueCoverage(renderItem.Material))
                continue;
            DrawnObjects++;
            bool hasVirtualGeometryDraw = VirtualGeometryDrawsFor(gameView, renderItem, out VirtualGeometryDraw virtualGeometry);
            bool virtualGeometryDraw = hasVirtualGeometryDraw && virtualGeometryFrameSet is not null;
            long drawnTriangles = virtualGeometryDraw ? 0 : drawMesh.TriangleCount;
            if (_editorMode && cameraAllocation != _gameCameraAllocation)
            {
                SceneDrawnObjects++;
                SceneDrawnTriangleCount += drawnTriangles;
            }
            else
            {
                GameDrawnObjects++;
                GameDrawnTriangleCount += drawnTriangles;
            }
            if (transparent)
            {
                Vector3 center = Vector3.TransformPoint((drawMesh.BoundsMin + drawMesh.BoundsMax) * 0.5f, renderItem.ModelMatrix);
                transparentItems.Add((preparedDraw, Vector3.Dot(center - sortOrigin, sortForward)));
                continue;
            }
            if (renderItem.Material.ParamsDirty)
            {
                MaterialData materialData = renderItem.Material.ToData();
                _device!.UploadBufferData(renderItem.Material.ParamsBuffer, StructuredSpan(in materialData));
                renderItem.Material.ParamsDirty = false;
            }
            if (!transparent && TryDrawMeshBatch(commandBuffer, renderItem, drawMesh, gameView, rtActive, ssgiActive,
                cameraAllocation, shadowAllocation, shadowDepth, previousModels))
            {
                commandBuffer.BindGraphicsPipeline(pipeline);
                commandBuffer.BindDescriptorSet(frameSet, 0);
                boundTerrainProgram = null;
                geometryPipelineBound = false;
                continue;
            }
            if (!transparent && _terrainMaterialItems.TryGetValue(renderItem, out TerrainMaterialResources? terrainResources))
            {
                TerrainMaterialPipeline terrainPipeline = GetTerrainMaterialPipeline(terrainResources.Textures.Length, rtActive, ssgiActive,
                    MsaaActive ? ActiveMsaaSamples : 1u);
                if (!ReferenceEquals(boundTerrainProgram, terrainPipeline.Program))
                {
                    commandBuffer.BindGraphicsPipeline(terrainPipeline.Pipeline);
                    if (!terrainFrameSets.TryGetValue(terrainPipeline.Program, out IDescriptorSet? terrainFrame))
                    {
                        terrainFrame = terrainPipeline.Program.CreateDescriptorSet(0);
                        terrainFrame.WriteUniformBuffer(0, _uniformRing!.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
                        terrainFrame.WriteUniformBuffer(1, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
                        terrainFrame.WriteTexture(2, _graph!.GetTexture(shadowDepth));
                        terrainFrame.WriteSampler(3, _shadowCompareSampler!);
                        BindClusteredLighting(terrainFrame, gameView, 4, 11, 12);
                        terrainFrame.WriteTexture(5, _iblResources!.Irradiance);
                        terrainFrame.WriteTexture(6, _iblResources.PrefilteredSpecular);
                        terrainFrame.WriteTexture(7, _iblResources.BrdfLut);
                        terrainFrame.WriteSampler(8, _iblResources.Sampler);
                        if (rtActive)
                        {
                            terrainFrame.WriteTexture(9, _graph.GetTexture(gameView ? _gameRtResolvedVisibility! : _rtResolvedVisibility!));
                            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
                            terrainFrame.WriteUniformBuffer(10, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
                        }
                        terrainFrameSets.Add(terrainPipeline.Program, terrainFrame);
                        _frameSets[_activeFrameSlot].Add(terrainFrame);
                    }
                    commandBuffer.BindDescriptorSet(terrainFrame, 0);
                    boundTerrainProgram = terrainPipeline.Program;
                    geometryPipelineBound = false;
                }
                commandBuffer.BindDescriptorSet(GetTerrainParameterSet(terrainResources, terrainPipeline.Program, renderItem.Material.ParamsBuffer), 1);
                commandBuffer.BindDescriptorSet(GetTerrainMaterialSet(terrainResources, terrainPipeline.Program), 2);
                Matrix4x4 terrainModel = renderItem.ModelMatrix;
                Matrix4x4 terrainPrevious = previousModels.TryGetValue(renderItem, out Matrix4x4 previousTerrainModel) ? previousTerrainModel : terrainModel;
                ModelConstants terrainModelConstants = ModelConstants.FromModel(terrainModel, terrainPrevious);
                commandBuffer.PushConstants(StructuredSpan(in terrainModelConstants), _pbrPushStages);
                BindTerrainDetail(commandBuffer, terrainPipeline.Program, preparedDraw);
                drawMesh.Draw(commandBuffer);
                (gameView ? _gameDrawnItems : _sceneDrawnItems).Add(renderItem);
                continue;
            }
            if (boundTerrainProgram is not null)
            {
                commandBuffer.BindGraphicsPipeline(pipeline);
                commandBuffer.BindDescriptorSet(frameSet, 0);
                boundTerrainProgram = null;
            }
            if (virtualGeometryDraw && !geometryPipelineBound)
            {
                commandBuffer.BindGraphicsPipeline(VirtualGeometryPipeline!);
                geometryPipelineBound = true;
            }
            else if (!virtualGeometryDraw && geometryPipelineBound)
            {
                commandBuffer.BindGraphicsPipeline(pipeline);
                commandBuffer.BindDescriptorSet(frameSet, 0);
                geometryPipelineBound = false;
            }
            Matrix4x4 model = renderItem.ModelMatrix;
            Matrix4x4 previousModel = previousModels.TryGetValue(renderItem, out Matrix4x4 previous) ? previous : model;
            ModelConstants constants = ModelConstants.FromModel(model, previousModel);
            if (virtualGeometryDraw)
            {
                commandBuffer.PushConstants(StructuredSpan(in constants), _vgPushStages);
                DrawVirtualizedGeometry(commandBuffer, virtualGeometry, virtualGeometryFrameSet!);
                AddVirtualGeometryTriangles(gameView, virtualGeometry.SelectedTriangles);
                (gameView ? _gameDrawnItems : _sceneDrawnItems).Add(renderItem);
                continue;
            }
            commandBuffer.BindDescriptorSet(GetMaterialSet(renderItem.Material, program, virtualGeometry: false), 1);
            commandBuffer.PushConstants(StructuredSpan(in constants), _pbrPushStages);
            if (!DrawWithOcclusion(commandBuffer, renderItem, drawMesh, gameView))
                drawMesh.Draw(commandBuffer);
            (gameView ? _gameDrawnItems : _sceneDrawnItems).Add(renderItem);
        }
        if (transparentItems.Count > 0)
        {
            transparentItems.Sort((a, b) => b.Depth.CompareTo(a.Depth));
            commandBuffer.BindGraphicsPipeline(rtActive ? _pbrRtTransparentPipeline! : _pbrTransparentPipeline!);
            commandBuffer.BindDescriptorSet(frameSet, 0);
            foreach ((RayTracingDrawItem preparedDraw, _) in transparentItems)
            {
                RenderItem renderItem = preparedDraw.Item;
                if (renderItem.Material.ParamsDirty)
                {
                    MaterialData materialData = renderItem.Material.ToData();
                    _device!.UploadBufferData(renderItem.Material.ParamsBuffer, StructuredSpan(in materialData));
                    renderItem.Material.ParamsDirty = false;
                }
                Material material = renderItem.Material;
                IDescriptorSet materialSet = rtActive
                    ? material.RtTransparentSet ??= CreateTransparentMaterialSet(_pbrRtTransparentProgram!, material)
                    : material.TransparentSet ??= CreateTransparentMaterialSet(_pbrTransparentProgram!, material);
                commandBuffer.BindDescriptorSet(materialSet, 1);
                Matrix4x4 model = renderItem.ModelMatrix;
                Matrix4x4 previousModel = previousModels.TryGetValue(renderItem, out Matrix4x4 previous) ? previous : model;
                ModelConstants constants = ModelConstants.FromModel(model, previousModel);
                commandBuffer.PushConstants(StructuredSpan(in constants), _pbrPushStages);
                preparedDraw.Mesh.Draw(commandBuffer);
                (gameView ? _gameDrawnItems : _sceneDrawnItems).Add(renderItem);
            }
        }
        if (!transparent)
            DrawTerrainFoliage(commandBuffer, gameView, rtActive, ssgiActive, cameraAllocation, shadowAllocation, shadowDepth);
    }

    private IDescriptorSet CreateTransparentMaterialSet(IShaderProgram program, Material material)
    {
        IDescriptorSet set = program.CreateDescriptorSet(1);
        set.WriteUniformBuffer(0, material.ParamsBuffer);
        set.WriteSampler(6, _linearSampler!);
        WriteMaterialTextures(set, material.ResolveTextures(_defaultMaterialTextures!));
        return set;
    }

    private IDescriptorSet GetMaterialSet(Material material, IShaderProgram program, bool virtualGeometry)
    {
        if (virtualGeometry)
        {
            if (ReferenceEquals(program, _pbrRtSsgiVgProgram))
                return material.RtSsgiVgSet ??= CreateVirtualGeometryMaterialSet(program, material);
            if (ReferenceEquals(program, _pbrSsgiVgProgram))
                return material.SsgiVgSet ??= CreateVirtualGeometryMaterialSet(program, material);
            if (ReferenceEquals(program, _pbrRtVgProgram))
                return material.RtVgSet ??= CreateVirtualGeometryMaterialSet(program, material);
            return material.VgSet ??= CreateVirtualGeometryMaterialSet(program, material);
        }
        if (ReferenceEquals(program, _pbrRtSsgiProgram))
            return material.RtSsgiSet ??= CreateMaterialSet(program, material);
        if (ReferenceEquals(program, _pbrSsgiProgram))
            return material.SsgiSet ??= CreateMaterialSet(program, material);
        if (ReferenceEquals(program, _pbrRtProgram))
            return material.RtSet ??= CreateMaterialSet(program, material);
        return material.Set ??= CreateMaterialSet(program, material);
    }

    private IDescriptorSet CreateMaterialSet(IShaderProgram program, Material material)
    {
        IDescriptorSet set = program.CreateDescriptorSet(1);
        set.WriteUniformBuffer(0, material.ParamsBuffer);
        set.WriteSampler(6, _linearSampler!);
        WriteMaterialTextures(set, material.ResolveTextures(_defaultMaterialTextures!));
        return set;
    }

    private static void WriteVirtualGeometryMaterialTextures(IDescriptorSet set, MaterialTextureSet textures)
    {
        WriteMaterialTextures(set, textures);
        set.WriteTexture(8, textures[MaterialTextureSlot.Height]);
    }

    private static void WriteMaterialTextures(IDescriptorSet set, MaterialTextureSet textures)
    {
        set.WriteTexture(1, textures.Albedo);
        set.WriteTexture(2, textures.Metallic);
        set.WriteTexture(3, textures.Roughness);
        set.WriteTexture(4, textures.Normal);
        set.WriteTexture(5, textures.AmbientOcclusion);
        set.WriteTexture(7, textures[MaterialTextureSlot.Emission]);
    }

    private RenderGraphResource AddTransparentPass(bool gameView, RenderGraphResource color, RenderGraphPass before) =>
        AddConditionalTransparentPass(gameView, color, before, null, string.Empty);

    private RenderGraphResource AddConditionalTransparentPass(bool gameView, RenderGraphResource color, RenderGraphPass before,
        Func<bool>? visible, string variant)
    {
        RenderGraphPass forward = gameView ? _gameForwardPass! : _forwardPass!;
        string prefix = (gameView ? "Game" : "Scene") + variant;
        RenderGraphResource target = _graph!.DeclareTransientTexture($"{prefix}TransparentColor", color.Description);
        RenderGraphPass copy = _graph.AddTransferPassBefore(before, $"{prefix}TransparencyCopy", (commandBuffer, graph) =>
            commandBuffer.CopyImage(graph.GetTexture(color), ImageLayout.TransferSrcOptimal, graph.GetTexture(target), ImageLayout.TransferDstOptimal));
        _graph.ReadsTransfer(copy, color);
        _graph.WritesTransfer(copy, target);
        RenderGraphPass pass = _graph.AddGraphicsPassBefore(before, $"{prefix}Transparent",
            (commandBuffer, _) => ExecuteForwardPass(commandBuffer, color.Description.Extent,
                gameView ? _gameCameraAllocation : _cameraAllocation, transparent: true));
        _graph.WritesColor(pass, target, clear: false);
        DeclareClusterLightReads(pass, gameView);
        _graph.ReadsDepth(pass, (gameView ? _gameDepth : _mainDepth)!);
        _graph.ReadsShader(pass, (gameView ? _gameShadowDepth : _shadowDepth)!, PipelineStages.FragmentShader);
        if (_lastRtMasterEnabled)
            _graph.ReadsShader(pass, (gameView ? _gameRtResolvedVisibility : _rtResolvedVisibility)!, PipelineStages.FragmentShader);
        copy.ShouldExecute = visible ?? (() => forward.ShouldExecute?.Invoke() ?? true);
        pass.ShouldExecute = () => copy.ShouldExecute()
            && (gameView ? _gamePreparedDrawItems : _scenePreparedDrawItems).Any(draw => IsTransparentMaterial(draw.Item.Material));
        AddSpritePass(gameView, target, before, copy.ShouldExecute);
        AddWorldUiPass(gameView, target, before, copy.ShouldExecute);
        return target;
    }

    private Mesh ProxyMeshOf(RenderItem item) =>
        item.Mesh.HasVirtualizedGeometry && ClusterProxyResolver?.Invoke(item.Mesh) is { } proxy
            ? proxy
            : item.Mesh;

    private static bool RendersOpaqueCoverage(Material material) =>
        !IsTransparentMaterial(material) || material.Opacity >= 0.999f;

    private static bool IsTransparentMaterial(Material material) =>
        material is not null && (material.Transparent || material.Opacity < 0.999f);

    private void PrepareRayTracingView(
        RayTracingScene? scene,
        RayTracingFrameSlotReadiness? readiness,
        IReadOnlyList<RayTracingDrawItem> drawItems,
        bool gameView)
    {
        if (scene is null || readiness is null)
            return;
        if (drawItems.Any(draw => draw.Mesh.RayTracingVertices is null || draw.Mesh.RayTracingIndices is null))
        {
            RtTraceSkipCount++;
            return;
        }

        RayTracingScene.FrameResources frame = scene.GetFrame(_activeFrameSlot);
        IAccelerationStructure? previousTopLevel = frame.TopLevel;
        scene.GeometryBuildBudgetMs = SceneWarmup && !gameView
            ? MathF.Max(12f, VirtualizedGeometry.BuildBudgetMs)
            : VirtualizedGeometry.BuildBudgetMs;
        scene.Prepare(_activeFrameSlot, drawItems, prepareMaterials: RayTracingReflectionsEnabled || _lastRtGiActive);
        if (scene.PendingGeometryBuilds > 0)
            return;
        if (!ReferenceEquals(previousTopLevel, frame.TopLevel))
            readiness.Invalidate(_activeFrameSlot);

        RenderGraphPass? tracePass = gameView ? _rtGameTracePass : _rtSceneTracePass;
        if (tracePass is null)
            return;
        RenderGraphPass? reflectionTracePass = gameView ? _rtGameReflectionTracePass : _rtSceneReflectionTracePass;
        RenderGraphPass? giPass = gameView ? _rtGameGiPass : _rtSceneGiPass;
        RenderGraphPass? aoPass = gameView ? _rtGameAoPass : _rtSceneAoPass;
        RayTracingBuildGraphSlot buildSlot = EnsureRayTracingBuildGraphSlot(scene, readiness, _activeFrameSlot, tracePass, reflectionTracePass, giPass, aoPass);
        buildSlot.Enabled = true;
        bool canTrace = readiness.CanTrace(_activeFrameSlot, frame.TopLevel);
        if (!canTrace && _lastRtMasterEnabled)
            RtTraceSkipCount++;
        if (ReferenceEquals(scene, _sceneRayTracingScene))
            _sceneRtCanTraceThisFrame = canTrace;
        else if (ReferenceEquals(scene, _gameRayTracingScene))
            _gameRtCanTraceThisFrame = canTrace;
    }

    private void AddRtShadowChain(bool gameView, Size2D extent, RenderGraphPass forward)
    {
        RenderGraphResource normalRoughness = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource visibility = (gameView ? _gameRtVisibility : _rtVisibility)!;
        RenderGraphResource validity = (gameView ? _gameRtVisibilityValidity : _rtVisibilityValidity)!;
        string prefix = gameView ? "Game" : "Scene";
        Func<bool> forwardVisible = () => forward.ShouldExecute?.Invoke() ?? true;
        Func<bool> rtFeaturesActive = () => forwardVisible() && _lastRtMasterEnabled
            && (AmbientOcclusionMode == AmbientOcclusionMode.RayTraced || RayTracingReflectionsEnabled || _lastRtGiActive
                || (ShadowMode == ShadowMode.RayTraced && RtShadowLightActive(gameView ? _currentGameShadowData : _currentShadowData)));
        Func<bool> traceReady = () => rtFeaturesActive() && (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame);

        RenderGraphPass prepass = _graph!.AddGraphicsPassBefore(forward, $"Rt{prefix}Prepass", (commandBuffer, _) => ExecuteRtPrepassPass(commandBuffer, extent, gameView));
        _graph.WritesColor(prepass, normalRoughness, clear: true, Vector4.Zero);
        _graph.WritesColor(prepass, (gameView ? _gameRtMotion : _rtMotion)!, clear: true, Vector4.Zero);
        if ((gameView ? _gameRtGiSurface : _rtGiSurface) is { } giSurface)
            _graph.WritesColor(prepass, giSurface, clear: true);
        _graph.WritesDepth(prepass, depth, clear: true, 1f);
        prepass.ShouldExecute = rtFeaturesActive;

        RenderGraphPass trace = _graph.AddRayTracingPassBefore(forward, $"Rt{prefix}Trace", (commandBuffer, graph) => ExecuteRtTracePass(commandBuffer, graph, gameView));
        _graph.ReadsSampled(trace, depth);
        _graph.ReadsSampled(trace, normalRoughness);
        _graph.ReadsSampled(trace, (gameView ? _gameShadowDepth : _shadowDepth)!, PipelineStages.RayTracingShader);
        _graph.ReadsShaderBindingTable(trace, _rtSbt!);
        _graph.WritesStorage(trace, visibility);
        _graph.WritesStorage(trace, validity);
        trace.ShouldExecute = () => traceReady() && ShadowMode == ShadowMode.RayTraced && RtShadowLightActive(gameView ? _currentGameShadowData : _currentShadowData);
        RenderGraphResource resolvedVisibility = AddRtDenoiseChain(gameView, 0, visibility, trace, forward, out _);
        if (gameView)
            _gameRtResolvedVisibility = resolvedVisibility;
        else
            _rtResolvedVisibility = resolvedVisibility;
        _graph.ReadsShader(forward, resolvedVisibility);

        if (gameView)
        {
            _rtGamePrepassPass = prepass;
            _rtGameTracePass = trace;
        }
        else
        {
            _rtScenePrepassPass = prepass;
            _rtSceneTracePass = trace;
        }
    }

    private bool RtShadowLightActive(ShadowData shadow) =>
        (shadow.LightIndex >= 0 && shadow.LightDirectionAndStrength.W > 0f) || _rtPointLightIndex >= 0;

    private RenderGraphPass AddRtGiTrace(bool gameView, RenderGraphPass before, Func<bool> visible)
    {
        string name = gameView ? "RtGameGi" : "RtSceneGi";
        RenderGraphResource gi = (gameView ? _gameGiTarget : _giTarget)!;
        RenderGraphResource validity = (gameView ? _gameRtGiValidity : _rtGiValidity)!;
        RenderGraphPass trace = _graph!.AddRayTracingPassBefore(before, name, (commandBuffer, graph) => ExecuteRtGiPass(commandBuffer, graph, gameView));
        trace.ShouldExecute = () => visible() && _rtGiPipeline is not null && _lastRtGiActive
            && (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame);
        if (gameView)
            _rtGameGiPass = trace;
        else
            _rtSceneGiPass = trace;
        RenderGraphPass clear = _graph.AddGraphicsPassBefore(trace, name + "Clear", (_, _) => { });
        _graph.WritesColor(clear, gi, clear: true, Vector4.Zero);
        _graph.WritesColor(clear, validity, clear: true, Vector4.Zero);
        clear.ShouldExecute = trace.ShouldExecute;
        _graph.ReadsStorage(trace, _clusterLightInput!, PipelineStages.RayTracingShader);
        _graph.ReadsSampled(trace, (gameView ? _gameRtGiSurface : _rtGiSurface)!);
        _graph.ReadsSampled(trace, (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!);
        _graph.ReadsShaderBindingTable(trace, _rtGiSbtResource!);
        _graph.WritesStorage(trace, gi);
        _graph.WritesStorage(trace, validity);
        return trace;
    }

    private RenderGraphPass AddRtReflectionTrace(bool gameView, RenderGraphPass insertBefore)
    {
        RenderGraphPass forward = (gameView ? _gameForwardPass : _forwardPass)!;
        RenderGraphPass trace = _graph!.AddRayTracingPassBefore(insertBefore, gameView ? "RtGameReflections" : "RtSceneReflections",
            (commandBuffer, graph) => ExecuteRtReflectionTracePass(commandBuffer, graph, gameView));
        trace.ShouldExecute = () => (forward.ShouldExecute?.Invoke() ?? true) && _lastRtMasterEnabled && RayTracingReflectionsEnabled
            && _rtReflectionPipeline is not null && (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame);
        if (gameView)
            _rtGameReflectionTracePass = trace;
        else
            _rtSceneReflectionTracePass = trace;
        _graph.ReadsSampled(trace, (gameView ? _gameRtDepth : _rtDepth)!);
        _graph.ReadsSampled(trace, (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!);
        _graph.ReadsSampled(trace, (gameView ? _gameRtSpecularResponse : _rtSpecularResponse)!);
        _graph.ReadsStorage(trace, _clusterLightInput!, PipelineStages.RayTracingShader);
        _graph.ReadsShaderBindingTable(trace, _rtReflectionSbtResource!);
        _graph.WritesStorage(trace, (gameView ? _gameRtRawReflection : _rtRawReflection)!);
        _graph.WritesStorage(trace, (gameView ? _gameRtReflectionValidity : _rtReflectionValidity)!);
        return trace;
    }

    private void AddRtReflectionChain(bool gameView, RenderGraphResource sceneColor, RenderGraphPass insertBefore) =>
        AddConditionalRtReflectionChain(gameView, sceneColor, insertBefore, null, null);

    private void AddConditionalRtReflectionChain(bool gameView, RenderGraphResource sceneColor, RenderGraphPass insertBefore,
        RenderGraphPass? existingTrace, Func<bool>? enabled)
    {
        RenderGraphPass forward = (gameView ? _gameForwardPass : _forwardPass)!;
        RenderGraphResource rawReflection = (gameView ? _gameRtRawReflection : _rtRawReflection)!;
        RenderGraphResource filteredReflection = (gameView ? _gameRtFilteredReflection : _rtFilteredReflection)!;
        RenderGraphResource specular = (gameView ? _gameRtSpecular : _rtSpecular)!;
        RenderGraphResource compositeTarget = (gameView ? _gameRtCompositeTarget : _rtCompositeTarget)!;
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource normalRoughness = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource motion = (gameView ? _gameMotionTarget : _motionTarget) ?? normalRoughness;
        RenderGraphResource validity = (gameView ? _gameRtReflectionValidity : _rtReflectionValidity)!;
        string prefix = gameView ? "Game" : "Scene";
        Func<bool> visible = enabled ?? (() => forward.ShouldExecute?.Invoke() ?? true);
        RenderGraphPass reflectionTrace = existingTrace ?? AddRtReflectionTrace(gameView, insertBefore);
        bool ShouldDenoise() => visible() && (reflectionTrace.ShouldExecute?.Invoke() ?? true);

        RenderGraphPass filter = _graph!.AddComputePassBefore(insertBefore, $"Rt{prefix}ReflectionSpatial", (commandBuffer, graph) =>
            ExecuteRtFilterPass(commandBuffer, graph, rawReflection, filteredReflection, depth, normalRoughness, motion, validity,
                mode: 1u, stepWidth: 1u, validityEnabled: true,
                logicalSourceExtent: RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections),
                logicalDestinationExtent: RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections)));
        foreach (RenderGraphResource resource in new[] { rawReflection, depth, normalRoughness, motion, validity })
            _graph.ReadsSampled(filter, resource);
        _graph.WritesStorage(filter, filteredReflection);
        filter.ShouldExecute = ShouldDenoise;
        RenderGraphResource reflectionHistoryRead = (gameView ? _gameReflectionHistoryRead : _sceneReflectionHistoryRead)!;
        RenderGraphResource reflectionHistoryWrite = (gameView ? _gameReflectionHistoryWrite : _sceneReflectionHistoryWrite)!;
        RenderGraphPass temporal = _graph.AddComputePassBefore(insertBefore, $"Rt{prefix}ReflectionTemporal", (commandBuffer, graph) =>
            ExecuteTemporalPass(commandBuffer, graph, filteredReflection, motion, depth, reflectionHistoryRead, reflectionHistoryWrite,
                gameView ? _gameReflectionHistory : _sceneReflectionHistory, 0.95f, denoiseReflections: true,
                logicalSourceExtent: RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections)));
        foreach (RenderGraphResource resource in new[] { filteredReflection, motion, depth, reflectionHistoryRead })
            _graph.ReadsSampled(temporal, resource);
        _graph.WritesStorage(temporal, reflectionHistoryWrite);
        temporal.ShouldExecute = ShouldDenoise;

        if (gameView)
            _rtGameCompositePass = _graph.AddComputePassBefore(insertBefore, "RtGameComposite", (commandBuffer, graph) =>
                ExecuteRtCompositePass(commandBuffer, graph, sceneColor, reflectionHistoryWrite, specular, rawReflection, compositeTarget, gameView: true));
        else
            _rtSceneCompositePass = _graph.AddComputePassBefore(insertBefore, "RtSceneComposite", (commandBuffer, graph) =>
                ExecuteRtCompositePass(commandBuffer, graph, sceneColor, reflectionHistoryWrite, specular, rawReflection, compositeTarget, gameView: false));
        RenderGraphPass composite = gameView ? _rtGameCompositePass! : _rtSceneCompositePass!;
        _graph.ReadsSampled(composite, sceneColor);
        _graph.ReadsSampled(composite, reflectionHistoryWrite);
        _graph.ReadsSampled(composite, specular);
        _graph.ReadsSampled(composite, rawReflection);
        _graph.WritesStorage(composite, compositeTarget);
        composite.ShouldExecute = visible;
    }

    private RayTracingBuildGraphSlot EnsureRayTracingBuildGraphSlot(
        RayTracingScene scene,
        RayTracingFrameSlotReadiness readiness,
        int frameSlot,
        RenderGraphPass tracePass,
        RenderGraphPass? reflectionTracePass,
        RenderGraphPass? giPass,
        RenderGraphPass? aoPass)
    {
        RayTracingBuildGraphSlot? buildSlot = _rtBuildGraphSlots.FirstOrDefault(item =>
            ReferenceEquals(item.Scene, scene) && item.FrameSlot == frameSlot);
        RayTracingScene.FrameResources frame = scene.GetFrame(frameSlot);
        IBuffer instances = frame.Instances ?? throw new InvalidOperationException("Ray tracing instance buffer was not prepared.");
        IBuffer scratch = frame.Scratch ?? throw new InvalidOperationException("Ray tracing scratch buffer was not prepared.");
        IAccelerationStructure topLevel = frame.TopLevel ?? throw new InvalidOperationException("Ray tracing TLAS was not prepared.");
        RenderGraphMemoryState instanceState = frame.InstancesHostWritten
            ? new(PipelineStages.Host, ResourceAccess.HostWrite)
            : new(PipelineStages.Transfer, ResourceAccess.TransferWrite);
        RenderGraphMemoryState scratchState = new(PipelineStages.AccelerationStructureBuild,
            ResourceAccess.AccelerationStructureRead | ResourceAccess.AccelerationStructureWrite);
        RenderGraphMemoryState topLevelState = new(PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureWrite);

        if (buildSlot is null)
        {
            buildSlot = new RayTracingBuildGraphSlot(scene, readiness, frameSlot)
            {
                Instances = _graph!.ImportBuffer($"RtInstances.{_rtBuildGraphSlots.Count}", instances, instanceState),
                Scratch = _graph.ImportBuffer($"RtScratch.{_rtBuildGraphSlots.Count}", scratch, scratchState),
                TopLevel = _graph.ImportAccelerationStructure($"RtTopLevel.{_rtBuildGraphSlots.Count}", topLevel, topLevelState),
            };
            buildSlot.Pass = _graph.AddAccelerationStructureBuildPassBefore(tracePass, $"RtTopLevelBuild.{_rtBuildGraphSlots.Count}", (commandBuffer, _) =>
            {
                buildSlot.Scene.BuildTopLevel(commandBuffer, buildSlot.FrameSlot);
                buildSlot.Recorded = true;
            });
            buildSlot.DynamicGeometry = _graph.AddComputePassBefore(buildSlot.Pass, $"RtDynamicGeometry.{_rtBuildGraphSlots.Count}", (commandBuffer, _) =>
                ExecuteRtDynamicGeometryPass(commandBuffer, buildSlot.Scene, buildSlot.FrameSlot));
            _graph.DependsOn(buildSlot.DynamicGeometry, _skinningPass!);
            _graph.DependsOn(buildSlot.Pass, buildSlot.DynamicGeometry);
            buildSlot.DynamicGeometry.ShouldExecute = () => buildSlot.Enabled && _activeFrameSlot == buildSlot.FrameSlot;
            _graph.ReadsAccelerationStructureBuildInput(buildSlot.Pass, buildSlot.Instances);
            _graph.UsesAccelerationStructureScratch(buildSlot.Pass, buildSlot.Scratch);
            _graph.WritesAccelerationStructure(buildSlot.Pass, buildSlot.TopLevel);
            _graph.ReadsAccelerationStructure(tracePass, buildSlot.TopLevel);
            if (reflectionTracePass is not null)
                _graph.ReadsAccelerationStructure(reflectionTracePass, buildSlot.TopLevel);
            if (giPass is not null)
                _graph.ReadsAccelerationStructure(giPass, buildSlot.TopLevel);
            if (aoPass is not null)
                _graph.ReadsAccelerationStructure(aoPass, buildSlot.TopLevel);
            buildSlot.Pass.ShouldExecute = () => buildSlot.Enabled && _activeFrameSlot == buildSlot.FrameSlot;
            _rtBuildGraphSlots.Add(buildSlot);
        }
        else
        {
            _graph!.RefreshImportedBufferShape(buildSlot.Instances, instances, instanceState);
            _graph.RefreshImportedBufferShape(buildSlot.Scratch, scratch, scratchState);
            _graph.RefreshImportedAccelerationStructureShape(buildSlot.TopLevel, topLevel, topLevelState);
        }
        return buildSlot;
    }

    private void ExecuteRtPrepassPass(ICommandBuffer commandBuffer, Size2D extent, bool gameView)
    {
        bool giSurface = (gameView ? _gameRtGiSurface : _rtGiSurface) is not null;
        IGraphicsPipeline pipeline = (giSurface ? _rtGiPrepassPipeline : _rtPrepassPipeline)!;
        IGraphicsPipeline vgPipeline = (giSurface ? _rtVgGiPrepassPipeline : _rtVgPrepassPipeline)!;
        IShaderProgram vgProgram = (giSurface ? _rtVgGiPrepassProgram : _rtVgPrepassProgram)!;
        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        FrameAllocation cameraAllocation = gameView ? _gameCameraAllocation : _cameraAllocation;
        IDescriptorSet cameraSet = (giSurface ? _rtGiPrepassProgram : _rtPrepassProgram)!.CreateDescriptorSet(0);
        cameraSet.WriteUniformBuffer(0, _uniformRing!.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
        _frameSets[_activeFrameSlot].Add(cameraSet);
        commandBuffer.BindDescriptorSet(cameraSet, 0);
        IReadOnlyList<RayTracingDrawItem> preparedDrawItems = gameView ? _gamePreparedDrawItems : _scenePreparedDrawItems;
        IDescriptorSet? vgCameraSet = null;
        bool virtualGeometryBound = false;
        IShaderProgram? terrainProgram = null;
        foreach (RayTracingDrawItem preparedDraw in preparedDrawItems)
        {
            RenderItem renderItem = preparedDraw.Item;
            if (IsTransparentMaterial(renderItem.Material))
                continue;
            if (renderItem.Material.ParamsDirty)
            {
                MaterialData materialData = renderItem.Material.ToData();
                _device!.UploadBufferData(renderItem.Material.ParamsBuffer, StructuredSpan(in materialData));
                renderItem.Material.ParamsDirty = false;
            }
            Dictionary<RenderItem, Matrix4x4> models = gameView ? _gamePreviousModels : _scenePreviousModels;
            Matrix4x4 model = renderItem.ModelMatrix;
            Matrix4x4 previous = models.TryGetValue(renderItem, out Matrix4x4 previousModel) ? previousModel : model;
            ModelConstants modelConstants = ModelConstants.FromModel(model, previous);
            if (_terrainMaterialItems.TryGetValue(renderItem, out TerrainMaterialResources? terrainResources))
            {
                TerrainMaterialPipeline terrainPipeline = GetTerrainMaterialPipeline(terrainResources.Textures.Length, false, false, 1, prepass: true, gi: giSurface);
                if (!ReferenceEquals(terrainProgram, terrainPipeline.Program))
                {
                    commandBuffer.BindGraphicsPipeline(terrainPipeline.Pipeline);
                    IDescriptorSet terrainCamera = terrainPipeline.Program.CreateDescriptorSet(0);
                    terrainCamera.WriteUniformBuffer(0, _uniformRing.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
                    _frameSets[_activeFrameSlot].Add(terrainCamera);
                    commandBuffer.BindDescriptorSet(terrainCamera, 0);
                    terrainProgram = terrainPipeline.Program;
                    virtualGeometryBound = false;
                }
                commandBuffer.BindDescriptorSet(GetTerrainParameterSet(terrainResources, terrainPipeline.Program, renderItem.Material.ParamsBuffer), 1);
                commandBuffer.BindDescriptorSet(GetTerrainMaterialSet(terrainResources, terrainPipeline.Program), 2);
                commandBuffer.PushConstants(StructuredSpan(in modelConstants), _rtPrepassPushStages);
                BindTerrainDetail(commandBuffer, terrainPipeline.Program, preparedDraw);
                preparedDraw.Mesh.Draw(commandBuffer);
                continue;
            }
            if (terrainProgram is not null)
            {
                commandBuffer.BindGraphicsPipeline(pipeline);
                commandBuffer.BindDescriptorSet(cameraSet, 0);
                terrainProgram = null;
            }
            bool useVirtualGeometry = VirtualGeometryDrawsFor(gameView, renderItem, out VirtualGeometryDraw draw)
                && draw.RtPrepassSet is not null;
            if (useVirtualGeometry != virtualGeometryBound)
            {
                commandBuffer.BindGraphicsPipeline(useVirtualGeometry ? vgPipeline : pipeline);
                if (useVirtualGeometry && vgCameraSet is null)
                {
                    vgCameraSet = vgProgram.CreateDescriptorSet(0);
                    vgCameraSet.WriteUniformBuffer(0, _uniformRing.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
                    _frameSets[_activeFrameSlot].Add(vgCameraSet);
                }
                commandBuffer.BindDescriptorSet(useVirtualGeometry ? vgCameraSet! : cameraSet, 0);
                virtualGeometryBound = useVirtualGeometry;
            }
            if (useVirtualGeometry)
            {
                Material material = renderItem.Material;
                IDescriptorSet vgMaterial = giSurface
                    ? material.RtVgGiPrepassSet ??= CreateRtVgPrepassSet(vgProgram, material)
                    : material.RtVgPrepassSet ??= CreateRtVgPrepassSet(vgProgram, material);
                commandBuffer.BindDescriptorSet(vgMaterial, 1);
                commandBuffer.BindDescriptorSet(draw.RtPrepassSet!, 2);
                commandBuffer.PushConstants(StructuredSpan(in modelConstants), vgProgram.Reflection.PushConstants[0].Stages);
                IssueClusterDraw(commandBuffer, draw);
                continue;
            }
            IDescriptorSet? materialSet = giSurface ? renderItem.Material.RtGiPrepassSet : renderItem.Material.RtPrepassSet;
            if (materialSet is not null)
                commandBuffer.BindDescriptorSet(materialSet, 1);
            commandBuffer.PushConstants(StructuredSpan(in modelConstants), _rtPrepassPushStages);
            preparedDraw.Mesh.Draw(commandBuffer);
        }
        DrawTerrainFoliagePrepass(commandBuffer, gameView, giSurface, cameraAllocation);
    }

    private void ExecuteRtTracePass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        RayTracingScene? scene = gameView ? _gameRayTracingScene : _sceneRayTracingScene;
        if (scene is null || _rtShadowPipeline is null || _rtShadowSbt is null)
            throw new InvalidOperationException("RT shadow resources are not initialized.");
        RayTracingScene.FrameResources frame = scene.GetFrame(_activeFrameSlot);
        if (frame.TopLevel is null)
            throw new InvalidOperationException("Ray tracing pass has no prepared TLAS.");
        FrameAllocation viewAllocation = gameView ? _rtGameViewAllocation : _rtSceneViewAllocation;
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource normalRoughness = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource visibility = (gameView ? _gameRtVisibility : _rtVisibility)!;
        RenderGraphResource validity = (gameView ? _gameRtVisibilityValidity : _rtVisibilityValidity)!;
        IDescriptorSet set = _rtShadowProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, viewAllocation.Offset, (ulong)RtViewData.SizeInBytes);
        set.WriteAccelerationStructure(1, frame.TopLevel);
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteTexture(3, graph.GetTexture(normalRoughness));
        set.WriteStorageImage(5, graph.GetTexture(visibility));
        set.WriteStorageImage(6, graph.GetTexture(validity));
        FrameAllocation shadowAllocation = gameView ? _gameShadowAllocation : _shadowAllocation;
        FrameAllocation controlAllocation = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
        set.WriteUniformBuffer(7, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        set.WriteTexture(8, graph.GetTexture((gameView ? _gameShadowDepth : _shadowDepth)!));
        set.WriteSampler(9, _shadowCompareSampler!);
        set.WriteUniformBuffer(10, _uniformRing.Buffer, controlAllocation.Offset, (ulong)RtShadowControl.SizeInBytes);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindRayTracingPipeline(_rtShadowPipeline);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Shadows);
        commandBuffer.TraceRays(_rtShadowSbt, (uint)extent.Width, (uint)extent.Height, 1);
    }

    private void ExecuteRtReflectionTracePass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        if (_rtReflectionPipeline is null || _rtReflectionSbt is null)
            throw new InvalidOperationException("RT reflection resources are not initialized.");
        RayTracingScene? scene = gameView ? _gameRayTracingScene : _sceneRayTracingScene;
        if (scene is null)
            throw new InvalidOperationException("RT scene is not initialized.");
        RayTracingScene.FrameResources frame = scene.GetFrame(_activeFrameSlot);
        if (frame.TopLevel is null)
            throw new InvalidOperationException("Ray tracing pass has no prepared TLAS.");
        FrameAllocation viewAllocation = gameView ? _rtGameViewAllocation : _rtSceneViewAllocation;
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource normalRoughness = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource specular = (gameView ? _gameRtSpecular : _rtSpecular)!;
        RenderGraphResource rawReflection = (gameView ? _gameRtRawReflection : _rtRawReflection)!;
        RenderGraphResource validity = (gameView ? _gameRtReflectionValidity : _rtReflectionValidity)!;
        IDescriptorSet set = _rtReflectionProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, viewAllocation.Offset, (ulong)RtViewData.SizeInBytes);
        set.WriteAccelerationStructure(1, frame.TopLevel);
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteTexture(3, graph.GetTexture(normalRoughness));
        set.WriteStorageImage(4, graph.GetTexture(rawReflection));
        set.WriteStorageBuffer(5, graph.GetBuffer(_clusterLightInput!));
        WriteClusterConstants(set, gameView, 12);
        set.WriteTexture(6, _iblResources!.Irradiance);
        set.WriteTexture(7, _iblResources.PrefilteredSpecular);
        set.WriteTexture(8, _iblResources.BrdfLut);
        set.WriteSampler(9, _iblResources.Sampler);
        set.WriteTexture(10, graph.GetTexture((gameView ? _gameRtSpecularResponse : _rtSpecularResponse)!));
        set.WriteStorageImage(11, graph.GetTexture(validity));
        _frameSets[_activeFrameSlot].Add(set);
        if (frame.Surfaces is null || frame.Vertices is null || frame.Indices is null)
            throw new InvalidOperationException("Ray tracing shading buffers were not prepared for the active frame slot.");
        IDescriptorSet shadingSet = frame.GetShadingSet(_rtReflectionProgram, _linearSampler!, _defaultMaterialTextures!.WhiteLinear);
        commandBuffer.BindRayTracingPipeline(_rtReflectionPipeline);
        commandBuffer.BindDescriptorSet(set, 0);
        commandBuffer.BindDescriptorSet(shadingSet, 1);
        Size2D extent = RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections);
        commandBuffer.TraceRays(_rtReflectionSbt, (uint)extent.Width, (uint)extent.Height, 1);
    }

    private void ExecuteRtGiPass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        if (_rtGiPipeline is null || _rtGiSbt is null)
            throw new InvalidOperationException("RT GI resources are not initialized.");
        RayTracingScene? scene = gameView ? _gameRayTracingScene : _sceneRayTracingScene;
        if (scene is null)
            throw new InvalidOperationException("RT scene is not initialized.");
        RayTracingScene.FrameResources frame = scene.GetFrame(_activeFrameSlot);
        if (frame.TopLevel is null || frame.Surfaces is null || frame.Vertices is null || frame.Indices is null)
            throw new InvalidOperationException("RT GI scene buffers are not prepared.");
        FrameAllocation viewAllocation = gameView ? _rtGameViewAllocation : _rtSceneViewAllocation;
        RenderGraphResource giSurface = (gameView ? _gameRtGiSurface : _rtGiSurface)!;
        RenderGraphResource normalRoughness = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource giTarget = gameView ? _gameGiTarget! : _giTarget!;
        RenderGraphResource validity = (gameView ? _gameRtGiValidity : _rtGiValidity)!;
        IDescriptorSet set = _rtGiProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, viewAllocation.Offset, (ulong)RtViewData.SizeInBytes);
        set.WriteAccelerationStructure(1, frame.TopLevel);
        set.WriteTexture(2, graph.GetTexture(giSurface));
        set.WriteTexture(3, graph.GetTexture(normalRoughness));
        set.WriteStorageImage(4, graph.GetTexture(giTarget));
        set.WriteStorageImage(7, graph.GetTexture(validity));
        set.WriteSampler(6, _iblResources!.Sampler);
        set.WriteStorageBuffer(8, graph.GetBuffer(_clusterLightInput!));
        WriteClusterConstants(set, gameView, 10);
        set.WriteTexture(9, _iblResources.Environment);
        _frameSets[_activeFrameSlot].Add(set);
        IDescriptorSet shadingSet = frame.GetShadingSet(_rtGiProgram, _linearSampler!, _defaultMaterialTextures!.WhiteLinear);
        commandBuffer.BindRayTracingPipeline(_rtGiPipeline);
        commandBuffer.BindDescriptorSet(set, 0);
        commandBuffer.BindDescriptorSet(shadingSet, 1);
        Size2D extent = RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Gi);
        commandBuffer.TraceRays(_rtGiSbt, (uint)extent.Width, (uint)extent.Height, 1);
    }


    private void ExecuteRtFilterPass(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        ExecuteRtFilterPass(commandBuffer, graph,
            (gameView ? _gameRtRawReflection : _rtRawReflection)!,
            (gameView ? _gameRtFilteredReflection : _rtFilteredReflection)!,
            (gameView ? _gameRtDepth : _rtDepth)!,
            (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!,
            (gameView ? _gameMotionTarget : _motionTarget) ?? (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!,
            (gameView ? _gameRtReflectionValidity : _rtReflectionValidity)!, mode: 1u, stepWidth: 1u, validityEnabled: true,
            logicalSourceExtent: RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections),
            logicalDestinationExtent: RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections));
    }

    private void ExecuteRtFilterPass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        RenderGraphResource source,
        RenderGraphResource destination,
        RenderGraphResource depth,
        RenderGraphResource normalRoughness,
        RenderGraphResource motion,
        RenderGraphResource validity,
        uint mode,
        uint stepWidth,
        bool validityEnabled,
        bool useSceneDepth = false,
        Size2D? logicalSourceExtent = null,
        Size2D? logicalDestinationExtent = null,
        RenderGraphResource? moments = null,
        uint padding2 = 0)
    {
        IDescriptorSet set = _rtFilterProgram!.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(source));
        set.WriteTexture(1, graph.GetTexture(depth));
        set.WriteTexture(2, graph.GetTexture(normalRoughness));
        set.WriteTexture(3, graph.GetTexture(motion));
        set.WriteTexture(4, graph.GetTexture(moments ?? normalRoughness));
        set.WriteTexture(5, graph.GetTexture(normalRoughness));
        set.WriteStorageImage(6, graph.GetTexture(destination));
        set.WriteTexture(7, graph.GetTexture(validity));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_rtFilterPipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = logicalDestinationExtent ?? destination.Description.Extent;
        Size2D sourceExtent = logicalSourceExtent ?? source.Description.Extent;
        RtFilterConstants constants = new()
        {
            ExtentWidth = (uint)extent.Width,
            ExtentHeight = (uint)extent.Height,
            SourceWidth = (uint)sourceExtent.Width,
            SourceHeight = (uint)sourceExtent.Height,
            HistoryValid = 0,
            Mode = mode,
            HistoryWeight = 0f,
            DepthThreshold = moments is not null ? 0.001f : 0.01f,
            NormalThreshold = 0.85f,
            StepWidth = stepWidth,
            ValidityEnabled = validityEnabled ? 1u : 0u,
            UseSceneDepth = useSceneDepth ? 1u : 0u,
            Padding1 = moments is not null ? 1u : 0u,
            Padding2 = padding2,
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), _rtFilterPushStages);
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private void ExecuteRtCompositePass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        RenderGraphResource sceneColor,
        RenderGraphResource filteredReflection,
        RenderGraphResource specular,
        RenderGraphResource rawReflection,
        RenderGraphResource destination,
        bool gameView)
    {
        bool reflectionsActive = RayTracingReflectionsEnabled
            && _lastRtMasterEnabled
            && _rtReflectionPipeline is not null
            && (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame);
        IDescriptorSet set = _rtCompositeProgram!.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(sceneColor));
        set.WriteTexture(1, graph.GetTexture(filteredReflection));
        set.WriteTexture(2, graph.GetTexture(specular));
        set.WriteTexture(3, graph.GetTexture(rawReflection));
        set.WriteStorageImage(4, graph.GetTexture(destination));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_rtCompositePipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = destination.Description.Extent;
        Size2D reflectionExtent = RayTracingLogicalExtent(gameView, RayTracingQualityEffect.Reflections);
        RtCompositeConstants constants = new()
        {
            ExtentWidth = (uint)extent.Width,
            ExtentHeight = (uint)extent.Height,
            SourceWidth = (uint)reflectionExtent.Width,
            SourceHeight = (uint)reflectionExtent.Height,
            ReflectionsEnabled = reflectionsActive ? 1u : 0u,
            Strength = RayTracingReflectionStrength,
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), _rtCompositePushStages);
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private RtViewData BuildRtViewData(Camera camera, Matrix4x4 viewProjection, Matrix4x4 previousViewProjection, uint frameIndex, ShadowData shadow, int pointLightIndex, bool gameView = false)
    {
        Vector3 lightDirection = Vector3.Zero;
        if (shadow.LightIndex >= 0 && shadow.LightIndex < _activeLights.Count)
            lightDirection = _activeLights[shadow.LightIndex].DirectionOrPosition;
        Vector4 pointLight = default;
        if (pointLightIndex >= 0 && pointLightIndex < _activeLights.Count)
        {
            Light light = _activeLights[pointLightIndex];
            pointLight = new Vector4(light.DirectionOrPosition, light.Range);
        }
        Size2D viewExtent = gameView && _editorMode ? _gameRenderExtent : _lastTargetExtent;
        return new RtViewData
        {
            ViewProjection = viewProjection,
            InverseViewProjection = viewProjection.Invert(),
            PreviousViewProjection = previousViewProjection,
            CameraPositionAndMaxDistance = new Vector4(camera.Position, MathF.Min(camera.FarPlane, _rtMaxDistance)),
            ExtentAndFrame = new Vector4(viewExtent.Width, viewExtent.Height, frameIndex, SkyDepthThreshold),
            LightDirectionAndAngularRadius = new Vector4(lightDirection, _shadowSettings.AngularRadius),
            Settings = new Vector4(_rtRoughnessLimit, _rtRayBias, (uint)_rtSamples, _rtReflectionStrength),
            PointLightPositionAndRange = pointLight,
            ShadowQuality = RayTracingQualityVector(gameView ? RayTracingQualityCamera.Game : RayTracingQualityCamera.Scene, RayTracingQualityEffect.Shadows),
            ReflectionQuality = RayTracingQualityVector(gameView ? RayTracingQualityCamera.Game : RayTracingQualityCamera.Scene, RayTracingQualityEffect.Reflections),
            GiQuality = RayTracingQualityVector(gameView ? RayTracingQualityCamera.Game : RayTracingQualityCamera.Scene, RayTracingQualityEffect.Gi),
        };
    }

    private Vector4 RayTracingQualityVector(RayTracingQualityCamera camera, RayTracingQualityEffect effect)
    {
        (_, RayTracingQualityProfile profile, _) = GetRayTracingQuality(camera, effect);
        uint samples = effect == RayTracingQualityEffect.Gi
            ? Math.Clamp(profile.Samples * 2u, 1u, (uint)Math.Clamp(_rtSamples * 4, 1, 16))
            : Math.Clamp(profile.Samples, 1u, (uint)Math.Clamp(_rtSamples, 1, 8));
        return new Vector4(samples, _rtMaxDistance * 0.3f, profile.FarTraceRate, profile.ResolutionScale);
    }

    private Size2D RayTracingLogicalExtent(bool gameView, RayTracingQualityEffect effect)
    {
        Size2D full = effect switch
        {
            RayTracingQualityEffect.Shadows => (gameView ? _gameRtVisibility : _rtVisibility)!.Description.Extent,
            RayTracingQualityEffect.Reflections => (gameView ? _gameRtRawReflection : _rtRawReflection)!.Description.Extent,
            _ => (gameView ? _gameGiTarget : _giTarget)!.Description.Extent,
        };
        if (effect == RayTracingQualityEffect.Shadows
            || VendorPlan(gameView).RayReconstruction)
            return full;
        (_, RayTracingQualityProfile profile, _) = GetRayTracingQuality(
            gameView ? RayTracingQualityCamera.Game : RayTracingQualityCamera.Scene, effect);
        return profile.LogicalExtent(full);
    }

    private void WriteRtShadowControl(FrameAllocation allocation, bool canTrace, ShadowData shadow, Size2D extent, bool gameView)
    {
        bool shadowsActive = canTrace && _lastRtMasterEnabled && ShadowMode == ShadowMode.RayTraced;
        RtShadowControl control = new()
        {
            Enabled = shadowsActive && shadow.LightIndex >= 0 && shadow.LightDirectionAndStrength.W > 0f ? 1u : 0u,
            ExtentWidth = (uint)extent.Width,
            ExtentHeight = (uint)extent.Height,
            PointLightEnabled = shadowsActive && _rtPointLightIndex >= 0 ? 1u : 0u,
            PointLightIndex = unchecked((uint)_rtPointLightIndex),
            RasterDisabled = UseRasterShadows(canTrace) ? 0u : 1u,
            ParticleCascades = UseParticleCascades(canTrace, shadow, gameView) ? 1u : 0u,
        };
        _uniformRing!.Write(allocation, StructuredSpan(in control));
    }

    private void PrepareViewDrawItems(List<RayTracingDrawItem> drawItems, List<RayTracingDrawItem> rtItems, Camera camera, Size2D extent)
    {
        Matrix4x4 viewProjection = camera.ViewProjection;
        rtItems.AddRange(_spatialRtItems);
        _spatialVisible.Clear();
        if (_spatialNodes.Count != 0)
            CollectSpatialItems(0, viewProjection);
        _spatialVisible.Sort(static (left, right) => left.Order.CompareTo(right.Order));
        foreach (SpatialItem candidate in _spatialVisible)
        {
            RenderItem renderItem = candidate.Item;
            float expansion = VirtualGeometryBoundsExpansion(VirtualizedGeometry, renderItem.Material);
            Vector3 boundsPadding = new(expansion, expansion, expansion);
            if (!FrustumCulling.IsVisible(renderItem.Mesh.BoundsMin - boundsPadding,
                    renderItem.Mesh.BoundsMax + boundsPadding, viewProjection * renderItem.ModelMatrix))
            {
                CulledObjects++;
                continue;
            }
            RayTracingDrawItem draw = new(renderItem, renderItem.Mesh);
            if (renderItem.TerrainDetail is { } detail)
            {
                TerrainDetailGeometry.Selection selection = detail.Select(camera, extent, renderItem.ModelMatrix, renderItem.TerrainMaximumPixelError);
                draw = new RayTracingDrawItem(renderItem, selection.Mesh)
                {
                    TerrainMorphOffsets = selection.Offsets,
                    TerrainMorph = selection.Morph,
                };
            }
            RequestVisibleTextureResidency(renderItem, camera, extent);
            drawItems.Add(draw);
        }
    }

    private void ExecuteTemporalPass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        RenderGraphResource color,
        RenderGraphResource motion,
        RenderGraphResource depth,
        RenderGraphResource historyRead,
        RenderGraphResource historyWrite,
        TemporalHistory history,
        float historyWeight = 0.975f,
        bool denoiseGi = false,
        Size2D? logicalSourceExtent = null,
        bool denoiseReflections = false)
    {
        IDescriptorSet set = (denoiseGi ? _rtGiTemporalProgram : denoiseReflections ? _rtReflectionTemporalProgram : _temporalProgram)!.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(color));
        set.WriteTexture(1, graph.GetTexture(motion));
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteTexture(3, graph.GetTexture(historyRead));
        set.WriteStorageImage(4, graph.GetTexture(historyWrite));
        set.WriteSampler(5, _linearSampler!);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline((denoiseGi ? _rtGiTemporalPipeline : denoiseReflections ? _rtReflectionTemporalPipeline : _temporalPipeline)!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = historyWrite.Description.Extent;
        Size2D sourceExtent = logicalSourceExtent ?? color.Description.Extent;
        TemporalConstants constants = new()
        {
            Width = (uint)extent.Width,
            Height = (uint)extent.Height,
            SourceWidth = (uint)sourceExtent.Width,
            SourceHeight = (uint)sourceExtent.Height,
            HistoryValid = history.IsValid ? 1u : 0u,
            HistoryWeight = historyWeight,
            DepthThreshold = 0.02f,
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private void ExecuteSsgiPass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        RenderGraphResource bounce,
        RenderGraphResource depth,
        RenderGraphResource normal,
        RenderGraphResource giOutput,
        FrameAllocation ssgiAllocation)
    {
        IDescriptorSet set = _ssgiProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, ssgiAllocation.Offset, (ulong)SsgiData.SizeInBytes);
        set.WriteTexture(1, graph.GetTexture(bounce));
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteStorageImage(3, graph.GetTexture(giOutput));
        set.WriteTexture(4, graph.GetTexture(normal));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_ssgiPipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = giOutput.Description.Extent;
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private void ExecuteGiCompositePass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        RenderGraphResource sceneColor,
        RenderGraphResource giColor,
        RenderGraphResource destination,
        bool gameView,
        RenderGraphPass? rtTrace)
    {
        bool rtActive = rtTrace?.ShouldExecute?.Invoke() == true;
        IDescriptorSet set = _giCompositeProgram!.CreateDescriptorSet(0);
        ITexture color = graph.GetTexture(sceneColor);
        set.WriteTexture(0, color);
        set.WriteTexture(1, rtTrace is null || rtActive ? graph.GetTexture(giColor) : color);
        set.WriteStorageImage(2, graph.GetTexture(destination));
        RenderGraphResource diffuse;
        RenderGraphResource normal;
        if (rtActive)
        {
            diffuse = (gameView ? _gameRtDiffuseResponse : _rtDiffuseResponse)!;
            normal = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        }
        else if (_ssgiActive)
        {
            diffuse = (gameView ? _gameSsgiDiffuse : _ssgiDiffuse) ?? (gameView ? _gameRtDiffuseResponse : _rtDiffuseResponse)!;
            normal = (gameView ? _gameSsgiNormal : _ssgiNormal)!;
        }
        else
        {
            diffuse = sceneColor;
            normal = sceneColor;
        }
        set.WriteTexture(3, graph.GetTexture(diffuse));
        set.WriteTexture(4, graph.GetTexture(normal));
        set.WriteTexture(5, _iblResources!.Irradiance);
        set.WriteSampler(6, _iblResources.Sampler);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_giCompositePipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = destination.Description.Extent;
        GiCompositeConstants constants = new()
        {
            Width = (uint)extent.Width,
            Height = (uint)extent.Height,
            Intensity = ScreenSpaceGIIntensity,
            Mode = rtTrace is null ? 0u : rtActive ? 1u : 2u,
            Environment = new Vector4(EnvironmentLightRadiance(), 0),
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private void ExecuteBloomPass(ICommandBuffer commandBuffer, RenderGraph graph) =>
        ExecuteBloomPass(commandBuffer, graph, _hdrTarget!, _bloomTarget!);

    private void ExecuteBloomPass(ICommandBuffer commandBuffer, RenderGraph graph, RenderGraphResource source, RenderGraphResource destination)
    {
        IDescriptorSet set = _bloomProgram!.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(source));
        set.WriteStorageImage(1, graph.GetTexture(destination));
        set.WriteSampler(2, _linearSampler!);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_bloomPipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D sourceSize = source.Description.Extent;
        Size2D destinationSize = destination.Description.Extent;
        BloomConstants constants = new()
        {
            SourceWidth = (uint)sourceSize.Width,
            SourceHeight = (uint)sourceSize.Height,
            DestinationWidth = (uint)destinationSize.Width,
            DestinationHeight = (uint)destinationSize.Height,
            Threshold = 1f,
            Intensity = 0.16f,
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
        commandBuffer.Dispatch((uint)(destinationSize.Width + 7) / 8, (uint)(destinationSize.Height + 7) / 8);
    }

    private unsafe void UploadDebugLines()
    {
        Span<DebugLineVertex> span = DebugDraw.GetSpan();
        ReadOnlySpan<byte> data = MemoryMarshal.AsBytes(span);
        _debugLinesVertexCount = (uint)span.Length;
        ulong bytes = (ulong)data.Length;
        ref var slot = ref _debugLinesBuffers[_activeFrameSlot];
        if (slot.Buffer is null || slot.Capacity < bytes)
        {
            ulong capacity = Math.Max(bytes, 262144UL);
            IBuffer buffer = _device!.CreateBuffer(new BufferDescription
            {
                Size = capacity,
                Usage = BufferUsage.Vertex | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
            slot.Buffer?.Dispose();
            slot = (buffer, capacity);
        }
        IntPtr mapped = _rhi!.Backend == GraphicsBackend.Vulkan ? slot.Buffer.Map() : IntPtr.Zero;
        if (mapped != IntPtr.Zero)
            data.CopyTo(new Span<byte>((void*)mapped, data.Length));
        else
            _device!.UploadBufferData(slot.Buffer, data);
    }

    private void ExecuteColliderGizmoPass(ICommandBuffer commandBuffer, Size2D extent)
    {
        if (_debugLinesPipeline is null || _debugLinesVertexCount == 0
            || _debugLinesBuffers[_activeFrameSlot].Buffer is not { } buffer)
            return;
        Matrix4x4 viewProjection = EditorCamera.ViewProjection;
        commandBuffer.BindGraphicsPipeline(_debugLinesPipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, (int)extent.Width, (int)extent.Height));
        commandBuffer.PushConstants(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(ref viewProjection)), ShaderStages.Vertex);
        commandBuffer.BindVertexBuffer(0, buffer);
        commandBuffer.Draw(_debugLinesVertexCount);
    }

    private void ExecuteSkyPass(ICommandBuffer commandBuffer, Size2D extent, bool gameView, IGraphicsPipeline? pipeline = null)
    {
        if (_skyPipeline is null || _skyboxMode != SkyboxMode.Procedural)
            return;
        Matrix4x4 viewProjection = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        Matrix4x4 inverseViewProjection = viewProjection.Invert();
        SkyConstants constants = new()
        {
            InverseViewProjection = inverseViewProjection,
            CameraPosition = gameView ? _gameSkyCameraPosition : _sceneSkyCameraPosition,
            SunDirection = _sunDirection,
            Extent = new Vector2(extent.Width, extent.Height),
            SunDiscIntensity = 1f,
            EnvironmentIntensity = EnvironmentLightIntensity(),
        };
        commandBuffer.BindGraphicsPipeline(pipeline ?? _skyPipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, (int)extent.Width, (int)extent.Height));
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Fragment);
        commandBuffer.Draw(3);
    }

    private void ExecuteTonemapPass(ICommandBuffer commandBuffer, Size2D extent) =>
        ExecuteTonemapPass(commandBuffer, extent, _historyWrite!, _bloomTarget!);

    private void ExecuteTonemapPass(
        ICommandBuffer commandBuffer,
        Size2D extent,
        RenderGraphResource hdrSource,
        RenderGraphResource bloomSource,
        bool renderContent = true)
    {
        if (!renderContent)
            return;
        IDescriptorSet tonemapSet = _tonemapProgram!.CreateDescriptorSet(0);
        tonemapSet.WriteTexture(0, _graph!.GetTexture(hdrSource));
        tonemapSet.WriteSampler(1, _linearSampler!);
        tonemapSet.WriteTexture(2, _graph.GetTexture(bloomSource));
        _frameSets[_activeFrameSlot].Add(tonemapSet);
        commandBuffer.BindGraphicsPipeline(_tonemapPipeline!);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        commandBuffer.BindDescriptorSet(tonemapSet, 0);
        if (_tonemapProgramHasPush)
        {
            TonemapConstants constants = new() { Exposure = Exposure };
            commandBuffer.PushConstants(StructuredSpan(in constants), _tonemapPushStages);
        }
        commandBuffer.Draw(3);
    }

    private RenderGraphResource? AddUiPasses(RenderGraphPass tonemapPass, RenderGraphResource compositeTarget, bool captureUi = false)
    {
        if (GameUi is not { Enabled: true } uiLayer)
            return null;
        Size2D extent = compositeTarget.Description.Extent;
        uiLayer.Resize((uint)extent.Width, (uint)extent.Height);
        EnsureUiCompositePipeline(compositeTarget.Description.Format);
        RenderGraph graph = _graph!;
        RenderGraphResource uiColor = _uiColorTarget = graph.ImportTexture("UiColor", uiLayer.Color, uiLayer.CurrentLayout);
        RenderGraphPass uiUploadPass = graph.AddTransferPass("UiUpload", (commandBuffer, renderGraph) =>
        {
            uiLayer.Render(commandBuffer);
            renderGraph.TrackImportedTextureState(uiColor, RenderGraphResourceState.FromLayout(uiLayer.CurrentLayout));
        });
        uiUploadPass.ShouldExecute = () => tonemapPass.ShouldExecute?.Invoke() ?? true;
        bool UiVisible() => uiLayer.Visible && uiLayer.HasContent && uiUploadPass.ShouldExecute();
        RenderGraphResource? uiExport = captureUi ? AddPresentationUiCopy(uiColor, uiUploadPass, UiVisible) : null;
        RenderGraphPass uiCompositePass = graph.AddGraphicsPass("UiComposite", (commandBuffer, renderGraph) =>
            ExecuteUiCompositePass(commandBuffer, renderGraph.GetTexture(uiColor), _uiCompositePipeline!));
        graph.DependsOn(uiCompositePass, uiUploadPass);
        graph.WritesColor(uiCompositePass, compositeTarget, clear: false);
        graph.ReadsShader(uiCompositePass, uiColor, PipelineStages.FragmentShader);
        uiCompositePass.ShouldExecute = UiVisible;
        return uiExport;
    }

    private void EnsureUiCompositePipeline(TextureFormat outputFormat)
    {
        if (_uiCompositePipeline is not null)
            return;
        ShaderProgramDescription program = _compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "UiComposite.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _uiCompositeProgram = _device!.CreateShaderProgram(program);
        _uiCompositePipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "UiComposite",
            ShaderProgram = _uiCompositeProgram,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = BlendMode.Premultiplied,
            ColorAttachmentFormats = [outputFormat],
        });
    }

    private void ExecuteUiCompositePass(ICommandBuffer commandBuffer, ITexture uiColor, IGraphicsPipeline pipeline)
    {
        IDescriptorSet set = _uiCompositeProgram!.CreateDescriptorSet(0);
        set.WriteTexture(0, uiColor, _linearSampler);
        _frameSets[_activeFrameSlot].Add(set);
        uint width = uiColor.Width;
        uint height = uiColor.Height;
        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, width, height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, width, height));
        commandBuffer.BindDescriptorSet(set, 0);
        commandBuffer.Draw(3);
    }

    private void CommitTemporalFrame()
    {
        foreach (var state in _rtDenoiserStates)
        {
            bool rendered = state.GameView ? _gameViewRendered : _sceneViewRendered;
            bool canTrace = state.GameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame;
            state.History.Commit(rendered && _lastRtMasterEnabled && !canTrace);
        }
        foreach (var state in _ssgiGeometry)
        {
            if (state.GameView ? _gameViewRendered : _sceneViewRendered)
                state.History.Commit();
        }
        if (_sceneViewRendered)
        {
            bool rayReconstruction = _sceneTemporal.EvaluatedFeature == TemporalFeature.DlssRayReconstruction;
            CommitVendorView(gameView: false);
            if (TaaActive || SmaaTemporalActive)
                _sceneHistory.Commit();
            if (!rayReconstruction && RayTracingReflectionsEnabled && _sceneRtCanTraceThisFrame)
                _sceneReflectionHistory.Commit();
            else
                _sceneReflectionHistory.Invalidate();
            if (_sceneGiHistoryWrite is not null && !_lastGiViaRt)
                _sceneGiHistory.Commit();
            if (_ambientOcclusionActive && (AmbientOcclusionMode != AmbientOcclusionMode.RayTraced || _sceneRtCanTraceThisFrame))
            {
                _sceneAoHistory.Commit();
                _sceneAoGeometryHistory.Commit();
            }
            else
            {
                _sceneAoHistory.Invalidate();
                _sceneAoGeometryHistory.Invalidate();
            }
            _scenePreviousViewProjection = _sceneCurrentViewProjection;
            _scenePreviousJitter = _sceneJitter;
            _sceneJitterIndex++;
            CommitModelHistory(_scenePreviousModels, _sceneDrawnItems);
        }
        if (_gameViewRendered)
        {
            bool rayReconstruction = _gameTemporal.EvaluatedFeature == TemporalFeature.DlssRayReconstruction;
            CommitVendorView(gameView: true);
            if (TaaActive || SmaaTemporalActive)
                _gameHistory.Commit();
            if (!rayReconstruction && RayTracingReflectionsEnabled && _gameRtCanTraceThisFrame)
                _gameReflectionHistory.Commit();
            else
                _gameReflectionHistory.Invalidate();
            if (_gameGiHistoryWrite is not null && !_lastGiViaRt)
                _gameGiHistory.Commit();
            if (_ambientOcclusionActive && (AmbientOcclusionMode != AmbientOcclusionMode.RayTraced || _gameRtCanTraceThisFrame))
            {
                _gameAoHistory.Commit();
                _gameAoGeometryHistory.Commit();
            }
            else
            {
                _gameAoHistory.Invalidate();
                _gameAoGeometryHistory.Invalidate();
            }
            _gamePreviousViewProjection = _gameCurrentViewProjection;
            _gamePreviousJitter = _gameJitter;
            _gameJitterIndex++;
            CommitModelHistory(_gamePreviousModels, _gameDrawnItems);
        }
    }

    private static void CommitModelHistory(Dictionary<RenderItem, Matrix4x4> history, HashSet<RenderItem> drawnItems)
    {
        history.Clear();
        foreach (RenderItem item in drawnItems)
            history[item] = item.ModelMatrix;
    }

    private void ResetTemporalHistory()
    {
        InvalidateTemporalView(_sceneTemporal);
        InvalidateTemporalView(_gameTemporal);
        _sceneHistory.Invalidate();
        _gameHistory.Invalidate();
        _sceneGiHistory.Invalidate();
        _gameGiHistory.Invalidate();
        _sceneReflectionHistory.Invalidate();
        _gameReflectionHistory.Invalidate();
        _sceneAoHistory.Invalidate();
        _gameAoHistory.Invalidate();
        _sceneAoGeometryHistory.Invalidate();
        _gameAoGeometryHistory.Invalidate();
        foreach (RtDenoiserHistory denoiser in _rtDenoisers.Values)
            denoiser.Invalidate();
        _sceneJitterIndex = 0;
        _gameJitterIndex = 0;
        _scenePreviousModels.Clear();
        _gamePreviousModels.Clear();
    }

    private void RebuildTargets()
    {
        IRHI rhi = _rhi!;
        Size2D sceneOutput = _editorMode ? _viewExtent : rhi.Swapchain.Extent;
        if (sceneOutput.Width <= 0 || sceneOutput.Height <= 0)
            return;
        Size2D gameOutput = _editorMode && _gameViewExtent.Width >= 8 && _gameViewExtent.Height >= 8 ? _gameViewExtent : sceneOutput;
        TemporalViewPlan scenePlan = SelectTemporalView(sceneOutput);
        TemporalViewPlan gamePlan = _editorMode ? SelectTemporalView(gameOutput) : scenePlan;
        Size2D sceneExtent = scenePlan.RenderSize;
        Size2D gameExtent = gamePlan.RenderSize;
        FrameGenerationMode frameGeneration = SelectFrameGeneration();
        bool rtMaster = _rayTracingEnabled && _rtMasterEnabled;
        _ambientOcclusionActive = _temporalEnabled && AmbientOcclusionMode != AmbientOcclusionMode.Off
            && (AmbientOcclusionMode != AmbientOcclusionMode.RayTraced || rtMaster);
        GlobalIlluminationMode effectiveGiMode = !_rayTracingEnabled || !_rtMasterEnabled
            ? (_giMode == GlobalIlluminationMode.RayTraced ? GlobalIlluminationMode.ScreenSpace : _giMode)
            : _giMode;
        bool rtGiActive = rtMaster && effectiveGiMode == GlobalIlluminationMode.RayTraced;
        bool giEnabled = _temporalEnabled && effectiveGiMode != GlobalIlluminationMode.Off;
        AntialiasingMode antialiasing = scenePlan.Enabled || gamePlan.Enabled ? AntialiasingMode.Off : EffectiveAntialiasing;
        bool interleaved = giEnabled && !rtGiActive && ScreenSpaceGIInterleaved;
        if (_swapchainTarget is not null && interleaved == _ssgiInterleaved && scenePlan == _sceneTemporalPlan && gamePlan == _gameTemporalPlan
            && frameGeneration == _frameGenerationPlan && antialiasing == _activeAntialiasing
            && (!UsesSmaa(antialiasing) || SmaaQuality == _activeSmaaQuality) && gameOutput == _lastGameExtent
            && _editorMode == _lastEditorMode && _presentExtent == rhi.Swapchain.Extent && giEnabled == _lastGiEnabled
            && ScreenSpaceReflectionsEnabled == _lastSsrEnabled
            && AmbientOcclusionMode == _lastAmbientOcclusionMode
            && ShadowMapSize == _lastShadowResolution && rtMaster == _lastRtMasterEnabled && rtGiActive == _lastRtGiActive
            && _rtResolutionScale == _lastRtResolutionScale && !_postProcessSignatureDirty)
            return;

        StopFrameGeneration("the presentation layout changed.");
        rhi.WaitIdle();
        DisposePresentationTextures();
        InvalidateTemporalView(_sceneTemporal);
        InvalidateTemporalView(_gameTemporal);
        _sceneTemporalPlan = scenePlan;
        _gameTemporalPlan = gamePlan;
        _frameGenerationPlan = frameGeneration;
        foreach (List<IDescriptorSet> sets in _frameSets)
        {
            foreach (IDescriptorSet set in sets)
                set.Dispose();
            sets.Clear();
        }
        _graph!.Dispose();
        _activeAntialiasing = antialiasing;
        _activeSmaaQuality = SmaaQuality;
        EnsureAntialiasingResources();
        _sceneMsaaClear = _gameMsaaClear = null;
        Size2D rtExtent = new(Math.Max(1, (int)MathF.Ceiling(sceneExtent.Width * _rtResolutionScale)), Math.Max(1, (int)MathF.Ceiling(sceneExtent.Height * _rtResolutionScale)));
        Size2D gameRtExtent = new(Math.Max(1, (int)MathF.Ceiling(gameExtent.Width * _rtResolutionScale)), Math.Max(1, (int)MathF.Ceiling(gameExtent.Height * _rtResolutionScale)));
        Size2D sceneRayColorExtent = scenePlan.RayReconstruction ? sceneExtent : rtExtent;
        Size2D gameRayColorExtent = gamePlan.RayReconstruction ? gameExtent : gameRtExtent;
        _gameRenderExtent = gameExtent;
        bool giViaRt = rtGiActive && _temporalEnabled;
        if (giViaRt != _lastGiViaRt)
        {
            _sceneGiHistory.Invalidate();
            _gameGiHistory.Invalidate();
            _lastGiViaRt = giViaRt;
        }
        _ssgiActive = giEnabled && !giViaRt;
        _ssgiInterleaved = interleaved;
        if (_temporalEnabled)
        {
            _sceneHistory.Recreate(_device!, sceneExtent, additionalUsage: SmaaTemporalActive ? TextureUsage.ColorAttachment : TextureUsage.None);
            _sceneReflectionHistory.Recreate(_device!, sceneExtent);
            if (_editorMode)
            {
                _gameHistory.Recreate(_device!, gameExtent, additionalUsage: SmaaTemporalActive ? TextureUsage.ColorAttachment : TextureUsage.None);
                _gameReflectionHistory.Recreate(_device!, gameExtent);
            }
            else
            {
                _gameHistory.Invalidate();
                _gameReflectionHistory.Invalidate();
            }
            if (giEnabled)
            {
                _sceneGiHistory.Recreate(_device!, sceneExtent);
                if (_editorMode)
                    _gameGiHistory.Recreate(_device!, gameExtent);
                else
                    _gameGiHistory.Invalidate();
            }
            else
            {
                _sceneGiHistory.Invalidate();
                _gameGiHistory.Invalidate();
            }
            if (_ambientOcclusionActive)
            {
                _sceneAoHistory.Recreate(_device!, sceneExtent);
                _sceneAoGeometryHistory.Recreate(_device!, sceneExtent);
                if (_editorMode)
                {
                    _gameAoHistory.Recreate(_device!, gameExtent);
                    _gameAoGeometryHistory.Recreate(_device!, gameExtent);
                }
                else
                {
                    _gameAoHistory.Invalidate();
                    _gameAoGeometryHistory.Invalidate();
                }
            }
            else
            {
                _sceneAoHistory.Invalidate();
                _gameAoHistory.Invalidate();
                _sceneAoGeometryHistory.Invalidate();
                _gameAoGeometryHistory.Invalidate();
            }
        }
        else
        {
            _sceneHistory.Invalidate();
            _gameHistory.Invalidate();
            _sceneGiHistory.Invalidate();
            _gameGiHistory.Invalidate();
            _sceneReflectionHistory.Invalidate();
            _gameReflectionHistory.Invalidate();
            _sceneAoHistory.Invalidate();
            _gameAoHistory.Invalidate();
            _sceneAoGeometryHistory.Invalidate();
            _gameAoGeometryHistory.Invalidate();
        }
        _sceneJitterIndex = 0;
        _gameJitterIndex = 0;
        _scenePreviousModels.Clear();
        _gamePreviousModels.Clear();
        _rtBuildGraphSlots.Clear();
        _skinningPass = null;
        _graph = new RenderGraph(_device!, _log!);
        _rtGiSurface = giViaRt ? DeclareGiSurface("RtGiSurface", sceneExtent) : null;
        _gameRtGiSurface = giViaRt && _editorMode ? DeclareGiSurface("GameRtGiSurface", gameExtent) : null;
        _swapchainTarget = _graph.ImportTexture(
            "SwapchainTarget",
            rhi.Swapchain.GetRenderTarget(0),
            ImageLayout.Undefined,
            rhi.Swapchain.PresentLayout);
        _shadowDepth = _graph.DeclareTransientTexture("ShadowDepth", new TextureDescription
        {
            Extent = new Size2D(CascadedShadows.AtlasSize(ShadowMapSize), CascadedShadows.AtlasSize(ShadowMapSize)),
            Format = TextureFormat.D32Float,
            Usage = TextureUsage.TransferSource,
        });
        _gameShadowDepth = _editorMode
            ? _graph.DeclareTransientTexture("GameShadowDepth", _shadowDepth.Description)
            : null;
        _mainDepth = _graph.DeclareTransientTexture("MainDepth", new TextureDescription
        {
            Extent = sceneExtent,
            Format = TextureFormat.D32Float,
        });
        _hdrTarget = _graph.DeclareTransientTexture("HdrColor", new TextureDescription
        {
            Extent = sceneExtent,
            Format = TextureFormat.R16G16B16A16Float,
            Usage = TextureUsage.TransferSource,
        });
        _motionTarget = _graph.DeclareTransientTexture("MotionVectors", new TextureDescription
        {
            Extent = sceneExtent,
            Format = TextureFormat.R16G16B16A16Float,
        });
        _ssrNormalRoughness = _graph.DeclareTransientTexture("SsrNormalRoughness", new TextureDescription
        {
            Extent = sceneExtent,
            Format = TextureFormat.R16G16B16A16Float,
            Usage = TextureUsage.ColorAttachment | TextureUsage.Sampled,
        });
        _ssrCompositeTarget = _graph.DeclareTransientTexture("SsrComposite", new TextureDescription
        {
            Extent = sceneExtent,
            Format = TextureFormat.R16G16B16A16Float,
            Usage = TextureUsage.Storage | TextureUsage.Sampled | TextureUsage.TransferSource,
        });
        _sceneAoTarget = _ambientOcclusionActive
            ? _graph.DeclareTransientTexture("AmbientOcclusion", new TextureDescription
            {
                Extent = sceneExtent,
                Format = TextureFormat.R16G16B16A16Float,
                Usage = TextureUsage.Storage | TextureUsage.Sampled,
            })
            : null;
        _sceneAoCompositeTarget = _ambientOcclusionActive
            ? _graph.DeclareTransientTexture("AmbientOcclusionComposite", new TextureDescription
            {
                Extent = sceneExtent,
                Format = TextureFormat.R16G16B16A16Float,
                Usage = TextureUsage.Storage | TextureUsage.Sampled | TextureUsage.TransferSource,
            })
            : null;
        _sceneAoHistoryRead = _ambientOcclusionActive
            ? _graph.ImportTexture("AoHistoryRead", _sceneAoHistory.ReadTexture, ImageLayout.Undefined)
            : null;
        _sceneAoHistoryWrite = _ambientOcclusionActive
            ? _graph.ImportTexture("AoHistoryWrite", _sceneAoHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
            : null;
        _sceneAoGeometryRead = _ambientOcclusionActive
            ? _graph.ImportTexture("AoGeometryRead", _sceneAoGeometryHistory.ReadTexture, ImageLayout.Undefined)
            : null;
        _sceneAoGeometryWrite = _ambientOcclusionActive
            ? _graph.ImportTexture("AoGeometryWrite", _sceneAoGeometryHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
            : null;
        _historyRead = _temporalEnabled
            ? _graph.ImportTexture("HistoryRead", _sceneHistory.ReadTexture, ImageLayout.Undefined)
            : null;
        _historyWrite = _temporalEnabled
            ? _graph.ImportTexture("HistoryWrite", _sceneHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
            : null;
        _sceneReflectionHistoryRead = _temporalEnabled
            ? _graph.ImportTexture("ReflectionHistoryRead", _sceneReflectionHistory.ReadTexture, ImageLayout.Undefined)
            : null;
        _sceneReflectionHistoryWrite = _temporalEnabled
            ? _graph.ImportTexture("ReflectionHistoryWrite", _sceneReflectionHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
            : null;
        _giTarget = giEnabled
            ? _graph.DeclareTransientTexture("GiColor", new TextureDescription
            {
                Extent = giViaRt ? sceneRayColorExtent : SsgiTraceExtent(sceneExtent),
                Format = TextureFormat.R16G16B16A16Float,
            })
            : null;
        _rtGiFiltered = giViaRt
            ? _graph.DeclareTransientTexture("RtGiFiltered", _giTarget!.Description)
            : null;
        _rtGiFilterScratch = giViaRt
            ? _graph.DeclareTransientTexture("RtGiFilterScratch", _giTarget!.Description)
            : null;
        _rtGiValidity = giViaRt
            ? _graph.DeclareTransientTexture("RtGiValidity", _giTarget!.Description)
            : null;
        _sceneGiHistoryRead = giEnabled
            ? _graph.ImportTexture("GiHistoryRead", _sceneGiHistory.ReadTexture, ImageLayout.Undefined)
            : null;
        _sceneGiHistoryWrite = giEnabled
            ? _graph.ImportTexture("GiHistoryWrite", _sceneGiHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
            : null;
        _compositeTarget = giEnabled
            ? _graph.DeclareTransientTexture("CompositeColor", new TextureDescription
            {
                Extent = sceneExtent,
                Format = TextureFormat.R16G16B16A16Float,
            })
            : null;
        _bloomTarget = _temporalEnabled
            ? _graph.DeclareTransientTexture("BloomColor", new TextureDescription
            {
                Extent = new Size2D(Math.Max(1, sceneOutput.Width / 2), Math.Max(1, sceneOutput.Height / 2)),
                Format = TextureFormat.R16G16B16A16Float,
            })
            : null;
        if (_ssgiActive)
        {
            TextureUsage ssgiUsage = TextureUsage.ColorAttachment | TextureUsage.Sampled | TextureUsage.Storage;
            _ssgiDiffuse = _rayTracingEnabled
                ? null
                : _graph.DeclareTransientTexture("SsgiDiffuse", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
            _ssgiBounce = _graph.DeclareTransientTexture("SsgiBounce", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
            _ssgiNormal = _graph.DeclareTransientTexture("SsgiNormal", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
        }
        else
        {
            _ssgiDiffuse = null;
            _ssgiBounce = null;
            _ssgiNormal = null;
        }
        _bloomFallback = _graph.ImportTexture(
            "BloomFallback",
            _bloomFallbackTexture!,
            ImageLayout.ShaderReadOnlyOptimal,
            ImageLayout.ShaderReadOnlyOptimal);
        if (_rayTracingEnabled)
        {
            var rtColorUsage = TextureUsage.ColorAttachment | TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.TransferSource;
            var rtDepthUsage = TextureUsage.DepthAttachment | TextureUsage.Sampled | TextureUsage.TransferSource;
            _rtNormalRoughness = _graph.DeclareTransientTexture("RtNormalRoughness", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtMotion = _graph.DeclareTransientTexture("RtMotion", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtDepth = _graph.DeclareTransientTexture("RtDepth", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.D32Float, Usage = rtDepthUsage });
            _rtVisibility = _graph.DeclareTransientTexture("RtVisibility", new TextureDescription { Extent = rtExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtVisibilityValidity = _graph.DeclareTransientTexture("RtVisibilityValidity", new TextureDescription { Extent = rtExtent, Format = TextureFormat.R8G8B8A8UNorm, Usage = rtColorUsage });
            _rtResolvedVisibility = _graph.DeclareTransientTexture("RtResolvedVisibility", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtSbt = _graph.ImportBuffer(
                "RtSbt",
                _rtShadowSbt!.Buffer,
                new RenderGraphMemoryState(PipelineStages.Transfer, ResourceAccess.TransferWrite));
            _rtRawReflection = _graph.DeclareTransientTexture("RtRawReflection", new TextureDescription { Extent = sceneRayColorExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtReflectionValidity = _graph.DeclareTransientTexture("RtReflectionValidity", new TextureDescription { Extent = sceneRayColorExtent, Format = scenePlan.RayReconstruction ? TextureFormat.R16G16B16A16Float : TextureFormat.R8G8B8A8UNorm, Usage = rtColorUsage });
            _rtFilteredReflection = _graph.DeclareTransientTexture("RtFilteredReflection", new TextureDescription { Extent = sceneRayColorExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtSpecular = _graph.DeclareTransientTexture("RtSpecular", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtSpecularResponse = _graph.DeclareTransientTexture("RtSpecularResponse", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtDiffuseResponse = _graph.DeclareTransientTexture("RtDiffuseResponse", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtCompositeTarget = _graph.DeclareTransientTexture("RtCompositeColor", new TextureDescription { Extent = sceneExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            _rtReflectionSbtResource = _graph.ImportBuffer(
                "RtReflectionSbt",
                _rtReflectionSbt!.Buffer,
                new RenderGraphMemoryState(PipelineStages.Transfer, ResourceAccess.TransferWrite));
            _rtAoSbtResource = _graph.ImportBuffer(
                "RtAoSbt",
                _rtaoSbt!.Buffer,
                new RenderGraphMemoryState(PipelineStages.Transfer, ResourceAccess.TransferWrite));
            _rtGiSbtResource = _graph.ImportBuffer(
                "RtGiSbt",
                _rtGiSbt!.Buffer,
                new RenderGraphMemoryState(PipelineStages.Transfer, ResourceAccess.TransferWrite));
            if (_editorMode)
            {
                _gameRtNormalRoughness = _graph.DeclareTransientTexture("GameRtNormalRoughness", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtMotion = _graph.DeclareTransientTexture("GameRtMotion", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtDepth = _graph.DeclareTransientTexture("GameRtDepth", new TextureDescription { Extent = gameExtent, Format = TextureFormat.D32Float, Usage = TextureUsage.DepthAttachment | TextureUsage.Sampled | TextureUsage.TransferSource });
                _gameRtVisibility = _graph.DeclareTransientTexture("GameRtVisibility", new TextureDescription { Extent = gameRtExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtVisibilityValidity = _graph.DeclareTransientTexture("GameRtVisibilityValidity", new TextureDescription { Extent = gameRtExtent, Format = TextureFormat.R8G8B8A8UNorm, Usage = rtColorUsage });
                _gameRtResolvedVisibility = _graph.DeclareTransientTexture("GameRtResolvedVisibility", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtRawReflection = _graph.DeclareTransientTexture("GameRtRawReflection", new TextureDescription { Extent = gameRayColorExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtReflectionValidity = _graph.DeclareTransientTexture("GameRtReflectionValidity", new TextureDescription { Extent = gameRayColorExtent, Format = gamePlan.RayReconstruction ? TextureFormat.R16G16B16A16Float : TextureFormat.R8G8B8A8UNorm, Usage = rtColorUsage });
                _gameRtFilteredReflection = _graph.DeclareTransientTexture("GameRtFilteredReflection", new TextureDescription { Extent = gameRayColorExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtSpecular = _graph.DeclareTransientTexture("GameRtSpecular", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtSpecularResponse = _graph.DeclareTransientTexture("GameRtSpecularResponse", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtDiffuseResponse = _graph.DeclareTransientTexture("GameRtDiffuseResponse", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
                _gameRtCompositeTarget = _graph.DeclareTransientTexture("GameRtCompositeColor", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = rtColorUsage });
            }
        }
        else
        {
            _rtNormalRoughness = null;
            _rtDepth = null;
            _rtMotion = null;
            _rtVisibility = null;
            _rtVisibilityValidity = null;
            _rtResolvedVisibility = null;
            _gameRtNormalRoughness = null;
            _gameRtDepth = null;
            _gameRtMotion = null;
            _gameRtVisibility = null;
            _gameRtVisibilityValidity = null;
            _gameRtResolvedVisibility = null;
            _rtSbt = null;
            _rtRawReflection = null;
            _rtReflectionValidity = null;
            _rtFilteredReflection = null;
            _rtSpecular = null;
            _rtSpecularResponse = null;
            _rtDiffuseResponse = null;
            _rtCompositeTarget = null;
            _gameRtRawReflection = null;
            _gameRtReflectionValidity = null;
            _gameRtFilteredReflection = null;
            _gameRtSpecular = null;
            _gameRtSpecularResponse = null;
            _gameRtDiffuseResponse = null;
            _gameRtCompositeTarget = null;
            _rtReflectionSbtResource = null;
            _rtGiSbtResource = null;
            _rtAoSbtResource = null;
        }
        _tonemapTarget = _graph.DeclareTransientTexture("PresentColor", new TextureDescription
        {
            Extent = rhi.Swapchain.Extent,
            Format = TextureFormat.B8G8R8A8Srgb,
            Usage = TextureUsage.TransferSource,
        });
        _viewTarget = _editorMode
            ? _graph.DeclareTransientTexture("ViewColor", new TextureDescription
            {
                Extent = sceneOutput,
                Format = TextureFormat.B8G8R8A8Srgb,
                Usage = TextureUsage.Sampled | TextureUsage.TransferSource,
            })
            : null;
        _gameTarget = _editorMode
            ? _graph.DeclareTransientTexture("GameColor", new TextureDescription
            {
                Extent = gameOutput,
                Format = TextureFormat.B8G8R8A8Srgb,
                Usage = TextureUsage.Sampled | TextureUsage.TransferSource,
            })
            : null;
        if (_editorMode)
        {
            _gameDepth = _graph.DeclareTransientTexture("GameDepth", new TextureDescription
            {
                Extent = gameExtent,
                Format = TextureFormat.D32Float,
            });
            _gameHdrTarget = _graph.DeclareTransientTexture("GameHdr", new TextureDescription
            {
                Extent = gameExtent,
                Format = TextureFormat.R16G16B16A16Float,
            });
            _gameMotionTarget = _graph.DeclareTransientTexture("GameMotion", new TextureDescription
            {
                Extent = gameExtent,
                Format = TextureFormat.R16G16B16A16Float,
            });
            _gameSsrNormalRoughness = _graph.DeclareTransientTexture("GameSsrNormalRoughness", new TextureDescription
            {
                Extent = gameExtent,
                Format = TextureFormat.R16G16B16A16Float,
                Usage = TextureUsage.ColorAttachment | TextureUsage.Sampled,
            });
            _gameSsrCompositeTarget = _graph.DeclareTransientTexture("GameSsrComposite", new TextureDescription
            {
                Extent = gameExtent,
                Format = TextureFormat.R16G16B16A16Float,
                Usage = TextureUsage.Storage | TextureUsage.Sampled | TextureUsage.TransferSource,
            });
            _gameAoTarget = _ambientOcclusionActive
                ? _graph.DeclareTransientTexture("GameAmbientOcclusion", new TextureDescription
                {
                    Extent = gameExtent,
                    Format = TextureFormat.R16G16B16A16Float,
                    Usage = TextureUsage.Storage | TextureUsage.Sampled,
                })
                : null;
            _gameAoCompositeTarget = _ambientOcclusionActive
                ? _graph.DeclareTransientTexture("GameAmbientOcclusionComposite", new TextureDescription
                {
                    Extent = gameExtent,
                    Format = TextureFormat.R16G16B16A16Float,
                    Usage = TextureUsage.Storage | TextureUsage.Sampled | TextureUsage.TransferSource,
                })
                : null;
            _gameAoHistoryRead = _ambientOcclusionActive
                ? _graph.ImportTexture("GameAoHistoryRead", _gameAoHistory.ReadTexture, ImageLayout.Undefined)
                : null;
            _gameAoHistoryWrite = _ambientOcclusionActive
                ? _graph.ImportTexture("GameAoHistoryWrite", _gameAoHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
                : null;
            _gameAoGeometryRead = _ambientOcclusionActive
                ? _graph.ImportTexture("GameAoGeometryRead", _gameAoGeometryHistory.ReadTexture, ImageLayout.Undefined)
                : null;
            _gameAoGeometryWrite = _ambientOcclusionActive
                ? _graph.ImportTexture("GameAoGeometryWrite", _gameAoGeometryHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
                : null;
            _gameHistoryRead = _temporalEnabled
                ? _graph.ImportTexture("GameHistoryRead", _gameHistory.ReadTexture, ImageLayout.Undefined)
                : null;
            _gameHistoryWrite = _temporalEnabled
                ? _graph.ImportTexture("GameHistoryWrite", _gameHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
                : null;
            _gameReflectionHistoryRead = _temporalEnabled
                ? _graph.ImportTexture("GameReflectionHistoryRead", _gameReflectionHistory.ReadTexture, ImageLayout.Undefined)
                : null;
            _gameReflectionHistoryWrite = _temporalEnabled
                ? _graph.ImportTexture("GameReflectionHistoryWrite", _gameReflectionHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
                : null;
            _gameGiTarget = giEnabled
                ? _graph.DeclareTransientTexture("GameGiColor", new TextureDescription
                {
                    Extent = giViaRt ? gameRayColorExtent : SsgiTraceExtent(gameExtent),
                    Format = TextureFormat.R16G16B16A16Float,
                })
                : null;
            _gameRtGiFiltered = giViaRt
                ? _graph.DeclareTransientTexture("GameRtGiFiltered", _gameGiTarget!.Description)
                : null;
            _gameRtGiFilterScratch = giViaRt
                ? _graph.DeclareTransientTexture("GameRtGiFilterScratch", _gameGiTarget!.Description)
                : null;
            _gameRtGiValidity = giViaRt
                ? _graph.DeclareTransientTexture("GameRtGiValidity", _gameGiTarget!.Description)
                : null;
            _gameGiHistoryRead = giEnabled
                ? _graph.ImportTexture("GameGiHistoryRead", _gameGiHistory.ReadTexture, ImageLayout.Undefined)
                : null;
            _gameGiHistoryWrite = giEnabled
                ? _graph.ImportTexture("GameGiHistoryWrite", _gameGiHistory.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal)
                : null;
            _gameCompositeTarget = giEnabled
                ? _graph.DeclareTransientTexture("GameCompositeColor", new TextureDescription
                {
                    Extent = gameExtent,
                    Format = TextureFormat.R16G16B16A16Float,
                })
                : null;
            if (_ssgiActive)
            {
                TextureUsage ssgiUsage = TextureUsage.ColorAttachment | TextureUsage.Sampled | TextureUsage.Storage;
                _gameSsgiDiffuse = _rayTracingEnabled
                    ? null
                    : _graph.DeclareTransientTexture("GameSsgiDiffuse", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
                _gameSsgiBounce = _graph.DeclareTransientTexture("GameSsgiBounce", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
                _gameSsgiNormal = _graph.DeclareTransientTexture("GameSsgiNormal", new TextureDescription { Extent = gameExtent, Format = TextureFormat.R16G16B16A16Float, Usage = ssgiUsage });
            }
            else
            {
                _gameSsgiDiffuse = null;
                _gameSsgiBounce = null;
                _gameSsgiNormal = null;
            }
            _gameBloomTarget = _temporalEnabled
                ? _graph.DeclareTransientTexture("GameBloom", new TextureDescription
                {
                    Extent = new Size2D(Math.Max(1, gameOutput.Width / 2), Math.Max(1, gameOutput.Height / 2)),
                    Format = TextureFormat.R16G16B16A16Float,
                })
                : null;
        }
        else
        {
            _gameDepth = null;
            _gameHdrTarget = null;
            _gameMotionTarget = null;
            _gameHistoryRead = null;
            _gameHistoryWrite = null;
            _gameGiTarget = null;
            _gameRtGiFiltered = null;
            _gameRtGiFilterScratch = null;
            _gameRtGiValidity = null;
            _gameGiHistoryRead = null;
            _gameGiHistoryWrite = null;
            _gameCompositeTarget = null;
            _gameBloomTarget = null;
            _gameRtNormalRoughness = null;
            _gameRtDepth = null;
            _gameRtMotion = null;
            _gameRtVisibility = null;
            _gameRtRawReflection = null;
            _gameRtFilteredReflection = null;
            _gameRtSpecular = null;
            _gameRtSpecularResponse = null;
            _gameRtDiffuseResponse = null;
            _gameRtCompositeTarget = null;
            _gameAoTarget = null;
            _gameAoCompositeTarget = null;
            _gameAoHistoryRead = null;
            _gameAoHistoryWrite = null;
            _gameAoGeometryRead = null;
            _gameAoGeometryWrite = null;
        }
        _lastRtMasterEnabled = rtMaster;
        _lastRtGiActive = rtGiActive;
        BuildGraphTopology(sceneExtent);
        _graph.Compile();
        if (_viewTarget is not null)
            _graph.Realize(_viewTarget);
        if (_gameTarget is not null)
            _graph.Realize(_gameTarget);
        _lastTargetExtent = sceneExtent;
        _lastGameExtent = gameOutput;
        _lastEditorMode = _editorMode;
        _lastGiEnabled = giEnabled;
        _lastSsrEnabled = ScreenSpaceReflectionsEnabled;
        _lastAmbientOcclusionMode = AmbientOcclusionMode;
        _lastRtMasterEnabled = rtMaster;
        _lastRtResolutionScale = _rtResolutionScale;
        _lastRtGiActive = rtGiActive;
        _postProcessSignatureDirty = false;
        _lastShadowResolution = ShadowMapSize;
        _presentExtent = rhi.Swapchain.Extent;
    }

    private void CompilePipelines()
    {
        ShaderProgramDescription shadowProgram = _compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "Shadow.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        ShaderProgramDescription pbrProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            PbrDefines());
        ShaderProgramDescription tonemapProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "Tonemap.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        ShaderProgramDescription skyProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "Sky.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        ShaderProgramDescription bloomProgram = _temporalEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "Bloom.slang"),
                [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "BloomDisabled", Stages = [] };
        ShaderProgramDescription temporalProgram = _temporalEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "TemporalResolve.slang"),
                [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "TemporalDisabled", Stages = [] };
        ShaderProgramDescription rtGiTemporalProgram = _rayTracingEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "TemporalResolve.slang"),
                [(ShaderStage.Compute, "csMain")],
                new Dictionary<string, string?> { ["RT_GI_DENOISE"] = "1" })
            : new ShaderProgramDescription { Name = "RtGiTemporalDisabled", Stages = [] };
        ShaderProgramDescription ssgiProgram = _temporalEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "SSGI.slang"),
                [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "SsgiDisabled", Stages = [] };
        ShaderProgramDescription ssrProgram = _temporalEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "SSR.slang"),
                [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "SsrDisabled", Stages = [] };
        ShaderProgramDescription ssaoProgram = _temporalEnabled
            ? _compiler.CompileProgram(Path.Combine(_shaderDirectory, "SSAO.slang"), [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "SsaoDisabled", Stages = [] };
        ShaderProgramDescription aoTemporalProgram = _temporalEnabled
            ? _compiler.CompileProgram(Path.Combine(_shaderDirectory, "AoTemporal.slang"), [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "AoTemporalDisabled", Stages = [] };
        ShaderProgramDescription aoSpatialProgram = _temporalEnabled
            ? _compiler.CompileProgram(Path.Combine(_shaderDirectory, "AoSpatial.slang"), [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "AoSpatialDisabled", Stages = [] };
        ShaderProgramDescription aoCompositeProgram = _temporalEnabled
            ? _compiler.CompileProgram(Path.Combine(_shaderDirectory, "AoComposite.slang"), [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "AoCompositeDisabled", Stages = [] };
        if (_temporalEnabled)
        {
            ValidateRtPushAbi(aoTemporalProgram.Reflection, Marshal.SizeOf<AoTemporalConstants>(), "AO temporal");
            ValidateRtPushAbi(aoSpatialProgram.Reflection, Marshal.SizeOf<AoSpatialConstants>(), "AO spatial");
            ValidateRtPushAbi(aoCompositeProgram.Reflection, Marshal.SizeOf<AoCompositeConstants>(), "AO composite");
        }
        ShaderProgramDescription giCompositeProgram = _temporalEnabled
            ? _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "GIComposite.slang"),
                [(ShaderStage.Compute, "csMain")])
            : new ShaderProgramDescription { Name = "GiCompositeDisabled", Stages = [] };

        if (_temporalEnabled)
        {
            uint temporalPushSize = temporalProgram.Reflection.PushConstants.Count > 0
                ? temporalProgram.Reflection.PushConstants[0].Size
                : 0;
            if (temporalPushSize != (uint)Marshal.SizeOf<TemporalConstants>())
            {
                throw new InvalidOperationException(
                    $"Temporal push constant ABI mismatch: shader reports {temporalPushSize} bytes, host uses {Marshal.SizeOf<TemporalConstants>()} bytes.");
            }
            uint giCompositePushSize = giCompositeProgram.Reflection.PushConstants.Count > 0
                ? giCompositeProgram.Reflection.PushConstants[0].Size
                : 0;
            if (giCompositePushSize != (uint)Marshal.SizeOf<GiCompositeConstants>())
            {
                throw new InvalidOperationException(
                    $"GI composite push constant ABI mismatch: shader reports {giCompositePushSize} bytes, host uses {Marshal.SizeOf<GiCompositeConstants>()} bytes.");
            }
        }

        _shadowProgram = _device!.CreateShaderProgram(shadowProgram);
        _pbrProgram = _device.CreateShaderProgram(pbrProgram);
        if (_temporalEnabled)
        {
            _pbrSsgiProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "PBR.slang"),
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                PbrDefines(ssgi: true)));
        }
        Dictionary<string, string?> transparentDefines = PbrDefines();
        transparentDefines["TRANSPARENT_PASS"] = "1";
        _pbrTransparentProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], transparentDefines));
        _tonemapProgram = _device.CreateShaderProgram(tonemapProgram);
        if (_temporalEnabled)
        {
            _bloomProgram = _device.CreateShaderProgram(bloomProgram with
            {
                Reflection = bloomProgram.Reflection with
                {
                    PushConstants = bloomProgram.Reflection.PushConstants.Count > 0
                        ? [bloomProgram.Reflection.PushConstants[0] with
                        {
                            Offset = 0,
                            Size = (uint)Marshal.SizeOf<BloomConstants>(),
                            Stages = ShaderStages.Compute,
                        }]
                        : [],
                },
            });
            _temporalProgram = _device.CreateShaderProgram(temporalProgram);
            if (_rayTracingEnabled)
            {
                ValidateRtPushAbi(rtGiTemporalProgram.Reflection, Marshal.SizeOf<TemporalConstants>(), "RT GI temporal");
                _rtGiTemporalProgram = _device.CreateShaderProgram(rtGiTemporalProgram);
                _rtReflectionTemporalProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
                    Path.Combine(_shaderDirectory, "TemporalResolve.slang"), [(ShaderStage.Compute, "csMain")],
                    new Dictionary<string, string?> { ["RT_REFLECTION_DENOISE"] = "1" }));
                _rtReflectionTemporalPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
                {
                    Name = "RtReflectionTemporalResolve",
                    ShaderProgram = _rtReflectionTemporalProgram,
                });
                _rtGiTemporalPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
                {
                    Name = "RtGiTemporalResolve",
                    ShaderProgram = _rtGiTemporalProgram,
                });
            }
            _ssgiProgram = _device.CreateShaderProgram(ssgiProgram);
            ShaderProgramDescription ssgiResolve = _compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "SsgiResolve.slang"), [(ShaderStage.Compute, "csMain")]);
            ValidateRtPushAbi(ssgiResolve.Reflection, Marshal.SizeOf<SsgiResolveConstants>(), "SSGI resolve");
            _ssgiResolveProgram = _device.CreateShaderProgram(ssgiResolve);
            _giCompositeProgram = _device.CreateShaderProgram(giCompositeProgram);
            _ssrProgram = _device.CreateShaderProgram(ssrProgram);
            _ssrPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "ScreenSpaceReflections",
                ShaderProgram = _ssrProgram,
            });
            _ssaoProgram = _device.CreateShaderProgram(ssaoProgram);
            _ssaoPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "ScreenSpaceAmbientOcclusion",
                ShaderProgram = _ssaoProgram,
            });
            _aoTemporalProgram = _device.CreateShaderProgram(aoTemporalProgram);
            _aoTemporalPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "AmbientOcclusionTemporal",
                ShaderProgram = _aoTemporalProgram,
            });
            _aoSpatialProgram = _device.CreateShaderProgram(aoSpatialProgram);
            _aoSpatialPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "AmbientOcclusionSpatial",
                ShaderProgram = _aoSpatialProgram,
            });
            _aoCompositeProgram = _device.CreateShaderProgram(aoCompositeProgram);
            _aoCompositePipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "AmbientOcclusionComposite",
                ShaderProgram = _aoCompositeProgram,
            });
        }
        CreateShadowPipeline();
        _pbrPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForward",
            ShaderProgram = _pbrProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = PbrColorFormats(),
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        InitializeVirtualizedGeometry(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
            VirtualizedGeometryDefines(PbrDefines())), rayTracing: false);
        if (_temporalEnabled)
        {
            _pbrSsgiPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = "PBRForwardSsgi",
                ShaderProgram = _pbrSsgiProgram!,
                VertexLayouts = [Vertex.Layout],
                CullMode = CullMode.None,
                DepthTest = true,
                DepthWrite = true,
                ColorAttachmentFormats = SsgiColorFormats(),
                DepthAttachmentFormat = TextureFormat.D32Float,
            });
            InitializeVirtualizedGeometry(_compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "PBR.slang"),
                [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
                VirtualizedGeometryDefines(PbrDefines(ssgi: true))), rayTracing: false, ssgi: true);
            _pbrSsgiVgPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = "PBRForwardSsgiVg",
                ShaderProgram = _pbrSsgiVgProgram!,
                VertexLayouts = [],
                CullMode = CullMode.None,
                DepthTest = true,
                DepthWrite = true,
                ColorAttachmentFormats = SsgiColorFormats(),
                DepthAttachmentFormat = TextureFormat.D32Float,
            });
        }
        InitializeClusterSkinning();
        _pbrVgPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardVg",
            ShaderProgram = _pbrVgProgram!,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = PbrColorFormats(),
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        _pbrTransparentPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardTransparent",
            ShaderProgram = _pbrTransparentProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            BlendMode = BlendMode.Alpha,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        _tonemapProgramHasPush = tonemapProgram.Reflection.PushConstants.Count > 0;
        _tonemapPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "Tonemap",
            ShaderProgram = _tonemapProgram,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            ColorAttachmentFormats = [TextureFormat.B8G8R8A8Srgb],
        });
        if (skyProgram.Reflection.PushConstants.Count > 0
            && skyProgram.Reflection.PushConstants[0].Size != (uint)Marshal.SizeOf<SkyConstants>())
        {
            throw new InvalidOperationException(
                $"Sky push constant ABI mismatch: shader reports {skyProgram.Reflection.PushConstants[0].Size} bytes, host uses {Marshal.SizeOf<SkyConstants>()} bytes.");
        }
        _skyProgram = _device.CreateShaderProgram(skyProgram);
        _skyPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "ProceduralSky",
            ShaderProgram = _skyProgram,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            DepthCompare = CompareOp.LessOrEqual,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        CreateCloudResources();
        InitializeSkinning();
        ShaderProgramDescription debugLinesProgram = _compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "DebugLines.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        _debugLinesProgram = _device.CreateShaderProgram(debugLinesProgram);
        _debugLinesPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "ColliderGizmoLines",
            ShaderProgram = _debugLinesProgram,
            VertexLayouts = [VertexLayoutDescription.FromStruct<DebugLineVertex>(
                new VertexAttributeDescription { Offset = 0, Format = VertexFormat.Float3 },
                new VertexAttributeDescription { Offset = 12, Format = VertexFormat.Float4 })],
            Topology = PrimitiveTopology.LineList,
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            BlendMode = BlendMode.None,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        if (_temporalEnabled)
        {
            _bloomPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "Bloom",
                ShaderProgram = _bloomProgram!,
            });
            _temporalPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "TemporalResolve",
                ShaderProgram = _temporalProgram!,
            });
            _ssgiPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "ScreenSpaceGI",
                ShaderProgram = _ssgiProgram!,
            });
            _ssgiResolvePipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "SsgiResolve",
                ShaderProgram = _ssgiResolveProgram!,
            });
            _giCompositePipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "GiComposite",
                ShaderProgram = _giCompositeProgram!,
            });
        }
        if (_rayTracingEnabled)
            CreateRayTracingPipelines();
        _shadowPushStages = shadowProgram.Reflection.PushConstants.Count > 0 ? shadowProgram.Reflection.PushConstants[0].Stages : ShaderStages.Vertex;
        _pbrPushStages = pbrProgram.Reflection.PushConstants.Count > 0 ? pbrProgram.Reflection.PushConstants[0].Stages : ShaderStages.Vertex;
        _tonemapPushStages = tonemapProgram.Reflection.PushConstants.Count > 0 ? tonemapProgram.Reflection.PushConstants[0].Stages : ShaderStages.Fragment;
        CreateParticleResources();
        CreateDecalTrailPipelines();
    }

    private void SyncScene()
    {
        _materialIdle = false;
        _frameMaterialResolutions.Clear();
        _frameTextureRevisions.Clear();
        bool loadingMeshes = LoadingMeshCount > 0;
        LoadingMeshCount = 0;
        FailedMeshCount = 0;
        if (_attachedScene is null)
            return;
        if (_sceneSyncVersion >= 0 && _attachedScene.HasChangeGap(_sceneSyncVersion))
            _sceneSyncVersion = -1;
        IReadOnlyList<SceneChange> changes = _attachedScene.ChangesSince(_sceneSyncVersion);
        long materialRevision = MaterialRevisionResolver?.Invoke() ?? 0;
        if (_sceneSyncVersion >= 0 && changes.Count == 0 && !loadingMeshes
            && _lastExternalResourceRevision == _externalResourceRevision && _lastMaterialRevision == materialRevision)
            return;
        if (_sceneSyncVersion >= 0 && !loadingMeshes && changes.All(change => change.Kind == SceneChangeKind.TransformChanged)
            && _lastExternalResourceRevision == _externalResourceRevision && _lastMaterialRevision == materialRevision)
        {
            SyncDynamicSceneState();
            _sceneSyncVersion = _attachedScene.ChangeVersion;
            _lastExternalResourceRevision = _externalResourceRevision;
            return;
        }
        _particleSystems.Clear();
        _sprites.Clear();
        _decals.Clear();
        _decalTrails.Clear();
        Dictionary<MeshRenderer, Transform?> activeComponents = _activeComponents;
        activeComponents.Clear();
        Engine.Scene.Camera? sceneCamera = null;
        GameObject? cameraObject = null;
        List<Light> sceneLights = _sceneLightBuffer;
        sceneLights.Clear();
        SkyColor = _attachedScene.SkyColor;
        _skyboxMode = _attachedScene.SkyboxMode;
        CloudsEnabled = _attachedScene.CloudsEnabled;
        CloudCoverage = _attachedScene.CloudCoverage;
        CloudDensity = _attachedScene.CloudDensity;
        CloudWindSpeed = _attachedScene.CloudWindSpeed;
        CloudPresets.Settings preset = CloudPresets.Get(_attachedScene.CloudPreset);
        CloudBottom = preset.Bottom;
        CloudTop = preset.Top;
        bool sunFound = false;
        _sceneTraversal.Clear();
        IReadOnlyList<GameObject> roots = _attachedScene.RootObjects;
        for (int i = roots.Count - 1; i >= 0; i--)
            _sceneTraversal.Push(roots[i]);
        while (_sceneTraversal.TryPop(out GameObject? gameObject))
        {
            if (!gameObject.Active)
                continue;
            IReadOnlyList<GameObject> children = gameObject.Children;
            for (int i = children.Count - 1; i >= 0; i--)
                _sceneTraversal.Push(children[i]);
            if (sceneCamera is null && gameObject.GetComponent<Engine.Scene.Camera>() is { } camera)
            {
                sceneCamera = camera;
                cameraObject = gameObject;
            }
            Engine.Scene.Light? light = gameObject.GetComponent<Engine.Scene.Light>();
            if (light is { Enabled: true })
            {
                if (light.Kind == LightKind.Directional && !sunFound)
                {
                    _sunDirection = -gameObject.Transform.Forward;
                    sunFound = true;
                }
                sceneLights.Add(light.Kind switch
                {
                    LightKind.Directional => Light.Directional(gameObject.Transform.Forward, light.Color, light.Intensity),
                    LightKind.Spot => Light.Spot(gameObject.Transform.Position, gameObject.Transform.Forward,
                        light.Color, light.Intensity, light.Range, light.InnerConeAngle, light.OuterConeAngle),
                    _ => Light.Point(gameObject.Transform.Position, light.Color, light.Intensity, light.Range),
                });
            }
            foreach (Component component in gameObject.Components)
            {
                if (component is DecalTrail { Enabled: true } trail)
                {
                    _decalTrails.Add(trail);
                    continue;
                }
                if (component is Decal { Enabled: true } decal)
                {
                    _decals.Add(decal);
                    continue;
                }
                if (component is ParticleSystem { Enabled: true } particleSystem)
                {
                    _particleSystems.Add(particleSystem);
                    continue;
                }
                if (component is SpriteRenderer { Enabled: true } sprite)
                {
                    _sprites.Add(sprite);
                    continue;
                }
                if (component is not MeshRenderer { Enabled: true } meshRenderer || meshRenderer.RenderingMode == MeshRenderingMode.Off
                    || (meshRenderer.Mesh is null && string.IsNullOrWhiteSpace(meshRenderer.ResourceKey)))
                    continue;
                GameObject? meshObject = meshRenderer.MeshTransform.Resolve(_attachedScene);
                if (!meshRenderer.MeshTransform.IsEmpty && meshObject is not { IsActiveInHierarchy: true })
                    continue;
                activeComponents.Add(meshRenderer, meshObject?.Transform);
            }
        }
        PrepareTrailMaterials();
        if (!sunFound)
        {
            Vector3 fallback = _attachedScene.SunDirection;
            _sunDirection = fallback.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                ? fallback.Normalized
                : new Vector3(0.35f, 0.45f, -0.55f);
        }
        if (sceneCamera is not null)
        {
            Camera.FieldOfViewY = MathUtil.Clamp(sceneCamera.FieldOfView, 1f, 179f) * MathUtil.DegToRad;
            Camera.NearPlane = sceneCamera.NearPlane;
            Camera.FarPlane = sceneCamera.FarPlane;
            Matrix4x4 cameraTransform = sceneCamera.Transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha);
            cameraTransform.Decompose(out _, out Quaternion cameraRotation, out Vector3 cameraPosition);
            Camera.Position = cameraPosition;
            Camera.Rotation = cameraRotation;
        }
        if (!ReferenceEquals(_activeSceneCamera, sceneCamera))
        {
            _activeSceneCamera = sceneCamera;
            ResetTemporalHistory();
        }
        _gameCameraPresent = sceneCamera is not null;
        CollectPostProcessEffects(cameraObject);
        if (!_editorMode)
        {
            EditorCamera.FieldOfViewY = Camera.FieldOfViewY;
            EditorCamera.NearPlane = Camera.NearPlane;
            EditorCamera.FarPlane = Camera.FarPlane;
            EditorCamera.Position = Camera.Position;
            EditorCamera.Rotation = Camera.Rotation;
            EditorCamera.AspectRatio = Camera.AspectRatio;
        }
        _lights.Clear();
        _lights.AddRange(sceneLights);
        if (PrefabPreviewLightingEnabled)
            _lights.AddRange(_prefabPreviewLights);
        List<MeshRenderer> componentKeys = _activeComponentKeys;
        componentKeys.Clear();
        foreach (MeshRenderer component in _sceneItems.Keys)
            componentKeys.Add(component);
        for (int index = 0; index < componentKeys.Count; index++)
        {
            MeshRenderer component = componentKeys[index];
            if (activeComponents.ContainsKey(component))
                continue;
            RemoveSceneComponent(component, _sceneItems[component]);
        }
        foreach ((MeshRenderer component, Transform? meshTransform) in activeComponents)
        {
            if (component.Parts.Count == 0)
            {
                SyncSinglePart(component, meshTransform);
                continue;
            }
            if (!_sceneItems.TryGetValue(component, out List<RenderItem?>? items))
            {
                items = [];
                _sceneItems[component] = items;
                _sceneMaterials[component] = [];
            }
            List<Material?> materials = _sceneMaterials[component];
            while (items.Count < component.Parts.Count)
            {
                items.Add(null);
                materials.Add(null);
            }
            while (items.Count > component.Parts.Count)
            {
                int last = items.Count - 1;
                RemoveScenePart(component, last);
                items.RemoveAt(last);
                materials.RemoveAt(last);
            }
            for (int partIndex = 0; partIndex < component.Parts.Count; partIndex++)
            {
                MeshPart part = component.Parts[partIndex];
                Mesh? mesh = ResolvePartMesh(component, part);
                if (mesh is null)
                {
                    RemoveScenePart(component, partIndex);
                    if (MeshImportFailedResolver?.Invoke(component.ResourceKey) == true)
                        FailedMeshCount++;
                    else
                        LoadingMeshCount++;
                    continue;
                }
                RenderItem? item = items[partIndex];
                if (item is not null && !ReferenceEquals(item.Mesh, mesh))
                {
                    RemoveScenePart(component, partIndex);
                    item = null;
                }
                bool created = item is null;
                if (item is null)
                {
                    Material material = CreateMaterial();
                    materials[partIndex] = material;
                    item = AddMesh(mesh, material, component.Transform.Position);
                    item.BoundTransform = component.Transform;
                    item.SourceRenderer = component;
                    items[partIndex] = item;
                }
                item.MeshTransform = component is SkinnedMeshRenderer
                    ? meshTransform ?? SkinnedRootTransform(component)
                    : meshTransform ?? ResolvePartTransform(part);
                ApplyItemSettings(item, component);
                SyncMaterial(component, partIndex, item.Material, part.Properties, part.MaterialAsset, created);
            }
        }
        CollectSkinningDispatches();
        _sceneSyncVersion = _attachedScene.ChangeVersion;
        _lastExternalResourceRevision = _externalResourceRevision;
        _lastMaterialRevision = materialRevision;
    }

    private void SyncDynamicSceneState()
    {
        if (_attachedScene is null)
            return;
        Engine.Scene.Camera? sceneCamera = _attachedScene.FindComponents<Engine.Scene.Camera>(false).FirstOrDefault();
        if (sceneCamera is not null)
        {
            Camera.FieldOfViewY = MathUtil.Clamp(sceneCamera.FieldOfView, 1f, 179f) * MathUtil.DegToRad;
            Camera.NearPlane = sceneCamera.NearPlane;
            Camera.FarPlane = sceneCamera.FarPlane;
            Matrix4x4 cameraTransform = sceneCamera.Transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha);
            cameraTransform.Decompose(out _, out Quaternion cameraRotation, out Vector3 cameraPosition);
            Camera.Position = cameraPosition;
            Camera.Rotation = cameraRotation;
        }
        _gameCameraPresent = sceneCamera is not null;
        _lights.Clear();
        bool sunFound = false;
        foreach (Engine.Scene.Light light in _attachedScene.FindComponents<Engine.Scene.Light>(false))
        {
            if (!light.Enabled)
                continue;
            GameObject owner = light.Owner;
            if (light.Kind == LightKind.Directional && !sunFound)
            {
                _sunDirection = -owner.Transform.Forward;
                sunFound = true;
            }
            _lights.Add(light.Kind switch
            {
                LightKind.Directional => Light.Directional(owner.Transform.Forward, light.Color, light.Intensity),
                LightKind.Spot => Light.Spot(owner.Transform.Position, owner.Transform.Forward, light.Color, light.Intensity, light.Range, light.InnerConeAngle, light.OuterConeAngle),
                _ => Light.Point(owner.Transform.Position, light.Color, light.Intensity, light.Range),
            });
        }
        if (!sunFound)
        {
            Vector3 fallback = _attachedScene.SunDirection;
            _sunDirection = fallback.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                ? fallback.Normalized
                : new Vector3(0.35f, 0.45f, -0.55f);
        }
        if (PrefabPreviewLightingEnabled)
            _lights.AddRange(_prefabPreviewLights);
    }

    private void SyncSinglePart(MeshRenderer component, Transform? meshTransform)
    {
        if (!_sceneItems.TryGetValue(component, out List<RenderItem?>? items))
        {
            items = [];
            _sceneItems[component] = items;
            _sceneMaterials[component] = [];
        }
        List<Material?> materials = _sceneMaterials[component];
        while (items.Count > 1)
        {
            int last = items.Count - 1;
            RemoveScenePart(component, last);
            items.RemoveAt(last);
            materials.RemoveAt(last);
        }
        if (items.Count == 0)
            items.Add(null);
        if (materials.Count == 0)
            materials.Add(null);
        bool created = items[0] is null;
        if (created)
        {
            Mesh? mesh = ResolveMesh(component);
            if (mesh is null)
            {
                if (MeshImportFailedResolver?.Invoke(component.ResourceKey) == true)
                    FailedMeshCount++;
                else
                    LoadingMeshCount++;
                return;
            }
            Material material = CreateMaterial();
            materials[0] = material;
            RenderItem item = AddMesh(mesh, material, component.Transform.Position);
            item.BoundTransform = component.Transform;
            item.SourceRenderer = component;
            items[0] = item;
        }
        RenderItem current = items[0]!;
        current.MeshTransform = meshTransform;
        ApplyItemSettings(current, component);
        SyncMaterial(component, 0, current.Material, MaterialProperties.FromComponent(component), component.MaterialAsset, created);
    }

    private void ApplyItemSettings(RenderItem item, MeshRenderer component)
    {
        if (item.RenderingMode != component.RenderingMode)
        {
            item.RenderingMode = component.RenderingMode;
            ResetTemporalHistory();
        }
    }

    private Transform? ResolvePartTransform(MeshPart part)
    {
        if (part.MeshTransform.IsEmpty || _attachedScene is null)
            return null;
        return part.MeshTransform.Resolve(_attachedScene)?.Transform;
    }

    private static Transform SkinnedRootTransform(MeshRenderer component)
    {
        Transform current = component.Transform;
        while (current.Parent is { } parent)
            current = parent;
        return current;
    }

    private Mesh? ResolvePartMesh(MeshRenderer component, MeshPart part)
    {
        bool skinned = component is SkinnedMeshRenderer;
        string key = (skinned ? "skinned|" : string.Empty) + component.ResourceKey + "|" + part.PartId;
        if (part.Mesh is not null && string.Equals(part.MeshKey, key, StringComparison.Ordinal))
            return part.Mesh;
        if (string.IsNullOrEmpty(part.PartId))
        {
            Func<string, Mesh?>? resolver = (skinned ? SkinnedMeshRequestResolver : null) ?? MeshRequestResolver;
            part.Mesh = resolver?.Invoke(component.ResourceKey);
        }
        else
        {
            Func<string, string, Mesh?>? resolver = (skinned ? SkinnedModelPartRequestResolver : null) ?? ModelPartRequestResolver;
            part.Mesh = resolver?.Invoke(component.ResourceKey, part.PartId);
        }
        part.MeshKey = key;
        return part.Mesh;
    }

    private void RemoveSceneComponent(MeshRenderer component, List<RenderItem?> items)
    {
        for (int partIndex = 0; partIndex < items.Count; partIndex++)
            RemoveScenePart(component, partIndex);
        _sceneItems.Remove(component);
        _sceneMaterials.Remove(component);
    }

    private void RemoveScenePart(MeshRenderer component, int partIndex)
    {
        if (!_sceneItems.TryGetValue(component, out List<RenderItem?>? items)
            || partIndex < 0 || partIndex >= items.Count)
            return;
        RenderItem? item = items[partIndex];
        if (item is null)
            return;
        _items.Remove(item);
        items[partIndex] = null;
        _sceneMaterialStates.Remove((component, partIndex));
        if (_sceneMaterials.TryGetValue(component, out List<Material?>? materials)
            && partIndex < materials.Count && materials[partIndex] is { } material)
        {
            _materials.Remove(material);
            _rhi?.Retire(material);
            materials[partIndex] = null;
        }
    }

    private void EnsureMaterialIdle()
    {
        if (_materialIdle)
            return;
        _rhi?.WaitIdle();
        _materialIdle = true;
    }

    private IEnumerable<RenderItem> AllSceneItems()
    {
        foreach (TerrainState state in _terrainStates.Values)
            foreach (TerrainChunk chunk in state.Chunks.Values)
                yield return chunk.Item;
        foreach (List<RenderItem?> items in _sceneItems.Values)
        {
            foreach (RenderItem? item in items)
            {
                if (item is not null)
                    yield return item;
            }
        }
    }

    private IEnumerable<Material> AllSceneMaterials()
    {
        foreach (List<Material?> materials in _sceneMaterials.Values)
        {
            foreach (Material? material in materials)
            {
                if (material is not null)
                    yield return material;
            }
        }
    }

    private void SyncMaterial(MeshRenderer component, int partIndex, Material material, MaterialProperties partProperties, AssetReference materialAsset, bool created)
    {
        ResolvedMaterial? resolved = null;
        if (!materialAsset.IsEmpty && !_frameMaterialResolutions.TryGetValue(materialAsset, out resolved))
        {
            resolved = MaterialResolver?.Invoke(materialAsset);
            _frameMaterialResolutions[materialAsset] = resolved;
        }
        MaterialProperties properties = materialAsset.IsEmpty
            ? partProperties
            : resolved?.Properties ?? new MaterialProperties();
        MaterialTextureReferences references = MaterialTextureReferences.From(properties);
        TextureRevisions revisions = new(
            TextureRevision(references.Albedo, MaterialTextureSlot.Albedo),
            TextureRevision(references.Metallic, MaterialTextureSlot.Metallic),
            TextureRevision(references.Roughness, MaterialTextureSlot.Roughness),
            TextureRevision(references.Normal, MaterialTextureSlot.Normal),
            TextureRevision(references.AmbientOcclusion, MaterialTextureSlot.AmbientOcclusion),
            TextureRevision(references.Emission, MaterialTextureSlot.Emission),
            TextureRevision(references.Height, MaterialTextureSlot.Height));
        SceneMaterialState state = new(properties, resolved?.Revision ?? 0, revisions);
        (MeshRenderer Component, int Part) stateKey = (component, partIndex);
        _sceneMaterialStates.TryGetValue(stateKey, out SceneMaterialState? previous);
        if (previous == state)
            return;
        bool texturesChanged = previous is null || MaterialTextureReferences.From(previous.Properties) != references
            || previous.TextureRevisions != revisions;
        if (!created)
            EnsureMaterialIdle();
        MaterialData oldData = material.ToData();
        material.AlbedoColor = properties.AlbedoColor;
        material.Metallic = properties.Metallic;
        material.Roughness = properties.Roughness;
        material.EmissiveIntensity = properties.EmissiveIntensity;
        material.Opacity = properties.Opacity;
        material.Transparent = properties.Transparent;
        material.EmissionColor = properties.EmissionColor;
        material.LegacyEmission = properties.LegacyEmission;
        material.UvScale = properties.UvScale;
        material.UvOffset = properties.UvOffset;
        material.NormalScale = properties.NormalScale;
        material.AoStrength = properties.AoStrength;
        material.MetallicChannel = properties.MetallicChannel;
        material.RoughnessChannel = properties.RoughnessChannel;
        material.AmbientOcclusionChannel = properties.AmbientOcclusionChannel;
        if (texturesChanged)
            ApplyMaterialTextures(references, material);
        material.ParamsDirty |= !oldData.Equals(material.ToData());
        _sceneMaterialStates[stateKey] = state;
    }

    private long TextureRevision(AssetReference reference, MaterialTextureSlot slot)
    {
        if (reference.IsEmpty)
            return 0;
        if (_frameTextureRevisions.TryGetValue((reference, slot), out long revision))
            return revision;
        try
        {
            revision = TextureRevisionResolver?.Invoke(reference, slot) ?? 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            revision = -1;
        }
        _frameTextureRevisions[(reference, slot)] = revision;
        return revision;
    }

    private void ApplyMaterialTextures(MaterialTextureReferences references, Material material)
    {
        material.AlbedoTexture = ResolveTexture(references.Albedo, MaterialTextureSlot.Albedo);
        material.MetallicTexture = ResolveTexture(references.Metallic, MaterialTextureSlot.Metallic);
        material.RoughnessTexture = ResolveTexture(references.Roughness, MaterialTextureSlot.Roughness);
        material.NormalTexture = ResolveTexture(references.Normal, MaterialTextureSlot.Normal);
        material.AmbientOcclusionTexture = ResolveTexture(references.AmbientOcclusion, MaterialTextureSlot.AmbientOcclusion);
        material.EmissionTexture = ResolveTexture(references.Emission, MaterialTextureSlot.Emission);
        material.HeightTexture = ResolveTexture(references.Height, MaterialTextureSlot.Height);
        MaterialTextureSet textures = material.ResolveTextures(_defaultMaterialTextures!);
        if (material.TransparentSet is not null)
            WriteMaterialTextures(material.TransparentSet, textures);
        if (material.RtTransparentSet is not null)
            WriteMaterialTextures(material.RtTransparentSet, textures);
        material.Set!.WriteTexture(1, textures.Albedo);
        material.Set.WriteTexture(2, textures.Metallic);
        material.Set.WriteTexture(3, textures.Roughness);
        material.Set.WriteTexture(4, textures.Normal);
        material.Set.WriteTexture(5, textures.AmbientOcclusion);
        material.Set.WriteTexture(7, textures[MaterialTextureSlot.Emission]);
        if (material.RtPrepassSet is { } prepassSet)
            WriteRtPrepassTextures(prepassSet, textures);
        if (material.RtGiPrepassSet is { } giPrepassSet)
            WriteRtPrepassTextures(giPrepassSet, textures);
        if (material.RtVgPrepassSet is { } vgPrepassSet)
            WriteRtVgPrepassTextures(vgPrepassSet, textures);
        if (material.RtVgGiPrepassSet is { } vgGiPrepassSet)
            WriteRtVgPrepassTextures(vgGiPrepassSet, textures);
        if (material.RtSet is not null)
        {
            material.RtSet.WriteTexture(1, textures.Albedo);
            material.RtSet.WriteTexture(2, textures.Metallic);
            material.RtSet.WriteTexture(3, textures.Roughness);
            material.RtSet.WriteTexture(4, textures.Normal);
            material.RtSet.WriteTexture(5, textures.AmbientOcclusion);
            material.RtSet.WriteTexture(7, textures[MaterialTextureSlot.Emission]);
        }
        if (material.VgSet is not null)
            WriteVirtualGeometryMaterialTextures(material.VgSet, textures);
        if (material.RtVgSet is not null)
            WriteVirtualGeometryMaterialTextures(material.RtVgSet, textures);
        if (material.SsgiSet is not null)
            WriteMaterialTextures(material.SsgiSet, textures);
        if (material.RtSsgiSet is not null)
            WriteMaterialTextures(material.RtSsgiSet, textures);
        if (material.SsgiVgSet is not null)
            WriteVirtualGeometryMaterialTextures(material.SsgiVgSet, textures);
        if (material.RtSsgiVgSet is not null)
            WriteVirtualGeometryMaterialTextures(material.RtSsgiVgSet, textures);
    }

    private ITexture? ResolveTexture(AssetReference reference, MaterialTextureSlot slot) =>
        reference.IsEmpty || TextureResolver is null ? null : TextureResolver(reference, slot);

    private Mesh? ResolveMesh(MeshRenderer component)
    {
        if (component.Mesh is not null)
            return component.Mesh;
        if (!string.IsNullOrEmpty(component.PartId) && ModelPartRequestResolver is not null)
        {
            component.Mesh = ModelPartRequestResolver(component.ResourceKey, component.PartId);
            return component.Mesh;
        }
        if (MeshRequestResolver is not null)
        {
            component.Mesh = MeshRequestResolver(component.ResourceKey);
            return component.Mesh;
        }
        if (MeshResolver is null)
            throw new InvalidOperationException("MeshResolver must be configured to resolve MeshRenderer resources.");
        Mesh mesh = MeshResolver(component.ResourceKey) ?? throw new InvalidOperationException($"Mesh '{component.ResourceKey}' could not be resolved.");
        component.Mesh = mesh;
        return mesh;
    }

    private float EnvironmentLightIntensity() =>
        Vector3.Dot(EnvironmentLightRadiance(), new Vector3(0.2126f, 0.7152f, 0.0722f));

    private Vector3 EnvironmentLightRadiance()
    {
        Vector3 radiance = Vector3.Zero;
        for (int index = 0; index < _directionalLightCount; index++)
        {
            Light light = _activeLights[index];
            radiance += light.Color * light.Intensity;
        }
        if (_directionalLightCount > 0)
            radiance /= _directionalLightCount;
        return Vector3.Min(radiance, Vector3.One);
    }

    private void UpdateLights()
    {
        AppendParticleLights();
        _clusteredLights.Clear();
        _directionalShadowLightIndex = -1;
        float brightestDirectional = 0f;
        foreach (Light light in _lights)
        {
            if (light.Type != LightType.Directional || !IsActiveClusterLight(light))
                continue;
            float contribution = Vector3.Dot(light.Color, new Vector3(0.2126f, 0.7152f, 0.0722f)) * light.Intensity;
            if (contribution > brightestDirectional)
            {
                _directionalShadowLightIndex = _clusteredLights.Count;
                brightestDirectional = contribution;
            }
            _clusteredLights.Add(light);
        }
        _directionalLightCount = _clusteredLights.Count;
        foreach (Light light in _lights)
        {
            if (light.Type != LightType.Directional && IsActiveClusterLight(light))
                _clusteredLights.Add(light);
        }
        _activeLights = _clusteredLights;
    }

    private void CreateShadowPipeline()
    {
        _shadowPipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "ShadowDepth",
            ShaderProgram = _shadowProgram!,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            DepthBiasEnabled = true,
            DepthBiasConstant = _shadowConstantBias,
            DepthBiasSlope = _shadowSlopeBias,
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
    }

    private IDescriptorSet CreateRtPrepassSet(IShaderProgram program, Material material, MaterialTextureSet textures)
    {
        IDescriptorSet set = program.CreateDescriptorSet(1);
        set.WriteUniformBuffer(0, material.ParamsBuffer);
        WriteRtPrepassTextures(set, textures);
        set.WriteSampler(6, _linearSampler!);
        return set;
    }

    private IDescriptorSet CreateRtVgPrepassSet(IShaderProgram program, Material material)
    {
        MaterialTextureSet textures = material.ResolveTextures(_defaultMaterialTextures!);
        IDescriptorSet set = CreateRtPrepassSet(program, material, textures);
        set.WriteTexture(8, textures[MaterialTextureSlot.Height]);
        return set;
    }

    private static void WriteRtVgPrepassTextures(IDescriptorSet set, MaterialTextureSet textures)
    {
        WriteRtPrepassTextures(set, textures);
        set.WriteTexture(8, textures[MaterialTextureSlot.Height]);
    }

    private static void WriteRtPrepassTextures(IDescriptorSet set, MaterialTextureSet textures)
    {
        set.WriteTexture(3, textures.Roughness);
        set.WriteTexture(4, textures.Normal);
    }

    private RenderGraphResource DeclareGiSurface(string name, Size2D extent) => _graph!.DeclareTransientTexture(name, new TextureDescription
    {
        Extent = extent,
        Format = TextureFormat.R32G32B32A32Float,
    });

    private IGraphicsPipeline CreateRtPrepassPipeline(IShaderProgram program, bool giSurface, bool virtualGeometry = false) => _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
    {
        Name = (giSurface ? "RtGiPrepass" : "RtPrepass") + (virtualGeometry ? "Vg" : ""),
        ShaderProgram = program,
        VertexLayouts = virtualGeometry ? [] : [Vertex.Layout],
        CullMode = CullMode.None,
        ColorAttachmentFormats = giSurface
            ? [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float, TextureFormat.R32G32B32A32Float]
            : [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float],
        DepthAttachmentFormat = TextureFormat.D32Float,
    });

    private const uint RtMaxRecursionDepth = 2;
    private const uint RtHitPayloadBytes = 80;
    private const uint RtShadowPayloadBytes = 8;
    private const uint RtAttributeBytes = 8;

    private void CreateRayTracingPipelines()
    {
        Dictionary<string, string?> rtDefines = PbrDefines();
        rtDefines["RT_SHADOWS"] = "1";
        List<TextureFormat> pbrColorFormats = PbrColorFormats();
        ShaderProgramDescription rtPrepassProgram = _compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "RtPrepass.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
        ShaderProgramDescription rtShadowProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtShadows.slang"),
            [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")]);
        Dictionary<string, string?> rtMaterialDefines = new()
        {
            ["RT_MATERIAL_TEXTURE_COUNT"] = _rtReflectionTextureArraySize.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        ShaderProgramDescription rtReflectionProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtReflections.slang"),
            [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")],
            rtMaterialDefines);
        ShaderProgramDescription pbrRtProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            rtDefines);
        _rtPrepassProgram = _device!.CreateShaderProgram(rtPrepassProgram);
        _rtShadowProgram = _device.CreateShaderProgram(rtShadowProgram);
        _rtReflectionProgram = _device.CreateShaderProgram(rtReflectionProgram);
        _pbrRtProgram = _device.CreateShaderProgram(pbrRtProgram);
        Dictionary<string, string?> rtSsgiDefines = PbrDefines(ssgi: true);
        rtSsgiDefines["RT_SHADOWS"] = "1";
        _pbrRtSsgiProgram = _device.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            rtSsgiDefines));
        Dictionary<string, string?> transparentDefines = new(rtDefines) { ["TRANSPARENT_PASS"] = "1" };
        _pbrRtTransparentProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], transparentDefines));
        _rtPrepassPipeline = CreateRtPrepassPipeline(_rtPrepassProgram, giSurface: false);
        InitializeRtDynamicGeometry();
        _rtGiPrepassProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtPrepass.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            new Dictionary<string, string?> { ["RT_GI_SURFACE"] = "1" }));
        _rtGiPrepassPipeline = CreateRtPrepassPipeline(_rtGiPrepassProgram, giSurface: true);
        string prepassPath = Path.Combine(_shaderDirectory, "RtPrepass.slang");
        _rtVgPrepassProgram = _device.CreateShaderProgram(_compiler.CompileProgram(prepassPath,
            [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
            VirtualizedGeometryDefines(new())));
        _rtVgGiPrepassProgram = _device.CreateShaderProgram(_compiler.CompileProgram(prepassPath,
            [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
            VirtualizedGeometryDefines(new() { ["RT_GI_SURFACE"] = "1" })));
        _rtVgPrepassPipeline = CreateRtPrepassPipeline(_rtVgPrepassProgram, giSurface: false, virtualGeometry: true);
        _rtVgGiPrepassPipeline = CreateRtPrepassPipeline(_rtVgGiPrepassProgram, giSurface: true, virtualGeometry: true);
        _rtShadowPipeline = _device.CreateRayTracingPipeline(new RayTracingPipelineDescription
        {
            Name = "RtShadows",
            ShaderProgram = _rtShadowProgram,
            Groups =
            [
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 0 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 1 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.TrianglesHit, ClosestHitShader = 2 },
            ],
            MaxRecursionDepth = RtMaxRecursionDepth,
            MaxPayloadSizeInBytes = RtShadowPayloadBytes,
            MaxAttributeSizeInBytes = RtAttributeBytes,
        });
        _rtShadowSbt = new ShaderBindingTable(_device, _rtShadowPipeline, 0, [1], [2]);

        _rtReflectionPipeline = _device.CreateRayTracingPipeline(new RayTracingPipelineDescription
        {
            Name = "RtReflections",
            ShaderProgram = _rtReflectionProgram,
            Groups =
            [
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 0 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 1 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.TrianglesHit, ClosestHitShader = 2 },
            ],
            MaxRecursionDepth = RtMaxRecursionDepth,
            MaxPayloadSizeInBytes = RtHitPayloadBytes,
            MaxAttributeSizeInBytes = RtAttributeBytes,
        });
        _rtReflectionSbt = new ShaderBindingTable(_device, _rtReflectionPipeline, 0, [1], [2]);
        ShaderProgramDescription rtGiProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtGi.slang"),
            [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")],
            rtMaterialDefines);
        _rtGiProgram = _device.CreateShaderProgram(rtGiProgram);
        _rtGiPipeline = _device.CreateRayTracingPipeline(new RayTracingPipelineDescription
        {
            Name = "RtGi",
            ShaderProgram = _rtGiProgram,
            Groups =
            [
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 0 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 1 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.TrianglesHit, ClosestHitShader = 2 },
            ],
            MaxRecursionDepth = RtMaxRecursionDepth,
            MaxPayloadSizeInBytes = RtHitPayloadBytes,
            MaxAttributeSizeInBytes = RtAttributeBytes,
        });
        _rtGiSbt = new ShaderBindingTable(_device, _rtGiPipeline, 0, [1], [2]);
        _rtaoProgram = _device.CreateShaderProgram(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RTAO.slang"),
            [(ShaderStage.RayGeneration, "rayGen"), (ShaderStage.Miss, "missMain"), (ShaderStage.ClosestHit, "closestHitMain")],
            rtMaterialDefines));
        _rtaoPipeline = _device.CreateRayTracingPipeline(new RayTracingPipelineDescription
        {
            Name = "RtAmbientOcclusion",
            ShaderProgram = _rtaoProgram,
            Groups =
            [
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 0 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.General, GeneralShader = 1 },
                new RayTracingShaderGroup { Type = RayTracingShaderGroupType.TrianglesHit, ClosestHitShader = 2 },
            ],
            MaxRecursionDepth = RtMaxRecursionDepth,
            MaxPayloadSizeInBytes = 4,
            MaxAttributeSizeInBytes = RtAttributeBytes,
        });
        _rtaoSbt = new ShaderBindingTable(_device, _rtaoPipeline, 0, [1], [2]);
        _pbrRtPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardRt",
            ShaderProgram = _pbrRtProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = pbrColorFormats,
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        InitializeVirtualizedGeometry(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
            VirtualizedGeometryDefines(rtDefines)), rayTracing: true);
        _pbrRtVgPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardRtVg",
            ShaderProgram = _pbrRtVgProgram!,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = pbrColorFormats,
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        _pbrRtSsgiPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardRtSsgi",
            ShaderProgram = _pbrRtSsgiProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = SsgiColorFormats(),
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        InitializeVirtualizedGeometry(_compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "PBR.slang"),
            [(ShaderStage.Vertex, "vsVg"), (ShaderStage.Fragment, "psMain")],
            VirtualizedGeometryDefines(rtSsgiDefines)), rayTracing: true, ssgi: true);
        _pbrRtSsgiVgPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardRtSsgiVg",
            ShaderProgram = _pbrRtSsgiVgProgram!,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            ColorAttachmentFormats = SsgiColorFormats(),
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        _pbrRtTransparentPipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "PBRForwardRtTransparent",
            ShaderProgram = _pbrRtTransparentProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            BlendMode = BlendMode.Alpha,
            ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float],
            DepthAttachmentFormat = TextureFormat.D32Float,
        });
        ShaderProgramDescription rtFilterProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtFilter.slang"),
            [(ShaderStage.Compute, "csMain")]);
        ShaderProgramDescription rtCompositeProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtComposite.slang"),
            [(ShaderStage.Compute, "csMain")]);
        _rtFilterProgram = _device.CreateShaderProgram(rtFilterProgram);
        ShaderProgramDescription rtTemporalProgram = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtTemporal.slang"), [(ShaderStage.Compute, "csMain")]);
        ValidateRtPushAbi(rtTemporalProgram.Reflection, RtDenoiseConstants.SizeInBytes, "RT temporal denoiser");
        _rtTemporalProgram = _device.CreateShaderProgram(rtTemporalProgram);
        _rtTemporalPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "RtTemporalDenoiser",
            ShaderProgram = _rtTemporalProgram,
        });
        _rtCompositeProgram = _device.CreateShaderProgram(rtCompositeProgram);
        _rtFilterPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "RtFilter",
            ShaderProgram = _rtFilterProgram,
        });
        _rtCompositePipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "RtComposite",
            ShaderProgram = _rtCompositeProgram,
        });
        ValidateRtPushAbi(rtFilterProgram.Reflection, RtFilterConstants.SizeInBytes, "RT filter");
        ValidateRtPushAbi(rtCompositeProgram.Reflection, RtCompositeConstants.SizeInBytes, "RT composite");
        _rtFilterPushStages = rtFilterProgram.Reflection.PushConstants.Count > 0
            ? rtFilterProgram.Reflection.PushConstants[0].Stages
            : ShaderStages.Compute;
        _rtCompositePushStages = rtCompositeProgram.Reflection.PushConstants.Count > 0
            ? rtCompositeProgram.Reflection.PushConstants[0].Stages
            : ShaderStages.Compute;
        _rtPrepassPushStages = rtPrepassProgram.Reflection.PushConstants.Count > 0
            ? rtPrepassProgram.Reflection.PushConstants[0].Stages
            : ShaderStages.Vertex;

    }

    private Dictionary<string, string?> PbrDefines(bool ssgi = false)
    {
        Dictionary<string, string?> defines = _temporalEnabled
            ? new Dictionary<string, string?> { ["TEMPORAL_MRT"] = "1" }
            : [];
        if (_rayTracingEnabled)
            defines["SPECULAR_MRT"] = "1";
        if (ssgi && _temporalEnabled)
            defines["SSGI_MRT"] = "1";
        defines["SSR_MRT"] = "1";
        return defines;
    }

    private List<TextureFormat> SsgiColorFormats()
    {
        List<TextureFormat> formats = PbrColorFormats(includeSsr: false);
        if (!_rayTracingEnabled)
            formats.Add(TextureFormat.R16G16B16A16Float);
        formats.Add(TextureFormat.R16G16B16A16Float);
        formats.Add(TextureFormat.R16G16B16A16Float);
        formats.Add(TextureFormat.R16G16B16A16Float);
        return formats;
    }

    private List<TextureFormat> PbrColorFormats(bool includeSsr = true)
    {
        List<TextureFormat> formats = [TextureFormat.R16G16B16A16Float];
        formats.Add(TextureFormat.R16G16B16A16Float);
        if (_rayTracingEnabled)
        {
            formats.Add(TextureFormat.R16G16B16A16Float);
            formats.Add(TextureFormat.R16G16B16A16Float);
            formats.Add(TextureFormat.R16G16B16A16Float);
        }
        if (includeSsr)
            formats.Add(TextureFormat.R16G16B16A16Float);
        return formats;
    }

    private static void ValidateRtPushAbi(PipelineReflection reflection, int expectedSize, string name)
    {
        uint pushSize = reflection.PushConstants.Count > 0 ? reflection.PushConstants[0].Size : 0;
        if (pushSize != (uint)expectedSize)
            throw new InvalidOperationException(
                $"{name} push constant ABI mismatch: shader reports {pushSize} bytes, host uses {expectedSize} bytes.");
    }

    private ShadowMode EffectiveShadowMode => !_rayTracingEnabled || !_rtMasterEnabled
        ? (_shadowMode == ShadowMode.RayTraced ? ShadowMode.Cascaded : _shadowMode)
        : _shadowMode;

    private bool UseRasterShadows(bool canTrace) => EffectiveShadowMode == ShadowMode.Cascaded
        || (EffectiveShadowMode == ShadowMode.RayTraced && !canTrace);

    private bool ShouldRenderShadowAtlas(ShadowData shadow, bool gameView)
    {
        bool canTrace = gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame;
        return UseRasterShadows(canTrace) || UseParticleCascades(canTrace, shadow, gameView);
    }

    private bool UseParticleCascades(bool canTrace, ShadowData shadow, bool gameView) =>
        canTrace && EffectiveShadowMode == ShadowMode.RayTraced
        && shadow.LightIndex >= 0 && shadow.LightDirectionAndStrength.W > 0f
        && HasParticleShadowCasters(gameView);

    private ShadowData BuildShadowData(Camera camera, IReadOnlyList<ShadowCasterBounds> casterBounds)
    {
        int lightIndex = _directionalShadowLightIndex;
        Light? light = lightIndex >= 0 ? _activeLights[lightIndex] : null;
        CascadedShadowSettings settings = EffectiveShadowMode == ShadowMode.Off
            ? _shadowSettings with { Strength = 0f }
            : _shadowSettings with { Strength = Math.Clamp(_shadowSettings.Strength * ShadowIntensity, 0f, 3f) };
        return CascadedShadows.Build(
            camera,
            light,
            lightIndex,
            settings,
            casterBounds);
    }

    private ITexture? TryGetGraphTexture(RenderGraphResource resource)
    {
        try
        {
            return _graph?.GetTexture(resource);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private readonly record struct MaterialTextureReferences(
        AssetReference Albedo,
        AssetReference Metallic,
        AssetReference Roughness,
        AssetReference Normal,
        AssetReference AmbientOcclusion,
        AssetReference Emission,
        AssetReference Height)
    {
        public static MaterialTextureReferences From(MaterialProperties component) => new(
            component.AlbedoTexture,
            component.MetallicTexture,
            component.RoughnessTexture,
            component.NormalTexture,
            component.AmbientOcclusionTexture,
            component.EmissionTexture,
            component.HeightTexture);
    }

    private sealed class RayTracingBuildGraphSlot(RayTracingScene scene, RayTracingFrameSlotReadiness readiness, int frameSlot)
    {
        public RayTracingScene Scene { get; } = scene;
        public RayTracingFrameSlotReadiness Readiness { get; } = readiness;
        public int FrameSlot { get; } = frameSlot;
        public RenderGraphBufferResource Instances { get; init; } = null!;
        public RenderGraphBufferResource Scratch { get; init; } = null!;
        public RenderGraphAccelerationStructureResource TopLevel { get; init; } = null!;
        public RenderGraphPass Pass { get; set; } = null!;
        public RenderGraphPass DynamicGeometry { get; set; } = null!;
        public bool Enabled { get; set; }
        public bool Recorded { get; set; }
    }

    private sealed record SceneMaterialState(MaterialProperties Properties, long Revision, TextureRevisions TextureRevisions);

    private readonly record struct TextureRevisions(long Albedo, long Metallic, long Roughness, long Normal, long AmbientOcclusion, long Emission, long Height);

    private static string ResolveShaderDirectory(string requested)
    {
        List<string> candidates = [requested, Path.Combine(AppContext.BaseDirectory, "Shaders")];
        string? current = Directory.GetCurrentDirectory();
        for (int index = 0; index < 4 && current is not null; index++)
        {
            candidates.Add(Path.Combine(current, "Shaders"));
            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar));
        }
        foreach (string candidate in candidates)
        {
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "PBR.slang")))
                return candidate;
            if (Engine.Core.VirtualFileSystem.Exists(Path.Combine(candidate, "PBR.slang")))
                return Path.GetFullPath(candidate);
        }
        throw new DirectoryNotFoundException("Shader directory not found. Searched: " + string.Join(", ", candidates.Select(Path.GetFullPath)));
    }

    private static byte[] BlackHalfPixel() => new byte[8];

    private static ReadOnlySpan<byte> StructuredSpan<T>(in T value) where T : unmanaged =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(in value, 1));

    public void Shutdown()
    {
        if (_frameGenerationRequested)
            _log?.Information($"Frame Generation totals: submitted {SubmittedFrameCount} real frames; "
                + $"observed {PresentedFrameCount} presents ({PresentedFrameCount - _generatedPresentCount} real, {_generatedPresentCount} generated).");
        StopFrameGeneration("the renderer shut down.");
        _rhi?.WaitIdle();
        _rhi?.DrainAllRetired();
        _persistentGpuScene?.Dispose();
        _persistentGpuScene = null;
        foreach (TerrainPreparation preparation in _preparedTerrains.Values.ToArray())
            preparation.Dispose();
        ClearTerrainMeshes();
        foreach (TerrainMaterialPipeline terrainPipeline in _terrainMaterialPipelines.Values)
            terrainPipeline.Dispose();
        _terrainMaterialPipelines.Clear();
        DisposePresentationTextures();
        DisposeVendorShaders();
        foreach (List<IDescriptorSet> frameSets in _frameSets)
        {
            foreach (IDescriptorSet frameSet in frameSets)
                frameSet.Dispose();
            frameSets.Clear();
        }
        _frameSets = [];
        foreach (var slot in _debugLinesBuffers)
            slot.Buffer?.Dispose();
        _debugLinesBuffers = [];
        DisposeSceneHandles();
        _sceneMaterials.Clear();
        _sceneMaterialStates.Clear();
        _sceneItems.Clear();
        _scenePreviousModels.Clear();
        _gamePreviousModels.Clear();
        ReleaseSkinPalettes(_attachedScene);
        _attachedScene = null;
        foreach (Material material in _materials)
            material.Dispose();
        _materials.Clear();
        DisposeDecalTrails();
        DisposeDecals();
        DisposeParticleResources();
        if (_sceneRayTracingScene is not null || _gameRayTracingScene is not null)
            _log?.Information($"Ray tracing statistics: BLAS builds {BottomLevelBuilds}, BLAS refits {RtBottomLevelRefits}, TLAS builds/updates {RtTopLevelBuilds}/{RtTopLevelUpdates}, trace skips {RtTraceSkipCount}, skin draws {SkinnedDrawCount}");
        _sceneRayTracingScene?.Dispose();
        _sceneRayTracingScene = null;
        _gameRayTracingScene?.Dispose();
        _gameRayTracingScene = null;
        _defaultMaterialTextures?.Dispose();
        _bloomFallbackTexture?.Dispose();
        _bloomFallbackTexture = null;
        _iblResources?.Dispose();
        _iblResources = null;
        _sceneHistory.Dispose();
        _gameHistory.Dispose();
        _sceneGiHistory.Dispose();
        _gameGiHistory.Dispose();
        _sceneReflectionHistory.Dispose();
        _gameReflectionHistory.Dispose();
        _sceneAoHistory.Dispose();
        _gameAoHistory.Dispose();
        _sceneAoGeometryHistory.Dispose();
        _gameAoGeometryHistory.Dispose();
        _shadowCompareSampler?.Dispose();
        _linearSampler?.Dispose();
        _uniformRing?.Dispose();
        _graph?.Dispose();
        _rtShadowSbt?.Dispose();
        _rtShadowSbt = null;
        _rtReflectionSbt?.Dispose();
        _rtReflectionSbt = null;
        _rtGiSbt?.Dispose();
        _rtGiSbt = null;
        _rtaoSbt?.Dispose();
        _rtaoSbt = null;
        _rtShadowPipeline?.Dispose();
        _rtShadowPipeline = null;
        _rtReflectionPipeline?.Dispose();
        _rtReflectionPipeline = null;
        _rtGiPipeline?.Dispose();
        _rtGiPipeline = null;
        _rtaoPipeline?.Dispose();
        _rtaoPipeline = null;
        _rtGiPrepassPipeline?.Dispose();
        _rtGiPrepassPipeline = null;
        _rtPrepassPipeline?.Dispose();
        _rtPrepassPipeline = null;
        _rtFilterPipeline?.Dispose();
        _rtFilterPipeline = null;
        _rtCompositePipeline?.Dispose();
        _rtCompositePipeline = null;
        _terrainSmoothPipeline?.Dispose();
        _terrainSmoothProgram?.Dispose();
        DisposeHiZ();
        DisposeMeshBatches();
        DisposeVirtualizedGeometry();
        _pbrRtPipeline?.Dispose();
        _pbrRtTransparentPipeline?.Dispose();
        _pbrRtPipeline = null;
        _pbrRtSsgiPipeline?.Dispose();
        _pbrRtSsgiPipeline = null;
        _pbrRtSsgiProgram?.Dispose();
        _pbrRtSsgiProgram = null;
        _rtShadowProgram?.Dispose();
        _rtShadowProgram = null;
        _rtReflectionProgram?.Dispose();
        _rtReflectionProgram = null;
        _rtGiProgram?.Dispose();
        _rtGiProgram = null;
        _rtaoProgram?.Dispose();
        _rtaoProgram = null;
        _ssaoPipeline?.Dispose();
        _ssaoPipeline = null;
        _aoTemporalPipeline?.Dispose();
        _aoTemporalPipeline = null;
        _aoSpatialPipeline?.Dispose();
        _aoSpatialPipeline = null;
        _aoCompositePipeline?.Dispose();
        _aoCompositePipeline = null;
        _ssaoProgram?.Dispose();
        _ssaoProgram = null;
        _aoTemporalProgram?.Dispose();
        _aoTemporalProgram = null;
        _aoSpatialProgram?.Dispose();
        _aoSpatialProgram = null;
        _aoCompositeProgram?.Dispose();
        _aoCompositeProgram = null;
        _rtFilterProgram?.Dispose();
        _rtFilterProgram = null;
        _rtCompositeProgram?.Dispose();
        _rtCompositeProgram = null;
        _rtGiPrepassProgram?.Dispose();
        _rtGiPrepassProgram = null;
        _rtPrepassProgram?.Dispose();
        _rtPrepassProgram = null;
        _pbrRtProgram?.Dispose();
        _pbrRtProgram = null;
        DisposeRtDynamicGeometry();
        _shadowPipeline?.Dispose();
        DisposeAntialiasingResources();
        DisposePostProcessResources();
        _pbrPipeline?.Dispose();
        _pbrSsgiPipeline?.Dispose();
        _pbrSsgiPipeline = null;
        _pbrSsgiProgram?.Dispose();
        _pbrSsgiProgram = null;
        _pbrTransparentProgram?.Dispose();
        _pbrRtTransparentProgram?.Dispose();
        _pbrTransparentProgram = null;
        _pbrRtTransparentProgram = null;
        _pbrTransparentPipeline?.Dispose();
        _tonemapPipeline?.Dispose();
        _uiCompositePipeline?.Dispose();
        _uiCompositePipeline = null;
        DisposeWorldUi();
        DisposeSprites();
        _uiCompositeProgram?.Dispose();
        _uiCompositeProgram = null;
        _skyPipeline?.Dispose();
        DisposeCloudResources();
        DisposeSkinningResources();
        DisposeClusteredLighting();
        _debugLinesPipeline?.Dispose();
        _debugLinesProgram?.Dispose();
        _bloomPipeline?.Dispose();
        _temporalPipeline?.Dispose();
        foreach (RtDenoiserHistory denoiser in _rtDenoisers.Values)
            denoiser.Dispose();
        _rtDenoisers.Clear();
        _rtDenoiserStates.Clear();
        _rtTemporalPipeline?.Dispose();
        _rtTemporalPipeline = null;
        _rtTemporalProgram?.Dispose();
        _rtTemporalProgram = null;
        _rtReflectionTemporalPipeline?.Dispose();
        _rtReflectionTemporalPipeline = null;
        _rtReflectionTemporalProgram?.Dispose();
        _rtReflectionTemporalProgram = null;
        _rtGiTemporalPipeline?.Dispose();
        _rtGiTemporalPipeline = null;
        DisposeSsgiGeometry();
        _ssgiResolvePipeline?.Dispose();
        _ssgiPipeline?.Dispose();
        _ssrPipeline?.Dispose();
        _giCompositePipeline?.Dispose();
        _shadowProgram?.Dispose();
        _pbrProgram?.Dispose();
        _tonemapProgram?.Dispose();
        _skyProgram?.Dispose();
        _bloomProgram?.Dispose();
        _temporalProgram?.Dispose();
        _rtGiTemporalProgram?.Dispose();
        _rtGiTemporalProgram = null;
        _ssgiResolveProgram?.Dispose();
        _ssgiProgram?.Dispose();
        _ssrProgram?.Dispose();
        _giCompositeProgram?.Dispose();
        _initialized = false;
        _log?.Information("Renderer shut down");
    }
}
