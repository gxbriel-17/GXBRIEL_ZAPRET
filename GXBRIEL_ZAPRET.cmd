@echo off
chcp 65001 > nul
setlocal EnableExtensions
title GXBRIEL_ZAPRET
cd /d "%~dp0"
set "GX_ROOT=%CD%"

if not exist "%GX_ROOT%\tools\user-console.ps1" (
    echo [ERROR] tools\user-console.ps1 not found.
    pause
    exit /b 1
)

if "%~1"=="" (
    powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%GX_ROOT%\tools\user-console.ps1" -ProjectRoot "%GX_ROOT%"
) else (
    powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%GX_ROOT%\tools\user-console.ps1" -ProjectRoot "%GX_ROOT%" -Action "%~1" -Value "%~2"
)

set "GX_EXIT=%ERRORLEVEL%"
if not "%GX_EXIT%"=="0" (
    echo.
    echo [ERROR] GXBRIEL_ZAPRET exited with code %GX_EXIT%.
    echo Diagnostics: "%GX_ROOT%\logs\console-errors.log"
    if /I not "%~2"=="nopause" pause
)
exit /b %GX_EXIT%
