using System.Windows;
using System.Windows.Media;

namespace TokenGauge;

/// <summary>
/// 为导航项提供矢量图标几何与可选分组标签，保持 TabItem.Header 仍为纯文本以兼容自动化检查。
/// </summary>
public static class NavIcon
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.RegisterAttached(
        "Data", typeof(Geometry), typeof(NavIcon), new PropertyMetadata(null));

    public static Geometry? GetData(DependencyObject obj) => (Geometry?)obj.GetValue(DataProperty);
    public static void SetData(DependencyObject obj, Geometry? value) => obj.SetValue(DataProperty, value);

    public static readonly DependencyProperty SectionProperty = DependencyProperty.RegisterAttached(
        "Section", typeof(string), typeof(NavIcon), new PropertyMetadata(""));

    public static string GetSection(DependencyObject obj) => (string)obj.GetValue(SectionProperty);
    public static void SetSection(DependencyObject obj, string value) => obj.SetValue(SectionProperty, value);
}
