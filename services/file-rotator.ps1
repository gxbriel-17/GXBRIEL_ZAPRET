function Get-ConfigRepositoryPaths {
    param([string]$BundlePath)

    $preConfigsRoot = Join-Path $BundlePath "profiles"
    return [PSCustomObject]@{
        PreConfigsRoot = $preConfigsRoot
        WorkPath = (Join-Path $preConfigsRoot "work")
        BrokenPath = (Join-Path $preConfigsRoot "broken")
        ArchivePath = (Join-Path $preConfigsRoot "broken")
        LegacyArchivePath = (Join-Path $preConfigsRoot "archive")
        LegacyArhivePath = (Join-Path $preConfigsRoot "arhive")
        LabPath = (Join-Path $preConfigsRoot "broken")
        QuarantinePath = (Join-Path $preConfigsRoot "broken")
        LegacyPath = (Join-Path $preConfigsRoot "6.0")
    }
}

function Ensure-ConfigRepositoryStructure {
    param(
        [string]$BundlePath,
        [switch]$SkipUnsafeClassification
    )

    $paths = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    foreach ($directoryPath in @($paths.PreConfigsRoot, $paths.WorkPath, $paths.BrokenPath)) {
        if (-not (Test-Path -LiteralPath $directoryPath)) {
            [void](New-Item -ItemType Directory -Path $directoryPath -Force)
        }
    }

    $movedFiles = New-Object System.Collections.Generic.List[string]

    $oldDirs = @(
        (Join-Path $paths.PreConfigsRoot "storage"),
        (Join-Path $paths.PreConfigsRoot "archive"),
        (Join-Path $paths.PreConfigsRoot "arhive"),
        (Join-Path $paths.PreConfigsRoot "lab"),
        (Join-Path $paths.PreConfigsRoot "quarantine"),
        (Join-Path $paths.PreConfigsRoot "6.0")
    )

    foreach ($dir in $oldDirs) {
        if (Test-Path -LiteralPath $dir) {
            foreach ($file in @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Sort-Object Name)) {
                $destination = Join-Path $paths.BrokenPath $file.Name
                if (Test-Path -LiteralPath $destination) {
                    $stem = $file.BaseName
                    $ext = $file.Extension
                    $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
                    $counter = 1
                    do {
                        $destination = Join-Path $paths.BrokenPath ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
                        $counter++
                    } while (Test-Path -LiteralPath $destination)
                }
                Move-Item -LiteralPath $file.FullName -Destination $destination -Force
                [void]$movedFiles.Add(("{0} -> broken" -f $file.Name))
            }
            if (@(Get-ChildItem -LiteralPath $dir -ErrorAction SilentlyContinue).Count -eq 0) {
                Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $paths.PreConfigsRoot -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
        if ($file.Name -ieq "service.bat") {
            continue
        }
        $destination = Join-Path $paths.BrokenPath $file.Name
        if (Test-Path -LiteralPath $destination) {
            $stem = $file.BaseName
            $ext = $file.Extension
            $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
            $counter = 1
            do {
                $destination = Join-Path $paths.BrokenPath ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
                $counter++
            } while (Test-Path -LiteralPath $destination)
        }
        Move-Item -LiteralPath $file.FullName -Destination $destination -Force
        [void]$movedFiles.Add(("{0} -> broken" -f $file.Name))
    }

    return [PSCustomObject]@{
        PreConfigsRoot = $paths.PreConfigsRoot
        WorkPath = $paths.WorkPath
        BrokenPath = $paths.BrokenPath
        ArchivePath = $paths.BrokenPath
        LabPath = $paths.BrokenPath
        QuarantinePath = $paths.BrokenPath
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
    }
}

function Get-NormalizedConfigBaseName {
    param([string]$BaseName)

    if ([string]::IsNullOrWhiteSpace($BaseName)) {
        return ""
    }

    return ($BaseName -replace '(?:__\d+|_\d+)$', '')
}

function Get-ConfigIdentitySignature {
    param(
        [string]$ConfigPath,
        [string]$BundlePath
    )

    try {
        $argsInfo = Get-CachedWinwsArgsFromConfig -ConfigPath $ConfigPath -BundlePath $BundlePath
        if ($argsInfo -and -not [string]::IsNullOrWhiteSpace([string]$argsInfo.Fingerprint)) {
            return ("args::{0}" -f [string]$argsInfo.Fingerprint)
        }
    } catch {
    }

    try {
        $stream = [System.IO.File]::Open($ConfigPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        try {
            $sha256 = [System.Security.Cryptography.SHA256]::Create()
            try {
                $hashBytes = $sha256.ComputeHash($stream)
                $hash = ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
                if (-not [string]::IsNullOrWhiteSpace($hash)) {
                    return ("hash::{0}" -f $hash)
                }
            } finally {
                $sha256.Dispose()
            }
        } finally {
            $stream.Dispose()
        }
    } catch {
    }
    return ""
}

function Remove-ObviousDuplicateConfigs {
    param(
        [string]$BundlePath,
        [string]$DirectoryPath
    )

    $removedFiles = New-Object System.Collections.Generic.List[string]
    if ([string]::IsNullOrWhiteSpace($DirectoryPath) -or -not (Test-Path -LiteralPath $DirectoryPath)) {
        return [PSCustomObject]@{
            RemovedCount = 0
            RemovedFiles = @()
        }
    }

    $files = @(Get-ChildItem -LiteralPath $DirectoryPath -File -Filter "*.bat" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ine "service.bat" } |
        Sort-Object @{ Expression = { Get-NormalizedConfigBaseName -BaseName $_.BaseName } }, @{ Expression = { [bool]($_.BaseName -match '(?:__\d+|_\d+)$') } }, Name)

    $canonicalByName = @{}
    foreach ($file in $files) {
        $normalizedBase = Get-NormalizedConfigBaseName -BaseName $file.BaseName
        if ([string]::IsNullOrWhiteSpace($normalizedBase)) {
            continue
        }

        $isSuffixDuplicate = ($file.BaseName -match '(?:__\d+|_\d+)$')
        $signature = Get-ConfigIdentitySignature -ConfigPath $file.FullName -BundlePath $BundlePath
        $key = $normalizedBase.ToLowerInvariant()

        if (-not $canonicalByName.ContainsKey($key)) {
            $canonicalByName[$key] = [PSCustomObject]@{
                Path = $file.FullName
                Name = $file.Name
                Signature = $signature
            }
            continue
        }

        if (-not $isSuffixDuplicate) {
            continue
        }

        $canonical = $canonicalByName[$key]
        if ([string]::IsNullOrWhiteSpace($canonical.Signature) -or [string]::IsNullOrWhiteSpace($signature)) {
            continue
        }

        if ($canonical.Signature -ne $signature) {
            continue
        }

        try {
            Remove-Item -LiteralPath $file.FullName -Force -ErrorAction Stop
            [void]$removedFiles.Add($file.Name)
        } catch {
        }
    }

    return [PSCustomObject]@{
        RemovedCount = $removedFiles.Count
        RemovedFiles = @($removedFiles)
    }
}

function Get-ConfigBucketNameByPath {
    param(
        [string]$BundlePath,
        [string]$ConfigPath
    )

    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    if ($ConfigPath.StartsWith($repo.WorkPath, [System.StringComparison]::OrdinalIgnoreCase)) { return "work" }
    if ($ConfigPath.StartsWith($repo.BrokenPath, [System.StringComparison]::OrdinalIgnoreCase)) { return "broken" }
    if ($ConfigPath.Contains("profiles\storage")) { return "broken" }
    if ($ConfigPath.Contains("profiles\archive")) { return "broken" }
    if ($ConfigPath.Contains("profiles\lab")) { return "broken" }
    if ($ConfigPath.Contains("profiles\quarantine")) { return "broken" }
    return "external"
}

function Move-ConfigToBucket {
    param(
        [string]$BundlePath,
        [string]$ConfigPath,
        [ValidateSet("work", "archive", "lab", "quarantine", "broken")]
        [string]$Bucket
    )

    $currentFullPath = (Get-Item -LiteralPath $ConfigPath).FullName
    $repo = Get-ConfigRepositoryPaths -BundlePath $BundlePath
    $targetDirectory = switch ($Bucket) {
        "work" { $repo.WorkPath }
        default { $repo.BrokenPath }
    }
    if (-not (Test-Path -LiteralPath $targetDirectory)) {
        [void](New-Item -ItemType Directory -Path $targetDirectory -Force)
    }

    if ($currentFullPath.StartsWith($targetDirectory, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $currentFullPath
    }

    $destination = Join-Path $targetDirectory ([IO.Path]::GetFileName($currentFullPath))
    if (Test-Path -LiteralPath $destination) {
        $stem = [IO.Path]::GetFileNameWithoutExtension($currentFullPath)
        $ext = [IO.Path]::GetExtension($currentFullPath)
        $stamp = Get-Date -Format "yyyyMMdd-HHmmss-fff"
        $counter = 1
        do {
            $destination = Join-Path $targetDirectory ("{0}__dup_{1}_{2}{3}" -f $stem, $stamp, $counter, $ext)
            $counter++
        } while (Test-Path -LiteralPath $destination)
    }

    Move-Item -LiteralPath $currentFullPath -Destination $destination -Force
    return (Get-Item -LiteralPath $destination).FullName
}

function Move-ConfigGroupToBucket {
    param(
        [string]$BundlePath,
        [object]$Config,
        [ValidateSet("work", "archive", "lab", "quarantine", "broken")]
        [string]$Bucket
    )

    $paths = New-Object System.Collections.Generic.List[string]
    if ($Config -and -not [string]::IsNullOrWhiteSpace([string]$Config.Path)) {
        [void]$paths.Add([string]$Config.Path)
    }
    foreach ($duplicatePath in @([string[]](Get-ObjectPropertyValue -InputObject $Config -Name "DuplicatePaths" -Default @()))) {
        if (-not [string]::IsNullOrWhiteSpace($duplicatePath)) {
            [void]$paths.Add($duplicatePath)
        }
    }

    $seen = @{}
    $finalPaths = New-Object System.Collections.Generic.List[string]
    foreach ($path in @($paths.ToArray())) {
        if ([string]::IsNullOrWhiteSpace($path)) {
            continue
        }
        $fullPath = $path
        try {
            $fullPath = (Get-Item -LiteralPath $path -ErrorAction Stop).FullName
        } catch {
            continue
        }

        if ($seen.ContainsKey($fullPath.ToLowerInvariant())) {
            continue
        }
        $seen[$fullPath.ToLowerInvariant()] = $true
        [void]$finalPaths.Add((Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $fullPath -Bucket $Bucket))
    }

    return [PSCustomObject]@{
        PrimaryPath = if ($finalPaths.Count -gt 0) { $finalPaths[0] } else { [string]$Config.Path }
        DuplicatePaths = if ($finalPaths.Count -gt 1) { @($finalPaths | Select-Object -Skip 1) } else { @() }
        TotalMoved = $finalPaths.Count
    }
}

function Reset-WorkConfigsToArchive {
    param([string]$BundlePath)

    $repo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath
    $movedFiles = New-Object System.Collections.Generic.List[string]
    $sourceDirectories = @(
        @{ Path = $repo.WorkPath; Bucket = "work" }
    )

    if (-not (Test-Path -LiteralPath $repo.WorkPath)) {
        return [PSCustomObject]@{
            MovedCount = 0
            MovedFiles = @()
        }
    }

    foreach ($sourceDirectory in @($sourceDirectories)) {
        if (-not (Test-Path -LiteralPath $sourceDirectory.Path)) {
            continue
        }

        foreach ($file in @(Get-ChildItem -LiteralPath $sourceDirectory.Path -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
            $destination = Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $file.FullName -Bucket "broken"
            [void]$movedFiles.Add(("{0}: {1} -> {2}" -f $sourceDirectory.Bucket, $file.Name, [IO.Path]::GetFileName($destination)))
        }
    }

    return [PSCustomObject]@{
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
    }
}

function Reset-AllProfilesToArchive {
    param([string]$BundlePath)

    $repo = Ensure-ConfigRepositoryStructure -BundlePath $BundlePath -SkipUnsafeClassification
    $movedFiles = New-Object System.Collections.Generic.List[string]
    $removedFiles = New-Object System.Collections.Generic.List[string]

    foreach ($strayPath in @(
        (Join-Path $repo.WorkPath "service.bat"),
        (Join-Path $repo.BrokenPath "service.bat"),
        (Join-Path $repo.LegacyPath "service.bat")
    )) {
        if (Test-Path -LiteralPath $strayPath) {
            try {
                Remove-Item -LiteralPath $strayPath -Force -ErrorAction Stop
                [void]$removedFiles.Add(([IO.Path]::GetFileName($strayPath)))
            } catch {
            }
        }
    }

    foreach ($directoryPath in @($repo.PreConfigsRoot, $repo.WorkPath, $repo.BrokenPath)) {
        if (-not (Test-Path -LiteralPath $directoryPath)) {
            continue
        }

        foreach ($file in @(Get-ChildItem -LiteralPath $directoryPath -File -Filter "*.bat" -ErrorAction SilentlyContinue | Sort-Object Name)) {
            if ($file.Name -ieq "service.bat") {
                continue
            }

            $bucket = Get-ConfigBucketNameByPath -BundlePath $BundlePath -ConfigPath $file.FullName
            if ($bucket -eq "broken") {
                continue
            }

            $destination = Move-ConfigToBucket -BundlePath $BundlePath -ConfigPath $file.FullName -Bucket "broken"
            [void]$movedFiles.Add(("{0}: {1} -> {2}" -f $bucket, $file.Name, [IO.Path]::GetFileName($destination)))
        }
    }

    $dedupe = Remove-ObviousDuplicateConfigs -BundlePath $BundlePath -DirectoryPath $repo.BrokenPath
    foreach ($removedFile in @($dedupe.RemovedFiles)) {
        [void]$removedFiles.Add($removedFile)
    }

    return [PSCustomObject]@{
        MovedCount = $movedFiles.Count
        MovedFiles = @($movedFiles)
        RemovedCount = $removedFiles.Count
        RemovedFiles = @($removedFiles)
    }
}


