# 第三方组件与许可

TokenGauge 应用代码的 MIT 许可证见 [LICENSE](LICENSE)。随包分发的第三方组件各自适用下列许可与通知。

| 组件 | 用途 | 许可与通知 |
| --- | --- | --- |
| Microsoft .NET / WPF / Windows Forms | 桌面运行时、控件、托盘 | [许可](docs/licenses/Dotnet-LICENSE.txt)、[第三方通知](docs/licenses/Dotnet-ThirdPartyNotices.txt) |
| Microsoft.Web.WebView2 | 网站登录窗口 | [许可](docs/licenses/WebView2-LICENSE.txt)、[通知](docs/licenses/WebView2-NOTICE.txt) |
| Interop.UIAutomationClient | Windows 无障碍接口 | [MIT 许可](docs/licenses/Interop.UIAutomationClient-LICENSE.txt) |

WebView2 Runtime 仍需在目标 Windows 中可用，未打包固定版本浏览器。NuGet 包版本见工程文件。

xUnit 与 Microsoft.NET.Test.Sdk 仅用于开发测试，不进入应用运行包。GitHub UI 技能只作为设计参考，未复制其代码或素材；来源与许可核对见 [技能评估](docs/references/ui-skills.md)。应用图标与品牌 Logo（`assets/logo.svg`、`assets/logo.png`、`src/TokenGauge/Assets/TokenGauge.ico`）为项目原创自制几何矢量图形。

便携包中的原始许可文件位于 `licenses/`，仓库内位于 `docs/licenses/`。

TRAE、WorkBuddy、豆包三家积分接口依据官方规则及 MIT 项目 EchoBird 的公开契约独立实现，未复制其业务代码或素材，未将其作为运行依赖；固定参考提交及验证边界见 [每日积分参考](docs/references/desktop-credits.md)。MiniMax Code、`sub2api` 与 `New-API` 客户端均依据对应公开接口契约独立实现（见 `docs/references/minimax-code.md`、`sub2api.md`、`new-api.md`），未引入其代码或素材。

Windows 安装包由 NSIS（Nullsoft Scriptable Install System）生成。NSIS 主体采用 zlib/libpng 许可，所用 LZMA 模块采用 Common Public License 1.0，附链接例外，详见 [NSIS 许可](https://nsis.sourceforge.io/License)。TokenGauge 的安装脚本、发布脚本和应用内更新器均为独立实现。
