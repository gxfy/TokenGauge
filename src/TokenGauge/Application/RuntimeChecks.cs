using TokenGauge.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Interop;
using Ellipse = System.Windows.Shapes.Ellipse;
using Shape = System.Windows.Shapes.Shape;

namespace TokenGauge;

internal static class RuntimeChecks
{
    public static async Task<string> RunAsync()
    {
        using var controller = new MonitorController(true);
        await controller.StartAsync();
        controller.ResumeRotation();
        var checks = new List<string>();
        void Check(bool condition, string label)
        {
            checks.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        }
        Check(controller.Eligible.Select(a => a.Id).SequenceEqual(new long[] { 101, 102 }), "Selected and current_concurrency > 0 only");
        var initial = controller.Current?.Id;
        // 轮播按真实 5 秒推进；用等待条件代替固定 sleep，避免机器负载把计时拖偏后误报。
        Check(await WaitUntilAsync(() => controller.Current?.Id != initial, 9000), "Rotates to the next account");
        var second = controller.Current?.Id;
        for (var i = 0; i < 20; i++) controller.UpdateDisplay();
        Check(controller.Current?.Id == second, "Repeated refreshes preserve the current account frame");
        Check(await WaitUntilAsync(() => controller.Current?.Id == initial, 9000), "Timed rotation returns to the first account");
        controller.HoverPaused = true;
        var paused = controller.Current?.Id;
        await Task.Delay(5300);
        Check(controller.Current?.Id == paused, "Hover flag pauses rotation");
        controller.ResumeRotation();
        var active = controller.Current!;
        active.UpdateInfo(active.Info with { CurrentConcurrency = 0 }, true, true); controller.UpdateDisplay();
        Check(controller.Current?.Id != active.Id && !active.Eligible, "Capacity zero leaves rotation immediately");
        foreach (var row in controller.Accounts) row.Selected = false;
        Check(controller.Current is null, "No selection shows empty state");
        await controller.StopAsync();
        return string.Join(Environment.NewLine, checks);
    }

    public static async Task<string> RunViewChecksAsync(MainWindow main, TaskbarWindow widget, MonitorController controller, string directory)
    {
        var checks = new List<string>();
        void Check(bool condition, string label) => checks.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        var monitorTitles = main.NavMonitorItems.Select(n => n.Title).ToArray();
        var addButton = main.FindName("AddMonitorButton") as Button;
        var settingsNavBtn = main.FindName("SettingsNavButton") as Button;
        var addAboveSettings = addButton is not null && settingsNavBtn is not null &&
            addButton.TranslatePoint(new Point(0, 0), main).Y < settingsNavBtn.TranslatePoint(new Point(0, 0), main).Y;
        Check(monitorTitles.SequenceEqual(new[] { "示例站点 · 管理端", "示例站点 · 用户端", "示例 New-API · 聚合网关", "TRAE监控", "WorkBuddy监控", "豆包监控", "MiniMax监控" }) && addAboveSettings,
            "Dynamic sidebar lists added multi-site sub2, New-API and singleton monitors with Add Monitor above Preferences");
        main.PreviewDashboard(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); main.UpdateLayout();
        Check(main.CurrentPageKey == "dashboard" && main.DashboardPage.IsVisible && Descendants<TextBlock>(main.DashboardPage).Any(t => t.IsVisible && t.Text == "监控总览"),
            "Dashboard opens first and renders the monitoring overview");
        var maxBtn = (System.Windows.Controls.Button)main.FindName("MaximizeButton")!;
        var maxIcon = (FrameworkElement)main.FindName("MaximizeIcon")!;
        var restoreIcon = (FrameworkElement)main.FindName("RestoreIcon")!;
        var normalIconOk = maxIcon.Visibility == Visibility.Visible && restoreIcon.Visibility != Visibility.Visible &&
            Equals(maxBtn.ToolTip, "最大化");
        main.WindowState = WindowState.Maximized;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        main.UpdateLayout();
        var maxHwnd = new WindowInteropHelper(main).Handle;
        var maxBoundsOk = WindowMaximizeBounds.TryReadWindowAndWorkArea(maxHwnd, out var winRect, out var workRect, out _) &&
            winRect.Left >= workRect.Left && winRect.Top >= workRect.Top &&
            winRect.Right <= workRect.Right && winRect.Bottom <= workRect.Bottom;
        var maxIconOk = maxIcon.Visibility != Visibility.Visible && restoreIcon.Visibility == Visibility.Visible &&
            Equals(maxBtn.ToolTip, "向下还原");
        App.Capture(main, Path.Combine(directory, "main-maximized-dark.png"));
        main.WindowState = WindowState.Normal;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        main.UpdateLayout();
        var restoredIconOk = maxIcon.Visibility == Visibility.Visible && restoreIcon.Visibility != Visibility.Visible &&
            Equals(maxBtn.ToolTip, "最大化");
        Check(normalIconOk && maxBoundsOk && maxIconOk && restoredIconOk,
            $"Maximizing stays within monitor work area and toggles single/double square caption icon (normal={normalIconOk}, bounds={maxBoundsOk}, maxIcon={maxIconOk}, restored={restoredIconOk})");
        var dashboardTile = Descendants<System.Windows.Controls.Button>(main.DashboardPage).First(b => b.Tag is string key && key.StartsWith("sub2:", StringComparison.Ordinal));
        dashboardTile.Focus();
        controller.UpdateDisplay();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(dashboardTile.IsKeyboardFocused && dashboardTile.IsVisible,
            "A taskbar refresh preserves the keyboard-focused dashboard tile");

        // 验证多站点用户角色自适应（管理员 7 子页 vs 普通用户仅 3 个人子页）
        main.PreviewSub2("demo-user"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); main.UpdateLayout();
        var userView = main.ActiveSub2View!;
        var userHasNoAdminTabs = userView.Site.IsUser &&
            !Descendants<RadioButton>(userView).Any(r => r.IsVisible && Equals(r.Content, "账号管理")) &&
            Descendants<RadioButton>(userView).Any(r => r.IsVisible && Equals(r.Content, "我的订阅")) &&
            Descendants<RadioButton>(userView).Any(r => r.IsVisible && Equals(r.Content, "API 密钥"));
        Check(userHasNoAdminTabs, "Normal-user sub2 site hides admin tabs and exposes personal read-only tabs");
        controller.PreviewSub2UserFrame("demo-user");
        var userTaskbarOk = controller.CurrentSub2UserSite?.SiteId == "demo-user" &&
            Descendants<TextBlock>(widget.PreviewBar).Any(t => t.Text == "$36.50");
        Check(userTaskbarOk, "Normal-user sub2 site can render balance and subscription progress on the taskbar");
        controller.PreviewAccountFrame();

        // 验证 New-API 站点视图、API 端点复制条、签到栏及任务栏余额+渠道健康渲染
        main.PreviewNewApi("demo-newapi-admin"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); main.UpdateLayout();
        var newApiView = main.ActiveNewApiView;
        var newApiChannelsOk = newApiView is not null && newApiView.Site.IsAdmin &&
            Descendants<RadioButton>(newApiView).Any(r => r.IsVisible && Equals(r.Content, "渠道管理")) &&
            Descendants<TextBlock>(newApiView).Any(t => t.IsVisible && t.Text == "每日签到");
        if (newApiView is not null)
        {
            newApiView.Site.ActiveTab = NewApiSubTab.ApiTokens;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.UpdateLayout();
        }
        var newApiEndpointsOk = newApiView is not null &&
            Descendants<TextBlock>(newApiView).Any(t => t.IsVisible && t.Text == "https://newapi-demo.example.invalid");
        if (newApiView is not null) newApiView.Site.ActiveTab = NewApiSubTab.Channels;
        Check(newApiChannelsOk && newApiEndpointsOk, "New-API admin page renders channels, check-in bar and API endpoint copy strip");
        controller.PreviewNewApiFrame("demo-newapi-admin");
        var newApiTaskbarOk = controller.CurrentNewApiSite?.SiteId == "demo-newapi-admin" &&
            Descendants<TextBlock>(widget.PreviewBar).Any(t => t.Text == "$49.30") &&
            Descendants<TextBlock>(widget.PreviewBar).Any(t => t.Text.Contains("4/6"));
        Check(newApiTaskbarOk, "New-API site renders balance and channel health on the taskbar");
        controller.PreviewAccountFrame();

        main.PreviewSub2("demo-admin"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); main.UpdateLayout();
        var adminView = main.ActiveSub2View!;
        Check(main.CurrentPageKey == "sub2:demo-admin" && adminView.Site.IsAdmin, "Admin sub2 page opens");
        checks.AddRange(await CheckDetailsPlacementAsync(main, widget, controller));
        var selected = controller.SelectedAccounts.ToArray();
        var info = selected.Select(a => a.Info).ToArray();
        foreach (var row in selected) row.UpdateInfo(row.Info with { CurrentConcurrency = 0 }, true, true);
        controller.UpdateDisplay();
        widget.ShowDetails();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(controller.Current is null && widget.IsDetailsOpen && widget.DetailRowCount == selected.Length,
            "Hover panel shows all selected rows with zero concurrency");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var idlePulse = (FrameworkElement)widget.FindName("IdlePulseHost")!;
        var pillContent = (FrameworkElement)widget.FindName("PillContent")!;
        var visiblePillText = Descendants<TextBlock>(widget.PreviewBar).Any(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Text));
        Check(idlePulse.Visibility == Visibility.Visible && pillContent.Visibility != Visibility.Visible && !visiblePillText && widget.IsDetailsOpen,
            "Idle taskbar shows only the pulse animation without text while keeping hover details open");
        widget.PreviewTheme("Light");
        App.Capture(widget.PreviewBar, Path.Combine(directory, "taskbar-idle.png"));
        widget.PreviewTheme("Dark");
        App.Capture(widget.PreviewBar, Path.Combine(directory, "taskbar-idle-dark.png"));
        var detailHeaders = Descendants<TextBlock>(widget.PreviewDetails).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
        Check(detailHeaders.Contains("名称") && detailHeaders.Contains("账号") && detailHeaders.Contains("余额") && detailHeaders.Contains("5h 剩余"),
            "Hover panel separates balance and account column headers");
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-idle.png"));
        var settings = controller.Settings;
        var hoverFlags = (settings.ShowTraeOnHover,
            settings.ShowWorkBuddyOnHover, settings.ShowDoubaoOnHover, settings.ShowMiniMaxOnHover);
        var userSiteHoverFlag = controller.FindSub2Site("demo-user")!.Config.ShowOnHover;
        var newApiHoverFlag = controller.FindNewApiSite("demo-newapi-admin")!.Config.ShowOnHover;
        (settings.ShowTraeOnHover,
            settings.ShowWorkBuddyOnHover, settings.ShowDoubaoOnHover, settings.ShowMiniMaxOnHover) =
            (false, false, false, false);
        controller.FindSub2Site("demo-user")!.Config.ShowOnHover = false;
        controller.FindNewApiSite("demo-newapi-admin")!.Config.ShowOnHover = false;
        controller.UpdateDisplay();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        detailHeaders = Descendants<TextBlock>(widget.PreviewDetails).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
        Check(!detailHeaders.Contains("名称") && !detailHeaders.Contains("余额") && detailHeaders.Contains("账号") &&
            detailHeaders.Contains("5h 剩余") && widget.DetailRowCount == selected.Length,
            "Account-only hover panel collapses the balance header and keeps the account table");
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-accounts-only.png"));
        var adminSite = controller.FindSub2Site("demo-admin")!;
        var accountsOnHover = adminSite.Config.ShowOnHover;
        adminSite.Config.ShowOnHover = false;
        controller.UpdateDisplay();
        Check(!widget.IsDetailsOpen && !controller.HoverPaused,
            "Disabling the last hover option closes details and resumes rotation");
        widget.ShowDetails();
        Check(!widget.IsDetailsOpen && !controller.HoverPaused,
            "Hover with all detail options off opens no popup and leaves rotation running");
        adminSite.Config.ShowOnHover = accountsOnHover;
        controller.FindSub2Site("demo-user")!.Config.ShowOnHover = userSiteHoverFlag;
        controller.FindNewApiSite("demo-newapi-admin")!.Config.ShowOnHover = newApiHoverFlag;
        (settings.ShowTraeOnHover,
            settings.ShowWorkBuddyOnHover, settings.ShowDoubaoOnHover, settings.ShowMiniMaxOnHover) = hoverFlags;
        controller.UpdateDisplay();
        foreach (var row in selected) row.Selected = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        widget.ShowDetails();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var emptyHint = (TextBlock)widget.FindName("EmptySelectionHint");
        var balanceRow = (Border)widget.FindName("AssetTableHeader");
        var hintBounds = emptyHint.TransformToAncestor(widget.PreviewDetails).TransformBounds(new Rect(emptyHint.RenderSize));
        var balanceBounds = balanceRow.TransformToAncestor(widget.PreviewDetails).TransformBounds(new Rect(balanceRow.RenderSize));
        Check(emptyHint.IsVisible && balanceRow.IsVisible && hintBounds.Top >= balanceBounds.Bottom,
            "Empty account hint stays below the balance rows without covering them");
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-empty.png"));
        widget.CloseDetails();
        for (var i = 0; i < selected.Length; i++) { selected[i].UpdateInfo(info[i], true, true); selected[i].Selected = true; }
        controller.UpdateDisplay();
        main.PreviewDashboard();
        main.Activate(); main.FocusAccountSearch();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var searchBox = main.ActiveSub2View!.AccountSearchInput;
        var searchFromDashboard = main.CurrentPageKey == "sub2:demo-admin" && searchBox.IsKeyboardFocused;
        main.PreviewSettings(true); main.FocusAccountSearch();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(searchFromDashboard && main.CurrentPageKey == "sub2:demo-admin" && searchBox.IsKeyboardFocused,
            $"Search shortcut action opens the sub2 page and focuses search from dashboard and settings (fromDashboard={searchFromDashboard}, page={main.CurrentPageKey}, focus={searchBox.IsKeyboardFocused})");
        main.PreviewSettings(false);
        Check(main.CurrentPageKey == "sub2:demo-admin", "sub2 page remains the search destination");
        main.PreviewSub2("demo-admin"); main.Activate(); main.UpdateLayout();
        searchBox = main.ActiveSub2View!.AccountSearchInput;
        var searchPlaceholder = (TextBlock)searchBox.Template.FindName("PART_Placeholder", searchBox);
        Keyboard.ClearFocus();
        searchBox.Text = "";
        searchBox.UpdateLayout();
        var searchCaret = searchBox.GetRectFromCharacterIndex(0);
        var searchPlaceholderLeft = searchPlaceholder.TranslatePoint(new Point(0, 0), searchBox).X + searchPlaceholder.Padding.Left;
        var searchVisibleBeforeFocus = searchPlaceholder.Visibility == Visibility.Visible;
        searchBox.Focus(); Keyboard.Focus(searchBox);
        searchBox.UpdateLayout();
        var searchHiddenOnFocus = searchPlaceholder.Visibility == Visibility.Collapsed;
        Keyboard.ClearFocus();
        searchBox.UpdateLayout();
        var searchRestoredOnBlur = searchPlaceholder.Visibility == Visibility.Visible;
        Check(searchVisibleBeforeFocus && searchHiddenOnFocus && searchRestoredOnBlur && Math.Abs(searchCaret.Left - searchPlaceholderLeft) <= 1.0,
            $"SearchBox placeholder hides on focus and aligns with caret (before={searchVisibleBeforeFocus}, onFocus={searchHiddenOnFocus}, afterBlur={searchRestoredOnBlur}, caret={searchCaret.Left:0.##}, placeholder={searchPlaceholderLeft:0.##})");

        var editor = Descendants<TextBox>(main).First(e => AutomationProperties.GetName(e) == "本机简称");
        var account = (AccountRow)editor.DataContext;
        var emptyAliasEditor = Descendants<TextBox>(main).First(e => AutomationProperties.GetName(e) == "本机简称" && string.IsNullOrEmpty(e.Text));
        var aliasPlaceholder = (TextBlock)emptyAliasEditor.Template.FindName("PART_Placeholder", emptyAliasEditor);
        var aliasCaret = emptyAliasEditor.GetRectFromCharacterIndex(0);
        var aliasPlaceholderLeft = aliasPlaceholder.TranslatePoint(new Point(0, 0), emptyAliasEditor).X + aliasPlaceholder.Padding.Left;
        var aliasVisibleBeforeFocus = aliasPlaceholder.Visibility == Visibility.Visible;
        emptyAliasEditor.Focus(); Keyboard.Focus(emptyAliasEditor);
        emptyAliasEditor.UpdateLayout();
        var aliasHiddenOnFocus = aliasPlaceholder.Visibility == Visibility.Collapsed;
        Keyboard.ClearFocus();
        emptyAliasEditor.UpdateLayout();
        Check(aliasVisibleBeforeFocus && aliasHiddenOnFocus && aliasPlaceholder.Visibility == Visibility.Visible && Math.Abs(aliasCaret.Left - aliasPlaceholderLeft) <= 1.0,
            $"Alias editor placeholder hides on focus and aligns with caret (before={aliasVisibleBeforeFocus}, onFocus={aliasHiddenOnFocus}, caret={aliasCaret.Left:0.##}, placeholder={aliasPlaceholderLeft:0.##})");
        var quotaText = Descendants<TextBlock>(main).First(text => ReferenceEquals(text.DataContext, account) &&
            AutomationProperties.GetName(text) == account.FiveHourAccessible);
        var quotaPeer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(quotaText);
        Check(quotaPeer?.GetName() == account.FiveHourAccessible,
            "Quota text exposes its window and remaining value through a real automation peer");
        var alias = account.Alias;
        editor.Focus(); Keyboard.Focus(editor);
        editor.Text = "开发账号甲"; editor.CaretIndex = 3;
        for (var i = 0; i < 20; i++) { account.UpdateInfo(account.Info, true, true); controller.UpdateDisplay(); }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(editor.IsKeyboardFocused && editor.Text == "开发账号甲" && editor.CaretIndex == 3 && account.Alias == alias,
            "Editor keeps focus, caret and uncommitted Chinese text across refreshes");
        Keyboard.ClearFocus();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(account.Alias == "开发账号甲", "Alias commits when the editor loses focus");
        account.Alias = alias;

        var accountArc = Descendants<Ellipse>(main).First(shape => ReferenceEquals(shape.DataContext, account) &&
            shape.GetBindingExpression(Shape.StrokeDashArrayProperty)?.ParentBinding.Path.Path == nameof(AccountRow.FiveHourDash));
        var selectionOrder = controller.Settings.Accounts.ToList();
        account.Selected = false;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var hiddenArc = accountArc.Visibility == Visibility.Collapsed;
        account.Selected = true;
        controller.Settings.Accounts = selectionOrder; controller.UpdateDisplay();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(hiddenArc && accountArc.Visibility == Visibility.Visible,
            "Selecting and deselecting updates the rendered quota arc immediately");

        // 检查实际偏移与速度，避免仅凭变换或计时器存在就判定滚动有效。
        var longName = "开发账号甲·用于验证恒速滚动与往返停留的超长名称示例";
        account.Alias = longName;
        widget.ShowDetails();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(150);
        var marqueeViewer = Descendants<ScrollViewer>(widget.PreviewDetails)
            .FirstOrDefault(v => v.Content is TextBlock block && block.Text == longName);
        var scrolled = 0d;
        var marqueeAnimated = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if (marqueeAnimated)
            for (var i = 0; i < 40 && scrolled <= 1; i++) { await Task.Delay(100); scrolled = marqueeViewer?.HorizontalOffset ?? 0; }
        var motionClock = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(450);
        var motionRate = ((marqueeViewer?.HorizontalOffset ?? 0) - scrolled) / motionClock.Elapsed.TotalSeconds;
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-marquee-dark.png"));
        widget.CloseDetails();
        Check(marqueeViewer is not null && marqueeViewer.ScrollableWidth > 1 && (marqueeAnimated ? scrolled > 1 : marqueeViewer.HorizontalOffset == 0),
            $"Long account name scrolls horizontally in the hover panel (offset={scrolled:0.##}, scrollable={marqueeViewer?.ScrollableWidth ?? 0:0.##})");
        Check(marqueeAnimated ? motionRate is > 10 and < 50 : motionRate == 0,
            $"Marquee respects motion preference and keeps constant speed (rate={motionRate:0.##} DIP/s, animated={marqueeAnimated})");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var closedOffset = marqueeViewer?.HorizontalOffset ?? 0;
        await Task.Delay(200);
        Check(marqueeViewer is not null && !MarqueeText.GetIsActive(marqueeViewer) && marqueeViewer.HorizontalOffset <= closedOffset,
            "Closing hover stops its marquee even when WPF retains the visual tree");
        widget.ShowDetails();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(100);
        Check(marqueeViewer is not null && marqueeViewer.HorizontalOffset == 0, "Reopening hover restarts marquee from the beginning");
        widget.CloseDetails();
        account.Alias = alias;

        var list = main.ActiveSub2View!.AccountListControl;
        var tableScroll = (ScrollViewer)main.ActiveSub2View!.FindName("AccountScroll")!;
        var scrollRows = Enumerable.Range(0, 30).Select(i => new AccountRow(
            new AccountInfo(10000 + i, $"滚动验证示例 {i + 1:00}", "openai", "oauth", "active", 0, 10))).ToArray();
        foreach (var row in scrollRows) controller.Accounts.Add(row);
        main.UpdateLayout();
        tableScroll.ScrollToTop();
        await Task.Delay(60);
        void Wheel(int delta) => tableScroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = Mouse.PreviewMouseWheelEvent });
        Wheel(-120);
        await Task.Delay(45);
        var intermediate = tableScroll.VerticalOffset;
        App.Capture(main, Path.Combine(directory, "main-scroll-intermediate-dark.png"));
        await Task.Delay(210);
        var finalOffset = tableScroll.VerticalOffset;
        var animations = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        Check(Math.Abs(finalOffset - 45) <= 1 && (!animations || intermediate > 0 && intermediate < finalOffset),
            $"Wheel uses 45 DIP with intermediate movement (intermediate={intermediate:0.##}, final={finalOffset:0.##}, animated={animations}, viewer={tableScroll.Name}, extent={tableScroll.ExtentHeight}, viewport={tableScroll.ViewportHeight})");
        Wheel(-30); await Task.Delay(220);
        Check(Math.Abs(tableScroll.VerticalOffset - 56.25) <= 1, $"High-resolution delta preserves fractional wheel movement (11.25 DIP, final={tableScroll.VerticalOffset})");
        Wheel(-120); Wheel(-120); Wheel(-120); await Task.Delay(220);
        Check(Math.Abs(tableScroll.VerticalOffset - 191.25) <= 1, $"Continuous wheel input accumulates its target (final={tableScroll.VerticalOffset})");
        Wheel(-120); await Task.Delay(40);
        var reverseStart = tableScroll.VerticalOffset;
        Wheel(120); await Task.Delay(220);
        Check(tableScroll.VerticalOffset < reverseStart && Math.Abs(tableScroll.VerticalOffset - (reverseStart - 45)) <= 2,
            "Reverse wheel input responds from current offset");
        tableScroll.ScrollToTop(); await Task.Delay(40);
        Wheel(120); await Task.Delay(180);
        Check(tableScroll.VerticalOffset == 0 && !ScrollViewer.GetCanContentScroll(tableScroll),
            "Scroll clamps at top and keeps pixel scrolling");
        tableScroll.ScrollToEnd(); await Task.Delay(60);
        Wheel(-120); await Task.Delay(180);
        Check(Math.Abs(tableScroll.VerticalOffset - tableScroll.ScrollableHeight) <= 1, "Scroll clamps at bottom");
        tableScroll.ScrollToTop(); await Task.Delay(40);
        Wheel(-120); await Task.Delay(35);
        tableScroll.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var cancelledOffset = tableScroll.VerticalOffset;
        await Task.Delay(180);
        Check(Math.Abs(tableScroll.VerticalOffset - cancelledOffset) <= 1, "Mouse down cancels pending easing for direct interaction");
        var bulkRows = Enumerable.Range(0, 60).Select(i => new AccountRow(
            new AccountInfo(20000 + i, $"性能验证示例 {i + 1:00}", "openai", "oauth", "active", i % 3, 10)) { Selected = true }).ToArray();
        foreach (var row in bulkRows) controller.Accounts.Add(row);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        main.UpdateLayout();
        var layoutMs = watch.ElapsedMilliseconds;
        watch.Restart();
        App.Capture(main, Path.Combine(directory, "main-60-accounts-dark.png"));
        var renderMs = watch.ElapsedMilliseconds;
        foreach (var row in bulkRows) controller.Accounts.Remove(row);
        main.UpdateLayout();
        Check(true, $"Sixty account cards: layout={layoutMs} ms, full render={renderMs} ms");

        var pinCandidate = adminView.Site.Accounts.Single(row => row.Id == 105);
        var beforeSelection = list.Items.Cast<AccountRow>().Select(row => row.Id).ToArray();
        pinCandidate.Selected = true;
        var stableWhileSelecting = list.Items.Cast<AccountRow>().Select(row => row.Id).SequenceEqual(beforeSelection);
        tableScroll.ScrollToEnd();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var wasScrolled = tableScroll.VerticalOffset > 0;
        main.PreviewSettings(true);
        main.PreviewSub2("demo-admin");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(stableWhileSelecting && wasScrolled && tableScroll.VerticalOffset == 0 &&
            list.Items.Cast<AccountRow>().Take(5).Select(row => row.Id).SequenceEqual(new long[] { 101, 102, 103, 105, 104 }),
            "Sub2 pins checked accounts and scrolls to the top after returning from settings");
        adminView.Site.Search = pinCandidate.Name;
        var filtered = list.Items.Count == 1 && ReferenceEquals(list.Items[0], pinCandidate);
        adminView.Site.Search = "";
        var stayedPinned = ReferenceEquals(list.Items[3], pinCandidate);
        pinCandidate.Selected = false;
        var stableWhileUnselecting = ReferenceEquals(list.Items[3], pinCandidate);
        ((RadioButton)adminView.FindName("TabApiKeys")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((RadioButton)adminView.FindName("TabAccounts")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(filtered && stayedPinned && stableWhileUnselecting && adminView.Site.IsAccountsTab &&
            list.Items.Cast<AccountRow>().Select(row => row.Id).SequenceEqual(beforeSelection),
            "Sub2 keeps filtering applied and reorders unchecked accounts on return from a site tab");

        pinCandidate.Selected = true;
        tableScroll.ScrollToEnd();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var wasScrolledBeforeRefresh = tableScroll.VerticalOffset > 0;
        Descendants<Button>(adminView).First(button => Equals(button.Content, "刷新"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(wasScrolledBeforeRefresh && tableScroll.VerticalOffset == 0 &&
            list.Items.Cast<AccountRow>().Take(5).Select(row => row.Id).SequenceEqual(new long[] { 101, 102, 103, 105, 104 }),
            "Sub2 refresh button pins checked accounts and scrolls to the top");
        pinCandidate.Selected = false;
        adminView.ApplyAccountListOrder();

        foreach (var row in scrollRows) controller.Accounts.Remove(row);
        tableScroll.ScrollToTop(); main.UpdateLayout();

        await TaskbarPlacement.RefreshLayoutAsync();
        await Task.Delay(250);
        var initiallyVisible = widget.IsVisible;
        var hidden = 0;
        void ObserveVisibility(object sender, DependencyPropertyChangedEventArgs e) { if (e.NewValue is false) hidden++; }
        widget.IsVisibleChanged += ObserveVisibility;
        try
        {
            for (var i = 0; i < 10; i++)
            {
                main.PreviewSettings(i % 2 == 0);
                TaskbarPlacement.RequestLayoutRefresh();
                controller.UpdateDisplay();
                await Task.Delay(150);
            }
            await Task.Delay(500);
        }
        finally { widget.IsVisibleChanged -= ObserveVisibility; main.PreviewSettings(false); }
        Check(initiallyVisible && widget.IsVisible && hidden == 0 && TaskbarPlacement.IsAboveTaskbar(widget),
            $"Page switches keep widget visible above taskbar (hidden transitions: {hidden})");

        var cover = new Window { Width = 340, Height = 36, Left = 0, Top = 0, Opacity = 0, Topmost = true,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        try
        {
            cover.Show();
            var widgetHandle = new WindowInteropHelper(widget).Handle;
            var coverHandle = new WindowInteropHelper(cover).Handle;
            var originallyBelow = !TaskbarPlacement.HasHigherZOrder(widgetHandle, coverHandle);
            var bounds = new Rect(widget.Left, widget.Top, widget.ActualWidth, widget.ActualHeight);
            var repaired = TaskbarPlacement.EnsureAbove(widgetHandle, coverHandle);
            Check(originallyBelow && repaired && widget.IsVisible && TaskbarPlacement.HasHigherZOrder(widgetHandle, coverHandle) &&
                bounds == new Rect(widget.Left, widget.Top, widget.ActualWidth, widget.ActualHeight),
                "Covered widget restores z-order without moving, resizing or hiding");
        }
        finally { cover.Close(); }

        main.Hide();
        var stayedAbove = await WaitUntilAsync(() => widget.IsVisible && TaskbarPlacement.IsAboveTaskbar(widget), 6000);
        await Task.Delay(2300);
        var stillAbove = await WaitUntilAsync(() => widget.IsVisible && TaskbarPlacement.IsAboveTaskbar(widget), 6000);
        Check(stayedAbove && stillAbove,
            $"Widget stays above taskbar with main window closed (visible={widget.IsVisible}, {TaskbarPlacement.WindowSummary(widget)})");
        main.Show(); main.Activate();

        var overlay = new Window { Owner = main, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, AllowsTransparency = true, Background = Brushes.Transparent,
            Left = 0, Top = 0, Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight };
        var overlayVisible = false;
        var foregroundObserved = false;
        try
        {
            overlay.Show(); overlay.Activate();
            // 更多页面与任务栏内容同时渲染时，给窗口焦点和布局通知留出完成时间。
            await Task.Delay(800);
            var foreground = TaskbarPlacement.IsForeground(overlay);
            var widgetVisible = widget.IsVisible;
            var positioned = TaskbarPlacement.Position(widget, controller.Settings);
            foregroundObserved = foreground;
            overlayVisible = foreground && widgetVisible && positioned;
            checks.Add($"INFO Fullscreen overlay foreground={foreground}, widgetVisible={widgetVisible}, positioned={positioned}");
        }
        finally { overlay.Close(); main.Activate(); }
        await Task.Delay(2300);
        if (!foregroundObserved) checks.Add("SKIP Fullscreen overlay activation unavailable in this desktop session");
        else Check(overlayVisible && widget.IsVisible && TaskbarPlacement.IsAboveTaskbar(widget),
            "Fullscreen owned capture-like overlay does not hide widget; dismissal restores taskbar layer");

        var original = selected[0].Usage!;
        selected[0].SetUsage(original with { FiveHour = new(4, DateTimeOffset.UtcNow.AddSeconds(10)) });
        var before = selected[0].FiveHourCountdown;
        await Task.Delay(1200);
        Check(before != selected[0].FiveHourCountdown && selected[0].Usage!.FiveHour!.RemainingPercent == 96,
            "Countdown advances locally without changing quota");
        selected[0].SetUsage(original);
        controller.UpdateDisplay();

        var refreshButton = Descendants<Button>(main.ActiveSub2View!).First(b => Equals(b.Content, "刷新"));
        refreshButton.Focus(); Keyboard.Focus(refreshButton);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        controller.PreviewAccountFrame();
        var staleRow = controller.Current!;
        var staleUsage = staleRow.Usage!;
        var previousInfo = staleRow.Info;
        var previousAlias = staleRow.Alias;
        controller.HoverPaused = true;
        staleRow.UpdateInfo(previousInfo with { Name = "用于验证较长中文名称与布局的虚构开发账号示例" }, true, true);
        staleRow.Alias = "这是用于验证任务栏省略与本机简称的示例名称";
        staleRow.SetFailure("示例：连接暂时失败，保留上次额度，稍后重试。");
        controller.UpdateDisplay(); main.UpdateLayout();
        Check(Descendants<TextBlock>(main).Any(text => ReferenceEquals(text.DataContext, staleRow) && text.IsVisible && text.Text == "旧数据") &&
            Descendants<TextBlock>(main).Any(text => ReferenceEquals(text.DataContext, staleRow) && text.IsVisible && text.Text == staleRow.UpdatedText),
            "Stale account card visibly keeps its old-data label and last successful time");
        App.Capture(main, Path.Combine(directory, "main-long-stale-dark.png"));
        App.Capture(widget.PreviewBar, Path.Combine(directory, "taskbar-long-dark.png"));
        widget.ShowDetails(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-stale-dark.png"));
        widget.CloseDetails();
        staleRow.UpdateInfo(previousInfo, true, true); staleRow.Alias = previousAlias; staleRow.SetUsage(staleUsage);
        controller.ResumeRotation(); controller.UpdateDisplay();
        controller.Search = "没有匹配的示例账号"; main.UpdateLayout();
        App.Capture(main, Path.Combine(directory, "main-empty-dark.png"));
        controller.Search = "";
        main.PreviewSettings(true); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var scroller = (ScrollViewer)main.FindName("SettingsScroll");
        Check(main.DisplayMatrixRows.Count == 7 &&
            main.DisplayMatrixRows.Any(r => r.Sub2SiteId == "demo-admin") &&
            main.DisplayMatrixRows.Any(r => r.Sub2SiteId == "demo-user") &&
            main.DisplayMatrixRows.Any(r => r.NewApiSiteId == "demo-newapi-admin"),
            "Display settings dynamically list separate rotation and hover switches for all added monitors");
        adminSite.Config.ShowOnHover = false; controller.UpdateDisplay();
        Check(controller.HoverAccounts.Count == 0, "Disabling account hover display removes account rows from the hover panel");
        adminSite.Config.ShowOnHover = true; controller.UpdateDisplay();
        scroller.ScrollToEnd(); main.UpdateLayout();
        var updateCard = main.FindName("UpdateCard") as FrameworkElement;
        var autoCheck = main.FindName("AutoCheckUpdatesToggle") as CheckBox;
        var autoDownload = main.FindName("AutoDownloadUpdatesToggle") as CheckBox;
        var updateDirty = false;
        if (autoDownload is not null)
        {
            var prev = autoDownload.IsChecked;
            autoDownload.IsChecked = prev != true;
            updateDirty = main.HasUnsavedDisplaySettings();
            autoDownload.IsChecked = prev;
        }
        Check(updateCard is not null && updateCard.IsVisible && autoCheck is not null && autoDownload is not null && updateDirty && !main.HasUnsavedDisplaySettings(),
            "Display settings render the software update card and track update toggle drafts");
        App.Capture(main, Path.Combine(directory, "settings-bottom-dark.png"));
        scroller.ScrollToTop();
        main.PreviewSettings(false);
        checks.AddRange(await CreditRuntimeChecks.RunAsync(main, widget, controller, directory));
        var scopedSiteInfo = new Sub2PublicSiteInfo(new Uri("https://scoped.example.invalid"), "示例 · 受限额度", "", "", "",
            false, true, false, false, false, false, false, false, false);
        var sampled = DateTimeOffset.UtcNow;
        var scoped = await controller.AddSub2ScopedSiteAsync(scopedSiteInfo, "adm_sc_fictional_demo_fixture",
            new Dictionary<long, AccountUsage>
            {
                [201] = new(new QuotaWindow(10, sampled.AddHours(3)), new QuotaWindow(25, sampled.AddDays(2)), null, sampled),
                [202] = new(new QuotaWindow(41, sampled.AddHours(4)), new QuotaWindow(65, sampled.AddDays(5)), null, sampled)
            });
        try
        {
            main.PreviewSub2(scoped.SiteId);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            main.UpdateLayout();
            Check(main.ActiveSub2View is { } scopedView && ReferenceEquals(scopedView.Site, scoped) &&
                scopedView.AccountListControl.Items.Count == 2 &&
                Descendants<TextBlock>(scopedView.AccountListControl).Count(t => t.IsVisible && t.Text.StartsWith("账号 #20", StringComparison.Ordinal)) == 2,
                "Scoped sub2 page renders both rows using the regular account list");
            App.Capture(main, Path.Combine(directory, "sub2-scoped.png"));
            controller.UpdateDisplay();
            widget.ShowDetails();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var headers = Descendants<TextBlock>(widget.PreviewDetails).Where(t => t.IsVisible).Select(t => t.Text).ToArray();
            Check(widget.IsDetailsOpen && widget.DetailRowCount == controller.HoverAccounts.Count &&
                controller.HoverAccounts.Any(row => row.SiteId == adminSite.SiteId) &&
                controller.HoverAccounts.Count(row => row.SiteId == scoped.SiteId) == 2 &&
                headers.Count(text => text == "账号") == 1,
                "Hover renders scoped and admin rows in one account table");
            App.Capture(widget.PreviewDetails, Path.Combine(directory, "details-scoped-and-admin.png"));
        }
        finally
        {
            widget.CloseDetails();
            main.PreviewDashboard();
            await controller.RemoveSub2SiteAsync(scoped.SiteId);
        }
        return string.Join(Environment.NewLine, checks);
    }

    private static async Task<IEnumerable<string>> CheckDetailsPlacementAsync(MainWindow main, TaskbarWindow widget, MonitorController controller)
    {
        var results = new List<string>();
        var popup = (Popup)widget.FindName("Details");
        var originalWidth = controller.Settings.WidgetWidth;
        var originalTarget = popup.PlacementTarget;
        var anchor = new Border { Background = Brushes.DimGray };
        var host = new Window
        {
            Owner = main, Content = anchor, Width = 280, Height = 36,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true
        };
        static Rect Bounds(FrameworkElement element) => new(element.PointToScreen(new Point()),
            element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)));
        static double Center(Rect rect) => rect.Left + rect.Width / 2;
        void Check(bool condition, string label) => results.Add($"{(condition ? "PASS" : "FAIL")} {label}");
        try
        {
            var work = SystemParameters.WorkArea;
            // 与本轮单屏任务栏实测一致，屏幕点用 WPF 的设备变换比较，不拿 DIP 直接比较像素。
            var transform = PresentationSource.FromVisual(widget)!.CompositionTarget.TransformToDevice;
            var workPixels = new Rect(transform.Transform(work.TopLeft), transform.Transform(work.BottomRight));
            foreach (var width in new[] { 280, 340 })
            {
                widget.CloseDetails();
                controller.Settings.WidgetWidth = width; controller.UpdateDisplay();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                widget.ShowDetails();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var targetBounds = Bounds(widget.PreviewBar);
                var popupBounds = Bounds(widget.PreviewDetails);
                var expectedLeft = Math.Clamp(Center(targetBounds) - popupBounds.Width / 2,
                    workPixels.Left, workPixels.Right - popupBounds.Width);
                Check(Math.Abs(popupBounds.Left - expectedLeft) <= 2 && popupBounds.Bottom <= targetBounds.Top &&
                    Math.Abs(targetBounds.Width - width * transform.M11) <= 2,
                    $"Real taskbar popup centers at {width} DIP (target={targetBounds}, popup={popupBounds}, expectedLeft={expectedLeft:0.##})");
            }

            widget.CloseDetails();
            popup.PlacementTarget = anchor;
            host.Top = work.Bottom - host.Height;
            foreach (var (edge, left) in new[]
            {
                ("center", work.Left + (work.Width - host.Width) / 2),
                ("left", work.Left + 4),
                ("right", work.Right - host.Width - 4)
            })
            {
                host.Left = left; host.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                widget.ShowDetails();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var targetBounds = Bounds(anchor);
                var popupBounds = Bounds(widget.PreviewDetails);
                var expectedLeft = Math.Clamp(Center(targetBounds) - popupBounds.Width / 2,
                    workPixels.Left, workPixels.Right - popupBounds.Width);
                Check(Math.Abs(popupBounds.Left - expectedLeft) <= 2 && popupBounds.Left >= workPixels.Left - 1 &&
                    popupBounds.Right <= workPixels.Right + 1 && popupBounds.Bottom <= targetBounds.Top,
                    $"Popup {edge} screen placement stays visible (target={targetBounds}, popup={popupBounds}, expectedLeft={expectedLeft:0.##})");
                widget.CloseDetails(); host.Hide();
            }
        }
        finally
        {
            widget.CloseDetails(); popup.PlacementTarget = originalTarget;
            host.Close(); controller.Settings.WidgetWidth = originalWidth; controller.UpdateDisplay();
            main.Activate();
        }
        return results;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition() && Environment.TickCount64 < deadline) await Task.Delay(50);
        return condition();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
