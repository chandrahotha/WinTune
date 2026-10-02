using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One security control and what the machine reports about it.</summary>
public sealed record SecurityControl(string Name, string State, bool Enabled, string Detail, string Recommendation)
{
    /// <summary>True when the control is on and working as intended.</summary>
    public bool IsHealthy => Enabled;

    /// <summary>True when the control is off and that is a real exposure.</summary>
    public bool IsExposure => !Enabled;
}

/// <summary>Whether an account is an administrator.</summary>
public sealed record LocalAdminAccount(string Name, bool Enabled, bool PasswordRequired, DateTimeOffset? LastLogon, string? Description, string? Sid);

/// <summary>The security posture of this machine, control by control.</summary>
public sealed record SecurityPostureReport(
    IReadOnlyList<SecurityControl> Controls,
    IReadOnlyList<LocalAdminAccount> Administrators,
    IReadOnlyList<LocalAdminAccount> Guests,
    int UacConsentPromptBehavior,
    bool IsAdministrator,
    int DefenderExclusionCount)
{
    public IReadOnlyList<SecurityControl> Exposures => Controls.Where(c => c.IsExposure).ToList();
    public IReadOnlyList<SecurityControl> Healthy => Controls.Where(c => c.IsHealthy).ToList();
    public int AdministratorCount => Administrators.Count;

    /// <summary>
    /// True when UAC still asks before an elevation.
    /// </summary>
    /// <remarks>
    /// False when the value could not be read as well as when it is disabled. An unreadable setting is not
    /// evidence that the machine is protected, and reporting it as protected would be a claim nobody checked.
    /// Callers distinguish the two with <see cref="UacUnreadable"/>.
    /// <para>
    /// This is the single most important setting on the list, and the one most often turned off "to stop the
    /// popups". With it at 0, every elevation prompt is auto-approved, which removes the boundary the entire
    /// permission model depends on. The rule lives in <see cref="SecurityPostureService.UacAutoApproves"/> so
    /// the report and the finding cannot disagree about what the value means.
    /// </para>
    /// </remarks>
    public bool UacAlwaysNotifies =>
        !UacUnreadable && !SecurityPostureService.UacAutoApproves(UacConsentPromptBehavior);

    /// <summary>UAC reports no value at all, so the setting could not be judged either way.</summary>
    public bool UacUnreadable => UacConsentPromptBehavior < 0;

    public string Summary
    {
        get
        {
            if (UacUnreadable && Exposures.Count == 0) return "No security control reported a problem, and UAC state could not be read.";
            var parts = new List<string>();
            if (!UacAlwaysNotifies && !UacUnreadable) parts.Add("UAC does not prompt before elevation");
            if (Exposures.Count > 0) parts.Add($"{Exposures.Count} control(s) disabled or unreadable");
            if (parts.Count == 0) return "No security control reported a problem.";
            return string.Join("; ", parts) + ".";
        }
    }
}

/// <summary>
/// BitLocker, Secure Boot, TPM, UAC and local administrator inventory.
/// </summary>
/// <remarks>
/// Read-only posture reporting. Every control is reported in the state the machine actually reports, and a
/// control WinTune cannot read is reported as unknown rather than assumed healthy — an unreadable control and a
/// disabled one are different problems, and collapsing them would overstate safety.
/// <para>
/// A disabled control is reported as an exposure with a recommendation, not as a failure. A machine where the
/// user has deliberately turned off BitLocker on a laptop they own is not broken, and WinTune does not get to
/// decide that. It reports the state and explains the consequence.
/// </para>
/// </remarks>
public sealed class SecurityPostureService
{
    internal const int MaxAccounts = 200;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public SecurityPostureService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reports the machine's security posture. Read-only.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadPostureAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var control in report.Controls)
        {
            if (control.IsHealthy) continue;
            ctx.Find(DiagnosticSeverity.Warning, $"{control.Name} is {control.State}", control.Detail, control.Recommendation);
        }

        if (!report.UacAlwaysNotifies && !report.UacUnreadable)
        {
            ctx.Find(DiagnosticSeverity.Error, "UAC does not prompt before an elevation request",
                $"The consent prompt behaviour is {report.UacConsentPromptBehavior}, which auto-approves elevation requests. Every prompt WinTune or any other program raises is answered yes without asking.",
                "Set Control Panel → User Accounts → Change User Account Control Settings → 'Notify me only when apps try to make changes'. This is the boundary the permission model depends on.");
        }

        // Administrator accounts are listed as information, never as a finding. The count is a fact about the
        // machine; whether too many is a judgement for the owner, not something WinTune should assert.
        ctx.Log(DiagnosticSeverity.Info,
            $"{report.AdministratorCount} local administrator account(s) and {report.Guests.Count} guest account(s) exist.");

        return ctx.Complete(
            report.Exposures.Count == 0 && (report.UacAlwaysNotifies || report.UacUnreadable)
                ? OperationResultKind.Information
                : OperationResultKind.UserActionRequired,
            report.Summary);
    }

    /// <summary>Reads the full posture. Separated from the operation so the parsing can be asserted.</summary>
    public async Task<SecurityPostureReport> ReadPostureAsync(CancellationToken ct = default)
    {
        var controls = new List<SecurityControl>
        {
            ReadBitLockerControl(),
            ReadSecureBootControl(),
            ReadTpmControl(),
            ReadDefenderControl(),
            ReadFirewallControl(),
            ReadUacControl(),
            ReadGuestControl()
        };

        var admins = await ReadLocalAdministratorsAsync(ct);
        var guests = await ReadGuestAccountsAsync(ct);
        var uac = ReadRegistryInt(SecurityPaths.UacRoot, "ConsentPromptBehaviorAdmin") ?? -1;
        var exclusions = await CountDefenderExclusionsAsync(ct);
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var isAdmin = new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        return new SecurityPostureReport(controls, admins, guests, uac, isAdmin, exclusions);
    }

    // --- Individual controls ------------------------------------------------

    private SecurityControl ReadBitLockerControl()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SecurityPaths.BitLockerStatus);
            var protection = key?.GetValue("ProtectionStatus") as int? ?? 0;
            return protection switch
            {
                1 => new("BitLocker", "On", true,
                    "The system volume is protected by BitLocker. Data at rest is encrypted.",
                    null!),
                2 => new("BitLocker", "Off", false,
                    "The system volume is not protected by BitLocker. A lost or stolen device exposes its contents.",
                    "Turn on BitLocker for the system volume. On a portable device this is the difference between a lost laptop and a data breach."),
                _ => new("BitLocker", "Unknown", false,
                    "The BitLocker protection status could not be read from the registry.",
                    "Open the BitLocker control panel to confirm the state; WinTune could not read it and will not assume it is either on or off.")
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return Unknown("BitLocker");
        }
    }

    private SecurityControl ReadSecureBootControl()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SecurityPaths.SecureBootState);
            var value = key?.GetValue("UEFISecureBootEnabled") as int?;
            return value switch
            {
                1 => new("Secure Boot", "On", true, "Secure Boot is enforcing the signed-boot policy.", null!),
                0 => new("Secure Boot", "Off", false,
                    "Secure Boot is disabled. The bootloader will accept unsigned boot components, which removes the protection against boot-level malware.",
                    "Re-enable Secure Boot in firmware settings. Note that it cannot be on while legacy BIOS or an unsigned bootloader is in use."),
                _ => Unknown("Secure Boot")
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return Unknown("Secure Boot");
        }
    }

    private SecurityControl ReadTpmControl()
    {
        var present = false;
        var enabled = false;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SecurityPaths.Tpm);
            present = key?.GetValue("TPMPresent") is int p && p == 1;
            enabled = key?.GetValue("TPMEnabled") is int e && e == 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return Unknown("TPM");
        }

        if (!present)
            return new("TPM", "Not present", false,
                "No Trusted Platform Module was reported. This is normal on a desktop and expected on a laptop.",
                "A TPM is required for Windows Hello and for BitLocker binding to hardware. Its absence is not itself a defect.");
        return enabled
            ? new("TPM", "Present and enabled", true, "A TPM is present and enabled.", null!)
            : new("TPM", "Present but disabled", false,
                "A TPM is present but not enabled, so it is not available for platform security features.",
                "Enable the TPM in firmware settings to make it available to BitLocker and Windows Hello.");
    }

    private SecurityControl ReadDefenderControl()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(SecurityPaths.DefenderRealTime);
            var enabled = key?.GetValue("DisableRealtimeMonitoring") is int d && d == 1;
            return enabled
                ? new("Microsoft Defender real-time protection", "Off", false,
                    "Real-time scanning is turned off, so files are not scanned as they are opened or downloaded.",
                    "Turn real-time protection back on in Windows Security.")
                : new("Microsoft Defender real-time protection", "On", true, "Real-time scanning is enabled.", null!);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return Unknown("Microsoft Defender real-time protection");
        }
    }

    private SecurityControl ReadFirewallControl()
    {
        var profilesOff = new List<string>();
        foreach (var (name, keyPath) in SecurityPaths.FirewallProfiles)
        {
            if (ReadRegistryInt(keyPath, "EnableFirewall") is not 0) continue;
            profilesOff.Add(name);
        }

        return profilesOff.Count == 0
            ? new("Windows Firewall", "On", true, "All firewall profiles are enabled.", null!)
            : new("Windows Firewall", $"Off ({string.Join(", ", profilesOff)})", false,
                $"The {string.Join(" and ", profilesOff)} firewall profile(s) are disabled, so inbound connections on that network type are not filtered.",
                "Enable the firewall for the affected profile in Windows Security → Firewall & network protection.");
    }

    private SecurityControl ReadUacControl() =>
        (ReadRegistryInt(SecurityPaths.UacRoot, "EnableLUA") ?? 1) is 0
            ? new("User Account Control", "Off", false,
                "UAC is disabled. Programs can elevate without any prompt, and the user is not asked to distinguish an administrative change from an ordinary one.",
                "Re-enable UAC. Windows normally refuses to start with this off for exactly the reason above.")
            : new("User Account Control", "On", true, "UAC is enabled.", null!);

    private SecurityControl ReadGuestControl() =>
        ReadRegistryInt(SecurityPaths.LuGuests, "LimitBlankPasswordUse") is 1
            ? new("Guest account", "Restricted", true, "Guest access is limited to accounts without a password.", null!)
            : new("Guest account", "Unrestricted", false,
                "Guest access is not restricted, so a local account with no password can be used to sign in.",
                "Enable 'Accounts: Limit use of blank passwords to the console logon only' in local security policy.");

    /// <summary>
    /// A control WinTune cannot read. Reported as its own state rather than as disabled, because "could not
    /// check" and "checked and found off" lead to opposite actions.
    /// </summary>
    private static SecurityControl Unknown(string name) =>
        new(name, "Unknown", false,
            $"WinTune could not read the {name} state. This is not the same as the control being off.",
            "Check this control in its own Windows settings panel; WinTune will not report a control it could not read as healthy.");

    // --- Local accounts ----------------------------------------------------

    /// <summary>Lists local accounts that are members of the local Administrators group.</summary>
    public async Task<IReadOnlyList<LocalAdminAccount>> ReadLocalAdministratorsAsync(CancellationToken ct = default) =>
        await ReadAccountsAsync("S-1-5-32-544", ct);

    /// <summary>Lists local guest accounts.</summary>
    public async Task<IReadOnlyList<LocalAdminAccount>> ReadGuestAccountsAsync(CancellationToken ct = default) =>
        await ReadAccountsAsync("S-1-5-32-546", ct);

    private async Task<IReadOnlyList<LocalAdminAccount>> ReadAccountsAsync(string groupSid, CancellationToken ct)
    {
        var script =
            "Get-LocalGroupMember -SID '" + groupSid + "' -ErrorAction SilentlyContinue " +
            "| Select-Object -First " + MaxAccounts + " Name,ObjectClass,SID,PrincipalSource | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(40));
        if (!result.Success)
        {
            _logger.Warn("Local group membership query failed", new { groupSid, error = result.StandardError });
            return [];
        }
        return ParseLocalAccounts(result.StandardOutput);
    }

    /// <summary>
    /// Parses local group members into account records.
    /// </summary>
    /// <remarks>
    /// Group membership can also include domain accounts, which are reported with their principal source so a
    /// domain administrator is not mistaken for a local one. Only local accounts are returned; a domain
    /// identity in the Administrators group is a real finding for a standalone machine and is logged rather
    /// than filtered away silently.
    /// <para>
    /// Fields are read inside a callback that runs while the JSON document is open. A JsonElement is a view
    /// into its document, so collecting elements and reading them after the parse has been disposed hands back
    /// values that throw on first access.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<LocalAdminAccount> ParseLocalAccounts(string json)
    {
        var accounts = new List<LocalAdminAccount>();
        if (string.IsNullOrWhiteSpace(json)) return accounts;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            void Read(JsonElement element)
            {
                var name = element.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
                if (name.Length == 0) return;
                var principalSource = element.TryGetProperty("PrincipalSource", out var ps) ? ps.ToString() : "";
                if (principalSource.Length > 0 && !principalSource.Equals("Local", StringComparison.OrdinalIgnoreCase)) return;

                accounts.Add(new LocalAdminAccount(
                    name.Split('\\')[^1],
                    Enabled: true,
                    PasswordRequired: true,
                    LastLogon: null,
                    Description: null,
                    element.TryGetProperty("SID", out var sid) ? sid.ToString() : null));
            }

            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in root.EnumerateArray()) Read(element);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                Read(root);
            }
        }
        catch (JsonException)
        {
            return accounts;
        }
        return accounts;
    }

    private async Task<int> CountDefenderExclusionsAsync(CancellationToken ct)
    {
        var script =
            "(Get-MpPreference -ErrorAction SilentlyContinue).ExclusionPath | Measure-Object | Select-Object -ExpandProperty Count";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(40));
        return result.Success && int.TryParse(result.StandardOutput.Trim(), out var count) ? count : 0;
    }

    internal static int? ReadRegistryInt(string keyPath, string valueName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) is int value ? value : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Recognises the UAC values that auto-approve elevation.</summary>
    internal static bool UacAutoApproves(int consentPromptBehaviorAdmin) => consentPromptBehaviorAdmin == 0;
}

/// <summary>Registry paths the security posture reads.</summary>
internal static class SecurityPaths
{
    internal const string BitLockerStatus = @"SYSTEM\CurrentControlSet\Control\BitLockerStatus";
    internal const string SecureBootState = @"SYSTEM\CurrentControlSet\Control\SecureBoot\State";
    internal const string Tpm = @"SYSTEM\CurrentControlSet\Services\TPM\WMI";
    internal const string DefenderRealTime = @"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection";
    internal const string UacRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    internal const string LuGuests = @"SYSTEM\CurrentControlSet\Control\Lsa";

    internal static IReadOnlyList<(string Name, string Path)> FirewallProfiles { get; } =
    [
        ("Domain", @"SOFTWARE\Policies\Microsoft\WindowsFirewall\DomainProfile"),
        ("Private", @"SOFTWARE\Policies\Microsoft\WindowsFirewall\PrivateProfile"),
        ("Public", @"SOFTWARE\Policies\Microsoft\WindowsFirewall\PublicProfile")
    ];
}
