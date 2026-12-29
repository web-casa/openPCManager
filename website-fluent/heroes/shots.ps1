# Real pictures of the floating orb (four modes) and the tray panel, off screen.
#   powershell -ExecutionPolicy Bypass -File website-fluent\heroes\shots.ps1 -Exe <openPCManager.exe> -Out <dir>
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Temp\opcm-hero-shots-root'
if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
New-Item -ItemType Directory -Force $root, $Out | Out-Null
[IO.File]::WriteAllBytes((Join-Path $root '.openpcmanager-test-root'), [Text.Encoding]::UTF8.GetBytes('openpcmanager-test-root-v1'))
$settings = Join-Path $root 'settings.json'
$shots = [ordered]@{ tray = @('--open', 'tray') }
foreach ($mode in 'Memory', 'Network', 'Game', 'Overview') { $shots["orb-$($mode.ToLower())"] = @('--open', 'monitor', '--mode', $mode) }
foreach ($theme in 'Light', 'Dark') {
  foreach ($name in $shots.Keys) {
    $png = Join-Path $Out ("{0}-{1}.png" -f $name, $theme.ToLower())
    $all = @('--lang', 'zh-Hans', '--theme', $theme, '--shell', 'Classic', '--scan-root', "`"$root`"", '--settings', "`"$settings`"", '--screenshot', "`"$png`"") + $shots[$name]
    $process = Start-Process -FilePath $Exe -ArgumentList $all -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id -Force; Write-Warning "$name $theme timed out" }
    elseif (-not (Test-Path $png)) { Write-Warning "$name $theme produced nothing (exit $($process.ExitCode))" }
  }
}
Remove-Item -LiteralPath $root -Recurse -Force
Write-Output "screens written to $Out"
