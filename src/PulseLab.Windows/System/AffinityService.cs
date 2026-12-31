using System.Buffers.Binary;
using System.Security.AccessControl;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PulseLab.Windows.System;

public sealed record AffinityDevice(string InstanceId, string Name, UsbNodeKind Kind, uint? Policy, ulong? Mask, string PolicyText, string? Service = null);

public sealed record AffinityRequest(string InstanceId, [property: JsonRequired] uint Policy, [property: JsonRequired] ulong? Mask);

public sealed class AffinityBackup
{
    public string InstanceId { get; set; } = string.Empty;
    public required bool HadPolicy { get; set; }
    public int? Policy { get; set; }
    public required bool HadMask { get; set; }
    public RegistryValueKind MaskKind { get; set; } = RegistryValueKind.Binary;
    public string? MaskBase64 { get; set; }
}

public sealed record AssignmentRecord(string Id, string CreatedUtc);

/// <summary>
/// Interrupt affinity layout: reads and writes the documented registry values
/// <c>DevicePolicy</c> and <c>AssignmentSetOverride</c> under the device's Affinity Policy key.
/// Reads need no rights; writes run in an elevated helper (the app relaunched with
/// <c>--assign-interrupts</c> / <c>--undo-assignment</c>) and always save the original first.
/// </summary>
public static partial class AffinityService
{
    public const string BackupRoot = @"C:\ProgramData\PulseLab\interrupt-originals";
    private const string PolicySubKey = @"Device Parameters\Interrupt Management\Affinity Policy";
    private const uint PolicyMachineDefault = 0;
    public const uint PolicyTargetSpecific = 4;
    private const int MaxCpus = 64;

    [GeneratedRegex(@"\A(USB|PCI|HID|ACPI)(\\[A-Za-z0-9_&{}][A-Za-z0-9_&.\-{}]*){2}\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex InstanceIdPattern();

    public static bool IsElevated()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static IReadOnlyList<AffinityDevice> ListDevices()
    {
        var devices = new List<AffinityDevice>();
        foreach (UsbNode root in UsbMapProbe.Enumerate())
        {
            Flatten(root, devices);
        }

        return devices;
    }

    private static void Flatten(UsbNode node, List<AffinityDevice> devices)
    {
        if (node.Kind != UsbNodeKind.Interface && (node.Id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) || node.Id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)))
        {
            (uint? policy, ulong? mask) = ReadPolicy(node.Id);
            devices.Add(new AffinityDevice(node.Id, node.Name, node.Kind, policy, mask, DescribePolicy(policy, mask), ReadServiceName(node.Id)));
        }

        foreach (UsbNode child in node.Children)
        {
            Flatten(child, devices);
        }
    }

    public static (uint? Policy, ulong? Mask) ReadPolicy(string instanceId)
    {
        try
        {
            AffinityBackup original = Snapshot(instanceId);
            return (original.Policy is int p ? unchecked((uint)p) : null,
                original.MaskBase64 is string data ? DecodeMask(Convert.FromBase64String(data)) : null);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or InvalidDataException)
        {
            return (null, null);
        }
    }

    /// <summary>Driver service name for a device (for example USBXHCI), or null when it cannot be read.</summary>
    public static string? ReadServiceName(string instanceId)
    {
        if (!IsSafeInstanceId(instanceId)) return null;
        try
        {
            using RegistryKey? enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId);
            if (enumKey?.GetValue("Service") is string instanceService && !string.IsNullOrWhiteSpace(instanceService))
            {
                return instanceService.Trim();
            }

            if (enumKey?.GetValue("Driver") is not string driverKey || string.IsNullOrWhiteSpace(driverKey))
            {
                return null;
            }

            using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKey);
            string? service = classKey?.GetValue("Service") as string;
            return string.IsNullOrWhiteSpace(service) ? null : service.Trim();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or InvalidDataException)
        {
            return null;
        }
    }

    public static string DescribePolicy(uint? policy, ulong? mask)
    {
        if (policy == null && mask == null)
        {
            return "Windows default";
        }

        if (policy == PolicyMachineDefault && mask == null)
        {
            return "Windows default";
        }

        if (policy == PolicyTargetSpecific && mask is ulong m && m != 0)
        {
            var cpus = new List<string>();
            for (int i = 0; i < MaxCpus; i++)
            {
                if ((m & (1UL << i)) != 0)
                {
                    cpus.Add(i.ToString(CultureInfo.InvariantCulture));
                }
            }

            const string prefix = "Targets CPU";
            return cpus.Count == 0 ? prefix + "s (none)" : $"{prefix}{(cpus.Count == 1 ? " " : "s ")}{string.Join(", ", cpus)}";
        }

        if (policy == PolicyTargetSpecific) return "Policy 4 · missing or empty mask";
        string description = policy switch
        {
            null or 0 => "Windows default",
            1 => "Policy 1 · all close processors",
            2 => "Policy 2 · one close processor",
            3 => "Policy 3 · all processors",
            5 => "Policy 5 · spread messages",
            _ => $"DevicePolicy {policy}",
        };
        return mask.HasValue ? description + " · inactive mask" : description;
    }

    /// <summary>Builds a mask from CPU indexes; null when no CPU is selected (meaning "Windows default").</summary>
    public static ulong? MaskFromCpus(IEnumerable<int> cpus)
    {
        ulong mask = 0;
        foreach (int cpu in cpus)
        {
            if (cpu is < 0 or >= MaxCpus) throw new ArgumentOutOfRangeException(nameof(cpus));
            mask |= 1UL << cpu;
        }

        return mask == 0 ? null : mask;
    }

    // Bind the helper to the bytes confirmed in the editor. Never open a user-supplied request path as admin.
    public static Task<HelperReply<string>> ApplyAsync(AffinityRequest request) => ValidRequest(request, Environment.ProcessorCount)
        ? HelperPipe.RunAsync<string>("--assign-interrupts " + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request)), Limit)
        : Task.FromResult(new HelperReply<string>(3, null, null));

    /// <summary>There is a change to put back. Everybody can read the folder, so this needs no rights.</summary>
    public static bool CanRestore => File.Exists(Path.Combine(BackupRoot, "active.json"));

    /// <summary>Puts back what the last change replaced.</summary>
    public static Task<HelperReply<string>> RestoreAsync() => HelperPipe.RunAsync<string>("--undo-assignment", Limit);

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3); // the prompt closes itself after two

    /// <summary>Launch the elevated helper, waiting for it.</summary>
    public static int RunElevated(string arguments)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return -2;
        }

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using Process? process = Process.Start(info);
            if (process == null)
            {
                return -2;
            }

            process.WaitForExit(120_000);
            return process.HasExited ? process.ExitCode : -3;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return 1223; // The user cancelled the UAC prompt.
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return -2;
        }
    }

    /// <summary>Elevated helper entry point. Returns a process exit code (0 = success).</summary>
    public static int RunHelper(string[] args)
    {
        if (args.Length == 0)
        {
            return 2;
        }

        if (!IsElevated()) return 5;
        return HelperPipe.TakeReply(ref args) is { } id ? HelperPipe.Answer(id, () => RunTask(args)) : RunTask(args).Code;
    }

    private static HelperReply<string> RunTask(string[] args)
    {
        string? problem = null;
        void Log(string line)
        {
            if (line.StartsWith("ERROR ", StringComparison.Ordinal)) problem ??= line[6..];
            WriteRecoveryLine(line);
        }

        try
        {
            AffinityRequest? request = null;
            if (args is ["--assign-interrupts", string encoded])
            {
                request = ParseRequest(encoded);
                if (!ValidRequest(request, Environment.ProcessorCount)) return new(3, null, null);
            }
            else if (args is not ["--undo-assignment"]) return new(2, null, null);
            SecureRoot();
            using var guard = OriginalsFile.Lock(Path.Combine(BackupRoot, "active.json"));
            SecureRoot();
            int code = request == null ? Recover(BackupRoot, Write, Log) : Apply(request, BackupRoot, Log);
            return new(code, null, problem);
        }
        catch (Exception ex)
        {
            Log("ERROR " + ex.Message);
            return new(1, null, ex.Message);
        }
    }

    /// <summary>
    /// Makes sure that only administrators can change what the elevated helper reads back.
    /// A folder or file that somebody else owns, or that is a link, is renamed and never read. Everything else
    /// gets its permissions back: Explorer hands them out when a person opens a protected folder there.
    /// </summary>
    internal static void SecureRoot(string root = BackupRoot)
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        // Whom Windows names as the owner of what this process creates. After an administrator prompt that is the group of
        // administrators. It is one person only where the prompt is switched off, and there every program has these rights.
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.Owner ?? admins;
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        DirectorySecurity Wanted()
        {
            var acl = new DirectorySecurity();
            acl.SetOwner(owner);
            acl.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { owner, admins, system }.Distinct())
                acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            // Readable for everyone, so nobody has to change permissions to look at the log.
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            return acl;
        }

        foreach (string path in new[] { Path.GetDirectoryName(root)!, root })
        {
            var folder = new DirectoryInfo(path);
            if (File.Exists(path) || (folder.Exists && !Trusted(folder))) SetAside(folder);
            folder.Refresh();
            if (!folder.Exists) folder.Create(Wanted());
            folder.Refresh();
            if (!Trusted(folder)) throw new UnauthorizedAccessException(path);
            folder.SetAccessControl(Wanted());
        }

        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos().ToList())
        {
            if (item.Name.Contains(Aside, StringComparison.Ordinal)) continue;
            if (item is not FileInfo file || !Trusted(file)) SetAside(item);
            else
            {
                var inherited = new FileSecurity();
                inherited.SetAccessRuleProtection(false, false);
                file.SetAccessControl(inherited);
            }
        }

        bool Trusted(FileSystemInfo item)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            FileSystemSecurity security = item is DirectoryInfo folder ? folder.GetAccessControl(AccessControlSections.Owner)
                : ((FileInfo)item).GetAccessControl(AccessControlSections.Owner);
            var found = security.GetOwner(typeof(SecurityIdentifier));
            return owner.Equals(found) || admins.Equals(found) || system.Equals(found);
        }

        static void SetAside(FileSystemInfo item)
        {
            string target = item.FullName + Aside + Guid.NewGuid().ToString("N");
            if ((item.Attributes & FileAttributes.Directory) != 0) Directory.Move(item.FullName, target);
            else File.Move(item.FullName, target);
        }
    }

    private const string Aside = ".untrusted-";

    internal static bool ValidRequest(AffinityRequest? request, int cpuCount) =>
        request != null && IsSafeInstanceId(request.InstanceId) &&
        request.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) &&
        (request is { Policy: PolicyMachineDefault, Mask: null } ||
         (request is { Policy: PolicyTargetSpecific, Mask: > 0 } && cpuCount is > 0 and <= MaxCpus &&
          (cpuCount == MaxCpus || (request.Mask.Value >> cpuCount) == 0)));

    internal static AffinityRequest? ParseRequest(string encoded)
    {
        if (encoded.Length > 4096) return null;
        try
        {
            return JsonSerializer.Deserialize<AffinityRequest>(Convert.FromBase64String(encoded),
                new JsonSerializerOptions { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow });
        }
        catch (Exception ex) when (ex is JsonException or FormatException) { return null; }
    }

    internal static int Apply(AffinityRequest request, string directory, Action<string> log)
    {
        if (!UsbMapProbe.Enumerate().Any(device => device.Kind == UsbNodeKind.Controller &&
            device.Id.Equals(request.InstanceId, StringComparison.OrdinalIgnoreCase))) return 3;

        string id = Begin(directory, [Snapshot(request.InstanceId)]);
        Write(new AffinityBackup
        {
            InstanceId = request.InstanceId, HadPolicy = true, Policy = (int)request.Policy,
            HadMask = request.Mask.HasValue,
            MaskBase64 = request.Mask is ulong wanted ? Convert.ToBase64String(MaskBytes(wanted)) : null,
        });
        log($"Applied layout {id}");
        return 0;
    }

    internal static string Begin(string directory, List<AffinityBackup> backups)
    {
        Validate(backups);
        string active = Path.Combine(directory, "active.json");
        if (File.Exists(active)) throw new IOException("Restore the active layout before applying another.");
        string id = Guid.NewGuid().ToString("N");
        OriginalsFile.Save(Path.Combine(directory, id + ".json"), backups, replace: false);
        OriginalsFile.Save(active, new AssignmentRecord(id, DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)), replace: false);
        return id;
    }

    internal static int Recover(string directory, Action<AffinityBackup> restore, Action<string> log)
    {
        string active = Path.Combine(directory, "active.json");
        var record = OriginalsFile.Optional<AssignmentRecord>(active);
        if (record == null)
        {
            log("Nothing to restore.");
            return 0;
        }
        if (record.Id == null || !Regex.IsMatch(record.Id, @"\A(?:[0-9]{8}-[0-9]{6}|[a-fA-F0-9]{32})\z") ||
            !DateTimeOffset.TryParseExact(record.CreatedUtc, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidDataException("The record of the assignment is invalid.");
        var backups = OriginalsFile.Read<List<AffinityBackup>>(Path.Combine(directory, record.Id + ".json"));
        Validate(backups);
        int restored = 0;
        foreach (var entry in backups)
        {
            try { restore(entry); restored++; }
            catch (Exception ex) { log($"ERROR {entry.InstanceId}: {ex.Message}"); }
        }
        log($"Restored layout {record.Id}: {restored}/{backups.Count}");
        if (restored != backups.Count) return 4;
        File.Delete(active);
        return 0;
    }

    internal static void Validate(List<AffinityBackup> backups)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (backups.Count == 0) throw new InvalidDataException("No affinity records.");
        foreach (var entry in backups)
        {
            if (entry == null || !IsSafeInstanceId(entry.InstanceId) || !seen.Add(entry.InstanceId) ||
                entry.HadPolicy != entry.Policy.HasValue || entry.HadMask != (entry.MaskBase64 != null) ||
                entry.MaskKind is not (RegistryValueKind.Binary or RegistryValueKind.DWord or RegistryValueKind.QWord))
                throw new InvalidDataException("Invalid affinity record.");
            if (entry.MaskBase64 == null)
            {
                if (entry.MaskKind != RegistryValueKind.Binary) throw new InvalidDataException("Unexpected absent mask type.");
                continue;
            }
            var bytes = Convert.FromBase64String(entry.MaskBase64);
            if (Convert.ToBase64String(bytes) != entry.MaskBase64) throw new InvalidDataException("Invalid mask encoding.");
            _ = RegistryMask(bytes, entry.MaskKind);
        }
    }

    internal static AffinityBackup Snapshot(string instanceId)
    {
        if (!IsSafeInstanceId(instanceId)) throw new InvalidDataException("Invalid instance ID.");
        using var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instanceId)
            ?? throw new IOException("Device is missing.");
        using var key = device.OpenSubKey(PolicySubKey);
        var names = key?.GetValueNames() ?? [];
        bool policy = names.Contains("DevicePolicy", StringComparer.OrdinalIgnoreCase);
        bool mask = names.Contains("AssignmentSetOverride", StringComparer.OrdinalIgnoreCase);
        var kind = mask ? key!.GetValueKind("AssignmentSetOverride") : RegistryValueKind.Binary;
        byte[]? data = mask ? key!.GetValue("AssignmentSetOverride") switch
        {
            byte[] bytes when kind == RegistryValueKind.Binary => bytes,
            int value when kind == RegistryValueKind.DWord => MaskBytes(unchecked((uint)value))[..4],
            long value when kind == RegistryValueKind.QWord => MaskBytes(unchecked((ulong)value)),
            _ => throw new InvalidDataException("Unsupported mask value."),
        } : null;
        var backup = new AffinityBackup
        {
            InstanceId = instanceId, HadPolicy = policy, HadMask = mask, MaskKind = kind,
            Policy = policy ? key!.GetValue("DevicePolicy") as int? ?? throw new InvalidDataException("Unsupported policy.") : null,
            MaskBase64 = data == null ? null : Convert.ToBase64String(data),
        };
        Validate([backup]);
        return backup;
    }

    private static RegistryKey CreatePolicyKey(string devicePath)
    {
        using var device = Registry.LocalMachine.OpenSubKey(devicePath, writable: true) ?? throw new IOException("Device is missing.");
        return device.CreateSubKey(PolicySubKey, writable: true);
    }

    internal static void Write(AffinityBackup value)
    {
        bool Matches(AffinityBackup actual) => value.Policy == actual.Policy &&
            value.MaskBase64 == actual.MaskBase64 && value.MaskKind == actual.MaskKind;
        // A retry must not recreate absent values (or even their parent key) if already restored.
        if (Matches(Snapshot(value.InstanceId))) return;
        string path = @"SYSTEM\CurrentControlSet\Enum\" + value.InstanceId;
        using var key = Registry.LocalMachine.OpenSubKey(path + @"\" + PolicySubKey, writable: true)
            ?? CreatePolicyKey(path);
        // Activate policy 4 only once its mask exists. When leaving it, clear/switch policy first.
        void SetPolicy()
        {
            if (value.Policy is int policy) key.SetValue("DevicePolicy", policy, RegistryValueKind.DWord);
            else key.DeleteValue("DevicePolicy", false);
        }
        if (value.Policy != PolicyTargetSpecific) SetPolicy();
        if (value.MaskBase64 is string encoded)
        {
            byte[] data = Convert.FromBase64String(encoded);
            key.SetValue("AssignmentSetOverride", RegistryMask(data, value.MaskKind), value.MaskKind);
        }
        else key.DeleteValue("AssignmentSetOverride", false);
        if (value.Policy == PolicyTargetSpecific) SetPolicy();
        key.Flush();
        if (!Matches(Snapshot(value.InstanceId))) throw new IOException("Affinity readback failed.");
    }

    internal static bool IsSafeInstanceId(string? id) =>
        id is { Length: <= 300 } && !id.Contains("..", StringComparison.Ordinal) && InstanceIdPattern().IsMatch(id);

    internal static object RegistryMask(byte[] data, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord when data.Length == 4 => BinaryPrimitives.ReadInt32LittleEndian(data),
        RegistryValueKind.QWord when data.Length == 8 => BinaryPrimitives.ReadInt64LittleEndian(data),
        RegistryValueKind.Binary when data.Length is > 0 and <= 8 => data,
        _ => throw new InvalidDataException("Invalid mask type or size."),
    };

    internal static byte[] MaskBytes(ulong mask)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, mask);
        return bytes;
    }

    internal static ulong DecodeMask(byte[] data)
    {
        byte[] padded = new byte[8];
        data.CopyTo(padded, 0);
        return BinaryPrimitives.ReadUInt64LittleEndian(padded);
    }

    private static void WriteRecoveryLine(string line)
    {
        try
        {
            SecureRoot();
            File.AppendAllText(Path.Combine(BackupRoot, "undo-log.txt"), $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            Trace.TraceError($"{line} ({ex.Message})");
        }
    }
}
