---
name: "TokenGauge"
description: "Windows 原生空间毛玻璃桌面额度与积分监控界面规范（Morning Mist & Midnight Aurora）"
colors:
  background-light: "#DCEAF8"
  background-dark: "#070C18"
  surface-light: "#C2FFFFFF"
  surface-dark: "#A0101829"
  surface-elevated-light: "#E6FFFFFF"
  surface-elevated-dark: "#C6182238"
  glass-dock-light: "#B2FFFFFF"
  glass-dock-dark: "#980E1626"
  glass-pill-active-light: "#FFFFFFFF"
  glass-pill-active-dark: "#DC222D45"
  subtle-light: "#82E3EDF9"
  subtle-dark: "#781A2338"
  hover-light: "#A6DDEAF7"
  hover-dark: "#96243049"
  text-light: "#0F172A"
  text-dark: "#F1F5F9"
  secondary-text-light: "#334155"
  secondary-text-dark: "#CBD5E1"
  muted-light: "#5C6B82"
  muted-dark: "#8FA0B8"
  primary-action-light: "#0F172A"
  primary-action-dark: "#F8FAFC"
  on-primary-action-light: "#FFFFFF"
  on-primary-action-dark: "#090D16"
  accent-light: "#0284C7"
  accent-dark: "#38BDF8"
  success-light: "#047857"
  success-dark: "#34D399"
  warning-light: "#B45309"
  warning-dark: "#FBBF24"
  danger-light: "#DC2626"
  danger-dark: "#FB7185"
  ring-ok-light: "#10B981"
  ring-ok-dark: "#34D399"
  ring-warn-light: "#F59E0B"
  ring-warn-dark: "#FBBF24"
  ring-danger-light: "#E11D48"
  ring-danger-dark: "#FB7185"
  popover-glass-light: "#F2F8FBFF"
  popover-glass-dark: "#F00E131E"
  brand-sub2-light: "#0284C7"
  brand-sub2-dark: "#38BDF8"
  brand-trae-light: "#059669"
  brand-trae-dark: "#34D399"
  brand-workbuddy-light: "#0891B2"
  brand-workbuddy-dark: "#22D3EE"
  brand-doubao-light: "#EA580C"
  brand-doubao-dark: "#FB923C"
  taskbar-hit-layer: "Transparent"
typography:
  page-title:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "21px"
    fontWeight: 700
  section-title:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "13.5px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "13.5px"
    fontWeight: 400
  badge:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "11px"
    fontWeight: 600
  taskbar-name:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "11.5px"
    fontWeight: 600
  taskbar-quota:
    fontFamily: "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"
    fontSize: "13px"
    fontWeight: 700
rounded:
  progress: "2px"
  checkbox: "5px"
  badge: "10px"
  control: "10px"
  dock: "18px"
  taskbar-pill: "15px"
  card: "16px"
  hero: "18px"
---

# Design System: TokenGauge

## 视觉哲学：空间毛玻璃仪表台（Spatial Glass & Atmospheric Cockpit）

彻底摒弃传统不透明平铺管理后台的旧形态，采用无边框沉浸式窗口、Windows 11 系统级亚克力毛玻璃、四层极光背景与左侧全高悬浮玻璃导航岛，打造全新的现代桌面工具体验：

- **真毛玻璃 + 纯净流动极光背景**：[ThemeManager.cs](src/TokenGauge/Themes/ThemeManager.cs) 通过 Windows 11 DWM 原生属性开启系统大圆角（`DWMWA_WINDOW_CORNER_PREFERENCE`）与亚克力毛玻璃（`DWMWA_SYSTEMBACKDROP_TYPE = 3`），配合对角线渐变基底与四重鲜明极光弥散球（浅色「Morning Mist 晨雾极光」/ 深色「Midnight Aurora 深空极光」），已移除背景网格线；前景磨砂玻璃卡片适度提透，四重极光球通过 `RenderTransform` 缓慢呼吸漂移，关闭系统动画后背景静止，启用高对比时使用系统色。
- **流体玻璃微动效与仪表增长特效**：[MotionEffects.cs](src/TokenGauge/Shared/MotionEffects.cs) 驱动整套轻量硬件加速特效——切页时内容丝滑上浮淡入，进度环通过 `StrokeDashOffset` 从 0% 顺时针快速扫至目标值（配像素同频柔光外晕），长条进度条从 0% 伸展并扫过一道晶透高光，百分比与核心金额数字同步从 0 快速计数至目标值；仪表盘磁贴、sub2 仪表行与资产卡支持鼠标跟随聚光 + 镜面发光边框与 `-2 DIP` 轻盈微升，英雄卡入场附斜角流光掠影，活跃监控指示点带柔和呼吸脉动。
- **镜面折光玻璃卡片**：前景卡片使用半透明玻璃表面 + 上亮下隐的线性渐变镜面折光边框（`GlassBorderBrush` / `GlassHeroBorderBrush`）与轻盈环境柔影；高对比模式下自动关闭光晕与半透明并回退至 Windows 系统色。
- **左侧全高悬浮玻璃导航岛**：顺应桌面端左侧导航习惯，[Controls.xaml](src/TokenGauge/Themes/Controls.xaml) 将各页面入口收入左侧独立悬浮的磨砂玻璃圆角晶岛（宽 204 DIP、边距 `14,12,0,12`、圆角 18 DIP），内含品牌顶标、固定总览、可滚动监控列表和底部偏好入口、14.5 DIP 原生矢量图标与纯文本 `Header`；右侧工作区顶部保留 38 DIP 无框 `WindowChrome` 轻盈拖拽条与右上的应用菜单及窗口控制键。菜单使用共享浮层色和圆角，位于最小化按钮左侧。
- **高对比极简操作与精准信号**：主操作按钮浅色墨黑/深色雪白，交互焦点与胶囊开关使用钴青色，额度三档使用翡翠绿（`>25%`）、琥珀金（`11–25%`）、朱砂红（`<=10%`）；全站 6 监控源的状态圆点统一采用三态语义灯——正常为蓝色（`AccentBrush`）、有问题/异常为红色（`DangerBrush`）、未登录/未配置为灰色（`MutedBrush`）。

## 全新页面与任务栏几何

- **主窗口**：默认 `1180×780 DIP`，最小 `1040×660 DIP`，最大化时贴合当前显示器工作区。工作区等于整屏且检测到自动隐藏任务栏时，为对应边缘留出 2 个设备像素。最大化时切换为直角，右上角显示双框“向下还原”图标；底栏 30 DIP 呈现状态与 `Ctrl+R` / `Ctrl+F` / `Ctrl+1–9` 键帽提示。
- **仪表盘**：顶部全景玻璃指挥带，中层三列「监控总览」按已添加的监控排列。下方是 sub2api 实时概览和行动雷达。
- **sub2 监控**：顶部融合指挥带 + 一体化搜索滤波栏 + **全宽横向精密玻璃仪表轨道**（每行含勾选、全名/套餐分组/内联简称、状态与轮播胶囊、并发块，以及右侧并排的 44×44 / 4 DIP 柔光微环配 18 DIP Bold 大数字计数与倒计时）。
- **积分页**：TRAE、WorkBuddy、豆包和 MiniMax 各有独立配色的横幅卡，下方展示明细、领取记录和计划。
- **显示设置**：左侧是外观和刷新设置，右侧按已添加的监控列出轮播和悬停弹窗开关。底栏保留保存按钮。
- **任务栏监控条**：外层 `Bar` 保持完全透明，并显式关闭 `TaskbarWindow` 的 Windows 11 DWM 非客户区边框与圆角描边（`DWMNCRP_DISABLED` / `DWMWCP_DONOTROUND` / `DWMWA_COLOR_NONE`），彻底去除外层长条灰框，仅在右侧纯净悬浮一枚高 32 DIP、`CornerRadius="15"` 的折光磨砂微胶囊（含呼吸状态微点、名称与副行、1×16 渐变竖线、20×20 / 2.4 DIP 精雕微环配 13 DIP Bold 百分比；轮播切换带微滑与圆环增长动效；余额/积分帧隐藏微环直显大字；无轮播内容时隐藏全部文字并收窄为约 94×32 DIP 胶囊，以两端羽化的双峰电脉冲单向微动画代之，未登录时切柔和琥珀色，关闭动画或高对比时退回静态波形）。
- **悬停详情浮层**：宽 560 DIP、最大高 540 DIP、圆角 16 DIP，内嵌柔和极光底晕、6 平台专属色标、展开时带 0→目标伸展的 3.5 DIP 流光迷你水位条与 126 DIP 恒速往返跑马灯。
