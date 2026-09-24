param(
    [string[]]$Paths
)

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$defaultPaths = Get-ChildItem -Path $repoRoot -Recurse -File -Include *.ps1,*.psm1 | Where-Object {
    $_.FullName -notmatch '\\(bin|obj|logs|temp|cache|profiles)\\'
}

if ($Paths -and $Paths.Count -gt 0) {
    $targetPaths = foreach ($path in $Paths) {
        $resolved = Resolve-Path $path -ErrorAction Stop
        Get-Item $resolved
    }
} else {
    $targetPaths = $defaultPaths
}

$hasErrors = $false
foreach ($file in $targetPaths | Sort-Object FullName -Unique) {
    $tokens = $null
    $parseErrors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)

    if ($parseErrors.Count -gt 0) {
        $hasErrors = $true
        Write-Host ("[FAIL] {0}" -f $file.FullName) -ForegroundColor Red
        foreach ($err in $parseErrors) {
            Write-Host ("  {0}: {1}" -f $err.Extent.StartLineNumber, $err.Message) -ForegroundColor Red
        }
    } else {
        Write-Host ("[OK]   {0}" -f $file.FullName) -ForegroundColor Green
    }
}

if ($hasErrors) {
    exit 1
}

Write-Host "Syntax check passed." -ForegroundColor Green
