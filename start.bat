@echo off
rem SISYPHOS - opens the operator's window, elevated, building it first when it can.
rem
rem Double-click this file. It is the one way in that always lands on the right program:
rem inside bin\ the window is Sisyphos.exe and the command line is sisyphos.exe, and Windows
rem does not tell those two names apart.
rem
rem ASCII only, on purpose: cmd.exe reads a .bat in the console's code page, and one accent
rem read in the wrong one is a line that does something else.

chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "ROOT=%~dp0"
set "APP=%~dp0src\Sisyphos.App\bin\Debug\net10.0-windows\Sisyphos.exe"
set "CLI=%~dp0src\Sisyphos.Cli\bin\Debug\net10.0-windows\sisyphos.exe"

rem A SISYPHOS that is already running - the window or a bridge serving a pair - holds its
rem DLLs, and building over it fails, sometimes quietly. Nothing is killed here: a bridge is a
rem pair working, and ending it is the operator's call, in the window.
tasklist /FI "IMAGENAME eq sisyphos.exe" /NH 2>nul | find /I "sisyphos.exe" >nul
if not errorlevel 1 (
  echo SISYPHOS is already running ^(the window or a bridge^). Opening what is built, without rebuilding.
  goto open
)

where dotnet >nul 2>nul
if errorlevel 1 (
  if exist "%APP%" if exist "%CLI%" goto open
  echo The .NET 10 SDK was not found, and SISYPHOS has not been built yet.
  echo Install it from https://dotnet.microsoft.com/download/dotnet/10.0 and run this again.
  pause
  exit /b 1
)

echo Building SISYPHOS...
dotnet build "%~dp0src\Sisyphos.Cli\Sisyphos.Cli.csproj" -nologo -v q -clp:ErrorsOnly
if errorlevel 1 goto failed
dotnet build "%~dp0src\Sisyphos.App\Sisyphos.App.csproj" -nologo -v q -clp:ErrorsOnly
if errorlevel 1 goto failed
goto open

:failed
if exist "%APP%" if exist "%CLI%" (
  echo.
  echo The build failed. Opening the version that was built before - it is NOT the code on disk now.
  timeout /t 5 >nul
  goto open
)
echo.
echo The build failed and there is nothing built to open. The errors are above.
pause
exit /b 1

:open
rem A path is never echoed inside a parenthesised block: one ")" in a folder name closes it.
if not exist "%APP%" goto missing

rem Elevated once, on purpose: SISYPHOS is the broker, and every chair it opens inherits the
rem token. If the UAC prompt is refused, the window opens anyway and says what will not work.
powershell -NoProfile -ExecutionPolicy Bypass -Command "$a = '--cli ' + [char]34 + $env:CLI + [char]34; try { Start-Process -FilePath $env:APP -ArgumentList $a -WorkingDirectory $env:ROOT -Verb RunAs -ErrorAction Stop } catch { Start-Process -FilePath $env:APP -ArgumentList $a -WorkingDirectory $env:ROOT }"
exit /b 0

:missing
echo The window is not built: %APP%
pause
exit /b 1
