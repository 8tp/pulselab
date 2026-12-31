using PulseLab.Core;
using System.Runtime.InteropServices;

namespace PulseLab.Windows.System;

public sealed record PowerSettingStatus(
    Guid SubGroup,
    Guid Setting,
    string Name,
    string Description,
    string Unit,
    uint AcValue,
    uint DcValue,
    uint OffValue,
    bool OnAc,
    bool IsOff,
    bool HasBackup,
    string CurrentText,
    Guid PlanGuid);

/// <summary>What a setting was before PulseLab changed it, for mains and battery. Null on the side that it never touched.</summary>
public sealed class PowerBackupEntry
{
    public required Guid PlanGuid { get; set; }
    public required Guid SubGroup { get; set; }
    public required Guid Setting { get; set; }
    public required uint? AcValue { get; set; }
    public required uint? DcValue { get; set; }
}

/// <summary>
/// Reads and writes the values of the active power plan that let Windows save power on USB, PCI Express and the CPU.
/// The old value is saved before a new one is written, and Restore brings it back. Needs no administrator rights.
/// </summary>
public sealed class PowerService
{
    private static readonly Guid SubUsb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid SubPciExpress = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");

    private sealed record SettingDefinition(Guid SubGroup, Guid Setting, string Name, string Description, string Unit, uint OffValue);

    private static readonly SettingDefinition[] Definitions =
    [
        new(SubUsb, new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), "USB selective suspend",
            "powerTip.letsWindowsSuspendIndividualUsb", "Off / On", 0),
        new(SubUsb, new Guid("d4e98f31-5ffe-4ce1-be31-1b38b384c009"), "USB 3 link power management",
            "powerTip.usb3XLinkPower", "Off / On", 0),
        new(SubPciExpress, new Guid("ee12f906-d277-404b-b6da-e5fa1a576df5"), "PCI Express link state power management",
            "powerTip.activeStatePowerManagementOn", "Off / On", 0),
        new(SubProcessor, new Guid("893dee8e-2bef-41e0-89c6-b55d0929964c"), "Minimum processor state",
            "powerTip.lowestProcessorPerformanceStateWindows", "percent", 50),
        new(SubProcessor, new Guid("0cc5b647-c1df-4637-891a-dec35c318583"), "Processor core parking minimum",
            "powerTip.shareOfCoresThatStay", "percent", 100),
    ];

    private const string Name = "power-originals.json";
    private readonly string _backupPath;

    public PowerService(string? backupPath = null)
    {
        _backupPath = backupPath ?? LocalBackup.Path(Name);
    }

    public string BackupPath => _backupPath;

    public static bool IsOnAc()
    {
        if (!GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
        {
            throw new IOException("Cannot read power source.");
        }

        return status.ACLineStatus switch { 0 => false, 1 => true, _ => throw new IOException("Unknown power source.") };
    }

    public static Guid GetActiveScheme()
    {
        uint result = PowerGetActiveScheme(0, out nint pointer);
        if (result != 0 || pointer == 0)
        {
            return Guid.Empty;
        }

        try
        {
            return Marshal.PtrToStructure<Guid>(pointer);
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    public static string GetPlanName(Guid scheme)
    {
        uint size = 0;
        PowerReadFriendlyName(0, ref scheme, 0, 0, 0, ref size);
        if (size == 0)
        {
            return "(unknown plan)";
        }

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PowerReadFriendlyName(0, ref scheme, 0, 0, buffer, ref size) != 0)
            {
                return "(unknown plan)";
            }

            return Marshal.PtrToStringUni(buffer) ?? "(unknown plan)";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public IReadOnlyList<PowerSettingStatus> ReadAll()
    {
        Guid scheme = GetActiveScheme();
        bool onAc = IsOnAc();
        IReadOnlyList<PowerBackupEntry> backups = LoadBackups();
        var list = new List<PowerSettingStatus>();

        foreach (SettingDefinition def in Definitions)
        {
            if (ReadValue(scheme, def.SubGroup, def.Setting, true) is not uint ac ||
                ReadValue(scheme, def.SubGroup, def.Setting, false) is not uint dc) continue;
            uint current = onAc ? ac : dc;
            bool isOff = current == def.OffValue;
            bool hasBackup = backups.Any(b => b.PlanGuid == scheme && b.SubGroup == def.SubGroup && b.Setting == def.Setting);
            list.Add(new PowerSettingStatus(
                def.SubGroup, def.Setting, def.Name, Loc.T(def.Description), def.Unit, ac, dc, def.OffValue, onAc, isOff, hasBackup,
                FormatValue(current, def), scheme));
        }

        return list;
    }

    /// <summary>Sets the active power source value to the "off" value, saving the original first.</summary>
    public bool ApplyOff(PowerSettingStatus status)
    {
        SettingDefinition? def = Definitions.FirstOrDefault(d => d.Setting == status.Setting);
        if (def == null || def.SubGroup != status.SubGroup)
        {
            return false;
        }

        Guid scheme = GetActiveScheme();
        if (scheme == Guid.Empty || scheme != status.PlanGuid || status.OnAc != IsOnAc())
        {
            return false;
        }

        using var guard = OriginalsFile.Lock(_backupPath);
        bool onAc = status.OnAc;
        List<PowerBackupEntry> backups = LoadBackups(), before = LoadBackups();
        if (ReadValue(scheme, def.SubGroup, def.Setting, true) != status.AcValue ||
            ReadValue(scheme, def.SubGroup, def.Setting, false) != status.DcValue) return false;
        Remember(backups, scheme, def.SubGroup, def.Setting, onAc, onAc ? status.AcValue : status.DcValue);
        OriginalsFile.Save(_backupPath, backups);
        if (GetActiveScheme() != scheme || IsOnAc() != onAc ||
            ReadValue(scheme, def.SubGroup, def.Setting, onAc) != (onAc ? status.AcValue : status.DcValue))
        {
            OriginalsFile.Save(_backupPath, before);
            return false;
        }

        Guid subGroup = def.SubGroup;
        Guid setting = def.Setting;
        uint result = onAc
            ? PowerWriteACValueIndex(0, ref scheme, ref subGroup, ref setting, def.OffValue)
            : PowerWriteDCValueIndex(0, ref scheme, ref subGroup, ref setting, def.OffValue);
        if (result != 0)
        {
            OriginalsFile.Save(_backupPath, before); // nothing to restore
            return false;
        }

        return GetActiveScheme() == scheme && PowerSetActiveScheme(0, ref scheme) == 0 &&
            ReadValue(scheme, subGroup, setting, onAc) == def.OffValue;
    }

    /// <summary>Keeps the first value that was found on this side. Later changes do not replace it.</summary>
    internal static void Remember(List<PowerBackupEntry> backups, Guid plan, Guid subGroup, Guid setting, bool onAc, uint value)
    {
        var entry = backups.Find(b => b.PlanGuid == plan && b.SubGroup == subGroup && b.Setting == setting);
        if (entry == null) backups.Add(entry = new() { PlanGuid = plan, SubGroup = subGroup, Setting = setting, AcValue = null, DcValue = null });
        if (onAc) entry.AcValue ??= value;
        else entry.DcValue ??= value;
    }

    public bool HasBackups => LoadBackups().Count != 0;

    public bool Restore(PowerSettingStatus status) =>
        GetActiveScheme() == status.PlanGuid && RestoreMatching(
            b => b.PlanGuid == status.PlanGuid && b.SubGroup == status.SubGroup && b.Setting == status.Setting, RestorePair).Restored == 1;

    public (int Restored, int Failed) RestoreAll() => RestoreMatching(_ => true, RestorePair);

    internal (int Restored, int Failed) RestoreMatching(Predicate<PowerBackupEntry> match, Func<PowerBackupEntry, bool> write)
    {
        using var guard = OriginalsFile.Lock(_backupPath);
        var backups = LoadBackups();
        var selected = backups.FindAll(match);
        if (selected.Count == 0) return (0, 0);
        OriginalsFile.Save(_backupPath, backups);
        int restored = 0;
        foreach (var entry in selected)
        {
            try
            {
                if (!write(entry)) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                global::System.ComponentModel.Win32Exception or global::System.Security.SecurityException)
            {
                // Keep this original even when only one source could be restored.
                continue;
            }
            backups.Remove(entry);
            restored++;
        }
        OriginalsFile.Save(_backupPath, backups);
        return (restored, selected.Count - restored);
    }

    private static bool RestorePair(PowerBackupEntry entry)
    {
        Guid scheme = entry.PlanGuid, sub = entry.SubGroup, setting = entry.Setting;
        Guid active = GetActiveScheme();
        if (active == Guid.Empty || (entry.AcValue is uint ac && PowerWriteACValueIndex(0, ref scheme, ref sub, ref setting, ac) != 0) ||
            (entry.DcValue is uint dc && PowerWriteDCValueIndex(0, ref scheme, ref sub, ref setting, dc) != 0)) return false;
        if (GetActiveScheme() != active || (active == scheme && PowerSetActiveScheme(0, ref scheme) != 0)) return false;
        return (entry.AcValue == null || ReadValue(scheme, sub, setting, true) == entry.AcValue) &&
            (entry.DcValue == null || ReadValue(scheme, sub, setting, false) == entry.DcValue);
    }

    private static uint? ReadValue(Guid scheme, Guid subGroup, Guid setting, bool ac)
    {
        if (scheme == Guid.Empty) return null;
        uint result = ac
            ? PowerReadACValueIndex(0, ref scheme, ref subGroup, ref setting, out uint value)
            : PowerReadDCValueIndex(0, ref scheme, ref subGroup, ref setting, out value);
        return result == 0 ? value : null;
    }

    private static string FormatValue(uint value, SettingDefinition def) => def.Unit switch
    {
        "Off / On" when value == 0 => "Off",
        "Off / On" when def.Setting == Definitions[0].Setting => "On",
        "Off / On" when def.SubGroup == SubPciExpress => value == 1 ? "Moderate" : "Maximum",
        "Off / On" => value switch { 1 => "Minimum", 2 => "Moderate", 3 => "Maximum", _ => value.ToString() },
        "percent" => $"{value}%",
        _ => value.ToString(),
    };

    private List<PowerBackupEntry> LoadBackups()
    {
        return Check(OriginalsFile.Optional<List<PowerBackupEntry>>(_backupPath) ?? []);
    }

    private static List<PowerBackupEntry> Check(List<PowerBackupEntry> backups)
    {
        var seen = new HashSet<(Guid, Guid, Guid)>();
        foreach (var entry in backups)
        {
            if (entry == null || entry.PlanGuid == Guid.Empty || !seen.Add((entry.PlanGuid, entry.SubGroup, entry.Setting)) ||
                !Definitions.Any(d => d.SubGroup == entry.SubGroup && d.Setting == entry.Setting))
                throw new InvalidDataException("Invalid power-plan backup.");
        }
        return backups;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint userRootPowerKey, out nint activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(nint rootPowerKey, ref Guid schemeGuid, nint subGroupOfPowerSettingsGuid, nint powerSettingGuid, nint buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(nint rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);
}
