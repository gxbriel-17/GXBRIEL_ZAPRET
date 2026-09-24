Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$targets = @(
    Get-ChildItem -Path (Join-Path $projectRoot "tools") -Recurse -Filter "*.ps1" -File
)

$hadErrors = $false
foreach ($target in $targets) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($target.FullName, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) {
        $hadErrors = $true
        Write-Host "SYNTAX ERROR: $($target.FullName)" -ForegroundColor Red
        foreach ($error in $errors) {
            Write-Host ("  {0} at line {1}, column {2}" -f $error.Message, $error.Extent.StartLineNumber, $error.Extent.StartColumnNumber) -ForegroundColor Red
        }
    } else {
        Write-Host "OK: $($target.FullName)" -ForegroundColor Green
    }
}

if ($hadErrors) {
    exit 1
}

Write-Host "Syntax check passed."
