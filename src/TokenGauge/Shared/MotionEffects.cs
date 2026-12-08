using System.Globalization;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Ellipse = System.Windows.Shapes.Ellipse;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using ProgressBar = System.Windows.Controls.ProgressBar;
using Size = System.Windows.Size;
using TextBlock = System.Windows.Controls.TextBlock;

namespace TokenGauge;

/// <summary>
/// 空间毛玻璃交互动效引擎：负责切页浮现、进度环与进度条 0→目标值增长、
/// 百分比/金额快速计数、玻璃卡片鼠标跟随高光、英雄卡流光掠影与极光缓慢呼吸。
/// 全部遵循系统减少动态（ClientAreaAnimation）与高对比度回退。
/// </summary>
public static partial class MotionEffects
{
    public static bool CanAnimate => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    // 1. 环形进度条动画标记（通过 StrokeDashOffset 从满偏移回到 0，不修改绑定值）
    public static readonly DependencyProperty AnimateRingProperty = DependencyProperty.RegisterAttached(
        "AnimateRing", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false));
    public static bool GetAnimateRing(DependencyObject obj) => (bool)obj.GetValue(AnimateRingProperty);
    public static void SetAnimateRing(DependencyObject obj, bool value) => obj.SetValue(AnimateRingProperty, value);

    // 2. 长条进度条动画标记（通过 PART_Indicator 的 ScaleX 从 0→1 + 流光扫过，不破坏 Value 绑定）
    public static readonly DependencyProperty AnimateBarProperty = DependencyProperty.RegisterAttached(
        "AnimateBar", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false));
    public static bool GetAnimateBar(DependencyObject obj) => (bool)obj.GetValue(AnimateBarProperty);
    public static void SetAnimateBar(DependencyObject obj, bool value) => obj.SetValue(AnimateBarProperty, value);

    // 3. 百分比与数字快速计数目标文本（静态与刷新时直接显示精确值，入场时从 0 增长至目标值）
    public static readonly DependencyProperty AnimatedTextProperty = DependencyProperty.RegisterAttached(
        "AnimatedText", typeof(string), typeof(MotionEffects), new PropertyMetadata(null, OnAnimatedTextChanged));
    public static string? GetAnimatedText(DependencyObject obj) => (string?)obj.GetValue(AnimatedTextProperty);
    public static void SetAnimatedText(DependencyObject obj, string? value) => obj.SetValue(AnimatedTextProperty, value);

    private static readonly DependencyProperty CountProgressProperty = DependencyProperty.RegisterAttached(
        "CountProgress", typeof(double), typeof(MotionEffects), new PropertyMetadata(1.0, OnCountProgressChanged));

    private static readonly DependencyProperty ActiveNumberSpecProperty = DependencyProperty.RegisterAttached(
        "ActiveNumberSpec", typeof(NumberSpec), typeof(MotionEffects), new PropertyMetadata(null));

    private sealed record NumberSpec(string Raw, string Prefix, double Value, int Decimals, bool UseThousands, string Suffix);

    [GeneratedRegex(@"^(?<prefix>[^\d\-]*)(?<num>(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d+)?)(?<suffix>[^\d]*)$")]
    private static partial Regex NumberPattern();

    private static void OnAnimatedTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        tb.BeginAnimation(CountProgressProperty, null);
        tb.ClearValue(ActiveNumberSpecProperty);
        tb.Text = e.NewValue as string ?? "";
    }

    private static void OnCountProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb || tb.GetValue(ActiveNumberSpecProperty) is not NumberSpec spec) return;
        var p = Math.Clamp((double)e.NewValue, 0.0, 1.0);
        if (p >= 0.999)
        {
            tb.Text = spec.Raw;
            return;
        }
        var current = spec.Value * p;
        var format = (spec.UseThousands ? "N" : "F") + spec.Decimals;
        tb.Text = spec.Prefix + current.ToString(format, CultureInfo.InvariantCulture) + spec.Suffix;
    }

    private static NumberSpec? ParseNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = NumberPattern().Match(raw);
        if (!match.Success) return null;
        var suffix = match.Groups["suffix"].Value;
        var numStr = match.Groups["num"].Value;
        var hasCommas = numStr.Contains(',');
        var clean = numStr.Replace(",", "");
        if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0)
            return null;
        var dot = clean.IndexOf('.');
        var decimals = dot >= 0 ? clean.Length - dot - 1 : 0;
        return new NumberSpec(raw, match.Groups["prefix"].Value, value, decimals, hasCommas, suffix);
    }

    // 4. 流体玻璃鼠标跟随高光（VisionOS / Fluent Reveal 镜面聚光 + 发光边框）
    public static readonly DependencyProperty SpotlightProperty = DependencyProperty.RegisterAttached(
        "Spotlight", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false, OnSpotlightChanged));
    public static bool GetSpotlight(DependencyObject obj) => (bool)obj.GetValue(SpotlightProperty);
    public static void SetSpotlight(DependencyObject obj, bool value) => obj.SetValue(SpotlightProperty, value);

    private static readonly DependencyProperty SpotlightAdornerProperty = DependencyProperty.RegisterAttached(
        "SpotlightAdorner", typeof(SpotlightAdorner), typeof(MotionEffects), new PropertyMetadata(null));

    // 5. 悬停轻盈浮起（-2 DIP 微升）
    public static readonly DependencyProperty HoverLiftProperty = DependencyProperty.RegisterAttached(
        "HoverLift", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false, OnHoverLiftChanged));
    public static bool GetHoverLift(DependencyObject obj) => (bool)obj.GetValue(HoverLiftProperty);
    public static void SetHoverLift(DependencyObject obj, bool value) => obj.SetValue(HoverLiftProperty, value);

    // 6. 英雄卡入场流光掠影
    public static readonly DependencyProperty HeroSheenProperty = DependencyProperty.RegisterAttached(
        "HeroSheen", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false));
    public static bool GetHeroSheen(DependencyObject obj) => (bool)obj.GetValue(HeroSheenProperty);
    public static void SetHeroSheen(DependencyObject obj, bool value) => obj.SetValue(HeroSheenProperty, value);

    private static readonly DependencyProperty ActiveSheenAdornerProperty = DependencyProperty.RegisterAttached(
        "ActiveSheenAdorner", typeof(SheenAdorner), typeof(MotionEffects), new PropertyMetadata(null));

    // 7. 呼吸脉动光晕点
    public static readonly DependencyProperty PulseDotProperty = DependencyProperty.RegisterAttached(
        "PulseDot", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false, OnAmbientChanged));
    public static bool GetPulseDot(DependencyObject obj) => (bool)obj.GetValue(PulseDotProperty);
    public static void SetPulseDot(DependencyObject obj, bool value) => obj.SetValue(PulseDotProperty, value);

    // 8. 任务栏待机心电脉冲单向轨迹（从前端进入，沿双峰扫过，从尾端完全离开后静默间隔再循环）
    public static readonly DependencyProperty PulseTraceProperty = DependencyProperty.RegisterAttached(
        "PulseTrace", typeof(bool), typeof(MotionEffects), new PropertyMetadata(false, OnAmbientChanged));
    public static bool GetPulseTrace(DependencyObject obj) => (bool)obj.GetValue(PulseTraceProperty);
    public static void SetPulseTrace(DependencyObject obj, bool value) => obj.SetValue(PulseTraceProperty, value);

    internal const double PulsePathLengthDip = 110.5;
    internal const double PulseSegmentLengthDip = 46.0;
    internal const double PulseEndMarginDip = 6.0;
    internal const double PulseGapLengthDip = 250.0;

    /// <summary>
    /// 计算 WPF 描边虚线参数（单位为 StrokeThickness 倍数，起止偏移均严格为正）：
    /// 起点完全落在间隙内（贴近路径前端 s=0），随偏移单调减小从前端进入、扫过双峰，
    /// 终点完全离开路径尾端进入间隙，整个周期绝不从尾端回卷出现。
    /// </summary>
    internal static (double Dash, double Gap, double FromOffset, double ToOffset) ComputePulseDash(
        double strokeThickness,
        double pathLengthDip = PulsePathLengthDip,
        double pulseLengthDip = PulseSegmentLengthDip,
        double endMarginDip = PulseEndMarginDip,
        double gapLengthDip = PulseGapLengthDip)
    {
        var thickness = Math.Max(strokeThickness, 0.25);
        var minGap = pathLengthDip + pulseLengthDip + endMarginDip * 2 + 24.0;
        var gapDip = Math.Max(gapLengthDip, minGap);
        var dash = pulseLengthDip / thickness;
        var gap = gapDip / thickness;
        var period = dash + gap;
        var margin = endMarginDip / thickness;
        var fromOffset = period + dash + margin;
        var toOffset = period - (pathLengthDip / thickness + margin);
        return (dash, gap, fromOffset, toOffset);
    }

    private static void OnSpotlightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        el.MouseEnter -= Spotlight_MouseEnter;
        el.MouseMove -= Spotlight_MouseMove;
        el.MouseLeave -= Spotlight_MouseLeave;
        el.Unloaded -= Spotlight_Unloaded;
        if (e.NewValue is true)
        {
            el.MouseEnter += Spotlight_MouseEnter;
            el.MouseMove += Spotlight_MouseMove;
            el.MouseLeave += Spotlight_MouseLeave;
            el.Unloaded += Spotlight_Unloaded;
        }
        else RemoveSpotlightAdorner(el);
    }

    private static void Spotlight_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el || !CanAnimate) return;
        var adorner = EnsureSpotlightAdorner(el);
        if (adorner is null) return;
        adorner.UpdateCursor(e.GetPosition(el), true);
    }

    private static void Spotlight_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el || !CanAnimate) return;
        var adorner = EnsureSpotlightAdorner(el);
        adorner?.UpdateCursor(e.GetPosition(el), true);
    }

    private static void Spotlight_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        if (el.GetValue(SpotlightAdornerProperty) is SpotlightAdorner adorner)
            adorner.FadeOut(() => RemoveSpotlightAdorner(el));
    }

    private static void Spotlight_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el) RemoveSpotlightAdorner(el);
    }

    private static SpotlightAdorner? EnsureSpotlightAdorner(FrameworkElement el)
    {
        if (el.GetValue(SpotlightAdornerProperty) is SpotlightAdorner existing) return existing;
        var layer = AdornerLayer.GetAdornerLayer(el);
        if (layer is null) return null;
        var adorner = new SpotlightAdorner(el);
        layer.Add(adorner);
        el.SetValue(SpotlightAdornerProperty, adorner);
        return adorner;
    }

    private static void RemoveSpotlightAdorner(FrameworkElement el)
    {
        if (el.GetValue(SpotlightAdornerProperty) is not SpotlightAdorner adorner) return;
        AdornerLayer.GetAdornerLayer(el)?.Remove(adorner);
        el.ClearValue(SpotlightAdornerProperty);
    }

    private static void OnHoverLiftChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        el.MouseEnter -= Lift_MouseEnter;
        el.MouseLeave -= Lift_MouseLeave;
        if (e.NewValue is true)
        {
            el.MouseEnter += Lift_MouseEnter;
            el.MouseLeave += Lift_MouseLeave;
        }
    }

    private static void Lift_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el || !CanAnimate) return;
        var translate = EnsureTranslateTransform(el);
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            To = -2.0,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static void Lift_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        if (FindTranslateTransform(el) is not { } translate) return;
        if (!CanAnimate)
        {
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            translate.Y = 0;
            return;
        }
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        translate.Y = 0;
    }

    private static readonly DependencyProperty AuroraIndexProperty = DependencyProperty.RegisterAttached(
        "AuroraIndex", typeof(int), typeof(MotionEffects), new PropertyMetadata(-1, OnAmbientChanged));
    private static readonly HashSet<FrameworkElement> LoadedAmbient = [];

    private static void OnAmbientChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        el.Loaded -= AmbientLoaded;
        el.Unloaded -= AmbientUnloaded;
        el.IsVisibleChanged -= AmbientVisibilityChanged;
        if (e.Property == PulseTraceProperty && e.OldValue is true)
            StopPulseTrace(el);
        if (GetPulseDot(el) || GetPulseTrace(el) || (int)el.GetValue(AuroraIndexProperty) >= 0)
        {
            el.Loaded += AmbientLoaded;
            el.Unloaded += AmbientUnloaded;
            el.IsVisibleChanged += AmbientVisibilityChanged;
            if (el.IsLoaded) TrackAmbient(el);
        }
        else UntrackAmbient(el);
    }
    private static void AmbientLoaded(object sender, RoutedEventArgs e) => TrackAmbient((FrameworkElement)sender);
    private static void AmbientUnloaded(object sender, RoutedEventArgs e) => UntrackAmbient((FrameworkElement)sender);
    private static void AmbientVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsLoaded: true } el) UpdateAmbient(el);
    }
    private static void TrackAmbient(FrameworkElement el)
    {
        if (LoadedAmbient.Add(el) && LoadedAmbient.Count == 1)
            SystemParameters.StaticPropertyChanged += MotionPreferenceChanged;
        UpdateAmbient(el);
    }
    private static void UntrackAmbient(FrameworkElement el)
    {
        if (LoadedAmbient.Remove(el) && LoadedAmbient.Count == 0)
            SystemParameters.StaticPropertyChanged -= MotionPreferenceChanged;
        StopAmbient(el);
    }
    private static void MotionPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))) return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            foreach (var el in LoadedAmbient) UpdateAmbient(el);
        });
    }
    private static void UpdateAmbient(FrameworkElement el)
    {
        if (!el.IsVisible || !CanAnimate) StopAmbient(el);
        else if (GetPulseTrace(el)) StartPulseTrace(el);
        else if (GetPulseDot(el)) StartPulseDot(el);
        else PlayAurora(el, (int)el.GetValue(AuroraIndexProperty));
    }
    private static void StopAmbient(FrameworkElement el)
    {
        if (GetPulseTrace(el)) StopPulseTrace(el);
        else if ((int)el.GetValue(AuroraIndexProperty) < 0) StopPulseDot(el);
        else if (FindTranslateTransform(el) is { } t)
        {
            t.BeginAnimation(TranslateTransform.XProperty, null);
            t.BeginAnimation(TranslateTransform.YProperty, null);
        }
    }

    private static void StartPulseDot(FrameworkElement el)
    {
        if (!CanAnimate) { StopPulseDot(el); return; }
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = el.RenderTransform as ScaleTransform;
        if (scale is null || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            el.RenderTransform = scale;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(2300);
        var scaleAnim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        scaleAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        scaleAnim.KeyFrames.Add(new EasingDoubleKeyFrame(1.75, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1650)), ease));
        scaleAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.75, KeyTime.FromTimeSpan(duration)));

        var opacityAnim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.46, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        opacityAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1650)), ease));
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(duration)));

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        el.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
    }

    private static void StopPulseDot(FrameworkElement el)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        if (el.RenderTransform is ScaleTransform scale && !scale.IsFrozen)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }
    }

    private static void StartPulseTrace(FrameworkElement host)
    {
        if (!CanAnimate) { StopPulseTrace(host); return; }
        var sweepDuration = TimeSpan.FromMilliseconds(1850);
        var cycleDuration = TimeSpan.FromMilliseconds(2650);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

        foreach (var path in WalkVisualTree(host).OfType<System.Windows.Shapes.Path>())
        {
            if (Equals(path.Tag, "PulseTrack"))
            {
                path.Opacity = 0.24;
                continue;
            }
            if (!Equals(path.Tag, "PulseSweep")) continue;

            var (dash, gap, fromOffset, toOffset) = ComputePulseDash(path.StrokeThickness);
            var dashArray = new DoubleCollection { Math.Round(dash, 3), Math.Round(gap, 3) };
            dashArray.Freeze();
            path.StrokeDashArray = dashArray;
            path.Visibility = Visibility.Visible;

            var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(fromOffset, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(toOffset, KeyTime.FromTimeSpan(sweepDuration), ease));
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(toOffset, KeyTime.FromTimeSpan(cycleDuration)));
            path.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
        }
    }

    private static void StopPulseTrace(FrameworkElement host, bool snapshotPeak = false)
    {
        foreach (var path in WalkVisualTree(host).OfType<System.Windows.Shapes.Path>())
        {
            if (Equals(path.Tag, "PulseTrack"))
            {
                path.Opacity = snapshotPeak ? 0.24 : 0.92;
                continue;
            }
            if (!Equals(path.Tag, "PulseSweep")) continue;

            path.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            if (snapshotPeak)
            {
                var (dash, gap, _, _) = ComputePulseDash(path.StrokeThickness);
                var dashArray = new DoubleCollection { Math.Round(dash, 3), Math.Round(gap, 3) };
                dashArray.Freeze();
                path.StrokeDashArray = dashArray;
                // 截图时让光迹扫过两个峰尖。
                path.StrokeDashOffset = (dash + gap) - 29.0 / Math.Max(path.StrokeThickness, 0.25);
                path.Visibility = Visibility.Visible;
            }
            else
            {
                path.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>启动页面或浮层入场编排：轻盈滑入 + 全部进度环/进度条 0→目标增长 + 百分比计数 + 英雄卡流光。</summary>
    public static void PlayPageEntrance(FrameworkElement? root, bool animateSlide = true)
    {
        if (root is null || !CanAnimate) return;

        if (animateSlide)
        {
            var translate = EnsureTranslateTransform(root);
            var slideAnim = new DoubleAnimation
            {
                From = 12,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(280),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            var fadeAnim = new DoubleAnimation
            {
                From = 0.35,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            translate.Y = 0;
            translate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
            root.BeginAnimation(UIElement.OpacityProperty, fadeAnim);
        }

        int ringIndex = 0, barIndex = 0, textIndex = 0;
        foreach (var node in WalkVisualTree(root))
        {
            if (node is Ellipse arc && GetAnimateRing(arc))
            {
                PlayRing(arc, Math.Min(ringIndex * 36, 260));
                // 柔光外晕层设置了 IsHitTestVisible=False，与紧随其后的主圆弧共享完全相同的延迟，保持同频扫动
                if (arc.IsHitTestVisible) ringIndex++;
            }
            else if (node is ProgressBar bar && GetAnimateBar(bar))
            {
                PlayBar(bar, Math.Min(barIndex * 34, 240));
                barIndex++;
            }
            else if (node is TextBlock tb && !string.IsNullOrEmpty(GetAnimatedText(tb)))
            {
                PlayCountUp(tb, Math.Min(textIndex * 32, 240));
                textIndex++;
            }
            else if (node is Border border && GetHeroSheen(border))
            {
                PlayHeroSheen(border, 90);
            }
        }
    }

    /// <summary>轻量微滑淡入（适用于任务栏胶囊等局部内容切换）。</summary>
    public static void PlayMicroSlide(FrameworkElement? element, double offsetY = 5, int durationMs = 220)
    {
        if (element is null || !CanAnimate) return;
        var translate = EnsureTranslateTransform(element);
        translate.Y = 0;
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            From = offsetY, To = 0, Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            From = 0.25, To = 1.0, Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        });
    }

    /// <summary>单独触发某个圆环从 0% 顺时针快速扫至目标弧度。</summary>
    public static void PlayRing(Ellipse arc, int delayMs = 0, int durationMs = 640)
    {
        if (!CanAnimate || arc.Visibility != Visibility.Visible) return;
        var dash = arc.StrokeDashArray;
        if (dash is null || dash.Count < 1 || dash[0] <= 0) return;

        var from = dash[0] + 0.18;
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + durationMs)), ease));
        arc.StrokeDashOffset = 0;
        arc.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
    }

    /// <summary>单独触发某个进度条从 0% 伸展至目标宽度并扫过一道轻盈高光。</summary>
    public static void PlayBar(ProgressBar bar, int delayMs = 0, int durationMs = 560)
    {
        if (!CanAnimate || !bar.IsVisible || bar.Value <= 0) return;
        bar.ApplyTemplate();
        if (bar.Template?.FindName("PART_Indicator", bar) is not FrameworkElement indicator) return;

        indicator.RenderTransformOrigin = new Point(0, 0.5);
        var scale = indicator.RenderTransform as ScaleTransform;
        if (scale is null || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            indicator.RenderTransform = scale;
        }
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + durationMs)), ease));
        scale.ScaleX = 1;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);

        // 进度条流光扫过
        if (bar.Template.FindName("PART_Shimmer", bar) is FrameworkElement shimmer)
        {
            var shimmerTranslate = shimmer.RenderTransform as TranslateTransform;
            if (shimmerTranslate is null || shimmerTranslate.IsFrozen)
            {
                shimmerTranslate = new TranslateTransform(-44, 0);
                shimmer.RenderTransform = shimmerTranslate;
            }
            var travel = Math.Max(bar.ActualWidth, 120) + 44;
            var startMs = delayMs + 220;
            var endMs = delayMs + durationMs + 240;
            var midMs = (startMs + endMs) / 2;

            var xAnim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            xAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-44, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            xAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-44, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(startMs))));
            xAnim.KeyFrames.Add(new EasingDoubleKeyFrame(travel, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(endMs)),
                new CubicEase { EasingMode = EasingMode.EaseInOut }));

            var opAnim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            opAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            opAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(startMs))));
            opAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(midMs))));
            opAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(endMs))));

            shimmer.Opacity = 0;
            shimmerTranslate.X = -44;
            shimmerTranslate.BeginAnimation(TranslateTransform.XProperty, xAnim);
            shimmer.BeginAnimation(UIElement.OpacityProperty, opAnim);
        }
    }

    /// <summary>单独触发某个百分比/数字文本从 0 快速增长至目标数值。</summary>
    public static void PlayCountUp(TextBlock tb, int delayMs = 0, int durationMs = 580)
    {
        if (!CanAnimate || !tb.IsVisible) return;
        var raw = GetAnimatedText(tb) ?? tb.Text;
        var spec = ParseNumber(raw);
        if (spec is null) return;

        tb.SetValue(ActiveNumberSpecProperty, spec);
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + durationMs)), ease));
        anim.Completed += (_, _) =>
        {
            if (ReferenceEquals(tb.GetValue(ActiveNumberSpecProperty), spec))
            {
                tb.Text = GetAnimatedText(tb) ?? spec.Raw;
                tb.ClearValue(ActiveNumberSpecProperty);
            }
        };
        tb.SetValue(CountProgressProperty, 1.0);
        tb.BeginAnimation(CountProgressProperty, anim);
    }

    /// <summary>英雄玻璃卡表面斜角镜面流光扫过一次。</summary>
    public static void PlayHeroSheen(Border border, int delayMs = 80)
    {
        if (!CanAnimate || !border.IsVisible) return;
        var layer = AdornerLayer.GetAdornerLayer(border);
        if (layer is null) return;
        if (border.GetValue(ActiveSheenAdornerProperty) is SheenAdorner old)
        {
            layer.Remove(old);
            border.ClearValue(ActiveSheenAdornerProperty);
        }
        var adorner = new SheenAdorner(border);
        layer.Add(adorner);
        border.SetValue(ActiveSheenAdornerProperty, adorner);
        adorner.Play(delayMs, () =>
        {
            if (ReferenceEquals(border.GetValue(ActiveSheenAdornerProperty), adorner))
            {
                layer.Remove(adorner);
                border.ClearValue(ActiveSheenAdornerProperty);
            }
        });
    }

    /// <summary>用于背景极光弥散球缓慢呼吸漂移（纯 GPU RenderTransform，极低能耗）。</summary>
    public static void StartAuroraDrift(params FrameworkElement[] orbs)
    {
        for (var i = 0; i < orbs.Length; i++) orbs[i].SetValue(AuroraIndexProperty, i);
    }
    private static void PlayAurora(FrameworkElement orb, int index)
    {
        (double Dx, double Dy, double Sec)[] specs =
        [
            (46, 26, 19),
            (-42, 34, 24),
            (38, -28, 22),
            (-36, -32, 26)
        ];
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var (dx, dy, sec) = specs[index % specs.Length];
        var t = EnsureTranslateTransform(orb);
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation
        {
            From = 0, To = dx, Duration = TimeSpan.FromSeconds(sec),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease
        });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            From = 0, To = dy, Duration = TimeSpan.FromSeconds(sec * 1.18),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease
        });
    }

    /// <summary>立即将所有进行中的入场/增长动画收敛至精确终态（用于离线截图捕获）。</summary>
    public static void CompleteAll(DependencyObject? root)
    {
        if (root is null) return;
        foreach (var node in WalkVisualTree(root))
        {
            if (node is FrameworkElement fe)
            {
                if (GetPulseTrace(fe))
                {
                    StopPulseTrace(fe, snapshotPeak: CanAnimate);
                    continue;
                }
                if (!GetPulseDot(fe))
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                if (FindTranslateTransform(fe) is { } tr && !GetPulseDot(fe))
                {
                    tr.BeginAnimation(TranslateTransform.YProperty, null);
                    tr.Y = 0;
                }
            }
            if (node is Ellipse arc && GetAnimateRing(arc))
            {
                arc.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                arc.StrokeDashOffset = 0;
            }
            else if (node is ProgressBar bar && GetAnimateBar(bar))
            {
                if (bar.Template?.FindName("PART_Indicator", bar) is FrameworkElement ind && ind.RenderTransform is ScaleTransform sc && !sc.IsFrozen)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    sc.ScaleX = 1;
                }
                if (bar.Template?.FindName("PART_Shimmer", bar) is FrameworkElement sh)
                {
                    sh.BeginAnimation(UIElement.OpacityProperty, null);
                    sh.Opacity = 0;
                }
            }
            else if (node is TextBlock tb)
            {
                var raw = GetAnimatedText(tb) ?? (tb.GetValue(ActiveNumberSpecProperty) as NumberSpec)?.Raw;
                if (raw is not null)
                {
                    tb.BeginAnimation(CountProgressProperty, null);
                    tb.ClearValue(ActiveNumberSpecProperty);
                    tb.Text = raw;
                }
            }
            else if (node is Border b && b.GetValue(ActiveSheenAdornerProperty) is SheenAdorner sheen)
            {
                AdornerLayer.GetAdornerLayer(b)?.Remove(sheen);
                b.ClearValue(ActiveSheenAdornerProperty);
            }
        }
    }

    private static TranslateTransform EnsureTranslateTransform(FrameworkElement el)
    {
        if (FindTranslateTransform(el) is { } existing) return existing;
        var t = new TranslateTransform();
        if (el.RenderTransform is null || el.RenderTransform == Transform.Identity)
        {
            el.RenderTransform = t;
        }
        else if (el.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            group.Children.Add(t);
        }
        else
        {
            var newGroup = new TransformGroup();
            newGroup.Children.Add(el.RenderTransform);
            newGroup.Children.Add(t);
            el.RenderTransform = newGroup;
        }
        return t;
    }

    private static TranslateTransform? FindTranslateTransform(FrameworkElement el)
    {
        if (el.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
        if (el.RenderTransform is TransformGroup g)
            return g.Children.OfType<TranslateTransform>().FirstOrDefault(x => !x.IsFrozen);
        return null;
    }

    private static IEnumerable<DependencyObject> WalkVisualTree(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var i = count - 1; i >= 0; i--)
                stack.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    private static double ResolveCornerRadius(UIElement element)
    {
        if (element is Border b) return b.CornerRadius.TopLeft;
        // Button 卡片模板内首层 Border 决定圆角
        if (VisualTreeHelper.GetChildrenCount(element) > 0 && VisualTreeHelper.GetChild(element, 0) is Border inner)
            return inner.CornerRadius.TopLeft;
        return 14;
    }

    /// <summary>玻璃卡片鼠标跟随聚光 + 发光边框 Adorner。</summary>
    private sealed class SpotlightAdorner : Adorner
    {
        private Point _cursor;
        private bool _visible;

        public SpotlightAdorner(UIElement adornedElement) : base(adornedElement)
        {
            IsHitTestVisible = false;
            Opacity = 0;
        }

        public void UpdateCursor(Point point, bool active)
        {
            _cursor = point;
            if (!_visible && active)
            {
                _visible = true;
                BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
            }
            InvalidateVisual();
        }

        public void FadeOut(Action onDone)
        {
            _visible = false;
            var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220));
            anim.Completed += (_, _) => { if (!_visible) onDone(); };
            BeginAnimation(OpacityProperty, anim);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width <= 2 || size.Height <= 2) return;
            var rect = new Rect(new Point(0, 0), size);
            var radius = ResolveCornerRadius(AdornedElement);
            var clip = new RectangleGeometry(rect, radius, radius);
            var light = ThemeManager.CurrentIsLight;

            var rel = new Point(_cursor.X / size.Width, _cursor.Y / size.Height);
            var rx = 170.0 / size.Width;
            var ry = 170.0 / size.Height;

            var surfaceGlow = new RadialGradientBrush
            {
                Center = rel, GradientOrigin = rel, RadiusX = rx, RadiusY = ry
            };
            surfaceGlow.GradientStops.Add(new GradientStop(light ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(38, 125, 211, 252), 0));
            surfaceGlow.GradientStops.Add(new GradientStop(light ? Color.FromArgb(24, 56, 189, 248) : Color.FromArgb(14, 56, 189, 248), 0.45));
            surfaceGlow.GradientStops.Add(new GradientStop(Colors.Transparent, 1));

            var borderGlow = new RadialGradientBrush
            {
                Center = rel, GradientOrigin = rel, RadiusX = 120.0 / size.Width, RadiusY = 120.0 / size.Height
            };
            borderGlow.GradientStops.Add(new GradientStop(light ? Color.FromArgb(170, 2, 132, 199) : Color.FromArgb(165, 56, 189, 248), 0));
            borderGlow.GradientStops.Add(new GradientStop(Colors.Transparent, 1));

            dc.PushClip(clip);
            dc.DrawRectangle(surfaceGlow, null, rect);
            dc.DrawRoundedRectangle(null, new Pen(borderGlow, 1.25), new Rect(0.6, 0.6, Math.Max(0, size.Width - 1.2), Math.Max(0, size.Height - 1.2)), radius, radius);
            dc.Pop();
        }
    }

    /// <summary>英雄卡斜角晶透流光掠影 Adorner。</summary>
    private sealed class SheenAdorner : Adorner
    {
        private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
            nameof(Progress), typeof(double), typeof(SheenAdorner),
            new FrameworkPropertyMetadata(-0.35, FrameworkPropertyMetadataOptions.AffectsRender));

        private double Progress
        {
            get => (double)GetValue(ProgressProperty);
            set => SetValue(ProgressProperty, value);
        }

        public SheenAdorner(UIElement adornedElement) : base(adornedElement) => IsHitTestVisible = false;

        public void Play(int delayMs, Action onDone)
        {
            var anim = new DoubleAnimation
            {
                From = -0.35,
                To = 1.35,
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = TimeSpan.FromMilliseconds(760),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            anim.Completed += (_, _) => onDone();
            BeginAnimation(ProgressProperty, anim);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width <= 4 || size.Height <= 4) return;
            var rect = new Rect(new Point(0, 0), size);
            var radius = ResolveCornerRadius(AdornedElement);
            var clip = new RectangleGeometry(rect, radius, radius);
            var light = ThemeManager.CurrentIsLight;

            var center = Progress;
            var band = 0.22;
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(center - band, 0),
                EndPoint = new Point(center + band, 0.35)
            };
            var peak = light ? Color.FromArgb(115, 255, 255, 255) : Color.FromArgb(46, 224, 242, 254);
            brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
            brush.GradientStops.Add(new GradientStop(peak, 0.5));
            brush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));

            dc.PushClip(clip);
            dc.DrawRectangle(brush, null, rect);
            dc.Pop();
        }
    }
}
