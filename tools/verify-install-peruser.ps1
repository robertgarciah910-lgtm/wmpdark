#requires -Version 5.1
<#
    Per-user install gate: no administrator rights.

    It must run in a standard (non-elevated) PowerShell session and refuses when the
    token is elevated. It installs the setup with /CURRENTUSER into the real default
    per-user folder (%LOCALAPPDATA%\Programs\WmpDark) and checks:

      * all manifest payload files, hash by hash against payload-manifest.json
      * the user's Start Menu shortcut (there is no common one)
      * the HKCU uninstall entry with DisplayVersion 1.0.0-beta.N
      * zero writes in HKLM and C:\Program Files (the WmpDark entry/folder stays absent
        and the HKLM uninstall tree is compared before and after)
      * About by UI Automation shows the version
      * silent uninstall removes app, shortcut and entry and keeps the library.json
        sentinel pointed at by WMPDARK_PROFILE
      * /DELETEAPPDATA with no folder deletes nothing; with a folder deletes the
        profile's own files and keeps stems and models
      * negative control: /ALLUSERS as a standard user does not install; the real exit
        code and the setup log message are recorded, and nothing lands in HKLM,
        C:\Program Files, HKCU or the per-user folder

    Prints VERDICT: PASS or FAIL and writes reports\install\verify-install-peruser-<stamp>.json.
#>
param(
    [string]$Installer = "",
    [string]$ExpectedVersion = "",
    [string]$PayloadManifest = "",
    [switch]$KeepWork
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    $csprojPath = Join-Path $root "src\WmpDark\WmpDark.csproj"
    [xml]$project = Get-Content -LiteralPath $csprojPath -Raw
    $ExpectedVersion = ([string](@($project.Project.PropertyGroup.Version) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
    if ($ExpectedVersion -notmatch '^\d+\.\d+\.\d+-beta\.\d+$') {
        Write-Host ("VERDICT: FAIL  no Version 1.0.0-beta.N in " + $csprojPath + ": " + $ExpectedVersion)
        exit 1
    }
}

if ([string]::IsNullOrWhiteSpace($Installer)) {
    $Installer = Join-Path $root ("installer\out\WmpDark-Setup-" + $ExpectedVersion + ".exe")
}
elseif (-not [System.IO.Path]::IsPathRooted($Installer)) {
    $candidate = Join-Path $root $Installer
    if (Test-Path -LiteralPath $candidate) { $Installer = $candidate }
}

if ([string]::IsNullOrWhiteSpace($PayloadManifest)) {
    $PayloadManifest = Join-Path (Split-Path -Parent $Installer) "payload-manifest.json"
}

$out = Join-Path $root "reports\install"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

$script:total = 0
$script:passed = 0
$script:checks = New-Object System.Collections.ArrayList
$script:work = $null
$script:app = $null

function Check([string]$Name, [bool]$Pass, [string]$Detail) {
    $mark = if ($Pass) { "[OK]  " } else { "[FAIL]" }
    Write-Host ("{0} {1}  ({2})" -f $mark, $Name, $Detail)
    $script:total++
    if ($Pass) { $script:passed++ }
    [void]$script:checks.Add([pscustomobject]@{ name = $Name; pass = $Pass; detail = $Detail })
}

function Write-Record([string]$Verdict, [string]$Message) {
    $record = [pscustomobject]@{
        kind             = "verify-install-peruser"
        stamp            = $stamp
        pass             = ($Verdict -eq "PASS")
        verdict          = $Verdict
        message          = $Message
        expected_version = $ExpectedVersion
        install_mode     = "current user (HKCU)"
        elevated         = $false
        installer        = $Installer
        installer_bytes  = if (Test-Path -LiteralPath $Installer) { (Get-Item -LiteralPath $Installer).Length } else { 0 }
        payload_manifest = $PayloadManifest
        checks           = [pscustomobject]@{ passed = $script:passed; total = $script:total }
        items            = $script:checks
        allusers_negative = $script:allUsers
        work             = if ($KeepWork) { $script:work } else { "" }
    }
    $record | ConvertTo-Json -Depth 8 |
        Set-Content -LiteralPath (Join-Path $out ("verify-install-peruser-" + $stamp + ".json")) -Encoding UTF8
}

function Fail([string]$Message) {
    $line = "VERDICT: FAIL  " + $Message
    Write-Host $line
    Write-Record "FAIL" $Message
    Set-Content -LiteralPath (Join-Path $out "LAST-peruser.txt") -Value $line -Encoding UTF8
    if ($script:app) {
        $unins = Join-Path $script:app "unins000.exe"
        if (Test-Path -LiteralPath $unins) {
            try {
                Start-Process -FilePath $unins -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") -Wait | Out-Null
            }
            catch { }
        }
    }
    if ($script:work -and (Test-Path -LiteralPath $script:work) -and -not $KeepWork) {
        Remove-Item -LiteralPath $script:work -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 1
}

$script:allUsers = $null

# --- preconditions -----------------------------------------------------------
$elevated = (New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
if ($elevated) {
    Fail ("this gate must run WITHOUT elevation (it tests the per-user install); " +
          "the current token is an administrator")
}

if (-not (Test-Path -LiteralPath $Installer)) { Fail ("the installer is missing: " + $Installer) }
if (-not (Test-Path -LiteralPath $PayloadManifest)) { Fail ("the payload manifest is missing: " + $PayloadManifest) }

$guid = "{8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93}"
$uninstallName = $guid + "_is1"
$hkcuReg = "Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$hklmReg64 = "Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$hklmReg32 = "Registry::HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$localPrograms = Join-Path $env:LOCALAPPDATA "Programs\WmpDark"
$programFilesApp = Join-Path $env:ProgramFiles "WmpDark"
$userStartMenu = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\WmpDark.lnk"
$commonStartMenu = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\WmpDark.lnk"

if (Test-Path -LiteralPath $hkcuReg) {
    Fail ("a per-user WmpDark entry already exists in HKCU (" + $uninstallName + "); remove it first")
}
if (Test-Path -LiteralPath (Join-Path $localPrograms "WmpDark.exe")) {
    Fail ("a per-user WmpDark install already exists at " + $localPrograms + "; remove it first")
}
if ((Test-Path -LiteralPath $hklmReg64) -or (Test-Path -LiteralPath $hklmReg32)) {
    Fail ("an all-users WmpDark entry already exists in HKLM; this gate runs on a clean box")
}
if (Test-Path -LiteralPath $programFilesApp) {
    Fail ("C:\Program Files\WmpDark already exists; this gate runs on a clean box")
}

$script:work = Join-Path $env:TEMP ("wmpdark-peruser-" + $stamp)
$script:app = $localPrograms
New-Item -ItemType Directory -Force -Path $script:work | Out-Null

function Get-RegValue([string]$Key, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Key)) { return $null }
    try {
        $props = Get-ItemProperty -LiteralPath $Key -ErrorAction Stop
        $value = $props.PSObject.Properties[$Name]
        if ($value) { return [string]$value.Value }
    }
    catch { }
    return $null
}

function Get-HklmUninstallSnapshot {
    $parts = @()
    foreach ($base in @(
            "Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall",
            "Registry::HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")) {
        if (-not (Test-Path -LiteralPath $base)) { continue }
        foreach ($key in @(Get-ChildItem -LiteralPath $base -ErrorAction SilentlyContinue | Sort-Object PSChildName)) {
            $display = [string]$key.GetValue("DisplayName")
            $version = [string]$key.GetValue("DisplayVersion")
            $parts += ($key.PSParentPath + "|" + $key.PSChildName + "|" + $display + "|" + $version)
        }
    }
    return ($parts -join "`n")
}

function Get-LinkTarget([string]$Path) {
    $shell = New-Object -ComObject WScript.Shell
    return $shell.CreateShortcut($Path).TargetPath
}

function Wait-For([scriptblock]$Test, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Test) { return $true }
        Start-Sleep -Milliseconds 500
    }
    return [bool](& $Test)
}

function Get-ProfileHash([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return "absent" }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function New-SentinelProfile([string]$Name, [switch]$WithFiles) {
    $dir = Join-Path $script:work $Name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $library = '{"Version":13,"Tracks":[],"Folders":["C:\\Media"]}'
    [System.IO.File]::WriteAllText((Join-Path $dir "library.json"), $library,
        (New-Object System.Text.UTF8Encoding($false)))
    if ($WithFiles) {
        Set-Content -LiteralPath (Join-Path $dir "settings.json") -Value '{"Volume":0.5}' -Encoding UTF8
        Set-Content -LiteralPath (Join-Path $dir "discogs.token") -Value "blob" -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $dir "ai_endpoint.key") -Value "blob" -Encoding ASCII
        New-Item -ItemType Directory -Force -Path (Join-Path $dir "stems"), (Join-Path $dir "models") | Out-Null
        Set-Content -LiteralPath (Join-Path $dir "stems\keep.wav") -Value "stem" -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $dir "models\keep.gguf") -Value "model" -Encoding ASCII
    }
    return $dir
}

function Install-PerUser([string]$LogPath) {
    $args = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER",
              "/LANG=en", "/LOG=`"$LogPath`"")
    $proc = Start-Process -FilePath $Installer -ArgumentList $args -Wait -PassThru
    return $proc.ExitCode
}

function Uninstall-App([string]$ExtraArg, [string]$ProfileDir) {
    if ([string]::IsNullOrWhiteSpace($ProfileDir)) {
        Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
    }
    else {
        $env:WMPDARK_PROFILE = $ProfileDir
    }
    try {
        $unargs = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART")
        if (-not [string]::IsNullOrWhiteSpace($ExtraArg)) { $unargs += $ExtraArg }
        $proc = Start-Process -FilePath (Join-Path $script:app "unins000.exe") `
            -ArgumentList $unargs -Wait -PassThru
        $exeGone = Wait-For { -not (Test-Path -LiteralPath (Join-Path $script:app "WmpDark.exe")) } 120
    }
    finally {
        Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
    }
    return [pscustomobject]@{ exit = $proc.ExitCode; gone = $exeGone }
}

<#
    Clicks the About button in the running app and reads the version line.
#>
function Click-About([string]$ExePath, [string]$ProfileDir) {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes

    $AE = [System.Windows.Automation.AutomationElement]
    $base = $AE::RootElement
    $result = [pscustomobject]@{ clicked = $false; about_window = $false; version_text = ""; detail = "" }

    $previous = $env:WMPDARK_PROFILE
    $previousDotnetRoot = $env:DOTNET_ROOT
    $previousDotnetRootX64 = $env:DOTNET_ROOT_X64
    $noSharedDotnet = Join-Path $script:work "no-shared-dotnet"
    New-Item -ItemType Directory -Force -Path $noSharedDotnet | Out-Null
    $env:WMPDARK_PROFILE = $ProfileDir
    # Hide any shared .NET runtime: the self-contained installed app must still open.
    $env:DOTNET_ROOT = $noSharedDotnet
    $env:DOTNET_ROOT_X64 = $noSharedDotnet
    $process = Start-Process -FilePath $ExePath -PassThru
    try {
        $processCondition = New-Object System.Windows.Automation.PropertyCondition(
            $AE::ProcessIdProperty, $process.Id)
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, "About")
        $typeCondition = New-Object System.Windows.Automation.PropertyCondition(
            $AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
        $buttonCondition = New-Object System.Windows.Automation.AndCondition($nameCondition, $typeCondition)

        $button = $null
        $mainWindow = $null
        $deadline = (Get-Date).AddSeconds(90)
        while (-not $button -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            if ($process.HasExited) { $result.detail = "the app exited before its window appeared"; return $result }
            foreach ($window in $base.FindAll([System.Windows.Automation.TreeScope]::Children, $processCondition)) {
                $candidate = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
                if ($candidate) { $button = $candidate; $mainWindow = $window; break }
            }
        }
        if (-not $button) { $result.detail = "the About button was not found in 90 s"; return $result }

        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $result.clicked = $true

        $wanted = "Version " + $ExpectedVersion
        $deadline = (Get-Date).AddSeconds(30)
        while ($result.version_text -eq "" -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            foreach ($window in $base.FindAll([System.Windows.Automation.TreeScope]::Children, $processCondition)) {
                $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($element in $elements) {
                    if ($element.Current.Name -eq $wanted) { $result.version_text = $wanted; $result.about_window = $true; break }
                }
                if ($result.version_text -ne "") { break }
            }
        }
        if ($result.version_text -eq "") {
            $result.detail = "the About dialog did not show 'Version $ExpectedVersion' in 30 s"
        }
        return $result
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        if ($null -eq $previous) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previous }
        if ($null -eq $previousDotnetRoot) { Remove-Item Env:\DOTNET_ROOT -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT = $previousDotnetRoot }
        if ($null -eq $previousDotnetRootX64) { Remove-Item Env:\DOTNET_ROOT_X64 -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT_X64 = $previousDotnetRootX64 }
    }
}

# --- manifest and setup text -------------------------------------------------
$manifest = Get-Content -LiteralPath $PayloadManifest -Raw -Encoding UTF8 | ConvertFrom-Json
if ([string]$manifest.kind -ne "payload-manifest") { Fail ("not a payload manifest: " + [string]$manifest.kind) }
if ([string]$manifest.version -ne $ExpectedVersion) {
    Fail ("the manifest is for " + $manifest.version + ", this gate expects " + $ExpectedVersion)
}
$manifestFiles = @($manifest.files)
$expected = @{}
foreach ($entry in $manifestFiles) {
    $expected[([string]$entry.path)] = ([string]$entry.sha256).ToLowerInvariant()
}
$expectedCount = $expected.Count
$installerBytes = (Get-Item -LiteralPath $Installer).Length
$installerSha = (Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash.ToLowerInvariant()

Check "the installer matches the build manifest in bytes and SHA-256" `
    ([int64]$manifest.installer_bytes -eq [int64]$installerBytes -and
     [string]$manifest.installer_sha256 -eq $installerSha -and
     [int]$manifest.staged_files -eq $manifestFiles.Count -and
     $expectedCount -eq $manifestFiles.Count -and $manifestFiles.Count -gt 0) `
    ("bytes=" + $manifest.installer_bytes + "/" + $installerBytes +
     " sha256=" + $installerSha.Substring(0, 12) + "... files=" + $manifestFiles.Count)

$badPaths = @($manifestFiles | Where-Object {
    ([string]$_.path) -match '(^[\\/]|(^|[\\/])\.\.([\\/]|$)|^[A-Za-z]:)' -or
    ([string]$_.path) -match '\.(gguf|onnx)$' -or
    ([string]$_.sha256) -notmatch '^[0-9a-f]{64}$'
})
Check "the manifest lists only payload files, no model and no outside path" `
    ($badPaths.Count -eq 0) ("bad entries=" + $badPaths.Count + " of " + $manifestFiles.Count)

$issText = Get-Content -LiteralPath (Join-Path $root "installer\WmpDark.iss") -Raw
Check "the setup allows the per-user override (CURRENTUSER) while keeping all-users as default" `
    ($issText -match 'PrivilegesRequired=admin' -and
     $issText -match 'PrivilegesRequiredOverridesAllowed=dialog' -and
     $issText -match 'DefaultDirName=\{autopf\}\\WmpDark') `
    "admin default, per-user override enabled, default folder {autopf}\WmpDark"

# --- baseline: nothing in HKLM / Program Files ---------------------------------
$hklmBefore = Get-HklmUninstallSnapshot
Check "HKLM has no WmpDark entry and C:\Program Files\WmpDark is absent before install" `
    ((-not (Test-Path -LiteralPath $hklmReg64)) -and (-not (Test-Path -LiteralPath $hklmReg32)) -and
     (-not (Test-Path -LiteralPath $programFilesApp))) `
    ("hkcu=" + (Test-Path -LiteralPath $hkcuReg) + " hklm=" + (Test-Path -LiteralPath $hklmReg64) +
     " programfiles=" + (Test-Path -LiteralPath $programFilesApp))

# --- install with /CURRENTUSER ------------------------------------------------
$installLog = Join-Path $script:work "install-currentuser.log"
$installExit = Install-PerUser $installLog
Copy-Item -LiteralPath $installLog -Destination (Join-Path $out ("install-peruser-" + $stamp + ".log")) -Force -ErrorAction SilentlyContinue
Check "setup /CURRENTUSER /VERYSILENT exits 0" ($installExit -eq 0) ("exit " + $installExit)

$exePath = Join-Path $localPrograms "WmpDark.exe"
Check "the app lands in %LOCALAPPDATA%\Programs\WmpDark" `
    (Test-Path -LiteralPath $exePath) $exePath

$installedFiles = @()
if (Test-Path -LiteralPath $localPrograms) {
    $installedFiles = @(Get-ChildItem -LiteralPath $localPrograms -Recurse -File -ErrorAction SilentlyContinue)
}
$installedMap = @{}
foreach ($f in $installedFiles) {
    if ($f.Name -like "unins*") { continue }
    $installedMap[$f.FullName.Substring($localPrograms.Length).TrimStart('\')] = $f.FullName
}
$mismatch = New-Object System.Collections.ArrayList
$same = 0
foreach ($rel in $expected.Keys) {
    if (-not $installedMap.ContainsKey($rel)) { [void]$mismatch.Add("missing: " + $rel); continue }
    $h = (Get-FileHash -LiteralPath $installedMap[$rel] -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($h -eq $expected[$rel]) { $same++ } else { [void]$mismatch.Add("hash: " + $rel) }
}
foreach ($rel in $installedMap.Keys) {
    if (-not $expected.ContainsKey($rel)) { [void]$mismatch.Add("extra: " + $rel) }
}
$firstHits = if ($mismatch.Count -gt 0) { "; first: " + (($mismatch | Select-Object -First 5) -join ", ") } else { "" }
Check "all manifest payload files are installed with the manifest's SHA-256" `
    ($mismatch.Count -eq 0 -and $same -eq $expectedCount -and
     $installedMap.Count -eq $expectedCount -and $expectedCount -gt 0) `
    ("manifest=" + $expectedCount + " installed=" + $installedMap.Count + " same=" + $same +
     " mismatches=" + $mismatch.Count + $firstHits)

$models = @($installedFiles | Where-Object { $_.Extension -in @(".gguf", ".onnx") })
Check "the installed tree has no .gguf and no .onnx" ($models.Count -eq 0) `
    ("0 model files in " + $installedFiles.Count + " installed files")

# --- self-contained: the per-user install carries its own .NET runtime --------
$runtimeFiles = @("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll")
$missingRuntime = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $localPrograms $_)) })
$rtPath = Join-Path $localPrograms "WmpDark.runtimeconfig.json"
$rtIncluded = ""
$rtShared = $true
$rtOk = $false
if (Test-Path -LiteralPath $rtPath) {
    try {
        $rt = Get-Content -LiteralPath $rtPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $included = @($rt.runtimeOptions.includedFrameworks | Where-Object { $_ } | ForEach-Object { [string]$_.name })
        $rtIncluded = ($included -join "+")
        $rtShared = ($null -ne $rt.runtimeOptions.PSObject.Properties['framework']) -or (@($rt.runtimeOptions.frameworks | Where-Object { $_ }).Count -gt 0)
        $rtOk = (-not $rtShared) -and ($included -contains "Microsoft.NETCore.App") -and ($included -contains "Microsoft.WindowsDesktop.App")
    }
    catch { $rtIncluded = "unreadable: " + $_.Exception.Message }
}
Check "the per-user install carries its own .NET runtime (runs without .NET installed)" `
    ($missingRuntime.Count -eq 0 -and $rtOk) `
    ("runtime files missing=[" + ($missingRuntime -join ", ") + "] includedFrameworks=" + $rtIncluded + " sharedFrameworkRef=" + $rtShared)

$linkOk = $false
$linkDetail = "no shortcut at " + $userStartMenu
if (Test-Path -LiteralPath $userStartMenu) {
    try {
        $target = Get-LinkTarget $userStartMenu
        $linkOk = ($target -ieq $exePath)
        $linkDetail = "target=" + $target
    }
    catch { $linkDetail = "the shortcut could not be read: " + $_.Exception.Message }
}
Check "the user's Start Menu shortcut points at the installed exe" $linkOk $linkDetail
Check "no common Start Menu shortcut was created" (-not (Test-Path -LiteralPath $commonStartMenu)) `
    $commonStartMenu

$displayVersion = Get-RegValue $hkcuReg "DisplayVersion"
$installLocation = Get-RegValue $hkcuReg "InstallLocation"
$uninstallString = Get-RegValue $hkcuReg "UninstallString"
Check "HKCU has the uninstall entry with the beta version" `
    ($displayVersion -eq $ExpectedVersion -and
     ("" + $installLocation).TrimEnd('\') -ieq $localPrograms.TrimEnd('\') -and
     -not [string]::IsNullOrWhiteSpace($uninstallString)) `
    ("DisplayVersion=" + $displayVersion + " InstallLocation=" + $installLocation)

# --- zero writes in HKLM and C:\Program Files --------------------------------
$hklmAfter = Get-HklmUninstallSnapshot
Check "HKLM still has no WmpDark entry after the per-user install" `
    ((-not (Test-Path -LiteralPath $hklmReg64)) -and (-not (Test-Path -LiteralPath $hklmReg32))) `
    ("64=" + (Test-Path -LiteralPath $hklmReg64) + " 32=" + (Test-Path -LiteralPath $hklmReg32))
Check "C:\Program Files\WmpDark was not created" (-not (Test-Path -LiteralPath $programFilesApp)) `
    $programFilesApp
Check "the HKLM uninstall tree is identical before and after" `
    ($hklmBefore -eq $hklmAfter) ("bytes=" + $hklmBefore.Length + "/" + $hklmAfter.Length)

# --- About by UI Automation ---------------------------------------------------
$profileRun = Join-Path $script:work "profile-run"
New-Item -ItemType Directory -Force -Path $profileRun | Out-Null
Set-Content -LiteralPath (Join-Path $profileRun "settings.json") `
    -Value '{"AboutShownOnFirstLaunch":true}' -Encoding UTF8
$click = Click-About $exePath $profileRun
Check "the About button is clicked in the installed app and shows the beta version" `
    ($click.clicked -and $click.about_window -and $click.version_text -eq ("Version " + $ExpectedVersion)) `
    ("clicked=" + $click.clicked + " window=" + $click.about_window + " text='" + $click.version_text + "' " + $click.detail + " (DOTNET_ROOT hidden)")

# --- silent uninstall keeps the sentinel library.json -------------------------
$profileKeep = New-SentinelProfile "profile-keep"
$keepSha = Get-ProfileHash (Join-Path $profileKeep "library.json")
$uninstall = Uninstall-App "" $profileKeep
$entryGone = Wait-For { -not (Test-Path -LiteralPath $hkcuReg) } 30
$shortcutGone = Wait-For { -not (Test-Path -LiteralPath $userStartMenu) } 30
Check "the silent uninstall exits 0 and removes the exe" `
    ($uninstall.exit -eq 0 -and $uninstall.gone) `
    ("exit " + $uninstall.exit + " exe gone=" + $uninstall.gone)
Check "the uninstall removes the HKCU entry and the user's Start Menu shortcut" `
    ($entryGone -and $shortcutGone) `
    ("entry gone=" + $entryGone + " shortcut gone=" + $shortcutGone)
$keepAfter = Get-ProfileHash (Join-Path $profileKeep "library.json")
Check "the sentinel library.json survives the uninstall with its SHA-256" `
    ($keepAfter -eq $keepSha) ("before=" + $keepSha + " after=" + $keepAfter)

# --- negative: /DELETEAPPDATA with no folder deletes nothing -------------------
$profileNeg = New-SentinelProfile "profile-neg" -WithFiles
$negLib = Get-ProfileHash (Join-Path $profileNeg "library.json")
$negExit = Install-PerUser (Join-Path $script:work "install-neg.log")
$negUn = Uninstall-App "/DELETEAPPDATA" $profileNeg
$negLibAfter = Get-ProfileHash (Join-Path $profileNeg "library.json")
$negToken = Test-Path -LiteralPath (Join-Path $profileNeg "discogs.token")
$negAi = Test-Path -LiteralPath (Join-Path $profileNeg "ai_endpoint.key")
Check "a /DELETEAPPDATA without a folder value deletes nothing" `
    ($negExit -eq 0 -and $negUn.exit -eq 0 -and $negUn.gone -and
     $negLibAfter -eq $negLib -and $negToken -and $negAi) `
    ("install exit " + $negExit + " uninstall exit " + $negUn.exit +
     " library.json=" + $negLibAfter + " discogs.token kept=" + $negToken +
     " ai_endpoint.key kept=" + $negAi)

# --- the silent delete: only the profile's own files go -----------------------
$profileDel = New-SentinelProfile "profile-delete" -WithFiles
$delExit = Install-PerUser (Join-Path $script:work "install-del.log")
$delUn = Uninstall-App ('/DELETEAPPDATA="' + $profileDel + '"') ""
$libGone = -not (Test-Path -LiteralPath (Join-Path $profileDel "library.json"))
$setGone = -not (Test-Path -LiteralPath (Join-Path $profileDel "settings.json"))
$tokGone = -not (Test-Path -LiteralPath (Join-Path $profileDel "discogs.token"))
$aiGone = -not (Test-Path -LiteralPath (Join-Path $profileDel "ai_endpoint.key"))
$stemKept = Test-Path -LiteralPath (Join-Path $profileDel "stems\keep.wav")
$modelKept = Test-Path -LiteralPath (Join-Path $profileDel "models\keep.gguf")
Check "the silent delete removes library.json, settings.json and both key blobs" `
    ($delExit -eq 0 -and $delUn.exit -eq 0 -and $delUn.gone -and
     $libGone -and $setGone -and $tokGone -and $aiGone) `
    ("install exit " + $delExit + " uninstall exit " + $delUn.exit + " exe gone=" + $delUn.gone +
     " library.json gone=" + $libGone + " settings.json gone=" + $setGone +
     " discogs.token gone=" + $tokGone + " ai_endpoint.key gone=" + $aiGone)
Check "the silent delete keeps stems and models" ($stemKept -and $modelKept) `
    ("stems/keep.wav=" + $stemKept + " models/keep.gguf=" + $modelKept)

# --- negative control: /ALLUSERS as a standard user must not install ----------
$allLog = Join-Path $script:work "install-allusers.log"
$allArgs = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/ALLUSERS",
             "/LOG=`"$allLog`"")
$allWatch = [System.Diagnostics.Stopwatch]::StartNew()
$allProc = Start-Process -FilePath $Installer -ArgumentList $allArgs -PassThru
$finished = $allProc.WaitForExit(120000)
$allWatch.Stop()
if (-not $finished) {
    try { Stop-Process -Id $allProc.Id -Force -ErrorAction SilentlyContinue } catch { }
}
$allExit = if ($finished) { $allProc.ExitCode } else { "timeout" }

$allLines = @()
if (Test-Path -LiteralPath $allLog) {
    $allLines = @(Get-Content -LiteralPath $allLog -ErrorAction SilentlyContinue)
    Copy-Item -LiteralPath $allLog -Destination (Join-Path $out ("install-allusers-negative-" + $stamp + ".log")) -Force
}
$messages = @($allLines | Where-Object {
    $_ -match '(?i)admin|privileg|elevat|error|fail|denied|access|UAC|not able|cannot'
} | Select-Object -Last 8)
$messageText = ($messages -join " | ")
if ([string]::IsNullOrWhiteSpace($messageText)) {
    $messageText = ($allLines | Select-Object -Last 3) -join " | "
}
$allEntry = (-not $finished) -or ($allExit -ne 0)
$allLeftover = (Test-Path -LiteralPath $hklmReg64) -or (Test-Path -LiteralPath $hklmReg32) -or
               (Test-Path -LiteralPath $programFilesApp) -or
               (Test-Path -LiteralPath $hkcuReg) -or
               (Test-Path -LiteralPath $exePath) -or
               (Test-Path -LiteralPath $userStartMenu)
$script:allUsers = [pscustomobject]@{
    args           = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS"
    finished       = $finished
    exit_code      = $allExit
    seconds        = [math]::Round($allWatch.Elapsed.TotalSeconds, 1)
    log            = if ($allLines.Count -gt 0) { (Join-Path $out ("install-allusers-negative-" + $stamp + ".log")) } else { "" }
    message        = $messageText
    leftovers      = $allLeftover
}
Write-Host ("allusers negative: finished=" + $finished + " exit=" + $allExit +
            " seconds=" + [math]::Round($allWatch.Elapsed.TotalSeconds, 1) +
            " message='" + $messageText + "' leftovers=" + $allLeftover)
Check "the /ALLUSERS negative control as a standard user fails to install" `
    ($allEntry -and -not $allLeftover) `
    ("finished=" + $finished + " exit=" + $allExit + " leftovers=" + $allLeftover +
     " message='" + $messageText + "'")
Check "after /ALLUSERS nothing is left in HKLM, Program Files, HKCU or the per-user folder" `
    (-not $allLeftover) `
    ("hklm64=" + (Test-Path -LiteralPath $hklmReg64) +
     " hklm32=" + (Test-Path -LiteralPath $hklmReg32) +
     " programfiles=" + (Test-Path -LiteralPath $programFilesApp) +
     " hkcu=" + (Test-Path -LiteralPath $hkcuReg) +
     " peruser=" + (Test-Path -LiteralPath $exePath) +
     " shortcut=" + (Test-Path -LiteralPath $userStartMenu))

# --- record -------------------------------------------------------------------
if ($script:passed -ne $script:total) {
    Fail ("{0}/{1} checks failed" -f ($script:total - $script:passed), $script:total)
}

$verdict = "VERDICT: PASS  {0}/{1} checks  per-user install  version {2}" -f `
    $script:passed, $script:total, $ExpectedVersion
if (-not $KeepWork) {
    Remove-Item -LiteralPath $script:work -Recurse -Force -ErrorAction SilentlyContinue
    $script:work = $null
}
Write-Record "PASS" ""
Write-Host $verdict
Write-Host ("report: " + (Join-Path $out ("verify-install-peruser-" + $stamp + ".json")))
Set-Content -LiteralPath (Join-Path $out "LAST-peruser.txt") -Value $verdict -Encoding UTF8
exit 0


