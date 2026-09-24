param(
    [string]$RootPath = (Split-Path -Parent $PSScriptRoot),
    [switch]$SkipListUpdate,
    [switch]$SkipTests,
    [switch]$NoServiceInstall,
    [switch]$MaintenanceOnly,
    [switch]$CheckOnly,
    [switch]$RestoreOnly,
    [switch]$RepairOnly,
    [switch]$UninstallOnly,
    [switch]$DeepSearch,
    [switch]$FullVerifyOnly,
    [switch]$VerifyWorkOnly,
    [switch]$MonitorOnly,
    [switch]$MonitorLoop,
    [switch]$DebugBundleOnly,
    [switch]$AssumeYes
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = "Stop"

$modulePath = Join-Path $PSScriptRoot "gx-core.psm1"
Import-Module $modulePath -Force

$mode = "install"
if ($CheckOnly) { $mode = "check" }
elseif ($RestoreOnly) { $mode = "restore" }
elseif ($MaintenanceOnly) { $mode = "maintenance" }
elseif ($UninstallOnly) { $mode = "uninstall" }
elseif ($RepairOnly) { $mode = "repair" }
elseif ($MonitorOnly) { $mode = "monitor" }
elseif ($MonitorLoop) { $mode = "monitor-loop" }
elseif ($DebugBundleOnly) { $mode = "debugbundle" }
elseif ($VerifyWorkOnly) { $mode = "verify-work" }
elseif ($FullVerifyOnly) { $mode = "full-verify" }
elseif ($DeepSearch) { $mode = "deep" }

Invoke-GxScenario -RootPath $RootPath -Mode $mode -AssumeYes:$AssumeYes -SkipListUpdate:$SkipListUpdate -SkipTests:$SkipTests -NoServiceInstall:$NoServiceInstall -DeepSearch:$DeepSearch
