$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$exe = Join-Path $PSScriptRoot '..\src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe'
$exe = (Resolve-Path $exe).Path
$out = Join-Path $PSScriptRoot '..\reports\unidos-grid.log'

$proc = Start-Process -FilePath $exe -PassThru
$lines = New-Object System.Collections.Generic.List[string]

try {
    $deadline = (Get-Date).AddSeconds(40)
    $root = $null
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 700
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne 0) {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
            if ($root -ne $null) { break }
        }
    }
    if ($root -eq $null) { throw 'main window did not appear' }

    $lines.Add('window=' + $root.Current.Name)

    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'LibraryBtn')
    $lib = $null
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $lib = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($lib -ne $null) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($lib -eq $null) { throw 'LibraryBtn not found' }
    $lib.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $lines.Add('clicked=LibraryBtn')
    Start-Sleep -Seconds 2

    $searchCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SearchBox')
    $box = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $searchCond)
    if ($box -eq $null) { throw 'SearchBox not found' }
    $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Unidos Por La Cruz')
    $lines.Add('searched=Unidos Por La Cruz')
    Start-Sleep -Seconds 3

    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $index = 0
    foreach ($el in $all) {
        $name = $el.Current.Name
        if ([string]::IsNullOrWhiteSpace($name)) { continue }
        if ($name -notmatch 'Unidos Por La Cruz') { continue }
        $lines.Add(('uia[{0}] type={1} name={2}' -f $index, $el.Current.ControlType.ProgrammaticName, $name))
        $index++
    }

    $lines.Add('matches=' + $index)
}
catch {
    $lines.Add('ERROR ' + $_.Exception.Message)
}
finally {
    Start-Sleep -Milliseconds 500
    if (-not $proc.HasExited) { $proc.CloseMainWindow() | Out-Null; Start-Sleep -Seconds 2 }
    if (-not $proc.HasExited) { $proc.Kill() }
    $lines | Set-Content -Path $out -Encoding UTF8
    $lines | ForEach-Object { Write-Output $_ }
}
