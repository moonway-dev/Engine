using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal static unsafe class D3D12FenceNative
{
    public static void SetEventOnCompletion(ComPtr<ID3D12Fence> fence, ulong value, IntPtr handle)
    {
        ID3D12Fence* self = fence.Handle;
        delegate* unmanaged[Stdcall]<ID3D12Fence*, ulong, void*, int> setEvent =
            (delegate* unmanaged[Stdcall]<ID3D12Fence*, ulong, void*, int>)(*(void***)self)[9];
        D3D12Map.Throw(setEvent(self, value, (void*)handle), "SetEventOnCompletion");
    }
}
