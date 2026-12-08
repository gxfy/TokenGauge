# 同类项目文档与目录评估

核对日期：2026-10-28。按用户要求只读查看同级 DayFrame、PuzzleHub、GXtools；未修改这三个仓库。

## 查看范围

读取三个项目的 `AGENTS.md`、目录与 Markdown 清单；重点查看 `agent/project.md`、编码与架构规则、三类 notes、任务文件和文档索引。DayFrame 另查看模块地图、UI、数据模型、功能与发布清单。没有逐条导入历史过程记录或第三方技能目录的全部内容。

## 可复用的分工

| 来源 | 观察 | TokenGauge 的采用方式 |
| --- | --- | --- |
| 三个项目 | 根 AGENTS 入口 + todo + 按任务分流 | 同样的起步顺序，不把全部规范塞在根文件 |
| 三个项目 | `agent/project.md` 记事实，`architecture.md` 定边界，`code.md` 定纪律 | 保留角色，适配 C# / WPF 与 Windows |
| 三个项目 | `notes/context.md`、`build.md`、`doc.md` 分开 | 分别记录决策、验证、文档/目录变化 |
| DayFrame | 产品、模块、数据、UI、开发与发布清单独立 | 对额度、凭据、任务栏适配补专属规格 |
| GXtools | `src/`、`tests/`、`scripts/` 与开发说明适合桌面应用 | 采用顶层分工；不复制 PyQt、PyInstaller、运行配置路径 |
| PuzzleHub / GXtools | todo 只记代码功能；纯文档与目录写 doc notes | 作为本项目记录规则 |
| DayFrame / PuzzleHub | 每次提交或推送前强制收敛工作记录 | 已暂存、未暂存和未跟踪 Markdown 全部检查；无 HEAD 时检查全部文件，规则见根 AGENTS |

## 不照搬的部分

- 微信小程序/小游戏的类目、广告、云开发、包体与 Canvas 规则不适用。
- GXtools 的软件安装、管理员权限、串口和升级机制不进入额度工具。
- 当时核对的版本规则中，DayFrame 用标准语义化版本，另外两个保留下级累计值。TokenGauge 最初采用 DayFrame 的规则。现行规则见 [版本规则](../../agent/project.md#版本规则)。
- 历史上写在根入口的大段功能进度不复刻，当前状态只从 todo 和 context 查。
- 第三方技能可提供设计方法，不替代本站的额度语义、安全边界和真实任务栏验收。

## 本项目补充

将网站查询、领域额度、WPF 展示、DPAPI 存储和 Win32 适配分开，实际落点见 [模块地图](../../agent/module-map.md)。

生产代码分为 Core 与桌面两个工程，另有两个测试工程；不为预留目录创建空程序集。预留目录用占位文件保存，文档明确标注状态。`PRODUCT.md` 只作技能兼容入口，`DESIGN.md` 为视觉真源，避免出现两套产品规格或重复配色文件。
