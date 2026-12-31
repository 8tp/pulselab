namespace PulseLab.Windows.System;

/// <summary>
/// Where the old values of power settings are kept: in a folder that stays on this PC. Documents is often synchronised, and
/// then another PC would offer to restore values that were never its own.
/// </summary>
internal static class LocalBackup
{
    public static string Path(string name) => global::System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulseLab", name);
}
