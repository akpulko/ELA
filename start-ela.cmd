@echo off
setlocal
cd /d "%~dp0"
dotnet run --project "%~dp0ELA.Desktop.csproj"
if errorlevel 1 pause
