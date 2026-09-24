@echo off

:: Handle legacy calls from profile wrappers
if "%~1"=="enable_tcp_timestamps" (
    netsh interface tcp set global timestamps=disabled >nul 2>&1
    exit /b 0
)

if "%~1"=="load_game_filter" (
    set "gameFlagFile=%~dp0utils\game_filter.enabled"
    if exist "%gameFlagFile%" (
        set "GameFilter=1024-2098,2100-65535"
    ) else (
        set "GameFilter=12"
    )
    exit /b 0
)

if "%~1"=="status_zapret" (
    set "ServiceStatus="
    for /f "tokens=3 delims=: " %%A in ('sc query "zapret" 2^>nul ^| findstr /i "STATE"') do set "ServiceStatus=%%A"
    if "%ServiceStatus%"=="RUNNING" (
        echo "zapret" is ALREADY RUNNING as service. Use GXBRIEL_ZAPRET.cmd advanced and remove services before standalone use.
        pause
        exit /b 1
    )
    netsh interface tcp set global timestamps=disabled >nul 2>&1
    exit /b 0
)

if "%~1"=="check_updates" (
    exit /b 0
)

:: Otherwise, redirect to the new control center
setlocal
cd /d "%~dp0"
echo [GXBRIEL_ZAPRET] service.bat compatibility shim
echo This legacy entrypoint is kept only for backward compatibility.
echo Use GXBRIEL_ZAPRET.cmd for the main control center.
echo.

if not exist "%~dp0GXBRIEL_ZAPRET.cmd" (
  echo [ERROR] GXBRIEL_ZAPRET.cmd not found.
  pause
  exit /b 1
)

call "%~dp0GXBRIEL_ZAPRET.cmd" advanced
set "ERR=%ERRORLEVEL%"

if not "%ERR%"=="0" (
  echo.
  echo [ERROR] GXBRIEL_ZAPRET.cmd finished with exit code %ERR%.
  pause
)

exit /b %ERR%
