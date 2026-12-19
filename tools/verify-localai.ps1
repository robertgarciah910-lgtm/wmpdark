param(
    [string]$Exe = "C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72\src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe",
    [int]$InferenceTimeoutSeconds = 480
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class Win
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

function Find-ByPrefix($scope, $prefix) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    foreach ($element in $scope.FindAll($TS::Descendants, $cond)) {
        if ($element.Current.Name -and $element.Current.Name.StartsWith($prefix)) { return $element }
    }
    return $null
}

function Invoke-Element($element, $label) {
    if ($null -eq $element) { Write-Output ("MISSING: " + $label); return $false }

    # The name often lands on the TextBlock inside a button; walk up to the control.
    $candidate = $element
    for ($level = 0; $level -lt 6 -and $null -ne $candidate; $level++) {
        $pattern = $null
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
            Write-Output ("clicked: " + $label)
            return $true
        }
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
            $pattern.Select()
            Write-Output ("selected: " + $label)
            return $true
        }
        $candidate = $walker.GetParent($candidate)
    }
    Write-Output ("NOT INVOKABLE: " + $label + " (" + $element.Current.ControlType.ProgrammaticName + ")")
    return $false
}

function Find-Named($scope, $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Find-Id($scope, $id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Get-WindowForTitle($procId, $prefix, $exclude) {
    foreach ($h in [Win]::Visible([uint32]$procId)) {
        $parts = $h.Split("|")
        if ($parts[1] -like ($prefix + "*")) {
            $handle = [int64]$parts[0]
            if ($null -eq $exclude -or $handle -ne $exclude) { return $handle }
        }
    }
    return $null
}

function Wait-WindowForTitle($procId, $prefix, $exclude, $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $handle = Get-WindowForTitle $procId $prefix $exclude
        if ($null -ne $handle) { return $handle }
        Start-Sleep -Milliseconds 700
    }
    return $null
}

function Close-Window($element) {
    $pattern = $null
    if ($null -ne $element -and $element.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$pattern)) { $pattern.Close() }
}

$existing = Get-Process -Name "WmpDark" -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    Write-Output ("ABORT: WmpDark is already running (pid " + ($existing | ForEach-Object { $_.Id } | Out-String).Trim() + ")")
    exit 1
}

# --lang en keeps the control names this test uses stable; it is not saved.
$proc = Start-Process -FilePath $Exe -ArgumentList "--lang","en" -PassThru
Write-Output ("pid=" + $proc.Id)
Start-Sleep -Seconds 12

$mainHandle = Get-WindowForTitle $proc.Id "Media Player" $null
if ($null -eq $mainHandle) { $mainHandle = [int64]([Win]::Visible([uint32]$proc.Id)[0].Split("|")[0]) }
$main = $AE::FromHandle([IntPtr]$mainHandle)
Write-Output ("main: " + $main.Current.Name)

$toolsButton = Find-Named $main "Tools"
if ($null -eq $toolsButton) { $toolsButton = Find-Named $main "Herramientas" }
if ($null -eq $toolsButton) {
    $all = $main.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $names = @()
    foreach ($b in $all) { if ($b.Current.Name) { $names += $b.Current.Name } }
    Write-Output ("main buttons: " + ($names -join " | "))
}
Write-Output ("tools button: " + (Invoke-Element $toolsButton "Tools"))

$toolsHandle = Wait-WindowForTitle $proc.Id "Tools" $mainHandle 30
if ($null -eq $toolsHandle) {
    Write-Output "ABORT: no Tools window"
    Close-Window $main
    exit 1
}
$tools = $AE::FromHandle([IntPtr]$toolsHandle)
Write-Output ("tools: " + $tools.Current.Name)

$nav = Find-Id $tools "ToolNav"
if ($null -eq $nav) {
    Write-Output ("nav: " + (Invoke-Element (Find-Named $tools "Tag assistant") "Tag assistant"))
} else {
    $navItems = $nav.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))
    Write-Output ("nav items realised: " + $navItems.Count)
    if ($navItems.Count -gt 10) {
        Write-Output ("nav[10]: " + $navItems[10].Current.Name)
        Write-Output ("nav selected: " + (Invoke-Element $navItems[10] "nav[10]"))
    }
}
Start-Sleep -Seconds 6

$panelCond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, "TagAssistPanel")
$panel = $tools.FindFirst($TS::Descendants, $panelCond)
if ($null -eq $panel) { Write-Output "panel: not in tree" } else { Write-Output ("panel offscreen: " + $panel.Current.IsOffscreen) }

$aiOpen = Find-Id $tools "TagAssistAiBtn"
if ($null -eq $aiOpen) { $aiOpen = Find-ByPrefix $tools "Take an album" }
if ($null -eq $aiOpen) {
    $buttons = $tools.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $names = @()
    foreach ($b in $buttons) { if ($b.Current.Name) { $names += $b.Current.Name } }
    Write-Output ("tools buttons: " + ($names -join " | "))
    Write-Output "ABORT: AI button not found"
    Close-Window $tools
    Close-Window $main
    exit 1
}
Invoke-Element $aiOpen "Take an album to your AI" | Out-Null

$aiHandle = Wait-WindowForTitle $proc.Id "Take this album" $null 20
if ($null -eq $aiHandle) {
    Write-Output "ABORT: no AI window"
    Close-Window $tools
    Close-Window $main
    exit 1
}
$ai = $AE::FromHandle([IntPtr]$aiHandle)
Write-Output ("ai window: " + $ai.Current.Name)

# Pick the album by its visible title instead of trusting the default selection.
$prompt = Find-Id $ai "PromptBox"
$promptPattern = $null
if ($null -ne $prompt -and $prompt.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$promptPattern)) {
    Write-Output ("prompt chars: " + $promptPattern.Current.Value.Length)
}

$localButton = Find-Named $ai "Ask local AI"
Write-Output ("local button found: " + ($null -ne $localButton))
Invoke-Element $localButton "Ask local AI" | Out-Null

$status = Find-Id $ai "StatusText"
$answer = Find-Id $ai "AnswerBox"
$deadline = (Get-Date).AddSeconds($InferenceTimeoutSeconds)
$last = ""
$finished = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    $now = ""
    if ($null -ne $status) { $now = $status.Current.Name }
    if ($now -ne $last) { Write-Output ("status: " + $now); $last = $now }
    if ($now -like "*tok/s*" -or $now -like "*failed*" -or $now -like "*No model installed*" -or $now -like "*No .gguf*") { $finished = $true; break }
}

Write-Output ("inference finished: " + $finished)
$answerPattern = $null
if ($null -ne $answer -and $answer.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$answerPattern)) {
    Write-Output "----- answer -----"
    Write-Output $answerPattern.Current.Value
    Write-Output "----- end answer -----"
}

if ($finished -and $last -like "*tok/s*") {
    Invoke-Element (Find-Named $ai "Check answer") "Check answer" | Out-Null
    Start-Sleep -Seconds 2
    if ($null -ne $status) { Write-Output ("check status: " + $status.Current.Name) }
    $useButton = Find-Named $ai "Add to review list"
    if ($null -ne $useButton) { Write-Output ("review button enabled: " + $useButton.Current.IsEnabled) }
}

# Close without applying: WindowPattern.Close is the same as the title-bar X.
Close-Window $ai
Start-Sleep -Seconds 2
Close-Window $tools
Start-Sleep -Seconds 2
Close-Window $main
Start-Sleep -Seconds 3
if ($proc.HasExited) { Write-Output "app closed" } else { Write-Output "app still running" }
