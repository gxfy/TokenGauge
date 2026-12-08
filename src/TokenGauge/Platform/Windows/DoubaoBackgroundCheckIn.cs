using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using Microsoft.Win32;

namespace TokenGauge;

public sealed record DoubaoActivityTarget(int ProcessId, long ProcessStart, nint Window, string Document);
public enum DoubaoActivityStatus { PageMissing, WaitingForButton, Ready, MultiplePages, Unreadable, ClientMissing, OpenFailed, LoginRequired, ProfileInUse }
public sealed record DoubaoActivityResult(DoubaoActivityStatus Status, DoubaoActivityTarget? Target = null,
    IAsyncDisposable? TemporaryPage = null);

public interface IDoubaoBackgroundCheckIn
{
    Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct);
    Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct, bool silent) => PrepareAsync(ct);
    Task<bool> InvokeAsync(DoubaoActivityTarget target, DateOnly day, CancellationToken ct);
    bool HasSilentProfile => false;
    bool IsSilentProfileLocked => false;
    bool HasVisibleSilentLoginWindow => false;
    bool TryOpenSilentLogin() => false;
    bool TryCleanupHiddenSilentLogin(bool ignoreGracePeriod = false) => false;
    bool TryResetSilentProfile(out string message) { message = "当前环境不支持清除独立豆包配置。"; return false; }
}

internal sealed class DoubaoBackgroundCheckIn : IDoubaoBackgroundCheckIn
{
    private const int ControlTypeProperty = 30003, NameProperty = 30005, ValueProperty = 30045;
    private const int DocumentControl = 50030, ButtonControl = 50000, TabItemControl = 50019;
    private const int InvokePattern = 10000, WindowPattern = 10009, ScrollItemPattern = 10017;
    private const string ActivityWindowTitle = "免费用豆包工作 - 豆包浏览器";
    private readonly Func<CancellationToken, Task<DoubaoActivityResult>> _inspect;
    private readonly Func<CancellationToken, Task<bool>> _open;
    private readonly Func<HashSet<nint>?> _snapshotWindows;
    private readonly Func<DoubaoActivityTarget, ValueTask> _close;
    private readonly TimeSpan _wait;
    private readonly DoubaoHiddenDesktopCheckIn _hidden;
    private sealed record Activity(IUIAutomationElement Page, DoubaoActivityTarget Target);
    private sealed class TemporaryActivity(DoubaoActivityTarget target, Func<DoubaoActivityTarget, ValueTask> close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => close(target);
    }

    public DoubaoBackgroundCheckIn() : this(InspectAsync, DoubaoDesktopPage.TryOpenAsync, TimeSpan.FromSeconds(30)) { }

    internal DoubaoBackgroundCheckIn(Func<CancellationToken, Task<DoubaoActivityResult>> inspect,
        Func<CancellationToken, Task<bool>> open, TimeSpan wait,
        Func<HashSet<nint>?>? snapshotWindows = null, Func<DoubaoActivityTarget, ValueTask>? close = null,
        DoubaoHiddenDesktopCheckIn? hidden = null)
    {
        _inspect = inspect;
        _open = open;
        _wait = wait;
        _snapshotWindows = snapshotWindows ?? SnapshotWindows;
        _close = close ?? CloseTemporaryWindowAsync;
        _hidden = hidden ?? new DoubaoHiddenDesktopCheckIn(wait: wait);
    }

    public bool HasSilentProfile => _hidden.HasInitializedProfile;
    public bool IsSilentProfileLocked => _hidden.IsProfileInUse;
    public bool HasVisibleSilentLoginWindow => _hidden.HasVisibleInteractiveWindow();
    public bool TryOpenSilentLogin() => _hidden.TryOpenInteractiveLogin();
    public bool TryCleanupHiddenSilentLogin(bool ignoreGracePeriod = false) => _hidden.TryCleanupLingeringHiddenInstance(ignoreGracePeriod);
    public bool TryResetSilentProfile(out string message) => _hidden.TryResetProfile(out message);
    public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct) => PrepareAsync(ct, silent: false);
    public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct, bool silent) =>
        silent ? _hidden.PrepareAsync(ct) : PrepareVisibleAsync(ct);

    private async Task<DoubaoActivityResult> PrepareVisibleAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_wait);
        var token = timeout.Token;
        var canOpen = true;
        HashSet<nint>? existingWindows = null;
        DoubaoActivityTarget? temporaryTarget = null;
        var lastRead = new DoubaoActivityResult(DoubaoActivityStatus.Unreadable);
        DoubaoActivityResult WithCleanup() => temporaryTarget is { } target
            ? lastRead with { TemporaryPage = new TemporaryActivity(target, _close) }
            : lastRead;
        try
        {
            while (true)
            {
                var observation = await _inspect(token).WaitAsync(token);
                if (existingWindows is not null)
                {
                    if (observation.Status == DoubaoActivityStatus.MultiplePages ||
                        (observation.Target is { } observed && (existingWindows.Contains(observed.Window) ||
                            (temporaryTarget is not null && temporaryTarget != observed))))
                    {
                        // 页面归属有歧义，取消本次自动关窗。
                        existingWindows = null;
                        temporaryTarget = null;
                    }
                    else if (observation.Target is { } newTarget)
                        temporaryTarget = newTarget;
                }
                token.ThrowIfCancellationRequested();
                lastRead = observation;
                switch (lastRead.Status)
                {
                    case DoubaoActivityStatus.WaitingForButton:
                        canOpen = false;
                        break;
                    case DoubaoActivityStatus.PageMissing when canOpen:
                        canOpen = false;
                        existingWindows = _snapshotWindows();
                        if (!await _open(token)) return new(DoubaoActivityStatus.OpenFailed);
                        break;
                    case DoubaoActivityStatus.PageMissing:
                    case DoubaoActivityStatus.Unreadable:
                        break;
                    default:
                        return WithCleanup();
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return WithCleanup(); }
        catch
        {
            if (temporaryTarget is not null) await _close(temporaryTarget);
            throw;
        }
    }

    private static Task<DoubaoActivityResult> InspectAsync(CancellationToken ct) =>
        Task.Run(() => TryRead(() =>
        {
            var path = ReadRegisteredClientPath();
            if (path is null) return new DoubaoActivityResult(DoubaoActivityStatus.ClientMissing);
            var automation = CreateAutomation();
            var pages = FindActivities(automation, path, ct);
            if (pages is null) return new(DoubaoActivityStatus.Unreadable);
            if (pages.Count == 0) return new(DoubaoActivityStatus.PageMissing);
            if (pages is not [var page]) return new(DoubaoActivityStatus.MultiplePages);
            return ButtonOnPage(automation, page.Page) is null
                ? new(DoubaoActivityStatus.WaitingForButton, page.Target) : new(DoubaoActivityStatus.Ready, page.Target);
        }, new DoubaoActivityResult(DoubaoActivityStatus.Unreadable)), ct);

    private static HashSet<nint>? SnapshotWindows()
    {
        var windows = new HashSet<nint>();
        return EnumWindows((hwnd, _) => { windows.Add(hwnd); return true; }, 0) ? windows : null;
    }

    private static async ValueTask CloseTemporaryWindowAsync(DoubaoActivityTarget target)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        try
        {
            if (!await Task.Run(() => TryRead(() => TryCloseTemporaryWindow(target, token), false)).WaitAsync(token)) return;
            while (IsWindowVisible(target.Window))
                await Task.Delay(100, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static bool TryCloseTemporaryWindow(DoubaoActivityTarget target, CancellationToken ct)
    {
        var path = ReadRegisteredClientPath();
        if (path is null || GetWindowThreadProcessId(target.Window, out var pid) == 0 || pid != target.ProcessId) return false;
        using var process = Process.GetProcessById(target.ProcessId);
        if (process.StartTime.ToUniversalTime().Ticks != target.ProcessStart ||
            !string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return false;

        var automation = CreateAutomation();
        var window = automation.ElementFromHandle(target.Window);
        if (window.CurrentName != ActivityWindowTitle) return false;
        var tabs = window.FindAll(TreeScope.TreeScope_Descendants,
            automation.CreatePropertyCondition(ControlTypeProperty, TabItemControl));
        if (tabs.Length != 1) return false;
        var documents = window.FindAll(TreeScope.TreeScope_Descendants,
            automation.CreatePropertyCondition(ControlTypeProperty, DocumentControl));
        if (documents.Length != 1) return false;
        var page = documents.GetElement(0);
        if (!IsActivityAddress(page.GetCurrentPropertyValue(ValueProperty) as string) ||
            page.GetRuntimeId() is not { Length: > 0 } id || string.Join(".", id) != target.Document) return false;

        if (window.GetCurrentPattern(WindowPattern) is not IUIAutomationWindowPattern close) return false;
        ct.ThrowIfCancellationRequested();
        close.Close();
        return true;
    }

    public Task<bool> InvokeAsync(DoubaoActivityTarget target, DateOnly day, CancellationToken ct) =>
        _hidden.TryGetSession(target, out var session) && session is not null
            ? session.InvokeAsync(day, ct)
            : Task.Run(() =>
            {
                (IUIAutomationElement Element, IUIAutomationInvokePattern Invoke)? button;
                try { button = TryRead(() => FindButton(target, ct), null); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
                if (button is not { } ready || ct.IsCancellationRequested || Core.CreditProviders.Day(DateTimeOffset.UtcNow) != day) return false;
                // 按钮位于折叠下方时先滚动进入视口再触发点击；调用开始后的错误也可能已提交，交给日账核对。
                if (ScrollButtonIntoView(ready.Element))
                {
                    try { button = TryRead(() => FindButton(target, ct), null); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
                }
                if (button is not { } current || ct.IsCancellationRequested ||
                    Core.CreditProviders.Day(DateTimeOffset.UtcNow) != day) return false;
                try { current.Invoke.Invoke(); }
                catch (COMException) { throw new Core.CreditException("豆包按钮执行结果待核对。"); }
                return true;
            });

    private static T TryRead<T>(Func<T> action, T unavailable)
    {
        try { return action(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or IOException or ArgumentException)
        { return unavailable; }
    }

    private static IUIAutomation2 CreateAutomation() => new CUIAutomation8
    {
        AutoSetFocus = 0,
        ConnectionTimeout = 1_000,
        TransactionTimeout = 2_000
    };

    private static (IUIAutomationElement Element, IUIAutomationInvokePattern Invoke)? FindButton(DoubaoActivityTarget target, CancellationToken ct)
    {
        var path = ReadRegisteredClientPath();
        if (path is null) return null;
        var automation = CreateAutomation();
        if (FindActivities(automation, path, ct) is not [var activity] || activity.Target != target) return null;
        return ButtonOnPage(automation, activity.Page);
    }

    internal static bool IsButtonActionable(bool isEnabled, bool isOffscreen, int left, int top, int right, int bottom) =>
        isEnabled && (!isOffscreen || ((long)right - left > 1 && (long)bottom - top > 1));

    internal static bool ScrollButtonIntoView(IUIAutomationElement button)
    {
        try
        {
            if (button.CurrentIsOffscreen == 0 ||
                button.GetCurrentPattern(ScrollItemPattern) is not IUIAutomationScrollItemPattern scroll)
                return false;

            scroll.ScrollIntoView();
            Thread.Sleep(150);
            return true;
        }
        catch (COMException) { return true; }
    }

    internal static (IUIAutomationElement Element, IUIAutomationInvokePattern Invoke)? ButtonOnPage(IUIAutomation2 automation, IUIAutomationElement page)
    {
        var condition = automation.CreateAndCondition(
            automation.CreatePropertyCondition(ControlTypeProperty, ButtonControl),
            automation.CreatePropertyCondition(NameProperty, "立即签到"));
        var buttons = page.FindAll(TreeScope.TreeScope_Descendants, condition);
        if (buttons.Length != 1) return null;
        var button = buttons.GetElement(0);
        if (button.CurrentIsEnabled == 0) return null;
        if (button.CurrentIsOffscreen != 0)
        {
            var rect = button.CurrentBoundingRectangle;
            if (!IsButtonActionable(true, true, rect.left, rect.top, rect.right, rect.bottom)) return null;
        }
        return button.GetCurrentPattern(InvokePattern) is IUIAutomationInvokePattern invoke ? (button, invoke) : null;
    }

    private static List<Activity>? FindActivities(IUIAutomation2 automation, string path, CancellationToken ct)
    {
        var candidates = new List<Activity>();
        var incomplete = false;
        var condition = automation.CreatePropertyCondition(ControlTypeProperty, DocumentControl);
        var enumerated = EnumWindows((hwnd, _) =>
        {
            if (ct.IsCancellationRequested || candidates.Count > 1) return false;
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0) return true;
            var readingClient = false;
            var read = TryRead(() =>
            {
                // 先核对注册的客户端可执行文件，避免使用浏览器或同名窗口。
                using var process = Process.GetProcessById((int)processId);
                if (!string.Equals(process.ProcessName, "Doubao", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return false;
                readingClient = true;
                var start = process.StartTime.ToUniversalTime().Ticks;
                var window = automation.ElementFromHandle(hwnd);
                var documents = window.FindAll(TreeScope.TreeScope_Descendants, condition);
                for (var i = 0; i < documents.Length && !ct.IsCancellationRequested; i++)
                {
                    var page = documents.GetElement(i);
                    if (!IsActivityAddress(page.GetCurrentPropertyValue(ValueProperty) as string)) continue;
                    if (page.GetRuntimeId() is not { Length: > 0 } id) { incomplete = true; continue; }
                    var target = new DoubaoActivityTarget((int)processId, start, hwnd, string.Join(".", id));
                    candidates.Add(new(page, target));
                }
                return true;
            }, false);
            if (readingClient && !read) incomplete = true;
            return true;
        }, IntPtr.Zero);
        ct.ThrowIfCancellationRequested();
        return candidates.Count > 1 || (enumerated && !incomplete) ? candidates : null;
    }

    internal static bool IsActivityAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IdnHost == "www.doubao.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.AbsolutePath == "/pc/agent-explore";

    internal static string? ReadRegisteredClientPath()
    {
        using var key = Registry.ClassesRoot.OpenSubKey(@"doubaoapp\shell\open\command");
        var command = key?.GetValue(null) as string;
        if (command is null || !command.StartsWith('"')) return null;
        var end = command.IndexOf('"', 1);
        if (end < 0) return null;
        var path = command[1..end];
        return Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals("Doubao.exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private delegate bool EnumWindowsCallback(nint window, nint data);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
}
