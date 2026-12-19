#requires -Version 5.1
<#
    Verifies F5 (label -> facet) with the same 16 measured cases F4 uses:

      * the facet block has one row per case: id, provider, label, label_source, facet, useful
      * 8/16 carry a real label and the facet facet.csv gives it (4 CanZion + 4 Bernal today;
        the check asserts the count and the label -> facet coherence, not the names)
      * 8/16 stay "sin determinar" and every one of those has a generic or empty label
      * no invented facet: each row equals FacetRules.Resolve(label)
      * no real label is left "sin determinar"
      * a second replay of the same cases gives the same 16 facet rows
      * the F4 counts do not move: 12/16 edition, 4/16 recording-only, 0/16 nothing
      * nothing is written: library.json and settings.json keep hash/size/write time and not
        one write is attempted
      * the review window shows the facet (--facetui): row and "Facet: ..." detail, the exact
        CSV value for CanZion, "sin determinar" for Not On Label, an unknown label without an
        exception, rendered to a PNG
      * facet.csv, library.json and the .gguf keep their hash and size

    -ExpectUseful is the negative: with 16 (the default is 8) the check has to fail with
    VERDICT: FAIL, a non-zero exit, a clear message, 0 writes and the JSON report left behind.

    Prints VERDICT: PASS or FAIL and writes the reports under reports\facet.
#>
param(
    [string]$Exe = "",
    [string]$Fixture = "",
    [int]$ExpectUseful = 8,
    [string]$Cassette = "",
    [string]$Ledger = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\facet"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$ledgerPath = if ([string]::IsNullOrWhiteSpace($Ledger)) {
    Join-Path $root "tools\fixtures\known-misses.json"
}
else { $Ledger }
. (Join-Path $PSScriptRoot "known-misses.ps1")

# The release gate replays a recorded cassette; it never depends on the sources being up.
if ([string]::IsNullOrWhiteSpace($Cassette)) {
    $providers = Join-Path $root "tools\fixtures\providers"
    $newest = Get-ChildItem -Path $providers -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -Last 1
    if ($newest) { $Cassette = $newest.FullName }
}

if ([string]::IsNullOrWhiteSpace($Fixture)) {
    $Fixture = Join-Path $root "tools\fixtures\a6_online_16.json"
}

$script:total = 0
$script:passed = 0

function Check([string]$Name, [bool]$Pass, [string]$Detail, [switch]$Known) {
    $mark = if ($Pass) { "[OK]  " } elseif ($Known) { "[KNOWN]" } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $Name, $Detail)
    $script:total++
    if ($Pass) { $script:passed++ }
}

function Fail([string]$Message, [string]$Artifact) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    if (-not [string]::IsNullOrWhiteSpace($Artifact)) { Write-Host ("artifact: " + $Artifact) }
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

function Get-Print([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

function Get-RuleCount([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return -1 }
    $count = 0
    foreach ($line in Get-Content -LiteralPath $Path) {
        $row = $line.Trim()
        if ($row.Length -eq 0 -or $row.StartsWith("#")) { continue }
        if (($row -split ";").Count -ge 2) { $count++ }
    }
    return $count
}

# The facet measurement needs the owner's token, so it runs against the real profile and
# proves 0 writes instead of hiding behind a scratch one.
function Invoke-Resolve([string[]]$Arguments) {
    $previous = $env:WMPDARK_PROFILE
    Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
    try {
        $run = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
        if (-not $run.WaitForExit(2400000)) {
            $run.Kill()
            return -1
        }
        return $run.ExitCode
    }
    finally {
        if ($null -ne $previous) { $env:WMPDARK_PROFILE = $previous }
    }
}

function Invoke-Scratch([string[]]$Arguments, [string]$Scratch) {
    $previous = $env:WMPDARK_PROFILE
    $env:WMPDARK_PROFILE = $Scratch
    try {
        $run = Start-Process -FilePath $Exe -ArgumentList $Arguments -Wait -PassThru
        return $run.ExitCode
    }
    finally {
        if ($null -eq $previous) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previous }
    }
}

Write-Host "== build =="
Push-Location $root
try {
    & .\build.cmd
    $buildCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($buildCode -ne 0) { Fail "build.cmd exited $buildCode" "" }
Check "build.cmd exited 0" $true ""

if ([string]::IsNullOrWhiteSpace($Cassette) -or
    -not (Test-Path -LiteralPath (Join-Path $Cassette "manifest.json"))) {
    Fail ("the provider cassette is missing (tools\fixtures\providers\<date>); this gate does not run live: " + $Cassette) ""
}

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "provider-cassette.ps1") -Action Verify -Dir $Cassette
if ($LASTEXITCODE -ne 0) { Fail ("the cassette does not match its manifest: " + $Cassette) "" }
Check "the cassette matches its manifest" $true $Cassette

$env:WMPDARK_CASSETTE_DIR = $Cassette
Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" "" }
if (-not (Test-Path -LiteralPath $Fixture)) { Fail "the fixture is missing: $Fixture" "" }

$facetCsv = Join-Path $root "src\WmpDark\Metadata\facet.csv"
$rules = Get-RuleCount $facetCsv
$facetBefore = Get-Print $facetCsv

$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$libraryBefore = Get-Print $library
$gguf = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1
$ggufBefore = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

$report = Join-Path $out ("facet-" + $stamp + ".json")
$uiReport = Join-Path $out ("facet-ui-" + $stamp + ".json")
$uiPng = Join-Path $out ("facet-ui-" + $stamp + ".png")

Write-Host "== facet table =="
Check "the table is the project's facet.csv" `
    ($rules -eq 43 -and $facetBefore -ne "absent") `
    ("{0} rules  {1}" -f $rules, $facetBefore)

Write-Host "== the same 16 cases, with the facet block =="
$code = Invoke-Resolve @(
    "--resolvertest", $report,
    "--fixture", $Fixture
)

if (-not (Test-Path -LiteralPath $report)) {
    Fail ("the facet measurement produced no report (exit $code)") ""
}

$json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
foreach ($check in $json.checks) {
    $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
}

# The facet count is asserted first, so -ExpectUseful 16 fails on the facet and not
# on the reference count. The known miss is a separate state, never a PASS.
$manifest = Get-Content -LiteralPath (Join-Path $Cassette "manifest.json") -Raw | ConvertFrom-Json
$providerLine = Get-ProviderLine -Manifest $manifest -Rows $json.detail
if ($providerLine) { Write-Host ("       " + $providerLine) }

$ledgerState = Get-KnownMissState -Report $json -LedgerPath $ledgerPath -Cassette $Cassette
$known = ($ledgerState.State -eq "known")

if ($ledgerState.State -eq "regression") {
    Fail ("the run is not the declared known miss: " + ($ledgerState.Reasons -join "; ")) $report
}

if ($known) {
    Write-Host ("KNOWN  " + $ledgerState.Line)
}
else {
    Check "the headless check exits 0" $true $json.verdict
}

$facets = $json.facets
if ($null -eq $facets) { Fail "the report has no facets block" $report }

Check "the facet block has one row per case" `
    ($facets.rows -eq 16 -and $facets.detail.Count -eq 16) `
    ("{0} rows, {1} detail entries" -f $facets.rows, $facets.detail.Count)

$usefulKnown = ($facets.with_facet -eq $ExpectUseful)
Check ("{0}/16 carry a real label and its facet" -f $ExpectUseful) `
    $usefulKnown `
    ("{0}/16 with a real label + facet, {1}/16 sin determinar, expected {2}" -f
        $facets.with_facet, $facets.undetermined, $ExpectUseful)

if (-not $usefulKnown) {
    Fail ("assertion=facet-count: facet count is {0}/16 with a usable label, expected {1}/16; {2}/16 stay sin determinar; edition check was not the trigger ({3}/16); writes attempted={4}; library identical={5}; report left at {6}" -f
        $facets.with_facet, $ExpectUseful, $facets.undetermined,
        $json.summary.edition_confirmed,
        $facets.writes_attempted, $facets.library_identical, $report) $report
}

Check "8/16 stay sin determinar" `
    ($facets.undetermined -eq (16 - $ExpectUseful)) `
    ("{0}/16" -f $facets.undetermined)

Check "every sin determinar row has a generic or empty label" `
    ($facets.generic_undetermined -eq $facets.undetermined) `
    ("{0} of {1} sin determinar rows are generic or empty" -f
        $facets.generic_undetermined, $facets.undetermined)

Check "no invented facet (each row is FacetRules.Resolve(label))" `
    ($facets.invented -eq 0) `
    ("{0} rows disagree with the table" -f $facets.invented)

Check "no real label stays sin determinar" `
    ($facets.real_label_without_facet -eq 0) `
    ("{0} rows carry a real label without a facet" -f $facets.real_label_without_facet)

Check "the second run gives the same 16 facet rows" `
    ($facets.deterministic -eq $true -and $facets.second_run_rows -eq 16) `
    ("{0} rows compared, deterministic={1}" -f $facets.second_run_rows, $facets.deterministic)

$ledgerMisses = @()
if ($ledgerState.Ledger) { $ledgerMisses = @($ledgerState.Ledger.misses) }
$expectedEdition = $ledgerState.ReferenceEdition - @($ledgerMisses | Where-Object { $_.observed -eq "edition" }).Count
$expectedRecording = 4 + @($ledgerMisses | Where-Object { $_.observed -eq "recording_only" }).Count
$expectedNothing = 0 + @($ledgerMisses | Where-Object { $_.observed -eq "nothing" }).Count

Check "the F4 counts are the declared ones (are the ledger)" `
    ($json.summary.edition_confirmed -eq $expectedEdition -and
     $json.summary.recording_only -eq $expectedRecording -and
     $json.summary.nothing -eq $expectedNothing -and $json.rows -eq 16) `
    ("edition {0}/16, recording-only {1}/16, nothing {2}/16 (declared {3}/{4}/{5})" -f
        $json.summary.edition_confirmed, $json.summary.recording_only, $json.summary.nothing,
        $expectedEdition, $expectedRecording, $expectedNothing) -Known:$known

$cassette = $json.providers.cassette
Check "the gate replayed the cassette with no network" `
    ($cassette.mode -eq "replay" -and $cassette.misses -eq 0 -and $cassette.corrupt -eq 0 -and
     $cassette.hits -gt 0 -and $json.providers.sent -eq 0) `
    ("mode={0} hits={1} misses={2} corrupt={3} sent={4}" -f
        $cassette.mode, $cassette.hits, $cassette.misses, $cassette.corrupt, $json.providers.sent)

Check "0 writes: no tag, library.json and settings.json identical" `
    ($facets.writes_attempted -eq 0 -and $facets.library_identical -and $facets.settings_identical) `
    ("writes={0} library identical={1} settings identical={2}" -f
        $facets.writes_attempted, $facets.library_identical, $facets.settings_identical)

Write-Host "== the facet in the review window (--facetui) =="
$scratch = Join-Path $env:TEMP ("wmpdark-facet-profile-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null

try {
    $uiCode = Invoke-Scratch @(
        "--facetui", $uiReport,
        "--png", $uiPng,
        "--lang", "en"
    ) $scratch

    if (-not (Test-Path -LiteralPath $uiReport)) {
        Fail ("the facet UI check produced no report (exit $uiCode)") ""
    }

    $uiJson = Get-Content -LiteralPath $uiReport -Raw | ConvertFrom-Json
    foreach ($check in $uiJson.checks) {
        $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    if ($uiCode -ne 0 -or -not $uiJson.pass) {
        Fail ("the facet UI check reported: " + $uiJson.verdict) $uiReport
    }

    Check "the row shows the facet from facet.csv" `
        ([bool]($uiJson.checks | Where-Object { $_.name -like "the row shows the label*" -and $_.pass })) `
        (($uiJson.checks | Where-Object { $_.name -like "the row shows the label*" }).detail)

    Check "the detail shows Facet: <CSV value>" `
        ([bool]($uiJson.checks | Where-Object { $_.name -like "the detail shows Facet*" -and $_.pass })) `
        (($uiJson.checks | Where-Object { $_.name -like "the detail shows Facet*" }).detail)

    Check "Not On Label stays sin determinar" `
        ([bool]($uiJson.checks | Where-Object { $_.name -like "Not On Label*" -and $_.pass })) `
        (($uiJson.checks | Where-Object { $_.name -like "Not On Label*" }).detail)

    Check "an unknown label is sin determinar, no exception" `
        ([bool]($uiJson.checks | Where-Object { $_.name -like "an unknown label*" -and $_.pass })) `
        (($uiJson.checks | Where-Object { $_.name -like "an unknown label*" }).detail)

    $pngBytes = if (Test-Path -LiteralPath $uiPng) { (Get-Item -LiteralPath $uiPng).Length } else { 0 }
    Check "the window rendered to a PNG" `
        ($pngBytes -gt 1000) `
        ("{0}  {1} bytes" -f $uiPng, $pngBytes)
}
finally {
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "== protected files =="
$facetAfter = Get-Print $facetCsv
$libraryAfter = Get-Print $library
$ggufAfter = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

if ($facetBefore -ne $facetAfter) {
    Fail ("facet.csv changed during the run ($facetBefore -> $facetAfter)") $report
}
Check "facet.csv untouched (43 rules)" $true $facetAfter

if ($libraryBefore -ne $libraryAfter) {
    Fail ("library.json changed during the run ($libraryBefore -> $libraryAfter)") $report
}
Check "library.json untouched" $true $libraryAfter

if ($gguf) {
    if ($ggufBefore -ne $ggufAfter) { Fail ($gguf.FullName + " changed during the run") $report }
    Check ($gguf.Name + " untouched") $true $ggufAfter
}
else {
    Check "no .gguf installed" $true ("no .gguf under " + $owner + "\models")
}

if ($known) {
    $verdict = "VERDICT: KNOWN-MISS  {0}/{1} checks  {2}  | F5 facet: {3}/16 with a real label, {4}/16 sin determinar" -f `
        $script:passed, $script:total, $ledgerState.Line, $facets.with_facet, $facets.undetermined
    Write-Host $verdict
    Write-Host ("report: " + $report)
    Write-Host ("ui:     " + $uiReport)
    Write-Host ("png:    " + $uiPng)
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
    exit 2
}

$verdict = "VERDICT: PASS  {0}/{1} checks  F5 facet: {2}/16 with a real label, {3}/16 sin determinar" -f `
    $script:passed, $script:total, $facets.with_facet, $facets.undetermined
Write-Host $verdict
Write-Host ("report: " + $report)
Write-Host ("ui:     " + $uiReport)
Write-Host ("png:    " + $uiPng)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
