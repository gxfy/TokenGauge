using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace TokenGauge.Tests;

public class InputControlTests
{
    private static readonly object AppLock = new();

    [Fact]
    public Task TextBoxPlaceholderAlignsWithCaretAndTracksText() => OnLayoutHost(host =>
    {
        var searchBox = new TextBox
        {
            Width = 360,
            FontSize = 12.5,
            Padding = new Thickness(8, 0, 12, 0)
        };
        InputHint.SetLeadingIcon(searchBox, Geometry.Parse("M 10,6 A 4,4 0 1 1 2,6 A 4,4 0 1 1 10,6 M 9.2,9.2 L 13.5,13.5"));
        InputHint.SetPlaceholder(searchBox, "按账号名称、本机简称或分组即时筛选…");

        var aliasBox = new TextBox
        {
            Width = 180,
            Height = 23,
            FontSize = 11.5,
            Padding = new Thickness(6, 0, 6, 0)
        };
        InputHint.SetPlaceholder(aliasBox, "点击填写本机简称…");
        InputHint.SetPlaceholderOpacity(aliasBox, 0.62);

        var plainBox = new TextBox { Width = 180 };
        host.Children.Add(searchBox);
        host.Children.Add(aliasBox);
        host.Children.Add(plainBox);
        Layout(host);

        AssertPlaceholderLayout(searchBox, expectLeadingIcon: true, expectedLeftApprox: 38);
        AssertPlaceholderLayout(aliasBox, expectLeadingIcon: false, expectedLeftApprox: 9);

        // 默认样式 Padding="10,0" 只生效一次（1px 边框 + 10px 内边距 + 约 2px 光标留边 ≈ 13 DIP），不能叠加成 ~25 DIP
        var plainCaret = plainBox.GetRectFromCharacterIndex(0);
        Assert.InRange(plainCaret.Left, 11, 15);
    });

    [Fact]
    public Task PasswordBoxAppliesSinglePaddingWithoutDoubleIndent() => OnLayoutHost(host =>
    {
        var passwordBox = new PasswordBox { Width = 220, Password = "secret" };
        host.Children.Add(passwordBox);
        Layout(host);

        var contentHost = Assert.IsType<ScrollViewer>(passwordBox.Template.FindName("PART_ContentHost", passwordBox));
        Assert.Equal(new Thickness(0), contentHost.Margin);

        var textView = Assert.IsAssignableFrom<Visual>(contentHost.Content);
        var defaultBounds = VisualTreeHelper.GetDescendantBounds(textView);
        var defaultLeftInBox = textView.TransformToAncestor(passwordBox).Transform(defaultBounds.TopLeft).X;

        // 增大 Padding.Left 20 DIP，验证 PasswordBox 自身确实按 1x 应用 Padding（既不是 0x 也不是 2x）
        passwordBox.Padding = new Thickness(30, 0, 10, 0);
        Layout(host);
        var wideBounds = VisualTreeHelper.GetDescendantBounds(textView);
        var wideLeftInBox = textView.TransformToAncestor(passwordBox).Transform(wideBounds.TopLeft).X;

        var delta = wideLeftInBox - defaultLeftInBox;
        Assert.InRange(defaultLeftInBox, 10, 16);
        Assert.InRange(delta, 18.5, 21.5);
    });

    private static void AssertPlaceholderLayout(TextBox box, bool expectLeadingIcon, double expectedLeftApprox)
    {
        var placeholder = Assert.IsType<TextBlock>(box.Template.FindName("PART_Placeholder", box));
        var contentHost = Assert.IsType<ScrollViewer>(box.Template.FindName("PART_ContentHost", box));
        var icon = Assert.IsType<System.Windows.Shapes.Path>(box.Template.FindName("PART_LeadingIcon", box));

        Assert.Equal(new Thickness(0), contentHost.Margin);
        Assert.Equal(expectLeadingIcon ? Visibility.Visible : Visibility.Collapsed, icon.Visibility);
        if (expectLeadingIcon)
        {
            var iconRight = icon.TranslatePoint(new Point(icon.ActualWidth, 0), box).X;
            var hostLeft = contentHost.TranslatePoint(new Point(0, 0), box).X;
            Assert.True(hostLeft >= iconRight - 0.5,
                $"PART_ContentHost (left={hostLeft:0.##}) must stay to the right of leading icon (right={iconRight:0.##})");
        }

        // 键盘焦点切换由主窗口 Demo 检查覆盖。
        Assert.Equal(Visibility.Visible, placeholder.Visibility);

        // 占位首字起点与光标初始位置（character index 0）对齐，且没有发生双倍 Padding 偏移
        var caretRect = box.GetRectFromCharacterIndex(0);
        var placeholderOrigin = placeholder.TranslatePoint(new Point(0, 0), box);
        var placeholderTextLeft = placeholderOrigin.X + placeholder.Padding.Left;
        var caretCenterY = caretRect.Top + caretRect.Height / 2;
        var placeholderCenterY = placeholderOrigin.Y + placeholder.ActualHeight / 2;

        Assert.InRange(caretRect.Left, expectedLeftApprox - 2.5, expectedLeftApprox + 2.5);
        Assert.True(Math.Abs(caretRect.Left - placeholderTextLeft) <= 0.5,
            $"Caret left ({caretRect.Left:0.##}) must align with placeholder first character ({placeholderTextLeft:0.##})");
        Assert.True(Math.Abs(caretCenterY - placeholderCenterY) <= 1.5,
            $"Caret center Y ({caretCenterY:0.##}) must align with placeholder center Y ({placeholderCenterY:0.##})");

        box.Text = "甲";
        Assert.Equal(Visibility.Collapsed, placeholder.Visibility);

        box.Text = "";
        Assert.Equal(Visibility.Visible, placeholder.Visibility);
    }

    private static void Layout(StackPanel host)
    {
        var size = new Size(600, 300);
        host.Measure(size);
        host.Arrange(new Rect(size));
        host.UpdateLayout();
    }

    private static void EnsureWpfApplication()
    {
        lock (AppLock)
        {
            if (System.Windows.Application.Current is null)
                _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }
    }

    private static Task OnLayoutHost(Action<StackPanel> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                EnsureWpfApplication();
                var controls = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/TokenGauge;component/Themes/Controls.xaml", UriKind.Absolute)
                };
                var host = new StackPanel();
                host.Resources.MergedDictionaries.Add(controls);
                action(host);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
