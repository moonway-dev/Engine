using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;

namespace Engine.Backends.Direct3D11;

internal static unsafe class D3D11Readback
{
    public static byte[]? Read(D3D11Device device, D3D11Texture texture, Size2D extent)
    {
        if (extent.Width <= 0 || extent.Height <= 0)
            return null;
        uint rows = texture.Format.Rows((uint)extent.Height);
        Texture2DDesc stagingDescription = new()
        {
            Width = (uint)extent.Width,
            Height = (uint)extent.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Map.Format(texture.Format),
            SampleDesc = new Silk.NET.DXGI.SampleDesc { Count = 1, Quality = 0 },
            Usage = Usage.Staging,
            BindFlags = 0,
            CPUAccessFlags = (uint)CpuAccessFlag.Read,
            MiscFlags = 0,
        };
        ID3D11Texture2D* stagingPointer = null;
        D3D11Map.Throw(device.DevicePointer->CreateTexture2D(&stagingDescription, (SubresourceData*)null, &stagingPointer),
            "CreateTexture2D (readback)");
        ComPtr<ID3D11Texture2D> staging = default;
        staging.Handle = stagingPointer;
        try
        {
            ID3D11DeviceContext1* context = device.ContextPointer;
            context->CopyResource((ID3D11Resource*)staging.Handle, texture.Resource);
            MappedSubresource mapped = default;
            D3D11Map.Throw(context->Map((ID3D11Resource*)staging.Handle, 0, Silk.NET.Direct3D11.Map.Read, 0, &mapped), "Map readback");
            try
            {
                byte[] pixels = new byte[checked((int)texture.Format.SizeBytes((uint)extent.Width, (uint)extent.Height))];
                int rowBytes = checked((int)texture.Format.RowBytes((uint)extent.Width));
                for (int row = 0; row < rows; row++)
                {
                    Span<byte> source = new Span<byte>((byte*)mapped.PData + (nint)row * mapped.RowPitch, rowBytes);
                    source.CopyTo(pixels.AsSpan(row * rowBytes, rowBytes));
                }
                return pixels;
            }
            finally
            {
                context->Unmap((ID3D11Resource*)staging.Handle, 0);
            }
        }
        finally
        {
            staging.Dispose();
        }
    }
}

internal sealed unsafe class D3D11DebugMessages : IDisposable
{
    private ComPtr<ID3D11InfoQueue> _queue;

    public void Attach(ComPtr<ID3D11Device1> device)
    {
        Guid id = typeof(ID3D11InfoQueue).GUID;
        IntPtr result = 0;
        delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int> query =
            (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)device.Handle)[0];
        if (query((IntPtr)device.Handle, &id, &result) >= 0 && result != 0)
            _queue.Handle = (ID3D11InfoQueue*)result;
    }

    public void Dump()
    {
        if (_queue.Handle is null)
            return;
        ulong total = _queue.GetNumStoredMessages();
        int shown = 0;
        for (ulong offset = 0; offset < total && shown < 60; offset++)
        {
            ulong index = total - 1 - offset;
            UIntPtr size = 0;
            _queue.GetMessageA(index, (Message*)null, &size);
            if ((nuint)size == 0)
                continue;
            byte[] buffer = new byte[(int)size];
            fixed (byte* pointer = buffer)
            {
                UIntPtr actual = size;
                _queue.GetMessageA(index, (Message*)pointer, &actual);
                Message* message = (Message*)pointer;
                string text = message->PDescription == null
                    ? string.Empty
                    : Marshal.PtrToStringUTF8((IntPtr)message->PDescription) ?? string.Empty;
                if (message->Severity <= MessageSeverity.Warning)
                {
                    Console.Error.WriteLine($"[d3d11:{message->Severity}] {text.TrimEnd()}");
                    shown++;
                }
            }
        }
        _queue.ClearStoredMessages();
    }

    public void Dispose() => _queue.Dispose();
}
