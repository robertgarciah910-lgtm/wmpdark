#requires -Version 5.1
<#
    Shared ledger logic for the gates (dot-source this file, do not run it).

    The reference is fixed here: 12/16 edition, 4 recording-only, 0 nothing. The
    ledger (tools/fixtures/known-misses.json) only declares the rows that are known
    to miss it, with a cause, evidence and a review date; it repeats the reference
    as a declaration, and a ledger that carries another value is a regression
    ("the ledger changed the reference (12/4/0 expected)"). The baseline records the
    ledger's SHA-256, so a changed ledger is visible and the baseline is repeated.

    The gates call Get-KnownMissState:

      reference  the reference is met and the ledger is empty            exit 0
      known      the declared rows are the only ones that moved and no
                 other check fails                                      exit 2
      regression a new failing row, a declared row that no longer moves,
                 a different cassette, or any other failing check       exit 1

    The four reference rows that are recording-only stay recording-only: only
    the declared rows are compared. A known miss never becomes a PASS; the gate
    prints "12/16 referencia, 11/16 logrado, 1 fallo conocido (0087)" and exits 2.

    The whitelist covers only the counts derived from the edition. The facet counts
    (8/16 with a real label, 8/16 sin determinar) are asserted with or without a
    ledger: a change there is a regression, exit 1.
#>

function Get-ObservedOutcome($Row) {
    if ($Row.edition_confirmed -eq $true) { return "edition" }
    if ($Row.recording_only -eq $true) { return "recording_only" }
    return "nothing"
}

function Get-ManifestSha256([string]$Cassette) {
    $path = Join-Path $Cassette "manifest.json"
    if (-not (Test-Path -LiteralPath $path)) { return "" }
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# The only failing checks a known miss may explain: the counts derived from the
# expected edition. The facet counts are never on this list: they are asserted with
# or without a ledger, so a change there is a regression.
function Test-CountCheckName([string]$Name) {
    return ($Name -match "edition confirmed|recording.only|nothing found|F4 counts")
}

function Get-ReportRows($Report) {
    if ($null -eq $Report) { return @() }
    if ($Report.PSObject.Properties["detail"] -and $Report.detail) { return @($Report.detail) }
    if ($Report.PSObject.Properties["resolver"] -and $Report.resolver -and
        $Report.resolver.PSObject.Properties["detail"] -and $Report.resolver.detail) {
        return @($Report.resolver.detail)
    }
    return @()
}

function Get-KnownMissState {
    param(
        [object]$Report,
        [string]$LedgerPath,
        [string]$Cassette
    )

    $ledger = $null
    if (Test-Path -LiteralPath $LedgerPath) {
        $ledger = Get-Content -LiteralPath $LedgerPath -Raw | ConvertFrom-Json
    }

    # The reference is fixed here and never read from the ledger: the ledger declares
    # misses, never the bar. A ledger that carries another reference is a regression.
    $referenceEdition = 12
    $referenceRecording = 4
    $referenceNothing = 0
    $declared = @()
    $referenceChanged = $false

    if ($ledger) {
        $declared = @($ledger.misses)
        if (-not $ledger.PSObject.Properties["reference"] -or -not $ledger.reference) {
            $referenceChanged = $true
        }
        elseif ([int]$ledger.reference.edition -ne $referenceEdition -or
                [int]$ledger.reference.recording_only -ne $referenceRecording -or
                [int]$ledger.reference.nothing -ne $referenceNothing) {
            $referenceChanged = $true
        }
    }

    $rows = @(Get-ReportRows $Report)
    $outcome = @{}
    foreach ($row in $rows) { $outcome[[string]$row.id] = Get-ObservedOutcome $row }

    $edition = @($rows | Where-Object { (Get-ObservedOutcome $_) -eq "edition" })
    $recording = @($rows | Where-Object { (Get-ObservedOutcome $_) -eq "recording_only" })
    $nothing = @($rows | Where-Object { (Get-ObservedOutcome $_) -eq "nothing" })

    $declaredIds = @($declared | ForEach-Object { [string]$_.id })
    $knownIds = @()
    $fixed = @()
    $moved = @()

    foreach ($miss in $declared) {
        $id = [string]$miss.id
        $observedNow = if ($outcome.ContainsKey($id)) { [string]$outcome[$id] } else { "" }

        if (-not $observedNow) {
            $moved += ($id + " is not in the report")
            continue
        }
        if ($observedNow -eq [string]$miss.observed) {
            $knownIds += $id
        }
        elseif ($observedNow -eq [string]$miss.expected) {
            $fixed += $id
        }
        else {
            $moved += ($id + " observed " + $observedNow + ", ledger says " + $miss.observed)
        }
    }

    # A row that is now nothing without a ledger entry is a brand new failure.
    $newNothing = @($rows | Where-Object {
        (Get-ObservedOutcome $_) -eq "nothing" -and $declaredIds -notcontains [string]$_.id
    } | ForEach-Object { [string]$_.id })

    $otherFailures = @()
    if ($Report -and $Report.PSObject.Properties["checks"]) {
        $otherFailures = @($Report.checks |
            Where-Object { -not $_.pass -and -not (Test-CountCheckName ([string]$_.name)) } |
            ForEach-Object { [string]$_.name })
    }

    $cassetteSha = ""
    $cassetteMatch = $true
    if ($ledger -and $Cassette) {
        $cassetteSha = Get-ManifestSha256 $Cassette
        if ($ledger.PSObject.Properties["cassette_sha"] -and $ledger.cassette_sha) {
            $cassetteMatch = ($cassetteSha -eq [string]$ledger.cassette_sha)
        }
    }

    $state = "reference"
    $reasons = New-Object System.Collections.ArrayList

    if ($rows.Count -eq 0) {
        $state = "regression"
        [void]$reasons.Add("the report has no rows")
    }
    if ($rows.Count -ne 16) {
        $state = "regression"
        [void]$reasons.Add("rows=" + $rows.Count + " (expected 16)")
    }
    if ($newNothing.Count -gt 0) {
        $state = "regression"
        [void]$reasons.Add("new failing row(s) (nothing): " + ($newNothing -join ", "))
    }
    if ($fixed.Count -gt 0) {
        $state = "regression"
        [void]$reasons.Add("ledger row(s) that now pass: " + ($fixed -join ", ") +
            " (empty the ledger and demand " + $referenceEdition + "/16)")
    }
    if ($moved.Count -gt 0) {
        $state = "regression"
        [void]$reasons.Add("ledger row(s) moved differently: " + ($moved -join "; "))
    }
    if (-not $cassetteMatch) {
        $state = "regression"
        [void]$reasons.Add("ledger cassette_sha " + $ledger.cassette_sha + " != manifest " + $cassetteSha)
    }
    if ($otherFailures.Count -gt 0) {
        $state = "regression"
        [void]$reasons.Add("other failing check(s): " + ($otherFailures -join " | "))
    }

    if ($state -ne "regression") {
        if ($declared.Count -eq 0) {
            if ($edition.Count -ne $referenceEdition) {
                $state = "regression"
                [void]$reasons.Add("no ledger and edition=" + $edition.Count +
                    " (reference " + $referenceEdition + ")")
            }
        }
        else {
            $expectedEdition = $referenceEdition
            $expectedRecording = $referenceRecording
            $expectedNothing = $referenceNothing
            foreach ($miss in $declared) {
                switch ([string]$miss.observed) {
                    "recording_only" { $expectedEdition--; $expectedRecording++ }
                    "nothing" { $expectedEdition--; $expectedNothing++ }
                }
            }

            if ($edition.Count -ne $expectedEdition -or
                $recording.Count -ne $expectedRecording -or
                $nothing.Count -ne $expectedNothing) {
                $state = "regression"
                [void]$reasons.Add("counts " + $edition.Count + "/" + $recording.Count + "/" + $nothing.Count +
                    " != declared " + $expectedEdition + "/" + $expectedRecording + "/" + $expectedNothing)
            }
            else {
                $state = "known"
            }
        }
    }

    if ($referenceChanged) {
        $state = "regression"
        [void]$reasons.Add("the ledger changed the reference (12/4/0 expected)")
    }

    $knownList = if ($knownIds.Count -gt 0) { $knownIds -join ", " } else { "(ninguno)" }
    $line = "{0}/16 referencia, {1}/16 logrado, {2} fallo{3} conocido{3} ({4})" -f `
        $referenceEdition, $edition.Count, $knownIds.Count,
        $(if ($knownIds.Count -eq 1) { "" } else { "s" }), $knownList

    return [pscustomobject]@{
        State            = $state
        Line             = $line
        Reasons          = @($reasons)
        Known            = $knownIds
        New              = $newNothing
        Fixed            = $fixed
        Moved            = $moved
        OtherFailures    = $otherFailures
        Edition          = $edition.Count
        RecordingOnly    = $recording.Count
        Nothing          = $nothing.Count
        ReferenceEdition = $referenceEdition
        CassetteSha      = $cassetteSha
        CassetteMatch    = $cassetteMatch
        Ledger           = $ledger
    }
}

# The provider line the owner asked for, built from the manifest and the replay:
# a host with no candidate in the report is "no ejercitado", whatever its status.
function Get-ProviderLine {
    param([object]$Manifest, [object[]]$Rows)

    if (-not $Manifest -or -not $Manifest.providers) { return "" }

    $candidates = @{}
    $rowCount = 0
    foreach ($row in @($Rows)) {
        if ($null -eq $row) { continue }
        $rowCount++
        $list = $null
        if ($row.PSObject.Properties["candidate_order"] -and $row.candidate_order) { $list = $row.candidate_order }
        elseif ($row.PSObject.Properties["candidates"] -and $row.candidates) { $list = $row.candidates }
        if (-not $list) { continue }
        foreach ($candidate in $list) {
            $source = [string]$candidate.source
            if (-not $source) { continue }
            if ($candidates.ContainsKey($source)) { $candidates[$source] = $candidates[$source] + 1 }
            else { $candidates[$source] = 1 }
        }
    }

    $names = @{
        "api.discogs.com"    = @("discogs", "Discogs")
        "itunes.apple.com"   = @("itunes", "iTunes")
        "api.deezer.com"     = @("deezer", "Deezer")
        "musicbrainz.org"    = @("musicbrainz", "MusicBrainz")
    }

    $exercised = @()
    $blind = @()

    foreach ($provider in $Manifest.providers) {
        $hostName = [string]$provider.host
        $label = $hostName
        $source = ""
        if ($names.ContainsKey($hostName.ToLowerInvariant())) {
            $label = $names[$hostName.ToLowerInvariant()][0]
            $source = $names[$hostName.ToLowerInvariant()][1]
        }

        $statusParts = @()
        foreach ($status in $provider.status.PSObject.Properties) {
            $statusParts += ([string]$status.Name + "x" + $status.Value)
        }
        $statusText = $statusParts -join ", "

        $cards = if ($source -and $candidates.ContainsKey($source)) { [int]$candidates[$source] } else { 0 }

        if ($rowCount -gt 0 -and $cards -eq 0) {
            $blind += ("{0}: 0 candidatos de {1} respuestas ({2})" -f $label, $provider.requests, $statusText)
        }
        else {
            $exercised += ("{0} ({1}; {2}; {3} candidatos)" -f $label, $provider.requests, $statusText, $cards)
        }
    }

    $card = ($candidates.GetEnumerator() | Sort-Object Name | ForEach-Object { $_.Name + " " + $_.Value }) -join ", "
    $line = "proveedores ejercitados: " + ($exercised -join ", ")
    if ($blind.Count -gt 0) {
        $line += "; " + ($blind -join ", ")
        $line += " (no ejercitado)"
    }
    if ($card) { $line += " | candidatos en el replay: " + $card }

    return $line
}
