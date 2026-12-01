using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace TheShutdownButton;

internal sealed class PerformanceMonitor : IDisposable
{
    private readonly PerformanceCounters counters = new();
    private readonly IntPtr cpuCounter;
    private readonly IntPtr gpuCounter;
    private readonly IntPtr vramCounter;
    private readonly IntPtr diskReadCounter;
    private readonly IntPtr diskWriteCounter;
    private readonly Dictionary<string, ulong> vramCapacities;
    private Dictionary<string, NetworkBytes> previousNetwork = [];
    private long previousNetworkTimestamp;

    public PerformanceMonitor()
    {
        cpuCounter = counters.Add(@"\Processor Information(_Total)\% Processor Time");
        gpuCounter = counters.Add(@"\GPU Engine(*)\Utilization Percentage");
        vramCounter = counters.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        diskReadCounter = counters.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        diskWriteCounter = counters.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        vramCapacities = GraphicsAdapters.ReadDedicatedMemory();
    }

    public PerformanceSnapshot Sample()
    {
        var collected = counters.Collect();
        var cpu = collected ? ClampPercent(PerformanceCounters.Read(cpuCounter)) : null;
        var gpu = collected ? ReadGpuUsage() : null;
        var vram = collected ? ReadVram() : default;
        var diskRead = collected ? PerformanceCounters.Read(diskReadCounter) : null;
        var diskWrite = collected ? PerformanceCounters.Read(diskWriteCounter) : null;
        var storage = ReadStorage();
        var network = ReadNetwork();

        return new PerformanceSnapshot(cpu, gpu, ReadRam(), vram.Used, vram.Total,
            diskRead, diskWrite, storage.Capacity, storage.Volumes, network.Receive, network.Send);
    }

    private double? ReadGpuUsage()
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in PerformanceCounters.ReadInstances(gpuCounter))
        {
            // Each process reports its share of an engine. Drop the PID and sum by engine.
            int adapterStart = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            if (adapterStart >= 0)
            {
                var engine = name[adapterStart..];
                engines[engine] = engines.GetValueOrDefault(engine) + value;
            }
        }

        return engines.Count > 0 ? ClampPercent(engines.Values.Max()) : null;
    }

    private (double? Used, double? Total) ReadVram()
    {
        var usage = PerformanceCounters.ReadInstances(vramCounter);
        if (usage.Count == 0)
        {
            return (null, null);
        }

        var measuredAdapters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double used = 0;
        double total = 0;
        bool hasUnknownCapacity = false;
        foreach (var (name, value) in usage)
        {
            int physicalIndex = name.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
            string adapter = physicalIndex >= 0 ? name[..physicalIndex] : name;
            used += value;
            if (vramCapacities.TryGetValue(adapter, out var capacity))
            {
                if (measuredAdapters.Add(adapter))
                {
                    total += capacity;
                }
            }
            else if (value > 0)
            {
                hasUnknownCapacity = true;
            }
        }

        return (used, total > 0 && !hasUnknownCapacity ? total : null);
    }

    private static Capacity? ReadRam()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0
            ? new Capacity(status.TotalPhysical - status.AvailablePhysical, status.TotalPhysical)
            : null;
    }

    private static (Capacity? Capacity, List<StorageVolume> Volumes) ReadStorage()
    {
        var volumes = new List<StorageVolume>();
        double total = 0;
        double free = 0;
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    var capacity = drive.TotalSize;
                    var available = drive.TotalFreeSpace;
                    total += capacity;
                    free += available;
                    volumes.Add(new StorageVolume(drive.Name, available, capacity));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The volume can become unavailable between enumeration and reading its size.
            }
        }

        return (total > 0 ? new Capacity(Math.Max(0, total - free), total) : null, volumes);
    }

    private (double? Receive, double? Send) ReadNetwork()
    {
        var current = new Dictionary<string, NetworkBytes>();
        int activeCount = 0;
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up
                    || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                activeCount++;
                try
                {
                    var statistics = adapter.GetIPStatistics();
                    current[adapter.Id] = new NetworkBytes(statistics.BytesReceived, statistics.BytesSent);
                }
                catch (NetworkInformationException)
                {
                }
            }
        }
        catch (NetworkInformationException)
        {
            return (null, null);
        }

        double receiveDelta = 0;
        double sendDelta = 0;
        bool hasComparison = false;
        foreach (var (id, currentBytes) in current)
        {
            if (previousNetwork.TryGetValue(id, out var previousBytes))
            {
                receiveDelta += Math.Max(0, currentBytes.Receive - previousBytes.Receive);
                sendDelta += Math.Max(0, currentBytes.Send - previousBytes.Send);
                hasComparison = true;
            }
        }

        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(previousNetworkTimestamp, now).TotalSeconds;
        previousNetwork = current;
        previousNetworkTimestamp = now;
        if (activeCount == 0)
        {
            return (0, 0);
        }

        return hasComparison && seconds > 0 ? (receiveDelta / seconds, sendDelta / seconds) : (null, null);
    }

    private static double? ClampPercent(double? value) => value is { } percent ? Math.Clamp(percent, 0, 100) : null;

    public void Dispose() => counters.Dispose();

    private readonly record struct NetworkBytes(long Receive, long Send);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

internal sealed record Capacity(double Used, double Total)
{
    public double Percent => Math.Clamp(100 * Used / Total, 0, 100);
}

internal sealed record StorageVolume(string Name, long Free, long Total);

internal sealed record PerformanceSnapshot(
    double? Cpu, double? Gpu, Capacity? Ram, double? VramUsed, double? VramTotal,
    double? DiskRead, double? DiskWrite, Capacity? Storage, IReadOnlyList<StorageVolume> Volumes,
    double? NetworkReceive, double? NetworkSend)
{
    public double? VramPercent => VramUsed is { } used && VramTotal is { } total
        ? Math.Clamp(100 * used / total, 0, 100)
        : null;
}
