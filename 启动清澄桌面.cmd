@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if exist "dist\Host\coreclr.dll" goto ready
if defined DOTNET_ROOT_X64 goto ready
if defined DOTNET_ROOT set "DOTNET_ROOT_X64=%DOTNET_ROOT%"
if not defined DOTNET_ROOT_X64 if exist ".local\dotnet-root.txt" set /p "DOTNET_ROOT_X64="<".local\dotnet-root.txt"
if not defined DOTNET_ROOT_X64 for %%I in (dotnet.exe) do if not "%%~$PATH:I"=="" for %%J in ("%%~$PATH:I") do set "DOTNET_ROOT_X64=%%~dpJ"
:ready
set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%~dp0data\dotnet"
if not exist "dist\Host\ChengShell.Host.exe" exit /b 2
if not exist "dist\ChengShell.Watchdog.exe" exit /b 3
if /i "%~1"=="--validate" exit /b 0
if /i "%~1"=="--check" goto check
start "" /b "%~dp0dist\Host\ChengShell.Host.exe"
exit /b %errorlevel%
:check
start "" /b /wait "%~dp0dist\Host\ChengShell.Host.exe" --check
exit /b %errorlevel%
