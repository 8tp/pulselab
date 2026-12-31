using System.Security.Cryptography;
using System.Text.Json;

namespace PulseLab.Core;

public sealed record UpdateAsset(string Name, string DownloadUrl, long Size);

public sealed record UpdateRelease(string Tag, Version Version, IReadOnlyList<UpdateAsset> Assets);

/// <summary>Pure pieces of the opt-in updater: GitHub release parsing, version comparison and SHA-256 checks.</summary>
public static class UpdateChecker
{
    public static Version ParseVersion(string? tag)
    {
        string text = (tag ?? string.Empty).Trim().TrimStart('v', 'V');
        int cut = 0;
        while (cut < text.Length && (char.IsDigit(text[cut]) || text[cut] == '.'))
        {
            cut++;
        }

        return Version.TryParse(text[..cut].TrimEnd('.'), out Version? version) ? version : new Version(0, 0);
    }

    public static bool IsNewer(Version current, Version latest)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(latest);
        return Normalize(latest) > Normalize(current);
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>Parses the JSON returned by GitHub's "latest release" endpoint.</summary>
    public static UpdateRelease? ParseRelease(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if ((root.TryGetProperty("draft", out var draft) && draft.ValueKind != JsonValueKind.False) ||
                (root.TryGetProperty("prerelease", out var preview) && preview.ValueKind != JsonValueKind.False)) return null;
            string tag = root.TryGetProperty("tag_name", out JsonElement tagElement) ? tagElement.GetString() ?? string.Empty : string.Empty;
            if (tag.Length == 0)
            {
                return null;
            }

            var assets = new List<UpdateAsset>();
            if (root.TryGetProperty("assets", out JsonElement assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsElement.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out JsonElement nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
                    string url = asset.TryGetProperty("browser_download_url", out JsonElement urlElement) ? urlElement.GetString() ?? string.Empty : string.Empty;
                    long size = asset.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.TryGetInt64(out long s) ? s : 0;
                    if (name.Length > 0 && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        assets.Add(new UpdateAsset(name, url, size));
                    }
                }
            }

            return new UpdateRelease(tag, ParseVersion(tag), assets);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public static UpdateAsset RequireAsset(UpdateRelease release, string feed, string name, long limit)
    {
        var matches = release.Assets.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].Name != name || matches[0].Size <= 0 || matches[0].Size > limit ||
            matches[0].DownloadUrl != $"https://github.com/{feed}/releases/download/{release.Tag}/{name}")
            throw new InvalidDataException("Unexpected update asset.");
        return matches[0];
    }

    public static string ComputeSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static bool VerifyFileHash(string filePath, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64)
        {
            return false;
        }

        return string.Equals(ComputeSha256(filePath), expectedHex.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }
}
