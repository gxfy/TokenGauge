using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class UpdateControllerTests
{
    [Fact]
    public void SettingsEnableUpdateDefaultsAndPreserveSavedOptOut()
    {
        var dir = CreateTempDir();
        try
        {
            var store = new Storage(false, dir);
            Assert.True(store.LoadSettings().AutoDownloadUpdatesEnabled);

            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"SchemaVersion":1,"RefreshSeconds":60}""");
            var loaded = store.LoadSettings();
            Assert.True(loaded.AutoCheckUpdatesEnabled);
            Assert.True(loaded.AutoDownloadUpdatesEnabled);

            loaded.AutoCheckUpdates = false;
            loaded.AutoDownloadUpdates = false;
            store.SaveSettings(loaded);

            var reloaded = new Storage(false, dir).LoadSettings();
            Assert.False(reloaded.AutoCheckUpdatesEnabled);
            Assert.False(reloaded.AutoDownloadUpdatesEnabled);
        }
        finally { DeleteTempDir(dir); }
    }

    [Fact]
    public async Task EndToEndLoopbackCheckDownloadReuseVerifyAndLaunch()
    {
        var updatesDir = CreateTempDir();
        var payload = Encoding.UTF8.GetBytes("MZ-FAKE-TOKENGUAGE-INSTALLER-1.9.1-" + new string('Z', 32 * 1024));
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var downloadHits = 0;

        await using var server = await LoopbackStaticServer.StartAsync(path =>
        {
            if (path == "/tokengauge/latest.json")
            {
                var json = $$"""
                    {
                      "version": "1.9.1",
                      "publishedAt": "2026-12-06T09:00:00Z",
                      "notes": "新增安装向导与在线更新。",
                      "assets": [
                        {
                          "name": "TokenGauge-1.9.1-windows-x64-setup.exe",
                          "platform": "windows-x64",
                          "kind": "installer",
                          "url": "TokenGauge-1.9.1-windows-x64-setup.exe",
                          "size": {{payload.Length}},
                          "sha256": "{{sha256}}"
                        }
                      ]
                    }
                    """;
                return (200, "application/json", Encoding.UTF8.GetBytes(json));
            }
            if (path == "/tokengauge/TokenGauge-1.9.1-windows-x64-setup.exe")
            {
                Interlocked.Increment(ref downloadHits);
                return (200, "application/octet-stream", payload);
            }
            return (404, "text/plain", Encoding.UTF8.GetBytes("not found"));
        });

        try
        {
            var source = new AppUpdateSource(
                "loopback",
                new Uri(server.BaseUrl + "tokengauge/latest.json"),
                new Uri(server.BaseUrl + "tokengauge/"),
                [new AppUpdateOriginRule("127.0.0.1", server.Port, "/tokengauge/")]);

            using var client = new AppUpdateClient([source], allowLoopbackHttpForTests: true);
            var launcher = new FakeLauncher();
            var exitRequested = 0;

            await using var controller = new UpdateController(
                demo: false,
                getAutoCheck: () => true,
                getAutoDownload: () => false,
                client: client,
                launcher: launcher,
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);
            controller.ExitForUpdateRequested += () => { Interlocked.Increment(ref exitRequested); return Task.CompletedTask; };

            // 1. 手动检查发现新版本
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.Equal(AppUpdateStage.Available, controller.Stage);
            Assert.True(controller.HasUpdate);
            Assert.True(controller.ShowUpdateBanner);
            Assert.Equal("新增安装向导与在线更新。", controller.ReleaseNotesText);

            // 2. 下载并原子落盘 + .complete 标记
            await controller.DownloadUpdateAsync();
            Assert.Equal(AppUpdateStage.ReadyToInstall, controller.Stage);
            Assert.Equal(1, downloadHits);
            Assert.NotNull(controller.ReadyInstallerPath);
            Assert.True(File.Exists(controller.ReadyInstallerPath));
            Assert.True(File.Exists(controller.ReadyInstallerPath + ".complete"));
            Assert.False(File.Exists(controller.ReadyInstallerPath + ".part"));

            // 3. 再次检查直接复用已校验缓存，不重复下载
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.Equal(AppUpdateStage.ReadyToInstall, controller.Stage);
            Assert.Equal(1, downloadHits);

            // 4. 启动安装前复检 SHA-256 并触发主程序退出
            var launched = await controller.InstallReadyUpdateAsync();
            Assert.True(launched);
            Assert.Equal(controller.ReadyInstallerPath, launcher.LastLaunchedPath);
            Assert.Equal(1, exitRequested);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task TamperedCachedInstallerIsRejectedBeforeLaunchAndDeleted()
    {
        var updatesDir = CreateTempDir();
        var payload = Encoding.UTF8.GetBytes("ORIGINAL-INSTALLER-BYTES-1234567890");
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var fakeClient = new FakeUpdateClient("1.9.1", payload, sha256);
        var launcher = new FakeLauncher();
        var exitRequested = 0;

        try
        {
            await using var controller = new UpdateController(
                demo: false,
                getAutoCheck: () => false,
                getAutoDownload: () => false,
                client: fakeClient,
                launcher: launcher,
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);
            controller.ExitForUpdateRequested += () => { Interlocked.Increment(ref exitRequested); return Task.CompletedTask; };

            await controller.CheckForUpdatesAsync(manual: true);
            await controller.DownloadUpdateAsync();
            var path = controller.ReadyInstallerPath!;
            Assert.True(File.Exists(path));

            // 模拟磁盘上的缓存安装包被篡改（长度不变，内容改 1 字节）
            var tampered = (byte[])payload.Clone();
            tampered[0] ^= 0xFF;
            File.WriteAllBytes(path, tampered);

            var launched = await controller.InstallReadyUpdateAsync();
            Assert.False(launched);
            Assert.Null(launcher.LastLaunchedPath);
            Assert.False(controller.HasCachedFiles);
            Assert.Equal(0, exitRequested);
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".complete"));
            Assert.Equal(AppUpdateStage.Available, controller.Stage);
            Assert.True(controller.HasError);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task AutoDownloadAndCachePruningWorkAsSpecified()
    {
        var updatesDir = CreateTempDir();
        var payload = Encoding.UTF8.GetBytes("INSTALLER-1.9.3-DATA");
        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var fakeClient = new FakeUpdateClient("1.9.3", payload, sha256);

        try
        {
            // 预置旧版 <= 1.9.0、遗留 .part，以及多个较新版本测试保留最近 2 版
            File.WriteAllText(Path.Combine(updatesDir, "TokenGauge-1.8.0-windows-x64-setup.exe"), "old");
            File.WriteAllText(Path.Combine(updatesDir, "TokenGauge-1.9.0-windows-x64-setup.exe"), "current");
            File.WriteAllText(Path.Combine(updatesDir, "TokenGauge-1.9.1-windows-x64-setup.exe"), "newer-1");
            File.WriteAllText(Path.Combine(updatesDir, "TokenGauge-1.9.2-windows-x64-setup.exe"), "newer-2");
            File.WriteAllText(Path.Combine(updatesDir, "TokenGauge-1.9.3-windows-x64-setup.exe.part"), "partial");

            await using var controller = new UpdateController(
                demo: false,
                getAutoCheck: () => true,
                getAutoDownload: () => true,
                client: fakeClient,
                launcher: new FakeLauncher(),
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);

            controller.CleanupUpdatesCache();
            Assert.False(File.Exists(Path.Combine(updatesDir, "TokenGauge-1.8.0-windows-x64-setup.exe")));
            Assert.False(File.Exists(Path.Combine(updatesDir, "TokenGauge-1.9.0-windows-x64-setup.exe")));
            Assert.False(File.Exists(Path.Combine(updatesDir, "TokenGauge-1.9.3-windows-x64-setup.exe.part")));

            // 开启自动下载时，检查发现 1.9.3 后会自动下载并裁剪缓存只保留最近 2 个（1.9.3 与 1.9.2）
            await controller.CheckForUpdatesAsync(manual: false);
            Assert.Equal(AppUpdateStage.ReadyToInstall, controller.Stage);
            Assert.Equal(1, fakeClient.DownloadCalls);

            var remaining = Directory.EnumerateFiles(updatesDir, "*.exe")
                .Select(Path.GetFileName)
                .OrderBy(n => n)
                .ToArray();
            Assert.Equal(new[] { "TokenGauge-1.9.2-windows-x64-setup.exe", "TokenGauge-1.9.3-windows-x64-setup.exe" }, remaining);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task FailedRecheckKeepsTheLastUsableUpdateAction()
    {
        var updatesDir = CreateTempDir();
        var payload = Encoding.UTF8.GetBytes("INSTALLER-RECHECK-DATA");
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var client = new FakeUpdateClient("1.9.3", payload, hash);
        var launcher = new FakeLauncher();
        try
        {
            await using var controller = new UpdateController(
                demo: false, getAutoCheck: () => false, getAutoDownload: () => false,
                client: client, launcher: launcher, updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"));

            await controller.CheckForUpdatesAsync(manual: true);
            client.FailChecks = true;
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.True(controller.HasError);
            Assert.True(controller.CanDownload);
            Assert.False(controller.CanInstall);
            Assert.True(controller.ShowUpdateBanner);
            Assert.False(controller.HasCachedFiles);

            await controller.DownloadUpdateAsync();
            var readyPath = controller.ReadyInstallerPath;
            Assert.True(controller.HasCachedFiles);
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.True(controller.HasError);
            Assert.True(controller.CanInstall);
            Assert.False(controller.CanDownload);
            Assert.True(controller.ShowUpdateBanner);
            Assert.Equal(readyPath, controller.ReadyInstallerPath);
            Assert.True(await controller.InstallReadyUpdateAsync());
            Assert.Equal(readyPath, launcher.LastLaunchedPath);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task FailedRecheckDoesNotRestoreAnUpdateThatRequiresAnIntermediateVersion()
    {
        var updatesDir = CreateTempDir();
        var payload = new byte[] { 1 };
        var client = new FakeUpdateClient("1.9.3", payload, Convert.ToHexString(SHA256.HashData(payload)));
        try
        {
            await using var controller = new UpdateController(
                demo: false, getAutoCheck: () => false, getAutoDownload: () => false,
                client: client, launcher: new FakeLauncher(), updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"));

            await controller.CheckForUpdatesAsync(manual: true);
            await controller.DownloadUpdateAsync();
            Assert.True(controller.CanInstall);

            client.MinUpgradeFrom = AppVersion.Parse("1.9.1");
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.Equal(AppUpdateStage.Failed, controller.Stage);
            client.FailChecks = true;
            await controller.CheckForUpdatesAsync(manual: true);
            Assert.False(controller.CanDownload);
            Assert.False(controller.CanInstall);
            Assert.False(await controller.InstallReadyUpdateAsync());
            Assert.Null(controller.ReadyInstallerPath);
            await controller.DownloadUpdateAsync();
            Assert.Equal(1, client.DownloadCalls);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task BackgroundFailureStaysQuietAndDemoModeDoesNotTouchNetwork()
    {
        var updatesDir = CreateTempDir();
        try
        {
            var failingClient = new FailingUpdateClient();
            await using var bgController = new UpdateController(
                demo: false,
                getAutoCheck: () => true,
                getAutoDownload: () => false,
                client: failingClient,
                launcher: new FakeLauncher(),
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);

            await bgController.CheckForUpdatesAsync(manual: false);
            Assert.Equal(AppUpdateStage.Failed, bgController.Stage);
            Assert.False(bgController.ShowUpdateBanner);
            Assert.False(bgController.HasError);

            await bgController.CheckForUpdatesAsync(manual: true);
            Assert.True(bgController.HasError);

            var demoClient = new FailingUpdateClient();
            await using var demoController = new UpdateController(
                demo: true,
                getAutoCheck: () => true,
                getAutoDownload: () => true,
                client: demoClient,
                launcher: new FakeLauncher(),
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);
            demoController.Start();
            await demoController.CheckForUpdatesAsync(manual: true);
            Assert.Equal(0, demoClient.FetchCalls);
            Assert.Equal(AppUpdateStage.Idle, demoController.Stage);
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Fact]
    public async Task CancellingDownloadRemovesPartFileAndReturnsToAvailableWithoutError()
    {
        var updatesDir = CreateTempDir();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellableClient = new BlockingDownloadClient(started);

        try
        {
            await using var controller = new UpdateController(
                demo: false,
                getAutoCheck: () => false,
                getAutoDownload: () => false,
                client: cancellableClient,
                launcher: new FakeLauncher(),
                updatesDirectoryOverride: updatesDir,
                currentVersionOverride: AppVersion.Parse("1.9.0"),
                startupDelay: TimeSpan.Zero);

            await controller.CheckForUpdatesAsync(manual: true);
            Assert.Equal(AppUpdateStage.Available, controller.Stage);

            var downloadTask = controller.DownloadUpdateAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            controller.CancelCurrentOperation();
            await downloadTask;

            Assert.Equal(AppUpdateStage.Available, controller.Stage);
            Assert.False(controller.HasError);
            Assert.Empty(Directory.EnumerateFiles(updatesDir, "*.part"));
            Assert.Empty(Directory.EnumerateFiles(updatesDir, "*.exe"));
        }
        finally { DeleteTempDir(updatesDir); }
    }

    [Theory]
    [InlineData(null, @"/PORTABLE=1 /D=C:\My Tools\TokenGauge")]
    [InlineData(@"C:\Other Install\TokenGauge", @"/PORTABLE=1 /D=C:\My Tools\TokenGauge")]
    [InlineData(@"c:\my tools\TokenGauge\", "")]
    public void InstallerArgumentsUseTheRunningPortableDirectory(string? installedPath, string expected)
    {
        Assert.Equal(expected, InstallerLauncher.BuildInstallerArguments(
            @"C:\My Tools\TokenGauge\TokenGauge.exe", installedPath));
    }

    [Fact]
    public async Task DisposingWaitsForCancelledDownloadToFinishCleanup()
    {
        var updatesDir = CreateTempDir();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new BlockingDownloadClient(started, cancelled, finish.Task);
        var controller = new UpdateController(
            demo: false, getAutoCheck: () => false, getAutoDownload: () => false,
            client: client, updatesDirectoryOverride: updatesDir,
            currentVersionOverride: AppVersion.Parse("1.9.0"));
        try
        {
            await controller.CheckForUpdatesAsync(manual: true);
            var download = controller.DownloadUpdateAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var disposal = controller.DisposeAsync().AsTask();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(() => disposal.WaitAsync(TimeSpan.FromMilliseconds(2200)));
            Assert.NotEmpty(Directory.EnumerateFiles(updatesDir, "*.part"));

            finish.SetResult();
            await Task.WhenAll(download, disposal).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(Directory.EnumerateFiles(updatesDir, "*.part"));
        }
        finally
        {
            finish.TrySetResult();
            await controller.DisposeAsync();
            DeleteTempDir(updatesDir);
        }
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-upd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private sealed class FakeLauncher : IInstallerLauncher
    {
        public string? LastLaunchedPath { get; private set; }
        public void LaunchInstaller(string installerPath)
        {
            Assert.Throws<IOException>(() =>
            {
                using var writable = File.Open(installerPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            });
            LastLaunchedPath = installerPath;
        }
        public void OpenFolder(string folderPath) { }
    }

    private sealed class FakeUpdateClient(string version, byte[] payload, string sha256) : IAppUpdateClient
    {
        public int DownloadCalls { get; private set; }
        public bool FailChecks { get; set; }
        public AppVersion? MinUpgradeFrom { get; set; }
        public Task<AppUpdateManifest> FetchManifestAsync(CancellationToken ct = default)
        {
            if (FailChecks)
                throw new AppUpdateException("无法连接测试更新源。", AppUpdateErrorKind.Network);
            var asset = new AppUpdateAsset(
                $"TokenGauge-{version}-windows-x64-setup.exe",
                "windows-x64",
                "installer",
                new Uri($"https://updates.example.invalid/tokengauge/TokenGauge-{version}-windows-x64-setup.exe"),
                payload.Length,
                sha256);
            return Task.FromResult(new AppUpdateManifest(AppVersion.Parse(version), DateTimeOffset.UtcNow, "测试更新", MinUpgradeFrom, [asset], asset, "test"));
        }

        public async Task<string> DownloadInstallerAsync(
            AppUpdateManifest manifest,
            string destinationPartPath,
            IProgress<AppUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            DownloadCalls++;
            progress?.Report(new AppUpdateProgress(AppUpdateStage.Downloading, payload.Length, payload.Length));
            await File.WriteAllBytesAsync(destinationPartPath, payload, ct);
            progress?.Report(new AppUpdateProgress(AppUpdateStage.Verifying, payload.Length, payload.Length));
            return sha256;
        }
    }

    private sealed class FailingUpdateClient : IAppUpdateClient
    {
        public int FetchCalls { get; private set; }
        public Task<AppUpdateManifest> FetchManifestAsync(CancellationToken ct = default)
        {
            FetchCalls++;
            throw new AppUpdateException("无法连接测试更新源。", AppUpdateErrorKind.Network);
        }

        public Task<string> DownloadInstallerAsync(
            AppUpdateManifest manifest,
            string destinationPartPath,
            IProgress<AppUpdateProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class BlockingDownloadClient(TaskCompletionSource started,
        TaskCompletionSource? cancelled = null, Task? finish = null) : IAppUpdateClient
    {
        private static readonly string Hash = new('d', 64);

        public Task<AppUpdateManifest> FetchManifestAsync(CancellationToken ct = default)
        {
            var asset = new AppUpdateAsset(
                "TokenGauge-1.9.5-windows-x64-setup.exe",
                "windows-x64",
                "installer",
                new Uri("https://updates.example.invalid/tokengauge/TokenGauge-1.9.5-windows-x64-setup.exe"),
                1024,
                Hash);
            return Task.FromResult(new AppUpdateManifest(AppVersion.Parse("1.9.5"), DateTimeOffset.UtcNow, "测试取消", null, [asset], asset, "test"));
        }

        public async Task<string> DownloadInstallerAsync(
            AppUpdateManifest manifest,
            string destinationPartPath,
            IProgress<AppUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            try
            {
                await File.WriteAllBytesAsync(destinationPartPath, [1, 2, 3], ct);
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return Hash;
            }
            catch (OperationCanceledException)
            {
                cancelled?.TrySetResult();
                if (finish is not null) await finish;
                if (File.Exists(destinationPartPath)) File.Delete(destinationPartPath);
                throw;
            }
        }
    }

    private sealed class LoopbackStaticServer : IAsyncDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}/";

        private LoopbackStaticServer(HttpListener listener, int port, Func<string, (int Status, string ContentType, byte[] Body)> handler)
        {
            _listener = listener;
            Port = port;
            _loopTask = Task.Run(() => ServeAsync(handler, _cts.Token));
        }

        public static Task<LoopbackStaticServer> StartAsync(Func<string, (int Status, string ContentType, byte[] Body)> handler)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            return Task.FromResult(new LoopbackStaticServer(listener, port, handler));
        }

        private async Task ServeAsync(Func<string, (int Status, string ContentType, byte[] Body)> handler, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync().WaitAsync(ct); }
                catch { break; }

                try
                {
                    var path = ctx.Request.Url?.AbsolutePath ?? "/";
                    var (status, contentType, body) = handler(path);
                    ctx.Response.StatusCode = status;
                    ctx.Response.ContentType = contentType;
                    ctx.Response.ContentLength64 = body.Length;
                    await ctx.Response.OutputStream.WriteAsync(body, ct);
                    ctx.Response.Close();
                }
                catch { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); _listener.Close(); } catch { }
            try { await _loopTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }
}
