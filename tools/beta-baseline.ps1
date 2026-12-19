#requires -Version 5.1
<#
    Paso 0 of the beta plan: one green snapshot of THIS tree, before any change.

    Runs, in order: build, dotnet test, verify-modes, verify-ab, verify-facet,
    verify-resolve, verify-a6, verify-model and the delivery bundle verifier.
    For every step it records the command, the exit code, the first VERDICT line
    and the newest artifact it produced.

    Then the negative control: copies the delivery bundle to %TEMP%, flips one
    byte of a file and runs verificar-bundle.ps1. That run must exit 1 with a
    hash mismatch; if it exits 0 the gate is not measuring anything.

    Writes reports\beta\baseline-<stamp>.json and .md, plus one log per step
    under reports\beta\logs. Prints VERDICT: PASS or FAIL and exits 1 if any
    expected PASS turned into FAIL or the negative control did not fail.

    A step that exits 2 with the declared line ("N fallo conocido (id)") is
    recorded as a known miss, never as PASS: the runner then prints
    PASS-WITH-KNOWN-MISS and names those steps. Exit 1 is always a failure.
#>
param(
    [string]$Bundle = "C:\Users\adminstrators1\source\delivery\entrega",
    [switch]$SkipTests
)

# Native commands write to stderr on purpose (a failing gate); keep going and decide on
# exit codes, but never end the run without a verdict.
$ErrorActionPreference = "Continue"
trap {
    Write-Host ("VERDICT: FAIL  baseline aborted: " + $_)
    exit 1
}
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "reports\beta"
$logs = Join-Path $out "logs"
New-Item -ItemType Directory -Force -Path $out, $logs | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

# The ledger can only declare misses: its SHA-256 is recorded with the baseline, so a
# changed ledger is visible and the baseline is repeated (and noted in the report).
$ledgerPath = Join-Path $root "tools\fixtures\known-misses.json"
$ledgerSha = if (Test-Path -LiteralPath $ledgerPath) {
    (Get-FileHash -LiteralPath $ledgerPath -Algorithm SHA256).Hash.ToLowerInvariant()
}
else { "absent" }
$previousBaseline = Get-ChildItem -LiteralPath $out -Filter "baseline-*.json" -File -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending | Select-Object -First 1
$previousLedgerSha = "(no previous baseline)"
if ($previousBaseline) {
    try {
        $previousRecord = Get-Content -LiteralPath $previousBaseline.FullName -Raw | ConvertFrom-Json
        if ($previousRecord.PSObject.Properties["ledger"] -and $previousRecord.ledger) {
            $previousLedgerSha = [string]$previousRecord.ledger.sha256
        }
    }
    catch { }
}
$ledgerChanged = ($previousBaseline -and $previousLedgerSha -ne $ledgerSha)

function Get-Print([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    $item = Get-Item -LiteralPath $Path
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($hash + "|" + $item.Length + "|" + $item.LastWriteTimeUtc.Ticks)
}

function First-Verdict([string]$Text) {
    # The last VERDICT line is the gate's own. The cassette verifier prints its PASS
    # before the gate runs, so the first one is not the gate's verdict.
    $last = ""
    foreach ($line in ($Text -split "`r?`n")) {
        $t = $line.Trim()
        if ($t.StartsWith("VERDICT:")) { $last = $t }
    }
    return $last
}

function Newest-Artifact([string]$Dir, [string]$Filter, [datetime]$Since) {
    if (-not (Test-Path -LiteralPath $Dir)) { return "" }
    $file = Get-ChildItem -LiteralPath $Dir -Filter $Filter -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notlike "*ui*" -and $_.Name -notlike "*negative*" -and $_.LastWriteTime -ge $Since } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $file) { return "" }
    return $file.FullName
}

$script:steps = New-Object System.Collections.ArrayList

function Add-Step([string]$Name, [string]$Command, [int]$ExitCode, [string]$Log, [string]$Artifact) {
    $text = if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Raw } else { "" }
    $verdict = First-Verdict $text
    # exit 2 with the declared line is a known miss, not a PASS and not a failure.
    $known = ($ExitCode -eq 2 -and $text -match "fallo(s)? conocido(s)? \(")
    $step = [pscustomobject]@{
        name     = $Name
        command  = $Command
        exit     = $ExitCode
        verdict  = $verdict
        known    = $known
        artifact = $Artifact
        log      = $Log
    }
    [void]$script:steps.Add($step)
    $mark = if ($ExitCode -eq 0 -and $verdict -like "VERDICT: PASS*") { "[OK]  " }
            elseif ($known) { "[KNOWN]" } else { "[FAIL]" }
    Write-Host ("{0} {1}  exit={2}  {3}" -f $mark, $Name, $ExitCode, $verdict)
    return $step
}

function Invoke-Gate([string]$Name, [string]$Script, [string]$ReportDir, [string]$Filter) {
    Write-Host ("== " + $Name + " ==")
    $log = Join-Path $logs ($Name + "-" + $stamp + ".log")
    $started = Get-Date
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Script *>&1 |
        ForEach-Object { $_.ToString() } | Tee-Object -FilePath $log | Out-Null
    $code = $LASTEXITCODE
    $artifact = Newest-Artifact $ReportDir $Filter $started
    return (Add-Step $Name ("powershell -File " + $Script) $code $log $artifact)
}

# Protected files, before and after: the whole run must be read-only for them.
$owner = Join-Path $env:LOCALAPPDATA "WmpDark"
$library = Join-Path $owner "library.json"
$gguf = Get-ChildItem -Path (Join-Path $owner "models") -Filter *.gguf -File -ErrorAction SilentlyContinue |
    Select-Object -First 1
$facetCsv = Join-Path $root "src\WmpDark\Metadata\facet.csv"
$protectedBefore = [ordered]@{
    library_json = Get-Print $library
    facet_csv    = Get-Print $facetCsv
    gguf         = $(if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" })
}

Write-Host "== build =="
$buildLog = Join-Path $logs ("build-" + $stamp + ".log")
Push-Location $root
try {
    & (Join-Path $root "build.cmd") 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $buildLog | Out-Null
    $buildCode = $LASTEXITCODE
}
finally { Pop-Location }
$buildExe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"

$buildText = if (Test-Path -LiteralPath $buildLog) { Get-Content -LiteralPath $buildLog -Raw } else { "" }
$buildVerdict = if ($buildCode -eq 0 -and (Test-Path -LiteralPath $buildExe)) { "build OK: $buildExe" } else { "build failed" }
$buildStep = [pscustomobject]@{
    name = "build"; command = "build.cmd"; exit = $buildCode
    verdict = $buildVerdict; artifact = $buildExe; log = $buildLog
}
[void]$script:steps.Add($buildStep)
Write-Host ("{0} build  exit={1}  {2}" -f $(if ($buildCode -eq 0) { "[OK]  " } else { "[FAIL]" }), $buildCode, $buildVerdict)

Write-Host "== dotnet test =="
$testLog = Join-Path $logs ("tests-" + $stamp + ".log")
if ($SkipTests) {
    $testCode = 0
    Set-Content -LiteralPath $testLog -Value "SKIPPED by -SkipTests" -Encoding UTF8
}
else {
    Push-Location $root
    try {
        & dotnet test (Join-Path $root "src\WmpDark.Tests\WmpDark.Tests.csproj") -c Release *>&1 |
            ForEach-Object { $_.ToString() } | Tee-Object -FilePath $testLog | Out-Null
        $testCode = $LASTEXITCODE
    }
    finally { Pop-Location }
}
$testText = if (Test-Path -LiteralPath $testLog) { Get-Content -LiteralPath $testLog -Raw } else { "" }
$testLine = (($testText -split "`r?`n") | Where-Object { $_ -match "Passed!|Failed!|SKIPPED" } | Select-Object -First 1)
[void]$script:steps.Add([pscustomobject]@{
    name = "tests"; command = "dotnet test src\WmpDark.Tests\WmpDark.Tests.csproj -c Release"
    exit = $testCode; verdict = $(if ($testLine) { $testLine.Trim() } else { "no summary line" })
    artifact = (Join-Path $root "src\WmpDark.Tests\bin"); log = $testLog
})
Write-Host ("{0} tests  exit={1}  {2}" -f $(if ($testCode -eq 0) { "[OK]  " } else { "[FAIL]" }), $testCode, $testLine)

$gates = @(
    @{ Name = "modes";   Script = (Join-Path $root "tools\verify-modes.ps1");   Dir = (Join-Path $root "reports\modes");   Filter = "modes-*.json" },
    @{ Name = "ab";      Script = (Join-Path $root "tools\verify-ab.ps1");      Dir = (Join-Path $root "reports\ab");      Filter = "ab-*.json" },
    @{ Name = "facet";   Script = (Join-Path $root "tools\verify-facet.ps1");   Dir = (Join-Path $root "reports\facet");   Filter = "facet-*.json" },
    @{ Name = "resolve"; Script = (Join-Path $root "tools\verify-resolve.ps1"); Dir = (Join-Path $root "reports\resolve"); Filter = "resolve-*.json" },
    @{ Name = "a6";      Script = (Join-Path $root "tools\verify-a6.ps1");      Dir = (Join-Path $root "reports\a6");      Filter = "a6-*.json" },
    @{ Name = "model";   Script = (Join-Path $root "tools\verify-model.ps1");   Dir = (Join-Path $root "reports\faseB");   Filter = "*.json" }
)
foreach ($gate in $gates) {
    if (-not (Test-Path -LiteralPath $gate.Script)) {
        Add-Step $gate.Name ("powershell -File " + $gate.Script) 1 "" "" | Out-Null
        continue
    }
    Invoke-Gate $gate.Name $gate.Script $gate.Dir $gate.Filter | Out-Null
}

Write-Host "== bundle =="
$bundleScript = Join-Path $Bundle "verificar-bundle.ps1"
$bundleLog = Join-Path $logs ("bundle-" + $stamp + ".log")
if (-not (Test-Path -LiteralPath $bundleScript)) {
    Set-Content -LiteralPath $bundleLog -Value ("verifier not found: " + $bundleScript) -Encoding UTF8
    Add-Step "bundle" ("powershell -File " + $bundleScript) 1 $bundleLog "" | Out-Null
}
else {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bundleScript *>&1 |
        ForEach-Object { $_.ToString() } | Tee-Object -FilePath $bundleLog | Out-Null
    $bundleCode = $LASTEXITCODE
    Add-Step "bundle" ("powershell -File " + $bundleScript) $bundleCode $bundleLog (Join-Path $Bundle "SHA256SUMS.txt") | Out-Null
}

Write-Host "== negative control: one altered byte must fail the bundle verifier =="
$ctlDir = Join-Path $env:TEMP ("wmpdark-bundle-control-" + [guid]::NewGuid().ToString("N"))
$ctlLog = Join-Path $logs ("bundle-negative-" + $stamp + ".log")
$ctlOk = $false
$ctlDetail = ""
try {
    Copy-Item -LiteralPath $Bundle -Destination $ctlDir -Recurse -Force
    $target = Join-Path $ctlDir "WmpDark-1.0.0-win-x64\WmpDark.exe"
    if (-not (Test-Path -LiteralPath $target)) { throw ("control target missing: " + $target) }

    $stream = [System.IO.File]::Open($target, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $pos = [int64](($stream.Length / 2) - ($stream.Length / 2) % 4096 + 1024)
        $stream.Position = $pos
        $b = $stream.ReadByte()
        $stream.Position = $pos
        $stream.WriteByte([byte]($b -bxor 0x01))
    }
    finally { $stream.Dispose() }

    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $ctlDir "verificar-bundle.ps1") *>&1 |
        ForEach-Object { $_.ToString() } | Tee-Object -FilePath $ctlLog | Out-Null
    $ctlCode = $LASTEXITCODE
    $ctlText = if (Test-Path -LiteralPath $ctlLog) { Get-Content -LiteralPath $ctlLog -Raw } else { "" }
    $mismatch = ($ctlText -match "hash mismatch: WmpDark-1\.0\.0-win-x64/WmpDark\.exe")
    $ctlOk = ($ctlCode -eq 1 -and $mismatch)
    $ctlDetail = ("exit={0} hashMismatchDetected={1} verdict={2}" -f $ctlCode, $mismatch, (First-Verdict $ctlText))
}
catch {
    $ctlDetail = $_.Exception.Message
}
finally {
    Remove-Item -LiteralPath $ctlDir -Recurse -Force -ErrorAction SilentlyContinue
}
$ctlMark = if ($ctlOk) { "[OK]  " } else { "[FAIL]" }
Write-Host ("{0} negative control  {1}" -f $ctlMark, $ctlDetail)

$protectedAfter = [ordered]@{
    library_json = Get-Print $library
    facet_csv    = Get-Print $facetCsv
    gguf         = $(if ($gguf) { Get-Print $gguf.FullName } else { "no .gguf installed" })
}
$protectedKept = ($protectedBefore.library_json -eq $protectedAfter.library_json) -and
                 ($protectedBefore.facet_csv -eq $protectedAfter.facet_csv) -and
                 ($protectedBefore.gguf -eq $protectedAfter.gguf)
Write-Host ("{0} protected files  library={1}" -f $(if ($protectedKept) { "[OK]  " } else { "[FAIL]" }), $protectedAfter.library_json)

$failed = @($script:steps | Where-Object {
    if ($_.name -eq "tests" -or $_.name -eq "build") { return $false }
    if ($_.known) { return $false }
    return ($_.exit -ne 0 -or $_.verdict -notlike "VERDICT: PASS*")
})
$knownSteps = @($script:steps | Where-Object { $_.known })
$pass = ($failed.Count -eq 0) -and $ctlOk -and $protectedKept -and ($buildCode -eq 0) -and ($testCode -eq 0)

$record = [pscustomobject]@{
    kind       = "beta-baseline"
    stamp      = $stamp
    machine    = [pscustomobject]@{
        os     = (Get-CimInstance Win32_OperatingSystem).Caption
        build  = (Get-CimInstance Win32_OperatingSystem).BuildNumber
        arch   = $env:PROCESSOR_ARCHITECTURE
        ps     = $PSVersionTable.PSVersion.ToString()
    }
    pass       = $pass
    ledger     = [pscustomobject]@{
        path          = $ledgerPath
        sha256        = $ledgerSha
        reference     = "12/4/0 (fixed in tools/known-misses.ps1)"
        previous_sha  = $previousLedgerSha
        changed       = $ledgerChanged
    }
    known_steps = @($knownSteps | ForEach-Object { $_.name })
    steps      = @($script:steps)
    negative_control = [pscustomobject]@{ ok = $ctlOk; detail = $ctlDetail; log = $ctlLog }
    protected_before = $protectedBefore
    protected_after  = $protectedAfter
    protected_kept   = $protectedKept
    verdict    = $(if ($pass -and $knownSteps.Count -eq 0) {
                      "VERDICT: PASS  baseline complete: $($script:steps.Count) steps green, negative control failed as expected" }
                  elseif ($pass) {
                      "VERDICT: PASS-WITH-KNOWN-MISS  baseline complete: $($script:steps.Count) steps, " +
                      "$($knownSteps.Count) with a declared known miss (" + (($knownSteps | ForEach-Object { $_.name }) -join ", ") +
                      "), negative control failed as expected" }
                  else { "VERDICT: FAIL  baseline has failing steps" })
}

$jsonPath = Join-Path $out ("baseline-" + $stamp + ".json")
$mdPath = Join-Path $out ("baseline-" + $stamp + ".md")
$record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $jsonPath -Encoding UTF8

$md = New-Object System.Collections.ArrayList
[void]$md.Add("# Baseline beta - " + $stamp)
[void]$md.Add("")
[void]$md.Add(("- Machine: " + $record.machine.os + " build " + $record.machine.build + " " + $record.machine.arch + ", PowerShell " + $record.machine.ps))
[void]$md.Add(("- Ledger: " + $ledgerSha + " (reference 12/4/0 fixed in tools/known-misses.ps1)"))
[void]$md.Add($(if ($ledgerChanged) {
    "- Ledger changed since " + $previousBaseline.Name + " (" + $previousLedgerSha + "): this baseline was repeated."
} else { "- Ledger unchanged since the previous baseline." }))
[void]$md.Add("")
[void]$md.Add('| Paso | Comando | Exit | Veredicto | Artefacto |')
[void]$md.Add('| --- | --- | --- | --- | --- |')
foreach ($s in $script:steps) {
    $bt = [string][char]96
    $cellVerdict = $s.verdict.Replace('|', '/')
    if ($s.PSObject.Properties['known'] -and $s.known) { $cellVerdict += ' **(fallo conocido declarado)**' }
    $row = '| ' + $s.name + ' | ' + $bt + $s.command + $bt + ' | ' + $s.exit + ' | ' +
           $cellVerdict + ' | ' + $bt + $s.artifact + $bt + ' |'
    [void]$md.Add($row)
}
[void]$md.Add("")
[void]$md.Add("## Control negativo del bundle")
[void]$md.Add("")
[void]$md.Add('Copia de la entrega en %TEMP%, 1 byte alterado en WmpDark-1.0.0-win-x64/WmpDark.exe.')
[void]$md.Add('')
[void]$md.Add('- Resultado esperado: exit 1 con hash mismatch.')
[void]$md.Add('- Resultado medido: ' + $ctlDetail)
[void]$md.Add('- Log: ' + $ctlLog)
[void]$md.Add("")
[void]$md.Add("## Archivos protegidos")
[void]$md.Add("")
[void]$md.Add('| Archivo | Antes | Despues | Igual |')
[void]$md.Add('| --- | --- | --- | --- |')
foreach ($key in @('library_json', 'facet_csv', 'gguf')) {
    $same = if ($protectedBefore[$key] -eq $protectedAfter[$key]) { 'si' } else { 'NO' }
    [void]$md.Add('| ' + $key + ' | ' + $protectedBefore[$key] + ' | ' + $protectedAfter[$key] + ' | ' + $same + ' |')
}
[void]$md.Add("")
[void]$md.Add($record.verdict)
Set-Content -LiteralPath $mdPath -Value ($md -join "`r`n") -Encoding UTF8

Write-Host ""
Write-Host $record.verdict
Write-Host ("json: " + $jsonPath)
Write-Host ("md:   " + $mdPath)
if ($pass) { exit 0 } else { exit 1 }
