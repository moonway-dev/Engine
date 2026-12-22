using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;
using Engine.Scripting;
using Engine.Shaders;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private sealed record ActivePostProcessEffect(
        PostProcessStep? Step,
        RenderFeature? Feature,
        string ShaderPath,
        PostProcessShaderInfo Info,
        PostProcessStage Stage,
        int Order,
        long ShaderStamp = 0)
    {
        public string Name => Step is not null
            ? Path.GetFileNameWithoutExtension(ShaderPath)
            : Feature?.GetType().Name ?? "Feature";
    }

    private sealed class PostProcessPipelineEntry
    {
        public required string ShaderPath { get; init; }
        public required long Stamp { get; init; }
        public required IShaderProgram Program { get; init; }
        public required IGraphicsPipeline Pipeline { get; init; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PostProcessPushConstants
    {
        public Vector4 Globals;
        public Vector4 Value0;
        public Vector4 Value1;
        public Vector4 Value2;
        public Vector4 Value3;
        public Vector4 Value4;
        public Vector4 Value5;
        public Vector4 Value6;

        public void Set(int index, Vector4 value)
        {
            switch (index)
            {
                case 0: Value0 = value; break;
                case 1: Value1 = value; break;
                case 2: Value2 = value; break;
                case 3: Value3 = value; break;
                case 4: Value4 = value; break;
                case 5: Value5 = value; break;
                case 6: Value6 = value; break;
            }
        }
    }

    private readonly List<ActivePostProcessEffect> _activePostProcessEffects = [];
    private readonly List<ActivePostProcessEffect> _collectedPostProcessEffects = [];
    private readonly Dictionary<string, (long Stamp, PostProcessShaderInfo Info)> _postProcessShaderInfo = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PostProcessPipelineEntry> _postProcessPipelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<IShaderProgram, IGraphicsPipeline> _featurePipelines = [];
    private readonly Dictionary<string, IShaderProgram> _userShaderPrograms = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedFeatureErrors = new(StringComparer.Ordinal);
    private readonly RenderFeatureContext _featureContext = new();
    private float _postFxTime;
    private string _postProcessSignature = string.Empty;
    private bool _postProcessSignatureDirty;

    public string? ProjectRoot { get; set; }

    public bool HasPostProcessEffects { get; private set; }

    public bool HasPostProcessStage(PostProcessStage stage)
    {
        foreach (ActivePostProcessEffect effect in _activePostProcessEffects)
        {
            if (effect.Stage == stage)
                return true;
        }
        return false;
    }

    private void CollectPostProcessEffects(GameObject? cameraObject)
    {
        List<ActivePostProcessEffect> collected = _collectedPostProcessEffects;
        collected.Clear();
        if (cameraObject is not null)
            CollectFrom(cameraObject, collected);
        collected.Sort(static (left, right) => left.Stage != right.Stage
            ? left.Stage.CompareTo(right.Stage)
            : left.Order.CompareTo(right.Order));

        string signature = BuildPostProcessSignature(collected);
        if (!string.Equals(signature, _postProcessSignature, StringComparison.Ordinal))
        {
            _postProcessSignature = signature;
            _postProcessSignatureDirty = true;
        }
        _activePostProcessEffects.Clear();
        _activePostProcessEffects.AddRange(collected);
        HasPostProcessEffects = collected.Count > 0;
    }

    private void CollectFrom(GameObject gameObject, List<ActivePostProcessEffect> collected)
    {
        if (!gameObject.IsActiveInHierarchy)
            return;
        foreach (Component component in gameObject.Components)
        {
            if (component is PostProcessStack stack && component.Enabled)
            {
                foreach (PostProcessStep step in stack.Steps)
                {
                    if (step.Enabled)
                        CollectStep(step, gameObject, collected);
                }
                continue;
            }
            if (component is Engine.Scene.Script script && script.Instance is RenderFeature feature && feature.Enabled)
                collected.Add(new ActivePostProcessEffect(null, feature, string.Empty, PostProcessShaderInfo.Empty, feature.Stage, feature.Order));
        }
        foreach (GameObject child in gameObject.Children)
            CollectFrom(child, collected);
    }

    private void CollectStep(PostProcessStep step, GameObject gameObject, List<ActivePostProcessEffect> collected)
    {
        string? resolved = PostProcessStack.ResolveShaderPath(ProjectRoot, step.Shader);
        if (resolved is null)
        {
            ReportFeatureError($"{step.Shader}|missing", $"post-process effect '{step.Shader}' on '{gameObject.Name}' was not found; assign a .slang asset with a post-process header");
            return;
        }
        long stamp = GetShaderStamp(resolved);
        if (!_postProcessShaderInfo.TryGetValue(resolved, out var cached) || cached.Stamp != stamp)
        {
            cached = (stamp, PostProcessShaderInfo.Load(resolved));
            _postProcessShaderInfo[resolved] = cached;
        }
        PostProcessShaderInfo info = cached.Info;
        if (!info.IsUsable)
        {
            string details = info.Errors.Count > 0 ? string.Join("; ", info.Errors) : "the shader header is missing";
            ReportFeatureError($"{resolved}|invalid", $"post-process shader '{Path.GetFileName(resolved)}' is unusable: {details}");
            return;
        }
        collected.Add(new ActivePostProcessEffect(step, null, resolved, info, step.Stage, step.Order, stamp));
    }

    private static string BuildPostProcessSignature(List<ActivePostProcessEffect> effects)
    {
        if (effects.Count == 0)
            return string.Empty;
        System.Text.StringBuilder builder = new();
        foreach (ActivePostProcessEffect effect in effects)
        {
            builder.Append(effect.Name).Append('|').Append((int)effect.Stage).Append('|').Append(effect.Order);
            if (effect.Step is not null)
                builder.Append('|').Append(effect.ShaderPath).Append('|').Append(effect.ShaderStamp)
                    .Append('|').Append(RuntimeHelpers.GetHashCode(effect.Step));
            builder.Append(';');
        }
        return builder.ToString();
    }

    private void ReportFeatureError(string key, string message)
    {
        if (_reportedFeatureErrors.Add(key))
            _log?.Warning(message);
    }

    private void EnsurePostProcessSignatureApplied()
    {
        if (!_initialized || !_postProcessSignatureDirty)
            return;
        RebuildTargets();
    }

    private RenderGraphResource AddPostProcessStage(
        RenderGraphPass anchor,
        RenderGraphResource color,
        RenderGraphResource finalTarget,
        PostProcessStage stage,
        bool gameView,
        RenderGraphResource depth,
        RenderGraphResource motion)
    {
        List<ActivePostProcessEffect> effects = [];
        foreach (ActivePostProcessEffect effect in _activePostProcessEffects)
        {
            if (effect.Stage == stage)
                effects.Add(effect);
        }
        if (effects.Count == 0)
            return color;

        string prefix = gameView ? "Game" : "Scene";
        Size2D extent = finalTarget.Description.Extent;
        List<ActivePostProcessEffect> applicable = [];
        foreach (ActivePostProcessEffect effect in effects)
        {
            if (effect.Step is not null && EnsurePostProcessPipeline(effect, finalTarget.Description.Format) is null)
                continue;
            applicable.Add(effect);
        }
        if (applicable.Count == 0)
            return color;

        RenderGraphResource current = color;
        int index = 0;
        foreach (ActivePostProcessEffect effect in applicable)
        {
            RenderGraphResource source = current;
            RenderGraphResource target = index == applicable.Count - 1
                ? finalTarget
                : DeclareIntermediate($"{prefix}PostFx{index}", finalTarget);
            if (effect.Feature is not null)
            {
                PrepareFeatureContext(anchor, depth, motion, extent, gameView, finalTarget.Description.Format);
                current = effect.Feature.Render(_featureContext, source);
            }
            else
            {
                PostProcessPipelineEntry entry = EnsurePostProcessPipeline(effect, finalTarget.Description.Format)!;
                ActivePostProcessEffect captured = effect;
                RenderGraphResource capturedSource = source;
                RenderGraphResource capturedTarget = target;
                RenderGraphPass pass = _graph!.AddGraphicsPass(
                    $"{prefix}PostFx{index}_{SanitizePassName(effect.Name)}",
                    (commandBuffer, graph) => ExecutePostProcessEffect(
                        commandBuffer, graph, captured, entry, capturedSource, capturedTarget, depth, motion, extent, gameView));
                pass.ShouldExecute = () => anchor.ShouldExecute?.Invoke() ?? true;
                _graph.ReadsSampled(pass, source);
                if (effect.Info.RequiresDepth)
                    _graph.ReadsSampled(pass, depth);
                if (effect.Info.RequiresMotion)
                    _graph.ReadsSampled(pass, motion);
                _graph.WritesColor(pass, target, clear: false);
                current = target;
            }
            index++;
        }
        return current;
    }

    private void AddPostProcessCopy(RenderGraphPass anchor, RenderGraphResource source, RenderGraphResource target)
    {
        if (ReferenceEquals(source, target))
            return;
        RenderGraphPass pass = _graph!.AddTransferPass($"PostProcessCopy_{SanitizePassName(target.Name)}", (commandBuffer, graph) =>
            commandBuffer.CopyImage(graph.GetTexture(source), ImageLayout.TransferSrcOptimal, graph.GetTexture(target), ImageLayout.TransferDstOptimal));
        pass.ShouldExecute = () => anchor.ShouldExecute?.Invoke() ?? true;
        _graph.ReadsTransfer(pass, source);
        _graph.WritesTransfer(pass, target);
    }

    private RenderGraphResource DeclareIntermediate(string name, RenderGraphResource like) =>
        _graph!.DeclareTransientTexture(name, new TextureDescription
        {
            Extent = like.Description.Extent,
            Format = like.Description.Format,
            Usage = TextureUsage.Sampled,
        });

    private static string SanitizePassName(string name)
    {
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 24)];
        int length = 0;
        foreach (char character in name)
        {
            if (length >= buffer.Length)
                break;
            buffer[length++] = char.IsLetterOrDigit(character) ? character : '_';
        }
        return length == 0 ? "Effect" : new string(buffer[..length]);
    }

    private void PrepareFeatureContext(
        RenderGraphPass anchor,
        RenderGraphResource depth,
        RenderGraphResource motion,
        Size2D extent,
        bool gameView,
        TextureFormat format)
    {
        _featureContext.Graph = _graph!;
        _featureContext.Anchor = anchor;
        _featureContext.Camera = Camera;
        _featureContext.Extent = extent;
        _featureContext.Format = format;
        _featureContext.GameView = gameView;
        _featureContext.Time = _postFxTime;
        _featureContext.Depth = depth;
        _featureContext.Motion = motion;
        _featureContext.Compiler ??= GetOrCreateUserShaderProgram;
        _featureContext.FullScreenPass ??= AddFeatureFullScreenPass;
    }

    private void ExecutePostProcessEffect(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        ActivePostProcessEffect effect,
        PostProcessPipelineEntry entry,
        RenderGraphResource source,
        RenderGraphResource target,
        RenderGraphResource depth,
        RenderGraphResource motion,
        Size2D extent,
        bool gameView)
    {
        PostProcessPushConstants constants = BuildPostProcessConstants(effect, extent, gameView);
        RecordFullScreenPass(
            commandBuffer,
            graph,
            entry.Program,
            entry.Pipeline,
            source,
            depth,
            motion,
            extent,
            StructuredSpan(in constants));
    }

    private void RecordFullScreenPass(
        ICommandBuffer commandBuffer,
        RenderGraph graph,
        IShaderProgram program,
        IGraphicsPipeline pipeline,
        RenderGraphResource source,
        RenderGraphResource depth,
        RenderGraphResource motion,
        Size2D extent,
        ReadOnlySpan<byte> pushConstants)
    {
        IDescriptorSet set = program.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(source));
        foreach (DescriptorSetLayout layout in program.Reflection.DescriptorSets)
        {
            foreach (DescriptorBinding binding in layout.Bindings)
            {
                switch (binding.Binding)
                {
                    case 1 when binding.Type == DescriptorType.SampledImage:
                        set.WriteTexture(1, graph.GetTexture(depth));
                        break;
                    case 2 when binding.Type == DescriptorType.SampledImage:
                        set.WriteTexture(2, graph.GetTexture(motion));
                        break;
                    case 3 when binding.Type == DescriptorType.Sampler:
                        set.WriteSampler(3, _linearSampler!);
                        break;
                }
            }
        }
        _frameSets[_activeFrameSlot].Add(set);

        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        commandBuffer.BindDescriptorSet(set, 0);
        if (program.Reflection.PushConstants.Count > 0 && !pushConstants.IsEmpty)
            commandBuffer.PushConstants(pushConstants, ShaderStages.Fragment);
        commandBuffer.Draw(3);
    }

    private void AddFeatureFullScreenPass(
        RenderFeatureContext context,
        string name,
        RenderGraphResource source,
        RenderGraphResource target,
        IShaderProgram program,
        bool requiresDepth,
        bool requiresMotion,
        ReadOnlyMemory<byte> pushConstants)
    {
        Size2D extent = context.Extent;
        RenderGraphPass pass = _graph!.AddGraphicsPass($"Feature_{SanitizePassName(name)}", (commandBuffer, graph) =>
            RecordFullScreenPass(
                commandBuffer,
                graph,
                program,
                GetFeaturePipeline(program, context.Format),
                source,
                context.Depth,
                context.Motion,
                extent,
                pushConstants.Span));
        pass.ShouldExecute = () => context.Anchor?.ShouldExecute?.Invoke() ?? true;
        _graph.ReadsSampled(pass, source);
        if (requiresDepth)
            _graph.ReadsSampled(pass, context.Depth);
        if (requiresMotion)
            _graph.ReadsSampled(pass, context.Motion);
        _graph.WritesColor(pass, target, clear: false);
    }

    private IGraphicsPipeline GetFeaturePipeline(IShaderProgram program, TextureFormat format)
    {
        if (_featurePipelines.TryGetValue(program, out IGraphicsPipeline? cached))
            return cached;
        IGraphicsPipeline pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "RenderFeaturePass",
            ShaderProgram = program,
            VertexLayouts = [],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            ColorAttachmentFormats = [format],
        });
        _featurePipelines[program] = pipeline;
        return pipeline;
    }

    private PostProcessPushConstants BuildPostProcessConstants(ActivePostProcessEffect effect, Size2D extent, bool gameView)
    {
        PostProcessPushConstants constants = new()
        {
            Globals = new Vector4(_postFxTime, extent.Width, extent.Height, FrameIndex(gameView)),
        };
        if (effect.Step is null)
            return constants;
        Span<float> packed = stackalloc float[4];
        for (int index = 0; index < effect.Info.Parameters.Count && index < PostProcessShaderInfo.MaxParameters; index++)
        {
            PostProcessParameter parameter = effect.Info.Parameters[index];
            float[] values = effect.Step.Values.Get(parameter.Name, parameter.DefaultValue);
            PostProcessParameterPacking.Pack(parameter, values, packed);
            constants.Set(index, new Vector4(packed[0], packed[1], packed[2], packed[3]));
        }
        return constants;
    }

    private PostProcessPipelineEntry? EnsurePostProcessPipeline(ActivePostProcessEffect effect, TextureFormat format)
    {
        if (effect.Step is null)
            return null;
        string key = $"{effect.ShaderPath}|{(int)format}";
        long stamp = effect.ShaderStamp;
        if (_postProcessPipelines.TryGetValue(key, out PostProcessPipelineEntry? cached) && cached.Stamp == stamp)
            return cached;
        if (cached is not null)
        {
            cached.Pipeline.Dispose();
            cached.Program.Dispose();
            _postProcessPipelines.Remove(key);
        }
        try
        {
            IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
                effect.ShaderPath,
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                programName: Path.GetFileNameWithoutExtension(effect.ShaderPath),
                options: new ShaderCompilationOptions { IncludeDirectories = ShaderIncludeDirectories() }));
            try
            {
                IGraphicsPipeline pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
                {
                    Name = $"PostFx_{effect.Name}",
                    ShaderProgram = program,
                    VertexLayouts = [],
                    CullMode = CullMode.None,
                    DepthTest = false,
                    DepthWrite = false,
                    ColorAttachmentFormats = [format],
                });
                PostProcessPipelineEntry created = new()
                {
                    ShaderPath = effect.ShaderPath,
                    Stamp = stamp,
                    Program = program,
                    Pipeline = pipeline,
                };
                _postProcessPipelines[key] = created;
                return created;
            }
            catch
            {
                program.Dispose();
                throw;
            }
        }
        catch (Exception exception)
        {
            ReportFeatureError($"{key}|failed", $"post-process shader '{Path.GetFileName(effect.ShaderPath)}' failed: {exception.Message}");
            return null;
        }
    }

    private IReadOnlyList<string> ShaderIncludeDirectories()
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> directories = [];
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            string full = Path.GetFullPath(path);
            if (seen.Add(full))
                directories.Add(full);
        }
        Add(_shaderDirectory);
        if (!string.IsNullOrWhiteSpace(ProjectRoot))
        {
            string root = Path.GetFullPath(ProjectRoot);
            Add(root);
            if (!VirtualFileSystem.IsMounted && Directory.Exists(root))
            {
                foreach (string file in ProjectFiles.EnumerateFiles(root))
                    if (Path.GetExtension(file).Equals(".slang", StringComparison.OrdinalIgnoreCase))
                        Add(Path.GetDirectoryName(file));
            }
        }
        return directories;
    }

    private static long GetShaderStamp(string path)
    {
        try
        {
            return VirtualFileSystem.TryGetStamp(path)?.LastWriteTicks ?? 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private IShaderProgram GetOrCreateUserShaderProgram(
        string shaderPath,
        (ShaderStage Stage, string EntryPoint)[] entries,
        IReadOnlyDictionary<string, string?>? defines)
    {
        string? resolved = PostProcessStack.ResolveShaderPath(ProjectRoot, shaderPath)
            ?? PostProcessStack.ResolveShaderPath(_shaderDirectory, shaderPath);
        if (resolved is null)
            throw new FileNotFoundException($"Shader '{shaderPath}' was not found in the project or engine shader directory.", shaderPath);
        System.Text.StringBuilder key = new(resolved);
        foreach ((ShaderStage stage, string entryPoint) in entries)
            key.Append('|').Append((int)stage).Append(':').Append(entryPoint);
        if (defines is not null)
        {
            List<string> names = [.. defines.Keys];
            names.Sort(StringComparer.Ordinal);
            foreach (string name in names)
                key.Append('|').Append(name).Append('=').Append(defines[name]);
        }
        string cacheKey = key.ToString();
        if (_userShaderPrograms.TryGetValue(cacheKey, out IShaderProgram? cached))
            return cached;
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
            resolved,
            entries,
            defines,
            programName: Path.GetFileNameWithoutExtension(resolved),
            options: new ShaderCompilationOptions { IncludeDirectories = ShaderIncludeDirectories() }));
        _userShaderPrograms[cacheKey] = program;
        return program;
    }

    private void DisposePostProcessResources()
    {
        foreach (PostProcessPipelineEntry entry in _postProcessPipelines.Values)
        {
            entry.Pipeline.Dispose();
            entry.Program.Dispose();
        }
        _postProcessPipelines.Clear();
        foreach (IGraphicsPipeline pipeline in _featurePipelines.Values)
            pipeline.Dispose();
        _featurePipelines.Clear();
        foreach (IShaderProgram program in _userShaderPrograms.Values)
            program.Dispose();
        _userShaderPrograms.Clear();
        _activePostProcessEffects.Clear();
        _reportedFeatureErrors.Clear();
        _postProcessSignature = string.Empty;
        _postProcessSignatureDirty = false;
        HasPostProcessEffects = false;
    }
}
