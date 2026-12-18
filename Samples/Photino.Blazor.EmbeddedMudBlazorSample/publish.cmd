@echo off
setlocal

rem Usage:
rem   publish.cmd                       publish net10.0 (default)
rem   publish.cmd net11.0               publish the specified framework
rem   publish.cmd -Framework net11.0    publish the specified framework (named argument)
rem Double-click runs the default publish; the console stays open to show the result.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish.ps1" %*
set "EXITCODE=%ERRORLEVEL%"

if not "%EXITCODE%"=="0" echo Publish failed with exit code %EXITCODE%.
pause
exit /b %EXITCODE%
