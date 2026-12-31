using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PulseLab.Core;

namespace PulseLab.Windows.System;

/// <summary>
/// Samples what the PC was doing between two moments: overall CPU busy (GetSystemTimes), PDH
/// % DPC / % Interrupt / % Privileged time (English counter names, no admin rights), PulseLab's own
/// CPU time and the busiest other programs. It is saved with a run and does not enter the score. A counter
/// that Windows does not offer stays empty.
/// <para>Windows works out CPU times by looking who runs at each clock tick. PulseLab wakes up with every report, which can be in
/// step with those ticks, and then gets far too much or too little. Its own time is therefore taken from the CPU cycles it used.</para>
/// </summary>
public sealed class PcActivitySampler
{
    private const uint PdhFmtDouble = 0x00000200;

    private readonly ulong _idle0;
    private readonly ulong _kernel0;
    private readonly ulong _user0;
    private readonly ulong _cycles0;
    private readonly long _startedTicks;
    private readonly Dictionary<int, (string Name, TimeSpan Cpu)> _processes0;
    private readonly IntPtr _query;
    private readonly IntPtr _dpcCounter;
    private readonly IntPtr _interruptCounter;
    private readonly IntPtr _privilegedCounter;

    private PcActivitySampler(
        ulong idle,
        ulong kernel,
        ulong user,
        ulong cycles,
        long started,
        Dictionary<int, (string Name, TimeSpan Cpu)> processes,
        IntPtr query,
        IntPtr dpcCounter,
        IntPtr interruptCounter,
        IntPtr privilegedCounter)
    {
        _idle0 = idle;
        _kernel0 = kernel;
        _user0 = user;
        _cycles0 = cycles;
        _startedTicks = started;
        _processes0 = processes;
        _query = query;
        _dpcCounter = dpcCounter;
        _interruptCounter = interruptCounter;
        _privilegedCounter = privilegedCounter;
    }

    public static PcActivitySampler? Start()
    {
        try
        {
            if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
            {
                return null;
            }

            IntPtr query = IntPtr.Zero;
            IntPtr dpc = IntPtr.Zero;
            IntPtr interrupt = IntPtr.Zero;
            IntPtr privileged = IntPtr.Zero;
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out query) == 0)
                {
                    if (PdhAddEnglishCounterW(query, @"\Processor(_Total)\% DPC Time", IntPtr.Zero, out dpc) != 0)
                    {
                        dpc = IntPtr.Zero;
                    }

                    if (PdhAddEnglishCounterW(query, @"\Processor(_Total)\% Interrupt Time", IntPtr.Zero, out interrupt) != 0)
                    {
                        interrupt = IntPtr.Zero;
                    }

                    if (PdhAddEnglishCounterW(query, @"\Processor(_Total)\% Privileged Time", IntPtr.Zero, out privileged) != 0)
                    {
                        privileged = IntPtr.Zero;
                    }

                    if (dpc == IntPtr.Zero && interrupt == IntPtr.Zero && privileged == IntPtr.Zero)
                    {
                        PdhCloseQuery(query);
                        query = IntPtr.Zero;
                    }
                    else
                    {
                        PdhCollectQueryData(query);
                    }
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                if (query != IntPtr.Zero)
                {
                    PdhCloseQuery(query);
                }

                query = dpc = interrupt = privileged = IntPtr.Zero;
            }

            return new PcActivitySampler(
                ToUlong(idle),
                ToUlong(kernel),
                ToUlong(user),
                OwnCycles(),
                Stopwatch.GetTimestamp(),
                SnapshotProcesses(),
                query,
                dpc,
                interrupt,
                privileged);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    public PcActivity? Stop()
    {
        try
        {
            if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user))
            {
                return null;
            }

            double dIdle = ToUlong(idle) - _idle0;
            double dKernel = ToUlong(kernel) - _kernel0;
            double dUser = ToUlong(user) - _user0;
            double total = dKernel + dUser; // kernel time already includes idle time
            double busyPercent = total > 0 ? Math.Clamp((total - dIdle) / total * 100.0, 0.0, 100.0) : 0.0;
            double seconds = (Stopwatch.GetTimestamp() - _startedTicks) / (double)Stopwatch.Frequency;
            double processMs = (OwnCycles() - _cycles0) / CyclesPerMs();

            double? dpcPercent = null;
            double? interruptPercent = null;
            double? privilegedPercent = null;
            if (_query != IntPtr.Zero)
            {
                try
                {
                    if (PdhCollectQueryData(_query) == 0)
                    {
                        dpcPercent = ReadCounter(_dpcCounter);
                        interruptPercent = ReadCounter(_interruptCounter);
                        privilegedPercent = ReadCounter(_privilegedCounter);
                    }
                }
                finally
                {
                    PdhCloseQuery(_query);
                }
            }

            List<ProcessCpuInfo>? topProcesses = null;
            if (_processes0.Count > 0)
            {
                int self = Environment.ProcessId;
                Dictionary<int, (string Name, TimeSpan Cpu)> now = SnapshotProcesses();
                var deltas = new List<(string Name, double CpuMs)>();
                foreach ((int id, (string name, TimeSpan cpu)) in now)
                {
                    if (id == self || !_processes0.TryGetValue(id, out (string Name, TimeSpan Cpu) before))
                    {
                        continue;
                    }

                    double deltaMs = (cpu - before.Cpu).TotalMilliseconds;
                    if (deltaMs > 0.5 && !string.IsNullOrWhiteSpace(name))
                    {
                        deltas.Add((name, deltaMs));
                    }
                }

                topProcesses = deltas
                    .OrderByDescending(static d => d.CpuMs)
                    .ThenBy(static d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(4)
                    .Select(static d => new ProcessCpuInfo(d.Name, Math.Round(d.CpuMs, 1)))
                    .ToList();
            }

            return new PcActivity(
                Math.Round(busyPercent, 1),
                Math.Round(Math.Max(0.0, processMs), 1),
                Math.Round(Math.Max(0.0, seconds), 2),
                dpcPercent is double d ? Math.Round(d, 2) : null,
                interruptPercent is double i ? Math.Round(i, 2) : null,
                privilegedPercent is double p ? Math.Round(p, 2) : null,
                topProcesses);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static ulong OwnCycles() => QueryProcessCycleTime(GetCurrentProcess(), out ulong cycles) ? cycles : throw new Win32Exception();

    /// <summary>Keeps the CPU busy for ten milliseconds, so only after the recording. An interruption makes a try too small.</summary>
    private static double CyclesPerMs()
    {
        double best = 0;
        for (int i = 0; i < 5; i++)
        {
            QueryThreadCycleTime(GetCurrentThread(), out ulong before);
            long started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 2) { }
            QueryThreadCycleTime(GetCurrentThread(), out ulong after);
            best = Math.Max(best, (after - before) / Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        return best > 0 ? best : throw new InvalidOperationException("No CPU cycles were counted.");
    }

    private static double? ReadCounter(IntPtr counter)
    {
        if (counter == IntPtr.Zero)
        {
            return null;
        }

        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out PDH_FMT_COUNTERVALUE value) != 0 || value.CStatus != 0)
        {
            return null;
        }

        if (double.IsNaN(value.DoubleValue) || double.IsInfinity(value.DoubleValue))
        {
            return null;
        }

        return Math.Clamp(value.DoubleValue, 0.0, 100.0);
    }

    private static Dictionary<int, (string Name, TimeSpan Cpu)> SnapshotProcesses()
    {
        var result = new Dictionary<int, (string Name, TimeSpan Cpu)>();
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return result;
        }

        foreach (Process process in processes)
        {
            try
            {
                result[process.Id] = (process.ProcessName, process.TotalProcessorTime);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Protected or already exited processes cannot be read; skip them.
            }
            finally
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static ulong ToUlong(FILETIME time) => ((ulong)time.High << 32) | time.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
