using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scada.Server.Services;

public sealed record ProjectAcceptanceSystemMetrics(
    double CpuPercent,
    int ProcessorCount,
    long MemoryTotalBytes,
    long MemoryAvailableBytes,
    long DataDiskTotalBytes,
    long DataDiskFreeBytes,
    long HistoryDiskTotalBytes,
    long HistoryDiskFreeBytes);

public interface IProjectAcceptanceSystemProbe
{
    ProjectAcceptanceSystemMetrics Capture(string dataRoot, string historyRoot);
}

/// <summary>
/// 轻量系统资源探针：CPU 取当前服务进程在 120ms 采样窗口内的占用（归一化到全部核心），
/// 内存优先读取操作系统可用/总量，磁盘取数据目录与历史目录所在卷的剩余空间。
/// 只做只读采样，不创建或修改任何文件。
/// </summary>
public sealed class ProjectAcceptanceSystemProbe : IProjectAcceptanceSystemProbe
{
    public ProjectAcceptanceSystemMetrics Capture(string dataRoot, string historyRoot)
    {
        var cpu = SampleProcessCpu();
        var (memoryTotal, memoryAvailable) = ReadMemory();
        var (dataTotal, dataFree) = ReadDisk(dataRoot);
        var (historyTotal, historyFree) = ReadDisk(historyRoot);
        return new ProjectAcceptanceSystemMetrics(
            cpu, Environment.ProcessorCount, memoryTotal, memoryAvailable,
            dataTotal, dataFree, historyTotal, historyFree);
    }

    private static double SampleProcessCpu()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var beforeCpu = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            Thread.Sleep(120);
            process.Refresh();
            var afterCpu = process.TotalProcessorTime;
            watch.Stop();
            var elapsedMs = Math.Max(watch.Elapsed.TotalMilliseconds, 1);
            var cpuMs = Math.Max(0, (afterCpu - beforeCpu).TotalMilliseconds);
            var cores = Math.Max(Environment.ProcessorCount, 1);
            return Math.Round(Math.Clamp(cpuMs / (elapsedMs * cores) * 100d, 0, 100), 1);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static (long Total, long Available) ReadMemory()
    {
        try
        {
            if (OperatingSystem.IsWindows() && TryGlobalMemoryStatus(out var status))
            {
                return ((long)Math.Min(status.ullTotalPhys, long.MaxValue), (long)Math.Min(status.ullAvailPhys, long.MaxValue));
            }
            if (File.Exists("/proc/meminfo"))
            {
                long totalKb = 0, availableKb = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) totalKb = ParseMemInfoKb(line);
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) availableKb = ParseMemInfoKb(line);
                }
                if (totalKb > 0) return (totalKb * 1024, Math.Max(0, availableKb) * 1024);
            }
        }
        catch (Exception)
        {
            // 读取失败时回退到 GC 视角的可用内存。
        }
        var info = GC.GetGCMemoryInfo();
        var total = info.TotalAvailableMemoryBytes;
        var used = Math.Min(info.MemoryLoadBytes, total);
        return (total, Math.Max(0, total - used));
    }

    private static long ParseMemInfoKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kb) ? kb : 0;
    }

    private static (long Total, long Free) ReadDisk(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root)) return (0, 0);
            var drive = new DriveInfo(root);
            return drive.IsReady ? (drive.TotalSize, drive.AvailableFreeSpace) : (0, 0);
        }
        catch (Exception)
        {
            return (0, 0);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GlobalMemoryStatusEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusExNative(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    private static bool TryGlobalMemoryStatus(out MemoryStatusEx status)
    {
        status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusExNative(ref status);
    }
}