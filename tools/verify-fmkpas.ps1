#requires -Version 5.1
<#
    FM KPAS in WmpDark verification gate.

      * build.cmd is green (Release, x64)
      * WmpDark.exe --fmtest runs the checks against a scratch profile and exits 0:
          - the FM button is in the main toolbar, visible, labelled "FM", and a click
            switches the native chain on and off without opening Settings or Tools
          - the C# FM KPAS port matches the JS reference fixture (Signal 30, Emphasis 75,
            Stereo, Mix 100) within 0.0002 full scale, is stable across block splits,
            is deterministic, and Signal 40 differs from the Signal 30 reference
          - the comparator rejects a perturbed reference (negative check)
          - both native playback chains carry the FM stage, and bypass stays off
      * prints VERDICT: PASS or FAIL and writes the report under reports\fmkpas
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\fmkpas"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $out ("fmtest-" + $stamp + ".txt")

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

$fixtureDir = Join-Path $root "tools\fixtures\fmkpas"
$input = Join-Path $fixtureDir "fm-input-44k.wav"
$reference = Join-Path $fixtureDir "fm-ref-30-44k.wav"
foreach ($file in @($input, $reference)) {
    if (-not (Test-Path -LiteralPath $file)) { Fail ("fixture missing: " + $file) }
}

$scratch = Join-Path $env:TEMP ("wmpdark-fmkpas-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$previousProfile = $env:WMPDARK_PROFILE
$env:WMPDARK_PROFILE = $scratch
try {
    $run = Start-Process -FilePath $Exe -ArgumentList @("--fmtest", $report, "--fm-in", $input, "--fm-ref", $reference) -Wait -PassThru
    $code = $run.ExitCode
} finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }
}

if (-not (Test-Path -LiteralPath $report)) {
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
    Fail ("--fmtest produced no report (exit " + $code + ")")
}

$text = Get-Content -LiteralPath $report -Raw
Write-Host $text.TrimEnd()

$failed = @($text -split "`r?`n" | Where-Object { $_ -match "=FAILED" })
if ($code -ne 0 -or $text -notmatch "fmkpas=PASS" -or $failed.Count -gt 0) {
    $transport = Join-Path $scratch "transport.log"
    if (Test-Path -LiteralPath $transport) {
        Copy-Item -LiteralPath $transport -Destination ($report -replace "\.txt$", ".transport.log") -Force
    }
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
    Fail ("the FM KPAS check reported exit " + $code + ", " + $failed.Count + " failed line(s)")
}

$transport = Join-Path $scratch "transport.log"
if (Test-Path -LiteralPath $transport) {
    Copy-Item -LiteralPath $transport -Destination ($report -replace "\.txt$", ".transport.log") -Force
}
Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue

Set-Content -Path (Join-Path $out "LAST.txt") -Value ("VERDICT: PASS  report=" + $report) -Encoding UTF8
Write-Host ("VERDICT: PASS  report=" + $report)
exit 0
