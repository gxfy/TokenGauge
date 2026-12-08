using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TokenGauge.Core;

namespace TokenGauge;

public partial class NewApiLoginDialog : Window
{
    private readonly bool _reloginMode;
    private readonly string _targetSiteId;
    private bool _busy;
    private bool _tokenMode;
    private string? _pendingFlowToken;
    private NewApiPublicSiteInfo? _verifiedSite;

    public NewApiPublicSiteInfo? VerifiedSite { get; private set; }
    public NewApiSiteSession? Session { get; private set; }
    public NewApiUserProfile? Profile { get; private set; }

    public NewApiLoginDialog(Window? owner, Uri? existingOrigin = null, string? existingSiteName = null, string? existingSiteId = null)
    {
        InitializeComponent();
        Owner = owner;
        _reloginMode = existingOrigin is not null;
        _targetSiteId = string.IsNullOrWhiteSpace(existingSiteId)
            ? "newapi-" + Guid.NewGuid().ToString("N")[..10]
            : existingSiteId;

        if (_reloginMode && existingOrigin is not null)
        {
            var titleName = string.IsNullOrWhiteSpace(existingSiteName) ? existingOrigin.Host : existingSiteName;
            Title = $"重新登录 · {titleName}";
            DialogTitle.Text = $"重新登录 · {titleName}";
            DialogSubtitle.Text = "确认站点可用后重新建立连接，保留原有显示与签到计划配置";
            UrlBox.Text = existingOrigin.GetLeftPart(UriPartial.Authority);
            UrlBox.IsReadOnly = true;
            SubmitButton.Content = "登录并更新";
        }
        else
        {
            Title = "添加 New-API 站点";
        }

        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
        Loaded += async (_, _) =>
        {
            ApplyModeVisuals();
            if (_reloginMode) await VerifySiteAsync();
            else UrlBox.Focus();
        };
        Closed += (_, _) =>
        {
            PasswordBox.Password = "";
            AccessTokenBox.Password = "";
        };
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_reloginMode || _verifiedSite is null) return;
        ResetVerification();
    }

    private void ResetVerification()
    {
        _verifiedSite = null;
        _pendingFlowToken = null;
        VerifiedCard.Visibility = Visibility.Collapsed;
        LoginSection.Visibility = Visibility.Collapsed;
        TotpPanel.Visibility = Visibility.Collapsed;
        WebLoginButton.Visibility = Visibility.Collapsed;
        SubmitButton.Visibility = Visibility.Visible;
        SubmitButton.IsEnabled = false;
        TotpBox.Text = "";
    }

    private void SwitchToPasswordMode_Click(object sender, RoutedEventArgs e)
    {
        _tokenMode = false;
        ApplyModeVisuals();
        if (_verifiedSite is not null && !_verifiedSite.RecommendsWebLogin) UsernameBox.Focus();
    }

    private void SwitchToTokenMode_Click(object sender, RoutedEventArgs e)
    {
        _tokenMode = true;
        ApplyModeVisuals();
        AccessTokenBox.Focus();
    }

    private void ApplyModeVisuals()
    {
        PasswordModeTab.Style = (Style)FindResource(_tokenMode ? "GhostButton" : "PrimaryButton");
        TokenModeTab.Style = (Style)FindResource(_tokenMode ? "PrimaryButton" : "GhostButton");

        if (_verifiedSite is null) return;

        if (_tokenMode)
        {
            WebLoginNotice.Visibility = Visibility.Collapsed;
            PasswordLoginPanel.Visibility = Visibility.Collapsed;
            TokenLoginPanel.Visibility = Visibility.Visible;
            SubmitButton.Visibility = Visibility.Visible;
            SubmitButton.IsEnabled = !_busy;
            SubmitButton.Content = _reloginMode ? "令牌连接并更新" : "令牌连接并添加";
            WebLoginButton.Style = (Style)FindResource("GhostButton");
            WebLoginButton.Content = "安全网页登录";
            return;
        }

        TokenLoginPanel.Visibility = Visibility.Collapsed;
        if (_verifiedSite.RecommendsWebLogin)
        {
            WebLoginNoticeText.Text = _verifiedSite.TurnstileCheck
                ? "该站点开启了 Turnstile 人机验证，建议点击左下角「安全网页登录」，或切换上方「访问令牌」直连。"
                : _verifiedSite.PasswordLoginEncryptionEnabled
                    ? "该站点开启了前端加密密码登录，请使用「安全网页登录」或「访问令牌」直连。"
                    : "该站点已关闭密码登录，请使用「安全网页登录」或「访问令牌」直连。";
            WebLoginNotice.Visibility = Visibility.Visible;
            PasswordLoginPanel.Visibility = Visibility.Collapsed;
            SubmitButton.Visibility = Visibility.Collapsed;
            WebLoginButton.Style = (Style)FindResource("PrimaryButton");
            WebLoginButton.Content = "打开安全网页登录";
        }
        else
        {
            WebLoginNotice.Visibility = Visibility.Collapsed;
            PasswordLoginPanel.Visibility = Visibility.Visible;
            SubmitButton.Visibility = Visibility.Visible;
            SubmitButton.IsEnabled = !_busy;
            SubmitButton.Content = !string.IsNullOrEmpty(_pendingFlowToken)
                ? "验证并登录"
                : (_reloginMode ? "登录并更新" : "登录并添加");
            WebLoginButton.Style = (Style)FindResource("GhostButton");
            WebLoginButton.Content = "安全网页登录（验证 / Passkey）";
        }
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
            await SubmitAsync();
        }
    }

    private async void Verify_Click(object sender, RoutedEventArgs e) => await VerifySiteAsync();

    private async Task VerifySiteAsync()
    {
        if (_busy) return;
        var raw = UrlBox.Text.Trim();
        if (!NewApiDiscovery.TryNormalizeOrigin(raw, out var origin, out var reason) || origin is null)
        {
            ShowFeedback(reason ?? "请输入有效的 New-API 站点地址。", isError: true);
            return;
        }

        SetBusy(true, "正在检测是否为标准 New-API 部署…");
        try
        {
            var siteInfo = await NewApiDiscovery.ProbeAsync(origin);
            _verifiedSite = siteInfo;
            _pendingFlowToken = null;
            TotpPanel.Visibility = Visibility.Collapsed;
            TotpBox.Text = "";

            VerifiedSiteName.Text = siteInfo.DisplayTitle;
            VerifiedSiteMeta.Text = $"{siteInfo.Origin.GetLeftPart(UriPartial.Authority)} · {siteInfo.Currency.UnitBadgeText}";
            VerifiedCheckinPill.Visibility = siteInfo.CheckinEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(siteInfo.Version))
            {
                VerifiedVersionText.Text = siteInfo.Version.StartsWith('v') ? siteInfo.Version : "v" + siteInfo.Version;
                VerifiedVersionPill.Visibility = Visibility.Visible;
            }
            else VerifiedVersionPill.Visibility = Visibility.Collapsed;

            VerifiedCard.Visibility = Visibility.Visible;
            LoginSection.Visibility = Visibility.Visible;
            WebLoginButton.Visibility = Visibility.Visible;

            ApplyModeVisuals();
            if (_tokenMode)
            {
                ShowFeedback("已验证为 New-API 站点，请粘贴系统访问令牌。", isError: false);
                AccessTokenBox.Focus();
            }
            else if (siteInfo.RecommendsWebLogin)
            {
                ShowFeedback("已验证为 New-API 站点，建议使用安全网页登录或访问令牌直连。", isError: false);
            }
            else
            {
                ShowFeedback("已确认为 New-API 站点，请输入用户名与密码，或切换访问令牌 / 安全网页登录。", isError: false);
                UsernameBox.Focus();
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

    private async void Submit_Click(object sender, RoutedEventArgs e) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (_busy || _verifiedSite is null) return;
        if (_tokenMode)
            await SubmitAccessTokenAsync();
        else
            await SubmitPasswordLoginAsync();
    }

    private async Task SubmitAccessTokenAsync()
    {
        var token = AccessTokenBox.Password.Trim();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16384 || token.Any(char.IsControl))
        {
            ShowFeedback("请输入有效的系统访问令牌。", isError: true);
            return;
        }

        var userId = 0;
        var rawUid = UserIdBox.Text.Trim();
        if (!string.IsNullOrEmpty(rawUid) && (!int.TryParse(rawUid, out userId) || userId <= 0))
        {
            ShowFeedback("用户 ID 必须为正整数（如不需要请留空）。", isError: true);
            return;
        }

        SetBusy(true, "正在使用访问令牌核对账号身份与权限…");
        try
        {
            using var client = new NewApiClient(_verifiedSite!.Origin);
            client.SetCurrency(_verifiedSite.Currency);
            var session = new NewApiSiteSession(
                _targetSiteId,
                _verifiedSite.Origin.ToString(),
                _verifiedSite.DisplayTitle,
                _verifiedSite.Version,
                NewApiAuthMode.AccessToken,
                AccessToken: token,
                UserId: userId);
            client.SetSession(session);
            var profile = await client.GetSelfAsync();
            CompleteAndClose(client.Session ?? session, profile);
        }
        catch (ApiException ex)
        {
            ShowFeedback(ex.Message, isError: true);
        }
        catch (Exception)
        {
            ShowFeedback("连接失败，请检查令牌、网络或尝试填写用户 ID。", isError: true);
        }
        finally { SetBusy(false); }
    }

    private async Task SubmitPasswordLoginAsync()
    {
        using var client = new NewApiClient(_verifiedSite!.Origin);
        client.SetCurrency(_verifiedSite.Currency);

        if (!string.IsNullOrEmpty(_pendingFlowToken))
        {
            var code = TotpBox.Text.Trim();
            if (code.Length < 6)
            {
                ShowFeedback("请输入 6 位动态验证码或备用码。", isError: true);
                return;
            }
            SetBusy(true, "正在校验两步验证码…");
            try
            {
                var result = await client.VerifyLogin2FAAsync(_targetSiteId, _verifiedSite.DisplayTitle, _verifiedSite.Version, _pendingFlowToken, code);
                if (result.Session is null)
                {
                    ShowFeedback("登录未能获取有效会话，请重试或改用安全网页登录。", isError: true);
                    return;
                }
                var profile = result.User is { Role: not NewApiRole.Unknown } u ? u : await client.GetSelfAsync();
                CompleteAndClose(client.Session ?? result.Session, profile);
            }
            catch (ApiException ex) { ShowFeedback(ex.Message, isError: true); }
            catch (Exception) { ShowFeedback("网络连接失败，请稍后重试。", isError: true); }
            finally { SetBusy(false); }
            return;
        }

        var username = UsernameBox.Text.Trim();
        var password = PasswordBox.Password;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            ShowFeedback("请填写用户名与登录密码。", isError: true);
            return;
        }

        SetBusy(true, "正在验证账号并识别管理员或普通用户身份…");
        try
        {
            var result = await client.LoginAsync(_targetSiteId, _verifiedSite.DisplayTitle, _verifiedSite.Version, username, password);
            if (result.RequiresVerification)
            {
                if (!result.SupportsTwoFactor)
                {
                    ShowFeedback("该账号要求 Passkey 等交互式验证，请点击左下角「安全网页登录」。", isError: true);
                    return;
                }
                _pendingFlowToken = result.FlowToken;
                TotpPanel.Visibility = Visibility.Visible;
                SubmitButton.Content = "验证并登录";
                ShowFeedback("请输入验证器中的 6 位动态验证码完成登录。", isError: false);
                TotpBox.Focus();
                return;
            }
            if (result.Session is null)
            {
                ShowFeedback("登录响应缺少有效会话，请改用安全网页登录或访问令牌。", isError: true);
                return;
            }
            var profile = result.User is { Role: not NewApiRole.Unknown } u ? u : await client.GetSelfAsync();
            CompleteAndClose(client.Session ?? result.Session, profile);
        }
        catch (ApiException ex)
        {
            ShowFeedback(ex.Message + " 若站点开启人机验证，请点击左下角「安全网页登录」或使用访问令牌。", isError: true);
        }
        catch (Exception) { ShowFeedback("网络连接失败，请检查网址与网络状态。", isError: true); }
        finally { SetBusy(false); }
    }

    private void WebLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _verifiedSite is null) return;
        var web = new NewApiLoginWindow(_verifiedSite.Origin, _targetSiteId, _verifiedSite.DisplayTitle, _verifiedSite.Version)
        {
            Owner = this
        };
        if (web.ShowDialog() != true || web.Session is not { } session) return;
        CompleteAndClose(session, web.Profile);
    }

    private void CompleteAndClose(NewApiSiteSession session, NewApiUserProfile? profile)
    {
        VerifiedSite = _verifiedSite;
        Session = session;
        Profile = profile;
        PasswordBox.Password = "";
        AccessTokenBox.Password = "";
        DialogResult = true;
        Close();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        VerifyButton.IsEnabled = !busy;
        UrlBox.IsEnabled = !busy;
        UsernameBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
        TotpBox.IsEnabled = !busy;
        AccessTokenBox.IsEnabled = !busy;
        UserIdBox.IsEnabled = !busy;
        PasswordModeTab.IsEnabled = !busy;
        TokenModeTab.IsEnabled = !busy;
        WebLoginButton.IsEnabled = !busy;
        SubmitButton.IsEnabled = !busy && _verifiedSite is not null;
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
