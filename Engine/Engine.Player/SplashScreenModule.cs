using System.Diagnostics;
using Engine.Assets;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Shaders;

namespace Engine.Player;

internal sealed class SplashScreenModule(string projectRoot) : IEngineModule
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(3);

    public string Name => "Splash";

    public void Initialize(IEngineContext context)
    {
        IRHI rhi = context.Services.Resolve<IRHI>();
        if (rhi.Backend == GraphicsBackend.Null)
            return;
        string logoPath = Path.Combine(projectRoot, "Branding", "logo.png");
        if (!VirtualFileSystem.Exists(logoPath))
            return;

        ILogger log = context.Logging.CreateLogger(Name);
        IPlatform platform = context.Services.Resolve<IPlatform>();
        ImageData image = ImageLoader.Load(logoPath);
        IDevice device = rhi.Device;
        using ITexture logo = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(image.Width, image.Height),
            Format = TextureFormat.R8G8B8A8Srgb,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        device.UploadTextureData(logo, image.Pixels);
        using ISampler sampler = device.CreateSampler(new SamplerDescription
        {
            AddressMode = AddressMode.Clamp,
            MinFilter = FilterMode.Linear,
            MagFilter = FilterMode.Linear,
        });
        SlangShaderCompiler compiler = new(log, cacheDirectory: Path.Combine(projectRoot, "Cache", "Shaders"));
        using IShaderProgram program = device.CreateShaderProgram(compiler.CompileProgram(
            Path.Combine(projectRoot, "Shaders", "Splash.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
        using IGraphicsPipeline pipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = Name,
            ShaderProgram = program,
            VertexLayouts = [],
            ColorAttachmentFormats = [rhi.Swapchain.Format],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = BlendMode.Alpha,
        });
        using IDescriptorSet set = program.CreateDescriptorSet(0);
        set.WriteTexture(0, logo, sampler);

        Stopwatch visible = new();
        try
        {
            while (!context.IsExitRequested && visible.Elapsed < Duration)
            {
                platform.PollEvents();
                if (context.IsExitRequested)
                    break;
                if (rhi.BeginFrame() == FrameStatus.Ready)
                {
                    Draw(rhi, pipeline, set, image.Width, image.Height);
                    if (!visible.IsRunning)
                    {
                        visible.Start();
                        log.Information("Splash presented");
                    }
                }
                Thread.Sleep(16);
            }
        }
        finally
        {
            rhi.WaitIdle();
        }
        if (!context.IsExitRequested)
            log.Information("Splash finished");
    }

    private static void Draw(IRHI rhi, IGraphicsPipeline pipeline, IDescriptorSet set, int logoWidth, int logoHeight)
    {
        ITexture target = rhi.Swapchain.GetRenderTarget(rhi.CurrentImageIndex);
        int width = (int)target.Width;
        int height = (int)target.Height;
        float scale = 0.28f * Math.Min(width, height) / Math.Max(logoWidth, logoHeight);
        int w = Math.Max(1, (int)MathF.Round(logoWidth * scale));
        int h = Math.Max(1, (int)MathF.Round(logoHeight * scale));
        Rect centered = new((width - w) / 2, (height - h) / 2, w, h);
        ICommandBuffer commands = rhi.GetFrameCommandBuffer();
        commands.Begin();
        commands.ImageBarrier(target, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            PipelineStages.Top, ResourceAccess.None, PipelineStages.ColorOutput, ResourceAccess.ColorWrite);
        commands.BeginRendering(new RenderPassInfo
        {
            RenderArea = new Rect(0, 0, width, height),
            ColorAttachments =
            [
                new ColorAttachmentInfo
                {
                    Texture = target,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearColor = new Vector4(0f, 0f, 0f, 1f),
                },
            ],
        });
        commands.SetViewport(new Viewport(centered.X, centered.Y, w, h, 0f, 1f));
        commands.SetScissor(centered);
        commands.BindGraphicsPipeline(pipeline);
        commands.BindDescriptorSet(set, 0);
        commands.Draw(3);
        commands.EndRendering();
        commands.ImageBarrier(target, ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr,
            PipelineStages.ColorOutput, ResourceAccess.ColorWrite, PipelineStages.Bottom, ResourceAccess.None);
        commands.End();
        rhi.EndFrame(commands);
    }

    public void Shutdown()
    {
    }
}
