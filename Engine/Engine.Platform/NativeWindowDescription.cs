using Engine.Mathematics;

namespace Engine.Platform;

public readonly struct NativeWindowDescription
{
    public required NativeHandle Handle { get; init; }

    public required Size2D ClientSize { get; init; }

    public VulkanSurfaceSource? VulkanSurface { get; init; }
}

public readonly struct VulkanSurfaceSource
{
    public required IReadOnlyList<string> RequiredInstanceExtensions { get; init; }

    public required Func<nint, ulong> CreateSurface { get; init; }
}
