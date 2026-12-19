#requires -Version 5.1
<#
    Paso 4A: data, backups and migration, measured on the real profile. Read only.

      1. protected-hashes       library.json, the .gguf and facet.csv exist and keep the
                                same SHA-256 before and after every other check.
      2. backup-chain           every library.json.*.bak parses and its Version grows
                                4 -> 12; the name, the version and the track count go
                                to the report.
      3. diagnostics-refuse     LibraryStore.Save and SettingsStore.Save ask
                                ProfileWrites.Refuse() before they write.
      4. atomic-write           FAILS while a store writes the destination file in place.
      5. corrupt-quarantine     FAILS while Load() turns a parse error into an empty
                                LibraryCache without renaming the unreadable file, or
                                renames the file on a transient read error.
      6. backup-failure-visible FAILS while Backup()'s catch is empty.
      7. corrupt-cascade        FAILS while the three conditions that lose the original
                                hold at once; the check cites the three lines.
      8. negative-control       a .bak removed from a scratch copy makes backup-chain
                                fail, so the chain check is not vacuous.

    The gate never opens a profile file for writing: it hashes, parses and copies .bak
    files into %TEMP%. The report at reports\data\data-<stamp>.json carries the checks,
    the SHA-256 values and the paths, and no settings.json and no token.

    -SyntheticChain builds a scratch profile in %TEMP% with a library.json, a small .gguf
    and the 4 -> 12 chain, and checks those. It exists for a clean machine (Paso 6);
    without it the gate measures the owner's real profile.

    A failing check must be declared in tools\data-misses.ps1:
      the failing set is exactly the declared set  -> VERDICT: PASS-WITH-DECLARED-RISKS, exit 0
      an undeclared failure, a declared id that now passes, or a changed watched file
                                                   -> VERDICT: FAIL, exit 1
#>
param(
    [string]$ProfilePath = "",
    [string]$Ledger = "",
    [switch]$KeepWork,
    [switch]$SyntheticChain
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ProfilePath)) {
    $ProfilePath = Join-Path $env:LOCALAPPDATA "WmpDark"
}
if ([string]::IsNullOrWhiteSpace($Ledger)) {
    $Ledger = Join-Path $PSScriptRoot "data-misses.ps1"
}
if (-not (Test-Path -LiteralPath $Ledger)) {
    Write-Host ("VERDICT: FAIL  the ledger is missing: " + $Ledger)
    exit 1
}

# The only ids the ledger may declare. They live here, not in the ledger, so a ledger
# cannot widen its own list: an entry with any other id is a FAIL.
$script:DataMissIds = @(
    "atomic-write",
    "corrupt-quarantine",
    "backup-failure-visible",
    "corrupt-cascade"
)

. $Ledger

$out = Join-Path $root "reports\data"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$work = Join-Path $env:TEMP ("wmpdark-data-" + $stamp)

# A scratch profile lets Paso 6 run on a clean machine: the same 4 -> 12 bar and the same
# three protected files, built here. Without the switch the owner's real profile is
# measured and its bar is unchanged. The scratch .gguf is a small file: the check compares
# bytes, it does not load the model.
$realProfile = $ProfilePath
if ($SyntheticChain) {
    $ProfilePath = Join-Path $work "profile"
    $modelsDir = Join-Path $ProfilePath "models"
    New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null

    # The owner's own library.json when there is one, so the bytes have the real shape; a
    # minimal cache on a machine that never ran the app.
    $source = Join-Path $realProfile "library.json"
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination (Join-Path $ProfilePath "library.json")
    }
    else {
        [pscustomobject]@{ Version = 13; Folders = @(); Tracks = @() } |
            ConvertTo-Json -Compress |
            Set-Content -LiteralPath (Join-Path $ProfilePath "library.json") -Encoding UTF8
    }
    [System.IO.File]::WriteAllBytes((Join-Path $modelsDir "wmpdark-scratch.gguf"), (New-Object byte[] 1024))
}

$chainDir = $ProfilePath
if ($SyntheticChain) {
    for ($v = 4; $v -le 12; $v++) {
        $name = "library.json.20260101-0000{0:00}.bak" -f $v
        [pscustomobject]@{ Version = $v; Tracks = @() } |
            ConvertTo-Json -Compress |
            Set-Content -LiteralPath (Join-Path $chainDir $name) -Encoding UTF8
    }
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

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Set-Content -Path (Join-Path $out "LAST.txt") -Value $line -Encoding UTF8
    if ($script:work -and (Test-Path -LiteralPath $script:work) -and -not $KeepWork) {
        Remove-Item -LiteralPath $script:work -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 1
}

function Get-Sha([string]$Path) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return "absent" }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Find-Line([string[]]$Lines, [string]$Pattern, [int]$From = 0) {
    for ($i = $From; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match $Pattern) { return $i }
    }
    return -1
}

<#
    Returns the 0-based indexes of the first { and its matching } at or after Start.
    Braces inside strings would confuse it; the watched methods have none.
#>
function Get-Block([string[]]$Lines, [int]$Start) {
    $open = -1
    for ($i = $Start; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match '\{') { $open = $i; break }
    }
    if ($open -lt 0) { return $null }

    $depth = 0
    for ($j = $open; $j -lt $Lines.Count; $j++) {
        $depth += ([regex]::Matches($Lines[$j], '\{')).Count
        $depth -= ([regex]::Matches($Lines[$j], '\}')).Count
        if ($depth -le 0) { return [pscustomobject]@{ start = $open; end = $j } }
    }
    return $null
}

function Get-DepthAt([string[]]$Lines, [int]$OpenLine, [int]$Target) {
    $depth = 0
    for ($i = $OpenLine; $i -lt $Target; $i++) {
        $depth += ([regex]::Matches($Lines[$i], '\{')).Count
        $depth -= ([regex]::Matches($Lines[$i], '\}')).Count
    }
    return $depth
}

function Read-Source([string]$Relative) {
    $path = Join-Path $root $Relative
    if (-not (Test-Path -LiteralPath $path)) {
        return [pscustomobject]@{ path = $path; lines = @(); sha256 = "absent" }
    }
    return [pscustomobject]@{
        path   = $path
        lines  = [System.IO.File]::ReadAllLines($path)
        sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

<#
    Reads the .bak chain in one folder. The bar is fixed here: at least one file, every
    file parses, the first Version is 4, the last is 12, and no step goes back.
#>
function Get-BackupChain([string]$Dir) {
    $files = @(Get-ChildItem -LiteralPath $Dir -Filter "library.json.*.bak" -File -ErrorAction SilentlyContinue |
        Sort-Object Name)
    $chain = New-Object System.Collections.ArrayList
    $problems = New-Object System.Collections.ArrayList

    foreach ($file in $files) {
        try {
            $json = Get-Content -LiteralPath $file.FullName -Raw -ErrorAction Stop | ConvertFrom-Json
            if (-not $json.PSObject.Properties["Version"] -or -not $json.PSObject.Properties["Tracks"]) {
                [void]$problems.Add($file.Name + " has no Version or no Tracks")
                continue
            }
            [void]$chain.Add([pscustomobject]@{
                name    = $file.Name
                version = [int]$json.Version
                tracks  = @($json.Tracks).Count
                bytes   = $file.Length
            })
        }
        catch {
            [void]$problems.Add($file.Name + " does not parse: " + $_.Exception.Message)
        }
    }

    if ($chain.Count -eq 0) {
        [void]$problems.Add("no library.json.*.bak file in the folder")
    }
    else {
        $versions = @($chain | ForEach-Object { $_.version })
        if ($versions[0] -ne 4) {
            [void]$problems.Add("the first Version is " + $versions[0] + ", expected 4")
        }
        if ($versions[$versions.Count - 1] -ne 12) {
            [void]$problems.Add("the last Version is " + $versions[$versions.Count - 1] + ", expected 12")
        }
        for ($i = 1; $i -lt $versions.Count; $i++) {
            if ($versions[$i] -lt $versions[$i - 1]) {
                [void]$problems.Add("Version goes back at " + $chain[$i].name + ": " +
                    $versions[$i - 1] + " -> " + $versions[$i])
            }
        }
    }

    $text = ($chain | ForEach-Object { $_.name + " v" + $_.version + " tracks=" + $_.tracks }) -join "; "
    return [pscustomobject]@{
        Pass     = ($problems.Count -eq 0)
        Chain    = @($chain)
        Problems = @($problems)
        Detail   = $text
    }
}

# --- the three protected files -------------------------------------------------
$libraryPath = Join-Path $ProfilePath "library.json"
$modelPath = $null
$modelDir = Join-Path $ProfilePath "models"
if (Test-Path -LiteralPath $modelDir) {
    $model = Get-ChildItem -LiteralPath $modelDir -Filter "*.gguf" -File -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -First 1
    if ($model) { $modelPath = $model.FullName }
}
$facetPath = Join-Path $root "src\WmpDark\Metadata\facet.csv"

$before = [pscustomobject]@{
    library_json = (Get-Sha $libraryPath)
    gguf         = (Get-Sha $modelPath)
    facet_csv    = (Get-Sha $facetPath)
}

# --- 1. protected-hashes -------------------------------------------------------
# The after hashes are taken at the end; the check is added below, once they exist.

# --- source under watch --------------------------------------------------------
$libIndex = Read-Source "src\WmpDark\LibraryIndex.cs"
$settingsSrc = Read-Source "src\WmpDark\Settings.cs"
$mainWindow = Read-Source "src\WmpDark\MainWindow.Library.cs"

# --- 3. diagnostics-refuse -----------------------------------------------------
function Test-RefuseBeforeWrite($Source, [string]$MethodPattern, [string]$Label) {
    $start = Find-Line $Source.lines $MethodPattern
    if ($start -lt 0) {
        return [pscustomobject]@{ pass = $false; detail = $Label + ": the method was not found" }
    }
    $block = Get-Block $Source.lines $start
    $refuse = Find-Line $Source.lines 'ProfileWrites\.Refuse\(\)' $start
    $write = Find-Line $Source.lines 'File\.WriteAllText\(' $start
    $pass = ($block -and $refuse -gt $start -and $write -gt $start -and
        $refuse -lt $write -and $refuse -le $block.end)
    return [pscustomobject]@{
        pass   = [bool]$pass
        detail = ("{0}: Refuse() at line {1}, write at line {2}" -f $Label, ($refuse + 1), ($write + 1))
    }
}
$libRefuse = Test-RefuseBeforeWrite $libIndex 'public static void Save\(LibraryCache cache\)' "LibraryIndex.cs"
$setRefuse = Test-RefuseBeforeWrite $settingsSrc 'public static void Save\(AppSettings settings\)' "Settings.cs"
Check "diagnostics-refuse" `
    ($libRefuse.pass -and $setRefuse.pass) `
    ($libRefuse.detail + "; " + $setRefuse.detail)

# --- 4. atomic-write -----------------------------------------------------------
$direct = New-Object System.Collections.ArrayList
foreach ($source in @($libIndex, $settingsSrc)) {
    for ($i = 0; $i -lt $source.lines.Count; $i++) {
        if ($source.lines[$i] -match 'File\.WriteAllText\(\s*(CacheFile|FilePath)\s*,') {
            [void]$direct.Add(([System.IO.Path]::GetFileName($source.path) + ":" + ($i + 1) +
                " " + $source.lines[$i].Trim().TrimEnd(';')))
        }
    }
}
$tmpLib = Find-Line $libIndex.lines '\.tmp' 0
$replaceLib = Find-Line $libIndex.lines 'File\.(Move|Replace)\(' 0
$tmpSet = Find-Line $settingsSrc.lines '\.tmp' 0
$replaceSet = Find-Line $settingsSrc.lines 'File\.(Move|Replace)\(' 0
$hasTmp = ($tmpLib -ge 0 -and $replaceLib -ge 0 -and $tmpSet -ge 0 -and $replaceSet -ge 0)
$atomicDetail = if ($direct.Count -gt 0) {
    "written in place: " + ($direct -join "; ") +
        "; no .tmp + replace in both stores (LibraryIndex.tmp=" + $hasTmp + ")"
}
else {
    "no store writes the destination in place; .tmp + replace present"
}
Check "atomic-write" ($direct.Count -eq 0 -and $hasTmp) $atomicDetail

# --- 5. corrupt-quarantine -----------------------------------------------------
$loadStart = Find-Line $libIndex.lines 'public static LibraryCache Load\(\)'
# Only a parse error justifies a rename, so the first catch has to name JsonException.
$loadCatch = if ($loadStart -ge 0) { Find-Line $libIndex.lines 'catch \(JsonException' $loadStart } else { -1 }
$loadCatchBlock = if ($loadCatch -ge 0) { Get-Block $libIndex.lines $loadCatch } else { $null }
$loadCatchText = if ($loadCatchBlock) {
    (($loadCatchBlock.start..$loadCatchBlock.end) | ForEach-Object { $libIndex.lines[$_] }) -join "`n"
}
else { "" }
$quarantine = ($loadCatchText -match 'Quarantine\s*\(|File\.(Move|Replace)\(|\.(corrupt|bad)-')
$returnsEmpty = ($loadCatchText -match 'new LibraryCache\(\)')

# A lock or a slow disk is not corruption: the catch after the parse catch must leave the
# file where it is, or a transient read error renames a valid catalog.
$otherCatch = if ($loadCatchBlock) { Find-Line $libIndex.lines 'catch \(Exception' ($loadCatchBlock.end + 1) } else { -1 }
$otherBlock = if ($otherCatch -ge 0) { Get-Block $libIndex.lines $otherCatch } else { $null }
$otherText = if ($otherBlock) {
    (($otherBlock.start..$otherBlock.end) | ForEach-Object { $libIndex.lines[$_] }) -join "`n"
}
else { "" }
# A rename is File.Move, File.Replace or a .corrupt/.bad name. Naming the flag
# (_quarantineBlocked) is not a rename, so "Quarantine" is not in this pattern.
$otherMoves = ($otherText -match 'File\.(Move|Replace)\(|\.corrupt|\.bad')
$otherRange = if ($otherBlock) { ($otherCatch + 1).ToString() + "-" + ($otherBlock.end + 1) } else { "none" }
$catchRange = if ($loadCatchBlock) { ($loadCatch + 1).ToString() + "-" + ($loadCatchBlock.end + 1) }
              elseif ($loadCatch -ge 0) { ($loadCatch + 1).ToString() } else { "?" }

# Leaving the file in place is not enough: while the read is failing, Save has to be
# refused too, or the next scan writes an empty catalog over the bytes it could not read.
$otherBlocks = ($otherText -match 'SaveBlocked\s*=\s*true|_quarantineBlocked\s*=\s*true')
$saveStart = Find-Line $libIndex.lines 'public static void Save\(LibraryCache cache\)'
$saveBlock = if ($saveStart -ge 0) { Get-Block $libIndex.lines $saveStart } else { $null }
$saveGuarded = $false
if ($saveBlock) {
    for ($i = $saveStart; $i -lt $saveBlock.end; $i++) {
        if ($libIndex.lines[$i] -match 'SaveBlocked|_quarantineBlocked') { $saveGuarded = $true; break }
    }
}

Check "corrupt-quarantine" ([bool]($quarantine -and -not $otherMoves -and $otherBlocks -and $saveGuarded)) `
    $(if ($otherMoves) {
        "LibraryIndex.cs:" + $otherRange + " renames the file on a transient read error"
      }
      elseif (-not $quarantine) {
        "LibraryIndex.cs:" + $catchRange + " does not quarantine the unreadable file"
      }
      elseif (-not $otherBlocks) {
        "LibraryIndex.cs:" + $otherRange + " returns an empty cache on a read error and lets Save replace the file"
      }
      elseif (-not $saveGuarded) {
        "LibraryIndex.cs: Save has no guard for the blocked read"
      }
      else {
        "LibraryIndex.cs:" + $catchRange + " quarantines a parse error; " + $otherRange +
            " keeps a read error in place and blocks Save"
      })

# --- 6. backup-failure-visible -------------------------------------------------
$backupStart = Find-Line $libIndex.lines 'public static void Backup\(\)'
# The catch may name its exception, so the pattern stops at "catch (Exception".
$backupCatch = if ($backupStart -ge 0) { Find-Line $libIndex.lines 'catch \(Exception' $backupStart } else { -1 }
$backupBlock = if ($backupCatch -ge 0) { Get-Block $libIndex.lines $backupCatch } else { $null }
$statements = @()
if ($backupBlock) {
    for ($i = ($backupCatch + 1); $i -lt $backupBlock.end; $i++) {
        $text = $libIndex.lines[$i].Trim()
        if ($text -and $text -notmatch '^(//|/\*|\*|\{|\})') {
            $statements += $text
        }
    }
}
$backupRange = if ($backupBlock) { ($backupCatch + 1).ToString() + "-" + ($backupBlock.end + 1) } else { "?" }
Check "backup-failure-visible" ([bool]($statements.Count -gt 0)) `
    $(if ($statements.Count -gt 0) {
        "LibraryIndex.cs:" + $backupRange + " reports the failure: " + ($statements[0])
      }
      else {
        "LibraryIndex.cs:" + $backupRange + " keeps only a comment in the catch: a failed .bak copy is invisible"
      })

# --- 7. corrupt-cascade --------------------------------------------------------
# (a) Load() returns 0 tracks on corruption.
$cascadeA = [bool]($returnsEmpty -and -not $quarantine)
$aLine = $loadCatch + 1

# (b) the scan only backs up when the old cache has tracks.
$countGuard = Find-Line $mainWindow.lines 'cache\.Tracks\.Count > 0' 0
$backupCall = if ($countGuard -ge 0) { Find-Line $mainWindow.lines 'LibraryStore\.Backup\(\)' $countGuard } else { -1 }
$cascadeB = ($countGuard -ge 0 -and $backupCall -gt $countGuard -and ($backupCall - $countGuard) -le 12)

# (c) FinishScan saves without a condition: the Save sits in the method body, depth 1.
$finishStart = Find-Line $mainWindow.lines 'private void FinishScan\(\)'
$finishBlock = if ($finishStart -ge 0) { Get-Block $mainWindow.lines $finishStart } else { $null }
$finishSave = if ($finishStart -ge 0) { Find-Line $mainWindow.lines 'LibraryStore\.Save\(new LibraryCache' $finishStart } else { -1 }
$cascadeC = $false
if ($finishBlock -and $finishSave -gt 0 -and $finishSave -lt $finishBlock.end) {
    $cascadeC = ((Get-DepthAt $mainWindow.lines $finishBlock.start $finishSave) -eq 1)
}

$cascade = ($cascadeA -and $cascadeB -and $cascadeC)
$cascadeDetail = if ($cascade) {
    "LibraryIndex.cs:" + $aLine + " returns 0 tracks on corruption; MainWindow.Library.cs:" +
        ($countGuard + 1) + " backs up only when Tracks.Count > 0; MainWindow.Library.cs:" +
        ($finishSave + 1) + " saves in FinishScan without a condition: the original is destroyed"
}
else {
    "one condition is broken (a=" + $cascadeA + " b=" + $cascadeB + " c=" + $cascadeC + ")"
}
Check "corrupt-cascade" (-not $cascade) $cascadeDetail

# --- 2. backup-chain -----------------------------------------------------------
$chainResult = Get-BackupChain $chainDir
$chainWhere = if ($SyntheticChain) { "synthetic " } else { "" }
Check "backup-chain" $chainResult.Pass `
    $(if ($chainResult.Pass) { $chainWhere + $chainResult.Detail }
      else { $chainWhere + ($chainResult.Problems -join "; ") })

# --- 8. negative-control -------------------------------------------------------
# The same chain check on a scratch copy without one .bak must fail. Otherwise the
# chain check passes on anything and proves nothing.
$negativeDir = Join-Path $work "negative"
New-Item -ItemType Directory -Force -Path $negativeDir | Out-Null
$backups = @(Get-ChildItem -LiteralPath $chainDir -Filter "library.json.*.bak" -File -ErrorAction SilentlyContinue |
    Sort-Object Name)
foreach ($file in $backups) {
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $negativeDir $file.Name)
}
$removed = ""
if ($backups.Count -gt 0) {
    # The newest .bak carries the 12 the chain pins at the end: without it the check
    # must fail. A middle file is not enough, and that is why the control removes the last.
    $victim = $backups[$backups.Count - 1]
    $removed = $victim.Name
    Remove-Item -LiteralPath (Join-Path $negativeDir $victim.Name) -Force
}
$scratchChain = Get-BackupChain $negativeDir
$controlPass = ($backups.Count -gt 0 -and $chainResult.Pass -and -not $scratchChain.Pass)
Check "negative-control" $controlPass `
    ("removed " + $removed + " from the scratch copy; backup-chain there: " +
     $(if ($scratchChain.Pass) { "still passes (the check is vacuous)" } else { ($scratchChain.Problems -join "; ") }))

# --- 1. protected-hashes (after) -----------------------------------------------
$after = [pscustomobject]@{
    library_json = (Get-Sha $libraryPath)
    gguf         = (Get-Sha $modelPath)
    facet_csv    = (Get-Sha $facetPath)
}
$same = ($before.library_json -eq $after.library_json) -and
        ($before.gguf -eq $after.gguf) -and
        ($before.facet_csv -eq $after.facet_csv)

# "absent" equals "absent": a run with no file compares nothing and passes for free. The
# three files must be there, in the real profile and in the scratch one alike.
$missing = @()
$changed = @()
foreach ($pair in @(
        @("library.json", $before.library_json, $after.library_json),
        @("the .gguf", $before.gguf, $after.gguf),
        @("facet.csv", $before.facet_csv, $after.facet_csv))) {
    if ($pair[2] -eq "absent") { $missing += [string]$pair[0] }
    elseif ($pair[1] -ne $pair[2]) { $changed += [string]$pair[0] }
}
$hashDetail = "library.json=" + $after.library_json + " gguf=" + $after.gguf + " facet.csv=" + $after.facet_csv +
    " identical=" + $same
if ($missing.Count -gt 0) {
    $hashDetail = "nothing to measure: " + ($missing -join ", ") + " absent in " + $ProfilePath
}
elseif ($changed.Count -gt 0) {
    $hashDetail = "changed during the run: " + ($changed -join ", ") + "; " + $hashDetail
}
Check "protected-hashes" ($same -and $missing.Count -eq 0) $hashDetail

# --- report and verdict --------------------------------------------------------
$failing = @($script:checks | Where-Object { -not $_.pass } | ForEach-Object { [string]$_.name })
$passing = @($script:checks | Where-Object { $_.pass } | ForEach-Object { [string]$_.name })
$ledgerState = Get-DataMissState -Failing $failing -Passing $passing -Root $root

$reportPath = Join-Path $out ("data-" + $stamp + ".json")

if ($ledgerState.State -eq "fail") {
    $verdict = "FAIL"
    $exitCode = 1
    $verdictLine = "VERDICT: FAIL  the failing checks are not the declared ones: " +
        ($ledgerState.Reasons -join "; ") + "  | report " + $reportPath
}
elseif ($failing.Count -gt 0) {
    $verdict = "PASS-WITH-DECLARED-RISKS"
    $exitCode = 0
    $verdictLine = "VERDICT: PASS-WITH-DECLARED-RISKS  {0}/{1} checks  declared: {2}  | report {3}" -f `
        $script:passed, $script:total, ($failing -join ", "), $reportPath
}
else {
    $verdict = "PASS"
    $exitCode = 0
    $verdictLine = "VERDICT: PASS  {0}/{1} checks  | report {2}" -f $script:passed, $script:total, $reportPath
}

$record = [pscustomobject]@{
    kind             = "verify-data"
    stamp            = $stamp
    pass             = ($script:passed -eq $script:total)
    verdict          = $verdict
    exit_code        = $exitCode
    checks           = [pscustomobject]@{ passed = $script:passed; total = $script:total }
    items            = $script:checks
    profile          = $ProfilePath
    real_profile     = $realProfile
    chain_dir        = $chainDir
    synthetic_chain  = [bool]$SyntheticChain
    library          = $libraryPath
    model            = $modelPath
    facet            = $facetPath
    hashes           = [pscustomobject]@{ before = $before; after = $after }
    backups          = @($chainResult.Chain)
    ledger           = [pscustomobject]@{
        path       = $Ledger
        state      = $ledgerState.State
        declared   = $ledgerState.Declared
        failing    = $ledgerState.Failing
        undeclared = $ledgerState.Undeclared
        reasons    = $ledgerState.Reasons
    }
    scratch          = if ($KeepWork) { $work } else { "" }
}
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reportPath -Encoding UTF8

if (-not $KeepWork) {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ("report: " + $reportPath)
Write-Host $verdictLine
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdictLine -Encoding UTF8
exit $exitCode
