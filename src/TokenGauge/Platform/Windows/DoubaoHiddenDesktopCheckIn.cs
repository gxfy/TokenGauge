using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;
using Microsoft.Win32.SafeHandles;

namespace TokenGauge;

/// <summary>
/// 豆包独立 Win32 桌面无感签到编排与子进程执行器。
/// 使用独立 user-data-dir 在后台隐藏桌面上运行豆包客户端，不切换前台焦点，
/// 不读取用户常规豆包配置，并在结束后通过 Win32 Job Object 彻底回收隐藏进程树。
/// </summary>
internal sealed class DoubaoHiddenDesktopCheckIn
{
    internal const string WorkerSwitch = "--doubao-hidden-worker";
    internal const string ProtocolPrefix = "TG_PROTO|";
    private const uint DesktopAllAccess = 0x000F01FF;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateSuspended = 0x00000004;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint HandleFlagInherit = 0x00000001;
    private const int StdInputHandle = -10;
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const uint WmClose = 0x0010;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint EndSessionCloseApp = 0x40000000;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const int ControlTypeProperty = 30003, ValueProperty = 30045;
    private const int DocumentControl = 50030;

    private readonly string _profileDirectory;
    private readonly TimeSpan _wait;
    private readonly ConcurrentDictionary<DoubaoActivityTarget, HiddenSession> _sessions = new();
    private DateTimeOffset _interactiveLaunchAt = DateTimeOffset.MinValue;
    private int _interactiveLaunchPid;

    public DoubaoHiddenDesktopCheckIn(string? profileDirectory = null, TimeSpan? wait = null)
    {
        _profileDirectory = Path.TrimEndingDirectorySeparator(profileDirectory ?? DefaultSilentProfileDirectory());
        _wait = wait ?? TimeSpan.FromSeconds(30);
    }

    public static string DefaultSilentProfileDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenGauge", "Profile", "doubao-silent-profile");

    public bool HasInitializedProfile =>
        Directory.Exists(_profileDirectory) &&
        (File.Exists(Path.Combine(_profileDirectory, "Local State")) || Directory.Exists(Path.Combine(_profileDirectory, "Default")));

    public bool IsProfileInUse => IsProfileLocked(_profileDirectory);

    public bool TryResetProfile(out string message)
    {
        TryCleanupLingeringHiddenInstance(ignoreGracePeriod: true);
        if (IsProfileLocked(_profileDirectory))
        {
            message = "独立豆包窗口仍在运行，请先关闭该窗口后再退出独立登录。";
            return false;
        }
        try
        {
            if (Directory.Exists(_profileDirectory))
                Directory.Delete(_profileDirectory, recursive: true);
            message = "已退出独立豆包登录，独立配置已清除。";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message = "未能清除独立豆包配置，请确认相关窗口已关闭后重试。";
            return false;
        }
    }

    public bool TryOpenInteractiveLogin()
    {
        var clientPath = DoubaoBackgroundCheckIn.ReadRegisteredClientPath();
        if (clientPath is null) return false;
        try
        {
            Directory.CreateDirectory(_profileDirectory);
            var startInfo = new ProcessStartInfo
            {
                FileName = clientPath,
                Arguments = $"--user-data-dir=\"{_profileDirectory}\" --disable-background-mode -- --open-url=\"{DoubaoDesktopPage.LaunchUrl}\"",
                UseShellExecute = false
            };
            using var proc = Process.Start(startInfo);
            if (proc is null) return false;
            _interactiveLaunchPid = proc.Id;
            _interactiveLaunchAt = DateTimeOffset.UtcNow;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// 检测独立豆包登录窗口是否仍可见。若用户点了关闭按钮而豆包最小化到了托盘，返回 false。
    /// </summary>
    public bool HasVisibleInteractiveWindow()
    {
        var pid = FindProfileBrowserPid();
        if (pid == 0 && _interactiveLaunchPid > 0 && IsProcessAlive(_interactiveLaunchPid))
            pid = (uint)_interactiveLaunchPid;
        return pid != 0 && HasVisibleBrowserWindow(pid);
    }

    /// <summary>
    /// 仅当指向本工具独立目录的豆包实例已无任何可见主窗口（即关窗后驻留托盘）时，
    /// 发送标准 WM_QUERYENDSESSION / WM_ENDSESSION 使其优雅落盘、移除托盘图标并彻底退出。
    /// 绝不触碰用户常规豆包实例。
    /// </summary>
    public bool TryCleanupLingeringHiddenInstance(bool ignoreGracePeriod = false)
    {
        if (!ignoreGracePeriod && DateTimeOffset.UtcNow - _interactiveLaunchAt < TimeSpan.FromSeconds(12))
            return false;
        var pid = FindProfileBrowserPid();
        if (pid == 0) return false;
        if (HasVisibleBrowserWindow(pid)) return false;
        if (!ignoreGracePeriod && !IsProcessOlderThan(pid, TimeSpan.FromSeconds(8)))
            return false;
        return TryExitBrowserProcessGracefully(pid, TimeSpan.FromSeconds(4));
    }

    internal static bool IsMainBrowserWindow(string className, string title, bool isVisible, bool isIconic, bool isToolWindow, int width, int height) =>
        isVisible &&
        !isToolWindow &&
        string.Equals(className, "Chrome_WidgetWin_1", StringComparison.Ordinal) &&
        (isIconic || (!string.IsNullOrWhiteSpace(title) && width >= 260 && height >= 200));

    private uint FindProfileBrowserPid()
    {
        var clientPath = DoubaoBackgroundCheckIn.ReadRegisteredClientPath();
        if (clientPath is null) return 0;
        var msgHwnd = FindWindowExW(new nint(-3), IntPtr.Zero, "Chrome_MessageWindow", _profileDirectory);
        if (msgHwnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(msgHwnd, out var pid);
        if (pid == 0) return 0;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (!string.Equals(proc.ProcessName, "Doubao", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(proc.MainModule?.FileName, clientPath, StringComparison.OrdinalIgnoreCase))
                return 0;
            return pid;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private static bool IsProcessOlderThan(uint pid, TimeSpan minAge)
    {
        try { using var p = Process.GetProcessById((int)pid); return DateTime.Now - p.StartTime >= minAge; }
        catch { return false; }
    }

    private static bool HasVisibleBrowserWindow(uint targetPid)
    {
        var found = false;
        EnumWindows((hwnd, _) =>
        {
            if (found) return false;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != targetPid) return true;
            if (!IsWindowVisible(hwnd)) return true;
            var cls = ReadClassName(hwnd);
            var title = ReadWindowText(hwnd);
            var exStyle = GetWindowLongPtrW(hwnd, GwlExStyle).ToInt64();
            var isTool = (exStyle & WsExToolWindow) != 0;
            var iconic = IsIconic(hwnd);
            GetWindowRect(hwnd, out var rect);
            if (IsMainBrowserWindow(cls, title, true, iconic, isTool, rect.Right - rect.Left, rect.Bottom - rect.Top))
                found = true;
            return !found;
        }, IntPtr.Zero);
        return found;
    }

    private static bool TryExitBrowserProcessGracefully(uint targetPid, TimeSpan timeout)
    {
        Process? proc = null;
        try
        {
            proc = Process.GetProcessById((int)targetPid);
            if (proc.HasExited) return true;
            var windows = CollectWindowsForPid(targetPid);
            foreach (var hwnd in windows)
            {
                if (proc.HasExited) return true;
                SendMessageTimeoutW(hwnd, WmQueryEndSession, IntPtr.Zero, (nint)EndSessionCloseApp, SmtoAbortIfHung, 200, out _);
                PostMessageW(hwnd, WmEndSession, new nint(1), (nint)EndSessionCloseApp);
            }
            return proc.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return true;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static List<nint> CollectWindowsForPid(uint targetPid)
    {
        var list = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == targetPid) list.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        nint msg = IntPtr.Zero;
        while ((msg = FindWindowExW(new nint(-3), msg, null, null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(msg, out var pid);
            if (pid == targetPid) list.Add(msg);
        }
        return list;
    }

    private static string ReadClassName(nint hwnd)
    {
        var sb = new StringBuilder(128);
        var len = GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : "";
    }

    private static string ReadWindowText(nint hwnd)
    {
        var sb = new StringBuilder(256);
        var len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : "";
    }

    public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct) =>
        Task.Run(() => PrepareCoreAsync(ct), ct);

    private async Task<DoubaoActivityResult> PrepareCoreAsync(CancellationToken ct)
    {
        var clientPath = DoubaoBackgroundCheckIn.ReadRegisteredClientPath();
        if (clientPath is null) return new(DoubaoActivityStatus.ClientMissing);
        if (!HasInitializedProfile) return new(DoubaoActivityStatus.LoginRequired);
        if (IsProfileLocked(_profileDirectory))
        {
            TryCleanupLingeringHiddenInstance();
            if (IsProfileLocked(_profileDirectory)) return new(DoubaoActivityStatus.ProfileInUse);
        }

        HiddenSession? session = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            session = StartHiddenWorker(_profileDirectory);
            if (session is null) return new(DoubaoActivityStatus.OpenFailed);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_wait + TimeSpan.FromSeconds(6));
            var line = await session.ReadProtocolLineAsync(timeout.Token);
            if (string.IsNullOrWhiteSpace(line))
            {
                await session.DisposeAsync();
                return new(DoubaoActivityStatus.Unreadable);
            }
            var parts = line.Split('|');
            if (parts.Length == 5 && parts[0] == "READY" &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) &&
                long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var startTicks) &&
                long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hwndValue) &&
                !string.IsNullOrWhiteSpace(parts[4]))
            {
                var target = new DoubaoActivityTarget(pid, startTicks, (nint)hwndValue, parts[4]);
                session.Attach(target, () => _sessions.TryRemove(target, out _));
                _sessions[target] = session;
                return new(DoubaoActivityStatus.Ready, target, session);
            }
            var status = parts.Length >= 2 && parts[0] == "STATUS" ? ParseStatus(parts[1]) : DoubaoActivityStatus.Unreadable;
            await session.DisposeAsync();
            return new(status);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (session is not null) await session.DisposeAsync();
            return new(DoubaoActivityStatus.PageMissing);
        }
        catch
        {
            if (session is not null) await session.DisposeAsync();
            throw;
        }
    }

    public bool TryGetSession(DoubaoActivityTarget target, out HiddenSession? session) =>
        _sessions.TryGetValue(target, out session);

    internal static bool IsProfileLocked(string profileDirectory)
    {
        var lockFile = Path.Combine(profileDirectory, "lockfile");
        if (!File.Exists(lockFile)) return false;
        try
        {
            using var stream = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    internal static bool IsLoginRedirectAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (address.StartsWith("chrome://doubao-login", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            uri.IdnHost.Equals("www.doubao.com", StringComparison.OrdinalIgnoreCase) &&
            uri.Query.Contains("loginSuccessBackUrl=", StringComparison.OrdinalIgnoreCase);
    }

    internal static DoubaoActivityStatus ParseStatus(string token) => token switch
    {
        "LOGIN_REQUIRED" => DoubaoActivityStatus.LoginRequired,
        "PROFILE_IN_USE" => DoubaoActivityStatus.ProfileInUse,
        "CLIENT_MISSING" => DoubaoActivityStatus.ClientMissing,
        "OPEN_FAILED" => DoubaoActivityStatus.OpenFailed,
        "WAITING_FOR_BUTTON" => DoubaoActivityStatus.WaitingForButton,
        "PAGE_MISSING" => DoubaoActivityStatus.PageMissing,
        "MULTIPLE_PAGES" => DoubaoActivityStatus.MultiplePages,
        _ => DoubaoActivityStatus.Unreadable
    };

    internal static string? BuildSelfWorkerCommandLine(string profileDirectory) =>
        BuildSelfWorkerCommandLine(Environment.ProcessPath, Environment.GetCommandLineArgs().FirstOrDefault(), profileDirectory);

    internal static string? BuildSelfWorkerCommandLine(string? processPath, string? entryArg, string profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(processPath)) return null;
        var normalizedProfile = Path.TrimEndingDirectorySeparator(profileDirectory);
        var isDotnetHost = Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);
        if (isDotnetHost && !string.IsNullOrWhiteSpace(entryArg) && entryArg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return $"\"{processPath}\" \"{entryArg}\" {WorkerSwitch} \"{normalizedProfile}\"";
        return $"\"{processPath}\" {WorkerSwitch} \"{normalizedProfile}\"";
    }

    internal static bool TryUnwrapProtocolLine(string? rawLine, out string payload)
    {
        if (rawLine is not null && rawLine.StartsWith(ProtocolPrefix, StringComparison.Ordinal))
        {
            payload = rawLine[ProtocolPrefix.Length..];
            return true;
        }
        payload = "";
        return false;
    }

    private static HiddenSession? StartHiddenWorker(string profileDirectory)
    {
        var cmdLine = BuildSelfWorkerCommandLine(profileDirectory);
        if (cmdLine is null) return null;

        var desktopName = "TG_Doubao_" + Guid.NewGuid().ToString("N")[..12];
        var hDesk = CreateDesktopW(desktopName, null, IntPtr.Zero, 0, DesktopAllAccess, IntPtr.Zero);
        if (hDesk == IntPtr.Zero) return null;

        nint hJob = IntPtr.Zero;
        nint stdinRead = IntPtr.Zero, stdinWrite = IntPtr.Zero;
        nint stdoutRead = IntPtr.Zero, stdoutWrite = IntPtr.Zero;
        nint stderrSink = IntPtr.Zero;
        try
        {
            hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob == IntPtr.Zero) return null;
            var limit = new JobObjectExtendedLimitInformation();
            limit.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            if (!SetInformationJobObject(hJob, 9, ref limit, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
                return null;

            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = true };
            if (!CreatePipe(out stdinRead, out stdinWrite, ref sa, 0) ||
                !CreatePipe(out stdoutRead, out stdoutWrite, ref sa, 0))
                return null;
            if (!SetHandleInformation(stdinWrite, HandleFlagInherit, 0) ||
                !SetHandleInformation(stdoutRead, HandleFlagInherit, 0))
                return null;

            // 将子进程 StdError 独立重定向到 NUL，避免豆包/Chromium 启动日志污染父子协议管道。
            stderrSink = CreateFileW("NUL", GenericWrite, FileShareReadWrite, ref sa, OpenExisting, 0, IntPtr.Zero);
            if (stderrSink == new nint(-1))
            {
                stderrSink = IntPtr.Zero;
                return null;
            }

            var si = new StartupInfoW
            {
                Size = Marshal.SizeOf<StartupInfoW>(),
                Desktop = "WinSta0\\" + desktopName,
                Flags = StartfUseStdHandles,
                StdInput = stdinRead,
                StdOutput = stdoutWrite,
                StdError = stderrSink
            };
            if (!CreateProcessW(null, new StringBuilder(cmdLine), IntPtr.Zero, IntPtr.Zero, true,
                    CreateNoWindow | CreateSuspended, IntPtr.Zero, null, ref si, out var pi))
                return null;

            if (!AssignProcessToJobObject(hJob, pi.Process))
            {
                TerminateProcess(pi.Process, 1);
                CloseHandle(pi.Thread);
                CloseHandle(pi.Process);
                return null;
            }
            var resumed = ResumeThread(pi.Thread);
            CloseHandle(pi.Thread);
            if (resumed == uint.MaxValue)
            {
                CloseHandle(pi.Process);
                return null;
            }
            CloseHandle(stdinRead); stdinRead = IntPtr.Zero;
            CloseHandle(stdoutWrite); stdoutWrite = IntPtr.Zero;
            if (stderrSink != IntPtr.Zero) { CloseHandle(stderrSink); stderrSink = IntPtr.Zero; }

            var session = new HiddenSession(hDesk, hJob, pi.Process, stdinWrite, stdoutRead);
            hDesk = hJob = stdinWrite = stdoutRead = IntPtr.Zero;
            return session;
        }
        finally
        {
            if (stdinRead != IntPtr.Zero) CloseHandle(stdinRead);
            if (stdinWrite != IntPtr.Zero) CloseHandle(stdinWrite);
            if (stdoutRead != IntPtr.Zero) CloseHandle(stdoutRead);
            if (stdoutWrite != IntPtr.Zero) CloseHandle(stdoutWrite);
            if (stderrSink != IntPtr.Zero) CloseHandle(stderrSink);
            if (hJob != IntPtr.Zero) CloseHandle(hJob);
            if (hDesk != IntPtr.Zero) CloseDesktop(hDesk);
        }
    }

    internal sealed class HiddenSession : IAsyncDisposable
    {
        private readonly nint _desktop;
        private readonly nint _job;
        private readonly nint _process;
        private readonly StreamWriter _writer;
        private readonly StreamReader _reader;
        private Action? _onDispose;
        private int _disposed;

        public HiddenSession(nint desktop, nint job, nint process, nint stdinWrite, nint stdoutRead)
        {
            _desktop = desktop;
            _job = job;
            _process = process;
            _writer = new StreamWriter(new FileStream(new SafeFileHandle(stdinWrite, true), FileAccess.Write), new UTF8Encoding(false)) { AutoFlush = true };
            _reader = new StreamReader(new FileStream(new SafeFileHandle(stdoutRead, true), FileAccess.Read), Encoding.UTF8);
        }

        public void Attach(DoubaoActivityTarget _, Action onDispose) => _onDispose = onDispose;

        // Windows 匿名管道使用同步 I/O，超时后先停止等待，再由 Job 回收关闭写端。
        // 仅接受带 TG_PROTO| 前缀的协议行，自动跳过任何子进程/运行时杂散输出。
        public async Task<string?> ReadProtocolLineAsync(CancellationToken ct)
        {
            for (var skipped = 0; skipped < 4096; skipped++)
            {
                var line = await _reader.ReadLineAsync().WaitAsync(ct);
                if (line is null) return null;
                if (TryUnwrapProtocolLine(line, out var payload)) return payload;
            }
            return null;
        }

        public async Task<bool> InvokeAsync(DateOnly day, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var expectedDay = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await _writer.WriteLineAsync($"INVOKE|{expectedDay}".AsMemory(), timeout.Token);
            var reply = await ReadProtocolLineAsync(timeout.Token);
            return reply switch
            {
                "INVOKE|OK" => true,
                "INVOKE|CHANGED" => false,
                "INVOKE|UNCERTAIN" => throw new Core.CreditException("豆包按钮执行结果待核对。"),
                _ => throw new Core.CreditException("豆包后台签到结果待核对。")
            };
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _onDispose?.Invoke();
            try
            {
                await _writer.WriteLineAsync("CLOSE");
                await _writer.FlushAsync();
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }

            await Task.Run(() => WaitForSingleObject(_process, 4000));
            // 先回收进程树并关闭管道的另一端，再清理读写流。
            CloseHandle(_job);
            try { _writer.Dispose(); } catch { }
            try { _reader.Dispose(); } catch { }
            CloseHandle(_process);
            await Task.Delay(200);
            CloseDesktop(_desktop);
        }
    }

    /// <summary>
    /// 在独立 Win32 桌面子进程内执行：启动独立豆包实例，通过 UIA 识别活动页与签到按钮，
    /// 响应父进程 INVOKE / CLOSE 指令，并优雅关闭窗口释放锁文件。
    /// </summary>
    internal static int RunWorkerProcess(string[] args)
    {
        var idx = Array.IndexOf(args, WorkerSwitch);
        if (idx < 0 || idx + 1 >= args.Length) return 2;
        var profileDirectory = args[idx + 1];
        var clientPath = DoubaoBackgroundCheckIn.ReadRegisteredClientPath();
        if (clientPath is null) { WriteProtocol("STATUS|CLIENT_MISSING"); return 0; }
        if (IsProfileLocked(profileDirectory)) { WriteProtocol("STATUS|PROFILE_IN_USE"); return 0; }

        Process? launched = null;
        try
        {
            // 先清除本 worker 协议管道句柄的可继承标记，避免 Doubao 及其子进程（如 crashpad）持有父子协议管道。
            DisableStandardHandleInheritance();
            Directory.CreateDirectory(profileDirectory);
            launched = Process.Start(new ProcessStartInfo
            {
                FileName = clientPath,
                ArgumentList = { $"--user-data-dir={profileDirectory}", "--disable-background-mode",
                    "--force-renderer-accessibility", "--", $"--open-url={DoubaoDesktopPage.LaunchUrl}" },
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (launched is null) { WriteProtocol("STATUS|OPEN_FAILED"); return 0; }
            launched.StandardInput.Close();
            // 隔离并排空豆包进程自身的标准输出/错误流，防止继承协议管道或阻塞缓冲区。
            launched.OutputDataReceived += (_, _) => { };
            launched.ErrorDataReceived += (_, _) => { };
            launched.BeginOutputReadLine();
            launched.BeginErrorReadLine();

            var automation = CreateAutomation();
            var deadline = Stopwatch.StartNew();
            var seenActivity = false;
            var loginHits = 0;
            DoubaoActivityTarget? readyTarget = null;

            while (deadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                var scan = ScanHiddenDesktop(automation, clientPath);
                if (scan.MultiplePages)
                {
                    WriteProtocol("STATUS|MULTIPLE_PAGES");
                    GracefulShutdown(clientPath, launched);
                    return 0;
                }
                if (scan.ActivityTarget is { } found)
                {
                    seenActivity = true;
                    loginHits = 0;
                    if (scan.ButtonReady)
                    {
                        readyTarget = found;
                        WriteProtocol($"READY|{found.ProcessId}|{found.ProcessStart}|{found.Window}|{found.Document}");
                        break;
                    }
                }
                else if (scan.LoginRedirectDetected)
                {
                    if (++loginHits >= 6)
                    {
                        WriteProtocol("STATUS|LOGIN_REQUIRED");
                        GracefulShutdown(clientPath, launched);
                        return 0;
                    }
                }
                else
                {
                    loginHits = 0;
                }
                Thread.Sleep(500);
            }

            if (readyTarget is null)
            {
                WriteProtocol(seenActivity ? "STATUS|WAITING_FOR_BUTTON" : "STATUS|PAGE_MISSING");
                GracefulShutdown(clientPath, launched);
                return 0;
            }

            while (true)
            {
                var command = ReadLineWithTimeout(TimeSpan.FromSeconds(25));
                if (command is null || command == "CLOSE") break;
                if (command.StartsWith("INVOKE|", StringComparison.Ordinal))
                {
                    var expectedDay = command[7..];
                    var currentDay = Core.CreditProviders.Day(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (expectedDay != currentDay)
                    {
                        WriteProtocol("INVOKE|CHANGED");
                        continue;
                    }
                    var button = FindReadyButton(automation, clientPath, readyTarget);
                    if (button is not { } ready)
                    {
                        WriteProtocol("INVOKE|CHANGED");
                        continue;
                    }
                    try
                    {
                        if (DoubaoBackgroundCheckIn.ScrollButtonIntoView(ready.Element))
                            button = FindReadyButton(automation, clientPath, readyTarget);
                        if (button is not { } current ||
                            expectedDay != Core.CreditProviders.Day(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                        {
                            WriteProtocol("INVOKE|CHANGED");
                            continue;
                        }
                        current.Invoke.Invoke();
                        // 让页面有时间提交签到，避免关闭流程中断正在发送的请求。
                        Thread.Sleep(1500);
                        WriteProtocol("INVOKE|OK");
                    }
                    catch (COMException)
                    {
                        WriteProtocol("INVOKE|UNCERTAIN");
                    }
                }
            }

            GracefulShutdown(clientPath, launched);
            WriteProtocol("CLOSED");
            return 0;
        }
        catch
        {
            WriteProtocol("STATUS|UNREADABLE");
            if (launched is not null)
            {
                try { GracefulShutdown(clientPath, launched); } catch { }
            }
            return 1;
        }
        finally
        {
            launched?.Dispose();
        }
    }

    private static void WriteProtocol(string line)
    {
        Console.Out.WriteLine(ProtocolPrefix + line);
        Console.Out.Flush();
    }

    private static void DisableStandardHandleInheritance()
    {
        foreach (var stdId in new[] { StdInputHandle, StdOutputHandle, StdErrorHandle })
        {
            var handle = GetStdHandle(stdId);
            if (handle != IntPtr.Zero && handle != new nint(-1))
                SetHandleInformation(handle, HandleFlagInherit, 0);
        }
    }

    private static string? ReadLineWithTimeout(TimeSpan timeout)
    {
        var task = Task.Run(Console.In.ReadLine);
        return task.Wait(timeout) ? task.Result : null;
    }

    private readonly record struct HiddenScan(DoubaoActivityTarget? ActivityTarget, bool ButtonReady, bool MultiplePages, bool LoginRedirectDetected);

    private static HiddenScan ScanHiddenDesktop(IUIAutomation2 automation, string clientPath)
    {
        var activities = new List<(IUIAutomationElement Page, DoubaoActivityTarget Target)>();
        var loginDetected = false;
        var docCondition = automation.CreatePropertyCondition(ControlTypeProperty, DocumentControl);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (!string.Equals(process.ProcessName, "Doubao", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(process.MainModule?.FileName, clientPath, StringComparison.OrdinalIgnoreCase))
                    return true;
                var start = process.StartTime.ToUniversalTime().Ticks;
                var window = automation.ElementFromHandle(hwnd);
                var docs = window.FindAll(TreeScope.TreeScope_Descendants, docCondition);
                for (var i = 0; i < docs.Length; i++)
                {
                    var doc = docs.GetElement(i);
                    var address = doc.GetCurrentPropertyValue(ValueProperty) as string;
                    if (DoubaoBackgroundCheckIn.IsActivityAddress(address))
                    {
                        if (doc.GetRuntimeId() is { Length: > 0 } runtimeId)
                            activities.Add((doc, new((int)pid, start, hwnd, string.Join(".", runtimeId))));
                    }
                    else if (IsLoginRedirectAddress(address))
                    {
                        loginDetected = true;
                    }
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or IOException or ArgumentException) { }
            return true;
        }, IntPtr.Zero);

        if (activities.Count > 1) return new(null, false, true, false);
        if (activities is [var single])
        {
            var ready = false;
            try { ready = DoubaoBackgroundCheckIn.ButtonOnPage(automation, single.Page) is not null; }
            catch (COMException) { }
            return new(single.Target, ready, false, false);
        }
        return new(null, false, false, loginDetected);
    }

    private static (IUIAutomationElement Element, IUIAutomationInvokePattern Invoke)? FindReadyButton(IUIAutomation2 automation, string clientPath, DoubaoActivityTarget expected)
    {
        var docCondition = automation.CreatePropertyCondition(ControlTypeProperty, DocumentControl);
        (IUIAutomationElement Element, IUIAutomationInvokePattern Invoke)? found = null;
        var matches = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != expected.ProcessId || hwnd != expected.Window) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.StartTime.ToUniversalTime().Ticks != expected.ProcessStart ||
                    !string.Equals(process.MainModule?.FileName, clientPath, StringComparison.OrdinalIgnoreCase))
                    return true;
                var window = automation.ElementFromHandle(hwnd);
                var docs = window.FindAll(TreeScope.TreeScope_Descendants, docCondition);
                for (var i = 0; i < docs.Length; i++)
                {
                    var doc = docs.GetElement(i);
                    if (!DoubaoBackgroundCheckIn.IsActivityAddress(doc.GetCurrentPropertyValue(ValueProperty) as string)) continue;
                    if (doc.GetRuntimeId() is not { Length: > 0 } id || string.Join(".", id) != expected.Document) continue;
                    matches++;
                    found = DoubaoBackgroundCheckIn.ButtonOnPage(automation, doc);
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or IOException or ArgumentException) { }
            return true;
        }, IntPtr.Zero);
        return matches == 1 ? found : null;
    }

    private static void GracefulShutdown(string clientPath, Process launched)
    {
        var targetPids = new HashSet<uint>();
        try { if (!launched.HasExited) targetPids.Add((uint)launched.Id); } catch { }
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (!string.Equals(process.ProcessName, "Doubao", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(process.MainModule?.FileName, clientPath, StringComparison.OrdinalIgnoreCase))
                    return true;
                targetPids.Add(pid);
                if (IsWindowVisible(hwnd))
                    PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException or ArgumentException) { }
            return true;
        }, IntPtr.Zero);

        foreach (var pid in targetPids)
            TryExitBrowserProcessGracefully(pid, TimeSpan.FromSeconds(2));

        try { if (!launched.HasExited) launched.WaitForExit(500); } catch { }
    }

    private static IUIAutomation2 CreateAutomation() => new CUIAutomation8
    {
        AutoSetFocus = 0,
        ConnectionTimeout = 1_500,
        TransactionTimeout = 2_500
    };

    private delegate bool EnumWindowsCallback(nint window, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoW
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute;
        public uint Flags;
        public short ShowWindow, Reserved2Count;
        public nint Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktopW(string desktop, string? device, nint devMode, uint flags, uint desiredAccess, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint childAfter, string? className, string? windowTitle);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out WinRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder buffer, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, StringBuilder buffer, int maxCount);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string fileName, uint desiredAccess, uint shareMode, ref SecurityAttributes security,
        uint creationDisposition, uint flagsAndAttributes, nint templateFile);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out nint readPipe, out nint writePipe, ref SecurityAttributes security, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int stdHandle);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? appName, StringBuilder commandLine, nint procAttr, nint threadAttr,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, nint environment, string? currentDir,
        ref StartupInfoW startupInfo, out ProcessInformation processInfo);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JobObjectExtendedLimitInformation info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(nint process, uint exitCode);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
