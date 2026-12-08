using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TokenGauge;

/// <summary>
/// 为无边框 WindowChrome 窗口处理 WM_GETMINMAXINFO，确保最大化严格落在当前显示器工作区（rcWork）内，
/// 不遮挡系统任务栏；当任务栏启用自动隐藏且工作区等于整屏时，在任务栏所在边缘留出 2 设备像素触发边。
/// </summary>
internal static class WindowMaximizeBounds
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint AbmGetAutoHideBarEx = 0x0000000B;
    private const int AutoHideInsetPixels = 2;

    internal enum AutoHideEdge { None, Left, Top, Right, Bottom }
    internal readonly record struct PixelBounds(int Left, int Top, int Right, int Bottom);
    internal readonly record struct MaxPlacement(int PositionX, int PositionY, int Width, int Height);

    public static void Attach(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source) return;
        nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo && lParam != IntPtr.Zero && ApplyWorkAreaBounds(window, hwnd, lParam))
                handled = true;
            return IntPtr.Zero;
        }
        source.AddHook(Hook);
        window.Closed += (_, _) => source.RemoveHook(Hook);
    }

    internal static MaxPlacement ComputeMaxBounds(PixelBounds monitor, PixelBounds workArea, AutoHideEdge autoHideEdge = AutoHideEdge.None)
    {
        var left = workArea.Left;
        var top = workArea.Top;
        var right = workArea.Right;
        var bottom = workArea.Bottom;

        if (workArea == monitor && autoHideEdge != AutoHideEdge.None)
        {
            switch (autoHideEdge)
            {
                case AutoHideEdge.Left: left += AutoHideInsetPixels; break;
                case AutoHideEdge.Top: top += AutoHideInsetPixels; break;
                case AutoHideEdge.Right: right -= AutoHideInsetPixels; break;
                case AutoHideEdge.Bottom: bottom -= AutoHideInsetPixels; break;
            }
        }

        return new(left - monitor.Left, top - monitor.Top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }

    internal static bool TryQueryMinMaxInfo(nint hwnd, out int minW, out int minH, out int maxX, out int maxY, out int maxW, out int maxH)
    {
        minW = minH = maxX = maxY = maxW = maxH = 0;
        if (hwnd == IntPtr.Zero) return false;
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<MinMaxInfo>());
        try
        {
            Marshal.StructureToPtr(new MinMaxInfo(), ptr, false);
            SendMessageW(hwnd, WmGetMinMaxInfo, IntPtr.Zero, ptr);
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(ptr);
            minW = mmi.MinTrackSize.X;
            minH = mmi.MinTrackSize.Y;
            maxX = mmi.MaxPosition.X;
            maxY = mmi.MaxPosition.Y;
            maxW = mmi.MaxSize.X;
            maxH = mmi.MaxSize.Y;
            return true;
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    internal static bool TryReadWindowAndWorkArea(nint hwnd, out PixelBounds windowRect, out PixelBounds workArea, out PixelBounds monitorArea)
    {
        windowRect = workArea = monitorArea = default;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return false;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return false;
        windowRect = new(rect.Left, rect.Top, rect.Right, rect.Bottom);
        workArea = new(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        monitorArea = new(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        return true;
    }

    private static bool ApplyWorkAreaBounds(Window window, nint hwnd, nint lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return false;

        var monitorBounds = new PixelBounds(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        var workBounds = new PixelBounds(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        var autoHide = workBounds == monitorBounds ? DetectAutoHideEdge(info.Monitor) : AutoHideEdge.None;
        var placement = ComputeMaxBounds(monitorBounds, workBounds, autoHide);

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition = new Point { X = placement.PositionX, Y = placement.PositionY };
        mmi.MaxSize = new Point { X = placement.Width, Y = placement.Height };
        mmi.MaxTrackSize = new Point
        {
            X = Math.Max(mmi.MaxTrackSize.X, placement.Width),
            Y = Math.Max(mmi.MaxTrackSize.Y, placement.Height)
        };
        // 因本钩子接管 WM_GETMINMAXINFO（handled=true），需同步将 WPF 的 MinWidth/MinHeight 转为设备像素写入 MinTrackSize。
        var dpi = VisualTreeHelper.GetDpi(window);
        if (window.MinWidth > 0 && !double.IsInfinity(window.MinWidth) && !double.IsNaN(window.MinWidth))
            mmi.MinTrackSize.X = Math.Max(mmi.MinTrackSize.X, (int)Math.Ceiling(window.MinWidth * dpi.DpiScaleX));
        if (window.MinHeight > 0 && !double.IsInfinity(window.MinHeight) && !double.IsNaN(window.MinHeight))
            mmi.MinTrackSize.Y = Math.Max(mmi.MinTrackSize.Y, (int)Math.Ceiling(window.MinHeight * dpi.DpiScaleY));
        Marshal.StructureToPtr(mmi, lParam, true);
        return true;
    }

    private static AutoHideEdge DetectAutoHideEdge(WinRect monitor)
    {
        var data = new AppBarData { Size = Marshal.SizeOf<AppBarData>(), Rect = monitor };
        for (uint edge = 0; edge < 4; edge++)
        {
            data.Edge = edge;
            if (SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != 0)
                return (AutoHideEdge)(edge + 1);
        }
        return AutoHideEdge.None;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public WinRect Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public nint Window;
        public uint CallbackMessage, Edge;
        public WinRect Rect;
        public nint Param;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageW(nint hwnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out WinRect rect);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
}
