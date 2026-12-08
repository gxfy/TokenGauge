using System.Collections.Specialized;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class ControllerTests
{
    [Fact]
    public Task QueryFailureKeepsTheSuccessfulQuotaAndItsTimeVisible() => OnSta(controller =>
    {
        var row = controller.Accounts[0];
        var usage = row.Usage!;
        var updated = row.UpdatedText;
        row.SetFailure("示例：连接暂时失败");
        Assert.Same(usage, row.Usage);
        Assert.Equal(updated, row.UpdatedText);
        Assert.Equal("旧数据", row.StateText);
        Assert.Contains(updated, row.StateDetail);
        row.ClearUsage();
        Assert.Equal("尚无成功查询", row.UpdatedText);
    });

    [Fact]
    public Task SelectingAndDeselectingImmediatelyNotifiesBothQuotaArcs() => OnSta(controller =>
    {
        var row = controller.Accounts[0];
        var changes = new List<string?>();
        row.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        row.Selected = false;
        Assert.False(row.ShowFiveHourArc);
        Assert.False(row.ShowSevenDayArc);
        Assert.Contains(nameof(AccountRow.ShowFiveHourArc), changes);
        Assert.Contains(nameof(AccountRow.ShowSevenDayArc), changes);
        changes.Clear(); row.Selected = true;
        Assert.True(row.ShowFiveHourArc);
        Assert.True(row.ShowSevenDayArc);
        Assert.Contains(nameof(AccountRow.ShowFiveHourArc), changes);
        Assert.Contains(nameof(AccountRow.ShowSevenDayArc), changes);
    });

    [Theory]
    [InlineData(null, false)]
    [InlineData(100d, false)]
    [InlineData(99d, true)]
    public Task EmptyOrExhaustedAccountQuotaDoesNotDrawPositiveArc(double? used, bool visible) => OnSta(controller =>
    {
        var row = controller.Accounts[0];
        QuotaWindow? window = used is { } value ? new(value, null) : null;
        row.SetUsage(new(window, window, null, DateTimeOffset.UtcNow));
        Assert.Equal(visible, row.ShowFiveHourArc);
        Assert.Equal(visible, row.ShowSevenDayArc);
        Assert.Equal(visible, row.FiveHourDash[0] > 0);
        Assert.Equal(visible, row.SevenDayDash[0] > 0);
        Assert.Equal(used is null ? "—" : $"{100 - used:0.#}%", row.FiveHourText);
    });

    [Fact]
    public Task HoverRowsKeepAllSelectedAccountsWhenCapacityIsZeroOrStale() => OnSta(controller =>
    {
        var rows = controller.SelectedAccounts.ToArray();
        Assert.Equal(new long[] { 101, 102, 103 }, rows.Select(a => a.Id));
        foreach (var row in rows) row.UpdateInfo(row.Info with { CurrentConcurrency = 0 }, true, true);
        controller.UpdateDisplay();
        Assert.Null(controller.Current);
        Assert.Equal(rows, controller.SelectedAccounts);
        foreach (var row in rows) row.UpdateInfo(row.Info, false, false);
        controller.UpdateDisplay();
        Assert.Equal(rows, controller.SelectedAccounts);
        rows[1].Selected = false;
        Assert.Equal(new long[] { 101, 103 }, controller.SelectedAccounts.Select(a => a.Id));
        rows[1].Selected = true;
        Assert.Equal(new long[] { 101, 103, 102 }, controller.SelectedAccounts.Select(a => a.Id));
    });

    [Fact]
    public Task DataAndAliasChangesDoNotResetTheListOrSelectedRows() => OnSta(controller =>
    {
        var resets = 0;
        ((INotifyCollectionChanged)controller.AccountsView).CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
        var selectedChanges = 0;
        controller.SelectedAccounts.CollectionChanged += (_, _) => selectedChanges++;
        var row = controller.Accounts[0];
        foreach (var alias in new[] { "kaifa", "开发", "开发主", "开发主账号甲" })
        {
            row.Alias = alias;
            row.UpdateInfo(row.Info with { CurrentConcurrency = 3 }, true, true);
            controller.UpdateDisplay();
            row.RefreshCountdown();
        }
        Assert.Equal("开发主账号甲", row.Alias);
        Assert.Equal(0, resets);
        Assert.Equal(0, selectedChanges);
        Assert.Same(row, controller.AccountsView.Cast<AccountRow>().First());
    });

    [Fact]
    public Task EditingDefersFilterChangesUntilTheEditorLosesFocus() => OnSta(controller =>
    {
        var row = controller.Accounts[0];
        row.Alias = "unique-old-alias";
        controller.Search = "unique-old-alias";
        Assert.Single(controller.AccountsView.Cast<AccountRow>());
        controller.BeginAliasEdit();
        row.Alias = "新的中文简称";
        for (var i = 0; i < 20; i++) controller.UpdateDisplay();
        Assert.Same(row, controller.AccountsView.Cast<AccountRow>().Single());
        controller.EndAliasEdit();
        Assert.Empty(controller.AccountsView.Cast<AccountRow>());
    });

    [Fact]
    public Task CapacityFilterOnlyRebuildsWhenMembershipChanges() => OnSta(controller =>
    {
        controller.Filter = "容量非零";
        var resets = 0;
        ((INotifyCollectionChanged)controller.AccountsView).CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Reset) resets++; };
        var row = controller.Accounts[0];
        row.UpdateInfo(row.Info with { CurrentConcurrency = 5 }, true, true); controller.UpdateDisplay();
        Assert.Equal(0, resets);
        row.UpdateInfo(row.Info with { CurrentConcurrency = 0 }, true, true); controller.UpdateDisplay();
        Assert.Equal(1, resets);
        Assert.DoesNotContain(row, controller.AccountsView.Cast<AccountRow>());
    });

    [Theory]
    [InlineData(5.2)]
    [InlineData(2.8)]
    [InlineData(1.45)]
    public void IdlePulseTraceSweepsStrictlyFrontToTailWithoutWrapAround(double strokeThickness)
    {
        var (dash, gap, fromOffset, toOffset) = MotionEffects.ComputePulseDash(strokeThickness);
        var period = dash + gap;
        var pathUnits = MotionEffects.PulsePathLengthDip / strokeThickness;

        Assert.True(fromOffset > toOffset && toOffset > 0);

        bool IsLit(double sUnits, double offset)
        {
            var u = (sUnits + offset) % period;
            if (u < 0) u += period;
            return u < dash;
        }

        // 起点和终点都不应在路径 [0, pathUnits] 上出现任何光点
        for (var i = 0; i <= 100; i++)
        {
            var s = pathUnits * i / 100.0;
            Assert.False(IsLit(s, fromOffset));
            Assert.False(IsLit(s, toOffset));
        }

        // 刚进入路径时只从前端出现，绝不从尾端出现
        var justEntered = period + dash - 0.5 / strokeThickness;
        Assert.True(IsLit(0, justEntered));
        Assert.False(IsLit(pathUnits, justEntered));

        // 整个单向扫过过程只允许存在至多一段连续光迹，且中点单调向右推进
        double prevCenter = -1;
        for (var step = 1; step < 100; step++)
        {
            var offset = fromOffset + (toOffset - fromOffset) * (step / 100.0);
            var runs = 0;
            var inRun = false;
            var firstLit = -1.0;
            var lastLit = -1.0;
            for (var i = 0; i <= 200; i++)
            {
                var s = pathUnits * i / 200.0;
                var lit = IsLit(s, offset);
                if (lit && !inRun) { runs++; inRun = true; firstLit = s; }
                else if (!lit && inRun) { inRun = false; }
                if (lit) lastLit = s;
            }
            Assert.True(runs <= 1, $"Expected at most one lit segment at step={step}, found {runs}");
            if (runs == 1)
            {
                var center = (firstLit + lastLit) / 2.0;
                Assert.True(center >= prevCenter - 1e-6);
                prevCenter = center;
            }
        }
    }

    [Fact]
    public void WindowMaximizeBoundsRespectsWorkAreaAcrossMonitorsAndAutoHide()
    {
        // 主屏底部 48px 任务栏
        var primary = WindowMaximizeBounds.ComputeMaxBounds(
            new(0, 0, 1920, 1080),
            new(0, 0, 1920, 1032));
        Assert.Equal(new WindowMaximizeBounds.MaxPlacement(0, 0, 1920, 1032), primary);

        // 左侧负坐标副屏 + 顶部任务栏
        var secondary = WindowMaximizeBounds.ComputeMaxBounds(
            new(-1920, 0, 0, 1080),
            new(-1920, 48, 0, 1080));
        Assert.Equal(new WindowMaximizeBounds.MaxPlacement(0, 48, 1920, 1032), secondary);

        // 自动隐藏任务栏（rcWork == rcMonitor）：底部留出 2px 唤出触发边
        var autoHideBottom = WindowMaximizeBounds.ComputeMaxBounds(
            new(0, 0, 1920, 1080),
            new(0, 0, 1920, 1080),
            WindowMaximizeBounds.AutoHideEdge.Bottom);
        Assert.Equal(new WindowMaximizeBounds.MaxPlacement(0, 0, 1920, 1078), autoHideBottom);

        // 自动隐藏任务栏在左侧：左缘内缩 2px
        var autoHideLeft = WindowMaximizeBounds.ComputeMaxBounds(
            new(0, 0, 1920, 1080),
            new(0, 0, 1920, 1080),
            WindowMaximizeBounds.AutoHideEdge.Left);
        Assert.Equal(new WindowMaximizeBounds.MaxPlacement(2, 0, 1918, 1080), autoHideLeft);
    }

    [Fact]
    public Task BorderlessWindowMaximizesWithinMonitorWorkAreaWithoutCoveringTaskbar()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var win = new System.Windows.Window
            {
                WindowStyle = System.Windows.WindowStyle.None,
                ResizeMode = System.Windows.ResizeMode.CanResize,
                Width = 800,
                Height = 600,
                MinWidth = 400,
                MinHeight = 300,
                ShowInTaskbar = false,
                ShowActivated = false,
                Opacity = 0
            };
            System.Windows.Shell.WindowChrome.SetWindowChrome(win, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 38,
                ResizeBorderThickness = new System.Windows.Thickness(6),
                CornerRadius = new System.Windows.CornerRadius(0),
                GlassFrameThickness = new System.Windows.Thickness(-1),
                UseAeroCaptionButtons = false
            });
            win.SourceInitialized += (_, _) => WindowMaximizeBounds.Attach(win);
            try
            {
                win.Show();
                var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                Assert.True(WindowMaximizeBounds.TryQueryMinMaxInfo(hwnd, out var minW, out var minH, out var maxX, out var maxY, out var maxW, out var maxH));
                Assert.True(minW >= 400 && minH >= 300, $"MinTrackSize not preserved: {minW}x{minH}");
                Assert.True(maxW > 0 && maxH > 0, $"MaxSize invalid: ({maxX},{maxY}) {maxW}x{maxH}");

                win.WindowState = System.Windows.WindowState.Maximized;
                win.UpdateLayout();
                Assert.True(WindowMaximizeBounds.TryReadWindowAndWorkArea(hwnd, out var winRect, out var workRect, out var monRect));
                Assert.True(winRect.Left >= workRect.Left, $"winRect={winRect}, workRect={workRect}, monRect={monRect}");
                Assert.True(winRect.Top >= workRect.Top, $"winRect={winRect}, workRect={workRect}, monRect={monRect}");
                Assert.True(winRect.Right <= workRect.Right, $"winRect={winRect}, workRect={workRect}, monRect={monRect}");
                Assert.True(winRect.Bottom <= workRect.Bottom, $"winRect={winRect}, workRect={workRect}, monRect={monRect}");
                var widthInset = workRect.Right - workRect.Left - (winRect.Right - winRect.Left);
                var heightInset = workRect.Bottom - workRect.Top - (winRect.Bottom - winRect.Top);
                Assert.Contains(widthInset + heightInset, new[] { 0, 2 });
                Assert.True(widthInset + heightInset == 0 || workRect == monRect);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { win.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static Task OnSta(Action<MonitorController> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "TokenGauge-controller-test-" + Guid.NewGuid().ToString("N"));
            try { using var controller = new MonitorController(true, directory); action(controller); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task;
    }
}
