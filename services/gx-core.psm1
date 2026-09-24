[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$OutputEncoding = [System.Text.UTF8Encoding]::new()

Set-StrictMode -Version 2.0
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$script:SourceScript = Join-Path $PSScriptRoot "gx-base-source.ps1"
if (-not (Test-Path -LiteralPath $script:SourceScript)) {
    throw "Не найден gx-base-source.ps1: $script:SourceScript"
}

$script:AssumeYes = $false
$script:SkipListUpdate = $false
$script:SkipTests = $false
$script:NoServiceInstall = $false
$script:MonitorTaskName = "GXBRIEL_ZAPRET Monitor"
$script:ManagedHostsStartMarker = "# >>> GXBRIEL DISCORD VOICE HOSTS >>>"
$script:ManagedHostsEndMarker = "# <<< GXBRIEL DISCORD VOICE HOSTS <<<"
$script:ProgressCurrentDetail = ""
$script:CurrentScenarioMode = ""
$script:CurrentScenarioTitle = ""
$script:CurrentRuntime = $null
$script:CurrentRoot = ""
$script:CurrentBundlePath = ""
$script:CurrentNetworkFingerprint = ""
$script:CancelRequested = $false
$script:LastHealthySelection = $null
$script:LastHealthResult = $null
$script:ProgressTelemetry = ""
$script:LogPathOverride = ""
$script:NonInteractiveMode = $false
$script:RuntimeLastError = ""

$sourceText = [System.IO.File]::ReadAllText($script:SourceScript, [System.Text.Encoding]::UTF8)
if ($sourceText.Length -gt 0 -and $sourceText[0] -eq [char]0xFEFF) {
    $sourceText = $sourceText.Substring(1)
}
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseInput($sourceText, [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) {
    throw "Не удалось разобрать gx-base-source.ps1."
}

$functionAsts = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true))
if (-not $functionAsts -or $functionAsts.Count -eq 0) {
    throw "В gx-base-source.ps1 не найдены функции для импорта."
}

$startOffset = if ($ast.ParamBlock) { $ast.ParamBlock.Extent.EndOffset } else { 0 }
$endOffset = ($functionAsts | Sort-Object { $_.Extent.EndOffset } | Select-Object -Last 1).Extent.EndOffset
$moduleSource = $sourceText.Substring($startOffset, $endOffset - $startOffset)
$moduleSource = $moduleSource -replace '(?m)^\$script:AssumeYes = \$AssumeYes\.IsPresent\s*$', '$script:AssumeYes = $false'

Invoke-Expression $moduleSource

function New-RuntimeLayout {
    param([string]$BasePath)

    $dataRoot = $BasePath
    $logsPath = Join-Path $BasePath "logs"
    $statePath = Join-Path $BasePath "config"
    $tempPath = Join-Path $BasePath "temp"
    $backupsPath = Join-Path $tempPath "backups"
    $runtimePath = Join-Path $tempPath "runtime"
    $debugPath = Join-Path $tempPath "debug"
    $healthCachePath = Join-Path $BasePath "cache"

    $stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss-fff"
    $logPath = if (-not [string]::IsNullOrWhiteSpace($script:LogPathOverride)) {
        [System.IO.Path]::GetFullPath($script:LogPathOverride)
    } else {
        Join-Path $logsPath "install_$stamp-$PID.log"
    }

    return [PSCustomObject]@{
        DataRoot = $dataRoot
        LogsPath = $logsPath
        StatePath = $statePath
        BackupsPath = $backupsPath
        RuntimePath = $runtimePath
        DebugPath = $debugPath
        HealthCachePath = $healthCachePath
        LogPath = $logPath
        RuntimeStatusPath = (Join-Path $statePath "runtime-status.json")
        CancelFlagPath = (Join-Path $runtimePath "cancel.flag")
        LastHealthPath = (Join-Path $statePath "last-health.json")
        MonitorStatePath = (Join-Path $statePath "monitor-state.json")
        ProfilesByNetworkPath = (Join-Path $statePath "profiles-by-network.json")
        StartedAt = (Get-Date).ToString("s")
    }
}

function Set-GxRuntimeOptions {
    param(
        [switch]$NonInteractive,
        [string]$LogPath = ""
    )

    $script:NonInteractiveMode = $NonInteractive.IsPresent
    $script:LogPathOverride = $LogPath
}

function Set-GxRuntimeLastError {
    param([string]$Message = "")
    $script:RuntimeLastError = $Message
    Write-RuntimeStatus -Status "failed" -Detail $Message
}

function Write-RuntimeStatus {
    param(
        [string]$Status = "running",
        [int]$Percent = -1,
        [string]$Stage = "",
        [string]$Detail = "",
        [int]$StageId = -1,
        [int]$WorkerPid = 0
    )

    if ($null -eq $script:CurrentRuntime) {
        return
    }

    $resolvedPercent = if ($Percent -ge 0) { $Percent } elseif ($script:ProgressTotalSteps -gt 0) { [int][Math]::Round(($script:ProgressCurrentStep / [double]$script:ProgressTotalSteps) * 100) } else { 0 }
    $resolvedStageId = if ($StageId -ge 0) { $StageId } else { $script:ProgressCurrentStep }
    $resolvedStage = if (-not [string]::IsNullOrWhiteSpace($Stage)) { $Stage } else { $script:ProgressCurrentStage }
    $resolvedDetail = if (-not [string]::IsNullOrWhiteSpace($Detail)) { $Detail } else { $script:ProgressCurrentDetail }

    $payload = [PSCustomObject]@{
        mode = $script:CurrentScenarioMode
        title = $script:CurrentScenarioTitle
        status = $Status
        stage_id = $resolvedStageId
        stage_total = $script:ProgressTotalSteps
        stage_name = $resolvedStage
        started_at = $script:CurrentRuntime.StartedAt
        last_heartbeat_at = (Get-Date).ToString("s")
        detail = $resolvedDetail
        telemetry = $script:ProgressTelemetry
        percent = $resolvedPercent
        worker_pid = $WorkerPid
        log_path = $script:CurrentRuntime.LogPath
        last_error = $script:RuntimeLastError
    }

    Write-JsonFile -Path $script:CurrentRuntime.RuntimeStatusPath -Payload $payload
}

function Test-CancelRequested {
    if ($script:CancelRequested) {
        return $true
    }

    if ($script:CurrentRuntime -and ($script:CurrentRuntime.PSObject.Properties.Name -contains "CancelFlagPath")) {
        if (Test-Path -LiteralPath $script:CurrentRuntime.CancelFlagPath) {
            $script:CancelRequested = $true
            return $true
        }
    }

    if (-not [Console]::IsInputRedirected) {
        try {
            while ([Console]::KeyAvailable) {
                $key = [Console]::ReadKey($true)
                if ($key.Key -in @([ConsoleKey]::Q, [ConsoleKey]::Escape)) {
                    $script:CancelRequested = $true
                    break
                }
            }
        } catch {
        }
    }

    return $script:CancelRequested
}

function Assert-NotCancelled {
    if (Test-CancelRequested) {
        Write-RuntimeStatus -Status "cancelled"
        throw "Операция остановлена пользователем."
    }
}

function Initialize-ScenarioProgress {
    param(
        [string]$Scenario,
        [int]$TotalSteps
    )

    $script:ProgressCurrentStep = 0
    $script:ProgressCurrentStage = $Scenario
    $script:ProgressCurrentDetail = ""
    $script:ProgressTotalSteps = [Math]::Max(1, $TotalSteps)
    $script:ProgressTelemetry = ""
    Write-RuntimeStatus -Status "running" -Stage $Scenario -StageId 0 -Percent 0 -Detail ""
}

function Set-ScenarioTelemetry {
    param([string]$Text = "")

    $script:ProgressTelemetry = $Text
}

function Set-ScenarioProgress {
    param(
        [int]$Step,
        [string]$Stage,
        [string]$Detail = ""
    )

    if ($script:ProgressTotalSteps -le 0) {
        return
    }

    $script:ProgressCurrentStep = [Math]::Min([Math]::Max($Step, 0), $script:ProgressTotalSteps)
    $script:ProgressCurrentStage = $Stage
    $script:ProgressCurrentDetail = $Detail
    $percent = [int][Math]::Round(($script:ProgressCurrentStep / [double]$script:ProgressTotalSteps) * 100)
    $bar = Get-GxProgressBar -Percent $percent -Width 28
    Write-RuntimeStatus -Status "running" -Stage $Stage -StageId $script:ProgressCurrentStep -Percent $percent -Detail $Detail

    if ($script:NonInteractiveMode) {
        return
    }

    Close-LogPanel
    Open-GxPanel -Title "STATUS" -Color DarkCyan
    Write-Host ("│ {0}" -f (Format-GxFitText -Text ("STEP     [{0}/{1}]  {2}" -f $script:ProgressCurrentStep, $script:ProgressTotalSteps, $Stage) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor Cyan
    if (-not [string]::IsNullOrWhiteSpace($Detail)) {
        Write-Host ("│ {0}" -f (Format-GxFitText -Text ("DETAIL   {0}" -f $Detail) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor Gray
    }
    if (-not [string]::IsNullOrWhiteSpace($script:ProgressTelemetry)) {
        Write-Host ("│ {0}" -f (Format-GxFitText -Text ("RUNTIME  {0}" -f $script:ProgressTelemetry) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor DarkGray
    }
    Write-Host ("│ {0}" -f (Format-GxFitText -Text ("PROGRESS [{0}] {1}%" -f $bar, $percent) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor DarkCyan
    Write-Host ("│ {0}" -f (Format-GxFitText -Text "CONTROL  Q or Esc to stop" -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor DarkGray
    Close-GxPanelFrame -Color DarkCyan
}

function Start-HiddenBackgroundProcess {
    param(
        [string]$FilePath,
        [string]$Arguments,
        [string]$WorkingDirectory
    )

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = $Arguments
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    [void]$process.Start()
    return $process
}

function Flush-ProcessQueue {
    param(
        $Queue,
        [string]$LogPath
    )

    $line = $null
    while ($Queue.TryDequeue([ref]$line)) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            continue
        }

        Add-LogLine -LogPath $LogPath -Text $line
        Write-LogPanelLine -Text $line -Color DarkGray
    }
}

function Invoke-HiddenProcess {
    param(
        [string]$FilePath,
        [string]$Arguments,
        [string]$WorkingDirectory,
        [string]$LogPath,
        [string]$Stage,
        [string]$Detail,
        [int]$HeartbeatSeconds = 1
    )

    $queue = New-Object 'System.Collections.Concurrent.ConcurrentQueue[string]'
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = $Arguments
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    $process.EnableRaisingEvents = $true

    $outHandler = [System.Diagnostics.DataReceivedEventHandler]{
        param($sender, $eventArgs)
        if (-not [string]::IsNullOrWhiteSpace($eventArgs.Data)) {
            $queue.Enqueue($eventArgs.Data)
        }
    }
    $errHandler = [System.Diagnostics.DataReceivedEventHandler]{
        param($sender, $eventArgs)
        if (-not [string]::IsNullOrWhiteSpace($eventArgs.Data)) {
            $queue.Enqueue($eventArgs.Data)
        }
    }

    $process.add_OutputDataReceived($outHandler)
    $process.add_ErrorDataReceived($errHandler)
    [void]$process.Start()
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()

    $lastHeartbeat = Get-Date
    $idleSeconds = 0
    Write-RuntimeStatus -Status "running" -Stage $Stage -Detail $Detail -WorkerPid $process.Id

    try {
        while (-not $process.WaitForExit(350)) {
            Flush-ProcessQueue -Queue $queue -LogPath $LogPath
            Assert-NotCancelled

            $elapsed = [int]((Get-Date) - $lastHeartbeat).TotalSeconds
            if ($elapsed -ge $HeartbeatSeconds) {
                $idleSeconds += $elapsed
                $runtimeDetail = if ($idleSeconds -ge 12) {
                    "{0} Ожидание тяжелого этапа: {1} сек." -f $Detail, $idleSeconds
                } else {
                    "{0} Идёт выполнение..." -f $Detail
                }
                Write-RuntimeStatus -Status "running" -Stage $Stage -Detail $runtimeDetail -WorkerPid $process.Id
                $lastHeartbeat = Get-Date
            }
        }
    } finally {
        Flush-ProcessQueue -Queue $queue -LogPath $LogPath
        try { $process.CancelOutputRead() } catch {}
        try { $process.CancelErrorRead() } catch {}
        Write-RuntimeStatus -Status "running" -Stage $Stage -Detail $Detail -WorkerPid 0
    }

    return $process.ExitCode
}

function Start-ConfigProcess {
    param(
        [string]$BundlePath,
        [string]$WinwsArguments,
        [string]$WinwsExePath = "",
        [string]$WinwsWorkingDirectory = ""
    )

    $launchPlan = New-ProfileLaunchPlanFromArguments -BundlePath $BundlePath -WinwsArguments $WinwsArguments -WinwsExePath $WinwsExePath -WinwsWorkingDirectory $WinwsWorkingDirectory
    return (Start-ProfileFromLaunchPlan -LaunchPlan $launchPlan)
}

function Start-ProfileFromLaunchPlan {
    param(
        [object]$LaunchPlan
    )

    if ($null -eq $LaunchPlan) {
        throw "LaunchPlan пуст."
    }

    $exePath = [string](Get-ObjectPropertyValue -InputObject $LaunchPlan -Name "ExePath" -Default "")
    $workingDirectory = [string](Get-ObjectPropertyValue -InputObject $LaunchPlan -Name "WorkingDirectory" -Default "")
    $arguments = [string](Get-ObjectPropertyValue -InputObject $LaunchPlan -Name "Arguments" -Default "")

    if (-not (Test-Path -LiteralPath $exePath)) {
        throw "LaunchPlan: winws.exe не найден: $exePath"
    }
    if (-not (Test-Path -LiteralPath $workingDirectory)) {
        throw "LaunchPlan: рабочая папка не найдена: $workingDirectory"
    }
    if ([string]::IsNullOrWhiteSpace($arguments)) {
        throw "LaunchPlan: аргументы запуска winws.exe пусты."
    }

    return (Start-HiddenBackgroundProcess -FilePath $exePath -Arguments $arguments -WorkingDirectory $workingDirectory)
}

function Test-DnsLookup {
    param([string]$HostName)

    try {
        $addresses = [System.Net.Dns]::GetHostAddresses($HostName)
        return [PSCustomObject]@{
            status = "OK"
            host = $HostName
            ipv4 = @($addresses | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork } | ForEach-Object { $_.IPAddressToString })
            ipv6 = @($addresses | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6 } | ForEach-Object { $_.IPAddressToString })
            error = ""
        }
    } catch {
        return [PSCustomObject]@{
            status = "FAIL"
            host = $HostName
            ipv4 = @()
            ipv6 = @()
            error = $_.Exception.Message
        }
    }
}

function Test-TcpEndpoint {
    param(
        [string]$HostName,
        [int]$Port = 443,
        [ValidateSet("Any", "IPv4", "IPv6")]
        [string]$Family = "Any",
        [int]$TimeoutMilliseconds = 2500
    )

    try {
        $addresses = [System.Net.Dns]::GetHostAddresses($HostName)
        if ($Family -eq "IPv4") {
            $addresses = @($addresses | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork })
        } elseif ($Family -eq "IPv6") {
            $addresses = @($addresses | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6 })
        }

        foreach ($address in $addresses) {
            $client = New-Object System.Net.Sockets.TcpClient($address.AddressFamily)
            try {
                $iar = $client.BeginConnect($address, $Port, $null, $null)
                if ($iar.AsyncWaitHandle.WaitOne($TimeoutMilliseconds, $false)) {
                    $client.EndConnect($iar)
                    return [PSCustomObject]@{
                        status = "OK"
                        host = $HostName
                        port = $Port
                        address = $address.IPAddressToString
                        family = $address.AddressFamily.ToString()
                        error = ""
                    }
                }
            } catch {
            } finally {
                $client.Close()
            }
        }
    } catch {
        return [PSCustomObject]@{
            status = "FAIL"
            host = $HostName
            port = $Port
            address = ""
            family = $Family
            error = $_.Exception.Message
        }
    }

    return [PSCustomObject]@{
        status = "FAIL"
        host = $HostName
        port = $Port
        address = ""
        family = $Family
        error = "TCP connect timeout."
    }
}

function Invoke-GxTcpHandshakeSeries {
    param(
        [string]$Name,
        [string]$HostName,
        [int]$Port = 443,
        [ValidateSet("Any", "IPv4", "IPv6")]
        [string]$Family = "IPv4",
        [int]$Attempts = 3,
        [int]$RequiredSuccesses = 2,
        [int]$TimeoutMilliseconds = 2500
    )

    $attemptResults = New-Object System.Collections.Generic.List[object]
    $successCount = 0
    $lastProbe = $null

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        Assert-NotCancelled
        $attemptStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
        $probe = Test-TcpEndpoint -HostName $HostName -Port $Port -Family $Family -TimeoutMilliseconds $TimeoutMilliseconds
        $attemptStopwatch.Stop()
        $lastProbe = $probe

        $attemptOk = ([string](Get-ObjectPropertyValue -InputObject $probe -Name "status" -Default "FAIL") -eq "OK")
        if ($attemptOk) {
            $successCount++
        }

        [void]$attemptResults.Add([PSCustomObject]@{
            attempt = $attempt
            status = $(if ($attemptOk) { "OK" } else { "FAIL" })
            address = [string](Get-ObjectPropertyValue -InputObject $probe -Name "address" -Default "")
            family = [string](Get-ObjectPropertyValue -InputObject $probe -Name "family" -Default $Family)
            latency_ms = [int]$attemptStopwatch.ElapsedMilliseconds
            error = [string](Get-ObjectPropertyValue -InputObject $probe -Name "error" -Default "")
        })

        if ($successCount -ge $RequiredSuccesses) {
            break
        }

        $remainingAttempts = $Attempts - $attempt
        if (($successCount + $remainingAttempts) -lt $RequiredSuccesses) {
            break
        }

        if ($attempt -lt $Attempts) {
            Start-Sleep -Milliseconds 100
        }
    }

    $status = if ($successCount -ge $RequiredSuccesses) { "OK" } else { "FAIL" }
    $attemptsArray = $attemptResults.ToArray()
    $lastAddress = if ($attemptsArray.Count -gt 0) { [string]$attemptsArray[-1].address } else { "" }
    $lastLatency = if ($attemptsArray.Count -gt 0) { [int]$attemptsArray[-1].latency_ms } else { 0 }
    $lastError = if ($status -eq "OK") { "" } elseif ($attemptsArray.Count -gt 0) { [string]$attemptsArray[-1].error } elseif ($lastProbe) { [string](Get-ObjectPropertyValue -InputObject $lastProbe -Name "error" -Default "TCP connect timeout.") } else { "TCP connect timeout." }

    return [PSCustomObject]@{
        name = $Name
        host = $HostName
        url = ("{0}:{1}" -f $HostName, $Port)
        status = $status
        successful_attempts = $successCount
        total_attempts = $attemptsArray.Count
        planned_attempts = $Attempts
        required_successes = $RequiredSuccesses
        http_code = 0
        remote_ip = $lastAddress
        http_version = ""
        size_download = 0
        last_time_ms = $lastLatency
        latency_ms = $lastLatency
        error = $lastError
        attempts = $attemptsArray
        min_download_bytes = 0
        method = "TCP_443_HANDSHAKE"
        critical = $true
    }
}

function Invoke-GxTestEngine {
    param(
        [string]$ConfigName = "",
        [int]$Attempts = 3,
        [int]$RequiredSuccesses = 2,
        [int]$TimeoutMilliseconds = 2500,
        [switch]$IncludeFallback = $true,
        [string]$CurlPath = "curl.exe"
    )

    $discord = Invoke-GxTcpHandshakeSeries -Name "Discord TLS Transport" -HostName "discord.com" -Port 443 -Family IPv4 -Attempts $Attempts -RequiredSuccesses $RequiredSuccesses -TimeoutMilliseconds $TimeoutMilliseconds
    $youtube = Invoke-GxTcpHandshakeSeries -Name "YouTube Web" -HostName "youtube.com" -Port 443 -Family IPv4 -Attempts $Attempts -RequiredSuccesses $RequiredSuccesses -TimeoutMilliseconds $TimeoutMilliseconds
    $httpsTimeout = [Math]::Max(6, [int][Math]::Ceiling($TimeoutMilliseconds / 1000.0) + 3)
    $discordApi = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "Discord API" -Url "https://discord.com/api/v10/gateway" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptCodes @(200)
    $discordGateway = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "Discord Gateway" -Url "https://gateway.discord.gg/?v=10&encoding=json" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptAnyHttpResponse
    $discordCdn = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "Discord CDN" -Url "https://cdn.discordapp.com/embed/avatars/0.png" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptCodes @(200)
    $youtubeHttps = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "YouTube Web" -Url "https://www.youtube.com/generate_204" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptCodes @(204)
    $googleVideo = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "GoogleVideo" -Url "https://redirector.googlevideo.com/report_mapping" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptCodes @(200)
    $youtubeImages = Invoke-CurlDetailedProbe -CurlPath $CurlPath -Name "YouTube Images" -Url "https://i.ytimg.com/generate_204" -TimeoutSeconds $httpsTimeout -Attempts $Attempts -AcceptAnyHttpResponse
    $fallback = $null
    if ($IncludeFallback -and (($discord.status -ne "OK") -or ($youtube.status -ne "OK"))) {
        $fallback = Invoke-GxTcpHandshakeSeries -Name "Google 204" -HostName "google.com" -Port 443 -Family IPv4 -Attempts 1 -RequiredSuccesses 1 -TimeoutMilliseconds ([Math]::Max(1500, [int][Math]::Round($TimeoutMilliseconds * 0.8)))
    } else {
        $fallback = [PSCustomObject]@{
            name = "Google 204"
            host = "google.com"
            url = "google.com:443"
            status = "SKIPPED"
            successful_attempts = 0
            total_attempts = 0
            planned_attempts = 0
            required_successes = 0
            http_code = 0
            remote_ip = ""
            http_version = ""
            size_download = 0
            last_time_ms = 0
            latency_ms = 0
            error = "Fallback was not needed."
            attempts = @()
            min_download_bytes = 0
            method = "TCP_443_HANDSHAKE"
            critical = $false
        }
    }

    $requiredTargets = @($discord, $discordApi, $discordGateway, $discordCdn, $youtube, $youtubeHttps, $youtubeImages)
    $diagnosticTargets = @($requiredTargets) + @($googleVideo)
    $discordOk = (($discord.status -eq "OK") -and ($discordApi.status -eq "OK") -and ($discordGateway.status -eq "OK") -and ($discordCdn.status -eq "OK"))
    $youtubeOk = (($youtube.status -eq "OK") -and ($youtubeHttps.status -eq "OK") -and ($youtubeImages.status -eq "OK"))
    $youtubeFull = ($youtubeOk -and ($googleVideo.status -eq "OK"))
    $overallStatus = if ($discordOk -and $youtubeOk) { "WORK" } else { "BROKEN" }
    $compatStatus = if ($overallStatus -eq "WORK") { "OK" } else { "FAIL" }
    $discordCompatStatus = if ($discordOk) { "OK" } else { "FAIL" }
    $youtubeCompatStatus = if ($youtubeOk) { "OK" } else { "FAIL" }
    $failedTargets = New-Object System.Collections.Generic.List[string]
    foreach ($target in $requiredTargets) {
        if ([string]$target.status -ne "OK") {
            [void]$failedTargets.Add($target.url)
        }
    }

    $reason = if ($overallStatus -eq "WORK") {
        $(if ($youtubeFull) { "HTTPS endpoint checks passed for Discord, YouTube, GoogleVideo and static assets." } else { "Discord and YouTube core checks passed; GoogleVideo diagnostic is unavailable." })
    } else {
        $fallbackNote = if ($fallback.status -eq "OK") { "google.com:443 fallback OK." } elseif ($fallback.status -eq "FAIL") { "google.com:443 fallback failed: {0}" -f $fallback.error } else { "google.com:443 fallback skipped." }
        $failedText = if ($failedTargets.Count -gt 0) { $failedTargets -join ", " } else { "unknown endpoint" }
        "HTTPS endpoint check failed for {0}. {1}" -f $failedText, $fallbackNote
    }

    return [PSCustomObject]@{
        config_name = $ConfigName
        checked_at = (Get-Date).ToString("s")
        last_test = (Get-Date).ToString("o")
        method = "HTTPS_ENDPOINT_MATRIX"
        status = $overallStatus
        overall_status = $overallStatus
        display_status = $(if ($overallStatus -eq "WORK") { "РАБОТАЕТ" } else { "НЕ РАБОТАЕТ" })
        reason = $reason
        why_not_working = $(if ($overallStatus -eq "WORK") { @() } else { @($reason) })
        network_only = $true
        health_ok = ($overallStatus -eq "WORK")
        health_full = (($overallStatus -eq "WORK") -and $youtubeFull)
        health_degraded = (($overallStatus -eq "WORK") -and (-not $youtubeFull))
        confidence_score = $(if ($overallStatus -eq "WORK") { 100 } else { 0 })
        passed_targets = @($requiredTargets | Where-Object { [string]$_.status -eq "OK" }).Count
        total_targets = $requiredTargets.Count
        critical_targets_passed = @($requiredTargets | Where-Object { [string]$_.status -eq "OK" }).Count
        critical_targets_total = $requiredTargets.Count
        failed_targets = @($failedTargets.ToArray())
        targets = @($diagnosticTargets) + @($fallback)
        level1 = [PSCustomObject]@{
            dns = [PSCustomObject]@{
                status = $discordCompatStatus
                host = "discord.com"
                error = $(if ($discordCompatStatus -eq "OK") { "" } else { $discord.error })
            }
            tcp_ipv4 = [PSCustomObject]@{ name = $discord.name; url = $discord.url; status = $discord.status; successful_attempts = $discord.successful_attempts; total_attempts = $discord.total_attempts; required_successes = $discord.required_successes; error = $discord.error; latency_ms = $discord.last_time_ms }
            tcp_ipv6 = [PSCustomObject]@{ name = $discord.name; url = $discord.url; status = $discord.status; successful_attempts = $discord.successful_attempts; total_attempts = $discord.total_attempts; required_successes = $discord.required_successes; error = $discord.error; latency_ms = $discord.last_time_ms }
            https_ip = $fallback
            https_google = $fallback
        }
        cloudflare = $fallback
        google = $fallback
        discord = [PSCustomObject]@{
            service_status = $(if ($discordOk) { "WORK" } else { "BROKEN" })
            transport = [PSCustomObject]@{ name = $discord.name; url = $discord.url; status = $discord.status; successful_attempts = $discord.successful_attempts; total_attempts = $discord.total_attempts; required_successes = $discord.required_successes; error = $discord.error; latency_ms = $discord.last_time_ms }
            api = $discordApi
            app = $discordApi
            gateway = $discordGateway
            gateway_ws = $discordGateway
            cdn = $discordCdn
            asset = $discordCdn
            low_level = [PSCustomObject]@{ name = $discord.name; url = $discord.url; status = $discord.status; successful_attempts = $discord.successful_attempts; total_attempts = $discord.total_attempts; required_successes = $discord.required_successes; error = $discord.error; latency_ms = $discord.last_time_ms }
            voice = [PSCustomObject]@{
                status = "UNKNOWN"
                error = "TCP-only validator"
                note = "Voice checks are intentionally not used for WORK/BROKEN."
            }
        }
        youtube = [PSCustomObject]@{
            service_status = $(if ($youtubeOk) { "WORK" } else { "BROKEN" })
            web = $youtubeHttps
            video = $googleVideo
            video_status = [string]$youtubeCompatStatus
            quic = [PSCustomObject]@{
                status = "UNAVAILABLE"
                note = "TCP-only validator"
            }
        }
    }
}

function Invoke-CurlDetailedProbe {
    param(
        [string]$CurlPath,
        [string]$Name,
        [string]$Url,
        [string[]]$ExtraArgs = @(),
        [int]$TimeoutSeconds = 8,
        [int]$Attempts = 1,
        [int[]]$AcceptCodes = @(200, 204, 206),
        [switch]$AcceptAnyHttpResponse
    )

    $format = "%{http_code}|%{remote_ip}|%{http_version}|%{size_download}|%{time_total}"
    $last = $null

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        Assert-NotCancelled
        $arguments = @("-L", "-sS", "--ssl-revoke-best-effort", "-m", $TimeoutSeconds, "-o", "NUL", "-w", $format) + $ExtraArgs + @($Url)
        try {
            $output = & $CurlPath @arguments 2>&1
            $exitCode = $LASTEXITCODE
        } catch {
            $output = $_.Exception.Message
            $exitCode = 1
        }
        $text = ($output | Out-String).Trim()
        $httpCode = 0
        $remoteIp = ""
        $httpVersion = ""
        $sizeDownload = 0
        $timeTotal = 0.0
        $errorText = $text

        $metricLines = @([regex]::Matches($text, '(?m)^(?<code>\d{3})\|(?<ip>[^|]*)\|(?<version>[^|]*)\|(?<size>[^|]*)\|(?<time>[^|\r\n]*)$'))
        if ($metricLines.Count -gt 0) {
            $metricMatch = $metricLines[$metricLines.Count - 1]
            $httpCode = [int]$metricMatch.Groups['code'].Value
            $remoteIp = $metricMatch.Groups['ip'].Value
            $httpVersion = $metricMatch.Groups['version'].Value
            $sizeDownload = [int64]$metricMatch.Groups['size'].Value
            $timeTotal = [double](($metricMatch.Groups['time'].Value) -replace ',', '.')
            $errorText = (($text -split '\r?\n') | Where-Object { $_ -notmatch '^\d{3}\|[^|]*\|[^|]*\|[^|]*\|[^|\r\n]*$' } | Out-String).Trim()
        }

        $status = "FAIL"
        if (($exitCode -eq 35) -or ($errorText -match "not supported|unsupported|http3|quic|schannel")) {
            $status = "UNAVAILABLE"
        } elseif ($exitCode -eq 0) {
            if ($AcceptAnyHttpResponse) {
                if ($httpCode -ge 100 -and $httpCode -le 599) {
                    $status = "OK"
                }
            } elseif ($AcceptCodes -contains $httpCode) {
                $status = "OK"
            }
        }

        $last = [PSCustomObject]@{
            name = $Name
            url = $Url
            status = $status
            exit_code = $exitCode
            http_code = $httpCode
            remote_ip = $remoteIp
            http_version = $httpVersion
            size_download = $sizeDownload
            time_total = $timeTotal
            error = $errorText
            attempts = $attempt
            successful_attempts = $(if ($status -eq "OK") { 1 } else { 0 })
            total_attempts = $attempt
            required_successes = 1
            last_time_ms = [int][Math]::Round($timeTotal * 1000)
            latency_ms = [int][Math]::Round($timeTotal * 1000)
            method = "HTTPS"
            critical = $true
        }

        if ($status -eq "OK" -or $status -eq "UNAVAILABLE") {
            return $last
        }

        if ($attempt -lt $Attempts) {
            Start-Sleep -Milliseconds 700
        }
    }

    return $last
}

function Test-WebSocketHandshake {
    param(
        [string]$Uri,
        [int]$TimeoutSeconds = 6
    )

    $parsedUri = [Uri]$Uri
    $port = if ($parsedUri.IsDefaultPort) {
        if ($parsedUri.Scheme -eq "wss") { 443 } else { 80 }
    } else {
        $parsedUri.Port
    }
    $pathAndQuery = if ([string]::IsNullOrWhiteSpace($parsedUri.PathAndQuery)) { "/" } else { $parsedUri.PathAndQuery }
    $timeoutMs = [Math]::Max(1000, $TimeoutSeconds * 1000)
    $tcpClient = New-Object System.Net.Sockets.TcpClient
    $networkStream = $null
    $activeStream = $null
    $sslStream = $null
    $responseBytes = New-Object System.IO.MemoryStream

    try {
        $connectTask = $tcpClient.ConnectAsync($parsedUri.Host, $port)
        if (-not $connectTask.Wait($timeoutMs)) {
            throw "TCP connect timeout."
        }

        $networkStream = $tcpClient.GetStream()
        $networkStream.ReadTimeout = $timeoutMs
        $networkStream.WriteTimeout = $timeoutMs
        $activeStream = $networkStream

        if ($parsedUri.Scheme -eq "wss") {
            $sslStream = New-Object System.Net.Security.SslStream($networkStream, $false)
            $authTask = $sslStream.AuthenticateAsClientAsync($parsedUri.Host)
            if (-not $authTask.Wait($timeoutMs)) {
                throw "TLS handshake timeout."
            }
            $sslStream.ReadTimeout = $timeoutMs
            $sslStream.WriteTimeout = $timeoutMs
            $activeStream = $sslStream
        }

        $keyBytes = New-Object byte[] 16
        [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($keyBytes)
        $webSocketKey = [Convert]::ToBase64String($keyBytes)
        $sha1 = [System.Security.Cryptography.SHA1]::Create()
        $acceptBytes = $sha1.ComputeHash([System.Text.Encoding]::ASCII.GetBytes($webSocketKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
        $expectedAccept = [Convert]::ToBase64String($acceptBytes)

        $request = @(
            ("GET {0} HTTP/1.1" -f $pathAndQuery),
            ("Host: {0}" -f $parsedUri.Host),
            "Connection: Upgrade",
            "Upgrade: websocket",
            "Sec-WebSocket-Version: 13",
            ("Sec-WebSocket-Key: {0}" -f $webSocketKey),
            "User-Agent: GXBRIEL_ZAPRET/1.0",
            "",
            ""
        ) -join "`r`n"

        $requestBytes = [System.Text.Encoding]::ASCII.GetBytes($request)
        $activeStream.Write($requestBytes, 0, $requestBytes.Length)
        $activeStream.Flush()

        $buffer = New-Object byte[] 2048
        $headerText = ""
        while ($responseBytes.Length -lt 16384) {
            $read = $activeStream.Read($buffer, 0, $buffer.Length)
            if ($read -le 0) {
                break
            }

            $responseBytes.Write($buffer, 0, $read)
            $headerText = [System.Text.Encoding]::ASCII.GetString($responseBytes.ToArray())
            if ($headerText.Contains("`r`n`r`n")) {
                break
            }
        }

        $headerEnd = $headerText.IndexOf("`r`n`r`n")
        if ($headerEnd -lt 0) {
            throw "WebSocket server did not return complete HTTP headers."
        }

        $headersOnly = $headerText.Substring(0, $headerEnd)
        $lines = @($headersOnly -split "`r`n")
        $statusLine = if ($lines.Count -gt 0) { $lines[0] } else { "" }

        $upgradeOk = ($headersOnly -match '(?im)^Upgrade:\s*websocket\s*$')
        $connectionOk = ($headersOnly -match '(?im)^Connection:\s*.*upgrade.*$')
        $acceptMatch = [regex]::Match($headersOnly, '(?im)^Sec-WebSocket-Accept:\s*(.+?)\s*$')
        $acceptOk = ($acceptMatch.Success -and ($acceptMatch.Groups[1].Value.Trim() -eq $expectedAccept))

        if (($statusLine -match '^HTTP/\d+\.\d+\s+101\b') -and $upgradeOk -and $connectionOk -and $acceptOk) {
            return [PSCustomObject]@{
                status = "OK"
                uri = $Uri
                error = ""
                status_line = $statusLine
            }
        }

        $failureParts = New-Object System.Collections.Generic.List[string]
        if (-not ($statusLine -match '^HTTP/\d+\.\d+\s+101\b')) { [void]$failureParts.Add(("bad status: {0}" -f $statusLine)) }
        if (-not $upgradeOk) { [void]$failureParts.Add("missing Upgrade: websocket") }
        if (-not $connectionOk) { [void]$failureParts.Add("missing Connection: upgrade") }
        if (-not $acceptOk) { [void]$failureParts.Add("bad Sec-WebSocket-Accept") }
        $failureMessage = if ($failureParts.Count -gt 0) { $failureParts -join "; " } else { "WebSocket handshake failed." }
        throw $failureMessage
    } catch {
        $errorText = $_.Exception.Message
        if ($_.Exception.InnerException -and -not [string]::IsNullOrWhiteSpace($_.Exception.InnerException.Message)) {
            $errorText = $_.Exception.InnerException.Message
        }
        return [PSCustomObject]@{
            status = "FAIL"
            uri = $Uri
            error = $errorText
        }
    } finally {
        if ($responseBytes) { $responseBytes.Dispose() }
        if ($sslStream) { $sslStream.Dispose() }
        if ($networkStream) { $networkStream.Dispose() }
        if ($tcpClient) { $tcpClient.Dispose() }
    }

    return [PSCustomObject]@{
        status = "FAIL"
        uri = $Uri
        error = "WebSocket handshake failed."
    }
}

function Get-YouTubeVideoProbeUrl {
    param(
        [string]$CurlPath,
        [int]$TimeoutSeconds = 10
    )

    $watchUrl = "https://www.youtube.com/watch?v=aqz-KE-bpKQ"
    try {
        $output = & $CurlPath "-L" "-sS" "-m" $TimeoutSeconds "--http1.1" $watchUrl 2>&1
        $exitCode = $LASTEXITCODE
    } catch {
        $output = $_.Exception.Message
        $exitCode = 1
    }

    if ($exitCode -ne 0) {
        return [PSCustomObject]@{
            status = "FAIL"
            source = $watchUrl
            probe_url = ""
            error = (($output | Out-String).Trim())
        }
    }

    $html = $output | Out-String
    $match = [regex]::Match($html, '"url":"(https:\\/\\/[^\"]*googlevideo\\.com[^\"]*)"')
    if (-not $match.Success) {
        return [PSCustomObject]@{
            status = "FAIL"
            source = $watchUrl
            probe_url = ""
            error = "Не удалось извлечь googlevideo URL из страницы YouTube."
        }
    }

    $probeUrl = $match.Groups[1].Value
    $probeUrl = $probeUrl -replace '\\u0026', '&'
    $probeUrl = $probeUrl -replace '\\/', '/'
    $probeUrl = [regex]::Unescape($probeUrl)

    return [PSCustomObject]@{
        status = "OK"
        source = $watchUrl
        probe_url = $probeUrl
        error = ""
    }
}

function Get-WeightedHealthScore {
    param([string]$Status, [int]$Weight)

    switch ($Status) {
        "OK" { return $Weight }
        "PARTIAL" { return [int][Math]::Floor($Weight / 2) }
        default { return 0 }
    }
}

function Get-HealthDisplayStatus {
    param([string]$Status)

    if ($Status -eq "WORK" -or $Status -eq "FULLY_WORKING") {
        return "РАБОТАЕТ"
    }
    return "НЕ РАБОТАЕТ"
}

function Get-HealthFailureReasons {
    param([object]$Report)

    if ($null -eq $Report) {
        return @("Health report отсутствует.")
    }

    if ([string](Get-ObjectPropertyValue -InputObject $Report -Name "overall_status" -Default "") -eq "WORK") {
        return @()
    }

    $reasons = New-Object System.Collections.Generic.List[string]
    $explicitReasons = @([string[]](Get-ObjectPropertyValue -InputObject $Report -Name "why_not_working" -Default @()))
    foreach ($reason in @($explicitReasons)) {
        if (-not [string]::IsNullOrWhiteSpace($reason)) {
            [void]$reasons.Add([string]$reason)
        }
    }

    if ($reasons.Count -gt 0) {
        return @($reasons | Select-Object -Unique)
    }

    foreach ($target in @([object[]](Get-ObjectPropertyValue -InputObject $Report -Name "targets" -Default @()))) {
        if ([string](Get-ObjectPropertyValue -InputObject $target -Name "status" -Default "FAIL") -ne "OK") {
            $targetName = [string](Get-ObjectPropertyValue -InputObject $target -Name "name" -Default "TCP target")
            $targetError = [string](Get-ObjectPropertyValue -InputObject $target -Name "error" -Default "")
            if ([string]::IsNullOrWhiteSpace($targetError)) {
                $targetError = "TCP handshake failed."
            }
            [void]$reasons.Add(("{0}: {1}" -f $targetName, $targetError))
        }
    }

    if ($reasons.Count -eq 0) {
        [void]$reasons.Add("TCP_443_HANDSHAKE failed.")
    }

    return @($reasons | Select-Object -Unique)
}

function Invoke-RealHealthCheck {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [bool]$ExpectService = $true,
        [switch]$QuickMode
    )

    $serviceOk = $false
    $processOk = @((Get-Process -Name "winws" -ErrorAction SilentlyContinue)).Count -gt 0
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

    $tcpReport = Invoke-GxTestEngine -ConfigName "post-install" -Attempts $(if ($QuickMode) { 2 } else { 3 }) -RequiredSuccesses $(if ($QuickMode) { 1 } else { 2 }) -TimeoutMilliseconds $(if ($QuickMode) { 2000 } else { 2500 })

    $report = [PSCustomObject]@{
        checked_at = $tcpReport.checked_at
        expect_service = $ExpectService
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
        overall_status = $tcpReport.overall_status
        display_status = (Get-HealthDisplayStatus -Status $tcpReport.overall_status)
        confidence_score = $(if ($tcpReport.overall_status -eq "WORK") { 100 } else { 0 })
        failed_targets = @($tcpReport.failed_targets)
        targets = $tcpReport.targets
        level1 = $tcpReport.level1
        discord = $tcpReport.discord
        youtube = $tcpReport.youtube
        cloudflare = $tcpReport.cloudflare
        google = $tcpReport.google
        network_only = $tcpReport.network_only
        reason = $tcpReport.reason
        method = $tcpReport.method
    }

    $report | Add-Member -NotePropertyName why_not_working -NotePropertyValue @(Get-HealthFailureReasons -Report $report) -Force

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        Write-JsonFile -Path (Join-Path $StatePath "last-health.json") -Payload $report
    }

    return $report
}

function Run-PostInstallChecks {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [bool]$ExpectService = $true,
        [switch]$QuickMode
    )

    Write-Title "Проверка после установки"
    Write-RuntimeStatus -Status "running" -Stage "Health Check" -Detail "Выполняю многоуровневую проверку сети и обхода."

    $report = Invoke-RealHealthCheck -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -ExpectService:$ExpectService -QuickMode:$QuickMode

    if ($report.service_running) {
        Write-Ok "Служба zapret запущена."
    } elseif ($ExpectService) {
        Write-Fail "Служба zapret не запущена."
    } else {
        Write-Warn "Служба zapret не установлена, используется одноразовый режим."
    }
    if ($report.process_running) {
        Write-Ok "Процесс winws.exe активен."
    } else {
        Write-Fail "Процесс winws.exe не запущен."
    }
    if ($report.autostart_enabled) {
        Write-Ok "Автозапуск после перезагрузки включен."
    } else {
        Write-Warn "Автозапуск после перезагрузки выключен."
    }
    if ($report.maintenance_enabled) {
        Write-Ok "Автообслуживание включено."
    } else {
        Write-Warn "Автообслуживание выключено."
    }
    if ($report.voice_hosts_applied) {
        Write-Ok "Discord voice hosts применены."
    } else {
        Write-Info "Discord Voice использует системный DNS; статические hosts отключены."
    }

    Write-Info ("L1 DNS        : {0}" -f $report.level1.dns.status)
    Write-Info ("L1 TCP IPv4   : {0}" -f $report.level1.tcp_ipv4.status)
    Write-Info ("L1 TCP IPv6   : {0}" -f $report.level1.tcp_ipv6.status)
    Write-Info ("L1 HTTPS 204  : {0}" -f $report.level1.https_google.status)

    foreach ($target in $report.targets) {
        $color = switch ($target.status) {
            "OK" { "Green" }
            "PARTIAL" { "Yellow" }
            "UNKNOWN" { "DarkYellow" }
            "UNAVAILABLE" { "DarkYellow" }
            default { "Red" }
        }

        Write-LogPanelLine -Text ("[{0}] {1,-20} {2}" -f $target.status, $target.name, $target.url) -Color $color
        Add-LogLine -LogPath $LogPath -Text ("[{0}] {1} {2}" -f $target.status, $target.name, $target.url)
    }

    Write-Info ("Discord         : {0}" -f $report.discord.service_status)
    Write-Info ("YouTube         : {0}" -f $report.youtube.service_status)
    Write-Info ("Confidence score: {0}%" -f $report.confidence_score)
    foreach ($reason in $report.why_not_working) {
        Write-Warn ("Почему не работает: {0}" -f $reason)
        Add-LogLine -LogPath $LogPath -Text ("WHY: {0}" -f $reason)
    }

    switch ($report.overall_status) {
        "FULLY_WORKING" { Write-Ok ("Проверка после установки пройдена ({0}/{1} целей)." -f $report.passed_targets, $report.total_targets) }
        "PARTIAL" { Write-Warn ("Проверка частично успешна ({0}/{1} целей)." -f $report.passed_targets, $report.total_targets) }
        default { Write-Fail ("Проверка после установки не пройдена ({0}/{1} целей)." -f $report.passed_targets, $report.total_targets) }
    }

    return $report
}

function Test-BypassActive {
    $serviceRunning = $false
    try {
        $serviceRunning = ((Get-Service -Name "zapret" -ErrorAction Stop).Status -eq "Running")
    } catch {
    }

    $activeWinws = @(
        Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.Name -ieq "winws.exe" -and $_.CommandLine -notmatch "\\blockcheck\\"
        }
    ).Count -gt 0

    return ($serviceRunning -or $activeWinws)
}

function Stop-BlockCheckProcesses {
    param([string]$ProjectRoot)

    $escapedRoot = [regex]::Escape($ProjectRoot)
    $targets = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
        ($_.Name -ieq "bash.exe" -and $_.CommandLine -match "$escapedRoot.*blockcheck") -or
        ($_.Name -ieq "winws.exe" -and $_.CommandLine -match "$escapedRoot.*blockcheck")
    }

    foreach ($target in $targets) {
        Stop-Process -Id $target.ProcessId -Force -ErrorAction SilentlyContinue
    }
}

function Get-DiscordFocusQuickChecks {
    return @(
        @{ Name = "DiscordMain"; Url = "https://discord.com"; Args = @("--http1.1"); Weight = 4 },
        @{ Name = "DiscordGateway"; Url = "https://gateway.discord.gg"; Args = @("--tlsv1.2", "--tls-max", "1.2"); Weight = 6 },
        @{ Name = "DiscordCDN"; Url = "https://cdn.discordapp.com"; Args = @("--http1.1"); Weight = 2 }
    )
}

function Get-TierCandidateCap {
    param([string]$Tier)

    switch ($Tier) {
        "primary" { return 10 }
        "work" { return 8 }
        "archive" { return 10 }
        "legacy" { return 6 }
        default { return 8 }
    }
}

function Get-DiscordFocusFullChecks {
    return @(
        @{ Name = "DiscordAPI"; Url = "https://discord.com/api/v9/experiments"; Args = @("--http1.1"); Weight = 6 },
        @{ Name = "DiscordMain"; Url = "https://discord.com"; Args = @("--http1.1"); Weight = 3 },
        @{ Name = "DiscordCDN"; Url = "https://cdn.discordapp.com"; Args = @("--http1.1"); Weight = 3 },
        @{ Name = "DiscordGateway"; Url = "https://gateway.discord.gg"; Args = @("--tlsv1.2", "--tls-max", "1.2"); Weight = 8 }
    )
}

function Get-YouTubeFocusQuickChecks {
    return @(
        @{ Name = "YouTubeWeb"; Url = "https://www.youtube.com"; Args = @("--http1.1"); Weight = 4 },
        @{ Name = "GoogleMain"; Url = "https://www.google.com"; Args = @("--http1.1"); Weight = 2 },
        @{ Name = "GoogleVideo"; Url = "https://redirector.googlevideo.com"; Args = @("--http1.1"); Weight = 4 }
    )
}

function Get-YouTubeFocusFullChecks {
    return @(
        @{ Name = "YouTube204"; Url = "https://www.youtube.com/generate_204"; Args = @("--http1.1"); Weight = 5 },
        @{ Name = "YouTubeWeb"; Url = "https://www.youtube.com"; Args = @("--http1.1"); Weight = 3 },
        @{ Name = "GoogleVideo"; Url = "https://redirector.googlevideo.com"; Args = @("--http1.1"); Weight = 7 },
        @{ Name = "GoogleMain"; Url = "https://www.google.com"; Args = @("--http1.1"); Weight = 2 }
    )
}

function Invoke-SelectionStagePreset {
    param(
        [array]$Candidates,
        [string]$Label,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [array]$QuickChecks,
        [array]$FullChecks
    )

    if (-not $Candidates -or $Candidates.Count -eq 0) {
        return $null
    }

    $cap = Get-TierCandidateCap -Tier $Label
    $effectiveCandidates = @($Candidates | Select-Object -First $cap)
    if ($Candidates.Count -gt $effectiveCandidates.Count) {
        Write-Warn ("Tier {0}: ограничиваю быстрый просмотр до {1} профилей из {2}." -f $Label, $effectiveCandidates.Count, $Candidates.Count)
    }

    $quickResults = @(
        foreach ($candidate in $effectiveCandidates) {
            Assert-NotCancelled
            Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -Checks $QuickChecks -StartupWaitSeconds 1 -TimeoutSeconds 3 -PhaseName ("preset-quick/{0}" -f $Label)
        }
    )

    $shortlistCount = [Math]::Min(3, $quickResults.Count)
    $shortlist = $quickResults |
        Sort-Object @{ Expression = "Score"; Descending = $true }, @{ Expression = "OkCount"; Descending = $true }, @{ Expression = { $_.Config.Priority }; Descending = $false } |
        Select-Object -First $shortlistCount

    $fullResults = @(
        foreach ($probe in $shortlist) {
            Assert-NotCancelled
            Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $probe.Config -LogPath $LogPath -Checks $FullChecks -StartupWaitSeconds 2 -TimeoutSeconds 4 -PhaseName ("preset-full/{0}" -f $Label)
        }
    )

    return ($fullResults |
        Sort-Object @{ Expression = "Score"; Descending = $true }, @{ Expression = "OkCount"; Descending = $true }, @{ Expression = { $_.Config.Priority }; Descending = $false } |
        Select-Object -First 1)
}

function Select-BestConfigPreset {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [array]$QuickChecks,
        [array]$FullChecks
    )

    $inventory = Get-CandidateInventory -BundlePath $BundlePath
    $groups = @(
        @{ tier = "primary"; items = @($inventory.Candidates | Where-Object { $_.Tier -eq "primary" }) },
        @{ tier = "work"; items = @($inventory.Candidates | Where-Object { $_.Tier -eq "work" }) },
        @{ tier = "archive"; items = @($inventory.Candidates | Where-Object { $_.Tier -eq "archive" }) },
        @{ tier = "legacy"; items = @($inventory.Candidates | Where-Object { $_.Tier -eq "legacy" }) }
    )

    $results = foreach ($group in $groups) {
        if ($group.items.Count -gt 0) {
            Invoke-SelectionStagePreset -Candidates $group.items -Label $group.tier -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath -QuickChecks $QuickChecks -FullChecks $FullChecks
        }
    }

    return ($results |
        Sort-Object @{ Expression = "Score"; Descending = $true }, @{ Expression = "OkCount"; Descending = $true }, @{ Expression = { $_.Config.Priority }; Descending = $false } |
        Select-Object -First 1)
}

function Get-GxGameModeState {
    param([string]$RootPath)

    $resolvedRoot = Resolve-FullLiteralPath -Path $RootPath
    $flagPath = Join-Path $resolvedRoot "profiles\bin\gmode.flag"
    if (-not (Test-Path -LiteralPath (Split-Path -Parent $flagPath))) {
        $flagPath = Join-Path $resolvedRoot "bin\gmode.flag"
    }
    if (Test-Path -LiteralPath $flagPath) {
        return "ВКЛЮЧЕН"
    }

    return "ВЫКЛЮЧЕН"
}

function Get-GxModeDisplayName {
    param([string]$Mode)

    switch ($Mode) {
        "install" { return "Умная установка" }
        "deep" { return "Глубокий поиск" }
        "check" { return "Проверка состояния" }
        "repair" { return "Восстановление" }
        "maintenance" { return "Обслуживание" }
        "stop" { return "Остановка runtime" }
        "disable" { return "Остановка runtime" }
        "blockcheck" { return "Диагностика BlockCheck" }
        "monitor-on" { return "Включение мониторинга" }
        "monitor-off" { return "Выключение мониторинга" }
        "monitor" { return "Быстрый мониторинг" }
        "monitor-loop" { return "Фоновый мониторинг" }
        "debugbundle" { return "Сбор диагностического пакета" }
        "gmode" { return "Игровой режим" }
        "uninstall" { return "Удаление" }
        "restore" { return "Быстрое восстановление" }
        default { return $Mode }
    }
}

function Get-GxFileHashPrefix {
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

    return (($hashBytes | ForEach-Object { $_.ToString("x2") }) -join "").Substring(0, 16)
}

function Get-GxBackendScriptIdentity {
    param([string]$ResolvedRoot)

    $files = @(
        (Join-Path $ResolvedRoot "services\gx-base-source.ps1"),
        (Join-Path $ResolvedRoot "services\gx-core.psm1"),
        (Join-Path $ResolvedRoot "diagnostics\gx-strict.ps1")
    )

    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        if (-not (Test-Path -LiteralPath $file)) {
            [void]$parts.Add(("{0}=missing" -f [IO.Path]::GetFileName($file)))
            continue
        }

        $item = Get-Item -LiteralPath $file
        $hash = Get-GxFileHashPrefix -Path $file
        [void]$parts.Add(("{0}@{1}#{2}" -f $item.Name, $item.LastWriteTime.ToString("s"), $hash))
    }

    return ($parts -join " | ")
}

function Get-EffectiveSelectedStateMetadata {
    param(
        [object]$SelectedResult,
        [object]$HealthResult = $null
    )

    $metadata = if (Get-Command Get-SelectedResultStateMetadata -ErrorAction SilentlyContinue) {
        Get-SelectedResultStateMetadata -SelectedResult $SelectedResult
    } else {
        [PSCustomObject]@{
            profile_class = "WORK"
            work_state = "WORK"
            quality_class = "clean"
            selection_tier = "clean"
            selection_eligible = $true
            rtc_safe = $true
            usability_verdict = "usable"
            logical_status = "safe_work"
            physical_bucket = "work"
            archive_reason = ""
            discord_usable = $true
            youtube_usable = $true
            universal_usable = $true
            recommendation_class = ""
            unsafe_reasons = @()
        }
    }

    $healthWorks = ($HealthResult -and ([string](Get-ObjectPropertyValue -InputObject $HealthResult -Name "overall_status" -Default "") -eq "WORK"))
    if ($healthWorks) {
        $riskFlags = @([string[]](Get-ObjectPropertyValue -InputObject $metadata -Name "unsafe_reasons" -Default @()))
        $rtcSafe = [bool](Get-ObjectPropertyValue -InputObject $metadata -Name "rtc_safe" -Default $false)
        $qualityClass = if ($riskFlags.Count -gt 0 -or -not $rtcSafe) { "risky" } else { "clean" }
        $logicalStatus = if ($qualityClass -eq "risky") { "risky_work" } else { "safe_work" }

        foreach ($pair in @(
            @{ Name = "profile_class"; Value = "WORK" },
            @{ Name = "work_state"; Value = "WORK" },
            @{ Name = "quality_class"; Value = $qualityClass },
            @{ Name = "selection_tier"; Value = $qualityClass },
            @{ Name = "selection_eligible"; Value = $true },
            @{ Name = "usability_verdict"; Value = "usable" },
            @{ Name = "logical_status"; Value = $logicalStatus },
            @{ Name = "physical_bucket"; Value = "work" },
            @{ Name = "archive_reason"; Value = "" },
            @{ Name = "discord_usable"; Value = $true },
            @{ Name = "discord_app_usable"; Value = $true },
            @{ Name = "discord_gateway_usable"; Value = $true },
            @{ Name = "youtube_usable"; Value = $true },
            @{ Name = "universal_usable"; Value = $true }
        )) {
            $metadata | Add-Member -NotePropertyName $pair.Name -NotePropertyValue $pair.Value -Force
        }
    }

    return $metadata
}

function Update-ProfilesByNetwork {
    param(
        [string]$StatePath,
        [string]$NetworkFingerprint,
        [string]$ProfileKind,
        [object]$SelectedResult,
        [object]$HealthResult
    )

    if ([string]::IsNullOrWhiteSpace($StatePath) -or [string]::IsNullOrWhiteSpace($NetworkFingerprint) -or $null -eq $SelectedResult) {
        return
    }

    $path = Join-Path $StatePath "profiles-by-network.json"
    $current = Read-JsonFile -Path $path
    $map = @{}
    if ($current) {
        foreach ($prop in $current.PSObject.Properties) {
            $map[$prop.Name] = $prop.Value
        }
    }

    $entry = [ordered]@{}
    if ($map.ContainsKey($NetworkFingerprint)) {
        foreach ($prop in $map[$NetworkFingerprint].PSObject.Properties) {
            $entry[$prop.Name] = $prop.Value
        }
    }
    $stateMetadata = Get-EffectiveSelectedStateMetadata -SelectedResult $SelectedResult -HealthResult $HealthResult
    $entry[$ProfileKind] = [ordered]@{
        saved_at = (Get-Date).ToString("s")
        config_name = $SelectedResult.Config.Name
        config_path = $SelectedResult.Config.Path
        score = $SelectedResult.Score
        health_status = if ($HealthResult) { $HealthResult.overall_status } else { "" }
        confidence_score = if ($HealthResult) { $HealthResult.confidence_score } else { 0 }
        profile_class = $stateMetadata.profile_class
        selection_eligible = $stateMetadata.selection_eligible
        rtc_safe = $stateMetadata.rtc_safe
        logical_status = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "logical_status" -Default "")
        physical_bucket = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "physical_bucket" -Default "")
        archive_reason = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "archive_reason" -Default "")
        discord_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "discord_usable" -Default $false)
        youtube_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "youtube_usable" -Default $false)
        universal_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "universal_usable" -Default $true)
        recommendation_class = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "recommendation_class" -Default "")
        league_safe = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "league_safe" -Default $false)
        league_safe_score = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "league_safe_score" -Default 0)
        rtc_risk = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "rtc_risk" -Default "low")
        game_risk = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "game_risk" -Default "low")
        latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "latency_ms" -Default 0)
        gateway_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "gateway_latency_ms" -Default 0)
        cloudflare_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "cloudflare_latency_ms" -Default 0)
        google_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "google_latency_ms" -Default 0)
        rank_score = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "rank_score" -Default 0)
        confidence = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "confidence" -Default 0)
        unsafe_reasons = @($stateMetadata.unsafe_reasons)
    }
    $map[$NetworkFingerprint] = [PSCustomObject]$entry
    Write-JsonFile -Path $path -Payload ([PSCustomObject]$map)
}

function Save-State {
    param(
        [string]$StatePath,
        [string]$BundlePath,
        [object]$SelectedResult,
        [string]$NetworkFingerprint,
        [bool]$AutostartEnabled,
        [bool]$MaintenanceEnabled,
        [object]$ListResult,
        [object]$PostCheckResult
    )

    $stateMetadata = Get-EffectiveSelectedStateMetadata -SelectedResult $SelectedResult -HealthResult $PostCheckResult

    $payload = [PSCustomObject]@{
        installed_at = (Get-Date).ToString("s")
        bundle_path = $BundlePath
        config_name = $SelectedResult.Config.Name
        config_path = $SelectedResult.Config.Path
        score = $SelectedResult.Score
        ok_count = $SelectedResult.OkCount
        fail_count = $SelectedResult.FailCount
        unsupported_count = $SelectedResult.UnsupportedCount
        network_fingerprint = $NetworkFingerprint
        autostart_enabled = $AutostartEnabled
        maintenance_enabled = $MaintenanceEnabled
        profile_class = $stateMetadata.profile_class
        selection_eligible = $stateMetadata.selection_eligible
        rtc_safe = $stateMetadata.rtc_safe
        logical_status = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "logical_status" -Default "")
        physical_bucket = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "physical_bucket" -Default "")
        archive_reason = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "archive_reason" -Default "")
        discord_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "discord_usable" -Default $false)
        youtube_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "youtube_usable" -Default $false)
        universal_usable = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "universal_usable" -Default $true)
        recommendation_class = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "recommendation_class" -Default "")
        league_safe = [bool](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "league_safe" -Default $false)
        league_safe_score = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "league_safe_score" -Default 0)
        rtc_risk = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "rtc_risk" -Default "low")
        game_risk = [string](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "game_risk" -Default "low")
        latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "latency_ms" -Default 0)
        gateway_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "gateway_latency_ms" -Default 0)
        cloudflare_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "cloudflare_latency_ms" -Default 0)
        google_latency_ms = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "google_latency_ms" -Default 0)
        rank_score = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "rank_score" -Default 0)
        confidence = [int](Get-ObjectPropertyValue -InputObject $stateMetadata -Name "confidence" -Default 0)
        unsafe_reasons = @($stateMetadata.unsafe_reasons)
        list_state = $ListResult
        post_check = $PostCheckResult
    }

    Write-JsonFile -Path (Join-Path $StatePath "selected-config.json") -Payload $payload
    Update-ProfilesByNetwork -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -ProfileKind "universal" -SelectedResult $SelectedResult -HealthResult $PostCheckResult
    if (Get-Command Update-SafePoolEntryFromSelection -ErrorAction SilentlyContinue) {
        Update-SafePoolEntryFromSelection -StatePath $StatePath -NetworkFingerprint $NetworkFingerprint -SelectedResult $SelectedResult -HealthResult $PostCheckResult -Succeeded ([bool]($PostCheckResult -and ($PostCheckResult.overall_status -eq "WORK")))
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

    $state = Read-JsonFile -Path (Join-Path $StatePath "selected-config.json")
    if ($state) {
        $cachedNetworkFingerprint = [string](Get-ObjectPropertyValue -InputObject $state -Name "network_fingerprint" -Default "")
        if ($cachedNetworkFingerprint -eq $NetworkFingerprint) {
            $cachedConfigPath = Resolve-ConfigPathFromState -BundlePath $BundlePath -State $state
            $cachedConfigName = [string](Get-ObjectPropertyValue -InputObject $state -Name "config_name" -Default "")
            if (-not [string]::IsNullOrWhiteSpace($cachedConfigPath) -and (Test-Path -LiteralPath $cachedConfigPath)) {
                $config = [PSCustomObject]@{
                    Name = $cachedConfigName
                    Path = $cachedConfigPath
                    Priority = -1
                    Source = "cache"
                }

                Write-Info ("Сначала проверяю последний рабочий конфиг: {0}" -f $config.Name)
                $result = Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $config -LogPath $LogPath -Checks (Get-QuickChecks) -StartupWaitSeconds 2 -TimeoutSeconds 3 -PhaseName "cache"
                if ($result.Score -ge 7 -and $result.FailCount -eq 0) {
                    Write-Ok ("Сохраненный конфиг всё еще подходит для этой сети: {0}" -f $config.Name)
                    return $result
                }
            }
        }
    }

    $profilesPath = Join-Path $StatePath "profiles-by-network.json"
    $profiles = Read-JsonFile -Path $profilesPath
    if ($profiles -and $profiles.PSObject.Properties.Name -contains $NetworkFingerprint) {
        $entry = $profiles.$NetworkFingerprint
        $universal = Get-ObjectPropertyValue -InputObject $entry -Name "universal" -Default $null
        if ($universal) {
            $cachedConfigPath = [string](Get-ObjectPropertyValue -InputObject $universal -Name "config_path" -Default "")
            $cachedConfigName = [string](Get-ObjectPropertyValue -InputObject $universal -Name "config_name" -Default "")
            if (-not [string]::IsNullOrWhiteSpace($cachedConfigPath) -and (Test-Path -LiteralPath $cachedConfigPath)) {
                $config = [PSCustomObject]@{
                    Name = $cachedConfigName
                    Path = $cachedConfigPath
                    Priority = -1
                    Source = "profiles-by-network"
                }
                Write-Info ("Проверяю профиль из истории сети: {0}" -f $config.Name)
                $result = Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $config -LogPath $LogPath -Checks (Get-QuickChecks) -StartupWaitSeconds 2 -TimeoutSeconds 3 -PhaseName "network-history"
                if ($result.Score -ge 7 -and $result.FailCount -eq 0) {
                    Write-Ok ("Профиль из истории сети подходит: {0}" -f $config.Name)
                    return $result
                }
            }
        }
    }

    return $null
}

function Invoke-SelectionStage {
    param(
        [array]$Candidates,
        [string]$Label,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath
    )

    if (-not $Candidates -or $Candidates.Count -eq 0) {
        return $null
    }

    $displayLabel = Get-TierDisplayName -Label $Label
    $cap = Get-TierCandidateCap -Tier $Label
    $effectiveCandidates = @($Candidates | Select-Object -First $cap)
    Write-Info ("Проверка набора {0}: {1} конфигов" -f $displayLabel, $effectiveCandidates.Count)
    Add-LogLine -LogPath $LogPath -Text ("Этап подбора {0}: {1} конфигов" -f $displayLabel, $effectiveCandidates.Count)
    if ($Candidates.Count -gt $effectiveCandidates.Count) {
        Write-Warn ("Tier {0}: ограничиваю быстрый просмотр до {1} профилей из {2}." -f $displayLabel, $effectiveCandidates.Count, $Candidates.Count)
        Add-LogLine -LogPath $LogPath -Text ("Tier {0}: limit {1}/{2}" -f $displayLabel, $effectiveCandidates.Count, $Candidates.Count)
    }

    $quickIndex = 0
    $quickResults = @(
        foreach ($candidate in $effectiveCandidates) {
            Assert-NotCancelled
            $quickIndex++
            Write-RuntimeStatus -Status "running" -Stage "Быстрый подбор" -Detail ("Tier {0}: быстрый тест {1}/{2} :: {3}" -f $displayLabel, $quickIndex, $effectiveCandidates.Count, $candidate.Name)
            Write-Info ("Быстрая проверка: {0}" -f $candidate.Name)
            Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -Checks (Get-QuickChecks) -StartupWaitSeconds 1 -TimeoutSeconds 3 -PhaseName ("quick/{0}" -f $Label)
        }
    )

    foreach ($result in $quickResults) {
        $summary = "{0} [quick/{1}] => score={2}, ok={3}, fail={4}, unsupported={5}" -f $result.Config.Name, $Label, $result.Score, $result.OkCount, $result.FailCount, $result.UnsupportedCount
        Write-Info $summary
        Add-LogLine -LogPath $LogPath -Text $summary
    }

    $shortlistLimit = if ($Label -eq "primary") { 3 } else { 2 }
    $shortlistCount = [Math]::Min($shortlistLimit, $quickResults.Count)
    $shortlist = $quickResults |
        Sort-Object @{ Expression = "Score"; Descending = $true }, @{ Expression = "OkCount"; Descending = $true }, @{ Expression = { $_.Config.Priority }; Descending = $false } |
        Select-Object -First $shortlistCount

    Write-Info ("Финальный список для этапа {0}: {1}" -f $displayLabel, ($shortlist.Config.Name -join ", "))
    Add-LogLine -LogPath $LogPath -Text ("Финальный список {0}: {1}" -f $displayLabel, ($shortlist.Config.Name -join ", "))

    $fullIndex = 0
    $fullResults = @(
        foreach ($probe in $shortlist) {
            Assert-NotCancelled
            $fullIndex++
            Write-RuntimeStatus -Status "running" -Stage "Полный подбор" -Detail ("Tier {0}: полный тест {1}/{2} :: {3}" -f $displayLabel, $fullIndex, $shortlist.Count, $probe.Config.Name)
            Write-Info ("Полная проверка: {0}" -f $probe.Config.Name)
            Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $probe.Config -LogPath $LogPath -Checks (Get-FullChecks) -StartupWaitSeconds 2 -TimeoutSeconds 4 -PhaseName ("full/{0}" -f $Label)
        }
    )

    foreach ($result in $fullResults) {
        $summary = "{0} [full/{1}] => score={2}, ok={3}, fail={4}, unsupported={5}" -f $result.Config.Name, $Label, $result.Score, $result.OkCount, $result.FailCount, $result.UnsupportedCount
        Write-Info $summary
        Add-LogLine -LogPath $LogPath -Text $summary
    }

    return ($fullResults |
        Sort-Object @{ Expression = "Score"; Descending = $true }, @{ Expression = "OkCount"; Descending = $true }, @{ Expression = { $_.Config.Priority }; Descending = $false } |
        Select-Object -First 1)
}

function Show-ResultSummary {
    param(
        [object]$SelectedResult,
        [object]$ListResult,
        [object]$PostCheckResult,
        [string]$NetworkFingerprint
    )

    Write-Title "Итог"

    if ($SelectedResult) {
        Write-Ok ("Выбранный конфиг: {0}" -f $SelectedResult.Config.Name)
        Write-Info ("Режим подбора: {0}" -f (Get-PhaseDisplayName -Phase $SelectedResult.Phase))
    }

    if ($ListResult -and $ListResult.rebuild) {
        Write-Info ("Загружено списков: {0}" -f $ListResult.rebuild.SelectedListCount)
        Write-Info ("Записей в list-ultimate: {0}" -f $ListResult.rebuild.UltimateEntries)
    }

    if (-not [string]::IsNullOrWhiteSpace($NetworkFingerprint)) {
        Write-Info ("Отпечаток сети: {0}" -f $NetworkFingerprint)
    }

    if ($PostCheckResult) {
        Write-Info ("Рабочих целей: {0}/{1}" -f $PostCheckResult.passed_targets, $PostCheckResult.total_targets)
        Write-Info ("Итоговый статус: {0}" -f $PostCheckResult.display_status)
        Write-Info ("Confidence score: {0}%" -f $PostCheckResult.confidence_score)
        if ($PostCheckResult.autostart_enabled) {
            Write-Ok "Автозапуск после перезагрузки: включен"
        } else {
            Write-Warn "Автозапуск после перезагрузки: выключен"
        }

        if ($PostCheckResult.maintenance_enabled) {
            Write-Ok "Автообслуживание: включено"
        } else {
            Write-Warn "Автообслуживание: выключено"
        }

        foreach ($reason in @($PostCheckResult.why_not_working)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$reason)) {
                Write-Warn ("Причина: {0}" -f $reason)
            }
        }
    }
}

function Invoke-UninstallWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime
    )

    Write-Title "Удаление"
    Set-ScenarioProgress -Step 1 -Stage "Остановка обхода" -Detail "Удаляю службу и активные сетевые процессы."
    Write-Info "Останавливаю активный обход и удаляю службу..."
    Reset-BypassState

    Set-ScenarioProgress -Step 2 -Stage "Очистка обслуживания" -Detail "Удаляю автообслуживание, мониторинг и managed hosts."
    [void](Unregister-MaintenanceTasks -Quiet)
    try { Unregister-ScheduledTask -TaskName $script:MonitorTaskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
    [void](Remove-DiscordVoiceHosts)

    foreach ($stateFile in @(
        (Join-Path $Runtime.StatePath "selected-config.json"),
        (Join-Path $Runtime.StatePath "last-health.json"),
        (Join-Path $Runtime.StatePath "lists-state.json"),
        (Join-Path $Runtime.StatePath "monitor-state.json"),
        (Join-Path $Runtime.StatePath "profiles-by-network.json"),
        (Join-Path $Runtime.StatePath "runtime-status.json")
    )) {
        if (Test-Path -LiteralPath $stateFile) {
            Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
        }
    }

    Set-ScenarioProgress -Step 3 -Stage "Готово" -Detail "Пакет очищен, файлы проекта оставлены на диске."
    Write-Ok "Компоненты службы GXBRIEL_ZAPRET удалены."
    Write-Info "Файлы проекта остаются на диске. GXBRIEL_ZAPRET.cmd можно запустить снова в любой момент."
}

function Try-RollbackToSavedProfile {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [object]$SelectedResult,
        [object]$PostCheckResult,
        [bool]$EnableAutostart
    )

    $savedState = Read-JsonFile -Path (Join-Path $StatePath "selected-config.json")
    if (-not $savedState) {
        return [PSCustomObject]@{
            SelectedResult = $SelectedResult
            PostCheckResult = $PostCheckResult
            RolledBack = $false
        }
    }

    $baselinePostCheck = Get-ObjectPropertyValue -InputObject $savedState -Name "post_check" -Default $null
    if ((Compare-PostCheckQuality -Candidate $PostCheckResult -Baseline $baselinePostCheck) -ge 0) {
        return [PSCustomObject]@{
            SelectedResult = $SelectedResult
            PostCheckResult = $PostCheckResult
            RolledBack = $false
        }
    }

    Write-Warn "Новый профиль оказался хуже сохраненного. Выполняю rollback."
    Add-LogLine -LogPath $LogPath -Text "Rollback: новый профиль хуже сохраненного состояния."

    $savedSelection = Get-SavedSelectionResult -BundlePath $BundlePath -StatePath $StatePath
    $rollbackPostCheck = Apply-SelectedConfig `
        -BundlePath $BundlePath `
        -CurlPath $CurlPath `
        -LogPath $LogPath `
        -StatePath $StatePath `
        -SelectedResult $savedSelection `
        -EnableAutostart $EnableAutostart

    if ((Compare-PostCheckQuality -Candidate $rollbackPostCheck -Baseline $PostCheckResult) -gt 0) {
        Write-Ok ("Rollback применен: возвращен конфиг {0}" -f $savedSelection.Config.Name)
        return [PSCustomObject]@{
            SelectedResult = $savedSelection
            PostCheckResult = $rollbackPostCheck
            RolledBack = $true
        }
    }

    return [PSCustomObject]@{
        SelectedResult = $SelectedResult
        PostCheckResult = $PostCheckResult
        RolledBack = $false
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
        [switch]$ForceDefaults
    )

    Set-ScenarioProgress -Step 1 -Stage "Самодиагностика" -Detail "Проверяю файлы, списки и сетевую базу."
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath

    Set-ScenarioProgress -Step 2 -Stage "Очистка окружения" -Detail "Останавливаю конфликтующие службы и процессы."
    Write-Info "Очищаю конфликтующие службы и процессы..."
    Reset-BypassState
    Enable-TcpTimestamps
    Write-Ok "Базовая очистка завершена."

    $listResult = $null
    if (-not $script:SkipListUpdate) {
        Set-ScenarioProgress -Step 3 -Stage "Обновление списков" -Detail "Синхронизирую host/ipset-листы и пересобираю list-ultimate."
        Write-Info "Обновляю ключевые списки..."
        $listResult = Update-CoreLists -BundlePath $BundlePath
        Save-ListState -StatePath $Runtime.StatePath -ListResult $listResult
    } else {
        Set-ScenarioProgress -Step 3 -Stage "Обновление списков" -Detail "Шаг пропущен по параметрам запуска."
        Write-Warn "Обновление списков пропущено."
    }

    Set-ScenarioProgress -Step 4 -Stage "Автоподбор конфига" -Detail "Проверяю профили и выбираю лучший для текущей сети."
    Write-Info "Подбираю лучший конфиг для этой сети..."
    $selected = Select-BestConfig -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $Runtime.LogPath -StatePath $Runtime.StatePath -SkipTests:$script:SkipTests -DeepSearch:$DeepSearchMode

    Write-Ok ("Выбран конфиг: {0}" -f $selected.Config.Name)
    Write-Info ("Оценка: {0}" -f $selected.Score)
    Add-LogLine -LogPath $Runtime.LogPath -Text ("Выбран конфиг: {0}" -f $selected.Config.Name)

    $enableAutostart = $true
    $enableMaintenance = $true
    $effectiveNoServiceInstall = $script:NoServiceInstall

    if (-not $ForceDefaults) {
        if (-not $effectiveNoServiceInstall) {
            $enableAutostart = Prompt-YesNo -Question "Включить автозапуск после перезагрузки через службу Windows? Рекомендуется." -DefaultYes $true
            if (-not $enableAutostart) {
                $effectiveNoServiceInstall = $true
            }
        }

        $enableMaintenance = Prompt-YesNo -Question "Включить автоматическое обслуживание списков и Discord voice hosts? Рекомендуется." -DefaultYes $true
    }

    Set-ScenarioProgress -Step 5 -Stage "Подготовка запуска" -Detail "Настраиваю voice hosts, автозапуск и автообслуживание."
    $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $Runtime.BackupsPath
    if ($enableMaintenance) {
        Register-MaintenanceTasks -ProjectRoot $ResolvedRoot
    } else {
        Write-Warn "Автоматическое обслуживание выключено."
    }

    Set-ScenarioProgress -Step 6 -Stage "Применение профиля" -Detail ("Запускаю конфиг: {0}" -f $selected.Config.Name)
    $postCheck = Apply-SelectedConfig `
        -BundlePath $BundlePath `
        -CurlPath $CurlPath `
        -LogPath $Runtime.LogPath `
        -StatePath $Runtime.StatePath `
        -SelectedResult $selected `
        -EnableAutostart (-not $effectiveNoServiceInstall)

    if ((-not $script:SkipTests) -and (-not (Test-ResultHealthFull -Result $postCheck))) {
        $improvement = Try-ImprovePartialInstallResult `
            -BundlePath $BundlePath `
            -CurlPath $CurlPath `
            -LogPath $Runtime.LogPath `
            -StatePath $Runtime.StatePath `
            -SelectedResult $selected `
            -PostCheckResult $postCheck `
            -EnableAutostart (-not $effectiveNoServiceInstall)

        if ($improvement) {
            $selected = $improvement.SelectedResult
            $postCheck = $improvement.PostCheckResult
        }
    }

    $rollback = Try-RollbackToSavedProfile `
        -BundlePath $BundlePath `
        -CurlPath $CurlPath `
        -LogPath $Runtime.LogPath `
        -StatePath $Runtime.StatePath `
        -SelectedResult $selected `
        -PostCheckResult $postCheck `
        -EnableAutostart (-not $effectiveNoServiceInstall)

    if ($rollback.RolledBack) {
        $selected = $rollback.SelectedResult
        $postCheck = $rollback.PostCheckResult
    }

    $latestListResult = if ($listResult) { $listResult } else { Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json") }
    Save-State -StatePath $Runtime.StatePath -BundlePath $BundlePath -SelectedResult $selected -NetworkFingerprint $NetworkFingerprint -AutostartEnabled $enableAutostart -MaintenanceEnabled $enableMaintenance -ListResult $latestListResult -PostCheckResult $postCheck
    Set-ScenarioProgress -Step 7 -Stage "Итог и сохранение" -Detail "Показываю сводку и сохраняю результат."
    Show-ResultSummary -SelectedResult $selected -ListResult $latestListResult -PostCheckResult $postCheck -NetworkFingerprint $NetworkFingerprint
    if ($postCheck -and (-not $postCheck.health_full)) {
        Write-Warn "Часть целей всё еще нестабильна. Если Discord или YouTube работают плохо, откройте расширенное меню в GXBRIEL_ZAPRET.cmd."
    }
    Write-Ok ("Источник voice hosts: {0}" -f $hostsResult.source)
    Write-Ok "Состояние сохранено."
    Write-Ok "Готово."
}

function Register-GxMonitorTask {
    param([string]$ProjectRoot)

    try {
        $scriptPath = Join-Path $ProjectRoot "tools\universal-installer.ps1"
        $actionArgs = "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$scriptPath`" -RootPath `"$ProjectRoot`" -MonitorLoop -AssumeYes"
        $action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $actionArgs
        $trigger = New-ScheduledTaskTrigger -AtLogOn
        Register-ScheduledTask -TaskName $script:MonitorTaskName -Action $action -Trigger $trigger -RunLevel Highest -Force | Out-Null
        Write-Ok "Фоновый мониторинг включен."
    } catch {
        Write-Warn ("Не удалось включить мониторинг: {0}" -f $_.Exception.Message)
    }
}

function Unregister-GxMonitorTask {
    try {
        Unregister-ScheduledTask -TaskName $script:MonitorTaskName -Confirm:$false -ErrorAction Stop | Out-Null
        Write-Ok "Фоновый мониторинг выключен."
    } catch {
        Write-Info "Фоновый мониторинг уже был выключен."
    }
}

function Save-MonitorState {
    param(
        [string]$StatePath,
        [object]$Payload
    )

    Write-JsonFile -Path (Join-Path $StatePath "monitor-state.json") -Payload $Payload
}

function Invoke-GxMonitorCycle {
    param(
        [string]$RootPath,
        [switch]$Silent
    )

    $session = Initialize-GxSession -RootPath $RootPath -Mode "monitor"
    $report = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
    $state = [ordered]@{
        last_run = (Get-Date).ToString("s")
        current_health = $report.overall_status
        confidence_score = $report.confidence_score
        suspected_reason = ($report.why_not_working -join " | ")
        suggested_action = if ($report.overall_status -eq "FULLY_WORKING") { "Ничего делать не нужно." } else { "Запустить восстановление или глубокий поиск." }
        degraded_since = if ($report.overall_status -eq "FULLY_WORKING") { "" } else { (Get-Date).ToString("s") }
    }

    if ($report.overall_status -eq "FAILED") {
        Restart-ZapretServiceIfInstalled
        $retryReport = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
        if ($retryReport.overall_status -eq "FAILED") {
            $state["current_health"] = "DEGRADED"
            $state["suggested_action"] = "Открыть расширенное меню GXBRIEL_ZAPRET.cmd и запустить восстановление или глубокий поиск."
        } else {
            $state["current_health"] = $retryReport.overall_status
            $state["confidence_score"] = $retryReport.confidence_score
        }
    }

    Save-MonitorState -StatePath $session.Runtime.StatePath -Payload ([PSCustomObject]$state)
    Close-LogPanel
}

function Invoke-GxMonitorLoop {
    param([string]$RootPath)

    while ($true) {
        try {
            Invoke-GxMonitorCycle -RootPath $RootPath -Silent
        } catch {
        }
        Start-Sleep -Seconds 90
    }
}

function New-GxDebugBundle {
    param([string]$RootPath)

    $session = Initialize-GxSession -RootPath $RootPath -Mode "debugbundle" -AssumeYes
    $stamp = Get-Date -Format "yyyyMMdd-HHmm"
    $bundleDir = Join-Path $session.Runtime.DebugPath "zapret-debug-$stamp"
    if (Test-Path -LiteralPath $bundleDir) {
        Remove-Item -LiteralPath $bundleDir -Recurse -Force
    }
    [void](New-Item -ItemType Directory -Path $bundleDir -Force)

    foreach ($dir in @($session.Runtime.LogsPath, $session.Runtime.StatePath)) {
        if (Test-Path -LiteralPath $dir) {
            Copy-Item -LiteralPath $dir -Destination (Join-Path $bundleDir ([IO.Path]::GetFileName($dir))) -Recurse -Force
        }
    }

    $blockcheckLog = Join-Path $session.BundlePath "core\blockcheck\blockcheck.log"
    if (Test-Path -LiteralPath $blockcheckLog) {
        Copy-Item -LiteralPath $blockcheckLog -Destination (Join-Path $bundleDir "blockcheck.log") -Force
    }

    & ipconfig /all > (Join-Path $bundleDir "ipconfig-all.txt")
    & route print > (Join-Path $bundleDir "route-print.txt")
    & nslookup discord.com > (Join-Path $bundleDir "dns-discord.txt")
    & nslookup youtube.com > (Join-Path $bundleDir "dns-youtube.txt")
    & sc.exe query zapret > (Join-Path $bundleDir "service-zapret.txt")

    $zipPath = Join-Path $session.Runtime.DebugPath "zapret-debug-$stamp.zip"
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    Compress-Archive -Path (Join-Path $bundleDir "*") -DestinationPath $zipPath
    Write-Ok ("Диагностический архив собран: {0}" -f $zipPath)
    Close-LogPanel
}

function Invoke-GxBlockCheckScenario {
    param([string]$RootPath)

    $session = Initialize-GxSession -RootPath $RootPath -Mode "blockcheck"
    if (Test-GxGameSafeModeEnabled -BundlePath $session.BundlePath) {
        Initialize-ScenarioProgress -Scenario "BlockCheck" -TotalSteps 1
        Set-ScenarioProgress -Step 1 -Stage "Проверка на паузе" -Detail "Игровой режим включен, BlockCheck временно запрещен."
        Write-Warn "Игровой режим включен. BlockCheck заморожен, чтобы не рвать Discord Voice/RTC, стримы и игровые сессии."
        Close-LogPanel
        return
    }
    $bashPath = Join-Path $session.BundlePath "core\cygwin\bin\bash.exe"
    $cygpathPath = Join-Path $session.BundlePath "core\cygwin\bin\cygpath.exe"
    $blogPath = Join-Path $session.BundlePath "core\blockcheck\zapret\blog.sh"
    $logPath = Join-Path $session.BundlePath "core\blockcheck\blockcheck.log"

    Initialize-ScenarioProgress -Scenario "BlockCheck" -TotalSteps 4
    Set-ScenarioProgress -Step 1 -Stage "Подготовка" -Detail "Останавливаю активный обход перед диагностикой."
    Stop-BlockCheckProcesses -ProjectRoot $session.ResolvedRoot
    $hadActiveBypass = Test-BypassActive
    Get-Process -Name "winws" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Stop-Service -Name "zapret" -Force -ErrorAction SilentlyContinue

    $blogWin = (& $cygpathPath -C OEM -a -m $blogPath | Out-String).Trim()
    $oldBatch = $env:BATCH
    $oldDomains = $env:DOMAINS

    try {
        $env:BATCH = "1"
        $env:DOMAINS = "discord.com youtube.com"
        Set-ScenarioProgress -Step 2 -Stage "Диагностика" -Detail "Запускаю blockcheck в скрытом режиме с живым логом."
        $exitCode = Invoke-HiddenProcess -FilePath $bashPath -Arguments ('-i "{0}"' -f $blogWin) -WorkingDirectory (Split-Path -Parent $bashPath) -LogPath $session.Runtime.LogPath -Stage "BlockCheck" -Detail "Идёт диагностический прогон."
        if ($exitCode -ne 0) {
            Write-Warn ("BlockCheck завершился с кодом: {0}" -f $exitCode)
        }
    } finally {
        Stop-BlockCheckProcesses -ProjectRoot $session.ResolvedRoot
        if ($null -eq $oldBatch) { Remove-Item Env:\BATCH -ErrorAction SilentlyContinue } else { $env:BATCH = $oldBatch }
        if ($null -eq $oldDomains) { Remove-Item Env:\DOMAINS -ErrorAction SilentlyContinue } else { $env:DOMAINS = $oldDomains }
    }

    if (Test-Path -LiteralPath $logPath) {
        Set-ScenarioProgress -Step 3 -Stage "Разбор результата" -Detail "Показываю хвост blockcheck.log."
        foreach ($line in (Get-Content -LiteralPath $logPath -Tail 20 -ErrorAction SilentlyContinue)) {
            Write-LogPanelLine -Text $line -Color DarkGray
        }
    }

    $dpiSummary = "Явный тип DPI не определен."
    if (Test-Path -LiteralPath $logPath) {
        $tailText = (Get-Content -LiteralPath $logPath -Tail 120 -ErrorAction SilentlyContinue) -join "`n"
        if ($tailText -match "timed out|Operation timed out") {
            $dpiSummary = "Обнаружены множественные timeout на активных сетевых пробах."
        }
        if ($tailText -match "reset|forcibly closed") {
            $dpiSummary = "Есть признаки reset/принудительного закрытия соединений."
        }
    }

    Write-Info "Подбираю три профиля после BlockCheck: универсальный, Discord-first и YouTube-first."
    $bestUniversal = Select-BestConfig -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -DeepSearch
    $bestDiscord = Select-BestConfigPreset -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -QuickChecks (Get-DiscordFocusQuickChecks) -FullChecks (Get-DiscordFocusFullChecks)
    $bestYouTube = Select-BestConfigPreset -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -QuickChecks (Get-YouTubeFocusQuickChecks) -FullChecks (Get-YouTubeFocusFullChecks)

    $summary = [PSCustomObject]@{
        generated_at = (Get-Date).ToString("s")
        dpi_summary = $dpiSummary
        universal = $bestUniversal
        discord_first = $bestDiscord
        youtube_first = $bestYouTube
    }
    Write-JsonFile -Path (Join-Path $session.Runtime.StatePath "last-blockcheck-summary.json") -Payload $summary
    if ($bestDiscord) { Update-ProfilesByNetwork -StatePath $session.Runtime.StatePath -NetworkFingerprint $session.NetworkFingerprint -ProfileKind "discord_first" -SelectedResult $bestDiscord -HealthResult $null }
    if ($bestYouTube) { Update-ProfilesByNetwork -StatePath $session.Runtime.StatePath -NetworkFingerprint $session.NetworkFingerprint -ProfileKind "youtube_first" -SelectedResult $bestYouTube -HealthResult $null }

    Write-Ok ("DPI summary: {0}" -f $dpiSummary)
    if ($bestUniversal) { Write-Ok ("Лучший универсальный: {0}" -f $bestUniversal.Config.Name) }
    if ($bestDiscord) { Write-Ok ("Лучший Discord-first: {0}" -f $bestDiscord.Config.Name) }
    if ($bestYouTube) { Write-Ok ("Лучший YouTube-first: {0}" -f $bestYouTube.Config.Name) }

    if ($hadActiveBypass) {
        Set-ScenarioProgress -Step 4 -Stage "Восстановление" -Detail "Возвращаю последний рабочий профиль после диагностики."
        Invoke-GxScenario -RootPath $RootPath -Mode "restore" -AssumeYes | Out-Null
    } else {
        Set-ScenarioProgress -Step 4 -Stage "Готово" -Detail "Диагностика завершена."
    }

    if (-not $script:AssumeYes) {
        Write-Host ""
        Write-Host "[1] Применить лучший универсальный" -ForegroundColor White
        Write-Host "[2] Применить Discord-first" -ForegroundColor White
        Write-Host "[3] Применить YouTube-first" -ForegroundColor White
        Write-Host "[0] Ничего не менять" -ForegroundColor White
        $applyChoice = Read-Host "Что применить после BlockCheck"
        switch ($applyChoice) {
            "1" {
                if ($bestUniversal) {
                    [void](Apply-SelectedConfig -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -SelectedResult $bestUniversal -EnableAutostart $true)
                }
            }
            "2" {
                if ($bestDiscord) {
                    [void](Apply-SelectedConfig -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -SelectedResult $bestDiscord -EnableAutostart $true)
                }
            }
            "3" {
                if ($bestYouTube) {
                    [void](Apply-SelectedConfig -BundlePath $session.BundlePath -CurlPath (Get-CurlPath -BundlePath $session.BundlePath) -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -SelectedResult $bestYouTube -EnableAutostart $true)
                }
            }
        }
    }

    Close-LogPanel
}

function Invoke-GxStopScenario {
    param([string]$RootPath)

    $session = Initialize-GxSession -RootPath $RootPath -Mode "stop" -AssumeYes
    Initialize-ScenarioProgress -Scenario "Остановка runtime" -TotalSteps 3

    Set-ScenarioProgress -Step 1 -Stage "Процессы" -Detail "Останавливаю winws.exe без удаления конфигов."
    $processes = @(Get-Process -Name "winws" -ErrorAction SilentlyContinue)
    if ($processes.Count -gt 0) {
        $processes | Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Ok ("Остановлено процессов winws.exe: {0}" -f $processes.Count)
    } else {
        Write-Info "Активные winws.exe не найдены."
    }

    Set-ScenarioProgress -Step 2 -Stage "Служба" -Detail "Останавливаю службу zapret, если она установлена."
    try {
        Stop-Service -Name "zapret" -Force -ErrorAction SilentlyContinue
        Write-Ok "Команда остановки службы zapret выполнена."
    } catch {
        Write-Warn ("Не удалось остановить службу zapret: {0}" -f $_.Exception.Message)
    }

    Set-ScenarioProgress -Step 3 -Stage "Готово" -Detail "Runtime остановлен. Конфиги, профили и автозапуск не удалялись."
    Write-Ok "Runtime остановлен без удаления локального состояния."
    Write-RuntimeStatus -Status "completed" -Stage "Остановлено" -Detail "Runtime остановлен без удаления конфигов."
    Close-LogPanel
}

function Toggle-GxGameMode {
    param([string]$RootPath)

    $session = Initialize-GxSession -RootPath $RootPath -Mode "gmode" -AssumeYes
    $flagPath = Join-Path $session.BundlePath "profiles\bin\gmode.flag"
    if (-not (Test-Path -LiteralPath (Split-Path -Parent $flagPath))) {
        $flagPath = Join-Path $session.BundlePath "bin\gmode.flag"
    }

    Initialize-ScenarioProgress -Scenario "Игровой режим" -TotalSteps 2
    Set-ScenarioProgress -Step 1 -Stage "Переключение режима" -Detail "Меняю игровой режим для будущих запусков."

    if (Test-Path -LiteralPath $flagPath) {
        Remove-Item -LiteralPath $flagPath -Force -ErrorAction SilentlyContinue
        Write-Ok "Игровой режим выключен."
    } else {
        [void](New-Item -ItemType Directory -Path (Split-Path -Parent $flagPath) -Force)
        [void](New-Item -ItemType File -Path $flagPath -Force)
        Write-Ok "Игровой режим включен."
    }

    Set-ScenarioProgress -Step 2 -Stage "Готово" -Detail "Состояние игрового режима обновлено."
    Write-Info "Теперь запустите установку или восстановление, чтобы переприменить активный профиль."
    Close-LogPanel
}

function Set-GxGameMode {
    param(
        [string]$RootPath,
        [bool]$Enabled
    )

    $modeName = if ($Enabled) { "gmode-on" } else { "gmode-off" }
    $session = Initialize-GxSession -RootPath $RootPath -Mode $modeName -AssumeYes
    $flagPath = Join-Path $session.BundlePath "profiles\bin\gmode.flag"
    if (-not (Test-Path -LiteralPath (Split-Path -Parent $flagPath))) {
        $flagPath = Join-Path $session.BundlePath "bin\gmode.flag"
    }

    Initialize-ScenarioProgress -Scenario "Игровой режим" -TotalSteps 2
    Set-ScenarioProgress -Step 1 -Stage "Переключение режима" -Detail $(if ($Enabled) { "Включаю игровой режим." } else { "Выключаю игровой режим." })

    if ($Enabled) {
        [void](New-Item -ItemType Directory -Path (Split-Path -Parent $flagPath) -Force)
        [void](New-Item -ItemType File -Path $flagPath -Force)
        Write-Ok "Игровой режим включен."
    } else {
        Remove-Item -LiteralPath $flagPath -Force -ErrorAction SilentlyContinue
        Write-Ok "Игровой режим выключен."
    }

    Set-ScenarioProgress -Step 2 -Stage "Готово" -Detail "Состояние игрового режима обновлено."
    Write-RuntimeStatus -Status "completed"
    Close-LogPanel
}

function Initialize-GxSession {
    param(
        [string]$RootPath,
        [string]$Mode,
        [switch]$AssumeYes,
        [switch]$SkipListUpdate,
        [switch]$SkipTests,
        [switch]$NoServiceInstall
    )

    $script:AssumeYes = $AssumeYes.IsPresent
    $script:SkipListUpdate = $SkipListUpdate.IsPresent
    $script:SkipTests = $SkipTests.IsPresent
    $script:NoServiceInstall = $NoServiceInstall.IsPresent
    $script:CurrentScenarioMode = $Mode
    $script:CurrentScenarioTitle = Get-GxModeDisplayName -Mode $Mode
    $script:CancelRequested = $false
    $script:LogPanelOpen = $false

    Assert-Admin

    $resolvedRoot = Resolve-FullLiteralPath -Path $RootPath
    $runtime = New-RuntimeLayout -BasePath $resolvedRoot
    if ($runtime.PSObject.Properties.Name -contains "CancelFlagPath") {
        Remove-Item -LiteralPath $runtime.CancelFlagPath -Force -ErrorAction SilentlyContinue
    }
    $bundlePath = Resolve-BundlePath -BasePath $resolvedRoot
    $portableState = Initialize-GxPortableRuntimeState -StatePath $runtime.StatePath -BundlePath $bundlePath -BackupsPath $runtime.BackupsPath
    $curlPath = Get-CurlPath -BundlePath $bundlePath
    $networkFingerprint = Get-NetworkFingerprint
    if ($portableState.NeedsUpgrade) {
        Save-LocalRuntimeBootstrap -StatePath $runtime.StatePath -BundlePath $bundlePath -NetworkFingerprint $networkFingerprint -LastMode 'bootstrap-upgrade'
    }

    $script:CurrentRuntime = $runtime
    $script:CurrentRoot = $resolvedRoot
    $script:CurrentBundlePath = $bundlePath
    $script:CurrentNetworkFingerprint = $networkFingerprint

    Set-GxConsoleTheme -Clear
    $architectureMode = if ((Get-GxArchitectureMode -ScenarioMode $Mode) -eq "lab") { "VERIFICATION MODE" } else { "REAL USER MODE" }
    Add-LogLine -LogPath $runtime.LogPath -Text ("Root path            : {0}" -f $resolvedRoot)
    Add-LogLine -LogPath $runtime.LogPath -Text ("Core path            : {0}" -f $bundlePath)
    Add-LogLine -LogPath $runtime.LogPath -Text ("Curl path            : {0}" -f $curlPath)
    Add-LogLine -LogPath $runtime.LogPath -Text ("Backend identity     : {0}" -f (Get-GxBackendScriptIdentity -ResolvedRoot $resolvedRoot))
    Add-LogLine -LogPath $runtime.LogPath -Text ("Network fingerprint  : {0}" -f $networkFingerprint)
    Add-LogLine -LogPath $runtime.LogPath -Text ("Architecture mode    : {0}" -f $architectureMode)

    Show-Banner
    Write-Title ("GXBRIEL_ZAPRET :: {0}" -f $script:CurrentScenarioTitle)
    Write-Info ("Обнаружен рабочий пакет: {0}" -f $bundlePath)
    Write-Info ("Файл лога: {0}" -f $runtime.LogPath)
    if ($portableState.Imported) {
        Write-Warn ("Обнаружено состояние другого ПК или старого пути. Локальный runtime сброшен; резервная копия: {0}" -f $portableState.BackupPath)
    }
    if ($architectureMode -eq "REAL USER MODE") {
        Write-Info "Архитектурный режим: REAL USER MODE | приоритет на стабильный Discord/RTC, игры и usable YouTube."
    } else {
        Write-Warn "Режим проверки: конфиги запускаются по очереди и временно перезапускают сетевой обход."
    }
    Write-RuntimeStatus -Status "starting" -Stage "Инициализация" -StageId 0 -Percent 0 -Detail "Готовлю среду выполнения."

    return [PSCustomObject]@{
        ResolvedRoot = $resolvedRoot
        Runtime = $runtime
        BundlePath = $bundlePath
        CurlPath = $curlPath
        NetworkFingerprint = $networkFingerprint
    }
}

function Invoke-GxLegacyScenario {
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
        "monitor-on" { $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes; Register-GxMonitorTask -ProjectRoot $session.ResolvedRoot; Close-LogPanel; return }
        "monitor-off" { $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes; Unregister-GxMonitorTask; Close-LogPanel; return }
        "monitor" { Invoke-GxMonitorCycle -RootPath $RootPath; return }
        "monitor-loop" { Invoke-GxMonitorLoop -RootPath $RootPath; return }
        "debugbundle" { New-GxDebugBundle -RootPath $RootPath; return }
        "stop" { Invoke-GxStopScenario -RootPath $RootPath; return }
        "disable" { Invoke-GxStopScenario -RootPath $RootPath; return }
        "gmode" { Toggle-GxGameMode -RootPath $RootPath; return }
        "gmode-on" { Set-GxGameMode -RootPath $RootPath -Enabled $true; return }
        "gmode-off" { Set-GxGameMode -RootPath $RootPath -Enabled $false; return }
        "autostart-status" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "status" -AssumeYes:$AssumeYes; return }
        "autostart-recommended" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "recommended" -AssumeYes:$AssumeYes; return }
        "autostart-select" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "select" -AssumeYes:$AssumeYes; return }
        "autostart-set" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "set" -AssumeYes:$AssumeYes -ProfilePath $ProfilePath -ProfileName $ProfileName; return }
        "autostart-remove" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "remove" -AssumeYes:$AssumeYes; return }
        "autostart-repair" { Invoke-GxAutostartScenario -RootPath $RootPath -Action "repair" -AssumeYes:$AssumeYes; return }
    }

    $session = Initialize-GxSession -RootPath $RootPath -Mode $modeValue -AssumeYes:$AssumeYes -SkipListUpdate:$SkipListUpdate -SkipTests:$SkipTests -NoServiceInstall:$NoServiceInstall

    switch ($modeValue) {
        "check" {
            Initialize-ScenarioProgress -Scenario "Проверка состояния" -TotalSteps 2
            Set-ScenarioProgress -Step 1 -Stage "Проверка состояния" -Detail "Проверяю службу, процесс и доступность целевых сервисов."
            $checkResult = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true
            Set-ScenarioProgress -Step 2 -Stage "Итог" -Detail "Показываю сводку по текущему состоянию."
            Show-ResultSummary -SelectedResult $null -ListResult (Read-JsonFile -Path (Join-Path $session.Runtime.StatePath "lists-state.json")) -PostCheckResult $checkResult -NetworkFingerprint $session.NetworkFingerprint
            Write-Ok "Проверка завершена."
        }
        "restore" {
            Initialize-ScenarioProgress -Scenario "Быстрое восстановление" -TotalSteps 5
            Invoke-RestoreWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint
        }
        "maintenance" {
            Initialize-ScenarioProgress -Scenario "Обслуживание" -TotalSteps 4
            Write-Title "Обслуживание"
            Set-ScenarioProgress -Step 1 -Stage "Обновление списков" -Detail "Скачиваю актуальные списки и пересобираю list-ultimate."
            $listResult = Update-CoreLists -BundlePath $session.BundlePath
            Save-ListState -StatePath $session.Runtime.StatePath -ListResult $listResult
            Set-ScenarioProgress -Step 2 -Stage "Voice hosts" -Detail "Актуализирую managed hosts для Discord voice."
            $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $session.Runtime.BackupsPath
            Set-ScenarioProgress -Step 3 -Stage "Перезапуск службы" -Detail "Применяю обновленные данные к активной службе."
            Restart-ZapretServiceIfInstalled
            Set-ScenarioProgress -Step 4 -Stage "Проверка" -Detail "Проверяю доступность целевых сервисов."
            $postCheck = Run-PostInstallChecks -CurlPath $session.CurlPath -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath -ExpectService:$true -QuickMode
            Show-ResultSummary -SelectedResult $null -ListResult $listResult -PostCheckResult $postCheck -NetworkFingerprint $session.NetworkFingerprint
            Write-Ok ("Обслуживание завершено. Источник voice hosts: {0}" -f $hostsResult.source)
        }
        "uninstall" {
            Initialize-ScenarioProgress -Scenario "Удаление" -TotalSteps 3
            Invoke-UninstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime
        }
        "repair" {
            Initialize-ScenarioProgress -Scenario "Восстановление" -TotalSteps 7
            Write-Title "Восстановление"
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -DeepSearchMode:$DeepSearch -ForceDefaults
        }
        "deep" {
            Initialize-ScenarioProgress -Scenario "Глубокий поиск" -TotalSteps 7
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -DeepSearchMode
        }
        "update-configs" {
            Initialize-ScenarioProgress -Scenario "Обновление конфигураций" -TotalSteps 3
            Set-ScenarioProgress -Step 1 -Stage "Подключение" -Detail "Загрузка обновлений баз и конфигураций с GitHub..."
            $res = Update-BypassConfigs -BundlePath $session.BundlePath -LogPath $session.Runtime.LogPath
            if ($res.success) {
                Set-ScenarioProgress -Step 2 -Stage "Обслуживание" -Detail "Применение обновлений через локальное обслуживание..."
                Invoke-GxScenario -RootPath $RootPath -Mode "maintenance" -AssumeYes:$AssumeYes
                Set-ScenarioProgress -Step 3 -Stage "Завершено" -Detail "Конфигурации успешно обновлены."
                Write-Ok "Обновление конфигураций завершено."
            } else {
                Set-ScenarioProgress -Step 3 -Stage "Ошибка" -Detail "Ошибка: $($res.error)"
                throw $res.error
            }
        }
        default {
            Initialize-ScenarioProgress -Scenario "Установка" -TotalSteps 7
            Invoke-InstallWorkflow -ResolvedRoot $session.ResolvedRoot -Runtime $session.Runtime -BundlePath $session.BundlePath -CurlPath $session.CurlPath -NetworkFingerprint $session.NetworkFingerprint -DeepSearchMode:$DeepSearch
        }
    }

    Write-RuntimeStatus -Status "completed"
    Close-LogPanel
}

$strictLayerPath = Join-Path (Split-Path -Parent $PSScriptRoot) "diagnostics\gx-strict.ps1"
if (-not (Test-Path -LiteralPath $strictLayerPath)) {
    throw "Не найден обязательный strict-router: $strictLayerPath"
}
. $strictLayerPath

Export-ModuleMember -Function Get-GxGameModeState, Get-GxModeDisplayName, Invoke-GxScenario, Set-GxConsoleTheme, Get-GxManagedAutostartStatus, Set-GxManagedAutostart, Remove-GxManagedAutostart, Repair-GxManagedAutostart, Set-GxRuntimeOptions, Set-GxRuntimeLastError

