using System.Runtime.InteropServices;

namespace TheShutdownButton;

internal static class GraphicsAdapters
{
    private const uint RemoteAdapter = 1;
    private const uint SoftwareAdapter = 2;

    public static Dictionary<string, ulong> ReadDedicatedMemory()
    {
        var devices = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var factoryId = typeof(IDxgiFactory1).GUID;
        if (CreateDXGIFactory1(in factoryId, out var factory) < 0)
        {
            return devices;
        }

        try
        {
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0; i++)
            {
                try
                {
                    if (adapter.GetDesc1(out var description) == 0 && (description.Flags & (RemoteAdapter | SoftwareAdapter)) == 0)
                    {
                        string key = $"luid_0x{description.LuidHigh:X8}_0x{description.LuidLow:X8}";
                        devices[key] = description.DedicatedVideoMemory.ToUInt64();
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(adapter);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }

        return devices;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IDxgiFactory1 factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Name;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSystemId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public uint LuidLow;
        public uint LuidHigh;
        public uint Flags;
    }

    // Unused inherited methods are declared to preserve the native COM vtable layout.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiFactory1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumAdapters();
        void MakeWindowAssociation();
        void GetWindowAssociation();
        void CreateSwapChain();
        void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDxgiAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiAdapter1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumOutputs();
        void GetDesc();
        void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out AdapterDescription description);
    }
}
