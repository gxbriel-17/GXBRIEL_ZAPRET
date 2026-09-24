param(
    [string]$RootPath = "",
    [Parameter(Mandatory = $true)]
    [string]$ConfigPath,
    [string]$Mode = "full-verify"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$scriptDirectory = if (-not [string]::IsNullOrWhiteSpace($PSScriptRoot)) {
    $PSScriptRoot
} elseif ($PSCommandPath) {
    Split-Path -Parent $PSCommandPath
} else {
    Split-Path -Parent $MyInvocation.MyCommand.Path
}

if ([string]::IsNullOrWhiteSpace($RootPath)) {
    $RootPath = Split-Path -Parent $scriptDirectory
}

$module = Import-Module (Join-Path (Split-Path -Parent $scriptDirectory) "services\gx-core.psm1") -Force -PassThru

& $module {
    param($ResolvedRoot, $ResolvedConfigPath, $ResolvedMode)

    try {
        $session = Initialize-GxSession -RootPath $ResolvedRoot -Mode $ResolvedMode -AssumeYes
        $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $ResolvedConfigPath -BundlePath $session.BundlePath
        $candidate = [PSCustomObject]@{
            Name = [IO.Path]::GetFileNameWithoutExtension($ResolvedConfigPath)
            Path = $ResolvedConfigPath
            Priority = 0
            Source = "debug"
            Tier = Get-ConfigBucketNameByPath -BundlePath $session.BundlePath -ConfigPath $ResolvedConfigPath
            DuplicatePaths = @()
            DuplicateCount = 0
            WinwsArguments = $argsInfo.Raw
            ArgsFingerprint = $argsInfo.Fingerprint
            PipelineMetrics = (Get-WinwsPipelineMetrics -WinwsArguments $argsInfo.Raw)
        }

        $result = Test-ConfigStrictHealth -BundlePath $session.BundlePath -CurlPath $session.CurlPath -Config $candidate -LogPath $session.Runtime.LogPath -StatePath $session.Runtime.StatePath
        $result | ConvertTo-Json -Depth 8
    } finally {
        try { Close-LogPanel } catch {}
    }
} $RootPath $ConfigPath $Mode
