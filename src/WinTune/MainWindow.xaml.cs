using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using WinTune.ViewModels;

namespace WinTune;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private ScrollViewer? _liveScroll;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel(App.Services);
        _viewModel.LiveActivities.CollectionChanged += OnLiveActivitiesChanged;
        Closed += OnClosed;
        Loaded += (_, _) => _liveScroll = FindScrollViewer(LiveActivityBox);
        DataContext = _viewModel;
    }

    /// <summary>
    /// Sizes the window once the HWND exists, and again whenever the monitor or scaling changes.
    /// </summary>
    /// <remarks>
    /// The constructor has no PresentationSource yet, so the original call always fell back to the
    /// system-wide work area - which is in physical pixels at high DPI and produced a window wider than the
    /// screen. SourceInitialized is the first point at which the real monitor can be queried.
    /// </remarks>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        FitToWorkingArea();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FitToWorkingArea();
    }

    /// <summary>
    /// Keeps the newest live activity in view. The activity log is height-capped, so without
    /// this the tail of a running operation stays below the fold.
    /// </summary>
    private void OnLiveActivitiesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;

        // The view model marshals to the UI thread, but never assume it: layout calls must stay on it.
        if (!LiveActivityBox.Dispatcher.CheckAccess())
        {
            LiveActivityBox.Dispatcher.BeginInvoke(ScrollLiveActivitiesToEnd);
            return;
        }

        ScrollLiveActivitiesToEnd();
    }

    private void ScrollLiveActivitiesToEnd()
    {
        var count = LiveActivityBox.Items.Count;
        if (count == 0) return;

        // Follow the tail only when the user was already at the bottom. Forcing the scroll on every event
        // makes it impossible to read an earlier line while an operation is running.
        _liveScroll ??= FindScrollViewer(LiveActivityBox);
        if (_liveScroll is not null && _liveScroll.VerticalOffset < _liveScroll.ScrollableHeight - 4) return;

        LiveActivityBox.ScrollIntoView(LiveActivityBox.Items[count - 1]);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.LiveActivities.CollectionChanged -= OnLiveActivitiesChanged;
        Closed -= OnClosed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var answer = MessageBox.Show(
                "An operation is still running. Closing WinTune cancels it, and a cancelled repair may leave a partial change. Close anyway?",
                "WinTune",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _viewModel.CancelCommand.Execute(null);
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Sizes and positions the window inside the monitor work area.
    /// Uses the actual monitor geometry rather than <see cref="SystemParameters.WorkArea"/>: on
    /// high-DPI displays (for example 200% scaling) the system-wide value is reported in physical
    /// pixels while WPF window sizes are in device-independent pixels, which made the window far
    /// wider than the screen and pushed the right-hand rail and header controls out of view.
    /// </summary>
    private void FitToWorkingArea()
    {
        var workArea = GetWorkAreaInDips();
        if (workArea.Width <= 0 || workArea.Height <= 0) return;

        // Never render smaller than the layout can support, and never larger than the work area.
        Width = Math.Min(Math.Max(Width, MinWidth), workArea.Width);
        Height = Math.Min(Math.Max(Height, MinHeight), workArea.Height);

        // Keep the title bar on-screen when the default position no longer fits the monitor.
        Left = Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width));
        Top = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
    }

    /// <summary>
    /// Work area of the monitor the window is on, expressed in device-independent pixels.
    /// </summary>
    private Rect GetWorkAreaInDips()
    {
        try
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget is not null)
            {
                var scale = source.CompositionTarget.TransformToDevice.M11;
                if (scale > 0 && double.IsFinite(scale))
                {
                    var monitor = MonitorFromWindow(new WindowInteropHelper(this).Handle, MonitorDefaultToNearest);
                    if (monitor != IntPtr.Zero)
                    {
                        // GetMonitorInfo requires cbSize to be set before the call.
                        var info = new MonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
                        if (GetMonitorInfo(monitor, ref info))
                        {
                            var rc = info.rcWork;
                            return new Rect(
                                rc.Left / scale,
                                rc.Top / scale,
                                (rc.Right - rc.Left) / scale,
                                (rc.Bottom - rc.Top) / scale);
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // Fall through to the system value; sizing is best-effort and must never block startup.
        }

        return SystemParameters.WorkArea;
    }

    private const int MonitorDefaultToNearest = 2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public int dwFlags;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    private void OpenAdvancedTools_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var window = new AdvancedToolsWindow(vm) { Owner = this };
        window.ShowDialog();
    }
}
