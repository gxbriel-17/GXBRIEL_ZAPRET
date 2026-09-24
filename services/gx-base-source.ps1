param(
    [string]$RootPath = (Split-Path -Parent $PSScriptRoot),
    [switch]$SkipListUpdate,
    [switch]$SkipTests,
    [switch]$NoServiceInstall,
    [switch]$MaintenanceOnly,
    [switch]$CheckOnly,
    [switch]$RestoreOnly,
    [switch]$RepairOnly,
    [switch]$UninstallOnly,
    [switch]$DeepSearch,
    [switch]$AssumeYes
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$script:AssumeYes = $AssumeYes.IsPresent
$script:MaintenanceTaskName = "GXBRIEL_ZAPRET Обслуживание"
$script:AutostartTaskName = "GXBRIEL_ZAPRET_Autostart"
$script:ManagedHostsStartMarker = "# >>> GXBRIEL DISCORD VOICE HOSTS >>>"
$script:ManagedHostsEndMarker = "# <<< GXBRIEL DISCORD VOICE HOSTS <<<"
$script:ConfigArgsCache = @{}
$script:LogPanelOpen = $false
$script:LogPanelWidth = 0
$script:ProgressTotalSteps = 0
$script:ProgressCurrentStep = 0
$script:ProgressCurrentStage = ""

try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
}
catch {
}

$script:GxThemeApplied = $false

function Set-GxConsoleTheme {
    param([switch]$Clear)

    if ($script:GxThemeApplied -and -not $Clear) {
        return
    }

    $script:GxThemeApplied = $true

    try {
        [Console]::BackgroundColor = [ConsoleColor]::Black
        [Console]::ForegroundColor = [ConsoleColor]::Gray
    }
    catch {
    }

    if ($env:WT_SESSION) {
        try {
            $esc = [char]27
            $st = "$esc\"
            $palette = [ordered]@{
                0  = "#25292a"
                1  = "#f24840"
                2  = "#629655"
                3  = "#b68800"
                4  = "#2075c7"
                5  = "#797fd4"
                6  = "#15968d"
                7  = "#d2d8d9"
                8  = "#25292a"
                9  = "#f24840"
                10 = "#629655"
                11 = "#b68800"
                12 = "#2075c7"
                13 = "#797fd4"
                14 = "#15968d"
                15 = "#d2d8d9"
            }

            foreach ($entry in $palette.GetEnumerator()) {
                Write-Host -NoNewline ("{0}]4;{1};{2}{3}" -f $esc, $entry.Key, $entry.Value, $st)
            }

            Write-Host -NoNewline ("{0}]10;{1}{2}" -f $esc, "#d2d8d9", $st)
            Write-Host -NoNewline ("{0}]11;{1}{2}" -f $esc, "#3d3f41", $st)
            Write-Host -NoNewline ("{0}]12;{1}{2}" -f $esc, "#708284", $st)
        }
        catch {
        }
    }

    if ($Clear) {
        try {
            Clear-Host
        }
        catch {
        }
    }
}

function Get-GxViewportWidth {
    param(
        [int]$MinWidth = 76,
        [int]$MaxWidth = 112
    )

    $width = 96
    try {
        $width = [int]$Host.UI.RawUI.WindowSize.Width
    }
    catch {
    }

    if ($width -lt 40) {
        $width = 96
    }

    return [Math]::Max($MinWidth, [Math]::Min($MaxWidth, $width - 2))
}

function Get-GxInnerWidth {
    param([int]$Width = (Get-GxViewportWidth))

    return [Math]::Max(24, ($Width - 4))
}

function Format-GxFitText {
    param(
        [string]$Text,
        [int]$Width = (Get-GxInnerWidth)
    )

    if ($null -eq $Text) {
        return ""
    }

    $value = [string]$Text
    if ($value.Length -le $Width) {
        return $value
    }

    if ($Width -le 3) {
        return $value.Substring(0, [Math]::Max(0, $Width))
    }

    return ("{0}..." -f $value.Substring(0, $Width - 3))
}

function Get-GxProgressBar {
    param(
        [int]$Percent,
        [int]$Width = 28
    )

    $safePercent = [Math]::Max(0, [Math]::Min(100, $Percent))
    $filled = [Math]::Min($Width, [int][Math]::Round(($safePercent / 100.0) * $Width))
    return (("■" * $filled) + ("·" * [Math]::Max(0, $Width - $filled)))
}

function Get-GxBadgeColor {
    param(
        [string]$Badge,
        [string]$DefaultColor = "Gray"
    )

    switch -Regex (([string]$Badge).ToUpperInvariant()) {
        'OK|WORK|PASS' { return "Green" }
        'WARN|ПРЕДУПРЕЖДЕНИЕ|DEGRADED|PARTIAL' { return "Yellow" }
        'FAIL|ERROR|ОШИБКА|BROKEN' { return "Red" }
        'STEP|NET|RTC|ПРОБА|PROBE|STATUS' { return "Cyan" }
        'INFO|ИНФО' { return "DarkGray" }
        default { return $DefaultColor }
    }
}

function Open-GxPanel {
    param(
        [string]$Title,
        [string]$Color = "DarkCyan"
    )

    $width = Get-GxViewportWidth
    $script:LogPanelWidth = $width
    $prefix = "┌─ $Title "
    $trailLength = [Math]::Max(0, $width - $prefix.Length - 1)
    Write-Host ""
    Write-Host ($prefix + ("─" * $trailLength) + "┐") -ForegroundColor $Color
}

function Close-GxPanelFrame {
    param([string]$Color = "DarkGray")

    $width = if ($script:LogPanelWidth -gt 0) { $script:LogPanelWidth } else { Get-GxViewportWidth }
    Write-Host ("└" + ("─" * [Math]::Max(0, $width - 2)) + "┘") -ForegroundColor $Color
}

function Close-LogPanel {
    if ($script:LogPanelOpen) {
        Close-GxPanelFrame -Color DarkGray
        $script:LogPanelOpen = $false
    }
}

function Ensure-LogPanel {
    if (-not $script:LogPanelOpen) {
        Open-GxPanel -Title "LIVE LOG" -Color DarkGray
        $script:LogPanelOpen = $true
    }
}

function Write-LogPanelLine {
    param(
        [string]$Text,
        [string]$Color = "Gray"
    )

    Ensure-LogPanel
    $innerWidth = Get-GxInnerWidth -Width $(if ($script:LogPanelWidth -gt 0) { $script:LogPanelWidth } else { Get-GxViewportWidth })
    if ([string]$Text -match '^\[(?<badge>[^\]]+)\]\s*(?<rest>.*)$') {
        $badgeText = "[{0}]" -f $Matches.badge
        $restText = [string]$Matches.rest
        $badgeColor = Get-GxBadgeColor -Badge $Matches.badge -DefaultColor $Color
        $badgeWidth = [Math]::Min(14, [Math]::Max(7, $badgeText.Length))
        $availableWidth = [Math]::Max(8, $innerWidth - $badgeWidth - 1)
        Write-Host -NoNewline "│ " -ForegroundColor DarkGray
        Write-Host -NoNewline ($badgeText.PadRight($badgeWidth)) -ForegroundColor $badgeColor
        Write-Host (" {0}" -f (Format-GxFitText -Text $restText -Width $availableWidth)) -ForegroundColor $Color
        return
    }

    Write-Host ("│ {0}" -f (Format-GxFitText -Text $Text -Width $innerWidth)) -ForegroundColor $Color
}

function Initialize-ScenarioProgress {
    param(
        [string]$Scenario,
        [int]$TotalSteps
    )

    $script:ProgressCurrentStep = 0
    $script:ProgressCurrentStage = $Scenario
    $script:ProgressTotalSteps = [Math]::Max(1, $TotalSteps)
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
    $percent = [int][Math]::Round(($script:ProgressCurrentStep / [double]$script:ProgressTotalSteps) * 100)
    $bar = Get-GxProgressBar -Percent $percent -Width 28

    Close-LogPanel
    Open-GxPanel -Title "STATUS" -Color DarkCyan
    Write-Host ("│ {0}" -f (Format-GxFitText -Text ("STEP     [{0}/{1}]  {2}" -f $script:ProgressCurrentStep, $script:ProgressTotalSteps, $Stage) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor Cyan
    if (-not [string]::IsNullOrWhiteSpace($Detail)) {
        Write-Host ("│ {0}" -f (Format-GxFitText -Text ("DETAIL   {0}" -f $Detail) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor Gray
    }
    Write-Host ("│ {0}" -f (Format-GxFitText -Text ("PROGRESS [{0}] {1}%" -f $bar, $percent) -Width (Get-GxInnerWidth -Width $script:LogPanelWidth))) -ForegroundColor DarkCyan
    Close-GxPanelFrame -Color DarkCyan
}

function Write-Title {
    param([string]$Text)
    Close-LogPanel
    Write-Host ""
    Write-Host ("{0}" -f $Text) -ForegroundColor White
    Write-Host ("{0}" -f ("─" * [Math]::Min((Get-GxViewportWidth), [Math]::Max(24, $Text.Length + 8)))) -ForegroundColor DarkCyan
}

function Show-Banner {
    $bannerWidth = Get-GxViewportWidth
    $bannerLine = ("─" * ($bannerWidth - 2))
    $titleText = "GXBRIEL_ZAPRET"
    $subtitleText = "realtime-safe runtime manager"
    $titlePad = [Math]::Max(0, $bannerWidth - 4 - $titleText.Length)
    $subtitlePad = [Math]::Max(0, $bannerWidth - 4 - $subtitleText.Length)

    Write-Host ""
    Write-Host ("┌{0}┐" -f $bannerLine) -ForegroundColor DarkCyan
    Write-Host ("│ {0}{1} │" -f $titleText, (" " * $titlePad)) -ForegroundColor White
    Write-Host ("│ {0}{1} │" -f $subtitleText, (" " * $subtitlePad)) -ForegroundColor Gray
    Write-Host ("└{0}┘" -f $bannerLine) -ForegroundColor DarkCyan
}

function Write-Info {
    param([string]$Text)
    Write-LogPanelLine -Text ("[INFO] {0}" -f $Text) -Color Gray
}

function Write-Ok {
    param([string]$Text)
    Write-LogPanelLine -Text ("[OK] {0}" -f $Text) -Color Green
}

function Write-Warn {
    param([string]$Text)
    Write-LogPanelLine -Text ("[WARN] {0}" -f $Text) -Color Yellow
}

function Write-Fail {
    param([string]$Text)
    Write-LogPanelLine -Text ("[FAIL] {0}" -f $Text) -Color Red
}

function Get-StatusDisplayText {
    param([string]$Status)

    switch ($Status) {
        "OK" { return "OK" }
        "FAIL" { return "СБОЙ" }
        "UNSUPPORTED" { return "Н/Д" }
        default { return $Status }
    }
}

function Get-PhaseDisplayName {
    param([string]$Phase)

    switch ($Phase) {
        "cache" { return "кэш предыдущего конфига" }
        "skipped" { return "тесты пропущены" }
        "full" { return "полная проверка" }
        default { return $Phase }
    }
}

function Test-ResultHealthFull {
    param([object]$Result)

    if ($null -eq $Result) {
        return $false
    }

    $overallStatus = [string](Get-ObjectPropertyValue -InputObject $Result -Name "overall_status" -Default "")
    $healthFull = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "health_full" -Default $false)
    $healthOk = [bool](Get-ObjectPropertyValue -InputObject $Result -Name "health_ok" -Default $false)

    return ($healthFull -or $healthOk -or ($overallStatus -eq "WORK") -or ($overallStatus -eq "FULLY_WORKING"))
}

function Compare-PostCheckQuality {
    param(
        [object]$Candidate,
        [object]$Baseline
    )

    if ($null -eq $Candidate) { return -1 }
    if ($null -eq $Baseline) { return 1 }

    foreach ($pair in @(
            @{ candidate = [int](Test-ResultHealthFull -Result $Candidate); baseline = [int](Test-ResultHealthFull -Result $Baseline) },
            @{ candidate = [int](Get-ObjectPropertyValue -InputObject $Candidate -Name "health_ok" -Default 0); baseline = [int](Get-ObjectPropertyValue -InputObject $Baseline -Name "health_ok" -Default 0) },
            @{ candidate = [int](Get-ObjectPropertyValue -InputObject $Candidate -Name "critical_targets_passed" -Default 0); baseline = [int](Get-ObjectPropertyValue -InputObject $Baseline -Name "critical_targets_passed" -Default 0) },
            @{ candidate = [int](Get-ObjectPropertyValue -InputObject $Candidate -Name "passed_targets" -Default 0); baseline = [int](Get-ObjectPropertyValue -InputObject $Baseline -Name "passed_targets" -Default 0) }
        )) {
        $candidateValue = [int]$pair.candidate
        $baselineValue = [int]$pair.baseline

        if ($candidateValue -gt $baselineValue) { return 1 }
        if ($candidateValue -lt $baselineValue) { return -1 }
    }

    foreach ($property in @("confidence_score")) {
        $candidateValue = Get-ObjectPropertyValue -InputObject $Candidate -Name $property -Default 0
        $baselineValue = Get-ObjectPropertyValue -InputObject $Baseline -Name $property -Default 0

        if ([int]$candidateValue -gt [int]$baselineValue) { return 1 }
        if ([int]$candidateValue -lt [int]$baselineValue) { return -1 }
    }

    return 0
}

function Prompt-YesNo {
    param(
        [string]$Question,
        [bool]$DefaultYes = $true
    )

    $suffix = if ($DefaultYes) { "[Y/n]" } else { "[y/N]" }
    if ($script:AssumeYes) {
        return $DefaultYes
    }

    $answer = Read-Host "$Question $suffix"
    if ([string]::IsNullOrWhiteSpace($answer)) {
        return $DefaultYes
    }

    switch -Regex ($answer.Trim().ToLowerInvariant()) {
        '^(y|yes|д|да)$' { return $true }
        '^(n|no|н|нет)$' { return $false }
        default { return $DefaultYes }
    }
}

function Assert-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Запустите GXBRIEL_ZAPRET.cmd от имени администратора."
    }
}

function Resolve-FullLiteralPath {
    param([string]$Path)

    if ($null -eq $Path) {
        throw "Путь не задан."
    }

    $cleanPath = $Path.Trim().Trim('"')
    $cleanPath = $cleanPath.TrimEnd([char]0)
    if ([string]::IsNullOrWhiteSpace($cleanPath)) {
        throw "Путь пустой."
    }

    try {
        $fullPath = [System.IO.Path]::GetFullPath($cleanPath)
    }
    catch {
        throw "Некорректный путь '$Path': $($_.Exception.Message)"
    }

    if (-not (Test-Path -LiteralPath $fullPath)) {
        throw "Путь не найден: $fullPath"
    }

    return (Get-Item -LiteralPath $fullPath).FullName
}

function Resolve-GxListsPath {
    param([string]$BundlePath)

    $profilesLists = Join-Path $BundlePath "profiles\lists"
    if (Test-Path -LiteralPath $profilesLists) {
        return $profilesLists
    }

    $legacyLists = Join-Path $BundlePath "lists"
    if (Test-Path -LiteralPath $legacyLists) {
        return $legacyLists
    }

    throw "Не найдена папка списков: profiles\lists или lists"
}

function Resolve-BundlePath {
    param([string]$BasePath)

    $base = Resolve-FullLiteralPath -Path $BasePath
    $candidates = New-Object System.Collections.Generic.List[string]

    $probe = {
        param([string]$CandidatePath)

        if (
            (Test-Path -LiteralPath (Join-Path $CandidatePath "service.bat")) -and
            (Test-Path -LiteralPath (Join-Path $CandidatePath "core\winws.exe")) -and
            (Test-Path -LiteralPath (Join-Path $CandidatePath "profiles\lists")) -and
            (Test-Path -LiteralPath (Join-Path $CandidatePath "profiles"))
        ) {
            [void]$candidates.Add((Get-Item -LiteralPath $CandidatePath).FullName)
        }
    }

    & $probe $base

    Get-ChildItem -LiteralPath $base -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        & $probe $_.FullName
    }

    if ($candidates.Count -eq 0) {
        throw "Не удалось найти рабочий пакет GXBRIEL_ZAPRET внутри $BasePath"
    }

    $selected = $candidates |
    Sort-Object @{
        Expression = {
            ($_ -split '[\\/]').Count
        }
        Descending = $false
    }, @{
        Expression = { (Get-Item -LiteralPath $_).LastWriteTimeUtc }
        Descending = $true
    } |
    Select-Object -First 1

    return (Get-Item -LiteralPath $selected).FullName
}

function New-RuntimeLayout {
    param([string]$BasePath)

    $dataRoot = $BasePath
    $logsPath = Join-Path $BasePath "logs"
    $statePath = Join-Path $BasePath "config"
    $tempPath = Join-Path $BasePath "temp"
    $backupsPath = Join-Path $tempPath "backups"

    foreach ($path in @($logsPath, $statePath, $tempPath, $backupsPath)) {
        if (-not (Test-Path -LiteralPath $path)) {
            [void](New-Item -ItemType Directory -Path $path -Force)
        }
    }

    $stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss-fff"
    $logPath = Join-Path $logsPath "install_$stamp-$PID.log"

    return [PSCustomObject]@{
        DataRoot    = $dataRoot
        LogsPath    = $logsPath
        StatePath   = $statePath
        BackupsPath = $backupsPath
        LogPath     = $logPath
    }
}

function Add-LogLine {
    param(
        [string]$LogPath,
        [string]$Text
    )

    if ([string]::IsNullOrWhiteSpace($LogPath)) {
        return
    }

    $directory = Split-Path -Parent $LogPath
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        [System.IO.Directory]::CreateDirectory($directory) | Out-Null
    }

    $line = if ($null -eq $Text) { "" } else { [string]$Text }
    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($line + [Environment]::NewLine)
    $lastError = $null

    for ($attempt = 0; $attempt -lt 8; $attempt++) {
        try {
            $stream = [System.IO.FileStream]::new(
                $LogPath,
                [System.IO.FileMode]::Append,
                [System.IO.FileAccess]::Write,
                [System.IO.FileShare]::ReadWrite
            )
            try {
                $stream.Write($bytes, 0, $bytes.Length)
            }
            finally {
                $stream.Dispose()
            }
            return
        }
        catch {
            $lastError = $_
            Start-Sleep -Milliseconds ([Math]::Min(300, 35 * ($attempt + 1)))
        }
    }

    Write-Warning ("Не удалось записать строку лога: {0}" -f $lastError.Exception.Message)
}

function Read-JsonFile {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }

    $raw = Get-Content -LiteralPath $Path -Raw -ErrorAction SilentlyContinue
    if ([string]::IsNullOrWhiteSpace($raw)) {
        return $null
    }

    try {
        return $raw | ConvertFrom-Json
    }
    catch {
        return $null
    }
}

function Get-ObjectPropertyValue {
    param(
        [object]$InputObject,
        [string]$Name,
        $Default = $null
    )

    if ($null -eq $InputObject) {
        return $Default
    }

    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) {
        return $Default
    }

    return $property.Value
}

function Write-JsonFile {
    param(
        [string]$Path,
        [object]$Payload
    )

    $json = $Payload | ConvertTo-Json -Depth 8
    $directoryPath = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directoryPath) -and -not (Test-Path -LiteralPath $directoryPath)) {
        [void](New-Item -ItemType Directory -Path $directoryPath -Force)
    }

    $encoding = [System.Text.UTF8Encoding]::new($true)
    $lastError = $null
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        try {
            $fileStream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite)
            try {
                $writer = New-Object System.IO.StreamWriter($fileStream, $encoding)
                try {
                    $writer.Write($json)
                    $writer.Flush()
                }
                finally {
                    $writer.Dispose()
                }
            }
            finally {
                $fileStream.Dispose()
            }
            return
        }
        catch {
            $lastError = $_.Exception
            Start-Sleep -Milliseconds (60 * $attempt)
        }
    }

    if ($lastError) {
        throw $lastError
    }
}

function Get-CurlPath {
    param([string]$BundlePath)

    $systemCurl = Get-Command "curl.exe" -ErrorAction SilentlyContinue
    if ($systemCurl) {
        return $systemCurl.Source
    }

    $bundledCurl = Join-Path $BundlePath "core\cygwin\usr\local\bin\curl.exe"
    if (Test-Path -LiteralPath $bundledCurl) {
        return $bundledCurl
    }

    $legacyCurl = Join-Path $BundlePath "bin\cygwin\usr\local\bin\curl.exe"
    if (Test-Path -LiteralPath $legacyCurl) {
        return $legacyCurl
    }

    throw "Не найден curl.exe ни в PATH, ни во встроенных инструментах."
}

function Stop-ProcessIfExists {
    param([string]$Name)

    Get-Process -Name $Name -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Stop-ServiceIfExists {
    param(
        [string]$Name,
        [int]$TimeoutSeconds = 3
    )

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if (-not $service) {
        return $false
    }

    try {
        if ($service.Status -ne "Stopped") {
            $service.Stop()
            $service.WaitForStatus(
                [System.ServiceProcess.ServiceControllerStatus]::Stopped,
                [TimeSpan]::FromSeconds([Math]::Max(1, $TimeoutSeconds))
            )
        }
    }
    catch {
    }

    return $true
}

function Remove-ServiceIfExists {
    param([string]$Name)

    $service = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if (-not $service) {
        return
    }

    try {
        if ($service.Status -ne "Stopped") {
            Stop-Service -Name $Name -Force -ErrorAction SilentlyContinue
        }
    }
    catch {
    }

    & sc.exe delete $Name *> $null

    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 250
        if (-not (Get-Service -Name $Name -ErrorAction SilentlyContinue)) {
            break
        }
    }
}

function Reset-BypassState {
    Stop-ProcessIfExists -Name "winws"
    Stop-ProcessIfExists -Name "goodbyedpi"
    Start-Sleep -Milliseconds 400

    foreach ($serviceName in @("zapret", "WinDivert", "WinDivert14", "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2")) {
        [void](Stop-ServiceIfExists -Name $serviceName)
    }
}

function Invoke-PreTestSanitization {
    param(
        [string]$LogPath = "",
        [switch]$ResetWinsock
    )

    $stoppedServices = New-Object System.Collections.Generic.List[string]
    $stoppedProcesses = New-Object System.Collections.Generic.List[string]

    # WinDivert cannot stop while winws still owns the driver handle.
    foreach ($processName in @(
            "winws",
            "goodbyedpi"
        )) {
        if (@(Get-Process -Name $processName -ErrorAction SilentlyContinue).Count -gt 0) {
            Stop-ProcessIfExists -Name $processName
            [void]$stoppedProcesses.Add($processName)
        }
    }

    $processDeadline = (Get-Date).AddSeconds(3)
    do {
        $remainingBypassProcesses = @(Get-Process -Name "winws", "goodbyedpi" -ErrorAction SilentlyContinue)
        if ($remainingBypassProcesses.Count -eq 0) {
            break
        }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $processDeadline)

    foreach ($serviceName in @(
            "zapret",
            "WinDivert",
            "WinDivert14",
            "GoodbyeDPI",
            "discordfix_zapret"
        )) {
        if (Stop-ServiceIfExists -Name $serviceName -TimeoutSeconds 3) {
            [void]$stoppedServices.Add($serviceName)
        }
    }

    try {
        ipconfig /flushdns *> $null
    }
    catch {
    }

    $winsockResetApplied = $false
    if ($ResetWinsock) {
        try {
            netsh winsock reset *> $null
            $winsockResetApplied = $true
        }
        catch {
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($LogPath)) {
        Add-LogLine -LogPath $LogPath -Text ("PRETEST SANITIZE: services={0}; processes={1}; dns=flushed; winsock={2}" -f (@($stoppedServices).Count), (@($stoppedProcesses).Count), $(if ($winsockResetApplied) { "reset" } else { "skipped" }))
    }

    Start-Sleep -Seconds 1

    return [PSCustomObject]@{
        stopped_services  = @($stoppedServices)
        stopped_processes = @($stoppedProcesses)
        dns_flushed       = $true
        winsock_reset     = $winsockResetApplied
    }
}

function Enable-TcpTimestamps {
    & netsh interface tcp set global timestamps=enabled *> $null
}

function Update-TextFileFromUrl {
    param(
        [string]$Url,
        [string]$Destination,
        [int]$MinBytes,
        [string]$Label
    )

    $tempPath = "$Destination.new"
    try {
        Invoke-WebRequest -Uri $Url -OutFile $tempPath -UseBasicParsing -TimeoutSec 40 | Out-Null
        $item = Get-Item -LiteralPath $tempPath
        if ($item.Length -lt $MinBytes) {
            throw ("{0} download is too small ({1} bytes)." -f $Label, $item.Length)
        }

        Move-Item -LiteralPath $tempPath -Destination $Destination -Force
        Write-Ok ("Файл обновлен: {0}" -f $Label)
        return $true
    }
    catch {
        if (Test-Path -LiteralPath $tempPath) {
            Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue
        }
        Write-Warn ("Не удалось обновить {0}: {1}" -f $Label, $_.Exception.Message)
        return $false
    }
}

function Get-SelectedListNames {
    param([string]$BundlePath)

    $selectedPath = Join-Path (Resolve-GxListsPath -BundlePath $BundlePath) "selected.txt"
    if (-not (Test-Path -LiteralPath $selectedPath)) {
        throw "Не найден selected.txt: $selectedPath"
    }

    return Get-Content -LiteralPath $selectedPath |
    ForEach-Object { $_.Trim() } |
    Where-Object { $_ -and -not $_.StartsWith("#") -and -not $_.StartsWith(";") }
}

function Rebuild-UltimateList {
    param([string]$BundlePath)

    $listsPath = Resolve-GxListsPath -BundlePath $BundlePath
    $ultimatePath = Join-Path $listsPath "list-ultimate.txt"
    $selectedNames = Get-SelectedListNames -BundlePath $BundlePath

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $merged = New-Object System.Collections.Generic.List[string]
    $usedLists = New-Object System.Collections.Generic.List[string]

    foreach ($listName in $selectedNames) {
        $sourcePath = Join-Path $listsPath $listName
        if (-not (Test-Path -LiteralPath $sourcePath)) {
            Write-Warn ("Не найден список из selected.txt: {0}" -f $listName)
            continue
        }

        [void]$usedLists.Add($listName)

        foreach ($rawLine in (Get-Content -LiteralPath $sourcePath)) {
            $entry = $rawLine.Trim().ToLowerInvariant()
            if ([string]::IsNullOrWhiteSpace($entry)) { continue }
            if ($entry.StartsWith("#") -or $entry.StartsWith(";")) { continue }

            if ($seen.Add($entry)) {
                [void]$merged.Add($entry)
            }
        }
    }

    Set-Content -LiteralPath $ultimatePath -Value $merged -Encoding UTF8
    Write-Ok ("list-ultimate.txt пересобран из selected.txt ({0} списков, {1} записей)." -f $usedLists.Count, $merged.Count)

    return [PSCustomObject]@{
        SelectedLists     = @($usedLists)
        SelectedListCount = $usedLists.Count
        UltimateEntries   = $merged.Count
        UltimatePath      = $ultimatePath
    }
}

function Get-ListFileState {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return [PSCustomObject]@{
            path       = $Path
            exists     = $false
            bytes      = 0
            last_write = $null
        }
    }

    $item = Get-Item -LiteralPath $Path
    return [PSCustomObject]@{
        path       = $item.FullName
        exists     = $true
        bytes      = $item.Length
        last_write = $item.LastWriteTime.ToString("s")
    }
}

function Get-ListManifest {
    param(
        [string]$BundlePath,
        [object]$RebuildResult
    )

    $listsPath = Resolve-GxListsPath -BundlePath $BundlePath
    return [PSCustomObject]@{
        selected_txt          = Get-ListFileState -Path (Join-Path $listsPath "selected.txt")
        list_ultimate         = Get-ListFileState -Path (Join-Path $listsPath "list-ultimate.txt")
        list_community        = Get-ListFileState -Path (Join-Path $listsPath "list-community.txt")
        ipset_russia          = Get-ListFileState -Path (Join-Path $listsPath "ipset-russia.txt")
        ipset_discord         = Get-ListFileState -Path (Join-Path $listsPath "ipset-discord.txt")
        selected_lists        = if ($RebuildResult) { @($RebuildResult.SelectedLists) } else { @() }
        selected_list_count   = if ($RebuildResult) { $RebuildResult.SelectedListCount } else { 0 }
        list_ultimate_entries = if ($RebuildResult) { $RebuildResult.UltimateEntries } else { 0 }
    }
}

function Update-CoreLists {
    param([string]$BundlePath)

    $listsPath = Resolve-GxListsPath -BundlePath $BundlePath
    $selectedNames = @(Get-SelectedListNames -BundlePath $BundlePath)
    $ipsetRussiaPath = Join-Path $listsPath "ipset-russia.txt"
    $ipsetRussiaUpdated = if (Test-Path -LiteralPath $ipsetRussiaPath) {
        Update-TextFileFromUrl -Url "https://antifilter.download/list/ipsum.lst" -Destination $ipsetRussiaPath -MinBytes 1000 -Label "ipset-russia.txt"
    }
    else {
        $false
    }
    Write-Info "Использую встроенный ipset-discord.txt как активный Discord IP-набор."
    $communityUpdated = if ($selectedNames -contains "list-community.txt") {
        Update-TextFileFromUrl -Url "https://antifilter.download/list/domains.lst" -Destination (Join-Path $listsPath "list-community.txt") -MinBytes 1000 -Label "list-community.txt"
    }
    else {
        $false
    }
    $rebuildResult = Rebuild-UltimateList -BundlePath $BundlePath
    $manifest = Get-ListManifest -BundlePath $BundlePath -RebuildResult $rebuildResult

    Write-Info ("В list-ultimate.txt загружено списков: {0}" -f $rebuildResult.SelectedListCount)

    return [PSCustomObject]@{
        ipset_russia_updated   = $ipsetRussiaUpdated
        ipset_discord_updated  = $false
        ipset_discord_source   = "bundled"
        list_community_updated = $communityUpdated
        rebuild                = $rebuildResult
        manifest               = $manifest
    }
}

function Ensure-DiscordVoiceHosts {
    param([string]$BackupDir)

    $hostsPath = Join-Path $env:SystemRoot "System32\drivers\etc\hosts"
    $current = if (Test-Path -LiteralPath $hostsPath) { [System.IO.File]::ReadAllText($hostsPath) } else { "" }
    $hasManagedBlock = $current.Contains($script:ManagedHostsStartMarker)
    $hasLegacyEntries = [regex]::IsMatch($current, '(?im)^\s*66\.22\.(?:19[6-9]|20\d|21[0-5])\.0\s+voice\.discord\.com(?:\s+#.*)?\s*$')

    if (($hasManagedBlock -or $hasLegacyEntries) -and -not [string]::IsNullOrWhiteSpace($BackupDir)) {
        if (-not (Test-Path -LiteralPath $BackupDir -PathType Container)) {
            [void][System.IO.Directory]::CreateDirectory($BackupDir)
        }
        $stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
        $backupPath = Join-Path $BackupDir "hosts_$stamp.bak"
        [System.IO.File]::WriteAllText($backupPath, $current, [System.Text.UTF8Encoding]::new($false))
    }

    $removed = Remove-DiscordVoiceHosts -Quiet
    if ($removed) {
        Write-Ok "Удалены устаревшие статические Discord Voice записи из hosts."
    }
    else {
        Write-Info "Discord Voice использует системный DNS без статических hosts-записей."
    }

    return [PSCustomObject]@{
        updated     = $removed
        source      = "system DNS"
        entry_count = 0
        hosts_path  = $hostsPath
    }
}

function Test-DiscordVoiceHostsApplied {
    $hostsPath = Join-Path $env:SystemRoot "System32\drivers\etc\hosts"
    if (-not (Test-Path -LiteralPath $hostsPath)) {
        return $false
    }

    $content = [System.IO.File]::ReadAllText($hostsPath)
    return $content.Contains("GXBRIEL DISCORD VOICE HOSTS")
}

function Remove-DiscordVoiceHosts {
    param([switch]$Quiet)

    $hostsPath = Join-Path $env:SystemRoot "System32\drivers\etc\hosts"
    if (-not (Test-Path -LiteralPath $hostsPath)) {
        if (-not $Quiet) {
            Write-Warn "Файл hosts не найден, блок Discord voice не удален."
        }
        return $false
    }

    $current = [System.IO.File]::ReadAllText($hostsPath)
    $normalized = ($current -replace "`r`n", "`n")
    $escapedStartMarker = [regex]::Escape($script:ManagedHostsStartMarker)
    $escapedEndMarker = [regex]::Escape($script:ManagedHostsEndMarker)
    $pattern = "(?ms)^$escapedStartMarker.*?^$escapedEndMarker\s*"
    $updated = [regex]::Replace($normalized, $pattern, "")
    $legacyPattern = '(?im)^\s*66\.22\.(?:19[6-9]|20\d|21[0-5])\.0\s+voice\.discord\.com(?:\s+#.*)?\s*\n?'
    $updated = [regex]::Replace($updated, $legacyPattern, "").TrimEnd("`n")

    if ($updated -eq $normalized) {
        if (-not $Quiet) {
            Write-Info "Блок Discord voice в hosts уже отсутствовал."
        }
        return $false
    }

    [System.IO.File]::WriteAllText($hostsPath, $updated.Replace("`n", "`r`n"), [System.Text.UTF8Encoding]::new($false))
    ipconfig /flushdns *> $null

    if (-not $Quiet) {
        Write-Ok "Блок Discord voice удален из hosts."
    }

    return $true
}

function Restart-ZapretServiceIfInstalled {
    $service = Get-Service -Name "zapret" -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Warn "Служба zapret не установлена, поэтому обновлены только файлы."
        return
    }

    try {
        Restart-Service -Name "zapret" -Force -ErrorAction Stop
        Write-Ok "Служба zapret перезапущена."
    }
    catch {
        Write-Warn "Не удалось перезапустить службу zapret: $($_.Exception.Message)"
    }
}

function Register-MaintenanceTasks {
    param([string]$ProjectRoot)

    try {
        $scriptPath = Join-Path $ProjectRoot "tools\universal-installer.ps1"
        $actionArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$scriptPath`" -RootPath `"$ProjectRoot`" -MaintenanceOnly -AssumeYes"
        $action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $actionArgs
        $triggers = @(
            (New-ScheduledTaskTrigger -AtLogOn),
            (New-ScheduledTaskTrigger -Daily -At 12:00)
        )

        Register-ScheduledTask -TaskName $script:MaintenanceTaskName -Action $action -Trigger $triggers -RunLevel Highest -Force | Out-Null
        Write-Ok "Автообслуживание включено (при входе в систему и ежедневно)."
    }
    catch {
        Write-Warn "Не удалось зарегистрировать автообслуживание: $($_.Exception.Message)"
    }
}

function Get-MaintenanceTaskEnabled {
    try {
        $task = Get-ScheduledTask -TaskName $script:MaintenanceTaskName -ErrorAction Stop
        return ($task.State -ne "Disabled")
    }
    catch {
        return $false
    }
}

function Unregister-MaintenanceTasks {
    param([switch]$Quiet)

    try {
        Unregister-ScheduledTask -TaskName $script:MaintenanceTaskName -Confirm:$false -ErrorAction Stop | Out-Null
        if (-not $Quiet) {
            Write-Ok "Задача автообслуживания удалена."
        }
        return $true
    }
    catch {
        if (-not $Quiet) {
            Write-Info "Задача автообслуживания отсутствовала."
        }
        return $false
    }
}

function Expand-Variables {
    param(
        [string]$Text,
        $Variables
    )

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return $Text
    }

    $result = $Text
    $guard = 0

    while ($guard -lt 8) {
        $guard++
        $changed = $false

        foreach ($key in $Variables.Keys) {
            $token = "%$key%"
            if ($result -like "*$token*") {
                $result = $result.Replace($token, [string]$Variables[$key])
                $changed = $true
            }
        }

        if (-not $changed) {
            break
        }
    }

    return $result
}

function Test-IsPathLikeValue {
    param([string]$Value)

    return (
        ($Value -like "*\*") -or
        ($Value -like "*/*") -or
        ($Value -like "*:*") -or
        ($Value -like "*%~dp0*")
    )
}

function Repair-ConfigPathForBundleLayout {
    param(
        [string]$Value,
        [string]$BundlePath
    )

    if ([string]::IsNullOrWhiteSpace($Value)) {
        return $Value
    }

    $normalizedValue = $Value
    $bundleRoot = [IO.Path]::GetFullPath($BundlePath)
    $preConfigsRoot = Join-Path $bundleRoot "profiles"

    $rewriteMap = @{
        (Join-Path $preConfigsRoot "bin")   = (Join-Path $bundleRoot "core")
        (Join-Path $preConfigsRoot "lists") = (Join-Path $preConfigsRoot "lists")
        (Join-Path $preConfigsRoot "utils") = (Join-Path $bundleRoot "utils")
    }

    foreach ($sourceRoot in $rewriteMap.Keys) {
        $targetRoot = $rewriteMap[$sourceRoot]
        if ($normalizedValue.StartsWith($sourceRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            $suffix = $normalizedValue.Substring($sourceRoot.Length).TrimStart('\')
            if (Test-Path -LiteralPath $sourceRoot) {
                if ([string]::IsNullOrWhiteSpace($suffix)) {
                    return $sourceRoot
                }

                return (Join-Path $sourceRoot $suffix)
            }

            if ([string]::IsNullOrWhiteSpace($suffix)) {
                return $targetRoot
            }

            return (Join-Path $targetRoot $suffix)
        }
    }

    return $normalizedValue
}

function Get-ConfigVariables {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    $configDir = Split-Path -Parent $ConfigPath
    $defaultBinRoot = Join-Path $BundlePath "profiles\bin"
    if (-not (Test-Path -LiteralPath $defaultBinRoot)) {
        $defaultBinRoot = Join-Path $BundlePath "core"
    }
    if (-not (Test-Path -LiteralPath $defaultBinRoot)) {
        $defaultBinRoot = Join-Path $BundlePath "bin"
    }

    $defaultListsRoot = Join-Path $BundlePath "profiles\lists"
    if (-not (Test-Path -LiteralPath $defaultListsRoot)) {
        $defaultListsRoot = Join-Path $BundlePath "lists"
    }

    $gameFilterEnabled = Test-Path -LiteralPath (Join-Path $BundlePath "utils\game_filter.enabled")
    $gModeEnabled = Test-Path -LiteralPath (Join-Path $defaultBinRoot "gmode.flag")

    $vars = [ordered]@{
        BIN                   = ($defaultBinRoot.TrimEnd('\') + "\")
        LISTS                 = ($defaultListsRoot.TrimEnd('\') + "\")
        LIST_PATH             = (Join-Path $defaultListsRoot "list-ultimate.txt")
        DISCORD_IPSET_PATH    = (Join-Path $defaultListsRoot "ipset-discord.txt")
        CLOUDFLARE_IPSET_PATH = (Join-Path $defaultListsRoot "ipset-cloudflare.txt")
        RUSSIA_IPSET_PATH     = (Join-Path $defaultListsRoot "ipset-russia.txt")
        GameFilter            = if ($gameFilterEnabled) { "1024-65535" } else { "12" }
        GModeRange            = if ($gModeEnabled) { "1024-65535" } else { "0" }
    }

    foreach ($line in (Get-Content -LiteralPath $ConfigPath)) {
        if ($line -match '^\s*set\s+"?(?<name>[^=" ]+)=?(?<value>.*)"?\s*$') {
            $name = $matches["name"].Trim()
            $value = $matches["value"].Trim()
            if ([string]::IsNullOrWhiteSpace($name)) {
                continue
            }

            $value = $value.Trim('"')
            $value = $value.Replace("%~dp0", ($configDir + "\"))
            $value = Expand-Variables -Text $value -Variables $vars

            if (Test-IsPathLikeValue -Value $value) {
                $hadTrailingSlash = $value -match '[\\/]$'
                try {
                    $value = [IO.Path]::GetFullPath($value)
                    $value = Repair-ConfigPathForBundleLayout -Value $value -BundlePath $BundlePath
                    if ($hadTrailingSlash -and -not $value.EndsWith("\")) {
                        $value += "\"
                    }
                }
                catch {
                }
            }

            $vars[$name] = $value
        }
    }

    return $vars
}

function Resolve-ConfigLaunchPath {
    param(
        [string]$Value,
        [string]$BaseDirectory,
        [string]$BundlePath
    )

    if ([string]::IsNullOrWhiteSpace($Value)) {
        return ""
    }

    $pathText = $Value.Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($pathText)) {
        return ""
    }

    if ([IO.Path]::IsPathRooted($pathText)) {
        $resolved = [IO.Path]::GetFullPath($pathText)
    }
    else {
        $resolved = [IO.Path]::GetFullPath((Join-Path $BaseDirectory $pathText))
    }

    return (Repair-ConfigPathForBundleLayout -Value $resolved -BundlePath $BundlePath)
}

function Get-WinwsLaunchInfoFromConfig {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    $vars = Get-ConfigVariables -ConfigPath $ConfigPath -BundlePath $BundlePath
    $configDir = Split-Path -Parent $ConfigPath
    $currentDirectory = $configDir
    $captured = New-Object System.Collections.Generic.List[string]
    $capture = $false

    foreach ($rawLine in (Get-Content -LiteralPath $ConfigPath)) {
        $line = $rawLine.Trim()
        if (-not $capture) {
            $expandedLine = Expand-Variables -Text $line.Replace("%~dp0", ($configDir + "\")) -Variables $vars
            if ($expandedLine -match '^\s*(?:pushd|cd)\s+(?:/d\s+)?(?<path>.+?)\s*$') {
                $resolvedDirectory = Resolve-ConfigLaunchPath -Value $matches["path"] -BaseDirectory $currentDirectory -BundlePath $BundlePath
                if (-not [string]::IsNullOrWhiteSpace($resolvedDirectory)) {
                    $currentDirectory = $resolvedDirectory
                }
            }
        }

        if (-not $capture -and $line -match '(?i)\bstart\b.*winws\.exe') {
            $capture = $true
        }

        if ($capture) {
            if ([string]::IsNullOrWhiteSpace($line)) {
                continue
            }
            if ($line -match '^(?i)(::|rem(\s|$))') {
                continue
            }
            if ($line.EndsWith("^")) {
                [void]$captured.Add($line.Substring(0, $line.Length - 1).TrimEnd())
            }
            else {
                [void]$captured.Add($line)
                break
            }
        }
    }

    if ($captured.Count -eq 0) {
        throw "Команда запуска winws.exe не найдена в $ConfigPath"
    }

    $command = Expand-Variables -Text (($captured -join " ").Replace("%~dp0", ($configDir + "\"))) -Variables $vars
    $match = [regex]::Match($command, '(?i)(?<exe>"[^"]*winws\.exe"|[^\s"]*winws\.exe)\s*(?<args>.+)$')
    if (-not $match.Success) {
        throw "Не удалось извлечь аргументы winws.exe из $ConfigPath"
    }

    $exePath = Resolve-ConfigLaunchPath -Value $match.Groups["exe"].Value -BaseDirectory $currentDirectory -BundlePath $BundlePath
    if ([string]::IsNullOrWhiteSpace($exePath)) {
        $exePath = Join-Path $BundlePath "core\winws.exe"
    }

    $workingDirectory = $currentDirectory
    if ([string]::IsNullOrWhiteSpace($workingDirectory)) {
        $workingDirectory = Split-Path -Parent $exePath
    }

    return [PSCustomObject]@{
        Raw              = $match.Groups["args"].Value.Trim()
        ExePath          = $exePath
        WorkingDirectory = $workingDirectory
    }
}

function Get-WinwsArgsFromConfig {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    return (Get-WinwsLaunchInfoFromConfig -ConfigPath $ConfigPath -BundlePath $BundlePath).Raw
}

function Normalize-ArgumentWhitespace {
    param([string]$Text)

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return ""
    }

    return ([regex]::Replace($Text.Trim(), '\s+', ' '))
}

function Get-TextFingerprint {
    param([string]$Text)

    $bytes = [Text.Encoding]::UTF8.GetBytes($Text)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($bytes)
    }
    finally {
        $sha.Dispose()
    }

    return (($hash | ForEach-Object { $_.ToString("x2") }) -join "").Substring(0, 16)
}

function Get-CachedWinwsArgsFromConfig {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    $item = Get-Item -LiteralPath $ConfigPath
    $cacheKey = "{0}|{1}" -f $item.FullName, $item.LastWriteTimeUtc.Ticks
    if ($script:ConfigArgsCache.ContainsKey($cacheKey)) {
        return $script:ConfigArgsCache[$cacheKey]
    }

    $launchInfo = Get-WinwsLaunchInfoFromConfig -ConfigPath $item.FullName -BundlePath $BundlePath
    $rawArgs = [string]$launchInfo.Raw
    $normalizedArgs = Normalize-ArgumentWhitespace -Text $rawArgs

    $payload = [PSCustomObject]@{
        Raw              = $rawArgs
        Normalized       = $normalizedArgs
        Fingerprint      = Get-TextFingerprint -Text $normalizedArgs
        ExePath          = [string]$launchInfo.ExePath
        WorkingDirectory = [string]$launchInfo.WorkingDirectory
    }

    $script:ConfigArgsCache[$cacheKey] = $payload
    return $payload
}

function Resolve-ProfileLaunchPlan {
    param(
        [string]$BundlePath,
        [string]$ConfigPath,
        [string]$ProfileName = "",
        [string]$Mode = ""
    )

    if ([string]::IsNullOrWhiteSpace($ConfigPath) -or -not (Test-Path -LiteralPath $ConfigPath)) {
        throw "LaunchPlan: профиль не найден: $ConfigPath"
    }

    $item = Get-Item -LiteralPath $ConfigPath
    $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $item.FullName -BundlePath $BundlePath
    $argsText = [string]$argsInfo.Raw
    if ([string]::IsNullOrWhiteSpace($argsText)) {
        throw "LaunchPlan: пустые аргументы winws для $($item.FullName)"
    }

    $configText = Get-Content -LiteralPath $item.FullName -Raw -ErrorAction SilentlyContinue
    $exePath = [string]$argsInfo.ExePath
    $workingDirectory = [string]$argsInfo.WorkingDirectory
    $profileLabel = if ([string]::IsNullOrWhiteSpace($ProfileName)) { $item.BaseName } else { $ProfileName }

    return [PSCustomObject]@{
        Contract             = "GXBRIEL.LaunchPlan.v1"
        Mode                 = $Mode
        ProfileName          = $profileLabel
        ConfigPath           = $item.FullName
        ConfigBucket         = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $item.FullName
        Source               = "bat-parsed-winws"
        NativeBat            = $false
        UsesServiceBat       = ($configText -match '(?i)\bservice\.bat\b')
        UsesLoadGameFilter   = ($configText -match '(?i)\bload_game_filter\b')
        GameFilterEnabled    = (Test-Path -LiteralPath (Join-Path $BundlePath "utils\game_filter.enabled"))
        GModeEnabled         = (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exePath) "gmode.flag"))
        ExePath              = $exePath
        WorkingDirectory     = $workingDirectory
        Arguments            = $argsText
        ArgsLength           = $argsText.Length
        ArgsFingerprint      = [string]$argsInfo.Fingerprint
        ArgsHasProfilesBin   = (($exePath.IndexOf("\profiles\bin\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0) -or ($argsText.IndexOf("\profiles\bin\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0))
        ArgsHasProfilesLists = ($argsText.IndexOf("\profiles\lists\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0)
        ArgsHasCore          = ($argsText.IndexOf("\core\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0)
        TimeoutProfile       = "strict-default"
        StateWrites          = @("runtime-status.json", "last-health.json", "verified-configs.json", "verification-run.json", "events.jsonl", "move-plan.json")
    }
}

function New-ProfileLaunchPlanFromArguments {
    param(
        [string]$BundlePath,
        [string]$WinwsArguments,
        [string]$WinwsExePath = "",
        [string]$WinwsWorkingDirectory = "",
        [string]$ProfileName = "",
        [string]$ConfigPath = "",
        [string]$Mode = ""
    )

    if ([string]::IsNullOrWhiteSpace($WinwsArguments)) {
        throw "LaunchPlan: пустые аргументы winws."
    }

    $exePath = if ([string]::IsNullOrWhiteSpace($WinwsExePath)) { Join-Path $BundlePath "core\winws.exe" } else { [IO.Path]::GetFullPath($WinwsExePath) }
    $workingDirectory = if ([string]::IsNullOrWhiteSpace($WinwsWorkingDirectory)) { Split-Path -Parent $exePath } else { [IO.Path]::GetFullPath($WinwsWorkingDirectory) }

    return [PSCustomObject]@{
        Contract             = "GXBRIEL.LaunchPlan.v1"
        Mode                 = $Mode
        ProfileName          = $ProfileName
        ConfigPath           = $ConfigPath
        ConfigBucket         = if ([string]::IsNullOrWhiteSpace($ConfigPath)) { "" } else { Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $ConfigPath }
        Source               = "arguments"
        NativeBat            = $false
        UsesServiceBat       = $false
        UsesLoadGameFilter   = ($WinwsArguments -match '(?i)GameFilter|GModeRange')
        GameFilterEnabled    = (Test-Path -LiteralPath (Join-Path $BundlePath "utils\game_filter.enabled"))
        GModeEnabled         = (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exePath) "gmode.flag"))
        ExePath              = $exePath
        WorkingDirectory     = $workingDirectory
        Arguments            = $WinwsArguments
        ArgsLength           = $WinwsArguments.Length
        ArgsFingerprint      = Get-TextFingerprint -Text (Normalize-ArgumentWhitespace -Text $WinwsArguments)
        ArgsHasProfilesBin   = (($exePath.IndexOf("\profiles\bin\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0) -or ($WinwsArguments.IndexOf("\profiles\bin\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0))
        ArgsHasProfilesLists = ($WinwsArguments.IndexOf("\profiles\lists\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0)
        ArgsHasCore          = ($WinwsArguments.IndexOf("\core\", [System.StringComparison]::OrdinalIgnoreCase) -ge 0)
        TimeoutProfile       = "strict-default"
        StateWrites          = @("runtime-status.json", "last-health.json", "verified-configs.json")
    }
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

    return Start-Process -FilePath $exePath -ArgumentList $arguments -WorkingDirectory $workingDirectory -WindowStyle Minimized -PassThru
}

function New-ConfigCandidate {
    param(
        [string]$Name,
        [string]$Path,
        [int]$Priority,
        [string]$Source,
        [string]$Tier,
        [string]$WinwsArguments = "",
        [string]$ArgsFingerprint = "",
        [string]$WinwsExePath = "",
        [string]$WinwsWorkingDirectory = "",
        [string[]]$Aliases = @(),
        [int]$DuplicateCount = 0
    )

    return [PSCustomObject]@{
        Name                  = $Name
        Path                  = $Path
        Priority              = $Priority
        Source                = $Source
        Tier                  = $Tier
        WinwsArguments        = $WinwsArguments
        ArgsFingerprint       = $ArgsFingerprint
        WinwsExePath          = $WinwsExePath
        WinwsWorkingDirectory = $WinwsWorkingDirectory
        Aliases               = @($Aliases)
        DuplicateCount        = $DuplicateCount
    }
}

function Add-CandidateDirectory {
    param(
        [System.Collections.Generic.List[object]]$Items,
        [string]$DirectoryPath,
        [string]$Tier,
        [string]$Source,
        [ref]$Priority
    )

    if (-not (Test-Path -LiteralPath $DirectoryPath)) {
        return
    }

    Get-ChildItem -LiteralPath $DirectoryPath -File -Filter "*.bat" |
    Where-Object { $_.Name -ine "service.bat" } |
    Sort-Object @{
        Expression = {
            if ($_.Name -eq "UltimateFix v9.2.bat") { 0 }
            elseif ($_.Name -like "UltimateFix*") { 1 }
            elseif ($_.Name -like "general*") { 2 }
            elseif ($_.Name -like "discord*") { 3 }
            else { 4 }
        }
        Descending = $false
    }, Name |
    ForEach-Object {
        $displayName = $_.BaseName
        if ($Source -ne "primary") {
            $displayName = "{0} [{1}]" -f $_.BaseName, $Source
        }

        $order = $Priority.Value
        if ($_.Name -eq "UltimateFix v9.2.bat" -and $Tier -eq "primary") {
            $order = 1
        }

        [void]$Items.Add((New-ConfigCandidate -Name $displayName -Path $_.FullName -Priority $order -Source $Source -Tier $Tier))
        $Priority.Value++
    }
}

function Get-RawCandidateConfigs {
    param([string]$BundlePath)

    $items = New-Object System.Collections.Generic.List[object]
    $priority = 10

    Add-CandidateDirectory -Items $items -DirectoryPath (Join-Path $BundlePath "profiles") -Tier "primary" -Source "primary" -Priority ([ref]$priority)
    Add-CandidateDirectory -Items $items -DirectoryPath (Join-Path $BundlePath "profiles\work") -Tier "work" -Source "work" -Priority ([ref]$priority)
    Add-CandidateDirectory -Items $items -DirectoryPath (Join-Path $BundlePath "profiles\storage") -Tier "archive" -Source "archive" -Priority ([ref]$priority)
    Add-CandidateDirectory -Items $items -DirectoryPath (Join-Path $BundlePath "profiles\6.0") -Tier "legacy" -Source "legacy" -Priority ([ref]$priority)

    return $items | Sort-Object Priority, Name
}

function Get-CandidateInventory {
    param([string]$BundlePath)

    $rawCandidates = @(Get-RawCandidateConfigs -BundlePath $BundlePath)
    $uniqueCandidates = New-Object System.Collections.Generic.List[object]
    $skippedConfigs = New-Object System.Collections.Generic.List[string]
    $seenFingerprints = @{}

    foreach ($candidate in $rawCandidates) {
        try {
            $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $candidate.Path -BundlePath $BundlePath
        }
        catch {
            [void]$skippedConfigs.Add(("{0}: {1}" -f $candidate.Name, $_.Exception.Message))
            continue
        }

        $fingerprint = $argsInfo.Fingerprint
        if ($seenFingerprints.ContainsKey($fingerprint)) {
            $existing = $seenFingerprints[$fingerprint]
            $existing.DuplicateCount = [int]$existing.DuplicateCount + 1
            $existing.Aliases = @($existing.Aliases + @($candidate.Name))
            continue
        }

        $dedupedCandidate = New-ConfigCandidate `
            -Name $candidate.Name `
            -Path $candidate.Path `
            -Priority $candidate.Priority `
            -Source $candidate.Source `
            -Tier $candidate.Tier `
            -WinwsArguments $argsInfo.Raw `
            -ArgsFingerprint $fingerprint `
            -WinwsExePath $argsInfo.ExePath `
            -WinwsWorkingDirectory $argsInfo.WorkingDirectory

        $seenFingerprints[$fingerprint] = $dedupedCandidate
        [void]$uniqueCandidates.Add($dedupedCandidate)
    }

    return [PSCustomObject]@{
        Candidates        = @($uniqueCandidates | Sort-Object Priority, Name)
        RawCount          = $rawCandidates.Count
        UniqueCount       = $uniqueCandidates.Count
        DuplicateProfiles = [Math]::Max(0, $rawCandidates.Count - $uniqueCandidates.Count)
        SkippedConfigs    = @($skippedConfigs)
    }
}

function Get-CandidateConfigs {
    param([string]$BundlePath)

    return (Get-CandidateInventory -BundlePath $BundlePath).Candidates
}

function Get-TierDisplayName {
    param([string]$Label)

    switch ($Label) {
        "primary" { return "основной" }
        "work" { return "рабочий fallback" }
        "archive" { return "папка STORAGE" }
        "legacy" { return "legacy-набор" }
        default { return $Label }
    }
}

function Test-SelectionAcceptable {
    param([object]$Result)

    if (-not $Result) {
        return $false
    }

    return ($Result.Score -ge 10 -and $Result.OkCount -ge 5 -and $Result.FailCount -eq 0)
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
    Write-Info ("Проверка набора {0}: {1} конфигов" -f $displayLabel, $Candidates.Count)
    Add-LogLine -LogPath $LogPath -Text ("Этап подбора {0}: {1} конфигов" -f $displayLabel, $Candidates.Count)

    $quickResults = foreach ($candidate in $Candidates) {
        Write-Info ("Быстрая проверка: {0}" -f $candidate.Name)
        Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $candidate -LogPath $LogPath -Checks (Get-QuickChecks) -StartupWaitSeconds 1 -TimeoutSeconds 3 -PhaseName ("quick/{0}" -f $Label)
    }

    foreach ($result in $quickResults) {
        $summary = "{0} [quick/{1}] => score={2}, ok={3}, fail={4}, unsupported={5}" -f $result.Config.Name, $Label, $result.Score, $result.OkCount, $result.FailCount, $result.UnsupportedCount
        Write-Info $summary
        Add-LogLine -LogPath $LogPath -Text $summary
    }

    $shortlistLimit = if ($Label -eq "primary") { 3 } else { 2 }
    $shortlistCount = [Math]::Min($shortlistLimit, $quickResults.Count)
    $shortlist = $quickResults |
    Sort-Object @{
        Expression = "Score"
        Descending = $true
    }, @{
        Expression = "OkCount"
        Descending = $true
    }, @{
        Expression = { $_.Config.Priority }
        Descending = $false
    } |
    Select-Object -First $shortlistCount

    Write-Info ("Финальный список для этапа {0}: {1}" -f $displayLabel, ($shortlist.Config.Name -join ", "))
    Add-LogLine -LogPath $LogPath -Text ("Финальный список {0}: {1}" -f $displayLabel, ($shortlist.Config.Name -join ", "))

    $fullResults = foreach ($probe in $shortlist) {
        Write-Info ("Полная проверка: {0}" -f $probe.Config.Name)
        Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $probe.Config -LogPath $LogPath -Checks (Get-FullChecks) -StartupWaitSeconds 2 -TimeoutSeconds 4 -PhaseName ("full/{0}" -f $Label)
    }

    foreach ($result in $fullResults) {
        $summary = "{0} [full/{1}] => score={2}, ok={3}, fail={4}, unsupported={5}" -f $result.Config.Name, $Label, $result.Score, $result.OkCount, $result.FailCount, $result.UnsupportedCount
        Write-Info $summary
        Add-LogLine -LogPath $LogPath -Text $summary
    }

    return ($fullResults |
        Sort-Object @{
            Expression = "Score"
            Descending = $true
        }, @{
            Expression = "OkCount"
            Descending = $true
        }, @{
            Expression = { $_.Config.Priority }
            Descending = $false
        } |
        Select-Object -First 1)
}

function Get-NetworkFingerprint {
    try {
        # Use only the route that can actually carry Internet traffic. Local DHCP
        # addresses and DNS ordering can change on the same network and must not
        # invalidate an otherwise verified profile.
        $configs = @(Get-NetIPConfiguration -ErrorAction Stop | Where-Object {
                ($_.NetAdapter.Status -eq "Up") -and ($null -ne $_.IPv4DefaultGateway)
            } | Sort-Object InterfaceAlias, InterfaceIndex)

        if (-not $configs) {
            return "unknown"
        }

        $parts = foreach ($cfg in $configs) {
            $alias = ([string]$cfg.InterfaceAlias).Trim().ToLowerInvariant()
            $gateways = @($cfg.IPv4DefaultGateway | ForEach-Object {
                    ([string]$_.NextHop).Trim().ToLowerInvariant()
                } | Where-Object { $_ } | Sort-Object -Unique)
            $dns = @($cfg.DNSServer.ServerAddresses | ForEach-Object {
                    (([string]$_).Split('%')[0]).Trim().ToLowerInvariant()
                } | Where-Object { $_ } | Sort-Object -Unique)
            "{0}|{1}|{2}" -f $alias, ($gateways -join ","), ($dns -join ",")
        }

        $raw = $parts -join ";"
    }
    catch {
        return "unknown"
    }

    $bytes = [Text.Encoding]::UTF8.GetBytes($raw)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($bytes)
    }
    finally {
        $sha.Dispose()
    }

    return (($hash | ForEach-Object { $_.ToString("x2") }) -join "").Substring(0, 16)
}

function Resolve-ConfigPathFromState {
    param(
        [string]$BundlePath,
        [object]$State
    )

    if ($null -eq $State) {
        return $null
    }

    $savedPath = [string](Get-ObjectPropertyValue -InputObject $State -Name "config_path" -Default "")
    if (-not [string]::IsNullOrWhiteSpace($savedPath) -and (Test-Path -LiteralPath $savedPath)) {
        return (Get-Item -LiteralPath $savedPath).FullName
    }

    $savedName = [string](Get-ObjectPropertyValue -InputObject $State -Name "config_name" -Default "")
    if (-not [string]::IsNullOrWhiteSpace($savedName)) {
        $candidate = (Get-CandidateInventory -BundlePath $BundlePath).Candidates |
        Where-Object { $_.Name -eq $savedName } |
        Sort-Object Priority |
        Select-Object -First 1

        if ($candidate -and (Test-Path -LiteralPath $candidate.Path)) {
            return (Get-Item -LiteralPath $candidate.Path).FullName
        }
    }

    return $null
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
    if (-not $state) {
        return $null
    }

    $cachedNetworkFingerprint = [string](Get-ObjectPropertyValue -InputObject $state -Name "network_fingerprint" -Default "")
    if ([string]::IsNullOrWhiteSpace($cachedNetworkFingerprint)) {
        return $null
    }

    if ($cachedNetworkFingerprint -ne $NetworkFingerprint) {
        Write-Info "Сохраненный конфиг относится к другой сети. Запускаю повторную проверку."
        return $null
    }

    $cachedConfigPath = Resolve-ConfigPathFromState -BundlePath $BundlePath -State $state
    $cachedConfigName = [string](Get-ObjectPropertyValue -InputObject $state -Name "config_name" -Default "")

    if ([string]::IsNullOrWhiteSpace($cachedConfigPath) -or -not (Test-Path -LiteralPath $cachedConfigPath)) {
        Write-Warn "Путь к сохраненному конфигу недоступен. Запускаю повторную проверку."
        return $null
    }

    $config = [PSCustomObject]@{
        Name     = $cachedConfigName
        Path     = $cachedConfigPath
        Priority = -1
        Source   = "cache"
    }

    Write-Info ("Сначала проверяю последний рабочий конфиг: {0}" -f $config.Name)
    $result = Test-ConfigScore -BundlePath $BundlePath -CurlPath $CurlPath -Config $config -LogPath $LogPath -Checks (Get-QuickChecks) -StartupWaitSeconds 2 -TimeoutSeconds 3 -PhaseName "cache"
    $threshold = 7

    if ($result.Score -ge $threshold -and $result.FailCount -eq 0) {
        Write-Ok ("Сохраненный конфиг всё еще подходит для этой сети: {0}" -f $config.Name)
        return $result
    }

    Write-Warn ("Сохраненный конфиг не прошел быструю проверку: {0}" -f $config.Name)
    return $null
}

function Invoke-SelfDiagnostics {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [switch]$SkipProfileInventory
    )

    Write-Title "Самодиагностика"
    $listsPath = Resolve-GxListsPath -BundlePath $BundlePath

    $checks = @(
        @{ Name = "Пакет"; Ok = (Test-Path -LiteralPath $BundlePath); Detail = $BundlePath; Critical = $true },
        @{ Name = "winws.exe"; Ok = (Test-Path -LiteralPath (Join-Path $BundlePath "core\winws.exe")); Detail = (Join-Path $BundlePath "core\winws.exe"); Critical = $true },
        @{ Name = "service.bat"; Ok = (Test-Path -LiteralPath (Join-Path $BundlePath "service.bat")); Detail = (Join-Path $BundlePath "service.bat"); Critical = $true },
        @{ Name = "list-ultimate.txt"; Ok = (Test-Path -LiteralPath (Join-Path $listsPath "list-ultimate.txt")); Detail = (Join-Path $listsPath "list-ultimate.txt"); Critical = $true },
        @{ Name = "selected.txt"; Ok = (Test-Path -LiteralPath (Join-Path $listsPath "selected.txt")); Detail = (Join-Path $listsPath "selected.txt"); Critical = $true },
        @{ Name = "rules.txt"; Ok = (Test-Path -LiteralPath (Join-Path $listsPath "rules.txt")); Detail = (Join-Path $listsPath "rules.txt"); Critical = $false },
        @{ Name = "curl.exe"; Ok = (Test-Path -LiteralPath $CurlPath); Detail = $CurlPath; Critical = $true }
    )

    $candidateInventory = $null
    if (-not $SkipProfileInventory) {
        $candidateInventory = Get-CandidateInventory -BundlePath $BundlePath
        $candidateCount = $candidateInventory.UniqueCount
        $checks += @{
            Name     = "Профили"
            Ok       = ($candidateCount -gt 0)
            Detail   = ("{0} уникальных из {1} файлов" -f $candidateInventory.UniqueCount, $candidateInventory.RawCount)
            Critical = $true
        }
    }
    else {
        $checks += @{
            Name     = "Профили"
            Ok       = $true
            Detail   = "пропущено в FULL REBUILD, чтобы не запускать раннюю классификацию"
            Critical = $false
        }
    }

    $hardFailures = 0
    foreach ($check in $checks) {
        $prefix = if ($check.Ok) { "[OK]" } elseif ($check.Critical) { "[ОШИБКА]" } else { "[WARN]" }
        $color = if ($check.Ok) { "Green" } elseif ($check.Critical) { "Red" } else { "Yellow" }
        Write-LogPanelLine -Text ("{0} {1,-24} {2}" -f $prefix, $check.Name, $check.Detail) -Color $color
        Add-LogLine -LogPath $LogPath -Text ("{0} {1}: {2}" -f $prefix, $check.Name, $check.Detail)
        if ((-not $check.Ok) -and $check.Critical) {
            $hardFailures++
        }
    }

    try {
        $selectedListCount = (Get-SelectedListNames -BundlePath $BundlePath).Count
        Write-Host ("[OK] {0,-24} {1}" -f "Загружено списков", $selectedListCount) -ForegroundColor Green
        Add-LogLine -LogPath $LogPath -Text ("[OK] Загружено списков: {0}" -f $selectedListCount)
    }
    catch {
        Write-Warn "Не удалось прочитать содержимое selected.txt."
    }

    if ($candidateInventory -and $candidateInventory.DuplicateProfiles -gt 0) {
        Write-Info ("Пропущено дубликатов профилей: {0}" -f $candidateInventory.DuplicateProfiles)
        Add-LogLine -LogPath $LogPath -Text ("Пропущено дубликатов профилей: {0}" -f $candidateInventory.DuplicateProfiles)
    }

    if ($candidateInventory -and @($candidateInventory.SkippedConfigs).Count -gt 0) {
        foreach ($entry in $candidateInventory.SkippedConfigs) {
            Write-Warn ("Пропущен конфиг: {0}" -f $entry)
            Add-LogLine -LogPath $LogPath -Text ("Пропущен конфиг: {0}" -f $entry)
        }
    }

    $baseline = Test-UrlWithCurl -CurlPath $CurlPath -Url "https://www.google.com" -ExtraArgs @("--http1.1") -TimeoutSeconds 5
    $baselineColor = if ($baseline -eq "OK") { "Green" } elseif ($baseline -eq "UNSUPPORTED") { "Yellow" } else { "Yellow" }
    Write-Host ("[NET] Базовая проверка интернета  {0}" -f (Get-StatusDisplayText -Status $baseline)) -ForegroundColor $baselineColor
    Add-LogLine -LogPath $LogPath -Text ("[NET] Базовая проверка интернета: {0}" -f $baseline)

    if ($hardFailures -gt 0) {
        throw "Самодиагностика нашла критических проблем: $hardFailures"
    }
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

function Test-UrlWithCurl {
    param(
        [string]$CurlPath,
        [string]$Url,
        [string[]]$ExtraArgs,
        [int]$TimeoutSeconds
    )

    $arguments = @("-L", "-s", "-m", $TimeoutSeconds, "-r", "0-0", "-o", "NUL", "-w", "%{http_code}") + $ExtraArgs + @($Url)
    $output = & $CurlPath @arguments 2>&1
    $exitCode = $LASTEXITCODE
    $text = ($output | Out-String).Trim()

    $unsupported = (
        ($exitCode -eq 35) -or
        ($text -match "not supported|unsupported|schannel|SSL|TLS")
    )

    if ($unsupported) {
        return "UNSUPPORTED"
    }

    if ($exitCode -eq 0 -and $text -match '^\d{3}$') {
        return "OK"
    }

    return "FAIL"
}

function Test-UrlWithRetry {
    param(
        [string]$CurlPath,
        [string]$Url,
        [string[]]$ExtraArgs,
        [int]$TimeoutSeconds,
        [int]$Attempts = 3,
        [int]$DelayMilliseconds = 900
    )

    $lastStatus = "FAIL"
    for ($attempt = 1; $attempt -le $Attempts; $attempt++) {
        $lastStatus = Test-UrlWithCurl -CurlPath $CurlPath -Url $Url -ExtraArgs $ExtraArgs -TimeoutSeconds $TimeoutSeconds
        if ($lastStatus -eq "OK" -or $lastStatus -eq "UNSUPPORTED") {
            return $lastStatus
        }

        if ($attempt -lt $Attempts) {
            Start-Sleep -Milliseconds $DelayMilliseconds
        }
    }

    return $lastStatus
}

function Get-QuickChecks {
    return @(
        @{ Name = "DiscordMain"; Url = "https://discord.com"; Args = @("--http1.1"); Weight = 3 },
        @{ Name = "DiscordGateway"; Url = "https://gateway.discord.gg"; Args = @("--tlsv1.2", "--tls-max", "1.2"); Weight = 3 },
        @{ Name = "YouTubeWeb"; Url = "https://www.youtube.com"; Args = @("--http1.1"); Weight = 2 },
        @{ Name = "GoogleMain"; Url = "https://www.google.com"; Args = @("--http1.1"); Weight = 1 }
    )
}

function Get-FullChecks {
    return @(
        @{ Name = "DiscordMain"; Url = "https://discord.com"; Args = @("--http1.1"); Weight = 3 },
        @{ Name = "DiscordCDN"; Url = "https://cdn.discordapp.com"; Args = @("--http1.1"); Weight = 2 },
        @{ Name = "DiscordGateway"; Url = "https://gateway.discord.gg"; Args = @("--tlsv1.2", "--tls-max", "1.2"); Weight = 3 },
        @{ Name = "YouTubeWeb"; Url = "https://www.youtube.com"; Args = @("--http1.1"); Weight = 2 },
        @{ Name = "GoogleMain"; Url = "https://www.google.com"; Args = @("--http1.1"); Weight = 1 },
        @{ Name = "CloudflareWeb"; Url = "https://www.cloudflare.com"; Args = @("--http1.1"); Weight = 1 }
    )
}

function Test-ConfigScore {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [object]$Config,
        [string]$LogPath,
        [array]$Checks,
        [int]$StartupWaitSeconds = 3,
        [int]$TimeoutSeconds = 4,
        [string]$PhaseName = "full"
    )

    try {
        $argsInfo = $null
        $winwsExePath = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsExePath" -Default "")
        $winwsWorkingDirectory = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsWorkingDirectory" -Default "")
        $winwsArguments = [string](Get-ObjectPropertyValue -InputObject $Config -Name "WinwsArguments" -Default "")
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $Config.Path -BundlePath $BundlePath
            $winwsArguments = [string]$argsInfo.Raw
        }
        elseif ([string]::IsNullOrWhiteSpace($winwsExePath) -or [string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
            $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $Config.Path -BundlePath $BundlePath
        }
        if ($argsInfo) {
            if ([string]::IsNullOrWhiteSpace($winwsExePath)) {
                $winwsExePath = [string]$argsInfo.ExePath
            }
            if ([string]::IsNullOrWhiteSpace($winwsWorkingDirectory)) {
                $winwsWorkingDirectory = [string]$argsInfo.WorkingDirectory
            }
        }
        if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
            throw "Не удалось разобрать аргументы winws из $($Config.Path)"
        }
    }
    catch {
        $message = $_.Exception.Message
        Write-Warn ("Пропускаю невалидный конфиг: {0} ({1})" -f $Config.Name, $message)
        Add-LogLine -LogPath $LogPath -Text ("INVALID CONFIG {0}: {1}" -f $Config.Name, $message)
        return [PSCustomObject]@{
            Config           = $Config
            WinwsArguments   = ""
            Score            = -1000
            OkCount          = 0
            FailCount        = 99
            UnsupportedCount = 0
            Phase            = $PhaseName
            Details          = @($message)
            Invalid          = $true
        }
    }

    Add-LogLine -LogPath $LogPath -Text ""
    Add-LogLine -LogPath $LogPath -Text ("CONFIG {0} [{1}]" -f $Config.Name, $PhaseName)
    Add-LogLine -LogPath $LogPath -Text ("LAUNCH {0}: exe='{1}'; cwd='{2}'; args_len={3}" -f $Config.Name, $winwsExePath, $winwsWorkingDirectory, $winwsArguments.Length)
    Add-LogLine -LogPath $LogPath -Text ("ARGS   {0}" -f $winwsArguments)

    $process = $null
    try {
        Reset-BypassState
        $process = Start-ConfigProcess -BundlePath $BundlePath -WinwsArguments $winwsArguments -WinwsExePath $winwsExePath -WinwsWorkingDirectory $winwsWorkingDirectory
        Start-Sleep -Seconds $StartupWaitSeconds

        $score = 0
        $okCount = 0
        $failCount = 0
        $unsupportedCount = 0
        $details = New-Object System.Collections.Generic.List[string]

        foreach ($check in $Checks) {
            $status = Test-UrlWithCurl -CurlPath $CurlPath -Url $check.Url -ExtraArgs $check.Args -TimeoutSeconds $TimeoutSeconds
            $detail = "{0} => {1}" -f $check.Name, $status
            [void]$details.Add($detail)

            switch ($status) {
                "OK" {
                    $okCount++
                    $score += [int]$check.Weight
                }
                "UNSUPPORTED" {
                    $unsupportedCount++
                }
                default {
                    $failCount++
                }
            }
        }

        foreach ($detail in $details) {
            Add-LogLine -LogPath $LogPath -Text $detail
        }
        Add-LogLine -LogPath $LogPath -Text ("SCORE  {0}" -f $score)

        return [PSCustomObject]@{
            Config                = $Config
            WinwsArguments        = $winwsArguments
            WinwsExePath          = $winwsExePath
            WinwsWorkingDirectory = $winwsWorkingDirectory
            Score                 = $score
            OkCount               = $okCount
            FailCount             = $failCount
            UnsupportedCount      = $unsupportedCount
            Phase                 = $PhaseName
            Details               = @($details)
        }
    }
    finally {
        if ($process -and -not $process.HasExited) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
        Reset-BypassState
    }
}

function Select-BestConfig {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [switch]$SkipTests,
        [switch]$DeepSearch,
        [switch]$IgnoreCache,
        [string[]]$ExcludeConfigPaths = @()
    )

    $candidateInventory = Get-CandidateInventory -BundlePath $BundlePath
    $candidates = @($candidateInventory.Candidates)
    if ($ExcludeConfigPaths.Count -gt 0) {
        $excludeSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($excludedPath in $ExcludeConfigPaths) {
            if (-not [string]::IsNullOrWhiteSpace($excludedPath)) {
                [void]$excludeSet.Add($excludedPath)
            }
        }

        $candidates = @($candidates | Where-Object { -not $excludeSet.Contains($_.Path) })
        if ($excludeSet.Count -gt 0) {
            Write-Info ("Исключено из подбора уже проверенных конфигов: {0}" -f $excludeSet.Count)
            Add-LogLine -LogPath $LogPath -Text ("Исключено из подбора уже проверенных конфигов: {0}" -f $excludeSet.Count)
        }
    }

    if (-not $candidates -or $candidates.Count -eq 0) {
        throw "Не найдено ни одного подходящего конфига."
    }

    Write-Info ("Найдено профилей: {0} уникальных из {1} файлов" -f $candidateInventory.UniqueCount, $candidateInventory.RawCount)
    if ($candidateInventory.DuplicateProfiles -gt 0) {
        Write-Info ("До тестов пропущено дубликатов профилей: {0}" -f $candidateInventory.DuplicateProfiles)
        Add-LogLine -LogPath $LogPath -Text ("До тестов пропущено дубликатов профилей: {0}" -f $candidateInventory.DuplicateProfiles)
    }
    foreach ($entry in $candidateInventory.SkippedConfigs) {
        Write-Warn ("Пропущен конфиг: {0}" -f $entry)
        Add-LogLine -LogPath $LogPath -Text ("Пропущен конфиг: {0}" -f $entry)
    }
    Add-LogLine -LogPath $LogPath -Text ("Candidates: {0}" -f ($candidates.Name -join ", "))

    if ($SkipTests) {
        $fallback = $candidates | Sort-Object Priority | Select-Object -First 1
        $winwsArguments = Get-WinwsArgsFromConfig -ConfigPath $fallback.Path -BundlePath $BundlePath
        return [PSCustomObject]@{
            Config           = $fallback
            WinwsArguments   = $winwsArguments
            Score            = -1
            OkCount          = 0
            FailCount        = 0
            UnsupportedCount = 0
            Phase            = "skipped"
            Details          = @("Tests skipped.")
        }
    }

    $networkFingerprint = Get-NetworkFingerprint
    Write-Info ("Отпечаток сети: {0}" -f $networkFingerprint)
    Add-LogLine -LogPath $LogPath -Text ("Отпечаток сети: {0}" -f $networkFingerprint)

    if ((-not $DeepSearch) -and (-not $IgnoreCache)) {
        $cachedResult = Try-UseCachedSelection -BundlePath $BundlePath -StatePath $StatePath -CurlPath $CurlPath -LogPath $LogPath -NetworkFingerprint $networkFingerprint
        if ($cachedResult) {
            return $cachedResult
        }
    }
    elseif ($DeepSearch) {
        Write-Warn "Включен глубокий поиск. Кэш предыдущего выбора будет проигнорирован."
    }
    elseif ($IgnoreCache) {
        Write-Warn "Кэш предыдущего выбора принудительно отключен."
    }

    $primaryCandidates = @($candidates | Where-Object { $_.Tier -eq "primary" })
    $workCandidates = @($candidates | Where-Object { $_.Tier -eq "work" })
    $archiveCandidates = @($candidates | Where-Object { $_.Tier -eq "archive" })
    $legacyCandidates = @($candidates | Where-Object { $_.Tier -eq "legacy" })

    $stageResults = New-Object System.Collections.Generic.List[object]

    $primaryBest = Invoke-SelectionStage -Candidates $primaryCandidates -Label "primary" -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath
    if ($primaryBest) {
        [void]$stageResults.Add($primaryBest)
        if ((-not $DeepSearch) -and (Test-SelectionAcceptable -Result $primaryBest)) {
            return $primaryBest
        }
    }

    if ($workCandidates.Count -gt 0) {
        Write-Warn "Основные конфиги не дали нужный результат. Перехожу к рабочему fallback-набору."
        $workBest = Invoke-SelectionStage -Candidates $workCandidates -Label "work" -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath
        if ($workBest) {
            [void]$stageResults.Add($workBest)
            if ((-not $DeepSearch) -and (Test-SelectionAcceptable -Result $workBest)) {
                return ($stageResults | Sort-Object Score, OkCount -Descending | Select-Object -First 1)
            }
        }
    }

    if ($archiveCandidates.Count -gt 0) {
        Write-Warn "Текущих конфигов оказалось недостаточно. Перехожу к архивному fallback-набору."
        $archiveBest = Invoke-SelectionStage -Candidates $archiveCandidates -Label "archive" -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath
        if ($archiveBest) {
            [void]$stageResults.Add($archiveBest)
            if ((-not $DeepSearch) -and (Test-SelectionAcceptable -Result $archiveBest)) {
                return ($stageResults | Sort-Object Score, OkCount -Descending | Select-Object -First 1)
            }
        }
    }

    if ($legacyCandidates.Count -gt 0) {
        Write-Warn "Архивные конфиги тоже не помогли. Перехожу к legacy fallback-набору."
        $legacyBest = Invoke-SelectionStage -Candidates $legacyCandidates -Label "legacy" -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $LogPath
        if ($legacyBest) {
            [void]$stageResults.Add($legacyBest)
        }
    }

    $best = $stageResults |
    Sort-Object @{
        Expression = "Score"
        Descending = $true
    }, @{
        Expression = "OkCount"
        Descending = $true
    }, @{
        Expression = { $_.Config.Priority }
        Descending = $false
    } |
    Select-Object -First 1

    if (-not $best) {
        throw "Не удалось выбрать рабочий конфиг."
    }

    return $best
}

function Get-VerificationTargets {
    return @(
        @{ Name = "DiscordMain"; Url = "https://discord.com"; Critical = $true },
        @{ Name = "DiscordCDN"; Url = "https://cdn.discordapp.com"; Critical = $false },
        @{ Name = "DiscordGateway"; Url = "https://gateway.discord.gg"; Critical = $true },
        @{ Name = "YouTubeWeb"; Url = "https://www.youtube.com"; Critical = $true },
        @{ Name = "GoogleMain"; Url = "https://www.google.com"; Critical = $false },
        @{ Name = "CloudflareWeb"; Url = "https://www.cloudflare.com"; Critical = $false }
    )
}

function Install-ZapretService {
    param(
        [string]$BundlePath,
        [string]$WinwsArguments,
        [string]$ConfigName,
        [string]$WinwsExePath = ""
    )

    $exePath = if ([string]::IsNullOrWhiteSpace($WinwsExePath)) { Join-Path $BundlePath "core\winws.exe" } else { [IO.Path]::GetFullPath($WinwsExePath) }
    if (-not (Test-Path -LiteralPath $exePath)) {
        throw "Не найден winws.exe для службы: $exePath"
    }
    if ([string]::IsNullOrWhiteSpace($WinwsArguments)) {
        throw "Нельзя установить службу с пустыми аргументами winws."
    }

    $optionsPath = Join-Path $BundlePath "config\managed-winws-options.txt"
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($optionsPath))
    [IO.File]::WriteAllText($optionsPath, $WinwsArguments, [Text.UTF8Encoding]::new($false))
    $binaryPath = ('"{0}" @"{1}"' -f $exePath, $optionsPath)
    $taskUser = if ([string]::IsNullOrWhiteSpace($env:UserDomain)) { $env:UserName } else { '{0}\{1}' -f $env:UserDomain, $env:UserName }

    Reset-BypassState
    Enable-TcpTimestamps

    try { Stop-Service -Name "zapret" -Force -ErrorAction SilentlyContinue } catch {}
    try { & sc.exe delete zapret *> $null } catch {}
    try { Unregister-ScheduledTask -TaskName $script:AutostartTaskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
    Start-Sleep -Seconds 1

    $action = New-ScheduledTaskAction -Execute $exePath -Argument ('@"{0}"' -f $optionsPath)
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $taskUser
    $principal = New-ScheduledTaskPrincipal -UserId $taskUser -LogonType Interactive -RunLevel Highest
    Register-ScheduledTask -TaskName $script:AutostartTaskName -Action $action -Trigger $trigger -Principal $principal -Force | Out-Null

    Start-ConfigProcess -BundlePath $BundlePath -WinwsArguments $WinwsArguments -WinwsExePath $exePath -WinwsWorkingDirectory (Split-Path -Parent $exePath) | Out-Null
    Start-Sleep -Seconds 3
    $startedProcess = Get-Process -Name "winws" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $startedProcess) {
        throw "Автозапусковая задача создана, но winws не удержался в обычном процессе."
    }

    return [PSCustomObject]@{
        BinaryPath  = $binaryPath
        OptionsPath = $optionsPath
        Method      = "task"
        EntryName   = $script:AutostartTaskName
    }
}

function Get-GxManagedAutostartStatePath {
    param([string]$StatePath)

    if ([string]::IsNullOrWhiteSpace($StatePath)) {
        return ""
    }

    return (Join-Path $StatePath "autostart-state.json")
}

function Sync-GxSelectedAutostartState {
    param(
        [string]$StatePath,
        [bool]$Enabled,
        [string]$ConfigPath = "",
        [string]$ConfigName = "",
        [string]$NetworkFingerprint = ""
    )

    if ([string]::IsNullOrWhiteSpace($StatePath)) { return }
    $stateFile = Join-Path $StatePath "selected-config.json"
    $currentState = Read-JsonFile -Path $stateFile
    $workRoot = if ($ConfigPath) {
        [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ConfigPath) "..")).TrimEnd('\') + '\work\'
    }
    else {
        ""
    }
    $fullConfigPath = if ($ConfigPath) { [IO.Path]::GetFullPath($ConfigPath) } else { "" }
    $isWorkProfile = (-not [string]::IsNullOrWhiteSpace($workRoot)) -and
        (-not [string]::IsNullOrWhiteSpace($fullConfigPath)) -and
        $fullConfigPath.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)
    if (-not $currentState) {
        $currentState = [ordered]@{
            config_name         = $ConfigName
            config_path         = $ConfigPath
            network_fingerprint = $NetworkFingerprint
            selection_eligible  = $isWorkProfile
            universal_usable    = $isWorkProfile
            logical_status      = if ($isWorkProfile) { "safe_work" } else { "" }
            profile_class       = if ($isWorkProfile) { "WORK" } else { "" }
            autostart_enabled   = $Enabled
            updated_at          = (Get-Date -Format "o")
        }
    }
    else {
        $currentState = [ordered]@{
            config_name         = if ($ConfigName) { $ConfigName } else { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "config_name" -Default "") }
            config_path         = if ($ConfigPath) { $ConfigPath } else { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "config_path" -Default "") }
            network_fingerprint = if ($NetworkFingerprint) { $NetworkFingerprint } else { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "network_fingerprint" -Default "") }
            selection_eligible  = if ($Enabled -and $isWorkProfile) { $true } else { [bool](Get-ObjectPropertyValue -InputObject $currentState -Name "selection_eligible" -Default $false) }
            universal_usable    = if ($Enabled -and $isWorkProfile) { $true } else { [bool](Get-ObjectPropertyValue -InputObject $currentState -Name "universal_usable" -Default $false) }
            logical_status      = if ($Enabled -and $isWorkProfile) { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "logical_status" -Default "safe_work") } else { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "logical_status" -Default "") }
            profile_class       = if ($Enabled -and $isWorkProfile) { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "profile_class" -Default "WORK") } else { [string](Get-ObjectPropertyValue -InputObject $currentState -Name "profile_class" -Default "") }
            autostart_enabled   = $Enabled
            updated_at          = (Get-Date -Format "o")
        }
    }

    Write-JsonFile -Path $stateFile -Payload $currentState
}

function Save-GxManagedAutostartState {
    param(
        [string]$StatePath,
        [hashtable]$State
    )

    $path = Get-GxManagedAutostartStatePath -StatePath $StatePath
    if ([string]::IsNullOrWhiteSpace($path)) {
        return
    }

    Write-JsonFile -Path $path -Payload ([PSCustomObject]$State)
    $isEnabled = [bool](Get-ObjectPropertyValue -InputObject $State -Name "autostart_enabled" -Default $false)
    if ($isEnabled) {
        $profilePath = [string](Get-ObjectPropertyValue -InputObject $State -Name "autostart_profile_path" -Default "")
        $profileName = [string](Get-ObjectPropertyValue -InputObject $State -Name "autostart_profile" -Default "")
        Sync-GxSelectedAutostartState -StatePath $StatePath -Enabled $true -ConfigPath $profilePath -ConfigName $profileName
    }
    else {
        Sync-GxSelectedAutostartState -StatePath $StatePath -Enabled $false
    }
}

function Get-GxManagedAutostartStatus {
    param(
        [string]$StatePath = "",
        [string]$BundlePath = ""
    )

    $serviceExists = $false
    $serviceRunning = $false
    $serviceStartAutomatic = $false
    $serviceProfile = ""
    $serviceCommand = ""
    $serviceBundle = ""

    try {
        $service = Get-Service -Name "zapret" -ErrorAction Stop
        $serviceExists = $true
        $serviceRunning = ($service.Status -eq "Running")
    }
    catch {
    }

    if ($serviceExists) {
        try {
            $serviceKey = Get-ItemProperty -Path "HKLM:\System\CurrentControlSet\Services\zapret" -ErrorAction Stop
            $serviceStartAutomatic = ([int](Get-ObjectPropertyValue -InputObject $serviceKey -Name "Start" -Default 3) -eq 2)
            $serviceProfile = [string](Get-ObjectPropertyValue -InputObject $serviceKey -Name "zapret-profile" -Default "")
            $serviceCommand = [string](Get-ObjectPropertyValue -InputObject $serviceKey -Name "ImagePath" -Default "")
            $serviceBundle = [string](Get-ObjectPropertyValue -InputObject $serviceKey -Name "zapret-bundle" -Default "")
        }
        catch {
        }
    }

    $legacyTasks = @()
    try {
        $legacyTasks = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -like "GXBRIEL_ZAPRET_Autostart*" })
    }
    catch {
    }

    $runEntries = New-Object System.Collections.Generic.List[object]
    foreach ($runPath in @("HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run")) {
        try {
            $runKey = Get-ItemProperty -Path $runPath -ErrorAction Stop
            foreach ($prop in @($runKey.PSObject.Properties)) {
                if ($prop.Name -match "^GXBRIEL_ZAPRET" -or $prop.Name -eq "zapret") {
                    [void]$runEntries.Add([PSCustomObject]@{
                            path  = $runPath
                            name  = $prop.Name
                            value = [string]$prop.Value
                        })
                }
            }
        }
        catch {
        }
    }

    $state = $null
    $statePathFile = Get-GxManagedAutostartStatePath -StatePath $StatePath
    if (-not [string]::IsNullOrWhiteSpace($statePathFile) -and (Test-Path -LiteralPath $statePathFile)) {
        $state = Read-JsonFile -Path $statePathFile
    }

    $profileName = if (-not [string]::IsNullOrWhiteSpace($serviceProfile)) { $serviceProfile } else { [string](Get-ObjectPropertyValue -InputObject $state -Name "autostart_profile" -Default "") }
    $profilePath = [string](Get-ObjectPropertyValue -InputObject $state -Name "autostart_profile_path" -Default "")
    $taskPresent = (@($legacyTasks).Count -gt 0)
    $taskState = if ($taskPresent) { [string]$legacyTasks[0].State } else { "" }
    $taskActions = if ($taskPresent) { @($legacyTasks[0].Actions) } else { @() }
    $taskCommand = if (@($taskActions).Count -gt 0) {
        $taskAction = $taskActions[0]
        ('"{0}" {1}' -f [string]$taskAction.Execute, [string]$taskAction.Arguments).Trim()
    }
    else {
        ""
    }
    $ownedWinwsCount = if ([string]::IsNullOrWhiteSpace($BundlePath)) {
        @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue).Count
    }
    else {
        @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue | Where-Object {
                [string]$_.CommandLine -match [regex]::Escape($BundlePath)
            }).Count
    }
    $managedEntryCount = @($legacyTasks).Count + @($runEntries.ToArray()).Count + $(if ($serviceExists) { 1 } else { 0 })
    $status = "OFF"
    if ($managedEntryCount -gt 1) {
        $status = "MULTIPLE"
    }
    elseif ($serviceExists) {
        if (-not $serviceStartAutomatic -or -not $serviceRunning) {
            $status = "BROKEN"
        }
        elseif (-not [string]::IsNullOrWhiteSpace($profilePath) -and -not (Test-Path -LiteralPath $profilePath)) {
            $status = "BROKEN"
        }
        elseif ($state -and $state.autostart_profile -and $profileName -and ([string]$state.autostart_profile -ne $profileName)) {
            $status = "STALE"
        }
        elseif (-not [string]::IsNullOrWhiteSpace($BundlePath) -and -not [string]::IsNullOrWhiteSpace($serviceBundle) -and ($serviceBundle.TrimEnd('\') -ne $BundlePath.TrimEnd('\'))) {
            $status = "STALE"
        }
        else {
            $status = "ON"
        }
    }
    elseif ($taskPresent) {
        if (-not [string]::IsNullOrWhiteSpace($profilePath) -and -not (Test-Path -LiteralPath $profilePath)) {
            $status = "BROKEN"
        }
        elseif ($ownedWinwsCount -le 0 -and $taskState -ne "Running") {
            $status = "BROKEN"
        }
        else {
            $status = "ON"
        }
    }

    return [PSCustomObject]@{
        status            = $status
        profile_name      = $profileName
        profile_path      = $profilePath
        method            = $(if ($serviceExists) { "service" } elseif ($taskPresent) { "task" } else { [string](Get-ObjectPropertyValue -InputObject $state -Name "autostart_method" -Default "") })
        command           = $(if ($serviceExists) { $serviceCommand } elseif ($taskPresent) { $taskCommand } else { "" })
        entry_name        = $(if ($serviceExists) { "zapret" } elseif ($taskPresent) { $script:AutostartTaskName } else { "zapret" })
        service_exists    = $serviceExists
        service_running   = $(if ($serviceExists) { $serviceRunning } else { ($ownedWinwsCount -gt 0) })
        service_automatic = $(if ($serviceExists) { $serviceStartAutomatic } else { $taskPresent })
        legacy_task_count = @($legacyTasks).Count
        run_entry_count   = @($runEntries.ToArray()).Count
        duplicates        = [Math]::Max(0, $managedEntryCount - 1)
    }
}

function Remove-GxManagedAutostart {
    param(
        [string]$StatePath = "",
        [switch]$Quiet
    )

    try { Stop-Service -Name "zapret" -Force -ErrorAction SilentlyContinue } catch {}
    try { & sc.exe delete zapret *> $null } catch {}

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        $optionsPath = Join-Path $StatePath "managed-winws-options.txt"
        try { if ([IO.File]::Exists($optionsPath)) { [IO.File]::Delete($optionsPath) } } catch {}
    }

    try {
        foreach ($task in @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -like "GXBRIEL_ZAPRET_Autostart*" })) {
            try { Unregister-ScheduledTask -TaskName $task.TaskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch {}
        }
    }
    catch {
    }

    foreach ($runPath in @("HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run")) {
        try {
            $runKey = Get-ItemProperty -Path $runPath -ErrorAction Stop
            foreach ($prop in @($runKey.PSObject.Properties)) {
                if ($prop.Name -match "^GXBRIEL_ZAPRET" -or $prop.Name -eq "zapret") {
                    try { Remove-ItemProperty -Path $runPath -Name $prop.Name -ErrorAction SilentlyContinue } catch {}
                }
            }
        }
        catch {
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        Save-GxManagedAutostartState -StatePath $StatePath -State @{
            autostart_enabled      = $false
            autostart_profile      = ""
            autostart_profile_path = ""
            autostart_method       = "task"
            installed_at           = (Get-Date).ToString("s")
            previous_profile       = ""
            replaced_previous      = $false
            entry_name             = "zapret"
            entry_command          = ""
            status                 = "OFF"
        }
    }

    if (-not $Quiet) {
        Write-Ok "Managed автозапуск удален."
    }
}

function Set-GxManagedAutostart {
    param(
        [string]$BundlePath,
        [string]$StatePath,
        [string]$ProfilePath,
        [string]$ProfileName,
        [string]$WinwsArguments,
        [string]$WinwsExePath = ""
    )

    if ([string]::IsNullOrWhiteSpace($ProfilePath) -or -not (Test-Path -LiteralPath $ProfilePath)) {
        throw "Нельзя включить автозапуск: путь профиля не существует."
    }
    if ([string]::IsNullOrWhiteSpace($WinwsArguments)) {
        throw "Нельзя включить автозапуск: пустые аргументы winws."
    }

    $previous = Get-GxManagedAutostartStatus -StatePath $StatePath -BundlePath $BundlePath
    Remove-GxManagedAutostart -StatePath $StatePath -Quiet
    $installResult = @(Install-ZapretService -BundlePath $BundlePath -WinwsArguments $WinwsArguments -ConfigName $ProfileName -WinwsExePath $WinwsExePath) | Select-Object -Last 1
    $binaryPath = [string]$installResult.BinaryPath
    if ([string]::IsNullOrWhiteSpace($binaryPath)) {
        throw "Служба установлена без сохранённой команды запуска."
    }
    Save-GxManagedAutostartState -StatePath $StatePath -State @{
        autostart_enabled      = $true
        autostart_profile      = $ProfileName
        autostart_profile_path = $ProfilePath
        autostart_method       = [string](Get-ObjectPropertyValue -InputObject $installResult -Name "Method" -Default "service")
        installed_at           = (Get-Date).ToString("s")
        previous_profile       = [string]$previous.profile_name
        replaced_previous      = [bool](-not [string]::IsNullOrWhiteSpace([string]$previous.profile_name) -and ([string]$previous.profile_name -ne $ProfileName))
        entry_name             = [string](Get-ObjectPropertyValue -InputObject $installResult -Name "EntryName" -Default "zapret")
        entry_command          = $binaryPath
        options_file           = [string]$installResult.OptionsPath
        status                 = "ON"
    }
    Sync-GxSelectedAutostartState -StatePath $StatePath -Enabled $true -ProfilePath $ProfilePath -ProfileName $ProfileName

    return (Get-GxManagedAutostartStatus -StatePath $StatePath -BundlePath $BundlePath)
}

function Resolve-GxManagedAutostartProfilePath {
    param(
        [string]$BundlePath,
        [string]$SavedProfilePath,
        [string]$ProfileName
    )

    if (-not [string]::IsNullOrWhiteSpace($SavedProfilePath) -and (Test-Path -LiteralPath $SavedProfilePath -PathType Leaf)) {
        $candidatePath = (Get-Item -LiteralPath $SavedProfilePath).FullName
        $workRoot = (Join-Path (Get-ConfigRepositoryPaths -BundlePath $BundlePath).WorkPath "").TrimEnd('\') + '\'
        if ($candidatePath.StartsWith($workRoot, [StringComparison]::OrdinalIgnoreCase)) {
            return $candidatePath
        }
    }

    $resolvedProfilePath = ""
    $savedProfileName = if (-not [string]::IsNullOrWhiteSpace($SavedProfilePath)) { [IO.Path]::GetFileName($SavedProfilePath) } else { "" }
    if (-not [string]::IsNullOrWhiteSpace($ProfileName)) {
        $match = Get-CandidateInventory -BundlePath $BundlePath |
            Select-Object -ExpandProperty Candidates |
            Where-Object { $_.Name -eq $ProfileName -or $_.FileName -eq $savedProfileName } |
            Sort-Object Priority |
            Select-Object -First 1
    if ($match) {
        $resolvedProfilePath = $match.Path
    }
}

if ([string]::IsNullOrWhiteSpace($resolvedProfilePath) -or -not (Test-Path -LiteralPath $resolvedProfilePath)) {
    return ""
}

return (Get-Item -LiteralPath $resolvedProfilePath).FullName
}

function Repair-GxManagedAutostart {
    param(
        [string]$BundlePath,
        [string]$StatePath
    )

    $state = Read-JsonFile -Path (Get-GxManagedAutostartStatePath -StatePath $StatePath)
    if (-not $state) {
        return (Get-GxManagedAutostartStatus -StatePath $StatePath -BundlePath $BundlePath)
    }

    $savedProfilePath = [string](Get-ObjectPropertyValue -InputObject $state -Name "autostart_profile_path" -Default "")
    $profileName = [string](Get-ObjectPropertyValue -InputObject $state -Name "autostart_profile" -Default "")
    $profilePath = Resolve-GxManagedAutostartProfilePath -BundlePath $BundlePath -SavedProfilePath $savedProfilePath -ProfileName $profileName
    if ([string]::IsNullOrWhiteSpace($profilePath)) {
        return (Get-GxManagedAutostartStatus -StatePath $StatePath -BundlePath $BundlePath)
    }

    $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $profilePath -ProfileName $profileName -Mode "autostart-repair"
    $winwsArguments = [string]$launchPlan.Arguments
    if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
        return (Get-GxManagedAutostartStatus -StatePath $StatePath -BundlePath $BundlePath)
    }

    return (Set-GxManagedAutostart -BundlePath $BundlePath -StatePath $StatePath -ProfilePath $profilePath -ProfileName $profileName -WinwsArguments $winwsArguments -WinwsExePath ([string]$launchPlan.ExePath))
}
function Apply-SelectedConfig {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [object]$SelectedResult,
        [bool]$EnableAutostart
    )

    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    if (-not (Test-Path -LiteralPath $repo.WorkPath)) {
        [void](New-Item -ItemType Directory -Path $repo.WorkPath -Force)
    }

    $sourcePath = $SelectedResult.Config.Path
    $fileName = [IO.Path]::GetFileName($sourcePath)
    $destPath = Join-Path $repo.WorkPath $fileName

    if ($sourcePath -ne $destPath) {
        Copy-Item -LiteralPath $sourcePath -Destination $destPath -Force
    }

    $SelectedResult.Config.Path = $destPath

    if ($EnableAutostart) {
        Write-Info "Обновляю managed автозапуск через службу Windows..."
        [void](Set-GxManagedAutostart `
                -BundlePath $BundlePath `
                -StatePath $StatePath `
                -ProfilePath $SelectedResult.Config.Path `
                -ProfileName $SelectedResult.Config.Name `
                -WinwsArguments $SelectedResult.WinwsArguments `
                -WinwsExePath ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WinwsExePath" -Default "")))
        Start-Sleep -Seconds 3
        Write-Ok "Managed автозапуск обновлен и служба запущена."
        return (Run-PostInstallChecks -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -ExpectService:$true)
    }

    Write-Warn "Автозапуск выключен. Запускаю выбранный конфиг только для текущей сессии."
    Reset-BypassState
    Enable-TcpTimestamps
    Start-ConfigProcess `
        -BundlePath $BundlePath `
        -WinwsArguments $SelectedResult.WinwsArguments `
        -WinwsExePath ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WinwsExePath" -Default "")) `
        -WinwsWorkingDirectory ([string](Get-ObjectPropertyValue -InputObject $SelectedResult -Name "WinwsWorkingDirectory" -Default "")) | Out-Null
    Start-Sleep -Seconds 3
    return (Run-PostInstallChecks -CurlPath $CurlPath -LogPath $LogPath -StatePath $StatePath -ExpectService:$false)
}

function Try-ImprovePartialInstallResult {
    param(
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [object]$SelectedResult,
        [object]$PostCheckResult,
        [bool]$EnableAutostart
    )

    $bestSelected = $SelectedResult
    $bestPostCheck = $PostCheckResult
    $attemptedPaths = New-Object System.Collections.Generic.List[string]
    [void]$attemptedPaths.Add($SelectedResult.Config.Path)

    for ($attempt = 1; $attempt -le 2; $attempt++) {
        if (Test-ResultHealthFull -Result $bestPostCheck) {
            break
        }

        Write-Warn ("Результат пока неполный. Ищу альтернативный конфиг, попытка {0}..." -f $attempt)
        Add-LogLine -LogPath $LogPath -Text ("Автодоводка: попытка {0}" -f $attempt)

        $alternative = $null
        try {
            $alternative = Select-BestConfig `
                -BundlePath $BundlePath `
                -CurlPath $CurlPath `
                -LogPath $LogPath `
                -StatePath $StatePath `
                -DeepSearch `
                -IgnoreCache `
                -ExcludeConfigPaths @($attemptedPaths)
        } catch {
            Write-Warn ("Не удалось подобрать альтернативный конфиг: {0}" -f $_.Exception.Message)
            Add-LogLine -LogPath $LogPath -Text ("Автодоводка остановлена: {0}" -f $_.Exception.Message)
            break
        }

        if ($null -eq $alternative) {
            break
        }

        if ($attemptedPaths.Contains($alternative.Config.Path)) {
            Write-Warn "Альтернативный конфиг уже был проверен. Автодоводка остановлена."
            break
        }

        [void]$attemptedPaths.Add($alternative.Config.Path)
        Write-Info ("Пробую альтернативный конфиг: {0}" -f $alternative.Config.Name)
        Add-LogLine -LogPath $LogPath -Text ("Пробую альтернативный конфиг: {0}" -f $alternative.Config.Name)

        $alternativePostCheck = Apply-SelectedConfig `
            -BundlePath $BundlePath `
            -CurlPath $CurlPath `
            -LogPath $LogPath `
            -StatePath $StatePath `
            -SelectedResult $alternative `
            -EnableAutostart $EnableAutostart

        if ((Compare-PostCheckQuality -Candidate $alternativePostCheck -Baseline $bestPostCheck) -gt 0) {
            Write-Ok ("Альтернативный конфиг улучшил результат: {0}" -f $alternative.Config.Name)
            Add-LogLine -LogPath $LogPath -Text ("Альтернативный конфиг улучшил результат: {0}" -f $alternative.Config.Name)
            $bestSelected = $alternative
            $bestPostCheck = $alternativePostCheck
        } else {
            Write-Warn ("Альтернативный конфиг не улучшил результат: {0}" -f $alternative.Config.Name)
            Add-LogLine -LogPath $LogPath -Text ("Альтернативный конфиг не улучшил результат: {0}" -f $alternative.Config.Name)

            Write-Info ("Возвращаю лучший найденный конфиг: {0}" -f $bestSelected.Config.Name)
            [void](Apply-SelectedConfig `
                    -BundlePath $BundlePath `
                    -CurlPath $CurlPath `
                    -LogPath $LogPath `
                    -StatePath $StatePath `
                    -SelectedResult $bestSelected `
                    -EnableAutostart $EnableAutostart)
        }
    }

    return [PSCustomObject]@{
        SelectedResult  = $bestSelected
        PostCheckResult = $bestPostCheck
    }
}

function Run-PostInstallChecks {
    param(
        [string]$CurlPath,
        [string]$LogPath,
        [string]$StatePath,
        [bool]$ExpectService = $true
    )

    Write-Title "Проверка после установки"

    $serviceOk = $false
    $processOk = $false
    $autostartOk = $false
    $maintenanceOk = Get-MaintenanceTaskEnabled
    $voiceHostsOk = Test-DiscordVoiceHostsApplied

    try {
        $service = $null
        for ($attempt = 1; $attempt -le 8; $attempt++) {
            $service = Get-Service -Name "zapret" -ErrorAction Stop
            if ($service.Status -notin @("StartPending", "StopPending", "ContinuePending", "PausePending")) {
                break
            }

            Start-Sleep -Milliseconds 750
        }

        $serviceOk = ($service.Status -eq "Running")
        if ($serviceOk) {
            Write-Ok "Служба zapret запущена."
        } else {
            Write-Fail ("Служба zapret в состоянии: {0}" -f $service.Status)
        }
        Add-LogLine -LogPath $LogPath -Text ("Состояние службы: {0}" -f $service.Status)

        $serviceStartValue = $null
        try {
            $serviceStartValue = (Get-ItemProperty -Path "HKLM:\System\CurrentControlSet\Services\zapret" -Name "Start" -ErrorAction Stop).Start
        } catch {
        }

        if ($serviceStartValue -eq 2) {
            $autostartOk = $true
            Write-Ok "Автозапуск после перезагрузки включен."
        } elseif ($null -ne $serviceStartValue) {
            Write-Warn ("Автозапуск после перезагрузки выключен (значение Start: {0})." -f $serviceStartValue)
        }
    } catch {
        if ($ExpectService) {
            Write-Fail "После установки служба zapret не найдена."
            Add-LogLine -LogPath $LogPath -Text "Состояние службы: отсутствует"
        } else {
            Write-Warn "Служба zapret не установлена, текущая сессия работает в одноразовом режиме."
            Add-LogLine -LogPath $LogPath -Text "Состояние службы: одноразовый режим"
        }
    }

    $processOk = @((Get-Process -Name "winws" -ErrorAction SilentlyContinue)).Count -gt 0
    if ($processOk) {
        Write-Ok "Процесс winws.exe активен."
    } else {
        Write-Fail "Процесс winws.exe не запущен."
    }
    Add-LogLine -LogPath $LogPath -Text ("Процесс winws активен: {0}" -f $processOk)

    if ($voiceHostsOk) {
        Write-Ok "Блок Discord voice в hosts применен."
    } else {
        Write-Warn "Блок Discord voice в hosts не применен."
    }
    Add-LogLine -LogPath $LogPath -Text ("Блок Discord voice применен: {0}" -f $voiceHostsOk)

    if ($maintenanceOk) {
        Write-Ok "Автоматическое обслуживание включено."
    } else {
        Write-Warn "Автоматическое обслуживание выключено."
    }
    Add-LogLine -LogPath $LogPath -Text ("Автообслуживание включено: {0}" -f $maintenanceOk)

    $passedTargets = 0
    $targetChecks = 0
    $criticalTargetChecks = 0
    $criticalTargetsPassed = 0
    $failedTargetNames = New-Object System.Collections.Generic.List[string]
    $targetStatuses = New-Object System.Collections.Generic.List[object]

    foreach ($target in (Get-VerificationTargets)) {
        $targetChecks++
        if ($target.Critical) {
            $criticalTargetChecks++
        }

        $status = Test-UrlWithRetry -CurlPath $CurlPath -Url $target.Url -ExtraArgs @("--http1.1") -TimeoutSeconds 6 -Attempts 3 -DelayMilliseconds 800
        $color = if ($status -eq "OK") { "Green" } elseif ($status -eq "UNSUPPORTED") { "Yellow" } else { "Red" }
        if ($status -eq "OK") {
            $passedTargets++
            if ($target.Critical) {
                $criticalTargetsPassed++
            }
        } else {
            [void]$failedTargetNames.Add($target.Name)
        }

        [void]$targetStatuses.Add([PSCustomObject]@{
                name     = $target.Name
                url      = $target.Url
                status   = $status
                critical = [bool]$target.Critical
            })

        Write-LogPanelLine -Text ("[{0}] {1,-16} {2}" -f (Get-StatusDisplayText -Status $status), $target.Name, $target.Url) -Color $color
        Add-LogLine -LogPath $LogPath -Text ("[{0}] {1} {2}" -f $status, $target.Name, $target.Url)
    }

    Close-LogPanel
    $healthFull = (($serviceOk -or (-not $ExpectService)) -and $processOk -and ($passedTargets -eq $targetChecks))
    $healthOk = (($serviceOk -or (-not $ExpectService)) -and $processOk -and ($criticalTargetsPassed -ge [Math]::Min(2, $criticalTargetChecks)) -and ($passedTargets -ge 4))
    if ($healthFull) {
        Write-Ok ("Проверка после установки пройдена ({0}/{1} целей)." -f $passedTargets, $targetChecks)
        Add-LogLine -LogPath $LogPath -Text ("Проверка после установки пройдена ({0}/{1})" -f $passedTargets, $targetChecks)
    } elseif ($healthOk) {
        $failedTargetsText = if ($failedTargetNames.Count -gt 0) { $failedTargetNames -join ", " } else { "нет" }
        Write-Warn ("Проверка частично успешна ({0}/{1} целей). Проблемные цели: {2}" -f $passedTargets, $targetChecks, $failedTargetsText)
        Add-LogLine -LogPath $LogPath -Text ("Проверка частично успешна ({0}/{1}); проблемы: {2}" -f $passedTargets, $targetChecks, $failedTargetsText)
    } else {
        $failedTargetsText = if ($failedTargetNames.Count -gt 0) { $failedTargetNames -join ", " } else { "нет" }
        Write-Fail ("Проверка после установки не пройдена ({0}/{1} целей). Проблемные цели: {2}" -f $passedTargets, $targetChecks, $failedTargetsText)
        Add-LogLine -LogPath $LogPath -Text ("Проверка после установки не пройдена ({0}/{1}); проблемы: {2}" -f $passedTargets, $targetChecks, $failedTargetsText)
    }

    $report = [PSCustomObject]@{
        checked_at              = (Get-Date).ToString("s")
        expect_service          = $ExpectService
        service_running         = $serviceOk
        process_running         = $processOk
        autostart_enabled       = $autostartOk
        maintenance_enabled     = $maintenanceOk
        voice_hosts_applied     = $voiceHostsOk
        passed_targets          = $passedTargets
        total_targets           = $targetChecks
        critical_targets_passed = $criticalTargetsPassed
        critical_targets_total  = $criticalTargetChecks
        health_ok               = $healthOk
        health_full             = $healthFull
        failed_targets          = @($failedTargetNames)
        targets                 = $targetStatuses
    }

    if (-not [string]::IsNullOrWhiteSpace($StatePath)) {
        Write-JsonFile -Path (Join-Path $StatePath "last-health.json") -Payload $report
    }

    return $report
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

    $payload = [PSCustomObject]@{
        installed_at        = (Get-Date).ToString("s")
        bundle_path         = $BundlePath
        config_name         = $SelectedResult.Config.Name
        config_path         = $SelectedResult.Config.Path
        score               = $SelectedResult.Score
        ok_count            = $SelectedResult.OkCount
        fail_count          = $SelectedResult.FailCount
        unsupported_count   = $SelectedResult.UnsupportedCount
        network_fingerprint = $NetworkFingerprint
        autostart_enabled   = $AutostartEnabled
        maintenance_enabled = $MaintenanceEnabled
        list_state          = $ListResult
        post_check          = $PostCheckResult
    }

    Write-JsonFile -Path (Join-Path $StatePath "selected-config.json") -Payload $payload
}

function Save-ListState {
    param(
        [string]$StatePath,
        [object]$ListResult
    )

    if ($ListResult) {
        Write-JsonFile -Path (Join-Path $StatePath "lists-state.json") -Payload $ListResult
    }
}

function Get-SavedSelectionResult {
    param(
        [string]$BundlePath,
        [string]$StatePath
    )

    $stateFile = Join-Path $StatePath "selected-config.json"
    $state = Read-JsonFile -Path $stateFile
    if (-not $state) {
        throw "Не найдено сохраненное состояние: $stateFile"
    }

    $configPath = Resolve-ConfigPathFromState -BundlePath $BundlePath -State $state
    if ([string]::IsNullOrWhiteSpace($configPath) -or -not (Test-Path -LiteralPath $configPath)) {
        throw "Не удалось восстановить путь к последнему сохраненному конфигу."
    }

    $configName = [string](Get-ObjectPropertyValue -InputObject $state -Name "config_name" -Default ([IO.Path]::GetFileNameWithoutExtension($configPath)))
    $launchPlan = Resolve-ProfileLaunchPlan -BundlePath $BundlePath -ConfigPath $configPath -ProfileName $configName -Mode "restore-selected"
    $winwsArguments = [string]$launchPlan.Arguments
    if ([string]::IsNullOrWhiteSpace($winwsArguments)) {
        throw "Не удалось восстановить аргументы winws для $configName"
    }

    return [PSCustomObject]@{
        Config                = [PSCustomObject]@{
            Name     = $configName
            Path     = $configPath
            Priority = -1
            Tier     = "saved"
            Source   = "saved-state"
        }
        WinwsArguments        = $winwsArguments
        WinwsExePath          = [string]$launchPlan.ExePath
        WinwsWorkingDirectory = [string]$launchPlan.WorkingDirectory
        Score                 = [int](Get-ObjectPropertyValue -InputObject $state -Name "score" -Default -1)
        OkCount               = [int](Get-ObjectPropertyValue -InputObject $state -Name "ok_count" -Default 0)
        FailCount             = [int](Get-ObjectPropertyValue -InputObject $state -Name "fail_count" -Default 0)
        UnsupportedCount      = [int](Get-ObjectPropertyValue -InputObject $state -Name "unsupported_count" -Default 0)
        Phase                 = "saved"
        Details               = @("Восстановлено из сохраненного состояния.")
        SavedState            = $state
    }
}

function Invoke-RestoreWorkflow {
    param(
        [string]$ResolvedRoot,
        [object]$Runtime,
        [string]$BundlePath,
        [string]$CurlPath,
        [string]$NetworkFingerprint
    )

    Write-Title "Быстрое восстановление"
    Set-ScenarioProgress -Step 1 -Stage "Чтение сохраненного состояния" -Detail "Загружаю последний рабочий профиль."

    $savedSelection = Get-SavedSelectionResult -BundlePath $BundlePath -StatePath $Runtime.StatePath
    $savedState = Get-ObjectPropertyValue -InputObject $savedSelection -Name "SavedState" -Default $null
    $enableAutostart = [bool](Get-ObjectPropertyValue -InputObject $savedState -Name "autostart_enabled" -Default $true)
    $enableMaintenance = [bool](Get-ObjectPropertyValue -InputObject $savedState -Name "maintenance_enabled" -Default $true)

    Write-Info ("Восстанавливаю последний сохраненный конфиг: {0}" -f $savedSelection.Config.Name)
    Add-LogLine -LogPath $Runtime.LogPath -Text ("Восстанавливаю последний сохраненный конфиг: {0}" -f $savedSelection.Config.Name)

    Set-ScenarioProgress -Step 2 -Stage "Очистка старого состояния" -Detail "Останавливаю конфликтующие процессы и готовлю сеть."
    Reset-BypassState
    Enable-TcpTimestamps

    Set-ScenarioProgress -Step 3 -Stage "Подготовка окружения" -Detail "Обновляю managed hosts и автообслуживание."
    $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $Runtime.BackupsPath
    if ($enableMaintenance) {
        Register-MaintenanceTasks -ProjectRoot $ResolvedRoot
    } else {
        Unregister-MaintenanceTasks -Quiet | Out-Null
    }

    Set-ScenarioProgress -Step 4 -Stage "Применение профиля" -Detail ("Запускаю профиль: {0}" -f $savedSelection.Config.Name)
    $postCheck = Apply-SelectedConfig `
        -BundlePath $BundlePath `
        -CurlPath $CurlPath `
        -LogPath $Runtime.LogPath `
        -StatePath $Runtime.StatePath `
        -SelectedResult $savedSelection `
        -EnableAutostart $enableAutostart

    $latestListResult = Read-JsonFile -Path (Join-Path $Runtime.StatePath "lists-state.json")
    Save-State -StatePath $Runtime.StatePath -BundlePath $BundlePath -SelectedResult $savedSelection -NetworkFingerprint $NetworkFingerprint -AutostartEnabled $enableAutostart -MaintenanceEnabled $enableMaintenance -ListResult $latestListResult -PostCheckResult $postCheck
    Set-ScenarioProgress -Step 5 -Stage "Итог и сохранение" -Detail "Фиксирую результат и показываю сводку."
    Show-ResultSummary -SelectedResult $savedSelection -ListResult $latestListResult -PostCheckResult $postCheck -NetworkFingerprint $NetworkFingerprint
    Write-Ok ("Источник voice hosts: {0}" -f $hostsResult.source)
    Write-Ok "Быстрое восстановление завершено."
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
    Invoke-SelfDiagnostics -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $runtime.LogPath

    Set-ScenarioProgress -Step 2 -Stage "Очистка окружения" -Detail "Останавливаю конфликтующие службы и процессы."
    Write-Info "Очищаю конфликтующие службы и процессы..."
    Reset-BypassState
    Enable-TcpTimestamps
    Write-Ok "Базовая очистка завершена."

    $listResult = $null
    if (-not $SkipListUpdate) {
        Set-ScenarioProgress -Step 3 -Stage "Обновление списков" -Detail "Синхронизирую host/ipset-листы и пересобираю list-ultimate."
        Write-Info "Обновляю ключевые списки..."
        $listResult = Update-CoreLists -BundlePath $BundlePath
        Save-ListState -StatePath $runtime.StatePath -ListResult $listResult
    } else {
        Set-ScenarioProgress -Step 3 -Stage "Обновление списков" -Detail "Шаг пропущен по параметрам запуска."
        Write-Warn "Обновление списков пропущено."
    }

    Set-ScenarioProgress -Step 4 -Stage "Автоподбор конфига" -Detail "Проверяю профили и выбираю лучший для текущей сети."
    Write-Info "Подбираю лучший конфиг для этой сети..."
    $selected = Select-BestConfig -BundlePath $BundlePath -CurlPath $CurlPath -LogPath $runtime.LogPath -StatePath $runtime.StatePath -SkipTests:$SkipTests -DeepSearch:$DeepSearchMode

    Write-Ok ("Выбран конфиг: {0}" -f $selected.Config.Name)
    Write-Info ("Оценка: {0}" -f $selected.Score)
    Add-LogLine -LogPath $runtime.LogPath -Text ("Выбран конфиг: {0}" -f $selected.Config.Name)

    $enableAutostart = $true
    $enableMaintenance = $true
    $effectiveNoServiceInstall = $NoServiceInstall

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
    $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $runtime.BackupsPath
    $postCheck = $null

    if ($enableMaintenance) {
        Register-MaintenanceTasks -ProjectRoot $ResolvedRoot
    } else {
        Write-Warn "Автоматическое обслуживание выключено."
    }

    Set-ScenarioProgress -Step 6 -Stage "Применение профиля" -Detail ("Запускаю конфиг: {0}" -f $selected.Config.Name)
    $postCheck = Apply-SelectedConfig `
        -BundlePath $BundlePath `
        -CurlPath $CurlPath `
        -LogPath $runtime.LogPath `
        -StatePath $runtime.StatePath `
        -SelectedResult $selected `
        -EnableAutostart (-not $effectiveNoServiceInstall)

    if ((-not $SkipTests) -and (-not (Test-ResultHealthFull -Result $postCheck))) {
        $improvement = Try-ImprovePartialInstallResult `
            -BundlePath $BundlePath `
            -CurlPath $CurlPath `
            -LogPath $runtime.LogPath `
            -StatePath $runtime.StatePath `
            -SelectedResult $selected `
            -PostCheckResult $postCheck `
            -EnableAutostart (-not $effectiveNoServiceInstall)

        if ($improvement) {
            $selected = $improvement.SelectedResult
            $postCheck = $improvement.PostCheckResult
        }
    }

    $latestListResult = if ($listResult) { $listResult } else { Read-JsonFile -Path (Join-Path $runtime.StatePath "lists-state.json") }
    Save-State -StatePath $runtime.StatePath -BundlePath $BundlePath -SelectedResult $selected -NetworkFingerprint $NetworkFingerprint -AutostartEnabled $enableAutostart -MaintenanceEnabled $enableMaintenance -ListResult $latestListResult -PostCheckResult $postCheck
    Set-ScenarioProgress -Step 7 -Stage "Итог и сохранение" -Detail "Показываю сводку и сохраняю результат."
    Show-ResultSummary -SelectedResult $selected -ListResult $latestListResult -PostCheckResult $postCheck -NetworkFingerprint $NetworkFingerprint
    if ($postCheck -and (-not $postCheck.health_full)) {
        Write-Warn "Часть целей всё еще нестабильна. Если Discord или YouTube работают плохо, откройте расширенное меню в GXBRIEL_ZAPRET.cmd."
    }
    Write-Ok ("Источник voice hosts: {0}" -f $hostsResult.source)
    Write-Ok "Состояние сохранено."
    Write-Ok "Готово."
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
    Set-ScenarioProgress -Step 2 -Stage "Очистка обслуживания" -Detail "Удаляю автообслуживание и managed hosts."
    [void](Unregister-MaintenanceTasks)
    [void](Remove-DiscordVoiceHosts)

    foreach ($stateFile in @(
            (Join-Path $Runtime.StatePath "selected-config.json"),
            (Join-Path $Runtime.StatePath "last-health.json"),
            (Join-Path $Runtime.StatePath "lists-state.json")
        )) {
        if (Test-Path -LiteralPath $stateFile) {
            Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
        }
    }

    Set-ScenarioProgress -Step 3 -Stage "Готово" -Detail "Пакет очищен, файлы проекта оставлены на диске."
    Write-Ok "Компоненты службы GXBRIEL_ZAPRET удалены."
    Write-Info "Файлы проекта остаются на диске. GXBRIEL_ZAPRET.cmd можно запустить снова в любой момент."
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
        if ($PostCheckResult.health_full) {
            Write-Ok "Состояние: всё работает"
        } elseif ($PostCheckResult.health_ok) {
            Write-Warn "Состояние: работает частично"
        } else {
            Write-Fail "Состояние: проверка не пройдена"
        }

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
    }
}

function Update-BypassConfigs {
    param(
        [string]$BundlePath,
        [string]$LogPath = ""
    )

    $preConfigsRoot = Join-Path $BundlePath "profiles"
    $archivePath = Join-Path $preConfigsRoot "storage"

    if (-not (Test-Path -LiteralPath $archivePath)) {
        [void](New-Item -ItemType Directory -Path $archivePath -Force)
    }

    $zipUrl = "https://github.com/Priler/zapret_preconfigs_tester/archive/refs/heads/master.zip"
    $tempZip = Join-Path $env:TEMP ("zapret_preconfigs_temp_$PID.zip")
    $tempDir = Join-Path $env:TEMP ("zapret_preconfigs_temp_dir_$PID")

    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $tempDir) { Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue }

    try {
        Add-LogLine -LogPath $LogPath -Text ("Downloading config updates from: {0}" -f $zipUrl)
        Invoke-WebRequest -Uri $zipUrl -OutFile $tempZip -UseBasicParsing -TimeoutSec 50 | Out-Null
        
        if (-not (Test-Path -LiteralPath $tempZip)) {
            throw "Не удалось загрузить ZIP архив обновлений."
        }

        # Use .NET to extract the ZIP
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($tempZip, $tempDir)

        $extractedBatFiles = Get-ChildItem -Path $tempDir -Filter "*.bat" -Recurse
        $newCount = 0
        $updatedCount = 0

        foreach ($file in $extractedBatFiles) {
            $destFileName = $file.Name
            $destPath = Join-Path $archivePath $destFileName
            
            if (Test-Path -LiteralPath $destPath) {
                $existingContent = Get-Content -LiteralPath $destPath -Raw
                $newContent = Get-Content -LiteralPath $file.FullName -Raw
                if ($existingContent -ne $newContent) {
                    Copy-Item -LiteralPath $file.FullName -Destination $destPath -Force
                    $updatedCount++
                }
            } else {
                Copy-Item -LiteralPath $file.FullName -Destination $destPath -Force
                $newCount++
            }
        }

        $message = "Обновление конфигураций завершено: добавлено {0} новых, обновлено {1} существующих." -f $newCount, $updatedCount
        Add-LogLine -LogPath $LogPath -Text $message
        Write-Ok $message
        return [PSCustomObject]@{
            success         = $true
            new_configs     = $newCount
            updated_configs = $updatedCount
            error           = ""
        }
    } catch {
        $err = $_.Exception.Message
        Add-LogLine -LogPath $LogPath -Text ("Ошибка обновления пре-конфигов: {0}" -f $err)
        Write-Warn ("Не удалось обновить конфигурации: {0}" -f $err)
        return [PSCustomObject]@{
            success         = $false
            new_configs     = 0
            updated_configs = 0
            error           = $err
        }
    } finally {
        if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $tempDir) { Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Show-Banner
Write-Title "GXBRIEL_ZAPRET Установщик"
Assert-Admin

$resolvedRoot = Resolve-FullLiteralPath -Path $RootPath
$runtime = New-RuntimeLayout -BasePath $resolvedRoot
$bundlePath = Resolve-BundlePath -BasePath $resolvedRoot
$curlPath = Get-CurlPath -BundlePath $bundlePath
$networkFingerprint = Get-NetworkFingerprint

Add-LogLine -LogPath $runtime.LogPath -Text ("Root path            : {0}" -f $resolvedRoot)
Add-LogLine -LogPath $runtime.LogPath -Text ("Core path            : {0}" -f $bundlePath)
Add-LogLine -LogPath $runtime.LogPath -Text ("Curl path            : {0}" -f $curlPath)
Add-LogLine -LogPath $runtime.LogPath -Text ("Network fingerprint  : {0}" -f $networkFingerprint)

Write-Info ("Обнаружен рабочий пакет: {0}" -f $bundlePath)
Write-Info ("Файл лога: {0}" -f $runtime.LogPath)

if ($CheckOnly) {
    Initialize-ScenarioProgress -Scenario "Проверка состояния" -TotalSteps 2
    Set-ScenarioProgress -Step 1 -Stage "Проверка состояния" -Detail "Проверяю службу, процесс и доступность целей."
    $checkResult = Run-PostInstallChecks -CurlPath $curlPath -LogPath $runtime.LogPath -StatePath $runtime.StatePath -ExpectService:$true
    Set-ScenarioProgress -Step 2 -Stage "Итог" -Detail "Показываю сводку по текущему состоянию."
    Show-ResultSummary -SelectedResult $null -ListResult (Read-JsonFile -Path (Join-Path $runtime.StatePath "lists-state.json")) -PostCheckResult $checkResult -NetworkFingerprint $networkFingerprint
    Write-Ok "Проверка завершена."
    Close-LogPanel
    return
}

if ($RestoreOnly) {
    Initialize-ScenarioProgress -Scenario "Быстрое восстановление" -TotalSteps 5
    Invoke-RestoreWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime -BundlePath $bundlePath -CurlPath $curlPath -NetworkFingerprint $networkFingerprint
    Close-LogPanel
    return
}

if ($MaintenanceOnly) {
    Initialize-ScenarioProgress -Scenario "Обслуживание" -TotalSteps 4
    Write-Title "Обслуживание"
    Set-ScenarioProgress -Step 1 -Stage "Обновление списков" -Detail "Скачиваю актуальные списки и пересобираю list-ultimate."
    $listResult = Update-CoreLists -BundlePath $bundlePath
    Save-ListState -StatePath $runtime.StatePath -ListResult $listResult
    Set-ScenarioProgress -Step 2 -Stage "Voice hosts" -Detail "Актуализирую managed hosts для Discord voice."
    $hostsResult = Ensure-DiscordVoiceHosts -BackupDir $runtime.BackupsPath
    Set-ScenarioProgress -Step 3 -Stage "Перезапуск службы" -Detail "Применяю обновленные данные к активной службе."
    Restart-ZapretServiceIfInstalled
    Set-ScenarioProgress -Step 4 -Stage "Проверка" -Detail "Проверяю доступность целевых сервисов."
    $postCheck = Run-PostInstallChecks -CurlPath $curlPath -LogPath $runtime.LogPath -StatePath $runtime.StatePath -ExpectService:$true
    Show-ResultSummary -SelectedResult $null -ListResult $listResult -PostCheckResult $postCheck -NetworkFingerprint $networkFingerprint
    Write-Ok ("Обслуживание завершено. Источник voice hosts: {0}" -f $hostsResult.source)
    Close-LogPanel
    return
}

if ($UninstallOnly) {
    Initialize-ScenarioProgress -Scenario "Удаление" -TotalSteps 3
    Invoke-UninstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime
    Close-LogPanel
    return
}

if ($RepairOnly) {
    Initialize-ScenarioProgress -Scenario "Восстановление" -TotalSteps 7
    Write-Title "Восстановление"
    Invoke-InstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime -BundlePath $bundlePath -CurlPath $curlPath -NetworkFingerprint $networkFingerprint -DeepSearchMode:$DeepSearch -ForceDefaults
    Close-LogPanel
    return
}

Initialize-ScenarioProgress -Scenario "Установка" -TotalSteps 7
Invoke-InstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime -BundlePath $bundlePath -CurlPath $curlPath -NetworkFingerprint $networkFingerprint -DeepSearchMode:$DeepSearch
Close-LogPanel

if ($UninstallOnly) {
    Initialize-ScenarioProgress -Scenario "Удаление" -TotalSteps 3
    Invoke-UninstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime
    Close-LogPanel
    return
}

if ($RepairOnly) {
    Initialize-ScenarioProgress -Scenario "Восстановление" -TotalSteps 7
    Write-Title "Восстановление"
    Invoke-InstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime -BundlePath $bundlePath -CurlPath $curlPath -NetworkFingerprint $networkFingerprint -DeepSearchMode:$DeepSearch -ForceDefaults
    Close-LogPanel
    return
}

Initialize-ScenarioProgress -Scenario "Установка" -TotalSteps 7
Invoke-InstallWorkflow -ResolvedRoot $resolvedRoot -Runtime $runtime -BundlePath $bundlePath -CurlPath $curlPath -NetworkFingerprint $networkFingerprint -DeepSearchMode:$DeepSearch
Close-LogPanel
