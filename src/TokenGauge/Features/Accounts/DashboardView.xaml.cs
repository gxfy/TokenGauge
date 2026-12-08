using System.Windows;
using System.Windows.Controls;

namespace TokenGauge;

public partial class DashboardView : UserControl
{
    public DashboardViewModel ViewModel { get; }
    public event Action<string>? NavigateRequested;
    public event Action? AddMonitorRequested;

    public DashboardView(MonitorController controller, CreditHub credits)
    {
        InitializeComponent();
        ViewModel = new(controller, credits);
        ViewModel.NavigateRequested += pageKey => NavigateRequested?.Invoke(pageKey);
        ViewModel.AddMonitorRequested += () => AddMonitorRequested?.Invoke();
        DataContext = ViewModel;
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try { await ViewModel.RefreshAllAsync(); }
        finally { if (button is not null) button.IsEnabled = true; }
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string pageKey } && !string.IsNullOrWhiteSpace(pageKey))
            ViewModel.Navigate(pageKey);
    }

    private void AddMonitor_Click(object sender, RoutedEventArgs e) => ViewModel.RequestAddMonitor();

    private void SelectSub2Site_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string siteId })
            ViewModel.SelectFocusedSub2Site(siteId);
    }

    private void OpenFocusedSite_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.HasSub2Sites) ViewModel.Navigate(ViewModel.FocusedSitePageKey);
    }
}
