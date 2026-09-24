@echo off
call "%~dp0..\service.bat" %*
exit /b %errorlevel%
