param(
    [string]$RootPath = (Split-Path -Parent $PSScriptRoot),
    [string]$Mode = "",
    [string]$Option = "",
    [switch]$NonInteractive,
    [switch]$AssumeYes,
    [switch]$JsonOut,
    [string]$LogPath = "",
    [string]$ProfilePath = "",
    [string]$ProfileName = "",
    [switch]$NoPause
)

[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$OutputEncoding = [System.Text.UTF8Encoding]::new()

Set-StrictMode -Version 2.0
$ErrorActionPreference = "Stop"

function Resolve-FullLiteralPath {
    param([string]$Path)

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "Путь к проекту не задан."
    }

    $fullPath = [System.IO.Path]::GetFullPath($Path.Trim().Trim('"'))
    if (-not (Test-Path -LiteralPath $fullPath)) {
        throw "Путь не найден: $fullPath"
    }

    return (Get-Item -LiteralPath $fullPath).FullName
}

$resolvedRoot = Resolve-FullLiteralPath -Path $RootPath
$modulePath = Join-Path $resolvedRoot "services\gx-core.psm1"
if (-not (Test-Path -LiteralPath $modulePath)) {
    throw "Не найден gx-core.psm1: $modulePath"
}

Import-Module $modulePath -Force
$script:ListUpdateDurationSeconds = 60
if (Get-Command Set-GxRuntimeOptions -ErrorAction SilentlyContinue) {
    Set-GxRuntimeOptions -NonInteractive:$NonInteractive -LogPath $LogPath
}
Set-GxConsoleTheme -Clear

function Read-JsonSafe {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    try {
        $raw = Get-Content -LiteralPath $Path -Raw -ErrorAction Stop
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return $null
        }
        return $raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

function Resolve-BundlePathLocal {
    param([string]$BasePath)

    $root = Resolve-FullLiteralPath -Path $BasePath
    $probe = {
        param([string]$CandidatePath)
        return (
            (Test-Path -LiteralPath (Join-Path $CandidatePath "service.bat")) -and
            (Test-Path -LiteralPath (Join-Path $CandidatePath "core\winws.exe")) -and
            (Test-Path -LiteralPath (Join-Path $CandidatePath "profiles"))
        )
    }

    if (& $probe $root) {
        return $root
    }

    foreach ($directory in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending)) {
        if (& $probe $directory.FullName) {
            return $directory.FullName
        }
    }

    return $root
}

function Get-FileCountSafe {
    param(
        [string]$DirectoryPath,
        [string]$Filter = "*"
    )

    if (-not (Test-Path -LiteralPath $DirectoryPath)) {
        return 0
    }

    return @(Get-ChildItem -LiteralPath $DirectoryPath -File -Filter $Filter -ErrorAction SilentlyContinue).Count
}

# Get-ServiceStateSafe function
function Get-ServiceStateSafe {
    param([string]$Name)

    try {
        return (Get-Service -Name $Name -ErrorAction Stop).Status.ToString()
    } catch {
        return "NotInstalled"
    }
}

function Test-ScheduledTaskPresent {
    param([string]$TaskName)

    try {
        return ($null -ne (Get-ScheduledTask -TaskName $TaskName -ErrorAction Stop))
    } catch {
        return $false
    }
}

function Get-PropertyValueSafe {
    param(
        [object]$InputObject,
        [string]$Name,
        [object]$Default = $null
    )

    if ($null -eq $InputObject) {
        return $Default
    }

    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) {
        return $Default
    }

    return $property.Value
}

function Test-LeagueRunningLocal {
    $names = @("LeagueClient", "LeagueClientUx", "LeagueClientUxRender", "RiotClientServices")
    return ($null -ne (Get-Process -Name $names -ErrorAction SilentlyContinue | Select-Object -First 1))
}

function Test-LeagueGameRunningLocal {
    return ($null -ne (Get-Process -Name "League of Legends" -ErrorAction SilentlyContinue | Select-Object -First 1))
}

function Confirm-DefaultYesLocal {
    param([string]$Question)

    if ($NonInteractive -or $AssumeYes) {
        return $true
    }

    $answer = Read-Host "$Question [Y/n]"
    if ([string]::IsNullOrWhiteSpace($answer)) {
        return $true
    }
    return ($answer.Trim() -match '^(?i:y|yes|д|да)$')
}

function Test-LolWinwsProcessLocal {
    param([object]$ProcessRow)

    if ($null -eq $ProcessRow) {
        return $false
    }

    $commandLine = [string](Get-PropertyValueSafe -InputObject $ProcessRow -Name "CommandLine" -Default "")
    $responseMatch = [regex]::Match($commandLine, '@"(?<atquoted>[^\"]+)"|"@(?<quoted>[^\"]+)"|@(?<plain>[^\s\"]+)')
    if ($responseMatch.Success) {
        $responsePath = if ($responseMatch.Groups['atquoted'].Success) {
            $responseMatch.Groups['atquoted'].Value
        } elseif ($responseMatch.Groups['quoted'].Success) {
            $responseMatch.Groups['quoted'].Value
        } else {
            $responseMatch.Groups['plain'].Value
        }
        if (Test-Path -LiteralPath $responsePath -PathType Leaf) {
            $commandLine = [IO.File]::ReadAllText($responsePath)
        }
    }
    return (
        ($commandLine.IndexOf("list-lol.txt", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
        ($commandLine.IndexOf("ipset-lol.txt", [StringComparison]::OrdinalIgnoreCase) -ge 0)
    )
}

function Assert-MatchSafeModeLocal {
    param([string]$Mode)

    $safeModes = @("check", "lol-health", "list-update", "autostart-status", "gmode")
    $normalized = ([string]$Mode).ToLowerInvariant()
    if (($safeModes -contains $normalized) -or ($env:GX_ALLOW_DISRUPTIVE_VERIFY -eq "1")) {
        return
    }

    if (Test-LeagueGameRunningLocal) {
        throw "Идёт матч League of Legends. Режим '$Mode' заблокирован, потому что перезапускает bypass. Безопасные режимы: check, lol-health, list-update. Ручной override: GX_ALLOW_DISRUPTIVE_VERIFY=1."
    }
}

function Get-ActiveWinwsSnapshotLocal {
    param([string]$ProjectRoot)

    $rows = @()
    try {
        $rows = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction Stop)
    } catch {
        $rows = @()
    }

    if ($rows.Count -le 0) {
        return [PSCustomObject]@{
            Count = 0
            OwnedCount = 0
            ForeignCount = 0
            Display = "none"
            Risk = "clean"
        }
    }

    $escapedRoot = [regex]::Escape((Resolve-FullLiteralPath -Path $ProjectRoot))
    $owned = @($rows | Where-Object { [string]$_.CommandLine -match $escapedRoot })
    $foreign = @($rows | Where-Object { [string]$_.CommandLine -notmatch $escapedRoot })
    $first = [string]($rows | Select-Object -First 1).CommandLine
    $label = if ($foreign.Count -gt 0) {
        "ACTIVE {0}: {1} foreign, {2} project" -f $rows.Count, $foreign.Count, $owned.Count
    } else {
        "ACTIVE {0}: project runtime" -f $rows.Count
    }

    return [PSCustomObject]@{
        Count = $rows.Count
        OwnedCount = $owned.Count
        ForeignCount = $foreign.Count
        Display = $label
        Risk = if ($foreign.Count -gt 0) { "contaminated" } else { "active" }
        FirstCommandLine = $first
    }
}

function Get-LolFixProcessSnapshotLocal {
    param([string]$ProjectRoot)

    $rows = @()
    try {
        $rows = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction Stop | Where-Object { Test-LolWinwsProcessLocal -ProcessRow $_ })
    } catch {
        $rows = @()
    }

    return [PSCustomObject]@{
        Count = $rows.Count
        Pids = @($rows | Select-Object -ExpandProperty ProcessId)
        Display = if ($rows.Count -gt 0) { "RUNNING pid {0}" -f ((@($rows | Select-Object -ExpandProperty ProcessId)) -join ",") } else { "not running" }
    }
}

function Get-MovePlanSummaryLocal {
    param([string]$StatePath)

    $movePlan = Read-JsonSafe -Path (Join-Path $StatePath "move-plan.json")
    if (-not $movePlan) {
        return [PSCustomObject]@{ Display = "none"; MoveCount = 0 }
    }

    $entries = @(Get-PropertyValueSafe -InputObject $movePlan -Name "entries" -Default @())
    $moveCount = @($entries | Where-Object { [string](Get-PropertyValueSafe -InputObject $_ -Name "action" -Default "") -eq "move" }).Count
    $keepCount = @($entries | Where-Object { [string](Get-PropertyValueSafe -InputObject $_ -Name "action" -Default "") -eq "keep" }).Count
    return [PSCustomObject]@{
        Display = ("moves {0} | keep {1}" -f $moveCount, $keepCount)
        MoveCount = $moveCount
    }
}

function Get-LolCandidateSummaryLocal {
    param([string]$ProjectRoot)

    $selected = Read-JsonSafe -Path (Join-Path $ProjectRoot "config\selected-config.json")
    $savedProfilePath = [string](Get-PropertyValueSafe -InputObject $selected -Name "config_path" -Default "")
    $profilePath = if ((-not [string]::IsNullOrWhiteSpace($savedProfilePath)) -and (Test-Path -LiteralPath $savedProfilePath)) {
        $savedProfilePath
    } else {
        Join-Path $ProjectRoot "profiles\work\general (ALT12).bat"
    }
    $hostListPath = Join-Path $ProjectRoot "profiles\lists\list-lol.txt"
    $ipSetPath = Join-Path $ProjectRoot "profiles\lists\ipset-lol.txt"
    $profileOk = (Test-Path -LiteralPath $profilePath) -and ([IO.File]::ReadAllText($profilePath).IndexOf("list-lol.txt", [StringComparison]::OrdinalIgnoreCase) -ge 0)
    $hostCount = 0
    if (Test-Path -LiteralPath $hostListPath) {
        $hostCount = @(Get-Content -LiteralPath $hostListPath -ErrorAction SilentlyContinue | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
    }
    $ipCount = 0
    if (Test-Path -LiteralPath $ipSetPath) {
        $ipCount = @(Get-Content -LiteralPath $ipSetPath -ErrorAction SilentlyContinue | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count
    }
    $processState = Get-LolFixProcessSnapshotLocal -ProjectRoot $ProjectRoot
    $statePrefix = if ($profileOk) { $processState.Display } else { "missing" }

    return [PSCustomObject]@{
        ProfilePath = $profilePath
        ProfilePresent = $profileOk
        RunningCount = $processState.Count
        RunningPids = @($processState.Pids)
        Display = if ($profileOk) { "{0} | hostlist {1} | ipset {2}" -f $statePrefix, $hostCount, $ipCount } else { "missing" }
    }
}

function Get-BoolDisplay {
    param(
        [bool]$Value,
        [string]$TrueText = "ВКЛЮЧЕН",
        [string]$FalseText = "ВЫКЛЮЧЕН"
    )

    if ($Value) {
        return $TrueText
    }
    return $FalseText
}

function Format-CompactText {
    param(
        [string]$Text,
        [int]$MaxLength = 58
    )

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return ""
    }

    $value = $Text.Trim()
    if ($value.Length -le $MaxLength) {
        return $value
    }

    return ("{0}..." -f $value.Substring(0, [Math]::Max(0, $MaxLength - 3)))
}

function Get-UiWidth {
    param(
        [int]$MinWidth = 84,
        [int]$MaxWidth = 116
    )

    $width = 100
    try {
        $width = [int]$Host.UI.RawUI.WindowSize.Width
    } catch {
    }

    if ($width -lt 40) {
        $width = 100
    }

    return [Math]::Max($MinWidth, [Math]::Min($MaxWidth, $width - 2))
}

function Get-UiInnerWidth {
    param([int]$Width = (Get-UiWidth))

    return [Math]::Max(28, ($Width - 4))
}

function Get-UiHealthLabel {
    param([string]$Status)

    switch (($Status | ForEach-Object { [string]$_ }).ToUpperInvariant()) {
        "WORK" { return "WORKING" }
        "FULLY_WORKING" { return "WORKING" }
        "PAUSED" { return "PAUSED" }
        "SKIPPED_BY_GAMEMODE" { return "PAUSED" }
        default { return "BROKEN" }
    }
}

function Get-UiHealthColor {
    param([string]$Status)

    switch (($Status | ForEach-Object { [string]$_ }).ToUpperInvariant()) {
        "WORK" { return "Green" }
        "FULLY_WORKING" { return "Green" }
        "PAUSED" { return "Yellow" }
        "SKIPPED_BY_GAMEMODE" { return "Yellow" }
        default { return "Red" }
    }
}

function Write-UiPanelStart {
    param(
        [string]$Title,
        [string]$Color = "DarkCyan"
    )

    $width = Get-UiWidth
    $prefix = "┌─ $Title "
    $trail = "─" * [Math]::Max(0, $width - $prefix.Length - 1)
    Write-Host ""
    Write-Host ($prefix + $trail + "┐") -ForegroundColor $Color
    return $width
}

function Write-UiPanelLine {
    param(
        [string]$Text,
        [string]$Color = "Gray",
        [int]$Width = (Get-UiWidth)
    )

    $innerWidth = Get-UiInnerWidth -Width $Width
    Write-Host ("│ {0}" -f (Format-CompactText -Text $Text -MaxLength $innerWidth).PadRight($innerWidth)) -ForegroundColor $Color
}

function Write-UiPanelEnd {
    param(
        [string]$Color = "DarkCyan",
        [int]$Width = (Get-UiWidth)
    )

    Write-Host ("└" + ("─" * [Math]::Max(0, $Width - 2)) + "┘") -ForegroundColor $Color
}

function Write-UiSection {
    param([string]$Title)

    Write-Host ""
    Write-Host $Title -ForegroundColor Cyan
    Write-Host ("─" * [Math]::Min((Get-UiWidth), 40)) -ForegroundColor DarkCyan
}

function Get-ProjectSnapshot {
    param([string]$ProjectRoot)

    $bundlePath = Resolve-BundlePathLocal -BasePath $ProjectRoot
    $statePath = Join-Path $ProjectRoot "config"
    $repoRoot = Join-Path $bundlePath "profiles"
    $selectedState = Read-JsonSafe -Path (Join-Path $statePath "selected-config.json")
    $healthState = Read-JsonSafe -Path (Join-Path $statePath "last-health.json")
    $verifiedState = Read-JsonSafe -Path (Join-Path $statePath "verified-configs.json")
    $runtimeState = Read-JsonSafe -Path (Join-Path $statePath "runtime-status.json")
    $quickSeedStateRaw = Read-JsonSafe -Path (Join-Path $statePath "quick-seed-results.json")
    $quickSeedContract = [string](Get-PropertyValueSafe -InputObject $quickSeedStateRaw -Name "contract" -Default "")
    $quickSeedRecommendedRaw = Get-PropertyValueSafe -InputObject $quickSeedStateRaw -Name "recommended"
    $quickSeedLatency = [int](Get-PropertyValueSafe -InputObject $quickSeedRecommendedRaw -Name "latency_ms" -Default 0)
    $quickSeedState = if ($quickSeedContract -eq "GXBRIEL.QuickSeedResults.v2" -and $quickSeedLatency -gt 0) { $quickSeedStateRaw } else { $null }
    $effectiveState = if ($verifiedState) { $verifiedState } elseif ($quickSeedState) { $quickSeedState } else { $null }
    $autostartState = Read-JsonSafe -Path (Join-Path $statePath "autostart-state.json")
    $runtimeStatus = [string](Get-PropertyValueSafe -InputObject $runtimeState -Name "status" -Default "")
    $scenarioStatus = if (-not [string]::IsNullOrWhiteSpace($runtimeStatus)) {
        $runtimeStatus
    } else {
        ""
    }
    $pausedByGameMode = $scenarioStatus.Equals("paused", [StringComparison]::OrdinalIgnoreCase)

    $serviceState = Get-ServiceStateSafe -Name "zapret"
    $serviceDisplay = switch ($serviceState) {
        "Running" { "ЗАПУЩЕНА" }
        "Stopped" { "ОСТАНОВЛЕНА" }
        default { "НЕ УСТАНОВЛЕНА" }
    }

    $lastHealthDisplay = if ($pausedByGameMode) {
        "PAUSED"
    } elseif ($healthState) {
        $displayStatus = [string](Get-PropertyValueSafe -InputObject $healthState -Name "display_status" -Default "")
        if ([string]::IsNullOrWhiteSpace($displayStatus)) {
            [string](Get-PropertyValueSafe -InputObject $healthState -Name "overall_status" -Default "")
        } else {
            $displayStatus
        }
    } else {
        "НЕТ ДАННЫХ"
    }

    $verifiedRecommended = Get-PropertyValueSafe -InputObject $verifiedState -Name "recommended"
    $quickSeedRecommended = Get-PropertyValueSafe -InputObject $quickSeedState -Name "recommended"
    $recommendedConfig = if ($verifiedRecommended) {
        $recommendedName = [string](Get-PropertyValueSafe -InputObject $verifiedRecommended -Name "name" -Default "")
        $recommendedPath = [string](Get-PropertyValueSafe -InputObject $verifiedRecommended -Name "path" -Default "")
        if (-not [string]::IsNullOrWhiteSpace($recommendedName) -and -not [string]::IsNullOrWhiteSpace($recommendedPath) -and -not (Test-Path -LiteralPath $recommendedPath)) {
            "$recommendedName (missing)"
        } else {
            $recommendedName
        }
    } elseif ($quickSeedRecommended) {
        [string](Get-PropertyValueSafe -InputObject $quickSeedRecommended -Name "name" -Default "")
    } elseif ($selectedState) {
        $selectedName = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "config_name" -Default "")
        $selectedPath = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "profile_path" -Default "")
        if ([string]::IsNullOrWhiteSpace($selectedPath)) {
            $selectedPath = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "config_path" -Default "")
        }
        if (-not [string]::IsNullOrWhiteSpace($selectedName) -and -not [string]::IsNullOrWhiteSpace($selectedPath) -and -not (Test-Path -LiteralPath $selectedPath)) {
            "$selectedName (missing)"
        } else {
            $selectedName
        }
    } else {
        ""
    }

    $currentConfig = if ($selectedState) {
        $selectedName = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "config_name" -Default "")
        $selectedPath = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "profile_path" -Default "")
        if ([string]::IsNullOrWhiteSpace($selectedPath)) {
            $selectedPath = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "config_path" -Default "")
        }
        if (-not [string]::IsNullOrWhiteSpace($selectedName) -and -not [string]::IsNullOrWhiteSpace($selectedPath) -and -not (Test-Path -LiteralPath $selectedPath)) {
            "$selectedName (missing)"
        } else {
            $selectedName
        }
    } else {
        ""
    }
    $autostartStatus = if (Get-Command Get-GxManagedAutostartStatus -ErrorAction SilentlyContinue) {
        Get-GxManagedAutostartStatus -StatePath $statePath -BundlePath $bundlePath
    } else {
        $null
    }
    $autostartEnabled = [bool](Get-PropertyValueSafe -InputObject $selectedState -Name "autostart_enabled" -Default $false)
    $maintenanceEnabled = [bool](Get-PropertyValueSafe -InputObject $selectedState -Name "maintenance_enabled" -Default $false)
    $monitorEnabled = Test-ScheduledTaskPresent -TaskName "GXBRIEL_ZAPRET Monitor"
    $rawWorkCount = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot "work") -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count
    $rawBrokenCount = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot "broken") -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count
    $legacyStorageCount = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot "storage") -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count
    $legacyLabCount = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot "lab") -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count
    $legacyQuarantineCount = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot "quarantine") -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count

    $stateForCounts = $null
    $workCount = $rawWorkCount
    $brokenCount = $rawBrokenCount
    $labCount = 0
    $quarantineCount = 0
    $movePlanSummary = Get-MovePlanSummaryLocal -StatePath $statePath
    $pendingMoveCount = $movePlanSummary.MoveCount
    $qualityDisplay = if ($pendingMoveCount -gt 0) { "pending move-plan: $pendingMoveCount" } else { "" }
    $physicalDisplay = "WORK {0} | BROKEN {1}" -f $rawWorkCount, $rawBrokenCount
    $legacyDisplay = "legacy storage {0}" -f ($legacyStorageCount + $legacyLabCount + $legacyQuarantineCount)
    $winwsSnapshot = Get-ActiveWinwsSnapshotLocal -ProjectRoot $ProjectRoot
    $lolCandidate = Get-LolCandidateSummaryLocal -ProjectRoot $ProjectRoot
    $autostartDisplay = if ($autostartStatus) {
        $managedAutostartStatus = [string](Get-PropertyValueSafe -InputObject $autostartStatus -Name "status" -Default "")
        $managedAutostartProfile = [string](Get-PropertyValueSafe -InputObject $autostartStatus -Name "profile_name" -Default "")
        switch ($managedAutostartStatus) {
            "ON" { "ON: {0}" -f $(if ([string]::IsNullOrWhiteSpace($managedAutostartProfile)) { "unknown" } else { $managedAutostartProfile }) }
            "BROKEN" { "BROKEN" }
            "STALE" { "STALE" }
            "MULTIPLE" { "MULTIPLE" }
            default { "OFF" }
        }
    } elseif ($autostartEnabled) {
        "ON"
    } else {
        "OFF"
    }
    $overallHealth = if ($pausedByGameMode) {
        "PAUSED"
    } elseif ($healthState) {
        [string](Get-PropertyValueSafe -InputObject $healthState -Name "overall_status" -Default "")
    } else {
        ""
    }
    $healthLabel = Get-UiHealthLabel -Status $overallHealth
    $effectiveNetworkFingerprint = [string](Get-PropertyValueSafe -InputObject $effectiveState -Name "network_fingerprint" -Default "")
    $selectedNetworkFingerprint = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "network_fingerprint" -Default "")
    $networkFingerprint = if (-not [string]::IsNullOrWhiteSpace($effectiveNetworkFingerprint)) {
        $effectiveNetworkFingerprint
    } elseif (-not [string]::IsNullOrWhiteSpace($selectedNetworkFingerprint)) {
        $selectedNetworkFingerprint
    } else {
        ""
    }
    $effectiveProvider = [string](Get-PropertyValueSafe -InputObject $effectiveState -Name "provider" -Default "")
    $selectedProvider = [string](Get-PropertyValueSafe -InputObject $selectedState -Name "provider" -Default "")
    $providerDisplay = if (-not [string]::IsNullOrWhiteSpace($effectiveProvider)) {
        $effectiveProvider
    } elseif (-not [string]::IsNullOrWhiteSpace($selectedProvider)) {
        $selectedProvider
    } else {
        ""
    }
    $gameModeDisplay = Get-GxGameModeState -RootPath $ProjectRoot
    $gameModeEnabled = $gameModeDisplay.Equals("ВКЛЮЧЕН", [StringComparison]::OrdinalIgnoreCase)
    $modeDisplay = if ($labCount -gt 0 -and $workCount -le 0) { "DISCOVERY" } else { "REAL USER" }
    $leagueGameRunning = Test-LeagueGameRunningLocal
    $riotClientRunning = Test-LeagueRunningLocal

    $nextAction = if ($leagueGameRunning) {
        "Идёт матч League: безопасно только [4]; проверки и автозапуск после игры."
    } elseif ($gameModeEnabled -or $pausedByGameMode) {
        "Game Mode ON: [1]/[2]/[3]/[5] запросят Y/N; [4] безопасен."
    } elseif ($riotClientRunning) {
        "Riot Client открыт, матч не найден. [1]/[2]/[3]/[5] временно перезапустят bypass."
    } elseif ($healthState) {
        switch ([string](Get-PropertyValueSafe -InputObject $healthState -Name "overall_status" -Default "")) {
            "WORK" { "Всё работает. [5] включит автозапуск; [2] перепроверит WORK." }
            "FULLY_WORKING" { "Всё работает. [5] включит автозапуск; [2] перепроверит WORK." }
            default { "Вне игры запусти [1]: тест и сортировка выполнятся автоматически." }
        }
    } elseif ($workCount -gt 0) {
        "Есть WORK-профили без свежего health. Запусти [2]."
    } else {
        "Начни с [1] Полная TCP-проверка конфигов."
    }

    return [PSCustomObject]@{
        BundlePath = $bundlePath
        ServiceDisplay = $serviceDisplay
        CurrentConfig = $currentConfig
        RecommendedConfig = $recommendedConfig
        LastHealthDisplay = $lastHealthDisplay
        OverallHealth = $overallHealth
        HealthLabel = $healthLabel
        ConfidenceScore = if ($healthState) { [int](Get-PropertyValueSafe -InputObject $healthState -Name "confidence_score" -Default 0) } else { 0 }
        AutostartDisplay = $autostartDisplay
        MaintenanceDisplay = Get-BoolDisplay -Value $maintenanceEnabled
        MonitorDisplay = Get-BoolDisplay -Value $monitorEnabled
        WorkCount = $workCount
        BrokenCount = $brokenCount
        LabCount = $labCount
        QuarantineCount = $quarantineCount
        WorkQualityDisplay = $qualityDisplay
        PhysicalCountsDisplay = $physicalDisplay
        LegacyCountsDisplay = $legacyDisplay
        MovePlanDisplay = $movePlanSummary.Display
        ActiveBypassDisplay = $winwsSnapshot.Display
        ActiveBypassRisk = $winwsSnapshot.Risk
        ActiveBypassCommandLine = $winwsSnapshot.FirstCommandLine
        LolCandidateDisplay = $lolCandidate.Display
        LolCandidatePath = $lolCandidate.ProfilePath
        ProviderDisplay = $providerDisplay
        NetworkFingerprint = $networkFingerprint
        GameModeDisplay = $gameModeDisplay
        ModeDisplay = $modeDisplay
        NextAction = $nextAction
    }
}

function Show-SnapshotBlock {
    param([string]$ProjectRoot)

    $snapshot = Get-ProjectSnapshot -ProjectRoot $ProjectRoot
    $width = Write-UiPanelStart -Title "DASHBOARD" -Color Cyan
    Write-UiPanelLine -Width $width -Text ("STATUS      {0}{1}" -f $snapshot.HealthLabel, $(if ($snapshot.ConfidenceScore -gt 0) { " | confidence $($snapshot.ConfidenceScore)%" } else { "" })) -Color (Get-UiHealthColor -Status $snapshot.OverallHealth)
    Write-UiPanelLine -Width $width -Text ("PROFILE     {0}" -f $(if ([string]::IsNullOrWhiteSpace($snapshot.CurrentConfig)) { "not selected" } else { $snapshot.CurrentConfig })) -Color Gray
    Write-UiPanelLine -Width $width -Text ("RECOMMENDED {0}" -f $(if ([string]::IsNullOrWhiteSpace($snapshot.RecommendedConfig)) { "not ready" } else { $snapshot.RecommendedConfig })) -Color Gray
    Write-UiPanelLine -Width $width -Text ("MODE        {0} | GAME {1}" -f $snapshot.ModeDisplay, $snapshot.GameModeDisplay) -Color DarkCyan
    if (-not [string]::IsNullOrWhiteSpace($snapshot.ProviderDisplay)) {
        Write-UiPanelLine -Width $width -Text ("NETWORK     {0}" -f $snapshot.ProviderDisplay) -Color DarkGray
    }
    if (-not [string]::IsNullOrWhiteSpace($snapshot.NetworkFingerprint)) {
        Write-UiPanelLine -Width $width -Text ("FINGERPRINT {0}" -f $snapshot.NetworkFingerprint) -Color DarkGray
    }
    Write-UiPanelLine -Width $width -Text ("SERVICE     {0} | AUTO {1} | MAINT {2} | MON {3}" -f $snapshot.ServiceDisplay, $snapshot.AutostartDisplay, $snapshot.MaintenanceDisplay, $snapshot.MonitorDisplay) -Color DarkGray
    Write-UiPanelLine -Width $width -Text ("BYPASS      {0}" -f $snapshot.ActiveBypassDisplay) -Color $(if ($snapshot.ActiveBypassRisk -eq "contaminated") { "Yellow" } elseif ($snapshot.ActiveBypassRisk -eq "active") { "DarkYellow" } else { "DarkGreen" })
    Write-UiPanelLine -Width $width -Text ("LAST HEALTH {0}" -f $snapshot.LastHealthDisplay) -Color Gray
    Write-UiPanelLine -Width $width -Text ("PROFILES    WORK {0} | BROKEN {1}" -f $snapshot.WorkCount, $snapshot.BrokenCount) -Color DarkCyan
    Write-UiPanelLine -Width $width -Text ("MOVE-PLAN   {0}" -f $snapshot.MovePlanDisplay) -Color $(if ($snapshot.MovePlanDisplay -match "moves [1-9]") { "Yellow" } else { "DarkGray" })
    Write-UiPanelLine -Width $width -Text ("LOL FIX     {0}" -f $snapshot.LolCandidateDisplay) -Color DarkCyan
    if (-not [string]::IsNullOrWhiteSpace([string]$snapshot.WorkQualityDisplay)) {
        Write-UiPanelLine -Width $width -Text ("QUALITY     {0}" -f $snapshot.WorkQualityDisplay) -Color DarkGray
    }
    Write-UiPanelLine -Width $width -Text ("NEXT        {0}" -f $snapshot.NextAction) -Color DarkGray
    Write-UiPanelEnd -Width $width -Color Cyan
}

function Write-MenuItem {
    param(
        [string]$Key,
        [string]$Title,
        [string]$Description,
        [string]$Tone = "White"
    )

    Write-Host ("  [{0}] {1}" -f $Key, $Title) -ForegroundColor $Tone
    if (-not [string]::IsNullOrWhiteSpace($Description)) {
        Write-Host ("      {0}" -f $Description) -ForegroundColor DarkGray
    }
}

function Test-TcpEndpointLocal {
    param(
        [string]$HostName,
        [int]$Port,
        [int]$TimeoutMs = 2500
    )

    $addresses = @()
    try {
        $addresses = @([System.Net.Dns]::GetHostAddresses($HostName) | Where-Object { $_.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetwork } | Select-Object -ExpandProperty IPAddressToString)
    } catch {
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $false; Ip = ""; Error = "dns" }
    }

    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $async = $client.BeginConnect($HostName, $Port, $null, $null)
        $ok = $async.AsyncWaitHandle.WaitOne($TimeoutMs, $false)
        if (-not $ok) {
            return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $false; Ip = ($addresses -join ","); Error = "timeout" }
        }
        $client.EndConnect($async)
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $true; Ip = ($addresses -join ","); Error = "" }
    } catch {
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $false; Ip = ($addresses -join ","); Error = "tcp" }
    } finally {
        $client.Close()
    }
}

function Test-TlsEndpointLocal {
    param(
        [string]$HostName,
        [int]$Port,
        [int]$TimeoutMs = 6000
    )

    $addresses = @()
    try {
        $addresses = @([Net.Dns]::GetHostAddresses($HostName) | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork } | Select-Object -ExpandProperty IPAddressToString)
    } catch {
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $false; Ip = ""; Error = "dns"; Protocol = "" }
    }

    $client = [Net.Sockets.TcpClient]::new()
    try {
        $connect = $client.BeginConnect($HostName, $Port, $null, $null)
        if (-not $connect.AsyncWaitHandle.WaitOne($TimeoutMs, $false)) { throw "connect timeout" }
        $client.EndConnect($connect)
        $client.ReceiveTimeout = $TimeoutMs
        $client.SendTimeout = $TimeoutMs
        $tls = [Net.Security.SslStream]::new($client.GetStream(), $false)
        $tls.ReadTimeout = $TimeoutMs
        $tls.WriteTimeout = $TimeoutMs
        $tls.AuthenticateAsClient($HostName)
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $true; Ip = ($addresses -join ","); Error = ""; Protocol = [string]$tls.SslProtocol }
    } catch {
        return [PSCustomObject]@{ Host = $HostName; Port = $Port; Ok = $false; Ip = ($addresses -join ","); Error = ("tls: {0}" -f $_.Exception.GetBaseException().Message); Protocol = "" }
    } finally {
        $client.Dispose()
    }
}

function Write-LolHealthLine {
    param(
        [string]$Name,
        [pscustomobject]$Result
    )

    $status = if ($Result.Ok) { "OK" } else { "FAIL" }
    $color = if ($Result.Ok) { "Green" } else { "Red" }
    $detail = if ($Result.Ok) { $Result.Ip } else { "{0} {1}" -f $Result.Error, $Result.Ip }
    Write-Host ("[{0}] {1,-12} {2}:{3} {4}" -f $status, $Name, $Result.Host, $Result.Port, $detail) -ForegroundColor $color
}

function Show-Banner {
    param([string]$ProjectRoot)

    Clear-Host
    $bannerWidth = Get-UiWidth
    $bannerLine = ("─" * ($bannerWidth - 2))
    $titleText = "GXBRIEL_ZAPRET"
    $subtitleText = "consumer-grade realtime-safe network utility"
    $titlePad = [Math]::Max(0, $bannerWidth - 4 - $titleText.Length)
    $subtitlePad = [Math]::Max(0, $bannerWidth - 4 - $subtitleText.Length)
    Write-Host ""
    Write-Host ("┌{0}┐" -f $bannerLine) -ForegroundColor DarkCyan
    Write-Host ("│ {0}{1} │" -f $titleText, (" " * $titlePad)) -ForegroundColor White
    Write-Host ("│ {0}{1} │" -f $subtitleText, (" " * $subtitlePad)) -ForegroundColor Gray
    Write-Host ("└{0}┘" -f $bannerLine) -ForegroundColor DarkCyan
    Write-Host ""
    Write-Host ("  Project  {0}" -f $ProjectRoot) -ForegroundColor DarkGray
    Write-Host ("  Game Mode {0}" -f (Get-GxGameModeState -RootPath $ProjectRoot)) -ForegroundColor DarkGray
    Write-Host ""
    Write-Host ("─" * $bannerWidth) -ForegroundColor DarkCyan
}

function Read-MenuMode {
    param([string]$ProjectRoot)

    do {
        Write-UiSection -Title "Основные действия"
        Write-MenuItem -Key "1" -Title "Полный тест конфигов" -Description "Проверить все профили и автоматически разложить их в WORK/BROKEN. Только вне игры." -Tone Yellow
        Write-MenuItem -Key "2" -Title "Проверка рабочих" -Description "Повторно проверить только profiles\\work. Только вне игры." -Tone Yellow
        Write-MenuItem -Key "3" -Title "Лёгкая Discord-проверка" -Description "Проверить только discord.com:443 и сразу разложить профили в WORK/BROKEN." -Tone Cyan
        Write-MenuItem -Key "4" -Title "Обновить домены/IP для Discord и LoL" -Description "Выбрать время сбора Discord/Riot/League/Blitz endpoints и пересобрать списки без перезапуска." -Tone Green
        Write-MenuItem -Key "5" -Title "Автозапуск" -Description "Установить доказанный универсальный WORK-профиль как службу Windows." -Tone Green
        Write-MenuItem -Key "0" -Title "Выход" -Description "" -Tone DarkGray
        Write-Host ""

        $choice = Read-Host "Режим"
        switch ($choice.ToUpperInvariant()) {
            "1" {
                if (Test-LeagueGameRunningLocal) {
                    Write-Host "[БЛОКИРОВКА] Обнаружен активный матч League. Сейчас безопасен только [4]." -ForegroundColor Red
                    continue
                }
                if ((Get-GxGameModeState -RootPath $ProjectRoot) -eq "ВКЛЮЧЕН") {
                    if (-not (Confirm-DefaultYesLocal -Question "Game Mode включён, но матч не найден. Перезапустить runtime и начать проверку?")) { Write-Host "Проверка отменена." -ForegroundColor Yellow; continue }
                    $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
                }
                return "full-sort"
            }
            "2" {
                if (Test-LeagueGameRunningLocal) {
                    Write-Host "[БЛОКИРОВКА] Обнаружен активный матч League. Сейчас безопасен только [4]." -ForegroundColor Red
                    continue
                }
                if ((Get-GxGameModeState -RootPath $ProjectRoot) -eq "ВКЛЮЧЕН") {
                    if (-not (Confirm-DefaultYesLocal -Question "Game Mode включён, но матч не найден. Перезапустить runtime и начать проверку?")) { Write-Host "Проверка отменена." -ForegroundColor Yellow; continue }
                    $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
                }
                return "verify-work"
            }
            "3" {
                if (Test-LeagueGameRunningLocal) {
                    Write-Host "[БЛОКИРОВКА] Обнаружен активный матч League. Лёгкая проверка перезапускает bypass." -ForegroundColor Red
                    continue
                }
                if ((Get-GxGameModeState -RootPath $ProjectRoot) -eq "ВКЛЮЧЕН") {
                    if (-not (Confirm-DefaultYesLocal -Question "Game Mode включён, но матч не найден. Перезапустить runtime и начать лёгкую проверку?")) { Write-Host "Проверка отменена." -ForegroundColor Yellow; continue }
                }
                $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
                return "light-sort"
            }
            "4" {
                $durationText = Read-Host "Время сбора в секундах [60]"
                $duration = 60
                if ((-not [string]::IsNullOrWhiteSpace($durationText)) -and ((-not [int]::TryParse($durationText.Trim(), [ref]$duration)) -or $duration -lt 10 -or $duration -gt 3600)) {
                    Write-Host "Введите целое число от 10 до 3600 секунд." -ForegroundColor Yellow
                    continue
                }
                $script:ListUpdateDurationSeconds = $duration
                return "list-update"
            }
            "5" {
                if (Test-LeagueGameRunningLocal) {
                    Write-Host "[БЛОКИРОВКА] Обнаружен активный матч League. Автозапуск меняй после игры." -ForegroundColor Red
                    continue
                }
                if ((Get-GxGameModeState -RootPath $ProjectRoot) -eq "ВКЛЮЧЕН") {
                    if (-not (Confirm-DefaultYesLocal -Question "Установка службы перезапустит runtime. Продолжить?")) { Write-Host "Автозапуск не изменён." -ForegroundColor Yellow; continue }
                    $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
                }
                return "autostart-recommended"
            }
            "0" { return "exit" }
            default { Write-Host "Введите одно из доступных значений." -ForegroundColor Yellow }
        }
    } while ($true)
}

function Confirm-Uninstall {
    $answer = Read-Host "Введите REMOVE для удаления службы, мониторинга и управляемых hosts-записей"
    return ($answer -ceq "REMOVE")
}

function Invoke-LolFixMode {
    param([string]$ProjectRoot)

    $active = @(Get-CimInstance Win32_Process -Filter "name='winws.exe'" -ErrorAction SilentlyContinue | Where-Object { Test-LolWinwsProcessLocal -ProcessRow $_ })

    if ($active.Count -gt 0) {
        Write-Host ("Универсальный профиль с LoL уже запущен: winws PID {0}" -f (($active | Select-Object -ExpandProperty ProcessId) -join ", ")) -ForegroundColor Green
        return
    }

    $lolState = Get-LolCandidateSummaryLocal -ProjectRoot $ProjectRoot
    if (-not $lolState.ProfilePresent) { throw "В WORK не найден универсальный профиль с list-lol.txt." }
    Invoke-GxScenario -RootPath $ProjectRoot -Mode "apply-profile" -AssumeYes -ProfilePath $lolState.ProfilePath -ProfileName "general (ALT12) universal"
}

function Invoke-LolHealthMode {
    param([string]$ProjectRoot)

    $lolState = Get-LolCandidateSummaryLocal -ProjectRoot $ProjectRoot
    Write-Host "LoL health: не перезапускает Riot/League и не останавливает winws." -ForegroundColor DarkGray
    Write-Host ("LoL Fix: {0}" -f $lolState.Display) -ForegroundColor Cyan
    Write-Host ("League/Riot: {0}" -f $(if (Test-LeagueRunningLocal) { "RUNNING" } else { "not running" })) -ForegroundColor Cyan
    Write-Host ""

    $checks = @(
        @{ Name = "AUTH"; Host = "auth.riotgames.com"; Port = 443 },
        @{ Name = "LOGIN"; Host = "authenticate.riotgames.com"; Port = 443 },
        @{ Name = "TOKEN"; Host = "entitlements.auth.riotgames.com"; Port = 443 },
        @{ Name = "CONFIG"; Host = "clientconfig.rpg.riotgames.com"; Port = 443 },
        @{ Name = "DATA"; Host = "data.riotgames.com"; Port = 443 },
        @{ Name = "CDN"; Host = "riot-client.secure.dyn.riotcdn.net"; Port = 443 },
        @{ Name = "CONTENT"; Host = "content.publishing.riotgames.com"; Port = 443 },
        @{ Name = "GAME"; Host = "feapp.euw1.lol.pvp.net"; Port = 2099 },
        @{ Name = "CHAT"; Host = "euw1.chat.si.riotgames.com"; Port = 5223 }
    )

    $results = foreach ($check in $checks) {
        $result = Test-TlsEndpointLocal -HostName $check.Host -Port ([int]$check.Port)
        Write-LolHealthLine -Name $check.Name -Result $result
        $result
    }

    $okCount = @($results | Where-Object { $_.Ok }).Count
    if ($okCount -eq $results.Count) {
        Write-Host ""
        Write-Host ("LoL health OK: {0}/{1}" -f $okCount, $results.Count) -ForegroundColor Green
    } else {
        Write-Host ""
        Write-Host ("LoL health PARTIAL: {0}/{1}" -f $okCount, $results.Count) -ForegroundColor Yellow
    }
}

$interactiveLaunch = [string]::IsNullOrWhiteSpace($Mode) -and (-not $NonInteractive)
if ($interactiveLaunch) {
    Show-Banner -ProjectRoot $resolvedRoot
    Show-SnapshotBlock -ProjectRoot $resolvedRoot
    $Mode = Read-MenuMode -ProjectRoot $resolvedRoot
} elseif ([string]::IsNullOrWhiteSpace($Mode)) {
    $Mode = "check"
}

if ($Mode -eq "exit") {
    exit 0
}

$pauseAtEnd = $interactiveLaunch -and ($Option -ne "nopause") -and (-not $NoPause)
$exitCode = 0
$effectiveAssumeYes = ($AssumeYes -or $NonInteractive)

try {
    Assert-MatchSafeModeLocal -Mode $Mode
    switch ($Mode.ToLowerInvariant()) {
        "one-click" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "one-click" -AssumeYes:$effectiveAssumeYes }
        "fresh-start" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "fresh-start" -AssumeYes:$effectiveAssumeYes }
        "install" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "install" -AssumeYes:$effectiveAssumeYes }
        "deep" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "deep" -AssumeYes:$effectiveAssumeYes }
        "full-verify" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "full-verify" -AssumeYes:$effectiveAssumeYes }
        "full-sort" {
            Invoke-GxScenario -RootPath $resolvedRoot -Mode "full-verify" -AssumeYes:$effectiveAssumeYes
            Invoke-GxScenario -RootPath $resolvedRoot -Mode "apply-moves" -AssumeYes
            Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-recommended" -AssumeYes
        }
        "light-sort" {
            $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
            try { Invoke-GxScenario -RootPath $resolvedRoot -Mode "light-sort" -AssumeYes:$effectiveAssumeYes } finally { Remove-Item Env:GX_ALLOW_DISRUPTIVE_VERIFY -ErrorAction SilentlyContinue }
        }
        "quick-seed" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "quick-seed" -AssumeYes:$effectiveAssumeYes }
        "apply-moves" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "apply-moves" -AssumeYes:$effectiveAssumeYes }
        "lol-fix" { Invoke-LolFixMode -ProjectRoot $resolvedRoot }
        "lol-health" { Invoke-LolHealthMode -ProjectRoot $resolvedRoot }
        "list-update" {
            $captureScript = Join-Path $resolvedRoot "tools\capture-and-update.ps1"
            if (-not (Test-Path -LiteralPath $captureScript)) { throw "Не найден инструмент обновления списков: $captureScript" }
            $captureDuration = $script:ListUpdateDurationSeconds
            if ((-not [string]::IsNullOrWhiteSpace($Option)) -and ($Option -ne "nopause")) {
                if ((-not [int]::TryParse($Option.Trim(), [ref]$captureDuration)) -or $captureDuration -lt 10 -or $captureDuration -gt 3600) {
                    throw "Время сбора должно быть целым числом от 10 до 3600 секунд."
                }
            }
            & $captureScript -ProjectRoot $resolvedRoot -DurationSeconds $captureDuration -IncludeBlitz -IncludeDiscord
        }
        "forensic-rebuild" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "forensic-rebuild" -AssumeYes }
        "verify-work" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "verify-work" -AssumeYes:$effectiveAssumeYes }
        "check" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "check" -AssumeYes }
        "repair" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "repair" -AssumeYes }
        "restore" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "restore" -AssumeYes }
        "maintenance" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "maintenance" -AssumeYes }
        "blockcheck" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "blockcheck" -AssumeYes }
        "monitor-on" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "monitor-on" -AssumeYes }
        "monitor-off" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "monitor-off" -AssumeYes }
        "monitor" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "monitor" -AssumeYes }
        "debugbundle" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "debugbundle" -AssumeYes }
        "stop" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "stop" -AssumeYes }
        "disable" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "disable" -AssumeYes }
        "gmode" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "gmode" -AssumeYes }
        "gmode-on" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "gmode-on" -AssumeYes }
        "gmode-off" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "gmode-off" -AssumeYes }
        "autostart-set" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-set" -AssumeYes:$effectiveAssumeYes -ProfilePath $ProfilePath -ProfileName $ProfileName }
        "autostart-recommended" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-recommended" -AssumeYes:$effectiveAssumeYes }
        "autostart-select" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-select" -AssumeYes:$effectiveAssumeYes }
        "autostart-remove" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-remove" -AssumeYes }
        "autostart-status" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-status" -AssumeYes }
        "autostart-repair" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "autostart-repair" -AssumeYes }
        "strict-test" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "strict-test" -AssumeYes:$effectiveAssumeYes -ProfilePath $ProfilePath -ProfileName $ProfileName }
        "apply-profile" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "apply-profile" -AssumeYes:$effectiveAssumeYes -ProfilePath $ProfilePath -ProfileName $ProfileName }
        "update-configs" { Invoke-GxScenario -RootPath $resolvedRoot -Mode "update-configs" -AssumeYes:$effectiveAssumeYes }
        "uninstall" {
            if (($Option -ne "force") -and (-not (Confirm-Uninstall))) {
                Show-Banner -ProjectRoot $resolvedRoot
                Write-Host "Удаление отменено." -ForegroundColor Yellow
            } else {
                Invoke-GxScenario -RootPath $resolvedRoot -Mode "uninstall" -AssumeYes
            }
        }
        default {
            throw "Неизвестный режим: $Mode"
        }
    }
} catch {
    Write-Host ""
    Write-Host ("[ОШИБКА] {0}" -f $_.Exception.Message) -ForegroundColor Red
    if (Get-Command Set-GxRuntimeLastError -ErrorAction SilentlyContinue) {
        Set-GxRuntimeLastError -Message $_.Exception.Message
    }
    $exitCode = 1
}

if ($JsonOut) {
    $statePath = Join-Path $resolvedRoot "config"
    $runtimeStatusPath = Join-Path $statePath "runtime-status.json"
    if (Test-Path -LiteralPath $runtimeStatusPath) {
        Write-Output (Get-Content -LiteralPath $runtimeStatusPath -Raw)
    }
}

if ($pauseAtEnd) {
    Write-Host ""
    [void](Read-Host "Нажмите Enter, чтобы закрыть окно")
}

exit $exitCode
