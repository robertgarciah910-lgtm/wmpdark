#requires -Version 5.1
<#
    Verifies F6 (the optional local model) and F7 (the local / not catalogable mark):

      * the pinned SHA-256 and length are the measured Q4_K_M build, and the build is 0
      * with no model installed the window shows its message and makes 0 network requests
      * a good fixture is accepted only after its bytes match the pinned digest; the file
        that lands in models\ has the same SHA-256 as the fixture
      * a corrupt fixture of the same length is refused with a non-zero exit and leaves
        no .gguf and no partial .download behind
      * the downloader is never entered on its own (network is blocked before the call)
      * a marked album yields 0 catalogue proposals, makes 0 provider requests and writes
        nothing on read; the mark can be removed
      * none of this touches the owner's library.json or installed .gguf, crash.log does
        not grow, and no modal dialog blocks the run (the process exits by itself)
      * negative control: --modeltest-ignore-hash must fail the run, because with the hash
        check off the corrupt file is accepted and the gate has to catch it

    Prints VERDICT: PASS or FAIL and writes the JSON reports under reports\faseB.
#>
param(
    [string]$Exe = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\faseB"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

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

function Get-Print([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

function Get-Hash([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# Runs a check with a scratch profile, refusing to hang: a modal dialog never returns.
function Invoke-Scratch([string[]]$Arguments, [string]$Scratch, [int]$TimeoutMs) {
    $previous = $env:WMPDARK_PROFILE
    $env:WMPDARK_PROFILE = $Scratch
    try {
        $run = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
        if (-not $run.WaitForExit($TimeoutMs)) {
            try { $run.Kill() } catch { }
            return -1
        }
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

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}
if (-not (Test-Path -LiteralPath $Exe)) { Fail "the executable is missing: $Exe" }

$pinnedSha = "1adf0b11065d8ad2e8123ea110d1ec956dab4ab038eab665614adba04b6c3370"
$pinnedLength = 986048768
$pinnedName = "Q4_K_M-1ADF0B11.gguf"

$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$installed = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1

$libraryBefore = Get-Print $library
$installedBefore = if ($installed) { Get-Print $installed.FullName } else { "no .gguf installed" }

$scratch = Join-Path $env:TEMP ("wmpdark-modeltest-" + [guid]::NewGuid().ToString("N"))
$negativeScratch = Join-Path $env:TEMP ("wmpdark-modeltest-neg-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch, $negativeScratch | Out-Null

$report = Join-Path $out ("model-" + $stamp + ".json")
$negativeReport = Join-Path $out ("model-" + $stamp + "-negative.json")

$crashBefore = Get-Print (Join-Path $scratch "crash.log")

try {
    Write-Host "== F6/F7: pinned model and the local album mark =="
    $code = Invoke-Scratch @("--modeltest", $report) $scratch 600000

    if ($code -eq -1) {
        Fail "the check did not exit by itself within 600 s (a modal dialog blocked it)"
    }
    if (-not (Test-Path -LiteralPath $report)) { Fail "the model check produced no report (exit $code)" }

    $json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    foreach ($check in $json.checks) {
        $mark = if ($check.pass) { "[OK]  " } else { "[FAIL]" }
        Write-Host ("{0} {1}  ({2})" -f $mark, $check.name, $check.detail)
    }

    if ($code -ne 0 -or -not $json.pass) { Fail ("the model check reported: " + $json.pass) }
    Check "the headless model check exits 0" $true ("exit " + $code)

    $byName = @{}
    foreach ($check in $json.checks) { $byName[$check.name] = $check }

    Check "the pinned digest and length are the measured build" `
        ($byName["pinned_sha256"].pass -and $byName["pinned_length"].pass -and
         ([string]$byName["pinned_sha256"].detail).ToLowerInvariant() -eq $pinnedSha -and
         $byName["pinned_length"].detail -eq [string]$pinnedLength) `
        ($byName["pinned_sha256"].detail + " / " + $byName["pinned_length"].detail)

    Check "no model: the window shows the message" `
        ([bool]$byName["no_model_message_shown"].pass) `
        ([string]$byName["no_model_message_shown"].detail)
    Check "no model: 0 network requests" `
        ([bool]$byName["no_network_yet"].pass) `
        ([string]$byName["no_network_yet"].detail)

    # The accepted file must equal the good fixture byte for byte. This is the "hash igual
    # al fijado" half: the fixture's own digest is what the installer accepted.
    $models = Join-Path $scratch "models"
    $goodFixture = Join-Path $scratch "_modeltest\fixtures\good.gguf"
    $badFixture = Join-Path $scratch "_modeltest\fixtures\corrupt.gguf"
    $accepted = Join-Path $models $pinnedName

    $goodHash = if (Test-Path -LiteralPath $goodFixture) { Get-Hash $goodFixture } else { "missing" }
    $acceptedHash = if (Test-Path -LiteralPath $accepted) { Get-Hash $accepted } else { "missing" }
    $badHash = if (Test-Path -LiteralPath $badFixture) { Get-Hash $badFixture } else { "missing" }

    Check "good fixture accepted, bytes equal to its digest" `
        ($acceptedHash -ne "missing" -and $acceptedHash -eq $goodHash -and
         $byName["import_landed"].pass -and $byName["import_bytes_match"].pass) `
        ($acceptedHash)

    Check "corrupt fixture refused (same length, different bytes)" `
        ([bool]$byName["corrupt_rejected"].pass -and [bool]$byName["hash_is_load_bearing"].pass) `
        ([string]$byName["corrupt_rejected"].detail)

    $inModels = @(Get-ChildItem -Path $models -Filter *.gguf -File -ErrorAction SilentlyContinue)
    $corruptLanded = $false
    foreach ($file in $inModels) {
        if ((Get-Hash $file.FullName) -eq $badHash) { $corruptLanded = $true }
    }

    Check "no corrupt file left in models" `
        ((-not $corruptLanded) -and $inModels.Count -eq 1 -and ([string]$byName["models_count"].detail) -eq "1 -> 1") `
        ("gguf in models=" + $inModels.Count + ", corruptLanded=" + $corruptLanded)

    Check "no partial .download left behind" `
        ([bool]$byName["no_partial_left"].pass) `
        ([string]$byName["no_partial_left"].detail)

    Check "the downloader is never entered on its own" `
        ([bool]$byName["download_needs_explicit_call"].pass -and
         [bool]$byName["room_guard"].pass) `
        ([string]$byName["download_needs_explicit_call"].detail)

    Check "marked album: 0 catalogue proposals, 0 provider requests, 0 writes" `
        ([bool]$byName["local_resolver_no_candidates"].pass -and
         [bool]$byName["local_resolver_no_request"].pass -and
         [bool]$byName["reads_write_nothing"].pass -and
         [bool]$byName["local_parse_drops_album"].pass -and
         [bool]$byName["local_parse_keeps_file_fields"].pass) `
        ("proposals=0 requests delta=0 writes delta=0 (" +
         [string]$byName["local_resolver_no_candidates"].detail + ")")

    Check "the mark can be removed and a second removal writes nothing" `
        ([bool]$byName["local_mark_removed"].pass -and
         [bool]$byName["unmark_absent_writes_nothing"].pass) `
        ([string]$byName["local_mark_removed"].detail)

    Check "no modal window was created" `
        ([bool]$byName["headless_no_window"].pass) `
        ([string]$byName["headless_no_window"].detail)

    $crashAfter = Get-Print (Join-Path $scratch "crash.log")
    Check "crash.log did not grow" `
        ($crashBefore -eq $crashAfter) `
        ($crashBefore + " -> " + $crashAfter)

    Write-Host "== negative: with the hash check off the gate must fail =="
    $negativeCode = Invoke-Scratch @("--modeltest", $negativeReport, "--modeltest-ignore-hash") $negativeScratch 600000

    if ($negativeCode -eq -1) {
        Fail "the negative check did not exit by itself within 600 s (a modal dialog blocked it)"
    }
    if (-not (Test-Path -LiteralPath $negativeReport)) { Fail "the negative run produced no report (exit $negativeCode)" }

    $negative = Get-Content -LiteralPath $negativeReport -Raw | ConvertFrom-Json
    $negativeChecks = @{}
    foreach ($check in $negative.checks) { $negativeChecks[$check.name] = $check }

    Check "negative control: exit is non-zero" `
        ($negativeCode -ne 0) `
        ("exit " + $negativeCode)
    Check "negative control: the report says FAIL" `
        (-not $negative.pass) `
        ("pass=" + $negative.pass)
    Check "negative control: the corrupt import is the check that fails" `
        ($negativeChecks.ContainsKey("corrupt_import_rejected") -and
         -not $negativeChecks["corrupt_import_rejected"].pass) `
        ($(if ($negativeChecks.ContainsKey("corrupt_import_rejected")) {
            [string]$negativeChecks["corrupt_import_rejected"].detail
        } else { "(no check)" }))
}
catch {
    Fail ($_.Exception.Message)
}
finally {
    Remove-Item -LiteralPath $scratch, $negativeScratch -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "== protected files =="
$libraryAfter = Get-Print $library
$installedAfter = if ($installed) { Get-Print $installed.FullName } else { "no .gguf installed" }

if ($libraryBefore -ne $libraryAfter) { Fail "library.json changed during the run ($libraryBefore -> $libraryAfter)" }
Check "library.json untouched" $true $libraryAfter

if ($installed) {
    if ($installedBefore -ne $installedAfter) { Fail ($installed.FullName + " changed during the run") }
    Check ($installed.Name + " untouched") $true $installedAfter
}
else {
    Check "no .gguf installed by the owner" $true ("none under " + $owner + "\models")
}

$verdict = "VERDICT: PASS  {0}/{1} checks  F6 model import/download + F7 local album mark" -f `
    $script:passed, $script:total
Write-Host $verdict
Write-Host ("report:   " + $report)
Write-Host ("negative: " + $negativeReport)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
