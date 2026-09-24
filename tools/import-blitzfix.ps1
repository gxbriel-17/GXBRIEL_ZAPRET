param(
    [string]$ProjectRoot,
    [string]$BlitzFixRoot,
    [string]$TraceSlug = '',
    [switch]$SkipRemote
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}

function Resolve-FullPath([string]$Path) {
    return [System.IO.Path]::GetFullPath($Path)
}

function Resolve-BlitzFixRoot {
    param([string]$RequestedRoot, [string]$Root)

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($RequestedRoot)) {
        $candidates.Add($RequestedRoot)
    }

    $candidates.Add((Join-Path $Root 'BlitzFix'))
    $parent = Split-Path -Parent $Root
    $candidates.Add((Join-Path $parent '!BlitzFix'))
    $candidates.Add((Join-Path $parent 'BlitzFix'))

    foreach ($candidate in $candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $full = Resolve-FullPath $candidate
        if ((Test-Path -LiteralPath (Join-Path $full 'output')) -or
            (Test-Path -LiteralPath (Join-Path $full 'tools\blitzfix-trace.ps1') -PathType Leaf)) {
            return $full
        }
    }

    throw "BlitzFix output not found. Restore the bundled BlitzFix folder or pass -BlitzFixRoot `"C:\path\to\BlitzFix`"."
}

function Test-PublicIPv4 {
    param([string]$Value)

    if ([string]::IsNullOrWhiteSpace($Value)) { return $false }
    $addr = $null
    if (-not [System.Net.IPAddress]::TryParse($Value, [ref]$addr)) { return $false }
    if ($addr.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) { return $false }

    $b = $addr.GetAddressBytes()
    if ($b[0] -eq 0) { return $false }
    if ($b[0] -eq 10) { return $false }
    if ($b[0] -eq 127) { return $false }
    if ($b[0] -eq 169 -and $b[1] -eq 254) { return $false }
    if ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) { return $false }
    if ($b[0] -eq 192 -and $b[1] -eq 168) { return $false }
    if ($b[0] -ge 224) { return $false }
    return $true
}

function Get-IPv4SortKey {
    param([string]$Value)

    $addr = [System.Net.IPAddress]::Parse($Value)
    $b = $addr.GetAddressBytes()
    return ([uint64]$b[0] -shl 24) -bor ([uint64]$b[1] -shl 16) -bor ([uint64]$b[2] -shl 8) -bor [uint64]$b[3]
}

function Read-ListFile {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    return @(Get-Content -LiteralPath $Path -ErrorAction Stop | ForEach-Object {
        $line = $_.Trim()
        if ($line -and -not $line.StartsWith('#')) { $line.ToLowerInvariant() }
    })
}

function Test-AllowedTraceDomain {
    param(
        [string]$Domain,
        [string[]]$Suffixes
    )

    $value = $Domain.Trim().TrimEnd('.').ToLowerInvariant()
    foreach ($suffix in $Suffixes) {
        if ($value -eq $suffix -or $value.EndsWith(".$suffix")) {
            return $true
        }
    }
    return $false
}

function Write-ListFile {
    param([string]$Path, [string[]]$Values)

    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllLines($Path, $Values, $utf8NoBom)
}

function Resolve-DnsARecords {
    param([string[]]$Names)

    $addresses = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($name in @($Names)) {
        $cleanName = ([string]$name).Trim().TrimEnd('.').ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($cleanName)) { continue }

        try {
            $results = @(Resolve-DnsName -Name $cleanName -Type A -ErrorAction Stop)
            foreach ($result in $results) {
                $ip = [string]$result.IPAddress
                if (Test-PublicIPv4 $ip) {
                    [void]$addresses.Add($ip)
                }
            }
        } catch {
        }
    }

    return @($addresses | Sort-Object)
}

function Read-RemoteTextLines {
    param([string]$Url)

    try {
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 10 -Headers @{ 'Cache-Control' = 'no-cache' }
        if ($response.StatusCode -ge 200 -and $response.StatusCode -lt 300) {
            return @(([string]$response.Content) -split "`r?`n")
        }
    } catch {
    }

    return @()
}

$ProjectRoot = Resolve-FullPath $ProjectRoot
$BlitzFixRoot = Resolve-BlitzFixRoot -RequestedRoot $BlitzFixRoot -Root $ProjectRoot
$outputRoot = Join-Path $BlitzFixRoot 'output'
$listsRoot = Join-Path $ProjectRoot 'profiles\lists'
$domainListPath = Join-Path $listsRoot 'list-lol.txt'
$ipListPath = Join-Path $listsRoot 'ipset-lol.txt'
$baseDomainListPath = Join-Path $listsRoot 'list-lol-base.txt'
$baseIpListPath = Join-Path $listsRoot 'ipset-lol-base.txt'
$discoveredDomainListPath = Join-Path $listsRoot 'list-lol-discovered.txt'
$discoveredIpListPath = Join-Path $listsRoot 'ipset-lol-discovered.txt'
$userDomainListPath = Join-Path $listsRoot 'list-lol-user.txt'
$userIpListPath = Join-Path $listsRoot 'ipset-lol-user.txt'
$suffixListPath = Join-Path $listsRoot 'lol-domain-suffixes.txt'
$discordDomainListPath = Join-Path $listsRoot 'list-discord.txt'
$discordIpListPath = Join-Path $listsRoot 'ipset-discord.txt'

$defaultSuffixes = @(
    'riotgames.com', 'riotcdn.net', 'lol.pvp.net', 'sgp.pvp.net',
    'lolesports.com', 'leagueoflegends.com', 'vivox.com', 'blitz.gg',
    'b-cdn.net', 'iesdev.com', 'edgesuite.net', 'akamai.net', 'pacloudflare.com'
)
$allowedSuffixes = @(Read-ListFile $suffixListPath)
if ($allowedSuffixes.Count -eq 0) { $allowedSuffixes = $defaultSuffixes }
$discordSuffixes = @(
    'discord.com', 'discord.gg', 'discordapp.com', 'discordapp.net',
    'discord.media', 'discordapp.io', 'discordcdn.com', 'dis.gd',
    'discord.co', 'discord.gift', 'discord.gifts', 'discord.new',
    'discord.store', 'discord.tools', 'discord.dev', 'discord.design',
    'discord-activities.com', 'discordactivities.com'
)
$discordDnsRefreshNames = @(
    'discord.com',
    'voice.discord.com',
    'gateway.discord.gg',
    'cdn.discordapp.com',
    'media.discordapp.net',
    'images-ext-1.discordapp.net',
    'discordapp.com',
    'discord.gg'
)
$discordServiceHostsUrl = 'https://raw.githubusercontent.com/upstream/zapret-discord-youtube/refs/heads/main/.service/hosts'
$endpointFiles = @(if (-not [string]::IsNullOrWhiteSpace($TraceSlug)) {
    $safeSlug = [IO.Path]::GetFileName($TraceSlug.Trim())
    if ($safeSlug -ne $TraceSlug.Trim() -or $safeSlug -notmatch '^[a-z0-9][a-z0-9-]*$') {
        throw "Invalid trace slug: $TraceSlug"
    }
    @(Get-Item -LiteralPath (Join-Path $outputRoot ("apptrace-{0}-endpoints.json" -f $safeSlug)) -ErrorAction SilentlyContinue)
} else {
    @(
        Get-ChildItem -LiteralPath $outputRoot -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^apptrace-(games|lol|lol-now|lol-auth[^\\]*)-endpoints\.json$' } |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    )
})

$domains = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
$ips = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
$discordDomains = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
$discordIps = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
$filesRead = 0

foreach ($domain in $discordDnsRefreshNames) {
    [void]$discordDomains.Add($domain)
}
if (-not $SkipRemote) {
    foreach ($ip in @(Resolve-DnsARecords -Names $discordDnsRefreshNames)) {
        [void]$discordIps.Add($ip)
    }
    foreach ($line in @(Read-RemoteTextLines -Url $discordServiceHostsUrl)) {
        $cleanLine = ([string]$line).Trim()
        if ([string]::IsNullOrWhiteSpace($cleanLine) -or $cleanLine.StartsWith('#')) { continue }
        $parts = @($cleanLine -split '\s+' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($parts.Count -lt 2) { continue }

        $ip = $parts[0].Trim()
        $domain = $parts[1].Trim().TrimEnd('.').ToLowerInvariant()
        if ((Test-PublicIPv4 $ip) -and (Test-AllowedTraceDomain -Domain $domain -Suffixes $discordSuffixes)) {
            [void]$discordIps.Add($ip)
            [void]$discordDomains.Add($domain)
        }
    }
}

foreach ($file in $endpointFiles) {
    $path = $file.FullName
    $filesRead++
    # Windows PowerShell 5 can preserve a top-level JSON array as one nested
    # Object[] when wrapped directly in @(...). Force pipeline enumeration so
    # every captured endpoint is evaluated independently.
    $parsedItems = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    $items = @($parsedItems | ForEach-Object { $_ })
    foreach ($item in $items) {
        $remotePort = 0
        [void][int]::TryParse([string]$item.remotePort, [ref]$remotePort)
        $processName = [string]$item.processName
        $trustedPvpEndpoint = ([string]$item.protocol -eq 'TCP') -and
            ([string]$item.state -eq 'Established') -and
            ($remotePort -in @(2099, 5222, 5223)) -and
            ($processName -match '^(LeagueClient|RiotClientServices)')

        $candidateDomains = @()
        $candidateDiscordDomains = @()
        foreach ($domain in @($item.domainCandidates)) {
            if ([string]::IsNullOrWhiteSpace($domain)) { continue }
            $clean = $domain.Trim().TrimEnd('.').ToLowerInvariant()
            if (Test-AllowedTraceDomain -Domain $clean -Suffixes $allowedSuffixes) {
                $candidateDomains += $clean
            }
            if (Test-AllowedTraceDomain -Domain $clean -Suffixes $discordSuffixes) {
                $candidateDiscordDomains += $clean
            }
        }

        if ($candidateDomains.Count -gt 0) {
            foreach ($domain in $candidateDomains) {
                [void]$domains.Add($domain)
            }
        }

        $remote = [string]$item.remoteAddress
        if (($candidateDomains.Count -gt 0 -or $trustedPvpEndpoint) -and (Test-PublicIPv4 $remote)) {
            [void]$ips.Add($remote)
        }

        $discordProcessEndpoint = $processName -match '^Discord'
        if ($candidateDiscordDomains.Count -gt 0) {
            foreach ($domain in $candidateDiscordDomains) {
                [void]$discordDomains.Add($domain)
            }
        }
        if (($candidateDiscordDomains.Count -gt 0 -or $discordProcessEndpoint) -and (Test-PublicIPv4 $remote)) {
            [void]$discordIps.Add($remote)
        }
    }
}

$oldDomains = @(Read-ListFile $domainListPath)
$oldIps = @(Read-ListFile $ipListPath)
$oldDiscordDomains = @(Read-ListFile $discordDomainListPath)
$oldDiscordIps = @(Read-ListFile $discordIpListPath)
$baseDomains = @(Read-ListFile $baseDomainListPath)
$baseIps = @(Read-ListFile $baseIpListPath)
$discoveredDomains = @(Read-ListFile $discoveredDomainListPath)
$discoveredIps = @(Read-ListFile $discoveredIpListPath)
$userDomains = @(Read-ListFile $userDomainListPath)
$userIps = @(Read-ListFile $userIpListPath)

if ($baseDomains.Count -eq 0 -or $baseIps.Count -eq 0) {
    throw 'LoL base lists are missing or empty. Restore list-lol-base.txt and ipset-lol-base.txt.'
}

$persistentDomains = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($domain in $discoveredDomains) {
    if (Test-AllowedTraceDomain -Domain $domain -Suffixes $allowedSuffixes) { [void]$persistentDomains.Add($domain) }
}
foreach ($domain in $domains) { [void]$persistentDomains.Add($domain) }
$persistentIps = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($ip in $discoveredIps) { if (Test-PublicIPv4 $ip) { [void]$persistentIps.Add($ip) } }
foreach ($ip in $ips) { [void]$persistentIps.Add($ip) }
Write-ListFile -Path $discoveredDomainListPath -Values @($persistentDomains | Sort-Object)
Write-ListFile -Path $discoveredIpListPath -Values @($persistentIps | Sort-Object { Get-IPv4SortKey $_ })

$mergedDomains = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($domain in $baseDomains) { [void]$mergedDomains.Add($domain) }
foreach ($domain in $persistentDomains) { [void]$mergedDomains.Add($domain) }
foreach ($domain in $userDomains) { [void]$mergedDomains.Add($domain) }

$mergedIps = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($ip in $baseIps) { if (Test-PublicIPv4 $ip) { [void]$mergedIps.Add($ip) } }
foreach ($ip in $persistentIps) { [void]$mergedIps.Add($ip) }
foreach ($ip in $userIps) { if (Test-PublicIPv4 $ip) { [void]$mergedIps.Add($ip) } }

$sortedDomains = @($mergedDomains | Sort-Object)
$sortedIps = @($mergedIps | Sort-Object { Get-IPv4SortKey $_ })
$newDomains = @($sortedDomains | Where-Object { $oldDomains -notcontains $_ })
$newIps = @($sortedIps | Where-Object { $oldIps -notcontains $_ })

Write-ListFile -Path $domainListPath -Values $sortedDomains
Write-ListFile -Path $ipListPath -Values $sortedIps

$mergedDiscordDomains = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($domain in $oldDiscordDomains) { [void]$mergedDiscordDomains.Add($domain) }
foreach ($domain in $discordDomains) { [void]$mergedDiscordDomains.Add($domain) }

$mergedDiscordIps = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($ip in $oldDiscordIps) { [void]$mergedDiscordIps.Add($ip) }
foreach ($ip in $discordIps) { [void]$mergedDiscordIps.Add($ip) }

$sortedDiscordDomains = @($mergedDiscordDomains | Sort-Object)
$sortedDiscordIps = @($mergedDiscordIps | Sort-Object)
$newDiscordDomains = @($sortedDiscordDomains | Where-Object { $oldDiscordDomains -notcontains $_ })
$newDiscordIps = @($sortedDiscordIps | Where-Object { $oldDiscordIps -notcontains $_ })

Write-ListFile -Path $discordDomainListPath -Values $sortedDiscordDomains
Write-ListFile -Path $discordIpListPath -Values $sortedDiscordIps

Write-Host "BlitzFix root: $BlitzFixRoot"
Write-Host "Endpoint files read: $filesRead"
Write-Host "Trace source: $(if ($endpointFiles.Count -gt 0) { $endpointFiles[0].Name } else { 'none' })"
if ($filesRead -eq 0) {
    Write-Host 'No saved endpoint trace found; rebuilding from base + user lists.' -ForegroundColor Yellow
}
Write-Host $(if ($filesRead -gt 0) { "Sources: base + discovered + latest trace + user" } else { "Sources: base + discovered + user" })
Write-Host "LoL domains: $($oldDomains.Count) -> $($sortedDomains.Count) (+$($newDomains.Count))"
Write-Host "LoL IPs:     $($oldIps.Count) -> $($sortedIps.Count) (+$($newIps.Count))"
Write-Host "Discord domains: $($oldDiscordDomains.Count) -> $($sortedDiscordDomains.Count) (+$($newDiscordDomains.Count))"
Write-Host "Discord IPs:     $($oldDiscordIps.Count) -> $($sortedDiscordIps.Count) (+$($newDiscordIps.Count))"
if ($newDomains.Count -gt 0) {
    Write-Host ''
    Write-Host 'Added LoL domains:'
    $newDomains | ForEach-Object { Write-Host "  $_" }
}
if ($newIps.Count -gt 0) {
    Write-Host ''
    Write-Host 'Added LoL IPs:'
    $newIps | ForEach-Object { Write-Host "  $_" }
}
if ($newDiscordDomains.Count -gt 0) {
    Write-Host ''
    Write-Host 'Added Discord domains:'
    $newDiscordDomains | ForEach-Object { Write-Host "  $_" }
}
if ($newDiscordIps.Count -gt 0) {
    Write-Host ''
    Write-Host 'Added Discord IPs:'
    $newDiscordIps | ForEach-Object { Write-Host "  $_" }
}
