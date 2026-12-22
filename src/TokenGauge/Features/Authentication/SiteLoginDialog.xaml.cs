using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TokenGauge.Core;

namespace TokenGauge;

/// <summary>
/// 统一 API 站点添加窗口：输入网址后自动识别 sub2api 或 New-API，并自适应切换对应登录方式。
/// </summary>
public partial class SiteLoginDialog : Window
{
    private readonly string _newApiTargetSiteId = "newapi-" + Guid.NewGuid().ToString("N")[..10];
    private bool _busy;
    private bool _newApiTokenMode;
    private bool _sub2ScopedMode;
    private DateTimeOffset _scopedRetryUntil;
    private readonly Uri? _scopedOrigin;
    private readonly CancellationTokenSource _closed = new();
    private string? _pendingTempToken;
    private string? _pendingFlowToken;
    private SiteDetectionResult? _detected;

    public DetectedSiteKind? DetectedKind { get; private set; }
    public Sub2PublicSiteInfo? VerifiedSub2Site { get; private set; }
    public SessionTokens? Sub2Tokens { get; private set; }
    public Sub2UserProfile? Sub2Profile { get; private set; }
    internal string? ScopedAccessKey { get; private set; }
    public IReadOnlyDictionary<long, AccountUsage>? ScopedUsages { get; private set; }

    public NewApiPublicSiteInfo? VerifiedNewApiSite { get; private set; }
    public NewApiSiteSession? NewApiSession { get; private set; }
    public NewApiUserProfile? NewApiProfile { get; private set; }

    public SiteLoginDialog(Window? owner, Uri? scopedOrigin = null, IReadOnlyList<long>? scopedAccountIds = null)
    {
        _scopedOrigin = scopedOrigin;
        InitializeComponent();
        Owner = owner;
        Title = scopedOrigin is null ? "添加 API 站点" : "连接 sub2api 受限密钥";
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
        if (scopedOrigin is null)
            Loaded += (_, _) => UrlBox.Focus();
        else
        {
            DialogHint.Text = "输入新密钥，继续查看这些账号的额度";
            UrlBox.Text = scopedOrigin.GetLeftPart(UriPartial.Authority);
            UrlBox.IsReadOnly = true;
            ScopedAccountIdBox.Text = string.Join("；", (scopedAccountIds ?? []).Select(id => id.ToString(CultureInfo.InvariantCulture)));
            ScopedAccountIdBox.IsReadOnly = true;
            Loaded += async (_, _) => await DetectSiteAsync();
        }
        Closed += (_, _) =>
        {
            _closed.Cancel();
            _closed.Dispose();
            PasswordBox.Password = "";
            AccessTokenBox.Password = "";
            ScopedKeyBox.Password = "";
        };
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_detected is null) return;
        ResetDetection();
    }

    private void ResetDetection()
    {
        _detected = null;
        _pendingTempToken = null;
        _pendingFlowToken = null;
        _newApiTokenMode = false;
        _sub2ScopedMode = false;
        _scopedRetryUntil = DateTimeOffset.MinValue;
        ScopedKeyBox.Password = "";
        if (_scopedOrigin is null) ScopedAccountIdBox.Text = "";
        VerifiedCard.Visibility = Visibility.Collapsed;
        LoginSection.Visibility = Visibility.Collapsed;
        NewApiModeSwitcher.Visibility = Visibility.Collapsed;
        TotpPanel.Visibility = Visibility.Collapsed;
        WebLoginButton.Visibility = Visibility.Collapsed;
        SubmitButton.Visibility = Visibility.Visible;
        SubmitButton.IsEnabled = false;
        TotpBox.Text = "";
    }

    private async void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_busy)
        {
            e.Handled = true;
            await DetectSiteAsync();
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

    private async void Verify_Click(object sender, RoutedEventArgs e) => await DetectSiteAsync();

    private void SwitchToPasswordMode_Click(object sender, RoutedEventArgs e)
    {
        _newApiTokenMode = false;
        _sub2ScopedMode = false;
        ScopedKeyBox.Password = "";
        ApplyDetectedLayout();
        if (_detected?.NewApiSite is { RecommendsWebLogin: false }) AccountBox.Focus();
    }

    private void SwitchToTokenMode_Click(object sender, RoutedEventArgs e)
    {
        _sub2ScopedMode = _detected?.Kind == DetectedSiteKind.Sub2Api;
        _newApiTokenMode = !_sub2ScopedMode;
        if (_sub2ScopedMode)
        {
            _pendingTempToken = null;
            TotpPanel.Visibility = Visibility.Collapsed;
            TotpBox.Text = "";
            PasswordBox.Password = "";
            ShowFeedback("请填写站点管理员提供的受限密钥和账号 ID。", isError: false);
        }
        ApplyDetectedLayout();
        if (_sub2ScopedMode) ScopedKeyBox.Focus();
        else AccessTokenBox.Focus();
    }

    private async Task DetectSiteAsync()
    {
        if (_busy) return;
        var raw = UrlBox.Text.Trim();
        if (!SiteAutoDiscovery.TryNormalizeOrigin(raw, out var origin, out var reason) || origin is null)
        {
            ShowFeedback(reason ?? "请输入有效的站点地址。", isError: true);
            return;
        }

        SetBusy(true, "正在自动识别站点类型…");
        var ct = _closed.Token;
        try
        {
            var result = await SiteAutoDiscovery.DetectAsync(origin, ct: ct);
            ct.ThrowIfCancellationRequested();
            if (_scopedOrigin is not null && (result.Kind != DetectedSiteKind.Sub2Api ||
                !Sub2Discovery.IsSameOrigin(_scopedOrigin, result.Sub2Site?.Origin)))
                throw new ApiException("未能重新验证原 sub2api 站点。");
            _detected = result;
            _pendingTempToken = null;
            _pendingFlowToken = null;
            _newApiTokenMode = false;
            TotpPanel.Visibility = Visibility.Collapsed;
            TotpBox.Text = "";

            if (result.Kind == DetectedSiteKind.Sub2Api && result.Sub2Site is { } sub2)
            {
                VerifiedSiteName.Text = sub2.DisplayTitle;
                DetectedTypeText.Text = "sub2api";
                VerifiedSiteMeta.Text = sub2.Origin.GetLeftPart(UriPartial.Authority) +
                    (string.IsNullOrWhiteSpace(sub2.SiteSubtitle) ? "" : " · " + sub2.SiteSubtitle);
                VerifiedCheckinPill.Visibility = Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(sub2.Version))
                {
                    VerifiedVersionText.Text = sub2.Version.StartsWith('v') ? sub2.Version : "v" + sub2.Version;
                    VerifiedVersionPill.Visibility = Visibility.Visible;
                }
                else VerifiedVersionPill.Visibility = Visibility.Collapsed;
                VerifiedCard.Visibility = Visibility.Visible;

                _sub2ScopedMode = _scopedOrigin is not null || sub2.BackendModeEnabled;
                LoginSection.Visibility = Visibility.Visible;
                WebLoginButton.Visibility = Visibility.Visible;
                ApplyDetectedLayout();
                if (_sub2ScopedMode)
                    ShowFeedback("请填写站点管理员提供的受限密钥和账号 ID。", isError: false);
                else if (sub2.RequiresCaptcha)
                    ShowFeedback("已识别为 sub2api 站点，该站开启了人机验证，请使用安全网页登录。", isError: false);
                else
                {
                    ShowFeedback("已识别为 sub2api 站点。可登录账号，也可用受限密钥查看指定账号的额度。", isError: false);
                    AccountBox.Focus();
                }
            }
            else if (result.Kind == DetectedSiteKind.NewApi && result.NewApiSite is { } newApi)
            {
                VerifiedSiteName.Text = newApi.DisplayTitle;
                DetectedTypeText.Text = "New-API";
                VerifiedSiteMeta.Text = $"{newApi.Origin.GetLeftPart(UriPartial.Authority)} · {newApi.Currency.UnitBadgeText}";
                VerifiedCheckinPill.Visibility = newApi.CheckinEnabled ? Visibility.Visible : Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(newApi.Version))
                {
                    VerifiedVersionText.Text = newApi.Version.StartsWith('v') ? newApi.Version : "v" + newApi.Version;
                    VerifiedVersionPill.Visibility = Visibility.Visible;
                }
                else VerifiedVersionPill.Visibility = Visibility.Collapsed;
                VerifiedCard.Visibility = Visibility.Visible;

                LoginSection.Visibility = Visibility.Visible;
                WebLoginButton.Visibility = Visibility.Visible;
                ApplyDetectedLayout();
                if (newApi.RecommendsWebLogin)
                    ShowFeedback("已识别为 New-API 站点，建议使用安全网页登录或访问令牌直连。", isError: false);
                else
                {
                    ShowFeedback("已识别为 New-API 站点，请输入用户名与密码，或切换访问令牌 / 安全网页登录。", isError: false);
                    AccountBox.Focus();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ApiException ex)
        {
            ResetDetection();
            ShowFeedback(ex.Message, isError: true);
        }
        catch (Exception)
        {
            ResetDetection();
            ShowFeedback("识别站点失败，请检查网址与网络连接。", isError: true);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                SetBusy(false);
                if (_sub2ScopedMode) ScopedKeyBox.Focus();
            }
        }
    }

    private void ApplyDetectedLayout()
    {
        if (_detected is null) return;

        if (_detected.Kind == DetectedSiteKind.Sub2Api && _detected.Sub2Site is { } sub2)
        {
            NewApiModeSwitcher.Visibility = _scopedOrigin is null ? Visibility.Visible : Visibility.Collapsed;
            PasswordModeTab.Style = (Style)FindResource(_sub2ScopedMode ? "GhostButton" : "PrimaryButton");
            TokenModeTab.Style = (Style)FindResource(_sub2ScopedMode ? "PrimaryButton" : "GhostButton");
            TokenModeTab.Content = "受限密钥";
            TokenLoginPanel.Visibility = Visibility.Collapsed;
            ScopedLoginPanel.Visibility = _sub2ScopedMode ? Visibility.Visible : Visibility.Collapsed;
            Step2Label.Text = _scopedOrigin is null ? "2. 选择连接方式" : "2. 输入新的受限密钥";
            WebLoginButton.Visibility = _sub2ScopedMode ? Visibility.Collapsed : Visibility.Visible;
            if (_sub2ScopedMode)
            {
                WebLoginNotice.Visibility = Visibility.Collapsed;
                PasswordLoginPanel.Visibility = Visibility.Collapsed;
                SubmitButton.Visibility = Visibility.Visible;
                SubmitButton.Content = _scopedOrigin is null ? "连接并添加" : "连接";
                return;
            }
            AccountLabel.Text = "邮箱";
            InputHint.SetPlaceholder(AccountBox, "输入登录邮箱");

            if (sub2.RequiresCaptcha)
            {
                WebLoginNoticeText.Text = "该站点开启了人机验证，请点击下方「打开安全网页登录」在内置网页中完成验证。";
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
                SubmitButton.Content = !string.IsNullOrEmpty(_pendingTempToken) ? "验证并登录" : "登录并添加";
                WebLoginButton.Style = (Style)FindResource("GhostButton");
                WebLoginButton.Content = "安全网页登录（OAuth / Passkey）";
            }
            return;
        }

        if (_detected.Kind == DetectedSiteKind.NewApi && _detected.NewApiSite is { } newApi)
        {
            ScopedLoginPanel.Visibility = Visibility.Collapsed;
            NewApiModeSwitcher.Visibility = Visibility.Visible;
            TokenModeTab.Content = "访问令牌";
            Step2Label.Text = "2. 选择连接方式（绝不保存密码）";
            PasswordModeTab.Style = (Style)FindResource(_newApiTokenMode ? "GhostButton" : "PrimaryButton");
            TokenModeTab.Style = (Style)FindResource(_newApiTokenMode ? "PrimaryButton" : "GhostButton");
            AccountLabel.Text = "用户名";
            InputHint.SetPlaceholder(AccountBox, "输入登录用户名");

            if (_newApiTokenMode)
            {
                WebLoginNotice.Visibility = Visibility.Collapsed;
                PasswordLoginPanel.Visibility = Visibility.Collapsed;
                TokenLoginPanel.Visibility = Visibility.Visible;
                SubmitButton.Visibility = Visibility.Visible;
                SubmitButton.IsEnabled = !_busy;
                SubmitButton.Content = "令牌连接并添加";
                WebLoginButton.Style = (Style)FindResource("GhostButton");
                WebLoginButton.Content = "安全网页登录";
                return;
            }

            TokenLoginPanel.Visibility = Visibility.Collapsed;
            if (newApi.RecommendsWebLogin)
            {
                WebLoginNoticeText.Text = newApi.TurnstileCheck
                    ? "该站点开启了 Turnstile 人机验证，请点击下方「打开安全网页登录」，或切换右上角「访问令牌」直连。"
                    : newApi.PasswordLoginEncryptionEnabled
                        ? "该站点开启了加密密码登录，请使用「安全网页登录」或「访问令牌」直连。"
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
                SubmitButton.Content = !string.IsNullOrEmpty(_pendingFlowToken) ? "验证并登录" : "登录并添加";
                WebLoginButton.Style = (Style)FindResource("GhostButton");
                WebLoginButton.Content = "安全网页登录（验证 / Passkey）";
            }
        }
    }

    private async void Submit_Click(object sender, RoutedEventArgs e) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (_busy || _detected is null) return;
        if (_detected.Kind == DetectedSiteKind.Sub2Api)
        {
            if (_sub2ScopedMode) await SubmitSub2ScopedAsync();
            else await SubmitSub2DirectAsync();
        }
        else if (_newApiTokenMode)
            await SubmitNewApiTokenAsync();
        else
            await SubmitNewApiPasswordAsync();
    }

    private async Task SubmitSub2ScopedAsync()
    {
        if (_detected?.Sub2Site is not { } site) return;
        if (DateTimeOffset.UtcNow < _scopedRetryUntil)
        {
            ShowFeedback("站点限制了查询频率，请稍后再试。", isError: true);
            return;
        }
        var key = ScopedKeyBox.Password.Trim();
        if (!SiteClient.IsScopedAccessKeyFormat(key))
        {
            ShowFeedback("请输入以 adm_sc_ 开头的管理员访问密钥。", isError: true);
            return;
        }
        if (!Sub2ScopedTargets.TryParse(ScopedAccountIdBox.Text, out var ids))
        {
            ShowFeedback($"请输入 1 到 {Sub2ScopedTargets.MaxAccounts} 个数字账号 ID，用逗号或分号隔开。", isError: true);
            return;
        }
        SetBusy(true, "正在读取指定账号的额度…");
        var ct = _closed.Token;
        long currentId = 0;
        try
        {
            using var client = new SiteClient(site.Origin);
            var usages = new Dictionary<long, AccountUsage>(ids.Length);
            foreach (var id in ids)
            {
                currentId = id;
                var usage = await client.GetScopedUsageAsync(site, id, key, ct);
                ct.ThrowIfCancellationRequested();
                usages.Add(id, usage);
            }
            DetectedKind = DetectedSiteKind.Sub2Api;
            VerifiedSub2Site = site;
            ScopedAccessKey = key;
            ScopedUsages = usages;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ApiException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                if (ex.StatusCode == 429)
                {
                    var delay = ex.RetryAfter ?? TimeSpan.FromSeconds(30);
                    _scopedRetryUntil = DateTimeOffset.UtcNow.Add(delay < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay);
                }
                ShowFeedback(ex.StatusCode is 401 or 403 or 429 ? ex.Message : $"账号 #{currentId}：{ex.Message}", isError: true);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        { if (!ct.IsCancellationRequested) ShowFeedback("连接超时或网络不可用，请稍后重试。", isError: true); }
        finally { if (!ct.IsCancellationRequested) SetBusy(false); }
    }

    private async Task SubmitSub2DirectAsync()
    {
        var site = _detected?.Sub2Site;
        if (site is null || site.BackendModeEnabled || _scopedOrigin is not null) return;

        using var client = new SiteClient(site.Origin);
        if (!string.IsNullOrEmpty(_pendingTempToken))
        {
            var code = TotpBox.Text.Trim();
            if (code.Length < 6) { ShowFeedback("请输入 6 位动态验证码。", isError: true); return; }
            SetBusy(true, "正在校验两步验证码…");
            try
            {
                var result = await client.Login2FAAsync(_pendingTempToken, code);
                if (result.Tokens is null) { ShowFeedback("登录未能获取会话令牌，请重试或改用安全网页登录。", isError: true); return; }
                await CompleteSub2Async(client, site, result.Tokens, result.User);
            }
            catch (ApiException ex) { ShowFeedback(ex.Message, isError: true); }
            catch (Exception) { ShowFeedback("网络连接失败，请稍后重试。", isError: true); }
            finally { SetBusy(false); }
            return;
        }

        var email = AccountBox.Text.Trim();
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
            if (result.Tokens is null) { ShowFeedback("登录响应缺少会话令牌，请改用安全网页登录。", isError: true); return; }
            await CompleteSub2Async(client, site, result.Tokens, result.User);
        }
        catch (ApiException ex) { ShowFeedback(ex.Message + " 若站点要求人机验证或第三方登录，可点击左下角「安全网页登录」。", isError: true); }
        catch (Exception) { ShowFeedback("网络连接失败，请检查网址与网络状态。", isError: true); }
        finally { SetBusy(false); }
    }

    private async Task SubmitNewApiTokenAsync()
    {
        var site = _detected?.NewApiSite;
        if (site is null) return;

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
            using var client = new NewApiClient(site.Origin);
            client.SetCurrency(site.Currency);
            var session = new NewApiSiteSession(
                _newApiTargetSiteId, site.Origin.ToString(), site.DisplayTitle, site.Version,
                NewApiAuthMode.AccessToken, AccessToken: token, UserId: userId);
            client.SetSession(session);
            var profile = await client.GetSelfAsync();
            CompleteNewApi(site, client.Session ?? session, profile);
        }
        catch (ApiException ex) { ShowFeedback(ex.Message, isError: true); }
        catch (Exception) { ShowFeedback("连接失败，请检查令牌、网络或尝试填写用户 ID。", isError: true); }
        finally { SetBusy(false); }
    }

    private async Task SubmitNewApiPasswordAsync()
    {
        var site = _detected?.NewApiSite;
        if (site is null) return;

        using var client = new NewApiClient(site.Origin);
        client.SetCurrency(site.Currency);

        if (!string.IsNullOrEmpty(_pendingFlowToken))
        {
            var code = TotpBox.Text.Trim();
            if (code.Length < 6) { ShowFeedback("请输入 6 位动态验证码或备用码。", isError: true); return; }
            SetBusy(true, "正在校验两步验证码…");
            try
            {
                var result = await client.VerifyLogin2FAAsync(_newApiTargetSiteId, site.DisplayTitle, site.Version, _pendingFlowToken, code);
                if (result.Session is null) { ShowFeedback("登录未能获取有效会话，请重试或改用安全网页登录。", isError: true); return; }
                var profile = result.User is { Role: not NewApiRole.Unknown } u ? u : await client.GetSelfAsync();
                CompleteNewApi(site, client.Session ?? result.Session, profile);
            }
            catch (ApiException ex) { ShowFeedback(ex.Message, isError: true); }
            catch (Exception) { ShowFeedback("网络连接失败，请稍后重试。", isError: true); }
            finally { SetBusy(false); }
            return;
        }

        var username = AccountBox.Text.Trim();
        var password = PasswordBox.Password;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            ShowFeedback("请填写用户名与登录密码。", isError: true);
            return;
        }

        SetBusy(true, "正在验证账号并识别管理员或普通用户身份…");
        try
        {
            var result = await client.LoginAsync(_newApiTargetSiteId, site.DisplayTitle, site.Version, username, password);
            if (result.RequiresVerification)
            {
                if (!result.SupportsTwoFactor)
                {
                    ShowFeedback("该账号要求 Passkey 等交互式验证，请点击左下角「安全网页登录」。", isError: true);
                    return;
                }
                _pendingFlowToken = result.FlowToken;
                TotpPrompt.Text = "该账号已开启两步验证，请输入 6 位动态验证码或备用码：";
                TotpPanel.Visibility = Visibility.Visible;
                SubmitButton.Content = "验证并登录";
                ShowFeedback("请输入验证器中的 6 位动态验证码完成登录。", isError: false);
                TotpBox.Focus();
                return;
            }
            if (result.Session is null) { ShowFeedback("登录响应缺少有效会话，请改用安全网页登录或访问令牌。", isError: true); return; }
            var profile = result.User is { Role: not NewApiRole.Unknown } u ? u : await client.GetSelfAsync();
            CompleteNewApi(site, client.Session ?? result.Session, profile);
        }
        catch (ApiException ex) { ShowFeedback(ex.Message + " 若站点开启人机验证，可点击左下角「安全网页登录」或使用访问令牌。", isError: true); }
        catch (Exception) { ShowFeedback("网络连接失败，请检查网址与网络状态。", isError: true); }
        finally { SetBusy(false); }
    }

    private async void WebLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _detected is null || _sub2ScopedMode) return;

        if (_detected.Kind == DetectedSiteKind.Sub2Api && _detected.Sub2Site is { } sub2)
        {
            var web = new LoginWindow(sub2.Origin, $"登录 {sub2.DisplayTitle}") { Owner = this };
            if (web.ShowDialog() != true || web.Session is not { } session) return;

            SetBusy(true, "已取得登录会话，正在识别管理员或普通用户身份…");
            try
            {
                using var client = new SiteClient(sub2.Origin);
                await CompleteSub2Async(client, sub2, session, null);
            }
            catch (ApiException ex) { ShowFeedback("身份核对失败：" + ex.Message, isError: true); }
            catch (Exception) { ShowFeedback("读取账号信息失败，请重试。", isError: true); }
            finally { SetBusy(false); }
            return;
        }

        if (_detected.Kind == DetectedSiteKind.NewApi && _detected.NewApiSite is { } newApi)
        {
            var web = new NewApiLoginWindow(newApi.Origin, _newApiTargetSiteId, newApi.DisplayTitle, newApi.Version) { Owner = this };
            if (web.ShowDialog() != true || web.Session is not { } session) return;
            CompleteNewApi(newApi, session, web.Profile);
        }
    }

    private async Task CompleteSub2Async(SiteClient client, Sub2PublicSiteInfo site, SessionTokens tokens, Sub2UserProfile? knownUser)
    {
        client.SetTokens(tokens);
        var profile = knownUser;
        if (profile is null || profile.Role == Sub2Role.Unknown)
            profile = await client.GetCurrentUserAsync();

        DetectedKind = DetectedSiteKind.Sub2Api;
        VerifiedSub2Site = site;
        Sub2Tokens = client.Tokens ?? tokens;
        Sub2Profile = profile;
        PasswordBox.Password = "";
        DialogResult = true;
        Close();
    }

    private void CompleteNewApi(NewApiPublicSiteInfo site, NewApiSiteSession session, NewApiUserProfile? profile)
    {
        DetectedKind = DetectedSiteKind.NewApi;
        VerifiedNewApiSite = site;
        NewApiSession = session;
        NewApiProfile = profile;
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
        AccountBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
        TotpBox.IsEnabled = !busy;
        AccessTokenBox.IsEnabled = !busy;
        UserIdBox.IsEnabled = !busy;
        ScopedKeyBox.IsEnabled = !busy;
        ScopedAccountIdBox.IsEnabled = !busy;
        PasswordModeTab.IsEnabled = !busy && _detected?.Sub2Site?.BackendModeEnabled != true;
        TokenModeTab.IsEnabled = !busy;
        WebLoginButton.IsEnabled = !busy;
        SubmitButton.IsEnabled = !busy && _detected is not null &&
            (_sub2ScopedMode || _detected.Sub2Site?.BackendModeEnabled != true);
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
