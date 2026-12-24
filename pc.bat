@echo off
setlocal EnableExtensions
set "ROOT=%~dp0"
set "EXE="
if exist "%ROOT%desktop-win\bin\Release\net10.0-windows\WorkflowBoard.exe" set "EXE=%ROOT%desktop-win\bin\Release\net10.0-windows\WorkflowBoard.exe"
if not defined EXE if exist "%ROOT%desktop-win\bin\Debug\net10.0-windows\WorkflowBoard.exe" set "EXE=%ROOT%desktop-win\bin\Debug\net10.0-windows\WorkflowBoard.exe"
if not defined EXE (
  echo WorkflowBoard.exe not found. Build first: dotnet build desktop-win\WorkflowBoard.csproj
  exit /b 1
)

if "%~1"=="" (
  start "" "%EXE%"
  exit /b 0
)

chcp 65001 >nul

if /I "%~1"=="status" (
  "%EXE%" --test-open
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="list" (
  "%EXE%" --test-open
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="start" (
  "%EXE%" --start %2
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="stop" (
  "%EXE%" --stop %2
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="restart" (
  "%EXE%" --restart %2
  exit /b %ERRORLEVEL%
)

"%EXE%" %*
exit /b %ERRORLEVEL%
