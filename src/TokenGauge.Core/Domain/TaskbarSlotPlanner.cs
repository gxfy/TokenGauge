namespace TokenGauge.Core;

public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

public static class TaskbarSlotPlanner
{
    public static PixelRect? Find(PixelRect taskbar, PixelRect tray, IReadOnlyList<PixelRect> buttons,
        int desiredWidth, int minimumWidth, int height, int gap)
    {
        if (taskbar.Width <= taskbar.Height || minimumWidth <= 0 || height <= 0 || buttons.Count == 0) return null;
        var end = Math.Min(taskbar.Right, tray.Left) - gap;
        var start = taskbar.Left + gap;
        if (end - start < minimumWidth) return null;
        var occupied = buttons.Where(r => r.Width > 0 && r.Height > 0 && r.Top < taskbar.Bottom && r.Bottom > taskbar.Top && r.Right > start && r.Left < end)
            .OrderBy(r => r.Left).ToArray();
        var cursor = start;
        var gaps = new List<(int Left, int Right)>();
        foreach (var button in occupied)
        {
            var left = Math.Max(start, button.Left - gap);
            if (left > cursor) gaps.Add((cursor, left));
            cursor = Math.Max(cursor, Math.Min(end, button.Right + gap));
        }
        if (cursor < end) gaps.Add((cursor, end));
        // 固定选择托盘前最后一段空位，不绕回应用按钮之间。
        var last = gaps.LastOrDefault();
        if (last.Right != end || last.Right - last.Left < minimumWidth) return null;
        var width = Math.Min(desiredWidth, last.Right - last.Left);
        return new(last.Right - width, taskbar.Top + (taskbar.Height - height) / 2, width, height);
    }
}
