param(
    [string]$Zapret2Source = "",
    [string]$OutputPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($Zapret2Source)) {
    $Zapret2Source = Join-Path (Split-Path -Parent $projectRoot) "SOURCE AND REFERENCE\zapret2-v1.0.5.2"
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $projectRoot "artifacts\GXBRIEL_ZAPRET-release"
}

$sourceRoot = (Resolve-Path -LiteralPath $Zapret2Source).Path
$manifestPath = Join-Path $projectRoot "ui\GxbrielZapret\engine\engine-manifest.json"
$projectPath = Join-Path $projectRoot "ui\GxbrielZapret\GxbrielZapret.csproj"
$binarySource = Join-Path $sourceRoot "binaries\windows-x86_64"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

foreach ($entry in $manifest.files.PSObject.Properties) {
    $sourceFile = Join-Path $binarySource $entry.Name
    if (-not (Test-Path -LiteralPath $sourceFile -PathType Leaf)) {
        throw "Required zapret2 binary is missing: $sourceFile"
    }

    $actual = (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected = ([string]$entry.Value.sha256).ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "SHA-256 mismatch for $($entry.Name). Expected $expected, got $actual."
    }
}

foreach ($required in @(
    "lua\zapret-lib.lua",
    "lua\zapret-antidpi.lua",
    "lua\zapret-auto.lua",
    "files",
    "init.d\windivert.filter.examples"
)) {
    if (-not (Test-Path -LiteralPath (Join-Path $sourceRoot $required))) {
        throw "Required zapret2 runtime content is missing: $required"
    }
}

dotnet publish $projectPath -c Release --no-restore -o $OutputPath
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$engineOut = Join-Path $OutputPath "engine"
$luaOut = Join-Path $engineOut "lua"
$filesOut = Join-Path $engineOut "files"
$filterOut = Join-Path $engineOut "windivert.filter"
New-Item -ItemType Directory -Force -Path $engineOut, $luaOut, $filesOut, $filterOut | Out-Null

foreach ($entry in $manifest.files.PSObject.Properties) {
    Copy-Item -LiteralPath (Join-Path $binarySource $entry.Name) -Destination (Join-Path $engineOut $entry.Name) -Force
}
foreach ($luaName in @("zapret-lib.lua", "zapret-antidpi.lua", "zapret-auto.lua")) {
    Copy-Item -LiteralPath (Join-Path $sourceRoot "lua\$luaName") -Destination (Join-Path $luaOut $luaName) -Force
}
Copy-Item -Path (Join-Path $sourceRoot "files\*") -Destination $filesOut -Recurse -Force
Get-ChildItem -LiteralPath (Join-Path $sourceRoot "init.d\windivert.filter.examples") -File -Filter "windivert_part*" |
    Copy-Item -Destination $filterOut -Force
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $engineOut "engine-manifest.json") -Force
[IO.File]::WriteAllText(
    (Join-Path $engineOut "installed_version.txt"),
    [string]$manifest.version,
    [Text.UTF8Encoding]::new($false))

Write-Host "Release ready: $OutputPath"
Write-Host "Verified engine: $($manifest.source) $($manifest.version) ($($manifest.architecture))"
