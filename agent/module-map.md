# 模块与目录地图

## 工程

```text
TokenGauge.slnx
src/
  TokenGauge.Core/
    Domain/Models.cs                   # 账号、额度与纯轮播筛选
    Domain/Sub2Models.cs               # 通用 sub2api 多站点、角色、用户/分组/密钥/订阅/使用记录与格式化模型
    Domain/NewApiModels.cs             # 通用 New-API 多站点、角色、多货币换算、渠道/用户/令牌/订阅/日志与签到日账模型
    Domain/TaskbarSlotPlanner.cs        # 托盘前空位规划、按钮避让
    Domain/ResetCountdown.cs            # 重置倒计时展示规则
    Domain/FullscreenPolicy.cs          # 全屏应用与浮层纯判定
    Domain/TaskbarRotation.cs           # 账号、余额与积分的纯轮播顺序
    Domain/Credits.cs                  # 四家积分、会话、设置、日账与契约
    Domain/AppUpdate.cs                 # 版本比较、固定 HTTPS 来源白名单、更新清单与校验规则
    Integrations/Credits/              # 积分 HTTP 来源、认证、续期与公共读取
    Integrations/TraeCn/               # TRAE 签到与权益包
    Integrations/WorkBuddy/            # WorkBuddy 签到、资源分页与积分包
    Integrations/DoubaoDesktop/        # 豆包签到状态和独立额度窗口
    Integrations/MiniMaxCode/          # MiniMax Code 每日签到、积分批次与 M Plan 窗口
    Integrations/SiteAutoDiscovery.cs   # 登录前并发只读探测，自动识别 sub2api 或 New-API 站点类型
    Integrations/Sub2Api/Sub2Discovery.cs # sub2api 网址规范化、同源校验与公开指纹探测
    Integrations/Sub2Api/SiteClient.cs  # 动态来源只读 HTTP、直连/2FA 登录、分页与续期
    Integrations/Sub2Api/SiteJson.cs    # 通用 sub2api 管理员/普通用户字段与错误解析
    Integrations/NewApi/NewApiDiscovery.cs # New-API 网址规范化、同源校验与 /api/status 指纹与换算探测
    Integrations/NewApi/NewApiClient.cs # 动态来源三合一认证（Bearer+Origin续期/Cookie/PAT）、只读查询、按需读 Key 与签到
    Integrations/NewApi/NewApiJson.cs   # New-API 响应解包、分页兼容、角色/渠道/令牌/订阅/日志/签到解析
    Integrations/Updates/AppUpdateClient*.cs # GitHub Packages 清单、受控重定向与流式 SHA-256 下载
  TokenGauge/
    App.xaml / App.xaml.cs             # 组合根、窗口与托盘生命周期
    Application/MonitorController.cs   # 多站点与动态监控列表编排、轮播调度与旧版迁移
    Application/Sub2SiteMonitor.cs     # 单个 sub2api 站点的双角色只读监控、分页子视图与任务栏摘要
    Application/NewApiSiteMonitor.cs   # 单个 New-API 站点的双角色只读监控、防重签到与任务栏摘要
    Application/CreditHub.cs / CreditMonitor.cs # 四家独立生命周期、计划与日账
    Application/UpdateController.cs    # 后台检查、自动/手动下载、原子落盘缓存管理与安装前复检
    Application/CreditRuntimeChecks.cs # 四家积分页面示例交互与渲染检查
    Application/RuntimeChecks.cs       # 示例模式运行检查
    Features/Accounts/                 # AccountRow、DashboardView、MainWindow（动态三段式侧栏与显示设置矩阵）
    Features/Sub2/                     # Sub2View（按管理员/普通用户自适应的通用 sub2api 只读页面）
    Features/NewApi/                   # NewApiView（按管理员/普通用户自适应的通用 New-API 页面、端点复制与签到栏）
    Features/Credits/                  # 四家共用 View、独立编辑草稿
    Features/Authentication/           # SiteLoginDialog（输入网址自动识别并自适应登录）、Sub2LoginDialog、NewApiLoginDialog、LoginWindow、NewApiLoginWindow、CreditLoginWindow
    Features/Monitoring/               # AddMonitorDialog（添加监控选择器）、TaskbarWindow、悬停详情
    Features/Settings/                 # 预留：当前设置视图与 MainWindow 同文件
    Infrastructure/Storage/CreditStorage.cs # 四家独立设置、DPAPI 会话/身份/日账
    Infrastructure/Storage/Storage.cs   # schema、设置、sub2/New-API 多站点会话、New-API 签到日账
    Platform/Windows/TaskbarPlacement.cs # UIA 边界、WinEvent、DPI、原生层级与全屏/隐藏检测
    Platform/Windows/WindowMaximizeBounds.cs # 无边框 WindowChrome 最大化工作区边界（WM_GETMINMAXINFO）与自动隐藏任务栏留边
    Platform/Windows/DoubaoBackgroundCheckIn.cs # 定位豆包活动页、调用签到按钮、关闭本次打开的独立窗口
    Platform/Windows/DoubaoHiddenDesktopCheckIn.cs # 独立 Win32 桌面 + Job Object 无感签到与子进程执行器
    Platform/Windows/DoubaoDesktopPage.cs # 通过已注册的客户端链接打开固定活动页
    Platform/Windows/InstallerLauncher.cs # 启动本地已验证 NSIS 安装向导与打开更新目录
    Shared/ObservableObject.cs         # 绑定通知
    Shared/SmoothWheelScroll.cs        # 像素滚轮步长、缓动与输入取消
    Shared/MarqueeText.cs              # 悬停名称恒速往返、Popup 与系统动画生命周期
    Shared/NavIcon.cs                  # 侧栏导航项矢量图标几何与分组标签附加属性
    Shared/InputHint.cs                # 输入框模板内占位提示与可选前置图标附加属性
    Shared/MotionEffects.cs            # 极光流动、切页浮现、进度环/条增长、数字计数、玻璃聚光与流光特效
    Shared/GlassDialog.xaml / .cs      # 空间毛玻璃风格确认弹窗（清空记录确认、切页未保存提醒）
    Themes/Controls.xaml / ThemeManager.cs
    Assets/TokenGauge.ico
 tests/
  TokenGauge.Core.Tests/QuotaTests.cs
  TokenGauge.Core.Tests/TaskbarSlotTests.cs
  TokenGauge.Core.Tests/ResetCountdownTests.cs
  TokenGauge.Core.Tests/FullscreenPolicyTests.cs
  TokenGauge.Core.Tests/CreditTests.cs
  TokenGauge.Core.Tests/AppUpdateTests.cs
  TokenGauge.Core.Tests/Sub2UniversalTests.cs
  TokenGauge.Core.Tests/NewApiUniversalTests.cs
  TokenGauge.Windows.Tests/StorageTests.cs
  TokenGauge.Windows.Tests/ControllerTests.cs
  TokenGauge.Windows.Tests/MultiSiteAndDynamicMonitorTests.cs
  TokenGauge.Windows.Tests/NewApiMonitorTests.cs
  TokenGauge.Windows.Tests/CreditMonitorTests.cs / CreditStorageTests.cs
  TokenGauge.Windows.Tests/UpdateControllerTests.cs
  TokenGauge.Windows.Tests/InputControlTests.cs
  Fixtures/                            # 预留：当前样本内联在测试中
 scripts/
  common.ps1 / run.ps1 / build.ps1 / test.ps1 / publish.ps1 / package-release.ps1
  installer/windows/TokenGauge.nsi     # Windows x64 用户级 Unicode MUI2 NSIS 安装脚本
```

根目录 AGENTS、README、setup、todo、PRODUCT、DESIGN 为入口。agent 维护规范与三类 notes，docs 放说明、索引、参考与许可，assets 放矢量 Logo 源文件（`logo.svg`、`logo.png`）、README 示例预览图（`screenshots/`）与资源说明。便携目录默认为 `artifacts/TokenGauge/`，安装包、ZIP 和更新清单默认生成到 `artifacts/release/`。这些产物不提交。示例报告和临时渲染图写入系统临时目录。

`agent/design/desktop-redesign.md` 保存桌面设计决策；`DESIGN.md` 和 `.impeccable/design.json` 记录落地 token。`Core/Domain/FullscreenPolicy.cs` 只作全屏/浮层纯判定，Win32 属性读取仍由平台层负责。

## 放置规则

| 工作 | 落点 |
| --- | --- |
| 账号、额度、纯筛选与轮播规则 | Core Domain |
| API、JSON、分页与 HTTP 错误 | Core Integrations/Sub2Api、NewApi、Credits 及各积分平台 |
| 登录/刷新/选择/取消/退避用例 | Application |
| 账号列表与本机简称 | Features/Accounts |
| 四家积分、计划和登录 | Features/Credits、Application/CreditHub / CreditMonitor、Features/Authentication/CreditLoginWindow |
| 站点登录窗口 | Features/Authentication |
| 任务栏条和详情 | Features/Monitoring |
| 任务栏句柄、区域、DPI | Platform/Windows |
| 设置和加密会话 | Infrastructure/Storage |
| 样式和双色资源 | Themes |
| 复用展示能力 | Shared，确有复用后再提取 |

C# 文件与类型 PascalCase，View 和 code-behind 配对；不创建万能 Utils，也不为每个类型机械增加目录层。Core 不引用 WPF 或桌面工程。测试按功能镜像，样本只用虚构数据。

`CreditLoginWindow.xaml.cs` 中的 `DoubaoLoginMetadata` 仅筛选当前独立登录页的本站请求标识；HTTP、回执错误处理继续放 Core 的 DoubaoDesktop，不在窗口发送积分请求。
