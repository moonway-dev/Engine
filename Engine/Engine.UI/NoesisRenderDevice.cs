using System.Runtime.InteropServices;
using Engine.Core;
using Engine.RHI;
using Engine.Shaders;

namespace Engine.UI;

public sealed class NoesisRenderDevice : Noesis.RenderDevice
{
    private const string ShaderName = "Noesis.slang";

    private readonly IDevice _device;
    private readonly SlangShaderCompiler _compiler;
    private readonly ILogger? _log;
    private readonly string _shaderDirectory;
    private readonly Dictionary<int, IShaderProgram> _programs = [];
    private readonly Dictionary<(int Shader, Engine.RHI.BlendMode Blend, Noesis.StencilMode Stencil), IGraphicsPipeline> _pipelines = [];
    private readonly Dictionary<(object?, object?, object?, object?, object?, object?, object?, object?, object?, object?), IDescriptorSet> _descriptorSets = [];
    private readonly Dictionary<(Noesis.WrapMode, Noesis.MinMagFilter, Noesis.MipFilter), ISampler> _samplers = [];
    private readonly Dictionary<Noesis.Texture, TextureEntry> _textures = [];
    private readonly List<RenderTargetEntry> _renderTargets = [];
    private readonly Dictionary<ITexture, bool> _depthInitialized = [];
    private readonly Dictionary<ITexture, ImageLayout> _layouts = [];
    private readonly List<object> _wrappers = [];
    private IBuffer? _vertexBuffer;
    private int _vertexCapacity;
    private IBuffer? _indexBuffer;
    private int _indexCapacity;
    private IBuffer? _stagingBuffer;
    private int _stagingCapacity;
    private ITexture? _whiteTexture;
    private RenderTargetEntry? _currentTarget;
    private ICommandBuffer? _frameCommands;
    private ICommandBuffer? _externalCommands;
    private ITexture? _externalColor;
    private bool _disposed;
    private IBuffer? _projectionBuffer;
    private bool _projectionValid;

    [StructLayout(LayoutKind.Sequential)]
    private struct PosColorVertex
    {
        public System.Numerics.Vector2 Position;
        public uint Color;
    }

    private readonly Noesis.DeviceCaps _caps;

    public NoesisRenderDevice(IDevice device, SlangShaderCompiler compiler, string shaderDirectory, ILogger? log = null)
    {
        _device = device;
        _compiler = compiler;
        _shaderDirectory = shaderDirectory;
        _log = log;
        _caps = new Noesis.DeviceCaps
        {
            LinearRendering = false,
            SubpixelRendering = false,
            DepthRangeZeroToOne = true,
            ClipSpaceYInverted = false,
        };
    }

    public override Noesis.DeviceCaps Caps => _caps;

    public override Noesis.Texture CreateTexture(string label, uint width, uint height, uint numLevels, Noesis.TextureFormat format, IntPtr data)
    {
        TextureFormat rhiFormat = format switch
        {
            Noesis.TextureFormat.RGBA8 => TextureFormat.R8G8B8A8UNorm,
            Noesis.TextureFormat.RGBX8 => TextureFormat.R8G8B8A8UNorm,
            Noesis.TextureFormat.R8 => TextureFormat.R8Unorm,
            _ => TextureFormat.R8Unorm,
        };
        ITexture texture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Engine.Mathematics.Size2D((int)width, (int)height),
            Format = rhiFormat,
            MipLevels = Math.Max(1u, numLevels),
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination | TextureUsage.TransferSource,
        });
        int bpp = BytesPerPixel(rhiFormat);
        if (data != IntPtr.Zero)
        {
            List<TextureSubresourceData> subresources = [];
            uint w = width;
            uint h = height;
            for (uint level = 0; level < Math.Max(1u, numLevels); level++)
            {
                IntPtr source = Marshal.ReadIntPtr(data, (int)level * IntPtr.Size);
                int bytes = (int)(w * h * bpp);
                byte[] buffer = new byte[bytes];
                if (source != IntPtr.Zero)
                    Marshal.Copy(source, buffer, 0, bytes);
                subresources.Add(new TextureSubresourceData { MipLevel = level, ArrayLayer = 0, Data = buffer });
                w = Math.Max(1u, w >> 1);
                h = Math.Max(1u, h >> 1);
            }
            _device.UploadTextureSubresources(texture, [.. subresources]);
        }
        else
        {
            _device.UploadTextureData(texture, new byte[width * height * bpp]);
        _layouts[texture] = ImageLayout.ShaderReadOnlyOptimal;
        }
        TextureEntry entry = new(texture, format != Noesis.TextureFormat.RGBX8);
        Noesis.Texture wrapper = new NoesisTextureWrapper(entry);
        _wrappers.Add(wrapper);
        _textures[wrapper] = entry;
        return wrapper;
    }

    public override unsafe void UpdateTexture(Noesis.Texture texture, uint level, uint x, uint y, uint width, uint height, IntPtr data)
    {
        if (_disposed || !_textures.TryGetValue(texture, out TextureEntry? entry) || level != 0 || width == 0 || height == 0)
            return;
        int bytes = (int)(width * height * BytesPerPixel(entry.Texture.Format));
        if (_stagingBuffer is null || _stagingCapacity < bytes)
        {
            _stagingBuffer?.Dispose();
            _stagingCapacity = Math.Max(bytes, _stagingCapacity == 0 ? 1 << 20 : _stagingCapacity * 2);
            _stagingBuffer = _device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)_stagingCapacity,
                Usage = BufferUsage.TransferSource,
                Memory = MemoryUsage.CpuToGpu,
            });
        }
        byte* target = (byte*)_stagingBuffer.Map();
        Buffer.MemoryCopy((void*)data, target, bytes, bytes);
        using ICommandBuffer commands = _device.CreateCommandBuffer();
        commands.Begin();
        BarrierTo(commands, entry.Texture, ImageLayout.TransferDstOptimal,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead, PipelineStages.Transfer, ResourceAccess.TransferWrite);
        commands.CopyBufferToImage(_stagingBuffer, entry.Texture, 0, (int)x, (int)y, width, height);
        BarrierTo(commands, entry.Texture, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.FragmentShader, ResourceAccess.ShaderRead);
        commands.End();
        _device.Submit(commands);
    }

    public override Noesis.RenderTarget CreateRenderTarget(string label, uint width, uint height, uint sampleCount, bool needsStencil)
    {
        ITexture color = _device.CreateTexture(new TextureDescription
        {
            Extent = new Engine.Mathematics.Size2D((int)width, (int)height),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource | TextureUsage.TransferDestination | TextureUsage.Sampled,
        });
        _device.UploadTextureData(color, new byte[width * height * 4]);
        ITexture? depthStencil = null;
        if (needsStencil)
        {
            depthStencil = _device.CreateTexture(new TextureDescription
            {
                Extent = new Engine.Mathematics.Size2D((int)width, (int)height),
                Format = TextureFormat.D24UnormS8Uint,
                Usage = TextureUsage.DepthAttachment,
            });
        }
        ITexture resolve = _device.CreateTexture(new TextureDescription
        {
            Extent = new Engine.Mathematics.Size2D((int)width, (int)height),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination | TextureUsage.TransferSource,
        });
        _device.UploadTextureData(resolve, new byte[width * height * 4]);
        _layouts[color] = ImageLayout.ShaderReadOnlyOptimal;
        _layouts[resolve] = ImageLayout.ShaderReadOnlyOptimal;
        RenderTargetEntry entry = new(label, color, depthStencil, resolve);
        _renderTargets.Add(entry);
        NoesisRenderTargetWrapper wrapper = new(entry) { Owner = this };
        _wrappers.Add(wrapper);
        return wrapper;
    }

    public override Noesis.RenderTarget CloneRenderTarget(string label, Noesis.RenderTarget surface)
    {
        RenderTargetEntry source = ResolveRenderTarget(surface);
        return CreateRenderTarget(label, source.Color.Width, source.Color.Height, 1, source.DepthStencil is not null);
    }

    public override void SetRenderTarget(Noesis.RenderTarget surface)
    {
        _currentTarget = surface is null ? null : ResolveRenderTarget(surface);
    }

    public override void BeginOffscreenRender()
    {
        RenderTargetEntry target = _currentTarget
            ?? throw new InvalidOperationException("Noesis offscreen render started without a render target.");
        ICommandBuffer commands = _frameCommands
            ?? throw new InvalidOperationException("Noesis offscreen render started outside a frame.");
        BarrierTo(commands, target.Color, ImageLayout.ColorAttachmentOptimal,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead, PipelineStages.ColorOutput, ResourceAccess.ColorWrite);
        if (target.DepthStencil is not null)
        {
            BarrierTo(commands, target.DepthStencil, ImageLayout.DepthStencilAttachmentOptimal,
                PipelineStages.None, ResourceAccess.None, PipelineStages.EarlyDepth | PipelineStages.LateDepth, ResourceAccess.DepthWrite);
        }
        commands.BeginRendering(new RenderPassInfo
        {
            RenderArea = new Engine.Mathematics.Rect(0, 0, (int)target.Color.Width, (int)target.Color.Height),
            ColorAttachments =
            [
                new ColorAttachmentInfo
                {
                    Texture = target.Color,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearColor = new Engine.Mathematics.Vector4(0f, 0f, 0f, 0f),
                },
            ],
            DepthAttachment = MakeDepthAttachment(target),
        });
        commands.SetViewport(new Viewport(0f, 0f, target.Color.Width, target.Color.Height, 0f, 1f));
        commands.SetScissor(new Engine.Mathematics.Rect(0, 0, (int)target.Color.Width, (int)target.Color.Height));
        target.Resolved = false;
    }

    public override void EndOffscreenRender()
    {
        _frameCommands?.EndRendering();
        for (int index = 0; index < _pendingResolves.Count; index++)
            RecordResolve(_pendingResolves[index]);
        _pendingResolves.Clear();
    }

    public override void BeginOnscreenRender()
    {
        RenderTargetEntry? target;
        ICommandBuffer commands;
        if (_externalColor is not null)
        {
            target = null;
            commands = _externalCommands
                ?? throw new InvalidOperationException("Noesis onscreen render started outside an external pass.");
            commands.SetViewport(new Viewport(0f, 0f, _externalColor.Width, _externalColor.Height, 0f, 1f));
            commands.SetScissor(new Engine.Mathematics.Rect(0, 0, (int)_externalColor.Width, (int)_externalColor.Height));
            return;
        }
        else
        {
            target = _currentTarget
                ?? throw new InvalidOperationException("Noesis onscreen render started without a render target.");
            commands = _frameCommands
                ?? throw new InvalidOperationException("Noesis onscreen render started outside a frame.");
        }
        BarrierTo(commands, target.Color, ImageLayout.ColorAttachmentOptimal,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead, PipelineStages.ColorOutput, ResourceAccess.ColorWrite);
        if (target.DepthStencil is not null)
        {
            BarrierTo(commands, target.DepthStencil, ImageLayout.DepthStencilAttachmentOptimal,
                PipelineStages.None, ResourceAccess.None, PipelineStages.EarlyDepth | PipelineStages.LateDepth, ResourceAccess.DepthWrite);
        }
        commands.BeginRendering(new RenderPassInfo
        {
            RenderArea = new Engine.Mathematics.Rect(0, 0, (int)target.Color.Width, (int)target.Color.Height),
            ColorAttachments =
            [
                new ColorAttachmentInfo
                {
                    Texture = target.Color,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearColor = new Engine.Mathematics.Vector4(0f, 0f, 0f, 0f),
                },
            ],
            DepthAttachment = MakeDepthAttachment(target),
        });
        commands.SetViewport(new Viewport(0f, 0f, target.Color.Width, target.Color.Height, 0f, 1f));
        commands.SetScissor(new Engine.Mathematics.Rect(0, 0, (int)target.Color.Width, (int)target.Color.Height));
    }

    public override void EndOnscreenRender()
    {
        if (_externalColor is null)
            _frameCommands?.EndRendering();
    }

    public override void BeginTile(Noesis.RenderTarget surface, Noesis.Tile tile)
    {
    }

    public override void EndTile(Noesis.RenderTarget surface)
    {
    }

    private readonly List<RenderTargetEntry> _pendingResolves = [];

    public override void ResolveRenderTarget(Noesis.RenderTarget surface, Noesis.Tile[] tiles)
    {
        RenderTargetEntry target = ResolveRenderTarget(surface);
        if (target.Resolved || target.External)
            return;
        target.Resolved = true;
        _pendingResolves.Add(target);
    }

    private void RecordResolve(RenderTargetEntry target)
    {
        ICommandBuffer commands = _frameCommands
            ?? throw new InvalidOperationException("Noesis resolve started outside a frame.");
        BarrierTo(commands, target.Color, ImageLayout.TransferSrcOptimal,
            PipelineStages.ColorOutput, ResourceAccess.ColorWrite, PipelineStages.Transfer, ResourceAccess.TransferRead);
        BarrierTo(commands, target.Resolve, ImageLayout.TransferDstOptimal,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead, PipelineStages.Transfer, ResourceAccess.TransferWrite);
        commands.CopyImage(target.Color, ImageLayout.TransferSrcOptimal, target.Resolve, ImageLayout.TransferDstOptimal);
        BarrierTo(commands, target.Resolve, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.FragmentShader, ResourceAccess.ShaderRead);
        BarrierTo(commands, target.Color, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStages.Transfer, ResourceAccess.TransferRead, PipelineStages.FragmentShader, ResourceAccess.ShaderRead);
    }

    private void BarrierTo(ICommandBuffer commands, ITexture texture, ImageLayout newLayout,
        PipelineStages sourceStages, ResourceAccess sourceAccess, PipelineStages destinationStages, ResourceAccess destinationAccess)
    {
        if (!_layouts.TryGetValue(texture, out ImageLayout oldLayout))
            oldLayout = ImageLayout.Undefined;
        if (oldLayout == newLayout)
            return;
        commands.ImageBarrier(texture, oldLayout, newLayout, sourceStages, sourceAccess, destinationStages, destinationAccess);
        _layouts[texture] = newLayout;
    }

    public override IntPtr MapVertices(uint bytes)
    {
        if (_vertexBuffer is null || _vertexCapacity < bytes)
        {
            _vertexBuffer?.Dispose();
            int capacity = Math.Max((int)bytes, _vertexCapacity == 0 ? 1 << 20 : _vertexCapacity * 2);
            _vertexBuffer = _device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)capacity,
                Usage = BufferUsage.Vertex | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
            _vertexCapacity = capacity;
        }
        return _vertexBuffer.Map();
    }

    public override void UnmapVertices()
    {
    }

    public override IntPtr MapIndices(uint bytes)
    {
        if (_indexBuffer is null || _indexCapacity < bytes)
        {
            _indexBuffer?.Dispose();
            int capacity = Math.Max((int)bytes, _indexCapacity == 0 ? 1 << 18 : _indexCapacity * 2);
            _indexBuffer = _device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)capacity,
                Usage = BufferUsage.Index | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
            _indexCapacity = capacity;
        }
        return _indexBuffer.Map();
    }

    public override void UnmapIndices()
    {
    }

    public unsafe override void DrawBatch(ref Noesis.Batch batch)
    {
        if (_disposed || batch.NumIndices == 0 || _vertexBuffer is null || _indexBuffer is null)
            return;
        if (_externalColor is null && _currentTarget is null)
            return;
        byte shaderIndex = (byte)batch.Shader.Index;
        if (shaderIndex >= NoesisShaderTables.ShaderCount)
            return;
        UpdateProjection(ref batch);
        IGraphicsPipeline pipeline = GetPipeline(shaderIndex, batch.RenderState);
        IDescriptorSet set = GetDescriptorSet(ref batch);
        ICommandBuffer commands = _externalColor is not null ? _externalCommands! : _frameCommands!;
        commands.BindGraphicsPipeline(pipeline);
        if (set is not null)
            commands.BindDescriptorSet(set, 0);
        NoesisPushConstants pushConstants = default;
        if (batch.VertexUniform0.Values != IntPtr.Zero)
        {
            float[] projection = new float[16];
            Marshal.Copy(batch.VertexUniform0.Values, projection, 0, 16);
            pushConstants.projScaleX = projection[0];
            pushConstants.projOffsetX = projection[3];
            pushConstants.projScaleY = projection[5];
            pushConstants.projOffsetY = projection[7];
        }
        if (batch.VertexUniform1.Values != IntPtr.Zero)
        {
            float[] textureSize = new float[2];
            Marshal.Copy(batch.VertexUniform1.Values, textureSize, 0, 2);
            pushConstants.textureSize = new System.Numerics.Vector2(textureSize[0], textureSize[1]);
        }
        IntPtr pixelSource = UsesPixelUniform1(shaderIndex) ? batch.PixelUniform1.Values : batch.PixelUniform0.Values;
        if (pixelSource != IntPtr.Zero)
        {
            float[] pixels = new float[8];
            Marshal.Copy(pixelSource, pixels, 0, 8);
            pushConstants.uniform0 = new System.Numerics.Vector4(pixels[0], pixels[1], pixels[2], pixels[3]);
            pushConstants.uniform1 = new System.Numerics.Vector4(pixels[4], pixels[5], pixels[6], 0f);
        }
        ShaderStages pushStages = ShaderStages.None;
        foreach (PushConstantRange range in pipeline.ShaderProgram.Reflection.PushConstants)
            pushStages |= range.Stages;
        if (pushStages != ShaderStages.None)
            commands.PushConstants(Bytes(pushConstants), pushStages);
        if (batch.RenderState.StencilMode is not Noesis.StencilMode.Disabled and not Noesis.StencilMode.Disabled_ZTest)
            commands.SetStencilReference(batch.StencilRef);
        commands.BindVertexBuffer(0, _vertexBuffer, batch.VertexOffset);
        commands.BindIndexBuffer(_indexBuffer, IndexType.UInt16);
        commands.DrawIndexed(batch.NumIndices, 1, batch.StartIndex, 0, 0);
    }

    private void UpdateProjection(ref Noesis.Batch batch)
    {
        if (_projectionBuffer is null)
        {
            _projectionBuffer = _device.CreateBuffer(new BufferDescription
            {
                Size = 64,
                Usage = BufferUsage.Uniform | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
        }
        if (batch.VertexUniform0.Values == IntPtr.Zero || _projectionValid)
            return;
        _projectionValid = true;
        float[] projection = new float[16];
        Marshal.Copy(batch.VertexUniform0.Values, projection, 0, 16);
        NoesisProjectionData data = default;
        data.row0 = new System.Numerics.Vector4(projection[0], projection[1], projection[2], projection[3]);
        data.row1 = new System.Numerics.Vector4(projection[4], projection[5], projection[6], projection[7]);
        data.row2 = new System.Numerics.Vector4(projection[8], projection[9], projection[10], projection[11]);
        data.row3 = new System.Numerics.Vector4(projection[12], projection[13], projection[14], projection[15]);
        _device.UploadBufferData(_projectionBuffer, Bytes(data));
    }

    public void BeginFrame(ICommandBuffer commandBuffer)
    {
        _frameCommands = commandBuffer;
        _projectionValid = false;
    }



    public void EndFrame() => _frameCommands = null;

    public void BeginExternalPass(ICommandBuffer commandBuffer, ITexture color)
    {
        _externalCommands = commandBuffer;
        _externalColor = color;
    }

    public void EndExternalPass()
    {
        _externalCommands = null;
        _externalColor = null;
    }

    internal IBuffer? ProjectionBuffer => _projectionBuffer;

    internal void RegisterTexture(Noesis.Texture wrapper, ITexture texture)
    {
        _textures[wrapper] = new TextureEntry(texture, true);
    }

    internal ITexture CreateRenderTargetColor(uint width, uint height)
    {
        ITexture color = _device.CreateTexture(new TextureDescription
        {
            Extent = new Engine.Mathematics.Size2D((int)width, (int)height),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.ColorAttachment | TextureUsage.TransferDestination | TextureUsage.TransferSource | TextureUsage.Sampled,
        });
        _device.UploadTextureData(color, new byte[width * height * 4]);
        return color;
    }

    internal ITexture EnsureWhiteTexture()
    {
        if (_whiteTexture is not null)
            return _whiteTexture;
        _whiteTexture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Engine.Mathematics.Size2D(1, 1),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        _device.UploadTextureData(_whiteTexture, [255, 255, 255, 255]);
        return _whiteTexture;
    }

    internal ISampler GetSampler(Noesis.SamplerState sampler)
    {
        (Noesis.WrapMode, Noesis.MinMagFilter, Noesis.MipFilter) key =
            (sampler.WrapMode, sampler.MinMagFilter, sampler.MipFilter);
        if (_samplers.TryGetValue(key, out ISampler? cached))
            return cached;
        ISampler created = _device.CreateSampler(new SamplerDescription
        {
            MagFilter = sampler.MinMagFilter == Noesis.MinMagFilter.Nearest ? FilterMode.Nearest : FilterMode.Linear,
            MinFilter = sampler.MinMagFilter == Noesis.MinMagFilter.Nearest ? FilterMode.Nearest : FilterMode.Linear,
            AddressMode = sampler.WrapMode switch
            {
                Noesis.WrapMode.Repeat => AddressMode.Repeat,
                Noesis.WrapMode.Mirror => AddressMode.MirroredRepeat,
                Noesis.WrapMode.MirrorU or Noesis.WrapMode.MirrorV => AddressMode.Repeat,
                Noesis.WrapMode.ClampToEdge or Noesis.WrapMode.ClampToZero => AddressMode.Clamp,
                _ => AddressMode.Clamp,
            },
        });
        _samplers[key] = created;
        return created;
    }

    private static DepthAttachmentInfo? MakeDepthAttachment(RenderTargetEntry target) => target.DepthStencil is null
        ? null
        : new DepthAttachmentInfo
        {
            Texture = target.DepthStencil,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearDepth = 1f,
            ClearStencil = 0,
            Layout = ImageLayout.DepthStencilAttachmentOptimal,
        };

    private static bool UsesPixelUniform1(int shader) => shader is 50 or 51;

    private IGraphicsPipeline GetPipeline(byte shader, Noesis.RenderState state)
    {
        Engine.RHI.BlendMode blend = !state.ColorEnable
            ? Engine.RHI.BlendMode.Overwrite
            : state.BlendMode switch
            {
                Noesis.BlendMode.Src => Engine.RHI.BlendMode.None,
                Noesis.BlendMode.SrcOver => Engine.RHI.BlendMode.Premultiplied,
                Noesis.BlendMode.SrcOver_Multiply => Engine.RHI.BlendMode.Multiply,
                Noesis.BlendMode.SrcOver_Screen => Engine.RHI.BlendMode.Screen,
                Noesis.BlendMode.SrcOver_Additive => Engine.RHI.BlendMode.Additive,
                _ => Engine.RHI.BlendMode.Premultiplied,
            };
        Noesis.StencilMode stencil = state.StencilMode switch
        {
            Noesis.StencilMode.Disabled_ZTest => Noesis.StencilMode.Disabled,
            Noesis.StencilMode.Equal_Keep_ZTest => Noesis.StencilMode.Equal_Keep,
            _ => state.StencilMode,
        };
        (int, Engine.RHI.BlendMode, Noesis.StencilMode) key = (shader, blend, stencil);
        if (_pipelines.TryGetValue(key, out IGraphicsPipeline? cached))
            return cached;
        IShaderProgram program = GetProgram(shader);
        bool stencilTest = stencil != Noesis.StencilMode.Disabled;
        StencilFaceState face = stencil switch
        {
            Noesis.StencilMode.Equal_Keep => new StencilFaceState { Compare = CompareOp.Equal, Fail = StencilOp.Keep, Pass = StencilOp.Keep },
            Noesis.StencilMode.Equal_Incr => new StencilFaceState { Compare = CompareOp.Equal, Fail = StencilOp.Keep, Pass = StencilOp.IncrementSaturate },
            Noesis.StencilMode.Equal_Decr => new StencilFaceState { Compare = CompareOp.Equal, Fail = StencilOp.Keep, Pass = StencilOp.DecrementSaturate },
            Noesis.StencilMode.Clear => new StencilFaceState { Compare = CompareOp.Always, Fail = StencilOp.Keep, Pass = StencilOp.Zero },
            _ => new StencilFaceState(),
        };
        IGraphicsPipeline pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = $"Noesis_{shader}_{blend}_{stencil}",
            ShaderProgram = program,
            VertexLayouts = [NoesisShaderTables.GetVertexLayout(shader)],
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            StencilTest = stencilTest,
            StencilFront = face,
            StencilBack = face,
            BlendMode = blend,
            ColorAttachmentFormats = [TextureFormat.R8G8B8A8UNorm],
            DepthAttachmentFormat = TextureFormat.D24UnormS8Uint,
        });
        _pipelines[key] = pipeline;
        return pipeline;
    }

    private IShaderProgram GetProgram(byte shader)
    {
        if (_programs.TryGetValue(shader, out IShaderProgram? cached))
            return cached;
        ShaderProgramDescription description = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, ShaderName),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
            NoesisShaderTables.GetDefines(shader),
            programName: $"Noesis_{shader}");
        IShaderProgram program = _device.CreateShaderProgram(description);
        _programs[shader] = program;
        return program;
    }

    private IDescriptorSet? GetDescriptorSet(ref Noesis.Batch batch)
    {
        IShaderProgram program = GetProgram((byte)batch.Shader.Index);
        if (!program.Reflection.DescriptorSets.Any(layout => layout.SetIndex == 0))
            return null;
        ISampler patternSampler = GetSampler(batch.PatternSampler);
        ISampler rampsSampler = GetSampler(batch.RampsSampler);
        ISampler imageSampler = GetSampler(batch.ImageSampler);
        ISampler glyphsSampler = GetSampler(batch.GlyphsSampler);
        ISampler shadowSampler = GetSampler(batch.ShadowSampler);
        ITexture white = EnsureWhiteTexture();
        ITexture patternTexture = batch.Pattern is not null ? _textures[batch.Pattern].Texture : white;
        ITexture rampsTexture = batch.Ramps is not null ? _textures[batch.Ramps].Texture : white;
        ITexture imageTexture = batch.Image is not null ? _textures[batch.Image].Texture : white;
        ITexture glyphsTexture = batch.Glyphs is not null ? _textures[batch.Glyphs].Texture : white;
        ITexture shadowTexture = batch.Shadow is not null ? _textures[batch.Shadow].Texture : white;
        (object?, object?, object?, object?, object?, object?, object?, object?, object?, object?) key =
            (batch.Pattern, batch.Ramps, batch.Image, batch.Glyphs, batch.Shadow,
            patternSampler, rampsSampler, imageSampler, glyphsSampler, shadowSampler);
        if (_descriptorSets.TryGetValue(key, out IDescriptorSet? cached))
            return cached;
        IDescriptorSet set = program.CreateDescriptorSet(0);
        HashSet<uint> bindings = program.Reflection.DescriptorSets
            .Where(layout => layout.SetIndex == 0)
            .SelectMany(layout => layout.Bindings)
            .Select(binding => binding.Binding)
            .ToHashSet();
        if (bindings.Contains(0u))
            set.WriteTexture(0, patternTexture, patternSampler);
        if (bindings.Contains(1u))
            set.WriteTexture(1, rampsTexture, rampsSampler);
        if (bindings.Contains(2u))
            set.WriteTexture(2, imageTexture, imageSampler);
        if (bindings.Contains(3u))
            set.WriteTexture(3, glyphsTexture, glyphsSampler);
        if (bindings.Contains(4u))
            set.WriteTexture(4, shadowTexture, shadowSampler);
        if (bindings.Contains(5u) && _projectionBuffer is not null)
            set.WriteUniformBuffer(5, _projectionBuffer);
        _descriptorSets[key] = set;
        return set;
    }

    private static int BytesPerPixel(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1,
        _ => 4,
    };

    private static unsafe byte[] Bytes<T>(T value) where T : unmanaged
    {
        byte[] bytes = new byte[Marshal.SizeOf<T>()];
        T* source = &value;
        fixed (byte* destination = bytes)
            Buffer.MemoryCopy(source, destination, bytes.Length, bytes.Length);
        return bytes;
    }

    private RenderTargetEntry ResolveRenderTarget(Noesis.RenderTarget surface) =>
        ((NoesisRenderTargetWrapper)surface).Entry;

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct NoesisPushConstants
    {
        [FieldOffset(0)] public float projScaleX;
        [FieldOffset(4)] public float projOffsetX;
        [FieldOffset(8)] public float projScaleY;
        [FieldOffset(12)] public float projOffsetY;
        [FieldOffset(16)] public System.Numerics.Vector2 textureSize;
        [FieldOffset(32)] public System.Numerics.Vector4 uniform0;
        [FieldOffset(48)] public System.Numerics.Vector4 uniform1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NoesisProjectionData
    {
        public System.Numerics.Vector4 row0;
        public System.Numerics.Vector4 row1;
        public System.Numerics.Vector4 row2;
        public System.Numerics.Vector4 row3;
    }

    internal sealed class TextureEntry(ITexture texture, bool hasAlpha)
    {
        public ITexture Texture { get; } = texture;
        public bool HasAlpha { get; } = hasAlpha;
    }

    private sealed class RenderTargetEntry(string label, ITexture color, ITexture? depthStencil, ITexture resolve)
    {
        public string Label { get; } = label;
        public ITexture Color { get; } = color;
        public ITexture? DepthStencil { get; } = depthStencil;
        public ITexture Resolve { get; } = resolve;
        public bool Resolved { get; set; }
        public bool External { get; init; }
    }

    private sealed class NoesisTextureWrapper : Noesis.Texture
    {
        private readonly TextureEntry _entry;

        public NoesisTextureWrapper(TextureEntry entry) => _entry = entry;

        public NoesisTextureWrapper(ITexture texture) => _entry = new TextureEntry(texture, true);

        public override uint Width => _entry.Texture.Width;
        public override uint Height => _entry.Texture.Height;
        public override bool HasMipMaps => _entry.Texture.MipLevels > 1;
        public override bool IsInverted => false;
        public override bool HasAlpha => _entry.HasAlpha;
    }

    private sealed class NoesisRenderTargetWrapper(RenderTargetEntry entry) : Noesis.RenderTarget
    {
        private NoesisTextureWrapper? _texture;
        public RenderTargetEntry Entry { get; } = entry;
        public override Noesis.Texture Texture
        {
            get
            {
                if (_texture is null)
                {
                    _texture = new NoesisTextureWrapper(Entry.Color);
                    Owner?.RegisterTexture(_texture, Entry.Color);
                }
                return _texture;
            }
        }

        internal NoesisRenderDevice? Owner { get; set; }
    }
}
