using System.IO;
using System.Text;

namespace PulseLab.App;

/// <summary>Append-only error log in %LocalAppData%\PulseLab\logs\pulselab.log.</summary>
internal static class AppLog
{
    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulseLab", "logs", "pulselab.log");

    public static void Write(string message)
    {
        try
        {
            string? directory = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }

    public static void Write(string context, Exception exception) => Write($"{context}: {exception}");
}
