using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private static readonly Vector3 SpriteBoundsMin = new(-0.5f, -0.5f, 0f);
    private static readonly Vector3 SpriteBoundsMax = new(0.5f, 0.5f, 0f);
    private readonly List<SpriteRenderer> _sprites = [];
    private readonly List<SpriteDraw> _sceneSpriteDraws = [];
    private readonly List<SpriteDraw> _gameSpriteDraws = [];
    private readonly Dictionary<AssetReference, ITexture?> _spriteFrameTextures = [];
    private readonly Dictionary<(TextureFormat Color, TextureFormat Depth, uint Samples), IGraphicsPipeline> _spritePipelines = [];
    private IShaderProgram? _spriteProgram;
    private ISampler? _spriteSampler;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SpriteConstants(Matrix4x4 Transform, Vector4 Tint, Vector4 UvTransform);

    private readonly record struct SpriteDraw(ITexture Texture, SpriteConstants Constants, float Depth, int Index);

    private List<SpriteDraw> SpriteDraws(bool gameView) => gameView ? _gameSpriteDraws : _sceneSpriteDraws;

    private void PrepareSprites()
    {
        _sceneSpriteDraws.Clear();
        _gameSpriteDraws.Clear();
        _spriteFrameTextures.Clear();
        if (_sprites.Count == 0)
            return;
        if (!_editorMode || SceneViewVisible)
            PrepareSpritesForView(false, _editorMode ? EditorCamera : Camera, _sceneCurrentViewProjection);
        if (_editorMode && GameViewVisible && _gameCameraPresent)
            PrepareSpritesForView(true, Camera, _gameCurrentViewProjection);
    }

    private void PrepareSpritesForView(bool gameView, Camera camera, Matrix4x4 viewProjection)
    {
        List<SpriteDraw> draws = SpriteDraws(gameView);
        Vector3 forward = camera.Forward;
        for (int index = 0; index < _sprites.Count; index++)
        {
            SpriteRenderer sprite = _sprites[index];
            Vector2 size = sprite.Size;
            Vector2 pivot = sprite.Pivot;
            Vector4 tint = sprite.Tint;
            if (sprite.Texture.IsEmpty || !(size.X > 0f && size.Y > 0f && tint.W > 0f)
                || !float.IsFinite(size.X) || !float.IsFinite(size.Y)
                || !float.IsFinite(pivot.X) || !float.IsFinite(pivot.Y))
                continue;

            Matrix4x4 world = sprite.Transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha)
                * Matrix4x4.CreateTranslation(new Vector3((0.5f - pivot.X) * size.X, (pivot.Y - 0.5f) * size.Y, 0f))
                * Matrix4x4.CreateScale(new Vector3(size.X, size.Y, 1f));
            Matrix4x4 clip = viewProjection * world;
            if (!FrustumCulling.IsVisible(SpriteBoundsMin, SpriteBoundsMax, clip) || ResolveSpriteTexture(sprite.Texture) is not { } texture)
                continue;

            Vector3 center = Vector3.TransformPoint(Vector3.Zero, world);
            Vector4 uvTransform = new(sprite.FlipX ? -1f : 1f, sprite.FlipY ? -1f : 1f,
                sprite.FlipX ? 1f : 0f, sprite.FlipY ? 1f : 0f);
            draws.Add(new SpriteDraw(texture, new SpriteConstants(clip, tint, uvTransform),
                Vector3.Dot(center - camera.Position, forward), index));
        }
        draws.Sort(static (left, right) =>
        {
            int depth = right.Depth.CompareTo(left.Depth);
            return depth != 0 ? depth : left.Index.CompareTo(right.Index);
        });
    }

    private ITexture? ResolveSpriteTexture(AssetReference reference)
    {
        if (_spriteFrameTextures.TryGetValue(reference, out ITexture? texture))
            return texture;
        texture = ResolveTexture(reference, MaterialTextureSlot.Albedo);
        if (texture is not null)
            TextureResidencyRequested?.Invoke(texture, float.MaxValue);
        _spriteFrameTextures.Add(reference, texture);
        return texture;
    }

    private void AddSpritePass(bool gameView, RenderGraphResource color, RenderGraphPass before, Func<bool> visible)
    {
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphPass draw = _graph!.AddGraphicsPassBefore(before, $"{color.Name}Sprites", (commands, _) =>
            DrawSprites(commands, gameView, color.Description, depth.Description.Format));
        draw.ShouldExecute = () => visible() && SpriteDraws(gameView).Count != 0;
        _graph.WritesColor(draw, color, clear: false);
        _graph.ReadsDepth(draw, depth);
    }

    private void DrawSprites(ICommandBuffer commands, bool gameView, TextureDescription color, TextureFormat depth)
    {
        commands.BindGraphicsPipeline(GetSpritePipeline(color.Format, depth, color.SampleCount));
        IShaderProgram program = _spriteProgram!;
        ShaderStages pushStages = program.Reflection.PushConstants[0].Stages;
        commands.SetViewport(new Viewport(0f, 0f, color.Extent.Width, color.Extent.Height, 0f, 1f));
        commands.SetScissor(new Rect(0, 0, color.Extent.Width, color.Extent.Height));
        foreach (SpriteDraw draw in SpriteDraws(gameView))
        {
            IDescriptorSet set = program.CreateDescriptorSet(0);
            set.WriteTexture(0, draw.Texture);
            set.WriteSampler(1, _spriteSampler!);
            _frameSets[_activeFrameSlot].Add(set);
            commands.BindDescriptorSet(set, 0);
            SpriteConstants constants = draw.Constants;
            commands.PushConstants(StructuredSpan(in constants), pushStages);
            commands.Draw(4);
        }
    }

    private IGraphicsPipeline GetSpritePipeline(TextureFormat color, TextureFormat depth, uint samples)
    {
        if (_spritePipelines.TryGetValue((color, depth, samples), out IGraphicsPipeline? pipeline))
            return pipeline;
        _spriteProgram ??= _device!.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "Sprite.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
        _spriteSampler ??= _device!.CreateSampler(new SamplerDescription { AddressMode = AddressMode.Clamp });
        pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "Sprites",
            ShaderProgram = _spriteProgram,
            VertexLayouts = [],
            Topology = PrimitiveTopology.TriangleStrip,
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            DepthCompare = CompareOp.LessOrEqual,
            SampleCount = samples,
            BlendMode = BlendMode.Alpha,
            ColorAttachmentFormats = [color],
            DepthAttachmentFormat = depth,
        });
        _spritePipelines.Add((color, depth, samples), pipeline);
        return pipeline;
    }

    private void ClearSprites()
    {
        _sprites.Clear();
        _sceneSpriteDraws.Clear();
        _gameSpriteDraws.Clear();
        _spriteFrameTextures.Clear();
    }

    private void DisposeSprites()
    {
        ClearSprites();
        foreach (IGraphicsPipeline pipeline in _spritePipelines.Values)
            pipeline.Dispose();
        _spritePipelines.Clear();
        _spriteProgram?.Dispose();
        _spriteProgram = null;
        _spriteSampler?.Dispose();
        _spriteSampler = null;
    }
}
