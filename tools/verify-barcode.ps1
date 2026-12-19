#requires -Version 5.1
<#
    Bar code metadata search (the manual search a ripper offers, without a ripper).

      * digits kept, spaces and dashes dropped; a 12-digit UPC is also asked as 13
      * letters and the wrong length are refused before any request leaves
      * off mode sends nothing
      * MusicBrainz needs no token; Discogs is only asked when a token is saved
      * the recorded answer (tools\fixtures\barcode) is replayed: no packet leaves
      * the release comes back with its source page, label, facet and tracklist
      * library.json and settings.json are untouched

    The gate never runs live: MusicBrainz answers 503 while it is busy. -Live runs
    the same lookup against the real source for evidence, and is not part of the
    gate.

    Prints VERDICT: PASS or FAIL and writes reports\barcode\<stamp>.json.
#>
param(
    [string]$Exe = "",
    [switch]$Live,
    [string]$Barcode = "074643811217"
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}

$out = Join-Path $root "reports\barcode"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$report = Join-Path $out ("barcode-" + $stamp + ".json")
$log = Join-Path $out ("barcode-" + $stamp + ".log")

$script:total = 0
$script:passed = 0

function Check([string]$Name, [bool]$Pass, [string]$Detail) {
    $mark = if ($Pass) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $Name, $Detail)
    $script:total++
    if ($Pass) { $script:passed++ }
}

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

Write-Host "== bar code lookup =="

if (-not (Test-Path -LiteralPath $Exe)) {
    Fail ("the exe is missing: " + $Exe)
}

$cassette = Join-Path $root "tools\fixtures\barcode\cassette"
$fixture = Join-Path $root ("tools\fixtures\barcode\musicbrainz-barcode-" + $Barcode + ".json")

Check "the recorded answer is present" (Test-Path -LiteralPath $fixture) $fixture
Check "the cassette is present" (Test-Path -LiteralPath $cassette) $cassette

$bodies = @(Get-ChildItem -LiteralPath $cassette -Filter "*.body" -ErrorAction SilentlyContinue)
Check "the cassette holds both answers (search and tracklist)" ($bodies.Count -eq 2) ($bodies.Count.ToString() + " body file(s)")

$profile = Join-Path ([System.IO.Path]::GetTempPath()) ("wmpdark-barcode-" + $stamp)
New-Item -ItemType Directory -Force -Path $profile | Out-Null

$previousProfile = $env:WMPDARK_PROFILE
$previousDir = $env:WMPDARK_CASSETTE_DIR
$previousRecord = $env:WMPDARK_CASSETTE_RECORD

$env:WMPDARK_PROFILE = $profile
if ($Live) {
    Remove-Item Env:\WMPDARK_CASSETTE_DIR -ErrorAction SilentlyContinue
}
else {
    $env:WMPDARK_CASSETTE_DIR = $cassette
}

Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue

$lines = @()
$code = 1
try {
    $lines = @(& $Exe --barcodetest $report "--fixture" $fixture 2>&1 | ForEach-Object { [string]$_ })
    $code = $LASTEXITCODE
}
finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }

    if ($null -eq $previousDir) { Remove-Item Env:\WMPDARK_CASSETTE_DIR -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_CASSETTE_DIR = $previousDir }

    if ($null -eq $previousRecord) { Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_CASSETTE_RECORD = $previousRecord }
}

$lines | Set-Content -Path $log -Encoding UTF8

$ok = @($lines | Where-Object { $_ -like "``[OK``]*" }).Count
$bad = @($lines | Where-Object { $_ -like "``[FAIL``]*" }).Count

foreach ($line in $lines) {
    if ($line -like "``[OK``]*" -or $line -like "``[FAIL``]*") {
        Write-Host $line
    }
}

Check "every check the app ran passed" ($bad -eq 0 -and $ok -ge 15) ($ok.ToString() + " ok, " + $bad.ToString() + " failed")

$verdict = ($lines | Where-Object { $_ -like "VERDICT:*" } | Select-Object -Last 1)
Check "the app printed VERDICT: PASS" ($verdict -like "VERDICT: PASS*") ([string]$verdict)
Check "the app exited 0" ($code -eq 0) ("exit " + $code)

if (Test-Path -LiteralPath $report) {
    $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if (-not $Live) {
        Check "the run is the recorded replay, not a live search" ($json.replayed -eq $true) ("replayed=" + $json.replayed)
        Check "no packet left the machine" ($json.providers.sent -eq 0) ("sent=" + $json.providers.sent)
        Check "the cassette answered every request" ($json.providers.cassette.hits -gt 0 -and $json.providers.cassette.misses -eq 0) (
            "hits=" + $json.providers.cassette.hits + " misses=" + $json.providers.cassette.misses)
    }
    else {
        Check "the live lookup reached musicbrainz.org" ($json.providers.sent -gt 0) ("sent=" + $json.providers.sent)
    }

    $candidates = @($json.candidates)
    Check "the bar code returned the release" ($candidates.Count -ge 1) ($candidates.Count.ToString() + " candidate(s)")
    if ($candidates.Count -ge 1) {
        $first = $candidates[0]
        Check "the candidate carries its album, artist, year and source page" (
            -not [string]::IsNullOrWhiteSpace($first.album) -and
            -not [string]::IsNullOrWhiteSpace($first.artist) -and
            -not [string]::IsNullOrWhiteSpace($first.url)) (
            $first.artist + " / " + $first.album + " (" + $first.year + ")  " + $first.url)
        Check "the tracklist came with the release" ($first.tracks -ge 1) ($first.tracks.ToString() + " track(s)")
    }
}
else {
    Fail ("the report is missing: " + $report)
}

if (Test-Path -LiteralPath $profile) {
    Remove-Item -LiteralPath $profile -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:passed -ne $script:total) {
    $line = "VERDICT: FAIL " + $script:passed + "/" + $script:total
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

$line = "VERDICT: PASS " + $script:passed + "/" + $script:total
Write-Host $line
Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
exit 0
