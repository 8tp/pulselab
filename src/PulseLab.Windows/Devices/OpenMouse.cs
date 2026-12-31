using Microsoft.Win32;
using System.Text.Json;

namespace PulseLab.Windows.Devices;

public sealed record BridgeReading(string DeviceName, int? Percent, bool Charging, int? Dpi, int? PollingRateHz,
    int? LastSeenSecondsAgo = null);

/// <summary>Explicit, one-shot status only. No device IDs, profiles or application data leave the parser.</summary>
public static class OpenMouse
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
    }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 512 * 1024 };

    public static bool Installed(bool desktop)
    {
        string folder = desktop ? "OpenMouse Desktop" : "OpenMouse Bridge";
        string key = desktop ? "OpenMouseDesktop" : "io.openmouse.bridge_is1";
        string file = desktop ? "OpenMouse Desktop.exe" : "openmouse-bridge.exe";
        try
        {
            using var registration = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + key);
            var name = registration?.GetValue("DisplayName") as string;
            return name == folder || (!desktop && name == $"{folder} version {registration?.GetValue("DisplayVersion")}") ||
                File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", folder, file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or global::System.Security.SecurityException)
        {
            return false;
        }
    }

    public static async Task<IReadOnlyList<BridgeReading>?> ReadStatus()
    {
        try
        {
            using var response = await Client.GetAsync("http://127.0.0.1:17846/v1/status");
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/json") return null;
            return Parse(await response.Content.ReadAsByteArrayAsync());
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return null; }
    }

    internal static IReadOnlyList<BridgeReading>? Parse(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.String || !root.TryGetProperty("batteries", out var list)
                || list.ValueKind != JsonValueKind.Array) return null;
            var rows = new List<BridgeReading>();
            foreach (var item in list.EnumerateArray())
            {
                if (Label(item, "deviceName") is not string name ||
                    !item.TryGetProperty("stale", out var stale) || stale.ValueKind != JsonValueKind.False ||
                    Number(item, "percent") is not int percent || percent is < 0 or > 100 ||
                    !item.TryGetProperty("charging", out var charging) ||
                    charging.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
                rows.Add(new(name, percent, charging.GetBoolean(), Positive(item, "dpi"), Positive(item, "pollingRateHz")));
                if (rows.Count == 16) return rows;
            }

            // Bridge 1.0.5 stores settings for mice without a battery only in knownDevices.
            // This list survives restarts. Never use it for charge or infer a Windows match.
            if (root.TryGetProperty("knownDevices", out var devices) && devices.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in devices.EnumerateArray())
                {
                    if (Label(item, "name") is not string name ||
                        !item.TryGetProperty("connected", out var connected) || connected.ValueKind != JsonValueKind.True ||
                        !item.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String ||
                        !state.ValueEquals("connected") || item.TryGetProperty("percent", out _) ||
                        item.TryGetProperty("charging", out _) ||
                        Number(item, "lastSeenSecondsAgo") is not int age || age is < 0 or >= 12 * 60) continue;
                    var dpi = Positive(item, "dpi");
                    var hz = Positive(item, "pollingRateHz");
                    if (dpi == null && hz == null) continue;
                    rows.Add(new(name, null, false, dpi, hz, age));
                    if (rows.Count == 16) break;
                }
            }
            return rows;
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; } // Invalid Unicode in a JSON string.
    }

    private static int? Number(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int n) ? n : null;

    private static int? Positive(JsonElement item, string key) => Number(item, key) is > 0 and var n ? n : null;

    private static string? Label(JsonElement item, string key)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var name) ||
            name.ValueKind != JsonValueKind.String || name.GetString() is not { Length: > 0 and <= 96 } label ||
            label.Any(char.IsControl) || string.IsNullOrWhiteSpace(label)) return null;
        return label;
    }
}
