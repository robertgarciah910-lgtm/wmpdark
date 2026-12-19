#requires -Version 5.1
<#
    Correction 2 negative: a facet count of 7/16 must be a regression, not a known miss.

    The facet count comes from the recorded cassette bodies, and the cassette is pinned by
    the manifest, so a copy of the fixture cannot move it. This control therefore takes the
    newest real facet report, checks it is the declared known miss, and then forces the
    facet count to 7/16 in a copy:

      * facets.with_facet 8 -> 7, facets.undetermined 8 -> 9, one row useful=false
      * the app's own check "facets: 8/16 carry a real label and its facet" -> failed
      * Get-KnownMissState must answer regression and name that check, not "known"
      * the same count comparison verify-facet.ps1 makes (8 expected) must be false

    Exit 0 when the forced 7/16 is a regression by the facet check, 1 otherwise.
    Writes reports\beta\negative-facet-<stamp>.json.
#>
param(
    [string]$Report = "",
    [string]$Cassette = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\beta"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$ledgerPath = Join-Path $root "tools\fixtures\known-misses.json"
. (Join-Path $PSScriptRoot "known-misses.ps1")

if ([string]::IsNullOrWhiteSpace($Cassette)) {
    $providers = Join-Path $root "tools\fixtures\providers"
    $newest = Get-ChildItem -Path $providers -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -Last 1
    if ($newest) { $Cassette = $newest.FullName }
}

if ([string]::IsNullOrWhiteSpace($Report)) {
    $newest = Get-ChildItem -Path (Join-Path $root "reports\facet") -Filter "facet-*.json" -File |
        Where-Object { $_.Name -notlike "*ui*" -and $_.Name -notlike "*negative*" } |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($newest) { $Report = $newest.FullName }
}

if ([string]::IsNullOrWhiteSpace($Report) -or -not (Test-Path -LiteralPath $Report)) {
    Write-Host "VERDICT: FAIL  no facet report to force"
    exit 1
}

$real = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
$control = Get-KnownMissState -Report $real -LedgerPath $ledgerPath -Cassette $Cassette

if ($control.State -ne "known") {
    Write-Host ("VERDICT: FAIL  the untouched report is not the declared known miss: " + ($control.Reasons -join "; "))
    exit 1
}

$expected = 8
$forced = $real | ConvertTo-Json -Depth 40 | ConvertFrom-Json
$forced.facets.with_facet = 7
$forced.facets.undetermined = 9
$forced.facets.detail[0].useful = $false
$facetCheck = @($forced.checks | Where-Object { $_.name -like "facets: 8/16 carry a real label*" })
if ($facetCheck.Count -ne 1) {
    Write-Host "VERDICT: FAIL  the facet check is not in the report"
    exit 1
}
$facetCheck[0].pass = $false
$facetCheck[0].detail = "7 / 16"

$state = Get-KnownMissState -Report $forced -LedgerPath $ledgerPath -Cassette $Cassette
$facetIsRegression = ($state.State -eq "regression") -and
    (@($state.Reasons) -match "facets: 8/16 carry a real label and its facet").Count -gt 0
$countAssertionFails = ($forced.facets.with_facet -ne $expected)

$record = [pscustomobject]@{
    kind              = "negative-facet-count"
    stamp             = $stamp
    source_report     = $Report
    cassette          = $Cassette
    control_state     = $control.State
    forced_with_facet = $forced.facets.with_facet
    expected          = $expected
    forced_state      = $state.State
    reasons           = @($state.Reasons)
    facet_is_regression = $facetIsRegression
    count_assertion_fails = $countAssertionFails
    pass              = ($facetIsRegression -and $countAssertionFails)
}
$json = Join-Path $out ("negative-facet-" + $stamp + ".json")
$record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $json -Encoding UTF8

Write-Host ("control (untouched): " + $control.State + "  " + $control.Line)
Write-Host ("forced 7/16: facets.with_facet=7, check failed")
Write-Host ("state: " + $state.State + "  reasons: " + ($state.Reasons -join "; "))
Write-Host ("json: " + $json)

if (-not $record.pass) {
    Write-Host "VERDICT: FAIL  a forced 7/16 was not a facet regression"
    exit 1
}

Write-Host "VERDICT: PASS  a forced facet 7/16 is a regression (exit 1 at the gate), not a known miss"
exit 0
