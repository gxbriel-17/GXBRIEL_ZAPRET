param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot)
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$modulePath = Join-Path $ProjectRoot 'services\gx-core.psm1'
$module = Import-Module -Name $modulePath -Force -PassThru

function Assert-Equal {
    param(
        [object]$Actual,
        [object]$Expected,
        [string]$Message
    )

    if ($Actual -ne $Expected) {
        throw "$Message Expected='$Expected', actual='$Actual'."
    }
}

$workHealth = [PSCustomObject]@{
    overall_status = 'WORK'
    confidence_score = 100
    passed_targets = 8
    total_targets = 8
    failed_targets = @()
}
$failedHealth = [PSCustomObject]@{
    overall_status = 'BROKEN'
    confidence_score = 0
    passed_targets = 0
    total_targets = 8
    failed_targets = @('Discord API')
}

$workMetadata = @()
foreach ($name in @('profile-alpha', 'profile-omega')) {
    $result = [PSCustomObject]@{
        Config = [PSCustomObject]@{ Name = $name; Path = "$name.bat"; Tier = 'broken' }
        WinwsArguments = '--wf-tcp=443 --dpi-desync=fake'
        ProfileClass = 'BROKEN'
        SelectionEligible = $false
        IsWorking = $true
        Usable = $true
        UnsafeReasons = @('synthetic-risk')
        RiskFlags = @('synthetic-risk')
    }
    $metadata = & $module { param($r, $h) Get-EffectiveSelectedStateMetadata -SelectedResult $r -HealthResult $h } $result $workHealth
    Assert-Equal $metadata.profile_class 'WORK' "${name}: successful health was not promoted."
    Assert-Equal $metadata.selection_eligible $true "${name}: successful health was not selectable."
    Assert-Equal $metadata.universal_usable $true "${name}: successful health was not universally usable."
    $workMetadata += $metadata
}

Assert-Equal $workMetadata[0].profile_class $workMetadata[1].profile_class 'Profile name affected classification.'
Assert-Equal $workMetadata[0].selection_eligible $workMetadata[1].selection_eligible 'Profile name affected eligibility.'

$brokenResult = [PSCustomObject]@{
    Config = [PSCustomObject]@{ Name = 'profile-failed'; Path = 'profile-failed.bat'; Tier = 'broken' }
    WinwsArguments = '--wf-tcp=443 --dpi-desync=fake'
    ProfileClass = 'BROKEN'
    SelectionEligible = $false
    IsWorking = $false
    Usable = $false
    UnsafeReasons = @()
    RiskFlags = @()
}
$brokenMetadata = & $module { param($r, $h) Get-EffectiveSelectedStateMetadata -SelectedResult $r -HealthResult $h } $brokenResult $failedHealth
Assert-Equal $brokenMetadata.profile_class 'BROKEN' 'Failed health was incorrectly promoted.'
Assert-Equal $brokenMetadata.selection_eligible $false 'Failed health became selectable.'

[PSCustomObject]@{
    status = 'PASS'
    cases = 3
    profile_name_independent = $true
    successful_health_selectable = $true
    failed_health_rejected = $true
} | ConvertTo-Json
