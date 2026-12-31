using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PulseLab.Core;

namespace PulseLab.Tests;

public class UpdatePackageTests
{
    [Fact]
    public void SignatureBindsExactVersionAndArchiveHash()
    {
        using var signer = RSA.Create(2048);
        using var wrong = RSA.Create(2048);
        string key = signer.ExportSubjectPublicKeyInfoPem();
        string hash = new('a', 64);
        var sums = Encoding.ASCII.GetBytes($"{hash}  PulseLab-v1.2.3-win-x64.zip\r\n");
        var sig = signer.SignData(sums, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Assert.Equal(hash, UpdatePackage.Authenticate(sums, sig, key, new(1, 2, 3)));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Authenticate(sums, sig, key, new(1, 2, 4)));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Authenticate(sums, sig, wrong.ExportSubjectPublicKeyInfoPem(), new(1, 2, 3)));
        sums[0]++;
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Authenticate(sums, sig, key, new(1, 2, 3)));
    }

    [Fact]
    public void RequiresOnePublicSpkiPinAndOneSignedManifestLine()
    {
        using var rsa = RSA.Create(2048);
        using var weak = RSA.Create(1024);
        string key = rsa.ExportSubjectPublicKeyInfoPem();
        Assert.True(UpdatePackage.HasValidPin(key));
        Assert.False(UpdatePackage.HasValidPin(rsa.ExportPkcs8PrivateKeyPem()));
        Assert.False(UpdatePackage.HasValidPin(weak.ExportSubjectPublicKeyInfoPem()));
        Assert.False(UpdatePackage.HasValidPin(key + "\n" + key));
        Assert.False(UpdatePackage.HasValidPin("-----BEGIN PUBLIC KEY-----\nAQID\n-----END PUBLIC KEY-----"));
        Assert.False(UpdatePackage.HasValidPin(null));
        string line = new string('a', 64) + "  PulseLab-v1.2.3-win-x64.zip";
        foreach (string text in new[] { line + "\r", line + "\n" + line, line + " ", line.Replace("x64", "arm64") })
        {
            var data = Encoding.ASCII.GetBytes(text);
            var signature = rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            Assert.Throws<InvalidDataException>(() => UpdatePackage.Authenticate(data, signature, key, new(1, 2, 3)));
        }
        Assert.Throws<InvalidDataException>(() => UpdatePackage.Authenticate(Encoding.ASCII.GetBytes(line), [], key, new(1, 2, 3)));
    }

    [Fact]
    public void ChecksInnerManifestBeforeSwappingDirectories()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "test.txt");
            string manifest = Path.Combine(dir.FullName, "SHA256SUMS.txt");
            File.WriteAllText(path, "expected");
            string line = UpdateChecker.ComputeSha256(path) + "  test.txt\n";
            File.WriteAllText(manifest, line);
            UpdatePackage.ValidateContents(dir.FullName);
            File.AppendAllText(manifest, line);
            Assert.Throws<InvalidDataException>(() => UpdatePackage.ValidateContents(dir.FullName));
            File.WriteAllText(manifest, line);
            File.AppendAllText(path, "unexpected");
            Assert.Throws<InvalidDataException>(() => UpdatePackage.ValidateContents(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task FailedOrOversizedCopyCannotComplete()
    {
        using var input = new MemoryStream(new byte[12]);
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdatePackage.CopyBoundedAsync(input, output, 11, default));
        Assert.Empty(output.ToArray());
        input.Position = 0;
        output.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => UpdatePackage.CopyBoundedAsync(input, output, 12, default));
    }

    [Fact]
    public void CheckPublishedArchiveWhenProvided()
    {
        if (Environment.GetEnvironmentVariable("PULSELAB_VERIFY_ZIP") is not string zip) return;
        var parent = Directory.CreateTempSubdirectory();
        try
        {
            string stage = Path.Combine(parent.FullName, "stage");
            UpdatePackage.Extract(zip, UpdateChecker.ComputeSha256(zip), stage);
            var version = typeof(UpdatePackage).Assembly.GetName().Version!;
            UpdatePackage.ValidateVersion(stage, Version.Parse(version.ToString(3)));
            UpdatePackage.ValidateContents(stage);
            if (Environment.GetEnvironmentVariable("PULSELAB_VERIFY_RELEASE") is string key)
            {
                string root = Path.GetDirectoryName(zip)!;
                string digest = UpdatePackage.Authenticate(File.ReadAllBytes(Path.Combine(root, "SHA256SUMS.txt")),
                    File.ReadAllBytes(Path.Combine(root, "SHA256SUMS.sig")), File.ReadAllText(key), Version.Parse(version.ToString(3)));
                Assert.True(UpdateChecker.VerifyFileHash(zip, digest));
            }
            Assert.Throws<InvalidDataException>(() => UpdatePackage.ValidateVersion(stage, new Version(99, 88, 77)));
        }
        finally { parent.Delete(true); }
    }

    [Theory]
    [InlineData("../bad")]
    [InlineData("C:\\bad")]
    [InlineData("cli\\..\\bad")]
    [InlineData("x:ads")]
    [InlineData("CON.txt")]
    [InlineData("PULSELAB.exe")]
    [InlineData("cli/./test")]
    [InlineData(null)]
    [InlineData("docs/good.md")]
    public void ExtractionRequiresSafeCompletePackage(string? name)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string zip = Path.Combine(dir.FullName, "test.zip");
            string stage = Path.Combine(dir.FullName, "stage");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string file in new[] { "PulseLab.exe", "PulseLab.dll", "cli/pulselab.exe", "cli/pulselab.dll" }) archive.CreateEntry(file);
                archive.CreateEntry("PulseLab.install");
                if (name != null)
                {
                    archive.CreateEntry("SHA256SUMS.txt");
                    archive.CreateEntry(name);
                }
            }
            Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(zip, "bad", stage));
            string hash = UpdateChecker.ComputeSha256(zip);
            if (name == "docs/good.md")
            {
                UpdatePackage.Extract(zip, hash, stage);
                Assert.True(File.Exists(Path.Combine(stage, name)));
            }
            else Assert.Throws<InvalidDataException>(() => UpdatePackage.Extract(zip, hash, stage));
        }
        finally { dir.Delete(true); }
    }
}
