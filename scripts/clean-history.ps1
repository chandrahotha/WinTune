$appData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$hist = Join-Path $appData 'WinTune\history.jsonl'
if (Test-Path $hist) {
    $testNames = @('Boom', 'After', 'Slow', 'Runtime smoke full check', 'TelemetryTest', 'Findings', 'First', 'Second', 'Long', 'Good', 'Cancelled')
    $cleanLines = @()
    foreach ($line in [System.IO.File]::ReadAllLines($hist)) {
        $isTest = $false
        foreach ($name in $testNames) {
            if ($line.Contains("`"Name`":`"$name`"")) {
                $isTest = $true
                break
            }
        }
        if (-not $isTest -and $line.Trim().Length -gt 0) {
            $cleanLines += $line
        }
    }
    [System.IO.File]::WriteAllLines($hist, $cleanLines)
    Write-Output "Cleaned history. Total entries: $($cleanLines.Count)"
} else {
    Write-Output "History file does not exist."
}
