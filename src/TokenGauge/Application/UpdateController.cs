using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TokenGauge.Core;

namespace TokenGauge;

public sealed partial class UpdateController : ObservableObject, IAsyncDisposable
{
    private const int MaxCachedInstallers = 2;
    private const string CompleteSuffix = ".complete";
    private const string PartSuffix = ".part";

    private readonly bool _demo;
    private readonly IAppUpdateClient _client;
    private readonly bool _ownsClient;
    private readonly IInstallerLauncher _launcher;
    private readonly Func<bool> _getAutoCheck;
    private readonly Func<bool> _getAutoDownload;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _startupDelay;
    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly object _activeCtsLock = new();
    private readonly object _stateLock = new();

    private CancellationTokenSource? _activeCts;
    private TaskCompletionSource? _activeOperation;
    private Task? _disposeTask;
    private Task? _backgroundStartupTask;
    private volatile bool _disposed;

    private AppUpdateStage _stage = AppUpdateStage.Idle;
    private AppUpdateManifest? _latestManifest;
    private string? _readyInstallerPath;
    private AppUpdateManifest? _workerManifest;
    private string? _workerReadyPath;
    private string _statusText = "尚未检查更新";
    private string _detailText = "";
    private string _progressText = "";
    private double _progressPercent;
    private bool _hasError;
    private volatile bool _hasCachedFiles;
    private bool _lastCheckWasBackground;
    private DateTimeOffset? _lastCheckedAt;

    public UpdateController(
        bool demo,
        Func<bool> getAutoCheck,
        Func<bool> getAutoDownload,
        IAppUpdateClient? client = null,
        IInstallerLauncher? launcher = null,
        string? updatesDirectoryOverride = null,
        AppVersion? currentVersionOverride = null,
        Func<DateTimeOffset>? now = null,
        TimeSpan? startupDelay = null)
    {
        _demo = demo;
        _getAutoCheck = getAutoCheck;
        _getAutoDownload = getAutoDownload;
        _ownsClient = client is null;
        _client = client ?? new AppUpdateClient();
        _launcher = launcher ?? new InstallerLauncher();
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _startupDelay = startupDelay ?? TimeSpan.FromSeconds(4);
        _uiContext = SynchronizationContext.Current;
        UpdatesDirectory = updatesDirectoryOverride ?? Storage.DefaultUpdatesDirectory;
        CurrentVersion = currentVersionOverride ?? ResolveCurrentVersion();
        if (_demo)
        {
            _statusText = "示例模式不连接更新服务器";
            _detailText = "正式模式下可从固定自建 HTTPS 源检查并下载安装包。";
        }
    }

    public event Func<Task>? ExitForUpdateRequested;

    public bool IsDemo => _demo;
    public AppVersion CurrentVersion { get; }
    public string UpdatesDirectory { get; }
    public AppUpdateStage Stage => _stage;
    public AppUpdateManifest? LatestManifest => _latestManifest;
    public string? ReadyInstallerPath => _readyInstallerPath;
    public DateTimeOffset? LastCheckedAt => _lastCheckedAt;

    public string CurrentVersionText => $"v{CurrentVersion.NormalizedString}";
    public string StatusText => _statusText;
    public string DetailText => _detailText;
    public bool HasDetailText => !string.IsNullOrWhiteSpace(_detailText);
    public string ProgressText => _progressText;
    public double ProgressPercent => _progressPercent;
    public bool HasError => _hasError;

    public bool IsChecking => _stage == AppUpdateStage.Checking;
    public bool IsDownloading => _stage is AppUpdateStage.Downloading or AppUpdateStage.Verifying;
    public bool IsBusy => _stage is AppUpdateStage.Checking or AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.Launching;
    public bool HasUpdate => _latestManifest is not null && _latestManifest.Version > CurrentVersion;
    public bool HasReadyInstaller => _stage == AppUpdateStage.ReadyToInstall && !string.IsNullOrEmpty(_readyInstallerPath);

    public bool CanCheck => !_demo && !IsBusy;
    public bool CanDownload => !_demo && !IsBusy && _stage == AppUpdateStage.Available && HasUpdate;
    public bool CanInstall => !_demo && !IsBusy && HasReadyInstaller;
    public bool CanCancel => _stage is AppUpdateStage.Checking or AppUpdateStage.Downloading;
    public bool ShowProgress => _stage is AppUpdateStage.Downloading or AppUpdateStage.Verifying;

    public string ReleaseVersionText => _latestManifest is not null && HasUpdate
        ? $"最新版本 v{_latestManifest.Version.NormalizedString} · {FormatBytes(_latestManifest.InstallerAsset.Size)}"
        : "";
    public bool HasReleaseSummary => HasUpdate && _stage is AppUpdateStage.Available or AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.ReadyToInstall or AppUpdateStage.Launching or AppUpdateStage.Failed;
    public string ReleaseNotesText => _latestManifest?.Notes ?? "";
    public bool HasReleaseNotes => HasReleaseSummary && !string.IsNullOrWhiteSpace(ReleaseNotesText);

    public string BadgeText => _stage switch
    {
        AppUpdateStage.Checking => "检查中",
        AppUpdateStage.UpToDate => "已是最新",
        AppUpdateStage.Available => "发现新版本",
        AppUpdateStage.Downloading => "下载中",
        AppUpdateStage.Verifying => "校验中",
        AppUpdateStage.ReadyToInstall => "已就绪",
        AppUpdateStage.Launching => "启动安装",
        AppUpdateStage.Failed => _lastCheckWasBackground ? "暂未连通" : "检查失败",
        _ => _demo ? "示例模式" : "待检查"
    };

    public string BadgeStateKey => _stage switch
    {
        AppUpdateStage.UpToDate or AppUpdateStage.ReadyToInstall => "ready",
        AppUpdateStage.Available or AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.Launching => "available",
        AppUpdateStage.Failed when !_lastCheckWasBackground => "issue",
        _ => "idle"
    };

    public bool ShowUpdateBanner => !_demo && HasUpdate && _stage is AppUpdateStage.Available or AppUpdateStage.Downloading or AppUpdateStage.Verifying or AppUpdateStage.ReadyToInstall;
    public string UpdateBannerText => _stage switch
    {
        AppUpdateStage.ReadyToInstall when _latestManifest is not null => $"新版本 v{_latestManifest.Version.NormalizedString} 已就绪 · 去安装",
        AppUpdateStage.Downloading when _latestManifest is not null => $"正在下载 v{_latestManifest.Version.NormalizedString}（{_progressPercent:0}%）",
        AppUpdateStage.Verifying when _latestManifest is not null => $"正在校验 v{_latestManifest.Version.NormalizedString} 安装包…",
        AppUpdateStage.Available when _latestManifest is not null => $"发现新版本 v{_latestManifest.Version.NormalizedString}",
        _ => ""
    };

    public bool HasCachedFiles => _hasCachedFiles;

    public void Start()
    {
        lock (_activeCtsLock)
        {
            if (_demo || _disposed || _backgroundStartupTask is not null) return;
            _backgroundStartupTask = Task.Run(RunStartupRoutineAsync);
        }
    }

    private async Task RunStartupRoutineAsync()
    {
        try
        {
            CleanupUpdatesCache();

            if (!_getAutoCheck()) return;
            if (_startupDelay > TimeSpan.Zero)
                await Task.Delay(_startupDelay, _lifetimeCts.Token).ConfigureAwait(false);
            if (_lifetimeCts.IsCancellationRequested) return;

            await CheckForUpdatesAsync(manual: false).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 程序退出时正常取消启动后台任务。
        }
        catch
        {
            // 后台自检不抛未处理异常，避免影响主流程。
        }
    }

    public async Task CheckForUpdatesAsync(bool manual)
    {
        var opCts = TryBeginOperation();
        if (opCts is null) return;

        AppUpdateManifest? autoDownloadTarget = null;
        try
        {
            var ct = opCts.Token;
            _lastCheckWasBackground = !manual;
            SetState(
                AppUpdateStage.Checking,
                status: manual ? "正在检查更新…" : "正在后台检查更新…",
                detail: $"来源：{AppUpdateOrigins.DefaultManifestUrl}",
                hasError: false,
                progressPercent: 0,
                progressText: "",
                lastCheckWasBackground: !manual);

            var manifest = await _client.FetchManifestAsync(ct).ConfigureAwait(false);
            var checkedAt = _now();
            var checkResult = AppUpdateManifestParser.Evaluate(CurrentVersion, manifest, checkedAt);

            switch (checkResult.Availability)
            {
                case AppUpdateAvailability.UpToDate:
                    _workerManifest = null;
                    _workerReadyPath = null;
                    await Task.Run(CleanupUpdatesCache).ConfigureAwait(false);
                    SetState(
                        AppUpdateStage.UpToDate,
                        status: checkResult.Message,
                        detail: $"上次检查：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
                        hasError: false,
                        manifest: manifest,
                        readyPath: null,
                        updateManifest: true,
                        checkedAt: checkedAt);
                    break;

                case AppUpdateAvailability.UpgradeUnsupported:
                    _workerManifest = null;
                    _workerReadyPath = null;
                    SetState(
                        AppUpdateStage.Failed,
                        status: checkResult.Message,
                        detail: "请前往发布位置手动下载新版安装包覆盖安装。",
                        hasError: true,
                        manifest: manifest,
                        readyPath: null,
                        updateManifest: true,
                        checkedAt: checkedAt);
                    break;

                case AppUpdateAvailability.UpdateAvailable:
                    var cachedPath = await TryVerifyCachedInstallerAsync(manifest, ct).ConfigureAwait(false);
                    _workerManifest = manifest;
                    if (cachedPath is not null)
                    {
                        _workerReadyPath = cachedPath;
                        SetHasCachedFiles(true);
                        SetState(
                            AppUpdateStage.ReadyToInstall,
                            status: $"新版本 v{manifest.Version.NormalizedString} 安装包已就绪",
                            detail: "已通过 SHA-256 校验，点击「立即安装更新」将打开安装向导并退出当前程序。",
                            hasError: false,
                            progressPercent: 100,
                            progressText: "已校验完成",
                            manifest: manifest,
                            readyPath: cachedPath,
                            updateManifest: true,
                            checkedAt: checkedAt);
                    }
                    else
                    {
                        _workerReadyPath = null;
                        SetState(
                            AppUpdateStage.Available,
                            status: $"发现新版本 v{manifest.Version.NormalizedString}",
                            detail: $"安装包大小 {FormatBytes(manifest.InstallerAsset.Size)}，安装前将强制校验 SHA-256。",
                            hasError: false,
                            manifest: manifest,
                            readyPath: null,
                            updateManifest: true,
                            checkedAt: checkedAt);
                        if (_getAutoDownload())
                            autoDownloadTarget = manifest;
                    }
                    break;
            }
        }
        catch (AppUpdateException ex) when (ex.Kind == AppUpdateErrorKind.Cancelled)
        {
            RestoreAfterCancel();
        }
        catch (OperationCanceledException)
        {
            RestoreAfterCancel();
        }
        catch (AppUpdateException ex)
        {
            SetCheckFailure(
                manual ? ex.Message : "后台检查更新未连通",
                manual ? $"检查时间：{_now().ToLocalTime():HH:mm:ss}" : $"{ex.Message} 可稍后手动检查。",
                manual);
        }
        catch (Exception)
        {
            SetCheckFailure(
                manual ? "检查更新时发生未知错误。" : "后台检查更新未完成",
                "请稍后重试。",
                manual);
        }
        finally
        {
            EndOperation(opCts);
        }

        if (autoDownloadTarget is not null && !_lifetimeCts.IsCancellationRequested)
            await DownloadUpdateAsync().ConfigureAwait(false);
    }

    public async Task DownloadUpdateAsync()
    {
        var opCts = TryBeginOperation();
        if (opCts is null) return;

        try
        {
            var ct = opCts.Token;
            var manifest = _workerManifest;
            if (manifest is null || manifest.Version <= CurrentVersion) return;

            var cachedPath = await TryVerifyCachedInstallerAsync(manifest, ct).ConfigureAwait(false);
            if (cachedPath is not null)
            {
                _workerReadyPath = cachedPath;
                SetHasCachedFiles(true);
                SetState(
                    AppUpdateStage.ReadyToInstall,
                    status: $"新版本 v{manifest.Version.NormalizedString} 安装包已就绪",
                    detail: "已复用本地通过校验的安装包，点击「立即安装更新」继续。",
                    hasError: false,
                    progressPercent: 100,
                    progressText: "已校验完成",
                    manifest: manifest,
                    readyPath: cachedPath,
                    updateManifest: true);
                return;
            }

            Directory.CreateDirectory(UpdatesDirectory);
            var finalPath = GetSafeTargetPath(manifest.InstallerAsset.Name);
            var partPath = finalPath + PartSuffix;
            var completePath = finalPath + CompleteSuffix;

            SetState(
                AppUpdateStage.Downloading,
                status: $"正在下载 v{manifest.Version.NormalizedString}…",
                detail: manifest.InstallerAsset.Name,
                hasError: false,
                progressPercent: 0,
                progressText: $"0 B / {FormatBytes(manifest.InstallerAsset.Size)}");

            // 使用同步内联进度汇报，避免 System.Progress 在后台线程乱序投递导致覆盖终态。
            var progress = new InlineProgress<AppUpdateProgress>(p =>
            {
                if (p.Stage == AppUpdateStage.Verifying)
                {
                    SetState(
                        AppUpdateStage.Verifying,
                        status: $"正在校验 v{manifest.Version.NormalizedString} 安装包…",
                        detail: "正在核对 SHA-256 哈希，确保文件完整未被篡改。",
                        hasError: false,
                        progressPercent: 100,
                        progressText: "正在校验 SHA-256…");
                }
                else
                {
                    var total = p.TotalBytes ?? manifest.InstallerAsset.Size;
                    SetState(
                        AppUpdateStage.Downloading,
                        status: $"正在下载 v{manifest.Version.NormalizedString}…",
                        detail: manifest.InstallerAsset.Name,
                        hasError: false,
                        progressPercent: p.Percent,
                        progressText: $"{FormatBytes(p.BytesReceived)} / {FormatBytes(total)}（{p.Percent:0}%）");
                }
            });

            var verifiedSha256 = await _client.DownloadInstallerAsync(manifest, partPath, progress, ct).ConfigureAwait(false);

            // 下载并完成流式 SHA-256 校验后原子落盘并写 .complete 标记
            await Task.Run(() =>
            {
                try
                {
                    File.Move(partPath, finalPath, overwrite: true);
                    WriteCompleteMarker(completePath, new CompleteMarker(
                        manifest.Version.NormalizedString,
                        manifest.InstallerAsset.Name,
                        manifest.InstallerAsset.Size,
                        verifiedSha256));
                    PruneCachedInstallers(keepFileName: manifest.InstallerAsset.Name);
                }
                finally { RefreshCachedFiles(); }
            }).ConfigureAwait(false);

            _workerReadyPath = finalPath;
            SetState(
                AppUpdateStage.ReadyToInstall,
                status: $"新版本 v{manifest.Version.NormalizedString} 安装包已就绪",
                detail: "已通过 SHA-256 校验，点击「立即安装更新」将打开安装向导并退出当前程序。",
                hasError: false,
                progressPercent: 100,
                progressText: "下载并校验完成",
                manifest: manifest,
                readyPath: finalPath,
                updateManifest: true);
        }
        catch (AppUpdateException ex) when (ex.Kind == AppUpdateErrorKind.Cancelled)
        {
            RestoreAfterCancel();
        }
        catch (OperationCanceledException)
        {
            RestoreAfterCancel();
        }
        catch (AppUpdateException ex)
        {
            _workerReadyPath = null;
            SetState(
                _workerManifest is not null && _workerManifest.Version > CurrentVersion ? AppUpdateStage.Available : AppUpdateStage.Failed,
                status: ex.Message,
                detail: "可以稍后重新点击「下载更新」。",
                hasError: true,
                progressPercent: 0,
                progressText: "",
                manifest: _workerManifest,
                readyPath: null,
                updateManifest: true);
        }
        catch (Exception)
        {
            _workerReadyPath = null;
            SetState(
                _workerManifest is not null && _workerManifest.Version > CurrentVersion ? AppUpdateStage.Available : AppUpdateStage.Failed,
                status: "下载或保存安装包失败，请检查磁盘空间和目录权限。",
                detail: "",
                hasError: true,
                progressPercent: 0,
                progressText: "",
                manifest: _workerManifest,
                readyPath: null,
                updateManifest: true);
        }
        finally
        {
            EndOperation(opCts);
        }
    }

    public async Task<bool> InstallReadyUpdateAsync()
    {
        var opCts = TryBeginOperation();
        if (opCts is null) return false;

        var launched = false;
        try
        {
            var manifest = _workerManifest;
            var path = _workerReadyPath;
            if (manifest is null || string.IsNullOrEmpty(path)) return false;

            SetState(
                AppUpdateStage.Verifying,
                status: "启动前复检安装包完整性…",
                detail: "正在核对本地安装包 SHA-256。",
                hasError: false,
                progressPercent: 100,
                progressText: "正在校验 SHA-256…");

            var expectedPath = GetSafeTargetPath(manifest.InstallerAsset.Name);
            var pathMatches = string.Equals(expectedPath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            await using var installer = pathMatches
                ? await OpenVerifiedInstallerAsync(manifest, opCts.Token).ConfigureAwait(false)
                : null;
            if (installer is null)
            {
                if (pathMatches)
                {
                    await Task.Run(() =>
                    {
                        TryDeleteCachedEntry(expectedPath);
                        RefreshCachedFiles();
                    }).ConfigureAwait(false);
                }
                _workerReadyPath = null;
                SetState(
                    AppUpdateStage.Available,
                    status: "本地安装包校验未通过，请重新下载。",
                    detail: "",
                    hasError: true,
                    manifest: manifest,
                    readyPath: null,
                    updateManifest: true);
                return false;
            }

            SetState(
                AppUpdateStage.Launching,
                status: $"正在启动 v{manifest.Version.NormalizedString} 安装向导…",
                detail: "当前程序将自动退出以释放文件锁，请按安装向导完成覆盖更新。",
                hasError: false,
                progressPercent: 100,
                progressText: "正在启动安装向导");

            opCts.Token.ThrowIfCancellationRequested();
            _launcher.LaunchInstaller(installer.Name);
            launched = true;
        }
        catch (OperationCanceledException)
        {
            RestoreAfterCancel();
            return false;
        }
        catch (Exception)
        {
            SetState(
                AppUpdateStage.ReadyToInstall,
                status: "未能启动安装向导，请重试。",
                detail: "",
                hasError: true);
            return false;
        }
        finally
        {
            EndOperation(opCts);
        }

        if (launched && ExitForUpdateRequested is { } exitHandler)
            await exitHandler().ConfigureAwait(false);

        return launched;
    }

    public void CancelCurrentOperation()
    {
        lock (_activeCtsLock)
        {
            try { _activeCts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    public void OpenUpdatesDirectory()
    {
        if (_demo) return;
        try { _launcher.OpenFolder(UpdatesDirectory); }
        catch { /* 打开目录失败不阻断应用 */ }
    }

    public void CleanupUpdatesCache()
    {
        if (_demo) return;
        try
        {
            if (!Directory.Exists(UpdatesDirectory)) return;
            foreach (var part in Directory.EnumerateFiles(UpdatesDirectory, "*" + PartSuffix, SearchOption.TopDirectoryOnly))
                TryDeleteFile(part);

            foreach (var tmp in Directory.EnumerateFiles(UpdatesDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
                TryDeleteFile(tmp);

            foreach (var complete in Directory.EnumerateFiles(UpdatesDirectory, "*" + CompleteSuffix, SearchOption.TopDirectoryOnly))
            {
                var exePath = complete[..^CompleteSuffix.Length];
                if (!File.Exists(exePath))
                    TryDeleteFile(complete);
            }

            foreach (var exe in Directory.EnumerateFiles(UpdatesDirectory, "*.exe", SearchOption.TopDirectoryOnly))
            {
                var version = TryResolveCachedVersion(exe);
                if (version is not null && version <= CurrentVersion)
                    TryDeleteCachedEntry(exe);
            }

            PruneCachedInstallers(keepFileName: null);
        }
        catch
        {
            // 清理缓存失败不影响主流程。
        }
        finally { RefreshCachedFiles(); }
    }

    private void RefreshCachedFiles()
    {
        try
        {
            SetHasCachedFiles(Directory.EnumerateFiles(UpdatesDirectory, "*.exe", SearchOption.TopDirectoryOnly).Any());
        }
        catch (IOException) { SetHasCachedFiles(false); }
        catch (UnauthorizedAccessException) { SetHasCachedFiles(false); }
    }

    private void SetHasCachedFiles(bool value)
    {
        if (_hasCachedFiles == value) return;
        _hasCachedFiles = value;
        RunOnUi(() => Changed(nameof(HasCachedFiles)));
    }

    private void PruneCachedInstallers(string? keepFileName)
    {
        if (!Directory.Exists(UpdatesDirectory)) return;
        var entries = Directory.EnumerateFiles(UpdatesDirectory, "*.exe", SearchOption.TopDirectoryOnly)
            .Select(path => new
            {
                Path = path,
                Name = Path.GetFileName(path),
                Version = TryResolveCachedVersion(path),
                LastWriteUtc = File.GetLastWriteTimeUtc(path)
            })
            .OrderByDescending(e => string.Equals(e.Name, keepFileName, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(e => e.Version)
            .ThenByDescending(e => e.LastWriteUtc)
            .ToList();

        for (var i = MaxCachedInstallers; i < entries.Count; i++)
            TryDeleteCachedEntry(entries[i].Path);
    }

    private async Task<string?> TryVerifyCachedInstallerAsync(AppUpdateManifest manifest, CancellationToken ct)
    {
        await using var installer = await OpenVerifiedInstallerAsync(manifest, ct).ConfigureAwait(false);
        return installer?.Name;
    }

    private async Task<FileStream?> OpenVerifiedInstallerAsync(AppUpdateManifest manifest, CancellationToken ct)
    {
        var finalPath = GetSafeTargetPath(manifest.InstallerAsset.Name);
        var completePath = finalPath + CompleteSuffix;
        if (!File.Exists(finalPath) || !File.Exists(completePath))
            return null;

        var marker = ReadCompleteMarker(completePath);
        if (marker is null ||
            !string.Equals(marker.FileName, manifest.InstallerAsset.Name, StringComparison.Ordinal) ||
            marker.Size != manifest.InstallerAsset.Size ||
            !string.Equals(marker.Sha256, manifest.InstallerAsset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(finalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }

        var verified = false;
        try
        {
            if (stream.Length != manifest.InstallerAsset.Size) return null;
            var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            verified = CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(manifest.InstallerAsset.Sha256));
            return verified ? stream : null;
        }
        finally
        {
            if (!verified) await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private string GetSafeTargetPath(string fileName)
    {
        if (!AppUpdateManifestParser.IsSafeAssetFileName(fileName))
            throw new AppUpdateException("安装包文件名不安全。", AppUpdateErrorKind.InvalidManifest);

        var root = Path.GetFullPath(UpdatesDirectory);
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(root, fileName));
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new AppUpdateException("安装包路径越界。", AppUpdateErrorKind.InvalidManifest);
        return candidate;
    }

    private static AppVersion? TryResolveCachedVersion(string exePath)
    {
        var marker = ReadCompleteMarker(exePath + CompleteSuffix);
        if (marker is not null && AppVersion.TryParse(marker.Version, out var markerVer))
            return markerVer;

        var name = Path.GetFileName(exePath);
        var match = CachedInstallerVersionRegex().Match(name);
        return match.Success && AppVersion.TryParse(match.Groups[1].Value, out var nameVer) ? nameVer : null;
    }

    [GeneratedRegex(@"^TokenGauge-([0-9]+\.[0-9]+(?:\.[0-9]+){0,2}(?:-[A-Za-z0-9.-]+)?)-windows-x64-setup\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CachedInstallerVersionRegex();

    private static CompleteMarker? ReadCompleteMarker(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > 4096) return null;
            return JsonSerializer.Deserialize<CompleteMarker>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private static void WriteCompleteMarker(string path, CompleteMarker marker)
    {
        var tmp = path + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(marker, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDeleteCachedEntry(string exePath)
    {
        TryDeleteFile(exePath);
        TryDeleteFile(exePath + CompleteSuffix);
        TryDeleteFile(exePath + PartSuffix);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private CancellationTokenSource? TryBeginOperation()
    {
        lock (_activeCtsLock)
        {
            if (_demo || _disposed || _activeOperation is not null) return null;
            _activeCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            _activeOperation = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _activeCts;
        }
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        lock (_activeCtsLock)
        {
            _activeCts = null;
            cts.Dispose();
            _activeOperation?.SetResult();
            _activeOperation = null;
        }
    }

    private void SetCheckFailure(string status, string detail, bool hasError)
    {
        var stage = _workerManifest is null ? AppUpdateStage.Failed
            : _workerReadyPath is null ? AppUpdateStage.Available
            : AppUpdateStage.ReadyToInstall;
        SetState(stage, status, detail, hasError);
    }

    private void RestoreAfterCancel()
    {
        if (_workerReadyPath is not null && _workerManifest is not null && _workerManifest.Version > CurrentVersion)
        {
            SetState(
                AppUpdateStage.ReadyToInstall,
                status: $"新版本 v{_workerManifest.Version.NormalizedString} 安装包已就绪",
                detail: "可随时点击「立即安装更新」。",
                hasError: false,
                progressPercent: 100,
                progressText: "已校验完成",
                manifest: _workerManifest,
                readyPath: _workerReadyPath,
                updateManifest: true);
        }
        else if (_workerManifest is not null && _workerManifest.Version > CurrentVersion)
        {
            SetState(
                AppUpdateStage.Available,
                status: "已取消下载，可随时重新下载。",
                detail: $"发现新版本 v{_workerManifest.Version.NormalizedString}。",
                hasError: false,
                progressPercent: 0,
                progressText: "",
                manifest: _workerManifest,
                readyPath: null,
                updateManifest: true);
        }
        else
        {
            SetState(
                AppUpdateStage.Idle,
                status: "已取消检查更新。",
                detail: "",
                hasError: false,
                progressPercent: 0,
                progressText: "");
        }
    }

    private void SetState(
        AppUpdateStage stage,
        string status,
        string detail,
        bool hasError,
        double progressPercent = 0,
        string progressText = "",
        AppUpdateManifest? manifest = null,
        string? readyPath = null,
        bool updateManifest = false,
        DateTimeOffset? checkedAt = null,
        bool? lastCheckWasBackground = null)
    {
        lock (_stateLock)
        {
            _stage = stage;
            _statusText = status;
            _detailText = detail;
            _hasError = hasError;
            _progressPercent = progressPercent;
            _progressText = progressText;
            if (updateManifest)
            {
                _latestManifest = manifest;
                _readyInstallerPath = readyPath;
            }
            if (checkedAt is not null) _lastCheckedAt = checkedAt;
            if (lastCheckWasBackground is not null) _lastCheckWasBackground = lastCheckWasBackground.Value;
        }
        NotifyAll();
    }

    private void NotifyAll()
    {
        RunOnUi(() =>
        {
            Changed(nameof(Stage));
            Changed(nameof(StatusText));
            Changed(nameof(DetailText));
            Changed(nameof(HasDetailText));
            Changed(nameof(ProgressText));
            Changed(nameof(ProgressPercent));
            Changed(nameof(HasError));
            Changed(nameof(IsChecking));
            Changed(nameof(IsDownloading));
            Changed(nameof(IsBusy));
            Changed(nameof(HasUpdate));
            Changed(nameof(HasReadyInstaller));
            Changed(nameof(CanCheck));
            Changed(nameof(CanDownload));
            Changed(nameof(CanInstall));
            Changed(nameof(CanCancel));
            Changed(nameof(ShowProgress));
            Changed(nameof(ReleaseVersionText));
            Changed(nameof(HasReleaseSummary));
            Changed(nameof(ReleaseNotesText));
            Changed(nameof(HasReleaseNotes));
            Changed(nameof(BadgeText));
            Changed(nameof(BadgeStateKey));
            Changed(nameof(ShowUpdateBanner));
            Changed(nameof(UpdateBannerText));
        });
    }

    private void RunOnUi(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
            return;
        }
        _uiContext.Post(_ => action(), null);
    }

    public static AppVersion ResolveCurrentVersion()
    {
        var assembly = typeof(UpdateController).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (AppVersion.TryParse(infoVersion, out var parsedInfo))
            return parsedInfo;

        var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (AppVersion.TryParse(fileVersion, out var parsedFile))
            return parsedFile;

        var asmVersion = assembly.GetName().Version;
        if (asmVersion is not null)
            return new AppVersion(Math.Max(0, asmVersion.Major), Math.Max(0, asmVersion.Minor), Math.Max(0, asmVersion.Build));

        return new AppVersion(1, 0, 0);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        var kb = bytes / 1024.0;
        if (kb < 1024) return string.Create(CultureInfo.InvariantCulture, $"{kb:0.0} KB");
        var mb = kb / 1024.0;
        return string.Create(CultureInfo.InvariantCulture, $"{mb:0.1} MB");
    }

    public ValueTask DisposeAsync()
    {
        lock (_activeCtsLock)
        {
            if (_disposeTask is not null) return new(_disposeTask);
            _disposed = true;
            var activeTask = _activeOperation?.Task ?? Task.CompletedTask;
            var startupTask = _backgroundStartupTask ?? Task.CompletedTask;
            _disposeTask = Task.Run(async () =>
            {
                _lifetimeCts.Cancel();
                await Task.WhenAll(activeTask, startupTask).ConfigureAwait(false);
                _lifetimeCts.Dispose();
                if (_ownsClient && _client is IDisposable disposable) disposable.Dispose();
            });
            return new(_disposeTask);
        }
    }

    private sealed record CompleteMarker(string Version, string FileName, long Size, string Sha256);

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
