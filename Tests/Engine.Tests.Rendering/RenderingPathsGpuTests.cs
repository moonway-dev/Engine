using Engine.Assets;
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
    private struct HiZData
    {
        public Matrix4x4 Clip;
        public uint Width, Height, Source, Target, SourceWidth, SourceHeight, Count, Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TestBounds
    {
        public Vector4 Minimum, Maximum;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SelectionData
    {
        public Matrix4x4 Model, Clip;
        public Vector4 PositionNear, ForwardProjection, Settings;
        public uint Count, VisibleBase, ArgumentBase, Budget;
    }

    private static IBuffer Upload<T>(IDevice device, ReadOnlySpan<T> values, BufferUsage usage = BufferUsage.Storage) where T : unmanaged
    {
        IBuffer buffer = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)(values.Length * Marshal.SizeOf<T>()), ElementStride = (uint)Marshal.SizeOf<T>(),
            Usage = usage | BufferUsage.TransferDestination, Memory = MemoryUsage.GpuOnly,
        });
        device.UploadBufferData(buffer, MemoryMarshal.AsBytes(values));
        return buffer;
    }

    private static T[] ReadBuffer<T>(IDevice device, IBuffer buffer, PipelineStages stage, ResourceAccess access) where T : unmanaged
    {
        using IBuffer readback = device.CreateBuffer(new BufferDescription { Size = buffer.Size, Usage = BufferUsage.TransferDestination, Memory = MemoryUsage.GpuToCpu });
        using ICommandBuffer commands = device.CreateCommandBuffer();
        commands.Begin();
        commands.BufferBarrier(buffer, buffer.Size, stage, access, PipelineStages.Transfer, ResourceAccess.TransferRead);
        commands.CopyBufferToBuffer(buffer, readback, buffer.Size);
        commands.BufferBarrier(readback, readback.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.Host, ResourceAccess.HostRead);
        commands.End(); device.Submit(commands); device.WaitIdle();
        byte[] bytes = new byte[(int)buffer.Size];
        IntPtr mapped = readback.Map();
        try { Marshal.Copy(mapped, bytes, 0, bytes.Length); }
        finally { readback.Unmap(); }
        return MemoryMarshal.Cast<byte, T>(bytes).ToArray();
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void HiZPreservesVisibleBoundsAcrossMotionOddExtentsAndDepthHoles(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        using IShaderProgram buildProgram = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csBuild")]));
        using IShaderProgram cullProgram = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "HierarchicalDepth.slang"), [(ShaderStage.Compute, "csCull")],
            new Dictionary<string, string?> { ["HIZ_FLIP_Y"] = backend == GraphicsBackend.DirectX12 ? "1" : "0" }));
        using IComputePipeline build = device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZRegressionBuild", ShaderProgram = buildProgram });
        using IComputePipeline cull = device.CreateComputePipeline(new ComputePipelineDescription { Name = "HiZRegressionCull", ShaderProgram = cullProgram });
        int verified = 0, rejected = 0;
        foreach ((int width, int height) in new[] { (65, 37), (127, 73), (96, 64) })
        {
            int total = 0;
            for (int w = width, h = height; ; w = (w + 1) / 2, h = (h + 1) / 2)
            {
                total += w * h;
                if (w == 1 && h == 1) break;
            }
            float[] depths = Enumerable.Repeat(0.25f, width * height).ToArray();
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (x == width - 1 || y == height - 1 || (x % 17 == 0 && y % 11 == 0)) depths[y * width + x] = 1f;
            using ITexture depth = device.CreateTexture(new TextureDescription { Extent = new Size2D(width, height), Format = TextureFormat.R32Float, Usage = TextureUsage.Sampled | TextureUsage.TransferDestination });
            device.UploadTextureData(depth, MemoryMarshal.AsBytes(depths.AsSpan()));
            using IBuffer pyramid = device.CreateBuffer(new BufferDescription { Size = (ulong)total * 4, ElementStride = 4, Usage = BufferUsage.Storage | BufferUsage.TransferSource, Memory = MemoryUsage.GpuOnly });
            List<IDisposable> resources = [];
            try
            {
                using ICommandBuffer commands = device.CreateCommandBuffer();
                commands.Begin(); commands.BindComputePipeline(build);
                uint source = uint.MaxValue, target = 0, sw = (uint)width, sh = (uint)height;
                for (uint w = (uint)width, h = (uint)height; ; w = (w + 1) / 2, h = (h + 1) / 2)
                {
                    HiZData data = new() { Width = w, Height = h, Source = source, Target = target, SourceWidth = sw, SourceHeight = sh };
                    IBuffer uniform = Upload<HiZData>(device, [data], BufferUsage.Uniform); resources.Add(uniform);
                    IDescriptorSet set = buildProgram.CreateDescriptorSet(0); resources.Add(set);
                    set.WriteUniformBuffer(0, uniform); set.WriteTexture(1, depth); set.WriteStorageBuffer(2, pyramid);
                    commands.BindDescriptorSet(set, 0); commands.Dispatch((w + 7) / 8, (h + 7) / 8);
                    commands.BufferBarrier(pyramid, pyramid.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite);
                    if (w == 1 && h == 1) break;
                    source = target; target += w * h; sw = w; sh = h;
                }
                commands.End(); device.Submit(commands); device.WaitIdle();
                float[] levels = ReadBuffer<float>(device, pyramid, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
                Assert.Equal(1f, levels[^1]);
                for (int frame = 0; frame < 12; frame++)
                {
                    Matrix4x4 clip = Matrix4x4.CreateTranslation(new Vector3((frame - 6) * 0.017f, (frame - 6) * -0.013f, 0));
                    List<TestBounds> boxes = [];
                    List<bool> mustBeVisible = [];
                    for (int y = 1; y < height; y += 3)
                    for (int x = 1; x < width; x += 3)
                    {
                        float minX = 2f * x / width - 1, maxX = 2f * (x + 0.4f) / width - 1;
                        float minY = 2f * y / height - 1, maxY = 2f * (y + 0.4f) / height - 1;
                        boxes.Add(new TestBounds { Minimum = new Vector4(minX, minY, 0.7f, 0), Maximum = new Vector4(maxX, maxY, 0.71f, 0) });
                        float tx = (frame - 6) * 0.017f, ty = (frame - 6) * -0.013f;
                        float loX = (minX + tx + 1) * 0.5f, hiX = (maxX + tx + 1) * 0.5f;
                        float loY = (minY + ty + 1) * 0.5f, hiY = (maxY + ty + 1) * 0.5f;
                        if (backend == GraphicsBackend.DirectX12) (loY, hiY) = (1 - hiY, 1 - loY);
                        bool visible = loX < 0 || hiX > 1 || loY < 0 || hiY > 1;
                        for (int py = Math.Clamp((int)MathF.Floor(loY * height), 0, height - 1); py <= Math.Clamp((int)MathF.Ceiling(hiY * height), 0, height - 1); py++)
                        for (int px = Math.Clamp((int)MathF.Floor(loX * width), 0, width - 1); px <= Math.Clamp((int)MathF.Ceiling(hiX * width), 0, width - 1); px++)
                            visible |= depths[py * width + px] >= 0.7f;
                        mustBeVisible.Add(visible);
                    }
                    boxes.Add(new TestBounds { Minimum = new Vector4(-0.1f, -0.1f, -0.1f, 0), Maximum = new Vector4(0.1f, 0.1f, 0.2f, 0) });
                    mustBeVisible.Add(true);
                    using IBuffer bounds = Upload<TestBounds>(device, CollectionsMarshal.AsSpan(boxes));
                    using IBuffer arguments = Upload<DrawIndexedIndirectArguments>(device, Enumerable.Repeat(new DrawIndexedIndirectArguments { IndexCount = 3, InstanceCount = 1 }, boxes.Count).ToArray(), BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.TransferSource);
                    using IBuffer constants = Upload<HiZData>(device, [new HiZData { Clip = clip, Width = (uint)width, Height = (uint)height, Count = (uint)boxes.Count }], BufferUsage.Uniform);
                    using IDescriptorSet set = cullProgram.CreateDescriptorSet(0);
                    set.WriteUniformBuffer(0, constants); set.WriteStorageBuffer(2, pyramid); set.WriteStorageBuffer(3, bounds); set.WriteStorageBuffer(4, arguments);
                    using ICommandBuffer cullCommands = device.CreateCommandBuffer();
                    cullCommands.Begin(); cullCommands.BufferBarrier(arguments, arguments.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead | ResourceAccess.ShaderWrite);
                    cullCommands.BindComputePipeline(cull); cullCommands.BindDescriptorSet(set, 0); cullCommands.Dispatch(((uint)boxes.Count + 63) / 64); cullCommands.End();
                    device.Submit(cullCommands); device.WaitIdle();
                    var result = ReadBuffer<DrawIndexedIndirectArguments>(device, arguments, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
                    for (int i = 0; i < result.Length; i++)
                    {
                        if (mustBeVisible[i]) Assert.True(result[i].InstanceCount == 1, $"{backend} {width}x{height} frame {frame}, visible box {i} was culled");
                        if (result[i].InstanceCount == 0) rejected++;
                        verified++;
                    }
                }
            }
            finally { device.WaitIdle(); for (int i = resources.Count - 1; i >= 0; i--) resources[i].Dispose(); }
        }
        Assert.True(rejected > 0);
        output.WriteLine($"{backend}: {verified} bounds across 36 moving-camera frames, {rejected} occluded bounds, no visible bounds lost.");
    }

    [TerrainGpuTheory]
    [InlineData(GraphicsBackend.DirectX12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void GpuClusterCutsMatchCpuAcrossMotionAndForcedLevels(GraphicsBackend backend)
    {
        using GpuFixture gpu = new(backend);
        IDevice device = gpu.Rhi.Device;
        MeshClusterData data = new()
        {
            Vertices = [], Indices = [], SourceTriangleCount = 4, Levels = 2,
            Clusters = [
                new() { BoundsCenter = new Vector3(-0.3f, 0, 0), BoundsRadius = 0.4f, Error = 0.4f, IndexCount = 3, ChildGroup = 1 },
                new() { BoundsCenter = new Vector3(0.3f, 0, 0), BoundsRadius = 0.4f, Error = 0.01f, IndexCount = 3, ChildGroup = 1 },
                new() { BoundsCenter = new Vector3(-0.3f, 0, 0), BoundsRadius = 0.4f, IndexCount = 6, ChildGroup = -1, GroupIndex = 1 },
                new() { BoundsCenter = new Vector3(0.3f, 0, 0), BoundsRadius = 0.4f, IndexCount = 6, ChildGroup = -1, GroupIndex = 1 }],
            Groups = [new() { BoundsRadius = 1, ClusterCount = 2, ParentCluster = -1 }, new() { BoundsRadius = 1, FirstCluster = 2, ClusterCount = 2, ParentCluster = 1 }],
        };
        using IBuffer clusters = Upload<ClusterData>(device, data.Clusters);
        using IBuffer groups = Upload<ClusterGroup>(device, data.Groups);
        using IBuffer visible = device.CreateBuffer(new BufferDescription { Size = 64, ElementStride = 4, Usage = BufferUsage.Storage | BufferUsage.TransferSource });
        using IShaderProgram program = device.CreateShaderProgram(gpu.Compiler.CompileProgram(Path.Combine(gpu.ShaderDirectory, "ClusterSelection.slang"), [(ShaderStage.Compute, "csMain")]));
        using IComputePipeline pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Name = "ClusterRegression", ShaderProgram = program });
        for (int frame = 0; frame < 12; frame++)
        for (int forced = -1; forced <= 1; forced++)
        {
            Camera camera = new() { Position = new Vector3((frame - 6) * 0.3f, 0, 2 + frame * 3), AspectRatio = 1.7f };
            camera.LookAt(new Vector3(0, 0, -1));
            Matrix4x4 model = Matrix4x4.CreateTranslation(new Vector3(0.2f, 0, 0));
            const float budget = 16f;
            SelectionData selection = new()
            {
                Model = model, Clip = camera.ViewProjection * model, PositionNear = new Vector4(camera.Position, camera.NearPlane),
                ForwardProjection = new Vector4(camera.Forward, ClusterSelection.PixelsPerUnit(camera, new Size2D(127, 73))),
                Settings = new Vector4(forced, 0, 0, 1), Count = (uint)data.ClusterCount, Budget = BitConverter.SingleToUInt32Bits(budget),
            };
            using IBuffer uniform = Upload<SelectionData>(device, [selection], BufferUsage.Uniform);
            using IBuffer args = Upload<DrawIndirectArguments>(device, [default(DrawIndirectArguments)], BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.TransferSource);
            using IDescriptorSet set = program.CreateDescriptorSet(0);
            set.WriteUniformBuffer(0, uniform); set.WriteStorageBuffer(1, clusters); set.WriteStorageBuffer(2, groups); set.WriteStorageBuffer(3, visible); set.WriteStorageBuffer(4, args);
            using ICommandBuffer commands = device.CreateCommandBuffer(); commands.Begin(); commands.BindComputePipeline(pipeline); commands.BindDescriptorSet(set, 0); commands.Dispatch(1); commands.End(); device.Submit(commands); device.WaitIdle();
            DrawIndirectArguments result = ReadBuffer<DrawIndirectArguments>(device, args, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite)[0];
            uint[] selected = ReadBuffer<uint>(device, visible, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite).Take((int)result.InstanceCount).Order().ToArray();
            List<uint> expected = [];
            ClusterSelection.Select(data, camera, new Size2D(127, 73), model, budget, expected, forced);
            Assert.Equal(expected.Order(), selected);
            Assert.Equal(expected.Count == 0 ? 0u : expected.Max(index => data.Clusters[index].IndexCount), result.VertexCount);
        }
        output.WriteLine($"{backend}: 36 GPU cuts match CPU, including shared-child refinement and camera motion.");
    }
}
