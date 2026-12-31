using System.Diagnostics;
using System.Security.Cryptography;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PulseLab.Windows.System;

public sealed record DevicePowerInfo(string InstanceName, string Name, bool AllowPowerOff);

/// <summary>Use the full CIM name for exact lookup, and only the PnP prefix for registry reads.</summary>
public static class DevicePowerService
{
    public static string BackupPath => LocalBackup.Path(Name);

    private const string Name = "device-originals.json";

    /// <summary>Nothing was written, because the device is no longer in the state it was shown in.</summary>
    private const int Unchanged = 6;

    /// <summary>Nothing was written, because no administrator task has saved what the device was set to before.</summary>
    public const int NoOriginal = 7;

    public static bool IsValidInstance(string? instance) =>
        instance != null && AffinityService.IsSafeInstanceId(instance) &&
        (instance.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) || instance.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)) &&
        Regex.IsMatch(instance, @"_[0-9]+\z");

    internal static string DeviceId(string instance) => instance[..instance.LastIndexOf('_')];

    public static IReadOnlyList<DevicePowerInfo> List()
    {
        string output = RunScript("""
            $rows = @(Get-CimInstance -Namespace root/WMI -ClassName MSPower_DeviceEnable |
                Select-Object InstanceName,Enable)
            ConvertTo-Json -InputObject $rows -Compress
            """);
        using var document = JsonDocument.Parse(output);
        var result = new List<DevicePowerInfo>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.GetProperty("InstanceName").GetString() is not string instance || !IsValidInstance(instance)) continue;
            var value = item.GetProperty("Enable");
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
            result.Add(new DevicePowerInfo(instance, FriendlyName(DeviceId(instance)), value.GetBoolean()));
        }
        return result.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.InstanceName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<string> Saved(string? path = null)
    {
        return Check(OriginalsFile.Optional<List<string>>(path ?? BackupPath) ?? []);
    }

    private static List<string> Check(List<string> saved) =>
        saved.All(IsValidInstance) && saved.Distinct(StringComparer.OrdinalIgnoreCase).Count() == saved.Count ? saved
            : throw new InvalidDataException("Invalid device power backup.");

    public static int Change(string instance, bool allow) => Change(BackupPath, instance, allow,
        () => List().SingleOrDefault(d => instance.Equals(d.InstanceName, StringComparison.OrdinalIgnoreCase))?.AllowPowerOff,
        () => AffinityService.RunElevated($"--device-sleep \"{instance}\" {allow}"));

    // The list names only devices that were on before PulseLab changed them. Keep it when the outcome is unclear.
    internal static int Change(string path, string instance, bool allow, Func<bool?> read, Func<int> run)
    {
        if (!IsValidInstance(instance)) return 3;
        using var guard = OriginalsFile.Lock(path);
        var saved = Saved(path);
        bool exists = saved.Contains(instance, StringComparer.OrdinalIgnoreCase);
        if (read() is not bool before) return Unchanged;
        if (allow && !exists) return before ? 0 : 3;
        if (!allow && !before) return exists ? 0 : Unchanged;
        if (!exists) saved.Add(instance);
        OriginalsFile.Save(path, saved);
        int code = run();
        if ((allow && code is 0 or NoOriginal) || (!exists && code is 1223 or Unchanged or 3 or 5 or -2))
        {
            saved.RemoveAll(i => instance.Equals(i, StringComparison.OrdinalIgnoreCase));
            OriginalsFile.Save(path, saved);
        }
        return code;
    }

    public static int RunHelper(string[] args)
    {
        if (args.Length != 3 || args[0] != "--device-sleep" || !bool.TryParse(args[2], out bool allow)) return 2;
        string instance = args[1];
        if (!IsValidInstance(instance)) return 3;
        if (!AffinityService.IsElevated()) return 5;
        return WriteVerified(instance, allow);
    }

    internal sealed record SuspendOriginal(string Instance, [property: global::System.Text.Json.Serialization.JsonRequired] int? Value);
    private const string SuspendValue = "SelectiveSuspendOn";

    // A WMI round trip can materialize an absent DWORD as 1. The elevated process owns
    // this small original: neither the registry value nor the key path comes from a file of the user.
    internal static int WriteVerified(string instance, bool allow,
        string root = @"C:\ProgramData\PulseLab\device-originals")
    {
        string? unused = null;
        try
        {
            if (!IsValidInstance(instance)) return 3;
            AffinityService.SecureRoot(root);
            string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(instance.ToUpperInvariant())));
            string file = Path.Combine(root, name + ".json");
            using var guard = OriginalsFile.Lock(file);
            AffinityService.SecureRoot(root);
            var original = OriginalsFile.Optional<SuspendOriginal>(file);
            if (original != null && (!instance.Equals(original.Instance, StringComparison.OrdinalIgnoreCase)
                || original.Value is not (null or 0 or 1))) return 4;
            string keyPath = @"SYSTEM\CurrentControlSet\Enum\" + DeviceId(instance) + @"\Device Parameters";
            if (original == null)
            {
                // The list of the user alone is no proof: a device that somebody switched off on purpose must stay off.
                if (allow) return NoOriginal;
                if (!ReadExact(instance)) return Unchanged;
                using var key = Registry.LocalMachine.OpenSubKey(keyPath);
                original = new(instance, ReadSuspend(key));
                OriginalsFile.Save(file, original, replace: false);
                unused = file;
            }
            RunScript(LookupScript(instance) + (allow ? "$wanted = $true\n" : "$wanted = $false\n") + """
                try { $device = Find-Device } catch { exit 6 }
                if ($null -eq $device.Enable) { exit 6 }
                if ($device.Enable -ne $wanted) { $device | Set-CimInstance -Property @{ Enable = $wanted } }
                if ((Find-Device).Enable -ne $wanted) { throw 'Power value did not persist' }
                """);
            unused = null;
            if (allow)
            {
                using (var key = Registry.LocalMachine.OpenSubKey(keyPath))
                {
                    if (ReadSuspend(key) != original.Value)
                    {
                        using var writable = Registry.LocalMachine.OpenSubKey(keyPath, true)
                            ?? throw new IOException("Device parameters unavailable.");
                        RestoreSuspend(writable, original.Value);
                    }
                }
                if (!ReadExact(instance)) return 4;
                File.Delete(file);
            }
            return 0;
        }
        catch (UnchangedException)
        {
            if (unused != null) File.Delete(unused);
            return Unchanged;
        }
        catch (Exception) { return 4; } // Ambiguous results remain recoverable.
    }

    /// <summary>The script ended before it wrote anything.</summary>
    private sealed class UnchangedException() : InvalidOperationException("Device power state changed.");

    internal static int? ReadSuspend(RegistryKey? key)
    {
        if (key == null || !key.GetValueNames().Contains(SuspendValue, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(SuspendValue) != RegistryValueKind.DWord || key.GetValue(SuspendValue) is not int value ||
            value is not (0 or 1)) throw new InvalidDataException("Unexpected USB suspend value.");
        return value;
    }

    internal static void RestoreSuspend(RegistryKey key, int? value)
    {
        if (ReadSuspend(key) == value) return;
        if (value is 0 or 1) key.SetValue(SuspendValue, value, RegistryValueKind.DWord);
        else if (value == null) key.DeleteValue(SuspendValue, false);
        else throw new InvalidDataException("Unexpected USB suspend value.");
        key.Flush();
        if (ReadSuspend(key) != value) throw new IOException("USB suspend readback failed.");
    }

    internal static string LookupScript(string instance)
    {
        if (!IsValidInstance(instance)) throw new ArgumentException("Invalid instance.");
        return $$"""
            function Find-Device {
                $found = @(Get-CimInstance -Namespace root/WMI -ClassName MSPower_DeviceEnable |
                    Where-Object { $_.InstanceName -ieq '{{instance}}' })
                if ($found.Count -ne 1) { throw 'No unique device match' }
                return $found[0]
            }

            """;
    }

    internal static bool ReadExact(string instance) =>
        bool.Parse(RunScript(LookupScript(instance) + "(Find-Device).Enable").Trim());

    private static string FriendlyName(string id)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id);
            string? name = key?.GetValue("FriendlyName") as string ?? key?.GetValue("DeviceDesc") as string;
            if (!string.IsNullOrWhiteSpace(name))
                return name.StartsWith('@') ? name[(name.LastIndexOf(';') + 1)..].Trim() : name.Trim();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
        return UsbMapProbe.Unnamed(id);
    }

    /// <summary>Variables that make .NET load a profiler or other settings into a new process.</summary>
    internal static bool LoadsCode(string variable) =>
        new[] { "COR_", "CORECLR_", "COMPLUS_", "DOTNET_" }.Any(start => variable.StartsWith(start, StringComparison.OrdinalIgnoreCase));

    internal static string RunScript(string script)
    {
        // Commands come from Windows alone. Otherwise PowerShell looks in the Documents folder first, also as administrator.
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$env:PSModulePath=\"$PSHOME\\Modules\"; $ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);\n" + script));
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -EncodedCommand " + encoded)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        foreach (string name in info.Environment.Keys.Where(LoadsCode).ToList()) info.Environment.Remove(name);
        using var process = Process.Start(info) ?? throw new IOException("Could not start CIM client.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20_000))
        {
            process.Kill();
            throw new IOException("CIM timed out.");
        }
        if (process.ExitCode == Unchanged) throw new UnchangedException();
        if (process.ExitCode != 0) throw new IOException("CIM lookup or write failed. " + error.Result.Trim()[..Math.Min(200, error.Result.Trim().Length)]);
        return output.Result;
    }
}
