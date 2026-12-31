using System.Globalization;
using Microsoft.Win32;

namespace PulseLab.Windows.System;

/// <summary>The mainboard and its firmware, as Windows noted them at the last start. The settings inside cannot be read from here.</summary>
public sealed record BiosInfo(string? Board, string? Version, DateOnly? Date)
{
    public static BiosInfo Read()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return From(name => key?.GetValue(name) as string);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or global::System.Security.SecurityException)
        {
            return new(null, null, null);
        }
    }

    internal static BiosInfo From(Func<string, string?> value) => new(Clean(value("BaseBoardProduct")), Clean(value("BIOSVersion")),
        DateOnly.TryParseExact(value("BIOSReleaseDate")?.Trim(), ["MM/dd/yyyy", "MM/dd/yy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null);

    public override string ToString() => string.Join(", ",
        new[] { Board, Version, Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }.OfType<string>());

    /// <summary>Some makers leave the text of the template in.</summary>
    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ||
        text.Contains("O.E.M", StringComparison.OrdinalIgnoreCase) || text.Trim().Equals("Default string", StringComparison.OrdinalIgnoreCase) ? null : text.Trim();
}
