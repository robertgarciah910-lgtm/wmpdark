param(
    [string]$Exe = "",
    [int]$TimeoutSeconds = 900
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not $Exe) { $Exe = Join-Path $env:LOCALAPPDATA "Temp\wmpdark-ui-verify\WmpDark.exe" }

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class WinReel
{
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int max);

    public static List<string> Visible(uint target)
    {
        var list = new List<string>();
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == target && IsWindowVisible(h))
            {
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
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

function Log($message) { Write-Output ((Get-Date).ToString("HH:mm:ss") + "  " + $message) }

function Find-Named($scope, $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Find-Id($scope, $id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Wait-Id($scope, $id, $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $found = Find-Id $scope $id
        if ($null -ne $found) { return $found }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Invoke-Element($element, $label) {
    if ($null -eq $element) { Log ("MISSING: " + $label); return $false }
    $candidate = $element
    for ($level = 0; $level -lt 6 -and $null -ne $candidate; $level++) {
        $pattern = $null
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            try {
                $pattern.Invoke()
                Log ("clicked: " + $label)
                return $true
            } catch {
                Log ("click failed: " + $label + " - " + $_.Exception.Message)
                return $false
            }
        }
        $candidate = $walker.GetParent($candidate)
    }
    Log ("NOT INVOKABLE: " + $label)
    return $false
}

function Get-WindowForTitle($procId, $prefix) {
    foreach ($h in [WinReel]::Visible([uint32]$procId)) {
        $parts = $h.Split("|")
        if ($parts[1] -like ($prefix + "*")) { return [int64]$parts[0] }
    }
    return $null
}

function Wait-WindowForTitle($procId, $prefix, $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $handle = Get-WindowForTitle $procId $prefix
        if ($null -ne $handle) { return $handle }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Close-Window($element) {
    $pattern = $null
    if ($null -ne $element -and $element.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$pattern)) { $pattern.Close() }
}

$proc = Start-Process -FilePath $Exe -ArgumentList "--lang","en" -PassThru
Log ("pid=" + $proc.Id)
Start-Sleep -Seconds 12

$mainHandle = Wait-WindowForTitle $proc.Id "Media Player" 30
if ($null -eq $mainHandle) { Log "ABORT: no main window"; exit 1 }
$main = $AE::FromHandle([IntPtr]$mainHandle)
Log ("main: " + $main.Current.Name)

# The player opens on Now Playing; the reel button lives in the library sidebar.
$libraryButton = Find-Id $main "LibraryBtn"
Invoke-Element $libraryButton "Library" | Out-Null
Start-Sleep -Seconds 2

$share = Wait-Id $main "ShareReelBtn" 20
if ($null -eq $share) { Log "ABORT: ShareReelBtn not found"; Close-Window $main; exit 1 }
$label = Find-Id $main "ShareReelLabel"
$status = Find-Id $main "StatusText"

Log ("before: label='" + $(if ($label) { $label.Current.Name } else { "?" }) + "' enabled=" + $share.Current.IsEnabled)
Invoke-Element $share "Share reel" | Out-Null

$dialogHandle = Wait-WindowForTitle $proc.Id "Share a reel" 20
if ($null -eq $dialogHandle) {
    Log "ABORT: the reel dialog did not open"
    Close-Window $main
    exit 1
}
$dialog = $AE::FromHandle([IntPtr]$dialogHandle)
Log ("dialog: " + $dialog.Current.Name)

Invoke-Element (Find-Named $dialog "Albums") "Albums" | Out-Null
Start-Sleep -Milliseconds 300
Invoke-Element (Find-Named $dialog "30 s") "30 s" | Out-Null
Start-Sleep -Milliseconds 400
Invoke-Element (Find-Named $dialog "Create reel") "Create reel" | Out-Null
Start-Sleep -Seconds 4

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$lastBusy = ""
$sawBusy = $false

while ((Get-Date) -lt $deadline) {
    # The panel only enters the tree once it is shown, so look it up every pass.
    $busyText = Find-Id $main "ReelBusyText"
    $busy = ""
    if ($null -ne $busyText) { $busy = $busyText.Current.Name }

    $enabled = $share.Current.IsEnabled
    $busyAgain = Find-Id $main "ReelBusyText"
    if ($null -ne $busyAgain) { $busy = $busyAgain.Current.Name }

    if ($busy -ne $lastBusy) {
        Log ("busy='" + $busy + "' label='" + $(if ($label) { $label.Current.Name } else { "?" }) + "' enabled=" + $enabled)
        $lastBusy = $busy
        if ($busy -match "^\d+:\d\d") { $sawBusy = $true }
    }
    if (-not $enabled) { $sawBusy = $true }
    else { break }
    Start-Sleep -Seconds 5
}

Log ("after: label='" + $(if ($label) { $label.Current.Name } else { "?" }) + "' enabled=" + $share.Current.IsEnabled + " busy='" + $lastBusy + "'")
if ($null -ne $status) { Log ("status: " + $status.Current.Name) }
Log ("saw recording state: " + $sawBusy)

# The button must work again afterwards.
Invoke-Element $share "Share reel (second time)" | Out-Null
$again = Wait-WindowForTitle $proc.Id "Share a reel" 15
Log ("second click opened the dialog: " + ($null -ne $again))
if ($null -ne $again) {
    $dialog2 = $AE::FromHandle([IntPtr]$again)
    Invoke-Element (Find-Named $dialog2 "Cancel") "Cancel" | Out-Null
    Start-Sleep -Seconds 1
}

Close-Window $main
Start-Sleep -Seconds 3
if ($proc.HasExited) { Log "app closed" } else { Log "app still running" }
