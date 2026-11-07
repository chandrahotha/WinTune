using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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

        // The dialog is a confirmation, not a document: if it does not fit the screen it is unusable rather
        // than merely awkward, and its buttons are the only way out.
        SourceInitialized += (_, _) => FitToWorkArea();
        DpiChanged += (_, _) => FitToWorkArea();
    }

    /// <summary>
    /// Clamps this dialog to the monitor it is on.
    /// </summary>
    private void FitToWorkArea()
    {
        try
        {
            var workArea = SystemParameters.WorkArea;
            var source = PresentationSource.FromVisual(this);
            var scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            var wantedWidth = this.ActualWidth > 0 ? this.ActualWidth : Width;
            var wantedHeight = this.ActualHeight > 0 ? this.ActualHeight : Height;
            var maxWidth = workArea.Width / scaleX;
            var maxHeight = workArea.Height / scaleY;

            // MaxHeight only caps the height; the message area stays legible because MessageText wraps and the
            // content is a ScrollViewer in the XAML.
            if (wantedWidth > maxWidth) wantedWidth = maxWidth;
            if (wantedHeight > maxHeight) wantedHeight = maxHeight;

            if (wantedWidth < MinWidth) wantedWidth = MinWidth;
            if (wantedHeight < MinHeight) wantedHeight = MinHeight;

            this.Width = wantedWidth;
            this.Height = wantedHeight;

            var left = Left + wantedWidth > workArea.Right ? workArea.Right - wantedWidth : Left;
            var top = Top + wantedHeight > workArea.Bottom ? workArea.Bottom - wantedHeight : Top;
            if (left < workArea.Left) left = workArea.Left;
            if (top < workArea.Top) top = workArea.Top;

            this.Left = left;
            this.Top = top;

            // A confirmation whose text has to be scrolled is read far less carefully than one that fits.
            MaxHeight = maxHeight;
            MaxWidth = maxWidth;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // A window not yet placed on a screen has no work area to fit; the next DPI change re-clamps it.
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
