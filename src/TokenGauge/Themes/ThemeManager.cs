using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace TokenGauge;

public static class ThemeManager
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);

    private const uint DwmwaUseImmersiveDarkMode = 20;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaSystemBackdropType = 38;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmsbtTransientWindow = 3; // Windows 11 原生 Acrylic 亚克力毛玻璃

    public static event Action? ThemeApplied;

    public static bool IsLight(string preference, bool taskbar = false) => preference == "Light" || preference != "Dark" &&
        (int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            taskbar ? "SystemUsesLightTheme" : "AppsUseLightTheme", 1) != 0;

    public static bool CurrentIsLight { get; private set; }

    public static void Apply(string preference)
    {
        var light = CurrentIsLight = IsLight(preference);
        var resources = System.Windows.Application.Current.Resources;

        // 空间毛玻璃双主题色板：
        // 浅色（Morning Mist 晨雾冰晶）：高透冰白磨砂玻璃 + 柔润晨雾氛围底 + 深曜石高对比操作
        // 深色（Midnight Aurora 极夜深空）：半透明深空黑曜玻璃 + 极光星云弥散底 + 晶透雪白主操作
        var palette = new Dictionary<string, (string Light, string Dark)>
        {
            // 窗口底色与半透明玻璃表面（稍微更通透以透出丰富的极光背景与 Win11 亚克力）
            ["BackgroundBrush"] = ("#DCEAF8", "#070C18"),
            ["SurfaceBrush"] = ("#C2FFFFFF", "#A0101829"),
            ["SurfaceElevatedBrush"] = ("#E6FFFFFF", "#C6182238"),
            ["GlassCardStrongBrush"] = ("#DCFFFFFF", "#C0131B2E"),
            ["GlassDockBrush"] = ("#B2FFFFFF", "#980E1626"),
            ["GlassPillActiveBrush"] = ("#FFFFFFFF", "#DC222D45"),
            ["SubtleBrush"] = ("#82E3EDF9", "#781A2338"),
            ["HoverBrush"] = ("#A6DDEAF7", "#96243049"),
            ["BorderBrush"] = ("#A8D0DFEE", "#3A94A8CC"),
            ["DividerBrush"] = ("#70C5D4E6", "#288CA0C4"),

            // 兼容旧引用键（侧栏/底栏玻璃化）
            ["RailBrush"] = ("#B5F2F6FC", "#A60B0F18"),
            ["RailDeepBrush"] = ("#B5F2F6FC", "#A60B0F18"),
            ["RailBorderBrush"] = ("#88D4DFEC", "#2E94A8CC"),
            ["RailTextBrush"] = ("#0F172A", "#F8FAFC"),
            ["RailMutedBrush"] = ("#55647B", "#94A3B8"),
            ["RailActiveBrush"] = ("#FFFFFFFF", "#D61F283B"),
            ["RailHoverBrush"] = ("#80E2EBF5", "#701C2436"),
            ["RailIndicatorBrush"] = ("#0284C7", "#38BDF8"),
            ["RailLogoBackgroundBrush"] = ("#0F172A", "#F8FAFC"),
            ["RailLogoForegroundBrush"] = ("#FFFFFF", "#090D16"),

            // 文本层级
            ["TextBrush"] = ("#0F172A", "#F1F5F9"),
            ["SecondaryTextBrush"] = ("#334155", "#CBD5E1"),
            ["MutedBrush"] = ("#5C6B82", "#8FA0B8"),

            // 主操作与钴青交互强调
            ["PrimaryActionBrush"] = ("#0F172A", "#F8FAFC"),
            ["PrimaryActionHoverBrush"] = ("#1E293B", "#E2E8F0"),
            ["OnPrimaryActionBrush"] = ("#FFFFFF", "#090D16"),

            ["AccentBrush"] = ("#0284C7", "#38BDF8"),
            ["OnAccentBrush"] = ("#FFFFFF", "#051926"),
            ["AccentSubtleBrush"] = ("#B8E0F2FE", "#440EA5E9"),

            // 磨砂输入框与超细滚动条
            ["InputBackgroundBrush"] = ("#C8FFFFFF", "#900C111B"),
            ["InputBorderBrush"] = ("#B0C9D6E6", "#4294A8CC"),
            ["ScrollThumbBrush"] = ("#4664748B", "#4A94A3B8"),
            ["ScrollThumbHoverBrush"] = ("#88475569", "#8E94A3B8"),

            // 信号语义色
            ["SuccessBrush"] = ("#047857", "#34D399"),
            ["WarningBrush"] = ("#B45309", "#FBBF24"),
            ["DangerBrush"] = ("#DC2626", "#FB7185"),

            // 发光圆环色
            ["RingOkBrush"] = ("#10B981", "#34D399"),
            ["RingWarnBrush"] = ("#F59E0B", "#FBBF24"),
            ["RingDangerBrush"] = ("#E11D48", "#FB7185"),
            ["RingTrackBrush"] = ("#66CBD5E1", "#3694A3B8"),
            ["DangerWashBrush"] = ("#CCFFF2F3", "#982A1219"),

            // 通透胶囊徽章
            ["GreenBadgeBackground"] = ("#C8DCFCE7", "#3810B981"),
            ["GreenBadgeForeground"] = ("#047857", "#6EE7B7"),
            ["WarningBadgeBackground"] = ("#D0FEF3C7", "#38F59E0B"),
            ["WarningBadgeForeground"] = ("#B45309", "#FCD34D"),
            ["PurpleBadgeBackground"] = ("#C8E0F2FE", "#380EA5E9"),
            ["PurpleBadgeForeground"] = ("#0369A1", "#7DD3FC"),
            ["NeutralBadgeBackground"] = ("#A8E2E8F0", "#3094A3B8"),
            ["NeutralBadgeForeground"] = ("#334155", "#CBD5E1"),
            ["DangerBadgeBackground"] = ("#D4FEE2E2", "#40F43F5E"),
            ["DangerBadgeForeground"] = ("#DC2626", "#FDA4AF"),

            // 6 监控源专属品牌色标
            ["BrandSub2Brush"] = ("#0284C7", "#38BDF8"),
            ["BrandTraeBrush"] = ("#059669", "#34D399"),
            ["BrandWorkBuddyBrush"] = ("#0891B2", "#22D3EE"),
            ["BrandDoubaoBrush"] = ("#EA580C", "#FB923C"),

            // 氛围极光光晕色彩（铺设于背景层，透出玻璃质感）
            ["AuroraOrb1Brush"] = ("#587DD3FC", "#441D4ED8"),
            ["AuroraOrb2Brush"] = ("#4E6EE7B7", "#360D9488"),
            ["AuroraOrb3Brush"] = ("#44FDBA74", "#2E6D28D9"),
            ["AuroraGridLineBrush"] = ("#120F172A", "#0DFFFFFF"),

            // 悬停弹窗高不透明玻璃底（保证浮在任意桌面窗口上清晰易读）
            ["PopoverGlassBrush"] = ("#F2F8FBFF", "#F00E131E")
        };

        foreach (var (key, colors) in palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? colors.Light : colors.Dark));
            brush.Freeze();
            resources[key] = brush;
        }

        // 镜面玻璃折光边框（顶部微亮高光，底部自然隐去，塑造真实立体玻璃边缘）
        var glassBorder = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#F2FFFFFF" : "#3EFFFFFF"),
            (Color)ColorConverter.ConvertFromString(light ? "#68CBD5E1" : "#1494A3B8"),
            new Point(0, 0), new Point(0, 1));
        glassBorder.Freeze();
        resources["GlassBorderBrush"] = glassBorder;

        var glassHeroBorder = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#FFFFFFFF" : "#4EFFFFFF"),
            (Color)ColorConverter.ConvertFromString(light ? "#7093C5FD" : "#1E38BDF8"),
            new Point(0, 0), new Point(1, 1));
        glassHeroBorder.Freeze();
        resources["GlassHeroBorderBrush"] = glassHeroBorder;

        // 顶部英雄卡 / 金融黑卡氛围渐变底
        var heroSurface = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#E6FFFFFF" : "#C8141E30"),
            (Color)ColorConverter.ConvertFromString(light ? "#CCF0F7FF" : "#B80D1320"),
            new Point(0, 0), new Point(1, 1));
        heroSurface.Freeze();
        resources["HeroGlassBrush"] = heroSurface;


        // 三家积分专属极光微光卡底
        var traeHero = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#E8FFFFFF" : "#C80D221D"),
            (Color)ColorConverter.ConvertFromString(light ? "#CCE8FBF3" : "#B80F1623"),
            new Point(0, 0), new Point(1, 1));
        traeHero.Freeze();
        resources["TraeHeroBrush"] = traeHero;

        var workBuddyHero = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#E8FFFFFF" : "#C80D202A"),
            (Color)ColorConverter.ConvertFromString(light ? "#CCE6F8FC" : "#B80F1623"),
            new Point(0, 0), new Point(1, 1));
        workBuddyHero.Freeze();
        resources["WorkBuddyHeroBrush"] = workBuddyHero;

        var doubaoHero = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#E8FFFFFF" : "#C8271811"),
            (Color)ColorConverter.ConvertFromString(light ? "#CCFFF3E8" : "#B8111520"),
            new Point(0, 0), new Point(1, 1));
        doubaoHero.Freeze();
        resources["DoubaoHeroBrush"] = doubaoHero;

        var miniMaxHero = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#E8FFFFFF" : "#C824112B"),
            (Color)ColorConverter.ConvertFromString(light ? "#CCFCEBF6" : "#B8121324"),
            new Point(0, 0), new Point(1, 1));
        miniMaxHero.Freeze();
        resources["MiniMaxHeroBrush"] = miniMaxHero;

        // 丰富层次的极光氛围渐变底（搭配 Win11 系统级亚克力透出流动光感）
        var backdropTint = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        if (light)
        {
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#CBD3E9FF"), 0.0));
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#C6E1F4F7"), 0.52));
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#CBEADFFE"), 1.0));
        }
        else
        {
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#D009142B"), 0.0));
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#CC0A1C30"), 0.52));
            backdropTint.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#D0161030"), 1.0));
        }
        backdropTint.Freeze();
        resources["WindowBackdropTintBrush"] = backdropTint;

        // 四重极光氛围弥散球（色彩更鲜明饱满、过渡丝滑，透出毛玻璃层次感）
        Brush RadialGlow(string centerHex, string midHex)
        {
            var g = new RadialGradientBrush();
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(centerHex), 0));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(midHex), 0.5));
            g.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            g.Freeze();
            return g;
        }
        resources["AmbientGlowPrimary"] = light
            ? RadialGlow("#A838BDF8", "#5460A5FA")
            : RadialGlow("#902563EB", "#420EA5E9");
        resources["AmbientGlowSecondary"] = light
            ? RadialGlow("#982DD4BF", "#4A34D399")
            : RadialGlow("#7E0D9488", "#3810B981");
        resources["AmbientGlowTertiary"] = light
            ? RadialGlow("#8EA78BFA", "#40C084FC")
            : RadialGlow("#787C3AED", "#346366F1");
        resources["AmbientGlowQuaternary"] = light
            ? RadialGlow("#7EFBBF24", "#36FDBA74")
            : RadialGlow("#620284C7", "#2622D3EE");

        if (SystemParameters.HighContrast)
        {
            var window = SystemColors.WindowBrush;
            var text = SystemColors.WindowTextBrush;
            var highlight = SystemColors.HighlightBrush;
            var highlightText = SystemColors.HighlightTextBrush;

            foreach (var key in new[]
            {
                "BackgroundBrush", "WindowBackdropTintBrush", "SurfaceBrush", "SurfaceElevatedBrush",
                "GlassCardStrongBrush", "GlassDockBrush", "GlassPillActiveBrush", "SubtleBrush", "HoverBrush",
                "RailBrush", "RailDeepBrush", "RailActiveBrush", "RailHoverBrush", "InputBackgroundBrush",
                "AccentSubtleBrush", "GreenBadgeBackground", "WarningBadgeBackground", "PurpleBadgeBackground",
                "NeutralBadgeBackground", "DangerBadgeBackground", "RingTrackBrush", "DangerWashBrush",
                "PopoverGlassBrush", "HeroGlassBrush", "TraeHeroBrush", "WorkBuddyHeroBrush", "DoubaoHeroBrush", "MiniMaxHeroBrush"
            }) resources[key] = window;

            foreach (var key in new[]
            {
                "BorderBrush", "DividerBrush", "RailBorderBrush", "InputBorderBrush", "GlassBorderBrush", "GlassHeroBorderBrush",
                "TextBrush", "SecondaryTextBrush", "MutedBrush", "RailTextBrush", "RailMutedBrush",
                "RailIndicatorBrush", "ScrollThumbBrush", "ScrollThumbHoverBrush",
                "SuccessBrush", "WarningBrush", "DangerBrush", "RingOkBrush", "RingWarnBrush", "RingDangerBrush",
                "GreenBadgeForeground", "WarningBadgeForeground", "PurpleBadgeForeground",
                "NeutralBadgeForeground", "DangerBadgeForeground",
                "BrandSub2Brush",
                "BrandTraeBrush", "BrandWorkBuddyBrush", "BrandDoubaoBrush"
            }) resources[key] = text;

            resources["AmbientGlowPrimary"] = resources["AmbientGlowSecondary"] = resources["AmbientGlowTertiary"] = resources["AmbientGlowQuaternary"] = Brushes.Transparent;
            resources["AuroraGridLineBrush"] = Brushes.Transparent;
            resources["AccentBrush"] = highlight;
            resources["OnAccentBrush"] = highlightText;
            resources["PrimaryActionBrush"] = highlight;
            resources["PrimaryActionHoverBrush"] = highlight;
            resources["OnPrimaryActionBrush"] = highlightText;
            resources["RailLogoBackgroundBrush"] = highlight;
            resources["RailLogoForegroundBrush"] = highlightText;
        }

        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = light ? 24 : 26,
            ShadowDepth = light ? 4 : 6,
            Direction = 270,
            Opacity = light ? 0.065 : 0.36,
            Color = light ? (Color)ColorConverter.ConvertFromString("#1E3A5F") : Colors.Black
        };
        shadow.Freeze();
        resources["CardShadowEffect"] = shadow;

        var dockShadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 14,
            ShadowDepth = 2,
            Direction = 270,
            Opacity = light ? 0.08 : 0.34,
            Color = light ? (Color)ColorConverter.ConvertFromString("#0F172A") : Colors.Black
        };
        dockShadow.Freeze();
        resources["NavItemShadowEffect"] = dockShadow;

        foreach (Window window in System.Windows.Application.Current.Windows) ApplyChrome(window);
        ThemeApplied?.Invoke();
    }

    public static void ApplyChrome(Window window)
    {
        // 任务栏监控条为透明分层悬浮窗口，禁止施加 DWM 圆角或系统边框，避免外层出现灰框
        if (window is TaskbarWindow) return;

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;

        var dark = CurrentIsLight ? 0 : 1;
        _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        // Windows 11 常规窗口采用大圆角，最大化时切换直角贴合屏幕边角（旧版 Windows 自动忽略无异常）
        var corner = window.WindowState == WindowState.Maximized ? DwmwcpDoNotRound : DwmwcpRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        const int noBackdrop = 1;
        var backdrop = SystemParameters.HighContrast ? noBackdrop : DwmsbtTransientWindow;
        _ = DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
    }

    public static Brush Brush(string key) => System.Windows.Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
}
