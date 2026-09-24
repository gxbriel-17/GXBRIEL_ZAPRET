param(
    [string]$ProjectRoot,
    [switch]$SkipBlitzFix,
    [switch]$SkipRemote,
    [string]$TraceSlug = '',
    [string]$AddDomain,
    [ValidateSet('General', 'Lol', 'Both')]
    [string]$DomainScope = 'General',
    [string]$AddIp
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}
$ProjectRoot = [System.IO.Path]::GetFullPath($ProjectRoot)
$listsRoot = Join-Path $ProjectRoot 'profiles\lists'
$statePath = Join-Path $ProjectRoot 'BlitzFix\output\list-update-state.json'
$backupRoot = Join-Path $listsRoot 'backups'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

if (-not (Test-Path -LiteralPath $listsRoot -PathType Container)) {
    throw "Lists directory not found: $listsRoot"
}

function Get-Entries {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    return @(Get-Content -LiteralPath $Path | ForEach-Object {
        $value = $_.Trim().ToLowerInvariant()
        if ($value -and -not $value.StartsWith('#') -and -not $value.StartsWith(';')) { $value }
    })
}

function Test-DomainEntry {
    param([string]$Value)

    if ([string]::IsNullOrWhiteSpace($Value)) { return $false }
    $domain = $Value.Trim().ToLowerInvariant()
    if ($domain.StartsWith('*.')) { $domain = $domain.Substring(2) }
    if ($domain.EndsWith(':*')) { $domain = $domain.Substring(0, $domain.Length - 2) }
    return $domain -match '^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$'
}

function Test-IPv4Entry {
    param(
        [string]$Value,
        [switch]$AllowCidr
    )

    if ([string]::IsNullOrWhiteSpace($Value)) { return $false }
    $parts = $Value.Trim().Split('/')
    if ($parts.Count -gt 2) { return $false }
    $address = $null
    if (-not [System.Net.IPAddress]::TryParse($parts[0], [ref]$address)) { return $false }
    if ($address.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) { return $false }
    $bytes = $address.GetAddressBytes()
    if ($bytes[0] -in @(0, 10, 127) -or $bytes[0] -ge 224) { return $false }
    if ($bytes[0] -eq 169 -and $bytes[1] -eq 254) { return $false }
    if ($bytes[0] -eq 172 -and $bytes[1] -ge 16 -and $bytes[1] -le 31) { return $false }
    if ($bytes[0] -eq 192 -and $bytes[1] -eq 168) { return $false }
    if ($parts.Count -eq 2) {
        if (-not $AllowCidr) { return $false }
        $prefix = 0
        if (-not [int]::TryParse($parts[1], [ref]$prefix) -or $prefix -lt 0 -or $prefix -gt 32) { return $false }
    }
    return $true
}

function Write-Entries {
    param([string]$Path, [string[]]$Entries)

    $values = @($Entries | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ } | Sort-Object -Unique)
    [System.IO.File]::WriteAllLines($Path, $values, $utf8NoBom)
}

function Add-UserEntry {
    param([string]$Path, [string]$Value)

    $values = @(Get-Entries -Path $Path)
    $values += $Value.Trim().ToLowerInvariant()
    Write-Entries -Path $Path -Entries $values
    Write-Host "[OK] Added to $([System.IO.Path]::GetFileName($Path)): $Value" -ForegroundColor Green
}

function Save-OriginalFiles {
    param([string[]]$Paths)

    $snapshot = @{}
    foreach ($path in $Paths | Sort-Object -Unique) {
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $snapshot[$path] = [System.IO.File]::ReadAllBytes($path)
        }
    }
    return $snapshot
}

function Save-ChangedBackups {
    param([hashtable]$Snapshot)

    $changed = New-Object System.Collections.Generic.List[string]
    foreach ($path in $Snapshot.Keys) {
        $before = [Convert]::ToBase64String([byte[]]$Snapshot[$path])
        $after = if (Test-Path -LiteralPath $path) { [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($path)) } else { '' }
        if ($before -ne $after) { [void]$changed.Add($path) }
    }
    if ($changed.Count -eq 0) { return '' }

    $dir = Join-Path $backupRoot (Get-Date -Format 'yyyyMMdd-HHmmss')
    [void](New-Item -ItemType Directory -Path $dir -Force)
    foreach ($path in $changed) {
        [System.IO.File]::WriteAllBytes((Join-Path $dir ([System.IO.Path]::GetFileName($path))), [byte[]]$Snapshot[$path])
    }
    Get-ChildItem -LiteralPath $backupRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -Skip 5 |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    return $dir
}

function Update-RemoteSources {
    $manifestPath = Join-Path $listsRoot 'sources.json'
    if ($SkipRemote -or -not (Test-Path -LiteralPath $manifestPath)) { return @() }

    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    $updated = New-Object System.Collections.Generic.List[string]
    foreach ($source in @($manifest.sources)) {
        if (-not [bool]$source.enabled) { continue }
        $targetName = [System.IO.Path]::GetFileName([string]$source.target)
        if ($targetName -ne [string]$source.target) { throw "Invalid source target: $($source.target)" }
        $target = Join-Path $listsRoot $targetName
        Write-Host "[GET] $($source.name)" -ForegroundColor Cyan
        try {
            $response = Invoke-WebRequest -Uri ([string]$source.url) -UseBasicParsing -TimeoutSec 40
            $raw = @($response.Content -split "`r?`n" | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ -and -not $_.StartsWith('#') -and -not $_.StartsWith(';') })
            $kind = ([string]$source.kind).ToLowerInvariant()
            $valid = if ($kind -eq 'domain') {
                @($raw | Where-Object { Test-DomainEntry $_ } | Sort-Object -Unique)
            } elseif ($kind -eq 'ip') {
                @($raw | Where-Object { Test-IPv4Entry $_ -AllowCidr } | Sort-Object -Unique)
            } else {
                throw "Unknown source kind: $kind"
            }
            if ($valid.Count -lt [int]$source.minEntries) {
                throw "Validated entries $($valid.Count) below minimum $($source.minEntries)"
            }
            Write-Entries -Path $target -Entries $valid
            [void]$updated.Add($targetName)
            Write-Host "[OK] ${targetName}: $($valid.Count) entries" -ForegroundColor Green
        } catch {
            Write-Host "[WARN] Source kept unchanged: $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    return @($updated)
}

function Update-DiscordIpSet {
    $target = Join-Path $listsRoot 'ipset-discord.txt'
    $temp = "$target.new"
    # Data source: upstream zapret-discord-youtube hosts file (Discord IP/hostname mappings)
    $url = 'https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/refs/heads/main/.service/hosts'
    if ($SkipRemote) {
        Write-Host '[SKIP] Discord official hosts refresh skipped by -SkipRemote' -ForegroundColor DarkGray
        return $false
    }
    try {
        Write-Host '[GET] Discord IPs from upstream hosts' -ForegroundColor Cyan
        $response = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 40
        $existing = @(Get-Entries -Path $target | Where-Object { Test-IPv4Entry $_ -AllowCidr })
        $official = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($line in @($response.Content -split "`r?`n")) {
            $cleanLine = ([string]$line).Trim().ToLowerInvariant()
            if (-not $cleanLine -or $cleanLine.StartsWith('#') -or $cleanLine.StartsWith(';')) { continue }
            $parts = @($cleanLine -split '\s+' | Where-Object { $_ })
            if ($parts.Count -lt 2) { continue }
            $ip = $parts[0]
            $domain = $parts[1].TrimEnd('.')
            if ((Test-IPv4Entry $ip -AllowCidr) -and (Test-DomainEntry $domain) -and
                ($domain -eq 'discord.com' -or $domain.EndsWith('.discord.com'))) {
                [void]$official.Add($ip)
            }
        }
        if ($official.Count -lt 1) {
            throw "Upstream hosts returned no Discord IPv4 entries"
        }
        $valid = @($existing + @($official) | Sort-Object -Unique)
        Write-Entries -Path $temp -Entries $valid
        Move-Item -LiteralPath $temp -Destination $target -Force
        Write-Host "[OK] ipset-discord.txt: $($valid.Count) entries (+official $($official.Count))" -ForegroundColor Green
        return $true
    } catch {
        if (Test-Path -LiteralPath $temp) {
            Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
        }
        Write-Host "[WARN] Discord IP set kept unchanged: $($_.Exception.Message)" -ForegroundColor Yellow
        return $false
    }
}

function Rebuild-UltimateList {
    $selectedPath = Join-Path $listsRoot 'selected.txt'
    $targetPath = Join-Path $listsRoot 'list-ultimate.txt'
    $selected = @(Get-Entries -Path $selectedPath)
    $merged = New-Object System.Collections.Generic.HashSet[string] ([System.StringComparer]::OrdinalIgnoreCase)
    $used = New-Object System.Collections.Generic.List[string]

    foreach ($name in $selected) {
        $leaf = [System.IO.Path]::GetFileName($name)
        if ($leaf -ne $name) { throw "Invalid selected list name: $name" }
        $path = Join-Path $listsRoot $leaf
        if (-not (Test-Path -LiteralPath $path)) {
            Write-Host "[WARN] Selected list missing: $leaf" -ForegroundColor Yellow
            continue
        }
        [void]$used.Add($leaf)
        foreach ($entry in @(Get-Entries -Path $path)) {
            if (-not (Test-DomainEntry $entry)) { throw "Invalid domain '$entry' in $leaf" }
            [void]$merged.Add($entry)
        }
    }
    Write-Entries -Path $targetPath -Entries @($merged)
    return [PSCustomObject]@{ Lists = $used.Count; Entries = $merged.Count }
}

function Rebuild-AllIpSet {
    $sourcePath = Join-Path $listsRoot 'ipset-lol.txt'
    $targetPath = Join-Path $listsRoot 'ipset-all.txt'
    $entries = @(Get-Entries -Path $sourcePath | Where-Object { Test-IPv4Entry $_ -AllowCidr } | Sort-Object -Unique)
    if ($entries.Count -eq 0) {
        throw 'ipset-lol.txt is empty; refusing to replace ipset-all.txt.'
    }
    Write-Entries -Path $targetPath -Entries $entries
    return $entries.Count
}

$trackedPaths = @(Get-ChildItem -LiteralPath $listsRoot -Filter '*.txt' -File | Select-Object -ExpandProperty FullName)
$snapshot = Save-OriginalFiles -Paths $trackedPaths

if (-not [string]::IsNullOrWhiteSpace($AddDomain)) {
    if (-not (Test-DomainEntry $AddDomain)) { throw "Invalid domain: $AddDomain" }
    if ($DomainScope -in @('General', 'Both')) { Add-UserEntry -Path (Join-Path $listsRoot 'list-user.txt') -Value $AddDomain }
    if ($DomainScope -in @('Lol', 'Both')) { Add-UserEntry -Path (Join-Path $listsRoot 'list-lol-user.txt') -Value $AddDomain }
}
if (-not [string]::IsNullOrWhiteSpace($AddIp)) {
    if (-not (Test-IPv4Entry $AddIp)) { throw "Invalid public IPv4 address: $AddIp" }
    Add-UserEntry -Path (Join-Path $listsRoot 'ipset-lol-user.txt') -Value $AddIp
}

Write-Host ''
Write-Host 'GXBRIEL LIST UPDATE' -ForegroundColor Cyan
Write-Host 'No process, service, Riot Client, or League restart is performed.' -ForegroundColor DarkGray

$remoteUpdated = @(Update-RemoteSources)
[void](Update-DiscordIpSet)
if (-not $SkipBlitzFix) {
    & (Join-Path $PSScriptRoot 'import-blitzfix.ps1') -ProjectRoot $ProjectRoot -TraceSlug $TraceSlug -SkipRemote:$SkipRemote
}
$ultimate = Rebuild-UltimateList
$allIpCount = Rebuild-AllIpSet

$lolDomains = @(Get-Entries -Path (Join-Path $listsRoot 'list-lol.txt'))
$lolIps = @(Get-Entries -Path (Join-Path $listsRoot 'ipset-lol.txt'))
$invalidDomains = @($lolDomains | Where-Object { -not (Test-DomainEntry $_) })
$invalidIps = @($lolIps | Where-Object { -not (Test-IPv4Entry $_) })
if ($invalidDomains.Count -gt 0 -or $invalidIps.Count -gt 0) {
    throw "Generated LoL lists failed validation: domains=$($invalidDomains.Count), ips=$($invalidIps.Count)"
}

$backupPath = Save-ChangedBackups -Snapshot $snapshot
$backupStatePath = if ($backupPath) { $backupPath.Substring($ProjectRoot.Length).TrimStart('\') } else { '' }
$state = [ordered]@{
    updatedAt = (Get-Date).ToString('o')
    projectRoot = '.'
    lolDomains = $lolDomains.Count
    lolIps = $lolIps.Count
    ultimateEntries = $ultimate.Entries
    allIpEntries = $allIpCount
    selectedLists = $ultimate.Lists
    remoteUpdated = @($remoteUpdated)
    backupPath = $backupStatePath
}
$stateDir = Split-Path -Parent $statePath
if (-not (Test-Path -LiteralPath $stateDir)) { [void](New-Item -ItemType Directory -Path $stateDir -Force) }
[System.IO.File]::WriteAllText($statePath, ($state | ConvertTo-Json -Depth 4), $utf8NoBom)

Write-Host ''
Write-Host "[OK] LoL: $($lolDomains.Count) domains, $($lolIps.Count) IPs" -ForegroundColor Green
Write-Host "[OK] General: $($ultimate.Entries) domains from $($ultimate.Lists) lists" -ForegroundColor Green
Write-Host "[OK] Runtime IP set: $allIpCount LoL IPs" -ForegroundColor Green
if ($backupPath) { Write-Host "[OK] Backup: $backupPath" -ForegroundColor DarkGray }
