using System.Windows;
using System.Windows.Media;

namespace TokenGauge;

/// <summary>
/// 为输入框提供模板内占位提示与可选前置图标，使占位文本与真实文本/光标共享同一排版起点。
/// </summary>
public static class InputHint
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(InputHint), new PropertyMetadata(""));

    public static string GetPlaceholder(DependencyObject obj) => (string)obj.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject obj, string value) => obj.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty PlaceholderOpacityProperty = DependencyProperty.RegisterAttached(
        "PlaceholderOpacity", typeof(double), typeof(InputHint), new PropertyMetadata(1d));

    public static double GetPlaceholderOpacity(DependencyObject obj) => (double)obj.GetValue(PlaceholderOpacityProperty);
    public static void SetPlaceholderOpacity(DependencyObject obj, double value) => obj.SetValue(PlaceholderOpacityProperty, value);

    public static readonly DependencyProperty LeadingIconProperty = DependencyProperty.RegisterAttached(
        "LeadingIcon", typeof(Geometry), typeof(InputHint), new PropertyMetadata(null));

    public static Geometry? GetLeadingIcon(DependencyObject obj) => (Geometry?)obj.GetValue(LeadingIconProperty);
    public static void SetLeadingIcon(DependencyObject obj, Geometry? value) => obj.SetValue(LeadingIconProperty, value);
}
