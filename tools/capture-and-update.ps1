param(
    [string]$ProjectRoot,
    [ValidateRange(10, 3600)]
    [int]$DurationSeconds = 180,
    [switch]$IncludeBlitz,
    [switch]$IncludeDiscord
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}
$ProjectRoot = [System.IO.Path]::GetFullPath($ProjectRoot)
$blitzRoot = Join-Path $ProjectRoot 'BlitzFix'
$traceScript = Join-Path $blitzRoot 'tools\blitzfix-trace.ps1'
$outputDir = Join-Path $blitzRoot 'output'
$inputPath = Join-Path $blitzRoot 'input\tcpview-games-raw.txt'
$suffixPath = Join-Path $ProjectRoot 'profiles\lists\lol-domain-suffixes.txt'
$allowedDomainSuffixes = @()
if (Test-Path -LiteralPath $suffixPath -PathType Leaf) {
    $allowedDomainSuffixes = @(Get-Content -LiteralPath $suffixPath | ForEach-Object {
        $value = $_.Trim().Trim('.').ToLowerInvariant()
        if ($value -and -not $value.StartsWith('#')) { $value }
    } | Sort-Object -Unique)
}

if (-not (Test-Path -LiteralPath $traceScript)) {
    throw "Bundled trace script not found: $traceScript"
}

$riotPatterns = @('RiotClientServices', 'RiotClientUx', 'LeagueClient', 'LeagueClientUx', 'League of Legends')
$blitzPatterns = @('Blitz', 'Blitz.exe', 'Blitz Helper', 'BlitzApp')
$discordPatterns = @('Discord', 'DiscordCanary', 'DiscordPTB', 'DiscordDevelopment')

function Get-MatchingProcesses {
    param([string[]]$Names)

    return @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $processName = $_.ProcessName
        $matched = $false
        foreach ($pattern in $Names) {
            $normalizedPattern = [IO.Path]::GetFileNameWithoutExtension($pattern)
            if ($processName -like "$normalizedPattern*") {
                $matched = $true
                break
            }
        }
        $matched
    })
}

$patterns = @($riotPatterns)
$slug = 'lol-now'
$displayName = 'League of Legends / Riot Client'
if ($IncludeBlitz) {
    $patterns += $blitzPatterns
    $slug = 'games'
    $displayName = 'League of Legends / Riot Client / Blitz'
}
if ($IncludeDiscord) {
    $patterns += $discordPatterns
    $slug = 'games'
    $displayName += ' / Discord'
    $allowedDomainSuffixes += @(
        'discord.com', 'discord.gg', 'discordapp.com', 'discordapp.net',
        'discord.media', 'discordapp.io', 'discordcdn.com', 'dis.gd'
    )
    $allowedDomainSuffixes = @($allowedDomainSuffixes | Where-Object { $_ } | Sort-Object -Unique)
}

$riotProcesses = @(Get-MatchingProcesses -Names $riotPatterns)
$blitzProcesses = @(if ($IncludeBlitz) { Get-MatchingProcesses -Names $blitzPatterns })
$discordProcesses = @(if ($IncludeDiscord) { Get-MatchingProcesses -Names $discordPatterns })
$activeProcesses = @($riotProcesses + $blitzProcesses + $discordProcesses | Sort-Object Id -Unique)

if ($IncludeDiscord -and $discordProcesses.Count -eq 0) {
    throw 'Discord is not running. Menu item 4 cannot confirm Discord/RTC endpoints without a live Discord process.'
}

if ($activeProcesses.Count -eq 0) {
    throw "$displayName is not running. Live capture was not performed."
}

Write-Host 'GXBRIEL LIVE ENDPOINT CAPTURE' -ForegroundColor Cyan
Write-Host "Duration: $DurationSeconds seconds" -ForegroundColor Gray
Write-Host 'Read-only network observation: no process or bypass restart.' -ForegroundColor DarkGray
Write-Host "Keep $displayName open and use it normally during capture." -ForegroundColor Yellow
Write-Host ("Observed processes: {0}" -f (($activeProcesses.ProcessName | Sort-Object -Unique) -join ', ')) -ForegroundColor DarkGray
Write-Host ("Observed groups: Riot/League={0}; Blitz={1}; Discord={2}" -f ($riotProcesses.Count -gt 0), ($blitzProcesses.Count -gt 0), ($discordProcesses.Count -gt 0)) -ForegroundColor DarkGray
Write-Host ''

& $traceScript `
    -DurationSeconds $DurationSeconds `
    -IntervalSeconds 1 `
    -ProcessPatterns ($patterns -join ';') `
    -TraceSlug $slug `
    -AppDisplayName $displayName `
    -OutputDir $outputDir `
    -TcpViewImportPath $inputPath `
    -AllowedDomainSuffixes $allowedDomainSuffixes `
    -DisableExternalListSync

# Get-NetUDPEndpoint does not expose the remote peer. League writes the selected
# game server to its own UX log, so preserve that endpoint separately without
# feeding the latency-sensitive match port into winws.
$gameServerOutput = Join-Path $outputDir ("apptrace-{0}-game-servers.txt" -f $slug)
$gameServerLines = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
$leagueRoot = ''
$uxProcess = Get-CimInstance Win32_Process -Filter "Name='LeagueClientUx.exe'" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($uxProcess) {
    $installMatch = [regex]::Match([string]$uxProcess.CommandLine, '(?:"|^)--install-directory=(?<path>.*?)(?="\s+"--[A-Za-z0-9-]+(?:=|"|\s)|\s+--[A-Za-z0-9-]+(?:=|\s)|$)')
    if ($installMatch.Success) {
        $candidateRoot = $installMatch.Groups['path'].Value.Trim().Trim('"')
        if (Test-Path -LiteralPath $candidateRoot -PathType Container) {
            $leagueRoot = $candidateRoot
        }
    }
}
if ([string]::IsNullOrWhiteSpace($leagueRoot)) {
    $metadataRoot = Join-Path $env:ProgramData 'Riot Games\Metadata'
    $settings = Get-ChildItem -LiteralPath $metadataRoot -Filter 'league_of_legends*.product_settings.yaml' -File -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($settings) {
        $pathLine = Get-Content -LiteralPath $settings.FullName -ErrorAction SilentlyContinue | Where-Object { $_ -match '^\s*product_install_full_path\s*:' } | Select-Object -First 1
        if ($pathLine -match '^\s*product_install_full_path\s*:\s*["'']?(?<path>.*?)["'']?\s*$') {
            $leagueRoot = $Matches['path'] -replace '/', '\'
        }
    }
}
if (-not [string]::IsNullOrWhiteSpace($leagueRoot)) {
    $leagueLogRoot = Join-Path $leagueRoot 'Logs\LeagueClient Logs'
    $latestUxLog = Get-ChildItem -LiteralPath $leagueLogRoot -Filter '*LeagueClientUx.log' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($latestUxLog) {
        foreach ($line in @(Get-Content -LiteralPath $latestUxLog.FullName -Tail 4000 -ErrorAction SilentlyContinue)) {
            $match = [regex]::Match($line, '"serverIp":"(?<ip>\d{1,3}(?:\.\d{1,3}){3})".*?"serverPort":(?<port>\d{1,5})')
            if (-not $match.Success) { continue }
            $port = [int]$match.Groups['port'].Value
            if ($port -le 0 -or $port -gt 65535) { continue }
            [void]$gameServerLines.Add(("UDP {0}:{1}" -f $match.Groups['ip'].Value, $port))
        }
    }
}
$utf8NoBom = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllLines($gameServerOutput, @($gameServerLines | Sort-Object), $utf8NoBom)
foreach ($endpoint in @($gameServerLines | Sort-Object)) {
    Write-Host "Observed game server: $endpoint (diagnostic only; not added to winws)" -ForegroundColor DarkGray
}

Write-Host ''
Write-Host 'Capture complete. Rebuilding project lists...' -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'update-lists.ps1') -ProjectRoot $ProjectRoot -SkipRemote -TraceSlug $slug
