using System.Runtime.InteropServices;

namespace TheShutdownButton;

internal sealed class PerformanceCounters : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint FormatDouble = 0x00000200;
    private const uint NoCapAt100 = 0x00008000;
    private readonly IntPtr query;

    public PerformanceCounters()
    {
        PdhOpenQuery(null, UIntPtr.Zero, out query);
    }

    public IntPtr Add(string path) =>
        query != IntPtr.Zero && PdhAddEnglishCounter(query, path, UIntPtr.Zero, out var counter) == 0
            ? counter
            : IntPtr.Zero;

    public bool Collect() => query != IntPtr.Zero && PdhCollectQueryData(query) == 0;

    public static double? Read(IntPtr counter)
    {
        if (counter != IntPtr.Zero && PdhGetFormattedCounterValue(counter, FormatDouble | NoCapAt100, IntPtr.Zero, out var value) == 0
            && value.IsValid)
        {
            return value.Value;
        }

        return null;
    }

    public static List<(string Name, double Value)> ReadInstances(IntPtr counter)
    {
        var values = new List<(string Name, double Value)>();
        if (counter == IntPtr.Zero)
        {
            return values;
        }

        int bytes = 0;
        if (PdhGetFormattedCounterArray(counter, FormatDouble | NoCapAt100, ref bytes, out _, IntPtr.Zero) != MoreData)
        {
            return values;
        }

        // Processes can start between the sizing call and the read.
        for (var attempt = 0; attempt < 3 && bytes > 0; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                uint result = PdhGetFormattedCounterArray(counter, FormatDouble | NoCapAt100, ref bytes, out int count, buffer);
                if (result == MoreData)
                {
                    continue;
                }

                if (result == 0)
                {
                    int itemSize = Marshal.SizeOf<CounterItem>();
                    for (int i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i * itemSize));
                        if (item.Reading.IsValid && Marshal.PtrToStringUni(item.Name) is { } name)
                        {
                            values.Add((name, item.Reading.Value));
                        }
                    }
                }

                break;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return values;
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero)
        {
            PdhCloseQuery(query);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;

        public readonly bool IsValid => Status <= 1 && double.IsFinite(Value) && Value >= 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public CounterValue Reading;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? dataSource, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref int bufferSize, out int itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
