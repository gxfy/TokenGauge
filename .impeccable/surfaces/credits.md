---
version: 1
slug: "desktop-credits"
primary_target: "src/TokenGauge/Features/Credits/CreditView.xaml"
related_targets: ["src/TokenGauge/Features/Accounts/MainWindow.xaml", "src/TokenGauge/Features/Monitoring/TaskbarWindow.xaml", "src/TokenGauge/Features/Authentication/CreditLoginWindow.xaml"]
mode: "Operate"
---

## Direction contract

THESIS: 三个平台各一页，直接查看积分、核对今日领取并设置计划。导航按用户要求放在显示设置上方。

OWN-WORLD: 延续现有 Windows 管理面板、靛蓝侧栏、原生输入框和浅深资源；使用场景是工作时查看任务栏，偶尔打开面板管理连接。

STORY: 先确认账号与积分和今日状态，再查看明细；连接和计划放在右侧，保存操作固定在底部。

FIRST VIEWPORT: 页面名称、刷新与领取操作、账号和额度摘要、积分明细及计划入口。没有连接时显示明确空态；旧数据保留成功时间。

FORM: 共享原生页面外壳，平台数据独立；窗口额度不相加，未知值保留为破折号。继承既有控件和 45 DIP / 130 ms 平滑滚动，不引入字体、图标或装饰素材。

FINISH: 检查浅深、最小窗口、空态、旧数据、编辑焦点与底部保存；离线示例不作为真实登录和领取证明。

## 实现核对 · 2026-11-16

本次是在既有管理面板中扩展三个积分页。TRAE监控、WorkBuddy监控、豆包监控按顺序位于显示设置上方，共用 `CreditView` 外壳，各自绑定独立监控与设置。沿用 [DESIGN.md](../../DESIGN.md) 的浅深资源、字体、原生控件、圆角和滚动方式，没有新增系统 token、字体、图标或图像素材；`DESIGN.md` 与 [设计 sidecar](../design.json) 保持不变。

顶部固定刷新、领取和取消，滚动区先显示账号、明确积分或奖励额度及今日状态，下方左列为明细和本机记录，右列为连接与每日计划（284 DIP）。底部反馈及“保存显示与计划”位于滚动区外。最小窗口通过纵向滚动查看完整计划；刷新保留输入内容、焦点和选区。豆包的 5h、7d 与奖励额度分行展示，不相加；未知值使用 `—`，旧值保留需登录或旧数据状态和上次成功读取时间。

各页任务栏开关默认关闭。开启且有明确值后按既有轮播进入积分帧，显示平台、数值及单位，不绘制账号百分比环；悬停摘要不依赖各页轮播开关。完整行为维护在 [界面规格](../../agent/ui-spec.md#四家积分与打卡页面)，不在本页另设规则。

登录原生外壳显示平台名称与登录主机名。初始来源分别为 `www.trae.cn`、`www.codebuddy.cn`、`www.doubao.com`；导航到允许的认证域时仅更新主机名，不显示授权查询参数。三张登录图均为不连接网站的示例外壳，不包含实际网站页面或登录结果。

## 核对文件与本地证据

- 页面与绑定：`CreditView.xaml`、`CreditView.xaml.cs`、`CreditViewModel.cs`；导航与快捷键：`MainWindow.xaml`、`MainWindow.xaml.cs`。
- 登录外壳与主机名：`CreditLoginWindow.xaml`、`CreditLoginWindow.xaml.cs`；积分帧与悬停：`TaskbarWindow.xaml`、`TaskbarWindow.xaml.cs`。
- 继承的视觉资源：`Themes/ThemeManager.cs`、`Themes/Controls.xaml`；与根产品入口、视觉规范、设计 sidecar 和现有方向契约对照。

已查看 本地审查目录 中本次最终的 25 张原生渲染图。文件前缀为 `credits-trae-cn`、`credits-workbuddy-cn`、`credits-doubao-desktop`，每家均包含下列八种截图，另有三家共同的 悬停摘要：

| 文件后缀 | 核对范围 |
| --- | --- |
| `-light.png`、`-dark.png` | 浅深主题、导航顺序、页面摘要与分栏 |
| `-compact-dark.png`、`-bottom-dark.png` | 最小窗口、滚动至底部、输入焦点与固定保存栏 |
| `-empty-dark.png`、`-stale-dark.png` | 未连接与未知值、旧值状态和成功时间 |
| `-taskbar-dark.png` | 平台积分帧、单位与需登录状态 |
| `-login-shell-dark.png` | 原生登录外壳、明确主机名与示例提示 |

已阅读同目录的 运行检查报告，核对导航、计划草稿和焦点保留、固定保存、空态、旧数据、轮播与登录主机名检查。验证结果及未完成项以 [构建记录](../../agent/notes/build.md) 为准；本页只定位界面证据。

截图与离线运行检查不能证明真实登录、续期或奖励到账。实际网页授权与认证跳转、2026-11-18 TRAE 账号升级、物理键鼠与输入法、高对比和减少动态实际切换、完整 DPI/多屏/自动隐藏及其他 Windows 任务栏布局仍待验证。
