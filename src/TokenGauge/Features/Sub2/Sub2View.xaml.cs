using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public partial class Sub2View : UserControl
{
    private readonly DispatcherTimer _copyToastTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public Sub2SiteMonitor Site { get; }
    public TextBox AccountSearchInput => AccountSearchBox;
    public ItemsControl AccountListControl => AccountList;

    public event Func<Sub2SiteMonitor, Task>? ReloginRequested;
    public event Func<Sub2SiteMonitor, Task>? RemoveRequested;

    public Sub2View(Sub2SiteMonitor site)
    {
        Site = site;
        InitializeComponent();
        DataContext = site;
        _copyToastTimer.Tick += (_, _) => { _copyToastTimer.Stop(); CopyToast.Visibility = Visibility.Collapsed; };
    }

    public void FocusSearch()
    {
        if (Site.IsAccountsTab)
        {
            AccountSearchBox.Focus();
            AccountSearchBox.SelectAll();
        }
    }

    private void SwitchTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<Sub2SubTab>(tag, out var tab))
        {
            var wasAccounts = Site.IsAccountsTab;
            Site.ActiveTab = tab;
            if (!wasAccounts) ApplyAccountListOrder();
        }
    }

    internal void ApplyAccountListOrder()
    {
        if (!Site.IsAccountsTab) return;
        Site.PrioritizeSelectedAccounts();
        if (Site.SelectedAccounts.Count > 0) AccountScroll.ScrollToTop();
    }

    private void OpenPortal_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(Site.WebPortalUrl, UriKind.Absolute, out var uri)) return;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
            return;
        try { Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true }); }
        catch { }
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        ApplyAccountListOrder();
        await Site.RefreshCoreAsync(forceUsage: true);
        if (!Site.IsAccountsTab) await Site.RefreshActiveSubTabAsync();
    }

    private async void SubTabRefresh_Click(object sender, RoutedEventArgs e) =>
        await Site.RefreshActiveSubTabAsync(resetPage: true);

    private async void SubTabSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Site.RefreshActiveSubTabAsync(resetPage: true);
    }

    private async void PrevPage_Click(object sender, RoutedEventArgs e) => await Site.NavigateSubTabPageAsync(-1);
    private async void NextPage_Click(object sender, RoutedEventArgs e) => await Site.NavigateSubTabPageAsync(1);

    private async void Relogin_Click(object sender, RoutedEventArgs e)
    {
        if (ReloginRequested is { } handler) await handler(Site);
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (Site.IsScoped)
        {
            if (owner is not null && !GlassDialog.ShowConfirm(owner, "断开密钥连接",
                "这会清除本机保存的密钥，站点上的密钥仍然有效。", "断开连接", danger: true)) return;
            await Site.LogoutAsync();
            return;
        }
        if (owner is not null && !GlassDialog.ShowConfirm(owner, $"退出「{Site.DisplayTitle}」",
            $"确定退出「{Site.DisplayTitle}」的本机登录吗？已勾选的账号配置会保留，重新登录即可继续监控。",
            "退出登录", danger: true))
            return;
        await Site.LogoutAsync();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (RemoveRequested is { } handler) await handler(Site);
    }

    private void CopyKey_Click(object sender, RoutedEventArgs e)
    {
        if (!Site.IsLoggedIn || !Site.IsApiKeysTab || sender is not Button { Tag: Sub2ApiKeyItem item } ||
            !Site.ApiKeys.Any(row => ReferenceEquals(row, item)) || string.IsNullOrWhiteSpace(item.FullKey)) return;
        CopyWithToast(item.FullKey, $"已复制「{item.Name}」");
    }

    private void CopyEndpoint_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Sub2ApiEndpoint endpoint } || string.IsNullOrWhiteSpace(endpoint.Url)) return;
        CopyWithToast(endpoint.Url, $"已复制 API 端点（{endpoint.Label}）");
    }

    private void CopyWithToast(string text, string toast)
    {
        try
        {
            Clipboard.SetText(text);
            CopyToast.Text = toast;
            CopyToast.Visibility = Visibility.Visible;
            _copyToastTimer.Stop();
            _copyToastTimer.Start();
        }
        catch { }
    }

    private void Alias_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ReferenceEquals(e.NewFocus, sender)) Site.BeginAliasEdit();
    }

    private void Alias_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OldFocus, sender)) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        Site.EndAliasEdit();
    }
}
