param(
    [string]$ProjectRoot,
    [string]$Action = '',
    [string]$Value = ''
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)

if ([string]::IsNullOrWhiteSpace($ProjectRoot)) {
    $ProjectRoot = Split-Path -Parent $PSScriptRoot
}
$ProjectRoot = [System.IO.Path]::GetFullPath($ProjectRoot)
$launcher = Join-Path $ProjectRoot 'GXBRIEL_ZAPRET.cmd'
$engine = Join-Path $ProjectRoot 'GX_ENGINE.ps1'
$updateScript = Join-Path $PSScriptRoot 'update-lists.ps1'
$captureScript = Join-Path $PSScriptRoot 'capture-and-update.ps1'
$tasksScript = Join-Path $PSScriptRoot 'manage-tasks.ps1'
$projectTestScript = Join-Path $PSScriptRoot 'test-project-invariants.ps1'
$selectionTestScript = Join-Path $PSScriptRoot 'test-selection-invariants.ps1'
$interactive = [string]::IsNullOrWhiteSpace($Action)
$consoleErrorLog = Join-Path $ProjectRoot 'logs\console-errors.log'

function Write-ConsoleErrorLog {
    param([object]$ErrorRecord)

    try {
        $directory = Split-Path -Parent $consoleErrorLog
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($directory)
        }
        $message = if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) {
            '{0} | {1} | {2}' -f (Get-Date).ToString('s'), $ErrorRecord.Exception.Message, $ErrorRecord.ScriptStackTrace
        } else {
            '{0} | {1}' -f (Get-Date).ToString('s'), [string]$ErrorRecord
        }
        [IO.File]::AppendAllText($consoleErrorLog, $message + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
    } catch {
    }
}

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Test-LeagueRunning {
    $names = @('LeagueClient', 'LeagueClientUx', 'League of Legends', 'RiotClientServices', 'RiotClientUx')
    return $null -ne (Get-Process -ErrorAction SilentlyContinue | Where-Object { $names -contains $_.ProcessName } | Select-Object -First 1)
}

function Test-LeagueGameRunning {
    return ($null -ne (Get-Process -Name 'League of Legends' -ErrorAction SilentlyContinue | Select-Object -First 1))
}

function Confirm-DefaultYes {
    param([string]$Question)

    $answer = Read-Host "$Question [Y/n]"
    if ([string]::IsNullOrWhiteSpace($answer)) {
        return $true
    }
    return ($answer.Trim() -match '^(?i:y|yes|д|да)$')
}

function Confirm-DisruptiveAction {
    param([string]$ActionName)

    if (Test-LeagueGameRunning) {
        throw "Идёт матч League. Действие '$ActionName' заблокировано; сейчас безопасно только обновление списков."
    }
    if (Test-Path -LiteralPath (Join-Path $ProjectRoot 'profiles\bin\gmode.flag')) {
        if (-not (Confirm-DefaultYes -Question "$ActionName перезапустит runtime. Продолжить?")) {
            Write-Host 'Действие отменено.' -ForegroundColor Yellow
            return $false
        }
        $env:GX_ALLOW_DISRUPTIVE_VERIFY = '1'
    }
    return $true
}

function Get-TaskLabel {
    param([string]$Name)
    $task = Get-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue
    if ($task) { return "ON/$($task.State)" }
    return 'OFF'
}

function Get-PropertyValueSafe {
    param(
        [object]$InputObject,
        [string]$Name,
        $Default = $null
    )

    if ($null -eq $InputObject) { return $Default }
    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) { return $Default }
    return $property.Value
}

function Get-WorkProfileFiles {
    $workPath = Join-Path $ProjectRoot 'profiles\work'
    if (-not (Test-Path -LiteralPath $workPath -PathType Container)) {
        return @()
    }

    return @(Get-ChildItem -LiteralPath $workPath -File -Filter '*.bat' -ErrorAction SilentlyContinue | Sort-Object Name)
}

function Resolve-WorkProfilePathByName {
    param([string]$ProfileName)

    if ([string]::IsNullOrWhiteSpace($ProfileName)) {
        return ''
    }

    $match = Get-WorkProfileFiles | Where-Object {
        $_.BaseName -ieq $ProfileName -or $_.Name -ieq $ProfileName
    } | Select-Object -First 1

    if ($match) {
        return $match.FullName
    }

    return ''
}

function Test-ZapretServiceOwnedByProject {
    param(
        [object]$ServiceKey,
        [string]$Root
    )

    $normalizedRoot = $Root.TrimEnd('\')
    $serviceBundle = [string](Get-PropertyValueSafe -InputObject $ServiceKey -Name 'zapret-bundle' -Default '')
    if (-not [string]::IsNullOrWhiteSpace($serviceBundle)) {
        return ($serviceBundle.TrimEnd('\') -ieq $normalizedRoot)
    }

    $imagePath = [string](Get-PropertyValueSafe -InputObject $ServiceKey -Name 'ImagePath' -Default '')
    return (-not [string]::IsNullOrWhiteSpace($imagePath) -and
        $imagePath.IndexOf($normalizedRoot + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0)
}

function Get-UniversalAutostartInfo {
    $service = Get-Service -Name 'zapret' -ErrorAction SilentlyContinue
    $state = $null
    $statePath = Join-Path $ProjectRoot 'config\autostart-state.json'
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        try { $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } catch {}
    }

    $stateProfile = [string](Get-PropertyValueSafe -InputObject $state -Name 'autostart_profile' -Default '')
    $stateProfilePath = [string](Get-PropertyValueSafe -InputObject $state -Name 'autostart_profile_path' -Default '')
    $profile = '-'
    $status = 'OFF'
    $profilePath = ''
    $taskName = [string](Get-PropertyValueSafe -InputObject $state -Name 'entry_name' -Default 'GXBRIEL_ZAPRET_Autostart')
    if ([string]::IsNullOrWhiteSpace($taskName)) {
        $taskName = 'GXBRIEL_ZAPRET_Autostart'
    }
    $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    $taskState = if ($task) { [string]$task.State } else { '' }
    $taskActions = @(if ($task) { $task.Actions } else { @() })
    $taskCommand = if ($taskActions.Count -gt 0) {
        ('"{0}" {1}' -f [string]$taskActions[0].Execute, [string]$taskActions[0].Arguments).Trim()
    } else {
        ''
    }
    $taskOwnedByProject = $task -and (
        $taskCommand.IndexOf($ProjectRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0
    )
    $ownedWinwsCount = @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue | Where-Object {
        $commandLine = [string]$_.CommandLine
        $executablePath = [string]$_.ExecutablePath
        (-not [string]::IsNullOrWhiteSpace($commandLine) -and $commandLine.IndexOf($ProjectRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0) -or
        (-not [string]::IsNullOrWhiteSpace($executablePath) -and $executablePath.StartsWith($ProjectRoot, [StringComparison]::OrdinalIgnoreCase))
    }).Count

    if ($service) {
        $serviceKey = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\zapret' -ErrorAction SilentlyContinue
        $start = [int](Get-PropertyValueSafe -InputObject $serviceKey -Name 'Start' -Default 3)
        $serviceProfile = [string](Get-PropertyValueSafe -InputObject $serviceKey -Name 'zapret-profile' -Default '')
        if (-not [string]::IsNullOrWhiteSpace($serviceProfile)) {
            $profile = $serviceProfile
        } elseif (-not [string]::IsNullOrWhiteSpace($stateProfile)) {
            $profile = $stateProfile
        }
        $profilePath = Resolve-WorkProfilePathByName -ProfileName $profile
        if ([string]::IsNullOrWhiteSpace($profilePath) -and -not [string]::IsNullOrWhiteSpace($stateProfilePath) -and (Test-Path -LiteralPath $stateProfilePath -PathType Leaf)) {
            $profilePath = $stateProfilePath
        }
        if (-not (Test-ZapretServiceOwnedByProject -ServiceKey $serviceKey -Root $ProjectRoot)) {
            $status = "STALE/$($service.Status)"
        } elseif ([string]::IsNullOrWhiteSpace($profilePath)) {
            $status = "BROKEN/$($service.Status)"
        } elseif (-not [string]::IsNullOrWhiteSpace($stateProfile) -and -not [string]::IsNullOrWhiteSpace($serviceProfile) -and $stateProfile -ne $serviceProfile) {
            $status = "STALE/$($service.Status)"
        } elseif ($start -eq 2 -and $service.Status -eq 'Running') {
            $status = 'ON/Running'
        } else {
            $status = "BROKEN/$($service.Status)"
        }
    } elseif ($task) {
        if (-not [string]::IsNullOrWhiteSpace($stateProfile)) {
            $profile = $stateProfile
        }
        $profilePath = Resolve-WorkProfilePathByName -ProfileName $profile
        if ([string]::IsNullOrWhiteSpace($profilePath) -and -not [string]::IsNullOrWhiteSpace($stateProfilePath) -and (Test-Path -LiteralPath $stateProfilePath -PathType Leaf)) {
            $profilePath = $stateProfilePath
        }

        $runtimeState = if ($ownedWinwsCount -gt 0) { 'Running' } elseif (-not [string]::IsNullOrWhiteSpace($taskState)) { $taskState } else { 'Unknown' }
        if (-not $taskOwnedByProject) {
            $status = "STALE/$runtimeState"
        } elseif ([string]::IsNullOrWhiteSpace($profilePath)) {
            $status = "STALE/$runtimeState"
        } elseif ($ownedWinwsCount -gt 0 -or $taskState -eq 'Running') {
            $status = 'ON/Running'
        } else {
            $status = "BROKEN/$runtimeState"
        }
    }

    return [PSCustomObject]@{
        Status = $status
        Profile = $(if ([string]::IsNullOrWhiteSpace($profile)) { '-' } else { $profile })
        ProfilePath = $profilePath
    }
}

function Test-RuntimeStateFromAnotherComputer {
    $bootstrapPath = Join-Path $ProjectRoot 'config\runtime-bootstrap.json'
    if (-not (Test-Path -LiteralPath $bootstrapPath -PathType Leaf)) { return $false }
    try {
        $bootstrap = Get-Content -LiteralPath $bootstrapPath -Raw | ConvertFrom-Json
        $savedMachineId = [string](Get-PropertyValueSafe -InputObject $bootstrap -Name 'machine_id' -Default '')
        $currentMachineId = [string](Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name 'MachineGuid' -ErrorAction Stop)
        return (-not [string]::IsNullOrWhiteSpace($savedMachineId) -and -not [string]::IsNullOrWhiteSpace($currentMachineId) -and $savedMachineId -ne $currentMachineId)
    } catch {
        $savedComputer = [string](Get-PropertyValueSafe -InputObject $bootstrap -Name 'computer_name' -Default '')
        return (-not [string]::IsNullOrWhiteSpace($savedComputer) -and $savedComputer -ne $env:COMPUTERNAME)
    }
}

function Get-UniversalAutostartLabel {
    return [string](Get-UniversalAutostartInfo).Status
}

function Assert-PortableHost {
    if ($env:OS -ne 'Windows_NT') {
        throw 'GXBRIEL_ZAPRET поддерживает только Windows.'
    }
    if ([Environment]::OSVersion.Version.Major -lt 10) {
        throw 'Требуется Windows 10 или Windows 11.'
    }
    if (-not [Environment]::Is64BitOperatingSystem) {
        throw 'Эта сборка содержит x64 winws/WinDivert и требует 64-битную Windows 10/11.'
    }
    $nativeArchitecture = if (-not [string]::IsNullOrWhiteSpace($env:PROCESSOR_ARCHITEW6432)) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($nativeArchitecture -ne 'AMD64') {
        throw "Эта сборка поддерживает только x64 (AMD64), текущая архитектура: $nativeArchitecture."
    }
    if ($PSVersionTable.PSVersion.Major -lt 5) {
        throw 'Требуется Windows PowerShell 5.1 или новее.'
    }
    if ($ProjectRoot.StartsWith('\\')) {
        throw 'Запуск с сетевого UNC-пути не поддерживается. Скопируйте папку на локальный диск.'
    }

    $requiredPaths = @(
        'GX_ENGINE.ps1',
        'tools\manage-tasks.ps1',
        'tools\update-lists.ps1',
        'tools\capture-and-update.ps1',
        'tools\import-blitzfix.ps1',
        'services\control-center.ps1',
        'services\gx-core.psm1',
        'services\gx-base-source.ps1',
        'diagnostics\gx-strict.ps1',
        'diagnostics\core-parser.ps1',
        'diagnostics\network-probes.ps1',
        'core\winws.exe',
        'core\WinDivert.dll',
        'core\WinDivert64.sys',
        'core\cygwin\usr\local\bin\curl.exe',
        'profiles\bin\winws.exe',
        'profiles\bin\WinDivert.dll',
        'profiles\bin\WinDivert64.sys',
        'profiles\bin\cygwin1.dll',
        'profiles\bin\autohostlist.txt',
        'profiles\bin\quic_initial_dbankcloud_ru.bin',
        'profiles\bin\quic_initial_www_google_com.bin',
        'profiles\bin\stun.bin',
        'profiles\bin\tls_clienthello_4pda_to.bin',
        'profiles\bin\tls_clienthello_max_ru.bin',
        'profiles\bin\tls_clienthello_www_google_com.bin',
        'profiles\lists\selected.txt',
        'profiles\lists\list-ultimate.txt',
        'profiles\lists\list-lol-base.txt',
        'profiles\lists\ipset-lol-base.txt',
        'profiles\lists\list-lol-discovered.txt',
        'profiles\lists\ipset-lol-discovered.txt',
        'profiles\lists\lol-domain-suffixes.txt',
        'profiles\lists\ipset-all.txt',
        'profiles\lists\ipset-cloudflare.txt',
        'profiles\lists\ipset-discord.txt',
        'profiles\lists\ipset-exclude.txt',
        'profiles\lists\ipset-exclude-user.txt',
        'profiles\lists\list-exclude.txt',
        'profiles\lists\list-exclude-user.txt',
        'profiles\lists\list-general.txt',
        'profiles\lists\list-general-user.txt',
        'profiles\lists\list-google.txt',
        'profiles\lists\list-lol.txt',
        'BlitzFix\tools\blitzfix-trace.ps1'
    )
    $missing = @($requiredPaths | Where-Object { -not (Test-Path -LiteralPath (Join-Path $ProjectRoot $_) -PathType Leaf) })
    if ($missing.Count -gt 0) {
        throw "Пакет скопирован не полностью. Отсутствуют файлы: $($missing -join ', ')"
    }

    $profileCount = @(Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'profiles') -Recurse -File -Filter '*.bat' -ErrorAction SilentlyContinue).Count
    if ($profileCount -eq 0) {
        throw 'Пакет скопирован не полностью: не найдено ни одного профиля .bat.'
    }
}

function Reset-ImportedGameModeFlag {
    $flagPath = Join-Path $ProjectRoot 'profiles\bin\gmode.flag'
    if (-not (Test-Path -LiteralPath $flagPath -PathType Leaf)) {
        return
    }

    $bootstrapPath = Join-Path $ProjectRoot 'config\runtime-bootstrap.json'
    $belongsToThisComputer = $false
    if (Test-Path -LiteralPath $bootstrapPath -PathType Leaf) {
        try {
            $bootstrap = Get-Content -LiteralPath $bootstrapPath -Raw -ErrorAction Stop | ConvertFrom-Json
            $savedMachineId = [string]$bootstrap.machine_id
            $savedComputerName = [string]$bootstrap.computer_name
            $currentMachineId = [string](Get-ItemPropertyValue -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name 'MachineGuid' -ErrorAction SilentlyContinue)
            if (-not [string]::IsNullOrWhiteSpace($savedMachineId)) {
                $belongsToThisComputer = ($savedMachineId -eq $currentMachineId)
            } elseif (-not [string]::IsNullOrWhiteSpace($savedComputerName)) {
                $belongsToThisComputer = ($savedComputerName -eq $env:COMPUTERNAME)
            }
        } catch {
        }
    }

    if (-not $belongsToThisComputer) {
        try {
            Remove-Item -LiteralPath $flagPath -Force -ErrorAction Stop
        } catch {
            if (Test-Administrator) {
                throw "Не удалось сбросить перенесённый игровой режим: $($_.Exception.Message)"
            }
        }
    }
}

function Get-EntryCount {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return 0 }
    return @(Get-Content -LiteralPath $Path | Where-Object { $_.Trim() -and -not $_.Trim().StartsWith('#') -and -not $_.Trim().StartsWith(';') }).Count
}

function Wait-Menu {
    if ($interactive) {
        Write-Host ''
        [void](Read-Host 'Нажмите Enter для возврата')
    }
}

function Read-MenuValue {
    param([string]$Prompt)

    $value = Read-Host $Prompt
    if ($null -eq $value) { return '0' }
    return ([string]$value).Trim()
}

function Resolve-CaptureDuration {
    param(
        [string]$RequestedValue,
        [int]$DefaultValue
    )

    if ([string]::IsNullOrWhiteSpace($RequestedValue) -or $RequestedValue -eq 'nopause') {
        return $DefaultValue
    }
    $duration = 0
    if (-not [int]::TryParse($RequestedValue, [ref]$duration) -or $duration -lt 10 -or $duration -gt 3600) {
        throw 'Длительность сбора должна быть целым числом от 10 до 3600 секунд.'
    }
    return $duration
}

function Invoke-Elevated {
    param([string]$ElevatedAction, [string]$ElevatedValue = '')
    if (Test-Administrator) {
        Invoke-UserAction -Name $ElevatedAction -Argument $ElevatedValue
        return
    }
    $arguments = @('/d', '/c', ('""{0}" {1} "{2}""' -f $launcher, $ElevatedAction, $ElevatedValue))
    Start-Process -FilePath $env:ComSpec -ArgumentList $arguments -WorkingDirectory $ProjectRoot -Verb RunAs | Out-Null
    Write-Host 'Открыто отдельное окно с правами администратора.' -ForegroundColor Yellow
}

function Start-ElevatedInteractiveConsole {
    $argumentLine = '-NoLogo -NoProfile -ExecutionPolicy Bypass -File "{0}" -ProjectRoot "{1}"' -f $PSCommandPath, $ProjectRoot
    Start-Process -FilePath 'powershell.exe' -ArgumentList $argumentLine -WorkingDirectory $ProjectRoot -Verb RunAs | Out-Null
}

function Invoke-Engine {
    param(
        [string]$Mode,
        [string]$ProfilePath = '',
        [string]$ProfileName = ''
    )

    $engineArguments = @(
        '-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', $engine,
        '-RootPath', $ProjectRoot,
        '-Mode', $Mode,
        '-NoPause'
    )
    if (-not [string]::IsNullOrWhiteSpace($ProfilePath)) {
        $engineArguments += @('-ProfilePath', $ProfilePath)
    }
    if (-not [string]::IsNullOrWhiteSpace($ProfileName)) {
        $engineArguments += @('-ProfileName', $ProfileName)
    }

    & powershell.exe @engineArguments
    if ($LASTEXITCODE -ne 0) { throw "Engine mode '$Mode' failed: $LASTEXITCODE" }
}

function Restore-MovedBundleAutostart {
    # A Windows service cannot use a relative executable path.  When this
    # folder is moved, repair the service from the profile saved in this copy.
    # Never replace a service that was not created by this bundle state.
    if ($Action -in @('stop', 'disable', 'uninstall', 'autostart-off')) {
        return
    }

    # Task Scheduler is the active autostart backend on this installation.
    # Do not treat a missing legacy service registry key as a moved bundle.
    $currentAutostart = Get-UniversalAutostartInfo
    $statePath = Join-Path $ProjectRoot 'config\autostart-state.json'
    $state = $null
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        try { $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } catch {}
    }
    $stateEnabled = [bool](Get-PropertyValueSafe -InputObject $state -Name 'autostart_enabled' -Default $false)
    $entryName = [string](Get-PropertyValueSafe -InputObject $state -Name 'entry_name' -Default '')
    $taskExists = (-not [string]::IsNullOrWhiteSpace($entryName)) -and
        ($null -ne (Get-ScheduledTask -TaskName $entryName -ErrorAction SilentlyContinue))
    if ($currentAutostart.Status -eq 'ON/Running' -or ($stateEnabled -and $taskExists)) {
        return
    }

    if (Test-RuntimeStateFromAnotherComputer) {
        Write-Host 'Обнаружен новый ПК: старый профиль и автозапуск не импортируются. Сначала выполните пункт 1.' -ForegroundColor Yellow
        return
    }

    $stateFile = Join-Path $ProjectRoot 'config\autostart-state.json'
    if (-not (Test-Path -LiteralPath $stateFile -PathType Leaf)) {
        return
    }

    try {
        $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
        if (-not [bool](Get-PropertyValueSafe -InputObject $state -Name 'autostart_enabled' -Default $false)) {
            return
        }

        $serviceKey = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\zapret' -ErrorAction SilentlyContinue
        $savedCommand = [string](Get-PropertyValueSafe -InputObject $state -Name 'entry_command' -Default '')
        $currentCommand = [string](Get-PropertyValueSafe -InputObject $serviceKey -Name 'ImagePath' -Default '')
        if ($serviceKey -and -not [string]::IsNullOrWhiteSpace($savedCommand) -and ($currentCommand -ne $savedCommand) -and
            -not (Test-ZapretServiceOwnedByProject -ServiceKey $serviceKey -Root $ProjectRoot)) {
            Write-Host 'Обнаружена чужая служба zapret; переносимый автозапуск не изменён.' -ForegroundColor Yellow
            return
        }

        $serviceOwnedByCurrentProject = $serviceKey -and (Test-ZapretServiceOwnedByProject -ServiceKey $serviceKey -Root $ProjectRoot)
        $needsPathRebind = (-not $serviceKey) -or (-not $serviceOwnedByCurrentProject)
        if ($needsPathRebind) {
            Write-Host 'Папка перенесена: пересоздаю автозапуск для текущего пути...' -ForegroundColor Yellow
            Invoke-Engine 'autostart-repair'
            $reboundServiceKey = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\zapret' -ErrorAction SilentlyContinue
            if (-not $reboundServiceKey -or -not (Test-ZapretServiceOwnedByProject -ServiceKey $reboundServiceKey -Root $ProjectRoot)) {
                throw 'Автозапуск не удалось восстановить для текущей папки.'
            }
            Write-Host 'Автозапуск перенесён и запущен.' -ForegroundColor Green
        }
    } catch {
        throw "Не удалось восстановить переносимый автозапуск: $($_.Exception.Message)"
    }
}

function Invoke-ProjectSelfTest {
    foreach ($scriptPath in @($projectTestScript, $selectionTestScript)) {
        & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $scriptPath -ProjectRoot $ProjectRoot
        if ($LASTEXITCODE -ne 0) {
            throw "Self-test failed: $scriptPath (exit $LASTEXITCODE)"
        }
    }
}

function Get-WinwsOwnershipSummary {
    $ours = 0
    $foreign = 0
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name='winws.exe'" -ErrorAction SilentlyContinue)) {
        $executablePath = [string]$process.ExecutablePath
        $commandLine = [string]$process.CommandLine
        $owned = (-not [string]::IsNullOrWhiteSpace($executablePath) -and $executablePath.StartsWith($ProjectRoot, [StringComparison]::OrdinalIgnoreCase)) -or
            (-not [string]::IsNullOrWhiteSpace($commandLine) -and $commandLine.IndexOf($ProjectRoot, [StringComparison]::OrdinalIgnoreCase) -ge 0)
        if ($owned) { $ours++ } else { $foreign++ }
    }
    return [PSCustomObject]@{ Ours = $ours; Foreign = $foreign }
}

function Show-Header {
    Clear-Host
    $lists = Join-Path $ProjectRoot 'profiles\lists'
    $leagueGameRunning = Test-LeagueGameRunning
    $riotClientRunning = Test-LeagueRunning
    $league = if ($leagueGameRunning) { 'ИДЁТ МАТЧ (безопасен только сбор 4)' } elseif ($riotClientRunning) { 'Клиент открыт (игры нет)' } else { 'Не запущен' }
    $winws = Get-WinwsOwnershipSummary
    $autostart = Get-UniversalAutostartInfo
    $lolDomains = Get-EntryCount -Path (Join-Path $lists 'list-lol.txt')
    $lolIps = Get-EntryCount -Path (Join-Path $lists 'ipset-lol.txt')
    $general = Get-EntryCount -Path (Join-Path $lists 'list-ultimate.txt')
    $workProfiles = @(Get-WorkProfileFiles | Select-Object -ExpandProperty BaseName)

    Write-Host ' ┌──────────────────────────────────────────────────────────┐' -ForegroundColor DarkCyan
    Write-Host ' │                      GXBRIEL_ZAPRET                      │' -ForegroundColor Cyan
    Write-Host ' │         Windows Bypass Manager & Performance Suite       │' -ForegroundColor DarkGray
    Write-Host ' └──────────────────────────────────────────────────────────┘' -ForegroundColor DarkCyan
    
    Write-Host ' ┌─ СТАТУС СИСТЕМЫ ─────────────────────────────────────────┐' -ForegroundColor DarkCyan
    
    $autostartColor = if ($autostart.Status -match 'ON') { 'Green' } else { 'Yellow' }
    Write-Host -NoNewline ' │  ● Автозапуск   : ' -ForegroundColor DarkGray
    Write-Host -NoNewline ($autostart.Status.PadRight(12)) -ForegroundColor $autostartColor
    Write-Host (" | Профиль: {0}" -f $autostart.Profile) -ForegroundColor Gray
    
    $workCount = $workProfiles.Count
    $workColor = if ($workCount -gt 0) { 'Green' } else { 'DarkGray' }
    $workText = if ($workCount -gt 0) { ("{0} профил. ({1})" -f $workCount, ($workProfiles -join ', ')) } else { 'пусто (требуется пункт 1)' }
    Write-Host -NoNewline ' │  ● WORK база    : ' -ForegroundColor DarkGray
    Write-Host $workText -ForegroundColor $workColor
    
    $winwsColor = if ($winws.Foreign -gt 0) { 'Yellow' } else { 'Gray' }
    Write-Host -NoNewline ' │  ● winws.exe    : ' -ForegroundColor DarkGray
    Write-Host ("наших: {0} | сторонних: {1}" -f $winws.Ours, $winws.Foreign) -ForegroundColor $winwsColor
    
    Write-Host -NoNewline ' │  ● База доменов : ' -ForegroundColor DarkGray
    Write-Host ("Общих: {0} | LoL/Riot: {1} дом. / {2} IP" -f $general, $lolDomains, $lolIps) -ForegroundColor Gray

    $leagueColor = if ($leagueGameRunning) { 'Yellow' } elseif ($riotClientRunning) { 'Cyan' } else { 'DarkGray' }
    Write-Host -NoNewline ' │  ● Riot / LoL   : ' -ForegroundColor DarkGray
    Write-Host $league -ForegroundColor $leagueColor

    Write-Host ' └──────────────────────────────────────────────────────────┘' -ForegroundColor DarkCyan
    
    if ($autostart.Status -eq 'OFF' -or (Test-RuntimeStateFromAnotherComputer)) {
        Write-Host ' 💡 Совет: на новом ПК сначала пункт 1 (подбор профиля), затем пункт 5 (включить автозапуск).' -ForegroundColor Yellow
    }
    Write-Host ''
}

function Show-CustomMenu {
    while ($true) {
        Show-Header
        Write-Host ' [ПОЛЬЗОВАТЕЛЬСКИЕ СПИСКИ И ДОМЕНЫ]' -ForegroundColor White
        Write-Host '  1  Добавить общий домен Discord / YouTube / Web' -ForegroundColor Cyan
        Write-Host '  2  Добавить домен Riot / LoL / Blitz / Rockstar' -ForegroundColor Cyan
        Write-Host '  3  Добавить публичный IPv4 Riot / LoL' -ForegroundColor Cyan
        Write-Host '  4  Открыть папку списков в Проводнике' -ForegroundColor Gray
        Write-Host '  0  Назад' -ForegroundColor DarkGray
        Write-Host ''
        $choice = Read-MenuValue 'Выбор'
        switch ($choice) {
            '1' { $entry = Read-Host 'Домен'; if ($entry) { & $updateScript -ProjectRoot $ProjectRoot -AddDomain $entry -DomainScope General -SkipRemote }; Wait-Menu }
            '2' { $entry = Read-Host 'Домен'; if ($entry) { & $updateScript -ProjectRoot $ProjectRoot -AddDomain $entry -DomainScope Lol -SkipRemote }; Wait-Menu }
            '3' { $entry = Read-Host 'Публичный IPv4'; if ($entry) { & $updateScript -ProjectRoot $ProjectRoot -AddIp $entry -SkipRemote }; Wait-Menu }
            '4' { Start-Process explorer.exe -ArgumentList ('"{0}"' -f (Join-Path $ProjectRoot 'profiles\lists')) | Out-Null }
            '0' { return }
        }
    }
}

function Show-TaskMenu {
    while ($true) {
        Show-Header
        Write-Host ' [АВТОМАТИЗАЦИЯ WINDOWS]' -ForegroundColor White
        Write-Host '  1  Удалить старую задачу автосбора доменов/IP' -ForegroundColor Yellow
        Write-Host '  2  Показать статус автоматизации' -ForegroundColor Cyan
        Write-Host '  0  Назад' -ForegroundColor DarkGray
        Write-Host ''
        $choice = Read-MenuValue 'Выбор'
        switch ($choice) {
            '1' { Invoke-Elevated -ElevatedAction 'task-updates-off'; Wait-Menu }
            '2' { & $tasksScript -ProjectRoot $ProjectRoot -Action status; Wait-Menu }
            '0' { return }
        }
    }
}

function Show-AutostartMenu {
    while ($true) {
        Show-Header
        Write-Host ' [УПРАВЛЕНИЕ АВТОЗАПУСКОМ И СЛУЖБОЙ]' -ForegroundColor White
        Write-Host '  1  Включить / восстановить автозапуск службы' -ForegroundColor Green
        Write-Host '  2  Назначить в службу конкретный профиль из WORK' -ForegroundColor Cyan
        Write-Host '  3  Отключить автозапуск и остановить службу' -ForegroundColor Yellow
        Write-Host '  4  Показать подробный диагностический статус' -ForegroundColor Gray
        $profiles = @(Get-WorkProfileFiles)
        if ($profiles.Count -gt 0) {
            Write-Host ''
            Write-Host ' Доступные WORK-профили:' -ForegroundColor Cyan
            for ($i = 0; $i -lt $profiles.Count; $i++) {
                Write-Host ("   [{0}] {1}" -f ($i + 1), $profiles[$i].BaseName) -ForegroundColor Gray
            }
        }
        Write-Host ''
        Write-Host '  0  Назад' -ForegroundColor DarkGray
        Write-Host ''
        $choice = Read-MenuValue 'Выбор'
        switch ($choice) {
            '1' { Invoke-UserAction 'autostart'; Wait-Menu }
            '2' { Invoke-UserAction 'autostart-select-work'; Wait-Menu }
            '3' { Invoke-UserAction 'autostart-off'; Wait-Menu }
            '4' { Invoke-Engine 'autostart-status'; Wait-Menu }
            '0' { return }
        }
    }
}

function Invoke-UserAction {
    param([string]$Name, [string]$Argument = '')
    switch ($Name.ToLowerInvariant()) {
        'fix' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'fix'
            } else {
                if (Test-LeagueRunning) { throw 'League/Riot запущен. Пункт 1 остановлен, чтобы не разорвать матч.' }
                Invoke-Engine -Mode 'one-click'
            }
        }
        'lol' { if (-not (Test-Administrator)) { Invoke-Elevated 'lol' } else { Invoke-Engine 'lol-fix' } }
        'health' { Invoke-Engine 'check'; Invoke-Engine 'lol-health' }
        'lol-health' { Invoke-Engine 'lol-health' }
        'selftest' { Invoke-ProjectSelfTest }
        'full-sort' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'full-sort'
            } elseif (Confirm-DisruptiveAction 'Полный тест конфигов') {
                $env:GX_ALLOW_DISRUPTIVE_VERIFY = '1'
                try {
                    Write-Host 'Запускаю полную проверку. Это долгий режим: окно может молчать на baseline и сетевых пробах.' -ForegroundColor Cyan
                    Invoke-Engine 'full-verify'
                    Invoke-Engine 'apply-moves'
                    Invoke-Engine 'autostart-recommended'
                } finally {
                    Remove-Item Env:GX_ALLOW_DISRUPTIVE_VERIFY -ErrorAction SilentlyContinue
                }
            }
        }
        'light-sort' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'light-sort'
            } elseif (Confirm-DisruptiveAction 'Лёгкая проверка discord.com:443') {
                $env:GX_ALLOW_DISRUPTIVE_VERIFY = '1'
                try { Invoke-Engine 'light-sort' } finally { Remove-Item Env:GX_ALLOW_DISRUPTIVE_VERIFY -ErrorAction SilentlyContinue }
            }
        }
        'full-verify' { if (-not (Test-Administrator)) { Invoke-Elevated 'full-verify' } else { Invoke-Engine 'full-verify' } }
        'verify-work' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'verify-work'
            } elseif (Confirm-DisruptiveAction 'Проверка рабочих профилей') {
                Write-Host 'Запускаю перепроверку WORK. Это может занять несколько минут и на baseline выглядит как пауза.' -ForegroundColor Cyan
                Invoke-Engine 'verify-work'
                Write-Host 'Применяю результат сортировки WORK/BROKEN...' -ForegroundColor Cyan
                Invoke-Engine 'apply-moves'
            }
        }
        'autostart' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'autostart'
            } else {
                $service = Get-Service -Name 'zapret' -ErrorAction SilentlyContinue
                $autostartLabel = Get-UniversalAutostartLabel
                if ($autostartLabel -eq 'ON/Running') {
                    Invoke-Engine 'autostart-status'
                } elseif (Confirm-DisruptiveAction 'Установка или восстановление автозапуска') {
                    if ($service) {
                        Invoke-Engine 'autostart-repair'
                        if ((Get-UniversalAutostartLabel) -ne 'ON/Running') {
                            Write-Host 'Сохранённое состояние не восстановило службу; устанавливаю рекомендованный профиль...' -ForegroundColor Yellow
                            Invoke-Engine 'autostart-recommended'
                        }
                    } else {
                        Invoke-Engine 'autostart-recommended'
                    }
                }
            }
        }
        'autostart-off' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'autostart-off'
            } elseif ((Confirm-DisruptiveAction 'Отключение автозапуска') -and
                      (Confirm-DefaultYes -Question 'Отключить автозапуск? Текущий обход будет остановлен.')) {
                Invoke-Engine 'autostart-remove'
            }
        }
        'autostart-select-work' {
            if (-not (Test-Administrator)) {
                Invoke-Elevated 'autostart-select-work'
            } else {
                $profiles = @(Get-WorkProfileFiles)
                if ($profiles.Count -eq 0) {
                    throw 'В profiles\work не найдено ни одного .bat профиля.'
                }

                Show-Header
                Write-Host ' Выбор профиля службы из profiles\work' -ForegroundColor White
                for ($i = 0; $i -lt $profiles.Count; $i++) {
                    Write-Host ("  {0}  {1}" -f ($i + 1), $profiles[$i].BaseName) -ForegroundColor Gray
                }
                Write-Host '  0  Отмена' -ForegroundColor DarkGray
                $selectedRaw = Read-MenuValue 'Номер профиля'
                if ($selectedRaw -eq '0') {
                    return
                }

                $selectedIndex = 0
                if (-not [int]::TryParse($selectedRaw, [ref]$selectedIndex)) {
                    throw 'Нужно ввести номер профиля.'
                }
                if ($selectedIndex -lt 1 -or $selectedIndex -gt $profiles.Count) {
                    throw 'Некорректный номер профиля.'
                }

                $selectedProfile = $profiles[$selectedIndex - 1]
                if ((Confirm-DisruptiveAction 'Переключение профиля автозапуска') -and
                    (Confirm-DefaultYes -Question ("Поставить в службу профиль '{0}'?" -f $selectedProfile.BaseName))) {
                    Invoke-Engine -Mode 'autostart-set' -ProfilePath $selectedProfile.FullName -ProfileName $selectedProfile.BaseName
                }
            }
        }
        'stop' { if (-not (Test-Administrator)) { Invoke-Elevated 'stop' } else { Invoke-Engine 'stop' } }
        'update' { & $updateScript -ProjectRoot $ProjectRoot }
        'trace' {
            $duration = Resolve-CaptureDuration -RequestedValue $Argument -DefaultValue 180
            & $captureScript -ProjectRoot $ProjectRoot -DurationSeconds $duration -IncludeBlitz -IncludeDiscord
        }
        'auto-update' {
            $duration = Resolve-CaptureDuration -RequestedValue $Argument -DefaultValue 60
            & $captureScript -ProjectRoot $ProjectRoot -DurationSeconds $duration -IncludeBlitz -IncludeDiscord
        }
        'custom' { Show-CustomMenu }
        'tasks' { Show-TaskMenu }
        'advanced' { if (-not (Test-Administrator)) { Invoke-Elevated 'advanced' } else { & $engine -RootPath $ProjectRoot } }
        'blockcheck' {
            if (Test-LeagueRunning) { throw 'BlockCheck заблокирован, пока League/Riot запущен.' }
            Start-Process -FilePath (Join-Path $ProjectRoot 'blockcheck.cmd') -WorkingDirectory $ProjectRoot | Out-Null
        }
        'task-updates-on' { & $tasksScript -ProjectRoot $ProjectRoot -Action updates-on }
        'task-updates-off' { & $tasksScript -ProjectRoot $ProjectRoot -Action updates-off }
        'status' { Show-Header; & $tasksScript -ProjectRoot $ProjectRoot -Action status }
        default { throw "Unknown action: $Name" }
    }
}

trap {
    Write-ConsoleErrorLog -ErrorRecord $_
    Write-Host ''
    Write-Host "[FATAL] $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Лог: $consoleErrorLog" -ForegroundColor Yellow
    if ($interactive) {
        [void](Read-Host 'Нажмите Enter, чтобы закрыть окно')
    }
    exit 1
}

Assert-PortableHost
Reset-ImportedGameModeFlag

if ($interactive -and -not (Test-Administrator)) {
    Write-Host 'Запрашиваю права администратора для единого рабочего окна...' -ForegroundColor Yellow
    Start-ElevatedInteractiveConsole
    exit 0
}

if (Test-Administrator) {
    Restore-MovedBundleAutostart
}

if (-not $interactive) {
    try {
        Invoke-UserAction -Name $Action -Argument $Value
        Write-Host "[OK] Действие '$Action' завершено." -ForegroundColor Green
        exit 0
    } catch {
        Write-ConsoleErrorLog -ErrorRecord $_
        Write-Host ''
        Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "Лог: $consoleErrorLog" -ForegroundColor Yellow
        if ($Value -ne 'nopause') {
            [void](Read-Host 'Нажмите Enter, чтобы закрыть окно')
        }
        exit 1
    }
}

while ($true) {
    Show-Header
    Write-Host ' [ГЛАВНОЕ МЕНЮ]' -ForegroundColor White
    Write-Host '  1  ⚡ Подобрать профиль для этого ПК (полная проверка)' -ForegroundColor Yellow
    Write-Host '  2  🔄 Перепроверить профили из WORK (~30-45 сек)' -ForegroundColor Cyan
    Write-Host '  3  🔍 Лёгкая проверка discord.com:443 + сортировка' -ForegroundColor Gray
    Write-Host '  4  🌐 Собрать/добавить домены и IP (Discord, Riot, LoL, Blitz)' -ForegroundColor Green
    Write-Host '  5  ⚙️  Управление автозапуском и службой Windows' -ForegroundColor Green
    Write-Host '  0  🚪 Выход' -ForegroundColor DarkGray
    Write-Host ''
    $choice = Read-MenuValue 'Выбор'
    try {
        switch ($choice) {
            '1' { Invoke-UserAction 'full-sort'; Wait-Menu }
            '2' { Invoke-UserAction 'verify-work'; Wait-Menu }
            '3' { Invoke-UserAction 'light-sort'; Wait-Menu }
            '4' {
                $durationText = Read-Host 'Время сбора доменов/IP в секундах [60]'
                $duration = Resolve-CaptureDuration -RequestedValue $durationText -DefaultValue 60
                Write-Host ("Сбор Discord/Riot/LoL/Blitz будет идти {0} секунд." -f $duration) -ForegroundColor Cyan
                Invoke-UserAction 'auto-update' ([string]$duration)
                Wait-Menu
            }
            '5' { Show-AutostartMenu }
            '0' { exit 0 }
        }
    } catch {
        Write-ConsoleErrorLog -ErrorRecord $_
        Write-Host ''
        Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
        Write-Host "Лог: $consoleErrorLog" -ForegroundColor Yellow
        Wait-Menu
    }
}
