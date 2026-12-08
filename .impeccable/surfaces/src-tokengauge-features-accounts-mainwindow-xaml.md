---
version: 1
slug: "src-tokengauge-features-accounts-mainwindow-xaml"
primary_target: "src/TokenGauge/Features/Accounts/MainWindow.xaml"
related_targets: ["src/TokenGauge/Themes/Controls.xaml","src/TokenGauge/Themes/ThemeManager.cs"]
---

THESIS: 以紧凑的原生管理面板组织账号额度，浅深两套以中性色和靛蓝操作色统一。
OWN-WORLD: Windows 任务栏额度工具；真实账号只读查询，本机简称编辑不中断。
STORY: 左侧切换账号监控和设置，内容区直接检索、选择并比较两种额度。
FIRST VIEWPORT: 侧栏标识和导航、页面标题和登录、搜索筛选刷新、稳定列宽账号表。
FORM: 用户指定参考 BigPizzaV3/CodexPlusPlus 整体管理面板；保留原生窗口、透明任务栏与现有交互。参考提交 02a23bf3b7fe5594ca906760a9f3003faad008af，AGPL-3.0，仅参考布局与视觉，自行实现 WPF；不复制代码或素材。
FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
MOTION: 一格滚轮 36 DIP，150 ms ease-out；像素虚拟化、连续目标累积、反向立即转向，尊重系统关闭动画。
