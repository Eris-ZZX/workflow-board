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

REM GUI subsystem exe: cmd does not wait unless start /wait is used.
REM /b keeps the same console so redirected stdout is inherited.
if /I "%~1"=="status" (
  start /wait /b "" "%EXE%" --test-open
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="list" (
  start /wait /b "" "%EXE%" --test-open
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="start" (
  start /wait /b "" "%EXE%" --start %2
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="stop" (
  start /wait /b "" "%EXE%" --stop %2
  exit /b %ERRORLEVEL%
)
if /I "%~1"=="restart" (
  start /wait /b "" "%EXE%" --restart %2
  exit /b %ERRORLEVEL%
)

start /wait /b "" "%EXE%" %*
exit /b %ERRORLEVEL%
