using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Automation;
using TokenGauge.Core;

namespace TokenGauge;

public static class TaskbarPlacement
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint childAfter, string className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int max);
    private delegate void WinEventCallback(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
    private const uint DwmwaNcrenderingPolicy = 2;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaBorderColor = 34;
    private const int DwmncrpDisabled = 1;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);
    private sealed record Layout(nint Handle, PixelRect Taskbar, PixelRect Tray, PixelRect[] Buttons, DateTimeOffset At);
    private static Layout? _layout;
    private static Task? _reading;
    private static int _layoutVersion;
    private static nint _watchHandle, _foregroundWatch, _watchedBar;
    private static readonly WinEventCallback WatchCallback = OnTaskbarEvent;
    private static readonly WinEventCallback ForegroundCallback = (_, _, _, _, _, _, _) => ZOrderMayHaveChanged?.Invoke();
    public static event Action? LayoutChanged;
    public static event Action? ZOrderMayHaveChanged;

    public static void WatchLayout()
    {
        var bar = FindWindow("Shell_TrayWnd", null);
        if (bar == _watchedBar && _watchHandle != 0 && _foregroundWatch != 0) return;
        StopWatching();
        if (bar == 0) return;
        GetWindowThreadProcessId(bar, out var process);
        if (process == 0) return;
        _watchedBar = bar;
        _watchHandle = SetWinEventHook(0x8000, 0x800B, 0, WatchCallback, process, 0, 0x0002);
        _foregroundWatch = SetWinEventHook(0x0003, 0x0003, 0, ForegroundCallback, 0, 0, 0x0002);
    }

    public static void StopWatching()
    {
        if (_watchHandle != 0) UnhookWinEvent(_watchHandle);
        if (_foregroundWatch != 0) UnhookWinEvent(_foregroundWatch);
        _watchHandle = _foregroundWatch = _watchedBar = 0;
    }

    private static void OnTaskbarEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time)
    {
        if (eventType is not (0x8000 or 0x8001 or 0x8002 or 0x8003 or 0x8004 or 0x800B)) return;
        if (window == 0 || window != _watchedBar && !IsChild(_watchedBar, window)) return;
        if (eventType == 0x8004) ZOrderMayHaveChanged?.Invoke();
        RequestLayoutRefresh();
    }

    internal static void RequestLayoutRefresh()
    {
        Interlocked.Increment(ref _layoutVersion);
        LayoutChanged?.Invoke();
    }

    public static Task RefreshLayoutAsync()
    {
        if (_reading is { IsCompleted: false }) return _reading;
        _reading = Task.Run(() =>
        {
            try
            {
                var version = Volatile.Read(ref _layoutVersion);
                var bar = FindWindow("Shell_TrayWnd", null);
                var tray = FindWindowEx(bar, 0, "TrayNotifyWnd", null);
                if (bar == 0 || tray == 0 || !GetWindowRect(bar, out var barRect) || !GetWindowRect(tray, out var trayRect)) { _layout = null; return; }
                var root = AutomationElement.FromHandle(bar);
                var elements = root.FindAll(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
                var buttons = new List<PixelRect>();
                foreach (AutomationElement element in elements)
                {
                    var current = element.Current;
                    if (current.IsOffscreen) continue;
                    var rect = current.BoundingRectangle;
                    if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                        buttons.Add(new((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top), (int)Math.Ceiling(rect.Width), (int)Math.Ceiling(rect.Height)));
                }
                if (version == Volatile.Read(ref _layoutVersion))
                    _layout = new(bar, ToPixelRect(barRect), ToPixelRect(trayRect), buttons.ToArray(), DateTimeOffset.UtcNow);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            { /* 单次 UIA 读取失败保留最近布局；超过有效期后由定位逻辑隐藏。 */ }
        });
        return _reading;
    }
    private static PixelRect ToPixelRect(Rect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    public static string LayoutSummary() => _layout is { } layout ?
        $"Taskbar={layout.Taskbar}; Tray={layout.Tray}; buttons={layout.Buttons.Length}; layout watcher={_watchHandle != 0}; foreground watcher={_foregroundWatch != 0}" : "Taskbar layout unavailable";

    public static string WindowSummary(Window window) => GetWindowRect(new WindowInteropHelper(window).Handle, out var rect) ?
        "Widget=" + ToPixelRect(rect) + "; above taskbar=" + IsAboveTaskbar(window) : "Widget bounds unavailable";

    public static bool IsAboveTaskbar(Window window) => HasHigherZOrder(new WindowInteropHelper(window).Handle, FindWindow("Shell_TrayWnd", null));
    internal static bool IsForeground(Window window) => GetForegroundWindow() == new WindowInteropHelper(window).Handle;

    internal static bool HasHigherZOrder(nint front, nint back)
    {
        if (front == 0 || back == 0 || front == back) return false;
        bool? higher = null;
        EnumWindows((window, _) =>
        {
            if (window == front) { higher = true; return false; }
            if (window == back) { higher = false; return false; }
            return true;
        }, 0);
        return higher == true;
    }

    internal static bool EnsureAbove(nint window, nint taskbar)
    {
        if (HasHigherZOrder(window, taskbar)) return true;
        // 只恢复层级，保留位置、尺寸和激活状态，不通过隐藏/显示来刷新。
        return SetWindowPos(window, new nint(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200) &&
            HasHigherZOrder(window, taskbar);
    }

    public static void Configure(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var style = GetWindowLongPtr(handle, -20).ToInt64();
        SetWindowLongPtr(handle, -20, new nint(style | 0x08000000 | 0x00000080));

        // 显式关闭 Windows 11 DWM 非客户区边框与圆角描边，彻底消除任务栏监控条外层灰框
        var ncrp = DwmncrpDisabled;
        _ = DwmSetWindowAttribute(handle, DwmwaNcrenderingPolicy, ref ncrp, sizeof(int));
        var corner = DwmwcpDoNotRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        var borderColor = DwmwaColorNone;
        _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColor, sizeof(int));
    }

    public static bool Position(Window window, MonitorSettings settings)
    {
        var taskbar = FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0 || !GetWindowRect(taskbar, out var rect)) return false;
        var layout = _layout;
        if (layout is null || layout.Handle != taskbar || DateTimeOffset.UtcNow - layout.At > TimeSpan.FromSeconds(6)) return false;
        var tray = FindWindowEx(taskbar, 0, "TrayNotifyWnd", null);
        if (tray == 0 || !GetWindowRect(tray, out var trayRect) || ToPixelRect(rect) != layout.Taskbar || ToPixelRect(trayRect) != layout.Tray) return false;
        var handle = new WindowInteropHelper(window).Handle;
        var screen = System.Windows.Forms.Screen.FromHandle(taskbar).Bounds;
        if (rect.Bottom <= screen.Top + 3 || rect.Top >= screen.Bottom - 3 || rect.Right <= screen.Left + 3 || rect.Left >= screen.Right - 3) return false;
        var foreground = GetForegroundWindow();
        if (foreground != 0 && foreground != handle && GetWindowRect(foreground, out var front))
        {
            var className = new StringBuilder(128); GetClassName(foreground, className, className.Capacity);
            if (FullscreenPolicy.ShouldHideWidget(ToPixelRect(front),
                new(screen.Left, screen.Top, screen.Width, screen.Height),
                GetWindowLongPtr(foreground, -20).ToInt64(), GetWindow(foreground, 4) != 0, className.ToString()))
                return false;
        }
        var scale = GetDpiForWindow(taskbar) / 96d;
        if (scale <= 0) scale = 1;
        var width = (int)Math.Round(settings.WidgetWidth * scale);
        var height = Math.Min((int)Math.Round(36 * scale), rect.Bottom - rect.Top - 4);
        if (height < 20) return false;
        var slot = TaskbarSlotPlanner.Find(ToPixelRect(rect), layout.Tray, layout.Buttons, width,
            (int)Math.Round(280 * scale), height, (int)Math.Ceiling(settings.TrayGap * scale));
        if (slot is not { } area) return false;
        if (GetWindowRect(handle, out var current) && ToPixelRect(current) == area) return EnsureAbove(handle, taskbar);
        return SetWindowPos(handle, new nint(-1), area.Left, area.Top, area.Width, area.Height, 0x0010);
    }
}
