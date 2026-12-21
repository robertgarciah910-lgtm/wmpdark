#requires -Version 5.1
<#
    Library column resize gate (user report: column widths could not be changed).

      * build.cmd is green (Release, x64)
      * WmpDark.exe --library-ui <report> --roots <fixture> runs against a scratch profile
        (WMPDARK_PROFILE) with a two-track WAV folder and exits 0:
          - every column header carries a drag grip (one per sortable header)
          - dragging the grip of Title widens it, narrows it, and stops at its floor
          - the header and the realized row change width together
          - an optional column (Length) resizes the same way
          - a PNG of the widened table is written next to the report
          - the diagnostic restores the default widths before it exits
      * the owner's profile (library.json, settings.json) keeps its hash
      * prints VERDICT: PASS or FAIL and stores the report under reports\columns
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\columns"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $out ("columns-" + $stamp + ".txt")

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

# A one-second 16-bit PCM WAV, written here so the gate needs no media fixture on disk.
function Write-Wav([string]$Path, [double]$Frequency) {
    $rate = 44100
    $count = $rate
    $data = New-Object byte[] ($count * 2)
    for ($i = 0; $i -lt $count; $i++) {
        $value = [int16](11000 * [Math]::Sin(2 * [Math]::PI * $Frequency * $i / $rate))
        $data[$i * 2] = [byte]($value -band 0xFF)
        $data[$i * 2 + 1] = [byte](($value -shr 8) -band 0xFF)
    }

    $ascii = [System.Text.Encoding]::ASCII
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write($ascii.GetBytes("RIFF"))
        $bw.Write([uint32](36 + $data.Length))
        $bw.Write($ascii.GetBytes("WAVE"))
        $bw.Write($ascii.GetBytes("fmt "))
        $bw.Write([uint32]16)
        $bw.Write([uint16]1)
        $bw.Write([uint16]1)
        $bw.Write([uint32]$rate)
        $bw.Write([uint32]($rate * 2))
        $bw.Write([uint16]2)
        $bw.Write([uint16]16)
        $bw.Write($ascii.GetBytes("data"))
        $bw.Write([uint32]$data.Length)
        $bw.Write($data)
        $bw.Flush()
    }
    finally {
        $bw.Dispose()
        $fs.Dispose()
    }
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

$work = Join-Path $env:TEMP ("wmpdark-columns-" + [guid]::NewGuid().ToString("N"))
$scratch = Join-Path $work "profile"
$media = Join-Path $work "media"
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
New-Item -ItemType Directory -Force -Path $media | Out-Null
Write-Wav (Join-Path $media "pista-a.wav") 440
Write-Wav (Join-Path $media "pista-b.wav") 660

$previousProfile = $env:WMPDARK_PROFILE
$env:WMPDARK_PROFILE = $scratch
try {
    $run = Start-Process -FilePath $Exe -ArgumentList @("--library-ui", $report, "--roots", $media) -Wait -PassThru
    $code = $run.ExitCode
} finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path -LiteralPath $report)) {
    Fail ("--library-ui produced no report (exit " + $code + ")")
}

$text = Get-Content -LiteralPath $report -Raw
$resizeLine = @($text -split "`r?`n" | Where-Object { $_ -match "^columnResize=" })
$resizeLine | ForEach-Object { Write-Host $_ }

$shot = [System.IO.Path]::ChangeExtension($report, ".resized.png")
$problems = @()
if ($code -ne 0) { $problems += ("app exit " + $code) }
if ($resizeLine.Count -ne 1) { $problems += ("columnResize lines: " + $resizeLine.Count) }
elseif ($resizeLine[0] -notmatch "^columnResize=PASS") { $problems += "columnResize did not pass" }
if ($text -notmatch "columnResize=PASS\s+grips=(\d+)/(\d+)") {
    $problems += "grips count missing"
}
elseif ($Matches[1] -ne $Matches[2] -or [int]$Matches[1] -lt 2) {
    $problems += ("grips " + $Matches[1] + "/" + $Matches[2])
}
if (-not (Test-Path -LiteralPath $shot)) { $problems += ("missing screenshot: " + $shot) }
if (-not (Test-Path -LiteralPath ([System.IO.Path]::ChangeExtension($report, ".album.png")))) { $problems += "missing album screenshot" }

$libAfter = Get-ProfilePrint (Join-Path $owner "library.json")
$setAfter = Get-ProfilePrint (Join-Path $owner "settings.json")
if ($libBefore -ne $libAfter -or $setBefore -ne $setAfter) {
    $problems += ("owner profile changed (library kept=" + ($libBefore -eq $libAfter) + " settings kept=" + ($setBefore -eq $setAfter) + ")")
}

if ($problems.Count -gt 0) {
    Fail ($problems -join "; ")
}

Set-Content -Path (Join-Path $out "LAST.txt") -Value ("VERDICT: PASS  report=" + $report) -Encoding UTF8
Write-Host ("VERDICT: PASS  report=" + $report + "  shot=" + $shot)
exit 0
