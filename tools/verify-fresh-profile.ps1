#requires -Version 5.1
<#
    Paso 6: the same data bar on a profile this script builds, not on the owner's.

    tools\verify-data.ps1 measures the real profile. On a clean machine there is no real
    profile, and -SyntheticChain only replaces the .bak chain: the three protected files
    would be hashed as "absent", and "absent equals absent" passes for free. This script
    closes that hole by building a scratch profile that carries the same three files:

      1. library.json   copied byte for byte from the source profile
      2. models\*.gguf  copied from the source profile (the gate only hashes it)
      3. facet.csv      lives in the repository, so it is always there

    Then it runs verify-data.ps1 against that scratch profile with -SyntheticChain and
    requires protected-hashes to pass with all three files present, not absent.

    The app is run twice more, each time against a throwaway profile:

      A. a valid, small library.json: the UI indexes the scratch folder, reports
         scan=finished, and must leave library.json, settings.json, .tmp and .corrupt-*
         exactly as they were (a diagnostic never writes the profile).
      B. an unreadable library.json: the UI still starts, indexes from --roots, and must
         not rename the owner's file; diagnostics never quarantine.

    The owner's profile is only read: it is the source of the copies. Nothing is written
    back to it, and the scratch folder is removed unless -Keep is passed.

    Prints VERDICT: PASS or FAIL, the report path, and exits 0 or 1.
#>
param(
    [string]$SourceProfile = "",
    [string]$Exe = "",
    [switch]$Keep,
    [switch]$SkipApp
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($SourceProfile)) {
    $SourceProfile = Join-Path $env:LOCALAPPDATA "WmpDark"
}
if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}

$out = Join-Path $root "reports\fresh"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$work = Join-Path $env:TEMP ("wmpdark-fresh-" + $stamp)

# A terminating error before the final cleanup would leave a .gguf copy behind (1 GB); the
# trap removes the scratch folder and rethrows so the failure still reaches the caller.
trap {
    if (-not $Keep -and $work -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
    throw
}

$script:total = 0
$script:passed = 0
$script:checks = New-Object System.Collections.ArrayList

function Check([string]$Name, [bool]$Pass, [string]$Detail) {
    $mark = if ($Pass) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $Name, $Detail)
    $script:total++
    if ($Pass) { $script:passed++ }
    [void]$script:checks.Add([pscustomobject]@{ name = $Name; pass = $Pass; detail = $Detail })
}

function Get-Sha([string]$Path) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return "absent" }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# A one-second 16-bit PCM WAV, written here so the gate does not need ffmpeg on a clean
# machine. The app indexes by extension and reads the header; the bytes are valid RIFF.
function Write-Wav([string]$Path, [double]$Frequency, [int]$Milliseconds = 1000) {
    $rate = 44100
    $count = [int]($rate * $Milliseconds / 1000)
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
        $bw.Write([uint16]1)                 # PCM
        $bw.Write([uint16]1)                 # mono
        $bw.Write([uint32]$rate)
        $bw.Write([uint32]($rate * 2))       # byte rate
        $bw.Write([uint16]2)                 # block align
        $bw.Write([uint16]16)                # bits per sample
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

function Read-Report([string]$Path) {
    $text = if (Test-Path -LiteralPath $Path) { Get-Content -LiteralPath $Path -Raw } else { "" }
    return [pscustomobject]@{
        text    = $text
        tracks  = if ($text -match "trackCount=(-?\d+)") { [int]$matches[1] } else { -1 }
        folders = if ($text -match "folders=(-?\d+)") { [int]$matches[1] } else { -1 }
        scan    = if ($text -match "scan=(\w+)") { [string]$matches[1] } else { "" }
        blocked = if ($text -match "saveBlocked=(\w+)") { [string]$matches[1] } else { "" }
        quarantined = if ($text -match "quarantined=([^\r\n]+)") { [string]$matches[1].Trim() } else { "" }
        quarantineError = if ($text -match "quarantineError=([^\r\n]+)") { [string]$matches[1].Trim() } else { "" }
    }
}

function Run-App([string]$Profile, [string]$Report, [string]$Roots) {
    $previous = $env:WMPDARK_PROFILE
    $env:WMPDARK_PROFILE = $Profile

    try {
        $arguments = @("--library-ui", $Report)
        if ($Roots) { $arguments += @("--roots", $Roots) }
        $run = Start-Process -FilePath $Exe -ArgumentList $arguments -Wait -PassThru
    }
    finally {
        if ($null -eq $previous) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previous }
    }

    return $run.ExitCode
}

New-Item -ItemType Directory -Force -Path $work | Out-Null
$sourceLibrary = Join-Path $SourceProfile "library.json"
$sourceModelDir = Join-Path $SourceProfile "models"
$sourceModel = $null
if (Test-Path -LiteralPath $sourceModelDir) {
    $model = Get-ChildItem -LiteralPath $sourceModelDir -Filter "*.gguf" -File -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -First 1
    if ($model) { $sourceModel = $model.FullName }
}

# --- the scratch profile the gate measures ------------------------------------
$scratch = Join-Path $work "profile"
New-Item -ItemType Directory -Force -Path (Join-Path $scratch "models") | Out-Null

$copySeconds = 0
$modelBytes = 0
if (-not (Test-Path -LiteralPath $sourceLibrary)) {
    Check "scratch-profile" $false ("no library.json in " + $SourceProfile + ": nothing to measure")
}
elseif (-not $sourceModel) {
    Check "scratch-profile" $false ("no .gguf under " + $sourceModelDir + ": the protected bar cannot be run")
}
else {
    Copy-Item -LiteralPath $sourceLibrary -Destination (Join-Path $scratch "library.json") -Force

    $copy = [System.Diagnostics.Stopwatch]::StartNew()
    $modelCopy = Join-Path (Join-Path $scratch "models") (Split-Path $sourceModel -Leaf)
    Copy-Item -LiteralPath $sourceModel -Destination $modelCopy -Force
    $copy.Stop()

    $copySeconds = [int]$copy.Elapsed.TotalSeconds
    $modelBytes = (Get-Item -LiteralPath $modelCopy).Length
    Check "scratch-profile" ($modelBytes -eq (Get-Item -LiteralPath $sourceModel).Length) `
        ("library.json " + (Get-Item -LiteralPath (Join-Path $scratch "library.json")).Length +
         " B; .gguf " + $modelBytes + " B copied in " + $copySeconds + " s")
}

# --- the gate on the scratch profile ------------------------------------------
# verify-data rebuilds its own profile when -SyntheticChain is passed, and that profile
# carries a .gguf of 1024 zero bytes: the gate would hash a placeholder and pass for free.
# Only the .bak chain is synthetic, so it is built here and the switch stays off.
$chainBuilt = 0
if (Test-Path -LiteralPath $scratch) {
    for ($v = 4; $v -le 12; $v++) {
        $name = "library.json.20260101-0000{0:00}.bak" -f $v
        [pscustomobject]@{ Version = $v; Tracks = @() } |
            ConvertTo-Json -Compress |
            Set-Content -LiteralPath (Join-Path $scratch $name) -Encoding UTF8
        $chainBuilt++
    }
}
Check "scratch-chain" ($chainBuilt -eq 9) ("built " + $chainBuilt + " .bak files v4..v12 in the scratch profile")

$gateReport = ""
$gateExit = -1
$gate = $null
if ((Test-Path -LiteralPath (Join-Path $scratch "library.json")) -and $sourceModel -and
    @(Get-ChildItem -LiteralPath (Join-Path $scratch "models") -Filter "*.gguf" -File -ErrorAction SilentlyContinue).Count -gt 0) {

    $gateOutput = & powershell -NoProfile -ExecutionPolicy Bypass `
        -File (Join-Path $PSScriptRoot "verify-data.ps1") `
        -ProfilePath $scratch 2>&1
    $gateExit = $LASTEXITCODE

    # The report path comes from this run's own output: reports\data can receive another
    # gate's report while this one is running.
    $gateText = (@($gateOutput) | ForEach-Object { $_.ToString() }) -join "`n"
    $gatePath = if ($gateText -match "report:\s*(.+?\.json)") { $matches[1].Trim() } else { "" }
    if ($gatePath -and (Test-Path -LiteralPath $gatePath)) {
        $gateReport = Join-Path $out ("fresh-gate-" + $stamp + ".json")
        Copy-Item -LiteralPath $gatePath -Destination $gateReport -Force
        $gate = Get-Content -LiteralPath $gateReport -Raw -Encoding UTF8 | ConvertFrom-Json
    }

    $protected = if ($gate) { @($gate.items | Where-Object { $_.name -eq "protected-hashes" })[0] } else { $null }
    $detail = if ($protected) { [string]$protected.detail } else { "" }

    # Same bytes on both sides: the gate must report the hashes of these exact files, not
    # a placeholder and not the word "absent".
    $expectedLibrary = Get-Sha (Join-Path $scratch "library.json")
    $expectedModel = Get-Sha $sourceModel
    $expectedFacet = Get-Sha (Join-Path $root "src\WmpDark\Metadata\facet.csv")
    $sawLibrary = if ($detail -match "library\.json=([0-9a-f]{64})") { $matches[1] } else { "" }
    $sawModel = if ($detail -match "gguf=([0-9a-f]{64})") { $matches[1] } else { "" }
    $sawFacet = if ($detail -match "facet\.csv=([0-9a-f]{64})") { $matches[1] } else { "" }
    $sameBytes = ($sawLibrary -eq $expectedLibrary) -and ($sawModel -eq $expectedModel) -and
                 ($sawFacet -eq $expectedFacet)

    Check "gate-on-scratch" ([bool]($gateExit -eq 0 -and $gate -and $gate.pass -and
        $protected -and $protected.pass -and $sameBytes)) `
        ("verify-data -ProfilePath scratch exit=" + $gateExit +
         " verdict=" + $(if ($gate) { $gate.verdict } else { "?" }) +
         " checks=" + $(if ($gate) { $gate.checks.passed.ToString() + "/" + $gate.checks.total } else { "?" }) +
         " protected=" + $(if ($protected) { $protected.pass } else { "?" }) +
         " hashesMatch=" + $sameBytes + " " + $detail)
}
else {
    Check "gate-on-scratch" $false "the scratch profile is incomplete"
}

# --- A. a valid catalog is read and left alone --------------------------------
if (-not $SkipApp) {
    $media = Join-Path $work "media"
    New-Item -ItemType Directory -Force -Path $media | Out-Null
    $appProfile = Join-Path $work "app-valid"
    New-Item -ItemType Directory -Force -Path $appProfile | Out-Null

    Write-Wav (Join-Path $media "fresh-a.wav") 440
    Write-Wav (Join-Path $media "fresh-b.wav") 660

    $version = 13
    if (Test-Path -LiteralPath $sourceLibrary) {
        try {
            $real = Get-Content -LiteralPath $sourceLibrary -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($real.PSObject.Properties["Version"]) { $version = [int]$real.Version }
        }
        catch { }
    }
    [pscustomobject]@{ Version = $version; Tracks = @(); Folders = @($media) } |
        ConvertTo-Json -Compress |
        Set-Content -LiteralPath (Join-Path $appProfile "library.json") -Encoding UTF8
    $before = Get-Sha (Join-Path $appProfile "library.json")

    $report = Join-Path $out ("fresh-app-" + $stamp + ".txt")
    $appExit = Run-App $appProfile $report ""
    $app = Read-Report $report

    $after = Get-Sha (Join-Path $appProfile "library.json")
    $tmp = @(Get-ChildItem -LiteralPath $appProfile -Filter "*.tmp" -File -ErrorAction SilentlyContinue).Count
    $corrupt = @(Get-ChildItem -LiteralPath $appProfile -Filter "library.json.corrupt-*" -File -ErrorAction SilentlyContinue).Count
    $settings = Test-Path -LiteralPath (Join-Path $appProfile "settings.json")

    $appOk = ($appExit -eq 0) -and ($app.tracks -eq 2) -and ($app.folders -eq 1) -and
             ($app.scan -eq "finished") -and ($app.blocked -eq "no") -and
             ($app.quarantined -eq "none") -and ($before -eq $after) -and
             ($tmp -eq 0) -and ($corrupt -eq 0) -and (-not $settings)
    # -f binds tighter than +: without these outer parentheses fields 0..5 stay literal.
    $appDetail = ("exit={0} tracks={1} folders={2} scan={3} saveBlocked={4} quarantined={5} " +
                  "library kept={6} tmp={7} corrupt={8} settings.json written={9}") -f
        $appExit, $app.tracks, $app.folders, $app.scan, $app.blocked, $app.quarantined,
        ($before -eq $after), $tmp, $corrupt, $settings

    Check "valid-profile-read-only" $appOk $appDetail

    # --- B. an unreadable catalog is not renamed by a diagnostic --------------
    $badProfile = Join-Path $work "app-corrupt"
    New-Item -ItemType Directory -Force -Path $badProfile | Out-Null
    $bad = Join-Path $badProfile "library.json"
    Set-Content -LiteralPath $bad -Value '{ not json' -Encoding UTF8 -NoNewline
    $badBefore = Get-Sha $bad

    $badReport = Join-Path $out ("fresh-app-corrupt-" + $stamp + ".txt")
    $badExit = Run-App $badProfile $badReport $media
    $badApp = Read-Report $badReport

    $badAfter = Get-Sha $bad
    $badCorrupt = @(Get-ChildItem -LiteralPath $badProfile -Filter "library.json.corrupt-*" -File -ErrorAction SilentlyContinue).Count
    $badTmp = @(Get-ChildItem -LiteralPath $badProfile -Filter "*.tmp" -File -ErrorAction SilentlyContinue).Count

    # A diagnostic refuses the quarantine on purpose: the owner's file must keep its name
    # and its bytes even when it does not parse.
    $badOk = ($badExit -eq 0) -and ($badApp.tracks -eq 2) -and ($badApp.scan -eq "finished") -and
             ($badApp.quarantined -eq "none") -and ($badApp.quarantineError -eq "none") -and
             ($badBefore -eq $badAfter) -and ($badCorrupt -eq 0) -and ($badTmp -eq 0)
    Check "corrupt-profile-read-only" $badOk `
        ("exit={0} tracks={1} scan={2} quarantined={3} quarantineError={4} bytes kept={5} corrupt={6} tmp={7}" -f
         $badExit, $badApp.tracks, $badApp.scan, $badApp.quarantined, $badApp.quarantineError,
         ($badBefore -eq $badAfter), $badCorrupt, $badTmp)
}

# --- report ------------------------------------------------------------------
$verdict = if ($script:passed -eq $script:total) { "PASS" } else { "FAIL" }
$exitCode = if ($verdict -eq "PASS") { 0 } else { 1 }

$record = [pscustomobject]@{
    kind        = "verify-fresh-profile"
    stamp       = $stamp
    verdict     = $verdict
    exit_code   = $exitCode
    checks      = [pscustomobject]@{ passed = $script:passed; total = $script:total }
    items       = $script:checks
    source      = $SourceProfile
    scratch     = $work
    keep        = [bool]$Keep
    exe         = $Exe
    model_bytes = $modelBytes
    copy_seconds = $copySeconds
    gate_report = $gateReport
    gate_exit   = $gateExit
}
$reportPath = Join-Path $out ("fresh-profile-" + $stamp + ".json")
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8
Set-Content -Path (Join-Path $out "LAST.txt") -Value ("VERDICT: " + $verdict + "  " + $script:passed + "/" + $script:total + "  | report " + $reportPath) -Encoding UTF8

if (-not $Keep) {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ("report: " + $reportPath)
Write-Host ("VERDICT: " + $verdict + "  " + $script:passed + "/" + $script:total + " checks  " + $reportPath)
exit $exitCode
