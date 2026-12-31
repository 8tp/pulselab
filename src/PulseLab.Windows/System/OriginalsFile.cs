using System.Text.Json;
using System.Text.Json.Serialization;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("PulseLab.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("PulseLab")] // sample data for the USB page

namespace PulseLab.Windows.System;

/// <summary>Serialize competing writers. Publish only a complete, flushed file on the same volume.</summary>
internal static class OriginalsFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    public static IDisposable Lock(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public static T Read<T>(string path) where T : class
    {
        using var input = File.OpenRead(path);
        if (input.Length > 1024 * 1024) throw new InvalidDataException("The file with the saved values is too large.");
        try
        {
            return JsonSerializer.Deserialize<T>(input, Options) ?? throw new InvalidDataException("The file with the saved values is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: {ex.Message}", ex);
        }
    }

    public static T? Optional<T>(string path) where T : class
    {
        try { return Read<T>(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static void Save<T>(string path, T value, bool replace = true)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, value, Options);
                if (output.Length > 1024 * 1024) throw new InvalidDataException("The file with the saved values is too large.");
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: replace);
        }
        finally { File.Delete(temp); }
    }
}
