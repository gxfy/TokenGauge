# 通用 New-API 接口契约参考

更新日期：2026-12-07。基于 `QuantumNous/new-api`（`AGPL-3.0`，仅净室参考公开 HTTP REST 接口契约，不复用源码、图标或前端素材）整理。真实站点的多认证方式、续期轮换、分页字段、Turnstile 门控与签到到账仍需用户在真实部署上联调复核。

## 站点指纹验证（登录前只读探测）

在发送任何账号密码、Cookie 或访问令牌前，`NewApiDiscovery.ProbeAsync` 按顺序校验：

1. 地址规范化：远端强制 HTTPS；仅本机 `localhost` / `127.0.0.1` / `[::1]` 允许 HTTP 调试；拒绝空白、控制字符、URL 内嵌账密与跨源重定向。
2. `GET /api/status`（上限 256 KiB，不跟重定向）：需返回标准 `{"success":true,"data":{...}}` 并命中至少 5 个 New-API 公开特征字段（如 `system_name`、`version`、`start_time`、`quota_per_unit`、`server_address`、`display_in_currency`、`quota_display_type`、`turnstile_check`、`password_login_enabled`、`register_enabled`、`email_verification`、`checkin_enabled`、`github_oauth`、`linuxdo_oauth`、`passkey_login`），且包含 `system_name` 或 `version`。
3. 同步解析站点计费换算（`quota_per_unit`、`display_in_currency`、`quota_display_type`、`usd_exchange_rate`、`custom_currency_symbol`、`custom_currency_exchange_rate`）、API 端点列表（`server_address` + `api_info`）与能力标识（`checkin_enabled`、`turnstile_check`、`password_login_enabled`、`password_login_encryption_enabled`）。

## 三合一认证与会话兼容

| 方式 | 机制与路径 | 说明 |
| --- | --- | --- |
| 账号密码直连 + 2FA | `POST /api/user/login` → 可选 `POST /api/user/login/2fa` | 新版返回 `access_token` + `Set-Cookie: new_api_refresh`（HttpOnly）；经典版返回 `Set-Cookie: session` + 用户对象。支持 `require_verification` / `flow_token` / `twofa` 挑战。 |
| 受控同源网页登录 | 独立临时 WebView2 打开 `<origin>/login` | 严格锁定同源；读取 `/api/user/auth/refresh` 作用域下的 `new_api_refresh` 并换取新版令牌，或读取根路径 `session` Cookie 并经 `GET /api/user/self` 核验后立即清空临时配置。适用于 Turnstile、加密密码登录与 Passkey。 |
| 访问令牌直连（PAT） | `Authorization: Bearer <token>` + 可选 `New-Api-User: <id>` | 支持系统访问令牌直连，适用于仅启用第三方 OAuth 或自定义网关鉴权的站点。 |
| 新版会话续期与退出 | `POST /api/user/auth/refresh` / `POST /api/user/auth/logout` | 携带同源 `Origin` 请求头（满足 `SessionCookieOriginGuard`）与 `Cookie: new_api_refresh=...`，串行轮换并原子加密落盘；退出时尽力吊销并清除本地凭据。 |

## 只读监控与受控交互接口

所有查询均按 `GET` 只读调用；严禁调用渠道/用户/令牌/订阅/系统设置的增删改及上游渠道密钥接口（`POST /api/channel/:id/key`）。分页统一使用 1 基 `p` 与 `page_size`（兼容 `{items, total, page, page_size}` 及早期版本平铺数组）。

| 角色范围 | 方法与路径 | 用途 |
| --- | --- | --- |
| 管理员（`role >= 10`） | `GET /api/channel/` & `/api/channel/search` | 渠道健康、延迟、上游余额、分组与模型只读展示（不读取渠道 `key`） |
| 管理员（`role >= 10`） | `GET /api/user/` & `/api/user/search` | 全站用户额度与状态只读分页 |
| 管理员（`role >= 10`） | `GET /api/data/` | 今日全站消耗、Tokens、请求量与模型排行 |
| 管理员（`role >= 10`） | `GET /api/group/` & `/api/user/self/groups` | 站点分组与计费倍率只读列表 |
| 管理员（`role >= 10`） | `GET /api/log/` | 全站日志只读分页 |
| 管理员 & 普通用户 | `GET /api/user/self` | 当前身份、角色、余额与累计用量 |
| 管理员 & 普通用户 | `GET /api/token/` & `/api/token/search` | 个人 API 令牌只读分页（界面默认掩码展示） |
| 管理员 & 普通用户 | `POST /api/token/{id}/key` | 仅在用户点击「复制 Key」时按需读取完整密钥并写入剪贴板（自动补齐 `sk-` 前缀），不落盘也不写日志 |
| 管理员 & 普通用户 | `GET /api/subscription/self` & `/api/subscription/plans` | 我的订阅进度与套餐名称（不支持订阅的旧版本优雅降级） |
| 管理员 & 普通用户 | `GET /api/data/self` & `GET /api/log/self` | 个人今日汇总与使用日志只读分页 |
| 管理员 & 普通用户 | `GET /api/user/checkin` & `POST /api/user/checkin` | 每日签到状态核对与手动/定时签到。若站点 `turnstile_check == true`，绝不绕过人机验证，明确引导前往网页端；执行 `POST` 前必须先只读核对并原子落盘 DPAPI 日账（`newapi-checkin-journal.bin`），自动计划默认关闭且遇到不明结果不循环重发。 |

定时计划按北京时间运行。站点使用自身业务日期，两种日期分别记录。签到前重新核对账号和站点状态，只有站点明确返回未签到时才允许提交。日账按站点来源和账号去重，移出监控后继续保留。结果待核对时，自动计划跳过，手动重试先查询站点状态。渠道健康只统计已读取的页面，并标明核对范围。

## 待实机联调范围

- 新版（Bearer + `new_api_refresh` + `Origin` 续期）与经典版（`session` Cookie + `New-Api-User`）真实 New-API 部署的登录、2FA、Turnstile 网页登录与访问令牌直连。
- 不同货币换算配置（USD / CNY / 自定义汇率 / 按额度）、按需复制完整 Key、订阅进度、渠道健康统计及每日手动/定时签到到账。
