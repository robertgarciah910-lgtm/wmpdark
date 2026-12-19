#requires -Version 5.1
<#
    Library "now playing" mark verification gate.

      * build.cmd is green (Release, x64)
      * WmpDark.exe --nowplayingtest runs against an empty scratch profile
        (WMPDARK_PROFILE) and exits 0:
          - the library table on the left marks the track selected in the playlist
            pane on the right: accent-tinted band and accent frame across every
            column, accent semibold title, and only that row
          - the other rows stay plain
          - the mark moves when the selection in the right pane moves
          - the mark repaints with the palette (iTunes Light differs from the active one)
          - the album table, its group and its playlist keep one track order when a
            file has no track tag and the number lives in its file name
          - a PNG of the marked table is written next to the report
      * the owner's profile (library.json, settings.json) keeps its hash
      * prints VERDICT: PASS or FAIL and writes the report under reports\nowplaying
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\nowplaying"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $out ("nowplaying-" + $stamp + ".txt")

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

$scratch = Join-Path $env:TEMP ("wmpdark-nowplaying-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$previousProfile = $env:WMPDARK_PROFILE
$env:WMPDARK_PROFILE = $scratch
try {
    $run = Start-Process -FilePath $Exe -ArgumentList @("--nowplayingtest", $report) -Wait -PassThru
    $code = $run.ExitCode
} finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }
}
Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue

if (-not (Test-Path -LiteralPath $report)) {
    Fail ("--nowplayingtest produced no report (exit " + $code + ")")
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

if ($code -ne 0 -or $text -notmatch "nowplaying=PASS" -or $text -notmatch "albumOrder=PASS" -or $failed.Count -gt 0) {
    Fail ("the now-playing mark check reported exit " + $code + ", " + $failed.Count + " failed line(s): " + ($failed -join "; "))
}

Set-Content -Path (Join-Path $out "LAST.txt") -Value ("VERDICT: PASS  report=" + $report) -Encoding UTF8
Write-Host ("VERDICT: PASS  report=" + $report + "  shot=" + $shot)
exit 0
