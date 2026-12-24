@echo off
setlocal EnableExtensions
cd /d "%~dp0"

set "NO_TEST=0"
if "%~1"=="" goto :args_ok
if /I "%~1"=="--no-test" (
  set "NO_TEST=1"
  goto :args_ok
)
echo Usage: build.bat [--no-test]
exit /b 2

:args_ok
where dotnet >nul 2>nul
if errorlevel 1 (
  echo dotnet SDK not found. Install .NET SDK 10.
  exit /b 1
)

echo Building WorkflowBoard.sln ^(Release^)...
dotnet build WorkflowBoard.sln --nologo -c Release
if errorlevel 1 exit /b %ERRORLEVEL%

if "%NO_TEST%"=="0" (
  echo Running Core.Tests...
  dotnet test Core.Tests\WorkflowBoard.Core.Tests.csproj --nologo -c Release
  if errorlevel 1 exit /b %ERRORLEVEL%
)

set "EXE=%~dp0desktop-win\bin\Release\net10.0-windows\WorkflowBoard.exe"
if not exist "%EXE%" (
  echo WorkflowBoard.exe not found: %EXE%
  exit /b 1
)

echo.
echo Built: %EXE%
echo pc.bat looks for this Release path first.
exit /b 0
