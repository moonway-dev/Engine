using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using System.Reflection;
using System.Runtime.InteropServices;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed partial class TerrainGpuTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ParticleData
    {
        public Matrix4x4 Model;
        public Vector4 OriginTime, AccelerationLifetime, SizeGravityRateDelta, Color, SizeColorRanges, RotationDuration;
        public uint Offset, Count, First, CurveBase, Seed, Padding0, Padding1, Padding2;
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void GpuParticlesEvaluateLifetimeSpeedCustomDataAndSheetAnimation(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        Scene.Scene scene = new("GPU modules");
        ParticleSystem system = scene.CreateObject("Particles").AddComponent<ParticleSystem>();
        system.Main.StartSize = ParticleCurve.ConstantValue(2);
        system.Main.StartSpeed = ParticleCurve.ConstantValue(3);
        system.Main.StartLifetime = ParticleCurve.ConstantValue(4);
        system.Main.StartRotation = ParticleCurve.ConstantValue(0);
        system.Main.StartColor.Color = Color.White;
        system.SizeOverLifetime.Enabled = true;
        system.SizeOverLifetime.Size = ParticleCurve.FromCurve((0, 1), (1, 0));
        system.ColorOverLifetime.Enabled = true;
        system.ColorOverLifetime.Color = ParticleGradient.FromKeys(Color.White, Color.White, 1, 0);
        system.SizeBySpeed.Enabled = true;
        system.SizeBySpeed.SpeedRange = new Vector2(0, 6);
        system.SizeBySpeed.Size = ParticleCurve.ConstantValue(2);
        system.RotationOverLifetime.Enabled = true;
        system.RotationOverLifetime.AngularVelocity = ParticleCurve.ConstantValue(90);
        system.CustomData.Enabled = true;
        system.CustomData.Channels[0].X = ParticleCurve.ConstantValue(7);
        system.TextureSheetAnimation.Enabled = true;
        system.TextureSheetAnimation.Tiles = new Vector2(4, 2);
        system.TextureSheetAnimation.FrameOverTime = ParticleCurve.FromCurve((0, 0), (1, 1));
        List<Vector4> curveData = [];
        typeof(RendererModule).Assembly.GetType("Engine.Rendering.ParticleGpuCurves", true)!
            .GetMethod("Append", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [system, curveData]);
        using IBuffer curves = Upload<Vector4>(device, CollectionsMarshal.AsSpan(curveData));
        ParticleData data = new()
        {
            Model = Matrix4x4.CreateTranslation(new Vector3(1, 2, 3)), OriginTime = new Vector4(0, 0, 0, 3),
            AccelerationLifetime = new Vector4(0, -2, 0, 4), SizeGravityRateDelta = new Vector4(0, 0, 1, 0.1f),
            Color = new Vector4(1, 1, 1, 1), SizeColorRanges = new Vector4(0, 6, 0, 6), RotationDuration = new Vector4(0, 6, 5, 1), Count = 1, First = 1,
        };
        using IBuffer uniform = Upload<ParticleData>(device, [data], BufferUsage.Uniform);
        using IBuffer instances = device.CreateBuffer(new BufferDescription { Size = (ulong)ParticleInstance.SizeInBytes, ElementStride = (uint)ParticleInstance.SizeInBytes, Usage = BufferUsage.Storage | BufferUsage.TransferSource });
        using IShaderProgram program = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "ParticleSimulation.slang"), [(ShaderStage.Compute, "csMain")]));
        using IComputePipeline pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Name = "ParticleModuleRegression", ShaderProgram = program });
        using IDescriptorSet set = program.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, uniform); set.WriteStorageBuffer(1, instances); set.WriteStorageBuffer(2, curves);
        using ICommandBuffer commands = device.CreateCommandBuffer(); commands.Begin(); commands.BindComputePipeline(pipeline); commands.BindDescriptorSet(set, 0); commands.Dispatch(1); commands.End(); device.Submit(commands); device.WaitIdle();
        ParticleInstance particle = ReadBuffer<ParticleInstance>(device, instances, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite)[0];
        Assert.InRange(particle.PositionSize.X, 0.9999f, 1.0001f);
        Assert.InRange(particle.PositionSize.Y, 3.9999f, 4.0001f);
        Assert.InRange(particle.PositionSize.Z, 2.9999f, 3.0001f);
        Assert.InRange(particle.SizeRotation.X, 1.9999f, 2.0001f);
        Assert.InRange(particle.Color.W, 0.4999f, 0.5001f);
        Assert.InRange(particle.PositionSize.W, MathF.PI - 0.0001f, MathF.PI + 0.0001f);
        Assert.Equal(7, particle.Custom0.X);
        Assert.Equal(new Vector4(0, 0.5f, 0.25f, 0.5f), particle.UvRect);
        Assert.InRange(particle.Velocity.Y, -1.0001f, -0.9999f);
        output.WriteLine($"{backend}: particle position, size, alpha, rotation, custom data, velocity and atlas frame match expected values.");
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void InstancedPbrVerticesMatchIndividualDrawsAcrossCameraMotion(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        string shader = Path.Combine(Path.GetDirectoryName(gpu.ShaderPath)!, "InstancingTest.slang");
        File.WriteAllText(shader, """
            #include "PBR.slang"
            [shader("fragment")]
            float4 psTest(FragmentInput input) : SV_Target
            {
                return float4(saturate(input.worldPosition.xyz * 0.2 + 0.5 + input.normal * 0.01 + input.tangent * 0.01
                    + input.handedness * 0.001 + float3(input.uv, 0.0) * 0.01
                    + input.currentClipPosition.xyz * 0.001 + input.previousClipPosition.xyz * 0.001), 1.0);
            }
            """);
        using IShaderProgram normal = device.CreateShaderProgram(gpu.Compiler.CompileProgram(shader, [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psTest")], options: new() { IncludeDirectories = [gpu.ShaderDirectory] }));
        using IShaderProgram instanced = device.CreateShaderProgram(gpu.Compiler.CompileProgram(shader, [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psTest")], new Dictionary<string, string?> { ["MESH_INSTANCING"] = "1" }, options: new() { IncludeDirectories = [gpu.ShaderDirectory] }));
        IGraphicsPipeline Pipeline(IShaderProgram program) => device.CreateGraphicsPipeline(new GraphicsPipelineDescription { Name = "InstancingRegression", ShaderProgram = program, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None, DepthTest = false, DepthWrite = false, ColorAttachmentFormats = [TextureFormat.R8G8B8A8UNorm] });
        using IGraphicsPipeline normalPipeline = Pipeline(normal), instancePipeline = Pipeline(instanced);
        Vertex[] vertices = [new() { Position = new Vector3(-0.12f, -0.18f, 0.5f), Normal = Vector3.Up, Tangent = new Vector4(1, 0, 0, 1) }, new() { Position = new Vector3(0.12f, -0.18f, 0.5f), Normal = Vector3.Up, Tangent = new Vector4(1, 0, 0, 1) }, new() { Position = new Vector3(0, 0.18f, 0.5f), Normal = Vector3.Up, Tangent = new Vector4(1, 0, 0, 1) }];
        using IBuffer vertex = Upload<Vertex>(device, vertices, BufferUsage.Vertex);
        using IBuffer material = Upload<MaterialData>(device, [new MaterialData { UvScale = Vector2.One }], BufferUsage.Uniform);
        for (int frame = 0; frame < 6; frame++)
        {
            ModelConstants[] models = Enumerable.Range(0, 4).Select(index => ModelConstants.FromModel(Matrix4x4.CreateTranslation(new Vector3((index - 1.5f) * 0.4f, (frame - 3) * 0.03f, 0)))).ToArray();
            using IBuffer modelBuffer = Upload<ModelConstants>(device, models);
            using IBuffer camera = Upload<CameraData>(device, [new CameraData { ViewProjection = Matrix4x4.CreateTranslation(new Vector3(frame * 0.01f, 0, 0)), PreviousViewProjection = Matrix4x4.Identity }], BufferUsage.Uniform);
            byte[] Render(IShaderProgram program, IGraphicsPipeline pipeline, bool batch)
            {
                using ITexture target = device.CreateTexture(new TextureDescription { Extent = new Size2D(127, 73), Format = TextureFormat.R8G8B8A8UNorm, Usage = TextureUsage.ColorAttachment | TextureUsage.TransferSource });
                using IDescriptorSet cameraSet = program.CreateDescriptorSet(0), materialSet = program.CreateDescriptorSet(1);
                cameraSet.WriteUniformBuffer(0, camera); materialSet.WriteUniformBuffer(0, material);
                using IDescriptorSet? modelSet = batch ? program.CreateDescriptorSet(3) : null;
                modelSet?.WriteStorageBuffer(0, modelBuffer);
                using ICommandBuffer commands = device.CreateCommandBuffer(); commands.Begin(); commands.ImageBarrier(target, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
                commands.BeginRendering(new RenderPassInfo { RenderArea = new Rect(0, 0, 127, 73), ColorAttachments = [new ColorAttachmentInfo { Texture = target, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store, ClearColor = new Vector4(0, 0, 0, 1) }] });
                commands.BindGraphicsPipeline(pipeline); commands.BindDescriptorSet(cameraSet, 0); commands.BindDescriptorSet(materialSet, 1); if (modelSet is not null) commands.BindDescriptorSet(modelSet, 3);
                commands.SetViewport(new Viewport(0, 0, 127, 73, 0, 1)); commands.SetScissor(new Rect(0, 0, 127, 73)); commands.BindVertexBuffer(0, vertex);
                if (batch) commands.Draw(3, 4);
                else foreach (ModelConstants model in models) { commands.PushConstants(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in model, 1)), ShaderStages.Vertex); commands.Draw(3); }
                commands.EndRendering(); commands.End(); device.Submit(commands); device.WaitIdle();
                return Assert.IsType<byte[]>(gpu.Rhi.ReadTexturePixels(target, ImageLayout.ColorAttachmentOptimal));
            }
            byte[] expected = Render(normal, normalPipeline, false), actual = Render(instanced, instancePipeline, true);
            Assert.Equal(expected, actual);
            Assert.Contains(actual.Where((_, index) => index % 4 != 3), value => value > 0);
        }
        output.WriteLine($"{backend}: instanced PBR matches individual draws pixel-for-pixel over six moving-camera frames.");
    }
}
