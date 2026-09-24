param(
    [string]$ProjectRoot,
    [ValidateSet('status', 'updates-on', 'updates-off')]
    [string]$Action = 'status'
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}
$ProjectRoot = [System.IO.Path]::GetFullPath($ProjectRoot)
$launcher = Join-Path $ProjectRoot 'GXBRIEL_ZAPRET.cmd'
$updateTaskName = 'GXBRIEL_ZAPRET List Update'

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-Administrator {
    if (-not (Test-Administrator)) { throw 'Administrator rights are required for scheduled task changes.' }
}

function Get-TaskState {
    param([string]$Name)
    $task = Get-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue
    if (-not $task) { return 'OFF' }
    $action = @($task.Actions | Select-Object -First 1)
    $portable = $action.Count -gt 0 -and ([string]($action[0].Arguments)).Contains($launcher)
    if ($portable) { return "ON ($($task.State))" }
    return 'STALE PATH'
}

function Get-PropertyValueSafe {
    param(
        [object]$InputObject,
        [string]$Name,
        $Default = $null
    )

    if ($null -eq $InputObject) { return $Default }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $Default }
    return $property.Value
}

function Test-ZapretServiceOwnedByProject {
    param(
        [object]$ServiceKey,
        [string]$Root
    )

    $normalizedRoot = $Root.TrimEnd('\')
    $serviceBundle = [string](Get-PropertyValueSafe -InputObject $ServiceKey -Name 'zapret-bundle' -Default '')
    if (-not [string]::IsNullOrWhiteSpace($serviceBundle)) {
        return ($serviceBundle.TrimEnd('\') -ieq $normalizedRoot)
    }

    $imagePath = [string](Get-PropertyValueSafe -InputObject $ServiceKey -Name 'ImagePath' -Default '')
    return (-not [string]::IsNullOrWhiteSpace($imagePath) -and
        $imagePath.IndexOf($normalizedRoot + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0)
}

function Get-UniversalAutostartState {
    $service = Get-Service -Name 'zapret' -ErrorAction SilentlyContinue
    $state = $null
    $statePath = Join-Path $ProjectRoot 'config\autostart-state.json'
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        try { $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } catch {}
    }
    $stateProfile = [string](Get-PropertyValueSafe -InputObject $state -Name 'autostart_profile' -Default '')
    $profilePath = [string](Get-PropertyValueSafe -InputObject $state -Name 'autostart_profile_path' -Default '')

    if ($service) {
        $serviceKey = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\zapret' -ErrorAction SilentlyContinue
        $start = [int](Get-PropertyValueSafe -InputObject $serviceKey -Name 'Start' -Default 3)
        $serviceProfile = [string](Get-PropertyValueSafe -InputObject $serviceKey -Name 'zapret-profile' -Default '')
        $profile = if (-not [string]::IsNullOrWhiteSpace($serviceProfile)) { $serviceProfile } elseif (-not [string]::IsNullOrWhiteSpace($stateProfile)) { $stateProfile } else { '-' }
        if (-not (Test-ZapretServiceOwnedByProject -ServiceKey $serviceKey -Root $ProjectRoot)) {
            return "STALE PATH | profile: $profile"
        }
        if (-not [string]::IsNullOrWhiteSpace($profilePath) -and -not (Test-Path -LiteralPath $profilePath -PathType Leaf)) {
            return "BROKEN (PROFILE MISSING) | profile: $profile"
        }
        if (-not [string]::IsNullOrWhiteSpace($stateProfile) -and -not [string]::IsNullOrWhiteSpace($serviceProfile) -and $stateProfile -ne $serviceProfile) {
            return "STALE PROFILE | profile: $profile"
        }
        if ($start -ne 2 -or $service.Status -ne 'Running') { return "BROKEN ($($service.Status)) | profile: $profile" }
        return "ON ($($service.Status)) | profile: $profile"
    }

    $taskName = [string](Get-PropertyValueSafe -InputObject $state -Name 'entry_name' -Default 'GXBRIEL_ZAPRET_Autostart')
    if ([string]::IsNullOrWhiteSpace($taskName)) { $taskName = 'GXBRIEL_ZAPRET_Autostart' }
    $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    if (-not $task) { return 'OFF' }

    $actions = @($task.Actions)
    $command = if ($actions.Count -gt 0) { ('"{0}" {1}' -f [string]$actions[0].Execute, [string]$actions[0].Arguments).Trim() } else { '' }
    $ownedByProject = ($command.IndexOf($ProjectRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0)
    $ownedWinwsCount = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue | Where-Object {
        $commandLine = [string]$_.CommandLine
        $executablePath = [string]$_.ExecutablePath
        (-not [string]::IsNullOrWhiteSpace($commandLine) -and $commandLine.IndexOf($ProjectRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
        (-not [string]::IsNullOrWhiteSpace($executablePath) -and $executablePath.StartsWith($ProjectRoot, [StringComparison]::OrdinalIgnoreCase))
    }).Count
    $profile = if (-not [string]::IsNullOrWhiteSpace($stateProfile)) { $stateProfile } else { '-' }
    $runtimeState = if ($ownedWinwsCount -gt 0) { 'Running' } else { [string]$task.State }

    if (-not $ownedByProject) { return "STALE TASK ($runtimeState) | profile: $profile" }
    if (-not [string]::IsNullOrWhiteSpace($profilePath) -and -not (Test-Path -LiteralPath $profilePath -PathType Leaf)) {
        return "STALE PROFILE ($runtimeState) | profile: $profile"
    }
    if ($ownedWinwsCount -gt 0 -or $task.State -eq 'Running') { return "ON ($runtimeState) | profile: $profile" }
    return "BROKEN ($runtimeState) | profile: $profile"
}

switch ($Action) {
    'status' {
        [PSCustomObject]@{
            UniversalProfile = Get-UniversalAutostartState
            ListUpdates = Get-TaskState -Name $updateTaskName
        } | Format-List
    }
    'updates-on' {
        Assert-Administrator
        Unregister-ScheduledTask -TaskName $updateTaskName -Confirm:$false -ErrorAction SilentlyContinue
        Write-Host '[OK] Automatic endpoint capture is disabled permanently. Use menu item 4 manually.' -ForegroundColor Green
    }
    'updates-off' {
        Assert-Administrator
        Unregister-ScheduledTask -TaskName $updateTaskName -Confirm:$false -ErrorAction SilentlyContinue
        Write-Host '[OK] Automatic list updates disabled.' -ForegroundColor Green
    }
}
