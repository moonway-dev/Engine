using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public readonly record struct ParticleSweepHit(Vector3 Position, Vector3 Normal, float Distance);

public enum ParticleTriggerShapeKind
{
    Box,
    Sphere,
    Capsule,
}

public readonly record struct ParticleTriggerShape(
    ParticleTriggerShapeKind Kind,
    Vector3 Center,
    Vector3 Size,
    float Radius,
    float Height,
    Quaternion Rotation,
    int Layer = 0);

internal struct ParticleSpawnRequest
{
    public Vector3 Position;
    public Vector3 Velocity;
    public Vector3 Size;
    public Vector3 Rotation;
    public Color Color;
    public float Lifetime;
    public float Random;
}

internal sealed class ParticleRuntime
{
    public bool Playing;
    public bool Paused;
    public bool Emitting;
    public bool StopHandled;
    public bool DestroyRequested;
    public bool Prewarmed;
    public bool HasEmitterPosition;
    public float Age;
    public float DelayRemaining;
    public float EmissionAccumulator;
    public float DistanceAccumulator;
    public Vector3 LastEmitterPosition;
    public Vector3 LastEmitterWorldPosition;
    public int BurstCycle = -1;
    public uint RandomState = 1u;
    public int Count;
    public int GpuCount;
    public int Capacity;
    public int TrailStride = 16;
    public int TotalEmitted;

    public Vector3[] Position = [];
    public Vector3[] Velocity = [];
    public Vector3[] StartSize = [];
    public float[] SizeScale = [];
    public Vector3[] Rotation = [];
    public float[] AgeSeconds = [];
    public float[] Lifetime = [];
    public float[] Random = [];
    public Color[] Color = [];
    public Vector4[] Custom0 = [];
    public Vector4[] Custom1 = [];
    public byte[] MeshIndex = [];

    public Vector3[] WorldPosition = [];
    public Vector3[] PreviousWorldPosition = [];
    public Vector3[] WorldVelocity = [];
    public Vector3[] WorldSize = [];
    public Vector3[] WorldRotation = [];
    public Vector4[] UvRect = [];
    public Color[] WorldColor = [];

    public Vector3[] TrailPosition = [];
    public float[] TrailTime = [];
    public int[] TrailHead = [];
    public int[] TrailCount = [];
    public uint[] TriggerInsideMask = [];

    public readonly List<ParticleSpawnRequest> PendingSpawns = [];

    public void Reset(ParticleSystem system)
    {
        Playing = system.Main.PlayOnAwake;
        Paused = false;
        Emitting = Playing;
        StopHandled = false;
        DestroyRequested = false;
        Prewarmed = false;
        Age = 0f;
        DelayRemaining = MathF.Max(system.Main.StartDelay.Evaluate(0f, 0.5f), 0f);
        EmissionAccumulator = 0f;
        DistanceAccumulator = 0f;
        BurstCycle = -1;
        HasEmitterPosition = false;
        Count = 0;
        GpuCount = 0;
        TotalEmitted = 0;
        PendingSpawns.Clear();
        RandomState = system.Main.AutoRandomSeed ? (uint)(Environment.TickCount * 2654435761u) | 1u : system.Main.RandomSeed | 1u;
    }

    public void Clear()
    {
        Count = 0;
        GpuCount = 0;
        PendingSpawns.Clear();
        Age = 0f;
        DelayRemaining = 0f;
        EmissionAccumulator = 0f;
        DistanceAccumulator = 0f;
        BurstCycle = -1;
        TotalEmitted = 0;
        StopHandled = false;
        HasEmitterPosition = false;
    }

    public void EnsureCapacity(int capacity, int trailStride)
    {
        capacity = Math.Clamp(capacity, 1, 10000);
        trailStride = Math.Clamp(trailStride, 2, 64);
        bool growth = capacity > Capacity;
        bool trailChanged = trailStride != TrailStride;
        if (!growth && !trailChanged)
            return;
        int newCapacity = Math.Max(capacity, Capacity);
        Position = Resize(Position, newCapacity);
        Velocity = Resize(Velocity, newCapacity);
        StartSize = Resize(StartSize, newCapacity);
        SizeScale = Resize(SizeScale, newCapacity);
        Rotation = Resize(Rotation, newCapacity);
        AgeSeconds = Resize(AgeSeconds, newCapacity);
        Lifetime = Resize(Lifetime, newCapacity);
        Random = Resize(Random, newCapacity);
        Color = Resize(Color, newCapacity);
        Custom0 = Resize(Custom0, newCapacity);
        Custom1 = Resize(Custom1, newCapacity);
        MeshIndex = Resize(MeshIndex, newCapacity);
        WorldPosition = Resize(WorldPosition, newCapacity);
        PreviousWorldPosition = Resize(PreviousWorldPosition, newCapacity);
        WorldVelocity = Resize(WorldVelocity, newCapacity);
        WorldSize = Resize(WorldSize, newCapacity);
        WorldRotation = Resize(WorldRotation, newCapacity);
        UvRect = Resize(UvRect, newCapacity);
        WorldColor = Resize(WorldColor, newCapacity);
        TrailHead = Resize(TrailHead, newCapacity);
        TrailCount = Resize(TrailCount, newCapacity);
        TriggerInsideMask = Resize(TriggerInsideMask, newCapacity);
        Capacity = newCapacity;
        if (trailChanged || TrailPosition.Length < Capacity * trailStride)
        {
            TrailStride = trailStride;
            TrailPosition = new Vector3[Capacity * trailStride];
            TrailTime = new float[Capacity * trailStride];
        }
    }

    private static T[] Resize<T>(T[] source, int capacity)
    {
        if (source.Length >= capacity)
            return source;
        T[] result = new T[capacity];
        Array.Copy(source, result, source.Length);
        return result;
    }

    public void KillAt(int index)
    {
        int last = Count - 1;
        if (index != last)
        {
            Position[index] = Position[last];
            Velocity[index] = Velocity[last];
            StartSize[index] = StartSize[last];
            SizeScale[index] = SizeScale[last];
            Rotation[index] = Rotation[last];
            AgeSeconds[index] = AgeSeconds[last];
            Lifetime[index] = Lifetime[last];
            Random[index] = Random[last];
            Color[index] = Color[last];
            Custom0[index] = Custom0[last];
            Custom1[index] = Custom1[last];
            MeshIndex[index] = MeshIndex[last];
            TriggerInsideMask[index] = TriggerInsideMask[last];
            TrailHead[index] = TrailHead[last];
            TrailCount[index] = TrailCount[last];
            int stride = TrailStride;
            Array.Copy(TrailPosition, last * stride, TrailPosition, index * stride, stride);
            Array.Copy(TrailTime, last * stride, TrailTime, index * stride, stride);
        }
        Count = last;
    }

    public void ClearTrail(int index)
    {
        TrailHead[index] = 0;
        TrailCount[index] = 0;
    }

    public void AddTrailVertex(int index, Vector3 position, float time)
    {
        int stride = TrailStride;
        int head = TrailHead[index];
        int baseIndex = index * stride;
        TrailPosition[baseIndex + head] = position;
        TrailTime[baseIndex + head] = time;
        TrailHead[index] = (head + 1) % stride;
        if (TrailCount[index] < stride)
            TrailCount[index]++;
    }

    public Vector3 GetTrailVertex(int index, int fromNewest)
    {
        int stride = TrailStride;
        int head = TrailHead[index];
        int slot = ((head - 1 - fromNewest) % stride + stride) % stride;
        return TrailPosition[index * stride + slot];
    }

    public void PruneTrail(int index, float minimumTime)
    {
        int stride = TrailStride;
        int count = TrailCount[index];
        while (count > 0)
        {
            int head = TrailHead[index];
            int oldestSlot = ((head - count) % stride + stride) % stride;
            if (TrailTime[index * stride + oldestSlot] >= minimumTime)
                break;
            count--;
        }
        TrailCount[index] = count;
    }
}

public readonly record struct ParticleUpdateContext(
    float DeltaTime,
    float UnscaledDeltaTime,
    float InterpolationAlpha,
    Vector3 CameraPosition,
    bool Visible,
    Func<Vector3, Vector3, float, float, int, bool, ParticleSweepHit?>? Sweep,
    Func<GameObject, ParticleTriggerShape?>? TriggerResolver,
    Func<string, Mesh?>? MeshResolver = null);

public static class ParticleSimulation
{
    private const float Gravity = 9.81f;

    public static void Rewind(ParticleSystem system)
    {
        ParticleRuntime runtime = system.Runtime;
        runtime.Clear();
        runtime.Playing = true;
        runtime.Paused = false;
        runtime.Emitting = true;
        runtime.Prewarmed = false;
        runtime.StopHandled = false;
        runtime.DestroyRequested = false;
        runtime.DelayRemaining = MathF.Max(system.Main.StartDelay.Evaluate(0f, 0.5f), 0f);
        runtime.RandomState = system.Main.AutoRandomSeed ? (uint)(Environment.TickCount * 2654435761u) | 1u : system.Main.RandomSeed | 1u;
    }

    public static void ClearParticles(ParticleSystem system) => system.Runtime.Clear();

    public static void EmitManually(ParticleSystem system, int count)
    {
        for (int index = 0; index < count; index++)
            system.Runtime.PendingSpawns.Add(new ParticleSpawnRequest { Lifetime = -1f, Random = -1f });
    }

    public static void Update(ParticleSystem system, in ParticleUpdateContext context)
    {
        if (!system.IsActiveInHierarchy)
        {
            system.Runtime.Clear();
            return;
        }
        ParticleMainModule main = system.Main;
        ParticleRuntime runtime = system.Runtime;
        runtime.EnsureCapacity(Math.Clamp(main.MaxParticles, 1, 10000), system.Trails.MaxVertices);
        float rawDelta = main.DeltaTime == ParticleDeltaTime.Scaled ? context.DeltaTime : context.UnscaledDeltaTime;
        float delta = rawDelta * MathF.Max(main.SimulationSpeed, 0f);
        if (!runtime.Playing)
            return;
        if (runtime.Paused)
        {
            WriteRenderData(system, context.InterpolationAlpha);
            return;
        }
        if (!ShouldSimulate(system, context))
            return;

        Matrix4x4 emitter = system.Owner.Transform.GetInterpolatedWorldMatrix(context.InterpolationAlpha);
        Matrix4x4 simulation = SimulationMatrix(system, emitter);
        if (main.Looping && main.Prewarm && !runtime.Prewarmed)
        {
            runtime.Prewarmed = true;
            float step = 1f / 30f;
            int steps = Math.Clamp((int)(MathF.Max(main.Duration, 0f) / step), 0, 600);
            for (int index = 0; index < steps; index++)
                Step(system, context, emitter, simulation, step);
        }
        Step(system, context, emitter, simulation, delta);
        WriteRenderData(system, context.InterpolationAlpha);

        if (!runtime.Emitting && runtime.Count == 0 && !runtime.StopHandled)
        {
            runtime.StopHandled = true;
            system.RaiseStopped();
            if (main.StopAction == ParticleStopAction.Disable)
                system.Enabled = false;
            else if (main.StopAction == ParticleStopAction.Destroy)
                runtime.DestroyRequested = true;
        }
    }

    private static bool ShouldSimulate(ParticleSystem system, in ParticleUpdateContext context)
    {
        if (system.Main.CullingMode == ParticleCullingMode.AlwaysSimulate)
            return true;
        if (context.Visible)
            return true;
        return system.Main.CullingMode == ParticleCullingMode.Automatic && !system.Main.Looping;
    }

    public static Matrix4x4 GetSimulationMatrix(ParticleSystem system) =>
        SimulationMatrix(system, system.Owner.Transform.GetInterpolatedWorldMatrix(1f));

    private static Matrix4x4 SimulationMatrix(ParticleSystem system, Matrix4x4 emitter)
    {
        if (system.Main.SimulationSpace == ParticleSimulationSpace.World)
            return Matrix4x4.Identity;
        if (system.Main.SimulationSpace == ParticleSimulationSpace.Custom)
        {
            GameObject? custom = system.Main.CustomSimulationSpace.Resolve(system.Scene);
            if (custom is not null)
                return custom.Transform.WorldMatrix;
        }
        return emitter;
    }

    private static void Step(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 emitter,
        Matrix4x4 simulation,
        float delta)
    {
        ParticleMainModule main = system.Main;
        ParticleRuntime runtime = system.Runtime;
        if (delta <= 0f)
            return;

        Matrix4x4 simulationInverse = simulation.Invert();
        Matrix4x4 localToSimulation = emitter * simulationInverse;
        Vector3 emitterSimulationPosition = Vector3.TransformPoint(emitter.Translation, simulationInverse);
        Vector3 emitterWorldPosition = emitter.Translation;
        Vector3 emitterWorldVelocity = Vector3.Zero;
        if (runtime.HasEmitterPosition && context.DeltaTime > 1e-6f)
            emitterWorldVelocity = (emitterWorldPosition - runtime.LastEmitterWorldPosition) / context.DeltaTime;

        ProcessPendingSpawns(system, context, simulation, simulationInverse, localToSimulation, emitterSimulationPosition);

        if (runtime.DelayRemaining > 0f)
        {
            runtime.DelayRemaining -= delta;
            if (runtime.DelayRemaining > 0f)
            {
                UpdateParticles(system, context, emitter, simulation, simulationInverse, localToSimulation, emitterSimulationPosition, emitterWorldVelocity, delta);
                return;
            }
            delta += runtime.DelayRemaining;
            runtime.DelayRemaining = 0f;
        }

        float previousAge = runtime.Age;
        runtime.Age += delta;
        float duration = MathF.Max(main.Duration, 0.001f);
        bool wrapped = false;
        if (main.Looping)
        {
            if (runtime.Age >= duration)
            {
                wrapped = true;
                runtime.Age %= duration;
                runtime.BurstCycle++;
            }
        }
        else if (runtime.Age >= duration)
        {
            runtime.Emitting = false;
        }

        float previousCycle = previousAge % duration;
        float currentCycle = runtime.Age;
        if (wrapped)
            currentCycle = runtime.Age % duration;
        bool includeStart = previousAge <= 0f;

        if (runtime.Emitting && system.Emission.Enabled)
        {
            EmitRate(system, context, simulation, simulationInverse, localToSimulation, emitterSimulationPosition, emitterWorldVelocity, delta, currentCycle);
            EmitBursts(system, context, simulation, simulationInverse, localToSimulation, emitterSimulationPosition, emitterWorldVelocity, previousCycle, currentCycle, duration, wrapped, includeStart);
        }

        UpdateParticles(system, context, emitter, simulation, simulationInverse, localToSimulation, emitterSimulationPosition, emitterWorldVelocity, delta);
        runtime.LastEmitterWorldPosition = emitterWorldPosition;
        runtime.LastEmitterPosition = emitterSimulationPosition;
        runtime.HasEmitterPosition = true;
    }

    private static void ProcessPendingSpawns(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        Matrix4x4 localToSimulation,
        Vector3 emitterPosition)
    {
        ParticleRuntime runtime = system.Runtime;
        if (runtime.PendingSpawns.Count == 0)
            return;
        foreach (ParticleSpawnRequest request in runtime.PendingSpawns)
        {
            if (request.Lifetime > 0f)
                SpawnInherited(system, request, simulationInverse);
            else
                Spawn(system, context, simulation, simulationInverse, localToSimulation, emitterPosition, null);
        }
        runtime.PendingSpawns.Clear();
    }

    private static void EmitRate(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        Matrix4x4 localToSimulation,
        Vector3 emitterPosition,
        Vector3 emitterWorldVelocity,
        float delta,
        float cycleTime)
    {
        ParticleEmissionModule emission = system.Emission;
        ParticleRuntime runtime = system.Runtime;
        float normalized = cycleTime / MathF.Max(system.Main.Duration, 0.001f);
        float rate = MathF.Max(emission.RateOverTime.Evaluate(normalized, 0.5f), 0f);
        runtime.EmissionAccumulator += rate * delta;
        int count = (int)runtime.EmissionAccumulator;
        if (count > 0)
        {
            runtime.EmissionAccumulator -= count;
            for (int index = 0; index < count; index++)
                Spawn(system, context, simulation, simulationInverse, localToSimulation, emitterPosition, null, emitterWorldVelocity);
        }

        float distanceRate = MathF.Max(emission.RateOverDistance.Evaluate(normalized, 0.5f), 0f);
        if (distanceRate > 0f && runtime.HasEmitterPosition)
        {
            float moved = Vector3.Distance(emitterPosition, runtime.LastEmitterPosition);
            runtime.DistanceAccumulator += moved * distanceRate;
            int distanceCount = (int)runtime.DistanceAccumulator;
            if (distanceCount > 0)
            {
                runtime.DistanceAccumulator -= distanceCount;
                for (int index = 0; index < distanceCount; index++)
                    Spawn(system, context, simulation, simulationInverse, localToSimulation, emitterPosition, null, emitterWorldVelocity);
            }
        }
    }

    private static void EmitBursts(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        Matrix4x4 localToSimulation,
        Vector3 emitterPosition,
        Vector3 emitterWorldVelocity,
        float cycleStart,
        float cycleEnd,
        float duration,
        bool wrapped,
        bool includeStart)
    {
        ParticleEmissionModule emission = system.Emission;
        if (emission.Bursts.Count == 0)
            return;
        ParticleRuntime runtime = system.Runtime;
        float normalized = cycleEnd / duration;
        foreach (ParticleBurst burst in emission.Bursts)
        {
            int cycles = Math.Max(burst.Cycles, 1);
            float interval = MathF.Max(burst.RepeatInterval, 0f);
            for (int index = 0; index < cycles; index++)
            {
                float time = burst.Time + index * interval;
                bool crossed = wrapped
                    ? (time > cycleStart && time <= duration) || (time >= 0f && time <= cycleEnd)
                    : includeStart ? time >= 0f && time <= cycleEnd : time > cycleStart && time <= cycleEnd;
                if (!crossed)
                    continue;
                float probability = RandomFloat(ref runtime.RandomState);
                if (probability > Math.Clamp(burst.Probability, 0f, 1f))
                    continue;
                int count = (int)MathF.Round(MathF.Max(burst.Count.Evaluate(normalized, RandomFloat(ref runtime.RandomState)), 0f));
                for (int emit = 0; emit < count; emit++)
                    Spawn(system, context, simulation, simulationInverse, localToSimulation, emitterPosition, null, emitterWorldVelocity);
            }
        }
    }

    private static void Spawn(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        Matrix4x4 localToSimulation,
        Vector3 emitterPosition,
        ParticleSpawnRequest? inherited,
        Vector3 emitterWorldVelocity = default)
    {
        ParticleRuntime runtime = system.Runtime;
        int maximum = Math.Clamp(system.Main.MaxParticles, 1, 10000);
        if (runtime.Count >= maximum)
        {
            if (system.Main.RingBufferMode == ParticleRingBufferMode.Disabled)
                return;
            runtime.KillAt(0);
        }
        int index = runtime.Count;
        if (index >= runtime.Capacity)
            return;

        uint state = runtime.RandomState;
        float random = RandomFloat(ref state);
        runtime.RandomState = state;
        float random2 = RandomFloat(ref runtime.RandomState);
        float random3 = RandomFloat(ref runtime.RandomState);

        Vector3 position;
        Vector3 velocity;
        if (inherited is { } request)
        {
            position = Vector3.TransformPoint(request.Position, simulationInverse);
            velocity = Vector3.TransformDirection(request.Velocity, simulationInverse);
            runtime.Lifetime[index] = MathF.Max(request.Lifetime, 0.01f);
            runtime.StartSize[index] = request.Size;
            runtime.Rotation[index] = request.Rotation;
            runtime.Color[index] = request.Color;
            runtime.Random[index] = request.Random;
        }
        else
        {
            ParticleShapeModule shape = system.Shape;
            SampleShape(system, context, shape, random, random2, random3, out Vector3 shapePosition, out Vector3 shapeDirection);
            Matrix4x4 shapeMatrix = Matrix4x4.CreateTRS(shape.Position, Quaternion.FromYawPitchRoll(
                shape.Rotation.Y * MathUtil.DegToRad,
                shape.Rotation.X * MathUtil.DegToRad,
                shape.Rotation.Z * MathUtil.DegToRad), shape.Scale);
            Vector3 localPosition = shape.Enabled ? Vector3.TransformPoint(shapePosition, shapeMatrix) : Vector3.Zero;
            Vector3 localDirection = shape.Enabled ? Vector3.TransformDirection(shapeDirection, shapeMatrix).Normalized : Vector3.Up;

            if (shape.RandomizeDirection > 0f)
                localDirection = Vector3.Lerp(localDirection, RandomUnitVector(ref runtime.RandomState), Math.Clamp(shape.RandomizeDirection, 0f, 1f)).Normalized;
            if (shape.SpherizeDirection > 0f && localPosition.LengthSquared > 1e-8f)
                localDirection = Vector3.Lerp(localDirection, localPosition.Normalized, Math.Clamp(shape.SpherizeDirection, 0f, 1f)).Normalized;
            if (shape.RandomizePosition > 0f)
                localPosition += RandomUnitVector(ref runtime.RandomState) * (shape.RandomizePosition * random2);

            position = Vector3.TransformPoint(localPosition, localToSimulation);
            velocity = Vector3.TransformDirection(localDirection, localToSimulation).Normalized;

            float speed = system.Main.StartSpeed.Evaluate(0f, random);
            velocity *= speed;
            runtime.Lifetime[index] = MathF.Max(system.Main.StartLifetime.Evaluate(0f, random2), 0.01f);
            runtime.StartSize[index] = EvaluateStartSize(system.Main, random3);
            runtime.Rotation[index] = EvaluateStartRotation(system.Main, random);
            if (random < system.Main.FlipRotation)
                runtime.Rotation[index] = new Vector3(runtime.Rotation[index].X, runtime.Rotation[index].Y, -runtime.Rotation[index].Z);
            runtime.Color[index] = system.Main.StartColor.Evaluate(0f, random2);
            runtime.Random[index] = random;

            if (shape.AlignToDirection > 0f)
            {
                float angle = MathF.Atan2(velocity.Y, velocity.X);
                runtime.Rotation[index] = new Vector3(
                    runtime.Rotation[index].X,
                    runtime.Rotation[index].Y,
                    MathUtil.Lerp(runtime.Rotation[index].Z, angle, Math.Clamp(shape.AlignToDirection, 0f, 1f)));
            }

            if (system.InheritVelocity.Enabled)
            {
                float influence = system.InheritVelocity.Multiplier.Evaluate(0f, random);
                Vector3 inheritedVelocity = Vector3.TransformDirection(emitterWorldVelocity, simulationInverse);
                velocity += inheritedVelocity * influence;
            }
        }

        runtime.Position[index] = position;
        runtime.Velocity[index] = velocity;
        runtime.WorldPosition[index] = Vector3.TransformPoint(position, simulation);
        runtime.PreviousWorldPosition[index] = runtime.WorldPosition[index];
        runtime.SizeScale[index] = 1f;
        runtime.AgeSeconds[index] = 0f;
        runtime.Custom0[index] = EvaluateCustomData(system.CustomData, 0, 0f, random);
        runtime.Custom1[index] = EvaluateCustomData(system.CustomData, 1, 0f, random2);
        runtime.MeshIndex[index] = ChooseMesh(system.Renderer, random3);
        runtime.ClearTrail(index);
        if (system.Trails.Enabled && random2 <= system.Trails.Ratio)
            runtime.AddTrailVertex(index, system.Trails.WorldSpace ? Vector3.TransformPoint(position, simulation) : position, 0f);
        runtime.TriggerInsideMask[index] = 0u;
        runtime.Count++;
        runtime.TotalEmitted++;

        EmitSubEmitters(system, ParticleSubEmitterCondition.Birth, index, simulationInverse, random);
    }

    private static void SpawnInherited(ParticleSystem system, in ParticleSpawnRequest request, Matrix4x4 simulationInverse)
    {
        ParticleRuntime runtime = system.Runtime;
        int maximum = Math.Clamp(system.Main.MaxParticles, 1, 10000);
        if (runtime.Count >= maximum || runtime.Count >= runtime.Capacity)
            return;
        int index = runtime.Count;
        runtime.Position[index] = Vector3.TransformPoint(request.Position, simulationInverse);
        runtime.WorldPosition[index] = request.Position;
        runtime.PreviousWorldPosition[index] = request.Position;
        runtime.Velocity[index] = Vector3.TransformDirection(request.Velocity, simulationInverse);
        runtime.StartSize[index] = request.Size;
        runtime.SizeScale[index] = 1f;
        runtime.Rotation[index] = request.Rotation;
        runtime.Color[index] = request.Color;
        runtime.Lifetime[index] = MathF.Max(request.Lifetime, 0.01f);
        runtime.Random[index] = request.Random;
        runtime.AgeSeconds[index] = 0f;
        runtime.Custom0[index] = Vector4.Zero;
        runtime.Custom1[index] = Vector4.Zero;
        runtime.MeshIndex[index] = 0;
        runtime.ClearTrail(index);
        runtime.TriggerInsideMask[index] = 0u;
        runtime.Count++;
        runtime.TotalEmitted++;
        _ = simulationInverse;
    }

    private static byte ChooseMesh(ParticleRendererModule renderer, float random)
    {
        int count = renderer.Meshes.Count;
        if (count == 0)
            return 0;
        float total = 0f;
        for (int index = 0; index < count; index++)
            total += MathF.Max(renderer.Meshes[index].Weight, 0.0001f);
        float pick = random * total;
        for (int index = 0; index < count; index++)
        {
            pick -= MathF.Max(renderer.Meshes[index].Weight, 0.0001f);
            if (pick <= 0f)
                return (byte)index;
        }
        return (byte)(count - 1);
    }

    private static Vector3 EvaluateStartSize(ParticleMainModule main, float random)
    {
        if (!main.StartSize3D)
        {
            float size = main.StartSize.Evaluate(0f, random);
            return new Vector3(size, size, size);
        }
        return new Vector3(
            main.StartSizeX.Evaluate(0f, random),
            main.StartSizeY.Evaluate(0f, random),
            main.StartSizeZ.Evaluate(0f, random));
    }

    private static Vector3 EvaluateStartRotation(ParticleMainModule main, float random)
    {
        if (!main.StartRotation3D)
            return new Vector3(0f, 0f, main.StartRotation.Evaluate(0f, random));
        return new Vector3(
            main.StartRotationX.Evaluate(0f, random),
            main.StartRotationY.Evaluate(0f, random),
            main.StartRotationZ.Evaluate(0f, random));
    }

    private static Vector4 EvaluateCustomData(ParticleCustomDataModule module, int channel, float time, float random)
    {
        if (!module.Enabled || module.Channels.Count <= channel)
            return Vector4.Zero;
        ParticleCustomDataChannel data = module.Channels[channel];
        return new Vector4(
            data.X.Evaluate(time, random),
            data.Y.Evaluate(time, random),
            data.Z.Evaluate(time, random),
            data.W.Evaluate(time, random));
    }

    private static void SampleShape(
        ParticleSystem system,
        in ParticleUpdateContext context,
        ParticleShapeModule shape,
        float random,
        float random2,
        float random3,
        out Vector3 position,
        out Vector3 direction)
    {
        float arc = Math.Clamp(shape.Arc, 0f, 360f) * MathUtil.DegToRad;
        float angle = random * MathUtil.TwoPi;
        if (arc < MathUtil.TwoPi - 1e-4f)
            angle = (random - 0.5f) * arc;
        float sequence = SequenceFraction(system.Runtime, shape.Mode);
        if (sequence >= 0f)
            angle = sequence * arc;
        if (shape.Spread > 0f)
        {
            float step = MathF.Max(arc * Math.Clamp(shape.Spread, 0f, 1f), 1e-4f);
            angle = MathF.Round(angle / step) * step;
        }
        switch (shape.Shape)
        {
            case ParticleShapeType.Sphere:
            case ParticleShapeType.Hemisphere:
            {
                Vector3 unit = sequence >= 0f
                    ? SequenceUnitVector(angle, random2, shape.Shape == ParticleShapeType.Hemisphere)
                    : RandomUnitVector(random, random2, random3);
                if (shape.Shape == ParticleShapeType.Hemisphere && unit.Y < 0f)
                    unit = new Vector3(unit.X, -unit.Y, unit.Z);
                float thickness = 1f - Math.Clamp(shape.RadiusThickness, 0f, 1f);
                float radius = shape.Radius * MathUtil.Lerp(thickness, 1f, MathF.Sqrt(random3));
                position = unit * radius;
                direction = unit;
                break;
            }
            case ParticleShapeType.Donut:
            {
                float tubeAngle = random2 * MathUtil.TwoPi;
                Vector3 ring = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
                Vector3 tube = new(MathF.Cos(tubeAngle) * MathF.Cos(angle), MathF.Sin(tubeAngle), MathF.Cos(tubeAngle) * MathF.Sin(angle));
                position = ring * shape.Radius + tube * (shape.DonutRadius * shape.Radius);
                direction = ring;
                break;
            }
            case ParticleShapeType.Cone:
            {
                float halfAngle = Math.Clamp(shape.Angle, 0f, 90f) * MathUtil.DegToRad;
                float spread = MathF.Tan(halfAngle);
                float radius = shape.Radius * MathF.Sqrt(random2);
                Vector3 circle = new(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);
                if (shape.EmitFrom == ParticleShapeEmitFrom.Base)
                {
                    position = circle;
                    direction = new Vector3(circle.X * spread, 1f, circle.Z * spread).Normalized;
                }
                else
                {
                    float along = random3 * shape.Length;
                    float taper = shape.Length > 0f ? 1f - along / shape.Length : 1f;
                    position = new Vector3(circle.X * taper, along, circle.Z * taper);
                    direction = new Vector3(circle.X * spread * taper, 1f, circle.Z * spread * taper).Normalized;
                }
                break;
            }
            case ParticleShapeType.Box:
            {
                Vector3 half = shape.BoxExtents * 0.5f;
                position = new Vector3(
                    MathUtil.Lerp(-half.X, half.X, random),
                    MathUtil.Lerp(-half.Y, half.Y, random2),
                    MathUtil.Lerp(-half.Z, half.Z, random3));
                if (shape.EmitFrom == ParticleShapeEmitFrom.Shell)
                {
                    int axis = Math.Clamp((int)(random3 * 3f), 0, 2);
                    float sign = random2 < 0.5f ? -1f : 1f;
                    if (axis == 0)
                        position.X = half.X * sign;
                    else if (axis == 1)
                        position.Y = half.Y * sign;
                    else
                        position.Z = half.Z * sign;
                }
                else if (shape.EmitFrom == ParticleShapeEmitFrom.Edge)
                {
                    position = new Vector3((random - 0.5f) * shape.BoxExtents.X, -half.Y, half.Z);
                }
                direction = Vector3.Forward;
                break;
            }
            case ParticleShapeType.Circle:
            {
                float radius = shape.Radius * MathF.Sqrt(random2);
                position = new Vector3(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius, 0f);
                direction = position.LengthSquared > 1e-8f ? position.Normalized : Vector3.Right;
                break;
            }
            case ParticleShapeType.Edge:
            {
                position = new Vector3((random - 0.5f) * shape.Radius * 2f, 0f, 0f);
                direction = Vector3.Up;
                break;
            }
            case ParticleShapeType.Rectangle:
            {
                position = new Vector3(
                    (random - 0.5f) * shape.BoxExtents.X,
                    0f,
                    (random2 - 0.5f) * shape.BoxExtents.Z);
                direction = Vector3.Up;
                break;
            }
            case ParticleShapeType.MeshRenderer:
            {
                position = Vector3.Zero;
                direction = Vector3.Up;
                Mesh? mesh = null;
                if (!shape.Mesh.IsEmpty && context.MeshResolver is not null)
                {
                    try
                    {
                        mesh = context.MeshResolver(shape.Mesh.Key);
                    }
                    catch (Exception)
                    {
                        mesh = null;
                    }
                }
                else
                {
                    GameObject? target = shape.MeshRenderer.Resolve(system.Scene);
                    mesh = target?.GetComponent<MeshRenderer>()?.Mesh;
                }
                if (mesh is { RayTracingVertices: { Length: > 0 } vertices })
                {
                    int vertex = Math.Clamp((int)(random * vertices.Length), 0, vertices.Length - 1);
                    position = vertices[vertex].Position;
                    direction = vertices[vertex].Normal.LengthSquared > 1e-8f ? vertices[vertex].Normal.Normalized : Vector3.Up;
                }
                break;
            }
            default:
                position = Vector3.Zero;
                direction = Vector3.Up;
                break;
        }
    }

    private static void UpdateParticles(
        ParticleSystem system,
        in ParticleUpdateContext context,
        Matrix4x4 emitter,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        Matrix4x4 localToSimulation,
        Vector3 emitterPosition,
        Vector3 emitterWorldVelocity,
        float delta)
    {
        ParticleRuntime runtime = system.Runtime;
        if (runtime.Count == 0)
            return;
        ParticleMainModule main = system.Main;
        Vector3 gravitySimulation = Vector3.TransformDirection(new Vector3(0f, -Gravity, 0f), simulationInverse) * main.GravityModifier.Evaluate(0f, 0.5f);
        float simulationTime = runtime.Age;
        float lifetimeScale = EvaluateLifetimeScale(system, emitterWorldVelocity);
        for (int index = runtime.Count - 1; index >= 0; index--)
        {
            float lifetime = runtime.Lifetime[index];
            float effectiveLifetime = MathF.Max(lifetime * lifetimeScale, 0.001f);
            float age = runtime.AgeSeconds[index] + delta;
            if (age >= effectiveLifetime)
            {
                Vector3 deathPosition = Vector3.TransformPoint(runtime.Position[index], simulation);
                EmitSubEmitters(system, ParticleSubEmitterCondition.Death, index, simulationInverse, runtime.Random[index], deathPosition, Vector3.Zero);
                system.RaiseDeath(deathPosition);
                runtime.KillAt(index);
                continue;
            }
            runtime.AgeSeconds[index] = age;
            float normalized = Math.Clamp(age / effectiveLifetime, 0f, 1f);
            float random = runtime.Random[index];
            Vector3 velocity = runtime.Velocity[index];
            Vector3 position = runtime.Position[index];
            float sizeScale = runtime.SizeScale[index];
            Vector3 rotation = runtime.Rotation[index];
            Vector3 currentSize = runtime.StartSize[index] * sizeScale;

            if (system.VelocityOverLifetime.Enabled)
            {
                ParticleVelocityOverLifetimeModule velocityModule = system.VelocityOverLifetime;
                Matrix4x4 toSimulation = velocityModule.Space == ParticleSimulationSpace.World ? simulationInverse : localToSimulation;
                Vector3 moduleVelocity = new(
                    velocityModule.X.Evaluate(normalized, random),
                    velocityModule.Y.Evaluate(normalized, random),
                    velocityModule.Z.Evaluate(normalized, random));
                velocity += Vector3.TransformDirection(moduleVelocity, toSimulation);
                velocity *= MathF.Max(velocityModule.SpeedModifier, 0f);
                if (MathF.Abs(velocityModule.Radial) > 1e-5f)
                {
                    Vector3 fromCenter = position - emitterPosition;
                    if (fromCenter.LengthSquared > 1e-8f)
                        velocity += fromCenter.Normalized * (velocityModule.Radial * delta);
                }
                float orbitX = velocityModule.OrbitalX.Evaluate(normalized, random) * delta;
                float orbitY = velocityModule.OrbitalY.Evaluate(normalized, random) * delta;
                float orbitZ = velocityModule.OrbitalZ.Evaluate(normalized, random) * delta;
                if (orbitX != 0f)
                    velocity = Quaternion.FromAxisAngle(Vector3.Right, orbitX).Rotate(velocity);
                if (orbitY != 0f)
                    velocity = Quaternion.FromAxisAngle(Vector3.Up, orbitY).Rotate(velocity);
                if (orbitZ != 0f)
                    velocity = Quaternion.FromAxisAngle(Vector3.Forward, orbitZ).Rotate(velocity);
            }

            if (system.ForceOverLifetime.Enabled)
            {
                ParticleForceOverLifetimeModule forceModule = system.ForceOverLifetime;
                Matrix4x4 toSimulation = forceModule.Space == ParticleSimulationSpace.World ? simulationInverse : localToSimulation;
                Vector3 force = new(
                    forceModule.X.Evaluate(normalized, random),
                    forceModule.Y.Evaluate(normalized, random),
                    forceModule.Z.Evaluate(normalized, random));
                if (forceModule.Randomize)
                    force = RandomUnitVector(ref runtime.RandomState) * force.Length;
                velocity += Vector3.TransformDirection(force, toSimulation) * delta;
            }

            if (system.ExternalForces.Enabled)
                velocity *= MathF.Max(system.ExternalForces.Multiplier, 0f);

            velocity += gravitySimulation * delta;

            if (system.LimitVelocityOverLifetime.Enabled)
            {
                ParticleLimitVelocityModule limitModule = system.LimitVelocityOverLifetime;
                Matrix4x4 toSimulation = limitModule.Space == ParticleSimulationSpace.World ? simulationInverse : localToSimulation;
                Matrix4x4 fromSimulation = toSimulation.Invert();
                Vector3 moduleVelocity = Vector3.TransformDirection(velocity, toSimulation);
                float moduleSpeed = moduleVelocity.Length;
                float limit = limitModule.Limit.Evaluate(normalized, random);
                if (limitModule.MultiplyBySize)
                    limit *= MathF.Max(currentSize.X, 0.0001f);
                if (limitModule.MultiplyByVelocity)
                    limit *= moduleSpeed;
                if (moduleSpeed > limit && moduleSpeed > 1e-6f)
                {
                    float dampen = Math.Clamp(limitModule.Dampen, 0f, 1f);
                    moduleVelocity *= MathUtil.Lerp(1f, limit / moduleSpeed, dampen);
                    velocity = Vector3.TransformDirection(moduleVelocity, fromSimulation);
                }
                if (limitModule.Drag > 0f)
                    velocity *= MathF.Max(1f - limitModule.Drag * delta, 0f);
            }

            Vector3 worldPosition = Vector3.TransformPoint(position, simulation);
            if (system.Noise.Enabled)
            {
                ParticleNoiseModule noise = system.Noise;
                float strength = noise.Strength.Evaluate(normalized, random);
                Vector3 sample = worldPosition * MathF.Max(noise.Frequency, 0.0001f) + new Vector3(noise.ScrollSpeed.Evaluate(normalized, random) * simulationTime, 0f, 0f);
                Vector3 noiseValue = NoiseVector(sample, noise.OctaveCount, noise.OctaveMultiplier, noise.OctaveScale);
                float amountX = noise.SeparateAxes ? noise.StrengthX.Evaluate(normalized, random) : 1f;
                float amountY = noise.SeparateAxes ? noise.StrengthY.Evaluate(normalized, random) : 1f;
                float amountZ = noise.SeparateAxes ? noise.StrengthZ.Evaluate(normalized, random) : 1f;
                Vector3 acceleration = new(
                    noiseValue.X * amountX * noise.PositionAmount,
                    noiseValue.Y * amountY * noise.PositionAmount,
                    noiseValue.Z * amountZ * noise.PositionAmount);
                velocity += Vector3.TransformDirection(acceleration, simulationInverse) * (strength * delta);
                rotation.Z += noiseValue.X * noise.RotationAmount * strength * delta;
                sizeScale *= MathF.Max(1f + noiseValue.Y * noise.SizeAmount * strength * delta, 0f);
                if (noise.Drag)
                    velocity *= MathF.Max(1f - noise.DragMultiplier * delta, 0f);
            }

            Vector3 previousWorldPosition = worldPosition;
            position += velocity * delta;
            worldPosition = Vector3.TransformPoint(position, simulation);

            if (system.Collision.Enabled)
                Collide(system, context, ref position, ref velocity, ref age, ref effectiveLifetime, worldPosition, previousWorldPosition, simulation, simulationInverse, normalized, random, currentSize);

            if (system.Triggers.Enabled)
                UpdateTriggers(system, context, index, position, simulation, normalized, random, delta);

            if (age >= effectiveLifetime)
            {
                Vector3 deathPosition = worldPosition;
                EmitSubEmitters(system, ParticleSubEmitterCondition.Death, index, simulationInverse, random, deathPosition, velocity);
                system.RaiseDeath(deathPosition);
                runtime.KillAt(index);
                continue;
            }
            runtime.AgeSeconds[index] = age;

            UpdateRotation(system, ref rotation, ref velocity, normalized, random, delta);
            runtime.Position[index] = position;
            runtime.Velocity[index] = velocity;
            runtime.SizeScale[index] = sizeScale;
            runtime.Rotation[index] = rotation;

            if (system.Trails.Enabled)
                UpdateTrail(system, runtime, index, worldPosition, position, simulationTime + delta, normalized, random);
        }
    }

    private static void UpdateRotation(
        ParticleSystem system,
        ref Vector3 rotation,
        ref Vector3 velocity,
        float normalized,
        float random,
        float delta)
    {
        if (system.RotationOverLifetime.Enabled)
        {
            ParticleRotationOverLifetimeModule rotationModule = system.RotationOverLifetime;
            if (rotationModule.SeparateAxes)
            {
                rotation += new Vector3(
                    rotationModule.X.Evaluate(normalized, random),
                    rotationModule.Y.Evaluate(normalized, random),
                    rotationModule.Z.Evaluate(normalized, random)) * (MathUtil.DegToRad * delta);
            }
            else
            {
                rotation.Z += rotationModule.AngularVelocity.Evaluate(normalized, random) * MathUtil.DegToRad * delta;
            }
        }
        if (system.RotationBySpeed.Enabled)
        {
            ParticleRotationBySpeedModule rotationModule = system.RotationBySpeed;
            float normalizedSpeed = NormalizeSpeed(velocity.Length, rotationModule.SpeedRange);
            if (rotationModule.SeparateAxes)
            {
                rotation += new Vector3(
                    rotationModule.X.Evaluate(normalizedSpeed, random),
                    rotationModule.Y.Evaluate(normalizedSpeed, random),
                    rotationModule.Z.Evaluate(normalizedSpeed, random)) * (MathUtil.DegToRad * delta);
            }
            else
            {
                rotation.Z += rotationModule.AngularVelocity.Evaluate(normalizedSpeed, random) * MathUtil.DegToRad * delta;
            }
        }
    }

    private static void UpdateTrail(
        ParticleSystem system,
        ParticleRuntime runtime,
        int index,
        Vector3 worldPosition,
        Vector3 localPosition,
        float time,
        float normalized,
        float random)
    {
        ParticleTrailModule trails = system.Trails;
        if (trails.Ratio < 1f && random > trails.Ratio)
            return;
        Vector3 position = trails.WorldSpace ? worldPosition : localPosition;
        if (runtime.TrailCount[index] > 0)
        {
            Vector3 last = runtime.GetTrailVertex(index, 0);
            if (Vector3.Distance(last, position) >= MathF.Max(trails.MinVertexDistance, 0.001f))
                runtime.AddTrailVertex(index, position, time);
        }
        else
        {
            runtime.AddTrailVertex(index, position, time);
        }
        float life = MathF.Max(trails.Lifetime.Evaluate(normalized, random), 0.01f);
        runtime.PruneTrail(index, time - life);
    }

    private static void Collide(
        ParticleSystem system,
        in ParticleUpdateContext context,
        ref Vector3 position,
        ref Vector3 velocity,
        ref float age,
        ref float lifetime,
        Vector3 worldPosition,
        Vector3 previousWorldPosition,
        Matrix4x4 simulation,
        Matrix4x4 simulationInverse,
        float normalized,
        float random,
        Vector3 currentSize)
    {
        ParticleCollisionModule collision = system.Collision;
        float radius = MathF.Max(MathF.Max(currentSize.X, MathF.Max(currentSize.Y, currentSize.Z)) * 0.5f * collision.RadiusScale, 0.001f);
        Vector3 hitNormal = Vector3.Zero;
        bool hit = false;
        if (collision.Type == ParticleCollisionType.Planes)
        {
            foreach (ParticleCollisionPlane plane in collision.Planes)
            {
                if (!plane.Enabled)
                    continue;
                Transform? transform = plane.Transform.Resolve(system.Scene)?.Transform;
                if (transform is null)
                    continue;
                Vector3 planeNormal = transform.Forward.Normalized;
                float distance = Vector3.Dot(worldPosition - transform.Position, planeNormal);
                if (distance < radius)
                {
                    worldPosition -= planeNormal * (distance - radius);
                    hitNormal = planeNormal;
                    hit = true;
                    break;
                }
            }
        }
        else if (context.Sweep is not null)
        {
            Vector3 displacement = worldPosition - previousWorldPosition;
            float distance = displacement.Length;
            if (distance > 1e-6f && context.Sweep(previousWorldPosition, displacement / distance, distance + radius, radius, collision.CollidesWith, collision.EnableDynamicColliders) is { } sweep)
            {
                worldPosition = sweep.Position + sweep.Normal * radius;
                hitNormal = sweep.Normal;
                hit = true;
            }
        }

        if (!hit)
            return;

        Vector3 worldVelocity = Vector3.TransformDirection(velocity, simulation);
        worldVelocity -= hitNormal * ((1f + Math.Clamp(collision.Bounce.Evaluate(normalized, random), 0f, 1f)) * Vector3.Dot(worldVelocity, hitNormal));
        worldVelocity *= 1f - Math.Clamp(collision.Dampen.Evaluate(normalized, random), 0f, 1f);
        velocity = Vector3.TransformDirection(worldVelocity, simulationInverse);
        position = Vector3.TransformPoint(worldPosition, simulationInverse);
        age += lifetime * Math.Clamp(collision.LifetimeLoss.Evaluate(normalized, random), 0f, 1f);
        float finalSpeed = worldVelocity.Length;
        if ((collision.MinKillSpeed > 0f && finalSpeed < collision.MinKillSpeed)
            || (collision.MaxKillSpeed > 0f && finalSpeed > collision.MaxKillSpeed))
            age = lifetime;
        if (collision.SendCollisionMessages)
            system.RaiseCollision(worldPosition, hitNormal);
        EmitSubEmitters(system, ParticleSubEmitterCondition.Collision, -1, simulationInverse, random, worldPosition, worldVelocity);
    }

    private static void UpdateTriggers(
        ParticleSystem system,
        in ParticleUpdateContext context,
        int index,
        Vector3 position,
        Matrix4x4 simulation,
        float normalized,
        float random,
        float delta)
    {
        ParticleTriggerModule triggers = system.Triggers;
        if (context.TriggerResolver is null || triggers.Colliders.Count == 0)
            return;
        ParticleRuntime runtime = system.Runtime;
        Vector3 worldPosition = Vector3.TransformPoint(position, simulation);
        uint mask = runtime.TriggerInsideMask[index];
        for (int triggerIndex = 0; triggerIndex < triggers.Colliders.Count; triggerIndex++)
        {
            GameObject? target = triggers.Colliders[triggerIndex].Resolve(system.Scene);
            if (target is null || context.TriggerResolver(target) is not { } shape)
                continue;
            if (triggers.CollidesWith != -1 && (triggers.CollidesWith & (1 << shape.Layer)) == 0)
                continue;
            bool inside = InsideShape(shape, worldPosition, triggers.RadiusScale);
            bool wasInside = (mask & (1u << triggerIndex)) != 0u;
            if (inside && !wasInside)
            {
                mask |= 1u << triggerIndex;
                ApplyTriggerAction(system, triggers.Enter, index, normalized, random, delta, true);
                system.RaiseTrigger(worldPosition);
                EmitSubEmitters(system, ParticleSubEmitterCondition.Trigger, index, simulation.Invert(), random);
            }
            else if (!inside && wasInside)
            {
                mask &= ~(1u << triggerIndex);
                ApplyTriggerAction(system, triggers.Exit, index, normalized, random, delta, true);
            }
            ApplyTriggerAction(system, inside ? triggers.Inside : triggers.Outside, index, normalized, random, delta, false);
        }
        runtime.TriggerInsideMask[index] = mask;
    }

    private static void ApplyTriggerAction(
        ParticleSystem system,
        ParticleTriggerAction action,
        int index,
        float normalized,
        float random,
        float delta,
        bool instant)
    {
        ParticleRuntime runtime = system.Runtime;
        ParticleTriggerModule triggers = system.Triggers;
        switch (action)
        {
            case ParticleTriggerAction.Kill:
                if (instant)
                    runtime.AgeSeconds[index] = runtime.Lifetime[index];
                break;
            case ParticleTriggerAction.AnimateColor:
            {
                Color color = triggers.Color.Evaluate(normalized, random);
                float blend = instant ? 1f : Math.Clamp(delta, 0f, 1f);
                runtime.Color[index] = new Color(
                    MathUtil.Lerp(runtime.Color[index].R, color.R * triggers.ColorMultiplier, blend),
                    MathUtil.Lerp(runtime.Color[index].G, color.G * triggers.ColorMultiplier, blend),
                    MathUtil.Lerp(runtime.Color[index].B, color.B * triggers.ColorMultiplier, blend),
                    runtime.Color[index].A);
                break;
            }
            case ParticleTriggerAction.AnimateSize:
                runtime.SizeScale[index] *= instant ? triggers.SizeMultiplier : MathF.Pow(MathF.Max(triggers.SizeMultiplier, 0.0001f), delta);
                break;
            case ParticleTriggerAction.AnimateSpeed:
                runtime.Velocity[index] *= instant ? triggers.SpeedMultiplier : MathF.Pow(MathF.Max(triggers.SpeedMultiplier, 0.0001f), delta);
                break;
            case ParticleTriggerAction.AnimateRotation:
                runtime.Rotation[index] += new Vector3(0f, 0f, triggers.RotationMultiplier * (instant ? random : delta));
                break;
        }
    }

    private static bool InsideShape(ParticleTriggerShape shape, Vector3 point, float radiusScale)
    {
        Vector3 local = shape.Rotation.Inverse.Rotate(point - shape.Center);
        switch (shape.Kind)
        {
            case ParticleTriggerShapeKind.Sphere:
                return local.LengthSquared <= MathF.Pow(shape.Radius * radiusScale, 2f);
            case ParticleTriggerShapeKind.Capsule:
            {
                float half = MathF.Max(shape.Height * 0.5f - shape.Radius, 0f);
                float y = Math.Clamp(local.Y, -half, half);
                return (local - new Vector3(0f, y, 0f)).LengthSquared <= MathF.Pow(shape.Radius * radiusScale, 2f);
            }
            case ParticleTriggerShapeKind.Box:
                return MathF.Abs(local.X) <= shape.Size.X * 0.5f * radiusScale
                    && MathF.Abs(local.Y) <= shape.Size.Y * 0.5f * radiusScale
                    && MathF.Abs(local.Z) <= shape.Size.Z * 0.5f * radiusScale;
            default:
                return false;
        }
    }

    private static float EvaluateLifetimeScale(ParticleSystem system, Vector3 emitterWorldVelocity)
    {
        if (!system.LifetimeByEmitterSpeed.Enabled)
            return 1f;
        float normalized = NormalizeSpeed(emitterWorldVelocity.Length, system.LifetimeByEmitterSpeed.Range);
        return MathF.Max(system.LifetimeByEmitterSpeed.Curve.Evaluate(normalized, 0.5f), 0.01f);
    }

    private static void EmitSubEmitters(
        ParticleSystem system,
        ParticleSubEmitterCondition condition,
        int index,
        Matrix4x4 simulationInverse,
        float random,
        Vector3? overridePosition = null,
        Vector3? overrideVelocity = null)
    {
        if (!system.SubEmitters.Enabled || system.SubEmitters.Emitters.Count == 0)
            return;
        ParticleRuntime runtime = system.Runtime;
        Matrix4x4 simulation = simulationInverse.Invert();
        Vector3 position = overridePosition ?? (index >= 0 ? Vector3.TransformPoint(runtime.Position[index], simulation) : Vector3.Zero);
        Vector3 velocity = overrideVelocity ?? (index >= 0 ? Vector3.TransformDirection(runtime.Velocity[index], simulation) : Vector3.Zero);
        foreach (ParticleSubEmitter emitter in system.SubEmitters.Emitters)
        {
            if (emitter.Condition != condition || random > Math.Clamp(emitter.Probability, 0f, 1f))
                continue;
            if (emitter.Emitter.Resolve<ParticleSystem>(system.Scene) is not { } target || ReferenceEquals(target, system))
                continue;
            if (target.Runtime.PendingSpawns.Count >= 4096)
                continue;
            target.Runtime.PendingSpawns.Add(new ParticleSpawnRequest
            {
                Position = position,
                Velocity = emitter.InheritVelocity ? velocity : Vector3.Zero,
                Size = emitter.InheritSize && index >= 0 ? runtime.StartSize[index] : new Vector3(1f, 1f, 1f),
                Rotation = emitter.InheritRotation && index >= 0 ? runtime.Rotation[index] : Vector3.Zero,
                Color = emitter.InheritColor && index >= 0 ? runtime.Color[index] : Color.White,
                Lifetime = (emitter.InheritLifetime && index >= 0 ? runtime.Lifetime[index] : target.Main.StartLifetime.Evaluate(0f, random)) + MathF.Max(emitter.EmitCooldown, 0f),
                Random = random,
            });
        }
    }

    private static void WriteRenderData(ParticleSystem system, float interpolationAlpha)
    {
        ParticleRuntime runtime = system.Runtime;
        if (runtime.Count == 0)
            return;
        Matrix4x4 emitter = system.Owner.Transform.GetInterpolatedWorldMatrix(interpolationAlpha);
        Matrix4x4 simulation = SimulationMatrix(system, emitter);
        ParticleRendererModule renderer = system.Renderer;
        for (int index = 0; index < runtime.Count; index++)
        {
            float normalized = runtime.Lifetime[index] > 0f ? Math.Clamp(runtime.AgeSeconds[index] / runtime.Lifetime[index], 0f, 1f) : 1f;
            float random = runtime.Random[index];
            Vector3 size = runtime.StartSize[index] * runtime.SizeScale[index];
            if (system.SizeOverLifetime.Enabled)
            {
                ParticleSizeOverLifetimeModule sizeModule = system.SizeOverLifetime;
                if (sizeModule.SeparateAxes)
                {
                    size = new Vector3(
                        size.X * sizeModule.X.Evaluate(normalized, random),
                        size.Y * sizeModule.Y.Evaluate(normalized, random),
                        size.Z * sizeModule.Z.Evaluate(normalized, random));
                }
                else
                {
                    size *= MathF.Max(sizeModule.Size.Evaluate(normalized, random), 0f);
                }
            }
            if (system.SizeBySpeed.Enabled)
            {
                ParticleSizeBySpeedModule sizeModule = system.SizeBySpeed;
                float normalizedSpeed = NormalizeSpeed(Vector3.TransformDirection(runtime.Velocity[index], simulation).Length, sizeModule.SpeedRange);
                if (sizeModule.SeparateAxes)
                {
                    size = new Vector3(
                        size.X * sizeModule.X.Evaluate(normalizedSpeed, random),
                        size.Y * sizeModule.Y.Evaluate(normalizedSpeed, random),
                        size.Z * sizeModule.Z.Evaluate(normalizedSpeed, random));
                }
                else
                {
                    size *= MathF.Max(sizeModule.Size.Evaluate(normalizedSpeed, random), 0f);
                }
            }
            Color color = runtime.Color[index];
            if (system.ColorOverLifetime.Enabled)
                color = Multiply(color, system.ColorOverLifetime.Color.Evaluate(normalized, random));
            if (system.ColorBySpeed.Enabled)
            {
                float normalizedSpeed = NormalizeSpeed(Vector3.TransformDirection(runtime.Velocity[index], simulation).Length, system.ColorBySpeed.SpeedRange);
                color = Multiply(color, system.ColorBySpeed.Color.Evaluate(normalizedSpeed, random));
            }
            color.A *= Math.Clamp(renderer.Opacity, 0f, 1f);
            runtime.PreviousWorldPosition[index] = runtime.WorldPosition[index];
            runtime.WorldPosition[index] = Vector3.TransformPoint(runtime.Position[index], simulation);
            runtime.WorldVelocity[index] = Vector3.TransformDirection(runtime.Velocity[index], simulation);
            runtime.WorldSize[index] = size;
            runtime.WorldRotation[index] = runtime.Rotation[index];
            runtime.WorldColor[index] = color;
            runtime.UvRect[index] = EvaluateUvRect(system.TextureSheetAnimation, normalized, random);
        }
    }

    private static Vector4 EvaluateUvRect(ParticleTextureSheetAnimationModule module, float normalized, float random)
    {
        if (!module.Enabled)
            return new Vector4(0f, 0f, 1f, 1f);
        float tilesX = MathF.Max(module.Tiles.X, 1f);
        float tilesY = MathF.Max(module.Tiles.Y, 1f);
        float frameValue = module.FrameOverTime.Evaluate(normalized * MathF.Max(module.Cycles, 1f), random);
        int column;
        int row;
        if (module.Animation == ParticleSheetAnimationType.WholeSheet)
        {
            int frames = Math.Max((int)(tilesX * tilesY), 1);
            int frame = Math.Clamp((int)MathF.Floor(frameValue * frames), 0, frames - 1);
            column = frame % (int)tilesX;
            row = frame / (int)tilesX;
        }
        else
        {
            column = Math.Clamp((int)MathF.Floor(frameValue * tilesX), 0, (int)tilesX - 1);
            row = 0;
        }
        float u = column / tilesX;
        float v = row / tilesY;
        if (module.FlipU)
            u = 1f - u - 1f / tilesX;
        if (module.FlipV)
            v = 1f - v - 1f / tilesY;
        return new Vector4(u, v, 1f / tilesX, 1f / tilesY);
    }

    public static int BuildSortedOrder(ParticleSystem system, int[] order, Vector3 cameraPosition, Vector3 cameraForward, int meshFilter = -1)
    {
        ParticleRuntime runtime = system.Runtime;
        int count = 0;
        if (meshFilter < 0)
        {
            count = Math.Min(runtime.Count, order.Length);
            for (int index = 0; index < count; index++)
                order[index] = index;
        }
        else
        {
            for (int index = 0; index < runtime.Count && count < order.Length; index++)
            {
                if (runtime.MeshIndex[index] == meshFilter)
                    order[count++] = index;
            }
        }
        ParticleSortMode mode = system.Renderer.SortMode;
        if (mode == ParticleSortMode.None || count < 2)
            return count;
        float[] keys = new float[count];
        for (int index = 0; index < count; index++)
        {
            keys[index] = mode switch
            {
                ParticleSortMode.ByDistance => -Vector3.DistanceSquared(runtime.WorldPosition[index], cameraPosition),
                ParticleSortMode.OldestInFront => runtime.AgeSeconds[index],
                ParticleSortMode.YoungestInFront => -runtime.AgeSeconds[index],
                ParticleSortMode.ByDepth => Vector3.Dot(runtime.WorldPosition[index] - cameraPosition, cameraForward),
                _ => 0f,
            };
        }
        Array.Sort(keys, order, 0, count);
        return count;
    }

    public static void BuildParticleLights(ParticleSystem system, List<(Vector3 Position, Color Color, float Intensity, float Range)> lights, int maximum)
    {
        if (!system.Lights.Enabled || maximum <= 0)
            return;
        ParticleRuntime runtime = system.Runtime;
        ParticleLightsModule module = system.Lights;
        int limit = Math.Min(Math.Min(module.MaximumLights, maximum), runtime.Count);
        for (int index = 0; index < runtime.Count && limit > 0; index++)
        {
            if (runtime.Random[index] > Math.Clamp(module.Ratio, 0f, 1f))
                continue;
            Color color = module.UseParticleColor ? runtime.WorldColor[index] : Color.White;
            float normalized = runtime.Lifetime[index] > 0f ? runtime.AgeSeconds[index] / runtime.Lifetime[index] : 1f;
            float intensity = module.IntensityMultiplier.Evaluate(normalized, runtime.Random[index]);
            if (module.AlphaAffectsIntensity)
                intensity *= color.A;
            float range = module.RangeMultiplier.Evaluate(normalized, runtime.Random[index]);
            if (module.SizeAffectsRange)
                range *= MathF.Max(runtime.WorldSize[index].X, 0.01f);
            lights.Add((runtime.WorldPosition[index], new Color(color.R, color.G, color.B), intensity, range));
            limit--;
        }
    }

    private static float NormalizeSpeed(float speed, Vector2 range)
    {
        if (range.Y - range.X <= 1e-5f)
            return 0f;
        return Math.Clamp((speed - range.X) / (range.Y - range.X), 0f, 1f);
    }

    private static Color Multiply(Color a, Color b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);

    private static float RandomFloat(ref uint state) => (NextRandom(ref state) >> 8) * (1f / 16777216f);

    private static uint NextRandom(ref uint state)
    {
        uint x = state;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        state = x == 0u ? 1u : x;
        return state;
    }

    private static Vector3 RandomUnitVector(ref uint state) => RandomUnitVector(
        RandomFloat(ref state),
        RandomFloat(ref state),
        RandomFloat(ref state));

    private static float SequenceFraction(ParticleRuntime runtime, ParticleShapeMode mode)
    {
        int index = runtime.TotalEmitted;
        return mode switch
        {
            ParticleShapeMode.BurstSpread => Frac(index * 0.61803398875f),
            ParticleShapeMode.Loop => Frac(index / 32f),
            ParticleShapeMode.PingPong => PingPong(index / 32f),
            _ => -1f,
        };
    }

    private static float Frac(float value) => value - MathF.Floor(value);

    private static float PingPong(float value)
    {
        float wrapped = Frac(value * 0.5f) * 2f;
        return wrapped > 1f ? 2f - wrapped : wrapped;
    }

    private static Vector3 SequenceUnitVector(float azimuth, float random, bool hemisphere)
    {
        float polar = MathF.Acos(1f - 2f * random);
        Vector3 unit = new(MathF.Sin(polar) * MathF.Cos(azimuth), MathF.Cos(polar), MathF.Sin(polar) * MathF.Sin(azimuth));
        if (hemisphere)
            return new Vector3(unit.X, MathF.Abs(unit.Y), unit.Z);
        return unit;
    }

    private static Vector3 RandomUnitVector(float random, float random2, float random3)
    {
        float z = random * 2f - 1f;
        float angle = random2 * MathUtil.TwoPi;
        float radius = MathF.Sqrt(MathF.Max(1f - z * z, 0f));
        return new Vector3(MathF.Cos(angle) * radius, z, MathF.Sin(angle) * radius);
    }

    private static Vector3 NoiseVector(Vector3 position, int octaves, float octaveMultiplier, float octaveScale)
    {
        float amplitude = 1f;
        float frequency = 1f;
        Vector3 result = Vector3.Zero;
        for (int octave = 0; octave < Math.Clamp(octaves, 1, 8); octave++)
        {
            Vector3 sample = position * frequency + new Vector3(octave * 31.4f, octave * 17.7f, octave * 11.3f);
            result += new Vector3(
                ValueNoise(sample) * 2f - 1f,
                ValueNoise(sample + new Vector3(19.1f, 33.4f, 7.8f)) * 2f - 1f,
                ValueNoise(sample + new Vector3(-11.2f, 5.6f, 23.9f)) * 2f - 1f) * amplitude;
            amplitude *= octaveMultiplier;
            frequency *= octaveScale;
        }
        return result;
    }

    private static float ValueNoise(Vector3 position)
    {
        int x = (int)MathF.Floor(position.X);
        int y = (int)MathF.Floor(position.Y);
        int z = (int)MathF.Floor(position.Z);
        float fx = position.X - x;
        float fy = position.Y - y;
        float fz = position.Z - z;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        fz = fz * fz * (3f - 2f * fz);
        return MathUtil.Lerp(
            MathUtil.Lerp(MathUtil.Lerp(HashToFloat(x, y, z), HashToFloat(x + 1, y, z), fx), MathUtil.Lerp(HashToFloat(x, y + 1, z), HashToFloat(x + 1, y + 1, z), fx), fy),
            MathUtil.Lerp(MathUtil.Lerp(HashToFloat(x, y, z + 1), HashToFloat(x + 1, y, z + 1), fx), MathUtil.Lerp(HashToFloat(x, y + 1, z + 1), HashToFloat(x + 1, y + 1, z + 1), fx), fy),
            fz);
    }

    private static float HashToFloat(int x, int y, int z)
    {
        uint hash = (uint)(x * 374761393 + y * 668265263 + z * 1440662683);
        hash = (hash ^ (hash >> 13)) * 1274126177u;
        hash ^= hash >> 16;
        return (hash & 0xFFFF) / 65535f;
    }
}