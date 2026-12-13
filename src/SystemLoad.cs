using System;
using System.Runtime.InteropServices;

namespace AIAnnounce;

// Whole-machine CPU and memory for the header. CPU is the busy share of all cores between two
// samples (GetSystemTimes), so the first call has nothing to compare with and reports no CPU.
sealed class SystemLoad
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    // Snapshots can come milliseconds apart when session files change in a burst; a delta that
    // short is mostly noise, so the last reading stands until enough time has passed.
    static readonly TimeSpan MinWindow = TimeSpan.FromMilliseconds(700);
    long lastIdle, lastTotal;
    DateTime lastAt;
    double? cpu;

    public SystemSample? Sample(DateTime now)
    {
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;  // kernel time includes idle time
            if (lastAt == default) (lastIdle, lastTotal, lastAt) = (idle, total, now);
            else if (now - lastAt >= MinWindow)
            {
                cpu = Busy(lastIdle, lastTotal, idle, total) ?? cpu;
                (lastIdle, lastTotal, lastAt) = (idle, total, now);
            }
        }
        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref memory) || memory.TotalPhys == 0) return cpu is double c ? new SystemSample(c, 0, 0) : null;
        return new SystemSample(cpu, memory.TotalPhys - memory.AvailPhys, memory.TotalPhys);
    }

    internal static double? Busy(long idleBefore, long totalBefore, long idle, long total)
    {
        long span = total - totalBefore;
        if (span <= 0) return null;
        return Math.Clamp(100.0 * (span - (idle - idleBefore)) / span, 0, 100);
    }
}
