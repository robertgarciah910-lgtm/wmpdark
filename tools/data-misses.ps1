#requires -Version 5.1
<#
    Declared data risks for tools\verify-data.ps1 (dot-source this file, do not run it).

    The gate holds the bar and the list of ids it knows; this file only declares the
    checks that are known to fail today. Nothing here changes a threshold: the backup
    chain (4 -> 12), the three cascade conditions and the read-only hashes live in
    verify-data.ps1. A ledger entry with an id the gate does not know is a FAIL, and a
    declared check that starts to pass is a FAIL too: the entry must go, with the same
    review that closed it.

    Every entry names the watched .cs file, the cited line, the SHA-256 of the whole
    file, the reviewer date and the release that must fix it. A moved line or an edited
    method changes the hash, so the entry cannot stay silent after the code moves.

    The list is empty since beta.2: the four risks (atomic-write, corrupt-quarantine,
    backup-failure-visible, corrupt-cascade) are fixed and the gate passes 8/8.
#>

$script:DataMisses = @()

function Get-DataMissState {
    param(
        [string[]]$Failing = @(),
        [string[]]$Passing = @(),
        [string]$Root
    )

    $reasons = New-Object System.Collections.ArrayList
    $declared = @($script:DataMisses)
    $declaredIds = @($declared | ForEach-Object { [string]$_.id })

    foreach ($id in $declaredIds) {
        if ($script:DataMissIds -notcontains $id) {
            [void]$reasons.Add("the ledger declares an id the gate does not know: " + $id)
        }
    }

    foreach ($entry in $declared) {
        $complete = $entry.PSObject.Properties["file"] -and $entry.file -and
            $entry.PSObject.Properties["line"] -and $entry.line -and
            $entry.PSObject.Properties["sha256"] -and $entry.sha256 -and
            $entry.PSObject.Properties["review_by"] -and $entry.review_by -and
            $entry.PSObject.Properties["fix_in"] -and ([string]$entry.fix_in -match '^beta\.\d+$')
        if (-not $complete) {
            [void]$reasons.Add("the entry " + $entry.id + " needs file, line, sha256, review_by and fix_in a beta release (beta.N)")
            continue
        }

        $path = Join-Path $Root ([string]$entry.file)
        if (-not (Test-Path -LiteralPath $path)) {
            [void]$reasons.Add("the watched file is gone: " + $entry.file + " (" + $entry.id + ")")
            continue
        }

        $sha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sha -ne [string]$entry.sha256) {
            [void]$reasons.Add("the watched file changed: " + $entry.file + " (" + $entry.id + "); re-review line " +
                $entry.line + " and update the sha256")
        }
    }

    $undeclared = @($Failing | Where-Object { $declaredIds -notcontains [string]$_ })
    foreach ($id in $undeclared) {
        [void]$reasons.Add("undeclared failing check: " + $id)
    }

    $fixed = @($declaredIds | Where-Object { $Passing -contains [string]$_ })
    foreach ($id in $fixed) {
        [void]$reasons.Add("declared risk no longer fails: " + $id + " (remove the entry)")
    }

    $state = if ($reasons.Count -gt 0) { "fail" }
             elseif ($Failing.Count -gt 0) { "declared" }
             else { "clean" }

    return [pscustomobject]@{
        State      = $state
        Declared   = $declaredIds
        Failing    = @($Failing)
        Passing    = @($Passing)
        Undeclared = @($undeclared)
        Fixed      = @($fixed)
        Reasons    = @($reasons)
    }
}
