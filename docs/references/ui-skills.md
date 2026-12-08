# GitHub UI 技能评估

核对日期：2026-10-28。用户要求从 GitHub 寻找适合本项目的 UI 技能。

## CodexPlusPlus 管理面板参考 · 2026-10-29

用户指定整体管理面板风格。核对 GitHub `BigPizzaV3/CodexPlusPlus`，提交 `02a23bf3b7fe5594ca906760a9f3003faad008af`，许可为 AGPL-3.0。参考其中的紧凑导航、中性表面、靛蓝操作色及分组设置，自行编写 WPF 布局和滚动行为；没有引入该项目的代码、字体、图标或图片。

在核对的 App.tsx 中，部分设置定位调用 `scrollIntoView({ behavior: "smooth" })`；样式提供原生 overflow 滚动及减少动态规则，未在已检查文件中发现普通滚轮的专用动画库。这不能证明其所有滚轮场景使用同一实现。TokenGauge 采用独立的像素滚轮步长和短时缓出，并尊重 Windows 客户区动画设置。参考源码与界面图不进入发布目录；用户撤回的附件未用于设计。

## 本轮重设计采用 · 2026-10-28

用户不满意上一版主面板和任务栏，本轮重新设计，并明确选择“跟随系统，浅深两套”。实际读取了下列已安装技能，在线核对 GitHub 仓库、LICENSE 和提交记录；没有重复安装，也没有引入应用运行依赖。

| 来源 | 核对提交 / 许可 | 采用的规则 |
| --- | --- | --- |
| [pbakaus/impeccable](https://github.com/pbakaus/impeccable) | `8409a564d1baee90b2dde4f7a8f06288838e3921` / Apache-2.0 | Operate 模式的信息层级、固定列与数字、状态和焦点、双主题实看、独立收尾审查与设计文档 |
| [nextlevelbuilder/ui-ux-pro-max-skill](https://github.com/nextlevelbuilder/ui-ux-pro-max-skill) | `28b3b8dee8c976df4fa3e94aed4e092ad43fcb03` / MIT | WPF 栈的 ObservableCollection、样式/模板与关注点分离，以及平台控件和可访问性检查 |

两次自动设计系统搜索返回偏营销网页的布局与字体，未直接采用；按原生桌面任务取舍。Impeccable 自动平台识别不包含 WPF，网页 HTML/CSS 检测器不用于本项目。没有使用 iOS/Android 规则冒充 Windows 规范。

本轮采用共享主题 token、左导航、账号表和分组设置；任务栏保留固定几何，悬停表仍为一账号一行。具体实现与验证见 [视觉规范](../../DESIGN.md)、[重设计约定](../../agent/design/desktop-redesign.md) 和 [构建记录](../../agent/notes/build.md)。这些技能提供设计指导，不提供网站接口或任务栏注入能力。

## 前版参考来源

仓库：[palamut62/ui-design-skills-pack](https://github.com/palamut62/ui-design-skills-pack)。本次读取的 main 提交为 `4ffc9d638e32f1332fc7ac74e3060e6278743d4b`；已检查根 LICENSE，声明 MIT。

| 技能 | 仓库路径 | 本项目用途 |
| --- | --- | --- |
| Fluent Windows 11 UI | `skills/07-fluent-windows-11-ui/SKILL.md` | Windows 控件、排版、资源 token、主题、状态和键盘焦点 |
| Floating Tool Window | `skills/11-floating-tool-window/SKILL.md` | 小窗尺寸、拖动区域、菜单、定位、长文本提示 |

两份技能此前已安装在当前用户技能目录并已读取；**没有复制其代码或素材进入本仓库**，也不增加应用运行依赖。本轮不再将旧版视觉作为新布局的约束。

## 本项目取舍

- Fluent 的平台一致性适用；WPF 使用 ResourceDictionary，不直接套网页 CSS。
- Floating Tool Window 的拖动、定位与恢复原则适用；其中 180～420px 的面板高度与微型表单不适合任务栏条。
- 所选技能都不是站点接口或任务栏原生集成方案，不能据此声称支持 Windows 11 所有任务栏布局。
- 导航与分组以当前任务为准；当前账号页使用卡片与双额度环，概览只取现有监控数据，不增加装饰透明玻璃或无关统计。
- 主界面卡片与悬停行使用共享 token，额度、状态和倒计时位置保持稳定；双色、高对比、焦点、长文和 DPI 分别记录验证范围。

## 验收与维护

当前已实现共享主题/控件样式、账号卡片、配置页和紧凑悬停详情，浅/深渲染图已检查；本次审查采用已安装的 UI/UX Pro Max 技能核对 WPF、焦点、减少动态和可访问性，未新增第三方代码或素材。真实输入、任务栏兼容和完整 DPI 验收仍需继续。后续 UI 变更同时更新 [视觉规范](../../DESIGN.md)、[界面规格](../../agent/ui-spec.md) 和必要的实现记录。

技能依赖保持在用户环境中；仓库文档保留来源、版本和用途。如果以后复制其实现片段、图标、字体或其他资产，先重新核对授权并保留所需通知。应用本身的开源许可证尚未由用户确定。
