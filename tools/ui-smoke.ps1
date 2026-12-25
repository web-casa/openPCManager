# Clicks through first launch, interface switching and language switching with
# Windows UI Automation. Uses a throwaway settings file; real settings are untouched.
param([Parameter(Mandatory)][string]$Exe)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$work = Join-Path $env:TEMP ('pccare-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$settings = Join-Path $work 'settings.json'
$app = Start-Process $Exe -PassThru -ArgumentList "--settings `"$settings`""

function Find-One($property, $value, [int]$seconds = 15) {
    $byProcess = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id
    $condition = New-Object Windows.Automation.PropertyCondition $property, $value
    $end = (Get-Date).AddSeconds($seconds)
    do {
        foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $byProcess)) {
            $found = $window.FindFirst('Descendants', $condition)
            if ($found) { return $found }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "not found: $value"
}
function Find-Id($id) { Find-One ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id }
function Find-Name($name) { Find-One ([Windows.Automation.AutomationElement]::NameProperty) $name }
function Invoke-Id($id) { (Find-Id $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Select-Combo($id, $item) {
    $combo = Find-Id $id
    $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $type = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem)
    $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $item
    $both = New-Object Windows.Automation.AndCondition $type, $named
    $end = (Get-Date).AddSeconds(10)
    do {
        $option = $combo.FindFirst('Descendants', $both)
        if (-not $option) { Start-Sleep -Milliseconds 200 }
    } while (-not $option -and (Get-Date) -lt $end)
    if (-not $option) { throw "option not found: $item" }
    $option.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Assert-Setting($name, $expected) {
    $end = (Get-Date).AddSeconds(10)
    do {
        if ((Test-Path $settings) -and (Get-Content $settings -Raw | ConvertFrom-Json).$name -eq $expected) { "ok  $name = $expected"; return }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "setting $name is not $expected"
}

try {
    Invoke-Id 'Choose_Classic'
    Assert-Setting 'Shell' 'Classic'
    Invoke-Id 'SwitchShell'
    Assert-Setting 'Shell' 'Simple'
    Invoke-Id 'Nav_Settings'
    Select-Combo 'Settings_Language' 'English'
    Assert-Setting 'Language' 'en'
    $null = Find-Name 'Interface'
    'ok  settings page stays open in English'
    Select-Combo 'Settings_Theme' 'Dark'
    Assert-Setting 'Theme' 'Dark'
    Select-Combo 'Settings_Interface' 'Classic'
    Assert-Setting 'Shell' 'Classic'
    Invoke-Id 'Nav_Cleanup'
    $null = Find-Id 'Placeholder_Text'
    'ok  navigation works after switching'
    if ($app.HasExited) { throw 'app exited unexpectedly' }
    'PASS'
}
finally {
    if (-not $app.HasExited) { $app.Kill() }
    Remove-Item -Recurse -Force $work
}
