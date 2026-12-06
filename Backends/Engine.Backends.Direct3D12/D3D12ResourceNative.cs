using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal static unsafe class D3D12ResourceNative
{
    private const int MapIndex = 8;
    private const int UnmapIndex = 9;
    private const int GpuAddressIndex = 11;

    public static int Map(ComPtr<ID3D12Resource> resource, uint subresource, void** data)
    {
        ID3D12Resource* self = resource.Handle;
        delegate* unmanaged[Stdcall]<ID3D12Resource*, uint, void*, void**, int> map =
            (delegate* unmanaged[Stdcall]<ID3D12Resource*, uint, void*, void**, int>)(*(void***)self)[MapIndex];
        return map(self, subresource, null, data);
    }

    public static void Unmap(ComPtr<ID3D12Resource> resource, uint subresource)
    {
        ID3D12Resource* self = resource.Handle;
        delegate* unmanaged[Stdcall]<ID3D12Resource*, uint, void*, void> unmap =
            (delegate* unmanaged[Stdcall]<ID3D12Resource*, uint, void*, void>)(*(void***)self)[UnmapIndex];
        unmap(self, subresource, null);
    }

    public static ulong GetGpuVirtualAddress(ComPtr<ID3D12Resource> resource)
    {
        ID3D12Resource* self = resource.Handle;
        delegate* unmanaged[Stdcall]<ID3D12Resource*, ulong> address =
            (delegate* unmanaged[Stdcall]<ID3D12Resource*, ulong>)(*(void***)self)[GpuAddressIndex];
        return address(self);
    }
}
