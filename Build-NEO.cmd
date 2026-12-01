@echo off
setlocal
cd /d "%~dp0"
set "DOTNET_CLI_HOME=%~dp0artifacts\dotnet-home"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
dotnet publish "%~dp0NeoHaptics.csproj" -c Release -o "%~dp0publish-tray-v2" --self-contained false --ignore-failed-sources -p:NuGetAudit=false
exit /b %errorlevel%
