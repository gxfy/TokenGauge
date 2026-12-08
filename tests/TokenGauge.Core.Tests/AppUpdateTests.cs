using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class AppUpdateTests
{
    private static readonly AppUpdateSource PrimarySource = new(
        "test", new Uri("https://updates.example.invalid/tokengauge/latest.json"),
        new Uri("https://updates.example.invalid/tokengauge/"),
        [new AppUpdateOriginRule("updates.example.invalid", 443, "/tokengauge/")]);

    [Theory]
    [InlineData("1.9.0", "1.9.0", 0)]
    [InlineData("v1.9.0", "1.9.0.0", 0)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.9.0", "1.9.0-rc.1", 1)]
    [InlineData("1.9.0-beta.2", "1.9.0-beta.1", 1)]
    [InlineData("1.9.0-beta.10", "1.9.0-beta.2", 1)]
    [InlineData("1.9.0+abc123", "1.9.0", 0)]
    public void VersionComparisonFollowsSemVerOrdering(string leftRaw, string rightRaw, int expectedSign)
    {
        var left = AppVersion.Parse(leftRaw);
        var right = AppVersion.Parse(rightRaw);
        Assert.Equal(expectedSign, Math.Sign(left.CompareTo(right)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.-2.0")]
    [InlineData("1.a.0")]
    [InlineData("1.9.0-")]
    [InlineData("1.9.0-bad_pre")]
    public void InvalidVersionStringsAreRejected(string raw)
    {
        Assert.False(AppVersion.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("https://updates.example.invalid/tokengauge/latest.json", true)]
    [InlineData("https://updates.example.invalid/tokengauge/TokenGauge-1.9.1-windows-x64-setup.exe", true)]
    [InlineData("http://updates.example.invalid/tokengauge/latest.json", false)]
    [InlineData("https://updates.example.invalid:8443/tokengauge/latest.json", false)]
    [InlineData("https://evil.example.invalid:8443/tokengauge/latest.json", false)]
    [InlineData("https://updates.example.invalid/other/latest.json", false)]
    [InlineData("https://updates.example.invalid/tokengauge/../secret.txt", false)]
    [InlineData("https://updates.example.invalid/tokengauge/%2e%2e/secret.txt", false)]
    [InlineData("https://user:pass@updates.example.invalid/tokengauge/latest.json", false)]
    public void OriginRuleEnforcesFixedHttpsHostPortAndPrefix(string url, bool expected)
    {
        var uri = new Uri(url);
        Assert.Equal(expected, PrimarySource.IsTrustedDownloadUri(uri));
    }

    [Theory]
    [InlineData("TokenGauge-1.9.1-windows-x64-setup.exe", true)]
    [InlineData("../evil.exe", false)]
    [InlineData("sub/TokenGauge-setup.exe", false)]
    [InlineData("sub\\TokenGauge-setup.exe", false)]
    [InlineData("C:evil.exe", false)]
    [InlineData("..", false)]
    [InlineData("bad name.exe", false)]
    public void AssetFileNameSafetyCheckBlocksTraversalAndPaths(string name, bool expected)
    {
        Assert.Equal(expected, AppUpdateManifestParser.IsSafeAssetFileName(name));
    }

    [Fact]
    public void ManifestParserSelectsInstallerAndResolvesRelativeUrl()
    {
        var hash = new string('a', 64);
        var json = $$"""
            {
              "version": "1.9.1",
              "publishedAt": "2026-12-06T09:00:00Z",
              "notes": "修复若干问题",
              "minUpgradeFrom": "1.5.0",
              "assets": [
                {
                  "name": "TokenGauge-1.9.1-windows-x64.zip",
                  "platform": "windows-x64",
                  "kind": "portable",
                  "url": "TokenGauge-1.9.1-windows-x64.zip",
                  "size": 1000,
                  "sha256": "{{hash}}"
                },
                {
                  "name": "TokenGauge-1.9.1-windows-x64-setup.exe",
                  "platform": "windows-x64",
                  "kind": "installer",
                  "url": "TokenGauge-1.9.1-windows-x64-setup.exe",
                  "size": 2000,
                  "sha256": "{{hash.ToUpperInvariant()}}"
                }
              ]
            }
            """;

        using var doc = JsonDocument.Parse(json);
        var manifest = AppUpdateManifestParser.Parse(doc.RootElement, PrimarySource);

        Assert.Equal(AppVersion.Parse("1.9.1"), manifest.Version);
        Assert.Equal("TokenGauge-1.9.1-windows-x64-setup.exe", manifest.InstallerAsset.Name);
        Assert.Equal("https://updates.example.invalid/tokengauge/TokenGauge-1.9.1-windows-x64-setup.exe", manifest.InstallerAsset.DownloadUri.AbsoluteUri);
        Assert.Equal(hash, manifest.InstallerAsset.Sha256);

        var evalNew = AppUpdateManifestParser.Evaluate(AppVersion.Parse("1.9.0"), manifest, DateTimeOffset.UtcNow);
        Assert.Equal(AppUpdateAvailability.UpdateAvailable, evalNew.Availability);

        var evalSame = AppUpdateManifestParser.Evaluate(AppVersion.Parse("1.9.1"), manifest, DateTimeOffset.UtcNow);
        Assert.Equal(AppUpdateAvailability.UpToDate, evalSame.Availability);

        var evalOld = AppUpdateManifestParser.Evaluate(AppVersion.Parse("1.4.0"), manifest, DateTimeOffset.UtcNow);
        Assert.Equal(AppUpdateAvailability.UpgradeUnsupported, evalOld.Availability);
    }

    [Fact]
    public void ManifestParserRejectsUntrustedDownloadOriginAndInvalidSha256()
    {
        var validHash = new string('b', 64);
        var untrustedJson = $$"""
            {
              "version": "1.9.1",
              "assets": [
                {
                  "name": "TokenGauge-1.9.1-windows-x64-setup.exe",
                  "platform": "windows-x64",
                  "kind": "installer",
                  "url": "https://other.example.invalid/TokenGauge-1.9.1-windows-x64-setup.exe",
                  "size": 1024,
                  "sha256": "{{validHash}}"
                }
              ]
            }
            """;
        using (var doc = JsonDocument.Parse(untrustedJson))
        {
            var ex = Assert.Throws<AppUpdateException>(() => AppUpdateManifestParser.Parse(doc.RootElement, PrimarySource));
            Assert.Equal(AppUpdateErrorKind.UntrustedSource, ex.Kind);
        }

        var badHashJson = """
            {
              "version": "1.9.1",
              "assets": [
                {
                  "name": "TokenGauge-1.9.1-windows-x64-setup.exe",
                  "platform": "windows-x64",
                  "kind": "installer",
                  "url": "https://updates.example.invalid/tokengauge/TokenGauge-1.9.1-windows-x64-setup.exe",
                  "size": 1024,
                  "sha256": "not-a-sha256"
                }
              ]
            }
            """;
        using (var doc = JsonDocument.Parse(badHashJson))
        {
            var ex = Assert.Throws<AppUpdateException>(() => AppUpdateManifestParser.Parse(doc.RootElement, PrimarySource));
            Assert.Equal(AppUpdateErrorKind.InvalidManifest, ex.Kind);
        }
    }

    [Fact]
    public async Task ClientRejectsRedirectToUntrustedOrigin()
    {
        using var handler = new StubHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("https://evil.example.invalid/latest.json");
            return resp;
        });
        using var client = new AppUpdateClient([PrimarySource], handler);
        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => client.FetchManifestAsync());
        Assert.Equal(AppUpdateErrorKind.UntrustedSource, ex.Kind);
    }

    [Fact]
    public async Task ClientFallsBackToSecondaryTrustedSourceOnServerError()
    {
        var secondary = new AppUpdateSource(
            "github-fallback",
            new Uri("https://releases.example.invalid/tokengauge/latest.json"),
            new Uri("https://releases.example.invalid/tokengauge/"),
            [new AppUpdateOriginRule("releases.example.invalid", 443, "/tokengauge/")]);
        var hash = new string('c', 64);

        using var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.Host == PrimarySource.BaseUri.Host)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    {
                      "version": "1.9.2",
                      "notes": "备源发布",
                      "assets": [
                        {
                          "name": "TokenGauge-1.9.2-windows-x64-setup.exe",
                          "platform": "windows-x64",
                          "kind": "installer",
                          "url": "https://releases.example.invalid/tokengauge/TokenGauge-1.9.2-windows-x64-setup.exe",
                          "size": 4096,
                          "sha256": "{{hash}}"
                        }
                      ]
                    }
                    """, Encoding.UTF8, "application/json")
            };
        });

        using var client = new AppUpdateClient([PrimarySource, secondary], handler);
        var manifest = await client.FetchManifestAsync();
        Assert.Equal("github-fallback", manifest.SourceName);
        Assert.Equal(AppVersion.Parse("1.9.2"), manifest.Version);
    }

    [Fact]
    public async Task ClientDownloadsStreamsVerifiesSha256AndDeletesPartOnMismatch()
    {
        var payload = Encoding.UTF8.GetBytes("FAKE-NSIS-INSTALLER-PAYLOAD-FOR-TEST-" + new string('X', 2048));
        var validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var wrongHash = new string('0', 64);

        var tempDir = Path.Combine(Path.GetTempPath(), "TokenGauge-core-upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            });
            using var client = new AppUpdateClient([PrimarySource], handler);

            var validManifest = MakeManifest("1.9.1", payload.Length, validHash);
            var okPart = Path.Combine(tempDir, "ok.part");
            var stages = new List<AppUpdateStage>();
            var progress = new SyncProgress<AppUpdateProgress>(p => stages.Add(p.Stage));

            var actualHash = await client.DownloadInstallerAsync(validManifest, okPart, progress);
            Assert.Equal(validHash, actualHash);
            Assert.True(File.Exists(okPart));
            Assert.Equal(payload, File.ReadAllBytes(okPart));
            Assert.Contains(AppUpdateStage.Downloading, stages);
            Assert.Contains(AppUpdateStage.Verifying, stages);

            var badManifest = MakeManifest("1.9.1", payload.Length, wrongHash);
            var badPart = Path.Combine(tempDir, "bad.part");
            var ex = await Assert.ThrowsAsync<AppUpdateException>(() => client.DownloadInstallerAsync(badManifest, badPart));
            Assert.Equal(AppUpdateErrorKind.HashMismatch, ex.Kind);
            Assert.False(File.Exists(badPart));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ClientRejectsOversizedManifest()
    {
        var huge = new string(' ', AppUpdateManifestParser.MaxManifestBytes + 64);
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(huge, Encoding.UTF8, "application/json")
        });
        using var client = new AppUpdateClient([PrimarySource], handler);
        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => client.FetchManifestAsync());
        Assert.Equal(AppUpdateErrorKind.InvalidManifest, ex.Kind);
    }

    private static AppUpdateManifest MakeManifest(string version, long size, string sha256)
    {
        var asset = new AppUpdateAsset(
            $"TokenGauge-{version}-windows-x64-setup.exe",
            "windows-x64",
            "installer",
            new Uri($"https://updates.example.invalid/tokengauge/TokenGauge-{version}-windows-x64-setup.exe"),
            size,
            sha256);
        return new AppUpdateManifest(AppVersion.Parse(version), DateTimeOffset.UtcNow, "测试说明", null, [asset], asset, PrimarySource.Name);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
