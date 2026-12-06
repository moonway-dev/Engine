using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal static unsafe class D3D12RootSignatureSerializer
{
    [DllImport("d3d12.dll", ExactSpelling = true)]
    private static extern int D3D12SerializeRootSignature(RootSignatureDesc* description, D3DRootSignatureVersion version, IntPtr* blob, IntPtr* errorBlob);

    public static byte[] Serialize(ref RootSignatureDesc description)
    {
        IntPtr blob = 0;
        IntPtr error = 0;
        fixed (RootSignatureDesc* descriptionPointer = &description)
        {
            int result = D3D12SerializeRootSignature(descriptionPointer, D3DRootSignatureVersion.Version1, &blob, &error);
            if (result < 0)
            {
                string message = error != 0 ? ReadBlob(error) : string.Empty;
                Release(error);
                throw new D3D12Exception($"D3D12SerializeRootSignature failed with HRESULT 0x{result:X8}. {message}");
            }
        }
        try
        {
            return ReadBlobBytes(blob);
        }
        finally
        {
            Release(blob);
        }
    }

    private static byte[] ReadBlobBytes(IntPtr blob)
    {
        IntPtr virtualTable = Marshal.ReadIntPtr(blob);
        delegate* unmanaged[Stdcall]<IntPtr, void*> getBufferPointer = (delegate* unmanaged[Stdcall]<IntPtr, void*>)*(IntPtr*)(virtualTable + 3 * sizeof(IntPtr));
        delegate* unmanaged[Stdcall]<IntPtr, nuint> getBufferSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)*(IntPtr*)(virtualTable + 4 * sizeof(IntPtr));
        void* pointer = getBufferPointer(blob);
        nuint size = getBufferSize(blob);
        byte[] data = new byte[(int)size];
        fixed (byte* destination = data)
            Buffer.MemoryCopy(pointer, destination, size, size);
        return data;
    }

    private static string ReadBlob(IntPtr blob) => Encoding.UTF8.GetString(ReadBlobBytes(blob)).TrimEnd('\0');

    private static void Release(IntPtr blob)
    {
        if (blob == 0)
            return;
        IntPtr virtualTable = Marshal.ReadIntPtr(blob);
        delegate* unmanaged[Stdcall]<IntPtr, uint> release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)*(IntPtr*)(virtualTable + 2 * sizeof(IntPtr));
        release(blob);
    }
}