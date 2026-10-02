param(
    [string]$ExePath = '.\src\WinTune\bin\Release\net10.0-windows\win-x64\WinTune.exe',
    [string]$OutputDir = '.\artifacts\branding-check',
    [int]$StartupWaitSeconds = 25,
    [int]$SettleSeconds = 12,
    [switch]$AdvancedTools
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -ReferencedAssemblies 'System.Drawing.dll' -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

public static class WinTuneCapture
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    // Without this the process reports DPI-virtualized bounds and captures get cropped on scaled displays.
    public static void EnablePerMonitorDpiAwareness()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    public static Dictionary<string, IntPtr> VisibleWindows(uint targetProcessId = 0)
    {
        var windows = new Dictionary<string, IntPtr>();
        EnumWindows(delegate(IntPtr hwnd, IntPtr param)
        {
            if (IsWindowVisible(hwnd))
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (targetProcessId == 0 || pid == targetProcessId)
                {
                    var buffer = new StringBuilder(512);
                    GetWindowText(hwnd, buffer, buffer.Capacity);
                    string title = buffer.ToString();
                    if (title.Length > 0 && !windows.ContainsKey(title)) { windows[title] = hwnd; }
                }
            }

            return true;
        }, IntPtr.Zero);
        return windows;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    public static Bitmap Window(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        System.Threading.Thread.Sleep(500);
        RECT rect;
        GetWindowRect(hwnd, out rect);
        int width = Math.Max(100, rect.Right - rect.Left);
        int height = Math.Max(100, rect.Bottom - rect.Top);
        var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IntPtr hdc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, 2))
                {
                    PrintWindow(hwnd, hdc, 0);
                }
            }
            finally { graphics.ReleaseHdc(hdc); }
        }

        return bitmap;
    }
}
"@

function Get-WinTuneWindow {
    param([string]$TitlePattern, [int]$TimeoutSeconds = 25, [uint32]$ProcessId = 0)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $windows = [WinTuneCapture]::VisibleWindows($ProcessId)
        foreach ($title in $windows.Keys) {
            if ($title -like $TitlePattern) { return $windows[$title] }
        }
        Start-Sleep -Milliseconds 500
    }
    return [IntPtr]::Zero
}

function Save-WindowCapture {
    param([IntPtr]$Handle, [string]$Path)
    $bitmap = [WinTuneCapture]::Window($Handle)
    try { $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png) }
    finally { $bitmap.Dispose() }
}

$full = (Resolve-Path $ExePath).Path
if (-not (Test-Path $full)) { throw "Executable not found: $full" }
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }
[WinTuneCapture]::EnablePerMonitorDpiAwareness()
$out = (Resolve-Path $OutputDir).Path

$env:WINTUNE_SOFTWARE_RENDER = '1'
$process = Start-Process -FilePath $full -PassThru
try {
    $mainHandle = Get-WinTuneWindow -TitlePattern 'WinTune*' -TimeoutSeconds $StartupWaitSeconds -ProcessId ([uint32]$process.Id)
    if ($mainHandle -eq [IntPtr]::Zero) { throw "Main window not found." }
    Start-Sleep -Seconds $SettleSeconds
    Save-WindowCapture -Handle $mainHandle -Path (Join-Path $out 'ui-glow.png')
    Save-WindowCapture -Handle $mainHandle -Path (Join-Path $root 'assets\WinTune-Cockpit.png')
    Write-Host "Captured main window to ui-glow.png and assets\WinTune-Cockpit.png" -ForegroundColor Green

    if ($AdvancedTools) {
        $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'ADVANCED TOOLS')
        $button = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if (-not $button) {
            $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'ADVANCED WINDOWS TOOLS')
            $button = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        }
        if (-not $button) { throw "ADVANCED TOOLS button not found." }
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $advancedHandle = Get-WinTuneWindow -TitlePattern '*Advanced Windows Tools*' -TimeoutSeconds 25
        if ($advancedHandle -eq [IntPtr]::Zero) { throw "Advanced Windows Tools window not found." }
        Start-Sleep -Seconds 3
        Save-WindowCapture -Handle $advancedHandle -Path (Join-Path $out 'advanced-tools-glow.png')
        Write-Host "Captured Advanced Windows Tools window to advanced-tools-glow.png" -ForegroundColor Green
    }
} finally {
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 3
    }
    if (-not $process.HasExited) { $process.Kill() }
}
