using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class SpriteRendererTests
{
    [Fact]
    public void SpritePropertiesAndParentRoundTripThroughSceneJson()
    {
        ComponentRegistry registry = new();
        registry.Register(() => new SpriteRenderer());
        Scene.Scene scene = new("Sprites", registry);
        GameObject parent = scene.CreateObject("Parent");
        parent.Transform.LocalPosition = new Vector3(4f, 5f, -2f);
        GameObject child = scene.CreateObject("Sprite", parent);
        child.Transform.LocalPosition = new Vector3(2f, -1f, 1f);
        SpriteRenderer sprite = Assert.IsType<SpriteRenderer>(child.AddComponent(nameof(SpriteRenderer)));
        sprite.Texture = new AssetReference("guid:11111111111111111111111111111111");
        sprite.Tint = new Vector4(0.25f, 0.5f, 0.75f, 0.4f);
        sprite.Size = new Vector2(3f, 2f);
        sprite.Pivot = new Vector2(0.1f, 0.8f);
        sprite.FlipX = true;
        sprite.FlipY = true;
        sprite.Enabled = false;

        Scene.Scene restored = SceneManager.FromJson(SceneSerializer.ToJson(scene), registry);
        GameObject restoredParent = Assert.Single(restored.RootObjects);
        GameObject restoredChild = Assert.Single(restoredParent.Children);
        SpriteRenderer loaded = Assert.IsType<SpriteRenderer>(restoredChild.GetComponent<SpriteRenderer>());
        Assert.Equal(parent.Id, restoredParent.Id);
        Assert.Equal(sprite.Id, loaded.Id);
        Assert.Equal(sprite.Texture, loaded.Texture);
        Assert.Equal(sprite.Tint, loaded.Tint);
        Assert.Equal(sprite.Size, loaded.Size);
        Assert.Equal(sprite.Pivot, loaded.Pivot);
        Assert.True(loaded.FlipX);
        Assert.True(loaded.FlipY);
        Assert.False(loaded.Enabled);
        Assert.Equal(new Vector3(6f, 4f, -1f), loaded.Transform.Position);
    }
}

public sealed partial class TerrainGpuTests
{
    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX11)]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void SpriteRendererBlendsBackToFrontWithViewDepthAndFlipsOnlySampling(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        const int size = 64;
        Size2D extent = new(size, size);
        using ITexture patterned = MakeSpriteTexture(3, 2,
        [
            255, 0, 0, 0,    255, 0, 0, 128,    255, 0, 0, 255,
            0, 255, 0, 255,  0, 255, 0, 255,    0, 255, 0, 255,
        ]);
        using ITexture blue = MakeSpriteTexture(1, 1, [0, 0, 255, 255]);
        using IShaderProgram occluderProgram = device.CreateShaderProgram(gpu.Compiler.CompileProgram(
            Path.Combine(gpu.ShaderDirectory, "Shadow.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
        using IGraphicsPipeline occluderPipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "SpriteOccluder",
            ShaderProgram = occluderProgram,
            VertexLayouts = [Vertex.Layout],
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = true,
            DepthAttachmentFormat = TextureFormat.D32Float,
            ColorAttachmentFormats = [],
        });
        using IBuffer occluder = Upload<Vertex>(device,
        [
            new() { Position = new Vector3(0.35f, 0.18f, 0.1f) },
            new() { Position = new Vector3(0.70f, 0.18f, 0.1f) },
            new() { Position = new Vector3(0.525f, 0.65f, 0.1f) },
        ], BufferUsage.Vertex);
        using RenderGraph graph = new(device, new LoggerFactory(new MemoryLogSink()).CreateLogger("Sprite test"));
        using ITexture sceneColor = MakeViewColor();
        using ITexture gameColor = MakeViewColor();
        RenderGraphResource sceneTarget = graph.ImportTexture("SceneColor", sceneColor, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        RenderGraphResource gameTarget = graph.ImportTexture("GameColor", gameColor, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        RenderGraphResource sceneDepth = graph.DeclareTransientTexture("SceneDepth", TextureFormat.D32Float, size, size);
        RenderGraphResource gameDepth = graph.DeclareTransientTexture("GameDepth", TextureFormat.D32Float, size, size);
        RenderGraphPass sceneClear = graph.AddGraphicsPass("SceneClear", (_, _) => { });
        RenderGraphPass gameClear = graph.AddGraphicsPass("GameClear", (_, _) => { });
        graph.WritesColor(sceneClear, sceneTarget);
        graph.WritesColor(gameClear, gameTarget);
        graph.WritesDepth(sceneClear, sceneDepth);
        RenderGraphPass gameOccluder = graph.AddGraphicsPass("GameOccluder", (commands, _) =>
        {
            commands.BindGraphicsPipeline(occluderPipeline);
            commands.SetViewport(new Viewport(0f, 0f, size, size, 0f, 1f));
            commands.SetScissor(new Rect(0, 0, size, size));
            commands.BindVertexBuffer(0, occluder);
            ShadowModelConstants model = new() { ModelViewProjection = Matrix4x4.Identity };
            commands.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in model, 1)),
                occluderProgram.Reflection.PushConstants[0].Stages);
            commands.Draw(3);
        });
        graph.WritesDepth(gameOccluder, gameDepth);
        RenderGraphPass end = graph.AddTransferPass("End", (_, _) => { });

        RendererModule renderer = new(new RhiModule(new NullRHIFactory()), gpu.ShaderDirectory);
        renderer.EnableEditorMode(extent);
        renderer.EditorCamera.Position = new Vector3(0f, 0f, 1f);
        List<IDescriptorSet> sets = [];
        Set("_device", device);
        Set("_compiler", gpu.Compiler);
        Set("_graph", graph);
        Set("_frameSets", new[] { sets });
        Matrix4x4 projection = Matrix4x4.CreateTranslation(new Vector3(0f, 0f, 1f))
            * Matrix4x4.CreateScale(new Vector3(1f, -1f, -1f));
        Set("_sceneCurrentViewProjection", Matrix4x4.CreateTranslation(new Vector3(0.25f, 0f, 0f)) * projection);
        Set("_gameCurrentViewProjection", projection);
        renderer.TextureResolver = (asset, slot) => slot == MaterialTextureSlot.Albedo ? asset.Key switch
        {
            "pattern.png" => patterned,
            "blue.png" => blue,
            _ => null,
        } : null;
        Scene.Scene scene = new("Sprites");
        scene.CreateObject("Camera").AddComponent<Engine.Scene.Camera>().Transform.LocalPosition = new Vector3(0f, 0f, 1f);
        GameObject parent = scene.CreateObject("Parent");
        parent.Transform.LocalPosition = new Vector3(-0.75f, 0.75f, 0f);
        parent.Transform.LocalScale = new Vector3(1.5f, 1.5f, 1f);
        SpriteRenderer near = AddSprite("pattern.png", 0.75f);
        near.Tint = new Vector4(0.5f, 0.75f, 1f, 1f);
        AddSprite("blue.png", 0.25f);
        AddSprite("unresolved.png", 0.85f);
        SpriteRenderer disabled = AddSprite("blue.png", 0.85f);
        disabled.Enabled = false;
        renderer.AttachScene(scene);
        Set("_mainDepth", sceneDepth);
        Set("_gameDepth", gameDepth);
        Invoke("SyncScene");
        Invoke("AddSpritePass", false, sceneTarget, end, (Func<bool>)(() => renderer.SceneViewVisible));
        Invoke("AddSpritePass", true, gameTarget, end, (Func<bool>)(() => renderer.GameViewVisible));
        device.FlushUploads();
        try
        {
            Render();
            byte[] game = Read(gameColor);
            Pixel(game, 7, 19, 0, 0, 0);
            Pixel(game, 15, 19, 0, 0, 255);
            Pixel(game, 32, 19, 64, 0, 127);
            Pixel(game, 48, 19, 128, 0, 0);
            Pixel(game, 15, 44, 0, 191, 0);
            Pixel(game, 48, 44, 0, 0, 0);
            byte[] editor = Read(sceneColor);
            Pixel(editor, 15, 19, 0, 0, 0);
            Pixel(editor, 56, 19, 128, 0, 0);
            Pixel(editor, 56, 44, 0, 191, 0);

            near.FlipX = true;
            near.FlipY = true;
            renderer.SceneViewVisible = false;
            Render();
            game = Read(gameColor);
            Pixel(game, 7, 19, 0, 0, 0);
            Pixel(game, 15, 19, 0, 191, 0);
            Pixel(game, 15, 44, 128, 0, 0);
            Pixel(game, 32, 44, 64, 0, 129);
            Pixel(Read(sceneColor), 56, 19, 0, 0, 0);
        }
        finally
        {
            device.WaitIdle();
            foreach (IDescriptorSet set in sets)
                set.Dispose();
            Invoke("DisposeSprites");
        }

        ITexture MakeSpriteTexture(int width, int height, byte[] pixels)
        {
            ITexture texture = device.CreateTexture(new TextureDescription
            {
                Extent = new Size2D(width, height), Format = TextureFormat.R8G8B8A8UNorm,
                Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
            });
            device.UploadTextureData(texture, pixels);
            return texture;
        }

        ITexture MakeViewColor() => device.CreateTexture(new TextureDescription
        {
            Extent = extent, Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource,
        });

        SpriteRenderer AddSprite(string texture, float depth)
        {
            GameObject spriteObject = scene.CreateObject(texture, parent);
            spriteObject.Transform.LocalPosition = new Vector3(0f, 0f, depth);
            SpriteRenderer sprite = spriteObject.AddComponent<SpriteRenderer>();
            sprite.Texture = new AssetReference(texture);
            sprite.Pivot = Vector2.Zero;
            return sprite;
        }

        void Render()
        {
            Invoke("PrepareSprites");
            using ICommandBuffer commands = device.CreateCommandBuffer();
            commands.Begin();
            graph.Execute(commands);
            commands.End();
            device.Submit(commands);
            device.WaitIdle();
        }

        byte[] Read(ITexture texture) => Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(texture, ImageLayout.ColorAttachmentOptimal));

        void Set(string name, object value) => typeof(RendererModule).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, value);

        void Invoke(string name, params object[] args) => typeof(RendererModule).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(renderer, args);

        static void Pixel(byte[] image, int x, int y, int red, int green, int blue, int tolerance = 5)
        {
            int offset = (y * size + x) * 4;
            Assert.InRange((int)image[offset], red - tolerance, red + tolerance);
            Assert.InRange((int)image[offset + 1], green - tolerance, green + tolerance);
            Assert.InRange((int)image[offset + 2], blue - tolerance, blue + tolerance);
        }
    }
}
