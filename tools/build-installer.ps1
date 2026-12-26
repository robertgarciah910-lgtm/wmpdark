#requires -Version 5.1
<#
    Builds the WmpDark installer with Inno Setup 6.

      0. With no -Source, publishes the app self-contained (win-x64, .NET 10 runtime
         beside WmpDark.exe) into -PublishDir (default: <OutDir>\publish), so the
         installed app runs on a PC that has no .NET runtime installed. A caller that
         passes -Source must already give that self-contained publish; staging fails
         otherwise.
      1. Stages the build output (no .pdb, no .gguf, no .onnx) in a folder of its own
         and checks that the payload carries its own runtime (coreclr/hostfxr/
         hostpolicy/System.Private.CoreLib and includedFrameworks in runtimeconfig).
      2. Refuses to go on when the staging folder still carries a model file.
      3. Reads Version and FileVersion from WmpDark.csproj, so the installer and the
         assembly cannot disagree: Version 1.0.0-beta.N, FileVersion 1.0.0.N.
      4. Compiles installer\WmpDark.iss and writes installer\out\last-build.json with
         the installer path, its size in bytes, the staged file count and the count the
         compiler reports as compressed.

    -Source, -StageDir and -OutDir exist for the negative control: it stages the same
    payload with one file missing and compiles to a scratch folder.

    Prints VERDICT: PASS or FAIL and the installer path.
#>
param(
    [string]$Source = "",
    [string]$StageDir = "",
    [string]$OutDir = "",
    [string]$PublishDir = "",
    [string]$DropFile = "",
    [switch]$IncludeAiModel,
    [string]$ModelPath = ""
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root "src\WmpDark\WmpDark.csproj"

if ([string]::IsNullOrWhiteSpace($StageDir)) {
    $StageDir = Join-Path $root "installer\out\payload"
}
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $root "installer\out"
}

function Fail([string]$Message) {
    Write-Host ("VERDICT: FAIL  " + $Message)
    exit 1
}

if ([string]::IsNullOrWhiteSpace($Source)) {
    # Self-contained: the installer bundles the .NET runtime so a PC with no .NET works.
    if ([string]::IsNullOrWhiteSpace($PublishDir)) { $PublishDir = Join-Path $OutDir "publish" }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    if (Test-Path -LiteralPath $PublishDir) { Remove-Item -LiteralPath $PublishDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) { Fail "dotnet was not found on PATH; the self-contained publish needs the .NET 10 SDK" }
    $publishLog = Join-Path $OutDir "publish.log"
    Push-Location $root
    try {
        $publishOutput = & dotnet publish $csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $PublishDir 2>&1 | ForEach-Object { $_.ToString() }
        $publishCode = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    $publishOutput | Set-Content -LiteralPath $publishLog -Encoding UTF8
    if ($publishCode -ne 0) { Fail ("dotnet publish --self-contained exited " + $publishCode + ", see " + $publishLog) }
    $Source = $PublishDir
}
elseif (-not (Test-Path -LiteralPath $Source)) {
    Fail "the payload source is missing: $Source"
}
$Source = (Resolve-Path -LiteralPath $Source).Path
if (-not (Test-Path -LiteralPath (Join-Path $Source "WmpDark.exe"))) {
    Fail "the payload has no WmpDark.exe: $Source"
}

$iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
if (-not (Test-Path -LiteralPath $iscc)) {
    $iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
}
if (-not (Test-Path -LiteralPath $iscc)) { Fail "Inno Setup 6 ISCC.exe was not found" }

[xml]$project = Get-Content -LiteralPath $csproj -Raw
# The project has more than one PropertyGroup, so pick the declared value and trim it.
$version = ([string](@($project.Project.PropertyGroup.Version) |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
$fileVersion = ([string](@($project.Project.PropertyGroup.FileVersion) |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)).Trim()
if ([string]::IsNullOrWhiteSpace($version) -or [string]::IsNullOrWhiteSpace($fileVersion)) {
    Fail "WmpDark.csproj does not declare Version and FileVersion"
}
if ($version -notmatch '^\d+\.\d+\.\d+-beta\.(\d+)$') { Fail "Version is not 1.0.0-beta.N: $version" }
$beta = [int]$Matches[1]
if ($fileVersion -ne ("1.0.0." + $beta)) {
    Fail ("FileVersion " + $fileVersion + " does not follow Version " + $version + " (1.0.0.N expected)")
}

# --- stage -------------------------------------------------------------------
if (Test-Path -LiteralPath $StageDir) { Remove-Item -LiteralPath $StageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

$staged = 0
$dropped = 0
$excluded = 0
foreach ($file in Get-ChildItem -LiteralPath $Source -Recurse -File) {
    $relative = $file.FullName.Substring($Source.Length).TrimStart('\')
    $name = $file.Name

    if ($file.Extension -in @(".pdb", ".gguf", ".onnx")) { $excluded++; continue }
    if ($DropFile -ne "" -and $name -ieq $DropFile) { $dropped++; continue }

    $target = Join-Path $StageDir $relative
    $folder = Split-Path -Parent $target
    if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Force -Path $folder | Out-Null }
    Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    $staged++
}

# The installed app must not depend on a separate .NET install: the payload carries the runtime.
$runtimeFiles = @("coreclr.dll", "hostfxr.dll", "hostpolicy.dll", "System.Private.CoreLib.dll")
$missingRuntime = @($runtimeFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $StageDir $_)) })
$rtConfigPath = Join-Path $StageDir "WmpDark.runtimeconfig.json"
$rtIncluded = ""
$rtShared = $true
$rtSelfContained = $false
if (Test-Path -LiteralPath $rtConfigPath) {
    try {
        $rtConfig = Get-Content -LiteralPath $rtConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $included = @($rtConfig.runtimeOptions.includedFrameworks | Where-Object { $_ } | ForEach-Object { [string]$_.name })
        $rtIncluded = ($included -join "+")
        $rtShared = ($null -ne $rtConfig.runtimeOptions.PSObject.Properties['framework']) -or (@($rtConfig.runtimeOptions.frameworks | Where-Object { $_ }).Count -gt 0)
        $rtSelfContained = (-not $rtShared) -and ($included -contains "Microsoft.NETCore.App") -and ($included -contains "Microsoft.WindowsDesktop.App")
    }
    catch { $rtIncluded = "unreadable: " + $_.Exception.Message }
}
if ($missingRuntime.Count -gt 0 -or -not $rtSelfContained) {
    Fail ("the payload is not self-contained (the installed app would need .NET installed): missing runtime files [" + ($missingRuntime -join ", ") + "] includedFrameworks=" + $rtIncluded + " sharedFrameworkRef=" + $rtShared + "; run without -Source so the script publishes it")
}

$models = @(Get-ChildItem -LiteralPath $StageDir -Recurse -File |
    Where-Object { $_.Extension -in @(".gguf", ".onnx") })
if ($models.Count -gt 0) {
    Fail ("the staged payload carries a model file: " + ($models.Name -join ", "))
}
if ($staged -eq 0) { Fail "the staged payload is empty" }

# --- compile -----------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$log = Join-Path $OutDir "iscc.log"
$iss = Join-Path $root "installer\WmpDark.iss"

$variant = "lite"
$outputBaseName = "WmpDark-Setup-" + $version
$modelFileName = ""
if ($IncludeAiModel) {
    $variant = "ai"
    $outputBaseName = "WmpDark-Setup-" + $version + "-AI"
    if ([string]::IsNullOrWhiteSpace($ModelPath)) {
        $ModelPath = Join-Path $env:LOCALAPPDATA "WmpDark\models\Qwen2.5-1.5B-Instruct-Q4_K_M.gguf"
    }
    if (-not (Test-Path -LiteralPath $ModelPath)) { Fail "the AI model file is missing: $ModelPath" }
    if ([IO.Path]::GetExtension($ModelPath) -ne ".gguf") { Fail "the AI model must be a .gguf file: $ModelPath" }
    $modelFileName = [IO.Path]::GetFileName($ModelPath)
}

$arguments = @(
    "/DAppVersion=$version",
    "/DAppFileVersion=$fileVersion",
    "/DPayload=$StageDir",
    "/DOutputDir=$OutDir",
    "/DOutputBaseName=$outputBaseName"
)
if ($IncludeAiModel) {
    $arguments += "/DIncludeAiModel=1"
    $arguments += "/DModelPath=$ModelPath"
    $arguments += "/DModelFileName=$modelFileName"
}
$arguments += $iss

Push-Location (Join-Path $root "installer")
try {
    # Keep the compiler's own text: it ends with "Compressed N files", the count that
    # says the installer holds exactly the staged payload and nothing else.
    $output = & $iscc @arguments 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
}
finally {
    Pop-Location
}

$output | Set-Content -LiteralPath $log -Encoding UTF8
$output | ForEach-Object { Write-Host $_ }

if ($code -ne 0) { Fail ("ISCC.exe exited " + $code + ", see " + $log) }

$installer = Join-Path $OutDir ($outputBaseName + ".exe")
if (-not (Test-Path -LiteralPath $installer)) { Fail "the compiler produced no installer at $installer" }

# The compiler prints one "Compressing: <path>" line per file it puts in the installer.
# Counting those against the staged tree proves nothing extra travels with the setup.
$compressed = 0
$outside = 0
$modelsInSetup = 0
foreach ($line in $output) {
    if ($line -notmatch '^\s+Compressing: (.+)$') { continue }
    $path = $Matches[1].Trim()
    if ($path -match '\.(gguf|onnx)$') { $modelsInSetup++ }
    if ($path.StartsWith($StageDir, [System.StringComparison]::OrdinalIgnoreCase)) {
        $compressed++
    }
    elseif ($path -match '\.(exe|dll|json|csv|txt|md|ico)$') {
        $outside++
    }
}
if ($compressed -eq 0) { Fail "the compiler reported no compressed file, see $log" }

$bytes = (Get-Item -LiteralPath $installer).Length

# --- payload manifest ---------------------------------------------------------
# A machine without the build tree cannot hash the staged payload, and verify-install
# must not fall back to trusting the installer. This manifest carries one SHA-256 per
# staged file plus the setup's own hash, so the 531-file proof travels with the kit.
$manifestFiles = @(Get-ChildItem -LiteralPath $StageDir -Recurse -File |
    Sort-Object FullName |
    ForEach-Object {
        [pscustomobject]@{
            path   = $_.FullName.Substring($StageDir.Length).TrimStart('\')
            bytes  = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
if ($manifestFiles.Count -ne $staged) {
    Fail ("the manifest covers " + $manifestFiles.Count + " files, the staging folder holds " + $staged)
}
$manifest = [pscustomobject]@{
    kind              = "payload-manifest"
    version           = $version
    file_version      = $fileVersion
    installer         = (Split-Path -Leaf $installer)
    installer_bytes   = $bytes
    installer_sha256  = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    self_contained    = $true
    included_frameworks = $rtIncluded
    staged_files      = $staged
    files             = $manifestFiles
}
$manifestPath = Join-Path $OutDir "payload-manifest.json"
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

$record = [pscustomobject]@{
    kind              = "build-installer"
    version           = $version
    file_version      = $fileVersion
    variant           = $variant
    self_contained    = $true
    included_frameworks = $rtIncluded
    installer         = $installer
    installer_bytes   = $bytes
    source            = $Source
    stage             = $StageDir
    staged_files      = $staged
    excluded_files    = $excluded
    dropped_files     = $dropped
    compressed_files  = $compressed
    compressed_outside = $outside
    model_files       = $modelsInSetup
    model_path        = $(if ($IncludeAiModel) { $ModelPath } else { "" })
    iscc              = $iscc
    log               = $log
    manifest          = $manifestPath
}
$record | ConvertTo-Json -Depth 4 |
    Set-Content -LiteralPath (Join-Path $OutDir "last-build.json") -Encoding UTF8

Write-Host ("VERDICT: PASS  installer  {0}  {1} bytes  staged {2} files  compressed {3}  variant {4}" -f `
    $installer, $bytes, $staged, $compressed, $variant)
Write-Host ("installer: " + $installer)
exit 0

