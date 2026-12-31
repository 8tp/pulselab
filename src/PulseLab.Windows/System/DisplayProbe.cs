using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace PulseLab.Windows.System;

public sealed record DisplayPath(string Monitor, string Source, string? Adapter, string? Driver,
    uint Width, uint Height, uint RateNumerator, uint RateDenominator)
{
    public double? Hertz => RateNumerator > 0 && RateDenominator > 0 ? (double)RateNumerator / RateDenominator : null;
    public double? PeriodMs => 1000 / Hertz;
    public string Mode => (Width > 0 && Height > 0 ? $"{Width} × {Height}" : "—") +
        (Hertz is double rate ? $"  ·  {rate:0.###} Hz  ·  {PeriodMs:0.###} ms" : "");
}

public sealed record DisplaySnapshot(IReadOnlyList<DisplayPath> Paths, int? HagsPreference, int QueryError);

/// <summary>Active target signal timings, including cloned outputs. Never changes the topology.</summary>
public static class DisplayProbe
{
    private const uint Active = 2;
    private const int InsufficientBuffer = 122;

    public static DisplaySnapshot Read()
    {
        int? hags = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            hags = key?.GetValue("HwSchMode") as int?;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            int result = GetDisplayConfigBufferSizes(Active, out uint paths, out uint modes);
            if (result != 0 || paths == 0) return new([], hags, result);
            var active = new PathInfo[paths];
            var mode = new ModeInfo[modes];
            result = QueryDisplayConfig(Active, ref paths, active, ref modes, mode, 0);
            if (result == InsufficientBuffer) continue;
            if (result != 0) return new([], hags, result);
            var displays = new List<DisplayPath>();
            for (int i = 0; i < paths; i++)
            {
                var p = active[i];
                var target = new TargetName { Header = new(2, 420, p.TargetAdapter, p.Target) };
                string monitor = DisplayConfigGetDeviceInfo(ref target) == 0 && !string.IsNullOrWhiteSpace(target.Name)
                    ? target.Name : $"#{i + 1}";
                var source = new SourceName { Header = new(1, 84, p.SourceAdapter, p.Source) };
                string name = DisplayConfigGetDeviceInfo(ref source) == 0 ? source.Name : "";
                (string? adapter, string? driver) = Driver(name);
                var signal = p.TargetMode < modes && mode[p.TargetMode].Type == 2 ? mode[p.TargetMode] : default;
                bool hasSignal = signal.Numerator != 0 && signal.Denominator != 0;
                displays.Add(new(monitor, name, adapter, driver, signal.Width, signal.Height,
                    hasSignal ? signal.Numerator : p.Numerator, hasSignal ? signal.Denominator : p.Denominator));
            }
            return new(displays, hags, 0);
        }
        return new([], hags, InsufficientBuffer);
    }

    private static (string? Adapter, string? Driver) Driver(string source)
    {
        const string prefix = @"\Registry\Machine\";
        for (uint i = 0; i < 256; i++)
        {
            var d = new DisplayDevice { Size = 840 };
            if (!EnumDisplayDevicesW(null, i, ref d, 0)) break;
            if (!source.Equals(d.Name, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (d.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    using var key = Registry.LocalMachine.OpenSubKey(d.Key[prefix.Length..]);
                    return (d.Description, key?.GetValue("DriverVersion") as string);
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
            return (d.Description, null);
        }
        return (null, null);
    }

    // wingdi.h: fixed layouts without QDC_VIRTUAL_MODE_AWARE. LUID alignment is 4.
    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low, High; }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct PathInfo
    {
        [FieldOffset(0)] public Luid SourceAdapter;
        [FieldOffset(8)] public uint Source;
        [FieldOffset(20)] public Luid TargetAdapter;
        [FieldOffset(28)] public uint Target;
        [FieldOffset(32)] public uint TargetMode;
        [FieldOffset(48)] public uint Numerator;
        [FieldOffset(52)] public uint Denominator;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(32)] public uint Numerator;
        [FieldOffset(36)] public uint Denominator;
        [FieldOffset(40)] public uint Width;
        [FieldOffset(44)] public uint Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header(uint type, uint size, Luid adapter, uint id)
    {
        public uint Type = type, Size = size;
        public Luid Adapter = adapter;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public Header Header;
        public uint Flags, Technology, EdidIds, Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, nint topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref SourceName name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice display, uint flags);
}
