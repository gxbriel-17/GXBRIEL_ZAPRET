param(
    [Parameter(Mandatory = $true)]
    [string]$ExePath,

    [string]$ReportPath = "$env:TEMP\GX_STAGEB_LIVE_REPORT.json",

    [int]$StartupWaitSeconds = 15
)

$ErrorActionPreference = "Stop"

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-WinwsProcesses {
    Get-CimInstance Win32_Process |
        Where-Object { $_.Name -match '^winws2?\.exe$' } |
        Select-Object ProcessId, Name, CommandLine
}

function Snapshot-State {
    param([string]$Label)
    $winws = @(Get-WinwsProcesses)
    [ordered]@{
        label = $Label
        timestamp = (Get-Date).ToString("o")
        gxProcesses = @(Get-Process GXBRIEL_ZAPRET -ErrorAction SilentlyContinue | Select-Object Id, MainWindowTitle, Path)
        winwsProcesses = $winws
        runtimeListArgsOk = ($winws.Count -gt 0 -and ($winws | Where-Object {
            $_.CommandLine -match '\\runtime\\lists\\' -and
            $_.CommandLine -notmatch '\\profiles\\lists\\' -and
            $_.CommandLine -notmatch '\\!VS_MY_PROJECT\\'
        }).Count -eq $winws.Count)
        visibleMainWindowCount = @(
            Get-Process GXBRIEL_ZAPRET -ErrorAction SilentlyContinue |
                Where-Object { -not [string]::IsNullOrWhiteSpace($_.MainWindowTitle) }
        ).Count
    }
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "EXE not found: $ExePath"
}

$result = [ordered]@{
    startedAt = (Get-Date).ToString("o")
    exePath = (Resolve-Path -LiteralPath $ExePath).Path
    isAdmin = Test-Admin
    checks = @()
    notes = @()
}

if (-not $result.isAdmin) {
    $result.notes += "Run this script from an elevated PowerShell session to validate WinDivert/winws process state."
}

$result.checks += Snapshot-State "before"

# Start hidden/tray path. The app should not show the main window.
$proc = Start-Process -FilePath $ExePath -ArgumentList "--tray --force" -PassThru -WindowStyle Hidden
Start-Sleep -Seconds $StartupWaitSeconds

$result.checks += Snapshot-State "after-tray-start"

# Toggle/start-stop reliability is validated externally by inspecting whether repeated starts leave
# the process state usable and command lines rooted in ProgramData runtime lists.
try {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
} catch { }
Start-Sleep -Seconds 2

$result.checks += Snapshot-State "after-exit"
$result.finishedAt = (Get-Date).ToString("o")

$json = $result | ConvertTo-Json -Depth 8
Set-Content -LiteralPath $ReportPath -Value $json -Encoding UTF8
Write-Output $json
