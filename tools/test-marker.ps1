$f = "$env:LOCALAPPDATA\GXBRIEL_ZAPRET\config\settings.json"
$obj = Get-Content -LiteralPath $f -Raw | ConvertFrom-Json
$obj | Add-Member -MemberType NoteProperty -Name 'ActivePresetName' -Value 'TEST_MARKER_12345' -Force
$json = ConvertTo-Json $obj -Depth 10
[IO.File]::WriteAllText($f, $json)
$readBack = Get-Content -LiteralPath $f -Raw | ConvertFrom-Json
Write-Host "Read back before EXE: $($readBack.ActivePresetName)"

# Now run EXE with --enginedump
$dump = "$env:TEMP\test_dump.txt"
$exe = "g:\!VS_MY_PROJECT\!ZAPRET_GXBRIEL\GXBRIEL_ZAPRET\artifacts\GXBRIEL_ZAPRET-release\GXBRIEL_ZAPRET.exe"
$psi = [System.Diagnostics.ProcessStartInfo]::new($exe, "--enginedump `"$dump`"")
$psi.UseShellExecute = $true
$p = [System.Diagnostics.Process]::Start($psi)
$p.WaitForExit()

$readBackAfter = Get-Content -LiteralPath $f -Raw | ConvertFrom-Json
Write-Host "Read back after EXE: $($readBackAfter.ActivePresetName)"
