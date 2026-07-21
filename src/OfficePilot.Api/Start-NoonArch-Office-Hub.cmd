@echo off
setlocal
cd /d "%~dp0"
set "HTTP_PROXY="
set "HTTPS_PROXY="
set "ALL_PROXY="
set "GIT_HTTP_PROXY="
set "GIT_HTTPS_PROXY="
echo.
echo NoonArch Office Hub is starting at http://127.0.0.1:5274
echo Keep this window open while using the application.
echo.
OfficePilot.Api.exe --urls http://127.0.0.1:5274
endlocal
