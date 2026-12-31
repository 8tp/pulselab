using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PulseLab.Core;

/// <summary>The detached signature covers the exact bytes, including the versioned archive name.</summary>
public static class UpdatePackage
{
    public const long MaxArchive = 512L << 20;

    public static bool HasValidPin(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || pem.Length > 8192) return false;
        try
        {
            using var rsa = RSA.Create();
            ImportPin(rsa, pem);
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    private static void ImportPin(RSA rsa, string publicKey)
    {
        ReadOnlySpan<char> text = publicKey.AsSpan().Trim();
        if (text.Length > 8192 || !PemEncoding.TryFind(text, out var fields) ||
            !text[fields.Label].SequenceEqual("PUBLIC KEY") || text[fields.Location].Length != text.Length)
            throw new InvalidDataException("Expected exactly one SPKI update public key.");
        try
        {
            byte[] data = Convert.FromBase64String(text[fields.Base64Data].ToString());
            rsa.ImportSubjectPublicKeyInfo(data, out int read);
            if (read != data.Length || rsa.KeySize is < 2048 or > 8192)
                throw new InvalidDataException("Invalid update public key.");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Invalid update public key.", ex);
        }
    }

    public static string Authenticate(byte[] sums, byte[] signature, string publicKey, Version version)
    {
        using var rsa = RSA.Create();
        ImportPin(rsa, publicKey);
        if (sums.Length is 0 or > 4096 || signature.Length != rsa.KeySize / 8 || !rsa.VerifyData(sums, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Invalid update signature.");
        string line = Encoding.ASCII.GetString(sums);
        if (version.Build < 0 || version.Revision >= 0 ||
            !Regex.IsMatch(line, @"\A[0-9A-Fa-f]{64}  " + Regex.Escape($"PulseLab-v{version}-win-x64.zip") + @"(?:\r?\n)?\z"))
            throw new InvalidDataException("Manifest does not name this release.");
        return line[..64];
    }

    public static async Task CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            limit -= count;
            if (limit < 0) throw new InvalidDataException("Update size limit exceeded.");
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
    }

    public static void ValidateVersion(string stage, Version version)
    {
        foreach (string file in new[] { "PulseLab.exe", "PulseLab.dll", "cli/pulselab.exe", "cli/pulselab.dll" })
        {
            var info = FileVersionInfo.GetVersionInfo(Path.Combine(stage, file));
            if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != version || info.FilePrivatePart != 0)
                throw new InvalidDataException("Unexpected binary version.");
        }
    }

    public static void ValidateContents(string stage)
    {
        var manifest = Path.Combine(stage, "SHA256SUMS.txt");
        if (new FileInfo(manifest).Length > 4 << 20) throw new InvalidDataException("Oversized file manifest.");
        var files = Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories)
            .Where(path => path != manifest)
            .ToDictionary(path => Path.GetRelativePath(stage, path).Replace('\\', '/'), StringComparer.Ordinal);
        foreach (var line in File.ReadLines(manifest))
        {
            if (line.Length < 67 || line[64..66] != "  " || !files.Remove(line[66..], out var path) ||
                !UpdateChecker.VerifyFileHash(path, line[..64])) throw new InvalidDataException("File manifest mismatch.");
        }
        if (files.Count != 0) throw new InvalidDataException("Files missing from manifest.");
    }

    public static void Extract(string zip, string hash, string stage)
    {
        using var file = File.OpenRead(zip);
        if (file.Length > MaxArchive || !Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Archive hash mismatch.");
        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > 10000 || Directory.Exists(stage))
            throw new InvalidDataException("Unsafe stage or archive size.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 2L << 30;
        foreach (var entry in archive.Entries)
        {
            string path = entry.FullName.Replace('\\', '/');
            if (path.EndsWith('/') && entry.Length == 0) path = path[..^1];
            else files.Add(path);
            if (!names.Add(path) || path.Length > 240 || (entry.ExternalAttributes & 0x400) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                path.Split('/').Any(segment => !Regex.IsMatch(segment, @"\A[A-Za-z0-9_-][A-Za-z0-9_. +()-]*\z") ||
                    segment.EndsWith('.') || segment.EndsWith(' ') ||
                    Regex.IsMatch(segment, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) ||
                entry.Length > remaining)
                throw new InvalidDataException("Unsafe archive entry.");
            remaining -= entry.Length;
        }
        foreach (string required in new[] { "PulseLab.exe", "PulseLab.dll", "cli/pulselab.exe", "cli/pulselab.dll", "SHA256SUMS.txt", "PulseLab.install" })
            if (!files.Contains(required)) throw new InvalidDataException("Missing " + required);
        Directory.CreateDirectory(stage);
        foreach (var entry in archive.Entries)
        {
            string path = Path.Combine(stage, entry.FullName.Replace('\\', '/'));
            if (path.EndsWith('/')) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            CopyBoundedAsync(input, output, entry.Length, CancellationToken.None).GetAwaiter().GetResult();
            if (output.Length != entry.Length) throw new InvalidDataException("Truncated archive entry.");
        }
    }
}
