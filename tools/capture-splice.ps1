param(
    [string]$ProjectRoot,
    [ValidateRange(10, 3600)]
    [int]$DurationSeconds = 60
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)

$blitzRoot = Join-Path $ProjectRoot 'BlitzFix'
$traceScript = Join-Path $blitzRoot 'tools\blitzfix-trace.ps1'
$outputDir = Join-Path $blitzRoot 'output'
$excludeListPath = Join-Path $ProjectRoot 'profiles\lists\list-exclude-user.txt'
$domainOutputPath = Join-Path $outputDir 'apptrace-splice-domains.txt'

if (-not (Test-Path -LiteralPath $traceScript -PathType Leaf)) {
    throw "Bundled trace script not found: $traceScript"
}
if (-not (Test-Path -LiteralPath $excludeListPath -PathType Leaf)) {
    throw "User exclusion list not found: $excludeListPath"
}

$patterns = @('Splice', 'Splice.exe', 'Splice.Helper', 'desktop-helper')
$allowedSuffixes = @('splice.com', 'cloudinary.com', 'auth0.com')
$requiredExclusions = @(
    'splice.com',
    'splice-res.cloudinary.com',
    'res.cloudinary.com',
    'cdn.auth0.com'
)

$activeProcesses = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
    $name = $_.ProcessName
    $patterns | Where-Object {
        $candidate = [IO.Path]::GetFileNameWithoutExtension($_)
        $name -like "$candidate*"
    } | Select-Object -First 1
})
if ($activeProcesses.Count -eq 0) {
    throw 'Splice is not running. Open Splice, start this capture, and play several samples.'
}

Write-Host 'GXBRIEL SPLICE ENDPOINT CAPTURE' -ForegroundColor Cyan
Write-Host "Duration: $DurationSeconds seconds" -ForegroundColor Gray
Write-Host 'Play several loops and one-shots in Splice while capture is running.' -ForegroundColor Yellow
Write-Host ''

& $traceScript `
    -DurationSeconds $DurationSeconds `
    -IntervalSeconds 1 `
    -ProcessPatterns ($patterns -join ';') `
    -TraceSlug 'splice' `
    -AppDisplayName 'Splice' `
    -OutputDir $outputDir `
    -AllowedDomainSuffixes $allowedSuffixes `
    -DisableExternalListSync

$capturedDomains = @()
if (Test-Path -LiteralPath $domainOutputPath -PathType Leaf) {
    $capturedDomains = @(Get-Content -LiteralPath $domainOutputPath | ForEach-Object {
        $value = $_.Trim().TrimEnd('.').ToLowerInvariant()
        if (-not $value) { return }

        foreach ($suffix in $allowedSuffixes) {
            if ($value -eq $suffix -or $value.EndsWith(".$suffix")) {
                $value
                break
            }
        }
    })
}

$existingLines = @(Get-Content -LiteralPath $excludeListPath)
$existingValues = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($line in $existingLines) {
    $value = $line.Trim().TrimEnd('.')
    if ($value -and -not $value.StartsWith('#')) {
        [void]$existingValues.Add($value)
    }
}

$newValues = @($requiredExclusions + $capturedDomains | Sort-Object -Unique | Where-Object {
    -not $existingValues.Contains($_)
})

if ($newValues.Count -gt 0) {
    $utf8NoBom = New-Object Text.UTF8Encoding($false)
    [IO.File]::AppendAllLines($excludeListPath, $newValues, $utf8NoBom)
    Write-Host ''
    Write-Host 'Added Splice exclusions:' -ForegroundColor Green
    $newValues | ForEach-Object { Write-Host "  $_" }

    $service = Get-Service -Name 'zapret' -ErrorAction SilentlyContinue
    if ($service) {
        Restart-Service -Name 'zapret' -Force -ErrorAction Stop
        Write-Host 'zapret restarted with the updated Splice exclusions.' -ForegroundColor Green
    }
} else {
    Write-Host ''
    Write-Host 'No new Splice exclusions were required.' -ForegroundColor Green
}

Write-Host "Trace saved to: $domainOutputPath" -ForegroundColor DarkGray
