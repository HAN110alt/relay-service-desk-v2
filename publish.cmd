@echo off
cd /d "%~dp0"
dotnet publish -c Release -o publish
pause
