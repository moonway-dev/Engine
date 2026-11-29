using System.Runtime.InteropServices;

namespace Engine.Platform;

internal static unsafe class Win32Taskbar
{
    private static readonly Guid AppUserModelFormat = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly Guid PropertyStoreInterface = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    public static void SetIdentity(nint window, WindowTaskbarIdentity identity, string title)
    {
        if (window == 0)
            return;
        bool initialized = CoInitializeEx(0, 2) >= 0;
        try
        {
            if (SHGetPropertyStoreForWindow(window, in PropertyStoreInterface, out nint store) < 0 || store == 0)
                return;
            try
            {
                void** methods = *(void***)store;
                var set = (delegate* unmanaged[Stdcall]<nint, PropertyKey*, PropertyValue*, int>)methods[6];
                var commit = (delegate* unmanaged[Stdcall]<nint, int>)methods[7];
                if (SetString(2, identity.RelaunchCommand) && SetString(3, identity.IconResource) && SetString(4, title) && SetString(5, identity.AppId))
                    _ = commit(store);

                bool SetString(uint id, string text)
                {
                    fixed (char* data = text)
                    {
                        PropertyKey key = new() { Format = AppUserModelFormat, Id = id };
                        PropertyValue value = new() { Type = 31, String = (nint)data };
                        return set(store, &key, &value) >= 0;
                    }
                }
            }
            finally
            {
                Marshal.Release(store);
            }
        }
        finally
        {
            if (initialized)
                CoUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyValue
    {
        public ushort Type;
        private ushort _reserved1;
        private ushort _reserved2;
        private ushort _reserved3;
        public nint String;
        private nint _reservedUnion;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint window, in Guid iid, out nint store);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}
