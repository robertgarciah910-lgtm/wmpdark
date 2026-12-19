#requires -Version 5.1
<#
    Builds WmpDark, then runs the headless integration check:
      * fpcalc bundled beside the app, SHA-256 pinned, licences present
      * facet table resolves the labels used by the 16 fallback cases
      * local Chromaprint A/B: same file, 20 s and 45 s trims, different track
      * external resolver replayed over the 16 fallback rows
      * --toolstest leaves library.json and settings.json untouched
      * --library-ui seeds a folder and indexes it without creating library.json
      * --reel records that seeded wall in a scratch profile, also without library.json
    Prints VERDICT: PASS or FAIL and writes the JSON report under reports\a6.
#>
param(
    [string]$Source = "",
    [string]$Fixture = "",
    [int]$Limit = 16,
    [switch]$KeepAudio,
    [string]$Cassette = "",
    [string]$Ledger = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\a6"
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

Write-Host "== build =="
Push-Location $root
try {
    & .\build.cmd
    $buildCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($buildCode -ne 0) {
    $line = "VERDICT: FAIL  build exited $buildCode"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Cassette) -or
    -not (Test-Path -LiteralPath (Join-Path $Cassette "manifest.json"))) {
    $line = "VERDICT: FAIL  the provider cassette is missing (tools\fixtures\providers\<date>); this gate does not run live: " + $Cassette
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "provider-cassette.ps1") -Action Verify -Dir $Cassette
if ($LASTEXITCODE -ne 0) {
    $line = "VERDICT: FAIL  the cassette does not match its manifest: " + $Cassette
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}
Write-Host "[OK]   the cassette matches its manifest  ($Cassette)"

$env:WMPDARK_CASSETTE_DIR = $Cassette
Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue

Write-Host "== diagnostics are read-only =="
$exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
$profileDir = Join-Path $env:LOCALAPPDATA "WmpDark"
$libraryFile = Join-Path $profileDir "library.json"
$settingsFile = Join-Path $profileDir "settings.json"

function Get-ProfilePrint([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    return ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

# --toolstest is the diagnostic that used to rewrite library.json (a Tools panel asks for
# the library, the scan finishes and the cache is saved) and settings.json (window close).
# Run it again and prove both files keep their hash, size and write time.
$libBefore = Get-ProfilePrint $libraryFile
$setBefore = Get-ProfilePrint $settingsFile
$toolReport = Join-Path $env:TEMP ("wmpdark-toolstest-" + $stamp + ".txt")
$toolRun = Start-Process -FilePath $exe -ArgumentList @("--toolstest", $toolReport) -Wait -PassThru
$libAfter = Get-ProfilePrint $libraryFile
$setAfter = Get-ProfilePrint $settingsFile

$libraryKept = ($libBefore -eq $libAfter)
$settingsKept = ($setBefore -eq $setAfter)
$libMark = if ($libraryKept) { "[OK]  " } else { "[FAIL]" }
$setMark = if ($settingsKept) { "[OK]  " } else { "[FAIL]" }
Write-Host ("{0} library.json untouched  ({1})" -f $libMark, $libAfter)
Write-Host ("{0} settings.json untouched  ({1})" -f $setMark, $setAfter)
Write-Host ("toolstest exit: " + $toolRun.ExitCode + "  report: " + $toolReport)

if (-not ($libraryKept -and $settingsKept)) {
    $line = "VERDICT: FAIL  a diagnostic rewrote the profile (library kept=$libraryKept settings kept=$settingsKept)"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

Write-Host "== seed path: --library-ui indexes without writing =="
$seedFfmpeg = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
$seedProfile = Join-Path $env:TEMP ("wmpdark-seed-profile-" + [guid]::NewGuid().ToString("N"))
$seedMedia = Join-Path $env:TEMP ("wmpdark-seed-media-" + [guid]::NewGuid().ToString("N"))
$seedEmpty = Join-Path $env:TEMP ("wmpdark-seed-empty-" + [guid]::NewGuid().ToString("N"))
$seedReport = Join-Path $out ("seed-" + $stamp + ".txt")

$seedOk = $false
$seedDetail = ""

New-Item -ItemType Directory -Force -Path $seedProfile, $seedMedia, $seedEmpty | Out-Null

try {
    if (-not $seedFfmpeg) { throw "ffmpeg not found on PATH (needed for the seed fixture)" }

    & $seedFfmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=440:duration=1" -ac 1 -ar 44100 (Join-Path $seedMedia "seed-a.wav")
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the seed fixture" }

    & $seedFfmpeg -hide_banner -loglevel error -y -f lavfi -i "sine=frequency=660:duration=1" -ac 1 -ar 44100 (Join-Path $seedMedia "seed-b.wav")
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the seed fixture" }

    # An empty scratch profile, so Folders is empty and the diagnostic has to seed one from
    # --roots. WMPDARK_PROFILE keeps the whole run away from the owner's library.json; with
    # no file in the scratch folder, "no library.json was created" is a direct observation.
    $previousProfile = $env:WMPDARK_PROFILE
    $env:WMPDARK_PROFILE = $seedProfile

    try {
        # Two roots, '|'-separated: the seed must take the first one, not the whole string.
        $seedRun = Start-Process -FilePath $exe -ArgumentList @("--library-ui", $seedReport, "--roots", ($seedMedia + "|" + $seedEmpty)) -Wait -PassThru
    }
    finally {
        if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previousProfile }
    }

    $seedText = if (Test-Path -LiteralPath $seedReport) { Get-Content -LiteralPath $seedReport -Raw } else { "" }
    $seededTracks = if ($seedText -match "trackCount=(\d+)") { [int]$matches[1] } else { -1 }
    $seededFolders = if ($seedText -match "folders=(\d+)") { [int]$matches[1] } else { -1 }
    $seedFinished = $seedText -match "scan=finished"
    $seedCacheInScratch = $seedText.IndexOf($seedProfile, [StringComparison]::OrdinalIgnoreCase) -ge 0
    $seedWroteCache = Test-Path -LiteralPath (Join-Path $seedProfile "library.json")
    $profileKept = (Get-ProfilePrint $libraryFile) -eq $libAfter

    $seedOk = ($seedRun.ExitCode -eq 0) -and ($seededTracks -eq 2) -and ($seededFolders -eq 1) -and
              $seedFinished -and $seedCacheInScratch -and (-not $seedWroteCache) -and $profileKept

    $seedDetail = ("tracks={0} folders={1} scan={2} cacheInScratch={3} library.json written={4} real profile kept={5} exit={6}" -f
        $seededTracks, $seededFolders, $(if ($seedFinished) { "finished" } else { "not finished" }),
        $seedCacheInScratch, $seedWroteCache, $profileKept, $seedRun.ExitCode)

    $seedMark = if ($seedOk) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} seed: {1}" -f $seedMark, $seedDetail)
    Write-Host ("       report: " + $seedReport)
}
catch {
    $seedDetail = $_.Exception.Message
    Write-Host ("[FAIL] seed: " + $seedDetail)
}
finally {
    Remove-Item -LiteralPath $seedProfile, $seedMedia, $seedEmpty -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $seedOk) {
    $line = "VERDICT: FAIL  seed path did not index without writing library.json (" + $seedDetail + ")"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

Write-Host "== seed path: --reel records the seeded wall =="
$reelProfile = Join-Path $env:TEMP ("wmpdark-reel-profile-" + [guid]::NewGuid().ToString("N"))
$reelMedia = Join-Path $env:TEMP ("wmpdark-reel-media-" + [guid]::NewGuid().ToString("N"))
$reelEmpty = Join-Path $env:TEMP ("wmpdark-reel-empty-" + [guid]::NewGuid().ToString("N"))
$reelVideo = Join-Path $out ("reel-" + $stamp + ".mp4")
$reelReport = Join-Path $out ("reel-" + $stamp + ".log")

$reelOk = $false
$reelDetail = ""

New-Item -ItemType Directory -Force -Path $reelProfile, $reelMedia, $reelEmpty | Out-Null

try {
    if (-not $seedFfmpeg) { throw "ffmpeg not found on PATH (needed for the reel fixture)" }

    # 45 albums, one WAV each: enough tiles for a wall taller than one 1440x2560 frame, so
    # the pan really travels and the encode covers the scrolling path, not just one still.
    for ($i = 1; $i -le 45; $i++) {
        $album = Join-Path $reelMedia ("Album " + $i.ToString("00"))
        New-Item -ItemType Directory -Force -Path $album | Out-Null

        & $seedFfmpeg -hide_banner -loglevel error -y -f lavfi -i ("sine=frequency=" + (300 + $i) + ":duration=1") -ac 1 -ar 44100 -metadata ("artist=Seed Artist " + $i) (Join-Path $album ("t" + $i + ".wav"))
        if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the reel fixture" }
    }

    # Same scratch profile as the library check, and the same '--roots a|b' shape.
    $previousProfile = $env:WMPDARK_PROFILE
    $env:WMPDARK_PROFILE = $reelProfile

    try {
        $reelRun = Start-Process -FilePath $exe -ArgumentList @("--reel", $reelVideo, "--reel-seconds", "5", "--reel-fps", "10", "--roots", ($reelMedia + "|" + $reelEmpty)) -PassThru

        if (-not $reelRun.WaitForExit(420000)) {
            $reelRun.Kill()
            throw "the reel did not finish within 420 s"
        }
    }
    finally {
        if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previousProfile }
    }

    $reelLogFile = Join-Path $reelProfile "reel.log"
    $reelText = if (Test-Path -LiteralPath $reelLogFile) { Get-Content -LiteralPath $reelLogFile -Raw } else { "" }

    if ($reelText.Length -gt 0) {
        Set-Content -LiteralPath $reelReport -Value $reelText -Encoding UTF8
    }

    $reelEncoded = $reelText -match "reel=ok"
    $reelFrames = if ($reelText -match "frames=(\d+)") { [int]$matches[1] } else { -1 }
    $reelScroll = if ($reelText -match "scroll=(\d+)px") { [int]$matches[1] } else { -1 }
    $reelBytes = if ($reelText -match "bytes=(\d+)") { [int]$matches[1] } else { 0 }
    $reelFileLine = ([regex]::Match($reelText, "file=([^\r\n]+)")).Groups[1].Value.Trim()
    $reelVideoBytes = if (Test-Path -LiteralPath $reelVideo) { (Get-Item -LiteralPath $reelVideo).Length } else { 0 }
    $reelWroteCache = Test-Path -LiteralPath (Join-Path $reelProfile "library.json")
    $reelProfileKept = ((Get-ProfilePrint $libraryFile) -eq $libAfter) -and
                       ((Get-ProfilePrint $settingsFile) -eq $setAfter)

    $reelOk = $reelEncoded -and ($reelFrames -eq 50) -and ($reelScroll -gt 0) -and
              ($reelVideoBytes -gt 0) -and ($reelVideoBytes -eq $reelBytes) -and
              ($reelFileLine -eq $reelVideo) -and (-not $reelWroteCache) -and $reelProfileKept

    $reelDetail = ("encoded={0} frames={1} scroll={2}px bytes={3}/{4} fileStayed={5} library.json written={6} real profile kept={7} exit={8}" -f
        $reelEncoded, $reelFrames, $reelScroll, $reelVideoBytes, $reelBytes,
        ($reelFileLine -eq $reelVideo), $reelWroteCache, $reelProfileKept, $reelRun.ExitCode)

    $reelMark = if ($reelOk) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} reel: {1}" -f $reelMark, $reelDetail)
    Write-Host ("       report: " + $reelReport)
    Write-Host ("       video:  " + $reelVideo)
}
catch {
    $reelDetail = $_.Exception.Message
    Write-Host ("[FAIL] reel: " + $reelDetail)
}
finally {
    Remove-Item -LiteralPath $reelProfile, $reelMedia, $reelEmpty -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not $reelOk) {
    $line = "VERDICT: FAIL  --reel did not record the seeded wall without writing library.json (" + $reelDetail + ")"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

Write-Host "== audio fixture =="
$ffmpeg = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
if (-not $ffmpeg) {
    $line = "VERDICT: FAIL  ffmpeg not found on PATH (needed only to build the A/B fixture)"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Source)) {
    $pool = Get-ChildItem -Path (Join-Path $env:USERPROFILE "Downloads") -Filter *.mp3 -File -ErrorAction SilentlyContinue |
        Sort-Object Length -Descending
    if ($pool) {
        $Source = $pool[0].FullName
    }
}

if ([string]::IsNullOrWhiteSpace($Source) -or -not (Test-Path -LiteralPath $Source)) {
    $line = "VERDICT: FAIL  no audio source; pass -Source <file.mp3>"
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Fixture)) {
    $Fixture = Join-Path $PSScriptRoot "fixtures\a6_online_16.json"
}

$audio = Join-Path $env:TEMP ("wmpdark-a6-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $audio | Out-Null

try {
    $a = Join-Path $audio "a.wav"
    $b = Join-Path $audio "b20.wav"
    $c = Join-Path $audio "c45.wav"
    $d = Join-Path $audio "d.wav"

    & $ffmpeg -hide_banner -loglevel error -y -i $Source -t 120 -ac 1 -ar 44100 $a
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the reference file" }

    & $ffmpeg -hide_banner -loglevel error -y -ss 20 -i $Source -t 120 -ac 1 -ar 44100 $b
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the 20 s trim" }

    & $ffmpeg -hide_banner -loglevel error -y -ss 45 -i $Source -t 120 -ac 1 -ar 44100 $c
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the 45 s trim" }

    & $ffmpeg -hide_banner -loglevel error -y -f lavfi -i "anoisesrc=d=120:c=pink:a=0.25" -ac 1 -ar 44100 $d
    if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed on the different-track fixture" }

    $report = Join-Path $out ("a6-" + $stamp + ".json")

    Write-Host "== integration check =="
    $arguments = @(
        "--a6check", $report,
        "--fixture", $Fixture,
        "--limit", $Limit,
        "--audio-a", $a,
        "--audio-b", $b,
        "--audio-c", $c,
        "--audio-d", $d
    )

    $process = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
    $code = $process.ExitCode

    if (-not (Test-Path -LiteralPath $report)) {
        $line = "VERDICT: FAIL  the check produced no report (exit $code)"
        Write-Host $line
        Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
        exit 1
    }

    $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json

    $cas = $json.resolver.cassette
    $casOk = ($cas.mode -eq "replay" -and $cas.misses -eq 0 -and $cas.corrupt -eq 0 -and
              $cas.hits -gt 0 -and $cas.sent -eq 0)
    $casMark = if ($casOk) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} resolver: the cassette answered every request without network  (mode={1} hits={2} misses={3} corrupt={4} sent={5})" -f
        $casMark, $cas.mode, $cas.hits, $cas.misses, $cas.corrupt, $cas.sent)

    if (-not $casOk) {
        $line = "VERDICT: FAIL  the cassette did not answer every request (misses={0} sent={1})" -f $cas.misses, $cas.sent
        Write-Host $line
        Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
        exit 1
    }

    $manifest = Get-Content -LiteralPath (Join-Path $Cassette "manifest.json") -Raw | ConvertFrom-Json
    $providerLine = Get-ProviderLine -Manifest $manifest -Rows $json.resolver.detail
    if ($providerLine) { Write-Host ("       " + $providerLine) }

    $ledgerState = Get-KnownMissState -Report $json -LedgerPath $ledgerPath -Cassette $Cassette
    $known = ($ledgerState.State -eq "known")

    if ($ledgerState.State -eq "regression") {
        $line = "VERDICT: FAIL  the run is not the declared known miss: " + ($ledgerState.Reasons -join "; ")
        Write-Host $line
        Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
        exit 1
    }

    $verdict = [string]$json.verdict
    Write-Host $verdict
    if ($known) { Write-Host ("KNOWN  " + $ledgerState.Line) }

    foreach ($check in $json.checks) {
        $mark = if ($check.pass) { "[OK]  " } elseif ($known -and (Test-CountCheckName $check.name)) { "[KNOWN]" } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    Write-Host ("report: " + $report)

    if ($known) {
        $knownVerdict = "VERDICT: KNOWN-MISS  " + $ledgerState.Line + "  | edition " + $json.resolver.edition_confirmed +
            "/" + $json.resolver.rows + " | recording-only " + $json.resolver.recording_only +
            "/" + $json.resolver.rows + " | label+facet " + $json.resolver.label_and_facet + "/" + $json.resolver.rows
        Write-Host $knownVerdict
        Set-Content -Path (Join-Path $out "LAST.txt") -Value $knownVerdict -Encoding UTF8
        exit 2
    }

    Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8

    if ($code -ne 0 -or -not $json.pass) {
        exit 1
    }

    exit 0
}
catch {
    $line = "VERDICT: FAIL  " + $_.Exception.Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    exit 1
}
finally {
    if (-not $KeepAudio) {
        Remove-Item -LiteralPath $audio -Recurse -Force -ErrorAction SilentlyContinue
    }
}
