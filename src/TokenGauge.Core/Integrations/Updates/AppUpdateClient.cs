using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace TokenGauge.Core;

public sealed partial class AppUpdateClient : IAppUpdateClient, IDisposable
{
    private const int MaxRedirects = 3;
    private const int BufferSize = 64 * 1024;
    private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(20);

    private readonly IReadOnlyList<AppUpdateSource> _sources;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly bool _allowLoopbackHttp;

    public AppUpdateClient(
        IReadOnlyList<AppUpdateSource>? sources = null,
        HttpMessageHandler? handler = null,
        bool allowLoopbackHttpForTests = false)
    {
        _sources = sources is { Count: > 0 } ? sources : AppUpdateOrigins.DefaultSources;
        _allowLoopbackHttp = allowLoopbackHttpForTests;
        var effectiveHandler = handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        _ownsHttp = handler is null;
        _http = new HttpClient(effectiveHandler, disposeHandler: _ownsHttp)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("TokenGauge-Updater/1.0");
    }

    public async Task<AppUpdateManifest> FetchManifestAsync(CancellationToken ct = default)
    {
        AppUpdateException? lastError = null;
        for (var i = 0; i < _sources.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var source = _sources[i];
            try
            {
                return await FetchManifestFromSourceAsync(source, ct).ConfigureAwait(false);
            }
            catch (AppUpdateException ex) when (ex.Kind is AppUpdateErrorKind.Network or AppUpdateErrorKind.Timeout or AppUpdateErrorKind.ServerError or AppUpdateErrorKind.NotFound
                                                && i + 1 < _sources.Count)
            {
                lastError = ex;
            }
        }
        throw lastError ?? new AppUpdateException("未配置可用的更新源。", AppUpdateErrorKind.Network);
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateManifest manifest,
        string destinationPartPath,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(destinationPartPath))
            throw new ArgumentException("下载目标路径不能为空。", nameof(destinationPartPath));

        var source = _sources.FirstOrDefault(s => string.Equals(s.Name, manifest.SourceName, StringComparison.Ordinal))
            ?? _sources[0];
        var asset = manifest.InstallerAsset;
        if (!source.IsTrustedDownloadUri(asset.DownloadUri, _allowLoopbackHttp))
            throw new AppUpdateException("安装包地址不在受信任的 HTTPS 来源白名单内。", AppUpdateErrorKind.UntrustedSource);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(DownloadTimeout);

        var parentDir = Path.GetDirectoryName(destinationPartPath);
        if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

        var succeeded = false;
        try
        {
            using var response = source.IsRegistry
                ? await SendRegistryBlobAsync(asset.DownloadUri, await GetRegistryTokenAsync(deadline.Token).ConfigureAwait(false),
                    deadline.Token).ConfigureAwait(false)
                : await SendValidatedAsync(
                asset.DownloadUri,
                source,
                acceptHeader: "application/octet-stream",
                requestIdentityEncoding: true,
                deadline.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw MapStatusError(response.StatusCode, isManifest: false);

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > AppUpdateManifestParser.MaxInstallerBytes)
                throw new AppUpdateException("安装包体积超过安全上限，已中止下载。", AppUpdateErrorKind.SizeExceeded);
            if (contentLength is > 0 && contentLength.Value != asset.Size)
                throw new AppUpdateException("安装包大小与更新清单不一致，已中止下载。", AppUpdateErrorKind.SizeExceeded);

            var totalExpected = contentLength is > 0 ? contentLength.Value : asset.Size;
            progress?.Report(new AppUpdateProgress(AppUpdateStage.Downloading, 0, totalExpected));

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var networkStream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            await using (var fileStream = new FileStream(
                destinationPartPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[BufferSize];
                long received = 0;
                var lastReportTick = Environment.TickCount64;
                var lastReportedPercent = -1;

                while (true)
                {
                    var read = await networkStream.ReadAsync(buffer.AsMemory(0, buffer.Length), deadline.Token).ConfigureAwait(false);
                    if (read == 0) break;

                    received += read;
                    if (received > AppUpdateManifestParser.MaxInstallerBytes || received > asset.Size)
                        throw new AppUpdateException("安装包下载体积超出清单声明，已中止下载。", AppUpdateErrorKind.SizeExceeded);

                    hasher.AppendData(buffer, 0, read);
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), deadline.Token).ConfigureAwait(false);

                    var now = Environment.TickCount64;
                    var pct = totalExpected > 0 ? (int)(received * 100 / totalExpected) : -1;
                    if (now - lastReportTick >= 120 || pct != lastReportedPercent)
                    {
                        progress?.Report(new AppUpdateProgress(AppUpdateStage.Downloading, received, totalExpected));
                        lastReportTick = now;
                        lastReportedPercent = pct;
                    }
                }

                await fileStream.FlushAsync(deadline.Token).ConfigureAwait(false);
                if (received != asset.Size)
                    throw new AppUpdateException("安装包下载不完整，请重试。", AppUpdateErrorKind.SizeExceeded);
            }

            progress?.Report(new AppUpdateProgress(AppUpdateStage.Verifying, asset.Size, asset.Size));
            var computedHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(computedHash),
                System.Text.Encoding.ASCII.GetBytes(asset.Sha256)))
            {
                throw new AppUpdateException("安装包 SHA-256 校验未通过，文件已删除。", AppUpdateErrorKind.HashMismatch);
            }

            succeeded = true;
            return computedHash;
        }
        catch (AppUpdateException)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            throw new AppUpdateException("已取消更新下载。", AppUpdateErrorKind.Cancelled, inner: ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new AppUpdateException("安装包下载超时，请稍后重试。", AppUpdateErrorKind.Timeout, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AppUpdateException("下载安装包时网络连接失败。", AppUpdateErrorKind.Network, inner: ex);
        }
        catch (IOException ex)
        {
            throw new AppUpdateException("写入安装包文件失败，请检查磁盘空间和权限。", AppUpdateErrorKind.IoError, inner: ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AppUpdateException("无法写入更新缓存目录，请检查目录权限。", AppUpdateErrorKind.IoError, inner: ex);
        }
        finally
        {
            if (!succeeded) TryDeleteFile(destinationPartPath);
        }
    }

    private async Task<AppUpdateManifest> FetchManifestFromSourceAsync(AppUpdateSource source, CancellationToken ct)
    {
        if (!source.IsTrustedManifestUri(source.ManifestUri, _allowLoopbackHttp))
            throw new AppUpdateException("更新清单地址不在受信任的 HTTPS 来源白名单内。", AppUpdateErrorKind.UntrustedSource);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(ManifestTimeout);

        try
        {
            if (source.IsRegistry)
                return await FetchRegistryUpdateAsync(source, deadline.Token).ConfigureAwait(false);

            using var response = await SendValidatedAsync(
                source.ManifestUri,
                source,
                acceptHeader: "application/json",
                requestIdentityEncoding: false,
                deadline.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw MapStatusError(response.StatusCode, isManifest: true);

            if (response.Content.Headers.ContentLength is > AppUpdateManifestParser.MaxManifestBytes)
                throw new AppUpdateException("更新清单体积过大，已停止读取。", AppUpdateErrorKind.InvalidManifest);

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var remaining = (int)Math.Min(buffer.Length, AppUpdateManifestParser.MaxManifestBytes + 1 - body.Length);
                var read = await stream.ReadAsync(buffer.AsMemory(0, remaining), deadline.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (body.Length + read > AppUpdateManifestParser.MaxManifestBytes)
                    throw new AppUpdateException("更新清单体积过大，已停止读取。", AppUpdateErrorKind.InvalidManifest);
                body.Write(buffer, 0, read);
            }

            using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
            return AppUpdateManifestParser.Parse(document.RootElement, source, _allowLoopbackHttp);
        }
        catch (AppUpdateException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new AppUpdateException("更新清单 JSON 格式无效。", AppUpdateErrorKind.InvalidManifest, inner: ex);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            throw new AppUpdateException("已取消检查更新。", AppUpdateErrorKind.Cancelled, inner: ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new AppUpdateException("检查更新超时，请稍后重试。", AppUpdateErrorKind.Timeout, inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AppUpdateException("无法连接到更新服务器，请检查网络或代理设置。", AppUpdateErrorKind.Network, inner: ex);
        }
        catch (IOException ex)
        {
            throw new AppUpdateException("读取更新清单失败。", AppUpdateErrorKind.Network, inner: ex);
        }
    }

    private async Task<HttpResponseMessage> SendValidatedAsync(
        Uri initialUri,
        AppUpdateSource source,
        string acceptHeader,
        bool requestIdentityEncoding,
        CancellationToken ct)
    {
        var currentUri = initialUri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!source.IsTrustedDownloadUri(currentUri, _allowLoopbackHttp))
                throw new AppUpdateException("更新请求目标不在受信任的 HTTPS 来源白名单内。", AppUpdateErrorKind.UntrustedSource);

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptHeader));
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            if (requestIdentityEncoding)
                request.Headers.AcceptEncoding.ParseAdd("identity");

            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!IsRedirectStatus(response.StatusCode))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || hop == MaxRedirects)
                throw new AppUpdateException("更新服务器重定向无效或次数过多。", AppUpdateErrorKind.UntrustedSource);

            var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
            if (!source.IsTrustedDownloadUri(nextUri, _allowLoopbackHttp))
                throw new AppUpdateException("更新服务器尝试跳转到未受信任的来源，已拦截。", AppUpdateErrorKind.UntrustedSource);

            currentUri = nextUri;
        }

        throw new AppUpdateException("更新服务器重定向次数过多。", AppUpdateErrorKind.UntrustedSource);
    }

    private static bool IsRedirectStatus(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static AppUpdateException MapStatusError(HttpStatusCode statusCode, bool isManifest)
    {
        var code = (int)statusCode;
        var target = isManifest ? "更新清单" : "安装包";
        return code switch
        {
            404 => new AppUpdateException($"更新服务器上尚未找到{target}（HTTP 404）。", AppUpdateErrorKind.NotFound, code),
            403 => new AppUpdateException($"无法访问更新服务器上的{target}（HTTP 403）。", AppUpdateErrorKind.ServerError, code),
            >= 500 => new AppUpdateException($"更新服务器暂时不可用（HTTP {code}）。", AppUpdateErrorKind.ServerError, code),
            _ => new AppUpdateException($"获取{target}失败（HTTP {code}）。", AppUpdateErrorKind.ServerError, code)
        };
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败时忽略，后续启动会再次清扫 .part 文件。
        }
    }

    public void Dispose() => _http.Dispose();
}
