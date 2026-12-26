@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "SDK=dotnet.exe"
if exist "%~dp0.dotnet\dotnet.exe" (
    set "DOTNET_ROOT=%~dp0.dotnet"
    set "DOTNET_ROOT_X64=%~dp0.dotnet"
    set "SDK=%~dp0.dotnet\dotnet.exe"
)
set "APP=%~dp0src\ApexTrace.App\bin\Debug\net10.0-windows\win-x64\ApexTrace.exe"
if not exist "%APP%" (
    "%SDK%" build src\ApexTrace.App -c Debug --nologo
    if errorlevel 1 (
        pause
        exit /b 1
    )
)
if "%~1"=="" (
    start "" "%APP%" --compare
) else (
    start "" "%APP%" --compare "%~f1"
)
