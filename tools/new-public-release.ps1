param([string]$OutputDirectory = '', [string]$SigningKeyPath = '', [string]$SourcesArchive = '', [string]$ReleaseRepository = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts/public-release/release' }
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'ui/GxbrielZapret/GxbrielZapret.csproj')
$version = [string]($project.Project.PropertyGroup | Where-Object Version | Select-Object -First 1).Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Версия должна иметь формат X.Y.Z.' }
if (-not $ReleaseRepository) { $ReleaseRepository = $env:PUBLIC_RELEASE_REPO }
if (-not $ReleaseRepository) { $ReleaseRepository = 'gxbriel-17/GXBRIEL_ZAPRET' }
if ($ReleaseRepository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw 'Канал выпуска должен быть указан как owner/repository.' }
if ($ReleaseRepository -ne 'gxbriel-17/GXBRIEL_ZAPRET' -and -not $env:PUBLIC_RELEASE_TOKEN) { throw 'Для публичного канала нужны PUBLIC_RELEASE_REPO и PUBLIC_RELEASE_TOKEN, иначе клиент получил бы неработающую ссылку.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
dotnet publish (Join-Path $root 'ui/GxbrielZapret/GxbrielZapret.csproj') -c Release -r win-x64 --self-contained true -p:IncludeBlockcheck2Payload=false "-p:ReleaseRepository=$ReleaseRepository" -p:ContinuousIntegrationBuild=true -p:DebugType=None -o $OutputDirectory
if ($LASTEXITCODE -ne 0) { throw 'Сборка выпуска завершилась ошибкой.' }
$exe = Join-Path $OutputDirectory 'GXBRIEL_ZAPRET.exe'
$bytes = [Text.UTF8Encoding]::new($false).GetBytes(([ordered]@{
    Version=$version; FileName='GXBRIEL_ZAPRET.exe'; Url="https://github.com/gxbriel-17/GXBRIEL_ZAPRET/releases/download/v$version/GXBRIEL_ZAPRET.exe"
    Sha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant(); Size=(Get-Item -LiteralPath $exe).Length
} | ConvertTo-Json))
[IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'app-update.json'), $bytes)
$key = if ($SigningKeyPath) { [IO.File]::ReadAllText($SigningKeyPath) } else { $env:RELEASE_SIGNING_KEY }
if (-not $key) { throw 'Не задан закрытый ключ подписи выпуска. Неподписанное обновление не публикуется.' }
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem($key)
    $signature = $rsa.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'app-update.sig'),$signature)
} finally { $rsa.Dispose(); $key = $null }
$portable = Join-Path $OutputDirectory 'portable'
New-Item -ItemType Directory -Path $portable -Force | Out-Null
Copy-Item -LiteralPath $exe -Destination $portable
Copy-Item -LiteralPath (Join-Path $root 'README.md'),(Join-Path $root 'THIRD_PARTY.md'),(Join-Path $root 'LICENSE') -Destination $portable
Copy-Item -LiteralPath (Join-Path $root 'third_party/licenses') -Destination (Join-Path $portable 'licenses') -Recurse
Compress-Archive -Path (Join-Path $portable '*') -DestinationPath (Join-Path $OutputDirectory 'GXBRIEL_ZAPRET-win-x64.zip') -Force

# Lite package: framework-dependent app files; Lite Setup installs the Microsoft-signed Desktop Runtime on demand.
$litePublish = Join-Path $OutputDirectory 'lite-publish'
New-Item -ItemType Directory -Path $litePublish -Force | Out-Null
dotnet publish (Join-Path $root 'ui/GxbrielZapret/GxbrielZapret.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false `
    -p:IncludeBlockcheck2Payload=false "-p:ReleaseRepository=$ReleaseRepository" -p:ContinuousIntegrationBuild=true -p:DebugType=None -o $litePublish
if ($LASTEXITCODE -ne 0) { throw 'Сборка framework-dependent Lite завершилась ошибкой.' }
$litePayload = Join-Path $OutputDirectory 'lite-payload'
New-Item -ItemType Directory -Path $litePayload -Force | Out-Null
Get-ChildItem -LiteralPath $litePublish | Copy-Item -Destination $litePayload -Recurse
Copy-Item -LiteralPath (Join-Path $root 'README.md'),(Join-Path $root 'THIRD_PARTY.md'),(Join-Path $root 'LICENSE') -Destination $litePayload
Copy-Item -LiteralPath (Join-Path $root 'third_party/licenses') -Destination (Join-Path $litePayload 'licenses') -Recurse
$liteZip = Join-Path $OutputDirectory 'GXBRIEL_ZAPRET-Lite.zip'
Compress-Archive -Path (Join-Path $litePayload '*') -DestinationPath $liteZip -Force
$liteManifest = [ordered]@{
    Version=$version; FileName='GXBRIEL_ZAPRET-Lite.zip'
    Url="https://github.com/gxbriel-17/GXBRIEL_ZAPRET/releases/download/v$version/GXBRIEL_ZAPRET-Lite.zip"
    Sha256=(Get-FileHash -LiteralPath $liteZip -Algorithm SHA256).Hash.ToLowerInvariant()
    Size=(Get-Item -LiteralPath $liteZip).Length
}
$liteManifestBytes = [Text.UTF8Encoding]::new($false).GetBytes(($liteManifest | ConvertTo-Json -Compress))
[IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'lite-package.json'),$liteManifestBytes)
$key = if ($SigningKeyPath) { [IO.File]::ReadAllText($SigningKeyPath) } else { $env:RELEASE_SIGNING_KEY }
if (-not $key) { throw 'Не задан закрытый ключ подписи выпуска Lite.' }
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem($key)
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'lite-package.sig'),$rsa.SignData($liteManifestBytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1))
} finally { $rsa.Dispose(); $key = $null }

$blockcheckArchive = Join-Path $OutputDirectory 'blockcheck2-runtime.zip'
Copy-Item -LiteralPath (Join-Path $root 'ui/GxbrielZapret/engine/blockcheck2-runtime.zip') -Destination $blockcheckArchive -Force
$blockcheckManifest = [ordered]@{
    Version=$version; FileName='blockcheck2-runtime.zip'
    Url="https://github.com/$ReleaseRepository/releases/download/v$version/blockcheck2-runtime.zip"
    Sha256=(Get-FileHash -LiteralPath $blockcheckArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    Size=(Get-Item -LiteralPath $blockcheckArchive).Length
}
$blockcheckManifestBytes = [Text.UTF8Encoding]::new($false).GetBytes(($blockcheckManifest | ConvertTo-Json -Compress))
[IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'blockcheck2-package.json'),$blockcheckManifestBytes)
$key = if ($SigningKeyPath) { [IO.File]::ReadAllText($SigningKeyPath) } else { $env:RELEASE_SIGNING_KEY }
if (-not $key) { throw 'Не задан закрытый ключ подписи пакета Blockcheck2.' }
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem($key)
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'blockcheck2-package.sig'),$rsa.SignData($blockcheckManifestBytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1))
} finally { $rsa.Dispose(); $key = $null }
$setupOutput = Join-Path $OutputDirectory 'lite-setup'
dotnet publish (Join-Path $root 'installer/LiteSetup/LiteSetup.csproj') -c Release -p:LiteAppVersion=$version -o $setupOutput
if ($LASTEXITCODE -ne 0) { throw 'Сборка Lite Setup завершилась ошибкой.' }
$liteSetupExe = Join-Path $setupOutput 'GXBRIEL_ZAPRET-LiteSetup.exe'
if (-not (Test-Path -LiteralPath $liteSetupExe)) { throw 'Не найден Lite Setup.exe.' }
Copy-Item -LiteralPath $liteSetupExe -Destination (Join-Path $OutputDirectory 'GXBRIEL_ZAPRET-LiteSetup.exe') -Force
Remove-Item -LiteralPath $litePublish,$litePayload,$setupOutput -Recurse -Force

if (-not $SourcesArchive -or -not (Test-Path -LiteralPath $SourcesArchive)) { throw 'Для выпуска нужны соответствующие исходники зависимостей.' }
Copy-Item -LiteralPath $SourcesArchive -Destination (Join-Path $OutputDirectory 'third-party-sources.zip') -Force
$hashes = Get-ChildItem -LiteralPath $OutputDirectory -File | Where-Object Extension -in '.exe','.zip','.json','.sig' | Sort-Object Name |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(),$_.Name }
[IO.File]::WriteAllLines((Join-Path $OutputDirectory 'SHA256SUMS.txt'),[string[]]$hashes,[Text.UTF8Encoding]::new($false))
Write-Output "Подготовлен подписанный выпуск $version"
