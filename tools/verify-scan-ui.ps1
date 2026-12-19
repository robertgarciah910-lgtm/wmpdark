param(
    [string]$Exe = "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe",
    [string]$Report = "reports\scan-check.txt",
    [string]$Log = "reports\scan-ui.log",
    [int]$Seconds = 60
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$root = (Get-Location).Path
$exePath = Join-Path $root $Exe
$reportPath = Join-Path $root $Report
$logPath = Join-Path $root $Log

if (Test-Path $logPath) { Remove-Item $logPath -Force }

$proc = Start-Process -FilePath $exePath -ArgumentList @("--library-rebuild", $reportPath) -PassThru
$lines = New-Object System.Collections.Generic.List[string]

$deadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $deadline -and $proc.MainWindowHandle -eq 0) {
    Start-Sleep -Milliseconds 500
    $proc.Refresh()
}

if ($proc.MainWindowHandle -eq 0) {
    $lines.Add("no window: pid " + $proc.Id)
    Set-Content -Path $logPath -Value $lines -Encoding ASCII
    exit 1
}

$root_el = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$lines.Add("window: " + $root_el.Current.Name)

$textCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Text)
$itemCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::ListItem)

$sw = [Diagnostics.Stopwatch]::StartNew()

while ($sw.Elapsed.TotalSeconds -lt $Seconds -and -not $proc.HasExited) {
    try {
        $texts = $root_el.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)
        $progress = @()
        foreach ($t in $texts) {
            $name = $t.Current.Name
            if ($name -and $name.StartsWith("Indexing library")) { $progress += $name }
        }
        $items = $root_el.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond).Count
        $lines.Add(("t={0:0.0}s items={1} text={2}" -f $sw.Elapsed.TotalSeconds, $items, ($progress -join " / ")))
    }
    catch {
        $lines.Add(("t={0:0.0}s read failed: {1}" -f $sw.Elapsed.TotalSeconds, $_.Exception.Message))
    }

    Start-Sleep -Seconds 2
}

Set-Content -Path $logPath -Value $lines -Encoding ASCII
Write-Output ("log: " + $logPath)
