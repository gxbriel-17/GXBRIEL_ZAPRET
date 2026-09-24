@echo off
setlocal EnableExtensions
title GXBRIEL_ZAPRET blockcheck

cd /d "%~dp0"

set "CYGWIN_PATH=core\cygwin\bin"
set "BLOG_PATH=core\blockcheck\zapret\blog.sh"
set "ELEVATOR_PATH=core\tools\elevator.vbs"

if not exist "%CYGWIN_PATH%\cygpath.exe" (
    echo [ERROR] Cygwin cygpath not found at:
    echo "%CD%\%CYGWIN_PATH%\cygpath.exe"
    echo.
    pause
    exit /b 1
)

if not exist "%BLOG_PATH%" (
    echo [ERROR] blockcheck blog.sh script not found at:
    echo "%CD%\%BLOG_PATH%"
    echo.
    pause
    exit /b 1
)

if not exist "%ELEVATOR_PATH%" (
    echo [ERROR] elevator.vbs not found at:
    echo "%CD%\%ELEVATOR_PATH%"
    echo.
    pause
    exit /b 1
)

FOR /F "tokens=* USEBACKQ" %%F IN (`%CYGWIN_PATH%\cygpath.exe -C OEM -a -m %BLOG_PATH%`) DO (
    SET P='%%F'
)

wscript %ELEVATOR_PATH% %CYGWIN_PATH%\bash.exe -i "%P%"
