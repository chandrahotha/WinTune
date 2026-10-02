namespace WinTune.Services;

/// <summary>
/// The four product editions.
/// </summary>
/// <remarks>
/// Ordered by capability, and the ordering is meaningful: a check is satisfied when the licensed tier is at
/// least the required one, so an Enterprise key satisfies a Pro requirement without every gate needing to
/// know about Enterprise specifically.
/// </remarks>
public enum ProTier
{
    /// <summary>The Apache-2.0 core. Everything safety-related and every base operation lives here.</summary>
    Community = 0,

    /// <summary>Automation, history, advanced repair and reporting for one advanced user.</summary>
    Pro = 1,

    /// <summary>Multi-machine, remote and client-facing workflow for people who maintain other people's PCs.</summary>
    Technician = 2,

    /// <summary>On-prem fleet governance, policy and audit for an organisation.</summary>
    Enterprise = 3
}

public static class TierRanking
{
    /// <summary>True when a licence at <paramref name="held"/> satisfies a requirement of <paramref name="required"/>.</summary>
    public static bool Satisfies(ProTier held, ProTier required) => held >= required;

    public static string Label(ProTier tier) => tier switch
    {
        ProTier.Community => "WinTune Community",
        ProTier.Pro => "WinTune Pro",
        ProTier.Technician => "WinTune Technician",
        _ => "WinTune Enterprise"
    };

    /// <summary>
    /// The lowest tier that carries a given capability, as a complete sentence fragment.
    /// </summary>
    /// <remarks>
    /// Returns a whole clause, so a caller must use it on its own rather than embedding it in a template. The
    /// licence message previously produced "Requires WinTune Pro is needed for this" by appending "is needed
    /// for this" to this string.
    /// </remarks>
    public static string DescribeRequirement(ProTier required) => required switch
    {
        ProTier.Community => "Available to everyone",
        ProTier.Pro => "Requires WinTune Pro",
        ProTier.Technician => "Requires WinTune Technician",
        _ => "Requires WinTune Enterprise"
    };
}
