using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParticleData
    {
        public Matrix4x4 Model;
        public Vector4 OriginTime, AccelerationLifetime, SizeGravityRateDelta, Color, SizeColorRanges, RotationDuration;
        public uint Offset, Count, First, CurveBase;
        public uint Seed, Padding0, Padding1, Padding2;
    }

    private readonly List<GpuParticleData> _gpuParticleJobs = [];
    private readonly List<(IDescriptorSet Set, uint Count)> _gpuParticleDispatches = [];
    private readonly HashSet<ParticleSystem> _gpuParticleSystems = [];
    private IShaderProgram? _gpuParticleProgram;
    private IComputePipeline? _gpuParticlePipeline;
    private IBuffer?[] _gpuParticleBuffers = [];
    private int _gpuParticleCount;
    private readonly List<Vector4> _gpuParticleCurves = [];
    private IBuffer?[] _gpuParticleCurveBuffers = [];

    private bool SupportsGpuParticles(ParticleSystem system)
    {
        var main = system.Main;
        return main.GpuSimulation && _device?.Features.SupportsCompute == true && _compiler is not null
            && _rhi?.Backend is GraphicsBackend.DirectX12 or GraphicsBackend.Vulkan
            && main.StopAction == ParticleStopAction.None && main.SimulationSpace == ParticleSimulationSpace.Local
            && !main.Prewarm
            && main.RingBufferMode == ParticleRingBufferMode.Disabled
            && main.StartLifetime.Mode == ParticleCurveMode.Constant && main.GravityModifier.Mode == ParticleCurveMode.Constant
            && main.StartColor.Mode != ParticleGradientMode.RandomColor && system.Emission.RateOverTime.Mode == ParticleCurveMode.Constant
            && system.Emission.RateOverDistance.Evaluate(0, 0) == 0f && system.Emission.Bursts.Count == 0
            && !system.Shape.Enabled && system.Shape.RandomizeDirection == 0f && system.Shape.RandomizePosition == 0f && !system.Trails.Enabled && !system.Lights.Enabled && !system.Collision.Enabled
            && !system.Triggers.Enabled && !system.SubEmitters.Enabled
            && (!system.ForceOverLifetime.Enabled || (!system.ForceOverLifetime.Randomize
                && system.ForceOverLifetime.X.Mode == ParticleCurveMode.Constant
                && system.ForceOverLifetime.Y.Mode == ParticleCurveMode.Constant
                && system.ForceOverLifetime.Z.Mode == ParticleCurveMode.Constant))
            && system.ColorOverLifetime.Color.Mode != ParticleGradientMode.RandomColor
            && system.ColorBySpeed.Color.Mode != ParticleGradientMode.RandomColor
            && !system.VelocityOverLifetime.Enabled && !system.LimitVelocityOverLifetime.Enabled
            && !system.InheritVelocity.Enabled && !system.LifetimeByEmitterSpeed.Enabled
            && !system.ExternalForces.Enabled && !system.Noise.Enabled && !system.Renderer.CastShadows
            && system.Renderer.SortMode == ParticleSortMode.None && system.Renderer.RenderMode != ParticleRenderMode.Mesh
            && system.Runtime.Count == 0 && system.Runtime.PendingSpawns.Count == 0;
    }

    private void QueueGpuParticles(ParticleSystem system, in ParticleUpdateContext context)
    {
        var main = system.Main;
        var runtime = system.Runtime;
        runtime.GpuCount = 0;
        if (!system.IsActiveInHierarchy || !runtime.Playing || (!context.Visible && main.CullingMode == ParticleCullingMode.Pause))
            return;
        float rawDelta = main.DeltaTime == ParticleDeltaTime.Scaled ? context.DeltaTime : context.UnscaledDeltaTime;
        float delta = runtime.Paused ? 0f : Math.Clamp(rawDelta * main.SimulationSpeed, 0f, 0.25f);
        if (runtime.DelayRemaining > 0f)
        {
            float delay = Math.Min(runtime.DelayRemaining, delta);
            runtime.DelayRemaining -= delay;
            delta -= delay;
            if (runtime.DelayRemaining > 0f)
                return;
        }
        runtime.Age += delta;
        float rate = Math.Clamp(system.Emission.RateOverTime.Evaluate(0, 0), 0f, 100000f);
        float lifetime = Math.Max(0f, main.StartLifetime.Evaluate(0, 0));
        float latest = main.Looping ? runtime.Age : Math.Clamp(runtime.Age, 0f, Math.Max(0f, main.Duration));
        int end = (int)Math.Min(int.MaxValue - 1, Math.Floor((double)rate * latest));
        int first = (int)Math.Clamp(Math.Floor((double)rate * (runtime.Age - lifetime)), 0, end);
        first = Math.Max(first, end - Math.Clamp(main.MaxParticles, 0, 100000));
        int count = end - first;
        runtime.Emitting = main.Looping || runtime.Age < main.Duration;
        runtime.GpuCount = system.Emission.Enabled ? count : 0;
        if (count <= 0 || !system.Emission.Enabled || system.Renderer.RenderMode == ParticleRenderMode.None)
            return;
        ResolvedMaterial? material = system.Renderer.Material.IsEmpty ? null : MaterialResolver?.Invoke(system.Renderer.Material);
        ITexture? albedo = ResolveAlbedo(material);
        if (albedo is null)
            return;
        Vector3 tint = material?.Properties.AlbedoColor ?? Vector3.One;
        Matrix4x4 matrix = system.Transform.GetInterpolatedWorldMatrix(context.InterpolationAlpha);
        Vector3 acceleration = Vector3.TransformDirection(new Vector3(0, -9.81f * main.GravityModifier.Evaluate(0, 0), 0), matrix.Invert());
        if (system.ForceOverLifetime.Enabled)
        {
            var force = system.ForceOverLifetime;
            Vector3 value = new(force.X.Constant, force.Y.Constant, force.Z.Constant);
            acceleration += force.Space == ParticleSimulationSpace.World ? Vector3.TransformDirection(value, matrix.Invert()) : value;
        }
        uint curveBase = (uint)_gpuParticleCurves.Count;
        ParticleGpuCurves.Append(system, _gpuParticleCurves);
        _gpuParticleJobs.Add(new GpuParticleData
        {
            Model = matrix,
            OriginTime = new Vector4(0, 0, 0, runtime.Age),
            AccelerationLifetime = new Vector4(acceleration, lifetime),
            SizeGravityRateDelta = new Vector4(Math.Max(0f, main.StartSize.Evaluate(0, 0)), -9.81f * main.GravityModifier.Evaluate(0, 0), rate, delta),
            Color = new Vector4(tint, material?.Properties.Opacity ?? 1f),
            SizeColorRanges = new Vector4(system.SizeBySpeed.SpeedRange.X, system.SizeBySpeed.SpeedRange.Y, system.ColorBySpeed.SpeedRange.X, system.ColorBySpeed.SpeedRange.Y),
            RotationDuration = new Vector4(system.RotationBySpeed.SpeedRange.X, system.RotationBySpeed.SpeedRange.Y, Math.Max(main.Duration, 0.001f), main.Looping ? 1 : 0),
            CurveBase = curveBase, Seed = runtime.RandomState,
            Offset = (uint)_gpuParticleCount, Count = (uint)count, First = (uint)(first + 1),
        });
        ParticleDraw draw = new()
        {
            System = system, InstanceOffset = _gpuParticleCount, InstanceCount = count, Gpu = true,
            Albedo = albedo, TrailAlbedo = albedo, Push = BuildPush(system, (uint)_gpuParticleCount),
        };
        _gpuParticleCount += count;
        ParticleCount += count;
        _sceneParticleDraws.Add(draw);
        if (_editorMode) _gameParticleDraws.Add(draw);
    }

    private void PrepareGpuParticles()
    {
        _gpuParticleDispatches.Clear();
        if (_gpuParticleJobs.Count == 0)
            return;
        if (_gpuParticlePipeline is null)
        {
            _gpuParticleProgram = _device!.CreateShaderProgram(_compiler!.CompileProgram(
                Path.Combine(_shaderDirectory, "ParticleSimulation.slang"), [(ShaderStage.Compute, "csMain")]));
            _gpuParticlePipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "ParticleSimulation", ShaderProgram = _gpuParticleProgram,
            });
            _gpuParticleBuffers = new IBuffer?[_frameSets.Length];
            _gpuParticleCurveBuffers = new IBuffer?[_frameSets.Length];
        }
        ulong bytes = (ulong)_gpuParticleCount * (uint)ParticleInstance.SizeInBytes;
        IBuffer? buffer = _gpuParticleBuffers[_activeFrameSlot];
        if (buffer is null || buffer.Size < bytes)
        {
            IBuffer replacement = _device!.CreateBuffer(new BufferDescription
            {
                Size = bytes, Usage = BufferUsage.Storage, Memory = MemoryUsage.GpuOnly, ElementStride = (uint)ParticleInstance.SizeInBytes,
            });
            buffer?.Dispose();
            _gpuParticleBuffers[_activeFrameSlot] = buffer = replacement;
        }
        ulong curveBytes = (ulong)_gpuParticleCurves.Count * 16;
        IBuffer? curves = _gpuParticleCurveBuffers[_activeFrameSlot];
        if (curves is null || curves.Size < curveBytes)
        {
            curves?.Dispose();
            _gpuParticleCurveBuffers[_activeFrameSlot] = curves = _device!.CreateBuffer(new BufferDescription
            {
                Size = curveBytes, Usage = BufferUsage.Storage | BufferUsage.TransferDestination, ElementStride = 16, Memory = MemoryUsage.GpuOnly,
            });
        }
        _device!.UploadBufferData(curves, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_gpuParticleCurves)));
        foreach (GpuParticleData job in _gpuParticleJobs)
        {
            FrameAllocation uniform = _uniformRing!.Allocate(Marshal.SizeOf<GpuParticleData>());
            _uniformRing.Write(uniform, StructuredSpan(in job));
            IDescriptorSet set = _gpuParticleProgram!.CreateDescriptorSet(0);
            set.WriteUniformBuffer(0, _uniformRing.Buffer, uniform.Offset, (ulong)Marshal.SizeOf<GpuParticleData>());
            set.WriteStorageBuffer(1, buffer);
            set.WriteStorageBuffer(2, curves);
            _frameSets[_activeFrameSlot].Add(set);
            _gpuParticleDispatches.Add((set, job.Count));
        }
    }

    private void ExecuteGpuParticles(ICommandBuffer commands)
    {
        if (_gpuParticleDispatches.Count == 0)
            return;
        IBuffer buffer = _gpuParticleBuffers[_activeFrameSlot]!;
        commands.BufferBarrier(buffer, buffer.Size, PipelineStages.VertexShader, ResourceAccess.ShaderRead,
            PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        IBuffer curves = _gpuParticleCurveBuffers[_activeFrameSlot]!;
        commands.BufferBarrier(curves, curves.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite, PipelineStages.ComputeShader, ResourceAccess.ShaderRead);
        commands.BindComputePipeline(_gpuParticlePipeline!);
        foreach ((IDescriptorSet set, uint count) in _gpuParticleDispatches)
        {
            commands.BindDescriptorSet(set, 0);
            commands.Dispatch((count + 63) / 64);
        }
        commands.BufferBarrier(buffer, buffer.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite,
            PipelineStages.VertexShader, ResourceAccess.ShaderRead);
    }

    private IBuffer? ParticleInstancesFor(in ParticleDraw draw) => draw.Gpu ? _gpuParticleBuffers[_activeFrameSlot] : _particleInstanceBuffer;

    private void DisposeGpuParticles()
    {
        foreach (IBuffer? buffer in _gpuParticleBuffers) buffer?.Dispose();
        _gpuParticleBuffers = [];
        foreach (IBuffer? buffer in _gpuParticleCurveBuffers) buffer?.Dispose();
        _gpuParticleCurveBuffers = [];
        _gpuParticlePipeline?.Dispose();
        _gpuParticleProgram?.Dispose();
        _gpuParticlePipeline = null;
        _gpuParticleProgram = null;
    }
}
