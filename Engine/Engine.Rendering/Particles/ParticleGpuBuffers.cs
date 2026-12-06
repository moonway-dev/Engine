using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct ParticleInstance
{
    public Vector4 PositionSize;
    public Vector4 SizeRotation;
    public Vector4 Color;
    public Vector4 UvRect;
    public Vector4 Velocity;
    public Vector4 RotationEuler;
    public Vector4 Custom0;
    public Vector4 Custom1;
    public Vector4 PreviousPosition;

    public static int SizeInBytes => Marshal.SizeOf<ParticleInstance>();
}

[StructLayout(LayoutKind.Sequential)]
public struct ParticleTrailVertex
{
    public Vector3 Position;
    public Color Color;
    public Vector2 Uv;

    public static int SizeInBytes => Marshal.SizeOf<ParticleTrailVertex>();

    public static VertexLayoutDescription Layout { get; } = new()
    {
        Stride = (uint)Marshal.SizeOf<ParticleTrailVertex>(),
        Attributes =
        [
            new VertexAttributeDescription { Offset = 0, Format = VertexFormat.Float3 },
            new VertexAttributeDescription { Offset = 12, Format = VertexFormat.Float4 },
            new VertexAttributeDescription { Offset = 28, Format = VertexFormat.Float2 },
        ],
    };
}

[StructLayout(LayoutKind.Sequential)]
internal struct ParticleFrameData
{
    public Matrix4x4 ViewProjection;
    public Matrix4x4 PreviousViewProjection;
    public Matrix4x4 InverseViewProjection;
    public Vector4 CameraPosition;
    public Vector4 CameraRight;
    public Vector4 CameraUp;
    public Vector4 CameraForward;
    public Vector4 Extent;

    public static int SizeInBytes => Marshal.SizeOf<ParticleFrameData>();
}

[StructLayout(LayoutKind.Sequential)]
internal struct ParticlePushConstants
{
    public uint InstanceOffset;
    public uint RenderMode;
    public uint Alignment;
    public uint Lighting;
    public float VelocityScale;
    public float LengthScale;
    public float SoftDistance;
    public float Opacity;
    public float MinParticleSize;
    public float MaxParticleSize;
    public float PivotX;
    public float PivotY;
    public float CameraScale;
    public uint FlipMode;
    public float NormalDirection;
    public uint Padding0;
    public Vector3 EmitterRight;
    public float Padding1;
    public Vector3 EmitterUp;
    public float Padding2;
    public Vector3 EmitterForward;
    public float Padding3;
}

internal sealed class ParticleGpuBuffers : IDisposable
{
    private const ulong StagingAlignment = 256;

    private sealed class Slot : IDisposable
    {
        public IBuffer? Instances;
        public IntPtr InstancePointer;
        public byte[]? InstanceCpu;
        public ulong InstanceCapacity;
        public IBuffer? Trails;
        public IntPtr TrailPointer;
        public byte[]? TrailCpu;
        public ulong TrailCapacity;

        public void Dispose()
        {
            Instances?.Dispose();
            Trails?.Dispose();
            Instances = null;
            Trails = null;
            InstancePointer = IntPtr.Zero;
            TrailPointer = IntPtr.Zero;
            InstanceCpu = null;
            TrailCpu = null;
            InstanceCapacity = 0;
            TrailCapacity = 0;
        }
    }

    private readonly IDevice _device;
    private readonly Slot[] _slots;
    private bool _disposed;

    public ParticleGpuBuffers(IDevice device, int framesInFlight)
    {
        _device = device;
        _slots = new Slot[Math.Max(framesInFlight, 1)];
        for (int index = 0; index < _slots.Length; index++)
            _slots[index] = new Slot();
    }

    public IBuffer EnsureInstances(int slot, int bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Slot state = _slots[slot];
        ulong required = Align((ulong)Math.Max(bytes, ParticleInstance.SizeInBytes));
        if (state.Instances is not null && state.InstanceCapacity >= required)
            return state.Instances;
        state.Instances?.Dispose();
        state.Instances = CreateBuffer(required, BufferUsage.Storage, (uint)ParticleInstance.SizeInBytes);
        state.InstanceCapacity = required;
        state.InstancePointer = TryMap(state.Instances);
        state.InstanceCpu = state.InstancePointer == IntPtr.Zero ? new byte[required] : null;
        return state.Instances;
    }

    public IBuffer EnsureTrails(int slot, int bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Slot state = _slots[slot];
        ulong required = Align((ulong)Math.Max(bytes, ParticleTrailVertex.SizeInBytes));
        if (state.Trails is not null && state.TrailCapacity >= required)
            return state.Trails;
        state.Trails?.Dispose();
        state.Trails = CreateBuffer(required, BufferUsage.Vertex);
        state.TrailCapacity = required;
        state.TrailPointer = TryMap(state.Trails);
        state.TrailCpu = state.TrailPointer == IntPtr.Zero ? new byte[required] : null;
        return state.Trails;
    }

    public unsafe void WriteInstances(int slot, int byteOffset, ReadOnlySpan<byte> data)
    {
        Slot state = _slots[slot];
        if (state.Instances is null)
            return;
        if (state.InstancePointer != IntPtr.Zero)
        {
            fixed (byte* source = data)
                Buffer.MemoryCopy(source, (byte*)state.InstancePointer + byteOffset, (long)(state.InstanceCapacity - (ulong)byteOffset), data.Length);
            return;
        }
        data.CopyTo(state.InstanceCpu!.AsSpan(byteOffset, data.Length));
        _device.UploadBufferData(state.Instances, data, (ulong)byteOffset);
    }

    public unsafe void WriteTrails(int slot, int byteOffset, ReadOnlySpan<byte> data)
    {
        Slot state = _slots[slot];
        if (state.Trails is null)
            return;
        if (state.TrailPointer != IntPtr.Zero)
        {
            fixed (byte* source = data)
                Buffer.MemoryCopy(source, (byte*)state.TrailPointer + byteOffset, (long)(state.TrailCapacity - (ulong)byteOffset), data.Length);
            return;
        }
        data.CopyTo(state.TrailCpu!.AsSpan(byteOffset, data.Length));
        _device.UploadBufferData(state.Trails, data, (ulong)byteOffset);
    }

    private IBuffer CreateBuffer(ulong size, BufferUsage usage, uint elementStride = 0) => _device.CreateBuffer(new BufferDescription
    {
        Size = size,
        Usage = usage | BufferUsage.TransferDestination,
        ElementStride = elementStride,
        Memory = MemoryUsage.CpuToGpu,
    });

    private static IntPtr TryMap(IBuffer buffer)
    {
        try
        {
            return buffer.Map();
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static ulong Align(ulong value) => (value + StagingAlignment - 1) & ~(StagingAlignment - 1);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (Slot slot in _slots)
            slot.Dispose();
    }
}