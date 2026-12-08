using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public sealed class RegistryUpdateTests
{
    [Theory]
    [InlineData("https://pkg-containers.githubusercontent.com/ghcrblobs16/blobs/{digest}")]
    [InlineData("https://pkg-containers.githubusercontent.com/ghcr1/blobs/{digest}")]
    [InlineData("https://pkg-containers.githubusercontent.com/ghcrblobs16/blobs/{digest}", false, true)]
    [InlineData("https://unexpected.example.invalid/ghcrblobs16/blobs/{digest}", true)]
    [InlineData("https://pkg-containers.githubusercontent.com:444/ghcrblobs16/blobs/{digest}", true)]
    [InlineData("https://pkg-containers.githubusercontent.com/ghcrblobsab/blobs/{digest}", true)]
    [InlineData("https://pkg-containers.githubusercontent.com/ghcrblobs16/blobs/sha256:0000000000000000000000000000000000000000000000000000000000000000", true)]
    public async Task PublicPackageVerifiesContentAndDoesNotForwardAuthorization(
        string installerLocation, bool untrustedRedirect = false, bool wrongDigest = false)
    {
        var installer = Encoding.UTF8.GetBytes("fictional installer");
        var installerHash = Hash(installer);
        var installerUrl = AppUpdateOrigins.DefaultBaseUrl + "sha256:" + installerHash;
        var config = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "2.2.0",
            assets = new[] { new
            {
                name = "TokenGauge-2.2.0-windows-x64-setup.exe",
                platform = "windows-x64",
                kind = "installer",
                url = installerUrl,
                size = installer.Length,
                sha256 = installerHash
            } }
        });
        var configDigest = "sha256:" + (wrongDigest ? new string('0', 64) : Hash(config));
        var configUrl = AppUpdateOrigins.DefaultBaseUrl + configDigest;
        var configRead = false;
        var installerRead = false;

        using var handler = new StubHandler(req =>
        {
            var uri = req.RequestUri!;
            Assert.False(req.Headers.Contains("Cookie"));
            if (uri.AbsoluteUri == AppUpdateOrigins.TokenUrl)
            {
                Assert.Null(req.Headers.Authorization);
                return Ok(Encoding.UTF8.GetBytes("""{"token":"test-anonymous-token"}"""));
            }
            if (uri.Host == AppUpdateOrigins.PrimaryHost)
            {
                Assert.Equal("test-anonymous-token", req.Headers.Authorization?.Parameter);
                if (uri.AbsoluteUri == AppUpdateOrigins.DefaultManifestUrl)
                    return Ok(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        schemaVersion = 2,
                        config = new { mediaType = AppUpdateOrigins.UpdateConfigType, digest = configDigest, size = config.Length }
                    }));

                Assert.Contains(uri.AbsoluteUri, new[] { configUrl, installerUrl });
                var digest = uri.AbsolutePath[AppUpdateOrigins.BlobPath.Length..];
                var location = uri.AbsoluteUri == configUrl
                    ? $"https://pkg-containers.githubusercontent.com/ghcrblobs01/blobs/{digest}"
                    : installerLocation.Replace("{digest}", digest, StringComparison.Ordinal);
                var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                redirect.Headers.Location = new Uri($"{location}?signature=sample");
                return redirect;
            }
            Assert.Equal(AppUpdateOrigins.RegistryCdnHost, uri.Host);
            Assert.Null(req.Headers.Authorization);
            if (uri.AbsolutePath.EndsWith(configDigest, StringComparison.Ordinal))
            {
                configRead = true;
                return Ok(config);
            }
            Assert.EndsWith(installerHash, uri.AbsolutePath, StringComparison.Ordinal);
            installerRead = true;
            return Ok(installer);
        });

        using var client = new AppUpdateClient(handler: handler);
        if (wrongDigest)
        {
            var error = await Assert.ThrowsAsync<AppUpdateException>(() => client.FetchManifestAsync());
            Assert.Equal(AppUpdateErrorKind.HashMismatch, error.Kind);
            Assert.True(configRead);
            Assert.False(installerRead);
            return;
        }

        var manifest = await client.FetchManifestAsync();
        Assert.True(configRead);
        Assert.Equal(AppVersion.Parse("2.2.0"), manifest.Version);
        var path = Path.Combine(Path.GetTempPath(), $"TokenGauge-{Guid.NewGuid():N}.part");
        try
        {
            if (untrustedRedirect)
            {
                var error = await Assert.ThrowsAsync<AppUpdateException>(() => client.DownloadInstallerAsync(manifest, path));
                Assert.Equal(AppUpdateErrorKind.UntrustedSource, error.Kind);
                Assert.False(File.Exists(path));
                Assert.False(installerRead);
            }
            else
            {
                Assert.Equal(installerHash, await client.DownloadInstallerAsync(manifest, path));
                Assert.True(installerRead);
                Assert.Equal(installer, await File.ReadAllBytesAsync(path));
            }
        }
        finally { File.Delete(path); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
