# 通用 sub2api 接口契约参考

更新日期：2026-12-07。基于 `Wei-Shaw/sub2api`（`LGPL-3.0`，仅净室参考公开 HTTP 接口契约，不复用源码或素材）的公开接口整理。真实账号的各分页接口与续期行为仍需用户登录后联调复核。

## 站点指纹验证（登录前只读探测）

在发送任何账号密码或令牌前，`Sub2Discovery.ProbeAsync` 按顺序校验：

1. 地址规范化：远端强制 HTTPS；仅本机 `localhost` / `127.0.0.1` / `[::1]` 允许 HTTP 调试；拒绝空白、控制字符、URL 内嵌账密与跨源重定向。
2. `GET /api/v1/settings/public`（上限 256 KiB，不跟重定向）：需返回标准 `{"code":0,"data":{...}}` 并命中至少 5 个 `sub2api` 公开配置特征键（如 `site_name`、`version`、`api_base_url`、`registration_enabled`、`totp_enabled`、`turnstile_enabled`、`backend_mode_enabled`、`subscription_enabled`、`table_default_page_size`、`server_timezone`）。
3. 交叉健康校验：`GET /health` 返回 `status = "ok"`，或 `GET /setup/status` 返回标准 `{"code":0,"data":{"needs_setup":...}}`。
4. 若站点开启 `backend_mode_enabled`，不走普通账号登录；若开启 Turnstile / 腾讯 / 阿里云验证码，引导使用锁定至已验证同源的内置 WebView2「安全网页登录」。受限密钥不使用网页登录。

## 认证与身份识别

| 用途 | 方法与路径 | 说明 |
| --- | --- | --- |
| 邮箱密码直连登录 | `POST /api/v1/auth/login` | 返回 `access_token` / `refresh_token` / `expires_in` / `user`，或 `{requires_2fa, temp_token, user_email_masked}` |
| 两步验证登录 | `POST /api/v1/auth/login/2fa` | 提交 `{temp_token, totp_code}` 换取会话 |
| 受控网页登录兜底 | `GET /login`（WebView2 锁定同源） | 适配人机验证、OAuth 与 Passkey；读取 `localStorage` 中的 `auth_token` / `refresh_token` / `token_expires_at` 后立即清理临时配置 |
| 令牌续期 | `POST /api/v1/auth/refresh` | 串行刷新并原子持久化新令牌 |
| 退出登录 | `POST /api/v1/auth/logout` | 尽力通知服务端并清除本地对应站点会话 |
| 当前身份与角色 | `GET /api/v1/auth/me` | 根据 `role`（`admin` / `user`）自动切换管理员视图与普通用户视图 |
| 受限密钥连接 | `GET /api/v1/admin/accounts/{id}/usage` | 仅对同源请求发送 `x-api-key`；不请求身份、列表或强制刷新，不自动跳转或降级 |

受限模式参考[上游管理员访问密钥文档](https://github.com/Wei-Shaw/sub2api/blob/main/docs/admin-api-keys.md)。使用 `adm_sc_` 格式检查来拒绝旧式全权密钥；新版全权密钥的格式相同，无法靠前缀判断权限。站点管理员应只授权分组及账号类型规则中的 `accounts.usage.read`。同一接口也可能返回其他额度或状态字段，TokenGauge 仅提取 5h / 7d 窗口、重置时间及必要错误状态。

## 只读监控接口（仅 GET，绝不调用写接口）

| 角色范围 | 方法与路径 | 用途 |
| --- | --- | --- |
| 管理员 | `GET /api/v1/admin/dashboard/stats` | 站点账号健康、今日请求/Tokens/成本、RPM/TPM |
| 管理员 | `GET /api/v1/admin/accounts?page=&page_size=` | 全平台账号列表（OpenAI、Anthropic、Gemini、Grok 等）与并发容量 |
| 管理员 | `GET /api/v1/admin/accounts/{id}/usage` | 支持 5h/7d 周期窗口账号的剩余额度与重置时间 |
| 管理员 | `GET /api/v1/admin/users?page=&page_size=&search=` | 用户列表只读分页 |
| 管理员 | `GET /api/v1/admin/groups?page=&page_size=&search=` | 分组列表只读分页 |
| 管理员 | `GET /api/v1/admin/subscriptions?page=&page_size=` | 全站订阅只读分页 |
| 管理员 & 普通用户 | `GET /api/v1/usage/dashboard/stats` | 个人今日/总请求、Tokens、实付成本、活跃密钥数 |
| 管理员 & 普通用户 | `GET /api/v1/keys?page=&page_size=&search=` | 个人 API 密钥只读分页（界面默认掩码，支持一键复制） |
| 管理员 & 普通用户 | `GET /api/v1/subscriptions` & `/api/v1/subscriptions/progress` | 我的订阅列表与日/周/月额度进度合并 |
| 管理员 & 普通用户 | `GET /api/v1/usage?page=&page_size=&model=` | 个人使用记录只读分页（按需懒加载，避免触发重查询限流） |

## 待实机联调范围

- 真实管理员与普通用户账号在 `sub2api` 部署上的直连登录、2FA、人机验证网页登录、令牌续期与分页字段核对。
- 非 OpenAI 平台账号在 `/admin/accounts/{id}/usage` 端点上的响应表现。
