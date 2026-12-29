# Renders each theme style off screen from made-up cache files, for review.
#   powershell -ExecutionPolicy Bypass -File tools\theme-shots.ps1 -Exe <openPCManager.exe> -Out <dir> [-Styles clay,flat]
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out,
      [string]$Styles = 'sky-blue,clay,flat,ink,pixel,neon,aurora,botanical,riso', [string]$Lang = 'zh-Hans',
      [string]$Pages = 'classic-home,simple-home,classic-more,simple-clean')
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Temp\opcm-theme-shots-root'
if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
New-Item -ItemType Directory -Force $root, $Out | Out-Null
[IO.File]::WriteAllBytes((Join-Path $root '.openpcmanager-test-root'), [Text.Encoding]::UTF8.GetBytes('openpcmanager-test-root-v1'))

$old = (Get-Date).AddDays(-30)
$sets = @{
  'local\Temp' = 14, 38MB
  'local\Microsoft\Edge\User Data\Default\Cache\Cache_Data' = 40, 21MB
  'local\Google\Chrome\User Data\Default\Cache\Cache_Data' = 36, 27MB
  'local\Microsoft\Windows\Explorer' = 6, 16MB
  'local\CrashDumps' = 3, 120MB
  'local\npm-cache\_cacache\content-v2' = 24, 33MB
  'local\D3DSCache' = 8, 14MB
}
foreach ($dir in $sets.Keys) {
  $path = Join-Path $root $dir
  New-Item -ItemType Directory -Force $path | Out-Null
  $count, $size = $sets[$dir]
  for ($i = 0; $i -lt $count; $i++) {
    $name = if ($dir -like '*Explorer') { "thumbcache_$i.db" } elseif ($dir -like '*CrashDumps') { "app$i.exe.$i.dmp" } else { "f_{0:x6}.tmp" -f ($i * 977 + 13) }
    $file = Join-Path $path $name
    $stream = [IO.File]::Create($file); $stream.SetLength([long]$size); $stream.Close()
    $item = Get-Item -LiteralPath $file; $item.LastWriteTime = $old; $item.CreationTime = $old; $item.LastAccessTime = $old
  }
}

$known = @{
  'classic-home' = '--shell', 'Classic', '--page', 'Home'
  'simple-home'  = '--shell', 'Simple', '--page', 'Home'
  'classic-more' = '--shell', 'Classic', '--page', 'More'
  'simple-clean' = '--shell', 'Simple', '--page', 'Cleanup', '--open', 'scan'
  'preview'      = '--shell', 'Simple', '--page', 'Cleanup', '--open', 'preview'
  'wizard'       = '--shell', 'Classic', '--page', 'Wizard'
  'settings'     = '--shell', 'Simple', '--page', 'Settings'
  'toolbox'      = '--shell', 'Classic', '--page', 'Toolbox'
  'tray'         = '--shell', 'Simple', '--open', 'tray'
}
$settings = Join-Path $root 'settings.json'
foreach ($style in $Styles -split ',') {
  foreach ($theme in 'Light', 'Dark') {
    foreach ($page in $Pages -split ',') {
      $png = Join-Path $Out ("{0}-{1}-{2}.png" -f $style, $theme.ToLower(), $page)
      if (Test-Path $png) { Remove-Item -LiteralPath $png }
      $all = @('--lang', $Lang, '--theme', $theme, '--style', $style, '--size', '1280x820', '--scan-root', $root, '--settings', $settings, '--screenshot', "`"$png`"") + $known[$page]
      $process = Start-Process -FilePath $Exe -ArgumentList $all -PassThru -WindowStyle Hidden
      if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id -Force; Write-Warning "$style $theme $page timed out" }
      elseif (-not (Test-Path $png)) { Write-Warning "$style $theme $page produced nothing (exit $($process.ExitCode))" }
    }
  }
}
Remove-Item -LiteralPath $root -Recurse -Force
Write-Output "screens written to $Out"
