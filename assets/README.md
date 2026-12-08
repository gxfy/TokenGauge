# 素材目录

保存需要持续维护的品牌图标源文件、README 展示图与制作说明。

## 当前资产

| 路径 | 说明 |
| --- | --- |
| `assets/logo.svg` | TokenGauge 原创自制矢量主标（512×512，深空极光双环 × 棱面 Token 晶体 × 底部任务栏微胶囊） |
| `assets/logo.png` | 由 `assets/logo.svg` 2× 超采样导出的 512×512 透明底 PNG，供 `README.md` 顶部展示 |
| `assets/screenshots/` | 基于 `--demo` 示例数据模式渲染的浅/深色预览图（仪表盘、sub2api、New-API、每日积分，以及由示例浮层与胶囊拼装的任务栏悬停示意图），仅用于 `README.md` 展示，不打入发布目录 |

应用编译图标位于 `src/TokenGauge/Assets/TokenGauge.ico`（包含 `16 / 24 / 32 / 48 / 64 / 128 / 256` 七档 32-bit PNG 帧，由 `assets/logo.svg` 导出，小尺寸档位适度加粗线宽以保证托盘清晰度）；主界面侧边栏品牌标志（`MainWindow.xaml` 与 `Controls.xaml`）采用同源 WPF 矢量几何，随系统 DPI 无损缩放。

## 使用约定

- 随程序发布的编译资源放 `src/TokenGauge/Assets/`，本目录保留制作源、README 展示图与来源说明；`scripts/publish.ps1` 不会将 `assets/` 复制到发布目录 `artifacts/TokenGauge/`。
- 开发验证截图和临时产物放系统临时目录，不提交到仓库，也不写入发布目录。
- README 预览截图一律来自 `--demo` 虚构数据模式，严禁包含真实站点域名、账号邮箱、密钥或个人数据。
- 引入外部图标、字体或图片时先核对来源与许可证；自制资源在此记录用途与导出方式。
