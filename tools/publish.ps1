# Publishes the app and pcctl into one folder per architecture, self-contained.
# The app goes second, so that where the two share a runtime file the desktop one stays.
# Close an instance running from the target folder first.
param(
    [ValidateSet('win-arm64', 'win-x64')][string[]]$Rid = @('win-arm64', 'win-x64'),
    [string]$Out = (Join-Path $PSScriptRoot '..\artifacts'),
    [string]$DotNet = 'dotnet')

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src'
foreach ($runtime in $Rid) {
    $target = Join-Path $Out $runtime
    foreach ($project in 'OpenPCManager.Cli', 'OpenPCManager.App') {
        & $DotNet publish (Join-Path $source $project) -c Release -r $runtime --self-contained -o $target -v q
        if ($LASTEXITCODE -ne 0) { throw "publishing $project for $runtime failed" }
    }
    # The licences have to travel with what they cover.
    foreach ($notice in 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        Copy-Item (Join-Path $PSScriptRoot "..\$notice") $target
    }
    "$runtime -> $((Resolve-Path $target).Path)"
}
