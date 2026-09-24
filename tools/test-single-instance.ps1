$releaseExe = "g:\!VS_MY_PROJECT\!ZAPRET_GXBRIEL\GXBRIEL_ZAPRET\artifacts\GXBRIEL_ZAPRET-release\GXBRIEL_ZAPRET.exe"
Get-Process -Name "GXBRIEL_ZAPRET" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$p1 = Start-Process -FilePath $releaseExe -ArgumentList "--tray" -PassThru
Start-Sleep -Seconds 3

$p2 = Start-Process -FilePath $releaseExe -ArgumentList "--tray" -PassThru
$p2Exited = $p2.WaitForExit(6000)

$allProcs = @(Get-Process -Name "GXBRIEL_ZAPRET" -ErrorAction SilentlyContinue)

Write-Host "P1 PID: $($p1.Id)"
Write-Host "P2 PID: $($p2.Id)"
Write-Host "P2 Exited: $p2Exited"
Write-Host "P2 ExitCode: $($p2.ExitCode)"
Write-Host "Active instances count: $($allProcs.Count)"

Get-Process -Name "GXBRIEL_ZAPRET" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
