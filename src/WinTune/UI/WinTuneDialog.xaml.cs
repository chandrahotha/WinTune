using System.Windows;
using System.Windows.Controls;

namespace WinTune.UI;

public partial class WinTuneDialog : Window
{
    public WinTuneDialog(string message, string caption, DialogKind kind, bool destructive)
    {
        InitializeComponent();

        Title = caption;
        HeadingText.Text = caption;
        MessageText.Text = message;

        var isConfirm = kind == DialogKind.Confirm;
        OkButton.Visibility = isConfirm ? Visibility.Collapsed : Visibility.Visible;
        YesButton.Visibility = isConfirm ? Visibility.Visible : Visibility.Collapsed;
        NoButton.Visibility = isConfirm ? Visibility.Visible : Visibility.Collapsed;
        OkButton.IsDefault = !isConfirm;

        if (isConfirm)
        {
            // Destructive actions default to No and give the refusal the stronger visual weight.
            YesButton.Style = (Style)FindResource(destructive ? "CancelButton" : "ActionButton");
            YesButton.IsDefault = !destructive;
            NoButton.IsDefault = destructive;
            Loaded += (_, _) => (destructive ? NoButton : YesButton).Focus();
        }
        else
        {
            YesButton.IsDefault = false;
            NoButton.IsDefault = false;
            Loaded += (_, _) => OkButton.Focus();
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
