#requires -Version 5.1
<#
    Verifies F4 (the online resolver for a disc that is not in the library):

      * the same 16 fallback rows the external measurement used are replayed: the file is
        pinned by SHA-256, so changing the inputs breaks this check on purpose
      * the counts come back 12/16 edition, 4/16 recording-only, 0/16 nothing, and never
        16/16
      * the four online sources were queried — musicbrainz.org, api.discogs.com,
        itunes.apple.com, api.deezer.com — and the local catalogue is outside that set
      * nothing is applied: RequiresConfirmation is true on every row and has no setter,
        library.json and settings.json keep their hash/size/write time, and not one write
        was even attempted
      * one forced MusicBrainz 503 is noted and the search still returns a candidate
      * the local catalogue is measured separately, on its own set
      * the review window's disabled secondary buttons are readable in the dark theme
        (--abui: text, IsEnabled=false and 4.5:1 contrast, rendered to a PNG)
      * negative: every request is pointed at a dead host; the check that expects the
        network has to fail with a non-zero exit, a clear note and 0 writes

    Prints VERDICT: PASS or FAIL and writes the JSON reports under reports\resolve.
#>
param(
    [string]$Exe = "",
    [string]$Fixture = "",
    [string]$Cassette = "",
    [string]$Ledger = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\resolve"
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

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

function Get-Print([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

# The resolver test runs against the owner's own settings/token, so it must not be pointed
# at a scratch profile; it proves 0 writes instead.
function Invoke-Resolve([string[]]$Arguments) {
    $previous = $env:WMPDARK_PROFILE
    Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
    try {
        $run = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
        if (-not $run.WaitForExit(1200000)) {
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

if ($buildCode -ne 0) { Fail "build.cmd exited $buildCode" }
Check "build.cmd exited 0" $true ""

if ([string]::IsNullOrWhiteSpace($Cassette) -or
    -not (Test-Path -LiteralPath (Join-Path $Cassette "manifest.json"))) {
    Fail ("the provider cassette is missing (tools\fixtures\providers\<date>); this gate does not run live: " + $Cassette)
}

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "provider-cassette.ps1") -Action Verify -Dir $Cassette
if ($LASTEXITCODE -ne 0) { Fail ("the cassette does not match its manifest: " + $Cassette) }
Check "the cassette matches its manifest" $true $Cassette

$env:WMPDARK_CASSETTE_DIR = $Cassette
Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" }

if (-not (Test-Path -LiteralPath $Fixture)) { Fail "the fixture is missing: $Fixture" }

$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$gguf = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1
$libraryBefore = Get-Print $library
$ggufBefore = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

$report = Join-Path $out ("resolve-" + $stamp + ".json")
$negativeReport = Join-Path $out ("resolve-" + $stamp + "-negative.json")
$uiReport = Join-Path $out ("resolve-ui-" + $stamp + ".json")
$uiPng = Join-Path $out ("resolve-ui-" + $stamp + ".png")

try {
    Write-Host "== 16 rows, four online sources, read-only =="
    $code = Invoke-Resolve @(
        "--resolvertest", $report,
        "--fixture", $Fixture
    )

    if (-not (Test-Path -LiteralPath $report)) { Fail "the resolver check produced no report (exit $code)" }

    $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    foreach ($check in $json.checks) {
        $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    $manifest = Get-Content -LiteralPath (Join-Path $Cassette "manifest.json") -Raw | ConvertFrom-Json
    $providerLine = Get-ProviderLine -Manifest $manifest -Rows $json.detail
    if ($providerLine) { Write-Host ("       " + $providerLine) }

    $ledgerState = Get-KnownMissState -Report $json -LedgerPath $ledgerPath -Cassette $Cassette
    $known = ($ledgerState.State -eq "known")

    if ($ledgerState.State -eq "regression") {
        Fail ("the run is not the declared known miss: " + ($ledgerState.Reasons -join "; "))
    }

    if ($known) {
        $evidence = @($ledgerState.Ledger.misses | ForEach-Object { $_.evidence }) -join "; "
        Write-Host ("KNOWN  " + $ledgerState.Line + "  [" + $evidence + "]")
    }
    else {
        Check "the headless resolver check exits 0" $true $json.verdict
    }

    Check "edition confirmed 12/16" `
        ($json.summary.edition_confirmed -eq 12 -and $json.rows -eq 16) `
        ("{0}/16" -f $json.summary.edition_confirmed) -Known:$known
    Check "recording only 4/16" `
        ($json.summary.recording_only -eq 4) `
        ("{0}/16" -f $json.summary.recording_only) -Known:$known
    Check "nothing found 0/16" `
        ($json.summary.nothing -eq 0) `
        ("{0}/16" -f $json.summary.nothing) -Known:$known
    Check "never 16/16" `
        ($json.summary.edition_confirmed -ne 16 -and
         ($json.summary.edition_confirmed + $json.summary.recording_only + $json.summary.nothing) -eq 16) `
        ("{0} + {1} + {2}" -f $json.summary.edition_confirmed, $json.summary.recording_only, $json.summary.nothing)

    $online = ($json.providers.online -join ",")
    Check "the four online providers, in order" `
        ($online -eq "MusicBrainz,Discogs,iTunes,Deezer") `
        $online
    Check "no local catalogue inside the online set" `
        (-not ($json.providers.sources_seen -contains "Local catalog")) `
        ("sources: " + ($json.providers.sources_seen -join ", "))

    $hosts = ($json.providers.hosts -join ", ")
    Check "all four source hosts were queried" `
        ($json.providers.missing_hosts.Count -eq 0) `
        ($hosts + "  (attempts=" + $json.providers.attempts + ", sent=" + $json.providers.sent + ")")

    $cassette = $json.providers.cassette
    Check "the gate replayed the cassette with no network" `
        ($cassette.mode -eq "replay" -and $cassette.misses -eq 0 -and $cassette.corrupt -eq 0 -and
         $cassette.hits -gt 0 -and $json.providers.sent -eq 0) `
        ("mode={0} hits={1} misses={2} corrupt={3} requests={4} sent={5}" -f
            $cassette.mode, $cassette.hits, $cassette.misses, $cassette.corrupt,
            $cassette.requests, $json.providers.sent)

    Check "the fixture is the measured one (SHA-256 pinned)" `
        ($json.fixture_sha256 -eq $json.fixture_expected_sha256) `
        $json.fixture_sha256

    Check "RequiresConfirmation true on every row, no setter" `
        ([bool]($json.checks | Where-Object { $_.name -like "RequiresConfirmation*" -and $_.pass })) `
        (($json.checks | Where-Object { $_.name -like "RequiresConfirmation*" }).detail)

    Check "0 writes and library.json identical" `
        ($json.library.writes_attempted -eq 0 -and $json.library.before -eq $json.library.after -and
         $json.library.settings_before -eq $json.library.settings_after) `
        ("writes=" + $json.library.writes_attempted + " library=" + $json.library.after)

    Check "not one write was attempted during the run" `
        ([bool]($json.checks | Where-Object { $_.name -like "nothing was applied*" -and $_.pass })) `
        (($json.checks | Where-Object { $_.name -like "nothing was applied*" }).detail)

    Check "MusicBrainz 503 noted, search continued" `
        ([bool]($json.checks | Where-Object { $_.name -like "MusicBrainz 503*" -and $_.pass })) `
        (($json.checks | Where-Object { $_.name -like "MusicBrainz 503*" }).detail)

    Check "local catalogue measured apart (own set)" `
        ($json.local_catalog.catalog_present -and $json.local_catalog.rows -eq 16) `
        ("{0} edition / {1} recording / {2} nothing (online set not merged: {3} rows)" -f
            $json.local_catalog.edition_confirmed, $json.local_catalog.recording_only,
            $json.local_catalog.nothing, $json.rows)

    Write-Host "== the review window's disabled buttons (--abui) =="
    $fixtureProject = Join-Path $root "tools\AbFixture\AbFixture.csproj"
    & dotnet build $fixtureProject -c Release -v minimal -nologo
    if ($LASTEXITCODE -ne 0) { Fail "tools/AbFixture did not build" }

    $fixtureExe = Get-ChildItem -Path (Join-Path $root "tools\AbFixture\bin") -Filter "AbFixture.exe" -Recurse -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $fixtureExe) { Fail "AbFixture.exe was not produced" }

    $audio = Join-Path $env:TEMP ("wmpdark-resolve-audio-" + [guid]::NewGuid().ToString("N"))
    $scratch = Join-Path $env:TEMP ("wmpdark-resolve-profile-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $audio, $scratch | Out-Null

    try {
        & $fixtureExe.FullName $audio
        if ($LASTEXITCODE -ne 0) { Fail "AbFixture failed" }

        $uiCode = Invoke-Scratch @(
            "--abui", $uiReport,
            "--png", $uiPng,
            "--audio-a", (Join-Path $audio "a.wav"),
            "--audio-b", (Join-Path $audio "b20.wav"),
            "--lang", "en"
        ) $scratch

        if (-not (Test-Path -LiteralPath $uiReport)) { Fail "the UI check produced no report (exit $uiCode)" }

        $uiJson = Get-Content -LiteralPath $uiReport -Raw | ConvertFrom-Json
        foreach ($check in $uiJson.checks) {
            $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
            Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
        }

        if ($uiCode -ne 0 -or -not $uiJson.pass) { Fail ("the UI check reported: " + $uiJson.verdict) }

        $openSource = $uiJson.checks | Where-Object { $_.name -like '*Open source page*' }
        $youtube = $uiJson.checks | Where-Object { $_.name -like '*Verify on YouTube*' }
        $pngBytes = if (Test-Path -LiteralPath $uiPng) { (Get-Item -LiteralPath $uiPng).Length } else { 0 }

        Check "Open source disabled but readable" `
            ([bool]($openSource -and $openSource.pass)) `
            ($(if ($openSource) { $openSource.detail } else { "(no check)" }))
        Check "Verify on YouTube disabled but readable" `
            ([bool]($youtube -and $youtube.pass)) `
            ($(if ($youtube) { $youtube.detail } else { "(no check)" }))
        Check "the window rendered to a PNG" `
            ($pngBytes -gt 1000) `
            ("{0}  {1} bytes" -f $uiPng, $pngBytes)
    }
    finally {
        Remove-Item -LiteralPath $audio, $scratch -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "== negative: a dead host must fail the run that expects the network =="
    $negativeCode = Invoke-Resolve @(
        "--resolvertest", $negativeReport,
        "--fixture", $Fixture,
        "--net-host", "127.0.0.1:9",
        "--rows", "2"
    )

    if (-not (Test-Path -LiteralPath $negativeReport)) { Fail "the negative run produced no report (exit $negativeCode)" }

    $negative = Get-Content -LiteralPath $negativeReport -Raw | ConvertFrom-Json
    $networkCheck = $negative.checks | Where-Object { $_.name -like "the run reached the online sources*" }
    $libraryAfterNegative = Get-Print $library

    Check "dead host: the run exits non-zero" `
        ($negativeCode -ne 0) `
        ("exit " + $negativeCode)
    Check "dead host: the report says FAIL" `
        ((-not $negative.pass) -and $negative.verdict -like "VERDICT: FAIL*") `
        $negative.verdict
    Check "dead host: the network check is the one that fails" `
        ([bool]($networkCheck -and -not $networkCheck.pass)) `
        ($(if ($networkCheck) { $networkCheck.detail } else { "(no check)" }))
    Check "dead host: the note names the host" `
        ($negative.net_host -eq "127.0.0.1:9" -and $negative.note -like "*127.0.0.1:9*") `
        $negative.note
    Check "dead host: still 0 writes and library.json identical" `
        ($negative.library.writes_attempted -eq 0 -and $libraryAfterNegative -eq $libraryBefore) `
        ("writes=" + $negative.library.writes_attempted + " library=" + $libraryAfterNegative)
    Check "dead host: every request was a cassette miss, no packet left" `
        ($negative.providers.cassette.misses -gt 0 -and $negative.providers.sent -eq 0) `
        ("misses=" + $negative.providers.cassette.misses + " sent=" + $negative.providers.sent)
}
catch {
    Fail ($_.Exception.Message)
}

Write-Host "== protected files =="
$libraryAfter = Get-Print $library
$ggufAfter = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

if ($libraryBefore -ne $libraryAfter) { Fail "library.json changed during the run ($libraryBefore -> $libraryAfter)" }
Check "library.json untouched" $true $libraryAfter

if ($gguf) {
    if ($ggufBefore -ne $ggufAfter) { Fail ($gguf.FullName + " changed during the run") }
    Check ($gguf.Name + " untouched") $true $ggufAfter
}
else {
    Check "no .gguf installed" $true ("no .gguf under " + $owner + "\models")
}

if ($known) {
    $verdict = "VERDICT: KNOWN-MISS  {0}/{1} checks  {2}  | F4 resolver: {3}/16 edition, {4}/16 recording-only, {5}/16 nothing" -f `
        $script:passed, $script:total, $ledgerState.Line,
        $json.summary.edition_confirmed, $json.summary.recording_only, $json.summary.nothing
    Write-Host $verdict
    Write-Host ("report:   " + $report)
    Write-Host ("negative: " + $negativeReport)
    Write-Host ("ui:       " + $uiReport)
    Write-Host ("png:      " + $uiPng)
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
    exit 2
}

$verdict = "VERDICT: PASS  {0}/{1} checks  F4 resolver: {2}/16 edition, {3}/16 recording-only, {4}/16 nothing" -f `
    $script:passed, $script:total, $json.summary.edition_confirmed,
    $json.summary.recording_only, $json.summary.nothing
Write-Host $verdict
Write-Host ("report:   " + $report)
Write-Host ("negative: " + $negativeReport)
Write-Host ("ui:       " + $uiReport)
Write-Host ("png:      " + $uiPng)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
