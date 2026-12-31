using System.Security.Cryptography;
using System.Text;
using PulseLab.Core;

namespace PulseLab.Tests;

public class UpdateTests
{
    private const string SampleRelease = """
        {
          "tag_name": "v0.4.0",
          "html_url": "https://github.com/example/PulseLab/releases/tag/v0.4.0",
          "body": "Fixes and polish.",
          "assets": [
            { "name": "PulseLab-v0.4.0-win-x64.zip", "browser_download_url": "https://github.com/example/PulseLab/releases/download/v0.4.0/PulseLab-v0.4.0-win-x64.zip", "size": 123456 },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/example/PulseLab/releases/download/v0.4.0/SHA256SUMS.txt", "size": 512 },
            { "name": "evil.zip", "browser_download_url": "http://insecure.example/evil.zip", "size": 1 }
          ]
        }
        """;

    [Fact]
    public void ParseRelease_ReadsTagVersionAndHttpsAssets()
    {
        UpdateRelease? release = UpdateChecker.ParseRelease(SampleRelease);

        Assert.NotNull(release);
        Assert.Equal("v0.4.0", release.Tag);
        Assert.Equal(new Version(0, 4, 0), release.Version);
        Assert.Equal(2, release.Assets.Count); // http asset is dropped
        Assert.All(release.Assets, a => Assert.StartsWith("https://", a.DownloadUrl));
        Assert.Equal("PulseLab-v0.4.0-win-x64.zip", release.Assets[0].Name);
    }

    [Fact]
    public void ParseRelease_RejectsGarbage()
    {
        Assert.Null(UpdateChecker.ParseRelease("not json"));
        Assert.Null(UpdateChecker.ParseRelease("{}"));
        Assert.Null(UpdateChecker.ParseRelease("[]"));
    }

    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("V0.10.2", 0, 10, 2)]
    [InlineData("2.0", 2, 0, 0)]
    [InlineData("nightly", 0, 0, 0)]
    public void ParseVersion_HandlesCommonTags(string tag, int major, int minor, int build)
    {
        Version version = UpdateChecker.ParseVersion(tag);
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(build, version.Build < 0 ? 0 : version.Build);
    }

    [Fact]
    public void IsNewer_ComparesCorrectly()
    {
        Assert.True(UpdateChecker.IsNewer(new Version(0, 3, 0), new Version(0, 3, 1)));
        Assert.False(UpdateChecker.IsNewer(new Version(0, 3, 0), new Version(0, 3, 0)));
        Assert.False(UpdateChecker.IsNewer(new Version(0, 4, 0), new Version(0, 3, 9)));
        Assert.False(UpdateChecker.IsNewer(new Version(0, 3, 0, 0), new Version(0, 3)));
    }

    [Fact]
    public void VerifyFileHash_MatchesComputedHash()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pulselab-hash-{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes("pulselab test payload"));
            string expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pulselab test payload"))).ToLowerInvariant();

            Assert.True(UpdateChecker.VerifyFileHash(path, expected));
            Assert.True(UpdateChecker.VerifyFileHash(path, expected.ToUpperInvariant()));
            Assert.False(UpdateChecker.VerifyFileHash(path, new string('0', 64)));
            Assert.False(UpdateChecker.VerifyFileHash(path, null));
            Assert.False(UpdateChecker.VerifyFileHash(path, "abc"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("\"draft\":true")]
    [InlineData("\"prerelease\":true")]
    [InlineData("\"draft\":1")]
    [InlineData("\"assets\":[null]")]
    [InlineData("\"assets\":[{\"size\":\"1\"}]")]
    public void RejectsNonReleaseAndMalformedMetadata(string field) =>
        Assert.Null(UpdateChecker.ParseRelease("{\"tag_name\":\"v1.2.3\"," + field + "}"));

    [Fact]
    public void RejectsMissingAmbiguousOversizeAndOffRepositoryDownloads()
    {
        var release = UpdateChecker.ParseRelease(SampleRelease)!;
        var sums = release.Assets[1];
        UpdateAsset Read(params UpdateAsset[] assets) =>
            UpdateChecker.RequireAsset(release with { Assets = assets }, "example/PulseLab", sums.Name, 512);
        Assert.Equal(sums, Read(sums));
        Assert.Throws<InvalidDataException>(() => Read());
        Assert.Throws<InvalidDataException>(() => Read(sums, sums with { Name = sums.Name.ToLowerInvariant() }));
        Assert.Throws<InvalidDataException>(() => Read(sums with { Size = 513 }));
        Assert.Throws<InvalidDataException>(() => Read(sums with { Size = 0 }));
        Assert.Throws<InvalidDataException>(() => Read(sums with { DownloadUrl = sums.DownloadUrl.Replace("example", "other") }));
        Assert.Throws<InvalidDataException>(() => Read(sums with { DownloadUrl = sums.DownloadUrl + "?redirect" }));
    }
}
