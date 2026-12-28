# Offline ECDSA P-256 rule-pack signing helper for openPCManager.
# Uses standalone tools/rulepack-sign.cs (.NET 11 file-based app); never prints or commits private keys.
param(
    [Parameter(Mandatory)][ValidateSet('KeyGen', 'Sign', 'Verify')][string]$Action,
    [string]$PrivateKey,
    [string]$PublicKey,
    [string]$KeyId = 'openpcmanager-rules-v1',
    [int]$Revision,
    [string]$RulesVersion,
    [string]$ChoicesJson,
    [string]$IniPath,
    [string]$OutPack,
    [string]$PackPath,
    [int]$ValidDays = 90,
    [string]$MinAppVersion = '',
    [string]$DotNet = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$toolCs = Join-Path $PSScriptRoot 'rulepack-sign.cs'

if (-not $DotNet) {
    if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT 'dotnet.exe'))) {
        $DotNet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    } else {
        $DotNet = 'dotnet'
    }
}

function Assert-OutsideRepo([string]$PathToCheck) {
    $fullTarget = [IO.Path]::GetFullPath($PathToCheck).TrimEnd('\', '/')
    $fullRepo = [IO.Path]::GetFullPath($repoRoot).TrimEnd('\', '/')
    if ($fullTarget.Equals($fullRepo, [StringComparison]::OrdinalIgnoreCase) -or
        $fullTarget.StartsWith("$fullRepo\", [StringComparison]::OrdinalIgnoreCase) -or
        $fullTarget.StartsWith("$fullRepo/", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'REFUSED: Private signing key must NOT be stored inside the repository.'
    }
}

switch ($Action) {
    'KeyGen' {
        if (-not $PrivateKey -or -not $PublicKey) {
            throw 'KeyGen requires -PrivateKey and -PublicKey.'
        }
        Assert-OutsideRepo $PrivateKey
        & $DotNet run $toolCs -- keygen $PrivateKey $PublicKey $repoRoot
        exit $LASTEXITCODE
    }
    'Sign' {
        if (-not $PrivateKey -or $Revision -lt 1 -or -not $RulesVersion -or -not $ChoicesJson -or -not $IniPath -or -not $OutPack) {
            throw 'Sign requires -PrivateKey, -Revision (>=1), -RulesVersion, -ChoicesJson, -IniPath, and -OutPack.'
        }
        $signArgs = @('sign', $PrivateKey, $KeyId, $Revision.ToString(), $RulesVersion, $ChoicesJson, $IniPath, $OutPack, $ValidDays.ToString())
        if ($MinAppVersion) { $signArgs += $MinAppVersion }
        & $DotNet run $toolCs -- @signArgs
        exit $LASTEXITCODE
    }
    'Verify' {
        if (-not $PackPath -or -not $PublicKey) {
            throw 'Verify requires -PackPath and -PublicKey.'
        }
        & $DotNet run $toolCs -- verify $PackPath $PublicKey
        exit $LASTEXITCODE
    }
}
