#requires -Version 5.1
<#
    Per-row comparison for the beta baseline. It compares the accepted 16-row table with a
    new resolver report, row by row, and never by aggregate: a 12/16 can hide one row going
    down while another goes up.

      -Before  the accepted a6 report (resolver.detail, with the first six candidates per row)
      -After   a --resolvertest report (detail, with candidate_order per row)

    Outcome per row: edition_confirmed, recording_only, best_source, best_album,
    expected_album, expected_match. Order: the first six candidates (source, album,
    album_match), which is the depth the accepted report kept.

    Verdict:
      PASS           no row changed
      DRIFT          only the declared row changed (-DeclaredRow, default 0087)
      UNEXPECTED     any other row changed: a regression, not drift

    Exit codes: 0 PASS, 2 DRIFT, 1 UNEXPECTED or a read error.
    Writes reports\beta\drift-<stamp>.json and .md.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Before,

    [Parameter(Mandatory = $true)]
    [string]$After,

    [string]$DeclaredRow = "0087",

    [string]$Out = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

if (-not [System.IO.Path]::IsPathRooted($Before)) { $Before = Join-Path $root $Before }
if (-not [System.IO.Path]::IsPathRooted($After)) { $After = Join-Path $root $After }
if ([string]::IsNullOrWhiteSpace($Out)) { $Out = Join-Path $root ("reports\beta\drift-" + $stamp) }

function Fail([string]$Message) {
    Write-Host ("VERDICT: FAIL  " + $Message)
    exit 1
}

foreach ($path in @($Before, $After)) {
    if (-not (Test-Path -LiteralPath $path)) { Fail ("missing report: " + $path) }
}

$beforeJson = Get-Content -LiteralPath $Before -Raw | ConvertFrom-Json
$afterJson = Get-Content -LiteralPath $After -Raw | ConvertFrom-Json

$beforeRows = if ($null -ne $beforeJson.resolver) { $beforeJson.resolver.detail } else { $beforeJson.detail }
$afterRows = $afterJson.detail

if ($null -eq $beforeRows -or $beforeRows.Count -ne 16) { Fail ("the accepted report has no 16-row detail: " + $Before) }
if ($null -eq $afterRows -or $afterRows.Count -ne 16) { Fail ("the new report has no 16-row detail: " + $After) }

function Get-CandidateOrder($row) {
    $list = if ($null -ne $row.candidate_order) { $row.candidate_order } else { $row.candidates }
    if ($null -eq $list -or $list -is [int]) { return @() }

    return @($list | ForEach-Object {
        [ordered]@{
            source = [string]$_.source
            album  = [string]$_.album
            match  = [math]::Round([double]$_.album_match, 3)
        }
    })
}

$outcomeFields = @("edition_confirmed", "recording_only", "best_source", "best_album", "expected_album")

$rows = New-Object System.Collections.Generic.List[object]
$unexpected = New-Object System.Collections.Generic.List[string]
$drift = New-Object System.Collections.Generic.List[string]
$orderMoved = New-Object System.Collections.Generic.List[string]

$beforeById = @{}
foreach ($row in $beforeRows) { $beforeById[[string]$row.id] = $row }

foreach ($nextRow in $afterRows) {
    $id = [string]$nextRow.id
    if (-not $beforeById.ContainsKey($id)) { $unexpected.Add($id + " (new row)"); continue }
    $prevRow = $beforeById[$id]

    $changed = New-Object System.Collections.Generic.List[string]
    foreach ($field in $outcomeFields) {
        $left = [string]$prevRow.$field
        $right = [string]$nextRow.$field
        if ($left -ne $right) { $changed.Add(("{0}: {1} -> {2}" -f $field, $left, $right)) }
    }

    $leftMatch = [double]$prevRow.expected_match
    $rightMatch = [double]$nextRow.expected_match
    if ([math]::Abs($leftMatch - $rightMatch) -ge 0.0005) {
        $changed.Add(("expected_match: {0} -> {1}" -f $leftMatch, $rightMatch))
    }

    $leftOrder = Get-CandidateOrder $prevRow
    $rightOrder = Get-CandidateOrder $nextRow
    $sameOrder = $true
    # The accepted report kept six candidates per row; a deeper list today is not a move.
    # Compare the depth both reports have and report the depth apart.
    $depth = [math]::Min($leftOrder.Count, $rightOrder.Count)
    for ($i = 0; $i -lt $depth; $i++) {
        if ($leftOrder[$i].source -ne $rightOrder[$i].source -or
            $leftOrder[$i].album -ne $rightOrder[$i].album -or
            [math]::Abs($leftOrder[$i].match - $rightOrder[$i].match) -ge 0.0005) {
            $sameOrder = $false
            break
        }
    }

    if ($changed.Count -gt 0) {
        if ($id -eq $DeclaredRow) { $drift.Add($id) } else { $unexpected.Add($id) }
    }
    elseif (-not $sameOrder) { $orderMoved.Add($id) }

    $rows.Add([ordered]@{
        id               = $id
        outcome_changed  = ($changed.Count -gt 0)
        changes          = @($changed)
        order_moved      = (-not $sameOrder)
        before           = [ordered]@{
            edition          = $prevRow.edition_confirmed
            recording_only   = $prevRow.recording_only
            best_source      = [string]$prevRow.best_source
            best_album       = [string]$prevRow.best_album
            expected_match   = $leftMatch
        }
        after            = [ordered]@{
            edition          = $nextRow.edition_confirmed
            recording_only   = $nextRow.recording_only
            best_source      = [string]$nextRow.best_source
            best_album       = [string]$nextRow.best_album
            expected_match   = $rightMatch
        }
        candidates_before = $leftOrder.Count
        candidates_after  = $rightOrder.Count
        depth_changed     = ($leftOrder.Count -ne $rightOrder.Count)
    })
}

# Rows the accepted table had and the new run lost.
$afterIds = @($afterRows | ForEach-Object { [string]$_.id })
foreach ($id in $beforeById.Keys) {
    if (-not ($afterIds -contains $id)) { $unexpected.Add($id + " (lost row)") }
}

$verdict = if ($unexpected.Count -gt 0) { "UNEXPECTED" }
           elseif ($drift.Count -gt 0) { "DRIFT" }
           else { "PASS" }

$report = [ordered]@{
    stamp          = $stamp
    before         = $Before
    after          = $After
    declared_row   = $DeclaredRow
    verdict        = $verdict
    changed_rows   = @($drift + $unexpected)
    drift_rows     = @($drift)
    unexpected     = @($unexpected)
    order_moved    = @($orderMoved)
    rows           = $rows
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null
Set-Content -LiteralPath ($Out + ".json") -Value (ConvertTo-Json $report -Depth 6) -Encoding UTF8

$md = New-Object System.Collections.Generic.List[string]
$md.Add("# Per-row comparison  " + $stamp)
$md.Add("")
$md.Add("- accepted: ``" + $Before + "``")
$md.Add("- current:  ``" + $After + "``")
$md.Add("- verdict:  **" + $verdict + "**")
$md.Add("- rows with a changed outcome: " + $(if ($report.changed_rows.Count) { $report.changed_rows -join ", " } else { "none" }))
$md.Add("- rows whose candidate order moved: " + $(if ($report.order_moved.Count) { $report.order_moved -join ", " } else { "none" }))
$deeper = @($rows | Where-Object { $_.depth_changed } | ForEach-Object { $_.id })
$md.Add("- rows with a deeper candidate list (report depth only): " + $(if ($deeper.Count) { $deeper -join ", " } else { "none" }))
$md.Add("")
$md.Add("| row | edition | recording | best source | expected match | order |")
$md.Add("|---|---|---|---|---|---|")
foreach ($row in $rows) {
    $mark = if ($row.outcome_changed) { "**changed**" } elseif ($row.order_moved) { "order moved" } else { "same" }
    $md.Add(("| {0} | {1} -> {2} | {3} -> {4} | {5} -> {6} | {7} -> {8} | {9} |" -f
        $row.id, $row.before.edition, $row.after.edition,
        $row.before.recording_only, $row.after.recording_only,
        $row.before.best_source, $row.after.best_source,
        $row.before.expected_match, $row.after.expected_match, $mark))
}
Set-Content -LiteralPath ($Out + ".md") -Value ($md -join [Environment]::NewLine) -Encoding UTF8

Write-Host ($md -join [Environment]::NewLine)
Write-Host ""
Write-Host ("report: " + $Out + ".md")

switch ($verdict) {
    "PASS" { Write-Host "VERDICT: PASS  no row changed"; exit 0 }
    "DRIFT" { Write-Host ("VERDICT: DRIFT  only row " + ($drift -join ", ") + " changed (declared), cause in the report"); exit 2 }
    default { Write-Host ("VERDICT: UNEXPECTED  rows changed outside the declared drift: " + ($unexpected -join ", ")); exit 1 }
}
