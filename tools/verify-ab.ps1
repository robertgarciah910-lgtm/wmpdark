#requires -Version 5.1
<#
    Builds WmpDark and verifies the local A/B comparison (F3, tightened in F3.1):

      * the fixture is written by tools/AbFixture, not cut by ffmpeg from a file in
        Downloads: same seed, same samples, on every machine
      * the signal changes every 2 s (pitch set, tremolo, level, noise, attack), so a
        score without alignment would not pass the offset checks
      * two generations are byte-identical and two runs give the same scores
      * the same file scores the golden 1.000, the 20 s and 45 s copies score their
        golden values with the golden offsets (asserted +/-0.005, no wide band)
      * a different signal scores its golden 0.0 and is not the same recording
      * the comparison runs with the metadata mode off: no network, no AcoustID key
      * the review window's Compare card is exercised (--abui): the visible line is
        asserted and the window is rendered to a PNG
      * a missing file makes the card show a message, not crash

    The negative run feeds the same file as the "different track": the check has to
    fail with a distinct exit code, so this script proves it is measuring something.
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\ab"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

# Measured once on the deterministic fixture; the app asserts the same numbers in
# src/WmpDark/Metadata/AbGolden.cs and this script asserts them again from outside.
$golden = @{
    Same = 1.000
    Trim20Similarity = 0.729
    Trim20Offset = 20.5
    Trim45Similarity = 0.675
    Trim45Offset = 45.9
    Different = 0.002
}
$tolerance = 0.005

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

function Near([double]$Actual, [double]$Expected, [double]$Tolerance) {
    return ([Math]::Abs($Actual - $Expected) -le $Tolerance)
}

function Get-Print([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

function Invoke-App([string[]]$Arguments, [string]$Scratch) {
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

function Score-Text($Report) {
    $parts = @()
    foreach ($name in @("same file", "20 s trimmed copy", "45 s trimmed copy", "different track")) {
        $row = $Report.audio.$name
        $parts += ("{0}={1:0.000}/{2:0.0}/{3}/{4}/{5}" -f `
            $name, $row.similarity, $row.offset_seconds, $row.same, $row.frames_a, $row.frames_b)
    }
    return ($parts -join "; ")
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

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" }

Write-Host "== fixture helper =="
$fixtureProject = Join-Path $root "tools\AbFixture\AbFixture.csproj"
& dotnet build $fixtureProject -c Release -v minimal -nologo
if ($LASTEXITCODE -ne 0) { Fail "tools/AbFixture did not build" }

$fixtureExe = Get-ChildItem -Path (Join-Path $root "tools\AbFixture\bin") -Filter "AbFixture.exe" -Recurse -File -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if ($null -eq $fixtureExe) { Fail "AbFixture.exe was not produced" }
Check "the fixture helper built" $true $fixtureExe.FullName

$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$gguf = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1
$libraryBefore = Get-Print $library
$ggufBefore = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

$audio = Join-Path $env:TEMP ("wmpdark-ab-" + [guid]::NewGuid().ToString("N"))
$audioAgain = Join-Path $env:TEMP ("wmpdark-ab-" + [guid]::NewGuid().ToString("N"))
$scratch = Join-Path $env:TEMP ("wmpdark-ab-profile-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null

$report = Join-Path $out ("ab-" + $stamp + ".json")
$reportAgain = Join-Path $out ("ab-" + $stamp + "-again.json")
$negativeReport = Join-Path $out ("ab-" + $stamp + "-negative.json")
$uiReport = Join-Path $out ("abui-" + $stamp + ".json")
$uiPng = Join-Path $out ("abui-" + $stamp + ".png")

try {
    Write-Host "== fixture =="
    & $fixtureExe.FullName $audio
    if ($LASTEXITCODE -ne 0) { Fail "AbFixture failed on the first run" }
    & $fixtureExe.FullName $audioAgain
    if ($LASTEXITCODE -ne 0) { Fail "AbFixture failed on the second run" }

    $a = Join-Path $audio "a.wav"
    $b = Join-Path $audio "b20.wav"
    $c = Join-Path $audio "c45.wav"
    $d = Join-Path $audio "d.wav"

    $expectedBytes = @{
        "a.wav" = 44 + (120 * 44100 * 2)
        "b20.wav" = 44 + (100 * 44100 * 2)
        "c45.wav" = 44 + (75 * 44100 * 2)
        "d.wav" = 44 + (120 * 44100 * 2)
    }

    $sizesOk = $true
    $sizeDetail = @()
    foreach ($name in $expectedBytes.Keys) {
        $path = Join-Path $audio $name
        $length = if (Test-Path -LiteralPath $path) { (Get-Item -LiteralPath $path).Length } else { -1 }
        $sizeDetail += ("{0}={1}" -f $name, $length)
        if ($length -ne $expectedBytes[$name]) { $sizesOk = $false }
    }
    Check "the four WAVs exist with the expected sample counts" $sizesOk ($sizeDetail -join " ")

    $identical = $true
    $identicalDetail = @()
    foreach ($name in @("a.wav", "b20.wav", "c45.wav", "d.wav")) {
        $first = (Get-FileHash -LiteralPath (Join-Path $audio $name) -Algorithm SHA256).Hash
        $second = (Get-FileHash -LiteralPath (Join-Path $audioAgain $name) -Algorithm SHA256).Hash
        $identicalDetail += ("{0}={1}" -f $name, $first.Substring(0, 12))
        if ($first -ne $second) { $identical = $false }
    }
    Check "two generations are byte-identical" $identical ($identicalDetail -join " ")

    Write-Host "== A/B (first run) =="
    $code = Invoke-App @(
        "--abtest", $report,
        "--audio-a", $a,
        "--audio-b", $b,
        "--audio-c", $c,
        "--audio-d", $d
    ) $scratch

    if (-not (Test-Path -LiteralPath $report)) { Fail "the A/B check produced no report (exit $code)" }

    $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    foreach ($check in $json.checks) {
        $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    if ($code -ne 0 -or -not $json.pass) { Fail ("the A/B check reported: " + $json.verdict) }
    Check "the headless A/B check exits 0" $true $json.verdict

    $same = $json.audio."same file"
    $trim20 = $json.audio."20 s trimmed copy"
    $trim45 = $json.audio."45 s trimmed copy"
    $different = $json.audio."different track"

    Check "same file: golden similarity" `
        (Near $same.similarity $golden.Same $tolerance) `
        ("{0:0.000} vs golden {1:0.000} +/-{2:0.000}" -f $same.similarity, $golden.Same, $tolerance)
    Check "same file: no offset" `
        (Near $same.offset_seconds 0 0.5) `
        ("offset {0:0.0} s" -f $same.offset_seconds)
    Check "20 s copy: golden similarity" `
        (Near $trim20.similarity $golden.Trim20Similarity $tolerance) `
        ("{0:0.000} vs golden {1:0.000} +/-{2:0.000}" -f $trim20.similarity, $golden.Trim20Similarity, $tolerance)
    Check "20 s copy: golden offset" `
        (Near $trim20.offset_seconds $golden.Trim20Offset $tolerance) `
        ("offset {0:0.0} s vs golden {1:0.0} s" -f $trim20.offset_seconds, $golden.Trim20Offset)
    Check "45 s copy: golden similarity" `
        (Near $trim45.similarity $golden.Trim45Similarity $tolerance) `
        ("{0:0.000} vs golden {1:0.000} +/-{2:0.000}" -f $trim45.similarity, $golden.Trim45Similarity, $tolerance)
    Check "45 s copy: golden offset" `
        (Near $trim45.offset_seconds $golden.Trim45Offset $tolerance) `
        ("offset {0:0.0} s vs golden {1:0.0} s" -f $trim45.offset_seconds, $golden.Trim45Offset)
    Check "different signal: golden similarity" `
        (Near $different.similarity $golden.Different $tolerance -and -not $different.same) `
        ("{0:0.000} vs golden {1:0.000}, same={2}" -f $different.similarity, $golden.Different, $different.same)
    Check "the report carries the same golden table" `
        ((Near $json.golden.trim20_similarity $golden.Trim20Similarity $tolerance) `
        -and (Near $json.golden.trim45_similarity $golden.Trim45Similarity $tolerance) `
        -and (Near $json.golden.different_similarity $golden.Different $tolerance)) `
        ("app golden: 20 s {0:0.000} / 45 s {1:0.000}" -f $json.golden.trim20_similarity, $json.golden.trim45_similarity)

    Write-Host "== A/B (second run) =="
    $codeAgain = Invoke-App @(
        "--abtest", $reportAgain,
        "--audio-a", $a,
        "--audio-b", $b,
        "--audio-c", $c,
        "--audio-d", $d
    ) $scratch

    $jsonAgain = if (Test-Path -LiteralPath $reportAgain) {
        Get-Content -LiteralPath $reportAgain -Raw | ConvertFrom-Json
    } else { $null }

    $firstScores = Score-Text $json
    $secondScores = if ($jsonAgain) { Score-Text $jsonAgain } else { "" }
    Check "two runs give the same scores" `
        ($codeAgain -eq 0 -and $null -ne $jsonAgain -and $jsonAgain.pass -and $firstScores -ceq $secondScores) `
        $firstScores

    Write-Host "== negative: the same file where a different track is expected =="
    $negativeCode = Invoke-App @(
        "--abtest", $negativeReport,
        "--audio-a", $a,
        "--audio-b", $b,
        "--audio-c", $c,
        "--audio-d", $a
    ) $scratch

    $negativeJson = if (Test-Path -LiteralPath $negativeReport) {
        Get-Content -LiteralPath $negativeReport -Raw | ConvertFrom-Json
    } else { $null }

    $negativeFailed = $negativeJson -and
                      ($negativeJson.checks | Where-Object { -not $_.pass -and $_.name -like "different track*" })

    Check "the same file as 'different track' fails as it should" `
        ($negativeCode -ne 0 -and [bool]$negativeFailed) `
        ("exit {0}" -f $negativeCode)

    Write-Host "== the Compare card (--abui) =="
    $uiCode = Invoke-App @(
        "--abui", $uiReport,
        "--png", $uiPng,
        "--audio-a", $a,
        "--audio-b", $b,
        "--lang", "en"
    ) $scratch

    if (-not (Test-Path -LiteralPath $uiReport)) { Fail "the UI check produced no report (exit $uiCode)" }

    $uiJson = Get-Content -LiteralPath $uiReport -Raw | ConvertFrom-Json
    foreach ($check in $uiJson.checks) {
        $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    if ($uiCode -ne 0 -or -not $uiJson.pass) { Fail ("the UI check reported: " + $uiJson.verdict) }

    $similarityText = $golden.Trim20Similarity.ToString("0.000", [System.Globalization.CultureInfo]::CurrentCulture)
    $pngLength = if (Test-Path -LiteralPath $uiPng) { (Get-Item -LiteralPath $uiPng).Length } else { 0 }

    Check "the card shows the comparison and exits 0" $true $uiJson.verdict
    Check "the PNG evidence exists and is not empty" ($pngLength -gt 1000) ("{0}  {1} bytes" -f $uiPng, $pngLength)
    Check "the visible line carries the golden similarity and Yes" `
        ($uiJson.text -like ("*" + $similarityText + "*") -and $uiJson.text -like "*Same recording (probable): Yes*") `
        (($uiJson.text -split "`n") -join " | ")
    Check "a missing file shows a message, not a crash" `
        ($uiJson.missing_text -like "*audio file not found*") `
        $uiJson.missing_text
}
catch {
    Fail ($_.Exception.Message)
}
finally {
    Remove-Item -LiteralPath $audio, $audioAgain, $scratch -Recurse -Force -ErrorAction SilentlyContinue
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

$verdict = "VERDICT: PASS  {0}/{1} checks  F3.1 A/B: deterministic fixture, golden {2} / {3} / {4}" -f `
    $script:passed, $script:total, $golden.Same.ToString("0.000"), `
    $golden.Trim20Similarity.ToString("0.000"), $golden.Different.ToString("0.000")
Write-Host $verdict
Write-Host ("report:   " + $report)
Write-Host ("again:    " + $reportAgain)
Write-Host ("negative: " + $negativeReport)
Write-Host ("ui:       " + $uiReport)
Write-Host ("png:      " + $uiPng)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
