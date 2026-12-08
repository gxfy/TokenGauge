# 开发环境与构建

## 环境

开发需要 Windows x64 和 .NET 10 SDK，生成安装包还需要 NSIS 3（`makensis.exe`）。运行安装版或便携版不需要另装 .NET、Node 或 Python。网站登录需要 Microsoft Edge WebView2 Runtime，默认不要求管理员权限。

本机 SDK 放在用户级 `TokenGauge.Build/dotnet` 构建缓存，脚本会先使用 PATH 中的 SDK，无 SDK 时尝试该缓存；不修改持久环境变量。不在仓库提交 SDK 或包缓存。

## 工程

解决方案 `TokenGauge.slnx` 包含 `TokenGauge.Core`、`TokenGauge`、`TokenGauge.Core.Tests` 与 `TokenGauge.Windows.Tests`。版本唯一真源是桌面 `.csproj` 的 `Version`。

## 命令

在仓库根目录运行 PowerShell：

```powershell
./scripts/build.ps1
./scripts/test.ps1
./scripts/test.ps1 -Windows
./scripts/run.ps1
./scripts/run.ps1 -Demo
./scripts/publish.ps1
./scripts/package-release.ps1
```

`build` 编译整个解决方案。`test` 默认运行离线核心测试，`-Windows` 增加 DPAPI、设置、更新等桌面测试。`run -Demo` 不连接真实网站。

`publish` 先清理 `artifacts/TokenGauge/`，再生成该目录下的 Windows x64 自包含程序，复制说明与许可证并显示 EXE 的 SHA-256。安装包和更新清单不在清理范围内。

`package-release` 默认在 `artifacts/release/` 生成 NSIS 安装包、便携 ZIP、`SHA256SUMS.txt` 和 `latest.json`。本地试装可用 `-OutputDirectory` 另存。发布更新包使用 GitHub Actions 中的「Publish update package」。脚本按 `PATH`、`NSIS_HOME`、标准 Program Files 和 `%LOCALAPPDATA%\TokenGauge.Build\nsis` 的顺序查找 `makensis.exe`，也可用 `-MakensisPath` 指定位置。

脚本从自身位置查找仓库，显式传入的相对路径以当前工作目录为准。脚本使用带 BOM 的 UTF-8，兼容 Windows PowerShell 5.1 与 PowerShell 7。缺少 SDK 或 NSIS 时，脚本会报错。

## 产物

`artifacts/TokenGauge/TokenGauge.exe` 是本地自包含程序，目录内附使用说明、项目许可证 `LICENSE`、第三方通知和 `licenses/`。安装包、便携 ZIP 和更新清单默认另存到 `artifacts/release/`。这些产物不提交到 Git。

手动覆盖前，请先从托盘退出原程序。实际验证范围见 [构建记录](agent/notes/build.md)。

给其他电脑使用时，复制整个 `artifacts/TokenGauge/` 目录。产物不含 Profile、源码或构建工具。接收者在自己的电脑上添加监控并重新登录。完整步骤与手动开机启动方式见 [使用说明](docs/使用说明.md)。

示例运行验证（输出目录请放在系统临时目录，不保留到 artifacts）：

```powershell
./artifacts/TokenGauge/TokenGauge.exe --demo --capture "$env:TEMP\TokenGauge-demo" --smoke-test
```

此命令只使用虚构数据；输出主窗口、设置、任务栏条、悬停详情的渲染图和运行报告。`--probe-login` 使用独立临时配置打开本站登录页，检查浏览器初始化与导航，不输入账号或获取现有浏览器凭据。运行检查完成后退出。

截图是 WPF 渲染结果，不是完整桌面截图；不能替代真实任务栏的遮挡、点击或 DPI 验收。

## 本机数据

生产设置和加密会话在 `%LOCALAPPDATA%\TokenGauge\Profile\`，示例偏好在 `Demo\`，更新缓存位于 `%LOCALAPPDATA%\TokenGauge\Updates\`。缓存清理规则见 [数据模型](agent/data-model.md#文件与写入)。设置坏损或未知版本不覆盖原文件，会话无法解密时要求重新登录。独立登录窗口退出时清除浏览数据并有界重试清理临时配置目录。

## 常见问题

- 登录页打不开：检查网络与 WebView2 Runtime，重新打开登录窗口。
- 登录成功但没有账号：检查当前站点角色（普通用户仅显示个人三项）、搜索关键词以及平台/状态筛选条件。
- 已选账号没进入轮播：查看容量分子是否大于 0，容量是否有效更新；勾选本身不会让空闲账号进入轮播。
- 任务栏没有监控条：确认启用了显示；主屏任务栏托盘左侧需有至少 280 DIP 空位。无法读取布局、全屏或空位不足时会隐藏，可从托盘打开主界面。
- 被提示已在运行：从托盘或任务栏条打开，避免启动重复监控进程。

## 积分候选版验证

该检查使用虚构数据，不读取 Profile，不发出真实领取；截图和报告只写入系统临时目录，检查完成后可直接删除。普通模式与原程序共用单实例入口，先从托盘退出旧程序。

## 发布更新包

在 GitHub 仓库的 Actions 页面选择 **Publish update package**，在 main 分支运行。工作流先运行测试和打包，再将安装包、便携 ZIP、校验文件和更新清单上传到 `ghcr.io/gxfy/tokengauge`，同时更新版本标签和 `latest` 标签。

首次发布后，在包的 **Package settings** 中将可见性设为 **Public**，桌面端才能匿名读取。软件只从这个包检查更新。现有安装若仍使用旧的更新源，可手动安装 GitHub 版。已保存的多站点会话仍按原站点匹配。

## 在 GitHub Releases 提供下载

更新包上传到 GitHub Packages 后，在 GitHub Releases 为同一版本创建发布。标签使用 `v<版本>`，并指向生成该更新包的提交。填写本次更新内容，上传同一份安装包、便携 ZIP 和 `SHA256SUMS.txt`。发布后，用未登录的浏览器从 README 的「下载最新版」进入，检查更新日志和下载附件。
