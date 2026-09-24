try {
    $sig = [System.Threading.EventWaitHandle]::OpenExisting('Global\GxbrielZapret.ShutdownRequest')
    $sig.Set()
    Start-Sleep -Seconds 2
} catch {
    Write-Host "No open shutdown event handle: $_"
}

$procs = @(Get-Process -Name 'GXBRIEL_ZAPRET' -ErrorAction SilentlyContinue)
Write-Host "Running instances: $($procs.Count)"
