using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TokenGauge;

/// <summary>
/// 让 <see cref="ScrollViewer"/> 里的文字在超出可视宽度时自动横向往返滚动。
/// 直接改 ScrollViewer 的水平偏移，不依赖 RenderTransform，滚动位置可被检查验证。
/// 未超出时保持静止，不做任何位移。
/// </summary>
public static class MarqueeText
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(MarqueeText), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject owner) => (bool)owner.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject owner, bool value) => owner.SetValue(EnabledProperty, value);

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(MarqueeText), new FrameworkPropertyMetadata(true,
            FrameworkPropertyMetadataOptions.Inherits, OnActiveChanged));
    public static bool GetIsActive(DependencyObject owner) => (bool)owner.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject owner, bool value) => owner.SetValue(IsActiveProperty, value);

    private static void OnActiveChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        if (owner is ScrollViewer viewer && viewer.GetValue(StateProperty) is State state) state.Refresh();
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(MarqueeText));

    private static void OnEnabledChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        if (owner is not ScrollViewer viewer) return;
        if (viewer.GetValue(StateProperty) is State previous) previous.Dispose();
        viewer.ClearValue(StateProperty);
        if ((bool)e.NewValue) viewer.SetValue(StateProperty, new State(viewer));
    }

    private sealed class State : IDisposable
    {
        private const double Speed = 28;          // DIP / 秒
        private const double HoldStart = 1400;    // 起始停留（毫秒）
        private const double HoldEnd = 1200;      // 末尾停留
        private readonly ScrollViewer viewer;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch clock = new();
        private Phase phase = Phase.HoldStart;
        private bool watchingPreferences, disposed;

        private enum Phase { HoldStart, Forward, HoldEnd, Back }
        public void Refresh() => Restart(viewer, null);

        public State(ScrollViewer viewer)
        {
            this.viewer = viewer;
            timer = new DispatcherTimer(DispatcherPriority.Render, viewer.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += Tick;
            viewer.Loaded += Loaded;
            viewer.Unloaded += Unloaded;
            viewer.SizeChanged += Restart;
            viewer.IsVisibleChanged += VisibilityChanged;
            viewer.ScrollChanged += Scrolled;
            if (viewer.IsLoaded) Loaded(viewer, new RoutedEventArgs());
        }

        private void Loaded(object? sender, RoutedEventArgs e)
        {
            if (!watchingPreferences)
            {
                SystemParameters.StaticPropertyChanged += PreferencesChanged;
                watchingPreferences = true;
            }
            Restart(sender, e);
        }

        private void Unloaded(object? sender, RoutedEventArgs e)
        {
            Stop(sender, e);
            UnwatchPreferences();
        }

        private void UnwatchPreferences()
        {
            if (!watchingPreferences) return;
            SystemParameters.StaticPropertyChanged -= PreferencesChanged;
            watchingPreferences = false;
        }

        private void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))
            {
                if (viewer.Dispatcher.CheckAccess()) Restart(viewer, null);
                else viewer.Dispatcher.BeginInvoke(() => Restart(viewer, null));
            }
        }

        private void Scrolled(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) Restart(viewer, null);
        }

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue) Restart(viewer, null); else Stop(viewer, null);
        }

        private void Restart(object? sender, RoutedEventArgs? e)
        {
            if (disposed || !viewer.IsLoaded) return;
            if (!viewer.IsVisible || !GetIsActive(viewer) || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            { Stop(null, null); return; }
            viewer.ScrollToHorizontalOffset(0);
            if (viewer.ScrollableWidth <= 1) { Stop(null, null); return; }
            phase = Phase.HoldStart;
            clock.Restart();
            timer.Start();
        }

        private void Stop(object? sender, RoutedEventArgs? e)
        {
            timer.Stop();
            clock.Reset();
            viewer.ScrollToHorizontalOffset(0);
        }

        private void Tick(object? sender, EventArgs e)
        {
            if (!viewer.IsVisible || !GetIsActive(viewer) || viewer.ScrollableWidth <= 1 || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            { Stop(null, null); return; }
            switch (phase)
            {
                case Phase.HoldStart:
                    if (clock.ElapsedMilliseconds >= HoldStart) { phase = Phase.Forward; clock.Restart(); }
                    break;
                case Phase.Forward:
                    {
                        var next = Speed * clock.Elapsed.TotalSeconds;
                        if (next >= viewer.ScrollableWidth) { viewer.ScrollToHorizontalOffset(viewer.ScrollableWidth); phase = Phase.HoldEnd; clock.Restart(); }
                        else viewer.ScrollToHorizontalOffset(next);
                        break;
                    }
                case Phase.HoldEnd:
                    if (clock.ElapsedMilliseconds >= HoldEnd) { phase = Phase.Back; clock.Restart(); }
                    break;
                case Phase.Back:
                    {
                        var next = viewer.ScrollableWidth - Speed * clock.Elapsed.TotalSeconds;
                        if (next <= 0) { viewer.ScrollToHorizontalOffset(0); phase = Phase.HoldStart; clock.Restart(); }
                        else viewer.ScrollToHorizontalOffset(next);
                        break;
                    }
            }
        }

        public void Dispose()
        {
            disposed = true;
            Stop(null, null);
            UnwatchPreferences();
            timer.Tick -= Tick;
            viewer.Loaded -= Loaded;
            viewer.Unloaded -= Unloaded;
            viewer.SizeChanged -= Restart;
            viewer.IsVisibleChanged -= VisibilityChanged;
            viewer.ScrollChanged -= Scrolled;
        }
    }
}
