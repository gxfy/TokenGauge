# 数据模型与持久化语义

本文件定义当前模型与持久化契约。网站字段依据公开前端分析，真实响应仍待用户登录后对照验证。

## 账号与选择

| 模型 | 字段 | 语义 |
| --- | --- | --- |
| `AccountInfo` | `Id`、`Name`、`Platform`、`Type`、`Status`、`CurrentConcurrency`、`Concurrency`、`Plan`、`Groups` | 网站事实，仅复制展示所需字段 |
| `SelectedAccount` | `Id`、`Alias` | 本机勾选与简称；集合次序定义轮播顺序 |

网站名称只作展示；本机简称不回写站点。账号唯一身份使用 ID，不用邮箱或名称关联额度。账号查询成功但某 ID 消失时保留本地偏好，显示“账号已不可用”，不得把其他账号的额度移给它。查询失败不等于目录为空。

简称上限 40 个 Unicode 字素，空白回退到网站名；任务栏按可用宽度省略，悬停显示网站全名。容量来自 `current_concurrency / concurrency`，分子大于 0 且用户勾选、目录有效时才轮播。轮播间隔固定 5 秒，不持久化单独计时值。

悬停数据源默认包含全部 SelectedAccounts，不套用轮播条件；“sub2监控”悬停开关关闭时，悬停弹窗隐藏账号区域。本机简称在输入框失焦时提交，存储仍保留去重顺序与字素校验；正在编辑的文本不因查询或筛选被覆盖。

## 额度窗口

| 字段 | 类型 | 规则 |
| --- | --- | --- |
| `UsedPercent` | 有限浮点数 | 来源 `utilization`，百分数，合法范围 0～100 |
| `RemainingPercent` | 派生值 | `100 - UsedPercent`，不额外持久化 |
| `ResetsAt` | 可空 `DateTimeOffset` | 来源 `resets_at`，缺失或无法解析则未知 |
| `FiveHour` / `SevenDay` | 可空窗口 | 两个窗口独立；缺一个仍能显示另一个 |
| `FetchedAt` | UTC 时刻 | 本地成功接收响应的时间，不等于上游观测时间 |

`0` 是有效已用值，不能用真假判断将其当成缺失；`null`、空串、NaN、负数和超 100 值都不是合法额度。未经实证，不兼容猜测性的字段别名或将小数比例乘 100。

显示最多一位小数，保持 0% 和 100% 边界明确。API 没有提供余额、token 总量或请求总量时，不从百分比估算这些值。

## 查询状态

每个账号维护最近成功快照、最近尝试时刻、失败类别和当前加载状态。失败时不覆盖最近成功快照，也不更新其成功时间。

状态至少区分：未选择、等待首次刷新、加载、成功、部分窗口缺失、查询失败、旧数据、账号不可用、需登录/无权限。保留旧值时同时显示旧数据状态，不能只有绿条和百分比。

达到重置时刻不在本地自动改成满额；等待站点返回新窗口数据。排序和轮播也不能改写查询状态。

ResetCountdown 根据 ResetsAt 与本地 UTC 时刻计算，缺失为 `—`、到期为“待更新”；按天/小时、小时/分钟、分钟/秒或秒显示。只生成展示文本，不保存倒计时、不请求网站、不改变额度。

## 站点会话与多站点配置

sub2api 受限模式在加密会话中使用 `ScopedAccessKey` 和 `ScopedAccountIds` 替代登录令牌与用户身份。设置保存目标 ID 列表及账号勾选与简称；旧 `ScopedAccountId` 自动读为单项列表并保留原有连接。历史账密会话无需迁移。

多站点 sub2api 凭据统一保存在 `sub2-sessions.bin`（`List<Sub2SiteSession>`，当前 Windows 用户 DPAPI 加密）；每条记录绑定 `SiteId`、`Origin`、`SiteName`、`SiteVersion`、`Tokens`、`UserId`、`Email`、`Username` 与 `Role`（`Admin` / `User`），**不包含用户密码或被监控上游账号凭据**。

- 保存的多站点会话继续按来源匹配。旧版单站会话不记录来源，需重新添加站点并登录。已连接的积分平台可继续迁移。
- API 密钥仅在当前会话内存中保留完整值供用户一键复制到剪贴板，界面默认掩码展示，不写入日志或本地磁盘。
- 续期串行，令牌旋转后更新统一会话并原子保存；移除站点时清除对应站点令牌与配置。
- 解密失败、旧用户文件或未知格式均要求重新登录，不循环重试解密。

New-API 会话保存在 `newapi-sessions.bin`，记录监控 ID、来源、身份和对应认证方式的必要会话。签到日账独立保存在 `newapi-checkin-journal.bin`，按站点来源与账号区分，移出站点后保留，使用当前 Windows 用户 DPAPI 加密。详见 [New-API 接口契约](../docs/references/new-api.md)。

## 本机偏好

`settings.json` 顶层 `SchemaVersion = 1`；未知版本保留原文件并阻止覆盖。

| 字段 | 初始默认 | 约束 |
| --- | --- | --- |
| `RefreshSeconds` | 60 | 30～3600，单位秒 |
| `CapacityRefreshSeconds` | 5 | 5～300，单位秒；轮播固定 5 秒独立调度 |
| `Accounts` | 空 | 正数 ID 去重，保留顺序，简称独立 |
| `ShowWidget` | true | 不影响是否保存选择 |
| `ShowAccountsInTaskbar` / `ShowAccountsOnHover` | true / true | 账号帧是否轮播、账号区域是否出现在悬停弹窗 |
| `ShowTraeInTaskbar` / `ShowTraeOnHover` | false / true | TRAE积分是否轮播、是否出现在悬停弹窗 |
| `ShowWorkBuddyInTaskbar` / `ShowWorkBuddyOnHover` | false / true | WorkBuddy积分是否轮播、是否出现在悬停弹窗 |
| `ShowDoubaoInTaskbar` / `ShowDoubaoOnHover` | false / true | 豆包积分是否轮播、是否出现在悬停弹窗 |
| `ShowMiniMaxInTaskbar` / `ShowMiniMaxOnHover` | false / true | MiniMax Code 是否轮播、是否出现在悬停弹窗 |
| `AutoCheckUpdates` | true | 启动后是否静默后台检查新版本（缺省按 `true` 兼容旧设置） |
| `AutoDownloadUpdates` | true | 发现新版本时是否在后台下载并校验安装包。缺省时开启，已保存的关闭设置继续生效。 |
| `MonitorsInitialized` | null | 标记动态监控列表是否已完成首次初始化/旧版迁移 |
| `EnabledMonitors` | null | 已启用的单例监控键列表（`trae`、`workbuddy`、`doubao`、`minimax`） |
| `Sub2Sites` | null | 已添加的 sub2api 多站点配置列表（每项含 `Id`、`Origin`、`DisplayName`、`ShowInTaskbar`、`ShowOnHover`、`Accounts`） |
| `NewApiSites` | null | New-API 站点列表，每项含标识、来源、名称、轮播与悬停开关、自动签到开关和计划时间 |
| `Theme` | System | System/Light/Dark，主窗口主题 |
| `WidgetTheme` | System | System/Light/Dark；System 读取 Windows 任务栏主题 |
| `UseLightWidget` | false | 旧字段保留，现由 WidgetTheme 决定显示，不再作为配置入口 |
| `TrayGap` | 12 | 距右侧托盘留白，4～100 DIP |
| `WidgetWidth` | 340 | 280～600 DIP，实际宽度受托盘前空位限制 |
| `OffsetPixels` | 12 | 草稿兼容字段，当前定位忽略，不再作为设置入口 |

旧版积分轮播设置从 `CreditSettings.ShowInTaskbar` 迁移。已停用或未知的监控条目会被忽略。

初期草稿未正式发布；schema 1 的宽度与托盘留白单位为 DIP，旧设置缺少 TrayGap 时使用默认值。未来改变字段单位或结构时应显式升级与迁移。

本轮按用户选择，缺少 WidgetTheme 的旧设置使用 System，不再默认强制深色。主窗口 System 读取 AppsUseLightTheme；任务栏 System 读取 SystemUsesLightTheme，两者可分别覆盖为浅色或深色，系统偏好变化时重绘。

## 文件与写入

生产目录 `%LOCALAPPDATA%\TokenGauge\Profile\`，示例目录 `Demo\`，在线更新安装包缓存目录 `%LOCALAPPDATA%\TokenGauge\Updates\`；设置与会话分文件。示例模式不能读生产会话、不能覆盖生产偏好，也不访问更新服务器或 `Updates\`。

`Updates\` 目录中下载过程先写入 `*.part` 临时文件，完成流式 SHA-256 校验与字节数核对后原子重命名为正式 `.exe` 并写入 `.complete` JSON 标记（记录版本号、文件名、字节数与 SHA-256）。启动时清理遗留 `.part`/`.tmp` 与版本号 `<= 当前版本` 的旧安装包，每次最多保留最近 2 个安装包。

完整校验 → 内存迁移 → 临时文件写入 → 原子替换。损坏、未知版本、磁盘满、无权限或迁移失败都保留原文件。初次无文件可用默认值；读取失败与“没有文件”不能合并为同一种保存行为。

额度首版只存内存。后续若持久化缓存，必须另定有效期、来源、会话归属与过期显示规则，不能顺手加入 settings。

## 每日积分

`CreditProvider` 区分 TRAE、WorkBuddy、豆包和 MiniMax Code；`CreditSession` 与 API 站点的凭据分别保存。TRAE 附固定本机设备身份和签名密钥，优先从已安装 TRAE 的 `storage.json` 键名中提取官方数字设备 ID。旧会话含占位 ID 且取不到官方 ID 时，复用 TokenGauge 保存的数字 ID，缺失时生成并持久化。迁移会保留会话签名密钥，退出登录也会保留本机设备身份。WorkBuddy 保存已核对的国内版来源及必要令牌；豆包保存本站必要 Cookie，以及当前独立登录页实际请求中的 DeviceId/WebId；MiniMax Code 保存独立 OAuth 设备码授权得到的访问令牌与一次性轮换刷新令牌，绝不读取原客户端 `~/.minimax` 文件。不保存密码或完整响应。

`CreditSnapshot` 包含账号、套餐、北京时间业务日、领取资格、积分桶/窗口、可选签到进度摘要与成功时间。`CreditBucket` 的剩余、总量、到期、窗口/不限与单位（如 `%`、`次`）分别保留；零与未知不同，窗口不相加。接口数字超出安全求和范围时按未知处理；WorkBuddy 分页缺失或重复不显示部分总额。

`CreditSnapshot` 对豆包使用 NotCheckedIn 区分“未签到”与可直接领取的 Available。豆包自动签到使用独立的 `AutoDoubaoDesktop` 与 `DoubaoSilentDesktop` 设置，缺失时均为 false，忽略旧 AutoClaim。开启 `DoubaoSilentDesktop` 时，通过独立 Win32 桌面与独立目录 `doubao-silent-profile` 后台运行官方活动页并由 Job Object 回收进程；未开启时沿用原前台活动页流程。签到前保存 Sending，网站确认后更新日账。

每提供方独立文件前缀为 `credits-trae-cn-`、`credits-workbuddy-cn-`、`credits-doubao-desktop-`、`credits-minimax-code-cn-`，后缀为 `settings.json`、`session.bin`、`journal.bin`，TRAE 另有 `identity.bin`。bin 使用当前 Windows 用户 DPAPI；后台原子替换，单文件 4 MiB 上限，损坏/未知设置或日账保留且禁写。Demo 不读取或修改正常文件。

`CreditSettings` schema 1：AutoClaim=false、ShowInTaskbar=false、RunAt=08:10、RefreshMinutes=10（5–120）。`CreditJournal` schema 1：账号+日期对应最新 Sending/Confirmed/Uncertain 与执行时间，另存每账号最高业务日防回退；RecordsClearedBefore 按完整账号 ID保存本机展示水位，清空历史时保留当天防重复状态，并在原子写入成功后替换内存日账，写盘失败保留原记录。只保存固定说明，不保存响应。每次发送前成功落盘才可领取，退出/重连/换计划不删除记录；已有未确认记录时自动计划只核对，手动重试须重新查询为明确可领。业务日期优先使用 HTTP Date 转东八区，缺失时使用本机时间，真实切日及服务器时钟待验。

`CreditAttempt.Error` 为 schema 1 的可选扩展：Kind 是固定错误类别，DuringConfirmation 区分领取发送与后续核对，HttpStatusCode 限 100–599，BusinessCode 限最多 12 位数字。说明由这些字段生成，不保存异常消息或响应原文；确认已领后清除当前错误。旧文件缺少 Error 仍可读取；非法错误字段按损坏日账处理，保留且禁写。

`CreditAttempt.PreviousAttempts` 是 schema 1 的可选列表，缺失时为空。手动重试把上次 State、At、Message、Error 追加为 `CreditAttemptRecord`，再保存本次 Sending；不覆盖先前原因。非法历史列表或记录保留原文件并禁写。界面合并各日最新记录与历史，按时间倒序显示最近 30 条；旧未确认记录中的“一天只尝试一次”说明由当前状态提示替代，磁盘原说明保留。
