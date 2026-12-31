using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using PulseLab.Core;

namespace PulseLab.App;

public sealed record UpdateCheckResult(string Message, string? StagedZip = null, string? Version = null, string? Hash = null);

internal static class UpdateService
{
    public static readonly string? Feed = null;
    public static readonly string CurrentVersion = typeof(App).Assembly.GetName().Version!.ToString(3);
    public static bool IsConfigured => Feed != null && UpdatePackage.HasValidPin(Resource("UpdatePublicKey.pem"));

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("PulseLab.App." + name)!);
        return reader.ReadToEnd();
    }

    public static async Task<UpdateCheckResult> CheckAndStageAsync()
    {
        if (!IsConfigured) return new(Loc.T("nav.updateOff"));
        try
        {
            using var client = new HttpClient { MaxResponseContentBufferSize = 2 << 20 };
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var token = timeout.Token;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PulseLab/" + CurrentVersion);
            string json = await client.GetStringAsync($"https://api.github.com/repos/{Feed}/releases/latest", token);
            var release = UpdateChecker.ParseRelease(json) ?? throw new InvalidDataException("Invalid release.");
            var version = release.Version;
            if (release.Tag != $"v{version}" || version.Build < 0 || version.Revision >= 0)
                throw new InvalidDataException("Unexpected release tag.");
            if (!UpdateChecker.IsNewer(Version.Parse(CurrentVersion), version)) return new($"PulseLab {CurrentVersion} · {Loc.T("update.latest")}");

            async Task Download(string name, Stream destination, long limit)
            {
                var asset = UpdateChecker.RequireAsset(release, Feed!, name, limit);
                await using var stream = await client.GetStreamAsync(asset.DownloadUrl, token).ConfigureAwait(false);
                await UpdatePackage.CopyBoundedAsync(stream, destination, limit, token).ConfigureAwait(false);
                if (destination.Length != asset.Size) throw new InvalidDataException("Truncated asset.");
            }

            using var sums = new MemoryStream();
            using var signature = new MemoryStream();
            await Download("SHA256SUMS.txt", sums, 4096);
            await Download("SHA256SUMS.sig", signature, 4096);
            string hash = UpdatePackage.Authenticate(sums.ToArray(), signature.ToArray(), Resource("UpdatePublicKey.pem"), version);
            string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PulseLab", "updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string name = $"PulseLab-v{version}-win-x64.zip";
            string zip = Path.Combine(work, name);
            await using (var target = new FileStream(zip, FileMode.CreateNew, FileAccess.Write))
                await Download(name, target, UpdatePackage.MaxArchive);
            if (!await Task.Run(() => UpdateChecker.VerifyFileHash(zip, hash), token))
            {
                File.Delete(zip);
                throw new InvalidDataException("Archive hash mismatch.");
            }
            return new($"PulseLab {version} · SHA-256 ✓", zip, version.ToString(), hash);
        }
        catch (Exception ex) { AppLog.Write("Update check", ex); return new(Loc.T("update.error")); }
    }

    public static string? BeginInstall(UpdateCheckResult staged)
    {
        if (!IsConfigured || staged.StagedZip == null || staged.Hash == null || !Version.TryParse(staged.Version, out var version)
            || !UpdateChecker.IsNewer(Version.Parse(CurrentVersion), version)) return Loc.T("nav.updateOff");
        try
        {
            string install = Path.GetDirectoryName(Environment.ProcessPath!)!;
            if (File.Exists(Path.Combine(install, "Uninstall.exe")) || !File.Exists(Path.Combine(install, "PulseLab.install")) || install.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(install, "cli", "pulselab.exe")) || !File.Exists(Path.Combine(install, "PulseLab.dll")))
                throw new InvalidOperationException("Updates require a dedicated published folder.");

            string work = Path.GetDirectoryName(staged.StagedZip)!;
            string stage = install + ".stage-" + Guid.NewGuid().ToString("N");
            UpdatePackage.Extract(staged.StagedZip, staged.Hash, stage);
            UpdatePackage.ValidateVersion(stage, version);
            UpdatePackage.ValidateContents(stage);
            string digest = UpdateChecker.ComputeSha256(Path.Combine(stage, "SHA256SUMS.txt"));
            string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
            string script = Path.Combine(work, "swap.ps1");
            string log = Path.Combine(work, "swap.log");
            File.WriteAllText(script, Resource("Swap.ps1") +
                $"\r\nStart-PulseSwap {Environment.ProcessId} {Quote(install)} {Quote(stage)} {Quote(log)} {Quote(digest)}", new UTF8Encoding(true));
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
            };
            using var child = Process.Start(start);
            if (child == null) throw new InvalidOperationException("Could not start the update helper.");
            return null;
        }
        catch (Exception ex) { AppLog.Write("Update install", ex); return Loc.T("update.error"); }
    }
}
