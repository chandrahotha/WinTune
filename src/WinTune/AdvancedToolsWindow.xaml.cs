using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinTune.ViewModels;

namespace WinTune;

public partial class AdvancedToolsWindow : Window
{
    private readonly MainViewModel _vm;

    public AdvancedToolsWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        if (ToolsList.Items.Count == 0)
        {
            EmptyHint.Visibility = Visibility.Visible;
            SelectionHint.Text = "No Windows tools are available.";
        }

        // Move focus into the list so keyboard users can start navigating immediately.
        Loaded += (_, _) => ToolsList.Focus();

        // Kept inside the work area, which matters more here than on the main window: the main window re-fits
        // itself in its code-behind, and this one has no such logic of its own. At 200% scaling the work
        // height on a 1080p screen is 540 DIP, which is less than this window needs, so without the clamp its
        // OPEN and CLOSE buttons sit below the visible work area.
        SourceInitialized += (_, _) => FitToWorkArea(AdvancedToolsWindow_MarginRight);
        DpiChanged += (_, _) => FitToWorkArea(AdvancedToolsWindow_MarginRight);
    }

    private const double AdvancedToolsWindow_MarginRight = 24;

    /// <summary>
    /// Clamps this window to the monitor it is on, keeping the margin its XAML declares.
    /// </summary>
    private void FitToWorkArea(double margin)
    {
        try
        {
            var workArea = SystemParameters.WorkArea;
            var width = this.ActualWidth > 0 ? this.ActualWidth : Width;
            var height = this.ActualHeight > 0 ? this.ActualHeight : Height;

            if (width > workArea.Width) width = workArea.Width - margin;
            if (height > workArea.Height) height = workArea.Height - margin;
            if (width < MinWidth) width = MinWidth;
            if (height < MinHeight) height = MinHeight;

            var source = PresentationSource.FromVisual(this);
            var scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var maxWidth = workArea.Width / scaleX;
            var maxHeight = workArea.Height / scaleY;

            if (width > maxWidth) width = maxWidth;
            if (height > maxHeight) height = maxHeight;

            var left = Left + width > workArea.Right ? workArea.Right - width : Left;
            var top = Top + height > workArea.Bottom ? workArea.Bottom - height : Top;
            if (left < workArea.Left) left = workArea.Left;
            if (top < workArea.Top) top = workArea.Top;

            this.Width = width;
            this.Height = height;
            this.Left = left;
            this.Top = top;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // A window that has not been placed on a screen yet has no work area to fit. Not an error worth
            // reporting to the user; the next DPI change or move re-clamps it.
        }
    }

    private void ToolsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var hasSelection = ToolsList.SelectedItem is string;
        OpenButton.IsEnabled = hasSelection;
        SelectionHint.Text = hasSelection
            ? $"Ready to open {ToolsList.SelectedItem}."
            : "Select a tool to enable OPEN.";
    }

    private void Open_Click(object sender, RoutedEventArgs e) => LaunchSelected();

    private void ToolsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // A double-click on empty space has no selection; ignore it instead of appearing broken.
        if (ToolsList.SelectedItem is not string) return;
        LaunchSelected();
    }

    private void LaunchSelected()
    {
        if (ToolsList.SelectedItem is not string name || string.IsNullOrWhiteSpace(name)) return;
        _vm.LaunchAdvancedTool(name);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
