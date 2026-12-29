# Renders the app screens the site uses, off screen, from made-up cache files.
#   powershell -ExecutionPolicy Bypass -File website\tools\shots.ps1 -Exe <openPCManager.exe> -Out <dir>
# Nothing from this PC appears in the pictures: the app is confined to a temporary test root.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Temp\opcm-web-shots-root'
if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
New-Item -ItemType Directory -Force $root | Out-Null
[IO.File]::WriteAllBytes((Join-Path $root '.openpcmanager-test-root'), [Text.Encoding]::UTF8.GetBytes('openpcmanager-test-root-v1'))

# Old enough to pass the minimum age rules.
$old = (Get-Date).AddDays(-30)
$sets = @{
  'local\Temp' = 14, 38MB
  'local\Microsoft\Edge\User Data\Default\Cache\Cache_Data' = 40, 21MB
  'local\Google\Chrome\User Data\Default\Cache\Cache_Data' = 36, 27MB
  'local\Microsoft\Windows\Explorer' = 6, 16MB
  'local\CrashDumps' = 3, 120MB
  'local\npm-cache\_cacache\content-v2' = 24, 33MB
  'local\pip\cache\http' = 12, 29MB
  'local\Microsoft\Windows\INetCache\IE' = 10, 9MB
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

$settings = Join-Path $root 'settings.json'
$shots = [ordered]@{
  'simple-home'  = '--shell', 'Simple', '--page', 'Home'
  'classic-home' = '--shell', 'Classic', '--page', 'Home'
  'simple-clean' = '--shell', 'Simple', '--page', 'Cleanup', '--open', 'scan'
}
foreach ($lang in 'zh-Hans', 'en') {
  New-Item -ItemType Directory -Force (Join-Path $Out $lang) | Out-Null
  foreach ($theme in 'Light', 'Dark') {
    foreach ($name in $shots.Keys) {
      $png = Join-Path $Out ("{0}\{1}-{2}.png" -f $lang, $name, $theme.ToLower())
      $all = @('--lang', $lang, '--theme', $theme, '--size', '1280x820', '--scan-root', $root, '--settings', $settings, '--screenshot', "`"$png`"") + $shots[$name]
      $process = Start-Process -FilePath $Exe -ArgumentList $all -PassThru -WindowStyle Hidden
      if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id -Force; Write-Warning "$lang $name $theme timed out" }
      elseif (-not (Test-Path $png)) { Write-Warning "$lang $name $theme produced nothing (exit $($process.ExitCode))" }
    }
  }
}
Remove-Item -LiteralPath $root -Recurse -Force
Write-Output "screens written to $Out"
