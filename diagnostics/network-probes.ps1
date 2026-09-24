function Get-RequiredStrictSuccesses {
    param([int]$Attempts)
    if ($Attempts -le 1) { return 1 }
    if ($Attempts -eq 2) { return 1 }
    if ($Attempts -eq 3) { return 2 }
    if ($Attempts -eq 5) { return 5 }
    return [Math]::Max(1, $Attempts - 1)
}

function Test-IcmpLatency {
    param(
        [string]$Target = "1.1.1.1",
        [int]$TimeoutMilliseconds = 1200
    )

    try {
        $ping = New-Object System.Net.NetworkInformation.Ping
        try {
            $reply = $ping.Send($Target, $TimeoutMilliseconds)
        } finally {
            $ping.Dispose()
        }

        if ($reply -and $reply.Status -eq [System.Net.NetworkInformation.IPStatus]::Success) {
            return [PSCustomObject]@{
                target = $Target
                status = "OK"
                roundtrip_ms = [int]$reply.RoundtripTime
                text = ("ICMP {0}={1}мс" -f $Target, [int]$reply.RoundtripTime)
            }
        }

        return [PSCustomObject]@{
            target = $Target
            status = "FAIL"
            roundtrip_ms = -1
            text = ("ICMP {0}=timeout" -f $Target)
        }
    } catch {
        return [PSCustomObject]@{
            target = $Target
            status = "FAIL"
            roundtrip_ms = -1
            text = ("ICMP {0}=err" -f $Target)
        }
    }
}

function Test-TlsTransportProbe {
    param(
        [string]$HostName,
        [int]$Port = 443,
        [int]$TimeoutMilliseconds = 1800
    )

    $startedAt = Get-Date
    $lastError = "TLS transport probe failed."
    try {
        $addresses = @([System.Net.Dns]::GetHostAddresses($HostName) | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork })
        if (-not $addresses -or $addresses.Count -eq 0) {
            throw "IPv4 адрес не найден."
        }

        foreach ($selectedAddress in @($addresses | Select-Object -First 4)) {
            $tcpClient = $null
            $sslStream = $null
            try {
                $tcpClient = New-Object System.Net.Sockets.TcpClient($selectedAddress.AddressFamily)
                $iar = $tcpClient.BeginConnect($selectedAddress, $Port, $null, $null)
                if (-not $iar.AsyncWaitHandle.WaitOne($TimeoutMilliseconds)) {
                    throw "TCP connect timeout."
                }
                $tcpClient.EndConnect($iar)

                $sslStream = New-Object System.Net.Security.SslStream($tcpClient.GetStream(), $false, ({ $true }))
                $sslTask = $sslStream.AuthenticateAsClientAsync($HostName)
                if (-not $sslTask.Wait($TimeoutMilliseconds)) {
                    throw "TLS handshake timeout."
                }

                $elapsedMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
                return [PSCustomObject]@{
                    status = "OK"
                    host = $HostName
                    port = $Port
                    remote_ip = $selectedAddress.IPAddressToString
                    time_ms = $elapsedMs
                    error = ""
                }
            } catch {
                $lastError = ("{0} [{1}]" -f $_.Exception.Message, $selectedAddress.IPAddressToString)
            } finally {
                if ($sslStream) { try { $sslStream.Dispose() } catch {} }
                if ($tcpClient) { try { $tcpClient.Dispose() } catch {} }
            }
        }
    } catch {
        $elapsedMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
        return [PSCustomObject]@{
            status = "FAIL"
            host = $HostName
            port = $Port
            remote_ip = ""
            time_ms = $elapsedMs
            error = $_.Exception.Message
        }
    }

    $elapsedMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
    return [PSCustomObject]@{
        status = "FAIL"
        host = $HostName
        port = $Port
        remote_ip = ""
        time_ms = $elapsedMs
        error = $lastError
    }
}

function Test-DiscordVoiceUdpProbe {
    param(
        [string]$HostName = "stun.discord.media",
        [int]$Port = 3478,
        [int]$Attempts = 2,
        [int]$TimeoutMilliseconds = 900
    )

    $attemptResults = New-Object System.Collections.Generic.List[object]
    $okCount = 0
    $lastError = ""
    $lastRemoteIp = ""
    $lastTimeMs = 0

    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        $udpClient = $null
        try {
            $addresses = @([System.Net.Dns]::GetHostAddresses($HostName) | Where-Object { $_.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork })
            if (-not $addresses -or $addresses.Count -eq 0) {
                throw "IPv4 адрес для voice/RTC не найден."
            }

            $selectedAddress = $addresses[($attempt - 1) % $addresses.Count]
            $udpClient = New-Object System.Net.Sockets.UdpClient
            $udpClient.Client.ReceiveTimeout = $TimeoutMilliseconds
            $udpClient.Client.SendTimeout = $TimeoutMilliseconds
            $udpClient.Connect($selectedAddress, $Port)

            $request = New-Object byte[] 20
            $request[0] = 0x00
            $request[1] = 0x01
            $request[4] = 0x21
            $request[5] = 0x12
            $request[6] = 0xA4
            $request[7] = 0x42
            $transactionId = New-Object byte[] 12
            [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($transactionId)
            [Array]::Copy($transactionId, 0, $request, 8, 12)

            $startedAt = Get-Date
            [void]$udpClient.Send($request, $request.Length)
            $remote = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
            $response = $udpClient.Receive([ref]$remote)
            $elapsedMs = [int][Math]::Round(((Get-Date) - $startedAt).TotalMilliseconds)
            $lastRemoteIp = $selectedAddress.IPAddressToString
            $lastTimeMs = $elapsedMs

            if ($response -and $response.Length -ge 20) {
                $okCount++
                $attemptResults.Add([PSCustomObject]@{
                    attempt = $attempt
                    status = "OK"
                    remote_ip = $selectedAddress.IPAddressToString
                    time_ms = $elapsedMs
                    error = ""
                }) | Out-Null
                continue
            }

            $lastError = "Voice/RTC UDP ответ слишком короткий."
            $attemptResults.Add([PSCustomObject]@{
                attempt = $attempt
                status = "FAIL"
                remote_ip = $selectedAddress.IPAddressToString
                time_ms = $elapsedMs
                error = $lastError
            }) | Out-Null
        } catch {
            $lastError = $_.Exception.Message
            $attemptResults.Add([PSCustomObject]@{
                attempt = $attempt
                status = "FAIL"
                remote_ip = $lastRemoteIp
                time_ms = $lastTimeMs
                error = $lastError
            }) | Out-Null
        } finally {
            if ($udpClient) {
                try { $udpClient.Dispose() } catch {}
            }
        }

        Start-Sleep -Milliseconds 120
    }

    return [PSCustomObject]@{
        name = "Discord Voice UDP"
        host = $HostName
        port = $Port
        status = if ($okCount -ge 1) { "OK" } else { "FAIL" }
        successful_attempts = $okCount
        total_attempts = $Attempts
        remote_ip = $lastRemoteIp
        last_time_ms = $lastTimeMs
        error = $lastError
        attempts = @($attemptResults.ToArray())
    }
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
        Write-Warn ("YouTube video: не удалось извлечь googlevideo endpoint'ы. Источники: {0}" -f (($attemptedSources -join ", ")))
        return [PSCustomObject]@{
            status = "FAIL"
            source = $sourcePage
            probe_urls = @()
            hosts = @($discoveredHosts)
            discovered_count = 0
            source_labels = @($successfulSources)
            source_attempts = @($attemptedSources)
            source_attempt_count = @($attemptedSources).Count
            error = if ([string]::IsNullOrWhiteSpace($lastError)) { "Не удалось извлечь real googlevideo videoplayback URL из YouTube-источников." } else { $lastError }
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
            error = if ($CandidateInfo) { $CandidateInfo.error } else { "Googlevideo endpoint'ы не найдены." }
            source = if ($CandidateInfo) { $CandidateInfo.source } else { "" }
        }
    }

    Write-Info ("YouTube video: найдено URL={0}, hosts={1}, источники={2}" -f @($CandidateInfo.probe_urls).Count, @($CandidateInfo.hosts).Count, (@($CandidateInfo.source_labels) -join ", "))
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
            $errorText = "{0} Host-level googlevideo отвечает, но synthetic range bytes не подтверждены." -f $errorText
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

function Invoke-ParallelProbes {
    param(
        [array]$ProbeActions
    )

    $runspacePool = [runspacefactory]::CreateRunspacePool(1, $ProbeActions.Count)
    $runspacePool.Open()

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
        "Write-JsonFile"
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

    $jobs = New-Object System.Collections.Generic.List[object]
    foreach ($probe in $ProbeActions) {
        $sb = [scriptblock]::Create(@"
            $initScript
            param(`$action)
            & `$action
"@)

        $ps = [powershell]::Create().AddScript($sb).AddArgument($probe.Action)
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
                $runspacePool.Close()
                $runspacePool.Dispose()
                throw "Операция остановлена пользователем."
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
                $results[$job.Name] = $null
            }
        } catch {
            Write-Warning ("Ошибка при параллельном запуске {0}: {1}" -f $job.Name, $_.Exception.Message)
            $results[$job.Name] = $null
        } finally {
            $job.PowerShell.Dispose()
        }
    }

    $runspacePool.Close()
    $runspacePool.Dispose()

    return $results
}
