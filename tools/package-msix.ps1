# Stages and packages OpenPCManager for Microsoft Store MSIX (53660AlanM.openpcmanager).
# MSIX builds NEVER bundle OpenPCManager.Helper.exe (Store-compliant, user-mode only).
param(
    [ValidateSet('win-x64', 'win-arm64')][string[]]$Rid = @('win-x64', 'win-arm64'),
    [string]$AppVersion = '0.6.0',
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts\msix'),
    [string]$DotNet = 'dotnet')

$ErrorActionPreference = 'Stop'

function Find-MakeAppx {
    $cmd = Get-Command makeappx.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = 'C:\Program Files (x86)\Windows Kits\10\bin'
    if (Test-Path $kits) {
        return Get-ChildItem $kits -Filter 'makeappx.exe' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
    return $null
}

$source = Join-Path $PSScriptRoot '..\src'
$msixDir = Join-Path $PSScriptRoot '..\packaging\msix'
$templatePath = Join-Path $msixDir 'Package.appxmanifest.template'
$assetsDir = Join-Path $msixDir 'Assets'
if (-not (Test-Path $templatePath)) { throw "Missing manifest template: $templatePath" }
if (-not (Test-Path $assetsDir)) { throw "Missing MSIX assets dir: $assetsDir" }

if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force $Out | Out-Null

$bundleDir = Join-Path $Out 'bundle-input'
New-Item -ItemType Directory -Force $bundleDir | Out-Null
$makeAppx = Find-MakeAppx
$template = [System.IO.File]::ReadAllText((Resolve-Path $templatePath), [System.Text.Encoding]::UTF8)

foreach ($runtime in $Rid) {
    $arch = if ($runtime -eq 'win-arm64') { 'arm64' } else { 'x64' }
    $stage = Join-Path $Out "stage-$arch"
    New-Item -ItemType Directory -Force $stage | Out-Null

    foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.App') {
        & $DotNet publish (Join-Path $source $project) -c Release -r $runtime --self-contained -o $stage -v q
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $project ($runtime)" }
    }

    # Strictly forbid Helper binaries inside MSIX packages
    $leakedHelpers = Get-ChildItem -Path $stage -Filter 'OpenPCManager.Helper*' -Recurse -ErrorAction SilentlyContinue
    if ($leakedHelpers) {
        throw "MSIX stage $stage must never contain Helper binaries: $($leakedHelpers.FullName -join ', ')"
    }

    foreach ($lang in @('zh-Hans', 'zh-Hant', 'de')) {
        $dll = Join-Path $stage "$lang\openPCManager.resources.dll"
        if (-not (Test-Path $dll)) { throw "Missing satellite DLL in MSIX stage: $dll" }
    }

    Copy-Item (Join-Path $PSScriptRoot '..\LICENSE') $stage -Force
    Copy-Item (Join-Path $PSScriptRoot '..\THIRD-PARTY-NOTICES.md') $stage -Force

    $stageAssets = Join-Path $stage 'Assets'
    New-Item -ItemType Directory -Force $stageAssets | Out-Null
    Copy-Item (Join-Path $assetsDir '*.png') $stageAssets -Force

    $manifestText = $template.Replace('__VERSION__', $AppVersion).Replace('__ARCH__', $arch)
    $manifestPath = Join-Path $stage 'AppxManifest.xml'
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($manifestPath, $manifestText, $utf8NoBom)
    [xml]$null = Get-Content $manifestPath -Encoding UTF8 # validate XML

    Write-Host "Staged MSIX ($arch): $stage"

    if ($makeAppx) {
        $msixPath = Join-Path $bundleDir "OpenPCManager-$AppVersion-$arch.msix"
        & $makeAppx pack /o /d $stage /p $msixPath /nv
        if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed for $arch" }
        Write-Host "Packed MSIX ($arch): $msixPath"
    }
}

if ($makeAppx) {
    $bundlePath = Join-Path $Out "OpenPCManager-$AppVersion.msixbundle"
    & $makeAppx bundle /o /d $bundleDir /p $bundlePath /bv "$AppVersion.0"
    if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed" }
    Write-Host "Created MSIX bundle: $bundlePath"
}
else {
    Write-Warning "Windows SDK makeappx.exe not found on this machine. Staging folders and AppxManifest.xml are ready under $Out; install Windows 11 SDK to generate .msix/.msixbundle."
}
