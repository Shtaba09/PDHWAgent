@echo off
setlocal
cd /d "%~dp0"
set "VHA_VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VHA_VSWHERE%" (
 echo Install Visual Studio 2022 / Build Tools with .NET desktop development and .NET Framework 4.8 targeting pack.
 pause
 exit /b 2
)
for /f "usebackq tokens=*" %%i in (`"%VHA_VSWHERE%" -latest -products * -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe`) do set "VHA_MSBUILD=%%i"
if not defined VHA_MSBUILD exit /b 2
"%VHA_MSBUILD%" Agent\HardwareAgent.csproj /restore /t:Rebuild /p:Configuration=Release /p:Platform=x64 /m
if errorlevel 1 (pause & exit /b 1)
"%VHA_MSBUILD%" Tests\Agent.Tests.csproj /restore /t:Rebuild /p:Configuration=Release /p:Platform=x64 /m
if errorlevel 1 (pause & exit /b 1)
Tests\bin\x64\Release\net48\Agent.Tests.exe
if errorlevel 1 (pause & exit /b 1)
echo Agent: Agent\bin\x64\Release\net48\HardwareAgent.exe
pause