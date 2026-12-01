using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;
using Engine.Scripting;

namespace Engine.Rendering;

public abstract class RenderFeature : ScriptBehaviour
{
    [InspectorTooltip("Sort order within the same stage; lower values run first.")]
    [InspectorRange(0, 1000)]
    public int Order { get; set; }

    public virtual PostProcessStage Stage => PostProcessStage.AfterPostProcess;

    public abstract RenderGraphResource Render(RenderFeatureContext context, RenderGraphResource color);
}

public sealed class RenderFeatureContext
{
    internal RenderFeatureContext()
    {
    }

    public RenderGraph Graph { get; internal set; } = null!;

    public Engine.Rendering.Camera Camera { get; internal set; } = null!;

    public Size2D Extent { get; internal set; }

    public TextureFormat Format { get; internal set; }

    public bool GameView { get; internal set; }

    public float Time { get; internal set; }

    public RenderGraphResource Depth { get; internal set; } = null!;

    public RenderGraphResource Motion { get; internal set; } = null!;

    internal RenderGraphPass? Anchor { get; set; }

    internal Func<string, (ShaderStage Stage, string EntryPoint)[], IReadOnlyDictionary<string, string?>?, IShaderProgram>? Compiler { get; set; }

    internal Action<RenderFeatureContext, string, RenderGraphResource, RenderGraphResource, IShaderProgram, bool, bool, ReadOnlyMemory<byte>>? FullScreenPass { get; set; }

    public ITexture GetTexture(RenderGraphResource resource) => Graph.GetTexture(resource);

    public RenderGraphResource CreateColorTarget(string name) => CreateColorTarget(name, Format);

    public RenderGraphResource CreateColorTarget(string name, TextureFormat format) =>
        Graph.DeclareTransientTexture(name, new TextureDescription
        {
            Extent = Extent,
            Format = format,
            Usage = TextureUsage.Sampled,
        });

    public IShaderProgram CompileShader(string projectShaderPath, params (ShaderStage Stage, string EntryPoint)[] entries) =>
        CompileShader(projectShaderPath, entries, null);

    public IShaderProgram CompileShader(string projectShaderPath, (ShaderStage Stage, string EntryPoint)[] entries, IReadOnlyDictionary<string, string?>? defines)
    {
        if (Compiler is null)
            throw new InvalidOperationException("Shader compilation is unavailable in this context.");
        return Compiler(projectShaderPath, entries, defines);
    }

    public void AddFullScreenPass(
        string name,
        RenderGraphResource source,
        RenderGraphResource target,
        IShaderProgram program,
        bool requiresDepth = false,
        bool requiresMotion = false,
        ReadOnlyMemory<byte> pushConstants = default)
    {
        if (FullScreenPass is null)
            throw new InvalidOperationException("Render graph passes are unavailable in this context.");
        FullScreenPass(this, name, source, target, program, requiresDepth, requiresMotion, pushConstants);
    }

    public void AddFullScreenPass(
        string name,
        RenderGraphResource source,
        RenderGraphResource target,
        string projectShaderPath,
        params (ShaderStage Stage, string EntryPoint)[] entries) =>
        AddFullScreenPass(name, source, target, CompileShader(projectShaderPath, entries), requiresDepth: false, requiresMotion: false);
}
