# 测试目录

| 工程 | 内容 |
| --- | --- |
| TokenGauge.Core.Tests | 额度换算、缺失/非法字段、容量/选择筛选、多站点 `sub2api` 与 `New-API` 自动探测及协议解析（`Sub2UniversalTests`、`NewApiUniversalTests`）、四家积分与签到契约（`CreditTests`）、在线更新版本比较与来源/校验规则（`AppUpdateTests`）、任务栏轮播顺序、空位与按钮避让、倒计时边界、全屏与浮层判定 |
| TokenGauge.Windows.Tests | Unicode 简称、设置边界/顺序、多站点与动态监控编排（`MultiSiteAndDynamicMonitorTests`）、`New-API` 监控与防重签到日账（`NewApiMonitorTests`）、DPAPI 会话与未知 schema 保护（`StorageTests`）、四家积分监控与独立 DPAPI 存储（`CreditMonitorTests`、`CreditStorageTests`）、更新控制器与安装包复检（`UpdateControllerTests`）、输入框占位提示与焦点（`InputControlTests`）、已选列表/零并发/避免视图重置/编辑延迟重筛 |
| Fixtures | 预留；目前虚构样本内联在测试中 |

默认测试离线，不依赖真实账号或管理员权限。`scripts/test.ps1 -Windows` 运行两个工程。

实际测试数量、运行结果与待验范围统一见 [构建记录](../agent/notes/build.md)。

## 示例运行检查

示例模式包含计时、状态与窗口运行检查，可通过 `--demo --capture <目录> --smoke-test` 触发，覆盖：

- 280 / 340 DIP 真实监控条下的弹窗居中与左右屏幕边缘坐标、`sub2api` / `New-API` / 积分帧的定时轮播、全零并发时展开悬停、编辑焦点/光标/中文文本、失焦提交、切回 `sub2api`「账号管理」或点击刷新后已选账号置顶并回到顶部、倒计时本地推进、原生层级恢复、关闭主窗口后仍位于任务栏上方。
- 恒速名称滚动与关闭/重开生命周期、圆环实际描边、真实自动化节点的额度标签、跨页搜索聚焦、卡片旧数据状态/成功时间、60 张卡片布局/渲染耗时，以及模拟铺满屏幕的有主窗口浮层及退出后的恢复（无法激活浮层为前台时明确跳过该项）。
- 输出浅/深双色、仪表盘、多站点 `sub2api`（管理端/用户端）、`New-API`、四家积分页、设置、最小窗口、长名称/旧数据、全部空闲和搜索空态等 WPF 渲染图，定位报告包含 `above taskbar`。

WebView2 和登录页导航在实际站点上单独验证。实际截图软件快捷键、原生鼠标路径、真实输入法候选交互、真实登录及多 DPI 矩阵等另行实机验收，不混称为单元测试。

## 积分与签到测试专项

- **Core（`CreditTests`）**：使用虚构响应核对四家（TRAE、WorkBuddy、豆包、MiniMax Code）固定来源、禁用自动重定向、429 限流、512 KiB 正文上限与超时、TRAE PKCE 回调与平铺/包装响应格式、WorkBuddy 分页完整性、豆包业务码（0/4/6 受理边界与非法嵌套错误拦截）、MiniMax Code OAuth 设备码/窗口额度与积分批次解析，以及积分轮播顺序。
- **Windows（`CreditMonitorTests`、`CreditStorageTests`、`NewApiMonitorTests`）**：覆盖发送前落盘、失败后先核对再手动重试、重启/重连保留历史、自动计划不循环重发不明请求、已领取与未知资格拦截、保存失败停领、取消后只读确认、每平台互斥、网络退避下本地操作、草稿保持、北京时间计划/回退与跨日恢复，以及四家与多站点独立 DPAPI 隔离、固定设备身份、损坏保护和 Demo 隔离。
- **示例运行检查（`CreditRuntimeChecks`）**：检查四家积分页渲染、最小窗口固定保存栏、输入焦点/选区、空/旧态、积分轮播保持与悬停明细行。真实认证、到账与在线签到不在自动化测试内。
