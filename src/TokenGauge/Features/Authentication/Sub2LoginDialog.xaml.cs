using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TokenGauge.Core;

namespace TokenGauge;

public partial class Sub2LoginDialog : Window
{
    private readonly bool _reloginMode;
    private bool _busy;
    private string? _pendingTempToken;
    private Sub2PublicSiteInfo? _verifiedSite;

    public Sub2PublicSiteInfo? VerifiedSite { get; private set; }
    public SessionTokens? Tokens { get; private set; }
    public Sub2UserProfile? Profile { get; private set; }

    public Sub2LoginDialog(Window? owner, Uri? existingOrigin = null, string? existingSiteName = null)
    {
        InitializeComponent();
        Owner = owner;
        _reloginMode = existingOrigin is not null;
        if (_reloginMode && existingOrigin is not null)
        {
            var titleName = string.IsNullOrWhiteSpace(existingSiteName) ? existingOrigin.Host : existingSiteName;
            Title = $"重新登录 · {titleName}";
            DialogTitle.Text = $"重新登录 · {titleName}";
            DialogSubtitle.Text = "确认站点可用后重新完成登录，原有勾选账号不受影响";
            UrlBox.Text = existingOrigin.GetLeftPart(UriPartial.Authority);
            UrlBox.IsReadOnly = true;
            SubmitButton.Content = "登录并更新";
        }
        else
        {
            Title = "添加 sub2api 站点";
        }
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
        Loaded += async (_, _) =>
        {
            if (_reloginMode) await VerifySiteAsync();
            else UrlBox.Focus();
        };
        Closed += (_, _) => PasswordBox.Password = "";
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_reloginMode || _verifiedSite is null) return;
        ResetVerification();
    }

    private void ResetVerification()
    {
        _verifiedSite = null;
        _pendingTempToken = null;
        VerifiedCard.Visibility = Visibility.Collapsed;
        LoginSection.Visibility = Visibility.Collapsed;
        TotpPanel.Visibility = Visibility.Collapsed;
        WebLoginButton.Visibility = Visibility.Collapsed;
        SubmitButton.Visibility = Visibility.Visible;
        SubmitButton.IsEnabled = false;
        TotpBox.Text = "";
    }

    private async void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_busy && !_reloginMode)
        {
            e.Handled = true;
            await VerifySiteAsync();
        }
    }

    private async void Credentials_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_busy && SubmitButton.IsEnabled && SubmitButton.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            await SubmitDirectLoginAsync();
        }
    }

    private async void Verify_Click(object sender, RoutedEventArgs e) => await VerifySiteAsync();

    private async Task VerifySiteAsync()
    {
        if (_busy) return;
        var raw = UrlBox.Text.Trim();
        if (!Sub2Discovery.TryNormalizeOrigin(raw, out var origin, out var reason) || origin is null)
        {
            ShowFeedback(reason ?? "请输入有效的站点地址。", isError: true);
            return;
        }

        SetBusy(true, "正在检测是否为有效的 sub2api 部署…");
        try
        {
            var siteInfo = await Sub2Discovery.ProbeAsync(origin);

            _verifiedSite = siteInfo;
            _pendingTempToken = null;
            TotpPanel.Visibility = Visibility.Collapsed;
            TotpBox.Text = "";

            VerifiedSiteName.Text = _verifiedSite.DisplayTitle;
            VerifiedSiteMeta.Text = _verifiedSite.Origin.GetLeftPart(UriPartial.Authority) +
                (string.IsNullOrWhiteSpace(_verifiedSite.SiteSubtitle) ? "" : " · " + _verifiedSite.SiteSubtitle);
            if (!string.IsNullOrWhiteSpace(_verifiedSite.Version))
            {
                VerifiedVersionText.Text = "v" + _verifiedSite.Version;
                VerifiedVersionPill.Visibility = Visibility.Visible;
            }
            else VerifiedVersionPill.Visibility = Visibility.Collapsed;
            VerifiedCard.Visibility = Visibility.Visible;

            if (_verifiedSite.BackendModeEnabled)
            {
                LoginSection.Visibility = Visibility.Collapsed;
                WebLoginButton.Visibility = Visibility.Collapsed;
                SubmitButton.IsEnabled = false;
                ShowFeedback("该 sub2api 站点启用了后端模式（backend_mode），已禁止普通账号登录。", isError: true);
                return;
            }

            LoginSection.Visibility = Visibility.Visible;
            WebLoginButton.Visibility = Visibility.Visible;

            if (_verifiedSite.RequiresCaptcha)
            {
                CaptchaNotice.Visibility = Visibility.Visible;
                DirectLoginPanel.Visibility = Visibility.Collapsed;
                SubmitButton.Visibility = Visibility.Collapsed;
                WebLoginButton.Style = (Style)FindResource("PrimaryButton");
                WebLoginButton.Content = "打开安全网页登录";
                ShowFeedback("已验证为 sub2api 站点，请通过安全网页完成人机验证登录。", isError: false);
            }
            else
            {
                CaptchaNotice.Visibility = Visibility.Collapsed;
                DirectLoginPanel.Visibility = Visibility.Visible;
                SubmitButton.Visibility = Visibility.Visible;
                SubmitButton.IsEnabled = true;
                WebLoginButton.Style = (Style)FindResource("GhostButton");
                WebLoginButton.Content = "安全网页登录（OAuth / Passkey）";
                ShowFeedback("已确认为 sub2api 站点，请输入账号密码或改用安全网页登录。", isError: false);
                EmailBox.Focus();
            }
        }
        catch (ApiException ex)
        {
            ResetVerification();
            ShowFeedback(ex.Message, isError: true);
        }
        catch (Exception)
        {
            ResetVerification();
            ShowFeedback("验证站点失败，请检查网址与网络连接。", isError: true);
        }
        finally { SetBusy(false); }
    }

    private async void Submit_Click(object sender, RoutedEventArgs e) => await SubmitDirectLoginAsync();

    private async Task SubmitDirectLoginAsync()
    {
        if (_busy || _verifiedSite is null) return;

        using var client = new SiteClient(_verifiedSite.Origin);
        if (!string.IsNullOrEmpty(_pendingTempToken))
        {
            var code = TotpBox.Text.Trim();
            if (code.Length < 6)
            {
                ShowFeedback("请输入 6 位动态验证码。", isError: true);
                return;
            }
            SetBusy(true, "正在校验两步验证码…");
            try
            {
                var result = await client.Login2FAAsync(_pendingTempToken, code);
                if (result.Tokens is null)
                {
                    ShowFeedback("登录未能获取会话令牌，请重试或改用安全网页登录。", isError: true);
                    return;
                }
                await CompleteLoginAsync(client, result.Tokens, result.User);
            }
            catch (ApiException ex) { ShowFeedback(ex.Message, isError: true); }
            catch (Exception) { ShowFeedback("网络连接失败，请稍后重试。", isError: true); }
            finally { SetBusy(false); }
            return;
        }

        var email = EmailBox.Text.Trim();
        var password = PasswordBox.Password;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            ShowFeedback("请填写邮箱与登录密码。", isError: true);
            return;
        }

        SetBusy(true, "正在验证账号并识别权限角色…");
        try
        {
            var result = await client.LoginAsync(email, password);
            if (result.RequiresTwoFactor && !string.IsNullOrWhiteSpace(result.TempToken))
            {
                _pendingTempToken = result.TempToken;
                TotpPrompt.Text = string.IsNullOrWhiteSpace(result.MaskedEmail)
                    ? "该账号已开启两步验证，请输入 6 位动态验证码："
                    : $"账号 {result.MaskedEmail} 已开启两步验证，请输入 6 位动态验证码：";
                TotpPanel.Visibility = Visibility.Visible;
                SubmitButton.Content = "验证并登录";
                ShowFeedback("请输入验证器中的 6 位动态验证码完成登录。", isError: false);
                TotpBox.Focus();
                return;
            }
            if (result.Tokens is null)
            {
                ShowFeedback("登录响应缺少会话令牌，请改用安全网页登录。", isError: true);
                return;
            }
            await CompleteLoginAsync(client, result.Tokens, result.User);
        }
        catch (ApiException ex)
        {
            ShowFeedback(ex.Message + " 若该站点要求人机验证或第三方登录，可点击左下角「安全网页登录」。", isError: true);
        }
        catch (Exception) { ShowFeedback("网络连接失败，请检查网址与网络状态。", isError: true); }
        finally { SetBusy(false); }
    }

    private async void WebLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _verifiedSite is null) return;
        var web = new LoginWindow(_verifiedSite.Origin, $"登录 {_verifiedSite.DisplayTitle}") { Owner = this };
        if (web.ShowDialog() != true || web.Session is not { } session) return;

        SetBusy(true, "已取得登录会话，正在识别管理员或普通用户身份…");
        try
        {
            using var client = new SiteClient(_verifiedSite.Origin);
            await CompleteLoginAsync(client, session, null);
        }
        catch (ApiException ex) { ShowFeedback("身份核对失败：" + ex.Message, isError: true); }
        catch (Exception) { ShowFeedback("读取账号信息失败，请重试。", isError: true); }
        finally { SetBusy(false); }
    }

    private async Task CompleteLoginAsync(SiteClient client, SessionTokens tokens, Sub2UserProfile? knownUser)
    {
        client.SetTokens(tokens);
        var profile = knownUser;
        if (profile is null || profile.Role == Sub2Role.Unknown)
            profile = await client.GetCurrentUserAsync();

        VerifiedSite = _verifiedSite;
        Tokens = client.Tokens ?? tokens;
        Profile = profile;
        PasswordBox.Password = "";
        DialogResult = true;
        Close();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        VerifyButton.IsEnabled = !busy;
        UrlBox.IsEnabled = !busy;
        EmailBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
        TotpBox.IsEnabled = !busy;
        WebLoginButton.IsEnabled = !busy;
        SubmitButton.IsEnabled = !busy && _verifiedSite is { BackendModeEnabled: false };
        if (message is not null) ShowFeedback(message, isError: false);
    }

    private void ShowFeedback(string text, bool isError)
    {
        FeedbackText.Text = text;
        FeedbackText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "DangerBrush" : "SecondaryTextBrush");
        FeedbackText.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
