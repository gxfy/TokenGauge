namespace TokenGauge.Core;

public static class FullscreenPolicy
{
    public static bool ShouldHideWidget(PixelRect foreground, PixelRect screen, long extendedStyle, bool owned, string windowClass)
    {
        // 截图/选择浮层通常为工具、非激活或有主窗口的弹窗，不代表用户进入全屏应用。
        const long toolWindow = 0x80, noActivate = 0x08000000;
        if (owned || (extendedStyle & (toolWindow | noActivate)) != 0 ||
            windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        return foreground.Left <= screen.Left && foreground.Top <= screen.Top &&
            foreground.Right >= screen.Right && foreground.Bottom >= screen.Bottom;
    }
}
