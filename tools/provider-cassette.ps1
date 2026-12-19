#requires -Version 5.1
<#
    Provider cassette for the release gates.

      -Action Record   runs the 16-row resolver with WMPDARK_CASSETTE_RECORD=1, so every
                       metadata request (URL, status, reason, body, body hash) is written to
                       -Dir, then builds manifest.json.
      -Action Manifest rebuilds manifest.json from the files already in -Dir.
      -Action Verify   recomputes every body hash and compares it with the meta file and the
                       manifest; one mismatch, one missing body or one extra file fails.

    The gates then run with WMPDARK_CASSETTE_DIR only: replay serves the recorded answers and
    never opens a socket, and an unrecorded request is a FAIL, not a silent live call.

    Prints VERDICT: PASS or FAIL and exits 0 or 1.
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Record", "Manifest", "Verify")]
    [string]$Action,

    [Parameter(Mandatory = $true)]
    [string]$Dir,

    [string]$Exe = "",
    [string]$Fixture = "",
    [string]$Report = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot

if (-not [System.IO.Path]::IsPathRooted($Dir)) { $Dir = Join-Path $root $Dir }
$Dir = [System.IO.Path]::GetFullPath($Dir)

if ([string]::IsNullOrWhiteSpace($Fixture)) {
    $Fixture = Join-Path $root "tools\fixtures\a6_online_16.json"
}

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $Exe = Join-Path $root "src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe"
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Fail([string]$Message) {
    Write-Host ("VERDICT: FAIL  " + $Message)
    exit 1
}

function Write-Manifest {
    if (-not (Test-Path -LiteralPath $Dir)) { Fail ("the cassette folder is missing: " + $Dir) }

    $entries = New-Object System.Collections.Generic.List[object]

    foreach ($meta in Get-ChildItem -LiteralPath $Dir -Filter "*.meta.json" -File | Sort-Object Name) {
        $key = $meta.Name.Substring(0, $meta.Name.Length - ".meta.json".Length)
        $body = Join-Path $Dir ($key + ".body")
        if (-not (Test-Path -LiteralPath $body)) { Fail ("meta without body: " + $meta.Name) }

        $m = Get-Content -LiteralPath $meta.FullName -Raw | ConvertFrom-Json
        $entries.Add([ordered]@{
            key    = $key
            url    = [string]$m.url
            status = [int]$m.status
            reason = [string]$m.reason
            bytes  = (Get-Item -LiteralPath $body).Length
            sha256 = Get-Sha256 $body
        })
    }

    if ($entries.Count -eq 0) { Fail ("no recorded request in " + $Dir) }

    # Per host, so the report can say which providers the recording exercised. A host that
    # answered only 503 is recorded here and is never counted as exercised.
    $providers = New-Object System.Collections.Generic.List[object]
    foreach ($group in ($entries | Group-Object { ([uri]$_.url).Host } | Sort-Object Name)) {
        $statuses = [ordered]@{}
        foreach ($entry in $group.Group) {
            $key = [string]$entry.status
            if ($statuses.Contains($key)) { $statuses[$key] = [int]$statuses[$key] + 1 }
            else { $statuses[$key] = 1 }
        }

        $ok = if ($statuses.Contains("200")) { [int]$statuses["200"] } else { 0 }
        $providers.Add([ordered]@{
            host       = $group.Name
            requests   = $group.Count
            ok         = $ok
            status     = $statuses
            exercised  = ($ok -gt 0)
        })
    }

    $manifest = [ordered]@{
        created   = (Get-Date).ToString("s")
        folder    = $Dir
        requests  = $entries.Count
        providers = $providers
        entries   = $entries
    }

    $path = Join-Path $Dir "manifest.json"
    Set-Content -LiteralPath $path -Value (ConvertTo-Json $manifest -Depth 5) -Encoding UTF8
    Write-Host ("manifest: " + $path + "  (" + $entries.Count + " requests)")
}

function Test-Manifest {
    $manifestPath = Join-Path $Dir "manifest.json"
    if (-not (Test-Path -LiteralPath $manifestPath)) { Fail ("the manifest is missing: " + $manifestPath) }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $bad = 0
    $missing = 0
    $seen = New-Object System.Collections.Generic.HashSet[string]

    foreach ($entry in $manifest.entries) {
        $key = [string]$entry.key
        [void]$seen.Add($key)

        $body = Join-Path $Dir ($key + ".body")
        $metaPath = Join-Path $Dir ($key + ".meta.json")

        if (-not (Test-Path -LiteralPath $body) -or -not (Test-Path -LiteralPath $metaPath)) {
            $missing++
            Write-Host ("[FAIL] missing pair: " + $key + "  " + $entry.url)
            continue
        }

        $bytes = (Get-Item -LiteralPath $body).Length
        $hash = Get-Sha256 $body
        $m = Get-Content -LiteralPath $metaPath -Raw | ConvertFrom-Json

        if ($bytes -ne [int]$entry.bytes -or $hash -ne [string]$entry.sha256) {
            $bad++
            Write-Host ("[FAIL] body changed: " + $key + "  " + $entry.url)
        }
        elseif ($hash -ne [string]$m.sha256 -or [int]$m.status -ne [int]$entry.status) {
            $bad++
            Write-Host ("[FAIL] meta disagrees with manifest: " + $key + "  " + $entry.url)
        }
    }

    if ([int]$manifest.requests -ne $manifest.entries.Count) {
        $bad++
        Write-Host ("[FAIL] manifest header says " + $manifest.requests + ", entries = " + $manifest.entries.Count)
    }

    foreach ($body in Get-ChildItem -LiteralPath $Dir -Filter "*.body" -File) {
        $key = $body.Name.Substring(0, $body.Name.Length - ".body".Length)
        if (-not $seen.Contains($key)) {
            $bad++
            Write-Host ("[FAIL] unlisted body: " + $body.Name)
        }
    }

    if ($bad -gt 0 -or $missing -gt 0) {
        Fail ("the cassette does not match its manifest: " + $bad + " changed, " + $missing + " missing")
    }

    $size = (Get-ChildItem -LiteralPath $Dir -File | Measure-Object -Property Length -Sum).Sum
    Write-Host ("[OK]   " + $manifest.entries.Count + " recorded requests, every body hash matches")
    Write-Host ("       manifest: " + $manifestPath)
    Write-Host ("       size:     " + [math]::Round($size / 1MB, 1) + " MB")

    $exercise = @()
    foreach ($provider in $manifest.providers) {
        $parts = @()
        foreach ($status in $provider.status.PSObject.Properties) {
            $parts += ($status.Value.ToString() + "x" + $status.Name)
        }
        $exercise += ($provider.host + ": " + ($parts -join ", "))
    }
    if ($exercise.Count -gt 0) {
        Write-Host ("       providers: " + ($exercise -join "; "))
    }

    return [int]$manifest.entries.Count
}

Write-Host ("cassette: " + $Dir)
Write-Host ("action:   " + $Action)

switch ($Action) {
    "Manifest" {
        Write-Manifest
        Write-Host ("VERDICT: PASS  manifest built for " + $Dir)
        exit 0
    }

    "Verify" {
        $count = Test-Manifest
        Write-Host ("VERDICT: PASS  " + $count + " requests verified against manifest.json")
        exit 0
    }

    "Record" {
        if (-not (Test-Path -LiteralPath $Exe)) { Fail ("the executable is missing: " + $Exe) }
        if (-not (Test-Path -LiteralPath $Fixture)) { Fail ("the fixture is missing: " + $Fixture) }

        New-Item -ItemType Directory -Force -Path $Dir | Out-Null

        if ([string]::IsNullOrWhiteSpace($Report)) {
            $Report = Join-Path $root ("reports\beta\cassette-record-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".json")
        }

        $previousDir = $env:WMPDARK_CASSETTE_DIR
        $previousRecord = $env:WMPDARK_CASSETTE_RECORD
        $env:WMPDARK_CASSETTE_DIR = $Dir
        $env:WMPDARK_CASSETTE_RECORD = "1"

        try {
            Write-Host "== recording the 16 rows from the live sources =="
            $run = Start-Process -FilePath $Exe -ArgumentList @(
                "--resolvertest", $Report,
                "--fixture", $Fixture
            ) -PassThru

            if (-not $run.WaitForExit(2400000)) {
                $run.Kill()
                Fail "the recording run did not finish within 2400 s"
            }
        }
        finally {
            if ($null -eq $previousDir) { Remove-Item Env:\WMPDARK_CASSETTE_DIR -ErrorAction SilentlyContinue }
            else { $env:WMPDARK_CASSETTE_DIR = $previousDir }

            if ($null -eq $previousRecord) { Remove-Item Env:\WMPDARK_CASSETTE_RECORD -ErrorAction SilentlyContinue }
            else { $env:WMPDARK_CASSETTE_RECORD = $previousRecord }
        }

        Write-Host ("record run exit: " + $run.ExitCode + "  report: " + $Report)

        $recorded = Get-ChildItem -LiteralPath $Dir -Filter "*.meta.json" -File
        if ($recorded.Count -eq 0) { Fail "the recording run wrote no request" }

        Write-Manifest
        $count = Test-Manifest

        Write-Host ("VERDICT: PASS  recorded " + $count + " requests from the live sources")
        Write-Host ("report: " + $Report)
        exit 0
    }
}
