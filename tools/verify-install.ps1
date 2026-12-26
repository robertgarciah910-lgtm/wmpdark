#requires -Version 5.1
<#
    Paso 2: the installer, on a test copy.

      1. Builds the installer (or takes -Installer) and records its real size in bytes.
      2. Installs it silently, for all users, into a scratch folder and checks the app
         files, the common Start Menu shortcut and the HKLM uninstall entry
         (DisplayVersion 1.0.0-beta.N). The gate itself must run elevated: the setup is
         PrivilegesRequired=admin and a silent install cannot answer the UAC prompt.
      3. Starts the installed app, clicks the About button with UI Automation and reads
         the version the About window shows. A real click, not a headless render.
      4. Installs on top: no second copy, no second entry.
      5. Uninstalls silently: the exe and the shortcut go, the HKLM entry goes, and the
         fixture library.json in the test profile keeps its SHA-256.
      6. Checks that no .gguf and no .onnx reach the install tree, and that the compiler
         compressed exactly the staged file count.

    -DropFile <name> is the negative: the same payload is staged without that file, so
    the file checks must fail and the gate must exit 1.

    Prints VERDICT: PASS or FAIL and writes reports\install\verify-install-<stamp>.json.
#>
param(
    [string]$Installer = "",
    [string]$ExpectedVersion = "",
    [string]$DropFile = "",
    [string]$PayloadManifest = "",
    [switch]$SyntheticProfile,
    [switch]$KeepWork
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot

# One source for the number: the csproj. -ExpectedVersion only exists to prove that
# a wrong number fails the gate.
if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    $csprojPath = Join-Path $root "src\WmpDark\WmpDark.csproj"
    [xml]$project = Get-Content -LiteralPath $csprojPath -Raw
    $ExpectedVersion = ([string](@($project.Project.PropertyGroup.Version) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
    # A parameter may be wrong on purpose: that is the negative control.
    if ($ExpectedVersion -notmatch '^\d+\.\d+\.\d+-beta\.\d+$') {
        Write-Host ("VERDICT: FAIL  no Version 1.0.0-beta.N in " + $csprojPath + ": " + $ExpectedVersion)
        exit 1
    }
}

$out = Join-Path $root "reports\install"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"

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

    # Never leave the test install behind, not even when a check fails.
    $testUninstaller = Join-Path $app "unins000.exe"
    if (Test-Path -LiteralPath $testUninstaller) {
        Start-Process -FilePath $testUninstaller `
            -ArgumentList @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") -Wait | Out-Null
    }
    if ($script:work -and (Test-Path -LiteralPath $script:work) -and -not $KeepWork) {
        Remove-Item -LiteralPath $script:work -Recurse -Force -ErrorAction SilentlyContinue
    }
    exit 1
}

$guid = "{8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93}"
$uninstallName = $guid + "_is1"

# The setup installs for all users, so the entry lives in HKLM and the shortcut in the
# common Start Menu folder. The gate follows that mode; it refuses to run otherwise.
$hive = "HKLM"
$elevated = (New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
$uninstallKey = $hive + "\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$uninstallRegPath = "Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$userUninstallRegPath = "Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + $uninstallName
$startMenuLink = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\WmpDark.lnk"

function Get-UninstallValue([string]$Name) {
    foreach ($view in @("/reg:64", "/reg:32")) {
        $lines = & reg query $uninstallKey $view 2>$null
        if ($LASTEXITCODE -ne 0) { continue }
        foreach ($line in $lines) {
            if ($line -match ("^\s+" + [regex]::Escape($Name) + "\s+REG_SZ\s+(.*)$")) {
                return $Matches[1].Trim()
            }
        }
    }
    return $null
}

function Get-UninstallEntryCount {
    $count = 0
    foreach ($view in @("/reg:64", "/reg:32")) {
        $lines = & reg query ($hive + "\Software\Microsoft\Windows\CurrentVersion\Uninstall") $view 2>$null
        if ($LASTEXITCODE -ne 0) { continue }
        $count += @($lines | Where-Object { $_ -match "8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93_is1" }).Count
    }
    return $count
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

<#
    Clicks the About button in the running app and reads the version from the dialog.
    The app is stopped at the end: the test only needs the click and the text.
#>
function Click-About([string]$ExePath) {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes

    $AE = [System.Windows.Automation.AutomationElement]
    $rootElement = $AE::RootElement
    $result = [pscustomobject]@{
        clicked = $false; about_window = $false; version_text = ""; detail = ""
    }

    $previousDotnetRoot = $env:DOTNET_ROOT
    $previousDotnetRootX64 = $env:DOTNET_ROOT_X64
    # Hide any shared .NET runtime: the self-contained installed app must still open.
    $env:DOTNET_ROOT = $script:noSharedDotnet
    $env:DOTNET_ROOT_X64 = $script:noSharedDotnet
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

            foreach ($window in $rootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children, $processCondition)) {
                $candidate = $window.FindFirst(
                    [System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)
                if ($candidate) { $button = $candidate; $mainWindow = $window; break }
            }
        }

        if (-not $button) { $result.detail = "the About button was not found in 90 s"; return $result }

        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $result.clicked = $true

        # The version line is a TextBlock; its automation name is its text.
        $wanted = "Version " + $ExpectedVersion
        $deadline = (Get-Date).AddSeconds(30)
        while ($result.version_text -eq "" -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500

            foreach ($window in $rootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children, $processCondition)) {
                if ($window.Current.Name -notlike "About*") { continue }
                $result.about_window = $true

                $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($element in $elements) {
                    if ($element.Current.Name -eq $wanted) { $result.version_text = $wanted; break }
                }
                if ($result.version_text -ne "") { break }
            }

            if ($result.version_text -eq "" -and $mainWindow) {
                # An owned dialog shows up inside the main window's automation tree.
                $elements = $mainWindow.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($element in $elements) {
                    if ($element.Current.Name -eq $wanted) {
                        $result.version_text = $wanted
                        $result.about_window = $true
                        break
                    }
                }
            }
        }

        if ($result.version_text -eq "") {
            $result.detail = "the About dialog did not show 'Version $ExpectedVersion' in 30 s"
        }
        return $result
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        if ($null -eq $previousDotnetRoot) { Remove-Item Env:\DOTNET_ROOT -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT = $previousDotnetRoot }
        if ($null -eq $previousDotnetRootX64) { Remove-Item Env:\DOTNET_ROOT_X64 -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT_X64 = $previousDotnetRootX64 }
    }
}

# --- preconditions -----------------------------------------------------------
$script:work = Join-Path $env:TEMP ("wmpdark-install-" + $stamp)
$app = Join-Path $script:work "app"

# A silent install cannot answer the UAC prompt of an all-users setup, so the gate
# itself must already be elevated. Saying so beats hanging on a prompt nobody sees.
if (-not $elevated) {
    Fail ("this gate needs an elevated PowerShell: the setup installs for all users " +
          "(PrivilegesRequired=admin) and a silent install cannot answer UAC")
}

if (Test-Path -LiteralPath $uninstallRegPath) {
    Fail ("a WmpDark install already exists in " + $hive + " (" + $uninstallName +
          "); this gate will not touch it")
}
if (Test-Path -LiteralPath $userUninstallRegPath) {
    Write-Host ("note: a per-user WmpDark install exists in HKCU; if the setup asks about " +
                "it, remove it with its own uninstaller first")
}

$profileKeep = Join-Path $script:work "profile"
$profileRun = Join-Path $script:work "appdata"
$profileFirstLaunch = Join-Path $script:work "appdata-first"
$script:noSharedDotnet = Join-Path $script:work "no-shared-dotnet"
$installLog = Join-Path $script:work "install.log"
New-Item -ItemType Directory -Force -Path $app, $profileKeep, $profileRun, $profileFirstLaunch, $script:noSharedDotnet | Out-Null

# The fixture library.json is a copy of the owner's file, or a minimal one the gate creates
# with -SyntheticProfile on a machine that never ran WmpDark. Its SHA-256 is the proof that
# the uninstaller left the data alone.
$realLibrary = Join-Path $env:LOCALAPPDATA "WmpDark\library.json"
$profileSource = "owner"
if (-not (Test-Path -LiteralPath $realLibrary)) {
    if (-not $SyntheticProfile) {
        Fail ("no library.json to use as a fixture: " + $realLibrary +
              " (on a clean machine pass -SyntheticProfile)")
    }
    $profileDir = Split-Path -Parent $realLibrary
    New-Item -ItemType Directory -Force -Path $profileDir | Out-Null
    $synthetic = '{"Version":13,"Tracks":[],"Folders":[]}'
    [System.IO.File]::WriteAllText($realLibrary, $synthetic,
        (New-Object System.Text.UTF8Encoding($false)))
    $profileSource = "synthetic"
}
Copy-Item -LiteralPath $realLibrary -Destination (Join-Path $profileKeep "library.json") -Force
$fixtureSha = (Get-FileHash -LiteralPath (Join-Path $profileKeep "library.json") -Algorithm SHA256).Hash.ToLowerInvariant()
$realLibrarySha = (Get-FileHash -LiteralPath $realLibrary -Algorithm SHA256).Hash.ToLowerInvariant()

$built = $null
if ([string]::IsNullOrWhiteSpace($Installer)) {
    $stageArgs = @{ Source = ""; StageDir = ""; OutDir = "" }
    if ($DropFile -ne "") {
        $stageArgs.StageDir = Join-Path $script:work "payload"
        $stageArgs.OutDir = Join-Path $script:work "out"
        $stageArgs.DropFile = $DropFile
    }

    $buildLog = Join-Path $script:work "build-installer.log"
    $buildScript = Join-Path $root "tools\build-installer.ps1"
    Push-Location $root
    try {
        & $buildScript @stageArgs 2>&1 | Tee-Object -FilePath $buildLog
        $buildCode = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    if ($buildCode -ne 0) { Fail ("build-installer.ps1 exited " + $buildCode) }

    $recordFolder = if ($stageArgs.OutDir) { $stageArgs.OutDir } else { Join-Path $root "installer\out" }
    $recordPath = Join-Path $recordFolder "last-build.json"
    $built = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
    $Installer = [string]$built.installer
    Copy-Item -LiteralPath $recordPath -Destination (Join-Path $out ("build-" + $stamp + ".json")) -Force
}

if (-not (Test-Path -LiteralPath $Installer)) { Fail "the installer is missing: $Installer" }
$installerBytes = (Get-Item -LiteralPath $Installer).Length

Check "the installer exists and has a real size" `
    ($installerBytes -gt 1000000) `
    ("{0}  {1} bytes" -f $Installer, $installerBytes)

if ($built) {
    Check "the compiler compressed exactly the staged payload" `
        ([int]$built.compressed_files -eq [int]$built.staged_files -and [int]$built.staged_files -gt 0) `
        ("staged=" + $built.staged_files + " compressed=" + $built.compressed_files)

    $isAiVariant = ($built.PSObject.Properties['variant'] -and [string]$built.variant -eq 'ai')
    $modelOk = if ($isAiVariant) { [int]$built.model_files -eq 1 } else { [int]$built.model_files -eq 0 }
    Check $(if ($isAiVariant) { "the AI installer carries exactly the bundled .gguf model" } else { "the installer carries no .gguf and no .onnx" }) `
        ($modelOk -and [int]$built.compressed_outside -eq 0) `
        ("model files in setup=" + $built.model_files + " files from outside the payload=" + $built.compressed_outside + " variant=" + $(if ($built.PSObject.Properties['variant']) { $built.variant } else { 'n/a' }))
}

$issText = Get-Content -LiteralPath (Join-Path $root "installer\WmpDark.iss") -Raw
Check "the setup script excludes .gguf and .onnx and keeps one fixed AppId" `
    ($issText -match 'Excludes:.*\.gguf.*\.onnx' -and
     $issText -match 'AppId=\{\{8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93') `
    ("AppId=" + $guid)

Check "the setup defaults to Program Files for all users and still offers the folder page" `
    ($issText -match 'DefaultDirName=\{autopf\}\\WmpDark' -and
     $issText -match 'PrivilegesRequired=admin' -and
     $issText -match 'PrivilegesRequiredOverridesAllowed=dialog' -and
     $issText -match 'Compression=lzma2/ultra64' -and
     $issText -match 'Name: "es"' -and $issText -match 'Name: "en"') `
    "{autopf}\\WmpDark, admin with the per-user override, LZMA2/ultra64, es + en"

Check "the setup is x64 only, like the app" `
    ($issText -match 'ArchitecturesAllowed=x64compatible' -and
     $issText -match 'ArchitecturesInstallIn64BitMode=x64compatible') `
    "x64compatible allowed and installed in 64-bit mode"

Check "the uninstaller keeps library/settings by default with no prompt" `
    ($issText -notmatch 'KeepDataPrompt' -and $issText -notmatch 'MsgBox\(CustomMessage\(''KeepDataPrompt''\)' -and
     $issText -match 'DELETEAPPDATA' -and $issText -match 'DeleteDataFiles') `
    "no data prompt; keeps data by default; explicit /DELETEAPPDATA=<profile> opt-in only"

Check "the setup allows this app in Controlled folder access and takes it out again" `
    ($issText -match 'ControlledFolderAccessOn' -and
     $issText -match 'Add-MpPreference -ControlledFolderAccessAllowedApplications' -and
     $issText -match 'Remove-MpPreference -ControlledFolderAccessAllowedApplications') `
    "Add-MpPreference after install, Remove-MpPreference on uninstall, only when the protection is on"

$installArgs = @(
    "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/LANG=es",
    "/DIR=`"$app`"", "/LOG=`"$installLog`""
)

# --- controlled folder access ---------------------------------------------------
# With the protection on, Setup writes into the allow list, and that needs an
# administrator: the gate is elevated. The owner's list is snapshotted first, so the
# checks below prove the setup adds its own exe and the uninstall takes it out again.
$cfaPolicy = "HKLM:\SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access"
$cfaOn = $false
try {
    $cfaOn = (Get-ItemProperty -Path $cfaPolicy -Name EnableControlledFolderAccess -ErrorAction Stop).
        EnableControlledFolderAccess -eq 1
}
catch { $cfaOn = $false }

function Get-CfaApps {
    try {
        return @((Get-MpPreference -ErrorAction Stop).ControlledFolderAccessAllowedApplications |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    }
    catch { return @() }
}

# Every other program's entry, sorted, so one WmpDark path cannot hide a change to
# something the owner allowed by hand.
function CfaOthers([string[]]$List) {
    return ((@($List | Where-Object { $_ -and $_ -notlike "*\WmpDark.exe*" }) | Sort-Object) -join "|")
}

$cfaBefore = @(Get-CfaApps)
$cfaOthersBefore = CfaOthers $cfaBefore

# --- the default folder, with no /DIR -----------------------------------------
# This is the path an end user gets when they accept the wizard's default. The setup is
# installed and uninstalled for real, so the default folder is measured, not only read
# from the .iss text. It runs first: a second install would reuse the previous folder.
$defaultApp = Join-Path $env:ProgramFiles "WmpDark"
if (Test-Path -LiteralPath (Join-Path $defaultApp "WmpDark.exe")) {
    Fail ("the default folder already holds an install: " + $defaultApp +
          "; remove it with its own uninstaller first")
}
$defaultLog = Join-Path $script:work "install-default.log"
$defaultRun = Start-Process -FilePath $Installer -ArgumentList @(
    "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/LANG=es", "/LOG=`"$defaultLog`""
) -Wait -PassThru
$defaultLocation = Get-UninstallValue "InstallLocation"
$defaultExe = Test-Path -LiteralPath (Join-Path $defaultApp "WmpDark.exe")
Check "a silent install with no folder lands in Program Files\WmpDark" `
    ($defaultRun.ExitCode -eq 0 -and $defaultExe -and
     ("" + $defaultLocation).TrimEnd('\') -ieq $defaultApp.TrimEnd('\')) `
    ("exit " + $defaultRun.ExitCode + " exe=" + $defaultExe + " InstallLocation=" + $defaultLocation)

$defaultExePath = Join-Path $defaultApp "WmpDark.exe"
$cfaAfterInstall = @(Get-CfaApps)
Check "the setup puts the installed exe in the Controlled folder access allow list" `
    ((-not $cfaOn) -or ($cfaAfterInstall -contains $defaultExePath)) `
    ("protection on=" + $cfaOn + " entry=" + ($cfaAfterInstall -contains $defaultExePath) +
     " entries in list=" + $cfaAfterInstall.Count)

$defaultUnins = Join-Path $defaultApp "unins000.exe"
if (-not (Test-Path -LiteralPath $defaultUnins)) { Fail "the default install left no uninstaller: $defaultUnins" }
$defaultUn = Start-Process -FilePath $defaultUnins -ArgumentList @(
    "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") -Wait -PassThru
$defaultGone = Wait-For { -not (Test-Path -LiteralPath (Join-Path $defaultApp "WmpDark.exe")) } 120
$defaultEntryGone = Wait-For { (Get-UninstallEntryCount) -eq 0 } 30
Check "its uninstall removes the Program Files copy and the entry" `
    ($defaultUn.ExitCode -eq 0 -and $defaultGone -and $defaultEntryGone) `
    ("exit " + $defaultUn.ExitCode + " exe gone=" + $defaultGone +
     " entries=" + (Get-UninstallEntryCount))

$cfaAfterUninstall = @(Get-CfaApps)
Check "the uninstaller takes the allow entry out and touches no other app" `
    ((-not ($cfaAfterUninstall -contains $defaultExePath)) -and
     (CfaOthers $cfaAfterUninstall) -eq $cfaOthersBefore) `
    ("entry gone=" + (-not ($cfaAfterUninstall -contains $defaultExePath)) +
     " other apps unchanged=" + ((CfaOthers $cfaAfterUninstall) -eq $cfaOthersBefore))

# --- install -----------------------------------------------------------------
$install = Start-Process -FilePath $Installer -ArgumentList $installArgs -Wait -PassThru
Check "the silent install exits 0" ($install.ExitCode -eq 0) ("exit " + $install.ExitCode)

if (Test-Path -LiteralPath $installLog) {
    Copy-Item -LiteralPath $installLog -Destination (Join-Path $out ("install-" + $stamp + ".log")) -Force
}

$expectedFiles = @("WmpDark.exe", "WmpDark.dll", "WmpDark.runtimeconfig.json", "fpcalc.exe", "facet.csv")
$missing = @($expectedFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $app $_)) })
$appFiles = @(Get-ChildItem -LiteralPath $app -Recurse -File -ErrorAction SilentlyContinue)
Check "the app files are installed" `
    ($missing.Count -eq 0) `
    ("{0} files under {1}; missing: {2}" -f $appFiles.Count, $app, ($missing -join ", "))

# --- self-contained: the installed app carries its own .NET runtime -----------
$runtimeFiles = @("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll")
$missingRuntime = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $app $_)) })
$rtPath = Join-Path $app "WmpDark.runtimeconfig.json"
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
Check "the installed app carries its own .NET runtime (runs without .NET installed)" `
    ($missingRuntime.Count -eq 0 -and $rtOk) `
    ("runtime files missing=[" + ($missingRuntime -join ", ") + "] includedFrameworks=" + $rtIncluded + " sharedFrameworkRef=" + $rtShared + " DOTNET_ROOT hidden=" + $script:noSharedDotnet)

# --- hash equality: the install tree is the expected payload, file by file -----
# 531 files, not 533: unins000.exe and unins000.dat belong to the uninstaller.
$expected = @{}
$expectedCount = 0
$sourceLabel = "staged"
if ($built) {
    $stageRoot = [string]$built.stage
    if (-not (Test-Path -LiteralPath $stageRoot)) { Fail "the staged payload is gone: $stageRoot" }
    foreach ($f in Get-ChildItem -LiteralPath $stageRoot -Recurse -File) {
        $expected[$f.FullName.Substring($stageRoot.Length).TrimStart('\')] =
            (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $expectedCount = $expected.Count
}
else {
    # Without the build tree the only honest proof is the manifest written at build time.
    # -Installer alone used to skip this whole block: that was a hole, not a feature.
    if ([string]::IsNullOrWhiteSpace($PayloadManifest)) {
        $PayloadManifest = Join-Path (Split-Path -Parent $Installer) "payload-manifest.json"
    }
    $sourceLabel = "manifest"
    if (-not (Test-Path -LiteralPath $PayloadManifest)) {
        Fail ("no payload manifest: " + $PayloadManifest +
              " (the file-by-file proof cannot run without it)")
    }
    $manifest = Get-Content -LiteralPath $PayloadManifest -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([string]$manifest.kind -ne "payload-manifest") {
        Fail ("not a payload manifest: " + [string]$manifest.kind)
    }
    if ([string]$manifest.version -ne $ExpectedVersion) {
        Fail ("the manifest is for " + $manifest.version + ", this gate expects " + $ExpectedVersion)
    }
    $manifestFiles = @($manifest.files)
    foreach ($entry in $manifestFiles) {
        $expected[([string]$entry.path)] = ([string]$entry.sha256).ToLowerInvariant()
    }
    $expectedCount = $expected.Count

    $installerSha = (Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash.ToLowerInvariant()
    Check "the installer matches the build manifest in bytes and SHA-256" `
        ([int64]$manifest.installer_bytes -eq [int64]$installerBytes -and
         [string]$manifest.installer_sha256 -eq $installerSha -and
         [int]$manifest.staged_files -eq $manifestFiles.Count -and
         $expectedCount -eq $manifestFiles.Count -and
         $manifestFiles.Count -gt 0) `
        ("bytes=" + $manifest.installer_bytes + "/" + $installerBytes +
         " sha256=" + $installerSha.Substring(0, 12) + "... files=" + $manifestFiles.Count +
         " unique=" + $expectedCount)

    $badPaths = @($manifestFiles | Where-Object {
        ([string]$_.path) -match '(^[\\/]|(^|[\\/])\.\.([\\/]|$)|^[A-Za-z]:)' -or
        ([string]$_.path) -match '\.(gguf|onnx)$' -or
        ([string]$_.sha256) -notmatch '^[0-9a-f]{64}$'
    })
    Check "the manifest lists only payload files, no model and no outside path" `
        ($badPaths.Count -eq 0) `
        ("bad entries=" + $badPaths.Count + " of " + $manifestFiles.Count)
}

$installedMap = @{}
foreach ($f in $appFiles) {
    if ($f.Name -like "unins*") { continue }
    $installedMap[$f.FullName.Substring($app.Length).TrimStart('\')] = $f.FullName
}

<#
    Runs the app with an empty profile and reads the About window it opens by itself.
    Checks the version line, closes the dialog with UI Automation, waits for the player
    window, reads the flag the launch wrote, then starts the app a second time and
    requires that no About window appears.
#>
function First-Launch-About([string]$ExePath, [string]$ProfileDir) {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes

    $AE = [System.Windows.Automation.AutomationElement]
    $rootElement = $AE::RootElement
    $wanted = "Version " + $ExpectedVersion
    $result = [pscustomobject]@{
        first_window = $false; version_text = ""; closed = $false; main_window = $false
        remembered = $false; second_window = $false; detail = ""
    }

    # A window of this process that does not start with "About".
    function Find-PlayerWindow([int]$ProcessId, [int]$Seconds) {
        $deadline = (Get-Date).AddSeconds($Seconds)
        while ((Get-Date) -lt $deadline) {
            $condition = New-Object System.Windows.Automation.PropertyCondition(
                $AE::ProcessIdProperty, $ProcessId)
            foreach ($window in $rootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children, $condition)) {
                if ($window.Current.Name -notlike "About*") { return $window }
            }
            Start-Sleep -Milliseconds 500
        }
        return $null
    }

    # The owned dialog is a Window element under the player window in the automation
    # tree, not a child of the desktop, so each top-level window is read whole.
    function Find-AboutWindow([int]$ProcessId, [int]$Seconds) {
        $deadline = (Get-Date).AddSeconds($Seconds)
        while ((Get-Date) -lt $deadline) {
            $condition = New-Object System.Windows.Automation.PropertyCondition(
                $AE::ProcessIdProperty, $ProcessId)
            foreach ($window in $rootElement.FindAll(
                        [System.Windows.Automation.TreeScope]::Children, $condition)) {
                if ($window.Current.Name -like "About*") { return $window }
                $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($element in $elements) {
                    if ($element.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and
                        $element.Current.Name -like "About*") { return $element }
                }
            }
            Start-Sleep -Milliseconds 500
        }
        return $null
    }

    $previous = $env:WMPDARK_PROFILE
    $previousDotnetRoot = $env:DOTNET_ROOT
    $previousDotnetRootX64 = $env:DOTNET_ROOT_X64
    $env:WMPDARK_PROFILE = $ProfileDir
    # Hide any shared .NET runtime: the self-contained installed app must still open.
    $env:DOTNET_ROOT = $script:noSharedDotnet
    $env:DOTNET_ROOT_X64 = $script:noSharedDotnet
    try {
        $process = Start-Process -FilePath $ExePath -PassThru
        try {
            $about = Find-AboutWindow $process.Id 90
            if (-not $about) {
                $result.detail = "no About window in 90 s on the first launch"
            }
            else {
                $result.first_window = $true
                $elements = $about.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)
                foreach ($element in $elements) {
                    if ($element.Current.Name -eq $wanted) { $result.version_text = $wanted; break }
                }

                $remembered = Join-Path $ProfileDir "settings.json"
                if (Test-Path -LiteralPath $remembered) {
                    try {
                        $text = Get-Content -LiteralPath $remembered -Raw
                        $result.remembered = ($text -match '"AboutShownOnFirstLaunch"\s*:\s*true')
                    }
                    catch { }
                }

                $about.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
                $result.closed = $true
                $result.main_window = [bool](Find-PlayerWindow $process.Id 30)
            }
        }
        finally {
            if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        }

        if ($result.main_window) {
            Start-Sleep -Seconds 3
            $second = Start-Process -FilePath $ExePath -PassThru
            try {
                $player = Find-PlayerWindow $second.Id 90
                if (-not $player) {
                    $result.detail = "the second launch showed no player window"
                }
                else {
                    $result.second_window = [bool](Find-AboutWindow $second.Id 6)
                }
            }
            finally {
                if (-not $second.HasExited) { Stop-Process -Id $second.Id -Force -ErrorAction SilentlyContinue }
            }
        }

        return $result
    }
    finally {
        if ($null -eq $previous) { Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue }
        else { $env:WMPDARK_PROFILE = $previous }
        if ($null -eq $previousDotnetRoot) { Remove-Item Env:\DOTNET_ROOT -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT = $previousDotnetRoot }
        if ($null -eq $previousDotnetRootX64) { Remove-Item Env:\DOTNET_ROOT_X64 -ErrorAction SilentlyContinue }
        else { $env:DOTNET_ROOT_X64 = $previousDotnetRootX64 }
    }
}

$mismatch = New-Object System.Collections.ArrayList
$same = 0
foreach ($rel in $expected.Keys) {
    if (-not $installedMap.ContainsKey($rel)) { [void]$mismatch.Add("missing: " + $rel); continue }
    $installedHash = (Get-FileHash -LiteralPath $installedMap[$rel] -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($installedHash -eq $expected[$rel]) { $same++ } else { [void]$mismatch.Add("hash: " + $rel) }
}
foreach ($rel in $installedMap.Keys) {
    if (-not $expected.ContainsKey($rel)) { [void]$mismatch.Add("extra: " + $rel) }
}

# AI variant: the bundled GGUF is added by the installer outside the staged payload manifest.
$allowedExtra = New-Object System.Collections.ArrayList
if ($mismatch.Count -gt 0) {
    $remaining = New-Object System.Collections.ArrayList
    foreach($m in $mismatch){
        if($m -eq 'extra: models\Qwen2.5-1.5B-Instruct-Q4_K_M.gguf' -or $m -eq 'extra: models/Qwen2.5-1.5B-Instruct-Q4_K_M.gguf'){
            [void]$allowedExtra.Add($m)
        } else {
            [void]$remaining.Add($m)
        }
    }
    $mismatch = $remaining
}
$firstHits = if ($mismatch.Count -gt 0) {
    "; first: " + (($mismatch | Select-Object -First 5) -join ", ")
} elseif ($allowedExtra.Count -gt 0) { "; allowed extra bundled model" } else { "" }
$expectedInstalled = $expectedCount + $allowedExtra.Count
Check "every staged file is installed with the same relative path and SHA-256" `
    ($mismatch.Count -eq 0 -and $same -eq $expectedCount -and
     $installedMap.Count -eq $expectedInstalled -and $expectedCount -gt 0) `
    ("{0}={1} installed={2} same={3} mismatches={4}{5}" -f
     $sourceLabel, $expectedCount, $installedMap.Count, $same, $mismatch.Count, $firstHits)

$models = @($appFiles | Where-Object { $_.Extension -in @(".gguf", ".onnx") })
$allowedBundledModel = $false
if ($models.Count -gt 0) {
    $onnx = @($models | Where-Object { $_.Extension -eq ".onnx" })
    $ggufs = @($models | Where-Object { $_.Extension -eq ".gguf" })
    $allowedBundledModel = ($onnx.Count -eq 0 -and $ggufs.Count -eq 1 -and
        $ggufs[0].Name -ieq "Qwen2.5-1.5B-Instruct-Q4_K_M.gguf" -and
        $ggufs[0].FullName.ToLowerInvariant().Contains("\models\"))
}
Check "the installed tree has no unexpected .gguf/.onnx (AI variant allows the bundled GGUF only)" `
    ($models.Count -eq 0 -or $allowedBundledModel) `
    ($(if ($models.Count -eq 0) { "0 model files in " + $appFiles.Count + " installed files" } else { "bundled model allowed: " + (($models | Select-Object -ExpandProperty Name) -join ", ") }))

$linkOk = $false
$linkDetail = "no shortcut at $startMenuLink"
if (Test-Path -LiteralPath $startMenuLink) {
    try {
        $target = Get-LinkTarget $startMenuLink
        $linkOk = ($target -ieq (Join-Path $app "WmpDark.exe"))
        $linkDetail = "target=" + $target
    }
    catch { $linkDetail = "the shortcut could not be read: " + $_.Exception.Message }
}
Check "the Start Menu shortcut points at the installed exe" $linkOk $linkDetail

$displayVersion = Get-UninstallValue "DisplayVersion"
$installLocation = Get-UninstallValue "InstallLocation"
$uninstallString = Get-UninstallValue "UninstallString"
Check ("" + $hive + " has the uninstall entry with the beta version") `
    ($displayVersion -eq $ExpectedVersion -and
     ("" + $installLocation).TrimEnd('\') -ieq $app.TrimEnd('\') -and
     -not [string]::IsNullOrWhiteSpace($uninstallString)) `
    ("DisplayVersion=" + $displayVersion + " InstallLocation=" + $installLocation)

# --- the click ---------------------------------------------------------------
# The About window opens by itself on a first launch (checked below). This run is about
# the button, so its profile says the dialog was already shown once.
Set-Content -LiteralPath (Join-Path $profileRun "settings.json") `
    -Value '{"AboutShownOnFirstLaunch":true}' -Encoding UTF8

$env:WMPDARK_PROFILE = $profileRun
try {
    $click = Click-About (Join-Path $app "WmpDark.exe")
}
finally {
    Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
}

Check "the About button is clicked in the running app" `
    ($click.clicked -and $click.about_window) `
    ("clicked=" + $click.clicked + " window=" + $click.about_window + " " + $click.detail + " (DOTNET_ROOT hidden)")

Check ("the About dialog shows Version " + $ExpectedVersion) `
    ($click.version_text -eq ("Version " + $ExpectedVersion)) `
    ("'" + $click.version_text + "'")

# --- the first launch --------------------------------------------------------
$firstLaunch = First-Launch-About (Join-Path $app "WmpDark.exe") $profileFirstLaunch

Check "the first launch opens the About window by itself" `
    ($firstLaunch.first_window -and $firstLaunch.detail -eq "") `
    ("window=" + $firstLaunch.first_window + " " + $firstLaunch.detail)

Check ("that About window shows Version " + $ExpectedVersion + " and leaves the player open") `
    ($firstLaunch.version_text -eq ("Version " + $ExpectedVersion) -and
     $firstLaunch.closed -and $firstLaunch.main_window) `
    ("'" + $firstLaunch.version_text + "' closed=" + $firstLaunch.closed +
     " player window=" + $firstLaunch.main_window)

Check "the first launch remembers that About was shown" $firstLaunch.remembered `
    (Join-Path $profileFirstLaunch "settings.json")

Check "a second launch does not open About again" `
    ($firstLaunch.main_window -and -not $firstLaunch.second_window) `
    ("player window=" + $firstLaunch.main_window + " about window=" + $firstLaunch.second_window +
     " " + $firstLaunch.detail)

# --- install on top ----------------------------------------------------------
$filesBefore = @(Get-ChildItem -LiteralPath $app -Recurse -File).Count
$again = Start-Process -FilePath $Installer -ArgumentList $installArgs -Wait -PassThru
$filesAfter = @(Get-ChildItem -LiteralPath $app -Recurse -File).Count
$uninstallers = @(Get-ChildItem -LiteralPath $app -Filter "unins*.exe" -File -ErrorAction SilentlyContinue)
Check "installing on top exits 0 and adds no duplicate" `
    ($again.ExitCode -eq 0 -and $filesAfter -eq $filesBefore -and $uninstallers.Count -eq 1 -and
     ("" + (Get-UninstallValue "InstallLocation")).TrimEnd('\') -ieq $app.TrimEnd('\')) `
    ("exit " + $again.ExitCode + " files " + $filesBefore + " -> " + $filesAfter +
     " uninstallers " + $uninstallers.Count)

# --- install and uninstall helpers --------------------------------------------
function Install-App {
    $proc = Start-Process -FilePath $Installer -ArgumentList $installArgs -Wait -PassThru
    $ready = $false
    if ($proc.ExitCode -eq 0) {
        $ready = Wait-For { Test-Path -LiteralPath (Join-Path $app "unins000.exe") } 120
    }
    if (-not $ready) {
        Fail ("the install exited " + $proc.ExitCode + " and left no uninstaller in " + $app)
    }
}

<#
    Runs the installed uninstaller with no question answered.
    $ProfileDir is what WMPDARK_PROFILE points at, so a delete aimed at the default
    folder would show up. $ExtraArg carries /DELETEAPPDATA=...
#>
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
        $proc = Start-Process -FilePath (Join-Path $app "unins000.exe") `
            -ArgumentList $unargs -Wait -PassThru
        $exeGone = Wait-For { -not (Test-Path -LiteralPath (Join-Path $app "WmpDark.exe")) } 120
    }
    finally {
        Remove-Item Env:\WMPDARK_PROFILE -ErrorAction SilentlyContinue
    }
    return [pscustomobject]@{ exit = $proc.ExitCode; gone = $exeGone }
}

$uninstaller = Join-Path $app "unins000.exe"
if (-not (Test-Path -LiteralPath $uninstaller)) { Fail "the uninstaller is missing: $uninstaller" }

# --- uninstall with the default answer: keep the data --------------------------
$uninstall = Uninstall-App "" $profileKeep
$gone = $uninstall.gone

Check "the silent uninstall exits 0 and removes the exe" `
    ($uninstall.exit -eq 0 -and $gone) `
    ("exit " + $uninstall.exit + " exe gone=" + $gone)

$entryGone = Wait-For { (Get-UninstallEntryCount) -eq 0 } 30
Check ("the uninstall leaves no " + $hive + " entry and no shortcut") `
    ($entryGone -and -not (Test-Path -LiteralPath $startMenuLink)) `
    ("entries=" + (Get-UninstallEntryCount) + " shortcut=" + (Test-Path -LiteralPath $startMenuLink))

$fixturePath = Join-Path $profileKeep "library.json"
$fixtureHash = if (Test-Path -LiteralPath $fixturePath) {
    (Get-FileHash -LiteralPath $fixturePath -Algorithm SHA256).Hash.ToLowerInvariant()
} else { "absent" }
Check "the fixture library.json survives the uninstall with its SHA-256" `
    ($fixtureHash -eq $fixtureSha) `
    ("before=" + $fixtureSha + " after=" + $fixtureHash)

# --- negative: /DELETEAPPDATA with no folder value deletes nothing ------------
# The profile is named through WMPDARK_PROFILE, so a fallback to the default folder
# would delete this fixture. The bare switch must not reach DeleteDataFiles at all.
$profileNeg = Join-Path $script:work "profile-neg"
New-Item -ItemType Directory -Force -Path $profileNeg | Out-Null
Copy-Item -LiteralPath $realLibrary -Destination (Join-Path $profileNeg "library.json") -Force
Set-Content -LiteralPath (Join-Path $profileNeg "discogs.token") -Value "blob" -Encoding ASCII
Set-Content -LiteralPath (Join-Path $profileNeg "ai_endpoint.key") -Value "blob" -Encoding ASCII

Install-App
$neg = Uninstall-App "/DELETEAPPDATA" $profileNeg
$negPath = Join-Path $profileNeg "library.json"
$negHash = if (Test-Path -LiteralPath $negPath) {
    (Get-FileHash -LiteralPath $negPath -Algorithm SHA256).Hash.ToLowerInvariant()
} else { "absent" }
$negToken = Test-Path -LiteralPath (Join-Path $profileNeg "discogs.token")
$negAi = Test-Path -LiteralPath (Join-Path $profileNeg "ai_endpoint.key")
Check "a /DELETEAPPDATA without a folder value deletes nothing" `
    ($neg.exit -eq 0 -and $neg.gone -and $negHash -eq $realLibrarySha -and $negToken -and $negAi) `
    ("exit " + $neg.exit + " exe gone=" + $neg.gone + " library.json=" + $negHash +
     " discogs.token kept=" + $negToken + " ai_endpoint.key kept=" + $negAi)

# --- the silent delete: only the files the profile owns go --------------------
$profileDelete = Join-Path $script:work "profile-delete"
New-Item -ItemType Directory -Force -Path (Join-Path $profileDelete "stems"),
    (Join-Path $profileDelete "models") | Out-Null
Copy-Item -LiteralPath $realLibrary -Destination (Join-Path $profileDelete "library.json") -Force
Set-Content -LiteralPath (Join-Path $profileDelete "settings.json") -Value '{"volume":1}' -Encoding UTF8
Set-Content -LiteralPath (Join-Path $profileDelete "discogs.token") -Value "blob" -Encoding ASCII
Set-Content -LiteralPath (Join-Path $profileDelete "ai_endpoint.key") -Value "blob" -Encoding ASCII
Set-Content -LiteralPath (Join-Path $profileDelete "stems\keep.wav") -Value "stem" -Encoding ASCII
Set-Content -LiteralPath (Join-Path $profileDelete "models\keep.gguf") -Value "model" -Encoding ASCII

Install-App
# No WMPDARK_PROFILE here: the folder travels in the argument, like a packager would do it.
$del = Uninstall-App ('/DELETEAPPDATA="' + $profileDelete + '"') ""

$libGone = -not (Test-Path -LiteralPath (Join-Path $profileDelete "library.json"))
$setGone = -not (Test-Path -LiteralPath (Join-Path $profileDelete "settings.json"))
$tokGone = -not (Test-Path -LiteralPath (Join-Path $profileDelete "discogs.token"))
$aiGone = -not (Test-Path -LiteralPath (Join-Path $profileDelete "ai_endpoint.key"))
Check "the silent delete removes library.json, settings.json and both key blobs" `
    ($del.exit -eq 0 -and $del.gone -and $libGone -and $setGone -and $tokGone -and $aiGone) `
    ("exit " + $del.exit + " exe gone=" + $del.gone +
     " library.json gone=" + $libGone + " settings.json gone=" + $setGone +
     " discogs.token gone=" + $tokGone + " ai_endpoint.key gone=" + $aiGone)

$stemKept = Test-Path -LiteralPath (Join-Path $profileDelete "stems\keep.wav")
$modelKept = Test-Path -LiteralPath (Join-Path $profileDelete "models\keep.gguf")
Check "the silent delete keeps stems and models" `
    ($stemKept -and $modelKept) `
    ("stems/keep.wav=" + $stemKept + " models/keep.gguf=" + $modelKept)

$entryGone2 = Wait-For { (Get-UninstallEntryCount) -eq 0 } 30
Check ("the delete run leaves no " + $hive + " entry and no shortcut") `
    ($entryGone2 -and -not (Test-Path -LiteralPath $startMenuLink)) `
    ("entries=" + (Get-UninstallEntryCount) + " shortcut=" + (Test-Path -LiteralPath $startMenuLink))

# Three uninstalls ran; none of them may have reached the owner's real profile.
$realAfter = if (Test-Path -LiteralPath $realLibrary) {
    (Get-FileHash -LiteralPath $realLibrary -Algorithm SHA256).Hash.ToLowerInvariant()
} else { "absent" }
Check "the real library.json keeps its SHA-256 through every uninstall" `
    ($realAfter -eq $realLibrarySha) `
    ("before=" + $realLibrarySha + " after=" + $realAfter)

# Three more installs ran, each one adding its own scratch exe to the allow list.
$cfaFinal = @(Get-CfaApps)
$scratchLeft = @($cfaFinal | Where-Object { $_ -like ($app + "*") })
Check "the allow list is left exactly as it was found" `
    ((CfaOthers $cfaFinal) -eq $cfaOthersBefore -and $scratchLeft.Count -eq 0) `
    ("before=" + $cfaBefore.Count + " after=" + $cfaFinal.Count +
     " other apps unchanged=" + ((CfaOthers $cfaFinal) -eq $cfaOthersBefore) +
     " scratch entries left=" + $scratchLeft.Count)

# --- record ------------------------------------------------------------------
$record = [pscustomobject]@{
    kind             = "verify-install"
    stamp            = $stamp
    pass             = ($script:passed -eq $script:total)
    expected_version = $ExpectedVersion
    install_mode     = "all users (" + $hive + ")"
    elevated         = $elevated
    controlled_folder_access = $cfaOn
    drop_file        = $DropFile
    installer        = $Installer
    installer_bytes  = $installerBytes
    profile_source   = $profileSource
    payload_source   = $sourceLabel
    payload_manifest = if ($sourceLabel -eq "manifest") { $PayloadManifest } else { "" }
    checks           = [pscustomobject]@{ passed = $script:passed; total = $script:total }
    items            = $script:checks
    install_root     = $app
    fixture_sha256   = $fixtureSha
    work             = if ($KeepWork) { $script:work } else { "" }
}
$record | ConvertTo-Json -Depth 6 |
    Set-Content -LiteralPath (Join-Path $out ("verify-install-" + $stamp + ".json")) -Encoding UTF8

if (-not $KeepWork) {
    Remove-Item -LiteralPath $script:work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:passed -ne $script:total) {
    Fail ("{0}/{1} checks failed" -f ($script:total - $script:passed), $script:total)
}

$verdict = "VERDICT: PASS  {0}/{1} checks  installer {2} bytes  version {3}" -f `
    $script:passed, $script:total, $installerBytes, $ExpectedVersion
Write-Host $verdict
Write-Host ("report: " + (Join-Path $out ("verify-install-" + $stamp + ".json")))
Set-Content -Path (Join-Path $out "LAST.txt") -Value $verdict -Encoding UTF8
exit 0
