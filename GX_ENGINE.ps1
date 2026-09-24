param(
    [string]$RootPath = $PSScriptRoot,
    [string]$Mode = "",
    [string]$Option = "",
    [switch]$NonInteractive,
    [switch]$AssumeYes,
    [switch]$JsonOut,
    [string]$LogPath = "",
    [string]$ProfilePath = "",
    [string]$ProfileName = "",
    [switch]$NoPause
)

[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$OutputEncoding = [System.Text.UTF8Encoding]::new()

Write-Host "=========================================" -ForegroundColor Cyan
Write-Host "       GXBRIEL_ZAPRET ORCHESTRATOR" -ForegroundColor White
Write-Host "=========================================" -ForegroundColor Cyan
Write-Host "  Project Root: $RootPath" -ForegroundColor Gray
Write-Host "  Launch Mode:  $(if ($Mode) { $Mode } else { 'Interactive Menu' })" -ForegroundColor Gray
Write-Host ""

# Path validation
if ([string]::IsNullOrWhiteSpace($RootPath)) {
    throw "Project Root Path is null or empty."
}

$control = Join-Path $RootPath "services\control-center.ps1"
if (-not (Test-Path -LiteralPath $control)) {
    throw "Critical file 'services\control-center.ps1' not found at: $control"
}

$profilesDir = Join-Path $RootPath "profiles"
if (-not (Test-Path -LiteralPath $profilesDir)) {
    throw "Critical directory 'profiles' not found at: $profilesDir"
}

# Strict security constraints
# Ensure we do not call or route to any GUI or BlitzFix scripts
if ($Mode -eq "gui" -or $Mode -eq "blitzfix" -or $Mode -match "blitz") {
    throw "Launch Mode '$Mode' is unsupported under the strict verifier architecture."
}

# Delegate routing to control-center
& $control `
    -RootPath $RootPath `
    -Mode $Mode `
    -Option $Option `
    -NonInteractive:$NonInteractive `
    -AssumeYes:$AssumeYes `
    -JsonOut:$JsonOut `
    -LogPath $LogPath `
    -ProfilePath $ProfilePath `
    -ProfileName $ProfileName `
    -NoPause:$NoPause

exit $LASTEXITCODE
