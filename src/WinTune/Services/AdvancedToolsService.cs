using System.Diagnostics;
using WinTune.Infrastructure;

namespace WinTune.Services;

public sealed class AdvancedToolsService
{
    private readonly JsonlLogger _logger;
    public AdvancedToolsService(JsonlLogger logger) => _logger = logger;

    private static readonly IReadOnlyDictionary<string, (string File, string Args)> Tools = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
    {
        ["Task Manager"] = ("taskmgr.exe", ""),
        ["Device Manager"] = ("devmgmt.msc", ""),
        ["Services"] = ("services.msc", ""),
        ["Event Viewer"] = ("eventvwr.msc", ""),
        ["Disk Management"] = ("diskmgmt.msc", ""),
        ["Resource Monitor"] = ("resmon.exe", ""),
        ["Reliability Monitor"] = ("perfmon.exe", "/rel"),
        ["System Information"] = ("msinfo32.exe", ""),
        ["PowerShell"] = ("powershell.exe", "-NoLogo -NoProfile"),
        ["Command Prompt"] = ("cmd.exe", ""),
        ["Windows Terminal"] = ("wt.exe", ""),
        ["Registry Editor"] = ("regedit.exe", ""),
        ["Control Panel"] = ("control.exe", ""),
        ["Windows Security"] = ("windowsdefender:", "")
    };

    public void Launch(string name)
    {
        if (!Tools.TryGetValue(name, out var tool)) throw new ArgumentException($"Unknown advanced tool: {name}");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = tool.File,
                Arguments = tool.Args,
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory
            };
            using var process = Process.Start(psi);
            if (process is null && !tool.File.EndsWith(":", StringComparison.Ordinal))
            {
                _logger.Warn("Advanced tool launch returned null process handle", new { name });
            }
            _logger.Info("Advanced tool launched", new { name });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _logger.Warn("Failed to launch advanced tool (Win32Exception)", new { name, error = ex.Message });
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Unexpected failure launching advanced tool", new { name, error = ex.Message });
            throw;
        }
    }
}
