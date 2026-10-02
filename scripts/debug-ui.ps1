Add-Type -AssemblyName UIAutomationClient
$p = Get-Process WinTune | Select-Object -First 1
$main = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$all = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
Write-Host "Total elements: $($all.Count)"
foreach ($e in $all) {
    if ($e.Current.Name) {
        Write-Host "$($e.Current.ControlType.ProgrammaticName) | $($e.Current.Name)"
    }
}
