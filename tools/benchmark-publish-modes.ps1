param([string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'ui/GxbrielZapret/GxbrielZapret.csproj'
if (-not $OutputDirectory) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputDirectory = Join-Path $env:TEMP "GXBRIEL_ZAPRET-publish-benchmark-$stamp"
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$sdkVersion = (& $dotnet --version).Trim()

$modes = @(
    @{ Name = 'A-portable-uncompressed'; SelfContained = 'true'; Compression = 'false'; Blockcheck2 = 'false'; Description = 'Portable offline без расширенного Blockcheck2' },
    @{ Name = 'B-portable-compressed'; SelfContained = 'true'; Compression = 'true'; Blockcheck2 = 'false'; Description = 'Portable offline со сжатием, без расширенного Blockcheck2' },
    @{ Name = 'C-framework-dependent'; SelfContained = 'false'; Compression = 'false'; Blockcheck2 = 'false'; Description = 'Однофайловый с Desktop Runtime, без расширенного Blockcheck2' },
    @{ Name = 'D-control-with-blockcheck2'; SelfContained = 'true'; Compression = 'false'; Blockcheck2 = 'true'; Description = 'Контрольный Portable со встроенным Blockcheck2' }
)
$results = [Collections.Generic.List[object]]::new()

foreach ($mode in $modes) {
    $publishDirectory = Join-Path $OutputDirectory $mode.Name
    New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null

    $arguments = @(
        'publish', $project, '-c', 'Release', '-r', 'win-x64',
        '--self-contained', $mode.SelfContained,
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        "-p:IncludeBlockcheck2Payload=$($mode.Blockcheck2)",
        "-p:EnableCompressionInSingleFile=$($mode.Compression)",
        '-p:DebugType=None',
        '-p:ContinuousIntegrationBuild=true',
        '-o', $publishDirectory
    )
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "Публикация режима $($mode.Name) завершилась с ошибкой $LASTEXITCODE." }

    $exe = Join-Path $publishDirectory 'GXBRIEL_ZAPRET.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Не найден EXE в $publishDirectory." }

    $packageDirectory = Join-Path $OutputDirectory "$($mode.Name)-package"
    New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
    Copy-Item -LiteralPath $exe -Destination $packageDirectory
    Copy-Item -LiteralPath (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD_PARTY.md') -Destination $packageDirectory
    Copy-Item -LiteralPath (Join-Path $root 'third_party/licenses') -Destination (Join-Path $packageDirectory 'licenses') -Recurse

    $zip = Join-Path $OutputDirectory "$($mode.Name).zip"
    Compress-Archive -Path (Join-Path $packageDirectory '*') -DestinationPath $zip -Force
    $results.Add([pscustomobject]@{
        Mode = $mode.Name
        Description = $mode.Description
        ExeMiB = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
        PackageZipMiB = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)
        RuntimeRequired = if ($mode.SelfContained -eq 'true') { 'Нет' } else { '.NET Desktop Runtime 10 x64' }
        Blockcheck2PayloadEmbedded = if ($mode.Blockcheck2 -eq 'true') { 'Да' } else { 'Нет (скачивается только по запросу)' }
        Blockcheck2ExternalMiB = [math]::Round((Get-Item -LiteralPath (Join-Path $root 'ui/GxbrielZapret/engine/blockcheck2-runtime.zip')).Length / 1MB, 2)
        CoreOfflineMiB = [math]::Round((Get-Item -LiteralPath (Join-Path $root 'ui/GxbrielZapret/engine/zapret2-runtime.zip')).Length / 1MB, 2)
    })
}

$results | Export-Csv -LiteralPath (Join-Path $OutputDirectory 'results.csv') -Encoding utf8
Write-Host "SDK: $sdkVersion"
Write-Host "Каталог результатов: $OutputDirectory"
$results | Format-Table -AutoSize
