using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Scada.Core.Scripting;

namespace Scada.Engine.Calculations;

internal static class ScriptWorkerJob
{
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitProcessTime = 0x00000002;
    private const uint JobObjectLimitJobTime = 0x00000004;
    private const uint JobObjectLimitProcessMemory = 0x00000100;
    private const uint JobObjectLimitJobMemory = 0x00000200;
    private const uint JobObjectLimitDieOnUnhandledException = 0x00000400;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectBasicUiRestrictions = 4;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectUiLimitAll = 0x000000FF;

    public static IDisposable Attach(Process process, int memoryMb, long lifetimeCpuMs = 600_000, int maxChildProcesses = 0)
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var memoryBytes = (ulong)Math.Clamp(memoryMb, 128, 2048) * 1024UL * 1024UL;
            var cpuTicks = (long)Math.Clamp(lifetimeCpuMs, 1_000, 3_600_000) * TimeSpan.TicksPerMillisecond;
            var information = new ExtendedLimitInformation
            {
                BasicLimitInformation = new()
                {
                    PerProcessUserTimeLimit = cpuTicks,
                    PerJobUserTimeLimit = cpuTicks,
                    LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitProcessMemory | JobObjectLimitJobMemory
                        | JobObjectLimitActiveProcess | JobObjectLimitProcessTime | JobObjectLimitJobTime
                        | JobObjectLimitDieOnUnhandledException,
                    // 根 Worker 也计入 ActiveProcessLimit；默认 0 子进程时该值固定为 1。
                    ActiveProcessLimit = (uint)Math.Clamp(1 + maxChildProcesses, 1, CSharpScriptLimits.MaxChildProcesses + 1)
                },
                ProcessMemoryLimit = (UIntPtr)memoryBytes,
                JobMemoryLimit = (UIntPtr)memoryBytes
            };
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref information, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var ui = new BasicUiRestrictions { UIRestrictionsClass = JobObjectUiLimitAll };
            if (!SetInformationJobObject(handle, JobObjectBasicUiRestrictions, ref ui, (uint)Marshal.SizeOf<BasicUiRestrictions>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!AssignProcessToJobObject(handle, process.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicUiRestrictions
    {
        public uint UIRestrictionsClass;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedLimitInformation information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref BasicUiRestrictions information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
