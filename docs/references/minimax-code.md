# MiniMax Code 打卡与额度接入调研

核对日期：2026-12-02。本文记录 MiniMax Code（中国版）官方开源仓库、社区 MIT 开源项目与 TokenGauge 独立实现的协议边界及待联调范围；未读取本机 `~/.minimax` 凭据，未执行真实账号登录、签到或模型调用。

## 官方支持与开源项目结论

- **官方仓库**：[MiniMax-AI/minimax-code](https://github.com/MiniMax-AI/minimax-code)（MIT，固定提交 `009354d72657d021b5b7492e1783f8fba702e9b6`）为 MiniMax 官方终端/桌面编程客户端，其文档明确区分 Token Plan / M Plan 订阅资源与按量付费 API Key；**官方暂未向第三方承诺长期兼容的公开每日签到 API 文档**，但官方客户端与社区项目均通过标准 **OAuth 2.0 设备码流程（RFC 8628 + PKCE）** 登录并调用带签名的云端账号与签到接口。
- **社区 MIT 开源参考（仅核对公开协议与字段契约，业务代码由 TokenGauge 独立编写）**：
  - [magpie-community/plugins](https://github.com/magpie-community/plugins)（MIT，固定提交 `3aa3b9729913173881eacb6550cbbe70cc601c56`，`packages/minimax/index.mjs`）：完整核对了中国版 OAuth 设备码授权、一次性刷新令牌轮换、签名账号接口（用户信息、会员/套餐、积分批次明细、M Plan 窗口与每日签到）。
  - [yetone/magpie](https://github.com/yetone/magpie)（MIT，固定提交 `ebac9bbc57fdf2a01a9da523680424e31ff14102`，`internal/provider/minimax_checkin.go`）：每日签到面板状态机与防重复逻辑。
  - [DewellNaa/ai-token-checkin-workers](https://github.com/DewellNaa/ai-token-checkin-workers)（MIT，固定提交 `86a668f5ea7098151c0a0fad374ba4d4fbfb2f61`，`workers/minimax-code/`）：无服务器 RFC 8628 设备码授权与自动续期签到实现。
  - [JochenYang/minimax-status](https://github.com/JochenYang/minimax-status)（MIT，固定提交 `b26f8c758c6ffcb8935c9607140e1a610e513dc8`，`cli/api.js`）：Open Platform Token Plan / Coding Plan 剩余额度与重置时间解析。

## 固定 HTTPS 来源与凭据隔离

- 仅向以下固定中国版 HTTPS 来源发送请求，禁用自动重定向与 Cookie：
  - `https://account.minimax.cn`：OAuth 2.0 设备码申请（`/oauth2/device/code`）与令牌获取/续期（`/oauth2/token`）。
  - `https://agent.minimaxi.com`：主账号/会员/积分明细/每日签到签名 API（只读查询在连接故障时可以回退一次 `https://agent.minimax.cn`。签到请求只发送一次）。
  - `https://www.minimaxi.com`：M Plan / Token Plan 窗口额度查询（`/backend/account/token_plan/remains_percent`，回退 `/v1/api/openplatform/coding_plan/remains`）与订阅标题查询。
- **一次性刷新令牌约束**：MiniMax 的 `refresh_token`（`mmort_...`）为单次轮换令牌，旧令牌被使用一次即失效；若与其他客户端共享本机 `~/.minimax` 会互相踢出登录。TokenGauge 使用独立的 OAuth 2.0 设备码授权，单独加密保存至 `credits-minimax-code-cn-session.bin`（DPAPI 当前用户范围），续期串行执行。轮换成功但保存失败时，保留内存会话并在下次操作前重试保存。

## 候选接口清单

| 用途 | 方法与路径 | 说明 |
| --- | --- | --- |
| 设备码申请 | `POST https://account.minimax.cn/oauth2/device/code` | `client_id=mcode-public`、`scope=agent.default`、`audience=agent-backend` + PKCE `S256`（2026-12-02 匿名现场探测返回 HTTP 200 及 `https://account.minimax.cn/oauth-authorize`） |
| 令牌轮询与续期 | `POST https://account.minimax.cn/oauth2/token` | 支持 `urn:ietf:params:oauth:grant-type:device_code` 与 `refresh_token`；仅 HTTP 400 `invalid_grant` 判定为登录失效 |
| 账号身份 | `GET /v1/api/user/info` | 提取 `realUserID`、昵称/邮箱 |
| 工作区与会员 | `POST /matrix/api/v1/user/get_user_extra_info`、`POST /matrix/api/v1/commerce/get_membership_info` | 提取 `has_token_plan`、`op_group_id`、套餐档位及总积分余额 |
| 订阅窗口额度 | `GET /backend/account/token_plan/remains_percent`（回退 `/v1/api/openplatform/coding_plan/remains`） | 按 `X-Group-Id` 解析 5h / 7d 及各模型窗口剩余百分比、次数与重置时刻 |
| 积分批次明细 | `GET /minimax-cloud/api/v1/credit/details` | 分页汇总未过期签到积分（`credit_type=2`）与购买积分（`credit_type=1`）及最近到期时间 |
| 7 天签到状态 | `GET /minimax-cloud/api/v1/signin/status` | 需携带 `timezone_id=Asia/Shanghai` 与签名头；`status=2` 可领、`3` 已领、`1/4` 不可领 |
| 领取每日签到 | `POST /minimax-cloud/api/v1/signin/claim` | 请求体 `{}`；`claim_result=1` 本次领取成功、`2` 今日已领；发送前落盘 `Sending`，发出后不自动重发 |

## 验证边界

- 2026-12-02 已对 `https://account.minimax.cn/oauth2/device/code` 执行不含任何账号凭据的匿名探测，确认返回 HTTP 200 与标准 RFC 8628 字段。
- 已用离线测试核对认证、令牌轮换、窗口解析、积分查询和签到。真实账号登录、续期、窗口数值与签到到账仍待核对。
