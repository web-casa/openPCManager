# Publishes openPCManager portable builds (app + pcctl ONLY, never OpenPCManager.Helper.exe)
# and optionally stages installed builds (app + pcctl + OpenPCManager.Helper.exe) into
# artifacts\installer-stage\<variant>, compiling tools\installer.iss when ISCC.exe is available.
# With -IncludeFrameworkDependent, also publishes framework-dependent (fd) variants.
# With -PackageRelease, zips portable builds, copies setup EXEs, and writes SHA256SUMS.txt and winget-hashes.txt into artifacts\release\.
# The app goes last so that where the projects share a runtime file the desktop one stays.
# Close an instance running from the target folder first.
param(
    [ValidateSet('win-arm64', 'win-x64')][string[]]$Rid = @('win-arm64', 'win-x64'),
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$DotNet = 'dotnet',
    [string]$AppVersion = '0.5.1',
    [switch]$IncludeInstallerStage,
    [switch]$IncludeFrameworkDependent,
    [switch]$PackageRelease)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src'

function Find-Iscc {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    return $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}

function Assert-Satellites([string]$Folder) {
    foreach ($lang in @('zh-Hans', 'zh-Hant', 'de')) {
        $dll = Join-Path $Folder "$lang\openPCManager.resources.dll"
        if (-not (Test-Path $dll)) {
            throw "Published folder $Folder is missing satellite resource DLL: $dll"
        }
    }
}

function Assert-NoHelper([string]$Folder) {
    $leakedHelpers = Get-ChildItem -Path $Folder -Filter 'OpenPCManager.Helper*' -Recurse -ErrorAction SilentlyContinue
    if ($leakedHelpers) {
        throw "Portable build $Folder must never include OpenPCManager.Helper files: $($leakedHelpers.FullName -join ', ')"
    }
}

function Copy-Notices([string]$Folder) {
    foreach ($notice in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        Copy-Item (Join-Path $PSScriptRoot "..\$notice") $Folder -Force
    }
}

$isccPath = if ($IncludeInstallerStage) { Find-Iscc } else { $null }
$variants = @(@{ SelfContained = $true; FolderPrefix = ''; Suffix = '' })
if ($IncludeFrameworkDependent) {
    $variants += @{ SelfContained = $false; FolderPrefix = 'fd-'; Suffix = '-fd' }
}

$instOut = Join-Path $Out 'installers'
$releaseDir = Join-Path $Out 'release'
if ($PackageRelease) {
    if (Test-Path $releaseDir) { Remove-Item $releaseDir -Recurse -Force }
    New-Item -ItemType Directory -Force $releaseDir | Out-Null
}
if ($IncludeInstallerStage -and $isccPath) {
    if (Test-Path $instOut) { Remove-Item $instOut -Recurse -Force }
    New-Item -ItemType Directory -Force $instOut | Out-Null
}

foreach ($runtime in $Rid) {
    $arch = if ($runtime -eq 'win-arm64') { 'arm64' } else { 'x64' }
    foreach ($variant in $variants) {
        $scFlag = if ($variant.SelfContained) { '--self-contained' } else { '--no-self-contained' }
        $folderName = "$($variant.FolderPrefix)$runtime"
        $target = Join-Path $Out $folderName
        if (Test-Path $target) {
            Remove-Item -Path $target -Recurse -Force
        }
        foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.App') {
            & $DotNet publish (Join-Path $source $project) -c Release -r $runtime $scFlag -o $target -v q
            if ($LASTEXITCODE -ne 0) { throw "publishing $project for $folderName failed" }
        }
        Copy-Notices $target
        Assert-NoHelper $target
        Assert-Satellites $target
        "$folderName (portable) -> $((Resolve-Path $target).Path)"

        if ($PackageRelease) {
            $zipName = "openPCManager-$AppVersion-$runtime$($variant.Suffix)-portable.zip"
            $zipPath = Join-Path $releaseDir $zipName
            Compress-Archive -Path (Join-Path $target '*') -DestinationPath $zipPath -CompressionLevel Optimal
            "$folderName (zip) -> $zipPath"
        }

        if ($IncludeInstallerStage) {
            $stage = Join-Path (Join-Path $Out 'installer-stage') $folderName
            if (Test-Path $stage) {
                Remove-Item -Path $stage -Recurse -Force
            }
            New-Item -ItemType Directory -Force $stage | Out-Null
            foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.Helper', 'OpenPCManager.App') {
                & $DotNet publish (Join-Path $source $project) -c Release -r $runtime $scFlag -o $stage -v q
                if ($LASTEXITCODE -ne 0) { throw "publishing $project for installer stage $folderName failed" }
            }
            Copy-Notices $stage
            Assert-Satellites $stage
            if (-not (Test-Path (Join-Path $stage 'OpenPCManager.Helper.exe'))) {
                throw "installer stage $stage is missing OpenPCManager.Helper.exe"
            }
            "$folderName (installer-stage) -> $((Resolve-Path $stage).Path)"

            if ($isccPath) {
                $iss = Join-Path $PSScriptRoot 'installer.iss'
                & $isccPath "/DArch=$arch" "/DAppVersion=$AppVersion" "/DVariantSuffix=$($variant.Suffix)" "/DSourceDir=$stage" "/DOutputDir=$instOut" $iss
                if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed for $folderName" }
                $setupFile = Join-Path $instOut "openPCManager-$AppVersion-win-$arch$($variant.Suffix)-setup.exe"
                if (-not (Test-Path $setupFile)) {
                    throw "Expected installer output not found: $setupFile"
                }
                "$folderName (installer) -> $setupFile"
                if ($PackageRelease) {
                    Copy-Item $setupFile $releaseDir -Force
                }
            } else {
                "$folderName (installer): ISCC.exe not found; staged folder ready for Inno Setup."
            }
        }
    }
}

if ($PackageRelease) {
    $sumLines = Get-ChildItem -Path $releaseDir -File |
        Where-Object { $_.Name -notin @('SHA256SUMS.txt', 'winget-hashes.txt') } |
        Sort-Object Name |
        ForEach-Object {
            "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)  $($_.Name)"
        }
    $sumPath = Join-Path $releaseDir 'SHA256SUMS.txt'
    $sumLines | Set-Content -Path $sumPath -Encoding ascii
    "SHA256SUMS -> $sumPath"

    $wingetLines = @("# openPCManager $AppVersion WinGet InstallerSha256 values")
    foreach ($wingetArch in @('x64', 'arm64')) {
        $setupName = "openPCManager-$AppVersion-win-$wingetArch-setup.exe"
        $setupPath = Join-Path $releaseDir $setupName
        if (Test-Path $setupPath) {
            $hash = (Get-FileHash $setupPath -Algorithm SHA256).Hash
            $wingetLines += "${wingetArch}: $setupName  InstallerSha256: $hash"
        } else {
            $wingetLines += "# ${wingetArch}: $setupName (not built)"
        }
    }
    $wingetPath = Join-Path $releaseDir 'winget-hashes.txt'
    $wingetLines | Set-Content -Path $wingetPath -Encoding ascii
    "WinGet hashes -> $wingetPath"
}
