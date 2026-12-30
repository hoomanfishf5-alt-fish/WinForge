# Headless replacements for WinUtil's UI-bound helpers.
$global:WinForgeErrors = 0
$sync.winutildir = Join-Path $env:LOCALAPPDATA 'WinForge'
$null = New-Item -ItemType Directory -Path $sync.winutildir -Force -ErrorAction SilentlyContinue

function Write-WinUtilLog { param($Message, $Level = 'INFO', $Component)
    if ($Level -eq 'ERROR') { $global:WinForgeErrors++; Write-Host "ERROR: $Message" } }
function Write-WinUtilErrorRecord { param($ErrorRecord, $Context)
    $global:WinForgeErrors++; Write-Host "ERROR: $Context $ErrorRecord" }
function Step-WinUtilJob { param($Status, $Percent, $State) if ($Status) { Write-Host $Status } }
function Show-WinUtilMessage { param($Message, $Title, $Button = 'OK', $Icon)
    Write-Host "$Title - $Message"; if ($Button -like 'YesNo*') { 'No' } else { 'OK' } }
function Invoke-WPFUIThread { param($ScriptBlock) }
function Set-WinUtilTaskbaritem { param($state, $value, $overlay, $description) }
function Invoke-WinutilThemeChange { param($theme) }
function Write-WinUtilJobBanner { }
function Invoke-WPFRunspace { param($ScriptBlock, $ArgumentList, $ParameterList) & $ScriptBlock @ArgumentList }
function Measure-WinUtilStep { param($Scope, $Name, $ScriptBlock) & $ScriptBlock }
function Start-WinUtilJob {
    param($Name, $Description, $ScriptBlock, $ArgumentList, [hashtable]$Parameters = @{}, [switch]$QueueIfBusy)
    & $ScriptBlock @Parameters
}
