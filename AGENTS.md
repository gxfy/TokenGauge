# AGENTS.md · TokenGauge 根入口

## 主入口

- 本文件是仓库内非琐碎任务的执行入口。先读本文件、`todo.md`、`agent/notes/context.md`，再按任务分流。
- TokenGauge 是 Windows 任务栏额度监控工具。当前已有可运行首版，真实登录/站点数据和系统兼容的验证范围以 `agent/notes/build.md` 为准。
- 规范和用户文案使用中文；代码标识符使用英文，必要注释使用中文。不加入自动署名或生成标记。
- 涉及中英文用户可见文案、对外说明、错误提示或引导语时，如已安装，读取并遵循「说人话」技能；需要核对编辑边界或改写对照时再读其 `references/`。默认只做最小必要改写，保留事实、责任主体和语气；程序代码、注释、日志、配置和命令输出不套用该技能，除非用户明确授权修改其中的文案。

## 项目事实与文档分工

稳定工程事实见 [agent/project.md](agent/project.md)，当前进度见 [todo.md](todo.md)。根入口不重复维护完整功能状态。

| 文档 | 职责 |
| --- | --- |
| [README.md](README.md) | 项目介绍、当前可用范围、文档入口 |
| [setup.md](setup.md) | 环境、开发、测试、打包入口及其可用状态 |
| [agent/project.md](agent/project.md) | 技术栈、工程现状、版本和运行路径 |
| [agent/product.md](agent/product.md) | 用户场景、术语、首版范围、验收标准 |
| [agent/architecture.md](agent/architecture.md) | 分层、依赖、刷新与登录数据流 |
| [agent/module-map.md](agent/module-map.md) | 实际目录、预留目录、新代码落点 |
| [agent/data-model.md](agent/data-model.md) | 额度语义、会话、设置、持久化与迁移 |
| [agent/ui-spec.md](agent/ui-spec.md) | 任务栏、账号列表、设置、登录及状态交互 |
| [DESIGN.md](DESIGN.md) | Fluent 视觉方向、设计 token 的文档真源 |
| [agent/code.md](agent/code.md) | C# / WPF 编码、异步、错误、测试规范 |
| [agent/feature-checklist.md](agent/feature-checklist.md) | 每项功能交付检查 |
| [agent/release-checklist.md](agent/release-checklist.md) | Windows 兼容、数据、许可、构建与发布检查 |
| [agent/notes/context.md](agent/notes/context.md) | 当前决策、缺口与恢复入口 |
| [agent/notes/build.md](agent/notes/build.md) | 实际执行的验证与未验证项 |
| [agent/notes/doc.md](agent/notes/doc.md) | 文档与目录维护记录 |
| [docs/索引.md](docs/索引.md) | 全部正式文档索引 |

`PRODUCT.md` 为设计技能兼容入口，产品规格只在 `agent/product.md` 维护。

## 任务分流

| 任务 | 先读 |
| --- | --- |
| 功能或缺陷 | `agent/product.md`、`agent/code.md`、`agent/architecture.md`、`agent/module-map.md` |
| UI 与交互 | `DESIGN.md`、`agent/ui-spec.md`、`docs/references/ui-skills.md` |
| 网站接入、登录、额度与签到 | `agent/data-model.md`、`agent/architecture.md`、对应 `docs/references/sub2api.md` / `new-api.md` |
| 任务栏、托盘、DPI、多屏 | `agent/ui-spec.md`、`agent/architecture.md`、`agent/release-checklist.md` |
| 环境、测试、打包 | `setup.md`、`agent/project.md`、`agent/release-checklist.md`、`agent/notes/build.md` |
| 文档或目录调整 | 本文件、受影响文档、`agent/notes/doc.md` |

## 执行与记录

1. 检查 `git status --short --branch`，保护工作区已有改动。
2. 代码任务开始前在 `todo.md` 的 `Current Task` 记录目标、范围和验证项；完成后将最终摘要移入 `History`。
3. 纯文档、目录整理或 Git 管理记在 `agent/notes/doc.md`，不作为功能完成项写进 `todo.md`。
4. 决策写 `context.md`，验证写 `build.md`；稳定规则写回其所属规范，不把流水账堆进根入口。
5. 涉及行为、字段、分层或文件落点的变化，同步对应产品、数据、架构和模块地图。
6. 每次提交或推送前执行下述“提交前工作记录收敛”，完成复核后再暂存、提交和推送。

## 提交前工作记录收敛

- **每次提交或推送前强制执行**：开发、调试期间仍实时更新 `todo.md` 和 `agent/notes/`；准备提交或推送时，以 `HEAD` 为基线检查本次全部未提交的 Markdown，包括已暂存、未暂存和未跟踪文件。首次提交无 `HEAD` 时检查全部 Markdown。
- 同一项最终交付的多轮尝试、回滚、修正和重复验证，在 `todo.md` 中合并为一条简洁完整的最终摘要；其他未提交的过程文档同步删除重复、失效或相互矛盾的中间表述，保留后续维护需要的最终行为、关键原因、验证结论和未解决项。
- 稳定事实写回所属规范，过程记录用链接引用；核对描述与实际代码一致，清理已被替代的方案、旧测试数量及产物校验值。独立功能或决策分别保留，不为压缩篇幅强行合并。
- 仅整理当前未提交内容，不改写已经提交的历史，不把未执行的真实业务或系统验收写成通过。纯文档与 Git 管理仍记在 `agent/notes/doc.md`。
- 收敛后复核全部 Markdown 状态、差异、链接和敏感内容，再按项目版本规则处理版本号、执行必要验证、`git add`、`git commit` 和 `git push`。推送前若又有文档改动，重新收敛复核；补推同一提交不重复递增版本。

## 项目硬约束

- 账号与站点监控保持只读。不得调用网站账号/渠道编辑、删除、重置额度、启停调度、读取上游渠道密钥，以及用户/分组/密钥/订阅的创建、修改或删除接口。
- sub2api 站点在发送任何账号密码或令牌前，必须先通过公开只读端点（`/api/v1/settings/public` 与 `/health` 或 `/setup/status`）校验目标确实为标准 sub2api 部署；New-API 站点在发送任何凭据前，必须先通过 `GET /api/status` 校验目标确实为标准 `QuantumNous/new-api` 部署。远端仅允许 HTTPS（仅本机 `localhost`/`127.0.0.1`/`[::1]` 允许 HTTP 调试），每个站点凭据严格锁定于其已验证来源；New-API 每日签到必须先只读核对并发送前落盘 DPAPI 日账，站点启用 Turnstile 人机验证时绝不绕过，明确引导前往网页端。其余服务继续只向固定的 TRAE 的 `api.trae.com.cn` / `api.trae.cn`、WorkBuddy 的 `www.codebuddy.cn` / `codebuddy.cn` / `www.workbuddy.cn` / `workbuddy.cn`、豆包的 `www.doubao.com` 及 MiniMax Code 的 `account.minimax.cn` / `agent.minimaxi.com` / `agent.minimax.cn` / `www.minimaxi.com` HTTPS 来源发送各自凭据；不关闭证书校验，不把 Authorization 或 Cookie 跟随重定向发送到其他来源。
- 应用在线更新使用 GitHub Packages 的固定 HTTPS 包地址。匿名读取时不发送用户凭据或 Cookie，证书校验保持开启。安装包下载完成和启动前均校验 SHA-256。
- 站点管理员会话与被监控账号的 OpenAI 凭据严格区分。不得索取、持久化或记录 OpenAI 凭据；账号与余额响应只提取显示字段。
- sub2api 受限密钥直连只查询已配置账号的额度接口，按监控、站点与账号 ID 列表绑定密钥。站点负责校验授权范围；不拉取列表，不回退到账号登录。该模式的额度轮播不依赖并发。
- 生产会话使用 Windows DPAPI 当前用户范围保护；令牌、Cookie、密码、完整响应不得进入文档、日志、截图样本、测试或仓库。
- 剩余额度是 `100 - utilization`；缺失、非法和查询失败不能显示成 `100%`。旧数据必须带状态和最后成功时间。
- sub2api 与 New-API 均支持多站点与按角色自适应展示：sub2api 管理员展示账号管理（全平台账号，支持 5h/7d 的账号继续保留双环与轮播）、用户管理、分组管理、订阅管理及个人 API 密钥 / 我的订阅 / 使用记录，普通用户仅展示个人三项；New-API 管理员展示渠道管理（不读取渠道密钥）、用户管理、数据与分组、全站日志及个人 API 令牌 / 我的订阅 / 使用日志，普通用户仅展示个人三项。两者的 API 密钥/令牌默认掩码展示并附带站点 API 端点一键复制，仅在点击复制 Key 时写入剪贴板，不写日志也不落盘。
- 左侧导航采用动态添加形式：在「偏好」上方提供「+ 添加监控」入口，支持添加多个 sub2api 与 New-API 站点，以及 TRAE、WorkBuddy、豆包、MiniMax 各至多一个实例；未添加的监控项不进入侧栏、仪表盘总览、显示设置矩阵与任务栏轮播。
- 任务栏轮播按顺序展示各已启用轮播的 sub2api 站点（管理员站点为已勾选且 `current_concurrency > 0` 的有效账号，容量分子为 0、未知或失效时跳过但保留勾选；普通用户站点为个人余额或活跃订阅剩余进度）、各已启用轮播的 New-API 站点（管理员展示余额 + 渠道健康，普通用户展示余额 + 今日消耗/订阅进度），其后依次为 TRAE、WorkBuddy、豆包、MiniMax Code 四个积分平台（已添加、已连接、有明确显示值且开启轮播）。固定 5 秒轮换；悬停暂停并按行展示已启用悬停弹窗的各站点账号、普通用户 sub2 摘要、New-API 摘要和积分平台摘要，无并发也能打开；双击或右键打开主界面，单击不打开。
- 简称编辑期间保留输入框、焦点与输入状态，离开输入框后保存。查询、轮播和倒计时不得无条件重建列表。
- 重置倒计时从站点重置时间本地推导，不额外请求，不在到期后自行把额度改为满额。
- 同一刷新任务不重叠；请求可取消；限流遵守退避。取消、退出登录或切换会话后，迟到响应不得更新新会话。
- 网络、存储和 Win32 调用不得散落在窗口事件中；按模块地图放置，UI 线程不得执行阻塞任务。
- WPF 使用 DIP；Win32 使用设备像素，转换只在平台边界做。任务栏显示不得依赖固定屏幕坐标或默认管理员权限。
- 任务栏条放在应用按钮与右侧托盘之间，自动避开其他按钮；无可靠布局或空位不足时隐藏。宽度和距托盘留白可调；尚未验证的 Windows 版本、多屏或自动隐藏行为必须注明，不能宣称全兼容。
- 示例数据必须显著标注并与真实会话、设置隔离；不使用截图中的真实邮箱和账号名称作为测试数据。
- 第三方依赖、技能、图标、字体先核对来源和许可证；借鉴布局与规则不等于获得网站素材授权。
- 本机设置、凭据、缓存、日志、构建和发布产物不提交。除用户明确要求，不执行提交、推送或发布。

## 验证边界

自动测试、编译、界面实看、真实登录、真实任务栏及用户验收分别记录。没有执行的检查保留待验证状态。纯文档和搬移不通过新增业务测试凑验证数量。

## 每日积分边界

- TRAE 国内版、WorkBuddy 国内版、豆包电脑版与 MiniMax Code 中国版各一个本人账号，各自保存设置、会话和日账；允许普通本人每日免费签到奖励，不执行邀请、消费、付费领取、模型生成、管理员操作或设备轮换。
- 首次登录使用独立临时 WebView2，MiniMax 使用独立 OAuth 设备码授权。仅保存本站必要会话，不读取已安装客户端的凭据。TRAE 本机设备身份生成一次并独立加密保存，退出或换账号不重置。
- 领取及手动重试前只读核对资格与北京时间业务日，按提供方、账号和日期保留各次记录，发送前落盘。失败不锁定整天；结果不明先核对，只有当前网站明确可领且未确认已领时允许用户手动重试。已领取不重复发送，自动计划不循环重发不明请求；重启/重新登录/改计划不清除历史记录。网站日期回退时暂停领取。
- 查询、手动领取和计划共用每平台互斥；45 秒期限覆盖响应正文，512 KiB 上限，无自动重定向，429 遵守等待。一个平台失败不阻塞其他平台。
- 自动领取默认关闭、08:10 北京时间，刷新默认 10 分钟（5–120）。恢复只处理当天；设置保存与退出本机连接不受网络退避阻塞。窗口额度不相加，旧数据保留成功时间。
- 当前接口来自公开客户端契约，不是官方兼容承诺。真实登录、续期、到账与 2026-11-18 TRAE 账号升级仍需用户联调；不得将离线通过写成真实成功。
