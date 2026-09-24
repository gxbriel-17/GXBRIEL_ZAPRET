$winws = "C:\ProgramData\GXBRIEL_ZAPRET\runtime\winws2.exe"
$workingDir = "C:\ProgramData\GXBRIEL_ZAPRET\runtime"

# Read sample args from dump.txt or build basic args
$argsList = @(
    "--wf-tcp-out=80,443",
    "--filter-tcp=80,443",
    "--hostlist=C:\ProgramData\GXBRIEL_ZAPRET\runtime\lists\general.txt",
    "--dpi-desync=fake,split2",
    "--dpi-desync-autottl=2",
    "--dpi-desync-fooling=md5sig",
    "--new"
)

Write-Host "--- Test 1: Starting winws2 ---"
$psi = [System.Diagnostics.ProcessStartInfo]::new($winws)
$psi.WorkingDirectory = $workingDir
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
foreach ($a in $argsList) { $psi.ArgumentList.Add($a) }

$p = [System.Diagnostics.Process]::Start($psi)
Start-Sleep -Milliseconds 300
Write-Host "PID: $($p.Id), HasExited: $($p.HasExited)"

if (-not $p.HasExited) {
    Write-Host "Stopping winws2..."
    $p.Kill($true)
    $p.WaitForExit(5000)
    Write-Host "Stopped. HasExited: $($p.HasExited)"
}

Write-Host "`n--- Test 2: Starting winws2 IMMEDIATELY (0ms delay) ---"
$p2 = [System.Diagnostics.Process]::Start($psi)
Start-Sleep -Milliseconds 300
Write-Host "P2 PID: $($p2.Id), HasExited: $($p2.HasExited)"
if ($p2.HasExited) {
    Write-Host "P2 ExitCode: $($p2.ExitCode)"
    $err = $p2.StandardError.ReadToEnd()
    $out = $p2.StandardOutput.ReadToEnd()
    Write-Host "P2 Stderr: $err"
    Write-Host "P2 Stdout: $out"
} else {
    $p2.Kill($true)
    $p2.WaitForExit(5000)
    Write-Host "P2 was running and now stopped."
}
