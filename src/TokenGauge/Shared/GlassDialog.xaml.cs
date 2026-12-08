using System.Windows;

namespace TokenGauge;

public enum GlassDialogChoice { Cancel, Secondary, Primary }

public partial class GlassDialog : Window
{
    public GlassDialogChoice Choice { get; private set; } = GlassDialogChoice.Cancel;

    private GlassDialog(Window? owner, string title, string message, string primaryText, string? secondaryText, bool danger)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        TitleBlock.Text = title;
        MessageBlock.Text = message;
        PrimaryBtn.Content = primaryText;
        PrimaryBtn.IsDefault = !danger;
        if (!string.IsNullOrEmpty(secondaryText))
        {
            SecondaryBtn.Content = secondaryText;
            SecondaryBtn.Visibility = Visibility.Visible;
        }
        if (danger)
        {
            IconBadge.SetResourceReference(BackgroundProperty, "DangerBadgeBackground");
            IconGlyph.SetResourceReference(ForegroundProperty, "DangerBadgeForeground");
        }
        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
    }

    public static GlassDialogChoice ShowUnsavedChanges(Window owner, string pageName)
    {
        var dialog = new GlassDialog(
            owner,
            "未保存的修改",
            $"「{pageName}」中有尚未保存的配置修改。切换页面前要保存这些修改吗？选择「不保存并切换」将放弃未保存内容并恢复实际配置。",
            "保存并切换",
            "不保存并切换",
            danger: false);
        dialog.ShowDialog();
        return dialog.Choice;
    }

    public static bool ShowConfirm(Window owner, string title, string message, string confirmText, bool danger = true)
    {
        var dialog = new GlassDialog(owner, title, message, confirmText, null, danger);
        dialog.ShowDialog();
        return dialog.Choice == GlassDialogChoice.Primary;
    }

    private void Primary_Click(object sender, RoutedEventArgs e) { Choice = GlassDialogChoice.Primary; Close(); }
    private void Secondary_Click(object sender, RoutedEventArgs e) { Choice = GlassDialogChoice.Secondary; Close(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) { Choice = GlassDialogChoice.Cancel; Close(); }
}
