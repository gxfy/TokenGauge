# 项目事实与工程约定

## 当前事实

| 项目 | 当前值 |
| --- | --- |
| 名称 | TokenGauge |
| 类型 | Windows 任务栏额度监控工具 |
| 已确认显示 | 已启用轮播的 API 站点与四家积分，每 5 秒切换 |
| 目标站点 | 已验证的 sub2api、New-API 站点和四家积分平台 |
| API 站点范围 | sub2api 全平台账号与 New-API 渠道/令牌（只读，按角色自适应） |
| 已建工程 | `src/TokenGauge.Core/TokenGauge.Core.csproj`、`src/TokenGauge/TokenGauge.csproj` |
| 已选技术 | C# / .NET 10、WPF、WebView2；已编译并生成自包含包 |
| 当前阶段 | 可运行首版；自动验证与示例运行通过，真实账号和系统兼容范围待核 |
| 当前版本来源 | 桌面工程 `.csproj` 的 `Version`，不在文档重复当前字面量 |

## 目录分工

根目录保留 README、协作入口、开发说明、任务清单和设计入口。`agent/` 为稳定工程规范；`agent/notes/` 为分类记录；`docs/` 为正式方案与参考；`src/` 为生产代码；`tests/` 为测试；`scripts/` 为工程脚本；`assets/` 为制作源文件。

完整落点与预留状态见 [module-map.md](module-map.md)。目录存在不代表模块已实现。

## 当前代码入口

| 文件 | 已有内容与限制 |
| --- | --- |
| `src/TokenGauge.Core/Domain/Models.cs` | 账号、会话、额度类型与纯容量/轮播规则 |
| `src/TokenGauge.Core/Integrations/SiteAutoDiscovery.cs` | 登录前并发只读探测，自动区分 `sub2api` 与 `New-API` 站点类型 |
| `src/TokenGauge.Core/Integrations/Sub2Api/SiteClient.cs` | sub2api 动态来源只读查询、直连/2FA 登录、分页与续期；`SiteJson.cs` 负责字段映射 |
| `src/TokenGauge.Core/Integrations/NewApi/NewApiClient.cs` | New-API 动态来源认证、只读查询、按需读 Key 与每日签到；`NewApiJson.cs` 负责解析 |
| `src/TokenGauge/Application/Sub2SiteMonitor.cs` / `NewApiSiteMonitor.cs` | 单站点双角色监控、子视图分页、防重签到与任务栏摘要模型 |
| `src/TokenGauge/Infrastructure/Storage/Storage.cs` | schema 1 偏好（含更新后台检查/下载开关）、Unicode 校验、原子保存、DPAPI 会话 |
| `src/TokenGauge.Core/Domain/AppUpdate.cs` / `Integrations/Updates/AppUpdateClient.cs` | 版本语义比较、固定 HTTPS 来源白名单、`latest.json` 解析与流式 SHA-256 下载 |
| `src/TokenGauge/Application/UpdateController.cs` / `Platform/Windows/InstallerLauncher.cs` | 后台检查、自动/手动下载、原子缓存管理、启动前复检与拉起 NSIS 向导 |
| `scripts/installer/windows/TokenGauge.nsi` / `scripts/package-release.ps1` | Windows x64 用户级 NSIS 安装包与发布产物（安装包/便携包/`SHA256SUMS.txt`/`latest.json`）打包脚本 |
| `src/TokenGauge/Features/Accounts/AccountRow.cs` | WPF 列表、容量筛选、旧数据和额度展示模型 |
| `src/TokenGauge/app.manifest` | 普通权限与 DPI 声明；完整 DPI 矩阵仍待实机验证 |

## 版本规则

- 当前单一真源为桌面工程的 `Version`；未来包元数据、关于页和发布文件从工程读取，不另存常量。
- 版本号使用 `MAJOR.MINOR.PATCH` 格式。兼容修复递增 PATCH，新增功能或 UI 变更递增 MINOR，不兼容变化递增 MAJOR。
- 每次只递增对应的一段，其余段保留原值。例如，`2.2.1` 升大版本为 `3.2.1`，升次版本为 `2.3.1`，升修订版本为 `2.2.2`。
- 开发期间不提前递增；用户明确要求代码提交或发布时，按本次最终变化只递增一次。首个可用版本不因搭目录或补文档重复递增。
- 纯文档和行为不变的目录整理不递增版本。

## 依赖

当前运行依赖为 WebView2 SDK、.NET 桌面框架和用于豆包签到按钮的 Interop.UIAutomationClient；DPAPI 由框架提供。xUnit 和测试 SDK 仅用于开发。版本以工程文件为准，第三方许可保存在 `docs/licenses/`。未引入额外 UI 组件库，样式由共享 WPF 资源字典实现。

项目采用 [MIT 许可证](../LICENSE)。安装包和便携包均随附许可证原文。

## 本地运行数据

设置与会话放 `%LOCALAPPDATA%\TokenGauge\Profile\`；示例数据使用 `Demo\`。不把真实配置放进 `config/` 或源码目录，不沿用 GXtools 的仓库内运行配置方式。

## 提交与发布

没有用户明确指令，不提交、推送或发布。每次提交或推送先执行 [AGENTS.md 的提交前工作记录收敛](../AGENTS.md#提交前工作记录收敛)，检查已暂存、未暂存和未跟踪文件；无 `HEAD` 时检查全部文件。首个可用版本采用工程中的初始版本，不因同一交付的多轮修正重复递增。

## 运行入口

`App.xaml.cs` 组合 MonitorController、CreditHub、UpdateController、主窗口、任务栏窗口与托盘。任务栏布局查询集中在 TaskbarPlacement。四个工程由 TokenGauge.slnx 管理，开发、测试和打包脚本位于 scripts。实际验证见 [构建记录](notes/build.md)。

## 每日积分模块

TRAE 国内版、WorkBuddy 国内版、豆包电脑版和 MiniMax Code 中国版各有独立页面，共用 CreditView。各自的 CreditMonitor 管理客户端、存储、互斥和计划。CreditHub 管理四个平台的生命周期，MonitorController 读取展示快照。产物和实际验证范围见 [构建记录](notes/build.md)。
