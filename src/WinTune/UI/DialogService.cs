using System.Windows;

namespace WinTune.UI;

public enum DialogKind
{
    Information,
    Warning,
    Error,
    Confirm
}

/// <summary>User-facing questions and notices, abstracted so view-model tests stay headless.</summary>
public interface IDialogService
{
    bool Confirm(string message, string caption, bool destructive = true);
    void Inform(string message, string caption);
    void Warn(string message, string caption);
    void Error(string message, string caption);
}

/// <summary>
/// Themed WPF implementation. A headless test or a background context has no dialog owner, so a confirmation
/// fails closed and informational notices are no-ops rather than native dialogs nobody can see.
/// </summary>
public sealed class WpfDialogService : IDialogService
{
    public bool Confirm(string message, string caption, bool destructive = true) =>
        Show(message, caption, DialogKind.Confirm, destructive);

    public void Inform(string message, string caption) => Show(message, caption, DialogKind.Information);

    public void Warn(string message, string caption) => Show(message, caption, DialogKind.Warning);

    public void Error(string message, string caption) => Show(message, caption, DialogKind.Error);

    private static bool Show(string message, string caption, DialogKind kind, bool destructive = false)
    {
        var app = Application.Current;
        if (app is null) return false;

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Show(message, caption, kind, destructive));

        var dialog = new WinTuneDialog(message, caption, kind, destructive);
        var owner = app.MainWindow;
        if (owner is not null && owner.IsVisible && !ReferenceEquals(owner, dialog)) dialog.Owner = owner;

        return dialog.ShowDialog() == true;
    }
}
