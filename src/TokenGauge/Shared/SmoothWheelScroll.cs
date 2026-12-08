using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TokenGauge;

public static class SmoothWheelScroll
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SmoothWheelScroll), new PropertyMetadata(false, OnEnabledChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(SmoothWheelScroll));
    public static bool GetEnabled(DependencyObject owner) => (bool)owner.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject owner, bool value) => owner.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        if (owner is not FrameworkElement element) return;
        if (element.GetValue(StateProperty) is State previous) previous.Dispose();
        element.ClearValue(StateProperty);
        if ((bool)e.NewValue) element.SetValue(StateProperty, new State(element));
    }

    private sealed class State : IDisposable
    {
        private const double Step = 45;
        private const double Duration = 130;
        private readonly FrameworkElement owner;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch elapsed = new();
        private ScrollViewer? viewer;
        private double start;
        private double target;
        private int direction;

        public State(FrameworkElement owner)
        {
            this.owner = owner;
            timer = new DispatcherTimer(DispatcherPriority.Render, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += Tick;
            owner.PreviewMouseWheel += Wheel;
            owner.PreviewMouseDown += CancelInput;
            owner.PreviewKeyDown += CancelInput;
            owner.SizeChanged += Resized;
            owner.Unloaded += Unloaded;
        }

        private void Wheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
            if (viewer is null)
            {
                viewer = FindViewer(owner);
                if (viewer is not null) viewer.ScrollChanged += ScrollChanged;
            }
            if (viewer is null || viewer.ScrollableHeight <= 0) return;
            // 若指针位于可继续向同方向滚动的内层 ScrollViewer 内，让内层先处理滚轮，到达边界再由外层接管
            if (HasScrollableDescendant(e.OriginalSource as DependencyObject, viewer, e.Delta)) return;
            var nextDirection = -Math.Sign(e.Delta);
            var current = viewer.VerticalOffset;
            var basis = timer.IsEnabled && direction == nextDirection ? target : current;
            var next = Math.Clamp(basis - e.Delta / 120d * Step, 0, viewer.ScrollableHeight);
            if (Math.Abs(next - current) < .01 && !timer.IsEnabled) return;
            e.Handled = true;
            start = current;
            target = next;
            direction = nextDirection;
            if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                Stop();
                viewer.ScrollToVerticalOffset(target);
                return;
            }
            elapsed.Restart();
            timer.Start();
        }

        private void Tick(object? sender, EventArgs e)
        {
            if (viewer is null) { Stop(); return; }
            var progress = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / Duration);
            var eased = 1 - Math.Pow(1 - progress, 3);
            viewer.ScrollToVerticalOffset(Math.Clamp(start + (target - start) * eased, 0, viewer.ScrollableHeight));
            if (progress >= 1) Stop();
        }

        private void ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (viewer is not null && e.ExtentHeightChange != 0)
                target = Math.Clamp(target, 0, viewer.ScrollableHeight);
        }
        private void Resized(object sender, SizeChangedEventArgs e) => Stop();
        private void CancelInput(object sender, InputEventArgs e) => Stop();
        private void Unloaded(object sender, RoutedEventArgs e)
        {
            Stop();
            if (viewer is not null) viewer.ScrollChanged -= ScrollChanged;
            viewer = null;
        }
        private void Stop() { timer.Stop(); elapsed.Reset(); direction = 0; }
        public void Dispose()
        {
            Stop();
            if (viewer is not null) viewer.ScrollChanged -= ScrollChanged;
            timer.Tick -= Tick;
            owner.PreviewMouseWheel -= Wheel;
            owner.PreviewMouseDown -= CancelInput;
            owner.PreviewKeyDown -= CancelInput;
            owner.SizeChanged -= Resized;
            owner.Unloaded -= Unloaded;
        }
    }

    private static bool HasScrollableDescendant(DependencyObject? source, ScrollViewer outer, int delta)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, outer))
        {
            if (current is ScrollViewer inner &&
                inner.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                inner.ScrollableHeight > 0.5)
            {
                if ((delta < 0 && inner.VerticalOffset < inner.ScrollableHeight - 0.5) ||
                    (delta > 0 && inner.VerticalOffset > 0.5))
                    return true;
            }
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private static ScrollViewer? FindViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindViewer(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
