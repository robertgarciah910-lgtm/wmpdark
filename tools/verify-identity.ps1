#requires -Version 5.1
<#
    Paso 1: the build's identity and version.

      * build.cmd is green and the exe carries the beta identity: ProductVersion
        1.0.0-beta.N, FileVersion 1.0.0.N, AssemblyVersion 1.0.0.0, company,
        product and copyright
      * the About payload comes from the assembly, not from a constant in a tool:
        WmpDark.exe --about <report> writes the version it reads at run time
      * the data folder is the real one (%LOCALAPPDATA%\WmpDark)
      * the license text is not empty
      * the icon is multi-resolution: the embedded resource has 16, 24, 32, 48, 64, 128
        and 256 pixel frames, and the exe icon is readable
      * the main window uses that icon (Icon="Assets/WmpDark.ico" in MainWindow.xaml)
      * --about --png renders the About window to a PNG, so the dialog is on record

    -ExpectedVersion is the negative: with 9.9.9 the version check must fail with a
    non-zero exit and name the two versions.

    Prints VERDICT: PASS or FAIL and writes the reports under reports\identity.
#>
param(
    [string]$Exe = "",
    [string]$ExpectedVersion = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot

# One source for the number: the csproj. -ExpectedVersion only exists to prove that a
# wrong number fails the gate.
if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $root "src\WmpDark\WmpDark.csproj") -Raw -Encoding UTF8
    $ExpectedVersion = ([string](@($project.Project.PropertyGroup.Version) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
}

$out = Join-Path $root "reports\identity"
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

$report = Join-Path $out ("identity-" + $stamp + ".json")
$png = Join-Path $out ("identity-" + $stamp + ".png")

# The About data is read by the app itself, from its own assembly.
Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
$run = Start-Process -FilePath $Exe -ArgumentList @("--about", $report, "--png", $png) -Wait -PassThru
if (-not (Test-Path -LiteralPath $report)) { Fail ("--about produced no report (exit " + $run.ExitCode + ")") }

$json = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
$info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Exe)

Check "--about exits 0" `
    ($run.ExitCode -eq 0 -and $json.pass -eq $true) `
    ("exit " + $run.ExitCode + ", " + $json.verdict)

Check ("ProductVersion is " + $ExpectedVersion) `
    ($info.ProductVersion -eq $ExpectedVersion) `
    $info.ProductVersion

Check "the About version is the assembly's" `
    ($json.version -eq $info.ProductVersion) `
    ("about=" + $json.version + " product=" + $info.ProductVersion)

# The beta version rule: Version 1.0.0-beta.N, FileVersion 1.0.0.N, AssemblyVersion 1.0.0.0.
# A beta with another file version cannot be ordered by an updater, so it is a failure.
$fileVersion = ""
if ($ExpectedVersion -match '^(\d+)\.(\d+)\.(\d+)-beta\.(\d+)$') {
    $fileVersion = "{0}.{1}.{2}.{3}" -f $Matches[1], $Matches[2], $Matches[3], $Matches[4]
}

Check ("FileVersion is " + $fileVersion + " and AssemblyVersion is 1.0.0.0") `
    ($fileVersion -ne "" -and $info.FileVersion -eq $fileVersion -and
     $json.assembly_version -eq "1.0.0.0" -and $json.file_version -eq $fileVersion) `
    ("assembly=" + $json.assembly_version + " file=" + $info.FileVersion)

$expectedCompany = ([string](@($project.Project.PropertyGroup.Company) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
$expectedCopyright = ([string](@($project.Project.PropertyGroup.Copyright) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()

Check "company, product and copyright are set" `
    ($info.CompanyName -eq $expectedCompany -and $info.ProductName -eq "WmpDark" -and
     $info.LegalCopyright -eq $expectedCopyright) `
    ("company=" + $info.CompanyName + " product=" + $info.ProductName + " copyright=" + $info.LegalCopyright)

Check "the About report carries the same company, product and copyright" `
    ($json.company -eq $info.CompanyName -and $json.product -eq $info.ProductName -and
     $json.copyright -eq $info.LegalCopyright) `
    ("company=" + $json.company + " product=" + $json.product)

Check "the data folder is %LOCALAPPDATA%\WmpDark" `
    ($json.data_path -eq (Join-Path $env:LOCALAPPDATA "WmpDark")) `
    $json.data_path

Check "the license declares MIT and keeps the third-party notices" `
    ($json.license -match 'MIT' -and $json.license -notmatch 'pendiente de definir' -and
     $json.license -match 'NAudio' -and $json.license -match 'TagLib#' -and
     $json.license -match 'Chromaprint' -and $json.license -match 'LGPL-2\.1') `
    $json.license

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @($json.icon_frames)
$missing = @($sizes | Where-Object { $frames -notcontains $_ })
Check "the embedded icon has all seven sizes" `
    ($missing.Count -eq 0 -and $frames.Count -eq 7) `
    ("frames=" + ($frames -join ", "))

Add-Type -AssemblyName System.Drawing
$exeIcon = [System.Drawing.Icon]::ExtractAssociatedIcon($Exe)
$exeIconOk = ($null -ne $exeIcon -and $exeIcon.Width -ge 16)
if ($exeIcon) { $exeIcon.Dispose() }
Check "the exe icon is readable" $exeIconOk "ExtractAssociatedIcon"

$mainXaml = Get-Content -LiteralPath (Join-Path $root "src\WmpDark\MainWindow.xaml") -Raw
Check "the main window uses the icon" `
    ($json.window_icon -eq "Assets/WmpDark.ico" -and $mainXaml -match 'Icon="Assets/WmpDark\.ico"') `
    $json.window_icon

$pngBytes = if (Test-Path -LiteralPath $png) { (Get-Item -LiteralPath $png).Length } else { 0 }
Check "the About window rendered to a PNG" `
    ($pngBytes -gt 1000) `
    ("{0}  {1} bytes" -f $png, $pngBytes)

$record = [pscustomobject]@{
    kind      = "verify-identity"
    stamp     = $stamp
    pass      = ($script:passed -eq $script:total) -and ($json.version -eq $ExpectedVersion)
    expected  = $ExpectedVersion
    checks    = [pscustomobject]@{
        passed = $script:passed
        total  = $script:total
    }
    exe       = $Exe
    about     = $json
    about_png = $png
}
$record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out ("identity-" + $stamp + "-summary.json")) -Encoding UTF8

if ($json.version -ne $ExpectedVersion) {
    Fail ("version " + $json.version + " != expected " + $ExpectedVersion)
}

if ($script:passed -ne $script:total) {
    Fail ("{0}/{1} checks failed" -f ($script:total - $script:passed), $script:total)
}

$verdict = "VERDICT: PASS  {0}/{1} checks  version {2}  icon 7 sizes  data {3}" -f `
    $script:passed, $script:total, $json.version, $json.data_path
Write-Host $verdict
Write-Host ("report: " + $report)
Write-Host ("png:    " + $png)
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
