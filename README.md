<div align="center">

<img src="assets/logo.png" alt="TokenGauge Logo" width="112" height="112" />

<h1>TokenGauge</h1>

<p><strong>Windows 桌面与任务栏 AI 额度监控工具</strong><br/>只读监控多个 <code>sub2api</code> / <code>New-API</code> 站点的账号额度，查看 TRAE、WorkBuddy、豆包和 MiniMax Code 的每日积分。<br/>开启计划后，软件会在这四个平台每日定时自动签到，领取免费积分或奖励额度。</p>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-0284C7?style=flat-square&logo=windows11&logoColor=white" alt="Platform: Windows x64" />
  <img src="https://img.shields.io/badge/Stack-.NET%2010%20%C2%B7%20WPF-0F172A?style=flat-square&logo=dotnet&logoColor=white" alt="Stack: .NET 10 WPF" />
  <img src="https://img.shields.io/badge/API%20Sites-sub2api%20%C2%B7%20New--API-10B981?style=flat-square" alt="API Sites: sub2api and New-API" />
  <img src="https://img.shields.io/badge/Daily%20Credits-TRAE%20%C2%B7%20WorkBuddy%20%C2%B7%20%E8%B1%86%E5%8C%85%20%C2%B7%20MiniMax-0EA5E9?style=flat-square" alt="Daily Credits: TRAE, WorkBuddy, Doubao, MiniMax" />
</p>

<p>
  <a href="https://github.com/gxfy/TokenGauge/releases"><strong>下载最新版 ↗</strong></a> ·
  <a href="#重要提醒">重要提醒</a> ·
  <a href="#核心功能">核心功能</a> ·
  <a href="#界面预览">界面预览</a> ·
  <a href="#快速上手">快速上手</a> ·
  <a href="#安全与边界">安全与边界</a> ·
  <a href="#本地开发与构建">本地开发</a> ·
  <a href="#文档索引">文档索引</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/dashboard-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/dashboard-light.png" />
  <img src="assets/screenshots/dashboard-light.png" alt="TokenGauge 仪表盘总览" width="100%" />
</picture>

<sub>以上为 <code>--demo</code> 示例数据模式预览（自动适配浅色 / 深色主题），所有账号、站点与数值均为虚构。</sub>

</div>

---

## 重要提醒

- **平台规则与账号授权。** TokenGauge 是独立开发的第三方工具。请遵守所在地适用的法律和各平台服务条款，只连接本人账号或你有权管理的站点。开启自动签到前，请确认对应平台允许自动操作。
- **签到与兼容性。** 自动签到默认关闭。平台规则、接口调整或限流可能影响查询和签到。签到失败或结果不明时，建议先暂停该平台的自动签到，到平台网页或原客户端核对。签到资格、奖励到账和账号状态以平台显示为准。
- **下载与安装。** 请从本项目的发布渠道下载安装包。安装包目前未进行代码签名，Windows 可能显示 SmartScreen 提示。运行前请确认文件来源，并用随版本发布的 `SHA256SUMS.txt` 核对 SHA-256。
- **问题反馈。** 提交截图或日志前，请遮住账号邮箱、Cookie、登录令牌和 API Key。请勿上传本机 `Profile` 目录。
- **免责声明。** TokenGauge 供个人使用、技术学习、研究和企业内部部署等用途，软件按现状提供。在适用法律允许的范围内，作者不对因使用本软件导致的账号受限或封禁、服务中断、数据丢失及其他直接或间接损失承担责任。
- **未授予官方商业授权。** 以 TokenGauge 项目或作者名义开展商业活动，须事先取得作者授权。第三方不得冒充官方发行或收费，也不得虚称获得作者背书。未经授权开展上述活动所产生的纠纷、损失和法律责任，由开展活动的个人或组织依法承担。

---

## 核心功能

### 多站点 API 监控（自动识别站点类型）

- **统一入口自动探测**：点击侧栏「+ 添加监控」输入站点网址，程序先通过公开只读接口识别目标属于 `sub2api` 还是 `New-API`，无需用户手动区分后台类型；同一类后台可同时接入多个站点。
- **`sub2api` 角色自适应**：管理员视图涵盖全平台账号管理（保留 5h / 7d 双环进度、本地简称编辑与已选账号置顶）、用户、分组、订阅，以及个人 API 密钥、我的订阅与使用记录；普通用户仅展示个人三项。
- **`sub2api` 受限密钥**：用站点管理员发放的受限密钥查看一个或多个指定账号的 5h / 7d 额度，无需管理员账号密码或额外服务。[配置方法](docs/使用说明.md#用受限密钥查看-sub2api-账号额度)
- **`New-API` 监控与每日签到**：支持渠道健康、用户、数据与分组、全站日志以及个人 API 令牌、我的订阅与使用日志；支持站点每日签到（手动与北京时间定时），发送前核对状态并落盘本地防重日账，遇到 Turnstile 人机验证时直接引导前往网页端。
- **端点与密钥便捷复制**：`sub2api` 与 `New-API` 的密钥/令牌列表默认掩码显示，顶部提供当前站点 API 端点一键复制，仅在点击复制按钮时写入剪贴板。

### 任务栏磨砂胶囊与悬停浮层

- **无侵入贴合任务栏**：自动定位在应用图标与右侧托盘之间的空闲区域，支持自定义宽度、距托盘留白以及主界面 / 任务栏独立浅深主题；空位不足时自动隐藏，不遮挡系统图标。
- **5 秒自动轮播**：依次轮播已启用的 `sub2api`、`New-API` 站点和每日积分平台。sub2api 管理员模式显示已勾选且有并发的账号，受限密钥模式显示已勾选且有额度的账号，普通用户模式显示余额或订阅进度。
- **悬停展开明细并暂停轮播**：满足弹窗条件时（在「显示设置」中开启了至少一项可用分组的「悬停弹窗」，含已开启但尚未勾选账号的 `sub2api` 管理员站点提示），鼠标移入任务栏胶囊即暂停轮播并按行汇总各站点摘要、积分余额与 5h / 7d 剩余进度（倒计时由站点重置时间本地推导）；全部关闭或无可展示分组时弹窗不打开，轮播也不暂停。

### 四家每日免费积分监控

| 平台 | 支持范围 | 登录方式 | 每日签到与刷新 |
| :--- | :--- | :--- | :--- |
| **TRAE（国内版）** | 积分余额与可领状态 | 独立临时 WebView2 | 仅限本人免费每日签到，支持北京时间定时 |
| **WorkBuddy（国内版）** | 积分余额与可领状态 | 独立临时 WebView2 | 仅限本人免费每日签到，支持北京时间定时 |
| **豆包（电脑版）** | 免费奖励额度与签到状态 | 独立临时 WebView2（支持后台静默签到页） | 仅限本人免费每日签到，支持北京时间定时 |
| **MiniMax Code（中国版）** | M Plan 5h / 7d 窗口剩余 + 签到积分 | 独立 OAuth 设备码授权 | 窗口额度与积分分开展示，支持北京时间定时 |

> 左侧导航按需添加，未添加的监控项不会出现在侧栏、仪表盘总览、显示设置矩阵或任务栏轮播中；不需要时可通过右键菜单或卡片内「移除」随时移出。

### 安装体验与在线更新

- **免管理员安装**：提供用户级 NSIS 安装向导（`TokenGauge-<版本>-windows-x64-setup.exe`，默认安装到 `%LocalAppData%\Programs\TokenGauge`）与免安装便携压缩包（`TokenGauge-<版本>-windows-x64.zip`）。
- **在线更新**：右上角应用菜单的「检查更新」可打开「软件更新」并从 GitHub Packages 检查新版本。下载完成后校验 SHA-256，通过才缓存。启动安装向导前会再次校验。

---

## 界面预览

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/sub2-dark.png" />
        <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/sub2-light.png" />
        <img src="assets/screenshots/sub2-light.png" alt="sub2api 多站点管理端" width="100%" />
      </picture>
      <p align="center"><strong>sub2api 管理端</strong> · 全平台账号、已选置顶与 5h / 7d 双环进度</p>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/newapi-dark.png" />
        <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/newapi-light.png" />
        <img src="assets/screenshots/newapi-light.png" alt="New-API 监控与签到" width="100%" />
      </picture>
      <p align="center"><strong>New-API 监控</strong> · 渠道健康、API 令牌复制与防重每日签到</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/taskbar-hover-dark.png" />
        <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/taskbar-hover-light.png" />
        <img src="assets/screenshots/taskbar-hover-light.png" alt="任务栏胶囊与悬停详情浮层" width="100%" />
      </picture>
      <p align="center"><strong>任务栏胶囊与悬停浮层（示意图）</strong> · 示例模式浮层与胶囊场景拼装，5 秒轮播、悬停暂停与分组明细</p>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/credits-dark.png" />
        <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/credits-light.png" />
        <img src="assets/screenshots/credits-light.png" alt="每日积分与窗口额度" width="100%" />
      </picture>
      <p align="center"><strong>每日积分监控</strong> · MiniMax M Plan 窗口额度与定时领取记录</p>
    </td>
  </tr>
</table>

---

## 快速上手

打开 [GitHub Releases](https://github.com/gxfy/TokenGauge/releases) 查看更新日志，在最新版的 **Assets** 中下载 Windows x64 安装包（`TokenGauge-<版本>-windows-x64-setup.exe`）或便携包（`TokenGauge-<版本>-windows-x64.zip`）。

### 运行环境

- **操作系统**：目标支持 Windows 10 / Windows 11（x64）；当前仅在 Windows 11（x64）完成实机环境验证，Windows 10 兼容性待实测（详见 [`agent/notes/build.md`](agent/notes/build.md)）
- **运行依赖**：安装包与便携版均自包含 .NET 运行时，无需额外安装 .NET SDK；使用网页登录（WebView2）时需要系统已安装 Microsoft Edge WebView2 Runtime（Windows 11 默认内置）

### 使用步骤

1. **安装或解压运行**：双击 `TokenGauge-<版本>-windows-x64-setup.exe` 按向导完成安装（无需管理员权限），或解压 `TokenGauge-<版本>-windows-x64.zip` 后运行 `TokenGauge.exe`；首次体验也可运行 `TokenGauge.exe --demo` 查看虚构示例数据。
2. **添加监控项**：在左侧导航栏点击 **「+ 添加监控」**，按需添加 `sub2api` / `New-API` 站点（自动识别后台类型）或 TRAE / WorkBuddy / 豆包 / MiniMax 积分监控。
3. **调整任务栏展示**：在各站点内勾选需要轮播的账号，或前往 **「显示设置」** 统一配置任务栏轮播、悬停弹窗开关、胶囊宽度、距托盘留白与浅/深色主题。

### 常用交互与快捷键

| 操作 / 快捷键 | 效果 |
| :--- | :--- |
| 鼠标悬停任务栏胶囊 | 满足弹窗条件时暂停 5 秒轮播，并展开开启了「悬停弹窗」的分组明细（`sub2api` 管理员站点未勾选账号时显示勾选提示）；全部关闭或无可展示分组时不弹出，轮播继续 |
| 双击或右键任务栏胶囊 | 打开主界面（单击不打扰当前窗口焦点） |
| `Ctrl + R` | 刷新当前视图数据 |
| `Ctrl + F` | 留在或自动跳转至 API 站点（`sub2api` / `New-API`），保留当前子页签并在该页签有快捷搜索入口时聚焦搜索框 |
| `Ctrl + 1` ~ `Ctrl + 9` | 按左侧导航顺序切换主页面（仪表盘、各已添加监控页、显示设置） |

---

## 安全与边界

| 维度 | 当前实现与硬约束 |
| :--- | :--- |
| **只读监控范围** | API 站点监控不调用账号/渠道编辑、删除、重置额度、启停调度、读取上游渠道密钥，或用户/分组/密钥/订阅的写接口；每日签到仅执行本人免费普通签到，不触碰消费、邀请或付费接口。 |
| **凭据安全与来源锁定** | 发送凭据前强制通过只读公开接口校验目标站点指纹（`sub2api` / `New-API`），远端仅允许 HTTPS（仅本机 `localhost` / `127.0.0.1` / `[::1]` 允许 HTTP 调试），凭据严格锁定于已验证来源，不跟随跨域重定向。 |
| **本机加密存储** | 登录会话、令牌与设备身份均通过 Windows DPAPI（当前用户范围）加密保存在 `%LocalAppData%\TokenGauge\`，明文令牌、Cookie 与完整响应不写入日志或普通配置文件。 |
| **人机验证边界** | 站点启用 Cloudflare Turnstile 等人机验证时绝不绕过，明确提示并引导前往网页端完成。 |
| **已验证与待验证范围** | 离线自动测试、编译与 `--demo` 界面校验持续维护；真实多站点联调、各积分平台续期到账以及更多 Windows 版本 / 多屏 / 异形 DPI 任务栏组合仍以 [`agent/notes/build.md`](agent/notes/build.md) 为准。 |

---

## 本地开发与构建

开发环境准备与脚本说明见 [`setup.md`](setup.md)。在仓库根目录使用 PowerShell 可直接执行：

```powershell
# 编译解决方案（依赖本地缓存的 .NET 10 SDK，详见 setup.md）
.\scripts\build.ps1

# 运行核心单元测试 + Windows 端测试
.\scripts\test.ps1 -Windows

# 启动示例数据模式（不连接真实站点，与真实会话隔离）
.\scripts\run.ps1 -Demo

# 导出单文件可执行目录到 artifacts/TokenGauge/
.\scripts\publish.ps1

# 打包便携压缩包、NSIS 安装包及在线更新清单（artifacts/release/）
.\scripts\package-release.ps1
```

<details>
<summary><strong>目录结构速览</strong></summary>

```text
TokenGauge/
├── src/
│   ├── TokenGauge.Core/            # 跨平台纯核心：模型、规则、sub2api / New-API / 积分客户端与更新校验
│   └── TokenGauge/                 # WPF 桌面端：主界面、任务栏浮窗、WebView2 登录、DPAPI 存储与主题
├── tests/
│   ├── TokenGauge.Core.Tests/      # 核心业务逻辑、协议解析、防重日账与更新清单单元测试
│   └── TokenGauge.Windows.Tests/   # DPAPI、存储迁移、任务栏布局、视图模型与多站点监控测试
├── scripts/                        # 构建、测试、发布与 NSIS 打包脚本
├── assets/                         # 矢量 Logo（SVG/PNG）与 README 预览截图
├── agent/                          # 产品、架构、数据模型、UI 规范与构建验证记录
└── docs/                           # 用户使用说明、第三方接口契约与正式文档索引
```

</details>

---

## 文档索引

| 文档 | 内容说明 |
| :--- | :--- |
| [使用说明](docs/使用说明.md) | 面向最终用户的安装、添加监控、任务栏交互与常见问题 |
| [开发环境与打包](setup.md) | 本地 .NET 10 SDK、构建测试、NSIS 打包与在线更新发布流程 |
| [产品规格](agent/product.md) | 核心场景、术语定义、功能边界与验收标准 |
| [架构与模块地图](agent/architecture.md) | 分层边界、数据流与代码落点（配合 [module-map.md](agent/module-map.md)） |
| [视觉与交互规范](DESIGN.md) | Spatial Aurora Glass 视觉语言与设计 Token（配合 [ui-spec.md](agent/ui-spec.md)） |
| [验证与进度记录](agent/notes/build.md) | 实际执行的自动测试、界面校验与待验证项（开发任务见 [todo.md](todo.md)） |
| [全部文档索引](docs/索引.md) | 仓库内全部正式文档与外部接口参考入口 |

## 许可与声明

TokenGauge 应用代码采用 [MIT 许可证](LICENSE)，允许企业内部部署和商业使用。分发软件或其主要部分时，请按许可证保留版权和许可声明。第三方组件及相关许可见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
