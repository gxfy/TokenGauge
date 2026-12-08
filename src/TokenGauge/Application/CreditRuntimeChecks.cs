using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

internal static class CreditRuntimeChecks
{
    internal static async Task<IEnumerable<string>> RunAsync(MainWindow main, TaskbarWindow widget, MonitorController controller, string directory)
    {
        var checks = new List<string>();
        void Check(bool value, string label) => checks.Add($"{(value ? "PASS" : "FAIL")} {label}");
        main.Width = main.MinWidth; main.Height = main.MinHeight;
        foreach (var page in main.CreditPages)
        {
            var model = page.ViewModel; var monitor = model.Monitor; var snapshot = monitor.Snapshot;
            main.PreviewCredits(monitor.Provider); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); main.UpdateLayout();
            var expectedKey = MonitorSettings.MonitorKey(MonitorSettings.CreditToMonitorKind(monitor.Provider)!.Value);
            Check(main.CurrentPageKey == expectedKey && page.IsVisible, monitor.Provider + " has an independent native page");
            var editor = (TextBox)page.FindName(monitor.SupportsAutoClaim ? "RunAtEditor" : "RefreshMinutesEditor");
            var draft = monitor.SupportsAutoClaim ? "09:35" : "25";
            editor.BringIntoView(); editor.Focus(); Keyboard.Focus(editor); editor.Text = draft; editor.Select(1, 1);
            monitor.PreviewSnapshot(snapshot); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(ReferenceEquals(Keyboard.FocusedElement, editor) && editor.Text == draft && editor.SelectionStart == 1 && editor.SelectionLength == 1 &&
                (monitor.SupportsAutoClaim ? model.RunAt : model.Minutes) == draft, monitor.Provider + " refresh preserves draft, focus and selection");
            var scroll = (ScrollViewer)page.FindName("CreditScroll"); scroll.ScrollToEnd(); main.UpdateLayout();
            var save = Descendants<Button>(page).Single(b => Equals(b.Content, model.SaveLabel));
            var bounds = save.TransformToAncestor(main).TransformBounds(new Rect(save.RenderSize));
            Check(save.IsVisible && bounds.Top >= 0 && bounds.Bottom <= main.ActualHeight, monitor.Provider + " save action remains visible at minimum window size");
            App.Capture(main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-bottom-dark.png"));
            scroll.ScrollToTop(); model.RunAt = "08:10"; model.Minutes = "10";
            monitor.PreviewSnapshot(null); main.UpdateLayout();
            Check(Descendants<TextBlock>(page).Any(t => t.IsVisible && t.Text.Contains("连接账号后")), monitor.Provider + " empty state renders without a fabricated balance");
            App.Capture(main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-empty-dark.png"));
            if (monitor.Provider == CreditProvider.Doubao && snapshot is not null)
            {
                monitor.PreviewSnapshot(snapshot, stale: true);
                monitor.PreviewClaimAttempt(new() { State = CreditAttemptState.Uncertain, At = snapshot.FetchedAt, Message = "示例：请求结果待核对，今天不会再次发送。" });
                main.UpdateLayout();
                var claim = (Button)page.FindName("ClaimButton");
                Check(!claim.IsEnabled && Equals(claim.Content, "去豆包签到") && monitor.RewardText == "待核对" &&
                    ((StackPanel)page.FindName("ClaimSchedule")).Visibility == Visibility.Collapsed &&
                    page.FindName("DoubaoSchedule") is StackPanel { IsVisible: true } plan &&
                    page.FindName("DoubaoSilentToggle") is CheckBox { IsChecked: false } &&
                    page.FindName("DoubaoSilentLoginButton") is Button &&
                    !model.AutoDoubaoDesktop && !model.DoubaoSilentDesktop,
                    "Doubao shows its own schedule and silent-desktop option, both off by default");
                App.Capture(main, Path.Combine(directory, "credits-doubao-attempted-dark.png"));
                monitor.PreviewSnapshot(snapshot); main.UpdateLayout();
                Check(!claim.IsEnabled && Equals(claim.Content, "去豆包签到") && monitor.RewardText == "未签到" &&
                    !monitor.Records.Any(r => r.Message.Contains("今天不会再次发送")), "Doubao shows the official desktop action after a fresh unclaimed result");
                App.Capture(main, Path.Combine(directory, "credits-doubao-retry-dark.png"));
                monitor.PreviewSnapshot(snapshot with { Reward = CreditRewardState.Claimed }); main.UpdateLayout();
                Check(!claim.IsEnabled && Equals(claim.Content, "今日已领取") && monitor.RewardText == "已领取", "Doubao blocks duplicate claims after website confirmation");
                monitor.PreviewSnapshot(snapshot);
                monitor.PreviewClaimAttempt(null); main.UpdateLayout();
                Check(Equals(claim.Content, "去豆包签到") && monitor.RewardText == "未签到", "Doubao keeps the automatic activity action available without a same-day record");
            }
            if (monitor.Provider == CreditProvider.Trae && snapshot is not null)
            {
                monitor.PreviewSnapshot(snapshot);
                monitor.PreviewClaimAttempt(new() { State = CreditAttemptState.Uncertain, At = snapshot.FetchedAt,
                    Error = new() { Kind = CreditAttemptFailure.Website, BusinessCode = "9074" },
                    Message = "领取请求未获网站确认（网站错误码 9074）；请刷新核对，今天不会再次发送。" });
                main.UpdateLayout();
                var claim = (Button)page.FindName("ClaimButton");
                Check(!claim.IsEnabled && Equals(claim.Content, "重试领取") && monitor.RewardText == "可重试" && Descendants<TextBlock>(page).Any(t => t.IsVisible && t.Text.Contains("9074")),
                    "TRAE renders the safe failure while offering retry after fresh available eligibility");
                monitor.PreviewSnapshot(snapshot); main.UpdateLayout(); scroll.ScrollToEnd(); main.UpdateLayout();
                Check(ClaimReasonVisible(page, main), "TRAE retains a wrapping claim reason after a snapshot refresh");
                App.Capture(main, Path.Combine(directory, "credits-trae-attempt-error-dark.png"));
                monitor.PreviewClaimAttempt(null); scroll.ScrollToTop();
            }
            monitor.PreviewSnapshot(snapshot is null ? null : snapshot with { Name = "示例：用于检查长名称和登录失效后保留的旧积分数据" }, stale: true, needsLogin: true);
            main.UpdateLayout(); Check(monitor.StatusText == "需登录" && monitor.UpdatedText.Contains("上次成功"), monitor.Provider + " stale values retain state and successful timestamp");
            App.Capture(main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-stale-dark.png"));
            monitor.Settings.ShowInTaskbar = true; SetCreditRotation(controller.Settings, monitor.Provider, true); controller.UpdateDisplay(); controller.PreviewCreditFrame(monitor.Provider);
            Check(controller.CurrentCredit == monitor && Descendants<TextBlock>(widget.PreviewBar).Any(t => t.Text == monitor.TaskbarTitle), monitor.Provider + " credits can occupy the taskbar frame");
            App.Capture(widget.PreviewBar, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-taskbar-dark.png"));
            for (var i = 0; i < 4; i++) controller.UpdateDisplay();
            Check(controller.CurrentCredit == monitor, monitor.Provider + " current taskbar frame survives repeated refresh");
            monitor.Settings.ShowInTaskbar = false; SetCreditRotation(controller.Settings, monitor.Provider, false); monitor.PreviewSnapshot(snapshot); controller.UpdateDisplay();
        }
        widget.ShowDetails(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(Descendants<TextBlock>(widget.PreviewDetails).Count(t => t.IsVisible && t.Text == "积分") >= 4, "Hover lists all connected credit providers independently of rotation switches");
        App.Capture(widget.PreviewDetails, Path.Combine(directory, "credits-details-dark.png")); widget.CloseDetails();
        foreach (var page in main.CreditPages)
        {
            var login = new CreditLoginWindow(page.ViewModel.Monitor) { Owner = main, Width = 700, Height = 560 };
            var capture = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            capture.Tick += async (_, _) =>
            {
                capture.Stop(); login.UpdateLayout();
                Check(login.LoginSource.Text.StartsWith("登录网站：", StringComparison.Ordinal) && !login.LoginSource.Text.Contains('?'), page.ViewModel.Monitor.Provider + " login shell shows a host without authorization parameters");
                App.Capture(login, Path.Combine(directory, "credits-" + page.ViewModel.Monitor.Provider.FileId() + "-login-shell-dark.png"));
                await login.CloseAsync();
            };
            capture.Start(); login.ShowDialog(); capture.Stop();
        }
        main.PreviewSettings(false); main.Width = 1160; main.Height = 780; controller.PreviewAccountFrame();
        return checks;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject node) where T : DependencyObject
    { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) { var child = VisualTreeHelper.GetChild(node, i); if (child is T value) yield return value; foreach (var nested in Descendants<T>(child)) yield return nested; } }
    private static bool ClaimReasonVisible(CreditView page, MainWindow main)
    {
        var text = Descendants<TextBlock>(page).FirstOrDefault(t => t.IsVisible && t.Text.Contains("9074"));
        if (text is null || text.TextWrapping != TextWrapping.Wrap) return false;
        var bounds = text.TransformToAncestor(main).TransformBounds(new Rect(text.RenderSize));
        return bounds.Top >= 0 && bounds.Bottom <= main.ActualHeight && text.ActualWidth > 0;
    }

    private static void SetCreditRotation(MonitorSettings settings, CreditProvider provider, bool enabled)
    {
        switch (provider)
        {
            case CreditProvider.Trae: settings.ShowTraeInTaskbar = enabled; break;
            case CreditProvider.WorkBuddy: settings.ShowWorkBuddyInTaskbar = enabled; break;
            case CreditProvider.Doubao: settings.ShowDoubaoInTaskbar = enabled; break;
            case CreditProvider.MiniMax: settings.ShowMiniMaxInTaskbar = enabled; break;
        }
    }
}
