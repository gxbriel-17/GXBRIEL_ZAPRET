param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = "Stop"
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$failures = New-Object System.Collections.Generic.List[string]
$checks = 0

function Assert-ProjectInvariant {
    param(
        [bool]$Condition,
        [string]$Message
    )

    $script:checks++
    if (-not $Condition) {
        [void]$script:failures.Add($Message)
    }
}

function Get-FileSha256Hex {
    param([string]$Path)

    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try {
            $hashBytes = $sha.ComputeHash($stream)
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }

    return (($hashBytes | ForEach-Object { $_.ToString("x2") }) -join "")
}

function Get-ScriptFunctions {
    param([string]$Path)

    $tokens = $null
    $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Path, [ref]$tokens, [ref]$errors)
    Assert-ProjectInvariant -Condition ($errors.Count -eq 0) -Message ("PowerShell parse failed: {0}" -f $Path)
    return @($ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $true))
}

$sourceFiles = @(
    Get-ChildItem -LiteralPath $ProjectRoot -Recurse -File |
        Where-Object {
            ($_.Extension -in @(".ps1", ".psm1")) -and
            ($_.FullName -notmatch "\\(logs|temp|cache|profiles|core\\cygwin)\\")
        }
)
$routerDefinitions = New-Object System.Collections.Generic.List[object]

foreach ($file in $sourceFiles) {
    $sourceText = [IO.File]::ReadAllText($file.FullName)
    Assert-ProjectInvariant -Condition ($sourceText -notmatch '\breturn\s+if\s*\(') -Message ("Invalid PowerShell 'return if' construct: {0}" -f $file.FullName)
    $functions = @(Get-ScriptFunctions -Path $file.FullName)
    $duplicates = @($functions | Group-Object Name | Where-Object { $_.Count -gt 1 })
    $duplicateNames = @($duplicates | ForEach-Object { $_.Name }) -join ", "
    Assert-ProjectInvariant -Condition ($duplicates.Count -eq 0) -Message ("Duplicate functions in {0}: {1}" -f $file.FullName, $duplicateNames)
    foreach ($definition in @($functions | Where-Object { $_.Name -eq "Invoke-GxScenario" })) {
        [void]$routerDefinitions.Add($definition)
    }
}

Assert-ProjectInvariant -Condition ($routerDefinitions.Count -eq 1) -Message ("Expected one Invoke-GxScenario router, found {0}" -f $routerDefinitions.Count)
if ($routerDefinitions.Count -eq 1) {
    $routerText = $routerDefinitions[0].Extent.Text
    $requiredModes = @(
        "blockcheck", "stop", "disable", "monitor-on", "monitor-off", "monitor",
        "monitor-loop", "debugbundle", "autostart-status", "autostart-recommended",
        "autostart-set", "autostart-select", "autostart-remove", "autostart-repair",
        "gmode", "gmode-on", "gmode-off", "fresh-start", "forensic-rebuild",
        "one-click", "check", "restore", "maintenance", "strict-test", "apply-profile",
        "full-verify", "light-sort", "quick-seed", "verify-work", "apply-moves", "uninstall",
        "repair", "deep", "update-configs"
    )
    foreach ($mode in $requiredModes) {
        Assert-ProjectInvariant -Condition ($routerText -match ('"' + [regex]::Escape($mode) + '"')) -Message ("Router mode missing: {0}" -f $mode)
    }
}

$basePath = Join-Path $ProjectRoot "services\gx-base-source.ps1"
$baseText = [IO.File]::ReadAllText($basePath)
$baseFunctions = @(Get-ScriptFunctions -Path $basePath)
$sanitizer = @($baseFunctions | Where-Object { $_.Name -eq "Invoke-PreTestSanitization" } | Select-Object -First 1)
Assert-ProjectInvariant -Condition ($sanitizer.Count -eq 1) -Message "Invoke-PreTestSanitization is missing."
if ($sanitizer.Count -eq 1) {
    $sanitizerText = $sanitizer[0].Extent.Text
    $processOffset = $sanitizerText.IndexOf('foreach ($processName', [StringComparison]::Ordinal)
    $serviceOffset = $sanitizerText.IndexOf('foreach ($serviceName', [StringComparison]::Ordinal)
    Assert-ProjectInvariant -Condition (($processOffset -ge 0) -and ($serviceOffset -gt $processOffset)) -Message "Sanitizer must stop processes before WinDivert services."
}
Assert-ProjectInvariant -Condition ($baseText -match '\[Y/n\]') -Message "Confirmation prompts must show Y/N with Yes as the default."
Assert-ProjectInvariant -Condition ($baseText -notmatch '"openvpn"|"wireguard"|"clash"|"xray"|"warp"|"proxifier"') -Message "Verification must not stop unrelated VPN or proxy processes."
Assert-ProjectInvariant -Condition ($baseText -match '-not \$serviceStartAutomatic -or -not \$serviceRunning') -Message "Managed autostart must be BROKEN when its service is not running."
Assert-ProjectInvariant -Condition ($baseText -match '\$candidatePath\.StartsWith\(\$workRoot') -Message "Autostart repair must reject profiles outside the current bundle."
Assert-ProjectInvariant -Condition ($baseText -match '\[IO\.Path\]::GetFileName\(\$SavedProfilePath\)') -Message "Autostart repair must rebase a moved profile by file name."
Assert-ProjectInvariant -Condition ($baseText -match 'managed-winws-options\.txt') -Message "Managed autostart must use a short winws response-file command."
Assert-ProjectInvariant -Condition ($baseText -match 'Sync-GxSelectedAutostartState[\s\S]*?-Enabled \$true') -Message "Enabling managed autostart must synchronize selected-config state."
Assert-ProjectInvariant -Condition ($baseText -match 'Sync-GxSelectedAutostartState[\s\S]*?-Enabled \$false') -Message "Disabling managed autostart must synchronize selected-config state."
Assert-ProjectInvariant -Condition ($baseText -match '\$binaryPath = \(''"\{0\}" @"\{1\}"''') -Message "Service ImagePath must reference the managed winws options file instead of embedding all arguments."
$consoleText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\user-console.ps1"))
Assert-ProjectInvariant -Condition ($consoleText -match 'function Restore-MovedBundleAutostart') -Message "Portable move recovery is missing from the user console."
Assert-ProjectInvariant -Condition ($consoleText -match "Invoke-Engine 'autostart-repair'") -Message "Portable move recovery must rebuild the service for the current bundle path."
Assert-ProjectInvariant -Condition ($consoleText -match 'Test-ZapretServiceOwnedByProject -ServiceKey \$serviceKey -Root \$ProjectRoot') -Message "Portable move recovery must not replace a foreign zapret service."
Assert-ProjectInvariant -Condition ($consoleText -match '\$needsPathRebind = \(-not \$serviceKey\) -or \(-not \$serviceOwnedByCurrentProject\)') -Message "Portable move recovery must not treat a missing profile as a moved folder."
Assert-ProjectInvariant -Condition ($consoleText -match 'function Test-RuntimeStateFromAnotherComputer') -Message "Portable launcher must distinguish another computer from a folder move on the same computer."
Assert-ProjectInvariant -Condition ($consoleText -match 'старый профиль и автозапуск не импортируются') -Message "A copied bundle must not install another computer's network profile."
Assert-ProjectInvariant -Condition ($consoleText -match 'сначала пункт 1[^\r\n]+пункт 5') -Message "Primary menu must explain the first-run sequence for another PC."
$networkFingerprint = @($baseFunctions | Where-Object { $_.Name -eq "Get-NetworkFingerprint" } | Select-Object -First 1)
Assert-ProjectInvariant -Condition ($networkFingerprint.Count -eq 1) -Message "Get-NetworkFingerprint is missing."
if ($networkFingerprint.Count -eq 1) {
    $networkFingerprintText = $networkFingerprint[0].Extent.Text
    Assert-ProjectInvariant -Condition ($networkFingerprintText -match '\$null -ne \$_\.IPv4DefaultGateway') -Message "Network fingerprint must ignore transient adapters without an IPv4 default route."
    Assert-ProjectInvariant -Condition ($networkFingerprintText -notmatch '\.IPv4Address') -Message "Network fingerprint must not depend on a DHCP-assigned local address."
    Assert-ProjectInvariant -Condition ($networkFingerprintText -match 'Sort-Object -Unique') -Message "Network fingerprint inputs must be order-independent."
}

$coreText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "services\gx-core.psm1"))
Assert-ProjectInvariant -Condition ($coreText -match '--ssl-revoke-best-effort') -Message "HTTPS probes must tolerate temporarily unavailable Windows CRL endpoints."
Assert-ProjectInvariant -Condition ($coreText -match '\$youtubeFull = \(\$youtubeOk -and \(\$googleVideo\.status -eq "OK"\)\)') -Message "GoogleVideo must remain a diagnostic instead of a hard YouTube failure."
Assert-ProjectInvariant -Condition ($coreText -match 'tcp_ipv4 = \[PSCustomObject\]@\{[^\r\n]*status = \$discord\.status') -Message "L1 TCP status must reflect the Discord handshake, not the whole endpoint matrix."

$strictText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "diagnostics\gx-strict.ps1"))
Assert-ProjectInvariant -Condition ($strictText -notmatch '(?i)taskkill\s+/f\s+/im\s+winws\.exe') -Message "Direct taskkill bypass found in strict layer."
Assert-ProjectInvariant -Condition ($strictText -notmatch '(?i)sc\.exe\s+(stop|delete)\s+WinDivert') -Message "Direct WinDivert service mutation found outside the lifecycle helper."
Assert-ProjectInvariant -Condition ($strictText -match 'Assert-GxDisruptiveVerificationAllowed') -Message "Disruptive verification guard is missing."
Assert-ProjectInvariant -Condition ($strictText -match 'function Test-GxDiscord443Light') -Message "Light Discord TCP probe is missing."
Assert-ProjectInvariant -Condition ($strictText -match 'Test-GxDiscord443Light -CurlPath \$CurlPath -Attempts 3 -RequiredSuccesses 2') -Message "Light sort must run exactly three IPv4 TLS probes for discord.com:443 and require two successes."
Assert-ProjectInvariant -Condition ($strictText -match 'QUICK ACTIVE PROFILE VERIFIED') -Message "Light sort must verify the active winws PID and command line before probing."
Assert-ProjectInvariant -Condition ($strictText -match 'LIGHT BASELINE:') -Message "Light sort must measure a no-bypass baseline before profiles."
Assert-ProjectInvariant -Condition ($strictText -match 'QUICK CLEANUP VERIFIED') -Message "Light sort must verify that winws is gone after every tested profile."
Assert-ProjectInvariant -Condition ($strictText -match '-QuietClassification:\$SimpleOutput') -Message "Simple light-sort output must suppress classification move panels."
Assert-ProjectInvariant -Condition ($strictText -match '\$logical = if \(-not \$isWork\) \{ "broken" \} else \{ \[string\]\(Get-ObjectPropertyValue') -Message "WORK/BROKEN normalization must preserve the verifier's usability metadata."
Assert-ProjectInvariant -Condition ($strictText -match 'Name = "YoutubeUsable"[\s\S]*?Get-ObjectPropertyValue -InputObject \$Result -Name "YoutubeUsable"') -Message "WORK/BROKEN normalization must preserve explicit YouTube usability."
Assert-ProjectInvariant -Condition ($strictText -match 'Name = "LeagueSafe"[\s\S]*?Get-ObjectPropertyValue -InputObject \$Result -Name "LeagueSafe"') -Message "WORK/BROKEN normalization must preserve explicit League safety without inventing it."
Assert-ProjectInvariant -Condition ($strictText -match 'average_time_ms = \$averageTimeMs') -Message "Light probes must expose average latency from successful attempts."
Assert-ProjectInvariant -Condition ($strictText -match 'Sort-Object @\{ Expression = \{ \$latency = \[int\].*?LatencyMs') -Message "Quick recommendation must rank WORK profiles by measured latency."
Assert-ProjectInvariant -Condition ($strictText -notmatch 'QUICK AUTOSTART SET:') -Message "Discord-only light sort must never change managed autostart."
Assert-ProjectInvariant -Condition ($strictText -match 'GXBRIEL\.QuickSeedResults\.v2') -Message "Quick results must have a versioned cache contract."
Assert-ProjectInvariant -Condition ($strictText -notmatch 'Read-JsonFile -Path \(Join-Path \$StatePath "quick-seed-results\.json"\)') -Message "Autostart must not consume Discord-only quick results."
Assert-ProjectInvariant -Condition ($strictText -match 'function Initialize-GxPortableRuntimeState') -Message "Imported machine-specific runtime state must be isolated on another PC."
Assert-ProjectInvariant -Condition ($strictText -match '\$selectedMatchesNetwork') -Message "Selected-config autostart fallback must match the current network fingerprint."
Assert-ProjectInvariant -Condition ($strictText -match '\$readyMessage = if .*autostart_enabled') -Message "Health summary must account for an already enabled autostart."
Assert-ProjectInvariant -Condition ($strictText -match '\[IO\.File\]::ReadAllText\(\$responsePath\)') -Message "Runtime verification must expand managed winws response files."
Assert-ProjectInvariant -Condition ($strictText -match 'ConvertTo-GxWorkBrokenResult -Result \$result') -Message "Every public verification result must collapse to WORK/BROKEN."
Assert-ProjectInvariant -Condition ($strictText -match 'strict endpoint-matrix verdict is authoritative') -Message "Strict endpoint failures must not be promoted to partial WORK by the real-user classifier."
Assert-ProjectInvariant -Condition ($strictText -match '\$workState[\s\S]*?\"WORK\" \{ if \(\$isWorking\) \{ \"work\" \} else \{ \"broken\" \} \}') -Message "Move-plan must derive WORK placement from the verified result, not the source folder."
Assert-ProjectInvariant -Condition (@([regex]::Matches($strictText, '\$applied\.Add\(\[PSCustomObject\]\@\{ source_path = \$sourcePath; destination_path = \$destinationPath; action = \$action; applied = \$true')).Count -eq 1) -Message "Move-plan apply manifest must record each successful move exactly once."
Assert-ProjectInvariant -Condition ($strictText -match 'selected-config\.json') -Message "Autostart must support a proven selected WORK profile before full verification."
Assert-ProjectInvariant -Condition ($strictText -notmatch 'if \(@\(\$choices\)\.Count -eq 0\) \{\s*Write-Warn') -Message "Autostart must not report success when no usable profile exists."
Assert-ProjectInvariant -Condition ($strictText -match '\$includeRisky = \(\$Action -in @\("set", "recommended"\)\)') -Message "Recommended autostart must accept the safest strict-WORK candidate when conservative static risk flags remain."
Assert-ProjectInvariant -Condition ($strictText -match 'function Get-GxSelectedAutostartFallback') -Message "Autostart must fall back to the freshly applied and health-verified selected profile when verification cache has no candidates."

$webProfilePath = Join-Path $ProjectRoot "tools\test-web-profiles.ps1"
$webProfileText = [IO.File]::ReadAllText($webProfilePath)
Assert-ProjectInvariant -Condition ($webProfileText -match 'function Test-ProfileWinwsDependency') -Message "Web profile tester must validate winws.exe dependency before launching a batch profile."
Assert-ProjectInvariant -Condition ($webProfileText -match 'profile dependency missing') -Message "Web profile tester must skip profiles whose relative winws.exe path is missing."
$webProfileFunctions = @(Get-ScriptFunctions -Path $webProfilePath)
$localNetworkFingerprint = @($webProfileFunctions | Where-Object { $_.Name -eq "Get-NetworkFingerprintLocal" } | Select-Object -First 1)
Assert-ProjectInvariant -Condition ($localNetworkFingerprint.Count -eq 1) -Message "Get-NetworkFingerprintLocal is missing."
if ($localNetworkFingerprint.Count -eq 1) {
    $localNetworkFingerprintText = $localNetworkFingerprint[0].Extent.Text
    Assert-ProjectInvariant -Condition ($localNetworkFingerprintText -match '\$null -ne \$_\.IPv4DefaultGateway') -Message "Web test network fingerprint must ignore adapters without an IPv4 default route."
    Assert-ProjectInvariant -Condition ($localNetworkFingerprintText -notmatch '\.IPv4Address') -Message "Web test network fingerprint must not depend on a DHCP-assigned local address."
    Assert-ProjectInvariant -Condition ($localNetworkFingerprintText -match 'Sort-Object -Unique') -Message "Web test network fingerprint inputs must be order-independent."
}

$controlText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "services\control-center.ps1"))
Assert-ProjectInvariant -Condition ($controlText -notmatch 'ExecutablePath\s+-ieq\s+\$binPath') -Message "LoL Fix must be detected by profile arguments, not the shared winws.exe path."
Assert-ProjectInvariant -Condition (-not (Test-Path -LiteralPath (Join-Path $ProjectRoot "current.bat"))) -Message "Legacy root current.bat must not be used as selected-profile state."
Assert-ProjectInvariant -Condition ($controlText -notmatch 'GX_ALLOW_UNSAFE_WHILE_LEAGUE_RUNNING|GX_ALLOW_LOL_STRICT_WHILE_RUNNING') -Message "Legacy League safety override names must not be used."
Assert-ProjectInvariant -Condition ($controlText -match 'function Test-LeagueGameRunningLocal') -Message "Riot Client and active League match detection must be separate."
Assert-ProjectInvariant -Condition ($controlText -match '\[IO\.File\]::ReadAllText\(\$responsePath\)') -Message "LoL health must inspect managed winws response-file options."
Assert-ProjectInvariant -Condition ($controlText -match 'function Test-TlsEndpointLocal') -Message "LoL health must validate TLS, not only TCP connect."
Assert-ProjectInvariant -Condition ($controlText -match 'Test-TlsEndpointLocal -HostName \$check\.Host') -Message "LoL endpoint matrix must use TLS validation."
Assert-ProjectInvariant -Condition ($controlText -notmatch 'profiles\\broken\\League of Legends Fix\.bat') -Message "A separate BROKEN LoL runtime must not be used."
Assert-ProjectInvariant -Condition ($controlText -match '"full-sort"\s*\{[\s\S]*?"full-verify"[\s\S]*?"apply-moves"[\s\S]*?"autostart-recommended"') -Message "Full test must sort WORK/BROKEN and activate the proven recommendation."
Assert-ProjectInvariant -Condition ($controlText -notmatch 'Read-Host .*VERIFY') -Message "Interactive confirmations must use Y/N instead of typed VERIFY."
Assert-ProjectInvariant -Condition ($controlText -match 'function Confirm-DefaultYesLocal') -Message "Control center must provide a default-Yes Y/N confirmation."
Assert-ProjectInvariant -Condition ($controlText -match 'Read-Host "\u0412\u0440\u0435\u043c\u044f \u0441\u0431\u043e\u0440\u0430 \u0432 \u0441\u0435\u043a\u0443\u043d\u0434\u0430\u0445 \[60\]"') -Message "LoL endpoint capture duration prompt is missing."
Assert-ProjectInvariant -Condition ($controlText -match 'DurationSeconds \$captureDuration -IncludeBlitz') -Message "LoL endpoint capture must use the user-selected duration."
foreach ($menuAction in @('return "full-sort"', 'return "verify-work"', 'return "light-sort"', 'return "list-update"', 'return "autostart-recommended"')) {
    Assert-ProjectInvariant -Condition ($controlText.Contains($menuAction)) -Message ("Primary menu action missing: {0}" -f $menuAction)
}

$consoleText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\user-console.ps1"))
$tasksText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\manage-tasks.ps1"))
Assert-ProjectInvariant -Condition ($consoleText -match "'auto-update'\s*\{") -Message "Public auto-update action is missing."
Assert-ProjectInvariant -Condition ($consoleText -match 'DurationSeconds\s+\$duration\s+-IncludeBlitz') -Message "Auto-update must capture Riot/League and Blitz endpoints."
Assert-ProjectInvariant -Condition ($consoleText -match '''4''\s*\{\s*\$durationText = Read-Host') -Message "Primary menu item 4 must ask the user for capture duration."
Assert-ProjectInvariant -Condition ($consoleText -notmatch "Invoke-UserAction 'auto-update' '60'") -Message "Primary menu item 4 must not hardcode a 60-second capture."
Assert-ProjectInvariant -Condition ($consoleText -notmatch 'Read-Host .*VERIFY') -Message "Primary launcher confirmations must use Y/N instead of typed VERIFY."
Assert-ProjectInvariant -Condition ($consoleText -match '\[Y/n\]') -Message "Primary launcher confirmation must default to Yes."
Assert-ProjectInvariant -Condition ($consoleText -match 'function Assert-PortableHost') -Message "Primary launcher must validate portable runtime prerequisites."
Assert-ProjectInvariant -Condition ($consoleText -match 'function Get-WinwsOwnershipSummary') -Message "Primary launcher must distinguish project winws from foreign instances."
Assert-ProjectInvariant -Condition ($consoleText -match '\$winws\.Foreign') -Message "Primary launcher must visibly report foreign winws instances."
Assert-ProjectInvariant -Condition ($consoleText -match 'function Reset-ImportedGameModeFlag') -Message "A copied package must not inherit game mode from another PC."
Assert-ProjectInvariant -Condition ($consoleText -match '\$status = "STALE/\$\(\$service\.Status\)"') -Message "Primary launcher must detect an autostart service bound to another folder."
Assert-ProjectInvariant -Condition ($consoleText -notmatch "\.'zapret-bundle'") -Message "Primary launcher must read optional service metadata safely."
Assert-ProjectInvariant -Condition ($consoleText -match "'autostart-off'\s*\{") -Message "Primary launcher must expose an autostart disable action."
Assert-ProjectInvariant -Condition ($consoleText -match "Invoke-Engine 'autostart-remove'") -Message "Autostart disable action must remove managed autostart."
Assert-ProjectInvariant -Condition (($consoleText -match '\$autostart\.Status') -and ($consoleText -match '\$autostart\.Profile')) -Message "Primary launcher must display the active autostart profile separately from service status."
Assert-ProjectInvariant -Condition ($consoleText -match "Invoke-Engine 'autostart-repair'[\s\S]*?Invoke-Engine 'autostart-recommended'") -Message "Autostart repair must fall back to a proven recommended profile when saved state cannot repair the service."
Assert-ProjectInvariant -Condition ($consoleText -match "'full-sort'[\s\S]*?Invoke-Engine 'full-verify'[\s\S]*?Invoke-Engine 'apply-moves'[\s\S]*?Invoke-Engine 'autostart-recommended'") -Message "Primary full test must verify, sort, and activate the proven recommendation in sequence."
Assert-ProjectInvariant -Condition ($consoleText -match "'5'\s*\{\s*Show-AutostartMenu\s*\}") -Message "Primary menu item 5 must open autostart management."
Assert-ProjectInvariant -Condition ($tasksText -notmatch '(?m)^\s*Register-ScheduledTask') -Message "Endpoint parser must never be registered for automatic execution."
Assert-ProjectInvariant -Condition ($tasksText -match 'STALE PATH \| profile: \$profile') -Message "Task status must detect a service bound to another project folder."
Assert-ProjectInvariant -Condition ($tasksText -notmatch "\.'zapret-bundle'") -Message "Task status must read optional service metadata safely."
Assert-ProjectInvariant -Condition ($tasksText -match 'PROFILE MISSING') -Message "Task status must detect an autostart profile that no longer exists."
Assert-ProjectInvariant -Condition ($tasksText -match 'profile: \$profile') -Message "Task status must display the active autostart profile."
Assert-ProjectInvariant -Condition ($consoleText -notmatch "Invoke-Elevated -ElevatedAction 'task-updates-on'") -Message "UI must not offer automatic endpoint parsing."
Assert-ProjectInvariant -Condition ($tasksText -notmatch 'GXBRIEL_ZAPRET LoL Fix|LoLAutostart|lol-on|lol-off') -Message "Legacy separate LoL autostart task must not exist."

$selectedListsText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "profiles\lists\selected.txt"))
$updateListsText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\update-lists.ps1"))
$importBlitzText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\import-blitzfix.ps1"))
$captureText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "tools\capture-and-update.ps1"))
$traceText = [IO.File]::ReadAllText((Join-Path $ProjectRoot "BlitzFix\tools\blitzfix-trace.ps1"))
$canonicalProfile = @(
    Get-ChildItem -LiteralPath (Join-Path $ProjectRoot "profiles\work"), (Join-Path $ProjectRoot "profiles\broken") -File -Filter "general (ALT12).bat" -ErrorAction SilentlyContinue |
    Select-Object -First 1
)
Assert-ProjectInvariant -Condition ($canonicalProfile.Count -eq 1) -Message "Canonical general (ALT12) profile is missing."
$activeProfileText = if ($canonicalProfile.Count -eq 1) { [IO.File]::ReadAllText($canonicalProfile[0].FullName) } else { "" }
Assert-ProjectInvariant -Condition ($selectedListsText -match '(?m)^list-lol\.txt$') -Message "LoL domains must be included in list-ultimate."
Assert-ProjectInvariant -Condition ($updateListsText -match 'function Rebuild-AllIpSet') -Message "LoL IPs must be rebuilt into ipset-all.txt."
Assert-ProjectInvariant -Condition ($captureText -match '-TraceSlug \$slug') -Message "Menu item 4 must import the trace produced by its own capture."
Assert-ProjectInvariant -Condition ($captureText -match 'Discord is not running') -Message "Menu item 4 must fail when Discord is not running instead of reporting a skipped capture as success."
Assert-ProjectInvariant -Condition ($captureText -match 'Observed groups: Riot/League=') -Message "Menu item 4 must report which target process groups were actually observed."
Assert-ProjectInvariant -Condition ($importBlitzText -match 'apptrace-\{0\}-endpoints\.json') -Message "Blitz import must support an exact trace slug."
Assert-ProjectInvariant -Condition ($importBlitzText -match '\[switch\]\$SkipRemote') -Message "Blitz import must support a no-network mode."
Assert-ProjectInvariant -Condition ($updateListsText -match 'import-blitzfix\.ps1.*-SkipRemote:\$SkipRemote') -Message "List update must pass -SkipRemote through to Blitz import."
Assert-ProjectInvariant -Condition ($importBlitzText -match '\^apptrace-\(games\|lol\|lol-now\|lol-auth') -Message "Default Blitz import must ignore unrelated traces such as Splice."
Assert-ProjectInvariant -Condition ($importBlitzText -notmatch 'No BlitzFix endpoint JSON files found') -Message "A clean PC must rebuild LoL lists without a historical endpoint trace."
Assert-ProjectInvariant -Condition ($importBlitzText -match '\$parsedItems \| ForEach-Object') -Message "PowerShell 5 must enumerate every endpoint in a top-level JSON array."
Assert-ProjectInvariant -Condition ($importBlitzText -match '\$remotePort -in @\(2099, 5222, 5223\)') -Message "Established Riot PVP endpoints must be trusted even when the DNS cache has no hostname."
Assert-ProjectInvariant -Condition ($importBlitzText -match 'list-lol-discovered\.txt') -Message "Automatically discovered LoL domains must persist across short captures."
Assert-ProjectInvariant -Condition ($importBlitzText -match 'ipset-lol-discovered\.txt') -Message "Automatically discovered LoL IPs must persist across short captures."
Assert-ProjectInvariant -Condition ($traceText -match 'function Test-ExternalEndpointRecord') -Message "Endpoint capture must exclude loopback, unspecified, and private peers."
Assert-ProjectInvariant -Condition ($traceText -match 'AllowedDomainSuffixes') -Message "Endpoint capture must filter global DNS cache noise by approved suffixes."
Assert-ProjectInvariant -Condition ($captureText -match 'diagnostic only; not added to winws') -Message "Match-server ports must remain diagnostic instead of entering the DPI filter."
Assert-ProjectInvariant -Condition ($activeProfileText -notmatch '--wf-tcp=[^\r\n]*\b2099\b') -Message "League platform TCP 2099 must stay outside winws because it breaks LCDS legacy TLS login."
Assert-ProjectInvariant -Condition ($activeProfileText -notmatch '--filter-tcp=2099') -Message "League platform TCP 2099 must not be desynchronized."
$workProfileText = ((Get-ChildItem -LiteralPath (Join-Path $ProjectRoot "profiles\work") -File -Filter "*.bat" | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n")
Assert-ProjectInvariant -Condition ($workProfileText -notmatch '1024-65535') -Message "Work profiles must not use broad game range 1024-65535 because it includes League LCDS TCP 2099."
$compatServiceText = Get-Content -LiteralPath (Join-Path $ProjectRoot "service.bat") -Raw
Assert-ProjectInvariant -Condition ($compatServiceText -notmatch '1024-65535') -Message "Compatibility service.bat must not use broad game range 1024-65535 because it includes League LCDS TCP 2099."
Assert-ProjectInvariant -Condition ($activeProfileText -match '--filter-tcp=443 --hostlist="%LISTS%list-discord\.txt"') -Message "Discord HTTPS must use its proven dedicated strategy before generic TCP 443 rules."
Assert-ProjectInvariant -Condition ($activeProfileText -match '--filter-tcp=443 --hostlist="%LISTS%list-google\.txt"[^\r\n]*--dpi-desync=fake,multisplit') -Message "YouTube/Google HTTPS must use the verified fake,multisplit strategy."
Assert-ProjectInvariant -Condition ($activeProfileText -notmatch '--filter-tcp=443 --hostlist="%LISTS%list-google\.txt"[^\r\n]*hostfakesplit') -Message "YouTube/Google HTTPS must not use hostfakesplit because it can corrupt TLS."
Assert-ProjectInvariant -Condition ($activeProfileText -match '--filter-tcp=80,443 --hostlist="%LISTS%list-ultimate\.txt"') -Message "YouTube auxiliary domains must be covered by list-ultimate."
Assert-ProjectInvariant -Condition ($activeProfileText -notmatch '--wf-udp=[^\r\n]*(5000-5500|7000-8000)') -Message "Latency-sensitive League match UDP must never enter winws."
Assert-ProjectInvariant -Condition ($strictText -match 'Get-GxAutostartProfileChoices[^\r\n]+-IncludeRisky:\$includeRisky') -Message "Explicit and recommended autostart may use the safest strict-WORK profile when only conservative static risk flags remain."
Assert-ProjectInvariant -Condition ($strictText -match 'PROFILE FILE:') -Message "Detailed autostart status must report whether the saved profile file still exists."

$batchFiles = @(
    Get-ChildItem -LiteralPath $ProjectRoot -Recurse -File |
        Where-Object {
            ($_.Extension -in @(".cmd", ".bat")) -and
            ($_.FullName -notmatch "\\(logs|temp|cache|core\\cygwin)\\")
        }
)
foreach ($file in $batchFiles) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    $text = [Text.Encoding]::ASCII.GetString($bytes)
    Assert-ProjectInvariant -Condition (-not [regex]::IsMatch($text, '(?<!\r)\n')) -Message ("Bare LF in batch file: {0}" -f $file.FullName)
    Assert-ProjectInvariant -Condition (@($bytes | Where-Object { $_ -gt 127 }).Count -eq 0) -Message ("Non-ASCII byte in batch file: {0}" -f $file.FullName)
}

$jsonFiles = @(Get-ChildItem -LiteralPath (Join-Path $ProjectRoot "config") -File -Filter "*.json" -ErrorAction SilentlyContinue)
foreach ($file in $jsonFiles) {
    try {
        [void](Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json)
        Assert-ProjectInvariant -Condition $true -Message ""
    } catch {
        Assert-ProjectInvariant -Condition $false -Message ("Invalid JSON state: {0}: {1}" -f $file.FullName, $_.Exception.Message)
    }
}

$requiredFiles = @(
    "core\winws.exe",
    "profiles\bin\winws.exe",
    "core\WinDivert64.sys",
    "profiles\bin\WinDivert64.sys",
    "profiles\lists\list-general.txt",
    "profiles\lists\list-youtube.txt",
    "profiles\lists\list-discord.txt",
    "profiles\lists\list-lol.txt",
    "profiles\lists\ipset-lol.txt",
    "profiles\lists\list-lol-discovered.txt",
    "profiles\lists\ipset-lol-discovered.txt"
)
foreach ($relativePath in $requiredFiles) {
    Assert-ProjectInvariant -Condition (Test-Path -LiteralPath (Join-Path $ProjectRoot $relativePath) -PathType Leaf) -Message ("Required file missing: {0}" -f $relativePath)
}

$directOnlyDomains = @('datalake.v2.iesdev.com', 'lol.v2.iesdev.com')
$staticExcludes = @(Get-Content -LiteralPath (Join-Path $ProjectRoot 'profiles\lists\list-exclude.txt') -ErrorAction SilentlyContinue |
    ForEach-Object { $_.Trim().ToLowerInvariant() } |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
foreach ($domain in $directOnlyDomains) {
    Assert-ProjectInvariant -Condition ($staticExcludes -contains $domain) -Message ("Blitz direct-only API domain is not excluded from DPI processing: {0}" -f $domain)
}

$coreWinws = Join-Path $ProjectRoot "core\winws.exe"
$profileWinws = Join-Path $ProjectRoot "profiles\bin\winws.exe"
if ((Test-Path -LiteralPath $coreWinws) -and (Test-Path -LiteralPath $profileWinws)) {
    $sameBinary = (Get-FileSha256Hex -Path $coreWinws) -eq (Get-FileSha256Hex -Path $profileWinws)
    Assert-ProjectInvariant -Condition $sameBinary -Message "core and profiles winws.exe binaries differ."
}

$module = Import-Module (Join-Path $ProjectRoot "services\gx-core.psm1") -Force -PassThru
$profileResults = @(
    & $module {
        param([string]$Root)
        $profiles = @(
            Get-ChildItem -LiteralPath (Join-Path $Root "profiles\work"), (Join-Path $Root "profiles\broken") -File -Filter "*.bat" -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -ine "service.bat" }
        )
        foreach ($profile in $profiles) {
            try {
                $plan = Resolve-ProfileLaunchPlan -BundlePath $Root -ConfigPath $profile.FullName -ProfileName $profile.BaseName -Mode "invariant-test"
                $bundlePrefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
                $exePath = [IO.Path]::GetFullPath([string]$plan.ExePath)
                $absoluteReferences = @([regex]::Matches([string]$plan.Arguments, '"(?<path>[A-Za-z]:\\[^\"]+)"') | ForEach-Object {
                    $_.Groups['path'].Value
                })
                $invalidReferences = @($absoluteReferences | Where-Object {
                    (-not ([IO.Path]::GetFullPath($_).StartsWith($bundlePrefix, [StringComparison]::OrdinalIgnoreCase))) -or
                    (-not (Test-Path -LiteralPath $_ -PathType Leaf))
                })
                $ok =
                    (-not [string]::IsNullOrWhiteSpace([string]$plan.Arguments)) -and
                    $exePath.StartsWith($bundlePrefix, [StringComparison]::OrdinalIgnoreCase) -and
                    (Test-Path -LiteralPath $exePath -PathType Leaf) -and
                    ($invalidReferences.Count -eq 0)
                [PSCustomObject]@{
                    Path = $profile.FullName
                    Ok = $ok
                    Error = if ($ok) { "" } else { "Executable or quoted file reference escapes the bundle or is missing." }
                }
            } catch {
                [PSCustomObject]@{ Path = $profile.FullName; Ok = $false; Error = $_.Exception.Message }
            }
        }
    } $ProjectRoot
)
foreach ($result in $profileResults) {
    Assert-ProjectInvariant -Condition ([bool]$result.Ok) -Message ("Profile parse failed: {0}: {1}" -f $result.Path, $result.Error)
}

$payload = [ordered]@{
    status = if ($failures.Count -eq 0) { "PASS" } else { "FAIL" }
    checks = $checks
    powershell_files = $sourceFiles.Count
    batch_files = $batchFiles.Count
    json_files = $jsonFiles.Count
    profiles = $profileResults.Count
    router_definitions = $routerDefinitions.Count
    failures = @($failures)
}
$payload | ConvertTo-Json -Depth 5

if ($failures.Count -gt 0) {
    exit 1
}
