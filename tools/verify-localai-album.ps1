param(
    [string]$Album = "",
    [string]$Exe = "C:\Users\adminstrators1\.config\freebuff-desktop\local-projects\ea8c36bc-3c1c-4546-8cda-2ca661042f72\src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe",
    [int]$InferenceTimeoutSeconds = 600
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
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

function Find-Named($scope, $name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Find-Id($scope, $id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    return $scope.FindFirst($TS::Descendants, $cond)
}

function Invoke-Element($element, $label) {
    if ($null -eq $element) { Write-Output ("MISSING: " + $label); return $false }
    $candidate = $element
    for ($level = 0; $level -lt 6 -and $null -ne $candidate; $level++) {
        $pattern = $null
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
            Write-Output ("clicked: " + $label)
            return $true
        }
        if ($candidate.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
            try {
                $pattern.Select()
                Write-Output ("selected: " + $label)
                return $true
            } catch {
                Write-Output ("select failed: " + $_.Exception.Message)
                return $false
            }
        }
        $candidate = $walker.GetParent($candidate)
    }
    Write-Output ("NOT INVOKABLE: " + $label)
    return $false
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

# Built from a char code so the file stays pure ASCII (Windows PowerShell reads it as ANSI).
if (-not $Album) { $Album = "Regoc" + [char]0x00ED + "jate" }

# Other instances are left alone: this test only drives the process it starts (pid-filtered).
$existing = Get-Process -Name "WmpDark" -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    Write-Output ("other WmpDark instance(s) left untouched: " + (($existing | ForEach-Object { $_.Id }) -join ","))
}

$proc = Start-Process -FilePath $Exe -ArgumentList "--lang","en" -PassThru
Write-Output ("pid=" + $proc.Id)
Start-Sleep -Seconds 12

$mainHandle = Get-WindowForTitle $proc.Id "Media Player" $null
if ($null -eq $mainHandle) { $mainHandle = [int64]([Win]::Visible([uint32]$proc.Id)[0].Split("|")[0]) }
$main = $AE::FromHandle([IntPtr]$mainHandle)
Write-Output ("main: " + $main.Current.Name)

$toolsButton = Find-Named $main "Tools"
if ($null -eq $toolsButton) { $toolsButton = Find-Named $main "Herramientas" }
Invoke-Element $toolsButton "Tools" | Out-Null

$toolsHandle = Wait-WindowForTitle $proc.Id "Tools" $mainHandle 30
if ($null -eq $toolsHandle) { Write-Output "ABORT: no Tools window"; Close-Window $main; exit 1 }
$tools = $AE::FromHandle([IntPtr]$toolsHandle)

$nav = Find-Id $tools "ToolNav"
$navItems = $nav.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))
Write-Output ("nav items realised: " + $navItems.Count)
$navTarget = $null
foreach ($item in $navItems) { if ($item.Current.Name -eq "Tag assistant") { $navTarget = $item; break } }
if ($null -eq $navTarget -and $navItems.Count -gt 10) { $navTarget = $navItems[10] }
if ($null -ne $navTarget) { Write-Output ("nav target: " + $navTarget.Current.Name) }
Invoke-Element $navTarget "Tag assistant" | Out-Null

$aiOpen = Wait-Id $tools "TagAssistAiBtn" 30
if ($null -eq $aiOpen) {
    $buttons = $tools.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    $names = @()
    foreach ($b in $buttons) { if ($b.Current.Name) { $names += $b.Current.Name } }
    Write-Output ("tools buttons: " + ($names -join " | "))
    Write-Output "ABORT: AI button not found"
    Close-Window $tools; Close-Window $main
    exit 1
}
Invoke-Element $aiOpen "Take an album to your AI" | Out-Null

$aiHandle = Wait-WindowForTitle $proc.Id "Take this album" $null 20
if ($null -eq $aiHandle) { Write-Output "ABORT: no AI window"; Close-Window $tools; Close-Window $main; exit 1 }
$ai = $AE::FromHandle([IntPtr]$aiHandle)
Write-Output ("ai window: " + $ai.Current.Name)

$list = Find-Id $ai "AlbumList"
if ($null -eq $list) { Write-Output "ABORT: no AlbumList"; Close-Window $ai; Close-Window $tools; Close-Window $main; exit 1 }

$realised = $list.FindAll($TS::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)))
Write-Output ("list items in tree: " + $realised.Count)
foreach ($item in $realised) {
    if ($item.Current.Name) { Write-Output ("  item: " + $item.Current.Name) }
}

# Virtualised rows are not in the tree, so ask the provider for the container by name.
$containers = $null
$target = $null
if ($list.TryGetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern, [ref]$containers)) {
    try {
        $target = $containers.FindItemByProperty($null, $AE::NameProperty, $Album)
    } catch {
        Write-Output ("lookup by name failed: " + $_.Exception.Message)
    }
    if ($null -eq $target) { Write-Output "lookup by name: not found (title not exposed?)" }
    else { Write-Output ("lookup by name: " + $target.Current.Name + " offscreen=" + $target.Current.IsOffscreen) }

    # A virtualised row must be realised before SelectionItemPattern can act on it.
    if ($null -ne $target) {
        $virtual = $null
        if ($target.TryGetCurrentPattern([System.Windows.Automation.VirtualizedItemPattern]::Pattern, [ref]$virtual)) {
            try {
                $virtual.Realize()
                Write-Output "virtualized: realized"
                Start-Sleep -Milliseconds 900
                $target = $containers.FindItemByProperty($null, $AE::NameProperty, $Album)
                if ($null -ne $target) { Write-Output ("after realize: " + $target.Current.Name + " offscreen=" + $target.Current.IsOffscreen) }
            } catch {
                Write-Output ("realize failed: " + $_.Exception.Message)
            }
        } else {
            Write-Output "virtualized: pattern not offered"
        }
    }
} else {
    Write-Output "ItemContainerPattern: not supported"
}

# Last resort: the rows already realised in the tree.
if ($null -eq $target) {
    foreach ($item in $realised) {
        $texts = $item.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
        foreach ($text in $texts) {
            if ($text.Current.Name -and $text.Current.Name.Contains($Album)) { $target = $item; break }
        }
        if ($null -ne $target) { break }
    }
}

if ($null -eq $target) { Write-Output "ABORT: album not found"; Close-Window $ai; Close-Window $tools; Close-Window $main; exit 1 }

Invoke-Element $target ("album " + $Album) | Out-Null
Start-Sleep -Seconds 2

$prompt = Find-Id $ai "PromptBox"
$promptPattern = $null
if ($null -ne $prompt -and $prompt.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$promptPattern)) {
    $text = $promptPattern.Current.Value
    Write-Output ("prompt chars: " + $text.Length)
    Write-Output "----- prompt head -----"
    Write-Output ($text.Substring(0, [Math]::Min(700, $text.Length)))
    Write-Output "----- prompt end -----"
}

$localButton = Find-Named $ai "Ask local AI"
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

# Close without applying: the album's files are untouched.
Close-Window $ai
Start-Sleep -Seconds 2
Close-Window $tools
Start-Sleep -Seconds 2
Close-Window $main
Start-Sleep -Seconds 3
if ($proc.HasExited) { Write-Output "app closed" } else { Write-Output "app still running" }
