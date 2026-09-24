$exe = "g:\!VS_MY_PROJECT\!ZAPRET_GXBRIEL\GXBRIEL_ZAPRET\artifacts\GXBRIEL_ZAPRET-release\GXBRIEL_ZAPRET.exe"
$psi = [System.Diagnostics.ProcessStartInfo]::new($exe, "--force")
$psi.UseShellExecute = $true
$p = [System.Diagnostics.Process]::Start($psi)
$p.WaitForExit(6000)

Start-Sleep -Seconds 2
$procs = @(Get-Process -Name "GXBRIEL_ZAPRET" -ErrorAction SilentlyContinue)
Write-Host "Remaining GXBRIEL_ZAPRET procs: $($procs.Count)"
