#requires -Version 5.1
<#
    Live probe for the beta baseline. It is NOT a gate.

    Runs the same 16 rows against the real providers (no cassette) and writes
    reports\beta\live-<stamp>.json with the raw report plus a comparison against
    tools\fixtures\known-misses.json. Use it to decide when to record a new
    cassette and empty the ledger:

      * 0087 back to edition and 16/16 -> record a new cassette, empty the ledger,
        the gates go back to demanding 12/16.
      * still 11/16 with the same miss -> nothing to do.

    It never approves or blocks a release: it prints "SONDA LIVE (no aprueba ni
    bloquea)" and exits 0 when it produced a report, 1 when it could not.
#>
param(
    [string]$Exe = "",
    [string]$Fixture = "",
    [string]$Ledger = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\beta"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

. (Join-Path $PSScriptRoot "known-misses.ps1")

if ([string]::IsNullOrWhiteSpace($Fixture)) {
    $Fixture = Join-Path $root "tools\fixtures\a6_online_16.json"
}
if ([string]::IsNullOrWhiteSpace($Ledger)) {
    $Ledger = Join-Path $root "tools\fixtures\known-misses.json"
}
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}

if (-not (Test-Path -LiteralPath $Exe)) { Write-Host ("no executable: " + $Exe); exit 1 }
if (-not (Test-Path -LiteralPath $Fixture)) { Write-Host ("no fixture: " + $Fixture); exit 1 }

$raw = Join-Path $out ("live-" + $stamp + "-raw.json")
$summaryPath = Join-Path $out ("live-" + $stamp + ".json")

# The probe must not read a cassette: a recorded answer would hide the drift.
$previousDir = $env:WMPDARK_CASSETTE_DIR
$previousRecord = $env:WMPDARK_CASSETTE_RECORD
Remove-Item Env:\WMPDARK_CASSETTE_DIR -ErrorAction SilentlyContinue
Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue

try {
    Write-Host "== sonda live: 16 filas contra los proveedores reales =="
    $run = Start-Process -FilePath $Exe -ArgumentList @(
        "--resolvertest", $raw,
        "--fixture", $Fixture
    ) -PassThru

    if (-not $run.WaitForExit(2400000)) {
        $run.Kill()
        Write-Host "the live probe did not finish within 2400 s"
        exit 1
    }
}
finally {
    if ($null -eq $previousDir) { Remove-Item Env:\WMPDARK_CASSETTE_DIR -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_CASSETTE_DIR = $previousDir }

    if ($null -eq $previousRecord) { Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_CASSETTE_RECORD = $previousRecord }
}

if (-not (Test-Path -LiteralPath $raw)) {
    Write-Host ("the live probe produced no report (exit " + $run.ExitCode + ")")
    exit 1
}

$report = Get-Content -LiteralPath $raw -Raw | ConvertFrom-Json
$state = Get-KnownMissState -Report $report -LedgerPath $Ledger -Cassette ""

$lines = New-Object System.Collections.ArrayList
[void]$lines.Add("SONDA LIVE (no aprueba ni bloquea)")
[void]$lines.Add($state.Line)
if ($state.State -eq "reference") {
    [void]$lines.Add("16/16 en la referencia: 0087 volvio a edicion. Graba un cassette nuevo, vacia el ledger y el gate vuelve a exigir 12/16.")
}
elseif ($state.State -eq "known") {
    [void]$lines.Add("Mismo fallo conocido (" + ($state.Known -join ", ") + "). No hay nada que re-grabar.")
}
else {
    [void]$lines.Add("La sonda no coincide con el ledger: " + ($state.Reasons -join "; "))
    [void]$lines.Add("Revisa el informe antes de re-grabar el cassette.")
}

foreach ($line in $lines) { Write-Host $line }

$record = [pscustomobject]@{
    kind      = "beta-live-probe"
    stamp     = $stamp
    mode      = "live"
    blocking  = $false
    exe_exit  = $run.ExitCode
    reference = $(if ($state.Ledger) { $state.Ledger.reference } else { $null })
    achieved  = [pscustomobject]@{
        edition        = $state.Edition
        recording_only = $state.RecordingOnly
        nothing        = $state.Nothing
    }
    known_misses = @($state.Known)
    new_misses   = @($state.New)
    state        = $state.State
    line         = $state.Line
    reasons      = @($state.Reasons)
    raw          = $raw
}
$record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $summaryPath -Encoding UTF8

Write-Host ("json: " + $summaryPath)
Write-Host ("raw:  " + $raw)
exit 0
