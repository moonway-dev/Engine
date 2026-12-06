using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

internal sealed class SkinPalette : IDisposable
{
    public const int MaxJoints = 65536;

    private readonly Matrix4x4[] _matrices;
    private bool _disposed;

    public SkinPalette(IDevice device, int jointCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(jointCount);
        if (jointCount > MaxJoints)
            throw new ArgumentOutOfRangeException(nameof(jointCount), $"A skin palette supports at most {MaxJoints} joints.");
        Device = device;
        JointCount = jointCount;
        _matrices = new Matrix4x4[jointCount];
        Array.Fill(_matrices, Matrix4x4.Identity);
        Buffer = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)jointCount * (ulong)Marshal.SizeOf<Matrix4x4>(),
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            ElementStride = (uint)Marshal.SizeOf<Matrix4x4>(),
            Memory = MemoryUsage.CpuToGpu,
        });
        Dirty = true;
    }

    public IDevice Device { get; }

    public IBuffer Buffer { get; }

    public bool HasValues { get; private set; }

    public Matrix4x4 PeekMatrix(int index) => index >= 0 && index < _matrices.Length ? _matrices[index] : default;

    public int JointCount { get; }

    public ulong ByteSize => (ulong)JointCount * (ulong)Marshal.SizeOf<Matrix4x4>();

    public bool Dirty { get; private set; }

    public void SetMatrices(ReadOnlySpan<Matrix4x4> matrices)
    {
        int count = Math.Min(matrices.Length, _matrices.Length);
        for (int index = 0; index < count; index++)
        {
            if (_matrices[index] != matrices[index])
                Dirty = true;
            _matrices[index] = matrices[index];
        }
        if (count > 0)
            HasValues = true;
        if (count < _matrices.Length)
            Dirty = true;
    }

    public void Upload()
    {
        if (!Dirty)
            return;
        Device.UploadBufferData(Buffer, MemoryMarshal.AsBytes(_matrices.AsSpan()));
        Dirty = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Buffer.Dispose();
    }
}
