function Get-HashString {
    param([string]$Value)

    if ($null -eq $Value) {
        $Value = ""
    }

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($Value)
        $hash = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-WinwsPipelineMetrics {
    param([string]$WinwsArguments)

    $text = if ($null -eq $WinwsArguments) { "" } else { $WinwsArguments }
    $flags = [ordered]@{
        wf_l3 = ($text -match '(?<!\S)--wf-l3(?=\s|=|$)')
        wf_tcp = ($text -match '(?<!\S)--wf-tcp(?=\s|=|$)')
        wf_udp = ($text -match '(?<!\S)--wf-udp(?=\s|=|$)')
        wf_raw_part = ($text -match '(?<!\S)--wf-raw-part(?=\s|=|$)')
    }

    $hostlistMatches = [regex]::Matches($text, '(?<!\S)--hostlist(?!-exclude)(?:\s|=)')
    $hostlistExcludeMatches = [regex]::Matches($text, '(?<!\S)--hostlist-exclude(?:\s|=)')
    $flagCount = @($flags.GetEnumerator() | Where-Object { $_.Value }).Count
    $score = ($flagCount * 15) + ($hostlistMatches.Count * 8) + ($hostlistExcludeMatches.Count * 4)

    return [PSCustomObject]@{
        args_hash = Get-HashString -Value $text
        flag_count = $flagCount
        hostlist_count = $hostlistMatches.Count
        hostlist_exclude_count = $hostlistExcludeMatches.Count
        has_kernel_filters = ($flagCount -gt 0)
        has_narrow_pipeline = ($flags.wf_l3 -and ($flags.wf_tcp -or $flags.wf_udp))
        filter_score = [Math]::Min(100, $score)
        flags = [PSCustomObject]$flags
    }
}
