#requires -Version 5.1
<#
    Builds WmpDark and verifies the two acceptance items of this pass:

      F1  the bundled Chromaprint fpcalc.exe is in the output, its SHA-256 is the pinned
          one, the licences travel with it, and a different binary fails the BUILD with a
          clear message (the negative run below exits non-zero on purpose)
      F2  the metadata mode selector: a new profile starts in search, the four modes grant
          exactly their own sources, off sends zero requests, search reaches the
          catalogue (transport blocked for the check, sent=0), audio never touches the
          catalogue, and the choice survives a save and a reload

    It also fingerprints the owner's library.json and installed .gguf before and after
    and fails if either changed. Prints VERDICT: PASS/FAIL and writes the evidence under
    reports\modes.
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\modes"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$pinned = "1fff0e00387ae96eb461f9913511e3adfd4f634cf80c67c761fc88f69027251e"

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
Write-Host "[OK]   build.cmd exited 0"

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}

if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" }

Write-Host "== F1: bundled fpcalc =="
$bundled = Join-Path (Split-Path -Parent $Exe) "fpcalc.exe"
if (-not (Test-Path -LiteralPath $bundled)) { Fail "fpcalc.exe was not copied beside the app ($bundled)" }

$bundledHash = (Get-FileHash -LiteralPath $bundled -Algorithm SHA256).Hash.ToLowerInvariant()
if ($bundledHash -ne $pinned) { Fail "fpcalc.exe hash is $bundledHash, pinned is $pinned" }
Write-Host "[OK]   fpcalc.exe beside the app, SHA-256 $bundledHash"

foreach ($licence in @("LICENSE-chromaprint.md", "LICENSE-LGPL-2.1.txt", "NOTICE.txt")) {
    $copy = Join-Path (Split-Path -Parent $Exe) $licence
    if (-not (Test-Path -LiteralPath $copy)) { Fail "$licence is not shipped beside the app" }
}
Write-Host "[OK]   Chromaprint licence and notice shipped"

Write-Host "== F1 negative: a wrong hash must fail the build =="
$negative = & dotnet build (Join-Path $root "src\WmpDark\WmpDark.csproj") -c Release -p:Platform=x64 "-p:ChromaprintFpcalcSha256=0000000000000000000000000000000000000000000000000000000000000000" 2>&1 | Out-String
$negativeCode = $LASTEXITCODE

if ($negativeCode -eq 0) { Fail "the build passed with a wrong fpcalc hash; the build gate is not running" }
if ($negative -notmatch "SHA-256 mismatch") { Fail "the build failed without the fpcalc message (exit $negativeCode)" }
Write-Host ("[OK]   wrong hash fails the build with 'SHA-256 mismatch' (exit {0})" -f $negativeCode)

Write-Host "== F2: metadata mode gate =="

# The owner's profile, not the scratch one: the point is that this run does not touch it.
$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$gguf = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1

$libraryBefore = Get-Print $library
$ggufBefore = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

$scratch = Join-Path $env:TEMP ("wmpdark-modes-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null
$report = Join-Path $out ("modes-" + $stamp + ".json")

$previousProfile = $env:WMPDARK_PROFILE
$env:WMPDARK_PROFILE = $scratch
try {
    $run = Start-Process -FilePath $Exe -ArgumentList @("--modetest", $report) -Wait -PassThru
    $modeCode = $run.ExitCode
}
finally {
    if ($null -eq $previousProfile) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
    else { $env:WMPDARK_PROFILE = $previousProfile }
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
}

if (-not (Test-Path -LiteralPath $report)) { Fail "the mode check produced no report (exit $modeCode)" }

$json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
foreach ($check in $json.checks) {
    $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
}

if ($modeCode -ne 0 -or -not $json.pass) { Fail ("the mode check reported: " + $json.verdict) }
Write-Host $json.verdict

Write-Host "== protected files =="
$libraryAfter = Get-Print $library
$ggufAfter = if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" }

if ($libraryBefore -ne $libraryAfter) { Fail "library.json changed during the run ($libraryBefore -> $libraryAfter)" }
Write-Host ("[OK]   library.json untouched  ({0})" -f $libraryAfter)

if ($gguf) {
    if ($ggufBefore -ne $ggufAfter) { Fail ($gguf.FullName + " changed during the run") }
    Write-Host ("[OK]   {0} untouched  ({1})" -f $gguf.Name, $ggufAfter)
}
else {
    Write-Host "[--]   no .gguf installed under $owner\models"
}

$verdict = "VERDICT: PASS  F1 fpcalc bundled + hash gate  |  F2 off/search/verify/audio  |  {0}" -f $json.verdict.Replace("VERDICT: ", "")
Write-Host $verdict
Write-Host ("report: " + $report)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0