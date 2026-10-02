using System.Windows.Input;

namespace WinTune.ViewModels;

public sealed record ActionItem(
    string Title,
    string Subtitle,
    ICommand Command,
    string Glyph = "●",
    bool RequiresElevation = false,
    string Category = "General")
{
    public string ElevationBadge => RequiresElevation ? "UAC" : "";
}
