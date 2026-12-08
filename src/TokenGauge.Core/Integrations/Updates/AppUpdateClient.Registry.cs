using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace TokenGauge.Core;

public sealed partial class AppUpdateClient
{
    private async Task<string> GetRegistryTokenAsync(CancellationToken ct)
    {
        using var response = await SendRegistryRequestAsync(new Uri(AppUpdateOrigins.TokenUrl), "application/json", null, ct)
            .ConfigureAwait(false);
        using var document = JsonDocument.Parse(await ReadRegistryJsonAsync(response, ct).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("token", out var property) || property.ValueKind != JsonValueKind.String ||
            property.GetString() is not { Length: > 0 and <= 8192 } token ||
            !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '=' or '+' or '/'))
            throw new AppUpdateException("GitHub Packages 未返回有效的匿名下载令牌。", AppUpdateErrorKind.InvalidManifest);
        return token;
    }

    private async Task<AppUpdateManifest> FetchRegistryUpdateAsync(AppUpdateSource source, CancellationToken ct)
    {
        var token = await GetRegistryTokenAsync(ct).ConfigureAwait(false);
        using var manifest = await SendRegistryRequestAsync(source.ManifestUri, AppUpdateOrigins.OciManifestType, token, ct)
            .ConfigureAwait(false);
        using var document = JsonDocument.Parse(await ReadRegistryJsonAsync(manifest, ct).ConfigureAwait(false));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 2 ||
            !root.TryGetProperty("config", out var config) || config.ValueKind != JsonValueKind.Object ||
            !config.TryGetProperty("mediaType", out var type) || type.ValueKind != JsonValueKind.String ||
            type.GetString() != AppUpdateOrigins.UpdateConfigType ||
            !config.TryGetProperty("digest", out var digestProperty) || digestProperty.ValueKind != JsonValueKind.String ||
            digestProperty.GetString() is not { } digest || !AppUpdateOrigins.IsDigest(digest) ||
            !config.TryGetProperty("size", out var sizeProperty) || sizeProperty.ValueKind != JsonValueKind.Number ||
            !sizeProperty.TryGetInt32(out var size) || size is <= 0 or > AppUpdateManifestParser.MaxManifestBytes)
            throw new AppUpdateException("GitHub Packages 更新清单描述无效。", AppUpdateErrorKind.InvalidManifest);

        using var content = await SendRegistryBlobAsync(new Uri(source.BaseUri.AbsoluteUri + digest), token, ct)
            .ConfigureAwait(false);
        var bytes = await ReadRegistryJsonAsync(content, ct).ConfigureAwait(false);
        if (bytes.Length != size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
            throw new AppUpdateException("GitHub Packages 更新清单校验未通过。", AppUpdateErrorKind.HashMismatch);

        using var update = JsonDocument.Parse(bytes);
        return AppUpdateManifestParser.Parse(update.RootElement, source);
    }

    private async Task<HttpResponseMessage> SendRegistryBlobAsync(Uri uri, string token, CancellationToken ct)
    {
        if (!AppUpdateOrigins.DefaultSources[0].IsTrustedDownloadUri(uri))
            throw new AppUpdateException("GitHub Packages 文件地址无效。", AppUpdateErrorKind.UntrustedSource);

        // 注册表令牌只发送给注册表。内容分发地址必须指向同一内容摘要。
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!IsRedirectStatus(response.StatusCode)) return response;
        using (response)
        {
            var location = response.Headers.Location;
            var expectedDigest = uri.AbsolutePath[AppUpdateOrigins.BlobPath.Length..];
            if (location is not { IsAbsoluteUri: true } || location.Scheme != Uri.UriSchemeHttps || location.Port != 443 ||
                location.Host != AppUpdateOrigins.RegistryCdnHost || !string.IsNullOrEmpty(location.UserInfo) ||
                !string.IsNullOrEmpty(location.Fragment) || !AppUpdateOrigins.IsRegistryCdnBlobPath(location.AbsolutePath, expectedDigest))
                throw new AppUpdateException("GitHub Packages 跳转地址未通过核对。", AppUpdateErrorKind.UntrustedSource);

            using var download = new HttpRequestMessage(HttpMethod.Get, location);
            download.Headers.AcceptEncoding.ParseAdd("identity");
            var result = await _http.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!IsRedirectStatus(result.StatusCode)) return result;
            result.Dispose();
            throw new AppUpdateException("GitHub Packages 下载跳转次数过多。", AppUpdateErrorKind.UntrustedSource);
        }
    }

    private async Task<HttpResponseMessage> SendRegistryRequestAsync(Uri uri, string accept, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!IsRedirectStatus(response.StatusCode)) return response;
        response.Dispose();
        throw new AppUpdateException("GitHub Packages 清单或令牌地址不允许跳转。", AppUpdateErrorKind.UntrustedSource);
    }

    private static async Task<byte[]> ReadRegistryJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw MapStatusError(response.StatusCode, isManifest: true);
        const int limit = AppUpdateManifestParser.MaxManifestBytes;
        if (response.Content.Headers.ContentLength > limit)
            throw new AppUpdateException("更新清单体积过大，已停止读取。", AppUpdateErrorKind.InvalidManifest);

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit + 1 - (int)body.Length)), ct)
                .ConfigureAwait(false);
            if (read == 0) return body.ToArray();
            if (body.Length + read > limit)
                throw new AppUpdateException("更新清单体积过大，已停止读取。", AppUpdateErrorKind.InvalidManifest);
            body.Write(buffer, 0, read);
        }
    }
}
