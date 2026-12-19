#requires -Version 5.1
<#
    Language-neutral gate for the Tag assistant window.

    It starts the app, opens Tools (Tools / Herramientas), selects the Tag assistant
    entry (Tag assistant / Asistente de etiquetas), and checks that a second window of
    the same process contains the button that analyzes the library and the button that
    applies the selection (Analyze library / Analizar biblioteca and Apply selected /
    Aplicar selección). It prints that window's control list and checks that the app is
    still alive at the end. Exit 0 only when every condition holds.

    -Exe relative is resolved against $PSScriptRoot. -AppArgs passes extra app
    arguments, for example: -AppArgs '--lang','es'.
#>
param(
    [string]$Exe = "",
    [string[]]$AppArgs = @()
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $PSScriptRoot "..\src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
elseif (-not [System.IO.Path]::IsPathRooted($Exe)) {
    $Exe = Join-Path $PSScriptRoot $Exe
}
$Exe = [System.IO.Path]::GetFullPath($Exe)

if (-not (Test-Path -LiteralPath $Exe)) {
    Write-Output ("VERDICT: FAIL  exe not found: " + $Exe)
    exit 1
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class Win {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);

    public static List<string> Visible(uint target) {
        var list = new List<string>();
        EnumWindows(delegate (IntPtr h, IntPtr l) {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == target && IsWindowVisible(h)) {
                var sb = new StringBuilder(512);
                GetWindowTextW(h, sb, 512);
                list.Add(h.ToInt64() + "|" + sb.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

$toolsNames = @("Tools", "Herramientas")
$tagNames = @("Tag assistant", "Asistente de etiquetas")
$analyzeNames = @("Analyze library", "Analizar biblioteca")
$applyNames = @("Apply selected", ("Aplicar selecci" + [char]0x00F3 + "n"))

function Find-ByNameOrId($scope, [string[]]$names, $controlType) {
    $conditions = New-Object System.Collections.ArrayList
    foreach ($name in $names) {
        [void]$conditions.Add((New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)))
        [void]$conditions.Add((New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $name)))
    }
    if ($conditions.Count -eq 0) { return $null }
    $condition = if ($conditions.Count -eq 1) { $conditions[0] } else {
        New-Object System.Windows.Automation.OrCondition([System.Windows.Automation.Condition[]]$conditions.ToArray())
    }
    $element = $scope.FindFirst($TS::Descendants, $condition)
    if ($null -eq $element -and $controlType) {
        $typeCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
        $combined = New-Object System.Windows.Automation.AndCondition($condition, $typeCondition)
        $element = $scope.FindFirst($TS::Descendants, $combined)
    }
    return $element
}

function Invoke-Element($element) {
    if ($null -eq $element) { return $false }
    $candidate = $element
    for ($level = 0; $level -lt 6 -and $null -ne $candidate; $level++) {
        $pattern = $null
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
            return $true
        }
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
            $pattern.Select()
            return $true
        }
        $candidate = $walker.GetParent($candidate)
    }
    return $false
}

function Click-ByNames($scope, [string[]]$names, $fallbackType) {
    $element = Find-ByNameOrId $scope $names $fallbackType
    if ($null -eq $element) { return $false }
    return (Invoke-Element $element)
}

function Get-VisibleWindows([int]$ProcessId) {
    return @([Win]::Visible([uint32]$ProcessId))
}

function Get-WindowElement([int64]$Handle) {
    return $AE::FromHandle([IntPtr]$Handle)
}

function Get-Controls($element) {
    $list = New-Object System.Collections.ArrayList
    $controls = $element.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($control in $controls) {
        $name = [string]$control.Current.Name
        if ([string]::IsNullOrWhiteSpace($name)) { continue }
        $type = [string]$control.Current.ControlType.ProgrammaticName -replace '^ControlType\.', ''
        $entry = $type + "|" + $name
        if (-not $list.Contains($entry)) { [void]$list.Add($entry) }
    }
    return @($list)
}

function Find-WindowWithBoth([int]$ProcessId, [int64]$MainHandle) {
    foreach ($entry in Get-VisibleWindows $ProcessId) {
        $parts = $entry.Split("|")
        $handle = [int64]$parts[0]
        if ($handle -eq $MainHandle) { continue }
        $element = Get-WindowElement $handle
        $controls = Get-Controls $element
        $hasAnalyze = $false
        $hasApply = $false
        foreach ($c in $controls) {
            $name = ($c -split '\|', 2)[1]
            if ($analyzeNames -contains $name) { $hasAnalyze = $true }
            if ($applyNames -contains $name) { $hasApply = $true }
        }
        if ($hasAnalyze -and $hasApply) {
            return [pscustomobject]@{
                handle = $handle; title = $parts[1]; element = $element
                controls = $controls; analyze = $hasAnalyze; apply = $hasApply
            }
        }
    }
    return $null
}

$process = $null
$main = $null
$mainHandle = 0
$failed = $false

try {
    $startArgs = @{ FilePath = $Exe; PassThru = $true }
    if ($AppArgs -and $AppArgs.Count -gt 0) { $startArgs.ArgumentList = $AppArgs }
    $process = Start-Process @startArgs
    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline -and $process.MainWindowHandle -eq 0) {
        Start-Sleep -Milliseconds 500
        $process.Refresh()
        if ($process.HasExited) { break }
    }
    if ($process.HasExited) {
        Write-Output ("VERDICT: FAIL  the app exited before its window appeared, exit=" + $process.ExitCode)
        exit 1
    }
    if ($process.MainWindowHandle -eq 0) {
        Write-Output "VERDICT: FAIL  no main window in 90 s"
        exit 1
    }

    $mainHandle = [int64]$process.MainWindowHandle
    $main = $AE::FromHandle([IntPtr]$mainHandle)
    Write-Output ("exe: " + $Exe)
    Write-Output ("args: " + ($AppArgs -join " "))
    Write-Output ("main: " + $main.Current.Name)

    $buttons = @()
    foreach ($b in $main.FindAll($TS::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)))) {
        if ($b.Current.Name) { $buttons += $b.Current.Name }
    }
    Write-Output ("main buttons: " + ($buttons -join ", "))

    $toolsClicked = Click-ByNames $main $toolsNames $CT::MenuItem
    Write-Output ("tools clicked: " + $toolsClicked)
    if (-not $toolsClicked) {
        Write-Output "VERDICT: FAIL  Tools / Herramientas was not found in the main window"
        exit 1
    }

    $secondWindow = $null
    $deadline = (Get-Date).AddSeconds(25)
    while (-not $secondWindow -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        foreach ($entry in Get-VisibleWindows $process.Id) {
            $handle = [int64]$entry.Split("|")[0]
            if ($handle -ne $mainHandle) {
                $secondWindow = [pscustomobject]@{ handle = $handle; title = $entry.Split("|", 2)[1] }
                break
            }
        }
    }

    if ($null -eq $secondWindow) {
        Write-Output "VERDICT: FAIL  NO SECOND WINDOW after clicking Tools"
        exit 1
    }
    Write-Output ("second window: true (" + $secondWindow.title + ")")
    $toolsElement = Get-WindowElement $secondWindow.handle

    $tagClicked = Click-ByNames $toolsElement $tagNames $CT::MenuItem
    Write-Output ("tag assistant clicked: " + $tagClicked)

    $target = $null
    $deadline = (Get-Date).AddSeconds(25)
    while (-not $target -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $target = Find-WindowWithBoth $process.Id $mainHandle
    }

    if ($null -eq $target) {
        $windows = Get-VisibleWindows $process.Id
        Write-Output ("windows now: " + (($windows | ForEach-Object { $_.Split("|", 2)[1] }) -join " | "))
        foreach ($entry in $windows) {
            $parts = $entry.Split("|")
            if ([int64]$parts[0] -eq $mainHandle) { continue }
            $element = Get-WindowElement ([int64]$parts[0])
            Write-Output ("window " + $parts[1] + " controls: " + ((Get-Controls $element) -join "; "))
        }
        Write-Output "VERDICT: FAIL  no second window shows Analyze library and Apply selected"
        exit 1
    }

    Write-Output ("tag assistant window: " + $target.title)
    Write-Output ("controls: " + ($target.controls -join "; "))
    Write-Output ("Analyze library: " + $target.analyze)
    Write-Output ("Apply selected: " + $target.apply)

    $alive = -not $process.HasExited
    Write-Output ("app alive: " + $alive)
    if (-not $alive) {
        Write-Output "VERDICT: FAIL  the app exited"
        exit 1
    }

    Write-Output "VERDICT: PASS  Tag assistant window open with Analyze library and Apply selected"
    $failed = $false
}
catch {
    Write-Output ("VERDICT: FAIL  " + $_.Exception.Message)
    $failed = $true
}
finally {
    try {
        if ($null -ne $process -and -not $process.HasExited) {
            # Close the owned windows from the process tree: the dialog is modal, so a
            # polite Close on the main window alone can wait forever.
            $all = @([Win]::Visible([uint32]$process.Id))
            foreach ($entry in $all) {
                try {
                    $element = $AE::FromHandle([IntPtr][int64]$entry.Split("|")[0])
                    $pattern = $null
                    if ($element.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$pattern)) {
                        $pattern.Close()
                    }
                }
                catch { }
            }
            Start-Sleep -Seconds 2
            if (-not $process.HasExited) {
                Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            }
        }
    }
    catch { }
}

if ($failed) { exit 1 }
exit 0
