@echo off
setlocal
cd /d "%~dp0"
set "DOTNET_EXE=dotnet"
if defined RELAY_DOTNET (
  set "DOTNET_EXE=%RELAY_DOTNET%"
  for %%i in ("%RELAY_DOTNET%") do set "DOTNET_ROOT=%%~dpi"
)
set ASPNETCORE_URLS=http://127.0.0.1:5179
echo Open http://127.0.0.1:5179
echo Demo accounts: requester / agent1 / agent2 / admin, password demo1234
"%DOTNET_EXE%" run --urls http://127.0.0.1:5179
pause
