using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RgFanboy.Discovery;

internal readonly record struct CpuTimes(long Idle, long Kernel, long User);

internal sealed class CpuDisplayMetrics
{
    private readonly ProcessorPowerInformation[] processors;

    internal CpuDisplayMetrics()
    {
        uint count = GetActiveProcessorCount(ushort.MaxValue);
        if (count is 0 or > 64)
            throw new InvalidOperationException("Display CPU telemetry requires a system with 1–64 logical processors.");
        processors = new ProcessorPowerInformation[count];
    }

    internal static CpuTimes ReadTimes()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new(idle, kernel, user);
    }

    internal static int? CpuLoad(CpuTimes before, CpuTimes after)
    {
        long idle = after.Idle - before.Idle;
        long kernel = after.Kernel - before.Kernel;
        long user = after.User - before.User;
        long total = kernel + user;
        return idle >= 0 && kernel >= idle && user >= 0 && total > 0
            ? (int)Math.Round(100d * (total - idle) / total)
            : null;
    }

    internal int ReadClock()
    {
        const int ProcessorInformation = 11;
        uint size = checked((uint)(processors.Length * Marshal.SizeOf<ProcessorPowerInformation>()));
        int status = CallNtPowerInformation(ProcessorInformation, 0, 0, processors, size);
        if (status != 0 || processors.Any(processor => processor.CurrentMhz is 0 or > 9999))
            throw new InvalidOperationException("Windows did not provide a usable CPU clock reading.");
        return (int)Math.Round(processors.Average(processor => processor.CurrentMhz));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        internal uint Number;
        internal uint MaxMhz;
        internal uint CurrentMhz;
        internal uint MhzLimit;
        internal uint MaxIdleState;
        internal uint CurrentIdleState;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CallNtPowerInformation(int level, nint input, uint inputSize,
        [Out] ProcessorPowerInformation[] output, uint outputSize);
}
