param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$CandidateDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'profiles\lab'),
    [int]$ConnectTimeoutSeconds = 5
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$curlPath = Join-Path $env:SystemRoot 'System32\curl.exe'

$leagueProcesses = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'League|Riot' })
if ($leagueProcesses.Count -gt 0) {
    throw 'League/Riot запущен. Переключение профилей отменено.'
}

function Stop-TestBypass {
    Get-Process -Name 'winws', 'goodbyedpi' -ErrorAction SilentlyContinue |
        Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700
}

function Test-WebEndpoint {
    param([string]$Url)

    $outputFile = [IO.Path]::GetTempFileName()
    $errorFile = [IO.Path]::GetTempFileName()
    try {
        $curlArguments = @(
            '-4', '--noproxy', '*', '-L', '-sS', '-o', 'NUL',
            '--connect-timeout', [string]$ConnectTimeoutSeconds,
            '--max-time', [string]($ConnectTimeoutSeconds + 2),
            '-w', '%{http_code}|%{remote_ip}|%{time_connect}|%{time_appconnect}',
            ('"{0}"' -f $Url)
        )
        $curlProcess = Start-Process -FilePath $curlPath -ArgumentList $curlArguments -WindowStyle Hidden `
            -RedirectStandardOutput $outputFile -RedirectStandardError $errorFile -PassThru
        $completed = $curlProcess.WaitForExit(($ConnectTimeoutSeconds + 4) * 1000)
        if (-not $completed) {
            $curlProcess.Kill()
            [void]$curlProcess.WaitForExit(2000)
        }

        $exitCode = if ($completed) { $curlProcess.ExitCode } else { 124 }
        $metadataValue = Get-Content -Raw -LiteralPath $outputFile -ErrorAction SilentlyContinue
        $errorValue = Get-Content -Raw -LiteralPath $errorFile -ErrorAction SilentlyContinue
        $metadata = if ($null -eq $metadataValue) { '' } else { [string]$metadataValue }
        $errorText = if ($null -eq $errorValue) { '' } else { [string]$errorValue }
        $parts = ([string]$metadata).Split('|')
        $httpCode = if ($parts.Count -gt 0) { [string]$parts[0] } else { '000' }

        return [PSCustomObject]@{
            Url = $Url
            Ok = ($exitCode -eq 0 -and $httpCode -ne '000')
            HttpCode = $httpCode
            RemoteIp = if ($parts.Count -gt 1) { [string]$parts[1] } else { '' }
            Error = $errorText.Trim()
        }
    } finally {
        Remove-Item -LiteralPath $outputFile -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $errorFile -Force -ErrorAction SilentlyContinue
    }
}

function Get-NetworkFingerprintLocal {
    try {
        $parts = Get-NetIPConfiguration -ErrorAction Stop | Where-Object {
            ($_.NetAdapter.Status -eq 'Up') -and ($null -ne $_.IPv4DefaultGateway)
        } | Sort-Object InterfaceAlias, InterfaceIndex | ForEach-Object {
            $alias = ([string]$_.InterfaceAlias).Trim().ToLowerInvariant()
            $gateways = @($_.IPv4DefaultGateway | ForEach-Object {
                ([string]$_.NextHop).Trim().ToLowerInvariant()
            } | Where-Object { $_ } | Sort-Object -Unique)
            $dns = @($_.DNSServer.ServerAddresses | ForEach-Object {
                (([string]$_).Split('%')[0]).Trim().ToLowerInvariant()
            } | Where-Object { $_ } | Sort-Object -Unique)
            '{0}|{1}|{2}' -f $alias, ($gateways -join ','), ($dns -join ',')
        }
        if (-not $parts) { return 'unknown' }
        $raw = $parts -join ';'
    } catch {
        return 'unknown'
    }

    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($raw))
        return (($hash | ForEach-Object { $_.ToString('x2') }) -join '').Substring(0, 16)
    } finally {
        $sha.Dispose()
    }
}

function Get-VerifiedFallbackProfile {
    $statePath = Join-Path $ProjectRoot 'config\selected-config.json'
    if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) { return $null }

    try {
        $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    } catch {
        return $null
    }

    if ([string]$state.network_fingerprint -ne (Get-NetworkFingerprintLocal)) { return $null }
    if ([string]$state.post_check.overall_status -ne 'WORK') { return $null }

    $path = [string]$state.config_path
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        $fileName = [IO.Path]::GetFileName($path)
        $path = Join-Path $ProjectRoot (Join-Path 'profiles\work' $fileName)
    }
    if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    return $null
}

function Test-ProfileWinwsDependency {
    param([IO.FileInfo]$Candidate)

    $text = Get-Content -LiteralPath $Candidate.FullName -Raw -ErrorAction Stop
    $expected = $null
    if ($text -match '(?i)%~dp0\.\.\\bin\\winws\.exe' -or $text -match '(?i)set\s+"?BIN=%~dp0\.\.\\bin\\') {
        $expected = [IO.Path]::GetFullPath((Join-Path $Candidate.DirectoryName '..\bin\winws.exe'))
    } elseif ($text -match '(?i)\.\.\\bin\\winws\.exe') {
        $expected = [IO.Path]::GetFullPath((Join-Path $Candidate.DirectoryName '..\bin\winws.exe'))
    }

    if ($expected -and -not (Test-Path -LiteralPath $expected -PathType Leaf)) {
        throw ("profile dependency missing: {0}" -f $expected)
    }
}

$candidates = @(Get-ChildItem -LiteralPath $CandidateDirectory -Filter '*.bat' -File | Sort-Object Name)
if ($candidates.Count -eq 0) {
    throw "Нет профилей для проверки: $CandidateDirectory"
}

$results = New-Object System.Collections.Generic.List[object]
$winner = $null

foreach ($candidate in $candidates) {
    Stop-TestBypass
    Write-Host ("[TEST] {0}" -f $candidate.BaseName) -ForegroundColor Cyan

    $process = $null
    try {
        Test-ProfileWinwsDependency -Candidate $candidate

        $cmdArguments = @('/d', '/c', ('"{0}"' -f $candidate.FullName))
        $cmdProcess = Start-Process -FilePath $env:ComSpec -ArgumentList $cmdArguments -WorkingDirectory $candidate.DirectoryName -WindowStyle Hidden -PassThru
        $cmdCompleted = $cmdProcess.WaitForExit(5000)
        if (-not $cmdCompleted) {
            $cmdProcess.Kill()
            [void]$cmdProcess.WaitForExit(2000)
        }
        Start-Sleep -Seconds 2

        $process = Get-Process -Name 'winws' -ErrorAction SilentlyContinue |
            Sort-Object StartTime -Descending |
            Select-Object -First 1

        if (-not $process -or $process.HasExited) {
            throw 'winws завершился сразу после запуска.'
        }

        $youtube = Test-WebEndpoint -Url 'https://www.youtube.com/'
        if (-not $youtube.Ok) {
            [void]$results.Add([PSCustomObject]@{ Profile = $candidate.BaseName; Passed = $false; Stage = 'youtube'; Detail = $youtube.Error })
            Write-Host '[FAIL] YouTube' -ForegroundColor Red
            continue
        }

        $video = Test-WebEndpoint -Url 'https://redirector.googlevideo.com/report_mapping'
        $image = Test-WebEndpoint -Url 'https://i.ytimg.com/'
        $discord = Test-WebEndpoint -Url 'https://discord.com/api/v10/gateway'
        $gateway = Test-WebEndpoint -Url 'https://gateway.discord.gg/?v=10&encoding=json'
        $passed = $video.Ok -and $image.Ok -and $discord.Ok -and $gateway.Ok
        [void]$results.Add([PSCustomObject]@{
            Profile = $candidate.BaseName
            Passed = $passed
            Stage = if ($passed) { 'complete' } else { 'endpoints' }
            Detail = "youtube=$($youtube.HttpCode); video=$($video.HttpCode); image=$($image.HttpCode); discord=$($discord.HttpCode); gateway=$($gateway.HttpCode)"
        })

        if ($passed) {
            $winner = [PSCustomObject]@{ Profile = $candidate; Process = $process }
            Write-Host '[OK] YouTube playback endpoints + Discord endpoints' -ForegroundColor Green
            break
        }

        Write-Host '[FAIL] Endpoint matrix' -ForegroundColor Red
    } catch {
        [void]$results.Add([PSCustomObject]@{ Profile = $candidate.BaseName; Passed = $false; Stage = 'exception'; Detail = $_.Exception.Message })
        Write-Host ("[FAIL] {0}" -f $_.Exception.Message) -ForegroundColor Red
    } finally {
        if (-not $winner -and $process -and -not $process.HasExited) {
            $process.Kill()
            [void]$process.WaitForExit(2000)
        }
    }
}

if (-not $winner) {
    Stop-TestBypass
    $fallbackPath = Get-VerifiedFallbackProfile
    if ($fallbackPath) {
        $fallbackArguments = @('/d', '/c', ('"{0}"' -f $fallbackPath))
        $fallbackProcess = Start-Process -FilePath $env:ComSpec -ArgumentList $fallbackArguments -WorkingDirectory (Split-Path -Parent $fallbackPath) -WindowStyle Hidden -PassThru
        [void]$fallbackProcess.WaitForExit(5000)
    }
}

$results.ToArray() | Format-Table -AutoSize -Wrap
if ($winner) {
    Write-Host ("WINNER={0}" -f $winner.Profile.FullName) -ForegroundColor Green
    exit 0
}

Write-Host 'WINNER=NONE' -ForegroundColor Red
exit 2
