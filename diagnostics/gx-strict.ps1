$script:StrictHealthAttempts = 3
$script:StrictWarmupSeconds = 1
$script:QuickSeedWarmupSeconds = 2
$script:StrictAttemptPauseMilliseconds = 100
$script:ArchiveGateAttempts = 2
$script:ArchiveGateTimeoutSeconds = 4
$script:QuickSeedAttempts = 2
$script:QuickSeedTimeoutSeconds = 8
$script:QuickPingTimeoutMilliseconds = 800
$script:StrictHealthCacheTtlMinutes = 20
$script:StrictArchiveResultFreshHours = 2
$script:ArchiveGateYouTubeTimeoutSeconds = 4
$script:ArchiveGateCloudflareTimeoutSeconds = 4
$script:StrictMinDiscordTransportBytes = 1024
$script:StrictMinDiscordAppBytes = 2048
$script:StrictMinVideoBytes = 16384

$script:StrictGoogleVideoEndpointCount = 1
$script:StrictGoogleVideoRequiredPasses = 1
$script:StrictYouTubeRangeAttempts = 1
$script:StrictYouTubeRangeTimeoutSeconds = 3
$script:StrictYouTubeHostAttempts = 1
$script:StrictDiscordAssetTimeoutSeconds = 6
$script:StrictInMemoryHealthCache = @{}

if (-not (Get-Command Get-ObjectPropertyValue -ErrorAction SilentlyContinue)) {
    function Get-ObjectPropertyValue {
        param(
            [object]$InputObject,
            [string]$Name,
            $Default = $null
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
}

$toolsFolder = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($toolsFolder)) {
    $toolsFolder = Split-Path -Parent $MyInvocation.MyCommand.Definition
}
. (Join-Path $toolsFolder "core-parser.ps1")
. (Join-Path $toolsFolder "network-probes.ps1")
$parentFolder = Split-Path $toolsFolder -Parent
$fileRotatorPath = Join-Path $parentFolder "services\file-rotator.ps1"
if (-not (Test-Path -LiteralPath $fileRotatorPath)) {
    $fileRotatorPath = Join-Path $toolsFolder "file-rotator.ps1"
}
. $fileRotatorPath

function Test-GxGameSafeModeEnabled {
    param([string]$BundlePath = "")

    $resolvedBundlePath = $BundlePath
    if ([string]::IsNullOrWhiteSpace($resolvedBundlePath)) {
        $resolvedBundlePath = $script:CurrentBundlePath
    }

    if ([string]::IsNullOrWhiteSpace($resolvedBundlePath)) {
        return $false
    }

    $flagPath = Join-Path $resolvedBundlePath "profiles\bin\gmode.flag"
    if (-not (Test-Path -LiteralPath (Split-Path -Parent $flagPath))) {
        $flagPath = Join-Path $resolvedBundlePath "bin\gmode.flag"
    }

    return (Test-Path -LiteralPath $flagPath)
}

function Get-GxArchitectureMode {
    param([string]$ScenarioMode = "")

    $modeValue = if ([string]::IsNullOrWhiteSpace($ScenarioMode)) { [string]$script:CurrentScenarioMode } else { [string]$ScenarioMode }
    switch ($modeValue.ToLowerInvariant()) {
        "full-verify" { return "verification" }
        "verify-work" { return "verification" }
        "apply-moves" { return "verification" }
        "quick-seed" { return "verification" }
        "forensic-rebuild" { return "verification" }
        "deep" { return "verification" }
        "blockcheck" { return "verification" }
        "debugbundle" { return "verification" }
        default { return "real-user" }
    }
}

function Test-GxLabMode {
    param([string]$ScenarioMode = "")
    return ((Get-GxArchitectureMode -ScenarioMode $ScenarioMode) -eq "verification")
}

function Test-GxRealUserMode {
    param([string]$ScenarioMode = "")
    return ((Get-GxArchitectureMode -ScenarioMode $ScenarioMode) -eq "real-user")
}

function Assert-GxDisruptiveVerificationAllowed {
    param(
        [string]$BundlePath,
        [string]$Mode
    )

    if ($env:GX_ALLOW_DISRUPTIVE_VERIFY -eq "1") {
        return
    }

    if ((Test-GxGameSafeModeEnabled -BundlePath $BundlePath) -and ($env:GX_ALLOW_DISRUPTIVE_VERIFY -ne "1")) {
        throw "����� '$Mode' ������������� winws/WinDivert � ������������ ������� �������. ������� ����, ������� Game Mode � �������. ������ override: GX_ALLOW_DISRUPTIVE_VERIFY=1."
    }

    $realtimeProcesses = @(Get-Process -Name "League of Legends" -ErrorAction SilentlyContinue)
    if ($realtimeProcesses.Count -gt 0) {
        $names = @($realtimeProcesses | Select-Object -ExpandProperty ProcessName -Unique) -join ", "
        throw "����� '$Mode' ������������: ��� ���� League ($names). �������� ��� ����������� ��������� � ������ health. ������ override: GX_ALLOW_DISRUPTIVE_VERIFY=1."
    }
}

function Get-VoiceSafeScore {
    param(
        [string]$WinwsArguments,
        [string]$ConfigName = ""
    )

    $text = if ($null -eq $WinwsArguments) { "" } else { $WinwsArguments.ToLowerInvariant() }
    $name = if ($null -eq $ConfigName) { "" } else { $ConfigName.ToLowerInvariant() }
    $score = 100

    foreach ($pattern in @(
        '--filter-udp=19294-19344',
        '--filter-udp=50000-',
        '--filter-l7=discord,stun',
        '--dpi-desync-fake-discord',
        '--dpi-desync-fake-stun',
        '--dpi-desync-any-protocol',
        '--dpi-desync-cutoff=d3',
        'badseq',
        'md5sig',
        'fakedsplit',
        'multidisorder'
    )) {
        if ($text.Contains($pattern)) {
            $score -= 12
        }
    }

    if ($text.Contains('--wf-udp=443')) {
        $score += 4
    }
    if ($text.Contains('--wf-udp=443,19294-19344')) {
        $score -= 10
    }
    if ($name.Contains('discord-safe') -or $name.Contains('rtc friendly') -or $name.Contains('voice safe')) {
        $score += 15
    }

    return [Math]::Max(0, [Math]::Min(100, $score))
}

function Get-UnsafeProfileReasons {
    param(
        [string]$ConfigPath = "",
        [string]$WinwsArguments = "",
        [string]$ConfigText = "",
        [string]$ConfigName = ""
    )

    $textParts = New-Object System.Collections.Generic.List[string]
    foreach ($value in @($WinwsArguments, $ConfigText, $ConfigName)) {
        if (-not [string]::IsNullOrWhiteSpace($value)) {
            [void]$textParts.Add($value.ToLowerInvariant())
        }
    }

    if ($textParts.Count -eq 0 -and -not [string]::IsNullOrWhiteSpace($ConfigPath) -and (Test-Path -LiteralPath $ConfigPath)) {
        try {
            [void]$textParts.Add(([System.IO.File]::ReadAllText($ConfigPath)).ToLowerInvariant())
        } catch {
        }
    }

    $haystack = ($textParts -join "`n")
    $reasons = New-Object System.Collections.Generic.List[string]

    $checks = @(
        @{ Pattern = '%gamefilter%|gmoderange|load_game_filter'; Reason = "������� GameFilter / GModeRange" },
        @{ Pattern = '1024-65535'; Reason = "������� �������� 1024-65535" },
        @{ Pattern = '50000-\d*'; Reason = "������� UDP �������� 50000+" },
        @{ Pattern = '19294-19344'; Reason = "�������� Discord Voice/RTC UDP" },
        @{ Pattern = '--filter-l7=discord,stun'; Reason = "L7 �������� discord,stun" },
        @{ Pattern = '--dpi-desync-fake-stun|fake-stun'; Reason = "fake-stun" },
        @{ Pattern = '--dpi-desync-fake-discord|fake-discord'; Reason = "fake-discord" },
        @{ Pattern = '--dpi-desync-any-protocol|any-protocol'; Reason = "any-protocol" },
        @{ Pattern = 'badseq'; Reason = "badseq" },
        @{ Pattern = 'md5sig'; Reason = "md5sig" },
        @{ Pattern = 'fakedsplit'; Reason = "fakedsplit" }
    )

    foreach ($check in @($checks)) {
        if ($haystack -match $check.Pattern) {
            [void]$reasons.Add([string]$check.Reason)
        }
    }

    return @($reasons | Select-Object -Unique)
}

function Get-GxRiskPriority {
    param([string]$Risk = "")

    switch (([string]$Risk).ToLowerInvariant()) {
        "high" { return 3 }
        "medium" { return 2 }
        "low" { return 0 }
        "none" { return 0 }
        default { return 1 }
    }
}

function Get-GxDiscordVoiceRiskAnalysis {
    param(
        [string]$WinwsArguments = "",
        [string[]]$UnsafeReasons = @(),
        [int]$VoiceSafeScore = 100,
        [string]$RtcRisk = "low"
    )

    $text = if ($null -eq $WinwsArguments) { "" } else { $WinwsArguments.ToLowerInvariant() }
    $reasons = @(Normalize-GxStringArray -Items $UnsafeReasons)
    $voiceReasons = New-Object System.Collections.Generic.List[string]
    $highVoiceRisk = $false
    $mediumVoiceRisk = $false
    $gameFilterRisk = "low"
    $ipsetRisk = "low"

    foreach ($reason in @($reasons)) {
        switch -Regex ($reason) {
            'GameFilter|GModeRange' {
                $highVoiceRisk = $true
                $gameFilterRisk = "high"
                [void]$voiceReasons.Add("GameFilter/GModeRange ����� ������� realtime UDP.")
                continue
            }
            '1024-65535|50000\+|Discord Voice|RTC|19294-19344|discord,stun|fake-stun|fake-discord|any-protocol' {
                $highVoiceRisk = $true
                [void]$voiceReasons.Add("������� UDP/fake-stun/discord,stun �������� ���� Discord Voice 5000ms.")
                continue
            }
            'badseq|md5sig|fakedsplit|multidisorder' {
                $mediumVoiceRisk = $true
                [void]$voiceReasons.Add("����������� desync ����� ������ �������������� realtime-�������.")
                continue
            }
        }
    }

    if ($text -match '%gamefilter%|gmoderange|load_game_filter') {
        $highVoiceRisk = $true
        $gameFilterRisk = "high"
        [void]$voiceReasons.Add("� ������� ������ GameFilter.")
    }
    if ($text -match '1024-65535|50000-\d*|19294-19344|--filter-l7=discord,stun|fake-stun|any-protocol') {
        $highVoiceRisk = $true
        [void]$voiceReasons.Add("������� ����������� ������� UDP ��� Discord Voice/STUN path.")
    }
    if ($text -match 'badseq|md5sig|fakedsplit|multidisorder') {
        $mediumVoiceRisk = $true
    }
    if ($text -match '--ipset') {
        $ipsetRisk = if ($text -match 'discord|stun|media|voice|udp') { "medium" } else { "low" }
        if ($ipsetRisk -eq "medium") {
            [void]$voiceReasons.Add("IPSet-������ ����� ����������� voice/media ������ ���� ����������.")
        }
    }

    if (([string]$RtcRisk).ToLowerInvariant() -eq "high" -or $VoiceSafeScore -lt 45) {
        $highVoiceRisk = $true
    } elseif (([string]$RtcRisk).ToLowerInvariant() -eq "medium" -or $VoiceSafeScore -lt 75) {
        $mediumVoiceRisk = $true
    }

    $discord5000Risk = if ($highVoiceRisk) { "high" } elseif ($mediumVoiceRisk) { "medium" } else { "low" }
    $discordVoiceRisk = $discord5000Risk
    $discordVoiceSafe = ($discord5000Risk -ne "high" -and $VoiceSafeScore -ge 70)
    $recommendedAction = switch ($discord5000Risk) {
        "high" { "�������� RTC-friendly �������; ��������� GameFilter, broad UDP, fake-stun � any-protocol ��� �����������/�������� ������." }
        "medium" { "������� ����� ������������ ��� fallback, �� ��������� Discord Voice ������� ����� ������������." }
        default { "������� �������� RTC-friendly �� ��������. �������� ��������� ������ �� ����� ����� ��������� �������." }
    }

    return [PSCustomObject]@{
        discord_voice_safe = $discordVoiceSafe
        discord_voice_risk = $discordVoiceRisk
        discord_5000ms_risk = $discord5000Risk
        gamefilter_risk = $gameFilterRisk
        ipset_filter_risk = $ipsetRisk
        voice_risk_reasons = @($voiceReasons | Select-Object -Unique)
        recommended_action = $recommendedAction
    }
}

function Get-GxConflictingFilterWarnings {
    $warnings = New-Object System.Collections.Generic.List[object]

    $known = @(
        @{ Key = "adguard"; Name = "AdGuard"; Risk = "high"; Reason = "����� ����������� Discord/Zapret traffic � ������������� RTC/5000ms."; Recommendation = "��������� Discord.exe � winws.exe/zapret �� ������� ���������� AdGuard." },
        @{ Key = "adguardvpn"; Name = "AdGuard VPN"; Risk = "high"; Reason = "VPN/���������� ����� ������ UDP/RTC route."; Recommendation = "��������� Discord Voice ��� VPN ��� �������� ����������." },
        @{ Key = "wireguard"; Name = "WireGuard"; Risk = "medium"; Reason = "VPN ����� ������ realtime route."; Recommendation = "���� Discord Voice ��� 5000ms, ��������� ��� VPN." },
        @{ Key = "openvpn"; Name = "OpenVPN"; Risk = "medium"; Reason = "VPN ����� ������ realtime route."; Recommendation = "���� Discord Voice ��� 5000ms, ��������� ��� VPN." },
        @{ Key = "nordvpn"; Name = "NordVPN"; Risk = "medium"; Reason = "VPN ����� ������ realtime route."; Recommendation = "���� Discord Voice ��� 5000ms, ��������� split tunneling/����������." },
        @{ Key = "protonvpn"; Name = "Proton VPN"; Risk = "medium"; Reason = "VPN ����� ������ realtime route."; Recommendation = "���� Discord Voice ��� 5000ms, ��������� split tunneling/����������." },
        @{ Key = "clash"; Name = "Clash"; Risk = "medium"; Reason = "Proxy/TUN ����� ������������� � WinDivert route."; Recommendation = "���������, �� ������������� �� proxy Discord/Zapret traffic." },
        @{ Key = "v2ray"; Name = "v2ray"; Risk = "medium"; Reason = "Proxy/TUN ����� ������������� � WinDivert route."; Recommendation = "���������, �� ������������� �� proxy Discord/Zapret traffic." },
        @{ Key = "xray"; Name = "Xray"; Risk = "medium"; Reason = "Proxy/TUN ����� ������������� � WinDivert route."; Recommendation = "���������, �� ������������� �� proxy Discord/Zapret traffic." },
        @{ Key = "sing-box"; Name = "sing-box"; Risk = "medium"; Reason = "Proxy/TUN ����� ������������� � WinDivert route."; Recommendation = "���������, �� ������������� �� proxy Discord/Zapret traffic." },
        @{ Key = "goodbyedpi"; Name = "GoodbyeDPI"; Risk = "medium"; Reason = "������ DPI bypass ����� ������������� � zapret."; Recommendation = "�������� �������� ������ ���� bypass runtime." }
    )

    $processNames = @()
    try {
        $processNames = @(Get-Process -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName.ToLowerInvariant() } | Select-Object -Unique)
    } catch {
        $processNames = @()
    }

    $serviceNames = @()
    try {
        $serviceNames = @(Get-Service -ErrorAction SilentlyContinue | ForEach-Object { ($_.Name + " " + $_.DisplayName).ToLowerInvariant() } | Select-Object -Unique)
    } catch {
        $serviceNames = @()
    }

    foreach ($item in @($known)) {
        $key = [string]$item.Key
        $found = (@($processNames) -match [regex]::Escape($key)).Count -gt 0 -or (@($serviceNames) -match [regex]::Escape($key)).Count -gt 0
        if ($found) {
            $warnings.Add([PSCustomObject]@{
                name = [string]$item.Name
                risk = [string]$item.Risk
                reason = [string]$item.Reason
                recommendation = [string]$item.Recommendation
            }) | Out-Null
        }
    }

    return @($warnings.ToArray())
}

function Get-ProfileClassFromBucket {
    param(
        [string]$Bucket,
        [bool]$IsSafe
    )

    switch ($Bucket) {
        "work" { return "WORK" }
        "lab" { return "LAB" }
        "quarantine" { return "QUARANTINE" }
        "archive" { return "BROKEN" }
        default { return "BROKEN" }
    }
}

function Get-SelectionTierPriority {
    param(
        [string]$SelectionTier = "",
        [string]$WorkState = "",
        [string]$ProfileClass = "",
        [string]$QualityClass = ""
    )

    $tier = $SelectionTier
    if ([string]::IsNullOrWhiteSpace($tier)) {
        if (-not [string]::IsNullOrWhiteSpace($QualityClass)) {
            $tier = $QualityClass
        } else {
            $tier = switch ($WorkState) {
                "WORK" { "clean" }
                "LAB" { "lab" }
                "BROKEN" { "broken" }
                "QUARANTINE" { "quarantine" }
                "SAFE_WORK" { "clean" }
                "WORK_DEGRADED" { "degraded" }
                "BALANCED_WORK" { "balanced" }
                default {
                    switch ($ProfileClass) {
                        "WORK" { "clean" }
                        "LAB" { "lab" }
                        "BROKEN" { "broken" }
                        "QUARANTINE" { "quarantine" }
                        "SAFE_WORK" { "clean" }
                        "WORK_DEGRADED" { "degraded" }
                        "BALANCED_WORK" { "balanced" }
                        "SAFE" { "clean" }
                        "BALANCED" { "balanced" }
                        default { "none" }
                    }
                }
            }
        }
    }

    switch ($tier) {
        "clean" { return 0 }
        "degraded" { return 1 }
        "balanced" { return 2 }
        "discord_only" { return 3 }
        "youtube_only" { return 3 }
        "risky_work" { return 4 }
        "risky" { return 4 }
        "safe" { return 0 }
        "degraded-safe" { return 1 }
        "balanced-fallback" { return 2 }
        "risky-work" { return 4 }
        "lab" { return 6 }
        "quarantine" { return 7 }
        "broken" { return 8 }
        default { return 9 }
    }
}

function Test-ProfileClassSelectable {
    param([string]$ProfileClass)

    return @("WORK", "SAFE_WORK", "WORK_DEGRADED", "BALANCED_WORK", "SAFE", "BALANCED") -contains $ProfileClass
}

function Get-UsabilityConfidenceLevel {
    param([int]$Score)

    if ($Score -ge 80) { return "high" }
    if ($Score -ge 50) { return "medium" }
    return "low"
}

function Get-WorkQualityClass {
    param(
        [int]$RiskScore,
        [string[]]$DegradedReasons = @(),
        [bool]$PartiallyUsable = $false
    )

    if ($RiskScore -ge 70) {
        return "risky"
    }
    if ($RiskScore -ge 30) {
        return "balanced"
    }
    if ($PartiallyUsable -or @($DegradedReasons).Count -gt 0) {
        return "degraded"
    }
    return "clean"
}

function Get-GxRiskLevel {
    param([int]$RiskScore = 0)

    if ($RiskScore -ge 70) { return "high" }
    if ($RiskScore -ge 30) { return "medium" }
    return "low"
}

function Get-GxLeagueSafetyHeuristics {
    param(
        [string]$WinwsArguments = "",
        [string[]]$UnsafeReasons = @()
    )

    $text = if ($null -eq $WinwsArguments) { "" } else { $WinwsArguments.ToLowerInvariant() }
    $reasons = @(Normalize-GxStringArray -Items $UnsafeReasons)
    $score = 100
    $signals = New-Object System.Collections.Generic.List[string]

    foreach ($reason in @($reasons)) {
        switch -Regex ($reason) {
            'GameFilter|GModeRange' {
                $score -= 30
                [void]$signals.Add("broad_game_filter")
                continue
            }
            '1024-65535|50000\+' {
                $score -= 25
                [void]$signals.Add("broad_udp_scope")
                continue
            }
            'Discord Voice|RTC|19294-19344|discord,stun|fake-stun|fake-discord|any-protocol' {
                $score -= 20
                [void]$signals.Add("aggressive_udp_desync")
                continue
            }
            'badseq|md5sig|fakedsplit|multidisorder' {
                $score -= 12
                [void]$signals.Add("aggressive_desync")
                continue
            }
        }
    }

    foreach ($pattern in @(
        '2099',
        '5222',
        '5223',
        '8088',
        '8393-8400',
        '5000-5500'
    )) {
        if ($text -match [regex]::Escape($pattern)) {
            $score -= 15
            [void]$signals.Add("riot_port_touched:$pattern")
        }
    }

    $score = [Math]::Max(0, [Math]::Min(100, $score))
    $leagueSafe = ($score -ge 75)
    $gameRisk = if ($score -lt 45) { "high" } elseif ($score -lt 75) { "medium" } else { "low" }

    return [PSCustomObject]@{
        league_safe = $leagueSafe
        league_safe_score = $score
        game_risk = $gameRisk
        protected_path_signals = @($signals | Select-Object -Unique)
    }
}

function Normalize-GxLogicalStatus {
    param(
        [string]$LogicalStatus = "",
        [bool]$Usable = $false,
        [string]$Bucket = "",
        [string]$QualityClass = "",
        [string]$ArchiveReason = ""
    )

    $normalizedBucket = ([string]$Bucket).ToLowerInvariant()
    if ($normalizedBucket -ne "work") {
        return "broken"
    }
    if (-not $Usable) {
        return "broken"
    }

    switch (([string]$LogicalStatus).ToLowerInvariant()) {
        "safe_work" { return "safe_work" }
        "work_degraded" { return "work_degraded" }
        "balanced_work" { return "balanced_work" }
        "risky_work" { return "risky_work" }
        "discord_only" { return "discord_only" }
        "youtube_only" { return "youtube_only" }
        "broken" { return "broken" }
        "lab_only" { return "lab_only" }
        "quarantine" { return "quarantine" }
    }

    $normalizedBucket = ([string]$Bucket).ToLowerInvariant()
    if ($normalizedBucket -eq "quarantine") { return "quarantine" }
    if ($normalizedBucket -eq "lab") { return "lab_only" }
    if (-not $Usable) { return "broken" }

    switch (([string]$ArchiveReason).ToLowerInvariant()) {
        "discord_only" { return "discord_only" }
        "youtube_only" { return "youtube_only" }
    }

    if ($normalizedBucket -eq "archive") {
        return "balanced_work"
    }

    switch (([string]$QualityClass).ToLowerInvariant()) {
        "clean" { return "safe_work" }
        "degraded" { return "work_degraded" }
        "balanced" { return "balanced_work" }
        "risky" { return "risky_work" }
        default { return "safe_work" }
    }
}

function Get-GxResultLatency {
    param(
        [object]$Result,
        [string]$TargetName
    )

    $report = Get-ObjectPropertyValue -InputObject $Result -Name "HealthReport" -Default $null
    if ($null -eq $report) {
        return 0
    }

    $target = Get-GxTargetProbe -Report $report -Name $TargetName
    return [int](Get-ObjectPropertyValue -InputObject $target -Name "latency_ms" -Default 0)
}

function Get-GxResultCapabilityDisplay {
    param(
        [object]$Result,
        [string]$CapabilityName,
        [object]$Capability = $null
    )

    if ($PSBoundParameters.ContainsKey("Capability")) {
        $value = [bool]$Capability
    } else {
        $value = [bool](Get-ObjectPropertyValue -InputObject $Result -Name $CapabilityName -Default $false)
    }
    return $(if ($value) { "OK" } else { "FAIL" })
}

function Get-GxRecommendationLabel {
    param(
        [object]$Result,
        [object]$RecommendedResult
    )

    if ($null -eq $Result) {
        return ""
    }

    $resultPath = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $Result -Name "Config" -Default $null) -Name "Path" -Default "")
    $recommendedPath = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $RecommendedResult -Name "Config" -Default $null) -Name "Path" -Default "")
    if ((-not [string]::IsNullOrWhiteSpace($resultPath)) -and ($resultPath -eq $recommendedPath)) {
        return "BEST"
    }

    $logicalStatus = Normalize-GxLogicalStatus -LogicalStatus ([string](Get-ObjectPropertyValue -InputObject $Result -Name "LogicalStatus" -Default "")) -Usable:([bool](Get-ObjectPropertyValue -InputObject $Result -Name "Usable" -Default $false)) -Bucket ([string](Get-ObjectPropertyValue -InputObject $Result -Name "Bucket" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $Result -Name "QualityClass" -Default "")) -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $Result -Name "ArchiveReason" -Default ""))
    if ($logicalStatus -in @("balanced_work", "risky_work", "discord_only", "youtube_only")) {
        return "fallback"
    }

    return ""
}

function Get-UsabilityDisplayStatus {
    param(
        [string]$PrimaryStatus,
        [string]$QualityClass = ""
    )

    if ($PrimaryStatus -eq "WORK") {
        switch ($QualityClass) {
            "clean" { return "WORK" }
            "degraded" { return "WORK | degraded" }
            "balanced" { return "WORK | balanced" }
            "risky" { return "WORK | risky" }
            default { return "WORK" }
        }
    }

    if ($PrimaryStatus -eq "LAB") { return "LAB" }
    if ($PrimaryStatus -eq "QUARANTINE") { return "QUARANTINE" }
    return "BROKEN"
}

function Normalize-GxPrimaryStatus {
    param(
        [string]$Status = "",
        [bool]$Usable = $false,
        [string]$Bucket = ""
    )

    switch ([string]$Status) {
        "WORK" { return "WORK" }
        "LAB" { return "LAB" }
        "BROKEN" { return "BROKEN" }
        "QUARANTINE" { return "QUARANTINE" }
        "ARCHIVE" { return "BROKEN" }
        "SAFE_WORK" { return "WORK" }
        "WORK_DEGRADED" { return "WORK" }
        "BALANCED_WORK" { return "WORK" }
        "SAFE" { return "WORK" }
        "BALANCED" { return "WORK" }
        default {
            if ($Usable) { return "WORK" }
            switch ([string]$Bucket) {
                "work" { return "WORK" }
                "lab" { return "LAB" }
                "quarantine" { return "QUARANTINE" }
                default { return "BROKEN" }
            }
        }
    }
}

function Normalize-GxQualityClass {
    param(
        [string]$QualityClass = "",
        [string]$SelectionTier = "",
        [string]$PrimaryStatus = "",
        [bool]$Usable = $false,
        [int]$RiskScore = 0
    )

    $quality = if ([string]::IsNullOrWhiteSpace($QualityClass)) { [string]$SelectionTier } else { [string]$QualityClass }
    switch ($quality) {
        "clean" { return "clean" }
        "degraded" { return "degraded" }
        "balanced" { return "balanced" }
        "risky" { return "risky" }
        "risky_work" { return "risky" }
        "safe" { return "clean" }
        "degraded-safe" { return "degraded" }
        "balanced-fallback" { return "balanced" }
        "risky-work" { return "risky" }
        "lab" { return "risky" }
        "quarantine" { return "quarantine" }
        "broken" { return "broken" }
    }

    switch (Normalize-GxPrimaryStatus -Status $PrimaryStatus -Usable:$Usable) {
        "WORK" {
            if ($RiskScore -ge 70) { return "risky" }
            if ($RiskScore -ge 30) { return "balanced" }
            return "clean"
        }
        "LAB" { return "risky" }
        "QUARANTINE" { return "quarantine" }
        default { return "broken" }
    }
}

function Normalize-GxSelectionTier {
    param(
        [string]$SelectionTier = "",
        [string]$QualityClass = "",
        [string]$PrimaryStatus = "",
        [bool]$Usable = $false,
        [int]$RiskScore = 0
    )

    switch ([string]$SelectionTier) {
        "clean" { return "clean" }
        "degraded" { return "degraded" }
        "balanced" { return "balanced" }
        "risky" { return "risky" }
        "risky_work" { return "risky" }
        "safe" { return "clean" }
        "degraded-safe" { return "degraded" }
        "balanced-fallback" { return "balanced" }
        "risky-work" { return "risky" }
        "lab" { return "lab" }
        "quarantine" { return "quarantine" }
        "broken" { return "broken" }
    }

    $quality = Normalize-GxQualityClass -QualityClass $QualityClass -PrimaryStatus $PrimaryStatus -Usable:$Usable -RiskScore $RiskScore
    switch ($quality) {
        "clean" { return "clean" }
        "degraded" { return "degraded" }
        "balanced" { return "balanced" }
        "risky" {
            if ((Normalize-GxPrimaryStatus -Status $PrimaryStatus -Usable:$Usable) -eq "WORK") {
                return "risky"
            }
            return "lab"
        }
        "quarantine" { return "quarantine" }
        default { return "broken" }
    }
}

function Get-GxWorkBreakdown {
    param([array]$Results)

    $all = @($Results)
    $usableStatuses = @("safe_work", "work_degraded", "balanced_work", "risky_work", "discord_only", "youtube_only")
    $statusByPath = @{}
    foreach ($result in @($all)) {
        $configPath = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $result -Name "Config" -Default $null) -Name "Path" -Default "")
        if ([string]::IsNullOrWhiteSpace($configPath)) {
            $configPath = [guid]::NewGuid().ToString()
        }
        $statusByPath[$configPath] = Normalize-GxLogicalStatus `
            -LogicalStatus ([string](Get-ObjectPropertyValue -InputObject $result -Name "LogicalStatus" -Default "")) `
            -Usable:([bool](Get-ObjectPropertyValue -InputObject $result -Name "Usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $result -Name "IsWorking" -Default $false))) ) `
            -Bucket ([string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")) `
            -QualityClass ([string](Get-ObjectPropertyValue -InputObject $result -Name "QualityClass" -Default "")) `
            -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $result -Name "ArchiveReason" -Default ""))
    }

    $usable = @($all | Where-Object {
        $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
        $statusByPath[$path] -in $usableStatuses
    })
    $broken = @($all | Where-Object {
        $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
        $statusByPath[$path] -eq "broken"
    })
    $lab = @($all | Where-Object {
        $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
        $statusByPath[$path] -eq "lab_only"
    })
    $quarantine = @($all | Where-Object {
        $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
        $statusByPath[$path] -eq "quarantine"
    })

    return [PSCustomObject]@{
        usable = $usable.Count
        clean = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "safe_work"
        }).Count
        degraded = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "work_degraded"
        }).Count
        balanced = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -in @("balanced_work", "discord_only", "youtube_only")
        }).Count
        risky = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            ($statusByPath[$path] -eq "risky_work") -or
            ((Normalize-GxQualityClass -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "QualityClass" -Default "")) -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "SelectionTier" -Default "")) -PrimaryStatus ([string](Get-ObjectPropertyValue -InputObject $_ -Name "WorkState" -Default "WORK")) -Usable:$true -RiskScore ([int](Get-ObjectPropertyValue -InputObject $_ -Name "RiskScore" -Default 0))) -eq "risky")
        }).Count
        safe_work = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "safe_work"
        }).Count
        work_degraded = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "work_degraded"
        }).Count
        balanced_work = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "balanced_work"
        }).Count
        risky_work = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "risky_work"
        }).Count
        discord_only = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "discord_only"
        }).Count
        youtube_only = @($usable | Where-Object {
            $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
            $statusByPath[$path] -eq "youtube_only"
        }).Count
        broken = $broken.Count
        lab = $lab.Count
        quarantine = $quarantine.Count
    }
}

function Normalize-GxStringArray {
    param([object[]]$Items = @())

    return @(
        @($Items) |
        ForEach-Object { [string]$_ } |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Select-Object -Unique
    )
}

function Get-RiskScoreFromReasons {
    param([string[]]$UnsafeReasons = @())

    $score = 0
    foreach ($reason in @($UnsafeReasons)) {
        switch -Regex ([string]$reason) {
            'GameFilter|GModeRange' { $score += 30; break }
            '1024-65535' { $score += 25; break }
            '50000\+' { $score += 20; break }
            'Discord Voice|RTC|19294-19344|discord,stun|fake-stun|fake-discord|any-protocol' { $score += 25; break }
            'badseq|md5sig|fakedsplit|multidisorder' { $score += 15; break }
            default { $score += 10 }
        }
    }

    return [Math]::Min(100, [Math]::Max(0, $score))
}

function Test-GxProbeOk {
    param([object]$Probe)

    return ([string](Get-ObjectPropertyValue -InputObject $Probe -Name "status" -Default "FAIL") -eq "OK")
}

function Get-GxTargetProbe {
    param(
        [object]$Report,
        [string]$Name
    )

    $targets = @([object[]](Get-ObjectPropertyValue -InputObject $Report -Name "targets" -Default @()))
    return @($targets | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "name" -Default "") -eq $Name } | Select-Object -First 1)[0]
}

function Get-GxLatencyScore {
    param([int]$AverageLatencyMs)

    if ($AverageLatencyMs -le 0) { return 50 }
    if ($AverageLatencyMs -le 250) { return 100 }
    if ($AverageLatencyMs -le 500) { return 80 }
    if ($AverageLatencyMs -le 1000) { return 60 }
    if ($AverageLatencyMs -le 2000) { return 35 }
    return 10
}

function Get-RealUserUsabilityClassification {
    param(
        [object]$Report,
        [string]$WinwsArguments = "",
        [string]$ConfigName = "",
        [string[]]$UnsafeReasons = @(),
        [bool]$ProcessCrashed = $false,
        [bool]$NetworkMeltdown = $false
    )

    $riskFlags = @(Normalize-GxStringArray -Items $UnsafeReasons)
    $riskScore = Get-RiskScoreFromReasons -UnsafeReasons $riskFlags
    $leagueSafety = Get-GxLeagueSafetyHeuristics -WinwsArguments $WinwsArguments -UnsafeReasons $riskFlags
    $criticalFailures = New-Object System.Collections.Generic.List[string]
    $degradedReasons = New-Object System.Collections.Generic.List[string]
    $discordUsable = $false
    $youtubeUsable = $false
    $stableHttpsObserved = $false
    $partiallyUsable = $false
    $voiceHardFail = $false
    $dnsOk = $false
    $tcpOk = $false
    $cloudflareOk = $false
    $googleOk = $false
    $processOk = $true
    $discordTransportOk = $false
    $discordApiOk = $false
    $discordAppOk = $false
    $discordCdnOk = $false
    $discordGatewayOk = $false
    $youtubeWebOk = $false
    $youtubeVideoOk = $false
    $latencyMs = 0
    $gatewayLatencyMs = 0
    $cloudflareLatencyMs = 0
    $googleLatencyMs = 0
    $voiceSafeScore = Get-VoiceSafeScore -WinwsArguments $WinwsArguments -ConfigName $ConfigName

    if ($ProcessCrashed) {
        [void]$criticalFailures.Add("winws ���������� �� ����� ��������.")
    }

    if ($null -eq $Report) {
        [void]$criticalFailures.Add("Health report �����������.")
    } else {
        $processOk = ([bool](Get-ObjectPropertyValue -InputObject $Report -Name "network_only" -Default $false) -or [bool](Get-ObjectPropertyValue -InputObject $Report -Name "process_running" -Default $false))
        if (-not $processOk) {
            [void]$criticalFailures.Add("winws process �� ��������� � ������� ���������.")
        }

        $dnsOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.level1 -Name "dns" -Default $null))
        $tcpOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.level1 -Name "tcp_ipv4" -Default $null))
        $cloudflareOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report -Name "cloudflare" -Default $null))
        $googleOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report -Name "google" -Default $null))
        $discordTransportOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "transport" -Default $null))
        $discordApiOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "api" -Default $null))
        $discordAppOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "app" -Default $null))
        $discordCdnOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "cdn" -Default $null))
        $discordGatewayOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "gateway" -Default $null))
        $youtubeWebOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.youtube -Name "web" -Default $null))
        $youtubeVideoOk = (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.youtube -Name "video" -Default $null))

        $discordUsable = ($discordAppOk -and $discordGatewayOk)
        $youtubeUsable = ($youtubeWebOk -or $youtubeVideoOk)
        $stableHttpsObserved = ($discordTransportOk -or (($cloudflareOk -or $googleOk) -and ($discordApiOk -or $youtubeWebOk)))
        $latencyMs = Get-HealthLatencyAverage -HealthReport $Report
        $gatewayLatencyMs = Get-GxResultLatency -Result ([PSCustomObject]@{ HealthReport = $Report }) -TargetName "Discord Gateway"
        $cloudflareLatencyMs = Get-GxResultLatency -Result ([PSCustomObject]@{ HealthReport = $Report }) -TargetName "Cloudflare 1.1.1.1"
        $googleLatencyMs = Get-GxResultLatency -Result ([PSCustomObject]@{ HealthReport = $Report }) -TargetName "Google 204"

        $voice = Get-ObjectPropertyValue -InputObject $Report.discord -Name "voice" -Default $null
        $voiceStatus = [string](Get-ObjectPropertyValue -InputObject $voice -Name "status" -Default "")
        $voiceHardFail = ($voiceStatus -eq "FAIL")

        if (-not $dnsOk) { [void]$criticalFailures.Add("L1 DNS IPv4 �� ��������.") }
        if (-not $tcpOk) { [void]$criticalFailures.Add("L1 TCP IPv4 �� ��������.") }
        if (-not ($cloudflareOk -or $googleOk)) {
            $targetServiceSignalOk = ($discordTransportOk -or $discordApiOk -or $discordAppOk -or $discordGatewayOk -or $youtubeWebOk -or $youtubeVideoOk)
            if ($targetServiceSignalOk) {
                [void]$degradedReasons.Add("HTTPS_NOT_CONFIRMED: baseline HTTPS �� �����������, �� ������� ������� ���� ������� ������.")
            } else {
                [void]$criticalFailures.Add("HTTPS_NOT_CONFIRMED: baseline HTTPS �� ����������� ������������ ������.")
            }
        }
        if ($voiceHardFail) { [void]$criticalFailures.Add("Discord Voice/RTC ��� ������ FAIL.") }

        foreach ($signal in @(Get-HealthSoftSignals -Report $Report)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$signal)) {
                [void]$degradedReasons.Add([string]$signal)
            }
        }
        if (-not $youtubeWebOk) {
            [void]$degradedReasons.Add("YouTube Web �� ������ client-like probe.")
        }
        if (-not $youtubeVideoOk) {
            [void]$degradedReasons.Add("YouTube Video Range/CDN �� ����������� synthetic probe.")
        }
        if (-not (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "asset" -Default $null))) {
            [void]$degradedReasons.Add("Discord Asset/CDN ���� ����������.")
        }
        if (-not (Test-GxProbeOk -Probe (Get-ObjectPropertyValue -InputObject $Report.discord -Name "cdn" -Default $null))) {
            [void]$degradedReasons.Add("Discord CDN �������� �����������.")
        }
        if (-not $discordUsable) {
            [void]$degradedReasons.Add("Discord usable �� ����������� ���������.")
        }
        if (-not $youtubeUsable) {
            [void]$degradedReasons.Add("YouTube usable �� ����������� ���������.")
        }
    }

    $meltdown = $NetworkMeltdown -or ($Report -and (Test-HealthReportMeltdown -Report $Report))
    $coreNetworkUsable = ($dnsOk -and $tcpOk -and $cloudflareOk -and $googleOk)
    $universalUsable = ($processOk -and (-not $voiceHardFail) -and $discordUsable -and $youtubeUsable)
    $discordOnlyUsable = ($processOk -and (-not $voiceHardFail) -and $discordUsable -and (-not $youtubeUsable))
    $youtubeOnlyUsable = ($processOk -and $youtubeUsable -and (-not $discordUsable))
    $usable = ($universalUsable -or $discordOnlyUsable -or $youtubeOnlyUsable)
    $partiallyUsable = ($discordOnlyUsable -or $youtubeOnlyUsable)
    $usabilityVerdict = if ($usable) { if ($partiallyUsable) { "partially_usable" } else { "usable" } } else { "broken" }
    $discordUsabilityScore = 0
    $youtubeScore = 0
    $stabilityScore = 0
    $latencyScore = 50

    if ($Report) {
        if (Test-GxProbeOk -Probe $Report.discord.transport) { $discordUsabilityScore += 15 }
        if (Test-GxProbeOk -Probe $Report.discord.api) { $discordUsabilityScore += 10 }
        if (Test-GxProbeOk -Probe $Report.discord.app) { $discordUsabilityScore += 30 }
        if (Test-GxProbeOk -Probe $Report.discord.asset) { $discordUsabilityScore += 10 }
        if (Test-GxProbeOk -Probe $Report.discord.cdn) { $discordUsabilityScore += 10 }
        if (Test-GxProbeOk -Probe $Report.discord.gateway) { $discordUsabilityScore += 25 }
        if (Test-GxProbeOk -Probe $Report.youtube.web) { $youtubeScore += 70 }
        if (Test-GxProbeOk -Probe $Report.youtube.video) { $youtubeScore += 30 }
        $stabilityScore = if ($usable) { 100 } else { [int][Math]::Round(([int](Get-ObjectPropertyValue -InputObject $Report -Name "passed_targets" -Default 0) / [double][Math]::Max(1, [int](Get-ObjectPropertyValue -InputObject $Report -Name "total_targets" -Default 1))) * 100) }
        $latencyScore = Get-GxLatencyScore -AverageLatencyMs (Get-HealthLatencyAverage -HealthReport $Report)
    }

    $rtcScore = [Math]::Max(0, [Math]::Min(100, $voiceSafeScore - [int][Math]::Round($riskScore / 3.0)))
    $baseRank = [int][Math]::Round(($discordUsabilityScore * 0.35) + ($rtcScore * 0.20) + ($youtubeScore * 0.15) + ($latencyScore * 0.15) + ($stabilityScore * 0.15))
    if ($degradedReasons.Count -gt 0) { $baseRank -= 5 }
    if ($riskScore -gt 0) { $baseRank -= [Math]::Min(18, [int][Math]::Round($riskScore / 6.0)) }
    if ($usable -and -not $universalUsable) {
        $baseRank = [Math]::Min($baseRank, 68)
    }
    if (-not $usable) { $baseRank = [Math]::Min($baseRank, 35) }
    $finalRankScore = [Math]::Max(0, [Math]::Min(100, $baseRank))
    $confidenceLevel = Get-UsabilityConfidenceLevel -Score $finalRankScore

    $qualityClass = "broken"
    $selectionTier = "broken"
    $logicalStatus = "broken"
    $archiveReason = ""
    $rtcRisk = Get-GxRiskLevel -RiskScore ([Math]::Max($riskScore, (100 - $rtcScore)))
    $gameRisk = [string](Get-ObjectPropertyValue -InputObject $leagueSafety -Name "game_risk" -Default $(if (($riskScore -ge 70) -or ($voiceSafeScore -lt 45)) { "high" } elseif (($riskScore -ge 30) -or ($voiceSafeScore -lt 75)) { "medium" } else { "low" }))
    $leagueSafe = [bool](Get-ObjectPropertyValue -InputObject $leagueSafety -Name "league_safe" -Default $false)
    $leagueSafeScore = [int](Get-ObjectPropertyValue -InputObject $leagueSafety -Name "league_safe_score" -Default 0)
    $voiceRisk = Get-GxDiscordVoiceRiskAnalysis -WinwsArguments $WinwsArguments -UnsafeReasons $riskFlags -VoiceSafeScore $voiceSafeScore -RtcRisk $rtcRisk
    $discordVoiceSafe = [bool](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "discord_voice_safe" -Default $false)
    $discordVoiceRisk = [string](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "discord_voice_risk" -Default $rtcRisk)
    $discord5000msRisk = [string](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "discord_5000ms_risk" -Default $rtcRisk)
    $gameFilterRisk = [string](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "gamefilter_risk" -Default "low")
    $ipsetFilterRisk = [string](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "ipset_filter_risk" -Default "low")
    $recommendationClass = "broken"

    if ($ProcessCrashed) {
        $bucket = "quarantine"
        $workState = "QUARANTINE"
        $profileClass = "QUARANTINE"
        $qualityClass = "quarantine"
        $selectionTier = "quarantine"
        $logicalStatus = "quarantine"
        $eligible = $false
        $rtcSafe = $false
        $recommendationClass = "broken"
    } elseif ($universalUsable) {
        $workState = "WORK"
        $profileClass = "WORK"
        $qualityClass = Get-WorkQualityClass -RiskScore $riskScore -DegradedReasons @($degradedReasons) -PartiallyUsable:$false
        switch ($qualityClass) {
            "clean" {
                $bucket = "work"
                $logicalStatus = "safe_work"
                $selectionTier = "clean"
            }
            "degraded" {
                $bucket = "work"
                $logicalStatus = "work_degraded"
                $selectionTier = "degraded"
            }
            "risky" {
                $bucket = "work"
                $logicalStatus = "risky_work"
                $selectionTier = "risky"
            }
            default {
                $bucket = "work"
                $logicalStatus = "balanced_work"
                $selectionTier = "balanced"
            }
        }
        $eligible = $true
        $rtcSafe = ($qualityClass -in @("clean", "degraded"))
        if ($leagueSafe -and ($rtcRisk -ne "high") -and ($gameRisk -ne "high") -and ($discord5000msRisk -ne "high") -and $discordVoiceSafe) {
            $recommendationClass = "universal_safe_playable_estimated"
        } elseif (($rtcRisk -ne "high") -and ($discord5000msRisk -ne "high") -and ($gameRisk -ne "high")) {
            $recommendationClass = "discord_youtube_rtc_safe"
        } else {
            $recommendationClass = "discord_youtube_only"
        }
    } elseif ($discordOnlyUsable) {
        $bucket = "work"
        $workState = "WORK"
        $profileClass = "WORK"
        $qualityClass = if ($riskScore -ge 70) { "risky" } else { "balanced" }
        $selectionTier = "discord_only"
        $logicalStatus = "discord_only"
        $eligible = $true
        $rtcSafe = ($riskScore -lt 70)
        $recommendationClass = "discord_only"
    } elseif ($youtubeOnlyUsable) {
        $bucket = "work"
        $workState = "WORK"
        $profileClass = "WORK"
        $qualityClass = if ($riskScore -ge 70) { "risky" } else { "balanced" }
        $selectionTier = "youtube_only"
        $logicalStatus = "youtube_only"
        $eligible = $true
        $rtcSafe = ($riskScore -lt 70)
        $recommendationClass = "youtube_only"
    } elseif ($riskScore -gt 0) {
        $bucket = "lab"
        $workState = "LAB"
        $profileClass = "LAB"
        $qualityClass = if ($riskScore -ge 70) { "risky" } else { "balanced" }
        $selectionTier = "lab"
        $logicalStatus = "lab_only"
        $eligible = $false
        $rtcSafe = $false
        $recommendationClass = "lab_only"
    } else {
        $bucket = "archive"
        $workState = "BROKEN"
        $profileClass = "BROKEN"
        $qualityClass = "broken"
        $selectionTier = "broken"
        $logicalStatus = "broken"
        $eligible = $false
        $rtcSafe = $false
        if (-not $discordUsable -and -not $youtubeUsable) {
            if (-not $discordGatewayOk) {
                $archiveReason = "failed_gateway"
            } elseif (-not $discordAppOk) {
                $archiveReason = "failed_discord"
            } elseif (-not $youtubeWebOk -and -not $youtubeVideoOk) {
                $archiveReason = "failed_youtube"
            } else {
                $archiveReason = "failed_verify"
            }
        } elseif (-not $discordUsable) {
            $archiveReason = if (-not $discordGatewayOk) { "failed_gateway" } else { "failed_discord" }
        } elseif (-not $youtubeUsable) {
            $archiveReason = "failed_youtube"
        } else {
            $archiveReason = "failed_verify"
        }
        $recommendationClass = "broken"
    }

    if ($usable -and $recommendationClass -eq "discord_youtube_only" -and ($gameRisk -eq "high")) {
        $recommendationClass = "league_unsafe"
    }
    if ($usable -and (($rtcRisk -eq "high") -or ($discord5000msRisk -eq "high")) -and $recommendationClass -notin @("discord_only", "youtube_only")) {
        $recommendationClass = "rtc_unsafe"
    }

    $reason = if ($logicalStatus -eq "safe_work") {
        "REAL USER usable: safe_work."
    } elseif ($logicalStatus -eq "work_degraded") {
        "REAL USER usable: work_degraded."
    } elseif ($logicalStatus -eq "balanced_work") {
        "REAL USER usable: balanced_work."
    } elseif ($logicalStatus -eq "risky_work") {
        "REAL USER usable: risky_work."
    } elseif ($logicalStatus -eq "discord_only") {
        "Discord usable �����������, �� YouTube �� �����������."
    } elseif ($logicalStatus -eq "youtube_only") {
        "YouTube usable �����������, �� Discord usable �� �����������."
    } elseif ($criticalFailures.Count -gt 0) {
        (@($criticalFailures) | Select-Object -Unique) -join " | "
    } elseif ($workState -eq "LAB") {
        "������� ������� ��� LAB: usable �� �����������, ��� ���� ���� risk flags ({0})." -f ($riskFlags -join ", ")
    } else {
        "������� �� ������ real-world usability floor."
    }

    return [PSCustomObject]@{
        usable = $usable
        work_state = $workState
        profile_class = $profileClass
        quality_class = $qualityClass
        selection_tier = $selectionTier
        selection_eligible = $eligible
        rtc_safe = $rtcSafe
        bucket = $bucket
        physical_bucket = $bucket
        logical_status = $logicalStatus
        archive_reason = $archiveReason
        reason = $reason
        usability_verdict = $usabilityVerdict
        confidence_level = $confidenceLevel
        critical_failures = @($criticalFailures | Select-Object -Unique)
        degraded_reasons = @($degradedReasons | Select-Object -Unique)
        risk_flags = @($riskFlags)
        risk_score = $riskScore
        discord_usable = $discordUsable
        discord_app_status = if ($discordAppOk) { "ok" } else { "fail" }
        discord_api_status = if ($discordApiOk) { "ok" } else { "fail" }
        discord_gateway_status = if ($discordGatewayOk) { "ok" } else { "fail" }
        discord_cdn_status = if ($discordCdnOk) { "ok" } else { "fail" }
        discord_app_usable = $discordAppOk
        discord_gateway_usable = $discordGatewayOk
        discord_voice_safe = $discordVoiceSafe
        discord_voice_status = if ($voiceHardFail) { "fail" } else { "not_tested" }
        discord_voice_route_status = "not_tested"
        discord_voice_user_confirmed = $false
        discord_voice_failure_reason = if ($voiceHardFail) { "static_udp_probe_fail" } else { "unknown" }
        discord_voice_checked_at = ""
        discord_voice_check_method = "static_risk"
        discord_voice_risk = $discordVoiceRisk
        discord_5000ms_risk = $discord5000msRisk
        gamefilter_risk = $gameFilterRisk
        ipset_filter_risk = $ipsetFilterRisk
        voice_risk_reasons = @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $voiceRisk -Name "voice_risk_reasons" -Default @()))
        voice_recommended_action = [string](Get-ObjectPropertyValue -InputObject $voiceRisk -Name "recommended_action" -Default "")
        youtube_usable = $youtubeUsable
        universal_usable = $universalUsable
        recommendation_class = $recommendationClass
        league_safe = $leagueSafe
        league_safe_score = $leagueSafeScore
        rtc_risk = $rtcRisk
        game_risk = $gameRisk
        latency_ms = $latencyMs
        gateway_latency_ms = $gatewayLatencyMs
        cloudflare_latency_ms = $cloudflareLatencyMs
        google_latency_ms = $googleLatencyMs
        discord_usability_score = [Math]::Min(100, $discordUsabilityScore)
        rtc_score = $rtcScore
        youtube_score = [Math]::Min(100, $youtubeScore)
        latency_score = $latencyScore
        stability_score = $stabilityScore
        final_rank_score = $finalRankScore
    }
}

function Test-ConfigUniversalSafe {
    param(
        [string]$WinwsArguments,
        [string]$ConfigName = ""
    )

    if ([string]::IsNullOrWhiteSpace($WinwsArguments)) {
        return $false
    }

    $unsafeReasons = @(Get-UnsafeProfileReasons -WinwsArguments $WinwsArguments -ConfigName $ConfigName)
    if ($unsafeReasons.Count -gt 0) {
        return $false
    }

    return ((Get-VoiceSafeScore -WinwsArguments $WinwsArguments -ConfigName $ConfigName) -ge 70)
}

function Test-ResultAllowedForCurrentMode {
    param([object]$Result)

    if (-not (Test-StrictResultShape -Result $Result) -or -not [bool](Get-ObjectPropertyValue -InputObject $Result -Name "IsWorking" -Default $false)) {
        return $false
    }
    $eligible = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "SelectionEligible" -Default $false)
    if ($eligible) {
        return $true
    }

    $meta = Get-SelectedResultStateMetadata -SelectedResult $Result
    return [bool]$meta.selection_eligible
}

function Get-SelectedResultStateMetadata {
    param([object]$SelectedResult)

    $existingClass = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ProfileClass" -Default "")
    $existingEligible = Get-ObjectPropertyValue -InputObject $SelectedResult -Name "SelectionEligible" -Default $null
    $existingRtcSafe = Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcSafe" -Default $null
    if (-not [string]::IsNullOrWhiteSpace($existingClass)) {
        $riskFlags = @(Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RiskFlags" -Default (Get-ObjectPropertyValue -InputObject $SelectedResult -Name "UnsafeReasons" -Default @()))
        $existingUsable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "IsWorking" -Default $false)))
        $workState = Normalize-GxPrimaryStatus -Status ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WorkState" -Default $existingClass)) -Usable:$existingUsable -Bucket ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Bucket" -Default ""))
        $profileClass = Normalize-GxPrimaryStatus -Status $existingClass -Usable:$existingUsable -Bucket ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Bucket" -Default ""))
        $selectionTier = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "SelectionTier" -Default "")
        $qualityClass = Normalize-GxQualityClass -QualityClass ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "QualityClass" -Default "")) -SelectionTier $selectionTier -PrimaryStatus $workState -Usable:$existingUsable -RiskScore ([int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RiskScore" -Default 0))
        $normalizedTier = Normalize-GxSelectionTier -SelectionTier $selectionTier -QualityClass $qualityClass -PrimaryStatus $workState -Usable:$existingUsable -RiskScore ([int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RiskScore" -Default 0))
        $logicalStatus = Normalize-GxLogicalStatus -LogicalStatus ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LogicalStatus" -Default "")) -Usable:$existingUsable -Bucket ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Bucket" -Default "")) -QualityClass $qualityClass -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ArchiveReason" -Default ""))
        return [PSCustomObject]@{
            profile_class = $profileClass
            work_state = $workState
            quality_class = $qualityClass
            selection_tier = $normalizedTier
            selection_eligible = if ($null -ne $existingEligible) { [bool]$existingEligible } else { Test-ProfileClassSelectable -ProfileClass $profileClass }
            rtc_safe = if ($null -ne $existingRtcSafe) { [bool]$existingRtcSafe } else { ($profileClass -eq "WORK" -and $qualityClass -in @("clean", "degraded")) }
            usability_verdict = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "UsabilityVerdict" -Default $(if ($existingUsable) { "usable" } else { "broken" }))
            confidence_level = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ConfidenceLevel" -Default (Get-UsabilityConfidenceLevel -Score ([int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "FinalRankScore" -Default 0))))
            logical_status = $logicalStatus
            physical_bucket = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Bucket" -Default "")
            archive_reason = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ArchiveReason" -Default "")
            discord_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $false)
            discord_app_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppStatus" -Default $(if ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppUsable" -Default $false)) { "ok" } else { "unknown" }))
            discord_api_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordApiStatus" -Default "unknown")
            discord_gateway_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayStatus" -Default $(if ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayUsable" -Default $false)) { "ok" } else { "unknown" }))
            discord_cdn_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordCdnStatus" -Default "unknown")
            discord_app_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppUsable" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $false)))
            discord_gateway_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayUsable" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $false)))
            discord_voice_safe = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceSafe" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcSafe" -Default $false)))
            discord_voice_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceStatus" -Default "not_tested")
            discord_voice_route_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceRouteStatus" -Default "not_tested")
            discord_voice_user_confirmed = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceUserConfirmed" -Default $false)
            discord_voice_failure_reason = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceFailureReason" -Default "unknown")
            discord_voice_checked_at = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceCheckedAt" -Default "")
            discord_voice_check_method = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceCheckMethod" -Default "static_risk")
            discord_voice_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcRisk" -Default "unknown")))
            discord_5000ms_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Discord5000MsRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcRisk" -Default "unknown")))
            gamefilter_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GameFilterRisk" -Default "unknown")
            ipset_filter_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "IpSetFilterRisk" -Default "unknown")
            voice_risk_reasons = @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceRiskReasons" -Default @()))
            voice_recommended_action = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceRecommendedAction" -Default "")
            youtube_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "YoutubeUsable" -Default $false)
            universal_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "UniversalUsable" -Default $existingUsable)
            recommendation_class = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RecommendationClass" -Default "")
            league_safe = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LeagueSafe" -Default $false)
            league_safe_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LeagueSafeScore" -Default 0)
            rtc_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcRisk" -Default "low")
            game_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GameRisk" -Default "low")
            latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LatencyMs" -Default 0)
            gateway_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GatewayLatencyMs" -Default 0)
            cloudflare_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "CloudflareLatencyMs" -Default 0)
            google_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GoogleLatencyMs" -Default 0)
            rank_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "FinalRankScore" -Default 0)
            confidence = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Score" -Default 0)
            unsafe_reasons = @($riskFlags)
            risk_flags = @($riskFlags)
        }
    }

    $winwsArguments = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WinwsArguments" -Default "")
    $configName = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Config" -Default $null) -Name "Name" -Default "")
    $bucket = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Bucket" -Default "")
    $isSafe = (Test-ConfigUniversalSafe -WinwsArguments $winwsArguments -ConfigName $configName)
    $profileClass = Get-ProfileClassFromBucket -Bucket $bucket -IsSafe:$isSafe
    $qualityClass = if ($profileClass -eq "WORK") {
        if ($isSafe) { "clean" } else { "risky" }
    } elseif ($profileClass -eq "LAB") {
        "risky"
    } elseif ($profileClass -eq "QUARANTINE") {
        "quarantine"
    } else {
        "broken"
    }
    $rtcSafe = ($profileClass -eq "WORK" -and $qualityClass -in @("clean", "degraded"))
    $selectionEligible = ((Test-ProfileClassSelectable -ProfileClass $profileClass) -and [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "IsWorking" -Default $true))
    $unsafeReasons = @(Get-UnsafeProfileReasons -WinwsArguments $winwsArguments -ConfigName $configName)
    $logicalStatus = Normalize-GxLogicalStatus -Usable:$selectionEligible -Bucket $bucket -QualityClass $qualityClass -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ArchiveReason" -Default ""))
    $fallbackRtcRisk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcRisk" -Default "low")
    $fallbackVoiceScore = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceSafeScore" -Default (Get-VoiceSafeScore -WinwsArguments $winwsArguments -ConfigName $configName))
    $fallbackVoiceRisk = Get-GxDiscordVoiceRiskAnalysis -WinwsArguments $winwsArguments -UnsafeReasons $unsafeReasons -VoiceSafeScore $fallbackVoiceScore -RtcRisk $fallbackRtcRisk

    return [PSCustomObject]@{
        profile_class = $profileClass
        work_state = $profileClass
        quality_class = $qualityClass
        selection_tier = Normalize-GxSelectionTier -QualityClass $qualityClass -PrimaryStatus $profileClass -Usable:$selectionEligible
        selection_eligible = $selectionEligible
        rtc_safe = $rtcSafe
        usability_verdict = if ($selectionEligible) { "usable" } else { "broken" }
        confidence_level = Get-UsabilityConfidenceLevel -Score ([int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "FinalRankScore" -Default 0))
        logical_status = $logicalStatus
        physical_bucket = $bucket
        archive_reason = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ArchiveReason" -Default "")
        discord_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $selectionEligible)
        discord_app_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppStatus" -Default $(if ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppUsable" -Default $selectionEligible)) { "ok" } else { "unknown" }))
        discord_api_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordApiStatus" -Default "unknown")
        discord_gateway_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayStatus" -Default $(if ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayUsable" -Default $selectionEligible)) { "ok" } else { "unknown" }))
        discord_cdn_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordCdnStatus" -Default "unknown")
        discord_app_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordAppUsable" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $selectionEligible)))
        discord_gateway_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordGatewayUsable" -Default ([bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsable" -Default $selectionEligible)))
        discord_voice_safe = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceSafe" -Default ([bool](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "discord_voice_safe" -Default $rtcSafe)))
        discord_voice_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceStatus" -Default "not_tested")
        discord_voice_route_status = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceRouteStatus" -Default "not_tested")
        discord_voice_user_confirmed = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceUserConfirmed" -Default $false)
        discord_voice_failure_reason = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceFailureReason" -Default "unknown")
        discord_voice_checked_at = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceCheckedAt" -Default "")
        discord_voice_check_method = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceCheckMethod" -Default "static_risk")
        discord_voice_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordVoiceRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "discord_voice_risk" -Default $fallbackRtcRisk)))
        discord_5000ms_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Discord5000MsRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "discord_5000ms_risk" -Default $fallbackRtcRisk)))
        gamefilter_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GameFilterRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "gamefilter_risk" -Default "unknown")))
        ipset_filter_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "IpSetFilterRisk" -Default ([string](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "ipset_filter_risk" -Default "unknown")))
        voice_risk_reasons = @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceRiskReasons" -Default (Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "voice_risk_reasons" -Default @())))
        voice_recommended_action = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceRecommendedAction" -Default ([string](Get-ObjectPropertyValue -InputObject $fallbackVoiceRisk -Name "recommended_action" -Default "")))
        youtube_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "YoutubeUsable" -Default $false)
        universal_usable = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "UniversalUsable" -Default $selectionEligible)
        recommendation_class = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RecommendationClass" -Default "")
        league_safe = [bool](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LeagueSafe" -Default $false)
        league_safe_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LeagueSafeScore" -Default 0)
        rtc_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcRisk" -Default "low")
        game_risk = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GameRisk" -Default "low")
        latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LatencyMs" -Default 0)
        gateway_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GatewayLatencyMs" -Default 0)
        cloudflare_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "CloudflareLatencyMs" -Default 0)
        google_latency_ms = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "GoogleLatencyMs" -Default 0)
        rank_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "FinalRankScore" -Default 0)
        confidence = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Score" -Default 0)
        unsafe_reasons = @($unsafeReasons)
        risk_flags = @($unsafeReasons)
    }
}

function Set-GxObjectProperty {
    param(
        [object]$InputObject,
        [string]$Name,
        [object]$Value
    )

    if ($null -eq $InputObject) {
        return
    }

    $InputObject | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
}

function Repair-StrictResultConsistency {
    param(
        [string]$BundlePath,
        [object]$Result,
        [switch]$PersistClassification,
        [switch]$VerifyWorkOnly,
        [string]$LogPath = ""
    )

    if (-not (Test-StrictResultShape -Result $Result)) {
        return $Result
    }

    $config = Get-ObjectPropertyValue -InputObject $Result -Name "Config" -Default $null
    $configName = [string](Get-ObjectPropertyValue -InputObject $config -Name "Name" -Default "")
    $currentBucket = [string](Get-ObjectPropertyValue -InputObject $Result -Name "Bucket" -Default ([string](Get-ObjectPropertyValue -InputObject $config -Name "Tier" -Default "archive")))
    $unsafeReasons = @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $Result -Name "RiskFlags" -Default (Get-ObjectPropertyValue -InputObject $Result -Name "UnsafeReasons" -Default @())))
    $report = Get-ObjectPropertyValue -InputObject $Result -Name "HealthReport" -Default $null

    if ($report) {
        $classification = Get-RealUserUsabilityClassification -Report $report -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $Result -Name "WinwsArguments" -Default "")) -ConfigName $configName -UnsafeReasons $unsafeReasons -ProcessCrashed:($currentBucket -eq "quarantine")
    } else {
        $existingMeta = Get-SelectedResultStateMetadata -SelectedResult $Result
        $existingUsable = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "Usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $Result -Name "IsWorking" -Default $false)))
        $classification = [PSCustomObject]@{
            usable = $existingUsable
            work_state = $existingMeta.work_state
            profile_class = $existingMeta.profile_class
            quality_class = $existingMeta.quality_class
            selection_tier = $existingMeta.selection_tier
            selection_eligible = $existingMeta.selection_eligible
            rtc_safe = $existingMeta.rtc_safe
            bucket = $currentBucket
            reason = [string](Get-ObjectPropertyValue -InputObject $Result -Name "Reason" -Default "")
            usability_verdict = $existingMeta.usability_verdict
            confidence_level = $existingMeta.confidence_level
            critical_failures = @([string[]](Get-ObjectPropertyValue -InputObject $Result -Name "CriticalFailures" -Default @()))
            degraded_reasons = @([string[]](Get-ObjectPropertyValue -InputObject $Result -Name "DegradedReasons" -Default @()))
            risk_flags = @($unsafeReasons)
            risk_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "RiskScore" -Default 0)
            discord_usable = $existingMeta.discord_usable
            discord_app_status = $existingMeta.discord_app_status
            discord_api_status = $existingMeta.discord_api_status
            discord_gateway_status = $existingMeta.discord_gateway_status
            discord_cdn_status = $existingMeta.discord_cdn_status
            discord_app_usable = $existingMeta.discord_app_usable
            discord_gateway_usable = $existingMeta.discord_gateway_usable
            discord_voice_safe = $existingMeta.discord_voice_safe
            discord_voice_status = $existingMeta.discord_voice_status
            discord_voice_route_status = $existingMeta.discord_voice_route_status
            discord_voice_user_confirmed = $existingMeta.discord_voice_user_confirmed
            discord_voice_failure_reason = $existingMeta.discord_voice_failure_reason
            discord_voice_checked_at = $existingMeta.discord_voice_checked_at
            discord_voice_check_method = $existingMeta.discord_voice_check_method
            discord_voice_risk = $existingMeta.discord_voice_risk
            discord_5000ms_risk = $existingMeta.discord_5000ms_risk
            gamefilter_risk = $existingMeta.gamefilter_risk
            ipset_filter_risk = $existingMeta.ipset_filter_risk
            voice_risk_reasons = @($existingMeta.voice_risk_reasons)
            voice_recommended_action = $existingMeta.voice_recommended_action
            youtube_usable = $existingMeta.youtube_usable
            universal_usable = $existingMeta.universal_usable
            recommendation_class = $existingMeta.recommendation_class
            league_safe = $existingMeta.league_safe
            league_safe_score = $existingMeta.league_safe_score
            rtc_risk = $existingMeta.rtc_risk
            game_risk = $existingMeta.game_risk
            discord_usability_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "DiscordUsabilityScore" -Default 0)
            rtc_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "RtcScore" -Default 0)
            youtube_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "YoutubeScore" -Default 0)
            latency_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "LatencyScore" -Default 0)
            stability_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "StabilityScore" -Default 0)
            final_rank_score = [int](Get-ObjectPropertyValue -InputObject $Result -Name "FinalRankScore" -Default 0)
        }
    }

    # A strict endpoint-matrix verdict is authoritative.  The real-user
    # classifier may describe a failed profile as Discord-only/YouTube-only,
    # but that must not promote it back to WORK after strict verification.
    $strictPhase = [string](Get-ObjectPropertyValue -InputObject $Result -Name "Phase" -Default "")
    $strictDecision = ([string](Get-ObjectPropertyValue -InputObject $Result -Name "decision" -Default "")).ToUpperInvariant()
    if (($strictPhase -eq "strict") -and ($strictDecision -in @("WORK", "BROKEN"))) {
        $strictUsable = ($strictDecision -eq "WORK")
        Set-GxObjectProperty -InputObject $classification -Name "usable" -Value $strictUsable
        Set-GxObjectProperty -InputObject $classification -Name "bucket" -Value $(if ($strictUsable) { "work" } else { "broken" })
        Set-GxObjectProperty -InputObject $classification -Name "work_state" -Value $strictDecision
        Set-GxObjectProperty -InputObject $classification -Name "profile_class" -Value $strictDecision
        Set-GxObjectProperty -InputObject $classification -Name "selection_eligible" -Value $strictUsable
        Set-GxObjectProperty -InputObject $classification -Name "usability_verdict" -Value $(if ($strictUsable) { "usable" } else { "broken" })
        Set-GxObjectProperty -InputObject $classification -Name "logical_status" -Value $(if ($strictUsable) { "safe_work" } else { "broken" })
        Set-GxObjectProperty -InputObject $classification -Name "archive_reason" -Value $(if ($strictUsable) { "" } else { "failed_strict_verify" })
        Set-GxObjectProperty -InputObject $classification -Name "reason" -Value ([string](Get-ObjectPropertyValue -InputObject $Result -Name "Reason" -Default ""))
    }

    $desiredBucket = [string](Get-ObjectPropertyValue -InputObject $classification -Name "bucket" -Default $currentBucket)
    $desiredLogicalStatus = [string](Get-ObjectPropertyValue -InputObject $classification -Name "logical_status" -Default "")
    $desiredArchiveReason = [string](Get-ObjectPropertyValue -InputObject $classification -Name "archive_reason" -Default "")
    $desiredReason = [string](Get-ObjectPropertyValue -InputObject $classification -Name "reason" -Default "")
    $qualityClass = [string](Get-ObjectPropertyValue -InputObject $classification -Name "quality_class" -Default "")
    $usable = [bool](Get-ObjectPropertyValue -InputObject $classification -Name "usable" -Default $false)
    $riskScore = [int](Get-ObjectPropertyValue -InputObject $classification -Name "risk_score" -Default 0)

    if ($VerifyWorkOnly) {
        if ($usable) {
            $desiredBucket = "work"
            $desiredArchiveReason = ""
            if ([string]::IsNullOrWhiteSpace($desiredLogicalStatus) -or $desiredLogicalStatus -eq "broken") {
                $desiredLogicalStatus = if ($qualityClass -eq "risky") { "risky_work" } else { "balanced_work" }
            }
        } else {
            $desiredBucket = "broken"
            $desiredLogicalStatus = "broken"
            $desiredArchiveReason = "failed_verify"
            if ([string]::IsNullOrWhiteSpace($desiredReason)) {
                $desiredReason = "WORK pool cleanup: broken ������� ������� �� WORK � BROKEN."
            }
        }
    } elseif (-not $usable) {
        $desiredBucket = "broken"
    }

    $desiredWorkState = [string](Get-ObjectPropertyValue -InputObject $classification -Name "work_state" -Default "")
    $desiredProfileClass = [string](Get-ObjectPropertyValue -InputObject $classification -Name "profile_class" -Default "")
    $desiredSelectionTier = [string](Get-ObjectPropertyValue -InputObject $classification -Name "selection_tier" -Default "")
    $desiredEligible = [bool](Get-ObjectPropertyValue -InputObject $classification -Name "selection_eligible" -Default $false)
    $desiredRtcSafe = [bool](Get-ObjectPropertyValue -InputObject $classification -Name "rtc_safe" -Default $false)
    $desiredUsabilityVerdict = [string](Get-ObjectPropertyValue -InputObject $classification -Name "usability_verdict" -Default $(if ($usable) { "usable" } else { "broken" }))

    switch ($desiredBucket) {
        "work" {
            $desiredWorkState = "WORK"
            $desiredProfileClass = "WORK"
            $desiredSelectionTier = Normalize-GxSelectionTier -SelectionTier $desiredSelectionTier -QualityClass $qualityClass -PrimaryStatus "WORK" -Usable:$true -RiskScore $riskScore
            $desiredEligible = $true
            $desiredRtcSafe = ($qualityClass -in @("clean", "degraded"))
            if ([string]::IsNullOrWhiteSpace($desiredLogicalStatus)) {
                $desiredLogicalStatus = switch ($qualityClass) {
                    "degraded" { "work_degraded" }
                    "balanced" { "balanced_work" }
                    "risky" { "risky_work" }
                    default { "safe_work" }
                }
            }
            $desiredArchiveReason = ""
        }
        "broken" {
            $desiredWorkState = "BROKEN"
            $desiredProfileClass = "BROKEN"
            $qualityClass = "broken"
            $desiredSelectionTier = "broken"
            $desiredEligible = $false
            $desiredRtcSafe = $false
            $desiredUsabilityVerdict = "broken"
            $desiredLogicalStatus = "broken"
            if ([string]::IsNullOrWhiteSpace($desiredArchiveReason)) {
                $desiredArchiveReason = "failed_verify"
            }
        }
        "archive" {
            if ($usable) {
                $desiredWorkState = "WORK"
                $desiredProfileClass = "WORK"
                $desiredSelectionTier = Normalize-GxSelectionTier -SelectionTier $desiredSelectionTier -QualityClass $qualityClass -PrimaryStatus "WORK" -Usable:$true -RiskScore $riskScore
                $desiredEligible = $true
                $desiredRtcSafe = ($qualityClass -in @("clean", "degraded"))
                $desiredBucket = "work"
                if ([string]::IsNullOrWhiteSpace($desiredLogicalStatus)) {
                    $desiredLogicalStatus = switch ($qualityClass) {
                        "degraded" { "work_degraded" }
                        "balanced" { "balanced_work" }
                        "risky" { "risky_work" }
                        default { "safe_work" }
                    }
                }
                $desiredArchiveReason = ""
            } else {
                $desiredWorkState = "BROKEN"
                $desiredProfileClass = "BROKEN"
                $qualityClass = "broken"
                $desiredSelectionTier = "broken"
                $desiredEligible = $false
                $desiredRtcSafe = $false
                $desiredUsabilityVerdict = "broken"
                $desiredLogicalStatus = "broken"
                if ([string]::IsNullOrWhiteSpace($desiredArchiveReason)) {
                    $desiredArchiveReason = "failed_verify"
                }
            }
        }
        "lab" {
            $desiredWorkState = "LAB"
            $desiredProfileClass = "LAB"
            if ($qualityClass -notin @("balanced", "risky")) {
                $qualityClass = "risky"
            }
            $desiredSelectionTier = "lab"
            $desiredEligible = $false
            $desiredRtcSafe = $false
            $desiredUsabilityVerdict = "broken"
            $desiredLogicalStatus = "lab_only"
            $desiredArchiveReason = ""
        }
        "quarantine" {
            $desiredWorkState = "QUARANTINE"
            $desiredProfileClass = "QUARANTINE"
            $qualityClass = "quarantine"
            $desiredSelectionTier = "quarantine"
            $desiredEligible = $false
            $desiredRtcSafe = $false
            $desiredUsabilityVerdict = "broken"
            $desiredLogicalStatus = "quarantine"
            $desiredArchiveReason = ""
        }
        default {
            $desiredBucket = "archive"
            $desiredWorkState = "BROKEN"
            $desiredProfileClass = "BROKEN"
            $qualityClass = "broken"
            $desiredSelectionTier = "broken"
            $desiredEligible = $false
            $desiredRtcSafe = $false
            $desiredUsabilityVerdict = "broken"
            $desiredLogicalStatus = "broken"
            if ([string]::IsNullOrWhiteSpace($desiredArchiveReason)) {
                $desiredArchiveReason = "failed_verify"
            }
        }
    }

    $configForMove = [PSCustomObject]@{
        Name = $config.Name
        Path = $config.Path
        Priority = $config.Priority
        Tier = $currentBucket
        Source = $config.Source
        DuplicatePaths = @([string[]](Get-ObjectPropertyValue -InputObject $config -Name "DuplicatePaths" -Default @()))
        DuplicateCount = [int](Get-ObjectPropertyValue -InputObject $config -Name "DuplicateCount" -Default 0)
        ArgsFingerprint = [string](Get-ObjectPropertyValue -InputObject $config -Name "ArgsFingerprint" -Default "")
    }

    $bucketChanged = ($desiredBucket -ne $currentBucket)
    if ($PersistClassification -and ($bucketChanged -or ([string](Get-ObjectPropertyValue -InputObject $config -Name "Tier" -Default "") -ne $desiredBucket))) {
        $moveResult = Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $configForMove -Bucket $desiredBucket
        Set-GxObjectProperty -InputObject $config -Name "Path" -Value $moveResult.PrimaryPath
        Set-GxObjectProperty -InputObject $config -Name "Tier" -Value $desiredBucket
        Set-GxObjectProperty -InputObject $config -Name "DuplicatePaths" -Value @($moveResult.DuplicatePaths)
    }

    if ($bucketChanged) {
        $line = "CONSISTENCY FIX [{0}]: {1} -> {2} | {3}" -f $configName, $currentBucket, $desiredBucket, $desiredReason
        Write-Warn $line
        Add-LogLine -LogPath $LogPath -Text $line
        Write-PipelineTrace -LogPath $LogPath -Stage "strict-consistency" -Config $config -Decision "rebucketed" -Reason $desiredReason -Bucket $desiredBucket -UnsafeReasons $unsafeReasons
    }

    Set-GxObjectProperty -InputObject $Result -Name "Bucket" -Value $desiredBucket
    Set-GxObjectProperty -InputObject $Result -Name "IsWorking" -Value $usable
    Set-GxObjectProperty -InputObject $Result -Name "Usable" -Value $usable
    Set-GxObjectProperty -InputObject $Result -Name "WorkState" -Value $desiredWorkState
    Set-GxObjectProperty -InputObject $Result -Name "ProfileClass" -Value $desiredProfileClass
    Set-GxObjectProperty -InputObject $Result -Name "QualityClass" -Value $qualityClass
    Set-GxObjectProperty -InputObject $Result -Name "SelectionTier" -Value $desiredSelectionTier
    Set-GxObjectProperty -InputObject $Result -Name "SelectionEligible" -Value $desiredEligible
    Set-GxObjectProperty -InputObject $Result -Name "RtcSafe" -Value $desiredRtcSafe
    Set-GxObjectProperty -InputObject $Result -Name "UsabilityVerdict" -Value $desiredUsabilityVerdict
    Set-GxObjectProperty -InputObject $Result -Name "LogicalStatus" -Value $desiredLogicalStatus
    Set-GxObjectProperty -InputObject $Result -Name "PhysicalBucket" -Value $desiredBucket
    Set-GxObjectProperty -InputObject $Result -Name "ArchiveReason" -Value $desiredArchiveReason
    Set-GxObjectProperty -InputObject $Result -Name "Reason" -Value $desiredReason
    Set-GxObjectProperty -InputObject $Result -Name "UnsafeReasons" -Value @($unsafeReasons)
    Set-GxObjectProperty -InputObject $Result -Name "RiskFlags" -Value @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $classification -Name "risk_flags" -Default $unsafeReasons))
    Set-GxObjectProperty -InputObject $Result -Name "CriticalFailures" -Value @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $classification -Name "critical_failures" -Default @()))
    Set-GxObjectProperty -InputObject $Result -Name "DegradedReasons" -Value @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $classification -Name "degraded_reasons" -Default @()))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordUsable" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_usable" -Default $false))
    Set-GxObjectProperty -InputObject $Result -Name "YoutubeUsable" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "youtube_usable" -Default $false))
    Set-GxObjectProperty -InputObject $Result -Name "UniversalUsable" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "universal_usable" -Default $usable))
    Set-GxObjectProperty -InputObject $Result -Name "RecommendationClass" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "recommendation_class" -Default ""))
    Set-GxObjectProperty -InputObject $Result -Name "LeagueSafe" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "league_safe" -Default $false))
    Set-GxObjectProperty -InputObject $Result -Name "LeagueSafeScore" -Value ([int](Get-ObjectPropertyValue -InputObject $classification -Name "league_safe_score" -Default 0))
    Set-GxObjectProperty -InputObject $Result -Name "RtcRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "rtc_risk" -Default "low"))
    Set-GxObjectProperty -InputObject $Result -Name "GameRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "game_risk" -Default "low"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordAppStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_app_status" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordApiStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_api_status" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordGatewayStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_gateway_status" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordCdnStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_cdn_status" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordAppUsable" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_app_usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_usable" -Default $false))))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordGatewayUsable" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_gateway_usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_usable" -Default $false))))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceSafe" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_safe" -Default ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "rtc_safe" -Default $false))))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_status" -Default "not_tested"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceRouteStatus" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_route_status" -Default "not_tested"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceUserConfirmed" -Value ([bool](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_user_confirmed" -Default $false))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceFailureReason" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_failure_reason" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceCheckedAt" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_checked_at" -Default ""))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceCheckMethod" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_check_method" -Default "static_risk"))
    Set-GxObjectProperty -InputObject $Result -Name "DiscordVoiceRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_voice_risk" -Default ([string](Get-ObjectPropertyValue -InputObject $classification -Name "rtc_risk" -Default "unknown"))))
    Set-GxObjectProperty -InputObject $Result -Name "Discord5000MsRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "discord_5000ms_risk" -Default ([string](Get-ObjectPropertyValue -InputObject $classification -Name "rtc_risk" -Default "unknown"))))
    Set-GxObjectProperty -InputObject $Result -Name "GameFilterRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "gamefilter_risk" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "IpSetFilterRisk" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "ipset_filter_risk" -Default "unknown"))
    Set-GxObjectProperty -InputObject $Result -Name "VoiceRiskReasons" -Value @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $classification -Name "voice_risk_reasons" -Default @()))
    Set-GxObjectProperty -InputObject $Result -Name "VoiceRecommendedAction" -Value ([string](Get-ObjectPropertyValue -InputObject $classification -Name "voice_recommended_action" -Default ""))
    Set-GxObjectProperty -InputObject $Result -Name "LatencyMs" -Value ([int](Get-ObjectPropertyValue -InputObject $classification -Name "latency_ms" -Default 0))
    Set-GxObjectProperty -InputObject $Result -Name "GatewayLatencyMs" -Value ([int](Get-ObjectPropertyValue -InputObject $classification -Name "gateway_latency_ms" -Default 0))
    Set-GxObjectProperty -InputObject $Result -Name "CloudflareLatencyMs" -Value ([int](Get-ObjectPropertyValue -InputObject $classification -Name "cloudflare_latency_ms" -Default 0))
    Set-GxObjectProperty -InputObject $Result -Name "GoogleLatencyMs" -Value ([int](Get-ObjectPropertyValue -InputObject $classification -Name "google_latency_ms" -Default 0))

    return $Result
}

function Get-GxStrictSweepPlacementSummary {
    param([array]$Results)

    $all = @($Results)
    $workCount = @($all | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "Bucket" -Default "") -eq "work" }).Count
    return [PSCustomObject]@{
        work = $workCount
        archive = 0
        lab = 0
        quarantine = 0
        safe_work = $workCount
        work_degraded = 0
        balanced_work = 0
        risky_work = 0
        discord_only = 0
        youtube_only = 0
        broken = $all.Count - $workCount
    }
}

function Get-GxSortedUsableResults {
    param(
        [array]$Results,
        [object]$RecommendedResult = $null
    )

    $usableStatuses = @("safe_work", "work_degraded", "balanced_work", "risky_work", "discord_only", "youtube_only")
    return @(
        @($Results) |
        Where-Object {
            $status = Normalize-GxLogicalStatus -LogicalStatus ([string](Get-ObjectPropertyValue -InputObject $_ -Name "LogicalStatus" -Default "")) -Usable:([bool](Get-ObjectPropertyValue -InputObject $_ -Name "Usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $_ -Name "IsWorking" -Default $false))) ) -Bucket ([string](Get-ObjectPropertyValue -InputObject $_ -Name "Bucket" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "QualityClass" -Default "")) -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $_ -Name "ArchiveReason" -Default ""))
            $status -in $usableStatuses
        } |
        Sort-Object @{
            Expression = {
                $recommendedPath = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $RecommendedResult -Name "Config" -Default $null) -Name "Path" -Default "")
                $path = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "")
                if (-not [string]::IsNullOrWhiteSpace($recommendedPath) -and $path -eq $recommendedPath) { 0 } else { 1 }
            }
            Descending = $false
        }, @{
            Expression = {
                Get-SelectionTierPriority -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "SelectionTier" -Default "")) -WorkState ([string](Get-ObjectPropertyValue -InputObject $_ -Name "WorkState" -Default "")) -ProfileClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "ProfileClass" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "QualityClass" -Default ""))
            }
            Descending = $false
        }, @{
            Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "LatencyMs" -Default [int]::MaxValue) }
            Descending = $false
        }, @{
            Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "FinalRankScore" -Default 0) }
            Descending = $true
        }, @{
            Expression = { [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Name" -Default "") }
            Descending = $false
        }
    )
}

function Show-GxWorkingProfilesTable {
    param(
        [array]$Results,
        [object]$RecommendedResult = $null,
        [string]$Title = "������� �������"
    )

    $usableResults = @(Get-GxSortedUsableResults -Results $Results -RecommendedResult $RecommendedResult)
    if (@($usableResults).Count -eq 0) {
        Write-Warn "������� �������� ������ ���."
        return
    }

    Write-Info $Title
    $index = 0
    foreach ($result in $usableResults) {
        if (-not (Test-StrictResultShape -Result $result)) {
            Write-Warn ("��������� malformed result � ��������� ������: {0}" -f (Get-GxObjectShapeHint -InputObject $result))
            continue
        }
        $index++
        $meta = Get-SelectedResultStateMetadata -SelectedResult $result
        $label = Get-GxRecommendationLabel -Result $result -RecommendedResult $RecommendedResult
        $configName = [string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $result -Name "Config" -Default $null) -Name "Name" -Default "")
        $icmpText = [string](Get-ObjectPropertyValue -InputObject $result -Name "PingSummary" -Default "")
        if ([string]::IsNullOrWhiteSpace($icmpText)) { $icmpText = "?" }
        $gatewayLatency = [int](Get-ObjectPropertyValue -InputObject $result -Name "GatewayLatencyMs" -Default $meta.gateway_latency_ms)
        $cloudflareLatency = [int](Get-ObjectPropertyValue -InputObject $result -Name "CloudflareLatencyMs" -Default $meta.cloudflare_latency_ms)
        $googleLatency = [int](Get-ObjectPropertyValue -InputObject $result -Name "GoogleLatencyMs" -Default $meta.google_latency_ms)
        $rankScore = [int](Get-ObjectPropertyValue -InputObject $result -Name "FinalRankScore" -Default $meta.rank_score)
        $recommendationClass = [string](Get-ObjectPropertyValue -InputObject $result -Name "RecommendationClass" -Default $meta.recommendation_class)
        $leagueSafeText = if ([bool](Get-ObjectPropertyValue -InputObject $result -Name "LeagueSafe" -Default $meta.league_safe)) { "YES" } else { "NO/UNKNOWN" }
        $voiceRiskText = [string](Get-ObjectPropertyValue -InputObject $result -Name "DiscordVoiceRisk" -Default $meta.discord_voice_risk)
        $risk5000Text = [string](Get-ObjectPropertyValue -InputObject $result -Name "Discord5000MsRisk" -Default $meta.discord_5000ms_risk)
        Write-LogPanelLine -Text ("{0}. {1}" -f $index, $configName) -Color $(if ($label -eq "BEST") { "Green" } else { "Gray" })
        Write-LogPanelLine -Text ("   class={0} | status={1} | bucket={2} | discord_app={3} | youtube={4} | voice={5} | 5000ms={6} | league={7} | ping={8} | gateway={9}�� | cloudflare={10}�� | google={11}�� | game={12} | rank={13}% | {14}" -f $recommendationClass, $meta.logical_status, $meta.physical_bucket, (Get-GxResultCapabilityDisplay -Capability ([bool]$meta.discord_app_usable)), (Get-GxResultCapabilityDisplay -Capability ([bool]$meta.youtube_usable)), $voiceRiskText, $risk5000Text, $leagueSafeText, $icmpText, $gatewayLatency, $cloudflareLatency, $googleLatency, $meta.game_risk, $rankScore, $label) -Color "DarkGray"
    }
}

function Get-GxObjectShapeHint {
    param([object]$InputObject)

    if ($null -eq $InputObject) {
        return "<null>"
    }

    $propertyNames = @($InputObject.PSObject.Properties | ForEach-Object { $_.Name })
    return ("type={0}; props={1}" -f $InputObject.GetType().FullName, ($propertyNames -join ","))
}

function Get-GxObjectArrayProperty {
    param(
        [object]$InputObject,
        [string]$Name
    )

    $value = Get-ObjectPropertyValue -InputObject $InputObject -Name $Name -Default $null
    if ($null -eq $value) {
        return @()
    }

    return @($value)
}

function Assert-ConfigCandidateShape {
    param(
        [string]$Stage,
        [array]$Candidates,
        [string]$LogPath = ""
    )

    $seen = @{}
    $index = 0
    foreach ($candidate in @($Candidates)) {
        $index++
        $name = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "Name" -Default "")
        $path = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "Path" -Default "")
        if ($null -eq $candidate -or [string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($path)) {
            $diagnostic = "Invariant failed [$Stage]: malformed candidate #$index; $(Get-GxObjectShapeHint -InputObject $candidate)"
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }

        $fingerprint = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "ArgsFingerprint" -Default "")
        $canonicalId = if ([string]::IsNullOrWhiteSpace($fingerprint)) { $path.ToLowerInvariant() } else { $fingerprint.ToLowerInvariant() }
        if ($seen.ContainsKey($canonicalId)) {
            $diagnostic = "Invariant failed [$Stage]: duplicate canonical id for '$name' and '$($seen[$canonicalId])'."
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }
        $seen[$canonicalId] = $name
    }
}

function Test-StrictResultShape {
    param([object]$Result)

    if ($null -eq $Result) {
        return $false
    }
    $config = Get-ObjectPropertyValue -InputObject $Result -Name "Config" -Default $null
    if ($null -eq $config) {
        return $false
    }
    $name = [string](Get-ObjectPropertyValue -InputObject $config -Name "Name" -Default "")
    $path = [string](Get-ObjectPropertyValue -InputObject $config -Name "Path" -Default "")
    return (-not [string]::IsNullOrWhiteSpace($name) -and -not [string]::IsNullOrWhiteSpace($path))
}

function Assert-StrictResultShape {
    param(
        [string]$Stage,
        [array]$Results,
        [string]$LogPath = ""
    )

    $index = 0
    foreach ($result in @($Results)) {
        $index++
        if (Test-StrictResultShape -Result $result) {
            continue
        }

        $diagnostic = "Invariant failed [$Stage]: malformed result #$index; $(Get-GxObjectShapeHint -InputObject $result)"
        Add-LogLine -LogPath $LogPath -Text $diagnostic
        try {
            Add-LogLine -LogPath $LogPath -Text ($result | ConvertTo-Json -Depth 6 -Compress)
        } catch {
        }
        throw $diagnostic
    }
}

function Assert-SweepSummaryInvariants {
    param(
        [string]$Stage,
        [object]$Summary,
        [string]$LogPath = ""
    )

    if ($null -eq $Summary) {
        $diagnostic = "Invariant failed [$Stage]: summary is null."
        Add-LogLine -LogPath $LogPath -Text $diagnostic
        throw $diagnostic
    }

    $working = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults")
    $archived = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults")
    $lab = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults")
    $quarantined = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    $allResults = @($working) + @($archived) + @($lab) + @($quarantined)
    Assert-StrictResultShape -Stage $Stage -Results $allResults -LogPath $LogPath

    $candidateUniqueCount = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateUniqueCount" -Default @($allResults).Count)
    if (@($allResults).Count -ne $candidateUniqueCount) {
        $diagnostic = "Invariant failed [$Stage]: bucket totals $(@($allResults).Count) != candidate_unique_count $candidateUniqueCount."
        Add-LogLine -LogPath $LogPath -Text $diagnostic
        throw $diagnostic
    }

    $recommended = Get-ObjectPropertyValue -InputObject $Summary -Name "RecommendedResult" -Default $null
    if ($recommended -and -not (Test-StrictResultShape -Result $recommended)) {
        $diagnostic = "Invariant failed [$Stage]: recommended result has no Config/Name/Path; $(Get-GxObjectShapeHint -InputObject $recommended)"
        Add-LogLine -LogPath $LogPath -Text $diagnostic
        throw $diagnostic
    }

    foreach ($result in @($working)) {
        $usable = [bool](Get-ObjectPropertyValue -InputObject $result -Name "Usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $result -Name "IsWorking" -Default $false)))
        $bucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
        if ((-not $usable) -or ($bucket -ne "work")) {
            $diagnostic = "Invariant failed [$Stage]: non-usable or non-work bucket leaked into WorkingResults."
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }
    }

    foreach ($result in @($archived)) {
        $bucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
        if ($bucket -notin @("archive", "broken")) {
            $diagnostic = "Invariant failed [$Stage]: non-broken bucket leaked into ArchivedResults."
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }
    }

    foreach ($result in @($lab)) {
        $bucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
        if ($bucket -ne "lab") {
            $diagnostic = "Invariant failed [$Stage]: non-lab bucket leaked into LabResults."
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }
    }

    foreach ($result in @($quarantined)) {
        $bucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
        if ($bucket -ne "quarantine") {
            $diagnostic = "Invariant failed [$Stage]: non-quarantine bucket leaked into QuarantinedResults."
            Add-LogLine -LogPath $LogPath -Text $diagnostic
            throw $diagnostic
        }
    }
}

function Write-PipelineTrace {
    param(
        [string]$LogPath,
        [string]$Stage,
        [object]$Config,
        [string]$Decision,
        [string]$Reason = "",
        [string]$Bucket = "",
        [string[]]$UnsafeReasons = @()
    )

    $name = [string](Get-ObjectPropertyValue -InputObject $Config -Name "Name" -Default "<unknown>")
    $path = [string](Get-ObjectPropertyValue -InputObject $Config -Name "Path" -Default "")
    $fingerprint = [string](Get-ObjectPropertyValue -InputObject $Config -Name "ArgsFingerprint" -Default "")
    $duplicateCount = [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0)
    $unsafeText = if (@($UnsafeReasons).Count -gt 0) { ($UnsafeReasons -join "; ") } else { "" }
    Add-LogLine -LogPath $LogPath -Text ("PIPELINE TRACE [{0}] name='{1}' bucket='{2}' decision='{3}' reason='{4}' unsafe='{5}' dup={6} fp='{7}' path='{8}'" -f $Stage, $name, $Bucket, $Decision, $Reason, $unsafeText, $duplicateCount, $fingerprint, $path)
}

function Write-RebuildInventoryTrace {
    param(
        [string]$LogPath,
        [object]$Inventory
    )

    Add-LogLine -LogPath $LogPath -Text ("PIPELINE TRACE [inventory-summary] raw={0}; unique={1}; duplicates={2}" -f [int](Get-ObjectPropertyValue -InputObject $Inventory -Name "RawCount" -Default 0), [int](Get-ObjectPropertyValue -InputObject $Inventory -Name "UniqueCount" -Default 0), [int](Get-ObjectPropertyValue -InputObject $Inventory -Name "DuplicateProfiles" -Default 0))
    foreach ($candidate in @(Get-GxObjectArrayProperty -InputObject $Inventory -Name "Candidates")) {
        $unsafeReasons = @(Get-UnsafeProfileReasons -ConfigPath ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Path" -Default "")) -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "WinwsArguments" -Default "")) -ConfigName ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Name" -Default "")))
        Write-PipelineTrace -LogPath $LogPath -Stage "inventory" -Config $candidate -Decision "discovered+deduped" -Reason ("tier={0}; source={1}" -f [string](Get-ObjectPropertyValue -InputObject $candidate -Name "Tier" -Default ""), [string](Get-ObjectPropertyValue -InputObject $candidate -Name "Source" -Default "")) -Bucket ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Tier" -Default "")) -UnsafeReasons $unsafeReasons
    }
}

function Get-RuntimeBootstrapStatePath {
    param([string]$StatePath)

    if ([string]::IsNullOrWhiteSpace($StatePath)) {
        return ""
    }

    return (Join-Path $StatePath "runtime-bootstrap.json")
}

function Get-GxMachineIdentity {
    try {
        $machineGuid = [string](Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name 'MachineGuid' -ErrorAction Stop)
        if (-not [string]::IsNullOrWhiteSpace($machineGuid)) {
            return $machineGuid
        }
    } catch {
    }
    return [string]$env:COMPUTERNAME
}

function Get-NetworkProviderHint {
    $fallback = [PSCustomObject]@{
        provider_hint = 'unknown'
        interface_alias = ''
        gateway = ''
        dns_servers = @()
    }

    try {
        $configuration = Get-NetIPConfiguration -ErrorAction Stop | Where-Object {
            $_.NetAdapter.Status -eq 'Up' -and $_.IPv4DefaultGateway
        } | Sort-Object InterfaceAlias | Select-Object -First 1
        if (-not $configuration) { return $fallback }

        $description = [string]$configuration.NetAdapter.InterfaceDescription
        $alias = [string]$configuration.InterfaceAlias
        return [PSCustomObject]@{
            provider_hint = $(if ([string]::IsNullOrWhiteSpace($description)) { $alias } else { $description })
            interface_alias = $alias
            gateway = [string]$configuration.IPv4DefaultGateway.NextHop
            dns_servers = @($configuration.DNSServer.ServerAddresses)
        }
    } catch {
        return $fallback
    }
}

function Test-LocalRuntimeBootstrap {
    param(
        [string]$StatePath,
        [string]$BundlePath
    )

    $bootstrapPath = Get-RuntimeBootstrapStatePath -StatePath $StatePath
    if ([string]::IsNullOrWhiteSpace($bootstrapPath) -or -not (Test-Path -LiteralPath $bootstrapPath)) {
        return $false
    }

    $state = Read-JsonFile -Path $bootstrapPath
    if (-not $state) {
        return $false
    }

    $computerName = [string](Get-ObjectPropertyValue -InputObject $state -Name "computer_name" -Default "")
    $machineIdentity = [string](Get-ObjectPropertyValue -InputObject $state -Name "machine_id" -Default "")
    $bundlePathSaved = [string](Get-ObjectPropertyValue -InputObject $state -Name "bundle_path" -Default "")
    $bootstrapComplete = [bool](Get-ObjectPropertyValue -InputObject $state -Name "bootstrap_complete" -Default $false)
    if (-not $bootstrapComplete) {
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($computerName) -and $computerName -ne $env:COMPUTERNAME) {
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($machineIdentity) -and $machineIdentity -ne (Get-GxMachineIdentity)) {
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($BundlePath) -and -not [string]::IsNullOrWhiteSpace($bundlePathSaved)) {
        if ($bundlePathSaved.TrimEnd('\') -ne $BundlePath.TrimEnd('\')) {
            return $false
        }
    }

    return $true
}

function Save-LocalRuntimeBootstrap {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [string]$NetworkFingerprint,
        [string]$LastMode
    )

    $bootstrapPath = Get-RuntimeBootstrapStatePath -StatePath $StatePath
    if ([string]::IsNullOrWhiteSpace($bootstrapPath)) {
        return
    }

    Write-JsonFile -Path $bootstrapPath -Payload ([PSCustomObject]@{
        bootstrap_complete = $true
        saved_at = (Get-Date).ToString("s")
        computer_name = [string]$env:COMPUTERNAME
        machine_id = Get-GxMachineIdentity
        user_name = [string]$env:USERNAME
        bundle_path = $BundlePath
        network_fingerprint = $NetworkFingerprint
        last_mode = $LastMode
        state_version = 2
    })
}

function Initialize-GxPortableRuntimeState {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [string]$BackupsPath
    )

    $bootstrapPath = Get-RuntimeBootstrapStatePath -StatePath $StatePath
    if ([string]::IsNullOrWhiteSpace($bootstrapPath) -or -not (Test-Path -LiteralPath $bootstrapPath)) {
        return [PSCustomObject]@{ Imported = $false; NeedsUpgrade = $false; BackupPath = ""; MovedCount = 0 }
    }

    $bootstrap = Read-JsonFile -Path $bootstrapPath
    if (Test-LocalRuntimeBootstrap -StatePath $StatePath -BundlePath $BundlePath) {
        $version = [int](Get-ObjectPropertyValue -InputObject $bootstrap -Name "state_version" -Default 1)
        return [PSCustomObject]@{ Imported = $false; NeedsUpgrade = ($version -lt 2); BackupPath = ""; MovedCount = 0 }
    }

    $backupPath = Join-Path $BackupsPath ("imported-state-{0}" -f (Get-Date -Format "yyyyMMdd-HHmmss"))
    [void](New-Item -ItemType Directory -Path $backupPath -Force)
    $stateFiles = @(
        'discord-probe.json', 'discord-voice-state.json', 'events.json', 'gui-status.json',
        'last-blockcheck-summary.json', 'last-health.json', 'lists-state.json', 'list-update-state.json',
        'monitor-state.json', 'move-apply-manifest.json', 'move-plan.json', 'profiles-by-network.json',
        'quick-seed-results.json', 'runtime-bootstrap.json', 'runtime-status.json', 'selected-config.json',
        'verification-run.json', 'verified-configs.json'
    )
    $moved = 0
    foreach ($fileName in $stateFiles) {
        $sourcePath = Join-Path $StatePath $fileName
        if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
            continue
        }
        Move-Item -LiteralPath $sourcePath -Destination (Join-Path $backupPath $fileName) -Force -ErrorAction Stop
        $moved++
    }

    return [PSCustomObject]@{ Imported = $true; NeedsUpgrade = $false; BackupPath = $backupPath; MovedCount = $moved }
}

function Reset-LocalRuntimeState {
    param([string]$StatePath)

    $removedFiles = @()
    $failedFiles = @()

    if ([string]::IsNullOrWhiteSpace($StatePath) -or -not (Test-Path -LiteralPath $StatePath)) {
        return [PSCustomObject]@{
            RemovedCount = 0
            RemovedFiles = @()
            FailedCount = 0
            FailedFiles = @()
        }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $StatePath -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
        try {
            Remove-Item -LiteralPath $file.FullName -Force -ErrorAction Stop
            $removedFiles += $file.Name
        } catch {
            $failedFiles += $file.Name
        }
    }

    return [PSCustomObject]@{
        RemovedCount = @($removedFiles).Count
        RemovedFiles = @($removedFiles)
        FailedCount = @($failedFiles).Count
        FailedFiles = @($failedFiles)
    }
}

function Clear-DirectoryContentsSafe {
    param([string]$DirectoryPath)

    $removedItems = @()
    $failedItems = @()

    if ([string]::IsNullOrWhiteSpace($DirectoryPath) -or -not (Test-Path -LiteralPath $DirectoryPath)) {
        return [PSCustomObject]@{
            RemovedCount = 0
            RemovedItems = @()
            FailedCount = 0
            FailedItems = @()
        }
    }

    foreach ($item in @(Get-ChildItem -LiteralPath $DirectoryPath -Force -ErrorAction SilentlyContinue)) {
        try {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction Stop
            $removedItems += $item.Name
        } catch {
            $failedItems += $item.Name
        }
    }

    return [PSCustomObject]@{
        RemovedCount = @($removedItems).Count
        RemovedItems = @($removedItems)
        FailedCount = @($failedItems).Count
        FailedItems = @($failedItems)
    }
}

function Get-NormalizedConfigBaseName {
    param([string]$BaseName)

    if ([string]::IsNullOrWhiteSpace($BaseName)) {
        return ""
    }

    return ($BaseName -replace '(?:__\d+|_\d+)$', '')
}

function Get-ConfigIdentitySignature {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    try {
        $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $ConfigPath -BundlePath $BundlePath
        if ($argsInfo -and -not [string]::IsNullOrWhiteSpace([string]$argsInfo.Fingerprint)) {
            return ("args::{0}" -f [string]$argsInfo.Fingerprint)
        }
    } catch {
    }    try {
        $stream = [System.IO.File]::Open($ConfigPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try {
            $sha256 = [System.Security.Cryptography.SHA256]::Create()
            try {
                $hashBytes = $sha256.ComputeHash($stream)
                $hash = ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
                if (-not [string]::IsNullOrWhiteSpace($hash)) {
                    return ("hash::{0}" -f $hash)
                }
            } finally {
                $sha256.Dispose()
            }
        } finally {
            $stream.Dispose()
        }
    } catch {
    }
    return ""
}

function Remove-ObviousDuplicateConfigs {
    param(
        [string]$BundlePath,
        [string]$DirectoryPath
    )

    $removedFiles = New-Object System.Collections.Generic.List[string]
    if ([string]::IsNullOrWhiteSpace($DirectoryPath) -or -not (Test-Path -LiteralPath $DirectoryPath)) {
        return [PSCustomObject]@{
            RemovedCount = 0
            RemovedFiles = @()
        }
    }

    $files = @(Get-ChildItem -LiteralPath $DirectoryPath -File -Filter "*.bat" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ine "service.bat" } |
        Sort-Object @{ Expression = { Get-NormalizedConfigBaseName -BaseName $_.BaseName } }, @{ Expression = { [bool]($_.BaseName -match '(?:__\d+|_\d+)$') } }, Name)

    $canonicalByName = @{}
    foreach ($file in $files) {
        $normalizedBase = Get-NormalizedConfigBaseName -BaseName $file.BaseName
        if ([string]::IsNullOrWhiteSpace($normalizedBase)) {
            continue
        }

        $isSuffixDuplicate = ($file.BaseName -match '(?:__\d+|_\d+)$')
        $signature = Get-ConfigIdentitySignature -ConfigPath $file.FullName -BundlePath $BundlePath
        $key = $normalizedBase.ToLowerInvariant()

        if (-not $canonicalByName.ContainsKey($key)) {
            $canonicalByName[$key] = [PSCustomObject]@{
                Path = $file.FullName
                Name = $file.Name
                Signature = $signature
            }
            continue
        }

        if (-not $isSuffixDuplicate) {
            continue
        }

        $canonical = $canonicalByName[$key]
        if ([string]::IsNullOrWhiteSpace($canonical.Signature) -or [string]::IsNullOrWhiteSpace($signature)) {
            continue
        }

        if ($canonical.Signature -ne $signature) {
            continue
        }

        try {
            Remove-Item -LiteralPath $file.FullName -Force -ErrorAction Stop
            [void]$removedFiles.Add($file.Name)
        } catch {
        }
    }

    return [PSCustomObject]@{
        RemovedCount = $removedFiles.Count
        RemovedFiles = @($removedFiles)
    }
}

function Get-HealthLatencyAverage {
    param([object]$HealthReport)

    if ($null -eq $HealthReport) {
        return 0
    }

    $sum = 0
    $count = 0
    foreach ($targetName in @("Discord TLS Transport", "Discord App", "Discord Gateway", "Cloudflare 1.1.1.1", "Google 204")) {
        $target = @([object[]](Get-ObjectPropertyValue -InputObject $HealthReport -Name "targets" -Default @()) | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "name" -Default "") -eq $targetName } | Select-Object -First 1)
        if ($target.Count -eq 0) {
            continue
        }
        $latency = [int](Get-ObjectPropertyValue -InputObject $target[0] -Name "latency_ms" -Default 0)
        if ($latency -gt 0) {
            $sum += $latency
            $count++
        }
    }

    if ($count -le 0) {
        return 0
    }

    return [int][Math]::Round($sum / [double]$count)
}

function Read-ProfilesByNetworkMap {
    param([string]$StatePath)

    $path = Join-Path $StatePath "profiles-by-network.json"
    $current = Read-JsonFile -Path $path
    $map = @{}
    if ($current) {
        foreach ($prop in $current.PSObject.Properties) {
            $map[$prop.Name] = $prop.Value
        }
    }
    return $map
}

function Write-ProfilesByNetworkMap {
    param(
        [string]$StatePath,
        [hashtable]$Map
    )

    Write-JsonFile -Path (Join-Path $StatePath "profiles-by-network.json") -Payload ([PSCustomObject]$Map)
}

function Get-NetworkEntryMap {
    param(
        [hashtable]$ProfilesMap,
        [string]$NetworkFingerprint
    )

    $entry = [ordered]@{}
    if ($ProfilesMap.ContainsKey($NetworkFingerprint)) {
        foreach ($prop in $ProfilesMap[$NetworkFingerprint].PSObject.Properties) {
            $entry[$prop.Name] = $prop.Value
        }
    }
    return $entry
}

function New-SafePoolEntryFromHistoryState {
    param(
        [object]$State,
        [string]$NetworkFingerprint
    )

    if ($null -eq $State) {
        return $null
    }

    $configPath = [string](Get-ObjectPropertyValue -InputObject $State -Name "config_path" -Default "")
    if ([string]::IsNullOrWhiteSpace($configPath) -or -not (Test-Path -LiteralPath $configPath)) {
        return $null
    }

    $savedUsable = [bool](Get-ObjectPropertyValue -InputObject $State -Name "usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $State -Name "works" -Default $true)))
    $profileClass = Normalize-GxPrimaryStatus -Status ([string](Get-ObjectPropertyValue -InputObject $State -Name "profile_class" -Default "")) -Usable:$savedUsable
    $selectionEligible = [bool](Get-ObjectPropertyValue -InputObject $State -Name "selection_eligible" -Default $true)
    if (-not $selectionEligible -or ($profileClass -and -not (Test-ProfileClassSelectable -ProfileClass $profileClass))) {
        return $null
    }

    $savedAt = [string](Get-ObjectPropertyValue -InputObject $State -Name "saved_at" -Default ((Get-Date).ToString("s")))
    $rtcSafe = [bool](Get-ObjectPropertyValue -InputObject $State -Name "rtc_safe" -Default $true)
    $confidenceScore = [int](Get-ObjectPropertyValue -InputObject $State -Name "confidence_score" -Default (Get-ObjectPropertyValue -InputObject $State -Name "score" -Default 0))
    $voiceSafeScore = if ($rtcSafe) { 100 } else { 0 }
    $networkMetadata = Get-NetworkProviderHint
    $workState = Normalize-GxPrimaryStatus -Status ([string](Get-ObjectPropertyValue -InputObject $State -Name "work_state" -Default $profileClass)) -Usable:$savedUsable
    $qualityClass = Normalize-GxQualityClass -QualityClass ([string](Get-ObjectPropertyValue -InputObject $State -Name "quality_class" -Default "")) -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $State -Name "selection_tier" -Default "")) -PrimaryStatus $workState -Usable:$savedUsable
    $selectionTier = Normalize-GxSelectionTier -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $State -Name "selection_tier" -Default "")) -QualityClass $qualityClass -PrimaryStatus $workState -Usable:$savedUsable

    return [PSCustomObject]@{
        config_name = [string](Get-ObjectPropertyValue -InputObject $State -Name "config_name" -Default ([IO.Path]::GetFileNameWithoutExtension($configPath)))
        config_path = $configPath
        args_fingerprint = ""
        provider = $networkMetadata.provider_hint
        network_fingerprint = $NetworkFingerprint
        profile_class = if ([string]::IsNullOrWhiteSpace($profileClass)) { "WORK" } else { $profileClass }
        work_state = $workState
        quality_class = $qualityClass
        usability_verdict = [string](Get-ObjectPropertyValue -InputObject $State -Name "usability_verdict" -Default "usable")
        confidence_level = [string](Get-ObjectPropertyValue -InputObject $State -Name "confidence_level" -Default (Get-UsabilityConfidenceLevel -Score $confidenceScore))
        selection_tier = $selectionTier
        selection_eligible = $selectionEligible
        rtc_safe = $rtcSafe
        unsafe_reasons = @(Normalize-GxStringArray -Items (Get-ObjectPropertyValue -InputObject $State -Name "unsafe_reasons" -Default @()))
        confidence_score = $confidenceScore
        voice_safe_score = $voiceSafeScore
        avg_latency_ms = 0
        success_count = 1
        failure_count = 0
        consecutive_failures = 0
        last_verified_at = $savedAt
        last_success = $savedAt
        last_failure = ""
        last_known_good = $savedAt
        cooldown_until = ""
        stability_score = (Get-SafePoolStabilityScore -ConfidenceScore $confidenceScore -VoiceSafeScore $voiceSafeScore -SuccessCount 1 -FailureCount 0 -ConsecutiveFailures 0)
    }
}

function Get-SafePoolEntries {
    param(
        [string]$StatePath,
        [string]$NetworkFingerprint
    )

    if ([string]::IsNullOrWhiteSpace($NetworkFingerprint)) {
        return @()
    }

    $profilesMap = Read-ProfilesByNetworkMap -StatePath $StatePath
    if (-not $profilesMap.ContainsKey($NetworkFingerprint)) {
        return @()
    }

    $entryMap = Get-NetworkEntryMap -ProfilesMap $profilesMap -NetworkFingerprint $NetworkFingerprint
    $safePool = @([object[]]$entryMap["safe_pool"])
    if (@($safePool).Count -gt 0) {
        return $safePool
    }

    $seed = New-SafePoolEntryFromHistoryState -State $entryMap["universal"] -NetworkFingerprint $NetworkFingerprint
    if ($seed) {
        $entryMap["safe_pool"] = @($seed)
        $profilesMap[$NetworkFingerprint] = [PSCustomObject]$entryMap
        Write-ProfilesByNetworkMap -StatePath $StatePath -Map $profilesMap
        return @($seed)
    }

    return @()
}

function Get-SafePoolStabilityScore {
    param(
        [int]$ConfidenceScore,
        [int]$VoiceSafeScore,
        [int]$SuccessCount,
        [int]$FailureCount,
        [int]$ConsecutiveFailures
    )

    $score = $ConfidenceScore
    $score += [Math]::Min(18, $SuccessCount * 3)
    $score += [Math]::Min(10, [int][Math]::Round($VoiceSafeScore / 10.0))
    $score -= [Math]::Min(20, $FailureCount * 4)
    $score -= [Math]::Min(25, $ConsecutiveFailures * 8)
    return [Math]::Max(1, [Math]::Min(100, $score))
}

function Update-SafePoolFromSummary {
    param(
        [string]$StatePath,
        [object]$Summary,
        [string]$NetworkFingerprint
    )

    if ([string]::IsNullOrWhiteSpace($StatePath) -or [string]::IsNullOrWhiteSpace($NetworkFingerprint) -or $null -eq $Summary) {
        return
    }
    Assert-SweepSummaryInvariants -Stage "safe-pool-update" -Summary $Summary -LogPath ""

    $profilesMap = Read-ProfilesByNetworkMap -StatePath $StatePath
    $entryMap = Get-NetworkEntryMap -ProfilesMap $profilesMap -NetworkFingerprint $NetworkFingerprint
    $existingPool = @([object[]]$entryMap["safe_pool"])
    $index = @{}
    foreach ($item in @($existingPool)) {
        $key = [string](Get-ObjectPropertyValue -InputObject $item -Name "args_fingerprint" -Default "")
        if ([string]::IsNullOrWhiteSpace($key)) {
            $key = [string](Get-ObjectPropertyValue -InputObject $item -Name "config_path" -Default "")
        }
        if (-not [string]::IsNullOrWhiteSpace($key)) {
            $index[$key.ToLowerInvariant()] = $item
        }
    }

    $networkMetadata = Get-NetworkProviderHint
    $now = (Get-Date).ToString("s")
    $updatedPool = New-Object System.Collections.Generic.List[object]

    $poolSourceResults = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults")
    foreach ($result in @($poolSourceResults)) {
        $meta = Get-SelectedResultStateMetadata -SelectedResult $result
        if (-not $meta.selection_eligible -or -not (Test-ProfileClassSelectable -ProfileClass $meta.profile_class) -or -not [bool](Get-ObjectPropertyValue -InputObject $result -Name "IsWorking" -Default $false)) {
            continue
        }

        $argsFingerprint = [string](Get-ObjectPropertyValue -InputObject $result.Config -Name "ArgsFingerprint" -Default "")
        $lookupKey = if ([string]::IsNullOrWhiteSpace($argsFingerprint)) { [string]$result.Config.Path } else { $argsFingerprint }
        $existing = if ($index.ContainsKey($lookupKey.ToLowerInvariant())) { $index[$lookupKey.ToLowerInvariant()] } else { $null }
        $successCount = [int](Get-ObjectPropertyValue -InputObject $existing -Name "success_count" -Default 0) + 1
        $failureCount = [int](Get-ObjectPropertyValue -InputObject $existing -Name "failure_count" -Default 0)
        $latencyNow = Get-HealthLatencyAverage -HealthReport $result.HealthReport
        $existingLatency = [int](Get-ObjectPropertyValue -InputObject $existing -Name "avg_latency_ms" -Default 0)
        $avgLatency = if ($existingLatency -gt 0 -and $latencyNow -gt 0) { [int][Math]::Round(($existingLatency + $latencyNow) / 2.0) } else { [Math]::Max($existingLatency, $latencyNow) }
        $voiceSafeScore = [int](Get-ObjectPropertyValue -InputObject $result -Name "VoiceSafeScore" -Default 0)
        $confidenceScore = [int](Get-ObjectPropertyValue -InputObject $result -Name "Score" -Default 0)

        [void]$updatedPool.Add([PSCustomObject]@{
            config_name = $result.Config.Name
            config_path = $result.Config.Path
            args_fingerprint = $argsFingerprint
            provider = $networkMetadata.provider_hint
            network_fingerprint = $NetworkFingerprint
            profile_class = $meta.profile_class
            work_state = [string](Get-ObjectPropertyValue -InputObject $result -Name "WorkState" -Default $meta.work_state)
            quality_class = [string](Get-ObjectPropertyValue -InputObject $result -Name "QualityClass" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "quality_class" -Default "clean"))
            usability_verdict = [string](Get-ObjectPropertyValue -InputObject $result -Name "UsabilityVerdict" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "usability_verdict" -Default "usable"))
            confidence_level = [string](Get-ObjectPropertyValue -InputObject $result -Name "ConfidenceLevel" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "confidence_level" -Default "medium"))
            selection_tier = $meta.selection_tier
            selection_eligible = $meta.selection_eligible
            rtc_safe = $meta.rtc_safe
            unsafe_reasons = @(Normalize-GxStringArray -Items $meta.unsafe_reasons)
            risk_flags = @(Normalize-GxStringArray -Items $meta.risk_flags)
            risk_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "RiskScore" -Default 0)
            confidence_score = $confidenceScore
            final_rank_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "FinalRankScore" -Default $confidenceScore)
            voice_safe_score = $voiceSafeScore
            discord_usability_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "DiscordUsabilityScore" -Default 0)
            rtc_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "RtcScore" -Default $voiceSafeScore)
            youtube_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "YoutubeScore" -Default 0)
            latency_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "LatencyScore" -Default 0)
            avg_latency_ms = $avgLatency
            success_count = $successCount
            failure_count = $failureCount
            consecutive_failures = 0
            last_verified_at = $now
            last_success = $now
            last_failure = [string](Get-ObjectPropertyValue -InputObject $existing -Name "last_failure" -Default "")
            last_known_good = $now
            cooldown_until = ""
            stability_score = (Get-SafePoolStabilityScore -ConfidenceScore $confidenceScore -VoiceSafeScore $voiceSafeScore -SuccessCount $successCount -FailureCount $failureCount -ConsecutiveFailures 0)
        })
    }

    foreach ($item in @($existingPool)) {
        $keys = @(Get-GxSafePoolIdentityKeys -Entry $item)
        if (@($keys).Count -eq 0) {
            continue
        }
        if (@($updatedPool | Where-Object {
            $candidateKeys = @(Get-GxSafePoolIdentityKeys -Entry $_)
            @($candidateKeys | Where-Object { $keys -contains $_ }).Count -gt 0
        }).Count -gt 0) {
            continue
        }

        $path = [string](Get-ObjectPropertyValue -InputObject $item -Name "config_path" -Default "")
        $class = [string](Get-ObjectPropertyValue -InputObject $item -Name "profile_class" -Default "")
        $eligible = [bool](Get-ObjectPropertyValue -InputObject $item -Name "selection_eligible" -Default $false)
        if ((Test-ProfileClassSelectable -ProfileClass $class) -and $eligible -and -not [string]::IsNullOrWhiteSpace($path) -and (Test-Path -LiteralPath $path)) {
            [void]$updatedPool.Add($item)
        }
    }

    $entryMap["safe_pool"] = @(Deduplicate-GxSafePoolEntries -Entries @($updatedPool | Sort-Object @{ Expression = { Get-SelectionTierPriority -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "selection_tier" -Default "")) -WorkState ([string](Get-ObjectPropertyValue -InputObject $_ -Name "work_state" -Default "")) -ProfileClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "profile_class" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "quality_class" -Default "")) }; Descending = $false }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "final_rank_score" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "stability_score" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "avg_latency_ms" -Default [int]::MaxValue) }; Descending = $false }, @{ Expression = { [string](Get-ObjectPropertyValue -InputObject $_ -Name "config_name" -Default "") }; Descending = $false }))
    $profilesMap[$NetworkFingerprint] = [PSCustomObject]$entryMap
    Write-ProfilesByNetworkMap -StatePath $StatePath -Map $profilesMap
}

function Get-GxSafePoolIdentityKeys {
    param([object]$Entry)

    $keys = New-Object System.Collections.Generic.List[string]
    $argsFingerprint = [string](Get-ObjectPropertyValue -InputObject $Entry -Name "args_fingerprint" -Default "")
    $configPath = [string](Get-ObjectPropertyValue -InputObject $Entry -Name "config_path" -Default "")
    if (-not [string]::IsNullOrWhiteSpace($argsFingerprint)) {
        [void]$keys.Add($argsFingerprint.ToLowerInvariant())
    }
    if (-not [string]::IsNullOrWhiteSpace($configPath)) {
        [void]$keys.Add($configPath.ToLowerInvariant())
    }
    return @(Normalize-GxStringArray -Items $keys)
}

function Deduplicate-GxSafePoolEntries {
    param([array]$Entries)

    $seen = @{}
    $deduped = New-Object System.Collections.Generic.List[object]
    foreach ($entry in @($Entries)) {
        $keys = @(Get-GxSafePoolIdentityKeys -Entry $entry)
        $alreadySeen = $false
        foreach ($key in @($keys)) {
            if ($seen.ContainsKey($key)) {
                $alreadySeen = $true
                break
            }
        }
        if ($alreadySeen) {
            continue
        }
        foreach ($key in @($keys)) {
            $seen[$key] = $true
        }
        [void]$deduped.Add($entry)
    }
    return @($deduped.ToArray())
}

function Sync-SelectionStateFromSummary {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [string]$NetworkFingerprint,
        [object]$Summary,
        [string]$LogPath = ""
    )

    if ([string]::IsNullOrWhiteSpace($StatePath) -or [string]::IsNullOrWhiteSpace($BundlePath) -or [string]::IsNullOrWhiteSpace($NetworkFingerprint) -or $null -eq $Summary) {
        return
    }

    $allResults = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    $selectedStatePath = Join-Path $StatePath "selected-config.json"
    $selectedState = Read-JsonFile -Path $selectedStatePath
    $matchedSelectedResult = $null

    if ($selectedState) {
        $selectedConfigName = [string](Get-ObjectPropertyValue -InputObject $selectedState -Name "config_name" -Default "")
        $selectedConfigPath = [string](Get-ObjectPropertyValue -InputObject $selectedState -Name "config_path" -Default "")
        $matchedSelectedResult = @(
            $allResults | Where-Object {
                ([string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Path" -Default "") -eq $selectedConfigPath) -or
                ([string](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "Config" -Default $null) -Name "Name" -Default "") -eq $selectedConfigName)
            } | Select-Object -First 1
        )[0]

    }

    $matchedSelectedMeta = if ($matchedSelectedResult) { Get-SelectedResultStateMetadata -SelectedResult $matchedSelectedResult } else { $null }
    $recommendedResult = Get-ObjectPropertyValue -InputObject $Summary -Name "RecommendedResult" -Default $null
    $selectedResultToPersist = if ($matchedSelectedResult -and [bool](Get-ObjectPropertyValue -InputObject $matchedSelectedMeta -Name "selection_eligible" -Default $false)) {
        $matchedSelectedResult
    } else {
        $recommendedResult
    }

    if ($selectedState) {
        $verifyStamp = (Get-Date).ToString("s")
        if ($matchedSelectedResult) {
            $selectedMeta = Get-SelectedResultStateMetadata -SelectedResult $matchedSelectedResult
            $selectedIsEligible = [bool](Get-ObjectPropertyValue -InputObject $selectedMeta -Name "selection_eligible" -Default $false)
            $selectedWarning = if ($selectedIsEligible) {
                "Applied profile verified. Runtime �� �������."
            } else {
                "Applied profile ���� stale/broken ����� verify-work. Runtime �� �������, �� recommendation ���������."
            }
            $selectedState | Add-Member -NotePropertyName selected_profile_verified_status -NotePropertyValue $selectedMeta.logical_status -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_stale -NotePropertyValue (-not $selectedIsEligible) -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_warning -NotePropertyValue $selectedWarning -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_last_verified_at -NotePropertyValue $verifyStamp -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_recommended_name -NotePropertyValue $(if ($recommendedResult) { $recommendedResult.Config.Name } else { "" }) -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_recommended_path -NotePropertyValue $(if ($recommendedResult) { $recommendedResult.Config.Path } else { "" }) -Force
            $selectedState | Add-Member -NotePropertyName sync_source -NotePropertyValue "verify-work:audit-only" -Force
            Write-JsonFile -Path $selectedStatePath -Payload $selectedState
            Add-LogLine -LogPath $LogPath -Text ("VERIFY-WORK STATE SYNC: selected-config audit only -> applied={0}; verified_status={1}; stale={2}" -f $matchedSelectedResult.Config.Name, $selectedMeta.logical_status, (-not $selectedIsEligible))
        } else {
            $selectedState | Add-Member -NotePropertyName selected_profile_verified_status -NotePropertyValue "missing" -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_stale -NotePropertyValue $true -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_warning -NotePropertyValue "Applied profile �� ������ � verify-work inventory. Runtime �� �������." -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_last_verified_at -NotePropertyValue $verifyStamp -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_recommended_name -NotePropertyValue $(if ($recommendedResult) { $recommendedResult.Config.Name } else { "" }) -Force
            $selectedState | Add-Member -NotePropertyName selected_profile_recommended_path -NotePropertyValue $(if ($recommendedResult) { $recommendedResult.Config.Path } else { "" }) -Force
            $selectedState | Add-Member -NotePropertyName sync_source -NotePropertyValue "verify-work:audit-missing" -Force
            Write-JsonFile -Path $selectedStatePath -Payload $selectedState
            Add-LogLine -LogPath $LogPath -Text "VERIFY-WORK STATE SYNC: applied profile missing from current WORK inventory; selected-config kept unchanged."
        }
    }

    $universalResult = if ($selectedResultToPersist -and [bool](Get-ObjectPropertyValue -InputObject (Get-SelectedResultStateMetadata -SelectedResult $selectedResultToPersist) -Name "selection_eligible" -Default $false)) { $selectedResultToPersist } else { $recommendedResult }
    if ($universalResult) {
        Update-ProfilesByNetwork -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -ProfileKind "universal" -SelectedResult $universalResult -HealthResult (Get-ObjectPropertyValue -InputObject $universalResult -Name "HealthReport" -Default $null)
        Add-LogLine -LogPath $LogPath -Text ("VERIFY-WORK STATE SYNC: profiles-by-network universal -> {0}" -f $universalResult.Config.Name)
    }
}

function Write-GxVerificationTraceLine {
    param(
        [string]$LogPath,
        [object]$Result,
        [string]$OldBucket = ""
    )

    if (-not (Test-StrictResultShape -Result $Result)) {
        return
    }

    $meta = Get-SelectedResultStateMetadata -SelectedResult $Result
    $riskFlags = @(Get-GxObjectArrayProperty -InputObject $Result -Name "RiskFlags" | ForEach-Object { [string]$_ } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $critical = @(Get-GxObjectArrayProperty -InputObject $Result -Name "CriticalFailures" | ForEach-Object { [string]$_ } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $degraded = @(Get-GxObjectArrayProperty -InputObject $Result -Name "DegradedReasons" | ForEach-Object { [string]$_ } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $riskText = if (@($riskFlags).Count -gt 0) { $riskFlags -join "," } else { "-" }
    $criticalText = if (@($critical).Count -gt 0) { $critical -join " | " } else { "-" }
    $degradedText = if (@($degraded).Count -gt 0) { $degraded -join " | " } else { "-" }
    $line = "VERIFY TRACE: profile={0}; old_bucket={1}; new_bucket={2}; logical_status={3}; usable={4}; discord_usable={5}; youtube_usable={6}; universal_usable={7}; quality={8}; archive_reason={9}; risk_flags={10}; critical_failures={11}; degraded_signals={12}; rank_score={13}; latency_ms={14}; gateway_latency_ms={15}; cloudflare_latency_ms={16}; google_latency_ms={17}" -f `
        $Result.Config.Name, `
        $(if ([string]::IsNullOrWhiteSpace($OldBucket)) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "PreviousBucket" -Default "") } else { $OldBucket }), `
        $meta.physical_bucket, `
        $meta.logical_status, `
        ([bool](Get-ObjectPropertyValue -InputObject $Result -Name "Usable" -Default $false)), `
        $meta.discord_usable, `
        $meta.youtube_usable, `
        $meta.universal_usable, `
        $meta.quality_class, `
        $meta.archive_reason, `
        $riskText, `
        $criticalText, `
        $degradedText, `
        $meta.rank_score, `
        $meta.latency_ms, `
        $meta.gateway_latency_ms, `
        $meta.cloudflare_latency_ms, `
        $meta.google_latency_ms
    Add-LogLine -LogPath $LogPath -Text $line
}

function Update-SafePoolEntryFromSelection {
    param(
        [string]$StatePath,
        [string]$NetworkFingerprint,
        [object]$SelectedResult,
        [object]$HealthResult,
        [bool]$Succeeded
    )

    if ([string]::IsNullOrWhiteSpace($StatePath) -or [string]::IsNullOrWhiteSpace($NetworkFingerprint) -or $null -eq $SelectedResult) {
        return
    }

    $meta = Get-SelectedResultStateMetadata -SelectedResult $SelectedResult
    if (-not $meta.selection_eligible -or -not (Test-ProfileClassSelectable -ProfileClass $meta.profile_class)) {
        return
    }

    $profilesMap = Read-ProfilesByNetworkMap -StatePath $StatePath
    $entryMap = Get-NetworkEntryMap -ProfilesMap $profilesMap -NetworkFingerprint $NetworkFingerprint
    $pool = New-Object System.Collections.Generic.List[object]
    foreach ($item in @([object[]]$entryMap["safe_pool"])) {
        [void]$pool.Add($item)
    }

    $argsFingerprint = [string](Get-ObjectPropertyValue -InputObject $SelectedResult.Config -Name "ArgsFingerprint" -Default "")
    $configPath = [string](Get-ObjectPropertyValue -InputObject $SelectedResult.Config -Name "Path" -Default "")
    $lookupEntry = [PSCustomObject]@{
        args_fingerprint = $argsFingerprint
        config_path = $configPath
    }
    $lookupKeys = @(Get-GxSafePoolIdentityKeys -Entry $lookupEntry)
    if ($lookupKeys.Count -eq 0) {
        return
    }

    $existing = $null
    $removeIndex = -1
    for ($i = 0; $i -lt $pool.Count; $i++) {
        $candidateKeys = @(Get-GxSafePoolIdentityKeys -Entry $pool[$i])
        if (@($candidateKeys | Where-Object { $lookupKeys -contains $_ }).Count -gt 0) {
            $existing = $pool[$i]
            $removeIndex = $i
            break
        }
    }
    if ($removeIndex -ge 0) {
        $pool.RemoveAt($removeIndex)
    }

    $successCount = [int](Get-ObjectPropertyValue -InputObject $existing -Name "success_count" -Default 0)
    $failureCount = [int](Get-ObjectPropertyValue -InputObject $existing -Name "failure_count" -Default 0)
    $consecutiveFailures = [int](Get-ObjectPropertyValue -InputObject $existing -Name "consecutive_failures" -Default 0)
    $avgLatencyExisting = [int](Get-ObjectPropertyValue -InputObject $existing -Name "avg_latency_ms" -Default 0)
    $now = Get-Date
    $nowText = $now.ToString("s")
    $latencyNow = Get-HealthLatencyAverage -HealthReport $HealthResult
    $avgLatency = if ($avgLatencyExisting -gt 0 -and $latencyNow -gt 0) { [int][Math]::Round(($avgLatencyExisting + $latencyNow) / 2.0) } else { [Math]::Max($avgLatencyExisting, $latencyNow) }

    if ($Succeeded) {
        $successCount++
        $consecutiveFailures = 0
        $lastSuccess = $nowText
        $lastKnownGood = $nowText
        $lastFailure = [string](Get-ObjectPropertyValue -InputObject $existing -Name "last_failure" -Default "")
        $cooldownUntil = ""
    } else {
        $failureCount++
        $consecutiveFailures++
        $lastSuccess = [string](Get-ObjectPropertyValue -InputObject $existing -Name "last_success" -Default "")
        $lastKnownGood = [string](Get-ObjectPropertyValue -InputObject $existing -Name "last_known_good" -Default "")
        $lastFailure = $nowText
        $cooldownUntil = if ($consecutiveFailures -ge 5) { $now.AddHours(1).ToString("s") } elseif ($consecutiveFailures -ge 3) { $now.AddMinutes(15).ToString("s") } else { "" }
    }

    $confidenceScore = if ($HealthResult) { [int](Get-ObjectPropertyValue -InputObject $HealthResult -Name "confidence_score" -Default 0) } else { [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "Score" -Default 0) }
    $voiceSafeScore = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "VoiceSafeScore" -Default 0)
    if ($voiceSafeScore -le 0 -and $meta.rtc_safe) {
        $voiceSafeScore = 100
    }
    $networkMetadata = Get-NetworkProviderHint

    [void]$pool.Add([PSCustomObject]@{
        config_name = $SelectedResult.Config.Name
        config_path = $configPath
        args_fingerprint = $argsFingerprint
        provider = $networkMetadata.provider_hint
        network_fingerprint = $NetworkFingerprint
        profile_class = $meta.profile_class
        work_state = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WorkState" -Default $meta.work_state)
        quality_class = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "QualityClass" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "quality_class" -Default "clean"))
        usability_verdict = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "UsabilityVerdict" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "usability_verdict" -Default "usable"))
        confidence_level = [string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "ConfidenceLevel" -Default (Get-ObjectPropertyValue -InputObject $meta -Name "confidence_level" -Default "medium"))
        selection_tier = $meta.selection_tier
        selection_eligible = $meta.selection_eligible
        rtc_safe = $meta.rtc_safe
        unsafe_reasons = @(Normalize-GxStringArray -Items $meta.unsafe_reasons)
        risk_flags = @(Normalize-GxStringArray -Items $meta.risk_flags)
        risk_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RiskScore" -Default 0)
        confidence_score = $confidenceScore
        final_rank_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "FinalRankScore" -Default $confidenceScore)
        voice_safe_score = $voiceSafeScore
        discord_usability_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "DiscordUsabilityScore" -Default 0)
        rtc_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "RtcScore" -Default $voiceSafeScore)
        youtube_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "YoutubeScore" -Default 0)
        latency_score = [int](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "LatencyScore" -Default 0)
        avg_latency_ms = $avgLatency
        success_count = $successCount
        failure_count = $failureCount
        consecutive_failures = $consecutiveFailures
        last_verified_at = $nowText
        last_success = $lastSuccess
        last_failure = $lastFailure
        last_known_good = $lastKnownGood
        cooldown_until = $cooldownUntil
        stability_score = (Get-SafePoolStabilityScore -ConfidenceScore $confidenceScore -VoiceSafeScore $voiceSafeScore -SuccessCount $successCount -FailureCount $failureCount -ConsecutiveFailures $consecutiveFailures)
    })

    $entryMap["safe_pool"] = @(Deduplicate-GxSafePoolEntries -Entries @($pool | Sort-Object @{ Expression = { Get-SelectionTierPriority -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "selection_tier" -Default "")) -WorkState ([string](Get-ObjectPropertyValue -InputObject $_ -Name "work_state" -Default "")) -ProfileClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "profile_class" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "quality_class" -Default "")) }; Descending = $false }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "final_rank_score" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "stability_score" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "avg_latency_ms" -Default [int]::MaxValue) }; Descending = $false }, @{ Expression = { [string](Get-ObjectPropertyValue -InputObject $_ -Name "config_name" -Default "") }; Descending = $false }))
    $profilesMap[$NetworkFingerprint] = [PSCustomObject]$entryMap
    Write-ProfilesByNetworkMap -StatePath $StatePath -Map $profilesMap
}

function Get-SafePoolCandidates {
    param(
        [string]$StatePath,
        [string]$NetworkFingerprint
    )

    $entries = @(Get-SafePoolEntries -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint)
    $now = Get-Date
    return @($entries | Where-Object {
        $eligible = [bool](Get-ObjectPropertyValue -InputObject $_ -Name "selection_eligible" -Default $false)
        $class = [string](Get-ObjectPropertyValue -InputObject $_ -Name "profile_class" -Default "")
        $path = [string](Get-ObjectPropertyValue -InputObject $_ -Name "config_path" -Default "")
        $cooldownUntilText = [string](Get-ObjectPropertyValue -InputObject $_ -Name "cooldown_until" -Default "")
        $cooldownActive = $false
        if (-not [string]::IsNullOrWhiteSpace($cooldownUntilText)) {
            try {
                $cooldownActive = ([datetime]::Parse($cooldownUntilText) -gt $now)
            } catch {
                $cooldownActive = $false
            }
        }
        $eligible -and (Test-ProfileClassSelectable -ProfileClass $class) -and (-not $cooldownActive) -and (-not [string]::IsNullOrWhiteSpace($path)) -and (Test-Path -LiteralPath $path)
    } | Sort-Object @{ Expression = { Get-SelectionTierPriority -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "selection_tier" -Default "")) -WorkState ([string](Get-ObjectPropertyValue -InputObject $_ -Name "work_state" -Default "")) -ProfileClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "profile_class" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "quality_class" -Default "")) }; Descending = $false }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "final_rank_score" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "stability_score" -Default 0) }; Descending = $true }, @{ Expression = {
        $lat = [int](Get-ObjectPropertyValue -InputObject $_ -Name "avg_latency_ms" -Default 0)
        if ($lat -le 0) { [int]::MaxValue } else { $lat }
    }; Descending = $false }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "success_count" -Default 0) }; Descending = $true }, @{ Expression = { [string](Get-ObjectPropertyValue -InputObject $_ -Name "last_known_good" -Default "") }; Descending = $true })
}

function Try-UseSafePoolRotation {
    param(
        [string]$BundlePath,
        [string]$StatePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$NetworkFingerprint,
        [int]$Limit = 3,
        [string[]]$ExcludeConfigPaths = @()
    )

    $candidates = @(Get-SafePoolCandidates -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint)
    if ($candidates.Count -eq 0) {
}

    $excludeSet = @{}
    foreach ($path in @($ExcludeConfigPaths)) {
        if (-not [string]::IsNullOrWhiteSpace($path)) {
            $excludeSet[$path.ToLowerInvariant()] = $true
        }
    }

    $attempted = 0
    foreach ($candidate in @($candidates)) {
        if ($attempted -ge $Limit) {
            break
        }

        $configPath = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "config_path" -Default "")
        if ([string]::IsNullOrWhiteSpace($configPath) -or $excludeSet.ContainsKey($configPath.ToLowerInvariant())) {
            continue
        }

        $attempted++
        $config = [PSCustomObject]@{
            Name = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "config_name" -Default ([IO.Path]::GetFileNameWithoutExtension($configPath)))
            Path = $configPath
            Priority = -5
            Source = "safe-pool"
            Tier = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $configPath
        }

        $selectionTier = [string](Get-ObjectPropertyValue -InputObject $candidate -Name "selection_tier" -Default "")
        if ($selectionTier -eq "balanced" -or $selectionTier -eq "risky") {
            Write-Warn ("WORK fallback [{0}/{1}]: {2} usable, �� quality={3}; ��������� ������ ����� clean/degraded ����������." -f $attempted, $Limit, $config.Name, $selectionTier)
        } else {
            Write-Info ("WORK fallback [{0}/{1}]: �������� {2}" -f $attempted, $Limit, $config.Name)
        }
        $result = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $config -LogPath $LogPath -StatePath $StatePath -PersistClassification
        if (Test-ResultAllowedForCurrentMode -Result $result) {
            Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $result -HealthResult $result.HealthReport -Succeeded $true
            Write-Ok ("WORK fallback ������������: {0}" -f $config.Name)
            return $result
        }

        Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $result -HealthResult $result.HealthReport -Succeeded $false
    }

    return $null
}

function Try-UseDiscordSafeRealtimeDefault {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath
    )

    if (-not (Test-GxGameSafeModeEnabled -BundlePath $BundlePath)) {
        return $null
    }

    $preferredCandidates = @(
        @(Get-RepositoryConfigCandidates -BundlePath $BundlePath -WorkOnly)
        @(Get-RepositoryConfigCandidates -BundlePath $BundlePath -ArchiveOnly)
    ) | Where-Object {
        ([string](Get-ObjectPropertyValue -InputObject $_ -Name "Name" -Default "")).ToLowerInvariant() -match 'discord-safe|rtc friendly|voice safe'
    } | Sort-Object Priority, Name -Unique

    foreach ($candidate in @($preferredCandidates)) {
        Write-Info ("������� RTC-safe �������: {0}." -f $candidate.Name)
        $result = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -StatePath $StatePath -PersistClassification
        if (Test-ResultAllowedForCurrentMode -Result $result) {
            Write-Ok ("RTC-safe ������� ������������: {0}" -f $candidate.Name)
            return $result
        }
    }

    return $null
}

function Get-StrictHealthCacheFilePath {
    param([string]$Key)

    if ($null -eq $script:CurrentRuntime -or [string]::IsNullOrWhiteSpace([string](Get-ObjectPropertyValue -InputObject $script:CurrentRuntime -Name "HealthCachePath" -Default ""))) {
        return ""
    }

    $directoryPath = [string]$script:CurrentRuntime.HealthCachePath
    if (-not (Test-Path -LiteralPath $directoryPath)) {
        [void](New-Item -ItemType Directory -Path $directoryPath -Force)
    }

    return (Join-Path $directoryPath ("{0}.json" -f $Key))
}

function Get-StrictHealthCacheEntry {
    param([string]$Key)

    if ($script:StrictInMemoryHealthCache.ContainsKey($Key)) {
        $memoryEntry = $script:StrictInMemoryHealthCache[$Key]
        if ($memoryEntry -and ([datetime]::Parse([string]$memoryEntry.expires_at) -gt (Get-Date))) {
            return $memoryEntry.value
        }
        $script:StrictInMemoryHealthCache.Remove($Key) | Out-Null
    }

    $filePath = Get-StrictHealthCacheFilePath -Key $Key
    if ([string]::IsNullOrWhiteSpace($filePath) -or -not (Test-Path -LiteralPath $filePath)) {
        return $null
    }

    $entry = Read-JsonFile -Path $filePath
    if (-not $entry) {
        return $null
    }

    $entryFingerprint = [string](Get-ObjectPropertyValue -InputObject $entry -Name "network_fingerprint" -Default "")
    if (-not [string]::IsNullOrWhiteSpace($script:CurrentNetworkFingerprint) -and $entryFingerprint -ne $script:CurrentNetworkFingerprint) {
        return $null
    }

    try {
        $expiresAt = [datetime]::Parse([string]$entry.expires_at)
    } catch {
        return $null
    }

    if ($expiresAt -le (Get-Date)) {
        return $null
    }

    $script:StrictInMemoryHealthCache[$Key] = $entry
    return (Get-ObjectPropertyValue -InputObject $entry -Name "value" -Default $null)
}

function Set-StrictHealthCacheEntry {
    param(
        [string]$Key,
        [object]$Value,
        [int]$TtlMinutes = 20
    )

    if ($null -eq $Value) {
        return
    }

    $payload = [PSCustomObject]@{
        key = $Key
        network_fingerprint = $script:CurrentNetworkFingerprint
        cached_at = (Get-Date).ToString("s")
        expires_at = (Get-Date).AddMinutes($TtlMinutes).ToString("s")
        value = $Value
    }
    $script:StrictInMemoryHealthCache[$Key] = $payload

    $filePath = Get-StrictHealthCacheFilePath -Key $Key
    if (-not [string]::IsNullOrWhiteSpace($filePath)) {
        Write-JsonFile -Path $filePath -Payload $payload
    }
}


function New-StrictSkippedResult {
    param(
        [string]$Name,
        [string]$Url,
        [string]$Reason,
        [int]$RequiredSuccesses = 1
    )

    return [PSCustomObject]@{
        name = $Name
        url = $Url
        status = "FAIL"
        successful_attempts = 0
        total_attempts = 0
        planned_attempts = 0
        required_successes = $RequiredSuccesses
        http_code = 0
        remote_ip = ""
        http_version = ""
        size_download = 0
        last_time_ms = 0
        error = $Reason
        attempts = @()
        min_download_bytes = 0
        skipped = $true
    }
}

function Get-ConfigRepositoryPaths {
    param([string]$BundlePath)

    $preConfigsRoot = Join-Path $BundlePath "profiles"
    return [PSCustomObject]@{
        PreConfigsRoot = $preConfigsRoot
        WorkPath = (Join-Path $preConfigsRoot "work")
        BrokenPath = (Join-Path $preConfigsRoot "broken")
        ArchivePath = (Join-Path $preConfigsRoot "broken")
        LegacyArchivePath = (Join-Path $preConfigsRoot "archive")
        LegacyArhivePath = (Join-Path $preConfigsRoot "arhive")
        LabPath = (Join-Path $preConfigsRoot "broken")
        QuarantinePath = (Join-Path $preConfigsRoot "broken")
        LegacyPath = (Join-Path $preConfigsRoot "6.0")
    }
}

function Ensure-ConfigRepositoryStructure {
    param(
        [string]$BundlePath,
        [switch]$SkipUnsafeClassification
    )

    $paths = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    foreach ($directoryPath in @($paths.PreConfigsRoot, $paths.WorkPath, $paths.BrokenPath)) {
        if (-not (Test-Path -LiteralPath $directoryPath)) {
            [void](New-Item -ItemType Directory -Path $directoryPath -Force)
        }
    }

    $movedFiles = New-Object System.Collections.Generic.List[string]

    $oldDirs = @(
        (Join-Path $paths.PreConfigsRoot "storage"),
        (Join-Path $paths.PreConfigsRoot "archive"),
        (Join-Path $paths.PreConfigsRoot "arhive"),
        (Join-Path $paths.PreConfigsRoot "lab"),
        (Join-Path $paths.PreConfigsRoot "quarantine"),
        (Join-Path $paths.PreConfigsRoot "6.0")
    )

    foreach ($dir in $oldDirs) {
        if (Test-Path -LiteralPath $dir) {
            foreach ($file in @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
                $destination = Join-Path $paths.BrokenPath $file.Name
                if (Test-Path -LiteralPath $destination) {
                    $stem = $file.BaseName
                    $ext = $file.Extension
                    $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
                    $counter = 1
                    do {
                        $destination = Join-Path $paths.BrokenPath ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
                        $counter++
                    } while (Test-Path -LiteralPath $destination)
                }
                Move-Item -LiteralPath $file.FullName -Destination $destination -Force
                [void]$movedFiles.Add(("{0} -> broken" -f $file.Name))
            }
            if (@(Get-ChildItem -LiteralPath $dir -ErrorAction SilentlyContinue).Count -eq 0) {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $paths.PreConfigsRoot -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
        if ($file.Name -ieq "service.bat") {
            continue
        }
        $destination = Join-Path $paths.BrokenPath $file.Name
        if (Test-Path -LiteralPath $destination) {
            $stem = $file.BaseName
            $ext = $file.Extension
            $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
            $counter = 1
            do {
                $destination = Join-Path $paths.BrokenPath ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
                $counter++
            } while (Test-Path -LiteralPath $destination)
        }
        Move-Item -LiteralPath $file.FullName -Destination $destination -Force
        [void]$movedFiles.Add(("{0} -> broken" -f $file.Name))
    }

    return [PSCustomObject]@{
        PreConfigsRoot = $paths.PreConfigsRoot
        WorkPath = $paths.WorkPath
        BrokenPath = $paths.BrokenPath
        ArchivePath = $paths.BrokenPath
        LabPath = $paths.BrokenPath
        QuarantinePath = $paths.BrokenPath
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
    }
}

function Format-ShortDuration {
    param([double]$Seconds)

    if ($Seconds -le 0) {
        return "~0s"
    }

    $totalSeconds = [int][Math]::Ceiling($Seconds)
    if ($totalSeconds -lt 60) {
        return ("~{0}s" -f $totalSeconds)
    }

    $minutes = [int][Math]::Floor($totalSeconds / 60)
    if ($minutes -lt 60) {
        return ("~{0}m {1}s" -f $minutes, ($totalSeconds % 60))
    }

    return ("~{0}h {1}m" -f ([int][Math]::Floor($minutes / 60)), ($minutes % 60))
}

function Get-HealthFailStage {
    param([object]$Report)

    if ($null -eq $Report) {
        return ""
    }

    if ([string](Get-ObjectPropertyValue -InputObject $Report -Name "overall_status" -Default "") -eq "WORK") {
       return ""
    }

    foreach ($target in @([object[]](Get-ObjectPropertyValue -InputObject $Report -Name "targets" -Default @()) | Where-Object {
        [bool](Get-ObjectPropertyValue -InputObject $_ -Name "critical" -Default $false)
    })) {
        if ([string](Get-ObjectPropertyValue -InputObject $target -Name "status" -Default "FAIL") -ne "OK") {
            return [string](Get-ObjectPropertyValue -InputObject $target -Name "name" -Default "")
        }
    }

    return ""
}

function Get-VerifiedResultsIndex {
    param(
        [string]$StatePath,
        [string]$NetworkFingerprint
    )

    $state = Read-JsonFile -Path (Join-Path $StatePath "verified-configs.json")
    if (-not $state) {
        return @{}
    }

    $stateFingerprint = [string](Get-ObjectPropertyValue -InputObject $state -Name "network_fingerprint" -Default "")
    if (-not [string]::IsNullOrWhiteSpace($NetworkFingerprint) -and $stateFingerprint -ne $NetworkFingerprint) {
        return @{}
    }

    $index = @{}
    foreach ($entry in @([object[]](Get-ObjectPropertyValue -InputObject $state -Name "results" -Default @()))) {
         $argsFingerprint = [string](Get-ObjectPropertyValue -InputObject $entry -Name "args_fingerprint" -Default "")
         if ([string]::IsNullOrWhiteSpace($argsFingerprint)) {
             continue
         }
         $index[$argsFingerprint] = $entry
    }
    return $index
}

function Try-UseCachedArchiveVerdict {
    param(
        [object]$Candidate,
        [object]$VerifiedIndex,
        [string]$BundlePath
    )

    if ($null -eq $VerifiedIndex -or $VerifiedIndex.Count -eq 0) {
        return $null
    }

    $fingerprint = [string](Get-ObjectPropertyValue -InputObject $Candidate -Name "ArgsFingerprint" -Default "")
    if ([string]::IsNullOrWhiteSpace($fingerprint) -or -not $VerifiedIndex.ContainsKey($fingerprint)) {
        return $null
    }

    $entry = $VerifiedIndex[$fingerprint]
    if ($null -eq $entry) {
        return $null
    }

    $dateText = [string](Get-ObjectPropertyValue -InputObject $entry -Name "date" -Default "")
    if ([string]::IsNullOrWhiteSpace($dateText)) {
        return $null
    }

    try {
        $parsedDate = [datetime]::Parse($dateText)
        $ageHours = ((Get-Date) - $parsedDate).TotalHours
        if ($ageHours -gt $script:StrictArchiveResultFreshHours) {
            return $null
        }
    } catch {
        return $null
    }

    $bucket = [string](Get-ObjectPropertyValue -InputObject $entry -Name "bucket" -Default "")
    if ($bucket -ne "archive" -and $bucket -ne "broken" -and $bucket -ne "quarantine" -and $bucket -ne "lab") {
        return $null
    }

    $config = [PSCustomObject]@{
        Name = $Candidate.Name
        Path = $Candidate.Path
        Priority = $Candidate.Priority
        Tier = $bucket
        Source = $Candidate.Source
        DuplicatePaths = @($Candidate.DuplicatePaths)
        DuplicateCount = [int]$Candidate.DuplicateCount
        ArgsFingerprint = $fingerprint
    }

    return [PSCustomObject]@{
        Config = $config
        WinwsArguments = [string](Get-ObjectPropertyValue -InputObject $entry -Name "WinwsArguments" -Default "")
        WinwsExePath = [string](Get-ObjectPropertyValue -InputObject $entry -Name "WinwsExePath" -Default "")
        WinwsWorkingDirectory = [string](Get-ObjectPropertyValue -InputObject $entry -Name "WinwsWorkingDirectory" -Default "")
        PipelineMetrics = $null
        Score = [int](Get-ObjectPropertyValue -InputObject $entry -Name "confidence_score" -Default 0)
        OkCount = 0
        FailCount = 999
        UnsupportedCount = 0
        Phase = "strict"
        HealthReport = $null
        Bucket = $bucket
        IsWorking = [bool](Get-ObjectPropertyValue -InputObject $entry -Name "works" -Default $false)
        Usable = [bool](Get-ObjectPropertyValue -InputObject $entry -Name "usable" -Default $false)
        WorkState = [string](Get-ObjectPropertyValue -InputObject $entry -Name "work_state" -Default "BROKEN")
        QualityClass = [string](Get-ObjectPropertyValue -InputObject $entry -Name "quality_class" -Default "broken")
        Reason = "delta-verify cache reuse"
        ConfigIndex = 0
        ConfigTotal = 0
        PingSummary = ""
    }
}

function New-StrictProbeFailureResult {
    param(
        [string]$Name,
        [string]$Url,
        [object]$Exception,
        [int]$Attempts = 0,
        [int]$RequiredSuccesses = 1
    )

    $exceptionType = if ($Exception -and $Exception.GetType()) { [string]$Exception.GetType().FullName } else { "System.Exception" }
    $exceptionMessage = if ($Exception) { [string]$Exception.Message } else { "Unknown probe failure." }

    return [PSCustomObject]@{
        name = $Name
        url = $Url
        status = "FAIL"
        successful_attempts = 0
        total_attempts = $Attempts
        planned_attempts = $Attempts
        required_successes = $RequiredSuccesses
        http_code = 0
        remote_ip = ""
        http_version = ""
        size_download = 0
        last_time_ms = 0
        error = ("{0}: {1} - {2}" -f $Name, $exceptionType, $exceptionMessage)
        attempts = @()
        min_download_bytes = 0
        probe_error_type = $exceptionType
        probe_error_message = $exceptionMessage
    }
}

function Get-RepositoryConfigInventory {
    param(
        [string]$BundlePath,
        [switch]$WorkOnly,
        [switch]$ArchiveOnly,
        [switch]$SkipUnsafeClassification
    )

    $repo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath -SkipUnsafeClassification:$SkipUnsafeClassification
    $rawItems = New-Object System.Collections.Generic.List[object]
    $uniqueItems = New-Object System.Collections.Generic.List[object]
    $seenFingerprints = @{}
    $priority = 10

    $directories = New-Object System.Collections.Generic.List[object]
    if (-not $ArchiveOnly) {
        [void]$directories.Add(@{ Path = $repo.WorkPath; Tier = "work"; Source = "work" })
    }
    if (-not $WorkOnly) {
        [void]$directories.Add(@{ Path = $repo.BrokenPath; Tier = "broken"; Source = "broken" })
    }

    foreach ($directorySpec in $directories) {
        if (-not (Test-Path -LiteralPath $directorySpec.Path)) {
            continue
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $directorySpec.Path -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" } | Sort-Object Name)) {
            [void]$rawItems.Add((New-ConfigCandidate -Name $file.BaseName -Path $file.FullName -Priority $priority -Source $directorySpec.Source -Tier $directorySpec.Tier))
            $priority++
        }
    }

    foreach ($candidate in @($rawItems.ToArray() | Sort-Object Priority, Name)) {
        $argsInfo = $null
        $parseError = ""
        try {
            $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $candidate.Path -BundlePath $BundlePath
        } catch {
            $parseError = $_.Exception.Message
        }

        $fingerprint = if ($argsInfo -and -not [string]::IsNullOrWhiteSpace($argsInfo.Fingerprint)) {
            $argsInfo.Fingerprint
        } else {
            "__parse_error__::{0}" -f $candidate.Path.ToLowerInvariant()
        }

        if ($seenFingerprints.ContainsKey($fingerprint)) {
            $existing = $seenFingerprints[$fingerprint]
            $existing.DuplicateCount = [int]$existing.DuplicateCount + 1
            $existing.Aliases = @($existing.Aliases + @($candidate.Name))
            $existing.DuplicatePaths = @($existing.DuplicatePaths + @($candidate.Path))
            continue
        }

        $dedupedCandidate = [PSCustomObject]@{
            Name = $candidate.Name
            Path = $candidate.Path
            Priority = $candidate.Priority
            Source = $candidate.Source
            Tier = $candidate.Tier
            ProfileClass = (Get-ProfileClassFromBucket -Bucket $candidate.Tier -IsSafe:(Test-ConfigUniversalSafe -WinwsArguments $(if ($argsInfo) { $argsInfo.Raw } else { "" }) -ConfigName $candidate.Name))
            WinwsArguments = if ($argsInfo) { $argsInfo.Raw } else { "" }
            ArgsFingerprint = if ($argsInfo) { $argsInfo.Fingerprint } else { "" }
            WinwsExePath = if ($argsInfo) { [string]$argsInfo.ExePath } else { "" }
            WinwsWorkingDirectory = if ($argsInfo) { [string]$argsInfo.WorkingDirectory } else { "" }
            PipelineMetrics = (Get-WinwsPipelineMetrics -WinwsArguments $(if ($argsInfo) { $argsInfo.Raw } else { "" }))
            Aliases = @()
            DuplicatePaths = @()
            DuplicateCount = 0
            ParseError = $parseError
        }

        $seenFingerprints[$fingerprint] = $dedupedCandidate
        [void]$uniqueItems.Add($dedupedCandidate)
    }

    return [PSCustomObject]@{
        Candidates = @($uniqueItems.ToArray() | Sort-Object Priority, Name)
        RawCount = $rawItems.Count
        UniqueCount = $uniqueItems.Count
        DuplicateProfiles = [Math]::Max(0, $rawItems.Count - $uniqueItems.Count)
    }
}

function Get-RepositoryConfigCandidates {
    param(
        [string]$BundlePath,
        [switch]$WorkOnly,
        [switch]$ArchiveOnly,
        [switch]$SkipUnsafeClassification
    )

    return @((Get-RepositoryConfigInventory -BundlePath $BundlePath -WorkOnly:$WorkOnly -ArchiveOnly:$ArchiveOnly -SkipUnsafeClassification:$SkipUnsafeClassification).Candidates)
}

function Get-RawCandidateConfigs {
    param([string]$BundlePath)

    $null = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath

    $items = New-Object System.Collections.Generic.List[object]

    foreach ($candidate in @(Get-RepositoryConfigCandidates -BundlePath $BundlePath)) {
        [void]$items.Add($candidate)
    }

    return @($items.ToArray() | Sort-Object Priority, Name)
}

function Get-TierDisplayName {
    param([string]$Label)

    switch ($Label) {
        "current" { return "������� �������" }
        "work" { return "����� SAFE / WORK" }
        "archive" { return "����� STORAGE" }
        "lab" { return "����� BROKEN" }
        "quarantine" { return "����� BROKEN" }
        default { return $Label }
    }
}

function Get-GxStrictProbeFailureReason {
    param(
        [object]$Probe,
        [int]$MinDownloadBytes = 0
    )

    if ($null -eq $Probe) {
        return "Probe failed."
    }

    $status = [string](Get-ObjectPropertyValue -InputObject $Probe -Name "status" -Default "FAIL")
    $httpCode = [int](Get-ObjectPropertyValue -InputObject $Probe -Name "http_code" -Default 0)
    $sizeDownload = [int64](Get-ObjectPropertyValue -InputObject $Probe -Name "size_download" -Default 0)
    $errorText = [string](Get-ObjectPropertyValue -InputObject $Probe -Name "error" -Default "")

    if ($status -eq "UNAVAILABLE") {
        if (-not [string]::IsNullOrWhiteSpace($errorText)) {
            return $errorText
        }
        return "Probe unavailable."
    }

    if (($httpCode -gt 0) -and ($MinDownloadBytes -gt 0) -and ($sizeDownload -lt $MinDownloadBytes)) {
        return ("payload too small: {0} < {1} bytes" -f $sizeDownload, $MinDownloadBytes)
    }

    if (-not [string]::IsNullOrWhiteSpace($errorText)) {
        return $errorText
    }

    if ($httpCode -gt 0) {
        return ("HTTP {0} without valid payload." -f $httpCode)
    }

    return "Probe failed."
}

function Invoke-StrictCurlSeries {
    param(
        [string]$CurlPath,
        [string]$Name,
        [string]$Url,
        [string[]]$ExtraArgs = @(),
        [int]$TimeoutSeconds = 8,
        [int[]]$AcceptCodes = @(200, 204, 206),
        [int]$Attempts = 3,
        [int]$MinSuccesses = 0,
        [int]$MinDownloadBytes = 0,
        [switch]$AcceptAnyHttpResponse,
        [switch]$WeakNetwork
    )

    $attemptResults = New-Object System.Collections.Generic.List[object]
    $okCount = 0
    $lastProbe = $null
    $executedAttempts = 0
    if ($MinSuccesses -le 0) {
        $MinSuccesses = Get-RequiredStrictSuccesses -Attempts $Attempts
    }

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        Assert-NotCancelled
        $adaptiveTimeout = Get-AdaptiveTimeoutValue -BaseSeconds $TimeoutSeconds -Attempt $attempt -WeakNetwork:$WeakNetwork
        Write-RuntimeStatus -Status "running" -Stage ("��������: {0}" -f $Name) -Detail ("{0}: ������� {1}/{2}, timeout {3} ���." -f $Name, $attempt, $Attempts, $adaptiveTimeout)
        $probe = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name $Name -Url $Url -ExtraArgs $ExtraArgs -TimeoutSeconds $adaptiveTimeout -Attempts 1 -AcceptCodes $AcceptCodes -AcceptAnyHttpResponse:$AcceptAnyHttpResponse
        $lastProbe = $probe
        $attemptOk = ($probe.status -eq "OK" -and $probe.size_download -ge $MinDownloadBytes)
        $attemptError = if ($attemptOk) { "" } else { Get-GxStrictProbeFailureReason -Probe $probe -MinDownloadBytes $MinDownloadBytes }
        if ($attemptOk) {
            $okCount++
        }
        Write-ProbeAttemptLine -Name $Name -Attempt $attempt -Attempts $Attempts -Status $(if ($attemptOk) { "OK" } else { "FAIL" }) -Url $Url -HttpCode $probe.http_code -RemoteIp $probe.remote_ip -TimeSeconds $probe.time_total -Error $attemptError -RequiredSuccesses $MinSuccesses -CurrentSuccesses $okCount

        [void]$attemptResults.Add([PSCustomObject]@{
            attempt = $attempt
            status = if ($attemptOk) { "OK" } else { "FAIL" }
            http_code = $probe.http_code
            remote_ip = $probe.remote_ip
            http_version = $probe.http_version
            size_download = $probe.size_download
            time_total = $probe.time_total
            error = $attemptError
            timeout_seconds = $adaptiveTimeout
        })
        $executedAttempts = $attemptResults.Count

        if ($okCount -ge $MinSuccesses) {
            if ($attempt -lt $Attempts) {
                Write-LogPanelLine -Text ("[����] {0}: ����� ��������� ��������, ������ ����� {1}/{2} ��� ������." -f $Name, $okCount, $MinSuccesses) -Color DarkGray
            }
            break
        }

        $remainingAttempts = $Attempts - $attempt
        if (($okCount + $remainingAttempts) -lt $MinSuccesses) {
            if ($attempt -lt $Attempts) {
                Write-LogPanelLine -Text ("[����] {0}: ����� ����������� ��������, ���� ��� ���������� �������� ����� {1} ��� ����������." -f $Name, $MinSuccesses) -Color DarkGray
            }
            break
        }

        if ($attempt -lt $Attempts) {
            Start-Sleep -Milliseconds $script:StrictAttemptPauseMilliseconds
        }
    }

    $status = if ($okCount -ge $MinSuccesses) { "OK" } else { "FAIL" }
    $lastHttpCode = if ($lastProbe) { $lastProbe.http_code } else { 0 }
    $lastRemoteIp = if ($lastProbe) { $lastProbe.remote_ip } else { "" }
    $lastHttpVersion = if ($lastProbe) { $lastProbe.http_version } else { "" }
    $lastSizeDownload = if ($lastProbe) { $lastProbe.size_download } else { 0 }
    $attemptsArray = $attemptResults.ToArray()
    if ($status -eq "OK") {
        $lastError = ""
    } elseif ($attemptsArray.Count -gt 0) {
        $lastError = [string](Get-ObjectPropertyValue -InputObject $attemptsArray[-1] -Name "error" -Default "")
    } elseif ($lastProbe) {
        $lastError = Get-GxStrictProbeFailureReason -Probe $lastProbe -MinDownloadBytes $MinDownloadBytes
    } else {
        $lastError = "Probe failed."
    }

    $payload = [ordered]@{
        name = $Name
        url = $Url
        status = $status
        successful_attempts = $okCount
        total_attempts = $executedAttempts
        planned_attempts = $Attempts
        required_successes = $MinSuccesses
        http_code = $lastHttpCode
        remote_ip = $lastRemoteIp
        http_version = $lastHttpVersion
        size_download = $lastSizeDownload
        last_time_ms = if ($lastProbe) { [int][Math]::Round([double]$lastProbe.time_total * 1000) } else { 0 }
        error = $lastError
        attempts = $attemptsArray
        min_download_bytes = $MinDownloadBytes
    }
    return (New-Object PSObject -Property $payload)
}

function Invoke-StrictWebSocketSeries {
    param(
        [string]$Uri,
        [int]$TimeoutSeconds = 6,
        [int]$Attempts = 3,
        [int]$MinSuccesses = 0,
        [switch]$WeakNetwork
    )

    $attemptResults = New-Object System.Collections.Generic.List[object]
    $okCount = 0
    $lastError = ""
    $executedAttempts = 0
    if ($MinSuccesses -le 0) {
        $MinSuccesses = Get-RequiredStrictSuccesses -Attempts $Attempts
    }

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        Assert-NotCancelled
        $adaptiveTimeout = Get-AdaptiveTimeoutValue -BaseSeconds $TimeoutSeconds -Attempt $attempt -WeakNetwork:$WeakNetwork
        $startedAt = Get-Date
        Write-RuntimeStatus -Status "running" -Stage "��������: Discord Gateway WS" -Detail ("Discord Gateway WS: ������� {0}/{1}, timeout {2} ���." -f $attempt, $Attempts, $adaptiveTimeout)
        $probe = Test-WebSocketHandshake -Uri $Uri -TimeoutSeconds $adaptiveTimeout
        $elapsedMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
        if ($probe.status -eq "OK") {
            $okCount++
        } else {
            $lastError = $probe.error
        }
        Write-WebSocketAttemptLine -Name "Discord Gateway WS" -Attempt $attempt -Attempts $Attempts -Status $probe.status -TimeSeconds ($elapsedMs / 1000.0) -Error $probe.error -RequiredSuccesses $MinSuccesses -CurrentSuccesses $okCount
        [void]$attemptResults.Add([PSCustomObject]@{
            attempt = $attempt
            status = $probe.status
            error = $probe.error
            timeout_seconds = $adaptiveTimeout
            time_ms = $elapsedMs
        })
        $executedAttempts = $attemptResults.Count

        if ($okCount -ge $MinSuccesses) {
            if ($attempt -lt $Attempts) {
                Write-LogPanelLine -Text ("[����] Discord Gateway WS: ����� ��������� ��������, ������ ����� {0}/{1} ��� ������." -f $okCount, $MinSuccesses) -Color DarkGray
            }
            break
        }

        $remainingAttempts = $Attempts - $attempt
        if (($okCount + $remainingAttempts) -lt $MinSuccesses) {
            if ($attempt -lt $Attempts) {
                Write-LogPanelLine -Text ("[����] Discord Gateway WS: ����� ����������� ��������, ����� {0} ��� ����������." -f $MinSuccesses) -Color DarkGray
            }
            break
        }

        if ($attempt -lt $Attempts) {
            Start-Sleep -Milliseconds $script:StrictAttemptPauseMilliseconds
        }
    }

    $finalStatus = if ($okCount -ge $MinSuccesses) { "OK" } else { "FAIL" }
    $finalError = if ($okCount -ge $MinSuccesses) { "" } else { $lastError }
    $attemptsArray = $attemptResults.ToArray()
    $payload = [ordered]@{
        name = "Discord Gateway WebSocket"
        url = $Uri
        status = $finalStatus
        successful_attempts = $okCount
        total_attempts = $executedAttempts
        planned_attempts = $Attempts
        required_successes = $MinSuccesses
        error = $finalError
        last_time_ms = if ($attemptsArray.Count -gt 0) { [int]($attemptsArray[-1].time_ms) } else { 0 }
        attempts = $attemptsArray
    }
    return (New-Object PSObject -Property $payload)
}

function Invoke-StrictWarmup {
    param(
        [string]$ConfigName,
        [int]$Seconds = 8,
        [object]$Process = $null
    )

    $minSeconds = 1
    for ($elapsed = 1; $elapsed -le $Seconds; $elapsed++) {
        Assert-NotCancelled
        Write-RuntimeStatus -Status "running" -Stage "������� �������" -Detail ("{0}: ������� {1}/{2} ���." -f $ConfigName, $elapsed, $Seconds)
        Write-LogPanelLine -Text ("[����] {0}: ������� {1}/{2} ���." -f $ConfigName, $elapsed, $Seconds) -Color DarkGray
        Start-Sleep -Seconds 1

        if ($Process -and (-not $Process.HasExited) -and ($elapsed -ge $minSeconds)) {
            Write-LogPanelLine -Text ("[����] {0}: ������� �������." -f $ConfigName) -Color DarkGray
            break
        }
    }
}

function Test-GxDiscord443Light {
    param(
        [string]$CurlPath,
        [int]$Attempts = 3,
        [int]$RequiredSuccesses = 2
    )

    $successful = 0
    $lastTimeMs = 0
    $remoteIp = ""
    $lastError = ""
    $attemptResults = New-Object System.Collections.Generic.List[object]
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        try {
            $curlArgs = @(
                "-4", "--noproxy", "*", "--silent", "--show-error", "--output", "NUL",
                "--write-out", "__GX__%{http_code}|%{time_connect}|%{time_appconnect}|%{remote_ip}",
                "--connect-timeout", "2", "--max-time", "4", "--head", "https://discord.com"
            )
            $rawOutput = (& $CurlPath @curlArgs 2>&1 | Out-String).Trim()
            $curlExitCode = $LASTEXITCODE
            $telemetryMatch = [regex]::Match($rawOutput, '__GX__(?<code>\d{3})\|(?<connect>[0-9.]+)\|(?<tls>[0-9.]+)\|(?<ip>[^\s|]*)')
            if (-not $telemetryMatch.Success) {
                throw $(if ([string]::IsNullOrWhiteSpace($rawOutput)) { "curl �� ������ ���������" } else { $rawOutput })
            }
            $watch.Stop()
            $culture = [Globalization.CultureInfo]::InvariantCulture
            $httpCode = [int]$telemetryMatch.Groups['code'].Value
            $connectSeconds = [double]::Parse($telemetryMatch.Groups['connect'].Value, $culture)
            $tlsSeconds = [double]::Parse($telemetryMatch.Groups['tls'].Value, $culture)
            $remoteIp = [string]$telemetryMatch.Groups['ip'].Value
            $lastTimeMs = if ($tlsSeconds -gt 0) { [int][Math]::Round($tlsSeconds * 1000) } elseif ($connectSeconds -gt 0) { [int][Math]::Round($connectSeconds * 1000) } else { [int]$watch.ElapsedMilliseconds }
            $attemptOk = (($curlExitCode -eq 0) -and ($tlsSeconds -gt 0) -and ($httpCode -ge 200) -and ($httpCode -lt 400))
            if ($attemptOk) {
                $successful++
                $lastError = ""
            } else {
                $lastError = if ($connectSeconds -le 0) { "TCP timeout" } elseif ($tlsSeconds -le 0) { "TLS/SNI timeout" } else { "HTTP $httpCode" }
            }
            [void]$attemptResults.Add([PSCustomObject]@{ number = $attempt; status = if ($attemptOk) { "OK" } else { "FAIL" }; time_ms = $lastTimeMs; remote_ip = $remoteIp; http_code = $httpCode; error = $lastError })
        } catch {
            $watch.Stop()
            $lastTimeMs = [int]$watch.ElapsedMilliseconds
            $lastError = $_.Exception.Message
            [void]$attemptResults.Add([PSCustomObject]@{ number = $attempt; status = "FAIL"; time_ms = $lastTimeMs; remote_ip = ""; http_code = 0; error = $lastError })
        }
        if ($attempt -lt $Attempts) { Start-Sleep -Milliseconds 500 }
    }

    $successfulTimes = @($attemptResults.ToArray() | Where-Object { $_.status -eq "OK" } | ForEach-Object { [int]$_.time_ms })
    $averageTimeMs = if ($successfulTimes.Count -gt 0) { [int][Math]::Round(($successfulTimes | Measure-Object -Average).Average) } else { 0 }

    return [PSCustomObject]@{
        status = if ($successful -ge $RequiredSuccesses) { "OK" } else { "FAIL" }
        successful_attempts = $successful
        total_attempts = $Attempts
        last_time_ms = $lastTimeMs
        average_time_ms = $averageTimeMs
        remote_ip = $remoteIp
        error = if ($successful -ge $RequiredSuccesses) { "" } else { $lastError }
        attempts = @($attemptResults.ToArray())
    }
}

function Convert-EscapedWebUrl {
    param([string]$Value)

    if ([string]::IsNullOrWhiteSpace($Value)) {
        return ""
    }

    $normalized = $Value.Trim()
    $normalized = $normalized -replace '\\u0026', '&'
    $normalized = $normalized -replace '\\u003d', '='
    $normalized = $normalized -replace '\\u0025', '%'
    $normalized = $normalized -replace '\\/', '/'

    try {
        $normalized = [regex]::Unescape($normalized)
    } catch {
    }

    return $normalized
}

function Get-GoogleVideoPlaybackUrlsFromText {
    param(
        [string]$Content,
        [int]$MaxCandidates = 3
    )

    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $urls = New-Object System.Collections.Generic.List[string]
    $regexOptions = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
    $patterns = @(
        '(?<url>https:\\/\\/[^\s"''<>]*googlevideo\.com\/videoplayback[^\s"''<>]*)',
        '(?<url>https://[^\s"''<>]*googlevideo\.com/videoplayback[^\s"''<>]*)'
    )

    foreach ($pattern in $patterns) {
        foreach ($match in @([regex]::Matches($Content, $pattern, $regexOptions))) {
            $candidateUrl = Convert-EscapedWebUrl -Value $match.Groups['url'].Value
            if ([string]::IsNullOrWhiteSpace($candidateUrl)) {
                continue
            }

            if ($candidateUrl -notmatch '^https?://') {
                continue
            }

            if ($seen.Add($candidateUrl)) {
                [void]$urls.Add($candidateUrl)
                if ($urls.Count -ge ($MaxCandidates * 4)) {
                    return @($urls.ToArray())
                }
            }
        }
    }

    return @($urls.ToArray())
}

function Select-PreferredGoogleVideoUrls {
    param(
        [string[]]$Urls,
        [int]$MaxCandidates = 3
    )

    $selected = New-Object System.Collections.Generic.List[string]
    $overflow = New-Object System.Collections.Generic.List[string]
    $seenHosts = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($url in @($Urls)) {
        $host = ""
        try {
            $host = ([Uri]$url).Host
        } catch {
        }

        if (-not [string]::IsNullOrWhiteSpace($host) -and $seenHosts.Add($host)) {
            [void]$selected.Add($url)
        } else {
            [void]$overflow.Add($url)
        }
    }

    foreach ($url in @($overflow)) {
        if ($selected.Count -ge $MaxCandidates) {
            break
        }
        [void]$selected.Add($url)
    }

    return @($selected.ToArray() | Select-Object -First $MaxCandidates)
}

function Expand-GoogleVideoProbeUrls {
    param(
        [string[]]$Urls,
        [string[]]$Hosts,
        [int]$MaxCandidates = 4
    )

    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $expanded = New-Object System.Collections.Generic.List[string]

    foreach ($url in @($Urls)) {
        if ([string]::IsNullOrWhiteSpace($url)) {
            continue
        }
        if ($seen.Add($url)) {
            [void]$expanded.Add($url)
        }

        try {
            $uri = [Uri]$url
        } catch {
            continue
        }

        foreach ($host in @($Hosts | Select-Object -First $script:StrictGoogleVideoEndpointCount)) {
            if ([string]::IsNullOrWhiteSpace($host) -or $host -ieq $uri.Host) {
                continue
            }
            $candidateUrl = "{0}://{1}{2}" -f $uri.Scheme, $host, $uri.PathAndQuery
            if ($seen.Add($candidateUrl)) {
                [void]$expanded.Add($candidateUrl)
            }
            if ($expanded.Count -ge ($MaxCandidates * 4)) {
                return @($expanded.ToArray())
            }
        }
    }

    return @($expanded.ToArray())
}

function Get-GoogleVideoHostsFromText {
    param([string]$Content)

    $seenHosts = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $hosts = New-Object System.Collections.Generic.List[string]
    $patterns = @(
        '(?<host>[A-Za-z0-9\-\.]*googlevideo\.com)\/generate_204',
        '(?<host>[A-Za-z0-9\-\.]*googlevideo\.com)\/videoplayback'
    )

    foreach ($pattern in $patterns) {
        foreach ($match in @([regex]::Matches($Content, $pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase))) {
            $host = $match.Groups['host'].Value
            if ([string]::IsNullOrWhiteSpace($host)) {
                continue
            }

            if ($seenHosts.Add($host)) {
                [void]$hosts.Add($host)
            }
        }
    }

    return @($hosts.ToArray())
}

function Get-YouTubeVideoProbeCandidates {
    param(
        [string]$CurlPath,
        [int]$TimeoutSeconds = 10,
        [int]$MaxCandidates = 3
    )

    $cacheKey = "youtube-probe-candidates"
    $cachedValue = Get-StrictHealthCacheEntry -Key $cacheKey
    if ($cachedValue) {
        return $cachedValue
    }

    $requests = @(
        [PSCustomObject]@{ Url = "https://www.youtube.com/watch?v=aqz-KE-bpKQ"; Label = "watch" },
        [PSCustomObject]@{ Url = "https://www.youtube.com/embed/aqz-KE-bpKQ"; Label = "embed" },
        [PSCustomObject]@{ Url = "https://www.youtube.com/get_video_info?video_id=aqz-KE-bpKQ&el=detailpage&hl=en"; Label = "get_video_info" }
    )

    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $urls = New-Object System.Collections.Generic.List[string]
    $hostSeen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $discoveredHosts = New-Object System.Collections.Generic.List[string]
    $lastError = ""
    $sourcePage = ""
    $attemptedSources = New-Object System.Collections.Generic.List[string]
    $successfulSources = New-Object System.Collections.Generic.List[string]
    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"

    foreach ($request in @($requests)) {
        [void]$attemptedSources.Add($request.Label)
        try {
            $output = & $CurlPath "-L" "-sS" "-m" $TimeoutSeconds "--compressed" "-A" $browserUserAgent $request.Url 2>&1
            $exitCode = $LASTEXITCODE
        } catch {
            $output = $_.Exception.Message
            $exitCode = 1
        }

        if ($exitCode -ne 0) {
            $lastError = (($output | Out-String).Trim())
            continue
        }

        $sourcePage = $request.Url
        [void]$successfulSources.Add($request.Label)
        $html = $output | Out-String
        foreach ($host in @(Get-GoogleVideoHostsFromText -Content $html)) {
            if ($hostSeen.Add($host)) {
                [void]$discoveredHosts.Add($host)
            }
        }
        foreach ($probeUrl in @(Get-GoogleVideoPlaybackUrlsFromText -Content $html -MaxCandidates $MaxCandidates)) {
            if ($seen.Add($probeUrl)) {
                [void]$urls.Add($probeUrl)
                if ($urls.Count -ge ($MaxCandidates * 4)) {
                    break
                }
            }
        }

        if ($urls.Count -ge ($MaxCandidates * 2)) {
            break
        }
    }

    if ($urls.Count -eq 0) {
        Write-Warn ("YouTube video: �� ������� ������� googlevideo endpoint'�. ���������: {0}" -f (($attemptedSources -join ", ")))
        return [PSCustomObject]@{
            status = "FAIL"
            source = $sourcePage
            probe_urls = @()
            hosts = @($discoveredHosts)
            discovered_count = 0
            source_labels = @($successfulSources)
            source_attempts = @($attemptedSources)
            source_attempt_count = @($attemptedSources).Count
            error = if ([string]::IsNullOrWhiteSpace($lastError)) { "�� ������� ������� real googlevideo videoplayback URL �� YouTube-����������." } else { $lastError }
        }
    }

    $expandedUrls = @(Expand-GoogleVideoProbeUrls -Urls $urls.ToArray() -Hosts $discoveredHosts.ToArray() -MaxCandidates $MaxCandidates)
    $probeUrls = @(Select-PreferredGoogleVideoUrls -Urls $expandedUrls -MaxCandidates $MaxCandidates)
    $hosts = New-Object System.Collections.Generic.List[string]
    foreach ($host in @($discoveredHosts)) {
        if ($hostSeen.Add("__dedupe__" + $host)) {
            [void]$hosts.Add($host)
        }
    }
    foreach ($probeUrl in @($probeUrls)) {
        try {
            $host = ([Uri]$probeUrl).Host
        } catch {
            $host = ""
        }

        if (-not [string]::IsNullOrWhiteSpace($host) -and $hostSeen.Add("__dedupe__" + $host)) {
            [void]$hosts.Add($host)
        }
    }

    $payload = [PSCustomObject]@{
        status = "OK"
        source = $sourcePage
        probe_urls = $probeUrls
        hosts = @($hosts.ToArray())
        discovered_count = $urls.Count
        source_labels = @($successfulSources)
        source_attempts = @($attemptedSources)
        source_attempt_count = @($attemptedSources).Count
        error = ""
    }
    Set-StrictHealthCacheEntry -Key $cacheKey -Value $payload -TtlMinutes $script:StrictHealthCacheTtlMinutes
    return $payload
}

function Invoke-YouTubeGoogleVideoHostProbe {
    param(
        [string]$CurlPath,
        [string[]]$Hosts,
        [int]$Attempts = 1,
        [switch]$WeakNetwork
    )

    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"
    $results = New-Object System.Collections.Generic.List[object]
    foreach ($host in @($Hosts | Select-Object -Unique | Select-Object -First $script:StrictGoogleVideoEndpointCount)) {
        $probe = Invoke-StrictCurlSeries `
            -CurlPath $CurlPath `
            -Name "YouTube Video Host" `
            -Url ("https://{0}/generate_204" -f $host) `
            -ExtraArgs @("--compressed", "-A", $browserUserAgent) `
            -TimeoutSeconds $script:StrictYouTubeRangeTimeoutSeconds `
            -Attempts $Attempts `
            -MinSuccesses (Get-RequiredStrictSuccesses -Attempts $Attempts) `
            -AcceptCodes @(204, 200) `
            -WeakNetwork:$WeakNetwork
        [void]$results.Add($probe)
    }

    return @($results.ToArray())
}

function Invoke-YouTubeVideoMultiProbe {
    param(
        [string]$CurlPath,
        [object]$CandidateInfo,
        [int]$Attempts = 1,
        [int]$TimeoutSeconds = 3,
        [int]$MinDownloadBytes = 16384,
        [switch]$WeakNetwork
    )

    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"

    if ($null -eq $CandidateInfo -or $CandidateInfo.status -ne "OK" -or @($CandidateInfo.probe_urls).Count -eq 0) {
        return [PSCustomObject]@{
            name = "YouTube Video Range"
            url = "https://redirector.googlevideo.com"
            status = "FAIL"
            successful_attempts = 0
            total_attempts = [Math]::Max(1, [int](Get-ObjectPropertyValue -InputObject $CandidateInfo -Name "source_attempt_count" -Default 1))
            required_successes = 1
            endpoint_results = @()
            hosts = @()
            size_download = 0
            error = if ($CandidateInfo) { $CandidateInfo.error } else { "Googlevideo endpoint'� �� �������." }
            source = if ($CandidateInfo) { $CandidateInfo.source } else { "" }
        }
    }

    Write-Info ("YouTube video: ������� URL={0}, hosts={1}, ���������={2}" -f @($CandidateInfo.probe_urls).Count, @($CandidateInfo.hosts).Count, (@($CandidateInfo.source_labels) -join ", "))
    $endpointResults = New-Object System.Collections.Generic.List[object]
    foreach ($probeUrl in @($CandidateInfo.probe_urls | Select-Object -First $script:StrictGoogleVideoEndpointCount)) {
        $endpointResult = Invoke-StrictCurlSeries `
            -CurlPath $CurlPath `
            -Name "YouTube Video Range" `
            -Url $probeUrl `
            -ExtraArgs @("--compressed", "--range", "0-65535", "-A", $browserUserAgent, "-H", "Referer: https://www.youtube.com/watch?v=aqz-KE-bpKQ", "-H", "Origin: https://www.youtube.com") `
            -TimeoutSeconds $TimeoutSeconds `
            -Attempts $Attempts `
            -MinSuccesses (Get-RequiredStrictSuccesses -Attempts $Attempts) `
            -MinDownloadBytes $MinDownloadBytes `
            -WeakNetwork:$WeakNetwork
        [void]$endpointResults.Add($endpointResult)
    }

    $endpointArray = $endpointResults.ToArray()
    $hostProbeResults = @(Invoke-YouTubeGoogleVideoHostProbe -CurlPath $CurlPath -Hosts @($CandidateInfo.hosts) -Attempts $script:StrictYouTubeHostAttempts -WeakNetwork:$WeakNetwork)
    $endpointPassCount = @($endpointArray | Where-Object { $_.status -eq "OK" }).Count
    $hostPassCount = @($hostProbeResults | Where-Object { $_.status -eq "OK" }).Count
    $requiredEndpointPasses = if ($endpointArray.Count -gt 0) { [Math]::Min($script:StrictGoogleVideoRequiredPasses, $endpointArray.Count) } else { 1 }
    $requiredHostPasses = if ($hostProbeResults.Count -ge 2) { [Math]::Min($script:StrictGoogleVideoRequiredPasses, $hostProbeResults.Count) } else { [Math]::Min(1, $hostProbeResults.Count) }
    $bestEndpoint = @($endpointArray | Sort-Object @{ Expression = "successful_attempts"; Descending = $true }, @{ Expression = "size_download"; Descending = $true } | Select-Object -First 1)[0]
    $allRangeRequestsRejected = ($endpointArray.Count -gt 0 -and @($endpointArray | Where-Object { $_.http_code -eq 403 }).Count -eq $endpointArray.Count)
    $hostFallbackAccepted = ($hostProbeResults.Count -gt 0 -and $hostPassCount -ge $requiredHostPasses -and $allRangeRequestsRejected)
    $finalStatus = if ($endpointPassCount -ge $requiredEndpointPasses) { "OK" } else { "FAIL" }
    if ($finalStatus -eq "OK") {
        $errorText = ""
    } elseif ($bestEndpoint) {
        $errorText = if (-not [string]::IsNullOrWhiteSpace($bestEndpoint.error)) { $bestEndpoint.error } else { ("HTTP {0} from googlevideo." -f $bestEndpoint.http_code) }
        if ($hostFallbackAccepted) {
            $errorText = "{0} Host-level googlevideo ��������, �� synthetic range bytes �� ������������." -f $errorText
        }
    } else {
        $errorText = "Googlevideo range-check failed."
    }
    $bestUrl = if ($bestEndpoint) { $bestEndpoint.url } else { "https://redirector.googlevideo.com" }
    $bestSize = if ($bestEndpoint) { $bestEndpoint.size_download } else { 0 }
    $reportedSuccesses = $endpointPassCount
    $reportedTotals = $endpointArray.Count
    $reportedRequired = $requiredEndpointPasses

    return [PSCustomObject]@{
        name = "YouTube Video Range"
        url = $bestUrl
        status = $finalStatus
        successful_attempts = $reportedSuccesses
        total_attempts = $reportedTotals
        required_successes = $reportedRequired
        endpoint_results = $endpointArray
        host_probe_results = $hostProbeResults
        hosts = @($CandidateInfo.hosts)
        size_download = $bestSize
        last_time_ms = if ($bestEndpoint) { [int](Get-ObjectPropertyValue -InputObject $bestEndpoint -Name "last_time_ms" -Default 0) } elseif ($hostProbeResults.Count -gt 0) { [int](Get-ObjectPropertyValue -InputObject $hostProbeResults[0] -Name "last_time_ms" -Default 0) } else { 0 }
        remote_ip = if ($bestEndpoint) { [string](Get-ObjectPropertyValue -InputObject $bestEndpoint -Name "remote_ip" -Default "") } elseif ($hostProbeResults.Count -gt 0) { [string](Get-ObjectPropertyValue -InputObject $hostProbeResults[0] -Name "remote_ip" -Default "") } else { "" }
        http_code = if ($bestEndpoint) { [int](Get-ObjectPropertyValue -InputObject $bestEndpoint -Name "http_code" -Default 0) } elseif ($hostProbeResults.Count -gt 0) { [int](Get-ObjectPropertyValue -InputObject $hostProbeResults[0] -Name "http_code" -Default 0) } else { 0 }
        error = $errorText
        source = $CandidateInfo.source
        used_host_fallback = $hostFallbackAccepted
    }
}

function Get-DiscordAssetProbeCandidates {
    param(
        [string]$CurlPath,
        [int]$TimeoutSeconds = 12,
        [int]$MaxCandidates = 2
    )

    $cacheKey = "discord-asset-candidates"
    $cachedValue = Get-StrictHealthCacheEntry -Key $cacheKey
    if ($cachedValue) {
        return $cachedValue
    }

    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"
    try {
        $output = & $CurlPath "-L" "-sS" "-m" $TimeoutSeconds "--compressed" "-A" $browserUserAgent "https://discord.com/app" 2>&1
        $exitCode = $LASTEXITCODE
    } catch {
        $output = $_.Exception.Message
        $exitCode = 1
    }

    if ($exitCode -ne 0) {
        return [PSCustomObject]@{
            status = "FAIL"
            asset_urls = @()
            source = "https://discord.com/app"
            error = (($output | Out-String).Trim())
        }
    }

    $html = $output | Out-String
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $assets = New-Object System.Collections.Generic.List[string]
    foreach ($match in @([regex]::Matches($html, '(?<url>(https://discord\.com)?/assets/[^"''<>\s]+\.(?:js|css))', [Text.RegularExpressions.RegexOptions]::IgnoreCase))) {
        $assetUrl = [string]$match.Groups['url'].Value
        if ([string]::IsNullOrWhiteSpace($assetUrl)) {
            continue
        }
        if ($assetUrl.StartsWith('/')) {
            $assetUrl = "https://discord.com$assetUrl"
        }
        if ($seen.Add($assetUrl)) {
            [void]$assets.Add($assetUrl)
        }
        if ($assets.Count -ge $MaxCandidates) {
            break
        }
    }

    if ($assets.Count -eq 0) {
        return [PSCustomObject]@{
            status = "FAIL"
            asset_urls = @()
            source = "https://discord.com/app"
            error = "�� ������� ������� Discord assets �� app shell."
        }
    }

    $payload = [PSCustomObject]@{
        status = "OK"
        asset_urls = @($assets.ToArray())
        source = "https://discord.com/app"
        error = ""
    }
    Set-StrictHealthCacheEntry -Key $cacheKey -Value $payload -TtlMinutes $script:StrictHealthCacheTtlMinutes
    return $payload
}

function Invoke-DiscordAssetMultiProbe {
    param(
        [string]$CurlPath,
        [object]$CandidateInfo,
        [int]$Attempts = 3,
        [switch]$WeakNetwork
    )

    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"
    if ($null -eq $CandidateInfo -or $CandidateInfo.status -ne "OK" -or @($CandidateInfo.asset_urls).Count -eq 0) {
        return [PSCustomObject]@{
            name = "Discord Asset"
            url = "https://discord.com/assets/"
            status = "FAIL"
            successful_attempts = 0
            total_attempts = 0
            required_successes = 1
            asset_results = @()
            last_time_ms = 0
            remote_ip = ""
            http_code = 0
            error = if ($CandidateInfo) { $CandidateInfo.error } else { "Discord asset candidates not found." }
            source = if ($CandidateInfo) { $CandidateInfo.source } else { "https://discord.com/app" }
        }
    }

    $assetResults = New-Object System.Collections.Generic.List[object]
    $assetOrdinal = 0
    foreach ($assetUrl in @($CandidateInfo.asset_urls | Select-Object -First 2)) {
        $assetOrdinal++
        $assetProbe = Invoke-StrictCurlSeries `
            -CurlPath $CurlPath `
            -Name ("Discord Asset #{0}" -f $assetOrdinal) `
            -Url $assetUrl `
            -ExtraArgs @("--compressed", "-A", $browserUserAgent) `
            -TimeoutSeconds $script:StrictDiscordAssetTimeoutSeconds `
            -Attempts $Attempts `
            -MinSuccesses (Get-RequiredStrictSuccesses -Attempts $Attempts) `
            -AcceptCodes @(200) `
            -MinDownloadBytes 2048 `
            -WeakNetwork:$WeakNetwork
        [void]$assetResults.Add($assetProbe)
        if ([string](Get-ObjectPropertyValue -InputObject $assetProbe -Name "status" -Default "FAIL") -eq "OK") {
            break
        }
    }

    $assetArray = $assetResults.ToArray()
    $passingAssets = @($assetArray | Where-Object { $_.status -eq "OK" })
    $bestAsset = @($assetArray | Sort-Object @{ Expression = "successful_attempts"; Descending = $true }, @{ Expression = "size_download"; Descending = $true } | Select-Object -First 1)[0]

    return [PSCustomObject]@{
        name = "Discord Asset"
        url = if ($bestAsset) { $bestAsset.url } else { "https://discord.com/assets/" }
        status = if ($passingAssets.Count -gt 0) { "OK" } else { "FAIL" }
        successful_attempts = if ($passingAssets.Count -gt 0) { [int](Get-ObjectPropertyValue -InputObject $passingAssets[0] -Name "successful_attempts" -Default 0) } else { 0 }
        total_attempts = if ($bestAsset) { [int](Get-ObjectPropertyValue -InputObject $bestAsset -Name "total_attempts" -Default 0) } else { 0 }
        required_successes = Get-RequiredStrictSuccesses -Attempts $Attempts
        asset_results = $assetArray
        last_time_ms = if ($bestAsset) { [int](Get-ObjectPropertyValue -InputObject $bestAsset -Name "last_time_ms" -Default 0) } else { 0 }
        remote_ip = if ($bestAsset) { [string](Get-ObjectPropertyValue -InputObject $bestAsset -Name "remote_ip" -Default "") } else { "" }
        http_code = if ($bestAsset) { [int](Get-ObjectPropertyValue -InputObject $bestAsset -Name "http_code" -Default 0) } else { 0 }
        error = if ($passingAssets.Count -gt 0) { "" } elseif ($bestAsset) { [string](Get-ObjectPropertyValue -InputObject $bestAsset -Name "error" -Default "") } else { [string](Get-ObjectPropertyValue -InputObject $CandidateInfo -Name "error" -Default "") }
        source = $CandidateInfo.source
    }
}

function Get-HealthDisplayStatus {
    param([string]$Status)

    if ($Status -eq "WORK") {
        return "��������"
    }

    return "�� ��������"
}

function Get-HealthFailureReasons {
    param([object]$Report)

    if ($null -ne $Report -and [string](Get-ObjectPropertyValue -InputObject $Report -Name "overall_status" -Default "") -eq "WORK") {
        return @()
    }

    $reasons = New-Object System.Collections.Generic.List[string]
    $networkOnly = [bool](Get-ObjectPropertyValue -InputObject $Report -Name "network_only" -Default $false)

    if ((-not $networkOnly) -and (-not $Report.process_running)) {
        [void]$reasons.Add("������� ������ winws.exe �� ��������� � ������� ���������.")
    }
    if ((-not $networkOnly) -and $Report.expect_service -and -not $Report.service_running) {
        [void]$reasons.Add("������ zapret �� ��������.")
    }
    if ($Report.level1.dns.status -eq "FAIL") {
        [void]$reasons.Add("������� DNS-������ �� ��������. ��������� ����������, DNS � ��������� ����.")
    }
    if ($Report.level1.tcp_ipv4.status -eq "FAIL") {
        [void]$reasons.Add("������� TCP-���������� �� IPv4 �� ��������.")
    }
    if ($Report.cloudflare.status -eq "FAIL") {
        [void]$reasons.Add("����������� HTTPS/TLS �� Cloudflare 1.1.1.1 �� ��������.")
    }
    if (($Report.discord.api.status -eq "FAIL") -and ($Report.google.status -eq "OK")) {
        [void]$reasons.Add("Discord ������� �������� �� ����� ����. ������ �� ��������������� ������� � DPI.")
    }
    if ($Report.discord.transport.status -eq "FAIL") {
        [void]$reasons.Add("TLS transport �� discord.com:443 �� ����������� ���������.")
    }
    $discordLowLevel = Get-ObjectPropertyValue -InputObject $Report.discord -Name "low_level" -Default $null
    $discordLowLevelStatus = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "status" -Default "")
    $discordLowLevelError = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "error" -Default "")
    if (
        ($discordLowLevelStatus -eq "FAIL") -and
        (($Report.discord.transport.status -ne "OK") -or ($Report.discord.app.status -ne "OK") -or ($Report.discord.gateway.status -ne "OK")) -and
        (-not [string]::IsNullOrWhiteSpace($discordLowLevelError))
    ) {
        [void]$reasons.Add("�������������� probe discord.com:443 ��������: {0}" -f $discordLowLevelError)
    }
    if (($Report.discord.api.status -eq "OK") -and ($Report.discord.app.status -eq "FAIL")) {
        [void]$reasons.Add("Discord API ��������, �� web/app-������ Discord �� ����������� ���������.")
    }
    if ($Report.discord.gateway.status -eq "FAIL") {
        [void]$reasons.Add("gateway.discord.gg �� �������� TLS/WebSocket handshake.")
    }
    if (($Report.discord.api.status -eq "FAIL") -and ($Report.discord.gateway.status -eq "FAIL") -and ($Report.google.status -eq "OK")) {
        [void]$reasons.Add("���� �������� ������������ TLS DPI �� Discord.")
    }
    if ($reasons.Count -eq 0) {
        [void]$reasons.Add("����������� �������� �� ������. ������� �� ��������� �������.")
    }

    return @($reasons)
}

function Get-HealthSoftSignals {
    param([object]$Report)

    $signals = New-Object System.Collections.Generic.List[string]
    if ($null -eq $Report) {
        return @()
    }

    if ($Report.youtube.web.status -eq "FAIL") {
        [void]$signals.Add("YouTube Web �� ����������� client-like probe. ��� �� hard-fail, �� �������� ��������������� ����� ��������� � ��������.")
    } elseif (($Report.youtube.web.status -eq "OK") -and ($Report.youtube.video.status -eq "FAIL")) {
        [void]$signals.Add("YouTube Web ��������, �� synthetic video-range probe �� ���������� real video bytes. ��� ������ �� confidence, �� �� ��������� hard-fail.")
    }

    $voice = Get-ObjectPropertyValue -InputObject $Report.discord -Name "voice" -Default $null
    $voiceUdp = Get-ObjectPropertyValue -InputObject $voice -Name "udp_probe" -Default $null
    $voiceStatus = [string](Get-ObjectPropertyValue -InputObject $voice -Name "status" -Default "")
    $voiceLatency = [int](Get-ObjectPropertyValue -InputObject $voiceUdp -Name "last_time_ms" -Default 0)
    if (($voiceStatus -eq "DEGRADED") -or ($voiceStatus -eq "UNKNOWN")) {
        [void]$signals.Add("Discord Voice/RTC �� ����������� ���������. HTTPS-����� ��������, �� UDP/voice ����� ������ 5000ms ��� reconnect.")
    } elseif (($voiceStatus -eq "OK") -and ($voiceLatency -ge 250)) {
        [void]$signals.Add("Discord Voice/RTC ��������, �� �������� UDP ���� ���������� ({0}��)." -f $voiceLatency)
    }

    $discordLowLevel = Get-ObjectPropertyValue -InputObject $Report.discord -Name "low_level" -Default $null
    $discordLowLevelStatus = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "status" -Default "")
    $discordLowLevelError = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "error" -Default "")
    if (
        ($discordLowLevelStatus -eq "FAIL") -and
        ($Report.discord.transport.status -eq "OK") -and
        ($Report.discord.app.status -eq "OK") -and
        ($Report.discord.gateway.status -eq "OK") -and
        (-not [string]::IsNullOrWhiteSpace($discordLowLevelError))
    ) {
        [void]$signals.Add("�������������� TLS probe discord.com:443 ��������, �� �������� client-like �������� Discord ��������.")
    }

    return @($signals)
}

function Invoke-ParallelProbes {
    param(
        [array]$ProbeActions,
        [object]$ProbeContext
    )

    if ($null -eq $ProbeActions -or $ProbeActions.Count -eq 0) {
        return @{}
    }

    $runspacePool = $null
    $jobs = New-Object System.Collections.Generic.List[object]

    $initScript = @"
`$script:StrictAttemptPauseMilliseconds = $($script:StrictAttemptPauseMilliseconds)
`$script:StrictHealthAttempts = $($script:StrictHealthAttempts)
`$script:StrictMinDiscordAppBytes = $($script:StrictMinDiscordAppBytes)
`$script:StrictMinDiscordTransportBytes = $($script:StrictMinDiscordTransportBytes)
`$script:CancelRequested = `$false
"@

    $funcs = @(
        "Invoke-StrictCurlSeries",
        "Invoke-CurlDetailedProbe",
        "Get-RequiredStrictSuccesses",
        "Get-AdaptiveTimeoutValue",
        "Write-RuntimeStatus",
        "Write-ProbeAttemptLine",
        "Assert-NotCancelled",
        "Get-GxStrictProbeFailureReason",
        "Write-LogPanelLine",
        "Add-LogLine",
        "Get-ObjectPropertyValue",
        "Test-CancelRequested",
        "Invoke-DiscordTransportProbe",
        "Invoke-StrictWebSocketSeries",
        "Test-WebSocketHandshake",
        "Get-WebSocketHandshakeFailureReason",
        "Write-WebSocketAttemptLine",
        "Ensure-LogPanel",
        "Get-GxInnerWidth",
        "Get-GxViewportWidth",
        "Get-GxBadgeColor",
        "Format-GxFitText",
        "Write-JsonFile",
        "New-StrictProbeFailureResult"
    )
    foreach ($f in $funcs) {
        if (Get-Command $f -ErrorAction SilentlyContinue) {
            $initScript += "`r`nfunction $f { $((Get-Command $f).ScriptBlock) }"
        }
    }

    $initScript += @"
`r`nfunction Write-RuntimeStatus { }
function Set-ScenarioProgress { }
"@

    try {
        $runspacePool = [runspacefactory]::CreateRunspacePool(1, [Math]::Max(1, $ProbeActions.Count))
        $runspacePool.Open()

        foreach ($probe in $ProbeActions) {
            $sb = [scriptblock]::Create(@"
            param(`$action, `$context)
            $initScript
            & `$action `$context
"@)

            $ps = [powershell]::Create().AddScript($sb).AddArgument($probe.Action).AddArgument($ProbeContext)
            $ps.RunspacePool = $runspacePool

            [void]$jobs.Add([PSCustomObject]@{
                PowerShell = $ps
                AsyncResult = $ps.BeginInvoke()
                Name = $probe.Name
            })
        }

        $completedCount = 0
        while ($completedCount -lt $jobs.Count) {
            if (Get-Command Test-CancelRequested -ErrorAction SilentlyContinue) {
                if (Test-CancelRequested) {
                    foreach ($job in $jobs) {
                        try { $job.PowerShell.Stop() } catch {}
                    }
                    throw "�������� ����������� �������������."
                }
            }

            $completedCount = 0
            foreach ($job in $jobs) {
                if ($job.AsyncResult.IsCompleted) {
                    $completedCount++
                }
            }
            if ($completedCount -lt $jobs.Count) {
                Start-Sleep -Milliseconds 100
            }
        }

        $results = @{}
        foreach ($job in $jobs) {
            try {
                $res = $job.PowerShell.EndInvoke($job.AsyncResult)
                if ($res -and $res.Count -gt 0) {
                    $results[$job.Name] = $res[0]
                } else {
                    $results[$job.Name] = New-StrictProbeFailureResult -Name $job.Name -Url "" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts 0
                }
            } catch {
                Write-Warning ("������ ��� ������������ ������� {0}: {1}: {2}" -f $job.Name, $_.Exception.GetType().FullName, $_.Exception.Message)
                $results[$job.Name] = New-StrictProbeFailureResult -Name $job.Name -Url "" -Exception $_.Exception -Attempts 0
            } finally {
                $job.PowerShell.Dispose()
            }
        }

        return $results
    } catch {
        $parallelError = $_.Exception
        Write-Warning ("������������ ������ probe'�� �� ���������, ������������ �� ���������������� �����: {0}: {1}" -f $parallelError.GetType().FullName, $parallelError.Message)
        foreach ($job in $jobs) {
            try {
                $job.PowerShell.Stop()
            } catch {
            }
        }

        $results = @{}
        foreach ($probe in $ProbeActions) {
            try {
                $results[$probe.Name] = & $probe.Action $ProbeContext
            } catch {
                Write-Warning ("���������������� fallback probe {0} ���������� � �������: {1}: {2}" -f $probe.Name, $_.Exception.GetType().FullName, $_.Exception.Message)
                $results[$probe.Name] = New-StrictProbeFailureResult -Name $probe.Name -Url "" -Exception $_.Exception -Attempts 0
            }
        }

        return $results
    } finally {
        foreach ($job in $jobs) {
            try { $job.PowerShell.Dispose() } catch {}
        }
        if ($runspacePool) {
            try { $runspacePool.Close() } catch {}
            try { $runspacePool.Dispose() } catch {}
        }
    }
}

function Invoke-RealHealthCheck {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [bool]$ExpectService = $true,
        [switch]$QuickMode,
        [switch]$FastPathMode,
        [switch]$NetworkOnly
    )

    $serviceOk = $false
    $processOk = @((Get-Process -Name "winws" -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*\\GXBRIEL_ZAPRET\\core\\winws.exe" -or $_.ProcessName -eq "winws" })).Count -gt 0
    $autostartOk = $false
    $maintenanceOk = Get-MaintenanceTaskEnabled
    $voiceHostsOk = Test-DiscordVoiceHostsApplied

    try {
        $service = Get-Service -Name "zapret" -ErrorAction Stop
        $serviceOk = ($service.Status -eq "Running")
        try {
            $autostartOk = ((Get-ItemProperty -Path "HKLM:\System\CurrentControlSet\Services\zapret" -Name "Start" -ErrorAction Stop).Start -eq 2)
        } catch {
        }
    } catch {
        $serviceOk = $false
    }

    $attempts = if ($FastPathMode) { 1 } elseif ($QuickMode) { 2 } else { $script:StrictHealthAttempts }
    $requiredSuccesses = Get-RequiredStrictSuccesses -Attempts $attempts
    $tcpReport = Invoke-GxTestEngine `
        -ConfigName $(if ($NetworkOnly) { "baseline" } else { "runtime" }) `
        -Attempts $attempts `
        -RequiredSuccesses $requiredSuccesses `
        -TimeoutMilliseconds $(if ($FastPathMode) { 1800 } elseif ($QuickMode) { 2200 } else { 2500 })

    $report = [PSCustomObject]@{
        checked_at = $tcpReport.checked_at
        expect_service = $ExpectService
        network_only = $NetworkOnly.IsPresent
        service_running = $serviceOk
        process_running = $processOk
        autostart_enabled = $autostartOk
        maintenance_enabled = $maintenanceOk
        voice_hosts_applied = $voiceHostsOk
        passed_targets = $tcpReport.passed_targets
        total_targets = $tcpReport.total_targets
        critical_targets_passed = $tcpReport.critical_targets_passed
        critical_targets_total = $tcpReport.critical_targets_total
        health_ok = $tcpReport.health_ok
        health_full = $tcpReport.health_full
        health_degraded = $false
        overall_status = $tcpReport.overall_status
        display_status = $tcpReport.display_status
        confidence_score = $(if ($tcpReport.overall_status -eq "WORK") { 100 } else { 0 })
        failed_targets = @($tcpReport.failed_targets)
        targets = @($tcpReport.targets)
        level1 = $tcpReport.level1
        discord = $tcpReport.discord
        youtube = $tcpReport.youtube
        transport_layer = [PSCustomObject]@{
            dns = $tcpReport.level1.dns
            tcp_ipv4 = $tcpReport.level1.tcp_ipv4
            discord_transport = $tcpReport.discord.transport
        }
        usability_layer = [PSCustomObject]@{
            discord_app = $tcpReport.discord.app
            discord_api = $tcpReport.discord.api
            youtube_web = $tcpReport.youtube.web
        }
        cloudflare = $tcpReport.cloudflare
        google = $tcpReport.google
        method = $tcpReport.method
        reason = $tcpReport.reason
    }

    $report | Add-Member -NotePropertyName why_not_working -NotePropertyValue @(Get-HealthFailureReasons -Report $report) -Force
    $report | Add-Member -NotePropertyName soft_signals -NotePropertyValue @() -Force

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        Write-JsonFile -Path (Join-Path $StatePath "last-health.json") -Payload $report
    }

    return $report

    $dnsChecks = @(
        (Test-DnsLookup -HostName "discord.com"),
        (Test-DnsLookup -HostName "www.youtube.com"),
        (Test-DnsLookup -HostName "redirector.googlevideo.com")
    )
    $tcpChecks = @(
        (Test-TcpEndpoint -HostName "discord.com" -Port 443 -Family IPv4),
        (Test-TcpEndpoint -HostName "www.youtube.com" -Port 443 -Family IPv4),
        (Test-TcpEndpoint -HostName "1.1.1.1" -Port 443 -Family IPv4)
    )

    $level1Dns = [PSCustomObject]@{
        status = if ((@($dnsChecks | Where-Object { $_.status -eq "OK" }).Count -eq $dnsChecks.Count)) { "OK" } else { "FAIL" }
        checks = @($dnsChecks)
    }
    $level1Tcp4 = [PSCustomObject]@{
        status = if ((@($tcpChecks | Where-Object { $_.status -eq "OK" }).Count -eq $tcpChecks.Count)) { "OK" } else { "FAIL" }
        checks = @($tcpChecks)
    }

    $attempts = if ($FastPathMode) { 1 } elseif ($QuickMode) { 2 } else { $script:StrictHealthAttempts }
    $requiredSuccesses = Get-RequiredStrictSuccesses -Attempts $attempts
    $weakNetwork = ($level1Tcp4.status -ne "OK")
    $wsTimeout = if ($FastPathMode) { 3 } elseif ($QuickMode) { 4 } else { 6 }
    $videoSourceTimeout = if ($FastPathMode) { 0 } elseif ($QuickMode) { 8 } else { 10 }
    $browserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0 Safari/537.36"
    $probeContext = [PSCustomObject]@{
        CurlPath = $CurlPath
        Attempts = $attempts
        RequiredSuccesses = $requiredSuccesses
        WeakNetwork = $weakNetwork
        BrowserUserAgent = $browserUserAgent
        WsTimeout = $wsTimeout
    }

    # --- Wave 1 (Tier-1 Probes in Parallel) ---
    $wave1Specs = @(
        @{
            Name = "Cloudflare Trace"
            Action = {
                param($Context)
                try {
                    Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Cloudflare Trace" -Url "https://1.1.1.1/cdn-cgi/trace" -ExtraArgs @("-k") -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(200) -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Cloudflare Trace" -Url "https://1.1.1.1/cdn-cgi/trace" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        },
        @{
            Name = "Google 204"
            Action = {
                param($Context)
                try {
                    Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Google 204" -Url "https://www.google.com/generate_204" -ExtraArgs @() -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(204) -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Google 204" -Url "https://www.google.com/generate_204" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        },
        @{
            Name = "Discord TLS Transport"
            Action = {
                param($Context)
                try {
                    Invoke-DiscordTransportProbe -CurlPath $Context.CurlPath -TimeoutSeconds 6 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Discord TLS Transport" -Url "https://discord.com/" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        },
        @{
            Name = "YouTube Web"
            Action = {
                param($Context)
                try {
                    Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "YouTube Web" -Url "https://www.youtube.com/generate_204" -ExtraArgs @() -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(204) -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "YouTube Web" -Url "https://www.youtube.com/generate_204" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        }
    )

    $wave1Results = Invoke-ParallelProbes -ProbeActions $wave1Specs -ProbeContext $probeContext
    
    $cloudflare = $wave1Results["Cloudflare Trace"]
    if ($null -eq $cloudflare) {
        $cloudflare = New-StrictProbeFailureResult -Name "Cloudflare Trace" -Url "https://1.1.1.1/cdn-cgi/trace" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
    }
    $google204 = $wave1Results["Google 204"]
    if ($null -eq $google204) {
        $google204 = New-StrictProbeFailureResult -Name "Google 204" -Url "https://www.google.com/generate_204" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
    }
    $discordTransport = $wave1Results["Discord TLS Transport"]
    if ($null -eq $discordTransport) {
        $discordTransport = New-StrictProbeFailureResult -Name "Discord TLS Transport" -Url "https://discord.com/" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
    }
    $youtubeWeb = $wave1Results["YouTube Web"]
    if ($null -eq $youtubeWeb) {
        $youtubeWeb = New-StrictProbeFailureResult -Name "YouTube Web" -Url "https://www.youtube.com/generate_204" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
    }

    $discordLowLevel = if ($FastPathMode) {
        [PSCustomObject]@{
            status = "UNKNOWN"
            error = "���������: fast-path smoke-check."
            last_time_ms = 0
            remote_ip = ""
            host = "discord.com"
            port = 443
        }
    } else {
        Test-TlsTransportProbe -HostName "discord.com" -Port 443 -TimeoutMilliseconds $(if ($QuickMode) { 2200 } else { 3000 })
    }

    # --- Wave 2 (Tier-2 Probes in Parallel) ---
    if ($discordTransport.status -eq "OK") {
        $wave2Specs = New-Object System.Collections.Generic.List[object]
        
        [void]$wave2Specs.Add(@{
            Name = "Discord App"
            Action = {
                param($Context)
                try {
                    Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Discord App" -Url "https://discord.com/app" -ExtraArgs @("--compressed", "-A", $Context.BrowserUserAgent) -TimeoutSeconds 12 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(200) -MinDownloadBytes $script:StrictMinDiscordAppBytes -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Discord App" -Url "https://discord.com/app" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        })
        
        if (-not $FastPathMode) {
            [void]$wave2Specs.Add(@{
                Name = "Discord API"
                Action = {
                    param($Context)
                    try {
                        Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Discord API" -Url "https://discord.com/api/v9/experiments" -ExtraArgs @() -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(200, 204) -WeakNetwork:$($Context.WeakNetwork)
                    } catch {
                        New-StrictProbeFailureResult -Name "Discord API" -Url "https://discord.com/api/v9/experiments" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                    }
                }
            })
            [void]$wave2Specs.Add(@{
                Name = "Discord CDN"
                Action = {
                    param($Context)
                    try {
                        Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -ExtraArgs @() -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptCodes @(200) -WeakNetwork:$($Context.WeakNetwork)
                    } catch {
                        New-StrictProbeFailureResult -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                    }
                }
            })
        }
        
        [void]$wave2Specs.Add(@{
            Name = "Discord Gateway TLS"
            Action = {
                param($Context)
                try {
                    Invoke-StrictCurlSeries -CurlPath $Context.CurlPath -Name "Discord Gateway TLS" -Url "https://gateway.discord.gg/?v=9&encoding=json" -ExtraArgs @() -TimeoutSeconds 8 -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -AcceptAnyHttpResponse -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Discord Gateway TLS" -Url "https://gateway.discord.gg/?v=9&encoding=json" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        })
        
        [void]$wave2Specs.Add(@{
            Name = "Discord Gateway WS"
            Action = {
                param($Context)
                try {
                    Invoke-StrictWebSocketSeries -Uri "wss://gateway.discord.gg/?v=9&encoding=json" -TimeoutSeconds $Context.WsTimeout -Attempts $Context.Attempts -MinSuccesses $Context.RequiredSuccesses -WeakNetwork:$($Context.WeakNetwork)
                } catch {
                    New-StrictProbeFailureResult -Name "Discord Gateway WS" -Url "wss://gateway.discord.gg/?v=9&encoding=json" -Exception $_.Exception -Attempts $Context.Attempts -RequiredSuccesses $Context.RequiredSuccesses
                }
            }
        })
        
        $wave2Results = Invoke-ParallelProbes -ProbeActions $wave2Specs.ToArray() -ProbeContext $probeContext
        
        $discordApp = $wave2Results["Discord App"]
        if ($null -eq $discordApp) {
            $discordApp = New-StrictProbeFailureResult -Name "Discord App" -Url "https://discord.com/app" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
        }
        
        if ($FastPathMode) {
            $discordApi = New-StrictSkippedResult -Name "Discord API" -Url "https://discord.com/api/v9/experiments" -Reason "���������: fast-path smoke-check."
            $discordAssetCandidates = [PSCustomObject]@{ status = "UNKNOWN"; asset_urls = @(); source = "https://discord.com/app"; error = "���������: fast-path smoke-check." }
            $discordAsset = New-StrictSkippedResult -Name "Discord Asset" -Url "https://discord.com/assets/" -Reason "���������: fast-path smoke-check."
            $discordCdn = New-StrictSkippedResult -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -Reason "���������: fast-path smoke-check."
        } else {
            $discordApi = $wave2Results["Discord API"]
            if ($null -eq $discordApi) {
                $discordApi = New-StrictProbeFailureResult -Name "Discord API" -Url "https://discord.com/api/v9/experiments" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
            }
            if ($discordApp.status -eq "OK") {
                $discordAssetCandidates = Get-DiscordAssetProbeCandidates -CurlPath $CurlPath -TimeoutSeconds $script:StrictDiscordAssetTimeoutSeconds -MaxCandidates 2
                $discordAsset = Invoke-DiscordAssetMultiProbe -CurlPath $CurlPath -CandidateInfo $discordAssetCandidates -Attempts $attempts -WeakNetwork:$weakNetwork
            } else {
                $discordAssetCandidates = [PSCustomObject]@{ status = "FAIL"; asset_urls = @(); source = "https://discord.com/app"; error = "���������: Discord App �� ������ strict-check." }
                $discordAsset = New-StrictSkippedResult -Name "Discord Asset" -Url "https://discord.com/assets/" -Reason "���������: Discord App �� ������ strict-check."
            }
            $discordCdn = $wave2Results["Discord CDN"]
            if ($null -eq $discordCdn) {
                $discordCdn = New-StrictProbeFailureResult -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
            }
        }
        $discordGatewayTls = $wave2Results["Discord Gateway TLS"]
        if ($null -eq $discordGatewayTls) {
            $discordGatewayTls = New-StrictProbeFailureResult -Name "Discord Gateway TLS" -Url "https://gateway.discord.gg/?v=9&encoding=json" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
        }
        $discordGatewayWs = $wave2Results["Discord Gateway WS"]
        if ($null -eq $discordGatewayWs) {
            $discordGatewayWs = New-StrictProbeFailureResult -Name "Discord Gateway WebSocket" -Url "wss://gateway.discord.gg/?v=9&encoding=json" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
        }
    } else {
        $transportSkipReason = "���������: transport gate Discord �� �������."
        $discordApi = New-StrictSkippedResult -Name "Discord API" -Url "https://discord.com/api/v9/experiments" -Reason $transportSkipReason
        $discordApp = New-StrictSkippedResult -Name "Discord App" -Url "https://discord.com/app" -Reason $transportSkipReason
        $discordAssetCandidates = [PSCustomObject]@{ status = "FAIL"; asset_urls = @(); source = "https://discord.com/app"; error = $transportSkipReason }
        $discordAsset = New-StrictSkippedResult -Name "Discord Asset" -Url "https://discord.com/assets/" -Reason $transportSkipReason
        $discordCdn = New-StrictSkippedResult -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -Reason $transportSkipReason
        $discordGatewayTls = New-StrictSkippedResult -Name "Discord Gateway TLS" -Url "https://gateway.discord.gg/?v=9&encoding=json" -Reason $transportSkipReason
        $discordGatewayWs = [PSCustomObject]@{
            name = "Discord Gateway WebSocket"
            url = "wss://gateway.discord.gg/?v=9&encoding=json"
            status = "FAIL"
            successful_attempts = 0
            total_attempts = 0
            planned_attempts = 0
            required_successes = $requiredSuccesses
            error = $transportSkipReason
            last_time_ms = 0
            attempts = @()
            skipped = $true
        }
    }
    $discordVoiceDns = Test-DnsLookup -HostName "stun.discord.media"
    $discordVoiceUdp = if ($FastPathMode) {
        [PSCustomObject]@{
            name = "Discord Voice UDP"
            host = "stun.discord.media"
            port = 3478
            status = "UNKNOWN"
            successful_attempts = 0
            total_attempts = 0
            remote_ip = ""
            last_time_ms = 0
            error = "���������: fast-path smoke-check."
            attempts = @()
        }
    } elseif ($discordVoiceDns.status -eq "OK") {
        Test-DiscordVoiceUdpProbe -HostName "stun.discord.media" -Port 3478 -Attempts $(if ($QuickMode) { 1 } else { 2 }) -TimeoutMilliseconds $(if ($QuickMode) { 700 } else { 900 })
    } else {
        [PSCustomObject]@{
            name = "Discord Voice UDP"
            host = "stun.discord.media"
            port = 3478
            status = "FAIL"
            successful_attempts = 0
            total_attempts = 0
            remote_ip = ""
            last_time_ms = 0
            error = "���������: DNS ��� stun.discord.media �� ������."
            attempts = @()
        }
    }

    $youtubeWeb = $wave1Results["YouTube Web"]
    if ($null -eq $youtubeWeb) {
        $youtubeWeb = New-StrictProbeFailureResult -Name "YouTube Web" -Url "https://www.youtube.com/generate_204" -Exception ([System.InvalidOperationException]::new("Parallel probe returned no result.")) -Attempts $attempts -RequiredSuccesses $requiredSuccesses
    }
    if ($FastPathMode) {
        $videoSource = [PSCustomObject]@{
            status = "UNKNOWN"
            source = "https://www.youtube.com/generate_204"
            probe_urls = @()
            hosts = @()
            discovered_count = 0
            source_labels = @()
            source_attempts = @()
            source_attempt_count = 0
            error = "���������: fast-path smoke-check."
        }
        $youtubeVideo = [PSCustomObject]@{
            name = "YouTube Video Range"
            url = "https://redirector.googlevideo.com"
            status = "UNKNOWN"
            successful_attempts = 0
            total_attempts = 0
            required_successes = 0
            endpoint_results = @()
            host_probe_results = @()
            hosts = @()
            size_download = 0
            last_time_ms = 0
            remote_ip = ""
            http_code = 0
            error = "���������: fast-path smoke-check."
            source = $videoSource.source
            used_host_fallback = $false
        }
    } elseif ($youtubeWeb.status -eq "OK") {
        $videoSource = Get-YouTubeVideoProbeCandidates -CurlPath $CurlPath -TimeoutSeconds ([Math]::Min($videoSourceTimeout, $script:StrictYouTubeRangeTimeoutSeconds)) -MaxCandidates $script:StrictGoogleVideoEndpointCount
        if ($videoSource.status -eq "OK" -and @($videoSource.probe_urls).Count -gt 0) {
            $youtubeVideo = Invoke-YouTubeVideoMultiProbe -CurlPath $CurlPath -CandidateInfo $videoSource -Attempts $script:StrictYouTubeRangeAttempts -TimeoutSeconds $script:StrictYouTubeRangeTimeoutSeconds -MinDownloadBytes $script:StrictMinVideoBytes -WeakNetwork:$weakNetwork
        } else {
            $youtubeVideo = [PSCustomObject]@{
                name = "YouTube Video Range"
                url = "https://redirector.googlevideo.com"
                status = "FAIL"
                successful_attempts = 0
                total_attempts = 0
                required_successes = 1
                endpoint_results = @()
                host_probe_results = @()
                hosts = @()
                size_download = 0
                last_time_ms = 0
                remote_ip = ""
                http_code = 0
                error = $videoSource.error
                source = $videoSource.source
                used_host_fallback = $false
            }
        }
    } else {
        $videoSource = [PSCustomObject]@{
            status = "FAIL"
            source = "https://www.youtube.com/generate_204"
            probe_urls = @()
            hosts = @()
            discovered_count = 0
            source_labels = @()
            source_attempts = @()
            source_attempt_count = 0
            error = "���������: YouTube Web �� ������ strict-check."
        }
        $youtubeVideo = [PSCustomObject]@{
            name = "YouTube Video Range"
            url = "https://redirector.googlevideo.com"
            status = "FAIL"
            successful_attempts = 0
            total_attempts = 0
            required_successes = 1
            endpoint_results = @()
            host_probe_results = @()
            hosts = @()
            size_download = 0
            last_time_ms = 0
            remote_ip = ""
            http_code = 0
            error = "���������: YouTube Web �� ������ strict-check."
            source = $videoSource.source
            used_host_fallback = $false
        }
    }

    $discordGateway = [PSCustomObject]@{
        status = if (($discordGatewayTls.status -eq "OK") -and ($discordGatewayWs.status -eq "OK")) { "OK" } else { "FAIL" }
        successful_attempts = [Math]::Min($discordGatewayTls.successful_attempts, $discordGatewayWs.successful_attempts)
        total_attempts = $attempts
        required_successes = $requiredSuccesses
        url = "wss://gateway.discord.gg/?v=9&encoding=json"
        tls = $discordGatewayTls
        ws = $discordGatewayWs
        error = if ($discordGatewayWs.status -ne "OK") { $discordGatewayWs.error } else { $discordGatewayTls.error }
    }

    if ($FastPathMode) {
        $targets = @(
            [PSCustomObject]@{ name = "Discord TLS Transport"; status = $discordTransport.status; critical = $false; url = "discord.com:443"; successful_attempts = $discordTransport.successful_attempts; total_attempts = $discordTransport.total_attempts; error = $discordTransport.error; latency_ms = $discordTransport.last_time_ms; remote_ip = $discordTransport.remote_ip; http_code = $discordTransport.http_code },
            [PSCustomObject]@{ name = "Discord App"; status = $discordApp.status; critical = $true; url = $discordApp.url; successful_attempts = $discordApp.successful_attempts; total_attempts = $discordApp.total_attempts; error = $discordApp.error; latency_ms = $discordApp.last_time_ms; remote_ip = $discordApp.remote_ip; http_code = $discordApp.http_code },
            [PSCustomObject]@{ name = "Discord Gateway"; status = $discordGateway.status; critical = $true; url = $discordGateway.url; successful_attempts = $discordGateway.successful_attempts; total_attempts = $discordGateway.total_attempts; error = $discordGateway.error; latency_ms = [int](Get-ObjectPropertyValue -InputObject $discordGatewayWs -Name "last_time_ms" -Default 0); remote_ip = [string](Get-ObjectPropertyValue -InputObject $discordGatewayTls -Name "remote_ip" -Default ""); http_code = [int](Get-ObjectPropertyValue -InputObject $discordGatewayTls -Name "http_code" -Default 0) },
            [PSCustomObject]@{ name = "YouTube Web"; status = $youtubeWeb.status; critical = $false; url = $youtubeWeb.url; successful_attempts = $youtubeWeb.successful_attempts; total_attempts = $youtubeWeb.total_attempts; error = $youtubeWeb.error; latency_ms = [int](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "last_time_ms" -Default 0); remote_ip = [string](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "remote_ip" -Default ""); http_code = [int](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "http_code" -Default 0) },
            [PSCustomObject]@{ name = "Cloudflare 1.1.1.1"; status = $cloudflare.status; critical = $true; url = $cloudflare.url; successful_attempts = $cloudflare.successful_attempts; total_attempts = $cloudflare.total_attempts; error = $cloudflare.error; latency_ms = $cloudflare.last_time_ms; remote_ip = $cloudflare.remote_ip; http_code = $cloudflare.http_code },
            [PSCustomObject]@{ name = "Google 204"; status = $google204.status; critical = $true; url = $google204.url; successful_attempts = $google204.successful_attempts; total_attempts = $google204.total_attempts; error = $google204.error; latency_ms = $google204.last_time_ms; remote_ip = $google204.remote_ip; http_code = $google204.http_code }
        )
    } else {
        $targets = @(
            [PSCustomObject]@{ name = "Discord TLS Transport"; status = $discordTransport.status; critical = $false; url = "discord.com:443"; successful_attempts = $discordTransport.successful_attempts; total_attempts = $discordTransport.total_attempts; error = $discordTransport.error; latency_ms = $discordTransport.last_time_ms; remote_ip = $discordTransport.remote_ip; http_code = $discordTransport.http_code },
            [PSCustomObject]@{ name = "Discord API"; status = $discordApi.status; critical = $false; url = $discordApi.url; successful_attempts = $discordApi.successful_attempts; total_attempts = $discordApi.total_attempts; error = $discordApi.error; latency_ms = $discordApi.last_time_ms; remote_ip = $discordApi.remote_ip; http_code = $discordApi.http_code },
            [PSCustomObject]@{ name = "Discord App"; status = $discordApp.status; critical = $true; url = $discordApp.url; successful_attempts = $discordApp.successful_attempts; total_attempts = $discordApp.total_attempts; error = $discordApp.error; latency_ms = $discordApp.last_time_ms; remote_ip = $discordApp.remote_ip; http_code = $discordApp.http_code },
            [PSCustomObject]@{ name = "Discord Asset"; status = $discordAsset.status; critical = $false; url = $discordAsset.url; successful_attempts = $discordAsset.successful_attempts; total_attempts = $discordAsset.total_attempts; error = $discordAsset.error; latency_ms = $discordAsset.last_time_ms; remote_ip = $discordAsset.remote_ip; http_code = $discordAsset.http_code },
            [PSCustomObject]@{ name = "Discord CDN"; status = $discordCdn.status; critical = $false; url = $discordCdn.url; successful_attempts = $discordCdn.successful_attempts; total_attempts = $discordCdn.total_attempts; error = $discordCdn.error; latency_ms = $discordCdn.last_time_ms; remote_ip = $discordCdn.remote_ip; http_code = $discordCdn.http_code },
            [PSCustomObject]@{ name = "Discord Gateway"; status = $discordGateway.status; critical = $true; url = $discordGateway.url; successful_attempts = $discordGateway.successful_attempts; total_attempts = $discordGateway.total_attempts; error = $discordGateway.error; latency_ms = [int](Get-ObjectPropertyValue -InputObject $discordGatewayWs -Name "last_time_ms" -Default 0); remote_ip = [string](Get-ObjectPropertyValue -InputObject $discordGatewayTls -Name "remote_ip" -Default ""); http_code = [int](Get-ObjectPropertyValue -InputObject $discordGatewayTls -Name "http_code" -Default 0) },
            [PSCustomObject]@{ name = "YouTube Web"; status = $youtubeWeb.status; critical = $false; url = $youtubeWeb.url; successful_attempts = $youtubeWeb.successful_attempts; total_attempts = $youtubeWeb.total_attempts; error = $youtubeWeb.error; latency_ms = [int](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "last_time_ms" -Default 0); remote_ip = [string](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "remote_ip" -Default ""); http_code = [int](Get-ObjectPropertyValue -InputObject $youtubeWeb -Name "http_code" -Default 0) },
            [PSCustomObject]@{ name = "YouTube Video Range"; status = $youtubeVideo.status; critical = $false; url = $youtubeVideo.url; successful_attempts = $youtubeVideo.successful_attempts; total_attempts = $youtubeVideo.total_attempts; error = $youtubeVideo.error; latency_ms = [int](Get-ObjectPropertyValue -InputObject $youtubeVideo -Name "last_time_ms" -Default 0); remote_ip = [string](Get-ObjectPropertyValue -InputObject $youtubeVideo -Name "remote_ip" -Default ""); http_code = [int](Get-ObjectPropertyValue -InputObject $youtubeVideo -Name "http_code" -Default 0) },
            [PSCustomObject]@{ name = "Cloudflare 1.1.1.1"; status = $cloudflare.status; critical = $true; url = $cloudflare.url; successful_attempts = $cloudflare.successful_attempts; total_attempts = $cloudflare.total_attempts; error = $cloudflare.error; latency_ms = $cloudflare.last_time_ms; remote_ip = $cloudflare.remote_ip; http_code = $cloudflare.http_code },
            [PSCustomObject]@{ name = "Google 204"; status = $google204.status; critical = $true; url = $google204.url; successful_attempts = $google204.successful_attempts; total_attempts = $google204.total_attempts; error = $google204.error; latency_ms = $google204.last_time_ms; remote_ip = $google204.remote_ip; http_code = $google204.http_code }
        )
    }

    $passedTargets = @($targets | Where-Object { $_.status -eq "OK" }).Count
    $criticalTargetsPassed = @($targets | Where-Object { $_.critical -and $_.status -eq "OK" }).Count
    $criticalTargetsTotal = @($targets | Where-Object { $_.critical }).Count
    $discordStatus = if (($discordTransport.status -eq "OK") -and ($discordApp.status -eq "OK") -and ($discordGateway.status -eq "OK")) { "WORK" } else { "FAIL" }
    $youtubeStatus = if (($youtubeWeb.status -eq "OK") -or ($youtubeVideo.status -eq "OK")) { "WORK" } else { "DEGRADED" }
    $serviceUsable = (($discordStatus -eq "WORK") -or ($youtubeStatus -eq "WORK"))
    $fullTargetSetUsable = (($discordStatus -eq "WORK") -and ($youtubeStatus -eq "WORK"))

    $confidenceScore = 0
    if ($discordTransport.status -eq "OK") { $confidenceScore += 10 }
    if ($discordApi.status -eq "OK") { $confidenceScore += 8 }
    if ($discordApp.status -eq "OK") { $confidenceScore += 15 }
    if ($discordAsset.status -eq "OK") { $confidenceScore += 10 }
    if ($discordGateway.status -eq "OK") { $confidenceScore += 20 }
    if ($discordCdn.status -eq "OK") { $confidenceScore += 5 }
    if ($youtubeWeb.status -eq "OK") { $confidenceScore += 10 }
    if ($youtubeVideo.status -eq "OK") { $confidenceScore += 15 }
    if ($cloudflare.status -eq "OK") { $confidenceScore += 4 }
    if ($google204.status -eq "OK") { $confidenceScore += 3 }
    if (($discordVoiceUdp.status -ne "OK") -and ($discordStatus -eq "WORK")) {
        $confidenceScore = [Math]::Max(0, $confidenceScore - 10)
    }

    $overallStatus = "FAIL"
    if ($serviceUsable) {
        if ($NetworkOnly) {
            $overallStatus = "WORK"
        } elseif ($processOk) {
            $overallStatus = "WORK"
        }
    }
    $healthFull = ($fullTargetSetUsable -and ($processOk -or $NetworkOnly))

    $report = [PSCustomObject]@{
        checked_at = (Get-Date).ToString("s")
        expect_service = $ExpectService
        network_only = $NetworkOnly.IsPresent
        service_running = $serviceOk
        process_running = $processOk
        autostart_enabled = $autostartOk
        maintenance_enabled = $maintenanceOk
        voice_hosts_applied = $voiceHostsOk
        passed_targets = $passedTargets
        total_targets = $targets.Count
        critical_targets_passed = $criticalTargetsPassed
        critical_targets_total = $criticalTargetsTotal
        health_ok = ($overallStatus -eq "WORK")
        health_full = $healthFull
        health_degraded = (($overallStatus -eq "WORK") -and (-not $healthFull))
        overall_status = $overallStatus
        display_status = (Get-HealthDisplayStatus -Status $overallStatus)
        confidence_score = $confidenceScore
        failed_targets = @($targets | Where-Object { $_.status -ne "OK" } | ForEach-Object { $_.name })
        targets = @($targets)
        level1 = [PSCustomObject]@{
            dns = $level1Dns
            tcp_ipv4 = $level1Tcp4
        }
        discord = [PSCustomObject]@{
            status = $discordStatus
            transport = $discordTransport
            low_level = $discordLowLevel
            api = $discordApi
            app = $discordApp
            asset = $discordAsset
            cdn = $discordCdn
            gateway = $discordGateway
            gateway_tls = $discordGatewayTls
            gateway_ws = $discordGatewayWs
            voice = [PSCustomObject]@{
                status = if ($discordVoiceUdp.status -eq "OK") { "OK" } elseif ($voiceHostsOk -and $discordVoiceDns.status -eq "OK") { "DEGRADED" } else { "UNKNOWN" }
                dns = $discordVoiceDns
                udp_probe = $discordVoiceUdp
                note = "Voice/UDP ����������� ������ � best-effort ������ � �� ��������� hard-fail."
            }
        }
        youtube = [PSCustomObject]@{
            status = $youtubeStatus
            web = $youtubeWeb
            video_source = $videoSource
            video = $youtubeVideo
        }
        transport_layer = [PSCustomObject]@{
            dns = $level1Dns
            tcp_ipv4 = $level1Tcp4
            discord_transport = $discordTransport
            discord_low_level = $discordLowLevel
            discord_gateway_tls = $discordGatewayTls
            discord_gateway_ws = $discordGatewayWs
        }
        usability_layer = [PSCustomObject]@{
            discord_app = $discordApp
            discord_asset = $discordAsset
            discord_api = $discordApi
            discord_cdn = $discordCdn
            youtube_video = $youtubeVideo
            youtube_web = $youtubeWeb
        }
        cloudflare = $cloudflare
        google = $google204
    }

    $report | Add-Member -NotePropertyName why_not_working -NotePropertyValue @(Get-HealthFailureReasons -Report $report) -Force
    $report | Add-Member -NotePropertyName soft_signals -NotePropertyValue @(Get-HealthSoftSignals -Report $report) -Force

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        Write-JsonFile -Path (Join-Path $StatePath "last-health.json") -Payload $report
    }

    return $report
}

function Show-StrictHealthReport {
    param(
        [object]$Report,
        [string]$LogPath
    )

    foreach ($target in @($Report.targets)) {
        $color = if ($target.status -eq "OK") { "Green" } else { "Red" }
        $latencyFragment = if ([int](Get-ObjectPropertyValue -InputObject $target -Name "latency_ms" -Default 0) -gt 0) { (" | {0}��" -f [int]$target.latency_ms) } else { "" }
        $ipFragment = if (-not [string]::IsNullOrWhiteSpace([string](Get-ObjectPropertyValue -InputObject $target -Name "remote_ip" -Default ""))) { (" | IP {0}" -f $target.remote_ip) } else { "" }
        $httpFragment = if ([int](Get-ObjectPropertyValue -InputObject $target -Name "http_code" -Default 0) -gt 0) { (" | HTTP {0}" -f [int]$target.http_code) } else { "" }
        $line = ("[{0}] {1,-22} {2}/{3}{4}{5}{6}  {7}" -f $target.status, $target.name, $target.successful_attempts, $target.total_attempts, $latencyFragment, $httpFragment, $ipFragment, $target.url)
        Write-LogPanelLine -Text $line -Color $color
        Add-LogLine -LogPath $LogPath -Text $line
    }

    $discordLowLevel = Get-ObjectPropertyValue -InputObject $Report.discord -Name "low_level" -Default $null
    if ($discordLowLevel) {
        $diagStatus = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "status" -Default "FAIL")
        $diagLatency = [int](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "time_ms" -Default 0)
        $diagIp = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "remote_ip" -Default "")
        $diagError = [string](Get-ObjectPropertyValue -InputObject $discordLowLevel -Name "error" -Default "")
        $diagIpFragment = if ([string]::IsNullOrWhiteSpace($diagIp)) { "" } else { (" | IP {0}" -f $diagIp) }
        $diagLatencyFragment = if ($diagLatency -gt 0) { (" | {0}��" -f $diagLatency) } else { "" }
        $diagErrorFragment = if ([string]::IsNullOrWhiteSpace($diagError)) { "" } else { (" | {0}" -f $diagError) }
        $diagLine = ("[DIAG] Discord Raw TLS       {0}{1}{2}{3}  discord.com:443" -f $diagStatus, $diagLatencyFragment, $diagIpFragment, $diagErrorFragment)
        Write-LogPanelLine -Text $diagLine -Color $(if ($diagStatus -eq "OK") { "DarkGray" } else { "DarkYellow" })
        Add-LogLine -LogPath $LogPath -Text $diagLine
    }

    $discordVoice = Get-ObjectPropertyValue -InputObject $Report.discord -Name "voice" -Default $null
    $discordVoiceUdp = Get-ObjectPropertyValue -InputObject $discordVoice -Name "udp_probe" -Default $null
    if ($discordVoiceUdp) {
        $voiceStatus = [string](Get-ObjectPropertyValue -InputObject $discordVoice -Name "status" -Default "UNKNOWN")
        $voiceLatency = [int](Get-ObjectPropertyValue -InputObject $discordVoiceUdp -Name "last_time_ms" -Default 0)
        $voiceIp = [string](Get-ObjectPropertyValue -InputObject $discordVoiceUdp -Name "remote_ip" -Default "")
        $voiceError = [string](Get-ObjectPropertyValue -InputObject $discordVoiceUdp -Name "error" -Default "")
        $voiceIpFragment = if ([string]::IsNullOrWhiteSpace($voiceIp)) { "" } else { (" | IP {0}" -f $voiceIp) }
        $voiceLatencyFragment = if ($voiceLatency -gt 0) { (" | {0}��" -f $voiceLatency) } else { "" }
        $voiceErrorFragment = if ([string]::IsNullOrWhiteSpace($voiceError)) { "" } else { (" | {0}" -f $voiceError) }
        $voiceLine = ("[VOICE] Discord Voice UDP    {0}{1}{2}{3}  stun.discord.media:3478" -f $voiceStatus, $voiceLatencyFragment, $voiceIpFragment, $voiceErrorFragment)
        $voiceColor = switch ($voiceStatus) {
            "OK" { "Green" }
            "DEGRADED" { "DarkYellow" }
            default { "DarkYellow" }
        }
        Write-LogPanelLine -Text $voiceLine -Color $voiceColor
        Add-LogLine -LogPath $LogPath -Text $voiceLine
    }

    foreach ($signal in @([string[]](Get-ObjectPropertyValue -InputObject $Report -Name "soft_signals" -Default @()))) {
        if (-not [string]::IsNullOrWhiteSpace($signal)) {
            Write-LogPanelLine -Text ("[������] {0}" -f $signal) -Color Yellow
            Add-LogLine -LogPath $LogPath -Text ("SOFT SIGNAL: {0}" -f $signal)
        }
    }
}

function Run-PostInstallChecks {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [bool]$ExpectService = $true,
        [switch]$QuickMode,
        [switch]$FastPathMode
    )

    Write-Title "�������� ������"
    Write-RuntimeStatus -Status "running" -Stage "�������� ������" -Detail "�������� ������� health-check WORK/FAIL."

    $report = Invoke-RealHealthCheck -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -ExpectService:$ExpectService -QuickMode:$QuickMode -FastPathMode:$FastPathMode

    if ($report.service_running) {
        Write-Ok "������ zapret ��������."
    } elseif ($ExpectService) {
        Write-Fail "������ zapret �� ��������."
    } else {
        Write-Info "�������� ����������� ��� ������������� ������."
    }

    if ($report.process_running) {
        Write-Ok "������� winws.exe �������."
    } else {
        Write-Fail "������� winws.exe �� �������."
    }

    if ($report.autostart_enabled) {
        Write-Ok "���������� ����� ������������ �������."
    } else {
        Write-Warn "���������� ����� ������������ ��������."
    }

    if ($report.maintenance_enabled) {
        Write-Ok "���������������� ��������."
    } else {
        Write-Warn "���������������� ���������."
    }

    if ($report.voice_hosts_applied) {
        Write-Ok "Discord voice hosts ���������."
    } else {
        Write-Info "Discord Voice ���������� ��������� DNS; ����������� hosts ���������."
    }

    Write-Info ("L1 DNS IPv4    : {0}" -f $report.level1.dns.status)
    Write-Info ("L1 TCP IPv4    : {0}" -f $report.level1.tcp_ipv4.status)
    Show-StrictHealthReport -Report $report -LogPath $LogPath

    foreach ($reason in @($report.why_not_working)) {
        Write-Warn ("�������: {0}" -f $reason)
        Add-LogLine -LogPath $LogPath -Text ("WHY: {0}" -f $reason)
    }

    if ($report.overall_status -eq "WORK") {
        Write-Ok ("����: �������� ({0}/{1} �����)." -f $report.passed_targets, $report.total_targets)
    } else {
        Write-Fail ("����: �� �������� ({0}/{1} �����)." -f $report.passed_targets, $report.total_targets)
    }

    return $report
}

function Invoke-BaselineHealthCheck {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath
    )

    Write-Title "Baseline ��� ������"
    Write-Info "�������� ���� ��� ��������� ������, ����� ���� �������, ��� ��� �������� ���� �� ����."
    Reset-BypassState
    Start-Sleep -Seconds 1
    Write-Info "Baseline: ������������ ������ TCP 443 handshake, ��� ICMP ping."

    $report = Invoke-RealHealthCheck -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -ExpectService:$false -NetworkOnly
    Show-StrictHealthReport -Report $report -LogPath $LogPath

    if ($report.overall_status -eq "WORK") {
        Write-Ok "Baseline: ������� ������� ��� �������� ��� ������."
    } else {
        Write-Warn ("Baseline: ��� ������ �������� ������ {0}/{1} �����." -f $report.passed_targets, $report.total_targets)
        foreach ($reason in @($report.why_not_working)) {
            Write-Warn ("Baseline �������: {0}" -f $reason)
        }
    }

    return $report
}

function Test-ResultHealthFull {
    param([object]$Result)

    if ($null -eq $Result) {
        return $false
    }

    $overallStatus = [string](Get-ObjectPropertyValue -InputObject $Result -Name "overall_status" -Default "")
    $healthFull = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "health_full" -Default $false)
    $healthOk = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "health_ok" -Default $false)

    return ($healthFull -or $healthOk -or ($overallStatus -eq "WORK") -or ($overallStatus -eq "FULLY_WORKING"))
}

function Compare-PostCheckQuality {
    param(
        [object]$Candidate,
        [object]$Baseline
    )

    if ($null -eq $Candidate) { return -1 }
    if ($null -eq $Baseline) { return 1 }

    $candidateWork = [int](Test-ResultHealthFull -Result $Candidate)
    $baselineWork = [int](Test-ResultHealthFull -Result $Baseline)
    if ($candidateWork -gt $baselineWork) { return 1 }
    if ($candidateWork -lt $baselineWork) { return -1 }

    foreach ($property in @("confidence_score", "critical_targets_passed", "passed_targets")) {
        $candidateValue = [int](Get-ObjectPropertyValue -InputObject $Candidate -Name $property -Default 0)
        $baselineValue = [int](Get-ObjectPropertyValue -InputObject $Baseline -Name $property -Default 0)
        if ($candidateValue -gt $baselineValue) { return 1 }
        if ($candidateValue -lt $baselineValue) { return -1 }
    }

    return 0
}

function Get-ConfigBucketNameByPath {
    param(
        [string]$BundlePath,
        [string]$ConfigPath
    )

    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    if ($ConfigPath.StartsWith($repo.WorkPath, [System.StringComparison]::OrdinalIgnoreCase)) { return "work" }
    if ($ConfigPath.StartsWith($repo.BrokenPath, [System.StringComparison]::OrdinalIgnoreCase)) { return "broken" }
    if ($ConfigPath.StartsWith($repo.ArchivePath, [System.StringComparison]::OrdinalIgnoreCase)) { return "archive" }
    if ($ConfigPath.StartsWith($repo.LabPath, [System.StringComparison]::OrdinalIgnoreCase)) { return "lab" }
    if ($ConfigPath.StartsWith($repo.QuarantinePath, [System.StringComparison]::OrdinalIgnoreCase)) { return "quarantine" }
    return "external"
}

function ConvertTo-GxWorkBrokenResult {
    param([object]$Result)

    if ($null -eq $Result) { return $Result }
    $isWork = ([string](Get-ObjectPropertyValue -InputObject $Result -Name "Bucket" -Default "") -eq "work")
    $bucket = if ($isWork) { "work" } else { "broken" }
    $status = if ($isWork) { "WORK" } else { "BROKEN" }
    $unsafeReasons = @([string[]](Get-ObjectPropertyValue -InputObject $Result -Name "UnsafeReasons" -Default @()))
    $quality = if (-not $isWork) { "broken" } else { [string](Get-ObjectPropertyValue -InputObject $Result -Name "QualityClass" -Default $(if ($unsafeReasons.Count -gt 0) { "risky" } else { "balanced" })) }
    $logical = if (-not $isWork) { "broken" } else { [string](Get-ObjectPropertyValue -InputObject $Result -Name "LogicalStatus" -Default "safe_work") }
    $unverifiedRisk = if (-not $isWork -or $unsafeReasons.Count -gt 0) { "high" } else { "unknown" }

    foreach ($entry in @(
        @{ Name = "Bucket"; Value = $bucket },
        @{ Name = "WorkState"; Value = $status },
        @{ Name = "ProfileClass"; Value = $status },
        @{ Name = "QualityClass"; Value = $quality },
        @{ Name = "SelectionTier"; Value = $(if ($isWork) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "SelectionTier" -Default $quality) } else { "broken" }) },
        @{ Name = "LogicalStatus"; Value = $logical },
        @{ Name = "PhysicalBucket"; Value = $bucket },
        @{ Name = "SelectionEligible"; Value = $isWork },
        @{ Name = "Usable"; Value = $isWork },
        @{ Name = "IsWorking"; Value = $isWork },
        @{ Name = "RtcSafe"; Value = $(if ($isWork) { [bool](Get-ObjectPropertyValue -InputObject $Result -Name "RtcSafe" -Default $false) } else { $false }) },
        @{ Name = "UsabilityVerdict"; Value = $(if ($isWork) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "UsabilityVerdict" -Default "usable") } else { "broken" }) },
        @{ Name = "RecommendationClass"; Value = $(if ($isWork) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "RecommendationClass" -Default "work") } else { "broken" }) },
        @{ Name = "DiscordUsable"; Value = $(if ($isWork) { [bool](Get-ObjectPropertyValue -InputObject $Result -Name "DiscordUsable" -Default $true) } else { $false }) },
        @{ Name = "YoutubeUsable"; Value = $(if ($isWork) { [bool](Get-ObjectPropertyValue -InputObject $Result -Name "YoutubeUsable" -Default $true) } else { $false }) },
        @{ Name = "UniversalUsable"; Value = $(if ($isWork) { [bool](Get-ObjectPropertyValue -InputObject $Result -Name "UniversalUsable" -Default $true) } else { $false }) },
        @{ Name = "LeagueSafe"; Value = $(if ($isWork) { [bool](Get-ObjectPropertyValue -InputObject $Result -Name "LeagueSafe" -Default $false) } else { $false }) },
        @{ Name = "RtcRisk"; Value = $(if ($isWork) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "RtcRisk" -Default $unverifiedRisk) } else { "high" }) },
        @{ Name = "GameRisk"; Value = $(if ($isWork) { [string](Get-ObjectPropertyValue -InputObject $Result -Name "GameRisk" -Default $unverifiedRisk) } else { "high" }) }
    )) {
        $Result | Add-Member -NotePropertyName $entry.Name -NotePropertyValue $entry.Value -Force
    }
    if ($Result.Config) {
        $Result.Config | Add-Member -NotePropertyName Tier -NotePropertyValue $bucket -Force
    }
    return $Result
}

function Move-ConfigToBucket {
    param(
        [string]$BundlePath,
        [string]$ConfigPath,
        [ValidateSet("work", "broken", "archive", "lab", "quarantine")]
        [string]$Bucket,
        [switch]$Quiet
    )

    $Bucket = if ($Bucket -eq "work") { "work" } else { "broken" }
    $currentFullPath = (Get-Item -LiteralPath $ConfigPath).FullName
    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    $targetDirectory = switch ($Bucket) {
        "work" { $repo.WorkPath }
        "broken" { $repo.BrokenPath }
        "archive" { $repo.ArchivePath }
        "lab" { $repo.LabPath }
        "quarantine" { $repo.QuarantinePath }
    }
    if (-not (Test-Path -LiteralPath $targetDirectory)) {
        [void](New-Item -ItemType Directory -Path $targetDirectory -Force)
    }

    if ($currentFullPath.StartsWith($targetDirectory, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $currentFullPath
    }

    $destination = Join-Path $targetDirectory ([IO.Path]::GetFileName($currentFullPath))
    if (Test-Path -LiteralPath $destination) {
        $stem = [IO.Path]::GetFileNameWithoutExtension($currentFullPath)
        $ext = [IO.Path]::GetExtension($currentFullPath)
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
        $counter = 1
        do {
            $destination = Join-Path $targetDirectory ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
            $counter++
        } while (Test-Path -LiteralPath $destination)
        if (-not $Quiet) {
            Write-Info ("MOVE: ��� ��� ���� � {0}; �������� ��� �����, ����� ����: {1}" -f $Bucket.ToUpperInvariant(), ([IO.Path]::GetFileName($destination)))
        }
    }

    Move-Item -LiteralPath $currentFullPath -Destination $destination -Force
    if (-not $Quiet) {
        Write-Info ("MOVE: {0} -> {1}" -f ([IO.Path]::GetFileName($destination)), $Bucket.ToUpperInvariant())
    }
    return (Get-Item -LiteralPath $destination).FullName
}

function Move-ConfigGroupToBucket {
    param(
        [string]$BundlePath,
        [object]$Config,
        [ValidateSet("work", "broken", "archive", "lab", "quarantine")]
        [string]$Bucket,
        [switch]$Quiet
    )

    $Bucket = if ($Bucket -eq "work") { "work" } else { "broken" }
    $paths = New-Object System.Collections.Generic.List[string]
    if ($Config -and -not [string]::IsNullOrWhiteSpace([string]$Config.Path)) {
        [void]$paths.Add([string]$Config.Path)
    }
    foreach ($duplicatePath in @([string[]](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicatePaths" -Default @()))) {
        if (-not [string]::IsNullOrWhiteSpace($duplicatePath)) {
            [void]$paths.Add($duplicatePath)
        }
    }

    $seen = @{}
    $finalPaths = New-Object System.Collections.Generic.List[string]
    foreach ($path in @($paths.ToArray())) {
        if ([string]::IsNullOrWhiteSpace($path)) {
            continue
        }
        $fullPath = $path
        try {
            $fullPath = (Get-Item -LiteralPath $path -ErrorAction Stop).FullName
        } catch {
            continue
        }

        if ($seen.ContainsKey($fullPath.ToLowerInvariant())) {
            continue
        }
        $seen[$fullPath.ToLowerInvariant()] = $true
        [void]$finalPaths.Add((Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $fullPath -Bucket $Bucket -Quiet:$Quiet))
    }

    return [PSCustomObject]@{
        PrimaryPath = if ($finalPaths.Count -gt 0) { $finalPaths[0] } else { [string]$Config.Path }
        DuplicatePaths = if ($finalPaths.Count -gt 1) { @($finalPaths | Select-Object -Skip 1) } else { @() }
        TotalMoved = $finalPaths.Count
    }
}

function Reset-WorkConfigsToArchive {
    param([string]$BundlePath)

    $repo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    $movedFiles = New-Object System.Collections.Generic.List[string]
    $sourceDirectories = @(
        @{ Path = $repo.WorkPath; Bucket = "work" }
    )

    if (-not (Test-Path -LiteralPath $repo.WorkPath)) {
        return [PSCustomObject]@{
            MovedCount = 0
            MovedFiles = @()
        }
    }

    foreach ($sourceDirectory in @($sourceDirectories)) {
        if (-not (Test-Path -LiteralPath $sourceDirectory.Path)) {
            continue
        }

        foreach ($file in @(Get-ChildItem -LiteralPath $sourceDirectory.Path -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
            $destination = Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $file.FullName -Bucket "archive"
            [void]$movedFiles.Add(("{0}: {1} -> {2}" -f $sourceDirectory.Bucket, $file.Name, [IO.Path]::GetFileName($destination)))
        }
    }

    return [PSCustomObject]@{
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
    }
}

function Reset-AllProfilesToArchive {
    param([string]$BundlePath)

    $repo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath -SkipUnsafeClassification
    $movedFiles = New-Object System.Collections.Generic.List[string]
    $removedFiles = New-Object System.Collections.Generic.List[string]

    foreach ($strayPath in @(
        (Join-Path $repo.WorkPath "service.bat"),
        (Join-Path $repo.ArchivePath "service.bat"),
        (Join-Path $repo.LabPath "service.bat"),
        (Join-Path $repo.QuarantinePath "service.bat"),
        (Join-Path $repo.LegacyArchivePath "service.bat"),
        (Join-Path $repo.LegacyPath "service.bat")
    )) {
        if (Test-Path -LiteralPath $strayPath) {
            try {
                Remove-Item -LiteralPath $strayPath -Force -ErrorAction Stop
                [void]$removedFiles.Add(([IO.Path]::GetFileName($strayPath)))
            } catch {
            }
        }
    }

    foreach ($directoryPath in @($repo.PreConfigsRoot, $repo.WorkPath, $repo.ArchivePath, $repo.LabPath, $repo.QuarantinePath, $repo.LegacyArchivePath, $repo.LegacyPath)) {
        if (-not (Test-Path -LiteralPath $directoryPath)) {
            continue
        }

        foreach ($file in @(Get-ChildItem -LiteralPath $directoryPath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
            if ($file.Name -ieq "service.bat") {
                continue
            }

            $bucket = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $file.FullName
            if ($bucket -eq "archive") {
                continue
            }

            $destination = Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $file.FullName -Bucket "archive"
            [void]$movedFiles.Add(("{0}: {1} -> {2}" -f $bucket, $file.Name, [IO.Path]::GetFileName($destination)))
        }
    }

    $dedupe = Remove-ObviousDuplicateConfigs -BundlePath $BundlePath -DirectoryPath $repo.ArchivePath
    foreach ($removedFile in @($dedupe.RemovedFiles)) {
        [void]$removedFiles.Add($removedFile)
    }

    return [PSCustomObject]@{
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
        RemovedCount = $removedFiles.Count
        RemovedFiles = @($removedFiles)
    }
}

function Test-HealthReportMeltdown {
    param([object]$Report)

    if ($null -eq $Report) {
        return $true
    }

    $allCriticalFailed = ([int](Get-ObjectPropertyValue -InputObject $Report -Name "critical_targets_passed" -Default 0) -eq 0)
    $dnsFailed = ([string](Get-ObjectPropertyValue -InputObject $Report.level1.dns -Name "status" -Default "FAIL") -eq "FAIL")
    $tcpFailed = ([string](Get-ObjectPropertyValue -InputObject $Report.level1.tcp_ipv4 -Name "status" -Default "FAIL") -eq "FAIL")
    $cloudflareFailed = ([string](Get-ObjectPropertyValue -InputObject $Report.cloudflare -Name "status" -Default "FAIL") -eq "FAIL")
    $googleFailed = ([string](Get-ObjectPropertyValue -InputObject $Report.google -Name "status" -Default "FAIL") -eq "FAIL")

    return (($dnsFailed -and $tcpFailed) -or ($allCriticalFailed -and $cloudflareFailed -and $googleFailed))
}

function Write-RealtimeReloadGuard {
    param(
        [string]$BundlePath,
        [string]$ScenarioName
    )

    if (-not (Test-GxGameSafeModeEnabled -BundlePath $BundlePath)) {
        return
    }

    $activeWinws = @(Get-Process -Name "winws" -ErrorAction SilentlyContinue)
    $serviceRunning = $false
    try {
        $serviceRunning = (@(Get-Service -Name "zapret" -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq "Running" }).Count -gt 0)
    } catch {
    }

    if (($activeWinws.Count -gt 0) -or $serviceRunning) {
        Write-Warn ("������� ����� �������. �������� '{0}' ������ ������������ �������� realtime-safe ������� � ����� ������ �������� Discord Voice/RTC ��� ������� ������." -f $ScenarioName)
    } else {
        Write-Warn ("������� ����� �������. �������� '{0}' �� ����� �������� reapply �������; ���������� ��� ��� ��������� ������, ������ ��� �����." -f $ScenarioName)
    }
}

function Test-ArchiveQuickGate {
    param(
        [string]$CurlPath,
        [string]$ConfigName
    )

    Write-Info ("{0}: ������� gate �� Discord transport + API + Cloudflare ����� ������ strict-������." -f $ConfigName)
    $transport = Invoke-DiscordTransportProbe -CurlPath $CurlPath -TimeoutSeconds $script:ArchiveGateTimeoutSeconds -Attempts 1 -MinSuccesses 1
    if ($transport.status -ne "OK") {
        return [PSCustomObject]@{
            status = "FAIL"
            name = "Discord Transport Gate"
            url = "discord.com:443"
            successful_attempts = $transport.successful_attempts
            total_attempts = $transport.total_attempts
            error = $transport.error
            last_time_ms = $transport.last_time_ms
            remote_ip = $transport.remote_ip
            http_code = $transport.http_code
        }
    }

    $discordApiGate = Invoke-StrictCurlSeries `
        -CurlPath $CurlPath `
        -Name "Discord API Gate" `
        -Url "https://discord.com/api/v9/experiments" `
        -ExtraArgs @() `
        -TimeoutSeconds $script:ArchiveGateTimeoutSeconds `
        -Attempts $script:ArchiveGateAttempts `
        -MinSuccesses 1
    if ($discordApiGate.status -ne "OK") {
        return $discordApiGate
    }

    return (Invoke-StrictCurlSeries `
        -CurlPath $CurlPath `
        -Name "Cloudflare Gate" `
        -Url "https://1.1.1.1/cdn-cgi/trace" `
        -ExtraArgs @("-k") `
        -TimeoutSeconds $script:ArchiveGateCloudflareTimeoutSeconds `
        -Attempts 1 `
        -MinSuccesses 1 `
        -AcceptCodes @(200))
}

function Test-WinwsCommandLineMatch {
    param(
        [string]$ProcessCommandLine,
        [string]$ExpectedArguments
    )

    if ([string]::IsNullOrWhiteSpace($ProcessCommandLine) -or [string]::IsNullOrWhiteSpace($ExpectedArguments)) {
        return $false
    }

    $tokenize = {
        param([string]$str)
        $matches = [regex]::Matches($str, '"([^"]*)"|([^\s]+)')
        $tokens = New-Object System.Collections.Generic.List[string]
        foreach ($m in $matches) {
            $val = if ($m.Groups[1].Value) { $m.Groups[1].Value } else { $m.Groups[2].Value }
            $trimmed = $val.Trim().ToLowerInvariant().Replace('/', '\')
            if (-not [string]::IsNullOrWhiteSpace($trimmed)) {
                [void]$tokens.Add($trimmed)
            }
        }
        return @($tokens.ToArray())
    }

    $processTokens = @(& $tokenize $ProcessCommandLine)
    $expectedTokens = @(& $tokenize $ExpectedArguments)
    if ($processTokens.Count -gt 0 -and [IO.Path]::GetFileName($processTokens[0]) -ieq "winws.exe") {
        $processTokens = @($processTokens | Select-Object -Skip 1)
    }
    $responseMatch = [regex]::Match($ProcessCommandLine, '@"(?<atquoted>[^\"]+)"|"@(?<quoted>[^\"]+)"|@(?<plain>[^\s\"]+)')
    if ($responseMatch.Success) {
        $responsePath = if ($responseMatch.Groups['atquoted'].Success) {
            $responseMatch.Groups['atquoted'].Value
        } elseif ($responseMatch.Groups['quoted'].Success) {
            $responseMatch.Groups['quoted'].Value
        } else {
            $responseMatch.Groups['plain'].Value
        }
        if (Test-Path -LiteralPath $responsePath -PathType Leaf) {
            $processTokens = @(& $tokenize ([IO.File]::ReadAllText($responsePath)))
        }
    }
    if ($expectedTokens.Count -gt 0 -and [IO.Path]::GetFileName($expectedTokens[0]) -ieq "winws.exe") {
        $expectedTokens = @($expectedTokens | Select-Object -Skip 1)
    }

    if ($processTokens.Count -ne $expectedTokens.Count) {
        return $false
    }

    for ($i = 0; $i -lt $processTokens.Count; $i++) {
        if ($processTokens[$i] -ne $expectedTokens[$i]) {
            return $false
        }
    }

    if ($processTokens.Count -ne $expectedTokens.Count) {
        return $false
    }

    for ($i = 0; $i -lt $processTokens.Count; $i++) {
        if ($processTokens[$i] -ne $expectedTokens[$i]) {
            return $false
        }
    }

    return $true
}

function Invoke-ReferenceProbe {
    param(
        [string]$Domain,
        [string]$CurlPath,
        [string]$LogPath,
        [switch]$StopOnFirstFail
    )

    $tcpPassed = $false
    $tcpElapsedMs = 0
    $startedTcp = Get-Date
    try {
        $tcpClient = New-Object System.Net.Sockets.TcpClient
        $connectTask = $tcpClient.ConnectAsync($Domain, 443)
        if ($connectTask.Wait(1200)) {
            $tcpPassed = $true
        }
        $tcpClient.Close()
    } catch {
        $tcpPassed = $false
    }
    $tcpElapsedMs = [int][Math]::Round(((Get-Date) - $startedTcp).TotalMilliseconds)

    if ($LogPath) {
        Add-LogLine -LogPath $LogPath -Text ("PROBE TCP {0}: passed={1}; time={2}ms" -f $Domain, $tcpPassed, $tcpElapsedMs)
    }

    $successes = 0
    $attempts = New-Object System.Collections.Generic.List[object]
    $url = "https://{0}" -f $Domain

    $earlyFailed = $false
    for ($i = 1; $i -le 5; $i++) {
        $attemptStatus = "FAIL"
        $httpCode = 0
        $errorMsg = ""
        $latencyMs = 0

        if ($tcpPassed -and -not $earlyFailed) {
            try {
                $probe = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name ("probe:{0}" -f $Domain) -Url $url -TimeoutSeconds 2 -Attempts 1 -AcceptAnyHttpResponse
                $httpCode = $probe.http_code
                if ($probe.status -eq "OK") {
                    $attemptStatus = "OK"
                    $successes++
                    $latencyMs = [int][Math]::Round($probe.time_total * 1000)
                } else {
                    $attemptStatus = "FAIL"
                    $errorMsg = $probe.error
                    if ($StopOnFirstFail) {
                        $earlyFailed = $true
                    }
                }
            } catch {
                $attemptStatus = "FAIL"
                $errorMsg = $_.Exception.Message
                if ($StopOnFirstFail) {
                    $earlyFailed = $true
                }
            }
        } else {
            $attemptStatus = "FAIL"
            $errorMsg = if ($earlyFailed) { "Skipped after previous failure." } else { "TCP connection failed prior to HTTPS test." }
        }

        [void]$attempts.Add([PSCustomObject]@{
            attempt = $i
            status = $attemptStatus
            latency_ms = $latencyMs
            http_code = $httpCode
            error = $errorMsg
        })

        if ($LogPath) {
            Add-LogLine -LogPath $LogPath -Text ("PROBE HTTPS {0} attempt {1}/5: status={2}; latency={3}ms; code={4}; err='{5}'" -f $Domain, $i, $attemptStatus, $latencyMs, $httpCode, $errorMsg)
        }
    }

    return [PSCustomObject]@{
        domain = $Domain
        tcp_passed = $tcpPassed
        tcp_latency_ms = $tcpElapsedMs
        success_count = $successes
        attempts = @($attempts.ToArray())
    }
}

function Test-ConfigStrictHealth {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [object]$Config,
        [string]$LogPath,
        [string]$StatePath,
        [int]$Index = 1,
        [int]$Total = 1,
        [switch]$PersistClassification,
        [switch]$DeferUnsafeClassification,
        [switch]$DisableArchiveGate,
        [object]$BaselineSession = $null
    )

    $originalPath = $Config.Path
    $configBucket = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $Config.Path
    $launchPlan = $null
    $winwsExePath = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsExePath" -Default "")
    $winwsWorkingDirectory = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsWorkingDirectory" -Default "")
    try {
        $winwsArguments = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsArguments" -Default "")
        $parseError = [string](Get-ObjectPropertyValue -InputObject $Config -Name "ParseError" -Default "")
        if (-not [string]::IsNullOrWhiteSpace($parseError) -and [string]::IsNullOrWhiteSpace($winwsArguments)) {
            throw $parseError
        }
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $Config.Path -ProfileName $Config.Name -Mode "strict-verify"
            $winwsArguments = [string]$launchPlan.Arguments
        } elseif ([string]::IsNullOrWhiteSpace($winwsExePath) -or [string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
            $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $Config.Path -ProfileName $Config.Name -Mode "strict-verify"
        }
        if ($launchPlan) {
            if ([string]::IsNullOrWhiteSpace($winwsExePath)) {
                $winwsExePath = [string]$launchPlan.ExePath
            }
            if ([string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
                $winwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
            }
        } else {
            $launchPlan = New-ProfileLaunchPlanFromArguments -BundlePath $BundlePath -WinwsArguments $winwsArguments -WinwsExePath $winwsExePath -WinwsWorkingDirectory $winwsWorkingDirectory -ProfileName $Config.Name -ConfigPath $Config.Path -Mode "strict-verify"
        }
        $winwsExePath = [string]$launchPlan.ExePath
        $winwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            throw "�� ������� ��������� ��������� winws."
        }
    } catch {
        $moveResult = if ($PersistClassification) { Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $Config -Bucket "broken" } else { [PSCustomObject]@{ PrimaryPath = $Config.Path; DuplicatePaths = @(); TotalMoved = 1 } }
        return [PSCustomObject]@{
            Config = [PSCustomObject]@{ Name = $Config.Name; Path = $moveResult.PrimaryPath; Priority = $Config.Priority; Tier = "broken"; Source = $Config.Source; DuplicatePaths = @($moveResult.DuplicatePaths); DuplicateCount = [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0) }
            WinwsArguments = ""
            Score = 0
            OkCount = 0
            FailCount = 999
            UnsupportedCount = 0
            Phase = "strict"
            HealthReport = $null
            Bucket = "broken"
            IsWorking = $false
            Usable = $false
            WorkState = "BROKEN"
            ProfileClass = "BROKEN"
            QualityClass = "broken"
            SelectionTier = "broken"
            LogicalStatus = "broken"
            PhysicalBucket = "broken"
            ArchiveReason = ""
            SelectionEligible = $false
            Reason = $_.Exception.Message
            ConfigIndex = $Index
            ConfigTotal = $Total
            PingSummary = ""
        }
    }

    $process = $null
    $startedAt = Get-Date
    $pipelineMetrics = Get-WinwsPipelineMetrics -WinwsArguments $winwsArguments
    $voiceSafeScore = Get-VoiceSafeScore -WinwsArguments $winwsArguments -ConfigName ([string](Get-ObjectPropertyValue -InputObject $Config -Name "Name" -Default ""))
    $unsafeReasons = @(Get-UnsafeProfileReasons -ConfigPath $Config.Path -WinwsArguments $winwsArguments -ConfigName ([string](Get-ObjectPropertyValue -InputObject $Config -Name "Name" -Default "")))

    Write-Info ("[{0}/{1}] �������� {2}" -f $Index, $Total, $Config.Name)
    Write-Info ("{0}: voice-safe score {1}/100 | pipeline score {2}/100" -f $Config.Name, $voiceSafeScore, [int](Get-ObjectPropertyValue -InputObject $pipelineMetrics -Name "filter_score" -Default 0))
    Add-LogLine -LogPath $LogPath -Text ("STRICT TEST [{0}/{1}] {2}" -f $Index, $Total, $Config.Name)
    $decision = "BROKEN"
    $reason = ""
    $bucket = "broken"
    $activeReport = $null
    $activeConfigVerified = $false
    $proof = "none"

    $baselineTcp = @{}
    $baselineHttpsAttempts = @{}
    $afterTcp = @{}
    $afterHttpsAttempts = @{}

    try {
        $preTestSanitization = Invoke-PreTestSanitization -LogPath $LogPath
        
        $remainingProcesses = @(Get-Process -Name "winws", "goodbyedpi" -ErrorAction SilentlyContinue)
        $remainingServices = @(Get-Service -Name "zapret", "goodbyedpi" -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq "Running" })
        if ($remainingProcesses.Count -gt 0 -or $remainingServices.Count -gt 0) {
            $decision = "INVALID_ENV"
            $reason = "Bypass processes/services remain active after sanitization."
            Write-Warn ("{0}: {1}" -f $Config.Name, $reason)
            return [PSCustomObject]@{
                Config = $Config
                WinwsArguments = $winwsArguments
                WinwsExePath = $winwsExePath
                WinwsWorkingDirectory = $winwsWorkingDirectory
                PipelineMetrics = $pipelineMetrics
                Score = 0
                OkCount = 0
                FailCount = 999
                UnsupportedCount = 0
                Phase = "strict"
                HealthReport = $null
                Bucket = "broken"
                IsWorking = $false
                Usable = $false
                WorkState = "INVALID_ENV"
                QualityClass = "broken"
                reason = $reason
                ConfigIndex = $Index
                ConfigTotal = $Total
                PingSummary = ""
                DurationMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
                FailStage = ""
                VoiceSafeScore = $voiceSafeScore
                ProfileClass = "BROKEN"
                SelectionEligible = $false
                SelectionTier = "broken"
                RtcSafe = $false
                UsabilityVerdict = "broken"
                ConfidenceLevel = "low"
                UnsafeReasons = @()
                RiskFlags = @()
                RiskScore = 0
                CriticalFailures = @()
                DegradedReasons = @()
                RecommendationClass = "broken"
                LeagueSafe = $false
                LeagueSafeScore = 0
                baseline_tcp = $baselineTcp
                baseline_https_attempts = $baselineHttpsAttempts
                after_tcp = $afterTcp
                after_https_attempts = $afterHttpsAttempts
                active_config_verified = $activeConfigVerified
                decision = $decision

            }
        }

        if ($BaselineSession -and $BaselineSession.discord -and $BaselineSession.youtube) {
            $discordBaseline = $BaselineSession.discord
            $youtubeBaseline = $BaselineSession.youtube
        } else {
            $discordBaseline = Invoke-ReferenceProbe -Domain "discord.com" -CurlPath $CurlPath -LogPath $LogPath
            $youtubeBaseline = Invoke-ReferenceProbe -Domain "youtube.com" -CurlPath $CurlPath -LogPath $LogPath
        }

        $baselineTcp["discord.com"] = $discordBaseline.tcp_passed
        $baselineTcp["youtube.com"] = $youtubeBaseline.tcp_passed
        $baselineHttpsAttempts["discord.com"] = "{0}/5" -f $discordBaseline.success_count
        $baselineHttpsAttempts["youtube.com"] = "{0}/5" -f $youtubeBaseline.success_count

        $discordBaselineBlocked = ($discordBaseline.success_count -eq 0)
        $youtubeBaselineBlocked = ($youtubeBaseline.success_count -eq 0)

        if (-not ($discordBaselineBlocked -and $youtubeBaselineBlocked)) {
            Write-Info ("{0}: baseline �������� ������; ������� �� ����� ����������� ������ endpoint matrix." -f $Config.Name)
        }

        $process = Start-ProfileFromLaunchPlan -LaunchPlan $launchPlan
        Add-LogLine -LogPath $LogPath -Text ("LAUNCH PID {0}: pid={1}; exited={2}" -f $Config.Name, $process.Id, $process.HasExited)
        Invoke-StrictWarmup -ConfigName $Config.Name -Seconds $script:StrictWarmupSeconds -Process $process

        $matchingProcessFound = $false
        $cimProcesses = @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'winws.exe'" -ErrorAction SilentlyContinue)
        foreach ($p in $cimProcesses) {
            $cmdLine = [string]$p.CommandLine
            if ([string]::IsNullOrWhiteSpace($cmdLine)) {
                continue
            }
            if (Test-WinwsCommandLineMatch -ProcessCommandLine $cmdLine -ExpectedArguments $winwsArguments) {
                $matchingProcessFound = $true
                break
            }
        }
        $activeConfigVerified = $matchingProcessFound

        if ($process.HasExited) {
            $decision = "BROKEN"
            $reason = "winws_exited"
        } elseif (-not $activeConfigVerified) {
            $decision = "BROKEN"
            $reason = "wrong_config_active"
        } else {
            $discordAfter = Invoke-ReferenceProbe -Domain "discord.com" -CurlPath $CurlPath -LogPath $LogPath -StopOnFirstFail
            $youtubeAfter = Invoke-ReferenceProbe -Domain "youtube.com" -CurlPath $CurlPath -LogPath $LogPath -StopOnFirstFail
            $activeReport = Invoke-GxTestEngine -ConfigName $Config.Name -Attempts 2 -RequiredSuccesses 1 -TimeoutMilliseconds 2500 -CurlPath $CurlPath
            $activeReport | Add-Member -NotePropertyName process_running -NotePropertyValue (-not $process.HasExited) -Force
            $activeReport | Add-Member -NotePropertyName service_running -NotePropertyValue $false -Force
            $activeReport | Add-Member -NotePropertyName network_only -NotePropertyValue $false -Force
            $afterTcp["discord.com"] = $discordAfter.tcp_passed
            $afterTcp["youtube.com"] = $youtubeAfter.tcp_passed
            $afterHttpsAttempts["discord.com"] = "{0}/5" -f $discordAfter.success_count
            $afterHttpsAttempts["youtube.com"] = "{0}/5" -f $youtubeAfter.success_count

            if ($process.HasExited) {
                $decision = "BROKEN"
                $reason = "winws_exited"
            } else {
                if ($activeReport.overall_status -eq "WORK") {
                    $decision = "WORK"
                    $reason = "Complete Discord/YouTube endpoint matrix passed."
                    $bucket = "work"
                    $proof = "active endpoint matrix $($activeReport.passed_targets)/$($activeReport.total_targets); baseline discord=$($discordBaseline.success_count)/5 youtube=$($youtubeBaseline.success_count)/5"
                } else {
                    $decision = "BROKEN"
                    $reason = "Active endpoint matrix failed: $($activeReport.passed_targets)/$($activeReport.total_targets)."
                    $bucket = "broken"
                    $proof = "none"
                }
            }
        }
    } catch {
        Add-LogLine -LogPath $LogPath -Text ("STRICT EXCEPTION {0}: {1}; stack={2}" -f $Config.Name, $_.Exception.Message, $_.ScriptStackTrace)
        $decision = "BROKEN"
        $reason = $_.Exception.Message
        $bucket = "broken"
    } finally {
        if ($process) {
            try {
                if (-not $process.HasExited) {
                    $process.Kill()
                    [void]$process.WaitForExit(2000)
                }
            } catch {
                Add-LogLine -LogPath $LogPath -Text ("CLEANUP WARN {0}: failed to stop launched winws pid={1}: {2}" -f $Config.Name, $process.Id, $_.Exception.Message)
            }
        }
    }

    $updatedConfig = [PSCustomObject]@{
        Name = $Config.Name
        Path = $Config.Path
        Priority = $Config.Priority
        Tier = $bucket
        Source = $Config.Source
        DuplicatePaths = @([string[]](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicatePaths" -Default @()))
        DuplicateCount = [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0)
        ArgsFingerprint = [string](Get-ObjectPropertyValue -InputObject $Config -Name "ArgsFingerprint" -Default "")
    }

    if ($PersistClassification) {
        $moveResult = Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $Config -Bucket $bucket
        $updatedConfig.Path = $moveResult.PrimaryPath
        $updatedConfig.DuplicatePaths = @($moveResult.DuplicatePaths)
    }

    Write-Info ("{0}: decision={1}; reason={2}" -f $Config.Name, $decision, $reason)
    Add-LogLine -LogPath $LogPath -Text ("RESULT {0}: bucket={1}; state={2}; reason={3}" -f $Config.Name, $bucket, $decision, $reason)

    $okCount = if ($activeReport) { [int]$activeReport.passed_targets } else { 0 }
    $failCount = if ($activeReport) { [Math]::Max(0, [int]$activeReport.total_targets - $okCount) } else { 1 }

    return [PSCustomObject]@{
        Config = $updatedConfig
        WinwsArguments = $winwsArguments
        WinwsExePath = $winwsExePath
        WinwsWorkingDirectory = $winwsWorkingDirectory
        PipelineMetrics = $pipelineMetrics
        Score = $(if ($decision -eq "WORK") { 100 } else { 0 })
        OkCount = $okCount
        FailCount = $failCount
        UnsupportedCount = 0
        Phase = "strict"
        HealthReport = $activeReport
        Bucket = $bucket
        IsWorking = ($decision -eq "WORK")
        Usable = ($decision -eq "WORK")
        WorkState = $decision
        QualityClass = $(if ($decision -eq "WORK") { "clean" } else { "broken" })
        reason = $reason
        proof = $proof
        ConfigIndex = $Index
        ConfigTotal = $Total
        PingSummary = ""
        DurationMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
        FailStage = ""
        VoiceSafeScore = $voiceSafeScore
        ProfileClass = $(if ($decision -eq "WORK") { "WORK" } else { "BROKEN" })
        SelectionEligible = ($decision -eq "WORK")
        SelectionTier = $(if ($decision -eq "WORK") { "clean" } else { "broken" })
        RtcSafe = ($decision -eq "WORK")
        UsabilityVerdict = $(if ($decision -eq "WORK") { "usable" } else { "broken" })
        ConfidenceLevel = $(if ($decision -eq "WORK") { "high" } else { "low" })
        UnsafeReasons = @($unsafeReasons)
        RiskFlags = @($unsafeReasons)
        RiskScore = Get-RiskScoreFromReasons -UnsafeReasons $unsafeReasons
        CriticalFailures = @()
        DegradedReasons = @()
        RecommendationClass = $(if ($decision -eq "WORK") { "work" } else { "broken" })
        LeagueSafe = $false
        LeagueSafeScore = 0

        # Strict Verification Diagnostic Fields
        baseline_tcp = $baselineTcp
        baseline_https_attempts = $baselineHttpsAttempts
        after_tcp = $afterTcp
        after_https_attempts = $afterHttpsAttempts
        active_config_verified = $activeConfigVerified
        decision = $decision

    }
}

function Select-BestStrictResult {
    param([array]$Results)

    $eligibleResults = @(if (Test-GxLabMode) {
        @($Results | Where-Object { (Test-StrictResultShape -Result $_) -and $_.IsWorking })
    } else {
        @($Results | Where-Object { (Test-StrictResultShape -Result $_) -and (Test-ResultAllowedForCurrentMode -Result $_) })
    })
    if (@($eligibleResults).Count -eq 0) {
        return $null
    }

    $preferVoiceSafe = Test-GxGameSafeModeEnabled
    $winner = @($eligibleResults |
        Sort-Object @{ Expression = {
            switch ([string](Get-ObjectPropertyValue -InputObject $_ -Name "RecommendationClass" -Default "")) {
                "universal_safe_playable" { 0 }
                "universal_safe_playable_estimated" { 1 }
                "discord_youtube_rtc_safe" { 2 }
                "discord_youtube_only" { 3 }
                "discord_only" { 3 }
                "youtube_only" { 3 }
                "league_unsafe" { 4 }
                "rtc_unsafe" { 5 }
                default { 5 }
            }
        }; Descending = $false }, @{ Expression = {
            if ([bool](Get-ObjectPropertyValue -InputObject $_ -Name "LeagueSafe" -Default $false)) { 0 } else { 1 }
        }; Descending = $false }, @{ Expression = {
            switch ([string](Get-ObjectPropertyValue -InputObject $_ -Name "GameRisk" -Default "high")) {
                "low" { 0 }
                "medium" { 1 }
                default { 2 }
            }
        }; Descending = $false }, @{ Expression = {
            switch ([string](Get-ObjectPropertyValue -InputObject $_ -Name "RtcRisk" -Default "high")) {
                "low" { 0 }
                "medium" { 1 }
                default { 2 }
            }
        }; Descending = $false }, @{ Expression = {
            switch ([string](Get-ObjectPropertyValue -InputObject $_ -Name "Discord5000MsRisk" -Default (Get-ObjectPropertyValue -InputObject $_ -Name "RtcRisk" -Default "high"))) {
                "low" { 0 }
                "medium" { 1 }
                default { 2 }
            }
        }; Descending = $false }, @{ Expression = {
            Get-SelectionTierPriority -SelectionTier ([string](Get-ObjectPropertyValue -InputObject $_ -Name "SelectionTier" -Default "")) -WorkState ([string](Get-ObjectPropertyValue -InputObject $_ -Name "WorkState" -Default "")) -ProfileClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "ProfileClass" -Default "")) -QualityClass ([string](Get-ObjectPropertyValue -InputObject $_ -Name "QualityClass" -Default ""))
        }; Descending = $false }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "FinalRankScore" -Default 0) }; Descending = $true }, @{ Expression = { [int](Get-ObjectPropertyValue -InputObject $_.HealthReport -Name "confidence_score" -Default 0) }; Descending = $true }, @{ Expression = {
            if ($preferVoiceSafe) {
                [int](Get-ObjectPropertyValue -InputObject $_ -Name "RtcScore" -Default (Get-VoiceSafeScore -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $_ -Name "WinwsArguments" -Default "")) -ConfigName ([string](Get-ObjectPropertyValue -InputObject $_.Config -Name "Name" -Default ""))))
            } else {
                0
            }
        }; Descending = $true }, @{ Expression = { 
            $total = 0
            foreach ($targetName in @("Discord TLS Transport", "Discord App", "Discord Gateway", "YouTube Web", "Cloudflare 1.1.1.1", "Google 204")) {
                $target = @([object[]](Get-ObjectPropertyValue -InputObject $_.HealthReport -Name "targets" -Default @()) | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "name" -Default "") -eq $targetName } | Select-Object -First 1)
                if (@($target).Count -eq 0) {
                    continue
                }
                if ([string](Get-ObjectPropertyValue -InputObject $target[0] -Name "status" -Default "FAIL") -ne "OK") {
                    continue
                }
                $latency = [int](Get-ObjectPropertyValue -InputObject $target[0] -Name "latency_ms" -Default 0)
                if ($latency -gt 0) {
                    $total += $latency
                }
            }
            if ($total -le 0) { [int]::MaxValue } else { $total }
        }; Descending = $false }, @{ Expression = {
            [int](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $_ -Name "PipelineMetrics" -Default $null) -Name "filter_score" -Default 0)
        }; Descending = $true }, @{ Expression = {
            $count = 0
            foreach ($target in @([object[]](Get-ObjectPropertyValue -InputObject $_.HealthReport -Name "targets" -Default @()))) {
                $latency = [int](Get-ObjectPropertyValue -InputObject $target -Name "latency_ms" -Default 0)
                if ($latency -gt 0) {
                    $count++
                }
            }
            $count
        }; Descending = $false }, @{ Expression = { [int]$_.Config.Priority }; Descending = $false }, @{ Expression = { $_.Config.Name }; Descending = $false } |
        Select-Object -First 1)
    $winnerArray = @($winner)
    if ($winnerArray.Count -gt 0) {
        $winnerTier = [string](Get-ObjectPropertyValue -InputObject $winnerArray[0] -Name "SelectionTier" -Default "")
        $winnerClass = [string](Get-ObjectPropertyValue -InputObject $winnerArray[0] -Name "RecommendationClass" -Default "")
        if ($winnerTier -eq "balanced" -or $winnerTier -eq "risky") {
            Write-Warn ("������������ ������� �� WORK quality={0}: {1}. ������� usable, �� ����� ������, ��� ������ clean/degraded ���������." -f $winnerTier, $winnerArray[0].Config.Name)
        }
        if ($winnerClass -notin @("", "universal_safe_playable", "universal_safe_playable_estimated")) {
            Write-Warn ("Primary recommendation �� universal-safe playable: class={0}; profile={1}." -f $winnerClass, $winnerArray[0].Config.Name)
        }
        return $winnerArray[0]
    }
    return $null
}

function Invoke-StrictConfigSweep {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [object]$Inventory = $null,
        [switch]$WorkOnly,
        [switch]$IgnoreHistoricalState,
        [switch]$PersistClassification,
        [switch]$DeferUnsafeClassification,
        [switch]$DisableArchiveGate,
        [switch]$PipelineTrace,
        [switch]$UpdateScenarioProgress,
        [int]$ProgressStartStep = 1,
        [int]$FixedProgressStep = -1
    )

    if ($null -eq $Inventory) {
        $Inventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -WorkOnly:$WorkOnly
    }

    $candidates = @($Inventory.Candidates)
    if (-not $candidates -or $candidates.Count -eq 0) {
        throw "��� �������� ��� ��������."
    }
    Assert-ConfigCandidateShape -Stage "strict-inventory" -Candidates $candidates -LogPath $LogPath

    $working = New-Object System.Collections.Generic.List[object]
    $archived = New-Object System.Collections.Generic.List[object]
    $verifiedIndex = if ($WorkOnly -or $IgnoreHistoricalState) { @{} } else { Get-VerifiedResultsIndex -StatePath $StatePath -NetworkFingerprint $script:CurrentNetworkFingerprint }
    $deltaSkippedProfiles = 0
    $startedAt = Get-Date
    Set-ScenarioTelemetry -Text ("WORK=0 | BROKEN=0 | ���������� {0} �� {1}" -f $Inventory.UniqueCount, $Inventory.RawCount)
    Write-Info ("������ ��� ������� ��������: {0} | ���������� ��������: {1} | ������ ���������: {2}" -f $Inventory.RawCount, $Inventory.UniqueCount, $Inventory.DuplicateProfiles)
    if ($IgnoreHistoricalState) {
        Write-Info "����� ������ ������������: ��� ���������� ����������� ��������."
    }

    $sessionBaseline = if ($WorkOnly) { $null } else {
        [PSCustomObject]@{
            discord = Invoke-ReferenceProbe -Domain "discord.com" -CurlPath $CurlPath -LogPath $LogPath
            youtube = Invoke-ReferenceProbe -Domain "youtube.com" -CurlPath $CurlPath -LogPath $LogPath
        }
    }

    for ($index = 0; $index -lt $candidates.Count; $index++) {
        $candidate = $candidates[$index]
        $ordinal = $index + 1
        if ($PipelineTrace) {
            $candidateUnsafeReasons = @(Get-UnsafeProfileReasons -ConfigPath ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Path" -Default "")) -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "WinwsArguments" -Default "")) -ConfigName ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Name" -Default "")))
            Write-PipelineTrace -LogPath $LogPath -Stage "strict-admit" -Config $candidate -Decision "admitted-to-strict" -Reason ("{0}/{1}" -f $ordinal, $candidates.Count) -Bucket ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Tier" -Default "")) -UnsafeReasons $candidateUnsafeReasons
        }
        $processedCount = $working.Count + $archived.Count
        $etaText = if ($processedCount -gt 0) {
            $elapsedSeconds = ((Get-Date) - $startedAt).TotalSeconds
            $avgSeconds = $elapsedSeconds / [double]$processedCount
            Format-ShortDuration -Seconds ($avgSeconds * ($candidates.Count - $processedCount))
        } else {
            "~?"
        }
        $duplicateSuffix = if ([int](Get-ObjectPropertyValue -InputObject $candidate -Name "DuplicateCount" -Default 0) -gt 0) {
            " | +{0} ����." -f [int]$candidate.DuplicateCount
        } else {
            ""
        }
        $detail = ("[{0}/{1}] {2}{3} | ETA {4}" -f $ordinal, $candidates.Count, $candidate.Name, $duplicateSuffix, $etaText)
        if ($UpdateScenarioProgress) {
            $progressStep = if ($FixedProgressStep -ge 0) { $FixedProgressStep } else { ($ProgressStartStep + $index) }
            Set-ScenarioProgress -Step $progressStep -Stage "������ �������� ��������" -Detail $detail
        } else {
            Write-RuntimeStatus -Status "running" -Stage "������ �������� ��������" -Detail $detail
        }

        $result = Try-UseCachedArchiveVerdict -Candidate $candidate -VerifiedIndex $verifiedIndex -BundlePath $BundlePath
        if ($result) {
            if ($PersistClassification) {
                $moveResult = Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $candidate -Bucket $result.Bucket
                $result.Config.Path = $moveResult.PrimaryPath
                $result.Config.DuplicatePaths = @($moveResult.DuplicatePaths)
                $result.Config.Tier = $result.Bucket
            }
            $result.ConfigIndex = $ordinal
            $result.ConfigTotal = $candidates.Count
            $deltaSkippedProfiles++
            Write-Info ("[{0}/{1}] {2}: delta-verify ��������� ��������� ������, ��� ��� ������� ������� ��� ��� � {3}." -f $ordinal, $candidates.Count, $candidate.Name, $result.Bucket.ToUpperInvariant())
            Add-LogLine -LogPath $LogPath -Text ("STRICT DELTA SKIP {0}: bucket={1}; reason={2}" -f $candidate.Name, $result.Bucket, [string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default ""))
        } else {
            $result = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -StatePath $StatePath -Index $ordinal -Total $candidates.Count -PersistClassification:$PersistClassification -DeferUnsafeClassification:$DeferUnsafeClassification -DisableArchiveGate:$DisableArchiveGate -BaselineSession $sessionBaseline
        }
        $result = ConvertTo-GxWorkBrokenResult -Result $result
        Assert-StrictResultShape -Stage "strict-result" -Results @($result) -LogPath $LogPath
        switch ($result.Bucket) {
            "work" { [void]$working.Add($result) }
            default { [void]$archived.Add($result) }
        }

        $processedNow = $working.Count + $archived.Count
        $remaining = [Math]::Max(0, $candidates.Count - $processedNow)
        $elapsedNow = ((Get-Date) - $startedAt).TotalSeconds
        $avgNow = if ($processedNow -gt 0) { $elapsedNow / [double]$processedNow } else { 0 }
        $etaNow = if ($remaining -gt 0 -and $avgNow -gt 0) { Format-ShortDuration -Seconds ($avgNow * $remaining) } else { "~0s" }
        $telemetry = "WORK={0} | BROKEN={1} | ���� {2}/{3} | delta {4} | {5} | ETA {6}" -f $working.Count, $archived.Count, $processedNow, $candidates.Count, $deltaSkippedProfiles, $(if ([string]::IsNullOrWhiteSpace($result.PingSummary)) { "TCP_443=?" } else { $result.PingSummary }), $etaNow
        Set-ScenarioTelemetry -Text $telemetry
        Write-Info ("���������� ������: WORK={0} | BROKEN={1} | delta={2} | �������� {3}" -f $working.Count, $archived.Count, $deltaSkippedProfiles, $remaining)
    }

    $reconciledResults = New-Object System.Collections.Generic.List[object]
    foreach ($result in @($working.ToArray()) + @($archived.ToArray())) {
        $oldBucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
        $repairedResult = Repair-StrictResultConsistency -BundlePath $BundlePath -Result $result -PersistClassification:$PersistClassification -VerifyWorkOnly:$WorkOnly -LogPath $LogPath
        $repairedResult = ConvertTo-GxWorkBrokenResult -Result $repairedResult
        Write-GxVerificationTraceLine -LogPath $LogPath -Result $repairedResult -OldBucket $oldBucket
        [void]$reconciledResults.Add($repairedResult)
    }

    $workingArray = @($reconciledResults.ToArray() | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "Bucket" -Default "") -eq "work" })
    $archivedArray = @($reconciledResults.ToArray() | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "Bucket" -Default "") -eq "broken" })
    $recommended = Select-BestStrictResult -Results $workingArray
    $stage0UnsafeProfiles = @($archivedArray | Where-Object { [string](Get-ObjectPropertyValue -InputObject $_ -Name "Phase" -Default "") -eq "strict-stage0" }).Count
    $placementSummary = Get-GxStrictSweepPlacementSummary -Results $reconciledResults.ToArray()
    Write-Info ("VERIFY RESULT: WORK={0} | BROKEN={1}" -f $workingArray.Count, $archivedArray.Count)
    Add-LogLine -LogPath $LogPath -Text ("VERIFY RESULT: work={0}; broken={1}" -f $workingArray.Count, $archivedArray.Count)
    $summary = [PSCustomObject]@{
        Candidates = @($candidates)
        WorkingResults = $workingArray
        ArchivedResults = $archivedArray
        LabResults = @()
        QuarantinedResults = @()
        RecommendedResult = $recommended
        CandidateRawCount = [int]$Inventory.RawCount
        CandidateUniqueCount = [int]$Inventory.UniqueCount
        DuplicateProfiles = [int]$Inventory.DuplicateProfiles
        DeltaSkippedProfiles = $deltaSkippedProfiles
        Stage0UnsafeProfiles = $stage0UnsafeProfiles
        CacheReuseDisabled = [bool]$IgnoreHistoricalState
        NetworkEligibleProfiles = [Math]::Max(0, [int]$Inventory.UniqueCount - $stage0UnsafeProfiles)
    }
    Assert-SweepSummaryInvariants -Stage "strict-summary" -Summary $summary -LogPath $LogPath
    return $summary
}

function Save-VerificationState {
    param(
        [string]$StatePath,
        [object]$Summary,
        [string]$NetworkFingerprint,
        [object]$BaselineReport
    )

    Assert-SweepSummaryInvariants -Stage "save-verification-state" -Summary $Summary -LogPath (Join-Path $StatePath "pipeline-invariants.log")
    $networkMetadata = Get-NetworkProviderHint
    $allResults = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    if ($BaselineReport) {
        $baselinePayload = [PSCustomObject]@{
            status = $BaselineReport.overall_status
            display_status = $BaselineReport.display_status
            passed_targets = $BaselineReport.passed_targets
            total_targets = $BaselineReport.total_targets
            failed_targets = @($BaselineReport.failed_targets)
            reasons = @($BaselineReport.why_not_working)
        }
    } else {
        $baselinePayload = $null
    }

    if ($Summary.RecommendedResult) {
        $recommendedMeta = Get-SelectedResultStateMetadata -SelectedResult $Summary.RecommendedResult
        $recommendedPayload = [PSCustomObject]@{
            name = $Summary.RecommendedResult.Config.Name
            path = $Summary.RecommendedResult.Config.Path
            works = $true
            provider = $networkMetadata.provider_hint
            date = (Get-Date).ToString("s")
            confidence_score = $Summary.RecommendedResult.Score
            args_fingerprint = [string](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult.Config -Name "ArgsFingerprint" -Default "")
            filter_score = [int](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "PipelineMetrics" -Default $null) -Name "filter_score" -Default 0)
            voice_safe_score = [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "VoiceSafeScore" -Default 0)
            profile_class = $recommendedMeta.profile_class
            work_state = [string](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "WorkState" -Default $recommendedMeta.work_state)
            quality_class = $recommendedMeta.quality_class
            usability_verdict = $recommendedMeta.usability_verdict
            confidence_level = $recommendedMeta.confidence_level
            selection_tier = $recommendedMeta.selection_tier
            selection_eligible = $recommendedMeta.selection_eligible
            rtc_safe = $recommendedMeta.rtc_safe
            recommendation_class = $recommendedMeta.recommendation_class
            league_safe = $recommendedMeta.league_safe
            league_safe_score = $recommendedMeta.league_safe_score
            logical_status = $recommendedMeta.logical_status
            physical_bucket = $recommendedMeta.physical_bucket
            archive_reason = $recommendedMeta.archive_reason
            discord_usable = $recommendedMeta.discord_usable
            discord_app_status = $recommendedMeta.discord_app_status
            discord_api_status = $recommendedMeta.discord_api_status
            discord_gateway_status = $recommendedMeta.discord_gateway_status
            discord_cdn_status = $recommendedMeta.discord_cdn_status
            discord_app_usable = $recommendedMeta.discord_app_usable
            discord_gateway_usable = $recommendedMeta.discord_gateway_usable
            discord_voice_safe = $recommendedMeta.discord_voice_safe
            discord_voice_status = $recommendedMeta.discord_voice_status
            discord_voice_route_status = $recommendedMeta.discord_voice_route_status
            discord_voice_user_confirmed = $recommendedMeta.discord_voice_user_confirmed
            discord_voice_failure_reason = $recommendedMeta.discord_voice_failure_reason
            discord_voice_checked_at = $recommendedMeta.discord_voice_checked_at
            discord_voice_check_method = $recommendedMeta.discord_voice_check_method
            discord_voice_risk = $recommendedMeta.discord_voice_risk
            discord_5000ms_risk = $recommendedMeta.discord_5000ms_risk
            gamefilter_risk = $recommendedMeta.gamefilter_risk
            ipset_filter_risk = $recommendedMeta.ipset_filter_risk
            voice_risk_reasons = @(Normalize-GxStringArray -Items $recommendedMeta.voice_risk_reasons)
            voice_recommended_action = $recommendedMeta.voice_recommended_action
            youtube_usable = $recommendedMeta.youtube_usable
            universal_usable = $recommendedMeta.universal_usable
            rtc_risk = $recommendedMeta.rtc_risk
            game_risk = $recommendedMeta.game_risk
            latency_ms = $recommendedMeta.latency_ms
            gateway_latency_ms = $recommendedMeta.gateway_latency_ms
            cloudflare_latency_ms = $recommendedMeta.cloudflare_latency_ms
            google_latency_ms = $recommendedMeta.google_latency_ms
            unsafe_reasons = @(Normalize-GxStringArray -Items $recommendedMeta.unsafe_reasons)
            risk_flags = @(Normalize-GxStringArray -Items $recommendedMeta.risk_flags)
            risk_score = [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "RiskScore" -Default 0)
            final_rank_score = [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "FinalRankScore" -Default 0)
        }
    } else {
        $recommendedPayload = $null
    }

    $resultPayload = @(
        foreach ($result in $allResults) {
            $resultMeta = Get-SelectedResultStateMetadata -SelectedResult $result
            [PSCustomObject]@{
                config = $result.Config.Name
                path = $result.Config.Path
                works = [bool]$result.IsWorking
                bucket = $result.Bucket
                provider = $networkMetadata.provider_hint
                network_fingerprint = $NetworkFingerprint
                date = (Get-Date).ToString("s")
                confidence_score = $result.Score
                usable = [bool](Get-ObjectPropertyValue -InputObject $result -Name "Usable" -Default ([bool]$result.IsWorking))
                work_state = [string](Get-ObjectPropertyValue -InputObject $result -Name "WorkState" -Default $resultMeta.work_state)
                logical_status = $resultMeta.logical_status
                physical_bucket = $resultMeta.physical_bucket
                archive_reason = $resultMeta.archive_reason
                args_fingerprint = [string](Get-ObjectPropertyValue -InputObject $result.Config -Name "ArgsFingerprint" -Default "")
                filter_score = [int](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $result -Name "PipelineMetrics" -Default $null) -Name "filter_score" -Default 0)
                voice_safe_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "VoiceSafeScore" -Default 0)
                duration_ms = [int](Get-ObjectPropertyValue -InputObject $result -Name "DurationMs" -Default 0)
                fail_stage = [string](Get-ObjectPropertyValue -InputObject $result -Name "FailStage" -Default "")
                profile_class = $resultMeta.profile_class
                quality_class = $resultMeta.quality_class
                usability_verdict = $resultMeta.usability_verdict
                confidence_level = $resultMeta.confidence_level
                selection_tier = $resultMeta.selection_tier
                selection_eligible = $resultMeta.selection_eligible
                rtc_safe = $resultMeta.rtc_safe
                recommendation_class = $resultMeta.recommendation_class
                league_safe = $resultMeta.league_safe
                league_safe_score = $resultMeta.league_safe_score
                discord_usable = $resultMeta.discord_usable
                discord_app_status = $resultMeta.discord_app_status
                discord_api_status = $resultMeta.discord_api_status
                discord_gateway_status = $resultMeta.discord_gateway_status
                discord_cdn_status = $resultMeta.discord_cdn_status
                discord_app_usable = $resultMeta.discord_app_usable
                discord_gateway_usable = $resultMeta.discord_gateway_usable
                discord_voice_safe = $resultMeta.discord_voice_safe
                discord_voice_status = $resultMeta.discord_voice_status
                discord_voice_route_status = $resultMeta.discord_voice_route_status
                discord_voice_user_confirmed = $resultMeta.discord_voice_user_confirmed
                discord_voice_failure_reason = $resultMeta.discord_voice_failure_reason
                discord_voice_checked_at = $resultMeta.discord_voice_checked_at
                discord_voice_check_method = $resultMeta.discord_voice_check_method
                discord_voice_risk = $resultMeta.discord_voice_risk
                discord_5000ms_risk = $resultMeta.discord_5000ms_risk
                gamefilter_risk = $resultMeta.gamefilter_risk
                ipset_filter_risk = $resultMeta.ipset_filter_risk
                voice_risk_reasons = @(Normalize-GxStringArray -Items $resultMeta.voice_risk_reasons)
                voice_recommended_action = $resultMeta.voice_recommended_action
                youtube_usable = $resultMeta.youtube_usable
                universal_usable = $resultMeta.universal_usable
                rtc_risk = $resultMeta.rtc_risk
                game_risk = $resultMeta.game_risk
                latency_ms = $resultMeta.latency_ms
                gateway_latency_ms = $resultMeta.gateway_latency_ms
                cloudflare_latency_ms = $resultMeta.cloudflare_latency_ms
                google_latency_ms = $resultMeta.google_latency_ms
                unsafe_reasons = @(Normalize-GxStringArray -Items $resultMeta.unsafe_reasons)
                risk_flags = @(Normalize-GxStringArray -Items $resultMeta.risk_flags)
                risk_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "RiskScore" -Default 0)
                critical_failures = @([string[]](Get-ObjectPropertyValue -InputObject $result -Name "CriticalFailures" -Default @()))
                degraded_reasons = @([string[]](Get-ObjectPropertyValue -InputObject $result -Name "DegradedReasons" -Default @()))
                discord_usability_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "DiscordUsabilityScore" -Default 0)
                rtc_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "RtcScore" -Default 0)
                youtube_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "YoutubeScore" -Default 0)
                latency_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "LatencyScore" -Default 0)
                stability_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "StabilityScore" -Default 0)
                final_rank_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "FinalRankScore" -Default 0)
                failed_targets = if ($result.HealthReport) { @($result.HealthReport.failed_targets) } else { @() }
                reasons = if ($result.HealthReport) { @($result.HealthReport.why_not_working) } else { @([string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default "")) }
            }
        }
    )

    $workBreakdown = Get-GxWorkBreakdown -Results $allResults
    $payload = [PSCustomObject]@{
        contract = "GXBRIEL.VerificationResults.v2"
        generated_at = (Get-Date).ToString("s")
        network_fingerprint = $NetworkFingerprint
        provider = $networkMetadata.provider_hint
        interface_alias = $networkMetadata.interface_alias
        gateway = $networkMetadata.gateway
        dns_servers = @($networkMetadata.dns_servers)
        candidate_raw_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateRawCount" -Default 0)
        candidate_unique_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateUniqueCount" -Default 0)
        duplicate_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "DuplicateProfiles" -Default 0)
        delta_skipped_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "DeltaSkippedProfiles" -Default 0)
        stage0_unsafe_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "Stage0UnsafeProfiles" -Default 0)
        network_eligible_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "NetworkEligibleProfiles" -Default 0)
        cache_reuse_disabled = [bool](Get-ObjectPropertyValue -InputObject $Summary -Name "CacheReuseDisabled" -Default $false)
        work_count = @($Summary.WorkingResults).Count
        usable_count = $workBreakdown.usable
        work_clean_count = $workBreakdown.clean
        work_degraded_count = $workBreakdown.degraded
        work_balanced_count = $workBreakdown.balanced
        work_risky_count = $workBreakdown.risky
        safe_work_count = $workBreakdown.safe_work
        balanced_work_count = $workBreakdown.balanced_work
        risky_work_count = $workBreakdown.risky_work
        discord_only_count = $workBreakdown.discord_only
        youtube_only_count = $workBreakdown.youtube_only
        broken_count = $workBreakdown.broken
        voice_safe_mode = (Test-GxGameSafeModeEnabled -BundlePath (Split-Path -Parent (Split-Path -Parent $StatePath)))
        conflicting_filters = @(Get-GxConflictingFilterWarnings)
        baseline = $baselinePayload
        recommended = $recommendedPayload
        results = $resultPayload
    }
    Write-JsonFile -Path (Join-Path $StatePath "verified-configs.json") -Payload $payload
    Update-SafePoolFromSummary -StatePath $StatePath -Summary $Summary -NetworkFingerprint $NetworkFingerprint
}

function Show-VerificationSummary {
    param(
        [object]$Summary,
        [object]$BaselineReport
    )

    Write-Title "���� �������� ��������"
    if ($BaselineReport) {
        if ($BaselineReport.overall_status -eq "WORK") {
            Write-Ok ("Baseline ��� ������: {0}" -f $BaselineReport.display_status)
        } else {
            Write-Warn ("Baseline ��� ������: {0} ({1}/{2})" -f $BaselineReport.display_status, $BaselineReport.passed_targets, $BaselineReport.total_targets)
        }
    }

    if ([int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateRawCount" -Default 0) -gt 0) {
        Write-Info ("��������� ������: {0} | ���������� ��������: {1} | ������ �����������: {2}" -f $Summary.CandidateRawCount, $Summary.CandidateUniqueCount, $Summary.DuplicateProfiles)
        $deltaSkipped = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "DeltaSkippedProfiles" -Default 0)
        $stage0Unsafe = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "Stage0UnsafeProfiles" -Default 0)
        $networkEligible = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "NetworkEligibleProfiles" -Default 0)
        Write-Info ("�������� � strict-��������: {0} | ����-������ �������� �� pre-check: {1}" -f $networkEligible, $stage0Unsafe)
        Write-Info ("��������� �������� BROKEN ��������� �� ����������� ����������: {0}" -f $deltaSkipped)
        if ([bool](Get-ObjectPropertyValue -InputObject $Summary -Name "CacheReuseDisabled" -Default $false)) {
            Write-Info "FULL REBUILD mode: cache reuse, delta-verify � historical cooldown ��������� ���������."
        }
    }
    $allResults = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    $workBreakdown = Get-GxWorkBreakdown -Results $allResults
    $placementSummary = Get-GxStrictSweepPlacementSummary -Results $allResults
    Write-Ok ("WORK: {0}" -f @($Summary.WorkingResults).Count)
    Write-Info ("BROKEN: {0}" -f (@($Summary.ArchivedResults).Count + @($Summary.LabResults).Count + @($Summary.QuarantinedResults).Count))
    if ($Summary.RecommendedResult) {
        $recommendedMeta = Get-SelectedResultStateMetadata -SelectedResult $Summary.RecommendedResult
        Write-Ok ("������������� ������: {0}" -f $Summary.RecommendedResult.Config.Name)
        Write-Info ("Class: {0} | Status: {1} | Quality: {2} | League-safe: {3}" -f $recommendedMeta.recommendation_class, $recommendedMeta.work_state, $recommendedMeta.quality_class, $(if ($recommendedMeta.league_safe) { "YES" } else { "NO/UNKNOWN" }))
        Write-Info ("Usability: {0} | Confidence: {1}" -f $recommendedMeta.usability_verdict, $recommendedMeta.confidence_level)
        Write-Info ("Confidence score: {0}% | Rank score: {1}%" -f $Summary.RecommendedResult.Score, [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "FinalRankScore" -Default 0))
        Write-Info "��������� ���: ����� ����� ��������� ������������ ��� ��������� ������� ���������."
    } else {
        Write-Fail "������� ������� �� �������."
        Write-Warn "��������� ���: �������� BlockCheck ��� ������ ����� ���������� ��������� ��������."
    }
    Show-GxWorkingProfilesTable -Results $allResults -RecommendedResult $Summary.RecommendedResult -Title "������� �������:"
}

function Invoke-FullVerifyWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint,
        [switch]$VerifyWorkOnly,
        [switch]$ApplyRecommended,
        [switch]$ApplyMoves
    )

    $operationMode = if ($VerifyWorkOnly) { "verify-work" } else { "full-verify" }
    Assert-GxDisruptiveVerificationAllowed -BundlePath $BundlePath -Mode $operationMode

    $dryRun = -not [bool]$ApplyMoves
    $scopeLabel = if ($VerifyWorkOnly) { "�������� ����� WORK" } else { "������ �������� WORK + BROKEN" }
    if ($dryRun) {
        $scopeLabel = "$scopeLabel (����� dry-run; runtime ���������������)"
    }

    $null = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    $inventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -WorkOnly:$VerifyWorkOnly
    $candidates = @($inventory.Candidates)
    if (-not $candidates -or $candidates.Count -eq 0) {
        if ($VerifyWorkOnly) {
            $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
            $archiveCount = if (Test-Path -LiteralPath $repo.ArchivePath) { @(Get-ChildItem -LiteralPath $repo.ArchivePath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count } else { 0 }
            $labCount = if (Test-Path -LiteralPath $repo.LabPath) { @(Get-ChildItem -LiteralPath $repo.LabPath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count } else { 0 }
            $quarantineCount = if (Test-Path -LiteralPath $repo.QuarantinePath) { @(Get-ChildItem -LiteralPath $repo.QuarantinePath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count } else { 0 }

            Initialize-ScenarioProgress -Scenario $scopeLabel -TotalSteps 1
            Set-ScenarioProgress -Step 1 -Stage "����" -Detail "� ����� SAFE / WORK ������ ��� ��������."
            Write-Title $scopeLabel
            Write-Warn "� ����� SAFE / WORK ������ ��� ��������."
            Write-Info ("� ����� BROKEN: {0} ��������." -f $archiveCount)
            Write-Info "���� ����� ������ ������ ������� �������, ��������� ������ ��������."
            return
        }
        throw "��� �������� ��� ��������."
    }

    Initialize-ScenarioProgress -Scenario $scopeLabel -TotalSteps ($candidates.Count + 5)
    Write-Title $scopeLabel

    Set-ScenarioProgress -Step 1 -Stage "���������������" -Detail "�������� ����� � ������� �����������."
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath

    Set-ScenarioProgress -Step 2 -Stage "���������� �����" -Detail "������ ��������, ������� timestamps � �������� ��������� ��������."
    $preTestSanitization = Invoke-PreTestSanitization -LogPath $Runtime.LogPath
    Add-LogLine -LogPath $Runtime.LogPath -Text ("PRETEST SANITIZE: services={0}; processes={1}; dns=flushed; winsock={2}" -f @($preTestSanitization.stopped_services).Count, @($preTestSanitization.stopped_processes).Count, $(if ($preTestSanitization.winsock_reset) { "reset" } else { "skipped" }))
    Enable-TcpTimestamps
    $repoInfo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    foreach ($movedFile in @($repoInfo.MovedFiles)) {
        Write-Info ("������������: {0}" -f $movedFile)
    }

    Set-ScenarioProgress -Step 3 -Stage "���������� �������" -Detail "������������� ������ ����� ������� ���������."
    $listResult = Update-CoreLists -BundlePath $BundlePath
    Save-ListState -StatePath $Runtime.StatePath -ListResult $listResult

    Set-ScenarioProgress -Step 4 -Stage "Baseline ��� ������" -Detail "�������� Discord / YouTube / Cloudflare ��� zapret."
    $baselineReport = Invoke-BaselineHealthCheck -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath

    $summary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $inventory -WorkOnly:$VerifyWorkOnly -PersistClassification:$ApplyMoves -DisableArchiveGate:(-not $VerifyWorkOnly) -UpdateScenarioProgress -ProgressStartStep 5
    Save-VerificationState -StatePath $Runtime.StatePath -Summary $summary -NetworkFingerprint $NetworkFingerprint -BaselineReport $baselineReport
    $movePlan = Write-GxVerificationRunArtifacts -BundlePath $BundlePath -StatePath $Runtime.StatePath -Summary $summary -BaselineReport $baselineReport -Mode $(if ($VerifyWorkOnly) { "verify-work" } else { "full-verify" }) -DryRun:$dryRun
    if ($VerifyWorkOnly) {
        Sync-SelectionStateFromSummary -StatePath $Runtime.StatePath -BundlePath $BundlePath -NetworkFingerprint $NetworkFingerprint -Summary $summary -LogPath $Runtime.LogPath
    }

    $finalStep = $candidates.Count + 5
    Set-ScenarioProgress -Step $finalStep -Stage "�������� ����������" -Detail $(if ($dryRun) { "�������� dry-run state � move-plan ��� ����������� ������." } elseif ($VerifyWorkOnly) { "�������� WORK/BROKEN � ������������." } else { "�������� WORK/BROKEN � �������� ������������." })
    Show-VerificationSummary -Summary $summary -BaselineReport $baselineReport
    if ($dryRun) {
        $moveCount = @($movePlan.entries | Where-Object { [string]$_.action -eq "move" }).Count
        Write-Warn ("����� �� ������������, �� runtime �������� �������������� ��� �������� ������. ����: {0} �������� move; ���������� � apply-moves." -f $moveCount)
        return
    }

    if ($ApplyRecommended -and $summary.RecommendedResult) {
        Write-Info "�������� ������������� ������� ������."
        Invoke-InstallWorkflow -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -ForceSelectedResult $summary.RecommendedResult -ForceDefaults
        return
    }

    if ((-not $script:AssumeYes) -and $summary.RecommendedResult -and (-not $VerifyWorkOnly)) {
        if (Prompt-YesNo -Question ("��������� ������������� ������� ������ {0} ����� ������?" -f $summary.RecommendedResult.Config.Name) -DefaultYes $true) {
            Invoke-InstallWorkflow -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -ForceSelectedResult $summary.RecommendedResult -ForceDefaults
            return
        }
    }
}

function Get-GxSummaryResults {
    param([object]$Summary)

    return @(
        @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") +
        @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults") +
        @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults") +
        @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    )
}

function Get-GxPlannedDestinationPath {
    param(
        [string]$TargetDirectory,
        [string]$SourcePath,
        [hashtable]$ReservedDestinations
    )

    $fileName = [IO.Path]::GetFileName($SourcePath)
    $destination = Join-Path $TargetDirectory $fileName
    if (-not (Test-Path -LiteralPath $destination) -and -not $ReservedDestinations.ContainsKey($destination.ToLowerInvariant())) {
        $ReservedDestinations[$destination.ToLowerInvariant()] = $true
        return $destination
    }

    $stem = [IO.Path]::GetFileNameWithoutExtension($SourcePath)
    $ext = [IO.Path]::GetExtension($SourcePath)
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
    $counter = 1
    do {
        $destination = Join-Path $TargetDirectory ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
        $counter++
    } while ((Test-Path -LiteralPath $destination) -or $ReservedDestinations.ContainsKey($destination.ToLowerInvariant()))

    $ReservedDestinations[$destination.ToLowerInvariant()] = $true
    return $destination
}

function New-GxVerificationMovePlan {
    param(
        [string]$BundlePath,
        [object]$Summary,
        [string]$RunId,
        [switch]$DryRun
    )

    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    $reserved = @{}
    $entries = New-Object System.Collections.Generic.List[object]

    foreach ($result in Get-GxSummaryResults -Summary $Summary) {
        $config = $result.Config
        $reportedBucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default ([string](Get-ObjectPropertyValue -InputObject $config -Name "Tier" -Default "broken")))
        $workState = ([string](Get-ObjectPropertyValue -InputObject $result -Name "WorkState" -Default "")).ToUpperInvariant()
        $isWorking = [bool](Get-ObjectPropertyValue -InputObject $result -Name "IsWorking" -Default $false)
        $bucket = switch ($workState) {
            "WORK" { if ($isWorking) { "work" } else { "broken" } }
            "LAB" { "lab" }
            "QUARANTINE" { "quarantine" }
            "BROKEN" { "broken" }
            default { if (($reportedBucket -eq "work") -and $isWorking) { "work" } else { "broken" } }
        }
        $targetDirectory = switch ($bucket) {
            "work" { $repo.WorkPath }
            "lab" { $repo.LabPath }
            "quarantine" { $repo.QuarantinePath }
            default { $repo.ArchivePath }
        }

        $paths = New-Object System.Collections.Generic.List[string]
        $roles = New-Object System.Collections.Generic.List[string]
        $primaryPath = [string](Get-ObjectPropertyValue -InputObject $config -Name "Path" -Default "")
        if (-not [string]::IsNullOrWhiteSpace($primaryPath)) {
            [void]$paths.Add($primaryPath)
            [void]$roles.Add("primary")
        }
        foreach ($duplicatePath in @([string[]](Get-ObjectPropertyValue -InputObject $config -Name "DuplicatePaths" -Default @()))) {
            if (-not [string]::IsNullOrWhiteSpace($duplicatePath)) {
                [void]$paths.Add($duplicatePath)
                [void]$roles.Add("duplicate")
            }
        }

        for ($i = 0; $i -lt $paths.Count; $i++) {
            $sourcePath = [string]$paths[$i]
            $role = [string]$roles[$i]
            $exists = Test-Path -LiteralPath $sourcePath
            $fullSourcePath = if ($exists) { (Get-Item -LiteralPath $sourcePath).FullName } else { $sourcePath }
            $alreadyInBucket = $exists -and $fullSourcePath.StartsWith($targetDirectory, [System.StringComparison]::OrdinalIgnoreCase)
            $action = if (-not $exists) { "missing" } elseif ($alreadyInBucket) { "keep" } else { "move" }
            $destinationPath = if ($action -eq "move") { Get-GxPlannedDestinationPath -TargetDirectory $targetDirectory -SourcePath $fullSourcePath -ReservedDestinations $reserved } elseif ($exists) { $fullSourcePath } else { "" }

            [void]$entries.Add([PSCustomObject]@{
                run_id = $RunId
                dry_run = [bool]$DryRun
                profile = [string](Get-ObjectPropertyValue -InputObject $config -Name "Name" -Default "")
                role = $role
                source_path = $fullSourcePath
                destination_path = $destinationPath
                target_bucket = $bucket
                action = $action
                reason = [string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default "")
                status = [string](Get-ObjectPropertyValue -InputObject $result -Name "WorkState" -Default "")
            })
        }
    }

    return [PSCustomObject]@{
        contract = "GXBRIEL.MovePlan.v1"
        run_id = $RunId
        generated_at = (Get-Date).ToString("s")
        dry_run = [bool]$DryRun
        entries = @($entries.ToArray())
    }
}

function Write-GxVerificationRunArtifacts {
    param(
        [string]$BundlePath,
        [string]$StatePath,
        [object]$Summary,
        [object]$BaselineReport,
        [string]$Mode,
        [switch]$DryRun
    )

    $runId = Get-Date -Format "yyyyMMdd-HHmmss-fff"
    $allResults = Get-GxSummaryResults -Summary $Summary
    $movePlan = New-GxVerificationMovePlan -BundlePath $BundlePath -Summary $Summary -RunId $runId -DryRun:$DryRun
    $runPayload = [PSCustomObject]@{
        contract = "GXBRIEL.VerificationRun.v1"
        run_id = $runId
        mode = $Mode
        generated_at = (Get-Date).ToString("s")
        dry_run = [bool]$DryRun
        candidate_raw_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateRawCount" -Default 0)
        candidate_unique_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateUniqueCount" -Default 0)
        work_count = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults").Count
        broken_count = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults").Count + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults").Count + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults").Count
        baseline_status = [string](Get-ObjectPropertyValue -InputObject $BaselineReport -Name "overall_status" -Default "")
        move_plan_path = (Join-Path $StatePath "move-plan.json")
    }

    Write-JsonFile -Path (Join-Path $StatePath "verification-run.json") -Payload $runPayload
    Write-JsonFile -Path (Join-Path $StatePath "move-plan.json") -Payload $movePlan

    $eventsPath = Join-Path $StatePath "events.jsonl"
    if (Test-Path -LiteralPath $eventsPath) {
        Remove-Item -LiteralPath $eventsPath -Force -ErrorAction SilentlyContinue
    }
    foreach ($result in $allResults) {
        $config = $result.Config
        $event = [PSCustomObject]@{
            run_id = $runId
            event = "profile_verified"
            profile = [string](Get-ObjectPropertyValue -InputObject $config -Name "Name" -Default "")
            config_path = [string](Get-ObjectPropertyValue -InputObject $config -Name "Path" -Default "")
            exe_path = [string](Get-ObjectPropertyValue -InputObject $result -Name "WinwsExePath" -Default "")
            working_directory = [string](Get-ObjectPropertyValue -InputObject $result -Name "WinwsWorkingDirectory" -Default "")
            args_fingerprint = [string](Get-ObjectPropertyValue -InputObject $config -Name "ArgsFingerprint" -Default "")
            bucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "Bucket" -Default "")
            status = [string](Get-ObjectPropertyValue -InputObject $result -Name "WorkState" -Default "")
            reason = [string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default "")
            score = [int](Get-ObjectPropertyValue -InputObject $result -Name "Score" -Default 0)
        }
        Add-Content -LiteralPath $eventsPath -Value ($event | ConvertTo-Json -Depth 8 -Compress) -Encoding UTF8
    }

    return $movePlan
}

function Invoke-GxApplyMovePlan {
    param(
        [string]$BundlePath,
        [string]$StatePath,
        [string]$LogPath
    )

    $planPath = Join-Path $StatePath "move-plan.json"
    $plan = Read-JsonFile -Path $planPath
    if (-not $plan) {
        throw "move-plan.json �� ������: $planPath"
    }

    $applied = New-Object System.Collections.Generic.List[object]
    foreach ($entry in @($plan.entries)) {
        $action = [string](Get-ObjectPropertyValue -InputObject $entry -Name "action" -Default "")
        if ($action -ne "move") {
            [void]$applied.Add([PSCustomObject]@{ source_path = $entry.source_path; destination_path = $entry.destination_path; action = $action; applied = $false; reason = "not-a-move" })
            continue
        }

        $sourcePath = [string]$entry.source_path
        $destinationPath = [string]$entry.destination_path
        if (-not (Test-Path -LiteralPath $sourcePath)) {
            [void]$applied.Add([PSCustomObject]@{ source_path = $sourcePath; destination_path = $destinationPath; action = $action; applied = $false; reason = "source-missing" })
            continue
        }

        $targetDirectory = Split-Path -Parent $destinationPath
        if (-not (Test-Path -LiteralPath $targetDirectory)) {
            [void](New-Item -ItemType Directory -Path $targetDirectory -Force)
        }
        if (Test-Path -LiteralPath $destinationPath) {
            $reserved = @{}
            $destinationPath = Get-GxPlannedDestinationPath -TargetDirectory $targetDirectory -SourcePath $sourcePath -ReservedDestinations $reserved
        }

        Move-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
        [void]$applied.Add([PSCustomObject]@{ source_path = $sourcePath; destination_path = $destinationPath; action = $action; applied = $true; reason = "ok" })
        Add-LogLine -LogPath $LogPath -Text ("APPLY MOVE: {0} -> {1}" -f $sourcePath, $destinationPath)
    }

    $manifest = [PSCustomObject]@{
        contract = "GXBRIEL.MoveApplyManifest.v1"
        applied_at = (Get-Date).ToString("s")
        source_plan = $planPath
        entries = @($applied.ToArray())
    }
    Write-JsonFile -Path (Join-Path $StatePath "move-apply-manifest.json") -Payload $manifest
    Write-Ok ("Move-plan �������. �����������: {0}" -f @($applied.ToArray() | Where-Object { $_.applied }).Count)
}

function Select-BestQuickSeedResult {
    param([array]$Results)

    $winner = @($Results |
        Where-Object { (Test-StrictResultShape -Result $_) -and $_.IsWorking } |
        Sort-Object @{ Expression = { $latency = [int](Get-ObjectPropertyValue -InputObject $_ -Name "LatencyMs" -Default 0); if ($latency -gt 0) { $latency } else { [int]::MaxValue } }; Descending = $false }, @{ Expression = { [int]$_.Score }; Descending = $true }, @{ Expression = { [int]$_.Config.Priority }; Descending = $false }, @{ Expression = { $_.Config.Name }; Descending = $false } |
        Select-Object -First 1)
    $winnerArray = @($winner)
    if ($winnerArray.Count -gt 0) {
        return $winnerArray[0]
    }

    return $null
}

function Save-QuickSeedState {
    param(
        [string]$StatePath,
        [object]$Summary,
        [string]$NetworkFingerprint
    )

    Assert-SweepSummaryInvariants -Stage "save-quick-seed-state" -Summary $Summary -LogPath (Join-Path $StatePath "pipeline-invariants.log")
    $networkMetadata = Get-NetworkProviderHint
    $allResults = @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "LabResults") + @(Get-GxObjectArrayProperty -InputObject $Summary -Name "QuarantinedResults")
    $workBreakdown = Get-GxWorkBreakdown -Results $allResults
    $payload = [PSCustomObject]@{
        contract = "GXBRIEL.QuickSeedResults.v2"
        generated_at = (Get-Date).ToString("s")
        network_fingerprint = $NetworkFingerprint
        provider = $networkMetadata.provider_hint
        interface_alias = $networkMetadata.interface_alias
        gateway = $networkMetadata.gateway
        dns_servers = @($networkMetadata.dns_servers)
        candidate_raw_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateRawCount" -Default 0)
        candidate_unique_count = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "CandidateUniqueCount" -Default 0)
        duplicate_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "DuplicateProfiles" -Default 0)
        stage0_unsafe_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "Stage0UnsafeProfiles" -Default 0)
        network_eligible_profiles = [int](Get-ObjectPropertyValue -InputObject $Summary -Name "NetworkEligibleProfiles" -Default 0)
        work_count = @($Summary.WorkingResults).Count
        usable_count = $workBreakdown.usable
        work_clean_count = $workBreakdown.clean
        work_degraded_count = $workBreakdown.degraded
        work_balanced_count = $workBreakdown.balanced
        work_risky_count = $workBreakdown.risky
        safe_work_count = $workBreakdown.safe_work
        balanced_work_count = $workBreakdown.balanced_work
        risky_work_count = $workBreakdown.risky_work
        discord_only_count = $workBreakdown.discord_only
        youtube_only_count = $workBreakdown.youtube_only
        broken_count = $workBreakdown.broken
        recommended = if ($Summary.RecommendedResult) {
            $recommendedMeta = Get-SelectedResultStateMetadata -SelectedResult $Summary.RecommendedResult
            [PSCustomObject]@{
                name = $Summary.RecommendedResult.Config.Name
                path = $Summary.RecommendedResult.Config.Path
                provider = $networkMetadata.provider_hint
                date = (Get-Date).ToString("s")
                score = $Summary.RecommendedResult.Score
                args_fingerprint = [string](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult.Config -Name "ArgsFingerprint" -Default "")
                filter_score = [int](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "PipelineMetrics" -Default $null) -Name "filter_score" -Default 0)
                voice_safe_score = [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "VoiceSafeScore" -Default 0)
                profile_class = $recommendedMeta.profile_class
                work_state = $recommendedMeta.work_state
                quality_class = $recommendedMeta.quality_class
                usability_verdict = $recommendedMeta.usability_verdict
                confidence_level = $recommendedMeta.confidence_level
                selection_tier = $recommendedMeta.selection_tier
                logical_status = $recommendedMeta.logical_status
                physical_bucket = $recommendedMeta.physical_bucket
                archive_reason = $recommendedMeta.archive_reason
                recommendation_class = $recommendedMeta.recommendation_class
                league_safe = $recommendedMeta.league_safe
                league_safe_score = $recommendedMeta.league_safe_score
                discord_usable = $recommendedMeta.discord_usable
                youtube_usable = $recommendedMeta.youtube_usable
                universal_usable = $recommendedMeta.universal_usable
                rtc_risk = $recommendedMeta.rtc_risk
                game_risk = $recommendedMeta.game_risk
                latency_ms = $recommendedMeta.latency_ms
                gateway_latency_ms = $recommendedMeta.gateway_latency_ms
                cloudflare_latency_ms = $recommendedMeta.cloudflare_latency_ms
                google_latency_ms = $recommendedMeta.google_latency_ms
            }
        } else {
            $null
        }
        results = @(
            foreach ($result in $allResults) {
                $resultMeta = Get-SelectedResultStateMetadata -SelectedResult $result
                [PSCustomObject]@{
                    config = $result.Config.Name
                    path = $result.Config.Path
                    works = [bool]$result.IsWorking
                    bucket = $result.Bucket
                    provider = $networkMetadata.provider_hint
                    network_fingerprint = $NetworkFingerprint
                    date = (Get-Date).ToString("s")
                    score = $result.Score
                    ping = [string](Get-ObjectPropertyValue -InputObject $result -Name "PingSummary" -Default "")
                    args_fingerprint = [string](Get-ObjectPropertyValue -InputObject $result.Config -Name "ArgsFingerprint" -Default "")
                    filter_score = [int](Get-ObjectPropertyValue -InputObject (Get-ObjectPropertyValue -InputObject $result -Name "PipelineMetrics" -Default $null) -Name "filter_score" -Default 0)
                    voice_safe_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "VoiceSafeScore" -Default 0)
                    duration_ms = [int](Get-ObjectPropertyValue -InputObject $result -Name "DurationMs" -Default 0)
                    fail_stage = [string](Get-ObjectPropertyValue -InputObject $result -Name "FailStage" -Default "")
                    usable = [bool](Get-ObjectPropertyValue -InputObject $result -Name "Usable" -Default ([bool]$result.IsWorking))
                    profile_class = $resultMeta.profile_class
                    work_state = $resultMeta.work_state
                    quality_class = $resultMeta.quality_class
                    usability_verdict = $resultMeta.usability_verdict
                    confidence_level = $resultMeta.confidence_level
                    selection_tier = $resultMeta.selection_tier
                    logical_status = $resultMeta.logical_status
                    physical_bucket = $resultMeta.physical_bucket
                    archive_reason = $resultMeta.archive_reason
                    recommendation_class = $resultMeta.recommendation_class
                    league_safe = $resultMeta.league_safe
                    league_safe_score = $resultMeta.league_safe_score
                    discord_usable = $resultMeta.discord_usable
                    youtube_usable = $resultMeta.youtube_usable
                    universal_usable = $resultMeta.universal_usable
                    rtc_risk = $resultMeta.rtc_risk
                    game_risk = $resultMeta.game_risk
                    latency_ms = $resultMeta.latency_ms
                    gateway_latency_ms = $resultMeta.gateway_latency_ms
                    cloudflare_latency_ms = $resultMeta.cloudflare_latency_ms
                    google_latency_ms = $resultMeta.google_latency_ms
                    rank_score = $resultMeta.rank_score
                    quick_reason = [string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default "")
                    discord_transport = if ($result.HealthReport -and $result.HealthReport.targets) { @($result.HealthReport.targets | Where-Object { $_.name -eq "Discord TLS Transport" } | Select-Object -First 1) } else { @() }
                    discord_api = if ($result.HealthReport -and $result.HealthReport.targets) { @($result.HealthReport.targets | Where-Object { $_.name -eq "Discord API" } | Select-Object -First 1) } else { @() }
                }
            }
        )
    }

    Write-JsonFile -Path (Join-Path $StatePath "quick-seed-results.json") -Payload $payload
}

function Show-QuickSeedSummary {
    param([object]$Summary)

    Write-Title "���� ����� ��������"
    Write-Ok ("WORK: {0}" -f @(Get-GxObjectArrayProperty -InputObject $Summary -Name "WorkingResults").Count)
    Write-Info ("BROKEN: {0}" -f @(Get-GxObjectArrayProperty -InputObject $Summary -Name "ArchivedResults").Count)
    Write-Info ("��������� ���������� ��������: {0} | ������: {1}" -f $Summary.CandidateUniqueCount, $Summary.DuplicateProfiles)
    if ($Summary.RecommendedResult) {
        $recommendedMeta = Get-SelectedResultStateMetadata -SelectedResult $Summary.RecommendedResult
        Write-Ok ("����� ������� WORK: {0} | ������� {1} ��" -f $Summary.RecommendedResult.Config.Name, [int](Get-ObjectPropertyValue -InputObject $Summary.RecommendedResult -Name "LatencyMs" -Default 0))
    }
    Write-Info "˸���� ��������: IPv4 HTTPS/TLS � discord.com:443, 3 �������, WORK ��� 2/3."
}

function Test-ConfigQuickSeed {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [object]$Config,
        [string]$LogPath,
        [string]$StatePath,
        [int]$Index = 1,
        [int]$Total = 1,
        [switch]$PersistClassification,
        [switch]$DeferUnsafeClassification,
        [switch]$QuietClassification
    )

    $originalPath = $Config.Path
    $launchPlan = $null
    $winwsExePath = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsExePath" -Default "")
    $winwsWorkingDirectory = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsWorkingDirectory" -Default "")
    try {
        $winwsArguments = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsArguments" -Default "")
        $parseError = [string](Get-ObjectPropertyValue -InputObject $Config -Name "ParseError" -Default "")
        if (-not [string]::IsNullOrWhiteSpace($parseError) -and [string]::IsNullOrWhiteSpace($winwsArguments)) {
            throw $parseError
        }
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $Config.Path -ProfileName $Config.Name -Mode "quick-seed"
            $winwsArguments = [string]$launchPlan.Arguments
        } elseif ([string]::IsNullOrWhiteSpace($winwsExePath) -or [string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
            $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $Config.Path -ProfileName $Config.Name -Mode "quick-seed"
        }
        if ($launchPlan) {
            if ([string]::IsNullOrWhiteSpace($winwsExePath)) {
                $winwsExePath = [string]$launchPlan.ExePath
            }
            if ([string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
                $winwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
            }
        } else {
            $launchPlan = New-ProfileLaunchPlanFromArguments -BundlePath $BundlePath -WinwsArguments $winwsArguments -WinwsExePath $winwsExePath -WinwsWorkingDirectory $winwsWorkingDirectory -ProfileName $Config.Name -ConfigPath $Config.Path -Mode "quick-seed"
        }
        $winwsExePath = [string]$launchPlan.ExePath
        $winwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            throw "�� ������� ��������� ��������� winws."
        }
    } catch {
        $moveResult = if ($PersistClassification) { Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $Config -Bucket "broken" -Quiet:$QuietClassification } else { [PSCustomObject]@{ PrimaryPath = $Config.Path; DuplicatePaths = @(); TotalMoved = 1 } }
        return [PSCustomObject]@{
            Config = [PSCustomObject]@{ Name = $Config.Name; Path = $moveResult.PrimaryPath; Priority = $Config.Priority; Tier = "broken"; Source = $Config.Source; DuplicatePaths = @($moveResult.DuplicatePaths); DuplicateCount = [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0) }
            WinwsArguments = ""
            Score = 0
            OkCount = 0
            FailCount = 1
            UnsupportedCount = 0
            Phase = "quick-seed"
            HealthReport = $null
            Bucket = "broken"
            IsWorking = $false
            Reason = $_.Exception.Message
            ConfigIndex = $Index
            ConfigTotal = $Total
            PingSummary = ""
        }
    }

    $configBucket = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $Config.Path
    $unsafeReasons = @(Get-UnsafeProfileReasons -ConfigPath $Config.Path -WinwsArguments $winwsArguments -ConfigName ([string](Get-ObjectPropertyValue -InputObject $Config -Name "Name" -Default "")))
    $process = $null
    $bucket = "broken"
    $reason = ""
    $pingSummary = ""
    $report = $null
    $discordTransport = $null
    $startedAt = Get-Date
    $pipelineMetrics = Get-WinwsPipelineMetrics -WinwsArguments $winwsArguments

    Close-LogPanel
    Write-Host ("[{0}/{1}] {2}" -f $Index, $Total, $Config.Name) -ForegroundColor Cyan
    Add-LogLine -LogPath $LogPath -Text ("QUICK SEED [{0}/{1}] {2}" -f $Index, $Total, $Config.Name)
    Add-LogLine -LogPath $LogPath -Text ("QUICK LAUNCH PLAN {0}: exe='{1}'; cwd='{2}'; args_len={3}; fp={4}; source={5}; service_bat={6}; load_game_filter={7}; profiles_bin={8}; profiles_lists={9}; core={10}" -f $Config.Name, $launchPlan.ExePath, $launchPlan.WorkingDirectory, $launchPlan.ArgsLength, $launchPlan.ArgsFingerprint, $launchPlan.Source, $launchPlan.UsesServiceBat, $launchPlan.UsesLoadGameFilter, $launchPlan.ArgsHasProfilesBin, $launchPlan.ArgsHasProfilesLists, $launchPlan.ArgsHasCore)

    try {
        $preTestSanitization = Invoke-PreTestSanitization -LogPath $LogPath
        Add-LogLine -LogPath $LogPath -Text ("PRETEST SANITIZE {0}: services={1}; processes={2}; dns=flushed; winsock={3}" -f $Config.Name, @($preTestSanitization.stopped_services).Count, @($preTestSanitization.stopped_processes).Count, $(if ($preTestSanitization.winsock_reset) { "reset" } else { "skipped" }))
        $process = Start-ProfileFromLaunchPlan -LaunchPlan $launchPlan
        Add-LogLine -LogPath $LogPath -Text ("QUICK LAUNCH PID {0}: pid={1}; exited={2}" -f $Config.Name, $process.Id, $process.HasExited)
        Start-Sleep -Milliseconds 1500
        $activeWinws = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction Stop)
        $activeProcess = @($activeWinws | Where-Object { [int]$_.ProcessId -eq [int]$process.Id } | Select-Object -First 1)
        if ($activeWinws.Count -ne 1 -or $activeProcess.Count -ne 1) {
            throw "�������� winws �� ������������� ����������� PID $($process.Id): ������� ��������� $($activeWinws.Count)."
        }
        if (-not (Test-WinwsCommandLineMatch -ProcessCommandLine ([string]$activeProcess[0].CommandLine) -ExpectedArguments $winwsArguments)) {
            throw "��������� ������ ��������� winws �� ������������� ������� $($Config.Name)."
        }
        $profileFingerprint = [string](Get-ObjectPropertyValue -InputObject $launchPlan -Name "ArgsFingerprint" -Default "")
        Add-LogLine -LogPath $LogPath -Text ("QUICK ACTIVE PROFILE VERIFIED {0}: pid={1}; fp={2}" -f $Config.Name, $process.Id, $profileFingerprint)
        Write-Host ("  ������� �������: PID {0} | ID {1}" -f $process.Id, $(if ($profileFingerprint.Length -ge 8) { $profileFingerprint.Substring(0, 8) } else { $profileFingerprint })) -ForegroundColor DarkGray
        $discordTransport = Test-GxDiscord443Light -CurlPath $CurlPath -Attempts 3 -RequiredSuccesses 2
        $transportOk = ([string]$discordTransport.status -eq "OK")
        $report = [PSCustomObject]@{
            overall_status = if ($transportOk) { "WORK" } else { "BROKEN" }
            display_status = if ($transportOk) { "discord.com:443 OK" } else { "discord.com:443 FAIL" }
            reason = if ($transportOk) { "HTTPS/TLS discord.com:443 ��������." } else { [string]$discordTransport.error }
            confidence_score = if ($transportOk) { 50 } else { 0 }
            passed_targets = if ($transportOk) { 1 } else { 0 }
            failed_targets = if ($transportOk) { @() } else { @("Discord TLS Transport") }
            targets = @([PSCustomObject]@{
                name = "Discord TLS Transport"
                status = [string]$discordTransport.status
                url = "discord.com:443"
                successful_attempts = [int]$discordTransport.successful_attempts
                total_attempts = [int]$discordTransport.total_attempts
                latency_ms = [int]$discordTransport.average_time_ms
                remote_ip = [string]$discordTransport.remote_ip
                error = [string]$discordTransport.error
                attempts = @($discordTransport.attempts)
            })
        }
        $report | Add-Member -NotePropertyName process_running -NotePropertyValue (-not $process.HasExited) -Force
        $report | Add-Member -NotePropertyName service_running -NotePropertyValue $false -Force
        $report | Add-Member -NotePropertyName network_only -NotePropertyValue $false -Force

        if ($process.HasExited) {
            $bucket = "broken"
            $reason = "������� ���������� �� ��������� HTTPS/TLS-��������."
        } else {
            $bucket = if ($report.overall_status -eq "WORK") { "work" } else { "broken" }
            $reason = [string]$report.reason
        }
    } catch {
        $bucket = "broken"
        $reason = $_.Exception.Message
    } finally {
        if ($process) {
            try {
                if (-not $process.HasExited) {
                    $process.Kill()
                    [void]$process.WaitForExit(2000)
                }
            } catch {
                Add-LogLine -LogPath $LogPath -Text ("CLEANUP WARN {0}: failed to stop launched winws pid={1}: {2}" -f $Config.Name, $process.Id, $_.Exception.Message)
            }
        }
        Reset-BypassState
        $leftoverWinws = @(Get-Process -Name "winws" -ErrorAction SilentlyContinue)
        if ($leftoverWinws.Count -gt 0) {
            $bucket = "broken"
            $reason = "����� ����� ������� �������� winws: $($leftoverWinws.Count). ��������� �������, ����� �� ���������� ��������� �������."
            foreach ($leftover in @($leftoverWinws)) {
                try { Stop-Process -Id $leftover.Id -Force -ErrorAction Stop } catch {}
            }
            Add-LogLine -LogPath $LogPath -Text ("QUICK CLEANUP FAILED {0}: leftover_winws={1}" -f $Config.Name, $leftoverWinws.Count)
        } else {
            Add-LogLine -LogPath $LogPath -Text ("QUICK CLEANUP VERIFIED {0}: winws=0" -f $Config.Name)
        }
    }

    $moveResult = if ($PersistClassification) { Move-ConfigGroupToBucket -BundlePath $BundlePath -Config $Config -Bucket $bucket -Quiet:$QuietClassification } else { [PSCustomObject]@{ PrimaryPath = $originalPath; DuplicatePaths = @([string[]](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicatePaths" -Default @())); TotalMoved = 1 + [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0) } }
    $updatedConfig = [PSCustomObject]@{
        Name = $Config.Name
        Path = $moveResult.PrimaryPath
        Priority = $Config.Priority
        Tier = $bucket
        Source = $Config.Source
        DuplicatePaths = @($moveResult.DuplicatePaths)
        DuplicateCount = [int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0)
        ArgsFingerprint = [string](Get-ObjectPropertyValue -InputObject $Config -Name "ArgsFingerprint" -Default "")
    }

    if ($report) {
        $target = @($report.targets)[0]
        $resultColor = if ($bucket -eq "work") { "Green" } else { "Red" }
        foreach ($attempt in @($target.attempts)) {
            $attemptColor = if ($attempt.status -eq "OK") { "Green" } else { "Red" }
            $failureSuffix = if ($attempt.status -eq "OK") { "" } elseif ([string]::IsNullOrWhiteSpace([string]$attempt.error)) { "" } else { " ($($attempt.error))" }
            Write-Host ("  ������� {0}/3: {1}��  {2}{3}" -f $attempt.number, $attempt.time_ms, $attempt.status, $failureSuffix) -ForegroundColor $attemptColor
        }
        $averageSuffix = if ([int]$target.latency_ms -gt 0) { " | ������� $([int]$target.latency_ms)��" } else { "" }
        Write-Host ("  ����: discord.com:443 {0}/3 -> {1}{2}" -f $target.successful_attempts, $bucket.ToUpperInvariant(), $averageSuffix) -ForegroundColor $resultColor
        if ([int](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicateCount" -Default 0) -gt 0) {
            Write-Host ("  ����� �� ��������� ������� � ������: {0}" -f [int]$Config.DuplicateCount) -ForegroundColor DarkGray
        }
        Write-Host ""
    } else {
        Write-Host ("  discord.com:443  ERROR -> BROKEN ({0})" -f $reason) -ForegroundColor Red
        Write-Host ""
    }

    Add-LogLine -LogPath $LogPath -Text ("QUICK RESULT {0}: bucket={1}; reason={2}" -f $Config.Name, $bucket, $reason)
    Write-PipelineTrace -LogPath $LogPath -Stage "quick-final" -Config $updatedConfig -Decision $(if ($bucket -eq "work") { "work" } else { "broken" }) -Reason $reason -Bucket $bucket -UnsafeReasons $unsafeReasons

    $quickConfidenceScore = if ($report) { [int](Get-ObjectPropertyValue -InputObject $report -Name "confidence_score" -Default 0) } else { 0 }
    return [PSCustomObject]@{
        Config = $updatedConfig
        WinwsArguments = $winwsArguments
        WinwsExePath = $winwsExePath
        WinwsWorkingDirectory = $winwsWorkingDirectory
        PipelineMetrics = $pipelineMetrics
        Score = $quickConfidenceScore
        OkCount = if ($report) { [int](Get-ObjectPropertyValue -InputObject $report -Name "passed_targets" -Default 0) } else { 0 }
        FailCount = if ($report) { @($report.failed_targets).Count } else { 1 }
        UnsupportedCount = 0
        Phase = "quick-seed"
        HealthReport = $report
        Bucket = $bucket
        IsWorking = ($bucket -eq "work" -and $report -and $report.overall_status -eq "WORK")
        Usable = ($bucket -eq "work" -and $report -and $report.overall_status -eq "WORK")
        WorkState = if ($bucket -eq "work") { "WORK" } else { "BROKEN" }
        QualityClass = if ($bucket -eq "work") { "clean" } else { "broken" }
        Reason = $reason
        ConfigIndex = $Index
        ConfigTotal = $Total
        PingSummary = if ($report) { "{0} | avg {1} ms" -f [string]$report.display_status, [int]$discordTransport.average_time_ms } else { "discord.com:443 ERROR" }
        DurationMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
        FailStage = if ($report) { Get-HealthFailStage -Report $report } else { "" }
        ProfileClass = if ($bucket -eq "work") { "WORK" } else { "BROKEN" }
        SelectionEligible = ($bucket -eq "work")
        SelectionTier = if ($bucket -eq "work") { "clean" } else { "broken" }
        RtcSafe = ($bucket -eq "work")
        UsabilityVerdict = if ($bucket -eq "work") { "usable" } else { "broken" }
        ConfidenceLevel = Get-UsabilityConfidenceLevel -Score $quickConfidenceScore
        LogicalStatus = if ($bucket -eq "work") { "safe_work" } else { "broken" }
        PhysicalBucket = $bucket
        ArchiveReason = if ($bucket -eq "broken") { "failed_verify" } else { "" }
        DiscordUsable = ($bucket -eq "work")
        YoutubeUsable = ($bucket -eq "work")
        UniversalUsable = ($bucket -eq "work")
        RtcRisk = if ($bucket -eq "work") { "low" } else { "high" }
        GameRisk = if ($bucket -eq "work") { "low" } else { "medium" }
        LatencyMs = if ($discordTransport) { [int]$discordTransport.average_time_ms } else { 0 }
        GatewayLatencyMs = 0
        CloudflareLatencyMs = 0
        GoogleLatencyMs = 0
        FinalRankScore = $quickConfidenceScore
        UnsafeReasons = @($unsafeReasons)
    }
}

function Invoke-QuickSeedSweep {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [object]$Inventory = $null,
        [switch]$PersistClassification,
        [switch]$DeferUnsafeClassification,
        [switch]$PipelineTrace,
        [switch]$UpdateScenarioProgress,
        [int]$ProgressStartStep = 1,
        [int]$FixedProgressStep = -1,
        [string]$StageName = "������� ����� ��������",
        [switch]$SimpleOutput
    )

    if ($null -eq $Inventory) {
        $Inventory = Get-RepositoryConfigInventory -BundlePath $BundlePath
    }

    $candidates = @($Inventory.Candidates)
    if (-not $candidates -or $candidates.Count -eq 0) {
        throw "� WORK/BROKEN ������ ��� �������� ��� ����� ��������."
    }
    Assert-ConfigCandidateShape -Stage "quick-seed-inventory" -Candidates $candidates -LogPath $LogPath

    $working = New-Object System.Collections.Generic.List[object]
    $archived = New-Object System.Collections.Generic.List[object]
    $startedAt = Get-Date
    Set-ScenarioTelemetry -Text ("WORK=0 | BROKEN=0 | ���������� {0} �� {1}" -f $Inventory.UniqueCount, $Inventory.RawCount)
    Write-Info ("��������: {0} | ����������: {1} | ������: {2}" -f $Inventory.RawCount, $Inventory.UniqueCount, $Inventory.DuplicateProfiles)

    for ($index = 0; $index -lt $candidates.Count; $index++) {
        $candidate = $candidates[$index]
        $ordinal = $index + 1
        if ($PipelineTrace) {
            $candidateUnsafeReasons = @(Get-UnsafeProfileReasons -ConfigPath ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Path" -Default "")) -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "WinwsArguments" -Default "")) -ConfigName ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Name" -Default "")))
            Write-PipelineTrace -LogPath $LogPath -Stage "quick-admit" -Config $candidate -Decision "admitted-to-quick-seed" -Reason ("{0}/{1}" -f $ordinal, $candidates.Count) -Bucket ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Tier" -Default "")) -UnsafeReasons $candidateUnsafeReasons
        }
        $processedCount = $working.Count + $archived.Count
        $etaText = if ($processedCount -gt 0) {
            $elapsedSeconds = ((Get-Date) - $startedAt).TotalSeconds
            $avgSeconds = $elapsedSeconds / [double]$processedCount
            Format-ShortDuration -Seconds ($avgSeconds * ($candidates.Count - $processedCount))
        } else {
            "~?"
        }

        $duplicateSuffix = if ([int](Get-ObjectPropertyValue -InputObject $candidate -Name "DuplicateCount" -Default 0) -gt 0) {
            " | +{0} ����." -f [int]$candidate.DuplicateCount
        } else {
            ""
        }

        if ($SimpleOutput) {
            Write-RuntimeStatus -Status "running" -Stage $StageName -Detail ("[{0}/{1}] {2} | ETA {3}" -f $ordinal, $candidates.Count, $candidate.Name, $etaText)
        } elseif ($UpdateScenarioProgress) {
            $progressStep = if ($FixedProgressStep -ge 0) { $FixedProgressStep } else { ($ProgressStartStep + $index) }
            Set-ScenarioProgress -Step $progressStep -Stage $StageName -Detail ("[{0}/{1}] {2}{3} | ETA {4}" -f $ordinal, $candidates.Count, $candidate.Name, $duplicateSuffix, $etaText)
        } else {
            Write-RuntimeStatus -Status "running" -Stage $StageName -Detail ("[{0}/{1}] {2}{3} | ETA {4}" -f $ordinal, $candidates.Count, $candidate.Name, $duplicateSuffix, $etaText)
        }

        $result = Test-ConfigQuickSeed -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -StatePath $StatePath -Index $ordinal -Total $candidates.Count -PersistClassification:$PersistClassification -DeferUnsafeClassification:$DeferUnsafeClassification -QuietClassification:$SimpleOutput
        $result = ConvertTo-GxWorkBrokenResult -Result $result
        Assert-StrictResultShape -Stage "quick-seed-result" -Results @($result) -LogPath $LogPath
        Write-GxVerificationTraceLine -LogPath $LogPath -Result $result -OldBucket ([string](Get-ObjectPropertyValue -InputObject $candidate -Name "Tier" -Default "broken"))

        if ($result.Bucket -eq "work") { [void]$working.Add($result) } else { [void]$archived.Add($result) }

        $processedNow = $working.Count + $archived.Count
        $remaining = [Math]::Max(0, $candidates.Count - $processedNow)
        $elapsedNow = ((Get-Date) - $startedAt).TotalSeconds
        $avgNow = if ($processedNow -gt 0) { $elapsedNow / [double]$processedNow } else { 0 }
        $etaNow = if ($remaining -gt 0 -and $avgNow -gt 0) { Format-ShortDuration -Seconds ($avgNow * $remaining) } else { "~0s" }
        $telemetry = "WORK={0} | BROKEN={1} | ���� {2}/{3} | {4} | ETA {5}" -f $working.Count, $archived.Count, $processedNow, $candidates.Count, $(if ([string]::IsNullOrWhiteSpace($result.PingSummary)) { "discord.com:443 ?" } else { $result.PingSummary }), $etaNow
        Set-ScenarioTelemetry -Text $telemetry
        if (-not $SimpleOutput) {
            Write-Info ("����������: WORK={0} | BROKEN={1} | �������� {2}" -f $working.Count, $archived.Count, $remaining)
        }
    }

    $summary = [PSCustomObject]@{
        Candidates = @($candidates)
        WorkingResults = @($working.ToArray())
        ArchivedResults = @($archived.ToArray())
        LabResults = @()
        QuarantinedResults = @()
        RecommendedResult = Select-BestQuickSeedResult -Results @($working.ToArray())
        CandidateRawCount = [int]$Inventory.RawCount
        CandidateUniqueCount = [int]$Inventory.UniqueCount
        DuplicateProfiles = [int]$Inventory.DuplicateProfiles
        Stage0UnsafeProfiles = 0
        NetworkEligibleProfiles = [int]$Inventory.UniqueCount
    }
    Assert-SweepSummaryInvariants -Stage "quick-seed-summary" -Summary $summary -LogPath $LogPath
    return $summary
}

function Invoke-QuickSeedWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint
    )

    $scopeLabel = "˸���� �������� discord.com:443 + ����������"
    if ((Test-GxGameSafeModeEnabled -BundlePath $BundlePath) -and ($env:GX_ALLOW_DISRUPTIVE_VERIFY -ne "1")) {
        if (-not (Prompt-YesNo -Question "Game Mode �������. ������������� runtime � ������ ����� ��������?" -DefaultYes $true)) {
            Write-Warn "�������� ��������."
            return
        }
        $env:GX_ALLOW_DISRUPTIVE_VERIFY = "1"
    }

    $null = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    $inventory = Get-RepositoryConfigInventory -BundlePath $BundlePath
    $candidates = @($inventory.Candidates)
    if (-not $candidates -or $candidates.Count -eq 0) {
        Initialize-ScenarioProgress -Scenario $scopeLabel -TotalSteps 1
        Set-ScenarioProgress -Step 1 -Stage "����" -Detail "� WORK/BROKEN ������ ��� �������� ��� ����� ��������."
        Write-Title $scopeLabel
        Write-Warn "� WORK/BROKEN ������ ��� �������� ��� ����� ��������."
        return
    }

    $managedService = Get-Service -Name "zapret" -ErrorAction SilentlyContinue
    $managedServiceWasRunning = ($managedService -and $managedService.Status -eq "Running")
    try {
        Initialize-ScenarioProgress -Scenario $scopeLabel -TotalSteps ($candidates.Count + 2)
        Write-Title $scopeLabel

    Write-RuntimeStatus -Status "running" -Stage "����������" -Detail "������ runtime � �������� ������� ������ �� discord.com:443."
    $preTestSanitization = Invoke-PreTestSanitization -LogPath $Runtime.LogPath
    Add-LogLine -LogPath $Runtime.LogPath -Text ("PRETEST SANITIZE: services={0}; processes={1}; dns=flushed; winsock={2}" -f @($preTestSanitization.stopped_services).Count, @($preTestSanitization.stopped_processes).Count, $(if ($preTestSanitization.winsock_reset) { "reset" } else { "skipped" }))
    Enable-TcpTimestamps
    [void](Ensure-ConfigRepositoryStructure -BundlePath $BundlePath)

    Close-LogPanel
    Write-Host "�������� ��� ������:" -ForegroundColor Yellow
    $baseline = Test-GxDiscord443Light -CurlPath $CurlPath -Attempts 3 -RequiredSuccesses 2
    Add-LogLine -LogPath $Runtime.LogPath -Text ("LIGHT BASELINE: status={0}; success={1}/3" -f $baseline.status, $baseline.successful_attempts)
    foreach ($attempt in @($baseline.attempts)) {
        Write-Host ("  ������� {0}/3: {1}��  {2}" -f $attempt.number, $attempt.time_ms, $attempt.status) -ForegroundColor $(if ($attempt.status -eq "OK") { "Green" } else { "DarkYellow" })
    }
    if ($baseline.status -eq "OK") {
        throw "discord.com:443 ��� �������� ��� ������ ($($baseline.successful_attempts)/3). ������ ���������� ������� ������� ����������."
    }
    Write-Host "  Baseline: BLOCKED. ������� �������� ��������." -ForegroundColor Yellow
    Write-Host ""

    Close-LogPanel
    Write-Host ("������� ��������: {0} (����������: {1})" -f $inventory.RawCount, $inventory.UniqueCount) -ForegroundColor Gray
    Write-Host "��� ������� �������: 3 ������� HTTPS/TLS, WORK ��� ���������� 2/3 ��� 3/3." -ForegroundColor DarkGray
    Write-Host ""
    $summary = Invoke-QuickSeedSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $inventory -PersistClassification -SimpleOutput -StageName "�������� discord.com:443"

    Save-QuickSeedState -StatePath $Runtime.StatePath -Summary $summary -NetworkFingerprint $NetworkFingerprint
    Show-QuickSeedSummary -Summary $summary
    Close-LogPanel

        if ($summary.RecommendedResult) {
            Write-Info "˸���� Discord-���� �� ������ ����������: ��� ���� ����� ������ �������� Discord, YouTube � League."
        }
        Write-RuntimeStatus -Status "completed" -Percent 100 -Stage "������" -Detail "������� ��������� � WORK � BROKEN."
    } finally {
        if ($managedServiceWasRunning) {
            $serviceAfter = Get-Service -Name "zapret" -ErrorAction SilentlyContinue
            if ($serviceAfter -and $serviceAfter.Status -ne "Running") {
                try {
                    Start-Service -Name "zapret" -ErrorAction Stop
                    Add-LogLine -LogPath $Runtime.LogPath -Text "LIGHT RESTORE: managed zapret service restarted."
                } catch {
                    Add-LogLine -LogPath $Runtime.LogPath -Text ("LIGHT RESTORE FAILED: {0}" -f $_.Exception.Message)
                    Write-Warn "�� ������� ������������ ����� ���������� ������ zapret: $($_.Exception.Message)"
                }
            }
        }
    }
}

function Try-UseCachedSelection {
    param(
        [string]$BundlePath,
        [string]$StatePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$NetworkFingerprint
    )

    if (-not (Test-LocalRuntimeBootstrap -StatePath $StatePath -BundlePath $BundlePath)) {
        return $null
    }

    $verifiedState = Read-JsonFile -Path (Join-Path $StatePath "verified-configs.json")
    if ($verifiedState) {
        $verifiedFingerprint = [string](Get-ObjectPropertyValue -InputObject $verifiedState -Name "network_fingerprint" -Default "")
        $verifiedRecommended = Get-ObjectPropertyValue -InputObject $verifiedState -Name "recommended" -Default $null
        if (($verifiedFingerprint -eq $NetworkFingerprint) -and $verifiedRecommended) {
            $verifiedEligible = [bool](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "selection_eligible" -Default $true)
            $verifiedUsable = [bool](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "works" -Default $true)))
            $verifiedClass = Normalize-GxPrimaryStatus -Status ([string](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "profile_class" -Default "")) -Usable:$verifiedUsable
            if (-not $verifiedEligible -or ($verifiedClass -and -not (Test-ProfileClassSelectable -ProfileClass $verifiedClass))) {
                Write-Warn "������������ ������������ ���������: ������� ������ �� ��������� usable ��� REAL USER MODE."
            } else {
            $verifiedPath = [string](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "path" -Default "")
            $verifiedName = [string](Get-ObjectPropertyValue -InputObject $verifiedRecommended -Name "name" -Default "")
            if (-not [string]::IsNullOrWhiteSpace($verifiedPath) -and (Test-Path -LiteralPath $verifiedPath)) {
                $verifiedConfig = [PSCustomObject]@{
                    Name = if ([string]::IsNullOrWhiteSpace($verifiedName)) { [IO.Path]::GetFileNameWithoutExtension($verifiedPath) } else { $verifiedName }
                    Path = $verifiedPath
                    Priority = -2
                    Source = "verified-cache"
                    Tier = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $verifiedPath
                }

                Write-Info ("�������� ��������������� ������� ������ �� ����: {0}" -f $verifiedConfig.Name)
                $verifiedResult = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $verifiedConfig -LogPath $LogPath -StatePath $StatePath -PersistClassification
                if ($verifiedResult.IsWorking) {
                    Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $verifiedResult -HealthResult $verifiedResult.HealthReport -Succeeded $true
                    Write-Ok ("������������ ������� ������ ������������: {0}" -f $verifiedConfig.Name)
                    return $verifiedResult
                }
                Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $verifiedResult -HealthResult $verifiedResult.HealthReport -Succeeded $false
            }
            }
        }
    }

    $candidateStates = @(
        (Read-JsonFile -Path (Join-Path $StatePath "selected-config.json")),
        $null
    )

    $profiles = Read-JsonFile -Path (Join-Path $StatePath "profiles-by-network.json")
    if ($profiles -and $profiles.PSObject.Properties.Name -contains $NetworkFingerprint) {
        $candidateStates[1] = $profiles.$NetworkFingerprint.universal
    }

    foreach ($state in $candidateStates) {
        if (-not $state) { continue }
        $stateFingerprint = [string](Get-ObjectPropertyValue -InputObject $state -Name "network_fingerprint" -Default $NetworkFingerprint)
        if ($stateFingerprint -ne $NetworkFingerprint) { continue }
        $stateEligible = [bool](Get-ObjectPropertyValue -InputObject $state -Name "selection_eligible" -Default $true)
        $stateUsable = [bool](Get-ObjectPropertyValue -InputObject $state -Name "usable" -Default ([bool](Get-ObjectPropertyValue -InputObject $state -Name "works" -Default $true)))
        $stateClass = Normalize-GxPrimaryStatus -Status ([string](Get-ObjectPropertyValue -InputObject $state -Name "profile_class" -Default "")) -Usable:$stateUsable
        if (-not $stateEligible -or ($stateClass -and -not (Test-ProfileClassSelectable -ProfileClass $stateClass))) {
            continue
        }

        $cachedConfigPath = Resolve-ConfigPathFromState -BundlePath $BundlePath -State $state
        $cachedConfigName = [string](Get-ObjectPropertyValue -InputObject $state -Name "config_name" -Default "")
        if ([string]::IsNullOrWhiteSpace($cachedConfigPath) -or -not (Test-Path -LiteralPath $cachedConfigPath)) {
            continue
        }

        $config = [PSCustomObject]@{
            Name = if ([string]::IsNullOrWhiteSpace($cachedConfigName)) { [IO.Path]::GetFileNameWithoutExtension($cachedConfigPath) } else { $cachedConfigName }
            Path = $cachedConfigPath
            Priority = -1
            Source = "cache"
            Tier = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $cachedConfigPath
        }

        Write-Info ("������� �������� ��������� ������� ������: {0}" -f $config.Name)
        $result = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $config -LogPath $LogPath -StatePath $StatePath -PersistClassification
        if (Test-ResultAllowedForCurrentMode -Result $result) {
            Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $result -HealthResult $result.HealthReport -Succeeded $true
            Write-Ok ("����������� ������ �� ��� ��������: {0}" -f $config.Name)
            return $result
        }
        Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $result -HealthResult $result.HealthReport -Succeeded $false
        if ($result.IsWorking) {
            Write-Warn ("����������� ������ {0} �������� strict-check, �� �������� �� REAL USER MODE ��-�� ����������� ��������� UDP/RTC." -f $config.Name)
        }
    }

    return $null
}

function Get-ActiveKnownProfileResult {
    param(
        [string]$BundlePath,
        [string]$StatePath
    )

    $bundlePrefix = $BundlePath.TrimEnd('\') + '\'
    $activeProcesses = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue | Where-Object {
        $exePath = [string]$_.ExecutablePath
        -not [string]::IsNullOrWhiteSpace($exePath) -and $exePath.StartsWith($bundlePrefix, [StringComparison]::OrdinalIgnoreCase)
    })
    if ($activeProcesses.Count -eq 0) { return $null }

    $inventory = Get-RepositoryConfigInventory -BundlePath $BundlePath
    foreach ($candidate in @($inventory.Candidates | Sort-Object @{ Expression = { if ($_.Tier -eq 'work') { 0 } else { 1 } } }, Priority, Name)) {
        $expectedArguments = [string](Get-ObjectPropertyValue -InputObject $candidate -Name 'WinwsArguments' -Default '')
        if ([string]::IsNullOrWhiteSpace($expectedArguments)) { continue }

        $matchingProcess = $activeProcesses | Where-Object {
            Test-WinwsCommandLineMatch -ProcessCommandLine ([string]$_.CommandLine) -ExpectedArguments $expectedArguments
        } | Select-Object -First 1
        if (-not $matchingProcess) { continue }

        return [PSCustomObject]@{
            Config = $candidate
            WinwsArguments = $expectedArguments
            WinwsExePath = [string](Get-ObjectPropertyValue -InputObject $candidate -Name 'WinwsExePath' -Default $matchingProcess.ExecutablePath)
            WinwsWorkingDirectory = [string](Get-ObjectPropertyValue -InputObject $candidate -Name 'WinwsWorkingDirectory' -Default (Split-Path -Parent $matchingProcess.ExecutablePath))
            Score = 0
            OkCount = 0
            FailCount = 0
            UnsupportedCount = 0
            Phase = 'active-runtime-match'
            Bucket = [string]$candidate.Tier
            IsWorking = $true
            Usable = $true
            SavedState = Read-JsonFile -Path (Join-Path $StatePath 'selected-config.json')
            ActiveProcessId = [int]$matchingProcess.ProcessId
        }
    }

    return $null
}

function Select-GuaranteedWorkingConfig {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [string]$NetworkFingerprint,
        [switch]$DeepSearch
    )

    $null = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath

    $discordSafeDefault = Try-UseDiscordSafeRealtimeDefault -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath
    if ($discordSafeDefault) {
        return $discordSafeDefault
    }

    if (-not $DeepSearch) {
        $cached = Try-UseCachedSelection -BundlePath $BundlePath -StatePath $StatePath -CurlPath $CurlPath -LogPath $LogPath -NetworkFingerprint $NetworkFingerprint
        if ($cached) {
            return $cached
        }
    }

    $workCandidates = @(Get-RepositoryConfigCandidates -BundlePath $BundlePath -WorkOnly)
    $workingResults = New-Object System.Collections.Generic.List[object]
    foreach ($candidate in $workCandidates) {
        $result = Test-ConfigStrictHealth -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -StatePath $StatePath -PersistClassification
        if ($result.IsWorking) {
            [void]$workingResults.Add($result)
        }
    }

    $bestWork = Select-BestStrictResult -Results ($workingResults.ToArray())
    if ($bestWork) {
        return $bestWork
    }

    if (Test-GxRealUserMode) {
        throw "� ����� WORK �� �������� ��������� ��������. ��������� ONE-CLICK ��� ������ ��������."
    }

    Write-Warn "� WORK �� �������� ������� ��������. �������� ������� �� BROKEN."
    $summary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -PersistClassification -DisableArchiveGate
    if (-not $summary.RecommendedResult) {
        throw "�������������� ������� ������� �� �������."
    }
    return $summary.RecommendedResult
}

function Show-ResultSummary {
    param(
        [object]$SelectedResult,
        [object]$ListResult,
        [object]$PostCheckResult,
        [string]$NetworkFingerprint
    )

    Write-Title "����"

    if ($SelectedResult) {
        Write-Ok ("�������� ������: {0}" -f $SelectedResult.Config.Name)
    }

    $liveListsPath = if (-not [string]::IsNullOrWhiteSpace($script:CurrentBundlePath)) { Join-Path $script:CurrentBundlePath "profiles\lists" } else { "" }
    if (-not [string]::IsNullOrWhiteSpace($liveListsPath) -and (Test-Path -LiteralPath $liveListsPath)) {
        $selectedPath = Join-Path $liveListsPath "selected.txt"
        $ultimatePath = Join-Path $liveListsPath "list-ultimate.txt"
        $selectedCount = if (Test-Path -LiteralPath $selectedPath) { @(Get-Content -LiteralPath $selectedPath | Where-Object { $_.Trim() -and -not $_.Trim().StartsWith('#') -and -not $_.Trim().StartsWith(';') }).Count } else { 0 }
        $ultimateCount = if (Test-Path -LiteralPath $ultimatePath) { @(Get-Content -LiteralPath $ultimatePath | Where-Object { $_.Trim() -and -not $_.Trim().StartsWith('#') -and -not $_.Trim().StartsWith(';') }).Count } else { 0 }
        Write-Info ("���������� �������: {0}" -f $selectedCount)
        Write-Info ("������� � list-ultimate: {0}" -f $ultimateCount)
    } elseif ($ListResult -and $ListResult.rebuild) {
        Write-Info ("���������� �������: {0}" -f $ListResult.rebuild.SelectedListCount)
        Write-Info ("������� � list-ultimate: {0}" -f $ListResult.rebuild.UltimateEntries)
    }

    if (-not [string]::IsNullOrWhiteSpace($NetworkFingerprint)) {
        Write-Info ("��������� ����: {0}" -f $NetworkFingerprint)
    }

    if (-not [string]::IsNullOrWhiteSpace($script:CurrentBundlePath) -and (Test-Path -LiteralPath $script:CurrentBundlePath)) {
        $repo = Get-ConfigRepositoryPaths -BundlePath $script:CurrentBundlePath
        $workCount = if (Test-Path -LiteralPath $repo.WorkPath) { @(Get-ChildItem -LiteralPath $repo.WorkPath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count } else { 0 }
        $brokenCount = if (Test-Path -LiteralPath $repo.BrokenPath) { @(Get-ChildItem -LiteralPath $repo.BrokenPath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ine "service.bat" }).Count } else { 0 }
        Write-Info ("����� ��������: WORK {0} | BROKEN {1}" -f $workCount, $brokenCount)
    }

    if ($PostCheckResult) {
        if ($PostCheckResult.overall_status -eq "WORK") {
            Write-Ok ("������: {0}" -f $PostCheckResult.display_status)
        } else {
            Write-Fail ("������: {0}" -f $PostCheckResult.display_status)
        }
        Write-Info ("�������� ��������: {0}/{1}" -f $PostCheckResult.passed_targets, $PostCheckResult.total_targets)
        Write-Info ("����������� ��������: {0}/{1}" -f $PostCheckResult.critical_targets_passed, $PostCheckResult.critical_targets_total)
        Write-Info ("Confidence score: {0}%" -f $PostCheckResult.confidence_score)
        foreach ($reason in @($PostCheckResult.why_not_working)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$reason)) {
                Write-Warn ("�������: {0}" -f $reason)
            }
        }
        foreach ($signal in @([string[]](Get-ObjectPropertyValue -InputObject $PostCheckResult -Name "soft_signals" -Default @()))) {
            if (-not [string]::IsNullOrWhiteSpace($signal)) {
                Write-Info ("������: {0}" -f $signal)
            }
        }

        $readyMessage = if ([bool](Get-ObjectPropertyValue -InputObject $PostCheckResult -Name "autostart_enabled" -Default $false)) {
            "��������� ���: �� ������. ���������� ��� �������."
        } else {
            "��������� ���: �� ������. ��� ������� ����� �������� ���������� ������� �����."
        }
        switch ([string]$PostCheckResult.overall_status) {
            "WORK" { Write-Ok $readyMessage }
            "FULLY_WORKING" { Write-Ok $readyMessage }
            "PARTIAL" { Write-Warn "��������� ���: ������� �������������� ��� ������ �������� ��������." }
            default { Write-Warn "��������� ���: ����� � ��������������, ����� ��� ������������� � ������ ��������." }
        }
    }
}

function Complete-SelectedWorkingInstall {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint,
        [object]$SelectedResult,
        [object]$ListResult,
        [bool]$EnableAutostart,
        [bool]$EnableMaintenance,
        [bool]$EnableMonitor,
        [int]$PrepareStep,
        [int]$ApplyStep,
        [int]$FinalStep
    )

    Set-ScenarioProgress -Step $PrepareStep -Stage "���������� �������" -Detail "���������� voice hosts � ��������� ������� ��� �������� �����������."
    $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $Runtime.BackupsPath
    if ($EnableMaintenance) {
        Register-MaintenanceTasks -ProjectRoot $ResolvedRoot
    } else {
        Unregister-MaintenanceTasks -Quiet | Out-Null
        Write-Warn "���������������� ���������."
    }
    if ($EnableMonitor) {
        Register-GxMonitorTask -ProjectRoot $ResolvedRoot
    }

    Set-ScenarioProgress -Step $ApplyStep -Stage "���������� �������" -Detail ("�������� {0}" -f $SelectedResult.Config.Name)
    $postCheck = Apply-SelectedConfig -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -SelectedResult $SelectedResult -EnableAutostart $EnableAutostart

    $rollback = Try-RollbackToSavedProfile -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -SelectedResult $SelectedResult -PostCheckResult $postCheck -EnableAutostart $EnableAutostart
    if ($rollback.RolledBack) {
        $SelectedResult = $rollback.SelectedResult
        $postCheck = $rollback.PostCheckResult
    }

    if ($postCheck -and $postCheck.overall_status -eq "WORK") {
        $unsafeReasons = @(Get-UnsafeProfileReasons -WinwsArguments ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WinwsArguments" -Default "")) -ConfigName ([string](Get-ObjectPropertyValue -InputObject $SelectedResult.Config -Name "Name" -Default "")))
        Set-GxObjectProperty -InputObject $SelectedResult -Name "HealthReport" -Value $postCheck
        Set-GxObjectProperty -InputObject $SelectedResult -Name "UnsafeReasons" -Value @($unsafeReasons)
        Set-GxObjectProperty -InputObject $SelectedResult -Name "RiskFlags" -Value @($unsafeReasons)
        Set-GxObjectProperty -InputObject $SelectedResult -Name "Score" -Value ([int]$postCheck.confidence_score)
        Set-GxObjectProperty -InputObject $SelectedResult -Name "OkCount" -Value ([int]$postCheck.passed_targets)
        Set-GxObjectProperty -InputObject $SelectedResult -Name "FailCount" -Value (@($postCheck.failed_targets).Count)
        $SelectedResult = Repair-StrictResultConsistency -BundlePath $BundlePath -Result $SelectedResult -LogPath $Runtime.LogPath
    }

    $latestListResult = if ($ListResult) { $ListResult } else { Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json") }
    Save-State -StatePath $Runtime.StatePath -BundlePath $BundlePath -SelectedResult $SelectedResult -NetworkFingerprint $NetworkFingerprint -AutostartEnabled $EnableAutostart -MaintenanceEnabled $EnableMaintenance -ListResult $latestListResult -PostCheckResult $postCheck
    if ($postCheck -and $postCheck.overall_status -eq "WORK") {
        Save-LocalRuntimeBootstrap -StatePath $Runtime.StatePath -BundlePath $BundlePath -NetworkFingerprint $NetworkFingerprint -LastMode "runtime-applied"
    }

    Set-ScenarioProgress -Step $FinalStep -Stage "����" -Detail "�������� ��������� � ��������� ���������."
    Show-ResultSummary -SelectedResult $SelectedResult -ListResult $latestListResult -PostCheckResult $postCheck -NetworkFingerprint $NetworkFingerprint
    Write-Ok ("�������� voice hosts: {0}" -f $hostsResult.source)
    Write-Ok "��������� ���������."

    return [PSCustomObject]@{
        SelectedResult = $SelectedResult
        PostCheckResult = $postCheck
        ListResult = $latestListResult
        HostsResult = $hostsResult
    }
}

function Invoke-OneClickWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint
    )

    Write-Title "ONE-CLICK ��� ��������"
    Write-RealtimeReloadGuard -BundlePath $BundlePath -ScenarioName "ONE-CLICK"

    Set-ScenarioProgress -Step 1 -Stage "���������������" -Detail "�������� �����, ������ � ������� �����������."
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -SkipProfileInventory

    $allowFastPath = Test-LocalRuntimeBootstrap -StatePath $Runtime.StatePath -BundlePath $BundlePath
    if (-not $allowFastPath) {
        Write-Info "������ ������ �� ���� �� ��� ����� ��� � �����. ��������� fast-path � ������� ��������� SAFE-���� ������."
    }

    if ($allowFastPath) {
        Set-ScenarioProgress -Step 2 -Stage "������� SAFE path" -Detail "������� �������� ������� runtime � ��������� SAFE-���� ��� ������� discovery."
        $fastCheck = Run-PostInstallChecks -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -ExpectService:$false -FastPathMode
        $savedSelection = $null
        if (($fastCheck.overall_status -eq "WORK") -and $fastCheck.process_running) {
            $savedSelection = Get-ActiveKnownProfileResult -BundlePath $BundlePath -StatePath $Runtime.StatePath
            if (-not $savedSelection) {
                Write-Warn '�������� ����� ��������, �� ��� ��������� ������ �� ������� �� � ����� �������� �������. �� ���������� ��������� ������� ����.'
                Add-LogLine -LogPath $Runtime.LogPath -Text 'ONE-CLICK fast-path rejected: active winws did not match repository inventory.'
            }
        }

        if ($savedSelection) {
            try {
                $unsafeReasons = @(Get-UnsafeProfileReasons -WinwsArguments ([string]$savedSelection.WinwsArguments) -ConfigName ([string]$savedSelection.Config.Name))
                Set-GxObjectProperty -InputObject $savedSelection -Name 'HealthReport' -Value $fastCheck
                Set-GxObjectProperty -InputObject $savedSelection -Name 'UnsafeReasons' -Value @($unsafeReasons)
                Set-GxObjectProperty -InputObject $savedSelection -Name 'RiskFlags' -Value @($unsafeReasons)
                Set-GxObjectProperty -InputObject $savedSelection -Name 'Score' -Value ([int]$fastCheck.confidence_score)
                Set-GxObjectProperty -InputObject $savedSelection -Name 'OkCount' -Value ([int]$fastCheck.passed_targets)
                Set-GxObjectProperty -InputObject $savedSelection -Name 'FailCount' -Value (@($fastCheck.failed_targets).Count)
                $savedSelection = Repair-StrictResultConsistency -BundlePath $BundlePath -Result $savedSelection -PersistClassification -LogPath $Runtime.LogPath

                $savedState = Get-ObjectPropertyValue -InputObject $savedSelection -Name 'SavedState' -Default $null
                Save-State -StatePath $Runtime.StatePath -BundlePath $BundlePath -SelectedResult $savedSelection -NetworkFingerprint $NetworkFingerprint `
                    -AutostartEnabled ([bool](Get-ObjectPropertyValue -InputObject $savedState -Name 'autostart_enabled' -Default $false)) `
                    -MaintenanceEnabled ([bool](Get-ObjectPropertyValue -InputObject $savedState -Name 'maintenance_enabled' -Default $false)) `
                    -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath 'lists-state.json')) -PostCheckResult $fastCheck
                Save-LocalRuntimeBootstrap -StatePath $Runtime.StatePath -BundlePath $BundlePath -NetworkFingerprint $NetworkFingerprint -LastMode 'one-click-fast-path'
            } catch {
                Add-LogLine -LogPath $Runtime.LogPath -Text ("ONE-CLICK fast-path state sync failed: {0}" -f $_.Exception.Message)
            }
            Set-ScenarioProgress -Step 11 -Stage "����" -Detail "������� SAFE runtime ��� ��������. ������ discovery �� �����."
            Show-ResultSummary -SelectedResult $savedSelection -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")) -PostCheckResult $fastCheck -NetworkFingerprint $NetworkFingerprint
            Write-Ok "ONE-CLICK: ������� SAFE ������� ��� ��������, heavy discovery ��������."
            return
        }

        $cachedSelection = Try-UseCachedSelection -BundlePath $BundlePath -StatePath $Runtime.StatePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -NetworkFingerprint $NetworkFingerprint
        if ($cachedSelection) {
            Write-Info "��������� SAFE-���� ����� ���� ������� �������. ������ discovery �� �����."
            $deployment = Complete-SelectedWorkingInstall -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -SelectedResult $cachedSelection -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")) -EnableAutostart $false -EnableMaintenance $false -EnableMonitor $false -PrepareStep 3 -ApplyStep 4 -FinalStep 11
            if ($deployment.PostCheckResult -and $deployment.PostCheckResult.overall_status -eq "WORK") {
                Write-Ok "ONE-CLICK �������� �� fast path: ������������ SAFE-������� ����������� � ��������."
            } else {
                Write-Fail "������������ SAFE-������� ��������, �� �������� �������� �� ����������� ���������� ������."
            }
            return
        }

        $safePool = @(Get-SafePoolCandidates -StatePath $Runtime.StatePath -NetworkFingerprint $NetworkFingerprint)
        if (@($safePool).Count -gt 0) {
            Set-ScenarioProgress -Step 2 -Stage "������� SAFE path" -Detail ("�������� top-{0} SAFE fallback ��� ������� sweep." -f [Math]::Min(3, @($safePool).Count))
            Write-Info ("������ ��������� SAFE pool: {0} �������� ��� ���� ����." -f @($safePool).Count)
            $rotated = Try-UseSafePoolRotation -BundlePath $BundlePath -StatePath $Runtime.StatePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -NetworkFingerprint $NetworkFingerprint -Limit 3
            if ($rotated) {
                Write-Info "SAFE fallback pool ����� ������� �������. ������ discovery �� �����."
                $deployment = Complete-SelectedWorkingInstall -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -SelectedResult $rotated -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")) -EnableAutostart $false -EnableMaintenance $false -EnableMonitor $false -PrepareStep 3 -ApplyStep 4 -FinalStep 11
                if ($deployment.PostCheckResult -and $deployment.PostCheckResult.overall_status -eq "WORK") {
                    Write-Ok "ONE-CLICK �������� �� fast path: SAFE fallback �������� ��� ������� sweep."
                } else {
                    Write-Fail "SAFE fallback ��������, �� �������� ������� �������� �� ����������� ���������� ������."
                }
                return
            }

            Write-Warn "SAFE pool �� �����. �������� � ������� discovery � ���������� ��������� ����."
        }
    }

    Set-ScenarioProgress -Step 2 -Stage "����� ����� ��������" -Detail "��������� WORK � BROKEN � ���������� ���������."
    $repoInfo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    foreach ($movedFile in @($repoInfo.MovedFiles)) {
        Write-Info ("������������: {0}" -f $movedFile)
    }
    $workReset = Reset-WorkConfigsToArchive -BundlePath $BundlePath
    if ($workReset.MovedCount -gt 0) {
        Write-Info ("WORK -> BROKEN: ���������� �������� {0}" -f $workReset.MovedCount)
    } else {
        Write-Info "WORK ��� ������, ���������� ����� �������� �� �������������."
    }

    Set-ScenarioProgress -Step 3 -Stage "������� �������" -Detail "������ ������ ������, �������� � ������ ������� ���������."
    Reset-BypassState
    Enable-TcpTimestamps
    try { Unregister-MaintenanceTasks -Quiet | Out-Null } catch {}
    try { Unregister-ScheduledTask -TaskName $script:MonitorTaskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
    try { [void](Remove-DiscordVoiceHosts) } catch {}
    Write-Ok "������ ������, ������� ������ � managed hosts �������."

    Set-ScenarioProgress -Step 4 -Stage "���������� �������" -Detail "������������� �������� ������ � ����������� list-ultimate."
    $listResult = Update-CoreLists -BundlePath $BundlePath
    Save-ListState -StatePath $Runtime.StatePath -ListResult $listResult

    Set-ScenarioProgress -Step 5 -Stage "Baseline ��� ������" -Detail "��������, ��� ������� �������� ��� zapret �� ���� ����."
    $baselineReport = Invoke-BaselineHealthCheck -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath

    Set-ScenarioProgress -Step 6 -Stage "������� Discord-�����" -Detail "�������� ������� �� BROKEN � �������� ������� � WORK."
    $archiveInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -ArchiveOnly
    if (-not $archiveInventory.Candidates -or @($archiveInventory.Candidates).Count -eq 0) {
        throw "� BALANCED / ARCHIVE ��� �������� ��� one-click ������."
    }
    $quickSummary = Invoke-QuickSeedSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $archiveInventory -PersistClassification -UpdateScenarioProgress -FixedProgressStep 6 -StageName "������� Discord-�����"
    Save-QuickSeedState -StatePath $Runtime.StatePath -Summary $quickSummary -NetworkFingerprint $NetworkFingerprint
    Show-QuickSeedSummary -Summary $quickSummary

    $selected = $null
    $finalVerificationSummary = $null

    Set-ScenarioProgress -Step 7 -Stage "������� �������� SAFE / WORK" -Detail "�������� ������� safe-���������� �� ������� Discord + YouTube."
    $workInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -WorkOnly
    if ($workInventory.UniqueCount -gt 0) {
        $workSummary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $workInventory -WorkOnly -PersistClassification -UpdateScenarioProgress -FixedProgressStep 7
        $selected = $workSummary.RecommendedResult
        $finalVerificationSummary = $workSummary
    } else {
        Write-Warn "����� �������� ������ WORK ����. �������� � ������ �������� BROKEN."
    }

    if (-not $selected) {
        Set-ScenarioProgress -Step 8 -Stage "������ �������� BROKEN" -Detail "�������� ������� �������� ��������, �� ��������� ������� �����."
        $fallbackArchiveInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -ArchiveOnly
        if ($fallbackArchiveInventory.UniqueCount -gt 0) {
            $fallbackSummary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $fallbackArchiveInventory -PersistClassification -DisableArchiveGate -UpdateScenarioProgress -FixedProgressStep 8
            if ($fallbackSummary.RecommendedResult) {
                $selected = $fallbackSummary.RecommendedResult
                $finalVerificationSummary = $fallbackSummary
            }
        }
    } else {
        Set-ScenarioProgress -Step 8 -Stage "������ �������� BROKEN" -Detail "���������: ������� ������ ��� ������."
        Write-Info "�������������� �������� BROKEN �� ������������: WORK ��� �������� ������� �������."
    }

    if (-not $selected) {
        if ($finalVerificationSummary) {
            Show-VerificationSummary -Summary $finalVerificationSummary -BaselineReport $baselineReport
        }
        throw "ONE-CLICK �� ����� �������������� ������� ������ ��� ���� ����."
    }

    if ($finalVerificationSummary) {
        Save-VerificationState -StatePath $Runtime.StatePath -Summary $finalVerificationSummary -NetworkFingerprint $NetworkFingerprint -BaselineReport $baselineReport
        Show-VerificationSummary -Summary $finalVerificationSummary -BaselineReport $baselineReport
    }

    Write-Ok ("ONE-CLICK ������ ������ �������: {0}" -f $selected.Config.Name)
    Write-Info "�������� ������� ������ ��� ������� ������. ���������� � ������� ������ �� ���������� �������������."

    $deployment = Complete-SelectedWorkingInstall -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -SelectedResult $selected -ListResult $listResult -EnableAutostart $false -EnableMaintenance $false -EnableMonitor $false -PrepareStep 9 -ApplyStep 10 -FinalStep 11
    if ($deployment.PostCheckResult -and $deployment.PostCheckResult.overall_status -eq "WORK") {
        Write-Ok "ONE-CLICK ��������: ������ ������������ ��� ��������� �����������."
    } else {
        Write-Fail "ONE-CLICK ��������, �� �������� ������� �������� �� ����������� ������ ������."
    }
}

function Invoke-FreshStartWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint,
        [switch]$DeepForensic
    )

    Write-Title $(if ($DeepForensic) { "DEEP FORENSIC REBUILD" } else { "����� ����� ������� �������" })
    Write-RealtimeReloadGuard -BundlePath $BundlePath -ScenarioName $(if ($DeepForensic) { "Deep forensic rebuild" } else { "������ ��� � ����" })
    if ($DeepForensic) {
        Write-Info "DEEP FORENSIC MODE: quick-seed ��� ������ ��������; ���� rebuild inventory ���� � strict verify � classifier risk-flags ��� ������� ����������."
    } else {
        Write-Info "FULL REBUILD FROM SCRATCH: fast-path, selected/recommendation cache, verified-configs reuse, delta-skip � cooldown ���������� state ��������� ���������."
    }

    Set-ScenarioProgress -Step 1 -Stage "����� ��������� ������" -Detail "������������ �������� bypass � ������ ��������� state ����� ��."
    Reset-BypassState
    try { Unregister-MaintenanceTasks -Quiet | Out-Null } catch {}
    try { Unregister-GxMonitorTask | Out-Null } catch {}
    try { [void](Remove-DiscordVoiceHosts) } catch {}

    $reset = Reset-LocalRuntimeState -StatePath $Runtime.StatePath
    if ($reset.RemovedCount -gt 0) {
        foreach ($removedFile in @($reset.RemovedFiles)) {
            Write-Info ("����� state: ������ {0}" -f $removedFile)
        }
    } else {
        Write-Info "��������� state ��� ������. �������������� ������� �� �������������."
    }

    if ($reset.FailedCount -gt 0) {
        foreach ($failedFile in @($reset.FailedFiles)) {
            Write-Warn ("�� ������� ������� state-����: {0}" -f $failedFile)
        }
    }

    Set-ScenarioProgress -Step 2 -Stage "������� runtime-����" -Detail "������ ��������� runtime- � health-cache ������."
    $runtimeClear = Clear-DirectoryContentsSafe -DirectoryPath $Runtime.RuntimePath
    $healthCacheClear = Clear-DirectoryContentsSafe -DirectoryPath $Runtime.HealthCachePath
    Write-Ok ("��������� ������ �������: state={0}, runtime={1}, health-cache={2}." -f $reset.RemovedCount, $runtimeClear.RemovedCount, $healthCacheClear.RemovedCount)
    if ($runtimeClear.FailedCount -gt 0) {
        foreach ($failedItem in @($runtimeClear.FailedItems)) {
            Write-Warn ("�� ������� ������� runtime-�������: {0}" -f $failedItem)
        }
    }
    if ($healthCacheClear.FailedCount -gt 0) {
        foreach ($failedItem in @($healthCacheClear.FailedItems)) {
            Write-Warn ("�� ������� ������� health-cache �������: {0}" -f $failedItem)
        }
    }

    Set-ScenarioProgress -Step 3 -Stage "������������ ��������" -Detail "������� ��� ��������� � ������ ������� � BROKEN."
    $repoReset = Reset-AllProfilesToArchive -BundlePath $BundlePath
    foreach ($movedFile in @($repoReset.MovedFiles)) {
        Write-Info ("������������ rebuild: {0}" -f $movedFile)
    }
    foreach ($removedFile in @($repoReset.RemovedFiles)) {
        Write-Info ("������ ����� �����/�����: {0}" -f $removedFile)
    }
    Write-Ok ("������� �������������: ���������� {0}, ������� ������/������� {1}." -f $repoReset.MovedCount, $repoReset.RemovedCount)
    Write-Info "������������ ���������: ��� ������� ������������ � ���������� WORK/BROKEN."

    Set-ScenarioProgress -Step 4 -Stage "���������������" -Detail "�������� �����, ������ � ������� �����������."
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -SkipProfileInventory

    Set-ScenarioProgress -Step 5 -Stage "���������� �������" -Detail "������������� ������ ����� ������ rebuild SAFE-����."
    $listResult = Update-CoreLists -BundlePath $BundlePath
    Save-ListState -StatePath $Runtime.StatePath -ListResult $listResult

    Set-ScenarioProgress -Step 6 -Stage "Baseline ��� ������" -Detail "��������, ��� ������� �������� ��� zapret �� ���� ����."
    $baselineReport = Invoke-BaselineHealthCheck -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath

    $archiveInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -ArchiveOnly -SkipUnsafeClassification
    if ($archiveInventory.UniqueCount -le 0) {
        throw "����� ������������ � BALANCED / ARCHIVE �� �������� �������� ��� rebuild."
    }

    Write-Info ("FULL REBUILD inventory: ������� ������ {0} | ���������� �������� {1} | ������ {2}." -f $archiveInventory.RawCount, $archiveInventory.UniqueCount, $archiveInventory.DuplicateProfiles)
    Assert-ConfigCandidateShape -Stage "fresh-start-archive-inventory" -Candidates @($archiveInventory.Candidates) -LogPath $Runtime.LogPath
    Write-RebuildInventoryTrace -LogPath $Runtime.LogPath -Inventory $archiveInventory

    if ($DeepForensic) {
        Set-ScenarioProgress -Step 7 -Stage "Forensic inventory" -Detail "Quick-seed ��������: strict ������� ���� rebuild inventory."
        $strictInventory = $archiveInventory
    } else {
        Set-ScenarioProgress -Step 7 -Stage "Quick seed" -Detail "�������� ������� ����� �� ������� ������ ��� reuse ������� state."
        $quickSummary = Invoke-QuickSeedSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $archiveInventory -PersistClassification -DeferUnsafeClassification -PipelineTrace -UpdateScenarioProgress -FixedProgressStep 7 -StageName "Quick seed ������� rebuild"
        Save-QuickSeedState -StatePath $Runtime.StatePath -Summary $quickSummary -NetworkFingerprint $NetworkFingerprint
        Show-QuickSeedSummary -Summary $quickSummary
        $strictInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -SkipUnsafeClassification
    }
    if ($strictInventory.UniqueCount -le 0) {
        throw $(if ($DeepForensic) { "� rebuild inventory �� �������� �������� ��� forensic strict verify." } else { "����� quick-seed �� �������� surviving �������� ��� strict verify." })
    }

    Set-ScenarioProgress -Step 8 -Stage "Strict verify FULL inventory" -Detail "�������� ��� surviving �������, � �� ������ SAFE / WORK."
    Write-Info ("STRICT rebuild inventory (FULL surviving): ������ {0} | ���������� �������� {1} | ������ {2}." -f $strictInventory.RawCount, $strictInventory.UniqueCount, $strictInventory.DuplicateProfiles)
    Assert-ConfigCandidateShape -Stage "fresh-start-strict-inventory" -Candidates @($strictInventory.Candidates) -LogPath $Runtime.LogPath
    Write-RebuildInventoryTrace -LogPath $Runtime.LogPath -Inventory $strictInventory
    $finalVerificationSummary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $strictInventory -IgnoreHistoricalState -PersistClassification -DeferUnsafeClassification -DisableArchiveGate -PipelineTrace -UpdateScenarioProgress -FixedProgressStep 8

    Set-ScenarioProgress -Step 9 -Stage "�������� ����������" -Detail "�������� ����������, �������� SAFE pool � �������� state ��� auto-apply."

    if (-not $finalVerificationSummary) {
        throw "������ rebuild �� ���� ������������ �������� verification summary."
    }
    Assert-SweepSummaryInvariants -Stage "fresh-start-final-summary" -Summary $finalVerificationSummary -LogPath $Runtime.LogPath

    Save-VerificationState -StatePath $Runtime.StatePath -Summary $finalVerificationSummary -NetworkFingerprint $NetworkFingerprint -BaselineReport $baselineReport
    if (@($finalVerificationSummary.WorkingResults).Count -gt 0) {
        Save-LocalRuntimeBootstrap -StatePath $Runtime.StatePath -BundlePath $BundlePath -NetworkFingerprint $NetworkFingerprint -LastMode "full-rebuild"
    }

    Show-VerificationSummary -Summary $finalVerificationSummary -BaselineReport $baselineReport
    if ($finalVerificationSummary.RecommendedResult) {
        Write-Ok ("�������� SAFE-���� ��������. ��������������� �������: {0}" -f $finalVerificationSummary.RecommendedResult.Config.Name)
    } else {
        Write-Warn "�������� SAFE-���� ��������, �� ������� ������������ �� �������."
    }
}

function Invoke-InstallWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint,
        [switch]$DeepSearchMode,
        [switch]$ForceDefaults,
        [object]$ForceSelectedResult
    )

    Write-RealtimeReloadGuard -BundlePath $BundlePath -ScenarioName $(if ($ForceDefaults) { "��������������" } else { "���������" })
    Set-ScenarioProgress -Step 1 -Stage "���������������" -Detail "�������� �����, ������ � ������� ����."
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath

    $allowFastPath = Test-LocalRuntimeBootstrap -StatePath $Runtime.StatePath -BundlePath $BundlePath
    if (-not $allowFastPath -and -not $ForceSelectedResult -and -not $DeepSearchMode) {
        Write-Info "������ ������ �� ���� �� ��� ����� ��� � �����. ��������� fast-path � ������������ SAFE-�������."
    }

    $precheckedSafePath = $false
    if ($allowFastPath -and -not $ForceSelectedResult -and -not $DeepSearchMode) {
        Set-ScenarioProgress -Step 2 -Stage "������� SAFE path" -Detail "�������� ������� runtime � ��������� SAFE-���� ��� ������� reset/reverify."
        if (-not $ForceDefaults) {
            $fastCheck = Run-PostInstallChecks -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -ExpectService:$false -FastPathMode
            if (($fastCheck.overall_status -eq "WORK") -and $fastCheck.process_running) {
                $savedSelection = $null
                try {
                    $savedSelection = Get-SavedSelectionResult -BundlePath $BundlePath -StatePath $Runtime.StatePath
                    if ($savedSelection) {
                        Update-SafePoolEntryFromSelection -StatePath $Runtime.StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $savedSelection -HealthResult $fastCheck -Succeeded $true
                    }
                } catch {
                }
                Set-ScenarioProgress -Step 3 -Stage "����" -Detail "������� SAFE runtime ��� ��������. ��������� ��������� �� �����."
                Show-ResultSummary -SelectedResult $savedSelection -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")) -PostCheckResult $fastCheck -NetworkFingerprint $NetworkFingerprint
                Write-Ok "��������� ���������: ������� SAFE-������� ��� ��������."
                return
            }
        }

        $precheckedSafePath = $true
        $cachedSelection = Try-UseCachedSelection -BundlePath $BundlePath -StatePath $Runtime.StatePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -NetworkFingerprint $NetworkFingerprint
        if (-not $cachedSelection) {
            $cachedSelection = Try-UseSafePoolRotation -BundlePath $BundlePath -StatePath $Runtime.StatePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -NetworkFingerprint $NetworkFingerprint -Limit 3
        }
        if ($cachedSelection) {
            Write-Info "��������� SAFE-���� ����� ���� ������� �������. ������ ���������� �� �����."
            $deployment = Complete-SelectedWorkingInstall -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -SelectedResult $cachedSelection -ListResult (Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")) -EnableAutostart $false -EnableMaintenance $false -EnableMonitor $false -PrepareStep 3 -ApplyStep 4 -FinalStep 5
            if ($deployment.PostCheckResult -and $deployment.PostCheckResult.overall_status -eq "WORK") {
                Write-Ok "��������� ��������� �� fast path: SAFE-������� ����������� � ��������."
            } else {
                Write-Fail "SAFE-������� ��������, �� �������� �������� �� ����������� ���������� ������."
            }
            return
        }
    }

    Set-ScenarioProgress -Step 2 -Stage "���������� �����" -Detail "������������ ������������� ������ � ���������� ������� ��������."
    Reset-BypassState
    Enable-TcpTimestamps
    $repoInfo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    foreach ($movedFile in @($repoInfo.MovedFiles)) {
        Write-Info ("������������: {0}" -f $movedFile)
    }
    Write-Ok "������� ���������� ���������."

    $listResult = $null
    if (-not $script:SkipListUpdate) {
        Set-ScenarioProgress -Step 3 -Stage "���������� �������" -Detail "������������� host/ipset-����� � ����������� list-ultimate."
        $listResult = Update-CoreLists -BundlePath $BundlePath
        Save-ListState -StatePath $Runtime.StatePath -ListResult $listResult
    } else {
        Set-ScenarioProgress -Step 3 -Stage "���������� �������" -Detail "��� �������� �� ���������� �������."
        Write-Warn "���������� ������� ���������."
    }

    Set-ScenarioProgress -Step 4 -Stage "������� ������ WORK/FAIL" -Detail "��� �������������� ������� ������."
    if ($ForceSelectedResult) {
        $selected = $ForceSelectedResult
    } else {
        $selected = $null
        if (-not $DeepSearchMode -and -not $precheckedSafePath) {
            $selected = Try-UseSafePoolRotation -BundlePath $BundlePath -StatePath $Runtime.StatePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -NetworkFingerprint $NetworkFingerprint -Limit 3
            if ($selected) {
                Write-Ok ("SAFE fallback pool ����� ��� ������� �������: {0}" -f $selected.Config.Name)
            } else {
                Write-Info "SAFE fallback pool �� ��� ������� ���������. �������� � �������� SAFE-�������."
            }
        }
        if (-not $selected) {
            try {
                $selected = Select-GuaranteedWorkingConfig -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -NetworkFingerprint $NetworkFingerprint -DeepSearch:$DeepSearchMode
            } catch {
                if (-not $DeepSearchMode -and (Test-GxRealUserMode)) {
                    Write-Warn "WORK �� ��� �������� �������. �������� � �������� BROKEN."
                    $archiveInventory = Get-RepositoryConfigInventory -BundlePath $BundlePath -ArchiveOnly
                    if ($archiveInventory.UniqueCount -gt 0) {
                        $balancedSummary = Invoke-StrictConfigSweep -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -Inventory $archiveInventory -PersistClassification -DisableArchiveGate
                        if ($balancedSummary.RecommendedResult) {
                            Save-VerificationState -StatePath $Runtime.StatePath -Summary $balancedSummary -NetworkFingerprint $NetworkFingerprint
                            $selected = $balancedSummary.RecommendedResult
                        }
                    }
                }

                if (-not $selected) {
                    throw
                }
            }
        }
    }

    if (-not $selected -or -not $selected.IsWorking) {
        throw "�������������� ������� ������ �� ������."
    }

    Write-Ok ("������ �������������� ������� ������: {0}" -f $selected.Config.Name)
    Add-LogLine -LogPath $Runtime.LogPath -Text ("SELECTED WORKING CONFIG: {0}" -f $selected.Config.Name)

    $enableAutostart = $false
    $enableMaintenance = $false
    $effectiveNoServiceInstall = $script:NoServiceInstall

    if ($ForceDefaults -and -not $effectiveNoServiceInstall) {
        $effectiveNoServiceInstall = $true
    }

    if (-not $ForceDefaults) {
        if (-not $effectiveNoServiceInstall) {
            $enableAutostart = Prompt-YesNo -Question "�������� ���������� ����� ������������ ����� ������ Windows?" -DefaultYes $true
            if (-not $enableAutostart) {
                $effectiveNoServiceInstall = $true
            }
        }
        $enableMaintenance = Prompt-YesNo -Question "�������� �������������� ������������ ������� � Discord voice hosts?" -DefaultYes $true
    }

    $deployment = Complete-SelectedWorkingInstall -ResolvedRoot $ResolvedRoot -Runtime $Runtime -BundlePath $BundlePath -CurlPath $CurlPath -NetworkFingerprint $NetworkFingerprint -SelectedResult $selected -ListResult $listResult -EnableAutostart (-not $effectiveNoServiceInstall) -EnableMaintenance $enableMaintenance -EnableMonitor $false -PrepareStep 5 -ApplyStep 6 -FinalStep 7
    if ($deployment.PostCheckResult.overall_status -eq "WORK") {
        Write-Ok "������. ������� ������������� �������."
    } else {
        Write-Fail "������, �� �������� ������� �������� �� ��������."
    }
}

function Invoke-GxMonitorCycle {
    param(
        [string]$RootPath,
        [switch]$Silent
    )

    $session = Initialize-GxSession -RootPath $RootPath -Mode "monitor"
    if (Test-GxGameSafeModeEnabled -BundlePath $session.BundlePath) {
        Save-MonitorState -StatePath $session.Runtime.StatePath -Payload ([PSCustomObject]@{
                last_run = (Get-Date).ToString("s")
                current_health = "PAUSED"
                confidence_score = 0
                suspected_reason = "������� ����� �������. ������� ���������� � �������������� �������� ��������������."
                suggested_action = "��������� ������� �����, ���� ����� �������������� self-heal."
                degraded_since = ""
            })
        Write-Warn "������� ����� �������. ���������� � service reload ��������������."
        Close-LogPanel
        return
    }
    $report = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
    $state = [ordered]@{
        last_run = (Get-Date).ToString("s")
        current_health = $report.overall_status
        confidence_score = $report.confidence_score
        suspected_reason = ($report.why_not_working -join " | ")
        suggested_action = if ($report.overall_status -eq "WORK") { "������ ������ �� �����." } else { "������������� ������� ��� ��������� ��������������." }
        degraded_since = if ($report.overall_status -eq "WORK") { "" } else { (Get-Date).ToString("s") }
    }

    if ($report.overall_status -ne "WORK") {
        Restart-ZapretServiceIfInstalled
        $retryReport = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
        if ($retryReport.overall_status -ne "WORK") {
            $safeFallback = Try-UseSafePoolRotation -BundlePath $session.BundlePath -StatePath $session.Runtime.StatePath -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -NetworkFingerprint $session.NetworkFingerprint -Limit 3
            if ($safeFallback) {
                try {
                    $savedStateRaw = Read-JsonFile -Path (Join-Path $session.Runtime.StatePath "selected-config.json")
                    $enableAutostart = [bool](Get-ObjectPropertyValue -InputObject $savedStateRaw -Name "autostart_enabled" -Default $false)
                    [void](Apply-SelectedConfig -BundlePath $session.BundlePath -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -SelectedResult $safeFallback -EnableAutostart $enableAutostart)
                    $retryReport = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
                } catch {
                }
            }
        }
        if ($retryReport.overall_status -ne "WORK") {
            try {
                $savedSelection = Get-SavedSelectionResult -BundlePath $session.BundlePath -StatePath $session.Runtime.StatePath
                $savedState = Get-ObjectPropertyValue -InputObject $savedSelection -Name "SavedState" -Default $null
                $enableAutostart = [bool](Get-ObjectPropertyValue -InputObject $savedState -Name "autostart_enabled" -Default $true)
                [void](Apply-SelectedConfig -BundlePath $session.BundlePath -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -SelectedResult $savedSelection -EnableAutostart $enableAutostart)
                $retryReport = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
            } catch {
            }
        }

        $state["current_health"] = $retryReport.overall_status
        $state["confidence_score"] = $retryReport.confidence_score
        $state["suspected_reason"] = ($retryReport.why_not_working -join " | ")
        $state["suggested_action"] = if ($retryReport.overall_status -eq "WORK") { "������� ������������� ������������." } else { "�������� ����������� ���� GXBRIEL_ZAPRET.cmd � ��������� �������������� ��� ������ ��������." }
    }

    Save-MonitorState -StatePath $session.Runtime.StatePath -Payload ([PSCustomObject]$state)
    Close-LogPanel
}

function Normalize-GxProfileBucketForState {
    param([string]$Bucket)

    if ([string]::IsNullOrWhiteSpace($Bucket)) {
        return ""
    }

    switch ($Bucket.Trim().ToLowerInvariant()) {
        "storage" { return "archive" }
        "archive" { return "archive" }
        "arhive" { return "archive" }
        "legacy" { return "legacy" }
        "6.0" { return "legacy" }
        "work" { return "work" }
        "lab" { return "lab" }
        "quarantine" { return "quarantine" }
        default { return $Bucket.Trim().ToLowerInvariant() }
    }
}

function Get-GxProfileBucketFromPathForState {
    param(
        [string]$BundlePath,
        [string]$ProfilePath
    )

    if ([string]::IsNullOrWhiteSpace($ProfilePath)) {
        return ""
    }

    $profilesRoot = Join-Path $BundlePath "profiles"
    $rootPrefix = (Resolve-Path -LiteralPath $profilesRoot -ErrorAction SilentlyContinue).Path
    if ([string]::IsNullOrWhiteSpace($rootPrefix)) {
        return ""
    }

    $rootPrefix = $rootPrefix.TrimEnd("\") + "\"
    $fullPath = $ProfilePath
    try {
        $fullPath = (Resolve-Path -LiteralPath $ProfilePath -ErrorAction Stop).Path
    } catch {
    }

    if (-not $fullPath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return ""
    }

    $relative = $fullPath.Substring($rootPrefix.Length)
    $firstSegment = @($relative.Split([char]"\")) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1
    return Normalize-GxProfileBucketForState -Bucket ([string]$firstSegment)
}

function Get-GxProfilePathSortScoreForState {
    param(
        [string]$BundlePath,
        [string]$ProfilePath,
        [string]$PreferredBucket
    )

    $actualBucket = Get-GxProfileBucketFromPathForState -BundlePath $BundlePath -ProfilePath $ProfilePath
    if ((-not [string]::IsNullOrWhiteSpace($PreferredBucket)) -and ($actualBucket -eq $PreferredBucket)) {
        return 0
    }

    switch ($actualBucket) {
        "work" { return 1 }
        "archive" { return 2 }
        "legacy" { return 3 }
        "lab" { return 4 }
        "quarantine" { return 5 }
        default { return 9 }
    }
}

function Resolve-GxProfilePathForState {
    param(
        [string]$BundlePath,
        [string]$SavedPath,
        [string]$ProfileName,
        [string]$PhysicalBucket
    )

    if ((-not [string]::IsNullOrWhiteSpace($SavedPath)) -and (Test-Path -LiteralPath $SavedPath)) {
        return (Get-Item -LiteralPath $SavedPath).FullName
    }

    $fileName = ""
    if (-not [string]::IsNullOrWhiteSpace($SavedPath)) {
        $fileName = [System.IO.Path]::GetFileName($SavedPath)
    }
    if ([string]::IsNullOrWhiteSpace($fileName) -and (-not [string]::IsNullOrWhiteSpace($ProfileName))) {
        if ($ProfileName.EndsWith(".bat", [System.StringComparison]::OrdinalIgnoreCase)) {
            $fileName = $ProfileName
        } else {
            $fileName = "$ProfileName.bat"
        }
    }

    $profilesRoot = Join-Path $BundlePath "profiles"
    if ([string]::IsNullOrWhiteSpace($fileName) -or -not (Test-Path -LiteralPath $profilesRoot)) {
        return $SavedPath
    }

    $matches = @(Get-ChildItem -LiteralPath $profilesRoot -Recurse -File -Filter "*.bat" -ErrorAction SilentlyContinue | Where-Object { $_.Name -ieq $fileName })
    if (@($matches).Count -eq 0) {
        return $SavedPath
    }

    $preferredBucket = Normalize-GxProfileBucketForState -Bucket $PhysicalBucket
    return ($matches |
        Sort-Object @{ Expression = { Get-GxProfilePathSortScoreForState -BundlePath $BundlePath -ProfilePath $_.FullName -PreferredBucket $preferredBucket } }, FullName |
        Select-Object -First 1).FullName
}

function Get-GxAutostartProfileChoices {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [switch]$IncludeRisky
    )

    $state = Read-JsonFile -Path (Join-Path $StatePath "verified-configs.json")
    if ($state) {
        $contract = [string](Get-ObjectPropertyValue -InputObject $state -Name "contract" -Default "")
        $stateFingerprint = [string](Get-ObjectPropertyValue -InputObject $state -Name "network_fingerprint" -Default "")
        if ($contract -ne "GXBRIEL.VerificationResults.v2" -or
            [string]::IsNullOrWhiteSpace($stateFingerprint) -or
            (-not [string]::IsNullOrWhiteSpace($script:CurrentNetworkFingerprint) -and $stateFingerprint -ne $script:CurrentNetworkFingerprint)) {
            $state = $null
        }
    }
    if (-not $state) {
        $selected = Read-JsonFile -Path (Join-Path $StatePath "selected-config.json")
        $selectedPath = [string](Get-ObjectPropertyValue -InputObject $selected -Name "config_path" -Default "")
        $selectedFingerprint = [string](Get-ObjectPropertyValue -InputObject $selected -Name "network_fingerprint" -Default "")
        $selectedEligible = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "selection_eligible" -Default $false)
        $workRoot = [IO.Path]::GetFullPath((Join-Path $BundlePath "profiles\work")).TrimEnd('\') + '\'
        $selectedFullPath = if ([string]::IsNullOrWhiteSpace($selectedPath)) { "" } else { [IO.Path]::GetFullPath($selectedPath) }
        $selectedUniversal = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "universal_usable" -Default $false)
        $selectedLeagueSafe = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "league_safe" -Default $false)
        $selectedRtcRisk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_risk" -Default "high")
        $selectedGameRisk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "game_risk" -Default "high")
        $selectedMatchesNetwork = (-not [string]::IsNullOrWhiteSpace($selectedFingerprint) -and
            -not [string]::IsNullOrWhiteSpace($script:CurrentNetworkFingerprint) -and
            $selectedFingerprint -eq $script:CurrentNetworkFingerprint)
        $selectedRiskAccepted = $IncludeRisky -or ($selectedLeagueSafe -and $selectedRtcRisk -ne "high" -and $selectedGameRisk -ne "high")
        if ($selectedMatchesNetwork -and $selectedEligible -and $selectedUniversal -and $selectedRiskAccepted -and (Test-Path -LiteralPath $selectedFullPath) -and $selectedFullPath.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)) {
            return @([PSCustomObject]@{
                name = [string](Get-ObjectPropertyValue -InputObject $selected -Name "config_name" -Default ([IO.Path]::GetFileNameWithoutExtension($selectedFullPath)))
                path = $selectedFullPath
                logical_status = [string](Get-ObjectPropertyValue -InputObject $selected -Name "logical_status" -Default "safe_work")
                recommendation_class = [string](Get-ObjectPropertyValue -InputObject $selected -Name "recommendation_class" -Default "")
                league_safe = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "league_safe" -Default $false)
                quality_class = [string](Get-ObjectPropertyValue -InputObject $selected -Name "profile_class" -Default "WORK")
                rtc_risk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_risk" -Default "unknown")
                game_risk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "game_risk" -Default "unknown")
                discord_voice_safe = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_safe" -Default $false)
                discord_voice_risk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_risk" -Default "unknown")
                discord_5000ms_risk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_risk" -Default "unknown")
                gamefilter_risk = "unknown"
                ipset_filter_risk = "unknown"
                rank_score = [int](Get-ObjectPropertyValue -InputObject $selected -Name "rank_score" -Default 0)
                latency_ms = [int](Get-ObjectPropertyValue -InputObject $selected -Name "latency_ms" -Default 0)
            })
        }
        return @()
    }

    $usableStatuses = if ($IncludeRisky) { @("safe_work", "work_degraded", "balanced_work", "risky_work") } else { @("safe_work", "work_degraded", "balanced_work") }
    $choices = New-Object System.Collections.Generic.List[object]
    foreach ($result in @([object[]](Get-ObjectPropertyValue -InputObject $state -Name "results" -Default @()))) {
        $physicalBucket = [string](Get-ObjectPropertyValue -InputObject $result -Name "physical_bucket" -Default ([string](Get-ObjectPropertyValue -InputObject $result -Name "bucket" -Default "")))
        $profileName = [string](Get-ObjectPropertyValue -InputObject $result -Name "config" -Default "")
        $logicalStatus = Normalize-GxLogicalStatus -LogicalStatus ([string](Get-ObjectPropertyValue -InputObject $result -Name "logical_status" -Default "")) -Usable:([bool](Get-ObjectPropertyValue -InputObject $result -Name "usable" -Default $false)) -Bucket $physicalBucket -QualityClass ([string](Get-ObjectPropertyValue -InputObject $result -Name "quality_class" -Default "")) -ArchiveReason ([string](Get-ObjectPropertyValue -InputObject $result -Name "archive_reason" -Default ""))
        $path = Resolve-GxProfilePathForState -BundlePath $BundlePath -SavedPath ([string](Get-ObjectPropertyValue -InputObject $result -Name "path" -Default "")) -ProfileName $profileName -PhysicalBucket $physicalBucket
        $universalUsable = [bool](Get-ObjectPropertyValue -InputObject $result -Name "universal_usable" -Default $false)
        $leagueSafe = [bool](Get-ObjectPropertyValue -InputObject $result -Name "league_safe" -Default $false)
        $rtcRisk = [string](Get-ObjectPropertyValue -InputObject $result -Name "rtc_risk" -Default "high")
        $gameRisk = [string](Get-ObjectPropertyValue -InputObject $result -Name "game_risk" -Default "high")
        $riskAccepted = $IncludeRisky -or ($leagueSafe -and $rtcRisk -ne "high" -and $gameRisk -ne "high")
        if (($logicalStatus -notin $usableStatuses) -or -not $universalUsable -or -not $riskAccepted -or [string]::IsNullOrWhiteSpace($path) -or -not (Test-Path -LiteralPath $path)) {
            continue
        }
        $choices.Add([PSCustomObject]@{
            name = $profileName
            path = $path
            logical_status = $logicalStatus
            recommendation_class = [string](Get-ObjectPropertyValue -InputObject $result -Name "recommendation_class" -Default "")
            league_safe = [bool](Get-ObjectPropertyValue -InputObject $result -Name "league_safe" -Default $false)
            quality_class = [string](Get-ObjectPropertyValue -InputObject $result -Name "quality_class" -Default "")
            rtc_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "rtc_risk" -Default "low")
            game_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "game_risk" -Default "low")
            discord_voice_safe = [bool](Get-ObjectPropertyValue -InputObject $result -Name "discord_voice_safe" -Default $false)
            discord_voice_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "discord_voice_risk" -Default ([string](Get-ObjectPropertyValue -InputObject $result -Name "rtc_risk" -Default "unknown")))
            discord_5000ms_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "discord_5000ms_risk" -Default ([string](Get-ObjectPropertyValue -InputObject $result -Name "rtc_risk" -Default "unknown")))
            gamefilter_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "gamefilter_risk" -Default "unknown")
            ipset_filter_risk = [string](Get-ObjectPropertyValue -InputObject $result -Name "ipset_filter_risk" -Default "unknown")
            rank_score = [int](Get-ObjectPropertyValue -InputObject $result -Name "final_rank_score" -Default (Get-ObjectPropertyValue -InputObject $result -Name "rank_score" -Default 0))
            latency_ms = [int](Get-ObjectPropertyValue -InputObject $result -Name "latency_ms" -Default 0)
        }) | Out-Null
    }

    $recommended = Get-ObjectPropertyValue -InputObject $state -Name "recommended" -Default $null
    $recommendedPath = Resolve-GxProfilePathForState `
        -BundlePath $BundlePath `
        -SavedPath ([string](Get-ObjectPropertyValue -InputObject $recommended -Name "path" -Default "")) `
        -ProfileName ([string](Get-ObjectPropertyValue -InputObject $recommended -Name "name" -Default ([string](Get-ObjectPropertyValue -InputObject $recommended -Name "config" -Default "")))) `
        -PhysicalBucket ([string](Get-ObjectPropertyValue -InputObject $recommended -Name "physical_bucket" -Default ([string](Get-ObjectPropertyValue -InputObject $recommended -Name "bucket" -Default ""))))
    $choiceArray = @($choices.ToArray())
    return @(
        $choiceArray |
        Sort-Object @{
            Expression = {
                $path = [string](Get-ObjectPropertyValue -InputObject $_ -Name "path" -Default "")
                if (-not [string]::IsNullOrWhiteSpace($recommendedPath) -and $path -eq $recommendedPath) { 0 } else { 1 }
            }
            Descending = $false
        }, @{
            Expression = {
                $rtc = [string](Get-ObjectPropertyValue -InputObject $_ -Name "rtc_risk" -Default "unknown")
                $voice5000 = [string](Get-ObjectPropertyValue -InputObject $_ -Name "discord_5000ms_risk" -Default $rtc)
                $game = [string](Get-ObjectPropertyValue -InputObject $_ -Name "game_risk" -Default "unknown")
                [Math]::Max((Get-GxRiskPriority -Risk $rtc), [Math]::Max((Get-GxRiskPriority -Risk $voice5000), (Get-GxRiskPriority -Risk $game)))
            }
            Descending = $false
        }, @{
            Expression = {
                $logicalStatus = [string](Get-ObjectPropertyValue -InputObject $_ -Name "logical_status" -Default "")
                $qualityClass = [string](Get-ObjectPropertyValue -InputObject $_ -Name "quality_class" -Default "")
                $tier = switch ($logicalStatus) {
                    "safe_work" { "clean" }
                    "work_degraded" { "degraded" }
                    "balanced_work" { "balanced" }
                    "risky_work" { "risky" }
                    default { $logicalStatus }
                }
                Get-SelectionTierPriority -SelectionTier $tier -WorkState "WORK" -ProfileClass "WORK" -QualityClass $qualityClass
            }
            Descending = $false
        }, @{
            Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "latency_ms" -Default 0) }
            Descending = $false
        }, @{
            Expression = { [int](Get-ObjectPropertyValue -InputObject $_ -Name "rank_score" -Default 0) }
            Descending = $true
        }, @{
            Expression = { [string](Get-ObjectPropertyValue -InputObject $_ -Name "name" -Default "") }
            Descending = $false
        }
    )
}

function Show-GxAutostartStatusReport {
    param([object]$Status)

    Write-Title "������ �����������"
    if (-not $Status) {
        Write-Warn "��� ������ � managed �����������."
        return
    }
    $statusText = [string](Get-ObjectPropertyValue -InputObject $Status -Name "status" -Default "UNKNOWN")
    $methodText = [string](Get-ObjectPropertyValue -InputObject $Status -Name "method" -Default "")
    $profileText = [string](Get-ObjectPropertyValue -InputObject $Status -Name "profile_name" -Default "")
    $profilePathText = [string](Get-ObjectPropertyValue -InputObject $Status -Name "profile_path" -Default "")
    $commandText = [string](Get-ObjectPropertyValue -InputObject $Status -Name "command" -Default "")
    Write-Info ("STATUS: {0}" -f $statusText)
    Write-Info ("METHOD: {0}" -f $(if ([string]::IsNullOrWhiteSpace($methodText)) { "-" } else { $methodText }))
    Write-Info ("PROFILE: {0}" -f $(if ([string]::IsNullOrWhiteSpace($profileText)) { "-" } else { $profileText }))
    Write-Info ("PROFILE PATH: {0}" -f $(if ([string]::IsNullOrWhiteSpace($profilePathText)) { "-" } else { $profilePathText }))
    Write-Info ("PROFILE FILE: {0}" -f $(if (-not [string]::IsNullOrWhiteSpace($profilePathText) -and (Test-Path -LiteralPath $profilePathText -PathType Leaf)) { "OK" } else { "MISSING" }))
    Write-Info ("SERVICE: running={0}; automatic={1}" -f [bool](Get-ObjectPropertyValue -InputObject $Status -Name "service_running" -Default $false), [bool](Get-ObjectPropertyValue -InputObject $Status -Name "service_automatic" -Default $false))
    Write-Info ("COMMAND: {0}" -f $(if ([string]::IsNullOrWhiteSpace($commandText)) { "-" } else { $commandText }))
    Write-Info ("DUPLICATES: {0}" -f [int](Get-ObjectPropertyValue -InputObject $Status -Name "duplicates" -Default 0))
}

function Get-GxSelectedAutostartFallback {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [switch]$IncludeRisky
    )

    $selected = Read-JsonFile -Path (Join-Path $StatePath "selected-config.json")
    if (-not $selected) { return $null }

    $path = Resolve-GxProfilePathForState -BundlePath $BundlePath -SavedPath ([string](Get-ObjectPropertyValue -InputObject $selected -Name "config_path" -Default "")) -ProfileName ([string](Get-ObjectPropertyValue -InputObject $selected -Name "config_name" -Default "")) -PhysicalBucket ([string](Get-ObjectPropertyValue -InputObject $selected -Name "physical_bucket" -Default ""))
    $workRoot = [IO.Path]::GetFullPath((Join-Path $BundlePath "profiles\work")).TrimEnd('\') + '\'
    $fullPath = if ([string]::IsNullOrWhiteSpace($path)) { "" } else { [IO.Path]::GetFullPath($path) }
    $isWorkProfile = (-not [string]::IsNullOrWhiteSpace($fullPath)) -and $fullPath.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)
    $fingerprint = [string](Get-ObjectPropertyValue -InputObject $selected -Name "network_fingerprint" -Default "")
    $eligible = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "selection_eligible" -Default $isWorkProfile)
    $universal = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "universal_usable" -Default $isWorkProfile)
    $leagueSafe = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "league_safe" -Default $false)
    $rtcRisk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_risk" -Default "high")
    $gameRisk = [string](Get-ObjectPropertyValue -InputObject $selected -Name "game_risk" -Default "high")
    $riskAccepted = $IncludeRisky -or ($leagueSafe -and $rtcRisk -ne "high" -and $gameRisk -ne "high")
    $matchesNetwork = (-not [string]::IsNullOrWhiteSpace($fingerprint) -and -not [string]::IsNullOrWhiteSpace($script:CurrentNetworkFingerprint) -and $fingerprint -eq $script:CurrentNetworkFingerprint)
    if (-not $matchesNetwork -or -not $eligible -or -not $universal -or -not $riskAccepted -or -not (Test-Path -LiteralPath $fullPath -PathType Leaf) -or -not $fullPath.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)) {
        return $null
    }

    return [PSCustomObject]@{
        name = [string](Get-ObjectPropertyValue -InputObject $selected -Name "config_name" -Default ([IO.Path]::GetFileNameWithoutExtension($fullPath)))
        path = $fullPath
        logical_status = [string](Get-ObjectPropertyValue -InputObject $selected -Name "logical_status" -Default "safe_work")
        recommendation_class = [string](Get-ObjectPropertyValue -InputObject $selected -Name "recommendation_class" -Default "")
        league_safe = $leagueSafe
        quality_class = [string](Get-ObjectPropertyValue -InputObject $selected -Name "profile_class" -Default "WORK")
        rtc_risk = $rtcRisk
        game_risk = $gameRisk
        discord_voice_safe = [bool](Get-ObjectPropertyValue -InputObject $selected -Name "rtc_safe" -Default $false)
        discord_voice_risk = $rtcRisk
        discord_5000ms_risk = $rtcRisk
        gamefilter_risk = "unknown"
        ipset_filter_risk = "unknown"
        rank_score = [int](Get-ObjectPropertyValue -InputObject $selected -Name "rank_score" -Default 0)
        latency_ms = [int](Get-ObjectPropertyValue -InputObject $selected -Name "latency_ms" -Default 0)
    }
}

function Invoke-GxAutostartScenario {
    param(
        [string]$RootPath,
        [ValidateSet("status", "recommended", "select", "set", "remove", "repair")]
        [string]$Action,
        [switch]$AssumeYes,
        [string]$ProfilePath = "",
        [string]$ProfileName = ""
    )

    $modeName = "autostart-$Action"
    $session = Initialize-GxSession -RootPath $RootPath -Mode $modeName -AssumeYes:$AssumeYes

    switch ($Action) {
        "status" {
            $status = Get-GxManagedAutostartStatus -StatePath $session.Runtime.StatePath -BundlePath $session.BundlePath
            Show-GxAutostartStatusReport -Status $status
            Write-RuntimeStatus -Status "completed"
            Close-LogPanel
            return
        }
        "remove" {
            Remove-GxManagedAutostart -StatePath $session.Runtime.StatePath
            Show-GxAutostartStatusReport -Status (Get-GxManagedAutostartStatus -StatePath $session.Runtime.StatePath -BundlePath $session.BundlePath)
            Write-RuntimeStatus -Status "completed"
            Close-LogPanel
            return
        }
        "repair" {
            $status = Repair-GxManagedAutostart -BundlePath $session.BundlePath -StatePath $session.Runtime.StatePath
            Show-GxAutostartStatusReport -Status $status
            Write-RuntimeStatus -Status "completed"
            Close-LogPanel
            return
        }
    }

    # A profile that passed the complete strict matrix may still carry a
    # conservative static League/RTC risk flag. Recommended autostart chooses
    # the safest verified WORK candidate instead of leaving bypass stopped.
    $includeRisky = ($Action -in @("set", "recommended"))
    $choices = @(Get-GxAutostartProfileChoices -StatePath $session.Runtime.StatePath -BundlePath $session.BundlePath -IncludeRisky:$includeRisky)
    if (@($choices).Count -eq 0) {
        $selectedFallback = Get-GxSelectedAutostartFallback -StatePath $session.Runtime.StatePath -BundlePath $session.BundlePath -IncludeRisky:$includeRisky
        if ($selectedFallback) { $choices = @($selectedFallback) }
    }
    if (@($choices).Count -eq 0) {
        throw "��� ����������� WORK-������� ��� managed �����������. ������� ������� ������ ���� ��� ������� ������� �������."
    }

    $choice = $null
    if ($Action -eq "recommended") {
        $choice = $choices[0]
    } elseif ($Action -eq "set") {
        $choice = @($choices | Where-Object {
            $candidatePath = [string](Get-ObjectPropertyValue -InputObject $_ -Name "path" -Default "")
            $candidateName = [string](Get-ObjectPropertyValue -InputObject $_ -Name "name" -Default "")
            ($candidatePath -eq $ProfilePath) -or
            ((-not [string]::IsNullOrWhiteSpace($ProfileName)) -and ($candidateName -eq $ProfileName))
        } | Select-Object -First 1)
        if (@($choice).Count -eq 0) {
            throw "������� �� ������ ����� usable candidates ��� �����������: $ProfileName"
        }
        $choice = $choice[0]
    } else {
        Write-Title "����� ������� ��� �����������"
        for ($i = 0; $i -lt @($choices).Count; $i++) {
            $item = $choices[$i]
            $itemName = [string](Get-ObjectPropertyValue -InputObject $item -Name "name" -Default "")
            $itemStatus = [string](Get-ObjectPropertyValue -InputObject $item -Name "logical_status" -Default "")
            $itemClass = [string](Get-ObjectPropertyValue -InputObject $item -Name "recommendation_class" -Default "")
            $itemLeagueSafe = [bool](Get-ObjectPropertyValue -InputObject $item -Name "league_safe" -Default $false)
            $itemRtcRisk = [string](Get-ObjectPropertyValue -InputObject $item -Name "rtc_risk" -Default "")
            $itemGameRisk = [string](Get-ObjectPropertyValue -InputObject $item -Name "game_risk" -Default "")
            $item5000Risk = [string](Get-ObjectPropertyValue -InputObject $item -Name "discord_5000ms_risk" -Default $itemRtcRisk)
            $itemRank = [int](Get-ObjectPropertyValue -InputObject $item -Name "rank_score" -Default 0)
            Write-Host ("[{0}] {1} | {2} | {3} | league={4} | rtc={5} | 5000ms={6} | game={7} | rank={8}%" -f ($i + 1), $itemName, $itemStatus, $itemClass, $(if ($itemLeagueSafe) { "YES" } else { "NO/UNKNOWN" }), $itemRtcRisk, $item5000Risk, $itemGameRisk, $itemRank) -ForegroundColor Gray
        }
        $selectedIndex = [int](Read-Host "������� ����� �������")
        if ($selectedIndex -lt 1 -or $selectedIndex -gt @($choices).Count) {
            throw "������������ ����� �������."
        }
        $choice = $choices[$selectedIndex - 1]
    }

    if (Test-GxGameSafeModeEnabled -BundlePath $session.BundlePath) {
        Write-Warn "������� ����� �������. ���������� managed service ����� ������������� realtime path."
    }
    $choiceName = [string](Get-ObjectPropertyValue -InputObject $choice -Name "name" -Default "")
    $choicePath = [string](Get-ObjectPropertyValue -InputObject $choice -Name "path" -Default "")
    $choiceClass = [string](Get-ObjectPropertyValue -InputObject $choice -Name "recommendation_class" -Default "")
    $choiceStatus = [string](Get-ObjectPropertyValue -InputObject $choice -Name "logical_status" -Default "")
    $choiceLeagueSafe = [bool](Get-ObjectPropertyValue -InputObject $choice -Name "league_safe" -Default $false)
    $choiceRtcRisk = [string](Get-ObjectPropertyValue -InputObject $choice -Name "rtc_risk" -Default "")
    $choiceGameRisk = [string](Get-ObjectPropertyValue -InputObject $choice -Name "game_risk" -Default "")
    $choiceVoiceRisk = [string](Get-ObjectPropertyValue -InputObject $choice -Name "discord_voice_risk" -Default $choiceRtcRisk)
    $choice5000Risk = [string](Get-ObjectPropertyValue -InputObject $choice -Name "discord_5000ms_risk" -Default $choiceRtcRisk)
    $choiceGameFilterRisk = [string](Get-ObjectPropertyValue -InputObject $choice -Name "gamefilter_risk" -Default "unknown")
    if (($choiceClass -notin @("universal_safe_playable", "")) -or ($choiceStatus -in @("balanced_work", "risky_work", "discord_only", "youtube_only"))) {
        Write-Warn ("������� {0} usable, �� �� universal-safe primary: class={1}; status={2}; league_safe={3}; rtc={4}; game={5}." -f $choiceName, $choiceClass, $choiceStatus, $(if ($choiceLeagueSafe) { "YES" } else { "NO/UNKNOWN" }), $choiceRtcRisk, $choiceGameRisk)
    }
    if (($choiceRtcRisk -eq "high") -or ($choiceVoiceRisk -eq "high") -or ($choice5000Risk -eq "high") -or ($choiceGameRisk -eq "high") -or ($choiceGameFilterRisk -eq "high")) {
        Write-Warn ("������� {0} �������� ��� Discord/YouTube, �� ����� ������ Discord Voice 5000ms ��� ������ ����: voice={1}; 5000ms={2}; gamefilter={3}; game={4}. ��� ����������� ���������� RTC-friendly �������." -f $choiceName, $choiceVoiceRisk, $choice5000Risk, $choiceGameFilterRisk, $choiceGameRisk)
    }

    $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $session.BundlePath -ConfigPath $choicePath -ProfileName $choiceName -Mode "autostart-set"
    $winwsArguments = [string]$launchPlan.Arguments
    if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
        throw "�� ������� ��������� winws arguments ��� ���������� �������."
    }

    $before = Get-GxManagedAutostartStatus -StatePath $session.Runtime.StatePath -BundlePath $session.BundlePath
    $after = Set-GxManagedAutostart -BundlePath $session.BundlePath -StatePath $session.Runtime.StatePath -ProfilePath $choicePath -ProfileName $choiceName -WinwsArguments $winwsArguments -WinwsExePath ([string]$launchPlan.ExePath)
    $beforeName = [string](Get-ObjectPropertyValue -InputObject $before -Name "profile_name" -Default "")
    $afterStatus = [string](Get-ObjectPropertyValue -InputObject $after -Name "status" -Default "UNKNOWN")
    Write-Ok ("���������� �������: ������ �������: {0} | ����� �������: {1} | �����: service | ������: {2}" -f $(if ([string]::IsNullOrWhiteSpace($beforeName)) { "-" } else { $beforeName }), $choiceName, $afterStatus)
    Show-GxAutostartStatusReport -Status $after
    Write-RuntimeStatus -Status "completed"
    Close-LogPanel
}

function Get-GxModeDisplayName {
    param([string]$Mode)

    switch ($Mode) {
        "fresh-start" { return "����� ����� ������� �������" }
        "one-click" { return "ONE-CLICK ��� ��������" }
        "install" { return "������� ���������" }
        "deep" { return "������ �������� � ���������" }
        "full-verify" { return "������ �������� WORK + BROKEN (runtime restart)" }
        "light-sort" { return "˸���� �������� discord.com:443 + ���������� WORK/BROKEN" }
        "quick-seed" { return "������� ����� BROKEN -> WORK" }
        "verify-work" { return "�������� ����� WORK" }
        "apply-moves" { return "��������� move-plan" }
        "check" { return "�������� ���������" }
        "repair" { return "��������������" }
        "maintenance" { return "������������" }
        "blockcheck" { return "����������� BlockCheck" }
        "stop" { return "��������� runtime" }
        "disable" { return "��������� runtime" }
        "monitor-on" { return "��������� �����������" }
        "monitor-off" { return "���������� �����������" }
        "monitor" { return "������� ����������" }
        "monitor-loop" { return "������� ����������" }
        "forensic-rebuild" { return "DEEP FORENSIC REBUILD" }
        "debugbundle" { return "���� ���������������� ������" }
        "autostart-status" { return "������ �����������" }
        "autostart-recommended" { return "��������� recommendation � ����������" }
        "autostart-select" { return "������� ������� ��� �����������" }
        "autostart-remove" { return "������� ����������" }
        "autostart-repair" { return "�������� ����������" }
        "gmode" { return "������� �����" }
        "uninstall" { return "��������" }
        "restore" { return "������� ��������������" }
        "update-configs" { return "���������� ������������" }
        default { return $Mode }
    }
}

function Invoke-GxScenario {
    param(
        [string]$RootPath,
        [string]$Mode = "install",
        [switch]$AssumeYes,
        [switch]$SkipListUpdate,
        [switch]$SkipTests,
        [switch]$NoServiceInstall,
        [switch]$DeepSearch,
        [string]$ProfilePath = "",
        [string]$ProfileName = ""
    )

    $modeValue = $Mode.ToLowerInvariant()
    switch ($modeValue) {
        "blockcheck" { Invoke-GxBlockCheckScenario -RootPath $RootPath; return }
        "stop" { Invoke-GxStopScenario -RootPath $RootPath; return }
        "disable" { Invoke-GxStopScenario -RootPath $RootPath; return }
        "monitor-on" { $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes; Register-GxMonitorTask -ProjectRoot $session.ResolvedRoot; Close-LogPanel; return }
        "monitor-off" { $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes; Unregister-GxMonitorTask; Close-LogPanel; return }
        "monitor" { Invoke-GxMonitorCycle -RootPath $RootPath; return }
        "monitor-loop" { Invoke-GxMonitorLoop -RootPath $RootPath; return }
        "debugbundle" { New-GxDebugBundle -RootPath $RootPath; return }
        "autostart-status" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "status" -AssumeYes:$AssumeYes; return }
        "autostart-recommended" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "recommended" -AssumeYes:$AssumeYes; return }
        "autostart-set" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "set" -AssumeYes:$AssumeYes -ProfilePath $ProfilePath -ProfileName $ProfileName; return }
        "autostart-select" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "select" -AssumeYes:$AssumeYes; return }
        "autostart-remove" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "remove" -AssumeYes:$AssumeYes; return }
        "autostart-repair" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "repair" -AssumeYes:$AssumeYes; return }
        "gmode" { Toggle-GxGameMode -RootPath $RootPath; return }
        "gmode-on" { Set-GxGameMode -RootPath $RootPath -Enabled $true; return }
        "gmode-off" { Set-GxGameMode -RootPath $RootPath -Enabled $false; return }
    }

    $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes -SkipListUpdate:$SkipListUpdate -SkipTests:$SkipTests -NoServiceInstall:$NoServiceInstall

    switch ($modeValue) {
        "fresh-start" {
            Initialize-ScenarioProgress -Scenario "����� ����� ������� �������" -TotalSteps 9
            Invoke-FreshStartWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "forensic-rebuild" {
            Initialize-ScenarioProgress -Scenario "DEEP FORENSIC REBUILD" -TotalSteps 9
            Invoke-FreshStartWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -DeepForensic
        }
        "one-click" {
            Initialize-ScenarioProgress -Scenario "ONE-CLICK ��� ��������" -TotalSteps 11
            Invoke-OneClickWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "check" {
            Initialize-ScenarioProgress -Scenario "�������� ���������" -TotalSteps 2
            Set-ScenarioProgress -Step 1 -Stage "�������� ���������" -Detail "�������� ������, ������� � ����������� ������� ��������."
            $checkResult = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$false
            Set-ScenarioProgress -Step 2 -Stage "����" -Detail "��������� ������ �� �������� ���������."
            Show-ResultSummary -SelectedResult $null -ListResult (Read-JsonFile -Path (Join-Path $session.Runtime.StatePath "lists-state.json")) -PostCheckResult $checkResult -NetworkFingerprint $session.NetworkFingerprint
            Write-Ok "�������� ���������."
        }
        "restore" {
            Initialize-ScenarioProgress -Scenario "������� ��������������" -TotalSteps 5
            Invoke-RestoreWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "maintenance" {
            Initialize-ScenarioProgress -Scenario "������������" -TotalSteps 4
            Write-Title "������������"
            if (Test-GxGameSafeModeEnabled -BundlePath $session.BundlePath) {
                Set-ScenarioProgress -Step 1 -Stage "����� ������������" -Detail "������� ����� �������, ������� probes � service reload �������� ���������."
                Write-Warn "������� ����� �������. ������������ �� �����������, ����� �� ������ Discord Voice/RTC � ������� ������."
                Close-LogPanel
                return
            }
            Set-ScenarioProgress -Step 1 -Stage "���������� �������" -Detail "�������� ���������� ������ � ����������� list-ultimate."
            $listResult = Update-CoreLists -BundlePath $session.BundlePath
            Save-ListState -StatePath $session.Runtime.StatePath -ListResult $listResult
            Set-ScenarioProgress -Step 2 -Stage "Voice hosts" -Detail "������������ managed hosts ��� Discord voice."
            $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $session.Runtime.BackupsPath
            Set-ScenarioProgress -Step 3 -Stage "���������� ������" -Detail "�������� ����������� ������ � �������� ������."
            Restart-ZapretServiceIfInstalled
            Set-ScenarioProgress -Step 4 -Stage "��������" -Detail "�������� ����������� ������� ��������."
            $postCheck = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
            Show-ResultSummary -SelectedResult $null -ListResult $listResult -PostCheckResult $postCheck -NetworkFingerprint $session.NetworkFingerprint
            Write-Ok ("������������ ���������. �������� voice hosts: {0}" -f $hostsResult.source)
        }
        "strict-test" {
            if ([string]::IsNullOrWhiteSpace($ProfilePath) -or -not (Test-Path -LiteralPath $ProfilePath)) {
                throw "������� �� ������: $ProfilePath"
            }
            $ProfilePath = (Get-Item -LiteralPath $ProfilePath).FullName
            Assert-GxDisruptiveVerificationAllowed -BundlePath $session.BundlePath -Mode "strict-test"
            Initialize-ScenarioProgress -Scenario "������������ �������" -TotalSteps 3
            Set-ScenarioProgress -Step 1 -Stage "����������" -Detail "������ ������� runtime: ��������, ����� WinDivert-������."
            [void](Invoke-PreTestSanitization -LogPath $session.Runtime.LogPath)

            Set-ScenarioProgress -Step 2 -Stage "������������" -Detail "������ �������� ������������ ��� $ProfileName."
            $configObj = [PSCustomObject]@{
                Name = $ProfileName
                Path = $ProfilePath
                Priority = 0
                Source = "gui"
                Tier = (Get-ConfigBucketNameByPath -BundlePath $session.BundlePath -ConfigPath $ProfilePath)
            }
            $result = Test-ConfigStrictHealth -BundlePath $session.BundlePath -CurlPath $session.CurlPath -Config $configObj -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -PersistClassification

            if (-not [bool](Get-ObjectPropertyValue -InputObject $result -Name "Usable" -Default $false)) {
                $reason = [string](Get-ObjectPropertyValue -InputObject $result -Name "Reason" -Default "")
                if ([string]::IsNullOrWhiteSpace($reason)) {
                    $reason = "������� �������� �� ����������� �����������������"
                }
                Set-ScenarioProgress -Step 2 -Stage "�������� �� ��������" -Detail $reason
                throw "������� $ProfileName �� ������ ������� ��������: $reason"
            }
            Set-ScenarioProgress -Step 3 -Stage "���������" -Detail "���� ��������."
            Write-Ok "������������ $ProfileName ���������."
        }
        "apply-profile" {
            if ([string]::IsNullOrWhiteSpace($ProfilePath) -or -not (Test-Path -LiteralPath $ProfilePath)) {
                throw "������� �� ������: $ProfilePath"
            }
            $ProfilePath = (Get-Item -LiteralPath $ProfilePath).FullName
            Initialize-ScenarioProgress -Scenario "���������� �������" -TotalSteps 4
            Set-ScenarioProgress -Step 1 -Stage "����������" -Detail "������ ���������� ������� $ProfileName."
            $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $session.BundlePath -ConfigPath $ProfilePath -ProfileName $ProfileName -Mode "apply-profile"
            $winwsArguments = [string]$launchPlan.Arguments
            if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
                throw "�� ������� ��������� winws arguments ��� ���������� �������."
            }
            Set-ScenarioProgress -Step 2 -Stage "����������" -Detail "��������� ������� ������ � ���������� ������ �������."
            $resultObj = [PSCustomObject]@{
                Config = [PSCustomObject]@{
                    Name = $ProfileName
                    Path = $ProfilePath
                    Priority = 0
                    Source = "gui"
                    Tier = (Get-ConfigBucketNameByPath -BundlePath $session.BundlePath -ConfigPath $ProfilePath)
                }
                WinwsArguments = $winwsArguments
                WinwsExePath = [string]$launchPlan.ExePath
                WinwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
                Usable = $true
                IsWorking = $true
                Score = 100
                OkCount = 2
                FailCount = 0
                UnsupportedCount = 0
                Phase = "manual"
            }
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -ForceSelectedResult $resultObj -ForceDefaults
            Write-Ok "������� $ProfileName ������� ��������."
        }
        "full-verify" {
            Invoke-FullVerifyWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "light-sort" {
            Invoke-QuickSeedWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "quick-seed" {
            Invoke-QuickSeedWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "verify-work" {
            Invoke-FullVerifyWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -VerifyWorkOnly
        }
        "apply-moves" {
            Initialize-ScenarioProgress -Scenario "���������� move-plan" -TotalSteps 2
            Set-ScenarioProgress -Step 1 -Stage "������ �����" -Detail "����� config\\move-plan.json."
            Invoke-GxApplyMovePlan -BundlePath $session.BundlePath -StatePath $session.Runtime.StatePath -LogPath $session.Runtime.LogPath
            Set-ScenarioProgress -Step 2 -Stage "������" -Detail "Move-plan �������."
        }
        "uninstall" {
            Initialize-ScenarioProgress -Scenario "��������" -TotalSteps 3
            Invoke-UninstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime
        }
        "repair" {
            Initialize-ScenarioProgress -Scenario "��������������" -TotalSteps 7
            Write-Title "��������������"
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -ForceDefaults
        }
        "deep" {
            Invoke-FullVerifyWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -ApplyRecommended
        }
        "update-configs" {
            Initialize-ScenarioProgress -Scenario "���������� ������������" -TotalSteps 3
            Set-ScenarioProgress -Step 1 -Stage "�����������" -Detail "�������� ���������� ��� � ������������ � GitHub..."
            $res = Update-BypassConfigs -BundlePath $session.BundlePath -LogPath $session.Runtime.LogPath
            if ($res.success) {
                Set-ScenarioProgress -Step 2 -Stage "������������" -Detail "���������� ���������� ����� ��������� ������������..."
                Invoke-GxScenario -RootPath $RootPath -Mode "maintenance" -AssumeYes:$AssumeYes
                Set-ScenarioProgress -Step 3 -Stage "���������" -Detail "������������ ������� ���������."
                Write-Ok "���������� ������������ ���������."
            } else {
                Set-ScenarioProgress -Step 3 -Stage "������" -Detail "������: $($res.error)"
                throw $res.error
            }
        }
        default {
            Initialize-ScenarioProgress -Scenario "���������" -TotalSteps 7
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
    }

    Write-RuntimeStatus -Status "completed"
    Close-LogPanel
}

