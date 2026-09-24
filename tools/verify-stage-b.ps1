# STAGE B Verification Script: True Single-EXE + Persistent GX Memory
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "=========================================================="
Write-Host "STAGE B VERIFICATION SUITE"
Write-Host "=========================================================="

$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
$releaseExe = Join-Path $projectRoot "artifacts\GXBRIEL_ZAPRET-release\GXBRIEL_ZAPRET.exe"
$manifestPath = Join-Path $projectRoot "ui\GxbrielZapret\engine\engine-manifest.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

# ------------------------------------------------------------------
function Invoke-GxExe([string]$exePath, [string]$argString) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exePath, $argString)
    $psi.UseShellExecute = $true
    $proc = [System.Diagnostics.Process]::Start($psi)
    $proc.WaitForExit()
    return $proc.ExitCode
}

# ------------------------------------------------------------------
# Test 1: True Single-EXE Offline Verification
# ------------------------------------------------------------------
Write-Host "`n[TEST 1] True Single-EXE Offline Verification"
$test1Dir = "C:\GX_CLEAN_TEST_2"
if (Test-Path -LiteralPath $test1Dir) { Remove-Item -LiteralPath $test1Dir -Recurse -Force }
New-Item -ItemType Directory -Path $test1Dir | Out-Null
Copy-Item -LiteralPath $releaseExe -Destination (Join-Path $test1Dir "GXBRIEL_ZAPRET.exe") -Force

# Verify no external files next to EXE
$itemsBefore = @(Get-ChildItem -LiteralPath $test1Dir)
if ($itemsBefore.Count -ne 1 -or $itemsBefore[0].Name -ne "GXBRIEL_ZAPRET.exe") {
    throw "TEST 1 FAILED: Directory contains external files before launch!"
}

$dumpFile1 = Join-Path $test1Dir "dump1.txt"
$exitCode1 = Invoke-GxExe (Join-Path $test1Dir "GXBRIEL_ZAPRET.exe") "--enginedump `"$dumpFile1`""
if ($exitCode1 -ne 0) {
    throw "TEST 1 FAILED: GXBRIEL_ZAPRET.exe exited with code $exitCode1"
}

if (-not (Test-Path -LiteralPath $dumpFile1)) {
    throw "TEST 1 FAILED: dump1.txt was not generated!"
}
$dump1Content = Get-Content -LiteralPath $dumpFile1 -Raw
if ($dump1Content -match "EXC:" -or $dump1Content -notmatch "winws2\.exe") {
    throw "TEST 1 FAILED: dump1.txt contains error or missing winws2 arguments:`n$dump1Content"
}

# Verify runtime extraction and hashes
$runtimeDir = "C:\ProgramData\GXBRIEL_ZAPRET\runtime"
if (-not (Test-Path -LiteralPath $runtimeDir)) {
    $runtimeDir = "$env:LOCALAPPDATA\GXBRIEL_ZAPRET\runtime"
}
Write-Host "  Runtime deployed at: $runtimeDir"
$winwsExe = Join-Path $runtimeDir "winws2.exe"
if (-not (Test-Path -LiteralPath $winwsExe)) {
    throw "TEST 1 FAILED: winws2.exe was not extracted to runtime directory!"
}
$actualHash = (Get-FileHash -LiteralPath $winwsExe -Algorithm SHA256).Hash.ToLowerInvariant()
$expectedHash = ([string]$manifest.files.'winws2.exe'.sha256).ToLowerInvariant()
if ($actualHash -ne $expectedHash) {
    throw "TEST 1 FAILED: winws2.exe SHA-256 mismatch! Expected: $expectedHash, Actual: $actualHash"
}
Write-Host "  [OK] winws2.exe hash verified: $actualHash"
Write-Host "  [PASS] Test 1: True Single-EXE Offline Verification Passed!"

# ------------------------------------------------------------------
# Test 2: Rebuild Persistence Test (Build A -> Build B)
# ------------------------------------------------------------------
Write-Host "`n[TEST 2] Rebuild Persistence Test (Build A -> Build B)"
$appDataRoot = "$env:LOCALAPPDATA\GXBRIEL_ZAPRET"
$settingsFile = Join-Path $appDataRoot "config\settings.json"
$testMarkerPreset = "TEST_REBUILD_PERSISTENT_STRATEGY_" + (Get-Random)

# Modify settings to record marker
$settingsObj = [PSCustomObject]@{}
if (Test-Path -LiteralPath $settingsFile) {
    $settingsObj = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
}
$settingsObj | Add-Member -MemberType NoteProperty -Name "ActivePresetName" -Value $testMarkerPreset -Force
$settingsJson = ConvertTo-Json $settingsObj -Depth 10
[IO.File]::WriteAllText($settingsFile, $settingsJson)

# Add a test network profile
$testNetFp = "rebuild_fp_test"
$testNetFile = Join-Path $appDataRoot "networks\$testNetFp.json"
$netProfile = @{
    networkFingerprint = $testNetFp
    networkName = "Rebuild Test Network"
    bestStrategyName = $testMarkerPreset
    firstSeen = [DateTime]::UtcNow.ToString("o")
    lastSeen = [DateTime]::UtcNow.ToString("o")
    testedStrategies = @{}
}
[IO.File]::WriteAllText($testNetFile, (ConvertTo-Json $netProfile -Depth 10))

# Overwrite EXE with fresh copy from artifacts (simulating Build B replacing Build A)
Copy-Item -LiteralPath $releaseExe -Destination (Join-Path $test1Dir "GXBRIEL_ZAPRET.exe") -Force

# Launch Build B
$dumpFile2 = Join-Path $test1Dir "dump2.txt"
$exitCode2 = Invoke-GxExe (Join-Path $test1Dir "GXBRIEL_ZAPRET.exe") "--enginedump `"$dumpFile2`""
if ($exitCode2 -ne 0) {
    throw "TEST 2 FAILED: Build B exited with code $exitCode2"
}

# Verify persistence
$settingsAfter = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
if ($settingsAfter.ActivePresetName -ne $testMarkerPreset) {
    throw "TEST 2 FAILED: ActivePresetName was NOT preserved across EXE replacement! Expected $testMarkerPreset, Got $($settingsAfter.ActivePresetName)"
}
if (-not (Test-Path -LiteralPath $testNetFile)) {
    throw "TEST 2 FAILED: NetworkProfile in networks\ was lost!"
}
$netAfter = Get-Content -LiteralPath $testNetFile -Raw | ConvertFrom-Json
if ($netAfter.bestStrategyName -ne $testMarkerPreset) {
    throw "TEST 2 FAILED: NetworkProfile bestStrategyName was NOT preserved!"
}
Write-Host "  [OK] Preserved ActivePresetName: $($settingsAfter.ActivePresetName)"
Write-Host "  [OK] Preserved NetworkProfile: $($netAfter.networkName) -> $($netAfter.bestStrategyName)"
Write-Host "  [PASS] Test 2: Rebuild Persistence Test Passed!"

# ------------------------------------------------------------------
# Test 3: Location Independence Test
# ------------------------------------------------------------------
Write-Host "`n[TEST 3] EXE Location Independence Test"
$test3Dir = "C:\GX_LOCATION_INDEPENDENCE_TEST"
if (Test-Path -LiteralPath $test3Dir) { Remove-Item -LiteralPath $test3Dir -Recurse -Force }
New-Item -ItemType Directory -Path $test3Dir | Out-Null
Copy-Item -LiteralPath $releaseExe -Destination (Join-Path $test3Dir "GXBRIEL_ZAPRET.exe") -Force

$dumpFile3 = Join-Path $test3Dir "dump3.txt"
$exitCode3 = Invoke-GxExe (Join-Path $test3Dir "GXBRIEL_ZAPRET.exe") "--enginedump `"$dumpFile3`""
if ($exitCode3 -ne 0) {
    throw "TEST 3 FAILED: EXE at new location exited with code $exitCode3"
}

# Verify no portable folders created in C:\GX_LOCATION_INDEPENDENCE_TEST
$itemsTest3 = Get-ChildItem -LiteralPath $test3Dir | Select-Object -ExpandProperty Name
$unexpected = $itemsTest3 | Where-Object { $_ -notin @("GXBRIEL_ZAPRET.exe", "dump3.txt") }
if ($unexpected) {
    throw "TEST 3 FAILED: Unexpected files written next to EXE: $($unexpected -join ', ')"
}
Write-Host "  [OK] Zero unintended files created in new EXE directory"
Write-Host "  [PASS] Test 3: EXE Location Independence Passed!"

# ------------------------------------------------------------------
# Test 4: Non-destructive Legacy Migration Test
# ------------------------------------------------------------------
Write-Host "`n[TEST 4] Non-destructive Legacy Migration Test"
$test4Dir = "C:\GX_LEGACY_MIGRATION_TEST"
if (Test-Path -LiteralPath $test4Dir) { Remove-Item -LiteralPath $test4Dir -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $test4Dir "profiles\work") | Out-Null
New-Item -ItemType Directory -Path (Join-Path $test4Dir "lists") | Out-Null

$adjSettings = Join-Path $test4Dir "settings.json"
$adjProfile = Join-Path $test4Dir "profiles\work\legacy_custom.txt"
$adjList = Join-Path $test4Dir "lists\legacy_domains.txt"

[IO.File]::WriteAllText($adjSettings, '{"ActivePresetName":"LEGACY_PRESET_TEST","SchemaVersion":1}')
[IO.File]::WriteAllText($adjProfile, 'winws2.exe --fake-arg=1')
[IO.File]::WriteAllText($adjList, "legacy-site.org`n")

Copy-Item -LiteralPath $releaseExe -Destination (Join-Path $test4Dir "GXBRIEL_ZAPRET.exe") -Force

$isolatedAppData = Join-Path $test4Dir "isolated_appdata"
$env:GXBRIEL_ZAPRET_APPDATA_ROOT = $isolatedAppData

$dumpFile4 = Join-Path $test4Dir "dump4.txt"
$exitCode4 = Invoke-GxExe (Join-Path $test4Dir "GXBRIEL_ZAPRET.exe") "--appdataroot `"$isolatedAppData`" --enginedump `"$dumpFile4`""
Remove-Item Env:\GXBRIEL_ZAPRET_APPDATA_ROOT -ErrorAction SilentlyContinue

# Verify legacy files were NOT deleted
if (-not (Test-Path -LiteralPath $adjSettings) -or
    -not (Test-Path -LiteralPath $adjProfile) -or
    -not (Test-Path -LiteralPath $adjList)) {
    throw "TEST 4 FAILED: Original legacy files were deleted! Zero data loss requirement violated!"
}

# Verify files were migrated into isolated AppData
$migratedSettings = Join-Path $isolatedAppData "config\settings.json"
$migratedProfile = Join-Path $isolatedAppData "profiles\work\legacy_custom.txt"
$migratedList = Join-Path $isolatedAppData "lists\legacy_domains.txt"
$migrationState = Join-Path $isolatedAppData "state\migration.json"

if (-not (Test-Path -LiteralPath $migratedSettings)) {
    throw "TEST 4 FAILED: Settings were not migrated to config\settings.json!"
}
if (-not (Test-Path -LiteralPath $migratedProfile)) {
    throw "TEST 4 FAILED: Profiles were not migrated to profiles\work\!"
}
if (-not (Test-Path -LiteralPath $migratedList)) {
    throw "TEST 4 FAILED: Lists were not migrated to lists\!"
}
if (-not (Test-Path -LiteralPath $migrationState)) {
    throw "TEST 4 FAILED: state\migration.json was not generated!"
}

Write-Host "  [OK] Legacy source files preserved untouched"
Write-Host "  [OK] Successfully migrated into partitioned AppData: config/, profiles/, lists/"
Write-Host "  [OK] Migration record written to state\migration.json"
Write-Host "  [PASS] Test 4: Non-destructive Legacy Migration Passed!"

Write-Host "`n=========================================================="
Write-Host "ALL STAGE B VERIFICATION TESTS PASSED SUCCESSFULLY!"
Write-Host "=========================================================="
