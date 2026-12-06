using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal static unsafe class D3D12Debug
{
    private static readonly Guid DebugInterfaceId = typeof(ID3D12Debug).GUID;
    private static readonly Guid InfoQueueId = typeof(ID3D12InfoQueue).GUID;
    private static ComPtr<ID3D12InfoQueue> _queue;

    [DllImport("d3d12.dll", ExactSpelling = true)]
    private static extern int D3D12GetDebugInterface(Guid* riid, IntPtr* debugInterface);

    public static void Enable()
    {
        IntPtr debug = 0;
        Guid id = DebugInterfaceId;
        int hr = D3D12GetDebugInterface(&id, &debug);
        if (hr < 0 || debug == 0)
            return;
        try
        {
            delegate* unmanaged[Stdcall]<IntPtr, void> enable = (delegate* unmanaged[Stdcall]<IntPtr, void>)(*(void***)debug)[3];
            enable(debug);
        }
        finally
        {
            Release(debug);
        }
    }

    public static void Attach(IntPtr device)
    {
        if (device == 0)
            return;
        IntPtr result = 0;
        Guid id = InfoQueueId;
        delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int> query =
            (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)device)[0];
        if (query(device, &id, &result) >= 0 && result != 0)
            _queue = new ComPtr<ID3D12InfoQueue>((ID3D12InfoQueue*)result);
    }

    public static void Dump()
    {
        if (_queue.Handle is null)
            return;
        ulong total = _queue.GetNumStoredMessages();
        int shown = 0;
        for (ulong offset = 0; offset < total && shown < 100; offset++)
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
                string text = message->PDescription == null ? string.Empty : Marshal.PtrToStringUTF8((IntPtr)message->PDescription) ?? string.Empty;
                if (message->Severity <= MessageSeverity.Error)
                {
                    Console.Error.WriteLine($"[d3d12-debug:{message->Severity}] {text.TrimEnd()}");
                    shown++;
                }
            }
        }
        _queue.ClearStoredMessages();
    }

    private static void Release(IntPtr objectPointer)
    {
        delegate* unmanaged[Stdcall]<IntPtr, uint> release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)objectPointer)[2];
        release(objectPointer);
    }
}
