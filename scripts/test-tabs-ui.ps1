param(
    [string]$ExePath = '.\src\WinTune\bin\Release\net10.0-windows\win-x64\WinTune.exe'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$env:WINTUNE_SOFTWARE_RENDER = '1'
$process = Start-Process -FilePath (Resolve-Path $ExePath).Path -PassThru
try {
    Add-Type -ReferencedAssemblies 'System.Drawing.dll' -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class WCap {
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc c, IntPtr p);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder t, int m);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    public static Dictionary<string, IntPtr> Visible(uint pid) {
        var d = new Dictionary<string, IntPtr>();
        EnumWindows((h, p) => {
            if (IsWindowVisible(h)) {
                uint pOut; GetWindowThreadProcessId(h, out pOut);
                if (pOut == pid) {
                    var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity);
                    if (sb.Length > 0 && !d.ContainsKey(sb.ToString())) d[sb.ToString()] = h;
                }
            }
            return true;
        }, IntPtr.Zero);
        return d;
    }
}
"@
    $mainHandle = [IntPtr]::Zero
    for ($i = 0; $i -lt 30; $i++) {
        $dict = [WCap]::Visible([uint32]$process.Id)
        foreach ($k in $dict.Keys) {
            if ($k -like 'WinTune*') { $mainHandle = $dict[$k]; break }
        }
        if ($mainHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($mainHandle -eq [IntPtr]::Zero) { throw "Could not find main window." }
    $main = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)
    if (-not $main) { throw "Could not get AutomationElement for MainWindow." }

    # Find Tab Items
    $tabCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)
    $tabs = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tabCond)
    Write-Output "Found $($tabs.Count) tab items:"
    foreach ($tab in $tabs) {
        Write-Output " - Tab: $($tab.Current.Name)"
    }

    # Click STORAGE REVIEW tab
    $storageTab = $null
    foreach ($tab in $tabs) {
        if ($tab.Current.Name -like '*STORAGE REVIEW*') { $storageTab = $tab; break }
    }
    if ($storageTab) {
        $selectPattern = $storageTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $selectPattern.Select()
        Start-Sleep -Seconds 1
        Write-Output "Selected STORAGE REVIEW tab."
    }

    $listCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::List)
    $lists = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $listCond)
    foreach ($list in $lists) {
        $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $items = $list.FindAll([System.Windows.Automation.TreeScope]::Children, $itemCond)
        if ($items.Count -gt 0) {
            Write-Output "List '$($list.Current.Name)' has $($items.Count) items."
        }
    }

    # Click MAINTENANCE HISTORY tab
    $historyTab = $null
    foreach ($tab in $tabs) {
        if ($tab.Current.Name -like '*MAINTENANCE HISTORY*') { $historyTab = $tab; break }
    }
    if ($historyTab) {
        $selectPattern = $historyTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $selectPattern.Select()
        Start-Sleep -Seconds 1
        Write-Output "Selected MAINTENANCE HISTORY tab."
    }

    $lists = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $listCond)
    foreach ($list in $lists) {
        $itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $items = $list.FindAll([System.Windows.Automation.TreeScope]::Children, $itemCond)
        if ($items.Count -gt 0) {
            Write-Output "List '$($list.Current.Name)' has $($items.Count) items."
        }
    }
} finally {
    if (-not $process.HasExited) { $process.Kill() }
}
