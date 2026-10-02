param(
    [string]$ExePath = '.\artifacts\portable\WinTune.exe',
    [string]$OutputDir = '.\artifacts\branding-check',
    [int]$StartupWaitSeconds = 25,
    [int]$SettleSeconds = 6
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

public static class TabTester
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
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
    public const uint MOUSEEVENTF_LEFTDOWN = 0x02;
    public const uint MOUSEEVENTF_LEFTUP = 0x04;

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

    public static Bitmap Window(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        System.Threading.Thread.Sleep(400);
        RECT rect;
        GetWindowRect(hwnd, out rect);
        int width = Math.Max(100, rect.Right - rect.Left);
        int height = Math.Max(100, rect.Bottom - rect.Top);
        var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IntPtr hdc = graphics.GetHdc();
            try {
                if (!PrintWindow(hwnd, hdc, 2)) {
                    PrintWindow(hwnd, hdc, 0);
                }
            }
            finally { graphics.ReleaseHdc(hdc); }
        }
        return bitmap;
    }

    public static void ClickPoint(int x, int y)
    {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(50);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(50);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(200);
    }
}
"@

function Get-WinTuneWindow {
    param([string]$TitlePattern, [int]$TimeoutSeconds = 25, [uint32]$ProcessId = 0)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $windows = [TabTester]::VisibleWindows($ProcessId)
        foreach ($title in $windows.Keys) {
            if ($title -like $TitlePattern) { return $windows[$title] }
        }
        Start-Sleep -Milliseconds 500
    }
    return [IntPtr]::Zero
}

$full = (Resolve-Path $ExePath).Path
$env:WINTUNE_SOFTWARE_RENDER = '1'
$process = Start-Process -FilePath $full -PassThru
try {
    $mainHandle = Get-WinTuneWindow -TitlePattern 'WinTune*' -TimeoutSeconds $StartupWaitSeconds -ProcessId ([uint32]$process.Id)
    if ($mainHandle -eq [IntPtr]::Zero) { throw "Main window not found." }
    Start-Sleep -Seconds $SettleSeconds

    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)

    function Select-Tab([string]$tabName) {
        Write-Host "Looking for TabItem: $tabName" -ForegroundColor Yellow
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $tabName)
        $el = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($el) {
            $pattern = $null
            if ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
                $pattern.Select()
                Write-Host "Selected tab $tabName via SelectionItemPattern" -ForegroundColor Green
                return $true
            }
            if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
                $pattern.Invoke()
                Write-Host "Invoked tab $tabName via InvokePattern" -ForegroundColor Green
                return $true
            }
            try {
                $pt = $el.GetClickablePoint()
                [TabTester]::ClickPoint([int]$pt.X, [int]$pt.Y)
                Write-Host "Clicked tab $tabName via point ($($pt.X), $($pt.Y))" -ForegroundColor Green
                return $true
            } catch {
                Write-Warning "Could not click point for $($tabName): $($_.Exception.Message)"
            }
        } else {
            Write-Warning "Element not found: $tabName"
        }
        return $false
    }

    function Save-Screen([string]$name) {
        $outPath = Join-Path $OutputDir $name
        $bmp = [TabTester]::Window($mainHandle)
        try { $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png) }
        finally { $bmp.Dispose() }
        Write-Host "Saved $outPath" -ForegroundColor Cyan
    }

    # 1. Storage Review
    Select-Tab "STORAGE REVIEW"
    Start-Sleep -Seconds 1
    Save-Screen "tab-storage-review.png"

    # 2. Startup Programs
    Select-Tab "STARTUP PROGRAMS"
    Start-Sleep -Seconds 1
    Save-Screen "tab-startup-programs.png"

    # 3. Maintenance History
    Select-Tab "MAINTENANCE HISTORY"
    Start-Sleep -Seconds 1
    Save-Screen "tab-maintenance-history.png"

    # 4. Diagnostic Findings
    Select-Tab "DIAGNOSTIC FINDINGS"
    Start-Sleep -Seconds 1
    Save-Screen "tab-diagnostic-findings.png"

    # 5. Trigger a quick scan to verify scan completion and report generation!
    Write-Host "Triggering STORAGE scan..." -ForegroundColor Yellow
    $storageButtonCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, "STORAGE")
    $storageBtn = $main.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $storageButtonCond)
    if ($storageBtn) {
        $p = $null
        if ($storageBtn.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) {
            $p.Invoke()
            Write-Host "Clicked STORAGE scan button." -ForegroundColor Green
            Start-Sleep -Seconds 5
            Save-Screen "scan-storage-running.png"
            Start-Sleep -Seconds 5
            Save-Screen "scan-storage-completed.png"
        }
    }
} finally {
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        Start-Sleep -Seconds 2
    }
    if (-not $process.HasExited) { $process.Kill() }
}
