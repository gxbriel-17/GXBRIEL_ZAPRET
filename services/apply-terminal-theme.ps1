param(
    [string]$ThemePath = (Join-Path $PSScriptRoot "terminal-theme.solarized-darcula.json"),
    [switch]$SetAsDefault
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-WindowsTerminalSettingsCandidates {
    $localAppData = [Environment]::GetFolderPath("LocalApplicationData")
    return @(
        (Join-Path $localAppData "Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json"),
        (Join-Path $localAppData "Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json"),
        (Join-Path $localAppData "Microsoft\Windows Terminal\settings.json")
    )
}

function Resolve-WindowsTerminalSettingsPath {
    foreach ($candidate in @(Get-WindowsTerminalSettingsCandidates)) {
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }
    }

    throw "settings.json Windows Terminal не найден. Установите Windows Terminal или укажите путь вручную."
}

function Get-JsonIndent {
    param([string]$Text)

    $match = [regex]::Match($Text, '(?m)^(?<indent>\s*)"schemes"\s*:')
    if ($match.Success) {
        return $match.Groups['indent'].Value
    }

    return "  "
}

function Set-ThemeInSchemesBlock {
    param(
        [string]$SettingsText,
        [string]$ThemeJson,
        [string]$ThemeName
    )

    $themeObjectPattern = '(?s)\{\s*"name"\s*:\s*"' + [regex]::Escape($ThemeName) + '".*?\}'
    if ([regex]::IsMatch($SettingsText, $themeObjectPattern)) {
        return [regex]::Replace($SettingsText, $themeObjectPattern, $ThemeJson, 1)
    }

    $schemesPattern = '(?s)("schemes"\s*:\s*\[)(?<content>.*?)(\])'
    $schemesMatch = [regex]::Match($SettingsText, $schemesPattern)
    if (-not $schemesMatch.Success) {
        throw "В settings.json не найден блок schemes."
    }

    $existingContent = $schemesMatch.Groups['content'].Value
    $indent = Get-JsonIndent -Text $SettingsText
    $itemIndent = $indent + "    "
    $injectedTheme = ($ThemeJson -split "`r?`n" | ForEach-Object { if ([string]::IsNullOrWhiteSpace($_)) { $_ } else { $itemIndent + $_ } }) -join [Environment]::NewLine

    $trimmedContent = $existingContent.Trim()
    if ([string]::IsNullOrWhiteSpace($trimmedContent)) {
        $replacementContent = [Environment]::NewLine + $injectedTheme + [Environment]::NewLine + $indent
    } else {
        $replacementContent = $existingContent.TrimEnd() + "," + [Environment]::NewLine + $injectedTheme + [Environment]::NewLine + $indent
    }

    return $SettingsText.Substring(0, $schemesMatch.Groups['content'].Index) + $replacementContent + $SettingsText.Substring($schemesMatch.Groups['content'].Index + $schemesMatch.Groups['content'].Length)
}

function Set-DefaultThemeName {
    param(
        [string]$SettingsText,
        [string]$ThemeName
    )

    $colorSchemePattern = '(?s)("colorScheme"\s*:\s*")([^"]*)(")'
    if ([regex]::IsMatch($SettingsText, $colorSchemePattern)) {
        return [regex]::Replace($SettingsText, $colorSchemePattern, ('$1' + [regex]::Escape($ThemeName).Replace('\', '\\') + '$3'), 1)
    }

    $defaultsPattern = '(?s)("defaults"\s*:\s*\{)(?<content>.*?)(\})'
    $defaultsMatch = [regex]::Match($SettingsText, $defaultsPattern)
    if ($defaultsMatch.Success) {
        $existingContent = $defaultsMatch.Groups['content'].Value.Trim()
        $prefix = $SettingsText.Substring(0, $defaultsMatch.Groups['content'].Index)
        $suffix = $SettingsText.Substring($defaultsMatch.Groups['content'].Index + $defaultsMatch.Groups['content'].Length)
        $indent = Get-JsonIndent -Text $SettingsText
        $itemIndent = $indent + "    "
        $body = if ([string]::IsNullOrWhiteSpace($existingContent)) {
            [Environment]::NewLine + $itemIndent + '"colorScheme": "' + $ThemeName + '"' + [Environment]::NewLine + $indent
        } else {
            $defaultsMatch.Groups['content'].Value.TrimEnd() + "," + [Environment]::NewLine + $itemIndent + '"colorScheme": "' + $ThemeName + '"' + [Environment]::NewLine + $indent
        }
        return $prefix + $body + $suffix
    }

    throw "Не удалось обновить defaults.colorScheme в settings.json."
}

if (-not (Test-Path -LiteralPath $ThemePath)) {
    throw "Файл темы не найден: $ThemePath"
}

$settingsPath = Resolve-WindowsTerminalSettingsPath
$themeJsonRaw = [System.IO.File]::ReadAllText($ThemePath)
$themeJsonCompact = $themeJsonRaw | ConvertFrom-Json | ConvertTo-Json -Depth 6
$themeName = [string]((ConvertFrom-Json -InputObject $themeJsonRaw).name)
$settingsRaw = [System.IO.File]::ReadAllText($settingsPath)

$updated = Set-ThemeInSchemesBlock -SettingsText $settingsRaw -ThemeJson $themeJsonCompact -ThemeName $themeName
if ($SetAsDefault) {
    $updated = Set-DefaultThemeName -SettingsText $updated -ThemeName $themeName
}

$backupPath = "$settingsPath.bak"
[System.IO.File]::WriteAllText($backupPath, $settingsRaw, [System.Text.UTF8Encoding]::new($true))
[System.IO.File]::WriteAllText($settingsPath, $updated, [System.Text.UTF8Encoding]::new($true))

Write-Host ("Тема Windows Terminal применена: {0}" -f $themeName)
Write-Host ("settings.json: {0}" -f $settingsPath)
Write-Host ("backup: {0}" -f $backupPath)
if ($SetAsDefault) {
    Write-Host "Тема также установлена как colorScheme по умолчанию."
}
