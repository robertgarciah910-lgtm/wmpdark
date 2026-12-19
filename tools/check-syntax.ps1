#requires -Version 5.1
# Parses the gate scripts without running them: a typo in a string or a missing brace is a
# syntax error found here, not halfway through a 4-minute gate.
param([string[]]$Files)

$root = Split-Path -Parent $PSScriptRoot
if (-not $Files -or $Files.Count -eq 0) {
    # Every tools\*.ps1, not a hand-kept list: the list drifted and a new gate was never
    # parsed while the message still said "every script parses".
    $Files = @(Get-ChildItem -LiteralPath (Join-Path $root "tools") -Filter "*.ps1" -File |
        Sort-Object Name |
        Where-Object { $_.Name -ne "check-syntax.ps1" } |
        ForEach-Object { "tools\" + $_.Name })
}

$bad = 0
foreach ($file in $Files) {
    $path = if ([System.IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $root $file }
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$errors)
    if ($errors -and $errors.Count -gt 0) {
        $bad++
        Write-Host ("[FAIL] " + $file)
        foreach ($e in $errors) { Write-Host ("       " + $e.Message + "  (line " + $e.Extent.StartLineNumber + ")") }
    }
    else {
        Write-Host ("[OK]   " + $file)
    }
}

if ($bad -gt 0) { Write-Host ("VERDICT: FAIL  " + $bad + " file(s) do not parse"); exit 1 }
Write-Host "VERDICT: PASS  every script parses"
exit 0
