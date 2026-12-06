<#
.SYNOPSIS
    Lite Setup bootstrapper for GXBRIEL_ZAPRET (.NET 10 Desktop Runtime x64 + framework-dependent app).
.DESCRIPTION
    Checks whether Microsoft.WindowsDesktop.App 10.x (x64) is installed.
    If missing, downloads the official Microsoft .NET 10 Desktop Runtime x64 installer
    from https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe (TLS verified),
    runs it, and installs GXBRIEL_ZAPRET.exe into %LocalAppData%\GXBRIEL_ZAPRET with rollback on failure.
#>
param(
    [string]$SourceExePath = (Join-Path $PSScriptRoot 'GXBRIEL_ZAPRET.exe'),
    [string]$InstallDir = (Join-Path $env:LocalAppData 'GXBRIEL_ZAPRET'),
    [switch]$WhatIfRuntimeInstall
)

$ErrorActionPreference = 'Stop'

function Test-DotNetDesktop10Installed {
    $regRoots = @(
        'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App',
        'HKLM:\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App'
    )
    foreach ($root in $regRoots) {
        if (Test-Path -LiteralPath $root) {
            $props = Get-ItemProperty -LiteralPath $root -ErrorAction SilentlyContinue
            if ($props) {
                foreach ($p in $props.PSObject.Properties) {
                    if ($p.Name -match '^10\.\d+\.\d+') { return $true }
                }
            }
        }
    }

    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet) {
        $runtimes = & $dotnet.Source --list-runtimes 2>$null
        if ($LASTEXITCODE -eq 0 -and ($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 10\.' })) {
            return $true
        }
    }
    return $false
}

if (-not (Test-Path -LiteralPath $SourceExePath)) {
    throw "Не найден файл GXBRIEL_ZAPRET.exe по пути: $SourceExePath"
}

if (-not (Test-DotNetDesktop10Installed)) {
    $runtimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe'
    $installerPath = Join-Path $env:TEMP 'windowsdesktop-runtime-10-win-x64.exe'
    Write-Host '[Lite Setup] .NET 10 Desktop Runtime (x64) не найден. Загружаю официальный установщик Microsoft...'
    if ($WhatIfRuntimeInstall) {
        Write-Host "[WhatIf] Download $runtimeUrl -> $installerPath"
    } else {
        Invoke-WebRequest -Uri $runtimeUrl -OutFile $installerPath -UseBasicParsing
        $sig = Get-AuthenticodeSignature -FilePath $installerPath
        if ($sig.Status -ne 'Valid') {
            Remove-Item -LiteralPath $installerPath -Force -ErrorAction SilentlyContinue
            throw "Цифровая подпись установщика .NET Desktop Runtime недействительна: $($sig.Status)"
        }
        $proc = Start-Process -FilePath $installerPath -ArgumentList '/install', '/passive', '/norestart' -Wait -PassThru
        Remove-Item -LiteralPath $installerPath -Force -ErrorAction SilentlyContinue
        if ($proc.ExitCode -ne 0 -and $proc.ExitCode -ne 3010) {
            throw "Установка .NET 10 Desktop Runtime завершилась с кодом $($proc.ExitCode)"
        }
    }
} else {
    Write-Host '[Lite Setup] .NET 10 Desktop Runtime (x64) уже установлен.'
}

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
$targetExe = Join-Path $InstallDir 'GXBRIEL_ZAPRET.exe'
$backupExe = "$targetExe.bak"

if (Test-Path -LiteralPath $targetExe) {
    Copy-Item -LiteralPath $targetExe -Destination $backupExe -Force
}

try {
    Copy-Item -LiteralPath $SourceExePath -Destination $targetExe -Force
    Write-Host "[Lite Setup] Установлено: $targetExe"
} catch {
    if (Test-Path -LiteralPath $backupExe) {
        Copy-Item -LiteralPath $backupExe -Destination $targetExe -Force -ErrorAction SilentlyContinue
    }
    throw
}
