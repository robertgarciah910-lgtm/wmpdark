#requires -Version 5.1
<#
    Fullscreen verification gate (user report from beta.13).

      * build.cmd is green (Release, x64)
      * WmpDark.exe --fullscreentest <report> runs against an empty scratch profile
        (WMPDARK_PROFILE) and exits 0:
          - F11 enters fullscreen even when the library search box owns the focus
          - the title, toolbar, transport and status rows and the playlist column
            collapse to 0, so the library fills the monitor with no black bands and
            no 332 px empty column
          - the window covers the whole monitor and the exit affordance stays visible
            on top with the keyboard focus on a visible control
          - Esc leaves fullscreen first, even inside an album drill-down, without
            navigating back; the next Esc goes back
          - the transport button enters fullscreen; F11 and the on-screen exit button
            leave it and restore the normal window layout
          - a PNG of the fullscreen window is written next to the report
      * the owner's profile (library.json, settings.json) keeps its hash
      * prints VERDICT: PASS or FAIL and stores the report under reports\fullscreen
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\fullscreen"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $out ("fullscreen-" + $stamp + ".txt")

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

Write-Host "== build =="
Push-Location $root
try {
    & .\build.cmd
} finally {
    Pop-Location
}
if ($LASTEXITCODE -ne 0) { Fail "build.cmd exited $LASTEXITCODE" }
Write-Host "[OK]   build.cmd exited 0"

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" }

$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
function Get-ProfilePrint([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    return ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}
$libBefore = Get-ProfilePrint (Join-Path $owner "library.json")
$setBefore = Get-ProfilePrint (Join-Path $owner "settings.json")

$scratch = Join-Path $env:TEMP ("wmpdark-fullscreen-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$previousProfile = $env:WMPDARK_PROFILE
$env:WMPDARK_PROFILE = $scratch
try {
    $run = Start-Process -FilePath $Exe -ArgumentList @("--fullscreentest", $report) -Wait -PassThru
    $code = $run.ExitCode
} finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }
}
Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue

if (-not (Test-Path -LiteralPath $report)) {
    Fail ("--fullscreentest produced no report (exit " + $code + ")")
}

$text = Get-Content -LiteralPath $report -Raw
Write-Host $text.TrimEnd()

$failed = @($text -split "`r?`n" | Where-Object { $_ -match "=FAILED" })
$shot = [System.IO.Path]::ChangeExtension($report, ".png")
if (-not (Test-Path -LiteralPath $shot)) { $failed += "missing screenshot: $shot" }

$libAfter = Get-ProfilePrint (Join-Path $owner "library.json")
$setAfter = Get-ProfilePrint (Join-Path $owner "settings.json")
if ($libBefore -ne $libAfter -or $setBefore -ne $setAfter) {
    $failed += ("owner profile changed (library kept=" + ($libBefore -eq $libAfter) + " settings kept=" + ($setBefore -eq $setAfter) + ")")
}

if ($code -ne 0 -or $text -notmatch "fullscreen=PASS" -or $failed.Count -gt 0) {
    Fail ("the fullscreen check reported exit " + $code + ", " + $failed.Count + " failed line(s): " + ($failed -join "; "))
}

Set-Content -Path (Join-Path $out "LAST.txt") -Value ("VERDICT: PASS  report=" + $report) -Encoding UTF8
Write-Host ("VERDICT: PASS  report=" + $report + "  shot=" + $shot)
exit 0
