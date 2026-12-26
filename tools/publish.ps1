# Publishes openPCManager portable builds (app + pcctl ONLY, never OpenPCManager.Helper.exe)
# and optionally stages installed builds (app + pcctl + OpenPCManager.Helper.exe) into
# artifacts\installer-stage\<rid>, compiling tools\installer.iss when ISCC.exe is available.
# The app goes last so that where the projects share a runtime file the desktop one stays.
# Close an instance running from the target folder first.
param(
    [ValidateSet('win-arm64', 'win-x64')][string[]]$Rid = @('win-arm64', 'win-x64'),
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$DotNet = 'dotnet',
    [switch]$IncludeInstallerStage)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src'
foreach ($runtime in $Rid) {
    $target = Join-Path $Out $runtime
    if (Test-Path $target) {
        Get-ChildItem -Path $target -Filter 'OpenPCManager.Helper*' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -Recurse
    }
    foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.App') {
        & $DotNet publish (Join-Path $source $project) -c Release -r $runtime --self-contained -o $target -v q
        if ($LASTEXITCODE -ne 0) { throw "publishing $project for $runtime failed" }
    }
    # The licences have to travel with what they cover.
    foreach ($notice in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        Copy-Item (Join-Path $PSScriptRoot "..\$notice") $target -Force
    }
    $leakedHelpers = Get-ChildItem -Path $target -Filter 'OpenPCManager.Helper*' -Recurse -ErrorAction SilentlyContinue
    if ($leakedHelpers) {
        throw "portable build $target must never include OpenPCManager.Helper files: $($leakedHelpers.FullName -join ', ')"
    }
    "$runtime (portable) -> $((Resolve-Path $target).Path)"

    if ($IncludeInstallerStage) {
        $stage = Join-Path (Join-Path $Out 'installer-stage') $runtime
        if (Test-Path $stage) {
            Remove-Item -Path $stage -Recurse -Force
        }
        New-Item -ItemType Directory -Force $stage | Out-Null
        foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.Helper', 'OpenPCManager.App') {
            & $DotNet publish (Join-Path $source $project) -c Release -r $runtime --self-contained -o $stage -v q
            if ($LASTEXITCODE -ne 0) { throw "publishing $project for installer stage $runtime failed" }
        }
        foreach ($notice in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
            Copy-Item (Join-Path $PSScriptRoot "..\$notice") $stage -Force
        }
        if (-not (Test-Path (Join-Path $stage 'OpenPCManager.Helper.exe'))) {
            throw "installer stage $stage is missing OpenPCManager.Helper.exe"
        }
        "$runtime (installer-stage) -> $((Resolve-Path $stage).Path)"

        $iscc = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($iscc) {
            $arch = if ($runtime -eq 'win-arm64') { 'arm64' } else { 'x64' }
            $iss = Join-Path $PSScriptRoot 'installer.iss'
            $instOut = Join-Path $Out 'installers'
            & $iscc.Source "/DArch=$arch" "/DSourceDir=$stage" "/DOutputDir=$instOut" $iss
            if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed for $runtime" }
            "$runtime (installer) -> $instOut"
        } else {
            "$runtime (installer): ISCC.exe not found on PATH; staged folder ready for Inno Setup."
        }
    }
}
