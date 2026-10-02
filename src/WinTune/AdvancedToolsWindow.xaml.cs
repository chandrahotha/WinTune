using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
