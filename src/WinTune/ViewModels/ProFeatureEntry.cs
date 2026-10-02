namespace WinTune.ViewModels;

/// <summary>
/// One paid capability as shown in the cockpit.
/// </summary>
/// <remarks>
/// Paid features are listed rather than hidden. A user who cannot use them should be able to see what exists
/// and why, which is the opposite of the nag screens and feature crippling the product promises not to ship.
/// </remarks>
public sealed record ProFeatureEntry(string Title, string Description, bool Unlocked, string State)
{
    public string StateTone => Unlocked ? "Good" : "Warning";
}