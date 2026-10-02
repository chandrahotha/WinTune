using System.Security.Principal;

namespace WinTune.Infrastructure;

public static class AdminChecker
{
    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("AdminChecker.IsAdministrator failed: {0}", ex.Message);
            return false;
        }
    }
}
