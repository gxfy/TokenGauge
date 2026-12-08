# TRAE、WorkBuddy 与豆包每日积分接入调研

以下豆包直领路径仅供查阅旧版行为。豆包[活动规则](https://lf3-cdn-tos.draftstatic.com/obj/ies-hotsoon-draft/incentive-campaign-rules/f7f2c423-c770-44e7-9be4-bd67a28f074e.html)要求从官方客户端参与。2026-11-27 实测，普通浏览器访问活动页时提示仅支持豆包电脑版。TokenGauge 的手动签到和定时计划都会按需打开客户端活动页，通过 Windows UI Automation 调用签到按钮并查询状态，再关闭本次打开且可明确识别的独立活动窗口。资格查询的版本号按官网格式编码，3.42.2 对应 34202。用户反馈的 710010702 具体含义及客户端失败的因果关系仍未确认。

核对日期：2026-11-16 至 2026-11-17。用户已确认范围为 TRAE 国内版、WorkBuddy 国内版与豆包电脑版。本文记录已实现候选的接口依据及真实联调缺口，不代表完整真实账号验证通过。

## 结论与证据边界

三家均找到客户端接口的公开原始实现，可以作为不每天启动三个客户端的接入依据：用户首次建立登录会话，由 TokenGauge 直接查询状态、领取当天可领奖励并刷新额度。三家的登录续期、当前活动资格和用户实际版本仍需联调；本次没有查到它们面向第三方承诺兼容的公开签到 API 文档。

只核对官方说明和公开源码，没有登录用户账号、读取三个 App 的本地凭据，也没有发出领取或模型生成请求。参考源码仅按固定公开提交核对，不保留下载副本，也不引入第三方程序作为运行依赖。

| 产品 | 已找到的能力 | 接入时要保留的区别 |
| --- | --- | --- |
| TRAE 国内版 | 查询签到状态、领取签到积分、读取权益包与使用量 | 基础积分和签到奖励分开；识别到期、账号已领及设备已领状态；关注账号体系迁移 |
| WorkBuddy 国内版 | 网站授权登录、签到状态与领取、资源摘要及积分包明细 | 基础、奖励和加油包分别统计，奖励到账总额不能替代当前剩余；登录与账单域名存在迁移兼容 |
| 豆包电脑版 | 登录会话、活动任务状态、每日奖励领取、订阅额度总览 | 从服务端活动中识别每日签到任务；分别展示 5h/7d/1m 等窗口和奖励额度，不把窗口额度相加 |

“不每天打开 App”仍需要有效会话；首次连接以及会话失效时需要用户登录。研究目标只包含本人账号当前可领取的每日免费奖励，不包含多账号切换、设备轮换、邀请任务、消费任务或奖励资格绕过。

## 官方规则与近期变更

- TRAE 官方套餐说明明确包含每日签到赠送积分，积分数量及有效期随套餐和规则变化，产品不写死网上教程中的固定数值。
- TRAE 官方账号升级通知说明：**2026 年 11 月 18 日起**，国内版个人账号将升级为豆包飞书账号，原有数据和积分权益保留；手机号是否一致会影响账号关联方式。2026-11-16 尚不能把旧脚本当成升级后已兼容；应核对用户实际账号体系与客户端版本，防止关联到另一账号。
- WorkBuddy 官方文档区分套餐基础、套餐赠送、购买和平台奖励积分，个人中心可查看剩余和消耗明细；Buddy One 关联产品还可能共享同一份余额。每日领取数量与期限以当前账号页面和接口为准。
- 豆包本次找到的是原始实现中的活动与订阅契约，未获得官方对这些第三方调用方式的兼容承诺；领取资格和活动标识必须以实际响应核对。

## 候选接口与认证

以下路径来自已读取的公开原始实现，均为待联调候选，不是官方开放接口文档。HTTP 方法由具体契约确定，POST 也可能是只读查询，不能仅按方法判断是否有副作用。

### TRAE 国内版

参考实现区分两个固定 API 来源：授权码兑换、登录引导和账号查询使用 `https://api.trae.cn`，刷新令牌使用 `https://api.trae.com.cn`；网站为 `https://www.trae.cn`，请求携带登录令牌和设备关联信息。两者不能合并成同一主机加路径。

| 用途 | 候选路径 |
| --- | --- |
| 签到状态 | `/trae/api/v2/ug/checkin_credits/status` |
| 领取签到积分 | `/trae/api/v2/ug/checkin_credits/claim` |
| 权益及使用量 | `/trae/api/v2/pay/ide_user_ent_usage` |
| 套餐状态 | `/trae/api/v2/pay/ide_user_pay_status` |
| 授权引导 | `/cloudide/api/v3/trae/GetLoginGuidance` |
| 登录后读取用户信息 | `/cloudide/api/v3/trae/GetUserInfo` |

TokenGauge 向 `api.trae.cn` 发送用户信息请求，使用 `x-cloudide-token` 和正文 `{ ReqSource: "IDE", IDEVersion, GetUIDFusionInfo: true }`。v2 积分和签到请求使用 `Authorization: Cloud-IDE-JWT`。

公开实现包含网站授权、回调、令牌交换及续期；授权码换码时为本次请求生成设备密钥对，国内版续期还绑定设备证明，因此不是保存任意 token 后永久使用。优先验证独立授权流程；遇到需要客户端初始化信息时，只核对必要的版本/关联信息，设备迁移只使用已安装 TRAE storage.json 的设备 ID属性名，不使用、不持久化或输出键值里的账号令牌。账号已领、设备已领、活动未开和登录过期分别显示。

2026-11-16 针对用户反馈核对官方授权页的公开脚本 `static/js/async/authorization/page.f3f2728ac7.js`：页面用 `^http://127\.0\.0\.1:(\d+)/authorize$` 校验回调，多加随机路径会在登录前进入错误页。适配器采用精确 `/authorize`，保留随机预留端口、独立 PKCE 和来源匹配；在打开授权页前先用本次 `loginTraceID` 调用 `GetLoginGuidance`，换码请求固定走 `api.trae.cn`；不为修复此错误更换本机设备身份或签名密钥。

换码与续期正文按公开契约保留 `ClientID`、`AuthCode`、`CodeVerifier`、`DeviceInfo`、`IDEVersion` 及嵌套字段的原始大小写。`JsonContent.Create` 的默认 Web 命名策略会把这些属性改成小写开头；TRAE 使用独立序列化选项，回归检查实际 HTTP 正文及 PKCE 一致性，其他平台维持原有行为。错误诊断只从固定路径提取有限长度的数字业务码/标准码，错误正文最多读取 16 KiB，不显示任意服务端消息。

积分及签到接口与 OAuth 的 `Result` 格式不同：公开实现直接从响应根读取 `user_entitlement_pack_list`、`checked_in` / `did_checked_in` / `enable` 和 `received_credits`，成功响应不要求含 `code/data`。适配器据这些字段识别平铺响应，同时保留已有明确成功的 `code/data` 格式；先检查非成功业务码及 `ResponseMetadata.Error`，空白或未知查询结构不显示成成功。查询带固定的 TRAE 官网 Origin/Referer；失败提示区分积分读取、签到状态读取和每日领取，只显示短数字业务码，不回显服务端消息。

2026-11-17 进一步核对 cockpit-tools 固定提交 `22eb4df0b05f6395559b41a648da39e566e9e66b` 的原始请求：签到状态和领取正文均为 `{"req_source":1}`，并带 `x-app-type: trae`、`x-user-region: cn`。TokenGauge 补齐这些普通客户端元数据，保留既有设备与密钥，不切换来源或自动重发领取。该实现另区分业务码 1001（会话）和 9074（拒绝）；TokenGauge 仅映射固定说明及数字码，不能从 9074 单独推断拒绝原因。根目录未发现许可文件，因此只核对协议事实，不复制业务代码、不引入该程序或其依赖。

当日领取后的错误旧版只保留通用说明，刷新会覆盖即时提示；无法恢复已经丢失的业务码。新版日账增加可选的安全诊断，区分领取发送与领取后状态核对，保存错误类别、HTTP 状态和最多 12 位数字业务码，不保存服务端消息。刷新和重启保留原因，网站确认后清除当前错误；旧日账没有该字段仍保留原尝试，按当前资格判断手动重试。

2026-11-17 用户已反馈登录及积分查询可用。使用 TokenGauge 自身已保存连接进行只读核对，网站当日账号/设备签到均为 false、活动 enable=true；补齐请求元数据后的状态查询同样返回成功及上述资格。没有再次领取，也没有将参数缺失推断为已证实的唯一失败原因；实际领取和到账仍待用户验证。

2026-11-18 对照本机安装的 TRAE CN `3.4.20` 静态客户端 `resources/app/product.json` 与 `resources/app/out/main.js`，确认 IDE 额度请求使用 `/trae/api/v2/pay/ide_user_ent_usage`，正文包含 `require_usage=true` 与 `req_source=1`；签到状态和领取仍使用 `req_source=1`。该客户端的额度与签到请求使用 `Authorization: Cloud-IDE-JWT`、`x-device-brand` 取本机 `deviceModel`、`x-device-type` 取系统名、`x-os-version` 取系统产品名及当前 `x-app-version`，不带网页 `Origin` / `Referer` 或旧版 `x-app-type` / `x-user-region`，这两类 v2 请求不带 `x-cloudide-token`。TokenGauge 已同步当前版本、本机系统设备字段和上述请求头边界，并从已安装 TRAE `storage.json` 的 `iCubeAuthInfo://icube-dc:<id>` 属性名提取官方本机设备 ID，不使用、不持久化或输出键值令牌；旧占位或工具生成 ID迁移时保留密钥。真实领取仍需用户复测，离线通过不代表 9074 已解决。

### WorkBuddy 国内版

参考实现以 `https://www.codebuddy.cn` 建立登录，兼容 `https://www.workbuddy.cn` 的账单来源。应逐个核对并固定允许的认证与账单来源，不能把令牌跟随任意重定向。

| 用途 | 候选路径 |
| --- | --- |
| 建立授权状态、领取登录结果 | `/v2/plugin/auth/state`、`/v2/plugin/auth/token` |
| 签到状态 | `/v2/billing/meter/checkin-activity-status`，存在旧版 `checkin-status` 路径 |
| 每日领取 | `/v2/billing/meter/daily-checkin`，存在无 `/v2` 的旧路径 |
| 当前适配器读取资源并完整分页 | `/v2/billing/meter/get-user-resource` |
| 公开实现另有资源摘要（本轮未采用） | `/billing/meter/get-user-resource-summary` |
| 公开实现另有付费/免费积分包明细（本轮未采用） | `/billing/meter/get-user-resource-paid-packages`、`/billing/meter/get-user-resource-free-packages` |

首次连接可验证网站授权与轮询结果的方式，后续使用专属会话。积分计算需结合包状态、剩余、期限和去重；不能只把“累计签到赠送”作为余额。兼容路径只在明确未处理请求的情形考虑；超时或结果不明不改路径补发领取。

### 豆包电脑版

参考实现使用固定来源 `https://www.doubao.com` 的已登录 Cookie，活动与额度请求通过直接 HTTP 客户端完成。不是火山方舟 API Key，也不需要每天发送聊天请求。

| 用途 | 候选路径 |
| --- | --- |
| 本人身份 | `/passport/account/info/v2/` |
| V3 活动资格 | `/biz/get_campaign/v3/status/` |
| 当前活动入口信息 | `/alice/user/launch` |
| 活动详情 | `/alice/ug/campaign/v3/detail/`，另有旧版 `/alice/ug/campaign/list/` |
| V3 每日签到 | `/alice/ug/campaign/landing/checkin` |
| 其他活动奖励 | `/alice/ug/campaign/item/reward/claim/` |
| 订阅/额度总览 | `/alice/commerce/sale/subscription/overview/` |
| 套餐展示信息 | `/alice/commerce/sale/subscription/entry/config/` |

`/alice/user/launch` 是读取客户端启动信息的 HTTP 路径，不是在本机启动豆包进程；是否会同时记录访问状态仍需联调。活动组与每日任务标识从响应获取，不能写死旧活动编号或按中文任务名猜测；没有明确的每日签到结构与可领状态时停止。奖励受理后再查任务和额度，不把普通成功回执等同到账。

当前网页入口的 V3 每日签到任务使用 `/alice/ug/campaign/landing/checkin`，请求体发送详情活动组作为 `scene`，成功回执要求 `data.checked_in=true`。其他明确的活动奖励继续使用 `/alice/ug/campaign/item/reward/claim/`：有任务 ID 时发送 `task_id`；直接奖励时发送空 `task_id` 加响应中的 `campaign_group_code` / `campaign_item_code`。不把 V3 每日签到的 `scene` 当作普通奖励的 item。当日未确认记录不再锁定整天，用户可在重新核对为可领后手动重试；实际请求与到账仍待用户对照。

首次连接优先使用 TokenGauge 内的独立 WebView2 登录配置，由用户完成本站验证，只收集该集成必需的本站会话。国内版与其他版本的 Cookie、请求参数和域名不混用。公开实现包含客户端版本及请求元数据，具体必要字段仍需核对。

2026-11-17 对照已安装客户端的静态程序资源，仅核对协议事实，不读取用户配置、凭据或日志，也不执行外部代码。TRAE 的 main.js 使用 req_source=1、本人令牌和固定设备元数据；与当时请求形态未发现足以解释 9074 的确定差异，不能据该码认定风控原因。豆包静态奖励模块确认 V3 每日按钮调用 landing/checkin，直接奖励继续使用 item/reward/claim，嵌套 biz_error.code 0/4/6 表示受理；客户端通用参数包含 device_id、web_id 及 fp=verify_设备ID。

本次只读核对 TokenGauge 自身保存会话：TRAE 账号/设备均未签到且活动开启，豆包每日项为 direct reward、task_status=1、未签到；旧豆包会话没有 DeviceId/WebId。缺少字段尚未证实是拒绝根因。修复登录捕获：只从当前独立 WebView2 的本站请求读取数字标识，不从原 App 提取，也不自行生成；旧连接需用户主动重新连接后才可能补齐。

响应成功规则分别处理：passport 本人身份要求 `message=success` 和有效账号标识；Alice 额度及启动查询要求 `code=0`，`/alice/ug/` 活动接口另接受 `code=200`，不使用 passport 的 message 规则。缺失或非法业务码不当作成功。此差异已用模拟 HTTP 回归；仍需用户核对真实登录后的额度和当前活动。

旧适配器在包装 HTTP/顶层错误或拒绝嵌套领取回执时丢失业务码，无法恢复已经丢失的那次原因。现保留安全数字业务码，拒绝缺失/非法的 biz_error，失败记录可区分顶层错误与领取回执拒绝；任意服务端消息仍不回显或持久化。这是诊断和回执边界修复，尚不能宣称解决了真实领取拒绝。

## TokenGauge 当前候选

### 独立页面与任务栏

按用户确认，新增 TRAE监控、WorkBuddy监控、豆包监控三个页面，放在显示设置上方，共用页面外壳，每家保留独立登录和自动领取开关：

- 显示账号、连接状态、今日可领/已领/结果待核对、最近成功时间。
- 显示可用积分、基础/奖励/加油包或各时间窗口，附最近到期/重置时间；未知为 `—`，查询失败保留旧值并标旧数据。
- 提供“连接账号”“刷新积分”“领取今日积分”和自动领取时间。先验证手动连接、查询与领取，再开放定时执行。
- 主界面隐藏后继续运行；程序退出或电脑关机时不执行，恢复时只核对当天。
- 每家有独立任务栏轮播开关，延续现有 5 秒轮换和悬停逐行展示。TRAE/WorkBuddy 显示积分，豆包按实际返回单位显示，不将不同窗口合成一个总数。

### 模块落点

复用现有 HTTP 边界、取消、存储和展示规则，新增独立积分编排。

```text
src/TokenGauge.Core/
  Domain/Credits.cs
  Integrations/TraeCn/
  Integrations/WorkBuddy/
  Integrations/DoubaoDesktop/
src/TokenGauge/
  Application/CreditHub.cs / CreditMonitor.cs
  Features/Credits/
  Infrastructure/Storage/CreditStorage.cs
```

以上模块已落地；另有 Integrations/Credits/ 负责固定来源 HTTP、认证及续期。基础模型保留 Provider、账号 ID、积分桶/窗口、当前剩余、总量、到期/重置、查询时间和领取状态；每日奖励数量以接口返回为准。

根允许来源、产品、架构、数据模型和模块地图已同步。三个提供方各用独立的当前用户 DPAPI 会话文件，不与站点监控凭据混用，不保存密码、完整响应或本地 App 凭据副本。

### 每日执行与验证

1. 查询本人身份、当前余额和当天领取状态，确认业务日期及可领资格。
2. 以“提供方 + 本人账号 + 业务日期 + 每日奖励”生成本机执行记录，发送前保存。
3. 发送当前明确免费的每日奖励领取请求；不自动完成其他任务或发送模型请求。
4. 再查询签到状态及余额；失败不锁定整天，结果不明先只读核对。网站明确仍可领且未确认已领时允许用户手动重试，重试前再次查询并保存各次记录；自动计划不循环补发。按提供方分别处理过期登录、设备已领、活动不可用和限流。
5. 三家互相隔离，一家失败不阻塞其他积分与原账号监控；刷新间隔先以较低频率验证，不按任务栏轮换频率发请求。

本轮三个页面和客户端均已实现离线候选：TRAE 使用独立 PKCE 和固定本机设备身份，WorkBuddy 使用网站授权轮询，豆包只提取本次 WebView 的必要本站 Cookie。自动领取与积分轮播默认关闭，刷新默认 10 分钟。TRAE 使用公开契约中的客户端 ID/版本元数据，并只从已安装 TRAE `storage.json` 的设备 ID属性名读取官方本机设备标识，不使用、不持久化或输出键值令牌；新账号体系和该元数据是否仍被服务端接受待验。WorkBuddy 当前走完整分页的通用资源接口，没有合并公开实现的摘要与付费/免费明细，需真实对照确认国内版是否覆盖全部积分包。

离线测试已覆盖到期包排除/去重、窗口与奖励分离、零与未知、已签到、资格未知、超时待核对、发送前写盘、核对后手动重试、重启和换会话保留记录。真实验收还需在三个 App 关闭时，确认领取成功、余额与客户端一致、翌日可领及会话续期；不能把离线测试当作到账证据。具体记录见 [构建记录](../../agent/notes/build.md)。

## 来源

- [TRAE 官方套餐说明](https://docs.trae.cn/ide_plans-and-billing)：签到积分、套餐及有效期规则。
- [TRAE 官方账号升级通知](https://docs.trae.cn/ide_important-notice-for-trae-account-upgrade-and-integration)：11 月 18 日起国内版个人账号升级为豆包飞书账号。
- [WorkBuddy 官方积分说明](https://www.workbuddy.cn/docs/workbuddy/Buddy-One/Credits)：积分分类、共享、有效期与个人中心明细。
- [EchoBird 原始仓库](https://github.com/edison7009/EchoBird/tree/98108628091d542bc5c0fbad8469cb3d9e9cd8b3)：本次读取并固定源码提交 `98108628091d542bc5c0fbad8469cb3d9e9cd8b3`。已核对根许可证为 MIT；本方案独立实现，未复制其业务代码进入生产目录。
- [TRAE 状态、领取及额度实现](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/trae_accounts/quota.rs)、[登录与续期](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/trae_accounts/oauth.rs)。
- [TRAE 签到请求元数据补充](https://github.com/jlcodes99/cockpit-tools/blob/22eb4df0b05f6395559b41a648da39e566e9e66b/src-tauri/src/modules/trae_account_token_injection.rs)：仅核对 req_source、国内版请求头与业务码，不复制其实现。
- [WorkBuddy 签到及积分实现](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/workbuddy_credits.rs)、[独立授权实现](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/workbuddy_accounts.rs)。
- [豆包每日奖励实现](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/doubao_accounts/rewards.rs)、[订阅接口](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/doubao_accounts/api.rs)、[额度解析](https://github.com/edison7009/EchoBird/blob/98108628091d542bc5c0fbad8469cb3d9e9cd8b3/src-tauri/src/services/doubao_accounts/quota.rs)。
