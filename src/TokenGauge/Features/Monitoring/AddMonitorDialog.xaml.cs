using System.Windows;
using System.Windows.Controls;
using TokenGauge.Core;

namespace TokenGauge;

public partial class AddMonitorDialog : Window
{
    public bool SelectedCustomSite { get; private set; }
    public MonitorKind? SelectedKind { get; private set; }

    public AddMonitorDialog(Window? owner, MonitorController controller)
    {
        InitializeComponent();
        Owner = owner;
        Title = "添加监控";

        var totalSites = controller.Sub2Sites.Count + controller.NewApiSites.Count;
        if (totalSites > 0)
        {
            SiteCountBadge.Visibility = Visibility.Visible;
            SiteCountText.Text = $"已添加 {totalSites} 个";
        }

        ConfigureSingleton(TraeCard, TraeBadge, controller.IsMonitorEnabled(MonitorKind.Trae));
        ConfigureSingleton(WorkBuddyCard, WorkBuddyBadge, controller.IsMonitorEnabled(MonitorKind.WorkBuddy));
        ConfigureSingleton(DoubaoCard, DoubaoBadge, controller.IsMonitorEnabled(MonitorKind.Doubao));
        ConfigureSingleton(MiniMaxCard, MiniMaxBadge, controller.IsMonitorEnabled(MonitorKind.MiniMax));

        SourceInitialized += (_, _) => ThemeManager.ApplyChrome(this);
    }

    private static void ConfigureSingleton(Button card, TextBlock badge, bool alreadyAdded)
    {
        if (!alreadyAdded) return;
        card.IsEnabled = false;
        badge.Text = "已添加";
        badge.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
    }

    private void SelectCustomSite_Click(object sender, RoutedEventArgs e)
    {
        SelectedCustomSite = true;
        SelectedKind = null;
        DialogResult = true;
        Close();
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<MonitorKind>(tag, out var kind)) return;
        SelectedCustomSite = false;
        SelectedKind = kind;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        SelectedCustomSite = false;
        SelectedKind = null;
        DialogResult = false;
        Close();
    }
}
