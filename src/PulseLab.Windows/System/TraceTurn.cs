using System.Runtime.InteropServices;
using static PulseLab.Windows.System.EtwNative;

namespace PulseLab.Windows.System;

/// <summary>
/// One PulseLab trace at a time on this PC. Windows keeps a trace running when the program that started it is killed.
/// The names are fixed, so whoever has the turn knows that a session with such a name was left behind, and stops it.
/// </summary>
internal sealed class TraceTurn : IDisposable
{
    public const string Drivers = "PulseLab drivers", Usb = "PulseLab USB";
    private const uint Stop = 1;
    private readonly Mutex _mutex;

    private TraceTurn(Mutex mutex) => _mutex = mutex;

    /// <summary>Take and give back on the same thread.</summary>
    public static TraceTurn Take()
    {
        const string busy = "Another PulseLab measurement is still running.";
        Mutex mutex;
        try { mutex = new Mutex(false, @"Global\PulseLab.Trace"); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { throw new InvalidOperationException(busy, ex); }

        bool mine;
        try { mine = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { mine = true; }
        if (!mine)
        {
            mutex.Dispose();
            throw new InvalidOperationException(busy);
        }

        foreach (string name in new[] { Drivers, Usb }) StopLeftover(name);
        return new(mutex);
    }

    private static void StopLeftover(string name)
    {
        int offset = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(), size = offset + 2048;
        nint memory = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new EVENT_TRACE_PROPERTIES { Wnode = new() { BufferSize = (uint)size }, LoggerNameOffset = (uint)offset }, memory, false);
            Marshal.WriteInt16(memory, offset, 0);
            _ = ControlTraceW(0, name, memory, Stop); // usually "not found", which is what we want
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
